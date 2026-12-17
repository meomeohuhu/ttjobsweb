from fastapi import FastAPI, HTTPException
from fastapi.middleware.cors import CORSMiddleware

from pydantic import BaseModel, Field
import os
import re
import json
import urllib.request
import urllib.error
import inspect
import torch
from sentence_transformers import SentenceTransformer
from transformers import AutoTokenizer, AutoModelForSequenceClassification

# Load models once at startup to avoid reloading each request.
CATEGORY_MODEL_DIR = os.getenv("CATEGORY_MODEL_DIR", os.getenv("MODEL_DIR", "models/category-classifier"))
MATCH_CLASSIFIER_MODEL_DIR = os.getenv("MATCH_CLASSIFIER_MODEL_DIR", "models/cv-jd-matcher")
MATCHER_MODEL_DIR = os.getenv("MATCHER_MODEL_DIR", "cv-job-matcher")
LLM_API_URL = os.getenv("LLM_API_URL", "").strip()
LLM_API_KEY = os.getenv("LLM_API_KEY", "").strip()
LLM_MODEL = os.getenv("LLM_MODEL", "gpt-4o-mini").strip()

category_tokenizer = None
category_model = None
try:
    if os.path.isdir(CATEGORY_MODEL_DIR):
        category_tokenizer = AutoTokenizer.from_pretrained(CATEGORY_MODEL_DIR, local_files_only=True)
        category_model = AutoModelForSequenceClassification.from_pretrained(CATEGORY_MODEL_DIR, local_files_only=True)
        category_model.eval()
    else:
        print(f"CV category classifier unavailable: {CATEGORY_MODEL_DIR} not found")
except Exception as exc:
    print(f"CV category classifier unavailable: {exc}")

match_tokenizer = None
match_model = None
try:
    if os.path.isdir(MATCH_CLASSIFIER_MODEL_DIR):
        match_tokenizer = AutoTokenizer.from_pretrained(MATCH_CLASSIFIER_MODEL_DIR, local_files_only=True)
        match_model = AutoModelForSequenceClassification.from_pretrained(MATCH_CLASSIFIER_MODEL_DIR, local_files_only=True)
        match_model.eval()
    else:
        print(f"CV-JD match classifier unavailable: {MATCH_CLASSIFIER_MODEL_DIR} not found")
except Exception as exc:
    print(f"CV-JD match classifier unavailable: {exc}")

matcher = None
matcher_is_finetuned = False
try:
    if os.path.isdir(MATCHER_MODEL_DIR):
        matcher = SentenceTransformer(MATCHER_MODEL_DIR)
        matcher_is_finetuned = os.path.isfile(os.path.join(MATCHER_MODEL_DIR, "ttjobs_training_metadata.json"))
    else:
        print(f"CV-job matcher unavailable: {MATCHER_MODEL_DIR} not found")
except Exception as exc:
    print(f"CV-job matcher unavailable: {exc}")

app = FastAPI()

app.add_middleware(
    CORSMiddleware,
    allow_origins=[
        "http://localhost:5173",
        "http://localhost:5174",
        "http://localhost:5175",
        "http://localhost:5176",
        "http://127.0.0.1:5173",
        "http://127.0.0.1:5174",
        "http://127.0.0.1:5175",
        "http://127.0.0.1:5176",
    ],
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)


@app.get("/health")
def health():
    category_ready = category_tokenizer is not None and category_model is not None
    match_ready = match_tokenizer is not None and match_model is not None
    embedding_ready = matcher is not None
    if not match_ready or not embedding_ready:
        raise HTTPException(
            status_code=503,
            detail={
                "status": "degraded",
                "categoryClassifierReady": category_ready,
                "matchClassifierReady": match_ready,
                "embeddingMatcherReady": embedding_ready,
            },
        )
    return {
        "status": "ok",
        "categoryClassifierReady": category_ready,
        "matchClassifierReady": match_ready,
        "embeddingMatcherReady": True,
    }


class PredictRequest(BaseModel):
    cvText: str


class JobMatchCandidate(BaseModel):
    jobId: int
    text: str


class JobMatchRequest(BaseModel):
    needText: str
    jobs: list[JobMatchCandidate]
    limit: int = 30


class CvJobScoreRequest(BaseModel):
    cvText: str
    jobText: str


class MatchPredictionRequest(BaseModel):
    cvText: str
    jobText: str


class NormalizeTextRequest(BaseModel):
    text: str


class SalaryExpectation(BaseModel):
    min: int | None = None
    max: int | None = None
    currency: str = "VND"


class ProfileSignal(BaseModel):
    normalizedTitle: str | None = None
    seniority: str | None = None
    skills: list[str] = Field(default_factory=list)
    industries: list[str] = Field(default_factory=list)
    locations: list[str] = Field(default_factory=list)
    salaryExpectation: SalaryExpectation = Field(default_factory=SalaryExpectation)
    languages: list[str] = Field(default_factory=list)
    evidence: list[str] = Field(default_factory=list)


class MatchCandidate(BaseModel):
    id: int
    text: str


class CandidateMatchRequest(BaseModel):
    jobText: str
    candidates: list[MatchCandidate]
    limit: int = 30


class RerankMatchItem(BaseModel):
    id: int
    text: str
    score: int = 0
    reasons: list[str] = Field(default_factory=list)


class RerankMatchRequest(BaseModel):
    queryText: str
    matches: list[RerankMatchItem]
    limit: int = 20


class CareerRoadmapRequest(BaseModel):
    mbti: str | None = None
    currentRole: str | None = None
    targetRole: str | None = None
    skills: list[str] = Field(default_factory=list)
    experienceYears: int | None = None


def classify_text(text: str):
    return classify_texts([text])[0]


def classify_texts(texts: list[str]):
    if category_tokenizer is None or category_model is None:
        raise HTTPException(status_code=503, detail="CV category classifier is not available")
    inputs = category_tokenizer(
        texts,
        padding=True,
        truncation=True,
        max_length=512,
        return_tensors="pt",
    )
    inputs = filter_model_inputs(category_model, inputs)
    with torch.no_grad():
        outputs = category_model(**inputs)
        return torch.softmax(outputs.logits, dim=-1)


def predict_match_pair(cv_text: str, job_text: str):
    if match_tokenizer is None or match_model is None:
        raise HTTPException(status_code=503, detail="CV-JD match classifier is not available")
    text = f"CV: {clean_text(cv_text)}\nJD: {clean_text(job_text)}"
    inputs = match_tokenizer(
        text,
        padding=True,
        truncation=True,
        max_length=512,
        return_tensors="pt",
    )
    inputs = filter_model_inputs(match_model, inputs)
    with torch.no_grad():
        outputs = match_model(**inputs)
        probs = torch.softmax(outputs.logits, dim=-1)[0]

    id2label = match_model.config.id2label or {}
    probabilities = {}
    for idx, score in enumerate(probs.tolist()):
        label = id2label.get(idx, str(idx))
        probabilities[label] = float(score)
    label = max(probabilities, key=probabilities.get)
    return {
        "label": label,
        "confidence": probabilities[label],
        "probabilities": probabilities,
    }


def filter_model_inputs(target_model, inputs):
    allowed = set(inspect.signature(target_model.forward).parameters)
    return {key: value for key, value in inputs.items() if key in allowed}


@app.post("/ai/predict")
def predict(request: PredictRequest):
    if not request.cvText or not request.cvText.strip():
        raise HTTPException(status_code=400, detail="cvText is required")

    probs = classify_text(request.cvText)

    # Use model's label mapping when available.
    id2label = category_model.config.id2label or {}
    scores = probs.tolist()
    pairs = []
    for idx, score in enumerate(scores):
        label = id2label.get(idx, str(idx))
        pairs.append([label, float(score)])

    # Sort by score desc and return top 3.
    pairs.sort(key=lambda x: x[1], reverse=True)
    return pairs[:3]


@app.post("/ai/predict-match")
def predict_match(request: MatchPredictionRequest):
    if not request.cvText or not request.cvText.strip():
        raise HTTPException(status_code=400, detail="cvText is required")
    if not request.jobText or not request.jobText.strip():
        raise HTTPException(status_code=400, detail="jobText is required")
    return predict_match_pair(request.cvText, request.jobText)


@app.post("/ai/normalize-cv")
def normalize_cv(request: NormalizeTextRequest):
    if not request.text or not request.text.strip():
        raise HTTPException(status_code=400, detail="text is required")
    return normalize_profile_signal(request.text, "candidate CV")


@app.post("/ai/normalize-job")
def normalize_job(request: NormalizeTextRequest):
    if not request.text or not request.text.strip():
        raise HTTPException(status_code=400, detail="text is required")
    return normalize_profile_signal(request.text, "job description")


@app.post("/ai/match-jobs")
def match_jobs(request: JobMatchRequest):
    if not request.needText or not request.needText.strip():
        raise HTTPException(status_code=400, detail="needText is required")
    if not request.jobs:
        return []

    valid_candidates = [
        candidate
        for candidate in request.jobs[:200]
        if candidate.text and candidate.text.strip()
    ]
    if not valid_candidates:
        return []

    normalized_need = normalize_profile_signal(request.needText, "candidate preference")
    query_text = enrich_text_with_signal(request.needText, normalized_need)
    candidate_texts = [
        enrich_text_with_signal(candidate.text, normalize_profile_signal(candidate.text, "job description"))
        for candidate in valid_candidates
    ]

    scores = semantic_scores(query_text, candidate_texts)

    matches = []
    for index, candidate in enumerate(valid_candidates):
        overlap = token_overlap(request.needText, candidate.text)
        score = score_to_percent(scores[index], overlap)
        reasons = build_match_reasons(request.needText, candidate.text, "AI matched normalized job context")
        if overlap > 0:
            reasons.append("Shared important terms")
        matches.append({
            "jobId": candidate.jobId,
            "score": max(1, min(100, score)),
            "reasons": reasons,
            "text": candidate.text,
        })

    matches.sort(key=lambda item: item["score"], reverse=True)
    return rerank_items(request.needText, matches, max(1, min(request.limit, 50)))


@app.post("/ai/match-candidates")
def match_candidates(request: CandidateMatchRequest):
    if not request.jobText or not request.jobText.strip():
        raise HTTPException(status_code=400, detail="jobText is required")
    if not request.candidates:
        return []

    valid_candidates = [
        candidate for candidate in request.candidates[:200]
        if candidate.text and candidate.text.strip()
    ]
    if not valid_candidates:
        return []

    normalized_job = normalize_profile_signal(request.jobText, "job description")
    query_text = enrich_text_with_signal(request.jobText, normalized_job)
    candidate_texts = [
        enrich_text_with_signal(candidate.text, normalize_profile_signal(candidate.text, "candidate CV"))
        for candidate in valid_candidates
    ]
    scores = semantic_scores(query_text, candidate_texts)

    matches = []
    for index, candidate in enumerate(valid_candidates):
        overlap = token_overlap(request.jobText, candidate.text)
        matches.append({
            "candidateId": candidate.id,
            "score": score_to_percent(scores[index], overlap),
            "reasons": build_match_reasons(request.jobText, candidate.text, "AI matched normalized candidate profile"),
        })

    matches.sort(key=lambda item: item["score"], reverse=True)
    return matches[: max(1, min(request.limit, 50))]


@app.post("/ai/rerank-matches")
def rerank_matches(request: RerankMatchRequest):
    if not request.queryText or not request.queryText.strip():
        raise HTTPException(status_code=400, detail="queryText is required")
    items = [
        {
            "id": item.id,
            "score": item.score,
            "reasons": item.reasons,
            "text": item.text,
        }
        for item in request.matches[:50]
    ]
    return rerank_items(request.queryText, items, max(1, min(request.limit, 50)))


def clean_text(text: str):
    return " ".join((text or "").split())


def normalize_profile_signal(text: str, source_type: str):
    llm_signal = normalize_with_llm(text, source_type)
    if llm_signal:
        return llm_signal
    return normalize_with_rules(text)


def normalize_with_llm(text: str, source_type: str):
    if not LLM_API_URL or not LLM_API_KEY:
        return None

    prompt = (
        "Convert this Vietnamese or English career text into strict JSON with keys: "
        "normalizedTitle, seniority, skills, industries, locations, salaryExpectation, "
        "languages, evidence. Do not include markdown. Source type: "
        f"{source_type}. Text: {clean_text(text)[:4000]}"
    )
    payload = {
        "model": LLM_MODEL,
        "messages": [
            {"role": "system", "content": "You extract job matching signals as compact valid JSON."},
            {"role": "user", "content": prompt},
        ],
        "temperature": 0.1,
    }
    try:
        request = urllib.request.Request(
            LLM_API_URL,
            data=json.dumps(payload).encode("utf-8"),
            headers={
                "Content-Type": "application/json",
                "Authorization": f"Bearer {LLM_API_KEY}",
            },
            method="POST",
        )
        with urllib.request.urlopen(request, timeout=12) as response:
            raw = json.loads(response.read().decode("utf-8"))
        content = raw.get("choices", [{}])[0].get("message", {}).get("content", "")
        parsed = json.loads(strip_json_fence(content))
        return model_to_dict(ProfileSignal(**parsed))
    except (urllib.error.URLError, TimeoutError, ValueError, KeyError) as exc:
        print(f"LLM normalization unavailable, using rule fallback: {exc}")
        return None


def strip_json_fence(content: str):
    value = (content or "").strip()
    if value.startswith("```"):
        value = re.sub(r"^```(?:json)?", "", value).strip()
        value = re.sub(r"```$", "", value).strip()
    return value


def normalize_with_rules(text: str):
    cleaned = clean_text(text)
    lowered = cleaned.lower()
    skills = extract_known_skills(lowered)
    title = infer_title(lowered)
    seniority = infer_seniority(lowered)
    locations = extract_locations(cleaned)
    salary = extract_salary(cleaned)
    languages = extract_languages(lowered)
    evidence = important_terms(cleaned)[:8]
    return model_to_dict(ProfileSignal(
        normalizedTitle=title,
        seniority=seniority,
        skills=skills,
        industries=infer_industries(skills, lowered),
        locations=locations,
        salaryExpectation=SalaryExpectation(**salary),
        languages=languages,
        evidence=evidence,
    ))


def model_to_dict(value: BaseModel):
    if hasattr(value, "model_dump"):
        return value.model_dump()
    return value.dict()


def extract_known_skills(lowered: str):
    aliases = {
        "Java": ["java", "spring", "spring boot"],
        "React": ["react", "reactjs", "react.js"],
        "Node.js": ["node", "nodejs", "node.js", "express"],
        "Python": ["python", "fastapi", "django", "flask"],
        "SQL": ["sql", "postgres", "postgresql", "mysql"],
        "JavaScript": ["javascript", "js", "typescript", "ts"],
        "Docker": ["docker", "container"],
        "AWS": ["aws", "amazon web services"],
        "Data Analysis": ["data analyst", "phan tich du lieu", "phân tích dữ liệu"],
        "Sales": ["sales", "kinh doanh", "ban hang", "bán hàng"],
        "Marketing": ["marketing", "seo", "content"],
    }
    skills = []
    for canonical, values in aliases.items():
        if any(value in lowered for value in values):
            skills.append(canonical)
    return skills


def infer_title(lowered: str):
    title_rules = [
        ("backend developer", ["backend", "back-end", "lap trinh backend", "lập trình backend"]),
        ("frontend developer", ["frontend", "front-end", "react developer", "lap trinh frontend", "lập trình frontend"]),
        ("fullstack developer", ["fullstack", "full-stack"]),
        ("data analyst", ["data analyst", "phan tich du lieu", "phân tích dữ liệu"]),
        ("sales executive", ["sales", "nhan vien kinh doanh", "nhân viên kinh doanh"]),
        ("marketing specialist", ["marketing", "content", "seo"]),
    ]
    for title, terms in title_rules:
        if any(term in lowered for term in terms):
            return title
    return None


def infer_seniority(lowered: str):
    if any(term in lowered for term in ["senior", "lead", "truong nhom", "trưởng nhóm", "5 nam", "5 năm"]):
        return "senior"
    if any(term in lowered for term in ["middle", "mid", "2 nam", "3 nam", "2 năm", "3 năm"]):
        return "middle"
    if any(term in lowered for term in ["junior", "fresher", "intern", "thuc tap", "thực tập", "moi ra truong", "mới ra trường"]):
        return "junior"
    return None


def extract_locations(text: str):
    lowered = text.lower()
    locations = []
    location_rules = {
        "Ho Chi Minh City": ["ho chi minh", "hcm", "tp.hcm", "sai gon", "sài gòn"],
        "Ha Noi": ["ha noi", "hà nội", "hn"],
        "Da Nang": ["da nang", "đà nẵng"],
        "remote": ["remote", "tu xa", "từ xa"],
        "hybrid": ["hybrid", "linh hoat", "linh hoạt"],
    }
    for location, terms in location_rules.items():
        if any(term in lowered for term in terms):
            locations.append(location)
    return locations


def extract_salary(text: str):
    lowered = text.lower()
    numbers = [int(value) for value in re.findall(r"\b(\d{1,3})\s*(?:tr|trieu|triệu|m|million)\b", lowered)]
    if len(numbers) >= 2:
        return {"min": min(numbers) * 1_000_000, "max": max(numbers) * 1_000_000, "currency": "VND"}
    if len(numbers) == 1:
        return {"min": numbers[0] * 1_000_000, "max": None, "currency": "VND"}
    return {"min": None, "max": None, "currency": "VND"}


def extract_languages(lowered: str):
    languages = ["Vietnamese"]
    if any(term in lowered for term in ["english", "toeic", "ielts", "tiếng anh", "tieng anh"]):
        languages.append("English")
    if any(term in lowered for term in ["japanese", "jlpt", "tiếng nhật", "tieng nhat"]):
        languages.append("Japanese")
    return languages


def infer_industries(skills: list[str], lowered: str):
    if any(skill in skills for skill in ["Java", "React", "Node.js", "Python", "SQL", "JavaScript"]):
        return ["information technology"]
    if any(term in lowered for term in ["bank", "ngan hang", "ngân hàng", "finance"]):
        return ["finance"]
    if "Marketing" in skills:
        return ["marketing"]
    if "Sales" in skills:
        return ["sales"]
    return []


def enrich_text_with_signal(text: str, signal: dict):
    parts = [clean_text(text)]
    for key in ["normalizedTitle", "seniority"]:
        if signal.get(key):
            parts.append(f"{key}: {signal[key]}")
    for key in ["skills", "industries", "locations", "languages", "evidence"]:
        values = signal.get(key) or []
        if values:
            parts.append(f"{key}: {', '.join(values)}")
    return ". ".join(parts)


def semantic_scores(query_text: str, passage_texts: list[str]):
    if matcher is None:
        raise HTTPException(status_code=503, detail="CV-job matcher is not available")
    texts = [f"query: {clean_text(query_text)}"] + [
        f"passage: {clean_text(text)}" for text in passage_texts
    ]
    embeddings = matcher.encode(
        texts,
        batch_size=32,
        normalize_embeddings=True,
        convert_to_tensor=True,
        show_progress_bar=False,
    )
    query_embedding = embeddings[0]
    passage_embeddings = embeddings[1:]
    return torch.matmul(passage_embeddings, query_embedding).detach().cpu().tolist()


def token_overlap(left: str, right: str):
    left_tokens = {
        token.lower()
        for token in clean_text(left).replace(",", " ").split()
        if len(token.strip()) >= 2
    }
    right_tokens = {
        token.lower()
        for token in clean_text(right).replace(",", " ").split()
        if len(token.strip()) >= 2
    }
    return len(left_tokens & right_tokens) / max(1, len(left_tokens))


def important_terms(text: str):
    words = re.findall(r"[\w+#.-]{2,}", clean_text(text).lower())
    stop_words = {
        "and", "the", "for", "with", "you", "your", "are", "job", "role", "team",
        "các", "và", "cho", "với", "một", "những", "công", "việc", "ứng", "viên"
    }
    seen = []
    for word in words:
        if word in stop_words or word in seen:
            continue
        seen.append(word)
    return seen[:40]


def shared_terms(left: str, right: str):
    left_terms = set(important_terms(left))
    right_terms = set(important_terms(right))
    return sorted(left_terms & right_terms)[:8]


def build_match_reasons(left: str, right: str, default_reason: str):
    terms = shared_terms(left, right)
    reasons = [default_reason]
    if terms:
        reasons.append("Shared normalized signals: " + ", ".join(terms[:5]))
    return reasons


def rerank_items(query_text: str, items: list[dict], limit: int):
    query_terms = set(important_terms(query_text))
    def rank_key(item):
        text_terms = set(important_terms(item.get("text", "")))
        overlap = len(query_terms & text_terms)
        return (int(item.get("score", 0)) + overlap * 2, overlap)

    ranked = sorted(items, key=rank_key, reverse=True)[:limit]
    for item in ranked:
        item.pop("text", None)
    return ranked


def missing_terms(cv_text: str, job_text: str):
    cv_terms = set(important_terms(cv_text))
    return [term for term in important_terms(job_text) if term not in cv_terms][:8]


def score_to_percent(raw_score: float, overlap: float = 0.0):
    raw = float(raw_score)
    if matcher_is_finetuned:
        # Fine-tuned Kaggle cv-job-matcher separates unrelated (~0.50) vs strong (~0.82+) pairs cleanly.
        semantic_percent = ((raw - 0.45) / 0.40) * 82.0 + 8.0
    else:
        # Base intfloat/multilingual-e5-small cosine scores cluster tightly in 0.76-0.93.
        semantic_percent = ((raw - 0.76) / 0.16) * 80.0 + 10.0
    semantic_percent = max(1.0, min(90.0, semantic_percent))
    overlap_percent = max(0.0, min(100.0, float(overlap) * 100.0))
    boosted = semantic_percent + overlap_percent * 0.25
    return max(1, min(100, round(boosted)))


@app.post("/ai/score-cv")
def score_cv(request: CvJobScoreRequest):
    if not request.cvText or not request.cvText.strip():
        raise HTTPException(status_code=400, detail="cvText is required")
    if not request.jobText or not request.jobText.strip():
        raise HTTPException(status_code=400, detail="jobText is required")

    raw_score = semantic_scores(request.cvText, [request.jobText])[0]
    overlap = token_overlap(request.cvText, request.jobText)
    score = score_to_percent(raw_score, overlap)
    if score >= 75:
        level = "strong_match"
    elif score >= 50:
        level = "possible_match"
    else:
        level = "weak_match"
    return {
        "score": score,
        "level": level,
        "rawScore": float(raw_score),
        "signals": ["Semantic CV-JD match"],
        "pros": [f"Khớp tín hiệu: {term}" for term in shared_terms(request.cvText, request.jobText)] or ["Nền tảng kinh nghiệm có liên quan đến JD"],
        "cons": [f"Cần làm rõ thêm: {term}" for term in missing_terms(request.cvText, request.jobText)] or ["Nên bổ sung bằng chứng định lượng trong CV"],
    }


@app.post("/api/ai/career-roadmap")
def career_roadmap(request: CareerRoadmapRequest):
    skills = [skill.strip() for skill in request.skills if skill and skill.strip()]
    mbti = (request.mbti or "ENFP").upper()
    current_role = request.currentRole or "Ứng viên"
    target_role = request.targetRole or "Chuyên gia trong lĩnh vực mục tiêu"
    experience = request.experienceYears or 0
    missing_core = [
        item for item in ["communication", "data analysis", "project management", "english", "leadership"]
        if item.lower() not in {skill.lower() for skill in skills}
    ][:3]

    return {
        "title": f"Lộ trình từ {current_role} đến {target_role}",
        "summary": f"Roadmap cá nhân hóa theo MBTI {mbti}, {experience} năm kinh nghiệm và {len(skills)} kỹ năng hiện có.",
        "currentLevel": "junior" if experience < 2 else "middle" if experience < 5 else "senior",
        "targetRoles": [target_role, f"{target_role} Lead"],
        "skillsToImprove": missing_core,
        "estimatedTimeline": "6-12 tháng",
        "milestones": [
            {
                "phase": "0-30 ngày",
                "title": "Chuẩn hóa nền tảng",
                "goals": ["Rà soát CV/portfolio", "Chọn 2 kỹ năng lõi cần chứng minh"],
                "outputs": ["CV có số liệu", "Danh sách job mục tiêu"]
            },
            {
                "phase": "31-90 ngày",
                "title": "Tăng bằng chứng năng lực",
                "goals": ["Làm 1 dự án thực tế", "Luyện phỏng vấn theo STAR"],
                "outputs": ["Case study ngắn", "Bộ câu trả lời phỏng vấn"]
            },
            {
                "phase": "3-6 tháng",
                "title": "Mở rộng cơ hội",
                "goals": ["Ứng tuyển có chọn lọc", "Networking với recruiter/company"],
                "outputs": ["Pipeline 20 công ty", "2-3 buổi mock interview"]
            },
            {
                "phase": "6-12 tháng",
                "title": "Nâng cấp vai trò",
                "goals": ["Đàm phán offer", "Xây kế hoạch 90 ngày sau nhận việc"],
                "outputs": ["Offer mục tiêu", "Kế hoạch onboarding"]
            }
        ],
        "courses": [
            "Khóa kỹ năng phỏng vấn hành vi",
            "Khóa nâng cấp kỹ năng chuyên môn theo JD",
            "Khóa giao tiếp/tiếng Anh công sở"
        ]
    }

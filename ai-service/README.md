# TTJobs AI Service

FastAPI microservice providing CV classification, CV-JD semantic matching, rule/LLM normalization, CV scoring, and career roadmap generation.

## Endpoints

- `GET /health`
- `POST /ai/predict`
- `POST /ai/predict-match`
- `POST /ai/normalize-cv`
- `POST /ai/normalize-job`
- `POST /ai/match-jobs`
- `POST /ai/match-candidates`
- `POST /ai/rerank-matches`
- `POST /ai/score-cv`
- `POST /api/ai/career-roadmap`

## Model Directories (Not Tracked in Git)

Heavy model weights (`.safetensors`, `.pt`, `.onnx`) are excluded via `.gitignore`. Mount or place trained models in:

- `./models/category-classifier` (`CATEGORY_MODEL_DIR`)
- `./models/cv-jd-matcher` (`MATCH_CLASSIFIER_MODEL_DIR`)
- `./cv-job-matcher` (`MATCHER_MODEL_DIR`)

## Local Run

```bash
pip install -r requirements.txt
uvicorn app:app --host 0.0.0.0 --port 8000
```

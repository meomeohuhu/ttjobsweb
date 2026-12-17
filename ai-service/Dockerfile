FROM python:3.11-slim

WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends \
    git \
    && rm -rf /var/lib/apt/lists/*

COPY requirements.txt .
RUN pip install --no-cache-dir --extra-index-url https://download.pytorch.org/whl/cpu \
    torch==2.3.1+cpu numpy==1.26.4 \
    && pip install --no-cache-dir --extra-index-url https://download.pytorch.org/whl/cpu -r requirements.txt

ARG INCLUDE_KAGGLE_MODELS=false
RUN if [ "$INCLUDE_KAGGLE_MODELS" = "true" ]; then \
      python -c "\
import os, pathlib, urllib.request, zipfile; \
matcher_dir = pathlib.Path('/app/cv-job-matcher'); \
matcher_dir.mkdir(parents=True, exist_ok=True); \
zip_path = '/tmp/cv-job-matcher.zip'; \
urllib.request.urlretrieve('https://www.kaggle.com/code/out/316163702?path=cv-job-matching%2Fcv-job-matcher.zip', zip_path); \
zipfile.ZipFile(zip_path).extractall(matcher_dir); \
os.remove(zip_path); \
cv_jd = pathlib.Path('/app/models/cv-jd-matcher'); \
cv_jd.mkdir(parents=True, exist_ok=True); \
[urllib.request.urlretrieve(f'https://www.kaggle.com/code/out/318658513?path=ttjobs-matching-model%2F{f}', str(cv_jd / f)) for f in ['config.json','label_mapping.json','model.safetensors','tokenizer.json','tokenizer_config.json','training_args.bin','training_metadata.json']]; \
print('Baked Kaggle models into /app/cv-job-matcher and /app/models/cv-jd-matcher')"; \
    fi

COPY app.py .

EXPOSE 8000

HEALTHCHECK --interval=30s --timeout=10s --start-period=30s --retries=3 \
  CMD python -c "import urllib.request; urllib.request.urlopen('http://localhost:8000/health')" || exit 1

CMD ["uvicorn", "app:app", "--host", "0.0.0.0", "--port", "8000"]

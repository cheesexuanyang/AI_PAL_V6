# The cloud tiling job (step 3 of the training pipeline). Built in Azure from this folder, in Cloud Shell:
#   az acr build --registry <registry name> --image tiling-job:1 .
FROM python:3.12-slim
# DejaVu: the font for GPT's grid labels on Linux (the office PC uses Arial)
RUN apt-get update && apt-get install -y --no-install-recommends fonts-dejavu-core \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY requirements-job.txt .
RUN pip install --no-cache-dir -r requirements-job.txt
COPY label_common.py label_import.py tiling_job.py ./
COPY prompts ./prompts
ENV PYTHONUNBUFFERED=1
CMD ["python", "tiling_job.py"]

# The cloud training job (train_job.py). Built in Azure from this folder, in Cloud Shell:
#   az acr build --registry mecwiseaitraining --image train-job:1 .
FROM python:3.12-slim
WORKDIR /app
COPY requirements-job.txt .
RUN pip install --no-cache-dir -r requirements-job.txt
COPY train_job.py ./
ENV PYTHONUNBUFFERED=1
CMD ["python", "train_job.py"]

"""Rebuild the self-contained YOLOv8 Colab notebook using only the standard library."""
import json
from pathlib import Path
from textwrap import dedent

cells = []


def cell(kind, text):
    value = {"cell_type": kind, "metadata": {}, "source": dedent(text).strip().splitlines(keepends=True)}
    if kind == "code":
        value.update(execution_count=None, outputs=[])
    cells.append(value)


cell("markdown", """
# Chilli leaf symptom pilot — YOLOv8
Upload the reviewed ZIP produced by `dataset.py export`. Select a GPU runtime.
This notebook does not create ground-truth labels. Validation plants must be independent
of training plants; a new photo of the same plant is not an independent sample.

The 25 photos audited on 16 September 2026 are a labelling pilot, not evidence of
generalisation. Keep a separate future capture session/plot for final testing.
Start with `yolov8s.pt`; retain colour evidence using mild colour augmentation.
Versions and training settings are recorded with the results. GPU execution of this
notebook still needs to be verified in your Colab session.
""")
cell("code", """
import subprocess, sys
subprocess.check_call([sys.executable, '-m', 'pip', 'install', '-q', 'ultralytics==8.4.143'])
import torch, ultralytics
assert torch.cuda.is_available(), 'Select Runtime > Change runtime type > GPU, then rerun.'
print('Python:', sys.version, 'Torch:', torch.__version__, 'Ultralytics:', ultralytics.__version__)
print('GPU:', torch.cuda.get_device_name(0))
""")
cell("code", """
from google.colab import files
from pathlib import Path
import json, csv, zipfile, yaml, math, hashlib

uploaded = files.upload()
zip_names = [name for name in uploaded if name.lower().endswith('.zip')]
assert len(zip_names) == 1, 'Upload exactly one reviewed dataset ZIP.'
DATASET = Path('/content/chilli_dataset')
assert not DATASET.exists(), 'Dataset already extracted. Use a fresh runtime to avoid mixing dataset versions.'
with zipfile.ZipFile(zip_names[0]) as archive:
    for item in archive.infolist():
        assert (DATASET / item.filename).resolve().is_relative_to(DATASET.resolve()), 'Unsafe ZIP path'
    archive.extractall(DATASET)
data = yaml.safe_load((DATASET / 'data.yaml').read_text())
data['path'] = str(DATASET)
(DATASET / 'data.yaml').write_text(yaml.safe_dump(data, sort_keys=False))
summary = json.loads((DATASET / 'summary.json').read_text())
print(json.dumps(summary, indent=2))
print('ZIP SHA256:', hashlib.sha256(Path(zip_names[0]).read_bytes()).hexdigest())
""")
cell("code", """
# Recheck group ownership and basic label geometry before consuming GPU time.
with (DATASET / 'provenance.csv').open(encoding='utf-8-sig') as f:
    provenance = list(csv.DictReader(f))
for key in ('group_id', 'source_sha256'):
    ownership = {}
    for row in provenance:
        assert row[key], f'Missing {key}'
        assert ownership.setdefault(row[key], row['split']) == row['split'], f'Leakage in {key}'
for split in ('train', 'val'):
    images = list((DATASET / 'images' / split).glob('*.jpg'))
    assert images, f'No {split} images'
    for image in images:
        label = DATASET / 'labels' / split / (image.stem + '.txt')
        assert label.exists(), f'Missing label: {label}'
        for line in label.read_text().splitlines():
            values = list(map(float, line.split()))
            assert len(values) == 5 and all(math.isfinite(v) for v in values)
            cls, cx, cy, w, h = values
            assert cls.is_integer() and 0 <= cls < len(data['names'])
            assert w > 0 and h > 0
            assert min(cx-w/2, cy-h/2) >= -1e-6 and max(cx+w/2, cy+h/2) <= 1+1e-6
print('Dataset structure and group ownership passed; visual correctness still depends on review.')
""")
cell("markdown", """
## Smoke run, then the baseline
The smoke run checks that training can execute. Its metrics are not an accuracy estimate.
Use `BATCH=2` if GPU memory is insufficient; retain 1024-pixel inputs initially so leaf
details are not discarded. Mosaic below means the image-composition augmentation,
not the plant symptom `mosaic_like`. Both mosaic augmentation and MixUp are disabled
for this initial experiment. Reconsider them only using validation results.
""")
cell("code", """
from ultralytics import YOLO

MODEL = 'yolov8s.pt'
IMAGE_SIZE = 1024
BATCH = 4
PROJECT = Path('/content/chilli_runs')
SETTINGS = dict(data=str(DATASET/'data.yaml'), imgsz=IMAGE_SIZE, batch=BATCH,
                device=0, workers=2, seed=17, deterministic=True,
                optimizer='AdamW', lr0=0.001, weight_decay=0.0005,
                hsv_h=0.0, hsv_s=0.1, hsv_v=0.1,
                degrees=10.0, translate=0.05, scale=0.10,
                fliplr=0.5, flipud=0.0, mosaic=0.0, mixup=0.0,
                copy_paste=0.0, close_mosaic=0, plots=True, project=str(PROJECT))
smoke = YOLO(MODEL)
smoke.train(**SETTINGS, epochs=1, name='smoke', patience=0)
del smoke
torch.cuda.empty_cache()
""")
cell("code", """
# Start afresh from pretrained YOLOv8s after the smoke run.
model = YOLO(MODEL)
model.train(**SETTINGS, epochs=100, patience=20, name='baseline')
RUN = Path(model.trainer.save_dir)
BEST = RUN / 'weights' / 'best.pt'
assert BEST.exists()
environment = dict(python=sys.version, torch=torch.__version__, ultralytics=ultralytics.__version__,
                   gpu=torch.cuda.get_device_name(0), dataset_sha256=hashlib.sha256(Path(zip_names[0]).read_bytes()).hexdigest())
(RUN/'environment.json').write_text(json.dumps(environment, indent=2))
print('Best weights:', BEST)
""")
cell("code", """
from IPython.display import Image, display
import pandas as pd
best = YOLO(str(BEST))
VALIDATION = PROJECT / 'validation'
metrics = best.val(data=str(DATASET/'data.yaml'), split='val', imgsz=IMAGE_SIZE,
                   batch=BATCH, device=0, plots=True, project=str(PROJECT), name='validation', exist_ok=True)
print('mAP50:', metrics.box.map50, 'mAP50-95:', metrics.box.map)
print(pd.DataFrame(metrics.summary()))
for name in ('results.png', 'confusion_matrix.png', 'val_batch0_labels.jpg', 'val_batch0_pred.jpg'):
    path = RUN / name
    if path.exists():
        display(Image(filename=str(path), width=1000))
# Curves help choose a confidence threshold on validation. Do not choose it on test data.
for name in ('BoxPR_curve.png', 'BoxF1_curve.png'):
    path = VALIDATION / name
    if path.exists():
        display(Image(filename=str(path), width=1000))
""")
cell("markdown", """
Inspect missed leaves and false alarms at native crop resolution. Report precision and
recall for each class, mAP50, mAP50-95, and false alarms per full image on separate
healthy-looking plants. Crop metrics are not the same as merged full-image performance.
If there are only a few independent plants, report the evaluation as provisional.
""")
cell("code", """
# Run once after all settings and thresholds are fixed, when an independent test set exists.
RUN_FINAL_TEST = False
if RUN_FINAL_TEST:
    assert data.get('test'), 'Collect and review an independent test set first.'
    test_metrics = best.val(data=str(DATASET/'data.yaml'), split='test', imgsz=IMAGE_SIZE,
                            batch=BATCH, device=0, plots=True, project=str(PROJECT), name='final_test')
    print(pd.DataFrame(test_metrics.summary()))
else:
    print('Final test not run. Validation results alone do not establish deployment accuracy.')
""")
cell("code", """
# ONNX is optional. Check exported predictions against PyTorch before application integration.
EXPORT_ONNX = False
if EXPORT_ONNX:
    best.export(format='onnx', imgsz=IMAGE_SIZE, opset=17, simplify=False, dynamic=False, nms=False)

import shutil
package = shutil.make_archive('/content/chilli_yolov8_results', 'zip', PROJECT)
files.download(package)
files.download(str(BEST))
""")

notebook = {"cells": cells, "metadata": {"accelerator": "GPU", "colab": {"name": "chilli_yolov8_colab.ipynb"},
             "kernelspec": {"display_name": "Python 3", "language": "python", "name": "python3"},
             "language_info": {"name": "python"}}, "nbformat": 4, "nbformat_minor": 5}
for i, entry in enumerate(cells):
    entry["id"] = f"chilli-{i:02d}"
destination = Path(__file__).with_name("chilli_yolov8_colab.ipynb")
destination.write_text(json.dumps(notebook, indent=2), encoding="utf-8")
print(destination)

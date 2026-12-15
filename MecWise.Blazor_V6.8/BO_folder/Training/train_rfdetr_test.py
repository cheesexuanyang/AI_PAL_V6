"""Step 2 test: train RF-DETR on the chilli v7 dataset and score it against YOLOv8 v7 with ONE scorer.

Runs on the GPU VM (vm-gpu-t4). Reads from and writes to the ai-training blob container.

Set the container's SAS URL first (portal: ai-training > Shared access tokens). Never put it in this file:
    $env:AI_TRAINING_SAS = "https://mwdazurestorage.blob.core.windows.net/ai-training?sv=..."
Then, from C:\\train (packages: requirements-vm.txt):
    C:\\train\\venv\\Scripts\\python.exe C:\\train\\train_rfdetr_test.py

What it does:
  1. downloads datasets/CHILLI/dataset_v7.zip and models/CHILLI/yolov8-v7/chili_v7_best.pt
  2. lays the zip out the way RF-DETR wants it (train/ and valid/ folders, same photos in each as v7)
  3. trains RF-DETR Medium at 640 px - the tile size, so small defects are not shrunk
  4. runs both models on the same val tiles and scores them with the same code (mAP50, mAP50-95, per class)
  5. uploads the report and the RF-DETR weights to models/CHILLI/rfdetr-test/<date_time>/

--smoke N runs the whole thing on N tiles for 1 epoch (any machine, no GPU needed) to check it works.
"""
import argparse
import json
import os
import shutil
import sys
import time
import zipfile
from datetime import datetime
from pathlib import Path

import numpy as np
import yaml
from PIL import Image

IOU_THRESHOLDS = np.linspace(0.5, 0.95, 10)
RECALL_POINTS = np.linspace(0.0, 1.0, 101)
MAX_DETS = 300          # per tile, for both models (YOLO's default)
LOW_CONF = 0.001        # keep nearly everything; mAP needs the low-confidence tail
V7_EXPECTED = 0.234     # v7 on these 163 val tiles with THIS scorer (checked 5 Oct; same as pycocotools to 4 places).
                        # Colab's 0.279 came from YOLO's own scorer, which is more lenient (0.271 on the same tiles).


def log(msg):
    print(f"[{datetime.now():%H:%M:%S}] {msg}", flush=True)


# ---------------------------------------------------------------- blob

def container():
    sas = os.environ.get("AI_TRAINING_SAS", "").strip()
    if not sas:
        return None
    from azure.storage.blob import ContainerClient
    return ContainerClient.from_container_url(sas)


def fetch(cc, src, dest):
    """src is a local file, or a path inside the container. Returns the local path."""
    if os.path.isfile(src):
        return Path(src)
    if cc is None:
        sys.exit(f"{src} is not a local file and AI_TRAINING_SAS is not set")
    dest.parent.mkdir(parents=True, exist_ok=True)
    log(f"downloading {src}")
    with open(dest, "wb") as f:
        cc.download_blob(src).readinto(f)
    return dest


def upload(cc, folder, files):
    for f in files:
        name = f"{folder}/{f.name}"
        log(f"uploading {name} ({f.stat().st_size / 1e6:.1f} MB)")
        with open(f, "rb") as data:
            cc.upload_blob(name, data, overwrite=True)


# ---------------------------------------------------------------- dataset

def class_names(yaml_text):
    names = yaml.safe_load(yaml_text)["names"]
    if isinstance(names, dict):
        return [names[k] for k in sorted(names, key=int)]
    return list(names)


def build_dataset(zip_path, out, smoke):
    """The v7 zip has images/train, labels/train, images/val, labels/val. RF-DETR wants train/images,
    train/labels, valid/images, valid/labels and a data.yaml next to them. The split is not changed."""
    if out.exists():
        shutil.rmtree(out)
    with zipfile.ZipFile(zip_path) as z:
        names = class_names(z.read("data.yaml").decode("utf-8"))
        for split, target in (("train", "train"), ("val", "valid")):
            stems = sorted(Path(n).stem for n in z.namelist() if n.startswith(f"images/{split}/") and n.endswith(".jpg"))
            if smoke:
                stems = stems[:smoke]
            for sub in ("images", "labels"):
                (out / target / sub).mkdir(parents=True, exist_ok=True)
            for s in stems:
                (out / target / "images" / f"{s}.jpg").write_bytes(z.read(f"images/{split}/{s}.jpg"))
                label = f"labels/{split}/{s}.txt"
                text = z.read(label).decode("utf-8") if label in z.namelist() else ""
                (out / target / "labels" / f"{s}.txt").write_text(text, encoding="utf-8")
            log(f"{target}: {len(stems)} tiles")
    (out / "data.yaml").write_text(
        yaml.safe_dump({"train": "train/images", "val": "valid/images", "nc": len(names), "names": names},
                       sort_keys=False), encoding="utf-8")
    return names


def ground_truth(valid_dir):
    """{tile name: (boxes in pixels (M,4) x1y1x2y2, class ids (M,))} from the YOLO label files."""
    gts = {}
    for img in sorted((valid_dir / "images").glob("*.jpg")):
        w, h = Image.open(img).size
        rows = [l.split() for l in (valid_dir / "labels" / f"{img.stem}.txt").read_text().splitlines() if l.strip()]
        a = np.array(rows, dtype=float).reshape(-1, 5)
        cx, cy, bw, bh = a[:, 1] * w, a[:, 2] * h, a[:, 3] * w, a[:, 4] * h
        boxes = np.stack([cx - bw / 2, cy - bh / 2, cx + bw / 2, cy + bh / 2], axis=1)
        gts[img.name] = (boxes, a[:, 0].astype(int))
    return gts


# ---------------------------------------------------------------- scoring (same code for both models)

def iou(box, boxes):
    x1 = np.maximum(box[0], boxes[:, 0]); y1 = np.maximum(box[1], boxes[:, 1])
    x2 = np.minimum(box[2], boxes[:, 2]); y2 = np.minimum(box[3], boxes[:, 3])
    inter = np.clip(x2 - x1, 0, None) * np.clip(y2 - y1, 0, None)
    area = lambda b: (b[..., 2] - b[..., 0]) * (b[..., 3] - b[..., 1])
    return inter / np.maximum(area(box) + area(boxes) - inter, 1e-9)


def average_precision(tp, n_gt):
    """COCO-style: precision envelope, sampled at 101 recall points."""
    if n_gt == 0:
        return float("nan")
    if len(tp) == 0:
        return 0.0
    ctp = np.cumsum(tp)
    recall = ctp / n_gt
    precision = ctp / np.arange(1, len(tp) + 1)
    precision = np.maximum.accumulate(precision[::-1])[::-1]
    idx = np.searchsorted(recall, RECALL_POINTS, side="left")
    ok = idx < len(precision)
    return float(np.where(ok, precision[np.minimum(idx, len(precision) - 1)], 0.0).mean())


def score(gts, preds, names):
    """preds: {tile: (boxes (N,4), conf (N,), class (N,))}. Each prediction is matched greedily, most confident
    first, to the best unmatched box of the same class (COCO's rule). Returns per class and overall numbers."""
    out, pooled = {"classes": {}}, []
    for c, name in enumerate(names):
        n_gt = int(sum((g[1] == c).sum() for g in gts.values()))
        recs = []
        for tile, (b, s, k) in preds.items():
            gb = gts[tile][0][gts[tile][1] == c] if tile in gts else np.zeros((0, 4))
            for box, conf in zip(b[k == c], s[k == c]):
                recs.append((float(conf), tile, iou(box, gb) if len(gb) else np.zeros(0)))
        recs.sort(key=lambda r: -r[0])
        aps = []
        for t in IOU_THRESHOLDS:
            used = {tile: np.zeros(int((g[1] == c).sum()), bool) for tile, g in gts.items()}
            tp = np.zeros(len(recs), bool)
            for i, (_, tile, ious) in enumerate(recs):
                if len(ious) == 0:
                    continue
                cand = np.where(used[tile], -1.0, ious)
                j = int(cand.argmax())
                if cand[j] >= t:
                    tp[i] = True
                    used[tile][j] = True
            aps.append(average_precision(tp, n_gt))
            if t == IOU_THRESHOLDS[0]:
                pooled += [(r[0], hit) for r, hit in zip(recs, tp)]
        out["classes"][name] = {"val_boxes": n_gt, "mAP50": aps[0], "mAP50_95": float(np.mean(aps))}
    have = [v for v in out["classes"].values() if v["val_boxes"] > 0]
    out["mAP50"] = float(np.mean([v["mAP50"] for v in have])) if have else float("nan")
    out["mAP50_95"] = float(np.mean([v["mAP50_95"] for v in have])) if have else float("nan")
    # best balance of found vs wrong, all classes together, at IoU 0.5 - the easiest number to explain
    n_all = sum(v["val_boxes"] for v in have)
    pooled.sort(key=lambda r: -r[0])
    hits = np.cumsum([h for _, h in pooled]) if pooled else np.zeros(0)
    best = {"found": 0, "of": n_all, "wrong": 0, "conf": None, "f1": 0.0}
    for i, (conf, _) in enumerate(pooled):
        tp_, fp_ = int(hits[i]), i + 1 - int(hits[i])
        f1 = 2 * tp_ / (tp_ + fp_ + n_all) if n_all else 0.0
        if f1 > best["f1"]:
            best = {"found": tp_, "of": n_all, "wrong": fp_, "conf": round(conf, 4), "f1": round(f1, 4)}
    out["best_point"] = best
    return out


def rfdetr_own_map50(run_dir):
    """RF-DETR's own best val mAP50 during training - a cross-check that our scorer reads its boxes right."""
    try:
        import csv
        with open(run_dir / "metrics.csv", newline="") as f:
            vals = [float(r[k]) for r in csv.DictReader(f) for k in ("val/mAP_50", "val/ema_mAP_50") if r.get(k)]
        return round(max(vals), 4) if vals else None
    except Exception:
        return None


def epochs_run(run_dir):
    """How many epochs really ran (early stopping may end before --epochs), from Lightning's metrics.csv."""
    try:
        import csv
        with open(run_dir / "metrics.csv", newline="") as f:
            return 1 + max(int(r["epoch"]) for r in csv.DictReader(f) if r.get("epoch"))
    except Exception:
        return None


def top(boxes, conf, cls):
    order = np.argsort(-conf)[:MAX_DETS]
    return boxes[order], conf[order], cls[order]


def predict_rfdetr(model, valid_dir):
    preds, secs = {}, []
    for img in sorted((valid_dir / "images").glob("*.jpg")):
        im = Image.open(img).convert("RGB")
        t = time.perf_counter()
        d = model.predict(im, threshold=LOW_CONF, include_source_image=False)
        secs.append(time.perf_counter() - t)
        preds[img.name] = top(np.asarray(d.xyxy, float).reshape(-1, 4), np.asarray(d.confidence, float),
                              np.asarray(d.class_id, int))
    return preds, float(np.median(secs[1:] or secs))


def predict_yolo(weights, valid_dir, imgsz):
    from ultralytics import YOLO          # only for scoring the old model; not part of the new pipeline
    model = YOLO(str(weights))
    preds, secs = {}, []
    for img in sorted((valid_dir / "images").glob("*.jpg")):
        t = time.perf_counter()
        # a file path, not an array: ultralytics reads arrays as BGR (cost us 881 false findings once)
        r = model.predict(str(img), imgsz=imgsz, conf=LOW_CONF, iou=0.7, max_det=MAX_DETS, verbose=False)[0]
        secs.append(time.perf_counter() - t)
        b = r.boxes
        preds[img.name] = top(b.xyxy.cpu().numpy().astype(float), b.conf.cpu().numpy().astype(float),
                              b.cls.cpu().numpy().astype(int))
    return preds, float(np.median(secs[1:] or secs)), [model.names[i] for i in sorted(model.names)]


# ---------------------------------------------------------------- main

def report_text(rep):
    lines = [f"RF-DETR test on {rep['dataset']}  ({rep['started']})",
             f"model {rep['rfdetr']['variant']} at {rep['rfdetr']['resolution']} px, "
             f"{rep['rfdetr']['epochs_run']} epochs, {rep['rfdetr']['train_minutes']} min training", ""]
    rows = [("RF-DETR", rep["rfdetr"]["score"], rep["rfdetr"]["ms_per_tile"])]
    if rep.get("yolo_v7"):
        rows.append(("YOLOv8 v7", rep["yolo_v7"]["score"], rep["yolo_v7"]["ms_per_tile"]))
    names = list(rows[0][1]["classes"])
    lines.append(f"{'':12}{'mAP50':>8}{'mAP50-95':>10}" + "".join(f"{n[:12]:>14}" for n in names) + f"{'ms/tile*':>9}")
    for label, s, ms in rows:
        lines.append(f"{label:12}{s['mAP50']:8.3f}{s['mAP50_95']:10.3f}"
                     + "".join(f"{s['classes'][n]['mAP50']:14.3f}" for n in names) + f"{ms:9.0f}")
    lines.append("* rough speed: plain fp32, one tile at a time")
    lines.append("")
    for label, s, _ in rows:
        b = s["best_point"]
        lines.append(f"{label}: at its best setting (confidence {b['conf']}) it finds {b['found']} of {b['of']} "
                     f"labelled defects with {b['wrong']} wrong boxes")
    lines.append("")
    lines.append(f"Cross-check: RF-DETR's own scorer said mAP50 {rep['rfdetr']['own_map50']} during training "
                 f"(should be close to the RF-DETR line above).")
    if rep.get("yolo_v7"):
        lines.append(f"Sanity check: v7 scored {rep['yolo_v7']['score']['mAP50']:.3f} here; expected about {V7_EXPECTED} "
                     f"(this scorer is standard COCO scoring; Colab's 0.279 used YOLO's more lenient scorer).")
    return "\n".join(lines) + "\n"


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--dataset", default="datasets/CHILLI/dataset_v7.zip", help="blob path or local zip")
    ap.add_argument("--baseline", default="models/CHILLI/yolov8-v7/chili_v7_best.pt", help="blob path or local .pt; '' to skip")
    ap.add_argument("--out", default="models/CHILLI/rfdetr-test", help="blob folder for the results")
    ap.add_argument("--work", default=r"C:\train\work")
    ap.add_argument("--variant", default="medium", choices=["nano", "small", "medium", "large"])
    ap.add_argument("--resolution", type=int, default=640)
    ap.add_argument("--epochs", type=int, default=100)
    ap.add_argument("--patience", type=int, default=15, help="stop after this many epochs without improvement")
    ap.add_argument("--batch", default="auto", help="'auto' measures the GPU and keeps the effective batch at 16 (as v7)")
    ap.add_argument("--accum", type=int, default=4, help="only with a number for --batch: batch x accum = effective batch")
    ap.add_argument("--workers", type=int, default=2)
    ap.add_argument("--smoke", type=int, default=0, help="use only N tiles per split and 1 epoch, to test the script")
    a = ap.parse_args()

    import rfdetr
    import torch
    started = datetime.now()
    stamp = started.strftime("%Y%m%d_%H%M")
    work = Path(a.work)
    work.mkdir(parents=True, exist_ok=True)
    gpu = torch.cuda.get_device_name(0) if torch.cuda.is_available() else "none (CPU)"
    log(f"rfdetr {rfdetr.__version__ if hasattr(rfdetr, '__version__') else '?'}, torch {torch.__version__}, GPU {gpu}")
    if not torch.cuda.is_available() and not a.smoke:
        sys.exit("No GPU found. On the VM: check nvidia-smi, and that torch was installed from the cu126 index.")
    if torch.cuda.is_available():
        free, total = torch.cuda.mem_get_info()
        log(f"GPU memory free {free / 2**30:.1f} of {total / 2**30:.1f} GB")
        if free < 8 * 2**30 and not a.smoke:
            log("WARNING: under 8 GB free - is Ollama still holding Qwen/Hermes? Run: ollama ps")

    cc = container()
    zip_path = fetch(cc, a.dataset, work / "download" / Path(a.dataset).name)
    base_w = fetch(cc, a.baseline, work / "download" / "yolov8_v7_best.pt") if a.baseline else None

    data_dir = work / "dataset"
    names = build_dataset(zip_path, data_dir, a.smoke)
    epochs = 1 if a.smoke else a.epochs

    cls = {"nano": rfdetr.RFDETRNano, "small": rfdetr.RFDETRSmall,
           "medium": rfdetr.RFDETRMedium, "large": rfdetr.RFDETRLarge}[a.variant]
    run_dir = work / f"run_{stamp}"
    log(f"training RF-DETR {a.variant} at {a.resolution}px, up to {epochs} epochs")
    t0 = time.time()
    model = cls(resolution=a.resolution)
    batch = {"batch_size": "auto"} if a.batch == "auto" else {"batch_size": int(a.batch), "grad_accum_steps": a.accum}
    model.train(dataset_dir=str(data_dir), output_dir=str(run_dir), epochs=epochs, num_workers=a.workers, **batch,
                early_stopping=not a.smoke, early_stopping_patience=a.patience,
                tensorboard=False, progress_bar="tqdm")
    train_min = round((time.time() - t0) / 60, 1)
    log(f"training done in {train_min} min")

    best = run_dir / "checkpoint_best_total.pth"
    if not best.exists():
        sys.exit(f"no {best.name} in {run_dir} - see the training output above")
    trained = cls(pretrain_weights=str(best), resolution=a.resolution, num_classes=len(names))
    if list(trained.class_names) != names:
        log(f"WARNING: checkpoint classes {trained.class_names} differ from the dataset's {names}")

    gts = ground_truth(data_dir / "valid")
    log(f"scoring on {len(gts)} val tiles")
    rf_preds, rf_secs = predict_rfdetr(trained, data_dir / "valid")
    rep = {"dataset": a.dataset, "started": started.isoformat(timespec="seconds"), "gpu": gpu,
           "val_tiles": len(gts), "classes": names, "smoke": bool(a.smoke),
           "rfdetr": {"variant": a.variant, "resolution": a.resolution, "epochs_run": epochs_run(run_dir), "own_map50": rfdetr_own_map50(run_dir),
                      "train_minutes": train_min, "ms_per_tile": round(rf_secs * 1000, 1),
                      "score": score(gts, rf_preds, names)}}
    if base_w:
        try:
            y_preds, y_secs, y_names = predict_yolo(base_w, data_dir / "valid", 640)
            if y_names != names:
                log(f"WARNING: v7 classes {y_names} differ from the dataset's {names}")
            rep["yolo_v7"] = {"ms_per_tile": round(y_secs * 1000, 1), "score": score(gts, y_preds, names)}
        except ImportError:
            log("ultralytics not installed - skipping the v7 comparison")

    text = report_text(rep)
    print("\n" + text)
    (run_dir / "report.json").write_text(json.dumps(rep, indent=2), encoding="utf-8")
    (run_dir / "report.txt").write_text(text, encoding="utf-8")

    if cc is not None and not a.smoke:
        keep = [best, run_dir / "report.json", run_dir / "report.txt"]
        keep += [p for p in run_dir.iterdir() if p.suffix in (".json", ".txt", ".csv", ".log") and p not in keep]
        upload(cc, f"{a.out}/{stamp}", [p for p in keep if p.exists()])
        log(f"results in ai-training/{a.out}/{stamp}/")
    else:
        log(f"results kept locally in {run_dir}")


if __name__ == "__main__":     # needed on Windows: the data loader starts worker processes
    main()

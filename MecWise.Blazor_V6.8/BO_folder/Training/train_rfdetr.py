"""Step 6 of the training pipeline: train RF-DETR on a dataset that MecWise's Export put in the cloud.

Runs on the GPU VM (vm-gpu-t4). Reads from and writes to the ai-training blob container.

  in : datasets/<USE_CASE>/v<N>.zip          (Labelling > + New > Export for training; CHILLI's old dataset_v7.zip too)
  out: models/<USE_CASE>/v<N>/<model id>/    the model (checkpoint_best_total.pth), report.txt, report.json, boxes.json
                                             (its boxes on the validation tiles) and RF-DETR's own training files
                                             (metrics.csv ...). One folder per model: a run can train several (30 Nov 2026)
       models/<USE_CASE>/v<N>/test_tiles/    the validation tiles boxes.json lists (sent once per run)

The key (the container's Blob SAS URL) is never put in this file. Either set it for the window:
    $env:AI_TRAINING_SAS = "https://mwdazurestorage.blob.core.windows.net/ai-training?sp=..."
or save it once as the only line of a text file and pass --sas-file (default C:\\train\\key.txt when it is there).
Then, from C:\\train (packages: requirements-vm.txt):
    C:\\train\\venv\\Scripts\\python.exe C:\\train\\train_rfdetr.py --use-case CHILLI
    C:\\train\\venv\\Scripts\\python.exe C:\\train\\train_rfdetr.py --use-case PADDY --version 2

What it does:
  1. finds the dataset: the newest version of the use case, or --version
  2. checks it can be trained on (train and validation tiles, boxes in both); stops with the reason when not
  3. lays the zip out the way RF-DETR wants it (train/ and valid/ folders; the split is the export's own)
  4. trains RF-DETR (--variant, Medium by default) at 640 px - the tile size, so small defects are not shrunk; stops
     early when it no longer improves
  5. scores the best checkpoint on the validation tiles (mAP50, mAP50-95, per class; standard COCO scoring), and keeps
     its boxes at its best setting per tile (boxes.json), so MecWise can show them
  6. uploads the test tiles boxes.json lists, then the model and the report to models/<USE_CASE>/v<N>/<model id>/
     (--model-id, default rfdetr-<variant>)

A model that is already there is not trained again unless --overwrite is given (nor a version trained before 30 Nov
2026, whose one model is at models/<USE_CASE>/v<N>/ itself).
--start-from models/<USE_CASE>/v<N> (an old run) or models/<USE_CASE>/v<N>/<model id> continues from that earlier
model instead of RF-DETR's own (COCO) weights.
--smoke N runs the whole thing on N tiles for 1 epoch (any machine, no GPU needed, nothing uploaded) to check it
works; --dataset takes a local zip instead of the cloud's.
The training job runs this through vm_train.py, which also reports the progress to the cloud.

The scoring code is the same as train_rfdetr_test.py's (step 2), which matched pycocotools to 4 places.
"""
import argparse
import json
import os
import re
import shutil
import sys
import tempfile
import time
import zipfile
from datetime import datetime
from pathlib import Path

import numpy as np
import yaml
from PIL import Image

IOU_THRESHOLDS = np.linspace(0.5, 0.95, 10)
RECALL_POINTS = np.linspace(0.0, 1.0, 101)
MAX_DETS = 300          # per tile
LOW_CONF = 0.001        # keep nearly everything; mAP needs the low-confidence tail
SMALL_TRAIN = 200       # fewer train tiles than this: it still trains, with a warning
DEFAULT_SAS_FILE = r"C:\train\key.txt"
VERSION_ZIP = re.compile(r"^(?:dataset_)?v(\d+)\.zip$", re.IGNORECASE)     # v3.zip, and CHILLI's dataset_v7.zip
# /1 + model.id and model.name (30 Nov 2026). The robot (train_job.py) looks for this text in the VM's copy of this file
# before it starts a run of several models: an older copy would put the model where MecWise doesn't look.
REPORT_FORMAT = "mecwise-model/2"
BOXES_FORMAT = "mecwise-boxes/1"
MAX_BOXES = 100         # per tile in boxes.json: the most confident ones
DEFAULT_CONF = 0.5      # boxes.json's cut-off when the score has no best point
MODEL_ID = re.compile(r"^[a-z0-9-]{1,40}$")
START_FROM = re.compile(r"^models/[A-Za-z0-9_-]{1,40}/v\d{1,6}(/[a-z0-9-]{1,40})?$")


def log(msg):
    print(f"[{datetime.now():%H:%M:%S}] {msg}", flush=True)


# ---------------------------------------------------------------- blob

def container(sas_file):
    """The ai-training container, from AI_TRAINING_SAS or the key file; None when there is no key."""
    sas = os.environ.get("AI_TRAINING_SAS", "").strip()
    if not sas and sas_file and os.path.isfile(sas_file):      # the first line that looks like a SAS URL; never printed
        with open(sas_file, encoding="utf-8-sig", errors="replace") as fh:
            sas = next((line.strip() for line in fh
                        if line.strip().startswith("https://") and "sig=" in line), "")
        if not sas:
            sys.exit(f"{sas_file} has no line holding a Blob SAS URL (https://...?...sig=...)")
    if not sas:
        return None
    from azure.storage.blob import ContainerClient
    return ContainerClient.from_container_url(sas)


def find_dataset(cc, use_case, version):
    """(blob name, version number) of the use case's dataset: --version, else the newest in the cloud."""
    prefix = f"datasets/{use_case}/"
    found = {}
    for b in cc.walk_blobs(name_starts_with=prefix, delimiter="/"):
        m = VERSION_ZIP.match(b.name[len(prefix):])
        if m:
            found[int(m.group(1))] = b.name
    if not found:
        sys.exit(f"no dataset for {use_case} in the cloud ({prefix}v<N>.zip) - export one from MecWise first "
                 f"(Labelling > + New > Export for training)")
    if version and version not in found:
        sys.exit(f"{use_case} has no v{version}; the cloud holds: " + ", ".join(f"v{v}" for v in sorted(found)))
    v = version or max(found)
    return found[v], v


def fetch(cc, src, dest):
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


def already_trained(cc, run_folder, model_id):
    """The folder that already holds this model, or None: models/<UC>/v<N>/<model id>/, or the run folder itself for a
    version trained before 30 Nov 2026 (one model, its files at models/<UC>/v<N>/) - a new model is not added to it."""
    for folder in (f"{run_folder}/{model_id}", run_folder):
        if cc.get_blob_client(f"{folder}/report.json").exists():
            return folder
    return None


def upload_test_tiles(cc, folder, tiles):
    """The validation tiles boxes.json lists, to <run folder>/test_tiles/, once per run: the run's models list mostly
    the same tiles, so the folder is listed once and only the tiles not there yet are sent."""
    there = {b.name.rsplit("/", 1)[-1] for b in cc.list_blobs(name_starts_with=f"{folder}/")}
    new = [t for t in tiles if t.name not in there]
    if not new:
        log(f"the {len(tiles)} test tiles are already in {folder}/")
        return 0
    from azure.storage.blob import ContentSettings
    log(f"uploading {len(new)} test tiles to {folder}/ ({sum(t.stat().st_size for t in new) / 1e6:.1f} MB; "
        f"{len(tiles) - len(new)} already there)")
    for t in new:
        with open(t, "rb") as data:
            cc.upload_blob(f"{folder}/{t.name}", data, overwrite=True,
                           content_settings=ContentSettings(content_type="image/jpeg"))
    return len(new)


# ---------------------------------------------------------------- dataset

def class_names(yaml_text):
    names = yaml.safe_load(yaml_text)["names"]
    if isinstance(names, dict):
        return [names[k] for k in sorted(names, key=int)]
    return list(names)


def look_at(zip_path):
    """What the zip holds, before anything is unpacked: class names and, per split, tiles and boxes per class."""
    with zipfile.ZipFile(zip_path) as z:
        files = set(z.namelist())
        if "data.yaml" not in files:
            sys.exit(f"{zip_path} has no data.yaml - it is not a dataset zip from Export")
        names = class_names(z.read("data.yaml").decode("utf-8"))
        info = {"classes": names}
        for split in ("train", "val"):
            stems = [Path(n).stem for n in files if n.startswith(f"images/{split}/") and n.lower().endswith(".jpg")]
            per_class = [0] * len(names)
            for s in stems:
                label = f"labels/{split}/{s}.txt"
                for line in (z.read(label).decode("utf-8").splitlines() if label in files else []):
                    if line.strip():
                        c = int(line.split()[0])
                        if not 0 <= c < len(names):
                            sys.exit(f"{label}: class {c} is not in data.yaml ({len(names)} classes)")
                        per_class[c] += 1
            info[split] = {"tiles": len(stems), "boxes": sum(per_class), "per_class": dict(zip(names, per_class))}
    return info


def check_trainable(info, label):
    """Stops with the reason when the dataset cannot give a model or a score; returns warnings otherwise."""
    tr, va = info["train"], info["val"]
    if not info["classes"]:
        sys.exit(f"{label}: no classes in data.yaml")
    if tr["tiles"] == 0 or tr["boxes"] == 0:
        sys.exit(f"{label}: no labelled training tiles ({tr['tiles']} tiles, {tr['boxes']} boxes) - nothing to learn from")
    if va["tiles"] == 0:
        sys.exit(f"{label}: no validation tiles, so the model could not be scored. About 1 photo in 5 becomes a "
                 f"validation photo by itself - label and export more photos (this set has {tr['tiles']} train tiles)")
    if va["boxes"] == 0:
        sys.exit(f"{label}: the {va['tiles']} validation tiles have no boxes, so the model could not be scored - "
                 f"label and export more photos")
    warnings = []
    if tr["tiles"] < SMALL_TRAIN:
        warnings.append(f"only {tr['tiles']} training tiles - expect a weak model (v7 chilli had about 650)")
    for name in info["classes"]:
        if tr["per_class"][name] == 0:
            warnings.append(f"class {name} has no training boxes - the model cannot learn it")
        elif va["per_class"][name] == 0:
            warnings.append(f"class {name} has no validation boxes - it gets no score")
    return warnings


def build_dataset(zip_path, out, smoke):
    """The zip has images/train, labels/train, images/val, labels/val. RF-DETR wants train/images, train/labels,
    valid/images, valid/labels and a data.yaml next to them. The split is not changed."""
    if out.exists():
        shutil.rmtree(out)
    with zipfile.ZipFile(zip_path) as z:
        files = set(z.namelist())
        names = class_names(z.read("data.yaml").decode("utf-8"))
        for split, target in (("train", "train"), ("val", "valid")):
            stems = sorted(Path(n).stem for n in files if n.startswith(f"images/{split}/") and n.lower().endswith(".jpg"))
            if smoke:
                stems = stems[:smoke]
            for sub in ("images", "labels"):
                (out / target / sub).mkdir(parents=True, exist_ok=True)
            for s in stems:
                (out / target / "images" / f"{s}.jpg").write_bytes(z.read(f"images/{split}/{s}.jpg"))
                label = f"labels/{split}/{s}.txt"
                text = z.read(label).decode("utf-8") if label in files else ""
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


# ---------------------------------------------------------------- scoring (as train_rfdetr_test.py)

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


def predict(model, valid_dir):
    preds, secs = {}, []
    for img in sorted((valid_dir / "images").glob("*.jpg")):
        im = Image.open(img).convert("RGB")
        t = time.perf_counter()
        d = model.predict(im, threshold=LOW_CONF, include_source_image=False)
        secs.append(time.perf_counter() - t)
        boxes, conf, cls = (np.asarray(d.xyxy, float).reshape(-1, 4), np.asarray(d.confidence, float),
                            np.asarray(d.class_id, int))
        order = np.argsort(-conf)[:MAX_DETS]
        preds[img.name] = (boxes[order], conf[order], cls[order])
    return preds, float(np.median(secs[1:] or secs))


# ---------------------------------------------------------------- boxes.json (30 Nov 2026)

def boxes_doc(use_case, version, model_id, names, gts, preds, valid_dir, best_conf):
    """boxes.json ("mecwise-boxes/1"): per validation tile, its labels and the model's boxes at its best setting - the
    boxes at or above the best point's confidence (0.5 when the score has none), most confident first, at most
    MAX_BOXES. Only tiles with a label or a kept box are listed; the others are counted (tiles_left_out). Pixels, as
    the score saw them; MecWise works out right / wrong / missed from it the way the score does (same class, IoU >= 0.5,
    most confident first). The predictions are the ones the score used: nothing is run again."""
    conf = DEFAULT_CONF if best_conf is None else float(best_conf)
    none = (np.zeros((0, 4)), np.zeros(0), np.zeros(0, int))
    tiles, left_out = [], 0
    for name in sorted(gts):
        gb, gc = gts[name]
        pb, ps, pc = preds.get(name, none)
        # the best point's confidence is rounded to 4 places, so the boxes are compared at 4 places too: the box that
        # set it is always kept
        keep = [i for i in sorted(range(len(ps)), key=lambda i: -ps[i]) if round(float(ps[i]), 4) >= conf][:MAX_BOXES]
        if not len(gc) and not keep:
            left_out += 1
            continue
        w, h = Image.open(valid_dir / "images" / name).size
        tiles.append({"tile": name, "w": w, "h": h,
                      "labels": [[int(c)] + [round(float(v), 1) for v in b] for b, c in zip(gb, gc)],
                      "boxes": [[int(pc[i])] + [round(float(v), 1) for v in pb[i]] + [round(float(ps[i]), 3)]
                                for i in keep]})
    return {"format": BOXES_FORMAT, "use_case": use_case, "version": version, "model": model_id,
            "classes": list(names), "conf": conf, "tiles": tiles, "tiles_left_out": left_out}


# ---------------------------------------------------------------- main

def report_text(rep):
    m, s, d = rep["model"], rep["score"], rep["data"]
    lines = [f"{rep['use_case']} v{rep['version']}: {m['name']} ({m['id']}) trained on {rep['dataset']}  ({rep['started']})",
             f"model {m['variant']} at {m['resolution']} px, {m['epochs_run']} epochs, {m['train_minutes']} min training"
             f" on {rep['gpu']}",
             f"data: {d['train']['tiles']} train tiles ({d['train']['boxes']} boxes), "
             f"{d['val']['tiles']} validation tiles ({d['val']['boxes']} boxes)", ""]
    lines.append(f"{'':24}{'mAP50':>8}{'mAP50-95':>10}{'train boxes':>13}{'val boxes':>11}")
    lines.append(f"{'all classes':24}{s['mAP50']:8.3f}{s['mAP50_95']:10.3f}{d['train']['boxes']:13}{d['val']['boxes']:11}")
    for name in rep["classes"]:
        c = s["classes"][name]
        lines.append(f"{name[:24]:24}{c['mAP50']:8.3f}{c['mAP50_95']:10.3f}{d['train']['per_class'][name]:13}"
                     f"{c['val_boxes']:11}")
    b = s["best_point"]
    lines += ["", f"At its best setting (confidence {b['conf']}) it finds {b['found']} of {b['of']} labelled defects "
                  f"on the validation tiles, with {b['wrong']} wrong boxes.",
              f"Speed: about {m['ms_per_tile']:.0f} ms per tile (plain fp32, one tile at a time).",
              f"Cross-check: RF-DETR's own scorer said mAP50 {m['own_map50']} during training (should be close to the "
              f"'all classes' line)."]
    if rep["warnings"]:
        lines += ["", "Warnings:"] + [f"- {w}" for w in rep["warnings"]]
    if rep["smoke"]:
        lines += ["", f"SMOKE TEST on {rep['smoke']} tiles per split, 1 epoch: the numbers mean nothing."]
    return "\n".join(lines) + "\n"


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--use-case", required=True, help="e.g. CHILLI or PADDY (the folder under datasets/)")
    ap.add_argument("--version", type=int, default=0, help="dataset version N (default: the newest in the cloud)")
    ap.add_argument("--dataset", default="", help="test: a local zip instead of the cloud's; nothing is uploaded")
    ap.add_argument("--sas-file", default=DEFAULT_SAS_FILE, help="text file holding the container's Blob SAS URL")
    ap.add_argument("--overwrite", action="store_true", help="train again a model that is already in the cloud")
    ap.add_argument("--work", default=r"C:\train\work")
    ap.add_argument("--run-dir", default="", help="RF-DETR's output folder (default <work>/run_<USE_CASE>_v<N>_<time>)")
    ap.add_argument("--start-from", default="", help="an earlier model to continue from: models/<USE_CASE>/v<N> or "
                                                     "models/<USE_CASE>/v<N>/<model id> in the cloud, or a local .pth "
                                                     "(default: RF-DETR's COCO weights)")
    ap.add_argument("--variant", default="medium", choices=["nano", "small", "medium", "large"])
    ap.add_argument("--model-id", default="", help="the model's folder in the run: models/<USE_CASE>/v<N>/<model id>/ "
                                                   "(default rfdetr-<variant>)")
    ap.add_argument("--resolution", type=int, default=640)
    ap.add_argument("--epochs", type=int, default=100)
    ap.add_argument("--patience", type=int, default=15, help="stop after this many epochs without improvement")
    ap.add_argument("--batch", default="auto", help="'auto' measures the GPU and keeps the effective batch at 16 (as v7)")
    ap.add_argument("--accum", type=int, default=4, help="only with a number for --batch: batch x accum = effective batch")
    ap.add_argument("--workers", type=int, default=2)
    ap.add_argument("--smoke", type=int, default=0, help="use only N tiles per split and 1 epoch, to test the script")
    a = ap.parse_args()
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")

    use_case = a.use_case.strip().upper()
    model_id = (a.model_id.strip() or f"rfdetr-{a.variant}").lower()
    if not MODEL_ID.match(model_id):
        sys.exit(f"--model-id {a.model_id}: lower-case letters, digits and - only")
    model_name = f"RF-DETR {a.variant.capitalize()}"
    started = datetime.now()
    stamp = started.strftime("%Y%m%d_%H%M")
    work = Path(a.work)
    work.mkdir(parents=True, exist_ok=True)
    # Every checkpoint is written through a temp file in the user's Temp folder. On the VM that is a per-RDP-session
    # folder (Temp\2) that Windows can delete while training is still running, and the save then fails after an hour
    # of work (16 Oct 2026). So the temp files go under --work instead, where nothing deletes them.
    tmp = work / "tmp"
    tmp.mkdir(exist_ok=True)
    tempfile.tempdir = str(tmp)
    os.environ["TMP"] = os.environ["TEMP"] = str(tmp)

    # 1. the dataset - found and checked before the slow imports, so a wrong version or a thin dataset fails at once
    cc = None
    if a.dataset:
        if not os.path.isfile(a.dataset):
            sys.exit(f"--dataset {a.dataset}: no such file")
        zip_path, dataset, version = Path(a.dataset), a.dataset, a.version
        m = VERSION_ZIP.match(zip_path.name)
        version = version or (int(m.group(1)) if m else 0)
    else:
        cc = container(a.sas_file)
        if cc is None:
            sys.exit(f"no key for the cloud: set AI_TRAINING_SAS, or save the Blob SAS URL in {a.sas_file}")
        dataset, version = find_dataset(cc, use_case, a.version)
        done = None if a.smoke or a.overwrite else already_trained(cc, f"models/{use_case}/v{version}", model_id)
        if done:
            what = f"an {model_name} model" if done.endswith("/" + model_id) else "a model"
            sys.exit(f"{use_case} v{version} already has {what} ({done}/). Export a new version from MecWise, or add "
                     f"--overwrite to train it again")
        zip_path = fetch(cc, dataset, work / "download" / f"{use_case}_v{version}.zip")
    run_folder = f"models/{use_case}/v{version}"
    out_dir = f"{run_folder}/{model_id}"           # one folder per model (30 Nov 2026)
    label = f"{use_case} v{version}"

    # the model to start from: RF-DETR's own weights, or one of ours
    start_from, start_weights = a.start_from.strip(), None
    if start_from.lower().endswith(".pth"):
        if not os.path.isfile(start_from):
            sys.exit(f"--start-from {start_from}: no such file")
        start_weights = Path(start_from)
    elif start_from:
        if not START_FROM.match(start_from):
            sys.exit(f"--start-from {start_from}: expected models/<USE_CASE>/v<N> or models/<USE_CASE>/v<N>/<model id>")
        cc_start = cc or container(a.sas_file)
        if cc_start is None:
            sys.exit(f"--start-from {start_from} needs the cloud key (AI_TRAINING_SAS or {a.sas_file})")
        blob = f"{start_from}/checkpoint_best_total.pth"
        if not cc_start.get_blob_client(blob).exists():
            sys.exit(f"{start_from} has no model to start from (no checkpoint_best_total.pth)")
        start_weights = fetch(cc_start, blob, work / "start" / (start_from.replace("/", "_") + ".pth"))

    # 2. can it be trained on?
    info = look_at(zip_path)
    log(f"{label}: classes {', '.join(info['classes'])}; train {info['train']['tiles']} tiles / "
        f"{info['train']['boxes']} boxes, validation {info['val']['tiles']} tiles / {info['val']['boxes']} boxes")
    warnings = check_trainable(info, label)
    for w in warnings:
        log(f"WARNING: {w}")

    import rfdetr
    import torch
    from importlib import metadata
    try:
        rfdetr_version = metadata.version("rfdetr")           # the package has no __version__
    except metadata.PackageNotFoundError:
        rfdetr_version = "?"
    gpu = torch.cuda.get_device_name(0) if torch.cuda.is_available() else "none (CPU)"
    log(f"rfdetr {rfdetr_version}, torch {torch.__version__}, GPU {gpu}")
    if not torch.cuda.is_available() and not a.smoke:
        sys.exit("No GPU found. On the VM: check nvidia-smi, and that torch was installed from the cu126 index.")
    if torch.cuda.is_available():
        free, total = torch.cuda.mem_get_info()
        log(f"GPU memory free {free / 2**30:.1f} of {total / 2**30:.1f} GB")
        if free < 8 * 2**30 and not a.smoke:
            log("WARNING: under 8 GB free - is Ollama still holding Qwen/Hermes? Run: ollama ps")

    # 3. + 4. lay out and train
    data_dir = work / "dataset"
    names = build_dataset(zip_path, data_dir, a.smoke)
    epochs = 1 if a.smoke else a.epochs
    cls = {"nano": rfdetr.RFDETRNano, "small": rfdetr.RFDETRSmall,
           "medium": rfdetr.RFDETRMedium, "large": rfdetr.RFDETRLarge}[a.variant]
    run_dir = Path(a.run_dir) if a.run_dir else work / f"run_{use_case}_v{version}_{stamp}"
    log(f"training RF-DETR {a.variant} at {a.resolution}px, up to {epochs} epochs"
        + (f", starting from {start_from}" if start_from else ""))
    t0 = time.time()
    model = cls(resolution=a.resolution, pretrain_weights=str(start_weights)) if start_weights else cls(resolution=a.resolution)
    if a.batch != "auto":
        batch = {"batch_size": int(a.batch), "grad_accum_steps": a.accum}
    elif torch.cuda.is_available():
        batch = {"batch_size": "auto"}
    else:                                   # a smoke test without a GPU: RF-DETR's 'auto' has to measure one
        batch = {"batch_size": 2, "grad_accum_steps": 1}
    # checkpoint_interval: RF-DETR also keeps a full snapshot (~540 MB) every N epochs "for the record"; a run is never
    # resumed here, and the VM's drive filled up on 16 Oct 2026, so none is kept (the best model is saved regardless)
    model.train(dataset_dir=str(data_dir), output_dir=str(run_dir), epochs=epochs, num_workers=a.workers, **batch,
                early_stopping=not a.smoke, early_stopping_patience=a.patience, checkpoint_interval=10000,
                tensorboard=False, progress_bar="tqdm")
    train_min = round((time.time() - t0) / 60, 1)
    log(f"training done in {train_min} min")

    best = run_dir / "checkpoint_best_total.pth"
    if not best.exists():
        sys.exit(f"no {best.name} in {run_dir} - see the training output above")
    trained = cls(pretrain_weights=str(best), resolution=a.resolution, num_classes=len(names))
    if list(trained.class_names) != names:
        log(f"WARNING: checkpoint classes {trained.class_names} differ from the dataset's {names}")

    # 5. score, and keep the model's boxes at its best setting for MecWise (boxes.json, with the tiles it lists)
    gts = ground_truth(data_dir / "valid")
    log(f"scoring on {len(gts)} validation tiles")
    preds, secs = predict(trained, data_dir / "valid")
    rep = {"format": REPORT_FORMAT, "use_case": use_case, "version": version, "dataset": dataset,
           "started": started.isoformat(timespec="seconds"), "gpu": gpu, "classes": names, "smoke": a.smoke,
           "data": {"train": info["train"], "val": info["val"]}, "warnings": warnings,
           "model": {"id": model_id, "name": model_name,
                     "type": "rfdetr", "variant": a.variant, "resolution": a.resolution, "weights": best.name,
                     "start_from": start_from or "RF-DETR COCO weights",
                     "rfdetr": rfdetr_version, "torch": torch.__version__,
                     "epochs_run": epochs_run(run_dir), "max_epochs": epochs, "patience": a.patience,
                     "own_map50": rfdetr_own_map50(run_dir), "train_minutes": train_min,
                     "ms_per_tile": round(secs * 1000, 1)},
           "score": score(gts, preds, names)}
    boxes = boxes_doc(use_case, version, model_id, names, gts, preds, data_dir / "valid",
                      rep["score"]["best_point"]["conf"])
    tile_dir = run_dir / "test_tiles"              # the tiles boxes.json lists, as they came out of the zip
    shutil.rmtree(tile_dir, ignore_errors=True)
    tile_dir.mkdir()
    for t in boxes["tiles"]:
        shutil.copyfile(data_dir / "valid" / "images" / t["tile"], tile_dir / t["tile"])
    log(f"boxes.json: {len(boxes['tiles'])} test tiles with labels or boxes (confidence {boxes['conf']} or more), "
        f"{boxes['tiles_left_out']} with neither left out")
    text = report_text(rep)
    print("\n" + text)
    (run_dir / "boxes.json").write_text(json.dumps(boxes), encoding="utf-8")
    (run_dir / "report.json").write_text(json.dumps(rep, indent=2), encoding="utf-8")
    (run_dir / "report.txt").write_text(text, encoding="utf-8")

    # 6. upload - report.json last: its presence is what says "this model is done". The test tiles go first, so the
    # boxes never point at a tile that isn't there yet.
    if cc is not None and not a.smoke:
        upload_test_tiles(cc, f"{run_folder}/test_tiles", sorted(tile_dir.glob("*.jpg")))
        keep = [best, run_dir / "report.txt"]
        keep += [p for p in run_dir.iterdir() if p.suffix in (".json", ".txt", ".csv", ".log")
                 and p not in keep and p.name not in ("report.json", "boxes.json")]
        upload(cc, out_dir, [p for p in keep if p.exists()] + [run_dir / "boxes.json", run_dir / "report.json"])
        log(f"model and report in ai-training/{out_dir}/")
    else:
        log(f"nothing uploaded ({'smoke test' if a.smoke else 'local dataset'}); results kept in {run_dir}")


if __name__ == "__main__":     # needed on Windows: the data loader starts worker processes
    main()

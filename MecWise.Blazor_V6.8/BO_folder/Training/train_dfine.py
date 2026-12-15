r"""Phase 2 of several models per run (7 Dec 2026): train D-FINE M on a dataset that MecWise's Export put in the cloud,
the way train_rfdetr.py trains RF-DETR, so MecWise sees one more model in the run (model id dfine-m).

Runs on the GPU VM in its own Python, C:\train\venv_dfine (setup_dfine.ps1 makes it), with D-FINE's code at a fixed
version in C:\train\dfine\code and D-FINE M's COCO weights in C:\train\dfine\weights. vm_train.py starts it.

  in : datasets/<USE_CASE>/v<N>.zip        the zip RF-DETR trains on, with its own train / validation split
  out: models/<USE_CASE>/v<N>/dfine-m/     checkpoint_best.pth (the weights), report.json ("mecwise-model/2"),
                                           report.txt, boxes.json, metrics.csv, dfine_settings.json
       models/<USE_CASE>/v<N>/test_tiles/  the validation tiles boxes.json lists (as train_rfdetr.py)

The same as RF-DETR, so the two compare fairly: the dataset and its checks, the tile size (--resolution, 640), the most
epochs (--epochs), the stop rule (--patience: 15 epochs without a better score) and the score of the best model on the
validation tiles - the same code, imported from train_rfdetr.py, not a copy.

D-FINE's own: its makers' recipe for a custom dataset (configs/dfine/custom/dfine_hgnetv2_m_custom.yml): learning
rates, augmentation, EMA, gradient clipping and its two stages - heavy augmentation first, then the last 12 epochs
without it (their 120 + 12), starting again from the first stage's best model. Only what our set-up forces is changed,
by the makers' own rules (README: "Customizing Batch Size", "Customizing Input Size"); report.json lists every change:
  - one GPU and a batch of 8, not 32 on 4 GPUs: the learning rates x 8/32 (their linear scaling rule)
  - a few hundred tiles, not COCO's 118,287 photos: the warm-up and the EMA count training steps, so they keep the
    same share of the training as in the makers' run (else the warm-up alone would last about 30 epochs here)
  - the stop rule: 15 epochs without a better score end the first stage early; the second stage's 12 epochs follow
  - Windows: the data loader's worker processes are kept from one epoch to the next (starting one costs seconds here),
    and started afresh once, for the second stage
The starting weights are D-FINE's COCO ones (dfine_m_coco.pth): its makers note that their Objects365 ones should not be
assumed to be cleared for commercial use (README, 19 Aug 2026).

  C:\train\venv_dfine\Scripts\python.exe C:\train\train_dfine.py --self-check
  C:\train\venv_dfine\Scripts\python.exe C:\train\train_dfine.py --use-case PADDY --version 11 --smoke 100000
      (the whole training set for 1 epoch, nothing uploaded: the minutes per epoch and the GPU memory it needs)
"""
import argparse
import copy
import csv
import json
import os
import sys
import tempfile
import time
from datetime import datetime
from pathlib import Path

import numpy as np
from PIL import Image

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))
import train_rfdetr as tr  # noqa: E402  (numpy, yaml and PIL only: RF-DETR itself loads inside its own main())

MODEL_ID = "dfine-m"
MODEL_NAME = "D-FINE M"
SIZE = "m"
CONFIG = Path("configs") / "dfine" / "custom" / "dfine_hgnetv2_m_custom.yml"
DEFAULT_CODE = HERE / "dfine" / "code"
DEFAULT_WEIGHTS = HERE / "dfine" / "weights" / "dfine_m_coco.pth"
COMMIT_FILE = "MECWISE_COMMIT.txt"        # setup_dfine.ps1 writes the D-FINE commit the code folder holds
WEIGHTS_NAME = "checkpoint_best.pth"      # the trained model: its EMA weights, as D-FINE keeps its best
# The makers' run the recipe was set for (configs/dfine/include/dataloader.yml and the custom M file)
REF_IMAGES = 118287                       # COCO train2017
REF_BATCH = 32                            # total_batch_size: 8 on each of 4 GPUs
NO_AUG_EPOCHS = 12                        # the custom M file's 132 = 120 + 12: the last 12 epochs without heavy augmentation
MIN_DELTA = 0.001                         # the stop rule: a score at least this much higher counts as better
VAL_BATCH = 8                             # validation batch on the GPU (theirs 64; the score doesn't depend on it)
MIN_FREE_GB = 8


def log(msg):
    tr.log(msg)


# ---------------------------------------------------------------- the dataset, as D-FINE reads it

def coco_json(split_dir, names, out_file):
    """The split's YOLO labels as the COCO file D-FINE reads: category id = the class number (0-based, as
    remap_mscoco_category False wants), boxes in pixels [x, y, w, h], cut to the tile. Returns (tiles, boxes)."""
    images, anns = [], []
    for i, img in enumerate(sorted((split_dir / "images").glob("*.jpg")), 1):
        with Image.open(img) as im:
            w, h = im.size
        images.append({"id": i, "file_name": img.name, "width": w, "height": h})
        label = split_dir / "labels" / f"{img.stem}.txt"
        for line in (label.read_text(encoding="utf-8").splitlines() if label.exists() else []):
            p = line.split()
            if len(p) < 5:
                continue
            c = int(p[0])
            if not 0 <= c < len(names):
                sys.exit(f"{label}: class {c} is not in data.yaml ({len(names)} classes)")
            cx, cy, bw, bh = (float(v) for v in p[1:5])
            x1, y1 = max(0.0, (cx - bw / 2) * w), max(0.0, (cy - bh / 2) * h)
            x2, y2 = min(float(w), (cx + bw / 2) * w), min(float(h), (cy + bh / 2) * h)
            if x2 <= x1 or y2 <= y1:
                continue
            anns.append({"id": len(anns) + 1, "image_id": i, "category_id": c,
                         "bbox": [round(x1, 2), round(y1, 2), round(x2 - x1, 2), round(y2 - y1, 2)],
                         "area": round((x2 - x1) * (y2 - y1), 2), "iscrowd": 0})
    doc = {"images": images, "annotations": anns,
           "categories": [{"id": k, "name": n, "supercategory": "defect"} for k, n in enumerate(names)]}
    out_file.write_text(json.dumps(doc), encoding="utf-8")
    return len(images), len(anns)


# ---------------------------------------------------------------- the recipe

def reference(cfg):
    """The makers' numbers the recipe changes, from their merged config (the custom M file and its includes)."""
    opt = cfg["optimizer"]
    return {"epochs": int(cfg["epochs"]), "lr": float(opt["lr"]),
            "group_lrs": [None if pg.get("lr") is None else float(pg["lr"]) for pg in opt.get("params", [])],
            "warmup_steps": int(cfg["lr_warmup_scheduler"]["warmup_duration"]),
            "ema_decay": float(cfg["ema"]["decay"]), "ema_warmups": int(cfg["ema"]["warmups"]),
            "batch": int(cfg["train_dataloader"].get("total_batch_size", REF_BATCH))}


def recipe(ref, epochs, n_train, batch, patience):
    """D-FINE's recipe for this run, changed only where our set-up forces it, by the makers' own rules. Returns the
    values and the changes in words (report.json)."""
    scale = batch / ref["batch"]
    steps = max(1, n_train // batch)                       # steps per epoch (D-FINE drops the last part batch)
    ref_steps = ref["epochs"] * (REF_IMAGES // ref["batch"])
    share = epochs * steps / ref_steps                     # this run's training, as a share of the makers' run
    window = 1.0 / (1.0 - ref["ema_decay"])                # the EMA's memory, in steps
    v = {"batch": batch, "steps_per_epoch": steps, "epochs": epochs, "patience": patience,
         "lr": ref["lr"] * scale, "group_lrs": [None if x is None else x * scale for x in ref["group_lrs"]],
         "warmup_steps": max(1, round(ref["warmup_steps"] * share)),
         "ema_warmups": max(1, round(ref["ema_warmups"] * share)),
         "ema_decay": round(1.0 - 1.0 / max(1.0, window * share), 6),
         "second_stage_from": max(1, epochs - NO_AUG_EPOCHS)}
    backbone = next((x for x in ref["group_lrs"] if x is not None), None)
    changes = [
        f"batch {batch} on one GPU (the makers: {ref['batch']} on 4 GPUs): learning rate {ref['lr']:g} -> {v['lr']:g}"
        + (f", backbone {backbone:g} -> {backbone * scale:g}" if backbone is not None else "") + " (their linear scaling rule)",
        f"warm-up {ref['warmup_steps']} -> {v['warmup_steps']} steps, EMA warm-up {ref['ema_warmups']} -> "
        f"{v['ema_warmups']} steps, EMA decay {ref['ema_decay']:g} -> {v['ema_decay']:g}: the same share of the training "
        f"({n_train} tiles x {epochs} epochs here, COCO's {REF_IMAGES:,} photos x {ref['epochs']} epochs in the makers' run)",
        f"up to {epochs} epochs (the makers: {ref['epochs']}); the last {NO_AUG_EPOCHS} without heavy augmentation, or the "
        f"{NO_AUG_EPOCHS} after {patience} epochs without a better score, whichever comes first (the stop rule)",
    ]
    return v, changes


def overrides(cfg, v, names, run_dir, data_dir, weights, device, on_gpu, workers, resolution):
    """The keys YAMLConfig merges over the makers' config. Lists are replaced whole by the merge, so the optimizer's
    groups and the transforms are given in full (their own, with only the changed numbers)."""
    groups = copy.deepcopy(cfg["optimizer"].get("params", []))
    for pg, lr in zip(groups, v["group_lrs"]):
        if lr is not None:
            pg["lr"] = lr
    train_ds = {"img_folder": str(data_dir / "train" / "images"), "ann_file": str(data_dir / "train" / "_coco.json")}
    val_ds = {"img_folder": str(data_dir / "valid" / "images"), "ann_file": str(data_dir / "valid" / "_coco.json")}
    if resolution != 640:              # the makers' "Customizing Input Size": the Resize ops, the batches' base size
        for ds, key in ((train_ds, "train_dataloader"), (val_ds, "val_dataloader")):
            ops = copy.deepcopy(cfg[key]["dataset"]["transforms"]["ops"])
            for op in ops:
                if op.get("type") == "Resize":
                    op["size"] = [resolution, resolution]
            ds["transforms"] = {"ops": ops}
    train_ds.setdefault("transforms", {})["policy"] = {"epoch": v["second_stage_from"]}
    return {
        "num_classes": len(names), "remap_mscoco_category": False,
        "output_dir": str(run_dir), "summary_dir": str(run_dir / "summary"),
        "device": device, "use_amp": bool(on_gpu), "tuning": str(weights),
        "HGNetv2": {"pretrained": False},             # the whole model comes from the weights file (as train.py -t)
        "epochs": v["epochs"], "eval_spatial_size": [resolution, resolution],
        "optimizer": {"lr": v["lr"], "params": groups},
        "lr_warmup_scheduler": {"warmup_duration": v["warmup_steps"]},
        "ema": {"decay": v["ema_decay"], "warmups": v["ema_warmups"]},
        "train_dataloader": {"total_batch_size": v["batch"], "num_workers": workers, "persistent_workers": workers > 0,
                             "dataset": train_ds,
                             "collate_fn": {"stop_epoch": v["second_stage_from"], "base_size": resolution}},
        "val_dataloader": {"total_batch_size": VAL_BATCH if on_gpu else 2, "num_workers": workers,
                           "persistent_workers": workers > 0, "dataset": val_ds},
    }


def pick_batch(text, on_gpu, free_gb):
    """--batch: a number, or auto - 8 on a GPU with room (the T4 alone), fewer when something else holds memory."""
    if text != "auto":
        return max(1, int(text))
    if not on_gpu:
        return 2
    return 8 if free_gb >= 10 else 4 if free_gb >= 6 else 2


# ---------------------------------------------------------------- the two stages, and the stop rule

class Stages:
    """Which checkpoint to save or load back after each epoch, and when the second stage starts - DetSolver.fit's
    rules as D-FINE's makers wrote them, with the stop rule on top. Plain logic (no torch), so it can be tested.
    ap = the epoch's mAP50-95 on the validation tiles, by which D-FINE keeps its best model.

    Not copied: fit() also lowers ema.decay at the second stage and after each epoch it loads back - but D-FINE's
    ModelEMA reads the decay it was made with (decay_fn), so those changes never act; leaving them out changes nothing."""

    def __init__(self, epochs, no_aug=NO_AUG_EPOCHS, patience=15, min_delta=MIN_DELTA):
        self.epochs, self.no_aug, self.patience, self.min_delta = epochs, no_aug, patience, min_delta
        self.start2 = max(1, epochs - no_aug)       # planned: the last no_aug epochs (the makers: from 120 of 132)
        self.top1 = 0.0                             # fit()'s top1: the best score so far
        self.best_stat = {"epoch": -1}              # fit()'s best_stat: emptied after each load-back in stage 2
        self.best_seen, self.last_better = -1.0, -1
        self.stopped_early = None                   # the epoch the stop rule ended the first stage, if it did

    def second(self, epoch):
        return epoch >= self.start2

    def end_epoch(self, epoch, ap):
        """After an epoch: the actions in order - "save1" / "save2" (best_stg1.pth / best_stg2.pth), "load1" (back to
        best_stg1.pth), "stop1" (the stop rule: the second stage starts with the next epoch)."""
        acts = []
        second = self.second(epoch)
        bs = self.best_stat
        if "ap" in bs:
            if ap > bs["ap"]:
                bs["epoch"] = epoch
            bs["ap"] = max(bs["ap"], ap)
        else:
            bs["epoch"], bs["ap"] = epoch, ap
        if bs["ap"] > self.top1:
            self.top1 = bs["ap"]
            acts.append("save2" if second else "save1")
        if bs["epoch"] == epoch:
            if not second:
                self.top1 = max(ap, self.top1)
                if "save1" not in acts:
                    acts.append("save1")
        elif second:
            self.best_stat = {"epoch": -1}
            acts.append("load1")
        # the stop rule, as RF-DETR's: no score better by min_delta for `patience` epochs ends the first stage
        if ap > self.best_seen + self.min_delta:
            self.best_seen, self.last_better = ap, epoch
        if (not second and self.patience and epoch - self.last_better >= self.patience
                and epoch + 1 < self.start2):
            self.start2, self.stopped_early = epoch + 1, epoch
            acts.append("stop1")
        return acts

    def done(self, epoch):
        return epoch + 1 >= self.epochs or (self.second(epoch) and epoch + 1 >= self.start2 + self.no_aug)


class MetricsFile:
    """metrics.csv, one row per epoch, in the columns vm_train.py reads for the progress chart (RF-DETR's names)."""
    COLS = ["epoch", "train/loss", "val/mAP_50", "val/mAP_50_95", "lr", "stage"]

    def __init__(self, path):
        self.path = Path(path)
        with open(self.path, "w", newline="", encoding="utf-8") as f:
            csv.writer(f).writerow(self.COLS)

    def add(self, epoch, loss, map50, map50_95, lr, stage):
        with open(self.path, "a", newline="", encoding="utf-8") as f:
            csv.writer(f).writerow([epoch, f"{loss:.5f}", f"{map50:.5f}", f"{map50_95:.5f}", f"{lr:.3g}", stage])


# ---------------------------------------------------------------- torch helpers

def restart_loader(loader, epoch):
    """The training batches for the second stage: heavy augmentation and multi-scale off from this epoch (the makers'
    switch), in new worker processes - the old ones were kept between epochs and still hold the first stage's settings."""
    transforms = getattr(loader.dataset, "_transforms", None)
    if transforms is not None and isinstance(getattr(transforms, "policy", None), dict):
        transforms.policy["epoch"] = epoch
    loader.collate_fn.stop_epoch = epoch
    it = getattr(loader, "_iterator", None)
    if it is not None and hasattr(it, "_shutdown_workers"):
        it._shutdown_workers()
    new = type(loader)(loader.dataset, batch_size=loader.batch_size, shuffle=True, num_workers=loader.num_workers,
                       collate_fn=loader.collate_fn, drop_last=loader.drop_last,
                       persistent_workers=loader.num_workers > 0)
    new.shuffle = True
    new.set_epoch(epoch)
    return new


def save_state(solver, path):
    import torch
    torch.save(solver.state_dict(), path)


def load_state(solver, path):
    """A checkpoint this run wrote (so not loaded with weights_only: it holds the optimizer's and schedulers' state)."""
    import torch
    solver.load_state_dict(torch.load(path, map_location="cpu", weights_only=False))


def predict(model, post, valid_dir, resolution, device):
    """The model's boxes on each validation tile, as train_rfdetr.predict: pixels, at or above LOW_CONF, most
    confident first, at most MAX_DETS; the time per tile is the median (plain fp32, one tile at a time, the resize
    included)."""
    import torch
    import torchvision.transforms as T
    tf = T.Compose([T.Resize((resolution, resolution)), T.ToTensor()])
    sync = (lambda: torch.cuda.synchronize()) if str(device).startswith("cuda") else (lambda: None)
    preds, secs = {}, []
    for img in sorted((valid_dir / "images").glob("*.jpg")):
        im = Image.open(img).convert("RGB")
        w, h = im.size
        sync()
        t = time.perf_counter()
        with torch.no_grad():
            x = tf(im)[None].to(device)
            labels, boxes, scores = post(model(x), torch.tensor([[w, h]], device=device))
        sync()
        secs.append(time.perf_counter() - t)
        b = boxes[0].float().cpu().numpy().reshape(-1, 4)
        s = scores[0].float().cpu().numpy().reshape(-1)
        c = labels[0].cpu().numpy().astype(int).reshape(-1)
        b[:, [0, 2]] = b[:, [0, 2]].clip(0, w)
        b[:, [1, 3]] = b[:, [1, 3]].clip(0, h)
        keep = s >= tr.LOW_CONF
        b, s, c = b[keep], s[keep], c[keep]
        order = np.argsort(-s, kind="stable")[:tr.MAX_DETS]
        preds[img.name] = (b[order], s[order], c[order])
    return preds, float(np.median(secs[1:] or secs))


def import_dfine(code):
    """D-FINE's code (the fixed version setup_dfine.ps1 put in the code folder): its package is called src."""
    if not (Path(code) / CONFIG).is_file():
        sys.exit(f"D-FINE's code is not in {code}: run setup_dfine.ps1 on the VM (BO_folder\\Training\\TRAIN_JOB.md)")
    if str(code) not in sys.path:
        sys.path.insert(0, str(code))
    commit_file = Path(code) / COMMIT_FILE
    return commit_file.read_text(encoding="utf-8").strip() if commit_file.exists() else "?"


def report_text(rep):
    """train_rfdetr.py's report.txt, for D-FINE: its name and its own scorer, and the recipe changes."""
    m = rep["model"]
    text = tr.report_text(rep)
    text = (text.replace(f"model {m['variant']} at", f"{m['name']} at").replace("RF-DETR's own scorer", "D-FINE's own scorer")
            .replace("tiles per split, 1 epoch:", f"tiles per split, {m['epochs_run']} epoch(s):"))
    extra = ["", "D-FINE's recipe, changed only where our set-up forces it:"] + [f"- {c}" for c in m["recipe_changes"]]
    extra.append(f"The second stage (no heavy augmentation) started at epoch {m['second_stage_from']}"
                 + (" - the stop rule" if m["stopped_early"] else "") + f"; the best model is from epoch {m['best_epoch']}.")
    return text + "\n".join(extra) + "\n"


# ---------------------------------------------------------------- --self-check (setup_dfine.ps1 runs it)

def self_check(a):
    try:
        commit = import_dfine(a.code)
        weights = Path(a.weights)
        if not weights.is_file():
            raise RuntimeError(f"D-FINE M's starting weights are not at {weights}")
        import torch
        from src.core import YAMLConfig
        from src.solver import TASKS
        on_gpu = torch.cuda.is_available()
        device = "cuda" if on_gpu else "cpu"
        tmp = Path(a.work) / "tmp" / "dfine_check"
        cfg = YAMLConfig(str(Path(a.code) / CONFIG), num_classes=3, remap_mscoco_category=False,
                         HGNetv2={"pretrained": False}, tuning=str(weights), device=device, use_amp=False,
                         output_dir=str(tmp), summary_dir=str(tmp / "summary"))
        solver = TASKS[cfg.yaml_cfg["task"]](cfg)
        solver._setup()
        model = solver.model.eval()
        n = sum(p.numel() for p in model.parameters())
        with torch.no_grad():
            out = model(torch.zeros(1, 3, a.resolution, a.resolution, device=device))
            res = solver.postprocessor(out, torch.tensor([[a.resolution, a.resolution]], device=device))
        if tuple(res[0]["boxes"].shape) != (300, 4):
            raise RuntimeError(f"unexpected output {tuple(res[0]['boxes'].shape)}")
        gpu = torch.cuda.get_device_name(0) if on_gpu else "none (CPU)"
        free = f", {torch.cuda.mem_get_info()[0] / 2**30:.1f} GB of its memory free" if on_gpu else ""
        print(f"D-FINE check: OK - D-FINE code {commit[:12]}, {MODEL_NAME} with {n / 1e6:.1f}M parameters, weights "
              f"{weights.name}, torch {torch.__version__}, GPU {gpu}{free}", flush=True)
        return 0
    except SystemExit as ex:
        print(f"D-FINE check: FAILED - {ex}", flush=True)
        return 1
    except Exception as ex:
        print(f"D-FINE check: FAILED - {type(ex).__name__}: {ex}", flush=True)
        return 1


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--use-case", default="", help="e.g. PADDY (the folder under datasets/)")
    ap.add_argument("--version", type=int, default=0, help="dataset version N (default: the newest in the cloud)")
    ap.add_argument("--dataset", default="", help="test: a local zip instead of the cloud's; nothing is uploaded")
    ap.add_argument("--sas-file", default=tr.DEFAULT_SAS_FILE, help="text file holding the container's Blob SAS URL")
    ap.add_argument("--overwrite", action="store_true", help="train again a model that is already in the cloud")
    ap.add_argument("--work", default=r"C:\train\work")
    ap.add_argument("--run-dir", default="", help="the output folder (default <work>/run_<USE_CASE>_v<N>_<time>_dfine-m)")
    ap.add_argument("--start-from", default="", help="not possible for D-FINE yet: it starts from D-FINE M's COCO weights")
    ap.add_argument("--model-id", default=MODEL_ID, help="the model's folder in the run: models/<USE_CASE>/v<N>/<model id>/")
    ap.add_argument("--resolution", type=int, default=640)
    ap.add_argument("--epochs", type=int, default=100)
    ap.add_argument("--patience", type=int, default=15, help="the stop rule: epochs without a better score")
    ap.add_argument("--batch", default="auto", help="'auto': 8 on a GPU with room, fewer when it is short of memory")
    ap.add_argument("--workers", type=int, default=2)
    ap.add_argument("--seed", type=int, default=0, help="as the makers' commands (--seed=0)")
    ap.add_argument("--smoke", type=int, default=0, help="test: only N tiles per split, 1 epoch, nothing uploaded "
                                                         "(a big N = the whole set: the time of one epoch)")
    ap.add_argument("--smoke-epochs", type=int, default=1, help="test: epochs of a --smoke run (3 also runs the second stage)")
    ap.add_argument("--code", default=str(DEFAULT_CODE), help="D-FINE's code (setup_dfine.ps1 puts it there)")
    ap.add_argument("--weights", default=str(DEFAULT_WEIGHTS), help="D-FINE M's COCO weights")
    ap.add_argument("--self-check", action="store_true", help="only check D-FINE can load and run here")
    a = ap.parse_args()
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")
    if a.self_check:
        return self_check(a)

    use_case = a.use_case.strip().upper()
    if not use_case:
        sys.exit("--use-case is needed (e.g. PADDY)")
    model_id = a.model_id.strip().lower()
    if not tr.MODEL_ID.match(model_id):
        sys.exit(f"--model-id {a.model_id}: lower-case letters, digits and - only")
    if a.start_from.strip():
        sys.exit("D-FINE M can't continue from an earlier model yet: it always starts from D-FINE's own COCO weights. "
                 "Train it without a model to start from.")
    if a.resolution % 32 or not 320 <= a.resolution <= 1280:
        sys.exit(f"--resolution {a.resolution}: D-FINE needs a multiple of 32 from 320 to 1280")
    weights = Path(a.weights)
    started = datetime.now()
    stamp = started.strftime("%Y%m%d_%H%M")
    work = Path(a.work)
    work.mkdir(parents=True, exist_ok=True)
    tmp = work / "tmp"          # as train_rfdetr.py: the VM's per-session Temp folder can vanish during a run
    tmp.mkdir(exist_ok=True)
    tempfile.tempdir = str(tmp)
    os.environ["TMP"] = os.environ["TEMP"] = str(tmp)

    # 1. the dataset - found and checked before the slow imports, as train_rfdetr.py does
    cc = None
    if a.dataset:
        if not os.path.isfile(a.dataset):
            sys.exit(f"--dataset {a.dataset}: no such file")
        zip_path, dataset = Path(a.dataset), a.dataset
        m = tr.VERSION_ZIP.match(zip_path.name)
        version = a.version or (int(m.group(1)) if m else 0)
    else:
        cc = tr.container(a.sas_file)
        if cc is None:
            sys.exit(f"no key for the cloud: set AI_TRAINING_SAS, or save the Blob SAS URL in {a.sas_file}")
        dataset, version = tr.find_dataset(cc, use_case, a.version)
        done = None if a.smoke or a.overwrite else tr.already_trained(cc, f"models/{use_case}/v{version}", model_id)
        if done:
            what = f"a {MODEL_NAME} model" if done.endswith("/" + model_id) else "a model"
            sys.exit(f"{use_case} v{version} already has {what} ({done}/). Export a new version from MecWise, or add "
                     f"--overwrite to train it again")
        zip_path = tr.fetch(cc, dataset, work / "download" / f"{use_case}_v{version}.zip")
    run_folder = f"models/{use_case}/v{version}"
    out_dir = f"{run_folder}/{model_id}"
    label = f"{use_case} v{version}"

    # 2. can it be trained on? (the same checks and warnings as RF-DETR's)
    info = tr.look_at(zip_path)
    log(f"{label}: classes {', '.join(info['classes'])}; train {info['train']['tiles']} tiles / "
        f"{info['train']['boxes']} boxes, validation {info['val']['tiles']} tiles / {info['val']['boxes']} boxes")
    warnings = tr.check_trainable(info, label)
    for w in warnings:
        log(f"WARNING: {w}")
    if not weights.is_file():
        sys.exit(f"D-FINE M's starting weights are not at {weights}: run setup_dfine.ps1 on the VM (TRAIN_JOB.md)")

    commit = import_dfine(a.code)
    import faster_coco_eval
    import torch
    # D-FINE's CocoDetection skips FasterCocoDetection.__init__, which is where faster-coco-eval (1.8) stands in for
    # pycocotools; without this, torchvision asks for the real pycocotools, whose COCO the evaluator can't read
    faster_coco_eval.init_as_pycocotools()
    from src.core import YAMLConfig
    from src.core.yaml_utils import load_config
    from src.misc.dist_utils import setup_seed
    from src.solver import TASKS
    from src.solver.det_engine import evaluate, train_one_epoch
    on_gpu = torch.cuda.is_available()
    gpu = torch.cuda.get_device_name(0) if on_gpu else "none (CPU)"
    log(f"D-FINE code {commit[:12]}, torch {torch.__version__}, GPU {gpu}")
    if not on_gpu and not a.smoke:
        sys.exit("No GPU found. On the VM: check nvidia-smi, and that torch was installed from the cu126 index.")
    free_gb = 0.0
    if on_gpu:
        free, total = torch.cuda.mem_get_info()
        free_gb = free / 2**30
        log(f"GPU memory free {free_gb:.1f} of {total / 2**30:.1f} GB")
        if free_gb < MIN_FREE_GB and not a.smoke:
            log("WARNING: under 8 GB free - is Ollama still holding a model? Run: ollama ps")

    # 3. lay out (the export's own split), and the COCO files D-FINE reads
    data_dir = work / "dataset_dfine"
    names = tr.build_dataset(zip_path, data_dir, a.smoke)
    n_train, n_train_boxes = coco_json(data_dir / "train", names, data_dir / "train" / "_coco.json")
    n_val, n_val_boxes = coco_json(data_dir / "valid", names, data_dir / "valid" / "_coco.json")
    log(f"COCO files for D-FINE: train {n_train} tiles / {n_train_boxes} boxes, validation {n_val} tiles / {n_val_boxes} boxes")

    # 4. the makers' recipe, changed only where our set-up forces it
    ref_cfg = load_config(str(Path(a.code) / CONFIG), {})     # a fresh dict: load_config's default one is shared
    ref = reference(ref_cfg)
    batch = pick_batch(a.batch, on_gpu, free_gb)
    epochs = a.smoke_epochs if a.smoke else a.epochs
    v, changes = recipe(ref, epochs, n_train, batch, a.patience)
    run_dir = Path(a.run_dir) if a.run_dir else work / f"run_{use_case}_v{version}_{stamp}_{model_id}"
    run_dir.mkdir(parents=True, exist_ok=True)
    device = "cuda" if on_gpu else "cpu"
    over = overrides(ref_cfg, v, names, run_dir, data_dir, weights, device, on_gpu, a.workers, a.resolution)
    cfg = YAMLConfig(str(Path(a.code) / CONFIG), **over)
    (run_dir / "dfine_settings.json").write_text(json.dumps(
        {"model": MODEL_NAME, "dfine_code": commit, "config": str(CONFIG).replace("\\", "/"), "weights": weights.name,
         "recipe": v, "changes": changes, "merged_config": cfg.yaml_cfg}, indent=1, default=str), encoding="utf-8")
    for c in changes:
        log(f"recipe: {c}")

    # 5. train: D-FINE's own epoch and scoring functions; the epochs, stages and checkpoints as its fit()
    log(f"training {MODEL_NAME} at {a.resolution}px, up to {epochs} epochs, batch {batch}, from {weights.name}")
    setup_seed(a.seed)
    solver = TASKS[cfg.yaml_cfg["task"]](cfg)
    solver.train()              # the model with D-FINE M's COCO weights, the optimizer, the schedulers, the loaders
    stages = Stages(epochs, NO_AUG_EPOCHS, a.patience)
    metrics = MetricsFile(run_dir / "metrics.csv")
    files = {"1": run_dir / "best_stg1.pth", "2": run_dir / "best_stg2.pth"}
    for f in files.values():
        f.unlink(missing_ok=True)
    saved_at = {}                                    # "1" / "2" -> (epoch, mAP50) of the file's model
    loader, val_loader = solver.train_dataloader, solver.val_dataloader
    t0 = time.time()
    epoch, peak_gb = 0, None
    while True:
        if epoch == stages.start2 and epoch > 0:
            # D-FINE's second stage: back to the first stage's best model, heavy augmentation off
            if files["1"].exists():
                load_state(solver, files["1"])
            loader = restart_loader(loader, epoch)
            log(f"second stage from epoch {epoch + 1}: the best model so far, without heavy augmentation, for up to "
                f"{NO_AUG_EPOCHS} epochs" + (" (the stop rule)" if stages.stopped_early is not None else ""))
        elif epoch == 0:
            loader.set_epoch(0)
        te = time.time()
        stats = train_one_epoch(solver.model, solver.criterion, loader, solver.optimizer, solver.device, epoch,
                                use_wandb=False, epochs=epochs, max_norm=cfg.clip_max_norm, print_freq=cfg.print_freq,
                                ema=solver.ema, scaler=solver.scaler, lr_warmup_scheduler=solver.lr_warmup_scheduler,
                                writer=None, output_dir=None)
        if solver.lr_warmup_scheduler is None or solver.lr_warmup_scheduler.finished():
            solver.lr_scheduler.step()
        module = solver.ema.module if solver.ema else solver.model
        test_stats, _ = evaluate(module, solver.criterion, solver.postprocessor, val_loader, solver.evaluator,
                                 solver.device, epoch, False)
        coco = test_stats.get("coco_eval_bbox") or [0.0, 0.0]
        map50_95, map50 = float(coco[0]), float(coco[1])
        acts = stages.end_epoch(epoch, map50_95)
        for act in acts:
            if act in ("save1", "save2"):
                save_state(solver, files[act[-1]])
                saved_at[act[-1]] = (epoch, map50)
            elif act == "load1" and files["1"].exists():
                load_state(solver, files["1"])
        stage = "2" if stages.second(epoch) else "1"
        lr = solver.optimizer.param_groups[-1]["lr"]
        metrics.add(epoch, float(stats.get("loss", float("nan"))), map50, map50_95, lr, stage)
        if on_gpu and peak_gb is None:
            peak_gb = torch.cuda.max_memory_allocated() / 2**30
            log(f"GPU memory: the training used at most {peak_gb:.1f} GB")
        log(f"epoch {epoch + 1}/{epochs} (stage {stage}): loss {float(stats.get('loss', float('nan'))):.3f}, "
            f"mAP50 {map50:.3f}, mAP50-95 {map50_95:.3f}, {(time.time() - te) / 60:.1f} min"
            + (" - best so far" if any(x.startswith("save") for x in acts) else "")
            + (" - back to the first stage's best" if "load1" in acts else ""))
        if "stop1" in acts:
            log(f"no better score for {a.patience} epochs: the second stage starts with the next epoch")
        if stages.done(epoch):
            break
        epoch += 1
    epochs_run = epoch + 1
    train_min = round((time.time() - t0) / 60, 1)
    log(f"training done in {train_min} min ({epochs_run} epochs)")
    if a.smoke:
        log(f"smoke test: {epochs_run} epoch(s) on {n_train} tiles took {train_min} min, "
            f"{train_min / epochs_run:.2f} min per epoch" + (f", GPU memory at most {peak_gb:.1f} GB" if peak_gb else ""))

    # 6. the best model: stage 2's when it beat stage 1's (as D-FINE keeps it), its EMA weights
    best_key = "2" if files["2"].exists() else "1"
    if not files[best_key].exists():
        sys.exit(f"no best model was saved in {run_dir} - see the training output above")
    load_state(solver, files[best_key])
    best_epoch, own_map50 = saved_at[best_key]
    module = solver.ema.module if solver.ema else solver.model
    best = run_dir / WEIGHTS_NAME
    torch.save({"format": "mecwise-dfine-weights/1", "model": module.state_dict(), "classes": names,
                "num_classes": len(names), "resolution": a.resolution, "config": str(CONFIG).replace("\\", "/"),
                "dfine_code": commit, "epoch": best_epoch + 1}, best)
    model = module.deploy() if hasattr(module, "deploy") else module.eval()
    post = solver.postprocessor.deploy()

    # 7. score with train_rfdetr.py's code, keep the boxes for MecWise (boxes.json, with the tiles it lists)
    gts = tr.ground_truth(data_dir / "valid")
    log(f"scoring on {len(gts)} validation tiles")
    preds, secs = predict(model, post, data_dir / "valid", a.resolution, solver.device)
    rep = {"format": tr.REPORT_FORMAT, "use_case": use_case, "version": version, "dataset": dataset,
           "started": started.isoformat(timespec="seconds"), "gpu": gpu, "classes": names, "smoke": a.smoke,
           "data": {"train": info["train"], "val": info["val"]}, "warnings": warnings,
           "model": {"id": model_id, "name": MODEL_NAME, "type": "dfine", "variant": SIZE, "resolution": a.resolution,
                     "weights": WEIGHTS_NAME, "start_from": f"{MODEL_NAME}'s COCO weights ({weights.name})",
                     "dfine_code": commit, "torch": torch.__version__,
                     "epochs_run": epochs_run, "max_epochs": epochs, "patience": a.patience,
                     "best_epoch": best_epoch + 1, "second_stage_from": stages.start2 + 1,
                     "stopped_early": stages.stopped_early is not None,
                     "own_map50": round(own_map50, 4), "train_minutes": train_min,
                     "ms_per_tile": round(secs * 1000, 1), "gpu_memory_gb": round(peak_gb, 1) if peak_gb else None,
                     "recipe": v, "recipe_changes": changes},
           "score": tr.score(gts, preds, names)}
    boxes = tr.boxes_doc(use_case, version, model_id, names, gts, preds, data_dir / "valid",
                         rep["score"]["best_point"]["conf"])
    tile_dir = run_dir / "test_tiles"
    if tile_dir.exists():
        import shutil
        shutil.rmtree(tile_dir, ignore_errors=True)
    tile_dir.mkdir()
    for t in boxes["tiles"]:
        (tile_dir / t["tile"]).write_bytes((data_dir / "valid" / "images" / t["tile"]).read_bytes())
    log(f"boxes.json: {len(boxes['tiles'])} test tiles with labels or boxes (confidence {boxes['conf']} or more), "
        f"{boxes['tiles_left_out']} with neither left out")
    text = report_text(rep)
    print("\n" + text, flush=True)
    (run_dir / "boxes.json").write_text(json.dumps(boxes), encoding="utf-8")
    (run_dir / "report.json").write_text(json.dumps(rep, indent=2), encoding="utf-8")
    (run_dir / "report.txt").write_text(text, encoding="utf-8")

    # 8. upload - report.json last ("this model is done"), the test tiles first (as train_rfdetr.py)
    if cc is not None and not a.smoke:
        tr.upload_test_tiles(cc, f"{run_folder}/test_tiles", sorted(tile_dir.glob("*.jpg")))
        keep = [best, run_dir / "report.txt"]
        keep += [p for p in run_dir.iterdir() if p.suffix in (".json", ".txt", ".csv", ".log")
                 and p not in keep and p.name not in ("report.json", "boxes.json")]
        tr.upload(cc, out_dir, [p for p in keep if p.exists()] + [run_dir / "boxes.json", run_dir / "report.json"])
        log(f"model and report in ai-training/{out_dir}/")
    else:
        log(f"nothing uploaded ({'smoke test' if a.smoke else 'local dataset'}); results kept in {run_dir}")
    return 0


if __name__ == "__main__":     # needed on Windows: the data loader starts worker processes
    sys.exit(main())

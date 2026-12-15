"""Offline test of train_dfine.py (D-FINE M, phase 2 of several models per run, 7 Dec 2026): the parts that decide
something - the recipe's numbers, the two stages and the stop rule, the COCO files, metrics.csv as vm_train.py reads it,
the config overrides, the report text. No torch, no D-FINE code, no cloud: numpy, yaml and PIL only (as train_rfdetr.py).
The real thing (D-FINE's code training on CPU) is the smoke test: train_dfine.py --smoke 8 --smoke-epochs 3.

    <any Python with numpy, PyYAML and Pillow> train_dfine_offline_test.py
"""
import json
import shutil
import sys
import tempfile
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import train_dfine as td   # noqa: E402
import vm_train as vt   # noqa: E402

failures = []


def check(ok, what):
    print(("  ok    " if ok else "  FAIL  ") + what)
    if not ok:
        failures.append(what)


# the makers' merged config (configs/dfine/custom/dfine_hgnetv2_m_custom.yml and its includes), the parts used
MAKERS = {
    "epochs": 132,
    "optimizer": {"type": "AdamW", "lr": 0.00025, "betas": [0.9, 0.999], "weight_decay": 0.000125,
                  "params": [{"params": "^(?=.*backbone)(?!.*norm|bn).*$", "lr": 0.000025},
                             {"params": "^(?=.*backbone)(?=.*norm|bn).*$", "lr": 0.000025, "weight_decay": 0.0},
                             {"params": "^(?=.*(?:encoder|decoder))(?=.*(?:norm|bn|bias)).*$", "weight_decay": 0.0}]},
    "lr_warmup_scheduler": {"type": "LinearWarmup", "warmup_duration": 500},
    "ema": {"type": "ModelEMA", "decay": 0.9999, "warmups": 1000, "start": 0},
    "train_dataloader": {"total_batch_size": 32, "num_workers": 4,
                         "dataset": {"type": "CocoDetection", "img_folder": "/data/train", "ann_file": "/data/train.json",
                                     "transforms": {"type": "Compose",
                                                    "ops": [{"type": "RandomPhotometricDistort", "p": 0.5},
                                                            {"type": "Resize", "size": [640, 640]},
                                                            {"type": "ConvertPILImage", "dtype": "float32", "scale": True}],
                                                    "policy": {"name": "stop_epoch", "epoch": 120,
                                                               "ops": ["RandomPhotometricDistort"]}}},
                         "collate_fn": {"type": "BatchImageCollateFunction", "base_size": 640, "base_size_repeat": 6,
                                        "stop_epoch": 120, "ema_restart_decay": 0.9999}},
    "val_dataloader": {"total_batch_size": 64,
                       "dataset": {"type": "CocoDetection", "transforms": {"type": "Compose", "ops": [
                           {"type": "Resize", "size": [640, 640]}, {"type": "ConvertPILImage"}]}}},
}


def test_recipe():
    ref = td.reference(MAKERS)
    check(ref == {"epochs": 132, "lr": 0.00025, "group_lrs": [0.000025, 0.000025, None], "warmup_steps": 500,
                  "ema_decay": 0.9999, "ema_warmups": 1000, "batch": 32},
          "the makers' numbers are read from their config: " + json.dumps(ref))
    v, changes = td.recipe(ref, 100, 546, 8, 15)
    # 546 tiles / 8 = 68 steps an epoch; 100 epochs = 6,800 steps = 1.39% of the makers' 132 x 3,696 = 487,872
    check(v["steps_per_epoch"] == 68 and abs(v["lr"] - 0.0000625) < 1e-12 and v["group_lrs"] == [0.00000625, 0.00000625, None],
          "batch 8 instead of 32: learning rates x 1/4 (6.25e-05, backbone 6.25e-06), the group without one keeps none")
    check(v["warmup_steps"] == 7 and v["ema_warmups"] == 14 and v["ema_decay"] == 0.992825,
          f"the warm-ups and the EMA keep their share of the training: warm-up {v['warmup_steps']}, EMA warm-up "
          f"{v['ema_warmups']}, decay {v['ema_decay']} (an EMA memory of about 139 steps, 2 epochs, as theirs ~2.7)")
    check(v["second_stage_from"] == 88 and v["epochs"] == 100 and v["patience"] == 15,
          "second stage planned for the last 12 of 100 epochs (from epoch 88, 0-based)")
    check(len(changes) == 3 and "linear scaling" in changes[0] and "6.25e-05" in changes[0]
          and "500 -> 7 steps" in changes[1] and "546 tiles x 100 epochs" in changes[1] and "stop rule" in changes[2],
          "the changes in words, for report.json: " + changes[1][:90])
    v, _ = td.recipe(ref, 1, 8, 2, 15)
    check(v["warmup_steps"] == 1 and v["ema_warmups"] == 1 and v["ema_decay"] == 0.0 and v["second_stage_from"] == 1,
          "a tiny smoke run: at least 1 warm-up step, the EMA follows the model, no second stage in 1 epoch")
    check(td.pick_batch("auto", True, 14.6) == 8 and td.pick_batch("auto", True, 7.0) == 4 and td.pick_batch("auto", True, 3.0) == 2
          and td.pick_batch("auto", False, 0) == 2 and td.pick_batch("6", True, 14) == 6,
          "batch: 8 on a free T4, 4 or 2 when something else holds memory, 2 on a CPU, or the number given")


def test_stages():
    s = td.Stages(100)
    acts = [s.end_epoch(e, 0.1 + e * 0.001) for e in range(88)]
    check(s.start2 == 88 and all(a == ["save1"] for a in acts) and s.stopped_early is None and not s.done(86),
          "always improving: best_stg1 saved each epoch, the second stage still planned at epoch 88")
    check(s.second(88) and s.end_epoch(88, 0.5) == ["save2"] and s.end_epoch(89, 0.4) == ["load1"],
          "second stage: a better epoch saves best_stg2; one that isn't goes back to best_stg1 (D-FINE's rule)")
    check(s.end_epoch(90, 0.3) == [] and s.end_epoch(91, 0.35) == [] and s.end_epoch(92, 0.2) == ["load1"],
          "...the epoch after a load-back starts a fresh comparison (no load-back), as D-FINE's best_stat reset does")
    check(not s.done(98) and s.done(99), "100 epochs: the last one ends the run")

    s = td.Stages(100, patience=15)
    for e in range(10):
        s.end_epoch(e, 0.1 + e * 0.01)                # better until epoch 9 (0.19)
    acts = [s.end_epoch(e, 0.15) for e in range(10, 25)]
    check(acts[-1] == ["stop1"] and s.start2 == 25 and s.stopped_early == 24 and all(a == [] for a in acts[:-1]),
          "15 epochs without a better score (10-24): the first stage ends, the second starts at epoch 25")
    check(not s.done(35) and s.done(36), "...and lasts its 12 epochs (25-36): 37 epochs in all, not 100")
    s = td.Stages(100, patience=15)
    for e in range(30):
        s.end_epoch(e, 0.2 + (0.0005 if e % 2 else 0))   # wobbles by less than 0.001
    check(s.stopped_early == 15, "a score that only wobbles (less than 0.001 better) doesn't count as better: stops at 15")
    s = td.Stages(20, patience=15)
    acts = [s.end_epoch(e, 0.3) for e in range(8)]
    check(s.start2 == 8 and s.stopped_early is None and "stop1" not in sum(acts, []),
          "20 epochs: the second stage is planned at 8 anyway; the stop rule never moves it later")
    s = td.Stages(3)
    check(s.start2 == 1 and s.end_epoch(0, 0.0) == ["save1"],
          "a 3-epoch smoke run: stage 2 from epoch 1; epoch 0 always saves best_stg1 (even at 0.0), so stage 2 has one")
    s = td.Stages(1)
    check(s.end_epoch(0, 0.1) == ["save1"] and s.done(0), "1 epoch: saved, done")


def test_coco_and_metrics():
    tmp = Path(tempfile.mkdtemp())
    try:
        split = tmp / "train"
        (split / "images").mkdir(parents=True)
        (split / "labels").mkdir()
        for name in ("a", "b"):
            Image.new("RGB", (640, 480)).save(split / "images" / f"{name}.jpg")
        (split / "labels" / "a.txt").write_text("1 0.5 0.5 0.25 0.5\n2 0.99 0.5 0.1 0.1\n0 0.5 0.5 0 0.1\n", encoding="utf-8")
        n, boxes = td.coco_json(split, ["white_panicle", "pest_damage", "brown_spot"], tmp / "c.json")
        doc = json.loads((tmp / "c.json").read_text(encoding="utf-8"))
        a = doc["annotations"]
        check(n == 2 and boxes == 2 and [i["file_name"] for i in doc["images"]] == ["a.jpg", "b.jpg"]
              and doc["images"][0] == {"id": 1, "file_name": "a.jpg", "width": 640, "height": 480},
              "2 tiles (b has no labels: a tile without boxes), ids from 1, sizes from the pictures")
        check(a[0]["category_id"] == 1 and a[0]["bbox"] == [240.0, 120.0, 160.0, 240.0] and a[0]["area"] == 38400.0
              and a[0]["iscrowd"] == 0 and a[0]["image_id"] == 1,
              "YOLO (centre, size, 0-1) -> pixels [x, y, w, h], class number = category id (0-based)")
        check(abs(a[1]["bbox"][0] + a[1]["bbox"][2] - 640.0) < 0.01 and abs(a[1]["bbox"][2] - 38.4) < 0.01,
              "a box over the tile's edge is cut to the tile")
        check([c["id"] for c in doc["categories"]] == [0, 1, 2] and doc["categories"][2]["name"] == "brown_spot",
              "a zero-width box is left out; categories 0-2 by name")

        m = td.MetricsFile(tmp / "metrics.csv")
        m.add(0, 49.35, 0.012, 0.004, 6.25e-5, "1")
        m.add(1, 31.2, 0.25, 0.11, 6.25e-5, "1")
        hist = vt.read_history(tmp / "metrics.csv")
        check(hist == [{"epoch": 1, "train_loss": 49.35, "map50": 0.012}, {"epoch": 2, "train_loss": 31.2, "map50": 0.25}],
              "metrics.csv reads in vm_train.py as RF-DETR's does: epochs from 1, loss, mAP50 per epoch")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def test_overrides_and_report():
    v, changes = td.recipe(td.reference(MAKERS), 100, 546, 8, 15)
    o = td.overrides(MAKERS, v, ["a", "b", "c"], Path(r"C:\w\run"), Path(r"C:\w\data"), Path(r"C:\d\w.pth"),
                     "cuda", True, 2, 640)
    tl, vl = o["train_dataloader"], o["val_dataloader"]
    check(o["num_classes"] == 3 and o["remap_mscoco_category"] is False and o["tuning"] == r"C:\d\w.pth"
          and o["HGNetv2"] == {"pretrained": False} and o["use_amp"] is True and o["epochs"] == 100,
          "3 classes as they are, from the weights file (no backbone download), mixed precision on the GPU")
    check(o["optimizer"]["lr"] == v["lr"] and [g.get("lr") for g in o["optimizer"]["params"]] == [6.25e-06, 6.25e-06, None]
          and o["optimizer"]["params"][0]["params"] == MAKERS["optimizer"]["params"][0]["params"]
          and MAKERS["optimizer"]["params"][0]["lr"] == 0.000025,
          "the optimizer's groups in full (a list is replaced whole), only their learning rates changed; the makers' left as they were")
    check(tl["total_batch_size"] == 8 and tl["persistent_workers"] is True and tl["num_workers"] == 2
          and tl["dataset"]["ann_file"] == r"C:\w\data\train\_coco.json"
          and tl["dataset"]["transforms"] == {"policy": {"epoch": 88}} and tl["collate_fn"]["stop_epoch"] == 88
          and vl["total_batch_size"] == 8 and vl["dataset"]["img_folder"] == r"C:\w\data\valid\images",
          "batches of 8, workers kept, our COCO files, heavy augmentation and multi-scale planned off from epoch 88")
    o = td.overrides(MAKERS, v, ["a"], Path("r"), Path("d"), Path("w"), "cpu", False, 0, 960)
    ops = o["train_dataloader"]["dataset"]["transforms"]["ops"]
    check(o["use_amp"] is False and o["eval_spatial_size"] == [960, 960] and o["train_dataloader"]["persistent_workers"] is False
          and [op["size"] for op in ops if op["type"] == "Resize"] == [[960, 960]]
          and o["train_dataloader"]["collate_fn"]["base_size"] == 960 and o["val_dataloader"]["total_batch_size"] == 2,
          "another tile size (the makers' 'Customizing Input Size'): the Resize ops, the base size, the evaluation size")
    rep = {"use_case": "PADDY", "version": 11, "dataset": "datasets/PADDY/v11.zip", "started": "2026-12-07T11:00:00",
           "gpu": "Tesla T4", "classes": ["a"], "smoke": 0, "warnings": [],
           "data": {"train": {"tiles": 546, "boxes": 1187, "per_class": {"a": 1187}},
                    "val": {"tiles": 42, "boxes": 130, "per_class": {"a": 130}}},
           "model": {"id": "dfine-m", "name": "D-FINE M", "variant": "m", "resolution": 640, "epochs_run": 37,
                     "train_minutes": 31.5, "ms_per_tile": 38.2, "own_map50": 0.47, "recipe_changes": changes,
                     "second_stage_from": 26, "stopped_early": True, "best_epoch": 30},
           "score": {"mAP50": 0.48, "mAP50_95": 0.21, "classes": {"a": {"val_boxes": 130, "mAP50": 0.48, "mAP50_95": 0.21}},
                     "best_point": {"found": 50, "of": 130, "wrong": 40, "conf": 0.31}}}
    text = td.report_text(rep)
    check(text.splitlines()[1].startswith("D-FINE M at 640 px, 37 epochs") and "D-FINE's own scorer said mAP50 0.47" in text
          and "RF-DETR" not in text and "started at epoch 26 - the stop rule; the best model is from epoch 30" in text
          and "linear scaling" in text, "report.txt: D-FINE's name and scorer, the recipe changes, the stages")


def main():
    print("the recipe")
    test_recipe()
    print("the two stages and the stop rule")
    test_stages()
    print("the COCO files and metrics.csv")
    test_coco_and_metrics()
    print("the config overrides and the report")
    test_overrides_and_report()
    print("\nALL CHECKS PASSED" if not failures else f"\n{len(failures)} CHECK(S) FAILED")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())

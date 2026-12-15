"""Prepare clean tiles / Label Studio tasks and export only reviewed annotations."""
import argparse
import csv
import hashlib
import json
import math
import random
import shutil
import zipfile
from collections import Counter
from pathlib import Path
from urllib.parse import quote

from PIL import Image

from audit_images import oriented, contact_sheet

CLASSES = ["yellowing", "leaf_curl", "mosaic_like"]
ROOT = Path(__file__).resolve().parent


def read_csv(path):
    with Path(path).open(encoding="utf-8-sig", newline="") as handle:
        return list(csv.DictReader(handle))


def write_csv(path, rows):
    with Path(path).open("w", encoding="utf-8-sig", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)


def starts(length, size, overlap):
    if size < 32 or not 0 <= overlap < 0.75:
        raise ValueError("Tile size must be >=32 and overlap must be in [0, 0.75)")
    if length <= size:
        return [0]
    # Spread the end adjustment across the grid to avoid almost-identical last tiles.
    steps = math.ceil((length - size) / (size * (1 - overlap)))
    return [round(i * (length - size) / steps) for i in range(steps + 1)]


def prepare(args):
    rows = read_csv(args.manifest)
    if args.frames:
        requested = set(args.frames.split(","))
        found = {r["image_id"] for r in rows}
        if requested - found:
            raise ValueError(f"Unknown frames: {requested - found}")
        rows = [r for r in rows if r["image_id"] in requested]
    rows = [r for r in rows if r["decode_ok"] == "True" and r["quality_status"] != "exclude" and not r["duplicate_of"]]
    if not rows:
        raise ValueError("No eligible frames")
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / "images").mkdir()
    write_csv(args.out / "frames.csv", rows)
    tiles, tasks, contact = [], [], []
    for row in rows:
        source = Path(row["source_path"])
        if hashlib.sha256(source.read_bytes()).hexdigest() != row["sha256"]:
            raise ValueError(f"Source changed since audit: {source}. Re-audit.")
        image = oriented(source)
        roi = [0, 0, image.width, image.height]
        values = [row[k] for k in ("roi_x1", "roi_y1", "roi_x2", "roi_y2")]
        if any(values):
            if not all(values):
                raise ValueError("All four ROI coordinates are required")
            roi = list(map(int, values))
            if not (0 <= roi[0] < roi[2] <= image.width and 0 <= roi[1] < roi[3] <= image.height):
                raise ValueError(f"Invalid ROI for {row['image_id']}")
        windows = [(x + roi[0], y + roi[1]) for y in starts(roi[3] - roi[1], args.size, args.overlap)
                   for x in starts(roi[2] - roi[0], args.size, args.overlap)]
        if args.sample_per_frame:
            rng = random.Random(f"{args.seed}:{row['sha256']}")
            windows = sorted(rng.sample(windows, min(args.sample_per_frame, len(windows))))
        for x, y in windows:
            tile_id = f"{row['image_id']}_{row['sha256'][:10]}_x{x}_y{y}"
            crop = image.crop((x, y, min(x + args.size, roi[2]), min(y + args.size, roi[3])))
            path = args.out / "images" / f"{tile_id}.jpg"
            crop.save(path, quality=95, subsampling=0)  # Clean pixels; no grid or boxes in training.
            tile = dict(tile_id=tile_id, image_id=row["image_id"], image=f"images/{tile_id}.jpg",
                        x=x, y=y, width=crop.width, height=crop.height,
                        source_sha256=row["sha256"], tile_sha256=hashlib.sha256(path.read_bytes()).hexdigest())
            tiles.append(tile)
            tasks.append({"data": {"image": "/data/local-files/?d=" + quote(tile["image"], safe="/"),
                                    "tile_id": tile_id, "source_frame": row["filename"],
                                    "ai_review_notes": "No AI proposals. Inspect all visible leaves."}})
            contact.append(dict(source_path=str(path), image_id=row["image_id"], filename="tile" + tile_id,
                                width=crop.width, height=crop.height, suggested_burst=f"x{x}, y{y}"))
    manifest = dict(version=1, classes=CLASSES, tile_size=args.size, overlap=args.overlap, tiles=tiles)
    (args.out / "tiles.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    (args.out / "tasks.json").write_text(json.dumps(tasks, indent=2), encoding="utf-8")
    shutil.copy2(ROOT / "label_config.xml", args.out / "label_config.xml")
    # A separate port and database keep this project apart from the previous Label Studio work.
    (args.out / "start_review.ps1").write_text(
        "$env:LABEL_STUDIO_LOCAL_FILES_SERVING_ENABLED = 'true'\n"
        "$env:LABEL_STUDIO_LOCAL_FILES_DOCUMENT_ROOT = $PSScriptRoot\n"
        "& 'C:\\yolo\\venv\\Scripts\\label-studio.exe' start --port 8081 --data-dir (Join-Path $PSScriptRoot 'label_studio_data')\n",
        encoding="utf-8")
    for start in range(0, min(len(contact), 50), 25):
        contact_sheet(contact[start:start + 25], args.out / f"tiles_contact_{start // 25 + 1:02d}.jpg")
    print(f"Prepared {len(tiles)} UNREVIEWED tiles from {len(rows)} frames in {args.out}")
    print("Import tasks.json and use label_config.xml in Label Studio. No training labels exist yet.")


def rectangle(value, classes):
    labels = value.get("rectanglelabels", [])
    if len(labels) != 1 or labels[0] not in classes:
        raise ValueError(f"Expected one enabled symptom, got {labels}")
    if float(value.get("rotation", 0)) != 0:
        raise ValueError("Rotated boxes are not supported; redraw axis-aligned")
    x, y, w, h = (float(value[k]) / 100 for k in ("x", "y", "width", "height"))
    if not all(math.isfinite(v) for v in (x, y, w, h)) or not (0 <= x < 1 and 0 <= y < 1 and w > 0 and h > 0 and x + w <= 1.000001 and y + h <= 1.000001):
        raise ValueError(f"Out-of-image/invalid box: {value}")
    w, h = min(w, 1 - x), min(h, 1 - y)
    return classes.index(labels[0]), x + w / 2, y + h / 2, w, h


def reviewed_annotation(task, classes):
    annotations = [a for a in task.get("annotations", []) if not a.get("was_cancelled", False)]
    if not annotations:
        return None
    if len(annotations) != 1:
        raise ValueError("Multiple annotations on a task: resolve to one reviewed annotation before export")
    result = annotations[0].get("result", [])
    reviews = [r["value"]["choices"] for r in result if r.get("from_name") == "review" and r.get("type") == "choices"]
    if len(reviews) != 1 or len(reviews[0]) != 1:
        raise ValueError("Every submitted annotation needs an explicit review choice")
    state = reviews[0][0]
    if state == "exclude":
        return None
    if state not in {"approved_positive", "approved_negative"}:
        raise ValueError(f"Unknown review state {state}")
    boxes = [rectangle(r["value"], classes) for r in result if r.get("type") == "rectanglelabels" and r.get("from_name") == "symptom"]
    if (state == "approved_positive") != bool(boxes):
        raise ValueError("Positive requires boxes; negative requires no boxes")
    if len(boxes) != len(set(boxes)):
        raise ValueError("Duplicate boxes found")
    for i, a in enumerate(boxes):
        for b in boxes[i + 1:]:
            if a[0] != b[0] and max(abs(v - u) for v, u in zip(a[1:], b[1:])) < 0.001:
                raise ValueError("The same leaf has multiple class boxes. Use the dominant symptom policy.")
    return state, boxes


def export(args):
    info = json.loads((args.project / "tiles.json").read_text(encoding="utf-8"))
    classes = args.classes.split(",") if args.classes else info["classes"]
    if len(classes) != len(set(classes)) or not classes or any(c not in CLASSES for c in classes):
        raise ValueError("Invalid class selection")
    tiles = {t["tile_id"]: t for t in info["tiles"]}
    frames = {r["image_id"]: r for r in read_csv(args.project / "frames.csv")}
    tasks = json.loads(args.annotations.read_text(encoding="utf-8"))
    if not isinstance(tasks, list):
        raise ValueError("Use Label Studio's full JSON export, not JSON-MIN or YOLO export")
    accepted, seen = [], set()
    ownership = {key: {} for key in ("group", "source", "tile")}
    counts = {s: Counter() for s in ("train", "val", "test")}
    class_counts = {s: Counter() for s in counts}
    for task in tasks:
        tile_id = task["data"]["tile_id"]
        if tile_id in seen or tile_id not in tiles:
            raise ValueError(f"Duplicate or unknown tile: {tile_id}")
        seen.add(tile_id)
        annotation = reviewed_annotation(task, classes)
        if annotation is None:
            continue
        state, boxes = annotation
        tile = tiles[tile_id]
        frame = frames[tile["image_id"]]
        split, group = frame["split"].strip(), frame["group_id"].strip()
        if split not in counts or not group or group.lower() in {"unassigned", "unknown"}:
            raise ValueError(f"Assign a real group_id and train/val/test split in frames.csv for {frame['image_id']}")
        if frame["quality_status"] == "exclude":
            raise ValueError(f"Excluded source was approved: {frame['image_id']}")
        for key, identifier in (("group", group), ("source", tile["source_sha256"]), ("tile", tile["tile_sha256"])):
            previous = ownership[key].setdefault(identifier, split)
            if previous != split:
                raise ValueError(f"Data leakage: {key} {identifier} occurs in {previous} and {split}")
        image_path = args.project / tile["image"]
        if hashlib.sha256(image_path.read_bytes()).hexdigest() != tile["tile_sha256"]:
            raise ValueError(f"Tile changed after preparation: {tile_id}")
        with Image.open(image_path) as image:
            if image.size != (tile["width"], tile["height"]):
                raise ValueError("Tile dimensions changed")
        counts[split]["images"] += 1
        counts[split]["boxes"] += len(boxes)
        counts[split]["negatives"] += state == "approved_negative"
        class_counts[split].update(classes[b[0]] for b in boxes)
        accepted.append((tile, frame, state, boxes))
    if not counts["train"]["images"] or not counts["val"]["images"]:
        raise ValueError("Need reviewed images in independent train AND val groups. Unreviewed AI predictions do not count.")
    for split in ("train", "val"):
        missing = set(classes) - class_counts[split].keys()
        if missing:
            raise ValueError(f"No reviewed {split} examples for {sorted(missing)}. Collect examples or explicitly narrow --classes.")
    if args.out.exists() or args.out.with_suffix(".zip").exists():
        raise ValueError("Output or ZIP already exists; use a new version name")
    args.out.mkdir(parents=True)
    provenance = []
    for split in counts:
        (args.out / "images" / split).mkdir(parents=True)
        (args.out / "labels" / split).mkdir(parents=True)
    for tile, frame, state, boxes in accepted:
        split, stem = frame["split"].strip(), tile["tile_id"]
        shutil.copy2(args.project / tile["image"], args.out / "images" / split / f"{stem}.jpg")
        lines = [f"{b[0]} " + " ".join(f"{v:.7f}" for v in b[1:]) for b in boxes]
        (args.out / "labels" / split / f"{stem}.txt").write_text("\n".join(lines) + ("\n" if lines else ""), encoding="utf-8")
        provenance.append(dict(tile_id=stem, source_frame=frame["filename"], source_sha256=tile["source_sha256"],
                               group_id=frame["group_id"].strip(), split=split, review_state=state,
                               x=tile["x"], y=tile["y"], width=tile["width"], height=tile["height"],
                               source_latitude=frame["latitude"], source_longitude=frame["longitude"]))
    lines = ["path: /content/chilli_dataset"]
    lines += [f"{s}: images/{s}" for s in counts if counts[s]["images"]]
    lines += ["names: " + json.dumps(classes)]
    (args.out / "data.yaml").write_text("\n".join(lines) + "\n", encoding="utf-8")
    summary = dict(classes=classes, counts=counts, class_counts=class_counts,
                   groups={s: sorted(g for g, value in ownership["group"].items() if value == s) for s in counts},
                   tile_size=info["tile_size"], overlap=info["overlap"],
                   note="Reviewed symptoms, not confirmed disease diagnoses. Independence depends on correct group assignments.")
    (args.out / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    write_csv(args.out / "provenance.csv", provenance)
    with zipfile.ZipFile(args.out.with_suffix(".zip"), "x", zipfile.ZIP_DEFLATED) as archive:
        for path in args.out.rglob("*"):
            if path.is_file():
                archive.write(path, path.relative_to(args.out))
    print(json.dumps(summary, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    prep = commands.add_parser("prepare")
    prep.add_argument("--manifest", type=Path, required=True)
    prep.add_argument("--out", type=Path, required=True)
    prep.add_argument("--frames", default="")
    prep.add_argument("--size", type=int, default=1024)
    prep.add_argument("--overlap", type=float, default=0.2, help="Minimum overlap; edge fitting may increase it")
    prep.add_argument("--sample-per-frame", type=int, default=0, help="0 keeps every tile")
    prep.add_argument("--seed", type=int, default=17)
    exp = commands.add_parser("export")
    exp.add_argument("--project", type=Path, required=True)
    exp.add_argument("--annotations", type=Path, required=True)
    exp.add_argument("--out", type=Path, required=True)
    exp.add_argument("--classes", default="")
    args = parser.parse_args()
    if getattr(args, "sample_per_frame", 0) < 0:
        parser.error("sample-per-frame cannot be negative")
    try:
        (prepare if args.command == "prepare" else export)(args)
    except (ValueError, KeyError, OSError) as error:
        parser.exit(1, f"STOP: {error}\n")


if __name__ == "__main__":
    main()

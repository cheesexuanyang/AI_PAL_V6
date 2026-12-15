"""Run trained YOLOv8 on clean native-scale crops, map boxes back, and merge duplicates."""
import argparse
import json
import os
from pathlib import Path

import numpy as np
from PIL import ImageDraw

from audit_images import EXTENSIONS, metadata, oriented
from dataset import starts


def merge_boxes(boxes, threshold=0.45):
    """Class-wise NMS in original-image coordinates; rows: x1,y1,x2,y2,score,class."""
    if not boxes:
        return []
    array = np.asarray(boxes, dtype=float)
    kept = []
    for cls in sorted(set(array[:, 5])):
        indices = np.flatnonzero(array[:, 5] == cls)
        indices = indices[np.argsort(-array[indices, 4])]
        while len(indices):
            current = indices[0]
            kept.append(array[current].tolist())
            rest = indices[1:]
            if not len(rest):
                break
            a, b = array[current], array[rest]
            widths = np.maximum(0, np.minimum(a[2], b[:, 2]) - np.maximum(a[0], b[:, 0]))
            heights = np.maximum(0, np.minimum(a[3], b[:, 3]) - np.maximum(a[1], b[:, 1]))
            intersection = widths * heights
            union = (a[2]-a[0])*(a[3]-a[1]) + (b[:, 2]-b[:, 0])*(b[:, 3]-b[:, 1]) - intersection
            indices = rest[intersection / np.maximum(union, 1e-9) <= threshold]
    return sorted(kept, key=lambda b: -b[4])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--weights", type=Path, required=True)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--size", type=int, default=1024)
    parser.add_argument("--overlap", type=float, default=0.2)
    parser.add_argument("--conf", type=float, default=0.25, help="Initial value; choose operating point on validation")
    parser.add_argument("--iou", type=float, default=0.45)
    parser.add_argument("--device", default="cpu")
    args = parser.parse_args()
    if not args.weights.is_file():
        parser.error("Provide your trained best.pt file")
    if not 0 <= args.conf <= 1 or not 0 < args.iou < 1:
        parser.error("Invalid confidence or IoU")
    starts(args.size, args.size, args.overlap)
    files = [args.source] if args.source.is_file() else sorted(p for p in args.source.rglob("*") if p.suffix.lower() in EXTENSIONS)
    if not files:
        parser.error("No input images")
    args.out.mkdir(parents=True, exist_ok=False)
    os.environ.setdefault("YOLO_CONFIG_DIR", str(args.out / "ultralytics_config"))
    from ultralytics import YOLO
    model = YOLO(str(args.weights))
    for index, path in enumerate(files, 1):
        image = oriented(path)
        boxes = []
        for y in starts(image.height, args.size, args.overlap):
            for x in starts(image.width, args.size, args.overlap):
                crop = image.crop((x, y, min(x + args.size, image.width), min(y + args.size, image.height)))
                result = model.predict(crop, imgsz=args.size, conf=args.conf, iou=args.iou,
                                       device=args.device, verbose=False)[0]
                for xyxy, score, cls in zip(result.boxes.xyxy.cpu().tolist(), result.boxes.conf.cpu().tolist(), result.boxes.cls.cpu().tolist()):
                    boxes.append([xyxy[0]+x, xyxy[1]+y, xyxy[2]+x, xyxy[3]+y, score, int(cls)])
        merged = merge_boxes(boxes, args.iou)
        report = dict(source=str(path.resolve()), width=image.width, height=image.height,
                      metadata=metadata(path), coordinate_system="EXIF-oriented full-image pixel xyxy",
                      tile_size=args.size, overlap=args.overlap, confidence=args.conf, nms_iou=args.iou,
                      findings=[dict(label=model.names[int(b[5])], box=b[:4], confidence=b[4]) for b in merged],
                      note="Visible symptoms, not confirmed disease. GPS is the source photo location, not individual leaf coordinates.")
        name = f"{index:04d}_{path.stem}"
        (args.out / f"{name}.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
        draw = ImageDraw.Draw(image)
        for b in merged:
            draw.rectangle(b[:4], outline="#ff6600", width=4)
            draw.text((b[0]+4, b[1]+4), f"{model.names[int(b[5])]} {b[4]:.2f}", fill="#ff6600")
        image.save(args.out / f"{name}.jpg", quality=95)
        print(f"{path.name}: {len(merged)} merged findings")


if __name__ == "__main__":
    main()

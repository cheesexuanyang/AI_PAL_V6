"""Read-only source audit; creates a manifest and contact sheets in a NEW folder."""
import argparse
import csv
import hashlib
import json
import re
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont, ImageOps

EXTENSIONS = {".jpg", ".jpeg", ".png", ".tif", ".tiff", ".webp"}


def oriented(path):
    with Image.open(path) as raw:
        raw.load()  # Do not enable LOAD_TRUNCATED_IMAGES.
        return ImageOps.exif_transpose(raw).convert("RGB")


def gps_number(values, ref):
    value = float(values[0]) + float(values[1]) / 60 + float(values[2]) / 3600
    return -value if ref in ("S", "W", b"S", b"W") else value


def metadata(path):
    with Image.open(path) as raw:
        exif = raw.getexif()
        detail = exif.get_ifd(34665) if 34665 in exif else {}
        gps = exif.get_ifd(34853) if 34853 in exif else {}
        result = {"camera": str(exif.get(272, "")),
                  "capture_time_exif": str(detail.get(36867, exif.get(306, ""))),
                  "latitude": "", "longitude": ""}
        if all(key in gps for key in (1, 2, 3, 4)):
            result.update(latitude=gps_number(gps[2], gps[1]),
                          longitude=gps_number(gps[4], gps[3]))
        return result


def contact_sheet(rows, output, columns=5):
    cell_w, cell_h = 400, 340
    sheet = Image.new("RGB", (columns * cell_w, ((len(rows) + columns - 1) // columns) * cell_h), "#f3f4f6")
    draw = ImageDraw.Draw(sheet)
    try:
        font = ImageFont.truetype("arial.ttf", 15)
    except OSError:
        font = ImageFont.load_default()
    for i, row in enumerate(rows):
        x, y = i % columns * cell_w, i // columns * cell_h
        try:
            thumb = oriented(row["source_path"])
            thumb.thumbnail((cell_w - 10, 292))
            sheet.paste(thumb, (x + 5, y + 5))
        except (OSError, ValueError):
            draw.text((x + 5, y + 50), "IMAGE DECODE FAILED", fill="red", font=font)
        draw.text((x + 5, y + 297), f"{row['image_id']}  {row['filename'][4:20]}", fill="black", font=font)
        draw.text((x + 5, y + 317), f"{row['width']} x {row['height']}  {row['suggested_burst']}", fill="black", font=font)
    sheet.save(output, quality=90)


def audit(source, output):
    files = sorted(p for p in source.rglob("*") if p.is_file() and p.suffix.lower() in EXTENSIONS)
    if not files:
        raise ValueError(f"No images found in {source}")
    output.mkdir(parents=True, exist_ok=False)
    rows, hashes = [], {}
    for i, path in enumerate(files, 1):
        data = path.read_bytes()
        sha = hashlib.sha256(data).hexdigest()
        stamp = re.search(r"_(\d{13})$", path.stem)
        timestamp = int(stamp[1]) / 1000 if stamp else None
        row = dict(image_id=f"img{i:03d}", filename=path.name, source_path=str(path.resolve()),
                   sha256=sha, bytes=len(data), width="", height="", decode_ok=False,
                   jpeg_eoi_present=path.suffix.lower() not in {".jpg", ".jpeg"} or b"\xff\xd9" in data,
                   jpeg_trailing_bytes=len(data) - data.rfind(b"\xff\xd9") - 2 if path.suffix.lower() in {".jpg", ".jpeg"} and b"\xff\xd9" in data else 0,
                   duplicate_of=hashes.get(sha, ""), sharpness_proxy="",
                   filename_time_utc=datetime.fromtimestamp(timestamp, timezone.utc).isoformat() if timestamp else "",
                   suggested_burst="", camera="", capture_time_exif="", latitude="", longitude="",
                   quality_status="unreviewed", roi_x1="", roi_y1="", roi_x2="", roi_y2="",
                   group_id="", split="", review_notes="", error="")
        hashes.setdefault(sha, row["image_id"])
        try:
            image = oriented(path)
            row.update(width=image.width, height=image.height, decode_ok=True)
            gray = np.asarray(image.resize((512, 384)).convert("L"), dtype=float)
            lap = gray[1:-1, :-2] + gray[1:-1, 2:] + gray[:-2, 1:-1] + gray[2:, 1:-1] - 4 * gray[1:-1, 1:-1]
            row["sharpness_proxy"] = round(float(lap.var()), 2)
            row.update(metadata(path))
        except Exception as error:
            row["error"] = str(error)
        rows.append(row)
    previous, burst = None, 0
    for row in sorted(rows, key=lambda r: r["filename_time_utc"]):
        if not row["filename_time_utc"]:
            row["suggested_burst"] = "unknown"
            continue
        current = datetime.fromisoformat(row["filename_time_utc"])
        if previous is None or (current - previous).total_seconds() > 300:
            burst += 1
        row["suggested_burst"] = f"burst_{burst:02d}"
        previous = current
    with (output / "manifest.csv").open("w", encoding="utf-8-sig", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    summary = dict(source=str(source.resolve()), images=len(rows),
                   dimensions=dict(Counter(f"{r['width']}x{r['height']}" for r in rows)),
                   decode_failures=sum(not r["decode_ok"] for r in rows),
                   jpeg_without_eoi_marker=sum(not r["jpeg_eoi_present"] for r in rows),
                   jpeg_with_trailing_bytes=sum(r["jpeg_trailing_bytes"] > 0 for r in rows),
                   exact_duplicates=sum(bool(r["duplicate_of"]) for r in rows),
                   gps_present=sum(r["latitude"] != "" for r in rows),
                   suggested_bursts=dict(Counter(r["suggested_burst"] for r in rows)),
                   notes=["Successful decoding does not establish visual integrity.",
                          "Bytes after the last JPEG EOI marker are not themselves evidence of corruption.",
                          "Timestamp groups are candidates only; the same plants may appear in multiple bursts.",
                          "Sharpness is a relative texture-dependent proxy, never an automatic rejection criterion.",
                          "ROI coordinates refer to the EXIF-oriented original at full resolution."])
    (output / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    for start in range(0, len(rows), 25):
        contact_sheet(rows[start:start + 25], output / f"contact_{start // 25 + 1:02d}.jpg")
    print(json.dumps(summary, indent=2))
    return rows


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    audit(args.source, args.out)

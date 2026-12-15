"""Boss's question (7 Oct 2026): how does Qwen on the GPU VM label paddy tiles, next to GPT?

    C:\\yolo\\venv\\Scripts\\python.exe qwen_vs_gpt.py --check              is Ollama up, is the model there, who holds the GPU
    C:\\yolo\\venv\\Scripts\\python.exe qwen_vs_gpt.py                      the test (default: every 6th tile of the 3 test photos)

Three labellers on the SAME tiles:
  gpt          the boxes GPT already drew when the photos were imported (TRN_LABEL_BOX, SRC AI) - no new GPT cost
  qwen-grid    Qwen with exactly GPT's set-up: the same instructions, the tile with the blue grid, the same answer shape
  qwen-native  Qwen with its own built-in way of giving boxes (0-1000 of the tile, which Qwen3-VL is trained on),
               the plain tile without the grid; the instructions are the same except the "POSITIONS" paragraph
Qwen answers through Ollama on the VM (OLLAMA_URL, default http://40.65.135.44:11434), model qwen3-vl:8b-instruct,
with the answer shape enforced by Ollama's "format", and the same box clean-up as the import (sizes 20-650, 3 classes).

Paddy has no correct answers yet, so nothing is scored: the output is for people to look at.
Writes only to --out (default C:\\cloud\\imagev1\\qwen_test): tiles\\<run>_t<n>.jpg (GPT | Qwen grid | Qwen native),
sheet_<k>.jpg (4 tiles each) and summary.txt. Nothing goes to the database, blob or the cloud job.
"""
import argparse
import base64
import collections
import json
import os
import re
import sys
import time

import requests
from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "tools"))
import label_common as lc   # noqa: E402
import tiling_job as tj     # noqa: E402  (its make_preview draws the whole-photo previews)

USE_CASE = "PADDY"
RUNS = ["2610000008", "2610000009", "2610000010"]
LABELLERS = ["gpt", "qwen-grid", "qwen-native"]
NATIVE_POSITIONS = ("POSITIONS: give each finding's box as x1,y1,x2,y2 on a 0-1000 scale of the image width and height "
                    "(0,0 is the top-left corner, 1000,1000 the bottom-right corner), tightly around the affected grain "
                    "head or leaf section.")


def font(size):
    for face in ("arial.ttf", "DejaVuSans.ttf"):
        try:
            return ImageFont.truetype(face, size)
        except OSError:
            pass
    return ImageFont.load_default()


# ---------------------------------------------------------------- Ollama

def ollama(url, path, body=None, timeout=15):
    r = requests.post(url + path, json=body, timeout=timeout) if body is not None else requests.get(url + path, timeout=timeout)
    r.raise_for_status()
    return r.json()


def check(url, model):
    """True when Ollama answers and has the model. Prints what is loaded on the GPU right now."""
    try:
        tags = ollama(url, "/api/tags")
    except Exception as ex:
        print(f"Ollama at {url} does not answer ({str(ex)[:120]}). Is the VM on, and is 'ollama serve' running?")
        return False
    names = [m["name"] for m in tags.get("models", [])]
    print(f"Ollama at {url} answers. Models: {', '.join(names)}")
    if model not in names:
        print(f"MISSING: {model}. On the VM: ollama pull {model}")
        return False
    loaded = ollama(url, "/api/ps").get("models", [])
    print("Loaded on the GPU now: " + (", ".join(f"{m['name']} ({m.get('size_vram', 0) / 1e9:.1f} GB)" for m in loaded)
                                       or "nothing"))
    if any(m["name"] != model for m in loaded):
        print("NOTE: another model is loaded (e.g. Rayner's). Loading Qwen may push it out or not fit - agree a time first.")
    return True


def ask_qwen(url, model, jpeg, instructions, schema, user_text, timeout=600):
    """One tile -> (answer dict, seconds). The answer shape is enforced by Ollama's structured output."""
    body = {"model": model, "stream": False, "format": schema, "keep_alive": "30m",
            "options": {"temperature": 0, "num_ctx": 8192},
            "messages": [{"role": "system", "content": instructions},
                         {"role": "user", "content": user_text, "images": [base64.b64encode(jpeg).decode()]}]}
    t0 = time.time()
    j = ollama(url, "/api/chat", body, timeout=timeout)
    return json.loads(j["message"]["content"]), time.time() - t0


def jpeg_bytes(img):
    import io
    buf = io.BytesIO()
    img.convert("RGB").save(buf, "JPEG", quality=90)
    return buf.getvalue()


# ---------------------------------------------------------------- comparing

def iou(a, b):
    ix = max(0, min(a[2], b[2]) - max(a[0], b[0]))
    iy = max(0, min(a[3], b[3]) - max(a[1], b[1]))
    inter = ix * iy
    union = (a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - inter
    return inter / union if union > 0 else 0.0


def overlap_share(boxes, others, thr=0.3):
    """How many of `boxes` have a box of `others` on roughly the same spot (IoU >= thr), any class / same class."""
    any_cls = sum(1 for b in boxes if any(iou(b["box"], o["box"]) >= thr for o in others))
    same_cls = sum(1 for b in boxes if any(iou(b["box"], o["box"]) >= thr and o["cls"] == b["cls"] for o in others))
    return any_cls, same_cls


def draw(tile_path, boxes, colours, title):
    im = Image.open(tile_path).convert("RGB")
    d = ImageDraw.Draw(im)
    w, h = im.size
    for b in boxes:
        x1, y1, x2, y2 = b["box"]
        rect = [x1 * w / 1000, y1 * h / 1000, x2 * w / 1000, y2 * h / 1000]
        d.rectangle(rect, outline=colours.get(b["cls"], "#FFFFFF"), width=4)
        d.text((rect[0] + 4, rect[1] + 2), b["cls"], fill=colours.get(b["cls"], "#FFFFFF"), font=font(18))
    d.rectangle([0, 0, w, 32], fill=(0, 0, 0))
    d.text((8, 5), title, fill="white", font=font(20))
    return im


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--check", action="store_true", help="only check Ollama, the model and the GPU")
    ap.add_argument("--url", default=os.environ.get("OLLAMA_URL", "http://40.65.135.44:11434"))
    ap.add_argument("--model", default="qwen3-vl:8b-instruct")
    ap.add_argument("--every", type=int, default=6, help="every n-th tile of each photo (6 -> 7 per photo, 21 in all)")
    ap.add_argument("--comp", default="SDA")
    ap.add_argument("--out", default=r"C:\cloud\imagev1\qwen_test")
    ap.add_argument("--fake-qwen", action="store_true", help="test the script without the VM (made-up Qwen answers)")
    a = ap.parse_args()

    if not a.fake_qwen and not check(a.url, a.model):
        return 1
    if a.check:
        return 0

    codes = [c for c, _, _ in lc.SEED_CLASSES[USE_CASE]]
    colours = {c: col for c, _, col in lc.SEED_CLASSES[USE_CASE]}
    instructions, user_text, _ = lc.load_prompt(USE_CASE)
    native = re.sub(r"^POSITIONS:.*$", NATIVE_POSITIONS, instructions, count=1, flags=re.M)
    if native == instructions:
        sys.exit("could not find the POSITIONS paragraph in the PADDY prompt")
    schema = lc.build_schema(codes)
    box_min, box_max = lc.box_limits(USE_CASE)

    runs = ", ".join(lc.q(r) for r in RUNS)
    tiles = lc.rows("SELECT RUN_NO AS run, CAST(LINE_NO AS INT) AS no, IMG_PATH AS path, CAST(X0 AS INT) AS x, "
                    "CAST(Y0 AS INT) AS y, CAST(TILE_W AS INT) AS w, CAST(TILE_H AS INT) AS h FROM dbo.TRN_LABEL_DETL "
                    f"WHERE COMP_CODE = {lc.q(a.comp)} AND DOC_TYPE = {lc.q(lc.DOC_PHOTO)} AND RUN_NO IN ({runs}) "
                    "ORDER BY RUN_NO, LINE_NO")
    stored = lc.rows("SELECT RUN_NO AS run, CAST(TILE_NO AS INT) AS no, CLS_CODE AS cls, BOX AS box FROM dbo.TRN_LABEL_BOX "
                     f"WHERE COMP_CODE = {lc.q(a.comp)} AND DOC_TYPE = {lc.q(lc.DOC_PHOTO)} AND RUN_NO IN ({runs}) AND SRC = 'AI'")
    gpt = collections.defaultdict(list)
    for b in stored:
        gpt[(b["run"], int(b["no"]))].append({"cls": b["cls"], "box": [float(v) for v in b["box"].split(",")]})
    photos = {p["run"]: p for p in lc.rows(
        "SELECT RUN_NO AS run, IMG_NAME AS name, SRC_IMG_PATH AS path, CAST(IMG_W AS INT) AS w FROM dbo.TRN_LABEL "
        f"WHERE COMP_CODE = {lc.q(a.comp)} AND DOC_TYPE = {lc.q(lc.DOC_PHOTO)} AND RUN_NO IN ({runs})")}
    picked = [t for t in tiles if (int(t["no"]) - 1) % a.every == 0]
    results = {}
    print(f"{len(picked)} tiles from {len(RUNS)} photos; GPT boxes from the import, Qwen asked twice per tile")

    os.makedirs(os.path.join(a.out, "tiles"), exist_ok=True)
    if not a.fake_qwen:
        print("warming up Qwen (the first call loads the model; can take a minute or more)...", flush=True)
        t0 = time.time()
        ask_qwen(a.url, a.model, jpeg_bytes(Image.new("RGB", (64, 64), "green")), "Answer in the required JSON shape.",
                 schema, "Any findings?")
        print(f"  ready after {time.time() - t0:.0f} s", flush=True)

    counts = {k: collections.Counter() for k in LABELLERS}
    seconds = {k: [] for k in LABELLERS[1:]}
    failed = collections.Counter()
    tiles_with = collections.Counter()
    overlap = collections.defaultdict(lambda: [0, 0, 0])      # (labeller) -> [boxes, near a GPT box, same class]
    pairs = []
    for n, t in enumerate(picked, 1):
        path = os.path.join(lc.UPLOADS, t["path"])
        tile = Image.open(path)
        result = {"gpt": gpt.get((t["run"], int(t["no"])), [])}
        for name, img, instr in (("qwen-grid", lc.with_grid(tile), instructions),
                                 ("qwen-native", jpeg_bytes(tile), native)):
            try:
                if a.fake_qwen:
                    ans, secs = {"findings": [{"issue": codes[n % 3], "box": [100, 100, 300, 500],
                                               "severity": "low", "confidence": 0.5}]}, 0.0
                else:
                    ans, secs = ask_qwen(a.url, a.model, img, instr, schema, user_text)
                result[name] = [{"cls": f["issue"], "box": f["box"]}
                                for f in lc.merge([ans], 1, box_min, box_max) if f["issue"] in codes]
                seconds[name].append(secs)
            except Exception as ex:
                result[name] = None
                failed[name] += 1
                print(f"  {t['run']} tile {t['no']} {name}: FAILED - {str(ex)[:150]}", flush=True)
        for name in LABELLERS:
            if result.get(name) is not None:
                counts[name].update(b["cls"] for b in result[name])
                tiles_with[name] += bool(result[name])
        for name in LABELLERS[1:]:
            if result.get(name):
                near, same = overlap_share(result[name], result["gpt"])
                overlap[name][0] += len(result[name])
                overlap[name][1] += near
                overlap[name][2] += same

        panels = [draw(path, result["gpt"], colours, f"{t['run'][-3:]} tile {t['no']}  GPT ({len(result['gpt'])})")]
        for name in LABELLERS[1:]:
            got = result.get(name)
            label = "Qwen grid" if name == "qwen-grid" else "Qwen native"
            title = f"{label} ({len(got)}, {seconds[name][-1]:.0f} s)" if got is not None else f"{label}: FAILED"
            panels.append(draw(path, got or [], colours, title))
        pair = Image.new("RGB", (sum(p.width for p in panels) + 20, panels[0].height), "white")
        x = 0
        for p in panels:
            pair.paste(p, (x, 0))
            x += p.width + 10
        pair.save(os.path.join(a.out, "tiles", f"{t['run']}_t{t['no']}.jpg"), quality=88)
        pairs.append(pair)
        results[(t["run"], int(t["no"]))] = result
        print(f"  [{n}/{len(picked)}] {t['run']} tile {t['no']}: GPT {len(result['gpt'])}, "
              + ", ".join(f"{k} {len(result[k]) if result.get(k) is not None else 'FAILED'}" for k in LABELLERS[1:]),
              flush=True)

    # whole-photo previews, for photos whose every tile was asked (--every 1)
    for run, ph in photos.items():
        ptiles = [t for t in tiles if t["run"] == run]
        if not all((run, int(t["no"])) in results for t in ptiles):
            continue
        img = Image.open(os.path.join(lc.UPLOADS, ph["path"])).convert("RGB")
        stem = os.path.splitext(ph["name"])[0]
        views = []
        for name in LABELLERS:
            labels = {"use_case": USE_CASE, "photo": {"file": f"{ph['name']}  [{name}]", "width": int(ph["w"])},
                      "tiles": [{"x": int(t["x"]), "y": int(t["y"]), "w": int(t["w"]), "h": int(t["h"]),
                                 "boxes": results[(run, int(t["no"]))].get(name) or []} for t in ptiles]}
            path = os.path.join(a.out, f"{stem}_{name}.jpg")
            tj.make_preview(img, labels, path)
            views.append(Image.open(path))
        side = Image.new("RGB", (sum(v.width // 2 for v in views) + 20, views[0].height // 2), "white")
        x = 0
        for v in views:
            side.paste(v.resize((v.width // 2, v.height // 2)), (x, 0))
            x += v.width // 2 + 10
        side.save(os.path.join(a.out, f"{stem}_side_by_side.jpg"), quality=85)
        print(f"previews: {stem}_gpt / _qwen-grid / _qwen-native / _side_by_side.jpg")
    with open(os.path.join(a.out, "results.json"), "w", encoding="utf-8") as fh:
        json.dump([{"run": r, "tile": n, **v} for (r, n), v in sorted(results.items())], fh, indent=1)

    for k in range(0, len(pairs), 4):
        group = pairs[k:k + 4]
        sheet = Image.new("RGB", (group[0].width, sum(p.height + 10 for p in group)), "white")
        y = 0
        for p in group:
            sheet.paste(p, (0, y))
            y += p.height + 10
        sheet.save(os.path.join(a.out, f"sheet_{k // 4 + 1}.jpg"), quality=82)

    lines = [f"Qwen ({a.model}) vs GPT on {len(picked)} paddy tiles - {time.strftime('%Y-%m-%d %H:%M')}", "",
             f"{'':14}" + "".join(f"{c:>15}" for c in codes) + f"{'total':>8}{'tiles with boxes':>18}{'s/tile':>8}{'failed':>8}"]
    for name in LABELLERS:
        s = seconds.get(name)
        lines.append(f"{name:14}" + "".join(f"{counts[name][c]:15}" for c in codes) + f"{sum(counts[name].values()):8}"
                     + f"{tiles_with[name]:18}" + (f"{sum(s) / len(s):8.1f}" if s else f"{'-':>8}") + f"{failed[name]:8}")
    lines.append("")
    for name in LABELLERS[1:]:
        tot, near, same = overlap[name]
        if tot:
            lines.append(f"{name}: {near} of {tot} boxes ({near / tot:.0%}) are on roughly the same spot as a GPT box "
                         f"(IoU >= 0.3), {same} ({same / tot:.0%}) with the same class")
    lines += ["", "Paddy has no correct answers yet: this shows how they differ, not which one is right."]
    text = "\n".join(lines) + "\n"
    print("\n" + text)
    with open(os.path.join(a.out, "summary.txt"), "w", encoding="utf-8") as fh:
        fh.write(text)
    print(f"pictures in {a.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

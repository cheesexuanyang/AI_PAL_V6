"""Does pre-processing help GPT find paddy defects? All enhancements at once vs the plain tile (8 Oct 2026).

    C:\\yolo\\venv\\Scripts\\python.exe gpt_enhance_test.py

Photo 2610000010 (_0054_Z, 42 tiles), GPT (gpt-5.6-sol, credentials from SV_MF_OPENAI like label_import), the
careful PADDY prompt, the blue grid (GPT needs it to give positions).
  original   the 640 px tile, exactly as the import asks it                                           42 calls
  enhanced   each tile as 4 overlapping quarters (384 px, 128 px overlap), each:                     168 calls
             - enlarged 2x (to 768 px), local contrast boosted (CLAHE), blue grid  -> GPT boxes go here
             - plus a 2nd picture: its greenness map (2G-R-B; bright = green, dark = not green)
             the prompt gets one extra paragraph about the two pictures, and box sizes for a 2x view.
             Boxes are mapped back to the tile, sized-checked like the import (20-650), and duplicates from the
             overlapping quarters merged (same class, IoU >= 0.5).
Output (C:\\cloud\\imagev1\\gpt_enhance_test): <photo>_side_by_side.jpg (original | enhanced), example_view.jpg
(what GPT is shown for one quarter), summary.txt, results.json. Nothing goes to the database or blob.
Paddy has no correct answers yet: this shows how the boxes change, not which version is right.
"""
import base64
import collections
import io
import json
import os
import re
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor

import cv2
import numpy as np
import requests
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "tools"))
sys.path.insert(0, HERE)
import label_common as lc   # noqa: E402
import tiling_job as tj     # noqa: E402
import qwen_vs_gpt as qv    # noqa: E402

RUN = "2610000010"
OUT = r"C:\cloud\imagev1\gpt_enhance_test"
WIN, STEP, ZOOM = 384, 256, 2               # quarters: 0-384 and 256-640 in each direction
COST_LIMIT = 6.0                            # dollars; expected about 2.5

ENHANCED_SIZES = ("BOX SIZE on the 0-1000 scale: this view is magnified 2x, so a leaf blade here is about 60 to 120 "
                  "units wide and a grain head about 200 to 1000 units long. Never box the whole view.")
ENHANCED_IMAGES = ("THE TWO PICTURES: the first is a small part of the photo, magnified 2x, with its local contrast "
                   "boosted, so colours and edges look stronger than in real life. The second is a greenness map of the "
                   "same part: bright means healthy green leaf; dark means yellowed, white, brown or missing leaf "
                   "tissue - but also dark water, shadows and ripe golden grain. Use the map to spot yellow streaks, "
                   "white grain heads and damaged leaf parts, then confirm each one in the first picture. Give boxes "
                   "ONLY on the first picture, using its blue grid.")


def clahe(img):
    lab = cv2.cvtColor(np.asarray(img.convert("RGB")), cv2.COLOR_RGB2LAB)
    l, a, b = cv2.split(lab)
    l = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(8, 8)).apply(l)
    return Image.fromarray(cv2.cvtColor(cv2.merge([l, a, b]), cv2.COLOR_LAB2RGB))


def greenness(img):
    a = np.asarray(img.convert("RGB")).astype(np.int16)
    exg = 2 * a[..., 1] - a[..., 0] - a[..., 2]
    g = np.clip((exg + 40) * 255.0 / 160.0, 0, 255).astype(np.uint8)       # -40..120 -> 0..255
    return Image.fromarray(g).convert("RGB")


def jpeg(img, quality=90):
    buf = io.BytesIO()
    img.convert("RGB").save(buf, "JPEG", quality=quality)
    return buf.getvalue()


def ask(endpoint, key, deployment, images, instructions, schema, user_text):
    """lc.ask with several pictures in one request (and a retry on the odd 404 at the start of a run)."""
    content = [{"type": "input_text", "text": user_text}] + [
        {"type": "input_image", "image_url": "data:image/jpeg;base64," + base64.b64encode(j).decode(), "detail": "high"}
        for j in images]
    body = {"model": deployment, "instructions": instructions, "input": [{"role": "user", "content": content}],
            "text": {"format": {"type": "json_schema", "name": "inspect_tile", "strict": True, "schema": schema}},
            "max_output_tokens": 6000}
    url = f"{endpoint}/openai/responses?api-version={lc.API_VERSION}"
    for attempt in range(4):
        r = requests.post(url, headers={"api-key": key, "Content-Type": "application/json"}, json=body, timeout=180)
        if r.status_code in (404, 429, 500, 502, 503, 504) and attempt < 3:
            time.sleep(3 * (attempt + 1))
            continue
        r.raise_for_status()
        j = r.json()
        text = next(p["text"] for it in reversed(j["output"]) if it.get("type") == "message"
                    for p in it["content"] if p.get("type") == "output_text")
        u = j.get("usage", {})
        return json.loads(text), u.get("input_tokens", 0), u.get("output_tokens", 0)
    raise RuntimeError("gave up")


def iou(a, b):
    return qv.iou(a, b)


def nms(findings, thr=0.5):
    kept = []
    for f in sorted(findings, key=lambda f: -f.get("confidence", 0)):
        if not any(k["issue"] == f["issue"] and iou(k["box"], f["box"]) >= thr for k in kept):
            kept.append(f)
    return kept


def main():
    codes = [c for c, _, _ in lc.SEED_CLASSES["PADDY"]]
    instructions, user_text, schema_name = lc.load_prompt("PADDY")
    enhanced_instr = re.sub(r"^BOX SIZE on the 0-1000 scale:.*$", ENHANCED_SIZES, instructions, count=1, flags=re.M)
    enhanced_instr = re.sub(r"^POSITIONS:", ENHANCED_IMAGES + "\nPOSITIONS:", enhanced_instr, count=1, flags=re.M)
    if enhanced_instr.count("2x") < 2:
        sys.exit("could not adapt the prompt - its wording changed")
    schema = lc.build_schema(codes)
    box_min, box_max = lc.box_limits("PADDY")
    endpoint, key = lc.credentials(lc.DEFAULT_DEPLOYMENT)

    tiles = lc.rows("SELECT CAST(LINE_NO AS INT) AS no, IMG_PATH AS path, CAST(X0 AS INT) AS x, CAST(Y0 AS INT) AS y, "
                    "CAST(TILE_W AS INT) AS w, CAST(TILE_H AS INT) AS h FROM dbo.TRN_LABEL_DETL "
                    f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}' ORDER BY LINE_NO")
    photo = lc.rows("SELECT IMG_NAME AS name, SRC_IMG_PATH AS path, CAST(IMG_W AS INT) AS w FROM dbo.TRN_LABEL "
                    f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}'")[0]
    tile_img = {int(t["no"]): Image.open(os.path.join(lc.UPLOADS, t["path"])).convert("RGB") for t in tiles}
    offsets = [(x, y) for y in (0, STEP) for x in (0, STEP)]

    jobs = [("original", int(t["no"]), None) for t in tiles] + \
           [("enhanced", int(t["no"]), off) for t in tiles for off in offsets]
    print(f"{photo['name']}: {len(tiles)} tiles -> {sum(1 for j in jobs if j[0] == 'original')} original + "
          f"{sum(1 for j in jobs if j[0] == 'enhanced')} enhanced GPT calls", flush=True)

    raw = collections.defaultdict(list)          # (version, tile) -> findings in tile units
    spent = {"in": 0, "out": 0, "failed": 0, "stop": False}
    lock = threading.Lock()

    def work(job):
        version, no, off = job
        if spent["stop"]:
            return
        tile = tile_img[no]
        try:
            if version == "original":
                res, ti, to = ask(endpoint, key, lc.DEFAULT_DEPLOYMENT, [lc.with_grid(tile)], instructions, schema,
                                  user_text)
                found = res.get("findings", [])
            else:
                x0, y0 = off
                view = tile.crop((x0, y0, x0 + WIN, y0 + WIN)).resize((WIN * ZOOM, WIN * ZOOM), Image.LANCZOS)
                res, ti, to = ask(endpoint, key, lc.DEFAULT_DEPLOYMENT,
                                  [lc.with_grid(clahe(view)), jpeg(greenness(view))], enhanced_instr, schema, user_text)
                found = []
                for f in res.get("findings", []):          # quarter 0-1000 -> tile 0-1000
                    bx = lc.norm_box(f["box"])
                    found.append({**f, "box": [(x0 + bx[0] / 1000 * WIN) / tile.width * 1000,
                                               (y0 + bx[1] / 1000 * WIN) / tile.height * 1000,
                                               (x0 + bx[2] / 1000 * WIN) / tile.width * 1000,
                                               (y0 + bx[3] / 1000 * WIN) / tile.height * 1000]})
        except Exception as ex:
            with lock:
                spent["failed"] += 1
            print(f"  {version} tile {no} {off or ''}: FAILED - {str(ex)[:150]}", flush=True)
            return
        with lock:
            raw[(version, no)] += found
            spent["in"] += ti
            spent["out"] += to
            if (spent["in"] * lc.PRICE_IN + spent["out"] * lc.PRICE_OUT) / 1e6 > COST_LIMIT:
                spent["stop"] = True
                print(f"  cost limit ${COST_LIMIT} reached -> stopping", flush=True)

    t0 = time.time()
    with ThreadPoolExecutor(max_workers=8) as pool:
        for i, _ in enumerate(pool.map(work, jobs), 1):
            if i % 30 == 0:
                print(f"  {i}/{len(jobs)} calls, {time.time() - t0:.0f} s", flush=True)

    results = {int(t["no"]): {} for t in tiles}
    for (version, no), found in raw.items():
        clean = [f for f in lc.merge([{"findings": found}], 1, box_min, box_max) if f["issue"] in codes]
        if version == "enhanced":
            clean = nms(clean)
        results[no][version] = [{"cls": f["issue"], "box": f["box"]} for f in clean]

    os.makedirs(OUT, exist_ok=True)
    img = Image.open(os.path.join(lc.UPLOADS, photo["path"])).convert("RGB")
    stem = os.path.splitext(photo["name"])[0]
    views = []
    for version, title in (("original", "GPT plain tile"), ("enhanced", "GPT zoom + contrast + greenness")):
        labels = {"use_case": "PADDY", "photo": {"file": f"[{title}]", "width": int(photo["w"])},
                  "tiles": [{"x": int(t["x"]), "y": int(t["y"]), "w": int(t["w"]), "h": int(t["h"]),
                             "boxes": results[int(t["no"])].get(version, [])} for t in tiles]}
        p = os.path.join(OUT, f"_{version}.jpg")
        tj.make_preview(img, labels, p)
        views.append(Image.open(p).copy())
        os.remove(p)
    side = Image.new("RGB", (sum(v.width for v in views) + 12, views[0].height), "white")
    side.paste(views[0], (0, 0))
    side.paste(views[1], (views[0].width + 12, 0))
    side.thumbnail((3600, 3600))
    side.save(os.path.join(OUT, f"{stem}_side_by_side.jpg"), quality=86)

    # what GPT is shown for one quarter: plain tile (with grid) | enhanced quarter (with grid) | its greenness map
    ex_no = 18 if 18 in tile_img else int(tiles[0]["no"])
    view = tile_img[ex_no].crop((0, 0, WIN, WIN)).resize((WIN * ZOOM, WIN * ZOOM), Image.LANCZOS)
    parts = [Image.open(io.BytesIO(lc.with_grid(tile_img[ex_no]))).resize((768, 768)),
             Image.open(io.BytesIO(lc.with_grid(clahe(view)))), greenness(view)]
    ex = Image.new("RGB", (768 * 3 + 24, 768), "white")
    for i, p in enumerate(parts):
        ex.paste(p, (i * (768 + 12), 0))
    ex.save(os.path.join(OUT, "example_view.jpg"), quality=86)
    with open(os.path.join(OUT, "results.json"), "w", encoding="utf-8") as fh:
        json.dump({str(k): v for k, v in sorted(results.items())}, fh, indent=1)

    cost = (spent["in"] * lc.PRICE_IN + spent["out"] * lc.PRICE_OUT) / 1e6
    lines = [f"{photo['name']} ({len(tiles)} tiles), {time.strftime('%Y-%m-%d %H:%M')}", "",
             f"{'':12}" + "".join(f"{c:>15}" for c in codes) + f"{'total':>8}{'tiles w/ boxes':>16}"]
    for version in ("original", "enhanced"):
        c = collections.Counter(b["cls"] for r in results.values() for b in r.get(version, []))
        lines.append(f"{version:12}" + "".join(f"{c[k]:15}" for k in codes) + f"{sum(c.values()):8}"
                     + f"{sum(1 for r in results.values() if r.get(version)):16}")
    tot = near = 0
    for r in results.values():
        for b in r.get("enhanced", []):
            tot += 1
            near += any(iou(b["box"], o["box"]) >= 0.3 for o in r.get("original", []))
    if tot:
        lines.append(f"\nenhanced: {near} of {tot} boxes ({near / tot:.0%}) near an original box (IoU >= 0.3)")
    lines.append(f"GPT: {spent['in']:,} tokens in / {spent['out']:,} out, cost ~${cost:.2f}, {spent['failed']} failed, "
                 f"{time.time() - t0:.0f} s")
    text = "\n".join(lines) + "\n"
    print("\n" + text)
    with open(os.path.join(OUT, "summary.txt"), "w", encoding="utf-8") as fh:
        fh.write(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())

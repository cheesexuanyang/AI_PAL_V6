"""A/B test: does showing GPT reference photos help? The same tiles are asked twice, without and with the examples.

    C:\\yolo\\venv\\Scripts\\python.exe gpt_examples_ab.py --use-case PADDY --runs 2610000005,2610000006,2610000007 --out C:\\temp\\ab

Uses tiles already imported into the Labelling module (every --every'th tile of each photo) and the reference photos in
tools\\prompts\\<USE_CASE>_examples\\<class code>\\ (whether or not the prompt file switches them on). Both sides are asked
fresh, with the same prompt, schema and box clean-up as label_import.py. Writes NOTHING to the database or Uploads.

Output in --out: tiles\\<run>_t<n>.jpg (left: without examples, right: with), sheet_<k>.jpg (4 tiles each),
summary.txt (boxes per class on each side, tokens and cost).
"""
import argparse
import collections
import os
import sys
import threading
from concurrent.futures import ThreadPoolExecutor

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "tools"))
import label_common as lc   # noqa: E402


def font(size):
    try:
        return ImageFont.truetype("arial.ttf", size)
    except OSError:
        return ImageFont.load_default()


def draw(tile_path, boxes, colours, title):
    im = Image.open(tile_path).convert("RGB")
    d = ImageDraw.Draw(im)
    w, h = im.size
    for b in boxes:
        x1, y1, x2, y2 = [v * (w if i % 2 == 0 else h) / 1000 for i, v in enumerate(b["box"])]
        d.rectangle([x1, y1, x2, y2], outline=colours.get(b["issue"], "#FFFFFF"), width=4)
        d.text((x1 + 4, y1 + 2), b["issue"], fill=colours.get(b["issue"], "#FFFFFF"), font=font(20))
    d.rectangle([0, 0, w, 34], fill=(0, 0, 0))
    d.text((8, 6), title, fill="white", font=font(22))
    return im


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--use-case", required=True)
    ap.add_argument("--runs", required=True, help="comma-separated RUN_NOs of imported photos")
    ap.add_argument("--every", type=int, default=6, help="take every n-th tile of each photo (6 -> 7 of 42)")
    ap.add_argument("--comp", default="SDA")
    ap.add_argument("--deployment", default=lc.DEFAULT_DEPLOYMENT)
    ap.add_argument("--workers", type=int, default=8)
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    use_case = a.use_case.upper()

    classes = [c for c in lc.load_classes(a.comp, use_case) if c["active"]]
    codes = [c["code"] for c in classes]
    colours = {c["code"]: c["colour"] for c in classes}
    examples = lc.load_examples(use_case, codes, force=True)
    if not examples[1]:
        sys.exit(f"no reference photos in {os.path.join(lc.PROMPTS, use_case + '_examples')}\\<class code>\\")
    per_class = collections.Counter(c for c, _ in examples[1])
    print("reference photos:", ", ".join(f"{c} {per_class[c]}" for c in codes))

    runs = [r.strip() for r in a.runs.split(",") if r.strip()]
    tiles = lc.rows("SELECT RUN_NO AS run, CAST(LINE_NO AS INT) AS no, IMG_PATH AS path FROM dbo.TRN_LABEL_DETL "
                    f"WHERE COMP_CODE = {lc.q(a.comp)} AND DOC_TYPE = {lc.q(lc.DOC_PHOTO)} AND RUN_NO IN "
                    f"({', '.join(lc.q(r) for r in runs)}) AND TILE_STS <> 'NO_PLANTS' ORDER BY RUN_NO, LINE_NO")
    picked = [t for t in tiles if (int(t["no"]) - 1) % a.every == 0]
    print(f"{len(picked)} tiles from {len(runs)} photo(s), each asked twice")

    instructions, user_text, schema_name = lc.load_prompt(use_case)
    schema = lc.build_schema(codes)
    box_min, box_max = lc.box_limits(use_case)
    endpoint, key = lc.credentials(a.deployment)
    lock = threading.Lock()
    tot = {"in": 0, "out": 0, "failed": 0}

    def work(job):
        t, side = job
        try:
            jpeg = lc.with_grid(Image.open(os.path.join(lc.UPLOADS, t["path"])))
            res, ti, to = lc.ask(endpoint, key, a.deployment, jpeg, instructions, schema, user_text, schema_name,
                                 examples if side == "with" else None)
            t[side] = [f for f in lc.merge([res], 1, box_min, box_max) if f["issue"] in codes]
            with lock:
                tot["in"] += ti
                tot["out"] += to
        except Exception as ex:
            t[side] = None
            with lock:
                tot["failed"] += 1
            print(f"  {t['run']} tile {t['no']} ({side}): failed - {str(ex)[:120]}", flush=True)

    with ThreadPoolExecutor(max_workers=a.workers) as pool:
        list(pool.map(work, [(t, s) for t in picked for s in ("without", "with")]))

    os.makedirs(os.path.join(a.out, "tiles"), exist_ok=True)
    counts = {"without": collections.Counter(), "with": collections.Counter()}
    pairs = []
    for t in picked:
        if t.get("without") is None or t.get("with") is None:
            continue
        path = os.path.join(lc.UPLOADS, t["path"])
        left = draw(path, t["without"], colours, f"{t['run'][-3:]} tile {t['no']} - WITHOUT examples ({len(t['without'])})")
        right = draw(path, t["with"], colours, f"WITH examples ({len(t['with'])})")
        pair = Image.new("RGB", (left.width + right.width + 10, left.height), "white")
        pair.paste(left, (0, 0))
        pair.paste(right, (left.width + 10, 0))
        pair.save(os.path.join(a.out, "tiles", f"{t['run']}_t{t['no']}.jpg"), quality=90)
        pairs.append(pair)
        for side in counts:
            counts[side].update(f["issue"] for f in t[side])
    for k in range(0, len(pairs), 4):
        group = pairs[k:k + 4]
        sheet = Image.new("RGB", (group[0].width, sum(p.height + 10 for p in group)), "white")
        y = 0
        for p in group:
            sheet.paste(p, (0, y))
            y += p.height + 10
        sheet.save(os.path.join(a.out, f"sheet_{k // 4 + 1}.jpg"), quality=85)

    cost = tot["in"] * lc.PRICE_IN / 1e6 + tot["out"] * lc.PRICE_OUT / 1e6
    lines = [f"{len(pairs)} tiles compared ({tot['failed']} calls failed)", "",
             f"{'class':16}{'without':>9}{'with':>7}"]
    lines += [f"{c:16}{counts['without'][c]:9}{counts['with'][c]:7}" for c in codes]
    lines += [f"{'total':16}{sum(counts['without'].values()):9}{sum(counts['with'].values()):7}", "",
              f"tokens {tot['in']:,} in / {tot['out']:,} out, cost ~${cost:.2f}"]
    text = "\n".join(lines) + "\n"
    print("\n" + text)
    with open(os.path.join(a.out, "summary.txt"), "w", encoding="utf-8") as fh:
        fh.write(text)


if __name__ == "__main__":
    main()

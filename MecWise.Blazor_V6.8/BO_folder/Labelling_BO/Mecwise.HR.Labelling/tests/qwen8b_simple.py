"""Can the small Qwen (8B, on the GPU VM) do better with simple instructions? (8 Oct 2026)

    C:\\yolo\\venv\\Scripts\\python.exe qwen8b_simple.py

With GPT's long prompt the 8B got stuck: nothing, or 8 made-up boxes, never pest damage (qwen_vs_gpt.py). Here it gets
THREE short questions per tile, one defect each, so it never chooses between classes. No blue grid: Qwen gives its own
0-1000 boxes. Same photo as the 32B test (2610000010, _0054_Z), same box clean-up, temperature 0 as before (only the
instructions change). Exact repeats of a box in one answer are counted once.

Output (C:\\cloud\\imagev1\\qwen8b_simple_test): <photo>_side_by_side.jpg = GPT | 8B one long prompt | 8B simple
questions | 32B careful, plus summary.txt and results.json. No tile pictures.
"""
import collections
import json
import os
import sys
import time

from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "tools"))
sys.path.insert(0, HERE)
import label_common as lc   # noqa: E402
import tiling_job as tj     # noqa: E402
import qwen_vs_gpt as qv    # noqa: E402

RUN = "2610000010"
URL = os.environ.get("OLLAMA_URL", "http://40.65.135.44:11434")
MODEL = "qwen3-vl:8b-instruct"
OUT = r"C:\cloud\imagev1\qwen8b_simple_test"
LONG_8B = r"C:\cloud\imagev1\qwen_test\results.json"
CAREFUL_32B = r"C:\cloud\imagev1\qwen32b_test\results.json"
COLUMNS = [("gpt", "GPT"), ("qwen-8b", "8B one long prompt"), ("qwen-8b-simple", "8B simple questions"),
           ("qwen-32b", "32B careful")]

INTRO = ("You look at one close-up photo of a rice field, taken straight down by a drone. You see long narrow leaves, "
         "grain heads and dark water.")
QUESTIONS = {
    "white_panicle": "Find grain heads that are WHITE, silvery-grey or bleached and look EMPTY: thin papery grains, no "
                     "plump kernels. Golden or yellow grain heads that look full are ripe and healthy: do not box them.",
    "leaf_streak": "Find leaves with a YELLOW STREAK or band running along a leaf that is otherwise green. A leaf that is "
                   "yellow all over, or only has a dry tip, is normal ageing: do not box it.",
    "pest_damage": "Find leaves DAMAGED BY PESTS: holes, chewed or ragged edges, missing pieces, white scraped stripes, "
                   "or a leaf rolled or folded lengthwise. Light reflections and gaps between leaves are not damage.",
}
OUTRO = ("Give each box as x1,y1,x2,y2 on a 0-1000 scale of the image (0,0 is the top-left corner, 1000,1000 the "
         "bottom-right), tightly around it. At most 5 boxes. If there are none, give an empty list.")
SCHEMA = {"type": "object", "additionalProperties": False, "required": ["boxes"],
          "properties": {"boxes": {"type": "array", "maxItems": 5, "items": {
              "type": "object", "additionalProperties": False, "required": ["box", "confidence"],
              "properties": {"box": {"type": "array", "items": {"type": "number"}, "minItems": 4, "maxItems": 4},
                             "confidence": {"type": "number"}}}}}}


def main():
    if not qv.check(URL, MODEL):
        return 1
    colours = {c: col for c, _, col in lc.SEED_CLASSES["PADDY"]}
    box_min, box_max = lc.box_limits("PADDY")
    tiles = lc.rows("SELECT CAST(LINE_NO AS INT) AS no, IMG_PATH AS path, CAST(X0 AS INT) AS x, CAST(Y0 AS INT) AS y, "
                    "CAST(TILE_W AS INT) AS w, CAST(TILE_H AS INT) AS h FROM dbo.TRN_LABEL_DETL "
                    f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}' ORDER BY LINE_NO")
    photo = lc.rows("SELECT IMG_NAME AS name, SRC_IMG_PATH AS path, CAST(IMG_W AS INT) AS w FROM dbo.TRN_LABEL "
                    f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}'")[0]
    results = {int(t["no"]): {k: [] for k, _ in COLUMNS} for t in tiles}
    for b in lc.rows("SELECT CAST(TILE_NO AS INT) AS no, CLS_CODE AS cls, BOX AS box FROM dbo.TRN_LABEL_BOX "
                     f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}' AND SRC = N'AI'"):
        results[int(b["no"])]["gpt"].append({"cls": b["cls"], "box": [float(v) for v in b["box"].split(",")]})
    for r in json.load(open(LONG_8B, encoding="utf-8")):
        if r["run"] == RUN:
            results[int(r["tile"])]["qwen-8b"] = r.get("qwen-native") or []
    for no, v in json.load(open(CAREFUL_32B, encoding="utf-8")).items():
        results[int(no)]["qwen-32b"] = v.get("qwen-32b") or []

    print(f"{photo['name']}: {len(tiles)} tiles x 3 questions -> {MODEL}, no grid", flush=True)
    print("warming up...", flush=True)
    t0 = time.time()
    qv.ask_qwen(URL, MODEL, qv.jpeg_bytes(Image.new("RGB", (64, 64), "green")), "Answer in the required JSON shape.",
                SCHEMA, "Any boxes?")
    vram = [m for m in qv.ollama(URL, "/api/ps").get("models", []) if m["name"] == MODEL]
    print(f"  ready after {time.time() - t0:.0f} s, on the GPU: {vram[0].get('size_vram', 0) / 1e9:.1f} GB" if vram
          else "  ready", flush=True)
    if vram and vram[0].get("size_vram", 0) < 1e9:
        print("STOP: Qwen is on the CPU, not the GPU (the graphics card driver may have failed again)")
        return 1

    seconds, failed = [], 0
    for n, t in enumerate(tiles, 1):
        jpeg = qv.jpeg_bytes(Image.open(os.path.join(lc.UPLOADS, t["path"])))
        for cls, question in QUESTIONS.items():
            try:
                ans, secs = qv.ask_qwen(URL, MODEL, jpeg, f"{INTRO}\n{question}\n{OUTRO}", SCHEMA,
                                        "Look at this photo.")
            except Exception as ex:
                failed += 1
                print(f"  tile {t['no']} {cls}: FAILED - {str(ex)[:150]}", flush=True)
                continue
            seconds.append(secs)
            unique = {tuple(b["box"]): b for b in ans.get("boxes", [])}.values()     # exact repeats once
            findings = [{"issue": cls, "box": b["box"], "severity": "low", "confidence": b.get("confidence", 0.5)}
                        for b in unique]
            results[int(t["no"])]["qwen-8b-simple"] += [{"cls": f["issue"], "box": f["box"]}
                                                       for f in lc.merge([{"findings": findings}], 1, box_min, box_max)]
        print(f"  [{n}/{len(tiles)}] tile {t['no']}: {len(results[int(t['no'])]['qwen-8b-simple'])} boxes", flush=True)

    os.makedirs(OUT, exist_ok=True)
    img = Image.open(os.path.join(lc.UPLOADS, photo["path"])).convert("RGB")
    stem = os.path.splitext(photo["name"])[0]
    views = []
    for key, title in COLUMNS:
        labels = {"use_case": "PADDY", "photo": {"file": f"[{title}]", "width": int(photo["w"])},
                  "tiles": [{"x": int(t["x"]), "y": int(t["y"]), "w": int(t["w"]), "h": int(t["h"]),
                             "boxes": results[int(t["no"])][key]} for t in tiles]}
        path = os.path.join(OUT, f"_{key}.jpg")
        tj.make_preview(img, labels, path)
        views.append(Image.open(path).copy())
        os.remove(path)                                   # only the side-by-side is kept
    half = [v.resize((v.width // 2, v.height // 2)) for v in views]
    side = Image.new("RGB", (half[0].width * 2 + 10, half[0].height * 2 + 10), "white")   # 2 x 2
    for i, v in enumerate(half):
        side.paste(v, ((i % 2) * (v.width + 10), (i // 2) * (v.height + 10)))
    side.save(os.path.join(OUT, f"{stem}_side_by_side.jpg"), quality=86)
    with open(os.path.join(OUT, "results.json"), "w", encoding="utf-8") as fh:
        json.dump({str(k): v for k, v in sorted(results.items())}, fh, indent=1)

    codes = list(QUESTIONS)
    lines = [f"{photo['name']} ({len(tiles)} tiles), {time.strftime('%Y-%m-%d %H:%M')}", "",
             f"{'':22}" + "".join(f"{c:>15}" for c in codes) + f"{'total':>8}{'tiles w/ boxes':>16}"]
    for key, title in COLUMNS:
        c = collections.Counter(b["cls"] for r in results.values() for b in r[key])
        lines.append(f"{title:22}" + "".join(f"{c[k]:15}" for k in codes) + f"{sum(c.values()):8}"
                     + f"{sum(1 for r in results.values() if r[key]):16}")
    if seconds:
        lines += ["", f"8B simple questions: {len(seconds)} calls, {sum(seconds) / len(seconds):.1f} s per call, "
                      f"{failed} failed"]
    text = "\n".join(lines) + "\n"
    print("\n" + text)
    with open(os.path.join(OUT, "summary.txt"), "w", encoding="utf-8") as fh:
        fh.write(text)
    print(f"picture: {os.path.join(OUT, stem + '_side_by_side.jpg')}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

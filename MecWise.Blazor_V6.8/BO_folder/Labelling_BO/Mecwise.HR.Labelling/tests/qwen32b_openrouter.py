"""One photo, once: Qwen3-VL 32B through OpenRouter (a colleague's personal key - keep the run small), next to GPT and
the small Qwen 8B on the GPU VM. Asked 8 Oct 2026, after the 8B got stuck in the 126-tile test (qwen_vs_gpt.py).

    C:\\yolo\\venv\\Scripts\\python.exe qwen32b_openrouter.py

- the key is OPENROUTER_API in MecWise.Blazor_V6.8\\.env; it is read, never printed
- the photo's 42 tiles, WITHOUT the blue grid: Qwen gives boxes on its own 0-1000 scale (the "native" way)
- the same instructions as GPT except the POSITIONS paragraph, the same answer shape and box clean-up
- GPT = the boxes from the import; Qwen 8B = the qwen-native boxes of the 126-tile test (results.json) - no new calls
- stops at the first error, and at a hard cost limit, so a wrong key or model can't keep spending
Output: C:\\cloud\\imagev1\\qwen32b_test - tiles\\t<n>.jpg (GPT | Qwen 8B | Qwen 32B), <photo>_<labeller>.jpg,
<photo>_side_by_side.jpg, results.json, summary.txt.
"""
import base64
import collections
import json
import os
import re
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor

import requests
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "tools"))
sys.path.insert(0, HERE)
import label_common as lc   # noqa: E402
import tiling_job as tj     # noqa: E402
import qwen_vs_gpt as qv    # noqa: E402

RUN = "2610000010"                                  # DJI_20260920161154_0054_Z
MODEL = "qwen/qwen3-vl-32b-instruct"
ENV_FILE = os.path.join(HERE, "..", "..", "..", "..", ".env")   # MecWise.Blazor_V6.8\.env
LOOSE = "--loose" in sys.argv          # 2nd run (8 Oct): the careful prompt minus its "be strict" parts
OUT = r"C:\cloud\imagev1\qwen32b_test" + ("_loose" if LOOSE else "")
SMALL = r"C:\cloud\imagev1\qwen_test\results.json"
STRICT = r"C:\cloud\imagev1\qwen32b_test\results.json"   # the 1st (careful) 32B run, compared with in --loose
COST_LIMIT = 0.50                                   # dollars; the whole photo should cost about 1-2 cents
SECOND = "qwen-32b" if LOOSE else "qwen-8b"         # middle column: what the new run is compared with
NEW = "qwen-32b-loose" if LOOSE else "qwen-32b"
LABELLERS = ["gpt", SECOND, NEW]
TITLES = {"gpt": "GPT", "qwen-8b": "Qwen 8B (VM)", "qwen-32b": "Qwen 32B careful", "qwen-32b-loose": "Qwen 32B loose"}
LOOSE_REPORT = ("These boxes are suggestions that a person will check, delete or correct. Box anything that MIGHT be one "
                "of the three symptoms, even if you are unsure - give a low confidence (0.2 to 0.5) to doubtful ones. "
                "Missing a real symptom is worse than suggesting one that a person deletes. Report at most 8 findings "
                "per image; an empty list is right only when nothing could be one of the three symptoms.")


def loosen(text):
    """The careful prompt minus its "be strict" parts: the self-test block and the 'empty list is common' paragraph."""
    t = re.sub(r"BEFORE REPORTING, TEST YOURSELF:.*?(?=\nReport AT MOST)", "", text, count=1, flags=re.S)
    t2 = re.sub(r"^Report AT MOST 8 findings.*$", LOOSE_REPORT, t, count=1, flags=re.M)
    if t == text or t2 == t:
        sys.exit("could not loosen the prompt - its wording changed")
    return t2


def api_key():
    with open(ENV_FILE, encoding="utf-8-sig") as fh:
        for line in fh:
            name, _, value = line.partition("=")
            if name.strip() == "OPENROUTER_API":
                return value.strip().strip('"').strip("'")
    sys.exit("OPENROUTER_API not found in " + ENV_FILE)


def ask(key, jpeg, instructions, schema, user_text):
    body = {"model": MODEL, "temperature": 0, "usage": {"include": True},
            "response_format": {"type": "json_schema", "json_schema": {"name": "inspect_tile", "strict": True,
                                                                       "schema": schema}},
            "messages": [{"role": "system", "content": instructions},
                         {"role": "user", "content": [
                             {"type": "text", "text": user_text},
                             {"type": "image_url",
                              "image_url": {"url": "data:image/jpeg;base64," + base64.b64encode(jpeg).decode()}}]}]}
    t0 = time.time()
    r = requests.post("https://openrouter.ai/api/v1/chat/completions", json=body, timeout=180,
                      headers={"Authorization": f"Bearer {key}", "Content-Type": "application/json"})
    if r.status_code != 200:
        raise RuntimeError(f"HTTP {r.status_code}: {r.text[:200]}")
    j = r.json()
    text = j["choices"][0]["message"]["content"] or ""
    m = re.search(r"\{.*\}", text, re.S)                # in case a provider wraps the JSON in text
    answer = json.loads(m.group(0) if m else text)
    usage = j.get("usage", {})
    return answer, time.time() - t0, float(usage.get("cost") or 0), usage.get("prompt_tokens", 0), \
        usage.get("completion_tokens", 0)


def main():
    key = api_key()
    codes = [c for c, _, _ in lc.SEED_CLASSES["PADDY"]]
    colours = {c: col for c, _, col in lc.SEED_CLASSES["PADDY"]}
    instructions, user_text, _ = lc.load_prompt("PADDY")
    native = re.sub(r"^POSITIONS:.*$", qv.NATIVE_POSITIONS, instructions, count=1, flags=re.M)
    if LOOSE:
        native = loosen(native)
    schema = lc.build_schema(codes)
    box_min, box_max = lc.box_limits("PADDY")

    tiles = lc.rows("SELECT CAST(LINE_NO AS INT) AS no, IMG_PATH AS path, CAST(X0 AS INT) AS x, CAST(Y0 AS INT) AS y, "
                    "CAST(TILE_W AS INT) AS w, CAST(TILE_H AS INT) AS h FROM dbo.TRN_LABEL_DETL "
                    f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}' ORDER BY LINE_NO")
    photo = lc.rows("SELECT IMG_NAME AS name, SRC_IMG_PATH AS path, CAST(IMG_W AS INT) AS w FROM dbo.TRN_LABEL "
                    f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}'")[0]
    results = {int(t["no"]): {"gpt": [], SECOND: None, NEW: None} for t in tiles}
    for b in lc.rows("SELECT CAST(TILE_NO AS INT) AS no, CLS_CODE AS cls, BOX AS box FROM dbo.TRN_LABEL_BOX "
                     f"WHERE COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND RUN_NO = N'{RUN}' AND SRC = N'AI'"):
        results[int(b["no"])]["gpt"].append({"cls": b["cls"], "box": [float(v) for v in b["box"].split(",")]})
    if LOOSE:
        for no, v in json.load(open(STRICT, encoding="utf-8")).items():
            results[int(no)]["qwen-32b"] = v.get("qwen-32b")
    else:
        for r in json.load(open(SMALL, encoding="utf-8")):
            if r["run"] == RUN:
                results[int(r["tile"])]["qwen-8b"] = r.get("qwen-native")
    print(f"{photo['name']}: {len(tiles)} tiles -> {MODEL} on OpenRouter, once, no grid")

    spent = {"cost": 0.0, "in": 0, "out": 0, "stop": False}
    lock = threading.Lock()
    seconds = []

    def work(t):
        if spent["stop"]:
            return
        try:
            ans, secs, cost, tin, tout = ask(key, qv.jpeg_bytes(Image.open(os.path.join(lc.UPLOADS, t["path"]))),
                                             native, schema, user_text)
        except Exception as ex:
            spent["stop"] = True                       # a wrong key/model/format must not repeat 42 times
            print(f"  tile {t['no']}: FAILED - {str(ex)[:220]} -> stopping", flush=True)
            return
        results[int(t["no"])][NEW] = [{"cls": f["issue"], "box": f["box"]}
                                             for f in lc.merge([ans], 1, box_min, box_max) if f["issue"] in codes]
        with lock:
            spent["cost"] += cost
            spent["in"] += tin
            spent["out"] += tout
            seconds.append(secs)
            if spent["cost"] > COST_LIMIT:
                spent["stop"] = True
                print(f"  cost limit ${COST_LIMIT} reached -> stopping", flush=True)
        print(f"  tile {t['no']}: {len(results[int(t['no'])][NEW])} boxes, {secs:.1f} s", flush=True)

    first, rest = tiles[0], tiles[1:]
    work(first)                                         # one call first: if it fails, nothing else is sent
    if not spent["stop"]:
        with ThreadPoolExecutor(max_workers=4) as pool:
            list(pool.map(work, rest))

    os.makedirs(os.path.join(OUT, "tiles"), exist_ok=True)
    for t in tiles:
        r = results[int(t["no"])]
        path = os.path.join(lc.UPLOADS, t["path"])
        panels = [qv.draw(path, r[n] or [], colours, f"tile {t['no']}  {title} ({len(r[n]) if r[n] is not None else '-'})")
                  for n, title in ((x, TITLES[x]) for x in LABELLERS)]
        row = Image.new("RGB", (sum(p.width for p in panels) + 20, panels[0].height), "white")
        x = 0
        for p in panels:
            row.paste(p, (x, 0))
            x += p.width + 10
        row.save(os.path.join(OUT, "tiles", f"t{t['no']}.jpg"), quality=88)

    img = Image.open(os.path.join(lc.UPLOADS, photo["path"])).convert("RGB")
    stem = os.path.splitext(photo["name"])[0]
    views = []
    for n in LABELLERS:
        labels = {"use_case": "PADDY", "photo": {"file": f"{photo['name']}  [{n}]", "width": int(photo["w"])},
                  "tiles": [{"x": int(t["x"]), "y": int(t["y"]), "w": int(t["w"]), "h": int(t["h"]),
                             "boxes": results[int(t["no"])][n] or []} for t in tiles]}
        p = os.path.join(OUT, f"{stem}_{n}.jpg")
        tj.make_preview(img, labels, p)
        views.append(Image.open(p))
    side = Image.new("RGB", (sum(v.width // 2 for v in views) + 20, views[0].height // 2), "white")
    x = 0
    for v in views:
        side.paste(v.resize((v.width // 2, v.height // 2)), (x, 0))
        x += v.width // 2 + 10
    side.save(os.path.join(OUT, f"{stem}_side_by_side.jpg"), quality=85)
    with open(os.path.join(OUT, "results.json"), "w", encoding="utf-8") as fh:
        json.dump({str(k): v for k, v in sorted(results.items())}, fh, indent=1)

    lines = [f"{photo['name']} ({len(tiles)} tiles), {time.strftime('%Y-%m-%d %H:%M')}", "",
             f"{'':14}" + "".join(f"{c:>15}" for c in codes) + f"{'total':>8}{'tiles w/ boxes':>16}{'tiles w/ 8':>12}"]
    for n in LABELLERS:
        got = [r[n] for r in results.values() if r[n] is not None]
        c = collections.Counter(b["cls"] for bs in got for b in bs)
        lines.append(f"{n:14}" + "".join(f"{c[k]:15}" for k in codes) + f"{sum(c.values()):8}"
                     + f"{sum(1 for bs in got if bs):16}{sum(1 for bs in got if len(bs) >= 8):12}"
                     + ("" if len(got) == len(tiles) else f"   (only {len(got)} tiles answered)"))
    for n in (SECOND, NEW):
        tot = near = same = 0
        for r in results.values():
            if r[n]:
                a, s = qv.overlap_share(r[n], r["gpt"])
                tot, near, same = tot + len(r[n]), near + a, same + s
        if tot:
            lines.append(f"{n}: {near} of {tot} boxes ({near / tot:.0%}) near a GPT box, {same} with the same class")
    lines.append("")
    lines.append(f"{TITLES[NEW]}: {spent['in']:,} tokens in / {spent['out']:,} out, cost ${spent['cost']:.4f}, "
                 + (f"{sum(seconds) / len(seconds):.1f} s per call (4 at a time)" if seconds else "no calls answered"))
    text = "\n".join(lines) + "\n"
    print("\n" + text)
    with open(os.path.join(OUT, "summary.txt"), "w", encoding="utf-8") as fh:
        fh.write(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())

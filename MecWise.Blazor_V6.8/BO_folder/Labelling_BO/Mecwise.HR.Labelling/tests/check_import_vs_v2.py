"""Proves label_import.py cuts and asks exactly like the v2 pipeline that made the v7 labels.

Runs the ORIGINAL scripts (C:\\yolo\\v2\\tile.py and autolabel_v3.py) and our copies side by side on
the same photo, all into a temporary folder, and compares:
  1. tiles      - same grid, same tiles kept as "with plants", byte-identical JPEGs
  2. grid image - what GPT is shown (the blue labelled grid) is byte-identical
  3. request    - the body sent to GPT is identical (nothing is sent: requests.post is replaced)
  4. clean-up   - merge() turns the same answers into the same boxes

Usage:  C:\\yolo\\venv\\Scripts\\python.exe check_import_vs_v2.py [photo.jpg]
"""
import json
import os
import random
import shutil
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "tools"))
sys.path.insert(0, r"C:\yolo\v2")

import requests                                   # noqa: E402
from PIL import Image                             # noqa: E402

import autolabel_v3 as v3                         # noqa: E402  the originals
import tile as v2tile                             # noqa: E402
import label_common as lc                         # noqa: E402  ours
import label_import as li                         # noqa: E402

PHOTO = sys.argv[1] if len(sys.argv) > 1 else r"C:\yolo\v2\testphotos\DJI_20260915160002_0739_Z.jpg"
failures = []


def check(ok, what):
    print(("  ok    " if ok else "  FAIL  ") + what)
    if not ok:
        failures.append(what)


tmp = tempfile.mkdtemp(prefix="label_check_")
try:
    frame = os.path.splitext(os.path.basename(PHOTO))[0]

    # 1. tiles: the original tile.py over a folder holding only this photo
    src = os.path.join(tmp, "src")
    v2_out = os.path.join(tmp, "v2_tiles")
    our_out = os.path.join(tmp, "our_tiles")
    os.makedirs(src)
    os.makedirs(our_out)
    shutil.copy2(PHOTO, src)
    argv = sys.argv
    sys.argv = ["tile.py", "--src", src, "--out", v2_out]
    try:
        v2tile.main()
    finally:
        sys.argv = argv

    img, upright = li.open_upright(PHOTO)
    tiles, cols, rows = li.cut_tiles(img, our_out)
    print(f"\n{os.path.basename(PHOTO)}: {img.size[0]}x{img.size[1]}, upright={upright}, {cols}x{rows} grid")
    v2_kept = sorted(os.listdir(v2_out))
    ours_plants = sorted(f"{frame}__r{t['row'] - 1}c{t['col'] - 1}.jpg" for t in tiles if t["plants"])
    check(v2_kept == ours_plants, f"same tiles kept as 'with plants' ({len(v2_kept)} of {len(tiles)})")
    same = 0
    for t in tiles:
        if not t["plants"]:
            continue
        a = open(os.path.join(v2_out, f"{frame}__r{t['row'] - 1}c{t['col'] - 1}.jpg"), "rb").read()
        b = open(os.path.join(our_out, t["file"]), "rb").read()
        same += (a == b)
    check(same == len(v2_kept), f"tile JPEGs byte-identical ({same}/{len(v2_kept)})")

    # 2. the image GPT sees
    sample = [t for t in tiles if t["plants"]][:5]
    grids_same = all(
        v3.with_grid(Image.open(os.path.join(our_out, t["file"]))) == lc.with_grid(Image.open(os.path.join(our_out, t["file"])))
        for t in sample)
    check(grids_same, f"grid image byte-identical ({len(sample)} tiles)")

    # 3. the request body, captured instead of sent
    sent = []

    class FakeResponse:
        status_code = 200

        def raise_for_status(self):
            pass

        def json(self):
            return {"output": [{"type": "message", "content": [{"type": "output_text", "text": "{\"findings\": []}"}]}],
                    "usage": {"input_tokens": 1, "output_tokens": 1}}

    def fake_post(url, headers=None, json=None, timeout=None):
        sent.append({"url": url, "headers": headers, "json": json, "timeout": timeout})
        return FakeResponse()

    real_post = requests.post
    requests.post = fake_post
    try:
        jpeg = lc.with_grid(Image.open(os.path.join(our_out, sample[0]["file"])))
        instr_v3, schema_v3 = v3.build_prompt()
        v3.ask("https://example.invalid", "KEY", "gpt-5.6-sol", jpeg, instr_v3, schema_v3)
        instructions, user_text, schema_name = lc.load_prompt("CHILLI")
        codes = [c for c, _, _ in lc.SEED_CLASSES["CHILLI"]]
        lc.ask("https://example.invalid", "KEY", "gpt-5.6-sol", jpeg, instructions, lc.build_schema(codes), user_text, schema_name)
    finally:
        requests.post = real_post
    check(len(sent) == 2 and sent[0] == sent[1], "request to GPT identical (url, headers, body, timeout)")
    if len(sent) == 2 and sent[0] != sent[1]:
        for k in sent[0]["json"]:
            if sent[0]["json"][k] != sent[1]["json"].get(k):
                print(f"        differs: {k}")

    # 4. box clean-up on made-up answers
    rng = random.Random(7)
    def fake_answer():
        out = []
        for _ in range(rng.randint(0, 8)):
            x, y = rng.uniform(0, 900), rng.uniform(0, 900)
            w, h = rng.uniform(5, 520), rng.uniform(5, 520)
            out.append({"issue": rng.choice(codes), "box": [x, y, x + w, y + h],
                        "severity": rng.choice(["low", "medium", "high"]), "confidence": round(rng.random(), 2)})
        return {"findings": out}
    cases = [[fake_answer()] for _ in range(200)] + [[fake_answer(), fake_answer(), fake_answer()] for _ in range(100)]
    check(all(v3.merge(c, 2 if len(c) >= 3 else 1) == lc.merge(c, 2 if len(c) >= 3 else 1) for c in cases),
          f"box clean-up identical ({len(cases)} made-up answers)")
finally:
    shutil.rmtree(tmp, ignore_errors=True)

print("\nALL CHECKS PASSED" if not failures else f"\n{len(failures)} CHECK(S) FAILED")
sys.exit(1 if failures else 0)

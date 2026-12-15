"""Shared helpers for the Tile Labelling tools (label_import.py, and later label_export_yolo.py).

The tables and rules are in ..\\SPEC.md. Two things here are deliberate copies of the v2 training
pipeline, so a photo labelled in MecWise gives exactly the tiles and the GPT boxes it gave before:

  plant_fraction, tile_grid         from C:\\yolo\\v2\\tile.py
  with_grid, ask, iou, norm_box,    from C:\\yolo\\v2\\autolabel_v3.py
  merge

..\\tests\\check_import_vs_v2.py runs both side by side and fails if they ever drift apart.

SQL goes through sqlcmd with Windows authentication, as autolabel_v3.py does: no driver to install,
and the same login MecWise's own scripts use.
"""
import base64
import collections
import io
import json
import os
import re
import statistics
import subprocess
import tempfile
import time

import numpy as np
import requests
from PIL import Image, ImageDraw, ImageFont, ImageOps

Image.MAX_IMAGE_PIXELS = None

SERVER = r"DESKTOP-9KCFIUQ\SQL2025"
DATABASE = "MecWiseHRV68_STD"
UPLOADS = r"C:\LowCode\MecWiseHRV68_STD\MecWise.Blazor\Uploads"
API_VERSION = "2025-04-01-preview"
DEFAULT_DEPLOYMENT = "gpt-5.6-sol"

DOC_PHOTO = "TLB"         # TRN_LABEL / _DETL / _BOX
DOC_CLASS = "LCS"         # TRN_LABEL_CLS
DEPT_CLASS = "GEN"
TILE_SIZE = 640
OVERLAP = 0.20
MIN_PLANT = 0.12
TILE_QUALITY = 92

# Price per million tokens, as autolabel_v3.py counts it.
PRICE_IN = 1.25
PRICE_OUT = 10.0

# The CHILLI classes, in the v7 model's order (its data.yaml: 0 mosaic, 1 yellowing, 2 pest_damage).
SEED_CLASSES = {
    "CHILLI": [
        ("mosaic", "Mosaic", "#00C8FF"),
        ("yellowing", "Yellowing", "#FFE800"),
        ("pest_damage", "Pest damage", "#FF3B30"),
    ],
    # rice from overhead: named by what is SEEN from above, not by the disease (decided 5 Oct 2026);
    # brown_spot replaced leaf_streak on 9 Oct 2026 (the user could not find leaf streak in the photos)
    "PADDY": [
        ("white_panicle", "White panicle", "#D6409F"),
        ("brown_spot", "Brown spot", "#FF9500"),
        ("pest_damage", "Pest damage", "#FF3B30"),
    ],
}

HERE = os.path.dirname(os.path.abspath(__file__))
PROMPTS = os.path.join(HERE, "prompts")


# ---- SQL --------------------------------------------------------------------------------------

def q(value):
    """A T-SQL N'...' literal, or NULL."""
    if value is None:
        return "NULL"
    return "N'" + str(value).replace("'", "''") + "'"


def fit(value, n):
    value = "" if value is None else str(value).strip()
    return value[:n]


def _sqlcmd(args, timeout=300):
    # "-f o:65001" makes sqlcmd write UTF-8; a bare "-f 65001" only sets the input file's code page here.
    cmd = ["sqlcmd", "-S", SERVER, "-d", DATABASE, "-E", "-C", "-b"] + args
    r = subprocess.run(cmd, capture_output=True, timeout=timeout)
    out = r.stdout.decode("utf-8", errors="replace")
    err = r.stderr.decode("utf-8", errors="replace")
    if r.returncode != 0:
        raise RuntimeError(f"sqlcmd failed ({r.returncode}): {(out + err).strip()[:2000]}")
    return out


def scalar(sql):
    """The first non-empty output line of a query that returns one value."""
    out = _sqlcmd(["-h", "-1", "-W", "-f", "o:65001", "-Q", "SET NOCOUNT ON; " + sql])
    for line in out.splitlines():
        if line.strip():
            return line.strip()
    return ""


def rows(select_sql):
    """Rows as dicts. The query is run FOR JSON, so values with any characters survive the trip.

    The JSON is put in one NVARCHAR(MAX) variable and printed with -y 0: selected directly, SQL Server
    hands it over in 2033-character rows that sqlcmd pads with spaces, which breaks the JSON."""
    sql = ("SET NOCOUNT ON; DECLARE @j NVARCHAR(MAX) = (" + select_sql + " FOR JSON PATH, INCLUDE_NULL_VALUES); "
           "SELECT ISNULL(@j, N'[]') AS j;")
    out = _sqlcmd(["-y", "0", "-f", "o:65001", "-Q", sql])
    for line in out.splitlines():
        text = line.strip()
        if text.startswith("["):
            return json.loads(text)
    return []


def run_script(sql_text, keep_as=None):
    """Runs a whole script (one transaction, written by the caller) from a UTF-8 file."""
    fd, path = tempfile.mkstemp(suffix=".sql", prefix="label_")
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            fh.write(sql_text)
        if keep_as:
            with open(keep_as, "w", encoding="utf-8") as fh:
                fh.write(sql_text)
        return _sqlcmd(["-f", "i:65001,o:65001", "-i", path])
    finally:
        try:
            os.remove(path)
        except OSError:
            pass


def next_run_no(comp, dept):
    """A fresh TLB running number from CP_RUN_NO, checked against TRN_LABEL, as the app does it
    (InspectReviewStore.NextRunNo). The first call creates the TLB counter (YYMM prefix)."""
    for _ in range(5):
        run = scalar(
            "DECLARE @r INT = 0, @run NVARCHAR(10) = N''; "
            f"EXEC dbo.CP_RUN_NO @RET_VAL = @r OUTPUT, @CMD = N'GN', @COMP_CODE = {q(comp)}, "
            f"@DOC_TYPE = {q(DOC_PHOTO)}, @DEPT_CODE = {q(dept)}, @RUN_NO = @run OUTPUT; "
            "SELECT ISNULL(@run, N'');")
        if not run:
            break
        taken = scalar(
            f"SELECT COUNT(*) FROM dbo.TRN_LABEL WHERE COMP_CODE = {q(comp)} AND DOC_TYPE = {q(DOC_PHOTO)} "
            f"AND DEPT_CODE = {q(dept)} AND RUN_NO = {q(run)}")
        if taken == "0":
            return run
    raise RuntimeError(f"no running number from CP_RUN_NO ({comp}/{DOC_PHOTO}/{dept})")


def credentials(deployment):
    """Endpoint and key from SV_MF_OPENAI, exactly as autolabel_v3.py reads them."""
    q_ = ("SET NOCOUNT ON; SELECT TOP 1 END_PT + '|' + API_KEY FROM SV_MF_OPENAI "
          f"WHERE DEPL_NAME='{deployment}' AND ISNULL(API_KEY,'')<>''")
    out = subprocess.check_output(["sqlcmd", "-S", SERVER, "-d", DATABASE,
                                   "-E", "-C", "-h", "-1", "-W", "-Q", q_], text=True)
    line = next(l.strip() for l in out.splitlines() if l.strip())
    endpoint, key = line.split("|", 1)
    return endpoint.rstrip("/"), key


# ---- classes ----------------------------------------------------------------------------------

def load_classes(comp, use_case):
    """The use case's classes in display order: [{code, name, colour, active}]."""
    found = rows(
        "SELECT CLS_CODE AS code, CLS_NAME AS name, COLOUR AS colour, ACTIVE AS active "
        f"FROM dbo.TRN_LABEL_CLS WHERE COMP_CODE = {q(comp)} AND DOC_TYPE = {q(DOC_CLASS)} "
        f"AND DEPT_CODE = {q(DEPT_CLASS)} AND RUN_NO = {q(use_case)} ORDER BY LINE_NO")
    for c in found:
        c["active"] = (c.get("active") or "Y").strip().upper() != "N"
    return found


def seed_classes(comp, use_case, user):
    """First import of a use case with no classes yet: write its seed list (CHILLI only)."""
    seed = SEED_CLASSES.get(use_case.upper())
    if not seed:
        raise SystemExit(f"use case {use_case} has no classes yet - add them in Manage classes first")
    lines = ["SET NOCOUNT ON; SET XACT_ABORT ON;", "BEGIN TRAN;"]
    for i, (code, name, colour) in enumerate(seed, 1):
        lines.append(
            "INSERT INTO dbo.TRN_LABEL_CLS (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, "
            "CLS_CODE, CLS_NAME, COLOUR, ACTIVE, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) VALUES ("
            f"{q(comp)}, {q(DOC_CLASS)}, {q(DEPT_CLASS)}, {q(use_case)}, {i * 10}, "
            f"{q(code)}, {q(name)}, {q(colour)}, N'Y', dbo.GetLocDate(), {q(user)}, dbo.GetLocDate(), {q(user)});")
    lines.append("COMMIT;")
    run_script("\n".join(lines) + "\n")


def pre_label_mode(use_case):
    """How new photos of a use case get their first boxes: "gpt" or "none" ("pre_label" in the prompt file, default
    "gpt"); None when the use case has no prompt file."""
    path = os.path.join(PROMPTS, use_case.upper() + ".json")
    if not os.path.exists(path):
        return None
    with open(path, encoding="utf-8") as fh:
        mode = str(json.load(fh).get("pre_label", "gpt")).strip().lower()
    return mode if mode in ("gpt", "none") else "gpt"


def box_limits(use_case):
    """(smallest, largest) box side GPT may draw, on the 0-1000 tile scale: box_min / box_max in the prompt file,
    else chilli's 25 / 450 (sized for one chilli leaf)."""
    with open(os.path.join(PROMPTS, use_case.upper() + ".json"), encoding="utf-8") as fh:
        p = json.load(fh)
    return float(p.get("box_min", 25)), float(p.get("box_max", 450))


EXAMPLE_EXT = (".jpg", ".jpeg", ".png")
EXAMPLE_MAX_SIDE = 640


def load_examples(use_case, codes, force=False):
    """Reference photos GPT sees before every tile: prompts\\<USE_CASE>_examples\\<class code>\\*.jpg|png, at most
    examples_per_class (3) each, shrunk to 640 px. Used only when the prompt file says "examples": true (or force,
    for an A/B test). Returns (intro text, [(class code, jpeg bytes)]); ([], ...) means none."""
    with open(os.path.join(PROMPTS, use_case.upper() + ".json"), encoding="utf-8") as fh:
        p = json.load(fh)
    if not (force or p.get("examples")):
        return "", []
    root = os.path.join(PROMPTS, use_case.upper() + "_examples")
    out = []
    for code in codes:
        folder = os.path.join(root, code)
        files = sorted(f for f in os.listdir(folder) if f.lower().endswith(EXAMPLE_EXT)) if os.path.isdir(folder) else []
        for f in files[:int(p.get("examples_per_class", 3))]:
            im = ImageOps.exif_transpose(Image.open(os.path.join(folder, f))).convert("RGB")
            im.thumbnail((EXAMPLE_MAX_SIDE, EXAMPLE_MAX_SIDE))
            buf = io.BytesIO()
            im.save(buf, "JPEG", quality=85)
            out.append((code, buf.getvalue()))
    return p.get("examples_intro", ""), out


def load_prompt(use_case):
    path = os.path.join(PROMPTS, use_case.upper() + ".json")
    if not os.path.exists(path):
        raise SystemExit(f"no AI prompt for use case {use_case}: expected {path} (or run with --no-ai)")
    with open(path, encoding="utf-8") as fh:
        p = json.load(fh)
    return p["instructions"], p["user_text"], p.get("schema_name", "inspect_tile")


def build_schema(codes, with_empty=False):
    """autolabel_v3.py's answer shape, with the issue list taken from the use case's classes. with_empty (a use case
    without the green check, tiling_job's "plant_check": false): GPT first says whether the tile has anything to check."""
    schema = {
        "type": "object", "additionalProperties": False, "required": ["findings"],
        "properties": {"findings": {"type": "array", "items": {
            "type": "object", "additionalProperties": False,
            "required": ["issue", "box", "severity", "confidence"],
            "properties": {
                "issue": {"type": "string", "enum": list(codes)},
                "box": {"type": "array", "items": {"type": "number"}, "minItems": 4,
                        "maxItems": 4,
                        "description": "x1,y1,x2,y2 on the 0-1000 grid scale, origin top-left"},
                "severity": {"type": "string", "enum": ["low", "medium", "high"]},
                "confidence": {"type": "number"},
            }}}},
    }
    if with_empty:
        schema["required"] = ["nothing_to_check", "findings"]
        schema["properties"] = {
            "nothing_to_check": {"type": "boolean",
                                 "description": "true when the tile shows none of what you inspect, only background"},
            **schema["properties"]}
    return schema


# ---- tiles (copied from C:\yolo\v2\tile.py) ---------------------------------------------------

def plant_fraction(tile):
    """Rough share of the tile that is vegetation, so we can skip pure ground-sheet tiles.

    Excess-green (2G-R-B) over Otsu-ish fixed threshold. It only has to be good enough to
    tell 'all grey woven sheet' from 'leaves', which is a very easy call on these photos.
    """
    a = np.asarray(tile.convert("RGB"), dtype=np.int16)
    r, g, b = a[..., 0], a[..., 1], a[..., 2]
    exg = 2 * g - r - b
    return float((exg > 20).mean())


def tile_grid(W, H, size=TILE_SIZE, overlap=OVERLAP):
    """Tile origins (xs, ys) exactly as tile.py lays them out: a fixed step, with the last tile in
    each direction pulled back to the edge rather than padded."""
    step = int(size * (1 - overlap))
    xs = list(range(0, max(W - size, 0) + 1, step)) or [0]
    ys = list(range(0, max(H - size, 0) + 1, step)) or [0]
    if xs[-1] + size < W:
        xs.append(W - size)
    if ys[-1] + size < H:
        ys.append(H - size)
    return xs, ys


# ---- GPT (copied from C:\yolo\v2\autolabel_v3.py) ----------------------------------------------

def with_grid(img):
    """Blue 10x10 grid with x0..x900 / y0..y900 chips - the model reads box coords off it."""
    bmp = img.convert("RGB").copy()
    d = ImageDraw.Draw(bmp, "RGBA")
    w, h = bmp.size
    font = None
    for face in ("arial.ttf", "DejaVuSans.ttf"):     # Windows has Arial; the Linux cloud job has DejaVu
        try:
            font = ImageFont.truetype(face, max(11, int(min(w, h) / 45)))
            break
        except OSError:
            pass
    font = font or ImageFont.load_default()
    for i in range(11):
        x, y = w * i / 10, h * i / 10
        d.line([(x, 0), (x, h)], fill=(0, 90, 255, 130), width=1)
        d.line([(0, y), (w, y)], fill=(0, 90, 255, 130), width=1)
        if i < 10:
            for label, lx, ly in ((f"x{i*100}", x + 3, 3), (f"y{i*100}", 3, y + 3)):
                bb = d.textbbox((lx, ly), label, font=font)
                d.rectangle([bb[0] - 2, bb[1] - 1, bb[2] + 2, bb[3] + 1], fill=(0, 90, 255, 200))
                d.text((lx, ly), label, fill="white", font=font)
    buf = io.BytesIO()
    bmp.save(buf, "JPEG", quality=90)
    return buf.getvalue()


def ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
    """examples = (intro text, [(class code, jpeg)]) from load_examples: shown BEFORE the tile, so every request of
    a run starts with the same instructions + examples (Azure can reuse that prefix). None/empty = autolabel_v3's request."""
    content = []
    if examples and examples[1]:
        content.append({"type": "input_text", "text": examples[0]})
        for code, ex in examples[1]:
            content.append({"type": "input_text", "text": f"Reference photo of {code}:"})
            content.append({"type": "input_image", "image_url": "data:image/jpeg;base64," + base64.b64encode(ex).decode(),
                            "detail": "high"})
    content += [
        {"type": "input_text", "text": user_text},
        {"type": "input_image",
         "image_url": "data:image/jpeg;base64," + base64.b64encode(jpeg).decode(),
         "detail": "high"}]
    body = {
        "model": deployment, "instructions": instructions,
        "input": [{"role": "user", "content": content}],
        "text": {"format": {"type": "json_schema", "name": schema_name,
                            "strict": True, "schema": schema}},
        "max_output_tokens": 6000,
    }
    url = f"{endpoint}/openai/responses?api-version={API_VERSION}"
    for attempt in range(4):
        r = requests.post(url, headers={"api-key": key, "Content-Type": "application/json"},
                          json=body, timeout=180)
        if r.status_code in (429, 500, 502, 503, 504) and attempt < 3:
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
    ix = max(0, min(a[2], b[2]) - max(a[0], b[0]))
    iy = max(0, min(a[3], b[3]) - max(a[1], b[1]))
    inter = ix * iy
    u = (a[2]-a[0])*(a[3]-a[1]) + (b[2]-b[0])*(b[3]-b[1]) - inter
    return inter / u if u > 0 else 0


def norm_box(b):
    x1, y1, x2, y2 = [max(0, min(1000, float(v))) for v in b]
    return [min(x1, x2), min(y1, y2), max(x1, x2), max(y1, y2)]


def merge(runs, needed, box_min=25, box_max=450):
    clusters = []
    for r, res in enumerate(runs):
        for f in res.get("findings", []):
            box = norm_box(f["box"])
            w, h = box[2] - box[0], box[3] - box[1]
            # a chilli leaf is ~80-300 units; anything much bigger is a clump, anything tiny is noise.
            # Other crops set their own limits in prompts\<USE_CASE>.json (box_limits below).
            if w < box_min or h < box_min or w > box_max or h > box_max:
                continue
            best = None
            for c in clusters:
                if c["issue"] != f["issue"] or any(x["run"] == r for x in c["members"]):
                    continue
                if any(iou(x["box"], box) >= 0.3 for x in c["members"]):
                    best = c
                    break
            m = {"run": r, "box": box, "conf": float(f["confidence"]),
                 "sev": f.get("severity", "medium")}
            if best:
                best["members"].append(m)
            else:
                clusters.append({"issue": f["issue"], "members": [m]})
    kept = []
    for c in clusters:
        if len(c["members"]) < needed:
            continue
        ms = c["members"]
        box = [statistics.median(x["box"][i] for x in ms) for i in range(4)]
        kept.append({"issue": c["issue"], "box": [round(v) for v in box],
                     "severity": max(ms, key=lambda x: x["conf"])["sev"],
                     "confidence": round(sum(x["conf"] for x in ms) / len(ms), 2),
                     "agreed": f"{len(ms)}/{len(runs)}"})
    return kept


# ---- several AIs (the 3-AI build, 16 Nov 2026) --------------------------------------------------
# Several AIs label every tile on their own; their boxes on the same spot become one box that says how many AIs agree
# on its name (Tile Labelling shows Likely / Maybe / Check). Tested on photos _0028 and _0006 (C:\cloud\imagev1\
# three_ai_test_0028): boxes 2 or 3 AIs agreed on were right about 2 in 3, boxes one AI drew about 1 in 6.
# The AIs MecWise offers, by the id its settings keep ("ais": [{model, zoom}], MecWise's Which AIs draw boxes;
# LABELLING_BLZ_CLOUD.cs AiModels - keep the two lists in step, the offline test compares them). "gpt" is the job's own
# Azure deployment, read off its blue grid as always; the others go through OpenRouter. coords: how an AI gives a box
# ("xy" = [x1, y1, x2, y2]; "yx" = Gemini's own box_2d [ymin, xmin, ymax, xmax]), both on 0-1000 of the image.
OPENROUTER_URL = "https://openrouter.ai/api/v1/chat/completions"
AI_MODELS = {
    "gpt": {"name": "GPT", "kind": "azure", "coords": "xy"},
    "google/gemini-4-argon": {"name": "Gemini 4 Argon", "kind": "openrouter", "coords": "yx", "reasoning": {"effort": "low"}},
    "qwen/qwen3.8-flash": {"name": "Qwen 3.8 Flash", "kind": "openrouter", "coords": "xy", "reasoning": {"effort": "low"}},
    # Added 11 Dec 2026 (tiling_job/12) for a demo the user's boss asked for; asked as the 11 Dec test asked it (reasoning
    # low): 2 of 56 boxes found vs Qwen 3.8 Flash 4 (C:\cloud\imagev1\three_ai_test_0028\qwen4\max_summary.txt), ~1 min a call.
    "qwen/qwen4-max": {"name": "Qwen 4 Max", "kind": "openrouter", "coords": "xy", "reasoning": {"effort": "low"}},
    "anthropic/claude-sonnet-5.5": {"name": "Claude Sonnet 5.5", "kind": "openrouter", "coords": "xy"},
}
MAX_AI_BOXES = 10          # each AI keeps at most this many boxes on a tile (the user's fixed limit, 16 Nov 2026)
SAME_SPOT_IOU = 0.3        # boxes of different AIs that overlap this much are the same spot
ZOOM_PART = 0.55           # a zoomed piece is 55% of the tile's width and height (352 of 640 px): 4 pieces at the corners,
ZOOM_SHOW = 768            # overlapping in the middle, each enlarged to this many px on its longer side
ZOOM_NOTE = "this image is a zoomed-in close-up, so "
AT_MOST_LINE = re.compile(r"^Report AT MOST \d+ findings, and ", re.M)
POSITIONS_LINE = re.compile(r"^POSITIONS:.*$", re.M)
BOX_SIZE_LINE = re.compile(r"^(BOX SIZE[^:\n]*:[ \t]*)(.*)$", re.M)


def ais_of(settings):
    """[{"model", "zoom"}] from a use case's settings ("ais"), in order, each model once; none = GPT alone without zoom,
    which is labelling as it was before 16 Nov 2026. An AI this job doesn't know stops the run: MecWise offers it, so
    the job has to be updated before it can ask it."""
    out, seen = [], set()
    for a in (settings or {}).get("ais") or []:
        if not isinstance(a, dict):
            continue
        model = str(a.get("model") or "").strip()
        if not model or model in seen:
            continue
        if model not in AI_MODELS:
            raise SystemExit(f'the settings name an AI this job doesn\'t know: "{model}" - update the job first')
        seen.add(model)
        out.append({"model": model, "zoom": a.get("zoom") is True or str(a.get("zoom")).strip().lower() == "true"})
    return out or [{"model": "gpt", "zoom": False}]


def gpt_alone(ais):
    """True for GPT alone without zoom: the job then labels exactly as before (label_import.prelabel)."""
    return len(ais) == 1 and ais[0]["model"] == "gpt" and not ais[0]["zoom"]


def ai_wording(instructions, model, zoom=False, factor=1 / ZOOM_PART):
    """The use case's instructions as one AI gets them (MecWise: "Every AI gets these. MecWise adjusts the small
    technical parts for each AI itself"). GPT keeps them as they are: it reads positions off its blue grid. The others
    get a POSITIONS line in their own box format instead of the grid's (or one at the end when there is none; the grid
    line's "tightly around ..." stays), and no "Report AT MOST n" limit: the job keeps each AI to MAX_AI_BOXES instead.
    These are the wordings the 16 Nov 2026 tests used. Zoomed, the BOX SIZE line's sizes grow by factor (zoom_wording)."""
    spec = AI_MODELS[model]
    text = instructions
    if spec["kind"] != "azure":
        text = AT_MOST_LINE.sub("Report every finding you can clearly see - there is no set number - and ", text, count=1)
        old = POSITIONS_LINE.search(text)
        tail = re.search(r"tightly around (.+)$", old.group(0)) if old else None
        around = tail.group(1) if tail else "what you report."
        pos = ("POSITIONS: give each finding's box_2d as [ymin, xmin, ymax, xmax] normalized to 0-1000 of the image height "
               "and width, origin top-left, tightly around " + around) if spec["coords"] == "yx" else (
              "POSITIONS: give each finding's box as [x1, y1, x2, y2] on a 0-1000 scale of the image width and height, "
              "origin top-left (0,0 = top-left corner, 1000,1000 = bottom-right corner), tightly around " + around)
        text = text[:old.start()] + pos + text[old.end():] if old else text.rstrip() + "\n\n" + pos
    return zoom_wording(text, factor) if zoom else text


def zoom_wording(text, factor):
    """A zoomed piece shows things bigger: every number in the BOX SIZE line (after its heading) grows by factor, at
    most 1000, and the line says the image is a close-up; without such a line, one short note says so at the end."""
    m = BOX_SIZE_LINE.search(text)
    if m:
        body = re.sub(r"\d+", lambda d: str(min(1000, round(int(d.group()) * factor))), m.group(2))
        return text[:m.start()] + m.group(1) + ZOOM_NOTE + body + text[m.end():]
    return (text.rstrip() + f"\n\nZOOM: this image is a zoomed-in close-up of part of a larger view, enlarged about "
            f"{factor:.1f} times, so everything in it looks about {factor:.1f} times bigger than usual.")


def ai_schema(codes, coords, with_empty=False):
    """build_schema for an OpenRouter AI: its own box format and a plain description (no grid)."""
    schema = build_schema(codes, with_empty)
    item = schema["properties"]["findings"]["items"]
    if coords == "yx":
        p = item["properties"]
        item["properties"] = {"issue": p["issue"],
                              "box_2d": dict(p["box"], description="[ymin, xmin, ymax, xmax] normalized to 0-1000, origin top-left"),
                              "severity": p["severity"], "confidence": p["confidence"]}
        item["required"] = ["issue", "box_2d", "severity", "confidence"]
    else:
        item["properties"]["box"]["description"] = "[x1, y1, x2, y2] on a 0-1000 scale of the image, origin top-left"
    return schema


def _json_answer(text):
    t = re.sub(r"^```(?:json)?\s*|\s*```$", "", (text or "").strip())
    try:
        return json.loads(t)
    except ValueError:
        a, b = t.find("{"), t.rfind("}")
        if a >= 0 and b > a:
            return json.loads(t[a:b + 1])
        raise


def ask_openrouter(key, model, jpeg, instructions, schema, user_text, schema_name="inspect_tile"):
    """One OpenRouter request, as the 16 Nov 2026 tests asked: the instructions, the question, the image, and a strict
    answer shape that only a provider supporting it may serve. Returns (answer, tokens in, tokens out, cost in US$ as
    OpenRouter bills it). Busy or failing answers are tried 4 times."""
    spec = AI_MODELS[model]
    body = {"model": model, "max_tokens": 8000,
            "messages": [{"role": "system", "content": instructions},
                         {"role": "user", "content": [
                             {"type": "text", "text": user_text},
                             {"type": "image_url", "image_url": {"url": "data:image/jpeg;base64," + base64.b64encode(jpeg).decode()}}]}],
            "response_format": {"type": "json_schema", "json_schema": {"name": schema_name, "strict": True, "schema": schema}},
            "provider": {"require_parameters": True}, "usage": {"include": True}}
    if spec.get("reasoning"):
        body["reasoning"] = spec["reasoning"]
    last = ""
    for attempt in range(4):
        try:
            r = requests.post(OPENROUTER_URL, json=body, timeout=300,
                              headers={"Authorization": "Bearer " + key, "Content-Type": "application/json",
                                       "X-Title": "MecWise labelling"})
        except requests.RequestException as ex:
            last = f"network: {str(ex)[:200]}"
            time.sleep(5 * (attempt + 1))
            continue
        if r.status_code in (408, 429, 500, 502, 503, 504):
            last = f"HTTP {r.status_code}: {r.text[:200]}"
            time.sleep(5 * (attempt + 1))
            continue
        if r.status_code != 200:
            raise RuntimeError(f"HTTP {r.status_code}: {r.text[:300]}")
        j = r.json()
        if j.get("error"):
            last = f"error: {json.dumps(j['error'])[:300]}"
            time.sleep(5 * (attempt + 1))
            continue
        u = j.get("usage") or {}
        try:
            res = _json_answer(((j.get("choices") or [{}])[0].get("message") or {}).get("content") or "")
        except ValueError as ex:
            last = f"not JSON: {str(ex)[:150]}"
            time.sleep(2)
            continue
        return res, int(u.get("prompt_tokens") or 0), int(u.get("completion_tokens") or 0), float(u.get("cost") or 0)
    raise RuntimeError("gave up - " + last)


def zoom_pieces(img):
    """The 4 zoomed pieces of a tile (or of a whole image): each ZOOM_PART of its width and height, at its four corners
    (so they overlap in the middle; on a 640 px tile, 352 px at 0 and 288), enlarged to ZOOM_SHOW px on the longer
    side. [(x, y, w, h, enlarged piece)] - x, y, w, h in the tile's pixels."""
    W, H = img.size
    pw, ph = max(1, round(W * ZOOM_PART)), max(1, round(H * ZOOM_PART))
    scale = ZOOM_SHOW / max(pw, ph)
    out = []
    for ox, oy in ((0, 0), (W - pw, 0), (0, H - ph), (W - pw, H - ph)):
        piece = img.crop((ox, oy, ox + pw, oy + ph)).resize((max(1, round(pw * scale)), max(1, round(ph * scale))),
                                                            Image.LANCZOS)
        out.append((ox, oy, pw, ph, piece))
    return out


def piece_box_to_tile(box, piece, tile_size):
    """A box on a piece's 0-1000 scale -> the same box on the tile's 0-1000 scale."""
    ox, oy, pw, ph = piece
    W, H = tile_size
    return [(ox + box[0] * pw / 1000) * 1000 / W, (oy + box[1] * ph / 1000) * 1000 / H,
            (ox + box[2] * pw / 1000) * 1000 / W, (oy + box[3] * ph / 1000) * 1000 / H]


def as_answer(res):
    """An AI's answer as the {"findings": [...]} object it was asked for (tiling_job/13). Qwen 4 Max once answered with a
    list (11 Dec 2026: "'list' object has no attribute 'get'" failed a whole photo): a list of findings is read as the
    findings; any other answer that is not an object raises, so only that AI fails, on that tile."""
    if isinstance(res, dict):
        return res
    if isinstance(res, list) and len(res) == 1 and isinstance(res[0], dict) and "findings" in res[0]:
        return res[0]
    if isinstance(res, list) and all(isinstance(f, dict) for f in res):
        return {"findings": res}
    raise ValueError("the answer is not a JSON object: " + str(res)[:100])


def ai_findings(res, coords):
    """An AI's answer as [{"cls", "box" (x1, y1, x2, y2 on 0-1000, in order), "conf"}]; Gemini's box_2d is turned round."""
    found = []
    for f in (res or {}).get("findings") or []:
        if not isinstance(f, dict):
            continue
        b = f.get("box_2d") if coords == "yx" else f.get("box")
        if not isinstance(b, list) or len(b) != 4:
            continue
        try:
            b = [float(v) for v in b]
            conf = float(f.get("confidence", 0.5) if f.get("confidence") is not None else 0.5)
        except (TypeError, ValueError):
            continue
        if coords == "yx":
            b = [b[1], b[0], b[3], b[2]]
        found.append({"cls": f.get("issue"), "box": norm_box(b), "conf": conf})
    return found


def box_area(b):
    return max(0.0, b[2] - b[0]) * max(0.0, b[3] - b[1])


def dedupe(boxes):
    """One AI's boxes from overlapping zoomed pieces: one box per thing - the same name and IoU >= 0.5, or the smaller
    mostly (70%) inside the bigger; the bigger stays."""
    keep = []
    for b in sorted(boxes, key=lambda b: -box_area(b["box"])):
        dup = False
        for k in keep:
            if k["cls"] != b["cls"]:
                continue
            a, c = b["box"], k["box"]
            inter = max(0, min(a[2], c[2]) - max(a[0], c[0])) * max(0, min(a[3], c[3]) - max(a[1], c[1]))
            if iou(a, c) >= 0.5 or inter >= 0.7 * max(min(box_area(a), box_area(c)), 1e-9):
                dup = True
                break
        if not dup:
            keep.append(b)
    return keep


def ai_boxes(findings, codes, box_min, box_max):
    """One AI's boxes on one tile: the use case's classes only, sides within the size limits (0-1000 of the tile), at
    most MAX_AI_BOXES - the most confident first, then the bigger."""
    ok = [f for f in findings if f["cls"] in codes
          and box_min <= f["box"][2] - f["box"][0] <= box_max and box_min <= f["box"][3] - f["box"][1] <= box_max]
    ok.sort(key=lambda f: (-f["conf"], -box_area(f["box"])))
    return ok[:MAX_AI_BOXES]


def spots(per_ai, order):
    """The AIs' boxes on one tile, made one per spot (as the 16 Nov 2026 tests decided): biggest first, a box joins the
    spot it overlaps most (IoU >= SAME_SPOT_IOU) that has no box of its AI yet, and a spot's box is the average of its
    boxes. Its name is the one most of its AIs gave (a tie goes to the AI earlier in order), and agree = how many gave it.
    Each AI keeps its own box there too (tiling_job/11, 23 Nov 2026: MecWise's Compare AIs shows where each AI drew).
    per_ai: {model: [{"cls", "box"}]}. Returns [{"cls", "box", "agree", "ais": [{"model", "cls", "box"}]}], top to bottom."""
    every = [{"model": m, "cls": b["cls"], "box": list(b["box"])} for m in order for b in per_ai.get(m, [])]
    every.sort(key=lambda b: -box_area(b["box"]))
    found = []
    for b in every:
        best, best_v = None, SAME_SPOT_IOU
        for s in found:
            if any(x["model"] == b["model"] for x in s["m"]):
                continue
            v = iou(s["box"], b["box"])
            if v >= best_v:
                best, best_v = s, v
        if best:
            best["m"].append(b)
            best["box"] = [sum(x["box"][i] for x in best["m"]) / len(best["m"]) for i in range(4)]
        else:
            found.append({"m": [b], "box": list(b["box"])})
    out = []
    for s in found:
        count = collections.Counter(x["cls"] for x in s["m"])
        top = None
        for x in sorted(s["m"], key=lambda x: order.index(x["model"])):
            if top is None or count[x["cls"]] > count[top]:
                top = x["cls"]
        members = sorted(s["m"], key=lambda x: order.index(x["model"]))
        out.append({"cls": top, "box": [round(v, 1) for v in s["box"]], "agree": count[top],
                    "ais": [{"model": x["model"], "cls": x["cls"], "box": [round(v, 1) for v in x["box"]]} for x in members]})
    out.sort(key=lambda s: (s["box"][1], s["box"][0]))
    return out


# ---- small helpers ----------------------------------------------------------------------------

def progress_sql(done, total, boxes):
    """PROGRESS as a T-SQL expression: "6 / 42 · 37 boxes" (the dot is U+00B7, kept out of the file)."""
    unit = "box" if boxes == 1 else "boxes"
    return f"N'{done} / {total} ' + NCHAR(183) + N' {boxes} {unit}'"


def box_text(box):
    """[x1, y1, x2, y2] on the 0-1000 scale -> "x1,y1,x2,y2", at most 1 decimal."""
    out = []
    for v in box:
        v = round(float(v), 1)
        out.append(str(int(v)) if v == int(v) else f"{v:.1f}")
    return ",".join(out)

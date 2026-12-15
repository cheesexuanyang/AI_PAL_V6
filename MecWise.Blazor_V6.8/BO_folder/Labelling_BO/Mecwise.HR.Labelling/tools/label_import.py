"""Load new photos into the Tile Labelling module (round 1: GPT pre-labels every tile).

For each photo:
  1. a running number from CP_RUN_NO (doc type TLB)
  2. the photo, upright, into <Uploads>\\label\\<RUN_NO>\\
  3. its 640px tiles (20% overlap, last tile pulled back to the edge - as C:\\yolo\\v2\\tile.py)
     into <Uploads>\\label\\<RUN_NO>\\tiles\\r<row>c<col>.jpg, 1-based like the screen
  4. GPT boxes on every tile with plants (as C:\\yolo\\v2\\autolabel_v3.py: same grid overlay,
     prompt, answer shape and clean-up); mostly-ground tiles are NO_PLANTS and not asked
  5. one TRN_LABEL row, a TRN_LABEL_DETL row per tile and a TRN_LABEL_BOX row per AI box,
     in one transaction - then the photo shows up in the Labelling list.

Usage:
  python label_import.py --photos C:\\yolo\\v2\\testphotos\\DJI_..._0739_Z.jpg --use-case CHILLI --batch "Test photos"
  python label_import.py --photos C:\\photos\\flight_02 --use-case CHILLI
  python label_import.py --photos ... --use-case CHILLI --no-ai          # tiles only, no GPT
  python label_import.py --photos ... --use-case CHILLI --no-ai --dry-run C:\\temp\\out
                                                   # files and the SQL into a folder; no DB, no Uploads
  python label_import.py --remove 2610000003       # take a photo out again (rows + files)

The rules and tables are in ..\\SPEC.md.
"""
import argparse
import collections
import glob
import hashlib
import io
import os
import shutil
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor

from PIL import Image, ImageOps

import label_common as lc

USER = "LABEL-IMPORT"   # CREA_BY / USER_LOG on the rows this script writes
PHOTO_EXT = (".jpg", ".jpeg")


def find_photos(paths):
    found = []
    for p in paths:
        if os.path.isdir(p):
            for ext in ("*.jpg", "*.jpeg", "*.JPG", "*.JPEG"):
                found += glob.glob(os.path.join(p, ext))
        elif os.path.isfile(p) and p.lower().endswith(PHOTO_EXT):
            found.append(p)
        else:
            raise SystemExit(f"not a photo or folder: {p}")
    seen, out = set(), []
    for f in sorted(found, key=lambda s: s.lower()):
        key = os.path.normcase(os.path.abspath(f))
        if key not in seen:
            seen.add(key)
            out.append(f)
    return out


def safe_name(name):
    keep = "".join(c if (c.isalnum() or c in "._-") else "_" for c in os.path.basename(name)).strip("._")
    if len(keep) > 120:
        keep = keep[-120:]
    return keep or "photo.jpg"


def data_split(file_name):
    """train / val per photo, fixed for good: about 1 photo in 5 goes to val."""
    return "val" if int(hashlib.sha1(file_name.encode("utf-8")).hexdigest(), 16) % 5 == 0 else "train"


def open_upright(path):
    """(image as RGB, upright) and whether the file was already upright (EXIF orientation 1)."""
    img = Image.open(path)
    orientation = img.getexif().get(0x0112, 1)
    if orientation in (None, 1):
        return img.convert("RGB"), True
    return ImageOps.exif_transpose(img).convert("RGB"), False


def cut_tiles(img, tiles_dir, whole=False):
    """Every grid position, saved; plants tells which ones GPT should look at. A photo side shorter than a tile gives
    tiles that short (as "w"/"h" always said): the crop used to run past the photo and PIL filled the rest with black,
    so MecWise squeezed a black-edged square into the photo's shape (Test Plan 3, EC-4, 26 Oct 2026). Photos of 640 px
    and more are cut exactly as before. whole: the photo is one tile, all of it (a use case's "cut": "whole")."""
    W, H = img.size
    xs, ys = ([0], [0]) if whole else lc.tile_grid(W, H)
    size_w, size_h = (W, H) if whole else (min(lc.TILE_SIZE, W), min(lc.TILE_SIZE, H))
    tiles = []
    for ri, y in enumerate(ys):
        for ci, x in enumerate(xs):
            tile = img.crop((x, y, x + size_w, y + size_h))
            name = f"r{ri + 1}c{ci + 1}.jpg"
            tile.save(os.path.join(tiles_dir, name), quality=lc.TILE_QUALITY)
            tiles.append({
                "no": ri * len(xs) + ci + 1, "row": ri + 1, "col": ci + 1, "x": x, "y": y,
                "w": size_w, "h": size_h, "file": name,
                "plants": lc.plant_fraction(tile) >= lc.MIN_PLANT,
                "boxes": [], "failed": False,
            })
    return tiles, len(xs), len(ys)


def prelabel(tiles, tiles_dir, ai, workers):
    """GPT on every tile with plants. Returns (tokens in, tokens out, tiles that failed)."""
    lock = threading.Lock()
    tot = {"in": 0, "out": 0, "failed": 0}

    def work(t):
        try:
            jpeg = lc.with_grid(Image.open(os.path.join(tiles_dir, t["file"])))
            res, ti, to = lc.ask(ai["endpoint"], ai["key"], ai["deployment"], jpeg,
                                 ai["instructions"], ai["schema"], ai["user_text"], ai["schema_name"], ai["examples"])
            t["boxes"] = [{"cls": f["issue"], "box": f["box"]}
                          for f in lc.merge([res], 1, ai["box_min"], ai["box_max"]) if f["issue"] in ai["codes"]]
            # only asked without the green check (tiling_job): GPT says the tile has nothing to check, and drew nothing
            t["empty"] = bool(res.get("nothing_to_check")) and not t["boxes"]
            with lock:
                tot["in"] += ti
                tot["out"] += to
        except Exception as ex:   # one tile failing must not lose the photo: a person checks every tile anyway
            t["failed"] = True
            with lock:
                tot["failed"] += 1
            print(f"    tile {t['no']} ({t['file']}): AI failed - {str(ex)[:160]}", flush=True)

    todo = [t for t in tiles if t["plants"]]
    with ThreadPoolExecutor(max_workers=workers) as pool:
        list(pool.map(work, todo))
    return tot["in"], tot["out"], tot["failed"]


def _ask_ai(setup, a, view, zoomed, raw):
    """One AI's answer for one view (the whole tile, or one enlarged piece): (answer, tokens in, tokens out, cost US$).
    The answer is always an object (lc.as_answer): an odd one raises here, inside the caller's try, so it fails only
    that AI on that tile, never the photo (tiling_job/13)."""
    instructions = a["instructions_zoom"] if zoomed else a["instructions"]
    if lc.AI_MODELS[a["model"]]["kind"] == "azure":
        res, ti, to = lc.ask(setup["endpoint"], setup["key"], setup["deployment"], lc.with_grid(view), instructions,
                             a["schema"], setup["user_text"], setup["schema_name"], setup["examples"])
        return lc.as_answer(res), ti, to, (ti * lc.PRICE_IN + to * lc.PRICE_OUT) / 1e6
    if raw is None:
        buf = io.BytesIO()
        view.save(buf, "JPEG", quality=92)
        raw = buf.getvalue()
    res, ti, to, cost = lc.ask_openrouter(setup["openrouter_key"], a["model"], raw, instructions, a["schema"],
                                          setup["user_text"], setup["schema_name"])
    return lc.as_answer(res), ti, to, cost


def prelabel_ais(tiles, tiles_dir, setup, workers):
    """Several AIs on every tile with plants (the 3-AI build, 16 Nov 2026; tiling_job.ai_setup makes setup). Each AI
    looks on its own - at the whole tile, or zoomed: the tile's 4 enlarged pieces (lc.zoom_pieces), whose boxes are put
    back on the tile and made one per thing (lc.dedupe) - and keeps at most lc.MAX_AI_BOXES within the size limits. With
    several AIs, their boxes on the same spot then become one (lc.spots): {cls, box, agree, of, ais: [{model, cls, box}]},
    of = how many AIs were asked, each AI with the box it drew itself (tiling_job/11). With one AI, its boxes as they have always been written ({cls, box}). An AI failing on a
    tile leaves its boxes out there (the tile's "failed", and "failed_models"); the other AIs' still count, out of all.
    Without the green check (setup["with_empty"]), a tile every AI calls empty, with no box, is "empty".
    Returns {model: {"tokens_in", "tokens_out", "cost", "failed" (tiles)}}, in the setup's order."""
    order = [a["model"] for a in setup["ais"]]
    todo = [t for t in tiles if t["plants"]]
    jobs = [(t, a, i) for t in todo for a in setup["ais"] for i in (range(4) if a["zoom"] else [None])]
    lock = threading.Lock()
    answers = collections.defaultdict(dict)          # (tile no, model) -> {piece index (-1 = whole tile): (piece, answer)}
    failed_at = collections.defaultdict(set)         # tile no -> the models that failed on it
    usage = {m: {"tokens_in": 0, "tokens_out": 0, "cost": 0.0, "failed": 0} for m in order}

    def work(job):
        t, a, i = job
        m = a["model"]
        try:
            path = os.path.join(tiles_dir, t["file"])
            img = Image.open(path).convert("RGB")
            if i is None:
                with open(path, "rb") as fh:
                    raw = fh.read()                  # an OpenRouter AI gets the tile's own JPEG, as tested
                piece, view = None, img
            else:
                ox, oy, pw, ph, view = lc.zoom_pieces(img)[i]
                piece, raw = (ox, oy, pw, ph), None
            res, ti, to, cost = _ask_ai(setup, a, view, piece is not None, raw)
            with lock:
                answers[(t["no"], m)][-1 if i is None else i] = (piece, res)
                usage[m]["tokens_in"] += ti
                usage[m]["tokens_out"] += to
                usage[m]["cost"] += cost
        except Exception as ex:   # one AI failing on one tile must not lose the photo: a person checks every tile anyway
            with lock:
                first = m not in failed_at[t["no"]]
                failed_at[t["no"]].add(m)
            if first:
                print(f"    tile {t['no']} ({t['file']}): {lc.AI_MODELS[m]['name']} failed - {str(ex)[:160]}", flush=True)

    with ThreadPoolExecutor(max_workers=max(1, workers)) as pool:
        list(pool.map(work, jobs))

    for t in todo:
        per_ai, empty = {}, []
        for a in setup["ais"]:
            m = a["model"]
            if m in failed_at[t["no"]]:
                continue
            got, said_empty = [], True
            for _, (piece, res) in sorted(answers[(t["no"], m)].items()):
                said_empty = said_empty and bool((res or {}).get("nothing_to_check"))
                for f in lc.ai_findings(res, lc.AI_MODELS[m]["coords"]):
                    if piece:
                        f["box"] = lc.norm_box(lc.piece_box_to_tile(f["box"], piece, (t["w"], t["h"])))
                    got.append(f)
            if a["zoom"]:
                got = lc.dedupe(got)
            per_ai[m] = lc.ai_boxes(got, setup["codes"], setup["box_min"], setup["box_max"])
            empty.append(said_empty and not per_ai[m])
        if len(order) == 1:
            t["boxes"] = [{"cls": b["cls"], "box": [round(v, 1) for v in b["box"]]} for b in per_ai.get(order[0], [])]
        else:
            t["boxes"] = [{"cls": s["cls"], "box": s["box"], "agree": s["agree"], "of": len(order), "ais": s["ais"]}
                          for s in lc.spots(per_ai, order)]
        t["failed"] = bool(failed_at[t["no"]])
        if failed_at[t["no"]]:
            t["failed_models"] = [m for m in order if m in failed_at[t["no"]]]
        t["empty"] = bool(setup.get("with_empty")) and len(empty) == len(order) and all(empty) and not t["boxes"]
    for m in order:
        usage[m]["failed"] = sum(1 for t in todo if m in failed_at[t["no"]])
    return usage


def photo_sql(comp, dept, run, p):
    """The whole photo in one transaction: header, tiles, AI boxes."""
    keys = f"{lc.q(comp)}, {lc.q(lc.DOC_PHOTO)}, {lc.q(dept)}, {lc.q(run)}"
    stamp = f"dbo.GetLocDate(), {lc.q(USER)}, dbo.GetLocDate(), {lc.q(USER)}"
    boxes = sum(len(t["boxes"]) for t in p["tiles"])
    done = sum(1 for t in p["tiles"] if not t["plants"])
    out = ["SET NOCOUNT ON; SET XACT_ABORT ON;", "BEGIN TRAN;"]
    out.append(
        "INSERT INTO dbo.TRN_LABEL (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, TRNS_DATE, FORM_TEXT, "
        "BATCH_ID, USE_CASE, IMG_NAME, SRC_IMG_PATH, IMG_W, IMG_H, TILE_COLS, TILE_ROWS, AI_MODEL, LBL_STS, "
        "PROGRESS, DATA_SPLIT, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) VALUES ("
        f"{keys}, 10, dbo.GetLocDate(), {lc.q(lc.fit('Source: ' + p['source'], 2000))}, "
        f"{lc.q(lc.fit(p['batch'], 50))}, {lc.q(p['use_case'])}, {lc.q(p['name'])}, {lc.q(p['rel_photo'])}, "
        f"{p['W']}, {p['H']}, {p['cols']}, {p['rows']}, {lc.q(p['ai_model'])}, N'TO_DO', "
        f"{lc.progress_sql(done, len(p['tiles']), boxes)}, {lc.q(p['split'])}, {stamp});")
    for t in p["tiles"]:
        status = "TO_DO" if t["plants"] else "NO_PLANTS"
        tile_path = p["rel_tiles"] + "\\" + t["file"]
        out.append(
            "INSERT INTO dbo.TRN_LABEL_DETL (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, TRNS_DATE, "
            "TILE_ROW, TILE_COL, X0, Y0, TILE_W, TILE_H, IMG_PATH, TILE_STS, AI_BOX_CNT, "
            "CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) VALUES ("
            f"{keys}, {t['no']}, dbo.GetLocDate(), {t['row']}, {t['col']}, {t['x']}, {t['y']}, {t['w']}, {t['h']}, "
            f"{lc.q(tile_path)}, N'{status}', {len(t['boxes'])}, {stamp});")
        for k, b in enumerate(t["boxes"], 1):
            out.append(
                "INSERT INTO dbo.TRN_LABEL_BOX (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, TRNS_DATE, "
                "TILE_NO, CLS_CODE, BOX, SRC, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) VALUES ("
                f"{keys}, {t['no'] * 1000 + k}, dbo.GetLocDate(), {t['no']}, {lc.q(b['cls'])}, "
                f"{lc.q(lc.box_text(b['box']))}, N'AI', {stamp});")
    out.append("COMMIT;")
    return "\n".join(out) + "\n"


def remove(comp, dept, runs, uploads):
    for run in runs:
        keys = (f"COMP_CODE = {lc.q(comp)} AND DOC_TYPE = {lc.q(lc.DOC_PHOTO)} AND DEPT_CODE = {lc.q(dept)} "
                f"AND RUN_NO = {lc.q(run)}")
        lc.run_script("SET NOCOUNT ON; SET XACT_ABORT ON; BEGIN TRAN;\n"
                      f"DELETE FROM dbo.TRN_LABEL_BOX WHERE {keys};\n"
                      f"DELETE FROM dbo.TRN_LABEL_DETL WHERE {keys};\n"
                      f"DELETE FROM dbo.TRN_LABEL WHERE {keys};\nCOMMIT;\n")
        folder = os.path.join(uploads, "label", run)
        if os.path.isdir(folder):
            shutil.rmtree(folder)
        print(f"removed {run} (rows and {folder})")


def main():
    # A message from SQL Server with a character the console can't show must not crash the run.
    sys.stdout.reconfigure(errors="replace")
    ap = argparse.ArgumentParser(description="Load photos into Tile Labelling, with GPT pre-labels.")
    ap.add_argument("--photos", nargs="+", help="photo files and/or folders")
    ap.add_argument("--use-case", default="CHILLI")
    ap.add_argument("--batch", default="", help="shown in the list; default: the folder name and today's date")
    ap.add_argument("--comp", default="SDA")
    ap.add_argument("--dept", default="GEN")
    ap.add_argument("--no-ai", action="store_true", help="tiles only, no GPT boxes")
    ap.add_argument("--limit", type=int, default=0, help="at most this many photos")
    ap.add_argument("--deployment", default=lc.DEFAULT_DEPLOYMENT)
    ap.add_argument("--workers", type=int, default=8)
    ap.add_argument("--dry-run", metavar="OUTDIR", help="write the files and the SQL here instead; no DB, no Uploads")
    ap.add_argument("--remove", nargs="+", metavar="RUN_NO", help="take photos out again (rows and files)")
    a = ap.parse_args()

    use_case = a.use_case.strip().upper()
    if len(use_case) > 10:
        raise SystemExit("--use-case is at most 10 characters (it is the class list's key)")

    if a.remove:
        remove(a.comp, a.dept, a.remove, lc.UPLOADS)
        return
    if not a.photos:
        raise SystemExit("--photos is required")

    photos = find_photos(a.photos)
    if a.limit:
        photos = photos[:a.limit]
    if not photos:
        raise SystemExit("no .jpg photos found")

    dry = a.dry_run
    root = dry if dry else lc.UPLOADS
    batch = a.batch.strip() or (os.path.basename(os.path.dirname(os.path.abspath(photos[0]))) + " " + time.strftime("%Y-%m-%d"))

    # The use case's classes: GPT may only answer with the active ones.
    classes = [] if dry else lc.load_classes(a.comp, use_case)
    if not classes:
        if dry:
            classes = [{"code": c, "name": n, "colour": col, "active": True} for c, n, col in lc.SEED_CLASSES.get(use_case, [])]
        else:
            lc.seed_classes(a.comp, use_case, USER)
            classes = lc.load_classes(a.comp, use_case)
            print(f"classes for {use_case} created: {', '.join(c['code'] for c in classes)}")
    codes = [c["code"] for c in classes if c["active"]]

    ai = None
    if not a.no_ai and lc.pre_label_mode(use_case) == "none":
        print(f"use case {use_case} is set to no pre-labels (\"pre_label\": \"none\" in prompts\\{use_case}.json): tiles only")
        a.no_ai = True
    if not a.no_ai:
        if not codes:
            raise SystemExit(f"use case {use_case} has no active classes")
        instructions, user_text, schema_name = lc.load_prompt(use_case)
        endpoint, key = lc.credentials(a.deployment)
        ai = {"endpoint": endpoint, "key": key, "deployment": a.deployment, "instructions": instructions,
              "user_text": user_text, "schema_name": schema_name, "schema": lc.build_schema(codes), "codes": set(codes)}
        ai["box_min"], ai["box_max"] = lc.box_limits(use_case)
        ai["examples"] = lc.load_examples(use_case, codes)
        if ai["examples"][1]:
            print(f"GPT is shown {len(ai['examples'][1])} reference photo(s) before every tile", flush=True)

    print(f"{len(photos)} photo(s), use case {use_case} ({', '.join(codes) or 'no classes'}), batch '{batch}'"
          + ("" if ai else ", no AI") + (f", DRY RUN into {dry}" if dry else ""), flush=True)

    total_in = total_out = total_boxes = 0
    t0 = time.time()
    for n, src in enumerate(photos, 1):
        img, upright = open_upright(src)
        W, H = img.size
        name = safe_name(src)
        run = f"DRY{n:07d}" if dry else lc.next_run_no(a.comp, a.dept)
        folder = os.path.join(root, "label", run)
        if os.path.exists(folder):
            raise SystemExit(f"{folder} already exists - remove it first")
        tiles_dir = os.path.join(folder, "tiles")
        os.makedirs(tiles_dir)
        try:
            if upright:
                shutil.copy2(src, os.path.join(folder, name))
            else:
                img.save(os.path.join(folder, name), quality=95)
            tiles, cols, rows = cut_tiles(img, tiles_dir)
            plant_tiles = sum(1 for t in tiles if t["plants"])
            ti = to = failed = 0
            if ai:
                ti, to, failed = prelabel(tiles, tiles_dir, ai, a.workers)
            boxes = sum(len(t["boxes"]) for t in tiles)
            p = {"source": os.path.abspath(src), "batch": batch, "use_case": use_case, "name": name,
                 "rel_photo": f"label\\{run}\\{name}", "rel_tiles": f"label\\{run}\\tiles",
                 "W": W, "H": H, "cols": cols, "rows": rows, "ai_model": a.deployment if ai else "",
                 "split": data_split(name), "tiles": tiles}
            sql = photo_sql(a.comp, a.dept, run, p)
            if dry:
                with open(os.path.join(dry, run + ".sql"), "w", encoding="utf-8") as fh:
                    fh.write(sql)
            else:
                lc.run_script(sql)
        except BaseException:
            if not dry:
                shutil.rmtree(folder, ignore_errors=True)   # never leave files behind for a photo with no rows
            raise
        total_in += ti
        total_out += to
        total_boxes += boxes
        cost = (ti * lc.PRICE_IN + to * lc.PRICE_OUT) / 1e6
        print(f"[{n}/{len(photos)}] {run}  {name}: {W}x{H}, {cols}x{rows} = {len(tiles)} tiles "
              f"({plant_tiles} with plants), {boxes} AI boxes"
              + (f", {failed} tile(s) failed" if failed else "")
              + (f", ${cost:.2f}" if ai else ""), flush=True)

    print(f"\n{len(photos)} photo(s) in {(time.time() - t0) / 60:.1f} min, {total_boxes} AI boxes")
    if ai:
        print(f"tokens {total_in:,} in / {total_out:,} out, cost ~${(total_in * lc.PRICE_IN + total_out * lc.PRICE_OUT) / 1e6:.2f}")
    if not dry:
        print("They are now in the Labelling list (Utilities > Utilities Modules > Utilities > Labelling).")


if __name__ == "__main__":
    main()

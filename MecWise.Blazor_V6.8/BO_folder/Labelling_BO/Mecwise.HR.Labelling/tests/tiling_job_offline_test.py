"""Offline test of tools\\tiling_job.py: a local folder stands in for the blob container, and GPT is faked.

    C:\\yolo\\venv\\Scripts\\python.exe tiling_job_offline_test.py [photo folder]     (default C:\\cloud\\imagev1\\test1)

Checks: the job's photo copy and tiles are byte-identical to label_import.py --dry-run on the same photos; the tile
grid and statuses match; a second run touches nothing; a half-finished batch carries on; --list; the GPT path
(with a fake answer, so it costs nothing); config/<USE_CASE>.json in the container overriding the built-in prompt
and classes; the filter run and the user's check before the label run (19 Oct 2026). Writes only to a temp folder,
and never reaches the real GPT: every answer is faked, and a call without a fake fails the test.
"""
import glob
import hashlib
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
from contextlib import redirect_stdout

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.join(HERE, "..", "tools")
sys.path.insert(0, TOOLS)
import label_common as lc   # noqa: E402
import tiling_job as tj     # noqa: E402

failures = []


def check(ok, what):
    print(("  ok    " if ok else "  FAIL  ") + what)
    if not ok:
        failures.append(what)


def sha(path):
    with open(path, "rb") as fh:
        return hashlib.sha1(fh.read()).hexdigest()


class _Item:
    def __init__(self, name):
        self.name = name


class _Download:
    def __init__(self, path):
        self.path = path

    def readinto(self, fh):
        with open(self.path, "rb") as src:
            data = src.read()
        fh.write(data)
        return len(data)

    def readall(self):
        with open(self.path, "rb") as src:
            return src.read()


class _BlobClient:
    def __init__(self, path):
        self.path = path

    def exists(self):
        return os.path.isfile(self.path)

    # an order is taken under a lease, then deleted (tiling_job.take_order, 23 Oct 2026)
    def acquire_lease(self, lease_duration=60):
        from azure.core.exceptions import ResourceNotFoundError
        if not os.path.isfile(self.path):
            raise ResourceNotFoundError("The specified blob does not exist.")
        return "test-lease"

    def download_blob(self, lease=None):
        return _Download(self.path)

    def delete_blob(self, lease=None):
        os.remove(self.path)


class FakeContainer:
    """Just the ContainerClient calls tiling_job makes, on a local folder."""

    def __init__(self, root):
        self.root, self.uploads, self.order = root, 0, []

    def _p(self, name):
        return os.path.join(self.root, *name.split("/"))

    def walk_blobs(self, name_starts_with="", delimiter="/"):
        folder = self._p(name_starts_with)
        if not os.path.isdir(folder):
            return []
        return [_Item(name_starts_with + e + ("/" if os.path.isdir(os.path.join(folder, e)) else ""))
                for e in sorted(os.listdir(folder))]

    def download_blob(self, name):
        return _Download(self._p(name))

    def get_blob_client(self, name):
        return _BlobClient(self._p(name))

    def upload_blob(self, name, data, overwrite=True, content_settings=None):
        path = self._p(name)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as fh:
            fh.write(data if isinstance(data, (bytes, bytearray)) else data.read())
        self.uploads += 1
        self.order.append(name)


def run_job(cc, *args):
    tj.open_container = lambda sas_file: cc
    sys.argv = ["tiling_job.py", *args]
    buf = io.StringIO()
    with redirect_stdout(buf):
        code = tj.main()
    return code, buf.getvalue()


def no_real_gpt(*args, **kwargs):
    raise AssertionError("an offline test reached GPT without a fake answer")


def main():
    src = sys.argv[1] if len(sys.argv) > 1 else r"C:\cloud\imagev1\test1"
    photos = sorted(glob.glob(os.path.join(src, "*.jpg")), key=str.lower)
    if not photos:
        sys.exit(f"no .jpg in {src}")
    os.environ["AOAI_ENDPOINT"], os.environ["AOAI_KEY"] = "https://example.invalid", "fake"   # never the real key
    os.environ.pop("STEP", None)
    lc.ask = no_real_gpt
    tmp = tempfile.mkdtemp(prefix="tiling_job_test_")
    try:
        root = os.path.join(tmp, "container")
        batch_dir = os.path.join(root, "raw", "PADDY", "testbatch")
        os.makedirs(batch_dir)
        for p in photos:
            shutil.copy2(p, batch_dir)
        with open(os.path.join(batch_dir, "notes.txt"), "w") as fh:
            fh.write("not a photo")
        # the label run's own checks run without the photo check (PADDY's built-in settings have one since 19 Oct, and a
        # use case with a question waits for a filter run first - that flow has its own test at the end)
        base_cfg = json.load(open(os.path.join(TOOLS, "prompts", "PADDY.json"), encoding="utf-8"))
        base_cfg.pop("photo_check", None)
        os.makedirs(os.path.join(root, "config"))
        with open(os.path.join(root, "config", "PADDY.json"), "w", encoding="utf-8") as fh:
            json.dump(base_cfg, fh)
        cc = FakeContainer(root)
        out_dir = os.path.join(root, "ailabelled", "PADDY", "testbatch")
        print(f"{len(photos)} photo(s) from {src}")

        # 1. --list
        code, log = run_job(cc, "--list")
        check(code == 0 and "PADDY/testbatch" in log and "NEW" in log and f"{len(photos)} photo(s)" in log,
              "--list shows the new batch and its photo count")

        # 2. a full run without GPT (--pre-label none, so the test never calls the real GPT)
        code, log = run_job(cc, "--use-case", "PADDY", "--pre-label", "none")
        done = os.path.join(out_dir, "_done.json")
        check(code == 0 and os.path.isfile(done), "first run finishes and writes _done.json")
        summary = json.load(open(done, encoding="utf-8"))
        check(summary["totals"]["photos"] == len(photos) and summary["pre_label"] == "none",
              f"_done.json: {summary['totals']['photos']} photos, {summary['totals']['tiles']} tiles, pre-labels none")
        from PIL import Image
        stems = [os.path.splitext(os.path.basename(p))[0] for p in photos]
        previews = [os.path.join(out_dir, st, tj.PREVIEW_FILE) for st in stems]
        check(all(os.path.isfile(pv) and max(Image.open(pv).size) <= tj.PREVIEW_MAX_SIDE for pv in previews),
              f"every photo has {tj.PREVIEW_FILE}, at most {tj.PREVIEW_MAX_SIDE} px")
        last = all(max(i for i, n in enumerate(cc.order) if n.startswith(f"ailabelled/PADDY/testbatch/{st}/"))
                   == cc.order.index(f"ailabelled/PADDY/testbatch/{st}/labels.json") for st in stems)
        check(last, "labels.json is each photo's last upload (it means 'this photo is done')")

        # 3. identical to label_import --dry-run --no-ai on the same photos
        dry = os.path.join(tmp, "dry")
        r = subprocess.run([sys.executable, os.path.join(TOOLS, "label_import.py"), "--photos", *photos,
                            "--use-case", "PADDY", "--no-ai", "--dry-run", dry], capture_output=True, text=True)
        check(r.returncode == 0, "label_import --dry-run ran")
        same_photo = same_tiles = same_grid = True
        for n, p in enumerate(photos, 1):
            name = os.path.basename(p)
            stem = os.path.splitext(name)[0]
            ref = os.path.join(dry, "label", f"DRY{n:07d}")
            job = os.path.join(out_dir, stem)
            labels = json.load(open(os.path.join(job, "labels.json"), encoding="utf-8"))
            same_photo &= sha(os.path.join(ref, name)) == sha(os.path.join(job, name))
            ref_tiles = sorted(os.listdir(os.path.join(ref, "tiles")))
            job_tiles = sorted(os.listdir(os.path.join(job, "tiles")))
            same_tiles &= ref_tiles == job_tiles and all(
                sha(os.path.join(ref, "tiles", t)) == sha(os.path.join(job, "tiles", t)) for t in ref_tiles)
            sql = open(os.path.join(dry, f"DRY{n:07d}.sql"), encoding="utf-8").read()
            for t in labels["tiles"]:
                row = (f"{t['no']}, dbo.GetLocDate(), {t['row']}, {t['col']}, {t['x']}, {t['y']}, {t['w']}, {t['h']}, "
                       f"N'label\\DRY{n:07d}\\tiles\\{t['file'][len('tiles/'):]}', N'{t['status']}', 0,")
                same_grid &= row in sql
        check(same_photo, "photo copies byte-identical to label_import's")
        check(same_tiles, "tile JPEGs byte-identical to label_import's (all tiles)")
        check(same_grid, "tile numbers, positions, sizes, files and statuses match label_import's SQL")

        # 4. a second run touches nothing
        before = cc.uploads
        code, log = run_job(cc, "--use-case", "PADDY", "--pre-label", "none")
        check(code == 0 and cc.uploads == before and "already done" in log, "second run skips the finished batch")

        # 5. a half-finished batch carries on with only the missing photo
        os.remove(done)
        first = os.path.splitext(os.path.basename(photos[0]))[0]
        os.remove(os.path.join(out_dir, first, "labels.json"))
        before = cc.uploads
        code, log = run_job(cc, "--use-case", "PADDY", "--pre-label", "none")
        redone = cc.uploads - before
        check(code == 0 and os.path.isfile(done) and log.count("done in an earlier run") == len(photos) - 1,
              f"resume: only the unfinished photo is redone ({redone} uploads), then _done.json again")

        # 6. the GPT path, with a fake answer (no cost), on a second batch, --limit 1
        os.makedirs(os.path.join(root, "raw", "PADDY", "gptbatch"))
        shutil.copy2(photos[0], os.path.join(root, "raw", "PADDY", "gptbatch"))
        os.environ["AOAI_ENDPOINT"], os.environ["AOAI_KEY"] = "https://example.invalid", "fake"
        calls = []

        prompts_seen = []

        def fake_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile",
                     examples=None):
            calls.append(schema["properties"]["findings"]["items"]["properties"]["issue"]["enum"])
            prompts_seen.append(instructions)
            return {"findings": [{"issue": "white_panicle", "box": [100, 100, 300, 400], "severity": "low",
                                  "confidence": 0.7}]}, 1000, 100
        lc.ask = fake_ask
        code, log = run_job(cc, "--use-case", "PADDY", "--batch", "gptbatch", "--pre-label", "gpt", "--limit", "1")
        g = json.load(open(os.path.join(root, "ailabelled", "PADDY", "gptbatch", first, "labels.json"), encoding="utf-8"))
        plant = [t for t in g["tiles"] if t["status"] == "TO_DO"]
        check(code == 0 and g["pre_label"]["mode"] == "gpt" and len(g["pre_label"]["prompt_sha1"]) == 40,
              "GPT path: labels.json says gpt, with the prompt's fingerprint")
        check(len(calls) == len(plant) and all(t["boxes"] == [{"cls": "white_panicle", "box": [100, 100, 300, 400]}]
                                               for t in plant),
              f"GPT asked once per plant tile ({len(calls)}), boxes kept on the 0-1000 tile scale")
        check(calls and calls[0] == [c for c, _, _ in lc.SEED_CLASSES["PADDY"]], f"GPT may only answer {calls[0]}")
        check(not os.path.exists(os.path.join(root, "ailabelled", "PADDY", "gptbatch", "_done.json")),
              "--limit test never marks a batch done")
        check(os.path.isfile(os.path.join(root, "ailabelled", "PADDY", "gptbatch", first, tj.PREVIEW_FILE)),
              "GPT path: the photo has a preview with its boxes")

        # 7. --previews adds only the missing previews, and asks nobody anything
        os.remove(previews[0])
        before = cc.uploads
        code, log = run_job(cc, "--previews", "--use-case", "PADDY", "--batch", "testbatch")
        check(code == 0 and os.path.isfile(previews[0]) and cc.uploads - before == 1,
              "--previews recreates the one missing preview (1 upload)")
        before = cc.uploads
        code, log = run_job(cc, "--previews", "--use-case", "PADDY")
        check(code == 0 and cc.uploads == before, "--previews again: nothing to add")

        # 8. config/PADDY.json in the container wins over the built-in prompt and classes
        cfg = json.load(open(os.path.join(TOOLS, "prompts", "PADDY.json"), encoding="utf-8"))
        cfg["instructions"] = ["TEST PROMPT", "FROM BLOB"]          # a list of lines, joined with newlines
        cfg["classes"] = [{"code": "white_panicle", "name": "White panicle", "colour": "#D6409F"},
                          {"code": "test_spot", "name": "Test spot", "colour": "#00FF00"}]
        cfg["max_width"] = 1832                                 # half of the test photos' 3664 px
        cfg.pop("photo_check", None)
        with open(os.path.join(root, "config", "PADDY.json"), "w", encoding="utf-8") as fh:
            json.dump(cfg, fh)
        code, log = run_job(cc, "--list", "--use-case", "PADDY")
        check(code == 0 and "settings: config/PADDY.json" in log, "--list says the settings come from the blob")
        shutil.rmtree(os.path.join(root, "ailabelled", "PADDY", "gptbatch"))
        calls.clear()
        prompts_seen.clear()
        code, log = run_job(cc, "--use-case", "PADDY", "--batch", "gptbatch", "--pre-label", "gpt", "--limit", "1")
        g2 = json.load(open(os.path.join(root, "ailabelled", "PADDY", "gptbatch", first, "labels.json"),
                            encoding="utf-8"))
        check(code == 0 and calls and all(c == ["white_panicle", "test_spot"] for c in calls)
              and set(prompts_seen) == {"TEST PROMPT\nFROM BLOB"},
              "with config/PADDY.json: GPT gets the blob's prompt and classes")
        check(g2["pre_label"]["prompt_sha1"] != g["pre_label"]["prompt_sha1"],
              "labels.json's prompt fingerprint changes with the blob prompt")
        small = Image.open(os.path.join(root, "ailabelled", "PADDY", "gptbatch", first, g2["photo"]["file"]))
        check(small.width == 1832 and g2["photo"]["width"] == 1832 and g2["photo"]["re_encoded"]
              and g2["photo"]["resized_from"] == [3664, 2748] and len(g2["tiles"]) < len(g["tiles"])
              and g["photo"]["resized_from"] is None,
              f"max_width 1832 in config: photo stored at {small.width} px, {len(g2['tiles'])} tiles instead of "
              f"{len(g['tiles'])}, resized_from recorded (and null without the setting)")
        with open(os.path.join(root, "config", "PADDY.json"), "w", encoding="utf-8") as fh:
            fh.write("{ not json")
        try:
            code, log = run_job(cc, "--list", "--use-case", "PADDY")
            stopped = False
        except SystemExit as ex:
            stopped = "not valid JSON" in str(ex)
        check(stopped, "a broken config/PADDY.json stops the run with a clear message (no silent fallback)")

        # 9. the filter run and the user's check before the label run (19 Oct 2026; fake answers, no cost)
        test_filter_flow(cc, root, photos, cfg)
        test_sheet_pages()
        # 10. a use case without the green check, and the photo check's fixed text (22 Oct 2026; fake answers, no cost)
        test_no_green_check(cc, root, photos)
        test_check_text()
        # 10b. a photo side shorter than a tile (tiling_job/8, 26 Oct 2026; fake answers, no cost)
        test_small_photo(cc, root)
        # 10c. "cut": "whole" - each photo one tile (tiling_job/9, 26 Oct 2026; fake answers, no cost)
        test_whole_photo(cc, root)
        # 10d. several AIs, "ais" (tiling_job/10, 16 Nov 2026; fake answers, no cost)
        test_ai_helpers()
        test_several_ais(cc, root, photos)
        # 11. MecWise's orders, its check file and the cards' pictures (tiling_job/7, 23 Oct 2026; fake answers, no cost)
        test_orders(cc, root, photos, cfg)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    print("\nALL CHECKS PASSED" if not failures else f"\n{len(failures)} CHECK(S) FAILED")
    return 1 if failures else 0


def small_jpeg(path):
    """The exact JPEG the filter run sends GPT for a photo (open_small, then check_photo's own encoding)."""
    buf = io.BytesIO()
    tj.open_small(path, tj.CHECK_SIDE).convert("RGB").save(buf, "JPEG", quality=85)
    return hashlib.sha1(buf.getvalue()).hexdigest()


def test_filter_flow(cc, root, photos, cfg):
    """raw -> filter run -> filterimages/ + overview pictures -> the user's check -> label run, with fake answers."""
    if len(photos) < 2:
        check(False, "the filter test needs two photos")
        return
    from PIL import Image
    cfg = dict(cfg, photo_check="Is this a drone photo looking down at a rice paddy field?")
    cfg.pop("max_width", None)
    with open(os.path.join(root, "config", "PADDY.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    names = [os.path.basename(p) for p in photos[:2]]
    stems = [os.path.splitext(n)[0] for n in names]
    raw = os.path.join(root, "raw", "PADDY", "filterbatch")
    os.makedirs(raw)
    for p in photos[:2]:
        shutil.copy2(p, raw)
    with open(os.path.join(raw, "notes.txt"), "w") as fh:
        fh.write("not a photo")
    keep_dir = os.path.join(root, "filterimages", "PADDY", "filterbatch")
    review = os.path.join(keep_dir, tj.REVIEW_DIR)
    by_hash = {small_jpeg(p): n for p, n in zip(photos[:2], names)}
    answers = {names[0]: {"note": "a road with cars", "keep": False}, names[1]: {"note": "rice field from above", "keep": True}}
    asked = []

    def fake_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
        if schema_name != "photo_check":
            raise AssertionError("only the photo check may call GPT here (pre-labels are off)")
        name = by_hash.get(hashlib.sha1(jpeg).hexdigest())
        if name is None:
            raise AssertionError("GPT was sent a picture that isn't the expected small copy of a test photo")
        asked.append({"name": name, "size": Image.open(io.BytesIO(jpeg)).size, "question": user_text, "schema": schema,
                      "instructions": instructions})
        return answers[name], 900, 40
    lc.ask = fake_ask

    code, log = run_job(cc, "--list", "--use-case", "PADDY", "--batch", "filterbatch")
    check(code == 0 and "NEW - the filter run would process it" in log and "photo check: on" in log,
          "--list: a new batch of a use case with a question waits for the filter run")
    code, log = run_job(cc, "--use-case", "PADDY", "--batch", "filterbatch", "--pre-label", "none")
    check(code == 0 and "not filtered yet" in log and not asked
          and not os.path.exists(os.path.join(root, "ailabelled", "PADDY", "filterbatch")),
          "the label run leaves an unfiltered batch alone (nothing tiled, GPT not asked)")

    code, log1 = run_job(cc, "--filter", "--use-case", "PADDY", "--batch", "filterbatch", "--limit", "1")
    check(code == 0 and len(asked) == 1 and not os.path.exists(os.path.join(review, tj.FILTER_FILE)),
          "filter run --limit 1: one photo checked, the batch not marked filtered")
    os.environ["STEP"] = "filter"                               # what the filter job sets
    try:
        before = len(cc.order)
        code, log = run_job(cc, "--use-case", "PADDY", "--batch", "filterbatch")
    finally:
        del os.environ["STEP"]
    summary_file = os.path.join(review, tj.FILTER_FILE)
    check(code == 0 and os.path.isfile(summary_file) and "the filter run" in log,
          "STEP=filter runs the filter run, which finishes with _review/filter.json")
    check([x["name"] for x in asked] == names and "in an earlier run" in log,
          "each photo is asked once in all: the photo checked by the --limit run is not asked again")
    check(max(asked[0]["size"]) <= tj.CHECK_SIDE and "Is this a drone photo looking down at a rice paddy field?"
          in asked[0]["question"] and asked[0]["schema"]["required"] == ["note", "keep"],
          f"GPT gets a small copy ({asked[0]['size'][0]} x {asked[0]['size'][1]}) and the use case's question")
    check(all(x["instructions"] == tj.CHECK_INSTRUCTIONS_CROP for x in asked),
          "PADDY (green check on, by default) keeps the crop wording it was tested with")
    check(os.path.isfile(os.path.join(keep_dir, names[1])) and sha(os.path.join(keep_dir, names[1])) == sha(photos[1]),
          "the kept photo is copied to filterimages/ byte for byte")
    check(not os.path.exists(os.path.join(keep_dir, names[0])) and "DROPPED - a road with cars" in log1
          and "DROPPED in an earlier run - a road with cars" in log,
          "the dropped photo is not copied, and the log says why")
    notes = [json.load(open(os.path.join(review, tj.NOTES_DIR, s + ".json"), encoding="utf-8")) for s in stems]
    check(notes[0]["keep"] is False and notes[0]["note"] == "a road with cars" and notes[1]["keep"] is True
          and notes[0]["source"] == "raw/PADDY/filterbatch/" + names[0] and notes[1]["cost_usd"] > 0,
          "a note per photo: GPT's answer, the raw photo it is about, the cost")
    summary = json.load(open(summary_file, encoding="utf-8"))
    check(summary["kept"] == [{"file": names[1], "note": "rice field from above"}]
          and summary["dropped"] == [{"file": names[0], "note": "a road with cars"}]
          and summary["pictures"] == ["_review/dropped_01.jpg", "_review/kept_01.jpg"]
          and summary["question"] == cfg["photo_check"] and summary["cost_usd"] > 0,
          "filter.json lists what was kept and dropped (with reasons), the pictures and the cost")
    pics = [Image.open(os.path.join(keep_dir, *p.split("/"))) for p in summary["pictures"]]
    check(all(p.format == "JPEG" and p.width == tj.SHEET_COLS * (tj.SHEET_TW + tj.SHEET_PAD) + tj.SHEET_PAD for p in pics),
          f"the overview pictures are JPEGs, {pics[0].width} px wide")
    mine = [n for n in cc.order[before:] if n.startswith("filterimages/PADDY/filterbatch/")]
    check(mine and mine[-1] == "filterimages/PADDY/filterbatch/_review/filter.json",
          "filter.json is the batch's last upload (it means 'this batch is filtered')")
    check(sorted(os.listdir(raw)) == sorted(names + ["notes.txt"]), "raw/ is left exactly as it was")
    code, log = run_job(cc, "--list", "--use-case", "PADDY", "--batch", "filterbatch")
    check(code == 0 and "FILTERED - to check" in log, "--list: the filtered batch waits for the user's check")
    asked.clear()
    code, log = run_job(cc, "--filter", "--use-case", "PADDY", "--batch", "filterbatch")
    check(code == 0 and "already filtered" in log and not asked, "a second filter run touches nothing")

    # the user's check: puts the dropped photo back by hand; the label run tiles what filterimages/ holds
    shutil.copy2(photos[0], keep_dir)
    code, log = run_job(cc, "--use-case", "PADDY", "--batch", "filterbatch", "--pre-label", "none")
    out_dir = os.path.join(root, "ailabelled", "PADDY", "filterbatch")
    done = json.load(open(os.path.join(out_dir, "_done.json"), encoding="utf-8"))
    labels = [json.load(open(os.path.join(out_dir, s, "labels.json"), encoding="utf-8")) for s in stems]
    check(code == 0 and [p["folder"] for p in done["photos"]] == stems
          and all(lb["source"] == "filterimages/PADDY/filterbatch/" + n for lb, n in zip(labels, names)),
          "the label run tiles the photos in filterimages/ (the put-back one too)")
    check(sorted(os.listdir(out_dir)) == sorted(stems + ["_done.json"]),
          "the overview pictures and notes in _review/ are never taken for photos")
    f = done["filter"]
    check(f["from"] == "filterimages/PADDY/filterbatch/" and f["gpt_kept"] == 1 and f["gpt_dropped"] == 1
          and f["put_back"] == [names[0]] and f["taken_out"] == [] and f["added"] == [],
          "_done.json records the user's change: 1 photo put back")

    # another batch: GPT keeps both, the user takes one out
    raw2 = os.path.join(root, "raw", "PADDY", "filterbatch2")
    os.makedirs(raw2)
    for p in photos[:2]:
        shutil.copy2(p, raw2)
    answers[names[0]] = {"note": "rice, a bit blurred", "keep": True}
    code, log = run_job(cc, "--filter", "--use-case", "PADDY", "--batch", "filterbatch2")
    keep2 = os.path.join(root, "filterimages", "PADDY", "filterbatch2")
    s2 = json.load(open(os.path.join(keep2, tj.REVIEW_DIR, tj.FILTER_FILE), encoding="utf-8"))
    check(code == 0 and len(s2["kept"]) == 2 and s2["dropped"] == [] and s2["pictures"] == ["_review/kept_01.jpg"],
          "nothing dropped: only a 'kept' picture")
    os.remove(os.path.join(keep2, names[0]))
    code, log = run_job(cc, "--use-case", "PADDY", "--batch", "filterbatch2", "--pre-label", "none")
    d2 = json.load(open(os.path.join(root, "ailabelled", "PADDY", "filterbatch2", "_done.json"), encoding="utf-8"))
    check(code == 0 and [p["folder"] for p in d2["photos"]] == [stems[1]] and d2["filter"]["taken_out"] == [names[0]],
          "a photo the user took out of filterimages/ is not tiled, and _done.json says so")

    # GPT failing, or giving no clear answer: the photo is kept; a file that isn't a photo is dropped without asking
    for n, (behaviour, expect) in enumerate([("raise", "the check failed"), ("vague", "no clear answer")]):
        b = f"checkfail{n}"
        os.makedirs(os.path.join(root, "raw", "PADDY", b))
        shutil.copy2(photos[0], os.path.join(root, "raw", "PADDY", b))

        def odd_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile",
                    examples=None, behaviour=behaviour):
            if behaviour == "raise":
                raise RuntimeError("429 Too Many Requests")
            return {"note": "hard to say", "keep": "maybe"}, 900, 40
        lc.ask = odd_ask
        code, log = run_job(cc, "--filter", "--use-case", "PADDY", "--batch", b)
        kept_copy = os.path.join(root, "filterimages", "PADDY", b, names[0])
        note = json.load(open(os.path.join(root, "filterimages", "PADDY", b, tj.REVIEW_DIR, tj.NOTES_DIR, stems[0] + ".json"),
                              encoding="utf-8"))
        check(code == 0 and os.path.isfile(kept_copy) and note["keep"] and expect in note["note"],
              f"GPT {'fails' if behaviour == 'raise' else 'gives no clear answer'}: the photo is kept")
    os.makedirs(os.path.join(root, "raw", "PADDY", "brokenbatch"))
    with open(os.path.join(root, "raw", "PADDY", "brokenbatch", "broken.jpg"), "wb") as fh:
        fh.write(b"not a jpeg at all")
    shutil.copy2(photos[1], os.path.join(root, "raw", "PADDY", "brokenbatch"))
    asked.clear()
    lc.ask = fake_ask
    code, log = run_job(cc, "--filter", "--use-case", "PADDY", "--batch", "brokenbatch")
    sb = json.load(open(os.path.join(root, "filterimages", "PADDY", "brokenbatch", tj.REVIEW_DIR, tj.FILTER_FILE),
                        encoding="utf-8"))
    check(code == 0 and [d["file"] for d in sb["dropped"]] == ["broken.jpg"] and "can't be opened" in sb["dropped"][0]["note"]
          and [x["name"] for x in asked] == [names[1]] and len(sb["pictures"]) == 2,
          "a file that isn't a photo is dropped without asking GPT, and still gets its place in the picture")

    # a batch labelled before the filter existed is never filtered; a use case without a question has no filter run
    asked.clear()
    code, log = run_job(cc, "--filter", "--use-case", "PADDY", "--batch", "testbatch")
    check(code == 0 and "already labelled" in log and not asked
          and not os.path.exists(os.path.join(root, "filterimages", "PADDY", "testbatch")),
          "an already labelled batch is skipped by the filter run (no cost)")
    cfg.pop("photo_check")
    with open(os.path.join(root, "config", "PADDY.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    os.makedirs(os.path.join(root, "raw", "PADDY", "nocheck"))
    shutil.copy2(photos[0], os.path.join(root, "raw", "PADDY", "nocheck"))
    code, log = run_job(cc, "--filter", "--use-case", "PADDY", "--batch", "nocheck")
    check(code == 0 and "no photo check" in log and not asked
          and not os.path.exists(os.path.join(root, "filterimages", "PADDY", "nocheck")),
          "a use case without a question: the filter run does nothing")
    code, log = run_job(cc, "--use-case", "PADDY", "--batch", "nocheck", "--pre-label", "none")
    nd = json.load(open(os.path.join(root, "ailabelled", "PADDY", "nocheck", "_done.json"), encoding="utf-8"))
    check(code == 0 and nd["filter"] is None and nd["totals"]["photos"] == 1
          and json.load(open(os.path.join(root, "ailabelled", "PADDY", "nocheck", stems[0], "labels.json"),
                             encoding="utf-8"))["source"] == "raw/PADDY/nocheck/" + names[0],
          "... and its label run reads raw/ directly, as before")


def test_no_green_check(cc, root, photos):
    """"plant_check": false (a use case made with "＋ New use case" in MecWise): every tile goes to GPT, which first says
    whether the tile has anything to check. One worker, so the fake can answer by tile order: every third tile empty,
    every third "empty" but with a box (the box wins), the rest checked with nothing found."""
    from PIL import Image
    cfg = {"about": "test", "pre_label": "gpt", "max_width": 3664,
           "classes": [{"code": "crack", "name": "Crack", "colour": "#00C8FF"}],
           "instructions": ["You inspect one image.", "Report these defects:", "", "Rules: box tightly."],
           "user_text": "Box every crack.", "box_min": 20, "box_max": 650, "plant_check": False}
    with open(os.path.join(root, "config", "ZZNEW.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    # a photo half green, half grey (a wall, a floor): the green check would skip the grey tiles
    os.makedirs(os.path.join(root, "raw", "ZZNEW", "b1"))
    two = Image.new("RGB", (1920, 1280), (128, 128, 128))
    two.paste((40, 150, 40), (0, 0, 960, 1280))
    test_photo = os.path.join(root, "raw", "ZZNEW", "b1", "halfgreen.jpg")
    two.save(test_photo, quality=92)
    photos = [test_photo]
    seen = []

    def fake_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
        n = len(seen)
        seen.append({"schema": schema, "instructions": instructions})
        if n % 3 == 0:
            return {"nothing_to_check": True, "findings": []}, 500, 20
        if n % 3 == 1:
            return {"nothing_to_check": True, "findings": [{"issue": "crack", "box": [100, 100, 300, 300], "severity": "low",
                                                            "confidence": 0.6}]}, 500, 40
        return {"nothing_to_check": False, "findings": []}, 500, 20
    lc.ask = fake_ask
    code, log = run_job(cc, "--use-case", "ZZNEW", "--batch", "b1", "--workers", "1")
    stem = os.path.splitext(os.path.basename(photos[0]))[0]
    lb = json.load(open(os.path.join(root, "ailabelled", "ZZNEW", "b1", stem, "labels.json"), encoding="utf-8"))
    tiles = lb["tiles"]
    green = [lc.plant_fraction(Image.open(os.path.join(root, "ailabelled", "ZZNEW", "b1", stem, *t["file"].split("/"))))
             >= lc.MIN_PLANT for t in tiles]
    check(code == 0 and len(seen) == len(tiles) and lb["grid"]["plant_check"] is False and "no green check" in log
          and not all(green),
          f"every tile goes to GPT ({len(seen)} of {len(tiles)}, {green.count(False)} of them not green), and labels.json "
          f"says there was no green check")
    s0 = seen[0]["schema"]
    check(s0["required"] == ["nothing_to_check", "findings"] and list(s0["properties"])[0] == "nothing_to_check"
          and all(x["instructions"].endswith("\n\n" + tj.EMPTY_TILE_LINE) for x in seen),
          "GPT is asked first whether the tile has anything to check (the schema, and one fixed line in its instructions)")
    expect = ["NO_PLANTS" if i % 3 == 0 else "TO_DO" for i in range(len(tiles))]
    check([t["status"] for t in tiles] == expect, "tiles GPT says have nothing to check are NO_PLANTS; the others TO_DO")
    check(all((t["boxes"] == [{"cls": "crack", "box": [100.0, 100.0, 300.0, 300.0]}]) == (i % 3 == 1) for i, t in enumerate(tiles)),
          "a tile GPT calls empty but boxes anyway keeps its box and stays to check")
    seen.clear()
    cfg["plant_check"] = True
    with open(os.path.join(root, "config", "ZZNEW.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    os.makedirs(os.path.join(root, "raw", "ZZNEW", "b2"))
    shutil.copy2(photos[0], os.path.join(root, "raw", "ZZNEW", "b2"))
    code, log = run_job(cc, "--use-case", "ZZNEW", "--batch", "b2", "--workers", "1")
    lb2 = json.load(open(os.path.join(root, "ailabelled", "ZZNEW", "b2", stem, "labels.json"), encoding="utf-8"))
    check(code == 0 and len(seen) == sum(green) and "nothing_to_check" not in seen[0]["schema"]["properties"]
          and not seen[0]["instructions"].endswith(tj.EMPTY_TILE_LINE) and lb2["grid"]["plant_check"] is True,
          f"with the green check (the default), only green tiles go to GPT ({len(seen)}), asked as before")
    # the photo check of a use case without the green check gets the general wording
    cfg["plant_check"] = False
    cfg["photo_check"] = "Is this a photo of a concrete wall?"
    with open(os.path.join(root, "config", "ZZNEW.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    os.makedirs(os.path.join(root, "raw", "ZZNEW", "b3"))
    shutil.copy2(photos[0], os.path.join(root, "raw", "ZZNEW", "b3"))
    checked = []

    def check_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
        checked.append((schema_name, instructions))
        return {"note": "a wall", "keep": True}, 900, 40
    lc.ask = check_ask
    code, log = run_job(cc, "--filter", "--use-case", "ZZNEW", "--batch", "b3")
    check(code == 0 and checked == [("photo_check", tj.CHECK_INSTRUCTIONS)],
          "a use case without the green check: its photo check gets the general wording")


def test_small_photo(cc, root):
    """A photo side shorter than a tile (tiling_job/8; Test Plan 3 EC-4, 26 Oct 2026): its tiles are that short, with no
    black filler. Before, a 500 x 331 photo became a 640 x 640 tile, black right and below, while its w/h said 500 x 331,
    so MecWise squeezed the square into 500 x 331. Photos of 640 px and more are cut as before (the byte-identical checks
    against label_import --dry-run above)."""
    from PIL import Image
    cfg = {"about": "test", "pre_label": "gpt", "max_width": 3664,
           "classes": [{"code": "dent", "name": "Dent", "colour": "#00C8FF"}],
           "instructions": ["You inspect one image.", "Report these defects:"], "user_text": "Box every dent.",
           "box_min": 20, "box_max": 650, "plant_check": False}
    with open(os.path.join(root, "config", "ZZSMALL.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    raw = os.path.join(root, "raw", "ZZSMALL", "b1")
    os.makedirs(raw)
    Image.new("RGB", (500, 331), (200, 60, 60)).save(os.path.join(raw, "small.jpg"), quality=92)
    Image.new("RGB", (1200, 500), (60, 60, 200)).save(os.path.join(raw, "wide.jpg"), quality=92)
    sent = []

    def fake_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
        sent.append(Image.open(io.BytesIO(jpeg)).size)
        return {"nothing_to_check": False, "findings": [{"issue": "dent", "box": [100, 100, 600, 600], "severity": "low",
                                                         "confidence": 0.9}]}, 500, 40
    before_ask = lc.ask                     # the tests after this one count on the fake they had
    lc.ask = fake_ask
    try:
        code, log = run_job(cc, "--use-case", "ZZSMALL", "--batch", "b1", "--workers", "1")
    finally:
        lc.ask = before_ask
    base = os.path.join(root, "ailabelled", "ZZSMALL", "b1")
    small = json.load(open(os.path.join(base, "small", "labels.json"), encoding="utf-8"))
    wide = json.load(open(os.path.join(base, "wide", "labels.json"), encoding="utf-8"))
    st, wt = small["tiles"], wide["tiles"]
    pic = Image.open(os.path.join(base, "small", *st[0]["file"].split("/"))).convert("RGB")
    corner = pic.getpixel((pic.width - 3, pic.height - 3))
    check(code == 0 and len(st) == 1 and (st[0]["w"], st[0]["h"]) == (500, 331) and pic.size == (500, 331)
          and corner[0] > 150, f"a 500 x 331 photo: one tile 500 x 331, its picture that size with the photo to the corner "
          f"(no black): {pic.size}, corner {corner}")
    wide_pics = [Image.open(os.path.join(base, "wide", *t["file"].split("/"))).size for t in wt]
    check(len(wt) == 3 and all((t["w"], t["h"]) == (640, 500) for t in wt) and wide_pics == [(640, 500)] * 3,
          f"a 1200 x 500 photo: 3 tiles 640 x 500 (the short side as it is): {wide_pics}")
    check(sorted(sent) == sorted([(500, 331)] + [(640, 500)] * 3),
          f"GPT gets each tile at its real size, with nothing added: {sent}")
    check(st[0]["boxes"] == [{"cls": "dent", "box": [100.0, 100.0, 600.0, 600.0]}],
          "the box stays on the tile's own 0-1000 scale, now the scale of the picture itself")


def test_whole_photo(cc, root):
    """"cut": "whole" (tiling_job/9, 26 Oct 2026; MecWise's "Cut photos into tiles" off): each photo is one tile, all of
    it, shrunk to WHOLE_WIDTH when wider (max_width is not used), never enlarged; GPT is asked once per photo."""
    from PIL import Image
    cfg = {"about": "test", "pre_label": "gpt", "max_width": 3664, "cut": "whole",
           "classes": [{"code": "dent", "name": "Dent", "colour": "#00C8FF"}],
           "instructions": ["You inspect one image.", "Report these defects:"], "user_text": "Box every dent.",
           "box_min": 20, "box_max": 1000, "plant_check": False}
    with open(os.path.join(root, "config", "ZZWHOLE.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    raw = os.path.join(root, "raw", "ZZWHOLE", "b1")
    os.makedirs(raw)
    Image.new("RGB", (1920, 1440), (200, 60, 60)).save(os.path.join(raw, "big.jpg"), quality=92)
    Image.new("RGB", (640, 480), (60, 160, 60)).save(os.path.join(raw, "small.jpg"), quality=92)
    Image.new("RGB", (1200, 1800), (60, 60, 200)).save(os.path.join(raw, "tall.jpg"), quality=92)
    sent = []

    def fake_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
        sent.append(Image.open(io.BytesIO(jpeg)).size)
        return {"nothing_to_check": False, "findings": [{"issue": "dent", "box": [100, 100, 900, 900], "severity": "low",
                                                         "confidence": 0.9}]}, 900, 40
    before_ask = lc.ask
    lc.ask = fake_ask
    try:
        code, log = run_job(cc, "--use-case", "ZZWHOLE", "--batch", "b1", "--workers", "1")
    finally:
        lc.ask = before_ask
    base = os.path.join(root, "ailabelled", "ZZWHOLE", "b1")
    lab = {s: json.load(open(os.path.join(base, s, "labels.json"), encoding="utf-8")) for s in ("big", "small", "tall")}
    pics = {s: Image.open(os.path.join(base, s, *lab[s]["tiles"][0]["file"].split("/"))).size for s in lab}
    check(code == 0 and "each photo stays whole" in log and all(len(l["tiles"]) == 1 and l["grid"]["cols"] == 1
          and l["grid"]["rows"] == 1 and l["grid"]["cut"] == "whole" for l in lab.values()),
          "every photo is one tile (1 x 1, the grid says cut whole), and the run says so")
    check(pics == {"big": (1280, 960), "small": (640, 480), "tall": (1200, 1800)}
          and lab["big"]["photo"]["resized_from"] == [1920, 1440] and lab["small"]["photo"]["resized_from"] is None
          and all((t["w"], t["h"]) == pics[s] for s in lab for t in lab[s]["tiles"]),
          f"the tile is the whole photo: shrunk to 1280 px wide when wider (not to max_width 3664), never enlarged: {pics}")
    check(sorted(sent) == sorted(pics.values()), f"GPT is asked once per photo, with the whole photo: {sent}")
    check(all(l["tiles"][0]["boxes"] == [{"cls": "dent", "box": [100.0, 100.0, 900.0, 900.0]}] for l in lab.values()),
          "a big box (80% of the photo) is kept with the whole-photo box limit (1000)")


def test_ai_helpers():
    """label_common's pieces for several AIs (tiling_job/10, 16 Nov 2026), on their own: the AIs' list, the wording each
    AI gets, the zoomed pieces and their boxes, the limit of 10, and boxes on the same spot made one."""
    from PIL import Image
    raw_instructions = json.load(open(os.path.join(TOOLS, "prompts", "PADDY.json"), encoding="utf-8"))["instructions"]
    paddy = "\n".join(raw_instructions) if isinstance(raw_instructions, list) else raw_instructions
    check(lc.ais_of({}) == [{"model": "gpt", "zoom": False}] and lc.gpt_alone(lc.ais_of({"ais": []})),
          "no ais = GPT alone without zoom (labelling as before)")
    got = lc.ais_of({"ais": [{"model": "gpt", "zoom": False}, {"model": "google/gemini-4-argon", "zoom": "true"},
                             {"model": "gpt", "zoom": True}, {"model": "qwen/qwen3.8-flash"}]})
    check(got == [{"model": "gpt", "zoom": False}, {"model": "google/gemini-4-argon", "zoom": True},
                  {"model": "qwen/qwen3.8-flash", "zoom": False}] and not lc.gpt_alone(got),
          "ais: in order, each AI once (its first line), zoom read as true/false")
    try:
        lc.ais_of({"ais": [{"model": "x-ai/grok-4.7", "zoom": True}]})
        stopped = False
    except SystemExit as ex:
        stopped = "doesn't know" in str(ex) and "x-ai/grok-4.7" in str(ex)
    check(stopped, "an AI the job doesn't know stops the run, naming it")

    gpt = lc.ai_wording(paddy, "gpt")
    gem = lc.ai_wording(paddy, "google/gemini-4-argon")
    qwen_z = lc.ai_wording(paddy, "qwen/qwen3.8-flash", zoom=True)
    check(gpt == paddy, "GPT gets the instructions as they are (its grid line, AT MOST 8)")
    check("Report AT MOST" not in gem and "Report every finding you can clearly see - there is no set number - and " in gem
          and "box_2d as [ymin, xmin, ymax, xmax]" in gem and "blue labelled grid" not in gem
          and gem.count("tightly around the affected grain head or leaf section.") == 1,
          "Gemini: no AT MOST limit, its own box_2d POSITIONS line instead of the grid's, the grid line's ending kept")
    check("[x1, y1, x2, y2] on a 0-1000 scale" in qwen_z and "this image is a zoomed-in close-up, so a leaf blade here is about "
          "55 to 109 units wide; a grain head is about 182 to 909 units long. A box bigger than about 1000 units" in qwen_z,
          "Qwen zoomed: its POSITIONS line, and the BOX SIZE line's sizes x1.82 (55 to 109, 182 to 909; at most 1000)")
    plain = "You inspect one image.\nReport these defects:\n- dent: a dent\n\nRules:\n1. One box per defect."
    pq = lc.ai_wording(plain, "qwen/qwen3.8-flash", zoom=True)
    check(pq.startswith(plain + "\n\nPOSITIONS: give each finding's box as [x1, y1, x2, y2]") and "tightly around what you report."
          in pq and pq.rstrip().endswith("times bigger than usual.") and lc.ai_wording(plain, "gpt") == plain,
          "instructions without a POSITIONS or BOX SIZE line: one added at the end, and a zoom note")

    tile = Image.new("RGB", (640, 640), (10, 120, 10))
    pieces = lc.zoom_pieces(tile)
    check([(p[0], p[1], p[2], p[3], p[4].size) for p in pieces] ==
          [(0, 0, 352, 352, (768, 768)), (288, 0, 352, 352, (768, 768)), (0, 288, 352, 352, (768, 768)),
           (288, 288, 352, 352, (768, 768))],
          "a 640 px tile's 4 pieces: 352 px at 0 and 288 (as tested), each shown at 768 px")
    wide = lc.zoom_pieces(Image.new("RGB", (1280, 960)))
    check([(p[0], p[1], p[2], p[3], p[4].size) for p in wide] ==
          [(0, 0, 704, 528, (768, 576)), (576, 0, 704, 528, (768, 576)), (0, 432, 704, 528, (768, 576)),
           (576, 432, 704, 528, (768, 576))], "an image kept whole (1280 x 960): its 4 pieces keep its shape")
    back = lc.piece_box_to_tile([181.8181818, 181.8181818, 545.4545454, 545.4545454], (0, 0, 352, 352), (640, 640))
    back3 = lc.piece_box_to_tile([0, 0, 1000, 1000], (288, 288, 352, 352), (640, 640))
    check(all(abs(a - b) < 0.01 for a, b in zip(back, [100, 100, 300, 300])) and
          all(abs(a - b) < 0.01 for a, b in zip(back3, [450, 450, 1000, 1000])), "a piece's box goes back to its place on the tile")
    many = [{"cls": "white_panicle", "box": [i * 50, 0, i * 50 + 40, 40], "conf": i / 20} for i in range(15)]
    kept = lc.ai_boxes(many + [{"cls": "nope", "box": [0, 0, 100, 100], "conf": 1},
                               {"cls": "white_panicle", "box": [0, 0, 5, 5], "conf": 1}], {"white_panicle"}, 20, 650)
    check(len(kept) == 10 and [k["conf"] for k in kept] == [i / 20 for i in range(14, 4, -1)],
          "each AI keeps at most 10 boxes a tile, the most confident; other classes and too-small boxes go")
    sp = lc.spots({"gpt": [{"cls": "pest_damage", "box": [600, 600, 700, 700]}],
                   "google/gemini-4-argon": [{"cls": "brown_spot", "box": [605, 605, 700, 700]}],
                   "qwen/qwen3.8-flash": [{"cls": "brown_spot", "box": [600, 600, 695, 695]},
                                          {"cls": "white_panicle", "box": [0, 0, 100, 100]}]},
                  ["gpt", "google/gemini-4-argon", "qwen/qwen3.8-flash"])
    check(len(sp) == 2 and sp[0]["cls"] == "white_panicle" and sp[0]["agree"] == 1 and sp[1]["cls"] == "brown_spot"
          and sp[1]["agree"] == 2 and [a["model"] for a in sp[1]["ais"]] == ["gpt", "google/gemini-4-argon", "qwen/qwen3.8-flash"]
          and sp[1]["box"] == [601.7, 601.7, 698.3, 698.3],
          "same spot, names differ: the name most AIs gave wins (2 of 3), the box is their average, top to bottom")
    tie = lc.spots({"gpt": [{"cls": "pest_damage", "box": [0, 0, 100, 100]}],
                    "google/gemini-4-argon": [{"cls": "brown_spot", "box": [0, 0, 100, 100]}]}, ["gpt", "google/gemini-4-argon"])
    check(len(tie) == 1 and tie[0]["cls"] == "pest_damage" and tie[0]["agree"] == 1, "a tie goes to the AI earlier in the list")
    check([(a["model"], a["box"]) for a in sp[1]["ais"]] == [("gpt", [600, 600, 700, 700]), ("google/gemini-4-argon", [605, 605, 700, 700]),
                                                              ("qwen/qwen3.8-flash", [600, 600, 695, 695])]
          and sp[0]["ais"] == [{"model": "qwen/qwen3.8-flash", "cls": "white_panicle", "box": [0, 0, 100, 100]}],
          "each AI keeps its own box in its spot, beside the spot's average (tiling_job/11: Compare AIs)")
    cs = open(os.path.join(TOOLS, "..", "Mecwise.HR.Labelling.Server", "LABELLING_BLZ_CLOUD.cs"), encoding="utf-8").read()
    import re
    cs_ids = ["gpt" if m.group(1) == "GptModel" else m.group(2) for m in re.finditer(r'new AiModel \{ Id = (GptModel|"([^"]+)")', cs)]
    check(cs_ids == list(lc.AI_MODELS), f"MecWise offers the AIs the job knows, in the same order: {cs_ids}")


def test_several_ais(cc, root, photos):
    """"ais" (tiling_job/10, 16 Nov 2026): GPT on whole tiles, Gemini and Qwen zoomed, every answer faked. The fakes know
    each tile's pieces by their exact bytes (cut here as the job cuts them), so each answers for one place on the tile:
    the boxes come back on the tile in the right place, one per spot, with who drew them."""
    import threading
    from PIL import Image
    import label_import as li
    cfg = json.load(open(os.path.join(TOOLS, "prompts", "PADDY.json"), encoding="utf-8"))
    cfg.pop("photo_check", None)
    cfg["classes"] = [{"code": c, "name": n, "colour": col} for c, n, col in lc.SEED_CLASSES["PADDY"]]
    codes = [c["code"] for c in cfg["classes"]]
    joined = "\n".join(cfg["instructions"]) if isinstance(cfg["instructions"], list) else cfg["instructions"]
    cfg["ais"] = [{"model": "gpt", "zoom": False}, {"model": "google/gemini-4-argon", "zoom": True},
                  {"model": "qwen/qwen3.8-flash", "zoom": True}]
    os.makedirs(os.path.join(root, "raw", "ZZAIS", "b1"))
    shutil.copy2(photos[0], os.path.join(root, "raw", "ZZAIS", "b1"))
    with open(os.path.join(root, "config", "ZZAIS.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    # the tiles and pieces exactly as the job will send them
    cut = tempfile.mkdtemp(prefix="ais_tiles_")
    img, _ = li.open_upright(photos[0])
    tiles, _, _ = li.cut_tiles(img, cut)
    piece_of = {}
    for t in tiles:
        for i, (ox, oy, pw, ph, view) in enumerate(lc.zoom_pieces(Image.open(os.path.join(cut, t["file"])).convert("RGB"))):
            buf = io.BytesIO()
            view.save(buf, "JPEG", quality=92)
            piece_of[hashlib.sha1(buf.getvalue()).hexdigest()] = (t["no"], i)
    shutil.rmtree(cut, ignore_errors=True)
    plant = sorted(t["no"] for t in tiles if t["plants"])
    broken = plant[0]                                   # Qwen fails on this tile
    seen = {"gpt": [], "google/gemini-4-argon": [], "qwen/qwen3.8-flash": []}
    prompts, schemas, lock = {}, {}, threading.Lock()

    def px(v):                                          # tile px -> 0-1000 of a 352 px piece
        return v / 352 * 1000

    def fake_gpt(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
        with lock:
            seen["gpt"].append(Image.open(io.BytesIO(jpeg)).size)
            prompts["gpt"], schemas["gpt"] = instructions, schema
        return {"findings": [{"issue": "white_panicle", "box": [100, 100, 300, 300], "severity": "low", "confidence": 0.8},
                             {"issue": "pest_damage", "box": [600, 600, 700, 700], "severity": "low", "confidence": 0.7}]}, 1000, 100

    def fake_or(key, model, jpeg, instructions, schema, user_text, schema_name="inspect_tile"):
        tile_no, i = piece_of[hashlib.sha1(jpeg).hexdigest()]
        with lock:
            seen[model].append((tile_no, i))
            prompts[model], schemas[model] = instructions, schema
        a = [px(64), px(64), px(192), px(192)]                                   # tile [100, 100, 300, 300], in piece 0
        if model == "google/gemini-4-argon":
            found = {0: [{"issue": "white_panicle", "box_2d": [a[1], a[0], a[3], a[2]]}],
                     3: [{"issue": "brown_spot", "box_2d": [px(384 - 288), px(384 - 288), px(448 - 288), px(448 - 288)]}]}
        else:
            if tile_no == broken:
                raise RuntimeError("HTTP 503: test")
            d0 = [px(300), px(100), px(340), px(140)]                            # tile [468.75, 156.25, 531.25, 218.75]
            found = {0: [{"issue": "white_panicle", "box": a}, {"issue": "pest_damage", "box": d0}],
                     1: [{"issue": "brown_spot", "box": [px(512 - 288), px(64), px(576 - 288), px(128)]},  # tile [800, 100, 900, 200]
                         {"issue": "pest_damage", "box": [px(300 - 288), px(100), px(340 - 288), px(140)]}]}
        return {"findings": [dict(f, severity="low", confidence=0.6) for f in found.get(i, [])]}, 500, 50, 0.001

    before_ask, before_or = lc.ask, lc.ask_openrouter
    lc.ask, lc.ask_openrouter = fake_gpt, fake_or
    os.environ.pop("OPENROUTER_API_KEY", None)
    try:
        try:
            run_job(cc, "--use-case", "ZZAIS", "--batch", "b1")
            stopped = False
        except SystemExit as ex:
            stopped = "OPENROUTER_API_KEY" in str(ex) and "Gemini 4 Argon (zoom)" in str(ex)
        check(stopped and not seen["gpt"] and not os.path.exists(os.path.join(root, "ailabelled", "ZZAIS")),
              "no OpenRouter key: the run stops before asking anyone, naming the key (never fewer AIs quietly)")
        os.environ["OPENROUTER_API_KEY"] = "fake"
        code, log = run_job(cc, "--use-case", "ZZAIS", "--batch", "b1", "--limit", "1")
    finally:
        lc.ask, lc.ask_openrouter = before_ask, before_or
        os.environ.pop("OPENROUTER_API_KEY", None)
    stem = os.path.splitext(os.path.basename(photos[0]))[0]
    lab = json.load(open(os.path.join(root, "ailabelled", "ZZAIS", "b1", stem, "labels.json"), encoding="utf-8"))
    tl = {t["no"]: t for t in lab["tiles"]}
    check(code == 0 and lab["job"] == "tiling_job/11" and "GPT + Gemini 4 Argon (zoom) + Qwen 3.8 Flash (zoom)" in log,
          "the run says which AIs label: GPT + Gemini 4 Argon (zoom) + Qwen 3.8 Flash (zoom)")
    check(len(seen["gpt"]) == len(plant) and set(seen["gpt"]) == {(640, 640)}
          and sorted(seen["google/gemini-4-argon"]) == [(n, i) for n in plant for i in range(4)]
          and sorted(seen["qwen/qwen3.8-flash"]) == [(n, i) for n in plant for i in range(4)],
          f"GPT once per plant tile ({len(seen['gpt'])}, the whole tile with its grid); Gemini and Qwen each tile's 4 pieces")
    p = lab["pre_label"]
    check(p["mode"] == "gpt" and p["model"] == "gpt-5.6-sol + gemini-4-argon:zoom + qwen3.8-flash:zoom"
          and [a["model"] for a in p["ais"]] == ["gpt", "google/gemini-4-argon", "qwen/qwen3.8-flash"]
          and [a["zoom"] for a in p["ais"]] == [False, True, True] and len(p["prompt_sha1"]) == 40,
          f"labels.json's pre_label: mode gpt, model \"{p['model']}\", each AI with its zoom")
    gpt_cost, gem_cost = round(len(plant) * (1000 * lc.PRICE_IN + 100 * lc.PRICE_OUT) / 1e6, 4), round(4 * len(plant) * 0.001, 4)
    check(p["ais"][0]["cost_usd"] == gpt_cost and p["ais"][1]["cost_usd"] == gem_cost and p["ais"][2]["failed_tiles"] == 1
          and abs(p["cost_usd"] - sum(a["cost_usd"] for a in p["ais"])) < 0.0002 and p["failed_tiles"] == 1,
          f"each AI's cost (GPT ${gpt_cost}, Gemini ${gem_cost}), the photo's = their sum, Qwen failed on 1 tile")
    ok = plant[1]
    want = [("white_panicle", [100.0, 100.0, 300.0, 300.0], 3, ["gpt:white_panicle", "google/gemini-4-argon:white_panicle",
                                                                "qwen/qwen3.8-flash:white_panicle"]),
            ("brown_spot", [800.0, 100.0, 900.0, 200.0], 1, ["qwen/qwen3.8-flash:brown_spot"]),
            ("pest_damage", [468.8, 156.2, 531.2, 218.8], 1, ["qwen/qwen3.8-flash:pest_damage"]),
            ("pest_damage", [600.0, 600.0, 700.0, 700.0], 1, ["gpt:pest_damage", "google/gemini-4-argon:brown_spot"])]
    got = [(b["cls"], b["box"], b["agree"], [f"{a['model']}:{a['cls']}" for a in b["ais"]]) for b in tl[ok]["boxes"]]
    close = len(got) == len(want) and all(g[0] == w[0] and g[2] == w[2] and g[3] == w[3]
                                          and all(abs(x - y) <= 0.11 for x, y in zip(g[1], w[1])) for g, w in zip(got, want))
    check(close and all(b["of"] == 3 for b in tl[ok]["boxes"]),
          "a tile's boxes: all 3 on the white panicle (agree 3 of 3), Qwen's two pieces' pest box made one, "
          "GPT's pest box and Gemini's brown spot one box (a tie: GPT's name, agree 1), on the tile's 0-1000 scale")
    own = [[(a["model"], a["box"]) for a in b["ais"]] for b in tl[ok]["boxes"]]
    want_own = [[("gpt", [100, 100, 300, 300]), ("google/gemini-4-argon", [100, 100, 300, 300]), ("qwen/qwen3.8-flash", [100, 100, 300, 300])],
                [("qwen/qwen3.8-flash", [800, 100, 900, 200])],
                [("qwen/qwen3.8-flash", [468.8, 156.2, 531.2, 218.8])],
                [("gpt", [600, 600, 700, 700]), ("google/gemini-4-argon", [600, 600, 700, 700])]]
    near = len(own) == len(want_own) and all(
        len(o) == len(w) and all(x[0] == y[0] and len(x[1]) == 4 and all(abs(p - q) <= 0.11 for p, q in zip(x[1], y[1])) for x, y in zip(o, w))
        for o, w in zip(own, want_own))
    check(near, "each AI's own box rides along in the box's ais (tiling_job/11): the white panicle from all 3, "
                "Qwen's brown spot and pest box, GPT's pest box and Gemini's brown spot box where each drew them")
    check(not tl[ok]["ai_failed"] and "ai_failed_models" not in tl[ok], "a tile every AI answered: not failed")
    bad = [(b["cls"], b["agree"]) for b in tl[broken]["boxes"]]
    check(tl[broken]["ai_failed"] and tl[broken]["ai_failed_models"] == ["qwen/qwen3.8-flash"]
          and bad == [("white_panicle", 2), ("pest_damage", 1)] and all(b["of"] == 3 for b in tl[broken]["boxes"]),
          f"Qwen failed on tile {broken}: its boxes are out, GPT and Gemini's still count out of 3: {bad}")
    check(prompts["gpt"] == joined, "GPT gets the use case's instructions as they are")
    gem_p, qwen_p = prompts["google/gemini-4-argon"], prompts["qwen/qwen3.8-flash"]
    check("box_2d" in gem_p and "[x1, y1, x2, y2]" in qwen_p and "AT MOST" not in gem_p + qwen_p
          and "this image is a zoomed-in close-up" in gem_p and "this image is a zoomed-in close-up" in qwen_p,
          "Gemini and Qwen get their own POSITIONS line, no AT MOST, and the zoomed BOX SIZE line")
    gi = schemas["google/gemini-4-argon"]["properties"]["findings"]["items"]
    qi = schemas["qwen/qwen3.8-flash"]["properties"]["findings"]["items"]
    check("box_2d" in gi["properties"] and "box" not in gi["properties"] and "box" in qi["properties"]
          and gi["properties"]["issue"]["enum"] == codes and qi["properties"]["issue"]["enum"] == codes,
          "Gemini's answer shape has box_2d, Qwen's box, both with the use case's classes")

    # one AI alone, zoomed: its boxes as they have always been written, no agree
    cfg["ais"] = [{"model": "gpt", "zoom": True}]
    with open(os.path.join(root, "config", "ZZAIS.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    shutil.rmtree(os.path.join(root, "ailabelled", "ZZAIS"))
    sizes = []

    def fake_gpt_zoom(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
        with lock:
            sizes.append(Image.open(io.BytesIO(jpeg)).size)
            prompts["gpt_zoom"] = instructions
        return {"findings": [{"issue": "white_panicle", "box": [100, 100, 300, 300], "severity": "low", "confidence": 0.8}]}, 1000, 100
    lc.ask = fake_gpt_zoom
    try:
        code, log = run_job(cc, "--use-case", "ZZAIS", "--batch", "b1", "--limit", "1")
    finally:
        lc.ask = before_ask
    lab = json.load(open(os.path.join(root, "ailabelled", "ZZAIS", "b1", stem, "labels.json"), encoding="utf-8"))
    boxes = [b for t in lab["tiles"] for b in t["boxes"]]
    check(code == 0 and len(sizes) == 4 * len(plant) and set(sizes) == {(768, 768)} and "zoomed-in close-up" in prompts["gpt_zoom"]
          and all(set(b) == {"cls", "box"} for b in boxes) and "ais" in lab["pre_label"] and len(lab["pre_label"]["ais"]) == 1,
          "GPT alone, zoomed: 4 enlarged pieces per tile (with its grid), plain boxes without agree")

    # tiling_job/13: an oddly shaped answer never fails the photo (11 Dec 2026, Qwen 4 Max answered with a list)
    check(lc.as_answer({"findings": []}) == {"findings": []} and lc.as_answer([{"findings": [{"issue": "x"}]}]) == {"findings": [{"issue": "x"}]}
          and lc.as_answer([{"issue": "x"}]) == {"findings": [{"issue": "x"}]} and lc.as_answer([]) == {"findings": []},
          "as_answer: an object as it is, a list of findings read as the findings")
    for odd in ("sorry", 3, None, ["a", "b"]):
        try:
            lc.as_answer(odd)
            check(False, f"as_answer({odd!r}) should raise")
        except ValueError:
            pass
    cfg["ais"] = [{"model": "gpt", "zoom": False}, {"model": "qwen/qwen3.8-flash", "zoom": True}]
    with open(os.path.join(root, "config", "ZZAIS.json"), "w", encoding="utf-8") as fh:
        json.dump(cfg, fh)
    shutil.rmtree(os.path.join(root, "ailabelled", "ZZAIS"))
    listed, odd_tile = plant[0], plant[1]

    def fake_or_odd(key, model, jpeg, instructions, schema, user_text, schema_name="inspect_tile"):
        tile_no, i = piece_of[hashlib.sha1(jpeg).hexdigest()]
        if tile_no == odd_tile:
            return "sorry, I cannot help with that", 500, 50, 0.001
        if tile_no == listed and i == 0:                # a bare list, not {"findings": [...]}
            return [{"issue": "white_panicle", "box": [px(64), px(64), px(192), px(192)], "severity": "low", "confidence": 0.6}], 500, 50, 0.001
        return {"findings": []}, 500, 50, 0.001
    lc.ask, lc.ask_openrouter = fake_gpt, fake_or_odd
    os.environ["OPENROUTER_API_KEY"] = "fake"
    try:
        code, log = run_job(cc, "--use-case", "ZZAIS", "--batch", "b1", "--limit", "1")
    finally:
        lc.ask, lc.ask_openrouter = before_ask, before_or
        os.environ.pop("OPENROUTER_API_KEY", None)
    path = os.path.join(root, "ailabelled", "ZZAIS", "b1", stem, "labels.json")
    lab = json.load(open(path, encoding="utf-8")) if os.path.exists(path) else {"tiles": []}
    tl = {t["no"]: t for t in lab["tiles"]}
    got = [(b["cls"], b["agree"]) for b in tl.get(listed, {}).get("boxes", [])]
    check(code == 0 and "FAILED" not in log and got == [("white_panicle", 2), ("pest_damage", 1)] and not tl[listed]["ai_failed"],
          f"Qwen answers a bare list: the photo is labelled and its box counts (white panicle 2 of 2): {got}")
    check(tl.get(odd_tile, {}).get("ai_failed_models") == ["qwen/qwen3.8-flash"] and lab["pre_label"]["ais"][1]["failed_tiles"] == 1
          and [b["cls"] for b in tl[odd_tile]["boxes"]] == ["white_panicle", "pest_damage"],
          "Qwen answers with words, not an object: only Qwen fails, on that tile; GPT's boxes stay")


def test_check_text():
    """The photo check's two fixed texts: the crop one with the green check, the general one without; MecWise's panel
    shows both word for word (LABELLING_BLZ_CLOUD.cs, CheckInstructionsCropText / CheckInstructionsText)."""
    import re
    cs = open(os.path.join(HERE, "..", "Mecwise.HR.Labelling.Server", "LABELLING_BLZ_CLOUD.cs"), encoding="utf-8").read()

    def cs_text(name):
        m = re.search(r"const string " + name + r" =(.*?);", cs, re.S)
        return "".join(re.findall(r'"((?:[^"\\]|\\.)*)"', m.group(1))) if m else ""
    check(cs_text("CheckInstructionsCropText") == tj.CHECK_INSTRUCTIONS_CROP and cs_text("CheckInstructionsText") == tj.CHECK_INSTRUCTIONS,
          "MecWise's copies of both fixed texts are word for word the job's")
    check(tj.CHECK_INSTRUCTIONS_CROP.startswith("You check photos before people label them for training a crop-defect")
          and not any(w in tj.CHECK_INSTRUCTIONS for w in ("crop", "roads", "vehicles", "horizon")),
          "the crop text is the tested one; the other is worded for any use case")
    check(tj.check_instructions({}) == tj.CHECK_INSTRUCTIONS_CROP and tj.check_instructions({"plant_check": True}) == tj.CHECK_INSTRUCTIONS_CROP
          and tj.check_instructions({"plant_check": False}) == tj.CHECK_INSTRUCTIONS,
          "the green check picks the text: on (or not set) the crop one, off the general one")
    paddy = json.load(open(os.path.join(TOOLS, "prompts", "PADDY.json"), encoding="utf-8"))["photo_check"]
    check(paddy == "Is this a drone photo looking down at a rice paddy field, with rice plants filling most of the picture?",
          "PADDY's built-in question is the tested one, unchanged")


def test_orders(cc_unused, root_unused, photos, cfg):
    """tiling_job/7 (23 Oct 2026): MecWise's Get photos ready. A filter order (with a picture per photo for the cards and
    a status to follow), MecWise's check file (a dropped photo put back), label orders for part of the batch at a time
    (tiles only, then GPT's boxes), _done.json only once every photo to label is done, orders that can't be run, the
    oldest order first, and the run by hand honouring the check file. Its own container; fake answers, no cost."""
    if len(photos) < 2:
        check(False, "the orders test needs two photos")
        return
    from PIL import Image
    os.environ.pop("QUEUE_NAME", None)                         # no doorbell on the PC
    tmp = tempfile.mkdtemp(prefix="tiling_job_orders_")
    try:
        root = os.path.join(tmp, "container")
        os.makedirs(os.path.join(root, "config"))
        c = dict(cfg, photo_check="Is this a drone photo looking down at a rice paddy field?")
        with open(os.path.join(root, "config", "PADDY.json"), "w", encoding="utf-8") as fh:
            json.dump(c, fh)
        cc = FakeContainer(root)
        names = [os.path.basename(p) for p in photos[:2]]
        stems = [os.path.splitext(n)[0] for n in names]
        for b in ("ob", "ob2"):
            os.makedirs(os.path.join(root, "raw", "PADDY", b))
            for p in photos[:2]:
                shutil.copy2(p, os.path.join(root, "raw", "PADDY", b))
        by_hash = {small_jpeg(p): n for p, n in zip(photos[:2], names)}
        asked = {"check": [], "tiles": 0}

        def fake_ask(endpoint, key, deployment, jpeg, instructions, schema, user_text, schema_name="inspect_tile", examples=None):
            if schema_name == "photo_check":
                name = by_hash.get(hashlib.sha1(jpeg).hexdigest())
                asked["check"].append(name)
                return ({"note": "a road with cars", "keep": False} if name == names[0]
                        else {"note": "rice field from above", "keep": True}), 900, 40
            asked["tiles"] += 1
            return {"findings": [{"issue": "white_panicle", "box": [100, 100, 300, 400], "severity": "low",
                                  "confidence": 0.7}]}, 1000, 100
        lc.ask = fake_ask

        def order(name, doc):
            path = os.path.join(root, "orders", "photos", name)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as fh:
                json.dump(dict({"format": tj.ORDER_FORMAT, "use_case": "PADDY", "use_case_folder": "PADDY",
                                "by": "tester", "site": "test", "at": "2026-10-23T03:00:00Z"}, **doc), fh)
            return name

        def status(name):
            return json.load(open(os.path.join(root, "orders", "photos", "status", name), encoding="utf-8"))

        def waiting():
            folder = os.path.join(root, "orders", "photos")
            return sorted(f for f in os.listdir(folder) if f.endswith(".json"))

        # the filter order
        f1 = order("PADDY_ob_filter_20261023100000.json", {"step": "filter", "batch": "ob"})
        code, log = run_job(cc, "--orders")
        s = status(f1)
        review = os.path.join(root, "filterimages", "PADDY", "ob", tj.REVIEW_DIR)
        check(code == 0 and waiting() == [] and os.path.isfile(os.path.join(review, tj.FILTER_FILE))
              and sorted(asked["check"]) == sorted(names),
              "a filter order: taken off orders/photos/, the batch filtered (each photo asked once)")
        check(s["format"] == tj.STATUS_FORMAT and s["job"] == tj.JOB and s["state"] == "finished"
              and s["step"] == "filter" and s["total"] == 2 and s["done"] == 2 and s["kept"] == 1 and s["dropped"] == 1
              and s["cost_usd"] > 0 and s["message"] == "1 kept, 1 left out.",
              f"its status: finished, 2 of 2, 1 kept, 1 left out, ${s['cost_usd']}")
        thumbs = [os.path.join(review, tj.THUMBS_DIR, st + ".jpg") for st in stems]
        check(all(os.path.isfile(t) and Image.open(t).format == "JPEG" and Image.open(t).size[0] <= tj.SHEET_TW
                  and Image.open(t).size[1] <= tj.SHEET_TH for t in thumbs),
              f"a picture per photo, kept or dropped, in _review/{tj.THUMBS_DIR}/ (at most {tj.SHEET_TW} x {tj.SHEET_TH})")
        mine = [n for n in cc.order if n.startswith("filterimages/PADDY/ob/_review/")]
        check(all(mine.index(f"filterimages/PADDY/ob/_review/{tj.THUMBS_DIR}/{st}.jpg")
                  < mine.index(f"filterimages/PADDY/ob/_review/{tj.NOTES_DIR}/{st}.json") for st in stems),
              "each picture is written before the photo's note (a rerun skips a photo with a note)")
        code, log = run_job(cc, "--list", "--use-case", "PADDY", "--batch", "ob")
        check("FILTERED - to check" in log, "--list: filtered, waiting for the check")

        # MecWise's check puts the dropped photo back; a label order for just that one, tiles only
        with open(os.path.join(review, tj.CHECK_FILE), "w", encoding="utf-8") as fh:
            json.dump({"format": "mecwise-photo-check/1", "put_back": [names[0]], "taken_out": [], "by": "tester"}, fh)
        tiles_before = asked["tiles"]
        l1 = order("PADDY_ob_label_20261023100500.json", {"step": "label", "batch": "ob", "photos": [names[0]],
                                                            "pre_label": "none"})
        code, log = run_job(cc, "--orders")
        out_dir = os.path.join(root, "ailabelled", "PADDY", "ob")
        lb0 = json.load(open(os.path.join(out_dir, stems[0], "labels.json"), encoding="utf-8"))
        s = status(l1)
        check(code == 0 and lb0["source"] == f"raw/PADDY/ob/{names[0]}" and lb0["pre_label"]["mode"] == "none"
              and asked["tiles"] == tiles_before and not os.path.exists(os.path.join(out_dir, stems[1])),
              "a label order labels only its photo: the put-back one, read from raw/, tiles only (GPT not asked)")
        check(not os.path.exists(os.path.join(out_dir, "_done.json")) and s["state"] == "finished" and s["total"] == 1
              and s["done"] == 1 and s["message"] == "1 photo(s) labelled.",
              "1 of 2 labelled: no _done.json yet; the status says finished, 1 photo")
        code, log = run_job(cc, "--list", "--use-case", "PADDY", "--batch", "ob")
        check("PARTLY LABELLED - 1 of 2" in log and "1 put back" in log, "--list: partly labelled, with the check counted")

        # the rest with GPT's boxes: now the batch is done, and _done.json tells both runs and the check
        l2 = order("PADDY_ob_label_20261023101000.json", {"step": "label", "batch": "ob", "photos": [names[1]],
                                                            "pre_label": "gpt"})
        code, log = run_job(cc, "--orders")
        done = json.load(open(os.path.join(out_dir, "_done.json"), encoding="utf-8"))
        lb1 = json.load(open(os.path.join(out_dir, stems[1], "labels.json"), encoding="utf-8"))
        check(code == 0 and asked["tiles"] > tiles_before and lb1["pre_label"]["mode"] == "gpt"
              and lb1["source"] == f"filterimages/PADDY/ob/{names[1]}" and status(l2)["cost_usd"] > 0,
              "the second order labels the kept photo with GPT's boxes, and its status has the cost")
        check([p["folder"] for p in done["photos"]] == sorted(stems, key=str.lower) and done["pre_label"] == "mixed"
              and done["filter"]["put_back"] == [names[0]] and done["filter"]["taken_out"] == [],
              "once every photo is labelled: _done.json with both photos, pre_label 'mixed', 1 put back")

        # orders that can't be run, each said in its status; the oldest order runs first
        with_ob2 = os.path.join(root, "filterimages", "PADDY", "ob2", tj.REVIEW_DIR)
        os.makedirs(with_ob2)
        with open(os.path.join(with_ob2, tj.CHECK_FILE), "w", encoding="utf-8") as fh:
            json.dump({"format": "mecwise-photo-check/1", "put_back": [names[0]], "taken_out": [names[1]]}, fh)
        bad = [order("PADDY_ob_filter_20261023102000.json", {"step": "filter", "batch": "ob"}),
               order("PADDY_nobatch_filter_20261023101500.json", {"step": "filter", "batch": "nobatch"}),
               order("PADDY_ob2_label_20261023102500.json", {"step": "label", "batch": "ob2", "photos": [names[0]]}),
               order("PADDY_ob_label_20261023103000.json", {"step": "weigh", "batch": "ob"})]
        with open(os.path.join(root, "orders", "photos", "odd_20261023103500.json"), "w") as fh:
            fh.write('{"format": "something else"}')
        code, log = run_job(cc, "--orders")
        msgs = [status(b)["message"] for b in bad]
        check(code == 1 and waiting() == [], "orders that can't be run: the run says it failed, and no order is left behind")
        check("already filtered" in msgs[0] and "isn't in the cloud" in msgs[1] and "not filtered yet" in msgs[2]
              and "unknown step" in msgs[3] and "isn't a photo order" in status("odd_20261023103500.json")["message"]
              and all(status(b)["state"] == "failed" for b in bad), "each says why: " + " | ".join(msgs))
        check(log.index("PADDY_nobatch_filter_20261023101500") < log.index("PADDY_ob_filter_20261023102000"),
              "the oldest order (by the time in its name) runs first")

        # ob2 filtered, its check takes one out: a label order for that one is refused; Run now labels only the other
        os.environ["STEP"] = "filter"
        try:
            run_job(cc, "--use-case", "PADDY", "--batch", "ob2")
        finally:
            del os.environ["STEP"]
        l3 = order("PADDY_ob2_label_20261023104000.json", {"step": "label", "batch": "ob2", "photos": [names[1]]})
        code, log = run_job(cc, "--orders")
        check(code == 1 and "not photos to label in this batch: " + names[1] in status(l3)["message"]
              and not os.path.exists(os.path.join(root, "ailabelled", "PADDY", "ob2")),
              "a label order for a photo the check took out is refused, nothing labelled")
        code, log = run_job(cc, "--use-case", "PADDY", "--batch", "ob2", "--pre-label", "none")
        d2 = json.load(open(os.path.join(root, "ailabelled", "PADDY", "ob2", "_done.json"), encoding="utf-8"))
        check(code == 0 and [p["folder"] for p in d2["photos"]] == [stems[0]] and d2["filter"]["taken_out"] == [names[1]]
              and d2["filter"]["put_back"] == [names[0]],
              "the run by hand honours MecWise's check: the one put back is labelled, the one taken out isn't")
        os.environ["STEP"] = "orders"
        try:
            code, log = run_job(cc)
        finally:
            del os.environ["STEP"]
        check(code == 0 and "MecWise's orders" in log and "no orders waiting" in log,
              "STEP=orders (what the photo job sets) runs the orders: none waiting, nothing done")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def test_sheet_pages():
    """61 dropped photos and 1 kept: two 'dropped' pictures (60 + 1) and one 'kept'."""
    from PIL import Image
    tmp = tempfile.mkdtemp(prefix="tiling_job_sheets_")
    try:
        cc = FakeContainer(tmp)
        thumb = Image.new("RGB", (tj.SHEET_TW, tj.SHEET_TH), (90, 140, 60))
        results = [{"file": f"p{i:03d}.jpg", "keep": i == 61, "note": "a long reason " * 8, "source": "", "thumb": thumb.copy()}
                   for i in range(62)]
        names = tj.write_sheets(cc, tj.Output(cc, None), "filterimages/X/b/_review", "X", "b", results)
        sizes = [Image.open(os.path.join(tmp, "filterimages", "X", "b", *n.split("/"))).size for n in names]
        check(names == ["_review/dropped_01.jpg", "_review/dropped_02.jpg", "_review/kept_01.jpg"]
              and sizes[0][1] > sizes[1][1],
              f"60 photos a picture: {len(names)} pictures, the first {sizes[0][0]} x {sizes[0][1]} px")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())

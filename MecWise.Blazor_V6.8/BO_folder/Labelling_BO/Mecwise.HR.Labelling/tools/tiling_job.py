"""Step 3 of the training pipeline: cut new photos in blob into tiles and, per use case, pre-label them with GPT -
for a use case with a photo check, only after a filter run has sorted out unusable photos and the user has checked it.

Runs in Azure as two Container Apps jobs from one image (press "Run now"), or on the office PC for a test. It never
touches MecWise or SQL: the Import button in the Labelling module (step 4) picks the results up from blob. The tiles
and GPT boxes are made by label_import.py's own functions, so they follow the same rules.

The flow for a use case with a "photo_check" question (PADDY; the user's design of 19 Oct 2026 - a person stays in
the loop between the cheap check and the costly pre-labels):
  1. the user uploads every photo of a folder, unsorted, to raw/<USE_CASE>/<batch>/
  2. FILTER run (Azure job "filter-job", STEP=filter): GPT answers the question for each photo; the keepers are copied
     byte for byte to filterimages/<USE_CASE>/<batch>/, and overview pictures of what it kept and what it dropped
     (with its reason) go to filterimages/<USE_CASE>/<batch>/_review/
  3. the user checks the pictures in the portal: uploads a good photo GPT dropped into filterimages/<USE_CASE>/<batch>/,
     deletes a bad one it kept
  4. LABEL run (Azure job "tiling-job"): tiles and pre-labels what is in filterimages/<USE_CASE>/<batch>/ then
A use case without a question (CHILLI) skips 2 and 3: its label run reads raw/ directly. raw/ is never changed.

Since 23 Oct 2026 (tiling_job/7) MecWise's Agent page does 2-4 itself ("Get photos ready"): it leaves an order in
orders/photos/ and rings the doorbell, a message on the storage queue photo-orders, and Azure starts the event-triggered
job "photo-job" (STEP=orders), which takes the doorbell's messages off the queue and runs the waiting orders oldest
first, keeping orders/photos/status/<order file> up to date for MecWise to follow. A label order labels only the photos
it names (the run's share of the batch), with GPT's boxes or without ("pre_label": "none", tiles only). The user's
check is MecWise's _review/check.json (photos put back / taken out) instead of files moved in the portal; both label
runs honour it. The filter run also leaves a small picture of every photo (_review/thumbs/) for MecWise's cards.
The filter-job and tiling-job above keep working as before (Run now), as a fallback.

  in : <container>/raw/<USE_CASE>/<batch>/<photo>.jpg
  filter run out: <container>/filterimages/<USE_CASE>/<batch>/<photo>.jpg   the keepers, as uploaded
                                                      /_review/dropped_01.jpg, kept_01.jpg ...  60 photos a picture
                                                      /_review/notes/<photo stem>.json   GPT's answer for one photo
                                                      /_review/thumbs/<photo stem>.jpg   at most 320 x 240 (7)
                                                      /_review/filter.json   the batch's summary; written LAST
                                                      /_review/check.json    MecWise's check (7; MecWise writes it)
  label run out: <container>/ailabelled/<USE_CASE>/<batch>/<photo stem>/<photo>.jpg   the photo, upright (EXIF
                                                                             applied; shrunk to "max_width" when the
                                                                             settings say so)
                                                              /tiles/r<row>c<col>.jpg   640 px, 20% overlap (a
                                                                             photo side under 640 px: that size, (8))
                                                              /_preview.jpg  the photo with its boxes drawn on it,
                                                                             for people to look at only
                                                              /labels.json   tile positions + boxes; written LAST
       <container>/ailabelled/<USE_CASE>/<batch>/_done.json   written once every photo of the batch is done

A batch with filter.json is never filtered again, and one with _done.json is never labelled again; a photo with its
note (filter) or labels.json (label) is skipped, so a run that stops half way simply carries on next time. The label
run leaves a batch alone until its filter.json is there.

Settings per use case (pre-labels on or off, GPT's prompt, its classes, box limits): <container>/config/<USE_CASE>.json
when it is there, else the copy built into the job (prompts\\<USE_CASE>.json, classes from label_common.SEED_CLASSES).
The blob file is read at the start of every run, so a prompt or class change is a file edit in the portal - no
rebuild. Same shape as prompts\\<USE_CASE>.json plus "classes": [{"code", "name", "colour"}]. The cloud cannot read
MecWise's TRN_LABEL_CLS, so a class added in Manage classes must be added to this list too before GPT can use it.
"max_width" (optional): a photo wider than this is shrunk to it before tiling - PADDY uses 3664, so the H30T's 48 MP
shots (7328 px) tile like its 12 MP ones: 42 tiles instead of 165, and the same scale the model was trained on.
"plant_check" (optional, 22 Oct 2026, default true): true is the green check - a tile with almost no green is
NO_PLANTS and GPT isn't asked about it (crops on bare ground: CHILLI, PADDY). false sends every tile to GPT, which also
answers whether the tile has anything to check at all ("nothing_to_check"; such a tile is NO_PLANTS too) - for use
cases that aren't plants. MecWise writes false for a use case made with "＋ New use case".
"cut" (optional, 26 Oct 2026, default "tiles"): "whole" keeps each photo whole - one tile, the photo shrunk to
WHOLE_WIDTH (1280 px) when wider, instead of 640 px tiles - for defects that are a big part of the photo (car damage);
max_width is then not used. MecWise's "Cut photos into tiles" switch writes it.
"photo_check" (optional, 19 Oct 2026): the filter run's question, e.g. "Is this a drone photo looking down at a rice
paddy field, with rice plants filling most of the picture?". GPT sees a small copy (1024 px) and answers keep or drop
with a short reason, under fixed rules (CHECK_INSTRUCTIONS_CROP for a use case with the green check, else
CHECK_INSTRUCTIONS); when it can't answer, the photo is kept. Tested on the user's own sorting of 30 Plot B photos:
same choice on 29, the 30th a half-ditch photo the user kept.
"ais" (optional, tiling_job/10, 16 Nov 2026; default GPT alone): which AIs draw the first boxes, [{"model", "zoom"}] in
order - MecWise's "Which AIs draw boxes" (label_common.AI_MODELS: GPT through Azure, the others through OpenRouter).
Each AI labels every tile on its own, on the whole tile or zoomed (the tile's 4 corners, each 55% of it, enlarged to
768 px), with the use case's instructions adjusted for it (label_common.ai_wording), at most 10 boxes a tile. Boxes of
different AIs on the same spot become one box with "agree" (how many AIs gave its name), "of" (how many were asked)
and "ais" (who drew it, what each called it and - tiling_job/11 - the box each drew itself); Tile Labelling shows
Likely / Maybe / Check from them, and its Compare AIs pictures each AI's own boxes. GPT alone without zoom labels
exactly as before.

Settings (environment variables; the Azure jobs set them):
  STEP                 "filter" for the filter run (the filter job), "orders" for MecWise's orders (the photo job);
                       anything else is the label run
  QUEUE_NAME           photo-orders: the doorbell the photo job takes its messages off (QUEUE_ACCOUNT_URL, default:
                       STORAGE_ACCOUNT_URL's .queue. address); its identity needs "Storage Queue Data Contributor" on it
  STORAGE_ACCOUNT_URL  https://<account>.blob.core.windows.net, used with the job's managed identity (Azure), or
  AI_TRAINING_SAS      the container's SAS URL (PC test; --sas-file reads it from a file instead)
  CONTAINER            default ai-training
  USE_CASE, BATCH      only this use case / batch (default: every batch not done yet)
  AOAI_ENDPOINT, AOAI_KEY, AOAI_DEPLOYMENT   GPT, for the photo check and for use cases with "pre_label": "gpt"
                       (on the PC they fall back to SV_MF_OPENAI through sqlcmd, as label_import does)
  OPENROUTER_API_KEY   for use cases whose "ais" name an AI other than GPT (the job's secret openrouter-key; a run that
                       needs it and has none stops, rather than quietly asking fewer AIs)

PC test:
  C:\\yolo\\venv\\Scripts\\python.exe tiling_job.py --sas-file C:\\cloud\\ai-training-sas.txt --list
  C:\\yolo\\venv\\Scripts\\python.exe tiling_job.py --sas-file C:\\cloud\\ai-training-sas.txt --use-case PADDY --limit 1
  ... --filter --use-case PADDY --limit 2      (the filter run; --limit never marks a batch filtered)
  ... --orders                                 (the orders waiting in orders/photos/; no doorbell on the PC)
The SPEC (..\\SPEC.md, "Cloud tiling job") is the contract with the Import button.
"""
import argparse
import collections
import hashlib
import io
import json
import os
import shutil
import sys
import tempfile
import textwrap
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone

from PIL import Image, ImageDraw, ImageFont, ImageOps

import label_common as lc
import label_import as li

JOB = "tiling_job/11"  # 8 (26 Oct 2026): a photo smaller than a tile gets a tile its own size, not a black-filled one
                       # 9 (26 Oct 2026): "cut": "whole" - each photo one tile, shrunk to WHOLE_WIDTH
                       # 10 (16 Nov 2026): "ais" - several AIs label each tile, boxes say how many agree (the 3-AI build)
                       # 11 (23 Nov 2026): each AI's own box kept in a box's "ais" (Tile Labelling's Compare AIs)
WHOLE_WIDTH = 1280     # a photo kept whole is shrunk to this width when wider
CONFIG_DIR = "config"
PHOTO_EXT = (".jpg", ".jpeg")
PREVIEW_FILE = "_preview.jpg"     # no photo can be called this: safe_name strips a leading "_"
PREVIEW_MAX_SIDE = 2400
FILTER_DIR = "filterimages"       # filterimages/<UC>/<batch>/: the filter run's keepers, which the user then checks
REVIEW_DIR = "_review"            # .../<batch>/_review/: a folder, so the label run never takes its pictures for photos
NOTES_DIR = "notes"               # .../_review/notes/<stem>.json: GPT's answer for one photo
FILTER_FILE = "filter.json"       # .../_review/filter.json: written last - its presence means "this batch is filtered"
CHECK_FILE = "check.json"         # .../_review/check.json: MecWise's "Your check" - photos put back / taken out
THUMBS_DIR = "thumbs"             # .../_review/thumbs/<stem>.jpg: a small picture of each photo, for MecWise's cards
ORDERS_DIR = "orders/photos/"     # MecWise's orders (Get photos ready), one JSON file per run asked for
STATUS_DIR = ORDERS_DIR + "status/"   # how the job is getting on with each order, for MecWise to follow
ORDER_FORMAT, STATUS_FORMAT = "mecwise-photo-order/1", "mecwise-photo-status/1"
MAX_ORDER_PHOTOS = 100            # MecWise's limit for one label run, checked again here
CHECK_SIDE = 1024                 # the small copy GPT looks at for the photo check
SHEET_COLS, SHEET_ROWS = 6, 10    # an overview picture holds 60 photos
SHEET_TW, SHEET_TH = 320, 240     # each in a 320 x 240 box
SHEET_PAD, SHEET_CAP, SHEET_TOP = 10, 74, 56
# The photo check's fixed part; the use case's "photo_check" says what a usable photo shows. The note comes first in
# the answer: a model that has to describe before it decides judges better (found on 30 Sep 2026 with the checkers).
# Two wordings (22 Oct 2026), picked by the green check (check_instructions): the crop one for CHILLI and PADDY, as
# tested on the user's 30 Plot B photos (same choice on 29), and one for any other subject, for use cases without the
# green check. A general wording for everything was tried on the same photos and dropped sparse, weedy rice shots the
# user kept (22 and 24 of 30), so crops keep their own. MecWise shows both word for word (LABELLING_BLZ_CLOUD.cs,
# CheckInstructionsCropText / CheckInstructionsText): keep them in step.
CHECK_INSTRUCTIONS_CROP = (
    "You check photos before people label them for training a crop-defect detector, and decide whether each one is "
    "usable. Keep a photo when it shows what the question asks for, even when the crop looks healthy or part of the "
    "ground is bare. Drop it only when it clearly is not usable: another crop, roads, buildings, people or vehicles, "
    "the sky or the horizon (take-off and landing shots), a screenshot, diagram or document, so blurred that nothing "
    "can be made out, or almost none of the crop in it. When unsure, keep it. First say in a few words what the photo "
    "shows, then decide.")
CHECK_INSTRUCTIONS = (
    "You check photos before people label them for training a defect detector, and decide whether each one is "
    "usable. Keep a photo when it shows what the question asks for, even when it looks healthy or part of it is bare "
    "or background. Drop it only when it clearly is not usable: something the question says to leave out, a "
    "screenshot, diagram or document, so blurred that nothing can be made out, or almost none of what the question "
    "asks for in it. When unsure, keep it. First say in a few words what the photo shows, then decide.")
# Added to GPT's instructions when the use case has no green check ("plant_check": false): GPT itself says which tiles
# have nothing to check, so people can skip them.
EMPTY_TILE_LINE = ("Also say whether this tile has anything to check: set nothing_to_check to true when it shows none "
                   "of what these instructions are about, only background, and then report no findings.")
CHECK_SCHEMA = {"type": "object", "additionalProperties": False, "required": ["note", "keep"],
                "properties": {"note": {"type": "string"}, "keep": {"type": "boolean"}}}


def log(msg):
    print(f"[{datetime.now():%Y-%m-%d %H:%M:%S}] {msg}", flush=True)


def utc_now():
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


# ---------------------------------------------------------------- storage

def open_container(sas_file):
    """The ai-training container: with a SAS URL (PC test) or the job's managed identity (Azure)."""
    from azure.storage.blob import ContainerClient
    sas = ""
    if sas_file:                       # the first line that looks like a SAS URL; never printed
        with open(sas_file, encoding="utf-8-sig", errors="replace") as fh:
            sas = next((line.strip() for line in fh
                        if line.strip().startswith("https://") and "sig=" in line), "")
        if not sas:
            sys.exit(f"{sas_file} has no line holding a Blob SAS URL (https://...?...sig=...)")
    sas = sas or os.environ.get("AI_TRAINING_SAS", "").strip()
    if sas:
        if not sas.startswith("https://") or "?" not in sas:
            sys.exit("the SAS must be the container's Blob SAS URL: https://<account>.blob.core.windows.net/<container>?sv=...")
        return ContainerClient.from_container_url(sas)
    url = os.environ.get("STORAGE_ACCOUNT_URL", "").strip()
    if not url:
        sys.exit("no storage: set STORAGE_ACCOUNT_URL (Azure, managed identity) or AI_TRAINING_SAS / --sas-file (PC)")
    from azure.identity import DefaultAzureCredential
    return ContainerClient(url, os.environ.get("CONTAINER", "ai-training"), credential=DefaultAzureCredential())


class Output:
    """Where results go: the container, or a local folder (--local-out) for a test that writes nothing to blob. Photos
    are always read from the container, so a --local-out filter run can't feed a label run."""

    def __init__(self, cc, local):
        self.cc, self.local = cc, local

    def _path(self, name):
        return os.path.join(self.local, *name.split("/"))

    def exists(self, name):
        return os.path.exists(self._path(name)) if self.local else self.cc.get_blob_client(name).exists()

    def put_file(self, name, path, content_type):
        if self.local:
            os.makedirs(os.path.dirname(self._path(name)), exist_ok=True)
            shutil.copyfile(path, self._path(name))
            return
        from azure.storage.blob import ContentSettings
        with open(path, "rb") as fh:
            self.cc.upload_blob(name, fh, overwrite=True, content_settings=ContentSettings(content_type=content_type))

    def put_json(self, name, obj):
        data = json.dumps(obj, indent=1, ensure_ascii=False).encode("utf-8")
        if self.local:
            os.makedirs(os.path.dirname(self._path(name)), exist_ok=True)
            with open(self._path(name), "wb") as fh:
                fh.write(data)
            return
        from azure.storage.blob import ContentSettings
        self.cc.upload_blob(name, data, overwrite=True,
                            content_settings=ContentSettings(content_type="application/json; charset=utf-8"))

    def get_json(self, name):
        if self.local:
            with open(self._path(name), encoding="utf-8") as fh:
                return json.load(fh)
        return json.loads(self.cc.download_blob(name).readall().decode("utf-8"))

    def get_file(self, name, dest):
        if self.local:
            shutil.copyfile(self._path(name), dest)
            return
        with open(dest, "wb") as fh:
            self.cc.download_blob(name).readinto(fh)


def subfolders(cc, prefix):
    """Folder names right under prefix (walk_blobs returns a folder as a name ending in "/")."""
    return [p.name[len(prefix):-1] for p in cc.walk_blobs(name_starts_with=prefix, delimiter="/")
            if p.name.endswith("/")]


def photos_in(cc, prefix):
    names = [b.name for b in cc.walk_blobs(name_starts_with=prefix, delimiter="/")
             if not b.name.endswith("/") and b.name.lower().endswith(PHOTO_EXT)]
    return sorted(names, key=str.lower)


def find_batches(cc, only_use_case, only_batch):
    """(use case folder, batch folder) for every raw/<use case>/<batch>/, filtered."""
    for uc in subfolders(cc, "raw/"):
        if only_use_case and uc.upper() != only_use_case.upper():
            continue
        for batch in subfolders(cc, f"raw/{uc}/"):
            if not only_batch or batch == only_batch:
                yield uc, batch


# ---------------------------------------------------------------- settings

def load_settings(cc, use_case):
    """(settings, where from): config/<USE_CASE>.json in the container, else the built-in prompts\\<USE_CASE>.json;
    (None, None) when the use case has neither. "instructions" may be a list of lines (easier to edit in the
    portal); it is joined with newlines, so the same text gives the same prompt either way."""
    name = f"{CONFIG_DIR}/{use_case}.json"
    if cc.get_blob_client(name).exists():
        try:
            settings, source = json.loads(cc.download_blob(name).readall().decode("utf-8-sig")), name
        except ValueError as ex:
            sys.exit(f"{name} is not valid JSON - fix it in the portal and run again ({ex})")
    else:
        path = os.path.join(lc.PROMPTS, use_case + ".json")
        if not os.path.exists(path):
            return None, None
        with open(path, encoding="utf-8") as fh:
            settings, source = json.load(fh), f"built-in prompts/{use_case}.json"
    if isinstance(settings.get("instructions"), list):
        settings["instructions"] = "\n".join(settings["instructions"])
    return settings, source


def class_list(settings, use_case):
    """[(code, name, colour)]: "classes" in the settings, else the use case's seed."""
    if settings and settings.get("classes"):
        return [(c["code"], c.get("name") or c["code"], c.get("colour") or "#FFFFFF") for c in settings["classes"]]
    return lc.SEED_CLASSES.get(use_case, [])


def pre_label_mode(settings):
    """"gpt" or "none" ("pre_label", default gpt), as label_common.pre_label_mode; None without settings."""
    if settings is None:
        return None
    mode = str(settings.get("pre_label", "gpt")).strip().lower()
    return mode if mode in ("gpt", "none") else "gpt"


def check_question(settings):
    """The use case's photo check question, "" when it has none (then there is no filter run)."""
    return str((settings or {}).get("photo_check") or "").strip()


def whole_photos(settings):
    """True when the use case keeps each photo whole ("cut": "whole"); tiles otherwise (the default)."""
    return str((settings or {}).get("cut") or "").strip().lower() == "whole"


def plant_check_on(settings):
    """The green check ("plant_check", default true); false only when the settings say so."""
    value = (settings or {}).get("plant_check", True)
    return not (value is False or str(value).strip().lower() in ("false", "0", "no"))


def check_instructions(settings):
    """The photo check's fixed part for a use case: the crop wording with the green check (CHILLI, PADDY), else the one
    for any subject."""
    return CHECK_INSTRUCTIONS_CROP if plant_check_on(settings) else CHECK_INSTRUCTIONS


# ---------------------------------------------------------------- GPT

def gpt_setup(use_case, deployment, settings, classes):
    """The same ai settings label_import builds, from the use case's settings and the key from the job."""
    codes = [c for c, _, _ in classes]
    if not (settings and codes):
        sys.exit(f"use case {use_case} needs GPT but has no prompt or no class list "
                 f"(config/{use_case}.json, prompts\\{use_case}.json, label_common.SEED_CLASSES)")
    instructions, user_text = settings["instructions"], settings["user_text"]
    schema_name = settings.get("schema_name", "inspect_tile")
    endpoint = os.environ.get("AOAI_ENDPOINT", "").strip().rstrip("/")
    key = os.environ.get("AOAI_KEY", "").strip()
    if not (endpoint and key):
        try:
            endpoint, key = lc.credentials(deployment)          # office PC only: SV_MF_OPENAI through sqlcmd
        except Exception:
            sys.exit(f"use case {use_case} needs GPT: set AOAI_ENDPOINT and AOAI_KEY")
    empty_tiles = not plant_check_on(settings)                  # no green check: GPT says which tiles are empty
    if empty_tiles:
        instructions = instructions.rstrip() + "\n\n" + EMPTY_TILE_LINE
    ai = {"endpoint": endpoint, "key": key, "deployment": deployment, "instructions": instructions,
          "user_text": user_text, "schema_name": schema_name, "schema": lc.build_schema(codes, with_empty=empty_tiles),
          "codes": set(codes)}
    ai["box_min"], ai["box_max"] = float(settings.get("box_min", 25)), float(settings.get("box_max", 450))
    # reference photos stay in the job (prompts\<USE_CASE>_examples); the settings only switch them on
    ai["examples"] = lc.load_examples(use_case, codes, force=True) if settings.get("examples") else ("", [])
    ai["prompt_sha1"] = hashlib.sha1(json.dumps(
        [instructions, user_text, ai["schema"], ai["box_min"], ai["box_max"],
         [hashlib.sha1(x).hexdigest() for _, x in ai["examples"][1]]], sort_keys=True).encode("utf-8")).hexdigest()
    return ai


def ai_setup(use_case, deployment, settings, classes):
    """What a label run asks the AIs with. GPT alone without zoom (no "ais" in the settings): gpt_setup, so the run is
    exactly as before. Otherwise (tiling_job/10) every AI of "ais", in order, each with its own wording
    (lc.ai_wording), answer shape and zoom, for label_import.prelabel_ais. The prompt and its empty-tile line are made as
    gpt_setup makes them. GPT's key (and reference photos) only when GPT is one of the AIs; OpenRouter's key
    (OPENROUTER_API_KEY) when any other is - without it the run stops, rather than quietly asking fewer AIs."""
    ais = lc.ais_of(settings)
    if lc.gpt_alone(ais):
        return gpt_setup(use_case, deployment, settings, classes)
    codes = [c for c, _, _ in classes]
    if not (settings and codes):
        sys.exit(f"use case {use_case} needs AI boxes but has no prompt or no class list "
                 f"(config/{use_case}.json, prompts\\{use_case}.json, label_common.SEED_CLASSES)")
    models = [a["model"] for a in ais]
    names = [lc.AI_MODELS[a["model"]]["name"] + (" (zoom)" if a["zoom"] else "") for a in ais]
    instructions, user_text = settings["instructions"], settings["user_text"]
    with_empty = not plant_check_on(settings)                   # no green check: the AIs say which tiles are empty
    if with_empty:
        instructions = instructions.rstrip() + "\n\n" + EMPTY_TILE_LINE
    setup = {"multi": True, "ais": [], "codes": set(codes), "user_text": user_text, "with_empty": with_empty,
             "schema_name": settings.get("schema_name", "inspect_tile"), "deployment": deployment,
             "box_min": float(settings.get("box_min", 25)), "box_max": float(settings.get("box_max", 450)),
             "endpoint": "", "key": "", "examples": ("", []), "openrouter_key": "", "label": " + ".join(names)}
    if "gpt" in models:
        g = gpt_setup(use_case, deployment, settings, classes)  # GPT's key and reference photos, as for GPT alone
        setup.update(endpoint=g["endpoint"], key=g["key"], examples=g["examples"])
    if any(lc.AI_MODELS[m]["kind"] == "openrouter" for m in models):
        key = os.environ.get("OPENROUTER_API_KEY", "").strip()
        if not key:
            sys.exit(f"use case {use_case} asks {', '.join(names)}: set OPENROUTER_API_KEY "
                     f"(the job's secret openrouter-key, PHOTO_JOB.md)")
        setup["openrouter_key"] = key
    for a in ais:
        spec = lc.AI_MODELS[a["model"]]
        schema = (lc.build_schema(codes, with_empty=with_empty) if spec["kind"] == "azure"
                  else lc.ai_schema(codes, spec["coords"], with_empty=with_empty))
        setup["ais"].append({"model": a["model"], "zoom": a["zoom"], "schema": schema,
                             "instructions": lc.ai_wording(instructions, a["model"]),
                             "instructions_zoom": lc.ai_wording(instructions, a["model"], zoom=True)})
    # labels.json's pre_label.model, which MecWise keeps in TRN_LABEL.AI_MODEL (100 characters)
    setup["model_text"] = " + ".join((deployment if a["model"] == "gpt" else a["model"].split("/")[-1])
                                     + (":zoom" if a["zoom"] else "") for a in ais)[:100]
    setup["prompt_sha1"] = hashlib.sha1(json.dumps(
        [[[a["model"], a["zoom"], a["instructions"], a["instructions_zoom"], a["schema"]] for a in setup["ais"]],
         user_text, setup["box_min"], setup["box_max"], lc.MAX_AI_BOXES,
         [hashlib.sha1(x).hexdigest() for _, x in setup["examples"][1]]], sort_keys=True).encode("utf-8")).hexdigest()
    return setup


def check_setup(use_case, deployment, settings):
    """The photo check for a use case: its "photo_check" question and GPT's key, or None - no question, no check.
    A question without a key to ask it with stops the run (the photos would otherwise go through unchecked)."""
    question = check_question(settings)
    if not question:
        return None
    endpoint = os.environ.get("AOAI_ENDPOINT", "").strip().rstrip("/")
    key = os.environ.get("AOAI_KEY", "").strip()
    if not (endpoint and key):
        try:
            endpoint, key = lc.credentials(deployment)          # office PC only: SV_MF_OPENAI through sqlcmd
        except Exception:
            sys.exit(f"use case {use_case} checks its photos with GPT: set AOAI_ENDPOINT and AOAI_KEY")
    return {"question": question, "endpoint": endpoint, "key": key, "deployment": deployment,
            "instructions": check_instructions(settings)}


def check_photo(check, img):
    """(keep, note, tokens in, tokens out): GPT looks at a small copy of the photo. Any failure keeps the photo - one
    junk photo to label is better than a good one lost."""
    small = img.convert("RGB")
    small.thumbnail((CHECK_SIDE, CHECK_SIDE), Image.LANCZOS)
    buf = io.BytesIO()
    small.save(buf, "JPEG", quality=85)
    try:
        answer, ti, to = lc.ask(check["endpoint"], check["key"], check["deployment"], buf.getvalue(), check["instructions"],
                                CHECK_SCHEMA, f"Question: {check['question']}\nKeep or drop this photo?",
                                schema_name="photo_check")
    except Exception as ex:
        return True, f"the check failed, so it was kept ({str(ex)[:200]})", 0, 0
    keep = answer.get("keep")
    note = str(answer.get("note") or "").strip()[:300]
    if not isinstance(keep, bool):
        return True, f"no clear answer, so it was kept ({note})", ti, to
    return keep, note, ti, to


# ---------------------------------------------------------------- pictures

def font(size):
    for face in ("arial.ttf", "DejaVuSans.ttf"):           # Windows has Arial; the Linux job has DejaVu
        try:
            return ImageFont.truetype(face, size)
        except OSError:
            pass
    return ImageFont.load_default()


def open_small(path, side):
    """The photo upright and at most side px, decoded at a reduced JPEG scale: a 48 MP shot is never opened at full
    size, which keeps the filter run quick and small."""
    img = Image.open(path)
    img.draft("RGB", (side, side))
    img = ImageOps.exif_transpose(img).convert("RGB")
    img.thumbnail((side, side), Image.LANCZOS)
    return img


def make_preview(img, labels, path, colours):
    """The whole photo with every box drawn in its class colour ({code: "#RRGGBB"}), and the counts on a bar at the
    top. Only for people to look at: training and the MecWise import never read it."""
    view = img.copy()
    view.thumbnail((PREVIEW_MAX_SIDE, PREVIEW_MAX_SIDE))
    s = view.width / labels["photo"]["width"]
    d = ImageDraw.Draw(view)
    counts = collections.Counter()
    for t in labels["tiles"]:
        for b in t["boxes"]:
            x1, y1, x2, y2 = b["box"]
            d.rectangle([(t["x"] + x1 * t["w"] / 1000) * s, (t["y"] + y1 * t["h"] / 1000) * s,
                         (t["x"] + x2 * t["w"] / 1000) * s, (t["y"] + y2 * t["h"] / 1000) * s],
                        outline=colours.get(b["cls"], "#FFFFFF"), width=3)
            counts[b["cls"]] += 1
    f = font(28)
    d.rectangle([0, 0, view.width, 46], fill=(0, 0, 0))
    x = 12
    for text, colour in [(f"{labels['use_case']}  {labels['photo']['file']}  {sum(counts.values())} boxes", "white")] + \
            [(f"{code} {n}", colours.get(code, "#FFFFFF")) for code, n in counts.most_common()]:
        d.text((x, 8), text, fill=colour, font=f)
        x += d.textlength(text, font=f) + 28
    view.save(path, quality=85)


def short(text, n):
    return text if len(text) <= n else text[:n // 2 - 1] + "..." + text[-(n // 2 - 2):]


def make_sheet(title, entries, path):
    """One overview picture for the user's check: a thumbnail per photo with its name under it, framed red (dropped,
    with GPT's reason under it) or green (kept). Only for people to look at; nothing reads it."""
    rows = (len(entries) + SHEET_COLS - 1) // SHEET_COLS
    sheet = Image.new("RGB", (SHEET_COLS * (SHEET_TW + SHEET_PAD) + SHEET_PAD,
                              SHEET_TOP + rows * (SHEET_TH + SHEET_CAP + SHEET_PAD) + SHEET_PAD), "white")
    d = ImageDraw.Draw(sheet)
    d.rectangle([0, 0, sheet.width, SHEET_TOP - 12], fill=(0, 0, 0))
    d.text((12, 9), title, fill="white", font=font(26))
    name_font, note_font = font(17), font(13)
    for i, e in enumerate(entries):
        x = SHEET_PAD + (i % SHEET_COLS) * (SHEET_TW + SHEET_PAD)
        y = SHEET_TOP + (i // SHEET_COLS) * (SHEET_TH + SHEET_CAP + SHEET_PAD)
        t = e["thumb"]
        sheet.paste(t, (x + (SHEET_TW - t.width) // 2, y + (SHEET_TH - t.height) // 2))
        colour = (40, 160, 70) if e["keep"] else (210, 40, 40)
        d.rectangle([x - 4, y - 4, x + SHEET_TW + 3, y + SHEET_TH + 3], outline=colour, width=3 if e["keep"] else 7)
        d.text((x, y + SHEET_TH + 6), short(os.path.splitext(e["file"])[0], 34), fill="black", font=name_font)
        if not e["keep"]:
            d.text((x, y + SHEET_TH + 28), "\n".join(textwrap.wrap(e["note"], 46)[:3]), fill=(80, 80, 80),
                   font=note_font)
    sheet.save(path, quality=85)


def backfill_previews(cc, out, only_use_case, only_batch):
    """--previews: add _preview.jpg to finished photos that have none (photos done before previews existed).
    Nothing else is touched and GPT is not asked again."""
    made = 0
    for uc in subfolders(cc, "ailabelled/"):
        if only_use_case and uc.upper() != only_use_case.upper():
            continue
        colours = {code: colour for code, _, colour in class_list(load_settings(cc, uc.upper())[0], uc.upper())}
        for batch in subfolders(cc, f"ailabelled/{uc}/"):
            if only_batch and batch != only_batch:
                continue
            for stem in subfolders(cc, f"ailabelled/{uc}/{batch}/"):
                folder = f"ailabelled/{uc}/{batch}/{stem}"
                if not out.exists(f"{folder}/labels.json") or out.exists(f"{folder}/{PREVIEW_FILE}"):
                    continue
                labels = out.get_json(f"{folder}/labels.json")
                with tempfile.TemporaryDirectory() as tmp:
                    photo = os.path.join(tmp, "photo.jpg")
                    out.get_file(f"{folder}/{labels['photo']['file']}", photo)
                    preview = os.path.join(tmp, PREVIEW_FILE)
                    make_preview(Image.open(photo).convert("RGB"), labels, preview, colours)
                    out.put_file(f"{folder}/{PREVIEW_FILE}", preview, "image/jpeg")
                made += 1
                log(f"  preview added: {folder}/{PREVIEW_FILE}")
    log(f"{made} preview(s) added")


# ---------------------------------------------------------------- the filter run

def filter_photo(cc, out, blob_name, dest, check):
    """One raw photo through the photo check. A keeper is copied as it is to <dest>/<its file name>; either way its
    small picture goes to <dest>/_review/thumbs/<stem>.jpg (for MecWise's cards) and GPT's answer to
    <dest>/_review/notes/<stem>.json, written last, so a rerun skips the photo. Returns that note, with the photo's
    thumbnail for the overview pictures ("thumb"; None when the note is from an earlier run)."""
    file = blob_name.rsplit("/", 1)[-1]
    stem = os.path.splitext(li.safe_name(file))[0]
    marker = f"{dest}/{REVIEW_DIR}/{NOTES_DIR}/{stem}.json"
    if out.exists(marker):
        return dict(out.get_json(marker), thumb=None, earlier=True)
    with tempfile.TemporaryDirectory() as tmp:
        src = os.path.join(tmp, "source.jpg")
        with open(src, "wb") as fh:
            cc.download_blob(blob_name).readinto(fh)
        try:
            small = open_small(src, CHECK_SIDE)
        except Exception as ex:                                 # not a photo at all: unusable, nothing to ask GPT
            small, keep, note, ti, to = None, False, f"the file can't be opened as a photo ({str(ex)[:200]})", 0, 0
        else:
            keep, note, ti, to = check_photo(check, small)
        if keep:
            out.put_file(f"{dest}/{file}", src, "image/jpeg")          # byte for byte: the label run gets the original
    if small is None:
        small = placeholder()
    small.thumbnail((SHEET_TW, SHEET_TH), Image.LANCZOS)
    put_picture(out, f"{dest}/{REVIEW_DIR}/{THUMBS_DIR}/{stem}.jpg", small)    # before the note, which ends the photo
    rec = {"format": "mecwise-filter-note/1", "job": JOB, "file": file, "source": blob_name, "keep": keep, "note": note,
           "model": check["deployment"], "cost_usd": round((ti * lc.PRICE_IN + to * lc.PRICE_OUT) / 1e6, 4),
           "at": utc_now()}
    out.put_json(marker, rec)
    return dict(rec, thumb=small, earlier=False)


def placeholder():
    return Image.new("RGB", (SHEET_TW, SHEET_TH), (200, 200, 200))


def put_picture(out, name, img, quality=80):
    with tempfile.TemporaryDirectory() as tmp:
        path = os.path.join(tmp, "picture.jpg")
        img.save(path, quality=quality)
        out.put_file(name, path, "image/jpeg")


def thumb_of(cc, blob_name):
    """A photo's thumbnail for the overview pictures, from its raw copy (for photos checked in an earlier run); a grey
    box when it can't be read."""
    try:
        with tempfile.TemporaryDirectory() as tmp:
            src = os.path.join(tmp, "source.jpg")
            with open(src, "wb") as fh:
                cc.download_blob(blob_name).readinto(fh)
            img = open_small(src, max(SHEET_TW, SHEET_TH))
    except Exception:
        return placeholder()
    img.thumbnail((SHEET_TW, SHEET_TH), Image.LANCZOS)
    return img


def write_sheets(cc, out, review, use_case, batch, results):
    """The overview pictures in _review/: dropped_01.jpg ... first, then kept_01.jpg ..., 60 photos each. Returns their
    names (as filter.json lists them)."""
    names, per = [], SHEET_COLS * SHEET_ROWS
    with tempfile.TemporaryDirectory() as tmp:
        for kind, group in (("dropped", [r for r in results if not r["keep"]]), ("kept", [r for r in results if r["keep"]])):
            pages = [group[i:i + per] for i in range(0, len(group), per)]
            for p, page in enumerate(pages, 1):
                for e in page:
                    if e.get("thumb") is None:
                        e["thumb"] = thumb_of(cc, e["source"])
                name = f"{kind}_{p:02d}.jpg"
                path = os.path.join(tmp, name)
                make_sheet(f"{use_case} / {batch}: {kind} by GPT - {len(group)} of {len(results)} photos"
                           + (f" (picture {p} of {len(pages)})" if len(pages) > 1 else ""), page, path)
                out.put_file(f"{review}/{name}", path, "image/jpeg")
                names.append(f"{REVIEW_DIR}/{name}")
    return names


class OrderError(Exception):
    """An order that can't be run as asked; its message goes to the order's status for MecWise to show."""


def skip(order, text, why):
    """A batch there is nothing to do for: logged (text) and passed over on a run by hand; for an order, an OrderError
    saying why in MecWise's words."""
    if order:
        raise OrderError(why)
    log(text)
    return True


def filter_batch(cc, out, uc_folder, batch, a, progress=None, order=False):
    """The filter run for one batch: GPT's photo check on every raw photo, the keepers copied to filterimages/, the
    overview pictures, then _review/filter.json. False when a photo failed (the next run retries it).
    progress(done, total, file, cost so far) after each photo; order=True: nothing to do is an OrderError."""
    use_case = uc_folder.upper()
    dest = f"{FILTER_DIR}/{uc_folder}/{batch}"
    review = f"{dest}/{REVIEW_DIR}"
    if out.exists(f"{review}/{FILTER_FILE}"):
        return skip(order, f"{uc_folder}/{batch}: already filtered, skipped", "the batch is already filtered")
    if out.exists(f"ailabelled/{uc_folder}/{batch}/_done.json"):
        return skip(order, f"{uc_folder}/{batch}: already labelled, nothing to filter", "the batch is already labelled")
    settings, source = load_settings(cc, use_case)
    check = check_setup(use_case, a.deployment, settings)
    if not check:
        return skip(order, f"{uc_folder}/{batch}: {use_case} has no photo check, so no filter run - the label run reads "
                           f"raw/ itself", f"{use_case} has the photo filter off")
    photos = photos_in(cc, f"raw/{uc_folder}/{batch}/")
    if a.limit and not order:
        photos = photos[:a.limit]
    if not photos:
        return skip(order, f"{uc_folder}/{batch}: no .jpg photos, skipped", "the batch has no .jpg photos")
    log(f"{uc_folder}/{batch}: checking {len(photos)} photo(s) with {check['deployment']} (settings: {source}): "
        f"{check['question']}")

    results, failures = [], 0
    with ThreadPoolExecutor(max_workers=max(1, a.check_workers)) as pool:
        jobs = [pool.submit(filter_photo, cc, out, b, dest, check) for b in photos]
        for n, (blob_name, job) in enumerate(zip(photos, jobs), 1):
            try:
                r = job.result()
            except Exception as ex:
                failures += 1
                log(f"  [{n}/{len(photos)}] {blob_name}: FAILED - {str(ex)[:300]}")
                continue
            results.append(r)
            log(f"  [{n}/{len(photos)}] {r['file']}: " + ("kept" if r["keep"] else "DROPPED")
                + (" in an earlier run" if r["earlier"] else "") + f" - {r['note']}")
            if progress:
                progress(n, len(photos), r["file"], round(sum(x.get("cost_usd", 0) for x in results), 4))

    if failures:
        log(f"{uc_folder}/{batch}: {failures} photo(s) failed - not marked filtered; run the filter job again to retry them")
        return False
    if a.limit and not order:
        log(f"{uc_folder}/{batch}: --limit test, so not marked filtered")
        return True
    kept = [r for r in results if r["keep"]]
    dropped = [r for r in results if not r["keep"]]
    pictures = write_sheets(cc, out, review, use_case, batch, results)
    cost = round(sum(r.get("cost_usd", 0) for r in results), 4)
    out.put_json(f"{review}/{FILTER_FILE}", {
        "format": "mecwise-filter/1", "job": JOB, "finished": utc_now(), "use_case": use_case, "batch": batch,
        "question": check["question"], "model": check["deployment"],
        "kept": [{"file": r["file"], "note": r["note"]} for r in kept],
        "dropped": [{"file": r["file"], "note": r["note"]} for r in dropped],
        "pictures": pictures, "cost_usd": cost})
    log(f"{uc_folder}/{batch}: filtered - {len(kept)} kept, {len(dropped)} dropped (${cost:.2f}). Check the pictures in "
        f"{review}/, fix any mistake in {dest}/, then run the label job (tiling-job).")
    return True


# ---------------------------------------------------------------- the label run: one photo, one batch

def do_photo(cc, out, blob_name, base_dir, use_case, batch, ai, workers, colours, max_width=0, plant_check=True, whole=False):
    """Tiles (and boxes) for one photo. Returns its labels, or None when labels.json was already there.
    plant_check False: no green check - every tile goes to GPT, and the ones it says have nothing to check are NO_PLANTS.
    whole: the photo is one tile, all of it (max_width is then WHOLE_WIDTH)."""
    name = li.safe_name(blob_name.rsplit("/", 1)[-1])
    stem = os.path.splitext(name)[0]
    folder = f"{base_dir}/{stem}"
    if out.exists(f"{folder}/labels.json"):
        return None
    with tempfile.TemporaryDirectory() as tmp:
        src = os.path.join(tmp, "source.jpg")
        with open(src, "wb") as fh:
            cc.download_blob(blob_name).readinto(fh)
        img, upright = li.open_upright(src)
        resized_from = None
        if max_width and img.width > max_width:                # e.g. the H30T's 7328 px shots -> 3664, like its 12 MP ones
            resized_from = list(img.size)
            img = img.resize((max_width, round(img.height * max_width / img.width)), Image.LANCZOS)
            upright = False                                     # saved re-encoded below, as a rotated photo is
        W, H = img.size
        photo = os.path.join(tmp, name)
        if upright:
            shutil.copyfile(src, photo)                         # byte-for-byte, as label_import copies it
        else:
            img.save(photo, quality=95)
        tiles_dir = os.path.join(tmp, "tiles")
        os.makedirs(tiles_dir)
        tiles, cols, rows = li.cut_tiles(img, tiles_dir, whole)
        if not plant_check:
            for t in tiles:
                t["plants"] = True
        ti = to = failed = 0
        usage = None                                            # several AIs (tiling_job/10): each one's tokens and cost
        if ai and ai.get("multi"):
            usage = li.prelabel_ais(tiles, tiles_dir, ai, workers)
            ti, to = sum(u["tokens_in"] for u in usage.values()), sum(u["tokens_out"] for u in usage.values())
            failed = sum(1 for t in tiles if t["failed"])
        elif ai:
            ti, to, failed = li.prelabel(tiles, tiles_dir, ai, workers)

        cost = (round(sum(u["cost"] for u in usage.values()), 4) if usage is not None
                else round((ti * lc.PRICE_IN + to * lc.PRICE_OUT) / 1e6, 4))
        pre_label = {"mode": "gpt" if ai else "none",
                     "model": (ai["model_text"] if usage is not None else ai["deployment"]) if ai else "",
                     "prompt_sha1": ai["prompt_sha1"] if ai else "", "tokens_in": ti, "tokens_out": to,
                     "cost_usd": cost, "failed_tiles": failed}
        if usage is not None:
            pre_label["ais"] = [{"model": a["model"], "zoom": a["zoom"], "tokens_in": usage[a["model"]]["tokens_in"],
                                 "tokens_out": usage[a["model"]]["tokens_out"], "cost_usd": round(usage[a["model"]]["cost"], 4),
                                 "failed_tiles": usage[a["model"]]["failed"]} for a in ai["ais"]]
        labels = {
            "format": "mecwise-tiles/1", "job": JOB, "created": utc_now(),
            "use_case": use_case, "batch": batch, "source": blob_name,
            "photo": {"file": name, "width": W, "height": H, "re_encoded": not upright, "resized_from": resized_from},
            "split": li.data_split(name),
            "grid": {"cols": cols, "rows": rows, "tile": W if whole else lc.TILE_SIZE, "overlap": 0 if whole else lc.OVERLAP,
                     "min_plant": lc.MIN_PLANT, "plant_check": plant_check, "cut": "whole" if whole else "tiles"},
            "pre_label": pre_label,
            "preview": PREVIEW_FILE,
            "tiles": [dict({"no": t["no"], "row": t["row"], "col": t["col"], "x": t["x"], "y": t["y"], "w": t["w"],
                            "h": t["h"], "file": f"tiles/{t['file']}",
                            "status": "TO_DO" if t["plants"] and not t.get("empty") else "NO_PLANTS",
                            "ai_failed": t["failed"]},
                           **({"ai_failed_models": t["failed_models"]} if t.get("failed_models") else {}),
                           boxes=t["boxes"]) for t in tiles],
        }
        preview = os.path.join(tmp, PREVIEW_FILE)
        make_preview(img, labels, preview, colours)

        files = ([(f"{folder}/{name}", photo), (f"{folder}/{PREVIEW_FILE}", preview)]
                 + [(f"{folder}/tiles/{t['file']}", os.path.join(tiles_dir, t["file"])) for t in tiles])
        with ThreadPoolExecutor(max_workers=8) as pool:
            list(pool.map(lambda f: out.put_file(f[0], f[1], "image/jpeg"), files))
        out.put_json(f"{folder}/labels.json", labels)           # last: its presence means "this photo is done"
    return labels


def photo_summary(labels):
    tiles = labels["tiles"]
    return {"file": labels["photo"]["file"], "folder": os.path.splitext(labels["photo"]["file"])[0],
            "split": labels["split"], "tiles": len(tiles),
            "plant_tiles": sum(1 for t in tiles if t["status"] != "NO_PLANTS"),
            "boxes": sum(len(t["boxes"]) for t in tiles), "ai_failed_tiles": labels["pre_label"]["failed_tiles"],
            "cost_usd": labels["pre_label"]["cost_usd"]}


def review_summary(filtered, files, source_dir, put_back=frozenset(), taken_out=frozenset()):
    """_done.json's "filter": what the filter run decided and what the user changed afterwards - in MecWise's check
    (put_back / taken_out, check.json) or by hand in filterimages/ - the record of how often GPT's check is wrong."""
    gpt_kept = {k["file"] for k in filtered.get("kept", [])}
    gpt_dropped = {d["file"] for d in filtered.get("dropped", [])}
    here = set(files)
    return {"from": source_dir, "question": filtered.get("question", ""), "model": filtered.get("model", ""),
            "gpt_kept": len(gpt_kept), "gpt_dropped": len(gpt_dropped),
            "put_back": sorted((here | set(put_back)) & gpt_dropped, key=str.lower),       # a photo GPT dropped, labelled
            "taken_out": sorted((gpt_kept - here) | (gpt_kept & set(taken_out)), key=str.lower),   # a keeper, not
            "added": sorted(here - gpt_kept - gpt_dropped, key=str.lower),
            "cost_usd": filtered.get("cost_usd", 0)}


def read_check(cc, uc_folder, batch):
    """MecWise's "Your check" of a batch (_review/check.json): ({files put back}, {files taken out}). Both empty when
    there is none, or when it can't be read - then the photos in filterimages/ are the ones to label, as before."""
    name = f"{FILTER_DIR}/{uc_folder}/{batch}/{REVIEW_DIR}/{CHECK_FILE}"
    try:
        if not cc.get_blob_client(name).exists():
            return set(), set()
        doc = json.loads(cc.download_blob(name).readall().decode("utf-8-sig"))
    except Exception as ex:
        log(f"  {name} can't be read, so it is left out ({str(ex)[:150]})")
        return set(), set()
    files = lambda key: {f.strip() for f in (doc.get(key) or []) if isinstance(f, str) and f.strip()}
    return files("put_back"), files("taken_out")


def photos_to_label(cc, out, uc_folder, batch, settings):
    """What a label run of the batch works from: {"todo": {file: the blob to read it from} (None while a batch with a
    photo check isn't filtered yet), "filtered" (filter.json, or None without a photo check), "source_dir",
    "put_back", "taken_out", "here" (the photos in source_dir)}. With a photo check the photos to label are the ones in
    filterimages/ plus those MecWise's check put back (read from raw/), less those it took out; without one, the photos
    in raw/."""
    raw_dir = f"raw/{uc_folder}/{batch}/"
    put_back, taken_out = read_check(cc, uc_folder, batch)
    plan = {"todo": None, "filtered": None, "source_dir": raw_dir, "put_back": put_back, "taken_out": taken_out, "here": []}
    if not check_question(settings):
        here = {p.rsplit("/", 1)[-1]: p for p in photos_in(cc, raw_dir)}
        plan.update(todo={f: b for f, b in here.items() if f not in taken_out}, here=list(here))
        return plan
    review_file = f"{FILTER_DIR}/{uc_folder}/{batch}/{REVIEW_DIR}/{FILTER_FILE}"
    if not out.exists(review_file):
        return plan
    source_dir = f"{FILTER_DIR}/{uc_folder}/{batch}/"
    here = {p.rsplit("/", 1)[-1]: p for p in photos_in(cc, source_dir)}
    todo = dict(here)
    raw = {p.rsplit("/", 1)[-1]: p for p in photos_in(cc, raw_dir)}
    for f in put_back:
        if f not in todo and f in raw:
            todo[f] = raw[f]
    for f in taken_out:
        todo.pop(f, None)
    plan.update(todo=todo, filtered=out.get_json(review_file), source_dir=source_dir, here=list(here))
    return plan


def labels_name(base_dir, file):
    return f"{base_dir}/{os.path.splitext(li.safe_name(file))[0]}/labels.json"


def do_batch(cc, out, uc_folder, batch, a, only=None, pre_label=None, progress=None, order=False):
    """The label run for one batch: its photos to label (photos_to_label), then _done.json once every one of them has
    its labels.json. False when a photo failed (the next run retries it). A use case with a photo check takes its
    photos from filterimages/ (and raw/ for those put back), and only once the batch is filtered.
    only: label just these files (a MecWise order: the run's share of the batch); pre_label: "gpt" / "none" for this
    run; progress(done, total, file, cost so far) after each photo; order=True: nothing to do is an OrderError."""
    use_case = uc_folder.upper()
    base_dir = f"ailabelled/{uc_folder}/{batch}"
    if out.exists(f"{base_dir}/_done.json"):
        return skip(order, f"{uc_folder}/{batch}: already done, skipped", "every photo of the batch is already labelled")
    settings, source = load_settings(cc, use_case)
    plan = photos_to_label(cc, out, uc_folder, batch, settings)
    todo = plan["todo"]
    if todo is None:
        return skip(order, f"{uc_folder}/{batch}: not filtered yet - run the filter job (filter-job) first, check its "
                           f"pictures, then this job again", "the batch is not filtered yet")
    names = sorted(todo, key=str.lower)
    if only is not None:
        unknown = sorted(set(only) - set(todo), key=str.lower)
        if unknown:
            raise OrderError("not photos to label in this batch: " + ", ".join(unknown[:5])
                             + (f" and {len(unknown) - 5} more" if len(unknown) > 5 else ""))
        wanted = set(only)
        names = [f for f in names if f in wanted]
    elif a.limit:
        names = names[:a.limit]
    if not names:
        return skip(order, f"{uc_folder}/{batch}: no .jpg photos to label in {plan['source_dir']}, skipped",
                    "there are no photos to label")
    photos = [todo[f] for f in names]
    classes = class_list(settings, use_case)
    mode = pre_label or a.pre_label or pre_label_mode(settings) or "none"
    ai = ai_setup(use_case, a.deployment, settings, classes) if mode == "gpt" else None
    multi = bool(ai and ai.get("multi"))
    log(f"{uc_folder}/{batch}: {len(photos)} photo(s) of the {len(todo)} to label, from {plan['source_dir']}, "
        f"pre-labels: {mode}"
        + (f" ({ai['label'] if multi else ai['deployment']}, classes {', '.join(c for c, _, _ in classes)}; "
           f"settings: {source})" if ai else ""))
    review = (review_summary(plan["filtered"], plan["here"], plan["source_dir"], plan["put_back"], plan["taken_out"])
              if plan["filtered"] else None)
    if review:
        log(f"  after the filter run: {len(review['put_back'])} photo(s) put back, {len(review['taken_out'])} taken out, "
            f"{len(review['added'])} added")
    colours = {code: colour for code, _, colour in classes}
    whole = whole_photos(settings)
    max_width = WHOLE_WIDTH if whole else (int(settings.get("max_width") or 0) if settings else 0)
    if whole:
        log(f"  each photo stays whole: one tile, shrunk to {WHOLE_WIDTH} px wide when wider")
    elif max_width:
        log(f"  photos wider than {max_width} px are shrunk to it before tiling")
    plant_check = plant_check_on(settings)
    if not plant_check:
        log("  no green check: every tile goes to GPT" + (", which marks the ones with nothing to check" if ai else ""))

    failures, spent = 0, 0.0
    for n, blob_name in enumerate(photos, 1):
        try:
            labels = do_photo(cc, out, blob_name, base_dir, use_case, batch, ai, a.ai_workers if multi else a.workers,
                              colours, max_width, plant_check, whole)
        except Exception as ex:
            failures += 1
            log(f"  [{n}/{len(photos)}] {blob_name}: FAILED - {str(ex)[:300]}")
            continue
        if labels is None:
            log(f"  [{n}/{len(photos)}] {blob_name}: done in an earlier run")
        else:
            s = photo_summary(labels)
            spent += s["cost_usd"]
            log(f"  [{n}/{len(photos)}] {s['file']}: {s['tiles']} tiles ({s['plant_tiles']} with plants), "
                f"{s['boxes']} boxes" + (f", {s['ai_failed_tiles']} tile(s) " + ("an AI" if multi else "GPT") + " failed"
                                         if s["ai_failed_tiles"] else "")
                + (f", ${s['cost_usd']:.2f}" if ai else ""))
        if progress:
            progress(n, len(photos), blob_name.rsplit("/", 1)[-1], round(spent, 4))

    if failures:
        log(f"{uc_folder}/{batch}: {failures} photo(s) failed - not marked done; run the job again to retry them")
        return False
    if a.limit and only is None:
        log(f"{uc_folder}/{batch}: --limit test, so not marked done")
        return True
    left = [f for f in todo if not out.exists(labels_name(base_dir, f))]
    if left:
        log(f"{uc_folder}/{batch}: {len(todo) - len(left)} of {len(todo)} photo(s) labelled, {len(left)} still to label - "
            f"not marked done yet")
        return True
    every = [out.get_json(labels_name(base_dir, f)) for f in sorted(todo, key=str.lower)]
    summaries = [photo_summary(labels) for labels in every]
    modes = {labels["pre_label"]["mode"] for labels in every}       # runs with GPT's boxes and tiles-only runs can mix
    out.put_json(f"{base_dir}/_done.json", {
        "format": "mecwise-batch/1", "job": JOB, "finished": utc_now(), "use_case": use_case, "batch": batch,
        "pre_label": modes.pop() if len(modes) == 1 else "mixed", "photos": summaries, "filter": review,
        "totals": {"photos": len(summaries), "tiles": sum(s["tiles"] for s in summaries),
                   "boxes": sum(s["boxes"] for s in summaries),
                   "cost_usd": round(sum(s["cost_usd"] for s in summaries), 2)}})
    log(f"{uc_folder}/{batch}: done - {len(summaries)} photo(s) ready to import")
    return True


def list_batches(cc, out, only_use_case, only_batch):
    for uc, batch in find_batches(cc, only_use_case, only_batch):
        n = len(photos_in(cc, f"raw/{uc}/{batch}/"))
        settings, source = load_settings(cc, uc.upper())
        checked = bool(check_question(settings))
        if out.exists(f"ailabelled/{uc}/{batch}/_done.json"):
            state = "done"
        elif checked and not out.exists(f"{FILTER_DIR}/{uc}/{batch}/{REVIEW_DIR}/{FILTER_FILE}"):
            state = "NEW - the filter run would process it"
        else:
            plan = photos_to_label(cc, out, uc, batch, settings)
            todo = len(plan["todo"])
            labelled = sum(1 for f in plan["todo"] if out.exists(labels_name(f"ailabelled/{uc}/{batch}", f)))
            if labelled:
                state = f"PARTLY LABELLED - {labelled} of {todo}; the label run would do the rest"
            elif checked:
                state = f"FILTERED - to check, then the label run would process it ({todo} to label)"
            else:
                state = f"NEW - the label run would process it ({todo} to label)"
            if plan["put_back"] or plan["taken_out"]:
                state += f" [MecWise's check: {len(plan['put_back'])} put back, {len(plan['taken_out'])} taken out]"
        log(f"{uc}/{batch}: {n} photo(s), {state}, pre-labels: {pre_label_mode(settings) or 'none'}, photo check: "
            + ("on" if checked else "off") + (f" (settings: {source})" if source else ""))


# ---------------------------------------------------------------- MecWise's orders (the photo job, 23 Oct 2026)

def take_doorbell():
    """The photo-orders queue (QUEUE_NAME): every message off it - they only say "there is an order" - so they don't
    start the job again. How many; 0 without a queue (the PC, or the job started by hand)."""
    queue = os.environ.get("QUEUE_NAME", "").strip()
    storage = os.environ.get("STORAGE_ACCOUNT_URL", "").strip()
    if not (queue and storage):
        return 0
    import xml.etree.ElementTree as ET
    from urllib.parse import quote

    import requests
    from azure.identity import DefaultAzureCredential
    base = os.environ.get("QUEUE_ACCOUNT_URL", "").strip().rstrip("/") or storage.replace(".blob.", ".queue.").rstrip("/")
    url, cred = f"{base}/{queue}", DefaultAzureCredential()

    def headers():
        return {"Authorization": "Bearer " + cred.get_token("https://storage.azure.com/.default").token,
                "x-ms-version": "2021-08-06",
                "x-ms-date": datetime.now(timezone.utc).strftime("%a, %d %b %Y %H:%M:%S GMT")}

    taken = 0
    for _ in range(10):                                         # 32 at a time; a handful at most in practice
        r = requests.get(f"{url}/messages?numofmessages=32&visibilitytimeout=120", headers=headers(), timeout=60)
        if r.status_code == 403:
            sys.exit(f"the job may not read the doorbell queue {queue}: it needs the 'Storage Queue Data Contributor' "
                     f"role on it (see the setup steps)")
        if r.status_code != 200:
            sys.exit(f"reading the doorbell queue {queue}: HTTP {r.status_code} {r.text[:200]}")
        msgs = [(m.findtext("MessageId"), m.findtext("PopReceipt")) for m in ET.fromstring(r.content).iter("QueueMessage")]
        if not msgs:
            break
        for mid, pop in msgs:
            d = requests.delete(f"{url}/messages/{quote(mid or '', safe='')}?popreceipt={quote(pop or '', safe='')}",
                                headers=headers(), timeout=60)
            if d.status_code in (204, 404):
                taken += 1
    return taken


def waiting_orders(cc):
    """The orders waiting in orders/photos/ (not its status/ folder), oldest first by the time in their names."""
    names = [b.name for b in cc.walk_blobs(name_starts_with=ORDERS_DIR, delimiter="/")
             if not b.name.endswith("/") and b.name.lower().endswith(".json")]

    def made(name):
        stamp = name.rsplit("/", 1)[-1][:-5].rsplit("_", 1)[-1]
        return stamp if stamp.isdigit() else "9" * 14

    return sorted(names, key=lambda n: (made(n), n))


def take_order(cc, name):
    """Reads and deletes an order under a lease, so two runs never take the same one: the order ({} when it isn't
    JSON), or None when another run has it."""
    from azure.core.exceptions import HttpResponseError
    bc = cc.get_blob_client(name)
    try:
        lease = bc.acquire_lease(lease_duration=60)
        raw = bc.download_blob(lease=lease).readall()
        bc.delete_blob(lease=lease)
    except HttpResponseError:
        return None
    try:
        doc = json.loads(raw.decode("utf-8-sig"))
    except ValueError:
        return {}
    return doc if isinstance(doc, dict) else {}


def check_order(cc, order):
    """(step, use case folder, batch, photos, pre_label) of an order, or OrderError saying what is wrong with it."""
    if order.get("format") != ORDER_FORMAT:
        raise OrderError("it isn't a photo order from MecWise")
    step = str(order.get("step") or "").strip().lower()
    if step not in ("filter", "label"):
        raise OrderError(f"it asks for an unknown step ({step or 'none'})")
    folder = str(order.get("use_case_folder") or order.get("use_case") or "").strip()
    batch = str(order.get("batch") or "").strip()
    if not folder or not batch or any(c in folder + batch for c in "/\\") or folder.startswith(".") or batch.startswith("."):
        raise OrderError("its use case or batch is missing or not valid")
    found = {u.lower(): u for u in subfolders(cc, "raw/")}.get(folder.lower())
    if not found or batch not in subfolders(cc, f"raw/{found}/"):
        raise OrderError(f"raw/{folder}/{batch}/ isn't in the cloud")
    photos, pre = None, None
    if step == "label":
        photos = list(dict.fromkeys(p.strip() for p in (order.get("photos") or []) if isinstance(p, str) and p.strip()))
        if not photos:
            raise OrderError("it names no photos to label")
        if len(photos) > MAX_ORDER_PHOTOS:
            raise OrderError(f"it names {len(photos)} photos, and one run labels at most {MAX_ORDER_PHOTOS}")
        pre = str(order.get("pre_label") or "").strip().lower() or None
        if pre not in (None, "gpt", "none"):
            raise OrderError(f"its pre_label ({pre}) is neither gpt nor none")
    return step, found, batch, photos, pre


class Status:
    """orders/photos/status/<order file>: how the job is getting on with an order, for MecWise to show. Written at the
    start, after each photo and at the end; a status that can't be written never stops the run."""

    def __init__(self, out, order_name, step, use_case, batch):
        self.out, self.name = out, STATUS_DIR + order_name.rsplit("/", 1)[-1]
        self.doc = {"format": STATUS_FORMAT, "job": JOB, "order": order_name, "step": step, "use_case": use_case,
                    "batch": batch, "state": "running", "total": 0, "done": 0, "current": "", "kept": None,
                    "dropped": None, "cost_usd": 0.0, "message": "", "started": utc_now(), "updated": utc_now()}

    def save(self, **changes):
        self.doc.update(changes, updated=utc_now())
        try:
            self.out.put_json(self.name, self.doc)
        except Exception as ex:
            log(f"  the status file {self.name} couldn't be written ({str(ex)[:150]})")


def run_orders(cc, out, a):
    """--orders (the photo job, started by MecWise's doorbell): the doorbell's messages off the queue, then each order
    waiting in orders/photos/, oldest first - one batch each, as asked. False when an order failed."""
    taken = take_doorbell()
    if taken:
        log(f"{taken} doorbell message(s) taken off the queue")
    names = waiting_orders(cc)
    if not names:
        log("no orders waiting - nothing to do")
    ok = True
    for name in names:
        order = take_order(cc, name)
        if order is None:
            log(f"{name}: another run has it, skipped")
            continue
        status = Status(out, name, str(order.get("step") or ""), str(order.get("use_case") or "").upper(),
                        str(order.get("batch") or ""))
        try:
            step, folder, batch, photos, pre = check_order(cc, order)
            status.doc.update(step=step, use_case=folder.upper(), batch=batch)
            status.save()
            log(f"{name}: {step} {folder}/{batch}"
                + (f", {len(photos)} photo(s), pre-labels {pre or 'as the settings say'}" if photos else "")
                + f" (asked by {order.get('by') or '?'} at {order.get('at') or '?'})")

            def follow(done, total, current, cost):
                status.save(done=done, total=total, current=current, cost_usd=cost)

            if step == "filter":
                done = filter_batch(cc, out, folder, batch, a, progress=follow, order=True)
                if done:
                    f = out.get_json(f"{FILTER_DIR}/{folder}/{batch}/{REVIEW_DIR}/{FILTER_FILE}")
                    kept, dropped = len(f.get("kept", [])), len(f.get("dropped", []))
                    status.save(state="finished", current="", kept=kept, dropped=dropped,
                                cost_usd=f.get("cost_usd", status.doc["cost_usd"]),
                                message=f"{kept} kept, {dropped} left out.")
            else:
                done = do_batch(cc, out, folder, batch, a, only=photos, pre_label=pre, progress=follow, order=True)
                if done:
                    status.save(state="finished", current="", message=f"{status.doc['done']} photo(s) labelled.")
            if not done:
                status.save(state="failed", current="",
                            message="Some photos failed. Press the button again to retry them; the ones done are kept.")
                ok = False
        except OrderError as ex:
            status.save(state="failed", current="", message=f"Not done: {ex}.")
            log(f"{name}: not done - {ex}")
            ok = False
        except Exception as ex:
            status.save(state="failed", current="", message=f"The run stopped: {str(ex)[:300]}")
            log(f"{name}: FAILED - {str(ex)[:300]}")
            ok = False
    return ok


def main():
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--sas-file", help="text file holding the container's Blob SAS URL (PC test)")
    ap.add_argument("--filter", action="store_true", default=os.environ.get("STEP", "").strip().lower() == "filter",
                    help="the filter run: check the raw photos and copy the keepers to filterimages/ (the filter job "
                         "sets STEP=filter)")
    ap.add_argument("--orders", action="store_true", default=os.environ.get("STEP", "").strip().lower() == "orders",
                    help="the photo job: run the orders MecWise left in orders/photos/ (the photo job sets STEP=orders)")
    ap.add_argument("--use-case", default=os.environ.get("USE_CASE", ""), help="only this use case folder")
    ap.add_argument("--batch", default=os.environ.get("BATCH", ""), help="only this batch folder")
    ap.add_argument("--limit", type=int, default=0, help="test: at most N photos per batch, never marked done")
    ap.add_argument("--local-out", help="test: write the results to this folder instead of the container")
    ap.add_argument("--pre-label", choices=["gpt", "none"], help="override the use case's setting")
    ap.add_argument("--deployment", default=os.environ.get("AOAI_DEPLOYMENT", lc.DEFAULT_DEPLOYMENT))
    ap.add_argument("--workers", type=int, default=8, help="GPT calls at once (label run)")
    ap.add_argument("--ai-workers", type=int, default=32,
                    help="AI calls at once when several AIs label (label run, tiling_job/10): a zoomed AI's call takes "
                         "about 20 s, so with three AIs (9 calls a tile) 32 at a time is roughly 5 minutes a PADDY photo")
    ap.add_argument("--check-workers", type=int, default=4, help="photos checked at once (filter run)")
    ap.add_argument("--list", action="store_true", help="only show the batches and what each run would do")
    ap.add_argument("--previews", action="store_true",
                    help="only add _preview.jpg to finished photos that have none (no tiling, no GPT)")
    a = ap.parse_args()

    cc = open_container(a.sas_file)
    out = Output(cc, a.local_out)
    log(f"{JOB} starting" + ("" if a.list or a.previews else " MecWise's orders" if a.orders
                              else " the filter run" if a.filter else " the label run")
        + (f", results to {a.local_out}" if a.local_out else ""))
    if a.orders:
        ok = run_orders(cc, out, a)
        log("finished" + ("" if ok else " with failures"))
        return 0 if ok else 1
    if a.list:
        list_batches(cc, out, a.use_case, a.batch)
        return 0
    if a.previews:
        backfill_previews(cc, out, a.use_case, a.batch)
        return 0
    found = list(find_batches(cc, a.use_case, a.batch))
    if not found:
        log("no batch folders under raw/ - nothing to do")
        return 0
    ok = True
    for uc, batch in found:
        ok = (filter_batch(cc, out, uc, batch, a) if a.filter else do_batch(cc, out, uc, batch, a)) and ok
    log("finished" + ("" if ok else " with failures"))
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())

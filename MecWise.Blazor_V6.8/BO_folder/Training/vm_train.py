"""The VM half of the training job: check the GPU, train, and report progress to the cloud as it goes.

Runs on the GPU VM (vm-gpu-t4), started by the cloud job train-job (train_job/train_job.py) through a Windows scheduled
task, as SYSTEM. It can also be run by hand over Remote Desktop:

    C:\\train\\venv\\Scripts\\python.exe C:\\train\\vm_train.py --use-case PADDY --version 4 --check-only

One run can train several models, one after another (30 Nov 2026): --models rfdetr-medium,rfdetr-large. Steps 1-2
are done for each model in turn. Before each one, also: is there time? A model whose estimate (--estimates, minutes)
would take it past --finish-by (the robot sends 18:50 local, before the VM's 7 pm shutdown) is not started - "skip,
never cut" - and the later ones are still checked, as a shorter one may fit. One model failing never stops the next.

What it does:
  1. GPU check, the rules agreed on 16 Oct 2026:
       - 8 GB or more free: train, touch nothing
       - only Ollama on the GPU and nobody logged in to the VM: clear Ollama's model (it reloads itself on the next
         request), then train
       - anything else (another program, or a person on the VM): wait, check again every 5 minutes, and give up after
         30 minutes with the reason. Nothing that isn't Ollama is ever stopped: it may be someone's work.
       - nvidia-smi failing (the driver error of 5 Oct): stop and say so, instead of training on the CPU
  2. runs train_rfdetr.py (the same folder) for the use case, dataset version and model, its output going to a log file
     per model; the model goes to models/<USE_CASE>/v<N>/<model id>/. D-FINE M (phase 2, 7 Dec 2026) is trained by
     train_dfine.py instead, in D-FINE's own Python (C:\\train\\venv_dfine, made by setup_dfine.ps1); a VM without it
     fails that model only, with the reason, and the others still train
  3. every minute, writes models/<USE_CASE>/v<N>/status.json in the ai-training container: per model (its "models"
     entry) the stage, the epoch, time so far and left, the scores per epoch (from RF-DETR's metrics.csv) and the last
     lines of its log; the model being trained is also shown at the top level, as before
  4. per model at the end: "finished" with its scores, or "failed" / "not_run" with the reason, and its full log next
     to it (<model id>/training.log). The run: "finished" when a model finished (its result = the best one's), else
     "failed" when one failed, else "gave_up"

--check-only first tidies the work folder, as every run does (older run folders, downloads and temp files: a finished
run's model is already in the cloud), then does step 1 and says what it would do, and whether D-FINE M is set up
(its own check). Nothing is trained, cleared from the GPU or sent. The key (Blob SAS URL) comes from
C:\\train\\key.txt, as for train_rfdetr.py; it is never printed.
"""
import argparse
import csv
import io
import json
import ntpath
import os
import re
import shutil
import subprocess
import sys
import time
import urllib.request
from datetime import datetime, timedelta, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
DEFAULT_SAS_FILE = r"C:\train\key.txt"
OLLAMA_URL = "http://127.0.0.1:11434"
# GPU programs that belong to Ollama. Only these are ever cleared, because Ollama loads its model again by itself.
OLLAMA_PROGRAMS = {"ollama.exe", "ollama", "llama-server.exe", "llama-server", "ollama_llama_server.exe"}
# Of those, the model runners: stopping one only unloads its model. The Ollama service (ollama.exe serve) is never
# stopped; an ollama.exe counts as a runner only when its command line says "runner".
OLLAMA_RUNNERS = {"llama-server.exe", "llama-server", "ollama_llama_server.exe"}
TERMINAL = {"finished", "failed", "gave_up"}
# /2 = several models per run (30 Nov 2026). The robot (train_job.py) looks for this text in the VM's copy of this file
# before it starts a run: an older copy would write a status MecWise can't follow.
STATUS_FORMAT = "mecwise-train-status/2"
# The models a run can train (CONTRACT.md, 30 Nov 2026): id -> (name, size, default estimate in whole minutes:
# training + scoring + uploading, trainer). The robot has the same table. Trainer "rfdetr" = train_rfdetr.py --variant
# <size> in this Python; "dfine" = train_dfine.py in D-FINE's own Python (phase 2, 7 Dec 2026).
MODELS = {"rfdetr-nano": ("RF-DETR Nano", "nano", 20, "rfdetr"), "rfdetr-small": ("RF-DETR Small", "small", 25, "rfdetr"),
          "rfdetr-medium": ("RF-DETR Medium", "medium", 35, "rfdetr"),
          "rfdetr-large": ("RF-DETR Large", "large", 65, "rfdetr"),
          "dfine-m": ("D-FINE M", "m", 45, "dfine")}
DFINE_PYTHON = HERE / "venv_dfine" / "Scripts" / "python.exe"      # setup_dfine.ps1 makes it
MAX_MODELS = 6
MODEL_STAGES = {"waiting", "preparing", "training", "scoring", "uploading", "finished", "failed", "not_run"}
MODEL_DONE = {"finished", "failed", "not_run"}
# a model's fields that are also the run's own (top level) while it is the one being worked on, for older readers
MIRROR = ("stage", "message", "epoch", "epochs", "history", "log_tail", "eta_minutes")
NOT_IN_TIME = "Not trained: it would have ended after the VM switches off at 7 pm."
MAX_EVENTS = 40
TAIL_LINES = 30
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
SAS_IN_TEXT = re.compile(r"(sig=)[^&\s\"']+", re.IGNORECASE)


LOG_FILE = None     # set in main(): as a scheduled task there is no window, so the helper's own lines go here too


def log(msg):
    line = f"[{datetime.now():%H:%M:%S}] {msg}"
    print(line, flush=True)
    if LOG_FILE:
        try:
            with open(LOG_FILE, "a", encoding="utf-8") as f:
                f.write(line + "\n")
        except OSError:
            pass


def hide_key(text):
    return SAS_IN_TEXT.sub(lambda m: m.group(1) + "***", str(text))


def utc_iso(dt=None):
    return (dt or datetime.now(timezone.utc)).strftime("%Y-%m-%dT%H:%M:%SZ")


def gb(mb):
    return f"{mb / 1024:.1f} GB"


# ---------------------------------------------------------------- status in the cloud

class BlobSink:
    """status.json in the ai-training container."""

    def __init__(self, cc, name):
        self.cc, self.name = cc, name

    def read(self):
        try:
            return json.loads(self.cc.get_blob_client(self.name).download_blob().readall())
        except Exception:
            return None

    def write(self, doc):
        from azure.storage.blob import ContentSettings
        self.cc.get_blob_client(self.name).upload_blob(
            json.dumps(doc, indent=1).encode("utf-8"), overwrite=True,
            content_settings=ContentSettings(content_type="application/json"))


class FileSink:
    """status.json as a local file (tests, and --dataset runs that never touch the cloud)."""

    def __init__(self, path):
        self.path = Path(path)

    def read(self):
        try:
            return json.loads(self.path.read_text(encoding="utf-8"))
        except Exception:
            return None

    def write(self, doc):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        tmp = self.path.with_suffix(".tmp")
        tmp.write_text(json.dumps(doc, indent=1), encoding="utf-8")
        os.replace(tmp, self.path)


class Status:
    """The run's status.json. Keeps what the cloud job already wrote (the order, who asked, the VM) and adds to it.
    A failed write is logged and skipped: a network blip must never stop a training."""

    def __init__(self, sink, base):
        self.sink = sink
        self.doc = sink.read() or {}
        for k, v in base.items():
            if isinstance(v, dict) and isinstance(self.doc.get(k), dict):
                self.doc[k] = {**v, **self.doc[k]}          # the job's order (run name...) wins over the defaults
            else:
                self.doc.setdefault(k, v)
        self.doc.setdefault("events", [])

    def event(self, text):
        log(text)
        self.doc["events"] = (self.doc.get("events") or [])[-(MAX_EVENTS - 1):] + [{"at": utc_iso(), "text": text}]

    def set(self, **fields):
        self.doc.update(fields)
        self.doc["updated"] = utc_iso()
        try:
            self.sink.write(self.doc)
        except Exception as ex:
            log(f"(could not write the status: {hide_key(ex)[:200]})")


def new_model(model_id, est_minutes, epochs):
    """A model's entry in status.json's "models", before its turn."""
    return {"id": model_id, "name": MODELS[model_id][0], "stage": "waiting", "message": "Waiting for its turn",
            "error": None, "epoch": 0, "epochs": epochs, "history": [], "eta_minutes": None, "est_minutes": est_minutes,
            "started": None, "finished": None, "elapsed_minutes": 0, "result": None, "log_tail": []}


class ModelStatus:
    """One model's entry in status.json's "models" (30 Nov 2026). What is set here goes into that entry; while it is
    the model being worked on, its stage, message, epoch(s), history, log tail and time left are also the run's own (the
    top level, so older readers keep working), the message naming the model: "RF-DETR Large (model 2 of 2): Epoch 5 of
    up to 100 ...". The top level's elapsed_minutes stays the whole run's. It has Status's set() and event(), so the GPU
    check and watch_training() write through it as they write the run's status."""

    def __init__(self, status, k, run_started, clock=time.monotonic):
        self.status, self.k, self.run_started, self.clock = status, k, run_started, clock
        m, n = self.entry, len(status.doc["models"])
        self.label = m["name"] if n == 1 else f"{m['name']} (model {k + 1} of {n})"

    @property
    def entry(self):
        return self.status.doc["models"][self.k]

    def event(self, text):
        self.status.event(f"{self.label}: {text}")

    def set(self, **fields):
        m = self.entry
        for key, value in fields.items():
            if key == "stage" and value not in MODEL_STAGES:
                continue            # checking_gpu / waiting_gpu are the run's own stages: the model is getting ready
            m[key] = value
        top = {key: fields[key] for key in MIRROR if key in fields}
        if top.get("stage") in MODEL_DONE:
            # a model's end is never the run's: the robot stops following (and turns the VM off) once the top level
            # says finished / failed, while the next model may still be to come. finish_run() writes the run's end.
            del top["stage"]
        if "message" in fields:
            top["message"] = f"{self.label}: {fields['message']}"
        self.status.set(current=self.k, elapsed_minutes=minutes(self.clock() - self.run_started), **top)

    def begin(self):
        """Its turn: the model is getting ready, and the top level shows it from now on (not the previous one's epochs
        and log)."""
        m = self.entry
        self.set(stage="preparing", message="Getting ready", epoch=m["epoch"], epochs=m["epochs"],
                 history=m["history"], log_tail=m["log_tail"], eta_minutes=None)

    def end(self, stage, message, error=None, now=None, **fields):
        """finished / failed / not_run, with the reason. A model that never started keeps started and finished null."""
        self.event(message)
        if self.entry.get("started"):
            fields["finished"] = utc_iso(now)
        self.set(stage=stage, message=message, error=error, eta_minutes=None, **fields)


# ---------------------------------------------------------------- what is on the VM

class GpuDriverError(Exception):
    pass


def run_cmd(args, timeout=60):
    """(exit code, output) of a command; (-1, why) when it can't be run at all."""
    try:
        p = subprocess.run(args, capture_output=True, text=True, timeout=timeout, creationflags=NO_WINDOW,
                           encoding="utf-8", errors="replace")
        return p.returncode, (p.stdout or "") + (p.stderr or "")
    except FileNotFoundError:
        return -1, f"{args[0]} not found"
    except subprocess.TimeoutExpired:
        return -1, f"{args[0]} did not answer within {timeout} s"


def parse_gpu_memory(text):
    """'15360, 11800, 3560' (total, used, free in MiB) -> dict; GpuDriverError when it isn't that."""
    for line in text.splitlines():
        parts = [p.strip() for p in line.split(",")]
        if len(parts) == 3 and all(p.isdigit() for p in parts):
            return {"total": int(parts[0]), "used": int(parts[1]), "free": int(parts[2])}
    first = next((l.strip() for l in text.splitlines() if l.strip()), "no answer")
    raise GpuDriverError(first[:200])


def parse_gpu_apps(text):
    """nvidia-smi --query-compute-apps lines 'pid, name, MiB' -> [{pid, name, mb}]; the name without its folder."""
    apps = []
    for line in text.splitlines():
        m = re.match(r"^\s*(\d+)\s*,\s*(.*?)\s*,\s*(\d+|\[N/A\]|N/A)\s*$", line)
        if m:
            apps.append({"pid": int(m.group(1)), "name": ntpath.basename(m.group(2)) or m.group(2),
                         "mb": int(m.group(3)) if m.group(3).isdigit() else 0})
    return apps


def parse_quser(code, text):
    """Who is logged in (quser), as [{user, state}]; [] for nobody; None when it can't be told - then the VM counts as
    in use, so nothing is cleared and the VM is not stopped."""
    if "no user exists" in text.lower():
        return []
    if code != 0:
        return None
    people = []
    for line in text.splitlines():
        tokens = line.strip().lstrip(">").split()
        if not tokens or tokens[0].upper() == "USERNAME":       # the header, wherever it is
            continue
        state = next((t for t in tokens[1:] if t.lower() in ("active", "disc", "conn", "listen", "down", "idle")), "?")
        people.append({"user": tokens[0], "state": state})
    return people


def is_ollama(app):
    return app["name"].lower() in OLLAMA_PROGRAMS


class Vm:
    """The few things the GPU check asks the VM. Tests replace it."""

    def __init__(self, ollama_url=OLLAMA_URL):
        self.ollama_url = ollama_url

    def gpu_memory(self):
        code, out = run_cmd(["nvidia-smi", "--query-gpu=memory.total,memory.used,memory.free",
                             "--format=csv,noheader,nounits"])
        if code != 0:
            raise GpuDriverError((out.strip().splitlines() or ["nvidia-smi failed"])[0][:200])
        return parse_gpu_memory(out)

    def gpu_apps(self):
        code, out = run_cmd(["nvidia-smi", "--query-compute-apps=pid,process_name,used_memory",
                             "--format=csv,noheader,nounits"])
        return parse_gpu_apps(out) if code == 0 else []

    def people(self):
        return parse_quser(*run_cmd(["quser"]))

    def command_line(self, pid):
        code, out = run_cmd(["powershell", "-NoProfile", "-Command",
                             f"(Get-CimInstance Win32_Process -Filter 'ProcessId={int(pid)}').CommandLine"])
        return out.strip() if code == 0 else ""

    def ollama_unload(self):
        """Asks Ollama to drop every loaded model (keep_alive 0). Returns the names, or [] when Ollama doesn't answer."""
        try:
            with urllib.request.urlopen(f"{self.ollama_url}/api/ps", timeout=10) as r:
                models = [m.get("name") or m.get("model") for m in json.load(r).get("models", [])]
        except Exception:
            return []
        done = []
        for name in filter(None, models):
            req = urllib.request.Request(f"{self.ollama_url}/api/generate", method="POST",
                                         data=json.dumps({"model": name, "keep_alive": 0}).encode("utf-8"),
                                         headers={"Content-Type": "application/json"})
            try:
                urllib.request.urlopen(req, timeout=60).read()
                done.append(name)
            except Exception:
                pass
        return done

    def stop_process(self, pid):
        return run_cmd(["taskkill", "/PID", str(int(pid)), "/F"])[0] == 0


# ---------------------------------------------------------------- 1. the GPU check

def describe(apps, people, mem):
    using = "; ".join(f"{a['name']}{' (Ollama)' if is_ollama(a) else ''} is using {gb(a['mb'])}" for a in apps)
    if not using:
        using = f"{gb(mem['used'])} of the GPU is in use, but no program is listed"
    if people is None:
        return using + "; can't tell who is logged in to the VM, so Ollama is left alone"
    if people:
        names = ", ".join(f"{p['user']} ({'disconnected' if p['state'].lower() == 'disc' else p['state'].lower()})"
                          for p in people)
        return using + f"; someone is logged in to the VM ({names}), so Ollama is left alone"
    return using


def check_once(vm, need_mb, status, act=True, sleep=time.sleep):
    """One look at the GPU. ('go', text) when training can start; ('wait', why) otherwise. act=False only says what it
    would do. GpuDriverError when nvidia-smi doesn't work."""
    mem = vm.gpu_memory()
    if mem["free"] >= need_mb:
        return "go", f"GPU has {gb(mem['free'])} free of {gb(mem['total'])}"
    apps, people = vm.gpu_apps(), vm.people()
    ollama = [a for a in apps if is_ollama(a)]
    others = [a for a in apps if not is_ollama(a)]
    if ollama and not others and people == []:
        if not act:
            return "go", (f"GPU has only {gb(mem['free'])} free; Ollama holds the rest and nobody is logged in, "
                          f"so a real run would clear Ollama's model and train")
        names = vm.ollama_unload()
        status.event("Asked Ollama to clear its model from the GPU" + (f" ({', '.join(names)})" if names else ""))
        sleep(15)
        mem = vm.gpu_memory()
        if mem["free"] < need_mb:
            # what the user did by hand on 16 Oct: `ollama ps` listed nothing, yet llama-server.exe held 11.8 GB
            for a in vm.gpu_apps():
                name = a["name"].lower()
                runner = name in OLLAMA_RUNNERS or (name.startswith("ollama") and " runner" in vm.command_line(a["pid"]))
                if runner and vm.stop_process(a["pid"]):
                    status.event(f"Stopped Ollama's model runner {a['name']} (process {a['pid']}, {gb(a['mb'])})")
            sleep(10)
            mem = vm.gpu_memory()
        if mem["free"] >= need_mb:
            return "go", f"GPU has {gb(mem['free'])} free of {gb(mem['total'])} after clearing Ollama"
        apps, people = vm.gpu_apps(), vm.people()
    return "wait", describe(apps, people, mem)


def wait_for_gpu(vm, status, need_gb=8, wait_minutes=30, recheck_minutes=5, act=True, sleep=time.sleep,
                 clock=time.monotonic):
    """Checks the GPU until training can start: ("go", text); ("busy", what is using it) after wait_minutes (at once
    with act=False); ("driver", why) when nvidia-smi doesn't work. It writes only the waiting stages (checking_gpu,
    waiting_gpu): what a busy or broken GPU means for the run is the caller's to say (before a run's second model it
    must not end the run - 30 Nov 2026)."""
    need_mb, start = int(need_gb * 1024), clock()
    give_up_at = datetime.now() + timedelta(minutes=wait_minutes)
    while True:
        status.set(stage="checking_gpu", message="Checking the GPU")
        try:
            verdict, text = check_once(vm, need_mb, status, act, sleep)
        except GpuDriverError as ex:
            return "driver", (f"The GPU isn't working (nvidia-smi: {ex}). Restart the VM; if that doesn't help, its "
                              f"NVIDIA driver needs repairing.")
        if verdict == "go":
            status.event(text)
            return "go", text
        waited = (clock() - start) / 60
        if not act or waited + 1e-9 >= wait_minutes:
            return "busy", text
        msg = (f"Waiting for the GPU: {text}. Checking again every {recheck_minutes} min; "
               f"gives up at {give_up_at:%H:%M}.")
        status.event(msg)
        status.set(stage="waiting_gpu", message=msg)
        sleep(recheck_minutes * 60)


def gpu_gate(vm, status, need_gb=8, wait_minutes=30, recheck_minutes=5, act=True, sleep=time.sleep, clock=time.monotonic):
    """True when training can start. Otherwise the status says why (gave_up / failed) and it returns False.
    (--check-only's GPU check; a training run checks before each model with wait_for_gpu.)"""
    verdict, text = wait_for_gpu(vm, status, need_gb, wait_minutes, recheck_minutes, act, sleep, clock)
    if verdict == "go":
        return True
    if verdict == "driver":
        why = text + " Nothing was trained."
        status.event(why)
        status.set(stage="failed", message=why, error=why, finished=utc_iso())
        return False
    why = (f"Gave up after {wait_minutes} min: the GPU was still busy ({text}). Nothing was trained."
           if act else f"Would wait: {text}")
    status.event(why)
    if act:
        status.set(stage="gave_up", message=why, error=why, finished=utc_iso())
    return False


# ---------------------------------------------------------------- 2. + 3. train and report

STAGE_MARKS = [  # (text in train_rfdetr.py's log, stage, message) - later marks win
    ("downloading datasets/", "preparing", "Downloading the dataset"),
    ("downloading models/", "preparing", "Downloading the model to start from"),
    (": classes ", "preparing", "Checking the dataset"),
    ("training RF-DETR", "training", "Training"),
    ("training D-FINE", "training", "Training"),
    ("training done in", "scoring", "Scoring the new model on the test photos"),
    ("scoring on", "scoring", "Scoring the new model on the test photos"),
    ("uploading ", "uploading", "Saving the model to the cloud"),
]


def clean_lines(text):
    """Log text -> lines: progress bars rewrite their line with \\r, so only the last state of each line is kept."""
    lines = []
    for raw in text.replace("\r\n", "\n").split("\n"):
        line = raw.split("\r")[-1].rstrip() if "\r" in raw else raw.rstrip()
        if line.strip():
            lines.append(SAS_IN_TEXT.sub(r"\1***", line)[:300])
    return lines


def read_history(metrics_csv):
    """Per finished epoch (one with validation scores): epoch (1-based), train_loss, map50, ema_map50, precision,
    recall, f1. RF-DETR's metrics.csv has a row per logged step; a file caught half written is read as far as it goes."""
    try:
        text = Path(metrics_csv).read_text(encoding="utf-8", errors="replace")
    except OSError:
        return []
    by_epoch = {}
    cols = {"train/loss": "train_loss", "val/mAP_50": "map50", "val/ema_mAP_50": "ema_map50",
            "val/precision": "precision", "val/recall": "recall", "val/F1": "f1"}
    try:
        for row in csv.DictReader(io.StringIO(text)):
            try:
                e = int(float(row.get("epoch") or ""))
            except ValueError:
                continue
            d = by_epoch.setdefault(e, {"epoch": e + 1})
            for src, dst in cols.items():
                v = row.get(src)
                if v not in (None, ""):
                    try:
                        d[dst] = round(float(v), 4)
                    except ValueError:
                        pass
    except csv.Error:
        pass
    return [d for _, d in sorted(by_epoch.items()) if "map50" in d]


ERROR_LINE = re.compile(r"^[A-Za-z_][\w.]*(Error|Exception|Exit|Interrupt)\b")
PLAIN_ERRORS = [   # what the user sees for the usual crashes (16 Oct 2026: v6 died of a full C: drive at epoch 20)
    ("No space left on device", "The VM's drive is full, so the model could not be saved. Free some space on the VM "
                                "(C:\\train\\work holds old runs), then start the training again."),
    ("CUDA out of memory", "The GPU ran out of memory part way: another program (Ollama?) took it during the run. "
                           "Start the training again."),
    ("CUDA error", "The GPU failed part way. Restart the VM, then start the training again."),
]


def last_error(lines):
    """Why train_rfdetr.py stopped: the exception that ended it (not one raised while Python was already shutting
    down, which the log shows after "Exception ignored"), or its sys.exit text - the last plain line of the log."""
    ignored = [i for i, l in enumerate(lines) if l.strip().startswith("Exception ignored")]
    cut = ignored[0] if ignored else len(lines)
    for i in range(cut - 1, -1, -1):
        s = lines[i].strip()
        if ERROR_LINE.match(s):
            return s[:300]
    for line in reversed(lines[:cut] or lines):
        s = line.strip()
        if not s or "%|" in s or s.startswith(("Epoch ", "File ", "^", "~", "Traceback")):
            continue
        return re.sub(r"^\[\d\d:\d\d:\d\d\] ", "", s)[:300]
    return "the training stopped without saying why"


def plain_error(why):
    """The crash in the user's words, when it is one of the usual ones; otherwise as it was."""
    for mark, text in PLAIN_ERRORS:
        if mark.lower() in why.lower():
            return text
    return why


# ---------------------------------------------------------------- the VM's drive

MIN_FREE_GB = 4         # a run writes its checkpoints (several x 130 MB) and the dataset to --work


def disk_free_gb(path):
    try:
        return shutil.disk_usage(str(path)).free / 2**30
    except OSError:
        return None


def folder_mb(path):
    total = 0
    for p in Path(path).rglob("*"):
        try:
            if p.is_file():
                total += p.stat().st_size
        except OSError:
            pass
    return total / 2**20


def tidy_work(work):
    """Older runs' folders, earlier dataset downloads and the temp files go, so runs don't fill the VM's drive (a
    finished run's model is in the cloud; a crashed run's folder is of no use). The newest run folder stays, for a look.
    Returns [(what, MB)] of what was removed."""
    work = Path(work)
    removed = []
    runs = sorted([p for p in work.glob("run_*") if p.is_dir()], key=lambda p: p.stat().st_mtime)
    for p in runs[:-1]:
        mb = folder_mb(p)
        shutil.rmtree(p, ignore_errors=True)
        removed.append((p.name, mb))
    for folder in ("download", "tmp", "start"):
        d = work / folder
        if not d.is_dir():
            continue
        for p in d.iterdir():
            try:
                mb = folder_mb(p) if p.is_dir() else p.stat().st_size / 2**20
                if p.is_dir():
                    shutil.rmtree(p, ignore_errors=True)
                else:
                    p.unlink()
                removed.append((folder + "/" + p.name, mb))
            except OSError:
                pass
    return removed


def minutes(seconds):
    return int(round(seconds / 60))


def watch_training(proc, log_path, run_dir, status, max_epochs, interval=60, sleep=time.sleep, clock=time.monotonic):
    """Writes the status every `interval` seconds until train_rfdetr.py ends. Returns its exit code."""
    started = clock()
    train_started = None
    stage, message = "preparing", "Getting ready"
    offset = 0
    while True:
        code = proc.poll()
        # new log text since the last look: which stage it reached
        try:
            with open(log_path, "rb") as f:
                f.seek(offset)
                new = f.read().decode("utf-8", errors="replace")
                offset = f.tell()
                f.seek(max(0, offset - 65536))
                tail = clean_lines(f.read().decode("utf-8", errors="replace"))[-TAIL_LINES:]
        except OSError:
            new, tail = "", []
        for mark, st, msg in STAGE_MARKS:
            if mark in new:
                stage, message = st, msg
                if st == "training" and train_started is None:
                    train_started = clock()
        history = read_history(Path(run_dir) / "metrics.csv")
        done = len(history)
        fields = {"stage": stage, "message": message, "epochs": max_epochs, "epoch": done,
                  "elapsed_minutes": minutes(clock() - started), "history": history, "log_tail": tail}
        if stage == "training":
            fields["message"] = (f"Epoch {done + 1} of up to {max_epochs}" if done < max_epochs
                                 else f"Epoch {done} of {max_epochs}")
            if done and train_started is not None:
                per_epoch = (clock() - train_started) / done
                fields["eta_minutes"] = minutes(per_epoch * max(0, max_epochs - done))
                fields["message"] += (f" · {minutes(clock() - train_started)} min so far · at most about "
                                      f"{fields['eta_minutes']} min left (it stops early once it stops improving)")
        if code is not None:
            fields["log_tail"] = tail
            status.set(**fields)
            return code
        status.set(**fields)
        sleep(interval)


def num(x):
    """A score for JSON: rounded, and None for NaN (a class with no test boxes has no score)."""
    try:
        x = float(x)
    except (TypeError, ValueError):
        return None
    return None if x != x else round(x, 4)


def summary(report):
    s = report.get("score", {})
    b = s.get("best_point") or {}
    model = report.get("model") or {}
    per_class = {name: num(v.get("mAP50")) for name, v in (s.get("classes") or {}).items()}
    return {"map50": num(s.get("mAP50")), "map50_95": num(s.get("mAP50_95")),
            "found": b.get("found"), "of": b.get("of"), "wrong": b.get("wrong"), "per_class": per_class,
            "epochs_run": model.get("epochs_run"), "train_minutes": model.get("train_minutes"),
            "ms_per_tile": model.get("ms_per_tile")}


def finished_message(result):
    """A finished model's message, as since 16 Oct: Finished: mAP50 0.44 · finds 47 of 130 defects on the test
    photos, 79 wrong."""
    msg = "Finished: mAP50 " + (f"{result['map50']:.2f}" if result["map50"] is not None else "-")
    if result.get("of"):
        msg += f" · finds {result['found']} of {result['of']} defects on the test photos, {result['wrong']} wrong"
    return msg


def best_model(models):
    """The finished model with the highest mAP50 (the first of equals; one without a score counts lowest), or None."""
    done = [m for m in models if m.get("stage") == "finished"]
    score = lambda m: (m.get("result") or {}).get("map50")
    return max(done, key=lambda m: -1 if score(m) is None else score(m)) if done else None


# ---------------------------------------------------------------- main

def container(sas_file):
    sas = os.environ.get("AI_TRAINING_SAS", "").strip()
    if not sas and sas_file and os.path.isfile(sas_file):
        with open(sas_file, encoding="utf-8-sig", errors="replace") as fh:
            sas = next((line.strip() for line in fh if line.strip().startswith("https://") and "sig=" in line), "")
    if not sas:
        return None
    from azure.storage.blob import ContainerClient
    return ContainerClient.from_container_url(sas)


def parse_models(text):
    """--models rfdetr-medium,rfdetr-large -> the model ids, in training order; stops with the reason when they aren't
    1 to MAX_MODELS known models without repeats."""
    ids = [m.strip().lower() for m in str(text).split(",") if m.strip()]
    if not 1 <= len(ids) <= MAX_MODELS:
        sys.exit(f"--models {text}: from 1 to {MAX_MODELS} models, please")
    for m in ids:
        if m not in MODELS:
            sys.exit(f"--models: {m} is not a model this helper can train ({', '.join(MODELS)})")
    if len(set(ids)) < len(ids):
        sys.exit(f"--models {text}: a model is named twice")
    return ids


def parse_estimates(text, ids):
    """--estimates rfdetr-medium=35,rfdetr-large=60 -> {model id: whole minutes} for every model of the run (the usual
    time for one it doesn't name; one the run doesn't train is ignored)."""
    est = {m: MODELS[m][2] for m in ids}
    for part in filter(None, (p.strip() for p in str(text or "").split(","))):
        key, _, value = part.partition("=")
        key, value = key.strip().lower(), value.strip()
        if key not in MODELS or not value.isdigit() or not 1 <= int(value) <= 600:
            sys.exit(f"--estimates: {part} is not <model id>=<whole minutes from 1 to 600>")
        if key in est:
            est[key] = int(value)
    return est


def parse_utc(text):
    """--finish-by 2026-11-30T10:50:00Z -> that moment, in UTC."""
    try:
        return datetime.strptime(text.strip(), "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError:
        sys.exit(f"--finish-by {text}: expected a UTC time like 2026-11-30T10:50:00Z")


def fits(finish_by, est_minutes, now):
    """A model starts only when it would end by finish_by - "skip, never cut"; no finish_by = no time limit."""
    return finish_by is None or now + timedelta(minutes=est_minutes) <= finish_by


def start_trainer(cmd, log_path, env, cwd):
    """train_rfdetr.py, its output and errors going to log_path. The process's poll() is its exit code once it ends."""
    with open(log_path, "wb") as out:
        return subprocess.Popen(cmd, stdout=out, stderr=subprocess.STDOUT, cwd=cwd, env=env, creationflags=NO_WINDOW)


class Hooks:
    """Starting train_rfdetr.py, the waits and the clocks: what the tests replace."""

    def __init__(self, start=None, sleep=time.sleep, clock=time.monotonic, now=None):
        self.start = start or start_trainer
        self.sleep, self.clock = sleep, clock
        self.now = now or (lambda: datetime.now(timezone.utc))


def main(argv=None, vm=None, hooks=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--use-case", required=True)
    ap.add_argument("--version", type=int, required=True, help="the dataset version to train (datasets/<USE_CASE>/v<N>.zip)")
    ap.add_argument("--epochs", type=int, default=100)
    ap.add_argument("--resolution", type=int, default=640)
    ap.add_argument("--models", default="rfdetr-medium", help="the models to train, in this order, comma separated: "
                                                              + ", ".join(MODELS))
    ap.add_argument("--estimates", default="", help="minutes per model, e.g. rfdetr-medium=35,rfdetr-large=60 "
                                                    "(default: " + ", ".join(f"{m}={v[2]}" for m, v in MODELS.items()) + ")")
    ap.add_argument("--finish-by", default="", help="UTC time (e.g. 2026-11-30T10:50:00Z) a model must end by, or it "
                                                    "is not started (default: no limit)")
    ap.add_argument("--start-from", default="", help="models/<USE_CASE>/v<N> or models/<USE_CASE>/v<N>/<model id> to "
                                                     "continue from (one model only); default RF-DETR's own")
    ap.add_argument("--sas-file", default=DEFAULT_SAS_FILE)
    ap.add_argument("--work", default=r"C:\train\work")
    ap.add_argument("--logs", default=r"C:\train\logs")
    ap.add_argument("--free-gb", type=float, default=8, help="GPU memory training needs free")
    ap.add_argument("--min-free-gb", type=float, default=MIN_FREE_GB, help="disk space the work folder's drive needs free")
    ap.add_argument("--wait-minutes", type=int, default=30)
    ap.add_argument("--recheck-minutes", type=int, default=5)
    ap.add_argument("--interval", type=int, default=60, help="seconds between status updates while training")
    ap.add_argument("--check-only", action="store_true", help="only check the GPU and say what it would do")
    ap.add_argument("--status-file", default="", help="test: write the status to this local file, not the cloud")
    ap.add_argument("--skip-gpu-check", action="store_true", help="test: a PC without the VM's GPU")
    ap.add_argument("--dataset", default="", help="test: a local dataset zip (passed to train_rfdetr.py; no uploads)")
    ap.add_argument("--smoke", type=int, default=0, help="test: train_rfdetr.py --smoke N")
    ap.add_argument("--dfine-python", default=str(DFINE_PYTHON), help="D-FINE's own Python (setup_dfine.ps1 makes it)")
    a = ap.parse_args(argv)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")

    use_case = a.use_case.strip().upper()
    if not re.fullmatch(r"[A-Z0-9_-]{1,40}", use_case):
        sys.exit(f"--use-case {a.use_case}: letters, digits, _ and - only")
    a.model_ids = parse_models(a.models)
    a.est = parse_estimates(a.estimates, a.model_ids)
    a.finish_by_at = parse_utc(a.finish_by) if a.finish_by.strip() else None
    if a.start_from and not re.fullmatch(rf"models/{re.escape(use_case)}/v\d{{1,6}}(/[a-z0-9-]{{1,40}})?", a.start_from):
        sys.exit(f"--start-from {a.start_from}: expected models/{use_case}/v<N> or models/{use_case}/v<N>/<model id>")
    if a.start_from and len(a.model_ids) > 1:
        sys.exit(f"--start-from works with one model only, and --models names {len(a.model_ids)}")
    folder = f"models/{use_case}/v{a.version}"
    logs = Path(a.logs)
    logs.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
    global LOG_FILE
    LOG_FILE = logs / f"vm_train_{use_case}_v{a.version}_{stamp}.log"
    # a check-only run never writes into the run's folder in the cloud: the job would take it for a run
    cc = None if (a.status_file or a.dataset or a.check_only) else container(a.sas_file)
    if a.status_file:
        sink = FileSink(a.status_file)
    elif a.check_only:
        sink = FileSink(logs / "check_only_status.json")
    elif cc is not None:
        sink = BlobSink(cc, f"{folder}/status.json")
    else:
        sys.exit(f"no key for the cloud: save the Blob SAS URL in {a.sas_file}")

    variant = MODELS[a.model_ids[0]][1]
    status = Status(sink, {"format": STATUS_FORMAT, "use_case": use_case, "version": a.version,
                           "dataset": f"datasets/{use_case}/v{a.version}.zip",
                           "settings": {"epochs": a.epochs, "resolution": a.resolution, "start_from": a.start_from,
                                        "variant": variant, "models": a.model_ids}})
    if not a.check_only:
        # this run's own: the models start fresh, "waiting" (the robot's first status says the same; a status left by
        # an earlier run of this version must not show its models as this run's)
        status.doc.update({"format": STATUS_FORMAT, "vm_started": utc_iso(), "error": None, "result": None,
                           "finished": None, "finish_by": utc_iso(a.finish_by_at) if a.finish_by_at else None,
                           "current": None, "best": None,
                           "models": [new_model(m, a.est[m], 1 if a.smoke else a.epochs) for m in a.model_ids]})
        settings = status.doc.get("settings")
        status.doc["settings"] = dict(settings if isinstance(settings, dict) else {}, variant=variant,
                                      models=a.model_ids)
    hooks = hooks or Hooks()
    try:
        return run(a, use_case, folder, logs, stamp, cc, status, vm, hooks)
    except Exception as ex:                      # anything unexpected: say so, rather than go quiet
        why = f"The VM helper stopped: {type(ex).__name__}: {hide_key(ex)[:300]}"
        status.event(why)
        if not a.check_only:
            try:
                finish_run(status, crash=why)
            except Exception:
                status.set(stage="failed", message=why, error=why, finished=utc_iso(), current=None)
        raise


def drive_full(free, work, need_gb):
    return (f"The VM's drive is nearly full: {free:.1f} GB free on {Path(work).drive or str(work)[:2]}, and a training "
            f"needs about {need_gb} GB. Free some space on the VM (Remote Desktop), then start the training again.")


def run(a, use_case, folder, logs, stamp, cc, status, vm, hooks):
    # 0. the drive: old runs out of the way (v6 of 16 Oct died of a full C: drive)
    work = Path(a.work)
    work.mkdir(parents=True, exist_ok=True)
    removed = tidy_work(work)
    if removed:
        status.event("Cleared " + ", ".join(f"{name} ({mb:,.0f} MB)" for name, mb in removed[:6]) +
                     (f" and {len(removed) - 6} more" if len(removed) > 6 else "") + " from the VM's work folder")
    if a.check_only:
        return check_only(a, work, status, vm)

    # the models, one after another. Before each: time, room on the drive, the GPU (30 Nov 2026)
    run_started, n = hooks.clock(), len(a.model_ids)
    gate_why = None
    for k, model_id in enumerate(a.model_ids):
        view = ModelStatus(status, k, run_started, hooks.clock)
        if view.entry["stage"] in MODEL_DONE:
            continue
        # time: a model that would end after finish_by is not started; a later, shorter one may still fit
        if not fits(a.finish_by_at, view.entry["est_minutes"], hooks.now()):
            view.end("not_run", NOT_IN_TIME, now=hooks.now())
            continue
        view.begin()
        free = disk_free_gb(work)            # the earlier models' checkpoints are on the drive too
        if free is not None and free < a.min_free_gb:
            why = drive_full(free, work, a.min_free_gb)
            view.end("failed", why, error=why, now=hooks.now())
            continue
        if free is not None:
            view.event(f"The VM's drive has {free:.0f} GB free")
        if a.skip_gpu_check:
            view.event("GPU check skipped (test run)")
        else:
            verdict, text = wait_for_gpu(vm or Vm(), view, a.free_gb, a.wait_minutes, a.recheck_minutes,
                                         sleep=hooks.sleep, clock=hooks.clock)
            if verdict != "go":
                # the GPU stayed busy for the whole wait, or its driver is broken: none of the models still to come
                # is started (a second 30-minute wait would only push them past the VM's 7 pm shutdown)
                if verdict == "busy":
                    gate_why = f"Gave up after {a.wait_minutes} min: the GPU was still busy ({text}). Nothing was trained."
                    settle_rest(status, k, "not_run", f"Not trained: the GPU was busy ({text}).")
                else:
                    settle_rest(status, k, "failed", text, error=text)
                status.event(f"{view.label}: " + (f"Not trained: the GPU was busy ({text})." if verdict == "busy" else text)
                             + (" The models after it were not started either." if k < n - 1 else ""))
                break
        if not fits(a.finish_by_at, view.entry["est_minutes"], hooks.now()):     # the GPU wait used the time up
            view.end("not_run", NOT_IN_TIME, now=hooks.now())
            continue
        try:
            train_one(a, model_id, view, use_case, folder, logs, stamp, cc, hooks)
        except Exception as ex:              # one model failing never stops the next
            why = f"The VM helper stopped this model: {type(ex).__name__}: {hide_key(ex)[:300]}"
            view.end("failed", why, error=why, now=hooks.now())
    return finish_run(status, gate_why, now=hooks.now())


def dfine_check(a, run=subprocess.run):
    """--check-only: is D-FINE M set up on this VM (setup_dfine.ps1), and does its own check pass? One line of words."""
    python, script = Path(a.dfine_python), HERE / "train_dfine.py"
    if not python.exists() or not script.exists():
        return "D-FINE M: not set up on this VM (needed only when D-FINE M is ticked): run setup_dfine.ps1 once"
    try:
        p = run([str(python), str(script), "--self-check", "--work", a.work], capture_output=True, text=True,
                encoding="utf-8", errors="replace", timeout=600, creationflags=NO_WINDOW)
    except subprocess.TimeoutExpired:
        return "D-FINE M: its check took more than 10 minutes"
    except OSError as ex:
        return f"D-FINE M: its check could not start ({ex})"
    line = next((l.strip() for l in reversed((p.stdout or "").splitlines()) if l.startswith("D-FINE check:")), "")
    return line or f"D-FINE M: its check ended without saying how it went (exit code {p.returncode})"


def check_only(a, work, status, vm):
    """--check-only: the drive, D-FINE M's set-up and the GPU, saying what a run would do. The work folder was tidied
    before (as for every run); nothing is trained, cleared from the GPU or sent."""
    free = disk_free_gb(work)
    if free is not None and free < a.min_free_gb:
        status.event(drive_full(free, work, a.min_free_gb) + " Nothing was trained.")
        log("check only: nothing else done")
        return 3
    if free is not None:
        status.event(f"The VM's drive has {free:.0f} GB free")
    status.event(dfine_check(a))
    if a.skip_gpu_check:
        status.event("GPU check skipped (test run)")
    elif not gpu_gate(vm or Vm(), status, a.free_gb, a.wait_minutes, a.recheck_minutes, act=False):
        return 3
    log("check only: nothing else done")
    return 0


def settle_rest(status, k, stage, message, error=None):
    """Model k and the ones after it that haven't had their turn: all end the same way (the GPU won't be free for them)."""
    for m in status.doc["models"][k:]:
        if m["stage"] not in MODEL_DONE:
            m.update(stage=stage, message=message, error=error, eta_minutes=None)


def trainer_command(a, model_id, use_case, run_dir):
    """(the command that trains this model, None), or (None, why) when its trainer isn't on this VM. RF-DETR:
    train_rfdetr.py in this Python. D-FINE (phase 2, 7 Dec 2026): train_dfine.py in D-FINE's own Python."""
    name, size, _, trainer = MODELS[model_id]
    common = ["--use-case", use_case, "--version", str(a.version), "--epochs", str(a.epochs),
              "--resolution", str(a.resolution), "--run-dir", str(run_dir), "--work", a.work, "--sas-file", a.sas_file]
    if trainer == "dfine":
        python, script = Path(a.dfine_python), HERE / "train_dfine.py"
        missing = [str(p) for p in (python, script) if not p.exists()]
        if missing:
            return None, (f"{name} isn't set up on this VM yet ({', '.join(missing)} missing). Run setup_dfine.ps1 on "
                          f"the VM once (BO_folder\\Training\\TRAIN_JOB.md), then train it again.")
        cmd = [str(python), "-u", str(script)] + common + ["--model-id", model_id]
    else:
        cmd = [sys.executable, "-u", str(HERE / "train_rfdetr.py")] + common + ["--variant", size, "--model-id", model_id]
    if a.start_from:
        cmd += ["--start-from", a.start_from]
    if a.dataset:
        cmd += ["--dataset", a.dataset]
    if a.smoke:
        cmd += ["--smoke", str(a.smoke)]
    return cmd, None


def train_one(a, model_id, view, use_case, folder, logs, stamp, cc, hooks):
    """One model: its trainer (train_rfdetr.py or train_dfine.py), its output in its own log file, followed until it
    ends; then the log next to the model in the cloud (<model id>/training.log) and the model's end in the status."""
    log_path = logs / f"{use_case}_v{a.version}_{stamp}_{model_id}.log"
    run_dir = Path(a.work) / f"run_{use_case}_v{a.version}_{stamp}_{model_id}"
    cmd, why = trainer_command(a, model_id, use_case, run_dir)
    if cmd is None:
        view.end("failed", f"Not trained: {why}", error=why, now=hooks.now())
        return
    env = dict(os.environ, PYTHONUTF8="1", PYTHONIOENCODING="utf-8")
    # as SYSTEM the user folder is C:\Windows\System32\config\systemprofile: keep the downloaded weights with the rest
    env.setdefault("RF_HOME", str(Path(a.work).parent / "cache" / "rfdetr"))
    env.setdefault("HF_HOME", str(Path(a.work).parent / "cache" / "huggingface"))
    env.setdefault("MPLCONFIGDIR", str(Path(a.work).parent / "cache" / "matplotlib"))     # D-FINE imports matplotlib
    view.event(f"Training started (log {log_path.name})")
    view.status.doc["log_file"] = log_path.name
    view.set(stage="preparing", message="Getting ready", started=utc_iso(hooks.now()))
    proc = hooks.start(cmd, log_path, env, str(HERE))
    code = watch_training(proc, log_path, run_dir, view, 1 if a.smoke else a.epochs, a.interval, hooks.sleep, hooks.clock)

    lines = clean_lines(log_path.read_text(encoding="utf-8", errors="replace"))
    script = Path(cmd[2]).name
    if cc is not None:
        try:
            from azure.storage.blob import ContentSettings
            with open(log_path, "rb") as f:
                cc.get_blob_client(f"{folder}/{model_id}/training.log").upload_blob(
                    f, overwrite=True, content_settings=ContentSettings(content_type="text/plain; charset=utf-8"))
        except Exception as ex:
            log(f"(could not upload the log: {hide_key(ex)[:200]})")
    report_path = run_dir / "report.json"
    if code == 0 and report_path.exists():
        result = summary(json.loads(report_path.read_text(encoding="utf-8")))
        view.end("finished", finished_message(result), result=result, now=hooks.now())
        return
    why = plain_error(last_error(lines)) if code != 0 else f"{script} ended without a report.json"
    view.end("failed", f"Training stopped: {why}", error=why, now=hooks.now())


def sentence(text):
    text = str(text or "").strip()
    return text if text.endswith((".", "!", "?")) else text + "."


def finish_run(status, gate_why=None, crash=None, now=None):
    """The run's end, once every model has had its turn (CONTRACT.md 3): "finished" when at least one model finished
    (result = the best one's by mAP50, with its id and name); else "failed" when one failed; else "gave_up" (none could
    run). After a crash of this helper, the models it hadn't finished failed with it. Returns the exit code 0 / 1 / 3."""
    models = status.doc["models"]
    if crash:
        settle_rest(status, 0, "failed", crash, error=crash)
    n, best = len(models), best_model(models)
    fields = {"current": None, "eta_minutes": None, "finished": utc_iso(now)}
    if best:
        done = sum(m["stage"] == "finished" for m in models)
        result = dict(best["result"], model=best["id"], name=best["name"])
        msg = best["message"] if n == 1 else (
            f"Finished: {done} of {n} models trained · best {best['name']}, mAP50 "
            + (f"{result['map50']:.2f}" if result["map50"] is not None else "-"))
        # the top level shows the best model's training (its scores per epoch, its log), for readers of one model
        fields.update(stage="finished", message=msg, error=None, best=best["id"], result=result, epoch=best["epoch"],
                      epochs=best["epochs"], history=best["history"], log_tail=best["log_tail"])
        code = 0
    elif any(m["stage"] == "failed" for m in models):
        if n == 1:
            msg, error = models[0]["message"], models[0]["error"] or models[0]["message"]
        else:
            msg = error = "No model was trained. " + " ".join(f"{m['name']}: {sentence(m['error'] or m['message'])}"
                                                              for m in models)
        fields.update(stage="failed", message=msg, error=error, best=None, result=None)
        code = 1
    else:
        msg = gate_why or (models[0]["message"] if n == 1 else
                           "Nothing was trained: none of the models would have ended before the VM switches off at 7 pm.")
        fields.update(stage="gave_up", message=msg, error=msg, best=None, result=None)
        code = 3
    status.event(msg)
    status.set(**fields)
    return code


if __name__ == "__main__":
    sys.exit(main())

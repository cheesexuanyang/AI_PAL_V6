"""The training job (train-job, an Azure Container Apps job): turns the GPU VM on, has it train, follows the progress, and
turns the VM off again when it started it.

MecWise's "Export & start training" leaves an order in orders/train/ and rings the doorbell: a message on the storage
queue QUEUE_NAME (train-orders). Azure starts this job when a message arrives (an event-triggered job); it takes the
doorbell's messages off the queue first, so they don't start it again. Started by hand instead (Run now), there is no
message, and with no order waiting it trains the newest dataset of USE_CASE.

  1. the order: the use case of the oldest file in orders/train/, and of its orders the newest version (it has the most
     Done photos); the older ones of that use case are dropped (19 Oct 2026: MecWise leaves a new order beside one the
     robot missed). Without an order, the newest dataset of USE_CASE with the usual settings (by hand only: a doorbell
     with no order waiting does nothing). Nothing starts after LATEST_START (local time, 18:05: MecWise takes orders
     until 18:00, and the job may wake a minute or two later), because the VM shuts itself down around 7 pm; the order
     waits for the next run.
  2. models/<USE_CASE>/v<N>/status.json and order.json: the run's folder, where the models will go (one folder each,
     models/<USE_CASE>/v<N>/<model id>/). An order may name several models, trained one after another (30 Nov 2026):
     "models" (default ["rfdetr-medium"]) and "estimates" (minutes per model)
  3. turns the VM on if it is off, and remembers that it did
  4. starts vm_train.py on the VM as a Windows scheduled task (Azure's Run Command; it returns at once, the training goes
     on by itself), with the models, their estimates and FINISH_BY: a model that would end after it is not started.
     A VM whose vm_train.py / train_rfdetr.py are older than the several-models ones is refused ("copy the new ..."):
     they would put the model where MecWise doesn't look. vm_train.py checks the GPU before each model, trains and
     writes status.json every minute.
  5. follows status.json until it says finished / failed / gave_up. No news for STALE_MINUTES: the VM is checked and
     the run marked failed. A read of status.json that fails (the cloud didn't answer) is no news yet, not a failure:
     only STALE_MINUTES of failed reads end the run (19 Oct 2026).
  6. turns the VM off, but only when this job turned it on and nobody is logged in to it. Otherwise it stays on (the
     VM's own 7 pm shutdown still applies).
  7. if another order is still waiting (another use case was started meanwhile), rings the doorbell again for it, so
     the job runs once more - after the VM is off, and before LATEST_START only.
Exit code 0 = a model was trained; 1 = it failed; 2 = nothing to do (already trained, already running, too late...).

Settings (the job's environment variables):
  VM_RESOURCE_ID       /subscriptions/<sub>/resourceGroups/<rg>/providers/Microsoft.Compute/virtualMachines/vm-gpu-t4
  STORAGE_ACCOUNT_URL  https://mwdazurestorage.blob.core.windows.net      CONTAINER  ai-training
  USE_CASE             PADDY (what Run now trains without an order)
  EPOCHS 100, RESOLUTION 640, START_FROM ""   Run now's settings ("" = RF-DETR's own weights; or models/PADDY/v3)
  LATEST_START 18:05, UTC_OFFSET_HOURS 8, POLL_SECONDS 60, STALE_MINUTES 30, MAX_HOURS 5.5
  FINISH_BY 18:50      (local time) every model must end by, or the VM doesn't start it (the VM shuts down around 7 pm)
  QUEUE_NAME           train-orders (the doorbell; "" = none)   QUEUE_ACCOUNT_URL  default: STORAGE_ACCOUNT_URL's .queue.
  AZURE_CLIENT_ID      the job's user-assigned identity, when it has one
The job logs in with its own Azure identity (no keys): it needs "Virtual Machine Contributor" on the VM, "Storage
Blob Data Contributor" on the ai-training container and "Storage Queue Data Contributor" on the train-orders queue.
"""
import base64
import json
import os
import re
import sys
import time
from datetime import datetime, timedelta, timezone

STATUS_FORMAT = "mecwise-train-status/2"          # /2 = several models per run (30 Nov 2026)
ORDER_FORMAT = "mecwise-train-order/2"            # orders /1 (one RF-DETR Medium) are still taken
ORDERS = "orders/train/"
TERMINAL = {"finished", "failed", "gave_up"}
# The models a run can train (CONTRACT.md, 30 Nov 2026): id -> (name, size, default estimate in whole minutes for
# training + scoring + uploading). vm_train.py has the same table. D-FINE M: phase 2 (7 Dec 2026).
MODELS = {"rfdetr-nano": ("RF-DETR Nano", "nano", 20), "rfdetr-small": ("RF-DETR Small", "small", 25),
          "rfdetr-medium": ("RF-DETR Medium", "medium", 35), "rfdetr-large": ("RF-DETR Large", "large", 65),
          "dfine-m": ("D-FINE M", "m", 45)}
DEFAULT_MODELS = ["rfdetr-medium"]                # an order without "models" (all orders /1)
MAX_MODELS = 6
MODEL_DONE = {"finished", "failed", "not_run"}
USE_CASE_RE = re.compile(r"^[A-Z0-9_-]{1,40}$")
DATASET_RE = re.compile(r"^(?:dataset_)?v(\d{1,6})\.zip$", re.IGNORECASE)
ARM = "https://management.azure.com"
ARM_API = "2024-07-01"
TASK = "MecWise training"

# Run on the VM (as SYSTEM) by Azure's Run Command: start vm_train.py as a scheduled task, so it outlives this command
START_SCRIPT = r"""
param([string]$TrainArgs)
$ErrorActionPreference = 'Stop'
$need = 'C:\train\venv\Scripts\python.exe', 'C:\train\vm_train.py', 'C:\train\train_rfdetr.py', 'C:\train\key.txt'
$missing = @($need | Where-Object { -not (Test-Path -LiteralPath $_) })
if ($missing.Count -gt 0) { 'MISSING ' + ($missing -join ', '); exit 0 }
$line = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($TrainArgs))
# several models per run (30 Nov 2026): older copies of the two files would put the models where MecWise doesn't look;
# and a vm_train.py that doesn't know a model of the order (D-FINE M, 7 Dec 2026) would refuse the whole run
if ($line -match '(^|\s)--models\s+(\S+)') {
  $models = $Matches[2] -split ','
  $outdated = @()
  if (-not (Select-String -LiteralPath 'C:\train\vm_train.py' -SimpleMatch -Quiet -Pattern 'mecwise-train-status/2')) { $outdated += 'vm_train.py' }
  elseif (@($models | Where-Object { -not (Select-String -LiteralPath 'C:\train\vm_train.py' -SimpleMatch -Quiet -Pattern ('"' + $_ + '"')) }).Count -gt 0) { $outdated += 'vm_train.py' }
  if (-not (Select-String -LiteralPath 'C:\train\train_rfdetr.py' -SimpleMatch -Quiet -Pattern 'mecwise-model/2')) { $outdated += 'train_rfdetr.py' }
  if ($outdated.Count -gt 0) { 'OUTDATED ' + ($outdated -join ', '); exit 0 }
}
$old = Get-ScheduledTask -TaskName 'MecWise training' -ErrorAction SilentlyContinue
if ($old -and $old.State -eq 'Running') { 'BUSY a training started by the job is still running on the VM'; exit 0 }
$action = New-ScheduledTaskAction -Execute 'C:\train\venv\Scripts\python.exe' -Argument ('C:\train\vm_train.py ' + $line) -WorkingDirectory 'C:\train'
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Hours 8) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName 'MecWise training' -Action $action -Principal $principal -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName 'MecWise training'
Start-Sleep -Seconds 5
'STARTED ' + (Get-ScheduledTask -TaskName 'MecWise training').State
""".strip().splitlines()

WHO_SCRIPT = r"""
$out = (quser 2>&1 | Out-String)
'EXIT ' + $LASTEXITCODE
$out
""".strip().splitlines()


def utcnow():
    return datetime.now(timezone.utc)


def iso(dt):
    return dt.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def parse_iso(text):
    try:
        return datetime.strptime(str(text), "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError:
        return None


class Stop(Exception):
    """Ends the run with a message and an exit code."""

    def __init__(self, message, code=1):
        super().__init__(message)
        self.code = code


class Config:
    def __init__(self, env=None):
        env = os.environ if env is None else env
        self.vm_id = env.get("VM_RESOURCE_ID", "").strip()
        self.storage_url = env.get("STORAGE_ACCOUNT_URL", "").strip()
        self.container = env.get("CONTAINER", "ai-training").strip()
        self.use_case = env.get("USE_CASE", "PADDY").strip().upper()
        self.epochs = int(env.get("EPOCHS", "100") or 100)
        self.resolution = int(env.get("RESOLUTION", "640") or 640)
        self.start_from = env.get("START_FROM", "").strip()
        h, m = (env.get("LATEST_START", "18:05").strip() or "18:05").split(":")
        self.latest_start = (int(h), int(m))
        h, m = (env.get("FINISH_BY", "18:50").strip() or "18:50").split(":")
        self.finish_by = (int(h), int(m))
        self.utc_offset = float(env.get("UTC_OFFSET_HOURS", "8") or 8)
        self.poll_seconds = int(env.get("POLL_SECONDS", "60") or 60)
        self.stale_minutes = int(env.get("STALE_MINUTES", "30") or 30)
        self.max_hours = float(env.get("MAX_HOURS", "5.5") or 5.5)
        self.execution = env.get("CONTAINER_APP_JOB_EXECUTION_NAME", "").strip()
        self.queue_name = env.get("QUEUE_NAME", "").strip()
        self.queue_url = env.get("QUEUE_ACCOUNT_URL", "").strip().rstrip("/") or self.storage_url.replace(".blob.", ".queue.").rstrip("/")


# ---------------------------------------------------------------- the cloud (blob)

class Cloud:
    """The few blob operations the job needs, on the ai-training container."""

    def __init__(self, cc):
        self.cc = cc

    def names(self, prefix, nested=False):
        """[(name, last_modified)] directly under prefix (nested=True: at any depth)."""
        if nested:
            return [(b.name, b.last_modified) for b in self.cc.list_blobs(name_starts_with=prefix)]
        return [(b.name, getattr(b, "last_modified", None)) for b in self.cc.walk_blobs(name_starts_with=prefix, delimiter="/")
                if not b.name.endswith("/")]

    def exists(self, name):
        return self.cc.get_blob_client(name).exists()

    def read_json(self, name):
        from azure.core.exceptions import ResourceNotFoundError
        try:
            return json.loads(self.cc.get_blob_client(name).download_blob().readall())
        except ResourceNotFoundError:
            return None
        except ValueError:
            return {}

    def write_json(self, name, doc):
        from azure.storage.blob import ContentSettings
        self.cc.get_blob_client(name).upload_blob(json.dumps(doc, indent=1).encode("utf-8"), overwrite=True,
                                                  content_settings=ContentSettings(content_type="application/json"))

    def take(self, name):
        """Reads and deletes an order, under a lease so two runs never take the same one. None if someone else has it."""
        from azure.core.exceptions import HttpResponseError
        bc = self.cc.get_blob_client(name)
        try:
            lease = bc.acquire_lease(lease_duration=60)
        except HttpResponseError:
            return None
        try:
            raw = bc.download_blob(lease=lease).readall()
            bc.delete_blob(lease=lease)
        except HttpResponseError:
            return None
        try:
            return json.loads(raw)
        except ValueError:
            return {"_unreadable": True}


class Doorbell:
    """The train-orders queue, through the Queue service's REST API with the job's identity. Its messages only say
    "there is an order": the orders themselves are in orders/train/."""

    def __init__(self, queue_url, credential, http=None):
        import requests
        self.url, self.credential = queue_url, credential
        self.http = http or requests.Session()

    def _headers(self):
        token = self.credential.get_token("https://storage.azure.com/.default").token
        return {"Authorization": f"Bearer {token}", "x-ms-version": "2021-08-06",
                "x-ms-date": utcnow().strftime("%a, %d %b %Y %H:%M:%S GMT")}

    def take_all(self):
        """Takes every message off the queue (deleting them), so they don't start the job again. How many."""
        import xml.etree.ElementTree as ET
        from urllib.parse import quote
        taken = 0
        for _ in range(10):                                        # 32 at a time; a handful at most in practice
            r = self.http.get(f"{self.url}/messages?numofmessages=32&visibilitytimeout=120", headers=self._headers(), timeout=60)
            if r.status_code == 403:
                raise Stop("The job may not read the doorbell queue: it needs the 'Storage Queue Data Contributor' role "
                           "on train-orders (see the setup steps).", 1)
            if r.status_code != 200:
                raise Stop(f"Reading the doorbell queue: HTTP {r.status_code} {r.text[:200]}", 1)
            msgs = [(m.findtext("MessageId"), m.findtext("PopReceipt")) for m in ET.fromstring(r.content).iter("QueueMessage")]
            if not msgs:
                break
            for mid, pop in msgs:
                d = self.http.delete(f"{self.url}/messages/{quote(mid or '', safe='')}?popreceipt={quote(pop or '', safe='')}",
                                     headers=self._headers(), timeout=60)
                if d.status_code in (204, 404):
                    taken += 1
        return taken

    def ring(self, text):
        """Puts one message on the queue, as MecWise's Export & start training does: Azure starts the job again."""
        from xml.sax.saxutils import escape
        body = f"<QueueMessage><MessageText>{escape(str(text))}</MessageText></QueueMessage>".encode("utf-8")
        headers = dict(self._headers(), **{"Content-Type": "application/xml; charset=utf-8"})
        r = self.http.post(f"{self.url}/messages?messagettl=86400", headers=headers, data=body, timeout=60)
        if r.status_code != 201:
            raise RuntimeError(f"HTTP {r.status_code} {r.text[:200]}")


# ---------------------------------------------------------------- the VM (Azure Resource Manager)

class ArmError(Exception):
    pass


class Arm:
    """Start, stop, look at and run commands on the VM, through Azure Resource Manager's REST API."""

    def __init__(self, vm_id, credential, http=None, sleep=time.sleep):
        import requests
        self.vm_id, self.credential = vm_id, credential
        self.http = http or requests.Session()
        self.sleep = sleep

    def _headers(self):
        token = self.credential.get_token("https://management.azure.com/.default").token
        return {"Authorization": f"Bearer {token}", "Content-Type": "application/json"}

    def _url(self, action=""):
        return f"{ARM}{self.vm_id}{action}?api-version={ARM_API}"

    def _check(self, r, what):
        if r.status_code < 400:
            return
        try:
            err = r.json().get("error", {})
            code, msg = err.get("code", ""), err.get("message", "")
        except ValueError:
            code, msg = "", r.text[:300]
        if r.status_code == 403 or code in ("AuthorizationFailed", "LinkedAuthorizationFailed"):
            raise ArmError(f"{what}: the job isn't allowed to manage the VM ({code}). It needs the 'Virtual Machine "
                           f"Contributor' role on the VM; see the setup steps")
        raise ArmError(f"{what}: HTTP {r.status_code} {code} {msg}".strip())

    def instance_view(self):
        r = self.http.get(self._url("/instanceView"), headers=self._headers(), timeout=60)
        self._check(r, "Reading the VM's state")
        return r.json()

    def power_state(self):
        """running, deallocated, stopped, starting, stopping, deallocating, or unknown."""
        for s in self.instance_view().get("statuses", []):
            code = s.get("code", "")
            if code.startswith("PowerState/"):
                return code.split("/", 1)[1].lower()
        return "unknown"

    def agent_ready(self):
        agent = self.instance_view().get("vmAgent") or {}
        return any((s.get("displayStatus") or "").lower() == "ready" for s in agent.get("statuses", []))

    def _wait(self, r, what, timeout_s):
        """Follows a long-running operation (202 + Location / Azure-AsyncOperation) to its end; the final body."""
        self._check(r, what)
        if r.status_code != 202:
            return r.json() if r.content else {}
        location = r.headers.get("Location")
        async_url = r.headers.get("Azure-AsyncOperation")
        deadline = time.monotonic() + timeout_s
        while True:
            if time.monotonic() > deadline:
                raise ArmError(f"{what}: no answer from Azure after {timeout_s // 60} min")
            self.sleep(min(int(r.headers.get("Retry-After", "10") or 10), 30))
            if async_url:
                r = self.http.get(async_url, headers=self._headers(), timeout=60)
                self._check(r, what)
                body = r.json() if r.content else {}
                state = (body.get("status") or "").lower()
                if state in ("succeeded",):
                    output = (body.get("properties") or {}).get("output")
                    if output is not None or not location:
                        return output or {}
                    r2 = self.http.get(location, headers=self._headers(), timeout=60)
                    self._check(r2, what)
                    return r2.json() if r2.content and r2.status_code == 200 else {}
                if state in ("failed", "canceled"):
                    err = body.get("error") or {}
                    raise ArmError(f"{what}: {state} {err.get('code', '')} {err.get('message', '')}".strip())
            elif location:
                r = self.http.get(location, headers=self._headers(), timeout=60)
                self._check(r, what)
                if r.status_code == 200:
                    return r.json() if r.content else {}
            else:
                return {}

    def start(self):
        r = self.http.post(self._url("/start"), headers=self._headers(), timeout=60)
        self._wait(r, "Starting the VM", 15 * 60)

    def deallocate(self):
        r = self.http.post(self._url("/deallocate"), headers=self._headers(), timeout=60)
        self._wait(r, "Stopping the VM", 15 * 60)

    def run_powershell(self, lines, params=None):
        """Runs a PowerShell script on the VM (as SYSTEM) and returns what it printed. Retries while the VM agent is
        busy or not ready yet, as it is in the first minutes after a start."""
        body = {"commandId": "RunPowerShellScript", "script": lines,
                "parameters": [{"name": k, "value": v} for k, v in (params or {}).items()]}
        for attempt in range(6):
            r = self.http.post(self._url("/runCommand"), headers=self._headers(), json=body, timeout=120)
            if r.status_code == 409 or (r.status_code >= 400 and "agent" in r.text.lower()):
                self.sleep(60)
                continue
            try:
                result = self._wait(r, "Running a command on the VM", 20 * 60)
            except ArmError as ex:
                if attempt < 5 and "agent" in str(ex).lower():
                    self.sleep(60)
                    continue
                raise
            out = [s.get("message") or "" for s in (result or {}).get("value", [])
                   if "StdOut" in (s.get("code") or "")]
            err = [s.get("message") or "" for s in (result or {}).get("value", [])
                   if "StdErr" in (s.get("code") or "")]
            return "\n".join(out).strip(), "\n".join(err).strip()
        raise ArmError("Running a command on the VM: its agent stayed busy or not ready for 6 minutes")


def parse_quser(code, text):
    """As vm_train.parse_quser: [{user, state}], [] for nobody, None when it can't be told."""
    if "no user exists" in text.lower():
        return []
    if code != 0:
        return None
    people = []
    for line in text.splitlines():
        tokens = line.strip().lstrip(">").split()
        if tokens and tokens[0].upper() != "USERNAME":           # the header, wherever it is
            state = next((t for t in tokens[1:] if t.lower() in ("active", "disc", "conn", "listen", "down", "idle")), "?")
            people.append({"user": tokens[0], "state": state})
    return people


def who_is_on(arm):
    out, _ = arm.run_powershell(WHO_SCRIPT)
    lines = out.splitlines()
    m = re.match(r"^EXIT\s+(-?\d+)", lines[0]) if lines else None
    if not m:
        return None
    return parse_quser(int(m.group(1)), "\n".join(lines[1:]))


# ---------------------------------------------------------------- several models per run (30 Nov 2026)

def whole_minutes(value):
    """An order's estimate for a model: whole minutes from 1 to 600 (35, 35.0 or "35"); None when it isn't one."""
    if isinstance(value, bool):
        return None
    if isinstance(value, float) and value.is_integer():
        value = int(value)
    elif isinstance(value, str) and value.strip().isdigit():
        value = int(value.strip())
    return value if isinstance(value, int) and 1 <= value <= 600 else None


def model_entry(model_id, est_minutes, epochs):
    """A model's entry in status.json's "models" before its turn (as vm_train.new_model)."""
    return {"id": model_id, "name": MODELS[model_id][0], "stage": "waiting", "message": "Waiting for its turn",
            "error": None, "epoch": 0, "epochs": epochs, "history": [], "eta_minutes": None, "est_minutes": est_minutes,
            "started": None, "finished": None, "elapsed_minutes": 0, "result": None, "log_tail": []}


def end_fields(doc, text, stage, now):
    """What the robot writes when it ends a run itself (the VM never started it, went quiet or went off): the models
    still waiting are not_run and the one on the go failed, with the reason. A model that had already finished still
    makes the run "finished" with the best one's result (the VM's own rule, CONTRACT.md 3), so the version isn't
    trained again and its model can be used. An old one-model status just gets the stage, as before."""
    fields = {"stage": stage, "message": text, "error": text, "finished": iso(now)}
    models = doc.get("models")
    if not isinstance(models, list) or not models:
        return fields
    for m in models:
        if m.get("stage") == "waiting":
            m.update(stage="not_run", message="Not trained: the run ended before its turn.", eta_minutes=None)
        elif m.get("stage") not in MODEL_DONE:
            m.update(stage="failed", message=text, error=text, eta_minutes=None)
    fields.update(models=models, current=None, eta_minutes=None)
    done = [m for m in models if m.get("stage") == "finished"]
    if done:
        score = lambda m: (m.get("result") or {}).get("map50")
        best = max(done, key=lambda m: -1 if score(m) is None else score(m))
        fields.update(stage="finished", error=None, best=best.get("id"),
                      result=dict(best.get("result") or {}, model=best.get("id"), name=best.get("name")),
                      message=f"Finished: {len(done)} of {len(models)} models trained · best {best.get('name')}, mAP50 "
                              + (f"{score(best):.2f}" if score(best) is not None else "-") + f". {text}")
    return fields


# ---------------------------------------------------------------- the run

class Run:
    def __init__(self, cfg, cloud, arm, now=utcnow, sleep=time.sleep, doorbell=None):
        self.cfg, self.cloud, self.arm, self.now, self.sleep = cfg, cloud, arm, now, sleep
        self.doorbell = doorbell
        self.rang = 0                   # doorbell messages this run took: it was started by MecWise, not by hand
        self.folder = None
        self.own_status = False         # True once this run wrote its status.json: only then is it ever updated
        self.vm_started_by_job = False

    def say(self, text):
        local = self.now() + timedelta(hours=self.cfg.utc_offset)
        print(f"[{local:%H:%M:%S}] {text}", flush=True)

    # 1. the order
    def newest_dataset(self, use_case):
        versions = {}
        for name, _ in self.cloud.names(f"datasets/{use_case}/"):
            m = DATASET_RE.match(name.rsplit("/", 1)[-1])
            if m:
                versions[int(m.group(1))] = name
        return versions

    def peek(self, name):
        """An order's content without taking it; None when it can't be read (gone, or the cloud didn't answer)."""
        try:
            return self.cloud.read_json(name)
        except Exception:
            return None

    @staticmethod
    def order_key(doc):
        """(use case, version) of an order; ("", -1) when it doesn't say."""
        doc = doc if isinstance(doc, dict) else {}
        try:
            version = int(doc.get("version"))
        except (TypeError, ValueError):
            version = -1
        return str(doc.get("use_case", "")).strip().upper(), version

    def get_order(self):
        # the waiting orders, oldest first, each read once (not yet taken)
        waiting = [(name, self.peek(name))
                   for name, _ in sorted(self.cloud.names(ORDERS), key=lambda x: (x[1] is None, x[1] or 0, x[0]))
                   if name.lower().endswith(".json")]
        while waiting:
            # the oldest order's use case; of its orders the newest version, which holds the most Done photos
            uc = self.order_key(waiting[0][1])[0]
            same = [w for w in waiting if uc and self.order_key(w[1])[0] == uc] or [waiting[0]]
            pick = max(same, key=lambda w: self.order_key(w[1])[1])[0]
            waiting = [w for w in waiting if w[0] != pick]
            doc = self.cloud.take(pick)
            if doc is None:
                continue                                     # another run has it
            self.say(f"Took the order {pick}")
            for name, older in same:
                if name != pick and self.cloud.take(name) is not None:
                    self.say(f"Dropped the older order {name} (v{self.order_key(older)[1]}): "
                             f"{uc} v{self.order_key(doc)[1]} replaces it")
            doc["_source"] = pick
            return doc
        if self.rang:
            raise Stop("The doorbell rang, but no order was waiting in orders/train/ (another run took it?). "
                       "Nothing was trained.", 2)
        cfg = self.cfg
        versions = self.newest_dataset(cfg.use_case)
        if not versions:
            raise Stop(f"No dataset for {cfg.use_case} yet (datasets/{cfg.use_case}/v<N>.zip). Export one from MecWise "
                       f"first (Labelling > + New > Export for training).", 2)
        self.say(f"No order waiting: training the newest {cfg.use_case} dataset with the usual settings")
        return {"format": ORDER_FORMAT, "use_case": cfg.use_case, "version": max(versions), "epochs": cfg.epochs,
                "resolution": cfg.resolution, "start_from": cfg.start_from, "run_name": "",
                "requested_by": "Run now", "requested_at": iso(self.now()), "_source": None}

    def check_order(self, o):
        if o.get("_unreadable"):
            raise Stop(f"The order {o.get('_source')} could not be read (not JSON). It was removed.", 1)
        uc = str(o.get("use_case", "")).strip().upper()
        if not USE_CASE_RE.match(uc):
            raise Stop(f"The order names no valid use case ({o.get('use_case')!r}).", 1)
        try:
            version, epochs, resolution = int(o.get("version")), int(o.get("epochs") or 100), int(o.get("resolution") or 640)
        except (TypeError, ValueError):
            raise Stop("The order's version, epochs or image size is not a number.", 1)
        if not 1 <= epochs <= 300:
            raise Stop(f"Epochs {epochs}: between 1 and 300, please.", 1)
        if resolution % 32 or not 320 <= resolution <= 1280:
            raise Stop(f"Image size {resolution}: a multiple of 32 from 320 to 1280, please.", 1)
        models, estimates = self.check_models(o)
        if version not in self.newest_dataset(uc):
            raise Stop(f"{uc} has no dataset v{version} in the cloud.", 1)
        start_from = str(o.get("start_from") or "").strip()
        if start_from:
            # an old run's model is at the run folder itself; since 30 Nov 2026 each model has its own folder
            if not re.fullmatch(rf"models/{re.escape(uc)}/v\d{{1,6}}(/[a-z0-9-]{{1,40}})?", start_from):
                raise Stop(f"Start from {start_from!r}: expected models/{uc}/v<N> or models/{uc}/v<N>/<model id>.", 1)
            if len(models) > 1:
                raise Stop(f"Start from an earlier model works with one model per run, and this order names "
                           f"{len(models)} ({', '.join(MODELS[m][0] for m in models)}). Train one model, or leave "
                           f"Start from empty.", 1)
            if not self.cloud.exists(f"{start_from}/report.json"):
                raise Stop(f"Start from {start_from}: that model didn't finish training, so it can't be used.", 1)
        return {"use_case": uc, "version": version, "epochs": epochs, "resolution": resolution,
                "start_from": start_from, "models": models, "estimates": estimates,
                "run_name": str(o.get("run_name") or "")[:100],
                "requested_by": str(o.get("requested_by") or "")[:60], "requested_at": str(o.get("requested_at") or ""),
                # which MecWise asked, and for which company (30 Nov 2026): its notification job only tells its own
                # people about their own runs (dev, svstaging and live share the container)
                "company": str(o.get("company") or "")[:10], "site": str(o.get("site") or "")[:200],
                "source": o.get("_source")}

    @staticmethod
    def check_models(o):
        """The order's models, in training order (default: RF-DETR Medium alone, as every order /1), and their
        estimates in whole minutes (default: the usual time of each)."""
        models = o.get("models")
        if models is None:
            models = list(DEFAULT_MODELS)
        if not isinstance(models, list) or not all(isinstance(m, str) for m in models):
            raise Stop("The order's models are not a list of model names.", 1)
        models = [m.strip().lower() for m in models]
        if not 1 <= len(models) <= MAX_MODELS:
            raise Stop(f"The order names {len(models)} models: from 1 to {MAX_MODELS}, please.", 1)
        for m in models:
            if m not in MODELS:
                raise Stop(f"The order asks for a model the robot can't train: {m!r} (it knows {', '.join(MODELS)}).", 1)
        for m in models:
            if models.count(m) > 1:
                raise Stop(f"The order names {MODELS[m][0]} twice.", 1)
        given = o.get("estimates")
        if given is not None and not isinstance(given, dict):
            raise Stop("The order's estimates are not minutes per model.", 1)
        estimates = {m: MODELS[m][2] for m in models}
        for key, value in (given or {}).items():
            m = str(key).strip().lower()
            if m not in estimates:
                continue                                     # a model this run doesn't train
            minutes = whole_minutes(value)
            if minutes is None:
                raise Stop(f"The estimate for {MODELS[m][0]} ({value!r}): whole minutes from 1 to 600, please.", 1)
            estimates[m] = minutes
        return models, estimates

    def too_late(self):
        local = self.now() + timedelta(hours=self.cfg.utc_offset)
        h, m = self.cfg.latest_start
        return (local.hour, local.minute) >= (h, m), local

    def finish_by(self):
        """Today's FINISH_BY (local time) as a UTC time: the VM doesn't start a model that would end after it."""
        local = self.now() + timedelta(hours=self.cfg.utc_offset)
        h, m = self.cfg.finish_by
        return local.replace(hour=h, minute=m, second=0, microsecond=0) - timedelta(hours=self.cfg.utc_offset)

    # status.json
    def status(self):
        return self.cloud.read_json(f"{self.folder}/status.json") or {}

    def update(self, event=None, **fields):
        doc = self.status()
        doc.update(fields)
        if event:
            self.say(event)
            doc["events"] = (doc.get("events") or [])[-39:] + [{"at": iso(self.now()), "text": event}]
        doc["updated"] = iso(self.now())
        self.cloud.write_json(f"{self.folder}/status.json", doc)
        return doc

    # the whole run
    def go(self):
        # the doorbell first: its messages come off the queue whatever happens next, or they would start the job again
        if self.doorbell is not None:
            self.rang = self.doorbell.take_all()
            self.say(f"Started by the doorbell ({self.rang} ring{'s' if self.rang != 1 else ''})" if self.rang
                     else "No doorbell message: started by hand")
        late, local = self.too_late()
        if late:
            h, m = self.cfg.latest_start
            raise Stop(f"Too late to start a training: it is {local:%H:%M} and the VM shuts itself down around 7 pm. "
                       f"Runs start until {h:02d}:{m:02d}; any waiting order stays for the next run.", 2)
        o = self.check_order(self.get_order())
        uc, v = o["use_case"], o["version"]
        self.folder = f"models/{uc}/v{v}"
        old = self.status()
        # a version with a model: report.json at the run folder itself (one model, before 30 Nov 2026), or a run of
        # several models (each in its own folder) whose status says finished
        if self.cloud.exists(f"{self.folder}/report.json") or old.get("stage") == "finished":
            raise Stop(f"{uc} v{v} already has a model ({self.folder}/). Export a new version from MecWise to train "
                       f"again.", 2)
        if old.get("stage") and old.get("stage") not in TERMINAL:
            updated = parse_iso(old.get("updated"))
            if updated and self.now() - updated < timedelta(minutes=self.cfg.stale_minutes):
                raise Stop(f"{uc} v{v} is already being trained (since {old.get('started', '?')}, now: "
                           f"{old.get('message', old.get('stage'))}).", 2)

        started = iso(self.now())
        finish_by = iso(self.finish_by())
        models = o["models"]
        self.cloud.write_json(f"{self.folder}/order.json", {"format": ORDER_FORMAT, **o})
        doc = {"format": STATUS_FORMAT, "use_case": uc, "version": v, "dataset": f"datasets/{uc}/v{v}.zip",
               "stage": "starting_vm", "message": "Starting the VM", "started": started, "updated": started,
               "finished": None, "error": None, "result": None, "epoch": 0, "epochs": o["epochs"], "history": [],
               "log_tail": [], "events": [],
               "settings": {"epochs": o["epochs"], "resolution": o["resolution"], "start_from": o["start_from"],
                            "variant": MODELS[models[0]][1], "models": models, "run_name": o["run_name"]},
               "requested": {"by": o["requested_by"], "at": o["requested_at"], "order": o["source"]},
               "job": {"execution": self.cfg.execution},
               "vm": {"started_by_job": None, "stopped": None, "note": ""},
               "finish_by": finish_by, "current": None, "best": None,
               "models": [model_entry(m, o["estimates"][m], o["epochs"]) for m in models]}
        self.cloud.write_json(f"{self.folder}/status.json", doc)
        self.own_status = True
        h, m = self.cfg.finish_by
        self.say(f"Run folder {self.folder}/: {uc} v{v}, {o['epochs']} epochs at {o['resolution']} px, starting from "
                 f"{o['start_from'] or 'RF-DETR own weights'}; "
                 + ", ".join(f"{MODELS[x][0]} (about {o['estimates'][x]} min)" for x in models)
                 + f", each to end by {h:02d}:{m:02d}")

        # 3. the VM on
        state = self.arm.power_state()
        for _ in range(30):                                   # starting / stopping: wait until it settles
            if state in ("running", "deallocated", "stopped"):
                break
            self.say(f"The VM is {state}; waiting for it to settle")
            self.sleep(20)
            state = self.arm.power_state()
        if state == "running":
            self.update("The VM was already on, so it stays on afterwards",
                        vm={"started_by_job": False, "stopped": False, "note": "Left on: it was already on when the job started"})
        elif state in ("deallocated", "stopped"):
            self.update(f"Turning the VM on (it was {state})")
            self.vm_started_by_job = True
            self.arm.start()
            self.update("The VM is on", vm={"started_by_job": True, "stopped": None, "note": ""})
        else:
            raise Stop(f"The VM is '{state}', so nothing was started.", 1)
        for _ in range(30):
            if self.arm.agent_ready():
                break
            self.sleep(20)

        # 4. vm_train.py on the VM
        args = f"--use-case {uc} --version {v} --epochs {o['epochs']} --resolution {o['resolution']}"
        if o["start_from"]:
            args += f" --start-from {o['start_from']}"
        args += (f" --models {','.join(models)} --estimates " + ",".join(f"{x}={o['estimates'][x]}" for x in models)
                 + f" --finish-by {finish_by}")
        # written before the command: once vm_train.py runs, it is the one writing status.json
        self.update("Starting the training on the VM", stage="sent", message="Sent to the VM; waiting for it to begin")
        out, err = self.arm.run_powershell(START_SCRIPT, {"TrainArgs": base64.b64encode(args.encode()).decode()})
        first = (out.splitlines() or [""])[0].strip()
        if first.startswith("MISSING"):
            raise Stop(f"The VM is missing {first[8:]}. Copy the training files to C:\\train (see the setup steps).", 1)
        if first.startswith("OUTDATED"):
            raise Stop(f"The VM's training files are out of date ({first[8:].strip()}): copy the new training files "
                       f"(vm_train.py, train_rfdetr.py, and for D-FINE M train_dfine.py) to C:\\train on the VM (Remote "
                       f"Desktop, see the setup steps), then start the training again.", 1)
        if first.startswith("BUSY"):
            raise Stop("A training started earlier is still running on the VM, so this one didn't start.", 1)
        if not first.startswith("STARTED"):
            raise Stop(f"Could not start the training on the VM: {(out + ' ' + err).strip()[:400]}", 1)
        self.say("The VM took the training")

        # 5. follow it
        deadline = self.now() + timedelta(hours=self.cfg.max_hours)
        last_msg = None
        unread_since = None                                  # since when status.json couldn't be read
        while True:
            self.sleep(self.cfg.poll_seconds)
            try:
                st = self.status()
            except Exception as ex:                          # the cloud didn't answer: no news yet, try again next time
                if unread_since is None:
                    unread_since = self.now()
                    self.say(f"Could not read the run's status ({str(ex)[:200]}); trying again")
                if self.now() - unread_since > timedelta(minutes=self.cfg.stale_minutes):
                    raise Stop(f"The run's status could not be read for {self.cfg.stale_minutes} min: the cloud didn't "
                               f"answer ({str(ex)[:200]}).", 1)
                if self.now() > deadline:
                    raise Stop(f"Still not finished after {self.cfg.max_hours} hours, so the job stopped following it.", 1)
                continue
            if unread_since is not None:
                self.say("The run's status can be read again")
                unread_since = None
            stage, msg = st.get("stage"), st.get("message")
            if msg != last_msg:
                self.say(f"VM: {msg}")
                last_msg = msg
            if stage in TERMINAL:
                return st
            updated = parse_iso(st.get("updated"))
            if updated and self.now() - updated > timedelta(minutes=self.cfg.stale_minutes):
                state = self.arm.power_state()
                if state != "running":
                    raise Stop(f"The VM went {state} before the training finished (its 7 pm shutdown?).", 1)
                raise Stop(f"No news from the VM for {self.cfg.stale_minutes} min. The training may have crashed, or "
                           f"the VM can't reach the cloud (is the key in C:\\train\\key.txt still valid?). See "
                           f"C:\\train\\logs on the VM.", 1)
            if self.now() > deadline:
                raise Stop(f"Still not finished after {self.cfg.max_hours} hours, so the job stopped following it.", 1)

    def fail(self, text, stage):
        """The run's status says why it ended - unless it already ended by itself (vm_train.py said so). Each model
        still to come, or on the go, gets the reason too (end_fields). Returns the stage written, or None."""
        self.say(text)
        if not self.own_status:
            return None
        try:
            doc = self.status()
            if doc.get("stage") not in TERMINAL:
                fields = end_fields(doc, text, stage, self.now())
                self.update(text, **fields)
                return fields["stage"]
        except Exception as ex:
            self.say(f"(could not write the status: {ex})")
        return None

    def vm_off_if_ours(self):
        """6. The VM goes off only when this job turned it on and nobody is logged in."""
        try:
            people = who_is_on(self.arm)
        except Exception as ex:
            people = None
            self.say(f"Could not check who is logged in: {ex}")
        if people is None:
            return {"stopped": False, "note": "Left on: couldn't tell whether someone is logged in"}
        if people:
            names = ", ".join(p["user"] for p in people)
            return {"stopped": False, "note": f"Left on: {names} logged in to it"}
        self.say("Turning the VM off (the job turned it on, and nobody is logged in)")
        self.arm.deallocate()
        return {"stopped": True, "note": "Turned off by the job"}

    def ring_for_waiting(self):
        """7. An order still waiting after this run (e.g. another use case started meanwhile: one start of the job takes
        every doorbell message, and trains one order) gets the doorbell rung again, so the job runs once more. Only after
        a run that went as far as its own status (so it can't loop), and not after LATEST_START."""
        if self.doorbell is None or not self.own_status or self.too_late()[0]:
            return
        try:
            left = [name for name, _ in self.cloud.names(ORDERS) if name.lower().endswith(".json")]
            if not left:
                return
            self.doorbell.ring(left[0][len(ORDERS):])
            self.say(f"Rang the doorbell again for the order still waiting ({', '.join(n[len(ORDERS):] for n in left)})")
        except Exception as ex:
            self.say(f"Could not ring the doorbell again for the orders still waiting: {ex}")


def run(cfg, cloud, arm, now=utcnow, sleep=time.sleep, doorbell=None):
    r = Run(cfg, cloud, arm, now, sleep, doorbell)
    try:
        final = r.go()
        code = 0 if final.get("stage") == "finished" else 1
    except Stop as ex:
        code = ex.code
        if r.fail(str(ex), "failed" if ex.code == 1 else "gave_up") == "finished":
            code = 0                     # a model had finished before the run was cut short (30 Nov 2026): it is there
    except Exception as ex:                                  # Azure said no, or something unexpected
        code = 1
        if r.fail(f"Failed: {ex}", "failed") == "finished":
            code = 0

    if r.vm_started_by_job:
        try:
            vm = r.vm_off_if_ours()
        except Exception as ex:
            vm = {"stopped": False, "note": f"Could not turn the VM off: {ex}"}
            code = code or 1
        if r.own_status:
            try:
                r.update(vm["note"], vm={"started_by_job": True, **vm})
            except Exception as ex:
                r.say(f"{vm['note']} (could not write the status: {ex})")
        else:
            r.say(vm["note"])
    r.ring_for_waiting()                                     # after the VM is off: the next run starts it, and stops it
    r.say({0: "Done: a new model was trained", 1: "Ended without a new model", 2: "Nothing was trained"}.get(code, ""))
    return code


def main():
    cfg = Config()
    if not cfg.vm_id or not cfg.storage_url:
        sys.exit("Set VM_RESOURCE_ID and STORAGE_ACCOUNT_URL on the job (see the setup steps)")
    from azure.identity import DefaultAzureCredential
    from azure.storage.blob import ContainerClient
    cred = DefaultAzureCredential()        # with AZURE_CLIENT_ID set, the job's user-assigned identity
    cloud = Cloud(ContainerClient(cfg.storage_url, cfg.container, credential=cred))
    doorbell = Doorbell(f"{cfg.queue_url}/{cfg.queue_name}", cred) if cfg.queue_name else None
    sys.exit(run(cfg, cloud, Arm(cfg.vm_id, cred), doorbell=doorbell))


if __name__ == "__main__":
    main()

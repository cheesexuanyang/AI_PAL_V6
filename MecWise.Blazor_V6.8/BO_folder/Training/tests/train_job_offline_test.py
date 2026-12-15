"""Offline test of train_job/train_job.py (the cloud half of the training job): a dict stands in for the ai-training
container, a fake VM answers Azure's calls and plays vm_train.py's part, and a fake clock runs a 40-minute training
in no time. Also Azure's long-running-operation answers (202 + Location) for the REST part, orders of several models
(30 Nov 2026), and the start command's file checks run in PowerShell against a stand-in folder (the scheduled task
part is cut off). Nothing touches Azure or the VM.

    C:\\yolo\\rfvenv\\Scripts\\python.exe train_job_offline_test.py
"""
import base64
import io
import json
import sys
from contextlib import redirect_stdout
from datetime import datetime, timedelta, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "train_job"))
import train_job as tj   # noqa: E402

failures = []


def check(ok, what):
    print(("  ok    " if ok else "  FAIL  ") + what)
    if not ok:
        failures.append(what)


class Clock:
    def __init__(self, local_hhmm="10:00"):
        h, m = map(int, local_hhmm.split(":"))
        self.t = datetime(2026, 10, 16, h, m, tzinfo=timezone.utc) - timedelta(hours=8)    # local = UTC+8
        self.hooks = []

    def now(self):
        return self.t

    def sleep(self, s):
        self.t += timedelta(seconds=s)
        for h in self.hooks:
            h(self.t)


class FakeCloud:
    def __init__(self, clock, blobs=None):
        self.clock, self.blobs = clock, {}
        self.writes = []
        self.docs = []          # (name, doc) of every write by the job, as written
        for name, doc in (blobs or {}).items():
            self.put(name, doc)

    def put(self, name, doc):
        self.blobs[name] = (json.dumps(doc), self.clock.now())

    def names(self, prefix, nested=False):
        out = []
        for name, (_, t) in self.blobs.items():
            if name.startswith(prefix) and (nested or "/" not in name[len(prefix):]):
                out.append((name, t))
        return out

    def exists(self, name):
        return name in self.blobs

    def read_json(self, name):
        return json.loads(self.blobs[name][0]) if name in self.blobs else None

    def write_json(self, name, doc):
        self.writes.append(name)
        self.docs.append((name, json.loads(json.dumps(doc))))
        self.put(name, doc)

    def take(self, name):
        if name not in self.blobs:
            return None
        raw = self.blobs.pop(name)[0]
        return json.loads(raw)


class FakeArm:
    """The VM. On the start command it plays vm_train.py: status updates on a timetable (minutes after the start)."""

    def __init__(self, clock, cloud, state="deallocated", people=(), script=None, start_reply="STARTED Running",
                 goes_off_at=None):
        self.clock, self.cloud, self.state = clock, cloud, state
        self.people = None if people is None else list(people)      # None = quser fails
        self.script = script if script is not None else default_script()
        self.start_reply = start_reply
        self.goes_off_at = goes_off_at
        self.calls, self.train_args, self.t0 = [], None, None
        clock.hooks.append(self.tick)

    def power_state(self):
        self.calls.append("state")
        return self.state

    def agent_ready(self):
        return self.state == "running"

    def start(self):
        self.calls.append("start")
        self.state = "running"

    def deallocate(self):
        self.calls.append("deallocate")
        self.state = "deallocated"

    def run_powershell(self, lines, params=None):
        if lines is tj.START_SCRIPT:
            self.calls.append("run:start")
            self.train_args = base64.b64decode(params["TrainArgs"]).decode()
            if self.start_reply.startswith("STARTED"):
                self.t0 = self.clock.now()
            return self.start_reply, ""
        if lines is tj.WHO_SCRIPT:
            self.calls.append("run:who")
            if self.people is None:
                return "", "quser failed"
            if not self.people:
                return "EXIT 1\nNo User exists for *", ""
            rows = "\n".join(f" {p}   rdp-tcp#0   2  Active   .  10/16/2026 9:12 AM" for p in self.people)
            return "EXIT 0\n USERNAME  SESSIONNAME  ID  STATE  IDLE TIME  LOGON TIME\n" + rows, ""
        raise AssertionError("unknown script")

    def tick(self, now):
        if self.t0 is None:
            return
        mins = (now - self.t0).total_seconds() / 60
        if self.goes_off_at is not None and mins >= self.goes_off_at:
            self.state = "deallocated"
            return
        folder = f"models/{self.train_args.split()[1]}/v{self.train_args.split()[3]}"
        while self.script and self.script[0][0] <= mins:
            _, fields = self.script.pop(0)
            doc = self.cloud.read_json(f"{folder}/status.json") or {}
            doc.update(fields)
            doc["updated"] = tj.iso(now)
            self.cloud.put(f"{folder}/status.json", doc)
            if fields.get("stage") == "finished":
                self.cloud.put(f"{folder}/report.json", {"score": {"mAP50": 0.45}})


def default_script():
    return [(1, {"stage": "checking_gpu", "message": "Checking the GPU"}),
            (2, {"stage": "preparing", "message": "Downloading the dataset"}),
            (3, {"stage": "training", "message": "Epoch 1 of up to 100", "epoch": 0}),
            (20, {"stage": "training", "message": "Epoch 20 of up to 100", "epoch": 19}),
            (38, {"stage": "scoring", "message": "Scoring"}),
            (40, {"stage": "finished", "message": "Finished: mAP50 0.45", "result": {"map50": 0.45}})]


def base_blobs(**extra):
    b = {"datasets/PADDY/v3.zip": {}, "datasets/PADDY/v3.json": {}, "datasets/PADDY/v4.zip": {},
         "models/PADDY/v3/report.json": {"score": {"mAP50": 0.42}}}
    b.update(extra)
    return b


class FakeDoorbell:
    def __init__(self, rings):
        self.rings, self.taken = rings, None
        self.rung = []          # messages the job put back (ring_for_waiting)
        self.calls = None       # the fake VM's call list, so the order of "deallocate" and "ring" shows

    def take_all(self):
        self.taken = self.rings
        return self.rings

    def ring(self, text):
        self.rung.append(text)
        if self.calls is not None:
            self.calls.append("ring")


def go(local="10:00", blobs=None, env=None, doorbell=None, cloud_cls=None, **arm_kw):
    clock = Clock(local)
    cloud = (cloud_cls or FakeCloud)(clock, base_blobs() if blobs is None else blobs)
    arm = FakeArm(clock, cloud, **arm_kw)
    if doorbell is not None:
        doorbell.calls = arm.calls
    cfg = tj.Config({"VM_RESOURCE_ID": "/subscriptions/x/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm",
                     "STORAGE_ACCOUNT_URL": "https://x", **(env or {})})
    out = io.StringIO()
    with redirect_stdout(out):
        code = tj.run(cfg, cloud, arm, now=clock.now, sleep=clock.sleep, doorbell=doorbell)
    return code, cloud, arm, out.getvalue(), clock


def main():
    print("a normal Run now")
    code, cloud, arm, log, clock = go()
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 0 and st.get("stage") == "finished", "trains the newest dataset (v4, v3 already has a model) to the end")
    check(arm.train_args == "--use-case PADDY --version 4 --epochs 100 --resolution 640 --models rfdetr-medium "
                            "--estimates rfdetr-medium=35 --finish-by 2026-10-16T10:50:00Z",
          "the VM is told (one RF-DETR Medium, to end by 18:50 local = 10:50 UTC): " + str(arm.train_args))
    check(arm.calls[:2] == ["state", "start"] and arm.calls[-2:] == ["run:who", "deallocate"],
          "VM was off: turned on, and off again at the end (nobody logged in): " + " ".join(arm.calls))
    check(st.get("vm", {}).get("started_by_job") is True and st["vm"].get("stopped") is True,
          "status.json records that the job turned the VM on and off")
    order = cloud.read_json("models/PADDY/v4/order.json") or {}
    check(order.get("requested_by") == "Run now" and order.get("epochs") == 100, "order.json says who asked and how")
    check(st.get("requested", {}).get("by") == "Run now" and st.get("settings", {}).get("resolution") == 640,
          "the job's fields in status.json survive the VM's updates")
    check(not cloud.exists("models/PADDY/v3/status.json"), "the v3 folder (trained by hand) is not touched")
    check((clock.now() - Clock("10:00").now()) < timedelta(minutes=45), "follows the run minute by minute until it ends")

    code, cloud, arm, log, _ = go(state="running")
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 0 and "start" not in arm.calls and "deallocate" not in arm.calls and st["vm"]["started_by_job"] is False,
          "VM already on: not started, and left on afterwards")
    check("already on" in st["vm"]["note"], "the reason is in status.json: " + st["vm"]["note"])

    code, cloud, arm, log, _ = go(people=["cheexy"])
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 0 and "deallocate" not in arm.calls and "cheexy" in st["vm"]["note"],
          "the job turned it on, but someone is logged in at the end: left on (" + st["vm"]["note"] + ")")

    code, cloud, arm, log, _ = go(people=None)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check("deallocate" not in arm.calls and "couldn't tell" in st["vm"]["note"],
          "can't tell who is logged in: left on")

    print("runs that don't start")
    blobs = base_blobs(**{"orders/train/o1.json": {"use_case": "PADDY", "version": 4}})
    code, cloud, arm, log, _ = go(local="18:15", blobs=blobs)
    check(code == 2 and not arm.calls and cloud.exists("orders/train/o1.json") and not cloud.writes,
          "after 18:00: nothing starts, nothing is written, the waiting order stays")
    check("Too late" in log, "and the job's log says why")

    blobs = base_blobs()
    del blobs["datasets/PADDY/v4.zip"]
    code, cloud, arm, log, _ = go(blobs=blobs)
    check(code == 2 and not arm.calls and not cloud.writes and "already has a model" in log,
          "newest dataset already trained: nothing starts, the trained folder isn't touched")

    blobs = base_blobs(**{"models/PADDY/v4/status.json": {"stage": "training", "message": "Epoch 5",
                                                          "updated": "2026-10-16T01:55:00Z", "started": "x"}})
    code, cloud, arm, log, _ = go(blobs=blobs)
    check(code == 2 and not arm.calls and not cloud.writes and "already being trained" in log,
          "a run of the same version is going (news 5 min ago): refused, its status untouched")

    blobs = base_blobs(**{"models/PADDY/v4/status.json": {"stage": "training", "updated": "2026-10-15T01:00:00Z"}})
    code, cloud, arm, log, _ = go(blobs=blobs)
    check(code == 0, "a run that went silent a day ago doesn't block a new one")

    code, cloud, arm, log, _ = go(blobs={"datasets/PADDY/readme.txt": {}})
    check(code == 2 and not arm.calls and "No dataset for PADDY" in log, "no dataset at all: says to export one")

    print("orders (what MecWise's button will leave)")
    blobs = base_blobs(**{"orders/train/a.json": {"use_case": "paddy", "version": 4, "epochs": 50, "resolution": 640,
                                                  "start_from": "models/PADDY/v3", "run_name": "Oct photos",
                                                  "requested_by": "eplatform", "requested_at": "2026-10-16T01:00:00Z"}})
    code, cloud, arm, log, _ = go(blobs=blobs)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 0 and not cloud.exists("orders/train/a.json"), "the order is taken (removed from orders/train/)")
    check(arm.train_args == "--use-case PADDY --version 4 --epochs 50 --resolution 640 --start-from models/PADDY/v3 "
                            "--models rfdetr-medium --estimates rfdetr-medium=35 --finish-by 2026-10-16T10:50:00Z",
          "its settings reach the VM: " + str(arm.train_args))
    check(st["settings"]["run_name"] == "Oct photos" and st["requested"]["by"] == "eplatform"
          and st["requested"]["order"] == "orders/train/a.json", "run name and who asked are in status.json")

    for bad, why in [({"use_case": "PADDY", "version": 4, "resolution": 650}, "Image size 650"),
                     ({"use_case": "PADDY", "version": 9}, "no dataset v9"),
                     ({"use_case": "PADDY", "version": 4, "start_from": "models/PADDY/v4"}, "didn't finish training"),
                     ({"use_case": "PA DDY", "version": 4}, "no valid use case")]:
        code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/b.json": bad}))
        check(code == 1 and not arm.calls and why in log and not cloud.exists("orders/train/b.json"),
              f"a bad order ({why}) is refused before the VM is touched")

    print("the doorbell (MecWise's Export & start training)")
    order = {"use_case": "PADDY", "version": 4, "epochs": 50, "resolution": 640, "start_from": "models/PADDY/v3",
             "requested_by": "eplatform"}
    bell = FakeDoorbell(1)
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/PADDY_v4_x.json": order}), doorbell=bell)
    check(code == 0 and bell.taken == 1 and "--epochs 50" in (arm.train_args or "") and "Started by the doorbell" in log,
          "a ring with an order waiting: the ring comes off the queue, the order is trained")
    bell = FakeDoorbell(1)
    code, cloud, arm, log, _ = go(doorbell=bell)
    check(code == 2 and bell.taken == 1 and not arm.calls and not cloud.writes and "no order was waiting" in log,
          "a ring with no order: nothing starts (it doesn't fall back to the newest dataset)")
    bell = FakeDoorbell(1)
    code, cloud, arm, log, _ = go(local="18:10", blobs=base_blobs(**{"orders/train/PADDY_v4_x.json": order}), doorbell=bell)
    check(code == 2 and bell.taken == 1 and not arm.calls and cloud.exists("orders/train/PADDY_v4_x.json"),
          "a ring after 18:00: the ring is cleared (or it would start the job again all night), the order waits")
    bell = FakeDoorbell(0)
    code, cloud, arm, log, _ = go(doorbell=bell)
    check(code == 0 and arm.train_args.startswith("--use-case PADDY --version 4") and "started by hand" in log,
          "no ring (Run now by hand): the newest dataset, as before")

    print("things going wrong")
    code, cloud, arm, log, _ = go(start_reply="MISSING C:\\train\\vm_train.py")
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 1 and st.get("stage") == "failed" and "vm_train.py" in st.get("message", "") and arm.calls[-1] == "deallocate",
          "files missing on the VM: failed with what to copy, and the VM turned off again")

    script = [(1, {"stage": "checking_gpu"}), (31, {"stage": "gave_up", "message": "Gave up after 30 min: busy"})]
    code, cloud, arm, log, _ = go(script=script)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 1 and st.get("stage") == "gave_up" and arm.calls[-1] == "deallocate",
          "the VM gave up waiting for the GPU: the job ends, VM off (the job had turned it on)")

    script = [(1, {"stage": "checking_gpu"}), (3, {"stage": "training", "message": "Epoch 1"})]
    code, cloud, arm, log, _ = go(script=script)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 1 and "No news from the VM for 30 min" in st.get("message", "") and arm.calls[-1] == "deallocate",
          "the VM goes silent mid-training: failed after 30 min with where to look, VM off")

    code, cloud, arm, log, _ = go(script=[(1, {"stage": "training"})], goes_off_at=10)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 1 and "went deallocated" in st.get("message", ""), "the VM goes off mid-training: said so")

    code, cloud, arm, log, _ = go(script=[(1, {"stage": "training"})] + [(m, {"stage": "training"}) for m in range(2, 400)],
                                  env={"MAX_HOURS": "2"})
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 1 and "after 2.0 hours" in st.get("message", ""), "a run longer than MAX_HOURS: the job stops following it")

    print("19 Oct fixes: orders the robot missed, and a cloud hiccup")
    test_fixes_19_oct()

    print("several models per run (30 Nov 2026)")
    test_several_models()
    print("the start command's file checks, run in PowerShell")
    test_start_script()

    print("Azure's answers (the REST part)")
    test_arm()
    test_doorbell_rest()

    print("\nALL CHECKS PASSED" if not failures else f"\n{len(failures)} CHECK(S) FAILED")
    return 1 if failures else 0


class FlakyCloud(FakeCloud):
    """Reads of status.json fail while fail_reads > 0 (counting down per read) or while always_fail is set."""
    fail_reads, always_fail = 0, False

    def read_json(self, name):
        if name.endswith("status.json") and (self.always_fail or self.fail_reads > 0):
            self.fail_reads = max(0, self.fail_reads - 1)
            raise ConnectionError("The read operation timed out")
        return super().read_json(name)


class CalmArm(FakeArm):
    """The fake VM keeps writing its status while the job's reads fail: it is the job's link to the cloud that is down."""

    def tick(self, now):
        saved = (self.cloud.fail_reads, self.cloud.always_fail)
        self.cloud.fail_reads, self.cloud.always_fail = 0, False
        try:
            super().tick(now)
        finally:
            self.cloud.fail_reads, self.cloud.always_fail = saved


def test_fixes_19_oct():
    order = {"use_case": "PADDY", "version": 4, "epochs": 100, "resolution": 640, "start_from": "", "requested_by": "eplatform"}

    # two orders of one use case: the newer version is trained, the older dropped
    blobs = base_blobs(**{"datasets/PADDY/v5.zip": {}, "orders/train/PADDY_v4_a.json": order,
                          "orders/train/PADDY_v5_b.json": dict(order, version=5)})
    code, cloud, arm, log, _ = go(blobs=blobs, doorbell=FakeDoorbell(1))
    check(code == 0 and "--version 5" in (arm.train_args or "") and not cloud.names("orders/train/") and "Dropped the older order" in log,
          "two PADDY orders waiting: v5 is trained, the older v4 order is dropped")

    # two use cases: one is trained; the other's order gets the doorbell rung again, after the VM is off
    blobs = base_blobs(**{"datasets/CHILLI/v1.zip": {}, "orders/train/PADDY_v4_x.json": order,
                          "orders/train/CHILLI_v1_y.json": dict(order, use_case="CHILLI", version=1)})
    bell = FakeDoorbell(2)
    code, cloud, arm, log, _ = go(blobs=blobs, doorbell=bell)
    left = [n for n, _ in cloud.names("orders/train/")]
    check(code == 0 and "--use-case CHILLI" in (arm.train_args or "") and left == ["orders/train/PADDY_v4_x.json"]
          and bell.rung == ["PADDY_v4_x.json"], "two use cases: CHILLI trained, the doorbell rung again for PADDY's order")
    check(arm.calls[-2:] == ["deallocate", "ring"], "...rung after the VM was turned off: " + " ".join(arm.calls[-3:]))

    bell = FakeDoorbell(1)
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/PADDY_v4_x.json": order}), doorbell=bell)
    check(code == 0 and bell.rung == [], "nothing else waiting after a run: no ring")

    bell = FakeDoorbell(1)
    code, cloud, arm, log, _ = go(local="18:10", blobs=base_blobs(**{"orders/train/PADDY_v4_x.json": order}), doorbell=bell)
    check(code == 2 and bell.rung == [] and cloud.exists("orders/train/PADDY_v4_x.json"),
          "too late (18:10): the order waits and no ring (it would start the job again all evening)")

    blobs = base_blobs(**{"orders/train/A.json": dict(order, version=3), "orders/train/B.json": dict(order, use_case="CHILLI", version=1),
                          "datasets/CHILLI/v1.zip": {}})
    bell = FakeDoorbell(1)
    code, cloud, arm, log, _ = go(blobs=blobs, doorbell=bell)
    check(code == 2 and "already has a model" in log and bell.rung == [] and not arm.calls,
          "an order refused before any run (v3 already trained): no ring, so it can't loop")

    bell = FakeDoorbell(1)
    code, cloud, arm, log, _ = go(local="18:03", blobs=base_blobs(**{"orders/train/PADDY_v4_x.json": order}), doorbell=bell)
    check(code == 0 and "--version 4" in (arm.train_args or ""), "an order made just before 18:00, the job awake at 18:03: trained (LATEST_START 18:05)")

    # a cloud hiccup while following: no news yet, not a failure
    armed = {"on": False}
    def blip(now):
        if not armed["on"] and getattr(go_state["arm"], "t0", None) is not None and (now - go_state["arm"].t0) >= timedelta(minutes=10):
            armed["on"] = True
            go_state["cloud"].fail_reads = 3            # three reads in a row fail
    go_state = {}
    clock = Clock("10:00")
    cloud = FlakyCloud(clock, base_blobs())
    arm = CalmArm(clock, cloud)
    go_state.update(cloud=cloud, arm=arm)
    clock.hooks.append(blip)
    cfg = tj.Config({"VM_RESOURCE_ID": "/subscriptions/x/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm",
                     "STORAGE_ACCOUNT_URL": "https://x"})
    out = io.StringIO()
    with redirect_stdout(out):
        code = tj.run(cfg, cloud, arm, now=clock.now, sleep=clock.sleep)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(armed["on"] and code == 0 and st.get("stage") == "finished" and "Could not read the run's status" in out.getvalue()
          and "can be read again" in out.getvalue(), "3 failed reads of the status mid-run: the run still finishes")

    clock2 = Clock("10:00")
    cloud2 = FlakyCloud(clock2, base_blobs())
    arm2 = CalmArm(clock2, cloud2, script=[(m, {"stage": "training"}) for m in range(1, 200)])
    def cut(now):
        if getattr(arm2, "t0", None) is not None and (now - arm2.t0) >= timedelta(minutes=5):
            cloud2.always_fail = True
    clock2.hooks.append(cut)
    out = io.StringIO()
    with redirect_stdout(out):
        code = tj.run(cfg, cloud2, arm2, now=clock2.now, sleep=clock2.sleep)
    check(code == 1 and "could not be read for 30 min" in out.getvalue(), "the status can't be read for 30 min: the run ends, saying why")


def first_status(cloud):
    """The status.json the job wrote first, before any news from the VM."""
    return next((doc for name, doc in cloud.docs if name.endswith("/status.json")), {})


def model(mid, stage, **fields):
    """A "models" entry as vm_train.py writes it."""
    return dict({"id": mid, "name": tj.MODELS[mid][0], "stage": stage, "message": stage, "error": None, "result": None},
                **fields)


def test_several_models():
    order = {"format": "mecwise-train-order/2", "use_case": "PADDY", "version": 4, "epochs": 100, "resolution": 640,
             "start_from": "", "requested_by": "eplatform", "models": ["rfdetr-medium", "rfdetr-large"],
             "estimates": {"rfdetr-medium": 35, "rfdetr-large": 60}, "company": "SDA", "site": "DESKTOP-PC/MecWiseHRV68_STD"}
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/PADDY_v4_x.json": order}), doorbell=FakeDoorbell(1))
    check(code == 0 and arm.train_args == "--use-case PADDY --version 4 --epochs 100 --resolution 640 --models "
          "rfdetr-medium,rfdetr-large --estimates rfdetr-medium=35,rfdetr-large=60 --finish-by 2026-10-16T10:50:00Z",
          "an order of two models: both, in order, with their estimates, reach the VM: " + str(arm.train_args))
    st = first_status(cloud)
    ms = st.get("models") or []
    check(st.get("format") == "mecwise-train-status/2" and [m.get("id") for m in ms] == ["rfdetr-medium", "rfdetr-large"]
          and all(m.get("stage") == "waiting" for m in ms) and [m.get("est_minutes") for m in ms] == [35, 60]
          and [m.get("name") for m in ms] == ["RF-DETR Medium", "RF-DETR Large"],
          "the first status (/2): every model waiting, with its name and estimate")
    check(st.get("finish_by") == "2026-10-16T10:50:00Z" and st.get("current") is None and st.get("best") is None
          and st.get("settings", {}).get("models") == ["rfdetr-medium", "rfdetr-large"]
          and st.get("settings", {}).get("variant") == "medium" and ms[0].get("epochs") == 100
          and ms[0].get("history") == [] and ms[0].get("result") is None and ms[0].get("log_tail") == [],
          "...finish_by, current and best empty, settings.models, and settings.variant = the first model's size")
    saved = cloud.read_json("models/PADDY/v4/order.json") or {}
    check(saved.get("format") == "mecwise-train-order/2" and saved.get("models") == ["rfdetr-medium", "rfdetr-large"]
          and saved.get("estimates") == {"rfdetr-medium": 35, "rfdetr-large": 60}, "order.json keeps the models and estimates")
    check(saved.get("company") == "SDA" and saved.get("site") == order["site"],
          "order.json keeps which MecWise asked and its company (the notification job needs them)")

    o = dict(order, models=["rfdetr-large", "rfdetr-small"], estimates={"rfdetr-large": "70", "rfdetr-nano": 5})
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/b.json": o}))
    check(code == 0 and " --models rfdetr-large,rfdetr-small --estimates rfdetr-large=70,rfdetr-small=25 " in (arm.train_args or ""),
          'estimates: "70" is fine, a model without one gets its usual time (Small 25), one for a model not in the run is ignored')
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/b.json": dict(order, models=["rfdetr-nano"],
                                                                                    estimates={"rfdetr-nano": 40.0})}))
    check(code == 0 and " --models rfdetr-nano --estimates rfdetr-nano=40 " in (arm.train_args or ""), "an estimate of 40.0 = 40 minutes")
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/b.json": dict(order, models=["rfdetr-medium", "dfine-m"],
                                                                                    estimates={"rfdetr-medium": 38})}))
    check(code == 0 and " --models rfdetr-medium,dfine-m --estimates rfdetr-medium=38,dfine-m=45 " in (arm.train_args or "")
          and [m.get("name") for m in first_status(cloud).get("models", [])] == ["RF-DETR Medium", "D-FINE M"],
          "D-FINE M (7 Dec 2026) is a model the robot takes: its usual 45 minutes, its name in the first status")
    o1 = {"format": "mecwise-train-order/1", "use_case": "PADDY", "version": 4, "epochs": 80, "resolution": 640}
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/b.json": o1}))
    check(code == 0 and arm.train_args.endswith("--epochs 80 --resolution 640 --models rfdetr-medium --estimates "
                                                "rfdetr-medium=35 --finish-by 2026-10-16T10:50:00Z")
          and [m["id"] for m in first_status(cloud).get("models", [])] == ["rfdetr-medium"],
          "an order /1 (no models): one RF-DETR Medium, as before")

    print("  - finish-by: today's FINISH_BY (local) in UTC")
    code, cloud, arm, log, _ = go(env={"FINISH_BY": "17:30"})
    check((arm.train_args or "").endswith("--finish-by 2026-10-16T09:30:00Z"), "FINISH_BY 17:30 local = 09:30 UTC")
    code, cloud, arm, log, _ = go(local="00:30")
    check((arm.train_args or "").endswith("--finish-by 2026-10-16T10:50:00Z"),
          "just after midnight local (16:30 UTC the day before): today's 18:50 local, 10:50 UTC")
    code, cloud, arm, log, _ = go(env={"UTC_OFFSET_HOURS": "7"})
    check((arm.train_args or "").endswith("--finish-by 2026-10-16T11:50:00Z"), "UTC_OFFSET_HOURS 7: 18:50 local = 11:50 UTC")

    print("  - orders refused")
    for bad, why in [(dict(order, models=["rfdetr-xl"]), "can't train: 'rfdetr-xl'"),
                     (dict(order, models=["rfdetr-large", "rfdetr-large"]), "names RF-DETR Large twice"),
                     (dict(order, models=[]), "names 0 models"),
                     (dict(order, models=["rfdetr-medium"] * 7), "names 7 models"),
                     (dict(order, models="rfdetr-medium"), "not a list of model names"),
                     (dict(order, estimates={"rfdetr-large": 0}), "estimate for RF-DETR Large (0)"),
                     (dict(order, estimates={"rfdetr-large": 601}), "estimate for RF-DETR Large (601)"),
                     (dict(order, estimates={"rfdetr-large": 2.5}), "whole minutes from 1 to 600"),
                     (dict(order, estimates={"rfdetr-large": True}), "whole minutes from 1 to 600"),
                     (dict(order, estimates=[35, 60]), "not minutes per model"),
                     (dict(order, start_from="models/PADDY/v3"), "works with one model per run")]:
        code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/b.json": bad}))
        check(code == 1 and not arm.calls and why in log and not cloud.exists("orders/train/b.json") and not cloud.writes,
              f"refused before the VM is touched: {why}")

    print("  - start from one model of an earlier run")
    one = dict(order, models=["rfdetr-large"], start_from="models/PADDY/v3/rfdetr-large")
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"models/PADDY/v3/rfdetr-large/report.json": {},
                                                      "orders/train/c.json": one}))
    check(code == 0 and " --start-from models/PADDY/v3/rfdetr-large --models rfdetr-large " in (arm.train_args or ""),
          "models/PADDY/v3/rfdetr-large (a run of several models): passed on to the VM")
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/c.json": dict(one, start_from="models/PADDY/v3/rfdetr-small")}))
    check(code == 1 and not arm.calls and "didn't finish training" in log, "...one without a report.json can't be started from")
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/c.json": dict(one, start_from="models/CHILLI/v3/rfdetr-large")}))
    check(code == 1 and not arm.calls and "expected models/PADDY/v<N> or models/PADDY/v<N>/<model id>" in log,
          "...nor another use case's model")

    print("  - the VM has the older vm_train.py / train_rfdetr.py")
    code, cloud, arm, log, _ = go(start_reply="OUTDATED vm_train.py, train_rfdetr.py")
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    check(code == 1 and st.get("stage") == "failed" and arm.calls[-1] == "deallocate"
          and "(vm_train.py, train_rfdetr.py): copy the new training files (vm_train.py, train_rfdetr.py, and for D-FINE M "
              "train_dfine.py) to C:\\train" in st.get("message", ""),
          "failed with what to copy, and the VM turned off again: " + st.get("message", "")[:110])
    check([m.get("stage") for m in st.get("models", [])] == ["not_run"] and st.get("current") is None
          and st["models"][0].get("message") == "Not trained: the run ended before its turn.",
          "...its model is not_run (the run ended before its turn), not left waiting")

    print("  - already trained: the old layout, or a finished run of several models")
    blobs = base_blobs(**{"models/PADDY/v4/status.json": {"format": "mecwise-train-status/2", "stage": "finished",
                                                          "models": [model("rfdetr-medium", "finished")]},
                          "models/PADDY/v4/rfdetr-medium/report.json": {}})
    code, cloud, arm, log, _ = go(blobs=blobs)
    check(code == 2 and not arm.calls and not cloud.writes and "already has a model" in log,
          "status.json says finished (no report.json at the run folder itself): not trained again, nothing touched")
    blobs = base_blobs(**{"models/PADDY/v4/status.json": {"format": "mecwise-train-status/2", "stage": "failed",
                                                          "models": [model("rfdetr-medium", "failed")]}})
    code, cloud, arm, log, _ = go(blobs=blobs)
    check(code == 0 and "--version 4" in (arm.train_args or ""), "a run whose models all failed can be trained again")

    print("  - the robot ends a run itself, part way")
    done = model("rfdetr-medium", "finished", result={"map50": 0.41, "found": 47, "of": 130, "wrong": 79})
    script = [(1, {"stage": "preparing", "current": 0, "models": [model("rfdetr-medium", "preparing"), model("rfdetr-large", "waiting")]}),
              (20, {"stage": "uploading", "current": 0, "models": [done, model("rfdetr-large", "waiting")]}),
              (22, {"stage": "training", "current": 1, "models": [done, model("rfdetr-large", "training")]})]
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/x.json": order}), script=script, goes_off_at=40)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    ms = st.get("models") or []
    check(code == 0 and st.get("stage") == "finished" and st.get("best") == "rfdetr-medium" and st.get("error") is None
          and (st.get("result") or {}).get("model") == "rfdetr-medium" and (st.get("result") or {}).get("map50") == 0.41,
          "the VM went off during model 2 after model 1 finished: the run is finished, with model 1 (exit 0)")
    check([m.get("stage") for m in ms] == ["finished", "failed"] and "went deallocated" in (ms[1].get("error") or "")
          and st.get("message", "").startswith("Finished: 1 of 2 models trained · best RF-DETR Medium, mAP50 0.41.")
          and st.get("current") is None, "...model 2 failed with the reason: " + st.get("message", "")[:120])
    script = [(1, {"stage": "training", "current": 0, "models": [model("rfdetr-medium", "training"), model("rfdetr-large", "waiting")]})]
    code, cloud, arm, log, _ = go(blobs=base_blobs(**{"orders/train/x.json": order}), script=script)
    st = cloud.read_json("models/PADDY/v4/status.json") or {}
    ms = st.get("models") or []
    check(code == 1 and st.get("stage") == "failed" and [m.get("stage") for m in ms] == ["failed", "not_run"]
          and "No news from the VM" in (ms[0].get("error") or "") and st.get("best") is None,
          "the VM goes silent during model 1: failed; model 1 failed with the reason, model 2 not_run")


def test_start_script():
    """The start command's checks (are the files there, are they the several-models ones) run for real in
    PowerShell, against a folder standing in for C:\\train. The part that makes and starts the scheduled task is cut
    off, so nothing is started."""
    import shutil
    import subprocess
    import tempfile
    ps = shutil.which("powershell") or shutil.which("pwsh")
    if not ps:
        print("  skip  no PowerShell on this machine")
        return
    lines = list(tj.START_SCRIPT)
    cut = next((i for i, line in enumerate(lines) if line.startswith("$old = Get-ScheduledTask")), None)
    check(cut is not None, "the start command checks the files before it touches the scheduled task")
    if cut is None:
        return
    tmp = Path(tempfile.mkdtemp())
    try:
        (tmp / "venv" / "Scripts").mkdir(parents=True)
        (tmp / "venv" / "Scripts" / "python.exe").write_bytes(b"")
        script = "\n".join(lines[:cut] + ["'WOULD START ' + $line"]).replace("C:\\train\\", str(tmp) + "\\")
        (tmp / "start.ps1").write_bytes(script.encode("utf-8"))

        def answer(line):
            p = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                                str(tmp / "start.ps1"), "-TrainArgs", base64.b64encode(line.encode()).decode()],
                               capture_output=True, text=True, timeout=120)
            return ((p.stdout or "") + (p.stderr or "")).strip()

        line = ("--use-case PADDY --version 4 --epochs 100 --resolution 640 --models rfdetr-medium,rfdetr-large "
                "--estimates rfdetr-medium=35,rfdetr-large=65 --finish-by 2026-10-16T10:50:00Z")
        out = answer(line)
        check(out.startswith("MISSING ") and out.endswith("key.txt"), "files missing: MISSING ... (" + out[-60:] + ")")
        (tmp / "key.txt").write_bytes(b"https://x/c?sig=1")
        (tmp / "vm_train.py").write_bytes(b'STATUS_FORMAT = "mecwise-train-status/1"\n')
        (tmp / "train_rfdetr.py").write_bytes(b'rep = {"format": "mecwise-model/1"}\n')
        out = answer(line)
        check(out == "OUTDATED vm_train.py, train_rfdetr.py", "both files older than several models: " + out[:80])
        shutil.copyfile(HERE.parent / "train_rfdetr.py", tmp / "train_rfdetr.py")
        out = answer(line)
        check(out == "OUTDATED vm_train.py", "only vm_train.py old: " + out[:80])
        out = answer("--use-case PADDY --version 4 --epochs 100 --resolution 640")
        check(out == "WOULD START --use-case PADDY --version 4 --epochs 100 --resolution 640",
              "a line without --models (an older robot) is not checked: " + out[:70])
        shutil.copyfile(HERE.parent / "vm_train.py", tmp / "vm_train.py")
        out = answer(line)
        check(out == "WOULD START " + line, "both files new: it goes on to start the training")
        # D-FINE M (7 Dec 2026): a vm_train.py of several models that doesn't know dfine-m would refuse the whole run
        dline = line.replace("rfdetr-medium,rfdetr-large", "rfdetr-medium,dfine-m").replace("rfdetr-large=65", "dfine-m=45")
        (tmp / "vm_train.py").write_bytes(b'STATUS_FORMAT = "mecwise-train-status/2"\nMODELS = {"rfdetr-medium": 1, "rfdetr-large": 2}\n')
        out = answer(dline)
        check(out == "OUTDATED vm_train.py", "an order with D-FINE M, the VM's vm_train.py of 30 Nov (no dfine-m): " + out[:80])
        out = answer(line)
        check(out == "WOULD START " + line, "...the same VM still takes an order of RF-DETR models only")
        shutil.copyfile(HERE.parent / "vm_train.py", tmp / "vm_train.py")
        out = answer(dline)
        check(out == "WOULD START " + dline, "...and the new vm_train.py takes the order with D-FINE M")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


class Resp:
    def __init__(self, code, body=None, headers=None):
        self.status_code, self._body, self.headers = code, body, headers or {}
        self.content = b"" if body is None else json.dumps(body).encode()
        self.text = self.content.decode()

    def json(self):
        return self._body if self._body is not None else {}


class FakeHttp:
    def __init__(self, routes):
        self.routes, self.seen = routes, []

    def _go(self, method, url, **kw):
        self.seen.append((method, url.split("?")[0].rsplit("/", 1)[-1], kw.get("json")))
        for key, replies in self.routes.items():
            if key[0] == method and key[1] in url:
                return replies.pop(0) if len(replies) > 1 else replies[0]
        raise AssertionError(f"no route for {method} {url}")

    def get(self, url, **kw):
        return self._go("GET", url, **kw)

    def post(self, url, **kw):
        return self._go("POST", url, **kw)


class Cred:
    def get_token(self, scope):
        class T:
            token = "t"
        return T()


def test_arm():
    vm = "/subscriptions/s/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-gpu-t4"
    out = {"value": [{"code": "ComponentStatus/StdOut/succeeded", "message": "STARTED Running"},
                     {"code": "ComponentStatus/StdErr/succeeded", "message": ""}]}
    http = FakeHttp({("POST", "/runCommand"): [Resp(409, {"error": {"code": "Conflict", "message": "Run command extension execution is in progress"}}),
                                               Resp(202, headers={"Location": "https://m/op/1", "Retry-After": "5"})],
                     ("GET", "/op/1"): [Resp(202, headers={"Retry-After": "5"}), Resp(200, out)]})
    sleeps = []
    arm = tj.Arm(vm, Cred(), http=http, sleep=sleeps.append)
    stdout, stderr = arm.run_powershell(["'hi'"], {"TrainArgs": "abc"})
    posted = [j for m, _, j in http.seen if m == "POST"][-1]
    check(stdout == "STARTED Running" and stderr == "", "run command: 202 + Location, polled until 200, StdOut read")
    check(60 in sleeps, "run command: 'execution in progress' (409) is retried after a minute")
    check(posted == {"commandId": "RunPowerShellScript", "script": ["'hi'"], "parameters": [{"name": "TrainArgs", "value": "abc"}]},
          "run command body: RunPowerShellScript, the script lines and the parameters")

    http = FakeHttp({("POST", "/start"): [Resp(202, headers={"Azure-AsyncOperation": "https://m/async/2", "Location": "https://m/op/2"})],
                     ("GET", "/async/2"): [Resp(200, {"status": "InProgress"}), Resp(200, {"status": "Succeeded"})],
                     ("GET", "/op/2"): [Resp(200)]})
    tj.Arm(vm, Cred(), http=http, sleep=lambda s: None).start()
    check([u for m, u, _ in http.seen] == ["start", "2", "2", "2"], "start: followed through Azure-AsyncOperation to Succeeded")

    http = FakeHttp({("POST", "/deallocate"): [Resp(403, {"error": {"code": "AuthorizationFailed", "message": "no"}})]})
    try:
        tj.Arm(vm, Cred(), http=http, sleep=lambda s: None).deallocate()
        check(False, "403 is an error")
    except tj.ArmError as ex:
        check("Virtual Machine Contributor" in str(ex), "no permission (403): the error names the missing role")

    http = FakeHttp({("GET", "/instanceView"): [Resp(200, {"statuses": [{"code": "ProvisioningState/succeeded"},
                                                                         {"code": "PowerState/deallocated"}],
                                                           "vmAgent": {"statuses": [{"displayStatus": "Not Ready"}]}})]})
    arm = tj.Arm(vm, Cred(), http=http, sleep=lambda s: None)
    check(arm.power_state() == "deallocated" and arm.agent_ready() is False, "power state and agent readiness are read")

    http = FakeHttp({("POST", "/start"): [Resp(202, headers={"Azure-AsyncOperation": "https://m/async/3"})],
                     ("GET", "/async/3"): [Resp(200, {"status": "Failed", "error": {"code": "QuotaExceeded", "message": "no T4 left"}})]})
    try:
        tj.Arm(vm, Cred(), http=http, sleep=lambda s: None).start()
        check(False, "a failed start is an error")
    except tj.ArmError as ex:
        check("QuotaExceeded" in str(ex), "a start Azure can't do (e.g. no capacity) comes back as the reason")


class XmlResp:
    def __init__(self, code, text=""):
        self.status_code, self.text, self.content = code, text, text.encode()


def test_doorbell_rest():
    two = ("<?xml version='1.0' encoding='utf-8'?><QueueMessagesList>"
           "<QueueMessage><MessageId>m1</MessageId><PopReceipt>p+1/=</PopReceipt><MessageText>orders/train/a.json</MessageText></QueueMessage>"
           "<QueueMessage><MessageId>m2</MessageId><PopReceipt>p2</PopReceipt><MessageText>orders/train/b.json</MessageText></QueueMessage>"
           "</QueueMessagesList>")
    empty = "<?xml version='1.0' encoding='utf-8'?><QueueMessagesList />"

    class Http:
        def __init__(self, gets):
            self.gets, self.deleted, self.headers = gets, [], None

        def get(self, url, headers=None, timeout=None):
            self.headers = headers
            return self.gets.pop(0)

        def delete(self, url, headers=None, timeout=None):
            self.deleted.append(url.split("/messages/")[1])
            return XmlResp(204)

    http = Http([XmlResp(200, two), XmlResp(200, empty)])
    n = tj.Doorbell("https://acct.queue.core.windows.net/train-orders", Cred(), http=http).take_all()
    check(n == 2 and http.deleted == ["m1?popreceipt=p%2B1%2F%3D", "m2?popreceipt=p2"],
          "doorbell: both messages read and deleted (pop receipt escaped)")
    check(http.headers.get("Authorization") == "Bearer t" and http.headers.get("x-ms-version"),
          "doorbell: signed in with the job's identity (no key)")
    try:
        tj.Doorbell("https://acct.queue.core.windows.net/train-orders", Cred(), http=Http([XmlResp(403, "AuthorizationPermissionMismatch")])).take_all()
        check(False, "403 is an error")
    except tj.Stop as ex:
        check("Storage Queue Data Contributor" in str(ex), "doorbell: no permission (403) names the missing role")

    class Post:
        def __init__(self, code):
            self.code, self.seen = code, None

        def post(self, url, headers=None, data=None, timeout=None):
            self.seen = (url, headers, data)
            return XmlResp(self.code)

    http = Post(201)
    tj.Doorbell("https://acct.queue.core.windows.net/train-orders", Cred(), http=http).ring("PADDY_v4_x.json & <1>")
    url, headers, data = http.seen
    check(url == "https://acct.queue.core.windows.net/train-orders/messages?messagettl=86400" and headers.get("Authorization") == "Bearer t"
          and data == b"<QueueMessage><MessageText>PADDY_v4_x.json &amp; &lt;1&gt;</MessageText></QueueMessage>",
          "ringing again: one message posted, as MecWise posts it (text escaped, kept a day)")
    try:
        tj.Doorbell("https://acct.queue.core.windows.net/train-orders", Cred(), http=Post(403)).ring("x")
        check(False, "a refused ring is an error")
    except RuntimeError as ex:
        check("403" in str(ex), "a refused ring raises (the run notes it and carries on)")


if __name__ == "__main__":
    sys.exit(main())

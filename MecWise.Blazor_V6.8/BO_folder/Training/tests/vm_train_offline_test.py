"""Offline test of vm_train.py (the VM half of the training job): the GPU rules with a fake GPU, the progress reading
with fake logs and metrics, and (30 Nov 2026) a run of several models with a fake train_rfdetr.py and fake clocks,
plus train_rfdetr.py's boxes.json and test tiles on a small made-up example. Nothing touches the cloud, the GPU or
Ollama.

    C:\\yolo\\rfvenv\\Scripts\\python.exe vm_train_offline_test.py
"""
import io
import json
import os
import shutil
import sys
import tempfile
import time
from contextlib import redirect_stdout
from datetime import datetime, timedelta, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import vm_train as vt   # noqa: E402
import train_rfdetr as tr   # noqa: E402  (numpy, yaml and PIL only: rfdetr and torch load inside its main())

failures = []


def check(ok, what):
    print(("  ok    " if ok else "  FAIL  ") + what)
    if not ok:
        failures.append(what)


class MemSink:
    def __init__(self, doc=None):
        self.doc, self.writes = doc, 0

    def read(self):
        return json.loads(json.dumps(self.doc)) if self.doc is not None else None

    def write(self, doc):
        self.doc, self.writes = json.loads(json.dumps(doc)), self.writes + 1


class FakeVm:
    """A GPU with a list of programs; each look can change it (script = list of states, one per gpu_memory call)."""

    def __init__(self, states, people=None, ollama_frees=True, runner_frees=True, cmdlines=None):
        self.states, self.i = states, 0
        self.people_seq = people if isinstance(people, list) and people and isinstance(people[0], list) else [people]
        self.p = 0
        self.ollama_frees, self.runner_frees = ollama_frees, runner_frees
        self.cmdlines = cmdlines or {}
        self.unloaded, self.killed = 0, []
        self.freed = False

    def cur(self):
        return self.states[min(self.i, len(self.states) - 1)]

    def gpu_memory(self):
        s = self.cur()
        self.i += 1
        if s == "driver":
            raise vt.GpuDriverError("No devices were found")
        if self.freed:
            return {"total": 15360, "used": 300, "free": 15060}
        return {"total": 15360, "used": 15360 - s["free"], "free": s["free"]}

    def gpu_apps(self):
        s = self.states[min(max(self.i - 1, 0), len(self.states) - 1)]
        return [] if self.freed or s == "driver" else [dict(a) for a in s["apps"]]

    def people(self):
        v = self.people_seq[min(self.p, len(self.people_seq) - 1)]
        self.p += 1
        return v

    def command_line(self, pid):
        return self.cmdlines.get(pid, "")

    def ollama_unload(self):
        self.unloaded += 1
        if self.ollama_frees:
            self.freed = True
        return ["qwen3-vl:8b-instruct"]

    def stop_process(self, pid):
        self.killed.append(pid)
        if self.runner_frees:
            self.freed = True
        return True


def gate(vm, **kw):
    sink = MemSink()
    st = vt.Status(sink, {"format": vt.STATUS_FORMAT})
    sleeps = []
    clock = {"t": 0.0}

    def sleep(s):
        sleeps.append(s)
        clock["t"] += s

    with redirect_stdout(io.StringIO()):
        ok = vt.gpu_gate(vm, st, sleep=sleep, clock=lambda: clock["t"], **kw)
    # st.doc: the events of the last look are saved with the next update (main's "Training started")
    return ok, st.doc, sleeps


OLLAMA = {"pid": 2580, "name": "llama-server.exe", "mb": 12083}
PYTHON = {"pid": 4100, "name": "python.exe", "mb": 7300}
BUSY_OLLAMA = {"free": 3277, "apps": [OLLAMA]}


def main():
    print("parsing what the VM says")
    check(vt.parse_gpu_memory("15360, 11800, 3560\n") == {"total": 15360, "used": 11800, "free": 3560},
          "nvidia-smi memory line -> total / used / free")
    try:
        vt.parse_gpu_memory("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver.")
        check(False, "a driver failure is an error")
    except vt.GpuDriverError as ex:
        check("couldn't communicate" in str(ex), "a driver failure is an error, with nvidia-smi's own words")
    apps = vt.parse_gpu_apps("2580, C:\\Program Files\\Ollama\\lib\\ollama\\llama-server.exe, 11800\n"
                             "4100, C:\\train\\venv\\Scripts\\python.exe, 7300\n5000, [Not Found], [N/A]\n")
    check([(a["pid"], a["name"], a["mb"]) for a in apps] ==
          [(2580, "llama-server.exe", 11800), (4100, "python.exe", 7300), (5000, "[Not Found]", 0)],
          "nvidia-smi compute apps -> pid, program name without its folder, MiB ([N/A] = 0)")
    check(vt.parse_quser(1, "No User exists for *") == [], "quser: nobody logged in")
    q = vt.parse_quser(0, " USERNAME   SESSIONNAME  ID  STATE   IDLE TIME  LOGON TIME\n"
                          ">cheexy     rdp-tcp#0     2  Active          .  10/16/2026 9:12 AM\n"
                          " svadmin                  3  Disc         1:05  10/15/2026 4:00 PM\n")
    check(q == [{"user": "cheexy", "state": "Active"}, {"user": "svadmin", "state": "Disc"}],
          "quser: an active and a disconnected session both count as logged in")
    check(vt.parse_quser(5, "Access is denied") is None, "quser failing = can't tell (treated as someone on the VM)")

    print("the GPU rules")
    vm = FakeVm([{"free": 14336, "apps": []}], people=[])
    ok, doc, sleeps = gate(vm)
    check(ok and vm.unloaded == 0 and not vm.killed and not sleeps, "14 GB free: train at once, touch nothing")

    vm = FakeVm([BUSY_OLLAMA], people=[])
    ok, doc, sleeps = gate(vm)
    ev = " | ".join(e["text"] for e in doc.get("events", []))
    check(ok and vm.unloaded == 1 and not vm.killed and "Asked Ollama" in ev,
          "only Ollama on the GPU, nobody logged in: Ollama's model is cleared, then train")

    vm = FakeVm([BUSY_OLLAMA], people=[], ollama_frees=False)
    ok, doc, sleeps = gate(vm)
    ev = " | ".join(e["text"] for e in doc.get("events", []))
    check(ok and vm.killed == [2580] and "Stopped Ollama's model runner llama-server.exe" in ev,
          "Ollama's API doesn't free it (16 Oct: ollama ps empty, llama-server.exe held 11.8 GB): the runner is stopped")

    serve = {"pid": 900, "name": "ollama.exe", "mb": 200}
    runner = {"pid": 901, "name": "ollama.exe", "mb": 11800}
    vm = FakeVm([{"free": 3277, "apps": [serve, runner]}], people=[], ollama_frees=False,
                cmdlines={900: "ollama.exe serve", 901: "C:\\ollama\\ollama.exe runner --model x --port 5555"})
    ok, doc, sleeps = gate(vm)
    check(ok and vm.killed == [901], "an ollama.exe 'runner' is stopped; the Ollama service itself (serve) never")

    vm = FakeVm([BUSY_OLLAMA], people=[{"user": "cheexy", "state": "Disc"}])
    ok, doc, sleeps = gate(vm, wait_minutes=30, recheck_minutes=5)
    check(not ok and vm.unloaded == 0 and not vm.killed, "someone logged in: Ollama is left alone")
    check(sleeps == [300] * 6 and doc.get("stage") == "gave_up",
          "re-checks every 5 min and gives up after 30 min (6 waits)")
    check("cheexy (disconnected)" in doc.get("message", "") and "Nothing was trained" in doc.get("message", ""),
          "the give-up message says who is on the VM: " + doc.get("message", "")[:150])

    vm = FakeVm([{"free": 7000, "apps": [PYTHON]}], people=[])
    ok, doc, sleeps = gate(vm, wait_minutes=30, recheck_minutes=5)
    check(not ok and vm.unloaded == 0 and not vm.killed and "python.exe is using 7.1 GB" in doc.get("message", ""),
          "another program on the GPU: never stopped, only waited for, then named in the reason")

    vm = FakeVm([{"free": 3000, "apps": [OLLAMA, PYTHON]}], people=[])
    ok, doc, sleeps = gate(vm)
    check(not ok and vm.unloaded == 0 and not vm.killed, "Ollama plus another program: nothing is cleared")

    vm = FakeVm([BUSY_OLLAMA], people=None)
    ok, doc, sleeps = gate(vm)
    check(not ok and vm.unloaded == 0, "can't tell who is logged in: Ollama is left alone")

    vm = FakeVm([BUSY_OLLAMA], people=[[{"user": "cheexy", "state": "Active"}], [{"user": "cheexy", "state": "Active"}], []])
    ok, doc, sleeps = gate(vm)
    check(ok and vm.unloaded == 1 and sleeps.count(300) == 2,
          "the person logs off while it waits: Ollama is cleared at the next check, then train")

    vm = FakeVm(["driver"], people=[])
    ok, doc, sleeps = gate(vm)
    check(not ok and doc.get("stage") == "failed" and "isn't working" in doc.get("message", "") and not sleeps,
          "GPU driver failure: stops at once with the reason (no CPU training)")

    vm = FakeVm([{"free": 13000, "apps": [PYTHON]}, {"free": 13000, "apps": [PYTHON]}], people=[])
    ok, doc, sleeps = gate(vm, need_gb=8)
    check(ok and not vm.killed, "enough free next to another program: train, touch nothing")

    print("check-only (what the user can run over Remote Desktop)")
    vm = FakeVm([BUSY_OLLAMA], people=[])
    ok, doc, sleeps = gate(vm, act=False)
    check(ok and vm.unloaded == 0 and not vm.killed, "check-only, Ollama only: says it would clear it, clears nothing")
    vm = FakeVm([{"free": 7000, "apps": [PYTHON]}], people=[])
    ok, doc, sleeps = gate(vm, act=False)
    check(not ok and not sleeps and doc.get("stage") != "gave_up", "check-only, busy: says it would wait, doesn't wait")

    print("reading the progress")
    tmp = Path(tempfile.mkdtemp())
    try:
        csv_text = ("epoch,step,train/loss,val/mAP_50,val/ema_mAP_50,val/precision,val/recall,val/F1\n"
                    "0,25,,0.0025,0.0025,0.0098,0.0252,0.0141\n0,25,16.31,,,,,\n1,49,,,,,,\n"
                    "1,51,,0.0812,0.0712,0.11,0.2,0.14\n1,51,12.5,,,,,\n2,74,,0.10")
        (tmp / "metrics.csv").write_text(csv_text, encoding="utf-8")
        h = vt.read_history(tmp / "metrics.csv")
        check([x["epoch"] for x in h] == [1, 2, 3] and h[0]["train_loss"] == 16.31 and h[1]["map50"] == 0.0812,
              "metrics.csv -> one row per validated epoch with loss and scores (a half-written last line is fine)")
        check(vt.read_history(tmp / "nothing.csv") == [], "no metrics.csv yet -> no history")
        lines = vt.clean_lines("a\r\nEpoch 3:  10%|#  | 2/25\rEpoch 3:  50%|#####| 12/25\n"
                               "url https://x.blob.core.windows.net/c?sv=1&sig=SECRET123&se=2\n")
        check(lines[1] == "Epoch 3:  50%|#####| 12/25" and "SECRET123" not in lines[2] and "sig=***" in lines[2],
              "log lines: a progress bar keeps only its last state; a SAS signature is masked")
        err = vt.last_error(["[10:00:00] training RF-DETR", "Epoch 1:  40%|####", "Traceback (most recent call last):",
                             '  File "x.py", line 3', "torch.OutOfMemoryError: CUDA out of memory."])
        check(err == "torch.OutOfMemoryError: CUDA out of memory.", "the reason of a crash = the exception line")
        check(vt.last_error(["[10:00:01] PADDY v4: no validation tiles, so the model could not be scored"])
              .startswith("PADDY v4: no validation tiles"), "the reason of a refused dataset = train_rfdetr.py's text")
        v6 = ["Epoch 20: 100%|##########| 78/78", "Traceback (most recent call last):", '  File "trainer.py", line 1464, in save_checkpoint',
              "    self.strategy.save_checkpoint(checkpoint, filepath)", "OSError: [Errno 28] No space left on device",
              "Exception ignored while calling deallocator <function tqdm.__del__ at 0x1>:", "Traceback (most recent call last):",
              '  File "tqdm/std.py", line 1154, in __del__', "ImportError: sys.meta_path is None, Python is likely shutting down"]
        check(vt.last_error(v6) == "OSError: [Errno 28] No space left on device",
              "v6's real crash (16 Oct): the disk error, not the ImportError that came while Python was shutting down")
        check(vt.plain_error(vt.last_error(v6)).startswith("The VM's drive is full"), "and in plain words: " + vt.plain_error(vt.last_error(v6))[:60])
        check(vt.plain_error("ValueError: odd") == "ValueError: odd", "an unknown error stays as it was")

        # tidy_work: older run folders, downloads and temp go; the newest run folder stays
        w = tmp / "work"
        for name, old in (("run_PADDY_v4_20261016_1450", 3), ("run_PADDY_v6_20261016_1743", 1)):
            d = w / name
            d.mkdir(parents=True)
            (d / "checkpoint.pth").write_bytes(b"x" * 2048)
            t = time.time() - old * 3600
            os.utime(d, (t, t))
        (w / "download").mkdir()
        (w / "download" / "PADDY_v6.zip").write_bytes(b"z" * 1024)
        (w / "tmp").mkdir()
        (w / "tmp" / "tmpabc").write_bytes(b"t")
        removed = vt.tidy_work(w)
        names = sorted(n for n, _ in removed)
        check(names == ["download/PADDY_v6.zip", "run_PADDY_v4_20261016_1450", "tmp/tmpabc"] and (w / "run_PADDY_v6_20261016_1743").exists(),
              "tidy_work removes the older run, the downloads and the temp files, keeps the newest run: " + ", ".join(names))
        check(vt.disk_free_gb(tmp) is not None and vt.disk_free_gb(tmp) > 0, "disk_free_gb reads the drive")

        # watch_training: a fake training that writes its log and metrics over 4 looks
        log_path, run_dir = tmp / "t.log", tmp / "run"
        run_dir.mkdir()
        steps = [
            ("[10:00:00] downloading datasets/PADDY/v4.zip\n", None),
            ("[10:00:05] PADDY v4: classes a, b\n[10:00:30] training RF-DETR medium at 640px, up to 100 epochs\n", None),
            ("Epoch 0:  50%|#####| 12/25\r", "epoch,step,train/loss,val/mAP_50\n0,25,,0.01\n0,25,15.0,\n"),
            ("Epoch 1: 100%|##########| 25/25\n", "epoch,step,train/loss,val/mAP_50\n0,25,,0.01\n0,25,15.0,\n1,50,,0.05\n1,50,12.0,\n"),
            ("[10:09:00] scoring on 42 validation tiles\n[10:09:30] uploading models/PADDY/v4/report.json (0.0 MB)\n", None),
        ]

        class Proc:
            def __init__(self):
                self.n = 0

            def poll(self):
                if self.n < len(steps):
                    text, metrics = steps[self.n]
                    with open(log_path, "a", encoding="utf-8", newline="") as f:
                        f.write(text)
                    if metrics:
                        (run_dir / "metrics.csv").write_text(metrics, encoding="utf-8")
                    self.n += 1
                    return None
                return 0

        log_path.write_text("", encoding="utf-8")
        sink = MemSink({"stage": "sent", "requested": {"by": "Run now"}, "settings": {"run_name": "test"}})
        st = vt.Status(sink, {"format": vt.STATUS_FORMAT, "settings": {"epochs": 100, "run_name": ""}})
        seen, clock = [], {"t": 0.0}

        def sleep(s):
            clock["t"] += s
            seen.append((sink.doc.get("stage"), sink.doc.get("epoch"), sink.doc.get("message")))

        with redirect_stdout(io.StringIO()):
            code = vt.watch_training(Proc(), log_path, run_dir, st, 100, interval=120, sleep=sleep,
                                     clock=lambda: clock["t"])
        stages = [s for s, _, _ in seen]
        check(code == 0 and stages[:2] == ["preparing", "training"] and "uploading" in stages,
              "stages follow the log: " + " > ".join(dict.fromkeys(stages)))
        training_msgs = [m for s, e, m in seen if s == "training" and e]
        check(any("Epoch 3 of up to 100" in m and "min left" in m for m in training_msgs),
              "while training: the epoch, time so far and time left: " + (training_msgs[-1] if training_msgs else "-"))
        d = sink.doc
        check(d["requested"] == {"by": "Run now"} and d["settings"]["run_name"] == "test" and d["settings"]["epochs"] == 100,
              "the job's own fields (who asked, run name) are kept")
        check(len(d["history"]) == 2 and d["history"][1]["map50"] == 0.05 and d["log_tail"][-1].startswith("[10:09:30] uploading"),
              "the status carries the per-epoch scores and the last log lines")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("several models in one run (30 Nov 2026)")
    test_several_models()
    print("D-FINE M (phase 2, 7 Dec 2026)")
    test_dfine()
    print("boxes.json and the test tiles (train_rfdetr.py)")
    test_boxes_json()

    print("\nALL CHECKS PASSED" if not failures else f"\n{len(failures)} CHECK(S) FAILED")
    return 1 if failures else 0


# ---------------------------------------------------------------- several models in one run

class FakeRun:
    """train_rfdetr.py for one model, one step per look: the start, then one epoch per look (metrics.csv grows), then
    the end - report.json and exit 0, or a crash line and the plan's exit code."""

    def __init__(self, plan, log_path, run_dir, model_id, variant):
        self.plan, self.log_path, self.run_dir, self.model_id, self.variant = plan, log_path, run_dir, model_id, variant
        self.looks = 0
        run_dir.mkdir(parents=True, exist_ok=True)

    def poll(self):
        p, self.looks = self.plan, self.looks + 1
        epochs = p.get("epochs", 2)
        with open(self.log_path, "a", encoding="utf-8") as f:
            if self.looks == 1:
                what = f"RF-DETR {self.variant}" if self.variant else "D-FINE M"      # train_dfine.py has no --variant
                f.write(f"[10:00:00] downloading datasets/PADDY/v12.zip\n"
                        f"[10:00:05] training {what} at 640px, up to 100 epochs\n")
                return None
            if self.looks <= 1 + epochs:
                e = self.looks - 2                    # epochs done so far, 0-based
                rows = "".join(f"{i},{(i + 1) * 25},,{p['map50'] * (i + 1) / epochs:.4f}\n{i},{(i + 1) * 25},{9 - i},\n"
                               for i in range(e + 1))
                (self.run_dir / "metrics.csv").write_text("epoch,step,train/loss,val/mAP_50\n" + rows, encoding="utf-8")
                f.write(f"Epoch {e}: 100%|##########| 25/25 [{self.model_id}]\n")
                return None
            if p.get("code", 0):
                f.write("Traceback (most recent call last):\n" + p.get("error", "RuntimeError: boom") + "\n")
                return p["code"]
            f.write("[10:30:00] scoring on 42 validation tiles\n"
                    f"[10:31:00] uploading models/PADDY/v12/{self.model_id}/report.json (0.0 MB)\n")
            report = {"format": "mecwise-model/2",
                      "model": {"id": self.model_id, "epochs_run": epochs, "train_minutes": 20.5, "ms_per_tile": p.get("ms", 80.0)},
                      "score": {"mAP50": p["map50"], "mAP50_95": p["map50"] / 2,
                                "best_point": {"found": 40, "of": 130, "wrong": 50, "conf": 0.3},
                                "classes": {"white_panicle": {"mAP50": p["map50"]}, "pest_damage": {"mAP50": float("nan")}}}}
            (self.run_dir / "report.json").write_text(json.dumps(report), encoding="utf-8")
            return 0


class FakeTrainer:
    """Stands in for starting train_rfdetr.py: plans = {model id: {map50, epochs, code, error, ms}}."""

    def __init__(self, plans):
        self.plans, self.cmds = plans, []

    def __call__(self, cmd, log_path, env, cwd):
        self.cmds.append(cmd)
        model_id = cmd[cmd.index("--model-id") + 1]
        Path(log_path).write_bytes(b"")
        return FakeRun(self.plans[model_id], Path(log_path), Path(cmd[cmd.index("--run-dir") + 1]), model_id,
                       cmd[cmd.index("--variant") + 1] if "--variant" in cmd else None)


START_UTC = datetime(2026, 11, 30, 2, 0, tzinfo=timezone.utc)      # 10:00 local


def vm_run(models, plans, finish_in=None, estimates="", vm=None, robot_doc=None, extra=()):
    """vm_train.main() for a run of several models, with a fake trainer, fake clocks (they move only when it waits) and
    a local status file. Returns (exit code, final status, every status as written - what the robot could read at
    any moment, trainer, folder)."""
    tmp = Path(tempfile.mkdtemp())
    status_file = tmp / "status.json"
    if robot_doc is not None:
        status_file.write_text(json.dumps(robot_doc), encoding="utf-8")
    t = {"s": 0.0}
    snaps = []
    real_write = vt.FileSink.write

    def spy(sink, doc):
        snaps.append(json.loads(json.dumps(doc)))
        real_write(sink, doc)

    def sleep(seconds):
        t["s"] += seconds

    now = lambda: START_UTC + timedelta(seconds=t["s"])
    argv = ["--use-case", "PADDY", "--version", "12", "--status-file", str(status_file), "--work", str(tmp / "work"),
            "--logs", str(tmp / "logs"), "--models", models, "--min-free-gb", "0", "--interval", "60"]
    if estimates:
        argv += ["--estimates", estimates]
    if finish_in is not None:
        argv += ["--finish-by", vt.utc_iso(START_UTC + timedelta(minutes=finish_in))]
    if vm is None:
        argv.append("--skip-gpu-check")
    trainer = FakeTrainer(plans)
    hooks = vt.Hooks(start=trainer, sleep=sleep, clock=lambda: t["s"], now=now)
    vt.FileSink.write = spy
    try:
        with redirect_stdout(io.StringIO()):
            code = vt.main(argv + list(extra), vm=vm, hooks=hooks)
    finally:
        vt.FileSink.write = real_write
        vt.LOG_FILE = None
    return code, json.loads(status_file.read_text(encoding="utf-8")), snaps, trainer, tmp


def stages(doc):
    return [m["stage"] for m in doc.get("models", [])]


def test_dfine():
    check(vt.MODELS["dfine-m"] == ("D-FINE M", "m", 45, "dfine")
          and all(v[3] == "rfdetr" for k, v in vt.MODELS.items() if k.startswith("rfdetr-"))
          and vt.parse_models("rfdetr-medium,dfine-m") == ["rfdetr-medium", "dfine-m"],
          "dfine-m is a model of its own (D-FINE M, about 45 min, trainer dfine); the RF-DETR ones keep theirs")
    args = type("A", (), {"version": 12, "epochs": 100, "resolution": 640, "work": r"C:\train\work",
                          "sas_file": r"C:\train\key.txt", "start_from": "", "dataset": "", "smoke": 0,
                          "dfine_python": sys.executable})()
    cmd, why = vt.trainer_command(args, "rfdetr-large", "PADDY", Path(r"C:\train\work\run_x"))
    check(why is None and cmd == [sys.executable, "-u", str(vt.HERE / "train_rfdetr.py"), "--use-case", "PADDY",
                                  "--version", "12", "--epochs", "100", "--resolution", "640", "--run-dir",
                                  r"C:\train\work\run_x", "--work", r"C:\train\work", "--sas-file", r"C:\train\key.txt",
                                  "--variant", "large", "--model-id", "rfdetr-large"],
          "RF-DETR's command is as before (this Python, train_rfdetr.py, --variant, --model-id)")
    cmd, why = vt.trainer_command(args, "dfine-m", "PADDY", Path(r"C:\train\work\run_x"))
    check(why is None and cmd[:3] == [sys.executable, "-u", str(vt.HERE / "train_dfine.py")] and "--variant" not in cmd
          and cmd[cmd.index("--model-id") + 1] == "dfine-m" and cmd[cmd.index("--epochs") + 1] == "100",
          "D-FINE's: its own Python, train_dfine.py, the same settings, no --variant")
    args.dfine_python = r"C:\nowhere\venv_dfine\Scripts\python.exe"
    cmd, why = vt.trainer_command(args, "dfine-m", "PADDY", Path(r"C:\train\work\run_x"))
    check(cmd is None and "isn't set up on this VM yet" in why and "setup_dfine.ps1" in why,
          "no D-FINE Python on the VM: no command, the reason says to run setup_dfine.ps1")

    print("  - a run of RF-DETR Medium + D-FINE M on a VM without D-FINE")
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium,dfine-m", {"rfdetr-medium": {"map50": 0.46}},
                                           extra=["--dfine-python", r"C:\nowhere\python.exe"])
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 0 and st["stage"] == "finished" and stages(st) == ["finished", "failed"] and st["best"] == "rfdetr-medium"
          and len(trainer.cmds) == 1 and st["models"][1]["message"].startswith("Not trained: D-FINE M isn't set up")
          and "setup_dfine.ps1" in st["models"][1]["error"]
          and st["models"][1]["started"] is None and st["models"][1]["finished"] is None,
          "Medium trained; D-FINE M failed with what to do, never started (no start or end time): the run is finished with Medium")
    check(st["message"] == "Finished: 1 of 2 models trained · best RF-DETR Medium, mAP50 0.46",
          "...and says so: " + st["message"])

    print("  - the same run on a VM with D-FINE")
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium,dfine-m", {"rfdetr-medium": {"map50": 0.46},
                                                                     "dfine-m": {"map50": 0.48, "epochs": 3}},
                                           extra=["--dfine-python", sys.executable])
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 0 and stages(st) == ["finished", "finished"] and st["best"] == "dfine-m"
          and st["result"]["name"] == "D-FINE M" and st["result"]["map50"] == 0.48
          and [Path(c[2]).name for c in trainer.cmds] == ["train_rfdetr.py", "train_dfine.py"],
          "both trained, each by its own trainer; the best is D-FINE M")
    check(any(s.get("current") == 1 and s["models"][1]["stage"] == "training"
              and s["message"].startswith("D-FINE M (model 2 of 2): Epoch") for s in snaps),
          "while D-FINE M trains, its log line \"training D-FINE\" shows it as training, named in the message")
    check(st["models"][1]["est_minutes"] == 45 and len(st["models"][1]["history"]) == 3,
          "D-FINE M's usual 45 minutes; its scores per epoch from its metrics.csv")

    print("  - --check-only: is D-FINE set up?")
    a = type("A", (), {"dfine_python": r"C:\nowhere\python.exe", "work": r"C:\train\work"})()
    check(vt.dfine_check(a).startswith("D-FINE M: not set up on this VM"), "not set up: " + vt.dfine_check(a)[:60])
    a.dfine_python = sys.executable
    seen = {}

    def ran(cmd, **kw):
        seen["cmd"] = cmd
        return type("P", (), {"stdout": "loading\nD-FINE check: OK - D-FINE code 956d1709, D-FINE M\n", "returncode": 0})()

    out = vt.dfine_check(a, run=ran)
    check(out == "D-FINE check: OK - D-FINE code 956d1709, D-FINE M" and seen["cmd"][1].endswith("train_dfine.py")
          and "--self-check" in seen["cmd"], "set up: train_dfine.py --self-check in D-FINE's Python, its verdict line")

    def slow(cmd, **kw):
        raise vt.subprocess.TimeoutExpired(cmd, 600)

    check(vt.dfine_check(a, run=slow) == "D-FINE M: its check took more than 10 minutes", "a check that hangs is reported")
    silent = lambda cmd, **kw: type("P", (), {"stdout": "Traceback ...\n", "returncode": 1})()
    check("ended without saying how it went (exit code 1)" in vt.dfine_check(a, run=silent), "a check that crashes is reported")


def test_several_models():
    two = "rfdetr-medium,rfdetr-large"

    print("  - two models, both finish")
    robot = {"format": "mecwise-train-status/2", "stage": "sent", "requested": {"by": "eplatform"},
             "settings": {"run_name": "Nov photos", "epochs": 100}, "vm": {"started_by_job": True},
             "models": [{"id": "rfdetr-medium", "stage": "waiting", "est_minutes": 35}]}
    code, st, snaps, trainer, tmp = vm_run(two, {"rfdetr-medium": {"map50": 0.40, "epochs": 3},
                                                 "rfdetr-large": {"map50": 0.44, "epochs": 2, "ms": 95.5}},
                                           estimates="rfdetr-large=60", robot_doc=robot)
    try:
        ms = st["models"]
        check(code == 0 and st["stage"] == "finished" and st["error"] is None and stages(st) == ["finished", "finished"],
              "both trained: the run is finished")
        check(st["best"] == "rfdetr-large" and st["result"]["model"] == "rfdetr-large" and st["result"]["name"] == "RF-DETR Large"
              and st["result"]["map50"] == 0.44 and st["result"]["ms_per_tile"] == 95.5,
              "best = the higher mAP50 (Large 0.44); result = its summary + model id, name and ms_per_tile")
        check(st["message"] == "Finished: 2 of 2 models trained · best RF-DETR Large, mAP50 0.44",
              "the run's message: " + st["message"])
        check(ms[0]["result"]["map50"] == 0.40 and ms[0]["result"]["per_class"] == {"white_panicle": 0.4, "pest_damage": None}
              and ms[0]["message"].startswith("Finished: mAP50 0.40 · finds 40 of 130") and ms[0]["started"] and ms[0]["finished"]
              and ms[0]["eta_minutes"] is None and ms[0]["error"] is None,
              "each model keeps its own result, message and times")
        check(st["format"] == "mecwise-train-status/2" and [m["est_minutes"] for m in ms] == [35, 60]
              and st["settings"]["models"] == ["rfdetr-medium", "rfdetr-large"] and st["settings"]["variant"] == "medium"
              and st["current"] is None and st["eta_minutes"] is None,
              "status /2: estimates (Large from --estimates, Medium its usual 35), settings.models and variant, current null at the end")
        check(st["requested"] == {"by": "eplatform"} and st["settings"]["run_name"] == "Nov photos" and st["vm"]["started_by_job"] is True,
              "the robot's own fields (who asked, run name, VM) are kept")
        cmds = trainer.cmds
        check(len(cmds) == 2 and [c[c.index("--variant") + 1] for c in cmds] == ["medium", "large"]
              and [c[c.index("--model-id") + 1] for c in cmds] == ["rfdetr-medium", "rfdetr-large"]
              and all(c[c.index("--run-dir") + 1].endswith("_" + c[c.index("--model-id") + 1]) for c in cmds),
              "train_rfdetr.py per model: --variant, --model-id, and a run folder of its own")
        logs = sorted(p.name for p in (tmp / "logs").glob("PADDY_v12_*.log"))
        check(len(logs) == 2 and logs[0].endswith("_rfdetr-large.log") and logs[1].endswith("_rfdetr-medium.log"),
              "a log file per model: " + ", ".join(logs))
        # while model 2 trains: its own figures at the top level, the message naming it
        live = [s for s in snaps if s.get("current") == 1 and s["models"][1]["stage"] == "training" and s["models"][1]["history"]]
        check(bool(live) and all(s["history"] == s["models"][1]["history"] and s["epoch"] == s["models"][1]["epoch"]
                                 and s["log_tail"] == s["models"][1]["log_tail"] for s in live)
              and live[-1]["message"].startswith("RF-DETR Large (model 2 of 2): Epoch ")
              and len(live[-1]["models"][0]["history"]) == 3 and live[-1]["models"][0]["stage"] == "finished",
              "model 2 training: the top level shows its history, epoch and log; model 1 keeps its own: "
              + (live[-1]["message"][:70] if live else "-"))
        check(len(snaps) > 10 and not any(s.get("stage") in vt.TERMINAL for s in snaps[:-1])
              and snaps[-1]["stage"] == "finished",
              "of every status written, only the last says finished: a model's end is never the run's (the robot would "
              "stop following and turn the VM off)")
        check(any(s.get("current") == 0 and s.get("stage") == "training" and s["message"].startswith("RF-DETR Medium (model 1 of 2): Epoch")
                  for s in snaps), "model 1 training: the message names it too")
        check(st["history"] == ms[1]["history"] and st["log_tail"] == ms[1]["log_tail"],
              "at the end the top level shows the best model's training")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print("  - the first model fails, the second still runs")
    code, st, snaps, trainer, tmp = vm_run(two, {"rfdetr-medium": {"map50": 0.4, "code": 1,
                                                                   "error": "torch.OutOfMemoryError: CUDA out of memory."},
                                                 "rfdetr-large": {"map50": 0.43}})
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 0 and st["stage"] == "finished" and stages(st) == ["failed", "finished"] and st["best"] == "rfdetr-large"
          and st["models"][0]["error"].startswith("The GPU ran out of memory") and st["models"][0]["finished"],
          "model 1 failed (in plain words), model 2 trained: the run is finished with model 2")
    check(st["message"] == "Finished: 1 of 2 models trained · best RF-DETR Large, mAP50 0.43"
          and not any(s.get("stage") in vt.TERMINAL for s in snaps[:-1]),
          "...and model 1's failure was never the run's: " + st["message"])

    print("  - time: a model that would end after finish-by is not started; a later, shorter one still is")
    code, st, snaps, trainer, tmp = vm_run("rfdetr-large,rfdetr-medium", {"rfdetr-large": {"map50": 0.5},
                                                                         "rfdetr-medium": {"map50": 0.4}},
                                           finish_in=50, estimates="rfdetr-large=65,rfdetr-medium=35")
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 0 and stages(st) == ["not_run", "finished"] and st["models"][0]["message"] == vt.NOT_IN_TIME
          and st["models"][0]["started"] is None and st["models"][0]["finished"] is None
          and [c[c.index("--model-id") + 1] for c in trainer.cmds] == ["rfdetr-medium"],
          "Large (65 min) with 50 left: not_run, never started; Medium (35 min) trained")
    check(st["finish_by"] == "2026-11-30T02:50:00Z" and st["best"] == "rfdetr-medium", "finish_by is in the status")
    code, st, snaps, trainer, tmp = vm_run(two, {}, finish_in=20)
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 3 and st["stage"] == "gave_up" and stages(st) == ["not_run", "not_run"] and not trainer.cmds
          and st["message"] == "Nothing was trained: none of the models would have ended before the VM switches off at 7 pm.",
          "no model fits: gave_up, nothing started")
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium", {}, finish_in=20)
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 3 and st["stage"] == "gave_up" and st["message"] == vt.NOT_IN_TIME, "one model that doesn't fit: " + st["message"])

    print("  - the GPU before each model")
    free = {"free": 14336, "apps": []}
    busy = {"free": 7000, "apps": [PYTHON]}
    vm = FakeVm([free, busy], people=[])
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium,rfdetr-large,rfdetr-small",
                                           {"rfdetr-medium": {"map50": 0.4}, "rfdetr-large": {}, "rfdetr-small": {}}, vm=vm)
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 0 and stages(st) == ["finished", "not_run", "not_run"] and len(trainer.cmds) == 1
          and all(m["message"] == "Not trained: the GPU was busy (python.exe is using 7.1 GB)." for m in st["models"][1:]),
          "GPU free for model 1, busy past the 30-minute wait before model 2: model 2 and 3 not_run: "
          + st["models"][1]["message"])
    check(st["stage"] == "finished" and st["best"] == "rfdetr-medium" and vm.i >= 8,
          "...the run is still finished with model 1 (the GPU was looked at before each model)")
    check(any(s.get("stage") == "waiting_gpu" and s["message"].startswith("RF-DETR Large (model 2 of 3): Waiting for the GPU")
              and s["models"][1]["stage"] == "preparing" for s in snaps),
          "while it waits: the run's stage waiting_gpu, the message naming model 2, which is getting ready")
    vm = FakeVm([busy], people=[])
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium", {"rfdetr-medium": {}}, vm=vm)
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 3 and st["stage"] == "gave_up" and stages(st) == ["not_run"] and not trainer.cmds
          and st["message"].startswith("Gave up after 30 min: the GPU was still busy (python.exe")
          and st["message"].endswith("Nothing was trained."), "one model, GPU busy all along: gave_up, as before")
    vm = FakeVm([free, "driver"], people=[])
    code, st, snaps, trainer, tmp = vm_run(two, {"rfdetr-medium": {"map50": 0.4}, "rfdetr-large": {}}, vm=vm)
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 0 and stages(st) == ["finished", "failed"] and "isn't working" in st["models"][1]["error"]
          and len(trainer.cmds) == 1, "the GPU driver breaks before model 2: model 2 failed with the reason")
    vm = FakeVm([busy] * 6 + [free], people=[])
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium", {"rfdetr-medium": {"map50": 0.4}}, vm=vm, finish_in=60)
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 3 and stages(st) == ["not_run"] and st["models"][0]["message"] == vt.NOT_IN_TIME and not trainer.cmds,
          "the GPU frees up after 30 min, but 30 + 35 min would end after finish-by: not started")

    print("  - the run's end when nothing finished")
    code, st, snaps, trainer, tmp = vm_run(two, {"rfdetr-medium": {"map50": 0, "code": 1, "error": "ValueError: odd"},
                                                 "rfdetr-large": {"map50": 0, "code": 2, "error": "RuntimeError: boom"}})
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 1 and st["stage"] == "failed" and st["best"] is None and st["result"] is None
          and st["message"] == "No model was trained. RF-DETR Medium: ValueError: odd. RF-DETR Large: RuntimeError: boom."
          and st["error"] == st["message"], "both failed: the run failed, saying why each: " + st["message"])
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium", {"rfdetr-medium": {"map50": 0, "code": 1, "error": "ValueError: odd"}})
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 1 and st["message"] == "Training stopped: ValueError: odd" and st["error"] == "ValueError: odd",
          "one model failed: the message as before (Training stopped: ...)")
    code, st, snaps, trainer, tmp = vm_run("rfdetr-medium", {"rfdetr-medium": {"map50": 0.4}})
    shutil.rmtree(tmp, ignore_errors=True)
    check(code == 0 and st["message"] == "Finished: mAP50 0.40 · finds 40 of 130 defects on the test photos, 50 wrong"
          and st["best"] == "rfdetr-medium" and stages(st) == ["finished"],
          "one model finished: the message as before: " + st["message"])

    print("  - what the helper is given")
    for argv, why in [(["--models", "rfdetr-xl"], "not a model"), (["--models", "rfdetr-large,rfdetr-large"], "twice"),
                      (["--models", ""], "from 1 to 6"), (["--estimates", "rfdetr-medium=0"], "whole minutes"),
                      (["--estimates", "rfdetr-medium"], "whole minutes"), (["--finish-by", "18:50"], "expected a UTC time"),
                      (["--models", two, "--start-from", "models/PADDY/v8"], "one model only"),
                      (["--start-from", "models/CHILLI/v8"], "expected models/PADDY/v<N>")]:
        try:
            with redirect_stdout(io.StringIO()):
                vt.main(["--use-case", "PADDY", "--version", "12", "--status-file", "x.json"] + argv)
            check(False, f"refused: {why}")
        except SystemExit as ex:
            check(why in str(ex.code), f"refused: {' '.join(argv)} ({str(ex.code)[:70]})")
    check(vt.parse_estimates("rfdetr-large=70, rfdetr-nano=5", ["rfdetr-medium", "rfdetr-large"])
          == {"rfdetr-medium": 35, "rfdetr-large": 70}, "--estimates: the usual time for one not given, one not trained ignored")
    code, st, snaps, trainer, tmp = vm_run("rfdetr-large", {"rfdetr-large": {"map50": 0.4}},
                                           extra=["--start-from", "models/PADDY/v8/rfdetr-large"])
    shutil.rmtree(tmp, ignore_errors=True)
    c = trainer.cmds[0] if trainer.cmds else []
    check(code == 0 and "--start-from" in c and c[c.index("--start-from") + 1] == "models/PADDY/v8/rfdetr-large",
          "--start-from models/PADDY/v8/rfdetr-large is passed on to train_rfdetr.py")


# ---------------------------------------------------------------- boxes.json (train_rfdetr.py)

def test_boxes_json():
    import numpy as np
    from PIL import Image
    tmp = Path(tempfile.mkdtemp())
    try:
        valid = tmp / "valid"
        (valid / "images").mkdir(parents=True)
        for name, size in (("a.jpg", (64, 48)), ("b.jpg", (64, 48)), ("c.jpg", (32, 32)), ("d.jpg", (40, 30))):
            Image.new("RGB", size, (90, 120, 60)).save(valid / "images" / name)
        names = ["white_panicle", "pest_damage", "brown_spot"]
        none = (np.zeros((0, 4)), np.zeros(0, int))
        gts = {"a.jpg": (np.array([[1.04, 2.06, 30.0, 40.0], [5, 5, 10, 10]]), np.array([0, 2])),
               "b.jpg": none, "c.jpg": none, "d.jpg": (np.array([[0, 0, 8, 8]], float), np.array([1]))}
        rng = np.random.default_rng(7)
        conf_a = rng.uniform(0.31, 0.99, 150)                 # 150 boxes above the cut, in no order
        preds = {"a.jpg": (rng.uniform(0, 60, (150, 4)), conf_a, rng.integers(0, 3, 150)),
                 "b.jpg": (np.array([[1, 1, 9, 9], [2, 2, 5, 5]], float), np.array([0.299996, 0.2]), np.array([2, 0])),
                 "c.jpg": (np.array([[1, 1, 9, 9]], float), np.array([0.1]), np.array([0])),
                 "d.jpg": (np.zeros((0, 4)), np.zeros(0), np.zeros(0, int))}
        doc = tr.boxes_doc("PADDY", 12, "rfdetr-large", names, gts, preds, valid, 0.3)
        tiles = {t["tile"]: t for t in doc["tiles"]}
        check(doc["format"] == "mecwise-boxes/1" and doc["use_case"] == "PADDY" and doc["version"] == 12
              and doc["model"] == "rfdetr-large" and doc["classes"] == names and doc["conf"] == 0.3,
              "boxes.json: format, use case, version, model, the dataset's classes, the cut-off")
        check(sorted(tiles) == ["a.jpg", "b.jpg", "d.jpg"] and doc["tiles_left_out"] == 1,
              "tiles with a label or a kept box are listed; c (only a box under the cut, no label) is counted as left out")
        a = tiles["a.jpg"]
        confs = [b[5] for b in a["boxes"]]
        check(a["w"] == 64 and a["h"] == 48 and a["labels"] == [[0, 1.0, 2.1, 30.0, 40.0], [2, 5.0, 5.0, 10.0, 10.0]],
              "labels: [class, x1, y1, x2, y2] in pixels, 1 decimal; the tile's size")
        check(len(a["boxes"]) == 100 and confs == sorted(confs, reverse=True) and confs[0] == round(float(conf_a.max()), 3)
              and all(len(b) == 6 and isinstance(b[0], int) for b in a["boxes"])
              and all(b[1] == round(b[1], 1) for b in a["boxes"]),
              "boxes: the 100 most confident of 150, most confident first, [class, x1, y1, x2, y2, conf]")
        check(tiles["b.jpg"]["boxes"] == [[2, 1.0, 1.0, 9.0, 9.0, 0.3]] and tiles["b.jpg"]["labels"] == [],
              "the box that set the cut-off (0.299996 = 0.3 at the score's 4 places) is kept; 0.2 is not")
        check(tiles["d.jpg"]["labels"] == [[1, 0.0, 0.0, 8.0, 8.0]] and tiles["d.jpg"]["boxes"] == [],
              "a tile with a label and no box is listed (a missed defect)")
        json.dumps(doc)
        doc5 = tr.boxes_doc("PADDY", 12, "rfdetr-large", names, gts, preds, valid, None)
        check(doc5["conf"] == 0.5 and sorted(t["tile"] for t in doc5["tiles"]) == ["a.jpg", "d.jpg"]
              and doc5["tiles_left_out"] == 2 and all(b[5] >= 0.5 for t in doc5["tiles"] for b in t["boxes"]),
              "no best point: the cut-off is 0.5")

        class Blob:
            def __init__(self, name):
                self.name = name

        class Container:
            def __init__(self, there):
                self.there, self.lists, self.sent, self.asked = there, 0, [], 0

            def list_blobs(self, name_starts_with):
                self.lists += 1
                return [Blob(name_starts_with + n) for n in self.there]

            def upload_blob(self, name, data, overwrite=False, content_settings=None):
                self.sent.append((name, content_settings.content_type, len(data.read())))

            def get_blob_client(self, name):
                self.asked += 1
                return type("B", (), {"exists": lambda s, n=name: n in self.there})()

        cc = Container({"a.jpg"})
        with redirect_stdout(io.StringIO()):
            n = tr.upload_test_tiles(cc, "models/PADDY/v12/test_tiles", [valid / "images" / t for t in ("a.jpg", "b.jpg", "d.jpg")])
        check(n == 2 and cc.lists == 1 and cc.asked == 0 and [s[:2] for s in cc.sent] ==
              [("models/PADDY/v12/test_tiles/b.jpg", "image/jpeg"), ("models/PADDY/v12/test_tiles/d.jpg", "image/jpeg")]
              and all(s[2] > 0 for s in cc.sent),
              "test tiles: the folder is listed once, only the tiles not there yet are sent (as JPEG)")
        cc = Container({"models/PADDY/v12/rfdetr-large/report.json", "models/PADDY/v8/report.json"})
        check(tr.already_trained(cc, "models/PADDY/v12", "rfdetr-large") == "models/PADDY/v12/rfdetr-large"
              and tr.already_trained(cc, "models/PADDY/v12", "rfdetr-medium") is None
              and tr.already_trained(cc, "models/PADDY/v8", "rfdetr-medium") == "models/PADDY/v8",
              "already trained: this model's folder, or a version trained the old way (files at the run folder)")
        check(tr.START_FROM.match("models/PADDY/v8") and tr.START_FROM.match("models/PADDY/v12/rfdetr-large")
              and not tr.START_FROM.match("models/PADDY/v12/RF DETR"), "--start-from: models/<UC>/v<N>[/<model id>]")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())

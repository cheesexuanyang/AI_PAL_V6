# Training job (train-job)

Trains RF-DETR on the GPU VM without anyone logging in to it. Built 16 Oct 2026; first real run (PADDY v4) the same
day. Started from MecWise's **Export & start training** through a "doorbell" (16 Oct, the user's choice over checking
every 5 minutes): MecWise leaves an order in `orders/train/` and puts a message on the storage queue `train-orders`;
Azure starts the job when a message arrives (about a minute).

Since 30 Nov 2026 one run can train **several models, one after another** (phase 1: RF-DETR sizes; MecWise offers
Medium and Large). Each model gets its own folder `models/<USE_CASE>/v<N>/<model id>/`, also when there is only one.
Old runs (v2-v8: one RF-DETR Medium, files at `models/<USE_CASE>/v<N>/` itself) stay readable. The shared formats are in
`C:\AI_PAL_V5\_build_multi_model\CONTRACT.md`; the parts the robot and the VM use are below. To put it live: see
**Update of 30 Nov 2026** under Setup.

| Part | Where it runs | File |
|---|---|---|
| Cloud job `train-job` | Azure Container Apps (RG MecWise-AI, env mecwise-ai-env, same as tiling-job), event-triggered by the queue `train-orders` in mwdazurestorage | `train_job/train_job.py` |
| MecWise side | Labelling > + New > Export for training (server `StartTraining`) | `Labelling_BO/.../LABELLING_BLZ_TRAIN.cs` |
| VM helper | vm-gpu-t4, as a Windows scheduled task "MecWise training" (SYSTEM) | `vm_train.py` |
| Training script | vm-gpu-t4, started by the helper | `train_rfdetr.py` |
| D-FINE M's training script (7 Dec 2026) | vm-gpu-t4, started by the helper in `C:\train\venv_dfine` | `train_dfine.py` (+ `setup_dfine.ps1`, `requirements-dfine.txt`) |

## What happens when it starts

0. **Doorbell.** Every message on `train-orders` is taken off the queue first (or it would start the job again). A
   ring with no order waiting does nothing.
1. **Order.** The use case of the oldest file in `orders/train/`, and of that use case's orders the newest version (it
   has every Done photo); its older orders are dropped (19 Oct 2026: MecWise puts a new order beside one the job
   missed). Without an order, and only when started by hand (no ring): the newest dataset of `USE_CASE` (PADDY) with
   the usual settings (100 epochs max, 640 px, RF-DETR's own weights). Nothing starts after `LATEST_START`, 18:05 local
   time (MecWise takes orders until 18:00, and the job may wake a minute or two later; the VM shuts itself down around
   7 pm); a waiting order stays for the next run. A version that already has a model (`report.json` at
   `models/<USE_CASE>/v<N>/` itself, or a `status.json` that says `finished`), or one being trained right now, is not
   started again.
2. **Run folder** `models/<USE_CASE>/v<N>/`: `order.json` and `status.json` are written first, every model `waiting`.
3. **VM on** if it is off; the job remembers that it turned it on.
4. **Helper started** on the VM through Azure's Run Command, as a scheduled task (Run Command returns at once; the
   training goes on by itself), with the models, their estimates and `--finish-by` (today's `FINISH_BY`, 18:50 local,
   in UTC). If `C:\train\vm_train.py` or `C:\train\train_rfdetr.py` is older than the several-models version, the
   command answers `OUTDATED` and the run fails with "copy the new vm_train.py and train_rfdetr.py to C:\train" (the old
   files would put the model where MecWise doesn't look). The VM is turned off again as usual.
5. **Before each model** (the helper), in turn:
   - **time:** now + its estimate after `--finish-by` -> `not_run`, "Not trained: it would have ended after the VM
     switches off at 7 pm." (skip, never cut). The later models are still checked: a shorter one may fit.
   - **drive:** under 4 GB free -> that model `failed` with the reason.
   - **GPU check:** 8 GB free -> train. Only Ollama on the GPU and nobody logged in -> clear Ollama's model (API, then
     its runner process if the memory is still held), then train. Anything else (another program, a person on the VM,
     can't tell) -> wait, re-check every 5 min, give up after 30 min: that model and the rest `not_run`, "Not trained:
     the GPU was busy (...)". Non-Ollama programs are never stopped. nvidia-smi failing -> that model and the rest
     `failed`, "the GPU isn't working" (no CPU training).
   - the time again (the GPU wait may have used it up).
6. **Training** (`train_rfdetr.py --variant <size> --model-id <id>`), output in
   `C:\train\logs\<USE_CASE>_v<N>_<time>_<model id>.log`; the helper writes `status.json` every minute. One model
   failing never stops the next.
7. **End.** Per model, in its folder: the model, `boxes.json`, the report (`report.json` last), and `training.log`. The
   run: `finished` when at least one model finished (`best` = the highest mAP50, `result` = its summary), else `failed`
   when one failed, else `gave_up`. The job turns the VM off **only when it turned it on and nobody is logged in**;
   otherwise the VM stays on (its own 7 pm shutdown still applies). While it follows the run, a read of `status.json`
   that fails (the cloud didn't answer) counts as no news, not as a failure: only 30 minutes of failed reads end the run
   (19 Oct 2026; before, one failed read stopped a healthy run). When the job ends a run itself (no news, VM gone off),
   the models still waiting become `not_run` and the one on the go `failed`; a model that had finished still makes the
   run `finished`, so it can be used and the version isn't trained again.
8. **Orders still waiting** (another use case started meanwhile: one start takes every ring, and trains one order):
   after the VM is off, the job rings the doorbell once more, so it starts again for the next order. Only after a run
   that got as far as its own `status.json`, and before `LATEST_START`, so it can't loop.

The job follows `status.json` every minute. No news for 30 minutes: it checks the VM and marks the run failed (VM gone
off, or "no news" with where to look). It stops following after 5.5 hours (the whole run, every model together). Exit
code: 0 trained (at least one model), 1 failed, 2 nothing to do.

## Setup (once)

**A. VM** (Remote Desktop): copy `vm_train.py` and `train_rfdetr.py` into `C:\train` (replace the old
`train_rfdetr.py`). `C:\train\key.txt` (the Blob SAS URL) and `C:\train\venv` are already there. Check:

```
C:\train\venv\Scripts\python.exe C:\train\vm_train.py --use-case PADDY --version 3 --check-only
```

It says whether it would train now, clear Ollama, or wait, and changes nothing.

**B. Cloud Shell** (Bash), from the user's account. Upload `C:\cloud\train-job.zip`, then (the doorbell version,
train-job:2; it replaces the first, hand-started job of 16 Oct). The job gets a **user-assigned identity**
`train-job-id`: its permissions survive the job being deleted and made again.

```
unzip -o train-job.zip -d train-job && cd train-job
az account set --subscription c862fc74-89c9-4bb0-a669-5152a2797ac9
az acr build --registry mecwiseaitraining --image train-job:2 .
az identity create --name train-job-id --resource-group MecWise-AI --location southeastasia
ID_RES=$(az identity show -n train-job-id -g MecWise-AI --query id -o tsv)
ID_CLIENT=$(az identity show -n train-job-id -g MecWise-AI --query clientId -o tsv)
VM_ID=$(az vm list --subscription 4e983e36-5e2c-4686-8cbc-1f67e97efe25 --query "[?name=='vm-gpu-t4'].id" -o tsv); echo $VM_ID
az containerapp job delete --name train-job --resource-group MecWise-AI --yes
az containerapp job create --name train-job --resource-group MecWise-AI --environment mecwise-ai-env   --workload-profile-name Consumption --trigger-type Event   --replica-timeout 21600 --replica-retry-limit 0 --parallelism 1 --replica-completion-count 1   --min-executions 0 --max-executions 1 --polling-interval 30   --scale-rule-name doorbell --scale-rule-type azure-queue   --scale-rule-metadata "accountName=mwdazurestorage" "queueName=train-orders" "queueLength=1"   --scale-rule-identity "$ID_RES"   --image mecwiseaitraining.azurecr.io/train-job:2 --registry-server mecwiseaitraining.azurecr.io   --registry-username mecwiseaitraining   --registry-password "$(az acr credential show --name mecwiseaitraining --query 'passwords[0].value' -o tsv)"   --cpu 0.25 --memory 0.5Gi --mi-user-assigned "$ID_RES"   --env-vars VM_RESOURCE_ID="$VM_ID" STORAGE_ACCOUNT_URL=https://mwdazurestorage.blob.core.windows.net CONTAINER=ai-training USE_CASE=PADDY QUEUE_NAME=train-orders AZURE_CLIENT_ID="$ID_CLIENT"
az identity show -n train-job-id -g MecWise-AI --query principalId -o tsv
```

The queue `train-orders` was made on 16 Oct (MecWise would also make it on its first ring).

**C. Permissions** (the colleague who owns the VM's subscription and the storage account), for the identity's id from
the last line (`PID`):

```
az role assignment create --assignee-object-id <PID> --assignee-principal-type ServicePrincipal --role "Virtual Machine Contributor" --scope /subscriptions/4e983e36-5e2c-4686-8cbc-1f67e97efe25/resourceGroups/MECWISE-AI/providers/Microsoft.Compute/virtualMachines/vm-gpu-t4
az role assignment create --assignee-object-id <PID> --assignee-principal-type ServicePrincipal --role "Storage Blob Data Contributor" --scope /subscriptions/5fed898f-436b-4f28-801a-9af9b2175409/resourceGroups/MecWise-AI/providers/Microsoft.Storage/storageAccounts/mwdazurestorage/blobServices/default/containers/ai-training
az role assignment create --assignee-object-id <PID> --assignee-principal-type ServicePrincipal --role "Storage Queue Data Contributor" --scope /subscriptions/5fed898f-436b-4f28-801a-9af9b2175409/resourceGroups/MecWise-AI/providers/Microsoft.Storage/storageAccounts/mwdazurestorage/queueServices/default/queues/train-orders
```

Wait about 3 minutes for them to settle. The first job's own identity (principal 9e963cc2-...) and its two role
assignments are left over once that job is deleted; they do nothing and can be removed.

**D. Run:** Labelling > + New > Export for training > Export & start training. By hand without MecWise: put any message
on the `train-orders` queue (portal: storage account > Queues), with an order file in `orders/train/`.

Later image versions: `az acr build ... --image train-job:3 .` then
`az containerapp job update --name train-job --resource-group MecWise-AI --image mecwiseaitraining.azurecr.io/train-job:3`.

### Update of 30 Nov 2026 (several models per run) - the user's steps

The two VM files and the job's image go together. **Do step 1 before step 2, or right after it before anyone starts a
training:** the new job refuses a VM that still has the old files (the run fails with "copy the new vm_train.py and
train_rfdetr.py to C:\train"), and nothing is trained.

1. **VM** (Remote Desktop): copy `vm_train.py` and `train_rfdetr.py` (staged in
   `C:\AI_PAL_V5\_build_multi_model\deploy\vm\`) into `C:\train`, replacing the old two. Check that it starts:
   `C:\train\venv\Scripts\python.exe C:\train\vm_train.py --use-case PADDY --version 3 --check-only`
2. **Cloud Shell** (Bash), from the user's account. Upload `C:\AI_PAL_V5\_build_multi_model\deploy\train-job.zip`, then:

```
unzip -o train-job.zip -d train-job && cd train-job
az account set --subscription 5fed898f-436b-4f28-801a-9af9b2175409
az acr build --registry mecwiseaitraining --image train-job:4 .
az containerapp job update --name train-job --resource-group mecwise-ai --image mecwiseaitraining.azurecr.io/train-job:4 --query properties.provisioningState -o tsv
```

   **Moved (found 1 Dec 2026):** the registry `mecwiseaitraining`, the environment `mecwise-ai-env`, `train-job` and
   `tiling-job` are now in subscription "5fe" (5fed898f-436b-4f28-801a-9af9b2175409), resource group `mecwise-ai`. They
   were in "c86" (c862fc74-...) until at least 23 Nov 2026. The older blocks above still name c86, as they were run then.
   To find them again: `az graph query -q "resources | where name in~ ('mecwiseaitraining','train-job') | project name,
   resourceGroup, subscriptionId" --query data -o table`.

3. Nothing else: no new setting (`FINISH_BY` is 18:50 unless set), no new permission, the queue and the identity stay.

### Update of 7 Dec 2026 (D-FINE M, phase 2) - the user's steps

D-FINE M is a second kind of model next to RF-DETR (model id `dfine-m`, plan: `Documents\AI Pal\2026-11-23 Plan - Train
several detection models and keep the best.md`, section 8). It trains with `train_dfine.py` in its own Python
(`C:\train\venv_dfine`), so installing it can't touch RF-DETR's. Its weights are D-FINE M's **COCO** ones: its makers
note that their Objects365 ones should not be assumed to be cleared for commercial use. MecWise doesn't offer D-FINE M
until step 4 (Claude), after the test in step 1.

1. **VM** (Remote Desktop, about 30-45 minutes of VM time, about $0.50). Start the VM in the portal, then:
   - copy the 4 files staged in `C:\AI_PAL_V5\_build_multi_model\deploy\phase2\vm\` into `C:\train`: `vm_train.py`
     (replaces the old one), `train_dfine.py`, `setup_dfine.ps1`, `requirements-dfine.txt` (new). `train_rfdetr.py`
     stays as it is.
   - in PowerShell: `powershell -ExecutionPolicy Bypass -File C:\train\setup_dfine.ps1` - about 10-15 minutes (it
     downloads torch with CUDA, D-FINE's code at a fixed version and the weights, checks them, then runs D-FINE's own
     check). It must end with `D-FINE check: OK - ...`.
   - the 1-epoch test on the GPU (reads PADDY v11 from the cloud, sends nothing back; about 5-10 minutes). First check
     nothing else holds the GPU (`nvidia-smi`, `ollama ps`), then:
     `C:\train\venv_dfine\Scripts\python.exe C:\train\train_dfine.py --use-case PADDY --version 11 --smoke 100000`
     Send Claude the last lines (from `smoke test: 1 epoch(s) on 546 tiles took ...`): the minutes per epoch and the GPU
     memory set D-FINE M's first estimate.
   - and the VM helper's check, which now also checks D-FINE:
     `C:\train\venv\Scripts\python.exe C:\train\vm_train.py --use-case PADDY --version 11 --check-only`
   - sign out and stop the VM.
2. **Cloud Shell** (Bash): upload `C:\AI_PAL_V5\_build_multi_model\deploy\phase2\train-job.zip`, then:

```
cd ~ && rm -rf train-job && unzip -o train-job.zip -d train-job && cd train-job
az account set --subscription 5fed898f-436b-4f28-801a-9af9b2175409
az acr build --registry mecwiseaitraining --image train-job:5 .
az containerapp job update --name train-job --resource-group mecwise-ai --image mecwiseaitraining.azurecr.io/train-job:5 --query properties.provisioningState -o tsv
```

   It should end with **Succeeded**. The order of steps 1 and 2 doesn't matter: until D-FINE M is offered (step 4) no
   order names it, and an order that does, on a VM whose `vm_train.py` doesn't know it, fails before anything starts
   ("copy the new training files").
3. Undo: the job back to `train-job:4` (same `update` line), the old `vm_train.py` back (`C:\AI_PAL_V5\_build_multi_model\
   before_phase2\`). `C:\train\venv_dfine` and `C:\train\dfine` can stay or be deleted; nothing else uses them.

## Settings (job environment variables)

`VM_RESOURCE_ID`, `STORAGE_ACCOUNT_URL`, `CONTAINER` (required); `QUEUE_NAME` train-orders (the doorbell);
`AZURE_CLIENT_ID` (the user-assigned identity's client id); `USE_CASE` PADDY; `EPOCHS` 100; `RESOLUTION` 640;
`START_FROM` "" (or `models/PADDY/v3`); `LATEST_START` 18:05 (18:00 until 19 Oct); `UTC_OFFSET_HOURS` 8; `POLL_SECONDS` 60;
`STALE_MINUTES` 30; `MAX_HOURS` 5.5; `FINISH_BY` 18:50 (local: a model that would end after it is not started, 30 Nov
2026). Run now (no order) trains one RF-DETR Medium. The helper's own: `--free-gb 8`, `--wait-minutes 30`,
`--recheck-minutes 5`, and from the job `--models`, `--estimates`, `--finish-by`.

## Files in the cloud

**Order** `orders/train/<USE_CASE>_v<N>_<yyyyMMdd_HHmmss>.json` (what MecWise writes; taken under a lease and removed):

```json
{"format": "mecwise-train-order/2", "use_case": "PADDY", "version": 12, "epochs": 100, "resolution": 640,
 "start_from": "", "run_name": "Added Nov photos", "requested_by": "eplatform",
 "requested_at": "2026-11-30T08:00:00Z",
 "models": ["rfdetr-medium", "rfdetr-large"], "estimates": {"rfdetr-medium": 35, "rfdetr-large": 60}}
```

`mecwise-train-order/1` (no `models`) is still taken: one RF-DETR Medium. Models known: `rfdetr-nano`, `rfdetr-small`,
`rfdetr-medium`, `rfdetr-large` (RF-DETR Nano / Small / Medium / Large; usual estimates 20 / 25 / 35 / 65 min:
training + scoring + saving). Checked before the VM is touched: use case, dataset `v<N>` exists, epochs 1-300, image
size a multiple of 32 from 320 to 1280, 1-6 known models in training order with no repeats, estimates whole minutes
from 1 to 600 (missing -> the usual time), `start_from` a finished model (`report.json`) of the same use case -
`models/PADDY/v8` (an old run) or `models/PADDY/v12/rfdetr-large` (one model of a newer run), and only with one model
in the order. A bad order is removed with the reason in the job's log. Kept in the run folder as `order.json`, with
`company` and `site` (which MecWise asked: its training notification job, 30 Nov 2026, only tells its own people).

**Status** `models/<USE_CASE>/v<N>/status.json` (for the Training runs tab):

| Field | |
|---|---|
| `format` | `mecwise-train-status/2` (`/1` until 30 Nov 2026: one model, no `models`) |
| `stage` | `starting_vm`, `sent`, `checking_gpu`, `waiting_gpu`, `preparing`, `training`, `scoring`, `uploading`, then `finished` / `failed` / `gave_up`. The run's own: a model's end is never the run's end |
| `message` | one plain line naming the model, e.g. `RF-DETR Large (model 2 of 2): Epoch 12 of up to 100 · 14 min so far · at most about 40 min left (...)`; at the end e.g. `Finished: 2 of 2 models trained · best RF-DETR Large, mAP50 0.44` |
| `epoch`, `epochs`, `history`, `log_tail`, `eta_minutes` | the model being trained (at the end: the best one) |
| `elapsed_minutes` | since the helper started |
| `history` (per model too) | per finished epoch: `epoch`, `train_loss`, `map50`, `ema_map50`, `precision`, `recall`, `f1` (RF-DETR logs no validation loss) |
| `log_tail` (per model too) | the last 30 lines of the training log (progress bars collapsed, SAS signatures masked) |
| `events` | `[{at, text}]`, what the job and the helper did (VM on, Ollama cleared, waiting...), naming the model |
| `result` | at the end: the best model's `map50`, `map50_95`, `found`, `of`, `wrong`, `per_class`, `epochs_run`, `train_minutes`, `ms_per_tile`, plus `model` (id) and `name` |
| `best` | the finished model with the highest mAP50 (null when none) |
| `current` | index in `models` of the model being worked on (null before and after) |
| `finish_by` | the time each model must end by, UTC |
| `models` | one entry per model, in training order (below) |
| `error` | why it failed or gave up (null when finished) |
| `settings` | `epochs`, `resolution`, `start_from`, `variant` (the first model's size), `models`, `run_name` |
| `requested` | `by`, `at`, `order` (the order file, or null for Run now) |
| `vm` | `started_by_job`, `stopped`, `note` (e.g. "Left on: cheexy logged in to it") |
| `started`, `updated`, `finished` | UTC, `YYYY-MM-DDTHH:MM:SSZ` |

Each `models` entry: `id`, `name`, `stage` (`waiting`, `preparing`, `training`, `scoring`, `uploading`, then
`finished` / `failed` / `not_run`), `message`, `error`, `epoch`, `epochs`, `history`, `eta_minutes`, `est_minutes`,
`started`, `finished` (null for a model that never started), `elapsed_minutes`, `result` (as above, without
`model`/`name`), `log_tail`.

**One folder per model** `models/<USE_CASE>/v<N>/<model id>/`: `checkpoint_best_total.pth`, `report.json`
(`mecwise-model/2` = /1 + `model.id`, `model.name`), `report.txt`, `metrics.csv` and RF-DETR's other .json/.txt/.csv/.log
files, `boxes.json`, `training.log` (that model's whole log). `report.json` is uploaded last: "this model is done". A
version has a model when `report.json` is at `models/<USE_CASE>/v<N>/` itself (runs before 30 Nov 2026) or its
`status.json` says `finished`.

**boxes.json** (`mecwise-boxes/1`, per model): the model's boxes on the validation tiles at its best setting, for
MecWise to show (right / wrong / missed are worked out there: same class, IoU at least 0.5, most confident first).

```json
{"format": "mecwise-boxes/1", "use_case": "PADDY", "version": 12, "model": "rfdetr-large",
 "classes": ["white_panicle", "pest_damage", "brown_spot"], "conf": 0.29,
 "tiles": [{"tile": "DJI_..._0028_Z__r1c4.jpg", "w": 640, "h": 640,
            "labels": [[0, 12.5, 40.0, 88.1, 97.3]], "boxes": [[0, 13.0, 41.2, 86.9, 99.0, 0.871]]}],
 "tiles_left_out": 5}
```

`conf` = the best point's confidence (0.5 when there is none); boxes at or above it, most confident first, at most 100
per tile, pixels (1 decimal), confidence 3 decimals; labels `[class, x1, y1, x2, y2]`. Only tiles with a label or a kept
box are listed; `tiles_left_out` counts the others.

**Test tiles** `models/<USE_CASE>/v<N>/test_tiles/<tile>`: the validation tiles any `boxes.json` of the run lists, as
JPEG bytes from the dataset zip, sent once per run (a tile already there is not sent again).

`notified.json` in the run folder is MecWise's own (which notifications it sent); the job and the VM never read it.

## Tests

`tests\vm_train_offline_test.py` (GPU rules with a fake GPU, progress reading; since 30 Nov 2026 also runs of several
models with a fake train_rfdetr.py and fake clocks, and train_rfdetr.py's boxes.json and test tiles) and
`tests\train_job_offline_test.py` (the whole job against a fake VM and container, Azure's 202/Location answers, orders
of several models, and the start command's file checks run in PowerShell against a stand-in folder), with
`C:\yolo\rfvenv\Scripts\python.exe`. Neither touches Azure, the GPU or Ollama. Since 7 Dec 2026 also
`tests\train_dfine_offline_test.py` (D-FINE M's recipe numbers, its two stages and the stop rule, the COCO files,
metrics.csv, the config it gives D-FINE; no torch needed) and, in the other two, D-FINE M's runs and the start command's
check for it.

D-FINE M on a PC (CPU, nothing uploaded), as run on 7 Dec 2026 with D-FINE's code and weights in
`C:\AI_PAL_V5\_build_multi_model\dfine` (its own venv there, `requirements-dfine.txt` with PyPI's CPU torch):

```
<dfine venv>\Scripts\python.exe train_dfine.py --use-case PADDY --dataset <folder>\PADDY_v11.zip --version 11
    --smoke 8 --smoke-epochs 3 --work <folder>\work --code <dfine>\code --weights <dfine>\weights\dfine_m_coco.pth
```

Smoke test of the VM half on a PC (CPU, nothing uploaded with `--dataset`), as run on 30 Nov 2026:

```
C:\yolo\rfvenv\Scripts\python.exe vm_train.py --use-case PADDY --version 3 --status-file <folder>\status.json
    --skip-gpu-check --dataset <folder>\v3.zip --smoke 8 --models rfdetr-medium,rfdetr-large
    --work <folder>\work --logs <folder>\logs
```

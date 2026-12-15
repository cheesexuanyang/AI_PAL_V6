# Chilli padi: YOLOv8 training pilot

Start with a small reviewed symptom dataset and a pretrained YOLOv8s detector. The
new photos resolve individual leaves; the next bottlenecks are trustworthy labels
and independent plants for evaluation. More tiles or more epochs cannot replace either.

This folder is a new standalone workflow. The original photos and scripts in
`C:\yolo` and the Blazor application have not been changed.

## What the audit found

- 25 photographs, each 3664 × 2748, about 100 MB in total; all retain camera GPS metadata.
- DJI H30T metadata, captured on 15 September 2026 in two short bursts: roughly
  15:57 and 17:18–17:19 Singapore time. The burst counts are 9 and 16.
- No identical file hashes, but several visually similar or overlapping views.
  Different file hashes and different camera GPS coordinates do not prove different plants.
- All 25 decode successfully. Pillow and OpenCV produce identical RGB pixels for all
  25. The initial direct-preview display showed false corruption; decoded previews
  are clean. All files contain JPEG end markers followed by trailing bytes. Those
  trailing bytes alone do not establish corruption. No repair or image synthesis was applied.
- Leaf deformation and colour variation are visible. These are visual observations,
  not confirmed disease diagnoses. Colour variation alone does not establish mosaic.
- This Windows Python environment has CPU PyTorch; a CUDA GPU is not available here.

Open [the 25-photo contact sheet](runs/audit/contact_01.jpg),
[the audit manifest](runs/audit/manifest.csv), and
[the 12-crop pilot](runs/pilot/tiles_contact_01.jpg).

## What changes from the old workflow

Your original `chili_yolov8_colab.ipynb` uses YOLOv8s at 1024 pixels. `tile.py`
already uses overlapping 1024-pixel tiles, and `split.py` keeps each source photo's
tiles together. Keep those good ideas. A fixed nine-part grid is not inherently wrong.

The important changes are:

1. AI produces **proposals**, never automatically approved training labels. Its
   agreement across three runs is not independent verification; systematic errors
   can repeat. The old merger also allows centre containment to match boxes of very
   different sizes, potentially confusing a leaf with a larger foliage region.
2. Review missed leaves as well as proposed boxes. An empty response is not a healthy
   image. Only an explicit reviewed negative becomes an empty YOLO label file.
3. Keep overlapping views of the same plants in one split, even across capture bursts.
   Splitting by photo alone cannot prevent that leakage.
4. Restrict the initial task to individual leaves and three visible symptoms. Weeds,
   missing planting positions, pest identity, and wilting need separate definitions
   and data. The old indexing library retrieves similar crops; it is not a trained
   object detector or independent label verification.
5. Train on clean pixels, without drawn grids or boxes. Retain enough resolution to
   inspect the leaf. Use the same crop scale when running the trained detector.

## Label policy

| Class | Positive evidence | Common confusion to reject |
|---|---|---|
| `yellowing` | Clearly yellow/chlorotic tissue on a leaf | Sun glare, flowers, fruit, naturally pale new growth |
| `leaf_curl` | Clearly rolled, cupped, twisted, or deformed blade | A normal leaf seen edge-on or partly hidden |
| `mosaic_like` | Clear irregular lighter/darker patches within leaf tissue | Shadows, glare, texture, compression, general paleness |

Draw a tight axis-aligned box around the visible **individual leaf**, consistently
including the blade rather than a whole branch or a vague patch of foliage. Small
shoots that do not resolve into individual leaves are not dependable leaf targets.

For this baseline, use one dominant class per leaf: convincing mottling first,
otherwise convincing deformation, otherwise yellowing. Record secondary symptoms
in notes. This is an annotation convention, not a rule about biological causes.
If a target leaf is ambiguous, exclude the crop rather than silently treating the
unlabelled symptom as background. Do not exclude challenging but interpretable
examples just to improve a score. Check all visible leaves before approving.

Standard YOLO detection labels assign a class to a box. The same leaf may really have
several symptoms. If reporting all co-occurring symptoms is required, the preferable
next architecture is **YOLOv8 leaf detection followed by a multi-label crop classifier**.
The present single-dominant-symptom baseline does not solve that multi-label task.

Specific virus diseases can have overlapping symptoms; a visible symptom detector
does not establish the underlying pathogen. See the
[University of Maryland explanation](https://www.extension.umd.edu/resource/viruses-vegetables).

## Recommended experiment

1. Review the prepared 12 crops from six frames. This is a label feasibility check,
   not a training dataset. Include background and normal-looking foliage. Check AI
   box placement, missed objects, false proposals, and consistency between classes.
2. Agree on a small visual reference set with accepted/rejected examples per class.
   An agronomist is most valuable for this limited reference and test set if one
   becomes available. With no reviewer at all, label correctness and accuracy remain
   unverified, regardless of how many AI votes agree.
3. Expand with additional independent plants, dates, and lighting. A practical initial
   collection target is 100–200 distinct plant views, a few hundred clear leaf examples
   per supported class, and roughly 20–30% reviewed negative crops. These are starting
   targets, not a statistical sufficiency claim. Prefer diversity over repeated views.
4. Assign plant/plot groups before export. With sufficient independent groups, aim
   approximately for 70% train, 15% validation, 15% final test, while checking class
   coverage. Do not split individual crops at random. If photos share plants, merge
   their groups transitively. Timestamp bursts are suggestions only. With just the
   current two bursts, keep the results exploratory and collect a separate test set.
5. Fine-tune YOLOv8s at 1024 pixels. The notebook starts with batch 4, up to 100 epochs,
   early stopping after 20 epochs without improvement, mild colour changes, and no
   Mosaic/MixUp augmentation. These are baseline settings to validate, not claimed optima.
6. Inspect errors; add the hard examples and correct labels, then retrain. Compare
   changes on the same independent validation groups. Evaluate the final test set once
   the model and confidence threshold are fixed. Report per-class precision/recall,
   mAP50/mAP50–95, and false alarms on healthy full images. Count independent plants,
   not just tiles, when describing dataset size.

Start with fewer classes if reliable examples are missing. For example, if mosaic-like
patterns cannot be distinguished consistently, collect better close-ups instead of
forcing those labels. Enabling a two-stage multi-label system, segmentation, or larger
models should follow evidence that the baseline's task definition is insufficient.

## Files and current state

| File | Purpose |
|---|---|
| `audit_images.py` | Read-only image inventory, source hashes, EXIF/GPS, contact sheets |
| `dataset.py` | Overlapping clean crops, Label Studio tasks, reviewed YOLO export |
| `propose_labels.py` | Optional GPT-5.6 Sol proposals; supports your old Azure credential function |
| `consensus.py` | Three blind passes, geometric matching, label votes, and retained disagreements |
| `pilot_report.py` | Read-only side-by-side report with combined and individual-pass overlays |
| `label_config.xml` | Three classes plus explicit positive/negative/exclude review states |
| `chilli_yolov8_colab.ipynb` | Self-contained GPU smoke run, training, validation, optional test/export |
| `predict_tiled.py` | Crop inference, full-image coordinates, class-wise duplicate suppression |
| `test_pipeline.py` | Data-integrity tests using artificial fixtures and no API calls |

The audit and 12 pilot crops have been generated. The user authorised a three-pass
Sol pilot; its actual completion counts and usage are recorded in
`runs/pilot/pilot_summary.json`, and the visual results are in
`runs/pilot/review_report.html`. All results remain unreviewed proposals. No Label
Studio submissions, Colab runs, or trained chilli weights have been produced.
GPU training still requires live validation. Notebook code compiles and its training
settings are accepted by locally installed Ultralytics 8.4.143; 28 data-integrity and
consensus tests pass. These checks are not model-accuracy measurements.

## Run locally

Use PowerShell from this folder. Your existing virtual environment already contains
the image-processing dependencies and Label Studio.

```powershell
Set-Location 'C:\AI_PAL_V3\MecWise.Blazor_V6.8\ml\chilli_yolov8'
$pythonExe = 'C:\yolo\venv\Scripts\python.exe'
```

The prepared pilot is `runs\pilot`. To audit a different collection and prepare all
its crops, use new output names (existing folders are never automatically deleted):

```powershell
& $pythonExe audit_images.py --source 'C:\yolo\newimages' --out runs\audit_v2
& $pythonExe dataset.py prepare --manifest runs\audit_v2\manifest.csv --out runs\full_v2
```

Crop defaults are 1024 pixels with at least 20% overlap. Edge fitting increases
overlap to avoid tiny edge crops and nearly identical final crops. Full preparation
produces 20 crops per image at these dimensions, not 20 independent observations.
The existing 12-crop pilot is a deterministic sample, not a symptom-balanced dataset.

### Optional AI proposals

First inspect the dry run. The second command submits up to 36 analyses through your
existing Azure deployment: three blind passes for each of the 12 pilot crops.
Repeated invocations resume only missing passes. Successful passes are saved separately
by crop and pass number, and their response IDs must be distinct.
The adapter loads the existing script and calls its credential function; credentials
are not printed or copied into this project. The deployment must exist and be enabled.

```powershell
& $pythonExe propose_labels.py --project runs\pilot --runs 3 --limit 36 --model gpt-5.6-sol --legacy-script 'C:\yolo\autolabel.py'
& $pythonExe propose_labels.py --project runs\pilot --runs 3 --limit 36 --workers 3 --model gpt-5.6-sol --legacy-script 'C:\yolo\autolabel.py' --send
& $pythonExe pilot_report.py --project runs\pilot
```

Each request has the same prompt and clean image, with no access to previous answers.
Fresh requests to one model are still not independent expert opinions. Matching is
class-independent so class disagreements remain visible. Every pair of boxes in a
group must have IoU of at least 0.50, with at most one vote from each pass. Box placement
is considered stable at 0.75. These are provisional review heuristics, not proven
object identity. No centre-containment shortcut is used, and every valid finding is
retained even if it appears only once. Conflicting labels, variable boxes, missing
passes, and possible ambiguous matches are flagged. The displayed box is an actual
proposal; the displayed majority label remains provisional. A tied label is chosen
deterministically for display and flagged for correction.

`--limit` counts new logical API calls, not crops; temporary HTTP failures may trigger
retries. Do not run two instances of the sender at once. `--assemble-only` with the same
model and `--legacy-script` arguments rebuilds local outputs without credentials or
network calls. It can also inspect partial results. Raw paid responses are saved before
parsing so invalid/incomplete responses remain available for diagnosis.

The report is read-only. It shows vote counts, clean crops, all retained groups, and
the three original passes. Single-pass findings are not discarded, and three empty
responses do not automatically approve a negative. Use Label Studio to make corrections
and submit reviewed annotations. The per-region consistency text shows the pass evidence.

Alternatively, provide `OPENAI_API_KEY` through your environment and omit
`--legacy-script` to use the standard OpenAI Responses API. Do not paste keys into
source files. The script sends clean crops and requests structured coordinates;
failures, refusals, and incomplete responses never become negative labels. Returned
boxes still require inspection; general vision models have limitations in precise
[spatial localisation](https://developers.openai.com/api/docs/guides/images-vision).
The [model documentation](https://developers.openai.com/api/docs/models/gpt-5.6-sol)
describes image input and structured output support.

### Review in Label Studio

1. Run `& .\runs\pilot\start_review.ps1`. It uses port 8081 and separate local
   project storage; open the address printed by Label Studio.
2. Create a project and paste `label_config.xml` into its labelling interface.
3. Import **either** `tasks_with_proposals.json` after AI calls, **or** `tasks.json`
   for manual annotation. Do not import both into the same project.
4. Correct boxes/classes, add missed leaves, then choose `approved_positive`,
   `approved_negative`, or `exclude`. A positive must contain boxes and a negative
   must contain none. AI predictions have no review choice selected.
5. Export the complete **JSON** format as `runs\pilot\reviewed.json`, preserving
   review choices and task metadata. Do not use JSON-MIN or YOLO export here.

Before export, edit `runs\pilot\frames.csv`: set `group_id` and `split` for the
source frames. If the same plants are visible in two frames, give them the same
group and split. If their relationship is unknown, leave these blank and collect
the needed information; the exporter will stop rather than invent independence.
Optional ROI coordinates in the audit manifest are measured on EXIF-oriented originals.

```powershell
& $pythonExe dataset.py export --project runs\pilot --annotations runs\pilot\reviewed.json --out runs\dataset_v1
```

This is a feasibility command, not an instruction to claim a strong model from
12 crops. Export requires independent train/validation groups and reviewed examples
of every enabled class in both. `--classes yellowing,leaf_curl` explicitly narrows
the task; other class annotations must be resolved first, never silently discarded.

### Train and run predictions

Upload `chilli_yolov8_colab.ipynb` to Colab, select a GPU runtime, and upload the
exported `dataset_v1.zip` when prompted. The notebook includes the smoke run and
downloads training outputs and `best.pt`. It uses actual YOLOv8s weights, not YOLOv6.
The final-test cell and ONNX export are optional and off initially.

After downloading `best.pt`, run on new full-resolution photos with the same crop size:

```powershell
& $pythonExe predict_tiled.py --weights 'path\to\best.pt' --source 'path\to\new_test_photos' --out runs\predictions_v1 --size 1024 --device cpu
```

Inference merges boxes in full-image coordinates using class-wise NMS. Truncated
edge boxes and neighbouring overlapping leaves can still cause duplicate or merged
detections; inspect them on the independent full-image test set. This script does
not solve multi-label symptoms. Source photo GPS is preserved in JSON; it is not
the exact geolocation of an individual leaf. No .NET deployment adapter is included.

Official references: [YOLOv8 models](https://docs.ultralytics.com/models/yolov8/),
[training arguments](https://docs.ultralytics.com/modes/train/),
[detection data format](https://docs.ultralytics.com/datasets/detect/), and
[Label Studio local files](https://labelstud.io/guide/storage.html#Local-storage).

# Tile Labelling module: the contract

This file is the single source of truth that the server BO, the client BO, the JavaScript and the Python
tools all follow. If code and this file disagree, fix one of them; don't let them drift.

The user's design (two screenshots, no file on disk): a "Tile Labelling" screen and a "Manage classes"
pop-up. The flow is that GPT pre-labels each new photo's tiles, a person checks every tile (fixing boxes and
names, deleting false ones, adding missed ones), and the finished photos are exported in YOLO format for
retraining. It is a separate module from Inspection Review (`BO_folder\Inspection_BO\Mecwise.HR.Inspection`)
but is built the same way. Reuse that code's patterns wherever possible.

## Names

| Thing | Name |
|---|---|
| Designer project | `LABEL` |
| Form (Form Builder) | `TRN_LABEL_BLZ`, module `TRN-LABEL`, base table `TRN_LABEL` |
| Generated browse screen / browse definition | `TRN_LABEL_BLZ_G` / `TRN_LABEL_B` (view `SV_TRN_LABEL_BRWS`) |
| Literal the JS draws into | `LIT_LABEL` |
| Server BO | assembly + namespace `Mecwise.HR.Labelling.Server`, class `LABELLING_BLZ : ScreenService` |
| Client BO | assembly + namespace `Mecwise.HR.Labelling.Client`, class `LABELLING_BLZ : Screen` |
| Program ID | `Mecwise.HR.Labelling.Client.LABELLING_BLZ` |
| JavaScript | `user-include\TRN_LABEL_BLZ.js`, global `window.trnLabel` |
| Doc type of a photo | `TLB` (dept `GEN`; test company `SDA`) |
| Doc type of a class row | `LCS` (dept `GEN`) |
| Files on disk | `<Uploads>\label\<RUN_NO>\<photo file>` and `<Uploads>\label\<RUN_NO>\tiles\r<row>c<col>.jpg` (1-based, e.g. `r1c1.jpg`) |

`<Uploads>` = `C:\LowCode\MecWiseHRV68_STD\MecWise.Blazor\Uploads` (the server code gets it from
`ApiSetting.UploadFolderAbsolutePath`). Paths stored in the tables are RELATIVE to it, with backslashes,
e.g. `label\2610000001\DJI_0739.jpg`.

## Tables

All four are designer tables, so each also has the designer's 36 standard columns. The primary key is
`COMP_CODE nvarchar(4), DOC_TYPE nvarchar(3), DEPT_CODE nvarchar(3), RUN_NO nvarchar(10), LINE_NO numeric(8,0)`.
The standard columns include EMPE_ID nvarchar(15), SUBMIT_ID nvarchar(20), TRNS_DATE datetime,
FORM_TEXT nvarchar(2000), DATA_ACES_ID nvarchar(60), CREA_DATE datetime, CREA_BY nvarchar(30),
TIME_LOG datetime and USER_LOG nvarchar(30). Every column except the key is nullable. Code must write
`CREA_DATE`/`CREA_BY` on insert and `TIME_LOG`/`USER_LOG` (= the user id, fitted to 30) on every write,
using `dbo.GetLocDate()` for the time.

### TRN_LABEL: one row per photo (LINE_NO = 10)
| Column | Type | Meaning |
|---|---|---|
| BATCH_ID | nvarchar(50) | photos imported together |
| USE_CASE | nvarchar(10) | e.g. `CHILLI`; picks the class list |
| IMG_NAME | nvarchar(200) | photo file name (shown as "Image") |
| SRC_IMG_PATH | nvarchar(500) | the full photo, relative to Uploads; stored UPRIGHT (EXIF already applied) |
| IMG_W, IMG_H | numeric(10,0) | photo size in px (upright) |
| TILE_COLS, TILE_ROWS | numeric(5,0) | grid size |
| AI_MODEL | nvarchar(100) | GPT deployment that pre-labelled it, '' if none |
| LBL_STS | nvarchar(20) | `TO_DO` / `IN_PROGRESS` / `DONE` (worked out on every save; there is no Submit) |
| PROGRESS | nvarchar(50) | e.g. `6 / 42 · 3 boxes` (see Progress below) |
| DATA_SPLIT | nvarchar(10) | `train` / `val`, fixed at import, never changed |

TRNS_DATE = when the photo was imported. SUBMIT_ID = who completed it (the save that made it DONE).

### TRN_LABEL_DETL: one row per tile (LINE_NO = tile number 1..N)
| Column | Type | Meaning |
|---|---|---|
| TILE_ROW, TILE_COL | numeric(5,0) | 1-based position; tile number = (row-1)*cols + col (rows outer, columns inner, as tile.py) |
| X0, Y0 | numeric(10,0) | pixel origin of the tile in the upright photo |
| TILE_W, TILE_H | numeric(10,0) | normally 640 x 640 (less only if the photo is smaller than 640) |
| IMG_PATH | nvarchar(500) | the tile JPEG, relative to Uploads |
| TILE_STS | nvarchar(20) | `TO_DO` / `HAS_BOXES` / `NO_OBJECTS` / `NO_PLANTS` |
| REMARKS | nvarchar(4000) | tile remark |
| AI_BOX_CNT | numeric(5,0) | how many boxes GPT drew (written once by the import) |
| CHK_BY | nvarchar(50) | who checked it |
| CHK_DATE | datetime | when |
| FORM_TEXT | nvarchar(2000) | Compare AIs: each AI's own boxes on the tile, written once by the import of a tiling_job/11 photo several AIs labelled (see "Compare AIs") |

### TRN_LABEL_BOX: one row per box (LINE_NO = tile number * 1000 + k, k = 1..999 in list order)
| Column | Type | Meaning |
|---|---|---|
| TILE_NO | numeric(5,0) | the tile |
| CLS_CODE | nvarchar(50) | class code (TRN_LABEL_CLS.CLS_CODE) |
| BOX | nvarchar(50) | `x1,y1,x2,y2` on the 0-1000 scale of the TILE, origin top-left, x2>x1, y2>y1, at most 1 decimal, invariant culture (e.g. `103,58.5,240,190`) |
| SRC | nvarchar(10) | `AI` (as GPT drew it) / `AI_EDIT` (an AI box a person moved, resized or renamed) / `PERSON` |
| RSRV_CHAR_1 | nvarchar(100) | the AIs' note on a box several AIs labelled (see "Tile Labelling with several AIs") |
| RSRV_CHAR_2 | nvarchar(100) | `OUT` on an AI box left out of training (see "The Use ticks per tile") |
| RSRV_CHAR_3 | nvarchar(100) | Compare AIs: the spot number of a box from the AIs (`1`, `2` ...), kept by every save (see "Compare AIs") |

### TRN_LABEL_CLS: the classes of a use case
Key: COMP_CODE = the company, DOC_TYPE = `LCS`, DEPT_CODE = `GEN`, RUN_NO = the use case code (e.g. `CHILLI`),
LINE_NO = 10, 20, 30... in display order ("Seq" on screen = LINE_NO / 10).
| Column | Type | Meaning |
|---|---|---|
| CLS_CODE | nvarchar(50) | what training stores, e.g. `mosaic`. Pattern `^[A-Za-z0-9_-]{1,50}$`, unique per use case ignoring case |
| CLS_NAME | nvarchar(100) | what labellers see, e.g. `Mosaic` |
| COLOUR | nvarchar(10) | `#RRGGBB` |
| ACTIVE | nvarchar(1) | `Y` / `N` (inactive = hidden from new labelling, kept on old boxes) |

Seed for CHILLI (the v7 model's classes, same order as its data.yaml):
`mosaic / Mosaic / #00C8FF`, `yellowing / Yellowing / #FFE800`, `pest_damage / Pest damage / #FF3B30`.

Seed for PADDY (rice from overhead, named by what is seen from above, not by the disease; added 5 Oct 2026):
`white_panicle / White panicle / #D6409F`, `brown_spot / Brown spot / #FF9500`, `pest_damage / Pest damage / #FF3B30`.
brown_spot replaced `leaf_streak / Leaf streak / #00C8FF` on 9 Oct 2026 (the tools' seed only; the server's
SeedClasses in LABELLING_BLZ_CLOUD.cs still lists leaf_streak, used only for a company with no PADDY classes yet).

A class is "used" when a TRN_LABEL_BOX row of a photo with that USE_CASE (same company) has its code.
A used class can't be deleted and its code can't be changed; it can be renamed, recoloured and deactivated.

## Rules

- **Tile status.**
  - `TO_DO` means not checked by a person yet.
  - `HAS_BOXES` means done (the person ticked Done), with at least 1 box.
  - `NO_OBJECTS` means done (the person ticked Done), with 0 boxes.
  - `NO_PLANTS` means mostly ground: the import's vegetation filter (tile.py) found too little plant, so GPT was not called. It counts as done, and it can still be opened and boxed (it then becomes `HAS_BOXES`).
- **Consistency (enforced by the server on save).** `HAS_BOXES` needs at least 1 box. `NO_OBJECTS` and `NO_PLANTS` need 0 boxes, and `NO_PLANTS` is only allowed if the tile already was `NO_PLANTS`. `TO_DO` may have boxes (AI boxes not checked yet).
- **When a tile counts as done (client rule, the user's call on 8 Oct 2026).** ONLY when the person ticks
  **"Done — I've checked this tile"** in the panel. Leaving a tile (Prev/Next, a grid cell, a table row) and the title
  bar Save never change a tile's status; they only save what is on it. (Until 8 Oct, leaving a tile marked it checked.)
- **The Done tick** is always usable (also with boxes on the tile). Ticking it sets `HAS_BOXES` if the tile has boxes,
  `NO_OBJECTS` if not; unticking it sets `TO_DO`. A done tile follows its boxes afterwards (a box drawn on a
  `NO_OBJECTS` tile makes it `HAS_BOXES`, deleting the last box makes it `NO_OBJECTS`); a `TO_DO` tile stays `TO_DO`
  whatever is drawn on it. A `NO_PLANTS` tile shows the tick on ("mostly ground … counts as done"). The tick replaced
  the "No objects in this tile" tick, which went on 8 Oct (a tile ticked Done with no boxes means the same).
- **Saving.** Each tile is saved when it is left (in the background, without blocking the person) and on Save. The server skips tiles whose boxes, remark and status are unchanged. `CHK_BY`/`CHK_DATE` are written only when a tile's content or status actually changes.
- **Header status** (worked out by the server on every save; there is no Submit - the user's call, as on the review screen).
  - `TO_DO` while no tile has been checked by a person (NO_PLANTS doesn't count).
  - `IN_PROGRESS` once any tile is HAS_BOXES or NO_OBJECTS.
  - `DONE` once no tile is TO_DO. SUBMIT_ID is set to who made it done, and cleared if it stops being done. A done photo stays editable; putting a tile back to "to do" makes it IN_PROGRESS again.
- **Progress** = `{done} / {total} · {boxes} boxes`, where done = tiles not `TO_DO` (NO_PLANTS counts), total = all tiles, and boxes = all boxes of the photo. The separator is U+00B7 with a space each side. Use `1 box` for one.
- **Boxes from a person** must be at least 0.6% of the tile on each side (about 4 px), and are clamped to the tile. At most 300 boxes per tile. No rotation, ever.

## Server functions (Mecwise.HR.Labelling.Server.LABELLING_BLZ)

These are called as `Session.ExecServerFuncAsync<JObject>("Mecwise.HR.Labelling.Server", "LABELLING_BLZ", "<name>", args...)`.

- **Arguments are all strings.** No overloads: the platform picks by name and parameter count.
- **Never throw.** The platform turns exceptions into a null result, so catch everything and return `{ok:false, message}` (or `found:false`).
- **Rights.** `S` (read) or `U` (write) from `exec UP_SC_CHK_MDULE_ACCESS <user>, <module>`. The module is read from `EPF_SCRN.MDULE_ID` for `TRN_LABEL_BLZ`, falling back to `TRN-LABEL`, exactly as INSPECTION_BLZ does.
- **Identity.** The caller and the company come from `ClientSession`, never from the arguments (the company argument is only a fallback).
- **Images** are only read from inside Uploads (copy `UploadedImage` from INSPECTION_BLZ).

### GetLabelling(compCode, docType, deptCode, runNo)
Returns `{denied, found, readOnly, header, photo, grid, tiles, classes}`.
- **header**: `{runNo, batchId, file, useCase, status, aiModel, progress, split}`
- **photo**: `{img, w, h, error}`. `img` is a JPEG data URI no larger than 1600 px on its long side. Copy `PhotoDataUri` from INSPECTION_BLZ, but since the stored photo is already upright, no box turning is needed.
- **grid**: `{cols, rows, imgW, imgH}`
- **tiles**: `[{no, row, col, x, y, w, h, status, remark, aiBoxes, checkedBy, boxes}]`, ordered by tile number.
  - `x, y, w, h` are pixels in the upright photo.
  - Each box is `{cls, box:[x1,y1,x2,y2], src}`, where `box` is FRACTIONS (0-1) of the tile, i.e. the stored 0-1000 values ÷ 1000.
- **classes**: `[{code, name, colour, active, used}]`, in LINE_NO order. `used` is the count for the whole use case.
- If TRN_LABEL_CLS has no rows for the use case, the classes list is empty.
- If a box uses a code missing from the list, a class `{code, name: code, colour: "#999999", active: false, used}` is added so the screen can still show it.

### GetTile(compCode, docType, deptCode, runNo, tileNo)
Returns `{ok, no, img, w, h, error}`, where `img` is the tile JPEG from IMG_PATH as a data URI, as stored (about 640x640, up to roughly 150 KB).

### GetAiViews(compCode, docType, deptCode, runNo, tileNo)
Compare AIs (23 Nov 2026): the tile as each AI saw it. Returns `{ok, no, of, failed, spots, message}` - see "Compare AIs".

### SaveTiles(compCode, docType, deptCode, runNo, tilesJson)
`tilesJson` is `[{no, status, remark, boxes:[{cls, box:[x1,y1,x2,y2] fractions, src}]}]`.

For each tile:
1. Check that the tile belongs to this photo.
2. Check the classes: every code must exist in TRN_LABEL_CLS for the photo's use case. Inactive codes are allowed only on boxes the tile already had.
3. Clamp the boxes and drop invalid ones.
4. Normalise the status using the consistency rule above. A status that does not fit the boxes is corrected (boxes > 0 gives HAS_BOXES, otherwise NO_OBJECTS), except that `TO_DO` stays `TO_DO`.
5. Skip the tile if nothing changed.
6. Otherwise, in ONE transaction (`SET XACT_ABORT ON; BEGIN TRAN; ... COMMIT;`, built with `DB.SqlExpr` and run with `DB.EPSession.ExecSQL`):
   - DELETE the tile's boxes
   - INSERT the new ones (LINE_NO = no*1000+k, BOX on 0-1000 rounded to 1 decimal)
   - UPDATE the tile (TILE_STS, REMARKS, CHK_BY, CHK_DATE, TIME_LOG, USER_LOG)

Then recompute the header's PROGRESS and LBL_STS (only write when changed).

Returns `{ok, saved, status, progress, message, tiles:[{no, status}]}`, where `tiles` holds the status of every tile in the payload after the save.

Use the `SetValue = "ISNULL(%s, N'')"` placeholder for every string value in an UPDATE's SET part, because DB.SqlExpr turns an empty `%s` into `IS NULL`. See the comment in INSPECTION_BLZ.cs.

### GetClasses(compCode, useCase)
Returns `{ok, readOnly, useCase, classes:[{code, name, colour, active, used}], message}`.

### SaveClasses(compCode, useCase, classesJson)
`classesJson` is `[{code, name, colour, active, origCode}]` in display order. `origCode` is the code when it was loaded, and `""` for a new row.

Validation:
- Code pattern, unique ignoring case.
- Name required, at most 100 characters.
- Colour must be `#RRGGBB`; otherwise fall back to the palette by position.
- At least one active class.
- A used class (by origCode) must still be in the list with the same code.

Write all of it in ONE transaction: DELETE the use case's TRN_LABEL_CLS rows, then INSERT the list with LINE_NO 10, 20, 30... Needs the `U` right.

Returns `{ok, message, classes:[...as GetClasses]}`.

## Client BO (Mecwise.HR.Labelling.Client.LABELLING_BLZ)

Mirror `Mecwise.HR.Inspection.Client.INSPECTION_BLZ` (read it first):
- **LoadAsync** hides the title bar's New and Delete.
- **ShowRecAsync** loads only when the record key changed. The platform re-shows cached records, so redrawing on every call loses unsaved work.
- **AfterRenderAsync** re-mounts if the Literal lost the drawing.
- **ValidEntryAsync** (the title bar Save) awaits `trnLabel.saveAll`, toasts its result, then returns false. The toast says how far the
  photo is from training, from `left`: "Saved. N tiles still to do - this photo goes to training once they are done." or
  "Saved. Every tile is done, so this photo is Done - it goes into the next training set." ("Nothing new to save. …" when
  nothing had changed; without `left`, from an older cached JS, the photo's status decides). The JS does all saving itself (through `SaveTilesFromJs`), one request at a time, so the BO never sends tiles of its own.
- **Missing Literal**: a toast saying it should be added in the Form Builder.

### Header fields on the form
DOC_TYPE, DEPT_CODE, RUN_NO, IMG_NAME, USE_CASE and PROGRESS, all read-only. The BO keeps PROGRESS live with `SetFieldValue("PROGRESS", text)` (and `DataSource["PROGRESS"]`).

### JS → BO (`[JSInvokable]`, each returns the server's JSON as a string unless noted)
| Method | Does |
|---|---|
| `Task<string> SaveTilesFromJs(string tilesJson)` | server SaveTiles; then sets PROGRESS from its answer. A null server answer goes back as null (the JS treats it as a failure) |
| `Task<string> GetTileFromJs(string tileNo)` | server GetTile |
| `Task<string> GetAiViewsFromJs(string tileNo)` | server GetAiViews (Compare AIs); `{ok:false, message}` when the server doesn't answer |
| `Task<string> GetClassesFromJs()` | server GetClasses for the photo's use case |
| `Task<string> SaveClassesFromJs(string classesJson)` | server SaveClasses |
| `void ProgressFromJs(string text)` | live PROGRESS while working |
| `void ToastFromJs(string message, string kind)` | a platform toast; kind = info / success / warning / error |
| `Task<string> GetCloudPictureFromJs(string id)` | New page only: server GetCloudPicture for the Import tab's photo `id` (see "Import from cloud", pictures) |
| `void ImportFolderFromJs(string key)` | New page only: the Import tab's folder the user opened; its thumbnails are fetched |
| `Task<string> ImportFromJs(string key, string picksJson)` | New page only: imports the ticked photos (`picksJson` = their cloud folder names) of folder `key`; `{ok, message, kind}`: ok once the page has moved on, else what to show (`info` or `error`) |
| `void CancelImportFromJs()` | New page only: Cancel import - the photo on its way finishes, no other is started |

### BO → JS
| Call | Does |
|---|---|
| `trnLabel.mount(elementId, version, json, dotnetRef)` | `json` = the GetLabelling result |
| `trnLabel.isMounted(elementId, version)` | `bool`; re-attaches the drawn DOM if the Literal was redrawn |
| `trnLabel.saveAll(elementId)` | Promise of a JSON string `{ok, saved, nothing, message, status, progress, left}`: every tile not saved yet (or whose save failed) is sent, after any save already on the way; it marks nothing done. `left` = tiles still to do |
| `trnLabel.importThumbs(mapJson, dotnetRef, reset)` | New page only: the Import tab's thumbnails, `{id: data URI}`; `reset` drops an earlier load's first |
| `trnLabel.importClear()` | drops them (when a photo opens, or the screen loads again) |
| `trnLabel.importMount(elementId, stamp, json, dotnetRef)` | New page only: draws the Import tab into LIT_IMPORT (see "Import from cloud"); `"ok"`, or `"waiting"` while the Literal isn't on the page (tried again for 3 s) |
| `trnLabel.importNote(elementId, text)` | a line in the tab's place (while the BO reads the cloud) |
| `trnLabel.importIsMounted(elementId, stamp)` | `"yes"` / `"no"`; puts the drawing back if a redraw took it out |
| `trnLabel.importProgress(elementId, text, done, total)` | while the BO imports: `Importing k of n · <file>` over a bar; the tab is locked meanwhile |

The title bar shows Save and Return only: the BO hides New and Delete each time a record is shown (the platform rebuilds the title bar's items with the screen).

## JS (TRN_LABEL_BLZ.js)

Same structure and safety rules as `TRN_INSPECT_BLZ.js`:
- an IIFE
- `el()` helper
- CSS injected once (id `trn-label-css-v1`, class prefix `tl-`)
- `textContent` only, never innerHTML with data
- no inline handlers (the site's CSP forbids them)
- `mounts[elementId]` state
- `reattach()`

Colours follow the review screen: purple `#6E45A8`, lavender caption `#DDD0EC`, ink `#1F1B24`, muted `#6B6475`, rule `#E1DCE8`. The selected class row is filled in the class's colour.

### Layout (the user's design)
**"1. Image & tiles"** has three columns.
1. **Overview**: "Full image · {cols}×{rows} tiles". The shrunk photo has equal grid cells drawn over it, each with its number. Cells are tinted by status: To do dark, Done (ticked) light with a ✓, No plants hatched. The current cell has a white border. Click a cell to open its tile. Legend underneath. On a photo several AIs labelled, What the AIs found sits under the legend (see "What the AIs found"; it took over from the Find AI boxes row that sat over the photo).
2. **Tile**: "Tile {n} of {N} · row r, col c" with the zoom buttons (− / 100% / + / Fit) and ‹ Prev / Next › buttons, and the tile image on a dark stage with the boxes over it. The caption reads "drag to draw a box", and says the mouse wheel zooms.
3. **Panel**:
   - "Draw with label" with a "Manage classes" button.
   - The active classes as rows: swatch, name, and the count of boxes of that class in this photo. Click a row to choose the class to draw with; if a box is selected, it is renamed to that class.
   - "Boxes in this tile (n)": a list with a swatch, a class `<select>`, an `AI`/`you` tag and an × delete button. Hovering a row highlights the box. When empty it says "None yet. Drag on the tile to draw one."
   - The **Done — I've checked this tile** tick, with a hint line under it ("Tick once the boxes on this tile are right." /
     "No boxes: ticking means there's nothing to label here." / "Mostly ground — the AI skipped this tile, so it counts as
     done."); its box turns light green while on.
   - "Tile remark (optional)", placeholder "Anything unusual?".

**"2. Tiles"** has a lavender caption bar "Tiles in {file}" with pills: All (n) / To do (n) / Done (n), where Done counts every tile not to do (No plants too). The Status
column says To do / Done / Done · no objects / No plants. Below it is a table with the columns Tile, Row, Col, Boxes, Labels (e.g. `Mosaic ×2 · Pest damage`), Remark, Status. Click a row to open that tile; the current row is highlighted. On a photo several AIs labelled, 3/3 · 2/3 · 1/3 pills and an AI agree column follow (see "Find the AI boxes"), and, while one defect is picked in What the AIs found, its "Only … ×" chip.

Under 992 px wide, the columns stack.

### Editor (pointer events on the tile stage)
- **Draw.** Drag on empty space to draw a new box (PERSON) with the chosen class, which then becomes selected. A drag smaller than the minimum is just a click and deselects.
- **Select.** Click a box to select it.
- **Move.** Drag the selected box to move it, clamped to the tile.
- **Resize.** Drag one of its 8 handles to resize it, keeping the minimum size.
- **AI_EDIT.** An AI box that is moved, resized or renamed becomes `AI_EDIT`.
- **Look.** AI boxes are drawn dashed, the others solid. A small tag above each box shows the class name.
- **Keys** (ignored while typing in an input or textarea), as in Label Studio; the user kept these four:
  - `1`-`9` choose the n-th active class, and rename the selected box
  - `Delete` / `Backspace` delete the selected box
  - `Ctrl+Z` undoes the last change on this tile (per-tile stack, 50 deep)
  - `Esc` deselects
  (No keys move between tiles or tick Done - the user had keys like that taken out on 2 Oct.)

### Zoom (added 9 Oct 2026, the user's choices)
- **Mouse wheel** over the tile zooms in or out at the pointer (the spot under it stays put), from Fit (100%) to 400%.
  At Fit, scrolling down goes to the page as usual. Ctrl + wheel (a trackpad pinch) zooms too.
- **Buttons** in the tile bar, before ‹ Prev: − / the zoom level / + (1.25× steps around the middle) / Fit (the whole
  tile). − and Fit are disabled at 100%, + at 400%.
- **Moving around**: hold the mouse wheel down (the middle button) and drag. While it is held, a roll of the wheel does
  nothing (no zoom, no page scroll), and the browser's own middle-click auto-scroll is blocked over the tile. While
  zoomed in, a hint on the tile says "Hold the mouse wheel down and drag to move around". The user chose this over
  Space + drag and over Label Studio's way (Ctrl + wheel zooms, the wheel pans). Trackpads have no middle button, so on
  a trackpad you move around by zooming out and in again.
- **Boxes keep working** while zoomed: draw, select, move and resize all work in shares of the tile. Box lines, labels
  and handles keep their size on screen (their CSS sizes are divided by the zoom through `--tl-inv`).
- Opening a tile (Prev / Next, the grid, the table) starts at Fit. View only can zoom and move too.
- How: the image and its boxes sit in one layer (`.tl-zl`) moved and scaled with `translate(fx%, fy%) scale(z)`, where
  fx and fy are shares of the tile's frame. The pointer maps back as `((clientX - left) / width - fx) / z`.

### Tiles and saving
- Tile images are fetched with `GetTileFromJs`, cached (keep the last 24) and prefetched for the next tile.
- Leaving a tile saves it as it is (its status unchanged) by calling `SaveTilesFromJs` for it in the background if it differs from what was last saved. On failure the tile stays unsaved, a warning line is shown, and the next Save retries.
- Progress is computed locally after every change and sent with `ProgressFromJs` (debounced).

### Manage classes (modal, as designed)
- **Header.** Title "Manage classes · {useCase}", followed by the text "Changes apply to every image in this use case. Code is what gets stored for training, display name is what labellers see."
- **Rows.** Each row has:
  - Seq, with ▲/▼ to reorder
  - Code: disabled when used
  - Display name
  - Colour: a select over a 10-colour palette with a swatch
  - Active
  - Boxes: the used count, or — when 0
  - ×: disabled when used
- **Under the rows.** A "+ Add class" button and the note "Classes already used on boxes can't be deleted — untick Active to hide them from new labelling."
- **Buttons.** Cancel and Save classes. Save calls `SaveClassesFromJs`. On ok it replaces the classes in the state and re-renders; on error it shows the message inside the modal.

### View only
When `readOnly` is set, there is no editing, the modal is view-only and a banner shows.

## Python tools (tools\, run with C:\yolo\venv\Scripts\python.exe)

SQL goes through `sqlcmd -S "DESKTOP-9KCFIUQ\SQL2025" -d MecWiseHRV68_STD -E -C`, as `C:\yolo\v2\autolabel_v3.py` does. `sqlcmd` rejects `-W` and `-y` together.

### label_import.py
```
label_import.py --photos <folder> --use-case CHILLI [--batch NAME] [--comp SDA] [--dept GEN]
                [--no-ai] [--limit N] [--dry-run OUTDIR] [--remove RUN_NO]
```
- **Run number.** `RUN_NO` comes from `CP_RUN_NO` (`@CMD='GN'`, DOC_TYPE `TLB`), retrying if the number is already in TRN_LABEL, as `InspectReviewStore.NextRunNo` does.
- **Photo.** Opened with `ImageOps.exif_transpose`. If its orientation is 1, the file is copied byte-for-byte; otherwise the upright image is saved as JPEG q95.
- **Tiles.** Cut EXACTLY like `C:\yolo\v2\tile.py` (read it):
  - 640 px, 20% overlap, stride 512
  - the last row and column are shifted back inside the image
  - a photo side shorter than 640 px gives tiles that short (`w`/`h` = the crop's size, no black filler; since
    tiling_job/8, 26 Oct 2026 - before, PIL filled the rest of a 640 px square with black and MecWise showed it squashed)
  - `.convert("RGB")`, `crop`, `save(quality=92)`
  - the same vegetation test (share of pixels with 2G-R-B > 20 below 0.12 gives `NO_PLANTS`, and no GPT call)
- **GPT** is called per plant tile EXACTLY like `C:\yolo\v2\autolabel_v3.py` (read it):
  - same endpoint, deployment, headers and retries
  - the same blue grid overlay
  - the same schema, with the issue enum = the use case's active class codes
  - the same box clean-up (clamp, size filter, IoU merge). The size filter drops a box with a side under `box_min`
    or over `box_max` (0-1000 tile scale), read from the prompt file; without them it is autolabel_v3's 25 / 450
    (CHILLI). PADDY uses 20 / 650.
  - 8 threads
  - The instructions and the user text come from `tools\prompts\<USE_CASE>.json` (`{"instructions": "...", "user_text": "...", "box_min": n, "box_max": n}`, the last two optional). For CHILLI that is autolabel_v3's exact text.
  - Credentials come from `SV_MF_OPENAI` through sqlcmd.
- **DATA_SPLIT.** `val` if `int(sha1(file name).hexdigest(), 16) % 5 == 0`, otherwise `train`.
- **Classes.** If TRN_LABEL_CLS has no rows for the use case, insert its seed (CHILLI or PADDY); any other use case
  needs its classes added first.
- **Writes.** One transaction per photo: the header, N tiles and the AI boxes (SRC `AI`). Tiles are `TO_DO` (or `NO_PLANTS`), with AI_BOX_CNT set.
- **Output.** Prints per photo the run number, the tile count, the plant tiles, the boxes and the tokens/cost, and a total at the end (input $1.25/M tokens, output $10/M tokens).
- **`--dry-run OUTDIR`.** Writes the photo, tiles and generated SQL under OUTDIR and touches neither the DB nor Uploads.
- **`--remove RUN_NO`.** Deletes the rows and the folder.

### label_export_yolo.py
Not written. Step 5 became the Export tab of the Labelling screen instead (see "Export for training"), which follows
the rules below with these differences: DONE photos only (no `--all`), NO_PLANTS tiles always left out, and the zip goes
to the cloud as `datasets/<USE_CASE>/v<N>.zip`, not a dated file on the PC. The rules as first designed:
```
label_export_yolo.py --use-case CHILLI [--comp SDA] [--out C:\yolo\datasets] [--with-no-plants] [--all]
```
- **Which photos.** DONE photos of the use case (`--all` also takes unfinished ones, but only their checked tiles).
- **Class ids.** Follow the TRN_LABEL_CLS LINE_NO order of every class that has boxes or is active.
- **Tiles taken.** HAS_BOXES and NO_OBJECTS tiles (NO_OBJECTS becomes an empty .txt = background). NO_PLANTS only with `--with-no-plants`. TO_DO tiles never.
- **Files.** `images/<split>/<photo stem>__r{row-1}c{col-1}.jpg` (0-based, as v7 named them) with the tile JPEG copied byte-for-byte, and `labels/<split>/<same>.txt` with `cls cx cy w h` to 6 decimals (YOLO, normalised to the tile).
- **Metadata.**
  - `data.yaml`: `train: images/train`, `val: images/val`, `names: {0: ..., 1: ...}`, and no `path`, so it resolves next to the yaml.
  - `split.json`: photo → split, plus counts.
  - `manifest.json`: per class and per split counts, which run numbers, and when.
- **Zip.** `dataset_<USE_CASE>_<yyyymmdd_HHMM>.zip` with forward-slash names and no top folder, as `C:\yolo\v2\make_zip.py` writes it.

## Cloud tiling job (step 3 of the training pipeline, added 5 Oct 2026)

`tools\tiling_job.py`, packaged by `tools\Dockerfile` and run in Azure as a Container Apps job (or on the PC for a
test, see its header). It does the photo half of `label_import.py` (upright copy, 640 px tiles, plant test, optional
GPT boxes) with label_import's own functions, so its files are byte-identical (`tests\tiling_job_offline_test.py`).
It never touches SQL or MecWise; the Labelling module's Import (step 4) reads its output.

**Blob layout** (container `ai-training` in `mwdazurestorage`):
- in: `raw/<USE_CASE>/<batch>/<photo>.jpg` (only .jpg/.jpeg directly in the batch folder). Never changed by a job.
- filter run (use cases with a photo check, below): `filterimages/<USE_CASE>/<batch>/<photo>.jpg` (the keepers),
  `filterimages/<USE_CASE>/<batch>/_review/` (overview pictures, one note per photo, `filter.json` LAST)
- label run, per photo: `ailabelled/<USE_CASE>/<batch>/<stem>/` with `<photo file>` (upright, as label_import stores it),
  `tiles/r<row>c<col>.jpg` and `labels.json`, which is written LAST (a photo without it is unfinished). It reads its
  photos from `filterimages/<USE_CASE>/<batch>/` for a use case with a photo check, else from `raw/`.
- label run, per batch: `ailabelled/<USE_CASE>/<batch>/_done.json`, written when every photo has its labels.json. A
  batch with `_done.json` is never processed again. `<stem>` = the photo's safe name (`safe_name`) without extension.

**labels.json** (`"format": "mecwise-tiles/1"`): `use_case`, `batch`, `source` (the blob it was made from),
`photo {file, width, height, re_encoded}`, `split` (`data_split` of the file name), `grid {cols, rows, tile, overlap,
min_plant}`, `pre_label {mode: gpt|none, model, prompt_sha1, tokens_in, tokens_out, cost_usd, failed_tiles}`, and
`tiles [{no, row, col, x, y, w, h, file: "tiles/r1c1.jpg", status: TO_DO|NO_PLANTS, ai_failed, boxes: [{cls, box}]}]`
with `box` = x1,y1,x2,y2 on the 0-1000 scale of the TILE, exactly what label_import writes to TRN_LABEL_BOX (SRC AI).
These files are never changed after they are written, so they also keep GPT's original boxes for measuring later.

**_done.json** (`"format": "mecwise-batch/1"`): `use_case`, `batch`, `pre_label`, `photos [{file, folder, split,
tiles, plant_tiles, boxes, ai_failed_tiles, cost_usd}]`, `filter` (below; null without a photo check),
`totals {photos, tiles, boxes, cost_usd}`. `photos` holds the photos that were tiled: that is the list MecWise's
Import offers.

**Filter run and the user's check** (tiling_job/5, 19 Oct 2026; the user's design: their colleague passes whole drone
folders unsorted, the user used to sort out unrelated photos by hand, and a person must stay in the loop). A use case
whose settings have `"photo_check"` (a question, e.g. PADDY "Is this a drone photo looking down at a rice paddy field,
with rice plants filling most of the picture?") goes through two runs of the same image, each its own Azure job:
1. **Filter run** (job `filter-job`, env `STEP=filter`, or `--filter`): GPT looks at a 1024 px copy of every raw photo
   (decoded at a reduced JPEG scale, never at full size) with fixed rules (`tiling_job.CHECK_INSTRUCTIONS`): keep it
   when it shows what the question asks, healthy or partly bare too; drop it only when it clearly isn't usable (another
   crop, roads, buildings, people, vehicles, sky or horizon, a screenshot, diagram or document, too blurred, or almost no
   crop); when unsure keep it. The answer is `{note, keep}` (note first: describe, then decide). A failed or unclear
   answer keeps the photo; a file that can't be opened as a photo is dropped without asking. A keeper is copied byte for
   byte to `filterimages/<USE_CASE>/<batch>/<file>`. Every photo gets `_review/notes/<stem>.json` (`{format:
   mecwise-filter-note/1, file, source, keep, note, model, cost_usd, at}`), so a rerun doesn't ask about it again.
   Then the overview pictures `_review/dropped_01.jpg ...` (red frames, GPT's reason under each) and
   `_review/kept_01.jpg ...` (green), 60 photos a picture, and last `_review/filter.json` (`{format: mecwise-filter/1,
   use_case, batch, question, model, kept: [{file, note}], dropped: [{file, note}], pictures, cost_usd}`). A batch with
   filter.json, or one already labelled, is never filtered again. About $0.002 a photo.
2. **The user's check**, in the portal: the pictures in `_review/`; a good photo GPT dropped is uploaded into
   `filterimages/<USE_CASE>/<batch>/`, a bad one it kept is deleted there. Nothing else to do.
3. **Label run** (job `tiling-job`): leaves a batch alone until its filter.json is there, then tiles and pre-labels the
   photos directly in `filterimages/<USE_CASE>/<batch>/` (never `_review/`). It labels every filtered batch that isn't
   labelled yet, so each batch must be checked before it is pressed. _done.json's `filter` records what changed:
   `{from, question, model, gpt_kept, gpt_dropped, put_back: [files the user uploaded that GPT dropped], taken_out:
   [files GPT kept that the user deleted], added: [files that weren't checked], cost_usd}` - over time, how often GPT's
   check is wrong.
No question = no filter run, and the label run reads `raw/` as before (CHILLI). Tested on 30 Plot B photos the user
sorted by hand: GPT made the same choice on 29; the 30th, half ditch and half rice, the user kept and GPT dropped.
Not agentic: one fixed question per photo (agreed with the user). Starting the two runs by hand is for now; the user
wants it automated later.

**Settings per use case** (from tiling_job/3, 9 Oct 2026): `config/<USE_CASE>.json` in the container, read at the
start of every run, so a prompt or class change is a file edit in the portal, no rebuild. Without it, the job uses its
built-in copy: `tools\prompts\<USE_CASE>.json` with classes from `SEED_CLASSES`. The blob file has the prompt file's
fields plus `classes [{code, name, colour}]` (what GPT may answer; colours for the preview), and `instructions` may
be a list of lines (joined with newlines). A broken blob file stops the run; it never falls back silently.
`"pre_label"`: `gpt` (CHILLI, PADDY) or `none`; label_import.py honours `none` too. `"max_width"` (optional; PADDY
3664 from 16 Oct 2026): a photo wider than this is shrunk to it before tiling, so the H30T's 48 MP shots (7328 px) tile
like its 12 MP ones (42 tiles, not 165); labels.json then has `photo.re_encoded` true and `photo.resized_from` `[w, h]`
(null otherwise). The cloud cannot read
TRN_LABEL_CLS, so a class added in Manage classes must be added to the blob file's `classes` too before GPT can use it.
labels.json's `prompt_sha1` records which prompt made the boxes.
`"cut"` (optional, tiling_job/9, 26 Oct 2026; default `"tiles"`): `"whole"` keeps each photo whole - one tile, all of
it (`cut_tiles(img, dir, whole=True)`), the photo shrunk to `WHOLE_WIDTH` (1280 px) when wider instead of to
`max_width`, never enlarged; GPT is asked once per photo. For defects that are a big part of the photo (car damage).
labels.json's `grid` has `cut` ("tiles" | "whole"), cols = rows = 1 and `tile` = the photo's width for whole photos.
MecWise writes the key from the agent row's "Cut photos into tiles" switch (off = whole), only when it is whole or the
file already has the key, so PADDY's file is unchanged.
`"plant_check"` (optional, tiling_job/6, 22 Oct 2026; default true): true is the green check above (a tile under
MIN_PLANT green is `NO_PLANTS` and GPT isn't asked; CHILLI, PADDY). false sends every tile to GPT; its answer then
starts with `nothing_to_check` (`build_schema(codes, with_empty=True)`, plus one fixed line, `EMPTY_TILE_LINE`, at the end
of the instructions), and a tile GPT calls empty with no box left is `NO_PLANTS` too (one it calls empty but boxes stays
`TO_DO` with its boxes). labels.json's `grid.plant_check` records which. MecWise writes false for a use case made with
"＋ New use case" (the agent row's panel); without the key a file keeps the green check. The photo check's fixed text
has two wordings since tiling_job/6, picked by the green check (`check_instructions`): `CHECK_INSTRUCTIONS_CROP` (the
19 Oct crop text, unchanged: CHILLI, PADDY) and `CHECK_INSTRUCTIONS` (any subject; drops only what the question says to
leave out, screenshots, blur, or almost none of the subject) for use cases without it. One general wording for all was
tried on the user's 30 Plot B photos with real GPT (22 Oct): it matched their sorting on 22, then 24 of 30, against 29
for the crop text - it dropped sparse, weedy rice shots - so crops keep theirs. MecWise's panel shows the right one word
for word (`CheckInstructionsCropText` / `CheckInstructionsText`); the offline test checks they are the same.

## Import from cloud (step 4 of the training pipeline, added 8 Oct 2026)

The user's design (agreed through a clickable simulation): the Tile Labelling screen, opened with **+ New** on the
Labelling list, brings finished cloud photos in. The list itself can't carry a button of ours (the Form Builder
rebuilds it on every save of the form), and New opens this screen in Add mode, where our BO runs.

**Fields in the Form Builder** (form TRN_LABEL_BLZ). Since 9 Oct 2026 they sit in the first tab, "Import from the
cloud", of a Tab Field (see "Export for training" below for the tabs). The tab was redesigned by the user on 19 Oct
2026 (agreed through a clickable copy with the real photos): folders on the left, the open folder's photos as a grid
to tick in the middle, an import summary on the right. That replaced the Folder and Image dropdowns and the Import
button (`CLOUD_FOLDER`, `CLOUD_IMAGE`, `BTN_IMPORT`, deleted from the form):

| Field | Type | Label | Event |
|---|---|---|---|
| `IMPORT_USE_CASE` | Select Field | Use case | OnChange `ImportUseCaseChanged` |
| `LIT_IMPORT` | Literal Field | - | - (TRN_LABEL_BLZ.js draws the tab into it; LIT_LABEL on a form without it) |

**Client (LABELLING_BLZ.cs)**
- **New (Add mode):** the Import & export page (below); the photo's header fields (DOC_TYPE, DEPT_CODE, RUN_NO,
  IMG_NAME, USE_CASE, PROGRESS) and LIT_LABEL are hidden; the title bar keeps Return only. **A photo open:** the tabs
  are hidden.
- **Use case** items: the use cases with folders in the cloud; it starts on the first with photos to import.
- **The drawing** (`trnLabel.importMount`, `json` = `{ok, message, readOnly, useCase, folder, busy, folders:[{key,
  useCase, batch, total, left, photos:[{id, folder, file, tiles, imported}]}]}` for the picked use case): folders newest
  first, `3 photos · 3 new` or `25 photos · all imported`; it opens on the newest folder with photos to import. A
  photo card: its thumbnail, its file name and `42 tiles`, a tick box; one already in the Labelling list is greyed with
  `Imported` / `Already in labelling` and can't be ticked. `Hide already imported`, `Select all new (n)`. The summary:
  Photos selected, Tiles to label (the ticked photos' tile counts added up), the note "Each photo comes in with its
  tiles and the AI's boxes, and appears in the Labelling list.", and the button `Select photos to import` / `Import n
  photos`. Ticks are kept per folder until the data changes (only photos still to import keep them). Opening a folder
  calls `ImportFolderFromJs` (its thumbnails). Text from the data is always written as text, never as HTML.
- **The Literal's own content stays empty**: the JS draws beside it and only ever removes its own earlier copies (a
  node of Blazor's removed by the JS crashed Blazor's next redraw, 16 Oct 2026). Notes go through `importNote`.
  `AfterRenderAsync` asks `importIsMounted` and draws again when the platform's redraw took the drawing.
- **Import** (`ImportFromJs`): one `ImportCloudImage` call per ticked photo, in the folder's order; the summary shows
  `Importing k of n · <file>` over a bar (`importProgress`) and the tab is locked meanwhile.
  - One photo: a toast, then the screen opens that photo (Update mode, `RELOAD=1`, no history entry, so Return goes
    to the list).
  - Two or more: a toast (`3 images added to the Labelling list.`), then Return to the list (the user's call, 19 Oct
    2026: as the old "All images").
  - A failure stops there with its message in the summary (red) and a toast; what came in before stays in, and the
    folders are read again (so those show as imported).
  - **Cancel import** (added 19 Oct 2026, the user's call: stop and keep what came in): while an import runs, the
    button is `Cancel import`; pressed, it says `Stopping after this photo…` and calls `CancelImportFromJs`. The photo
    on its way finishes (stopping inside one could leave it half copied), no other is started, the page stays, the
    folders are read again, and the summary says `Import stopped: 2 of 5 photos came in. The other 3 are still in the
    cloud.` (or `Import stopped before any photo came in.`, or `All 5 photos came in before the import could stop.`).
  - Leaving the screen mid-way stops the loop; the rest stay in the cloud for next time.
- An old TRN_LABEL_BLZ.js still in the browser can't draw the tab: `importMount` doesn't answer, and the Literal says
  "The screen's code is out of date: press Ctrl+F5 to reload it."

**Server (LABELLING_BLZ_CLOUD.cs, part of the same class)**
- `GetCloudFolders(compCode)` → `{ok, denied, readOnly, configured, message, folders:[{key, useCase, useCaseFolder,
  batch, total, left, text, images:[{folder, file, boxes, tiles}], photos:[{folder, file, boxes, tiles,
  imported}]}]}`. Needs `S`; `readOnly` = no `I` (insert) right. `configured` false (with the reason in `message`)
  when a cloud setting is missing, the connection string has no account name or key, or the container name isn't one.
  Since 19 Oct 2026 a folder is listed while it has any photo to show: `photos` = the ones in this MecWise
  (`imported`) and the ones it may still import, by file name; `images` = only the latter; `total` / `left` count
  those. Photos another MecWise holds are left out altogether (a folder of only those isn't listed). `tiles` and
  `boxes` come from the batch's `_done.json`.
- `ImportCloudImage(compCode, useCaseFolder, batch, folder)` → `{ok, already, runNo, file, tiles, boxes,
  classesAdded:[], message}`. Needs `I`. `already` = the image was in this MecWise before (nothing written).
- **Rows** exactly as label_import.py `photo_sql`, one transaction, with:
  - `FORM_TEXT` = `Source: <container URL>/ailabelled/<USE_CASE>/<batch>/<folder>/`: how an image already brought in
    is recognised (never the key);
  - `BATCH_ID` = the batch folder name, `USE_CASE` = the use case folder in upper case;
  - `AI_MODEL` = labels.json `pre_label.model` ('' when `none`), `DATA_SPLIT` = labels.json `split` (a labels.json
    without a valid `split` gets one from a SHA-256 of the file name, about 1 in 5 to `val`: a fallback the cloud job
    never needs, since it always writes `split`);
  - `CREA_BY` / `USER_LOG` = the user who imported.
- **Classes**, in the same transaction: a use case with no classes yet gets its seed (CHILLI or PADDY, as above); a
  box code missing from the list is added (name = the code, the palette colour by position, active) and named in
  `message` and `classesAdded`.
- **Files**: the photo and its tiles, byte for byte, into `<Uploads>\label\<RUN_NO>\` and `...\tiles\`, before the
  rows. A failed import removes the folder it made.
- **Marker** `ailabelled/<USE_CASE>/<batch>/<folder>/_imported.json`, so an image is labelled in ONE MecWise only:
  `{"format": "mecwise-import/1", status, site, company, by, at, run_no, error}`, `status` = `importing` / `done` /
  `failed`, `site` = `@@SERVERNAME/DB_NAME()` of the MecWise that holds it, `at` in UTC.
  - Created with `If-None-Match: *` before anything is copied (of two copies importing at once, one wins); `done`
    with the run number after the rows are written; `failed` with the reason if the import fails.
  - An image is offered when it has no marker, or a marker of this site that isn't in this site's tables (a failed
    import, or a photo removed again). Another site's marker hides it.
  - The tiling job ignores these files (it only looks for `_done.json` and `labels.json`).
- **Settings** (from 14 Oct 2026; a SAS is no longer used, because it expires): two appSettings keys in the site's
  `appSettings.config`, in the same style as the site's other storage settings:
  `STORAGE.TRAINING.ACC.CONNECT` = the storage account's connection string
  (`DefaultEndpointsProtocol=https;AccountName=...;AccountKey=...;EndpointSuffix=core.windows.net`) and
  `STORAGE.TRAINING.CONTAINER` = the container's name (`ai-training`). The Blob REST API is called directly (no SDK,
  nothing extra to deploy), every request signed with the account key (Shared Key, HMAC-SHA256). The connection string
  and its key never go into a message or a log. The module reads, lists and writes; nothing in it deletes a blob.
  The container address must stay `https://<account>.blob.core.windows.net/<container>`: it is part of every imported
  photo's `FORM_TEXT`.
- Tests: `_cloudRootForTests` (set by reflection, as `_uploadRootForTests`) makes a local folder stand in for the
  container; `_cloudUrlForTests` gives it the real container's address, so the photos this MecWise holds are recognised
  from the database; `_noSweepForTests` skips the clean-up of deleted photos in GetCloudFolders (it writes).

**Pictures of the photos** (added 14 Oct 2026 for the Image dropdown; the user's design, agreed through a clickable
copy of the page): every photo shows a thumbnail, and while the mouse is on it the photo shows bigger beside it. Since
the redesign of 19 Oct 2026 the pictures are the Import tab's photo cards: each card's picture is an `<i class="tl-th
tl-th-<id>">` filling the card (4:3), so the rules and the hover below work on it unchanged, and the big picture opens
beside the card. What follows was written for the dropdown and still holds for the cards ("the list" = the card).
- **Look:** thumbnail 96 x 72 (sent at 192 x 144); "All images" has none; once an image is picked the box shows only
  its name. Big picture up to 600 x 450 at the photo's own shape, beside the list (on the right when there is at least
  360 px or more room than on the left), level with the row, inside the window, at least 160 px wide or not at all. It
  opens after the mouse rests 150 ms on a thumbnail, follows straight to the next thumbnail, and closes 120 ms after the
  mouse leaves, on a click, on Esc / Enter / Tab, or when the dropdown closes under a still mouse. Until the big picture
  arrives the thumbnail stands in, blurred, with "Loading…"; a failure says "The photo could not be loaded" (asked
  again next time). A hover needs a mouse (touch is ignored).
- **Client:** each image item gets the icon classes `tl-th tl-th-<id>` (`<id>` = a tag new per load + a number). The
  platform's dropdown draws an item's icon as `<i class="(icon classes) pr-2">`; `FieldSelect.AddItem(value, text,
  icon)` is newer than the References DLL, so it is called by name (the site's DLL has it). Picking a folder asks
  `GetCloudThumbs` for its images 8 at a time (an image left out of an answer is asked for again on the next pick) and
  passes them to `trnLabel.importThumbs`; the first lot of a load says `reset`. `GetCloudPictureFromJs(id)` passes the
  JS's request on to `GetCloudPicture`. A photo opening, or the screen loading again, calls `trnLabel.importClear`.
  Errors are swallowed: without pictures (e.g. an old JS still cached) the dropdown works as before.
- **Server:** `GetCloudThumbs(compCode, useCaseFolder, batch, imagesJson)` → `{ok, message, thumbs:[{folder, thumb}]}`,
  `imagesJson` = `[{folder, file}]`, 1-8 of them. `GetCloudPicture(compCode, useCaseFolder, batch, folder, file)` →
  `{ok, message, picture, width, height}`. Both need `S`; names must fit the import's patterns, the file must be the
  folder's name + `.jpg`/`.jpeg`. The thumbnail comes from `_preview.jpg` (the cloud job's preview, at most 2400 px)
  with its top 46 px (the bar of counts) cut off, or from the photo when there is no readable preview; the big picture
  always comes from the photo itself, so no AI box lines show. JPEGs are decoded in eighths at or above the size needed
  (SkiaSharp), shrunk with linear + mipmap sampling, JPEG quality 75 / 80. Kept in memory per cloud folder (1000
  thumbnails, 100 big pictures, oldest out first): a finished batch never changes. Read only: nothing is written to the
  cloud or the database.
- **JS:** one `<style id="trn-label-pics-v1">` holds the base rules and one rule per thumbnail
  (`i.tl-th-<id>, .tl-big-ph.tl-th-<id> {background-image:url(...)}`; only ids `[A-Za-z0-9_-]{1,40}` and
  `data:image/jpeg|png|webp;base64,...` addresses are taken). The big picture is one `.tl-big` panel on `<body>`
  (`position: fixed`, `pointer-events: none`). The listeners (capture phase, on `document`) are added on the first
  `importThumbs`.
- Tests: `tests\js` (the hover, with a stand-in dropdown; 135 checks in all) and a server run on a local stand-in and
  on the real container, read only.

**Deleting a photo from the Labelling list** (added 8 Oct 2026): the form has the Form Builder's "Allow Delete at Browse
Screen" ticked, so the list has MecWise's own row delete (with its "are you sure" question). That runs the designer's
`UP_TRN_LABEL @CMD = 'D'`, which deletes the TRN_LABEL row only. The rest is cleaned up by `GetCloudFolders` (so each
time the import page opens, for a caller with the `I` right), for the photos KNOWN to be deleted: those of the company
whose TRN_LABEL_DETL / TRN_LABEL_BOX rows are still there without their photo row. For each, first its
`<Uploads>\label\<RUN_NO>` folder (unless any TRN_LABEL row, of any company, still uses that number), then - once the
folder is gone - its tiles and boxes rows. A photo being imported never looks deleted (this import and label_import.py
write photo, tiles and boxes in one transaction), so its folder is never touched, however long GPT takes; folders with
no rows at all are left alone (changed 8 Oct after test ST-6; the first version went by folder age and removed such a
folder). Errors there are logged, never shown. A deleted cloud image is offered again (this MecWise's marker, no row),
so it can be imported again.

## Export for training (step 5 of the training pipeline, added 9 Oct 2026)

The user's design: **+ New** on the Labelling list opens the "Labelling · Import & export" page, two tabs of one Tab
Field. Import (above) is the first tab; the second packs every DONE photo of a use case into the next training zip in the
cloud, which training (step 6) picks up. The user turned down an Export button on the page without tabs (that page was
for single photos), a separate Datasets screen with its own list ("too confusing for users"), and sending each photo by
itself when it becomes Done.

**Fields the user added in the Form Builder** (form TRN_LABEL_BLZ):

| Field | Type | Label | Event |
|---|---|---|---|
| `tabField_e5rvunn` | Tab Field | tabs "Import from the cloud" / "Export for training" | - (keeps its Form Builder name; the code finds it from the fields inside) |
| `EXPORT_USE_CASE` | Select Field | Use case | OnChange `ExportUseCaseChanged` |
| `BTN_EXPORT` | Button Field | Export | OnClick `CloudExportClick` |
| `LIT_EXPORT` | Literal Field | - | - (Export's notes and progress bar) |

**Client (LABELLING_BLZ.cs)**
- **New:** the tabs show, LIT_LABEL is hidden, and the title bar says `Labelling · Import & export` (set by name through
  `Screen.SetTitleBarText`, newer than the References copy; the screen's own title comes back when a photo is open).
- **Use case** items: `key` = the use case, `text` = `PADDY · 1 of 3 photos done`, every use case with photos.
- **LIT_EXPORT** for the picked use case (the user's design of 16 Oct 2026, the tab's left side; inline styles only):
  - four cards, one row of four or two rows of two on a narrow tab (never 3 + 1): **Photos ready** `14` / `12 still
    being labelled` (or `every photo is Done`); **Tiles included** `588` / `0 "No plants" left out`; **Boxes** `1,317` /
    `across 3 classes`; **New since last training** `0 photos` / `last trained 16 Oct 2026` (or `not trained yet`; `–`
    when the trained dataset's photo list can't be read)
  - `Kept back for testing: 1 photo` (the `val` photos among the DONE ones; with none, in amber: "none yet (about 1 photo
    in 5 is, as more are labelled)")
  - a **Boxes per class** panel: per class, its Manage classes colour (grey if not `#RRGGBB`), name, a bar (longest =
    the class with the most boxes) and the count. Under it, in amber: "X has no boxes yet, so the model can't learn
    it." and, once the biggest class has 20+ boxes, for a class under a quarter of it: "X has far fewer boxes than the
    others. The model may miss it, so label a few more if you can."
  - `An export now makes PADDY v4. Last export: v3 · 16 Oct 2026, 10:20 AM.` (or `Last export: none yet.`)
  - With nothing DONE, the cards and then "No PADDY photo is Done yet. A photo goes in once every one of its tiles is
    ticked Done." instead of the testing line and the panel.
- **Export:** `StartExport`, then `ExportPhoto` once per photo (LIT_EXPORT: `Packing k of n · <file>` over a bar), then
  `FinishExport` (`Putting PADDY v1 in the cloud...`). Success: a toast with FinishExport's message, and the tab is read
  again (the version just made becomes the last export). A failure stops there with its message (toast + in red on the
  tab); nothing reaches the cloud. Leaving the page mid-way stops the loop, and nothing reaches the cloud either.
- Import and Export never run at the same time on the page.

**Server (LABELLING_BLZ_CLOUD.cs)**
- `GetExportInfo(compCode)` → `{ok, denied, readOnly, configured, message, useCases:[{useCase, photos, done,
  valPhotos, tiles, trainTiles, valTiles, noPlantsTiles, boxes, classes, perClass, next, last, training, newPhotos,
  text}]}`. Needs `S`; `readOnly` = no `I` right. Counts are over the DONE photos (`noPlantsTiles` = their `NO_PLANTS`
  tiles, which stay out).
  - `perClass` = `[{code, name, colour, boxes}]` in class-id order (the export's class list, see "Class ids").
  - `last` = `{version, at, atText, photos, tiles, boxes, by}` (counts -1 when there is no vN.json) or null.
  - `training` = the newest trained model, `{version, atText, newPhotos}`, or null: the highest
    `models/<USE_CASE>/v<N>/` holding a `report.json` (the training script uploads it last; a folder without it is a run
    that didn't finish). `atText` = its `started`, `d MMM yyyy`.
  - `newPhotos` = DONE photos (by IMG_NAME) not in that model's dataset, read from the `dataset` in report.json
    (`datasets/<USE_CASE>/v<N>.zip`) → its `v<N>.json` → `photos[].file`; -1 when that list can't be read; = `done` when
    never trained.
- `StartExport(compCode, useCase)` → `{ok, buildId, useCase, version, photos:[{index, runNo, file}], tiles, message}`.
  Needs `I`. Takes the DONE photos (RUN_NO order), the classes and the version number; nothing goes to the cloud yet.
  One export per use case at a time in a web app: your own earlier one is replaced (you left the page half way), another
  user's makes you wait until it finishes or has stood still for 15 minutes.
- `ExportPhoto(compCode, buildId, index)` → `{ok, done, total, file, tiles, boxes, skipped, message}`. Needs `I`. Only
  for index = the next photo; packs it and uploads its piece of the zip (one block). A photo no longer DONE is skipped.
- `FinishExport(compCode, buildId)` → `{ok, useCase, version, path, photos, tiles, boxes, trainTiles, valTiles, bytes,
  message}`. Needs `I`. Adds `data.yaml`, `split.json` and `manifest.json` and the zip's directory as the last block,
  then commits the blocks as `datasets/<USE_CASE>/v<N>.zip` with `If-None-Match: *` (a version made meanwhile by another
  MecWise is never overwritten: "...was made by someone else a moment ago. Press Export again..."). Then puts a copy of
  the manifest next to it, `v<N>.json`, with `zip_bytes` added (only logged if that fails).
- Any failure drops the export; uncommitted blocks never show in the cloud and Azure deletes them after a week.
  An export is kept in the web app's memory between calls (statics: the server BO is loaded once per app domain), so a
  site restart mid-way stops it ("This export has stopped... press Export again").
- **What goes in** - DONE photos of the company and use case; of each, the tiles `HAS_BOXES` and `NO_OBJECTS` (empty
  label file = background); `NO_PLANTS` and `TO_DO` tiles never. A box whose class isn't in the export's class list, or
  whose BOX can't be read, is left out and counted; a tile whose picture is missing is left out and counted.
- **Class ids** - Manage classes order (LINE_NO) of the classes that are active or have boxes in this export, numbered
  0, 1, 2...; a code used by boxes but missing from TRN_LABEL_CLS (can't normally happen) goes last.
- **Version** - the highest `v<N>.zip` or `dataset_v<N>.zip` directly in `datasets/<USE_CASE>/` + 1, so CHILLI carries
  on after its `dataset_v7.zip` with v8. Each export is a new, complete version; earlier ones stay. Shared by every
  MecWise using the container (the manifest names the site).
- **Zip** - plain zip, every file stored (not compressed), local headers with sizes and CRC-32 known (no data
  descriptors), at most 65,000 files and 4 GB (no ZIP64), forward-slash names, no top folder:
  - `images/<split>/<name>__r<row-1>c<col-1>.jpg` - the tile JPEG from Uploads, byte for byte; `<split>` = `train`, or
    `val` when the photo's DATA_SPLIT is `val`; `<name>` = the photo's file name without its extension, characters other
    than letters, digits, `.`, `_` and `-` turned into `_`, with `_<RUN_NO>` added if two photos would share it
  - `labels/<split>/<same>.txt` - one line per box in LINE_NO order, `class cx cy w h` as fractions of the tile, 6
    decimals, `\n` after each line (an empty file for a tile with no boxes)
  - `data.yaml` - a comment line, `train: images/train`, `val: images/val`, `nc: <n>`, `names:` as `<id>: '<code>'`
  - `split.json` - `{format: mecwise-split/1, photos: {<name>: train|val}, counts: {train|val: {photos, tiles, boxes}}}`
  - `manifest.json` - `{format: mecwise-dataset/1, use_case, version, zip, exported_at (UTC), exported_by, company,
    site, classes [{id, code, name}], tiles_taken, label_format, counts {photos, tiles, boxes, train, val, per_class
    {<code>: {train, val}}}, photos [{run_no, file, name, split, tiles, boxes, source}], left_out
    {photos_no_longer_done, tiles_picture_missing, boxes_class_not_listed}}`
- **Settings** - the same `STORAGE.TRAINING.ACC.CONNECT` and `STORAGE.TRAINING.CONTAINER` as Import.
- **Tests** - `_exportAnyStatusForTests` (set by reflection) also takes IN_PROGRESS photos (only their checked tiles), so
  the packing can be tested on real photos before any is DONE. With `_cloudRootForTests`, the blocks of a blob wait in
  `<name>.blocks\` next to it until committed. A harness run on 9 Oct 2026 (real database, local container) passed 21
  checks, and a Python check of the zips (CRCs, byte-identical tiles, YOLO lines recomputed from TRN_LABEL_BOX, read the
  way BO_folder\Training\train_rfdetr_test.py reads a dataset) passed.

## Export & start training (the Export tab's right side, added 16 Oct 2026)

The user's design: the Export tab in two columns (col-9 / col-3), "1. Dataset" on the left (Use case, LIT_EXPORT) and
"2. Train" on the right. "Export & start training" exports as Export does, then hands the new version to the training
job (BO_folder\Training\TRAIN_JOB.md), which turns the GPU VM on, trains and turns it off. The job is woken by a
"doorbell" (the user's choice over checking every 5 minutes): a message on the storage queue `train-orders`.

**Fields the user added in the Form Builder** (form TRN_LABEL_BLZ, right column of `columnField_e1a4ppm`; as saved
16 Oct 16:50, top to bottom: the two buttons in a 2-column row, Advanced settings, Epochs, LIT_TRAIN):

| Field | Type | Label | Event |
|---|---|---|---|
| (`EXPORT_START_FROM`) | Select Field | Start from | - (removed again 16 Oct) |
| (`EXPORT_RUN_NAME`) | Text Field | Run name | - (removed by the user 16 Oct: not needed) |
| `BTN_ADVANCED` | Button Field | Advanced settings | OnClick `AdvancedClick` |
| `EXPORT_EPOCHS` | Text Field, under Advanced settings | Epochs | - (shown by Advanced settings; 100 when empty) |
| (`EXPORT_IMG_SIZE`) | Text Field | Image size | - (removed by the user 16 Oct: always 640, the tile size) |
| `BTN_EXPORT` (now "Export Only"), `BTN_EXPORT_TRAIN` | Button Fields, in a 2-column Column Field | Export & start training | OnClick `CloudExportClick` / `CloudExportTrainClick` |
| `LIT_TRAIN` | Literal Field | - | - (the right side's notes) |

**Client (LABELLING_BLZ.cs)**
- **Start from**: taken out again on 16 Oct (the user's call): training always starts fresh, from RF-DETR's own
  weights; every export holds all the photos, so there is nothing to continue from. (The server and the job still
  take a start-from model, and GetExportInfo still lists the models, for later.) Epochs 100 and Image size 640 when
  empty. "▸ Advanced settings" shows / folds away the Epochs and Image size row ("▾ Hide advanced settings"; folded at
  first). Run name was removed by the user (not needed); the code sends "" when the field isn't there, and the
  server and job still keep a run name when one is sent.
- **Look** (the user's design): the code gives BTN_EXPORT the theme's `btn-outline-primary` (white, purple edge) and
  BTN_ADVANCED `btn-link` (Field.StyleClass; a button without a `btn-` class gets `btn-primary` from the platform).
  TRN_LABEL_BLZ.js writes CSS once when it loads (`trn-label-export-v1`): the headings: "1. Dataset" as `::before` of the Use case
  box, "2. Train" as `::before` of the right column (the `div` that directly holds the Advanced settings or LIT_TRAIN
  box, found with `:has()`, so it stays on top whatever the user puts above them), and the link in the theme's purple. It matches on the end of the
  platform's element ids (`<screen instance>__<FIELD_ID>`, e.g. `div[id$="__EXPORT_USE_CASE_Container"]`). The
  platform also lets every field of a column grow to the column's height (`flex-grow-1` on its
  `EpfSubContainer_<FIELD_ID>` box), which spread the right side out beside the tall left side; the JS sets
  `flex-grow:0` on the boxes of EXPORT_RUN_NAME, BTN_ADVANCED and LIT_TRAIN.
- **Export Only**: the export (RunExportAsync, shared), then LIT_TRAIN "Dataset exported as PADDY v5. Not sent for
  training."
- **Export & start training**: checks epochs 1-300 and image size (multiple of 32, 320-1280; a bad value opens the
  advanced row), the export, then server `StartTraining`. LIT_TRAIN: "Training run PADDY v5 started", ✓ Dataset
  exported (N photos), ✓ Sent to the training robot, ○ Waiting for training to begin (about a minute), "Training takes
  about 30 minutes. You can close this screen." A doorbell that failed or a refusal is said there and in a toast.
- **LIT_TRAIN otherwise**: a run going ("Training PADDY v5", its status message, "As of ..."), or the last run
  ("Last training: PADDY v4, finished 16 Oct, 3:23 PM · mAP50 0.42." / "... didn't finish: <why>"), and after 18:00
  the rule in amber. The button is off while exporting, a run of the use case is going, after 18:00, or without the
  right to export.

**Server (LABELLING_BLZ_TRAIN.cs; GetExportInfo in LABELLING_BLZ_CLOUD.cs)**
- `GetExportInfo` adds `trainingOpen` (local time UTC+8 before 18:00) and `trainingNote`, and per use case `models`
  (`[{version, key: models/<UC>/v<N>, atText, map50}]`, the newest 6 with a report.json) and `lastRun` (the newest
  `models/<UC>/v<N>/status.json`: `{version, stage, message, running (not ended, heard from in the last 30 min),
  stopped (not ended, silent longer), error, map50, startedText, updatedText}` or null).
- `StartTraining(compCode, useCase, version, startFrom, epochs, imgSize, runName)` -> `{ok, order, useCase, version,
  rang, message}`. Needs `I`. Refuses: bad epochs / image size, a start-from model of another use case or without a
  report.json, a version not in `datasets/<UC>/`, after 18:00, a run of the use case going, an order of the use case
  made in the last 5 minutes (the job is about to take it). Only the use case's own orders count
  (`<UC>_v<N>_<stamp>.json`: PADDY_2's don't block PADDY). An older waiting order was missed by the job (it came just
  before 6 pm, or its doorbell failed) and nothing would ring for it again (found in testing, 19 Oct 2026): the new
  order goes in beside it, the message adds "It replaces the PADDY v4 order, which the robot never picked up.", and the
  job trains the newest version of the use case and drops the older order (MecWise itself never deletes a blob).
  Writes `orders/train/<UC>_v<N>_<yyyyMMdd_HHmmss>.json` (`{format: mecwise-train-order/1, use_case,
  version, epochs, resolution, start_from, run_name (control characters dropped, 100 max), requested_by, requested_at
  (UTC), company, site}`, If-None-Match), then the doorbell: `CloudStore.PutQueueMessage("train-orders", <order name>)`
  (Queue REST, Shared Key with the same connection string; message kept a day; makes the queue when missing). A
  doorbell that fails leaves the order (ok, rang false; the message asks to press Export & start training again in a
  few minutes, when the order counts as missed).

## Training runs tab (the third tab, added 16 Oct 2026)

The user's design (mock-ups of 16 Oct), trimmed the same day to what the training job reports: no Start from, no
validation loss or loss chart (RF-DETR logs none), Precision/Recall as "Finds X of Y" and "wrong boxes", no % bar
(early stopping ends a run near epoch 30 of 100). "Use this model", the "1 running" badge and a notification are
for later.

**Fields the user adds in the Form Builder** (form TRN_LABEL_BLZ, a third tab "Training runs" on `tabField_e5rvunn`):

| Field | Type | Label | Event |
|---|---|---|---|
| `RUNS_USE_CASE` | Select Field | Use case | OnChange `RunsUseCaseChanged` |
| `LIT_RUNS` | Literal Field | - | - (the whole tab is drawn into it) |

**Client (LABELLING_BLZ.cs)** - on New, after the Export tab's data: the Use case dropdown gets the Export tab's use
cases (starting on the one picked there), then `GetTrainingRuns` is called in the background and the answer handed to
`trnLabel.runsMount(elementId, stamp, json)`. While a run is going (`running`), the client asks every 10 seconds for
that run alone (`onlyVersion`) and redraws; when it ends, the whole list and the Export tab's numbers are read again
(at most 6 hours of asking). `trnLabel.runsIsMounted` puts the drawing back after a platform redraw (AfterRenderAsync).
Export & start training switches the tab to the use case it just started. An older TRN_LABEL_BLZ.js in the browser
shows "press Ctrl+F5".

**JS (TRN_LABEL_BLZ.js, section "Training runs tab")** - draws, with textContent only: the picked run's header (Run,
Use case, Dataset · photos, Started by, Started); the steps Dataset exported > Getting the VM ready > Training ·
epoch N > Scoring > Finished (a failed run marks its step in red) with the status line (live: "Epoch N", best so far;
finished: "Stopped at epoch N", best epoch, minutes; failed / gave up / stopped answering: the reason); a green banner
on a finished run with the previous run's score (and whether the photos were the same); four cards (finished: mAP50 /
Finds X of Y / Wrong boxes / Took N min; live: best so far / Epoch / Running for / Previous run); the mAP50-per-epoch
chart (SVG, hover tooltip with precision and recall, the best point marked, the previous run as a dotted line); the
accuracy per class (New / previous / Change, colours from Manage classes); "Show log" (opens by itself on a failed
run); the VM line; and the table of runs (Run, Started, By, Photos, Epochs, mAP50, Status) - click a row to see it.
The run the user picked and the opened log survive the 10-second redraws.

**Server (LABELLING_BLZ_TRAIN.cs)** - `GetTrainingRuns(compCode, useCase, onlyVersion)` -> `{ok, denied, configured,
message, useCase, running, classes [{code, name, colour}], runs [...]}`, needs `S`. A run per `models/<UC>/v<N>/`
folder (newest first, 20 at most) that has `status.json` (the job's runs) or `report.json` (runs by hand):
`{version, photos (from datasets/<UC>/v<N>.json), byRobot, stage, message, running (not ended, heard from in the
last 30 min), stopped, error, startedText, updatedText, elapsedMinutes, epoch, epochs, requestedBy, vm {startedByJob,
stopped, note}, history [{epoch, map50, precision, recall}] (status.json's, or metrics.csv's for runs by hand),
logTail [], final {map50, found, of, wrong, perClass {code: map50}, epochsRun, trainMinutes} or null}`. NaN scores
(a class with no test boxes) come as null.

## Use case settings on the Labelling agent (step 1 of the agent plan, added 22 Oct 2026)

The boss's decision (21 Oct): every AI and training setting lives in the Agentic AI configuration. The Labelling agent
has one row per use case, Source Type **Training data** (`TRAIN`), and the Labelling module stays the workbench. The
row's panel is drawn by `AGENTIC_AI_DETL_BLZ.js` (`aiTrain`, the agent row screen's INCLUDE_FILES) into the Literal
`LIT_TRAIN_SET`, mounted by the agent form's client BO (`AGENTIC_AI_BLZ_DETL.cs` in C:\Agentic_AI_BO). The agent form
calls this module's functions by name (`Session.ExecServerFuncAsync("Mecwise.HR.Labelling.Server", "LABELLING_BLZ",
...)`), so the rules stay here. Until step 3 (Get photos ready), the cloud file is shared by every MecWise using the
container: the last save wins.

**Where the settings are kept** - the row's own column `AGENTIC_AI_DETL.TRAIN_SETTINGS` (NVARCHAR(MAX), added in the
designer together with the rebuilt `UP_AGENTIC_AI_DETL` and `SV_AGENTIC_AI_DETL`, and a hidden field of that name on the
form), as one JSON text: `{format: "mecwise-training-settings/1", useCase, filterOn, question, alsoLeaveOut [],
gptBoxes, photosPerRun (1-100, for Get photos ready), looks [{code, look}] (in the prompt's order; a defect described
later goes last), instructions (GPT's prompt without the defects' lines), tileQuestion, epochs (1-300, for Train the
model once the Agent page reads it), modelInUse ("" or v<N>; nothing reads it yet)}`. PADDY's are about 4,500
characters, more than the 4,000 a PLUGIN_PARAMS can keep - hence the column of its own.

**Server (LABELLING_BLZ_CLOUD.cs, region "Use case settings")**
- `GetTrainingSettings(compCode)` -> `{ok, readOnly (no U), configured, message, checkText (tiling_job.py's
  CHECK_INSTRUCTIONS, word for word), setup (what is still missing before a row can keep the settings: the column, the
  procedure passing it on, the view showing it; "" when nothing), useCases [{useCase, classes [{code, name, colour,
  active, used (boxes)}] (Manage classes), models [{version, key, atText, map50}] (as GetExportInfo), cloud {exists, modifiedText},
  start}]}`, needs `S`. Every use case with classes in Manage classes; `start` = the cloud file split into the row's
  shape (the first run of `- <code>: ...` lines whose codes are in Manage classes are the defects' descriptions, the
  rest stays the instructions; photo_check's `Also leave out:` lines come apart), or empty settings without a file.
- `CheckTrainingSettings(compCode, formJson)` -> `{ok, message}`, needs `U`. The agent row's Save asks it first: a use
  case with classes; a question when the photo check is on; with GPT boxes on, instructions, a tile question and at
  least one active defect described; lengths (question 1,000, leave-out lines 20 x 300, a description 2,000,
  instructions 30,000, tile question 500); and that TRAIN_SETTINGS exists, is passed on by UP_AGENTIC_AI_DETL, shows in
  SV_AGENTIC_AI_DETL and can hold this length (else a save would silently drop or cut the settings). When the panel's
  defect list was changed, formJson also carries `classes` (as SaveClasses takes it; the row never keeps it): a new
  defect needs a name with letters or digits, two defects can't share a code (ignoring case), then SaveClasses' own
  rules (`ClassListTrouble`, shared with it); the settings are then checked against that list. Nothing is written.
- `SaveTrainingSettings(compCode, formJson)` -> `{ok, changed, message, backup}`, needs `U`. After the row is saved:
  rewrites `config/<UC>.json`. Changes only `about` (now says MecWise writes the file), `pre_label` (gpt / none),
  `photo_check` (the question, plus `\nAlso leave out:\n- ...` lines; "" when the check is off, which also makes the
  label run read raw/), `classes` (the active described defects, in the descriptions' order, names and colours from
  Manage classes) and `instructions` (a list of lines: the defects' lines `- <code>: <description on one line>` go back
  after the first paragraph, before the first empty line) and `user_text`; every other key (max_width, box_min,
  box_max, schema_name, examples, examples_per_class, examples_intro, anything else) stays as it is, in its place. The
  file is written as the Python tools write it (indent 1, LF, final LF, UTF-8 without BOM), so a save that changes
  nothing compares equal and writes nothing; reading the live PADDY file and writing it back gives the same bytes.
  Otherwise the old file is first kept as `config/backup/<UC>_<yyyyMMdd_HHmmss>.json` (If-None-Match), then replaced
  only if it is still the version read (If-Match): a change by someone else in between is refused, and a cloud file
  that isn't valid JSON is never replaced.
- **The defect list on the panel** (added later on 22 Oct, as the user's prototype had it) - the defect cards are the use
  case's Manage classes list, not a copy: each card has a colour picker, its name, its code (fixed once saved; a new
  defect's code is made from its name, Manage classes' pattern) with how many boxes use it, ✕ and "What it looks like",
  and **＋ Add a defect** adds one in the first palette colour not taken yet. ✕ on a defect that boxes use switches it off
  (it must stay under the same code, the pop-up's rule); any other is taken off the list with its description. One step
  of Undo. Switched-off defects aren't shown; they are switched back on in Manage classes. On Save the agent form sends a
  changed list (`aiTrain.readClasses`, "" when unchanged) with the settings to CheckTrainingSettings, then to
  `SaveClasses` (one transaction, as the pop-up), then keeps the row; `aiTrain.classesSaved` makes the saved list the
  panel's and moves the new defects' descriptions in with the others (a new defect keeps its description on itself
  until then, as its code can still change). If SaveClasses refuses, nothing is saved.
- **New use cases, box sizes, one row per use case** (later on 22 Oct, the user's choices after a prototype) - the Use
  case list ends with **＋ New use case…**: a code (up to 10 letters, digits, _ and -, kept in capitals as it names the
  cloud folders, not one Manage classes has), then the panel starts from GetTrainingSettings' `newStart` (a starter prompt
  for any subject, a tile question, the photo filter off, `plantCheck` false, PADDY's box sizes) and asks for its
  defects; the panel says where its photos go (`raw/<UC>/<batch>/`). The agent form flags it for the check
  (`newUseCase`: refused when Manage classes already has the code, or with no defect), SaveClasses creates its list,
  and SaveTrainingSettings creates its cloud file (`NewConfig`: PADDY's key order, `max_width` 3664 fixed, box sizes,
  then `plant_check` false). The row JSON gained `boxMin`, `boxMax` (the job's `box_min`/`box_max`, 1-1000, smaller <
  larger; shown in the Labelling tab's folded **Advanced settings**, with pixels for a 640 px tile; a cloud file
  without them reads as the job's 25 / 450, settings without them as PADDY's 20 / 650) and `plantCheck` (hidden: the
  file's `plant_check`, written only when false or already there). "What GPT gets for each photo" is folded behind a
  preview link and shows the crop wording with the green check, the general one without (GetTrainingSettings'
  `checkTextCrop` / `checkText`). In Tile Labelling a `NO_PLANTS` tile now reads **Nothing to check** in every use case
  (the status code is unchanged), as do the Export tab's texts. **One Training data row per use case:** GetTrainingSettings lists, per use case, the agent rows
  (`AGENTIC_AI_DETL`, SRC_TYPE TRAIN, any agent of the company) whose settings name it (`rows`); a new row can't pick a
  use case another row keeps (the agent form passes this row's key as the data's `currentRow`, and for the check as
  `row`), opens ＋ New use case when every use case has its row, and CheckTrainingSettings refuses a second row
  ("<UC> already has a Training data row (Running No. …, line …). Change that one instead"). After the row is saved the
  panel locks its use case (`aiTrain.rowSaved`).
- **History and Roll back** (added 23 Oct 2026; the user chose the last 5 versions) - every save that changes the cloud
  file also writes `"saved": {by (user id), site (@@SERVERNAME/DB_NAME()), at (UTC, "...Z")}` right after `about`
  (`StampSaved`, after the compare, so a save that changes nothing still writes nothing; the jobs don't read it and the
  prompt fingerprint doesn't cover it). A backup is a byte copy of the file it replaced, so it keeps that file's note.
  GetTrainingSettings gives each use case with a cloud file `history` (`SettingsHistory`, newest first, at most 5): the
  live file, then the newest backups `<UC>_<yyyyMMdd_HHmmss>[_<6 hex>].json` (in one second the one with the extra part
  came second; read 8 at a time, one more than shown, to tell what the oldest one shown changed), each `{file, current,
  atText, by, site, changes [], form}`. Who: the file's own note, unless it is the very note of the version before it
  (a MecWise without History saving keeps the old note), then not recorded. When: that note; else the cloud's time for the live file; else the
  name of the backup made when it replaced the version before it; else "before <its own backup's time>". `changes`
  (`SettingsChanges`, both versions read with FormFromCloud and today's Manage classes): photo filter switched on/off,
  question changed, N leave-out lines added/removed/reordered; GPT draws first boxes switched; a defect added to / taken
  out of what GPT looks for, description changed, defects listed in a different order, name or colour changed in Manage
  classes; Instructions for GPT: N lines added/removed/changed (beside the longest run of lines both share); the tile
  question changed; box sizes a/b → c/d; green check switched; other keys not shown on the panel; else "Only the note at
  the top of the file changed" or "No setting changed". `form` (`RollBackForm`; null on the live file and on a file
  that isn't valid JSON) = FormFromCloud without format, useCase, photosPerRun, epochs and modelInUse. The panel's cloud
  line has a **History** link: the list (Live now first, "who: not recorded" for files saved before 23 Oct, the file
  name on hover) with **Roll back to this** on every older version (off when read-only). It puts that version's settings
  into the form, with one step of Undo; the row keeps what the cloud file doesn't hold (a switched-off defect's
  description; the photo question and leave-out lines when that version had the filter off; photos per run, epochs,
  model in use), and the defect list stays as Manage classes has it. Save then makes it live as usual (backing up the
  file it replaces). The agent form reads GetTrainingSettings once per screen, so after a save the list says the new
  version shows the next time the settings are opened.
- **Tests** - a harness in the 22 Oct session's scratchpad (step1\settings_harness.ps1, the stand-in container via
  `_cloudRootForTests` holding a byte copy of the live config/PADDY.json) passed 33 checks, and a browser test of
  `aiTrain` with the real GetTrainingSettings answer passed 32; the panel's read() saved through SaveTrainingSettings
  passed 4 more (weeds' line after the other three, the leave-out line with the question). With the defect list: 50
  server checks (incl. SaveClasses' old rules unchanged, and a scratch use case ZZTEST from new defect to cloud file,
  removed afterwards) and 58 browser checks. With new use cases, the one-row rule and the two photo check wordings: 73
  server checks (scratch use case ZZNEW and a scratch agent row, removed afterwards; 77 with the panel's read() saved),
  80 browser checks, tests\js 135/135 (index.html?test=1), tests\tiling_job_offline_test.py 61/61 (no green check on a
  half-green photo, the green check unchanged, each wording where it belongs and equal to MecWise's copy). With History
  (23 Oct): 120 server checks (copies of the real config/PADDY.json and its 3 backups of 23 Oct, two saves through
  SaveTrainingSettings, a broken backup, a same-second backup, another use case's backup, a copied note, 20 kinds of
  change named) and
  98 browser checks (the list, Roll back and Undo, read-only, the note after a save, a use case with no cloud file).

## The Agent page (step 2 of the agent plan, added 22 Oct 2026)

New's **Agent** button opens the Agent page: this same form again, as a big popup (`OpenPopupScreenAsync`, title
"Labelling agent", width 1600, New not reloaded on close). The form knows it is the Agent page when its `SCRN_TYPE` is
Popup and its `CALLER_SCRN_ID` is its own SCRN_ID (both read by name: newer than the reference DLL). A form without the
Agent button works as before.

**Form fields (form TRN_LABEL_BLZ, the user's Form Builder)** - `BTN_AGENT` (OnClick `AgentClick`, on New);
`AGENT_USE_CASE` (Select, OnChange `AgentUseCaseChanged`) and `BTN_AI_SETTINGS` (OnClick `AiSettingsClick`) above the
tabs; a tab **Get photos ready** holding the Literal `LIT_PHOTOS`; the tabs "Export for training" and "Training runs"
renamed **Build training set** and **Train the model**.

**What shows where** - with `BTN_AGENT` on the form, New keeps the Import tab (and the button) only, and loads nothing
for the other tabs. The Agent page hides Import and shows Get photos ready (a note until step 3: upload to
`raw/<UC>/<batch>/`, run the jobs in the portal, bring the photos in with + New), Build training set and Train the
model, opening on the first of them. Its Use case box lists `GetAgentUseCases`; the tabs' own Use case boxes are hidden
and follow it, and it reopens on the last pick. "1. Dataset" goes over the Export note (the stylesheet's heading sits on
the hidden Use case box). Export & train uses the agent row's epochs (Advanced settings hidden; Image size 640).

**⚙ AI settings** - opens the picked use case's agent row in the same popup: `EpfScreen/AGENTIC_AI_DETL_BLZ` with
MODE=2, the row's KEYS / PARENT_KEYS / PARAM, the current query values carried over as the platform's `BuildUri` does
(`SCRN_TYPE`=Popup among them: without it the row would load as a main screen and its Return would leave the popup) and
`TRAINONLY=1`. The agent form then hides the boxes of its main area (`_B`) that hold DOC_TYPE, SRC_TYPE and SRC_NAME, so
only the Training data box shows; its values still save. Boxes are found through `ParentContainer`: the platform fills
`ParentFieldID` in for tab fields only (the agent form's `TrainContainerId` was moved to ParentContainer for the same
reason). Return comes back to the Agent page (the platform's history; it clears the popup's entries when it closes).

**Server** - `GetAgentUseCases(compCode)` -> `{ok, message, useCases [{useCase, compCode, docType, deptCode, runNo,
lineNo, name, epochs}]}`, needs `S` and the TRAIN_SETTINGS setup; the Training data rows' use cases in order, the first
row of each. Their `rows` (GetTrainingSettings) gained `epochs` (100 when the settings have none).

**Tests** - the harness passed 77 checks (GetAgentUseCases with a scratch row, and without rights; the Weeds checks now
follow PADDY's real Weeds switch, which was off on 22 Oct). Both client DLLs build and pass trimcheck; the members read
by name exist in the site's framework. Not yet run in a browser.

## Get photos ready (step 3 of the agent plan, started 23 Oct 2026)

The Agent page's first tab does what the user did in the Azure portal: start the filter run, check what it decided, start
the label run - for one batch at a time, from MecWise, as the approved prototype (98k6UYMVJoSS3Z5wVNVe8A) shows it.
Uploading photos stays in the portal: a batch shows up here once `raw/<UC>/<batch>/` has photos. User's choices (23 Oct):
build it like the prototype, plus a per-run **With GPT boxes | Tiles only** choice on the Label button.

**The tab** - left: the use case's batches with work left (a chip: Uploaded, Filtering, To check, Labelling, Ready);
middle: the batch's steps Uploaded → Filter → Your check → Label with a card per photo (thumbnail, big picture on
hover); right: the batch summary, the next button with its cost and time, a confirm box, live progress, and "Open Bring
into Labelling" once photos are labelled. **Your check:** "Left out" (GPT dropped; Put back) and "Kept" (Take out); the
ticked photos are this run's, at most the row's photos per run, spread evenly across the batch (Pick again). A use case
with the photo filter off has no Filter or Your check: Uploaded → Label. A batch leaves the tab when every photo to label
is labelled (its `_done.json`).

**Orders and the doorbell** (the training robot's pattern, TRAIN_JOB.md): MecWise writes
`orders/photos/<UC folder>_<batch>_<step>_<yyyyMMddHHmmss>.json`
`{format: "mecwise-photo-order/1", step: "filter"|"label", use_case, use_case_folder, batch, photos: [files] (label:
this run's photos), pre_label: "gpt"|"none" (label), by, site, at}` and puts its name on the storage queue
**`photo-orders`**. The event-triggered job **`photo-job`** (image tiling-job:7, `--orders`) takes every doorbell message
off the queue first, then runs the waiting orders oldest first, taking each under a lease (read + delete, as train_job).
While it works it keeps `orders/photos/status/<order file>` up to date: `{format: "mecwise-photo-status/1", job, order,
step, use_case, batch, state: "running"|"finished"|"failed", total, done, current, kept, dropped, cost_usd, message,
started, updated}`. An order still in `orders/photos/` = waiting for the job (it starts within about 30 seconds);
MecWise says so, and after 5 minutes offers to ring again. The portal's filter-job and tiling-job (Run now) stay as a
fallback and keep working as before.

**Your check, without moving files**: MecWise writes `filterimages/<UC>/<batch>/_review/check.json` `{format:
"mecwise-photo-check/1", put_back: [files GPT dropped that are to be labelled], taken_out: [files GPT kept that are
not], by, at}` (replaced with If-Match). The photos to label of a batch with a photo check = (the photos in
`filterimages/<UC>/<batch>/` + put_back) - taken_out; a put-back photo is read from `raw/`. Without a photo check: the
photos in `raw/`. Both label runs (the order's and Run now's) use this; `_done.json`'s `filter` block takes put_back /
taken_out from check.json (plus any photo uploaded to or deleted from filterimages/ by hand, as before).

**The cloud job, tiling_job/7** - the filter run also writes `_review/thumbs/<stem>.jpg` (at most 320 x 240) for every
photo, for the cards. A label order labels only its `photos` (each must be one to label and not labelled yet) with its
`pre_label` (Tiles only = "none": tiles, no GPT, no cost), and writes `_done.json` only once every photo to label has
its labels.json. A filter order checks the whole batch, as Run now does.

**Server (LABELLING_BLZ_PHOTOS.cs)** - `GetPhotoBatches(compCode, useCase)` (S; `readOnly` without I) -> the use case's
batches in raw/ with work left, newest first, each with its stage, counts, spent, `run` (an order still waiting - `late`
after 5 minutes - else its newest status; a running status silent for 30 minutes counts as stopped) and `items` (every
photo: GPT's decision and note - live from the notes while it filters -, put back, taken out, to label, labelled), plus
the settings (photo filter and GPT boxes as config/<UC>.json says, else the agent row; the row's photos per run) and the
estimates (from the last filtered and labelled batches). `GetPhotoThumbs` (8 a call: the filter's small picture, else the
label run's preview, else the raw photo) and `GetPhotoPicture` (the big picture, from raw/). `SavePhotoCheck` (I) writes
check.json (If-Match): a photo put back must be one the filter left out, none labelled yet, not both. `StartPhotoRun` (I)
writes the order and rings `photo-orders`; one run per batch at a time, and pressing again for an order the job hasn't
taken after 5 minutes rings again instead of making a second. The agent row's rows (TrainRows) now carry photosPerRun,
filterOn and gptBoxes.

**Client and JS** - LIT_PHOTOS is drawn by `trnLabel.photosMount / photosNote / photosIsMounted` (beside the Literal's
own content, as the other tabs); the BO polls every 10 seconds while a run waits or goes, and re-mounts. Thumbnails are
the Import tab's pictures (`tl-th-<id>`, big on hover); each thumbnail id's tag now names the BO that made it, so New and
the Agent popup each answer for their own pictures, and the popup never clears New's. When the popup closes, New's Import
tab reads the cloud again and opens the folder "Open Bring into Labelling" asked for. Azure setup: tools\PHOTO_JOB.md.

**Tests (23 Oct 2026)** - cloud job offline 77/77 (16 new: a filter order with its status and pictures, the check file,
label orders for part of a batch, tiles only, _done.json only when every photo is done, orders that can't be run, oldest
first, Run now honouring the check); server 41/41 (scratchpad testing23\photos_harness.ps1, a stand-in cloud); page
tests\js\photos.html 46/46 (one copies the site's short-named styles: its .up moved the Uploaded chip); tile editor 135/135; settings 77/77; trimcheck 0 missing.

**A message when a run finishes (the user's choice, 23 Oct 2026)** - the client keeps the runs it saw waiting or going
(each batch's `run.order`) in a list shared by its screens; on each look it asks `GetPhotoRunStatus(compCode, order)` (S;
`state` waiting | running | finished | failed | gone, step, done, total, kept, dropped, cost, the job's line) and says
each finished or stopped run once, as MecWise's toast: "PADDY / 2026-10-23b: 4 photos labelled ($1.08). They're waiting
in Bring into Labelling." / "...: filter finished: 4 kept, 0 left out. Your check is next." / "...: the label run stopped
(...). Open Get photos ready to try again." The Agent page looks every 10 seconds while a run goes; once it closes, New
looks every 15 seconds (at most two hours, only while New is open). First real runs, 23 Oct: filter of 4 photos started
41 s after the press and took 9 s ($0.0075); labelling them with GPT's boxes took 6 min 24 s ($1.08).

**Fixes from the 23 Oct test** - ⚙ AI settings (TRAINONLY) also hides the row's New and Delete (the agent client's
ApplyTrainOnly); the panel's hints for photos per run and Epochs say what uses them now; the tab leaves 72 px under itself
for MecWise's round chat button; every style name of the tab is tl-p-* (the site's own `.up` rule had moved the
Uploaded chip). Tests: server 48/48, panel 82/82, tab 46/46, editor 135/135, trimcheck 0 for both client DLLs.

**Cut photos into tiles, and runs without GPT's boxes (26 Oct 2026, the user's design after Test Plan 3)** - the agent
row's panel has two switches side by side, each about one thing: *GPT draws first boxes* (on: GPT's boxes, which cost
money, so a run takes the row's photos per run; off: people draw every box, free) and *Cut photos into tiles* (on: 640
px tiles; off: each photo whole, the row's `cut` = "whole", the cloud file's `cut`). "Label at most this many photos per
run" shows only while GPT draws boxes (the row keeps its number). Switching tiles off raises a largest box of 650 to
1000 (and back), as a big dent would be thrown away at 650 of a whole photo's side; the box size pixels follow the side
(1280 px whole, 640 px a tile). Get photos ready: GetPhotoBatches adds `cut` (from the cloud file, else the row); the
estimate for whole photos starts at $0.01 and 0.2 minutes a photo (one GPT look) until the use case's own runs say
otherwise. The run choice reads **With GPT boxes | No GPT boxes** (was "Tiles only"); with No GPT boxes a run takes
every photo to label at once (`photosLimit`: `maxPerRun`, 100), the last step is "Send to Labelling", the button "Send N
photos to Labelling", the confirm "Send N photos to Labelling? Each is cut into tiles (Each stays whole), with no GPT
boxes: people draw every box. No GPT cost, ...", and switching the choice picks the run's share again. The summary line
adds "· cut into tiles" / "· whole photos", and with GPT off says "GPT boxes off · all photos in one run". The finish
message for a run without GPT's boxes: "N photos sent to Labelling (no GPT boxes). They're waiting in Bring into
Labelling." (client), and StartPhotoRun's "The run is on its way: N photos to send to Labelling, no GPT boxes." Tests:
cloud job offline 85/85, server settings 120/120 + Get photos ready 52/52 (2 messages reworded) + cut 13/13 (scratchpad
build_cut\cut_harness.ps1), panel 106/106, tests\js\photos.html 54/54, tile editor 135/135, trimcheck 0 for both
client DLLs.

**The Agent page opens on New's use case (27 Oct 2026)** - AgentClick puts New's Import use case in MecWise's session
store (`TRN_LABEL_BLZ.agentUseCase`; the Agent page is its own copy of the class), and the Agent page's first fill of its
Use case box takes it (once, and only once its use cases are loaded) when that use case has a Training data row; then the
last pick (back from ⚙ AI settings), else the first. Before, it always opened on the first (CAR_DAMAGE) while New showed
PADDY.

**Fixes from the 26 Oct test (Test Plan 2: UT-5, UT-6, UT-7)** - *Bring into Labelling* (GetCloudFolders' ReadBatches)
now also lists the photos already labelled in a batch that isn't finished: no `_done.json` yet, so each photo folder
with a `labels.json` (the job writes it last) is read for its file, tiles and boxes; a photo still being labelled has
none and isn't listed. ImportCloudImage only ever read the photo's labels.json, so nothing else changed. Before, a
part-labelled batch's photos only showed once the whole batch was done, while Get photos ready and the run message
already said they were waiting there. *The count while a run goes*: the job reports a run's total only when its first
photo is done; the tab used to fill the gap with the batch's photos still to label ("photo 1 of 2" for a 1-photo run).
It now uses the whole batch for a filter run, the number of photos this window sent for a label run (StartPhotoRun's
`order`, kept per order), or no number ("Labelling the first photo"). The cost so far still shows from the first
finished photo, so a 1-photo run shows it only in the message. *The message after closing the Agent page at once* (fixed in
two goes): MecWise loads a screen's C# code once per screen (EpfScreen.LoadBOScreenClass: `AppDomain.Load(bytes)`, so
New and the Agent page each have their own copy of LABELLING_BLZ, statics included) but TRN_LABEL_BLZ.js once per page.
The watched runs and the folder Open Bring into Labelling asks for were statics, so New never saw what the Agent page
put there (UT-6 only passed because the Import tab opens on the newest batch anyway). They now live in MecWise's
session store, `Session.Items` (one SessionState per browser tab, shared by every screen; checked on the site's trimmed
MecWise.Blazor.Common.dll): `TRN_LABEL_BLZ.watchedRuns` (Dictionary<string, string[]>: order file -> [use case, batch])
and `TRN_LABEL_BLZ.openImport` (string[] {use case, batch}). Only framework types go in, so either copy of the class can
read them; the screen that takes a finished run off the list says its message, so it shows once. PhotosRunFromJs
watches the started order (its file name, as GetPhotoRunStatus takes it) as soon as the server answers; New, once the
Agent page closes, looks every 15 s, the first minute even with nothing listed (RunsWatchGrace). (A first version kept
them in TRN_LABEL_BLZ.js on window; the user preferred MecWise's own store, so the script is as before.) GetPhotoRunStatus also says "waiting", not "gone", for an
order made in the last 10 minutes that has neither its file nor a status yet (the job deletes the order a moment before
it writes the first status; "gone" dropped the run silently). Re-test on PADDY/2026-10-26 (26 Oct): UT-5 and UT-6 pass, UT-7 failed
again (the statics), fixed as above. Tests: server 52/52 (4 new: a part-labelled batch, a finished one unchanged,
stand-in labels.json files skipped, a young order is waiting), settings 120/120, tab 49/49 (3 on the count), editor 135/135,
trimcheck 0 for the client DLL (SessionState.Items is on the site).

**General names, and a few "?" guides (27 Oct 2026, the user's pick from a prototype)** - the agent row's panel (⚙ AI
settings) no longer says "photo": the sub-tabs are *Filter*, *Labelling* and *Training* (no "· used by ..."), the fields
*Filter before labelling*, *Filter question*, *Cut into tiles* and *Label at most this many per run*, the link *Preview
what GPT gets*, and the Use case box just *Use case*. A sentence that needs a word says "image" ("Next: upload ZZNEW's
images to raw/ZZNEW/<batch>/ in the cloud. The Filter and Label steps read them from there."), and the empty boxes'
examples are general ("e.g. blurry or dark images", "Name, e.g. Crack"). The guides under the fields are gone: a "?"
beside a field's name shows its guide (while the mouse is on it or it has the keyboard, and after a tap until a tap
elsewhere or Escape; one at a time, kept inside the panel, above the "?" when the screen has no room below it). Only the
fields whose name alone can't tell the cost or the effect have one: Filter question, GPT draws first boxes, Cut into
tiles, Box size (in Advanced settings) and Model in use. The line under What to label (it is the Manage classes list)
still shows. GPT's own wording (the filter's fixed part, the instructions) still says "photo": it is what GPT reads. The
messages that name the fields follow: History "Filter: ..." and "Cut into tiles: switched off (whole images)"; Save
"Write the filter question, or switch Filter before labelling off", "The filter question is too long ...", "The number
per run must be from 1 to 100", "Cut into tiles must be on or off"; on Get photos ready the summary "Filter on · ...", the
filter's confirm "... against your filter question" and the per-run note "(⚙ AI settings, Labelling tab)"; and the
client's "Open Get ready to try again." (the user renamed the Agent page's tab to "Get ready" in Form Builder). The cloud
job and the keys of the row and the cloud file are unchanged. Tests: server settings 120/120, cut 16/16 (3 new: the
renamed Save messages), Get photos ready 52/52; panel 120/120 (14 new: the names and the guides); tests\js\photos.html
54/54; tile editor 135/135; trimcheck 0 for the client DLL; the DLLs' string literals differ from the site's copies only
in these texts.

**The tabs' names in the texts (27 Oct 2026)** - in Form Builder the user named the Agent page's first tab *Prepare
batches* (was Get photos ready) and kept New's *Import from the cloud* (the Tab Field: Import from the cloud, Prepare
batches, Build training set, Train the model). The texts that name them follow: the client's "Open Prepare batches to
try again." and "They're waiting in Import from the cloud.", and on Prepare batches "N photos are labelled and waiting
in Import from the cloud (+ New).", the button "Open Import from the cloud" and the hint "Labelled photos show up in
Import from the cloud, on + New." (they said "Bring into Labelling" before). Tests: tests\js\photos.html 54/54 (one check
reads all three), tile editor 135/135, trimcheck 0; the client DLL's literals differ from the site's only in the two
messages.

## Which AIs draw first boxes (the 3-AI build, step 1, added 16 Nov 2026)

The user's plan, agreed with the boss after the tests on photos _0028 and _0006 (C:\cloud\imagev1\three_ai_test_0028):
several AIs label every tile on their own and a box gets a tier by how many AIs drew it (Likely / Maybe / Check), so
people know which first boxes to trust. A person still checks every tile and nothing is thrown away. The build has four
steps: 1 the AI settings (this section), 2 the cloud job asks the AIs, 3 Tile Labelling shows the tiers with a tick-box
filter, 4 a test on one photo. Prototype: X9LBFRcLqRSE8XqHiDyeUN (After design, version 1794812507-92e9).

**The setting** - the agent row's TRAIN_SETTINGS and the cloud file both gain `ais`: `[{model, zoom}]` in order, each
model once, at most 5. `model` is an id MecWise offers (below); `zoom` true = the AI sees each tile (or a whole image) in
4 pieces shown twice as big. A row or file without `ais` means GPT alone without zoom: labelling as before. The cloud
job ignores the key until step 2.

| id | Name on the panel | Cost of a tile: once / zoomed (US$, from the tests' bills) | ＋ Add an AI ticks zoom |
|---|---|---|---|
| `gpt` | GPT (Azure) (the job's own deployment) | 0.0067 / 0.0257 | no |
| `google/gemini-4-argon` | Gemini 4 Argon (OpenRouter) | 0.0052 / 0.0212 (x2 from 1 Dec 2026, Google's new price) | yes |
| `qwen/qwen3.8-flash` | Qwen 3.8 Flash (OpenRouter) | 0.0009 (estimate) / 0.0036 | yes |
| `qwen/qwen4-max` | Qwen 4 Max (OpenRouter) - added 11 Dec 2026, tiling_job/12 | 0.0028 (estimate) / 0.0112 | yes |
| `anthropic/claude-sonnet-5.5` | Claude Sonnet 5.5 (OpenRouter) | 0.0061 (estimate) / 0.0245 | yes |

The user's rollout (16 Nov 2026): **＋ New use case** starts with GPT (no zoom), Gemini and Qwen (zoom); **PADDY** is
switched to those three when step 2 is live (its row and file have no `ais` until then); **CAR_DAMAGE** stays GPT alone
until it is tested with car photos. Each use case keeps its own list and ticks.

**Server (LABELLING_BLZ_CLOUD.cs, region "Use case settings")** - `AiModels` (the table above), `AisOf` (a clean list;
none = GPT alone), `AisTrouble`, `AiModelsJson`. GetTrainingSettings adds `aiModels [{id, name, short, tile, zoom,
zoomByDefault}]` with today's costs, `newStart.ais` = the three, and `start.ais` from the cloud file. CheckTrainingSettings
refuses: a list that isn't one, an empty list ("Pick at least one AI to draw first boxes, or switch AIs draw first boxes
off"), more than 5, an AI without a model, one MecWise doesn't offer ("\"x-ai/grok-4.7\" is not an AI MecWise can ask for
boxes"), the same AI twice, a zoom that isn't true/false. SaveTrainingSettings (ApplyForm) writes `ais` only when it isn't
GPT alone, or when the file already has the key (as `cut` and `plant_check`), so a use case that keeps GPT alone keeps its
file byte for byte. History names the changes: "Gemini 4 Argon: added to the AIs that draw boxes (zoom)", "...: taken out
of the AIs that draw boxes", "GPT: zoom switched on/off", "AIs listed in a different order"; Roll back carries `ais`.
Renamed with the switch: "AIs draw first boxes: switched on/off", "added to / taken out of what the AIs look for",
"Instructions for the AIs: ...", and the Save messages "Write the instructions for the AIs, or switch AIs draw first boxes
off", "Describe at least one defect, or switch AIs draw first boxes off: the AIs only look for the defects that are
described", "The instructions for the AIs are too long ...".

**Panel (AGENTIC_AI_DETL_BLZ.js, aiTrain, Labelling tab)** - "GPT draws first boxes" is now **AIs draw first boxes** (the
row key is still `gptBoxes`). While it is on, **Which AIs draw boxes** shows under the two switches: a grid with the headings
once (#, Model, Zoom with a "?"), one line per AI (its number, a dropdown of the AIs - those other lines use are greyed - and
a Zoom tick), ✕ (not on the last line), **＋ Add an AI** (the first AI not in the list, zoom as the table says; greyed when
every AI is in), and the cost: "About $1.32 a photo of 42 tiles." (a photo as PADDY's, 3,664 px wide) or "About $0.03 an
image." for images kept whole. A model the row names that MecWise no longer offers stays, marked "(MecWise doesn't offer it
any more)", and Save refuses it. An older Labelling module (no aiModels) shows GPT only. The "?" guides: Which AIs draw
boxes "Each AI labels every tile on its own. In Tile Labelling, a box several AIs drew is marked Likely or Maybe, and a box
only one AI drew is marked Check."; Zoom "Ticked: this AI looks at each tile in 4 pieces, shown twice as big, so it spots
small defects more easily. It costs about 4 times as much, and it helps some AIs more than others. Each use case keeps its
own ticks." (image for whole images). Also renamed: **Instructions for the AIs** ("Every AI gets these. MecWise adjusts the
small technical parts for each AI itself."), "Box size the AIs may draw", the defect box's "Describe it, or the AIs won't
look for it.", the warnings ("...the AIs now look for 3", "...so the AIs have nothing to look for"), and Advanced settings
says "Each AI draws at most 10 boxes on a tile." (the user's fixed limit, not a setting). The Filter tab still says GPT: the
filter is GPT's.

**Tests (16 Nov 2026, session scratchpad step1_ais\)** - settings_ais_harness.ps1 38/38 (the BO outside IIS, the real
database read only, a stand-in cloud from byte copies of the live PADDY.json and CAR_DAMAGE.json: the costs, the starts, 13
Save checks, PADDY saved as it is changes nothing byte for byte, the three AIs written with every other key in place, History
for adding, zoom, order, swapping and taking out, Roll back, CAR_DAMAGE unchanged, no right no save); check_panel_ais.js
36/36 in Edge with the real GetTrainingSettings answer and rows (adding up to four, greyed choices, ✕, zoom and the cost,
read(), whole images, switched off and on, read only, an older module, an AI no longer offered, ＋ New use case starts with
the three, no page errors). Its harness hook avoids cmdlets (New-Object, Test-Path) inside AssemblyResolve: a cmdlet that
loads an assembly there calls the hook again until the stack overflows.

## Several AIs in the cloud job (the 3-AI build, step 2, tiling_job/10, added 16 Nov 2026)

The label run asks the AIs a use case's `ais` names (step 1). GPT alone without zoom - no `ais`, or just that - goes
the old way (`label_import.prelabel`), byte for byte; anything else goes through `label_import.prelabel_ais`, set up by
`tiling_job.ai_setup`. The helpers are in label_common ("several AIs"); `AI_MODELS` there must list the same ids, in the
same order, as LABELLING_BLZ_CLOUD.cs `AiModels` (the offline test compares them).

- **Asking.** Every AI looks at every plant tile on its own: once at the whole tile, or zoomed - the tile's 4 corners,
  each 55% of its width and height (352 of 640 px, at 0 and 288), enlarged to 768 px on the longer side (a whole image
  keeps its shape). GPT gets the tile (or piece) with its blue grid, as always; the OpenRouter AIs get the tile's own JPEG
  (a piece at quality 92), `json_schema` strict with `provider.require_parameters`, reasoning low for Gemini and Qwen,
  4 tries on busy answers. The job asks 32 at a time (`--ai-workers`; GPT alone keeps `--workers` 8).
- **Wording** (`lc.ai_wording`, "MecWise adjusts the small technical parts for each AI itself"): GPT gets the instructions
  as they are. The others: "Report AT MOST n findings, and" becomes "Report every finding you can clearly see - there is
  no set number - and"; the POSITIONS line becomes their own box format (Gemini `box_2d` [ymin, xmin, ymax, xmax], the
  others [x1, y1, x2, y2], both 0-1000; the grid line's "tightly around ..." kept), or is added at the end when there is
  none. Zoomed, every number after the heading of the BOX SIZE line grows x1.82 (at most 1000) and it starts "this image
  is a zoomed-in close-up, so" (PADDY: 30 to 60 -> 55 to 109, 100 to 500 -> 182 to 909); without a BOX SIZE line a short
  ZOOM note is added. Without the green check every AI also gets the empty-tile line and `nothing_to_check`. These are
  the wordings the 16 Nov tests used.
- **Each AI's boxes on a tile:** answers mapped back from the pieces onto the tile, the same AI's boxes from overlapping
  pieces made one (same name and IoU >= 0.5, or 70% of the smaller inside), the use case's classes and box limits only,
  at most 10 (the most confident first).
- **Boxes on the same spot** (`lc.spots`, as the tests decided): biggest first, a box joins the spot it overlaps most
  (IoU >= 0.3) that has no box of its AI yet; a spot's box is the average; its name the one most of its AIs gave (a tie
  goes to the AI earlier in the list); `agree` = how many gave that name. Sorted top to bottom.
- **labels.json** (still `mecwise-tiles/1`; MecWise's Import reads `cls` and `box` and leaves the rest): with several AIs
  a box is `{cls, box (1 decimal), agree, of (how many AIs were asked), ais: [{model, cls}] (who drew it and what each
  called it)}` - from tiling_job/11 (23 Nov 2026) `ais: [{model, cls, box}]`, each AI with the box it drew itself (1
  decimal; see "Compare AIs"); one AI's boxes stay `{cls, box}`. `pre_label` keeps mode `gpt`; `model` = e.g. `gpt-5.6-sol +
  gemini-4-argon:zoom + qwen3.8-flash:zoom` (100 characters at most: MecWise keeps it in TRN_LABEL.AI_MODEL);
  `cost_usd` = the AIs' costs added up (GPT from its tokens, the others as OpenRouter bills them); `failed_tiles` = tiles
  any AI failed on; and `ais: [{model, zoom, tokens_in, tokens_out, cost_usd, failed_tiles}]`. A tile an AI failed on has
  `ai_failed` true and `ai_failed_models`; the other AIs' boxes still count, out of every AI.
- **Keys.** GPT's as before (only needed when GPT is in the list); OpenRouter's from `OPENROUTER_API_KEY` (the jobs'
  secret openrouter-key, PHOTO_JOB.md "Version 10"). A run that needs it and has none stops before asking anyone, naming
  the key and the AIs; an AI id the job doesn't know stops the run too (MecWise offers it, so the job must be updated).
- **Tests (16 Nov 2026).** tests\tiling_job_offline_test.py 111/111 (26 new: the AI list, every wording, the pieces on a
  640 px tile and on a whole image, a piece's box back on the tile, the limit of 10, spots and ties, MecWise's ids = the
  job's; a whole run with GPT, Gemini and Qwen faked - the fakes know each piece by its bytes - giving the boxes in the
  right places with who drew them, Qwen failing on one tile, each AI's cost, no key stops the run, GPT alone zoomed gives
  plain boxes; the 85 old checks unchanged, so GPT alone labels as before). Run with two PADDY photos (_0006, _0028)
  copied to a scratch folder: C:\cloud\imagev1\test1 is empty now. A real check of `ai_setup` + `prelabel_ais` on the 3
  busiest tiles of _0028 with the real GPT, Gemini and Qwen: no failures, $0.09 (about 3 cents a tile, $1.30 a photo),
  64 s with 12 at a time. Package: C:\cloud\tiling-job-10.zip (same files as tiling-job.zip, version 9, which stays as
  the backup).

## Tile Labelling with several AIs (the 3-AI build, step 3, added 16 Nov 2026)

**The AIs' note on a box** - `TRN_LABEL_BOX.RSRV_CHAR_1` (NVARCHAR(100), a spare column empty in all 2,188 boxes; the
user's pick, so no database change): `<agree>/<of> <ai>[=<class>],...` - how many AIs gave the box's name, how many were
asked, and who drew it (an AI = its model id's last part: gpt, gemini-4-argon, qwen3.8-flash, claude-sonnet-5.5), with
what each called it when that differs from the box's name. E.g. `3/3 gpt,gemini-4-argon,qwen3.8-flash`,
`1/3 gpt,gemini-4-argon=brown_spot`. Only boxes several AIs labelled have one (NULL otherwise). The server checks it
against `AiNotePattern` (`CleanAiNote`: of >= 2, 1 <= agree <= of, at most 100 characters; anything else is no note).
- **Import** (ImportCloudImage, `AiNoteOf`): from a labels.json box's `agree`, `of` and `ais` (tiling_job/10); too long,
  first without the differing names, then with fewer AIs from the end.
- **GetLabelling** sends each box's `ai` ("" without) and the header's `aiModel` (TRN_LABEL.AI_MODEL, e.g. `gpt-5.6-sol +
  gemini-4-argon:zoom + qwen3.8-flash:zoom`: the photo's AIs in order).
- **SaveTiles** keeps an AI box's note (AI or AI_EDIT) as sent - the screen sends it back as it came - and never stores one
  on a person's box or a note that doesn't read right; the note is part of "unchanged" (`StoredBox.Key`).

**The screen (TRN_LABEL_BLZ.js)** - on a photo with at least one note (`m.tiered`), the user's design from the prototype:
- under "Boxes in this tile (n)", a "?" ("Likely = every AI drew the box and gave it the same name. Maybe = more than one
  AI did. Check = only one did. Click a box to see which AIs drew it.") and **Show [x] Likely [x] Maybe [x] Check**: an
  unticked group's boxes leave the tile and the list (they are still kept and saved; a picked one is let go); the ticks
  stay as set from tile to tile (and on a redraw of the same photo); "Nothing is ticked, so no AI boxes are shown." when
  all are off; view only can filter too. **Replaced on 17 Nov 2026 by the Use ticks per tile** (below): hidden boxes were
  still trained.
- the list in groups - Likely, Maybe, Check (a coloured chip and the count; "None on this tile." when empty), then
  **Drawn by you** (or "Other boxes" when an AI box has no note) - each row as before (colour, class, AI / AI, edited /
  you, ×). Likely = agree = of, Maybe = agree >= 2, Check = 1. An AI box keeps its group when it is moved or renamed
  (rows never jump).
- on the tile, an AI box's tag reads its name and `agree/of` in its group's colour (e.g. "Mosaic 3/3"); a person's box
  as before.
- a picked box with a note shows two lines under its row: which AIs drew it, in the photo's order ("GPT ✓ · Gemini – ·
  Qwen ✓", "Gemini: Brown Spot" when it called it something else) and why (the prototype's wording: "All 3 drew it and
  call it Mosaic." / "2 of 3 call it Yellowing. Gemini didn't draw it." / "Only Gemini drew it." / "They name it
  differently: GPT says Mosaic, Gemini says Pest damage."; for a box a person changed: "2 of 3 AIs agreed on its name.
  You have changed it since.").
- **Clicking a box's row** (beside its controls) now picks the box, as the prototype does: the row-click code in onClick
  was never reached (a row has no data-act), so before 16 Nov a box could only be picked on the tile.
- A photo without notes (GPT alone, or older photos) looks exactly as before: no ticks, no "?", no groups, "· AI" tags.

**Tests (16 Nov 2026, session scratchpad step3_screen\)** - tests\js\index.html 135/135 (unchanged: a GPT-only photo);
tiers.html 23/23 in Edge (the module's own test photo turned into a 3-AI one: ticks, groups and counts, the "2/3" tags,
who and why for each kind of box, unticking hides and lets go, nothing ticked, ticks kept on the next tile, a renamed box
keeps its group and says AI, edited, a drawn box goes under Drawn by you, the notes go back on save exactly as they came
and none for a person's box, Ctrl+Z keeps the notes, view only filters, a plain photo unchanged); import_save_harness.ps1
15/15 (the real database: one scratch ZZAIS photo imported from a stand-in cloud folder - its notes, the shortened one,
GetLabelling, SaveTiles keeping / dropping notes, unchanged twice - then removed again with ZZAIS's classes; it used
running number 2611000001); settings_ais_harness.ps1 38/38 again.

## Prepare batches with several AIs (the 3-AI build, after the first real run, 16 Nov 2026)

The first 3-AI run (step 4, the user's "can you do the test for me"): PADDY switched to GPT + Gemini 4 Argon (zoom) + Qwen
3.8 Flash (zoom) in ⚙ AI settings and saved (old file kept as config/backup/PADDY_20261116_173413.json); one photo of
PADDY/2026-10-29 (2026-10-05_16-51-30.JPG) labelled through Prepare batches: $1.29 (GPT $0.25, Gemini $0.88, Qwen $0.15),
about 4 minutes from the press, no AI failed; 82 boxes (6 Maybe, 76 Check); imported as 2611000002, the screen showing the
ticks, groups and "2/3" tags (look only; no box changed). Its confirm box still said "GPT draws first boxes. About $0.23,
about 2 minutes", so (the user's "fix it please"):
- **Estimate** (LABELLING_BLZ_PHOTOS.cs `PhotoEstimate`): when the use case's `ais` aren't GPT alone, a photo's cost is
  each AI's cost of a tile seen once / zoomed (`AiTileCost`, the panel's price table, Gemini x2 from 1 Dec 2026) times the
  photo's tiles (the newest finished batch's tiles per photo, else 42; 1 for whole photos), and its minutes its AI calls
  (a zoomed AI 4 a tile) x 20 s / 32 at a time - PADDY's three: $1.32 and 3.94 minutes a photo (the tab adds a minute for
  the start). GPT alone keeps the last finished batch's cost, as before. GetPhotoBatches also sends `ais`: the AIs' names.
- **Words**: With AI boxes | No AI boxes; "Filter on · AI boxes on · 20 photos a run"; the confirm box names the AIs ("Label
  1 photo? Each is cut into tiles and GPT, Gemini 4 Argon and Qwen 3.8 Flash draw first boxes. About $1.32, about 5
  minutes."; GPT alone: "GPT draws first boxes"); "No AI cost", "(no AI boxes, so no cost)", "with no AI boxes: people draw
  every box"; the server's "Pick With AI boxes or No AI boxes." and "The label run is on its way: 1 photo with the AIs'
  boxes" / "... no AI boxes". The photo filter's words stay GPT's (the filter is GPT's). Not changed: the client BO's
  finish toast for a run without boxes ("sent to Labelling (no GPT boxes)"), as that needs the client DLL.
- **Tests**: tests\js\photos.html 56/56 (the wording checks updated, 2 new for several AIs), index.html 135/135, the 3-AI
  screen checks 23/23; a server check against a stand-in cloud (scratchpad step5_photos\estimate_harness.ps1): PADDY with
  the three AIs $1.323 / 3.94 min, GPT alone $0.25 / 1 min.

## The Use ticks per tile: what you see is what gets trained (added 17 Nov 2026)

**Why.** The Show ticks of step 3 only hid boxes: a hidden group's boxes were still saved, and the export takes every box
on a Done tile - so a labeller who unticked Check, saw a clean tile and ticked Done, trained on boxes they never looked at
(the user: "wow thats a big issue"). No harm had been done: the only 3-AI photo (2611000002) had no Done tile. Designs
tried with the user as clickable mocks (VFfTqctcC3bQ7uf8Fe4sY5): v1 = ✓ / ✕ on every AI box, Keep all / Delete all, a
locked Done ("too cluster with information"); v2 = the user's own idea - hiding a group leaves it out, ticking it again
brings it back - with the ticks following the labeller; v3, built = the same with **ticks per tile** (the user asked;
nothing hidden carries over, so a tile's result depends only on what was done on that tile).

**The rule.**
- "Show" is now **Use [x] Likely [x] Maybe [x] Check**, and every tile of a photo several AIs labelled has its own ticks
  (`tile.use`), all ticked at first. A change touches the open tile only, is saved with it, and Ctrl+Z undoes it.
- Unticking a group leaves that tile's AI boxes of the group **out of training**: they are not drawn, not listed and not
  counted, but kept - ticking the group again brings them back.
- Only a box straight from the AIs (SRC AI, with the AIs' note) can be left out. A box a person drew, moved or renamed is
  always used; when its group is unticked it is listed under **Drawn or changed by you**.
- One short line under the ticks, only when an unticked group has AI boxes on the tile: "Check boxes on this tile are
  left out of training." (all three: "Likely, Maybe and Check boxes ...").
- Done counts the boxes in use: a tile with none in use is "Done · no objects" (it goes into training as background).
- The counts follow the boxes in use: "Boxes in this tile (n)", the numbers on the photo's tiles, the class list's
  counts, the Tiles table's Boxes and Labels, the header's "Tiles done · boxes".
- View only shows each tile's ticks but can't change them. A photo without notes looks as before (no ticks).
- The photo list's **Boxes** column follows too (the user's "sure", 17 Nov): sql\label-browse-view.sql's box count skips
  OUT boxes (`WHERE ISNULL(RSRV_CHAR_2, N'') <> N'OUT'`). Run on the PC test database 17 Nov (all 46 photos' numbers
  unchanged, as nothing was left out yet; inside a rolled-back transaction, 2 boxes of 2611000002 marked OUT made its
  list show 80 instead of 82). **The script must be run on every other server with this release.**

**Storage.** `TRN_LABEL_BOX.RSRV_CHAR_2` = `OUT` on a left-out box (a spare column, empty in all 2,270 boxes; nothing
in the module used it; no database change). The ticks themselves are not stored: on opening, a tile's group is unticked
when one of its AI boxes is marked OUT (the screen leaves out a whole group at a time, so the marks always agree).
- **GetLabelling** sends `out: true` per left-out box (`IsOut`); the screen honours it only on an AI box with a note.
- **SaveTiles** takes `out` per box and stores OUT only for SRC AI with a valid note (never for AI_EDIT, PERSON or a box
  without a note); the mark is part of "unchanged" (`StoredBox.Key`); the tile's status settles on the boxes in use.
- **CountBoxes** (the photo's progress), **CountForExport** (the Export tab's boxes per class) and **PackPhoto** (the
  export zip) skip OUT boxes (`InUseSql`, `IsOut`). **UsedCounts** (Manage classes' Used, and which classes an export
  keeps) still counts them, so a class can't be deleted while left-out boxes have it.

**Tests (17 Nov 2026, session scratchpad build_use\).** use.html 32/32 in Edge (replaces step 3's tiers.html: Use ticks,
groups, tags, who drew a box; unticking leaves out, lets a picked box go, shows the line, the counts and header follow;
nothing ticked; Ctrl+Z; the next tile's own ticks; the save sends out per box with the notes; back on the tile its ticks
as left; a renamed box stays under Drawn or changed by you; a drawn box counts; Done with none in use = no objects and
back; the server's marks give the ticks on opening (a mark on a person's box ignored); view only can't change; a plain
photo unchanged); tests\js\index.html 135/135 and photos.html 56/56 (tests\js\fakebo.js now keeps `out` and counts like
the server); out_harness.ps1 18/18 (the real database, one scratch ZZAIS photo from a stand-in cloud: marks stored only
on AI boxes with a note, unchanged twice, sent back, never on a moved or person's box, Done with all out = NO_OBJECTS and
photo DONE with the boxes kept, the Export tab and ExportPhoto count only the boxes in use, Manage classes still counts a
left-out box; then removed again - the three runs used running numbers 2611000003 to 2611000005).

## Compare AIs (added 23 Nov 2026)

**Why.** Tile Labelling showed how many AIs agreed on a box (Likely / Maybe / Check, the "2/3" tag, who drew it), but not
where each AI drew. The user's ask (23 Nov): a button that shows 3 pictures - how each AI found the defects and how they
agree. Designed with the user on a clickable copy of the screen with the real photo _0006 and the AIs' real 16 Nov
answers (https://claude.ai/artifact/1bdWBEqiW6X7GLFmCmyfJn, v1-v3). The user's picks: each AI's OWN boxes (not the merged
one), the open tile only, colours by agreement; then Prev / Next in the popup, zoom all three together, and a click on a
box goes to it on the tile (over "a click keeps it lit").

**The screen (TRN_LABEL_BLZ.js).**
- **Compare AIs** in the tile bar, before the zoom buttons, only on a photo several AIs labelled (`m.tiered`).
- The popup "How each AI saw tile N · row r, col c": - 100% + Fit, ‹ Prev, Next › and ✕ in its top bar; a key (green All
  3 agree, amber 2 agree, red Only this AI) and a hint; one picture per AI in the photo's order (TRN_LABEL.AI_MODEL), each
  headed by its name, how it looked ("looked at the whole tile" / "looked at 4 close-ups", from `:zoom`) and its box
  count, showing the tile with only that AI's own boxes; under them a line about the spot pointed at, and a foot note
  ("The mouse wheel zooms all three pictures together. These are the boxes each AI drew when the photo was labelled;
  your changes on the tile don't change them.").
- **Colours**: an AI's box is green when every AI asked drew that spot with the same name, amber when 2 did, red when no
  other AI agrees with it (missed it or named it differently); its tag gives the name and "n/of" in words too.
- **Pointing** at a box (or giving it the keyboard) lights its spot in every picture, the others fade; an AI that didn't
  find it gets a dashed white "not found" outline there; the line: "All 3 AIs found this spot and call it X." / "GPT and
  Gemini call it X. Qwen didn't find it." / "Only Qwen found this spot. It calls it X." (each name when they differ),
  then "On the tile: [Likely / Maybe / Check] name · n of 3" ("· changed by you" for an AI_EDIT box), "On the tile: you
  deleted it." or "On the tile: left out, because Check is unticked.".
- **A click on a box** closes the popup and picks that box on the tile (the tile back to Fit first), ready to fix or
  delete; a deleted or left-out box can't be gone to (the line says why).
- **Zoom**: the mouse wheel over a picture zooms all three at that spot (100-400%, as the tile); at Fit, rolling down
  scrolls as usual; holding the wheel down and dragging moves all three; lines and tags keep their size.
- **Prev / Next** move the SCREEN to the neighbouring tile (its own Prev / Next: Nothing to check tiles skipped, the tile
  left is saved as always) and the popup follows, so closing it leaves the labeller on the tile last looked at; off at the
  ends; every tile opens at Fit; while the next tile loads, the pictures on show fade and keep their own title.
- Esc, ✕ or a click outside closes it; the tile's keys rest while it is open (the popup is `m.modal`, like Manage
  classes); no keys for moving between tiles (the user had those taken out on 2 Oct). Nothing in the popup changes the tile.
- Messages: "This photo was labelled before each AI's own boxes were kept, so there is nothing to compare." (Prev / Next
  still work), "The AIs didn't look at this tile: it was set aside as Nothing to check.", "This tile had too many AI boxes
  to keep each AI's own."
- Each box keeps the `spot` GetLabelling sends (mount, and copyBoxes for undo) and sends it back with a save (payloadOf).

**Data.**
- **Cloud job** tiling_job/11 (`label_common.spots`): each AI in a box's `ais` keeps its own box (1 decimal); nothing
  else changes. Package C:\cloud\tiling-job-11.zip (version 10's files, the 3 job files changed); deploy: PHOTO_JOB.md
  "Version 11". Old and new jobs and old and new MecWise files mix safely.
- **Import** (ImportCloudImage: ReadLabels / WritePhoto), for a labels.json of tiling_job/11 or later with at least 2 AIs
  in `pre_label.ais`:
  - `TRN_LABEL_DETL.FORM_TEXT` (a spare column, empty in all 1,850 tiles; nothing used it) on every tile the AIs looked
    at (TO_DO): `{"v":1,"ais":["gpt","gemini-4-argon","qwen3.8-flash"],"cls":[code...],"failed":[ai...],
    "spots":[[spot,[ai,cls,x1,y1,x2,y2]...]...]}` - ai and cls are places in the two lists, failed the AIs that didn't
    answer for the tile (`ai_failed_models`), boxes whole numbers on the tile's 0-1000 scale; `{"v":1,"cut":true}` when
    it would be longer than 2000 characters (about 40 AI boxes fit). Written once; no save touches it.
  - `TRN_LABEL_BOX.RSRV_CHAR_3` (a spare column, empty in all 2,270 boxes; nothing used it) on each box with the AIs'
    note whose AIs' own boxes were read: its spot number, its place among the tile's boxes (1, 2 ...).
  - Older photos (tiling_job/10 and before), GPT alone and Nothing to check tiles keep nothing.
- **GetLabelling** sends each box's `spot` ("" without; only a box with a note has one).
- **SaveTiles** keeps a box's `spot` with its note (AI or AI_EDIT: moved or renamed, it stays); never on a person's box
  or a spot that doesn't read right (`SpotPattern`, 1-999); part of "unchanged" (`StoredBox.Key`).
- **GetAiViews(compCode, docType, deptCode, runNo, tileNo)** (needs `S`): `{ok, no, of (the AIs asked), failed [ai],
  spots [{spot, cls, box (fractions), agree, ais [{model, cls, box (fractions)}]}], message}` from the tile's FORM_TEXT. A
  spot's name is the one most of its AIs gave (a tie to the AI earlier in the list), agree how many gave it, its box their
  average - as the cloud job decided them. ok false with a message for a tile with nothing kept, a cut one, or a tile the
  photo doesn't have.
- **Client BO** `GetAiViewsFromJs(tileNo)` -> server GetAiViews. No new .NET calls (checked against the site's DLL: 390
  member references before and after), so the trimmed site framework is fine.
- No database change: two spare columns, no view or setup script.

**Tests (23 Nov 2026, session scratchpad ai_compare\build\).** tests\tiling_job_offline_test.py 113/113 (2 new: each AI's
own box in its spot; a faked 3-AI run's boxes carry each AI's own box where it drew it); tests\js\index.html 135/135; the
17 Nov 3-AI page use.html 32/32; compare.html 44/44 (the real JS on photo _0006 with the AIs' real 16 Nov boxes, through
tests\js\fakebo.js - which now answers GetAiViewsFromJs from `window.AI_VIEWS`: the button; 3 pictures in order with their
counts and colours; pointing lights the spot, "not found", the line; zoom all three, wheel down at Fit, the middle-button
drag, +, Fit; Next and Prev move the screen, fade while loading, off at the ends; keys rest while open; a click picks the
box on the tile with its who lines; deleted and left-out boxes can't be gone to; Ctrl+Z brings the spot back; the save
sends the spots, none for a drawn box; an old photo's message; no button for one AI); compare_harness.ps1 27/27 (the real
database: a tiling_job/11 stand-in photo with 4 tiles - three spots, Qwen failed on one, Nothing to check, 60 spots cut -
and the 17 Nov tiling_job/10 one: FORM_TEXT and RSRV_CHAR_3 as above, GetLabelling's spots, GetAiViews' answers,
SaveTiles keeping the spot on a moved box and none on a person's box, the tile's AI boxes untouched, nothing for the old
photo; then removed again - running numbers 2611000006 and 2611000007).

## Find the AI boxes (added 30 Nov 2026)

**Changed on 7 Dec 2026:** the Find AI boxes buttons over the photo are gone. What the AIs found (the next section) took
over: its All defects line does what the buttons did, and it can also pick one defect. The rest of this section stands:
the coloured numbers on the photo, Prev / Next, the Tiles table's pills and AI agree column.

**Why.** On a photo several AIs labelled, the labeller couldn't see which tiles held the 3/3, 2/3 or 1/3 boxes without
opening the tiles one by one (photo 2611000008: 5 Likely boxes on tiles 6, 8, 21 and 35, 5 Maybe on 4, 11, 27 and 42,
104 Check over 35 tiles). Designed with the user on a clickable copy of the screen with that photo
(https://claude.ai/artifact/D4FscrKYSJbDoAfowU1hjC, v1-v5). Three ways were tried: A (the picked group's tiles light up,
the rest fade), B (every tile always shows its three counts) and C (A plus a dot per box). The user chose B, then "B2":
buttons over the photo, only the picked groups' numbers, and the photo as before until a pick. Their other picks: several
groups at once; three groups whatever the number of AIs (not one button per number); buttons, not a multi-pick dropdown
(at most 5 AIs, MaxAis); the labels "Find AI boxes" and "Use" stay as they are.

**The screen (TRN_LABEL_BLZ.js)**, only on a photo several AIs labelled (`m.tiered`); a photo one AI labelled looks as before:
- **Find AI boxes** (until 7 Dec 2026), a row over the small photo: one button per group (Likely, Maybe, Check), each with its colour dot, its
  numbers and how many tiles have it ("3/3 · 4 tiles"); the tooltip names the group. Each is on or off by itself (a pressed
  one shows ×); a group no tile has is off. The numbers follow the photo's AI count (`aiOf` = the largest "of" in its notes,
  `levelText`): 3 AIs 3/3 · 2/3 · 1/3; 4 AIs 4/4 · 2–3/4 · 1/4; 5 AIs 5/5 · 2–4/5 · 1/5; 2 AIs 2/2 · 1/2, with no Maybe
  button or pill (a box can't be Maybe then: `levelShown`).
- **The photo**: nothing picked = as before (each tile's box count in white). Groups picked = the white counts step aside
  and each tile shows a coloured count for each picked group it has (green 3/3, amber 2/3, red 1/3, in that order; `.tl-cell-tri`);
  nothing fades. The legend adds the picked groups' colours and "(numbers = boxes)".
- **Prev / Next** (and Compare AIs' Prev / Next, which use the same `neighbour`): with groups picked they jump between the
  tiles that have any of them (Nothing to check tiles are still skipped; off at the ends). One group: "‹ Prev 3/3" /
  "Next 3/3 ›"; two or three: their colour dots ("Next ●● ›", `navLabel`) with the numbers in the tooltip and for screen
  readers ("Next tile with 2/3 or 1/3 boxes"), so the tile bar keeps to one line at 1920 px. The buttons take the colour
  of the highest group picked.
- **Tiles table**: 3/3 · 2/3 · 1/3 pills after All / To do / Done, the same pick as the buttons (now What the AIs found) (`m.levels`: each on or
  off by itself; All, To do or Done turns them all off: `setFilter` / `toggleLevel`). With groups picked the table lists
  the tiles that have any of them; a pill's count = its tiles. An **AI agree** column after Labels: "3/3 ×1 · 2/3 ×2 ·
  1/3 ×4", each group in its own slot (`agreeCell`).
- **Counts** follow the boxes in use, like every other count on the screen (`tierCounts` over `used`): a deleted box, or the
  boxes an unticked Use group leaves out, don't count; a moved or renamed AI box keeps its group.
- Nothing here changes a box, a Use tick or what is saved. The pick is kept on a redraw of the same photo (like the
  filter) and isn't stored.

**Data.** Nothing new: the AIs' note on each box (`ai`), as before. No server, client DLL, database or Form Builder change.

**Tests (30 Nov 2026, session scratchpad find_tiles\).** buildtest\build_checks.js 44/44 in Edge on the real photo
2611000008 through the prototype's stand-in BO: the buttons and their counts, the photo as before until a pick, one
group (numbers only on 6, 8, 21, 35, nothing fades, legend, Next 6 -> 8 -> 21 -> 35, off at the end, Prev), off again,
two groups (36 tiles, tile 11 amber 2 + red 2, the dots, one line), all three, To do turns them off, no save from finding,
counts after a delete / Ctrl+Z / an unticked Use group, Compare AIs' Next, a redraw keeps the pick, a photo one AI
labelled unchanged, 4 AIs (4/4 · 2–3/4 · 1/4), 2 AIs (no Maybe), 700 px wide, no script errors. The earlier pages on the
built file: tests\js\index.html 135/135, the 17 Nov Use page 32/32, the 23 Nov Compare AIs page 44/44.

## What the AIs found (added 7 Dec 2026)

**Why.** Find AI boxes said how many tiles had 3/3, 2/3 or 1/3 boxes, but not of which defect: nobody could tell how
many 3/3 Pest damage or Brown spot the AIs had found. The user's ask (7 Dec): a summary of the defects the AIs found,
by how many AIs agree, easy to read. Their picks in the question dialog: on the open photo in Tile Labelling; the
numbers follow the labelling, like every other count on the screen; a click on a number shows those tiles on the photo
and Prev / Next jump between them. Designed on a clickable copy of the screen with the real photo 2611000008
(https://claude.ai/artifact/AM3j1X49PkxWBQ5zUfBbCo). Version 2, the user's "1 yes" to "do we still need the buttons
over the photo": the Find AI boxes buttons removed, and more numbers in the same line add to what is shown.

**The screen (TRN_LABEL_BLZ.js)**, only on a photo several AIs labelled (`m.tiered`); a photo one AI labelled looks as before:
- **Where**: under the small photo's legend, as wide as the photo, titled "What the AIs found" with a "?" (what 3/3,
  2/3 and 1/3 mean for this photo's AIs, that the numbers follow the labelling, and that a number can be clicked).
- **The table**: Defect | 3/3 Likely | 2/3 Maybe | 1/3 Check | Total, then an **All defects** line. The column names
  follow the photo's AI count, as the pills do (`levelText`): 4 AIs 4/4 · 2–3/4 · 1/4; 2 AIs 2/2 · 1/2 and no Maybe
  column (`levelShown`). An empty cell shows a dash and can't be clicked.
- **Rows**: the use case's active classes in Manage classes order, then any other class an AI box has (an inactive one
  with boxes, or a code the class list doesn't know). Rows never move while labelling; only the numbers change.
- **The mix bar**: a thin green / amber / red bar under each defect's name (and under All defects): that row's
  3/3 · 2/3 · 1/3 split, no text (the numbers beside it say it); a group with no boxes draws nothing.
- **Under the table**: "Click a number to see those tiles on the photo. Click more in the same line to add them.", or,
  with something picked, "Showing Pest damage 2/3 or 1/3 on the photo: 29 tiles. Next › goes through them." and a
  **Show all tiles** link. Boxes the table doesn't count get a line: "Not counted here: 1 box drawn by you." (and "N
  AI boxes without the AIs' vote" for an AI box with no note).
- Each number's tooltip and screen-reader name say what and where: "White panicle · 3/3 Likely: 5 boxes on tiles 6, 8,
  21 and 35" (more than 6 tiles: "28 tiles"), then what a click does.

**What is counted** (`summaryOf`): the photo's AI boxes in use that carry the AIs' note, by their name and group - the
same boxes and groups the photo's numbers count. A deleted box, or one its tile's unticked Use group leaves out,
doesn't count; a renamed AI box counts under its new name, in its group; boxes people drew aren't the AIs' (only the
line under the table counts them).

**Clicks** (`pickSummary`; the pick is `m.levels` + `m.findCls`, the defect's code or null for every defect):
- A **number** shows that defect's boxes of that group: their coloured numbers on the photo's tiles, Prev / Next jump
  between those tiles (and Compare AIs' Prev / Next), the Tiles table lists them. A number in the **same line** adds to
  or takes away from what is shown (2/3 and 1/3 together); a number in **another line** starts again with just that
  one. The last one taken away leaves nothing picked: the photo as before.
- A defect's **name** or **total** shows every group it has; again: off. The **All defects** line works on every
  defect (= the old buttons; its total = every tile with AI boxes).
- With a defect picked, only its boxes count on the photo, in Prev / Next and in the Tiles table and its pills; the
  legend says "(numbers = Pest damage boxes)", Prev / Next's tooltip "Next tile with Pest damage 2/3 boxes", and the
  Tiles table shows an **"Only [swatch] Pest damage ×"** chip before its pills (× = every defect again, the groups stay).
- The Tiles table's 3/3 · 2/3 · 1/3 pills add or take away groups in the same pick (the defect stays); All, To do or
  Done turns everything off. Show all tiles turns everything off.
- The pick is kept on a redraw of the same photo and isn't stored. Nothing here changes a box, a Use tick or what is
  saved.

**Data.** Nothing new: the AIs' note on each box, as before. No server, client DLL, database or Form Builder change.
Taken out with the buttons: their styles (`.tl-find`, `.tl-fb`) and their click (`data-act="level"`).

**Tests (7 Dec 2026, session scratchpad summary\).** summary_checks.js 66/66 in Edge on the built file
(buildtest\index.html: the real photo 2611000008 through the prototype's stand-in BO): the buttons gone, the table
and its numbers, the totals against Draw with label, one number (the photo's numbers, the legend, Prev / Next and
their tooltip, the Tiles table, nothing moves), adding and taking away in the same line, another line starting again,
names and totals, the All defects line (= the old buttons: 36 tiles, Next from 30 skips 32 and 35), the table's pills
and chip, no saves from picking, Compare AIs' Next, a redraw keeps the pick, the numbers after a delete / Ctrl+Z /
an unticked Use group / a rename / a drawn box, the "?", 2-AI, 4-AI and one-AI photos, full screen and 1366 / 1100 /
700 px. The earlier pages on the built file: tests\js\index.html 135/135 (with ?test=1), the 17 Nov Use page 32/32,
the 23 Nov Compare AIs page 44/44. The 30 Nov Find checks no longer apply (their buttons are gone).

### The AI switch (added 11 Dec 2026)

**Why.** Compare AIs shows each AI's own boxes, but only on the open tile: nobody could tell which tiles to open to
see what one AI found. The user's idea was each AI's counts on every tile; on the real photo 2611000008 that is text
on 37 of 42 tiles (up to 5 labels on one, 15 with 5 AIs), so the tech lead advised a switch on this table instead. The
user's picks in the question dialog: the switch; a box counts for an AI even when it called it something else; the
numbers follow the labelling; the tech lead's code fixes in the same build. Designed on a clickable copy of the screen
with the real photo (https://claude.ai/artifact/Nj7cNsSJTCy8YRABzDH355); the user kept the "Only Qwen ×" chip.

**The screen (TRN_LABEL_BLZ.js)**, only on a photo several AIs labelled:
- **The switch**: its own line between the title and the table: **All AIs**, then the photo's AIs in their order, each
  with the boxes it drew that are in use ("GPT 41 · Gemini 41 · Qwen 47"). All AIs is pressed at first = the table as
  before. An AI with no boxes shows 0 and can't be pressed; pressing the AI already pressed does nothing.
- **With an AI picked**, everything the pick drives counts only the boxes that AI drew: the table's numbers and mix
  bars, the coloured numbers on the photo's tiles, Prev / Next (and Compare AIs' Prev / Next), the Tiles table's list
  and pills, the line under the table ("Showing Qwen's 1/3 on the photo: 19 tiles."), the legend ("numbers = Qwen's
  boxes"), the tooltips. The table's rows stay those of every AI's boxes (a defect the AI has none of shows dashes), so
  switching never moves a row.
- **Not narrowed by the AI**: the open tile's boxes (nothing is hidden), the tiles' white box counts, the Tiles
  table's AI agree column, Compare AIs' pictures.
- **The Tiles table** shows an **"Only Qwen ×"** chip before the defect's chip: × = All AIs again, the numbers picked stay.
- **Switching AI** keeps the numbers picked where the new AI has such boxes; a group it has none of is let go (none
  left: nothing picked). All / To do / Done and Show all tiles clear the numbers but keep the AI. A redraw of the same
  photo keeps the AI while the photo has it. Nothing here changes a box, a Use tick or what is saved.

**What counts for an AI** (`boxOfPick`): an AI box in use whose AIs' note names that AI, also when that AI called it
something else (`=cls`) - under the box's own name, in its group, as every count. perAi (the switch's numbers) counts
each box once per AI it names.

**The photo's AIs: one list, m.ais** (`aiListOf`, made when the photo is drawn): from the header's AI model text
("gpt-5.6-sol + gemini-4-argon:zoom + qwen3.8-flash:zoom": `:zoom` dropped and kept in m.aiZoom, a "provider/" before
a name dropped, a name starting with "gpt" = GPT), trusted only when it names every AI the boxes' notes name;
otherwise the AIs the notes name, in the order first met. The switch, the who-drew-it lines (photoAis: every AI of
the photo, the ones that didn't draw the box with "–") and Compare AIs (compareAis) use it.

**Fixes from the tech lead's review, in the same build**
- Keyboard focus: What the AIs found and the Tiles table's rows are drawn again on every click, tile change and
  finished save; the control with the focus is remembered by its attributes (focusKey) and its twin gets it back
  (refocus); with no twin (Show all tiles once nothing is picked) the table's box gets it. Focus elsewhere is never taken.
- The status line under the table is made once (buildSummary) and only its words change, so a screen reader hears
  each change once.
- Compare AIs' words follow the number of AIs: "Zoom both pictures / all four pictures", the key's amber "2–3 agree"
  for 4 AIs (maybeText, as levelText).
- One place for the pick: setPick / clearPick (the defect goes with the last group), groupCounts(m, t, filter)
  instead of tierCounts / findCounts, orText / pickText for "Qwen's Pest damage 2/3 or 1/3".

**Data.** Nothing new: the AIs' note on each box. No server, client DLL, database or Form Builder change.

**Tests (11 Dec 2026, session scratchpad ai_switch\build\).** On the built file: ai_switch_checks.js 76/76 (the
real photo through the prototype's stand-in BO: the switch and every AI's numbers, Qwen 1/3 = 19 tiles and Next
through them, Compare AIs on them, a delete / an unticked Use group / a rename, focus after a click and after an
autosave, no saves from the switch, made-up 2-, 4- and 5-AI photos and header texts, 1920 / 1366 / 1100 px); the
7 Dec summary_checks 66/66 (its pressed-button selector narrowed to the table, as "All AIs" is pressed too);
tests\js\index.html 135/135 (?test=1), the 17 Nov Use page 32/32, the 23 Nov Compare AIs page 44/44.

## Several models in one run (phase 1, added 30 Nov 2026)

The boss's ask (23 Nov): train several detection models on the same training set, compare them, use the best. The
user's design was agreed on 24 Nov in a clickable prototype ("Lean"); the plan is
`Documents\AI Pal\2026-11-23 Plan — Train several detection models and keep the best.md`. Phase 1 = the RF-DETR sizes
(MecWise offers Medium and Large; the robot and the VM also take Nano and Small). The formats every part shares are in
`BO_folder\Training\TRAIN_JOB.md` (order /2, status /2, one folder per model, boxes.json, test_tiles/).

**Server (LABELLING_BLZ_MODELS.cs, new; LABELLING_BLZ_TRAIN.cs and _CLOUD.cs changed)**
- The models: a fixed list (id, name, a line about it, speed, colour, a first-guess time). The colour follows the model
  (Medium #2a78d6, Large #eb6834; the dataviz palette's slots, D-FINE keeps slot 3 for phase 2). At our 640 px tiles
  RF-DETR Large has Medium's build (33.5M parameters, rfdetr 1.11.2): only its pretrained weights differ, so it isn't
  slower.
- The agent row (TRAIN_SETTINGS) keeps `trainModels` (ids, the list's order; none = RF-DETR Medium alone) and
  `modelInUse` as `v<N>/<model id>` (`v8` alone, from before, = v8's RF-DETR Medium). CheckTrainingSettings checks both.
  `trainModels` is a row-only key: the cloud settings file never holds it, so changing the ticks writes nothing to the
  cloud.
- ModelMinutes: each model's time from the newest runs (the middle of its last three turns), else the first guess.
  TrainPlan: what a run started now does - 5 min to get the VM ready, models one after another, a model that would end
  after 18:50 (the robot's FINISH_BY) is skipped and a shorter one after it may still fit; time, cost ($0.75/h),
  "done by", "start by".
- StartTraining sends order /2: the agent row's models plus each model's estimate. It refuses when none would finish
  before 18:50. Its message says how many models and about how long, and which won't fit.
- GetTrainingRuns: every run lists `models` [{id, name, stage (waiting / training / scoring / finished / failed /
  not_run), message, error, history, epoch, epochs, elapsedMinutes, estMinutes, startMin, endMin, logTail, final}];
  `final` is the best model's. A run from before is one RF-DETR Medium. Also `hasBoxes`, `testPhotos`, `startMin` /
  `nowMin` / `vmOffMin` (local minutes of the day, for the timeline); and at the top `catalogue`, `inUse`, `readOnly`
  (no I right = no Use this model). A model the VM was still on when the run went quiet or ended shows as failed; one
  still waiting, as not trained.
- UseTrainedModel (Use this model; the I right, the user's call): a finished model of a run becomes the use case's model
  in use. Only that key changes, in the database itself (JSON_MODIFY on TRAIN_SETTINGS), with TIME_LOG / USER_LOG.
- GetRunBoxes / GetRunTile: Compare their boxes - every finished model's boxes.json merged per test tile (boxes as shares
  of the tile, class codes), and a tile's picture from test_tiles/ as a data URI.
- GetExportInfo `train` = TrainPlan for the agent row's models; ReadLastTraining and ReadTrainingState read runs of
  several models too (Model in use lists each finished model).

**Screens**
- ⚙ AI settings → Training (AGENTIC_AI_DETL_BLZ.js): "Models to train", ticks with what each is, speed, about how long,
  and a line with the time, cost and start-by for the ticked ones. Model in use lists each model of each run.
- Build training set: "Models for this run" (trnLabel.trainPlan) at the top of the right column under "2. Train",
  above the buttons: the ticked models (shown, not changed here), "too late today" for one that won't fit, the time and
  cost, a warning when some or all won't fit; "⚙ AI settings" opens the row. The box is added at the end of the
  column and put first with CSS order, so nothing Blazor drew is moved. The button says "Export & train N models" and
  can't be pressed when none fits. The notes say the model in use and the best model of the last run.
- Train the model (runs block in TRN_LABEL_BLZ.js): the header row ends with Show (all models, or one on its own); the
  five steps, with a timeline under them while a run is going; the summary card in plain words with Compare their boxes
  (Use this model only where no leaderboard is under it: one model on its own, a run of one model); the leaderboard
  (Best / About the same under 0.03, Use this model / In use per row, the model in use from another run as a reference
  row); a folded Details panel (score per epoch, accuracy per class, the log, the VM line); the runs table with Models
  and Best. Compare their boxes: a popup like Compare AIs - your labels, then each model's boxes at its best setting
  (right / wrong / missed worked out as mAP50 counts them), Prev / Next through the test tiles, one zoom for all.
- The client BO passes its reference to runsMount; the JS calls UseModelFromJs, RunBoxesFromJs and RunTileFromJs.

**Tests (C:\AI_PAL_V5\_build_multi_model\)**: tests\mm_server_harness.ps1 73/73 (a local stand-in of the cloud: a
read-only copy of the real records plus made-up runs v11-v13; PADDY's agent row put back exactly); pagetest\ (the
captured page with the built scripts and the server's own answers: every view); ui-tests\mm_site_check.js on the test
site 23/23 (Save on PADDY's AI settings and Use this model, the row put back exactly; the Save wrote nothing to the
cloud). Notifications (a MecWise job checking every 5 minutes): built separately, see
`C:\AI_PAL_V5\_build_multi_model\deploy\notify_job\README.md`.

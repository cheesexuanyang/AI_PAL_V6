/* ============================================================================================
   TRN_LABEL_BLZ.js — the Tile Labelling screen (TRN_LABEL_BLZ).

   Loaded per screen through EPF_SCRN.INCLUDE_FILES, so it only ever runs on this screen, and it
   lives outside the platform's own JS files so a framework upgrade cannot overwrite it.
   Deploy to: <WebClient>\wwwroot\js\user-include\TRN_LABEL_BLZ.js

   What it draws into the screen's Literal (LIT_LABEL), for ONE photo (the user's design):
     1. Image & tiles  the whole photo with its tile grid (click a tile to open it), the open tile
                       with its boxes (drag to draw, click to select, drag to move, handles to resize;
                       the mouse wheel zooms in, and holding the wheel down and dragging moves the
                       zoomed picture), and a panel: the class to draw with, Manage classes, the
                       tile's boxes, the Done tick, and a remark.
     2. Tiles          every tile in a table (boxes, labels, remark, status) with filter pills.
   On a photo several AIs labelled, "What the AIs found" under the photo (7 Dec 2026) counts its AI boxes per defect and
   3/3 · 2/3 · 1/3 - every AI's, or one AI's (its AI switch, 11 Dec 2026); a click on a number shows how many of those
   boxes each tile has and makes Prev / Next jump between those tiles (it took over from the "Find AI boxes" buttons over
   the photo of 30 Nov 2026); the Tiles table gets the same pills and an "AI agree" column (SPEC.md, "Find the AI boxes"
   and "What the AIs found").
   Manage classes is a pop-up over the page; it edits the use case's class list on the server.

   The rules (SPEC.md): a tile counts as done ONLY when the labeller ticks "Done - I've checked this
   tile" (Has boxes if it has boxes, No objects if not); moving between tiles and the title bar's Save
   never mark one (the user's call, 8 Oct 2026). Leaving a tile saves it in the background; a tile being
   worked on is also saved a few seconds after the last change, so little is lost if the page is left.
   There is no Submit: once every tile is done, the server marks the photo DONE on the next save.

   Division of work
     BO (Mecwise.HR.Labelling.Client.LABELLING_BLZ)  loads the photo, passes saves and class edits
                                                     to the server, owns the title bar's Save and
                                                     the header's progress field.
     this file                                       draws the screen, keeps the labeller's work
                                                     until it is saved, and decides what to save.

   Called by the BO
     trnLabel.mount(elementId, version, json, dotnetRef)  draw (or redraw) into the Literal
     trnLabel.isMounted(elementId, version)                is this version still on screen?
     trnLabel.saveAll(elementId)                           save everything not saved yet (marking
                                                           nothing done); a Promise of {ok, saved,
                                                           message, status, progress, left} as JSON,
                                                           left = tiles still to do
     trnLabel.trainPlan(elementId, json)                   Build training set's "Models for this run" box (30 Nov 2026):
                                                         drawn at the top of LIT_TRAIN's column, from GetExportInfo's train
     trnLabel.importThumbs(mapJson, dotnetRef, reset)      the Import tab's photos: thumbnails by id (see
                                                           the "pictures" section of this file)
     trnLabel.importClear()                                drop them
     trnLabel.importMount(elementId, stamp, json, dotnetRef) the Import tab (the user's design of 19 Oct 2026):
                                                           folders, the open folder's photos, the summary
     trnLabel.importNote(elementId, text)                  a line in its place while the BO reads the cloud
     trnLabel.importIsMounted(elementId, stamp)            "yes" / "no": is that drawing still on screen?
     trnLabel.importProgress(elementId, text, done, total) while the BO imports: how far it has got
     trnLabel.runsMount / runsNote / runsIsMounted         the Training runs tab, the same way
   On its own: the Export tab's look (its last section): the "1. Dataset" / "2. Train" headings and the
   Advanced settings link, as CSS rules written once when this file loads.
   Calls the BO
     SaveTilesFromJs(tilesJson)   GetTileFromJs(no)   GetClassesFromJs()   SaveClassesFromJs(json)
     GetAiViewsFromJs(no)         (Compare AIs, 23 Nov 2026: the tile's spots with each AI's own box)
     ProgressFromJs(text)   ToastFromJs(message, kind)   GetCloudPictureFromJs(id)
     ImportFolderFromJs(key)   ImportFromJs(key, picksJson)   CancelImportFromJs()

   Boxes are fractions of the tile [x1, y1, x2, y2] (0-1, origin top-left), so they sit right at
   any size; the server stores them on its 0-1000 scale.

   Generic: nothing here knows about chillies. Classes, colours and names all arrive in the data.
   Safety: every piece of text from the data is written with textContent, never as HTML, and there
   are no inline handlers (the site's CSP forbids them).
   ============================================================================================ */
(function () {
    "use strict";

    // The platform can load a screen's include file again when the screen is opened again. The first
    // copy keeps running (it holds the screens drawn so far and the one keyboard listener).
    if (window.trnLabel && window.trnLabel.loaded) return;

    var CSS_ID = "trn-label-css-v1";
    var mounts = {};       // elementId -> the mounted screen state
    var lastId = null;     // the screen the keyboard talks to

    var MIN_SIDE = 0.006;  // smallest box side as a share of the tile (~4 px of 640) - the server's rule too
    var MIN_DRAG_PX = 5;   // a drag shorter than this on screen is a click
    var MAX_BOXES = 300;   // per tile - the server's cap
    var UNDO_DEPTH = 50;
    var CACHE_TILES = 24;  // tile images kept in memory
    var AUTOSAVE_MS = 3000;
    var PROGRESS_MS = 300;
    var MAX_ZOOM = 4;      // the open tile zooms from Fit (1x) to 4x; past ~3x the photo has no more detail

    var T_TODO = "TO_DO", T_BOXES = "HAS_BOXES", T_NONE = "NO_OBJECTS", T_PLANTS = "NO_PLANTS";
    var STATUS_TEXT = { TO_DO: "To do", HAS_BOXES: "Done", NO_OBJECTS: "Done · no objects", NO_PLANTS: "Nothing to check" };
    var PALETTE = ["#00C8FF", "#FFE800", "#FF3B30", "#2E62A8", "#E07A3A", "#1F8A70", "#6E45A8", "#D6409F", "#8BC34A", "#8A8F98"];
    var CODE_RE = /^[A-Za-z0-9_-]{1,50}$/;

    // Several AIs (the 3-AI build, 16 Nov 2026): a box several AIs labelled carries their note (the server's
    // TRN_LABEL_BOX.RSRV_CHAR_1) - "<agree>/<of> <ai>[=<class>],...": how many AIs gave the box's name, how many were
    // asked, and who drew it (with what each called it when that differs). Likely = every AI asked agrees, Maybe = more
    // than one, Check = one. A photo with such boxes gets the Show ticks and the boxes grouped by them (the user's design
    // from the prototype); one without looks as before.
    var TIERS = ["likely", "maybe", "check"];
    var TIER_NAME = { likely: "Likely", maybe: "Maybe", check: "Check" };
    // Find the AI boxes (30 Nov 2026, the user's design - prototype D4FscrKYSJbDoAfowU1hjC, "B2"): the three groups by how
    // many AIs agree - 3/3 = Likely, 2/3 = Maybe, 1/3 = Check (4 AIs: 4/4, 2-3/4, 1/4)
    var LEVELS = { likely: true, maybe: true, check: true };
    var FIND_TIP = {
        likely: "Likely: every AI drew the box and gave it the same name",
        maybe: "Maybe: more than one AI drew the box",
        check: "Check: only one AI drew the box"
    };
    // "Qwen 3.8" (was "Qwen") since Qwen 4 Max joined the list (11 Dec 2026), so the two Qwens can't be mixed up.
    var AI_NAMES = { "gpt": "GPT", "gemini-4-argon": "Gemini", "qwen3.8-flash": "Qwen 3.8", "qwen4-max": "Qwen 4 Max", "claude-sonnet-5.5": "Claude" };
    var NOTE_RE = /^(\d{1,2})\/(\d{1,2}) ([A-Za-z0-9._-]{1,40}(?:=[A-Za-z0-9_-]{1,50})?(?:,[A-Za-z0-9._-]{1,40}(?:=[A-Za-z0-9_-]{1,50})?)*)$/;

    // ---- small helpers ----------------------------------------------------------------------
    function trim(s) { return (s == null ? "" : String(s)).trim(); }

    // A box's AI note read: {agree, of, ais: [{ai, cls}]} (cls only where that AI called it something else), or null.
    function noteOf(text) {
        var x = NOTE_RE.exec(trim(text));
        if (!x) return null;
        var agree = parseInt(x[1], 10), of = parseInt(x[2], 10);
        if (!(of >= 2 && agree >= 1 && agree <= of)) return null;
        return { agree: agree, of: of, ais: x[3].split(",").map(function (p) { var kv = p.split("="); return { ai: kv[0], cls: kv[1] || "" }; }) };
    }
    function tierOf(b) {
        var n = b && b.note;
        return !n ? null : n.agree === n.of ? "likely" : n.agree >= 2 ? "maybe" : "check";
    }
    function aiName(ai) { return AI_NAMES[ai] || ai; }

    // The Use ticks (17 Nov 2026, the user's design - mock VFfTqctcC3bQ7uf8Fe4sY5): what you see is what gets trained.
    // Every tile of a photo several AIs labelled has its own ticks (tile.use), all ticked at first. Unticking a group
    // leaves that tile's AI boxes of the group out of training - they stay in store (the server marks them OUT), so ticking
    // the group again brings them back. Nothing carries over to other tiles. A box a person drew, moved or renamed is
    // always used. Left-out boxes are neither drawn nor listed nor counted.
    function allUse() { return { likely: true, maybe: true, check: true }; }
    function boxIn(use, b) { var k = tierOf(b); return !k || b.src !== "AI" || !use || !!use[k]; }
    function inUseOf(tile) { return tile.boxes.filter(function (b) { return boxIn(tile.use, b); }); }
    function used(m, t) { return m.tiered ? inUseOf(t) : t.boxes; }
    function inUse(m, t, b) { return !m.tiered || boxIn(t && t.use, b); }
    function useText(tile) { return tile.use ? (TIERS.filter(function (k) { return tile.use[k]; }).join(",") || "none") : ""; }
    function copyUse(u) { return u ? { likely: !!u.likely, maybe: !!u.maybe, check: !!u.check } : null; }
    function listText(names) { return names.length < 2 ? names.join("") : names.slice(0, -1).join(", ") + " and " + names[names.length - 1]; }
    function clamp(v, lo, hi) { return Math.min(Math.max(v, lo), hi); }
    function pct(x) { return (x * 100).toFixed(3) + "%"; }

    function el(tag, props, kids) {
        var n = document.createElement(tag);
        if (props) {
            Object.keys(props).forEach(function (k) {
                var v = props[k];
                if (v === null || v === undefined || v === false) return;
                if (k === "text") n.textContent = v;
                else if (k === "cls") n.className = v;
                else n.setAttribute(k, v === true ? "" : String(v));
            });
        }
        (kids || []).forEach(function (c) {
            if (c === null || c === undefined) return;
            n.appendChild(typeof c === "string" ? document.createTextNode(c) : c);
        });
        return n;
    }

    function parse(json) {
        if (json && typeof json === "object") return json;
        try { return JSON.parse(json); } catch (e) { return null; }
    }

    // Black or white text, whichever reads on this colour.
    function inkOn(hex) {
        var c = /^#?([0-9a-f]{6})$/i.exec(hex || "");
        if (!c) return "#FFFFFF";
        var n = parseInt(c[1], 16);
        return (0.299 * (n >> 16 & 255) + 0.587 * (n >> 8 & 255) + 0.114 * (n & 255)) > 150 ? "#1F1B24" : "#FFFFFF";
    }

    // A box as fractions [x1, y1, x2, y2] in order, or null when it is missing or makes no sense.
    function boxOf(b) {
        if (!b || b.length !== 4) return null;
        var v = b.map(function (x) { return clamp(Number(x) || 0, 0, 1); });
        var x1 = Math.min(v[0], v[2]), x2 = Math.max(v[0], v[2]), y1 = Math.min(v[1], v[3]), y2 = Math.max(v[1], v[3]);
        return (x2 > x1 && y2 > y1) ? [x1, y1, x2, y2] : null;
    }

    function normStatus(s) {
        s = trim(s).toUpperCase();
        return (s === T_BOXES || s === T_NONE || s === T_PLANTS) ? s : T_TODO;
    }

    function normSrc(s) {
        s = trim(s).toUpperCase();
        return (s === "AI" || s === "AI_EDIT") ? s : "PERSON";
    }

    // What the server would store, for "has this tile changed since it was saved?" - boxes on its
    // 0-1000 scale with one decimal, so a box nobody touched never looks changed.
    function r1(v) { return Math.round(v * 10000) / 10; }
    function snap(tile) {
        return JSON.stringify([tile.status, trim(tile.remark), tile.boxes.map(function (b) {
            return [b.cls, r1(b.box[0]), r1(b.box[1]), r1(b.box[2]), r1(b.box[3]), b.src, b.ai || ""];
        }), useText(tile)]);
    }
    function dirty(tile) { return snap(tile) !== tile.saved; }

    function payloadOf(tile) {
        return {
            no: tile.no,
            status: tile.status,
            remark: trim(tile.remark),
            boxes: tile.boxes.map(function (b) {
                // ai: the AIs' note goes back as it came, so the server keeps it (a person's box has none);
                // out: left out of training by the tile's Use ticks (the server stores it as OUT)
                // spot: its spot for Compare AIs, back as it came (23 Nov 2026)
                return { cls: b.cls, box: b.box.map(function (v) { return Math.round(v * 100000) / 100000; }), src: b.src, ai: b.ai || "", out: !boxIn(tile.use, b), spot: b.spot || "" };
            })
        };
    }

    function copyBoxes(boxes) {
        return boxes.map(function (b) { return { id: b.id, cls: b.cls, box: b.box.slice(), src: b.src, ai: b.ai || "", note: b.note || null, spot: b.spot || "" }; });
    }

    function call(m, method) {
        var args = Array.prototype.slice.call(arguments, 2);
        if (!m.ref) return Promise.reject(new Error("not connected"));
        return m.ref.invokeMethodAsync.apply(m.ref, [method].concat(args));
    }

    function toast(m, message, kind) {
        if (!message) return;
        call(m, "ToastFromJs", String(message), kind || "info").catch(function () { });
    }

    // ---- styles -----------------------------------------------------------------------------
    function injectCss() {
        if (document.getElementById(CSS_ID)) return;
        var css = [
            ".tl-root{min-width:0;max-width:100%;--tl-purple:#6E45A8;--tl-lav:#DDD0EC;--tl-ink:#1F1B24;--tl-muted:#6B6475;--tl-rule:#E1DCE8;--tl-blue:#2E62A8;--tl-dark:#1F1D24;--tl-inv:1;color:var(--tl-ink);font-size:13px}",
            ".tl-root *{box-sizing:border-box}",
            ".tl-root [hidden],.tl-mask [hidden]{display:none!important}",
            ".tl-root button,.tl-mask button{font:inherit}",
            ".tl-root button:focus-visible,.tl-root textarea:focus-visible,.tl-root select:focus-visible,.tl-root input:focus-visible,.tl-root [tabindex]:focus-visible,.tl-mask :focus-visible{outline:2px solid var(--tl-purple);outline-offset:2px}",
            ".tl-root button:disabled,.tl-mask button:disabled{opacity:.5;cursor:not-allowed}",
            ".tl-h{font-size:12.5px;font-weight:700;text-decoration:underline;text-underline-offset:3px;margin:14px 0 8px}",
            ".tl-root>.tl-h:first-child{margin-top:4px}",
            ".tl-banner{font-size:12.5px;color:#4A3F59;background:#F3EFF8;border:1px solid var(--tl-rule);padding:7px 12px;margin-bottom:8px;border-radius:3px}",

            // 1. Image & tiles: overview | tile | panel
            ".tl-sec{display:grid;grid-template-columns:minmax(0,0.95fr) minmax(0,1.15fr) minmax(250px,0.8fr);gap:14px;align-items:start}",
            ".tl-sub{display:block;font-size:11.5px;font-weight:700;margin-bottom:6px}",
            ".tl-sub b{color:var(--tl-purple)}",

            // the overview: photo + equal grid cells
            ".tl-ovframe{position:relative;width:100%;background:var(--tl-dark);border-radius:3px;overflow:hidden;line-height:0}",
            ".tl-ovframe img{display:block;width:100%;height:auto}",
            ".tl-cells{position:absolute;inset:0}",
            ".tl-cell{position:absolute;appearance:none;margin:0;padding:0;border:1px solid rgba(255,255,255,.28);background:rgba(25,22,32,.55);cursor:pointer;line-height:1}",
            ".tl-cell:hover{border-color:#fff}",
            ".tl-cell.tl-c-done{background:rgba(214,230,255,.30)}",
            ".tl-cell.tl-c-plants{background:repeating-linear-gradient(135deg,rgba(150,148,158,.55) 0 4px,rgba(150,148,158,.22) 4px 8px)}",
            ".tl-cell.tl-c-cur{border:3px solid #fff;box-shadow:inset 0 0 0 1px rgba(0,0,0,.45);z-index:2}",
            // (the frame's line-height:0 reaches these through the buttons' "font:inherit", so they set their own)
            ".tl-cell-n{position:absolute;left:3px;top:3px;font-size:10.5px;line-height:1.2;font-weight:700;color:#fff;text-shadow:0 0 3px rgba(0,0,0,.9)}",
            ".tl-cell-b{position:absolute;right:3px;bottom:3px;font-size:9.5px;line-height:1.2;font-weight:700;color:#1F1B24;background:rgba(255,255,255,.85);border-radius:2px;padding:1px 3px}",
            ".tl-cell-ck{position:absolute;right:3px;top:3px;font-size:10px;line-height:1.2;font-weight:700;color:#1F6B40;background:rgba(255,255,255,.9);border-radius:2px;padding:0 3px}",
            ".tl-noimg{color:#B8B0C4;font-size:12px;padding:12px;text-align:center;line-height:1.4}",
            ".tl-legend{display:flex;flex-wrap:wrap;gap:10px;margin-top:6px;font-size:11px;color:var(--tl-muted)}",
            ".tl-legend i{display:inline-block;width:10px;height:10px;border-radius:2px;margin-right:4px;vertical-align:-1px;border:1px solid rgba(0,0,0,.15)}",
            ".tl-legend .tl-l-done{background:#D9E3F2}.tl-legend .tl-l-todo{background:#2A2631}",
            ".tl-legend .tl-l-plants{background:repeating-linear-gradient(135deg,#A9A6B0 0 3px,#E3E1E7 3px 6px)}",

            // the open tile
            ".tl-tilebar{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px}",
            ".tl-tilebar .tl-sub{margin:0;flex:1;min-width:140px}",
            ".tl-nav{appearance:none;font-size:12px;padding:5px 11px;border-radius:4px;border:1px solid #CFC8D8;background:#fff;color:var(--tl-ink);cursor:pointer}",
            // zoom: − 100% + Fit (the mouse wheel does the same over the tile)
            ".tl-zoom{display:inline-flex;align-items:center;border:1px solid #CFC8D8;border-radius:4px;overflow:hidden;background:#fff}",
            ".tl-zb{appearance:none;border:0;border-right:1px solid #E1DCE8;background:#fff;color:var(--tl-ink);padding:4px 10px;cursor:pointer}",
            ".tl-zb:last-child{border-right:0}",
            ".tl-zb:hover:not(:disabled){background:#F3EEF9}",
            ".tl-zlvl{padding:4px 8px;min-width:50px;text-align:center;font-size:12px;font-variant-numeric:tabular-nums;color:var(--tl-muted);border-right:1px solid #E1DCE8}",
            ".tl-stage{position:relative;background:var(--tl-dark);border-radius:3px;display:flex;align-items:center;justify-content:center;min-height:240px;padding:0;overflow:hidden}",
            ".tl-canvas{position:relative;width:100%;max-width:min(100%,72vh);touch-action:none;user-select:none;-webkit-user-select:none;cursor:crosshair;line-height:0}",
            ".tl-canvas img{display:block;width:100%;height:100%;pointer-events:none}",
            ".tl-canvas.tl-ro{cursor:default}",
            // zoom: the image and its boxes sit in one layer that is scaled and moved inside the canvas
            ".tl-zl{position:absolute;inset:0;transform-origin:0 0}",
            ".tl-canvas.tl-zoomed{overflow:hidden}",
            ".tl-canvas.tl-panning,.tl-canvas.tl-panning *{cursor:grabbing!important}",
            ".tl-zhint{position:absolute;left:8px;bottom:8px;z-index:1;background:rgba(20,16,28,.72);color:#fff;font-size:11.5px;line-height:1.3;padding:3px 8px;border-radius:3px;pointer-events:none}",
            ".tl-wait{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;color:#B8B0C4;font-size:12px;line-height:1.4;padding:12px;text-align:center}",
            // box lines, labels and handles are divided by the zoom (--tl-inv), so they keep their size on screen
            ".tl-box{position:absolute;border:calc(2px*var(--tl-inv)) solid #fff;cursor:move;line-height:1}",
            ".tl-box.tl-ai{border-style:dashed}",
            ".tl-box.tl-sel{border-width:calc(3px*var(--tl-inv));box-shadow:0 0 0 calc(1px*var(--tl-inv)) rgba(0,0,0,.6),0 0 0 calc(3px*var(--tl-inv)) rgba(255,255,255,.55)}",
            ".tl-box.tl-hot{box-shadow:0 0 0 calc(3px*var(--tl-inv)) rgba(255,255,255,.9)}",
            ".tl-canvas.tl-ro .tl-box{cursor:default}",
            ".tl-tag{position:absolute;left:calc(-2px*var(--tl-inv));bottom:100%;font-size:10.5px;font-weight:700;padding:2px 5px;border-radius:2px 2px 0 0;white-space:nowrap;pointer-events:none;transform:scale(var(--tl-inv));transform-origin:0 100%}",
            ".tl-box.tl-low .tl-tag{bottom:auto;top:0;border-radius:0 0 2px 0;transform-origin:0 0}",
            ".tl-hd{position:absolute;width:11px;height:11px;margin:-6px 0 0 -6px;background:#fff;border:2px solid #1F1B24;border-radius:2px;transform:scale(var(--tl-inv))}",
            ".tl-band{position:absolute;border:calc(2px*var(--tl-inv)) dashed #fff;background:rgba(255,255,255,.12);pointer-events:none}",
            ".tl-cap2{display:block;font-size:11px;color:var(--tl-muted);margin-top:5px;line-height:1.4}",

            // the panel
            ".tl-panel{border:1px solid var(--tl-rule);border-radius:4px;background:#FBFAFD;padding:10px;display:flex;flex-direction:column;gap:8px}",
            ".tl-prow{display:flex;align-items:center;justify-content:space-between;gap:8px}",
            ".tl-prow .tl-sub{margin:0}",
            ".tl-mng{appearance:none;font-size:11.5px;padding:4px 9px;border-radius:4px;border:1px solid #CFC8D8;background:#fff;color:var(--tl-ink);cursor:pointer;white-space:nowrap}",
            ".tl-classes{display:flex;flex-direction:column;gap:5px}",
            ".tl-cls{appearance:none;display:flex;align-items:center;gap:8px;width:100%;text-align:left;font-size:12.5px;font-weight:600;padding:7px 9px;border-radius:3px;border:1px solid #D8D2E0;background:#fff;color:var(--tl-ink);cursor:pointer}",
            ".tl-cls .tl-sw{flex:none}",
            ".tl-cls .tl-cnt{margin-left:auto;font-size:11.5px;font-weight:700;opacity:.85}",
            ".tl-cls .tl-key{font-size:10px;font-weight:600;opacity:.6;min-width:10px}",
            ".tl-sw{display:inline-block;width:12px;height:12px;border-radius:2px;border:1px solid rgba(0,0,0,.25)}",
            ".tl-hr{border:0;border-top:1px solid var(--tl-rule);margin:2px 0}",
            ".tl-blist{display:flex;flex-direction:column;gap:4px;max-height:220px;overflow:auto}",
            ".tl-brow{display:flex;align-items:center;gap:6px;padding:3px 4px;border-radius:3px;border:1px solid transparent}",
            ".tl-brow.tl-sel{border-color:var(--tl-purple);background:#F3EEF9}",
            ".tl-brow select{flex:1;min-width:0;font:inherit;font-size:12px;padding:3px 4px;border:1px solid #D8D2E0;border-radius:3px;background:#fff;color:var(--tl-ink)}",
            ".tl-src{font-size:10.5px;color:var(--tl-muted);white-space:nowrap}",
            ".tl-x{appearance:none;width:24px;height:24px;border-radius:3px;border:1px solid #D8D2E0;background:#fff;color:var(--tl-ink);cursor:pointer;line-height:1;padding:0}",
            ".tl-empty{font-size:11.5px;color:var(--tl-muted)}",
            // the Done tick: the only thing that makes a tile count as done
            ".tl-done{display:flex;align-items:flex-start;gap:9px;padding:9px 10px;border-radius:4px;border:1px solid #CFC8D8;background:#fff;cursor:pointer}",
            ".tl-done.tl-on{border-color:#9FD0B3;background:#EAF5EE}",
            ".tl-done input{width:17px;height:17px;margin:1px 0 0;accent-color:#237A4B;flex:none}",
            ".tl-done b{display:block;font-size:12.5px}",
            ".tl-done small{display:block;font-size:11px;color:var(--tl-muted)}",
            ".tl-remark{font:inherit;font-size:12.5px;width:100%;min-height:48px;resize:vertical;border:1px solid #D8D2E0;border-radius:3px;padding:6px 8px;background:#fff;color:var(--tl-ink)}",
            ".tl-lbl{display:block;font-size:10.5px;color:var(--tl-muted);margin-bottom:2px}",
            ".tl-save{font-size:11.5px;color:var(--tl-muted)}",
            ".tl-save.tl-warn{color:#9A3B0A;font-weight:600}",
            // several AIs (16 Nov 2026): the Show ticks, the groups and their chips, a box's "2/3", who drew it, the "?"
            ".tl-root [hidden]{display:none!important}",
            ".tl-btitle{display:flex;align-items:center;gap:2px}",
            ".tl-btitle .tl-sub{margin:0}",
            ".tl-tiers{display:flex;flex-wrap:wrap;align-items:center;gap:6px 12px;font-size:12px}",
            ".tl-tiers .tl-tl{color:var(--tl-muted)}",
            ".tl-tick{display:inline-flex;align-items:center;gap:5px;cursor:pointer}",
            ".tl-tick input{width:15px;height:15px;margin:0;accent-color:var(--tl-purple);cursor:pointer}",
            ".tl-chip{display:inline-block;font-size:11px;font-weight:600;border-radius:999px;padding:1px 8px;border:1px solid #D8D2E0;background:#F3EEF9;color:var(--tl-ink);white-space:nowrap}",
            ".tl-chip.tl-likely,.tl-vt.tl-likely{background:#E3F3E9;color:#1C6B3F;border-color:#A8D9BA}",
            ".tl-chip.tl-maybe,.tl-vt.tl-maybe{background:#FFF2D2;color:#7A4F00;border-color:#EBCB85}",
            ".tl-chip.tl-check,.tl-vt.tl-check{background:#FDE8E8;color:#A12C2C;border-color:#F1B5B5}",
            ".tl-tierh{display:flex;align-items:center;gap:6px;margin-top:4px}",
            ".tl-tierh small{font-size:11.5px;color:var(--tl-muted)}",
            ".tl-tag .tl-vt{display:inline-block;margin-left:5px;padding:0 4px;border-radius:2px;border:1px solid transparent}",
            ".tl-blist{max-height:320px}",
            ".tl-brow{flex-wrap:wrap}",
            ".tl-who{flex:1 0 100%;display:flex;flex-wrap:wrap;gap:2px 10px;font-size:11px;padding:2px 0 0 18px}",
            ".tl-who .tl-no{color:var(--tl-muted)}",
            ".tl-who .tl-diff{color:#9A3B0A}",
            ".tl-why{flex:1 0 100%;font-size:11px;color:var(--tl-muted);padding:0 0 2px 18px;line-height:1.4}",
            ".tl-qw{position:relative;display:inline-flex}",
            ".tl-q{width:20px;height:20px;padding:0;border:0;background:none;display:inline-grid;place-items:center;cursor:help}",
            ".tl-q i{width:14px;height:14px;border-radius:50%;background:#77727f;color:#fff;font:700 10px/14px Roboto,Arial,sans-serif;font-style:normal;text-align:center}",
            ".tl-q:hover i,.tl-q:focus-visible i{background:var(--tl-purple)}",
            ".tl-tip{display:none;position:absolute;top:calc(100% + 2px);left:-120px;z-index:30;width:max-content;max-width:260px;background:#24212B;color:#fff;font-size:12px;font-weight:400;line-height:1.45;padding:8px 10px;border-radius:4px;box-shadow:0 6px 18px rgba(36,33,43,.25);white-space:normal;text-align:left}",
            ".tl-qw:hover .tl-tip,.tl-q:focus + .tl-tip{display:block}",
            ".tl-usenote{font-size:11.5px;color:#8A5A00;line-height:1.35}",

            // 2. Tiles
            ".tl-cap{display:flex;align-items:center;gap:10px;flex-wrap:wrap;background:var(--tl-lav);padding:8px 12px;border-radius:3px 3px 0 0}",
            ".tl-cap-title{font-weight:600;font-size:13px;overflow-wrap:anywhere}",
            ".tl-pills{margin-left:auto;display:flex;gap:6px;flex-wrap:wrap}",
            ".tl-pill{appearance:none;border:1px solid #CDBFE0;background:#fff;color:#4A3F59;font-size:12px;padding:3px 11px;border-radius:999px;cursor:pointer}",
            ".tl-pill[aria-pressed=true]{background:var(--tl-purple);border-color:var(--tl-purple);color:#fff}",
            ".tl-state{font-size:12.5px;padding:7px 12px;border:1px solid var(--tl-rule);border-top:0;color:#7A4E08;background:#FFF6E5}",
            ".tl-state.tl-ok{color:#2F6B45;background:#EAF5EE;border-color:#BFDCC9}",
            ".tl-scroll{overflow-x:auto}",
            ".tl-table{width:100%;border-collapse:collapse;font-size:12.5px}",
            ".tl-table th{text-align:left;font-size:11.5px;font-weight:700;color:var(--tl-purple);padding:7px 8px;border-bottom:1px solid var(--tl-rule);white-space:nowrap}",
            ".tl-table td{padding:6px 8px;border-bottom:1px solid #EEEAF2;vertical-align:top}",
            ".tl-table tbody tr{cursor:pointer}",
            ".tl-table tbody tr:hover td{background:#F7F4FB}",
            ".tl-table tbody tr.tl-cur td{background:#EDE6F6}",
            ".tl-table tbody tr.tl-cur td:first-child{box-shadow:inset 3px 0 0 var(--tl-purple)}",
            ".tl-table td.tl-num{font-variant-numeric:tabular-nums}",
            ".tl-table td.tl-rem{max-width:260px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--tl-muted)}",
            ".tl-st{font-weight:600;white-space:nowrap}",
            ".tl-st-TO_DO{color:#8A5A00}.tl-st-HAS_BOXES,.tl-st-NO_OBJECTS{color:#237A4B}.tl-st-NO_PLANTS{color:#9B95A4;font-weight:500}",
            ".tl-unsaved{color:#9A3B0A;font-weight:700;margin-left:4px}",

            // Find the AI boxes (30 Nov 2026): the picked groups' counts on the photo's tiles, Prev / Next, the Tiles table's
            // pills and AI agree column (the buttons over the photo gave way to What the AIs found, 7 Dec 2026)
            ".tl-legend .tl-l-likely,.tl-nav-dots .tl-nd-likely{background:#22A05A}",
            ".tl-legend .tl-l-maybe,.tl-nav-dots .tl-nd-maybe{background:#F2B227}",
            ".tl-legend .tl-l-check,.tl-nav-dots .tl-nd-check{background:#E5484D}",
            ".tl-cell-tri{position:absolute;left:2px;right:2px;bottom:2px;display:flex;flex-wrap:wrap-reverse;justify-content:flex-end;gap:2px;pointer-events:none}",
            ".tl-tri{font-size:9.5px;line-height:1.2;font-weight:700;border-radius:2px;padding:1px 3px;min-width:13px;text-align:center}",
            ".tl-tri.tl-b-likely{background:#22A05A;color:#fff}",
            ".tl-tri.tl-b-maybe{background:#F2B227;color:#1F1B24}",
            ".tl-tri.tl-b-check{background:#E5484D;color:#fff}",
            ".tl-legend-find{display:contents}",
            ".tl-nav.tl-nav-likely{border-color:#22A05A;color:#14502E;font-weight:600}",
            ".tl-nav.tl-nav-maybe{border-color:#D69A12;color:#5E3D00;font-weight:600}",
            ".tl-nav.tl-nav-check{border-color:#E5484D;color:#7F1F1F;font-weight:600}",
            ".tl-nav.tl-nav-dotted{padding-left:9px;padding-right:9px}",
            ".tl-nav-dots{display:inline-flex;align-items:center;gap:2px;margin:0 5px;vertical-align:-1px}",
            ".tl-nav-dots.tl-nav-dots-end{margin-right:0}",
            ".tl-nav-dots i{display:inline-block;width:8px;height:8px;border-radius:50%;box-shadow:0 0 0 1px rgba(0,0,0,.18)}",
            ".tl-pill-sep{width:1px;align-self:stretch;background:#BFAED6;margin:2px 3px}",
            ".tl-pill.tl-pl-likely::before,.tl-pill.tl-pl-maybe::before,.tl-pill.tl-pl-check::before{content:'';display:inline-block;width:8px;height:8px;border-radius:50%;margin-right:6px}",
            ".tl-pl-likely::before{background:#22A05A}.tl-pl-maybe::before{background:#F2B227}.tl-pl-check::before{background:#E5484D}",
            ".tl-pill.tl-pl-likely[aria-pressed=true]{background:#1C6B3F;border-color:#1C6B3F;color:#fff}",
            ".tl-pill.tl-pl-maybe[aria-pressed=true]{background:#8A5A00;border-color:#8A5A00;color:#fff}",
            ".tl-pill.tl-pl-check[aria-pressed=true]{background:#A12C2C;border-color:#A12C2C;color:#fff}",
            ".tl-pill[aria-pressed=true]::before{box-shadow:0 0 0 1.5px #fff}",
            ".tl-table td.tl-agree{white-space:nowrap}",
            ".tl-agree .tl-chip,.tl-agree .tl-agree-0{display:inline-block;min-width:54px;margin-right:4px;text-align:center}",
            // What the AIs found (7 Dec 2026): a table under the photo
            ".tl-sum{margin-top:12px;border:1px solid var(--tl-rule);border-radius:4px;background:#FBFAFD;padding:8px 10px 9px}",
            ".tl-sum-h{display:flex;align-items:center;gap:2px;margin-bottom:2px}",
            ".tl-sum-h .tl-sub{margin:0}",
            ".tl-sum .tl-tip{left:-8px;max-width:300px}",
            // the AI switch (11 Dec 2026): All AIs, or one AI's boxes only - the Tiles table pills' look, a size smaller
            ".tl-aisw{display:flex;flex-wrap:wrap;gap:5px;margin:5px 0 4px}",
            ".tl-aib{appearance:none;border:1px solid #CDBFE0;background:#fff;color:#4A3F59;font-size:12px;line-height:1.35;padding:2px 10px;border-radius:999px;cursor:pointer;white-space:nowrap}",
            ".tl-aib:hover:not(:disabled){background:#F3EEF9}",
            ".tl-aib[aria-pressed=true],.tl-aib[aria-pressed=true]:hover:not(:disabled){background:var(--tl-purple);border-color:var(--tl-purple);color:#fff}",
            ".tl-aib-n{margin-left:5px;font-weight:700;font-variant-numeric:tabular-nums}",
            ".tl-sumt{width:100%;border-collapse:collapse;font-size:12.5px;font-variant-numeric:tabular-nums}",
            ".tl-sumt th,.tl-sumt td{padding:3px 4px;text-align:center;vertical-align:middle;font-weight:400}",
            ".tl-sumt thead th{font-size:11.5px;font-weight:700;border-bottom:1px solid var(--tl-rule);padding:4px 4px 5px;white-space:nowrap;cursor:default}",
            ".tl-sumt thead th small{display:block;font-size:10.5px;font-weight:400;color:var(--tl-muted);line-height:1.2}",
            ".tl-sumt .tl-sum-d{text-align:left;width:44%;padding-left:2px}",
            ".tl-sumt thead .tl-sum-d,.tl-sumt thead .tl-sum-tot{vertical-align:bottom}",
            ".tl-sum-kl{display:inline-flex;align-items:center;gap:4px}",
            ".tl-sd{display:inline-block;width:9px;height:9px;border-radius:50%;flex:none}",
            ".tl-sd-likely,.tl-sum-bar .tl-sb-likely{background:#22A05A}",
            ".tl-sd-maybe,.tl-sum-bar .tl-sb-maybe{background:#F2B227}",
            ".tl-sd-check,.tl-sum-bar .tl-sb-check{background:#E5484D}",
            ".tl-sumt tbody tr+tr>*{border-top:1px solid #EEEAF2}",
            ".tl-sumt tfoot tr>*{border-top:1px solid var(--tl-rule)}",
            ".tl-sumt tr.tl-sum-on>*{background:#F3EEF9}",
            ".tl-sum-dn{appearance:none;display:flex;align-items:center;gap:7px;border:0;background:none;padding:3px 2px 1px;cursor:pointer;color:var(--tl-ink);font-weight:600;text-align:left;width:100%;border-radius:3px}",
            ".tl-sum-dn .tl-sw{flex:none}",
            ".tl-sum-dn:hover:not(:disabled) .tl-sum-name{text-decoration:underline;text-underline-offset:2px}",
            ".tl-sum-dn[aria-pressed=true] .tl-sum-name{color:var(--tl-purple)}",
            ".tl-sum-all .tl-sum-dn{font-weight:700}",
            ".tl-sumt .tl-sum-dn:disabled{opacity:1;cursor:default;font-weight:400;color:var(--tl-muted)}",
            ".tl-sum-bar{display:flex;gap:2px;height:4px;margin:3px 6px 3px 21px;border-radius:2px;overflow:hidden}",
            ".tl-sum-all .tl-sum-bar{margin-left:2px}",
            ".tl-sum-bar i{display:block;flex:1 1 0;min-width:3px}",
            ".tl-sumn{appearance:none;border:1px solid transparent;background:none;border-radius:999px;min-width:40px;padding:2px 8px;cursor:pointer;color:var(--tl-ink);font-weight:600;font-size:12.5px;line-height:1.35}",
            ".tl-sumn:hover{background:#F1ECF7;border-color:#CFC8D8}",
            ".tl-sumn.tl-sk-likely[aria-pressed=true]{background:#E3F3E9;border-color:#22A05A;box-shadow:inset 0 0 0 1px #22A05A;color:#14502E}",
            ".tl-sumn.tl-sk-maybe[aria-pressed=true]{background:#FFF2D2;border-color:#D69A12;box-shadow:inset 0 0 0 1px #D69A12;color:#5E3D00}",
            ".tl-sumn.tl-sk-check[aria-pressed=true]{background:#FDE8E8;border-color:#E5484D;box-shadow:inset 0 0 0 1px #E5484D;color:#7F1F1F}",
            ".tl-sumn.tl-sk-all[aria-pressed=true]{background:#F3EEF9;border-color:var(--tl-purple);box-shadow:inset 0 0 0 1px var(--tl-purple);color:var(--tl-purple)}",
            ".tl-sum-tot .tl-sumn{font-weight:700}",
            ".tl-sum-all .tl-sumn{font-weight:700}",
            ".tl-sum-0{color:#B5AFBD}",
            ".tl-sum-note{margin-top:7px;font-size:11.5px;color:var(--tl-muted);line-height:1.45}",
            ".tl-sum-clear{appearance:none;border:0;background:none;padding:0;color:var(--tl-purple);font-weight:600;font-size:11.5px;cursor:pointer;text-decoration:underline;text-underline-offset:2px}",
            ".tl-sum-also{margin-top:3px;font-size:11px;color:var(--tl-muted)}",
            ".tl-fcls,.tl-fai{appearance:none;display:inline-flex;align-items:center;gap:5px;border:1px solid var(--tl-purple);background:#F3EEF9;color:var(--tl-ink);border-radius:999px;padding:2px 9px 2px 9px;cursor:pointer;font-size:11.5px;font-weight:600;line-height:1.3;white-space:nowrap;max-width:100%}",
            ".tl-fcls:hover,.tl-fai:hover{background:#EAE2F4}",
            ".tl-fcls .tl-sw{width:10px;height:10px;flex:none}",
            ".tl-fcls-o{font-weight:400;color:var(--tl-muted)}",
            ".tl-fcls-n{overflow:hidden;text-overflow:ellipsis}",
            ".tl-fcls-x{font-size:13px;line-height:1;margin-left:1px;font-weight:400}",
            ".tl-pills .tl-fcls,.tl-pills .tl-fai{align-self:center;font-size:12px;padding:3px 10px}",

            "@media (max-width:1199.98px){.tl-sec{grid-template-columns:minmax(0,1fr) minmax(0,1.2fr)}.tl-sec>.tl-panel{grid-column:1/-1}}",
            "@media (max-width:767.98px){.tl-sec{grid-template-columns:minmax(0,1fr)}.tl-canvas{max-width:100%}.tl-pill,.tl-nav,.tl-cls,.tl-x,.tl-zb{min-height:40px}.tl-x{width:40px}}",

            // Manage classes
            ".tl-mask{position:fixed;inset:0;z-index:100000;background:rgba(20,16,28,.45);display:flex;align-items:flex-start;justify-content:center;padding:64px 16px 16px;overflow:auto;font-size:13px;color:#1F1B24}",
            ".tl-mask *{box-sizing:border-box}",
            ".tl-dlg{background:#fff;border-radius:6px;box-shadow:0 18px 50px rgba(20,10,40,.3);width:min(760px,100%);display:flex;flex-direction:column;border-top:3px solid #6E45A8}",
            ".tl-dlg-top{display:flex;align-items:center;gap:10px;padding:12px 16px;border-bottom:1px solid #E1DCE8}",
            ".tl-dlg-top h2{margin:0;font-size:14px;font-weight:600;flex:1}",
            ".tl-dlg-body{padding:12px 16px;display:flex;flex-direction:column;gap:10px}",
            ".tl-dlg-intro{margin:0;font-size:12px;color:#4A4352}",
            ".tl-dlg-card{border:1px solid #E1DCE8;border-radius:4px}",
            ".tl-dlg-cap{display:flex;align-items:center;justify-content:space-between;gap:10px;background:#DDD0EC;padding:7px 10px;font-weight:600}",
            ".tl-add{appearance:none;border:0;background:#6E45A8;color:#fff;font-size:12px;font-weight:600;padding:5px 10px;border-radius:4px;cursor:pointer}",
            ".tl-ctab{width:100%;border-collapse:collapse;font-size:12.5px}",
            ".tl-ctab th{text-align:left;font-size:11.5px;color:#6E45A8;font-weight:700;padding:6px 8px;border-bottom:1px solid #E1DCE8;white-space:nowrap}",
            ".tl-ctab td{padding:6px 8px;border-bottom:1px solid #EEEAF2;vertical-align:middle}",
            ".tl-ctab input[type=text]{font:inherit;font-size:12.5px;width:100%;min-width:90px;padding:5px 7px;border:1px solid #D8D2E0;border-radius:3px;color:#1F1B24;background:#fff}",
            ".tl-ctab input[type=text]:disabled{background:#F3F1F6;color:#6B6475}",
            ".tl-ctab input[type=checkbox]{width:15px;height:15px}",
            ".tl-seq{display:flex;align-items:center;gap:4px;font-weight:700}",
            ".tl-mv{appearance:none;border:1px solid #D8D2E0;background:#fff;border-radius:3px;font-size:9px;line-height:1;padding:3px 4px;cursor:pointer;color:#1F1B24}",
            ".tl-colour{position:relative}",
            ".tl-swbtn{appearance:none;display:inline-flex;align-items:center;gap:6px;border:1px solid #D8D2E0;background:#fff;border-radius:3px;padding:4px 7px;cursor:pointer;color:#1F1B24}",
            ".tl-swbtn .tl-sw{width:16px;height:16px}",
            ".tl-pop{position:absolute;z-index:2;top:100%;left:0;margin-top:3px;background:#fff;border:1px solid #D8D2E0;border-radius:4px;box-shadow:0 8px 20px rgba(20,10,40,.18);padding:6px;display:grid;grid-template-columns:repeat(5,22px);gap:5px}",
            ".tl-pop button{appearance:none;width:22px;height:22px;border-radius:3px;border:1px solid rgba(0,0,0,.25);cursor:pointer;padding:0}",
            ".tl-pop button[aria-pressed=true]{box-shadow:0 0 0 2px #fff,0 0 0 4px #6E45A8}",
            ".tl-used{font-variant-numeric:tabular-nums;color:#4A4352}",
            ".tl-dlg-note{font-size:11.5px;color:#6B6475;padding:8px 10px}",
            ".tl-dlg-msg{font-size:12.5px;color:#9A3B0A;background:#FDF3EC;border:1px solid #F0CDB4;border-radius:3px;padding:7px 10px}",
            ".tl-dlg-foot{display:flex;justify-content:flex-end;gap:8px;padding:12px 16px;border-top:1px solid #E1DCE8}",
            ".tl-btn{appearance:none;font-size:12.5px;font-weight:600;padding:7px 14px;border-radius:4px;border:1px solid #CFC8D8;background:#fff;color:#1F1B24;cursor:pointer}",
            ".tl-btn.tl-primary{background:#6E45A8;border-color:#6E45A8;color:#fff}",
            ".tl-close{appearance:none;border:1px solid #D8D2E0;background:#fff;border-radius:3px;width:28px;height:28px;cursor:pointer;color:#1F1B24}"
        ].join("\n");
        document.head.appendChild(el("style", { id: CSS_ID, text: css }));
    }

    // ---- public: mount / isMounted / saveAll ------------------------------------------------
    function mount(elementId, version, json, dotnetRef, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            // The BO may call before Blazor has drawn the Literal; wait up to ~3 seconds for it.
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { mount(elementId, version, json, dotnetRef, tries + 1); }, 50);
            return;
        }

        var old = mounts[elementId];
        if (old && old.version === version && old.root) {
            // Same data as on screen. If Blazor redrew the page and took our elements with it, put them
            // back as they were - with the labeller's unsaved work - rather than rebuilding from the data.
            if (!host.contains(old.root)) reattach(host, old.root);
            return;
        }

        var data = parse(json);
        if (!data) return;

        injectCss();
        if (old) closeModal(old);

        var header = data.header || {};
        var m = {
            elementId: elementId,
            version: version,
            ref: dotnetRef,
            readOnly: !!data.readOnly,
            header: {
                runNo: trim(header.runNo), file: trim(header.file), useCase: trim(header.useCase),
                status: trim(header.status) || "TO_DO", progress: trim(header.progress),
                aiModel: trim(header.aiModel)       // e.g. "gpt-5.6-sol + gemini-4-argon:zoom + qwen3.8-flash:zoom"
            },
            photo: data.photo || {},
            grid: data.grid || {},
            classes: [],
            tiles: [],
            byNo: {},
            seq: 0,
            filter: "all",
            levels: { likely: false, maybe: false, check: false },   // Find the AI boxes: the groups picked (3/3, 2/3, 1/3)
            findCls: null,   // What the AIs found (7 Dec 2026): Find counts only this defect's boxes (a class code); null = every defect
            ai: null,        // its AI switch (11 Dec 2026): Find counts only the boxes this AI drew (an AI of m.ais); null = All AIs
            selected: null,
            drag: null,
            cache: new Map(),
            loading: {},
            chain: Promise.resolve(),
            failed: {},
            saving: 0,
            timers: {},
            zoom: { z: 1, fx: 0, fy: 0 },   // the open tile's zoom; fx, fy = where the zoomed layer sits, as shares of the frame
            pan: null
        };
        setClasses(m, data.classes);

        (data.tiles || []).forEach(function (t) {
            var tile = {
                no: parseInt(t.no, 10), row: parseInt(t.row, 10) || 1, col: parseInt(t.col, 10) || 1,
                w: parseInt(t.w, 10) || 640, h: parseInt(t.h, 10) || 640,
                status: normStatus(t.status), remark: t.remark || "", undo: [], use: allUse(),
                boxes: (t.boxes || []).map(function (b) {
                    var note = normSrc(b.src) === "PERSON" ? null : noteOf(b.ai);
                    // spot: a box from the AIs, its spot for Compare AIs (the server's TRN_LABEL_BOX.RSRV_CHAR_3, 23 Nov 2026)
                    return { id: ++m.seq, cls: trim(b.cls), box: boxOf(b.box), src: normSrc(b.src), ai: note ? trim(b.ai) : "", note: note, spot: note ? trim(b.spot) : "",
                             out: !!note && normSrc(b.src) === "AI" && b.out === true };
                }).filter(function (b) { return b.box; })
            };
            // the tile's Use ticks, from the boxes the server has left out (a group with one is unticked)
            tile.boxes.forEach(function (b) {
                if (b.out) tile.use[tierOf(b)] = false;
                delete b.out;
            });
            tile.saved = snap(tile);
            m.tiles.push(tile);
            m.byNo[tile.no] = tile;
        });
        m.tiles.sort(function (a, b) { return a.no - b.no; });
        // a photo several AIs labelled: the Use ticks (each tile has its own, see allUse)
        m.tiered = m.tiles.some(function (t) { return t.boxes.some(function (b) { return !!b.note; }); });
        m.aiOf = aiOf(m);   // how many AIs were asked: the Find buttons' 3/3, 2/3, 1/3
        m.ais = aiListOf(m);   // the photo's AIs in their order (and m.aiZoom: how each looked)

        // Where to start: where the labeller was (a redraw of the same photo), else the first tile still
        // to do, else the first tile.
        var keep = old && old.header && old.header.runNo === m.header.runNo ? old : null;
        if (keep) {
            m.filter = keep.filter;
            m.ai = keep.ai && m.ais.indexOf(keep.ai) >= 0 ? keep.ai : null;   // the AI switch, while the photo has that AI
            setPick(m, keep.levels, keep.findCls);
            m.drawCls = keep.drawCls;
        }
        var start = keep && m.byNo[keep.current] ? keep.current : null;
        if (start == null) {
            var todo = m.tiles.filter(function (t) { return t.status === T_TODO; })[0];
            start = todo ? todo.no : (m.tiles[0] ? m.tiles[0].no : null);
        }
        m.current = start;
        if (!m.drawCls || !activeClass(m, m.drawCls)) m.drawCls = firstActive(m);

        mounts[elementId] = m;
        lastId = elementId;
        if (old && old.root && old.root.parentNode) old.root.parentNode.removeChild(old.root);
        build(host, m);
    }

    function isMounted(elementId, version) {
        var m = mounts[elementId];
        var host = document.getElementById(elementId);
        if (!(m && m.version === version && m.root && host)) return false;
        if (!host.contains(m.root)) reattach(host, m.root);
        return host.contains(m.root);
    }

    // Our drawn screen goes back into the (possibly new) Literal element, and nothing else of ours stays
    // there - there must never be two copies with buttons that act on different data.
    function reattach(host, root) {
        Array.prototype.slice.call(host.children).forEach(function (c) {
            if (c !== root && c.classList && c.classList.contains("tl-root")) host.removeChild(c);
        });
        host.appendChild(root);
    }

    // The title bar's Save: everything not saved yet goes to the server, one request after any already on
    // the way. It marks nothing done - only the Done tick does - and says how many tiles are left (left), so
    // the BO can tell the labeller how far the photo is from training.
    function saveAll(elementId) {
        var m = mounts[elementId];
        if (!m) return Promise.resolve(JSON.stringify({ ok: false, saved: 0, message: "Nothing is loaded yet." }));
        if (m.readOnly) return Promise.resolve(JSON.stringify({ ok: false, readOnly: true, saved: 0, message: "You can only view these labels, so nothing was saved." }));
        endDrag(m, true);
        repaint(m);
        return flush(m).then(function (r) {
            r.left = counts(m).todo;
            return JSON.stringify(r);
        });
    }

    // ---- state ------------------------------------------------------------------------------
    function cur(m) { return m.byNo[m.current] || null; }

    function setClasses(m, list) {
        m.classes = (list || []).map(function (c, i) {
            return {
                code: trim(c.code), name: trim(c.name) || trim(c.code),
                colour: /^#[0-9a-f]{6}$/i.test(trim(c.colour)) ? trim(c.colour).toUpperCase() : PALETTE[i % PALETTE.length],
                active: c.active !== false, used: parseInt(c.used, 10) || 0
            };
        }).filter(function (c) { return c.code; });
        m.classBy = {};
        m.classes.forEach(function (c) { m.classBy[c.code] = c; });
    }

    function classOf(m, code) {
        return m.classBy[code] || { code: code, name: code, colour: "#999999", active: false, used: 0 };
    }
    function activeClass(m, code) { var c = m.classBy[code]; return c && c.active ? c : null; }
    function activeClasses(m) { return m.classes.filter(function (c) { return c.active; }); }
    function firstActive(m) { var a = activeClasses(m); return a.length ? a[0].code : null; }

    // After an edit: a done tile follows its boxes (Has boxes / No objects); a tile still to do stays to do
    // until the labeller ticks Done.
    function settle(tile) {
        if (tile.status === T_TODO) return;
        tile.status = inUseOf(tile).length ? T_BOXES : (tile.status === T_PLANTS ? T_PLANTS : T_NONE);
    }

    function pushUndo(tile, state) {
        tile.undo.push(state || { boxes: copyBoxes(tile.boxes), status: tile.status, use: copyUse(tile.use) });
        if (tile.undo.length > UNDO_DEPTH) tile.undo.shift();
    }

    function undo(m) {
        var tile = cur(m);
        if (m.readOnly || !tile || !tile.undo.length) return;
        var s = tile.undo.pop();
        tile.boxes = s.boxes;
        tile.status = s.status;
        if (s.use) tile.use = s.use;   // (a move's undo carries none: the tile's ticks stay)
        m.selected = null;
        changed(m);
    }

    function findBox(tile, id) {
        if (!tile) return null;
        for (var i = 0; i < tile.boxes.length; i++) if (tile.boxes[i].id === id) return tile.boxes[i];
        return null;
    }

    // done = every tile that isn't to do: ticked Done (Has boxes / No objects) or set aside as Nothing to check.
    function counts(m) {
        var c = { all: m.tiles.length, todo: 0, done: 0, boxCount: 0 };
        m.tiles.forEach(function (t) {
            if (t.status === T_TODO) c.todo++;
            else c.done++;
            c.boxCount += used(m, t).length;
        });
        return c;
    }

    function progressText(m) {
        var c = counts(m);
        return c.done + " / " + c.all + " · " + c.boxCount + (c.boxCount === 1 ? " box" : " boxes");
    }

    function matchesFilter(m, t) {
        if (m.filter === "todo") return t.status === T_TODO;
        if (m.filter === "done") return t.status !== T_TODO;
        var picks = levels(m);
        if (picks.length) return hasPicked(m, t, picks);
        return true;
    }

    // Find the AI boxes (30 Nov 2026): a tile's boxes in use per group - Likely (3/3), Maybe (2/3), Check (1/3), as the
    // tile's other counts (a deleted box, or one its unticked Use group leaves out, doesn't count). What the AIs found
    // (7 Dec 2026; it took over from the buttons over the photo) and the Tiles table's pills are one pick (m.levels, and
    // m.findCls for one defect), each group on or off by itself: with any on, the tiles show their counts of those groups,
    // the table lists the tiles with any of them, and Prev / Next jump between those tiles.
    // Nothing here changes a box, a tick or what is saved.
    function levels(m) { return m.tiered && m.levels ? TIERS.filter(function (k) { return m.levels[k]; }) : []; }
    function noLevels() { return { likely: false, maybe: false, check: false }; }
    // The pick: the groups (m.levels), the defect (m.findCls, null = every defect) and the AI (m.ai, null = All AIs: the AI
    // switch, 11 Dec 2026). setPick is the one place the groups and the defect are set - with no group left, the defect
    // goes too; clearPick lets go of both. Neither touches the AI: only the switch, its chip in the Tiles table and another
    // photo change it.
    function setPick(m, want, cls) {
        var on = noLevels(), any = false;
        TIERS.forEach(function (k) { on[k] = !!(want && want[k]); if (on[k]) any = true; });
        m.levels = on;
        m.findCls = any && cls ? cls : null;
    }
    function clearPick(m) { setPick(m, null, null); }
    // What the pick counts: {cls, ai} - one defect's boxes, one AI's boxes (null: every one)
    function pickOf(m) { return { cls: m.findCls || null, ai: m.ai || null }; }
    // Is a box one the filter counts? A box is an AI's when that AI is in its note - also when it called it something else
    // (=cls): it counts under the box's own name, in its group, as every count does.
    function boxOfPick(b, f) {
        if (!f) return true;
        if (f.cls && b.cls !== f.cls) return false;
        return !f.ai || (!!b.note && b.note.ais.some(function (x) { return x.ai === f.ai; }));
    }
    // A tile's AI boxes in use per group: all of them, or (f, see pickOf) only the pick's
    function groupCounts(m, t, f) {
        var c = { likely: 0, maybe: 0, check: 0 };
        if (m.tiered && t) used(m, t).forEach(function (b) { var k = tierOf(b); if (k && boxOfPick(b, f)) c[k]++; });
        return c;
    }
    function hasPicked(m, t, picks) { var tc = groupCounts(m, t, pickOf(m)); return picks.some(function (k) { return tc[k] > 0; }); }
    // How many AIs were asked: the photo's notes say it ("2/3" = 3).
    function aiOf(m) {
        var of = 0;
        m.tiles.forEach(function (t) { t.boxes.forEach(function (b) { if (b.note && b.note.of > of) of = b.note.of; }); });
        return of || 3;
    }
    // The photo's AIs in their order - one list per photo (m.ais), made when it is drawn: from its AI model text ("gpt-5.6-sol +
    // gemini-4-argon:zoom + qwen3.8-flash:zoom": ":zoom" = it looked at 4 close-ups, a "provider/" before a name is dropped,
    // GPT's part is its deployment's name), trusted only when it names every AI the boxes' notes name; otherwise the AIs the
    // notes name, in the order first met. m.aiZoom: how each looked, from a trusted text (unknown otherwise).
    function aiListOf(m) {
        var seen = [], head = [], zoom = {};
        m.tiles.forEach(function (t) {
            t.boxes.forEach(function (b) {
                if (b.note) b.note.ais.forEach(function (x) { if (seen.indexOf(x.ai) < 0) seen.push(x.ai); });
            });
        });
        trim(m.header.aiModel).split(" + ").forEach(function (p) {
            p = trim(p);
            var z = /:zoom$/.test(p);
            p = trim(p.replace(/:zoom$/, "").split("/").pop());
            if (!p) return;
            p = AI_NAMES[p] ? p : /^gpt/i.test(p) ? "gpt" : p;
            if (head.indexOf(p) >= 0) return;
            head.push(p);
            zoom[p] = z;
        });
        var trusted = head.length > 0 && seen.every(function (ai) { return head.indexOf(ai) >= 0; });
        m.aiZoom = trusted ? zoom : {};
        return trusted ? head : seen;
    }
    // A group's name in numbers: 3 AIs 3/3, 2/3, 1/3; 4 AIs 4/4, 2-3/4, 1/4; 2 AIs 2/2, 1/2 (no Maybe: see levelShown).
    function levelText(m, k) {
        var of = m.aiOf || 3;
        if (k === "likely") return of + "/" + of;
        if (k === "check") return "1/" + of;
        return maybeText(of) + "/" + of;
    }
    // Maybe's "how many agree": 3 AIs 2, 4 AIs 2–3, 5 AIs 2–4 (Compare AIs' key says it too)
    function maybeText(of) { return of === 3 ? "2" : "2–" + (of - 1); }
    // The groups picked in numbers, "2/3 or 1/3"
    function orText(m, picks) { return listText(picks.map(function (k) { return levelText(m, k); })).replace(/ and ([^ ]+)$/, " or $1"); }
    // What the pick shows, in words: "Qwen's Pest damage 2/3 or 1/3"
    function pickText(m, picks) {
        return (m.ai ? aiName(m.ai) + "'s " : "") + (m.findCls ? classOf(m, m.findCls).name + " " : "") + orText(m, picks);
    }
    function levelShown(m, k) { return k !== "maybe" || (m.aiOf || 3) >= 3; }
    function levelTiles(m, k) { var f = pickOf(m); return m.tiles.filter(function (t) { return groupCounts(m, t, f)[k] > 0; }).length; }
    function refind(m) {
        paintCells(m);
        paintTitle(m);
        paintTable(m);
        prefetch(m, neighbour(m, 1));
    }
    // All / To do / Done in the Tiles table: that status, and every group off (the AI picked stays)
    function setFilter(m, f) {
        m.filter = f;
        clearPick(m);
        refind(m);
    }
    // 3/3, 2/3, 1/3 - the Tiles table's pills: on, or off again when it is on; the others (and the picked defect) stay
    function toggleLevel(m, k) {
        if (!LEVELS[k] || !m.levels || !m.tiered) return;
        m.levels[k] = !m.levels[k];
        setPick(m, m.levels, m.findCls);   // the last group off lets go of the defect too
        m.filter = "all";
        refind(m);
    }

    // The AI switch (11 Dec 2026, the user's design): All AIs, or one AI - then everything the pick drives counts only the
    // boxes that AI drew: What the AIs found's numbers, the tiles' coloured counts, Prev / Next (Compare AIs' too), the
    // Tiles table's list and pills, the line under the table. The numbers picked stay where this AI has such boxes too
    // (a group it has none of is let go); with none left, nothing is picked. The AI picked again: nothing changes.
    function pickAi(m, ai) {
        ai = ai || null;
        if (!m.tiered || (ai && m.ais.indexOf(ai) < 0) || ai === (m.ai || null)) return;
        m.ai = ai;
        var f = pickOf(m), keep = noLevels();
        levels(m).forEach(function (k) { keep[k] = m.tiles.some(function (t) { return groupCounts(m, t, f)[k] > 0; }); });
        setPick(m, keep, m.findCls);
        refind(m);
    }

    // What the AIs found (7 Dec 2026, the user's design): the photo's AI boxes per defect and group - the same boxes and
    // groups Find counts, so the two never disagree: a deleted box, or one its tile's unticked Use group leaves out,
    // doesn't count; a renamed AI box counts under its new name, in its group. Rows: the active classes in Manage
    // classes order, then any other class the AIs' boxes have (rows never jump while labelling; only numbers change).
    // Boxes people drew aren't the AIs': they are only counted for the line under the table.
    // With an AI picked (the AI switch, 11 Dec 2026) the numbers are that AI's boxes (boxOfPick); the rows stay those of
    // every AI's boxes, so switching never moves a row. perAi: each AI's boxes in use, for the switch.
    function summaryOf(m) {
        var by = {}, had = {}, all = sumRow(""), person = 0, other = 0, perAi = {}, f = { cls: null, ai: m.ai || null };
        m.tiles.forEach(function (t) {
            used(m, t).forEach(function (b) {
                var k = tierOf(b);
                if (!k) {
                    if (b.src === "PERSON") person++; else other++;
                    return;
                }
                had[b.cls] = true;
                var drew = [];
                b.note.ais.forEach(function (x) {
                    if (drew.indexOf(x.ai) >= 0) return;
                    drew.push(x.ai);
                    perAi["@" + x.ai] = (perAi["@" + x.ai] || 0) + 1;
                });
                if (!boxOfPick(b, f)) return;
                var r = by[b.cls] || (by[b.cls] = sumRow(b.cls));
                [r, all].forEach(function (x) {
                    x.c[k]++;
                    x.n++;
                    x.tiles[k][t.no] = true;
                    x.tiles.any[t.no] = true;
                });
            });
        });
        var rows = [], seen = {};
        m.classes.forEach(function (c) {
            if (!c.active && !had[c.code]) return;
            rows.push(by[c.code] || sumRow(c.code));
            seen[c.code] = true;
        });
        Object.keys(had).sort().forEach(function (code) { if (!seen[code]) rows.push(by[code] || sumRow(code)); });
        return { rows: rows, all: all, person: person, other: other, perAi: perAi };
    }
    function sumRow(code) {
        return { code: code, n: 0, c: { likely: 0, maybe: 0, check: 0 }, tiles: { likely: {}, maybe: {}, check: {}, any: {} } };
    }
    // the groups a click picks: one group, or (a defect's name or total) every group the row has
    function sumWant(m, row, k) {
        var want = noLevels();
        if (LEVELS[k]) want[k] = row.c[k] > 0;
        else TIERS.forEach(function (x) { want[x] = levelShown(m, x) && row.c[x] > 0; });
        return want;
    }
    function samePick(m, cls, want) {
        return (m.findCls || "") === cls && TIERS.every(function (x) { return !!(m.levels && m.levels[x]) === !!want[x]; });
    }
    // A click on a number shows that defect's boxes of that group on the photo: their numbers on the tiles, Prev / Next
    // jump between those tiles, the Tiles table lists them. Each number is on or off by itself: more numbers in the same
    // line add to what is shown (2/3 and 1/3 together, as the old buttons did); a number in another line starts again.
    // A defect's name or total shows every group it has (again: off). The All defects line = every defect (= the old
    // 3/3 · 2/3 · 1/3 buttons). Nothing here changes a box, a Use tick or what is saved.
    function pickSummary(m, cls, k) {
        if (!m.tiered) return;
        cls = cls || "";
        var s = summaryOf(m);
        var row = cls ? s.rows.filter(function (r) { return r.code === cls; })[0] : s.all;
        if (!row) return;
        var mine = (m.findCls || "") === cls && levels(m).length > 0;   // the line the photo shows now
        var want;
        if (LEVELS[k]) {
            if (!row.c[k]) return;
            want = mine ? { likely: !!m.levels.likely, maybe: !!m.levels.maybe, check: !!m.levels.check } : noLevels();
            want[k] = !want[k];
        } else {
            want = sumWant(m, row, "all");
            if (mine && samePick(m, cls, want)) want = noLevels();
        }
        m.filter = "all";
        setPick(m, want, cls);   // nothing wanted: nothing picked
        refind(m);
    }

    // Prev / Next walk the tiles in order, stepping over the tiles set aside as Nothing to check - and, with groups picked
    // (Find the AI boxes), over the tiles without any of their boxes. Compare AIs' Prev / Next use it too.
    function neighbour(m, dir) {
        var i = m.tiles.indexOf(cur(m)), picks = levels(m);
        for (var j = i + dir; j >= 0 && j < m.tiles.length; j += dir) {
            var t = m.tiles[j];
            if (t.status === T_PLANTS) continue;
            if (picks.length && !hasPicked(m, t, picks)) continue;
            return t.no;
        }
        return null;
    }

    // ---- drawing ----------------------------------------------------------------------------
    function build(host, m) {
        var root = el("div", { cls: "tl-root" });
        m.root = root;

        root.appendChild(el("div", { cls: "tl-h", text: "1. Image & tiles" }));
        if (m.readOnly) root.appendChild(el("div", { cls: "tl-banner", text: "View only — you don't have permission to change labels." }));
        root.appendChild(el("div", { cls: "tl-sec" }, [buildOverview(m), buildTile(m), buildPanel(m)]));

        root.appendChild(el("div", { cls: "tl-h", text: "2. Tiles" }));
        root.appendChild(buildCaption(m));
        m.stateLine = el("div", { cls: "tl-state", role: "status" });
        root.appendChild(m.stateLine);
        m.tbody = el("tbody");
        root.appendChild(el("div", { cls: "tl-scroll" }, [el("table", { cls: "tl-table" }, [
            el("thead", {}, [el("tr", {}, ["Tile", "Row", "Col", "Boxes", "Labels"].concat(m.tiered ? ["AI agree"] : [], ["Remark", "Status"]).map(function (h) { return el("th", { text: h }); }))]),
            m.tbody
        ])]));

        root.addEventListener("click", function (e) { onClick(m, e); });
        root.addEventListener("input", function (e) { onInput(m, e); });
        root.addEventListener("change", function (e) { onChange(m, e); });
        root.addEventListener("keydown", function (e) { onRowKey(m, e); });
        root.addEventListener("mouseover", function (e) { onHover(m, e, true); });
        root.addEventListener("mouseout", function (e) { onHover(m, e, false); });
        root.addEventListener("pointerdown", function () { lastId = m.elementId; }, true);

        reattach(host, root);
        repaint(m);
        showTile(m);
        prefetch(m, neighbour(m, 1));
    }

    function buildOverview(m) {
        var cols = Math.max(parseInt(m.grid.cols, 10) || 1, 1), rows = Math.max(parseInt(m.grid.rows, 10) || 1, 1);
        var frame = el("div", { cls: "tl-ovframe" });
        if (m.photo.img) {
            frame.appendChild(el("img", { src: m.photo.img, alt: "Full image: " + (m.header.file || "photo") }));
        } else {
            frame.style.aspectRatio = (parseInt(m.grid.imgW, 10) || 4) + " / " + (parseInt(m.grid.imgH, 10) || 3);
            frame.appendChild(el("div", { cls: "tl-noimg", text: m.photo.error ? "Full image not available: " + m.photo.error : "Full image not available" }));
        }
        var layer = el("div", { cls: "tl-cells" });
        m.cells = {};
        m.tiles.forEach(function (t) {
            var c = el("button", { type: "button", cls: "tl-cell", "data-act": "tile", "data-no": String(t.no) });
            c.style.left = pct((t.col - 1) / cols);
            c.style.top = pct((t.row - 1) / rows);
            c.style.width = pct(1 / cols);
            c.style.height = pct(1 / rows);
            var n = el("span", { cls: "tl-cell-n", text: String(t.no) });
            var b = el("span", { cls: "tl-cell-b" });
            var ck = el("span", { cls: "tl-cell-ck", text: "✓" });
            var tri = el("span", { cls: "tl-cell-tri", hidden: true });   // Find the AI boxes: a count per picked group
            c.appendChild(n);
            c.appendChild(b);
            c.appendChild(ck);
            c.appendChild(tri);
            m.cells[t.no] = { el: c, badge: b, check: ck, trio: tri };
            layer.appendChild(c);
        });
        frame.appendChild(layer);

        var legend = el("div", { cls: "tl-legend", "aria-hidden": "true" }, [
            el("span", {}, [el("i", { cls: "tl-l-todo" }), "To do"]),
            el("span", {}, [el("i", { cls: "tl-l-done" }), "Done (ticked)"]),
            el("span", {}, [el("i", { cls: "tl-l-plants" }), "Nothing to check"])
        ]);
        m.findLegend = el("span", { cls: "tl-legend-find", hidden: true });
        legend.appendChild(m.findLegend);
        var title = el("span", { cls: "tl-sub" }, ["Full image · ", el("b", { text: cols + "×" + rows + " tiles" })]);
        // What the AIs found (7 Dec 2026, the user's design): the photo's AI boxes per defect and group, under the photo
        // (paintSummary). It took over from the Find AI boxes buttons that sat over the photo (30 Nov): its numbers pick
        // what the photo shows and where Prev / Next jump.
        m.sumBox = buildSummary(m);
        return el("div", { cls: "tl-ovcol" }, [title, frame, legend, m.sumBox]);
    }

    // What the AIs found's fixed parts, made once: its title and "?", a place for the switch and the table (drawn again on
    // every change: paintSummary), the status line under them (11 Dec 2026: made once, only its words change) and the line
    // about boxes it doesn't count. The box itself can take the focus, for when the control that had it goes away.
    function buildSummary(m) {
        var box = el("section", { cls: "tl-sum", "aria-label": "What the AIs found on this photo", tabindex: "-1", hidden: true });
        if (!m.tiered) return box;
        var of = m.aiOf || 3;
        box.appendChild(el("div", { cls: "tl-sum-h" }, [
            el("span", { cls: "tl-sub", text: "What the AIs found" }),
            tipOf("What the AIs found", "Every AI box on this photo by defect, and how many of the " + of + " AIs agree on it: " +
                levelText(m, "likely") + " = all of them drew it and gave it the same name" +
                (of >= 3 ? ", " + levelText(m, "maybe") + " = more than one did" : "") + ", " + levelText(m, "check") + " = only one did. " +
                "Pick an AI to count only the boxes it drew. " +
                "The numbers follow your labelling: a box you delete, or leave out with Use, stops counting. " +
                "Click a number to see those tiles on the photo.")
        ]));
        m.sumMain = el("div");
        m.sumNote = el("div", { cls: "tl-sum-note", role: "status" });
        m.sumNoteText = null;
        m.sumAlso = el("div", { cls: "tl-sum-also", hidden: true });
        box.appendChild(m.sumMain);
        box.appendChild(m.sumNote);
        box.appendChild(m.sumAlso);
        return box;
    }

    // The AI switch (11 Dec 2026): All AIs, then the photo's AIs in their order, each with the boxes it drew (in use). One
    // is pressed; an AI without boxes can't be picked.
    function aiSwitch(m, s) {
        return el("div", { cls: "tl-aisw", role: "group", "aria-label": "Whose boxes to count" }, [null].concat(m.ais).map(function (ai) {
            var on = (m.ai || null) === ai, n = ai ? s.perAi["@" + ai] || 0 : 0, name = ai ? aiName(ai) : "";
            return el("button", {
                type: "button", cls: "tl-aib", "data-act": "ai", "data-ai": ai || "", "aria-pressed": String(on),
                disabled: ai && !n && !on ? true : null,
                "aria-label": ai ? name + ": " + n + (n === 1 ? " box" : " boxes") : null,
                title: !ai ? "Count every AI's boxes" : n ? "Count only the " + (n === 1 ? "box " : n + " boxes ") + name + " drew" : name + " drew no boxes on this photo"
            }, ai ? [name, el("span", { cls: "tl-aib-n", text: String(n) })] : ["All AIs"]);
        }));
    }

    // Keyboard focus through a redraw (11 Dec 2026): What the AIs found and the Tiles table's rows are drawn again on every
    // click, tile change and finished save, which took the focused control away and left the focus on the page. Before a
    // redraw, the control with the focus is remembered by what it is (its tag, data-act, data-cls, data-k, data-ai,
    // data-no, and which of its kind: a defect's name and total are alike); after it, its twin gets the focus back -
    // attributes compared, so no selector has to be escaped. With no twin (Show all tiles, once nothing is picked), the
    // fallback gets it.
    var FOCUS_KEYS = ["data-act", "data-cls", "data-k", "data-ai", "data-no"];
    function sameFocus(n, key) { return n.tagName === key.tag && FOCUS_KEYS.every(function (k, i) { return n.getAttribute(k) === key.at[i]; }); }
    function focusKey(box) {
        var a = document.activeElement;
        if (!box || !a || a === box || !box.contains(a)) return null;
        var key = { tag: a.tagName, at: FOCUS_KEYS.map(function (k) { return a.getAttribute(k); }), nth: 0 };
        var all = box.getElementsByTagName(key.tag);
        for (var i = 0; i < all.length && all[i] !== a; i++) if (sameFocus(all[i], key)) key.nth++;
        return key;
    }
    function refocus(box, key, fallback) {
        if (!key) return;
        var a = document.activeElement;
        if (a && a !== document.body && box.contains(a)) return;   // it wasn't drawn again
        var all = box.getElementsByTagName(key.tag), nth = key.nth;
        for (var i = 0; i < all.length; i++) {
            if (!sameFocus(all[i], key) || nth-- > 0) continue;
            if (!all[i].disabled) { all[i].focus({ preventScroll: true }); return; }
            break;
        }
        if (fallback) fallback.focus({ preventScroll: true });
    }

    // The defect picked in What the AIs found: "Only [swatch] Pest damage ×"; a click counts every defect again
    function findChip(m) {
        var chip = el("button", { type: "button", cls: "tl-fcls", "data-act": "find-cls", hidden: true }, [
            el("span", { cls: "tl-fcls-o", text: "Only" }),
            el("span", { cls: "tl-sw", "aria-hidden": "true" }),
            el("span", { cls: "tl-fcls-n" }),
            el("span", { cls: "tl-fcls-x", "aria-hidden": "true", text: "×" })
        ]);
        (m.findChips || (m.findChips = [])).push(chip);
        return chip;
    }

    // The AI picked with the AI switch (11 Dec 2026): "Only Qwen ×", as the defect's chip; a click counts every AI's again
    function aiChip(m) {
        m.aiChip = el("button", { type: "button", cls: "tl-fai", "data-act": "find-ai", hidden: true }, [
            el("span", { cls: "tl-fcls-o", text: "Only" }),
            el("span", { cls: "tl-fcls-n" }),
            el("span", { cls: "tl-fcls-x", "aria-hidden": "true", text: "×" })
        ]);
        return m.aiChip;
    }

    function buildTile(m) {
        m.tileTitle = el("span", { cls: "tl-sub" });
        m.prevBtn = el("button", { type: "button", cls: "tl-nav", "data-act": "prev", text: "‹ Prev" });
        m.nextBtn = el("button", { type: "button", cls: "tl-nav", "data-act": "next", text: "Next ›" });
        m.zoomOut = el("button", { type: "button", cls: "tl-zb", "data-act": "zoom-out", "aria-label": "Zoom out", title: "Zoom out", text: "−" });
        m.zoomLvl = el("span", { cls: "tl-zlvl", text: "100%" });
        m.zoomIn = el("button", { type: "button", cls: "tl-zb", "data-act": "zoom-in", "aria-label": "Zoom in", title: "Zoom in", text: "+" });
        m.zoomFit = el("button", { type: "button", cls: "tl-zb", "data-act": "zoom-fit", title: "Show the whole tile", text: "Fit" });
        // several AIs (23 Nov 2026, the user's design): the open tile as each AI saw it
        m.cmpBtn = el("button", { type: "button", cls: "tl-nav tl-cmpbtn", "data-act": "compare", title: "See the boxes each AI drew on this tile", text: "Compare AIs" });
        m.cmpBtn.hidden = !m.tiered;
        m.canvas = el("div", { cls: "tl-canvas" + (m.readOnly ? " tl-ro" : "") });
        m.layer = el("div", { cls: "tl-zl" });   // the image and its boxes: what zooming scales and moves
        m.tileImg = el("img", { alt: "" });
        m.boxLayer = el("div");
        m.wait = el("div", { cls: "tl-wait" });
        m.zoomHint = el("div", { cls: "tl-zhint", hidden: true, text: "Hold the mouse wheel down and drag to move around" });
        m.layer.appendChild(m.tileImg);
        m.layer.appendChild(m.boxLayer);
        m.canvas.appendChild(m.layer);
        m.canvas.appendChild(m.wait);
        m.canvas.appendChild(m.zoomHint);

        m.canvas.addEventListener("pointerdown", function (e) { onDown(m, e); });
        m.canvas.addEventListener("pointermove", function (e) { onMove(m, e); });
        m.canvas.addEventListener("pointerup", function (e) { onUp(m, e, false); });
        m.canvas.addEventListener("pointercancel", function (e) { onUp(m, e, true); });
        m.canvas.addEventListener("dragstart", function (e) { e.preventDefault(); });
        m.canvas.addEventListener("wheel", function (e) { onWheel(m, e); }, { passive: false });
        // a middle-button press must not start the browser's own auto-scroll over the tile
        m.canvas.addEventListener("mousedown", function (e) { if (e.button === 1) e.preventDefault(); });

        var hint = (m.readOnly ? "View only" : "Drag on the tile to draw a box · click a box to select it · Delete removes it")
            + " · the mouse wheel zooms · hold the wheel down and drag to move";
        return el("div", {}, [
            el("div", { cls: "tl-tilebar" }, [
                m.tileTitle,
                m.cmpBtn,
                el("span", { cls: "tl-zoom", role: "group", "aria-label": "Zoom" }, [m.zoomOut, m.zoomLvl, m.zoomIn, m.zoomFit]),
                m.prevBtn, m.nextBtn
            ]),
            el("div", { cls: "tl-stage" }, [m.canvas]),
            el("span", { cls: "tl-cap2", text: hint })
        ]);
    }

    function buildPanel(m) {
        m.classList = el("div", { cls: "tl-classes", role: "group", "aria-label": "Draw with label" });
        m.boxTitle = el("span", { cls: "tl-sub" });
        m.boxList = el("div", { cls: "tl-blist" });
        // several AIs: a "?" on the list's title, and the tile's Use ticks under it (only on a photo the AIs voted on)
        m.boxHelp = tipOf("the AI boxes", "Likely = every AI drew the box and gave it the same name. Maybe = more than one AI " +
                                          "did. Check = only one did. Click a box to see which AIs drew it. Untick a group to leave its boxes on this tile out of training.");
        m.boxHelp.hidden = !m.tiered;
        m.tierBoxes = {};
        m.tierBar = el("div", { cls: "tl-tiers", role: "group", "aria-label": "Use these AI boxes on this tile" },
            [el("span", { cls: "tl-tl", text: "Use" })].concat(TIERS.map(function (k) {
                var tick = el("input", { type: "checkbox", "data-act": "tier", "data-tier": k });
                tick.checked = true;      // the open tile's own ticks: paintTileInputs
                m.tierBoxes[k] = tick;
                return el("label", { cls: "tl-tick" }, [tick, el("span", { cls: "tl-chip tl-" + k, text: TIER_NAME[k] })]);
            })));
        m.tierBar.hidden = !m.tiered;
        m.useNote = el("div", { cls: "tl-usenote", role: "status", hidden: true });
        var did = m.elementId + "__tl_done";
        m.doneBox = el("input", { type: "checkbox", id: did, "data-act": "done" });
        m.doneNote = el("small");
        m.doneLabel = el("label", { cls: "tl-done", "for": did }, [
            m.doneBox,
            el("span", {}, [el("b", { text: "Done — I've checked this tile" }), m.doneNote])
        ]);
        var rid = m.elementId + "__tl_remark";
        m.remarkBox = el("textarea", { cls: "tl-remark", id: rid, rows: "2", maxlength: "4000", placeholder: "Anything unusual?" });
        m.saveLine = el("div", { cls: "tl-save", role: "status", "aria-live": "polite" });

        return el("aside", { cls: "tl-panel", "aria-label": "Labels for this tile" }, [
            el("div", { cls: "tl-prow" }, [
                el("span", { cls: "tl-sub", text: "Draw with label" }),
                el("button", { type: "button", cls: "tl-mng", "data-act": "classes", text: "⚙ Manage classes" })
            ]),
            m.classList,
            el("hr", { cls: "tl-hr" }),
            el("div", { cls: "tl-btitle" }, [m.boxTitle, m.boxHelp]),
            m.tierBar,
            m.useNote,
            m.boxList,
            m.doneLabel,
            el("div", {}, [el("label", { cls: "tl-lbl", "for": rid, text: "Tile remark (optional)" }), m.remarkBox]),
            m.saveLine
        ]);
    }

    function buildCaption(m) {
        m.pills = {};
        var pills = el("div", { cls: "tl-pills", role: "group", "aria-label": "Filter tiles" });
        [["all", "All"], ["todo", "To do"], ["done", "Done"]].forEach(function (p) {
            var b = el("button", { type: "button", cls: "tl-pill", "data-act": "filter", "data-f": p[0] });
            b.dataset.label = p[1];
            m.pills[p[0]] = b;
            pills.appendChild(b);
        });
        if (m.tiered) {   // 3/3 · 2/3 · 1/3: the same pick as What the AIs found, each on or off by itself
            pills.appendChild(el("span", { cls: "tl-pill-sep", "aria-hidden": "true" }));
            pills.appendChild(aiChip(m));     // What the AIs found's AI switch: the AI picked, here too (11 Dec 2026)
            pills.appendChild(findChip(m));   // What the AIs found: the picked defect, here too
            TIERS.filter(function (k) { return levelShown(m, k); }).forEach(function (k) {
                var b = el("button", { type: "button", cls: "tl-pill tl-pl-" + k, "data-act": "filter", "data-f": k, title: FIND_TIP[k] });
                b.dataset.label = levelText(m, k);
                m.pills[k] = b;
                pills.appendChild(b);
            });
        }
        return el("div", { cls: "tl-cap" }, [el("span", { cls: "tl-cap-title", text: "Tiles in " + (m.header.file || "this photo") }), pills]);
    }

    // Everything that depends on the tiles' statuses and boxes.
    function repaint(m) {
        paintCells(m);
        paintTitle(m);
        paintClasses(m);
        paintBoxList(m);
        paintTileInputs(m);
        paintTable(m);
        paintState(m);
        paintSave(m);
        renderBoxes(m);
    }

    // After any edit of the open tile.
    function changed(m) {
        repaint(m);
        progress(m);
        autosave(m);
    }

    function paintCells(m) {
        var picks = levels(m), f = pickOf(m);
        m.tiles.forEach(function (t) {
            var c = m.cells[t.no];
            if (!c) return;
            var done = t.status === T_BOXES || t.status === T_NONE;
            var nb = used(m, t).length;
            var tc = groupCounts(m, t), fc = groupCounts(m, t, f);   // fc: only the pick's - its defect's, its AI's (What the AIs found)
            var has = picks.filter(function (k) { return fc[k] > 0; });   // the picked groups this tile has, 3/3 first
            c.el.className = "tl-cell" + (done ? " tl-c-done" : t.status === T_PLANTS ? " tl-c-plants" : "") + (t.no === m.current ? " tl-c-cur" : "");
            var said = TIERS.filter(function (x) { return tc[x]; }).map(function (x) { return tc[x] + " " + levelText(m, x); });
            c.el.setAttribute("aria-label", "Tile " + t.no + ", row " + t.row + ", col " + t.col + ": " + STATUS_TEXT[t.status] + (nb ? ", " + nb + " boxes" : "")
                + (said.length ? " (" + said.join(", ") + ")" : ""));
            c.el.setAttribute("aria-current", t.no === m.current ? "true" : "false");
            // the tile's box count, as before; with groups picked (Find the AI boxes), a coloured count per picked group it
            // has instead - nothing fades
            c.badge.textContent = nb ? String(nb) : "";
            c.badge.hidden = !nb || picks.length > 0;
            c.check.hidden = !done;
            c.trio.textContent = "";
            c.trio.hidden = !has.length;
            has.forEach(function (x) { c.trio.appendChild(el("span", { cls: "tl-tri tl-b-" + x, text: String(fc[x]) })); });
        });
        paintFind(m, picks);
    }

    // The legend's line for the picked groups, the Tiles table's chip for the picked defect, and What the AIs found
    // (which took over from the 3/3 · 2/3 · 1/3 buttons over the photo, 7 Dec 2026).
    function paintFind(m, picks) {
        var fc = m.findCls ? classOf(m, m.findCls) : null;
        (m.findChips || []).forEach(function (chip) {
            chip.hidden = !fc;
            if (!fc) return;
            chip.querySelector(".tl-sw").style.background = fc.colour;
            chip.querySelector(".tl-fcls-n").textContent = fc.name;
            chip.title = "Only " + fc.name + " boxes are counted: on the photo, in the Find buttons and in the Tiles table. Click to count every defect again.";
            chip.setAttribute("aria-label", "Only " + fc.name + ". Count every defect again");
        });
        if (m.aiChip) {   // the AI switch's chip (11 Dec 2026)
            var an = m.ai ? aiName(m.ai) : "";
            m.aiChip.hidden = !an;
            if (an) {
                m.aiChip.querySelector(".tl-fcls-n").textContent = an;
                m.aiChip.title = "Only the boxes " + an + " drew are counted: in What the AIs found, on the photo and in the Tiles table. Click to count every AI's boxes again.";
                m.aiChip.setAttribute("aria-label", "Only " + an + ". Count every AI's boxes again");
            }
        }
        m.findLegend.textContent = "";
        m.findLegend.hidden = !picks.length;
        picks.forEach(function (x) { m.findLegend.appendChild(el("span", {}, [el("i", { cls: "tl-l-" + x }), levelText(m, x)])); });
        if (picks.length) m.findLegend.appendChild(el("span", { text: "(numbers = " + (m.ai ? aiName(m.ai) + "'s " : "") + (fc ? fc.name + " " : "") + "boxes)" }));
        paintSummary(m, picks);
    }

    // What the AIs found: a table under the photo - Defect | 3/3 | 2/3 | 1/3 | Total, one row per defect and an All
    // defects row. Each defect has a thin bar of its 3/3 · 2/3 · 1/3 mix (no text: the numbers beside it say it). Every
    // number is a button (pickSummary); what is picked shows pressed, in its group's colour.
    function paintSummary(m, picks) {
        var box = m.sumBox;
        if (!box) return;
        box.hidden = !m.tiered;
        if (!m.tiered) return;
        var s = summaryOf(m);
        var shown = TIERS.filter(function (k) { return levelShown(m, k); });
        var had = focusKey(box);   // the control with the keyboard: its twin gets it back after the redraw

        var head = el("tr", {}, [el("th", { scope: "col", cls: "tl-sum-d", text: "Defect" })].concat(shown.map(function (k) {
            return el("th", { scope: "col", cls: "tl-sum-k", title: FIND_TIP[k] }, [
                el("span", { cls: "tl-sum-kl" }, [el("i", { cls: "tl-sd tl-sd-" + k, "aria-hidden": "true" }), levelText(m, k)]),
                el("small", { text: TIER_NAME[k] })
            ]);
        }), [el("th", { scope: "col", cls: "tl-sum-tot", text: "Total" })]));

        var body = el("tbody");
        s.rows.forEach(function (r) { body.appendChild(sumLine(m, r, shown, picks, false)); });
        var foot = el("tfoot", {}, [sumLine(m, s.all, shown, picks, true)]);
        m.sumMain.textContent = "";
        m.sumMain.appendChild(aiSwitch(m, s));
        m.sumMain.appendChild(el("table", { cls: "tl-sumt" }, [el("thead", {}, [head]), body, foot]));

        // the line under it: what is on the photo now (whose boxes too), or how to use it - one status line, its words
        // changed only when they change, so a screen reader hears each change once
        var text = "Click a number to see those tiles on the photo. Click more in the same line to add them.";
        if (picks.length) {
            var n = m.tiles.filter(function (t) { return hasPicked(m, t, picks); }).length;
            text = "Showing " + pickText(m, picks) + " on the photo: " + n + (n === 1 ? " tile" : " tiles") + ". Next › goes through them. ";
        }
        if (m.sumNoteText !== text) {
            m.sumNoteText = text;
            m.sumNote.textContent = text;
            if (picks.length) m.sumNote.appendChild(el("button", { type: "button", cls: "tl-sum-clear", "data-act": "sum-clear", text: "Show all tiles" }));
        }
        var also = [];
        if (s.person) also.push(s.person + (s.person === 1 ? " box" : " boxes") + " drawn by you");
        if (s.other) also.push(s.other + " AI " + (s.other === 1 ? "box" : "boxes") + " without the AIs' vote");
        m.sumAlso.hidden = !also.length;
        m.sumAlso.textContent = also.length ? "Not counted here: " + listText(also) + "." : "";
        refocus(box, had, box);
    }

    function sumLine(m, r, shown, picks, isAll) {
        var cls = isAll ? "" : r.code;
        var c = isAll ? null : classOf(m, r.code);
        var name = isAll ? "All defects" : c.name;
        var mine = (m.findCls || "") === cls && picks.length > 0;
        var whose = m.ai ? aiName(m.ai) + "'s " : "";   // the AI switch (11 Dec 2026)
        var rowWant = sumWant(m, r, "all");
        var rowOn = mine && samePick(m, cls, rowWant);
        var tr = el("tr", { cls: (isAll ? "tl-sum-all" : "") + (mine && !isAll ? " tl-sum-on" : "") });

        // the defect: swatch + name (a button: every group it has) and its 3/3 · 2/3 · 1/3 mix as a thin bar
        var lead = el("th", { scope: "row", cls: "tl-sum-d" });
        var nameBtn = el("button", { type: "button", cls: "tl-sum-dn", "data-act": "sum", "data-cls": cls, "data-k": "all",
            "aria-pressed": String(rowOn), disabled: r.n ? null : true,
            title: r.n ? "Show every tile with " + (isAll ? (whose ? whose + "boxes" : "AI boxes") : whose + name + " boxes") : null }, [
            isAll ? null : el("span", { cls: "tl-sw", "aria-hidden": "true" }),
            el("span", { cls: "tl-sum-name", text: name })
        ]);
        if (!isAll) nameBtn.querySelector(".tl-sw").style.background = c.colour;
        lead.appendChild(nameBtn);
        if (r.n) {
            var bar = el("span", { cls: "tl-sum-bar" + (isAll ? " tl-sum-bar-all" : ""), "aria-hidden": "true" });
            shown.forEach(function (k) { if (r.c[k]) { var seg = el("i", { cls: "tl-sb-" + k }); seg.style.flexGrow = String(r.c[k]); bar.appendChild(seg); } });
            lead.appendChild(bar);
        }
        tr.appendChild(lead);

        shown.forEach(function (k) {
            var n = r.c[k];
            if (!n) {
                tr.appendChild(el("td", {}, [el("span", { cls: "tl-sum-0", "aria-label": "none", text: "–" })]));
                return;
            }
            var on = mine && !!(m.levels && m.levels[k]);
            var tiles = Object.keys(r.tiles[k]).map(Number).sort(function (a, b) { return a - b; });
            var where = tiles.length <= 6 ? (tiles.length === 1 ? "tile " : "tiles ") + listText(tiles.map(String)) : tiles.length + " tiles";
            var say = whose + (isAll ? "" : name + " · ") + levelText(m, k) + " " + TIER_NAME[k] + ": " + n + (n === 1 ? " box" : " boxes") + " on " + where;
            tr.appendChild(el("td", {}, [el("button", { type: "button", cls: "tl-sumn tl-sk-" + k, "data-act": "sum", "data-cls": cls, "data-k": k,
                "aria-pressed": String(on), title: say + (on ? ". Click again to take them off the photo." : mine ? ". Click to add them to the photo." : ". Click to see them on the photo."), "aria-label": say,
                text: String(n) })]));
        });

        var tot = el("td", { cls: "tl-sum-tot" });
        if (r.n) {
            var ntiles = Object.keys(r.tiles.any).length;
            tot.appendChild(el("button", { type: "button", cls: "tl-sumn tl-sk-all", "data-act": "sum", "data-cls": cls, "data-k": "all",
                "aria-pressed": String(rowOn), title: (isAll ? "Every AI box" : "Every " + name + " box") + (m.ai ? " " + aiName(m.ai) + " drew" : "") + ": " + r.n + " on " + ntiles + (ntiles === 1 ? " tile" : " tiles"),
                text: String(r.n) }));
        } else {
            tot.appendChild(el("span", { cls: "tl-sum-0", "aria-label": "none", text: "0" }));
        }
        tr.appendChild(tot);
        return tr;
    }

    function paintTitle(m) {
        var t = cur(m);
        if (!t) {
            m.tileTitle.textContent = "No tiles";
            return;
        }
        m.tileTitle.textContent = "Tile " + t.no + " of " + m.tiles.length + " · row " + t.row + ", col " + t.col + " · " + STATUS_TEXT[t.status];
        m.prevBtn.disabled = neighbour(m, -1) == null;
        m.nextBtn.disabled = neighbour(m, 1) == null;
        var picks = levels(m);
        navLabel(m, m.prevBtn, -1, picks);
        navLabel(m, m.nextBtn, 1, picks);
    }

    // Prev / Next with groups picked, in the colour of the highest one: one group "‹ Prev 3/3" / "Next 3/3 ›"; two or three,
    // their colour dots instead of the numbers ("Next ●● ›"), so the tile bar keeps to one line - the numbers are in the
    // tooltip ("Next tile with 2/3 or 1/3 boxes"). Nothing picked: "‹ Prev" / "Next ›" as before.
    function navLabel(m, b, dir, picks) {
        b.className = "tl-nav" + (picks.length ? " tl-nav-" + picks[0] : "") + (picks.length > 1 ? " tl-nav-dotted" : "");
        b.textContent = "";
        if (picks.length < 2) {
            var lv = picks.length ? levelText(m, picks[0]) : "";
            b.textContent = dir < 0 ? "‹ Prev" + (lv ? " " + lv : "") : "Next" + (lv ? " " + lv : "") + " ›";
        } else {
            b.appendChild(document.createTextNode(dir < 0 ? "‹ Prev" : "Next"));
            b.appendChild(el("span", { cls: "tl-nav-dots" + (dir < 0 ? " tl-nav-dots-end" : ""), "aria-hidden": "true" },
                picks.map(function (k) { return el("i", { cls: "tl-nd-" + k }); })));
            if (dir > 0) b.appendChild(document.createTextNode("›"));
        }
        if (picks.length) {
            var tip = (dir < 0 ? "Previous" : "Next") + " tile with " + pickText(m, picks) + " boxes";
            b.title = tip;
            if (picks.length > 1) b.setAttribute("aria-label", tip);
            else b.removeAttribute("aria-label");
        } else {
            b.removeAttribute("title");
            b.removeAttribute("aria-label");
        }
    }

    function paintClasses(m) {
        var inPhoto = {};
        m.tiles.forEach(function (t) { used(m, t).forEach(function (b) { inPhoto[b.cls] = (inPhoto[b.cls] || 0) + 1; }); });
        m.classList.textContent = "";
        var act = activeClasses(m);
        if (!act.length) {
            m.classList.appendChild(el("div", { cls: "tl-empty", text: "No classes yet — use Manage classes to add them." }));
            return;
        }
        act.forEach(function (c, i) {
            var on = c.code === m.drawCls;
            var b = el("button", { type: "button", cls: "tl-cls", "data-act": "cls", "data-code": c.code, "aria-pressed": String(on), title: i < 9 ? "Key " + (i + 1) : null }, [
                el("span", { cls: "tl-key", text: i < 9 ? String(i + 1) : "" }),
                el("span", { cls: "tl-sw" }),
                el("span", { text: c.name }),
                el("span", { cls: "tl-cnt", text: String(inPhoto[c.code] || 0) })
            ]);
            b.querySelector(".tl-sw").style.background = c.colour;
            if (on) {
                b.style.background = c.colour;
                b.style.borderColor = c.colour;
                b.style.color = inkOn(c.colour);
            }
            m.classList.appendChild(b);
        });
    }

    function srcText(src) { return src === "AI" ? "AI" : src === "AI_EDIT" ? "AI, edited" : "you"; }

    function paintBoxList(m) {
        var t = cur(m);
        m.boxList.textContent = "";
        var n = t ? used(m, t).length : 0;         // the boxes in use
        m.boxTitle.textContent = "Boxes in this tile (" + n + ")";
        if (!n) {
            m.boxList.appendChild(el("div", { cls: "tl-empty", text: m.readOnly ? "None." : "None yet. Drag on the tile to draw one." }));
            return;
        }
        if (!m.tiered) {
            t.boxes.forEach(function (b, i) { m.boxList.appendChild(boxRow(m, b, i)); });
            return;
        }
        // A photo several AIs labelled (the user's design): the groups the tile uses - Likely, Maybe, Check, each with its
        // count, "None on this tile." when empty - then the boxes without the AIs' note (drawn by a person), and those of a
        // group left out that a person has moved or renamed (always used). An AI box keeps its group when it is moved or
        // renamed, so rows never jump while being worked on.
        var use = t.use || allUse();
        if (!TIERS.some(function (k) { return use[k]; })) {
            m.boxList.appendChild(el("div", { cls: "tl-empty", text: "Nothing is ticked, so no AI boxes are used." }));
        }
        TIERS.forEach(function (k) {
            if (!use[k]) return;
            var items = t.boxes.filter(function (b) { return tierOf(b) === k; });
            m.boxList.appendChild(el("div", { cls: "tl-tierh" }, [el("span", { cls: "tl-chip tl-" + k, text: TIER_NAME[k] }), el("small", { text: String(items.length) })]));
            if (!items.length) m.boxList.appendChild(el("div", { cls: "tl-empty", text: "None on this tile." }));
            items.forEach(function (b) { m.boxList.appendChild(boxRow(m, b, t.boxes.indexOf(b))); });
        });
        var rest = t.boxes.filter(function (b) { var k = tierOf(b); return !k || (b.src !== "AI" && !use[k]); });
        if (rest.length) {
            var mine = rest.every(function (b) { return b.src === "PERSON"; });
            var yours = rest.every(function (b) { return b.src !== "AI"; });
            m.boxList.appendChild(el("div", { cls: "tl-tierh" }, [el("span", { cls: "tl-chip", text: mine ? "Drawn by you" : yours ? "Drawn or changed by you" : "Other boxes" }), el("small", { text: String(rest.length) })]));
            rest.forEach(function (b) { m.boxList.appendChild(boxRow(m, b, t.boxes.indexOf(b))); });
        }
    }

    // One box in the list: its colour, its class, who made it, ×; picked, a box the AIs voted on also says which AIs drew it
    // and why it is in its group (the prototype's lines).
    function boxRow(m, b, i) {
        var c = classOf(m, b.cls);
        var sel = el("select", { "data-act": "relabel", "data-id": String(b.id), "aria-label": "Class of box " + (i + 1) });
        var options = activeClasses(m).slice();
        if (!activeClass(m, b.cls)) options.push(c);   // a retired class stays visible on its old boxes
        options.forEach(function (o) {
            var opt = el("option", { value: o.code, text: o.name + (o.active ? "" : " (inactive)") });
            if (o.code === b.cls) opt.selected = true;
            sel.appendChild(opt);
        });
        sel.disabled = m.readOnly;
        var sw = el("span", { cls: "tl-sw" });
        sw.style.background = c.colour;
        var x = el("button", { type: "button", cls: "tl-x", "data-act": "del", "data-id": String(b.id), "aria-label": "Delete box " + (i + 1), text: "×" });
        x.disabled = m.readOnly;
        var kids = [sw, sel, el("span", { cls: "tl-src", text: srcText(b.src) }), x];
        if (b.note && b.id === m.selected) kids = kids.concat(whoLines(m, b));
        return el("div", { cls: "tl-brow" + (b.id === m.selected ? " tl-sel" : ""), "data-id": String(b.id) }, kids);
    }

    // The photo's AIs in their order (m.ais, see aiListOf), so the ones that didn't draw a box can be named too.
    function photoAis(m) { return m.ais; }

    function whoLines(m, b) {
        var n = b.note;
        var who = el("div", { cls: "tl-who" }, photoAis(m, b).map(function (ai) {
            var x = n.ais.filter(function (y) { return y.ai === ai; })[0];
            if (!x) return el("span", { cls: "tl-no", text: aiName(ai) + " –" });
            return x.cls ? el("span", { cls: "tl-diff", text: aiName(ai) + ": " + classOf(m, x.cls).name }) : el("span", { text: aiName(ai) + " ✓" });
        }));
        return [who, el("div", { cls: "tl-why", text: whyText(m, b) })];
    }

    function whyText(m, b) {
        var n = b.note, drew = n.ais.map(function (x) { return x.ai; });
        if (b.src !== "AI") {
            return (n.agree === n.of ? "All " + n.of + " AIs drew it" : n.agree >= 2 ? n.agree + " of " + n.of + " AIs agreed on its name"
                    : "Only one AI gave it its name") + ". You have changed it since.";
        }
        var name = classOf(m, b.cls).name;
        if (n.agree === n.of) return "All " + n.of + " drew it and call it " + name + ".";
        if (n.agree >= 2) {
            var t = n.agree + " of " + n.of + " call it " + name + ".";
            n.ais.forEach(function (x) { if (x.cls) t += " " + aiName(x.ai) + " calls it " + classOf(m, x.cls).name + "."; });
            var missing = photoAis(m, b).filter(function (ai) { return drew.indexOf(ai) < 0; });
            if (missing.length) t += " " + listText(missing.map(aiName)) + " didn't draw it.";
            return t;
        }
        if (n.ais.length === 1) return "Only " + aiName(n.ais[0].ai) + " drew it.";
        return "They name it differently: " + n.ais.map(function (x) { return aiName(x.ai) + " says " + classOf(m, x.cls || b.cls).name; }).join(", ") + ".";
    }

    // Is a box on show? Only the open tile's boxes in use: a left-out one is neither drawn nor listed.
    function boxShown(m, b) { return inUse(m, cur(m), b); }

    // A Use tick: a change of the open tile only - it is saved with the tile, and Ctrl+Z undoes it.
    function setTier(m, k, on) {
        var t = cur(m);
        if (!t || m.readOnly || !t.use || !(k in t.use) || t.use[k] === !!on) return;
        pushUndo(t);
        t.use[k] = !!on;
        settle(t);
        var b = findBox(t, m.selected);
        if (b && !boxShown(m, b)) m.selected = null;
        changed(m);
    }

    // A "?" beside a name, with its guide: shown while the mouse is on it or it has the keyboard.
    function tipOf(label, text) {
        return el("span", { cls: "tl-qw" }, [
            el("button", { type: "button", cls: "tl-q", "aria-label": "About " + label }, [el("i", { "aria-hidden": "true", text: "?" })]),
            el("span", { cls: "tl-tip", role: "tooltip", text: text })]);
    }

    // The Done tick of the open tile. Nothing to check (set aside when the photo came in: bare ground, or GPT found
    // nothing to inspect) counts as done too.
    function paintTileInputs(m) {
        var t = cur(m);
        var done = !!t && t.status !== T_TODO;
        m.doneBox.checked = done;
        m.doneBox.disabled = m.readOnly || !t;
        m.doneLabel.classList.toggle("tl-on", done);
        m.doneNote.textContent = !t ? ""
            : t.status === T_PLANTS ? "Nothing to check — set aside when the photo came in, so it counts as done."
            : used(m, t).length ? "Tick once the boxes on this tile are right."
            : "No boxes: ticking means there's nothing to label here.";
        // the Use ticks show the open tile's own; one short line names the groups whose boxes it leaves out
        var use = (t && t.use) || allUse();
        TIERS.forEach(function (k) {
            if (!m.tierBoxes[k]) return;
            m.tierBoxes[k].checked = !!use[k];
            m.tierBoxes[k].disabled = m.readOnly || !t;
        });
        var off = !t ? [] : TIERS.filter(function (k) { return !use[k] && t.boxes.some(function (b) { return b.src === "AI" && tierOf(b) === k; }); });
        m.useNote.hidden = !m.tiered || !off.length || t.status === T_PLANTS;
        m.useNote.textContent = off.length ? listText(off.map(function (k) { return TIER_NAME[k]; })) + " boxes on this tile are left out of training." : "";
        var value = t ? t.remark : "";
        if (m.remarkBox.value !== value) m.remarkBox.value = value;
        m.remarkBox.disabled = m.readOnly || !t;
    }

    function labelsOf(m, t) {
        var count = {}, order = [];
        used(m, t).forEach(function (b) {
            if (!count[b.cls]) order.push(b.cls);
            count[b.cls] = (count[b.cls] || 0) + 1;
        });
        return order.map(function (code) {
            return classOf(m, code).name + (count[code] > 1 ? " ×" + count[code] : "");
        }).join(" · ");
    }

    function paintTable(m) {
        var c = counts(m);
        Object.keys(m.pills).forEach(function (k) {
            var b = m.pills[k];
            b.textContent = b.dataset.label + " (" + (k === "all" ? c.all : LEVELS[k] ? levelTiles(m, k) : c[k]) + ")";
            b.setAttribute("aria-pressed", String(LEVELS[k] ? !!(m.levels && m.levels[k]) : !levels(m).length && m.filter === k));
        });
        var had = focusKey(m.tbody);   // a row with the keyboard: its twin gets it back (11 Dec 2026)
        m.tbody.textContent = "";
        m.tiles.forEach(function (t) {
            if (!matchesFilter(m, t)) return;
            var unsaved = !m.readOnly && (dirty(t) || m.failed[t.no]);
            var status = el("td", {}, [el("span", { cls: "tl-st tl-st-" + t.status, text: STATUS_TEXT[t.status] })]);
            if (unsaved && t.no !== m.current) status.appendChild(el("span", { cls: "tl-unsaved", title: "Not saved yet", text: "•" }));
            var remark = trim(t.remark);
            m.tbody.appendChild(el("tr", { cls: t.no === m.current ? "tl-cur" : "", "data-act": "tile", "data-no": String(t.no), tabindex: "0", "aria-label": "Open tile " + t.no }, [
                el("td", { cls: "tl-num", text: String(t.no) }),
                el("td", { cls: "tl-num", text: String(t.row) }),
                el("td", { cls: "tl-num", text: String(t.col) }),
                el("td", { cls: "tl-num", text: String(used(m, t).length) }),
                el("td", { text: labelsOf(m, t) }),
                m.tiered ? agreeCell(m, t) : null,
                el("td", { cls: "tl-rem", text: remark, title: remark || null }),
                status
            ]));
        });
        if (!m.tbody.children.length) {
            m.tbody.appendChild(el("tr", {}, [el("td", { colspan: m.tiered ? "8" : "7", cls: "tl-empty", text: "No tiles match this filter." })]));
        }
        refocus(m.tbody, had);
    }

    // A tile's AI boxes per group, "3/3 ×1 · 2/3 ×2 · 1/3 ×4", each group in its own slot so the column lines up.
    function agreeCell(m, t) {
        var tc = groupCounts(m, t);
        return el("td", { cls: "tl-agree" }, TIERS.filter(function (k) { return levelShown(m, k); }).map(function (k) {
            return tc[k] ? el("span", { cls: "tl-chip tl-" + k, text: levelText(m, k) + " ×" + tc[k] }) : el("span", { cls: "tl-agree-0" });
        }));
    }

    // Every tile done = the photo is done; the server records that on the next save (there is no Submit).
    function paintState(m) {
        var c = counts(m);
        if (c.todo === 0 && c.all > 0) {
            m.stateLine.textContent = "Every tile is done — this photo will go into the next training set. You can still make changes.";
            m.stateLine.className = "tl-state tl-ok";
        } else {
            m.stateLine.textContent = c.todo + (c.todo === 1 ? " tile" : " tiles") + " still to do · tick “Done” on a tile once you've checked it.";
            m.stateLine.className = "tl-state";
        }
    }

    function paintSave(m) {
        if (m.readOnly) {
            m.saveLine.hidden = true;
            return;
        }
        var failed = Object.keys(m.failed).length;
        var pending = m.tiles.filter(function (t) { return dirty(t); }).length;
        if (failed) {
            m.saveLine.textContent = failed + (failed === 1 ? " tile isn't" : " tiles aren't") + " saved — press Save to try again.";
            m.saveLine.className = "tl-save tl-warn";
        } else if (m.saving) {
            m.saveLine.textContent = "Saving…";
            m.saveLine.className = "tl-save";
        } else {
            m.saveLine.textContent = pending ? "Changes on this tile save when you move on (or press Save)." : "All changes saved.";
            m.saveLine.className = "tl-save";
        }
    }

    // The boxes of the open tile, the selected one last (on top) with its handles.
    function renderBoxes(m) {
        var t = cur(m);
        m.boxLayer.textContent = "";
        m.boxEls = {};
        if (!t || !m.tileReady) return;
        var list = t.boxes.slice().sort(function (a, b) { return (a.id === m.selected) - (b.id === m.selected); });
        list.forEach(function (b) {
            if (!boxShown(m, b)) return;          // its group is unticked (several AIs)
            var c = classOf(m, b.cls);
            var sel = b.id === m.selected;
            var tier = tierOf(b);
            var d = el("div", { cls: "tl-box" + (b.src === "AI" ? " tl-ai" : "") + (sel ? " tl-sel" : "") + (b.box[1] < 0.06 ? " tl-low" : ""), "data-id": String(b.id) });
            d.style.borderColor = c.colour;
            var tag = el("span", { cls: "tl-tag", text: c.name + (b.src === "AI" && !tier ? " · AI" : "") });
            tag.style.background = c.colour;
            tag.style.color = inkOn(c.colour);
            if (tier) tag.appendChild(el("span", { cls: "tl-vt tl-" + tier, text: b.note.agree + "/" + b.note.of }));   // e.g. "2/3"
            d.appendChild(tag);
            if (sel && !m.readOnly) {
                ["nw", "n", "ne", "e", "se", "s", "sw", "w"].forEach(function (h) {
                    var hd = el("span", { cls: "tl-hd", "data-h": h });
                    hd.style.left = h.indexOf("w") >= 0 ? "0%" : h.indexOf("e") >= 0 ? "100%" : "50%";
                    hd.style.top = h.indexOf("n") >= 0 ? "0%" : h.indexOf("s") >= 0 ? "100%" : "50%";
                    hd.style.cursor = h + "-resize";
                    d.appendChild(hd);
                });
            }
            place(d, b.box);
            m.boxEls[b.id] = d;
            m.boxLayer.appendChild(d);
        });
    }

    function place(node, box) {
        node.style.left = pct(box[0]);
        node.style.top = pct(box[1]);
        node.style.width = pct(box[2] - box[0]);
        node.style.height = pct(box[3] - box[1]);
    }

    // ---- the tile image ---------------------------------------------------------------------
    function showTile(m) {
        var t = cur(m);
        m.tileReady = false;
        fitZoom(m);   // every tile opens whole
        m.tileImg.removeAttribute("src");
        m.canvas.style.aspectRatio = t ? t.w + " / " + t.h : "1 / 1";
        renderBoxes(m);
        if (!t) {
            m.wait.textContent = "This photo has no tiles.";
            m.wait.hidden = false;
            return;
        }
        var cached = m.cache.get(t.no);
        if (cached) {
            setTileImage(m, t.no, cached);
            return;
        }
        m.wait.textContent = "Loading tile " + t.no + "…";
        m.wait.hidden = false;
        loadTile(m, t.no).then(function (img) {
            if (m.current !== t.no || mounts[m.elementId] !== m) return;
            if (img) setTileImage(m, t.no, img);
        }, function (err) {
            if (m.current !== t.no) return;
            m.wait.textContent = "Tile image not available: " + (err && err.message ? err.message : "it could not be loaded") + ". Click the tile in the grid to try again.";
        });
    }

    function setTileImage(m, no, img) {
        m.tileImg.src = img;
        m.tileImg.alt = "Tile " + no;
        m.wait.hidden = true;
        m.tileReady = true;
        renderBoxes(m);
    }

    function loadTile(m, no) {
        if (m.cache.has(no)) return Promise.resolve(m.cache.get(no));
        if (m.loading[no]) return m.loading[no];
        var p = call(m, "GetTileFromJs", String(no)).then(function (json) {
            delete m.loading[no];
            var r = parse(json);
            if (!r || !r.ok || !r.img) throw new Error((r && r.error) || "it could not be loaded");
            m.cache.set(no, r.img);
            while (m.cache.size > CACHE_TILES) m.cache.delete(m.cache.keys().next().value);
            return r.img;
        }, function (err) {
            delete m.loading[no];
            throw err;
        });
        m.loading[no] = p;
        return p;
    }

    function prefetch(m, no) {
        if (no == null || m.cache.has(no)) return;
        loadTile(m, no).catch(function () { });
    }

    // ---- moving between tiles ---------------------------------------------------------------
    function openTile(m, no) {
        no = parseInt(no, 10);
        var target = m.byNo[no];
        if (!target) return;
        if (no === m.current) {
            if (!m.tileReady) showTile(m);   // a click on the open tile retries a failed image
            return;
        }
        endDrag(m, true);
        var from = cur(m);
        // Leaving a tile saves it as it is - it stays to do unless its Done tick is on.
        if (from && !m.readOnly && dirty(from)) queue(m, from.no);
        m.current = no;
        m.selected = null;
        repaint(m);
        progress(m);
        showTile(m);
        prefetch(m, neighbour(m, 1));
        if (m.queued && m.queued.length) flush(m);
    }

    function go(m, dir) {
        var no = neighbour(m, dir);
        if (no != null) openTile(m, no);
    }

    // ---- saving -----------------------------------------------------------------------------
    function queue(m, no) {
        m.queued = m.queued || [];
        if (m.queued.indexOf(no) < 0) m.queued.push(no);
    }

    // A tile being worked on is saved a few seconds after the last change, without counting it as
    // checked - so leaving the page loses little.
    function autosave(m) {
        if (m.readOnly) return;
        clearTimeout(m.timers.autosave);
        m.timers.autosave = setTimeout(function () {
            if (mounts[m.elementId] !== m || m.drag) return;
            var t = cur(m);
            if (t && dirty(t)) {
                queue(m, t.no);
                flush(m);
            }
        }, AUTOSAVE_MS);
    }

    // Saves run one at a time, in order. flush() saves what is queued plus every other tile not
    // saved yet (a save that failed earlier is retried) and resolves once nothing is left to send.
    function flush(m) {
        var run = m.chain.then(function () { return send(m); });
        m.chain = run.catch(function () { });
        return run;
    }

    function send(m) {
        m.queued = [];
        var list = m.tiles.filter(function (t) { return dirty(t) || m.failed[t.no]; });
        if (!list.length) {
            return Promise.resolve({ ok: true, saved: 0, nothing: true, message: "", status: m.header.status, progress: progressText(m) });
        }
        var sent = list.map(function (t) { return { tile: t, snap: snap(t) }; });
        m.saving++;
        paintSave(m);
        paintState(m);
        return call(m, "SaveTilesFromJs", JSON.stringify(list.map(payloadOf))).then(function (json) {
            m.saving--;
            var r = parse(json);
            if (!r || !r.ok) {
                sent.forEach(function (s) { m.failed[s.tile.no] = true; });
                var why = (r && r.message) || "Could not save - please try again.";
                after(m);
                toast(m, why, "error");
                return { ok: false, saved: 0, message: why, status: m.header.status, progress: progressText(m) };
            }
            var settled = {};
            (r.tiles || []).forEach(function (x) { settled[x.no] = normStatus(x.status); });
            sent.forEach(function (s) {
                delete m.failed[s.tile.no];
                var status = settled[s.tile.no];
                // The server may settle a status differently (a box it could not take); follow it.
                if (status && status !== s.tile.status && s.snap === snap(s.tile)) {
                    s.tile.status = status;
                    s.tile.saved = snap(s.tile);
                } else {
                    s.tile.saved = s.snap;
                }
            });
            if (r.status) m.header.status = r.status;
            if (r.progress) m.header.progress = r.progress;
            if (r.message) toast(m, r.message, "warning");
            after(m);
            return { ok: true, saved: r.saved || 0, message: r.message || "", status: m.header.status, progress: m.header.progress };
        }, function (err) {
            m.saving--;
            sent.forEach(function (s) { m.failed[s.tile.no] = true; });
            after(m);
            var why = "Could not save - please try again.";
            toast(m, why, "error");
            return { ok: false, saved: 0, message: why, status: m.header.status, progress: progressText(m) };
        });
    }

    function after(m) {
        if (mounts[m.elementId] !== m) return;
        paintSave(m);
        paintState(m);
        paintTable(m);
        paintCells(m);
        paintTitle(m);
        progress(m);
    }

    // The header's "Tiles done · boxes" follows the work as it happens.
    function progress(m) {
        var text = progressText(m);
        if (text === m.sentProgress) return;
        clearTimeout(m.timers.progress);
        m.timers.progress = setTimeout(function () {
            if (mounts[m.elementId] !== m) return;
            m.sentProgress = text;
            call(m, "ProgressFromJs", text).catch(function () { });
        }, PROGRESS_MS);
    }

    // ---- editing ----------------------------------------------------------------------------
    function pickClass(m, code) {
        if (!activeClass(m, code)) return;
        m.drawCls = code;
        var t = cur(m);
        var b = findBox(t, m.selected);
        if (b && b.cls !== code && !m.readOnly) {
            pushUndo(t);
            b.cls = code;
            if (b.src === "AI") b.src = "AI_EDIT";
            changed(m);
            return;
        }
        paintClasses(m);
    }

    function relabel(m, id, code) {
        var t = cur(m);
        var b = findBox(t, id);
        if (!b || m.readOnly || b.cls === code || !m.classBy[code]) return;
        pushUndo(t);
        b.cls = code;
        if (b.src === "AI") b.src = "AI_EDIT";
        m.selected = id;
        changed(m);
    }

    function deleteBox(m, id) {
        var t = cur(m);
        if (!t || m.readOnly) return;
        var i = t.boxes.indexOf(findBox(t, id));
        if (i < 0) return;
        pushUndo(t);
        t.boxes.splice(i, 1);
        if (m.selected === id) m.selected = null;
        settle(t);
        changed(m);
    }

    // The Done tick: on = checked (Has boxes, or No objects when it has none), off = back to To do.
    function setDone(m, on) {
        var t = cur(m);
        if (!t || m.readOnly) return;
        pushUndo(t);
        t.status = on ? (inUseOf(t).length ? T_BOXES : T_NONE) : T_TODO;   // a tile with no box in use is "no objects"
        changed(m);
    }

    // ---- zoom -----------------------------------------------------------------------------------
    // The mouse wheel zooms the open tile at the pointer; holding the wheel down and dragging moves the
    // zoomed picture (the user's choice, 9 Oct 2026). The image and its boxes sit in one layer, scaled by z
    // and shifted by (fx, fy) - shares of the tile's frame, so a window that changes size needs nothing.
    function applyZoom(m) {
        var z = m.zoom;
        m.layer.style.transform = z.z > 1 ? "translate(" + (z.fx * 100) + "%," + (z.fy * 100) + "%) scale(" + z.z + ")" : "";
        m.layer.style.setProperty("--tl-inv", String(1 / z.z));
        m.canvas.classList.toggle("tl-zoomed", z.z > 1);
        m.zoomLvl.textContent = Math.round(z.z * 100) + "%";
        m.zoomOut.disabled = z.z <= 1;
        m.zoomFit.disabled = z.z <= 1;
        m.zoomIn.disabled = z.z >= MAX_ZOOM;
        m.zoomHint.hidden = z.z <= 1;
    }

    // Zoom by f, keeping the spot at (ux, uy) - shares of the frame - where it is.
    function zoomAt(m, ux, uy, f) {
        var z = m.zoom, z2 = clamp(z.z * f, 1, MAX_ZOOM);
        if (z2 < 1.02) z2 = 1;
        if (z2 === z.z) return;
        var k = z2 / z.z;
        z.fx = clamp(ux - (ux - z.fx) * k, 1 - z2, 0);
        z.fy = clamp(uy - (uy - z.fy) * k, 1 - z2, 0);
        z.z = z2;
        applyZoom(m);
    }

    function fitZoom(m) {
        m.zoom = { z: 1, fx: 0, fy: 0 };
        applyZoom(m);
    }

    function onWheel(m, e) {
        // While the wheel is held down (moving the picture) a roll of it does nothing - no zoom, no page scroll.
        if (m.pan || (e.buttons & 4)) { e.preventDefault(); return; }
        var dy = e.deltaY * (e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 400 : 1);
        if (e.ctrlKey) dy *= 5;   // a trackpad pinch arrives as Ctrl + small steps
        // At Fit, scrolling down goes to the page as usual.
        if (!dy || (dy > 0 && m.zoom.z <= 1 && !e.ctrlKey)) return;
        e.preventDefault();
        var r = m.canvas.getBoundingClientRect();
        zoomAt(m, (e.clientX - r.left) / (r.width || 1), (e.clientY - r.top) / (r.height || 1), clamp(Math.exp(-dy * 0.0018), 0.5, 2));
    }

    function startPan(m, e) {
        var r = m.canvas.getBoundingClientRect();
        m.pan = { pointer: e.pointerId, x0: e.clientX, y0: e.clientY, fx0: m.zoom.fx, fy0: m.zoom.fy, w: r.width || 1, h: r.height || 1 };
        m.canvas.classList.add("tl-panning");
        try { m.canvas.setPointerCapture(e.pointerId); } catch (x) { }
        e.preventDefault();
    }

    function movePan(m, e) {
        var p = m.pan, z = m.zoom;
        z.fx = clamp(p.fx0 + (e.clientX - p.x0) / p.w, 1 - z.z, 0);
        z.fy = clamp(p.fy0 + (e.clientY - p.y0) / p.h, 1 - z.z, 0);
        applyZoom(m);
    }

    function endPan(m, e) {
        try { m.canvas.releasePointerCapture(e.pointerId); } catch (x) { }
        m.pan = null;
        m.canvas.classList.remove("tl-panning");
    }

    // ---- pointer: draw, select, move, resize ------------------------------------------------
    // Where the pointer is, as a share of the tile - whatever the zoom.
    function pointOf(m, e) {
        var r = m.canvas.getBoundingClientRect(), z = m.zoom;
        return {
            x: clamp(((e.clientX - r.left) / (r.width || 1) - z.fx) / z.z, 0, 1),
            y: clamp(((e.clientY - r.top) / (r.height || 1) - z.fy) / z.z, 0, 1)
        };
    }

    function onDown(m, e) {
        lastId = m.elementId;
        if (e.button === 1) {   // the wheel held down: move the picture (view only too)
            if (!m.pan && !m.drag) startPan(m, e);
            else e.preventDefault();
            return;
        }
        if (m.readOnly || !m.tileReady || (e.button !== undefined && e.button > 0)) return;
        var t = cur(m);
        if (!t) return;
        var p = pointOf(m, e);
        var handle = e.target.closest ? e.target.closest("[data-h]") : null;
        var boxEl = e.target.closest ? e.target.closest(".tl-box") : null;
        var box = boxEl ? findBox(t, parseInt(boxEl.getAttribute("data-id"), 10)) : null;

        if (box && handle) {
            m.drag = { mode: "resize", h: handle.getAttribute("data-h"), box: box, start: box.box.slice(), p0: p, before: { boxes: copyBoxes(t.boxes), status: t.status } };
        } else if (box) {
            if (m.selected !== box.id) {
                m.selected = box.id;
                renderBoxes(m);
                paintBoxList(m);
                if (activeClass(m, box.cls)) { m.drawCls = box.cls; paintClasses(m); }
            }
            m.drag = { mode: "move", box: box, start: box.box.slice(), p0: p, before: { boxes: copyBoxes(t.boxes), status: t.status } };
        } else {
            if (m.selected != null) {
                m.selected = null;
                renderBoxes(m);
                paintBoxList(m);
            }
            m.drag = { mode: "draw", p0: p, x0: e.clientX, y0: e.clientY, band: el("div", { cls: "tl-band" }) };
            place(m.drag.band, [p.x, p.y, p.x, p.y]);
            m.boxLayer.appendChild(m.drag.band);
        }
        m.drag.pointer = e.pointerId;
        try { m.canvas.setPointerCapture(e.pointerId); } catch (x) { }
        e.preventDefault();
    }

    function onMove(m, e) {
        if (m.pan && e.pointerId === m.pan.pointer) { movePan(m, e); return; }
        var d = m.drag;
        if (!d || (d.pointer !== undefined && e.pointerId !== d.pointer)) return;
        var p = pointOf(m, e);
        if (d.mode === "draw") {
            place(d.band, [Math.min(d.p0.x, p.x), Math.min(d.p0.y, p.y), Math.max(d.p0.x, p.x), Math.max(d.p0.y, p.y)]);
            return;
        }
        var s = d.start, b;
        if (d.mode === "move") {
            var w = s[2] - s[0], h = s[3] - s[1];
            var x1 = clamp(s[0] + p.x - d.p0.x, 0, 1 - w), y1 = clamp(s[1] + p.y - d.p0.y, 0, 1 - h);
            b = [x1, y1, x1 + w, y1 + h];
        } else {
            b = s.slice();
            if (d.h.indexOf("w") >= 0) b[0] = clamp(p.x, 0, s[2] - MIN_SIDE);
            if (d.h.indexOf("e") >= 0) b[2] = clamp(p.x, s[0] + MIN_SIDE, 1);
            if (d.h.indexOf("n") >= 0) b[1] = clamp(p.y, 0, s[3] - MIN_SIDE);
            if (d.h.indexOf("s") >= 0) b[3] = clamp(p.y, s[1] + MIN_SIDE, 1);
        }
        d.box.box = b;
        var node = m.boxEls && m.boxEls[d.box.id];
        if (node) place(node, b);
    }

    function onUp(m, e, cancelled) {
        if (m.pan && e.pointerId === m.pan.pointer) { endPan(m, e); return; }
        var d = m.drag;
        if (!d || (d.pointer !== undefined && e.pointerId !== d.pointer)) return;
        try { m.canvas.releasePointerCapture(e.pointerId); } catch (x) { }
        finishDrag(m, d, cancelled ? null : pointOf(m, e), cancelled ? null : e);
    }

    function finishDrag(m, d, p, e) {
        m.drag = null;
        var t = cur(m);
        if (d.mode === "draw") {
            if (d.band && d.band.parentNode) d.band.parentNode.removeChild(d.band);
            if (!p || !t) return;
            var b = [Math.min(d.p0.x, p.x), Math.min(d.p0.y, p.y), Math.max(d.p0.x, p.x), Math.max(d.p0.y, p.y)];
            var bigEnough = e && Math.abs(e.clientX - d.x0) >= MIN_DRAG_PX && Math.abs(e.clientY - d.y0) >= MIN_DRAG_PX
                && b[2] - b[0] >= MIN_SIDE && b[3] - b[1] >= MIN_SIDE;
            if (!bigEnough) return;   // a click on empty space just clears the selection
            if (!m.drawCls) {
                toast(m, "There is no class to draw with - add one in Manage classes.", "warning");
                return;
            }
            if (t.boxes.length >= MAX_BOXES) {
                toast(m, "A tile can have at most " + MAX_BOXES + " boxes.", "warning");
                return;
            }
            pushUndo(t);
            var nb = { id: ++m.seq, cls: m.drawCls, box: b, src: "PERSON" };
            t.boxes.push(nb);
            settle(t);
            m.selected = nb.id;
            changed(m);
            return;
        }
        if (!p) {
            d.box.box = d.start;   // cancelled: put it back
            renderBoxes(m);
            return;
        }
        var moved = d.box.box.some(function (v, i) { return Math.abs(v - d.start[i]) > 1e-6; });
        if (!moved) return;
        pushUndo(t, d.before);
        if (d.box.src === "AI") d.box.src = "AI_EDIT";
        changed(m);
    }

    // A drag still in progress when the tile changes (or Save is pressed) is finished or dropped.
    function endDrag(m, keep) {
        var d = m.drag;
        if (!d) return;
        if (d.mode === "draw" || !keep) finishDrag(m, d, null, null);
        else finishDrag(m, d, d.p0, null);
    }

    // ---- clicks, typing, keys ---------------------------------------------------------------
    function onClick(m, e) {
        lastId = m.elementId;
        var b = e.target.closest ? e.target.closest("[data-act]") : null;
        if (!b || !m.root.contains(b)) {
            // a click on a box's row, beside its controls, picks the box (16 Nov 2026: the row-click code further down
            // was never reached, as a row has no data-act; picking from the list shows which AIs drew a box)
            var picked = e.target.closest ? e.target.closest(".tl-brow") : null;
            if (picked && m.root.contains(picked)) selectBox(m, parseInt(picked.getAttribute("data-id"), 10));
            return;
        }
        var act = b.getAttribute("data-act");
        if (act === "tile") { openTile(m, b.getAttribute("data-no")); return; }
        if (act === "prev") { go(m, -1); return; }
        if (act === "next") { go(m, 1); return; }
        if (act === "zoom-in" || act === "zoom-out") { zoomAt(m, 0.5, 0.5, act === "zoom-in" ? 1.25 : 1 / 1.25); return; }
        if (act === "zoom-fit") { fitZoom(m); return; }
        if (act === "filter") {
            var f = b.getAttribute("data-f");
            if (LEVELS[f]) toggleLevel(m, f);
            else setFilter(m, f);
            return;
        }
        if (act === "sum") { pickSummary(m, b.getAttribute("data-cls"), b.getAttribute("data-k")); return; }
        if (act === "sum-clear") { clearPick(m); refind(m); return; }   // the AI picked stays
        if (act === "find-cls") { setPick(m, m.levels, null); refind(m); return; }
        if (act === "ai") { pickAi(m, b.getAttribute("data-ai")); return; }   // the AI switch (11 Dec 2026)
        if (act === "find-ai") { pickAi(m, null); return; }
        if (act === "classes") { openModal(m); return; }
        if (act === "compare") { openCompare(m); return; }
        if (act === "cls") { pickClass(m, b.getAttribute("data-code")); return; }
        if (act === "del") { deleteBox(m, parseInt(b.getAttribute("data-id"), 10)); return; }
        var row = e.target.closest ? e.target.closest(".tl-brow") : null;
        if (row && act !== "relabel") selectBox(m, parseInt(row.getAttribute("data-id"), 10));
    }

    function selectBox(m, id) {
        var t = cur(m);
        var b = findBox(t, id);
        if (!b) return;
        m.selected = id;
        if (activeClass(m, b.cls)) m.drawCls = b.cls;
        renderBoxes(m);
        paintBoxList(m);
        paintClasses(m);
    }

    function onInput(m, e) {
        if (m.readOnly || e.target !== m.remarkBox) return;
        var t = cur(m);
        if (!t) return;
        t.remark = e.target.value;
        paintTable(m);
        paintSave(m);
        autosave(m);
    }

    function onChange(m, e) {
        var act = e.target.getAttribute && e.target.getAttribute("data-act");
        if (act === "tier") { setTier(m, e.target.getAttribute("data-tier"), e.target.checked); return; }   // view only can filter too
        if (m.readOnly) return;
        if (act === "done") setDone(m, e.target.checked);
        else if (act === "relabel") relabel(m, parseInt(e.target.getAttribute("data-id"), 10), e.target.value);
    }

    // Table rows open with Enter / Space too.
    function onRowKey(m, e) {
        if ((e.key === "Enter" || e.key === " ") && e.target.tagName === "TR" && e.target.getAttribute("data-act") === "tile") {
            e.preventDefault();
            openTile(m, e.target.getAttribute("data-no"));
        }
    }

    // Pointing at a box's row lights up the box, and the other way round.
    function onHover(m, e, on) {
        var row = e.target.closest ? e.target.closest(".tl-brow") : null;
        var boxEl = e.target.closest ? e.target.closest(".tl-box") : null;
        var id = row ? row.getAttribute("data-id") : boxEl ? boxEl.getAttribute("data-id") : null;
        if (id == null) return;
        if (m.boxEls && m.boxEls[id]) m.boxEls[id].classList.toggle("tl-hot", on);
        var r = m.boxList.querySelector('.tl-brow[data-id="' + id + '"]');
        if (r) r.classList.toggle("tl-sel", on || parseInt(id, 10) === m.selected);
    }

    function activeMount() {
        var m = lastId && mounts[lastId];
        if (m && m.root && document.body.contains(m.root) && m.root.offsetParent !== null) return m;
        var found = null;
        Object.keys(mounts).forEach(function (k) {
            var x = mounts[k];
            if (!found && x.root && document.body.contains(x.root) && x.root.offsetParent !== null) found = x;
        });
        return found;
    }

    function onKey(e) {
        var m = activeMount();
        if (!m) return;
        if (m.modal) {
            if (e.key === "Escape") { e.preventDefault(); closeModal(m); }
            return;
        }
        var t = e.target;
        if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
        if (e.ctrlKey || e.metaKey) {
            if ((e.key === "z" || e.key === "Z") && !e.shiftKey && !m.readOnly) {
                e.preventDefault();
                endDrag(m, false);
                undo(m);
            }
            return;
        }
        if (e.altKey) return;
        var k = e.key;
        if (k >= "1" && k <= "9") {
            var a = activeClasses(m)[parseInt(k, 10) - 1];
            if (a) { e.preventDefault(); pickClass(m, a.code); }
        } else if ((k === "Delete" || k === "Backspace") && m.selected != null) {
            e.preventDefault();
            deleteBox(m, m.selected);
        } else if (k === "Escape") {
            if (m.drag) endDrag(m, false);
            else if (m.selected != null) {
                m.selected = null;
                renderBoxes(m);
                paintBoxList(m);
            }
        }
    }
    document.addEventListener("keydown", onKey);

    // ---- Compare AIs ------------------------------------------------------------------------------
    // Several AIs (23 Nov 2026, the user's design): the open tile once per AI, each picture with the boxes that AI drew
    // itself, coloured by how many AIs agree with it - green all of them, amber two, red only this one (the "3/3" on the
    // tag says it in words too). Pointing at a box lights up the same spot in every picture; an AI that didn't find it
    // gets a dashed "not found" outline there, and the line under the pictures says who found what and how the spot
    // stands on the tile now. A click on a box closes the popup and picks that box on the tile, ready to fix or delete
    // (the user's pick over "a click keeps it lit"); a box deleted on the tile, or left out by its unticked group, can't
    // be gone to - the line says why. The mouse wheel zooms all the pictures together and holding the wheel down and
    // dragging moves them, as on the tile (- 100% + Fit too). Prev / Next move the screen to the next tile as its own
    // Prev / Next do, so closing leaves the labeller on the tile they last looked at; every tile opens whole; no keys
    // (the tile-moving keys were taken out on 2 Oct). Nothing here changes the tile.
    // The BO (GetAiViewsFromJs, the server's GetAiViews) sends the tile's spots as the cloud job made them, each AI with
    // its own box: {ok, no, of, failed: [ai], spots: [{spot, cls, box, agree, ais: [{model, cls, box}]}], message},
    // boxes as fractions of the tile; spot = the spot number its box on the tile carries too (GetLabelling's box
    // "spot"), "" when not known. A photo labelled before each AI's own boxes were kept answers ok false with a message.
    var COMPARE_CSS_ID = "trn-label-compare-v1";
    var CMP_HINT = "Point at a box to see it in every picture. Click it to go to it on the tile.";

    function injectCompareCss() {
        if (document.getElementById(COMPARE_CSS_ID)) return;
        var css = [
            ".tl-mask.tl-cmpmask{padding-top:24px}",
            ".tl-dlg.tl-cmp{width:min(1480px,100%)}",
            ".tl-cmp :focus-visible{outline:2px solid #6E45A8;outline-offset:2px}",
            ".tl-cmp .tl-dlg-top h2 small{font-weight:400;color:#6B6475;margin-left:8px;font-size:12.5px}",
            ".tl-cmp .tl-dlg-top .tl-zb{color:#1F1B24}",
            ".tl-cmp .tl-dlg-top .tl-zlvl{color:#6B6475}",
            ".tl-cmp .tl-dlg-body{gap:12px}",
            ".tl-cmp-key{display:flex;flex-wrap:wrap;align-items:center;gap:6px 18px;font-size:12px;color:#4A4352}",
            ".tl-cmp-key i{display:inline-block;width:16px;height:10px;border-radius:2px;margin-right:6px;vertical-align:-1px;background:var(--c);box-shadow:0 0 0 1px rgba(0,0,0,.35)}",
            ".tl-cmp-key .tl-cmp-hint{margin-left:auto;color:#6B6475}",
            ".tl-cmp-grid{display:grid;gap:14px}",
            ".tl-cmp-grid.tl-cmp-wait{opacity:.45}",
            ".tl-cmp-col{display:flex;flex-direction:column;gap:6px;min-width:0}",
            ".tl-cmp-head{display:flex;align-items:baseline;gap:8px;flex-wrap:wrap}",
            ".tl-cmp-head b{font-size:14px}",
            ".tl-cmp-head span{font-size:12px;color:#6B6475}",
            ".tl-cmp-pic{position:relative;overflow:hidden;background:#1F1D24;border-radius:3px;line-height:0;user-select:none;-webkit-user-select:none}",
            // zoom: each picture's image and boxes sit in one layer that is scaled and moved; lines and tags keep their size (--ci)
            ".tl-cmp-zl{position:relative;transform-origin:0 0;--ci:1}",
            ".tl-cmp-zl img{display:block;width:100%;height:auto;pointer-events:none}",
            ".tl-cmp-pic.tl-cmp-panning,.tl-cmp-pic.tl-cmp-panning *{cursor:grabbing!important}",
            ".tl-cmp-boxes{position:absolute;inset:0}",
            ".tl-cmp-ghosts{pointer-events:none}",
            ".tl-c-likely{--c:#46E68A;--t:#187A42;--tt:#FFFFFF}",
            ".tl-c-maybe{--c:#FFC233;--t:#FFC233;--tt:#3A2A00}",
            ".tl-c-check{--c:#FF5A5A;--t:#C9302C;--tt:#FFFFFF}",
            ".tl-cbox{position:absolute;appearance:none;margin:0;padding:0;background:transparent;border:calc(2.5px*var(--ci)) solid var(--c);border-radius:1px;box-shadow:0 0 0 calc(1px*var(--ci)) rgba(0,0,0,.75),inset 0 0 0 calc(1px*var(--ci)) rgba(0,0,0,.5);cursor:pointer;transition:opacity .12s}",
            ".tl-cbox.tl-cbox-gone{cursor:default}",
            ".tl-cbox:focus-visible{outline:calc(2px*var(--ci)) solid #fff;outline-offset:calc(2px*var(--ci))}",
            ".tl-ctag{position:absolute;left:calc(-2.5px*var(--ci));bottom:100%;font:700 10.5px/1.25 Roboto,Arial,sans-serif;padding:2px 5px;border-radius:2px 2px 0 0;white-space:nowrap;pointer-events:none;background:var(--t);color:var(--tt);transform:scale(var(--ci));transform-origin:0 100%}",
            ".tl-ctag em{font-style:normal;margin-left:5px;opacity:.92}",
            ".tl-low .tl-ctag{bottom:auto;top:0;border-radius:0 0 2px 0;transform-origin:0 0}",
            ".tl-cmp-lit .tl-cbox{opacity:.2}",
            ".tl-cmp-lit .tl-cbox.tl-on{opacity:1;z-index:2;border-width:calc(3.5px*var(--ci));box-shadow:0 0 0 calc(1px*var(--ci)) rgba(0,0,0,.8),0 0 0 calc(4px*var(--ci)) rgba(255,255,255,.5),inset 0 0 0 calc(1px*var(--ci)) rgba(0,0,0,.5)}",
            ".tl-cghost{position:absolute;z-index:1;border:calc(2px*var(--ci)) dashed #fff;box-shadow:0 0 0 calc(1px*var(--ci)) rgba(0,0,0,.7)}",
            ".tl-cghost .tl-ctag{left:calc(-2px*var(--ci));background:#4A4452;color:#fff;font-weight:600}",
            ".tl-cmp-none{position:absolute;left:8px;bottom:8px;z-index:3;line-height:1.3;background:rgba(20,16,28,.8);color:#fff;font-size:11.5px;padding:3px 8px;border-radius:3px;pointer-events:none}",
            ".tl-cmp-line{min-height:44px;display:flex;flex-wrap:wrap;align-items:center;gap:6px 14px;font-size:13px;padding:8px 12px;border:1px solid #E1DCE8;border-radius:4px;background:#FBFAFD}",
            ".tl-cmp-line .tl-cmp-on{display:inline-flex;align-items:center;gap:6px;color:#4A4352;white-space:nowrap}",
            ".tl-cmp-idle{color:#6B6475}",
            ".tl-cmp-foot{margin:0;font-size:11.5px;color:#6B6475}",
            "@media (max-width:900px){.tl-cmp-grid{grid-template-columns:minmax(0,1fr)!important}.tl-cmp-key .tl-cmp-hint{margin-left:0}}",
            "@media (prefers-reduced-motion:reduce){.tl-cbox{transition:none}}"
        ].join("\n");
        document.head.appendChild(el("style", { id: COMPARE_CSS_ID, text: css }));
    }

    // The photo's AIs in their order (m.ais, see aiListOf) and how each looked (":zoom" = 4 close-ups; unknown when the
    // photo's AI model text isn't trusted), then any other AI the tile's spots name.
    function compareAis(m, spots) {
        var out = m.ais.map(function (ai) { return { ai: ai, zoom: Object.prototype.hasOwnProperty.call(m.aiZoom, ai) ? m.aiZoom[ai] : null }; });
        spots.forEach(function (s) { s.ais.forEach(function (x) { if (!out.some(function (a) { return a.ai === x.ai; })) out.push({ ai: x.ai, zoom: null }); }); });
        return out;
    }

    function cmpTier(n, of) { return n >= of ? "likely" : n >= 2 ? "maybe" : "check"; }

    // The pictures in words, for any number of AIs: "both pictures", "all three pictures", "all five pictures"
    var NUM_WORDS = ["no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
    function picturesText(n) { return n === 2 ? "both pictures" : n < 2 ? "the picture" : "all " + (NUM_WORDS[n] || n) + " pictures"; }

    // The box of a spot on the open tile, by its spot number: the box, null when it is gone (deleted), undefined when
    // the spot has no number (nothing to look for).
    function tileBoxOf(m, s) {
        var t = cur(m);
        if (!t || !s || !s.spot) return undefined;
        return t.boxes.filter(function (b) { return b.spot === s.spot; })[0] || null;
    }

    function openCompare(m) {
        var t = cur(m);
        if (m.modal || !t || !m.tiered) return;
        injectCompareCss();
        var o = { kind: "compare", spots: [], ais: [], pics: [], of: 0, grid: null, line: null, hint: null, req: 0,
                  zoom: { z: 1, fx: 0, fy: 0 }, pan: null, downOnMask: false };
        m.modal = o;   // Esc closes it and the tile's keys rest while it is open (onKey); closeModal takes it away
        var tid = m.elementId + "__tl_cmp";
        o.title = el("h2", { id: tid });
        setCompareTitle(o, t);
        o.zoomOut = el("button", { type: "button", cls: "tl-zb", "data-c": "zoom-out", "aria-label": "Zoom out", title: "Zoom out", text: "−" });
        o.zoomLvl = el("span", { cls: "tl-zlvl", text: "100%" });
        o.zoomIn = el("button", { type: "button", cls: "tl-zb", "data-c": "zoom-in", "aria-label": "Zoom in", title: "Zoom in", text: "+" });
        o.zoomFit = el("button", { type: "button", cls: "tl-zb", "data-c": "zoom-fit", title: "Show the whole tile", text: "Fit" });
        o.prevBtn = el("button", { type: "button", cls: "tl-nav", "data-c": "prev", text: "‹ Prev" });
        o.nextBtn = el("button", { type: "button", cls: "tl-nav", "data-c": "next", text: "Next ›" });
        o.closeBtn = el("button", { type: "button", cls: "tl-close", "data-c": "close", "aria-label": "Close", text: "✕" });
        o.body = el("div", { cls: "tl-dlg-body" }, [el("div", { cls: "tl-cmp-idle", text: "Loading…" })]);
        o.dlg = el("div", { cls: "tl-dlg tl-cmp", role: "dialog", "aria-modal": "true", "aria-labelledby": tid }, [
            el("div", { cls: "tl-dlg-top" }, [
                o.title,
                o.zoomGroup = el("span", { cls: "tl-zoom", role: "group", "aria-label": "Zoom " + picturesText(m.ais.length) }, [o.zoomOut, o.zoomLvl, o.zoomIn, o.zoomFit]),
                o.prevBtn, o.nextBtn, o.closeBtn
            ]),
            o.body
        ]);
        o.el = el("div", { cls: "tl-mask tl-cmpmask" }, [o.dlg]);
        o.el.addEventListener("click", function (e) { onCompareClick(m, o, e); });
        o.el.addEventListener("mouseover", function (e) { onComparePoint(m, o, e, true); });
        o.el.addEventListener("mouseout", function (e) { onComparePoint(m, o, e, false); });
        o.el.addEventListener("focusin", function (e) { onComparePoint(m, o, e, true); });
        o.el.addEventListener("focusout", function (e) { onComparePoint(m, o, e, false); });
        o.el.addEventListener("wheel", function (e) { onCompareWheel(o, e); }, { passive: false });
        o.el.addEventListener("pointerdown", function (e) { onComparePanStart(o, e); });
        o.el.addEventListener("pointermove", function (e) { if (o.pan && e.pointerId === o.pan.pointer) moveComparePan(o, e); });
        o.el.addEventListener("pointerup", function (e) { if (o.pan && e.pointerId === o.pan.pointer) endComparePan(o, e); });
        o.el.addEventListener("pointercancel", function (e) { if (o.pan && e.pointerId === o.pan.pointer) endComparePan(o, e); });
        // a middle-button press must not start the browser's own auto-scroll over the pictures
        o.el.addEventListener("mousedown", function (e) { if (e.button === 1 && e.target.closest && e.target.closest(".tl-cmp-pic")) e.preventDefault(); });
        document.body.appendChild(o.el);
        o.opener = document.activeElement;
        o.closeBtn.focus();
        loadCompare(m, o);
    }

    // The screen's open tile in the popup: Prev / Next (off at the ends, like the screen's), zoom back to the whole tile,
    // then its pictures and title together. Meanwhile the pictures on show fade (the title still theirs, so the two never
    // disagree), and only the latest answer is drawn (Next pressed quickly).
    function loadCompare(m, o) {
        var t = cur(m);
        if (!t) return;
        var req = ++o.req;
        o.zoom = { z: 1, fx: 0, fy: 0 };
        applyCompareZoom(o);
        if (o.grid) o.grid.classList.add("tl-cmp-wait");
        var had = document.activeElement;
        o.prevBtn.disabled = neighbour(m, -1) == null;
        o.nextBtn.disabled = neighbour(m, 1) == null;
        if (had === o.nextBtn && o.nextBtn.disabled) (o.prevBtn.disabled ? o.closeBtn : o.prevBtn).focus();   // the last tile
        if (had === o.prevBtn && o.prevBtn.disabled) (o.nextBtn.disabled ? o.closeBtn : o.nextBtn).focus();   // the first tile
        Promise.all([call(m, "GetAiViewsFromJs", String(t.no)), loadTile(m, t.no)]).then(function (got) {
            if (m.modal !== o || req !== o.req) return;
            setCompareTitle(o, t);
            var r = parse(got[0]);
            if (!r || !r.ok) { compareMsg(o, (r && r.message) || "The AIs' boxes could not be loaded."); return; }
            paintCompare(m, o, t, r, got[1]);
        }, function () {
            if (m.modal !== o || req !== o.req) return;
            setCompareTitle(o, t);
            compareMsg(o, "The AIs' boxes could not be loaded.");
        });
    }

    function setCompareTitle(o, t) {
        o.title.textContent = "";
        o.title.appendChild(document.createTextNode("How each AI saw tile " + t.no));
        o.title.appendChild(el("small", { text: "row " + t.row + ", col " + t.col }));
    }

    function compareMsg(o, text) {
        o.body.textContent = "";
        o.grid = null;
        o.pics = [];
        o.body.appendChild(el("div", { cls: "tl-dlg-msg", role: "alert", text: text }));
    }

    function paintCompare(m, o, t, r, img) {
        var of = parseInt(r.of, 10) || 0;
        o.of = of;
        o.spots = (r.spots || []).map(function (s) {
            return {
                spot: trim(s.spot), cls: trim(s.cls), box: boxOf(s.box), agree: parseInt(s.agree, 10) || 0,
                ais: (s.ais || []).map(function (a) { return { ai: trim(a.model).split("/").pop(), cls: trim(a.cls), box: boxOf(a.box) }; })
                    .filter(function (a) { return a.ai && a.box; })
            };
        }).filter(function (s) { return s.box && s.ais.length; });
        o.ais = compareAis(m, o.spots);
        o.zoomGroup.setAttribute("aria-label", "Zoom " + picturesText(o.ais.length));
        var failed = (r.failed || []).map(function (x) { return trim(x).split("/").pop(); });
        o.body.textContent = "";

        var key = [el("span", {}, [el("i", { cls: "tl-c-likely" }), of > 2 ? "All " + of + " agree" : "Both agree"])];
        if (of > 2) key.push(el("span", {}, [el("i", { cls: "tl-c-maybe" }), maybeText(of) + " agree"]));   // 4 AIs 2–3 agree
        key.push(el("span", {}, [el("i", { cls: "tl-c-check" }), "Only this AI"]));
        o.hint = el("span", { cls: "tl-cmp-hint" });
        key.push(o.hint);
        o.body.appendChild(el("div", { cls: "tl-cmp-key" }, key));

        o.grid = el("div", { cls: "tl-cmp-grid" });
        o.grid.style.gridTemplateColumns = "repeat(" + Math.max(o.ais.length, 1) + ", minmax(0, 1fr))";
        o.pics = [];
        o.ais.forEach(function (a) {
            var mine = [];
            o.spots.forEach(function (s, i) { s.ais.forEach(function (x) { if (x.ai === a.ai) mine.push({ i: i, s: s, x: x }); }); });
            var boxes = el("div", { cls: "tl-cmp-boxes" });
            mine.forEach(function (p) {
                var same = p.s.ais.filter(function (y) { return y.cls === p.x.cls; }).length;
                var name = classOf(m, p.x.cls).name;
                var tb = tileBoxOf(m, p.s), can = !!tb && boxShown(m, tb);
                var b = el("button", {
                    type: "button", cls: "tl-cbox tl-c-" + cmpTier(same, of) + (p.x.box[1] < 0.06 ? " tl-low" : "") + (can ? "" : " tl-cbox-gone"),
                    "data-spot": String(p.i),
                    "aria-label": aiName(a.ai) + ": " + name + ", " + same + " of " + of + " agree" +
                        (can ? ". Click to go to it on the tile" : tb === null ? ". Deleted on the tile" : tb ? ". Left out on the tile" : "")
                }, [el("span", { cls: "tl-ctag" }, [name, el("em", { text: same + "/" + of })])]);
                place(b, p.x.box);
                boxes.appendChild(b);
            });
            var ghosts = el("div", { cls: "tl-cmp-boxes tl-cmp-ghosts", "aria-hidden": "true" });
            var layer = el("div", { cls: "tl-cmp-zl" }, [el("img", { src: img, alt: "Tile " + t.no + " with " + aiName(a.ai) + "'s boxes" }), ghosts, boxes]);
            var pic = el("div", { cls: "tl-cmp-pic" }, [layer]);
            pic.style.aspectRatio = t.w + " / " + t.h;
            var note = failed.indexOf(a.ai) >= 0 ? aiName(a.ai) + " didn't answer for this tile."
                : !mine.length ? aiName(a.ai) + " found nothing on this tile." : "";
            if (note) pic.appendChild(el("div", { cls: "tl-cmp-none", text: note }));
            var how = a.zoom === true ? "looked at 4 close-ups · " : a.zoom === false ? "looked at the whole tile · " : "";
            o.grid.appendChild(el("div", { cls: "tl-cmp-col" }, [
                el("div", { cls: "tl-cmp-head" }, [el("b", { text: aiName(a.ai) }), el("span", { text: how + mine.length + (mine.length === 1 ? " box" : " boxes") })]),
                pic
            ]));
            o.pics.push({ ai: a.ai, ghosts: ghosts, layer: layer, pic: pic });
        });
        o.body.appendChild(o.grid);
        o.line = el("div", { cls: "tl-cmp-line", role: "status", "aria-live": "polite" });
        o.body.appendChild(o.line);
        o.body.appendChild(el("p", { cls: "tl-cmp-foot", text: (o.ais.length > 1 ? "The mouse wheel zooms " + picturesText(o.ais.length) + " together." : "The mouse wheel zooms the picture.") +
            " These are the boxes each AI drew when the photo was labelled; your changes on the tile don't change them." }));
        applyCompareZoom(o);
        lightSpot(m, o, null);
    }

    // One spot lit up in every picture (null: none): its boxes stand out, the others fade, an AI that didn't find it
    // gets a dashed outline, and the line says who found what and how the spot stands on the tile now.
    function lightSpot(m, o, i) {
        if (!o.grid) return;
        var s = i == null ? null : o.spots[i] || null;
        o.grid.classList.toggle("tl-cmp-lit", !!s);
        Array.prototype.forEach.call(o.grid.querySelectorAll(".tl-cbox"), function (b) {
            b.classList.toggle("tl-on", !!s && b.getAttribute("data-spot") === String(i));
        });
        o.pics.forEach(function (p) {
            p.ghosts.textContent = "";
            if (!s || s.ais.some(function (x) { return x.ai === p.ai; })) return;
            var g = el("div", { cls: "tl-cghost" + (s.box[1] < 0.06 ? " tl-low" : "") }, [el("span", { cls: "tl-ctag", text: "not found" })]);
            place(g, s.box);
            p.ghosts.appendChild(g);
        });
        o.line.textContent = "";
        if (!s) {
            o.line.appendChild(el("span", { cls: "tl-cmp-idle", text: o.spots.length ? "Point at a box to see which AIs found that spot." : "None of the AIs found anything on this tile." }));
            return;
        }
        o.line.appendChild(el("span", { text: spotText(m, o, s) }));
        var tb = tileBoxOf(m, s);
        if (tb === null) {
            o.line.appendChild(el("span", { cls: "tl-cmp-on", text: "On the tile: you deleted it." }));
        } else if (tb && !boxShown(m, tb)) {
            o.line.appendChild(el("span", { cls: "tl-cmp-on", text: "On the tile: left out, because " + TIER_NAME[tierOf(tb)] + " is unticked." }));
        } else if (tb) {
            var k = tierOf(tb) || cmpTier(s.agree, o.of);
            o.line.appendChild(el("span", { cls: "tl-cmp-on" }, ["On the tile:", el("span", { cls: "tl-chip tl-" + k, text: TIER_NAME[k] }),
                classOf(m, tb.cls).name + (tb.src === "AI" ? " · " + s.agree + " of " + o.of : " · changed by you")]));
        }
    }

    // "Gemini and Qwen call it Pest damage. GPT didn't find it." - who found the spot and what each called it.
    function spotText(m, o, s) {
        var groups = [];
        s.ais.forEach(function (x) {
            var g = groups.filter(function (y) { return y.cls === x.cls; })[0];
            if (!g) groups.push(g = { cls: x.cls, ais: [] });
            g.ais.push(aiName(x.ai));
        });
        groups.sort(function (a, b) { return b.ais.length - a.ais.length; });
        var missing = o.ais.filter(function (a) { return !s.ais.some(function (x) { return x.ai === a.ai; }); }).map(function (a) { return aiName(a.ai); });
        var name = function (g) { return classOf(m, g.cls).name; };
        if (s.ais.length === 1) return "Only " + groups[0].ais[0] + " found this spot. It calls it " + name(groups[0]) + ".";
        if (groups.length === 1 && !missing.length) return "All " + s.ais.length + " AIs found this spot and call it " + name(groups[0]) + ".";
        var text = groups.map(function (g) { return listText(g.ais) + (g.ais.length > 1 ? " call it " : " calls it ") + name(g) + "."; }).join(" ");
        if (missing.length) text += " " + listText(missing) + " didn't find it.";
        return text;
    }

    function onCompareClick(m, o, e) {
        if (m.modal !== o) return;
        if ((e.target === o.el && o.downOnMask) || (e.target.closest && e.target.closest("[data-c=close]"))) { closeModal(m); return; }
        var c = e.target.closest ? e.target.closest("[data-c]") : null;
        var act = c ? c.getAttribute("data-c") : "";
        if (act === "prev" || act === "next") {
            if (c.disabled) return;
            go(m, act === "prev" ? -1 : 1);   // the screen moves too (and saves the tile it leaves, as always)
            loadCompare(m, o);
            return;
        }
        if (act === "zoom-in" || act === "zoom-out") { compareZoomAt(o, 0.5, 0.5, act === "zoom-in" ? 1.25 : 1 / 1.25); return; }
        if (act === "zoom-fit") { o.zoom = { z: 1, fx: 0, fy: 0 }; applyCompareZoom(o); return; }
        // a box: go to it on the tile - the popup closes and the box is picked, ready to fix or delete
        var b = e.target.closest ? e.target.closest(".tl-cbox") : null;
        if (!b) return;
        var tb = tileBoxOf(m, o.spots[parseInt(b.getAttribute("data-spot"), 10)]);
        if (!tb || !boxShown(m, tb)) return;   // deleted, or left out on the tile: the line under the pictures says so
        closeModal(m);
        if (m.zoom.z > 1) fitZoom(m);         // the whole tile, so the picked box is in view
        selectBox(m, tb.id);
    }

    function onComparePoint(m, o, e, on) {
        if (m.modal !== o || !o.grid || o.pan) return;
        var b = e.target.closest ? e.target.closest(".tl-cbox") : null;
        if (!b) return;
        if (on) { lightSpot(m, o, parseInt(b.getAttribute("data-spot"), 10)); return; }
        var to = e.relatedTarget;
        if (to && to.closest && to.closest(".tl-cbox") === b) return;   // still on the same box
        lightSpot(m, o, null);
    }

    // Zoom: one zoom for all the pictures - z, and where the zoomed layer sits (fx, fy, shares of a picture), as the
    // tile's own zoom (applyZoom / zoomAt).
    function applyCompareZoom(o) {
        var z = o.zoom;
        o.pics.forEach(function (p) {
            p.layer.style.transform = z.z > 1 ? "translate(" + (z.fx * 100) + "%," + (z.fy * 100) + "%) scale(" + z.z + ")" : "";
            p.layer.style.setProperty("--ci", String(1 / z.z));
        });
        o.zoomLvl.textContent = Math.round(z.z * 100) + "%";
        o.zoomOut.disabled = z.z <= 1;
        o.zoomFit.disabled = z.z <= 1;
        o.zoomIn.disabled = z.z >= MAX_ZOOM;
        if (o.hint) o.hint.textContent = z.z > 1 ? "Hold the mouse wheel down and drag to move around. Fit shows the whole tile." : CMP_HINT;
    }

    function compareZoomAt(o, ux, uy, f) {
        var z = o.zoom, z2 = clamp(z.z * f, 1, MAX_ZOOM);
        if (z2 < 1.02) z2 = 1;
        if (z2 === z.z) return;
        var k = z2 / z.z;
        z.fx = clamp(ux - (ux - z.fx) * k, 1 - z2, 0);
        z.fy = clamp(uy - (uy - z.fy) * k, 1 - z2, 0);
        z.z = z2;
        applyCompareZoom(o);
    }

    // The wheel over a picture zooms them all at that spot; at the whole tile, rolling down scrolls as usual; while the
    // wheel is held down (moving the pictures) a roll of it does nothing.
    function onCompareWheel(o, e) {
        var pic = e.target.closest ? e.target.closest(".tl-cmp-pic") : null;
        if (!pic || !o.grid || !o.grid.contains(pic)) return;
        if (o.pan || (e.buttons & 4)) { e.preventDefault(); return; }
        var dy = e.deltaY * (e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 400 : 1);
        if (e.ctrlKey) dy *= 5;   // a trackpad pinch arrives as Ctrl + small steps
        if (!dy || (dy > 0 && o.zoom.z <= 1 && !e.ctrlKey)) return;
        e.preventDefault();
        var r = pic.getBoundingClientRect();
        compareZoomAt(o, (e.clientX - r.left) / (r.width || 1), (e.clientY - r.top) / (r.height || 1), clamp(Math.exp(-dy * 0.0018), 0.5, 2));
    }

    // Holding the wheel down over a picture and dragging moves them all.
    function onComparePanStart(o, e) {
        o.downOnMask = e.target === o.el;
        if (e.button !== 1) return;
        var pic = e.target.closest ? e.target.closest(".tl-cmp-pic") : null;
        if (!pic || !o.grid || !o.grid.contains(pic)) return;
        var r = pic.getBoundingClientRect();
        o.pan = { pointer: e.pointerId, pic: pic, x0: e.clientX, y0: e.clientY, fx0: o.zoom.fx, fy0: o.zoom.fy, w: r.width || 1, h: r.height || 1 };
        o.pics.forEach(function (p) { p.pic.classList.add("tl-cmp-panning"); });
        try { pic.setPointerCapture(e.pointerId); } catch (x) { }
        e.preventDefault();
    }

    function moveComparePan(o, e) {
        var p = o.pan, z = o.zoom;
        z.fx = clamp(p.fx0 + (e.clientX - p.x0) / p.w, 1 - z.z, 0);
        z.fy = clamp(p.fy0 + (e.clientY - p.y0) / p.h, 1 - z.z, 0);
        applyCompareZoom(o);
    }

    function endComparePan(o, e) {
        try { o.pan.pic.releasePointerCapture(e.pointerId); } catch (x) { }
        o.pan = null;
        o.pics.forEach(function (p) { p.pic.classList.remove("tl-cmp-panning"); });
    }

    // ---- Manage classes -----------------------------------------------------------------------
    function openModal(m) {
        if (m.modal) return;
        var o = { rows: [], readOnly: true, busy: false, pop: null };
        m.modal = o;
        o.title = el("h2", { id: m.elementId + "__tl_dlg", text: "Manage classes · " + (m.header.useCase || "") });
        o.count = el("span", { text: "Classes" });
        o.addBtn = el("button", { type: "button", cls: "tl-add", "data-m": "add", text: "+ Add class" });
        o.tbody = el("tbody");
        o.msg = el("div", { cls: "tl-dlg-msg", role: "alert" });
        o.msg.hidden = true;
        o.saveBtn = el("button", { type: "button", cls: "tl-btn tl-primary", "data-m": "save", text: "Save classes" });
        o.closeBtn = el("button", { type: "button", cls: "tl-close", "data-m": "close", "aria-label": "Close", text: "✕" });
        o.dlg = el("div", { cls: "tl-dlg", role: "dialog", "aria-modal": "true", "aria-labelledby": m.elementId + "__tl_dlg" }, [
            el("div", { cls: "tl-dlg-top" }, [o.title, o.closeBtn]),
            el("div", { cls: "tl-dlg-body" }, [
                el("p", { cls: "tl-dlg-intro", text: "Changes apply to every image in this use case. Code is what gets stored for training, display name is what labellers see." }),
                el("div", { cls: "tl-dlg-card" }, [
                    el("div", { cls: "tl-dlg-cap" }, [o.count, o.addBtn]),
                    el("div", { cls: "tl-scroll" }, [el("table", { cls: "tl-ctab" }, [
                        el("thead", {}, [el("tr", {}, ["Seq", "Code", "Display name", "Colour", "Active", "Boxes", ""].map(function (h) { return el("th", { text: h }); }))]),
                        o.tbody
                    ])]),
                    el("div", { cls: "tl-dlg-note", text: "Classes already used on boxes can't be deleted — untick Active to hide them from new labelling." })
                ]),
                o.msg
            ]),
            el("div", { cls: "tl-dlg-foot" }, [el("button", { type: "button", cls: "tl-btn", "data-m": "close", text: "Cancel" }), o.saveBtn])
        ]);
        o.el = el("div", { cls: "tl-mask" }, [o.dlg]);
        o.el.addEventListener("click", function (e) { onModalClick(m, e); });
        o.el.addEventListener("input", function (e) { onModalInput(m, e); });
        o.el.addEventListener("change", function (e) { onModalInput(m, e); });
        document.body.appendChild(o.el);
        o.opener = document.activeElement;
        o.tbody.appendChild(el("tr", {}, [el("td", { colspan: "7", cls: "tl-empty", text: "Loading…" })]));
        paintModalButtons(m);
        o.closeBtn.focus();

        call(m, "GetClassesFromJs").then(function (json) {
            if (m.modal !== o) return;
            var r = parse(json);
            if (!r || !r.ok) {
                showModalMsg(m, (r && r.message) || "The classes could not be loaded.");
                o.tbody.textContent = "";
                return;
            }
            o.readOnly = m.readOnly || !!r.readOnly;
            o.rows = (r.classes || []).map(function (c) {
                return { code: trim(c.code), name: trim(c.name), colour: trim(c.colour) || PALETTE[0], active: c.active !== false, used: parseInt(c.used, 10) || 0, origCode: trim(c.code) };
            });
            renderModalRows(m);
        }, function () {
            if (m.modal === o) showModalMsg(m, "The classes could not be loaded.");
        });
    }

    function closeModal(m) {
        var o = m.modal;
        if (!o) return;
        if (o.el.parentNode) o.el.parentNode.removeChild(o.el);
        m.modal = null;
        if (o.opener && document.body.contains(o.opener)) try { o.opener.focus(); } catch (x) { }
    }

    function showModalMsg(m, text) {
        var o = m.modal;
        if (!o) return;
        o.msg.textContent = text || "";
        o.msg.hidden = !text;
    }

    function paintModalButtons(m) {
        var o = m.modal;
        o.addBtn.disabled = o.readOnly || o.busy;
        o.saveBtn.disabled = o.readOnly || o.busy || !o.rows.length;
        o.saveBtn.hidden = m.readOnly;
        o.saveBtn.textContent = o.busy ? "Saving…" : "Save classes";
    }

    function renderModalRows(m) {
        var o = m.modal;
        o.pop = null;
        o.count.textContent = "Classes (" + o.rows.length + ")";
        o.tbody.textContent = "";
        if (!o.rows.length) {
            o.tbody.appendChild(el("tr", {}, [el("td", { colspan: "7", cls: "tl-empty", text: "No classes yet — add the first one." })]));
        }
        o.rows.forEach(function (r, i) {
            var used = r.used > 0;
            var up = el("button", { type: "button", cls: "tl-mv", "data-m": "up", "data-i": String(i), "aria-label": "Move up", text: "▲" });
            var down = el("button", { type: "button", cls: "tl-mv", "data-m": "down", "data-i": String(i), "aria-label": "Move down", text: "▼" });
            up.disabled = o.readOnly || i === 0;
            down.disabled = o.readOnly || i === o.rows.length - 1;
            var code = el("input", { type: "text", maxlength: "50", "data-m": "code", "data-i": String(i), "aria-label": "Code, row " + (i + 1), spellcheck: "false" });
            code.value = r.code;
            code.disabled = o.readOnly || used;
            if (used) code.title = "Used on " + r.used + " boxes — the code can't change.";
            var name = el("input", { type: "text", maxlength: "100", "data-m": "name", "data-i": String(i), "aria-label": "Display name, row " + (i + 1) });
            name.value = r.name;
            name.disabled = o.readOnly;
            var sw = el("span", { cls: "tl-sw" });
            sw.style.background = r.colour;
            var swBtn = el("button", { type: "button", cls: "tl-swbtn", "data-m": "colour", "data-i": String(i), "aria-label": "Colour, row " + (i + 1), "aria-haspopup": "true" }, [sw, "▾"]);
            swBtn.disabled = o.readOnly;
            var active = el("input", { type: "checkbox", "data-m": "active", "data-i": String(i), "aria-label": "Active, row " + (i + 1) });
            active.checked = r.active;
            active.disabled = o.readOnly;
            var del = el("button", { type: "button", cls: "tl-x", "data-m": "del", "data-i": String(i), "aria-label": "Delete row " + (i + 1), text: "×" });
            del.disabled = o.readOnly || used;
            if (used) del.title = "Used on " + r.used + " boxes — untick Active instead.";
            o.tbody.appendChild(el("tr", {}, [
                el("td", {}, [el("span", { cls: "tl-seq" }, [String(i + 1), up, down])]),
                el("td", {}, [code]),
                el("td", {}, [name]),
                el("td", { cls: "tl-colour" }, [swBtn]),
                el("td", {}, [active]),
                el("td", { cls: "tl-used", text: used ? String(r.used) : "—" }),
                el("td", {}, [del])
            ]));
        });
        paintModalButtons(m);
    }

    function onModalClick(m, e) {
        var o = m.modal;
        if (!o) return;
        // (A click outside the box does not close it: unsaved edits would be lost by a stray click.)
        var b = e.target.closest ? e.target.closest("[data-m]") : null;
        var act = b ? b.getAttribute("data-m") : "";
        if (act !== "colour" && act !== "pick") closePop(o);
        if (!b) return;
        var i = parseInt(b.getAttribute("data-i"), 10);
        if (act === "close") { closeModal(m); return; }
        if (act === "save") { saveClasses(m); return; }
        if (o.readOnly || o.busy) return;
        if (act === "add") {
            var taken = o.rows.map(function (r) { return r.colour.toUpperCase(); });
            var colour = PALETTE.filter(function (p) { return taken.indexOf(p) < 0; })[0] || PALETTE[o.rows.length % PALETTE.length];
            o.rows.push({ code: "", name: "", colour: colour, active: true, used: 0, origCode: "" });
            renderModalRows(m);
            var inputs = o.tbody.querySelectorAll('input[data-m="code"]');
            if (inputs.length) inputs[inputs.length - 1].focus();
            return;
        }
        if (act === "up" && i > 0) { o.rows.splice(i - 1, 0, o.rows.splice(i, 1)[0]); renderModalRows(m); return; }
        if (act === "down" && i < o.rows.length - 1) { o.rows.splice(i + 1, 0, o.rows.splice(i, 1)[0]); renderModalRows(m); return; }
        if (act === "del" && o.rows[i] && !o.rows[i].used) { o.rows.splice(i, 1); renderModalRows(m); return; }
        if (act === "colour") { togglePop(m, b, i); return; }
        if (act === "pick") {
            var row = o.rows[parseInt(b.getAttribute("data-row"), 10)];
            if (row) row.colour = b.getAttribute("data-c");
            renderModalRows(m);
        }
    }

    function togglePop(m, btn, i) {
        var o = m.modal;
        var open = o.pop && o.pop.row === i;
        closePop(o);
        if (open) return;
        var pop = el("div", { cls: "tl-pop", role: "group", "aria-label": "Pick a colour" });
        PALETTE.forEach(function (c) {
            var p = el("button", { type: "button", "data-m": "pick", "data-row": String(i), "data-c": c, "aria-label": c, "aria-pressed": String(o.rows[i].colour.toUpperCase() === c) });
            p.style.background = c;
            pop.appendChild(p);
        });
        btn.parentNode.appendChild(pop);
        o.pop = { row: i, el: pop };
    }

    function closePop(o) {
        if (o.pop && o.pop.el.parentNode) o.pop.el.parentNode.removeChild(o.pop.el);
        o.pop = null;
    }

    function onModalInput(m, e) {
        var o = m.modal;
        if (!o || o.readOnly) return;
        var act = e.target.getAttribute && e.target.getAttribute("data-m");
        var r = o.rows[parseInt(e.target.getAttribute("data-i"), 10)];
        if (!r) return;
        if (act === "code") r.code = e.target.value;
        else if (act === "name") r.name = e.target.value;
        else if (act === "active") r.active = e.target.checked;
    }

    function saveClasses(m) {
        var o = m.modal;
        if (!o || o.readOnly || o.busy) return;
        var problems = [], seen = {};
        o.rows.forEach(function (r, i) {
            r.code = trim(r.code);
            r.name = trim(r.name);
            if (!CODE_RE.test(r.code)) problems.push(r.code ? "Code “" + r.code + "” can only use letters, digits, _ and -." : "Row " + (i + 1) + " needs a code.");
            var key = r.code.toLowerCase();
            if (r.code && seen[key]) problems.push("Code “" + r.code + "” is used twice.");
            seen[key] = true;
        });
        if (o.rows.length && !o.rows.some(function (r) { return r.active; })) problems.push("At least one class must be active.");
        if (problems.length) {
            showModalMsg(m, problems.join(" "));
            return;
        }
        showModalMsg(m, "");
        o.busy = true;
        paintModalButtons(m);
        var list = o.rows.map(function (r) { return { code: r.code, name: r.name || r.code, colour: r.colour, active: r.active, origCode: r.origCode }; });
        call(m, "SaveClassesFromJs", JSON.stringify(list)).then(function (json) {
            o.busy = false;
            var r = parse(json);
            if (m.modal !== o) return;
            if (!r || !r.ok) {
                paintModalButtons(m);
                showModalMsg(m, (r && r.message) || "The classes could not be saved.");
                return;
            }
            setClasses(m, r.classes);
            if (!activeClass(m, m.drawCls)) m.drawCls = firstActive(m);
            closeModal(m);
            repaint(m);
            toast(m, r.message || "Classes saved.", "success");
        }, function () {
            o.busy = false;
            if (m.modal !== o) return;
            paintModalButtons(m);
            showModalMsg(m, "The classes could not be saved - please try again.");
        });
    }

    // ---- Import & export page: pictures in the Image dropdown (added 14 Oct 2026) -------------
    // The platform draws each item of a Select Field as <i class="(its icon classes) pr-2"> and its text. The BO gives
    // every image the icon classes "tl-th tl-th-<id>" and sends the thumbnails here; each becomes one CSS rule, so the
    // dropdown stays the platform's own. Only the thumbnail opens the big picture (the user's call): while the mouse is on
    // it, the photo shows beside the list - up to 600 x 450, on the right when there is room, level with the row, inside
    // the window. The big picture comes from the BO (GetCloudPictureFromJs) the first time and is kept for the next; until
    // it arrives, the thumbnail stands in, blurred, with "Loading…".
    var PICS_CSS_ID = "trn-label-pics-v1";
    var PIC_ID_RE = /^[A-Za-z0-9_-]{1,40}$/;
    var PIC_URI_RE = /^data:image\/(?:jpeg|png|webp);base64,[A-Za-z0-9+\/=]+$/;
    var PIC_MAX_W = 600, PIC_MIN_W = 160, PIC_GAP = 12, PIC_EDGE = 12;
    var PIC_OPEN_MS = 150;   // the mouse rests this long on a thumbnail before the big picture opens
    var PIC_GRACE_MS = 120;  // ...and it stays this long after the mouse leaves, so the next thumbnail doesn't flicker
    var PIC_WATCH_MS = 400;
    var PICS_BASE = [
        "i.tl-th{display:inline-block;width:96px;height:72px;vertical-align:middle;margin:0 10px 0 0;padding:0!important;border-radius:4px;background-color:#E9E5EF;background-position:center;background-size:cover;background-repeat:no-repeat}",
        "i.tl-th+span{vertical-align:middle}",
        ".tl-big{position:fixed;z-index:100001;box-sizing:border-box;overflow:hidden;border:3px solid #fff;border-radius:6px;background-color:#E9E5EF;box-shadow:0 14px 44px rgba(30,14,60,.34),0 2px 6px rgba(30,14,60,.18);pointer-events:none}",
        ".tl-big[hidden]{display:none!important}",
        // longhands only, so the tl-th-<id> rule's picture still applies to the stand-in
        ".tl-big-ph{position:absolute;inset:-10px;background-color:#E9E5EF;background-position:center;background-size:cover;background-repeat:no-repeat;filter:blur(6px)}",
        ".tl-big img{position:absolute;inset:0;width:100%;height:100%;max-width:none;object-fit:cover;transition:opacity .15s ease}",
        ".tl-big.tl-big-wait img,.tl-big.tl-big-fail img{opacity:0}",
        ".tl-big-tag{position:absolute;left:8px;bottom:8px;padding:3px 9px;border-radius:999px;background:rgba(20,12,36,.74);color:#fff;font:500 11px/1.4 Roboto,\"Segoe UI\",Arial,sans-serif}",
        ".tl-big:not(.tl-big-wait):not(.tl-big-fail) .tl-big-tag{display:none}",
        "@media (prefers-reduced-motion:reduce){.tl-big img{transition:none}}"
    ].join("\n");
    var pics = {
        ref: null,          // the BO, for the big pictures
        refs: {},           // the tag of an id (before its "-") -> the BO that gave it: New and the Agent page's popup
                            // are two BOs on one page (23 Oct 2026), and each knows only its own pictures
        thumbs: {},         // id -> thumbnail data URI
        big: {},            // id -> big picture data URI, once fetched
        ratio: {},          // id -> its height / width
        asking: {},         // id -> true while its big picture is on the way
        panel: null, ph: null, img: null, tag: null,
        showing: null,      // {el, id}: the thumbnail the mouse is on
        openTimer: 0, closeTimer: 0, watch: 0,
        listening: false
    };

    // The BO: thumbnails by id, as JSON. reset drops whatever an earlier load of the screen left here.
    function importThumbs(mapJson, dotnetRef, reset) {
        if (reset) dropPics();
        if (dotnetRef) pics.ref = dotnetRef;
        var map = parse(mapJson) || {};
        Object.keys(map).forEach(function (id) {
            var uri = String(map[id] == null ? "" : map[id]);
            if (PIC_ID_RE.test(id) && PIC_URI_RE.test(uri)) {
                pics.thumbs[id] = uri;
                if (dotnetRef) pics.refs[id.split("-")[0]] = dotnetRef;
            }
        });
        writePicsCss();
        listenPics();
        return true;
    }

    function importClear() {
        dropPics();
        var style = document.getElementById(PICS_CSS_ID);
        if (style && style.parentNode) style.parentNode.removeChild(style);
        return true;
    }

    function dropPics() {
        hidePic();
        pics.thumbs = {};
        pics.big = {};
        pics.ratio = {};
        pics.asking = {};
    }

    function writePicsCss() {
        var style = document.getElementById(PICS_CSS_ID);
        if (!style) {
            style = el("style", { id: PICS_CSS_ID });
            document.head.appendChild(style);
        }
        style.textContent = PICS_BASE + "\n" + Object.keys(pics.thumbs).map(function (id) {
            return "i.tl-th-" + id + ",.tl-big-ph.tl-th-" + id + "{background-image:url(\"" + pics.thumbs[id] + "\")}";
        }).join("\n");
    }

    function listenPics() {
        if (pics.listening) return;
        pics.listening = true;
        // capture, so the dropdown's own handlers can't keep these from us
        document.addEventListener("pointerover", onPicOver, true);
        document.addEventListener("pointerout", onPicOut, true);
        document.addEventListener("pointerdown", hidePic, true);
        document.addEventListener("keydown", onPicKey, true);
        document.addEventListener("scroll", followPic, true);
        window.addEventListener("resize", followPic);
        window.addEventListener("blur", hidePic);
    }

    // The thumbnail an event happened on, as {el, id}, or null.
    function thumbOf(node) {
        var t = node && node.closest ? node.closest("i.tl-th") : null;
        if (!t) return null;
        var m = /(?:^|\s)tl-th-([A-Za-z0-9_-]{1,40})(?=\s|$)/.exec(t.className);
        return m ? { el: t, id: m[1] } : null;
    }

    function onPicOver(e) {
        if (e.pointerType && e.pointerType !== "mouse") return;   // a hover needs a mouse
        var th = thumbOf(e.target);
        if (!th) return;
        clearTimeout(pics.closeTimer);
        if (pics.showing && pics.showing.el === th.el) return;
        clearTimeout(pics.openTimer);
        if (pics.panel && !pics.panel.hidden) showPic(th);           // one is open already: follow straight away
        else pics.openTimer = setTimeout(function () { showPic(th); }, PIC_OPEN_MS);
    }

    function onPicOut(e) {
        var th = thumbOf(e.target);
        if (!th || (e.relatedTarget && th.el.contains(e.relatedTarget))) return;
        clearTimeout(pics.openTimer);
        clearTimeout(pics.closeTimer);
        pics.closeTimer = setTimeout(hidePic, PIC_GRACE_MS);
    }

    function onPicKey(e) {
        if (e.key === "Escape" || e.key === "Enter" || e.key === "Tab") hidePic();
    }

    function picPanel() {
        if (pics.panel && document.body.contains(pics.panel)) return pics.panel;
        pics.ph = el("div", { cls: "tl-big-ph" });
        pics.img = el("img", { alt: "" });
        pics.tag = el("span", { cls: "tl-big-tag", text: "Loading…" });
        pics.panel = el("div", { cls: "tl-big", "aria-hidden": "true", hidden: true }, [pics.ph, pics.img, pics.tag]);
        document.body.appendChild(pics.panel);
        return pics.panel;
    }

    function showPic(th) {
        if (!document.body.contains(th.el) || th.el.offsetParent === null) { hidePic(); return; }
        var panel = picPanel();
        pics.showing = th;
        if (!placePic(th)) { hidePic(); return; }
        pics.ph.className = "tl-big-ph tl-th-" + th.id;
        panel.classList.remove("tl-big-fail");
        if (pics.big[th.id]) {
            if (pics.img.getAttribute("src") !== pics.big[th.id]) pics.img.src = pics.big[th.id];
            panel.classList.remove("tl-big-wait");
        } else {
            pics.img.removeAttribute("src");
            pics.tag.textContent = "Loading…";
            panel.classList.add("tl-big-wait");
            askPic(th.id);
        }
        panel.hidden = false;
        clearInterval(pics.watch);
        pics.watch = setInterval(watchPic, PIC_WATCH_MS);
    }

    function askPic(id) {
        if (pics.asking[id]) return;
        var ref = pics.refs[String(id).split("-")[0]] || pics.ref;
        if (!ref) { failPic(id, "No picture"); return; }
        pics.asking[id] = true;
        Promise.resolve().then(function () {
            return ref.invokeMethodAsync("GetCloudPictureFromJs", id);
        }).then(function (json) {
            delete pics.asking[id];
            var r = parse(json);
            var uri = r && r.ok ? String(r.picture || "") : "";
            if (!PIC_URI_RE.test(uri)) { failPic(id, "The photo could not be loaded"); return; }
            pics.big[id] = uri;
            if (r.width > 0 && r.height > 0) pics.ratio[id] = r.height / r.width;
            if (pics.showing && pics.showing.id === id) showPic(pics.showing);   // in place, at the photo's own shape
        }, function () {
            delete pics.asking[id];
            failPic(id, "The photo could not be loaded");
        });
    }

    // Not kept as fetched, so the next time the mouse comes back it is asked for again.
    function failPic(id, text) {
        if (!pics.showing || pics.showing.id !== id || !pics.panel) return;
        pics.tag.textContent = text;
        pics.panel.classList.remove("tl-big-wait");
        pics.panel.classList.add("tl-big-fail");
    }

    // Beside the dropdown's list - on the right when there is room, else on the side with more - level with the row and
    // inside the window. False when there isn't room for a useful size.
    function placePic(th) {
        var list = th.el.closest(".dx-overlay-content") || th.el.closest(".dx-list") || th.el.parentNode;
        var row = th.el.closest(".dx-list-item") || th.el;
        var lr = list.getBoundingClientRect(), rr = row.getBoundingClientRect();
        var vw = document.documentElement.clientWidth || window.innerWidth;
        var vh = document.documentElement.clientHeight || window.innerHeight;
        var ratio = pics.ratio[th.id] || 0.75;
        var roomR = vw - PIC_EDGE - PIC_GAP - lr.right, roomL = lr.left - PIC_GAP - PIC_EDGE;
        var onRight = roomR >= 360 || roomR >= roomL;
        var w = Math.min(PIC_MAX_W, onRight ? roomR : roomL), h = Math.round(w * ratio);
        if (h > vh - 2 * PIC_EDGE) { h = vh - 2 * PIC_EDGE; w = Math.round(h / ratio); }
        if (w < PIC_MIN_W) return false;
        var x = onRight ? lr.right + PIC_GAP : lr.left - PIC_GAP - w;
        var y = clamp(rr.top + rr.height / 2 - h / 2, PIC_EDGE, vh - PIC_EDGE - h);
        var s = pics.panel.style;
        s.left = Math.round(x) + "px";
        s.top = Math.round(y) + "px";
        s.width = Math.round(w) + "px";
        s.height = Math.round(h) + "px";
        return true;
    }

    function followPic() {
        if (pics.showing && pics.panel && !pics.panel.hidden && !placePic(pics.showing)) hidePic();
    }

    // The dropdown can close, or redraw its items, under a mouse that doesn't move - and then no "out" comes.
    function watchPic() {
        var th = pics.showing;
        if (!th || !document.body.contains(th.el) || th.el.offsetParent === null) hidePic();
    }

    function hidePic() {
        clearTimeout(pics.openTimer);
        clearTimeout(pics.closeTimer);
        clearInterval(pics.watch);
        pics.showing = null;
        if (pics.panel) pics.panel.hidden = true;
    }

    // ---- Import & export page: the Export tab's look (the user's design, 16 Oct 2026) ---------
    // The tab's fields are the platform's own. These rules only add the "1. Dataset" / "2. Train" headings over its two
    // columns and make Advanced settings a purple link (the BO gives that button the theme's btn-link class, so the
    // platform doesn't make it btn-primary). The platform names each element "<screen instance>__<FIELD_ID>", so the
    // rules match on the end of the id and need nothing from the BO.
    var EXPORT_CSS_ID = "trn-label-export-v1";
    var EXPORT_CSS = [
        // "1. Dataset" over the Use case box; "2. Train" at the top of the right column - the column (a flex column) that
        // holds Advanced settings or LIT_TRAIN, whatever fields the user puts above them (the Form Builder can move them)
        'div[id$="__EXPORT_USE_CASE_Container"]::before,div:has(> div[id$="EpfSubContainer_BTN_ADVANCED"])::before,div:has(> div[id$="EpfSubContainer_LIT_TRAIN"])::before{display:block;margin:0 0 10px;color:#24212B;font-weight:700;font-size:14px;text-decoration:underline;text-underline-offset:3px}',
        'div[id$="__EXPORT_USE_CASE_Container"]::before{content:"1. Dataset"}',
        'div:has(> div[id$="EpfSubContainer_BTN_ADVANCED"])::before,div:has(> div[id$="EpfSubContainer_LIT_TRAIN"])::before{content:"2. Train";margin-top:12px}',
        'button[id$="__BTN_ADVANCED"].btn-link{color:var(--epf-primary-color,#6E45A8)!important;background:transparent!important;border-color:transparent!important;box-shadow:none!important;text-align:left;padding-left:0!important;padding-right:0!important;min-height:0!important;font-weight:600;text-decoration:none}',
        'button[id$="__BTN_ADVANCED"].btn-link:hover .field-button-label,button[id$="__BTN_ADVANCED"].btn-link:focus-visible .field-button-label{text-decoration:underline}',
        // the right column: the platform lets every field of a column grow to the column's height (flex-grow-1 on its
        // EpfSubContainer_<FIELD_ID> box), so beside the tall left side they spread out; these keep their own height
        'div[id$="EpfSubContainer_EXPORT_RUN_NAME"],div[id$="EpfSubContainer_BTN_ADVANCED"],div[id$="EpfSubContainer_EXPORT_EPOCHS"],div[id$="EpfSubContainer_LIT_TRAIN"]{flex-grow:0!important}'
    ].join("\n");

    function exportLook() {
        if (document.getElementById(EXPORT_CSS_ID)) return;
        document.head.appendChild(el("style", { id: EXPORT_CSS_ID, text: EXPORT_CSS }));
    }

    // ---- Import & export page: the Training runs tab (the user's design, trimmed 16 Oct 2026) --------------------
    // The BO reads the runs of a use case (GetTrainingRuns) and hands them here; the whole tab is drawn into the Literal
    // LIT_RUNS: the picked run's header, its steps and status, the final numbers, the score per epoch, the accuracy
    // per class beside the previous run, the log, and the table of runs (click one to see it). While a run is going
    // the BO sends fresh data every few seconds; the run the user picked, and the log they opened, stay as they were.
    var RUNS_CSS_ID = "trn-label-runs-v2";   // v2 (30 Nov 2026): several models in a run
    var RUNS_CSS = [
        '.tl-runs{font:13px/1.45 Roboto,"Segoe UI",Arial,sans-serif;color:#24212B;display:grid;gap:12px;padding:4px 0 10px}',
        ".tl-r-note{padding:10px 2px;color:#5F697F}",
        ".tl-r-head{display:grid;grid-template-columns:repeat(var(--tl-cols,5),minmax(0,1fr));gap:8px}",
        ".tl-r-f{border:1px solid #DED8E7;border-radius:4px;padding:5px 9px;min-width:0;background:#fff}",
        ".tl-r-f label{display:block;font-size:10.5px;color:#686272;margin:0}",
        ".tl-r-f div{font-size:13px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}",
        ".tl-r-prog{border:1px solid #DED8E7;border-radius:6px;padding:12px 14px;display:grid;gap:10px;background:#fff}",
        ".tl-r-steps{display:grid;grid-template-columns:repeat(5,minmax(0,1fr));gap:6px}",
        ".tl-r-st{border-top:4px solid #DED8E7;padding-top:6px;font-size:12px;color:#686272;min-width:0}",
        ".tl-r-st.done{border-color:#4C46B6;color:#24212B}",
        ".tl-r-st.now{border-color:#6A3EA1;color:#24212B;font-weight:700}",
        ".tl-r-st.fail{border-color:#B3261E;color:#B3261E;font-weight:700}",
        ".tl-r-st i{font-style:normal;display:inline-block;width:16px}",
        ".tl-r-line{display:flex;flex-wrap:wrap;gap:6px 12px;align-items:baseline}",
        ".tl-r-pill{font-size:11.5px;font-weight:500;border-radius:10px;padding:2px 9px;white-space:nowrap}",
        ".tl-r-pill.run{background:#E8DEF3;color:#6A3EA1}.tl-r-pill.ok{background:#E8F4EC;color:#2D7A4F}.tl-r-pill.bad{background:#FBEAE8;color:#B3261E}",
        ".tl-r-big{font-size:20px;font-weight:700}",
        ".tl-r-sub{font-size:12px;color:#686272}",
        ".tl-r-banner{border-radius:6px;padding:10px 14px;font-size:13px;background:#E8F4EC;border:1px solid #BFE0CA}",
        ".tl-r-cards{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:8px}",
        ".tl-r-card{border:1px solid #DED8E7;border-radius:4px;padding:9px 11px;min-width:0;background:#fff}",
        ".tl-r-card .k{font-size:11px;color:#686272}.tl-r-card .n{font-size:24px;font-weight:700;font-variant-numeric:tabular-nums;margin:2px 0}",
        ".tl-r-card .n small{font-size:14px;font-weight:500}.tl-r-card .s{font-size:11px;color:#686272}",
        ".tl-r-two{display:grid;grid-template-columns:minmax(0,1.5fr) minmax(0,1fr);gap:12px}",
        ".tl-r-panel{border:1px solid #DED8E7;border-radius:4px;overflow:hidden;min-width:0;background:#fff}",
        ".tl-r-hd{background:#E8DEF3;font-size:12px;font-weight:700;padding:7px 10px;display:flex;justify-content:space-between;gap:8px}",
        ".tl-r-hd span{font-weight:400;color:#686272}",
        ".tl-r-chart{position:relative;padding:6px 8px 4px}",
        ".tl-r-chart svg{display:block;width:100%;height:230px}",
        ".tl-r-tip{position:absolute;pointer-events:none;background:#fff;border:1px solid #DED8E7;border-radius:4px;padding:4px 8px;font-size:11.5px;box-shadow:0 4px 14px rgba(36,33,43,.14);white-space:nowrap;color:#24212B}",
        ".tl-runs table{width:100%;border-collapse:collapse;font-size:12.5px;margin:0}",
        ".tl-runs th,.tl-runs td{text-align:left;padding:7px 10px;border-top:1px solid #DED8E7;font-variant-numeric:tabular-nums;vertical-align:middle}",
        ".tl-runs thead th{border-top:0;font-size:11.5px;color:#686272;font-weight:500}",
        ".tl-r-sw{display:inline-block;width:10px;height:10px;border-radius:2px;margin-right:6px;vertical-align:-1px}",
        ".tl-r-up{color:#2D7A4F}.tl-r-down{color:#B3261E}.tl-r-flat{color:#686272}",
        ".tl-r-foot{font-size:11.5px;color:#686272;padding:7px 10px;border-top:1px solid #DED8E7}",
        ".tl-r-logbtn{justify-self:start;font:500 12px Roboto,\"Segoe UI\",Arial,sans-serif;color:#6A3EA1;background:none;border:0;padding:0;cursor:pointer}",
        '.tl-r-log{background:#1E1A26;color:#E9E4F2;font:11.5px/1.5 "Roboto Mono",Consolas,monospace;border-radius:6px;padding:10px 12px;overflow-x:auto;white-space:pre;max-height:260px;margin:0}',
        ".tl-r-vm{font-size:12px;color:#686272}",
        ".tl-r-wrap{overflow-x:auto}",
        ".tl-r-runs tbody tr{cursor:pointer}.tl-r-runs tbody tr:hover{background:#F6F3FA}.tl-r-runs tbody tr.sel{background:#E8DEF3}",
        ".tl-r-runs tbody tr:focus-visible{outline:2px solid #6A3EA1;outline-offset:-2px}",
        // several models in a run (the user's design of 24 Nov 2026; built 30 Nov)
        ".tl-r-use{font:500 12px Roboto,\"Segoe UI\",Arial,sans-serif;color:#6A3EA1;background:#fff;border:1px solid #CBBFE0;border-radius:4px;padding:5px 11px;cursor:pointer;white-space:nowrap}",
        ".tl-r-use:hover{background:#F6F3FA;border-color:#6A3EA1}.tl-r-use[disabled]{opacity:.6;cursor:default}",
        ".tl-r-use:focus-visible,.tl-r-tabbtn:focus-visible{outline:2px solid #6A3EA1;outline-offset:2px}",
        ".tl-r-tag{display:inline-block;font-size:11px;font-weight:500;border-radius:10px;padding:1px 8px;white-space:nowrap;margin-left:6px}",
        ".tl-r-tag.best{background:#E8F4EC;color:#2D7A4F}.tl-r-tag.same{background:#F1EEF5;color:#5F5869}.tl-r-tag.inuse{background:#6A3EA1;color:#fff}",
        ".tl-r-board td.num{white-space:nowrap}.tl-r-board td.act{text-align:right;width:1%;white-space:nowrap}.tl-r-board td.act .tl-r-tag{margin-left:0}",
        ".tl-r-board .bar{display:block;height:4px;border-radius:2px;margin-top:4px;max-width:140px}",
        ".tl-r-board .mm{display:flex;align-items:center;flex-wrap:wrap;gap:2px 0}",
        ".tl-r-board .why{display:block;font-size:11px;color:#B3261E;margin-top:2px}.tl-r-board .wait,.tl-r-board .why.wait{color:#686272}",
        ".tl-r-board tr.ref td{border-top:1px dashed #CBBFE0;color:#5F5869;background:#FBFAFD}",
        ".tl-r-board td:first-child{width:26px;color:#686272}",
        ".tl-runs td.b{font-weight:700}",
        ".tl-r-legend{display:flex;flex-wrap:wrap;gap:4px 14px;padding:7px 10px 0;font-size:11.5px;color:#24212B}",
        ".tl-r-lg{display:inline-flex;align-items:center;gap:6px}.tl-r-lg i{display:inline-block;width:16px;height:3px;border-radius:2px}",
        ".tl-r-lg i.dash{height:0;border-top:2px dashed #686272;border-radius:0}",
        ".tl-r-tabbtn{font:inherit;font-size:11.5px;color:#6A3EA1;background:none;border:0;padding:0;cursor:pointer;text-decoration:underline}",
        ".tl-r-tip .tt{font-weight:700;margin-bottom:2px}",
        ".tl-r-ctable{max-height:236px;overflow:auto;margin:8px;border:1px solid #DED8E7;border-radius:4px}",
        ".tl-r-ctable thead th{position:sticky;top:0;background:#fff}",
        ".tl-r-fwrap{position:relative;display:inline-flex;align-items:center}",
        ".tl-r-fwrap .tl-r-sw[hidden]{display:none}",
        ".tl-r-fsel{-webkit-appearance:none;appearance:none;font:500 12.5px Roboto,\"Segoe UI\",Arial,sans-serif;color:#24212B;background:#fff;border:1px solid #CBBFE0;border-radius:4px;padding:6px 34px 6px 11px;min-width:220px;height:auto;line-height:1.3;margin:0;cursor:pointer}",
        ".tl-r-fsel:focus-visible,.tl-r-mlink:focus-visible{outline:2px solid #6A3EA1;outline-offset:2px}",
        ".tl-r-mlink{font:inherit;font-weight:700;color:#24212B;background:none;border:0;padding:0;cursor:pointer;text-decoration:underline;text-decoration-color:#CBBFE0;text-underline-offset:3px}",
        ".tl-r-mlink:hover{color:#6A3EA1;text-decoration-color:#6A3EA1}",
        ".tl-r-banner.tl-r-wait{background:#F6F3FA;border-color:#DED8E7}.tl-r-banner.tl-r-bad{background:#FBEAE8;border-color:#F2C4BE}",
        // the summary card: the answer in plain words
        ".tl-r-verdict{border:1px solid #BFE0CA;background:#F1F9F3;border-radius:6px;padding:12px 16px}",
        ".tl-r-verdict .vh{display:flex;align-items:center;flex-wrap:wrap;gap:8px 10px}",
        ".tl-r-verdict .vh b{font-size:16px;font-weight:700;color:#1F1D24}",
        ".tl-r-verdict .vh .tl-r-sw{width:12px;height:12px;margin:0;border-radius:3px}",
        ".tl-r-verdict .vh .tl-r-use,.tl-r-verdict .vh .tl-r-tag{margin-left:auto}",
        ".tl-r-verdict .vh .tl-r-cmp~.tl-r-use,.tl-r-verdict .vh .tl-r-cmp~.tl-r-tag{margin-left:0}",
        ".tl-r-verdict ul{margin:8px 0 0;padding:0 0 0 20px;font-size:13px;line-height:1.55;color:#24212B}",
        ".tl-r-verdict li{margin:1px 0}",
        ".tl-r-verdict .vs{margin-top:8px;font-size:11.5px;color:#5F5869}",
        // Show: the last box of the header row (the whole box opens the list)
        ".tl-r-fshow{position:relative;cursor:pointer}",
        ".tl-r-fshow label{position:relative;z-index:1;pointer-events:none}",
        ".tl-r-fshow .tl-r-fwrap{position:static;display:block}",
        ".tl-r-fshow .tl-r-fsel{position:absolute;inset:0;width:100%;height:100%;min-width:0;margin:0;border:0;border-radius:4px;background:transparent;padding:19px 30px 4px 9px;font:13px/1.45 Roboto,\"Segoe UI\",Arial,sans-serif;color:#24212B}",
        ".tl-r-fshow .tl-r-fsel.dot{padding-left:25px}.tl-r-fshow .tl-r-fsel:focus-visible{outline:none}",
        ".tl-r-fshow .tl-r-sw{position:absolute;left:9px;top:25px;margin:0;z-index:1;pointer-events:none}",
        ".tl-r-fshow::after{content:\"\";position:absolute;right:12px;top:24px;width:6px;height:6px;border-right:1.5px solid #4A4352;border-bottom:1.5px solid #4A4352;transform:rotate(45deg);pointer-events:none}",
        ".tl-r-fshow:hover{border-color:#6A3EA1}.tl-r-fshow:focus-within{border-color:#6A3EA1;box-shadow:0 0 0 1px #6A3EA1}",
        // the folded Details panel: its header bar is the switch
        ".tl-r-det{display:grid;gap:12px;padding:10px}",
        ".tl-r-detbar{width:100%;border:0;border-radius:0;cursor:pointer;text-align:left;font:inherit;font-size:12px;align-items:baseline;color:#24212B}",
        ".tl-r-detbar:hover{background:#DDD0EC}.tl-r-detbar:focus-visible{outline:2px solid #6A3EA1;outline-offset:-2px}",
        // Compare their boxes (the module's Compare AIs styles, plus these)
        ".tl-c-label{--c:#FFFFFF;--t:#FFFFFF;--tt:#1F1B24}",
        ".tl-cmp-key i.tl-cmp-kmiss{background:#1F1D24;border:1.5px dashed #fff}",
        ".tl-cmp-lit .tl-cghost{opacity:.2}.tl-cmp-lit .tl-cghost.tl-on{opacity:1;z-index:2}",
        ".tl-cmpm .tl-cmp-head{align-items:center}.tl-cmpm .tl-cmp-head .tl-r-sw{margin:0}",
        // the timeline, while a run is going
        ".tl-r-tl{border-top:1px solid #EEEAF2;padding-top:10px}",
        ".tl-r-tlg{display:grid;grid-template-columns:minmax(150px,190px) minmax(0,1fr);column-gap:14px;align-items:center}",
        ".tl-r-tlg .ax{position:relative;height:18px;border-bottom:1px solid #E5E1EB;align-self:end}",
        ".tl-r-tlg .tk{position:absolute;bottom:3px;transform:translateX(-50%);font-size:10.5px;color:#8E879A;white-space:nowrap}",
        ".tl-r-tlg .tk.l{transform:none}.tl-r-tlg .tk.r{transform:translateX(-100%)}",
        ".tl-r-tlg .nm{grid-column:1;min-width:0;line-height:1.3}",
        ".tl-r-tlg .n1{display:flex;align-items:center;gap:6px;font-size:12px;white-space:nowrap;overflow:hidden}",
        ".tl-r-tlg .n1 .tl-r-sw{margin:0;flex:none}",
        ".tl-r-tlg .n2{font-size:11px;color:#686272;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}",
        ".tl-r-tlg .n2.now{color:#24212B;font-weight:600}.tl-r-tlg .n2.skip{color:#8E879A}.tl-r-tlg .n2.fail{color:#B3261E}",
        ".tl-r-tlg .trk{grid-column:2;position:relative;align-self:stretch;border-bottom:1px solid #F3F0F6}",
        ".tl-r-tlg .bar{position:absolute;top:50%;height:12px;margin-top:-6px;border-radius:3px;overflow:hidden;box-sizing:border-box}",
        ".tl-r-tlg .bar.wait{border:1.5px dashed #999}",
        ".tl-r-tlg .bar.skip{background:repeating-linear-gradient(135deg,#D3CEDA 0 4px,#F1EEF4 4px 8px);border:1px solid #BDB6C7}",
        ".tl-r-tlg .bar.fail{background:#FBEAE8;border:1.5px solid #B3261E}",
        ".tl-r-tlg .bar i{position:absolute;left:0;top:0;bottom:0}",
        ".tl-r-tlg .ov{position:relative;align-self:stretch;pointer-events:none}",
        ".tl-r-tlg .ln{position:absolute;top:0;bottom:0;border-left:1.5px solid #24212B}",
        ".tl-r-tlg .ln.off{border-left:1.5px dashed #B3261E}",
        ".tl-r-tlg .mk{position:relative;height:16px}",
        ".tl-r-tlg .mk span{position:absolute;top:1px;transform:translateX(-50%);font-size:10.5px;font-weight:600;white-space:nowrap}",
        ".tl-r-tlg .mk span.r{transform:translateX(-100%)}.tl-r-tlg .mk span.l{transform:none}",
        ".tl-r-tlg .mk .now{color:#24212B}.tl-r-tlg .mk .off{color:#B3261E}",
        ".tl-r-tl .ft{font-size:11.5px;color:#5F5869;margin-top:2px}",
        "@media (max-width:900px){.tl-r-head{grid-template-columns:repeat(2,minmax(0,1fr))}.tl-r-cards{grid-template-columns:repeat(2,minmax(0,1fr))}.tl-r-two{grid-template-columns:minmax(0,1fr)}}",
        "@media (max-width:560px){.tl-r-steps{grid-template-columns:minmax(0,1fr)}.tl-r-head{grid-template-columns:minmax(0,1fr)}}"
    ].join("\n");
    var SVG_NS = "http://www.w3.org/2000/svg";
    var runsMounts = {};        // elementId -> {stamp, root, data, picked, logOpen, logAuto}
    var STAGE_AT = { sent: 1, starting_vm: 1, checking_gpu: 1, waiting_gpu: 1, preparing: 1, training: 2, scoring: 3, uploading: 3, finished: 5 };
    var STAGE_TEXT = { sent: "Sent to the VM", starting_vm: "Starting the VM", checking_gpu: "Checking the GPU", waiting_gpu: "Waiting for the GPU",
                       preparing: "Getting the dataset ready", training: "Training", scoring: "Scoring", uploading: "Saving the model" };

    function runsCss() {
        if (!document.getElementById(RUNS_CSS_ID)) document.head.appendChild(el("style", { id: RUNS_CSS_ID, text: RUNS_CSS }));
    }

    // The tab's state and its one root element, made the first time. The Literal's own content stays empty: the BO
    // never puts text in it, because a node of Blazor's removed by us crashes Blazor's next redraw (16 Oct 2026).
    function runsState(elementId) {
        var m = runsMounts[elementId];
        if (!m) {
            m = runsMounts[elementId] = { elementId: elementId, picked: null, logOpen: false, logAuto: null, root: null, data: null, stamp: "",
                                          chartTable: false, boxTile: null, ref: null };
            m.root = el("div", { cls: "tl-runs" });
            m.root.addEventListener("click", function (ev) { runsClick(m, ev.target); });
            m.root.addEventListener("change", function (ev) {     // the Show drop-down (24 Nov 2026)
                var t = ev.target;
                if (t && t.getAttribute && t.getAttribute("data-act") === "show") { m.focus = t.value || null; runsRender(m); }
            });
            m.root.addEventListener("keydown", function (ev) {
                if (ev.key === "Enter" || ev.key === " ") {
                    var row = ev.target.closest ? ev.target.closest("tr[data-run]") : null;
                    if (row) { ev.preventDefault(); runsClick(m, row); }
                }
            });
        }
        return m;
    }

    // The BO: draw (or redraw with fresh data) into the Literal. stamp: this load of the tab, for runsIsMounted.
    // dotnetRef (30 Nov 2026): the BO, for Use this model and Compare their boxes.
    function runsMount(elementId, stamp, json, dotnetRef, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { runsMount(elementId, stamp, json, dotnetRef, tries + 1); }, 50);
            return false;
        }
        runsCss();
        var m = runsState(elementId);
        if (dotnetRef && typeof dotnetRef === "object") m.ref = dotnetRef;
        var data = parse(json);
        if (data) m.data = data;
        m.stamp = stamp;
        runsAttach(host, m.root);
        runsRender(m);
        return true;
    }

    // The BO, while loading or when there is nothing to draw: one line of text in place of the drawing.
    function runsNote(elementId, text, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { runsNote(elementId, text, tries + 1); }, 50);
            return false;
        }
        runsCss();
        var m = runsState(elementId);
        m.data = null;
        runsAttach(host, m.root);
        while (m.root.firstChild) m.root.removeChild(m.root.firstChild);
        m.root.appendChild(el("div", { cls: "tl-r-note", text: text || "" }));
        return true;
    }

    function runsIsMounted(elementId, stamp) {
        var m = runsMounts[elementId], host = document.getElementById(elementId);
        if (!(m && m.stamp === stamp && m.root && host)) return false;
        if (!host.contains(m.root)) runsAttach(host, m.root);
        return host.contains(m.root);
    }

    // Only our own earlier copies go; whatever Blazor drew in the Literal is never touched (see runsState).
    function runsAttach(host, root) {
        Array.prototype.slice.call(host.children).forEach(function (c) {
            if (c !== root && c.classList && c.classList.contains("tl-runs")) host.removeChild(c);
        });
        if (!host.contains(root)) host.appendChild(root);
    }

    function runsClick(m, target) {
        var t = target && target.closest ? target.closest("[data-run],[data-act]") : null;
        if (!t || !m.root.contains(t)) return;
        var act = t.getAttribute("data-act");
        if (t.getAttribute("data-run")) {
            m.picked = t.getAttribute("data-run");
            m.logOpen = false;
            m.boxTile = null;
            m.focus = null;
            runsRender(m);
        } else if (act === "focus") {        // a model's name in the leaderboard: that model on its own
            m.focus = t.getAttribute("data-model") || null;
            runsRender(m);
        } else if (act === "log") {
            m.logOpen = !m.logOpen;
            runsRender(m);
        } else if (act === "ctable") {
            m.chartTable = !m.chartTable;
            runsRender(m);
        } else if (act === "details") {     // the Details panel's header bar opens and folds it
            m.detailsOpen = !m.detailsOpen;
            runsRender(m);
        } else if (act === "cmp") {         // Compare their boxes
            runsCompareLoad(m);
        } else if (act === "use") {         // Use this model
            runsUse(m, t.getAttribute("data-model"));
        }
    }

    // Use this model (30 Nov 2026): the BO keeps it as the use case's model in use on its agent row (UseModelFromJs),
    // says so, and sends the tab fresh data; the button says it is busy meanwhile.
    function runsUse(m, model) {
        if (!m.ref || !m.data || m.data.usingModel || !model || !m.picked) return;
        var data = m.data, version = m.picked;
        data.usingModel = version + "/" + model;
        runsRender(m);
        Promise.resolve().then(function () { return m.ref.invokeMethodAsync("UseModelFromJs", version, model); })
            .catch(function () { return null; })
            .then(function (json) {
                var res = parse(json) || {};
                data.usingModel = null;                      // fresh data from the BO has none anyway
                if (res.ok && res.inUse && m.data === data) data.inUse = res.inUse;
                runsRender(m);
            });
    }

    function f2(x) { return x === null || x === undefined || isNaN(x) ? "–" : Number(x).toFixed(2); }
    function runsBest(h) {
        var b = null;
        (h || []).forEach(function (e) { if (e.map50 !== null && e.map50 !== undefined && (!b || e.map50 > b.map50)) b = e; });
        return b;
    }
    // the finished run before this one (the runs come newest first)
    function runsPrev(runs, r) {
        for (var i = runs.indexOf(r) + 1; i < runs.length; i++) if (runs[i].final) return runs[i];
        return null;
    }
    function runsBad(r) { return r.stage === "failed" || r.stage === "gave_up" || !!r.stopped; }
    function runsStatusText(r) {
        if (r.running) return r.stage === "training" ? "Training · epoch " + ((r.history || []).length + 1) : (STAGE_TEXT[r.stage] || r.stage);
        if (r.stage === "failed") return "Failed";
        if (r.stage === "gave_up") return "Gave up";
        if (r.stopped) return "Stopped answering";
        return "Finished";
    }

    // Draws the tab again with m.data. Built aside and put in at the end (runsSplice): while the Show drop-down has the
    // focus it stays as it is, so fresh data doesn't close it or lose the keyboard's place (24 Nov 2026).
    function runsRender(m) {
        var a = document.activeElement, keep = null;
        if (a && a === m.showSel && m.root.contains(a)) { keep = a; while (keep.parentNode !== m.root) keep = keep.parentNode; }
        m.keepShow = keep;   // the part of the tab holding the focused Show drop-down (the header row)
        var frag = document.createDocumentFragment();
        try { runsDraw(m, frag, m.data); } finally { runsSplice(m, frag); }
    }
    function runsDraw(m, root, d) {
        if (!d) return;
        var runs = d.runs || [];
        if (!d.ok || runs.length === 0) {
            root.appendChild(el("div", { cls: "tl-r-note", text: d.message || ("No training runs for " + (d.useCase || "this use case") +
                " yet. Export & start training (on the Export tab) makes the first.") }));
            return;
        }
        // a run that has just started is shown once by itself, even when another run was picked (23 Nov 2026)
        var started = runs.filter(function (x) { return x.running; })[0];
        if (started && m.followed !== started.version) { m.followed = started.version; m.picked = started.version; m.boxTile = null; m.focus = null; }
        var r = runs.filter(function (x) { return x.version === m.picked; })[0] || runs.filter(function (x) { return x.running; })[0] || runs[0];
        m.picked = r.version;
        var prev = runsPrev(runs, r), h = r.history || [], b = runsBest(h);
        var live = !!r.running, bad = runsBad(r), fin = !live && !bad && !!r.final;
        if (bad && m.logAuto !== r.version) { m.logOpen = true; m.detailsOpen = true; m.logAuto = r.version; }   // a failed run opens its log

        // The user's design (24 Nov 2026; "way too much information", then where each part goes): the header row ends
        // with the Show drop-down (no Use case box: the page's Use case box has it); the five steps (the timeline under
        // them while it runs); the summary card with Compare their boxes; the leaderboard (or the model's cards); a folded
        // Details panel (score per epoch, accuracy per class, the log, the VM line); the runs table
        var multi = runsMulti(r), det = el("div", { cls: "tl-r-det" });
        if (multi) {                      // several models: the leaderboard instead of the four cards
            var models = runsModels(r), ranked = runsRank(models);
            var focus = models.filter(function (x) { return x.id === m.focus; })[0] || null;
            if (!focus) m.focus = null;
        }
        if (m.keepShow && m.keepShow === m.headEl) {     // the header row with the focused Show stays as it is
            if (multi) runsFilter(m, d, r, models, m.focus);
            root.appendChild(document.createComment("tl-show"));
        } else {
            var head = runsHeader(d, r);
            if (multi) head.appendChild(runsFilter(m, d, r, models, m.focus));
            head.style.setProperty("--tl-cols", String(head.children.length));
            m.headEl = head;
            root.appendChild(head);
        }
        if (multi) root.appendChild(runsMultiProgress(d, r, models));
        if (multi && focus) {             // one model of the run on its own (the Show drop-down)
            var fb = runsModelVerdict(d, r, focus, ranked, runsCmpBtn(m, d, r, [focus]));
            if (fb) root.appendChild(fb);
            root.appendChild(runsModelCards(d, r, focus, ranked));
            var two3 = el("div", { cls: "tl-r-two" });
            two3.appendChild(runsMultiChart(m, d, r, [focus]));
            two3.appendChild(runsMultiClasses(d, r, [focus]));
            det.appendChild(two3);
        } else if (multi) {
            var mb = runsVerdict(d, r, ranked, runsCmpBtn(m, d, r, ranked));
            if (mb) root.appendChild(mb);
            root.appendChild(runsBoard(m, d, r, ranked));
            var two2 = el("div", { cls: "tl-r-two" });
            two2.appendChild(runsMultiChart(m, d, r, models));
            two2.appendChild(runsMultiClasses(d, r, ranked));
            det.appendChild(two2);
        } else {
            root.appendChild(runsProgress(r, h, b, live, bad, fin));
            if (fin) root.appendChild(runsOneVerdict(d, r, prev));
            root.appendChild(runsCards(r, h, b, prev, live, fin));
            var two = el("div", { cls: "tl-r-two" });
            two.appendChild(runsChart(m, r, h, prev));
            two.appendChild(runsClasses(d, r, prev, fin));
            det.appendChild(two);
        }
        var logBtn = el("button", { cls: "tl-r-logbtn", type: "button", "data-act": "log", "aria-expanded": m.logOpen ? "true" : "false",
                                    text: m.logOpen ? "▾ Hide log" : "▸ Show log" });
        det.appendChild(logBtn);
        if (m.logOpen) {
            var lines = r.logTail || [];
            var lf = m.focus && runsMulti(r) ? runsModels(r).filter(function (x) { return x.id === m.focus; })[0] : null;   // one model: its own lines
            if (lf && lf.logTail && lf.logTail.length) lines = lf.logTail;
            det.appendChild(el("pre", { cls: "tl-r-log", text: lines.length ? lines.join("\n") : (r.byRobot ? "(no log yet)" : "(no log kept for runs trained by hand)") }));
        }
        if (r.vm && r.vm.note) det.appendChild(el("div", { cls: "tl-r-vm", text: "VM: " + r.vm.note + "." }));
        else if (live && r.byRobot) det.appendChild(el("div", { cls: "tl-r-vm", text: "VM: on. The robot turns it off at the end." }));
        var dp = el("div", { cls: "tl-r-panel tl-r-detp" });   // the folded Details panel: its header bar opens it
        dp.appendChild(el("button", { type: "button", cls: "tl-r-hd tl-r-detbar", "data-act": "details", "aria-expanded": m.detailsOpen ? "true" : "false" },
            [el("b", { text: (m.detailsOpen ? "▾ " : "▸ ") + "Details" }), el("span", { text: "score per epoch · accuracy per class · log" })]));
        if (m.detailsOpen) dp.appendChild(det);
        root.appendChild(dp);
        root.appendChild(runsTable(d, runs, m.picked));
    }

    function runsHeader(d, r) {
        var head = el("div", { cls: "tl-r-head" });
        [["Run", r.version + (runsMulti(r) ? " · " + r.models.length + " models" : "")], ["Use case", d.useCase || ""],
         ["Dataset", r.version + (r.photos !== null && r.photos !== undefined ? " · " + r.photos + " photos" : "")],
         ["Started by", r.byRobot ? (r.requestedBy || "") : "by hand (Remote Desktop)"],
         ["Started", r.startedText || ""]].filter(function (f) { return f[0] !== "Use case"; }).forEach(function (f) {
            head.appendChild(el("div", { cls: "tl-r-f" }, [el("label", { text: f[0] }), el("div", { text: f[1] })]));
        });
        return head;
    }

    function runsProgress(r, h, b, live, bad, fin) {
        var box = el("div", { cls: "tl-r-prog" });
        // a failed run's stage only says "failed": the step it was on is Training once it had an epoch, else the VM
        var at = bad ? (STAGE_AT[r.stage] !== undefined ? STAGE_AT[r.stage] : (h.length ? 2 : 1))
                     : (STAGE_AT[r.stage] !== undefined ? STAGE_AT[r.stage] : 5);
        var names = ["Dataset exported", "Getting the VM ready", "Training" + (live && r.stage === "training" && h.length ? " · epoch " + (h.length + 1) : ""), "Scoring", "Finished"];
        var steps = el("div", { cls: "tl-r-steps" });
        names.forEach(function (n, i) {
            var cls = "";
            if (!bad && (at === 5 || i < at)) cls = "done";
            else if (!bad && i === at) cls = "now";
            else if (bad && i < at) cls = "done";
            else if (bad && i === at) cls = "fail";
            var mark = cls === "done" ? "✓" : cls === "now" ? "●" : cls === "fail" ? "✕" : "○";
            steps.appendChild(el("div", { cls: "tl-r-st " + cls }, [el("i", { text: mark }), n]));
        });
        box.appendChild(steps);
        var line = el("div", { cls: "tl-r-line" });
        if (live) {
            line.appendChild(el("span", { cls: "tl-r-pill run", text: r.stage === "training" ? "Training" : "Running" }));
            if (r.stage === "training") {
                line.appendChild(el("span", { cls: "tl-r-big", text: "Epoch " + (h.length + 1) }));
                line.appendChild(el("span", { cls: "tl-r-sub", text: (b ? "best so far " + f2(b.map50) + " at epoch " + b.epoch + " · " : "") + "stops by itself when it stops improving" }));
            } else {
                line.appendChild(el("span", { cls: "tl-r-big", text: STAGE_TEXT[r.stage] || r.stage }));
                if (r.message) line.appendChild(el("span", { cls: "tl-r-sub", text: r.message }));
            }
        } else if (bad) {
            line.appendChild(el("span", { cls: "tl-r-pill bad", text: runsStatusText(r) }));
            line.appendChild(el("span", { cls: "tl-r-sub", text: r.error || r.message || "" }));
        } else {
            line.appendChild(el("span", { cls: "tl-r-pill ok", text: "Finished" }));
            var ran = (r.final && r.final.epochsRun) || h.length;
            line.appendChild(el("span", { cls: "tl-r-big", text: "Stopped at epoch " + ran }));
            line.appendChild(el("span", { cls: "tl-r-sub", text: (b ? "best at epoch " + b.epoch + " · " : "") +
                (r.final && r.final.trainMinutes ? "took " + Math.round(r.final.trainMinutes) + " min" : "") }));
        }
        box.appendChild(line);
        return box;
    }

    function runsCard(k, n, small, s) {
        var num = el("div", { cls: "n" }, [String(n)]);
        if (small) num.appendChild(el("small", { text: " " + small }));
        return el("div", { cls: "tl-r-card" }, [el("div", { cls: "k", text: k }), num, el("div", { cls: "s", text: s })]);
    }

    function runsCards(r, h, b, prev, live, fin) {
        var cards = el("div", { cls: "tl-r-cards" });
        if (fin) {
            cards.appendChild(runsCard("mAP50", f2(r.final.map50), "", prev && prev.final ? "previous run " + f2(prev.final.map50) : "first run"));
            cards.appendChild(runsCard("Finds", r.final.found === null || r.final.found === undefined ? "–" : r.final.found, "of " + (r.final.of === null || r.final.of === undefined ? "–" : r.final.of), "labelled defects on the test photos"));
            cards.appendChild(runsCard("Wrong boxes", r.final.wrong === null || r.final.wrong === undefined ? "–" : r.final.wrong, "", "boxes drawn where there was no defect"));
            cards.appendChild(runsCard("Took", r.final.trainMinutes ? Math.round(r.final.trainMinutes) : "–", "min",
                ((r.final.epochsRun || h.length) + " epochs, stopped when it stopped improving")));
        } else {
            cards.appendChild(runsCard("mAP50, best so far", b ? f2(b.map50) : "–", "", b ? "at epoch " + b.epoch : "after the first epoch"));
            cards.appendChild(runsCard("Epoch", h.length ? (live ? h.length + 1 : h.length) : (live ? 1 : 0), "", live ? "of up to " + (r.epochs || 100) + ", usually stops near 30" : "reached"));
            cards.appendChild(runsCard(live ? "Running for" : "Ran for", r.elapsedMinutes || 0, "min", live ? "since the VM was ready" : "before it stopped"));
            cards.appendChild(runsCard("Previous run", prev && prev.final ? f2(prev.final.map50) : "–", "", prev ? prev.version + ", for comparison" : "none yet"));
        }
        return cards;
    }

    function svgEl(tag, attrs, text) {
        var n = document.createElementNS(SVG_NS, tag);
        Object.keys(attrs || {}).forEach(function (k) { n.setAttribute(k, String(attrs[k])); });
        if (text !== null && text !== undefined) n.textContent = text;
        return n;
    }

    // mAP50 per epoch: the line with its best point, the previous run as a dotted line, a tooltip on hover. Drawn at
    // the panel's real width in pixels (not scaled up to it, which blew the text up on a wide screen), and drawn again
    // when the panel's width changes (the window, or the tab being shown).
    function runsChart(m, r, h, prev) {
        var panel = el("div", { cls: "tl-r-panel" });
        panel.appendChild(el("div", { cls: "tl-r-hd" }, [el("b", { text: "Score per epoch" }), el("span", { text: "mAP50 on the test photos, higher is better" })]));
        var box = el("div", { cls: "tl-r-chart" });
        var tip = el("div", { cls: "tl-r-tip", hidden: true });
        var drawnAt = 0;
        function draw() {
            var width = Math.max(320, Math.round(box.clientWidth - 16)) || 640;
            if (Math.abs(width - drawnAt) < 8 && box.querySelector("svg")) return;
            drawnAt = width;
            var old = box.querySelector("svg");
            if (old) box.removeChild(old);
            box.insertBefore(runsChartSvg(r, h, prev, width, box, tip), tip);
        }
        box.appendChild(tip);
        draw();
        panel.appendChild(box);
        if (m.sizeWatch) m.sizeWatch.disconnect();
        if (window.ResizeObserver) {
            m.sizeWatch = new ResizeObserver(function () { draw(); });
            m.sizeWatch.observe(box);
        }
        return panel;
    }

    function runsChartSvg(r, h, prev, W, box, tip) {
        var H = 230, L = 38, R = 14, T = 14, B = 30;
        var pts = h.filter(function (e) { return e.map50 !== null && e.map50 !== undefined; });
        var n = Math.max(30, h.length + 1);
        var top = 0.6;
        pts.forEach(function (e) { if (e.map50 > top - 0.05) top = Math.min(1, Math.ceil((e.map50 + 0.05) * 10) / 10); });
        if (prev && prev.final && prev.final.map50 > top - 0.05) top = Math.min(1, Math.ceil((prev.final.map50 + 0.05) * 10) / 10);
        var x = function (e) { return L + (W - L - R) * (e - 1) / Math.max(1, n - 1); };
        var y = function (v) { return T + (H - T - B) * (1 - v / top); };
        var svg = svgEl("svg", { viewBox: "0 0 " + W + " " + H, width: W, height: H, role: "img", "aria-label": "Score per epoch" });
        for (var v = 0; v <= top + 1e-9; v += 0.2) {
            svg.appendChild(svgEl("line", { x1: L, x2: W - R, y1: y(v), y2: y(v), stroke: "#DED8E7", "stroke-width": 1 }));
            svg.appendChild(svgEl("text", { x: L - 6, y: y(v) + 4, "text-anchor": "end", "font-size": 11, fill: "#686272" }, v.toFixed(1)));
        }
        var ticks = [1, 10, 20, 30];
        if (n > 30) ticks.push(n);
        ticks.forEach(function (e) {
            svg.appendChild(svgEl("text", { x: x(e), y: H - 10, "text-anchor": "middle", "font-size": 11, fill: "#686272" }, e === 1 ? "epoch 1" : String(e)));
        });
        if (prev && prev.final && prev.final.map50 !== null && prev.final.map50 !== undefined) {
            svg.appendChild(svgEl("line", { x1: L, x2: W - R, y1: y(prev.final.map50), y2: y(prev.final.map50), stroke: "#686272", "stroke-dasharray": "4 4", "stroke-width": 1.2 }));
            svg.appendChild(svgEl("text", { x: W - R, y: y(prev.final.map50) - 5, "text-anchor": "end", "font-size": 11, fill: "#686272" }, "previous run " + prev.version + " " + f2(prev.final.map50)));
        }
        if (pts.length) {
            var d = pts.map(function (e, i) { return (i ? "L" : "M") + x(e.epoch).toFixed(1) + " " + y(e.map50).toFixed(1); }).join(" ");
            svg.appendChild(svgEl("path", { d: d + " L" + x(pts[pts.length - 1].epoch).toFixed(1) + " " + y(0) + " L" + x(pts[0].epoch).toFixed(1) + " " + y(0) + " Z", fill: "#E8DEF3", opacity: 0.7 }));
            svg.appendChild(svgEl("path", { d: d, fill: "none", stroke: "#6A3EA1", "stroke-width": 2 }));
            var bb = runsBest(pts);
            svg.appendChild(svgEl("circle", { cx: x(bb.epoch), cy: y(bb.map50), r: 4, fill: "#6A3EA1" }));
            svg.appendChild(svgEl("text", { x: x(bb.epoch), y: y(bb.map50) - 9, "text-anchor": "middle", "font-size": 11, "font-weight": 700, fill: "#24212B" }, "best " + f2(bb.map50)));
            pts.forEach(function (e) {
                svg.appendChild(svgEl("rect", { x: x(e.epoch) - 6, y: T, width: 12, height: H - T - B, fill: "transparent", "data-e": e.epoch }));
            });
        } else {
            svg.appendChild(svgEl("text", { x: W / 2, y: H / 2, "text-anchor": "middle", "font-size": 13, fill: "#686272" },
                r.running ? "The first epoch is still running. The line starts after it." : "No scores per epoch for this run."));
        }
        svg.addEventListener("mousemove", function (ev) {
            var t = ev.target, e = t && t.getAttribute ? t.getAttribute("data-e") : null;
            if (!e) { tip.hidden = true; return; }
            var row = pts.filter(function (p) { return String(p.epoch) === e; })[0];
            if (!row) { tip.hidden = true; return; }
            tip.textContent = "Epoch " + e + " · mAP50 " + f2(row.map50) +
                (row.precision !== null && row.precision !== undefined ? " · precision " + f2(row.precision) + " · recall " + f2(row.recall) : "");
            var rect = box.getBoundingClientRect();
            tip.hidden = false;
            tip.style.left = Math.max(0, Math.min(ev.clientX - rect.left + 12, rect.width - tip.offsetWidth - 4)) + "px";
            tip.style.top = Math.max(0, ev.clientY - rect.top - 34) + "px";
        });
        svg.addEventListener("mouseleave", function () { tip.hidden = true; });
        return svg;
    }

    function runsClasses(d, r, prev, fin) {
        var panel = el("div", { cls: "tl-r-panel" });
        panel.appendChild(el("div", { cls: "tl-r-hd" }, [el("b", { text: "Accuracy per class" }),
            el("span", { text: fin ? "the saved model vs " + (prev ? prev.version : "–") : "after training" })]));
        var pc = fin ? (r.final.perClass || {}) : null, ppc = prev && prev.final ? (prev.final.perClass || {}) : {};
        var table = el("table");
        table.appendChild(el("thead", null, [el("tr", null, [el("th", { text: "Class" }), el("th", { text: "New" }), el("th", { text: prev ? prev.version : "Previous" }), el("th", { text: "Change" })])]));
        var body = el("tbody");
        (d.classes || []).forEach(function (c) {
            var nv = pc ? pc[c.code] : null, pv = ppc ? ppc[c.code] : null;
            var delta = nv !== null && nv !== undefined && pv !== null && pv !== undefined ? nv - pv : null;
            var cls = delta === null ? "tl-r-flat" : Math.abs(delta) < 0.005 ? "tl-r-flat" : delta > 0 ? "tl-r-up" : "tl-r-down";
            var change = delta === null ? "–" : Math.abs(delta) < 0.005 ? "0.00" : (delta > 0 ? "▲ +" : "▼ ") + delta.toFixed(2);
            var sw = el("span", { cls: "tl-r-sw" });
            sw.style.background = /^#[0-9A-Fa-f]{6}$/.test(c.colour || "") ? c.colour : "#8E879A";
            body.appendChild(el("tr", null, [el("td", null, [sw, c.name || c.code]), el("td", { text: f2(nv) }), el("td", { text: f2(pv) }), el("td", { cls: cls, text: change })]));
        });
        table.appendChild(body);
        panel.appendChild(table);
        panel.appendChild(el("div", { cls: "tl-r-foot", text: "Class colours match the labelling screen." }));
        return panel;
    }

    function runsTable(d, runs, picked) {
        var panel = el("div", { cls: "tl-r-panel" });
        panel.appendChild(el("div", { cls: "tl-r-hd" }, [el("b", { text: "Training runs · " + (d.useCase || "") }), el("span", { text: "click a run to see it above" })]));
        var table = el("table", { cls: "tl-r-runs" });
        table.appendChild(el("thead", null, [el("tr", null, ["Run", "Started", "By", "Photos", "Models", "Best", "mAP50", "Status"].map(function (t) { return el("th", { text: t }); }))]));
        var body = el("tbody");
        runs.forEach(function (x) {
            var ms = runsModels(x), multi = runsMulti(x), done = runsRank(ms).filter(runsDone), best = done[0];
            var now = ms.filter(function (y) { return y.stage === "training" || y.stage === "scoring"; })[0];
            var status = x.running ? (multi && now ? "Training · model " + (ms.indexOf(now) + 1) + " of " + ms.length : runsStatusText(x))
                       : multi ? (done.length ? (done.length < ms.length ? "Finished · " + done.length + " of " + ms.length : "Finished") : runsStatusText(x)) : runsStatusText(x);
            var pill = el("span", { cls: "tl-r-pill " + (x.running ? "run" : (multi ? !done.length : runsBad(x)) ? "bad" : "ok"), text: status });
            var run = el("td", null, [el("b", { text: x.version })]);
            if (d.inUse && d.inUse.version === x.version) run.appendChild(el("span", { cls: "tl-r-tag inuse", text: "In use" }));
            body.appendChild(el("tr", { tabindex: "0", "data-run": x.version, cls: x.version === picked ? "sel" : null }, [
                run,
                el("td", { text: x.startedText || "" }),
                el("td", { text: x.byRobot ? (x.requestedBy || "") : "by hand" }),
                el("td", { text: x.photos !== null && x.photos !== undefined ? String(x.photos) : "–" }),
                el("td", { text: multi ? ms.length + " models" : ms[0].name }),
                el("td", { text: multi && best ? best.name : "–" }),
                el("td", { text: best ? f2(best.final.map50) : "–" }),
                el("td", null, [pill])
            ]));
        });
        table.appendChild(body);
        panel.appendChild(el("div", { cls: "tl-r-wrap" }, [table]));
        return panel;
    }

    // ---- Several models in one run (the boss's ask of 23 Nov 2026; the user's design agreed 24 Nov; built 30 Nov) -----
    // A run can train several models on the same training set, one after another on the GPU VM. The models are ticked
    // in ⚙ AI settings (only there); mAP50 on the same test photos ranks them; a person picks the model in use (Use this
    // model). run.models = [{id, name, stage (waiting / training / scoring / finished / failed / not_run), message,
    // error, history, epochs, elapsedMinutes, estMinutes, startMin, endMin, logTail, final {map50, found, of, wrong,
    // perClass, epochsRun, trainMinutes, msPerTile}}] (GetTrainingRuns; a run from before is one RF-DETR Medium).
    // d.catalogue = [{id, name, colour}]: the colour follows the model, never its rank (the dataviz palette's slots 1-3,
    // checked with its validator). d.inUse = the use case's model in use {version, model, name, map50} or null;
    // d.readOnly = no right to press Use this model. Two scores less than RUNS_CLOSE apart are "about the same": with
    // one test photo, a gap that small can be luck. r.hasBoxes = the run's models saved their boxes on the test tiles:
    // Compare their boxes asks the BO for them (RunBoxesFromJs), and for each tile's picture (RunTileFromJs).
    var RUNS_CLOSE = 0.03;
    var RUNS_SERIES = ["#2a78d6", "#eb6834", "#1baf7a", "#eda100"];

    function runsModels(r) {
        if (Array.isArray(r.models) && r.models.length) return r.models;
        return [{ id: "rfdetr-medium", name: "RF-DETR Medium", running: r.running, error: r.error, message: r.message,
                  stage: r.running ? (r.stage === "training" ? "training" : "waiting") : runsBad(r) ? "failed" : "finished",
                  history: r.history || [], epochs: r.epochs, elapsedMinutes: r.elapsedMinutes, final: r.final }];
    }
    function runsMulti(r) { return Array.isArray(r.models) && r.models.length > 1; }
    function runsColour(d, id, i) {
        var cat = d.catalogue || [], c = cat.filter(function (x) { return x.id === id; })[0];
        if (c && /^#[0-9A-Fa-f]{6}$/.test(c.colour || "")) return c.colour;
        var k = cat.map(function (x) { return x.id; }).indexOf(id);
        return RUNS_SERIES[(k >= 0 ? k : (i || 0)) % RUNS_SERIES.length];
    }
    function runsDone(x) { return x.stage === "finished" && !!x.final && x.final.map50 !== null && x.final.map50 !== undefined; }
    // the finished ones by score, then the one training, those waiting, failed, not run
    function runsRank(models) {
        var order = { training: 1, scoring: 1, waiting: 2, failed: 3, not_run: 4 };
        return models.slice().sort(function (a, b) {
            var oa = runsDone(a) ? 0 : (order[a.stage] || 2), ob = runsDone(b) ? 0 : (order[b.stage] || 2);
            if (oa !== ob) return oa - ob;
            if (oa === 0 && b.final.map50 !== a.final.map50) return b.final.map50 - a.final.map50;
            return models.indexOf(a) - models.indexOf(b);
        });
    }
    function runsMins(n) {
        n = Math.round(n || 0);
        return n >= 60 ? Math.floor(n / 60) + " h " + (n % 60 < 10 ? "0" : "") + (n % 60) + " min" : n + " min";
    }
    function runsListText(names) { return names.length < 2 ? names.join("") : names.slice(0, -1).join(", ") + " and " + names[names.length - 1]; }
    function runsIsInUse(d, r, id) { return !!(d.inUse && d.inUse.version === r.version && d.inUse.model === id); }
    function runsUseBtn(d, r, x) {
        if (runsIsInUse(d, r, x.id)) return el("span", { cls: "tl-r-tag inuse", text: "In use" });
        if (!runsDone(x) || d.readOnly) return null;
        var busy = d.usingModel === r.version + "/" + x.id;        // runsUse: the BO is keeping it
        return el("button", { type: "button", cls: "tl-r-use", "data-act": "use", "data-model": x.id, disabled: !!d.usingModel,
                              text: busy ? "Keeping it…" : "Use this model" });
    }
    // the model in use when it comes from another run: shown beside this run's models as the bar to beat
    function runsRefModel(d, r) {
        var u = d.inUse;
        if (!u || u.version === r.version) return null;
        var run = (d.runs || []).filter(function (x) { return x.version === u.version; })[0];
        var mod = run ? runsModels(run).filter(function (x) { return x.id === u.model; })[0] : null;
        return { version: u.version, name: u.name, map50: u.map50, final: mod && mod.final ? mod.final : null,
                 label: u.version + " · " + u.name + " " + f2(u.map50) };
    }

    function runsMultiProgress(d, r, models) {
        var box = el("div", { cls: "tl-r-prog" });
        var live = !!r.running, n = models.length;
        var now = models.filter(function (x) { return x.stage === "training" || x.stage === "scoring"; })[0];
        var ended = models.filter(function (x) { return x.stage === "finished" || x.stage === "failed" || x.stage === "not_run"; }).length;
        var allBad = !live && models.every(function (x) { return x.stage === "failed" || x.stage === "not_run"; });
        var at = live ? (STAGE_AT[r.stage] !== undefined ? STAGE_AT[r.stage] : 2) : (allBad ? 2 : 5);
        if (live && now) at = 2;
        var k = now ? models.indexOf(now) + 1 : Math.min(ended + 1, n);
        var names = ["Dataset exported", "Getting the VM ready", live && at === 2 ? "Training · model " + k + " of " + n : "Training " + n + " models",
                     "Scoring", "Finished"];
        var steps = el("div", { cls: "tl-r-steps" });
        names.forEach(function (nm, i) {
            var cls = allBad ? (i < at ? "done" : i === at ? "fail" : "") : (at === 5 || i < at) ? "done" : i === at ? "now" : "";
            var mark = cls === "done" ? "✓" : cls === "now" ? "●" : cls === "fail" ? "✕" : "○";
            steps.appendChild(el("div", { cls: "tl-r-st " + cls }, [el("i", { text: mark }), nm]));
        });
        box.appendChild(steps);
        var line = el("div", { cls: "tl-r-line" });
        if (live) {
            line.appendChild(el("span", { cls: "tl-r-pill run", text: now ? "Training" : "Running" }));
            if (now) {
                var h = now.history || [], b = runsBest(h);
                line.appendChild(el("span", { cls: "tl-r-big", text: now.name + " · " + (now.stage === "scoring" ? "scoring" : "epoch " + (h.length + 1)) }));
                line.appendChild(el("span", { cls: "tl-r-sub", text: "model " + k + " of " + n + (b ? " · best so far " + f2(b.map50) + " at epoch " + b.epoch : "") +
                    " · each stops by itself when it stops improving" }));
            } else {
                line.appendChild(el("span", { cls: "tl-r-big", text: STAGE_TEXT[r.stage] || r.stage || "Starting" }));
                if (r.message) line.appendChild(el("span", { cls: "tl-r-sub", text: r.message }));
            }
        } else if (allBad) {
            line.appendChild(el("span", { cls: "tl-r-pill bad", text: "No model finished" }));
            line.appendChild(el("span", { cls: "tl-r-sub", text: r.error || r.message || "" }));
        } else {
            var done = models.filter(runsDone).length;
            line.appendChild(el("span", { cls: "tl-r-pill ok", text: "Finished" }));
            line.appendChild(el("span", { cls: "tl-r-big", text: done === n ? n + " models trained" : done + " of " + n + " models trained" }));
            line.appendChild(el("span", { cls: "tl-r-sub", text: "one after another on the GPU VM · took " + runsMins(r.elapsedMinutes) + " in all" }));
        }
        box.appendChild(line);
        if (live) {                       // while it runs, the timeline under the five steps (24 Nov 2026)
            var tl = runsTimeline(d, r, models);
            if (tl) box.appendChild(tl);
        }
        return box;
    }

    // the leaderboard: one row per model, the model in use from another run below them as the bar to beat
    function runsBoard(m, d, r, ranked) {
        var done = ranked.filter(runsDone), best = done[0];
        var panel = el("div", { cls: "tl-r-panel" });
        var of = best && best.final.of ? best.final.of + " labelled defects" : "";
        panel.appendChild(el("div", { cls: "tl-r-hd" }, [el("b", { text: "Models in this run" }),
            el("span", { text: "ranked by mAP50 on the same test photos" + (of ? " (" + of + ")" : "") })]));
        var top = 0.6;
        done.forEach(function (x) { if (x.final.map50 > top - 0.05) top = Math.min(1, Math.ceil((x.final.map50 + 0.05) * 10) / 10); });
        var table = el("table", { cls: "tl-r-board" });
        table.appendChild(el("thead", null, [el("tr", null, ["", "Model", "mAP50", "Finds", "Wrong boxes", "Speed", "Took", ""].map(function (t) { return el("th", { text: t }); }))]));
        var body = el("tbody");
        ranked.forEach(function (x, i) {
            var colour = runsColour(d, x.id, r.models.indexOf(x));
            var sw = el("span", { cls: "tl-r-sw" });
            sw.style.background = colour;
            var name = el("div", { cls: "mm" }, [sw, el("button", { type: "button", cls: "tl-r-mlink", "data-act": "focus", "data-model": x.id,
                                                                    title: "See " + x.name + "'s run on its own", text: x.name })]);
            if (runsDone(x) && x === best && done.length > 1) name.appendChild(el("span", { cls: "tl-r-tag best", text: "Best" }));
            else if (runsDone(x) && best && x !== best && best.final.map50 - x.final.map50 < RUNS_CLOSE - 1e-9) name.appendChild(el("span", { cls: "tl-r-tag same", text: "About the same" }));
            var nameCell = el("td", null, [name]);
            if (x.stage === "failed" && (x.error || x.message)) nameCell.appendChild(el("span", { cls: "why", text: x.error || x.message }));
            if (x.stage === "not_run") nameCell.appendChild(el("span", { cls: "why wait", text: x.message || "Not trained: out of time before the VM switches off." }));
            var score;
            if (runsDone(x)) {
                var bar = el("span", { cls: "bar" });
                bar.style.width = Math.max(2, Math.round(100 * x.final.map50 / top)) + "%";
                bar.style.background = colour;
                score = el("td", { cls: "num" }, [el("b", { text: f2(x.final.map50) }), bar]);
            } else {
                var hb = runsBest(x.history || []);
                score = el("td", { cls: "num wait", text: x.stage === "training" ? "epoch " + ((x.history || []).length + 1) + (hb ? " · best " + f2(hb.map50) : "")
                    : x.stage === "scoring" ? "scoring" : x.stage === "waiting" ? "waiting" : "–" });
            }
            var f = runsDone(x) ? x.final : null;
            var act = runsUseBtn(d, r, x) ||
                el("span", { cls: "tl-r-pill " + (x.stage === "failed" ? "bad" : x.stage === "training" || x.stage === "scoring" ? "run" : ""),
                             text: x.stage === "training" ? "Training" : x.stage === "scoring" ? "Scoring" : x.stage === "waiting" ? "Waiting"
                                 : x.stage === "failed" ? "Failed" : x.stage === "not_run" ? "Not run" : "" });
            body.appendChild(el("tr", null, [
                el("td", { text: runsDone(x) ? String(done.indexOf(x) + 1) : "" }),
                nameCell, score,
                el("td", { cls: "num", text: f && f.found !== null && f.found !== undefined ? f.found + " of " + f.of : "–" }),
                el("td", { cls: "num", text: f && f.wrong !== null && f.wrong !== undefined ? String(f.wrong) : "–" }),
                el("td", { cls: "num", text: f && f.msPerTile ? f.msPerTile + " ms a tile" : "–" }),
                el("td", { cls: "num", text: f && f.trainMinutes ? runsMins(f.trainMinutes) : x.stage === "training" ? runsMins(x.elapsedMinutes) + " so far" : "–" }),
                el("td", { cls: "act" }, [act])
            ]));
        });
        var ref = runsRefModel(d, r);
        if (ref) {
            var rf = ref.final, rbar = el("span", { cls: "bar" });
            rbar.style.width = Math.max(2, Math.round(100 * (ref.map50 || 0) / top)) + "%";
            rbar.style.background = "#B9B2C4";
            body.appendChild(el("tr", { cls: "ref" }, [el("td"), el("td", null, [el("div", { cls: "mm" }, [el("span", { text: "In use now: " + ref.version + " · " + ref.name })])]),
                el("td", { cls: "num" }, [el("b", { text: f2(ref.map50) }), rbar]),
                el("td", { cls: "num", text: rf && rf.found !== null && rf.found !== undefined ? rf.found + " of " + rf.of : "–" }),
                el("td", { cls: "num", text: rf && rf.wrong !== null && rf.wrong !== undefined ? String(rf.wrong) : "–" }),
                el("td", { cls: "num", text: rf && rf.msPerTile ? rf.msPerTile + " ms a tile" : "–" }),
                el("td", { cls: "num", text: rf && rf.trainMinutes ? runsMins(rf.trainMinutes) : "–" }),
                el("td", { cls: "act" }, [el("span", { cls: "tl-r-tag inuse", text: "In use" })])]));
        }
        table.appendChild(body);
        panel.appendChild(el("div", { cls: "tl-r-wrap" }, [table]));
        panel.appendChild(el("div", { cls: "tl-r-foot", text: "About the same = less than " + RUNS_CLOSE.toFixed(2) + " apart: with one test photo a gap that small can be luck; " +
            "a bigger test set makes the call surer. Speed = one tile on the training VM's GPU. Use this model makes it the model in use for " + (d.useCase || "this use case") +
            " (⚙ AI settings shows it)." }));
        return panel;
    }

    // mAP50 per epoch for every model: a line each in its own colour, the legend above, the names at the lines' ends,
    // the model in use from another run as a dotted line, a crosshair with every model's score on hover; or a table
    function runsMultiChart(m, d, r, models) {
        var panel = el("div", { cls: "tl-r-panel" });
        var tb = el("button", { type: "button", cls: "tl-r-tabbtn", "data-act": "ctable", text: m.chartTable ? "show the chart" : "show as a table" });
        panel.appendChild(el("div", { cls: "tl-r-hd" }, [el("b", { text: "Score per epoch" }), el("span", null, ["mAP50 on the test photos, higher is better · ", tb])]));
        var legend = el("div", { cls: "tl-r-legend" });
        models.forEach(function (x, i) {
            var sw = el("i");
            sw.style.background = runsColour(d, x.id, i);
            legend.appendChild(el("span", { cls: "tl-r-lg" }, [sw, x.name + (x.stage === "waiting" ? " · waiting" : x.stage === "not_run" ? " · not run" : x.stage === "failed" ? " · failed" : "")]));
        });
        var ref = runsRefModel(d, r);
        if (ref) legend.appendChild(el("span", { cls: "tl-r-lg" }, [el("i", { cls: "dash" }), "in use now: " + ref.label]));
        panel.appendChild(legend);
        if (m.chartTable) {
            panel.appendChild(runsChartTable(models));
            return panel;
        }
        var box = el("div", { cls: "tl-r-chart" });
        var tip = el("div", { cls: "tl-r-tip", hidden: true });
        var drawnAt = 0;
        function draw() {
            var width = Math.max(320, Math.round(box.clientWidth - 16)) || 640;
            if (Math.abs(width - drawnAt) < 8 && box.querySelector("svg")) return;
            drawnAt = width;
            var old = box.querySelector("svg");
            if (old) box.removeChild(old);
            box.insertBefore(runsMultiSvg(d, r, models, ref, width, box, tip), tip);
        }
        box.appendChild(tip);
        draw();
        panel.appendChild(box);
        if (m.sizeWatch) m.sizeWatch.disconnect();
        if (window.ResizeObserver) {
            m.sizeWatch = new ResizeObserver(function () { draw(); });
            m.sizeWatch.observe(box);
        }
        return panel;
    }

    function runsMultiSvg(d, r, models, ref, W, box, tip) {
        var H = 230, L = 38, R = 14, T = 16, B = 30;
        var series = models.map(function (x, i) {
            return { x: x, colour: runsColour(d, x.id, i), pts: (x.history || []).filter(function (e) { return e.map50 !== null && e.map50 !== undefined; }) };
        });
        var maxEp = 0, top = 0.6;
        series.forEach(function (s) {
            s.pts.forEach(function (e) {
                if (e.epoch > maxEp) maxEp = e.epoch;
                if (e.map50 > top - 0.05) top = Math.min(1, Math.ceil((e.map50 + 0.05) * 10) / 10);
            });
        });
        if (ref && ref.map50 > top - 0.05) top = Math.min(1, Math.ceil((ref.map50 + 0.05) * 10) / 10);
        var n = Math.max(30, maxEp + 1);
        var x = function (e) { return L + (W - L - R) * (e - 1) / Math.max(1, n - 1); };
        var y = function (v) { return T + (H - T - B) * (1 - v / top); };
        var svg = svgEl("svg", { viewBox: "0 0 " + W + " " + H, width: W, height: H, role: "img", "aria-label": "Score per epoch for each model" });
        for (var v = 0; v <= top + 1e-9; v += 0.2) {
            svg.appendChild(svgEl("line", { x1: L, x2: W - R, y1: y(v), y2: y(v), stroke: "#DED8E7", "stroke-width": 1 }));
            svg.appendChild(svgEl("text", { x: L - 6, y: y(v) + 4, "text-anchor": "end", "font-size": 11, fill: "#686272" }, v.toFixed(1)));
        }
        var ticks = [1];
        for (var t = 10; t < n; t += 10) ticks.push(t);
        if (ticks[ticks.length - 1] !== n && n - ticks[ticks.length - 1] > 3) ticks.push(n);
        ticks.forEach(function (e) {
            svg.appendChild(svgEl("text", { x: x(e), y: H - 10, "text-anchor": "middle", "font-size": 11, fill: "#686272" }, e === 1 ? "epoch 1" : String(e)));
        });
        if (ref && ref.map50 !== null && ref.map50 !== undefined) {
            svg.appendChild(svgEl("line", { x1: L, x2: W - R, y1: y(ref.map50), y2: y(ref.map50), stroke: "#686272", "stroke-dasharray": "4 4", "stroke-width": 1.2 }));
        }
        var cross = svgEl("line", { x1: 0, x2: 0, y1: T, y2: H - B, stroke: "#8E879A", "stroke-width": 1, visibility: "hidden" });
        svg.appendChild(cross);
        var bestAll = null, ends = [];
        series.forEach(function (s) {
            if (!s.pts.length) return;
            var dd = s.pts.map(function (e, i) { return (i ? "L" : "M") + x(e.epoch).toFixed(1) + " " + y(e.map50).toFixed(1); }).join(" ");
            svg.appendChild(svgEl("path", { d: dd, fill: "none", stroke: s.colour, "stroke-width": 2, "stroke-linejoin": "round" }));
            var bb = runsBest(s.pts);
            svg.appendChild(svgEl("circle", { cx: x(bb.epoch), cy: y(bb.map50), r: 4.5, fill: s.colour, stroke: "#fff", "stroke-width": 2 }));
            if (!bestAll || bb.map50 > bestAll.v) bestAll = { v: bb.map50, e: bb.epoch };
            var last = s.pts[s.pts.length - 1];
            ends.push({ s: s, ex: x(last.epoch), ey: y(last.map50), ly: y(last.map50) });
        });
        if (bestAll) svg.appendChild(svgEl("text", { x: x(bestAll.e), y: y(bestAll.v) - 10, "text-anchor": "middle", "font-size": 11, "font-weight": 700, fill: "#24212B",
                                                      stroke: "#fff", "stroke-width": 3, "paint-order": "stroke" }, "best " + f2(bestAll.v)));
        // each name at its own line's end (a line stops where its model stopped improving), in ink on a white halo;
        // to the left of the end when there's no room on the right; names whose places overlap move apart
        ends.forEach(function (e) {
            var w = 6.2 * e.s.x.name.length;
            e.left = e.ex + 6 + w > W - 4;
            e.x0 = e.left ? e.ex - 6 - w : e.ex + 6;
            e.ly = e.left ? e.ey - 9 : e.ey + 4;
        });
        ends.sort(function (a, b) { return a.ly - b.ly; });
        for (var i = 1; i < ends.length; i++) {
            for (var j = 0; j < i; j++) {
                var o = ends[j], e2 = ends[i];
                var apart = e2.x0 > o.x0 + 6.2 * o.s.x.name.length || o.x0 > e2.x0 + 6.2 * e2.s.x.name.length;
                if (!apart && e2.ly - o.ly < 13) e2.ly = o.ly + 13;
            }
        }
        ends.forEach(function (e) {
            svg.appendChild(svgEl("text", { x: e.left ? e.ex - 6 : e.ex + 6, y: e.ly, "text-anchor": e.left ? "end" : "start", "font-size": 11, fill: "#24212B",
                                            stroke: "#fff", "stroke-width": 3, "paint-order": "stroke" }, e.s.x.name));
        });
        if (ref && ref.map50 !== null && ref.map50 !== undefined) {
            svg.appendChild(svgEl("text", { x: W - R, y: y(ref.map50) - 5, "text-anchor": "end", "font-size": 11, fill: "#686272",
                                            stroke: "#fff", "stroke-width": 3, "paint-order": "stroke" }, "in use now: " + ref.label));
        }
        if (!series.some(function (s) { return s.pts.length; })) {
            svg.appendChild(svgEl("text", { x: (W - R) / 2, y: H / 2, "text-anchor": "middle", "font-size": 13, fill: "#686272" },
                r.running ? "The first epoch is still running. The lines start after it." : "No scores per epoch for this run."));
        }
        var hit = svgEl("rect", { x: L, y: T, width: Math.max(0, W - L - R), height: H - T - B, fill: "transparent" });
        svg.appendChild(hit);
        hit.addEventListener("mousemove", function (ev) {
            var rect = svg.getBoundingClientRect();
            var px = (ev.clientX - rect.left) * (W / rect.width);
            var e = Math.max(1, Math.min(n, Math.round(1 + (px - L) * (n - 1) / Math.max(1, W - L - R))));
            var rows = series.map(function (s) { return { s: s, p: s.pts.filter(function (q) { return q.epoch === e; })[0] }; })
                             .filter(function (o) { return o.p; }).sort(function (a, b) { return b.p.map50 - a.p.map50; });
            if (!rows.length) { tip.hidden = true; cross.setAttribute("visibility", "hidden"); return; }
            cross.setAttribute("x1", x(e)); cross.setAttribute("x2", x(e)); cross.setAttribute("visibility", "visible");
            while (tip.firstChild) tip.removeChild(tip.firstChild);
            tip.appendChild(el("div", { cls: "tt", text: "Epoch " + e }));
            rows.forEach(function (o) {
                var sw = el("span", { cls: "tl-r-sw" });
                sw.style.background = o.s.colour;
                tip.appendChild(el("div", null, [sw, o.s.x.name + " " + f2(o.p.map50)]));
            });
            var br = box.getBoundingClientRect();
            tip.hidden = false;
            tip.style.left = Math.max(0, Math.min(ev.clientX - br.left + 14, br.width - tip.offsetWidth - 4)) + "px";
            tip.style.top = Math.max(0, ev.clientY - br.top - tip.offsetHeight - 8) + "px";
        });
        hit.addEventListener("mouseleave", function () { tip.hidden = true; cross.setAttribute("visibility", "hidden"); });
        return svg;
    }

    // the same numbers as a table: an epoch per row, a model per column
    function runsChartTable(models) {
        var maxEp = 0;
        models.forEach(function (x) { (x.history || []).forEach(function (e) { if (e.epoch > maxEp) maxEp = e.epoch; }); });
        var table = el("table");
        table.appendChild(el("thead", null, [el("tr", null, [el("th", { text: "Epoch" })].concat(models.map(function (x) { return el("th", { text: x.name }); })))]));
        var body = el("tbody");
        for (var e = 1; e <= maxEp; e++) {
            body.appendChild(el("tr", null, [el("td", { text: String(e) })].concat(models.map(function (x) {
                var p = (x.history || []).filter(function (q) { return q.epoch === e; })[0];
                return el("td", { text: p ? f2(p.map50) : "–" });
            }))));
        }
        table.appendChild(body);
        return el("div", { cls: "tl-r-ctable" }, [table]);
    }

    function runsMultiClasses(d, r, ranked) {
        var done = ranked.filter(runsDone), ref = runsRefModel(d, r);
        var panel = el("div", { cls: "tl-r-panel" });
        panel.appendChild(el("div", { cls: "tl-r-hd" }, [el("b", { text: "Accuracy per class" }), el("span", { text: done.length > 1 ? "mAP50 per class · the best in bold"
            : done.length ? "mAP50 per class" + (ref && ref.final ? " · beside the model in use" : "") : "after training" })]));
        var cols = done.map(function (x) { return { name: x.name, colour: runsColour(d, x.id, r.models.indexOf(x)), pc: x.final.perClass || {} }; });
        if (ref && ref.final && ref.final.perClass) cols.push({ name: "In use · " + ref.version, colour: null, pc: ref.final.perClass, ref: true });
        var table = el("table");
        var hr = el("tr", null, [el("th", { text: "Class" })]);
        cols.forEach(function (c) {
            var th = el("th");
            if (c.colour) { var sw = el("span", { cls: "tl-r-sw" }); sw.style.background = c.colour; th.appendChild(sw); }
            th.appendChild(document.createTextNode(c.name));
            hr.appendChild(th);
        });
        table.appendChild(el("thead", null, [hr]));
        var body = el("tbody");
        (d.classes || []).forEach(function (c) {
            var sw = el("span", { cls: "tl-r-sw" });
            sw.style.background = /^#[0-9A-Fa-f]{6}$/.test(c.colour || "") ? c.colour : "#8E879A";
            var best = -1;
            cols.forEach(function (k) { var v = k.pc[c.code]; if (!k.ref && v !== null && v !== undefined && v > best) best = v; });
            var tr = el("tr", null, [el("td", null, [sw, c.name || c.code])]);
            cols.forEach(function (k) {
                var v = k.pc[c.code];
                tr.appendChild(el("td", { cls: k.ref ? "tl-r-flat" : (done.length > 1 && v === best ? "b" : null), text: f2(v) }));
            });
            body.appendChild(tr);
        });
        table.appendChild(body);
        panel.appendChild(el("div", { cls: "tl-r-wrap" }, [table]));
        panel.appendChild(el("div", { cls: "tl-r-foot", text: "Class colours match the labelling screen." }));
        return panel;
    }

    // Compare their boxes: overlap of two boxes (shares of the tile), as mAP50 counts it
    function runsIou(a, b) {
        var ix = Math.max(0, Math.min(a[2], b[2]) - Math.max(a[0], b[0])), iy = Math.max(0, Math.min(a[3], b[3]) - Math.max(a[1], b[1]));
        var i = ix * iy, u = (a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - i;
        return u > 0 ? i / u : 0;
    }
    // ---- One model of a run on its own (the user's asks, 23 Nov 2026: "filter out other models in the dashboard so
    // that i can see the other models run"; 24 Nov: "can it be a dropdown instead"). A Show drop-down above the
    // leaderboard: All N models, or one model (its score, or what it is doing, after its name) - then the dashboard is
    // that model's run alone: its banner (with Use this model), its four cards, its line, its accuracy per class and its
    // boxes beside the model in use, and only its lines in the log. A model's name in the leaderboard picks it too.
    // Picking another run shows all its models again. The drop-down is made once and kept: while it has the focus, a
    // redraw (fresh data during a run) leaves it where it is (runsRender), so it doesn't close under the mouse or lose
    // the keyboard's place.
    function runsShowTail(x) {
        return runsDone(x) ? f2(x.final.map50) : x.stage === "training" ? "training" : x.stage === "scoring" ? "scoring"
             : x.stage === "waiting" ? "waiting" : x.stage === "failed" ? "failed" : "not run";
    }
    // Its home (24 Nov 2026, the user: "the show i feel like it should be located somewhere else"): the last box of the
    // run's header row; the whole box opens the list. Made once and kept (see runsRender).
    function runsFilter(m, d, r, models, focus) {
        if (!m.showSel) {
            m.showSel = el("select", { cls: "tl-r-fsel", id: m.elementId + "__SHOW", "data-act": "show" });
            m.showSw = el("span", { cls: "tl-r-sw", "aria-hidden": "true" });
            m.showWrap = el("span", { cls: "tl-r-fwrap" }, [m.showSw, m.showSel]);
            m.showField = el("div", { cls: "tl-r-f tl-r-fshow" }, [el("label", { "for": m.showSel.id, text: "Show" }), m.showWrap]);
        }
        var home = m.showField;
        var sel = m.showSel, k = -1;
        var want = [["", "All " + models.length + " models"]].concat(models.map(function (x, i) {
            if (x.id === focus) k = i;
            return [x.id, x.name + " · " + runsShowTail(x)];
        }));
        while (sel.options.length > want.length) sel.remove(sel.options.length - 1);
        want.forEach(function (w, i) {     // changed in place: an open list stays open
            var o = sel.options[i] || sel.appendChild(document.createElement("option"));
            if (o.getAttribute("value") !== w[0]) o.setAttribute("value", w[0]);   // always set: without it the value is the text
            if (o.text !== w[1]) o.text = w[1];
        });
        sel.value = k >= 0 ? focus : "";
        sel.className = "tl-r-fsel" + (k >= 0 ? " dot" : "");
        m.showSw.hidden = k < 0;
        if (k >= 0) m.showSw.style.background = runsColour(d, focus, k);
        return home;
    }
    // runsRender's last step: the new drawing in place of the old one; a kept Show drop-down is never taken out
    function runsSplice(m, frag) {
        var root = m.root, keep = m.keepShow, ph = null;
        m.keepShow = null;
        Array.prototype.slice.call(root.childNodes).forEach(function (c) { if (c !== keep) root.removeChild(c); });
        if (keep) {
            Array.prototype.slice.call(frag.childNodes).forEach(function (c) { if (!ph && c.nodeType === 8 && c.nodeValue === "tl-show") ph = c; });
            if (!ph) { root.removeChild(keep); keep = null; }
        }
        if (!keep) { root.appendChild(frag); return; }
        while (frag.firstChild !== ph) root.insertBefore(frag.firstChild, keep);
        frag.removeChild(ph);
        root.appendChild(frag);
    }
    function runsOrdinal(n) {
        var t = n % 100;
        return n + (t > 10 && t < 14 ? "th" : n % 10 === 1 ? "st" : n % 10 === 2 ? "nd" : n % 10 === 3 ? "rd" : "th");
    }
    function runsModelCards(d, r, x, ranked) {
        var h = x.history || [], b = runsBest(h), ref = runsRefModel(d, r);
        if (x.stage === "waiting" || x.stage === "not_run" || x.stage === "failed" || (!runsDone(x) && x.stage === "finished")) {
            var why = x.stage === "waiting" ? x.name + " is waiting: the models train one after another, and it hasn't started yet."
                    : x.stage === "not_run" ? x.name + ": " + (x.message || "not trained.") : x.name + " failed: " + (x.error || x.message || "no reason given.");
            return el("div", { cls: "tl-r-banner " + (x.stage === "failed" ? "tl-r-bad" : "tl-r-wait"), text: why });
        }
        var cards = el("div", { cls: "tl-r-cards" });
        if (runsDone(x)) {
            var f = x.final, done = ranked.filter(runsDone), k = done.indexOf(x);
            cards.appendChild(runsCard("mAP50", f2(f.map50), "", ref ? "in use now: " + f2(ref.map50) : done.length > 1 ? runsOrdinal(k + 1) + " of " + done.length + " in this run" : "on the test photos"));
            cards.appendChild(runsCard("Finds", f.found === null || f.found === undefined ? "–" : f.found, "of " + (f.of === null || f.of === undefined ? "–" : f.of), "labelled defects on the test photos"));
            cards.appendChild(runsCard("Wrong boxes", f.wrong === null || f.wrong === undefined ? "–" : f.wrong, "", "boxes drawn where there was no defect"));
            cards.appendChild(runsCard("Took", f.trainMinutes ? Math.round(f.trainMinutes) : "–", "min",
                ((f.epochsRun || h.length) + " epochs, stopped when it stopped improving") + (f.msPerTile ? " · " + f.msPerTile + " ms a tile" : "")));
        } else {
            cards.appendChild(runsCard("mAP50, best so far", b ? f2(b.map50) : "–", "", b ? "at epoch " + b.epoch : "after the first epoch"));
            cards.appendChild(runsCard("Epoch", x.stage === "scoring" ? h.length : h.length + 1, "", x.stage === "scoring" ? "done; scoring now" : "of up to " + (x.epochs || r.epochs || 100) + ", usually stops near 30"));
            cards.appendChild(runsCard("Running for", x.elapsedMinutes || 0, "min", "since this model started"));
            cards.appendChild(runsCard("In use now", ref ? f2(ref.map50) : "–", "", ref ? ref.version + " · " + ref.name : "no model in use yet"));
        }
        return cards;
    }

    // ==== The design the user agreed on 24 Nov 2026 (after "way too much information"): the plain answer at the top,
    // the timeline under the five steps while a run is going, Compare their boxes in a big popup; the chart, accuracy
    // per class and the log in a folded Details panel.
    function runsHas(v) { return v !== null && v !== undefined && !isNaN(v); }

    // ---- The answer in plain words. "Finds 4 in 10 defects" = how many of the test photos' labels it found; "wrong
    // boxes" = its boxes where there is no label.
    function runsTenths(n, of) {
        var t = Math.round(10 * n / of);
        return t <= 0 ? "fewer than 1 in 10" : t >= 10 ? "all the" : t + " in 10";
    }
    function runsTestPhotos(r) { return r && r.testPhotos === 1 ? "the test photo" : "the test photos"; }
    function runsFinds(f, r) {
        var t = runsHas(f.found) && f.of ? "finds " + runsTenths(f.found, f.of) + " defects on " + runsTestPhotos(r) + " (" + f.found + " of " + f.of + ")"
                                         : "scores mAP50 " + f2(f.map50);
        if (runsHas(f.wrong)) t += " and draws " + f.wrong + " wrong " + (f.wrong === 1 ? "box" : "boxes");
        return t;
    }
    function runsFoundShort(f) {   // "finds 51, 59 wrong"
        return runsHas(f.found) ? "finds " + f.found + (runsHas(f.wrong) ? ", " + f.wrong + " wrong" : "") : "mAP50 " + f2(f.map50);
    }
    // the model in use, wherever it comes from
    function runsInUse(d, r) {
        var u = d.inUse;
        if (!u) return null;
        var run = (d.runs || []).filter(function (x) { return x.version === u.version; })[0];
        var mod = run ? runsModels(run).filter(function (x) { return x.id === u.model; })[0] : null;
        return { label: u.version === r.version ? u.name : u.version + " · " + u.name, same: u.version === r.version, id: u.model,
                 map50: u.map50, final: mod && mod.final ? mod.final : null };
    }
    function runsVsInUse(d, r, x) {   // " It finds 5 more than the model in use (v8 · RF-DETR Medium: 47 of 130)."
        var u = runsInUse(d, r);
        if (!u) return "";
        if (u.same && u.id === x.id) return " It's the model in use.";
        var a = x.final, b = u.final;
        if (!b || !runsHas(a.found) || !runsHas(b.found) || a.of !== b.of) return " The model in use (" + u.label + ") scores mAP50 " + f2(u.map50) + ".";
        var k = a.found - b.found;
        return " It finds " + (k === 0 ? "as many as" : Math.abs(k) + (k > 0 ? " more than" : " fewer than")) + " the model in use (" + u.label + ": " + b.found + " of " + b.of + ").";
    }
    function runsSpeedVs(x, y) {      // " and faster: 38 ms a tile against 92"
        var a = x.final.msPerTile, b = y.final.msPerTile;
        if (!a || !b) return "";
        return a < b * 0.8 ? " and faster: " + a + " ms a tile against " + b : a > b * 1.25 ? " but slower: " + a + " ms a tile against " + b : "";
    }
    function runsGoneText(ranked) {   // the models not trained, and the failed ones
        var out = [], nr = ranked.filter(function (x) { return x.stage === "not_run"; });
        if (nr.length) {
            var late = nr.every(function (x) { return /7 pm|switches|out of time/i.test(x.message || ""); });
            out.push(runsListText(nr.map(function (x) { return x.name; })) + (nr.length > 1 ? " weren't trained: " : " wasn't trained: ") +
                     (late ? (nr.length > 1 ? "they" : "it") + " would have ended after the VM switches off at 7 pm."
                           : nr.map(function (x) { return (x.message || "no reason given").replace(/^Not trained:\s*/i, ""); }).join(" ")));
        }
        ranked.filter(function (x) { return x.stage === "failed"; }).forEach(function (x) {
            out.push(x.name + " failed: " + (x.error || x.message || "no reason given") + ".");
        });
        return out;
    }
    // Compare their boxes (24 Nov 2026): on the summary card; the popup opens on the first test tile and Prev / Next goes
    // through the others. The boxes are asked for when it is pressed (runsCompareLoad).
    function runsCmpBtn(m, d, r, models) {
        var done = models.filter(runsDone);
        if (!r.hasBoxes || !done.length || !m.ref) return null;
        var nameOf = {};
        (d.classes || []).forEach(function (c) { nameOf[c.code] = c.name || c.code; });
        // the tiles once they have come (runsCompareLoad), so a redraw keeps them
        m.cmpCtx = { version: r.version, tiles: (m.boxCache && m.boxCache[r.version]) || null, models: done, d: d, r: r, nameOf: nameOf };
        return el("button", { type: "button", cls: "tl-r-use tl-r-cmp", "data-act": "cmp", text: m.cmpLoading ? "Getting their boxes…" : "Compare their boxes",
                              disabled: m.cmpLoading ? true : null });
    }
    // withUse: the card has Use this model only where no leaderboard is under it (one model on its own, a run of one
    // model): the user's call, 24 Nov 2026 - with a leaderboard, Use this model is in its rows
    function runsVerdictBox(d, r, x, head, lines, small, extra, withUse) {
        var sw = el("span", { cls: "tl-r-sw" });
        sw.style.background = runsColour(d, x.id, runsModels(r).indexOf(x));
        var box = el("div", { cls: "tl-r-verdict" });
        box.appendChild(el("div", { cls: "vh" }, [sw, el("b", { text: head }), extra || null, withUse ? runsUseBtn(d, r, x) : null]));
        box.appendChild(el("ul", null, lines.filter(Boolean).map(function (t) { return el("li", { text: t }); })));
        if (small) box.appendChild(el("div", { cls: "vs", text: small }));
        return box;
    }
    // several models, all shown
    function runsVerdict(d, r, ranked, extra) {
        var done = ranked.filter(runsDone);
        if (!done.length || r.running) return null;
        var b = done[0], n = runsModels(r).length;
        var head = done.length > 1 ? b.name + " is the best of the " + done.length : n > 1 ? b.name + " is the only one trained" : b.name + " finished";
        var lines = ["It " + runsFinds(b.final, r) + "." + runsVsInUse(d, r, b)];
        var close = done.slice(1).filter(function (x) { return b.final.map50 - x.final.map50 < RUNS_CLOSE - 1e-9; });
        close.forEach(function (x) { lines.push(x.name + " is about the same (" + runsFoundShort(x.final) + ")" + runsSpeedVs(x, b) + "."); });
        if (!close.length && done.length > 1 && b.final.msPerTile) {
            var fast = done.filter(function (x) { return x.final.msPerTile; }).sort(function (p, q) { return p.final.msPerTile - q.final.msPerTile; })[0];
            lines.push(fast === b ? "It's also the fastest: " + b.final.msPerTile + " ms a tile."
                                  : "It's slower: " + b.final.msPerTile + " ms a tile against " + fast.final.msPerTile + " for " + fast.name + ".");
        }
        lines = lines.concat(runsGoneText(ranked));
        if (!d.inUse) lines.push("No model is in use yet.");
        return runsVerdictBox(d, r, b, head, lines, null, extra, false);   // the scores, and Use this model, are in the leaderboard right under it
    }
    // one model of the run on its own (the Show drop-down)
    function runsModelVerdict(d, r, x, ranked, extra) {
        if (!runsDone(x)) return null;
        var done = ranked.filter(runsDone), k = done.indexOf(x), best = done[0];
        var head = done.length > 1 ? (k === 0 ? x.name + " is the best of the " + done.length : x.name + " is " + runsOrdinal(k + 1) + " of the " + done.length) : x.name + " finished";
        var lines = ["It " + runsFinds(x.final, r) + "." + runsVsInUse(d, r, x)];
        if (k > 0 && best.final.map50 - x.final.map50 < RUNS_CLOSE - 1e-9) lines.push("About the same as " + best.name + " (" + runsFoundShort(best.final) + ").");
        if (k === 0) {
            var close = done.slice(1).filter(function (y) { return x.final.map50 - y.final.map50 < RUNS_CLOSE - 1e-9; });
            if (close.length) lines.push(runsListText(close.map(function (y) { return y.name + " (" + runsFoundShort(y.final) + ")"; })) + (close.length > 1 ? " are" : " is") + " about the same.");
        }
        if (x.final.msPerTile) lines.push("Speed: " + x.final.msPerTile + " ms a tile.");
        return runsVerdictBox(d, r, x, head, lines, null, extra, true);   // its scores are in the cards right under it
    }
    // a run of one model (every run before 30 Nov 2026, or one model ticked)
    function runsOneVerdict(d, r, prev) {
        var x = runsModels(r)[0];
        var lines = ["It " + runsFinds(r.final, r) + "." + runsVsInUse(d, r, x)];
        if (prev && prev.final && runsHas(prev.final.found) && runsHas(r.final.found) && prev.final.of === r.final.of) {
            var k = r.final.found - prev.final.found;
            lines.push("The run before (" + prev.version + ") found " + prev.final.found + (k ? ": " + Math.abs(k) + (k > 0 ? " more now." : " fewer now.") : ": the same.") +
                       (prev.photos !== r.photos ? " It had " + prev.photos + " photos, so not like for like." : ""));
        }
        return runsVerdictBox(d, r, x, x.name + " finished", lines, null, null, true);   // the scores are in the cards right under it
    }

    // ---- The run as a timeline, while it is going. One row per model: done = solid, training = solid up to now and
    // pale after, waiting = an outline at its expected time, won't fit = grey stripes; a line for now, and one at 7 pm
    // when the VM switches itself off (when it matters). Times are local minutes of the day: r.startMin, r.nowMin,
    // r.vmOffMin; per model startMin / endMin once known, and estMinutes (its whole turn, scoring and saving included:
    // RUNS_SCORE_MIN adds nothing since the estimates have it); the VM gets RUNS_READY_MIN to start.
    var RUNS_SCORE_MIN = 0, RUNS_READY_MIN = 5;
    function runsClockOf(n, about) {   // 605 -> "10:05 AM"; about (an estimate): up to the next 5 minutes, as "Done by about"
        n = about ? Math.ceil(Math.round(n) / 5) * 5 : Math.round(n);
        var h = Math.floor(n / 60) % 24, mm = n % 60;
        return (h % 12 || 12) + ":" + (mm < 10 ? "0" : "") + mm + (h < 12 ? " AM" : " PM");
    }
    function runsRangeOf(a, b, about) {   // "10:05–10:40 AM", "11:40 AM–12:25 PM"
        var x = runsClockOf(a, about), y = runsClockOf(b, about);
        return (x.slice(-2) === y.slice(-2) ? x.slice(0, -3) : x) + "–" + y;
    }
    function runsHourOf(n) { var h = Math.floor(n / 60) % 24; return (h % 12 || 12) + (h < 12 ? " AM" : " PM"); }
    function runsPale(hex, a) {
        var v = parseInt((hex || "#888888").slice(1), 16);
        return "rgba(" + (v >> 16 & 255) + "," + (v >> 8 & 255) + "," + (v & 255) + "," + a + ")";
    }
    function runsSlots(r, models) {
        var t = r.startMin + RUNS_READY_MIN, now = r.running && runsHas(r.nowMin) ? r.nowMin : null;
        return models.map(function (x) {
            var est = (x.estMinutes || (x.final && x.final.trainMinutes) || 30) + RUNS_SCORE_MIN, s;
            if (x.stage === "not_run") {
                var f = runsHas(x.startMin) ? x.startMin : t;
                s = { from: f, to: runsHas(x.endMin) ? x.endMin : f + est, kind: "skip" };
            } else if (runsHas(x.startMin) && runsHas(x.endMin)) s = { from: x.startMin, to: x.endMin, kind: x.stage === "failed" ? "fail" : "done" };
            else if (runsHas(x.startMin)) s = { from: x.startMin, to: Math.max(x.startMin + est, now || 0), kind: "now" };
            else { var w = Math.max(t, now || 0); s = { from: w, to: w + est, kind: "wait" }; }
            s.x = x;
            if (s.kind !== "skip") t = s.to;
            return s;
        });
    }
    function runsTimeline(d, r, models) {
        if (!runsHas(r.startMin) || !models.length) return null;
        var slots = runsSlots(r, models), vmOff = runsHas(r.vmOffMin) ? r.vmOffMin : 19 * 60;
        var now = r.running && runsHas(r.nowMin) ? r.nowMin : null;
        var a = r.startMin, b = Math.max.apply(null, slots.map(function (s) { return s.to; }).concat([now || 0, a + 60]));
        var skips = slots.some(function (s) { return s.kind === "skip"; }), showOff = skips || vmOff - b < 75;
        if (showOff) b = Math.max(b, vmOff + 8);
        var span = b - a, at = function (v) { return (100 * (v - a) / span).toFixed(2) + "%"; };
        var grid = el("div", { cls: "tl-r-tlg" });
        grid.style.gridTemplateRows = "auto repeat(" + slots.length + ", 34px) auto";
        var axis = el("div", { cls: "ax", "aria-hidden": "true" });
        axis.style.gridColumn = "2";
        axis.style.gridRow = "1";
        var step = span > 420 ? 120 : span > 180 ? 60 : 30;
        for (var h = Math.ceil(a / step) * step; h <= b; h += step) {
            var p = 100 * (h - a) / span;
            var tk = el("span", { cls: "tk" + (p < 5 ? " l" : p > 95 ? " r" : ""), text: step < 60 && h % 60 ? runsClockOf(h).replace(/ (AM|PM)$/, "") : runsHourOf(h) });
            tk.style.left = p.toFixed(2) + "%";
            axis.appendChild(tk);
        }
        grid.appendChild(axis);
        slots.forEach(function (s, i) {
            var x = s.x, colour = runsColour(d, x.id, models.indexOf(x));
            var when = s.kind === "done" ? runsRangeOf(s.from, s.to) + " ✓"
                     : s.kind === "now" ? "now · ends about " + runsClockOf(s.to, true)
                     : s.kind === "wait" ? "about " + runsRangeOf(s.from, s.to, true)
                     : s.kind === "skip" ? "not trained: would have ended " + runsClockOf(s.to, true)
                     : "failed at " + runsClockOf(s.to);
            var sw = el("span", { cls: "tl-r-sw" });
            sw.style.background = colour;
            var nm = el("div", { cls: "nm" }, [el("div", { cls: "n1" }, [sw, el("b", { text: x.name })]), el("div", { cls: "n2 " + s.kind, text: when })]);
            nm.style.gridRow = String(i + 2);
            grid.appendChild(nm);
            var trk = el("div", { cls: "trk" });
            trk.style.gridRow = String(i + 2);
            var bar = el("div", { cls: "bar " + s.kind, title: x.name + ": " + when });
            bar.style.left = at(s.from);
            bar.style.width = Math.max(0.6, 100 * (s.to - s.from) / span).toFixed(2) + "%";
            if (s.kind === "done") bar.style.background = colour;
            if (s.kind === "wait") { bar.style.borderColor = colour; bar.style.background = runsPale(colour, 0.12); }
            if (s.kind === "now") {
                bar.style.background = runsPale(colour, 0.28);
                var fill = el("i");
                fill.style.background = colour;
                fill.style.width = Math.min(100, 100 * ((now || s.from) - s.from) / Math.max(1, s.to - s.from)).toFixed(1) + "%";
                bar.appendChild(fill);
            }
            trk.appendChild(bar);
            grid.appendChild(trk);
        });
        var over = el("div", { cls: "ov", "aria-hidden": "true" });
        over.style.gridColumn = "2";
        over.style.gridRow = "2 / span " + slots.length;
        var marks = el("div", { cls: "mk", "aria-hidden": "true" });
        marks.style.gridColumn = "2";
        marks.style.gridRow = String(slots.length + 2);
        function line(v, cls, text) {
            var ln = el("div", { cls: "ln " + cls });
            ln.style.left = at(v);
            over.appendChild(ln);
            var p = 100 * (v - a) / span, lb = el("span", { cls: cls + (p > 88 ? " r" : p < 8 ? " l" : ""), text: text });
            lb.style.left = p.toFixed(2) + "%";
            marks.appendChild(lb);
        }
        if (now) line(now, "now", "now " + runsClockOf(now));
        if (showOff) line(vmOff, "off", runsHourOf(vmOff) + " · the VM switches off");
        grid.appendChild(over);
        grid.appendChild(marks);
        var box = el("div", { cls: "tl-r-tl" }, [grid]);
        var real = slots.filter(function (s) { return s.kind !== "skip"; }), end = real.length ? real[real.length - 1].to : null;
        box.appendChild(el("div", { cls: "ft", text: r.running ? (end ? "Done by about " + runsClockOf(end, true) + "." : "")
            : end ? "Finished at " + runsClockOf(end) + ", " + runsMins(end - r.startMin) + " after it started." : "" }));
        return box;
    }

    // ---- Compare their boxes: the test tile in a big popup like Compare AIs: your labels, then one big picture per
    // model; Prev / Next through the test tiles; one zoom for all (the wheel, − + Fit, the wheel held down moves);
    // pointing at a box lights that spot in every picture and the line under them says which models found it. The
    // module's own Compare AIs styles and zoom are used; nothing here changes anything. The tiles and boxes come from the
    // BO when the button is pressed (GetRunBoxes: each model's boxes at its best setting, the one its "finds" counts
    // are at), each tile's picture when it is shown (GetRunTile), both kept for the page's life.
    // Right / wrong / missed as mAP50 counts them: the same class, overlapping at least half, the most confident first,
    // each label found once - with the label each right box found
    function runsPairs(labels, boxes) {
        var used = labels.map(function () { return -1; }), pairs = [], wrong = [];
        (boxes || []).slice().sort(function (a, b) { return (b.score || 0) - (a.score || 0); }).forEach(function (p) {
            var best = -1, bi = 0.5;
            labels.forEach(function (l, i) {
                if (used[i] >= 0 || l.cls !== p.cls) return;
                var v = runsIou(l.box, p.box);
                if (v >= bi) { bi = v; best = i; }
            });
            if (best >= 0) { used[best] = pairs.length; pairs.push({ p: p, li: best }); } else wrong.push(p);
        });
        return { pairs: pairs, wrong: wrong, missed: labels.map(function (l, i) { return used[i] < 0 ? i : -1; }).filter(function (i) { return i >= 0; }) };
    }
    // The button: the run's tiles and boxes from the BO the first time (the button says it is busy meanwhile), then the popup
    function runsCompareLoad(m) {
        var c = m.cmpCtx;
        if (!c || m.cmp || m.cmpLoading) return;
        m.boxCache = m.boxCache || {};
        if (m.boxCache[c.version]) {
            c.tiles = m.boxCache[c.version];
            runsCompareOpen(m);
            return;
        }
        if (!m.ref) return;
        var done = function (open) {
            m.cmpLoading = false;
            runsRender(m);
            if (open) runsCompareOpen(m);
        };
        m.cmpLoading = true;
        runsRender(m);
        Promise.resolve().then(function () { return m.ref.invokeMethodAsync("RunBoxesFromJs", c.version); }).then(function (json) {
            var res = parse(json) || {};
            if (!res.ok || !(res.tiles || []).length) { done(false); return; }      // the BO said why (a toast)
            m.boxCache[c.version] = res.tiles;
            if (m.cmpCtx && m.cmpCtx.version === c.version) m.cmpCtx.tiles = res.tiles;
            done(m.cmpCtx && m.cmpCtx.version === c.version);
        }).catch(function () { done(false); });
    }
    // A tile's picture: from the BO the first time; every picture of the popup gets it once it is here
    function runsTilePicture(o, t) {
        if (t.src || t.asked || !o.m.ref) return;
        t.asked = true;
        Promise.resolve().then(function () { return o.m.ref.invokeMethodAsync("RunTileFromJs", o.c.version, t.tile); }).then(function (json) {
            var res = parse(json) || {};
            t.asked = false;
            if (!res.ok || !res.picture) { t.failed = true; return; }
            t.src = res.picture;
            if (o.m.cmp === o && o.c.tiles[o.i] === t) {
                o.pics.forEach(function (p) { var img = p.layer.querySelector("img"); if (img) img.src = t.src; });
                var next = o.c.tiles[o.i + 1];
                if (next) runsTilePicture(o, next);       // the next one, ready for Next
            }
        }).catch(function () { t.asked = false; });
    }
    function runsCompareOpen(m) {
        var c = m.cmpCtx;
        if (!c || !c.tiles || !c.tiles.length || m.cmp) return;
        injectCss();
        injectCompareCss();
        var o = { m: m, c: c, i: Math.max(0, c.tiles.map(function (t) { return t.no; }).indexOf(m.boxTile)), pics: [], zoom: { z: 1, fx: 0, fy: 0 },
                  pan: null, downOnMask: false, hint: null, grid: null };
        m.cmp = o;
        var tid = m.elementId + "__cmp_models";
        o.title = el("h2", { id: tid });
        o.zoomOut = el("button", { type: "button", cls: "tl-zb", "data-c": "zoom-out", "aria-label": "Zoom out", title: "Zoom out", text: "−" });
        o.zoomLvl = el("span", { cls: "tl-zlvl", text: "100%" });
        o.zoomIn = el("button", { type: "button", cls: "tl-zb", "data-c": "zoom-in", "aria-label": "Zoom in", title: "Zoom in", text: "+" });
        o.zoomFit = el("button", { type: "button", cls: "tl-zb", "data-c": "zoom-fit", title: "Show the whole tile", text: "Fit" });
        o.prevBtn = el("button", { type: "button", cls: "tl-nav", "data-c": "prev", text: "‹ Prev" });
        o.nextBtn = el("button", { type: "button", cls: "tl-nav", "data-c": "next", text: "Next ›" });
        o.closeBtn = el("button", { type: "button", cls: "tl-close", "data-c": "close", "aria-label": "Close", text: "✕" });
        o.body = el("div", { cls: "tl-dlg-body" });
        o.dlg = el("div", { cls: "tl-dlg tl-cmp tl-cmpm", role: "dialog", "aria-modal": "true", "aria-labelledby": tid }, [
            el("div", { cls: "tl-dlg-top" }, [o.title,
                el("span", { cls: "tl-zoom", role: "group", "aria-label": "Zoom all the pictures" }, [o.zoomOut, o.zoomLvl, o.zoomIn, o.zoomFit]),
                o.prevBtn, o.nextBtn, o.closeBtn]),
            o.body]);
        o.el = el("div", { cls: "tl-mask tl-cmpmask" }, [o.dlg]);
        o.el.addEventListener("click", function (e) { runsCompareClick(o, e); });
        o.el.addEventListener("mouseover", function (e) { runsComparePoint(o, e, true); });
        o.el.addEventListener("mouseout", function (e) { runsComparePoint(o, e, false); });
        o.el.addEventListener("focusin", function (e) { runsComparePoint(o, e, true); });
        o.el.addEventListener("focusout", function (e) { runsComparePoint(o, e, false); });
        o.el.addEventListener("keydown", function (e) { if (e.key === "Escape") { e.preventDefault(); runsCompareClose(o); } });
        o.el.addEventListener("wheel", function (e) { onCompareWheel(o, e); }, { passive: false });
        o.el.addEventListener("pointerdown", function (e) { onComparePanStart(o, e); });
        o.el.addEventListener("pointermove", function (e) { if (o.pan && e.pointerId === o.pan.pointer) moveComparePan(o, e); });
        o.el.addEventListener("pointerup", function (e) { if (o.pan && e.pointerId === o.pan.pointer) endComparePan(o, e); });
        o.el.addEventListener("pointercancel", function (e) { if (o.pan && e.pointerId === o.pan.pointer) endComparePan(o, e); });
        o.el.addEventListener("mousedown", function (e) { if (e.button === 1 && e.target.closest && e.target.closest(".tl-cmp-pic")) e.preventDefault(); });
        document.body.appendChild(o.el);
        runsComparePaint(o);
        o.closeBtn.focus();
    }
    function runsCmpBox(kind, b, spot, label, tag) {
        var n = el(kind === "missed" ? "div" : "button", kind === "missed" ? { cls: "tl-cghost", "data-spot": spot, title: label }
            : { type: "button", cls: "tl-cbox " + (kind === "label" ? "tl-c-label" : kind === "right" ? "tl-c-likely" : "tl-c-check") + (b.box[1] < 0.06 ? " tl-low" : ""),
                "data-spot": spot, "aria-label": label }, [el("span", { cls: "tl-ctag", text: tag })]);
        if (kind === "missed" && b.box[1] < 0.06) n.classList.add("tl-low");
        place(n, b.box);
        return n;
    }
    function runsComparePaint(o) {
        var c = o.c, t = c.tiles[o.i], cn = function (b) { return c.nameOf[b.cls] || b.cls; };
        o.zoom = { z: 1, fx: 0, fy: 0 };
        o.title.textContent = "";
        o.title.appendChild(document.createTextNode("How each model saw test tile " + t.no + " of " + c.tiles.length));
        o.title.appendChild(el("small", { text: (t.photo ? t.photo + " · " : "") + (t.row ? "row " + t.row + ", col " + t.col : t.tile) }));
        o.prevBtn.disabled = o.i <= 0;
        o.nextBtn.disabled = o.i >= c.tiles.length - 1;
        o.body.textContent = "";
        o.body.appendChild(el("div", { cls: "tl-cmp-key" }, [
            el("span", {}, [el("i", { cls: "tl-c-label" }), "your label"]), el("span", {}, [el("i", { cls: "tl-c-likely" }), "found your label"]),
            el("span", {}, [el("i", { cls: "tl-c-check" }), "a box where you have no label"]), el("span", {}, [el("i", { cls: "tl-cmp-kmiss" }), "a label it missed"]),
            el("span", { cls: "tl-cmp-hint", text: "Point at a box to see it in every picture. The mouse wheel zooms them all." })]));
        o.grid = el("div", { cls: "tl-cmp-grid" });
        o.grid.style.gridTemplateColumns = "repeat(" + (c.models.length + 1) + ", minmax(0, 1fr))";
        o.pics = [];
        o.found = t.labels.map(function () { return []; });   // per label: the models that found it
        o.wrongs = {};
        var cols = [null].concat(c.models);
        cols.forEach(function (x, ci) {
            var boxes = el("div", { cls: "tl-cmp-boxes" }), head, sub;
            if (!x) {
                t.labels.forEach(function (l, li) { boxes.appendChild(runsCmpBox("label", l, "L" + li, "Your label: " + cn(l), cn(l))); });
                head = [el("b", { text: "Your labels" })];
                sub = t.labels.length + (t.labels.length === 1 ? " label" : " labels") + " on this tile";
            } else {
                var res = runsPairs(t.labels, (t.models || {})[x.id]);
                res.missed.forEach(function (li) { boxes.appendChild(runsCmpBox("missed", t.labels[li], "L" + li, x.name + " missed your " + cn(t.labels[li]) + " label", "missed")); });
                res.pairs.forEach(function (q) {
                    o.found[q.li].push(x.name);
                    boxes.appendChild(runsCmpBox("right", q.p, "L" + q.li, x.name + ": " + cn(q.p) + ", found your label", cn(q.p)));
                });
                res.wrong.forEach(function (p, k) {
                    var key = "W" + ci + "-" + k;
                    o.wrongs[key] = { x: x, p: p };
                    boxes.appendChild(runsCmpBox("wrong", p, key, x.name + ": " + cn(p) + ", where you have no label", cn(p)));
                });
                var sw = el("span", { cls: "tl-r-sw" });
                sw.style.background = runsColour(c.d, x.id, runsModels(c.r).indexOf(x));
                head = [sw, el("b", { text: x.name })];
                sub = "finds " + res.pairs.length + " of " + t.labels.length + " · " + res.wrong.length + " wrong";
            }
            var layer = el("div", { cls: "tl-cmp-zl" }, [el("img", { src: t.src || null, alt: "Tile " + t.no + (x ? " with " + x.name + "'s boxes" : " with your labels") }), boxes]);
            var pic = el("div", { cls: "tl-cmp-pic" }, [layer]);
            o.grid.appendChild(el("div", { cls: "tl-cmp-col" }, [el("div", { cls: "tl-cmp-head" }, head.concat([el("span", { text: sub })])), pic]));
            o.pics.push({ layer: layer, pic: pic });
        });
        o.body.appendChild(o.grid);
        o.line = el("div", { cls: "tl-cmp-line", role: "status", "aria-live": "polite" });
        o.body.appendChild(o.line);
        o.body.appendChild(el("p", { cls: "tl-cmp-foot", text: (c.r.testPhotos === 1 ? "The test photo was kept back from training, so the models never saw it."
            : "The test photos were kept back from training, so the models never saw them.") + " Each model's boxes are at its best setting, the one its finds and wrong boxes are counted at. Nothing here changes anything." }));
        applyCompareZoom(o);
        runsCompareLight(o, null);
        if (t.src) { var nt = c.tiles[o.i + 1]; if (nt) runsTilePicture(o, nt); }
        else if (t.failed) o.line.textContent = "This tile's picture could not be read from the cloud.";
        else runsTilePicture(o, t);
    }
    function runsCompareLight(o, spot) {
        if (!o.grid) return;
        o.grid.classList.toggle("tl-cmp-lit", !!spot);
        Array.prototype.forEach.call(o.grid.querySelectorAll("[data-spot]"), function (b) { b.classList.toggle("tl-on", !!spot && b.getAttribute("data-spot") === spot); });
        o.line.textContent = "";
        var c = o.c, t = c.tiles[o.i], all = c.models.map(function (x) { return x.name; });
        var cn = function (b) { return c.nameOf[b.cls] || b.cls; };
        if (!spot) { o.line.appendChild(el("span", { cls: "tl-cmp-idle", text: "Point at a box to see which models found it." })); return; }
        if (spot.charAt(0) === "L") {
            var li = parseInt(spot.slice(1), 10), got = o.found[li] || [], miss = all.filter(function (n) { return got.indexOf(n) < 0; });
            var text = "Your label: " + cn(t.labels[li]) + ". ";
            text += !got.length ? "None of the models found it." : !miss.length ? (all.length > 1 ? "All " + all.length + " models found it." : got[0] + " found it.")
                  : runsListText(got) + " found it; " + runsListText(miss) + " missed it.";
            o.line.appendChild(el("span", { text: text }));
        } else {
            var w = o.wrongs[spot];
            if (w) o.line.appendChild(el("span", { text: w.x.name + " drew " + cn(w.p) + " here, where you have no label." }));
        }
    }
    function runsComparePoint(o, e, on) {
        if (o.pan) return;
        var b = e.target.closest ? e.target.closest("[data-spot]") : null;
        if (!b || !o.grid || !o.grid.contains(b)) return;
        if (on) { runsCompareLight(o, b.getAttribute("data-spot")); return; }
        var to = e.relatedTarget;
        if (to && to.closest && to.closest("[data-spot]") === b) return;
        runsCompareLight(o, null);
    }
    function runsCompareClick(o, e) {
        if ((e.target === o.el && o.downOnMask) || (e.target.closest && e.target.closest("[data-c=close]"))) { runsCompareClose(o); return; }
        var b = e.target.closest ? e.target.closest("[data-c]") : null, act = b ? b.getAttribute("data-c") : "";
        if ((act === "prev" || act === "next") && !b.disabled) {
            var had = document.activeElement;
            o.i += act === "prev" ? -1 : 1;
            o.m.boxTile = o.c.tiles[o.i].no;     // opened again, the popup starts on this tile
            runsComparePaint(o);
            if (had === o.nextBtn && o.nextBtn.disabled) o.prevBtn.focus();
            if (had === o.prevBtn && o.prevBtn.disabled) o.nextBtn.focus();
            return;
        }
        if (act === "zoom-in" || act === "zoom-out") { compareZoomAt(o, 0.5, 0.5, act === "zoom-in" ? 1.25 : 1 / 1.25); return; }
        if (act === "zoom-fit") { o.zoom = { z: 1, fx: 0, fy: 0 }; applyCompareZoom(o); }
    }
    function runsCompareClose(o) {
        if (o.el.parentNode) o.el.parentNode.removeChild(o.el);
        o.m.cmp = null;
        var back = o.m.root.querySelector("[data-act=cmp]");
        if (back) back.focus();
    }


    // ---- Build training set: "Models for this run" (30 Nov 2026) -------------------------------------------------------
    // The models ⚙ AI settings ticks for the use case, shown here but not changed here (the user's call, 24 Nov 2026: one
    // place chooses them), with what a run started now would do: which models finish before the VM switches itself off
    // (one that wouldn't is skipped, never cut off halfway), the time and the cost. The BO sends GetExportInfo's "train"
    // for the use case on screen: {models [{id, name, colour, minutes, fits}], fit, minutes, dollars, doneByText,
    // startByText, open (training can start now), running (a run is going)}. The box goes at the top of the column that
    // holds LIT_TRAIN, under the "2. Train" heading: that column is a flex column, so the box is added at its end and
    // put first with CSS order - nothing Blazor drew is moved or removed. An empty json takes the box away.
    var PLAN_CSS_ID = "trn-label-plan-v1";
    var PLAN_CSS = [
        'div:has(> div[id$="EpfSubContainer_LIT_TRAIN"])::before{order:-2}',
        '.tl-mm{order:-1;font:13px/1.45 Roboto,"Segoe UI",Arial,sans-serif;color:#24212B;border:1px solid #DED8E7;border-radius:6px;background:#fff;padding:10px 12px;margin:0 0 10px}',
        ".tl-mm-hd{display:flex;align-items:center;justify-content:space-between;gap:8px;font-weight:700;font-size:12.5px;margin-bottom:6px}",
        '.tl-mm-hd button{font:500 12px Roboto,"Segoe UI",Arial,sans-serif;color:#6A3EA1;background:none;border:0;padding:0;cursor:pointer;text-decoration:underline;white-space:nowrap}',
        ".tl-mm-hd button:focus-visible{outline:2px solid #6A3EA1;outline-offset:2px}",
        ".tl-mm-m{display:flex;align-items:center;gap:8px;padding:2px 0;font-size:12.5px}",
        ".tl-mm-m i{width:10px;height:10px;border-radius:2px;display:inline-block;flex:none}",
        ".tl-mm-m small{margin-left:auto;color:#686272;font-size:11.5px;white-space:nowrap}",
        ".tl-mm-m.skip span{color:#8E879A}.tl-mm-m.skip small{color:#8A5300}",
        ".tl-mm-sum{margin-top:6px;font-size:12px;color:#4A4352}",
        ".tl-mm-warn{margin-top:6px;font-size:12px;color:#8A5300}",
        ".tl-mm-note{margin-top:4px;font-size:12px;color:#686272}"
    ].join("\n");

    function planMins(n) {
        n = Math.round(n || 0);
        return n >= 60 ? Math.floor(n / 60) + " h " + (n % 60 < 10 ? "0" : "") + (n % 60) + " min" : n + " min";
    }

    function trainPlan(elementId, json, tries) {
        var lit = document.getElementById(elementId);
        if (!lit) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { trainPlan(elementId, json, tries + 1); }, 50);
            return false;
        }
        var sub = lit.closest ? lit.closest('div[id$="EpfSubContainer_LIT_TRAIN"]') : null;
        var col = sub ? sub.parentElement : null;
        if (!col) return false;
        if (!document.getElementById(PLAN_CSS_ID)) document.head.appendChild(el("style", { id: PLAN_CSS_ID, text: PLAN_CSS }));
        var id = elementId + "__MODELS", box = document.getElementById(id);
        var p = parse(json);
        if (!p || !p.models || !p.models.length) {
            if (box && box.parentNode) box.parentNode.removeChild(box);
            return true;
        }
        if (!box) {
            box = el("div", { id: id, cls: "tl-mm", role: "group", "aria-label": "Models for this run" });
            box.addEventListener("click", function (e) {
                var b = e.target.closest ? e.target.closest("[data-pp=ai]") : null;
                if (!b) return;
                var ai = document.getElementById(elementId.replace(/LIT_TRAIN$/, "BTN_AI_SETTINGS"));
                if (ai) ai.click();
            });
        }
        if (box.parentNode !== col) col.appendChild(box);
        while (box.firstChild) box.removeChild(box.firstChild);
        var canOpen = !!document.getElementById(elementId.replace(/LIT_TRAIN$/, "BTN_AI_SETTINGS"));
        box.appendChild(el("div", { cls: "tl-mm-hd" }, [el("span", { text: "Models for this run" }),
            canOpen ? el("button", { type: "button", "data-pp": "ai", title: "The models are chosen in ⚙ AI settings → Training", text: "⚙ AI settings" }) : null]));
        var showFit = p.open && !p.running;
        p.models.forEach(function (x) {
            var sw = el("i");
            sw.style.background = /^#[0-9A-Fa-f]{6}$/.test(x.colour || "") ? x.colour : "#8E879A";
            var late = showFit && !x.fits;
            box.appendChild(el("div", { cls: "tl-mm-m" + (late ? " skip" : "") }, [sw, el("span", { text: x.name }),
                el("small", { text: late ? "too late today" : "about " + planMins(x.minutes) })]));
        });
        if (!showFit) return true;
        var skip = p.models.filter(function (x) { return !x.fits; }), n = p.models.length, fit = p.fit;
        if (!fit) {
            box.appendChild(el("div", { cls: "tl-mm-warn", text: "Too late today: " + (n === 1 ? "it can't" : "none of them can") +
                " finish before the VM switches itself off at 7 pm. Start the training tomorrow morning." }));
            return true;
        }
        box.appendChild(el("div", { cls: "tl-mm-sum", text: fit + (fit === 1 ? " model" : " models, one after another") + " · about " + planMins(p.minutes) +
            " on the GPU VM · about $" + Number(p.dollars || 0).toFixed(2) }));
        if (skip.length) {
            var many = skip.length > 1, names = skip.map(function (x) { return x.name; });
            box.appendChild(el("div", { cls: "tl-mm-warn", text: "Too late today for " + (names.length < 2 ? names[0] : names.slice(0, -1).join(", ") + " and " + names[names.length - 1]) + ": " +
                (many ? "they" : "it") + " would end after the VM switches itself off at 7 pm, so the robot would skip " + (many ? "them" : "it") +
                ". Start tomorrow morning to train " + (many ? "them" : "it") + " too." }));
        } else {
            box.appendChild(el("div", { cls: "tl-mm-note", text: "Done by about " + p.doneByText + ". A run has to start by " + p.startByText +
                " to finish before the VM switches itself off at 7 pm." }));
        }
        return true;
    }
    // ---- Import & export page: the Import tab (the user's design, 19 Oct 2026) -----------------------------------
    // The BO reads the cloud's finished batches (GetCloudFolders) and hands one use case's folders here; the whole tab
    // is drawn into the Literal LIT_IMPORT: the folders on the left ("3 photos · 3 new"), the open folder's photos as a
    // grid in the middle (tick the new ones; the ones already in the Labelling list are greyed), and the import summary
    // on the right with the Import button. A photo's picture is an <i class="tl-th tl-th-<id>">, so its thumbnail and the
    // big picture on hover work exactly as they did in the Image dropdown (the pictures section above). Import hands the
    // ticked photos to the BO (ImportFromJs), which brings them in one by one and says how far it has got
    // (importProgress); then one photo opens, and two or more go back to the list. Opening a folder tells the BO
    // (ImportFolderFromJs), which fetches that folder's thumbnails.
    var IMPORT_CSS_ID = "trn-label-import-v1";
    var IMPORT_CSS = [
        '.tl-imp{font:13px/1.45 Roboto,"Segoe UI",Arial,sans-serif;color:#24212B;padding:4px 0 10px}',
        ".tl-i-note{padding:10px 2px;color:#5F697F}",
        ".tl-i-main{display:grid;grid-template-columns:250px minmax(0,1fr) 280px;gap:12px;align-items:start}",
        ".tl-i-panel{border:1px solid #DED8E7;border-radius:4px;overflow:hidden;min-width:0;background:#fff}",
        ".tl-i-hd{background:#E8DEF3;font-size:12px;font-weight:700;padding:8px 10px;display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:6px 10px;min-height:38px}",
        ".tl-i-tools{display:flex;flex-wrap:wrap;align-items:center;gap:8px 12px;font-weight:400}",
        ".tl-i-tools label{display:flex;align-items:center;gap:6px;font-size:12px;font-weight:400;cursor:pointer;margin:0}",
        ".tl-i-tools input{margin:0;cursor:pointer}",
        '.tl-i-pill{font:500 12px Roboto,"Segoe UI",Arial,sans-serif;color:#24212B;background:#fff;border:1px solid #DED8E7;border-radius:14px;padding:4px 11px;cursor:pointer}',
        ".tl-i-pill:disabled{color:#8E879A;cursor:default}",
        ".tl-i-folder{display:grid;gap:1px;width:100%;text-align:left;padding:9px 10px 9px 12px;border:0;border-top:1px solid #DED8E7;border-left:3px solid transparent;background:#fff;cursor:pointer;font:inherit;color:inherit}",
        ".tl-i-folder:first-child{border-top:0}",
        ".tl-i-folder:hover{background:#F6F3FA}",
        ".tl-i-folder.on{background:#E8DEF3;border-left-color:#6A3EA1}",
        ".tl-i-folder:disabled{cursor:default;opacity:.6}",
        ".tl-i-fname{font-size:13px;font-weight:500;display:flex;align-items:center;gap:7px;overflow-wrap:anywhere}",
        ".tl-i-fname svg{flex:none}",
        ".tl-i-fcnt{font-size:11.5px;color:#686272;padding-left:23px}",
        ".tl-i-fcnt b{color:#6A3EA1;font-weight:500}",
        ".tl-i-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:10px;padding:12px}",
        ".tl-i-card{border:1px solid #DED8E7;border-radius:4px;overflow:hidden;background:#fff;cursor:pointer;min-width:0;position:relative}",
        ".tl-i-card:hover{border-color:#8E879A}",
        ".tl-i-card.sel{border-color:#6A3EA1;box-shadow:0 0 0 1px #6A3EA1}",
        ".tl-i-card.done,.tl-i-card[aria-disabled]{cursor:default}",
        ".tl-i-card:focus-visible,.tl-i-folder:focus-visible,.tl-i-go:focus-visible,.tl-i-pill:focus-visible{outline:2px solid #6A3EA1;outline-offset:2px}",
        ".tl-i-pic{position:relative}",
        // the dropdown's 96 x 72 thumbnail rule (pictures section), made to fill the card
        ".tl-imp i.tl-th{display:block;width:100%;height:auto;aspect-ratio:4/3;margin:0;border-radius:0}",
        ".tl-i-card.done i.tl-th{filter:grayscale(1);opacity:.55}",
        ".tl-i-tick{position:absolute;top:7px;left:7px;width:18px;height:18px;border-radius:3px;background:#fff;border:1.5px solid #8E879A;display:grid;place-items:center;pointer-events:none}",
        ".tl-i-card.sel .tl-i-tick{background:#6A3EA1;border-color:#6A3EA1}",
        ".tl-i-card.done .tl-i-tick{background:#E6E2EC;border-color:#C9C2D4}",
        ".tl-i-tick svg{display:none}",
        ".tl-i-card.sel .tl-i-tick svg,.tl-i-card.done .tl-i-tick svg{display:block}",
        ".tl-i-flag{position:absolute;top:7px;right:7px;font-size:10.5px;font-weight:500;background:#fff;color:#686272;border-radius:3px;padding:1px 6px;pointer-events:none}",
        ".tl-i-cap{padding:6px 8px 7px;display:grid;gap:1px}",
        ".tl-i-fn{font-size:11.5px;font-weight:500;overflow-wrap:anywhere;line-height:1.3}",
        ".tl-i-meta{font-size:11px;color:#686272}",
        ".tl-i-card.done .tl-i-fn{color:#686272}",
        ".tl-i-empty{padding:18px 14px;font-size:12.5px;color:#686272}",
        ".tl-i-rows{padding:10px 12px 4px;display:grid;gap:6px;font-size:12.5px}",
        ".tl-i-row{display:flex;justify-content:space-between;gap:10px}",
        ".tl-i-row b{font-variant-numeric:tabular-nums}",
        ".tl-i-hint{padding:4px 12px 10px;font-size:11.5px;color:#686272}",
        ".tl-i-act{padding:0 12px 12px;display:grid;gap:10px}",
        '.tl-i-go{width:100%;font:500 13px Roboto,"Segoe UI",Arial,sans-serif;color:#fff;background:#6A3EA1;border:0;border-radius:4px;padding:10px 12px;cursor:pointer}',
        ".tl-i-go:disabled{background:#E3DFE9;color:#686272;cursor:default}",
        // while an import runs the button is Cancel import (19 Oct 2026)
        ".tl-i-go.stop{background:#fff;color:#B3261E;border:1px solid #E5B9B4}",
        ".tl-i-go.stop:disabled{background:#fff;color:#8E879A;border-color:#DED8E7}",
        ".tl-i-prog{font-size:12.5px;display:grid;gap:6px}",
        ".tl-i-bar{height:6px;background:#EEE9F4;border-radius:3px;overflow:hidden}",
        ".tl-i-bar i{display:block;height:100%;width:0;background:#6A3EA1;transition:width .35s ease}",
        ".tl-i-msg{font-size:12.5px;border-radius:4px;padding:8px 10px}",
        ".tl-i-msg.info{background:#F6F3FA;border:1px solid #DED8E7}",
        ".tl-i-msg.error{background:#FBEAE8;border:1px solid #F0C4BF;color:#8C1D18}",
        "@media (max-width:1100px){.tl-i-main{grid-template-columns:220px minmax(0,1fr)}.tl-i-sum{grid-column:1/-1}}",
        "@media (max-width:700px){.tl-i-main{grid-template-columns:minmax(0,1fr)}.tl-i-grid{grid-template-columns:repeat(2,minmax(0,1fr))}}",
        "@media (prefers-reduced-motion:reduce){.tl-i-bar i{transition:none}}"
    ].join("\n");
    var impMounts = {};    // elementId -> {stamp, root, data, folder, picked {folder key: {photo: true}}, hide, busy, stopping, prog, msg, ref, focus}

    function importCss() {
        if (!document.getElementById(IMPORT_CSS_ID)) document.head.appendChild(el("style", { id: IMPORT_CSS_ID, text: IMPORT_CSS }));
    }

    function nPlural(n, one, many) { return n + " " + (n === 1 ? one : many); }

    // The tab's state and its one root element, made the first time. As with the runs tab, the Literal's own content
    // stays empty and is never touched (a node of Blazor's removed by us crashes Blazor's next redraw).
    function importState(elementId) {
        var m = impMounts[elementId];
        if (!m) {
            m = impMounts[elementId] = { stamp: "", root: null, data: null, folder: "", picked: {}, hide: false, busy: false,
                                          stopping: false, prog: null, msg: null, ref: null, focus: null };
            m.root = el("div", { cls: "tl-imp" });
            m.root.addEventListener("click", function (ev) { importClick(m, ev.target); });
            m.root.addEventListener("change", function (ev) {
                if (ev.target && ev.target.getAttribute && ev.target.getAttribute("data-act") === "hide") {
                    m.hide = !!ev.target.checked;
                    m.focus = null;
                    importRender(m);
                }
            });
            m.root.addEventListener("keydown", function (ev) {
                if (ev.key !== "Enter" && ev.key !== " ") return;
                var card = ev.target && ev.target.closest ? ev.target.closest(".tl-i-card[data-photo]") : null;
                if (card && m.root.contains(card)) {
                    ev.preventDefault();
                    importToggle(m, card.getAttribute("data-photo"));
                }
            });
        }
        return m;
    }

    // The BO: draw (or redraw with fresh data) into the Literal. stamp: this drawing, for importIsMounted. "ok" once
    // drawn; "waiting" while the Literal isn't on the page yet (tried again for 3 seconds).
    function importMount(elementId, stamp, json, dotnetRef, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { importMount(elementId, stamp, json, dotnetRef, tries + 1); }, 50);
            return "waiting";
        }
        importCss();
        var m = importState(elementId);
        var d = parse(json);
        if (d) {
            m.data = d;
            m.busy = !!d.busy;
            if (!m.busy) {
                m.prog = null;
                m.stopping = false;
            }
            m.msg = null;
            var folders = d.folders || [];
            var keys = folders.map(function (f) { return f.key; });
            m.folder = d.folder && keys.indexOf(d.folder) >= 0 ? d.folder : keys.indexOf(m.folder) >= 0 ? m.folder : (keys[0] || "");
            // a tick stays on a photo only while it is still to import (and none where importing isn't allowed)
            var still = {};
            folders.forEach(function (f) {
                var was = m.picked[f.key] || {}, keep = {};
                (f.photos || []).forEach(function (p) { if (!p.imported && !d.readOnly && was[p.folder]) keep[p.folder] = true; });
                still[f.key] = keep;
            });
            m.picked = still;
        }
        m.stamp = stamp;
        if (dotnetRef) {
            m.ref = dotnetRef;
            pics.ref = dotnetRef;   // the big pictures (GetCloudPictureFromJs)
        }
        listenPics();
        importAttach(host, m.root);
        importRender(m);
        return "ok";
    }

    // The BO, while it looks for folders: one line of text in place of the drawing.
    function importNote(elementId, text, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { importNote(elementId, text, tries + 1); }, 50);
            return "waiting";
        }
        importCss();
        var m = importState(elementId);
        m.data = null;
        m.busy = false;
        m.stopping = false;
        m.prog = null;
        m.msg = null;
        importAttach(host, m.root);
        while (m.root.firstChild) m.root.removeChild(m.root.firstChild);
        m.root.appendChild(el("div", { cls: "tl-i-note", text: text || "" }));
        return "ok";
    }

    // "yes" while this drawing is in the Literal (put back if a redraw of the platform's took it out), else "no".
    function importIsMounted(elementId, stamp) {
        var m = impMounts[elementId], host = document.getElementById(elementId);
        if (!(m && m.stamp === stamp && m.root && host)) return "no";
        if (!host.contains(m.root)) importAttach(host, m.root);
        return host.contains(m.root) ? "yes" : "no";
    }

    // The BO, while it imports: "Importing 2 of 3 · <file>", and how far it has got. The tab can't be changed meanwhile.
    function importProgress(elementId, text, done, total) {
        var m = impMounts[elementId];
        if (!m || !m.data) return "missing";
        m.busy = true;
        m.msg = null;
        m.prog = { text: String(text == null ? "" : text), done: Math.max(0, +done || 0), total: Math.max(1, +total || 1) };
        hidePic();
        importRender(m);
        return "ok";
    }

    // Only our own earlier copies go; whatever Blazor drew in the Literal is never touched.
    function importAttach(host, root) {
        Array.prototype.slice.call(host.children).forEach(function (c) {
            if (c !== root && c.classList && c.classList.contains("tl-imp")) host.removeChild(c);
        });
        if (!host.contains(root)) host.appendChild(root);
    }

    function importFolderOf(m) {
        return ((m.data && m.data.folders) || []).filter(function (f) { return f.key === m.folder; })[0] || null;
    }

    // the ticked photos of a folder that are still to import, in the folder's order
    function importPicks(m, f) {
        if (!f) return [];
        var mine = m.picked[f.key] || {};
        return (f.photos || []).filter(function (p) { return !p.imported && mine[p.folder]; }).map(function (p) { return p.folder; });
    }

    function importClick(m, target) {
        var t = target && target.closest ? target.closest("[data-folder],[data-photo],[data-act]") : null;
        if (!t || !m.root.contains(t) || !m.data) return;
        if (t.hasAttribute("data-folder")) {
            var key = t.getAttribute("data-folder");
            if (m.busy || key === m.folder) return;
            m.folder = key;
            m.msg = null;
            m.focus = null;
            importRender(m);
            if (m.ref) {
                Promise.resolve().then(function () { return m.ref.invokeMethodAsync("ImportFolderFromJs", key); }).catch(function () { });
            }
        } else if (t.hasAttribute("data-photo")) {
            importToggle(m, t.getAttribute("data-photo"));
        } else if (t.getAttribute("data-act") === "all") {
            importAll(m);
        } else if (t.getAttribute("data-act") === "go") {
            importGo(m);
        } else if (t.getAttribute("data-act") === "cancel") {
            importCancel(m);
        }
    }

    function importToggle(m, photo) {
        var f = importFolderOf(m);
        if (!f || m.busy || m.data.readOnly) return;
        var p = (f.photos || []).filter(function (x) { return x.folder === photo; })[0];
        if (!p || p.imported) return;
        var mine = m.picked[f.key] || (m.picked[f.key] = {});
        if (mine[photo]) delete mine[photo];
        else mine[photo] = true;
        m.msg = null;
        m.focus = photo;
        importRender(m);
    }

    function importAll(m) {
        var f = importFolderOf(m);
        if (!f || m.busy || m.data.readOnly) return;
        var mine = m.picked[f.key] || (m.picked[f.key] = {});
        (f.photos || []).forEach(function (p) { if (!p.imported) mine[p.folder] = true; });
        m.msg = null;
        m.focus = null;
        importRender(m);
    }

    function importGo(m) {
        var f = importFolderOf(m), picks = importPicks(m, f);
        if (!f || !picks.length || m.busy || m.data.readOnly || !m.ref) return;
        m.busy = true;
        m.stopping = false;
        m.msg = null;
        m.focus = null;
        m.prog = { text: "Starting the import...", done: 0, total: picks.length };
        hidePic();
        importRender(m);
        Promise.resolve().then(function () {
            return m.ref.invokeMethodAsync("ImportFromJs", f.key, JSON.stringify(picks));
        }).then(function (json) {
            var r = parse(json) || {};
            if (r.ok) return;   // the BO opened the photo, or went back to the list
            m.busy = false;
            m.stopping = false;
            m.prog = null;
            m.msg = { text: r.message || "The import stopped. Press Return, then + New, and try again.", kind: r.kind === "info" ? "info" : "error" };
            importRender(m);
        }, function () {
            m.busy = false;
            m.stopping = false;
            m.prog = null;
            m.msg = { text: "The import could not be started. Press Return, then + New, and try again.", kind: "error" };
            importRender(m);
        });
    }

    // Cancel import: the BO lets the photo on its way finish and starts no other (the user's call, 19 Oct 2026); its
    // answer to ImportFromJs then says how many came in.
    function importCancel(m) {
        if (!m.busy || m.stopping || !m.ref) return;
        m.stopping = true;
        importRender(m);
        Promise.resolve().then(function () { return m.ref.invokeMethodAsync("CancelImportFromJs"); }).catch(function () { });
    }

    function importRender(m) {
        var root = m.root, d = m.data, focus = m.focus;
        while (root.firstChild) root.removeChild(root.firstChild);
        if (!d) return;
        var folders = d.folders || [];
        if (!folders.length) {
            root.appendChild(el("div", { cls: "tl-i-note", text: d.message ||
                (d.useCase ? "No " + d.useCase + " folders in the cloud." : "Nothing in the cloud yet: the cloud job puts each finished batch of photos here.") }));
            return;
        }
        var f = importFolderOf(m);
        root.appendChild(el("div", { cls: "tl-i-main" }, [importFoldersPanel(m, folders), importPhotosPanel(m, f), importSummary(m, f)]));
        if (focus) {
            // the card just ticked, drawn anew: keep the keyboard on it
            Array.prototype.slice.call(root.querySelectorAll(".tl-i-card[data-photo]")).forEach(function (c) {
                if (c.getAttribute("data-photo") === focus) c.focus({ preventScroll: true });
            });
        }
    }

    function importFoldersPanel(m, folders) {
        var list = el("div");
        folders.forEach(function (f) {
            var left = +f.left || 0, total = +f.total || (f.photos || []).length;
            var icon = svgEl("svg", { width: 16, height: 16, viewBox: "0 0 16 16", "aria-hidden": "true" });
            icon.appendChild(svgEl("path", { d: "M1.5 4.2c0-.7.5-1.2 1.2-1.2h3.4l1.4 1.5h5.8c.7 0 1.2.5 1.2 1.2v6.6c0 .7-.5 1.2-1.2 1.2H2.7c-.7 0-1.2-.5-1.2-1.2z",
                                             fill: "none", stroke: "#686272", "stroke-width": 1.3 }));
            var count = el("span", { cls: "tl-i-fcnt" }, [nPlural(total, "photo", "photos") + " · "]);
            count.appendChild(left > 0 ? el("b", { text: left + " new" }) : document.createTextNode("all imported"));
            list.appendChild(el("button", {
                type: "button", cls: "tl-i-folder" + (f.key === m.folder ? " on" : ""), "data-folder": f.key,
                "aria-pressed": f.key === m.folder ? "true" : "false", disabled: m.busy && f.key !== m.folder
            }, [el("span", { cls: "tl-i-fname" }, [icon, (f.useCase || "") + " / " + (f.batch || "")]), count]));
        });
        return el("div", { cls: "tl-i-panel" }, [el("div", { cls: "tl-i-hd", text: "Folders" }), list]);
    }

    function importPhotosPanel(m, f) {
        if (!f) {
            return el("div", { cls: "tl-i-panel" }, [el("div", { cls: "tl-i-hd", text: "Photos" }), el("div", { cls: "tl-i-empty", text: "Pick a folder." })]);
        }
        var photos = f.photos || [];
        var fresh = photos.filter(function (p) { return !p.imported; });
        var hide = el("input", { type: "checkbox", "data-act": "hide" });
        hide.checked = !!m.hide;
        var head = el("div", { cls: "tl-i-hd" }, [
            el("span", { text: (f.useCase || "") + " / " + (f.batch || "") + " · " + nPlural(photos.length, "photo", "photos") }),
            el("span", { cls: "tl-i-tools" }, [
                el("label", null, [hide, " Hide already imported"]),
                el("button", { type: "button", cls: "tl-i-pill", "data-act": "all", disabled: m.busy || !!m.data.readOnly || !fresh.length },
                   ["Select all new (" + fresh.length + ")"])
            ])
        ]);
        var shown = m.hide ? fresh : photos, body;
        if (!shown.length) {
            body = el("div", { cls: "tl-i-empty", text: photos.length ? "Every photo in this folder is already in the Labelling list." : "This folder has no photos." });
        } else {
            body = el("div", { cls: "tl-i-grid" });
            shown.forEach(function (p) { body.appendChild(importCard(m, f, p)); });
        }
        return el("div", { cls: "tl-i-panel" }, [head, body]);
    }

    function importCard(m, f, p) {
        var done = !!p.imported, sel = !done && !!(m.picked[f.key] && m.picked[f.key][p.folder]);
        var locked = done || m.busy || !!m.data.readOnly;
        var id = PIC_ID_RE.test(String(p.id || "")) ? String(p.id) : "";
        var tiles = +p.tiles || 0;
        var mark = svgEl("svg", { width: 12, height: 12, viewBox: "0 0 12 12" });
        mark.appendChild(svgEl("path", { d: "M2 6.3l2.6 2.5L10 3.4", fill: "none", stroke: "#FFFFFF", "stroke-width": 2,
                                         "stroke-linecap": "round", "stroke-linejoin": "round" }));
        return el("div", {
            cls: "tl-i-card" + (done ? " done" : "") + (sel ? " sel" : ""),
            "data-photo": done ? null : p.folder,
            role: "checkbox",
            "aria-checked": done || sel ? "true" : "false",
            "aria-disabled": locked ? "true" : null,
            "aria-label": (p.file || "") + (done ? ", already in the Labelling list" : tiles > 0 ? ", " + nPlural(tiles, "tile", "tiles") : ""),
            tabindex: done ? null : "0"
        }, [
            el("div", { cls: "tl-i-pic" }, [
                el("i", { cls: "tl-th" + (id ? " tl-th-" + id : "") }),   // the thumbnail, and the big picture on hover
                el("span", { cls: "tl-i-tick", "aria-hidden": "true" }, [mark]),
                done ? el("span", { cls: "tl-i-flag", text: "Imported" }) : null
            ]),
            el("div", { cls: "tl-i-cap" }, [
                el("span", { cls: "tl-i-fn", text: p.file || "" }),
                el("span", { cls: "tl-i-meta", text: done ? "Already in labelling" : tiles > 0 ? nPlural(tiles, "tile", "tiles") : "New" })
            ])
        ]);
    }

    function importSummary(m, f) {
        var picks = importPicks(m, f), tiles = 0;
        if (f) (f.photos || []).forEach(function (p) { if (picks.indexOf(p.folder) >= 0) tiles += +p.tiles || 0; });
        // the button: Import n photos, or while an import runs Cancel import (Stopping… once pressed)
        var button = m.busy
            ? el("button", { type: "button", cls: "tl-i-go stop", "data-act": "cancel", disabled: m.stopping || !m.ref },
                 [m.stopping ? "Stopping after this photo…" : "Cancel import"])
            : el("button", { type: "button", cls: "tl-i-go", "data-act": "go", disabled: !picks.length || !!m.data.readOnly },
                 [picks.length ? "Import " + nPlural(picks.length, "photo", "photos") : "Select photos to import"]);
        var act = el("div", { cls: "tl-i-act" }, [button]);
        if (m.prog) {
            var bar = el("i");
            bar.style.width = Math.round(100 * Math.min(m.prog.done, m.prog.total) / m.prog.total) + "%";
            act.appendChild(el("div", { cls: "tl-i-prog" }, [el("span", { text: m.prog.text }), el("div", { cls: "tl-i-bar" }, [bar])]));
        }
        var msg = m.msg || (m.data.message ? { text: m.data.message, kind: "info" } : null);
        if (msg) act.appendChild(el("div", { cls: "tl-i-msg " + msg.kind, role: msg.kind === "error" ? "alert" : "status", text: msg.text }));
        return el("div", { cls: "tl-i-panel tl-i-sum" }, [
            el("div", { cls: "tl-i-hd", text: "Import summary" }),
            el("div", { cls: "tl-i-rows" }, [
                el("div", { cls: "tl-i-row" }, [el("span", { text: "Photos selected" }), el("b", { text: String(picks.length) })]),
                el("div", { cls: "tl-i-row" }, [el("span", { text: "Tiles to label" }), el("b", { text: tiles.toLocaleString("en-US") })])
            ]),
            el("div", { cls: "tl-i-hint", text: "Each photo comes in with its tiles and the AI's boxes, and appears in the Labelling list." }),
            act
        ]);
    }

    // ---- Agent page: Get photos ready (step 3 of the agent plan, the prototype's design, 23 Oct 2026) ----
    // The use case's cloud batches with work left (the BO's GetPhotoBatches): the batches on the left, the open batch's
    // steps and its photo cards in the middle, its summary and the next button on the right. The BO starts the runs (an
    // order and the doorbell), saves the check and draws the tab again while a run waits or goes; this run's ticks and
    // the With AI boxes | No AI boxes choice live here until a button is pressed. Thumbnails and the big picture on hover
    // are the Import tab's (pictures section): each card's <i class="tl-th tl-th-<id>">.
    var PHOTOS_CSS_ID = "trn-label-photos-v1";
    var PHOTOS_CSS = [
        ".tl-ph .tl-i-main{grid-template-columns:230px minmax(0,1fr) 290px}",
        // room under the tab, so MecWise's round chat button (bottom left of the window) never sits on a photo or a button
        ".tl-imp.tl-ph{padding-bottom:72px}",
        ".tl-p-chip{display:inline-block;font-size:10.5px;font-weight:600;border-radius:10px;padding:1px 7px;margin-left:4px;background:#EEE9F4;color:#4B3A66}",
        ".tl-p-chip.tl-p-up{background:#EEF2F6;color:#41506A}",
        ".tl-p-chip.tl-p-run{background:#FFF4D6;color:#7A5300}",
        ".tl-p-chip.tl-p-chk{background:#FDEBEA;color:#8C1D18}",
        ".tl-p-chip.tl-p-ok{background:#E3F4E8;color:#1E6B36}",
        ".tl-p-steps{display:flex;align-items:center;gap:6px;padding:10px 12px 2px;flex-wrap:wrap}",
        ".tl-p-step{display:flex;align-items:center;gap:6px;font-size:12px;color:#8E879A}",
        ".tl-p-step i{width:14px;height:14px;border-radius:50%;border:2px solid #C9C2D4;display:inline-block;box-sizing:border-box}",
        ".tl-p-step.tl-p-done{color:#4B3A66}",
        ".tl-p-step.tl-p-done i{background:#6A3EA1;border-color:#6A3EA1}",
        ".tl-p-step.tl-p-now{color:#24212B;font-weight:600}",
        ".tl-p-step.tl-p-now i{border-color:#6A3EA1;box-shadow:0 0 0 3px #E8DEF3}",
        ".tl-p-step+.tl-p-step::before{content:'';width:16px;height:2px;background:#DED8E7}",
        ".tl-p-info{margin:10px 12px 0;font-size:12.5px;border-radius:4px;padding:8px 10px;background:#F6F3FA;border:1px solid #DED8E7}",
        ".tl-p-info.tl-p-good{background:#EEF8F1;border-color:#BFE3CB}",
        ".tl-p-info.tl-p-bad{background:#FBEAE8;border-color:#F0C4BF;color:#8C1D18}",
        ".tl-p-sec{display:flex;align-items:center;gap:8px;flex-wrap:wrap;padding:12px 12px 0;font-size:12.5px;font-weight:600}",
        ".tl-p-sec .tl-p-sub{font-weight:400;color:#686272}",
        ".tl-p-prog{padding:10px 12px 0;font-size:12.5px;display:grid;gap:6px}",
        ".tl-i-card.tl-p-out i.tl-th{filter:grayscale(1);opacity:.5}",
        ".tl-i-card.tl-p-out .tl-i-fn{color:#686272}",
        ".tl-p-badge{position:absolute;bottom:7px;left:7px;font-size:10.5px;font-weight:600;border-radius:3px;padding:1px 6px;pointer-events:none;background:#fff;color:#686272}",
        ".tl-p-badge.tl-p-drop{color:#8C1D18}",
        ".tl-p-badge.tl-p-keep{color:#1E6B36}",
        ".tl-p-badge.tl-p-lab{color:#4B3A66}",
        '.tl-p-act{font:500 11.5px Roboto,"Segoe UI",Arial,sans-serif;color:#6A3EA1;background:none;border:0;padding:2px 0 0;cursor:pointer;text-align:left;justify-self:start}',
        ".tl-p-act:hover{text-decoration:underline}",
        ".tl-p-act:disabled{color:#8E879A;cursor:default;text-decoration:none}",
        ".tl-p-note{font-size:11px;color:#686272;overflow-wrap:anywhere;line-height:1.3}",
        ".tl-p-seg{display:grid;grid-template-columns:1fr 1fr;border:1px solid #DED8E7;border-radius:4px;overflow:hidden}",
        '.tl-p-seg button{font:500 12px Roboto,"Segoe UI",Arial,sans-serif;padding:7px 6px;border:0;background:#fff;color:#24212B;cursor:pointer}',
        ".tl-p-seg button+button{border-left:1px solid #DED8E7}",
        ".tl-p-seg button.tl-p-on{background:#6A3EA1;color:#fff}",
        ".tl-p-seg button:disabled{cursor:default;opacity:.6}",
        ".tl-p-est{font-size:11.5px;color:#686272;margin-top:-4px}",
        ".tl-p-ask{font-size:12.5px;border:1px solid #CDB8E6;background:#F6F3FA;border-radius:4px;padding:10px;display:grid;gap:8px}",
        ".tl-p-two{display:grid;grid-template-columns:1fr 1fr;gap:8px}",
        '.tl-p-ghost{width:100%;font:500 13px Roboto,"Segoe UI",Arial,sans-serif;color:#6A3EA1;background:#fff;border:1px solid #CDB8E6;border-radius:4px;padding:9px 12px;cursor:pointer}',
        ".tl-p-ghost:disabled{color:#8E879A;border-color:#DED8E7;cursor:default}",
        '.tl-p-link{font:500 12px Roboto,"Segoe UI",Arial,sans-serif;color:#6A3EA1;background:none;border:0;padding:0;cursor:pointer}',
        ".tl-p-link:hover{text-decoration:underline}",
        ".tl-p-set{padding:0 12px 8px;font-size:11.5px;color:#686272}",
        ".tl-p-card .tl-i-cap{gap:2px}",
        ".tl-p-act:focus-visible,.tl-p-seg button:focus-visible,.tl-p-ghost:focus-visible,.tl-p-link:focus-visible{outline:2px solid #6A3EA1;outline-offset:2px}"
    ].join("\n");
    var STAGE_CHIP = { uploaded: ["Uploaded", "tl-p-up"], filtering: ["Filtering", "tl-p-run"], check: ["To check", "tl-p-chk"], labelling: ["Labelling", "tl-p-run"], ready: ["Part labelled", "tl-p-ok"] };
    var phMounts = {};    // elementId -> {stamp, root, data, batch, picks {batch: {file: true}}, seeded {batch: true}, choice, ask, busy, msg, ref,
                          //               asked {order file: photos sent}}

    function photosCss() {
        importCss();      // the panels, cards and summary are the Import tab's
        if (!document.getElementById(PHOTOS_CSS_ID)) document.head.appendChild(el("style", { id: PHOTOS_CSS_ID, text: PHOTOS_CSS }));
    }

    function photosState(elementId) {
        var m = phMounts[elementId];
        if (!m) {
            m = phMounts[elementId] = { stamp: "", root: null, data: null, useCase: null, batch: "", picks: {}, seeded: {}, choice: "",
                                        ask: null, busy: false, msg: null, ref: null, asked: {} };
            m.root = el("div", { cls: "tl-imp tl-ph" });
            m.root.addEventListener("click", function (ev) { photosClick(m, ev.target); });
            m.root.addEventListener("keydown", function (ev) {
                if (ev.key !== "Enter" && ev.key !== " ") return;
                var card = ev.target && ev.target.closest ? ev.target.closest(".tl-i-card[data-pick]") : null;
                if (card && m.root.contains(card) && ev.target === card) {
                    ev.preventDefault();
                    photosTogglePick(m, card.getAttribute("data-pick"));
                }
            });
        }
        return m;
    }

    // The BO: draw (or redraw with fresh data) into LIT_PHOTOS. "ok" once drawn; "waiting" while the Literal isn't there.
    function photosMount(elementId, stamp, json, dotnetRef, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { photosMount(elementId, stamp, json, dotnetRef, tries + 1); }, 50);
            return "waiting";
        }
        photosCss();
        var m = photosState(elementId);
        var d = parse(json);
        if (d) {
            if (d.useCase !== m.useCase) {
                // another use case: its own batches, ticks and default choice (batch names can be the same)
                m.useCase = d.useCase;
                m.batch = "";
                m.picks = {};
                m.seeded = {};
                m.choice = "";
                m.msg = null;
            }
            m.data = d;
            m.busy = false;
            m.ask = null;
            var batches = d.batches || [];
            var names = batches.map(function (b) { return b.batch; });
            m.batch = names.indexOf(m.batch) >= 0 ? m.batch : d.batch && names.indexOf(d.batch) >= 0 ? d.batch : (names[0] || "");
            if (m.choice !== "gpt" && m.choice !== "none") m.choice = d.gptBoxes === false ? "none" : "gpt";
            // a tick stays on a photo only while it is still to label; a batch that can be labelled starts with its share
            var picks = {};
            batches.forEach(function (b) {
                var open = photosOpen(b), was = m.picks[b.batch] || {}, keep = {};
                open.forEach(function (f) { if (was[f]) keep[f] = true; });
                if (!m.seeded[b.batch] && photosCanLabel(d, b)) {
                    photosSpread(open, photosLimit(m, d)).forEach(function (f) { keep[f] = true; });
                    m.seeded[b.batch] = true;
                }
                picks[b.batch] = keep;
            });
            m.picks = picks;
        }
        m.stamp = stamp;
        if (dotnetRef) m.ref = dotnetRef;
        listenPics();
        photosAttach(host, m.root);
        photosRender(m);
        return "ok";
    }

    function photosNote(elementId, text, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { photosNote(elementId, text, tries + 1); }, 50);
            return "waiting";
        }
        photosCss();
        var m = photosState(elementId);
        m.data = null;
        m.busy = false;
        m.ask = null;
        m.msg = null;
        photosAttach(host, m.root);
        while (m.root.firstChild) m.root.removeChild(m.root.firstChild);
        m.root.appendChild(el("div", { cls: "tl-i-note", text: text || "" }));
        return "ok";
    }

    function photosIsMounted(elementId, stamp) {
        var m = phMounts[elementId], host = document.getElementById(elementId);
        if (!(m && m.stamp === stamp && m.root && host)) return "no";
        if (!host.contains(m.root)) photosAttach(host, m.root);
        return host.contains(m.root) ? "yes" : "no";
    }

    function photosAttach(host, root) {
        Array.prototype.slice.call(host.children).forEach(function (c) {
            if (c !== root && c.classList && c.classList.contains("tl-ph")) host.removeChild(c);
        });
        if (!host.contains(root)) host.appendChild(root);
    }

    function photosBatchOf(m) {
        return ((m.data && m.data.batches) || []).filter(function (b) { return b.batch === m.batch; })[0] || null;
    }

    function photosPerRun(d) { return Math.max(1, Math.min(+d.photosPerRun || 20, +d.maxPerRun || 100)); }
    // How many photos this run may take (26 Oct 2026): the row's photos per run with GPT's boxes, which cost money;
    // without them a run is free, so it takes every photo (up to the most one run can do, maxPerRun).
    function photosLimit(m, d) { return m.choice === "none" ? Math.max(1, +d.maxPerRun || 100) : photosPerRun(d); }

    // the batch's photos still to label, in its order
    function photosOpen(b) {
        return (b.items || []).filter(function (i) { return i.toLabel && !i.labelled; }).map(function (i) { return i.file; });
    }

    // Label is the next step: filtered (or no filter), with photos left, and no run waiting or going
    function photosCanLabel(d, b) {
        var busy = b.run && (b.run.state === "waiting" || b.run.state === "running");
        return !busy && (b.stage === "check" || b.stage === "ready" || (b.stage === "uploaded" && !d.filterOn)) && photosOpen(b).length > 0;
    }

    // k of the files, spread evenly across them (the prototype's pick: round(i * (n - 1) / (k - 1)))
    function photosSpread(files, k) {
        var n = files.length;
        if (k >= n) return files.slice();
        if (k <= 1) return n ? [files[Math.floor((n - 1) / 2)]] : [];
        var out = [];
        for (var i = 0; i < k; i++) {
            var f = files[Math.round(i * (n - 1) / (k - 1))];
            if (out.indexOf(f) < 0) out.push(f);
        }
        return out;
    }

    function photosPicked(m, b) {
        var mine = (b && m.picks[b.batch]) || {};
        return photosOpen(b || {}).filter(function (f) { return mine[f]; });
    }

    function money(x) { return "$" + (Math.round((+x || 0) * 100) / 100).toFixed(2); }
    function minutesText(min) { return min < 1.5 ? "about a minute" : "about " + Math.round(min) + " minutes"; }

    function photosClick(m, target) {
        var t = target && target.closest ? target.closest("[data-batch],[data-putback],[data-takeout],[data-pick],[data-act],[data-choice]") : null;
        if (!t || !m.root.contains(t) || !m.data) return;
        var b = photosBatchOf(m);
        if (t.hasAttribute("data-batch")) {
            var name = t.getAttribute("data-batch");
            if (name === m.batch) return;
            m.batch = name;
            m.ask = null;
            m.msg = null;
            photosRender(m);
            if (m.ref) Promise.resolve().then(function () { return m.ref.invokeMethodAsync("PhotosBatchFromJs", name); }).catch(function () { });
        } else if (t.hasAttribute("data-putback")) {
            photosCheck(m, b, t.getAttribute("data-putback"), "putBack");
        } else if (t.hasAttribute("data-takeout")) {
            photosCheck(m, b, t.getAttribute("data-takeout"), "takenOut");
        } else if (t.hasAttribute("data-pick")) {
            photosTogglePick(m, t.getAttribute("data-pick"));
        } else if (t.hasAttribute("data-choice")) {
            if (m.busy) return;
            var was = m.choice;
            m.choice = t.getAttribute("data-choice") === "none" ? "none" : "gpt";
            // the run's share again for the new choice: the row's photos per run with GPT's boxes, every photo without
            if (b && m.choice !== was && photosCanLabel(m.data, b)) {
                var fresh = {};
                photosSpread(photosOpen(b), photosLimit(m, m.data)).forEach(function (f) { fresh[f] = true; });
                m.picks[b.batch] = fresh;
                m.msg = null;
            }
            photosRender(m);
        } else {
            var act = t.getAttribute("data-act");
            if (act === "pickagain" && b && !m.busy) {
                var keep = {};
                photosSpread(photosOpen(b), photosLimit(m, m.data)).forEach(function (f) { keep[f] = true; });
                m.picks[b.batch] = keep;
                m.msg = null;
                photosRender(m);
            } else if ((act === "filter" || act === "label") && !m.busy) {
                m.ask = { step: act };
                m.msg = null;
                photosRender(m);
            } else if (act === "wake" && b && b.run && !m.busy) {
                photosRun(m, b, b.run.step, [], m.choice);   // the server rings again for the order that waits
            } else if (act === "yes" && m.ask && b && !m.busy) {
                photosRun(m, b, m.ask.step, m.ask.step === "label" ? photosPicked(m, b) : [], m.choice);
            } else if (act === "no") {
                m.ask = null;
                photosRender(m);
            } else if (act === "open" && b && m.ref) {
                Promise.resolve().then(function () { return m.ref.invokeMethodAsync("PhotosOpenImportFromJs", b.batch); }).catch(function () { });
            } else if (act === "refresh" && m.ref && !m.busy) {
                m.busy = true;
                photosRender(m);
                Promise.resolve().then(function () { return m.ref.invokeMethodAsync("PhotosRefreshFromJs"); })
                    .catch(function () { m.busy = false; photosRender(m); });
            }
        }
    }

    function photosTogglePick(m, file) {
        var b = photosBatchOf(m);
        if (!b || m.busy || m.data.readOnly || !photosCanLabel(m.data, b) || photosOpen(b).indexOf(file) < 0) return;
        var mine = m.picks[b.batch] || (m.picks[b.batch] = {});
        if (mine[file]) delete mine[file];
        else {
            var per = photosLimit(m, m.data);
            if (photosPicked(m, b).length >= per) {
                m.msg = { text: "At most " + nPlural(per, "photo", "photos") + " a run" + (m.choice === "none" ? "" : " (⚙ AI settings, Labelling tab)") + ". Untick one first.", kind: "info" };
                photosRender(m);
                return;
            }
            mine[file] = true;
        }
        m.msg = null;
        m.ask = null;
        photosRender(m);
    }

    // Put back / Take out (and their Undo): the whole new check goes to the BO, which draws the tab again.
    function photosCheck(m, b, file, which) {
        if (!b || m.busy || m.data.readOnly || !m.ref) return;
        var putBack = [], takenOut = [];
        (b.items || []).forEach(function (i) {
            if (i.putBack) putBack.push(i.file);
            if (i.takenOut) takenOut.push(i.file);
        });
        var list = which === "putBack" ? putBack : takenOut, at = list.indexOf(file);
        if (at >= 0) list.splice(at, 1);
        else list.push(file);
        m.busy = true;
        m.ask = null;
        m.msg = null;
        photosRender(m);
        Promise.resolve().then(function () {
            return m.ref.invokeMethodAsync("PhotosCheckFromJs", b.batch, JSON.stringify(putBack), JSON.stringify(takenOut));
        }).then(function (json) {
            var r = parse(json) || {};
            if (r.ok) return;     // the BO draws the tab again with what the cloud now holds
            m.busy = false;
            m.msg = { text: r.message || "The check could not be saved. Try again.", kind: "error" };
            photosRender(m);
        }, function () {
            m.busy = false;
            m.msg = { text: "The check could not be saved. Try again.", kind: "error" };
            photosRender(m);
        });
    }

    function photosRun(m, b, step, files, choice) {
        if (!m.ref) return;
        m.busy = true;
        m.ask = null;
        m.msg = null;
        photosRender(m);
        Promise.resolve().then(function () {
            return m.ref.invokeMethodAsync("PhotosRunFromJs", b.batch, step, JSON.stringify(files || []), choice === "none" ? "none" : "gpt");
        }).then(function (json) {
            var r = parse(json) || {};
            m.busy = false;
            // how many photos this label run has: the cloud only says so once its first photo is done
            if (r.ok && step === "label" && r.order && files && files.length) m.asked[String(r.order).split("/").pop()] = files.length;
            m.msg = { text: r.message || (r.ok ? "Started." : "The run could not be started. Try again."), kind: r.ok ? "info" : "error" };
            photosRender(m);
        }, function () {
            m.busy = false;
            m.msg = { text: "The run could not be started. Try again in a moment.", kind: "error" };
            photosRender(m);
        });
    }

    function photosRender(m) {
        var root = m.root, d = m.data;
        while (root.firstChild) root.removeChild(root.firstChild);
        if (!d) return;
        var batches = d.batches || [];
        if (!d.ok || !batches.length) {
            var text = !d.ok ? (d.message || "The cloud batches could not be read.")
                : "Nothing to get ready for " + (d.useCase || "this use case") + ". A batch shows up here once its photos are uploaded to raw/" +
                  (d.folder || d.useCase || "<use case>") + "/<batch>/ in the cloud.";
            root.appendChild(el("div", { cls: "tl-i-note" }, [text + " ", el("button", { type: "button", cls: "tl-p-link", "data-act": "refresh", disabled: m.busy }, ["Look again"])]));
            return;
        }
        var b = photosBatchOf(m);
        root.appendChild(el("div", { cls: "tl-i-main" }, [photosBatchesPanel(m, batches), photosMiddle(m, b), photosSummary(m, b)]));
    }

    function photosBatchesPanel(m, batches) {
        var list = el("div");
        batches.forEach(function (b) {
            var chip = STAGE_CHIP[b.stage] || ["", ""];
            var label = b.stage === "ready" ? b.labelled + " labelled" : chip[0];
            list.appendChild(el("button", {
                type: "button", cls: "tl-i-folder" + (b.batch === m.batch ? " on" : ""), "data-batch": b.batch,
                "aria-pressed": b.batch === m.batch ? "true" : "false"
            }, [el("span", { cls: "tl-i-fname", text: (m.data.useCase || "") + " / " + b.batch }),
                el("span", { cls: "tl-i-fcnt" }, [nPlural(b.photos, "photo", "photos"), el("span", { cls: "tl-p-chip " + chip[1], text: label })])]));
        });
        return el("div", { cls: "tl-i-panel" }, [el("div", { cls: "tl-i-hd", text: "Batches" }), list]);
    }

    // last: the last step's name - "Label" with GPT's boxes, "Send to Labelling" without (nothing is labelled then)
    function photosSteps(d, b, last) {
        var steps = d.filterOn ? ["Uploaded", "Filter", "Your check", last || "Label"] : ["Uploaded", last || "Label"];
        var now = d.filterOn ? { uploaded: 1, filtering: 1, check: 2, labelling: 3, ready: 3 }[b.stage] : { uploaded: 1, labelling: 1, ready: 1 }[b.stage];
        return el("div", { cls: "tl-p-steps" }, steps.map(function (s, i) {
            return el("div", { cls: "tl-p-step" + (i < now ? " tl-p-done" : i === now ? " tl-p-now" : "") }, [el("i"), el("span", { text: (i + 1) + ". " + s })]);
        }));
    }

    function photosMiddle(m, b) {
        var d = m.data;
        if (!b) return el("div", { cls: "tl-i-panel" }, [el("div", { cls: "tl-i-hd", text: "Photos" }), el("div", { cls: "tl-i-empty", text: "Pick a batch." })]);
        var head = el("div", { cls: "tl-i-hd" }, [
            el("span", { text: (d.useCase || "") + " / " + b.batch + " · " + nPlural(b.photos, "photo", "photos") }),
            el("span", { cls: "tl-i-tools" }, [el("button", { type: "button", cls: "tl-p-link", "data-act": "refresh", disabled: m.busy }, ["Look again"])])
        ]);
        var gpt = m.choice !== "none", verb = gpt ? "labelled" : "sent to Labelling";
        var body = [head, photosSteps(d, b, gpt ? "Label" : "Send to Labelling")];
        var run = b.run, going = run && (run.state === "waiting" || run.state === "running");
        var items = b.items || [];
        if (going) {
            // the cloud says how many photos a run has once the first is done; until then, the whole batch for a filter
            // run, the ticked count this window sent for a label run, or no count at all (never the other photos left)
            var total = +run.total || (run.step === "filter" ? +b.photos : +m.asked[run.order]) || 0;
            var nth = total ? Math.min((+run.done || 0) + 1, total) : 1;
            var text = run.state === "waiting"
                ? (run.late ? "The cloud hasn't started the " + run.step + " run yet." : "Waiting for the cloud to start the " + run.step + " run (within about a minute)...")
                : run.step === "filter" ? "GPT is checking photo " + nth + (total ? " of " + total : "")
                : (total ? "Labelling photo " + nth + " of " + total : "Labelling the first photo") + (run.cost > 0 ? " · " + money(run.cost) + " so far" : "");
            var bar = el("i");
            bar.style.width = (total ? Math.round(100 * Math.min(+run.done || 0, total) / total) : 0) + "%";
            body.push(el("div", { cls: "tl-p-prog" }, [el("span", { text: text }), el("div", { cls: "tl-i-bar" }, [bar])]));
            body.push(photosGrid(m, b, items, "progress"));
        } else if (b.stage === "uploaded" && d.filterOn) {
            body.push(el("div", { cls: "tl-p-info", text: "In the cloud: " + nPlural(b.photos, "photo", "photos") + ". GPT hasn't looked at them yet. Next: Filter sorts out the photos that aren't usable." }));
            body.push(photosGrid(m, b, items, "plain"));
        } else {
            if (run && run.state === "failed") body.push(el("div", { cls: "tl-p-info tl-p-bad", role: "alert", text: run.message || "The last run stopped." }));
            if (b.labelled > 0) {
                body.push(el("div", { cls: "tl-p-info tl-p-good", text: nPlural(b.labelled, "photo is", "photos are") + " labelled and waiting in Import from the cloud (+ New)." +
                    (b.left > 0 ? " " + nPlural(b.left, "photo is", "photos are") + " still to label: tick the next run's." : "") }));
            } else if (d.filterOn) {
                body.push(el("div", { cls: "tl-p-info" }, [el("b", { text: "Check the photos GPT left out first. " }),
                    "Put back any you want labelled, and take out any bad one it kept. The ticked photos are " + verb + " in this run."]));
            } else {
                body.push(el("div", { cls: "tl-p-info", text: (d.useCase || "This use case") + " has the photo filter off: every photo goes to labelling. The ticked photos are " + verb + " in this run." }));
            }
            var per = photosLimit(m, d), picked = photosPicked(m, b).length, open = photosOpen(b).length;
            if (d.filterOn) {
                // left out and not put back; a photo put back moves to the list to label (with its Undo)
                var out = items.filter(function (i) { return i.gpt === "dropped" && !i.putBack && !i.labelled; });
                body.push(el("div", { cls: "tl-p-sec" }, ["Left out by GPT", el("span", { cls: "tl-p-chip tl-p-chk", text: String(out.length) }),
                    el("span", { cls: "tl-p-sub", text: "· put back a photo to label it after all" })]));
                body.push(out.length ? photosGrid(m, b, out, "dropped") : el("div", { cls: "tl-i-empty", text: "Nothing left out." }));
            }
            // to label (and the ones taken out, greyed, with their Undo)
            var todo = items.filter(function (i) { return !i.labelled && (i.toLabel || i.takenOut); });
            body.push(el("div", { cls: "tl-p-sec" }, [d.filterOn ? (gpt ? "To label" : "To send") : "Photos", el("span", { cls: "tl-p-chip tl-p-ok", text: String(open) }),
                el("span", { cls: "tl-p-sub", text: gpt ? "· ticked = labelled in this run: " + picked + ", at most " + per + ", spread across the batch"
                                                        : "· ticked = sent in this run: " + picked + (open > per ? ", at most " + per : ", all at once") + " (no AI boxes, so no cost)" }),
                el("button", { type: "button", cls: "tl-i-pill", "data-act": "pickagain", disabled: m.busy || !!d.readOnly || !open }, ["Pick again"])]));
            body.push(todo.length ? photosGrid(m, b, todo, "pick") : el("div", { cls: "tl-i-empty", text: "No photos left to label." }));
            var done = items.filter(function (i) { return i.labelled; });
            if (done.length) {
                body.push(el("div", { cls: "tl-p-sec" }, ["Labelled", el("span", { cls: "tl-p-chip", text: String(done.length) })]));
                body.push(photosGrid(m, b, done, "plain"));
            }
        }
        return el("div", { cls: "tl-i-panel" }, body);
    }

    function photosGrid(m, b, items, mode) {
        var grid = el("div", { cls: "tl-i-grid" });
        items.forEach(function (it) { grid.appendChild(photosCard(m, b, it, mode)); });
        return grid;
    }

    // One photo: its thumbnail (big on hover), a badge, and in Your check its Put back / Take out.
    function photosCard(m, b, it, mode) {
        var d = m.data, locked = m.busy || !!d.readOnly;
        var id = PIC_ID_RE.test(String(it.id || "")) ? String(it.id) : "";
        var pickable = mode === "pick" && it.toLabel && !it.labelled && photosCanLabel(d, b);
        var sel = pickable && !!(m.picks[b.batch] || {})[it.file];
        var badge = it.labelled ? ["Labelled", "tl-p-lab"] : it.takenOut ? ["Taken out", "tl-p-drop"] : it.putBack ? ["Put back", "tl-p-keep"]
            : it.gpt === "dropped" ? ["Left out", "tl-p-drop"] : it.gpt === "kept" ? ["Kept", "tl-p-keep"] : it.gpt === "checking" ? ["Checking…", ""] : null;
        var mark = svgEl("svg", { width: 12, height: 12, viewBox: "0 0 12 12" });
        mark.appendChild(svgEl("path", { d: "M2 6.3l2.6 2.5L10 3.4", fill: "none", stroke: "#FFFFFF", "stroke-width": 2, "stroke-linecap": "round", "stroke-linejoin": "round" }));
        var cap = [el("span", { cls: "tl-i-fn", text: it.file || "" })];
        if (it.note && (mode === "dropped" || it.gpt === "dropped")) cap.push(el("span", { cls: "tl-p-note", text: it.note }));
        if (mode === "dropped" && !it.labelled) {
            cap.push(el("button", { type: "button", cls: "tl-p-act", "data-putback": it.file, disabled: locked }, ["Put back"]));
        } else if (mode === "pick" && it.putBack && !it.labelled) {
            cap.push(el("button", { type: "button", cls: "tl-p-act", "data-putback": it.file, disabled: locked }, ["Undo put back"]));
        } else if (mode === "pick" && d.filterOn && !it.labelled) {
            cap.push(el("button", { type: "button", cls: "tl-p-act", "data-takeout": it.file, disabled: locked }, [it.takenOut ? "Undo take out" : "Take out"]));
        }
        var out = it.takenOut || mode === "dropped";
        return el("div", {
            cls: "tl-i-card tl-p-card" + (sel ? " sel" : "") + (out ? " tl-p-out" : ""),
            "data-pick": pickable ? it.file : null,
            role: pickable ? "checkbox" : null,
            "aria-checked": pickable ? (sel ? "true" : "false") : null,
            "aria-disabled": pickable && locked ? "true" : null,
            "aria-label": (it.file || "") + (badge ? ", " + badge[0] : ""),
            tabindex: pickable ? "0" : null
        }, [
            el("div", { cls: "tl-i-pic" }, [
                el("i", { cls: "tl-th" + (id ? " tl-th-" + id : "") }),
                pickable ? el("span", { cls: "tl-i-tick", "aria-hidden": "true" }, [mark]) : null,
                badge ? el("span", { cls: "tl-p-badge " + badge[1], text: badge[0] }) : null
            ]),
            el("div", { cls: "tl-i-cap" }, cap)
        ]);
    }

    function photosSummary(m, b) {
        var d = m.data, est = d.estimate || {};
        var rows = el("div", { cls: "tl-i-rows" });
        function row(label, value) { rows.appendChild(el("div", { cls: "tl-i-row" }, [el("span", { text: label }), el("b", { text: String(value) })])); }
        var act = el("div", { cls: "tl-i-act" });
        if (b) {
            var filtered = !!b.filtered;
            row("Photos uploaded", b.photos);
            if (d.filterOn) {
                row("Kept by GPT", filtered ? b.kept : "–");
                row("Left out by GPT", filtered ? b.dropped : "–");
                row("Your changes", filtered ? (b.putBack || 0) + (b.takenOut || 0) : "–");
            }
            row("Labelled", (b.labelled || 0) + " of " + (b.toLabel || (filtered || !d.filterOn ? 0 : "–")));
            row("Spent so far", money(b.spent));

            var run = b.run, going = run && (run.state === "waiting" || run.state === "running");
            var locked = m.busy || !!d.readOnly;
            if (m.ask) {
                act.appendChild(photosAsk(m, b));
            } else if (going) {
                act.appendChild(el("button", { type: "button", cls: "tl-i-go", disabled: true }, [run.step === "filter" ? "Filtering…" : "Labelling…"]));
                if (run.state === "waiting" && run.late) {
                    act.appendChild(el("button", { type: "button", cls: "tl-p-ghost", "data-act": "wake", disabled: locked }, ["Wake the cloud again"]));
                }
            } else if (b.stage === "uploaded" && d.filterOn) {
                act.appendChild(el("button", { type: "button", cls: "tl-i-go", "data-act": "filter", disabled: locked }, ["Filter " + nPlural(b.photos, "photo", "photos")]));
                act.appendChild(el("div", { cls: "tl-p-est", text: "About " + money(b.photos * (+est.filterPerPhoto || 0.002)) + " · " +
                    minutesText(b.photos * (+est.filterSeconds || 3) / 60 / 4 + 1) }));
            } else if (photosCanLabel(d, b)) {
                var n = photosPicked(m, b).length, all = photosOpen(b).length, gpt = m.choice !== "none";
                act.appendChild(el("div", { cls: "tl-p-seg", role: "group", "aria-label": "Boxes for this run" }, [
                    el("button", { type: "button", cls: gpt ? "tl-p-on" : "", "data-choice": "gpt", "aria-pressed": gpt ? "true" : "false", disabled: locked }, ["With AI boxes"]),
                    el("button", { type: "button", cls: gpt ? "" : "tl-p-on", "data-choice": "none", "aria-pressed": gpt ? "false" : "true", disabled: locked }, ["No AI boxes"])
                ]));
                act.appendChild(el("button", { type: "button", cls: "tl-i-go", "data-act": "label", disabled: locked || !n }, [gpt
                    ? (!n ? "Tick photos to label" : n < all ? "Label " + n + " of " + all + " photos" : "Label " + nPlural(n, "photo", "photos"))
                    : (!n ? "Tick photos to send" : n < all ? "Send " + n + " of " + all + " photos to Labelling" : "Send " + nPlural(n, "photo", "photos") + " to Labelling")]));
                if (n) {
                    act.appendChild(el("div", { cls: "tl-p-est", text: (gpt ? "About " + money(n * (+est.labelPerPhoto || 0.25)) : "No AI cost") + " · " +
                        minutesText(n * (gpt ? (+est.labelMinutes || 1) : (+est.tilesMinutes || 0.2)) + 1) + (n < all ? " · the other " + (all - n) + " wait for the next run" : "") }));
                }
            }
            if (b.labelled > 0) {
                act.appendChild(el("button", { type: "button", cls: "tl-p-ghost", "data-act": "open", disabled: m.busy }, ["Open Import from the cloud"]));
            }
        }
        var msg = m.msg;
        if (msg) act.appendChild(el("div", { cls: "tl-i-msg " + msg.kind, role: msg.kind === "error" ? "alert" : "status", text: msg.text }));
        if (d.readOnly) act.appendChild(el("div", { cls: "tl-i-msg info", text: "You can see the batches, but starting a run needs the right to add photos here." }));
        return el("div", { cls: "tl-i-panel tl-i-sum" }, [
            el("div", { cls: "tl-i-hd", text: "Batch summary" }),
            rows,
            el("div", { cls: "tl-p-set", text: "Filter " + (d.filterOn ? "on" : "off") +
                (d.gptBoxes === false ? " · AI boxes off · all photos in one run" : " · AI boxes on · " + photosPerRun(d) + " photos a run") +
                (d.cut === "whole" ? " · whole photos" : " · cut into tiles") + " (⚙ AI settings)" }),
            act,
            el("div", { cls: "tl-i-hint", text: "A run starts in the cloud within about 30 seconds and works on this batch only. Labelled photos show up in Import from the cloud, on + New." })
        ]);
    }

    // Who draws a run's first boxes, from GetPhotoBatches' ais - the use case's AI settings (the 3-AI build, 16 Nov 2026):
    // "GPT draws", "GPT, Gemini 4 Argon and Qwen 3.8 Flash draw". An older server sends none: GPT, as before.
    function photosWho(d) {
        var names = (Array.isArray(d.ais) ? d.ais : []).map(function (x) { return trim(x); }).filter(function (x) { return x; });
        if (!names.length) names = ["GPT"];
        return listText(names) + (names.length === 1 ? " draws" : " draw");
    }

    // The confirm box: what the run does, what it costs, Start / Cancel.
    function photosAsk(m, b) {
        var d = m.data, est = d.estimate || {}, text, yes;
        if (m.ask.step === "filter") {
            text = "Filter " + nPlural(b.photos, "photo", "photos") + "? GPT checks each one against your filter question. About " +
                   money(b.photos * (+est.filterPerPhoto || 0.002)) + ", " + minutesText(b.photos * (+est.filterSeconds || 3) / 60 / 4 + 1) + ".";
            yes = "Start filter";
        } else {
            var n = photosPicked(m, b).length, rest = photosOpen(b).length - n, gpt = m.choice !== "none";
            var cut = d.cut === "whole" ? "Each stays whole" : "Each is cut into tiles";
            text = (gpt
                ? "Label " + nPlural(n, "photo", "photos") + "? " + cut + " and " + photosWho(d) + " first boxes. About " + money(n * (+est.labelPerPhoto || 0.25)) + ", " + minutesText(n * (+est.labelMinutes || 1) + 1) + "."
                : "Send " + nPlural(n, "photo", "photos") + " to Labelling? " + cut + ", with no AI boxes: people draw every box. No AI cost, " + minutesText(n * (+est.tilesMinutes || 0.2) + 1) + ".") +
                (rest > 0 ? " The other " + rest + " wait for the next run." : "");
            yes = gpt ? "Start labelling" : "Send to Labelling";
        }
        return el("div", { cls: "tl-p-ask", role: "alertdialog", "aria-label": yes }, [
            el("span", { text: text }),
            el("div", { cls: "tl-p-two" }, [
                el("button", { type: "button", cls: "tl-i-go", "data-act": "yes", disabled: m.busy }, [yes]),
                el("button", { type: "button", cls: "tl-p-ghost", "data-act": "no", disabled: m.busy }, ["Cancel"])
            ])
        ]);
    }

    window.trnLabel = {
        loaded: true, mount: mount, isMounted: isMounted, saveAll: saveAll,
        importThumbs: importThumbs, importClear: importClear,
        runsMount: runsMount, runsNote: runsNote, runsIsMounted: runsIsMounted, trainPlan: trainPlan,
        importMount: importMount, importNote: importNote, importIsMounted: importIsMounted, importProgress: importProgress,
        photosMount: photosMount, photosNote: photosNote, photosIsMounted: photosIsMounted
    };
    try { exportLook(); } catch (e) { /* only looks: never in the way of the screen */ }
})();

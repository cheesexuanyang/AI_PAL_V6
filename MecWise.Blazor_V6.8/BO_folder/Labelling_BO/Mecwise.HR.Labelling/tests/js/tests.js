// Drives TRN_LABEL_BLZ.js the way a labeller would and checks what it does and what it sends.
// ?test=1 runs everything; ?view=1 just mounts (for screenshots); ?view=modal opens Manage classes.
(function () {
    var q = location.search;
    var out = [];
    var failed = 0;
    function check(ok, what) { out.push((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }
    function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
    async function until(fn, ms, what) {
        var t0 = Date.now();
        while (!fn()) {
            if (Date.now() - t0 > (ms || 3000)) { check(false, "timed out waiting: " + what); return false; }
            await sleep(20);
        }
        return true;
    }
    function $(s, root) { return (root || document).querySelector(s); }
    function $$(s, root) { return Array.prototype.slice.call((root || document).querySelectorAll(s)); }
    function canvas() { return $("#LIT .tl-canvas"); }
    function pt(fx, fy) { var r = canvas().getBoundingClientRect(); return { x: r.left + fx * r.width, y: r.top + fy * r.height }; }
    function fire(target, type, fx, fy) {
        var p = pt(fx, fy);
        target.dispatchEvent(new PointerEvent(type, { bubbles: true, cancelable: true, pointerId: 1, isPrimary: true, button: 0, buttons: type === "pointerup" ? 0 : 1, clientX: p.x, clientY: p.y }));
    }
    function drag(target, from, to) {
        fire(target, "pointerdown", from[0], from[1]);
        fire(canvas(), "pointermove", (from[0] + to[0]) / 2, (from[1] + to[1]) / 2);
        fire(canvas(), "pointermove", to[0], to[1]);
        fire(canvas(), "pointerup", to[0], to[1]);
    }
    function key(k, opts) { document.dispatchEvent(new KeyboardEvent("keydown", Object.assign({ key: k, bubbles: true, cancelable: true }, opts || {}))); }
    function title() { return $("#LIT .tl-tilebar .tl-sub").textContent; }
    function boxes() { return $$("#LIT .tl-box"); }
    function saves() { return CALLS.filter(function (c) { return c.name === "SaveTilesFromJs"; }).map(function (c) { return JSON.parse(c.args[0]); }); }
    function lastSave() { var s = saves(); return s[s.length - 1]; }
    function currentNo() { return parseInt(/Tile (\d+) of/.exec(title())[1], 10); }
    function row(no) { return $('#LIT tr[data-no="' + no + '"]'); }
    function statusOf(no) { var r = row(no); return r ? r.querySelector(".tl-st").textContent : null; }
    function click(node) { node.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true })); }
    function tileReady() { var img = $("#LIT .tl-canvas img"); return img && img.getAttribute("src") && $("#LIT .tl-wait").hidden; }
    function wheel(fx, fy, dy, extra) {
        var p = pt(fx, fy);
        var ev = new WheelEvent("wheel", Object.assign({ bubbles: true, cancelable: true, deltaY: dy, deltaMode: 0, clientX: p.x, clientY: p.y }, extra || {}));
        canvas().dispatchEvent(ev);
        return ev;
    }
    // the middle button = the mouse wheel held down
    function middle(type, fx, fy) {
        var p = pt(fx, fy);
        var ev = new PointerEvent(type, { bubbles: true, cancelable: true, pointerId: 7, isPrimary: true, pointerType: "mouse", button: type === "pointermove" ? -1 : 1, buttons: type === "pointerup" ? 0 : 4, clientX: p.x, clientY: p.y });
        canvas().dispatchEvent(ev);
        return ev;
    }

    function data(extra) { return JSON.stringify(Object.assign(JSON.parse(JSON.stringify(FIXTURE)), extra || {})); }

    // The Import page's Image dropdown (14 Oct 2026): thumbnails as the items' icons, and the big picture while the mouse
    // is on a thumbnail. The dropdown is built here the way DevExtreme draws it: a popup with a list, each item an <i>
    // with the icon classes, then its text.
    async function importPictureChecks() {
        function jpeg(w, h, colour) {
            var c = document.createElement("canvas");
            c.width = w; c.height = h;
            var g = c.getContext("2d");
            g.fillStyle = colour; g.fillRect(0, 0, w, h);
            return c.toDataURL("image/jpeg", 0.8);
        }
        function mk(tag, cls, style) {
            var n = document.createElement(tag);
            if (cls) n.className = cls;
            if (style) n.style.cssText = style;
            return n;
        }
        var T1 = jpeg(40, 30, "#2a7"), T2 = jpeg(40, 30, "#a72"), BIG1 = jpeg(120, 90, "#27a"), BIG2 = jpeg(120, 80, "#a27");
        var asks = [];
        var answers = {
            "ab12c-1": { ok: true, picture: BIG1, width: 600, height: 450 },
            "ab12c-2": { ok: true, picture: BIG2, width: 600, height: 400 }
        };
        var ref = {
            invokeMethodAsync: function (name, id) {
                asks.push(name + ":" + id);
                return new Promise(function (ok) { setTimeout(function () { ok(JSON.stringify(answers[id] || { ok: false, message: "not there" })); }, 300); });
            }
        };
        var pop = mk("div", "dx-overlay-content", "position:fixed;left:20px;top:140px;width:300px;background:#fff;z-index:5");
        var list = mk("div", "dx-list");
        pop.appendChild(list);
        function item(id, text) {
            var row = mk("div", "dx-list-item", "padding:6px 12px");
            var box = mk("div", "dx-select-item-content-container");
            if (id) box.appendChild(mk("i", "tl-th tl-th-" + id + " pr-2"));
            var s = mk("span");
            s.textContent = text;
            box.appendChild(s);
            row.appendChild(box);
            list.appendChild(row);
            return row;
        }
        item(null, "All images (3)");
        var r1 = item("ab12c-1", "DJI_1.jpg"), r2 = item("ab12c-2", "DJI_2.jpg"), r3 = item("ab12c-3", "DJI_3.jpg");
        document.body.appendChild(pop);
        var th1 = r1.querySelector("i"), th2 = r2.querySelector("i"), th3 = r3.querySelector("i");
        function over(node, type) { node.dispatchEvent(new PointerEvent("pointerover", { bubbles: true, pointerType: type || "mouse" })); }
        function out(node, to) { node.dispatchEvent(new PointerEvent("pointerout", { bubbles: true, pointerType: "mouse", relatedTarget: to || null })); }
        function panel() { return $(".tl-big"); }
        function shown() { var p = panel(); return !!p && !p.hidden; }
        function waiting() { return panel().classList.contains("tl-big-wait"); }
        async function leave(th) { out(th, null); await sleep(200); }

        check(typeof trnLabel.importThumbs === "function" && typeof trnLabel.importClear === "function", "import: importThumbs and importClear are there");
        var map = { "ab12c-1": T1, "ab12c-2": T2, "bad id!": T1, "ab12c-3": "javascript:alert(1)" };
        check(trnLabel.importThumbs(JSON.stringify(map), ref, true) === true, "import: importThumbs takes the thumbnails");
        var css = document.getElementById("trn-label-pics-v1");
        check(!!css && /i\.tl-th-ab12c-1/.test(css.textContent) && /i\.tl-th-ab12c-2/.test(css.textContent), "import: one CSS rule per thumbnail");
        check(!/bad id/.test(css.textContent) && !/javascript:/.test(css.textContent), "import: a bad id or anything but a picture is left out");
        var cs = getComputedStyle(th1);
        check(cs.width === "96px" && cs.height === "72px" && /data:image\/jpeg/.test(cs.backgroundImage) && cs.paddingRight === "0px",
              "import: the item's icon is a 96 x 72 thumbnail (" + cs.width + " x " + cs.height + ", padding " + cs.paddingRight + ")");
        check(getComputedStyle(th3).backgroundImage === "none", "import: an image with no thumbnail keeps a plain square");

        // the file name does nothing; the thumbnail does, after a short rest
        over(r1.querySelector("span"));
        await sleep(250);
        check(!shown(), "import: pointing at the file name doesn't open the big picture");
        over(th1, "touch");
        await sleep(250);
        check(!shown(), "import: a touch isn't a hover");
        over(th1);
        await sleep(60);
        check(!shown(), "import: not the instant the mouse arrives");
        await sleep(160);
        check(shown() && waiting(), "import: then it opens, waiting for the photo");
        check(/Loading/.test($(".tl-big-tag").textContent) && /data:image\/jpeg/.test(getComputedStyle($(".tl-big-ph")).backgroundImage),
              "import: meanwhile the thumbnail stands in, with Loading…");
        check(asks.length === 1 && asks[0] === "GetCloudPictureFromJs:ab12c-1", "import: it asks the BO for that photo (" + asks.join(", ") + ")");
        await until(function () { return !waiting(); }, 2000, "the big picture");
        check($(".tl-big img").getAttribute("src") === BIG1, "import: the photo arrives and shows");
        var vw = document.documentElement.clientWidth, vh = document.documentElement.clientHeight;
        var pr = panel().getBoundingClientRect(), lr = pop.getBoundingClientRect(), rr = r1.getBoundingClientRect();
        check(pr.left >= lr.right + 11 && pr.right <= vw - 11 && pr.width <= 600,
              "import: beside the list on the right, inside the window (" + Math.round(pr.left) + "-" + Math.round(pr.right) + " of " + vw + ")");
        check(Math.abs((pr.top + pr.height / 2) - (rr.top + rr.height / 2)) < 2 || Math.round(pr.top) === 12 || Math.round(pr.bottom) === vh - 12,
              "import: level with its row");
        check(Math.abs(pr.height / pr.width - 0.75) < 0.02, "import: at the photo's shape (" + Math.round(pr.width) + " x " + Math.round(pr.height) + ")");

        // on to the next thumbnail: straight to it, no flicker
        out(th1, th2);
        over(th2);
        await sleep(30);
        check(shown() && $(".tl-big-ph").classList.contains("tl-th-ab12c-2"), "import: moving to the next thumbnail switches at once");
        await until(function () { return !waiting(); }, 2000, "the second photo");
        var pr2 = panel().getBoundingClientRect();
        check(Math.abs(pr2.height / pr2.width - 400 / 600) < 0.02, "import: each photo at its own shape (" + Math.round(pr2.width) + " x " + Math.round(pr2.height) + ")");

        // leaving the thumbnail closes it, after a moment
        out(th2, r2.querySelector("span"));
        await sleep(40);
        check(shown(), "import: not closed the instant the mouse leaves");
        await sleep(160);
        check(!shown(), "import: closed a moment after the mouse leaves the thumbnail");

        // a photo seen before comes from memory
        over(th1);
        await sleep(220);
        check(shown() && !waiting() && asks.length === 2, "import: a photo seen before shows at once, not asked for again (" + asks.length + " asks)");

        // a click (it picks the image, and the dropdown closes) or Esc closes it
        th1.dispatchEvent(new PointerEvent("pointerdown", { bubbles: true, pointerType: "mouse" }));
        check(!shown(), "import: a click closes it");
        over(th2);
        await sleep(220);
        document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
        check(!shown(), "import: Esc closes it");

        // the dropdown closing under a mouse that doesn't move
        over(th1);
        await sleep(220);
        check(shown(), "import: open again");
        pop.style.display = "none";
        await sleep(500);
        check(!shown(), "import: the dropdown closing under a still mouse closes it too");
        pop.style.display = "";
        await leave(th1);

        // a photo that can't be loaded says so, and is asked for again next time
        over(th3);
        await sleep(220);
        await until(function () { return panel().classList.contains("tl-big-fail"); }, 2000, "the failure");
        check(/could not be loaded/.test($(".tl-big-tag").textContent), "import: a photo that can't be loaded says so");
        await leave(th3);
        over(th3);
        await sleep(220);
        check(asks.filter(function (a) { return /ab12c-3/.test(a); }).length === 2, "import: and is asked for again the next time");
        await leave(th3);

        // no room on the right: the left
        pop.style.left = (vw - 310) + "px";
        over(th1);
        await sleep(220);
        var pl = panel().getBoundingClientRect(), ll = pop.getBoundingClientRect();
        check(shown() && pl.right <= ll.left - 11 && pl.left >= 11, "import: with no room on the right it goes on the left (" + Math.round(pl.left) + "-" + Math.round(pl.right) + ")");
        await leave(th1);

        trnLabel.importClear();
        check(!document.getElementById("trn-label-pics-v1") && getComputedStyle(th1).backgroundImage === "none", "import: importClear drops the pictures");
        trnLabel.importThumbs(JSON.stringify({ "ff000-1": T1 }), ref, false);
        trnLabel.importThumbs(JSON.stringify({ "ff000-2": T2 }), ref, true);
        css = document.getElementById("trn-label-pics-v1");
        check(!!css && !/ff000-1/.test(css.textContent) && /ff000-2/.test(css.textContent), "import: reset drops an earlier load's thumbnails");
        trnLabel.importClear();
        pop.parentNode.removeChild(pop);
    }

    async function run() {
        var ref = makeRef("LIT");
        trnLabel.mount("LIT", 1, data(), ref);
        await until(tileReady, 3000, "first tile image");

        // ---- first look ----
        var first = FIXTURE.tiles.filter(function (t) { return t.status === "TO_DO"; })[0];
        check($$("#LIT .tl-cell").length === 42, "overview: 42 tile cells over the photo");
        check($("#LIT .tl-ovframe img") && $("#LIT .tl-ovframe img").naturalWidth > 0, "overview photo shows");
        check(currentNo() === first.no, "opens on the first tile still to do (" + title() + ")");
        check($$("#LIT tbody tr").length === 42, "tiles table: 42 rows");
        var pills = $$("#LIT .tl-pill").map(function (p) { return p.textContent; }).join(" | ");
        check(pills === "All (42) | To do (32) | Done (10)", "pills: " + pills);
        var cls = $$("#LIT .tl-cls").map(function (b) { return b.textContent; }).join(" | ");
        check(/Mosaic/.test(cls) && /Yellowing/.test(cls) && /Pest damage/.test(cls), "classes in the panel: " + cls);
        check($('#LIT .tl-cls[aria-pressed="true"]').getAttribute("data-code") === "mosaic", "first class chosen to draw with");
        var n0 = boxes().length;
        check(n0 === first.boxes.length, "AI boxes of this tile drawn (" + n0 + ")");
        check(boxes().every(function (b) { return b.classList.contains("tl-ai"); }), "AI boxes are dashed");
        check($("#LIT .tl-cell.tl-c-cur").getAttribute("data-no") === String(first.no), "current tile outlined in the grid");

        // ---- draw a box ----
        drag(canvas(), [0.05, 0.05], [0.20, 0.18]);
        check(boxes().length === n0 + 1, "drag draws a new box (" + boxes().length + ")");
        var sel = $("#LIT .tl-box.tl-sel");
        check(sel && !sel.classList.contains("tl-ai") && $$(".tl-hd", sel).length === 8, "new box is selected, solid, with 8 handles");
        check(/Mosaic/.test(sel.querySelector(".tl-tag").textContent), "new box takes the chosen class");
        check($("#LIT .tl-brow.tl-sel .tl-src").textContent === "you", "box list shows it as yours");
        check(/Boxes in this tile \(\d+\)/.test($("#LIT .tl-panel").textContent), "box count in the panel");

        // a tiny drag is a click: nothing drawn
        drag(canvas(), [0.6, 0.6], [0.6005, 0.6005]);
        check(boxes().length === n0 + 1, "a click on empty space draws nothing");

        // ---- move and resize ----
        var mine = $("#LIT .tl-box:not(.tl-ai)");
        var left0 = parseFloat(mine.style.left);
        drag(mine, [0.12, 0.12], [0.22, 0.17]);
        mine = $("#LIT .tl-box:not(.tl-ai)");
        check(Math.abs(parseFloat(mine.style.left) - (left0 + 10)) < 0.6, "drag moves the box (" + left0.toFixed(1) + "% -> " + parseFloat(mine.style.left).toFixed(1) + "%)");
        var w0 = parseFloat(mine.style.width);
        var se = $('.tl-hd[data-h="se"]', mine);
        var r = mine.getBoundingClientRect(), c = canvas().getBoundingClientRect();
        drag(se, [(r.right - c.left) / c.width, (r.bottom - c.top) / c.height], [(r.right - c.left) / c.width + 0.08, (r.bottom - c.top) / c.height + 0.05]);
        mine = $("#LIT .tl-box:not(.tl-ai)");
        check(parseFloat(mine.style.width) > w0 + 7, "corner handle resizes (" + w0.toFixed(1) + "% -> " + parseFloat(mine.style.width).toFixed(1) + "%)");

        // ---- an AI box: select, rename with a key, delete, undo (on a tile GPT boxed) ----
        var aiTile = FIXTURE.tiles.filter(function (t) { return t.status === "TO_DO" && t.boxes.length >= 2; })[0];
        click($('#LIT .tl-cell[data-no="' + aiTile.no + '"]'));
        await until(function () { return tileReady() && currentNo() === aiTile.no; }, 3000, "AI tile " + aiTile.no);
        check(boxes().length === aiTile.boxes.length && boxes().every(function (x) { return x.classList.contains("tl-ai"); }), "tile " + aiTile.no + ": its " + aiTile.boxes.length + " AI boxes drawn, dashed");
        var aiEl = $('#LIT .tl-box[data-id]');
        var target = aiTile.boxes.filter(function (x) { return true; })[0];
        var idOf = aiEl.getAttribute("data-id");
        var bb = null;
        // find the fixture box that matches this element's position
        aiTile.boxes.forEach(function (x) { if (Math.abs(parseFloat(aiEl.style.left) - x.box[0] * 100) < 0.01 && Math.abs(parseFloat(aiEl.style.top) - x.box[1] * 100) < 0.01) bb = x.box; });
        fire(aiEl, "pointerdown", (bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2);
        fire(canvas(), "pointerup", (bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2);
        var picked = $("#LIT .tl-box.tl-sel");
        check(picked && picked.getAttribute("data-id") === idOf && picked.classList.contains("tl-ai"), "clicking an AI box selects it; it stays AI until changed");
        check($$(".tl-hd", picked).length === 8, "selected box shows its 8 handles");
        key("3");
        var s3 = $("#LIT .tl-box.tl-sel");
        check(/Pest damage/.test(s3.querySelector(".tl-tag").textContent) && !s3.classList.contains("tl-ai"), "key 3 renames it to Pest damage and it turns solid");
        check($("#LIT .tl-brow.tl-sel .tl-src").textContent === "AI, edited", "box list: AI, edited");
        var before = boxes().length;
        key("Delete");
        check(boxes().length === before - 1, "Delete removes the selected box");
        key("z", { ctrlKey: true });
        check(boxes().length === before, "Ctrl+Z brings it back");
        key("z", { ctrlKey: true });
        check(/Mosaic|Yellowing|Pest damage/.test($$("#LIT .tl-box")[0].querySelector(".tl-tag").textContent) && $$("#LIT .tl-box.tl-ai").length === aiTile.boxes.length, "Ctrl+Z again undoes the rename too");
        // the class list in the box panel can rename as well
        var selects = $$("#LIT .tl-brow select");
        selects[0].value = "yellowing";
        selects[0].dispatchEvent(new Event("change", { bubbles: true }));
        check(/Yellowing/.test($("#LIT .tl-box.tl-sel .tl-tag").textContent), "the class drop-down in the box list renames a box");

        // keys typed in the remark box are text, not shortcuts
        var remark = $("#LIT .tl-remark");
        var chosen = $('#LIT .tl-cls[aria-pressed="true"]').getAttribute("data-code");
        remark.focus();
        remark.dispatchEvent(new KeyboardEvent("keydown", { key: "2", bubbles: true, cancelable: true }));
        check($('#LIT .tl-cls[aria-pressed="true"]').getAttribute("data-code") === chosen, "digits typed in the remark don't switch class");
        remark.blur();

        // ---- leaving the tile: saved, but NOT done (only the Done tick does that) ----
        var leaving = currentNo();
        var nBoxes = boxes().length;
        var savesBefore = saves().length;
        click($("#LIT .tl-nav[data-act=next]"));
        await until(function () { return saves().length > savesBefore; }, 3000, "save after leaving");
        var sv = lastSave();
        var mineSaved = sv && sv.filter(function (t) { return t.no === leaving; })[0];
        check(!!mineSaved, "leaving tile " + leaving + " saves it");
        check(mineSaved && mineSaved.status === "TO_DO" && mineSaved.boxes.length === nBoxes, "...still To do (moving on marks nothing done), with its " + nBoxes + " boxes");
        check(mineSaved && mineSaved.boxes.every(function (x) { return x.box.length === 4 && x.box[2] > x.box[0] && x.box[2] <= 1; }) && mineSaved.boxes.some(function (x) { return x.src === "AI_EDIT"; }), "...boxes as fractions; the renamed one as AI_EDIT");
        var firstSaved = saves().some(function (list) { return list.some(function (t) { return t.no === first.no && t.status === "TO_DO" && t.boxes.some(function (x) { return x.src === "PERSON" && x.cls === "mosaic"; }); }); });
        check(firstSaved, "tile " + first.no + " (left for the AI tile) was saved with the drawn box as PERSON, still To do");
        check(currentNo() !== leaving, "moved on to tile " + currentNo());
        await sleep(200);
        check(statusOf(leaving) === "To do", "the table still shows tile " + leaving + " as To do");
        check(!$('#LIT .tl-cell[data-no="' + leaving + '"]').classList.contains("tl-c-done"), "its grid cell is not marked done");

        // ---- the Done tick ----
        click(row(leaving));
        await until(tileReady, 3000, "tile " + leaving + " again");
        var tick = $("#LIT input[data-act=done]");
        check(tick && !tick.disabled && !tick.checked, "the Done tick is off on a tile still to do, and usable with boxes on it");
        tick.click();
        check(statusOf(leaving) === "Done", "ticking Done marks the tile Done at once");
        var cellDone = $('#LIT .tl-cell[data-no="' + leaving + '"]');
        check(cellDone.classList.contains("tl-c-done") && !cellDone.querySelector(".tl-cell-ck").hidden, "its grid cell turns done, with a check mark");
        check($("#LIT .tl-done").classList.contains("tl-on"), "the tick's box is highlighted while on");
        savesBefore = saves().length;
        click($("#LIT .tl-nav[data-act=next]"));
        await until(function () { return saves().length > savesBefore; }, 3000, "save after the tick");
        check(saves().some(function (list) { return list.some(function (t) { return t.no === leaving && t.status === "HAS_BOXES"; }); }), "leaving after the tick saves it as Has boxes");
        await sleep(400);
        check(/ \/ 42 · \d+ boxes/.test(document.getElementById("progress").textContent), "header progress updated: " + document.getElementById("progress").textContent);

        // ---- Done on an empty tile = nothing here; untick = back to To do ----
        var empty = FIXTURE.tiles.filter(function (t) { return t.status === "TO_DO" && !t.boxes.length && t.no !== leaving && t.no !== first.no && t.no !== currentNo(); });
        if (empty.length >= 1) {
            var e0 = empty[0].no;
            click(row(e0));
            await until(tileReady, 3000, "tile " + e0);
            check(currentNo() === e0, "a table row opens its tile");
            check(/nothing to label/.test($("#LIT .tl-done small").textContent), "on an empty tile the tick says it means there's nothing to label");
            var t2 = $("#LIT input[data-act=done]");
            t2.click();
            check(statusOf(e0) === "Done · no objects", "ticking Done on an empty tile marks it Done · no objects");
            t2.click();
            check(statusOf(e0) === "To do", "unticking puts it back to To do");
            t2.click();
            var before2 = saves().length;
            click($("#LIT .tl-nav[data-act=next]"));
            await until(function () { return saves().length > before2; }, 3000, "save of the empty tile");
            check(saves().some(function (list) { return list.some(function (t) { return t.no === e0 && t.status === "NO_OBJECTS"; }); }), "it was saved as NO_OBJECTS");
            // a box drawn on a done empty tile: it stays done, now with boxes
            click(row(e0));
            await until(tileReady, 3000, "tile " + e0 + " again");
            drag(canvas(), [0.3, 0.3], [0.45, 0.42]);
            check(statusOf(e0) === "Done", "a box drawn on a done tile keeps it done (Has boxes)");
            check(!$("#LIT input[data-act=done]").disabled, "the Done tick stays usable with boxes on the tile");
        }

        // ---- zoom: the wheel zooms at the pointer; holding the wheel down and dragging moves the picture ----
        var zt = FIXTURE.tiles.filter(function (t) { return t.status === "TO_DO" && !t.boxes.length && statusOf(t.no) === "To do" && t.no !== currentNo(); })[0];
        check(!!zt, "a blank tile to try the zoom on");
        click(row(zt.no));
        await until(function () { return tileReady() && currentNo() === zt.no; }, 3000, "tile " + zt.no + " for zoom");
        var zl = $("#LIT .tl-zlvl"), zin = $('#LIT [data-act="zoom-in"]'), zout = $('#LIT [data-act="zoom-out"]'), zfit = $('#LIT [data-act="zoom-fit"]');
        check(zl && zin && zout && zfit && zl.textContent === "100%" && zout.disabled && zfit.disabled && !zin.disabled && $("#LIT .tl-zhint").hidden, "zoom: − 100% + Fit in the tile bar, starting at Fit");
        check(/wheel zooms/.test($("#LIT .tl-cap2").textContent), "the tile hint mentions the wheel: " + $("#LIT .tl-cap2").textContent);
        var wdown = wheel(0.5, 0.5, 120);
        check(!wdown.defaultPrevented && zl.textContent === "100%", "at Fit, scrolling down over the tile scrolls the page instead");
        var z1 = Math.exp(300 * 0.0018);
        var wup = wheel(0.25, 0.25, -300);
        check(wup.defaultPrevented && zl.textContent === Math.round(z1 * 100) + "%", "the wheel zooms in (" + zl.textContent + ")");
        check(!zout.disabled && !zfit.disabled && !$("#LIT .tl-zhint").hidden && canvas().classList.contains("tl-zoomed"), "zoomed in: − and Fit usable, the 'hold the wheel down' hint shows");
        var nz = boxes().length;
        drag(canvas(), [0.25, 0.25], [0.45, 0.40]);
        var zb = $("#LIT .tl-box.tl-sel");
        check(boxes().length === nz + 1 && !!zb, "a box can be drawn while zoomed in");
        var zL = parseFloat(zb.style.left), zT = parseFloat(zb.style.top), zW = parseFloat(zb.style.width), zH = parseFloat(zb.style.height);
        check(Math.abs(zL - 25) < 0.3 && Math.abs(zT - 25) < 0.3, "the spot under the pointer stayed put while zooming (box starts at " + zL.toFixed(2) + "%, " + zT.toFixed(2) + "%)");
        check(Math.abs(zW - 20 / z1) < 0.3 && Math.abs(zH - 15 / z1) < 0.3, "...and the box is the zoomed size on the tile (" + zW.toFixed(2) + "% x " + zH.toFixed(2) + "%)");
        // hold the wheel down and drag: the picture moves, and a roll of the wheel meanwhile does nothing
        var cz = canvas().getBoundingClientRect(), r0 = zb.getBoundingClientRect();
        var mdown = middle("pointerdown", 0.5, 0.5);
        middle("pointermove", 0.55, 0.53);
        var held = wheel(0.55, 0.53, -300, { buttons: 4 });
        middle("pointermove", 0.6, 0.56);
        middle("pointerup", 0.6, 0.56);
        var mdn = new MouseEvent("mousedown", { bubbles: true, cancelable: true, button: 1, buttons: 4 });
        canvas().dispatchEvent(mdn);
        zb = $("#LIT .tl-box.tl-sel");
        var r1 = zb.getBoundingClientRect();
        check(mdown.defaultPrevented && mdn.defaultPrevented, "a middle-button press is taken by the tile (no browser auto-scroll)");
        check(held.defaultPrevented && zl.textContent === Math.round(z1 * 100) + "%", "rolling the wheel while it's held down does nothing (" + zl.textContent + ")");
        check(Math.abs((r1.left - r0.left) - 0.1 * cz.width) < 1.5 && Math.abs((r1.top - r0.top) - 0.06 * cz.height) < 1.5, "holding the wheel down and dragging moves the picture (" + (r1.left - r0.left).toFixed(1) + " px, " + (r1.top - r0.top).toFixed(1) + " px)");
        check(boxes().length === nz + 1 && Math.abs(parseFloat(zb.style.left) - zL) < 0.001 && !canvas().classList.contains("tl-panning"), "...without drawing or moving a box");
        // moving a box while zoomed: a drag of a tenth of the frame moves it a tenth / zoom of the tile
        var cx = (r1.left + r1.width / 2 - cz.left) / cz.width, cy = (r1.top + r1.height / 2 - cz.top) / cz.height;
        drag(zb, [cx, cy], [cx + 0.1, cy]);
        zb = $("#LIT .tl-box.tl-sel");
        check(Math.abs(parseFloat(zb.style.left) - (zL + 10 / z1)) < 0.3, "a box dragged while zoomed moves by the zoomed amount (" + zL.toFixed(2) + "% -> " + parseFloat(zb.style.left).toFixed(2) + "%)");
        click(zin);
        check(zl.textContent === Math.round(z1 * 1.25 * 100) + "%", "+ zooms in a step (" + zl.textContent + ")");
        click(zout);
        check(zl.textContent === Math.round(z1 * 100) + "%", "− zooms out a step (" + zl.textContent + ")");
        for (var zi = 0; zi < 6; zi++) wheel(0.5, 0.5, -300);
        check(zl.textContent === "400%" && zin.disabled, "zoom stops at 400% (" + zl.textContent + ")");
        click(zfit);
        zb = $("#LIT .tl-box.tl-sel");
        var cf = canvas().getBoundingClientRect(), rf = zb.getBoundingClientRect();
        check(zl.textContent === "100%" && zout.disabled && zfit.disabled && $("#LIT .tl-zhint").hidden && !canvas().classList.contains("tl-zoomed"), "Fit shows the whole tile again");
        check(Math.abs(rf.left - (cf.left + parseFloat(zb.style.left) / 100 * cf.width)) < 1.5, "...with the boxes back in place");
        wheel(0.5, 0.5, -300);
        click($("#LIT .tl-nav[data-act=next]"));
        await until(tileReady, 3000, "the next tile after zooming");
        check(zl.textContent === "100%" && !canvas().classList.contains("tl-zoomed"), "moving to another tile goes back to Fit");

        // ---- remark autosave (without marking the tile done) ----
        var fresh = FIXTURE.tiles.filter(function (t) { return t.status === "TO_DO" && statusOf(t.no) === "To do" && t.no !== currentNo(); })[0];
        click(row(fresh.no));
        await until(tileReady, 3000, "tile " + fresh.no);
        var here = currentNo();
        var nSaves = saves().length;
        remark = $("#LIT .tl-remark");
        remark.value = "leaf 3 looks odd";
        remark.dispatchEvent(new Event("input", { bubbles: true }));
        await until(function () { return saves().length > nSaves; }, 6000, "autosave");
        var auto = lastSave().filter(function (t) { return t.no === here; })[0];
        check(auto && auto.remark === "leaf 3 looks odd", "remark saved a few seconds after typing");
        check(auto && auto.status === "TO_DO", "autosave doesn't mark the tile done");
        check($('#LIT tr[data-no="' + here + '"] .tl-rem').textContent === "leaf 3 looks odd", "remark shows in the table");

        // ---- filter pills ----
        click($('#LIT .tl-pill[data-f="todo"]'));
        var shown = $$("#LIT tbody tr").map(function (r) { return r.querySelector(".tl-st").textContent; });
        check(shown.length > 0 && shown.every(function (s) { return s === "To do"; }), "To do pill shows only tiles to do (" + shown.length + ")");
        click($('#LIT .tl-pill[data-f="done"]'));
        shown = $$("#LIT tbody tr").map(function (r) { return r.querySelector(".tl-st").textContent; });
        check(shown.length > 0 && shown.every(function (s) { return s === "Done" || s === "Done · no objects" || s === "Nothing to check"; }), "Done pill shows only done tiles (" + shown.length + ")");
        click($('#LIT .tl-pill[data-f="all"]'));

        // ---- the title bar's Save ----
        var res = JSON.parse(await trnLabel.saveAll("LIT"));
        check(res.ok, "saveAll ok: saved " + res.saved + ", '" + res.progress + "'");
        check(statusOf(here) === "To do", "Save does not mark the open tile done");
        var todoNow = FIXTURE.tiles.filter(function (t) { return statusOf(t.no) === "To do"; }).length;
        check(res.left === todoNow, "Save says how many tiles are left: " + res.left + " (table: " + todoNow + ")");
        var again = JSON.parse(await trnLabel.saveAll("LIT"));
        check(again.ok && again.nothing, "a second Save has nothing to send");

        // a failed save is kept and retried
        drag(canvas(), [0.55, 0.55], [0.7, 0.7]);
        window.FAIL_NEXT_SAVE = true;
        var bad = JSON.parse(await trnLabel.saveAll("LIT"));
        check(!bad.ok && TOASTS.some(function (t) { return /Could not save/.test(t[0]); }), "a failed save is reported (" + bad.message + ")");
        check(/press Save to try again/.test($("#LIT .tl-save").textContent), "panel says to press Save again");
        var good = JSON.parse(await trnLabel.saveAll("LIT"));
        check(good.ok && good.saved >= 1, "the retry saves it");

        // ---- Manage classes ----
        click($("#LIT .tl-mng"));
        await until(function () { return $$(".tl-mask .tl-ctab tbody tr").length === 3; }, 3000, "classes in the pop-up");
        check(/Manage classes · CHILLI/.test($(".tl-dlg h2").textContent), "pop-up title: " + $(".tl-dlg h2").textContent);
        var codeInputs = $$('.tl-mask input[data-m="code"]');
        check(codeInputs.every(function (i) { return i.disabled; }), "codes of classes in use are locked");
        check($$('.tl-mask button[data-m="del"]').every(function (b) { return b.disabled; }), "classes in use can't be deleted");
        click($('.tl-mask [data-m="add"]'));
        var rows = $$(".tl-mask .tl-ctab tbody tr");
        check(rows.length === 4, "+ Add class adds a row");
        var code = $('input[data-m="code"]', rows[3]), name = $('input[data-m="name"]', rows[3]);
        code.value = "mosaic"; code.dispatchEvent(new Event("input", { bubbles: true }));
        name.value = "Copy"; name.dispatchEvent(new Event("input", { bubbles: true }));
        click($('.tl-mask [data-m="save"]'));
        check(/used twice/.test($(".tl-dlg-msg").textContent), "a duplicate code is caught before saving: " + $(".tl-dlg-msg").textContent);
        code.value = "leaf_curl"; code.dispatchEvent(new Event("input", { bubbles: true }));
        name.value = "Leaf curl"; name.dispatchEvent(new Event("input", { bubbles: true }));
        click($('.tl-mask [data-m="colour"]', rows[3]));
        var pick = $$(".tl-pop button")[6];
        click(pick);
        click($$('.tl-mask [data-m="up"]')[3]);   // move it to 3rd
        click($('.tl-mask [data-m="save"]'));
        await until(function () { return !$(".tl-mask"); }, 3000, "pop-up closes after saving");
        var sentCls = JSON.parse(CALLS.filter(function (c) { return c.name === "SaveClassesFromJs"; }).pop().args[0]);
        check(sentCls.length === 4 && sentCls[2].code === "leaf_curl" && sentCls[2].origCode === "" && sentCls[0].origCode === "mosaic", "saved list: " + sentCls.map(function (c) { return c.code; }).join(", "));
        check(sentCls[2].colour === "#6E45A8", "picked colour sent (" + sentCls[2].colour + ")");
        check($$("#LIT .tl-cls").length === 4 && /Leaf curl/.test($("#LIT .tl-classes").textContent), "panel now offers Leaf curl");
        key("3");
        check($('#LIT .tl-cls[aria-pressed="true"]').getAttribute("data-code") === "leaf_curl", "key 3 now picks Leaf curl (the new 3rd class)");

        // Escape closes the pop-up without saving
        click($("#LIT .tl-mng"));
        await until(function () { return $$(".tl-mask .tl-ctab tbody tr").length === 4; }, 3000, "pop-up again");
        key("Escape");
        check(!$(".tl-mask"), "Escape closes the pop-up");

        // ---- a redraw of the Literal keeps the work ----
        var host = document.getElementById("LIT");
        var rootEl = $(".tl-root", host);
        host.removeChild(rootEl);
        check(trnLabel.isMounted("LIT", 1) && host.contains(rootEl), "isMounted puts the drawn screen back after a redraw");

        // ---- a tile image that fails, then retries ----
        window.FAIL_TILE = String(FIXTURE.tiles.filter(function (t) { return t.status === "NO_PLANTS"; })[0].no);
        click($('#LIT .tl-cell[data-no="' + window.FAIL_TILE + '"]'));
        await until(function () { return /not available/.test($("#LIT .tl-wait").textContent); }, 3000, "error text");
        check(/not available/.test($("#LIT .tl-wait").textContent), "a missing tile image says so: " + $("#LIT .tl-wait").textContent);
        check($("#LIT input[data-act=done]").checked && /Nothing to check/.test($("#LIT .tl-done small").textContent), "a Nothing to check tile shows as done, 'nothing to check'");
        window.FAIL_TILE = null;
        click($('#LIT .tl-cell[data-no="' + currentNo() + '"]'));
        await until(tileReady, 3000, "retry");
        check(tileReady(), "clicking its cell again retries the image");

        // ---- view only ----
        document.getElementById("LIT2").style.display = "block";
        trnLabel.mount("LIT2", 1, data({ readOnly: true }), makeRef("LIT2"));
        await sleep(200);
        var ro = $("#LIT2 .tl-root");
        check(/View only/.test(ro.textContent) && $("#LIT2 .tl-canvas").classList.contains("tl-ro"), "view only: banner, no drawing");
        check($$("#LIT2 .tl-x").every(function (b) { return b.disabled; }) && $("#LIT2 .tl-remark").disabled, "view only: delete buttons and remark disabled");
        var c2 = $("#LIT2 .tl-canvas"), rc2 = c2.getBoundingClientRect();
        c2.dispatchEvent(new WheelEvent("wheel", { bubbles: true, cancelable: true, deltaY: -300, clientX: rc2.left + rc2.width / 2, clientY: rc2.top + rc2.height / 2 }));
        check($("#LIT2 .tl-zlvl").textContent !== "100%", "view only: the wheel still zooms (" + $("#LIT2 .tl-zlvl").textContent + ")");
        document.getElementById("LIT2").style.display = "none";

        // ---- only the four keys the user kept ----
        var at = currentNo();
        key("ArrowRight"); key("d"); key("ArrowLeft"); key("a");
        check(currentNo() === at, "arrow keys and A/D don't move between tiles");
        var stBefore = statusOf(at);
        key("n");
        check(statusOf(at) === stBefore, "N doesn't tick No objects");
        check(!/←|→/.test($("#LIT .tl-cap2").textContent), "the tile hint no longer mentions arrow keys");

        // ---- no Submit anywhere ----
        check(!$("#LIT .tl-submit") && !/Submit/.test($("#LIT .tl-root").textContent), "no Submit button or wording on the screen");

        // ---- every tile ticked Done: the photo is done ----
        var notYet = JSON.parse(await trnLabel.saveAll("LIT"));
        check(notYet.ok && notYet.status !== "DONE" && notYet.left > 0, "with tiles left, Save keeps the photo not done (" + notYet.left + " left)");
        var todoNos = FIXTURE.tiles.map(function (t) { return t.no; }).filter(function (no) { return statusOf(no) === "To do"; });
        for (var k = 0; k < todoNos.length; k++) {
            click(row(todoNos[k]));
            await sleep(60);
            var tk = $("#LIT input[data-act=done]");
            if (!tk.checked) tk.click();
        }
        var fin = JSON.parse(await trnLabel.saveAll("LIT"));
        check(fin.ok && fin.status === "DONE" && fin.left === 0, "once every tile is ticked Done, Save makes the photo DONE (" + fin.status + ", left " + fin.left + ", '" + fin.progress + "')");
        check(/Every tile is done/.test($("#LIT .tl-state").textContent), "the tiles section says every tile is done");

        // ---- the Import page's Image dropdown: thumbnails and the big picture ----
        await importPictureChecks();

        // ---- the console stayed clean ----
        check(window.ERRORS.length === 0, "no script errors" + (window.ERRORS.length ? ": " + window.ERRORS.join(" | ") : ""));
    }

    window.ERRORS = [];
    window.addEventListener("error", function (e) { window.ERRORS.push(e.message); });
    window.addEventListener("unhandledrejection", function (e) { window.ERRORS.push("rejection: " + (e.reason && e.reason.message || e.reason)); });

    if (/test=1/.test(q)) {
        run().then(function () {
            document.getElementById("results").textContent = out.join("\n") + "\n\n" + (failed ? failed + " CHECK(S) FAILED" : "ALL CHECKS PASSED");
            document.title = "DONE";
        }, function (err) {
            document.getElementById("results").textContent = out.join("\n") + "\n\nCRASHED: " + (err && err.stack || err);
            document.title = "DONE";
        });
    } else if (/view=/.test(q)) {
        trnLabel.mount("LIT", 1, data(), makeRef("LIT"));
        if (/view=modal/.test(q)) setTimeout(function () { click($("#LIT .tl-mng")); }, 300);
        if (/view=edit/.test(q)) {
            setTimeout(function () {
                drag(canvas(), [0.06, 0.08], [0.24, 0.26]);
            }, 600);
        }
    }
})();

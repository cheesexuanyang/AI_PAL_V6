// A stand-in for the client BO + server (LABELLING_BLZ), following the same rules, so the screen script
// can be driven in a browser with no MecWise around it. Every call is recorded in window.CALLS.
(function () {
    var CALLS = window.CALLS = [];
    var TOASTS = window.TOASTS = [];
    var SERVER = window.SERVER = {
        status: FIXTURE.header.status,
        classes: JSON.parse(JSON.stringify(FIXTURE.classes)),
        tiles: {}
    };
    FIXTURE.tiles.forEach(function (t) {
        SERVER.tiles[t.no] = { status: t.status, remark: t.remark || "", boxes: t.boxes.map(function (b) { return { cls: b.cls, box: b.box.slice(), src: b.src, out: isOut(b) }; }) };
    });

    // A box left out of training by its tile's Use ticks (17 Nov 2026): only an AI box with the AIs' note can be; it is
    // kept, but doesn't count for the tile's status or the progress - as the server (LABELLING_BLZ.cs, IsOut).
    function isOut(b) { return b.src === "AI" && !!b.ai && b.out === true; }
    function inUse(boxes) { return boxes.filter(function (b) { return !b.out; }).length; }

    function later(value, ms) { return new Promise(function (ok) { setTimeout(function () { ok(value); }, ms || 30); }); }

    function settle(wanted, n, old) {
        if (wanted === "TO_DO") return "TO_DO";
        if (n > 0) return "HAS_BOXES";
        if (wanted === "NO_PLANTS" && old === "NO_PLANTS") return "NO_PLANTS";
        return "NO_OBJECTS";
    }

    function progress() {
        var done = 0, all = 0, boxes = 0;
        Object.keys(SERVER.tiles).forEach(function (k) {
            var t = SERVER.tiles[k];
            all++;
            if (t.status !== "TO_DO") done++;
            boxes += inUse(t.boxes);
        });
        return done + " / " + all + " · " + boxes + (boxes === 1 ? " box" : " boxes");
    }

    function save(list) {
        if (window.FAIL_NEXT_SAVE) { window.FAIL_NEXT_SAVE = false; return null; }
        var codes = {};
        SERVER.classes.forEach(function (c) { codes[c.code] = c.active !== false; });
        var problems = [], saved = 0, out = [];
        list.forEach(function (item) {
            var t = SERVER.tiles[item.no];
            if (!t) return;
            var before = {};
            t.boxes.forEach(function (b) { before[b.cls] = true; });
            var boxes = [];
            (item.boxes || []).forEach(function (b) {
                if (!(b.cls in codes)) { problems.push("tile " + item.no + ": class '" + b.cls + "' is not in the class list"); return; }
                if (!codes[b.cls] && !before[b.cls]) { problems.push("tile " + item.no + ": class '" + b.cls + "' is switched off (not Active)"); return; }
                var v = b.box.map(function (x) { return Math.min(Math.max(+x, 0), 1); });
                if (v[2] - v[0] < 0.006 || v[3] - v[1] < 0.006) return;
                boxes.push({ cls: b.cls, box: v, src: b.src, out: isOut(b) });
            });
            var status = settle(item.status, inUse(boxes), t.status);
            var changed = JSON.stringify([status, item.remark || "", boxes]) !== JSON.stringify([t.status, t.remark, t.boxes]);
            if (changed) {
                t.status = status;
                t.remark = item.remark || "";
                t.boxes = boxes;
                saved++;
            }
            out.push({ no: item.no, status: status });
        });
        var keys = Object.keys(SERVER.tiles);
        SERVER.status = keys.every(function (k) { return SERVER.tiles[k].status !== "TO_DO"; }) ? "DONE"
            : keys.some(function (k) { var s = SERVER.tiles[k].status; return s === "HAS_BOXES" || s === "NO_OBJECTS"; }) ? "IN_PROGRESS" : "TO_DO";
        return { ok: true, saved: saved, status: SERVER.status, progress: progress(), message: problems.length ? "Not saved: " + problems.join("; ") + "." : "", tiles: out };
    }

    function saveClasses(list) {
        var seen = {}, errors = [];
        list.forEach(function (c) {
            if (!/^[A-Za-z0-9_-]{1,50}$/.test(c.code)) errors.push("bad code " + c.code);
            if (seen[c.code.toLowerCase()]) errors.push("code '" + c.code + "' is used twice");
            seen[c.code.toLowerCase()] = true;
        });
        SERVER.classes.forEach(function (c) {
            if (c.used > 0 && !list.some(function (x) { return x.code === c.code; })) errors.push("'" + c.code + "' is used");
        });
        if (errors.length) return { ok: false, message: "Not saved: " + errors.join("; ") + ".", classes: SERVER.classes };
        var used = {};
        SERVER.classes.forEach(function (c) { used[c.code] = c.used; });
        SERVER.classes = list.map(function (c) { return { code: c.code, name: c.name, colour: c.colour, active: c.active, used: used[c.code] || 0 }; });
        return { ok: true, message: "Classes saved.", classes: SERVER.classes };
    }

    window.makeRef = function (elementId) {
        return {
            invokeMethodAsync: function (name) {
                var args = Array.prototype.slice.call(arguments, 1);
                CALLS.push({ name: name, args: args });
                switch (name) {
                    case "GetTileFromJs":
                        if (window.FAIL_TILE === args[0]) return later(JSON.stringify({ ok: false, no: +args[0], img: "", error: "Image not found" }));
                        return later(JSON.stringify({ ok: true, no: +args[0], img: FIXTURE_TILES[args[0]] || "", w: 640, h: 640, error: "" }), 40);
                    case "SaveTilesFromJs":
                        var r = save(JSON.parse(args[0]));
                        return later(r ? JSON.stringify(r) : null, 60);
                    case "GetAiViewsFromJs":
                        // Compare AIs (23 Nov 2026): a tile's spots with each AI's own box, from window.AI_VIEWS when the
                        // page has them - else what the server says for a photo labelled before they were kept
                        return later(JSON.stringify((window.AI_VIEWS || {})[args[0]] || { ok: false, no: +args[0],
                            message: "This photo was labelled before each AI's own boxes were kept, so there is nothing to compare." }), 40);
                    case "GetClassesFromJs":
                        return later(JSON.stringify({ ok: true, readOnly: false, useCase: "CHILLI", classes: SERVER.classes }));
                    case "SaveClassesFromJs":
                        return later(JSON.stringify(saveClasses(JSON.parse(args[0]))));
                    case "ProgressFromJs":
                        document.getElementById("progress").textContent = args[0];
                        return later(null, 1);
                    case "ToastFromJs":
                        TOASTS.push(args);
                        return later(null, 1);
                }
                return Promise.reject(new Error("unknown " + name));
            }
        };
    };
})();

/* ============================================================================================
   AGENTIC_AI_DETL_BLZ.js — everything the agent-config detail screen needs on the JS side.

   Loaded per screen through EPF_SCRN.INCLUDE_FILES, so it only ever runs on the agent
   configuration screen. Nothing of the agent's lives in the platform's own JS files
   (MecWise.Blazor.DXHelper.js etc.) any more, so a framework upgrade can overwrite those
   without losing anything.

   Four parts:
     1. _aipalSettingsWarning  — the red glow + "!" badge the BO puts on a settings box it
                                 could not fully read (called from AGENTIC_AI_BLZ_DETL.cs via
                                 Session.ExecJSAsync). Near the bottom of this file.
     2. the "@" field picker   — for the Fields box (RSRV_CHAR_4). Everything in the IIFE
                                 below is scoped to the one textarea whose element id ends in
                                 "__RSRV_CHAR_4"; every other box on the screen is left alone.
     3. aiTrain                — the Training data panel (Source Type TRAIN, 22 Oct 2026): one
                                 use case's labelling settings, drawn into the Literal
                                 LIT_TRAIN_SET. Near the bottom of this file.
     4. aiReport               — the Report Design panel (Source Type REPORT, 28 Oct 2026): the
                                 house style old .repx reports are restyled with, drawn into the
                                 Literal LIT_RPT_SET. At the very bottom of this file.

   ------------------------------------------------------------------------------------------
   "@" field picker

   What it does
     @        in the Fields box opens a list of the picked screen's fields (the same rows, in
              the same order, as the "Select Field" pick list). Typing after the @ filters it.
     pick     adds {"field": "...", "note": ""} to the JSON the way the Select Field button
              does, puts the cursor inside the empty note, and offers the notes the agent
              understands (attendees, attendee email, start date, duration, status, ...).
              Picking a field that is already listed selects its current note instead, so a
              phrase pick (or just typing) replaces it.
     @        typed INSIDE a "note" string offers those note phrases straight away.

   How it talks to the platform (all existing plumbing, nothing new on the C# side)
     field list   EpfScreen/GetBrwsData with the screen's own DataSource — the BO plants the
                  picked SCRN_ID there, which is what the browse's %<=SCRN_ID> filter reads.
     the text     written straight into the <textarea> while the user is picking. A 'change'
                  is deliberately NOT raised at that moment: the platform answers a change by
                  re-rendering the editor and calling field.repaint(), which rebuilds the
                  <textarea> and throws the cursor out of the box. Instead, one native 'change'
                  is dispatched the moment the box loses focus, so DevExtreme raises
                  onValueChanged with an event, DXHelper hands the value to Blazor, and the
                  BO's RSRV_CHAR_4_onchange runs its usual server check — exactly the path a
                  typed edit takes, just deferred to blur.

   The include tag is removed and re-added every time the screen opens, so this file guards
   against arming twice and hangs its listeners on document (delegation), which also means a
   re-render that rebuilds the textarea costs nothing.
   ============================================================================================ */
(function () {
    'use strict';

    if (window.__aipalFieldMentionArmed) { return; }
    window.__aipalFieldMentionArmed = true;

    var SCREEN_ID     = 'AGENTIC_AI_DETL_BLZ';
    var NOTES_FIELD   = 'RSRV_CHAR_4';
    var FIELDS_BROWSE = 'AGENTIC_AI_DDM_FIELDS_B';
    var MAX_ROWS = 12;

    // The notes the agent resolves without asking a model (ScreenFieldConfig.NotePhrases).
    // One canonical phrase per role; the wording here is what the box will contain.
    var NOTE_PHRASES = {
        CALENDAR: [
            ['attendees',        'the grid (or single field) naming who must attend'],
            ['attendee email',   'email column inside the attendees grid'],
            ['attendee id',      'employee-id column, when the grid has no email'],
            ['attendee name',    'name column inside the attendees grid'],
            ['attendee role',    'designation column inside the attendees grid'],
            ['organiser',        'who sends the invites (employee id or email)'],
            ['start date',       'the record’s own start date'],
            ['start time',       'the record’s own start time'],
            ['applicant date',   'each row’s own date (one slot per row)'],
            ['applicant time',   'each row’s own time'],
            ['interval days',    'slot length — days part'],
            ['interval hours',   'slot length — hours part'],
            ['duration',         'slot length in minutes'],
            ['name',             'how each row is named back to the user'],
            ['status',           'the status column the agent may update']
        ],
        SCREEN_ACTION: [
            ['status',           'the status column the agent may update'],
            ['name',             'how each row is named back to the user'],
            ['',                 'leave empty — the field can be edited by name']
        ]
    };

    // ---------------------------------------------------------------------------------------
    // state
    // ---------------------------------------------------------------------------------------
    var popup = null;          // the one dropdown element, created on first use
    var active = null;         // { textarea, host, mode:'field'|'note', anchor, items, sel, query, all, instanceId, scrnId }
    var fieldCache = {};       // SCRN_ID -> [{ name, desc }]   (successes only)
    var loading = {};          // SCRN_ID -> true while a fetch is in flight
    var pending = {};          // host id -> true when this script wrote text Blazor has not seen yet
    var blurTimer = null;

    // ---------------------------------------------------------------------------------------
    // finding our textarea
    // ---------------------------------------------------------------------------------------
    // The DevExpress wrapper carries the platform id ("<instance>__RSRV_CHAR_4"); the real
    // <textarea> sits inside it. Returns null for anything that is not our box.
    function hostOf(el) {
        if (!el || el.tagName !== 'TEXTAREA') { return null; }
        var host = el.closest ? el.closest('[field-type="dxTextArea"]') : null;
        if (!host || !host.id) { return null; }
        if (host.id.indexOf(SCREEN_ID) !== 0) { return null; }
        if (host.id.slice(-(NOTES_FIELD.length + 2)) !== '__' + NOTES_FIELD) { return null; }
        return host;
    }

    // "AGENTIC_AI_DETL_BLZ__RSRV_CHAR_4" -> "AGENTIC_AI_DETL_BLZ";
    // "AGENTIC_AI_DETL_BLZ__POPUP__RSRV_CHAR_4" -> "AGENTIC_AI_DETL_BLZ__POPUP".
    function instanceIdOf(host) {
        return host.id.slice(0, host.id.length - NOTES_FIELD.length - 2);
    }

    // ---------------------------------------------------------------------------------------
    // talking to the screen / the API
    // ---------------------------------------------------------------------------------------
    async function screenDataSource(instanceId) {
        try {
            var reg = window._formFields && window._formFields[instanceId];
            if (!reg) { return {}; }
            var json = await reg.instance.invokeMethodAsync(reg.eventCallBackMethod,
                JSON.stringify({ EventType: 'OnGetScreenDataSource' }));
            return json ? JSON.parse(json) : {};
        } catch (e) {
            console.warn('AGENTIC_AI_DETL_BLZ.js: screen datasource unavailable', e);
            return {};
        }
    }

    function srcTypeOf(instanceId) {
        try {
            var el = document.getElementById(instanceId + '__SRC_TYPE');
            if (!el) { return ''; }
            var inst = DevExpress.ui.dxSelectBox.getInstance(el);
            return inst ? String(inst.option('value') || '') : '';
        } catch (e) { return ''; }
    }

    // The screen the notes describe: what the BO planted in the DataSource, else the scrnId
    // already written in the box (a saved row opened again), else nothing.
    async function currentScrnId(instanceId, text) {
        var ds = await screenDataSource(instanceId);
        var id = String(ds.SCRN_ID || '').trim();
        if (id) { return id; }
        var root = parseNotes(text);
        var entry = firstEntry(root);
        return entry && entry.scrnId ? String(entry.scrnId).trim() : '';
    }

    // Returns the field list, [] when the request failed or came back empty (NOT cached, so
    // the next @ simply tries again), or null when another open is already fetching it.
    async function loadFields(instanceId, scrnId) {
        if (fieldCache[scrnId]) { return fieldCache[scrnId]; }
        if (loading[scrnId]) { return null; }
        loading[scrnId] = true;
        try {
            var ds = await screenDataSource(instanceId);
            ds.SCRN_ID = scrnId;
            var postData = { scrnId: SCREEN_ID, brwsId: FIELDS_BROWSE, dataSource: ds };
            var ret = await window._sessionInstance.invokeMethodAsync(
                'PostJsonStringAsync', 'EpfScreen/GetBrwsData', JSON.stringify(postData));
            // A failed request comes back as null/empty rather than as a thrown error.
            if (!ret) { throw new Error('GetBrwsData returned no response'); }
            var result = JSON.parse(ret);
            var rows = Array.isArray(result.rows) ? result.rows : [];
            var items = [];
            for (var i = 0; i < rows.length; i++) {
                var name = String(rows[i].FIELD_NAME || '').trim();
                if (!name) { continue; }
                items.push({ name: name, desc: String(rows[i].FIELD_DESC || '').trim() });
            }
            if (items.length) { fieldCache[scrnId] = items; }
            return items;
        } catch (e) {
            console.warn('AGENTIC_AI_DETL_BLZ.js: field list failed', e);
            return [];
        } finally {
            delete loading[scrnId];
        }
    }

    // ---------------------------------------------------------------------------------------
    // the notes JSON (mirrors the BO's ParseNotes / FindOrCreateNotesEntry / MergeNotesFields)
    // ---------------------------------------------------------------------------------------
    function parseNotes(text) {
        var raw = String(text || '').trim();
        if (!raw) { return null; }
        try {
            var tok = JSON.parse(raw);
            if (typeof tok === 'string') { tok = JSON.parse(tok.trim()); }
            return (tok && typeof tok === 'object') ? tok : null;
        } catch (e) { return null; }
    }

    function firstEntry(root) {
        if (!root) { return null; }
        if (Array.isArray(root)) {
            for (var i = 0; i < root.length; i++) {
                if (root[i] && typeof root[i] === 'object' && !Array.isArray(root[i])) { return root[i]; }
            }
            return null;
        }
        return root;
    }

    // Returns { root, entry } — root may have grown from an object into an array.
    function findOrCreateEntry(root, scrnId) {
        if (root && !Array.isArray(root)) {
            var existing = String(root.scrnId || '').trim();
            if (!existing || existing.toUpperCase() === scrnId.toUpperCase()) { return { root: root, entry: root }; }
            root = [root];
        }
        if (Array.isArray(root)) {
            for (var i = 0; i < root.length; i++) {
                var e = root[i];
                if (e && typeof e === 'object' && !Array.isArray(e) &&
                    String(e.scrnId || '').trim().toUpperCase() === scrnId.toUpperCase()) {
                    return { root: root, entry: e };
                }
            }
            var added = {};
            root.push(added);
            return { root: root, entry: added };
        }
        var fresh = {};
        return { root: fresh, entry: fresh };
    }

    // Adds {"field","note":""} for fieldName — or finds the entry already there — and returns
    // the new text plus the exact span of that field's note, located by identity: a marker is
    // written into the target's note before serialising and found again afterwards, so the
    // caret can never resolve to another screen's entry or fall off the end of the box.
    //   caret   = just inside the note's opening quote
    //   selEnd  = end of the note's current value (== caret when the note is empty)
    function mergeField(text, scrnId, fieldName) {
        var root = parseNotes(text);
        var found = findOrCreateEntry(root, scrnId);
        root = found.root;
        var entry = found.entry;
        if (scrnId) { entry.scrnId = scrnId; }
        if (!Array.isArray(entry.fields)) { entry.fields = []; }

        var target = null;
        for (var i = 0; i < entry.fields.length; i++) {
            var f = entry.fields[i];
            var n = (f && typeof f === 'object') ? f.field : f;
            if (String(n || '').trim().toUpperCase() === fieldName.toUpperCase()) {
                if (!f || typeof f !== 'object') {
                    // A bare-string entry has no note to sit in: give it the shape the BO writes.
                    f = { field: String(n).trim(), note: '' };
                    entry.fields[i] = f;
                }
                target = f;
                break;
            }
        }
        var added = false;
        if (!target) {
            target = { field: fieldName, note: '' };
            entry.fields.push(target);
            added = true;
        }

        var MARK = '@@AIPAL_CARET@@';                 // plain ASCII: JSON.stringify leaves it alone
        var keep = (target.note === undefined || target.note === null) ? '' : String(target.note);
        target.note = MARK;
        var out = JSON.stringify(root, null, 2);       // same 2-space indent Newtonsoft writes
        var at = out.indexOf(MARK);
        if (at < 0) {
            return { text: out.split(MARK).join(''), caret: out.length, selEnd: out.length, added: added, ok: false };
        }
        var escKeep = JSON.stringify(keep).slice(1, -1);  // re-escape the old note, never splice raw
        out = out.slice(0, at) + escKeep + out.slice(at + MARK.length);
        return { text: out, caret: at, selEnd: at + escKeep.length, added: added, ok: true };
    }

    // The span of the first "note": "..." value that follows `from` INSIDE the same object —
    // null when a new object starts first (so a note in another entry is never taken).
    function noteSpanFrom(text, from) {
        var m = /"note"\s*:\s*"/g;
        m.lastIndex = from;
        var hit = m.exec(text);
        if (!hit) { return null; }
        if (text.slice(from, hit.index).indexOf('{') >= 0) { return null; }
        var start = hit.index + hit[0].length;
        var end = start;
        while (end < text.length && text.charAt(end) !== '"') {
            end += (text.charAt(end) === '\\') ? 2 : 1;
        }
        return { start: start, end: Math.min(end, text.length) };
    }

    // ---------------------------------------------------------------------------------------
    // where is the cursor: inside a "note" string, a "field" string, or plain text?
    // ---------------------------------------------------------------------------------------
    function contextAt(text, pos) {
        var before = text.slice(0, pos);
        // Inside a string value: an unclosed quote since the last "note"/"field" key.
        var m = /"(note|field)"\s*:\s*"((?:[^"\\]|\\.)*)$/.exec(before);
        if (m) {
            return { kind: m[1], start: pos - m[2].length, value: m[2] };
        }
        return { kind: 'other' };
    }

    // ---------------------------------------------------------------------------------------
    // popup
    // ---------------------------------------------------------------------------------------
    function ensurePopup() {
        if (popup) { return popup; }
        popup = document.createElement('div');
        popup.id = 'aipal_field_mention';
        popup.setAttribute('role', 'listbox');
        popup.style.cssText =
            'display:none;position:fixed;z-index:100000;min-width:280px;max-width:520px;' +
            'max-height:300px;overflow-y:auto;background:#fff;border:1px solid #cfc3d6;' +
            'border-radius:8px;box-shadow:0 6px 20px rgba(0,0,0,.22);font-size:13px;' +
            'font-family:inherit;padding:4px 0;';
        // mousedown, not click: a click lands after the textarea has already blurred.
        popup.addEventListener('mousedown', function (e) {
            var row = e.target.closest ? e.target.closest('[data-idx]') : null;
            e.preventDefault();
            if (row) { pick(parseInt(row.getAttribute('data-idx'), 10)); }
        });
        document.body.appendChild(popup);
        return popup;
    }

    function esc(s) {
        return String(s).replace(/[&<>"]/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c];
        });
    }

    function mark(s, q) {
        if (!q) { return esc(s); }
        var i = s.toLowerCase().indexOf(q.toLowerCase());
        if (i < 0) { return esc(s); }
        return esc(s.slice(0, i)) + '<b style="color:#7b4f9d">' + esc(s.slice(i, i + q.length)) + '</b>' + esc(s.slice(i + q.length));
    }

    function render(message) {
        var p = ensurePopup();
        var html = '';
        if (message) {
            html = '<div style="padding:8px 12px;color:#666">' + esc(message) + '</div>';
        } else {
            var items = active.items;
            for (var i = 0; i < items.length; i++) {
                var it = items[i];
                var selected = i === active.sel;
                var rowStyle = 'padding:6px 12px;cursor:pointer;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;' +
                               (selected ? 'background:#efe7f4;' : '');
                if (active.mode === 'field') {
                    html += '<div data-idx="' + i + '" style="' + rowStyle + '">' +
                            '<span>' + mark(it.desc || it.name, active.query) + '</span>' +
                            '<span style="color:#888;font-family:Consolas,monospace;font-size:12px;margin-left:10px">' + mark(it.name, active.query) + '</span>' +
                            '</div>';
                } else {
                    html += '<div data-idx="' + i + '" style="' + rowStyle + '">' +
                            '<span style="font-weight:600">' + (it.name ? mark(it.name, active.query) : '<i>(no note)</i>') + '</span>' +
                            '<span style="color:#888;margin-left:10px">' + esc(it.desc) + '</span>' +
                            '</div>';
                }
            }
            if (!items.length) {
                html = '<div style="padding:8px 12px;color:#666">No match — keep typing, or press Esc</div>';
            }
        }
        p.innerHTML = html;
        p.style.display = 'block';
        place();
        var selRow = p.querySelector('[data-idx="' + active.sel + '"]');
        if (selRow && selRow.scrollIntoView) { selRow.scrollIntoView({ block: 'nearest' }); }
    }

    function hide() {
        if (popup) { popup.style.display = 'none'; }
        active = null;
    }

    // Pixel position of the caret: a hidden mirror of the textarea laid out with the same
    // font and width, text up to the caret, then a marker span.
    function caretXY(ta, pos) {
        var cs = getComputedStyle(ta);
        var div = document.createElement('div');
        var props = ['fontFamily', 'fontSize', 'fontWeight', 'fontStyle', 'letterSpacing', 'lineHeight',
                     'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft', 'borderTopWidth',
                     'borderRightWidth', 'borderBottomWidth', 'borderLeftWidth', 'boxSizing', 'tabSize'];
        for (var i = 0; i < props.length; i++) { div.style[props[i]] = cs[props[i]]; }
        div.style.cssText += 'position:absolute;visibility:hidden;top:0;left:-9999px;white-space:pre-wrap;' +
                             'word-wrap:break-word;overflow:hidden;width:' + ta.clientWidth + 'px;';
        div.textContent = ta.value.slice(0, pos);
        var span = document.createElement('span');
        span.textContent = ta.value.slice(pos, pos + 1) || '.';
        div.appendChild(span);
        document.body.appendChild(div);
        var rect = ta.getBoundingClientRect();
        var x = rect.left + span.offsetLeft - ta.scrollLeft;
        var y = rect.top + span.offsetTop - ta.scrollTop;
        var lh = parseFloat(cs.lineHeight) || (parseFloat(cs.fontSize) * 1.3) || 18;
        document.body.removeChild(div);
        return { x: x, y: y, lineHeight: lh };
    }

    function place() {
        if (!active || !popup) { return; }
        if (!document.body.contains(active.textarea)) { hide(); return; }   // the box was rebuilt under us
        var c = caretXY(active.textarea, active.textarea.selectionStart);
        var w = popup.offsetWidth, h = popup.offsetHeight;
        var x = Math.max(8, Math.min(c.x, window.innerWidth - w - 8));
        var y = c.y + c.lineHeight + 4;
        if (y + h > window.innerHeight - 8) { y = Math.max(8, c.y - h - 4); }
        popup.style.left = x + 'px';
        popup.style.top = y + 'px';
    }

    // ---------------------------------------------------------------------------------------
    // filtering
    // ---------------------------------------------------------------------------------------
    function filterFields(all, q) {
        var query = q.toLowerCase();
        if (!query) { return all.slice(0, MAX_ROWS); }
        var starts = [], descStarts = [], contains = [];
        for (var i = 0; i < all.length; i++) {
            var n = all[i].name.toLowerCase(), d = (all[i].desc || '').toLowerCase();
            if (n.indexOf(query) === 0) { starts.push(all[i]); }
            else if (d.indexOf(query) === 0) { descStarts.push(all[i]); }
            else if (n.indexOf(query) >= 0 || d.indexOf(query) >= 0) { contains.push(all[i]); }
        }
        return starts.concat(descStarts, contains).slice(0, MAX_ROWS);
    }

    function filterNotes(all, q) {
        var query = q.toLowerCase().trim();
        if (!query) { return all; }
        var out = [];
        for (var i = 0; i < all.length; i++) {
            if (all[i].name.indexOf(query) >= 0 || all[i].desc.toLowerCase().indexOf(query) >= 0) { out.push(all[i]); }
        }
        return out;
    }

    function notePhrases(srcType) {
        var list = NOTE_PHRASES[srcType] || NOTE_PHRASES.CALENDAR;
        var out = [];
        for (var i = 0; i < list.length; i++) { out.push({ name: list[i][0], desc: list[i][1] }); }
        return out;
    }

    // ---------------------------------------------------------------------------------------
    // opening / updating / picking
    // ---------------------------------------------------------------------------------------
    async function openField(ta, host, anchor) {
        var instanceId = instanceIdOf(host);
        active = { textarea: ta, host: host, mode: 'field', anchor: anchor, items: [], sel: 0,
                   query: '', instanceId: instanceId, all: [] };
        render('Loading fields…');

        var scrnId = await currentScrnId(instanceId, ta.value);
        if (!active || active.textarea !== ta || active.mode !== 'field') { return; }
        if (!scrnId) {
            render('Pick the screen first (Select Screens button) — the field list belongs to a screen.');
            active.all = null;
            return;
        }
        active.scrnId = scrnId;
        var all = await loadFields(instanceId, scrnId);
        if (!active || active.textarea !== ta || active.mode !== 'field') { return; }
        if (all === null) { return; }          // another open() is already fetching this list
        if (!all.length) {
            render('Could not load the fields for ' + scrnId + ' — press Esc and try again.');
            active.all = null;
            return;
        }
        active.all = all;
        update();
    }

    function openNote(ta, host, anchor, srcType) {
        active = { textarea: ta, host: host, mode: 'note', anchor: anchor, items: [], sel: 0,
                   query: '', instanceId: instanceIdOf(host), all: notePhrases(srcType) };
        update();
    }

    // Re-read the query (text between the anchor and the caret) and redraw.
    function update() {
        if (!active) { return; }
        var ta = active.textarea;
        var pos = ta.selectionStart;
        if (pos < active.anchor) { hide(); return; }
        var q = ta.value.slice(active.anchor, pos);
        if (/[\n"]/.test(q)) { hide(); return; }         // left the token / the string
        active.query = q;
        if (active.all === null) { return; }             // a message is showing; keep it
        active.items = active.mode === 'field' ? filterFields(active.all, q) : filterNotes(active.all, q);
        active.sel = 0;
        render();
    }

    function pick(idx) {
        if (!active || !active.items[idx]) { return; }
        var it = active.items[idx];
        var ta = active.textarea;
        var host = active.host;
        var mode = active.mode;
        var anchor = active.anchor;
        var instanceId = active.instanceId;
        var scrnId = active.scrnId || '';
        hide();

        var text = ta.value;
        // The caret may have been moved with Home/End/arrow keys since the last input event
        // (no input fires for a caret move), so do not trust it as the end of the token:
        // clamp back to the anchor and run forward to where the token really stops.
        var end = Math.max(ta.selectionEnd, anchor);
        var stop = (mode === 'field') ? /[^A-Za-z0-9_]/ : /["\n]/;
        while (end < text.length && !stop.test(text.charAt(end))) { end++; }

        if (mode === 'note') {
            // Replace the note typed so far (anchor .. end) with the phrase.
            var next = text.slice(0, anchor) + it.name + text.slice(end);
            setText(ta, host, next, anchor + it.name.length);
            return;
        }

        // FIELD mode. The token to remove is "@query" (anchor-1 .. end).
        var tokenStart = anchor - 1;
        var ctx = contextAt(text, tokenStart);
        if (ctx.kind === 'field') {
            // Cursor was inside "field": "..." — just put the name there, then find THIS
            // entry's note by searching forward from the spot just edited.
            var endQ = text.indexOf('"', end);
            if (endQ < 0) { endQ = end; }
            var replaced = text.slice(0, ctx.start) + it.name + text.slice(endQ);
            var after = ctx.start + it.name.length;
            var span = noteSpanFrom(replaced, after);
            if (span) {
                setText(ta, host, replaced, span.start, span.end);
                afterInsert(ta, host, instanceId, span.start);
            } else {
                setText(ta, host, replaced, after);
            }
            return;
        }

        var stripped = text.slice(0, tokenStart) + text.slice(end);
        if (parseNotes(stripped) || !stripped.trim()) {
            var merged = mergeField(stripped, scrnId, it.name);
            setText(ta, host, merged.text, merged.caret, merged.selEnd);
            if (merged.ok) { afterInsert(ta, host, instanceId, merged.caret); }
        } else {
            // Not valid JSON right now (mid-edit): drop the snippet in where the @ was and
            // leave the surrounding text alone. The BO's own check will flag the JSON if
            // it is still broken on change.
            var snippet = '{ "field": ' + JSON.stringify(it.name) + ', "note": "" }';
            var inserted = stripped.slice(0, tokenStart) + snippet + stripped.slice(tokenStart);
            var caret = tokenStart + snippet.length - 3;
            setText(ta, host, inserted, caret);
            afterInsert(ta, host, instanceId, caret);
        }
    }

    // After a field lands: the cursor is inside its note, so offer the note phrases. With an
    // existing note selected the anchor is the note's start, so a pick replaces it.
    function afterInsert(ta, host, instanceId, noteStart) {
        var srcType = srcTypeOf(instanceId);
        setTimeout(function () {
            if (document.activeElement !== ta) { return; }
            openNote(ta, host, noteStart != null ? noteStart : ta.selectionStart, srcType);
        }, 0);
    }

    // Writes the text into the <textarea> only. No 'change' here on purpose — see the header:
    // it is raised once, when the box loses focus (syncPending), which is when the platform
    // may safely rebuild the editor.
    function setText(ta, host, text, caret, selEnd) {
        ta.value = text;
        ta.focus();
        ta.setSelectionRange(caret, selEnd == null ? caret : selEnd);
        pending[host.id] = true;
        // Keep the caret in view.
        var c = caretXY(ta, caret);
        var rect = ta.getBoundingClientRect();
        if (c.y < rect.top || c.y + c.lineHeight > rect.bottom) {
            ta.scrollTop += (c.y - rect.top) - rect.height / 2;
        }
    }

    // Hand what this script wrote to the platform: a native 'change' makes DevExtreme raise
    // onValueChanged with an event (its own value option still holds the old text, so it does
    // fire), DXHelper forwards it to Blazor, and the BO's RSRV_CHAR_4_onchange runs.
    function syncPending(ta, host) {
        if (!pending[host.id]) { return; }
        delete pending[host.id];
        ta.dispatchEvent(new Event('change', { bubbles: true }));
    }

    // ---------------------------------------------------------------------------------------
    // events (delegated, so re-renders and re-opens of the screen need nothing)
    // ---------------------------------------------------------------------------------------
    document.addEventListener('keydown', function (e) {
        if (!hostOf(e.target)) { return; }
        if (!active || active.textarea !== e.target) { return; }

        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            if (!active.items.length) { return; }
            e.preventDefault(); e.stopPropagation();
            var n = active.items.length;
            active.sel = (active.sel + (e.key === 'ArrowDown' ? 1 : n - 1)) % n;
            render();
        } else if (e.key === 'Enter' || e.key === 'Tab') {
            if (!active.items.length) { hide(); return; }
            e.preventDefault(); e.stopPropagation();
            pick(active.sel);
        } else if (e.key === 'Escape') {
            e.preventDefault(); e.stopPropagation();
            hide();
        }
    }, true);

    // Caret moves that fire no input event: close the list once the caret leaves the token.
    document.addEventListener('keyup', function (e) {
        if (!active || active.textarea !== e.target) { return; }
        if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight' && e.key !== 'Home' &&
            e.key !== 'End' && e.key !== 'PageUp' && e.key !== 'PageDown') { return; }
        var pos = e.target.selectionStart;
        var limit = active.anchor + (active.mode === 'field' ? active.query.length : Infinity);
        if (pos < active.anchor || pos > limit) { hide(); }
    }, true);

    document.addEventListener('input', function (e) {
        var host = hostOf(e.target);
        if (!host) { return; }
        var ta = e.target;
        if (ta.readOnly || ta.disabled) { return; }

        if (active && active.textarea === ta) {
            update();
            if (active) { return; }
        }

        // Just typed an @ ?
        var pos = ta.selectionStart;
        if (e.inputType && e.inputType.indexOf('insert') !== 0) { return; }
        if (pos < 1 || ta.value.charAt(pos - 1) !== '@') { return; }

        var srcType = srcTypeOf(instanceIdOf(host));
        if (srcType !== 'CALENDAR' && srcType !== 'SCREEN_ACTION') { return; }

        var ctx = contextAt(ta.value, pos - 1);
        if (ctx.kind === 'note') {
            // @ inside a note: drop the @ and offer the phrases for what is typed so far.
            var without = ta.value.slice(0, pos - 1) + ta.value.slice(pos);
            setText(ta, host, without, pos - 1);
            openNote(ta, host, ctx.start, srcType);
        } else {
            openField(ta, host, pos);
        }
    }, true);

    // A change the user caused (typed, then left the box) carries the whole text, so nothing
    // of ours is outstanding any more.
    document.addEventListener('change', function (e) {
        var host = hostOf(e.target);
        if (host) { delete pending[host.id]; }
    }, true);

    document.addEventListener('focusout', function (e) {
        var host = hostOf(e.target);
        if (host) { syncPending(e.target, host); }
        if (!active || active.textarea !== e.target) { return; }
        clearTimeout(blurTimer);
        blurTimer = setTimeout(function () {
            if (active && document.activeElement !== active.textarea) { hide(); }
        }, 150);
    }, true);

    document.addEventListener('mousedown', function (e) {
        if (!active) { return; }
        if (popup && popup.contains(e.target)) { return; }
        if (e.target === active.textarea) { return; }
        hide();
    }, true);

    document.addEventListener('scroll', function () { if (active) { place(); } }, true);
    window.addEventListener('resize', function () { if (active) { place(); } });

    // A click that moves the caret out of the token closes the list.
    document.addEventListener('click', function (e) {
        if (active && active.textarea === e.target) { update(); }
    }, true);

    // Pure helpers, exposed for testing only.
    window.__aipalFieldMention = { parseNotes: parseNotes, mergeField: mergeField, contextAt: contextAt,
                                   noteSpanFrom: noteSpanFrom, findOrCreateEntry: findOrCreateEntry };
})();

/* ============================================================================================
   Settings warning badge (moved here from MecWise.Blazor.DXHelper.js on 1-Sep-2026)

   A red glow + hoverable "!" badge on a settings box whose text could not be fully read.
   message = "" clears it. The explanation lives ON the box that is wrong: a warning toast is
   covered by the platform's own "Saved" toast within a second, and a modal interrupts typing.
   The tooltip is a styled element rather than the native title attribute — the native one is
   tiny, unwrapped and slow to appear.

   Called by the BO (AGENTIC_AI_BLZ_DETL.cs) with Session.ExecJSAsync("_aipalSettingsWarning",
   elementId, message) from AfterRenderAsync and the two boxes' onchange/onblur. It is a plain
   global on purpose: ExecJSAsync resolves the name on window. Defined OUTSIDE the armed-guard
   above so it exists no matter how many times the include tag is re-added, and it survives the
   tag being removed (the platform clears the screen's script tags on every open — removing a
   <script> element never undefines what it declared).

   Load order: the platform loads INCLUDE_FILES (and awaits their onload) inside
   InitScrnDefAsync, BEFORE the BO screen object is even created, so the BO's first
   AfterRenderAsync can never run ahead of this definition.
   ============================================================================================ */
function _aipalSettingsWarning(elementId, message) {
    var el = document.getElementById(elementId);
    if (!el) { return; }

    // DevExpress editors wrap the real input; glow the visible wrapper when there is one.
    var host = (el.closest && el.closest('.dx-texteditor')) || el;
    var badgeId = elementId + '__aipal_warn';
    var badge = document.getElementById(badgeId);
    var tip = document.getElementById(badgeId + '_tip');

    if (!message) {
        if (badge) { badge.remove(); }
        if (tip) { tip.remove(); }
        if (host._aipalOldBoxShadow !== undefined) {
            host.style.boxShadow = host._aipalOldBoxShadow;
            delete host._aipalOldBoxShadow;
        }
        return;
    }

    if (host._aipalOldBoxShadow === undefined) {
        host._aipalOldBoxShadow = host.style.boxShadow || '';
    }
    host.style.boxShadow = '0 0 0 2px #dc3545, 0 0 8px 2px rgba(220,53,69,.45)';

    var parent = host.parentElement || host;
    if (getComputedStyle(parent).position === 'static') {
        parent.style.position = 'relative';
    }

    if (!badge) {
        badge = document.createElement('span');
        badge.id = badgeId;
        // Inset from the corner and clear of the textarea's scrollbar.
        badge.style.cssText =
            'position:absolute;top:10px;right:28px;z-index:30;width:22px;height:22px;' +
            'border-radius:50%;background:#dc3545;color:#fff;font-weight:700;font-size:14px;' +
            'line-height:22px;text-align:center;cursor:help;user-select:none;' +
            'box-shadow:0 1px 4px rgba(0,0,0,.35);';
        badge.textContent = '!';
        parent.appendChild(badge);
    }
    if (!tip) {
        tip = document.createElement('div');
        tip.id = badgeId + '_tip';
        tip.style.cssText =
            'display:none;position:absolute;top:40px;right:16px;z-index:31;max-width:460px;' +
            'background:#3a2b40;color:#fff;padding:10px 14px;border-radius:8px;' +
            'font-size:13px;line-height:1.55;text-align:left;white-space:normal;' +
            'box-shadow:0 4px 14px rgba(0,0,0,.3);';
        parent.appendChild(tip);
        badge.addEventListener('mouseenter', function () { tip.style.display = 'block'; });
        badge.addEventListener('mouseleave', function () { tip.style.display = 'none'; });
    }
    tip.textContent = message;   // textContent, never innerHTML — the message quotes admin input
}

/* ============================================================================================
   aiTrain — the Training data panel (added 22 Oct 2026)

   A row of Source Type "Training data" (TRAIN) holds one use case's AI settings for the
   Labelling module: the filter, GPT's first boxes, what each defect looks like, the rest of
   GPT's instructions, the question sent with each tile, and the training settings. The BO
   (AGENTIC_AI_BLZ_DETL.cs) gets what to show from the Labelling module
   (LABELLING_BLZ.GetTrainingSettings) and calls, through Session.ExecJSAsync:
     aiTrain.mount(elementId, owner, dataJson, rowJson)  draw the panel into the Literal LIT_TRAIN_SET
     aiTrain.isMounted(elementId, owner)                 after a redraw: put it back, keeping edits
     aiTrain.read(elementId, owner)                      Save: the settings as the row keeps them (JSON)
     aiTrain.readClasses(elementId, owner)               Save: the defect list for Manage classes, "" if unchanged
     aiTrain.classesSaved(elementId, owner, classesJson) Save put the list into Manage classes
     aiTrain.rowSaved(elementId, owner, cloudOk)         the row is saved: its use case can't change any more
     aiTrain.status(elementId, owner, text, kind)        one line at the top ("ok" or "warn")
     aiTrain.note(elementId, text)                       one line of text instead of the panel
   owner is one per screen object, so unsaved edits never carry over to another row. The Literal's
   own content belongs to Blazor and is never touched: the panel is one element added beside it.
   Everything is drawn with textContent, never innerHTML (names and prompts are admin input).
   The row keeps the settings in TRAIN_SETTINGS; the Labelling module checks them on Save and
   writes them to the cloud file the label runs read (config/<use case>.json).
   The defect cards are the use case's Manage classes list: defects can be added, renamed,
   recoloured and removed here, and Save puts the list back into Manage classes (SaveClasses) before
   the row is kept. A defect that boxes already use is switched off instead of removed.
   "＋ New use case" starts a use case here (its code, a starter prompt, its defects); Save creates its
   Manage classes list and its cloud file. One Training data row per use case: a use case another row
   keeps can't be picked on a new row (the data's currentRow is this row's key).
   History (23 Oct 2026), next to the cloud file's line: the file's last versions (the use case's
   history from GetTrainingSettings: the live file, then the newest backups), each with when, who and
   what it changed. "Roll back to this" puts a version's wording and switches into the form, with one
   step of Undo; Save makes them live as usual. The defect list stays as Manage classes has it, and so
   do photos per run, epochs and the model in use (they aren't in the cloud file).
   Names and guides (27 Oct 2026, the user's pick from the prototype): no "photo" in the panel (tabs Filter,
   Labelling, Training; Filter question, Filter before labelling, Cut into tiles; "image" where a sentence needs a
   word). A field's guide sits behind a "?" beside its name (hover, keyboard or a tap), and only the fields whose name
   alone can't tell the cost or the effect have one: Filter question, the two switches, Box size, Model in use.
   Which AIs (16 Nov 2026, the user's design from the 3-AI prototype): "AIs draw first boxes" (was GPT's) and, while it is
   on, a small table of the AIs - each a model from GetTrainingSettings' aiModels and a Zoom tick - with what a photo
   costs. The row keeps them as "ais": [{model, zoom}]; a row without them is GPT alone. "Instructions for the AIs" are
   shared by every AI (the cloud job adjusts the technical parts for each).
   ============================================================================================ */
(function () {
    var CSS_ID = "aitrain-css-2";   // 2 (23 Nov 2026): Models to train
    var FORMAT = "mecwise-training-settings/1";
    var NUMBERS = { one: 1, two: 2, three: 3, four: 4, five: 5, six: 6, seven: 7, eight: 8, nine: 9, ten: 10 };
    var states = window.__aiTrainStates = window.__aiTrainStates || {};   // elementId -> state; kept if this file loads again

    var CSS = [
        ".at-panel { display:grid; gap:12px; font-size:13px; color:#24212b; padding:4px 0 8px; }",
        ".at-row { display:flex; flex-wrap:wrap; gap:8px 16px; align-items:center; }",
        ".at-box { border:1px solid #dcd6e4; border-radius:4px; padding:4px 9px; min-width:240px; max-width:100%; background:#fff; display:grid; }",
        ".at-box > span { font-size:10.5px; color:#686272; }",
        ".at-box select { border:0; padding:2px 0; font:inherit; background:transparent; color:#24212b; }",
        ".at-hint, .at-fld small { font-size:11.5px; color:#686272; }",
        ".at-status { font-size:12.5px; border-radius:4px; padding:8px 10px; background:#e8f4ec; border:1px solid #bfe0ca; color:#22412f; }",
        ".at-status.warn, .at-warn { background:#fff5dd; border:1px solid #f2dca5; color:#7a5200; border-radius:4px; padding:8px 10px; font-size:12.5px; }",
        ".at-sub { display:flex; flex-wrap:wrap; gap:4px; border-bottom:1px solid #dcd6e4; }",
        ".at-sub button { font:inherit; font-size:12.5px; color:#686272; padding:8px 11px; border:0; border-radius:4px 4px 0 0; background:none; cursor:pointer; }",
        ".at-sub button.on { color:var(--epf-primary-color, #6A3EA1); background:#efe8f7; font-weight:500; }",
        ".at-form { display:grid; gap:14px; padding:4px 2px; }",
        ".at-fld { display:grid; gap:4px; min-width:0; }",
        ".at-lbl { font-size:12px; font-weight:500; }",
        ".at-inp { width:100%; box-sizing:border-box; border:1px solid #dcd6e4; border-radius:4px; padding:7px 9px; font:inherit; font-size:13px; background:#fff; color:#24212b; }",
        ".at-inp:disabled { background:#f6f3fa; color:#686272; }",
        "textarea.at-inp { resize:vertical; line-height:1.45; }",
        ".at-mono { font-family:Consolas, 'Roboto Mono', monospace; font-size:11.5px; line-height:1.5; }",
        ".at-num { width:110px; }",
        ".at-toggle { display:inline-flex; border:1px solid #dcd6e4; border-radius:4px; overflow:hidden; width:max-content; }",
        ".at-toggle button { font:inherit; font-size:12.5px; padding:6px 14px; border:0; background:#fff; color:#686272; cursor:pointer; }",
        ".at-toggle button[aria-pressed='true'] { background:var(--epf-primary-color, #6A3EA1); color:#fff; }",
        ".at-toggle button:disabled { cursor:default; }",
        ".at-gets { border:1px solid #dcd6e4; border-radius:4px; background:#f6f3fa; padding:9px 11px; display:grid; gap:8px; font-family:Consolas, monospace; font-size:11.5px; line-height:1.55; white-space:pre-wrap; overflow-wrap:anywhere; }",
        ".at-gets .fixed { color:#686272; }",
        ".at-gets .mine { border-left:3px solid var(--epf-primary-color, #6A3EA1); padding-left:8px; }",
        ".at-gets .photo { color:#8e879a; font-style:italic; font-family:inherit; font-size:12px; }",
        ".at-defects { display:grid; gap:8px; }",
        ".at-defect { border:1px solid #dcd6e4; border-radius:4px; padding:8px; display:grid; gap:6px; background:#fff; }",
        ".at-dtop { display:flex; flex-wrap:wrap; align-items:center; gap:8px; font-weight:500; }",
        ".at-dot { width:14px; height:14px; border-radius:50%; display:inline-block; flex:none; }",
        ".at-swatch { width:30px; height:30px; padding:2px; border:1px solid #dcd6e4; border-radius:4px; background:#fff; cursor:pointer; flex:none; }",
        ".at-swatch:disabled { cursor:default; }",
        ".at-dname { flex:1 1 220px; width:auto; min-width:0; font-weight:500; }",
        ".at-x { font:inherit; font-size:14px; line-height:1; color:#686272; background:none; border:1px solid transparent; border-radius:4px; padding:6px 8px; cursor:pointer; flex:none; margin-left:auto; }",
        ".at-x:hover:not(:disabled) { border-color:#dcd6e4; color:#b42318; }",
        ".at-x:disabled { cursor:default; opacity:.5; }",
        ".at-add { font:inherit; font-size:12.5px; color:var(--epf-primary-color, #6A3EA1); background:#fff; border:1px dashed #cbbfe0; border-radius:4px; padding:8px 12px; cursor:pointer; width:max-content; }",
        ".at-add:disabled { cursor:default; opacity:.5; }",
        ".at-undo { font-size:12.5px; color:#24212b; background:#f6f3fa; border:1px solid #dcd6e4; border-radius:4px; padding:7px 10px; display:flex; flex-wrap:wrap; gap:4px 10px; align-items:center; }",
        ".at-instr summary { cursor:pointer; font-size:12px; font-weight:500; }",
        ".at-instr summary span { font-weight:400; color:#686272; }",
        ".at-link { font:inherit; font-size:11.5px; color:var(--epf-primary-color, #6A3EA1); background:none; border:0; padding:0; cursor:pointer; text-decoration:underline; }",
        ".at-pp { background:#f6f3fa; border:1px solid #dcd6e4; border-radius:4px; padding:9px 11px; max-height:420px; overflow:auto; font-family:Consolas, monospace; font-size:11.5px; line-height:1.55; overflow-wrap:anywhere; }",
        ".at-pp span { display:block; min-height:1.55em; white-space:pre-wrap; }",
        ".at-pp .d { background:#fff5dd; border-left:3px solid #7a5200; padding-left:6px; }",
        ".at-ro { font-size:13px; padding:7px 9px; border:1px solid #dcd6e4; border-radius:4px; background:#f6f3fa; width:max-content; max-width:100%; }",
        ".at-newuc { border:1px solid #cbbfe0; border-radius:4px; background:#f6f3fa; padding:10px; display:grid; gap:8px; max-width:640px; }",
        ".at-newuc .at-row { gap:8px; }",
        ".at-newuc input { width:180px; text-transform:uppercase; }",
        ".at-btn { font:inherit; font-size:12.5px; font-weight:500; color:#fff; background:var(--epf-primary-color, #6A3EA1); border:0; border-radius:4px; padding:7px 14px; cursor:pointer; }",
        ".at-btn:disabled { opacity:.45; cursor:default; }",
        ".at-upload { font-size:12.5px; border-radius:4px; padding:8px 10px; background:#eef4fb; border:1px solid #c9dbf0; color:#1f456b; }",
        ".at-upload code { font-family:Consolas, 'Roboto Mono', monospace; font-size:12px; }",
        ".at-hist { border:1px solid #dcd6e4; border-radius:4px; background:#fff; padding:10px 12px; display:grid; gap:8px; max-width:900px; }",
        ".at-hist-head { display:flex; flex-wrap:wrap; gap:6px 16px; align-items:center; justify-content:space-between; }",
        ".at-hv { border-top:1px solid #ece8f1; padding-top:8px; display:grid; gap:4px; }",
        ".at-hv-top { display:flex; flex-wrap:wrap; gap:4px 10px; align-items:center; }",
        ".at-hv-when { font-weight:500; }",
        ".at-hv-live { font-size:11px; font-weight:500; color:#22412f; background:#e8f4ec; border:1px solid #bfe0ca; border-radius:10px; padding:1px 8px; }",
        ".at-hv-list { margin:0; padding-left:18px; font-size:12.5px; line-height:1.5; }",
        ".at-hv-btn { font:inherit; font-size:12px; color:var(--epf-primary-color, #6A3EA1); background:#fff; border:1px solid #cbbfe0; border-radius:4px; padding:4px 10px; cursor:pointer; margin-left:auto; }",
        ".at-hv-btn:disabled { opacity:.45; cursor:default; }",
        ".at-pair { display:grid; grid-template-columns:repeat(2, minmax(0, 1fr)); gap:14px 28px; align-items:start; }",
        "@media (max-width:700px) { .at-pair { grid-template-columns:minmax(0, 1fr); } }",
        ".at-lblrow { display:flex; align-items:center; gap:1px; min-width:0; }",
        ".at-qw { position:relative; display:inline-flex; }",
        ".at-q { width:22px; height:22px; padding:0; border:0; border-radius:50%; background:none; display:inline-grid; place-items:center; cursor:help; }",
        ".at-q i { width:14px; height:14px; border-radius:50%; background:#77727f; color:#fff; font:700 10px/14px Roboto, Arial, sans-serif; font-style:normal; text-align:center; }",
        ".at-q:hover i, .at-q.on i { background:var(--epf-primary-color, #6A3EA1); }",
        ".at-tip { position:absolute; top:calc(100% + 2px); left:0; z-index:30; width:max-content; max-width:min(340px, 80vw); background:#24212b; color:#fff; font-size:12px; font-weight:400; line-height:1.45; padding:8px 10px; border-radius:4px; box-shadow:0 6px 18px rgba(36,33,43,.25); white-space:normal; text-align:left; }",
        // Which AIs draw boxes (16 Nov 2026): a small grid, headings once, a Zoom tick per AI
        ".at-ais { display:grid; grid-template-columns:20px minmax(0, 1fr) 64px 32px; gap:6px 10px; align-items:center; max-width:600px; }",
        ".at-ais .at-ai-line { display:contents; }",
        ".at-ais .hd { font-size:11.5px; font-weight:500; color:#686272; }",
        ".at-ais .c, .at-ais .no, .at-ais .z { text-align:center; }",
        ".at-ais .hz { display:flex; align-items:center; justify-content:center; }",
        ".at-ais .no { font-size:12.5px; color:#686272; }",
        ".at-ais .z input { width:16px; height:16px; margin:0; accent-color:var(--epf-primary-color, #6A3EA1); cursor:pointer; vertical-align:middle; }",
        ".at-ais .z input:disabled { cursor:default; }",
        ".at-ais .at-x { margin-left:0; }",
        ".at-ai-sel { width:100%; height:34px; box-sizing:border-box; border:1px solid #dcd6e4; border-radius:4px; padding:0 8px; font:inherit; font-size:13px; color:#24212b; background:#fff; }",
        ".at-ai-sel:disabled { background:#f6f3fa; color:#686272; }",
        ".at-cost { font-size:12.5px; color:#686272; }",
        // Models to train (23 Nov 2026): one line per model the robot can train, ticked = trained in every run
        ".at-mwrap { display:grid; gap:8px; max-width:820px; }",
        ".at-models { display:grid; gap:6px; }",
        ".at-model { display:grid; grid-template-columns:18px minmax(170px, max-content) minmax(0, 1fr) max-content; gap:4px 12px; align-items:center; border:1px solid #dcd6e4; border-radius:4px; padding:8px 10px; background:#fff; cursor:pointer; margin:0; font-weight:400; }",
        ".at-model.on { border-color:#cbbfe0; background:#f6f3fa; }",
        ".at-model.ro { cursor:default; }",
        ".at-model input { width:16px; height:16px; margin:0; accent-color:var(--epf-primary-color, #6A3EA1); cursor:pointer; }",
        ".at-mname { display:inline-flex; align-items:center; gap:7px; font-size:13px; }",
        ".at-mdot { width:10px; height:10px; border-radius:2px; display:inline-block; flex:none; }",
        ".at-mabout { font-size:12px; color:#686272; }",
        ".at-mchips { display:inline-flex; gap:6px; }",
        ".at-chip { font-size:11px; color:#4a4352; background:#fff; border:1px solid #dcd6e4; border-radius:10px; padding:1px 8px; white-space:nowrap; }",
        ".at-new { font-size:10.5px; font-weight:500; color:#7a5200; background:#fff5dd; border:1px solid #f2dca5; border-radius:10px; padding:0 7px; }",
        ".at-msum { font-size:12.5px; color:#4a4352; }",
        ".at-msum.bad { color:#b42318; }",
        "@media (max-width:760px) { .at-model { grid-template-columns:18px minmax(0, 1fr); } .at-mabout, .at-mchips { grid-column:2; } }"
    ].join("\n");
    var NEW_UC = "__new__";   // the Use case list's "＋ New use case…"

    function css() {
        if (!document.getElementById(CSS_ID)) {
            var s = document.createElement("style");
            s.id = CSS_ID;
            s.textContent = CSS;
            document.head.appendChild(s);
        }
    }

    function el(tag, attrs, kids) {
        var e = document.createElement(tag);
        attrs = attrs || {};
        Object.keys(attrs).forEach(function (k) {
            var v = attrs[k];
            if (v === null || v === undefined || v === false) return;
            if (k === "cls") e.className = v;
            else if (k === "text") e.textContent = v;
            else if (k === "value") e.value = v;
            else if (k.indexOf("on") === 0) e.addEventListener(k.substring(2), v);
            else e.setAttribute(k, v === true ? "" : v);
        });
        (kids || []).forEach(function (c) {
            if (c === null || c === undefined || c === false) return;
            e.appendChild(typeof c === "string" ? document.createTextNode(c) : c);
        });
        return e;
    }
    function parse(json) { try { return json ? JSON.parse(json) : null; } catch (x) { return null; } }
    function copy(o) { return JSON.parse(JSON.stringify(o)); }
    function oneLine(s) { return String(s || "").replace(/\s*[\r\n]+\s*/g, " ").trim(); }
    function toInt(v) { var n = parseInt(v, 10); return isNaN(n) ? 0 : n; }
    function safeColour(c) { return /^#[0-9A-Fa-f]{6}$/.test(c || "") ? c : "#999999"; }
    // Manage classes' colours (LABELLING_BLZ.Palette), and its rule for a code: letters, digits, _ and -, at most 50.
    var PALETTE = ["#00C8FF", "#FFE800", "#FF3B30", "#2E62A8", "#E07A3A", "#1F8A70", "#6E45A8", "#D6409F", "#8BC34A", "#8A8F98"];
    function codeOf(name) { return String(name || "").trim().toLowerCase().replace(/[^a-z0-9]+/g, "_").replace(/^_+|_+$/g, "").slice(0, 50); }

    // The settings in the row's shape, with every key present.
    function normalise(f) {
        f = f || {};
        return {
            format: FORMAT,
            useCase: String(f.useCase || ""),
            filterOn: !!f.filterOn,
            question: String(f.question || ""),
            alsoLeaveOut: Array.isArray(f.alsoLeaveOut) ? f.alsoLeaveOut.map(String) : [],
            gptBoxes: f.gptBoxes !== false,
            photosPerRun: f.photosPerRun === undefined ? 20 : toInt(f.photosPerRun),
            looks: Array.isArray(f.looks) ? f.looks.map(function (l) { return { code: String(l.code || ""), look: String(l.look || "") }; }) : [],
            instructions: String(f.instructions || ""),
            tileQuestion: String(f.tileQuestion || ""),
            epochs: f.epochs === undefined ? 100 : toInt(f.epochs),
            modelInUse: String(f.modelInUse || ""),
            trainModels: Array.isArray(f.trainModels) && f.trainModels.length ? f.trainModels.map(String) : ["rfdetr-medium"],   // 23 Nov 2026
            boxMin: f.boxMin === undefined || f.boxMin === null ? 20 : toInt(f.boxMin),    // PADDY's, as the server's DefaultBoxMin/Max
            boxMax: f.boxMax === undefined || f.boxMax === null ? 650 : toInt(f.boxMax),
            plantCheck: f.plantCheck !== false,
            cut: f.cut === "whole" ? "whole" : "tiles",     // "Cut into tiles" (26 Oct 2026): off = each image whole
            ais: normAis(f.ais)                             // which AIs draw first boxes (16 Nov 2026)
        };
    }

    // Which AIs draw first boxes: [{model, zoom}] in order, each model once, at most MAX_AIS. A row saved before 16 Nov 2026
    // has none: GPT alone, without zoom - labelling as it was.
    var MAX_AIS = 5;
    function normAis(list) {
        var out = [], seen = {};
        (Array.isArray(list) ? list : []).forEach(function (a) {
            var id = String((a && a.model) || "").trim();
            if (!id || seen[id] || out.length >= MAX_AIS) return;
            seen[id] = true;
            out.push({ model: id, zoom: !!(a && a.zoom) });
        });
        return out.length ? out : [{ model: "gpt", zoom: false }];
    }

    // The other agent rows that keep this use case (one row per use case is the rule).
    function otherRows(st, u) {
        var me = (st.data && st.data.currentRow) || {};
        var same = function (r) {
            return String(r.docType || "").toUpperCase() === String(me.docType || "").toUpperCase() &&
                   String(r.deptCode || "").toUpperCase() === String(me.deptCode || "").toUpperCase() &&
                   String(r.runNo || "") === String(me.runNo || "") && String(r.lineNo || "") !== "" &&
                   Number(r.lineNo) === Number(me.lineNo);
        };
        return ((u && u.rows) || []).filter(function (r) { return !same(r); });
    }

    function useCaseOf(st) {
        var list = (st.data && st.data.useCases) || [];
        for (var i = 0; i < list.length; i++) if (list[i].useCase === st.form.useCase) return list[i];
        return null;
    }

    // A saved row shows its own settings (its use case can't change); a new row starts from a use case no other row
    // keeps, preferring one that has a cloud file. When every use case has its row, it opens ＋ New use case.
    function begin(st, row) {
        var list = (st.data && st.data.useCases) || [];
        if (row && row.format === FORMAT) {
            st.form = normalise(row);
            st.locked = true;
        } else {
            var free = list.filter(function (u) { return otherRows(st, u).length === 0; });
            var pick = free.filter(function (u) { return u.cloud && u.cloud.exists; })[0] || free[0];
            st.form = pick ? normalise(copy(pick.start)) : (list[0] ? normalise(copy(list[0].start)) : null);
            st.locked = false;
            st.addingUc = !pick && !(st.data && st.data.readOnly);
            if (st.addingUc && !st.form) st.form = normalise(copy((st.data && st.data.newStart) || {}));
        }
        resetClasses(st);
    }

    // The panel's own copy of the use case's Manage classes list, which the defect cards edit - all of it, switched-off
    // defects too, so saving it keeps them. origCode is the code as loaded ("" for a new defect, whose code follows its
    // name); a new defect keeps its description on itself until the list is saved, as its code can still change.
    function resetClasses(st) {
        var u = st.form ? useCaseOf(st) : null;
        st.classes = ((u && u.classes) || []).map(function (c) {
            return { code: String(c.code || ""), name: String(c.name || ""), colour: safeColour(c.colour).toUpperCase(), active: !!c.active,
                     used: toInt(c.used), origCode: String(c.code || ""), isNew: false, look: "" };
        });
        st.base = classesKey(st.classes);
        st.undo = null;
    }
    function classesKey(list) {
        return JSON.stringify(list.map(function (c) { return [c.code, c.name.trim(), c.colour.toUpperCase(), c.active]; }));
    }

    // Every description, as the row keeps them: the saved defects' (by code, in the prompt's order), then the new
    // defects' (in the list's order). A new defect's description replaces an old one under the same code.
    function allLooks(st) {
        var list = st.form.looks.map(function (l) { return { code: l.code, look: l.look }; });
        (st.classes || []).forEach(function (c) {
            if (!c.isNew || !c.code) return;
            for (var i = 0; i < list.length; i++) if (list[i].code === c.code) { list[i].look = c.look; return; }
            list.push({ code: c.code, look: c.look });
        });
        return list;
    }

    function attach(host, root) {
        Array.prototype.slice.call(host.children).forEach(function (c) {
            if (c !== root && c.classList && (c.classList.contains("at-panel") || c.classList.contains("at-note"))) host.removeChild(c);
        });
        if (!host.contains(root)) host.appendChild(root);
    }

    function mount(elementId, owner, dataJson, rowJson, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { mount(elementId, owner, dataJson, rowJson, tries + 1); }, 50);
            return false;
        }
        css();
        var st = states[elementId];
        if (!st || st.owner !== owner) {
            st = states[elementId] = { owner: owner, root: el("div", { cls: "at-panel" }), data: null, form: null, locked: false,
                                       sub: "filter", statusText: "", statusKind: "", preview: false, instrOpen: false };
        }
        var data = parse(dataJson);
        if (data) st.data = data;
        if (!st.form) begin(st, parse(rowJson));
        attach(host, st.root);
        render(st);
        return true;
    }

    function isMounted(elementId, owner) {
        var st = states[elementId], host = document.getElementById(elementId);
        if (!(st && st.owner === owner && host)) return false;
        if (!host.contains(st.root)) attach(host, st.root);
        return host.contains(st.root);
    }

    function read(elementId, owner) {
        var st = states[elementId];
        if (!st || st.owner !== owner || !st.form || !(st.data && st.data.ok)) return "";
        var f = st.form;
        return JSON.stringify({
            format: FORMAT,
            useCase: f.useCase,
            filterOn: !!f.filterOn,
            question: f.question,
            alsoLeaveOut: f.alsoLeaveOut.map(oneLine).filter(Boolean),
            gptBoxes: !!f.gptBoxes,
            photosPerRun: f.photosPerRun,
            looks: allLooks(st),
            instructions: f.instructions,
            tileQuestion: f.tileQuestion,
            epochs: f.epochs,
            modelInUse: f.modelInUse,
            trainModels: f.trainModels.slice(),
            boxMin: f.boxMin,
            boxMax: f.boxMax,
            plantCheck: f.plantCheck,
            cut: f.cut,
            ais: f.ais.map(function (a) { return { model: a.model, zoom: !!a.zoom }; })
        });
    }

    // The row is saved: its use case can't change any more, a new one is no longer new, and its cloud file (when
    // the save wrote it) is there.
    function rowSaved(elementId, owner, cloudOk) {
        var st = states[elementId];
        if (!st || st.owner !== owner || !st.form) return false;
        var u = useCaseOf(st);
        st.locked = true;
        st.rolled = null;
        if (u) {
            u.justCreated = !!u.isNew || !!u.justCreated;
            u.isNew = false;
            if (cloudOk) {
                u.cloud = { exists: true, modifiedText: "just now" };
                u.historyStale = true;      // History is as it was when the screen opened
            }
        }
        render(st);
        return true;
    }

    // Save: the defect list as Manage classes' SaveClasses takes it, when it was changed here; "" when it wasn't.
    function readClasses(elementId, owner) {
        var st = states[elementId];
        if (!st || st.owner !== owner || !st.form || !st.classes || !(st.data && st.data.ok)) return "";
        if (classesKey(st.classes) === st.base) return "";
        return JSON.stringify(st.classes.map(function (c) {
            return { code: c.code, name: c.name.trim(), colour: c.colour.toUpperCase(), active: c.active, origCode: c.origCode };
        }));
    }

    // Save put the list into Manage classes (classesJson: what SaveClasses gave back): it is the loaded list now, and
    // the new defects' descriptions join the others, after them.
    function classesSaved(elementId, owner, classesJson) {
        var st = states[elementId], saved = parse(classesJson);
        if (!st || st.owner !== owner || !st.form || !Array.isArray(saved)) return false;
        (st.classes || []).forEach(function (c) { if (c.isNew && c.code) setLook(st.form, c.code, c.look); });
        var u = useCaseOf(st);
        if (u) u.classes = saved;
        resetClasses(st);
        render(st);
        return true;
    }

    function status(elementId, owner, text, kind) {
        var st = states[elementId];
        if (!st || st.owner !== owner) return false;
        st.statusText = text || "";
        st.statusKind = kind || "";
        render(st);
        return true;
    }

    function note(elementId, text, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { note(elementId, text, tries + 1); }, 50);
            return false;
        }
        css();
        var line = el("div", { cls: "at-status warn at-note", text: text || "" });
        attach(host, line);
        return true;
    }

    // ---- drawing ------------------------------------------------------------------------------
    function render(st) {
        var r = st.root, d = st.data || {};
        while (r.firstChild) r.removeChild(r.firstChild);
        if (!d.ok) {
            r.appendChild(el("div", { cls: "at-status warn", text: d.message || "The labelling settings could not be loaded." }));
            return;
        }
        if (!st.form) {
            r.appendChild(el("div", { cls: "at-status warn", text: "There are no use cases in Manage classes yet. Add a use case's classes in Labelling's Manage classes first." }));
            return;
        }
        var ro = !!d.readOnly, u = useCaseOf(st);
        if (!st.classes) resetClasses(st);
        if (st.statusText) r.appendChild(el("div", { cls: "at-status" + (st.statusKind === "warn" ? " warn" : ""), text: st.statusText }));
        if (d.setup) r.appendChild(el("div", { cls: "at-warn", text: "Before these settings can be saved: " + d.setup }));
        if (ro) r.appendChild(el("div", { cls: "at-warn", text: "You can see these settings but not change them: that needs the update right on labelling." }));
        if (!d.configured && d.message) r.appendChild(el("div", { cls: "at-warn", text: d.message }));

        var sel = el("select", { "aria-label": "Use case", disabled: st.locked || ro,
                                 onchange: function (e) {
                                     if (e.target.value === NEW_UC) { st.addingUc = true; st.newUc = ""; render(st); }
                                     else { st.addingUc = false; switchUseCase(st, e.target.value); }
                                 } });
        (d.useCases || []).forEach(function (x) {
            var taken = !st.locked && x.useCase !== st.form.useCase && otherRows(st, x).length > 0;
            sel.appendChild(el("option", { value: x.useCase, disabled: taken,
                                           text: x.useCase + (x.isNew ? " (new)" : taken ? " · has a Training data row" : "") }));
        });
        if (!u && st.form.useCase) sel.appendChild(el("option", { value: st.form.useCase, text: st.form.useCase + " (not in Manage classes)" }));
        if (!st.locked && !ro) sel.appendChild(el("option", { value: NEW_UC, text: "＋ New use case…" }));
        sel.value = st.addingUc ? NEW_UC : st.form.useCase;
        var hasHistory = !st.addingUc && !!(u && u.history && u.history.length);
        r.appendChild(el("div", { cls: "at-row" }, [
            el("label", { cls: "at-box" }, [el("span", { text: "Use case" }), sel]),
            st.addingUc ? null : el("span", { cls: "at-hint" }, [cloudLine(st, u), hasHistory ? " " : null, hasHistory ? historyLink(st) : null])
        ]));
        if (st.addingUc) {
            r.appendChild(newUcBox(st));
            return;
        }
        if (st.rolled) {
            r.appendChild(el("div", { cls: "at-undo", role: "status" }, [el("span", { text: st.rolled.text }),
                el("button", { type: "button", cls: "at-link", text: "Undo", onclick: function () { st.rolled.back(); st.rolled = null; render(st); } })]));
        }
        if (hasHistory && st.historyOpen) r.appendChild(historyBox(st, u, ro));
        if (u && (u.isNew || u.justCreated)) r.appendChild(uploadLine(u));
        var others = st.locked ? [] : otherRows(st, u);
        if (others.length) {
            r.appendChild(el("div", { cls: "at-warn", text: u.useCase + " already has a Training data row (Running No. " + others[0].runNo + ", line " +
                                                          others[0].lineNo + "). Change that one instead, or pick another use case." }));
        }
        if (!u) r.appendChild(el("div", { cls: "at-warn", text: st.form.useCase + " has no classes in Manage classes any more, so these settings can't be saved." }));

        var tabs = [["filter", "Filter"], ["label", "Labelling"], ["train", "Training"]];
        var bar = el("div", { cls: "at-sub", role: "tablist" });
        tabs.forEach(function (t) {
            bar.appendChild(el("button", { type: "button", role: "tab", cls: st.sub === t[0] ? "on" : null, "aria-selected": String(st.sub === t[0]),
                                           onclick: function () { st.sub = t[0]; render(st); } },
                               [t[1]]));
        });
        r.appendChild(bar);
        r.appendChild(st.sub === "filter" ? filterForm(st, ro) : st.sub === "label" ? labelForm(st, u, ro) : trainForm(st, u, ro));
        if (st.focusNew) {
            st.focusNew = false;
            var names = r.querySelectorAll(".at-dname");
            if (names.length) names[names.length - 1].focus();
        }
    }

    // ＋ New use case: its code, checked the way Manage classes and the cloud folders need it (up to 10 letters, digits,
    // _ and -, kept in capitals as the cloud job reads its folders). Create adds it to this panel only; Save makes it.
    function newUcBox(st) {
        var list = (st.data && st.data.useCases) || [];
        var inp = el("input", { cls: "at-inp", type: "text", maxlength: "10", value: st.newUc || "", "aria-label": "New use case code", placeholder: "e.g. PINEAPPLE" });
        var msg = el("small", { cls: "at-hint" });
        var create = el("button", { type: "button", cls: "at-btn", text: "Create" });
        var check = function () {
            var code = inp.value.trim().toUpperCase();
            st.newUc = inp.value;
            var bad = !code ? "Type a code for the new use case." :
                      !/^[A-Z0-9_-]{1,10}$/.test(code) ? "Use only letters, digits, _ and -, at most 10." :
                      list.some(function (x) { return x.useCase.toUpperCase() === code; }) ? code + " already exists. Pick it in the list instead." : "";
            msg.textContent = bad || ("Next you add its defects. Saving the row then creates " + code + "'s defect list and its cloud settings file config/" + code + ".json.");
            create.disabled = !!bad;
            return bad ? "" : code;
        };
        inp.addEventListener("input", check);
        inp.addEventListener("keydown", function (e) { if (e.key === "Enter") { e.preventDefault(); create.click(); } });
        create.addEventListener("click", function () {
            var code = check();
            if (!code) return;
            var start = normalise(copy((st.data && st.data.newStart) || {}));
            start.useCase = code;
            var uc = { useCase: code, isNew: true, classes: [], models: [], cloud: { exists: false, modifiedText: "" }, start: start, rows: [] };
            st.data.useCases.push(uc);
            st.addingUc = false;
            st.form = normalise(copy(start));
            st.rolled = null;
            resetClasses(st);
            st.sub = "label";
            render(st);
        });
        var cancel = el("button", { type: "button", cls: "at-link", text: "Cancel", onclick: function () {
            st.addingUc = false;
            if (!st.form.useCase && list.length) switchUseCase(st, list[0].useCase); else render(st);
        } });
        var box = el("div", { cls: "at-newuc" }, [
            el("span", { cls: "at-lbl", text: "New use case" }),
            el("div", { cls: "at-row" }, [inp, create, list.length ? cancel : null]),
            msg,
            el("small", { cls: "at-hint", text: "Up to 10 letters or digits. It's stored in capitals, because it is also the name of the use case's cloud folder." })
        ]);
        check();
        setTimeout(function () { if (document.body.contains(inp)) inp.focus(); }, 0);
        return box;
    }

    function uploadLine(u) {
        return el("div", { cls: "at-upload" }, [
            u.justCreated ? "Next: upload " + u.useCase + "'s images to " : "Once the row is saved, upload " + u.useCase + "'s images to ",
            el("code", { text: "raw/" + u.useCase + "/<batch>/" }),
            " in the cloud. The Filter and Label steps read them from there."
        ]);
    }

    function cloudLine(st, u) {
        if (!u) return "";
        if (u.isNew) return "New use case: saving this row creates its defect list and its cloud settings file config/" + u.useCase + ".json.";
        if (u.cloud && u.cloud.exists) {
            return "Cloud settings file config/" + u.useCase + ".json" + (u.cloud.modifiedText ? ", changed " + u.cloud.modifiedText : "") +
                   ". Saving this row replaces it; the old one is kept.";
        }
        return "No cloud settings file for " + u.useCase + " yet: saving this row creates it.";
    }

    function historyLink(st) {
        return el("button", { type: "button", cls: "at-link", "aria-expanded": String(!!st.historyOpen), text: st.historyOpen ? "Hide history" : "History",
                              onclick: function () { st.historyOpen = !st.historyOpen; render(st); } });
    }

    // History: the cloud file's last versions, newest first, each with when, who and what it changed against the one
    // before it. Every version but the live one can be rolled back to.
    function historyBox(st, u, ro) {
        var n = u.history.length;
        var box = el("div", { cls: "at-hist", role: "region", "aria-label": "History of config/" + u.useCase + ".json" }, [
            el("div", { cls: "at-hist-head" }, [
                el("span", { cls: "at-lbl", text: "History · the last " + (n === 1 ? "version" : n + " versions") + " of config/" + u.useCase + ".json" }),
                el("button", { type: "button", cls: "at-link", text: "Close", onclick: function () { st.historyOpen = false; render(st); } })
            ])
        ]);
        if (u.historyStale) box.appendChild(el("small", { cls: "at-hint", text: "This list is from when these settings were opened: your save just now shows here the next time you open them." }));
        u.history.forEach(function (v) {
            var top = el("div", { cls: "at-hv-top" }, [
                v.current ? el("span", { cls: "at-hv-live", text: "Live now" }) : null,
                el("span", { cls: "at-hv-when", text: v.atText ? "Saved " + v.atText : "When it was saved is not recorded" }),
                el("span", { cls: "at-hint", text: v.by ? "by " + v.by + (v.site ? " · " + v.site : "") : "who: not recorded" })
            ]);
            if (!v.current && v.form) {
                top.appendChild(el("button", { type: "button", cls: "at-hv-btn", disabled: ro, text: "Roll back to this",
                                               onclick: function () { rollBack(st, v); } }));
            }
            box.appendChild(el("div", { cls: "at-hv", title: v.file || null }, [top,
                el("ul", { cls: "at-hv-list" }, (v.changes || []).map(function (c) { return el("li", { text: String(c) }); }))]));
        });
        box.appendChild(el("small", { cls: "at-hint", text: "Roll back puts that version's wording and switches into the form. Check it, then press Save to make it live. The defect list stays as Manage classes has it." }));
        return box;
    }

    // Roll back: a version's settings into the form, one step of Undo. What the cloud file doesn't hold, no version says
    // anything about, so the row keeps it: a switched-off defect's description, the filter question and leave-out lines
    // of a version with the filter off, and photos per run, epochs and the model in use.
    function rollBack(st, v) {
        var f = st.form, before = copy(f), back = v.form || {};
        var on = Object.create(null), mine = Object.create(null), seen = Object.create(null), looks = [];
        (st.classes || []).forEach(function (c) { if (c.active && c.code && !c.isNew) on[c.code] = true; });
        f.looks.forEach(function (l) { if (!(l.code in mine)) mine[l.code] = l.look; });
        (Array.isArray(back.looks) ? back.looks : []).forEach(function (l) {
            var code = String((l && l.code) || "");
            if (!code || seen[code]) return;
            seen[code] = true;
            looks.push({ code: code, look: !on[code] && (code in mine) ? mine[code] : String(l.look || "") });
        });
        f.looks.forEach(function (l) { if (!seen[l.code] && !on[l.code]) { seen[l.code] = true; looks.push({ code: l.code, look: l.look }); } });
        var next = normalise(copy(back));
        ["useCase", "photosPerRun", "epochs", "modelInUse", "trainModels"].concat(next.filterOn ? [] : ["question", "alsoLeaveOut"]).forEach(function (k) { next[k] = copy({ v: f[k] }).v; });
        next.looks = looks;
        st.form = next;
        st.undo = null;
        st.historyOpen = false;
        st.statusText = "";
        st.rolled = { text: "The form now has the settings saved " + (v.atText || "earlier") + ". Check them, then press Save to make them live.",
                      back: function () { st.form = before; st.undo = null; } };
        render(st);
    }

    function switchUseCase(st, uc) {
        if (st.locked) return;
        var list = (st.data && st.data.useCases) || [];
        for (var i = 0; i < list.length; i++) {
            if (list[i].useCase === uc) { st.form = normalise(copy(list[i].start)); break; }
        }
        st.rolled = null;
        resetClasses(st);
        render(st);
    }

    // A field: its name, its control, and its guide (27 Oct 2026) behind a "?" beside the name, only for the fields whose
    // name alone can't tell the cost or the effect. A guide shows while the mouse is on its "?" or the "?" has the
    // keyboard, and after a tap until a tap elsewhere or Escape.
    function fld(label, control, guide) {
        return el("div", { cls: "at-fld" }, [
            guide ? el("div", { cls: "at-lblrow" }, [el("span", { cls: "at-lbl", text: label }), guideTip(label, guide)]) : el("span", { cls: "at-lbl", text: label }),
            control]);
    }

    var tipNo = 0, openTip = null;     // the guide showing now: one at a time
    function guideTip(label, text) {
        var id = "at-tip-" + (++tipNo), pinned = false, me = {};
        var tip = el("span", { cls: "at-tip", role: "tooltip", id: id, hidden: true, text: text });
        var q = el("button", { type: "button", cls: "at-q", "aria-label": "About " + label, "aria-describedby": id,
                               onfocus: function () { me.show(); },
                               onblur: function () { me.hide(true); },
                               onclick: function () { pinned = !pinned; q.classList.toggle("on", pinned); if (pinned) me.show(); else me.hide(true); } },
                         [el("i", { "aria-hidden": "true", text: "?" })]);
        me.show = function () {
            if (openTip && openTip !== me) openTip.hide(true);
            openTip = me;
            tip.style.left = "0px";
            tip.style.top = tip.style.bottom = "";
            tip.hidden = false;
            // inside the panel sideways; above the "?" when the screen has no room below it
            var r = tip.getBoundingClientRect(), qr = q.getBoundingClientRect(), p = (q.closest(".at-panel") || document.body).getBoundingClientRect();
            tip.style.left = Math.max(Math.min(0, p.right - 4 - r.right), p.left + 4 - r.left) + "px";
            if (r.bottom > window.innerHeight - 4 && qr.top - r.height - 2 > 4) { tip.style.top = "auto"; tip.style.bottom = "calc(100% + 2px)"; }
        };
        me.hide = function (force) {
            if (pinned && !force) return;
            pinned = false;
            q.classList.remove("on");
            tip.hidden = true;
            if (openTip === me) openTip = null;
        };
        return el("span", { cls: "at-qw", onmouseenter: function () { me.show(); }, onmouseleave: function () { me.hide(false); } }, [q, tip]);
    }
    document.addEventListener("keydown", function (e) { if (e.key === "Escape" && openTip) openTip.hide(true); });
    document.addEventListener("pointerdown", function (e) { if (openTip && !(e.target.closest && e.target.closest(".at-qw"))) openTip.hide(true); });

    function toggle(on, ro, label, set) {
        var g = el("div", { cls: "at-toggle", role: "group", "aria-label": label });
        [["On", true], ["Off", false]].forEach(function (o) {
            g.appendChild(el("button", { type: "button", "aria-pressed": String(on === o[1]), disabled: ro,
                                         onclick: function () { set(o[1]); } }, [o[0]]));
        });
        return g;
    }

    // Filter: the question GPT answers for every uploaded image, and exactly what it gets.
    function filterForm(st, ro) {
        var f = st.form;
        var gets = el("div", { cls: "at-gets" });
        var q = el("textarea", { cls: "at-inp", rows: "2", disabled: ro, "aria-label": "Filter question" });
        q.value = f.question;
        q.addEventListener("input", function () { f.question = q.value; drawGets(st, gets); });
        var also = el("textarea", { cls: "at-inp", rows: "2", disabled: ro, "aria-label": "Also leave out",
                                    placeholder: "e.g. blurry or dark images" });
        also.value = f.alsoLeaveOut.join("\n");
        also.addEventListener("input", function () { f.alsoLeaveOut = also.value.split("\n"); drawGets(st, gets); });
        var box = el("div", { cls: "at-form" }, [
            fld("Filter before labelling", toggle(f.filterOn, ro, "Filter before labelling", function (on) { f.filterOn = on; render(st); })),
            fld("Filter question", q, "GPT answers this for each uploaded image. One it says no to is left out of labelling."),
            fld("Also leave out (optional, one per line)", also),
            getsPreview(st, gets)
        ]);
        drawGets(st, gets);
        return box;
    }

    // "What GPT gets", folded behind a link: the fixed rules matter to the job, not to the person typing.
    function getsPreview(st, gets) {
        var body = el("div", { cls: "at-fld", hidden: !st.getsOpen }, [gets,
            el("small", { text: "The grey part is fixed in the program, for safety: when GPT is unsure, or the check fails, the image is kept." })]);
        var link = el("button", { type: "button", cls: "at-link", text: st.getsOpen ? "Hide what GPT gets" : "Preview what GPT gets" });
        link.addEventListener("click", function () {
            st.getsOpen = !st.getsOpen;
            link.textContent = st.getsOpen ? "Hide what GPT gets" : "Preview what GPT gets";
            body.hidden = !st.getsOpen;
        });
        return el("div", { cls: "at-fld" }, [el("div", {}, [link]), body]);
    }

    function drawGets(st, box) {
        var f = st.form;
        while (box.firstChild) box.removeChild(box.firstChild);
        if (!f.filterOn) {
            box.appendChild(el("div", { cls: "photo", text: "The Filter step is off: GPT isn't asked anything, and everything uploaded goes to labelling." }));
            return;
        }
        var also = f.alsoLeaveOut.map(oneLine).filter(Boolean);
        // the crop wording for a use case with the green check (CHILLI, PADDY), the other for one without
        var d = st.data || {};
        box.appendChild(el("div", { cls: "fixed", text: (f.plantCheck && d.checkTextCrop ? d.checkTextCrop : d.checkText) || "" }));
        box.appendChild(el("div", { cls: "mine", text: "Question: " + oneLine(f.question) +
            (also.length ? "\nAlso leave out:\n" + also.map(function (a) { return "- " + a; }).join("\n") : "") + "\nKeep or drop this photo?" }));
        box.appendChild(el("div", { cls: "photo", text: "plus the image, shrunk to 1024 px" }));
    }

    function lookOf(f, code) {
        for (var i = 0; i < f.looks.length; i++) if (f.looks[i].code === code) return f.looks[i].look;
        return "";
    }
    // A defect described for the first time goes after the others, so the prompt keeps its order.
    function setLook(f, code, text) {
        for (var i = 0; i < f.looks.length; i++) if (f.looks[i].code === code) { f.looks[i].look = text; return; }
        f.looks.push({ code: code, look: text });
    }
    // The switched-on defects with a description, in the order of the row's looks: what GPT looks for.
    function described(st) {
        var on = {}, seen = {};
        (st.classes || []).forEach(function (c) { if (c.active && c.code) on[c.code] = true; });
        return allLooks(st).filter(function (l) {
            var ok = on[l.code] && oneLine(l.look).length > 0 && !seen[l.code];
            if (ok) seen[l.code] = true;
            return ok;
        });
    }
    // The prompt GPT gets: the defects' lines after the instructions' first paragraph (as the Labelling module joins it).
    function fullPrompt(st) {
        var lines = st.form.instructions.replace(/\r\n/g, "\n").split("\n");
        var block = described(st).map(function (l) { return "- " + l.code + ": " + oneLine(l.look); });
        if (block.length) {
            var at = -1;
            for (var i = 0; i < lines.length; i++) if (!lines[i].trim()) { at = i; break; }
            Array.prototype.splice.apply(lines, [at < 0 ? lines.length : at, 0].concat(block));
        }
        return { lines: lines, block: block };
    }

    // A defect's code beside its name: fixed once saved (boxes and training store it), made from the name while new.
    function codeText(c) {
        if (c.isNew) return c.code ? "· new, code " + c.code : "· new: its code is made from the name";
        return "· " + c.code + (c.used ? " · " + c.used.toLocaleString("en-US") + (c.used === 1 ? " box" : " boxes") : "");
    }

    // ✕: a defect that boxes already use is switched off (Manage classes' rule: it must stay, under the same code);
    // any other is taken off the list, with its description. One step of Undo.
    function removeDefect(st, c) {
        var i = st.classes.indexOf(c);
        if (i < 0) return;
        var name = c.name.trim() || "The new defect";
        if (c.used > 0) {
            c.active = false;
            st.undo = { text: name + " is switched off, not removed, because boxes already use it. You can switch it back on in Manage classes.",
                        back: function () { c.active = true; } };
        } else {
            var f = st.form, li = -1, look = null;
            st.classes.splice(i, 1);
            if (!c.isNew) {
                for (var k = 0; k < f.looks.length; k++) if (f.looks[k].code === c.code) { li = k; look = f.looks[k]; break; }
                if (li >= 0) f.looks.splice(li, 1);
            }
            st.undo = { text: name + " removed.", back: function () {
                st.classes.splice(Math.min(i, st.classes.length), 0, c);
                if (li >= 0) f.looks.splice(Math.min(li, f.looks.length), 0, look);
            } };
        }
        render(st);
    }

    // ＋ Add a defect: a new card, in the first of Manage classes' colours not taken yet.
    function addDefect(st) {
        var taken = {};
        st.classes.forEach(function (c) { taken[c.colour.toUpperCase()] = true; });
        var colour = PALETTE.filter(function (p) { return !taken[p]; })[0] || PALETTE[st.classes.length % PALETTE.length];
        st.classes.push({ code: "", name: "", colour: colour, active: true, used: 0, origCode: "", isNew: true, look: "" });
        st.focusNew = true;
        render(st);
    }

    // Labelling: the AIs' first boxes (which AIs, each with its zoom), how many per run, the defects (Manage classes' list:
    // name, colour, what each looks like), and the instructions.
    function labelForm(st, u, ro) {
        var f = st.form;
        var warn = el("div", { cls: "at-warn", hidden: true });
        var perRun = el("input", { cls: "at-inp at-num", type: "number", min: "1", max: "100", disabled: ro, "aria-label": "How many per run", value: String(f.photosPerRun) });
        perRun.addEventListener("input", function () { f.photosPerRun = toInt(perRun.value); });

        // The box size the AIs may draw, on the cloud job's 0-1000 scale of one tile side (a tile is 640 px; a photo kept
        // whole is one tile of 1,280 px).
        var side = f.cut === "whole" ? 1280 : 640;
        var px = function (v) { return Math.round(toInt(v) * side / 1000); };
        var bmin = el("input", { cls: "at-inp at-num", type: "number", min: "1", max: "1000", disabled: ro, "aria-label": "Smallest box", value: String(f.boxMin) });
        var bmax = el("input", { cls: "at-inp at-num", type: "number", min: "1", max: "1000", disabled: ro, "aria-label": "Largest box", value: String(f.boxMax) });
        var bminPx = el("span", { cls: "at-hint" }), bmaxPx = el("span", { cls: "at-hint" });
        var pxText = function () { bminPx.textContent = "about " + px(bmin.value) + " px"; bmaxPx.textContent = "about " + px(bmax.value) + " px"; };
        bmin.addEventListener("input", function () { f.boxMin = toInt(bmin.value); pxText(); });
        bmax.addEventListener("input", function () { f.boxMax = toInt(bmax.value); pxText(); });
        pxText();
        var adv = el("details", { cls: "at-instr" }, [
            el("summary", {}, ["Advanced settings ", el("span", { text: "· open only to fine-tune" })]),
            el("div", { style: "margin-top:10px" }, [
                fld("Box size the AIs may draw (out of 1,000 = one side of the tile, or of the image when it's kept whole)", el("div", { cls: "at-row" }, [
                    el("label", { cls: "at-fld" }, [el("span", { cls: "at-hint", text: "Smallest" }), el("div", { cls: "at-row" }, [bmin, bminPx])]),
                    el("label", { cls: "at-fld" }, [el("span", { cls: "at-hint", text: "Largest" }), el("div", { cls: "at-row" }, [bmax, bmaxPx])])
                ]), "An AI box with a side smaller or bigger than this is thrown away. New use cases start with PADDY's 20 to 650; " +
                    "switching Cut into tiles off raises 650 to 1,000, so a big dent isn't thrown away."),
                el("small", { cls: "at-hint", style: "display:block;margin-top:8px", text: "Each AI draws at most 10 boxes on " + (f.cut === "whole" ? "an image." : "a tile.") })])
        ]);
        adv.open = !!st.advOpen;
        adv.addEventListener("toggle", function () { st.advOpen = adv.open; });

        var cards = el("div", { cls: "at-defects" });
        var shown = st.classes.filter(function (c) { return c.active; });
        shown.forEach(function (c) {
            var colour = el("input", { cls: "at-swatch", type: "color", disabled: ro, value: safeColour(c.colour).toLowerCase(),
                                       "aria-label": "Colour of " + (c.name.trim() || "the new defect") });
            var name = el("input", { cls: "at-inp at-dname", type: "text", maxlength: "100", disabled: ro, value: c.name,
                                     placeholder: "Name, e.g. Crack", "aria-label": "Defect name" });
            var code = el("span", { cls: "at-hint", text: codeText(c) });
            var remove = el("button", { type: "button", cls: "at-x", disabled: ro, title: "Remove", text: "✕",
                                        "aria-label": "Remove " + (c.name.trim() || "this defect"), onclick: function () { removeDefect(st, c); } });
            var ta = el("textarea", { cls: "at-inp at-mono", rows: "3", disabled: ro, placeholder: "Describe it, or the AIs won't look for it.",
                                      "aria-label": "What " + (c.name.trim() || "the new defect") + " looks like" });
            ta.value = c.isNew ? c.look : lookOf(f, c.code);
            colour.addEventListener("input", function () { c.colour = colour.value.toUpperCase(); });
            name.addEventListener("input", function () {
                c.name = name.value;
                if (c.isNew) c.code = codeOf(c.name);
                code.textContent = codeText(c);
                var label = c.name.trim();
                colour.setAttribute("aria-label", "Colour of " + (label || "the new defect"));
                remove.setAttribute("aria-label", "Remove " + (label || "this defect"));
                ta.setAttribute("aria-label", "What " + (label || "the new defect") + " looks like");
                drawWarn(st, warn);
                drawPreview(st);
            });
            ta.addEventListener("input", function () {
                if (c.isNew) c.look = ta.value; else setLook(f, c.code, ta.value);
                drawWarn(st, warn);
                drawPreview(st);
            });
            cards.appendChild(el("div", { cls: "at-defect", "data-code": c.origCode || null }, [
                el("div", { cls: "at-dtop" }, [colour, name, code, remove]),
                el("span", { cls: "at-hint", text: "What it looks like" }), ta
            ]));
        });
        if (!shown.length) cards.appendChild(el("div", { cls: "at-hint", text: st.classes.length ? "No defects are switched on. Add one below." : "No defects yet. Add this use case's first defect below." }));
        var undo = null;
        if (st.undo) {
            undo = el("div", { cls: "at-undo", role: "status" }, [el("span", { text: st.undo.text }),
                el("button", { type: "button", cls: "at-link", text: "Undo", onclick: function () { st.undo.back(); st.undo = null; render(st); } })]);
        }
        var add = el("button", { type: "button", cls: "at-add", disabled: ro || !u, text: "＋ Add a defect", onclick: function () { addDefect(st); } });

        var instr = el("textarea", { cls: "at-inp at-mono", rows: "14", disabled: ro, spellcheck: "false", "aria-label": "Instructions for the AIs" });
        instr.value = f.instructions;
        instr.addEventListener("input", function () { f.instructions = instr.value; drawWarn(st, warn); drawPreview(st); });
        var tileQ = el("input", { cls: "at-inp", type: "text", disabled: ro, "aria-label": "Question sent with each tile", value: f.tileQuestion });
        tileQ.addEventListener("input", function () { f.tileQuestion = tileQ.value; drawPreview(st); });
        st.previewBox = el("div", { cls: "at-pp", hidden: !st.preview });
        var previewBtn = el("button", { type: "button", cls: "at-link", text: st.preview ? "Hide the full prompt" : "Preview the full prompt" });
        previewBtn.addEventListener("click", function () {
            st.preview = !st.preview;
            previewBtn.textContent = st.preview ? "Hide the full prompt" : "Preview the full prompt";
            st.previewBox.hidden = !st.preview;
            drawPreview(st);
        });
        var det = el("details", { cls: "at-instr" }, [
            el("summary", {}, ["Instructions for the AIs ", el("span", { text: "· open only to fine-tune" })]),
            el("div", { cls: "at-fld", style: "margin-top:10px" }, [instr,
                el("small", {}, ["Every AI gets these. MecWise adjusts the small technical parts for each AI itself. The defects above are added after the first paragraph. ", previewBtn]), st.previewBox]),
            el("div", { cls: "at-fld", style: "margin-top:10px" }, [el("span", { cls: "at-lbl", text: "Question sent with each tile" }), tileQ])
        ]);
        det.open = !!st.instrOpen;
        det.addEventListener("toggle", function () { st.instrOpen = det.open; });

        // The two switches side by side, each about one thing (26 Oct 2026, the user's design): the AIs' boxes (money), and how
        // images are cut. How many per run only matters while the AIs draw boxes: without, a run is free and takes them all.
        // Which AIs (16 Nov 2026, the user's design from the 3-AI prototype) shows under them while the AIs draw boxes.
        var box = el("div", { cls: "at-form" }, [
            el("div", { cls: "at-pair" }, [
                fld("AIs draw first boxes", toggle(f.gptBoxes, ro, "AIs draw first boxes", function (on) { f.gptBoxes = on; render(st); }),
                    f.gptBoxes ? "On = the AIs below draw first boxes on every image. It costs money, so they go a few at a time (below)."
                               : "Off = no AI boxes: people draw every box. It's free, so everything goes in one run."),
                fld("Cut into tiles", toggle(f.cut !== "whole", ro, "Cut into tiles", function (on) {
                        f.cut = on ? "tiles" : "whole";
                        // whole images: PADDY's largest box (650 of the side) would throw away a big dent; back to it for tiles
                        if (!on && f.boxMax === 650) f.boxMax = 1000;
                        if (on && f.boxMax === 1000) f.boxMax = 650;
                        render(st);
                    }),
                    f.cut !== "whole" ? "On = 640 px tiles. Keep it on when defects are small or images are big, like drone shots."
                                      : "Off = each image stays whole (shrunk to 1,280 px wide). For defects that are a big part of the image, like car damage.")
            ]),
            f.gptBoxes ? fld("Which AIs draw boxes", aiTable(st, ro),
                             "Each AI labels every " + (f.cut === "whole" ? "image" : "tile") + " on its own. In Tile Labelling, a box several AIs drew " +
                             "is marked Likely or Maybe, and a box only one AI drew is marked Check.") : null,
            f.gptBoxes ? fld("Label at most this many per run", perRun) : null,
            fld("What to label", el("div", { cls: "at-defects" }, [cards, undo, add,
                el("small", { cls: "at-hint", text: "This is the Manage classes list: saving this row saves your changes there too, for labelling and training." }), warn]), null),
            det,
            adv
        ]);
        drawWarn(st, warn);
        drawPreview(st);
        return box;
    }

    // The AIs MecWise offers (GetTrainingSettings' aiModels: id, name, tile and zoom cost, what ＋ Add an AI ticks). An older
    // Labelling module doesn't send them: then only GPT shows.
    function aiModels(st) {
        var list = st.data && st.data.aiModels;
        return Array.isArray(list) && list.length ? list : [{ id: "gpt", name: "GPT (Azure)", short: "GPT", tile: 0, zoom: 0, zoomByDefault: false }];
    }

    // Which AIs draw boxes (16 Nov 2026, the user's design from the 3-AI prototype): one line per AI - its number, its model
    // and a Zoom tick - with the headings once (#, Model, Zoom with its guide), ✕ to take one out (not the last), ＋ Add an AI
    // (each model once), and what a photo costs. A model the row names that MecWise no longer offers stays, marked.
    function aiTable(st, ro) {
        var f = st.form, models = aiModels(st), byId = {}, image = f.cut === "whole" ? "image" : "tile";
        models.forEach(function (m) { byId[m.id] = m; });
        var grid = el("div", { cls: "at-ais", role: "group", "aria-label": "Which AIs draw boxes" }, [
            el("span", { cls: "hd c", text: "#" }),
            el("span", { cls: "hd", text: "Model" }),
            el("span", { cls: "hd hz" }, ["Zoom", guideTip("Zoom", "Ticked: this AI looks at each " + image + " in 4 pieces, shown twice as big, " +
                "so it spots small defects more easily. It costs about 4 times as much, and it helps some AIs more than others. " +
                "Each use case keeps its own ticks.")]),
            el("span")
        ]);
        f.ais.forEach(function (a, i) {
            var sel = el("select", { cls: "at-ai-sel", disabled: ro, "aria-label": "AI " + (i + 1) });
            models.forEach(function (m) {
                var taken = m.id !== a.model && f.ais.some(function (b) { return b.model === m.id; });
                sel.appendChild(el("option", { value: m.id, disabled: taken, text: m.name }));
            });
            if (!byId[a.model]) sel.appendChild(el("option", { value: a.model, text: a.model + " (MecWise doesn't offer it any more)" }));
            sel.value = a.model;
            sel.addEventListener("change", function () { a.model = sel.value; render(st); });
            var zoom = el("input", { type: "checkbox", disabled: ro, "aria-label": "Zoom for AI " + (i + 1) });
            zoom.checked = !!a.zoom;
            zoom.addEventListener("change", function () { a.zoom = zoom.checked; render(st); });
            grid.appendChild(el("div", { cls: "at-ai-line" }, [
                el("span", { cls: "no", text: String(i + 1) }),
                sel,
                el("span", { cls: "z" }, [zoom]),
                el("button", { type: "button", cls: "at-x", text: "✕", title: "Remove", disabled: ro || f.ais.length <= 1, "aria-label": "Remove AI " + (i + 1),
                               onclick: function () { f.ais.splice(i, 1); render(st); } })
            ]));
        });
        var free = models.filter(function (m) { return !f.ais.some(function (a) { return a.model === m.id; }); });
        var add = el("button", { type: "button", cls: "at-add", disabled: ro || !free.length || f.ais.length >= MAX_AIS, text: "＋ Add an AI",
                                 onclick: function () { f.ais.push({ model: free[0].id, zoom: !!free[0].zoomByDefault }); render(st); } });
        return el("div", { cls: "at-defects" }, [grid, add, el("span", { cls: "at-cost", text: costText(st) })]);
    }

    // What a photo costs with these AIs: each AI's cost of a tile seen once or zoomed, times the tiles of a photo like PADDY's
    // (3,664 px wide: 42 tiles), or once for an image kept whole.
    function costText(st) {
        var f = st.form, byId = {}, sum = 0, unknown = 0;
        aiModels(st).forEach(function (m) { byId[m.id] = m; });
        f.ais.forEach(function (a) {
            var m = byId[a.model], c = m ? Number(a.zoom ? m.zoom : m.tile) : 0;
            if (c > 0) sum += c; else unknown++;
        });
        if (unknown === f.ais.length) return "";
        var whole = f.cut === "whole";
        return "About $" + (sum * (whole ? 1 : 42)).toFixed(2) + (whole ? " an image" : " a photo of 42 tiles") +
               (unknown ? " (" + unknown + " of the AIs not priced)" : "") + ".";
    }

    function drawWarn(st, warn) {
        var f = st.form, n = described(st).length, out = [], seen = {}, twice = null;
        if (st.classes.some(function (c) { return c.isNew && !c.code; })) out.push("Give each new defect a name.");
        st.classes.forEach(function (c) {
            var k = c.code.toLowerCase();
            if (!k) return;
            if (seen[k] && !twice) twice = c.code;
            seen[k] = true;
        });
        if (twice) out.push("Two defects have the same name (code " + twice + "). Give one of them a different name.");
        if (st.classes.length && !st.classes.some(function (c) { return c.active; })) out.push("Keep at least one defect switched on.");
        var m = /these (\w+) symptoms/i.exec(f.instructions);
        var said = m ? NUMBERS[m[1].toLowerCase()] : null;
        if (said && said !== n) out.push("Also update the instructions: they still say \"these " + m[1] + " symptoms\", and the AIs now look for " + n + ".");
        if (f.gptBoxes && n === 0) out.push("No defect is described yet, so the AIs have nothing to look for.");
        warn.hidden = out.length === 0;
        warn.textContent = out.join(" ");
    }

    function drawPreview(st) {
        var box = st.previewBox;
        if (!box || !st.preview) return;
        while (box.firstChild) box.removeChild(box.firstChild);
        var p = fullPrompt(st), mine = {};
        p.block.forEach(function (l) { mine[l] = true; });
        p.lines.forEach(function (l) { box.appendChild(el("span", { cls: mine[l] ? "d" : null, text: l })); });
        box.appendChild(el("span", { text: "" }));
        box.appendChild(el("span", { text: "Plus, with every tile: \"" + oneLine(st.form.tileQuestion) + "\" and the tile itself." }));
    }

    // Training (several models, 23 Nov 2026): the models the robot trains one after another on the GPU VM, the epochs,
    // and which trained model this use case works with. u.trainModels = what the robot can train, for this use case's
    // training set: [{id, name, about, speed, minutes (about, from past runs), colour (Train the model's)}]
    // (GetTrainingSettings); the ticks are the row's trainModels, in that list's order. Only here: Build training set
    // shows them but can't change them (the user's call, 24 Nov 2026).
    var VM_PER_HOUR = 0.75, VM_OFF_MIN = 19 * 60, VM_READY_MIN = 5, VM_SPARE_MIN = 10;
    function hoursText(n) {
        n = Math.round(n);
        return n >= 60 ? Math.floor(n / 60) + " h " + (n % 60 < 10 ? "0" : "") + (n % 60) + " min" : n + " min";
    }
    function clockText(n) {
        n = Math.floor(n / 5) * 5;
        var h = Math.floor(n / 60), mm = n % 60;
        return (h % 12 || 12) + ":" + (mm < 10 ? "0" : "") + mm + (h < 12 ? " am" : " pm");
    }
    function trainForm(st, u, ro) {
        var f = st.form;
        var ep = el("input", { cls: "at-inp at-num", type: "number", min: "1", max: "300", disabled: ro, "aria-label": "Epochs", value: String(f.epochs) });
        ep.addEventListener("input", function () { f.epochs = toInt(ep.value); });
        var cat = (u && u.trainModels && u.trainModels.length) ? u.trainModels
            : [{ id: "rfdetr-medium", name: "RF-DETR Medium", about: "Today's model.", speed: "Medium speed", minutes: 30 }];
        var list = el("div", { cls: "at-models", role: "group", "aria-label": "Models to train" });
        var sum = el("div", { cls: "at-msum", role: "status" });
        function paintSum() {
            var picked = cat.filter(function (c) { return f.trainModels.indexOf(c.id) >= 0; });
            sum.classList.toggle("bad", !picked.length);
            if (!picked.length) { sum.textContent = "Tick at least one model."; return; }
            var total = VM_READY_MIN + picked.reduce(function (a, c) { return a + (+c.minutes || 30); }, 0);
            sum.textContent = picked.length + (picked.length === 1 ? " model" : " models, one after another") + " · about " + hoursText(total) +
                " on the GPU VM (about $" + (Math.round(total / 60 * VM_PER_HOUR * 100) / 100).toFixed(2) + ") · to finish before the VM switches itself off at 7 pm, a run has to start by " +
                clockText(VM_OFF_MIN - VM_SPARE_MIN - total) + ".";
        }
        cat.forEach(function (c) {
            var on = f.trainModels.indexOf(c.id) >= 0;
            var tick = el("input", { type: "checkbox", disabled: ro, "aria-label": c.name });
            tick.checked = on;
            var dot = el("span", { cls: "at-mdot" });
            dot.style.background = c.colour || "#8e879a";
            var row = el("label", { cls: "at-model" + (on ? " on" : "") + (ro ? " ro" : "") }, [tick,
                el("span", { cls: "at-mname" }, [dot, el("b", { text: c.name }), c.isNew ? el("span", { cls: "at-new", text: "New" }) : null]),
                el("span", { cls: "at-mabout", text: c.about || "" }),
                el("span", { cls: "at-mchips" }, [el("span", { cls: "at-chip", text: c.speed || "" }), el("span", { cls: "at-chip", text: "about " + (+c.minutes || 30) + " min" })])]);
            tick.addEventListener("change", function () {
                var ids = f.trainModels.filter(function (id) { return id !== c.id; });
                if (tick.checked) ids.push(c.id);
                f.trainModels = cat.map(function (x) { return x.id; }).filter(function (id) { return ids.indexOf(id) >= 0; });
                row.classList.toggle("on", tick.checked);
                paintSum();
            });
            list.appendChild(row);
        });
        paintSum();
        // Model in use: a model of a run, "v11/rfdetr-large"; a value from before (just "v8") is that run's RF-DETR Medium
        var sel = el("select", { cls: "at-inp", style: "width:min(460px,100%)", disabled: ro, "aria-label": "Model in use" });
        sel.appendChild(el("option", { value: "", text: "None yet" }));
        var models = (u && u.models) || [];
        var keyOf = function (m) { return m.version + "/" + (m.model || "rfdetr-medium"); };
        models.forEach(function (m) {
            sel.appendChild(el("option", { value: keyOf(m), text: u.useCase + " " + m.version + " · " + (m.modelName || "RF-DETR Medium") +
                (m.atText ? " · " + m.atText : "") + (m.map50 === null || m.map50 === undefined ? "" : " · mAP50 " + m.map50) }));
        });
        var cur = f.modelInUse && f.modelInUse.indexOf("/") < 0 ? f.modelInUse + "/rfdetr-medium" : f.modelInUse;
        if (cur && !models.some(function (m) { return keyOf(m) === cur; })) sel.appendChild(el("option", { value: cur, text: (u ? u.useCase + " " : "") + cur }));
        sel.value = cur;
        sel.addEventListener("change", function () { f.modelInUse = sel.value; });
        return el("div", { cls: "at-form" }, [
            fld("Models to train", el("div", { cls: "at-mwrap" }, [list, sum]),
                "Every training run trains the ticked models one after another on the GPU VM, on the same training set, and scores them on the same " +
                "test photos. Train the model shows them side by side. Build training set shows them; they are changed here."),
            fld("Epochs", ep),
            fld("Model in use", sel, "The trained model this use case works with. Pick it here, or press Use this model on Train the model. It is kept now; nothing reads it yet.")
        ]);
    }

    window.aiTrain = { mount: mount, isMounted: isMounted, read: read, readClasses: readClasses, classesSaved: classesSaved,
                       rowSaved: rowSaved, status: status, note: note };
})();

/* ============================================================================================
   aiReport — the Report Design panel (added 28 Oct 2026)

   A row of Source Type "Report Design" (REPORT) holds the house style the Report Design plugin
   restyles old .repx reports with: a main colour, a font, a logo, and "anything else" in the
   admin's own words. The BO (AGENTIC_AI_BLZ_DETL.cs) gets the fonts installed on the server
   (GetReportFonts) and calls, through Session.ExecJSAsync:
     aiReport.mount(elementId, owner, fontsJson, rowJson)  draw the panel into the Literal LIT_RPT_SET
     aiReport.isMounted(elementId, owner)                  after a redraw: put it back, keeping edits
     aiReport.read(elementId, owner)                       Save: the settings as the row keeps them (JSON)
     aiReport.note(elementId, text)                        one line of text instead of the panel
   Save sends read()'s text to the server (CheckReportSettings); the row keeps its tidied copy in
   RPT_SETTINGS. The look follows the mock the user approved (28 Oct 2026): colour swatches plus
   any colour, five common fonts plus "More fonts…" (every other font the server has, searchable,
   each name in its own font), a logo (PNG or JPG up to 200 KB), "Anything else?", and a live
   preview of the top of a report. Every report gets the white header: that is the plugin's rule,
   not a setting. owner is one per screen object, so unsaved edits never carry over to another
   screen; the Literal's own content belongs to Blazor and is never touched (the panel is one
   element added beside it). Admin input (file names, wishes) is only ever set with textContent.
   2-Nov-2026: a design template - a picture of a report design the reports copy instead of the
   main colour and font (the logo still applies). The agent chat's "Save as house style" puts one
   here (template.from = "chat"); a PNG or JPG can also be added here. mount takes the user's ID
   (userId) for "Added here by ... on ...".
   5-Nov-2026: preset looks - a Look picker (Classic, Minimal, Banded, Soft) on top, the look every
   chat starts with (a chat can pick its own). The preview became the approved prototype's
   example pictures: 3 example reports in the picked look, drawn by the API without the AI
   (Agent/ReportLookExample, through the session like the field picker above) and drawn again
   when the colour, the font or the logo changes. A design template wins over the look: the
   picker steps aside with the colour and the font. The old HTML preview stays as the fallback
   when the pictures can't be drawn.
   5-Nov-2026, later (the user: too many separate settings, too many words): three boxes - Look
   with the design template under it, Colour, font & logo, Anything else? - as the approved
   prototype; the grey sentences under each setting went, the important ones sit behind a "?"
   as in the training settings (Look, Design template, Main colour, Logo, Anything else?, the
   example). Only what depends on the state still shows as text (a template's note, warnings).
   ============================================================================================ */
(function () {
    var CSS_ID = "aireport-css-1";
    var FORMAT = "mecwise-report-settings/1";
    var LOGO_MAX = 200 * 1024;
    var TEMPLATE_PICK_MAX = 10 * 1024 * 1024;   // the picture chosen; it is kept shrunk to TEMPLATE_EDGE as a JPEG
    var TEMPLATE_EDGE = 1400;
    var WISHES_MAX = 2000;
    var DEFAULT_COLOUR = "#1F4A9A";
    var COLOURS = [["#1F4A9A", "DLS blue"], ["#1F3864", "Navy"], ["#1E6B52", "Green"], ["#0F6E6E", "Teal"],
                   ["#7A1F3D", "Maroon"], ["#4B4F58", "Charcoal"]];
    var COMMON = ["Tahoma", "Segoe UI", "Calibri", "Arial", "Verdana"];
    // The preset looks, as the API's ReportLooks words them, and the example reports their pictures are drawn on.
    var LOOKS = [["classic", "Classic", "White header, a dark bar behind the column titles, thin row lines, pale totals."],
                 ["minimal", "Minimal", "No filled bars: bold column titles with one thin line under them, white space, a line above the totals."],
                 ["banded", "Banded", "A band in your main colour across the top, a dark bar behind the column titles, light stripes, totals in a band of your main colour."],
                 ["soft", "Soft", "Nothing dark: column titles on a pale tint of your colour, light stripes, pale totals."]];
    var EXAMPLES = [["AD_EMPE_BANK", "Bank account list"], ["RPA-TRG-DTL", "Training list with totals"], ["PaySlip", "PaySlip (a form)"]];
    var CARD_EXAMPLE = "AD_EMPE_BANK";   // the look cards show this one
    var REDRAW_WAIT = 350;               // ms after the last colour change before asking for new pictures
    var states = window.__aiReportStates = window.__aiReportStates || {};   // elementId -> state; kept if this file loads again

    var CSS = [
        ".ar-panel { display:grid; grid-template-columns:minmax(0,1fr) minmax(0,520px); gap:26px; align-items:start; font-size:13px; color:#24212b; padding:4px 0 8px; }",
        "@media (max-width:1000px) { .ar-panel { grid-template-columns:minmax(0,1fr); } }",
        ".ar-ctrls { display:grid; gap:18px; min-width:0; }",
        ".ar-q-group { display:grid; gap:7px; min-width:0; }",
        // three boxes (5-Nov-2026): Look (with the design template), Colour, font & logo, Anything else?
        ".ar-grp { border:1px solid #ded8e7; border-radius:8px; background:#fff; padding:12px 14px 14px; display:grid; gap:12px; min-width:0; }",
        ".ar-grp-h { display:flex; align-items:center; gap:1px; font-size:13.5px; font-weight:700; margin:0; }",
        ".ar-opt { font-weight:400; color:#686272; font-size:12.5px; margin-left:4px; }",
        ".ar-row { display:grid; grid-template-columns:118px minmax(0,1fr); gap:6px 14px; align-items:center; min-width:0; }",
        "@media (max-width:600px) { .ar-row { grid-template-columns:minmax(0,1fr); } }",
        ".ar-lblrow { display:flex; align-items:center; gap:1px; font-size:12.5px; font-weight:700; min-width:0; }",
        // the design template's row: its name, box and button centred on one line; from the top while a template's (tall)
        // picture shows
        ".ar-sub { display:flex; align-items:center; gap:12px; flex-wrap:wrap; padding-top:10px; border-top:1px solid #efeaf4; }",
        ".ar-sub > .ar-lblrow { min-width:118px; min-height:32px; }",
        ".ar-sub .ar-tpl { align-items:center; }",
        ".ar-sub.ar-has-tpl, .ar-sub.ar-has-tpl .ar-tpl { align-items:flex-start; }",
        // the "?" guides, as the training settings' (at-q, at-tip)
        ".ar-qw { position:relative; display:inline-flex; }",
        ".ar-q { width:22px; height:22px; padding:0; margin:0; border:0; border-radius:50%; background:none; display:inline-grid; place-items:center; cursor:help; }",
        ".ar-q i { width:14px; height:14px; border-radius:50%; background:#77727f; color:#fff; font:700 10px/14px Roboto, Arial, sans-serif; font-style:normal; text-align:center; }",
        ".ar-q:hover i, .ar-q.on i { background:var(--epf-primary-color, #6A3EA1); }",
        ".ar-tip { position:absolute; top:calc(100% + 2px); left:0; z-index:30; width:max-content; max-width:min(340px, 80vw); background:#24212b; color:#fff; font-size:12px; font-weight:400; line-height:1.45; padding:8px 10px; border-radius:4px; box-shadow:0 6px 18px rgba(36,33,43,.25); white-space:normal; text-align:left; }",
        // the site's Bootstrap gives labels a bottom margin and buttons inherited line heights: zeroed here so rows line up
        ".ar-label { font-size:12.5px; font-weight:700; margin:0; }",
        ".ar-label span { font-weight:400; color:#686272; }",
        ".ar-hint { font-size:12px; color:#686272; margin:0; }",
        ".ar-warn, .ar-note { background:#fff5dd; border:1px solid #f2dca5; color:#7a5200; border-radius:4px; padding:8px 10px; font-size:12.5px; margin:0; }",
        ".ar-swatches { display:flex; flex-wrap:wrap; gap:8px; align-items:center; padding:3px; }",   // room for the picked ring
        ".ar-sw { width:30px; height:30px; border-radius:50%; border:2px solid #fff; box-shadow:0 0 0 1px #ded8e7; cursor:pointer; padding:0; margin:0; flex:none; }",
        ".ar-sw[aria-pressed='true'] { box-shadow:0 0 0 2px var(--epf-primary-color, #6A3EA1); }",
        ".ar-other { display:inline-flex; align-items:center; gap:6px; height:30px; box-sizing:border-box; margin:0; line-height:1; font-size:12.5px; color:#686272; border:1px dashed #ded8e7; border-radius:999px; padding:0 10px 0 4px; cursor:pointer; }",
        ".ar-other input { width:22px; height:22px; padding:0; margin:0; border:0; background:none; cursor:pointer; }",
        ".ar-hex { font-family:Consolas, 'Courier New', monospace; font-size:12px; color:#686272; }",
        ".ar-fontrow { display:flex; flex-wrap:wrap; align-items:center; gap:8px; }",
        ".ar-seg { display:inline-flex; flex-wrap:wrap; border:1px solid #ded8e7; border-radius:6px; overflow:hidden; background:#fff; }",
        // fixed height + centred text, and font-size-adjust so each font's letters come out the same height
        ".ar-seg button { display:inline-flex; align-items:center; justify-content:center; height:34px; box-sizing:border-box; margin:0; line-height:1; font-size:13px; font-size-adjust:0.52; padding:0 14px; border:0; border-right:1px solid #ded8e7; background:none; color:#24212b; cursor:pointer; }",
        ".ar-seg button:last-child { border-right:0; }",
        ".ar-seg button[aria-pressed='true'] { background:#7E4F98; color:#fff; }",
        ".ar-morebox { position:relative; }",
        ".ar-more { display:inline-flex; align-items:center; height:36px; box-sizing:border-box; margin:0; line-height:1; font-size:13px; font-size-adjust:0.52; padding:0 12px; border:1px solid #ded8e7; border-radius:6px; background:#fff; color:var(--epf-primary-color, #6A3EA1); cursor:pointer; }",
        ".ar-more[aria-pressed='true'] { background:#7E4F98; color:#fff; border-color:#7E4F98; }",
        ".ar-pop { position:absolute; z-index:20; top:calc(100% + 6px); left:0; width:300px; background:#fff; border:1px solid #ded8e7; border-radius:8px; box-shadow:0 10px 28px rgba(36,33,43,.18); padding:8px; display:grid; gap:6px; }",
        ".ar-pop[hidden] { display:none; }",
        ".ar-search { border:1px solid #e6c9ec; border-radius:6px; padding:6px 8px; font:inherit; font-size:13px; width:100%; box-sizing:border-box; }",
        ".ar-list { max-height:260px; overflow-y:auto; display:grid; }",
        ".ar-list button { text-align:left; border:0; background:none; margin:0; padding:7px 8px; border-radius:4px; font-size:15px; font-size-adjust:0.52; line-height:1.25; cursor:pointer; display:flex; justify-content:space-between; align-items:center; gap:8px; color:#24212b; }",
        ".ar-list button:hover { background:#f6f3fa; }",
        ".ar-list button[aria-selected='true'] { background:#e8def3; }",
        ".ar-empty { font-size:12.5px; color:#686272; padding:6px 8px; }",
        ".ar-popnote { margin:0; font-size:11.5px; color:#686272; padding:2px 4px; }",
        ".ar-logorow { display:flex; align-items:center; gap:12px; flex-wrap:wrap; }",
        ".ar-logobox { width:150px; height:52px; border:1px solid #ded8e7; border-radius:4px; display:grid; place-items:center; background:#fff; overflow:hidden; }",
        ".ar-logobox img { max-width:92%; max-height:80%; }",
        ".ar-logobox em { font-size:12px; color:#686272; font-style:normal; }",
        ".ar-btn { display:inline-flex; align-items:center; height:32px; box-sizing:border-box; margin:0; line-height:1; font-size:12.5px; color:var(--epf-primary-color, #6A3EA1); background:#fff; border:1px solid #e6c9ec; border-radius:4px; padding:0 12px; cursor:pointer; }",
        ".ar-file { display:none; }",
        ".ar-wish { border:1px solid #e6c9ec; border-radius:4px; padding:7px 10px; font:inherit; font-size:13px; resize:vertical; width:100%; box-sizing:border-box; color:#24212b; background:#fff; }",
        ".ar-pv { display:grid; gap:8px; min-width:0; }",
        ".ar-sheet { background:#fff; border:1px solid #ded8e7; border-radius:4px; box-shadow:0 2px 10px rgba(20,30,50,.08); padding:16px 18px 20px; color:#1f2329; font-size:9.5px; line-height:1.35; }",
        ".ar-r-logo { height:30px; display:flex; align-items:center; }",
        ".ar-r-logo img { height:30px; width:auto; }",
        ".ar-r-rule { height:2px; margin:8px 0 10px; }",
        ".ar-r-head { padding:8px 6px; display:grid; gap:6px; }",
        ".ar-r-top { display:grid; grid-template-columns:1fr auto 1fr; align-items:start; gap:8px; }",
        ".ar-r-c { font-weight:700; text-align:center; }",
        ".ar-r-m { color:#5e6575; text-align:right; font-size:8.5px; display:grid; gap:2px; }",
        ".ar-r-co { font-weight:700; font-size:9px; }",
        ".ar-r-title { font-weight:700; font-size:12px; }",
        ".ar-r-cols, .ar-r-row { display:grid; grid-template-columns:15% 9% 8% 30% 14% 24%; padding:6px; }",
        ".ar-r-cols { background:#2E3A4F; color:#fff; font-weight:700; font-size:8px; padding:5px 6px; margin-top:8px; line-height:1.2; }",
        ".ar-r-grp { font-weight:700; padding:6px 6px 2px; display:grid; grid-template-columns:24% 1fr; }",
        ".ar-r-row { border-bottom:1px solid #d5dbe5; }",
        ".ar-r-mid { text-align:center; }",
        ".ar-tpl { display:flex; gap:12px; align-items:flex-start; flex-wrap:wrap; }",
        ".ar-tplbox { width:150px; min-height:56px; border:1px solid #ded8e7; border-radius:4px; background:#fff; display:grid; place-items:center; overflow:hidden; flex:none; }",
        ".ar-tplbox img { width:100%; height:auto; display:block; }",
        ".ar-tplbox em { font-size:12px; color:#686272; font-style:normal; padding:10px; text-align:center; }",
        ".ar-tplinfo { display:grid; gap:6px; min-width:0; flex:1; }",
        ".ar-tplname { font-weight:700; overflow-wrap:anywhere; }",
        ".ar-off { opacity:.45; pointer-events:none; }",
        ".ar-pvtpl { width:100%; height:auto; display:block; border:1px solid #ded8e7; border-radius:4px; background:#fff; box-shadow:0 2px 10px rgba(20,30,50,.08); }",
        // anything hidden stays hidden, whatever display its class gives it
        ".ar-panel [hidden] { display:none !important; }",
        // the look picker (the approved prototype's cards)
        ".ar-looks { display:grid; grid-template-columns:repeat(auto-fill, minmax(150px, 1fr)); gap:10px; }",
        ".ar-lk { border:1px solid #ded8e7; border-radius:8px; background:#fff; padding:0; margin:0; overflow:hidden; cursor:pointer; text-align:left; display:grid; grid-template-rows:auto 1fr; color:#24212b; font:inherit; line-height:normal; }",
        ".ar-lk:hover { border-color:var(--epf-primary-color, #6A3EA1); }",
        ".ar-lk[aria-pressed='true'] { border-color:var(--epf-primary-color, #6A3EA1); box-shadow:0 0 0 2px var(--epf-primary-color, #6A3EA1); }",
        ".ar-lk-pic { display:block; height:118px; overflow:hidden; border-bottom:1px solid #eee; background:#f6f3fa; }",
        ".ar-lk-pic img { width:100%; height:100%; object-fit:cover; object-position:top; display:block; transition:opacity .2s; }",
        ".ar-lk-txt { padding:7px 9px 9px; display:grid; gap:2px; }",
        ".ar-lk-nm { font-size:12.5px; font-weight:700; display:flex; align-items:center; justify-content:space-between; gap:6px; }",
        ".ar-lk-ds { font-size:11.5px; color:#686272; line-height:1.35; }",
        ".ar-lk-tag { font-size:10px; font-weight:700; color:#fff; background:var(--epf-primary-color, #6A3EA1); border-radius:3px; padding:1px 5px; }",
        // the example pictures on the right
        ".ar-pvhead { display:flex; flex-wrap:wrap; align-items:center; gap:6px 12px; }",
        ".ar-redraw { font-size:12px; font-weight:500; background:linear-gradient(90deg, #66708a 0%, #66708a 38%, #16213d 50%, #66708a 62%, #66708a 100%); background-size:250% 100%; -webkit-background-clip:text; background-clip:text; color:transparent; animation:ar-shimmer 1.8s linear infinite; }",
        "@keyframes ar-shimmer { from { background-position:100% 0; } to { background-position:-150% 0; } }",
        ".ar-pvtabs { display:inline-flex; flex-wrap:wrap; justify-self:start; border:1px solid #ded8e7; border-radius:6px; overflow:hidden; background:#fff; }",
        ".ar-pvtabs button { font-size:12px; line-height:1.3; margin:0; padding:5px 11px; border:0; border-right:1px solid #ded8e7; background:none; color:#444; cursor:pointer; }",
        ".ar-pvtabs button:last-child { border-right:0; }",
        ".ar-pvtabs button[aria-pressed='true'] { background:#7E4F98; color:#fff; }",
        ".ar-pvsheet { border:1px solid #ded8e7; border-radius:4px; background:#fff; box-shadow:0 2px 10px rgba(20,30,50,.08); padding:0; margin:0; cursor:zoom-in; display:block; width:100%; min-height:200px; overflow:hidden; }",
        ".ar-pvsheet img { display:block; width:100%; height:auto; transition:opacity .2s; }",
        ".ar-dim img { opacity:.35; }",
        "#ar-viewer { position:fixed; inset:0; z-index:10001; background:rgba(0,0,0,.8); display:flex; flex-direction:column; align-items:center; justify-content:center; gap:10px; padding:20px; box-sizing:border-box; cursor:zoom-out; }",
        "#ar-viewer[hidden] { display:none; }",
        "#ar-viewer img { max-width:95%; max-height:85%; object-fit:contain; background:#fff; box-shadow:0 4px 24px rgba(0,0,0,.5); }",
        "#ar-viewer div { color:#fff; font-size:13px; text-align:center; }",
        "#ar-viewer small { display:block; color:#bbb; font-size:12px; margin-top:4px; }",
        "@media (prefers-reduced-motion: reduce) { .ar-redraw { animation:none; color:#66708a; } }"
    ].join("\n");

    function css() {
        if (!document.getElementById(CSS_ID)) {
            var s = document.createElement("style");
            s.id = CSS_ID;
            s.textContent = CSS;
            document.head.appendChild(s);
        }
    }

    function el(tag, attrs, kids) {
        var e = document.createElement(tag);
        attrs = attrs || {};
        Object.keys(attrs).forEach(function (k) {
            var v = attrs[k];
            if (v === null || v === undefined || v === false) return;
            if (k === "cls") e.className = v;
            else if (k === "text") e.textContent = v;
            else if (k === "value") e.value = v;
            else if (k.indexOf("on") === 0) e.addEventListener(k.substring(2), v);
            else e.setAttribute(k, v === true ? "" : v);
        });
        (kids || []).forEach(function (c) {
            if (c === null || c === undefined || c === false) return;
            e.appendChild(typeof c === "string" ? document.createTextNode(c) : c);
        });
        return e;
    }
    function parse(json) { try { return json ? JSON.parse(json) : null; } catch (x) { return null; } }
    function fontStack(name) { return "'" + String(name).replace(/'/g, "") + "', sans-serif"; }

    // The guides behind the "?"s (5-Nov-2026: the grey sentences that used to sit under each setting)
    var GUIDE = {
        look: "The look every new chat starts with. People can still ask for another look in a chat.",
        template: "A picture of a report design for the reports to copy (PNG or JPG). While it's set, it replaces the look, the colour and the font. For a PDF: upload it in the agent chat, ask it to copy the design, then press Save as house style under it.",
        colour: "Every look uses it: titles, bands and the pale tints. The example pictures are drawn again in it by the program, without the AI.",
        logo: "PNG or JPG, up to 200 KB. Only added to reports that don't already have a logo of their own.",
        wishes: "Extra wishes in your own words, e.g. make totals bold. The AI reads them after the look.",
        example: "Examples, made once and drawn again in your colour without the AI. Your own reports will differ: to see yours in each look, ask “show me the looks” in the chat."
    };

    // A "?" with its guide, as the training settings have them (27-Oct-2026): it shows while the mouse is on the "?" or the
    // "?" has the keyboard, and after a tap until a tap elsewhere or Escape; one at a time.
    var tipNo = 0, openTip = null;
    function guideTip(label, text) {
        var tid = "ar-tip-" + (++tipNo), pinned = false, me = {};
        var tip = el("span", { cls: "ar-tip", role: "tooltip", id: tid, hidden: true, text: text });
        var q = el("button", { type: "button", cls: "ar-q", "aria-label": "About " + label, "aria-describedby": tid,
                               onfocus: function () { me.show(); },
                               onblur: function () { me.hide(true); },
                               onclick: function () { pinned = !pinned; q.classList.toggle("on", pinned); if (pinned) me.show(); else me.hide(true); } },
                         [el("i", { "aria-hidden": "true", text: "?" })]);
        me.show = function () {
            if (openTip && openTip !== me) openTip.hide(true);
            openTip = me;
            tip.style.left = "0px";
            tip.style.top = tip.style.bottom = "";
            tip.hidden = false;
            // inside the panel sideways; above the "?" when the screen has no room below it
            var r = tip.getBoundingClientRect(), qr = q.getBoundingClientRect(), p = (q.closest(".ar-panel") || document.body).getBoundingClientRect();
            tip.style.left = Math.max(Math.min(0, p.right - 4 - r.right), p.left + 4 - r.left) + "px";
            if (r.bottom > window.innerHeight - 4 && qr.top - r.height - 2 > 4) { tip.style.top = "auto"; tip.style.bottom = "calc(100% + 2px)"; }
        };
        me.hide = function (force) {
            if (pinned && !force) return;
            pinned = false;
            q.classList.remove("on");
            tip.hidden = true;
            if (openTip === me) openTip = null;
        };
        return el("span", { cls: "ar-qw", onmouseenter: function () { me.show(); }, onmouseleave: function () { me.hide(false); } }, [q, tip]);
    }
    document.addEventListener("keydown", function (e) { if (e.key === "Escape" && openTip) openTip.hide(true); });
    document.addEventListener("pointerdown", function (e) { if (openTip && !(e.target.closest && e.target.closest(".ar-qw"))) openTip.hide(true); });

    // A setting's name, with "(optional)" and its "?" when it has them
    function named(text, guide, opt) {
        return el("span", { cls: "ar-lblrow" }, [text, opt ? el("span", { cls: "ar-opt", text: opt }) : null, guide ? guideTip(text, guide) : null]);
    }

    // The server's spelling of a font, or null when the server doesn't have it.
    function installedName(fonts, name) {
        var low = String(name || "").toLowerCase();
        for (var i = 0; i < fonts.length; i++) if (String(fonts[i]).toLowerCase() === low) return fonts[i];
        return null;
    }

    // The settings a new row starts with, or the row's saved ones.
    function begin(fonts, saved) {
        var first = null;
        COMMON.some(function (n) { first = installedName(fonts, n); return !!first; });
        var f = { look: LOOKS[0][0], mainColour: DEFAULT_COLOUR, font: first || fonts[0] || "Arial", logo: null, extraWishes: "", template: null };
        if (saved && saved.format === FORMAT) {
            if (lookOf(saved.look)) f.look = lookOf(saved.look)[0];
            if (/^#[0-9A-Fa-f]{6}$/.test(saved.mainColour || "")) f.mainColour = saved.mainColour.toUpperCase();
            if (saved.font) f.font = saved.font;      // kept even if the server no longer has it: the panel says so
            if (saved.logo && saved.logo.data) f.logo = { name: saved.logo.name || "logo", data: saved.logo.data };
            if (typeof saved.extraWishes === "string") f.extraWishes = saved.extraWishes;
            var t = saved.template;
            if (t && /^data:image\/(png|jpeg);base64,/.test(t.image || "")) {
                f.template = { name: String(t.name || "design"), image: t.image, by: String(t.by || ""), on: String(t.on || ""), from: String(t.from || "") };
            }
        }
        return f;
    }

    // A look's [key, name, words], or null.
    function lookOf(key) {
        var k = String(key || "").toLowerCase();
        for (var i = 0; i < LOOKS.length; i++) if (LOOKS[i][0] === k) return LOOKS[i];
        return null;
    }

    function attach(host, root) {
        Array.prototype.slice.call(host.children).forEach(function (c) {
            if (c !== root && c.classList && (c.classList.contains("ar-panel") || c.classList.contains("ar-note"))) host.removeChild(c);
        });
        if (!host.contains(root)) host.appendChild(root);
    }

    function mount(elementId, owner, fontsJson, rowJson, userId, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { mount(elementId, owner, fontsJson, rowJson, userId, tries + 1); }, 50);
            return false;
        }
        css();
        var st = states[elementId];
        if (!st || st.owner !== owner) {
            st = states[elementId] = { owner: owner, root: el("div", { cls: "ar-panel" }), fonts: [], form: null, startJson: null, ui: null, logoMsg: "", tplMsg: "",
                                       saved: null, pv: EXAMPLES[0][0], pics: {}, gen: 0, drawnKey: "", picMsg: "", timer: 0 };
        }
        if (typeof userId === "string") st.userId = userId;
        var fonts = parse(fontsJson);
        if (Array.isArray(fonts) && fonts.length) st.fonts = fonts.map(String);
        // A screen redraw mounts again with the same row text: keep the unsaved edits. New row text (another record, or
        // the tidied copy a Save just kept) starts the panel from it.
        if (!st.form || st.startJson !== (rowJson || "")) {
            st.form = begin(st.fonts, parse(rowJson));
            st.startJson = rowJson || "";
            // what the row has saved: the look card that says SAVED, and "(not saved yet)" over the example
            st.saved = { look: st.form.look, mainColour: st.form.mainColour, font: st.form.font };
        }
        if (!st.ui) build(st);
        attach(host, st.root);
        sync(st);
        return true;
    }

    function isMounted(elementId, owner) {
        var st = states[elementId], host = document.getElementById(elementId);
        if (!(st && st.owner === owner && host)) return false;
        if (!host.contains(st.root)) attach(host, st.root);
        return host.contains(st.root);
    }

    function read(elementId, owner) {
        var st = states[elementId];
        if (!st || st.owner !== owner || !st.form) return "";
        var f = st.form;
        return JSON.stringify({
            format: FORMAT,
            look: f.look,
            mainColour: f.mainColour,
            font: f.font,
            logo: f.logo ? { name: f.logo.name, data: f.logo.data } : null,
            extraWishes: f.extraWishes || "",
            template: f.template ? { name: f.template.name, image: f.template.image, by: f.template.by, on: f.template.on, from: f.template.from } : null
        });
    }

    function note(elementId, text, tries) {
        var host = document.getElementById(elementId);
        if (!host) {
            tries = tries || 0;
            if (tries < 60) setTimeout(function () { note(elementId, text, tries + 1); }, 50);
            return false;
        }
        css();
        attach(host, el("div", { cls: "ar-note", text: text || "" }));
        return true;
    }

    // ---- drawing: built once per state, then sync() keeps it in step ---------------------------

    function build(st) {
        var ui = st.ui = {};
        var id = "ar-" + st.owner;

        // Look: the four preset looks as cards, each with its example picture (drawn by the API, see pictures())
        ui.lookCards = {};
        ui.looks = el("div", { cls: "ar-looks", role: "group", "aria-label": "Look" });
        LOOKS.forEach(function (l) {
            var img = el("img", { alt: "" });
            var tag = el("span", { cls: "ar-lk-tag", text: "SAVED", hidden: true });
            var card = el("button", { type: "button", cls: "ar-lk", "aria-pressed": "false", "data-look": l[0],
                                      onclick: function () { st.form.look = l[0]; sync(st); } },
                          [el("span", { cls: "ar-lk-pic" }, [img]),
                           el("span", { cls: "ar-lk-txt" }, [el("span", { cls: "ar-lk-nm" }, [el("span", { text: l[1] }), tag]),
                                                             el("span", { cls: "ar-lk-ds", text: l[2] })])]);
            ui.lookCards[l[0]] = { card: card, img: img, tag: tag };
            ui.looks.appendChild(card);
        });
        // the cards alone: they grey out under a design template, the template's own row beside them does not
        ui.lookGroup = el("div", { cls: "ar-q-group" }, [ui.looks]);

        // Main colour
        ui.swatches = el("div", { cls: "ar-swatches", role: "group", "aria-label": "Main colour" });
        COLOURS.forEach(function (c) {
            ui.swatches.appendChild(el("button", {
                type: "button", cls: "ar-sw", title: c[1] + " " + c[0], "aria-label": c[1], "data-c": c[0],
                style: "background:" + c[0], onclick: function () { st.form.mainColour = c[0]; sync(st); }
            }));
        });
        ui.pick = el("input", { type: "color", "aria-label": "Pick any colour", oninput: function () { st.form.mainColour = ui.pick.value.toUpperCase(); sync(st); } });
        ui.hex = el("span", { cls: "ar-hex" });
        ui.swatches.appendChild(el("label", { cls: "ar-other", title: "Pick any colour" }, [ui.pick, "Other…"]));
        ui.swatches.appendChild(ui.hex);

        // Font: the five common ones the server has, then "More fonts…" for everything else it has
        ui.seg = el("div", { cls: "ar-seg", role: "group", "aria-label": "Common fonts" });
        ui.common = [];
        COMMON.forEach(function (n) {
            var real = installedName(st.fonts, n);
            if (!real) return;
            ui.common.push(real);
            ui.seg.appendChild(el("button", { type: "button", text: real, "data-f": real, style: "font-family:" + fontStack(real),
                                              onclick: function () { st.form.font = real; closeMore(st); sync(st); } }));
        });
        ui.others = st.fonts.filter(function (f) { return ui.common.indexOf(f) < 0; });
        ui.moreBtn = el("button", { type: "button", cls: "ar-more", "aria-expanded": "false", "aria-controls": id + "-fonts",
                                    onclick: function () { if (ui.pop.hidden) openMore(st); else closeMore(st); } }, ["More fonts…"]);
        ui.search = el("input", { type: "search", cls: "ar-search", placeholder: "Search fonts", "aria-label": "Search fonts",
                                  oninput: function () { fillMore(st); } });
        ui.list = el("div", { cls: "ar-list", role: "listbox", "aria-label": "Other fonts on the report server" });
        ui.pop = el("div", { cls: "ar-pop", id: id + "-fonts", hidden: true,
                             onkeydown: function (e) { if (e.key === "Escape") { closeMore(st); ui.moreBtn.focus(); } } },
                    [ui.search, ui.list, el("p", { cls: "ar-popnote", text: ui.others.length + " more fonts are installed on the report server." })]);
        ui.more = el("div", { cls: "ar-morebox" }, [ui.moreBtn, ui.pop]);
        document.addEventListener("click", function (e) { if (!ui.pop.hidden && !ui.more.contains(e.target)) closeMore(st); });
        ui.fontWarn = el("p", { cls: "ar-warn", hidden: true });

        // Logo
        ui.logoBox = el("div", { cls: "ar-logobox" });
        ui.file = el("input", { type: "file", cls: "ar-file", accept: ".png,.jpg,.jpeg,image/png,image/jpeg", onchange: function () { takeLogo(st); } });
        ui.change = el("button", { type: "button", cls: "ar-btn", onclick: function () { ui.file.click(); } });
        ui.remove = el("button", { type: "button", cls: "ar-btn", text: "Remove", onclick: function () { st.form.logo = null; st.logoMsg = ""; sync(st); } });
        ui.logoMsg = el("p", { cls: "ar-warn", hidden: true });

        // Design template: a picture of a report design the reports copy instead of the colour and font
        ui.tplBox = el("div", { cls: "ar-tplbox" });
        ui.tplName = el("div", { cls: "ar-tplname" });
        ui.tplWho = el("p", { cls: "ar-hint" });
        ui.tplFile = el("input", { type: "file", cls: "ar-file", accept: ".png,.jpg,.jpeg,image/png,image/jpeg", onchange: function () { takeTemplate(st); } });
        ui.tplAdd = el("button", { type: "button", cls: "ar-btn", onclick: function () { ui.tplFile.click(); } });
        ui.tplRemove = el("button", { type: "button", cls: "ar-btn", text: "Remove", onclick: function () { st.form.template = null; st.tplMsg = ""; sync(st); } });
        ui.tplMsg = el("p", { cls: "ar-warn", hidden: true });
        ui.tplHint = el("p", { cls: "ar-hint" });

        // Anything else
        ui.wish = el("textarea", { cls: "ar-wish", id: id + "-wish", rows: "3", maxlength: String(WISHES_MAX), "aria-label": "Anything else?",
                                   placeholder: "Extra wishes in your own words, e.g. make totals bold",
                                   oninput: function () { st.form.extraWishes = ui.wish.value; } });

        // Preview: a quick HTML copy of the top of a report page
        ui.pvLogo = el("img", { alt: "" });
        ui.pvLogoRow = el("div", { cls: "ar-r-logo" }, [ui.pvLogo]);
        ui.pvRule = el("div", { cls: "ar-r-rule" });
        ui.pvTitle = el("div", { cls: "ar-r-title", text: "EMPLOYEE BANK ACCOUNT AUDIT TRAIL FROM 02/03/2026 TO 31/03/2026" });
        var row = function (cells) { return el("div", { cls: "ar-r-row" }, cells.map(function (t, i) { return el("span", { cls: i === 4 ? "ar-r-mid" : null, text: t }); })); };
        ui.sheet = el("div", { cls: "ar-sheet" }, [
            ui.pvLogoRow, ui.pvRule,
            el("div", { cls: "ar-r-head" }, [
                el("div", { cls: "ar-r-top" }, [el("span"), el("span", { cls: "ar-r-c", text: "CONFIDENTIAL" }),
                    el("span", { cls: "ar-r-m" }, [el("span", { text: "Print Date 02/03/2026   9:14:00 AM" }), el("span", { text: "Page 1 of 1" })])]),
                el("div", { cls: "ar-r-co", text: "SAMPLE COMPANY PTE LTD" }),
                ui.pvTitle
            ]),
            el("div", { cls: "ar-r-cols" }, ["EMPE ID / NAME", "BK CD", "BK BR", "BK ACCOUNT", "AUDIT COMMAND", "USER LOG / TIME LOG"]
                .map(function (t, i) { return el("span", { cls: i === 4 ? "ar-r-mid" : null, text: t }); })),
            el("div", { cls: "ar-r-grp" }, [el("span", { text: "E010231" }), el("span", { text: "TAN WEI MING" })]),
            row(["", "DBS", "DBS", "100-345678-0", "A", "ADMIN 02/03/2026 09:14 AM"]),
            row(["", "OCBC", "OCBC", "113-346789-1", "U", "HRUSER1 05/03/2026 10:01 AM"]),
            row(["", "UOB", "UOB", "126-347900-2", "U", "PAYROLL2 08/03/2026 10:48 AM"])
        ]);

        // A template replaces the look, the colour and the font: those three are greyed out while there is one. Each is a
        // row of the Colour, font & logo box: its name (with a "?" where it needs one) beside its control.
        ui.colourGroup = el("div", { cls: "ar-row" }, [named("Main colour", GUIDE.colour), ui.swatches]);
        ui.fontGroup = el("div", { cls: "ar-row" }, [named("Font"),
            el("div", { cls: "ar-q-group" }, [el("div", { cls: "ar-fontrow" }, [ui.seg, ui.more]), ui.fontWarn])]);
        ui.logoRow = el("div", { cls: "ar-row" }, [named("Logo", GUIDE.logo),
            el("div", { cls: "ar-q-group" }, [el("div", { cls: "ar-logorow" }, [ui.logoBox, ui.change, ui.remove, ui.file]), ui.logoMsg])]);
        ui.pvTpl = el("img", { cls: "ar-pvtpl", alt: "The design template", hidden: true });

        // The example pictures: an example report in the picked look (3 to choose from); click = bigger.
        ui.pvTitle2 = el("span", { cls: "ar-label" });
        ui.redraw = el("span", { cls: "ar-redraw", text: "Redrawing the examples in your colour…", hidden: true });
        ui.pvTabs = el("div", { cls: "ar-pvtabs", role: "group", "aria-label": "Example report" });
        EXAMPLES.forEach(function (x) {
            ui.pvTabs.appendChild(el("button", { type: "button", "data-r": x[0], text: x[1], "aria-pressed": "false",
                                                 onclick: function () { st.pv = x[0]; sync(st); } }));
        });
        ui.pvImg = el("img", { alt: "" });
        ui.pvSheet = el("button", { type: "button", cls: "ar-pvsheet", title: "Click to enlarge",
                                    onclick: function () { if (ui.pvImg.getAttribute("src")) zoom(ui.pvImg.getAttribute("src"), ui.pvImg.alt); } }, [ui.pvImg]);
        ui.picMsg = el("p", { cls: "ar-warn", hidden: true });
        ui.pvQ = guideTip("Example", GUIDE.example);

        // Three boxes: Look (with the design template, which replaces it), Colour, font & logo, Anything else?
        st.root.textContent = "";
        st.root.appendChild(el("div", { cls: "ar-ctrls" }, [
            el("div", { cls: "ar-grp" }, [
                el("div", { cls: "ar-grp-h" }, ["Look", guideTip("Look", GUIDE.look)]),
                ui.lookGroup,
                ui.tplRow = el("div", { cls: "ar-sub" }, [named("Design template", GUIDE.template, "(optional)"),
                    el("div", { cls: "ar-tpl" }, [ui.tplBox, el("div", { cls: "ar-tplinfo" }, [ui.tplName, ui.tplWho,
                        el("div", { cls: "ar-logorow" }, [ui.tplAdd, ui.tplRemove, ui.tplFile])])])]),
                ui.tplMsg, ui.tplHint]),
            el("div", { cls: "ar-grp" }, [el("div", { cls: "ar-grp-h", text: "Colour, font & logo" }), ui.colourGroup, ui.fontGroup, ui.logoRow]),
            el("div", { cls: "ar-grp" }, [
                el("div", { cls: "ar-grp-h" }, ["Anything else?", el("span", { cls: "ar-opt", text: "(optional)" }), guideTip("Anything else?", GUIDE.wishes)]),
                ui.wish])
        ]));
        ui.pvHint = el("p", { cls: "ar-hint" });
        // ui.sheet, the quick HTML preview from before the looks, only shows when the pictures can't be drawn
        st.root.appendChild(el("div", { cls: "ar-pv" }, [el("div", { cls: "ar-pvhead" }, [el("span", { cls: "ar-lblrow" }, [ui.pvTitle2, ui.pvQ]), ui.redraw]),
                                                         ui.pvTabs, ui.pvSheet, ui.picMsg, ui.sheet, ui.pvTpl, ui.pvHint]));
    }

    // ---- the example pictures (5-Nov-2026) ------------------------------------------------------

    function logoKey(f) { return f.logo ? f.logo.data.length + ":" + f.logo.data.slice(-32) : "-"; }

    function picKey(f, look, report, small) { return [look, report, f.mainColour, f.font, logoKey(f), small ? "s" : "p"].join("|"); }

    // The pictures for the look, colour, font and logo now picked: asked for again only when one of those (or the example)
    // changed, a moment after the last change, so a colour being dragged asks once. A picture fetched before shows at once.
    function pictures(st) {
        var f = st.form;
        if (f.template) return;
        var key = [f.look, st.pv, f.mainColour, f.font, logoKey(f)].join("|");
        if (key === st.drawnKey) return;
        st.drawnKey = key;
        var gen = ++st.gen;
        showPictures(st);
        clearTimeout(st.timer);
        st.timer = setTimeout(function () { fetchAll(st, gen); }, REDRAW_WAIT);
    }

    // What is there for the current choices goes up; the rest dims until it comes.
    function showPictures(st) {
        var f = st.form, ui = st.ui, waiting = false;
        LOOKS.forEach(function (l) {
            var hit = st.pics[picKey(f, l[0], CARD_EXAMPLE, true)], c = ui.lookCards[l[0]];
            if (hit && hit.src) {
                c.img.src = hit.src;
                c.img.alt = EXAMPLES[0][1] + " in the " + l[1] + " look";
                c.img.style.opacity = "";
            } else {
                waiting = true;
                c.img.style.opacity = c.img.getAttribute("src") ? ".35" : "";
            }
        });
        var big = st.pics[picKey(f, f.look, st.pv, false)];
        if (big && big.src) {
            ui.pvImg.src = big.src;
            ui.pvImg.style.opacity = "";
        } else {
            waiting = true;
            ui.pvImg.style.opacity = ui.pvImg.getAttribute("src") ? ".35" : "";
        }
        ui.redraw.hidden = !waiting || !!f.template || !!st.picFail;
    }

    async function fetchAll(st, gen) {
        var f = st.form, errors = [];
        var jobs = LOOKS.map(function (l) { return [l[0], CARD_EXAMPLE, true]; });
        jobs.push([f.look, st.pv, false]);
        await Promise.all(jobs.map(function (j) {
            return fetchPic(st, j[0], j[1], j[2]).then(function (r) {
                if (r && r.err) errors.push(r.err);
                if (gen === st.gen) showPictures(st);
            });
        }));
        if (gen !== st.gen) return;
        // Nothing to show at all: the quick HTML preview instead, and why.
        st.picMsg = errors.length ? errors[0] : "";
        st.picFail = errors.length > 0 && !((st.pics[picKey(f, f.look, st.pv, false)] || {}).src);
        sync(st);
    }

    // One picture from the API (Agent/ReportLookExample), through the session as the field picker above talks to it; kept
    // per look, example, colour, font and logo, so going back to a colour is instant. A failed one is asked for again later.
    function fetchPic(st, look, report, small) {
        var f = st.form, key = picKey(f, look, report, small);
        var hit = st.pics[key];
        if (hit) return hit.promise || Promise.resolve(hit);
        if (Object.keys(st.pics).length > 80) st.pics = {};
        var body = JSON.stringify({ look: look, report: report, mainColour: f.mainColour, font: f.font, logo: f.logo ? f.logo.data : null, small: !!small });
        var entry = {};
        entry.promise = (async function () {
            try {
                if (!window._sessionInstance) throw new Error("no session");
                var ret = await window._sessionInstance.invokeMethodAsync("PostJsonStringAsync", "Agent/ReportLookExample", body);
                var r = ret ? JSON.parse(ret) : null;
                if (r && r.ok && /^data:image\/jpeg;base64,/.test(r.image || "")) entry.src = r.image;
                else entry.err = (r && r.message) || "The example pictures could not be drawn.";
            } catch (x) {
                entry.err = "The example pictures could not be loaded. Open the row again in a moment.";
            }
            delete entry.promise;
            if (entry.err && st.pics[key] === entry) delete st.pics[key];
            return entry;
        })();
        st.pics[key] = entry;
        return entry.promise;
    }

    // A picture big, over the whole screen; click or Esc closes it.
    function zoom(src, label) {
        var v = document.getElementById("ar-viewer");
        if (!v) {
            v = el("div", { id: "ar-viewer", role: "dialog", "aria-modal": "true", "aria-label": "Example picture", tabindex: "-1", hidden: true,
                            onclick: function () { v.hidden = true; } },
                   [el("img", { alt: "" }), el("div", {}, [el("span"), el("small", { text: "Click anywhere to close" })])]);
            document.addEventListener("keydown", function (e) { if (e.key === "Escape" && !v.hidden) v.hidden = true; });
            document.body.appendChild(v);
        }
        v.querySelector("img").src = src;
        v.querySelector("img").alt = label || "";
        v.querySelector("span").textContent = label || "";
        v.hidden = false;
        v.focus();
    }

    // "Saved from the agent chat by EPLATFORM on 02/11/2026" / "Added here by ... on ...".
    function whoLine(t) {
        var s = t.from === "chat" ? "Saved from the agent chat" : "Added here";
        if (t.by) s += " by " + t.by;
        if (t.on) s += " on " + t.on;
        return s + ".";
    }

    function today() {
        var d = new Date(), two = function (n) { return (n < 10 ? "0" : "") + n; };
        return two(d.getDate()) + "/" + two(d.getMonth() + 1) + "/" + d.getFullYear();
    }

    // A PNG or JPG of a report design, kept as a JPEG of at most TEMPLATE_EDGE pixels a side (what the AI looks at).
    function takeTemplate(st) {
        var ui = st.ui, file = ui.tplFile.files && ui.tplFile.files[0];
        ui.tplFile.value = "";
        if (!file) return;
        if (!/\.(png|jpe?g)$/i.test(file.name || "")) { st.tplMsg = "Please choose a PNG or JPG picture. (For a PDF, see below.)"; sync(st); return; }
        if (file.size > TEMPLATE_PICK_MAX) { st.tplMsg = "That picture is " + Math.round(file.size / 1048576) + " MB. Please use one under 10 MB."; sync(st); return; }
        var url = URL.createObjectURL(file), img = new Image();
        img.onload = function () {
            URL.revokeObjectURL(url);
            var k = Math.min(1, TEMPLATE_EDGE / Math.max(img.naturalWidth, img.naturalHeight));
            var c = document.createElement("canvas");
            c.width = Math.max(1, Math.round(img.naturalWidth * k));
            c.height = Math.max(1, Math.round(img.naturalHeight * k));
            var g = c.getContext("2d");
            g.fillStyle = "#ffffff";
            g.fillRect(0, 0, c.width, c.height);
            g.drawImage(img, 0, 0, c.width, c.height);
            st.form.template = { name: file.name, image: c.toDataURL("image/jpeg", 0.85), by: st.userId || "", on: today(), from: "panel" };
            st.tplMsg = "";
            sync(st);
        };
        img.onerror = function () { URL.revokeObjectURL(url); st.tplMsg = "The picture could not be read. Please choose it again."; sync(st); };
        img.src = url;
    }

    function openMore(st) {
        var ui = st.ui;
        ui.pop.hidden = false;
        ui.moreBtn.setAttribute("aria-expanded", "true");
        ui.search.value = "";
        fillMore(st);
        ui.search.focus();
    }

    function closeMore(st) {
        if (!st.ui) return;
        st.ui.pop.hidden = true;
        st.ui.moreBtn.setAttribute("aria-expanded", "false");
    }

    function fillMore(st) {
        var ui = st.ui, q = ui.search.value.trim().toLowerCase();
        var hits = ui.others.filter(function (f) { return f.toLowerCase().indexOf(q) >= 0; });
        ui.list.textContent = "";
        hits.forEach(function (f) {
            var picked = f === st.form.font;
            ui.list.appendChild(el("button", { type: "button", role: "option", "aria-selected": picked ? "true" : "false",
                                               onclick: function () { st.form.font = f; closeMore(st); sync(st); } },
                                   [el("span", { text: f, style: "font-family:" + fontStack(f) }), picked ? "✓" : null]));
        });
        if (!hits.length) ui.list.appendChild(el("div", { cls: "ar-empty", text: "No installed font matches \"" + ui.search.value + "\"." }));
    }

    function takeLogo(st) {
        var ui = st.ui, file = ui.file.files && ui.file.files[0];
        ui.file.value = "";
        if (!file) return;
        if (!/\.(png|jpe?g)$/i.test(file.name || "")) { st.logoMsg = "Please choose a PNG or JPG picture."; sync(st); return; }
        if (file.size > LOGO_MAX) { st.logoMsg = "That picture is " + Math.round(file.size / 1024) + " KB. Please use one under 200 KB."; sync(st); return; }
        var reader = new FileReader();
        reader.onload = function () {
            var data = String(reader.result || "");
            if (!/^data:image\/(png|jpeg);base64,/.test(data)) { st.logoMsg = "Please choose a PNG or JPG picture."; sync(st); return; }
            st.form.logo = { name: file.name, data: data };
            st.logoMsg = "";
            sync(st);
        };
        reader.onerror = function () { st.logoMsg = "The picture could not be read. Please choose it again."; sync(st); };
        reader.readAsDataURL(file);
    }

    function sync(st) {
        var ui = st.ui, f = st.form;
        if (!ui || !f) return;

        Array.prototype.forEach.call(ui.swatches.querySelectorAll(".ar-sw"), function (b) {
            b.setAttribute("aria-pressed", b.getAttribute("data-c").toUpperCase() === f.mainColour.toUpperCase() ? "true" : "false");
        });
        ui.pick.value = f.mainColour.toLowerCase();
        ui.hex.textContent = f.mainColour.toUpperCase();

        Array.prototype.forEach.call(ui.seg.querySelectorAll("button"), function (b) {
            b.setAttribute("aria-pressed", b.getAttribute("data-f") === f.font ? "true" : "false");
        });
        var fromMore = ui.common.indexOf(f.font) < 0;
        ui.moreBtn.textContent = fromMore ? f.font + " ▾" : "More fonts…";
        ui.moreBtn.style.fontFamily = fromMore ? fontStack(f.font) : "";
        ui.moreBtn.setAttribute("aria-pressed", fromMore ? "true" : "false");
        var missing = !installedName(st.fonts, f.font);
        ui.fontWarn.hidden = !missing;
        ui.fontWarn.textContent = missing ? "\"" + f.font + "\" is no longer installed on the report server. Pick another font." : "";

        ui.logoBox.textContent = "";
        if (f.logo) ui.logoBox.appendChild(el("img", { src: f.logo.data, alt: f.logo.name }));
        else ui.logoBox.appendChild(el("em", { text: "No logo" }));
        ui.change.textContent = f.logo ? "Change…" : "Add a logo…";
        ui.remove.hidden = !f.logo;
        ui.logoMsg.hidden = !st.logoMsg;
        ui.logoMsg.textContent = st.logoMsg || "";

        if (ui.wish.value !== (f.extraWishes || "")) ui.wish.value = f.extraWishes || "";

        ui.sheet.style.fontFamily = fontStack(f.font);
        ui.pvTitle.style.color = f.mainColour;
        ui.pvRule.style.background = f.mainColour;
        ui.pvLogoRow.hidden = !f.logo;
        if (f.logo) ui.pvLogo.src = f.logo.data;

        // Design template: shown in its box and as the preview; the colour and font step aside while it is there.
        var t = f.template;
        ui.tplBox.textContent = "";
        if (t) ui.tplBox.appendChild(el("img", { src: t.image, alt: t.name }));
        else ui.tplBox.appendChild(el("em", { text: "No template" }));
        ui.tplName.hidden = !t;
        ui.tplName.textContent = t ? t.name : "";
        ui.tplWho.hidden = !t;
        ui.tplWho.textContent = t ? whoLine(t) : "";
        ui.tplAdd.textContent = t ? "Change…" : "Use a picture…";
        ui.tplRemove.hidden = !t;
        ui.tplMsg.hidden = !st.tplMsg;
        ui.tplMsg.textContent = st.tplMsg || "";
        ui.tplRow.classList.toggle("ar-has-tpl", !!t);
        // only while there is one (what a template is sits behind the "?")
        ui.tplHint.hidden = !t;
        ui.tplHint.textContent = t ? "The reports copy this design's look. The look, colour and font are not used while it is here; the logo still is." : "";
        ui.colourGroup.classList.toggle("ar-off", !!t);
        ui.fontGroup.classList.toggle("ar-off", !!t);

        // Look: the picked card and the saved one; a design template wins over the look (the user's rule, 5-Nov-2026).
        LOOKS.forEach(function (l) {
            var c = ui.lookCards[l[0]];
            c.card.setAttribute("aria-pressed", l[0] === f.look ? "true" : "false");
            c.tag.hidden = !(st.saved && st.saved.look === l[0]);
        });
        ui.lookGroup.classList.toggle("ar-off", !!t);

        // The example picture (the design template instead while there is one; the quick HTML preview when no picture can
        // be drawn).
        var lk = lookOf(f.look) || LOOKS[0];
        var ex = EXAMPLES.filter(function (x) { return x[0] === st.pv; })[0] || EXAMPLES[0];
        var unsaved = st.saved && (st.saved.look !== f.look || st.saved.mainColour !== f.mainColour || st.saved.font !== f.font);
        ui.pvTitle2.textContent = t ? "Design template" : "Example: " + lk[1] + (unsaved ? " (not saved yet)" : "");
        Array.prototype.forEach.call(ui.pvTabs.querySelectorAll("button"), function (b) {
            b.setAttribute("aria-pressed", b.getAttribute("data-r") === st.pv ? "true" : "false");
        });
        ui.pvImg.alt = ex[1] + " in the " + lk[1] + " look";
        ui.pvTabs.hidden = !!t;
        ui.pvSheet.hidden = !!t || !!st.picFail;
        ui.pvQ.hidden = !!t || !!st.picFail;
        ui.sheet.hidden = !!t || !st.picFail;
        ui.pvTpl.hidden = !t;
        if (t) ui.pvTpl.src = t.image;
        ui.pvHint.hidden = !t && !st.picFail;
        ui.pvHint.textContent = t
            ? "The design template. The real preview in the chat is drawn from your actual report."
            : "A quick preview for choosing. The real preview in the chat is drawn from your actual report.";
        ui.picMsg.hidden = !st.picMsg || !!t;
        ui.picMsg.textContent = st.picMsg || "";
        if (t) ui.redraw.hidden = true;
        pictures(st);
    }

    window.aiReport = { mount: mount, isMounted: isMounted, read: read, note: note };
})();

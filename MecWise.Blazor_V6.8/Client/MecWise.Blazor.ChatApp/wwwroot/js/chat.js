// The agent chat page (ChatAgent.razor), for buttons inside replies that need it: Save as house style, Use this look.
let agentChat = null;
export function setAgentChat(dotNetRef) {
    agentChat = dotNetRef;
}

export function errorAlert(input) {
    alert(input);
}

export function launchMod(moduleURL,) {
    open(moduleURL, "_blank");
}

export function scrollToBottom(elementId) {
    const element = document.getElementById(elementId);
    if (element) {
        element.scrollTop = element.scrollHeight;
    }
}

// Keeps a reply in view while it is being written, unless the user has scrolled up to read
// something else; scrolling back to the bottom picks it up again. The agent chat's typing
// effect calls this after each redraw.
export function followChat(elementId) {
    const element = document.getElementById(elementId);
    if (!element) {
        return;
    }
    if (!element.dataset.followWired) {
        element.dataset.followWired = "1";
        element.addEventListener("scroll", () => {
            element.dataset.follow = element.scrollHeight - element.scrollTop - element.clientHeight <= 80 ? "1" : "0";
        }, { passive: true });
    }
    if (element.dataset.follow !== "0") {
        element.scrollTop = element.scrollHeight;
    }
}
export function getScreenWidth() {
    return window.innerWidth;
}

export function downloadFileFromBytes(fileName, fileBytes) {
    const blob = new Blob([new Uint8Array(fileBytes)], { type: "application/vnd.openxmlformats-officedocument.wordprocessingml.document" });
    const link = document.createElement("a");
    link.href = URL.createObjectURL(blob);
    link.download = fileName;
    link.click();
    URL.revokeObjectURL(link.href);
}

// Several files as one .zip, made here: the "Reports (.zip)" download of a reply with several redesigned
// reports. files = [{ name, data }], data = base64. Stored without compression - .repx files are small, and that
// needs no library; every zip tool opens it. The same name twice becomes "name (2).repx".
const CRC_TABLE = (() => {
    const t = new Uint32Array(256);
    for (let n = 0; n < 256; n++) {
        let c = n;
        for (let k = 0; k < 8; k++) c = c & 1 ? 0xEDB88320 ^ (c >>> 1) : c >>> 1;
        t[n] = c >>> 0;
    }
    return t;
})();

function crc32(bytes) {
    let c = 0xFFFFFFFF;
    for (let i = 0; i < bytes.length; i++) c = CRC_TABLE[(c ^ bytes[i]) & 0xFF] ^ (c >>> 8);
    return (c ^ 0xFFFFFFFF) >>> 0;
}

export function downloadZip(zipName, files) {
    const enc = new TextEncoder();
    const now = new Date();
    const dosTime = (now.getHours() << 11) | (now.getMinutes() << 5) | (now.getSeconds() >> 1);
    const dosDate = ((now.getFullYear() - 1980) << 9) | ((now.getMonth() + 1) << 5) | now.getDate();
    const parts = [], central = [], seen = {};
    let offset = 0, count = 0;
    for (const f of files || []) {
        let name = String(f.name || 'report.repx').replace(/[\\/:*?"<>|]/g, '_');
        const key = name.toLowerCase();
        seen[key] = (seen[key] || 0) + 1;
        if (seen[key] > 1) name = name.replace(/(\.[^.]*)?$/, ' (' + seen[key] + ')$1');
        const bin = atob(f.data || '');
        const data = new Uint8Array(bin.length);
        for (let i = 0; i < bin.length; i++) data[i] = bin.charCodeAt(i);
        const nameBytes = enc.encode(name);
        const crc = crc32(data);

        const local = new DataView(new ArrayBuffer(30));
        local.setUint32(0, 0x04034b50, true);     // local file header
        local.setUint16(4, 20, true);             // version needed
        local.setUint16(6, 0x0800, true);         // names in UTF-8
        local.setUint16(8, 0, true);              // stored
        local.setUint16(10, dosTime, true);
        local.setUint16(12, dosDate, true);
        local.setUint32(14, crc, true);
        local.setUint32(18, data.length, true);
        local.setUint32(22, data.length, true);
        local.setUint16(26, nameBytes.length, true);
        local.setUint16(28, 0, true);
        parts.push(new Uint8Array(local.buffer), nameBytes, data);

        const cen = new DataView(new ArrayBuffer(46));
        cen.setUint32(0, 0x02014b50, true);       // central directory entry
        cen.setUint16(4, 20, true);
        cen.setUint16(6, 20, true);
        cen.setUint16(8, 0x0800, true);
        cen.setUint16(10, 0, true);
        cen.setUint16(12, dosTime, true);
        cen.setUint16(14, dosDate, true);
        cen.setUint32(16, crc, true);
        cen.setUint32(20, data.length, true);
        cen.setUint32(24, data.length, true);
        cen.setUint16(28, nameBytes.length, true);
        cen.setUint32(42, offset, true);          // where its local header starts
        central.push(new Uint8Array(cen.buffer), nameBytes);

        offset += 30 + nameBytes.length + data.length;
        count++;
    }
    const centralSize = central.reduce((n, p) => n + p.length, 0);
    const end = new DataView(new ArrayBuffer(22));
    end.setUint32(0, 0x06054b50, true);           // end of central directory
    end.setUint16(8, count, true);
    end.setUint16(10, count, true);
    end.setUint32(12, centralSize, true);
    end.setUint32(16, offset, true);

    const url = URL.createObjectURL(new Blob([...parts, ...central, new Uint8Array(end.buffer)], { type: 'application/zip' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = zipName || 'reports.zip';
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10000);
}

export function openWindow(url, target, features) {
    return window.open(url, target, features);
}

// Chat messages are stored as HTML. Rendering the markup and reading innerText back is what
// preserves paragraph and table-row breaks — a regex tag-strip runs the whole message into one
// line. The holder must be off-screen but still RENDERED: innerText falls back to textContent on
// a detached (or display:none) node, which produces exactly that run-together output.
function htmlToPlainText(html) {
    const holder = document.createElement("div");
    holder.innerHTML = html || "";
    holder.style.cssText = "position: fixed; left: -9999px; top: 0; white-space: pre-wrap;";
    document.body.appendChild(holder);
    const text = (holder.innerText || holder.textContent || "").trim();
    document.body.removeChild(holder);
    return text;
}

// Saves conversation HTML as a .txt file. Done entirely in the browser — plain text needs no
// DevExpress conversion, so this never touches the server.
export function downloadTextFromHtml(fileName, html) {
    const blob = new Blob([htmlToPlainText(html)], { type: "text/plain;charset=utf-8" });
    const link = document.createElement("a");
    link.href = URL.createObjectURL(blob);
    link.download = fileName;
    link.click();
    URL.revokeObjectURL(link.href);
}

// Copies a chat message to the clipboard as plain text. Returns true only if the text actually
// reached the clipboard, so the caller knows whether to show the "copied" tick.
export async function copyMessageText(html) {
    const text = htmlToPlainText(html);

    if (!text) {
        return false;
    }

    // navigator.clipboard only exists in a secure context (https/localhost). The app is often
    // served over plain http on the intranet, so fall back to the legacy path there.
    if (navigator.clipboard && window.isSecureContext) {
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            // Permission denied or not focused — try execCommand below.
        }
    }

    const textarea = document.createElement("textarea");
    textarea.value = text;
    textarea.setAttribute("readonly", "");
    textarea.style.cssText = "position: fixed; left: -9999px; top: 0;";
    document.body.appendChild(textarea);
    textarea.select();
    let copied = false;
    try {
        copied = document.execCommand("copy");
    } catch {
        copied = false;
    }
    document.body.removeChild(textarea);
    return copied;
}

export function registerToggleFunction() {
    const container = document.getElementById("error-container");
    const arrow = document.getElementById("details-arrow");
    const details = document.getElementById("details-content");

    if (!container) {
        console.error("registerToggleFunction: #error-container not found");
        return;
    }

    console.log("registerToggleFunction: Successfully registered toggle functionality");

    container.onclick = () => {
        if (details.style.display === "none") {
            details.style.display = "block";
            arrow.style.transform = "rotate(0deg)";
        } else {
            details.style.display = "none";
            arrow.style.transform = "rotate(180deg)";
        }
    };
}

// "Screenshot 2 Nov 14-05.png"; a second one in the same minute gets " (2)", so pastes never replace each other
// (the chat replaces a pick with the same name).
const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const shotNames = {};
function screenshotName(type) {
    const d = new Date();
    const two = (n) => String(n).padStart(2, '0');
    const stem = 'Screenshot ' + d.getDate() + ' ' + MONTHS[d.getMonth()] + ' ' + two(d.getHours()) + '-' + two(d.getMinutes());
    const n = shotNames[stem] = (shotNames[stem] || 0) + 1;
    const ext = /jpeg/i.test(type) ? '.jpg' : /bmp/i.test(type) ? '.bmp' : /tiff/i.test(type) ? '.tiff' : '.png';
    return stem + (n > 1 ? ' (' + n + ')' : '') + ext;
}

// Drag-and-drop (and pasting a screenshot) for the agent chat, scoped to the message-input
// container: dragging a file over it highlights it; dropping hands the files to the existing
// FluentInputFile pipeline (validation, temp save, chips) by assigning them to the hidden
// <input type=file> inside.
export function initAgentDropZone(areaId) {
    const area = document.getElementById(areaId);
    if (!area) return false;                      // not in the DOM yet -> caller retries
    if (area.dataset.dropInit) return true;       // already wired
    area.dataset.dropInit = '1';
    console.log('[AgentDropZone] wired to #' + areaId);

    let dragDepth = 0;

    const isFileDrag = (e) =>
        e.dataTransfer && Array.from(e.dataTransfer.types || []).includes('Files');

    // FluentInputFile renders its own (empty) drop-zone panel; it must never become visible —
    // this drop zone replaces it. Some versions flash it during a drag, so pin it hidden.
    const ownZone = area.querySelector('.fluent-inputfile-container');
    if (ownZone) ownZone.style.setProperty('display', 'none', 'important');

    // "Drop your document here" cover over the message box (rendered by ChatAgent.razor).
    // Fallback to a dashed outline on the card if the cover element isn't there (older DLL).
    const cover = area.querySelector('#agentInputDropCover');
    const visual = area.querySelector('fluent-card') || area;
    const highlight = (on) => {
        if (cover) {
            cover.style.display = on ? 'flex' : 'none';
        } else {
            visual.style.outline = on ? '3px dashed #3965e9' : '';
            visual.style.outlineOffset = on ? '-3px' : '';
            visual.style.background = on ? 'rgba(57, 101, 233, 0.08)' : '';
        }
    };

    area.addEventListener('dragenter', (e) => {
        if (!isFileDrag(e)) return;
        e.preventDefault();
        dragDepth++;
        highlight(true);
    });

    area.addEventListener('dragover', (e) => {
        if (isFileDrag(e)) e.preventDefault();   // required, or 'drop' never fires
    });

    area.addEventListener('dragleave', () => {
        dragDepth = Math.max(0, dragDepth - 1);
        if (dragDepth === 0) highlight(false);
    });

    // Hands files to the FluentInputFile inside this container: the same path as the upload button (validation,
    // temp save, the chips in ChatAgent.razor). An input with "multiple" (a Report Design agent: up to 10 files a
    // message, ChatAgent.razor keeps the count) takes them all; otherwise only the first - one document a message.
    const feed = (files) => {
        let input = area.querySelector('input[type=file]');
        if (!input) input = document.querySelector('input[type=file]');   // fallback
        if (!input) {
            console.warn('agentDropZone: no file input found');
            return;
        }
        const dt = new DataTransfer();
        (input.multiple ? files : files.slice(0, 1)).forEach((f) => dt.items.add(f));
        input.files = dt.files;
        input.dispatchEvent(new Event('change', { bubbles: true }));
    };

    area.addEventListener('drop', (e) => {
        dragDepth = 0;
        highlight(false);
        if (!isFileDrag(e) || e.dataTransfer.files.length === 0) return;
        e.preventDefault();
        feed(Array.from(e.dataTransfer.files));
    });

    // Ctrl+V of a screenshot in the message box attaches it like a dropped file, as "Screenshot 2 Nov 14-05.png".
    // Text always wins: a copy from Excel or Word carries a picture of the cells as well, and must still paste as
    // words - so a picture is only taken when the clipboard has no text. Clipboard events cross the text box's
    // shadow DOM, so the container hears them; the flag stops a second handler taking the same paste.
    area.addEventListener('paste', (e) => {
        if (e.__aipalPaste) return;
        e.__aipalPaste = true;
        const cd = e.clipboardData;
        if (!cd || (cd.getData('text/plain') || '').trim().length > 0) return;
        const pics = Array.from(cd.files || []).filter((f) => /^image\/(png|jpeg|bmp|tiff)$/i.test(f.type || ''));
        if (pics.length === 0) return;
        e.preventDefault();
        feed(pics.map((f) => new File([f], screenshotName(f.type), { type: f.type, lastModified: Date.now() })));
    });

    // Outside the box: swallow the browser's default (which would navigate to the file)
    // WITHOUT accepting the drop. Attached once per page.
    if (!window.__agentDropDefaultBlocked) {
        window.__agentDropDefaultBlocked = true;
        window.addEventListener('dragover', (e) => { if (isFileDrag(e)) e.preventDefault(); });
        window.addEventListener('drop', (e) => { if (isFileDrag(e)) e.preventDefault(); });
    }

    return true;
}

// ---- View Builder draft card: "Open on the map" (4-Dec-2026)
// The card under a View Builder agent's reply (.aipal-view) carries the plan the program checked and that plan's seal
// (data-aipal-plan / data-aipal-seal), and a button (.aipal-view-open). Pressed, the draft goes to the View Builder screen:
// offered on the map when that screen is open (vbScreen, AI_VIEW_DEF_BLZ.js), else left in the browser for a new design
// and the screen is opened. Either way the screen's SERVER side checks the seal before the plan reaches the map - this
// code only carries the card's text, untouched. Delegated on document and wired once, like the panels below.
(function installViewDraftCard() {
    if (typeof document === 'undefined' || window.__aipalViewDraftWired) return;
    window.__aipalViewDraftWired = true;

    const NEW_DESIGN = 'EpfScreen/AI_VIEW_DEF?MODE=1&KEYS=COMP_CODE%2cDOC_TYPE%2cDEPT_CODE%2cRUN_NO%2cLINE_NO' +
        '&PARENT_KEYS=COMP_CODE%2cDOC_TYPE%2cDEPT_CODE%2cRUN_NO%2cLINE_NO&PARAM=%2c%2c%2c%2c';
    const say = (card, text, bad) => {
        const note = card.querySelector('.aipal-view-note');
        if (!note) return;
        note.textContent = text;
        note.style.color = bad ? '#B42318' : '#777';
    };
    const closeChat = () => {
        const x = document.getElementById('btnCloseChat');
        if (x) x.click();
    };
    // AI Pal sits beside the map (the View Builder screen laid its window on the left, AI_VIEW_DEF_BLZ.js): it stays open
    const beside = () => document.body.classList.contains('vb-dock-ready');
    const screenOpen = () => {
        const s = window.vbScreen;
        return !!(s && typeof s.isOpen === 'function' && typeof s.offerDraft === 'function' && s.isOpen());
    };
    // the open View Builder map takes the card's draft (asking first when it already holds a design)
    const offer = (card, btn) => {
        const plan = card.getAttribute('data-aipal-plan');
        const seal = card.getAttribute('data-aipal-seal');
        if (btn) btn.disabled = true;
        say(card, 'Checking the draft…', false);
        Promise.resolve(window.vbScreen.offerDraft(plan, seal)).then((r) => {
            if (btn) btn.disabled = false;
            if (r && r.ok) {
                say(card, beside() ? 'On the map beside this chat.' : 'Sent to the map in View Builder.', false);
                if (!beside()) closeChat();
            } else {
                say(card, (r && r.error) || 'The draft could not be opened.', true);
            }
        }, () => {
            if (btn) btn.disabled = false;
            say(card, 'The draft could not be opened.', true);
        });
    };

    // With AI Pal beside the map, a draft the agent has JUST made goes to the map by itself (the prototype's "Draft 1 is on
    // the map"). Only a fresh reply counts: a card that arrives right after the "Stop response" button was showing, in the
    // last message. Cards of an older conversation that the chat shows when it opens are never sent on their own.
    let answeringAt = 0;
    const sentOnce = new Set();
    new MutationObserver(() => {
        if (!beside()) return;
        if (document.querySelector('fluent-button[title="Stop response"]')) { answeringAt = Date.now(); return; }
        if (!answeringAt || Date.now() - answeringAt > 20000) return;
        const msgs = document.querySelectorAll('#agent-chatbox .agent-msg');
        const card = msgs.length ? msgs[msgs.length - 1].querySelector('.aipal-view[data-aipal-plan][data-aipal-seal]') : null;
        if (!card) return;
        const seal = card.getAttribute('data-aipal-seal');
        if (sentOnce.has(seal) || !screenOpen()) return;
        sentOnce.add(seal);
        answeringAt = 0;
        offer(card, card.querySelector('.aipal-view-open'));
    }).observe(document.body, { childList: true, subtree: true });

    document.addEventListener('click', (e) => {
        const btn = e.target && e.target.closest && e.target.closest('.aipal-view-open');
        if (!btn || btn.disabled) return;
        const card = btn.closest('.aipal-view');
        const plan = card && card.getAttribute('data-aipal-plan');
        const seal = card && card.getAttribute('data-aipal-seal');
        if (!card || !plan || !seal) return;
        e.preventDefault();

        // View Builder is open: its map takes the draft
        if (screenOpen()) {
            offer(card, btn);
            return;
        }

        // View Builder is not open: leave the draft for a new design, then open one
        try {
            window.sessionStorage.setItem('aipal.vb.draft', JSON.stringify({ plan: plan, seal: seal, at: Date.now() }));
        } catch (x) {
            say(card, 'This browser could not keep the draft for the screen.', true);
            return;
        }
        if (!window.Blazor || typeof window.Blazor.navigateTo !== 'function') {
            say(card, 'Open Utilities, View Builder and press New: the draft is waiting there.', false);
            return;
        }
        say(card, 'Opening View Builder…', false);
        closeChat();
        window.Blazor.navigateTo(NEW_DESIGN);
    });
})();

// ---- Inspection result panel (10/11-Sep-2026): row <-> box highlight, and a full-size viewer that
// draws the boxes itself, so one finding can be looked at on its own.
// The server paints the boxes into the picture the chat shows, and ALSO sends the clean copy
// (img.aipal-inspect-clean, hidden) plus the box list as data-aipal-boxes on the .aipal-inspect div:
// [{n, box:[x1,y1,x2,y2] on a 0-1000 scale, label, color, dashed}]. Each table row with a box carries
// data-aipal-n / data-aipal-box. The site's CSP forbids inline script, so all behaviour lives here,
// delegated on document: it works for panels rendered later, and it is wired once per page no matter
// how many times this module is imported. Older replies without the clean copy still open in the
// viewer, on the marked picture, without the fade.
(function installInspectPanel() {
    if (typeof document === 'undefined' || window.__aipalInspectWired) return;
    window.__aipalInspectWired = true;

    const css = document.createElement('style');
    css.textContent = [
        '.aipal-inspect-image { cursor: zoom-in; }',
        '.aipal-inspect-row { cursor: pointer; }',
        '.aipal-inspect-row:focus-visible, .aipal-inspect-image:focus-visible { outline: 2px solid #3965e9; outline-offset: -2px; }',
        '.aipal-inspect-row.aipal-hot td { background: rgba(57,101,233,.12); }',
        // The chat popup sits at z-index 9999; both layers must be above it.
        '#aipalInspectHi { position: fixed; pointer-events: none; z-index: 10000; border: 3px solid #fff; box-shadow: 0 0 0 2px rgba(0,0,0,.55), 0 0 12px rgba(255,255,255,.9); border-radius: 4px; display: none; }',
        '#aipalInspectViewer { position: fixed; inset: 0; z-index: 10001; background: rgba(8,10,9,.94); display: flex; flex-direction: column; font-family: "Segoe UI", system-ui, sans-serif; }',
        '#aipalInspectViewer .bar { display: flex; align-items: center; gap: 12px; padding: 8px 14px; color: #fff; font-size: 13px; flex: 0 0 auto; }',
        '#aipalInspectViewer .bar .name { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }',
        '#aipalInspectViewer .bar .hint { color: #bbb; }',
        '#aipalInspectViewer .bar button { font: inherit; font-size: 13px; padding: 5px 12px; border-radius: 6px; border: 1px solid rgba(255,255,255,.35); background: rgba(255,255,255,.1); color: #fff; cursor: pointer; }',
        '#aipalInspectViewer .stage { position: relative; flex: 1; overflow: hidden; touch-action: none; cursor: grab; }',
        '#aipalInspectViewer .stage.dragging { cursor: grabbing; }',
        '#aipalInspectViewer .canvas { position: absolute; left: 0; top: 0; transform-origin: 0 0; }',
        '#aipalInspectViewer .canvas img { display: block; max-width: none; user-select: none; -webkit-user-drag: none; }',
        '#aipalInspectViewer .layer { position: absolute; left: 0; top: 0; }',
        '#aipalInspectViewer .bx { position: absolute; border: 3px solid var(--col); border-radius: 3px; box-sizing: border-box; }',
        '#aipalInspectViewer .bx.dashed { border-style: dashed; }',
        '#aipalInspectViewer .tag { position: absolute; background: var(--col); color: #111; font-size: 13px; font-weight: 600; line-height: 1; padding: 4px 6px; border-radius: 4px; white-space: nowrap; }',
        '#aipalInspectViewer .tag.light { color: #fff; }',
        '#aipalInspectViewer .other { opacity: var(--others, 1); transition: opacity 120ms linear; }'
    ].join('\n');
    document.head.appendChild(css);

    const hi = document.createElement('div');
    hi.id = 'aipalInspectHi';
    document.body.appendChild(hi);

    const parseBox = (csv) => {
        const n = (csv || '').split(',').map(Number);
        return n.length === 4 && n.every(v => !isNaN(v)) ? n : null;
    };
    const boxCache = new WeakMap();
    // Normalises both shapes: today's objects and the earlier [n,x1,y1,x2,y2] rows.
    const parseBoxes = (panel) => {
        if (!panel) return [];
        let boxes = boxCache.get(panel);
        if (!boxes) {
            let raw = [];
            try { raw = JSON.parse(panel.getAttribute('data-aipal-boxes') || '[]'); } catch { raw = []; }
            boxes = raw.map(b => Array.isArray(b)
                ? { n: b[0], box: b.slice(1, 5), label: String(b[0]), color: '#d97706', dashed: false }
                : { n: b.n, box: b.box, label: b.label || String(b.n), color: b.color || '#d97706', dashed: !!b.dashed })
                .filter(b => b.box && b.box.length === 4);
            boxCache.set(panel, boxes);
        }
        return boxes;
    };
    const imageOf = (panel) => panel && panel.querySelector('img.aipal-inspect-image');
    const cleanOf = (panel) => panel && panel.querySelector('img.aipal-inspect-clean');
    const rowOf = (panel, n) => panel && panel.querySelector('tr.aipal-inspect-row[data-aipal-n="' + n + '"]');
    const isLight = (hex) => {
        const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex || '');
        if (!m) return false;
        return (0.299 * parseInt(m[1], 16) + 0.587 * parseInt(m[2], 16) + 0.114 * parseInt(m[3], 16)) / 255 < 0.55;
    };

    // ---- highlight ring over the inline picture ----
    function showRing(img, box) {
        if (!img || !box) { hi.style.display = 'none'; return; }
        const r = img.getBoundingClientRect();
        let left = r.left + box[0] / 1000 * r.width, top = r.top + box[1] / 1000 * r.height;
        let right = left + Math.max(4, (box[2] - box[0]) / 1000 * r.width), bottom = top + Math.max(4, (box[3] - box[1]) / 1000 * r.height);
        const scroller = img.closest('#agent-chatbox');
        if (scroller) {
            const c = scroller.getBoundingClientRect();
            left = Math.max(left, c.left); top = Math.max(top, c.top); right = Math.min(right, c.right); bottom = Math.min(bottom, c.bottom);
        }
        if (right - left < 2 || bottom - top < 2) { hi.style.display = 'none'; return; }
        hi.style.left = left + 'px'; hi.style.top = top + 'px';
        hi.style.width = (right - left) + 'px'; hi.style.height = (bottom - top) + 'px';
        hi.style.display = 'block';
    }
    let hotRow = null;
    function setHotRow(tr) {
        if (hotRow && hotRow !== tr) hotRow.classList.remove('aipal-hot');
        hotRow = tr;
        if (tr) tr.classList.add('aipal-hot');
    }
    document.addEventListener('mouseover', (e) => {
        const tr = e.target.closest && e.target.closest('tr.aipal-inspect-row');
        if (!tr) return;
        setHotRow(tr);
        showRing(imageOf(tr.closest('.aipal-inspect')), parseBox(tr.getAttribute('data-aipal-box')));
    });
    document.addEventListener('mouseout', (e) => {
        const tr = e.target.closest && e.target.closest('tr.aipal-inspect-row');
        if (!tr) return;
        if (e.relatedTarget && tr.contains(e.relatedTarget)) return;
        setHotRow(null);
        hi.style.display = 'none';
    });
    function boxAt(panel, img, clientX, clientY) {
        const r = img.getBoundingClientRect();
        const x = (clientX - r.left) / r.width * 1000, y = (clientY - r.top) / r.height * 1000;
        let best = null, bestArea = Infinity;
        for (const b of parseBoxes(panel)) {
            const [x1, y1, x2, y2] = b.box;
            if (x >= x1 && x <= x2 && y >= y1 && y <= y2) {
                const area = (x2 - x1) * (y2 - y1);
                if (area < bestArea) { bestArea = area; best = b; }
            }
        }
        return best;
    }
    document.addEventListener('mousemove', (e) => {
        const img = e.target.closest && e.target.closest('img.aipal-inspect-image');
        if (!img) return;
        const panel = img.closest('.aipal-inspect');
        const b = boxAt(panel, img, e.clientX, e.clientY);
        if (!b) { setHotRow(null); hi.style.display = 'none'; return; }
        setHotRow(rowOf(panel, b.n));
        showRing(img, b.box);
    });
    document.addEventListener('mouseleave', (e) => {
        const img = e.target && e.target.closest && e.target.closest('img.aipal-inspect-image');
        if (img) { setHotRow(null); hi.style.display = 'none'; }
    }, true);
    window.addEventListener('scroll', () => { hi.style.display = 'none'; }, true);

    // ---- full-size viewer ----
    let viewer = null, canvas = null, stage = null, vimg = null, layer = null;
    let scale = 1, tx = 0, ty = 0, fitS = 1, focusScale = 1;
    let boxes = [], sel = null;           // sel = the chosen box object, or null
    const pointers = new Map();
    let pinch = null, drag = null, downTarget = null, moved = false, lastFocus = null;

    function build() {
        viewer = document.createElement('div');
        viewer.id = 'aipalInspectViewer';
        viewer.setAttribute('role', 'dialog');
        viewer.setAttribute('aria-modal', 'true');
        viewer.setAttribute('aria-label', 'Inspected picture, full size');
        viewer.tabIndex = -1;
        viewer.innerHTML =
            '<div class="bar"><span class="name"></span><span class="hint">scroll or pinch to zoom · drag to move · zoom out and the other boxes come back · Esc to close</span>' +
            '<button type="button" data-act="fit">Fit</button><button type="button" data-act="close">Close</button></div>' +
            '<div class="stage"><div class="canvas"><img alt="" draggable="false"><div class="layer"></div></div></div>';
        document.body.appendChild(viewer);
        stage = viewer.querySelector('.stage');
        canvas = viewer.querySelector('.canvas');
        vimg = viewer.querySelector('img');
        layer = viewer.querySelector('.layer');
        viewer.querySelector('[data-act="fit"]').addEventListener('click', fit);
        viewer.querySelector('[data-act="close"]').addEventListener('click', close);
        stage.addEventListener('click', () => { if (!moved && downTarget === stage) close(); });
        stage.addEventListener('dragstart', (e) => e.preventDefault());
        stage.addEventListener('wheel', (e) => {
            e.preventDefault();
            const r = stage.getBoundingClientRect();
            zoomAt(e.clientX - r.left, e.clientY - r.top, e.deltaY < 0 ? 1.15 : 1 / 1.15);
        }, { passive: false });
        stage.addEventListener('dblclick', (e) => {
            const r = stage.getBoundingClientRect();
            if (scale > fitS * 1.5) fit(); else zoomAt(e.clientX - r.left, e.clientY - r.top, (fitS * 3) / scale);
        });
        stage.addEventListener('pointerdown', (e) => {
            if (pointers.size === 0) { downTarget = e.target; moved = false; }
            stage.setPointerCapture(e.pointerId);
            pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
            if (pointers.size === 2) {
                const [a, b] = [...pointers.values()];
                pinch = { dist: Math.hypot(a.x - b.x, a.y - b.y), scale: scale, mx: (a.x + b.x) / 2, my: (a.y + b.y) / 2 };
                drag = null;
            } else if (pointers.size === 1) {
                drag = { x: e.clientX - tx, y: e.clientY - ty };
                stage.classList.add('dragging');
            }
        });
        stage.addEventListener('pointermove', (e) => {
            if (!pointers.has(e.pointerId)) return;
            const prev = pointers.get(e.pointerId);
            if (Math.abs(e.clientX - prev.x) > 3 || Math.abs(e.clientY - prev.y) > 3) moved = true;
            pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
            if (pinch && pointers.size === 2) {
                const [a, b] = [...pointers.values()];
                const dist = Math.hypot(a.x - b.x, a.y - b.y);
                const r = stage.getBoundingClientRect();
                const mx = (a.x + b.x) / 2, my = (a.y + b.y) / 2;
                tx += mx - pinch.mx; ty += my - pinch.my;
                pinch.mx = mx; pinch.my = my;
                zoomAt(mx - r.left, my - r.top, (pinch.scale * dist / pinch.dist) / scale);
            } else if (drag) {
                tx = e.clientX - drag.x; ty = e.clientY - drag.y; apply();
            }
        });
        const lift = (e) => {
            pointers.delete(e.pointerId);
            if (pointers.size < 2) pinch = null;
            if (pointers.size === 0) { drag = null; stage.classList.remove('dragging'); }
            else if (pointers.size === 1) { const p = [...pointers.values()][0]; drag = { x: p.x - tx, y: p.y - ty }; }
        };
        stage.addEventListener('pointerup', lift);
        stage.addEventListener('pointercancel', lift);
        document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && viewer.style.display !== 'none') close(); });
        window.addEventListener('resize', () => { if (viewer.style.display !== 'none') { fit(); drawLayer(); } });
    }

    function apply() {
        canvas.style.transform = 'translate(' + tx + 'px,' + ty + 'px) scale(' + scale + ')';
        // The other boxes are hidden only while the view is zoomed in AND centred on the chosen
        // plant. Zoom out, or drag to another plant, and they fade back in.
        let hide = 0;
        if (sel && layer) {
            // Fully hidden at the zoom the click landed on; fully back once zoomed out to half of it.
            const zoomOut = focusScale > 0 ? Math.max(0, Math.min(1, (focusScale - scale) / (focusScale * 0.5))) : 1;
            const [x1, y1, x2, y2] = sel.box;
            const cx = tx + (x1 + x2) / 2 / 1000 * vimg.naturalWidth * scale, cy = ty + (y1 + y2) / 2 / 1000 * vimg.naturalHeight * scale;
            const d = Math.hypot(cx - stage.clientWidth / 2, cy - stage.clientHeight / 2);
            const near = Math.max(0, Math.min(1, 1 - d / (0.5 * Math.min(stage.clientWidth, stage.clientHeight))));
            hide = (1 - zoomOut) * near;
        }
        layer.style.setProperty('--others', String(1 - hide));
    }
    function fitScaleFor() {
        const iw = vimg.naturalWidth || 1, ih = vimg.naturalHeight || 1;
        return Math.min(stage.clientWidth / iw, stage.clientHeight / ih, 1.5);
    }
    function fit() {
        const iw = vimg.naturalWidth || 1, ih = vimg.naturalHeight || 1;
        scale = fitScaleFor(); fitS = scale;
        tx = (stage.clientWidth - iw * scale) / 2; ty = (stage.clientHeight - ih * scale) / 2; apply();
    }
    function zoomAt(mx, my, factor) {
        const next = Math.min(10, Math.max(0.1, scale * factor));
        tx = mx - (mx - tx) * (next / scale); ty = my - (my - ty) * (next / scale); scale = next; apply();
    }

    // Boxes and labels drawn in picture pixels (the canvas scales as one). A label goes above its
    // box, else below, right or left, whichever is free; when nothing is free it drops to the number.
    function drawLayer() {
        layer.innerHTML = '';
        const W = vimg.naturalWidth, H = vimg.naturalHeight;
        layer.style.width = W + 'px'; layer.style.height = H + 'px';
        const placed = [];
        const overlaps = r => placed.some(p => !(r.x2 < p.x1 || r.x1 > p.x2 || r.y2 < p.y1 || r.y1 > p.y2));
        for (const b of boxes) {
            const other = sel && b !== sel;
            const [x1, y1, x2, y2] = b.box;
            const bx = x1 / 1000 * W, by = y1 / 1000 * H, bw = Math.max(2, (x2 - x1) / 1000 * W), bh = Math.max(2, (y2 - y1) / 1000 * H);
            const div = document.createElement('div');
            div.className = 'bx' + (b.dashed ? ' dashed' : '') + (other ? ' other' : '');
            div.style.setProperty('--col', b.color);
            div.style.left = bx + 'px'; div.style.top = by + 'px'; div.style.width = bw + 'px'; div.style.height = bh + 'px';
            layer.appendChild(div);

            const tag = document.createElement('div');
            tag.className = 'tag' + (isLight(b.color) ? ' light' : '') + (other ? ' other' : '');
            tag.style.setProperty('--col', b.color);
            tag.textContent = b.label;
            layer.appendChild(tag);
            let tw = tag.offsetWidth, th = tag.offsetHeight;
            const spots = () => [
                { x1: bx, y1: by - th - 3 }, { x1: bx, y1: by + bh + 3 }, { x1: bx + bw + 4, y1: by }, { x1: bx - tw - 4, y1: by }
            ].map(s => ({ x1: s.x1, y1: s.y1, x2: s.x1 + tw, y2: s.y1 + th }));
            const free = s => s.x1 >= 0 && s.y1 >= 0 && s.x2 <= W && s.y2 <= H && !overlaps(s);
            let spot = spots().find(free);
            if (!spot) {
                tag.textContent = String(b.n);
                tw = tag.offsetWidth; th = tag.offsetHeight;
                spot = spots().find(free) || { x1: bx, y1: by + 3, x2: bx + tw, y2: by + 3 + th };
            }
            tag.style.left = spot.x1 + 'px'; tag.style.top = spot.y1 + 'px';
            placed.push(spot);
        }
    }

    // Opens on the panel's clean copy when there is one (boxes drawn here, fade works), else on
    // the marked picture as it is. `box` = the chosen box object or null.
    function open(panel, img, box) {
        if (!viewer) build();
        const clean = cleanOf(panel);
        const src = clean ? clean.src : img.src;
        boxes = clean ? parseBoxes(panel) : [];
        sel = clean ? box : null;
        lastFocus = document.activeElement;
        viewer.querySelector('.name').textContent = img.getAttribute('alt') || '';
        viewer.style.display = 'flex';
        const closeBtn = viewer.querySelector('[data-act="close"]');
        if (closeBtn) closeBtn.focus();
        const show = () => {
            fit(); focusScale = scale;
            drawLayer();
            if (box) {
                const iw = vimg.naturalWidth, ih = vimg.naturalHeight;
                const [x1, y1, x2, y2] = box.box;
                const cx = (x1 + x2) / 2 / 1000 * iw, cy = (y1 + y2) / 2 / 1000 * ih;
                const bw = Math.max(1, (x2 - x1) / 1000 * iw), bh = Math.max(1, (y2 - y1) / 1000 * ih);
                // Zoom so the box fills about a third of the view, but always at least a step past "fit".
                scale = Math.min(6, Math.max(fitS * 1.3, 0.35 * Math.min(stage.clientWidth / bw, stage.clientHeight / bh)));
                focusScale = scale;
                tx = stage.clientWidth / 2 - cx * scale; ty = stage.clientHeight / 2 - cy * scale; apply();
            }
        };
        if (vimg.src === src && vimg.complete && vimg.naturalWidth > 0) {
            show();
        } else {
            vimg.onload = show;
            vimg.onerror = close;
            vimg.src = src;
        }
    }
    function close() {
        if (!viewer) return;
        viewer.style.display = 'none';
        vimg.onload = null;
        vimg.removeAttribute('src');
        layer.innerHTML = '';
        if (lastFocus && typeof lastFocus.focus === 'function') { try { lastFocus.focus(); } catch { /* gone */ } }
        lastFocus = null;
    }

    function openFromRow(tr) {
        const panel = tr.closest('.aipal-inspect');
        const img = imageOf(panel);
        if (!img) return;
        const n = Number(tr.getAttribute('data-aipal-n'));
        const box = parseBoxes(panel).find(b => b.n === n) || null;
        open(panel, img, box);
    }
    document.addEventListener('keydown', (e) => {
        if (e.key !== 'Enter' && e.key !== ' ') return;
        const t = e.target;
        if (!t || !t.closest) return;
        const tr = t.closest('tr.aipal-inspect-row');
        const img = t.closest('img.aipal-inspect-image');
        if (!tr && !img) return;
        e.preventDefault();
        if (img) { open(img.closest('.aipal-inspect'), img, null); return; }
        openFromRow(tr);
    });
    document.addEventListener('click', (e) => {
        const img = e.target.closest && e.target.closest('img.aipal-inspect-image');
        if (img) {
            const panel = img.closest('.aipal-inspect');
            open(panel, img, boxAt(panel, img, e.clientX, e.clientY));
            return;
        }
        const tr = e.target.closest && e.target.closest('tr.aipal-inspect-row');
        if (tr) openFromRow(tr);
    });
})();

// Report version cards (ReportDesignPlugin): each .aipal-rpt card holds the version's picture and the one it is
// compared with (img[data-aipal-rpt-img="new"|"old"], the old one hidden), a "Version N | Before: ..." switch, a
// picture that enlarges on click, Side by side, and the .repx itself as a data: link. Same rules as the inspection
// panel above: no inline script (CSP), delegated on document, wired once per page.
(function installReportCard() {
    if (typeof document === 'undefined' || window.__aipalReportWired) return;
    window.__aipalReportWired = true;

    const css = document.createElement('style');
    css.textContent = [
        '.aipal-rpt-cmp button:focus-visible, .aipal-rpt-pic:focus-visible, .aipal-rpt-side:focus-visible, .aipal-rpt-dl:focus-visible, .aipal-rpt-qtpl:focus-visible { outline: 2px solid #3965e9; outline-offset: 2px; }',
        '.aipal-rpt-side:hover, .aipal-rpt-cmp button[aria-pressed="false"]:hover { background: #f3f6ff !important; }',
        // Above the chat popup (z-index 9999), like the inspection viewer.
        '.aipal-rpt-layer { position: fixed; inset: 0; z-index: 10001; display: none; flex-direction: column; align-items: center; justify-content: center; gap: 10px; padding: 20px; box-sizing: border-box; cursor: zoom-out; font-family: "Segoe UI", system-ui, sans-serif; }',
        '#aipalRptViewer { background: rgba(0,0,0,.8); }',
        '#aipalRptViewer img { max-width: 95%; max-height: 85%; object-fit: contain; background: #fff; box-shadow: 0 4px 24px rgba(0,0,0,.5); }',
        '#aipalRptSide { background: rgba(0,0,0,.85); }',
        '#aipalRptSide .pair { display: flex; gap: 18px; justify-content: center; align-items: flex-start; max-width: 100%; }',
        '#aipalRptSide figure { margin: 0; display: grid; gap: 6px; justify-items: center; max-width: 48%; }',
        '#aipalRptSide img { max-width: 100%; max-height: 78vh; background: #fff; box-shadow: 0 4px 24px rgba(0,0,0,.5); }',
        '.aipal-rpt-layer .cap { color: #fff; font-size: 13px; font-weight: 500; text-align: center; }',
        '.aipal-rpt-layer small { color: #bbb; font-size: 12px; }'
    ].join('\n');
    document.head.appendChild(css);

    function layer(id, label, html) {
        const el = document.createElement('div');
        el.id = id;
        el.className = 'aipal-rpt-layer';
        el.setAttribute('role', 'dialog');
        el.setAttribute('aria-modal', 'true');
        el.setAttribute('aria-label', label);
        el.tabIndex = -1;
        el.innerHTML = html;
        document.body.appendChild(el);
        return el;
    }
    const viewer = layer('aipalRptViewer', 'Report picture', '<img alt=""><div class="cap"></div><small>Click anywhere to close</small>');
    const side = layer('aipalRptSide', 'Two versions side by side',
        '<div class="pair"><figure><div class="cap"></div><img alt=""></figure><figure><div class="cap"></div><img alt=""></figure></div><small>Click anywhere to close</small>');

    let lastFocus = null;
    function show(el) {
        lastFocus = document.activeElement;
        el.style.display = 'flex';
        el.focus();
    }
    function hide() {
        if (viewer.style.display !== 'flex' && side.style.display !== 'flex') return;
        viewer.style.display = 'none';
        side.style.display = 'none';
        if (lastFocus && typeof lastFocus.focus === 'function') { try { lastFocus.focus(); } catch { /* gone */ } }
        lastFocus = null;
    }
    viewer.addEventListener('click', hide);
    side.addEventListener('click', hide);
    document.addEventListener('keydown', (e) => { if (e.key === 'Escape') hide(); });

    const picOf = (card, which) => card.querySelector('img[data-aipal-rpt-img="' + which + '"]');

    // "Version N | Before: ..." swaps the picture in this card only.
    function compare(btn) {
        const card = btn.closest('.aipal-rpt');
        const old = btn.getAttribute('data-aipal-rpt-cmp') === 'old';
        const shown = picOf(card, old ? 'old' : 'new');
        const other = picOf(card, old ? 'new' : 'old');
        if (!shown || !other) return;
        shown.hidden = false;
        shown.style.display = 'block';
        other.hidden = true;
        other.style.display = 'none';
        card.querySelectorAll('[data-aipal-rpt-cmp]').forEach((b) => {
            const on = b === btn;
            b.setAttribute('aria-pressed', on ? 'true' : 'false');
            b.style.background = on ? '#0078D4' : '#fff';
            b.style.color = on ? '#fff' : '#444';
        });
    }

    function enlarge(pic) {
        const img = Array.from(pic.querySelectorAll('img[data-aipal-rpt-img]')).find((i) => !i.hidden) || pic.querySelector('img');
        if (!img) return;
        const big = viewer.querySelector('img');
        big.src = img.src;
        big.alt = img.alt;
        viewer.querySelector('.cap').textContent = img.getAttribute('data-label') || '';
        show(viewer);
    }

    function sideBySide(btn) {
        const card = btn.closest('.aipal-rpt');
        const pair = [picOf(card, 'old'), picOf(card, 'new')];
        if (!pair[0] || !pair[1]) return;
        side.querySelectorAll('figure').forEach((fig, i) => {
            const img = fig.querySelector('img');
            img.src = pair[i].src;
            img.alt = pair[i].alt;
            fig.querySelector('.cap').textContent = pair[i].getAttribute('data-label') || '';
        });
        show(side);
    }

    // The .repx rides in the reply as a data: link; saving it through a Blob has no size limit in any browser.
    // Anything unexpected leaves the click alone, and the browser follows the data: link itself.
    function download(a, e) {
        try {
            const m = /^data:([^;,]*)(;base64)?,(.*)$/.exec(a.getAttribute('href') || '');
            if (!m || !m[2]) return;
            const bin = atob(m[3]);
            const bytes = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
            const url = URL.createObjectURL(new Blob([bytes], { type: 'application/octet-stream' }));
            const tmp = document.createElement('a');
            tmp.href = url;
            tmp.download = a.getAttribute('download') || 'report.repx';
            document.body.appendChild(tmp);
            tmp.click();
            tmp.remove();
            setTimeout(() => URL.revokeObjectURL(url), 10000);
            e.preventDefault();
        } catch { /* the data: link still works */ }
    }

    // A report from the Adhoc Query (2-Dec-2026, the user's "same rule"): its .repx is a REPORT TEMPLATE - no data inside.
    // The card's own file (kept hidden in it) goes to the server through the page's ExecServerFuncAsync
    // (AIPAL_QUERY_REPORT.TemplateFromReport: only the user's own run, the saved query's SQL from the database), which gives
    // the template back; a line under the buttons says what was downloaded, or why not.
    async function queryTemplate(btn) {
        if (btn.disabled) return;
        const card = btn.closest('.aipal-rpt');
        const src = card && card.querySelector('a.aipal-rpt-src');
        const m = src && /^data:[^;,]*;base64,(.*)$/.exec(src.getAttribute('href') || '');
        let note = card && card.querySelector('.aipal-rpt-qnote');
        if (!note && btn.parentElement) {
            note = document.createElement('div');
            note.className = 'aipal-rpt-qnote';
            note.setAttribute('role', 'status');
            btn.parentElement.after(note);
        }
        const say = (text, bad) => {
            if (!note) return;
            note.textContent = text;
            note.style.cssText = 'font-size:.82em;line-height:1.4;border-radius:6px;padding:6px 8px;' +
                (bad ? 'color:#8A1C1C;background:#FDECEC;border:1px solid #F5C2C2;' : 'color:#22412F;background:#EEF6F0;border:1px solid #CDE5D4;');
        };
        if (!m || typeof ExecServerFuncAsync !== 'function') {
            say("The report template can't be made here. Download it from the Adhoc Query's report instead.", true);
            return;
        }
        const label = Array.from(btn.childNodes).reverse().find(n => n.nodeType === 3);
        const was = label ? label.textContent : '';
        btn.disabled = true;
        btn.setAttribute('aria-busy', 'true');
        if (label) label.textContent = 'Preparing…';
        try {
            let r = await ExecServerFuncAsync('MecWise.Blazor.Api.Services', 'AIPAL_QUERY_REPORT', 'TemplateFromReport', src.getAttribute('data-name') || 'report.repx', m[1]);
            if (typeof r === 'string') r = JSON.parse(r);
            if (!r || !r.ok) {
                say((r && r.message) || 'The report template could not be made. Try again in a moment.', true);
                return;
            }
            const bin = atob(r.data);
            const bytes = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
            const url = URL.createObjectURL(new Blob([bytes], { type: 'application/octet-stream' }));
            const tmp = document.createElement('a');
            tmp.href = url;
            tmp.download = r.fileName || 'report.repx';
            document.body.appendChild(tmp);
            tmp.click();
            tmp.remove();
            setTimeout(() => URL.revokeObjectURL(url), 10000);
            const notes = Array.isArray(r.notes) ? r.notes : [];
            say('Downloaded ' + (r.fileName || 'the file') + ', the report template.' + (notes.length ? ' ' + notes.join(' ') : ''), false);
        } catch (err) {
            say('The report template could not be made. Try again in a moment.', true);
        } finally {
            btn.disabled = false;
            btn.removeAttribute('aria-busy');
            if (label) label.textContent = was;
        }
    }

    // "Save as house style" under a design template (.aipal-rpt-tpl): say what it does first - it changes the house
    // style for everyone - then save through the chat page (ChatAgent.razor SaveDesignTemplate -> Agent/SaveReportTemplate).
    async function templateButton(btn) {
        const card = btn.closest('.aipal-rpt-tpl');
        const ask = card.querySelector('[data-aipal-tpl-confirm]');
        const save = card.querySelector('[data-aipal-tpl-save]');
        const msg = card.querySelector('[data-aipal-tpl-msg]');
        const asking = (on) => {
            ask.hidden = !on;
            ask.style.display = on ? 'flex' : 'none';
            save.hidden = on;
        };
        if (btn.hasAttribute('data-aipal-tpl-save')) { msg.textContent = ''; asking(true); return; }
        if (btn.hasAttribute('data-aipal-tpl-no')) { asking(false); return; }
        asking(false);
        if (!agentChat) {
            msg.style.color = '#8A2F2A';
            msg.textContent = 'Saving works from the agent chat window. Please refresh the page and try again.';
            return;
        }
        save.disabled = true;
        msg.style.color = '#555';
        msg.textContent = 'Saving…';
        try {
            const r = JSON.parse(await agentChat.invokeMethodAsync('SaveDesignTemplate',
                card.getAttribute('data-aipal-tpl') || '', card.getAttribute('data-aipal-tpl-hash') || ''));
            msg.style.color = r.ok ? '#22412F' : '#8A2F2A';
            msg.textContent = r.message || (r.ok ? 'Saved.' : 'It could not be saved.');
            if (r.ok) save.textContent = 'Saved as house style';
        } catch {
            msg.style.color = '#8A2F2A';
            msg.textContent = 'It could not be saved. Please try again.';
        } finally {
            save.disabled = false;
        }
    }

    // "Use this look" under "show me the looks" (5-Nov-2026): the tile's words go to the chat as the user's message, like
    // the choice buttons over the message box (ChatAgent.razor SendChoice only takes "Use the <look> look").
    async function useLook(btn) {
        if (!agentChat) return;
        btn.disabled = true;
        try {
            await agentChat.invokeMethodAsync('SendChoice', btn.getAttribute('data-aipal-look') || '');
        } catch { /* the choice buttons over the message box still work */ }
        setTimeout(() => { btn.disabled = false; }, 1500);
    }

    document.addEventListener('click', (e) => {
        const tb = e.target.closest && e.target.closest('.aipal-rpt-tpl [data-aipal-tpl-save], .aipal-rpt-tpl [data-aipal-tpl-yes], .aipal-rpt-tpl [data-aipal-tpl-no]');
        if (tb) {
            templateButton(tb);
            return;
        }
        const lk = e.target.closest && e.target.closest('.aipal-rpt [data-aipal-look]');
        if (lk) {
            useLook(lk);
            return;
        }
        const qt = e.target.closest && e.target.closest('.aipal-rpt .aipal-rpt-qtpl');
        if (qt) {
            queryTemplate(qt);
            return;
        }
        const t = e.target.closest && e.target.closest('.aipal-rpt [data-aipal-rpt-cmp], .aipal-rpt .aipal-rpt-pic, .aipal-rpt .aipal-rpt-side, .aipal-rpt a.aipal-rpt-dl');
        if (!t) return;
        if (t.hasAttribute('data-aipal-rpt-cmp')) compare(t);
        else if (t.classList.contains('aipal-rpt-pic')) enlarge(t);
        else if (t.classList.contains('aipal-rpt-side')) sideBySide(t);
        else download(t, e);
    });
})();

// "Edit or ask on the picture" (6-Nov-2026, option C of the interactive preview - prototype JBRBRs2ePyBaQoXfQJw4u9): a
// version card's button opens its picture big. Hovering a part shows its name; a click picks it - the column titles and a
// box as a whole, as the prototype has them - and a toolbar under it makes quick changes, which the program redraws in
// about a second, no AI. Done saves them as the next version; the box at the bottom of the toolbar sends the user's words
// to the agent with that part pointed out (and the quick changes kept). The server work goes through the chat page
// (ChatAgent.razor ReportEditPicture / ReportEditSave / ReportEditAsk). Same rules as the cards above: no inline script
// (CSP), wired once per page.
(function installReportEditor() {
    if (typeof document === 'undefined' || window.__aipalEditWired) return;
    window.__aipalEditWired = true;

    const css = document.createElement('style');
    css.textContent = [
        '.aipal-rpt-edit:hover { background: #f3f6ff !important; }',
        '.aipal-rpt-edit:focus-visible { outline: 2px solid #3965e9; outline-offset: 2px; }',
        // Above the chat popup (9999) and the picture viewer (10001).
        '#aipalEdit { position: fixed; inset: 0; z-index: 10002; background: #3a3840; display: none; flex-direction: column; align-items: center; padding: 0; gap: 0; box-sizing: border-box; font-family: "Segoe UI", system-ui, sans-serif; color: #24212b; }',
        '#aipalEdit * { box-sizing: border-box; }',
        '#aipalEdit .ed-head { width: 100%; padding: 9px 16px; background: #26242c; display: flex; align-items: center; gap: 10px; color: #fff; font-size: 14px; }',
        '#aipalEdit .ed-head b { font-weight: 500; }',
        '#aipalEdit .ed-head .sp { flex: 1; }',
        '#aipalEdit .ed-head button { font: inherit; font-size: 13px; padding: 6px 14px; border-radius: 4px; cursor: pointer; border: 1px solid rgba(255,255,255,.5); background: transparent; color: #fff; }',
        '#aipalEdit .ed-head button.ok { background: #fff; color: #3c2d8f; border-color: #fff; font-weight: 500; }',
        '#aipalEdit .ed-head button:disabled { opacity: .5; cursor: default; }',
        '#aipalEdit .ed-msg { width: 100%; padding: 8px 16px 0; color: #ffd7d4; font-size: 13px; }',
        '#aipalEdit .ed-msg:empty { display: none; }',
        '#aipalEdit .ed-stage { position: relative; overflow: auto; flex: 1; width: 100%; padding: 14px 16px 16px; display: flex; justify-content: center; }',
        '#aipalEdit .ed-sheet { position: relative; align-self: flex-start; background: #fff; box-shadow: 0 4px 24px rgba(0,0,0,.5); }',
        '#aipalEdit .ed-sheet > img { display: block; width: 100%; height: auto; transition: opacity .25s; }',
        '#aipalEdit .ed-sheet.dim > img { opacity: .45; }',
        '#aipalEdit .ed-hit { position: absolute; border: 1.5px solid transparent; border-radius: 2px; cursor: pointer; }',
        '#aipalEdit .ed-hit:hover, #aipalEdit .ed-hit.hov { border-color: #0f6cbd; background: rgba(15,108,189,.08); }',
        '#aipalEdit .ed-hit.sel { border-color: #6A3EA1; background: rgba(106,62,161,.10); box-shadow: 0 0 0 2px rgba(106,62,161,.25); }',
        '#aipalEdit .ed-tag { position: absolute; transform: translateY(-100%); background: #0f6cbd; color: #fff; font-size: 11.5px; padding: 2px 7px; border-radius: 3px 3px 3px 0; white-space: nowrap; pointer-events: none; z-index: 4; }',
        '#aipalEdit .ed-redraw { position: absolute; left: 50%; top: 16px; transform: translateX(-50%); background: #24212b; color: #fff; font-size: 12.5px; padding: 6px 12px; border-radius: 999px; z-index: 6; }',
        '#aipalEdit [hidden] { display: none !important; }',
        '#aipalEdit .ed-sw { width: 24px; height: 24px; border-radius: 50%; border: 2px solid #fff; box-shadow: 0 0 0 1px #ded8e7; cursor: pointer; padding: 0; }',
        '#aipalEdit .ed-sw[aria-pressed="true"] { box-shadow: 0 0 0 2px #6A3EA1; }',
        '#aipalEdit .ed-sw.none { background: #fff; position: relative; }',
        '#aipalEdit .ed-sw.none::after { content: ""; position: absolute; left: 3px; right: 3px; top: 50%; height: 1.5px; background: #c0392b; transform: rotate(-45deg); }',
        '#aipalEdit .ed-seg { display: inline-flex; border: 1px solid #ded8e7; border-radius: 6px; overflow: hidden; }',
        '#aipalEdit .ed-seg button { font: inherit; font-size: 12.5px; padding: 5px 10px; border: 0; border-right: 1px solid #ded8e7; background: #fff; cursor: pointer; color: #24212b; display: inline-flex; align-items: center; gap: 5px; }',
        '#aipalEdit .ed-seg button:last-child { border-right: 0; }',
        '#aipalEdit .ed-seg button[aria-pressed="true"] { background: #7E4F98; color: #fff; }',
        '#aipalEdit .ed-seg svg { width: 14px; height: 14px; }',
        // round 1 of dragging (30-Nov-2026, prototype PGnKMwSUHr7xFthqjqniUo): the summary boxes and charts in slots
        '#aipalEdit .ed-sheet { user-select: none; -webkit-user-select: none; }',
        '#aipalEdit .ed-hit.slot { cursor: grab; touch-action: none; }',
        '#aipalEdit.dragging, #aipalEdit.dragging * { cursor: grabbing !important; }',
        '#aipalEdit.sizing, #aipalEdit.sizing * { cursor: row-resize !important; }',
        '#aipalEdit.widening, #aipalEdit.widening * { cursor: col-resize !important; }',
        '#aipalEdit.dragging .ed-hit:hover, #aipalEdit.sizing .ed-hit:hover, #aipalEdit.widening .ed-hit:hover, #aipalEdit.dragging .ed-hit.hov, #aipalEdit.sizing .ed-hit.hov, #aipalEdit.widening .ed-hit.hov { border-color: transparent; background: transparent; }',
        // a box or chart alone in its row: its side edges pulled for its width (30-Nov-2026)
        '#aipalEdit .ed-wedge { position: absolute; z-index: 2; cursor: col-resize; touch-action: none; }',
        '#aipalEdit .ed-wedge > i { position: absolute; left: 50%; top: 50%; width: 6px; height: 20px; margin: -10px 0 0 -3px; border-radius: 3px; background: #fff; border: 1.5px solid #6A3EA1; display: none; }',
        '#aipalEdit .ed-wedge:hover > i, #aipalEdit .ed-wedge.on > i { display: block; }',
        // round 2 (30-Nov-2026): the list's columns - only the column titles react (the agreed "calm list")
        '#aipalEdit .ed-col { position: absolute; z-index: 2; cursor: grab; touch-action: none; }',
        '#aipalEdit .ed-col:hover, #aipalEdit .ed-col.hov { background: rgba(255,255,255,.16); box-shadow: inset 0 0 0 1.5px rgba(15,108,189,.55); }',
        '#aipalEdit .ed-cedge { position: absolute; z-index: 3; cursor: col-resize; touch-action: none; }',
        '#aipalEdit .ed-cedge > i { position: absolute; left: 50%; top: 50%; width: 3px; height: 14px; margin: -7px 0 0 -1.5px; border-radius: 2px; background: rgba(255,255,255,.6); display: none; }',
        '#aipalEdit .ed-cedge.on > i { display: block; }',
        '#aipalEdit .ed-cedge:hover > i { display: block; background: #fff; box-shadow: 0 0 0 1.5px #6A3EA1; }',
        '#aipalEdit .ed-redge { position: absolute; z-index: 3; cursor: row-resize; touch-action: none; }',
        '#aipalEdit .ed-redge:hover::after { content: ""; position: absolute; left: 0; right: 0; top: 50%; height: 1.5px; margin-top: -0.75px; background: rgba(15,108,189,.55); }',
        '#aipalEdit .ed-ov .ed-guide { background: #6A3EA1; border-radius: 1px; }',
        '#aipalEdit .ed-ov .ed-colarea { background: rgba(106,62,161,.08); border: 1.5px dashed #9A8FB0; border-radius: 2px; }',
        '#aipalEdit .ed-ghost { position: absolute; z-index: 3; pointer-events: none; background-repeat: no-repeat; opacity: .92; box-shadow: 0 8px 22px rgba(36,33,43,.35); outline: 1.5px solid #6A3EA1; }',
        '#aipalEdit.dragging .ed-col:hover, #aipalEdit.widening .ed-col:hover, #aipalEdit.sizing .ed-col:hover { background: transparent; box-shadow: none; }',
        '#aipalEdit .ed-hedge { position: absolute; z-index: 2; cursor: row-resize; touch-action: none; }',
        '#aipalEdit .ed-hedge > i { position: absolute; left: 50%; top: 50%; width: 9px; height: 9px; margin: -4.5px 0 0 -4.5px; border-radius: 2px; background: #fff; border: 1.5px solid #6A3EA1; display: none; }',
        '#aipalEdit .ed-hedge:hover > i, #aipalEdit .ed-hedge.on > i { display: block; }',
        '#aipalEdit .ed-ov { position: absolute; inset: 0; pointer-events: none; z-index: 3; }',
        '#aipalEdit .ed-ov > div { position: absolute; box-sizing: border-box; pointer-events: none; }',
        '#aipalEdit .ed-lifted { border: 2px dashed #9A8FB0; border-radius: 4px; background: rgba(255,255,255,.62); }',
        '#aipalEdit .ed-rowfade { border-radius: 6px; background: rgba(255,255,255,.6); }',
        '#aipalEdit .ed-slot { border: 1.5px dashed #6A3EA1; border-radius: 4px; background: rgba(255,255,255,.25); }',
        '#aipalEdit .ed-slot.mine { border: 2.5px solid #6A3EA1; background: rgba(106,62,161,.18); }',
        '#aipalEdit .ed-mark { border-radius: 2px; background: #6A3EA1; box-shadow: 0 0 0 2px rgba(255,255,255,.9), 0 2px 8px rgba(106,62,161,.45); }',
        '#aipalEdit .ed-marklbl { transform: translateY(-100%); padding: 2px 8px; border-radius: 4px 4px 4px 0; background: #6A3EA1; color: #fff; font-size: 11.5px; white-space: nowrap; }',
        '#aipalEdit .ed-newh { border: 2px dashed #6A3EA1; border-radius: 4px; background: rgba(106,62,161,.08); }',
        '#aipalEdit .ed-chip { position: absolute; z-index: 7; padding: 4px 9px; border-radius: 999px; background: #6A3EA1; color: #fff; font-size: 12px; white-space: nowrap; box-shadow: 0 4px 12px rgba(36,33,43,.3); pointer-events: none; }',
        // hiding a column (1-Dec-2026, the agreed prototype): the clicked column outlined, its bar's Hide column, and a purple mark
        // where a hidden column was (a diamond on the titles' top edge and a light line down through them)
        '#aipalEdit .ed-colsel { position: absolute; z-index: 1; pointer-events: none; border: 1.5px solid #6A3EA1; border-radius: 2px; background: rgba(106,62,161,.06); box-shadow: 0 0 0 2px rgba(106,62,161,.25); }',
        '#aipalEdit .ed-hmark { position: absolute; width: 0; z-index: 4; pointer-events: none; }',
        '#aipalEdit .ed-hmark > i { position: absolute; left: -1.25px; top: 0; width: 2.5px; height: 100%; background: #B79AE0; }',
        '#aipalEdit .ed-hmark > b { position: absolute; left: -5.5px; top: -5.5px; width: 11px; height: 11px; transform: rotate(45deg); border-radius: 2px; background: #6A3EA1; box-shadow: 0 0 0 1.5px #fff; pointer-events: auto; cursor: pointer; }',
        '#aipalEdit .ed-hmark > b::after { content: ""; position: absolute; inset: -4px; }',
        '#aipalEdit .ed-hmark.hot > b { left: -6.5px; top: -6.5px; width: 13px; height: 13px; box-shadow: 0 0 0 2px #fff, 0 0 0 5px rgba(106,62,161,.35); }',
        '#aipalEdit .ed-hmark > b:focus-visible { outline: 2px solid #3965e9; outline-offset: 3px; }',
        '#aipalEdit .ed-msg.info { color: #e9e4f5; }',
        // the ribbon (2-Dec-2026, the agreed prototype "the ribbon" SQeHjJGLkR1JY5UJHNQFjH; Word-style frame 3-Dec-2026: the top bar
        // and the ribbon one solid strip across the editor, a solid grey round the page): a white strip under the top bar with a
        // tab for the part picked - its settings in boxes of a fixed width, so nothing moves when the pick changes - which closes to
        // its tab row (⌃) and, closed, opens by itself OVER the page when a part is picked; the agent: "✨ Ask about the report" in
        // the top bar, and a small "✨ Ask" on the picked part's corner
        '#aipalEdit .ed-head { position: relative; z-index: 9; }',
        '#aipalEdit .ed-head .ed-lead { font-weight: 500; }',
        '#aipalEdit .ed-qwrap { position: relative; display: inline-flex; }',
        '#aipalEdit .ed-head .ed-q { width: 22px; height: 22px; padding: 0; border-radius: 50%; font-size: 12px; font-weight: 600; line-height: 1; cursor: help; }',
        '#aipalEdit .ed-tipbox { display: none; position: absolute; z-index: 12; top: 30px; left: -8px; width: 380px; background: #fff; color: #24212b; font-size: 12.5px; font-weight: 400; line-height: 1.45; padding: 10px 12px; border-radius: 8px; box-shadow: 0 10px 28px rgba(0,0,0,.4); }',
        '#aipalEdit .ed-tipbox div { margin: 0 0 6px; }',
        '#aipalEdit .ed-tipbox div:last-child { margin: 0; color: #5a5466; }',
        '#aipalEdit .ed-qwrap:hover .ed-tipbox, #aipalEdit .ed-qwrap:focus-within .ed-tipbox { display: block; }',
        '#aipalEdit .ed-askwrap { position: relative; display: inline-flex; }',
        '#aipalEdit .ed-head .ed-askhead { display: inline-flex; align-items: center; gap: 6px; background: #6A3EA1; border-color: #6A3EA1; color: #fff; font-weight: 600; }',
        '#aipalEdit .ed-head .ed-askhead:hover { background: #7D52B5; border-color: #7D52B5; }',
        '#aipalEdit .ed-head .ed-askhead[aria-expanded="true"] { background: #fff; border-color: #fff; color: #6A3EA1; }',
        '#aipalEdit .ed-askhead svg, #aipalEdit .ed-askchip svg { width: 14px; height: 14px; flex-shrink: 0; }',
        '#aipalEdit .ed-rbwrap { position: relative; z-index: 8; width: 100%; flex: 0 0 auto; }',
        '#aipalEdit .ed-rb { background: #fff; border-bottom: 1px solid #cfc6dc; overflow: hidden; box-shadow: 0 2px 6px rgba(0,0,0,.28); font-size: 12.5px; color: #24212b; }',
        '#aipalEdit .ed-rbtabs { display: flex; align-items: flex-end; gap: 2px; height: 34px; padding: 0 16px; background: #f4f1f8; border-bottom: 1px solid #ded8e7; }',
        '#aipalEdit .ed-rbtab { font: inherit; font-size: 13px; padding: 7px 16px; margin-bottom: -1px; border: 1px solid #ded8e7; border-bottom: 0; border-radius: 6px 6px 0 0; background: #fff; color: #6A3EA1; font-weight: 600; cursor: pointer; box-shadow: inset 0 3px 0 #6A3EA1; }',
        '#aipalEdit .ed-rbnone { align-self: center; padding: 0 8px; color: #686272; }',
        '#aipalEdit .ed-fold { align-self: center; margin-left: auto; width: 28px; height: 26px; display: inline-flex; align-items: center; justify-content: center; padding: 0; border: 1px solid transparent; border-radius: 6px; background: transparent; color: #5a5466; cursor: pointer; }',
        '#aipalEdit .ed-fold:hover { background: #ede6f6; color: #6A3EA1; }',
        '#aipalEdit .ed-fold:focus-visible, #aipalEdit .ed-rbtab:focus-visible { outline: 2px solid #3965e9; outline-offset: 1px; }',
        '#aipalEdit .ed-fold svg { width: 15px; height: 15px; }',
        '#aipalEdit .ed-rb.closed .ed-rbtabs { border-bottom: 0; align-items: center; }',
        '#aipalEdit .ed-rb.closed .ed-rbtab { margin-bottom: 0; padding: 5px 14px; border-radius: 6px; background: transparent; border-color: transparent; box-shadow: none; }',
        '#aipalEdit .ed-rb.closed .ed-rbtab:hover { background: #ede6f6; }',
        '#aipalEdit .ed-rb.peek .ed-rbbody { position: absolute; left: 0; right: 0; top: 34px; background: #fff; border-bottom: 1px solid #cfc6dc; box-shadow: 0 12px 26px rgba(36,33,43,.38); }',
        '#aipalEdit .ed-rbbody { display: flex; align-items: stretch; min-height: 96px; padding: 8px 12px; overflow-x: auto; }',
        '#aipalEdit .ed-grp { display: flex; flex-direction: column; justify-content: space-between; align-items: center; gap: 5px; padding: 0 10px; border-right: 1px solid #efeaf4; flex: 0 0 auto; }',
        '#aipalEdit .ed-grp:last-child { border-right: 0; }',
        '#aipalEdit .ed-ctl { display: flex; align-items: center; gap: 6px; flex: 1 1 auto; }',
        '#aipalEdit .ed-ctl.stack { flex-direction: column; gap: 6px; justify-content: center; }',
        '#aipalEdit .ed-cap { font-size: 11px; color: #686272; white-space: nowrap; max-width: 100%; overflow: hidden; text-overflow: ellipsis; }',
        '#aipalEdit .ed-picked { width: 230px; align-items: flex-start; }',
        '#aipalEdit .ed-picked .ed-ctl { width: 100%; min-width: 0; flex-direction: column; align-items: flex-start; justify-content: center; gap: 3px; }',
        '#aipalEdit .ed-picked strong { font-size: 13px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 100%; }',
        '#aipalEdit .ed-picked span { color: #686272; font-size: 11.5px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 100%; }',
        '#aipalEdit .ed-sws { flex-wrap: wrap; gap: 7px; }',
        '#aipalEdit .ed-sws .ed-sw { width: 26px; height: 26px; }',
        '#aipalEdit .ed-big { display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px; min-width: 62px; padding: 6px 8px; border: 1px solid transparent; border-radius: 6px; background: transparent; font: inherit; font-size: 12px; color: #24212b; cursor: pointer; }',
        '#aipalEdit .ed-big svg { width: 26px; height: 26px; }',
        '#aipalEdit .ed-big:hover:not(:disabled) { background: #f3eef9; }',
        '#aipalEdit .ed-big[aria-pressed="true"] { background: #efe7f8; border-color: #c9b3e6; }',
        '#aipalEdit .ed-big:disabled { opacity: .45; cursor: default; }',
        '#aipalEdit .ed-big.red { color: #b3261e; }',
        '#aipalEdit .ed-big.red:hover { background: #fdf3f2; }',
        '#aipalEdit .ed-tile { display: flex; flex-direction: column; align-items: center; gap: 3px; width: 80px; padding: 5px 4px 4px; border: 1.5px solid #e4deec; border-radius: 6px; background: #fff; font: inherit; font-size: 11.5px; color: #24212b; cursor: pointer; }',
        '#aipalEdit .ed-tile:hover { border-color: #b9a5d8; }',
        '#aipalEdit .ed-tile[aria-pressed="true"] { border-color: #6A3EA1; background: #f5f0fb; box-shadow: 0 0 0 1px #6A3EA1; }',
        '#aipalEdit .ed-hint { gap: 8px; color: #5a5466; max-width: 360px; line-height: 1.35; white-space: normal; }',
        // the Table tab's look (round 2, 3-Dec-2026)
        '#aipalEdit .ed-sws4 { display: grid; grid-template-columns: repeat(2, 26px); gap: 7px; flex: 0 0 auto; }',
        '#aipalEdit .ed-checks { display: grid; grid-template-columns: auto auto; gap: 7px 14px; align-content: center; }',
        '#aipalEdit .ed-check { display: flex; align-items: center; gap: 6px; white-space: nowrap; cursor: pointer; }',
        '#aipalEdit .ed-check input { width: 15px; height: 15px; margin: 0; accent-color: #6A3EA1; cursor: pointer; }',
        '#aipalEdit .ed-font { font: inherit; font-size: 12.5px; padding: 5px 6px; border: 1px solid #ded8e7; border-radius: 6px; background: #fff; color: #24212b; min-width: 112px; }',
        '#aipalEdit .ed-seg button:disabled { opacity: .45; cursor: default; }',
        '#aipalEdit .ed-dtag { position: absolute; top: 3px; right: 3px; background: #6A3EA1; color: #fff; font-size: 9.5px; font-weight: 600; line-height: 1; padding: 2px 5px; border-radius: 999px; box-shadow: 0 0 0 1.5px #fff; pointer-events: none; }',
        '#aipalEdit .ed-hint svg { width: 22px; height: 22px; flex: 0 0 auto; }',
        '#aipalEdit .ed-askchip { position: absolute; z-index: 8; transform: translateX(-100%); display: inline-flex; align-items: center; gap: 5px; height: 24px; padding: 0 10px 0 8px; margin: 0; border: 0; border-radius: 999px; background: #6A3EA1; color: #fff; font: inherit; font-size: 12px; font-weight: 600; white-space: nowrap; box-shadow: 0 2px 8px rgba(0,0,0,.35); cursor: pointer; }',
        '#aipalEdit .ed-askchip:hover { background: #5a3290; }',
        '#aipalEdit .ed-askchip[aria-pressed="true"] { background: #fff; color: #6A3EA1; box-shadow: 0 0 0 2px #6A3EA1; }',
        '#aipalEdit .ed-askchip:focus-visible { outline: 2px solid #3965e9; outline-offset: 2px; }',
        '#aipalEdit .ed-askbox { position: absolute; z-index: 9; width: 400px; background: #fff; border: 1px solid #d9d2e4; border-radius: 8px; box-shadow: 0 12px 32px rgba(36,33,43,.35); padding: 12px 14px; display: grid; gap: 10px; font-size: 12.5px; font-weight: 400; color: #24212b; user-select: text; -webkit-user-select: text; }',
        '#aipalEdit .ed-head .ed-askbox { top: 38px; right: 0; }',
        '#aipalEdit .ed-askbox .hd { display: flex; justify-content: space-between; align-items: baseline; gap: 10px; }',
        '#aipalEdit .ed-askbox .hd strong { font-size: 13.5px; }',
        '#aipalEdit .ed-askbox .hd span { font-size: 11.5px; color: #686272; }',
        '#aipalEdit .ed-askbox .about { display: flex; align-items: center; gap: 8px; color: #5a5466; }',
        '#aipalEdit .ed-askbox select { flex: 1 1 auto; min-width: 0; font: inherit; font-size: 12.5px; padding: 5px 6px; border: 1px solid #ded8e7; border-radius: 6px; background: #fff; color: #24212b; }',
        '#aipalEdit .ed-askbox textarea { width: 100%; resize: vertical; border: 1px solid #d6c4ef; border-radius: 4px; padding: 7px 8px; font: inherit; font-size: 12.5px; line-height: 1.4; color: #24212b; }',
        '#aipalEdit .ed-askbox .btns { display: flex; justify-content: flex-end; gap: 8px; }',
        '#aipalEdit .ed-askbox .btns button { font: inherit; font-size: 12.5px; padding: 6px 12px; border-radius: 4px; cursor: pointer; }',
        '#aipalEdit .ed-askbox .btns .cl { border: 1px solid #ded8e7; background: #fff; color: #24212b; }',
        '#aipalEdit .ed-askbox .btns .go { border: 0; background: #0f6cbd; color: #fff; font-weight: 400; }',
        '#aipalEdit .ed-askbox .btns .go:disabled { opacity: .55; cursor: default; }'
    ].join('\n');
    document.head.appendChild(css);

    const PENCIL = '<svg width="15" height="15" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true" style="flex-shrink:0;"><path d="M11.3 1.7l3 3-8.6 8.6-3.6.6.6-3.6z"/></svg>';
    // Hide column's icon (the prototype's eye with a line through it)
    const EYE_OFF = '<svg width="15" height="15" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M2 2l12 12"/><path d="M6.4 3.7A6.6 6.6 0 0 1 8 3.5c3.6 0 6 4.5 6 4.5a11.5 11.5 0 0 1-1.8 2.4"/><path d="M4.3 4.9C2.8 6 2 8 2 8s2.4 4.5 6 4.5a6.2 6.2 0 0 0 2.9-.8"/><path d="M6.8 6.8a1.7 1.7 0 0 0 2.4 2.4"/></svg>';
    const BORDERS = [
        ['none', 'None', '<svg viewBox="0 0 16 16"><rect x="2" y="4" width="12" height="8" fill="none" stroke="#bbb" stroke-dasharray="2 2"/></svg>'],
        ['bottom', 'Line under', '<svg viewBox="0 0 16 16"><rect x="2" y="4" width="12" height="8" fill="none" stroke="#ddd"/><path d="M2 12h12" stroke="currentColor" stroke-width="2"/></svg>'],
        ['all', 'Box', '<svg viewBox="0 0 16 16"><rect x="2" y="4" width="12" height="8" fill="none" stroke="currentColor" stroke-width="1.6"/><path d="M8 4v8" stroke="currentColor"/></svg>']
    ];
    const ALIGNS = [['left', 'Left'], ['center', 'Centre'], ['right', 'Right']];
    // a chart's two kinds (20-Nov-2026, round 2 of the charts)
    const CHART_KINDS = [
        ['bars', 'Bars', '<svg viewBox="0 0 16 16"><rect x="2" y="8" width="3" height="6" fill="currentColor"/><rect x="6.5" y="3" width="3" height="11" fill="currentColor"/><rect x="11" y="6" width="3" height="8" fill="currentColor"/></svg>'],
        // bars lying across (21-Nov-2026)
        ['across', 'Bars across', '<svg viewBox="0 0 16 16"><rect x="2" y="2.5" width="11" height="3" fill="currentColor"/><rect x="2" y="6.5" width="7" height="3" fill="currentColor"/><rect x="2" y="10.5" width="4" height="3" fill="currentColor"/></svg>'],
        ['pie', 'Pie', '<svg viewBox="0 0 16 16"><path d="M7.5 2.5a6 6 0 1 0 6 6h-6z" fill="currentColor"/><path d="M9 1v6h6A6 6 0 0 0 9 1z" fill="currentColor" opacity=".5"/></svg>']
    ];
    // the ribbon's pictures (2-Dec-2026, the agreed prototype)
    const SPARKLE = '<svg viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="M7 1.5l1.3 3.4 3.4 1.3-3.4 1.3L7 10.9 5.7 7.5 2.3 6.2l3.4-1.3z"/><path d="M12.5 9.5l.7 1.8 1.8.7-1.8.7-.7 1.8-.7-1.8-1.8-.7 1.8-.7z"/></svg>';
    const CHEV_UP = '<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 10l4-4 4 4"/></svg>';
    const CHEV_DOWN = '<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 6l4 4 4-4"/></svg>';
    const BIG_ICONS = {
        hide: '<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M2 2l12 12"/><path d="M6.4 3.7A6.6 6.6 0 0 1 8 3.5c3.6 0 6 4.5 6 4.5a11.5 11.5 0 0 1-1.8 2.4"/><path d="M4.3 4.9C2.8 6 2 8 2 8s2.4 4.5 6 4.5a6.2 6.2 0 0 0 2.9-.8"/><path d="M6.8 6.8a1.7 1.7 0 0 0 2.4 2.4"/></svg>',
        off: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 7h16"/><path d="M9 7V4h6v3"/><path d="M6 7l1 13h10l1-13"/><path d="M10 11v6"/><path d="M14 11v6"/></svg>',
        left: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><path d="M4 6h16"/><path d="M4 10h10"/><path d="M4 14h16"/><path d="M4 18h10"/></svg>',
        center: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><path d="M4 6h16"/><path d="M7 10h10"/><path d="M4 14h16"/><path d="M7 18h10"/></svg>',
        right: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><path d="M4 6h16"/><path d="M10 10h10"/><path d="M4 14h16"/><path d="M10 18h10"/></svg>',
        point: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linejoin="round" aria-hidden="true"><path d="M5 3l14 8-6 2-2 6z"/></svg>',
        move: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3v18"/><path d="M3 12h18"/><path d="M9 6l3-3 3 3"/><path d="M9 18l3 3 3-3"/><path d="M6 9l-3 3 3 3"/><path d="M18 9l3 3-3 3"/></svg>'
    };
    // a chart kind's small picture in the chart's colour (bars, bars across, a pie)
    function chartThumb(kind, hex, many) {
        const c = (i) => (many ? many[i % many.length] : hex), o = (i) => (many ? 1 : [1, 0.7, 0.45, 0.25][i]);
        if (kind === 'across') return '<svg viewBox="0 0 64 40" width="64" height="40" aria-hidden="true"><path d="M5.5 2v36" stroke="#C9C3D3" stroke-width="1"/><rect x="6" y="4" width="52" height="6" fill="' + c(0) + '"/><rect x="6" y="13" width="40" height="6" fill="' + c(0) + '"/><rect x="6" y="22" width="27" height="6" fill="' + c(0) + '"/><rect x="6" y="31" width="14" height="6" fill="#A7ABB5"/></svg>';
        if (kind === 'pie') return '<svg viewBox="0 0 64 40" width="64" height="40" aria-hidden="true"><path d="M32 20L32 4A16 16 0 0 1 41.4 32.94Z" fill="' + c(0) + '" fill-opacity="' + o(0) + '"/><path d="M32 20L41.4 32.94A16 16 0 0 1 16.78 24.94Z" fill="' + c(1) + '" fill-opacity="' + o(1) + '"/><path d="M32 20L16.78 24.94A16 16 0 0 1 22.6 7.06Z" fill="' + c(2) + '" fill-opacity="' + o(2) + '"/><path d="M32 20L22.6 7.06A16 16 0 0 1 32 4Z" fill="' + c(3) + '" fill-opacity="' + o(3) + '"/></svg>';
        return '<svg viewBox="0 0 64 40" width="64" height="40" aria-hidden="true"><path d="M3 36.5h58" stroke="#C9C3D3" stroke-width="1"/><rect x="7" y="8" width="7" height="28" fill="' + c(0) + '"/><rect x="19" y="15" width="7" height="21" fill="' + c(0) + '"/><rect x="31" y="21" width="7" height="15" fill="' + c(0) + '"/><rect x="43" y="27" width="7" height="9" fill="' + c(0) + '"/><rect x="55" y="31" width="5" height="5" fill="#A7ABB5"/></svg>';
    }

    function el(tag, attrs, kids) {
        const e = document.createElement(tag);
        Object.keys(attrs || {}).forEach((k) => {
            const v = attrs[k];
            if (v === null || v === undefined || v === false) return;
            if (k === 'cls') e.className = v;
            else if (k === 'text') e.textContent = v;
            else if (k === 'html') e.innerHTML = v;
            else if (k.indexOf('on') === 0) e.addEventListener(k.substring(2), v);
            else e.setAttribute(k, v);
        });
        (kids || []).forEach((c) => { if (c) e.appendChild(typeof c === 'string' ? document.createTextNode(c) : c); });
        return e;
    }

    // ---- the button on every version card (made before this feature too) ----
    function decorate(root) {
        if (!root || !root.querySelectorAll) return;
        const cards = [];
        if (root.matches && root.matches('.aipal-rpt')) cards.push(root);
        root.querySelectorAll('.aipal-rpt').forEach((c) => cards.push(c));
        cards.forEach((card) => {
            if (card.querySelector('.aipal-rpt-edit') || !card.querySelector('[data-aipal-rpt-cmp]') || !cardInfo(card)) return;
            const side = card.querySelector('.aipal-rpt-side');
            const row = side && side.parentElement;
            if (!row) return;
            const btn = el('button', {
                type: 'button', cls: 'aipal-rpt-edit', title: 'Click a part of the report to change it, or to ask the agent about it',
                style: 'height:32px;padding:0 12px;margin:0;border-radius:4px;display:inline-flex;align-items:center;gap:6px;font-size:.88em;line-height:1;cursor:pointer;font-family:inherit;box-sizing:border-box;background:#fff;color:#0078D4;border:1px solid #0078D4;',
                html: PENCIL + 'Edit or ask on the picture'
            });
            row.insertBefore(btn, row.firstChild);
        });
    }

    // The version a card shows ("NAME.repx version 3"), and the stored message it is in.
    function cardInfo(card) {
        const m = /^(.*) version (\d+)$/.exec(card.getAttribute('data-aipal-rpt') || '');
        const msg = card.closest('.agent-msg[data-aipal-line]');
        if (!m || !msg) return null;
        return { report: m[1], version: parseInt(m[2], 10), line: msg.getAttribute('data-aipal-line') };
    }

    let queued = false;
    new MutationObserver((records) => {
        if (queued) return;
        if (!records.some((r) => Array.prototype.some.call(r.addedNodes, (n) => n.nodeType === 1))) return;
        queued = true;
        requestAnimationFrame(() => { queued = false; decorate(document.body); });
    }).observe(document.documentElement, { childList: true, subtree: true });
    if (document.body) decorate(document.body);

    // ---- the big picture ----
    const box = el('div', { id: 'aipalEdit', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Edit or ask on the picture' });
    const head = el('div', { cls: 'ed-head' });
    // the top bar says one short line; its "?" shows the rest (the ribbon, 2-Dec-2026)
    const CLICK_HINT = 'Click a part to change it';
    const SLOTS_HINT = 'Click a part to change it, or drag it to move it';
    const title = el('span', { cls: 'ed-lead', text: CLICK_HINT });
    const tipBox = el('div', { cls: 'ed-tipbox', id: 'aipalEditTip', role: 'tooltip' });
    const qBtn = el('button', { type: 'button', cls: 'ed-q', text: '?', 'aria-label': 'How the editor works', 'aria-describedby': 'aipalEditTip' });
    const askHeadBtn = el('button', { type: 'button', cls: 'ed-askhead', 'aria-haspopup': 'dialog', 'aria-expanded': 'false', title: 'Ask the agent about the whole report', html: SPARKLE + 'Ask about the report' });
    const headBox = el('div', { cls: 'ed-askbox', role: 'dialog', 'aria-label': 'Ask the agent about the whole report', hidden: true });
    const undoBtn = el('button', { type: 'button', text: 'Undo', title: 'Step back one change (Ctrl+Z)', disabled: true });
    const cancelBtn = el('button', { type: 'button', text: 'Cancel' });
    const doneBtn = el('button', { type: 'button', cls: 'ok', text: 'Done' });
    head.append(title, el('div', { cls: 'ed-qwrap' }, [qBtn, tipBox]), el('span', { cls: 'sp' }), el('div', { cls: 'ed-askwrap' }, [askHeadBtn, headBox]), undoBtn, cancelBtn, doneBtn);
    // the ribbon: its tab row (the picked part's tab, or "Nothing picked", and ⌃ / ⌄) and its body (the settings)
    const rb = el('div', { cls: 'ed-rb' });
    const rbTabs = el('div', { cls: 'ed-rbtabs', role: 'tablist', 'aria-label': 'Settings of the part picked' });
    const foldBtn = el('button', { type: 'button', cls: 'ed-fold' });
    const rbBody = el('div', { cls: 'ed-rbbody', role: 'tabpanel' });
    rb.append(rbTabs, rbBody);
    const rbWrap = el('div', { cls: 'ed-rbwrap' }, [rb]);
    const msgLine = el('div', { cls: 'ed-msg', role: 'status' });
    const stage = el('div', { cls: 'ed-stage' });
    const sheet = el('div', { cls: 'ed-sheet' });
    const img = el('img', { alt: '', draggable: 'false' });
    const pill = el('div', { cls: 'ed-redraw', hidden: true });
    const tag = el('div', { cls: 'ed-tag', hidden: true });
    // "✨ Ask" on the picked part's corner, and its box
    const askChip = el('button', { type: 'button', cls: 'ed-askchip', hidden: true, html: SPARKLE + 'Ask' });
    const askBox = el('div', { cls: 'ed-askbox', role: 'dialog', 'aria-label': 'Ask the agent about the part picked', hidden: true });
    // what a drag shows (slots): the place it leaves, the row's new slots or a new row's line, the new height, a chip at the pointer
    const ov = el('div', { cls: 'ed-ov', hidden: true });
    const chip = el('div', { cls: 'ed-chip', hidden: true });
    sheet.append(img, ov, pill, tag, askChip, askBox, chip);
    stage.appendChild(sheet);
    box.append(head, rbWrap, msgLine, stage);
    (document.body || document.documentElement).appendChild(box);
    // whether the settings stay open (⌃ closes them, ⌄ opens them): kept while the page is open
    let ribbonOpen = true;

    // The open editor: the version, the quick changes by part (key -> change), the server's last picture with its parts,
    // the part picked, and whether a request is out.
    let ed = null;
    let hits = [];
    let edges = [];             // the bottom edges of the boxes and charts in slots (pulled for their height)
    let listEls = [];           // the list's column titles and edges (round 2)
    let lastEdgeClick = null;   // a column edge's first click (a second one soon after fits the column)
    let redrawTimer = null;

    function open(card) {
        const info = cardInfo(card);
        if (!info) return;
        if (!agentChat) {
            alert('Editing works from the agent chat window. Please refresh the page and try again.');
            return;
        }
        const shown = card.querySelector('img[data-aipal-rpt-img="new"]');
        // hist: the quick changes before each change (Undo); slotsBase: the rows the boxes and charts stood in when it opened
        // selCol: the column whose title was clicked (its bar has Hide column); note: what the line under the top bar says once
        // the picture is drawn again (hiding a column, 1-Dec-2026)
        // peek: the settings opened by themselves over the page (they were closed and a part was picked); askAt: the agent's box
        // open - 'part' (on the picked part's corner) or 'report' (the top bar's) - and askAbout: what the part's box is about
        ed = { info: info, edits: new Map(), data: null, sel: null, busy: false, again: false, askDraft: '', token: {}, hist: [], slotsBase: undefined, spanBase: undefined, listBase: undefined, tableBase: undefined, noClick: false, selCol: null, note: null, peek: false, askAt: null, askAbout: 'part' };
        msgLine.textContent = '';
        msgLine.classList.remove('info');
        title.textContent = CLICK_HINT;
        setTips();
        undoBtn.disabled = true;
        renderRibbon(null);
        tag.hidden = true;
        clearHits();
        img.src = shown ? shown.src : '';
        img.alt = 'Version ' + info.version + ' of ' + info.report;
        doneBtn.disabled = false;
        cancelBtn.disabled = false;
        box.style.display = 'flex';
        // a picture opens at its top (the last one's scroll stays otherwise - the ribbon, 2-Dec-2026, takes some of the height)
        stage.scrollTop = 0;
        fit();
        fetchPicture('Getting the parts ready…');
    }

    function close() {
        endDrag();
        ed = null;
        clearTimeout(redrawTimer);
        box.style.display = 'none';
        renderRibbon(null);
        tag.hidden = true;
        clearHits();
    }

    // The picture's own size (the server's answer once there, else the card's picture).
    function naturalSize() {
        if (ed && ed.data) return { w: ed.data.width, h: ed.data.height };
        return { w: img.naturalWidth || 912, h: img.naturalHeight || 1289 };
    }

    function fit() {
        if (!ed) return;
        const n = naturalSize();
        const avail = Math.min(1100, window.innerWidth - 32), hAvail = window.innerHeight - 80;
        sheet.style.width = Math.max(320, Math.min(avail, n.w, Math.round(hAvail * n.w / n.h * 1.6))) + 'px';
        layoutHits();
        if (ed.sel) showToolbar(partByKey(ed.sel));
    }
    window.addEventListener('resize', () => { if (ed) fit(); });
    img.addEventListener('load', () => { if (ed) fit(); });

    function editList() {
        return Array.from(ed.edits.values());
    }

    // Asks for the picture with the quick changes so far; one request at a time, the newest changes win.
    async function fetchPicture(note) {
        if (!ed) return;
        if (ed.busy) { ed.again = true; return; }
        const mine = ed, token = ed.token;
        ed.busy = true;
        ed.again = false;
        pill.textContent = note || 'Redrawing… (no AI)';
        pill.hidden = false;
        sheet.classList.add('dim');
        let r = null;
        try {
            r = JSON.parse(await agentChat.invokeMethodAsync('ReportEditPicture', mine.info.line, mine.info.report, mine.info.version, JSON.stringify(editList())));
        } catch {
            r = { ok: false, message: 'The picture could not be loaded. Please try again.' };
        }
        if (ed !== mine || ed.token !== token) return;
        ed.busy = false;
        if (r && r.ok) {
            // a note about the last change (a column hidden or back), else nothing
            msgLine.textContent = ed.note || '';
            msgLine.classList.toggle('info', !!ed.note);
            ed.note = null;
            ed.data = r;
            if (ed.selCol && !(r.list && (r.list.cols || []).some((c) => c.key === ed.selCol))) ed.selCol = null;
            if (ed.slotsBase === undefined) ed.slotsBase = r.slots ? slotRowsOf(r.slots) : null;
            if (ed.spanBase === undefined) ed.spanBase = r.slots ? spansOf(r.slots) : {};
            if (ed.listBase === undefined) ed.listBase = r.list ? listBaseOf(r.list) : null;
            // the table's look as the version has it (the Table tab's round 2, 3-Dec-2026)
            if (ed.tableBase === undefined) ed.tableBase = r.list && r.list.style ? r.list.style : null;
            title.textContent = r.slots || r.list ? SLOTS_HINT : CLICK_HINT;
            setTips();
            await new Promise((resolve) => {
                img.onload = img.onerror = () => resolve();
                img.src = r.image;
                if (img.complete) resolve();
            });
            if (ed !== mine) return;
            fit();
        } else {
            msgLine.textContent = (r && r.message) || 'Something went wrong. Please try again.';
            msgLine.classList.remove('info');
        }
        if (ed.again) { fetchPicture(); return; }
        pill.hidden = true;
        sheet.classList.remove('dim');
    }

    function partByKey(key) {
        if (key && key.indexOf(COL_PART) === 0) return columnPart(key.substring(COL_PART.length));
        return ed && ed.data ? (ed.data.parts || []).find((p) => p.key === key) || null : null;
    }

    function clearHits() {
        // a hover tag of a part drawn again (or gone: a mark whose column came back) would stay up without its leave
        tag.hidden = true;
        hits.forEach((h) => h.remove());
        hits = [];
        edges.forEach((h) => h.remove());
        edges = [];
        listEls.forEach((h) => h.remove());
        listEls = [];
    }

    // One clickable area for every place a part is drawn; the bigger first, so small parts lie on top.
    function layoutHits() {
        clearHits();
        if (!ed || !ed.data) return;
        const k = sheet.clientWidth / ed.data.width;
        const areas = [];
        (ed.data.parts || []).forEach((p) => (p.rects || []).forEach((r) => areas.push({ p: p, r: r })));
        areas.sort((a, b) => b.r[2] * b.r[3] - a.r[2] * a.r[3]);
        areas.forEach((a) => {
            const h = el('div', {
                cls: 'ed-hit' + (ed.sel === a.p.key && !ed.selCol ? ' sel' : '') + (slotOf(a.p) ? ' slot' : ''), role: 'button', tabindex: '0', 'aria-label': label(a.p),
                style: 'left:' + a.r[0] * k + 'px;top:' + a.r[1] * k + 'px;width:' + a.r[2] * k + 'px;height:' + a.r[3] * k + 'px;'
            });
            h.__p = a.p;
            h.addEventListener('mouseenter', () => {
                if (drag) return;
                tag.textContent = label(a.p);
                tag.hidden = false;
                tag.style.left = a.r[0] * k + 'px';
                tag.style.top = a.r[1] * k + 'px';
                if (a.p.kind !== 'text') hits.forEach((o) => { if (o.__p.key === a.p.key) o.classList.add('hov'); });
            });
            h.addEventListener('mouseleave', () => {
                tag.hidden = true;
                hits.forEach((o) => o.classList.remove('hov'));
            });
            h.addEventListener('pointerdown', (e) => press(e, a.p));
            h.addEventListener('click', (e) => { e.stopPropagation(); if (ed && ed.noClick) return; select(a.p); });
            h.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); select(a.p); } });
            sheet.insertBefore(h, pill);
            hits.push(h);
        });
        // a summary box's or a chart's bottom edge: pulled for its height (slots)
        const S = ed.data.slots;
        Object.keys((S && S.parts) || {}).forEach((key) => {
            const sp = S.parts[key];
            if (sp.kind === 'head') return;
            const r = sp.rect;
            const h = el('div', {
                cls: 'ed-hedge' + (ed.sel && slotOf(partByKey(ed.sel)) === key ? ' on' : ''), 'aria-hidden': 'true',
                style: 'left:' + r[0] * k + 'px;top:' + ((r[1] + r[3]) * k - 5) + 'px;width:' + r[2] * k + 'px;height:10px;'
            }, [el('i', {})]);
            h.__slot = key;
            h.addEventListener('mouseenter', () => {
                if (drag) return;
                tag.textContent = 'Pull to resize';
                tag.hidden = false;
                tag.style.left = r[0] * k + 'px';
                tag.style.top = (r[1] + r[3]) * k - 5 + 'px';
            });
            h.addEventListener('mouseleave', () => { tag.hidden = true; });
            h.addEventListener('pointerdown', (e) => pressEdge(e, key));
            sheet.insertBefore(h, pill);
            edges.push(h);
            // its right edge pulled for its width (the user's pick, 30-Nov-2026: "keep their own size"); alone in its row, its
            // left edge too
            (sp.lone ? ['l', 'r'] : ['r']).forEach((side) => {
                const x = side === 'l' ? r[0] : r[0] + r[2];
                const w = el('div', {
                    cls: 'ed-wedge' + (ed.sel && slotOf(partByKey(ed.sel)) === key ? ' on' : ''), 'aria-hidden': 'true',
                    style: 'left:' + (x * k - 5) + 'px;top:' + r[1] * k + 'px;width:10px;height:' + r[3] * k + 'px;'
                }, [el('i', {})]);
                w.__slot = key;
                w.addEventListener('mouseenter', () => {
                    if (drag) return;
                    tag.textContent = 'Pull to resize';
                    tag.hidden = false;
                    tag.style.left = x * k - 5 + 'px';
                    tag.style.top = r[1] * k + 'px';
                });
                w.addEventListener('mouseleave', () => { tag.hidden = true; });
                w.addEventListener('pointerdown', (e) => pressSide(e, key, side));
                sheet.insertBefore(w, pill);
                edges.push(w);
            });
        });
        layoutList(k);
    }

    // What the hover tag says: "Column titles", "Box: Staff ID and Staff Name", or the text's own name - and for a part
    // that sits in a slot, how it moves.
    function label(p) {
        // a text by what it is, in the ribbon's plain words ("List heading “Employee Profile Testing”"), a summary box by its caption
        const t = p.kind === 'text' ? pickedName(p, true) : null;
        const base = t ? t.title + ' ' + t.detail : p.kind === 'sbox' && p.detail ? 'Summary box: ' + sentenceCase(p.detail) : p.kind === 'box' && p.detail ? p.name + ': ' + p.detail : p.name;
        const key = slotOf(p);
        if (!key) return base;
        return key.indexOf('head:') === 0 ? ed.data.slots.parts[key].name + ' · drag it to move its whole section' : base + ' · drag it into another slot';
    }

    // A part picked: it is outlined and its toolbar opens. col: a column's title was clicked (the titles' part, or the column
    // alone) - the column is outlined instead and the bar has its Hide column (1-Dec-2026).
    function select(p, col) {
        if (!ed || !p) return;
        const again = ed.sel === p.key && ed.selCol === (col || null);
        ed.sel = p.key;
        ed.selCol = col || null;
        // the settings closed: they open by themselves over the page; the agent's box belongs to what it was opened for
        if (!ribbonOpen) ed.peek = true;
        if (!again) ed.askAt = null;
        ed.askAbout = 'part';
        hits.forEach((o) => o.classList.toggle('sel', !col && o.__p.key === p.key));
        const key = slotOf(p);
        edges.forEach((o) => o.classList.toggle('on', o.__slot === key));
        colSelOn();
        showToolbar(p);
    }

    function unselect() {
        if (!ed) return;
        ed.sel = null;
        ed.selCol = null;
        ed.peek = false;
        ed.askAt = null;
        renderRibbon(null);
        hits.forEach((o) => o.classList.remove('sel'));
        edges.forEach((o) => o.classList.remove('on'));
        colSelOn();
    }
    sheet.addEventListener('click', (e) => { if (ed && ed.noClick) return; if (e.target === sheet || e.target === img) unselect(); });
    sheet.addEventListener('pointerdown', () => { if (ed) ed.noClick = false; }, true);
    document.addEventListener('keydown', (e) => {
        if (!ed) return;
        // Ctrl+Z steps back one change, as Undo (not while typing in a box: there it undoes the typing)
        if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && (e.key === 'z' || e.key === 'Z')) {
            const t = e.target, tn = t && t.tagName;
            if (tn === 'TEXTAREA' || tn === 'SELECT' || (tn === 'INPUT' && t.type !== 'checkbox') || (t && t.isContentEditable)) return;
            e.preventDefault();
            e.stopPropagation();
            if (!undoBtn.disabled) undoBtn.click();
            return;
        }
        if (e.key !== 'Escape') return;
        e.stopPropagation();
        if (drag) endDrag();            // a drag on its way: it stops, nothing moves
        else if (ed.askAt) closeAsk();  // the agent's box first
        else unselect();
    }, true);

    // A chart's kind and colour with its quick change on top ("many" colours is for a pie only).
    function chartState(p) {
        const e = ed.edits.get(p.key) || {};
        const kind = e.chartKind !== undefined ? e.chartKind : p.chartKind;
        let colour = e.chartColour !== undefined ? e.chartColour : (p.chartColour || '');
        if (kind !== 'pie' && colour === 'many') colour = '';
        return { kind: kind, colour: colour };
    }

    // How a part looks with its quick change applied on top (the server's next picture says it too).
    function stateOf(p) {
        const e = ed.edits.get(p.key) || {};
        return {
            fill: e.fill !== undefined ? (e.fill === 'none' ? null : e.fill) : p.fill,
            borders: e.borders !== undefined ? e.borders : p.borders,
            bold: e.bold !== undefined ? e.bold : p.bold,
            italic: e.italic !== undefined ? e.italic : p.italic,
            colour: e.colour !== undefined ? e.colour : p.colour,
            align: e.align !== undefined ? e.align : p.align
        };
    }

    // A quick change: into this part's change (the newest of each kind wins), then the picture is drawn again shortly.
    function change(p, what, value) {
        pushUndo();
        let e = ed.edits.get(p.key);
        if (!e) {
            e = { key: p.key, kind: p.kind, ids: p.ids };
            ed.edits.set(p.key, e);
        }
        if (what === 'step') e.step = (e.step || 0) + value;
        else e[what] = value;
        if (what === 'fill') p.dark = value !== 'none' && isDark(value);
        showToolbar(p);
        redrawSoon();
    }

    // The picture drawn again with the quick changes, shortly (the newest changes win).
    function redrawSoon() {
        clearTimeout(redrawTimer);
        pill.textContent = 'Redrawing… (no AI)';
        pill.hidden = false;
        sheet.classList.add('dim');
        redrawTimer = setTimeout(() => { redrawTimer = null; fetchPicture(); }, 300);
    }

    // Undo (the agreed design, 26-Nov-2026): the quick changes as they were before the last change, drawn again.
    function pushUndo() {
        ed.hist.push(Array.from(ed.edits.entries()).map((kv) => [kv[0], JSON.parse(JSON.stringify(kv[1]))]));
        if (ed.hist.length > 100) ed.hist.shift();
        undoBtn.disabled = false;
    }

    undoBtn.addEventListener('click', () => {
        if (!ed || !ed.hist.length || drag) return;
        ed.edits = new Map(ed.hist.pop());
        undoBtn.disabled = !ed.hist.length;
        unselect();
        redrawSoon();
    });

    function isDark(hex) {
        const m = /^#([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex || '');
        if (!m) return false;
        return (0.299 * parseInt(m[1], 16) + 0.587 * parseInt(m[2], 16) + 0.114 * parseInt(m[3], 16)) / 255 < 0.6;
    }

    // ---- the ribbon (2-Dec-2026, the agreed prototype "the ribbon" SQeHjJGLkR1JY5UJHNQFjH) ----
    // The settings of the part picked sit in a white strip under the top bar, in a tab named for the part (Text, Box, Chart,
    // Summary box, Table for a column or the column titles): first "Picked" - what it is, in plain words, with its words on the
    // page - then its settings in boxes of a fixed width (nothing moves when the pick changes; a long name ends in "…" and shows
    // whole on hover). ⌃ closes the settings to the tab row; closed, picking a part opens them by themselves OVER the page so
    // the page doesn't jump (Esc or an empty spot closes them again, ⌄ or the tab's name keeps them open). The agent: "✨ Ask
    // about the report" in the top bar, and a small "✨ Ask" on the picked part's top-right corner, each opening a box there.

    // The old floating toolbar's name, kept for its callers: the ribbon for this part.
    function showToolbar(p) {
        renderRibbon(p);
    }

    function lowerFirst(s) {
        return s ? s.charAt(0).toLowerCase() + s.slice(1) : s;
    }

    // "TOTAL EMPLOYEE RECORDS" -> "Total employee records"
    function sentenceCase(s) {
        const low = (s || '').toLowerCase();
        return low.charAt(0).toUpperCase() + low.slice(1);
    }

    // What the "?" in the top bar says: how the editor works, for what this picture has (boxes and charts in slots, a list).
    function setTips() {
        const S = ed && ed.data && ed.data.slots, L = ed && ed.data && ed.data.list;
        const lines = ['Click a part: its settings open above the page, and ✨ Ask on its corner asks the agent about it.'];
        if (S) lines.push('Drag a box or chart: dashed boxes show how its row will look, and it moves when you let go. Drag a heading to move its whole section. Pull a bottom edge to change the height.');
        if (L) lines.push('Drag a column title left or right to move it. Drag the edge between two titles for the width (double-click to fit). Pull the bottom edge of a row for the height.');
        lines.push('Quick changes are instant and use no AI. Asking the agent makes the next version (about a minute).');
        lines.push('Ctrl+Z steps back one change · Esc unpicks');
        tipBox.textContent = '';
        lines.forEach((t) => tipBox.appendChild(el('div', { text: t })));
    }

    // A report made from data names its texts (text:aiTitle ...): what each is, in plain words; any other text is a "Text".
    const TEXT_NAMES = { aiTitle: 'Report title', aiSubtitle: 'Record count', aiListCaption: 'List heading', aiGenerated: 'Footer note', aiPageInfo: 'Page number' };

    // The column picked (its title clicked), with where it stands, or null.
    function pickedColumn() {
        const L = ed && ed.data && ed.data.list;
        if (!L || !ed.selCol) return null;
        const j = (L.cols || []).findIndex((c) => c.key === ed.selCol);
        return j >= 0 ? { col: L.cols[j], j: j, n: L.cols.length, L: L } : null;
    }

    function kindName(p, kind) {
        if (p.line) return 'Line';
        if (p.bell) return 'Bell curve';
        const k = CHART_KINDS.find((x) => x[0] === kind);
        return k ? k[1] : kind;
    }

    // What the "Picked" box says: what the part is, and its words on the page (or more about it) under it. ownOnly: the part
    // itself even while a column is picked (the hover tags).
    function pickedName(p, ownOnly) {
        const pc = ownOnly ? null : pickedColumn();
        if (pc) return { title: '“' + pc.col.title + '” column', detail: 'Column ' + (pc.j + 1) + ' of ' + pc.n + ' in the list' };
        if (p.kind === 'chart') {
            const c = chartState(p), pk = (p.colours || []).find((x) => x.key === c.colour);
            return { title: (p.name || 'Chart').replace(/^Chart: /, ''), detail: 'Chart · ' + kindName(p, c.kind) + (pk ? ' · ' + pk.name : '') };
        }
        if (p.kind === 'sbox') return { title: 'Summary box', detail: sentenceCase(p.detail || '') };
        if (p.kind === 'titles') return { title: 'Column titles', detail: p.detail || 'All the list’s column titles' };
        if (p.kind === 'box') return { title: p.name || 'Box', detail: p.detail || '' };
        if (p.kind === 'column') return { title: p.name, detail: '' };
        const id = (p.key || '').replace(/^text:/, ''), key = slotOf(p);
        const what = TEXT_NAMES[id] || (/^aiBox\d+Caption$/.test(id) ? 'Box caption' : /^aiBox\d+Value$/.test(id) ? 'Box number'
            : (key && key.indexOf('head:') === 0) || /^ai\w*Caption$/.test(id) ? 'Section heading' : 'Text');
        return { title: what, detail: (p.name || '').replace(/, line \d+$/, '') };
    }

    // ---- round 2 (3-Dec-2026): the Table tab's look - the agent's four looks for the table alone, the colour, tick boxes, the
    // font and a size step; one quick change {key/kind: "tableStyle", bar, pale, stripes, lines, box, hue, font, step} that the
    // program draws (ReportDesigner.ApplyTableStyle) and carries into the agent's next versions ----

    // the looks' tables, as the program draws them: bar, pale, stripes, lines, box
    const TABLE_LOOKS = [
        ['classic', 'Classic', { bar: true, pale: false, stripes: false, lines: true, box: false }],
        ['minimal', 'Minimal', { bar: false, pale: false, stripes: false, lines: false, box: false }],
        ['banded', 'Banded', { bar: true, pale: false, stripes: true, lines: false, box: false }],
        ['soft', 'Soft', { bar: true, pale: true, stripes: true, lines: false, box: false }]
    ];
    const TABLE_FONTS = ['Verdana', 'Arial', 'Calibri', 'Segoe UI', 'Tahoma', 'Georgia'];
    const TABLE_KEYS = ['bar', 'pale', 'stripes', 'lines', 'box', 'hue', 'font', 'step'];

    // ReportLooks.Tint / Shade: a colour's hue at the given lightness, its saturation at most maxS; the dark bar's colour
    function tint(hex, light, maxS) {
        const m = /^#([0-9a-f]{6})$/i.exec(hex || '');
        if (!m) return '#1F3864';
        const v = parseInt(m[1], 16), r = (v >> 16 & 255) / 255, g = (v >> 8 & 255) / 255, b = (v & 255) / 255;
        const max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min, l0 = (max + min) / 2;
        let h = 0, s = 0;
        if (d > 0) {
            s = d / (1 - Math.abs(2 * l0 - 1));
            h = max === r ? ((g - b) / d) % 6 : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
            h *= 60;
            if (h < 0) h += 360;
        }
        s = Math.min(s, maxS);
        const c = (1 - Math.abs(2 * light - 1)) * s, x = c * (1 - Math.abs((h / 60) % 2 - 1)), mm = light - c / 2;
        const rgb = h < 60 ? [c, x, 0] : h < 120 ? [x, c, 0] : h < 180 ? [0, c, x] : h < 240 ? [0, x, c] : h < 300 ? [x, 0, c] : [c, 0, x];
        return '#' + rgb.map((q) => Math.round(Math.max(0, Math.min(1, q + mm)) * 255).toString(16).padStart(2, '0').toUpperCase()).join('');
    }
    function shade(hex) {
        return tint(hex, 0.25, 0.30);
    }

    // A look's table in small, in the colour (the stripes a little stronger than printed, so they show at this size).
    function tableThumb(s, main) {
        const head = !s.bar ? '#FFFFFF' : s.pale ? tint(main, 0.925, 0.45) : shade(main);
        const ink = !s.bar ? '#1F2937' : s.pale ? main : '#FFFFFF';
        const stripe = s.stripes ? tint(main, s.pale ? 0.93 : 0.91, 0.40) : 'none';
        return '<svg viewBox="0 0 60 40" width="60" height="40" aria-hidden="true"><rect x="2" y="3" width="56" height="34" fill="#FFFFFF" stroke="#E4E7EE" stroke-width="1"/>' +
            '<rect x="2" y="3" width="56" height="8" fill="' + head + '"/><rect x="2" y="17.5" width="56" height="6.5" fill="' + stripe + '"/>' +
            '<rect x="2" y="30.5" width="56" height="6.5" fill="' + stripe + '"/><path d="M2 17.5h56M2 24h56M2 30.5h56" stroke="' + (s.lines ? '#D5DBE5' : 'none') + '" stroke-width="0.8"/>' +
            (s.box ? '<path d="M20.7 3v34M39.3 3v34" stroke="#C9CFDA" stroke-width="0.8"/>' : '') +
            '<path d="M2 11h56" stroke="' + (!s.bar ? main : 'none') + '" stroke-width="1"/><path d="M6 7h9M24.5 7h8M43 7h9" stroke="' + ink + '" stroke-width="1.6" stroke-linecap="round"/></svg>';
    }

    // The table's look as the version has it (the server's reading when the editor opened), and as it is now with the quick
    // change on top; null when the list's look can't be read.
    function tableBase() {
        const st = ed && ed.tableBase;
        if (!st) return null;
        const hues = ((ed.data && ed.data.palette) || {}).hues || [];
        return {
            bar: !!st.bar, pale: !!st.bar && !!st.pale, stripes: !!st.stripes, lines: !!st.lines, box: !!st.box,
            hue: st.hue || (hues[0] && hues[0].main) || '#1F3864', font: st.font || '', step: st.step || 0
        };
    }
    function tableNow() {
        const base = tableBase();
        return base ? Object.assign(base, ed.edits.get('tableStyle') || {}) : null;
    }

    // A change to the table's look: none left when it comes back to the version's own.
    function setTable(p, change) {
        const base = tableBase();
        if (!base) return;
        pushUndo();
        const next = Object.assign(tableNow(), change);
        if (!next.bar) next.pale = false;
        const same = TABLE_KEYS.every((k) => (k === 'pale' && !next.bar) || String(next[k]).toLowerCase() === String(base[k]).toLowerCase());
        if (same) ed.edits.delete('tableStyle');
        else {
            const e = { key: 'tableStyle', kind: 'tableStyle' };
            TABLE_KEYS.forEach((k) => { e[k] = next[k]; });
            ed.edits.set('tableStyle', e);
        }
        showToolbar(p);
        redrawSoon();
    }

    // The Table tab's boxes for the table's look: its styles (the agent's looks, the settings' one marked "default"), the
    // colour, the tick boxes, the font and A− / A+.
    function tableGroups(p) {
        const t = tableNow();
        if (!t) return;
        const hues = ((ed.data.palette || {}).hues || []);
        const main = t.hue;
        const house = (ed.data.houseLook || '').toLowerCase();
        const same = (s) => s.bar === t.bar && (!s.bar || s.pale === t.pale) && s.stripes === t.stripes && s.lines === t.lines && s.box === t.box;
        rbBody.appendChild(grp(ctl(TABLE_LOOKS.map((lk) => el('button', {
            type: 'button', cls: 'ed-tile ed-look', style: 'width:66px;position:relative;', 'aria-pressed': same(lk[2]) ? 'true' : 'false',
            title: lk[0] === house ? lk[1] + ': the look set in the agent’s settings' : lk[1],
            html: (lk[0] === house ? '<span class="ed-dtag">default</span>' : '') + tableThumb(lk[2], main) + '<span>' + lk[1] + '</span>',
            onclick: () => setTable(p, Object.assign({}, lk[2]))
        }))), 'Table styles · the agent’s looks'));
        const sw = ctl([], 'ed-sws ed-sws4');
        let hueName = '';
        hues.forEach((h) => {
            const on = (h.main || '').toLowerCase() === (main || '').toLowerCase();
            if (on) hueName = h.name;
            sw.appendChild(el('button', {
                type: 'button', cls: 'ed-sw', title: h.name, 'aria-label': h.name, style: 'background:' + h.shade, 'aria-pressed': on ? 'true' : 'false',
                onclick: () => setTable(p, { hue: h.main })
            }));
        });
        rbBody.appendChild(grp(sw, 'Colour · ' + (hueName || 'its own'), 140));
        const tick = (k, label) => {
            const box = el('input', { type: 'checkbox', cls: 'ed-tick-' + k });
            box.checked = !!t[k];
            box.addEventListener('change', () => setTable(p, { [k]: box.checked }));
            return el('label', { cls: 'ed-check' }, [box, label]);
        };
        rbBody.appendChild(grp(ctl([tick('bar', 'Header'), tick('stripes', 'Stripes'), tick('lines', 'Lines'), tick('box', 'Box')], 'ed-checks'), 'Table style options'));
        const fonts = TABLE_FONTS.slice();
        if (t.font && !fonts.some((f) => f.toLowerCase() === t.font.toLowerCase())) fonts.unshift(t.font);
        const sel = el('select', { cls: 'ed-font', 'aria-label': 'Font of the table' });
        fonts.forEach((f) => sel.appendChild(el('option', { value: f, text: f })));
        sel.value = fonts.find((f) => f.toLowerCase() === (t.font || '').toLowerCase()) || fonts[0];
        sel.addEventListener('change', () => setTable(p, { font: sel.value }));
        const size = el('div', { cls: 'ed-seg' }, [
            el('button', { type: 'button', title: 'Smaller', text: 'A−', disabled: t.step <= -2, onclick: () => setTable(p, { step: t.step - 1 }) }),
            el('button', { type: 'button', title: 'Bigger', text: 'A+', disabled: t.step >= 3, onclick: () => setTable(p, { step: t.step + 1 }) })]);
        rbBody.appendChild(grp(ctl([sel, size], 'stack'), 'Font'));
    }

    // The tab's name for a part.
    function tabName(p) {
        if (pickedColumn() || p.kind === 'titles' || p.kind === 'column') return 'Table';
        if (p.kind === 'chart') return 'Chart';
        if (p.kind === 'sbox') return 'Summary box';
        if (p.kind === 'box') return p.name === 'Band' ? 'Band' : 'Box';
        return 'Text';
    }

    // A box of the ribbon: its controls over its caption (a fixed width when given).
    function grp(ctlEl, caption, width) {
        const g = el('div', { cls: 'ed-grp', style: width ? 'width:' + width + 'px;' : null });
        g.append(ctlEl, el('div', { cls: 'ed-cap', text: caption, title: caption }));
        return g;
    }

    function ctl(kids, cls) {
        return el('div', { cls: 'ed-ctl' + (cls ? ' ' + cls : '') }, kids);
    }

    // Round colour buttons (a "none" one last when given), and the picked one's name.
    function swatchCtl(p, what, list, current, noneLabel) {
        const line = ctl([], 'ed-sws');
        let name = '';
        (list || []).forEach((c) => {
            const on = !!current && current.toLowerCase() === c.hex.toLowerCase();
            if (on) name = c.name;
            line.appendChild(el('button', {
                type: 'button', cls: 'ed-sw', title: c.name, 'aria-label': c.name, style: 'background:' + c.hex, 'aria-pressed': on ? 'true' : 'false',
                onclick: () => change(p, what, c.hex)
            }));
        });
        if (noneLabel) {
            if (!current) name = noneLabel;
            line.appendChild(el('button', {
                type: 'button', cls: 'ed-sw none', title: noneLabel, 'aria-label': noneLabel, 'aria-pressed': current ? 'false' : 'true',
                onclick: () => change(p, what, 'none')
            }));
        }
        return { box: line, name: name || (current ? 'its own' : '') };
    }

    function bigButton(icon, text, pressed, onclick, extra) {
        return el('button', Object.assign({
            type: 'button', cls: 'ed-big', html: BIG_ICONS[icon] + text, 'aria-pressed': pressed === undefined ? null : (pressed ? 'true' : 'false'), onclick: onclick
        }, extra || {}));
    }

    function fontGroup(p, s) {
        const a = el('div', { cls: 'ed-seg' }, [
            el('button', { type: 'button', title: 'Bold', 'aria-pressed': s.bold ? 'true' : 'false', html: '<b>B</b>', onclick: () => change(p, 'bold', !s.bold) }),
            el('button', { type: 'button', title: 'Italic', 'aria-pressed': s.italic ? 'true' : 'false', html: '<i>I</i>', onclick: () => change(p, 'italic', !s.italic) })]);
        const b = el('div', { cls: 'ed-seg' }, [
            el('button', { type: 'button', title: 'Smaller', text: 'A−', onclick: () => change(p, 'step', -1) }),
            el('button', { type: 'button', title: 'Bigger', text: 'A+', onclick: () => change(p, 'step', 1) })]);
        return grp(ctl([a, b], 'stack'), 'Font');
    }

    // The ribbon for this part (null: nothing picked), with the agent's boxes.
    function renderRibbon(p) {
        const picked = !!(ed && ed.data && p);
        const peeking = picked && !ribbonOpen && ed.peek;
        rb.className = 'ed-rb' + (ribbonOpen ? '' : peeking ? ' peek' : ' closed');
        rbTabs.textContent = '';
        if (picked) {
            const name = tabName(p);
            const tab = el('button', { type: 'button', role: 'tab', cls: 'ed-rbtab', 'aria-selected': 'true', text: name, title: ribbonOpen ? null : peeking ? 'Keep the settings open' : 'Open the settings' });
            tab.addEventListener('click', () => { if (ribbonOpen || !ed) return; ribbonOpen = true; ed.peek = false; renderRibbon(p); });
            rbTabs.appendChild(tab);
            rbBody.setAttribute('aria-label', name);
        } else {
            rbTabs.appendChild(el('span', { cls: 'ed-rbnone', text: 'Nothing picked' }));
            rbBody.setAttribute('aria-label', 'Nothing picked');
        }
        const tip = ribbonOpen ? 'Close the settings' : peeking ? 'Keep the settings open' : 'Open the settings';
        foldBtn.title = tip;
        foldBtn.setAttribute('aria-label', tip);
        foldBtn.setAttribute('aria-expanded', ribbonOpen || peeking ? 'true' : 'false');
        foldBtn.innerHTML = ribbonOpen ? CHEV_UP : CHEV_DOWN;
        rbTabs.appendChild(foldBtn);
        rbBody.textContent = '';
        rbBody.hidden = !(ribbonOpen || peeking);
        if (!rbBody.hidden) fillRibbon(picked ? p : null);
        placeAsk(picked ? p : null);
    }

    // ⌃ closes the settings; ⌄ opens them (and keeps open the ones that opened by themselves)
    foldBtn.addEventListener('click', () => {
        ribbonOpen = !ribbonOpen;
        if (ed) ed.peek = false;
        renderRibbon(ed && ed.sel ? partByKey(ed.sel) : null);
    });

    // The part's settings, as the old toolbar had them, in the ribbon's boxes.
    function fillRibbon(p) {
        if (!p) {
            rbBody.appendChild(grp(ctl([el('span', { html: BIG_ICONS.point }), el('span', { text: 'Click a part of the report to change it. For the whole report, use ✨ Ask about the report at the top.' })], 'ed-hint'), 'Parts'));
            return;
        }
        const pal = ed.data.palette || {};
        const s = stateOf(p);
        const n = pickedName(p);
        rbBody.appendChild(el('div', { cls: 'ed-grp ed-picked' }, [
            ctl([el('strong', { text: n.title, title: n.title }), el('span', { text: n.detail, title: n.detail })]),
            el('div', { cls: 'ed-cap', text: 'Picked' })]));
        // a column's title clicked (1-Dec-2026): Hide column first, then the column titles' own colour and borders where the
        // report has them
        const pc = pickedColumn();
        if (pc) {
            const last = pc.n <= 1;
            rbBody.appendChild(grp(ctl([bigButton('hide', 'Hide column', undefined, () => hideColumn(pc.col.key), {
                cls: 'ed-big ed-hide', disabled: last,
                title: last ? 'At least one column stays on the report'
                    : 'Hide this column: it isn’t printed while it’s hidden' + (pc.col.total ? ', its total too' : '') + '. Nothing is deleted: bring it back any time.'
            })]), 'Column'));
        }
        if (pc || p.kind === 'titles' || p.kind === 'column') {
            // the table's look (round 2, 3-Dec-2026): the agent's looks, the colour, tick boxes, the font - in place of the column
            // titles' own bar colour and borders (the user's choice: the colour and the Header and Box ticks do those)
            tableGroups(p);
        } else if (p.kind === 'box') {
            const dark = s.fill ? isDark(s.fill) : p.dark;
            const noneLabel = p.name === 'Band' ? 'No band' : 'No box';
            const sw = swatchCtl(p, 'fill', dark ? pal.dark : pal.pale, s.fill, noneLabel);
            rbBody.appendChild(grp(sw.box, (p.name === 'Band' ? 'Band colour · ' : 'Box colour · ') + sw.name, 214));
            rbBody.appendChild(fontGroup(p, s));
        } else if (p.kind === 'chart') {
            // a chart of a report made from data (20-Nov-2026): its kind, its colour, or off the page - drawn by the program; a
            // line over time stays a line and a bell curve a bell curve (only their colour)
            const c = chartState(p);
            const choices = (p.colours || []).filter((x) => x.key !== 'many' || c.kind === 'pie');
            const picked = choices.find((x) => x.key === c.colour);
            if (!p.line && !p.bell) {
                const hex = picked && picked.key !== 'many' ? picked.hex : ((choices[0] && choices[0].hex) || '#1F3864');
                const many = picked && picked.key === 'many' ? picked.many : null;
                rbBody.appendChild(grp(ctl(CHART_KINDS.map((k) => el('button', {
                    type: 'button', cls: 'ed-tile', 'aria-pressed': c.kind === k[0] ? 'true' : 'false',
                    html: chartThumb(k[0], hex, k[0] === 'pie' ? many : null) + '<span>' + k[1] + '</span>', onclick: () => change(p, 'chartKind', k[0])
                }))), 'Chart type'));
            }
            const colours = ctl([], 'ed-sws');
            choices.forEach((x) => colours.appendChild(el('button', {
                type: 'button', cls: 'ed-sw', title: x.name, 'aria-label': x.name,
                style: 'background:' + (x.key === 'many' ? 'conic-gradient(' + (x.many || []).join(',') + ')' : x.hex),
                'aria-pressed': c.colour === x.key ? 'true' : 'false',
                onclick: () => change(p, 'chartColour', x.key)
            })));
            rbBody.appendChild(grp(colours, 'Colour · ' + (picked ? (picked.key === 'many' ? 'Many colours' : picked.name) : ''), 214));
            rbBody.appendChild(grp(ctl([bigButton('off', 'Take it off', undefined, () => change(p, 'off', true), { cls: 'ed-big red ed-off', title: 'Take this chart off page 1' })]), 'Page 1'));
        } else if (p.kind === 'sbox') {
            // a summary box as a whole (round 1 of dragging): it is dragged and pulled on the page; anything else goes to the agent
            rbBody.appendChild(grp(ctl([el('span', { html: BIG_ICONS.move }), el('span', { text: 'Drag it on the page to move it · pull an edge to size it' })], 'ed-hint'), 'On the page'));
        } else if (p.kind === 'column') {
            // a column of a list whose titles have no settings of their own (a report made from data): Hide column, above
        } else {
            rbBody.appendChild(fontGroup(p, s));
            const sw = swatchCtl(p, 'colour', pal.text, s.colour, null);
            rbBody.appendChild(grp(sw.box, 'Colour · ' + sw.name, 214));
            rbBody.appendChild(grp(ctl(ALIGNS.map((a) => bigButton(a[0], a[1], s.align === a[0], () => change(p, 'align', a[0])))), 'Align'));
        }
    }

    // ---- the agent: "✨ Ask about the report" in the top bar, "✨ Ask" on the picked part's corner ----

    // Where the part is on the picture (its pixels): its column's title when a column is picked, a text's first place, else
    // around all its places.
    function partBox(p) {
        const pc = pickedColumn();
        if (pc) {
            const T = pc.L.titles;
            return [pc.col.rect[0], T[1], pc.col.rect[0] + pc.col.rect[2], T[1] + T[3]];
        }
        const rs = p.kind === 'text' && p.rects && p.rects.length ? [p.rects[0]] : (p.rects || []);
        let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
        rs.forEach((r) => { x0 = Math.min(x0, r[0]); y0 = Math.min(y0, r[1]); x1 = Math.max(x1, r[0] + r[2]); y1 = Math.max(y1, r[1] + r[3]); });
        return x0 === Infinity ? null : [x0, y0, x1, y1];
    }

    // What the part's box can be about: the part (a column: it, and the whole table when the titles are a part of their own),
    // or the whole report. name and ids go to the agent as the part pointed at.
    function aboutChoices(p) {
        const out = [], pc = pickedColumn(), n = pickedName(p);
        if (pc) {
            out.push({ key: 'part', label: 'The “' + pc.col.title + '” column', name: 'The “' + pc.col.title + '” column', ids: p.ids || [] });
            if (p.kind === 'titles') out.push({ key: 'table', label: 'The table (all its column titles)', name: p.name, ids: p.ids || [] });
        } else if (p.kind === 'chart') {
            out.push({ key: 'part', label: 'The “' + n.title + '” chart', name: p.name, ids: p.ids || [] });
        } else {
            out.push({ key: 'part', label: n.title + (n.detail ? ' · ' + n.detail : ''), name: p.name, ids: p.ids || [] });
        }
        out.push({ key: 'report', label: 'The whole report', name: 'The whole report', ids: [] });
        return out;
    }

    // An agent's box: what it is about (a list when there is a choice), the words, Close and Ask the agent.
    function fillAskBox(boxEl, choices) {
        boxEl.textContent = '';
        let pick = choices.find((c) => c.key === ed.askAbout) || choices[0];
        boxEl.appendChild(el('div', { cls: 'hd' }, [el('strong', { text: 'Ask the agent' }), el('span', { text: 'It makes the next version (about a minute)' })]));
        if (choices.length > 1) {
            const sel = el('select', { 'aria-label': 'What to ask the agent about' });
            choices.forEach((c, i) => sel.appendChild(el('option', { value: String(i), text: c.label })));
            sel.value = String(choices.indexOf(pick));
            sel.addEventListener('change', () => { pick = choices[parseInt(sel.value, 10)] || choices[0]; if (ed) ed.askAbout = pick.key; });
            boxEl.appendChild(el('label', { cls: 'about' }, ['About', sel]));
        } else {
            boxEl.appendChild(el('div', { cls: 'about', text: 'About ' + lowerFirst(pick.label) }));
        }
        const ta = el('textarea', { rows: '3', placeholder: 'Tell the agent what to change…', 'aria-label': 'Tell the agent what to change' });
        ta.value = ed.askDraft;
        ta.addEventListener('input', () => { if (ed) ed.askDraft = ta.value; });
        const go = el('button', { type: 'button', cls: 'go', text: 'Ask the agent' });
        const send = () => sendAsk(pick, ta, go);
        ta.addEventListener('keydown', (e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(); } });
        go.addEventListener('click', send);
        boxEl.append(ta, el('div', { cls: 'btns' }, [el('button', { type: 'button', cls: 'cl', text: 'Close', onclick: () => closeAsk() }), go]));
        return ta;
    }

    function closeAsk() {
        if (!ed) return;
        ed.askAt = null;
        renderRibbon(ed.sel ? partByKey(ed.sel) : null);
    }

    // "✨ Ask" on the picked part's top-right corner (just above it; inside its top when there's no room above), its box under
    // it, right-aligned (above it near the picture's bottom); the top bar's box for the whole report. A box already open for
    // the same pick is only moved, so the words being typed stay.
    function placeAsk(p) {
        const forReport = !!(ed && ed.askAt === 'report');
        askHeadBtn.setAttribute('aria-expanded', forReport ? 'true' : 'false');
        if (forReport) {
            if (headBox.hidden) {
                headBox.hidden = false;
                const ta = fillAskBox(headBox, [{ key: 'report', label: 'The whole report', name: 'The whole report', ids: [] }]);
                setTimeout(() => ta.focus(), 0);
            }
        } else {
            headBox.hidden = true;
        }
        const r = ed && ed.data && p ? partBox(p) : null;
        if (!r) {
            askChip.hidden = true;
            askBox.hidden = true;
            askBox.__for = null;
            return;
        }
        const k = sheet.clientWidth / ed.data.width;
        const right = r[2] * k, top = r[1] * k, y = top - 27 >= 4 ? top - 27 : top + 4;
        const choices = aboutChoices(p);
        const said = choices[0].label, tip = 'Ask the agent about ' + (/^The /.test(said) ? lowerFirst(said) : 'the ' + lowerFirst(said));
        askChip.hidden = false;
        askChip.style.left = right + 'px';
        askChip.style.top = y + 'px';
        askChip.title = tip;
        askChip.setAttribute('aria-label', tip);
        const open = ed.askAt === 'part';
        askChip.setAttribute('aria-pressed', open ? 'true' : 'false');
        if (!open) {
            askBox.hidden = true;
            askBox.__for = null;
            return;
        }
        const forKey = (ed.sel || '') + '|' + (ed.selCol || '');
        let ta = null;
        if (askBox.hidden || askBox.__for !== forKey) {
            ta = fillAskBox(askBox, choices);
            askBox.__for = forKey;
        }
        askBox.hidden = false;
        const x = Math.max(4, Math.min(sheet.clientWidth - askBox.offsetWidth - 4, right - askBox.offsetWidth));
        let by = y + 30;
        if (by + askBox.offsetHeight > sheet.clientHeight - 4 && y - askBox.offsetHeight - 6 > 0) by = y - askBox.offsetHeight - 6;
        askBox.style.left = x + 'px';
        askBox.style.top = by + 'px';
        if (ta) setTimeout(() => ta.focus(), 0);
    }

    askChip.addEventListener('pointerdown', (e) => e.stopPropagation());
    askChip.addEventListener('click', (e) => {
        e.stopPropagation();
        if (!ed || !ed.sel) return;
        ed.askAt = ed.askAt === 'part' ? null : 'part';
        renderRibbon(partByKey(ed.sel));
    });
    askBox.addEventListener('pointerdown', (e) => e.stopPropagation());
    askBox.addEventListener('click', (e) => e.stopPropagation());
    askHeadBtn.addEventListener('click', () => {
        if (!ed) return;
        ed.askAt = ed.askAt === 'report' ? null : 'report';
        renderRibbon(ed.sel ? partByKey(ed.sel) : null);
    });

    // The words go to the agent with what they are about pointed out (the whole report: no part) and the quick changes kept.
    async function sendAsk(choice, ta, btn) {
        if (!ed) return;
        const text = ta.value.trim();
        if (!text) { ta.focus(); return; }
        const mine = ed;
        btn.disabled = true;
        let r;
        try {
            r = JSON.parse(await agentChat.invokeMethodAsync('ReportEditAsk', mine.info.line, mine.info.report, mine.info.version, JSON.stringify(editList()),
                choice.name, JSON.stringify(choice.ids || []), text));
        } catch {
            r = { ok: false, message: 'It could not be sent. Please try again.' };
        }
        if (ed !== mine) return;
        btn.disabled = false;
        if (r && r.ok) close();
        else msgLine.textContent = (r && r.message) || 'It could not be sent. Please try again.';
    }

    // ---- round 1 of dragging (30-Nov-2026, the agreed prototype PGnKMwSUHr7xFthqjqniUo, "slots" + "on let go") ----
    // The summary boxes and charts at the top of page 1 sit in rows that share the width evenly (at most 4). The server's
    // picture says where each stands (ed.data.slots: rows of keys, each part's rect in the picture's pixels). Dragging one
    // shows where it will go - the row's new slots dashed with its own filled, or a line saying "A new row here" - and on
    // let go the rows go to the server as ONE quick change ({kind: "slots", rows, moved, names}) and the picture is drawn
    // again (no AI). A heading carries its section. A bottom edge is pulled for the height ({kind: "slotHeight"}).

    let drag = null;

    // The slot key a clicked part stands for (a summary box, a chart, a heading), or null.
    function slotOf(p) {
        const S = ed && ed.data && ed.data.slots;
        return p && p.slot && S && S.parts && S.parts[p.slot] ? p.slot : null;
    }

    function slotRowsOf(S) {
        return (S.rows || []).map((r) => r.keys.slice());
    }

    // Which part of its row each box and chart spans, as drawn (key -> [left, right], 0..1).
    function spansOf(S) {
        const out = {};
        Object.keys(S.parts || {}).forEach((key) => {
            const sp = S.parts[key];
            if (sp.span) out[key] = sp.span.slice();
        });
        return out;
    }

    // "Keep their own size" (30-Nov-2026, the user's pick): a row that changes is laid out again - each part keeps its width,
    // packed from the left; a row wider than the area shares it in proportion to their widths (the server's RowSpans).
    function packRow(S, keys) {
        const ws = keys.map((key) => { const s = (S.parts[key] && S.parts[key].span) || [0, 1]; return Math.max(0.05, s[1] - s[0]); });
        const total = ws.reduce((a, b) => a + b, 0), f = total > 1 ? 1 / total : 1;
        let x = 0;
        return keys.map((key, i) => { const l = x; x += ws[i] * f; return [l, x]; });
    }

    const r4 = (v) => Math.round(v * 10000) / 10000;

    // A point of the pointer in the picture's own pixels.
    function at(e) {
        const r = sheet.getBoundingClientRect(), k = sheet.clientWidth / ed.data.width;
        return { x: (e.clientX - r.left) / k, y: (e.clientY - r.top) / k };
    }

    // The part a press may drag: the clicked part's slot, else the smallest box or chart under the point (a summary box's
    // caption and value are clicked on their own, but dragging them moves the box).
    function slotUnder(pt, p) {
        const S = ed.data.slots, own = slotOf(p);
        if (own) return own;
        let best = null, area = Infinity;
        Object.keys(S.parts).forEach((key) => {
            const sp = S.parts[key], r = sp.rect;
            if (sp.kind === 'head' || pt.x < r[0] || pt.x > r[0] + r[2] || pt.y < r[1] || pt.y > r[1] + r[3] || r[2] * r[3] >= area) return;
            best = key;
            area = r[2] * r[3];
        });
        return best;
    }

    function canDrag(e) {
        return ed && ed.data && ed.data.slots && !ed.busy && pill.hidden && !drag && (e.button === undefined || e.button === 0);
    }

    function press(e, p) {
        if (!canDrag(e)) return;
        const pt = at(e), key = slotUnder(pt, p);
        if (!key) return;
        const S = ed.data.slots;
        drag = { kind: S.parts[key].kind === 'head' ? 'section' : 'part', key: key, S: S, from: pt, cx: e.clientX, cy: e.clientY, moved: false, plan: null };
        listen(true);
    }

    function pressEdge(e, key) {
        if (!canDrag(e)) return;
        e.preventDefault();
        e.stopPropagation();
        const S = ed.data.slots, sp = S.parts[key];
        drag = {
            kind: 'height', key: key, S: S, from: at(e), cx: e.clientX, cy: e.clientY, moved: false, h: sp.rect[3],
            min: sp.kind === 'box' ? S.minBox || 48 : S.minChart || 150, max: S.maxH || 660
        };
        listen(true);
    }

    // A box's or chart's right edge (any part), or the left edge of one alone in its row: its width, the other edge staying
    // put, snapped to the stops (the edges of the slots in rows of 2, 3 and 4), at least a quarter of the row (or its width now
    // when that is less); the parts after it in its row keep their widths and move along, so it can't push them off the row.
    function pressSide(e, key, side) {
        if (!canDrag(e)) return;
        e.preventDefault();
        e.stopPropagation();
        const S = ed.data.slots, sp = S.parts[key];
        const span = (sp.span || [0, 1]).slice();
        const row = ((S.rows || []).find((r) => r.keys.indexOf(key) >= 0) || { keys: [key] }).keys;
        const after = row.slice(row.indexOf(key) + 1).reduce((a, k2) => { const s = (S.parts[k2] && S.parts[k2].span) || [0, 0]; return a + (s[1] - s[0]); }, 0);
        drag = { kind: 'width', key: key, side: side, S: S, from: at(e), cx: e.clientX, cy: e.clientY, moved: false, span: span, newSpan: span, row: row, room: 1 - after };
        listen(true);
    }

    function stopsOf(S) {
        return S.stops || [0, 0.25, 1 / 3, 0.5, 2 / 3, 0.75, 1];
    }

    function snapStop(S, f) {
        return stopsOf(S).reduce((best, s) => (Math.abs(s - f) < Math.abs(best - f) ? s : best), 0);
    }

    // Where a span puts a part across the row (the server's SpanRect).
    function spanRect(S, span, y, h) {
        const unit = S.x1 - S.x0 + S.gap;
        return [S.x0 + span[0] * unit, y, (span[1] - span[0]) * unit - S.gap, h];
    }

    function listen(on) {
        const f = on ? window.addEventListener : window.removeEventListener;
        f.call(window, 'pointermove', onMove);
        f.call(window, 'pointerup', onUp);
        f.call(window, 'pointercancel', onCancel);
    }

    function onMove(e) {
        if (!drag || !ed) return;
        if (!drag.moved) {
            if (Math.hypot(e.clientX - drag.cx, e.clientY - drag.cy) < 4) return;
            drag.moved = true;
            unselect();
            tag.hidden = true;
            hits.forEach((o) => o.classList.remove('hov'));
            gripsOn([]);
            box.classList.add(drag.kind === 'height' || drag.kind === 'rowh' || drag.kind === 'titleh' ? 'sizing'
                : drag.kind === 'width' || drag.kind === 'colw' ? 'widening' : 'dragging');
        }
        e.preventDefault();
        const pt = at(e);
        if (drag.kind === 'col' || drag.kind === 'colw' || drag.kind === 'rowh' || drag.kind === 'titleh') {
            moveList(pt);
            return;
        }
        if (drag.kind === 'width') {
            const S = drag.S, unit = S.x1 - S.x0 + S.gap, l = drag.span[0], r = drag.span[1], min = Math.min(S.minSpan || 0.25, r - l);
            const f = drag.side === 'r' ? (pt.x + S.gap - S.x0) / unit : (pt.x - S.x0) / unit;
            const lo = drag.side === 'r' ? l + min : 0, hi = drag.side === 'r' ? drag.room : r - min;
            const ok = stopsOf(S).filter((s) => s >= lo - 1e-6 && s <= hi + 1e-6);
            const s = ok.length ? ok.reduce((best, x) => (Math.abs(x - f) < Math.abs(best - f) ? x : best), ok[0]) : Math.max(lo, Math.min(hi, f));
            drag.newSpan = drag.side === 'r' ? [l, s] : [s, r];
            const rect = S.parts[drag.key].rect;
            draw({ newH: spanRect(S, drag.newSpan, rect[1], rect[3]) });
            return;
        }
        if (drag.kind === 'height') {
            drag.newH = Math.max(drag.min, Math.min(drag.max, drag.h + pt.y - drag.from.y));
            const r = drag.S.parts[drag.key].rect;
            draw({ newH: [r[0], r[1], r[2], drag.newH] });
            return;
        }
        drag.plan = drag.kind === 'section' ? sectionPlan(drag.S, drag.key, pt) : slotPlan(drag.S, drag.key, pt);
        const shows = { lifted: drag.plan.lifted, rowFade: drag.plan.rowFade, slots: drag.plan.slots, line: drag.plan.line };
        if (drag.plan.line) shows.lineText = drag.kind === 'section' ? 'The section goes here' : 'A new row here';
        shows.chip = { x: pt.x, y: pt.y, text: chipText(drag.key) };
        draw(shows);
    }

    function onUp(e) {
        if (!drag || !ed) { endDrag(); return; }
        const d = drag;
        endDrag();
        if (!d.moved) {
            if (d.kind === 'colw') clickColEdge(d.j);
            return;
        }
        // the click that follows a drag picks nothing (the next press clears this)
        ed.noClick = true;
        if (d.kind === 'col' || d.kind === 'colw' || d.kind === 'rowh' || d.kind === 'titleh') {
            dropList(d);
            return;
        }
        if (d.kind === 'height') {
            if (d.newH !== undefined && Math.abs(d.newH - d.h) >= 1) setSlotHeight(d.key, d.newH, d.h);
            return;
        }
        if (d.kind === 'width') {
            if (Math.abs(d.newSpan[0] - d.span[0]) > 1e-6 || Math.abs(d.newSpan[1] - d.span[1]) > 1e-6) setSlotSpan(d.key, d.newSpan);
            return;
        }
        if (d.plan && !d.plan.same) setSlotRows(d.plan.rows, [d.key]);
    }

    function onCancel() {
        endDrag();
    }

    function endDrag() {
        if (drag && drag.ghost) drag.ghost.remove();
        drag = null;
        listen(false);
        box.classList.remove('dragging', 'sizing', 'widening');
        ov.textContent = '';
        ov.hidden = true;
        chip.hidden = true;
    }

    // What the chip at the pointer says: "Chart: Race Breakdown", "Summary box: TOTAL", "Section: Charts".
    function chipText(key) {
        const p = (ed.data.parts || []).find((x) => x.slot === key);
        if (key.indexOf('head:') === 0) return 'Section: ' + (p ? p.name.replace(/^[“"]|[”"]$/g, '') : key.substring(5));
        if (key.indexOf('box:') === 0) return 'Summary box' + (p && p.detail ? ': ' + p.detail : '');
        return p ? p.name : 'Chart';
    }

    // The drag's marks on the page (rects in the picture's pixels).
    function draw(s) {
        const k = sheet.clientWidth / ed.data.width;
        const put = (cls, r, text) => {
            const d = el('div', { cls: cls, style: 'left:' + r[0] * k + 'px;top:' + r[1] * k + 'px;' + (r.length > 2 ? 'width:' + r[2] * k + 'px;height:' + r[3] * k + 'px;' : '') });
            if (text) d.textContent = text;
            ov.appendChild(d);
        };
        ov.textContent = '';
        if (s.lifted) put('ed-lifted', s.lifted);
        if (s.rowFade) put('ed-rowfade', s.rowFade);
        (s.slots || []).forEach((sl) => put('ed-slot' + (sl.mine ? ' mine' : ''), sl.r));
        if (s.line) {
            put('ed-mark', s.line);
            put('ed-marklbl', [s.line[0] + 8, s.line[1] - 3], s.lineText);
        }
        if (s.newH) put('ed-newh', s.newH);
        if (s.colArea) put('ed-colarea', s.colArea);
        if (s.guide) put('ed-guide', s.guide);
        ov.hidden = false;
        if (s.chip) {
            chip.textContent = s.chip.text;
            chip.style.left = s.chip.x * k + 14 + 'px';
            chip.style.top = s.chip.y * k + 16 + 'px';
            chip.hidden = false;
        } else chip.hidden = true;
    }

    // Each row's top and bottom on the page as drawn.
    function bandsOf(S) {
        return S.rows.map((r) => {
            const rs = r.keys.map((k) => S.parts[k].rect);
            return { top: Math.min.apply(null, rs.map((x) => x[1])), bottom: Math.max.apply(null, rs.map((x) => x[1] + x[3])) };
        });
    }

    // Where a dragged box or chart goes (the prototype's slotPlan): over a row's top or bottom edge (a quarter of it, at most
    // 22 px) = a new row there; over the rest of it = into that row, before the parts whose middle is right of the pointer;
    // a row already holding the most = a new row under it. Returns the new rows (keys), whether nothing changed, and the marks.
    function slotPlan(S, key, p) {
        const rows = S.rows, bands = bandsOf(S), x0 = S.x0, x1 = S.x1, gap = S.gap;
        let plan = { mode: 'new', at: rows.length };
        for (let i = 0; i < rows.length; i++) {
            const b = bands[i], next = bands[i + 1], lower = next ? (b.bottom + next.top) / 2 : Infinity;
            if (p.y > lower) continue;
            const hgt = Math.max(1, b.bottom - b.top), edge = Math.min(0.25 * hgt, 22), dy = p.y - b.top, r = rows[i];
            const others = r.head ? [] : r.keys.filter((x) => x !== key);
            if (r.head) plan = { mode: 'new', at: dy < hgt / 2 ? i : i + 1 };
            else if (dy < edge) plan = { mode: 'new', at: i };
            else if (dy > hgt - edge || others.length >= (S.max || 4)) plan = { mode: 'new', at: i + 1 };
            else plan = { mode: 'join', row: i, k: others.filter((x) => S.parts[x].rect[0] + S.parts[x].rect[2] / 2 < p.x).length, others: others };
            break;
        }
        const out = [];
        rows.forEach((r, i) => {
            if (plan.mode === 'new' && plan.at === i) out.push([key]);
            if (r.head) { out.push(r.keys.slice()); return; }
            let ids = r.keys.filter((x) => x !== key);
            if (plan.mode === 'join' && plan.row === i) ids.splice(plan.k, 0, key);
            if (ids.length) out.push(ids);
        });
        if (plan.mode === 'new' && plan.at === rows.length) out.push([key]);
        const me = S.parts[key].rect, res = { rows: out, same: JSON.stringify(out) === JSON.stringify(slotRowsOf(S)), lifted: me };
        if (plan.mode === 'join') {
            // the row as it will be: each part its own size, packed from the left (shared out when they don't fit)
            const b = bands[plan.row], keys = plan.others.slice();
            keys.splice(plan.k, 0, key);
            const spans = packRow(S, keys);
            res.rowFade = [x0 - 4, b.top - 4, x1 - x0 + 8, b.bottom - b.top + 8];
            res.slots = keys.map((k2, i) => ({ r: spanRect(S, spans[i], b.top, b.bottom - b.top), mine: k2 === key }));
        } else {
            const prev = bands[plan.at - 1], next = bands[plan.at];
            const y = prev && next ? (prev.bottom + next.top) / 2 : next ? next.top - 4 : prev ? prev.bottom + 4 : 0;
            res.line = [x0 - 8, y - 2, x1 - x0 + 16, 4];
        }
        return res;
    }

    // Where a dragged heading takes its section (the heading and the rows under it, up to the next heading): before or
    // after another section, at the gap nearest the pointer.
    function sectionPlan(S, key, p) {
        const bands = bandsOf(S), blocks = [];
        let cur = null;
        S.rows.forEach((r, i) => {
            if (r.head || !cur) { cur = { head: r.head ? r.keys[0] : null, rows: [], top: bands[i].top, bottom: bands[i].bottom }; blocks.push(cur); }
            cur.rows.push(r.keys.slice());
            cur.bottom = Math.max(cur.bottom, bands[i].bottom);
        });
        const from = blocks.findIndex((b) => b.head === key);
        const gapY = (i) => (i === 0 ? blocks[0].top - 4 : i === blocks.length ? blocks[i - 1].bottom + 4 : (blocks[i - 1].bottom + blocks[i].top) / 2);
        let t = 0, best = Infinity;
        for (let i = 0; i <= blocks.length; i++) { const dd = Math.abs(p.y - gapY(i)); if (dd < best) { best = dd; t = i; } }
        const order = blocks.slice(), moved = order.splice(from, 1)[0];
        order.splice(t > from ? t - 1 : t, 0, moved);
        const rows = [];
        order.forEach((b) => b.rows.forEach((r) => rows.push(r)));
        return {
            rows: rows, same: from < 0 || t === from || t === from + 1,
            lifted: [S.x0, blocks[Math.max(0, from)].top, S.x1 - S.x0, blocks[Math.max(0, from)].bottom - blocks[Math.max(0, from)].top],
            line: [S.x0 - 8, gapY(t) - 2, S.x1 - S.x0 + 16, 4]
        };
    }

    // The new rows: a row that changed is laid out again (each part its own size, packed from the left); a row as it was
    // stays as drawn.
    function setSlotRows(rows, moved) {
        pushUndo();
        const S = ed.data.slots, before = (S.rows || []).filter((r) => !r.head).map((r) => r.keys.join('|')), spans = {};
        rows.forEach((r) => {
            if (!r.length || r[0].indexOf('head:') === 0 || before.indexOf(r.join('|')) >= 0) return;
            packRow(S, r).forEach((sp, i) => { spans[r[i]] = sp; });
        });
        commitSlots(rows, spans, moved);
    }

    // A box's or chart's new place across its row (its right edge pulled, or the left edge of one alone in its row): the parts
    // after it keep their widths and move along.
    function setSlotSpan(key, span) {
        pushUndo();
        const S = ed.data.slots, row = ((S.rows || []).find((r) => r.keys.indexOf(key) >= 0) || { keys: [key] }).keys, spans = {};
        spans[key] = span;
        let x = span[1];
        row.slice(row.indexOf(key) + 1).forEach((k2) => {
            const s = (S.parts[k2] && S.parts[k2].span) || [0, 0], w = s[1] - s[0];
            spans[k2] = [x, x + w];
            x += w;
        });
        const prev = ed.edits.get('slots');
        commitSlots(prev ? prev.rows : slotRowsOf(S), spans, []);
    }

    // The rows and the places of the parts that moved or changed size, as ONE quick change ("slots", over the places the
    // version has) - none when everything is back as the version had it. Wider and narrower are told against how it opened.
    function commitSlots(rows, given, moved) {
        const prev = ed.edits.get('slots'), base = ed.spanBase || {};
        const spans = Object.assign({}, (prev && prev.spans) || {});
        Object.keys(given).forEach((k2) => { spans[k2] = [r4(given[k2][0]), r4(given[k2][1])]; });
        const same = (a, b) => a && b && Math.abs(a[0] - b[0]) < 2e-4 && Math.abs(a[1] - b[1]) < 2e-4;
        if (ed.slotsBase && JSON.stringify(rows) === JSON.stringify(ed.slotsBase) && Object.keys(spans).every((k2) => same(spans[k2], base[k2]))) {
            ed.edits.delete('slots');
            redrawSoon();
            return;
        }
        const width = (s) => s[1] - s[0];
        const wider = Object.keys(spans).filter((k2) => base[k2] && width(spans[k2]) > width(base[k2]) + 2e-4);
        const narrower = Object.keys(spans).filter((k2) => base[k2] && width(spans[k2]) < width(base[k2]) - 2e-4);
        const all = ((prev && prev.moved) || []).concat(moved || []).filter((k2, i, a) => a.indexOf(k2) === i);
        const names = {};
        all.concat(wider, narrower).forEach((k2) => {
            const sp = ed.data.slots.parts[k2];
            if (sp) names[k2] = sp.name;
            else if (prev && prev.names && prev.names[k2]) names[k2] = prev.names[k2];
        });
        ed.edits.set('slots', { key: 'slots', kind: 'slots', rows: rows, spans: spans, moved: all, wider: wider, narrower: narrower, names: names });
        redrawSoon();
    }

    // A box's or chart's new height (pixels of the picture) as one quick change; was = its height when it opened.
    function setSlotHeight(key, h, was) {
        pushUndo();
        const ek = 'slotH:' + key, prev = ed.edits.get(ek), first = prev ? prev.was : was;
        if (Math.abs(h - first) < 1) ed.edits.delete(ek);
        else {
            const names = {};
            names[key] = ed.data.slots.parts[key].name;
            ed.edits.set(ek, { key: ek, kind: 'slotHeight', part: key, h: Math.round(h * 10) / 10, was: first, names: names });
        }
        redrawSoon();
    }

    // ---- round 2 of dragging (30-Nov-2026, the agreed prototype): the list's columns, like Excel's header row ----
    // Only the column titles react (the "calm list"): a title lights up with grips on its edges; dragging it moves its column
    // (a picture of the column follows the pointer, a line shows where it goes); an edge between two titles is pulled for the
    // width - the next column gives up the room - and double-clicked to fit; the titles' bottom edge and the first row's
    // bottom edge set their heights (every row follows). The server's picture says where the columns are (ed.data.list);
    // each change goes as one quick change (colOrder, colWidths, rowHeight, titleHeight) and the picture is drawn again.

    // The columns' widths together (pixels of the picture): a table's are the list across; a list of boxes has gaps between
    // its columns that belong to no column (the server says how wide its columns are together).
    function listWidth(L) {
        return typeof L.width === 'number' ? L.width : L.x1 - L.x0;
    }

    function listBaseOf(L) {
        const shares = {};
        L.cols.forEach((c) => { shares[c.key] = c.share; });
        // the heights as drawn when it opened (what an edge pulled back to its place compares with); every column's place and
        // the hidden ones (1-Dec-2026)
        return { order: orderOf(L), shares: shares, width: listWidth(L), rowH: L.row ? L.row[3] : L.rowH, titleH: L.titles ? L.titles[3] : L.titleH, hidden: (L.hidden || []).map((h) => h.key) };
    }

    // Every column's key in the order they stand - a hidden one where it was (the server's order, when some are hidden).
    function orderOf(L) {
        return L.order && L.order.length ? L.order.slice() : L.cols.map((c) => c.key);
    }

    // The order of every column for these shown ones in this order: each hidden column stays after the column it stood after
    // (the first ones before them all).
    function fullOrder(L, shown) {
        const hid = (L.hidden || []).map((h) => h.key);
        if (!hid.length) return shown.slice();
        const after = new Map();
        let prev = null;
        orderOf(L).forEach((k) => {
            if (hid.indexOf(k) < 0) { prev = k; return; }
            if (!after.has(prev)) after.set(prev, []);
            after.get(prev).push(k);
        });
        const out = (after.get(null) || []).slice();
        shown.forEach((k) => { out.push(k); (after.get(k) || []).forEach((h) => out.push(h)); });
        return out;
    }

    function canPress(e) {
        return ed && ed.data && !ed.busy && pill.hidden && !drag && (e.button === undefined || e.button === 0);
    }

    function addListEl(node) {
        sheet.insertBefore(node, pill);
        listEls.push(node);
    }

    function showTag(x, y, text) {
        const k = sheet.clientWidth / ed.data.width;
        tag.textContent = text;
        tag.hidden = false;
        tag.style.left = Math.max(0, x) * k + 'px';
        tag.style.top = y * k + 'px';
    }

    // The grips on these edges between the titles (edge j: between column j and j + 1).
    function gripsOn(js) {
        listEls.forEach((o) => { if (o.__j !== undefined) o.classList.toggle('on', js.indexOf(o.__j) >= 0); });
    }

    function layoutList(k) {
        const L = ed.data.list;
        // one column shown is enough when others are hidden: it can still be clicked, and the marks bring them back
        if (!L || !L.cols || !L.cols.length || (L.cols.length < 2 && !(L.hidden || []).length)) return;
        const T = L.titles, n = L.cols.length;
        L.cols.forEach((c, j) => {
            const r = c.rect;
            const col = el('div', {
                cls: 'ed-col', role: 'button', 'aria-label': 'Column “' + c.title + '”: drag it left or right, or click it to hide it',
                style: 'left:' + r[0] * k + 'px;top:' + T[1] * k + 'px;width:' + r[2] * k + 'px;height:' + T[3] * k + 'px;'
            });
            col.addEventListener('mouseenter', () => {
                if (drag) return;
                showTag(Math.min(r[0], L.x1 - 360), T[1], 'Column “' + c.title + '” · drag it left or right · click to hide');
                gripsOn([j - 1, j]);
            });
            col.addEventListener('mouseleave', () => { tag.hidden = true; gripsOn([]); });
            col.addEventListener('pointerdown', (e) => pressCol(e, j));
            col.addEventListener('click', (e) => {
                e.stopPropagation();
                if (ed.noClick) return;
                // a plain click: the column's bar (Hide column), with the column titles' own toolbar where the report has one
                const p = (ed.data.parts || []).find((x) => x.kind === 'titles' && (x.rects || []).some((q) => q[0] <= r[0] + r[2] / 2 && q[0] + q[2] >= r[0] + r[2] / 2 && q[1] <= T[1] + T[3] / 2 && q[1] + q[3] >= T[1] + T[3] / 2));
                select(p || columnPart(c.key), c.key);
            });
            addListEl(col);
        });
        colSelOn();
        // a purple mark where hidden columns were: click it to bring them back (side by side ones share one)
        hiddenSpots(L).forEach((sp) => {
            const said = spotText(sp);
            const d = el('b', { role: 'button', tabindex: '0', 'aria-label': said });
            const m = el('div', { cls: 'ed-hmark', style: 'left:' + sp.x * k + 'px;top:' + T[1] * k + 'px;height:' + T[3] * k + 'px;' }, [el('i', {}), d]);
            d.addEventListener('mouseenter', () => {
                if (drag) return;
                m.classList.add('hot');
                showTag(Math.min(sp.x + 10, L.x1 - 330), T[1] - 8, said);
            });
            d.addEventListener('mouseleave', () => { m.classList.remove('hot'); tag.hidden = true; });
            d.addEventListener('pointerdown', (e) => e.stopPropagation());
            d.addEventListener('click', (e) => { e.stopPropagation(); showColumns(sp.keys); });
            d.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); showColumns(sp.keys); } });
            addListEl(m);
        });
        for (let j = 0; j < n - 1; j++) {
            const x = (L.cols[j].rect[0] + L.cols[j].rect[2] + L.cols[j + 1].rect[0]) / 2;
            const edge = el('div', { cls: 'ed-cedge', 'aria-hidden': 'true', style: 'left:' + (x * k - 5) + 'px;top:' + T[1] * k + 'px;width:10px;height:' + T[3] * k + 'px;' }, [el('i', {})]);
            edge.__j = j;
            edge.addEventListener('mouseenter', () => {
                if (drag) return;
                showTag(Math.min(x + 4, L.x1 - 300), T[1], 'Drag to change the width · double-click to fit');
                gripsOn([j]);
            });
            edge.addEventListener('mouseleave', () => { tag.hidden = true; gripsOn([]); });
            edge.addEventListener('pointerdown', (e) => pressColEdge(e, j));
            addListEl(edge);
        }
        const rowEdge = (y, h, kind) => {
            const edge = el('div', { cls: 'ed-redge', 'aria-hidden': 'true', style: 'left:' + L.x0 * k + 'px;top:' + (y * k - h / 2) + 'px;width:' + (L.x1 - L.x0) * k + 'px;height:' + h + 'px;' });
            edge.addEventListener('mouseenter', () => {
                if (drag) return;
                showTag(L.x1 - (kind === 'row' ? 250 : 230), y - 2, kind === 'row' ? 'Row height · every row follows' : 'Height of the column titles');
            });
            edge.addEventListener('mouseleave', () => { tag.hidden = true; });
            edge.addEventListener('pointerdown', (e) => pressRowEdge(e, kind, y));
            addListEl(edge);
        };
        if (typeof L.titleH === 'number') rowEdge(T[1] + T[3], 6, 'title');
        if (L.row) rowEdge(L.row[1] + L.row[3], 8, 'row');
    }

    function pressCol(e, j) {
        if (!canPress(e) || !ed.data.list) return;
        const L = ed.data.list, pt = at(e);
        drag = { kind: 'col', j: j, L: L, from: pt, cx: e.clientX, cy: e.clientY, moved: false, grab: pt.x - L.cols[j].rect[0], target: j };
        listen(true);
    }

    function pressColEdge(e, j) {
        if (!canPress(e) || !ed.data.list) return;
        e.preventDefault();
        e.stopPropagation();
        const L = ed.data.list, W = listWidth(L);
        drag = { kind: 'colw', j: j, L: L, from: at(e), cx: e.clientX, cy: e.clientY, moved: false, a: L.cols[j].share * W, b: L.cols[j + 1].share * W };
        drag.nw = drag.a;
        listen(true);
    }

    function pressRowEdge(e, kind, y) {
        if (!canPress(e) || !ed.data.list) return;
        e.preventDefault();
        e.stopPropagation();
        // from the height as drawn (a row whose text needs more than its set height is drawn taller): the edge stays under the
        // pointer (30-Nov-2026 site test: 10 px pulled, 7 px moved)
        const L = ed.data.list, base = kind === 'row' ? (L.row ? L.row[3] : L.rowH) : (L.titles ? L.titles[3] : L.titleH);
        drag = {
            kind: kind === 'row' ? 'rowh' : 'titleh', L: L, from: at(e), cx: e.clientX, cy: e.clientY, moved: false, y: y, base: base, h: base,
            min: kind === 'row' ? L.minRow : L.minTitle, max: kind === 'row' ? L.maxRow : L.maxTitle
        };
        listen(true);
    }

    // The order with column j moved to place t (among the others), and whether it keeps every cell over several columns
    // (a totals row's "Total") over columns side by side. Every column's order: a hidden one stays after the column it stood
    // after (1-Dec-2026).
    function orderWith(L, j, t) {
        const keys = L.cols.map((c) => c.key), me = keys[j];
        const rest = keys.filter((k, i) => i !== j);
        rest.splice(t, 0, me);
        const all = fullOrder(L, rest);
        const ok = (L.spans || []).every((span) => {
            const at2 = span.map((k) => all.indexOf(k));
            return at2.indexOf(-1) < 0 && Math.max.apply(null, at2) - Math.min.apply(null, at2) === span.length - 1;
        });
        return { order: all, ok: ok };
    }

    // While a list drag goes on (from onMove): the marks for it.
    function moveList(pt) {
        const d = drag, L = d.L, T = L.titles, bottom = L.rowsBottom;
        if (d.kind === 'col') {
            const c = L.cols[d.j], w = c.rect[2];
            const gx = Math.max(L.x0 - 24, Math.min(L.x1 - w + 24, pt.x - d.grab));
            // where it goes follows the pointer, to the nearest place that keeps a totals cell whole
            const others = L.cols.filter((x, i) => i !== d.j);
            const raw = others.filter((x) => x.rect[0] + x.rect[2] / 2 < pt.x).length;
            let best = d.j;
            for (let off = 0; off <= others.length; off++) {
                const cands = off === 0 ? [raw] : [raw - off, raw + off];
                const hit = cands.find((t) => t >= 0 && t <= others.length && orderWith(L, d.j, t).ok);
                if (hit !== undefined) { best = hit; break; }
            }
            d.target = best;
            const mx = best === d.j ? c.rect[0] : best < others.length ? others[best].rect[0] : L.x1;
            draw({ colArea: [c.rect[0], T[1], w, bottom - T[1]], guide: [mx - 1.5, T[1] - 12, 3, bottom - T[1] + 24] });
            ghostAt(d, gx, T[1] - 8, w, Math.min(bottom - T[1], 340));
            return;
        }
        if (d.kind === 'colw') {
            const A = L.cols[d.j], B = L.cols[d.j + 1];
            d.nw = Math.max(A.min, Math.min(d.a + d.b - B.min, d.a + pt.x - d.from.x));
            const x = A.rect[0] + d.nw;
            draw({ guide: [x - 1, T[1] - 6, 2, bottom - T[1] + 12] });
            return;
        }
        d.h = Math.max(d.min, Math.min(d.max, d.base + pt.y - d.from.y));
        const y = d.y + (d.h - d.base);
        draw({ guide: [L.x0 - 6, y - 1, L.x1 - L.x0 + 12, 2] });
    }

    // A picture of the column (its title and first rows, cut from the page) at the pointer.
    function ghostAt(d, x, y, w, h) {
        const k = sheet.clientWidth / ed.data.width, c = d.L.cols[d.j];
        if (!d.ghost) {
            d.ghost = el('div', { cls: 'ed-ghost' });
            d.ghost.style.backgroundImage = 'url("' + img.src + '")';
            d.ghost.style.backgroundSize = sheet.clientWidth + 'px auto';
            d.ghost.style.backgroundPosition = -(c.rect[0] * k) + 'px ' + -(d.L.titles[1] * k) + 'px';
            d.ghost.style.width = w * k + 'px';
            d.ghost.style.height = h * k + 'px';
            sheet.insertBefore(d.ghost, ov);        // under the marks: the line where it goes stays on top
        }
        d.ghost.style.left = x * k + 'px';
        d.ghost.style.top = y * k + 'px';
    }

    // On let go (from onUp): the list's change.
    function dropList(d) {
        const L = d.L;
        if (d.kind === 'col') {
            if (d.target !== d.j) {
                const o = orderWith(L, d.j, d.target);
                if (o.ok) setColOrder(o.order, L.cols[d.j].key);
            }
            return;
        }
        if (d.kind === 'colw') {
            if (Math.abs(d.nw - d.a) >= 0.5) setColWidths(L, d.j, d.nw);
            return;
        }
        if (Math.abs(d.h - d.base) >= 0.5) setListHeight(d.kind === 'rowh' ? 'row' : 'title', d.h);
    }

    // A column edge clicked (not pulled): a second click soon after fits the column on its left - its title and every value
    // on one line - the next column giving or taking the room.
    function clickColEdge(j) {
        const now = Date.now();
        if (!lastEdgeClick || lastEdgeClick.j !== j || now - lastEdgeClick.t > 450) {
            lastEdgeClick = { j: j, t: now };
            return;
        }
        lastEdgeClick = null;
        const L = ed.data.list, W = listWidth(L), A = L.cols[j], B = L.cols[j + 1], a = A.share * W, b = B.share * W;
        const nw = Math.max(A.min, Math.min(a + b - B.min, A.fit));
        if (Math.abs(nw - a) < 0.5) {
            showTag(Math.min(B.rect[0] + 4, L.x1 - 300), L.titles[1], '“' + A.title + '” already fits its title and values');
            return;
        }
        setColWidths(L, j, nw);
    }

    function namesOf(L, keys) {
        const out = {};
        keys.forEach((key) => { const c = L.cols.find((x) => x.key === key); if (c) out[key] = c.title; });
        return out;
    }

    function setColOrder(order, movedKey) {
        pushUndo();
        const prev = ed.edits.get('colOrder');
        if (ed.listBase && JSON.stringify(order) === JSON.stringify(ed.listBase.order)) ed.edits.delete('colOrder');
        else {
            const moved = ((prev && prev.moved) || []).concat([movedKey]).filter((k, i, a) => a.indexOf(k) === i);
            ed.edits.set('colOrder', { key: 'colOrder', kind: 'colOrder', order: order, moved: moved, names: namesOf(ed.data.list, moved) });
        }
        redrawSoon();
    }

    // Column j at width nw (pixels of the picture), the next column giving or taking the room; every column's share goes.
    function setColWidths(L, j, nw) {
        pushUndo();
        const W = listWidth(L), shares = {};
        L.cols.forEach((c) => { shares[c.key] = c.share; });
        const a = L.cols[j], b = L.cols[j + 1], both = a.share + b.share;
        shares[a.key] = Math.round(nw / W * 100000) / 100000;
        shares[b.key] = Math.round((both - nw / W) * 100000) / 100000;
        commitWidths(L, shares, [a.key, b.key]);
        redrawSoon();
    }

    // The shown columns' shares as ONE quick change ("colWidths") - none when every one is as the version had it. Wider and
    // narrower are told for the columns whose edge the user pulled or fitted (touched now, and before: sized), not for the ones
    // that only shared a hidden column's room or gave it back (1-Dec-2026, the prototype's Done wording).
    function commitWidths(L, shares, touched) {
        const base = (ed.listBase && ed.listBase.shares) || {}, keys = Object.keys(shares), prev = ed.edits.get('colWidths');
        if (keys.length === Object.keys(base).length && keys.every((k) => base[k] !== undefined && Math.abs(shares[k] - base[k]) < 2e-4)) {
            ed.edits.delete('colWidths');
            return;
        }
        const sized = ((prev && prev.sized) || []).concat(touched || []).filter((k, i, a) => a.indexOf(k) === i);
        const wider = keys.filter((k) => sized.indexOf(k) >= 0 && base[k] !== undefined && shares[k] > base[k] + 2e-4);
        const narrower = keys.filter((k) => sized.indexOf(k) >= 0 && base[k] !== undefined && shares[k] < base[k] - 2e-4);
        ed.edits.set('colWidths', { key: 'colWidths', kind: 'colWidths', widths: shares, wider: wider, narrower: narrower, names: namesOf(L, wider.concat(narrower)), sized: sized });
    }

    // ---- hiding a column (1-Dec-2026, the agreed prototype PGnKMwSUHr7xFthqjqniUo) ----
    // A click on a column title opens its bar: Hide column. The column isn't printed while hidden (nothing is deleted), the
    // other columns share its room in proportion, a purple mark sits where it was - a click on it brings it back where it was
    // at its old width (side by side ones together, the last hidden first, so each goes back exactly) - and Undo steps back
    // either. One column always stays. The server keeps it in the list's columns operation ({kind: "colHidden", hidden:
    // [{key, share, title}], order}) with the shown ones' shares ("colWidths").

    const COL_PART = 'col:';

    // The part a column's bar stands for when the report's titles have no toolbar of their own (a report made from data).
    function columnPart(key) {
        const L = ed && ed.data && ed.data.list, c = L ? (L.cols || []).find((x) => x.key === key) : null;
        if (!c) return null;
        return { key: COL_PART + key, kind: 'column', name: 'Column “' + c.title + '”', detail: '', ids: [], rects: [[c.rect[0], L.titles[1], c.rect[2], L.titles[3]]] };
    }

    // The clicked column's outline (from its title down to the last row), drawn again when the pick changes.
    function colSelOn() {
        listEls = listEls.filter((o) => { if (o.__colsel) { o.remove(); return false; } return true; });
        const L = ed && ed.data && ed.data.list, c = L && ed.selCol ? (L.cols || []).find((x) => x.key === ed.selCol) : null;
        if (!c) return;
        const k = sheet.clientWidth / ed.data.width, T = L.titles;
        const o = el('div', { cls: 'ed-colsel', 'aria-hidden': 'true', style: 'left:' + c.rect[0] * k + 'px;top:' + T[1] * k + 'px;width:' + c.rect[2] * k + 'px;height:' + (L.rowsBottom - T[1]) * k + 'px;' });
        o.__colsel = true;
        addListEl(o);
    }

    // Where the hidden columns were: each place between the shown columns' titles (the edge between them, or the list's own
    // edge) with the columns hidden there, side by side ones together, in the order they stand.
    function hiddenSpots(L) {
        const shown = L.cols.map((c) => c.key), hid = L.hidden || [], spots = [];
        let at = -1, cur = null;
        orderOf(L).forEach((key) => {
            const i = shown.indexOf(key);
            if (i >= 0) { at = i; cur = null; return; }
            const h = hid.find((x) => x.key === key);
            if (!h) return;
            if (!cur) { cur = { after: at, keys: [], titles: [] }; spots.push(cur); }
            cur.keys.push(h.key);
            cur.titles.push(h.title);
        });
        spots.forEach((sp) => {
            const a = L.cols[sp.after], b = L.cols[sp.after + 1];
            sp.x = !a ? L.x0 : !b ? L.x1 : (a.rect[0] + a.rect[2] + b.rect[0]) / 2;
        });
        return spots;
    }

    // What the mark's hover tag says: "“Race” is hidden · click to show it", "“Name” and “Race” are hidden · click to show them".
    function spotText(sp) {
        const names = sp.titles.map((t) => '“' + t + '”');
        if (names.length === 1) return names[0] + ' is hidden · click to show it';
        return names.slice(0, -1).join(', ') + ' and ' + names[names.length - 1] + ' are hidden · click to show them';
    }

    // Widths (pixels) for these columns ({w, min, base}) filling total: each keeps its share of the room, none narrower than its
    // least (the prototype's spread) - or than it is now, or was when the editor opened (base), when the report has it
    // narrower than that (a column is never made wider for giving up room: a column back leaves the others exactly as they
    // were); the widest takes up any rounding.
    function spreadW(cols, total) {
        const w = cols.map((c) => c.w), fixed = cols.map(() => false);
        const lo = cols.map((c) => Math.min(c.min, c.w, typeof c.base === 'number' ? c.base : Infinity));
        for (let guard = 0; guard < 8; guard++) {
            const room = total - w.reduce((a, x, i) => a + (fixed[i] ? x : 0), 0);
            const sum = w.reduce((a, x, i) => a + (fixed[i] ? 0 : x), 0);
            if (sum <= 0) break;
            w.forEach((x, i) => { if (!fixed[i]) w[i] = x * room / sum; });
            let again = false;
            w.forEach((x, i) => { if (!fixed[i] && x < lo[i]) { w[i] = lo[i]; fixed[i] = true; again = true; } });
            if (!again) break;
        }
        const widest = w.reduce((b, x, i) => (x > w[b] ? i : b), 0);
        w[widest] += total - w.reduce((a, x) => a + x, 0);
        return w;
    }

    function canChangeList() {
        return ed && ed.data && ed.data.list && !ed.busy && pill.hidden && !drag;
    }

    // Hide column: the others share its room in proportion.
    function hideColumn(key) {
        if (!canChangeList()) return;
        const L = ed.data.list, col = L.cols.find((c) => c.key === key);
        if (!col || L.cols.length <= 1) return;
        pushUndo();
        const W = listWidth(L), rest = L.cols.filter((c) => c.key !== key).map((c) => ({ key: c.key, w: c.share * W, min: c.min }));
        const w = spreadW(rest, W), shares = {};
        rest.forEach((c, i) => { shares[c.key] = Math.round(w[i] / W * 100000) / 100000; });
        const hidden = (L.hidden || []).map((h) => ({ key: h.key, share: h.share, title: h.title })).concat([{ key: col.key, share: col.share, title: col.title }]);
        setHidden(L, hidden, shares);
        ed.note = '“' + col.title + '” is hidden: it isn’t printed, and the other columns share its room. To bring it back: click the purple mark where it was, or Undo.';
        unselect();
        redrawSoon();
    }

    // A mark clicked: its hidden columns come back where they were - the last one hidden first - each at its old width, the
    // others giving up the room in proportion (an exact restore when nothing else changed in between).
    function showColumns(keys) {
        if (!canChangeList()) return;
        const L = ed.data.list, W = listWidth(L), order = orderOf(L);
        // each column's width when the editor opened (it may go back to it, narrower than its title's longest word or not)
        const lb = ed.listBase || {}, baseOf = (key) => (lb.shares && typeof lb.shares[key] === 'number' && lb.width ? lb.shares[key] * lb.width : undefined);
        let cols = L.cols.map((c) => ({ key: c.key, w: c.share * W, min: c.min, base: baseOf(c.key) })), hidden = (L.hidden || []).slice();
        const back = hidden.filter((h) => keys.indexOf(h.key) >= 0);
        if (!back.length) return;
        back.slice().reverse().forEach((h) => {
            // at its old width - the narrowest it can be is no more than that (a report may have it narrower than its title's
            // longest word), and the others keep room for their own narrowest
            const mins = cols.reduce((a, c) => a + Math.min(c.min, c.w, typeof c.base === 'number' ? c.base : Infinity), 0), hmin = Math.min(h.min, h.share * W);
            const w = Math.max(Math.min(h.share * W, W - mins), Math.min(hmin, W - mins));
            const others = spreadW(cols, W - w);
            cols = cols.map((c, i) => ({ key: c.key, w: others[i], min: c.min, base: c.base })).concat([{ key: h.key, w: w, min: h.min, base: baseOf(h.key) }]);
            cols.sort((a, b) => order.indexOf(a.key) - order.indexOf(b.key));
            hidden = hidden.filter((x) => x.key !== h.key);
        });
        // named in the order they stand
        const titles = keys.map((k) => back.find((h) => h.key === k)).filter((h) => h).map((h) => '“' + h.title + '”');
        pushUndo();
        const shares = {};
        cols.forEach((c) => { shares[c.key] = Math.round(c.w / W * 100000) / 100000; });
        setHidden(L, hidden.map((h) => ({ key: h.key, share: h.share, title: h.title })), shares);
        ed.note = titles.length > 1 ? titles.slice(0, -1).join(', ') + ' and ' + titles[titles.length - 1] + ' are back where they were.' : titles[0] + ' is back where it was.';
        unselect();
        redrawSoon();
    }

    // The hidden columns and the shown ones' shares as quick changes - none when they are as the version had them.
    function setHidden(L, hidden, shares) {
        // the same columns hidden as in the version (in any order): its own entries stay
        const base = (ed.listBase && ed.listBase.hidden) || [];
        const same = hidden.length === base.length && hidden.every((h) => base.indexOf(h.key) >= 0);
        if (same) ed.edits.delete('colHidden');
        else {
            const names = {};
            hidden.forEach((h) => { names[h.key] = h.title; });
            (L.hidden || []).forEach((h) => { names[h.key] = h.title; });
            ed.edits.set('colHidden', { key: 'colHidden', kind: 'colHidden', hidden: hidden, order: orderOf(L), names: names });
        }
        commitWidths(L, shares, []);
    }

    // The rows' least height (every row follows) or the column titles' height, in pixels of the picture.
    function setListHeight(kind, h) {
        pushUndo();
        const key = kind === 'row' ? 'rowH' : 'titleH', base = ed.listBase ? ed.listBase[key] : null;
        if (base !== null && Math.abs(h - base) < 0.5) ed.edits.delete(key);
        else ed.edits.set(key, { key: key, kind: kind === 'row' ? 'rowHeight' : 'titleHeight', h: Math.round(h * 10) / 10, was: base });
        redrawSoon();
    }

    cancelBtn.addEventListener('click', close);
    doneBtn.addEventListener('click', async () => {
        if (!ed) return;
        if (ed.edits.size === 0) { close(); return; }
        const mine = ed;
        doneBtn.disabled = true;
        cancelBtn.disabled = true;
        clearTimeout(redrawTimer);
        pill.textContent = 'Saving…';
        pill.hidden = false;
        let r;
        try {
            r = JSON.parse(await agentChat.invokeMethodAsync('ReportEditSave', mine.info.line, mine.info.report, mine.info.version, JSON.stringify(editList())));
        } catch {
            r = { ok: false, message: 'Your changes could not be saved. Please try again.' };
        }
        if (ed !== mine) return;
        if (r && r.ok) { close(); return; }
        doneBtn.disabled = false;
        cancelBtn.disabled = false;
        pill.hidden = true;
        msgLine.textContent = (r && r.message) || 'Your changes could not be saved. Please try again.';
    });

    document.addEventListener('click', (e) => {
        const b = e.target.closest && e.target.closest('.aipal-rpt .aipal-rpt-edit');
        if (!b) return;
        open(b.closest('.aipal-rpt'));
    });
})();

export function clearTextarea(elementId) {
    let textarea = null;
    
    // First try by ID
    const element = document.getElementById(elementId);
    if (element) {
        if (element.tagName === 'TEXTAREA') {
            textarea = element;
        } else {
            textarea = element.querySelector('textarea');
            if (!textarea && element.shadowRoot) {
                textarea = element.shadowRoot.querySelector('textarea');
            }
        }
    }   
    if (textarea) {
        textarea.value = "";
    }
}



// ---- The agent working in the background: its tab at the bottom of the screen (26-Nov-2026) ----
// "–" in the agent chat hides the overlay (it shrinks into the tab's spot) and the page behind can be used while the agent
// works. This draws the tab (and the card it pops out into when pulled up), the "done" card at the bottom right and the
// Stopped note - all outside Blazor, so it outlives the agent chat being swapped out - and calls back the chat app
// (AgentDockState's JSInvokable methods). It puts the tab where the user left it last time (per company and user), slides
// it along the bottom edge, bulges it towards the mouse while it is pulled up and turns it into the card past a point,
// docks the card again when it is dropped on the bottom edge, and does the Windows notification and the "Leave site?"
// guard while an agent works. Styles: ../css/agent-dock.css.

const DOCK_TAB_H = 46;
const DOCK_TAB_W = 440;
const DOCK_CARD_W = 340;
const DOCK_CARD_H = 150;
const DOCK_TEAR = 72;        // px pulled up before the tab snaps free into the card
const DOCK_NEAR = 60;        // the card's bottom this close to the bottom edge: let go = dock it as a tab

const dock = {
    root: null, el: null, key: 'aipal.dock', state: null, drag: null, spring: null, busy: false,
    minimised: false, hideTimer: null, clock: null, startedAt: 0, p: null
};

function dockClamp(v, lo, hi) {
    return Math.max(lo, Math.min(hi, v));
}

function dockReducedMotion() {
    return !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);
}

function dockDotNet(name, ...args) {
    try {
        return DotNet.invokeMethodAsync('MecWise.Blazor.ChatApp', name, ...args).catch(() => null);
    } catch (e) {
        return Promise.resolve(null);
    }
}

// Whose tab this is (company|user: where it was left) and its stylesheet, once the agent chat has opened.
export function dockInit(who) {
    dock.key = 'aipal.dock.' + (who || '');
    dockCss();
}

function dockCss() {
    if (document.getElementById('aipalDockCss')) return;
    const link = document.createElement('link');
    link.id = 'aipalDockCss';
    link.rel = 'stylesheet';
    link.href = new URL('../css/agent-dock.css', import.meta.url).href;
    document.head.appendChild(link);
}

const DOCK_ICON_GRIP = '<svg width="12" height="18" viewBox="0 0 12 18" aria-hidden="true"><circle cx="3" cy="3" r="1.6" fill="currentColor"/><circle cx="9" cy="3" r="1.6" fill="currentColor"/><circle cx="3" cy="9" r="1.6" fill="currentColor"/><circle cx="9" cy="9" r="1.6" fill="currentColor"/><circle cx="3" cy="15" r="1.6" fill="currentColor"/><circle cx="9" cy="15" r="1.6" fill="currentColor"/></svg>';
const DOCK_ICON_STOP = '<svg width="11" height="11" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="3" width="18" height="18" rx="3" fill="currentColor"/></svg>';
const DOCK_ICON_CROSS = '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" aria-hidden="true"><path d="M6 6l12 12"/><path d="M18 6L6 18"/></svg>';
const DOCK_ICON_UP = '<svg class="aipal-nudge" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 19V5M6 11l6-6 6 6"/></svg>';
const DOCK_ICON_TICK = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path class="aipal-draw" d="M5 12.5l4.5 4.5L19 7.5"/></svg>';
const DOCK_FLAT = 'M0.5 46 L0.5 12 Q0.5 0 12 0 L428 0 Q439.5 0 439.5 12 L439.5 46';

const DOCK_HTML =
    '<div id="aipalDockZone" class="aipal-dock-zone" aria-hidden="true"><span class="aipal-dock-zone-text">Drop here to dock it</span></div>' +
    '<section id="aipalDock" class="aipal-dock" hidden>' +
        `<svg class="aipal-dock-shape" aria-hidden="true" preserveAspectRatio="none" viewBox="0 0 440 46"><path class="aipal-dock-fill" d="${DOCK_FLAT} Z"/><path class="aipal-dock-edge" d="${DOCK_FLAT}"/></svg>` +
        `<span class="aipal-dock-hint" aria-hidden="true">${DOCK_ICON_UP}<span class="aipal-dock-hint-text">Pull it up to pop out the card</span></span>` +
        '<div class="aipal-dock-row">' +
            `<button type="button" class="aipal-dock-grip" data-grip="1" aria-label="Move. The left and right arrows slide it; the up arrow pops out the card" title="Drag along the bottom, or pull up to pop out the card">${DOCK_ICON_GRIP}</button>` +
            '<span class="aipal-spin aipal-when-working" aria-hidden="true"></span>' +
            '<span class="aipal-needs aipal-when-waiting" aria-hidden="true"></span>' +
            '<b class="aipal-dock-name"></b>' +
            '<span class="aipal-shimmer aipal-dock-phrase aipal-when-working"></span>' +
            '<span class="aipal-dock-wait aipal-when-waiting">Waiting for your answer</span>' +
            '<span class="aipal-dock-time aipal-when-working"></span>' +
            `<button type="button" class="aipal-dock-stop aipal-when-working" aria-label="Stop" title="Stop" data-act="stop">${DOCK_ICON_STOP}</button>` +
            '<button type="button" class="aipal-btn aipal-btn-primary aipal-dock-open" data-act="open">Open</button>' +
        '</div>' +
        '<div class="aipal-dock-body">' +
            '<div class="aipal-dock-head">' +
                `<button type="button" class="aipal-dock-grip" data-grip="1" aria-label="Move. The arrow keys move it; the down arrow at the bottom edge docks it as a tab" title="Drag to move it, or drag it down to the bottom edge to dock it as a tab">${DOCK_ICON_GRIP}</button>` +
                '<span class="aipal-spin aipal-spin-lg aipal-when-working" aria-hidden="true"></span>' +
                '<span class="aipal-needs-ring aipal-when-waiting" aria-hidden="true"><span class="aipal-needs"></span></span>' +
                '<span class="aipal-dock-title"><b class="aipal-dock-name"></b><span class="aipal-dock-sub"></span></span>' +
                '<span class="aipal-dock-time aipal-when-working"></span>' +
            '</div>' +
            '<div class="aipal-shimmer aipal-dock-cardphrase aipal-when-working"></div>' +
            '<p class="aipal-dock-question aipal-when-waiting"></p>' +
            '<div class="aipal-dock-actions">' +
                '<button type="button" class="aipal-btn aipal-btn-primary aipal-btn-grow aipal-dock-open" data-act="open">Open chat</button>' +
                `<button type="button" class="aipal-btn aipal-btn-plain aipal-when-working" data-act="stop">${DOCK_ICON_STOP} Stop</button>` +
            '</div>' +
        '</div>' +
    '</section>' +
    '<section id="aipalDone" class="aipal-done" role="status" aria-live="polite" hidden>' +
        '<div class="aipal-done-head">' +
            '<span class="aipal-needs-ring aipal-needs-ring-lg aipal-when-needs" aria-hidden="true"><span class="aipal-needs"></span></span>' +
            `<span class="aipal-done-tick aipal-when-done" aria-hidden="true">${DOCK_ICON_TICK}</span>` +
            '<span class="aipal-done-title"></span>' +
            `<button type="button" class="aipal-done-x" aria-label="Dismiss" data-act="dismiss">${DOCK_ICON_CROSS}</button>` +
        '</div>' +
        '<p class="aipal-done-main"></p>' +
        '<p class="aipal-done-sub"></p>' +
        '<div class="aipal-done-actions">' +
            '<button type="button" class="aipal-btn aipal-btn-primary" data-act="act"></button>' +
            '<span class="aipal-done-took"></span>' +
        '</div>' +
    '</section>' +
    '<div id="aipalFlash" class="aipal-done aipal-flash" role="status" hidden></div>';

function dockEnsure() {
    if (dock.root && document.body.contains(dock.root)) return dock.root;
    dockCss();
    const root = document.createElement('div');
    root.id = 'aipalDockRoot';
    root.innerHTML = DOCK_HTML;
    document.body.appendChild(root);
    root.addEventListener('click', dockClick);
    dock.root = root;
    return root;
}

async function dockClick(e) {
    const b = e.target && e.target.closest ? e.target.closest('[data-act]') : null;
    if (!b || !dock.root || !dock.root.contains(b)) return;
    const act = b.getAttribute('data-act');
    if (act === 'stop') {
        dockDotNet('AgentDockStop');
    } else if (act === 'open' || act === 'act') {
        const how = await dockDotNet(act === 'open' ? 'AgentDockOpen' : 'AgentDockAct');
        if (how === 'restore') dockUnhide(true, true, b);
    } else if (act === 'dismiss') {
        dockDotNet('AgentDockDismiss');
    }
}

function dockSetText(root, selector, text) {
    root.querySelectorAll(selector).forEach((n) => { n.textContent = text; });
}

function dockClock(seconds) {
    const s = Math.max(0, Math.floor(seconds));
    return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0');
}

function dockTick() {
    if (!dock.el || dock.el.hidden) return;
    dockSetText(dock.el, '.aipal-dock-time', dockClock((Date.now() - dock.startedAt) / 1000));
}

// What AgentDockState says to show: { show: 'tab' | 'card' | 'stopped' | 'none', state, name, phrase, elapsedMs, line,
// question, form, seconds }.
export function dockRender(p) {
    p = p || { show: 'none' };
    dock.p = p;
    if (p.show === 'none' && !dock.root) return;
    const root = dockEnsure();
    const tab = root.querySelector('#aipalDock');
    const done = root.querySelector('#aipalDone');
    const flash = root.querySelector('#aipalFlash');
    const name = p.name || 'The agent';

    // the tab: working, or waiting for an answer (a "needs you" card closed with its X)
    if (p.show === 'tab') {
        const waiting = p.state !== 'Working';
        tab.classList.toggle('is-waiting', waiting);
        tab.setAttribute('aria-label', waiting ? name + ' is waiting for your answer' : name + ' is working in the background');
        dockSetText(tab, '.aipal-dock-name', name);
        dockSetText(tab, '.aipal-dock-phrase', p.phrase || 'Working on it…');
        dockSetText(tab, '.aipal-dock-cardphrase', p.phrase || 'Working on it…');
        dockSetText(tab, '.aipal-dock-sub', waiting ? 'Needs your answer' : 'Working in the background');
        dockSetText(tab, '.aipal-dock-question', waiting ? (p.form ? 'Your form is ready to check.' : '“' + (p.question || '') + '”') : '');
        const opens = tab.querySelectorAll('.aipal-dock-open');
        opens.forEach((b, i) => {
            b.textContent = waiting ? (p.form ? 'Open the form' : 'Answer') : (i === 0 ? 'Open' : 'Open chat');
            b.setAttribute('data-act', waiting ? 'act' : 'open');
        });
        dock.startedAt = Date.now() - (p.elapsedMs || 0);
        if (tab.hidden) {
            tab.hidden = false;
            tab.classList.remove('is-settle', 'is-dragging');
            dockAttach(tab);
        } else {
            dockRefresh();
        }
        dockTick();
        if (!waiting && !dock.clock) dock.clock = setInterval(dockTick, 1000);
        if (waiting && dock.clock) {
            clearInterval(dock.clock);
            dock.clock = null;
        }
    } else if (!tab.hidden) {
        tab.hidden = true;
        dockDetach();
        if (dock.clock) {
            clearInterval(dock.clock);
            dock.clock = null;
        }
    }

    // the "done" card, bottom right: finished, or needs an answer (or has a form ready)
    if (p.show === 'card') {
        const needs = p.state === 'NeedsYou';
        done.classList.toggle('is-needs', needs);
        done.setAttribute('aria-label', name + (needs ? ' needs you' : ' finished'));
        dockSetText(done, '.aipal-done-title', name + (needs ? ' needs you' : ' finished'));
        const main = needs ? (p.form ? 'Your form is ready to check.' : '“' + (p.question || '') + '”') : (p.line || '');
        dockSetText(done, '.aipal-done-main', main);
        const sub = done.querySelector('.aipal-done-sub');
        sub.textContent = needs && p.line ? p.line : '';
        sub.hidden = !sub.textContent;
        const act = done.querySelector('[data-act="act"]');
        act.textContent = p.form ? 'Open the form' : (needs ? 'Answer' : 'Open chat');
        const x = done.querySelector('.aipal-done-x');
        x.title = needs ? 'Close (a reminder stays at the bottom)' : 'Dismiss (the answer stays in the chat)';
        dockSetText(done, '.aipal-done-took', 'took ' + dockClock(p.seconds || 0));
        if (done.hidden) {
            done.hidden = false;
            done.classList.remove('is-pop');
            void done.offsetWidth;          // replays the pop and the tick drawing itself
            done.classList.add('is-pop');
        }
        dockPlaceCard(done);
    } else {
        done.hidden = true;
    }

    // stopped from the tab or a card
    if (p.show === 'stopped') {
        flash.textContent = 'Stopped. ' + name + ' won’t answer that request.';
        flash.hidden = false;
        dockPlaceCard(flash);
    } else {
        flash.hidden = true;
    }
}

function dockLoad() {
    let s = null;
    try {
        s = JSON.parse(localStorage.getItem(dock.key) || 'null');
    } catch (e) {
        s = null;
    }
    s = s || {};
    return {
        mode: s.mode === 'card' ? 'card' : 'tab',
        x: typeof s.x === 'number' ? s.x : null,
        cx: typeof s.cx === 'number' ? s.cx : null,
        cy: typeof s.cy === 'number' ? s.cy : null
    };
}

function dockStore() {
    if (!dock.state) return;
    try {
        localStorage.setItem(dock.key, JSON.stringify(dock.state));
    } catch (e) {
        // not remembered: it comes back at the default spot
    }
}

// The room the tab has: the window, less the round AI button's corner, and less AI Pal's own chat when it is open beside it.
function dockRoom() {
    const W = document.documentElement.clientWidth;
    const H = document.documentElement.clientHeight;
    let right = W - 100;
    const pop = document.getElementById('chatPopup');
    if (pop && pop.classList.contains('chat-popup-open') && !pop.classList.contains('chat-popup-center')) {
        const r = pop.getBoundingClientRect();
        if (r.width > 0 && r.left > 0) right = Math.min(right, r.left - 16);
    }
    return { W, H, right, tabW: Math.min(DOCK_TAB_W, W - 130), cardW: Math.min(DOCK_CARD_W, W - 16) };
}

function dockTabX(room) {
    const s = dock.state;
    const max = Math.max(8, room.right - room.tabW);
    return s.x == null ? Math.max(8, room.right - room.tabW - 10) : dockClamp(s.x, 8, max);
}

function dockCardPos(room, height) {
    const s = dock.state;
    const h = height || DOCK_CARD_H;
    const x = s.cx == null ? room.W - room.cardW - 24 : s.cx;
    const y = s.cy == null ? room.H - 260 : s.cy;
    return {
        x: dockClamp(x, 8, Math.max(8, room.W - room.cardW - 8)),
        y: dockClamp(y, 8, Math.max(8, room.H - h - 8))
    };
}

// Puts the tab (or the card) where the remembered state says.
function dockPlace() {
    const el = dock.el;
    if (!el || !dock.state) return;
    const room = dockRoom();
    if (dock.state.mode === 'card') {
        el.classList.add('is-card');
        const p = dockCardPos(room, el.getBoundingClientRect().height);
        el.style.left = p.x + 'px';
        el.style.top = p.y + 'px';
        el.style.right = 'auto';
        el.style.bottom = 'auto';
    } else {
        el.classList.remove('is-card');
        el.style.left = dockTabX(room) + 'px';
        el.style.top = 'auto';
        el.style.right = 'auto';
        el.style.bottom = '0px';
    }
}

// The tab's outline, with a soft bump h px high (a small dip while it settles: h < 0) whose peak is at ax and whose base is
// centred at bx - halfway between where it was grabbed and the mouse, so it leans towards the mouse.
function dockShape(h, ax, bx) {
    const el = dock.el;
    if (!el) return;
    const svg = el.querySelector('.aipal-dock-shape');
    if (!svg) return;
    const fill = svg.querySelector('.aipal-dock-fill');
    const edge = svg.querySelector('.aipal-dock-edge');
    const tw = Math.round(el.getBoundingClientRect().width) || DOCK_TAB_W;
    h = h || 0;
    const top = Math.max(0, h);
    const H = DOCK_TAB_H + top;
    const B = top;
    const r = 12;
    const a0 = ax == null ? tw / 2 : ax;
    const b0 = bx == null ? a0 : bx;
    const wb = Math.min(tw - 2 * r - 4, Math.round(200 + Math.abs(a0 - b0)));
    const bc = dockClamp(b0, r + 2 + wb / 2, tw - r - 2 - wb / 2);
    const L = Math.round(bc - wb / 2);
    const R = Math.round(bc + wb / 2);
    const a = Math.round(dockClamp(a0, L + 16, R - 16));
    const pk = B - h;
    const bump = h
        ? ` L${L} ${B} C${Math.round(L + (a - L) * 0.5)} ${B} ${Math.round(a - (a - L) * 0.35)} ${pk} ${a} ${pk}` +
          ` C${Math.round(a + (R - a) * 0.35)} ${pk} ${Math.round(R - (R - a) * 0.5)} ${B} ${R} ${B}`
        : '';
    const outline = `M0.5 ${H} L0.5 ${B + r} Q0.5 ${B} ${r} ${B}${bump} L${tw - r} ${B} Q${tw - 0.5} ${B} ${tw - 0.5} ${B + r} L${tw - 0.5} ${H}`;
    svg.setAttribute('viewBox', `0 0 ${tw} ${H}`);
    svg.style.height = H + 'px';
    if (fill) fill.setAttribute('d', outline + ' Z');
    if (edge) edge.setAttribute('d', outline);
    const hint = el.querySelector('.aipal-dock-hint');
    if (hint) {
        hint.style.left = a + 'px';
        hint.style.bottom = (DOCK_TAB_H + top + 8) + 'px';
    }
}

// The dashed strip along the bottom while the card is dragged; "near" = letting go now docks it.
function dockZone(on, near) {
    const z = document.getElementById('aipalDockZone');
    if (!z) return;
    z.classList.toggle('is-on', !!on);
    z.classList.toggle('is-near', !!(on && near));
    const t = z.querySelector('.aipal-dock-zone-text');
    if (t) t.textContent = near ? 'Let go to dock it' : 'Drop here to dock it';
}

function dockAttach(el) {
    dockDetach();
    if (!el) return;
    dock.el = el;
    dock.state = dockLoad();
    dockPlace();
    dockShape(0);
    el.addEventListener('pointerdown', dockDown);
    el.addEventListener('pointermove', dockMove);
    el.addEventListener('pointerup', dockUp);
    el.addEventListener('pointercancel', dockUp);
    el.addEventListener('keydown', dockKey);
    window.addEventListener('resize', dockRefresh);
}

function dockDetach() {
    const el = dock.el;
    dockStopSpring();
    dockZone(false);
    if (el) {
        el.removeEventListener('pointerdown', dockDown);
        el.removeEventListener('pointermove', dockMove);
        el.removeEventListener('pointerup', dockUp);
        el.removeEventListener('pointercancel', dockUp);
        el.removeEventListener('keydown', dockKey);
    }
    window.removeEventListener('resize', dockRefresh);
    dock.el = null;
    dock.drag = null;
}

// After a change, or when AI Pal's own chat opened beside it: back inside its room.
function dockRefresh() {
    if (!dock.el || dock.drag || dock.spring) return;
    dockPlace();
    if (!dock.el.classList.contains('is-card')) dockShape(0);
}

function dockDown(e) {
    if (e.button !== undefined && e.button !== 0) return;
    const t = e.target;
    if (t && t.closest && (t.closest('[data-nodrag]') || (t.closest('button') && !t.closest('[data-grip]')))) return;
    const el = dock.el;
    if (!el) return;
    dockStopSpring();
    const r = el.getBoundingClientRect();
    const card = el.classList.contains('is-card');
    dock.drag = {
        id: e.pointerId, sx: e.clientX, sy: e.clientY, offX: e.clientX - r.left, offY: e.clientY - r.top, left: r.left,
        torn: card, mode: card ? 'card' : null, moved: false, pull: 0, ax: null, bx: null, near: false
    };
    try {
        el.setPointerCapture(e.pointerId);
    } catch (err) {
        // still works while the pointer stays over it
    }
    e.preventDefault();
}

function dockMove(e) {
    const d = dock.drag;
    const el = dock.el;
    if (!d || !el) return;
    const dx = e.clientX - d.sx;
    const dy = e.clientY - d.sy;
    if (!d.moved) {
        if (Math.abs(dx) < 4 && Math.abs(dy) < 4) return;
        d.moved = true;
        el.classList.add('is-dragging');
        el.classList.remove('is-settle');
    }
    const room = dockRoom();
    if (!d.torn) {
        // The first few px decide: sideways = slide the tab along the bottom; upwards = pull it (the tab stays put). It leans
        // towards pulling: a start that wobbles a little sideways but goes up is a pull, and a slide that turns upwards becomes one.
        if (!d.mode) {
            if (Math.abs(dx) < 8 && Math.abs(dy) < 8) return;
            d.mode = -dy >= Math.abs(dx) * 0.6 ? 'pull' : 'slide';
        }
        if (d.mode === 'slide' && -dy > 24) {
            d.mode = 'pull';
            d.left = el.getBoundingClientRect().left;
        }
        if (d.mode === 'slide') {
            const x = dockClamp(e.clientX - d.offX, 8, Math.max(8, room.right - room.tabW));
            el.style.left = x + 'px';
            dock.state.x = x;
            return;
        }
        const up = Math.max(0, -dy);
        if (up <= DOCK_TEAR) {
            // pulling: a soft bump (at most ~16 px) with its peak at the mouse, rising with how far up it is pulled
            const mx = dockClamp(e.clientX - d.left, 0, el.getBoundingClientRect().width);
            d.pull = Math.round(16 * (1 - Math.exp(-up / 45)));
            d.ax = Math.round(mx);
            d.bx = Math.round((d.offX + mx) / 2);
            dockShape(d.pull, d.ax, d.bx);
            const hint = el.querySelector('.aipal-dock-hint-text');
            if (hint) hint.textContent = up > 30 ? 'Keep pulling…' : 'Pull it up to pop out the card';
            return;
        }
        // pulled far enough: it snaps free and becomes the card, under the mouse
        d.torn = true;
        d.pull = 0;
        d.offX = room.cardW / 2;
        d.offY = 20;
        dockShape(0);
        el.classList.remove('is-settle');
        el.classList.add('is-card');
        dock.state.mode = 'card';
    }
    const ch = el.getBoundingClientRect().height || DOCK_CARD_H;
    const x = dockClamp(e.clientX - d.offX, 8, Math.max(8, room.W - room.cardW - 8));
    const y = dockClamp(e.clientY - d.offY, 8, Math.max(8, room.H - ch - 8));
    el.style.left = x + 'px';
    el.style.top = y + 'px';
    el.style.right = 'auto';
    el.style.bottom = 'auto';
    dock.state.cx = x;
    dock.state.cy = y;
    d.near = room.H - (y + ch) < DOCK_NEAR;
    dockZone(true, d.near);
}

function dockUp(e) {
    const d = dock.drag;
    const el = dock.el;
    dock.drag = null;
    if (!d || !el) return;
    try {
        el.releasePointerCapture(d.id);
    } catch (err) {
        // already released
    }
    el.classList.remove('is-dragging');
    dockZone(false);
    if (!d.moved) return;
    if (dock.state.mode === 'card' && d.near) {
        // dropped on the bottom edge: back to a tab, under where the card was; it settles quickly (grab it again at once)
        const room = dockRoom();
        const r = el.getBoundingClientRect();
        dock.state.mode = 'tab';
        dock.state.x = dockClamp(Math.round(r.left + r.width / 2 - room.tabW / 2), 8, Math.max(8, room.right - room.tabW));
        el.classList.add('is-settle');
        dockPlace();
        dockShape(0);
        dockStore();
        return;
    }
    if (dock.state.mode === 'tab' && d.pull) {
        dockSpringBack(d.pull, d.ax, d.bx);    // let go before it snapped free: the bump settles back
    }
    dockStore();
}

// A damped wobble back to flat: a little below the edge, up a touch, then still (about 0.35 s)
function dockSpringBack(from, ax, bx) {
    dockStopSpring();
    if (!from || dockReducedMotion()) {
        dockShape(0);
        return;
    }
    const t0 = performance.now();
    const step = (now) => {
        const t = (now - t0) / 1000;
        const v = Math.max(-from * 0.4, from * Math.exp(-t * 10) * Math.cos(t * 22));
        if (t > 0.6 || (t > 0.1 && Math.abs(v) < 0.5)) {
            dock.spring = null;
            dockShape(0);
            return;
        }
        dockShape(Math.round(v * 10) / 10, ax, bx);
        dock.spring = requestAnimationFrame(step);
    };
    dock.spring = requestAnimationFrame(step);
}

function dockStopSpring() {
    if (dock.spring) {
        cancelAnimationFrame(dock.spring);
        dock.spring = null;
    }
}

// The grip, by keyboard: the tab slides with left / right and pops out with up; the card moves with the arrows and docks
// when moved down onto the bottom edge.
function dockKey(e) {
    if (!e.target || !e.target.closest || !e.target.closest('[data-grip]')) return;
    const el = dock.el;
    if (!el || !dock.state) return;
    const room = dockRoom();
    const step = 40;
    if (dock.state.mode === 'tab') {
        const cur = dockTabX(room);
        if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
            dock.state.x = dockClamp(cur + (e.key === 'ArrowLeft' ? -step : step), 8, Math.max(8, room.right - room.tabW));
        } else if (e.key === 'ArrowUp') {
            dock.state.mode = 'card';
            dock.state.cx = dockClamp(Math.round(cur + (room.tabW - room.cardW) / 2), 8, Math.max(8, room.W - room.cardW - 8));
            dock.state.cy = Math.max(8, room.H - 260);
            el.classList.remove('is-settle');
        } else {
            return;
        }
    } else {
        const p = dockCardPos(room, el.getBoundingClientRect().height);
        let x = p.x;
        let y = p.y;
        if (e.key === 'ArrowLeft') x -= step;
        else if (e.key === 'ArrowRight') x += step;
        else if (e.key === 'ArrowUp') y -= step;
        else if (e.key === 'ArrowDown') y += step;
        else return;
        if (e.key === 'ArrowDown' && room.H - (y + DOCK_CARD_H) < DOCK_NEAR) {
            dock.state.mode = 'tab';
            dock.state.x = dockClamp(Math.round(x + room.cardW / 2 - room.tabW / 2), 8, Math.max(8, room.right - room.tabW));
            el.classList.add('is-settle');
        } else {
            dock.state.cx = x;
            dock.state.cy = y;
        }
    }
    e.preventDefault();
    dockPlace();
    if (dock.state.mode === 'tab') dockShape(0);
    dockStore();
    // the grip that had the keyboard may be hidden now (tab <-> card): hand it to the one on screen
    const grip = Array.from(el.querySelectorAll('[data-grip]')).find((g) => g.offsetParent !== null);
    if (grip && document.activeElement !== grip) grip.focus();
}

// Where the tab (or the card) will appear: the agent chat shrinks into this point.
function dockTargetPoint() {
    const room = dockRoom();
    if (!dock.state) dock.state = dockLoad();
    if (dock.state.mode === 'card') {
        const p = dockCardPos(room);
        return { x: p.x + room.cardW / 2, y: p.y + DOCK_CARD_H / 2 };
    }
    return { x: dockTabX(room) + room.tabW / 2, y: room.H - DOCK_TAB_H / 2 };
}

// Our own animations on the overlay (not its CSS transitions)
function dockPopupAnimations(pop) {
    return pop.getAnimations ? pop.getAnimations().filter((a) =>
        !(window.CSSTransition && a instanceof window.CSSTransition) && !(window.CSSAnimation && a instanceof window.CSSAnimation)) : [];
}

// The overlay shrinks into the tab's spot and fades (0.3 s); it is hidden just before the end (dockMinimise).
function dockShrinkPopup(pop) {
    if (!pop || !pop.animate || dockReducedMotion()) return;
    const r = pop.getBoundingClientRect();
    if (!r.width || !r.height) return;
    const t = dockTargetPoint();
    const dx = Math.round(t.x - (r.left + r.width / 2));
    const dy = Math.round(t.y - (r.top + r.height / 2));
    dockPopupAnimations(pop).forEach((a) => a.cancel());
    pop.animate([{ transform: 'translate(0px, 0px) scale(1)' }, { transform: `translate(${dx}px, ${dy}px) scale(0.1)` }],
        { duration: 300, easing: 'cubic-bezier(0.4, 0, 0.2, 1)', composite: 'add' });
    pop.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 300, easing: 'ease-in' });
}

// Coming back: the overlay grows out of the button that opened it. Started a moment before it shows again (the delay is
// filled with the small start), so it never flashes up at full size first.
function dockGrowPopup(pop, fromEl) {
    if (!pop || !pop.animate) return;
    dockPopupAnimations(pop).forEach((a) => a.cancel());
    if (dockReducedMotion()) return;
    const r = pop.getBoundingClientRect();
    if (!r.width || !r.height) return;
    const f = fromEl && fromEl.getBoundingClientRect ? fromEl.getBoundingClientRect() : null;
    const fx = f ? f.left + f.width / 2 : r.left + r.width / 2;
    const fy = f ? f.top + f.height / 2 : document.documentElement.clientHeight;
    const dx = Math.round(fx - (r.left + r.width / 2));
    const dy = Math.round(fy - (r.top + r.height / 2));
    pop.animate([{ transform: `translate(${dx}px, ${dy}px) scale(0.1)` }, { transform: 'translate(0px, 0px) scale(1)' }],
        { duration: 340, delay: 40, easing: 'cubic-bezier(0.2, 0.8, 0.2, 1)', fill: 'backwards', composite: 'add' });
    pop.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 220, delay: 40, easing: 'ease-out', fill: 'backwards' });
}

// "–": the overlay shrinks into its tab's spot and is hidden - it stays "open" for the app (a screen waiting for the chat to
// close keeps waiting) - the dark cover fades and the round AI button is back, so the page behind can be used.
export function dockMinimise() {
    dockCss();
    const pop = document.getElementById('chatPopup');
    dock.minimised = true;
    dockShrinkPopup(pop);
    clearTimeout(dock.hideTimer);
    dock.hideTimer = setTimeout(() => {
        if (pop && dock.minimised) {
            pop.style.visibility = 'hidden';
            pop.style.pointerEvents = 'none';
        }
    }, dockReducedMotion() ? 0 : 280);
    document.querySelectorAll('.chat-popup-backdrop').forEach((b) => {
        b.style.transition = 'opacity 0.3s ease';
        b.style.opacity = '0';
        b.style.pointerEvents = 'none';
    });
    const btn = document.getElementById('btnOpenChat');
    if (btn) btn.style.display = 'block';
}

// Back: from the tab or a card (animated, grows out of that button), or because the chat was opened or closed from
// elsewhere. popupOpen: whether the overlay is still open (then the round AI button hides again, as it does while open).
export function dockUnhide(animate, popupOpen, fromEl) {
    clearTimeout(dock.hideTimer);
    dock.minimised = false;
    const pop = document.getElementById('chatPopup');
    if (pop) {
        if (animate) dockGrowPopup(pop, fromEl);
        else dockPopupAnimations(pop).forEach((a) => a.cancel());
        pop.style.visibility = '';
        pop.style.pointerEvents = '';
    }
    document.querySelectorAll('.chat-popup-backdrop').forEach((b) => {
        b.style.opacity = '';
        b.style.pointerEvents = '';
    });
    const btn = document.getElementById('btnOpenChat');
    if (btn) btn.style.display = popupOpen ? 'none' : 'block';
}

// "–" right beside the overlay's × while the agent works, and the × saying what it does then.
export function placeMinimiseButton(show) {
    const close = document.getElementById('btnCloseChat');
    if (!show) {
        if (close && close.dataset.aipalMinTitle !== undefined) {
            const was = close.dataset.aipalMinTitle;
            if (was) close.setAttribute('title', was);
            else close.removeAttribute('title');
            delete close.dataset.aipalMinTitle;
        }
        return;
    }
    dockCss();
    const box = document.getElementById('agentMinimiseBox');
    const pop = document.getElementById('chatPopup');
    if (box && close && pop) {
        const c = close.getBoundingClientRect();
        const p = pop.getBoundingClientRect();
        const cs = getComputedStyle(pop);
        box.style.top = Math.round(c.top - p.top - (parseFloat(cs.borderTopWidth) || 0)) + 'px';
        box.style.right = Math.round(p.right - (parseFloat(cs.borderRightWidth) || 0) - c.left + 6) + 'px';
    }
    if (close && close.dataset.aipalMinTitle === undefined) {
        close.dataset.aipalMinTitle = close.getAttribute('title') || '';
        close.setAttribute('title', 'Close and stop the agent');
    }
}

// The done card (and the Stopped note) sit bottom right, above the round AI button - left of AI Pal's own chat when that
// is open there.
function dockPlaceCard(el) {
    if (!el || !el.style) return;
    const room = dockRoom();
    el.style.right = (room.right < room.W - 100 ? Math.max(20, room.W - room.right) : 20) + 'px';
}

// The first time the chat is minimised, the browser asks whether MecWise may show notifications (Windows ones).
export function dockAskPermission() {
    try {
        if ('Notification' in window && window.isSecureContext && Notification.permission === 'default') {
            Notification.requestPermission().catch(() => { });
        }
    } catch (e) {
        // not offered by this browser: MecWise's own card still says it
    }
}

// The agent finished: a Windows notification - only when MecWise is not in front (another tab or app); MecWise's own card
// says it otherwise. A click brings the browser back and opens the chat (or the form it prepared).
export function dockNotify(title, body) {
    try {
        if (!('Notification' in window) || Notification.permission !== 'granted') return false;
        if (document.visibilityState === 'visible' && document.hasFocus()) return false;
        const n = new Notification(title, {
            body: body || '',
            icon: new URL('images/appIcon.png', document.baseURI).href,
            tag: 'aipal-agent'
        });
        n.onclick = async () => {
            window.focus();
            n.close();
            const how = await dockDotNet('AgentDockAct');
            if (how === 'restore') dockUnhide(true, true, null);
        };
        return true;
    } catch (e) {
        return false;
    }
}

// While an agent works, a refresh or closing the tab would lose its answer: the browser asks "Leave site?" first.
function dockBeforeUnload(e) {
    if (!dock.busy) return undefined;
    e.preventDefault();
    e.returnValue = '';
    return '';
}

export function dockBusy(on) {
    dock.busy = !!on;
    window.removeEventListener('beforeunload', dockBeforeUnload);
    if (dock.busy) window.addEventListener('beforeunload', dockBeforeUnload);
}

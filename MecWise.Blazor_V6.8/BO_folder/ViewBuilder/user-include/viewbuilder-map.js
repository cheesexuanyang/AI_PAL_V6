/*
  viewbuilder-map.js - the View Builder's map (4 Dec 2026)

  Draws a view's plan as tables on a map: one card per table (drag it by its header), a line per join with its type
  (LEFT / INNER, click to switch) and the columns it matches on, tick boxes for the columns, a bar asking for the reason
  when a sensitive column is ticked, and four tabs:
    Columns  the prototype's table - tick to drop, Column, Caption (edit in place), From - plus a Total per column
    Filters  the rules that narrow the rows (add, drop)
    SQL      the checked SQL        Preview  the first rows and the count
  Every change is sent to api.build(plan); the program (not this file, not the AI) writes and checks the SQL.

  ViewBuilderMap.create(rootElement, api, options) -> { getPlan(), setPlan(plan), offerPlan(plan, done), toast(text, undo), onChange(fn), rebuild(), destroy() }
    offerPlan: a draft from AI Pal goes on the map straight away (4 Dec 2026, the user's ask: no "Replace the map?" question first). It is
               a new draft on top of the others; a short message over the map says what happened, with Undo.
    options: height (the smallest the row gets, 620), fill (the row reaches down to the bottom of the window; fit() measures
             again), notice, onAskAi, chatWidth, sideWidth.
    api.search(words)        -> Promise<[{ name, type, caption, rows, purpose, grain, scope, stale, age, kind, secure, history }]>
    api.describe(name)       -> Promise<{ ok, name, type, caption, rows, columns:[{ name, caption, type, key, sens, reason }], purpose, scope, stale, age }>
    api.joins([names])       -> Promise<[{ a, b, options:[{ colA, colB, source, evidence, pairs?, doc? }], bridges:[...] }]>  (9 Dec 2026: a
                                document number is ONE option, pairs = all its parts; build answers joins:[{ table, from, company, pairs, added }])
    api.build(plan)          -> Promise<{ ok, errors, warnings, sensitive, sql, grouped, groups, columns, preview:{ ok, error, rows, distinct, ms, first, columnNames, columnTypes, sample, rowsIfLeft } }>
    api.fromSql(sql, plan)   -> Promise<{ ok, plan, warnings } | { ok:false, errors }>  (optional: the SQL tab's Edit SQL -> Check and use)
    api.neighbours([names])  -> Promise<[{ name, caption, purpose, rows, via, viaCol, col, source }]>  (optional: "+ Add table" shows what
                                joins to the tables on the map before anything is typed; an empty map gets good places to start)
    api.publish()            -> Promise<{ ok, viewName, queryId, menu } | { ok:false, errors }>  (optional, 7 Dec 2026: the purple Publish
                                beside Undo, then Yes - the screen saves the design and the server makes the view and the Adhoc query)
    api.openAdhoc(queryId)   -> (optional) opens the published view's query in Adhoc Query
    api.updateBoxes(plan)    -> Promise<{ ok, boxes, plan } | { ok:false, errors }>  (optional, 8 Dec 2026: "Update boxes" on a live design)
    api.unpublish()          -> Promise<{ ok, viewName, removed } | { ok:false, errors }>  (optional, 8 Dec 2026: "Unpublish" beside "Open in
                                Adhoc Query", then Yes - the server removes the query and the view; the design is a draft again)
  FILTER BOXES (8 Dec 2026, the user's OK and lite prototype FZBSSmRxHoahC5dLLVjDcq): the Columns tab's "Filter box" tick puts a box for the
  column at the top of the published query in Adhoc Query - a date gets From and To, any other column a pick list of its values; never a
  total; at most 8 places (Adhoc Query's). A draft's ticks are part of the design (a draft each, Undo) and go in when it is published. On a
  live design only the ticks can change: they wait on the screen until "Update boxes" -> "Yes, update" (the server changes the query's
  boxes, not the view), and the design's saved plan keeps what Adhoc Query has.
  PUBLISH (7 Dec 2026, the prototype's): Publish asks first (the view's name AV_..., where it goes, its sensitive columns: Yes, publish /
  No). Once published the design is LIVE: the header shows the view's name and "Open in Adhoc Query", and the design no longer changes
  on the map (as in the prototype: the cards can still be moved, the tabs read, the SQL copied; AI Pal's drafts are not put on it).
  UNPUBLISH (8 Dec 2026, the user's OK): a live design's "Unpublish" asks first, then the server removes the query and the view (not when
  something else uses the view) and the design is a draft again: the map unlocks, and Publish makes a new view and query.
  4 Dec 2026, the user's five asks: AI Pal's drafts go straight onto the map (Undo); the map is drawn in one go (no cards that fill in
  later) and fades in; "+ Add table" suggests at once and searches as the user types; "Description" (was "What the view gives") is
  filled by AI Pal until the user types their own line.
  Drafts (4 Dec): every change - by hand, by AI Pal, from the SQL tab - is a draft with a note ("Draft 3 of 3" list in the header
  strip, Undo); they last while the map is on the page; setPlan starts them again.
  The plan is the same JSON the View Builder agent hands to DraftView, plus "layout" (where each card sits).
*/
(function () {
  'use strict';

  var PURPLE = '#815496', INK = '#3B2547', TAB_INK = '#5B1F63', MUTED = '#6C757D', LINE = '#E5E8F0', AMBER_BG = '#FFF4DD', RED = '#B42318';
  var CARD_W = 272, HEAD_H = 50, ROW_H = 24, MORE_H = 26, SHOW = 8;
  var AGGS = ['', 'COUNT', 'COUNT DISTINCT', 'SUM', 'AVG', 'MIN', 'MAX'];
  var AGG_TEXT = { '': 'none', 'COUNT': 'Count', 'COUNT DISTINCT': 'Count unique', 'SUM': 'Sum', 'AVG': 'Average', 'MIN': 'Lowest', 'MAX': 'Highest' };
  var PART_TEXT = { YEAR: 'year', MONTH: 'month' };
  // calculated columns (7 Dec 2026): written by the program from a fixed menu (AI Pal picks them). The map shows each in plain words: the
  // sentence the last check sent back, else the kind below
  var CALC_TEXT = { YEARS_BETWEEN: 'years between two dates', DAYS_BETWEEN: 'days between two dates', BAND: 'bands', FLAG: '1/0 flag',
                    YEAR_MONTH: 'year and month (yyyy-MM)', SUM_WHERE: 'total of some rows', COUNT_WHERE: 'count of some rows', CODE_DESC: 'code description',
                    SUM_OF: 'sum of columns' };
  // every rule the program's builder accepts (ViewSqlBuilder.Ops)
  var OPS = ['=', '<>', '>', '<', '>=', '<=', 'LIKE', 'NOT LIKE', 'IN', 'NOT IN', 'IS NULL', 'IS NOT NULL', 'THIS YEAR', 'CURRENT PERIOD', 'LAST N DAYS', 'NEXT N DAYS'];
  var NO_VALUE = { 'IS NULL': 1, 'IS NOT NULL': 1, 'THIS YEAR': 1 };
  var TICK_SVG = '<svg width="11" height="11" viewBox="0 0 24 24" fill="none" stroke="#FFFFFF" stroke-width="3.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M5 12.5l4.5 4.5L19 7.5"></path></svg>';
  var SRC_TEXT = { FK: 'foreign key', VIEW: 'used in views', NAME: 'same key name' };
  var SPARK_SVG = '<svg width="11" height="11" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3l1.8 5.2L19 10l-5.2 1.8L12 17l-1.8-5.2L5 10l5.2-1.8z"></path></svg>';

  // the fade-in of a freshly drawn map (4 Dec 2026): the new cards rise in one after another, their join lines follow; none of it when
  // the user's system asks for less motion. One style element per page.
  function ensureAnim() {
    if (document.getElementById('vbm-anim')) return;
    var s = document.createElement('style');
    s.id = 'vbm-anim';
    s.textContent = '@keyframes vbmIn{from{opacity:0;transform:translateY(8px)}to{opacity:1;transform:none}}' +
      '@keyframes vbmFade{from{opacity:0}to{opacity:1}}@keyframes vbmLine{from{opacity:0}to{opacity:.85}}@keyframes vbmSpin{to{transform:rotate(360deg)}}' +
      '.vbm-in{animation:vbmIn .42s cubic-bezier(.2,.7,.2,1) both}.vbm-fade{animation:vbmFade .45s ease both}.vbm-line{animation:vbmLine .45s ease both}' +
      '.vbm-spin{animation:vbmSpin .9s linear infinite}' +
      // a line per field (17 Dec 2026): the dot to drag shows on the field under the pointer; the fields of a line light up
      '.vbm-row .vbm-row-dot{opacity:0;transition:opacity .12s}.vbm-row:hover .vbm-row-dot,.vbm-row .vbm-row-dot:focus-visible{opacity:1}' +
      '.vbm-row.vbm-row-lit{background:#EFE6F6 !important}' +
      '.vbm-row.vbm-row-sel{background:#E9DCF3 !important;box-shadow:inset 3px 0 0 #815496}' +
      '.vbm-row.vbm-row-glow{background:#E7F5EC !important;box-shadow:inset 3px 0 0 #2F9E5B}' +
      '.vbm-row.vbm-row-over{background:#C9EAD5 !important;box-shadow:inset 3px 0 0 #2F9E5B,inset 0 0 0 2px #2F9E5B}' +
      '.vbm-fl-hit{cursor:pointer;pointer-events:stroke}.vbm-fl-hit:focus{outline:none}' +   // a line with the focus lights up instead
      // the join's status on every line (a Venn icon): hovering one lights up all the join's lines; the keyboard ring
      '.vbm-fl-svg g.vbm-hot .vbm-fl-line{stroke-width:3px;stroke-opacity:1}' +
      '.vbm-venn:focus-visible{outline:2px solid #815496;outline-offset:1px;border-radius:4px}' +
      // a key field's name: a little heavier than the font's bold (the user: "the bold can be slightly bolder")
      '.vbm-key-name{-webkit-text-stroke:.4px currentColor}' +
      '@media (prefers-reduced-motion:reduce){.vbm-in,.vbm-fade,.vbm-line,.vbm-spin{animation:none}}';
    document.head.appendChild(s);
  }

  // ---------------------------------------------------------------- tiny DOM helper
  function h(tag, props) {
    var e = document.createElement(tag);
    if (props) Object.keys(props).forEach(function (k) {
      var v = props[k];
      if (v === undefined || v === null || v === false) return;
      if (k === 'style' && typeof v === 'object') Object.keys(v).forEach(function (s) { e.style[s] = v[s]; });
      else if (k === 'text') e.textContent = v;
      else if (k.indexOf('on') === 0 && typeof v === 'function') e.addEventListener(k.substring(2).toLowerCase(), v);
      else if (k === 'value') e.value = v;
      else if (k === 'checked') e.checked = !!v;
      else e.setAttribute(k, v === true ? '' : v);
    });
    for (var i = 2; i < arguments.length; i++) {
      var kid = arguments[i];
      if (kid === null || kid === undefined || kid === false) continue;
      if (Array.isArray(kid)) kid.forEach(function (k2) { if (k2) e.appendChild(typeof k2 === 'string' ? document.createTextNode(k2) : k2); });
      else e.appendChild(typeof kid === 'string' ? document.createTextNode(kid) : kid);
    }
    return e;
  }
  function btn(text, onClick, extra) {
    var st = { height: '30px', padding: '0 10px', border: '1px solid #D1D1D1', borderRadius: '4px', background: '#FFFFFF', color: '#242424', fontSize: '12px', cursor: 'pointer' };
    if (extra && extra.primary) { st.background = PURPLE; st.color = '#FFFFFF'; st.border = 'none'; }
    if (extra && extra.style) Object.keys(extra.style).forEach(function (k) { st[k] = extra.style[k]; });
    return h('button', { type: 'button', onClick: onClick, style: st, title: extra && extra.title, 'aria-label': extra && extra.label, disabled: extra && extra.disabled }, text);
  }
  function mono(text, extra) {
    var st = { fontFamily: "Consolas, 'Courier New', monospace", fontSize: '11.5px' };
    if (extra) Object.keys(extra).forEach(function (k) { st[k] = extra[k]; });
    return h('span', { style: st }, text);
  }
  function emptyPlan() { return { name: '', base: '', joins: [], columns: [], filters: [], sensitiveReason: '', layout: {} }; }
  function clone(o) { return JSON.parse(JSON.stringify(o)); }
  function same(a, b) { return (a || '').toUpperCase() === (b || '').toUpperCase(); }

  // ---------------------------------------------------------------- the component
  function create(root, api, options) {
    options = options || {};
    var st = {
      plan: emptyPlan(), cards: {}, expanded: {}, tab: 'columns', build: null, building: false, buildSeq: 0,
      addOpen: false, addQ: '', addResults: [], addBusy: false, addError: '', sens: null, sensText: '', joinEdit: null, joinOpts: {}, msg: '',
      newFilter: { col: '', op: '=', value: '' },
      toast: null,     // the message over the map: { text, undo } (4 Dec 2026)
      drawing: false,  // the map waits for every card before it draws them, all at once
      fresh: null,     // the tables that are new on the map: they fade in on the next drawing
      addSugg: null, addSuggKey: '', addSuggBusy: false,   // "+ Add table": what joins to the map, before anything is typed
      versions: [],    // the drafts of this visit, oldest first: { plan, note, key }; the last one is on the map
      verOpen: false,  // the drafts list is open
      sqlEdit: null,   // the SQL tab's editor: { text, msg, warn, busy }
      // filter boxes (8 Dec 2026). A live design: the ticks changed on the screen wait here (column index -> on) until "Update boxes";
      // st.plan keeps what Adhoc Query has. boxOpen: the Yes / No box; boxDone: the message after an update; boxNote: "no room"
      boxPending: {}, boxOpen: false, boxBusy: false, boxError: '', boxDone: '', boxNote: '',
      // a line per field (17 Dec 2026): lineStyle curved (the user's pick, 17 Dec) | elbow | straight; joinAt = where the join box opened (it stays there);
      // joinPair = the line clicked to open it; pairOpts = the known joins between the tables on the map ('A|B' -> api.joins answer)
      lineStyle: options.lineStyle || 'curved', joinAt: null, joinPair: null, pairOpts: {}, pairOptsKey: '', linesSig: ''
    };
    var listeners = [], timer = 0, drag = null, drawSeq = 0;
    ensureAnim();
    root.innerHTML = '';
    // The whole component: a header strip (the view's name, what it gives, its status - as in the prototype), then one row:
    // a slot for AI Pal on the left (empty and hidden until the screen docks AI Pal's window over it), the map, the tabs.
    var outer = h('div', { class: 'vbm', style: { display: 'flex', flexDirection: 'column', gap: '10px', fontFamily: 'Roboto, Segoe UI, sans-serif', color: '#242424' } });
    var head = h('div', { class: 'vbm-head', style: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '12px 14px', padding: '6px 2px 0' } });
    // no gap: the two drag handles between the parts are the 12 px gaps (8 Dec 2026)
    var shell = h('div', { style: { display: 'flex', gap: '0', alignItems: 'stretch', minHeight: (options.height || 620) + 'px' } });
    var chatSlot = h('div', { class: 'vbm-chat-slot', 'aria-hidden': 'true', style: { display: 'none', flex: '0 0 ' + (options.chatWidth || 380) + 'px', minWidth: '0', borderRadius: '8px', background: '#F8F9FA' } });
    var mapBox = h('section', { 'aria-label': 'Map of the view', style: { flex: '1 1 auto', minWidth: '0', position: 'relative', overflow: 'auto', border: '1px solid ' + LINE, borderRadius: '8px',
      background: 'linear-gradient(#EEF0F5 1px, transparent 1px) 0 0/24px 24px, linear-gradient(90deg, #EEF0F5 1px, transparent 1px) 0 0/24px 24px, #FAFBFD' } });
    // the side panel takes about a third of the width: never under 440 px (the Columns table needs it), never over 540 px
    var sideBasis = options.sideWidth ? options.sideWidth + 'px' : 'clamp(440px, 36%, 540px)';
    var side = h('section', { 'aria-label': 'Columns, SQL and preview', style: { flex: '0 0 ' + sideBasis, minWidth: '0', boxSizing: 'border-box', display: 'flex', flexDirection: 'column', border: '1px solid ' + LINE, borderRadius: '8px', background: '#FFFFFF', overflow: 'hidden' } });
    // ---- drag handles (8 Dec 2026, the user's ask): one between AI Pal and the map (only while AI Pal sits beside it), one between the
    // map and the tabs. Drag (or arrow keys) to change the widths; double-click for the usual widths. The map never gets narrower than
    // MAP_MIN; the widths are kept in this browser for the next design.
    var CHAT_MIN = 300, CHAT_MAX = 720, SIDE_MIN = 380, MAP_MIN = 360, GRIP = 12, WIDTHS_KEY = 'vbm.widths.v1';
    var widths = (function () { try { var w = JSON.parse(localStorage.getItem(WIDTHS_KEY) || '{}'); return { chat: Number(w.chat) || 0, side: Number(w.side) || 0 }; } catch (e) { return { chat: 0, side: 0 }; } })();
    function saveWidths() { try { localStorage.setItem(WIDTHS_KEY, JSON.stringify(widths)); } catch (e) { } }
    function grip(which, label) {
      var bar = h('span', { 'aria-hidden': 'true', style: { width: '4px', height: '40px', borderRadius: '2px', background: '#D8CCE0', transition: 'background 0.12s' } });
      var g = h('div', { role: 'separator', 'aria-orientation': 'vertical', 'aria-label': label, tabindex: '0', class: 'vbm-resize vbm-resize-' + which, 'data-vbm-ok': '1',
        title: label + ' (drag, or use the arrow keys; double-click for the usual width)',
        style: { flex: '0 0 ' + GRIP + 'px', display: 'flex', alignItems: 'center', justifyContent: 'center', cursor: 'col-resize', touchAction: 'none', userSelect: 'none', outline: 'none' } }, bar);
      var lit = function (on) { bar.style.background = on ? PURPLE : '#D8CCE0'; };
      g.addEventListener('pointerenter', function () { lit(true); });
      g.addEventListener('pointerleave', function () { if (!resizing) lit(false); });
      g.addEventListener('focus', function () { lit(true); });
      g.addEventListener('blur', function () { lit(false); });
      g.addEventListener('pointerdown', function (e) {
        if (e.button !== 0) return;
        e.preventDefault();
        resizing = { which: which, x: e.clientX, chat: chatSlot.getBoundingClientRect().width, side: side.getBoundingClientRect().width };
        try { g.setPointerCapture(e.pointerId); } catch (x) { }
        document.body.style.cursor = 'col-resize';
      });
      g.addEventListener('pointermove', function (e) {
        if (!resizing || resizing.which !== which) return;
        var dx = e.clientX - resizing.x;
        if (which === 'chat') widths.chat = resizing.chat + dx; else widths.side = resizing.side - dx;
        applyWidths();
      });
      var end = function (e) {
        if (!resizing || resizing.which !== which) return;
        resizing = null;
        try { g.releasePointerCapture(e.pointerId); } catch (x) { }
        document.body.style.cursor = '';
        lit(false);
        saveWidths();
      };
      g.addEventListener('pointerup', end);
      g.addEventListener('pointercancel', end);
      g.addEventListener('dblclick', function () { widths[which] = 0; applyWidths(); saveWidths(); });
      g.addEventListener('keydown', function (e) {
        var step = e.shiftKey ? 64 : 16, now = which === 'chat' ? chatSlot.getBoundingClientRect().width : side.getBoundingClientRect().width;
        if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
        e.preventDefault();
        // the handle moves with the arrow: right widens AI Pal, and narrows the tabs
        var d = e.key === 'ArrowRight' ? step : -step;
        if (which === 'chat') widths.chat = now + d; else widths.side = now - d;
        applyWidths(); saveWidths();
      });
      return g;
    }
    var resizing = null;
    var chatGrip = grip('chat', 'Width of AI Pal and the map'), sideGrip = grip('side', 'Width of the map and the tabs');
    chatGrip.style.display = 'none';
    // the widths as stored, kept inside the row: AI Pal and the tabs within their limits, the map at least MAP_MIN
    function applyWidths() {
      var total = shell.getBoundingClientRect().width;
      var chatOn = chatSlot.style.display !== 'none';
      var chatW = widths.chat ? Math.max(CHAT_MIN, Math.min(CHAT_MAX, widths.chat)) : (options.chatWidth || 380);
      if (chatOn && total > 0) chatW = Math.max(CHAT_MIN, Math.min(chatW, total - SIDE_MIN - MAP_MIN - 2 * GRIP));
      chatSlot.style.flex = '0 0 ' + Math.round(chatW) + 'px';
      if (widths.chat) widths.chat = Math.round(chatW);
      var sideW = null;
      if (widths.side) {
        sideW = Math.max(SIDE_MIN, widths.side);
        if (total > 0) sideW = Math.max(SIDE_MIN, Math.min(sideW, total - (chatOn ? chatW + GRIP : 0) - MAP_MIN - GRIP));
        widths.side = Math.round(sideW);
      }
      side.style.flex = '0 0 ' + (sideW ? Math.round(sideW) + 'px' : (chatOn && !options.sideWidth ? 'clamp(430px, 28%, 540px)' : sideBasis));
      chatGrip.style.display = chatOn ? 'flex' : 'none';
      chatGrip.setAttribute('aria-valuenow', String(Math.round(chatW)));
      if (typeof options.onResize === 'function') { try { options.onResize(); } catch (x) { } }
    }
    function onWindowResize() { applyWidths(); }
    window.addEventListener('resize', onWindowResize);
    shell.appendChild(chatSlot); shell.appendChild(chatGrip); shell.appendChild(mapBox); shell.appendChild(sideGrip); shell.appendChild(side);
    outer.appendChild(head); outer.appendChild(shell); root.appendChild(outer);
    applyWidths();
    setTimeout(function () { if (!dead) applyWidths(); }, 0);       // once the row is laid out: the stored widths kept inside it

    // ---- options.fill: the row reaches down to the bottom of the window (never shorter than options.height). The bottom is
    // where the page's own scroll box ends (MecWise scrolls the form inside one), else the window's. The row is measured at
    // its smallest first, so a box that grows with its content can never make the row grow or shrink by itself.
    // fit() measures again only when the row's start or the box changed (cheap to call often); fit(true) always does.
    var minH = options.height || 620, fitLater = [], headWatch = null, fitWas = '';
    function scrollBox(el) {
      for (var e = el.parentElement; e && e !== document.body && e !== document.documentElement; e = e.parentElement) {
        var oy = window.getComputedStyle(e).overflowY;
        if (oy === 'auto' || oy === 'scroll') return e;
      }
      return null;
    }
    function fit(force) {
      if (!options.fill || !shell.isConnected) return;
      var box = scrollBox(shell), vh = document.documentElement.clientHeight, r = shell.getBoundingClientRect();
      if (!r.width) return;                                           // not laid out yet
      var b = box ? box.getBoundingClientRect() : null;
      var now = [box ? Math.round(r.top - b.top + box.scrollTop) : Math.round(r.top + (window.pageYOffset || 0)), b ? Math.round(b.top) : 0, box ? box.clientHeight : 0, vh].join(',');
      if (force !== true && now === fitWas) return;
      shell.style.height = minH + 'px';
      r = shell.getBoundingClientRect();
      var bottom, top;
      if (box) {
        b = box.getBoundingClientRect();
        bottom = Math.min(vh, b.top + box.clientTop + box.clientHeight - (parseFloat(window.getComputedStyle(box).paddingBottom) || 0));
        top = r.top + box.scrollTop;                                  // where the row starts with the box scrolled to the top
      } else {
        var bs = window.getComputedStyle(document.body);
        bottom = vh - (parseFloat(bs.paddingBottom) || 0) - (parseFloat(bs.marginBottom) || 0);
        top = r.top + (window.pageYOffset || 0);
      }
      shell.style.height = Math.max(minH, Math.floor(bottom - top - 2)) + 'px';
      r = shell.getBoundingClientRect();
      b = box ? box.getBoundingClientRect() : null;
      fitWas = [box ? Math.round(r.top - b.top + box.scrollTop) : Math.round(r.top + (window.pageYOffset || 0)), b ? Math.round(b.top) : 0, box ? box.clientHeight : 0, vh].join(',');
    }
    function fitNow() { fit(true); }
    if (options.fill) {
      window.addEventListener('resize', fitNow);
      // the header strip wraps onto a second line in a narrow window: the row starts lower
      if (window.ResizeObserver) { headWatch = new ResizeObserver(fitNow); headWatch.observe(head); }
      // and once the page around the map has settled
      fitLater = [0, 300, 1200].map(function (ms) { return setTimeout(fitNow, ms); });
    }

    // ---- the header strip: what the record's fields hold, drawn here (the form keeps the fields themselves hidden)
    var meta = { title: '', desc: '', status: '', viewName: '', queryId: '', menu: '' };
    var ai = { available: false, open: false, docked: false };

    // ---- Publish (7 Dec 2026): the purple button beside Undo and its Yes / No box; then the design is LIVE
    var pub = { open: false, busy: false, error: '' }, pubBox = null, dead = false;
    // ---- Unpublish (8 Dec 2026): a live design's button beside "Open in Adhoc Query" and its Yes / No box; then it is a draft again
    var unpub = { open: false, busy: false, error: '' };
    var LIVE_MSG = 'This view is live: it is in the database and in Adhoc Query, so the design cannot change here. The cards can still be moved.' +
      (typeof api.unpublish === 'function' ? ' To change it, unpublish it first (top right).' : '');
    function isLive() { return String(meta.status || '').toUpperCase() === 'LIVE'; }
    // the view's name in the database - the server's rule (ViewBuilderApi.PublishName), shown before Yes
    function publishName(title) {
      var up = String(title || '').split('').map(function (ch) { var u = ch.toUpperCase(); return u.length === 1 ? u : '_'; }).join('');
      var b = up.replace(/[^A-Z0-9]+/g, '_').replace(/^_+|_+$/g, '');
      if (b.length > 40) b = b.slice(0, 40).replace(/_+$/, '');
      return b ? 'AV_' + b : '';
    }
    // a live design: every control that changes the design is switched off (the tabs, Copy SQL, the column search and the cards'
    // "more columns" stay: they only show things)
    function lockDom(box) {
      if (!box || !isLive()) return;
      Array.prototype.forEach.call(box.querySelectorAll('button, input, select, textarea'), function (el) {
        if (el.getAttribute('role') === 'tab' || (el.closest && el.closest('[data-vbm-ok]'))) return;
        if ((el.tagName === 'INPUT' && el.type !== 'checkbox') || el.tagName === 'TEXTAREA') el.readOnly = true;
        else el.disabled = true;
        el.setAttribute('data-vbm-locked', '1');
      });
    }
    function labelled(label, value, placeholder, basis, max, onInput) {
      var input = h('input', { value: value || '', placeholder: placeholder, maxlength: String(max), 'aria-label': label, onInput: function (e) { onInput(e.target.value); },
        style: { width: '100%', height: '36px', padding: '6px 12px 0', border: '1px solid ' + LINE, borderRadius: '4px', background: '#FFFFFF', fontSize: '13px', color: '#212529', boxSizing: 'border-box' } });
      return h('label', { style: { position: 'relative', display: 'block', flex: basis, minWidth: '200px' } },
        h('span', { style: { position: 'absolute', top: '-7px', left: '9px', zIndex: '1', padding: '0 3px', background: '#FFFFFF', fontSize: '11px', lineHeight: '14px', color: MUTED } }, label), input);
    }
    var descInput = null, descChip = null;
    // the Description is AI Pal's while it is the line of the plan on the map (the agent wrote it there)
    function descFromAi() { var d = (meta.desc || '').trim(); return d.length > 0 && d === String(st.plan.description || '').trim(); }
    function paintDescChip() { if (descChip) descChip.style.display = descFromAi() ? 'inline-flex' : 'none'; }
    function showDesc(text) { meta.desc = String(text || '').slice(0, 500); if (descInput) descInput.value = meta.desc; paintDescChip(); }
    function renderHead() {
      head.innerHTML = '';
      var live = String(meta.status || '').toUpperCase() === 'LIVE';
      var statusText = live ? 'Live' : String(meta.status || '').toUpperCase() === 'DRAFT' || !meta.status ? 'Draft' : meta.status;
      head.appendChild(labelled('View title', meta.title, 'Name this view', '0 1 340px', 100, function (v) { meta.title = v; }));
      // Description (was "What the view gives", 4 Dec 2026): AI Pal fills it in from its draft; once the user types their own line it
      // is theirs, and AI Pal's drafts leave it alone
      var descBox = labelled('Description', meta.desc, 'One line for the list of views', '1 1 340px', 500, function (v) { meta.desc = v; paintDescChip(); });
      descInput = descBox.querySelector('input');
      descInput.style.paddingRight = '132px';
      descChip = h('span', { class: 'vbm-desc-ai', title: 'AI Pal wrote this line from its draft. Type your own and it stays yours.',
        style: { position: 'absolute', top: '9px', right: '8px', display: 'none', alignItems: 'center', gap: '4px', padding: '1px 7px', borderRadius: '10px',
                 background: '#F4EEF8', color: TAB_INK, fontSize: '11px', fontWeight: '500', whiteSpace: 'nowrap', pointerEvents: 'none' } });
      descChip.innerHTML = SPARK_SVG;
      descChip.appendChild(document.createTextNode('Filled by AI Pal'));
      descBox.appendChild(descChip);
      head.appendChild(descBox);
      paintDescChip();
      // a live view's title and description are the query's in Adhoc Query: they stay as published
      if (live) [head.querySelector('input'), descInput].forEach(function (i) { if (i) { i.readOnly = true; i.title = 'Published: the title and description stay as they are in Adhoc Query'; } });
      head.appendChild(h('span', { class: 'vbm-status', title: 'Status of this design', style: { display: 'inline-flex', alignItems: 'center', padding: '3px 10px', borderRadius: '12px', background: live ? '#DFF6DD' : '#F3F4F6', color: live ? '#0E6B0E' : '#374151', fontSize: '12px', fontWeight: '700', whiteSpace: 'nowrap' } }, statusText));
      if (meta.viewName) head.appendChild(h('span', { class: 'vbm-viewname', title: 'The view in the database', style: { fontSize: '12px', color: MUTED, whiteSpace: 'nowrap' } }, 'Database view ', mono(meta.viewName, { color: INK })));
      // the drafts and Undo while the design can change; Publish beside them (7 Dec 2026). A live design has "Open in Adhoc Query" instead
      verBox = null;
      if (!live) {
        verBox = h('span', { class: 'vbm-versions', style: { position: 'relative', display: 'inline-flex', alignItems: 'center', gap: '6px', marginLeft: 'auto' } });
        head.appendChild(verBox);
        renderVersions();
      }
      pubBox = h('span', { class: 'vbm-publish', style: { position: 'relative', display: 'inline-flex', alignItems: 'center', gap: '6px', marginLeft: live ? 'auto' : '0' } });
      head.appendChild(pubBox);
      renderPublish();
    }

    // ---- Publish (the prototype's): the purple button asks first - the view's name, where it goes, its sensitive columns - then
    // "Yes, publish" or "No". The screen saves the design and the server makes the view and the query; nothing here writes SQL.
    function renderPublish() {
      if (!pubBox) return;
      pubBox.innerHTML = '';
      if (isLive()) {
        if (meta.queryId && typeof api.openAdhoc === 'function')
          pubBox.appendChild(btn('Open in Adhoc Query', function () { api.openAdhoc(meta.queryId); },
            { title: 'Open this view in Adhoc Query' + (meta.menu ? ' (' + meta.menu + ')' : ''), style: { height: '34px', padding: '0 14px', border: 'none', borderRadius: '3px', background: '#0078D4', color: '#FFFFFF', fontSize: '13px' } }));
        renderUnpublish();
        return;
      }
      if (typeof api.publish !== 'function' || !st.plan.base) return;
      var b = st.build, ready = !!(b && b.ok) && !st.building && !pub.busy;
      var why = pub.busy ? 'Saving the design and publishing it...' : st.building || !b ? 'Wait for the check to finish' : !b.ok ? 'Fix the problems on the SQL tab first' : 'Create the view in the database and add it to Adhoc Query';
      var pb = btn(pub.busy ? 'Publishing…' : 'Publish', function () { pub.open = !pub.open; pub.error = ''; renderPublish(); },
        { title: why, disabled: !ready && !pub.busy, style: { height: '34px', padding: '0 14px', border: 'none', borderRadius: '3px', background: ready || pub.busy ? PURPLE : '#C9BFD1', color: '#FFFFFF', fontSize: '13px', cursor: ready ? 'pointer' : 'default' } });
      pb.className = 'vbm-publish-btn';
      pb.setAttribute('aria-haspopup', 'dialog');
      pb.setAttribute('aria-expanded', pub.open ? 'true' : 'false');
      if (pub.busy) pb.setAttribute('aria-busy', 'true');
      pubBox.appendChild(pb);
      if (!pub.open) return;
      var name = publishName(meta.title || st.plan.name), sens = (b && b.sensitive) || [];
      var box = h('span', { role: 'dialog', 'aria-label': 'Publish this view', class: 'vbm-in vbm-publish-box',
        style: { position: 'absolute', top: 'calc(100% + 6px)', right: '0', zIndex: '40', width: '380px', maxWidth: 'calc(100vw - 40px)', boxSizing: 'border-box', display: 'flex', flexDirection: 'column', gap: '8px', padding: '12px 14px',
                 background: '#FFFFFF', border: '1px solid #E0E0E0', borderRadius: '6px', boxShadow: '0 6px 18px rgba(0,0,0,0.18)', fontSize: '13px', color: '#212529', textAlign: 'left' } });
      if (!name) box.appendChild(h('span', null, 'Give the view a title first (View title, top left): it becomes the view’s name in the database and the query’s title in Adhoc Query.'));
      else {
        box.appendChild(h('span', null, 'Create the view ', h('b', { style: { fontFamily: "Consolas, 'Courier New', monospace" } }, name), ' in the database and add it to Adhoc Query, Employee Queries?'));
        box.appendChild(h('span', { style: { fontSize: '12px', color: MUTED } }, 'The design is saved first, then the program runs CREATE VIEW with the SQL on the right. ' +
          (sens.length ? 'Sensitive columns in it: ' + sens.join(', ') + '. Your reason is kept with the view.' : 'No sensitive columns in it.')));
        // the filter boxes ticked on the Columns tab go in with it (8 Dec 2026)
        var bx = boxNames(false);
        box.appendChild(h('span', { class: 'vbm-publish-boxes', style: { fontSize: '12px', color: MUTED } }, bx ? 'Filter boxes in Adhoc Query: ' + bx + '.' : 'No filter boxes (tick them on the Columns tab).'));
      }
      if (pub.error) box.appendChild(h('span', { role: 'alert', class: 'vbm-publish-error', style: { fontSize: '12px', color: RED, whiteSpace: 'pre-wrap' } }, pub.error));
      var row = h('span', { style: { display: 'flex', gap: '8px' } });
      if (name) row.appendChild(btn(pub.busy ? 'Publishing…' : 'Yes, publish', startPublish, { disabled: pub.busy || !ready,
        style: { minHeight: '34px', padding: '0 14px', border: 'none', borderRadius: '4px', background: '#0078D4', color: '#FFFFFF', fontSize: '13px', fontWeight: '500' } }));
      row.appendChild(btn(name ? 'No' : 'Close', function () { pub.open = false; pub.error = ''; renderPublish(); }, { disabled: pub.busy,
        style: { minHeight: '34px', padding: '0 12px', fontSize: '13px' } }));
      box.appendChild(row);
      pubBox.appendChild(box);
    }
    function startPublish() {
      if (pub.busy || typeof api.publish !== 'function') return;
      pub.busy = true; pub.error = ''; renderPublish();
      Promise.resolve(api.publish()).then(function (res) { if (!dead) publishDone(res); },
        function (err) { if (!dead) publishDone({ ok: false, errors: ['Publish could not run: ' + (err && err.message ? err.message : err)] }); });
    }
    // the answer to Publish - also handed over by the screen when its Save drew a new map before the answer came
    function publishDone(res) {
      pub.busy = false;
      if (res && res.ok) {
        pub.open = false; pub.error = ''; unpub.open = false; unpub.error = '';
        meta.status = 'LIVE'; meta.viewName = String(res.viewName || ''); meta.queryId = String(res.queryId || ''); meta.menu = String(res.menu || '');
        st.verOpen = false; st.sqlEdit = null; st.addOpen = false; st.sens = null; st.joinEdit = null; st.msg = '';
        st.boxPending = {}; st.boxOpen = false; st.boxError = ''; st.boxDone = ''; st.boxNote = '';
        renderHead(); render();
        toast('Published. The program made the view ' + meta.viewName + ' and added "' + (meta.title || st.plan.name || meta.viewName) + '" to Adhoc Query' +
              (meta.menu ? ' > ' + meta.menu.replace(/^Adhoc Query \(NEW\) > /, '') : '') + '.');
        return;
      }
      pub.open = true;
      pub.error = (((res && res.errors) || []).join('\n')) || 'Publishing failed.';
      renderPublish();
    }
    function setPublishing(on) { pub.busy = !!on; if (on) { pub.open = true; pub.error = ''; } renderPublish(); }
    // the box closes when the user clicks anywhere else (not while it works)
    function onPubDocDown(e) {
      if (dead || !pubBox || pubBox.contains(e.target)) return;
      if (pub.open && !pub.busy) { pub.open = false; pub.error = ''; renderPublish(); }
      if (unpub.open && !unpub.busy) { unpub.open = false; unpub.error = ''; renderPublish(); }
    }
    document.addEventListener('mousedown', onPubDocDown, true);

    // ---- Unpublish (8 Dec 2026, the user's OK: the Adhoc query and the view go): asks first - what goes, who loses it, that the design
    // stays as a draft - then "Yes, unpublish" or "No". The server refuses, and removes nothing, when something else uses the view.
    function renderUnpublish() {
      if (typeof api.unpublish !== 'function') return;
      var ub = btn(unpub.busy ? 'Unpublishing…' : 'Unpublish', function () { unpub.open = !unpub.open; unpub.error = ''; renderPublish(); },
        { title: 'Take the view out of the database and Adhoc Query, so the design can change again', disabled: unpub.busy,
          style: { height: '34px', padding: '0 14px', border: '1px solid ' + RED, borderRadius: '3px', background: '#FFFFFF', color: RED, fontSize: '13px', cursor: unpub.busy ? 'default' : 'pointer' } });
      ub.className = 'vbm-unpublish-btn';
      ub.setAttribute('aria-haspopup', 'dialog');
      ub.setAttribute('aria-expanded', unpub.open ? 'true' : 'false');
      if (unpub.busy) ub.setAttribute('aria-busy', 'true');
      pubBox.appendChild(ub);
      if (!unpub.open) return;
      var where = meta.menu ? ', ' + meta.menu.replace(/^Adhoc Query \(NEW\) > /, '') : '';
      var box = h('span', { role: 'dialog', 'aria-label': 'Unpublish this view', class: 'vbm-in vbm-unpublish-box',
        style: { position: 'absolute', top: 'calc(100% + 6px)', right: '0', zIndex: '40', width: '400px', maxWidth: 'calc(100vw - 40px)', boxSizing: 'border-box', display: 'flex', flexDirection: 'column', gap: '8px', padding: '12px 14px',
                 background: '#FFFFFF', border: '1px solid #E0E0E0', borderRadius: '6px', boxShadow: '0 6px 18px rgba(0,0,0,0.18)', fontSize: '13px', color: '#212529', textAlign: 'left' } });
      box.appendChild(h('span', { style: { fontWeight: '600' } }, 'Unpublish “' + (meta.title || st.plan.name || meta.viewName) + '”?'));
      box.appendChild(h('span', null, 'This removes the view ', h('b', { style: { fontFamily: "Consolas, 'Courier New', monospace" } }, meta.viewName || 'of this design'),
        ' from the database, and its query from Adhoc Query' + where + ', with its filter boxes. Anyone who uses the query loses it.'));
      box.appendChild(h('span', { style: { fontSize: '12px', color: MUTED } }, 'The design stays here as a draft: change it, then publish it again. That makes a new query, so reports and layouts saved on this one do not carry over. ' +
        'If anything else still uses the view, nothing is removed.'));
      if (unpub.error) box.appendChild(h('span', { role: 'alert', class: 'vbm-unpublish-error', style: { fontSize: '12px', color: RED, whiteSpace: 'pre-wrap' } }, unpub.error));
      var row = h('span', { style: { display: 'flex', gap: '8px' } });
      row.appendChild(btn(unpub.busy ? 'Unpublishing…' : 'Yes, unpublish', startUnpublish, { disabled: unpub.busy,
        style: { minHeight: '34px', padding: '0 14px', border: 'none', borderRadius: '4px', background: RED, color: '#FFFFFF', fontSize: '13px', fontWeight: '500' } }));
      row.appendChild(btn('No', function () { unpub.open = false; unpub.error = ''; renderPublish(); }, { disabled: unpub.busy,
        style: { minHeight: '34px', padding: '0 12px', fontSize: '13px' } }));
      box.appendChild(row);
      pubBox.appendChild(box);
    }
    function startUnpublish() {
      if (unpub.busy || typeof api.unpublish !== 'function') return;
      unpub.busy = true; unpub.error = ''; renderPublish();
      Promise.resolve(api.unpublish()).then(function (res) { if (!dead) unpublishDone(res); },
        function (err) { if (!dead) unpublishDone({ ok: false, errors: ['Unpublish could not run: ' + (err && err.message ? err.message : err)] }); });
    }
    function unpublishDone(res) {
      unpub.busy = false;
      if (res && res.ok) {
        var gone = meta.viewName || String(res.viewName || '');
        unpub.open = false; unpub.error = '';
        meta.status = 'DRAFT'; meta.viewName = ''; meta.queryId = ''; meta.menu = '';
        st.boxPending = {}; st.boxOpen = false; st.boxError = ''; st.boxDone = ''; st.boxNote = ''; st.msg = '';
        renderHead(); render();
        toast('Unpublished. The view ' + gone + ' and its query in Adhoc Query are gone. The design is a draft again: change it, then publish it again.');
        return;
      }
      unpub.open = true;
      unpub.error = (((res && res.errors) || []).join('\n')) || 'Unpublish failed.';
      renderPublish();
    }

    // ---- the drafts (the prototype's "Draft 3 of 3" list and Undo, 4-Dec-2026). Every change to the design - by hand, by
    // AI Pal, or from the SQL tab - becomes a draft with a short note. Undo takes the last one back; picking an older one in
    // the list puts a copy of it on top, so nothing is lost. They last while the screen is open; Save keeps the design that
    // is on the map. Moving a card is not a change (as in the prototype); the cards keep their places when a draft comes back.
    var verBox = null;
    function renderVersions() {
      if (st.toast && st.toast.undo && st.toast.shown !== toastUndo()) renderToast();   // the message's Undo is for its own draft only
      if (!verBox) return;
      verBox.innerHTML = '';
      var n = st.versions.length;
      var toggle = btn((n ? 'Draft ' + n + ' of ' + n : 'No draft') + ' ▾', function () { st.verOpen = !st.verOpen; renderVersions(); },
        { title: n ? 'The drafts of this design: pick one to go back to it' : 'No draft yet', disabled: !n, style: { fontWeight: '600', whiteSpace: 'nowrap' } });
      toggle.setAttribute('aria-haspopup', 'true');
      toggle.setAttribute('aria-expanded', st.verOpen && n ? 'true' : 'false');
      verBox.appendChild(toggle);
      verBox.appendChild(btn('Undo', undo, { title: n > 1 ? 'Undo: ' + st.versions[n - 1].note : 'Nothing to undo', disabled: n < 2,
        style: n < 2 ? { color: '#9CA3AF', cursor: 'default' } : {} }));
      if (!st.verOpen || !n) return;
      var list = h('div', { role: 'menu', 'aria-label': 'Drafts', class: 'vbm-drafts', style: { position: 'absolute', top: '36px', right: '0', zIndex: '40', width: '380px', maxHeight: '340px', overflow: 'auto', padding: '6px', background: '#FFFFFF', border: '1px solid ' + LINE, borderRadius: '8px', boxShadow: '0 6px 20px rgba(0,0,0,0.12)' } },
        h('div', { style: { padding: '4px 8px 6px', fontSize: '10.5px', fontWeight: '700', letterSpacing: '0.5px', color: MUTED } }, 'DRAFTS · PICK ONE TO GO BACK TO IT'));
      for (var k = n - 1; k >= 0; k--) {
        (function (i) {
          var on = i === n - 1;
          list.appendChild(h('button', { type: 'button', role: 'menuitem', onClick: function () { backTo(i); },
            style: { display: 'flex', gap: '8px', width: '100%', padding: '6px 8px', border: 'none', borderRadius: '6px', background: on ? '#F4EEF8' : 'transparent', textAlign: 'left', cursor: 'pointer', fontSize: '12.5px', color: '#242424' } },
            h('b', { style: { flexShrink: '0', color: PURPLE } }, 'Draft ' + (i + 1)),
            h('span', { style: { flex: '1', minWidth: '0' } }, st.versions[i].note + (on ? ' (on the map)' : ''))));
        })(k);
      }
      verBox.appendChild(list);
    }
    // the list closes when the user clicks anywhere else
    function onDocDown(e) { if (st.verOpen && verBox && !verBox.contains(e.target)) { st.verOpen = false; renderVersions(); } }
    document.addEventListener('mousedown', onDocDown, true);
    // a change to the design: a new draft. key: changes of one kind in a row (typing a caption) stay ONE draft
    function pushVersion(note, key) {
      var last = st.versions[st.versions.length - 1];
      if (key && last && last.key === key) { last.plan = clone(st.plan); last.note = note; }
      else {
        st.versions.push({ plan: clone(st.plan), note: note, key: key || '' });
        if (st.versions.length > 100) st.versions.shift();
      }
      renderVersions();
    }
    function undo() {
      if (st.versions.length < 2) return;
      st.versions.pop();
      st.verOpen = false;
      usePlan(st.versions[st.versions.length - 1].plan, 'undo');
    }
    function backTo(i) {
      st.verOpen = false;
      if (i < 0 || i >= st.versions.length - 1) { renderVersions(); return; }
      usePlan(st.versions[i].plan, 'Back to Draft ' + (i + 1));
    }
    function setMeta(m) {
      m = m || {};
      var wasLive = isLive();
      ['title', 'desc', 'status', 'viewName', 'queryId', 'menu'].forEach(function (k) { if (m[k] !== undefined && m[k] !== null) meta[k] = String(m[k]); });
      renderHead();
      if (wasLive !== isLive()) render();                    // Live or not: the map and the tabs lock or unlock
    }
    // AI Pal beside the map: available = this user has a View Builder agent, open = its chat is showing,
    // docked = the screen has put the chat's window over the slot on the left
    function setAi(a) {
      a = a || {};
      var next = { available: !!a.available, open: !!a.open, docked: !!a.docked };
      if (next.available === ai.available && next.open === ai.open && next.docked === ai.docked) return;
      ai = next;
      chatSlot.style.display = ai.docked ? 'block' : 'none';
      // three parts side by side: the tabs give some of their width to the map (unless the user set the widths with the handles)
      applyWidths();
      renderMap();
    }
    renderHead();

    // note: what the change was, for the drafts list (a change without one - moving a card - is no new draft)
    function changed(rebuild, note, key) {
      // a live design does not change (its controls are off; this catches anything that got through): back to the published design
      if (note && isLive()) {
        var was = st.versions[st.versions.length - 1];
        if (was) st.plan = clone(was.plan);
        st.msg = LIVE_MSG;
        render();
        return;
      }
      if (note) pushVersion(note, key);
      st.sqlNote = '';
      listeners.forEach(function (fn) { try { fn(clone(st.plan)); } catch (e) { } });
      render();
      if (rebuild !== false) scheduleBuild();
    }
    function scheduleBuild() {
      clearTimeout(timer);
      if (!st.plan.base) { st.build = null; render(); return; }
      timer = setTimeout(doBuild, 350);
    }
    function doBuild() {
      var seq = ++st.buildSeq;
      st.building = true; renderSide();
      Promise.resolve(api.build(planForBuild())).then(function (res) {
        if (seq !== st.buildSeq) return;
        st.build = res; st.building = false;
        if (takeAdded(res) || st.joinEdit !== null) { render(); return; }   // the join box (its pairs, its result line) and the line's label
        if (linesSig() !== st.linesSig && !fl && !drag) { render(); return; }   // the check changed a company match: its line moves
        renderSide();
      }, function (err) {
        if (seq !== st.buildSeq) return;
        st.build = { ok: false, errors: ['The check could not run: ' + (err && err.message ? err.message : err)] }; st.building = false; renderSide();
      });
    }
    function planForBuild() { var p = clone(st.plan); delete p.layout; return p; }

    // ---- plan helpers
    function tables() { var t = st.plan.base ? [st.plan.base] : []; st.plan.joins.forEach(function (j) { t.push(j.table); }); return t; }
    function aliasOf(name) { var i = tables().findIndex(function (t) { return same(t, name); }); return i < 0 ? '?' : String.fromCharCode(65 + i); }
    function isSelected(t, c) { return st.plan.columns.some(function (x) { return same(x.table, t) && same(x.column, c) && !x.agg; }); }
    function colCard(t, c) { var cd = st.cards[(t || '').toUpperCase()]; return cd && cd.columns ? cd.columns.find(function (k) { return same(k.name, c); }) : null; }

    // ---- joins on several columns (9 Dec 2026, the user: a claim payment and its lines were joined on DEPT_CODE alone). A MecWise
    // document is COMP_CODE + DOC_TYPE + DEPT_CODE + RUN_NO: a part matched here brings the other parts (withDocParts); AI Pal's drafts
    // and typed SQL get them from the server (DocKey.CompletePlan). Since 17 Dec 2026 the server's check no longer puts back a part the
    // user took away; it still says when it added the company match of a link through another document's number (takeAdded).
    var DOC_PARTS = ['DOC_TYPE', 'DEPT_CODE', 'RUN_NO'];
    // an option of api.joins as pairs [the other table's column, this table's column]: a document number is one option with all
    // its parts (o.pairs), any other option one pair
    function optPairs(o, mineIsA) {
      var list = o.pairs && o.pairs.length ? o.pairs : [[o.colA, o.colB]];
      return list.map(function (p) { return mineIsA ? [p[1], p[0]] : [p[0], p[1]]; });
    }
    function docSplit(c) {
      c = String(c || '').toUpperCase();
      for (var i = 0; i < DOC_PARTS.length; i++) {
        var p = DOC_PARTS[i];
        if (c === p) return { prefix: '', part: p };
        if (c.length > p.length + 1 && c.slice(-(p.length + 1)) === '_' + p) return { prefix: c.slice(0, c.length - p.length), part: p };
      }
      return null;
    }
    // a company column (COMP_CODE, REF_COMP_CODE...) and a pair of two: the company alone is no join - it pairs every row with every
    // row of the same company (17 Dec 2026, review: A.COMP_CODE dropped on B.REF_COMP_CODE was saved as a join)
    function isCompanyCol(c) { c = String(c || '').toUpperCase(); return c === 'COMP_CODE' || /_COMP_CODE$/.test(c); }
    function companyPair(p) { return !!p && isCompanyCol(p[0]) && isCompanyCol(p[1]); }
    // a join as the SQL has it: its company match (from the last check; else COMP_CODE when both tables have it), its other pairs
    // (never a company pair) and extra = company pairs of the design that are not its company match (typed SQL, an old design)
    function joinInfo(j) {
      var b = st.build, ji = b && (b.joins || []).find(function (x) { return same(x.table, j.table) && same(x.from, j.from); });
      var company = ji ? ji.company : (colCard(j.from, 'COMP_CODE') && colCard(j.table, 'COMP_CODE') ? ['COMP_CODE', 'COMP_CODE'] : null);
      var pairs = (j.on || []).filter(function (o) { return !companyPair(o); });
      // every company match the SQL has: a link through another document's company (REF_COMP_CODE) keeps COMP_CODE = COMP_CODE as
      // well when the join also has a plain document number (the builder's rule)
      var companies = company ? [company] : [];
      var plainDoc = pairs.some(function (p) { var a = docSplit(p[0]), b = docSplit(p[1]); return a && b && !a.prefix && !b.prefix; });
      if (company && !(same(company[0], 'COMP_CODE') && same(company[1], 'COMP_CODE')) && plainDoc) companies.unshift(['COMP_CODE', 'COMP_CODE']);
      var extra = (j.on || []).filter(function (o) {
        return companyPair(o) && !companies.some(function (c) { return same(c[0], o[0]) && same(c[1], o[1]); });
      });
      return { company: company, companies: companies, pairs: pairs, extra: extra };
    }
    function hasPair(j, p) { return (j.on || []).some(function (o) { return same(o[0], p[0]) && same(o[1], p[1]); }); }
    function hasDocSet(t, prefix) { return DOC_PARTS.every(function (x) { return !!colCard(t, prefix + x); }); }

    // ---- a line per field (17 Dec 2026, the user: "as in SSMS, COMP_CODE should have a line, DEPT_CODE should have a line"):
    // what a matched pair is - the company match (always there, locked), a part of the document number, or the user's own pair
    function pairKind(j, p, ji) {
      ji = ji || joinInfo(j);
      if (ji.companies.some(function (c) { return same(c[0], p[0]) && same(c[1], p[1]); })) return 'company';
      var a = docSplit(p[0]), b = docSplit(p[1]);
      return a && b && a.part === b.part && hasDocSet(j.from, a.prefix) && hasDocSet(j.table, b.prefix) ? 'doc' : 'own';
    }
    // joined = it hangs off a table on the map AND matches on something besides the company (the company alone is no join)
    function isJoined(j) {
      return !!j && !!j.from && tables().some(function (t) { return same(t, j.from); }) && joinInfo(j).pairs.length > 0;
    }
    // the table a join hangs off - for a table not joined yet, the one a drag joins it to: its own "from", else the first table
    function parentOf(j) { return j.from && tables().some(function (t) { return same(t, j.from); }) ? canon(j.from) : st.plan.base; }
    // the parts of a document number always in the same order: DOC_TYPE, DEPT_CODE, RUN_NO
    function docOrder(p, q) {
      var a = docSplit(p[0]), b = docSplit(q[0]);
      return (a.prefix < b.prefix ? -1 : a.prefix > b.prefix ? 1 : 0) || DOC_PARTS.indexOf(a.part) - DOC_PARTS.indexOf(b.part);
    }
    // every line of a join, in the order drawn: the company match(es), the parts of the document number, then the user's own pairs
    function linePairs(j) {
      if (!j) return [];
      // not joined yet: no line at all - its COMP_CODE line comes with the first real field (17 Dec 2026, the user: "go back to the
      // old rule"; COMP_CODE alone would pair every row with every row of the same company)
      if (!isJoined(j)) return [];
      var ji = joinInfo(j), out = [], docs = [], own = [];
      ji.companies.forEach(function (p) { out.push({ p: p, kind: 'company' }); });
      ji.pairs.forEach(function (p) { (pairKind(j, p, ji) === 'doc' ? docs : own).push(p); });
      docs.sort(docOrder);
      docs.forEach(function (p) { out.push({ p: p, kind: 'doc' }); });
      // a company pair the design has besides its company match is in the SQL too: a line of its own, which can be taken away
      own.concat(ji.extra).forEach(function (p) { out.push({ p: p, kind: 'own' }); });
      return out;
    }
    function linesSig() {
      return st.plan.joins.map(function (j) { return j.table + ':' + linePairs(j).map(function (lp) { return lp.p.join('='); }).join(','); }).join('|');
    }
    // the fields of a card that have a line
    function linkedCols(name) {
      var out = [];
      st.plan.joins.forEach(function (j) {
        var mineFrom = same(parentOf(j), name), mineTable = same(j.table, name);
        if (!mineFrom && !mineTable) return;
        linePairs(j).forEach(function (lp) { var c = mineFrom ? lp.p[0] : lp.p[1]; if (!out.some(function (x) { return same(x, c); })) out.push(c); });
      });
      return out;
    }
    // the likely matches of a card: its fields that a strong known join (a foreign key, or one 5 views or more use) links to another
    // table on the map - on show, so they can be dropped on
    function suggestedCols(name) {
      var out = [];
      Object.keys(st.pairOpts).forEach(function (k) {
        var p = st.pairOpts[k], mine = same(p.a, name) ? 'a' : same(p.b, name) ? 'b' : null;
        if (!mine || !tables().some(function (t) { return same(t, mine === 'a' ? p.b : p.a); })) return;
        (p.options || []).forEach(function (o) {
          if (!(o.source === 'FK' || (o.evidence || 0) >= 5)) return;
          optPairs(o, mine === 'a').forEach(function (pr) { if (colCard(name, pr[1]) && !out.some(function (x) { return same(x, pr[1]); })) out.push(pr[1]); });
        });
      });
      return out;
    }
    // the known joins between the tables on the map, asked once for each set of tables
    function loadPairOpts() {
      var ts = tables(), key = ts.map(function (t) { return t.toUpperCase(); }).sort().join('|');
      if (ts.length < 2 || st.pairOptsKey === key) return;
      st.pairOptsKey = key;
      Promise.resolve(api.joins(ts)).then(function (pairs) {
        if (st.pairOptsKey !== key) return;
        st.pairOpts = {};
        (pairs || []).forEach(function (p) { st.pairOpts[String(p.a).toUpperCase() + '|' + String(p.b).toUpperCase()] = p; });
        if (!fl && !drag && !st.drawing) renderMap();
      }, function () { if (st.pairOptsKey === key) st.pairOptsKey = ''; });   // not answered: asked again at the next drawing
    }
    // the pairs the program added (the last check's "added" - since 17 Dec 2026 only the company match of a link through another
    // document's number, REF_COMP_CODE = COMP_CODE) go into the design - into the draft on the map, not a new one, so Undo still
    // takes back the change that caused them
    function takeAdded(res) {
      if (!res || isLive()) return false;
      var words = [];
      (res.joins || []).forEach(function (ji) {
        var j = joinOf(ji.table), cols = [];
        if (!j || !same(j.from, ji.from) || !(ji.added || []).length) return;
        ji.added.forEach(function (p) { if (!hasPair(j, p)) { (j.on = j.on || []).push([p[0], p[1]]); cols.push(p[0] === p[1] ? p[0] : p[0] + ' = ' + p[1]); } });
        if (cols.length) words.push(j.table + ' is now also matched on ' + (cols.length > 1 ? cols.slice(0, -1).join(', ') + ' and ' + cols[cols.length - 1] : cols[0]));
      });
      if (!words.length) return false;
      var last = st.versions[st.versions.length - 1];
      if (last) last.plan = clone(st.plan);
      listeners.forEach(function (fn) { try { fn(clone(st.plan)); } catch (e) { } });
      toast(words.join('. ') + ': one document number goes together.');
      return true;
    }
    // a calculated column names its inputs as TABLE.COLUMN: does it use this table?
    function calcUses(c, table) {
      var t = String(table || '').toUpperCase() + '.';
      var refs = [c.from, c.to, c.of, c.year, c.month].concat((c.when || []).map(function (w) { return w && (w.col || w.column); }), c.add || [], c.subtract || []);
      return refs.some(function (r) { return r && String(r).toUpperCase().indexOf(t) === 0; });
    }
    // ...or one of these calculated columns, by name (a band of an age, a sum of totals)?
    function calcUsesCalc(c, aliases) {
      var refs = [c.of].concat((c.when || []).map(function (w) { return w && (w.col || w.column); }), c.add || [], c.subtract || []);
      return refs.some(function (r) { return r && aliases.some(function (a) { return same(r, a); }); });
    }
    function calcWords(c) {
      var b = st.build, bc = b && (b.columns || []).find(function (x) { return x.calc && same(x.alias, c.alias); });
      return bc && bc.describe ? bc.describe : (CALC_TEXT[String(c.calc).toUpperCase()] || 'worked out by the program');
    }
    function pos(name, i) {
      var p = st.plan.layout[name];
      if (p) return p;
      var n = tables().indexOf(name); if (n < 0) n = i || 0;
      // two cards per row with room between them for the join's label (a little less room when the map is narrow,
      // so the second card is not cut off)
      var room = mapBox.clientWidth || 0;
      var gap = room > 0 && room < 2 * CARD_W + 190 + 32 ? Math.max(150, room - 2 * CARD_W - 40) : 190;
      p = { x: 16 + (n % 2) * (CARD_W + gap), y: 56 + Math.floor(n / 2) * 330 };
      // under the card above it, however long that one is (keys, links and matched fields on top make a card longer, 17 Dec 2026)
      var above = n >= 2 ? tables()[n - 2] : null, at = above && st.plan.layout[above];
      if (at) p.y = Math.max(p.y, at.y + Math.max(cardHeight(above), cardGuess(above)) + 40);
      st.plan.layout[name] = p;
      return p;
    }
    // the card as drawn (8 Dec 2026: the user saw the edge dots off the card's real edges); the estimate below until it is drawn
    function drawnCard(name) {
      var found = null;
      Array.prototype.some.call(mapBox.querySelectorAll('article[data-table]'), function (a) { if (same(a.getAttribute('data-table'), name)) { found = a; return true; } return false; });
      return found;
    }
    function cardHeight(name) {
      var el = drawnCard(name);
      if (el && el.offsetHeight) return el.offsetHeight;
      return cardGuess(name);
    }
    // the card's height before it is drawn: the fields it keeps on show (keys, links, matched fields - see cardEl), at least SHOW
    function cardGuess(name) {
      var cd = st.cards[name.toUpperCase()]; var n = cd && cd.columns ? cd.columns.length : 0;
      var keep = Math.max(SHOW, fieldRanks(name).filter(function (x) { return x.r < 300; }).length);
      var shown = st.expanded[name] ? Math.min(n, 14) : Math.min(n, keep);
      return HEAD_H + shown * ROW_H + (n > keep ? MORE_H : 0) + (st.expanded[name] && n > SHOW ? 34 : 0);
    }

    // ---- actions
    function addTable(name) {
      if (tables().some(function (t) { return same(t, name); })) { st.msg = name + ' is already on the map.'; render(); return; }
      if (tables().length >= 8) { st.msg = 'A view can join up to 8 tables.'; render(); return; }
      st.addOpen = false; st.msg = 'Adding ' + name + '...'; render();
      Promise.resolve(api.describe(name)).then(function (cd) {
        if (!cd || cd.ok === false) { st.msg = (cd && (cd.error || (cd.errors && cd.errors[0]))) || ('Could not read ' + name); render(); return; }
        st.cards[cd.name.toUpperCase()] = cd;
        if (!st.plan.base) { st.plan.base = cd.name; st.msg = ''; pos(cd.name); changed(true, 'Started from ' + cd.name); return; }
        var others = tables();
        return Promise.resolve(api.joins([cd.name].concat(others))).then(function (pairs) {
          var best = null;
          (pairs || []).forEach(function (p) {
            var mine = same(p.a, cd.name) ? 'a' : same(p.b, cd.name) ? 'b' : null;
            if (!mine) return;
            var other = mine === 'a' ? p.b : p.a;
            (p.options || []).forEach(function (o) {
              var rank = (o.source === 'FK' ? 3000000 : o.source === 'VIEW' ? 2000000 : 1000000) + (o.evidence || 0);
              // pairs [the other table's column, this one's]: a document number brings all its parts (9 Dec 2026)
              if (!best || rank > best.rank) best = { rank: rank, other: other, on: optPairs(o, mine === 'a'), o: o };
            });
          });
          var j = { table: cd.name, type: 'LEFT', from: best ? best.other : st.plan.base, on: best ? best.on : [] };
          st.plan.joins.push(j);
          st.msg = best ? '' : 'No known join for ' + cd.name + ': drag a field\'s dot onto the matching field in another table.';
          pos(cd.name);
          changed(true, 'Added ' + cd.name);
        });
      }).catch(function (err) { st.msg = 'Could not add ' + name + ': ' + (err && err.message ? err.message : err); render(); });
    }
    function removeTable(name) {
      if (same(name, st.plan.base)) {
        if (st.plan.joins.length) { st.msg = 'Remove the other tables first: everything joins to the first table.'; render(); return; }
        st.plan = emptyPlan(); st.cards = {}; st.build = null; changed(false, 'Removed ' + name); return;
      }
      if (st.plan.joins.some(function (j) { return same(j.from, name) && isJoined(j); })) { st.msg = 'Another table joins through ' + name + ': remove that one first.'; render(); return; }
      // a table that hung off this one but is NOT JOINED (nothing matched) does not hold it back: it waits under the first table
      // (17 Dec 2026, review)
      st.plan.joins.forEach(function (j) { if (same(j.from, name) && !same(j.table, name)) { j.from = st.plan.base; j.on = []; } });
      st.plan.joins = st.plan.joins.filter(function (j) { return !same(j.table, name); });
      var gone = st.plan.columns.filter(function (c) { return c.calc && calcUses(c, name); }).map(function (c) { return c.alias; });
      st.plan.columns = st.plan.columns.filter(function (c) { return !same(c.table, name) && !(c.calc && calcUses(c, name)); });
      // a calculation built on one that went goes too (a sum of totals, a band of an age)
      while (gone.length) {
        var next = st.plan.columns.filter(function (c) { return c.calc && calcUsesCalc(c, gone); }).map(function (c) { return c.alias; });
        st.plan.columns = st.plan.columns.filter(function (c) { return !(c.calc && calcUsesCalc(c, gone)); });
        gone = next;
      }
      st.plan.filters = st.plan.filters.filter(function (f) { return !same(f.table, name); });
      delete st.plan.layout[name];
      changed(true, 'Removed ' + name);
    }
    function toggleColumn(t, c) {
      if (isSelected(t, c)) {
        st.plan.columns = st.plan.columns.filter(function (x) { return !(same(x.table, t) && same(x.column, c) && !x.agg); });
        changed(true, 'Dropped ' + c); return;
      }
      var k = colCard(t, c);
      if (k && k.sens && !st.plan.sensitiveReason) { st.sens = { table: t, column: c, why: k.reason }; st.sensText = ''; render(); setTimeout(function () { var i = root.querySelector('.vbm-sens input'); if (i) i.focus(); }, 0); return; }
      st.plan.columns.push({ table: t, column: c, caption: k ? k.caption : '' });
      changed(true, 'Added ' + c);
    }
    function allowSensitive() {
      var why = (st.sensText || '').trim();
      if (!why || !st.sens) return;
      st.plan.sensitiveReason = why;
      // a rule on a sensitive column waits for the reason too (15-Dec-2026): it goes in now, as it was typed
      if (st.sens.filter) {
        var f = st.sens.filter;
        st.plan.filters.push(f);
        st.newFilter = { col: '', op: '=', value: '' };
        st.sens = null; st.sensText = '';
        changed(true, 'Rule: ' + f.column + ' ' + f.op + (NO_VALUE[f.op] ? '' : ' ' + f.value) + ' (sensitive, with your reason)');
        return;
      }
      var k = colCard(st.sens.table, st.sens.column);
      st.plan.columns.push({ table: st.sens.table, column: st.sens.column, caption: k ? k.caption : '' });
      var added = st.sens.column;
      st.sens = null; st.sensText = '';
      changed(true, 'Added ' + added + ' (sensitive, with your reason)');
    }
    function askReason(s) { st.sens = s; st.sensText = ''; render(); setTimeout(function () { var i = root.querySelector('.vbm-sens input'); if (i) i.focus(); }, 0); }

    // ---- a line per field (17 Dec 2026, the user's ask and picks): hover a field and drag its dot onto a field in another table.
    // While dragging, the fields that would make a good match light up green (the same name, or a join other views use); the one
    // under the pointer lights up stronger and a hint says what will happen. A part of the document number brings the other parts
    // (the user's pick). Empty space cancels. This replaces the 7 Dec drags (a join line onto a table, the dots on a card's edges).
    var fl = null, canvasEl = null;
    function joinOf(name) { return st.plan.joins.find(function (j) { return same(j.table, name); }) || null; }
    function hangsOff(t, anc) { var j = joinOf(t), n = 0; while (j && n++ < 10) { if (same(j.from, anc)) return true; j = joinOf(j.from); } return false; }
    function canon(name) { return tables().find(function (t) { return same(t, name); }) || name; }
    function orderJoins() {
      // each join after the one of the table it hangs off (the plan reads them in order)
      var placed = [st.plan.base], rest = st.plan.joins.slice(), out = [];
      while (rest.length) {
        var i = rest.findIndex(function (j) { return placed.some(function (p) { return same(p, j.from); }); });
        if (i < 0) { out = out.concat(rest); break; }
        out.push(rest[i]); placed.push(rest[i].table); rest.splice(i, 1);
      }
      st.plan.joins = out;
    }
    function rowEl(t, c) {
      var card = drawnCard(t);
      return card ? Array.prototype.find.call(card.querySelectorAll('label[data-name]'), function (r) { return same(r.getAttribute('data-name'), c); }) || null : null;
    }
    function rowClass(cls, list) {
      if (!canvasEl) return;
      Array.prototype.forEach.call(canvasEl.querySelectorAll('label.' + cls), function (r) { r.classList.remove(cls); });
      (list || []).forEach(function (tc) { var r = rowEl(tc[0], tc[1]); if (r) r.classList.add(cls); });
    }
    // where a field's line meets its card: the card's left or right edge, at the field's row (the row as drawn, scrolled with the card's
    // list; a field out of sight: the nearest edge of the list, and hidden = true)
    function rowAnchor(t, col) {
      var p = pos(t), el = drawnCard(t), w = el && el.offsetWidth ? el.offsetWidth : CARD_W, r = col ? rowEl(t, col) : null;
      if (!el || !r || !r.offsetParent) return { x: p.x, w: w, y: p.y + HEAD_H / 2, hidden: true };
      var body = r.parentNode, top = body.offsetTop, bot = top + body.clientHeight, y = r.offsetTop - body.scrollTop + r.offsetHeight / 2;
      var hidden = y < top + 2 || y > bot - 2;
      return { x: p.x, w: w, y: p.y + Math.max(top + 4, Math.min(bot - 4, y)), hidden: hidden };
    }
    // the join a match between field ac of table a and field bc of table b goes into: { j, pair [from's, table's], newFrom } | { err }
    function pairPlan(a, ac, b, bc) {
      var j = st.plan.joins.find(function (x) { return same(x.table, b) && same(parentOf(x), a); });
      if (j) return { j: j, pair: [ac, bc] };
      j = st.plan.joins.find(function (x) { return same(x.table, a) && same(parentOf(x), b); });
      if (j) return { j: j, pair: [bc, ac] };
      var jb = joinOf(b), ja = joinOf(a);
      if (jb && !isJoined(jb) && !hangsOff(a, b)) return { j: jb, newFrom: a, pair: [ac, bc] };
      if (ja && !isJoined(ja) && !hangsOff(b, a)) return { j: ja, newFrom: b, pair: [bc, ac] };
      var other = same(a, st.plan.base) ? b : same(b, st.plan.base) ? a : null;
      return { err: other ? other + ' already joins to ' + joinOf(other).from + '. To join it here instead, click one of its lines and take its matches away first.'
        : 'Both tables already join to other tables. To join ' + b + ' here instead, click one of its lines and take its matches away first.' };
    }
    function isMatched(j, pair) {
      if (!j) return false;
      return linePairs(j).some(function (lp) { return same(lp.p[0], pair[0]) && same(lp.p[1], pair[1]); }) || hasPair(j, pair);
    }
    // the fields on the other cards that make a good match for t.c: 'known' (a join other views use) or 'same' (the same name)
    function matchesFor(t, c) {
      var out = {};
      tables().forEach(function (o) {
        if (same(o, t)) return;
        var cd = st.cards[o.toUpperCase()];
        ((cd && cd.columns) || []).forEach(function (k) { if (same(k.name, c)) out[o.toUpperCase() + '|' + k.name.toUpperCase()] = 'same'; });
        var p = st.pairOpts[t.toUpperCase() + '|' + o.toUpperCase()] || st.pairOpts[o.toUpperCase() + '|' + t.toUpperCase()];
        if (!p) return;
        var mine = same(p.a, t) ? 'a' : 'b';
        (p.options || []).forEach(function (op) {
          optPairs(op, mine === 'a').forEach(function (pr) { if (same(pr[1], c)) out[o.toUpperCase() + '|' + String(pr[0]).toUpperCase()] = 'known'; });
        });
      });
      return out;
    }
    function fieldAt(cx, cy) {
      var el = document.elementFromPoint(cx, cy), card = el && el.closest ? el.closest('article[data-table]') : null;
      if (!card || !canvasEl || !canvasEl.contains(card)) return null;
      var row = el.closest('label[data-name]');
      return { t: card.getAttribute('data-table'), c: row ? row.getAttribute('data-name') : null };
    }
    function fieldTip(over) {
      if (!over || !over.c || same(over.t, fl.t)) return 'Drop on a field in another table - empty space cancels';
      var pl = pairPlan(fl.t, fl.c, over.t, over.c);
      if (pl.err) return 'Both tables already join to other tables';
      var words = aliasOf(fl.t) + '.' + fl.c + ' = ' + aliasOf(over.t) + '.' + over.c;
      if (companyOnly(pl) && !hasLine(pl)) return same(pl.pair[0], pl.pair[1]) ? pairWords(pl.pair) + ' comes by itself - drag the field that links the tables'
        : 'The program matches the company - drag the field that links the tables';
      if (!pl.newFrom && isMatched(pl.j, pl.pair)) return 'Already matched: ' + words;
      var a = docSplit(fl.c), b = docSplit(over.c);
      if (a && b && a.part === b.part && hasDocSet(fl.t, a.prefix) && hasDocSet(over.t, b.prefix))
        return 'Match ' + words + ' - the rest of the document number comes with it';
      return 'Match ' + words;
    }
    function fieldStart(e, t, c) {
      if (!canvasEl || isLive()) return;
      e.preventDefault(); e.stopPropagation();
      // the good matches light up - not the ones where a drop does nothing: already matched, a company field onto a company field, or
      // two tables that both join elsewhere already (17 Dec 2026: COMP_CODE lit up, inviting a drop that did nothing)
      var m = matchesFor(t, c), glow = Object.keys(m).map(function (k) { var s = k.split('|'); return [canon(s[0]), s[1]]; }).filter(function (tc) {
        var pl = pairPlan(t, c, tc[0], tc[1]);
        return !pl.err && !(companyOnly(pl) || (!pl.newFrom && isMatched(pl.j, pl.pair)));
      });
      fl = { t: t, c: c, el: e.currentTarget, over: null, line: null, tip: null, glow: glow };
      try { e.currentTarget.setPointerCapture(e.pointerId); } catch (x) { }
      hideHover(true);
      if (st.joinEdit !== null) { st.joinEdit = null; drawLines(); }
      rowClass('vbm-row-glow', fl.glow);
      rowClass('vbm-row-sel', [[t, c]]);
      fieldMove(e);
    }
    function fieldMove(e) {
      if (!fl || !canvasEl) return;
      var r = canvasEl.getBoundingClientRect(), x = e.clientX - r.left, y = e.clientY - r.top;
      var a = rowAnchor(fl.t, fl.c), sx = x < a.x + a.w / 2 ? a.x : a.x + a.w, sy = a.y, dx = x - sx, dy = y - sy;
      if (!fl.line) {
        fl.line = h('div', { 'aria-hidden': 'true', class: 'vbm-link-line', style: { position: 'absolute', zIndex: '12', height: '0', borderTop: '2px dashed ' + PURPLE, transformOrigin: '0 0', pointerEvents: 'none' } });
        fl.tip = h('div', { class: 'vbm-link-tip', role: 'status', style: { position: 'absolute', zIndex: '13', pointerEvents: 'none', padding: '4px 8px', borderRadius: '6px', background: INK, color: '#FFFFFF',
          fontSize: '11.5px', whiteSpace: 'nowrap', boxShadow: '0 4px 12px rgba(0,0,0,0.18)' } });
        canvasEl.appendChild(fl.line); canvasEl.appendChild(fl.tip);
      }
      fl.line.style.left = sx + 'px'; fl.line.style.top = sy + 'px';
      fl.line.style.width = Math.round(Math.sqrt(dx * dx + dy * dy)) + 'px';
      fl.line.style.transform = 'rotate(' + (Math.atan2(dy, dx) * 180 / Math.PI) + 'deg)';
      var hit = fieldAt(e.clientX, e.clientY), key = hit && hit.c ? hit.t + '|' + hit.c : '';
      if (key !== (fl.over ? fl.over.t + '|' + fl.over.c : '')) {
        fl.over = hit && hit.c ? hit : null;
        rowClass('vbm-row-over', fl.over && !same(fl.over.t, fl.t) ? [[fl.over.t, fl.over.c]] : []);
      }
      fl.tip.textContent = fieldTip(hit);
      // beside the pointer, on whichever side keeps it inside the visible map
      var mb = mapBox.getBoundingClientRect(), tw = fl.tip.offsetWidth || 0, th = fl.tip.offsetHeight || 0;
      fl.tip.style.left = Math.round(x + 14 + tw > mb.right - r.left - 8 ? x - 14 - tw : x + 14) + 'px';
      fl.tip.style.top = Math.round(y + 16 + th > mb.bottom - r.top - 8 ? y - 16 - th : y + 16) + 'px';
    }
    function fieldEnd(e) {
      if (!fl) return;
      var f = fl, hit = e.type === 'pointercancel' ? null : fieldAt(e.clientX, e.clientY);
      try { f.el.releasePointerCapture(e.pointerId); } catch (x) { }
      cancelField();
      if (!hit || !hit.c || same(hit.t, f.t)) { drawLines(); return; }
      matchFields(f.t, f.c, canon(hit.t), hit.c);
    }
    // a field drag ends without a match: its dashed line, its hint and the lit fields go (also when the map is drawn again in the
    // middle of it - a drag left open kept the lines' hover and clicks off; 17 Dec 2026, review)
    function cancelField() {
      var f = fl;
      fl = null;
      if (!f) return;
      if (f.line && f.line.parentNode) f.line.parentNode.removeChild(f.line);
      if (f.tip && f.tip.parentNode) f.tip.parentNode.removeChild(f.tip);
      rowClass('vbm-row-glow', []); rowClass('vbm-row-over', []); rowClass('vbm-row-sel', []);
    }
    // the words for a pair: "COMP_CODE", or "ORG_UNIT = ORG_UNIT_CODE"
    function pairWords(p) { return same(p[0], p[1]) ? p[0] : p[0] + ' = ' + p[1]; }
    // a drop of a company field onto a company field (COMP_CODE = COMP_CODE, COMP_CODE = REF_COMP_CODE...): that is no join - it would
    // pair every row with every row of the same company - and the program matches the company by itself: COMP_CODE with the first
    // real field (17 Dec 2026, the user: "go back to the old rule"), REF_COMP_CODE with the document number it belongs to
    function companyOnly(pl) { return !!pl && !!pl.j && companyPair(pl.pair); }
    // the drop's pair is a line on the map already (a joined table's COMP_CODE line): "matched already" rather than "comes by itself"
    function hasLine(pl) { return !pl.newFrom && linePairs(pl.j).some(function (lp) { return same(lp.p[0], pl.pair[0]) && same(lp.p[1], pl.pair[1]); }); }
    function companyWords(p) {
      return same(p[0], p[1]) ? pairWords(p) + ' comes by itself after you match the field that links the tables. Drag that field instead (a code or a number).'
        : pairWords(p) + ' is no join on its own: the program matches the company by itself (REF_COMP_CODE comes with its document number). Drag the field that links the tables instead (a code or a number).';
    }
    function matchFields(a, ac, b, bc) {
      var pl = pairPlan(a, ac, b, bc);
      if (pl.err) { toast(pl.err); drawLines(); return; }
      // nothing is saved: a table is joined by the field that links it, and the company comes with that field
      if (companyOnly(pl) && !hasLine(pl)) { toast(companyWords(pl.pair)); drawLines(); return; }
      if (!pl.newFrom && isMatched(pl.j, pl.pair)) { toast(pairWords(pl.pair) + ' is matched already.'); drawLines(); return; }
      var fromT = pl.newFrom ? canon(pl.newFrom) : parentOf(pl.j);
      var add = withDocParts(fromT, pl.j.table, [pl.pair]);
      if (pl.newFrom) { pl.j.from = fromT; pl.j.on = []; orderJoins(); }
      else if (!pl.j.from) { pl.j.from = fromT; orderJoins(); }   // a table with no "from" yet joins the table it was matched to
      var fresh = add.filter(function (q) { return !hasPair(pl.j, q) && !isMatched(pl.j, q); });
      if (!fresh.length) { drawLines(); return; }
      pl.j.on = (pl.j.on || []).concat(fresh.map(function (q) { return [q[0], q[1]]; }));
      st.msg = ''; st.joinEdit = null; st.joinOpts = {};
      changed(true, 'Matched ' + aliasOf(pl.j.from) + '.' + pl.pair[0] + ' = ' + aliasOf(pl.j.table) + '.' + pl.pair[1]);
      var more = fresh.filter(function (q) { return !(same(q[0], pl.pair[0]) && same(q[1], pl.pair[1])); });
      if (more.length) toast(pl.j.table + ' is now also matched on ' + more.map(function (q) { return q[0] === q[1] ? q[0] : q[0] + ' = ' + q[1]; }).join(' and ') + ': one document number goes together.');
    }
    // a part of a document number added (by a drag or in the join box) brings the other parts - and for a number reached through REF_
    // fields its company match - when both tables have the whole number (17 Dec 2026, the user's pick: "all 3 come")
    function withDocParts(fromT, toT, pairs) {
      var out = pairs.map(function (q) { return [q[0], q[1]]; });
      var has = function (q) { return out.some(function (o) { return same(o[0], q[0]) && same(o[1], q[1]); }); };
      pairs.forEach(function (q) {
        var da = docSplit(q[0]), db = docSplit(q[1]);
        if (!da || !db || da.part !== db.part || !hasDocSet(fromT, da.prefix) || !hasDocSet(toT, db.prefix)) return;
        DOC_PARTS.forEach(function (x) { var n = [da.prefix + x, db.prefix + x]; if (!has(n)) out.push(n); });
        var co = [da.prefix + 'COMP_CODE', db.prefix + 'COMP_CODE'];
        if ((da.prefix || db.prefix) && colCard(fromT, co[0]) && colCard(toT, co[1]) && !has(co)) out.unshift(co);
      });
      return out;
    }
    // take one matched pair away, in the join box (17 Dec 2026, the user: "in SSMS I can delete one by one" - a part of the document
    // number too, and the message says rows can repeat). When nothing but the company is left, the table is not joined any more: its
    // lines go (COMP_CODE too), its card says NOT JOINED, and its join box stays open to add a pair (Undo brings the lines back)
    function removePair(j, p, kind) {
      var words = p[0] + ' = ' + p[1];
      j.on = (j.on || []).filter(function (o) { return !(same(o[0], p[0]) && same(o[1], p[1])); });
      // the last part of a number reached through REF_ fields: its company match (REF_COMP_CODE = COMP_CODE) goes with it - left
      // alone it would join on the company only (17 Dec 2026, review)
      var da = docSplit(p[0]), db = docSplit(p[1]);
      if (da && db && (da.prefix || db.prefix) && !j.on.some(function (o) { var a = docSplit(o[0]), b = docSplit(o[1]); return a && b && a.prefix === da.prefix && b.prefix === db.prefix; }))
        j.on = j.on.filter(function (o) { return !(same(o[0], da.prefix + 'COMP_CODE') && same(o[1], db.prefix + 'COMP_CODE')); });
      changed(true, 'Join with ' + j.table + ': took away ' + words);
      if (!isJoined(j)) toast('Took away ' + words + '. Nothing else is matched, so ' + j.table + ' is not joined now.', true);
      else if (kind === 'doc') toast('Took away ' + words + '. The document number is not whole now, so rows can repeat.', true);
    }

    // ---- drag a card by its header (pointer captured; the lines follow every frame)
    function dragStart(e, name) {
      if (e.target.closest && e.target.closest('button')) return;
      hideHover(true);
      var p = pos(name);
      drag = { name: name, ox: e.clientX - p.x, oy: e.clientY - p.y, raf: 0, nx: p.x, ny: p.y, el: e.currentTarget.parentNode };
      try { e.currentTarget.setPointerCapture(e.pointerId); } catch (x) { }
      e.preventDefault();
    }
    function dragMove(e) {
      if (!drag) return;
      drag.nx = Math.max(4, Math.round(e.clientX - drag.ox)); drag.ny = Math.max(48, Math.round(e.clientY - drag.oy));
      if (drag.raf) return;
      drag.raf = requestAnimationFrame(function () {
        drag.raf = 0;
        st.plan.layout[drag.name] = { x: drag.nx, y: drag.ny };
        drag.el.style.left = drag.nx + 'px'; drag.el.style.top = drag.ny + 'px';
        drawLines();
      });
    }
    function dragEnd(e) {
      if (!drag) return;
      try { e.currentTarget.releasePointerCapture(e.pointerId); } catch (x) { }
      if (drag.raf) cancelAnimationFrame(drag.raf);
      st.plan.layout[drag.name] = { x: drag.nx, y: drag.ny };
      drag = null;
      listeners.forEach(function (fn) { try { fn(clone(st.plan)); } catch (x) { } });   // moved: saved with the plan, no rebuild
      render();
    }

    // ---- rendering
    var linesLayer = null, pillsLayer = null, fadeLines = null;
    function render() { renderMap(); renderSide(); }

    function renderMap() {
      // typing in "+ Add table" while the map is drawn again: the box keeps the focus and the caret
      var act = document.activeElement, addFocus = act && act.classList && act.classList.contains('vbm-add-q') && mapBox.contains(act)
        ? { s: act.selectionStart, e: act.selectionEnd } : null;
      // drawn again in the middle of a drag (the check came back, AI Pal's draft): the drag ends here - what it holds is drawn anew
      cancelField();
      if (drag) { if (drag.raf) cancelAnimationFrame(drag.raf); drag = null; }
      var keyPlace = focusPlace();                           // the keyboard's place among the lines and the join box
      mapBox.innerHTML = '';
      // above the message over the map (7): the "+ Add table" box that opens from this bar is never covered by it
      var bar = h('div', { style: { position: 'sticky', top: '0', left: '0', zIndex: '8', display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px', padding: '8px 10px', background: 'rgba(255,255,255,0.94)', borderBottom: '1px solid #EEF0F5' } },
        h('span', { style: { fontSize: '13px', fontWeight: '700', color: INK } }, 'Map'),
        h('span', { class: 'vbm-map-hint', style: { fontSize: '12px', color: MUTED } }, isLive() ? 'Live: this view is in the database and in Adhoc Query. The design cannot change here; the cards can still be moved. Its filter boxes can change on the Columns tab.' +
            (typeof api.unpublish === 'function' ? ' To change more, Unpublish it (top right).' : '')
          : st.plan.base ? tables().length + ' table' + (tables().length === 1 ? '' : 's') + ' - drag a card by its title; drag a field\'s dot onto a field in another table to match them; click a line to change its join' : 'Start with a table: + Add table, or ask AI Pal'),
        h('span', { style: { flex: '1' } }),
        st.msg ? h('span', { role: 'status', style: { fontSize: '12px', color: '#6B4F00', background: AMBER_BG, padding: '3px 8px', borderRadius: '4px' } }, st.msg) : null,
        // AI Pal was closed (or is not beside the map yet): one press brings it back
        ai.available && !ai.open && typeof options.onAskAi === 'function'
          ? h('span', { 'data-vbm-ok': '1' }, btn('Ask AI Pal', function () { options.onAskAi(); }, { title: 'Open AI Pal beside the map', label: 'Ask AI Pal', style: { borderColor: PURPLE, color: PURPLE } })) : null,
        addButton());
      mapBox.appendChild(bar);
      // a standing notice from the screen (e.g. the sign-in is not an administrator's, so the server will refuse)
      if (options.notice) mapBox.appendChild(h('div', { class: 'vbm-notice', role: 'note', style: { margin: '8px 10px 0', padding: '8px 12px', background: AMBER_BG, border: '1px solid #E5C78A', borderRadius: '6px', fontSize: '12.5px', color: '#6B4F00' } }, options.notice));
      if (st.sens) mapBox.appendChild(sensBar());
      mapBox.appendChild(toastWrap);                                  // the message over the map (kept, not drawn again)
      if (addFocus) { var q2 = mapBox.querySelector('.vbm-add-q'); if (q2) { q2.focus(); try { q2.setSelectionRange(addFocus.s, addFocus.e); } catch (x) { } } }

      var w = 0, hgt = 0;
      // room under the lowest card for the key in the corner: scrolled to the end, nothing is under the key (17 Dec 2026, review)
      tables().forEach(function (t, i) { var p = pos(t, i); w = Math.max(w, p.x + CARD_W + 40); hgt = Math.max(hgt, p.y + cardHeight(t) + 160); });
      var canvas = h('div', { style: { position: 'relative', minWidth: Math.max(w, 600) + 'px', minHeight: Math.max(hgt, 520) + 'px' } });
      if (st.drawing) {
        // drawn in one go: while the cards are being read there is only this line, never half-made cards
        canvas.appendChild(h('div', { class: 'vbm-fade vbm-drawing', role: 'status', style: { position: 'absolute', left: '0', right: '0', top: '140px', display: 'flex', justifyContent: 'center' } },
          h('div', { style: { display: 'flex', alignItems: 'center', gap: '10px', padding: '10px 16px', border: '1px solid ' + LINE, borderRadius: '8px', background: '#FFFFFF', fontSize: '13px', color: INK, boxShadow: '0 2px 8px rgba(0,0,0,0.06)' } },
            h('span', { class: 'vbm-spin', 'aria-hidden': 'true', style: { display: 'inline-block', width: '14px', height: '14px', boxSizing: 'border-box', border: '2px solid #E5DAEE', borderTopColor: PURPLE, borderRadius: '50%' } }),
            'Drawing the map…')));
        mapBox.appendChild(canvas);
        linesLayer = null; pillsLayer = null;
        return;
      }
      if (!st.plan.base) {
        canvas.appendChild(h('div', { style: { position: 'absolute', left: '0', right: '0', top: '120px', textAlign: 'center', color: MUTED, fontSize: '14px' } },
          h('div', { style: { fontWeight: '700', color: INK, marginBottom: '6px' } }, 'Nothing on the map yet'),
          h('div', null, ai.docked ? 'Ask AI Pal on the left for the view you need: its draft appears here.'
                                   : 'Ask AI Pal for the view you need and press Open on the map under its draft.'),
          h('div', { style: { marginTop: '2px' } }, 'Or press + Add table: good places to start show straight away.')));
      }
      linesLayer = h('div', { style: { position: 'absolute', left: '0', top: '0', right: '0', bottom: '0', pointerEvents: 'none' } });
      pillsLayer = h('div', { style: { position: 'absolute', left: '0', top: '0' } });
      canvasEl = canvas;
      canvas.appendChild(linesLayer);
      // the tables new on the map rise in one after another, their join lines follow - once, on this drawing
      var fresh = st.fresh || [];
      st.fresh = null;
      tables().forEach(function (t) {
        var card = cardEl(t), k = fresh.findIndex(function (f) { return same(f, t); });
        if (k >= 0) { card.classList.add('vbm-in'); card.style.animationDelay = (k * 90) + 'ms'; }
        canvas.appendChild(card);
      });
      canvas.appendChild(pillsLayer);
      mapBox.appendChild(canvas);
      fadeLines = fresh.length ? { names: fresh, delay: fresh.length * 90 + 120 } : null;
      drawLines();
      fadeLines = null;
      focusBack(keyPlace);
      loadPairOpts();
      if (st.plan.base) { mapBox.appendChild(keyBox()); placeKey(); }   // the key in the map's corner (17 Dec 2026)
      lockDom(mapBox);                                       // a live design: the map's controls are off (7 Dec 2026)
    }

    // the key (17 Dec 2026, the user's pick: a small box in the map's corner): what the circle on every line and a bold field name
    // mean. It stays in the visible bottom-left corner of the map while the map scrolls or changes size
    function keyBox() {
      var icon = function (type) {
        var s = vennIcon(type);
        return h('span', { style: { display: 'inline-flex', justifyContent: 'center', width: '24px', flexShrink: '0' } }, s);
      };
      var row = function (mark, name, words) {
        return h('div', { style: { display: 'flex', alignItems: 'center', gap: '6px', whiteSpace: 'nowrap' } }, mark, h('span', null, h('b', null, name), words));
      };
      // clicks go through it to whatever is under it (a card's "+ more columns", a line)
      return h('div', { class: 'vbm-key', role: 'note', 'aria-label': 'Key to the map', style: { position: 'absolute', left: '10px', top: '0', zIndex: '6', pointerEvents: 'none',
          display: 'flex', flexDirection: 'column', gap: '3px', padding: '6px 10px 6px 6px', background: 'rgba(255,255,255,0.96)', border: '1px solid ' + LINE,
          borderRadius: '8px', boxShadow: '0 2px 8px rgba(0,0,0,0.06)', fontSize: '11.5px', color: INK } },
        row(icon('LEFT'), 'LEFT JOIN', ': every row of the table on the filled side'),
        row(icon('INNER'), 'INNER JOIN', ': only the rows found in both tables'),
        row(h('span', { class: 'vbm-key-name', 'aria-hidden': 'true', style: { width: '24px', flexShrink: '0', textAlign: 'center', fontFamily: "Consolas, 'Courier New', monospace",
          fontSize: '11.5px', fontWeight: '700' } }, 'ABC'), 'Bold name', ': a key field'));
    }
    // the map grows with its tables, so the page may scroll rather than the map: the key sits 10 px above the lower of the map's bottom
    // and the window's bottom, and follows any scroll (the map's own, the page's) and any change of size
    // (the listeners and the watcher are let go in destroy: the screen makes a new map on every drawing)
    var keyRaf = 0, keyLater = null, keyWatch = null;
    function placeKey() {
      if (!keyLater) {
        keyLater = function () { if (!keyRaf && !dead) keyRaf = requestAnimationFrame(function () { keyRaf = 0; placeKey(); }); };
        document.addEventListener('scroll', keyLater, true);
        window.addEventListener('resize', keyLater);
        if (window.ResizeObserver) { keyWatch = new ResizeObserver(keyLater); keyWatch.observe(mapBox); }
      }
      var k = mapBox.querySelector('.vbm-key');
      if (!k) return;
      var r = mapBox.getBoundingClientRect(), inTop = r.top + mapBox.clientTop;
      var seen = Math.min(inTop + mapBox.clientHeight, window.innerHeight || document.documentElement.clientHeight);
      k.style.left = (mapBox.scrollLeft + 10) + 'px';
      k.style.top = Math.max(0, mapBox.scrollTop + (seen - inTop) - k.offsetHeight - 10) + 'px';
    }

    // "+ Add table" (4 Dec 2026, the user's ask): what joins to the map shows as soon as the box opens (an empty map: good places to
    // start); typing narrows that list at once, and from three letters on the whole catalogue is searched as the user types (no Enter)
    var addList = null, addTimer = 0, searchSeq = 0;
    function addButton() {
      var wrap = h('span', { style: { position: 'relative' } });
      wrap.appendChild(btn('+ Add table', toggleAdd, { label: 'Add a table', disabled: tables().length >= 8 }));
      if (!st.addOpen) { addList = null; return wrap; }
      var input = h('input', { value: st.addQ, placeholder: 'Search in words, e.g. department, bank, leave type', 'aria-label': 'Search tables', class: 'vbm-add-q',
        style: { width: '100%', height: '32px', padding: '0 8px', border: '1px solid ' + PURPLE, borderRadius: '4px', fontSize: '13px', boxSizing: 'border-box' },
        onInput: function (e) { typed(e.target.value); },
        onKeydown: function (e) {
          if (e.key === 'Enter' && e.target.value.trim()) { clearTimeout(addTimer); search(e.target.value); }
          if (e.key === 'Escape') { st.addOpen = false; render(); }
        } });
      addList = h('div', { class: 'vbm-add-list', style: { maxHeight: '340px', overflow: 'auto' } });
      renderAddList();
      wrap.appendChild(h('div', { class: 'vbm-add', role: 'dialog', 'aria-label': 'Add a table', style: { position: 'absolute', top: 'calc(100% + 6px)', right: '0', zIndex: '20', width: '400px', maxWidth: 'calc(100vw - 40px)', padding: '10px', boxSizing: 'border-box', background: '#FFFFFF', border: '1px solid #E0E0E0', borderRadius: '6px', boxShadow: '0 6px 20px rgba(0,0,0,0.12)' } },
        input, addList));
      return wrap;
    }
    function toggleAdd() {
      st.addOpen = !st.addOpen;
      if (st.addOpen) { st.addQ = ''; st.addResults = []; st.addError = ''; st.addBusy = false; loadSuggestions(); }
      render();
      if (st.addOpen) setTimeout(function () { var i = root.querySelector('.vbm-add-q'); if (i) i.focus(); }, 0);
    }
    function loadSuggestions() {
      var key = tables().join(',').toUpperCase();
      if (typeof api.neighbours !== 'function' || (st.addSuggKey === key && st.addSugg)) return;
      st.addSuggKey = key; st.addSugg = null; st.addSuggBusy = true;
      Promise.resolve(api.neighbours(tables())).then(function (items) {
        if (st.addSuggKey !== key) return;
        st.addSugg = items || []; st.addSuggBusy = false; renderAddList();
      }, function (err) {
        if (st.addSuggKey !== key) return;
        // refused (not an administrator's sign-in) or the connection dropped: say why, and ask again the next time the box opens
        st.addSugg = []; st.addSuggBusy = false; st.addSuggKey = ''; st.addError = (err && err.message) || ''; renderAddList();
      });
    }
    function typed(q) {
      st.addQ = q; st.addError = '';
      clearTimeout(addTimer);
      if (q.trim().length >= 3) { st.addBusy = true; addTimer = setTimeout(function () { search(q); }, 250); }
      else { searchSeq++; st.addBusy = false; st.addResults = []; }
      renderAddList();
    }
    function search(q) {
      var seq = ++searchSeq;
      st.addQ = q; st.addBusy = true; st.addError = ''; renderAddList();
      Promise.resolve(api.search(q)).then(function (res) { if (seq !== searchSeq) return; st.addBusy = false; st.addResults = res || []; renderAddList(); },
        // a search that could not run (the server refused it, the connection dropped) says so - it is not "nothing matches"
        function (err) { if (seq !== searchSeq) return; st.addBusy = false; st.addResults = []; st.addError = (err && err.message) || 'The search could not run.'; renderAddList(); });
    }
    // only the list under the box is drawn again while the user types: the box keeps its focus and caret
    function renderAddList() {
      if (!addList) return;
      addList.innerHTML = '';
      var q = (st.addQ || '').trim(), onMap = tables(), empty = !st.plan.base;
      var line = function (text, color) { addList.appendChild(h('div', { style: { padding: '6px 4px', color: color || MUTED, fontSize: '12px' } }, text)); };
      var sugg = (st.addSugg || []).filter(function (s) { return !onMap.some(function (t) { return same(t, s.name); }); });
      var joinOf = function (name) { return sugg.find(function (s) { return s.via && same(s.name, name); }); };
      var items, heading;
      if (q.length < 3) {
        if (!st.addSugg && st.addSuggBusy) { line(empty ? 'Finding good places to start...' : 'Finding the tables that join to your map...'); return; }
        var words = q.toLowerCase().split(/[^a-z0-9_]+/).filter(Boolean);
        items = !words.length ? sugg : sugg.filter(function (s) {
          var hay = (s.name.replace(/_/g, ' ') + ' ' + (s.caption || '') + ' ' + (s.purpose || '')).toLowerCase().split(/[^a-z0-9]+/);
          return words.every(function (w) { return s.name.toLowerCase().indexOf(w) >= 0 || hay.some(function (x) { return x.indexOf(w) === 0; }); });
        });
        heading = words.length ? 'MATCHES' : empty ? 'GOOD PLACES TO START' : 'TABLES THAT JOIN TO YOUR MAP';
      } else {
        // the catalogue's matches: the ones that join to the map first, else in the search's own order
        items = (st.addResults || []).slice().sort(function (a, b) { return (joinOf(b.name) ? 1 : 0) - (joinOf(a.name) ? 1 : 0); });
        heading = 'MATCHES AS YOU TYPE';
      }
      if (st.addBusy) line('Searching...');
      if (items.length) addList.appendChild(h('div', { class: 'vbm-add-head', style: { margin: '8px 2px 2px', fontSize: '10.5px', fontWeight: '700', letterSpacing: '0.5px', color: MUTED } }, heading));
      items.slice(0, 12).forEach(function (r) {
        var nb = joinOf(r.name), here = onMap.some(function (t) { return same(t, r.name); }), tags = [];
        if (nb && !here) tags.push(h('div', { class: 'vbm-add-join', style: { color: '#2F6F3E', fontSize: '11px' } }, 'Joins your map on ' + (same(nb.viaCol, nb.col) ? nb.col : nb.viaCol + ' = ' + nb.col) + ' (' + aliasOf(nb.via) + ')'));
        if (r.purpose) tags.push(h('div', { style: { color: MUTED, fontSize: '11px' } }, r.purpose.length > 120 ? r.purpose.slice(0, 117) + '...' : r.purpose));
        if (r.stale) tags.push(h('div', { style: { color: RED, fontSize: '11px' } }, r.age));
        else if (r.kind) tags.push(h('div', { style: { color: '#6B4F00', fontSize: '11px' } }, 'covers ' + r.kind + ' only'));
        addList.appendChild(h('div', { class: 'vbm-add-item', style: { display: 'flex', alignItems: 'center', gap: '8px', padding: '6px 4px', borderTop: '1px solid #F0F0F0', fontSize: '12px' } },
          h('div', { style: { flex: '1', minWidth: '0' } },
            mono(r.name, { fontWeight: '700', color: INK }),
            h('div', { style: { color: MUTED } }, (r.caption || '').toLowerCase() + (r.rows != null ? ' - ' + Number(r.rows).toLocaleString() + ' rows' : '')),
            tags),
          here ? h('span', { style: { fontSize: '11px', color: MUTED, whiteSpace: 'nowrap' } }, 'On the map')
               : btn(empty ? 'Start with it' : 'Add', function () { addTable(r.name); }, { primary: true, label: (empty ? 'Start with ' : 'Add ') + r.name })));
      });
      if (st.addError) addList.appendChild(h('div', { role: 'alert', style: { padding: '6px 4px', color: RED, fontSize: '12px' } }, st.addError));
      else if (!items.length && !st.addBusy)
        line(q.length >= 3 ? 'Nothing matches those words.' : q ? 'None of these match: keep typing to search the whole catalogue.'
             : empty ? 'Type a few words to search the catalogue.' : 'No known joins yet: type a few words to search.');
    }

    function sensBar() {
      var input = h('input', { value: st.sensText, placeholder: 'Reason, e.g. payroll file for the bank', 'aria-label': 'Reason for the sensitive column',
        style: { flex: '1 1 220px', height: '30px', padding: '0 8px', border: '1px solid #E5C78A', borderRadius: '4px', fontSize: '13px' },
        onInput: function (e) { st.sensText = e.target.value; var b = root.querySelector('.vbm-sens .vbm-allow'); if (b) b.disabled = !e.target.value.trim(); },
        onKeydown: function (e) { if (e.key === 'Enter') allowSensitive(); } });
      var allow = btn(st.sens.filter ? 'Add the rule' : 'Include it', allowSensitive, { primary: true, disabled: !st.sensText.trim() });
      allow.className = 'vbm-allow';
      var ask = st.sens.filter ? '). Which rows come back depends on it, so a rule on it needs a reason too. Why does this view need it? The reason is kept with the view.'
                               : '). Why does this view need it? The reason is kept with the view.';
      return h('div', { class: 'vbm-sens', role: 'dialog', 'aria-label': 'Reason for a sensitive column', style: { position: 'sticky', top: '48px', zIndex: '6', display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px', margin: '8px 10px 0', padding: '8px 12px', background: AMBER_BG, border: '1px solid #E5C78A', borderRadius: '6px', fontSize: '12.5px' } },
        h('span', { style: { color: '#6B4F00' } }, h('b', null, st.sens.column), ' is sensitive (' + (st.sens.why || 'personal data') + ask),
        input, allow, btn('Cancel', function () { st.sens = null; render(); }));
    }

    // A draft from AI Pal goes on the map straight away (4 Dec 2026, the user's ask: no "Replace the map?" question first). It is a new
    // draft on top of the ones before, so Undo - in the message over the map, or beside "Draft n of n" - brings back what was there.
    function offerPlan(plan, done) {
      var p = clone(plan || {}), had = !!st.plan.base, sameOne = had && same(st.plan.base, p.base);
      var finish = function () { if (typeof done === 'function') { try { done(); } catch (x) { } } };
      // a live design does not change (7 Dec 2026): AI Pal's draft stays in the chat
      if (isLive()) { toast('This view is live, so AI Pal’s draft was not put on the map. For a different view, start a new design.'); return Promise.resolve(); }
      if (had && JSON.stringify(planForBuild()) === JSON.stringify(Object.assign(emptyPlan(), clone(p), { layout: undefined }))) {
        toast('This draft is on the map already.'); finish(); return Promise.resolve();
      }
      var what = sameOne ? changeWords(st.plan, p) : '';
      var note = !had ? 'AI Pal’s draft' + (p.name ? ': ' + p.name : '')
               : sameOne ? 'AI Pal’s change' + (what ? ': ' + what : (p.name ? ': ' + p.name : ''))
               : 'Replaced by AI Pal’s draft' + (p.name ? ': ' + p.name : '');
      return usePlan(p, note).then(function () {
        if (had) toast((sameOne ? 'AI Pal changed the map' : 'AI Pal’s draft took the place of the design on the map') + ' (Draft ' + st.versions.length + ').', true);
        finish();
      });
    }
    // in a few words, what a draft changes in the design (for the drafts list): "added ORG_UNIT_DESC, dropped LEAV_BAL_YR"
    function changeWords(a, b) {
      var key = function (c) { return c.calc ? ('CALC|' + (c.alias || '')).toUpperCase() : ((c.table || '') + '.' + c.column + '|' + (c.agg || '') + '|' + (c.part || '')).toUpperCase(); };
      var name = function (c, count) { return c.calc ? c.alias : c.column === '*' ? count : c.column; };
      var ka = (a.columns || []).map(key), kb = (b.columns || []).map(key), out = [];
      (b.columns || []).forEach(function (c, i) { if (ka.indexOf(kb[i]) < 0) out.push('added ' + name(c, 'a count')); });
      (a.columns || []).forEach(function (c, i) { if (kb.indexOf(ka[i]) < 0) out.push('dropped ' + name(c, 'the count')); });
      if (JSON.stringify(a.filters || []) !== JSON.stringify(b.filters || [])) out.push('changed the filters');
      return out.length > 3 ? out.slice(0, 3).join(', ') + '…' : out.join(', ');
    }

    // ---- a short message over the top of the map (AI Pal changed it, a new chat...): it goes by itself after a few seconds
    var toastWrap = h('div', { class: 'vbm-toast-wrap', style: { position: 'sticky', top: '52px', left: '0', zIndex: '7', height: '0', display: 'flex', alignItems: 'flex-start', justifyContent: 'center', pointerEvents: 'none' } });
    var toastTimer = 0;
    function toast(text, withUndo) {
      clearTimeout(toastTimer);
      // at: the draft the message is about - its Undo takes back that change only, so it goes once another draft comes (17 Dec 2026, review)
      st.toast = text ? { text: String(text), undo: !!withUndo, at: st.versions.length } : null;
      renderToast();
      if (st.toast) toastTimer = setTimeout(function () { st.toast = null; renderToast(); }, withUndo ? 9000 : 6000);
    }
    function toastUndo() { return !!st.toast && st.toast.undo && st.versions.length > 1 && st.versions.length === st.toast.at; }
    function renderToast() {
      toastWrap.innerHTML = '';
      if (!st.toast) return;
      st.toast.shown = toastUndo();
      var box = h('div', { class: 'vbm-in vbm-toast', role: 'status', style: { pointerEvents: 'auto', display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '10px', maxWidth: 'calc(100% - 20px)', boxSizing: 'border-box', marginTop: '4px', padding: '6px 6px 6px 14px', borderRadius: '8px', background: INK, color: '#FFFFFF', fontSize: '12.5px', boxShadow: '0 6px 18px rgba(0,0,0,0.18)' } },
        h('span', null, st.toast.text));
      if (st.toast.shown)
        box.appendChild(btn('Undo', function () { undo(); toast('Back to Draft ' + st.versions.length + '.'); },
          { label: 'Undo the change', style: { height: '26px', border: '1px solid rgba(255,255,255,0.7)', background: 'transparent', color: '#FFFFFF' } }));
      var x = btn('×', function () { toast(null); }, { label: 'Close the message', style: { width: '26px', height: '26px', padding: '0', border: 'none', background: 'transparent', color: '#FFFFFF', fontSize: '16px' } });
      x.setAttribute('data-vbm-ok', '1');
      box.appendChild(x);
      toastWrap.appendChild(box);
    }

    function cardEl(name) {
      var cd = st.cards[name.toUpperCase()] || { name: name, columns: [] };
      var p = pos(name), isBase = same(name, st.plan.base), jn = joinOf(name), unjoined = !isBase && !!jn && !isJoined(jn);   // no field matched = not joined (17 Dec 2026)
      var head = h('div', { title: 'Drag to move this table', style: { display: 'flex', alignItems: 'center', gap: '6px', padding: '6px 8px', height: HEAD_H + 'px', boxSizing: 'border-box', borderBottom: '1px solid #EEF0F5', background: '#F7F3FA', cursor: 'grab', touchAction: 'none' },
        onPointerdown: function (e) { dragStart(e, name); }, onPointermove: dragMove, onPointerup: dragEnd, onPointercancel: dragEnd },
        h('span', { style: { flexShrink: '0', width: '22px', height: '22px', display: 'grid', placeItems: 'center', borderRadius: '50%', background: PURPLE, color: '#FFFFFF', fontSize: '11px', fontWeight: '700' } }, aliasOf(name)),
        h('span', { style: { flex: '1', minWidth: '0', display: 'flex', flexDirection: 'column' } },
          mono(cd.name, { fontWeight: '700', color: INK, whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }),
          h('span', { style: { fontSize: '11px', color: cd.stale ? RED : MUTED, whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' } }, cd.stale ? cd.age : (cd.purpose || (cd.caption || '').toLowerCase()))),
        h('span', { style: { flexShrink: '0', padding: '1px 6px', borderRadius: '4px', background: cd.secure ? '#E7F5EC' : '#EEF0F5', color: cd.secure ? '#2F6F3E' : MUTED, fontSize: '10px', fontWeight: '700' } }, cd.secure ? 'SECURE' : (cd.type || '').toUpperCase()),
        unjoined ? h('span', { class: 'vbm-unjoined', title: 'Not joined to any table: drag a field\'s dot onto a field in another table',
          style: { flexShrink: '0', padding: '1px 6px', borderRadius: '4px', background: '#FDECEA', color: RED, fontSize: '10px', fontWeight: '700', whiteSpace: 'nowrap' } }, 'NOT JOINED') : null,
        btn('×', function () { removeTable(name); }, { label: 'Remove ' + name, title: isBase ? 'Remove (the first table goes last)' : 'Remove from the view', style: { width: '24px', height: '24px', padding: '0', border: 'none', background: 'transparent', fontSize: '16px', color: MUTED } }));
      var ranked = fieldRanks(name), cols = ranked.map(function (x) { return x.k; });
      var keep = Math.max(SHOW, ranked.filter(function (x) { return x.r < 300; }).length);
      var expanded = !!st.expanded[name];
      // the list scrolled (an opened card): the lines follow their fields
      var body = h('div', { onScroll: function () { if (!body._raf) body._raf = requestAnimationFrame(function () { body._raf = 0; drawLines(); }); },
        style: { maxHeight: expanded ? (14 * ROW_H + 34) + 'px' : 'none', overflow: expanded ? 'auto' : 'hidden' } });
      if (expanded && cols.length > SHOW) {
        var f = h('input', { placeholder: 'Find a column', 'aria-label': 'Find a column in ' + name, value: st.expanded[name + ':q'] || '', 'data-vbm-ok': '1',
          style: { width: 'calc(100% - 16px)', margin: '4px 8px', height: '24px', padding: '0 6px', border: '1px solid #E0E0E0', borderRadius: '4px', fontSize: '12px', boxSizing: 'border-box' },
          onInput: function (e) { st.expanded[name + ':q'] = e.target.value; filterRows(body, e.target.value); drawLines(); } });
        body.appendChild(f);
      }
      var shown = expanded ? cols : cols.slice(0, keep);
      shown.forEach(function (k) { body.appendChild(rowFor(name, k)); });
      if (expanded && st.expanded[name + ':q']) filterRows(body, st.expanded[name + ':q']);   // keep the column search after a redraw
      var card = h('article', { 'aria-label': name, 'data-table': name,
        style: { position: 'absolute', left: p.x + 'px', top: p.y + 'px', zIndex: '3', width: CARD_W + 'px', background: '#FFFFFF', border: unjoined ? '1px dashed ' + RED : '1px solid ' + (isBase ? PURPLE : '#DCD3E3'), borderRadius: '8px', boxShadow: '0 2px 8px rgba(59,37,71,0.10)', overflow: 'hidden' } },
        head, body);
      if (cols.length > keep)
        card.appendChild(h('button', { type: 'button', 'data-vbm-ok': '1', onClick: function () { st.expanded[name] = !expanded; render(); },
          style: { width: '100%', height: MORE_H + 'px', border: 'none', borderTop: '1px solid #EEF0F5', background: '#FAFAFC', color: PURPLE, fontSize: '12px', cursor: 'pointer' } },
          expanded ? 'Show fewer' : '+ ' + (cols.length - keep) + ' more columns'));
      return card;
    }
    // the fields of a card in the order shown, each with its rank (17 Dec 2026, the user): the keys always on top, in the table's order
    // (a view's: its ROW ID); then a view's link fields (the key of another main table it shows, e.g. EMPE_ID - the user: "keep on top,
    // no mark"); then the fields with a line (in the lines' order) and the likely matches (a strong known join to another table on the
    // map), so every line and every likely match has its field on show; then the ticked fields; then the rest. Ranks under 300 stay on
    // show on a closed card
    function fieldRanks(name) {
      var cd = st.cards[(name || '').toUpperCase()] || {}, linked = linkedCols(name), sugg = suggestedCols(name);
      var rank = function (k) {
        if (k.key) return 0;
        if (k.link) return 50;
        var i = linked.findIndex(function (c) { return same(c, k.name); });
        if (i >= 0) return 100 + i;
        var g = sugg.findIndex(function (c) { return same(c, k.name); });
        if (g >= 0) return 200 + g;
        return isSelected(name, k.name) ? 300 : 400;
      };
      return (cd.columns || []).map(function (k, i) { return { k: k, i: i, r: rank(k) }; }).sort(function (a, b) { return a.r - b.r || a.i - b.i; });
    }
    // the key mark (17 Dec 2026, the user's pick): a table's primary key says KEY; a view has no key of its own, so its mark says
    // ROW ID - the fields that together pick out one row: the key of the main table inside the view (the catalogue's rowIdFrom)
    function keyMark(name) {
      var cd = st.cards[(name || '').toUpperCase()] || {};
      if (!same(cd.type, 'VIEW')) return h('span', { title: 'key column', style: { fontSize: '10px', color: '#8A6D00' } }, 'KEY');
      var n = (cd.columns || []).filter(function (c) { return c.key; }).length;
      return h('span', { class: 'vbm-rowid', title: (n > 1 ? 'Together these ' + n + ' fields pick out' : 'This field picks out') + ' one row of ' + name +
          (cd.rowIdFrom ? ': one ' + cd.rowIdFrom + ' record.' : '.'),
        style: { fontSize: '10px', color: '#8A6D00', whiteSpace: 'nowrap' } }, 'ROW ID');
    }
    // one field of a card: tick box, name, caption, KEY or ROW ID / LOCK, and the dot to drag onto a field in another table (shown
    // while the pointer is on the field; a press on it never ticks the box)
    function rowFor(name, k) {
      var sel = isSelected(name, k.name);
      var dot = isLive() ? null : h('span', { class: 'vbm-row-dot', role: 'button', tabindex: '-1', 'data-field-dot': name + '.' + k.name,
        'aria-label': 'Match ' + k.name + ' with a field in another table', title: 'Drag onto a field in another table to match them',
        onPointerdown: function (e) { fieldStart(e, name, k.name); }, onPointermove: fieldMove, onPointerup: fieldEnd, onPointercancel: fieldEnd,
        onClick: function (e) { e.preventDefault(); e.stopPropagation(); },
        style: { flexShrink: '0', width: '12px', height: '12px', marginLeft: '2px', boxSizing: 'border-box', borderRadius: '50%', background: '#FFFFFF', border: '2px solid ' + PURPLE, cursor: 'crosshair', touchAction: 'none' } });
      return h('label', { class: 'vbm-row', 'data-name': k.name, 'data-col': (k.name + ' ' + (k.caption || '')).toUpperCase(), title: (k.caption || '') + ' - ' + (k.type || '').toLowerCase() + (k.sens ? ' - sensitive: ' + (k.reason || '') : ''),
        style: { display: 'flex', alignItems: 'center', gap: '6px', height: ROW_H + 'px', padding: '0 6px 0 8px', fontSize: '12px', cursor: 'pointer', background: sel ? '#F4EEF8' : 'transparent' } },
        h('input', { type: 'checkbox', checked: sel, 'aria-label': 'Use ' + k.name, onChange: function () { toggleColumn(name, k.name); } }),
        // bold = a key field only (17 Dec 2026, the user's pick), a little heavier than the font's bold (vbm-key-name); a ticked field
        // keeps its tick box and light purple row
        // a long name is cut with "..." (its full name on hover) so the dot stays on the card (17 Dec 2026, review)
        h('span', { class: k.key ? 'vbm-key-name' : null, title: k.name.length > 22 ? k.name : null, style: { fontFamily: "Consolas, 'Courier New', monospace", fontSize: '11.5px', color: sel || k.key ? INK : '#333',
          fontWeight: k.key ? '700' : '400', whiteSpace: 'nowrap', minWidth: '0', overflow: 'hidden', textOverflow: 'ellipsis' } }, k.name),
        h('span', { style: { flex: '1', minWidth: '0', color: MUTED, fontSize: '11px', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' } }, k.caption && !same(k.caption, k.name) ? k.caption : ''),
        k.key ? keyMark(name) : null,
        k.sens ? h('span', { title: 'sensitive: ' + (k.reason || ''), style: { fontSize: '10px', color: RED, fontWeight: '700' } }, 'LOCK') : null,
        dot);
    }
    function filterRows(body, q) {
      q = (q || '').toUpperCase();
      Array.prototype.forEach.call(body.querySelectorAll('label[data-col]'), function (l) { l.style.display = !q || l.getAttribute('data-col').indexOf(q) >= 0 ? 'flex' : 'none'; });
    }

    // ---- the lines (17 Dec 2026, the user: "as in SSMS, one line per field"; restarted the same day with the user's picks: the join
    // box stays - click any line to open it; the join's LEFT/INNER on every line as a small Venn icon; nothing else on the lines). Each matched
    // pair is a line from the field's row on one card to the field's row on the other, on the cards' facing edges (one card above the
    // other: both leave on the right and loop round). Looks: elbow (as SSMS), curved, straight. A join's lines are spread a little
    // apart and ordered so they never cross. Hover a line: its two fields light up and a label says "A.COMP_CODE = B.COMP_CODE".
    var SVGNS = 'http://www.w3.org/2000/svg';
    function svgEl(tag, attrs) {
      var e = document.createElementNS(SVGNS, tag);
      Object.keys(attrs || {}).forEach(function (k) { e.setAttribute(k, attrs[k]); });
      return e;
    }
    function sidesFor(a, b) {
      if (a.x + a.w + 24 <= b.x) return ['R', 'L'];
      if (b.x + b.w + 24 <= a.x) return ['L', 'R'];
      return ['R', 'R'];
    }
    function pathOf(x1, y1, s1, x2, y2, s2, off, style) {
      var d1 = s1 === 'R' ? 1 : -1, d2 = s2 === 'R' ? 1 : -1, loop = s1 === s2;
      if (style === 'straight') return 'M' + x1 + ' ' + y1 + ' L' + x2 + ' ' + y2;
      if (style === 'curved') {
        var k = loop ? 46 + off : Math.max(36, Math.abs(x2 - x1) / 2);
        return 'M' + x1 + ' ' + y1 + ' C' + (x1 + d1 * k) + ' ' + y1 + ' ' + (x2 + d2 * k) + ' ' + y2 + ' ' + x2 + ' ' + y2;
      }
      var mx = loop ? Math.max(x1, x2) + 20 + off : (x1 + x2) / 2 + off;
      if (Math.abs(y2 - y1) < 1) return 'M' + x1 + ' ' + y1 + ' L' + x2 + ' ' + y2;
      // elbow with small rounded corners
      var r = Math.min(6, Math.abs(y2 - y1) / 2, Math.abs(mx - x1), Math.abs(x2 - mx) || 6), sy = y2 > y1 ? 1 : -1, sa = mx >= x1 ? 1 : -1, sb = x2 >= mx ? 1 : -1;
      return 'M' + x1 + ' ' + y1 + ' H' + (mx - sa * r) + ' Q' + mx + ' ' + y1 + ' ' + mx + ' ' + (y1 + sy * r) +
        ' V' + (y2 - sy * r) + ' Q' + mx + ' ' + y2 + ' ' + (mx + sb * r) + ' ' + y2 + ' H' + x2;
    }
    function pointAt(path, t) {
      try { var len = path.getTotalLength(), pt = path.getPointAtLength(len * t); return { x: pt.x, y: pt.y }; } catch (x) { return null; }
    }
    // the hover label of a line: its two fields, beside the pointer
    var hoverEl = null, hoverKey = '', hoverOff = null, hoverTimer = 0;
    function hideHover(now) {
      clearTimeout(hoverTimer);
      var go = function () {
        if (hoverEl && hoverEl.parentNode) hoverEl.parentNode.removeChild(hoverEl);
        hoverEl = null; hoverKey = '';
        if (hoverOff) { var f = hoverOff; hoverOff = null; f(); }
      };
      if (now) go(); else hoverTimer = setTimeout(go, 120);
    }
    function showHover(j, from, lp, lit, ev) {
      if (fl || drag || !pillsLayer || !canvasEl) return;
      var key = j.table + '|' + lp.p.join('=');
      clearTimeout(hoverTimer);
      if (hoverEl && hoverKey === key) { moveHoverLabel(ev); return; }
      hideHover(true);
      var words = aliasOf(from) + '.' + lp.p[0] + ' = ' + aliasOf(j.table) + '.' + lp.p[1];
      hoverEl = h('div', { class: 'vbm-line-hover', 'data-pair': lp.p.join('='), style: { position: 'absolute', left: '0', top: '0', zIndex: '9', pointerEvents: 'none' } },
        h('div', { class: 'vbm-line-label', style: { position: 'absolute', left: '0', top: '0', padding: '3px 8px', borderRadius: '6px', background: INK, color: '#FFFFFF',
          fontFamily: "Consolas, 'Courier New', monospace", fontSize: '11.5px', whiteSpace: 'nowrap', boxShadow: '0 4px 12px rgba(0,0,0,0.18)' } },
          words + (lp.kind === 'company' ? '  ·  always matched' : lp.kind === 'doc' ? '  ·  document number' : '')));
      hoverKey = key;
      pillsLayer.appendChild(hoverEl);
      moveHoverLabel(ev);
      lit(true); hoverOff = function () { lit(false); };
    }
    // the label beside the pointer, kept inside the map
    function moveHoverLabel(ev) {
      if (!hoverEl || !ev || !canvasEl) return;
      var label = hoverEl.querySelector('.vbm-line-label');
      if (!label) return;
      var r = canvasEl.getBoundingClientRect(), mb = mapBox.getBoundingClientRect(), px = ev.clientX - r.left, py = ev.clientY - r.top, w = label.offsetWidth || 0, hh = label.offsetHeight || 0;
      label.style.left = Math.round(px + 14 + w > mb.right - r.left - 8 ? px - 14 - w : px + 14) + 'px';
      label.style.top = Math.round(py + 16 + hh > mb.bottom - r.top - 8 ? py - 16 - hh : py + 16) + 'px';
    }
    // a line's join status (17 Dec 2026, the user's pick): two small circles, A's on A's side of the line - LEFT JOIN fills A's whole
    // circle (every row of A comes), INNER JOIN only the overlap (only the rows found in both)
    function vennIcon(type) {
      var s = svgEl('svg', { width: '18', height: '12', viewBox: '-9 -6 18 12', 'aria-hidden': 'true', focusable: 'false' });
      s.style.display = 'block'; s.style.overflow = 'visible';
      s.appendChild(svgEl('circle', { cx: '3', cy: '0', r: '5', fill: '#FFFFFF' }));
      s.appendChild(svgEl('circle', { cx: '-3', cy: '0', r: '5', fill: type === 'INNER' ? '#FFFFFF' : PURPLE, stroke: PURPLE, 'stroke-width': '1.25', 'data-side': 'A' }));
      s.appendChild(svgEl('circle', { cx: '3', cy: '0', r: '5', fill: 'none', stroke: PURPLE, 'stroke-width': '1.25', 'data-side': 'B' }));
      if (type === 'INNER') s.appendChild(svgEl('path', { class: 'vbm-venn-both', d: 'M0 -4 A5 5 0 0 1 0 4 A5 5 0 0 1 0 -4 Z', fill: PURPLE }));
      return s;
    }
    // the icon of one line: a button in the line's middle, turned along the line (A's circle toward A). A click switches the whole
    // join; only a join's first icon is a Tab stop (they all do the same), and it keeps the focus after the switch
    function vennBtn(j, from, path, first, fadeIt) {
      var mid = pointAt(path, 0.5) || { x: 0, y: 0 }, p1 = pointAt(path, 0.47), p2 = pointAt(path, 0.53);
      var ang = p1 && p2 ? Math.round(Math.atan2(p2.y - p1.y, p2.x - p1.x) * 2 / Math.PI) * 90 : 0;
      var type = j.type === 'INNER' ? 'INNER' : 'LEFT', next = type === 'INNER' ? 'LEFT' : 'INNER', live = isLive();
      var b = h('button', { type: 'button', class: 'vbm-venn', 'data-line-of': j.table, 'data-type': type, tabindex: first ? '0' : '-1',
          'aria-label': (type === 'INNER' ? 'INNER JOIN: only the rows found in both ' + from + ' and ' + j.table : 'LEFT JOIN: every row of ' + from + ', with ' + j.table + ' where it matches') +
            (live ? '.' : '. Click to switch to ' + next + ' JOIN.'),
          onClick: function () {
            j.type = next;
            changed(true, next + ' JOIN with ' + j.table);
            var nb = pillsLayer && pillsLayer.querySelector('.vbm-venn[data-line-of="' + j.table + '"]');
            if (nb) nb.focus({ preventScroll: true });
          },
          onPointerenter: function (ev) { showTypeHover(j, from, ev); },
          onPointermove: function (ev) { moveHoverLabel(ev); },
          onPointerleave: function () { hideHover(); },
          // a live design: the icon only shows the join (no hand, no "click to switch"; 17 Dec 2026, review)
          style: { position: 'absolute', left: Math.round(mid.x) + 'px', top: Math.round(mid.y) + 'px', transform: 'translate(-50%, -50%) rotate(' + ang + 'deg)', zIndex: '5',
            width: '22px', height: '16px', padding: '0', border: 'none', background: 'transparent', cursor: live ? 'default' : 'pointer', display: 'flex', alignItems: 'center', justifyContent: 'center' } },
        vennIcon(type));
      if (fadeIt) { b.classList.add('vbm-fade'); b.style.animationDelay = fadeLines.delay + 'ms'; }
      return b;
    }
    // hover an icon: its join in words beside the pointer, and all the join's lines light up (one join: a click switches them all)
    function showTypeHover(j, from, ev) {
      if (fl || drag || !pillsLayer || !canvasEl) return;
      var key = j.table + '|type';
      clearTimeout(hoverTimer);
      if (hoverEl && hoverKey === key) { moveHoverLabel(ev); return; }
      hideHover(true);
      var a = aliasOf(from), b = aliasOf(j.table);
      var words = j.type === 'INNER' ? 'INNER JOIN: only the rows found in both ' + a + ' and ' + b : 'LEFT JOIN: every row of ' + a + ', with ' + b + ' where it matches';
      hoverEl = h('div', { class: 'vbm-line-hover', 'data-pair': 'type', style: { position: 'absolute', left: '0', top: '0', zIndex: '9', pointerEvents: 'none' } },
        h('div', { class: 'vbm-line-label', style: { position: 'absolute', left: '0', top: '0', padding: '3px 8px', borderRadius: '6px', background: INK, color: '#FFFFFF',
          fontSize: '11.5px', whiteSpace: 'nowrap', boxShadow: '0 4px 12px rgba(0,0,0,0.18)' } }, words + (isLive() ? '' : '  ·  click to switch')));
      hoverKey = key;
      pillsLayer.appendChild(hoverEl);
      moveHoverLabel(ev);
      var mine = Array.prototype.filter.call(canvasEl.querySelectorAll('g[data-line-of]'), function (g) { return same(g.getAttribute('data-line-of'), j.table); });
      mine.forEach(function (g) { g.classList.add('vbm-hot'); });
      hoverOff = function () { mine.forEach(function (g) { g.classList.remove('vbm-hot'); }); };
    }
    function drawLines() {
      if (!linesLayer) return;
      hideHover(true);
      var back = focusPlace();
      linesLayer.innerHTML = ''; pillsLayer.innerHTML = '';
      var svg = svgEl('svg', { class: 'vbm-fl-svg' });
      svg.style.cssText = 'position:absolute;left:0;top:0;width:100%;height:100%;overflow:visible;pointer-events:none';
      // the lines a keyboard can reach (each join's first one) are buttons; a live design's lines are only a picture
      if (isLive()) svg.setAttribute('aria-hidden', 'true'); else { svg.setAttribute('role', 'group'); svg.setAttribute('aria-label', 'Join lines'); }
      linesLayer.appendChild(svg);
      st.linesSig = linesSig();
      var selRows = [];
      st.plan.joins.forEach(function (j, idx) {
        var lps = linePairs(j);
        if (!lps.length) return;                             // no field matched: NOT JOINED on its card, no line
        var from = parentOf(j);                              // the table it hangs off
        var fadeIt = !!fadeLines && fadeLines.names.some(function (n) { return same(n, j.table) || same(n, from); });
        var ends = lps.map(function (lp) { return { lp: lp, a: rowAnchor(from, lp.p[0]), b: rowAnchor(j.table, lp.p[1]) }; });
        var sides = sidesFor(ends[0].a, ends[0].b), loop = sides[0] === sides[1];
        ends.sort(function (u, v) { return u.a.y - v.a.y || u.b.y - v.b.y; });
        var n = ends.length, down = ends.reduce(function (s, e) { return s + (e.b.y - e.a.y); }, 0) >= 0;
        var open = st.joinEdit === idx, paths = [];
        ends.forEach(function (e, i) {
          var off = loop ? i * 7 : (down ? ((n - 1) / 2 - i) : (i - (n - 1) / 2)) * 7;
          var x1 = sides[0] === 'R' ? e.a.x + e.a.w : e.a.x, x2 = sides[1] === 'R' ? e.b.x + e.b.w : e.b.x;
          var d = pathOf(x1, e.a.y, sides[0], x2, e.b.y, sides[1], off, st.lineStyle);
          // the line clicked to open the join box stays marked while the box is open
          var on = open && !!st.joinPair && same(st.joinPair[0], e.lp.p[0]) && same(st.joinPair[1], e.lp.p[1]);
          var w = on ? '3' : '1.75', op = on ? '1' : e.lp.kind === 'company' ? '0.55' : '0.9';
          var g = svgEl('g', { 'data-line-of': j.table, 'data-pair': e.lp.p[0] + '=' + e.lp.p[1], 'data-kind': e.lp.kind });
          var vis = svgEl('path', { class: 'vbm-fl-line', d: d, fill: 'none', stroke: PURPLE, 'stroke-width': w, 'stroke-opacity': op,
            'stroke-dasharray': e.a.hidden || e.b.hidden ? '4 3' : 'none' });
          var endA = svgEl('circle', { cx: x1, cy: e.a.y, r: on ? 3.5 : 2.75, fill: PURPLE }), endB = svgEl('circle', { cx: x2, cy: e.b.y, r: on ? 3.5 : 2.75, fill: PURPLE });
          var hit = svgEl('path', { class: 'vbm-fl-hit', d: d, fill: 'none', stroke: 'transparent', 'stroke-width': '12', 'data-line-of': j.table });
          var lit = function (yes) {
            vis.setAttribute('stroke-width', yes ? '3' : w); vis.setAttribute('stroke-opacity', yes ? '1' : op);
            rowClass('vbm-row-lit', yes ? [[from, e.lp.p[0]], [j.table, e.lp.p[1]]] : []);
          };
          hit.addEventListener('pointerenter', function (ev) { showHover(j, from, e.lp, lit, ev); });
          hit.addEventListener('pointermove', function (ev) { if (hoverKey === j.table + '|' + e.lp.p.join('=')) moveHoverLabel(ev); });
          hit.addEventListener('pointerleave', function () { hideHover(); });
          hit.addEventListener('click', function (ev) { openLine(idx, e.lp.p, ev); });
          if (isLive()) hit.style.cursor = 'default';          // a live design: a click opens nothing
          else if (i === 0) {
            // the keyboard (17 Dec 2026, review): a join's first line is a Tab stop - it lights up with its label, and Enter or Space
            // opens the join box as a click does (the join's icon is the Tab stop that switches LEFT / INNER)
            var at = function () { var m = pointAt(vis, 0.5), r = canvasEl.getBoundingClientRect(); return m ? { clientX: r.left + m.x, clientY: r.top + m.y } : null; };
            hit.setAttribute('tabindex', '0'); hit.setAttribute('role', 'button'); hit.setAttribute('focusable', 'true');
            hit.setAttribute('aria-label', 'Join of ' + j.table + ' with ' + from + ', ' + lps.length + ' matched field' + (lps.length === 1 ? '' : 's') + ': Enter to see or change them');
            hit.addEventListener('focus', function () { showHover(j, from, e.lp, lit, at()); });
            hit.addEventListener('blur', function () { hideHover(true); });
            hit.addEventListener('keydown', function (ev) {
              if (ev.key !== 'Enter' && ev.key !== ' ') return;
              ev.preventDefault();
              var p = at();
              if (p) openLine(idx, e.lp.p, p, true);
            });
          }
          if (fadeIt) [vis, endA, endB].forEach(function (el) { el.classList.add('vbm-line'); el.style.animationDelay = fadeLines.delay + 'ms'; });
          g.appendChild(vis); g.appendChild(endA); g.appendChild(endB); g.appendChild(hit);
          svg.appendChild(g);
          paths.push(vis);
          if (on) selRows.push([from, e.lp.p[0]], [j.table, e.lp.p[1]]);
        });
        // the join's status on EVERY line, as SSMS shows it (the user, 17 Dec 2026; their pick: a Venn icon in the middle of each line).
        // LEFT / INNER belongs to the whole join, so all its icons show the same and a click on any one switches the join
        paths.forEach(function (p, i) { pillsLayer.appendChild(vennBtn(j, from, p, i === 0, fadeIt)); });
      });
      if (!fl) rowClass('vbm-row-sel', selRows);
      // the join box, where it was opened: it stays there while its lines change (also when the last one goes: NOT JOINED, add a pair)
      if (st.joinEdit !== null) {
        var jj = st.plan.joins[st.joinEdit];
        if (jj && jj.from && st.joinAt) pillsLayer.appendChild(joinEditor(jj, st.joinEdit, st.joinAt.x, st.joinAt.y));
      }
      lockDom(pillsLayer);                                   // drawn again while a card is dragged: a live design's buttons stay off
      focusBack(back);
    }
    // the keyboard's place (a line, an icon, a control in the join box) stays when the lines - or the whole map - are drawn again
    // (17 Dec 2026, review): the element with the same label (the nth of them) gets the focus back
    function focusPlace() {
      var act = document.activeElement;
      if (!act || act === document.body || !linesLayer || !pillsLayer) return null;
      var inLines = linesLayer.contains(act);
      if (!inLines && !pillsLayer.contains(act)) return null;
      var lab = act.getAttribute('aria-label') || '';
      return lab ? { lines: inLines, label: lab, nth: withLabel(inLines ? linesLayer : pillsLayer, lab).indexOf(act) } : null;
    }
    function focusBack(place) {
      if (!place || !linesLayer || !pillsLayer) return;
      var to = withLabel(place.lines ? linesLayer : pillsLayer, place.label);
      to = to[Math.max(0, Math.min(place.nth, to.length - 1))];
      if (to && !to.disabled && to !== document.activeElement) to.focus({ preventScroll: true });
    }
    function withLabel(layer, label) {
      return Array.prototype.filter.call(layer.querySelectorAll('[aria-label]'), function (x) { return x.getAttribute('aria-label') === label; });
    }
    // click a line (17 Dec 2026, the user: "keep the menu - a good way to add the relationship, and to remove it"): the join box opens
    // just under the join's lowest line, where the pointer is, with the clicked pair marked. From the keyboard (byKey) the focus goes
    // into the box; Escape closes it and goes back to the line
    function openLine(idx, pair, ev, byKey) {
      if (fl || drag || isLive() || !canvasEl) return;
      var j = st.plan.joins[idx];
      if (!j) return;
      var r = canvasEl.getBoundingClientRect(), x = ev.clientX - r.left, low = 0, from = parentOf(j);
      linePairs(j).forEach(function (lp) { low = Math.max(low, rowAnchor(from, lp.p[0]).y, rowAnchor(j.table, lp.p[1]).y); });
      var room = canvasEl.clientWidth || 0, left = Math.round(x - 230);
      if (room) left = Math.min(left, room - 470);
      st.joinAt = { x: Math.max(4, left), y: Math.round(low + 18) };
      st.joinPair = [pair[0], pair[1]];
      if (st.joinEdit === idx) drawLines(); else openJoinEdit(idx);
      if (byKey && pillsLayer) {
        var box = pillsLayer.querySelector('.vbm-join-box'), first = box && box.querySelector('button, select, input');
        if (first) first.focus({ preventScroll: true });
      }
    }
    // the join box closes; from the keyboard the focus goes back to the join's line
    function closeJoinBox(table, byKey) {
      st.joinEdit = null;
      render();
      if (!byKey || !canvasEl) return;
      var line = Array.prototype.find.call(canvasEl.querySelectorAll('.vbm-fl-hit[tabindex="0"]'), function (x) { return same(x.getAttribute('data-line-of'), table); });
      if (line) line.focus({ preventScroll: true });
    }
    function openJoinEdit(idx) {
      st.joinEdit = idx;
      st.joinAddOpen = false; st.joinMore = false; st.joinNew = null;
      var j = st.plan.joins[idx];
      if (!st.joinOpts[idx]) {
        Promise.resolve(api.joins([j.from, j.table])).then(function (pairs) { st.joinOpts[idx] = (pairs && pairs[0]) || { options: [] }; render(); },
          function () { st.joinOpts[idx] = { options: [] }; render(); });
      }
      render();
    }
    // the join box (9 Dec 2026). The user: "I should be able to add multiple relationships", then "every pair as dropdowns", then
    // "very messy and not user friendly". So: what is fixed is a small locked label (the company; a document number, whose parts go
    // together, with one x); lists only where something can change (each own pair: change it in place, or x); one way to add (+ Add
    // a pair, or the best suggestion - rare ones under "More suggestions"). No notes and no result line in the box (9 Dec, the
    // user: not needed - the x explains itself on hover and with its message; the Preview tab has the row check). Each change is a
    // draft of its own; the box stays open.
    function joinEditor(j, idx, x, y) {
      var info = st.joinOpts[idx], ji = joinInfo(j);
      var fromCols = (st.cards[j.from.toUpperCase()] || {}).columns || [], toCols = (st.cards[j.table.toUpperCase()] || {}).columns || [];
      var LOCK = '<svg width="11" height="11" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" aria-hidden="true"><rect x="5" y="11" width="14" height="10" rx="2"></rect><path d="M8 11V8a4 4 0 0 1 8 0v3"></path></svg>';
      var head = function (t) { return h('div', { style: { margin: '12px 0 5px', fontSize: '11px', fontWeight: '700', color: MUTED } }, t); };
      var srcText = function (o) { return (SRC_TEXT[o.source] || o.source) + (o.source === 'VIEW' ? ' (' + o.evidence + ')' : ''); };
      var box = h('div', { role: 'dialog', 'aria-label': 'Join columns', class: 'vbm-join-box', style: { position: 'absolute', left: x + 'px', top: y + 'px', zIndex: '15', width: '460px', padding: '12px 14px', background: '#FFFFFF', border: '1px solid #E0E0E0', borderRadius: '8px', boxShadow: '0 8px 24px rgba(0,0,0,0.14)', fontSize: '12px' },
          onKeydown: function (e) { if (e.key === 'Escape') { e.stopPropagation(); closeJoinBox(j.table, true); } } },
        h('div', { style: { display: 'flex', alignItems: 'flex-start', gap: '8px' } },
          h('div', { style: { flex: '1', minWidth: '0', fontWeight: '700', color: INK, fontSize: '13px', overflowWrap: 'anywhere' } }, 'How ' + j.table + ' matches ' + j.from),
          // pressed from the keyboard (no pointer: detail 0), the focus goes back to the join's line
          btn('×', function (e) { closeJoinBox(j.table, !!e && e.detail === 0); }, { label: 'Close', title: 'Close', style: { width: '26px', height: '26px', padding: '0', border: 'none', background: 'transparent', color: MUTED, fontSize: '17px', flexShrink: '0' } })));
      var add = function (pairs, words) {
        // a company field with a company field is no join (17 Dec 2026, review): the program matches the company, as for a drag
        if (pairs.every(companyPair)) { toast(companyWords(pairs[0])); return; }
        // a part of the document number brings the other parts (17 Dec 2026, the user's pick), as a drag does
        var fresh = withDocParts(j.from, j.table, pairs).filter(function (p) { return !hasPair(j, p) && !isMatched(j, p); });
        if (!fresh.length) return;
        st.joinAddOpen = false; st.joinNew = null;
        j.on = (j.on || []).concat(fresh.map(function (p) { return [p[0], p[1]]; }));
        changed(true, 'Join with ' + j.table + ': added ' + words);
        var more = fresh.filter(function (q) { return !pairs.some(function (p) { return same(p[0], q[0]) && same(p[1], q[1]); }); });
        if (more.length) toast(j.table + ' is now also matched on ' + more.map(function (q) { return q[0] === q[1] ? q[0] : q[0] + ' = ' + q[1]; }).join(' and ') + ': one document number goes together.');
      };
      var change = function (was, now) {
        if (hasPair(j, now)) { toast(now[0] + ' = ' + now[1] + ' is matched already.'); render(); return; }
        if (companyPair(now)) { toast(companyWords(now)); render(); return; }
        // changed into a part of a document number: the other parts come too, as when it is added (17 Dec 2026, review)
        var more = withDocParts(j.from, j.table, [now]).filter(function (q) { return !(same(q[0], now[0]) && same(q[1], now[1])) && !hasPair(j, q) && !isMatched(j, q); });
        j.on = (j.on || []).map(function (o) { return same(o[0], was[0]) && same(o[1], was[1]) ? [now[0], now[1]] : o; }).concat(more.map(function (q) { return [q[0], q[1]]; }));
        changed(true, 'Join with ' + j.table + ': ' + was[0] + ' = ' + was[1] + ' changed to ' + now[0] + ' = ' + now[1]);
        if (more.length) toast(j.table + ' is now also matched on ' + more.map(function (q) { return q[0] === q[1] ? q[0] : q[0] + ' = ' + q[1]; }).join(' and ') + ': one document number goes together.');
      };
      // a list of one table's columns, each with its caption; empty first when nothing is picked yet
      var pick = function (label, cols, value, onPick) {
        var names = cols.map(function (k) { return { name: k.name, cap: k.caption }; });
        if (value && !names.some(function (k) { return same(k.name, value); })) names.unshift({ name: value });
        var s = h('select', { 'aria-label': label, class: value ? 'vbm-join-pick' : 'vbm-join-new',
          style: { flex: '1 1 0', minWidth: '0', height: '28px', fontSize: '12px', color: '#212529', background: '#FFFFFF' } },
          (value ? [] : [h('option', { value: '' }, 'pick a column')]).concat(names.map(function (k) {
            return h('option', { value: k.name }, k.name + (k.cap && !same(k.cap, k.name) ? '  ·  ' + k.cap : ''));
          })));
        if (value) s.value = names.find(function (k) { return same(k.name, value); }).name;
        if (onPick) s.addEventListener('change', function () { onPick(s.value); });
        return s;
      };
      var cross = function (label, onClick) {
        return btn('×', onClick, { label: label, title: label, style: { width: '24px', height: '24px', padding: '0', color: RED, border: '1px solid #E8C4C0', borderRadius: '50%', flexShrink: '0' } });
      };
      // 17 Dec 2026 (restart, the user's picks): every pair is a line on the map, and lines go one at a time (the user: "in SSMS I can
      // delete one by one") - a part of the document number too: its x takes that part only, and the message says rows can repeat.
      // The pair of the line that was clicked is marked.
      var docs = [], own = [];
      ji.pairs.forEach(function (p) { if (pairKind(j, p, ji) === 'doc') docs.push(p); else own.push({ pairs: [p], text: p[0] + ' = ' + p[1] }); });
      // a company pair besides the company match (typed SQL, an old design) can be taken away like the user's own
      ji.extra.forEach(function (p) { own.push({ pairs: [p], text: p[0] + ' = ' + p[1] }); });
      docs.sort(docOrder);
      var marked = function (p) { return !!st.joinPair && same(st.joinPair[0], p[0]) && same(st.joinPair[1], p[1]); };
      // what is fixed: small labels - the company match(es) locked, each part of a document number with its own x
      box.appendChild(head('Matched on'));
      var chips = h('div', { class: 'vbm-join-chips', style: { display: 'flex', flexWrap: 'wrap', gap: '6px' } });
      var chip = function (cls, text, title, locked, tail, on) {
        var c = h('span', { class: cls + (on ? ' vbm-join-marked' : ''), title: title, 'data-pair': text.replace(/ = /, '='), style: { display: 'inline-flex', alignItems: 'center', gap: '5px', padding: '3px 9px', borderRadius: '12px',
          background: '#F4EEF8', border: '1px solid #E1D5EC', color: INK, fontSize: '12px', outline: on ? '2px solid ' + PURPLE : '', outlineOffset: on ? '1px' : '' } });
        if (locked) { var ic = h('span', { style: { display: 'inline-flex', color: PURPLE } }); ic.innerHTML = LOCK; c.appendChild(ic); }
        c.appendChild(mono(text));
        if (tail) c.appendChild(tail);
        return c;
      };
      ji.companies.forEach(function (c) {
        chips.appendChild(chip('vbm-join-chip-company', c[0] + ' = ' + c[1], 'Always matched: the company keeps each company’s rows apart', true, null, marked(c)));
      });
      docs.forEach(function (p) {
        var off = h('button', { type: 'button', class: 'vbm-join-chip-x', 'aria-label': 'Take away ' + p[0] + ' = ' + p[1],
          title: 'Takes away this line only. It is part of the document number: without it, rows can repeat.',
          onClick: function () { removePair(j, p, 'doc'); },
          style: { width: '18px', height: '18px', padding: '0', marginLeft: '2px', border: 'none', borderRadius: '50%', background: 'transparent', color: RED, fontSize: '14px', lineHeight: '1', cursor: 'pointer' } }, '×');
        chips.appendChild(chip('vbm-join-chip-doc', p[0] + ' = ' + p[1], 'Part of the document number (' + DOC_PARTS.join(' + ') + ')', false, off, marked(p)));
      });
      if (!ji.companies.length && !docs.length) chips.appendChild(h('span', { style: { color: MUTED } }, 'Nothing fixed: no company or document number to match on.'));
      box.appendChild(chips);
      // the pairs that can change: two lists each, and an x
      if (own.length) {
        box.appendChild(head('Your pairs'));
        var list = h('div', { class: 'vbm-join-matched' });
        own.forEach(function (r) {
          var p = r.pairs[0], on = marked(p);
          list.appendChild(h('div', { class: 'vbm-join-row' + (on ? ' vbm-join-marked' : ''), 'data-pair': p[0] + '=' + p[1],
            style: { display: 'flex', alignItems: 'center', gap: '6px', padding: '3px 4px', margin: '0 -4px', borderRadius: '6px', outline: on ? '2px solid ' + PURPLE : '' } },
            pick('Column of ' + j.from, fromCols, p[0], function (v) { change(p, [v, p[1]]); }), '=',
            pick('Column of ' + j.table, toCols, p[1], function (v) { change(p, [p[0], v]); }),
            cross('Take away ' + r.text, function () { removePair(j, p, 'own'); })));
        });
        box.appendChild(list);
      }
      if (!own.length && !docs.length) box.appendChild(h('div', { style: { color: RED, marginTop: '8px' } }, 'No columns matched yet: add a pair below.'));
      // one way to add: "+ Add a pair" opens an empty pair (already open when nothing is matched)
      var addArea = h('div', { class: 'vbm-join-addarea', style: { marginTop: '8px' } });
      if (st.joinAddOpen || (!own.length && !docs.length)) {
        var s1 = pick('Column of ' + j.from, fromCols, ''), s2 = pick('Column of ' + j.table, toCols, '');
        // the picks so far stay when the box is drawn again (a card's list scrolled, the check came back; 17 Dec 2026, review)
        var nw = st.joinNew && st.joinNew.idx === idx ? st.joinNew : (st.joinNew = { idx: idx, a: '', b: '' });
        s1.value = nw.a; s2.value = nw.b;
        var addOwn = btn('Add', function () { if (s1.value && s2.value) add([[s1.value, s2.value]], s1.value + ' = ' + s2.value); }, { primary: true, disabled: !(s1.value && s2.value), label: 'Add this pair', style: { flexShrink: '0' } });
        addOwn.classList.add('vbm-join-add-own');
        var ready = function () { nw.a = s1.value; nw.b = s2.value; addOwn.disabled = !(s1.value && s2.value); };
        s1.addEventListener('change', ready); s2.addEventListener('change', ready);
        addArea.appendChild(h('div', { class: 'vbm-join-newrow', style: { display: 'flex', alignItems: 'center', gap: '6px' } }, s1, '=', s2));
        addArea.appendChild(h('div', { style: { display: 'flex', justifyContent: 'flex-end', gap: '6px', marginTop: '6px' } },
          own.length || docs.length ? btn('Cancel', function () { st.joinAddOpen = false; st.joinNew = null; render(); }) : null, addOwn));
      } else {
        var openAdd = btn('+ Add a pair', function () { st.joinAddOpen = true; render(); }, { label: 'Add a pair of columns',
          style: { height: '26px', padding: '0', border: 'none', background: 'transparent', color: PURPLE, fontWeight: '500' } });
        openAdd.classList.add('vbm-join-addpair');
        addArea.appendChild(openAdd);
      }
      box.appendChild(addArea);
      // the known joins not used yet: the best one shown (a foreign key, or one 5 views use), the rare ones under "More suggestions"
      if (!info) box.appendChild(h('div', { style: { color: MUTED, marginTop: '6px' } }, 'Looking up the known joins...'));
      else {
        var aIsFrom = same(info.a, j.from);
        var unused = (info.options || []).map(function (o) { return { o: o, pairs: optPairs(o, !aIsFrom) }; }).filter(function (u) {
          return u.pairs.some(function (p) { return !hasPair(j, p) && !companyPair(p); });   // a company pair alone is no suggestion
        });
        var sugName = function (u) {
          if (!u.o.doc) return u.pairs[0][0] + ' = ' + u.pairs[0][1];
          var last = u.pairs[u.pairs.length - 1], a1 = docSplit(last[0]), b1 = docSplit(last[1]), via = (a1 && a1.prefix) || (b1 && b1.prefix) || '';
          return 'Document number' + (via ? ' via ' + via + ' columns' : '');
        };
        var strong = function (u) { return u.o.source === 'FK' || (u.o.evidence || 0) >= 5; };
        var top = unused.filter(strong).slice(0, 1), rest = unused.filter(function (u) { return top.indexOf(u) < 0; });
        var sugLine = function (u) {
          return h('div', { class: 'vbm-join-sugg', title: u.pairs.map(function (p) { return p[0] + ' = ' + p[1]; }).join(', '),
            style: { display: 'flex', alignItems: 'center', gap: '8px', padding: '3px 0' } },
            h('span', { style: { color: MUTED, flexShrink: '0' } }, 'Suggested'),
            mono(sugName(u), { flex: '1', minWidth: '0', whiteSpace: 'normal', overflowWrap: 'anywhere' }),
            h('span', { style: { color: MUTED, fontSize: '11px', whiteSpace: 'nowrap' } }, srcText(u.o)),
            btn('Add', function () { add(u.pairs, sugName(u)); }, { label: 'Add ' + sugName(u), style: { height: '26px', flexShrink: '0' } }));
        };
        if (unused.length) {
          var sugg = h('div', { class: 'vbm-join-suggested', style: { marginTop: '4px' } });
          top.forEach(function (u) { sugg.appendChild(sugLine(u)); });
          if (rest.length && st.joinMore) rest.forEach(function (u) { sugg.appendChild(sugLine(u)); });
          else if (rest.length) sugg.appendChild(btn('More suggestions (' + rest.length + ')', function () { st.joinMore = true; render(); },
            { style: { height: '22px', padding: '0', border: 'none', background: 'transparent', color: MUTED, fontSize: '11.5px', textDecoration: 'underline' } }));
          box.appendChild(sugg);
        }
        if (!(info.options || []).length && !(ji.pairs.length)) box.appendChild(h('div', { style: { color: MUTED, marginTop: '6px' } }, 'No known join between these two.' + (info.bridges && info.bridges.length ? ' A table in between could be: ' + info.bridges.join(', ') : '')));
      }
      return box;
    }

    // ---- the side panel: tabs
    function renderSide() {
      var act = document.activeElement, caret = act && act.classList && act.classList.contains('vbm-sql-edit') && side.contains(act)
        ? { s: act.selectionStart, e: act.selectionEnd, top: act.scrollTop } : null;
      renderSideNow();
      lockDom(side);                                         // a live design: the tabs' controls are off (7 Dec 2026)
      var area = caret && side.querySelector('.vbm-sql-edit');
      if (area) { area.focus(); try { area.setSelectionRange(caret.s, caret.e); } catch (x) { } area.scrollTop = caret.top; }
      renderPublish();                                       // Publish waits for a clean check
    }
    function renderSideNow() {
      side.innerHTML = '';
      // the tab strip as in the prototype: the count on the Columns tab, a purple line under the open tab
      var tabs = h('div', { role: 'tablist', style: { flexShrink: '0', display: 'flex', borderBottom: '1px solid ' + LINE, background: '#FAFAFB' } },
        ['columns', 'filters', 'sql', 'preview'].map(function (t) {
          var label = t === 'columns' ? 'Columns (' + st.plan.columns.length + ')' : t === 'filters' ? 'Filters (' + st.plan.filters.length + ')' : t === 'sql' ? 'SQL' : 'Preview';
          var on = st.tab === t;
          return h('button', { type: 'button', role: 'tab', 'aria-selected': on ? 'true' : 'false', onClick: function () { st.tab = t; renderSide(); },
            style: { flex: '1', minHeight: '40px', padding: '0 6px', border: 'none', borderBottom: '2px solid ' + (on ? PURPLE : 'transparent'), background: 'transparent', color: on ? TAB_INK : MUTED, fontWeight: '700', fontSize: '13px', whiteSpace: 'nowrap', cursor: 'pointer' } }, label);
        }));
      side.appendChild(tabs);
      if (!st.plan.base) {
        side.appendChild(h('div', { style: { padding: '24px 16px', fontSize: '13px', color: MUTED, textAlign: 'center' } }, 'The columns, the SQL and a preview of the rows show here once a draft is on the map.'));
        return;
      }
      var b = st.build;
      var status = st.building ? 'Checking...' : !b ? '' : b.ok ? 'Checked' : (b.errors || []).length + ' problem' + ((b.errors || []).length === 1 ? '' : 's');
      side.appendChild(h('div', { role: 'status', style: { flexShrink: '0', padding: '6px 12px', fontSize: '12px', color: b && !b.ok && !st.building ? RED : MUTED, borderBottom: '1px solid #F3F3F3' } }, status));
      var table = st.tab === 'columns' || st.tab === 'filters';       // the two table tabs run edge to edge
      var pane = h('div', { style: { flex: '1 1 0', minHeight: '0', overflow: 'auto', padding: table ? '0' : '10px 12px' } });
      if (st.tab === 'columns') columnsPane(pane);
      else if (st.tab === 'filters') filtersPane(pane);
      else if (st.tab === 'sql') sqlPane(pane);
      else previewPane(pane);
      side.appendChild(pane);
    }

    // shared by the Columns and Filters tables (the prototype's look: purple headings, a purple tick box to drop a row)
    function headCell(text, width, first) {
      return h('th', { scope: 'col', style: { padding: first ? '6px 8px' : '6px 4px', borderBottom: '1px solid ' + LINE, textAlign: 'left', fontWeight: '700', color: PURPLE, width: width || null } }, text);
    }
    function tickCell(label, onDrop) {
      var b = h('button', { type: 'button', 'aria-label': label, title: label, onClick: onDrop,
        style: { width: '22px', height: '22px', display: 'grid', placeItems: 'center', padding: '0', border: '1px solid ' + PURPLE, borderRadius: '3px', background: PURPLE, cursor: 'pointer' } });
      b.innerHTML = TICK_SVG;
      return h('td', { style: { padding: '2px 4px 2px 8px', borderBottom: '1px solid #F0F0F0' } }, b);
    }
    function cell(kids, extra) {
      var stl = { padding: '2px 4px', borderBottom: '1px solid #F0F0F0', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' };
      if (extra) Object.keys(extra).forEach(function (k) { if (k !== 'title') stl[k] = extra[k]; });
      return h('td', { style: stl, title: extra && extra.title }, kids);
    }
    // a box that looks like plain text until the pointer or the keyboard reaches it (the prototype's caption box)
    function quietInput(props) {
      var i = h('input', props);
      var paint = function (on) { i.style.borderColor = on ? PURPLE : 'transparent'; i.style.background = on ? '#FFFFFF' : 'transparent'; };
      Object.assign(i.style, { width: '100%', height: '26px', padding: '0 6px', border: '1px solid transparent', borderRadius: '3px', background: 'transparent', fontSize: '12px', color: '#212529', boxSizing: 'border-box' });
      i.addEventListener('focus', function () { paint(true); });
      i.addEventListener('blur', function () { paint(false); });
      i.addEventListener('mouseenter', function () { if (document.activeElement !== i) i.style.borderColor = '#D8CCE0'; });
      i.addEventListener('mouseleave', function () { if (document.activeElement !== i) i.style.borderColor = 'transparent'; });
      return i;
    }

    // ---- filter boxes (8 Dec 2026): a tick per column on the Columns tab -> a box at the top of the published query in Adhoc Query
    var MAX_BOXES = 8;                                       // Adhoc Query's places for boxes (a date takes two: From and To)
    function colName(c) { return c.calc ? (c.alias || '?') : c.column === '*' ? 'rows' : c.column; }
    function colCaption(c) { var k = c.calc || c.column === '*' ? null : colCard(c.table, c.column); return String(c.caption || (k && k.caption) || colName(c)).trim(); }
    function colIsDate(c) {
      if (c.calc || c.part || c.agg || c.column === '*') return false;
      var k = colCard(c.table, c.column);
      return !!(k && /date|time/i.test(String(k.type || '')));
    }
    function calcIsTotal(c) {
      var kind = String(c.calc || '').toUpperCase(), b = st.build;
      return kind === 'SUM_WHERE' || kind === 'COUNT_WHERE' || !!(b && (b.columns || []).some(function (x) { return x.calc && x.agg && same(x.alias, c.alias); }));
    }
    // why a column cannot have a box ('' = it can)
    function boxWhyNot(c) {
      if (c.column === '*' || c.agg || (c.calc && calcIsTotal(c))) return 'A total cannot have a filter box';
      if (!c.calc && same(c.column, 'COMP_CODE')) return 'Adhoc Query keeps every reader to their own company already';
      return '';
    }
    // a column's box as the screen shows it: a live design's waiting tick, else the design's own
    function boxOn(i) {
      var c = st.plan.columns[i];
      if (!c || boxWhyNot(c)) return false;
      if (isLive() && Object.prototype.hasOwnProperty.call(st.boxPending, i)) return !!st.boxPending[i];
      return !!c.box;
    }
    function boxPlaces(except) {
      var n = 0;
      st.plan.columns.forEach(function (c, i) { if (i !== except && boxOn(i)) n += colIsDate(c) ? 2 : 1; });
      return n;
    }
    // the boxes in words: the ticks as on the screen, or (saved = true) as Adhoc Query has them on a live design
    function boxNames(saved) {
      return st.plan.columns.map(function (c, i) {
        var on = saved ? !!c.box && !boxWhyNot(c) : boxOn(i);
        return on ? colCaption(c) + (colIsDate(c) ? ' (From and To)' : '') : null;
      }).filter(Boolean).join(', ');
    }
    function boxesWaiting() { return st.plan.columns.some(function (c, i) { return boxOn(i) !== (!!c.box && !boxWhyNot(c)); }); }
    function toggleBox(i) {
      var c = st.plan.columns[i];
      if (!c || boxWhyNot(c)) return;
      var on = !boxOn(i);
      if (on && boxPlaces(i) + (colIsDate(c) ? 2 : 1) > MAX_BOXES) {
        st.boxNote = 'Adhoc Query has room for ' + MAX_BOXES + ' filter boxes (a date takes two: From and To). Untick one first.';
        renderSide();
        return;
      }
      st.boxNote = '';
      if (isLive()) {
        // a live design: the tick waits for "Update boxes"
        if (on === !!c.box) delete st.boxPending[i]; else st.boxPending[i] = on;
        st.boxDone = ''; st.boxError = '';
        renderSide();
        return;
      }
      if (on) c.box = true; else delete c.box;
      changed(false, (on ? 'Filter box on ' : 'No filter box on ') + colName(c));
    }
    function boxCell(c, i, extra) {
      var why = boxWhyNot(c), on = boxOn(i), date = colIsDate(c);
      var stl = { padding: '2px 4px', borderBottom: '1px solid #F0F0F0', whiteSpace: 'nowrap' };
      if (extra) Object.keys(extra).forEach(function (k) { stl[k] = extra[k]; });
      // just the tick (8 Dec 2026, the user: the Filter box column squeezed From too much): the kind of box shows on hover and in the
      // Update boxes / Publish texts
      var kind = why ? '' : date ? 'From / To' : 'pick list';
      var tip = why || (date ? 'Filter box in Adhoc Query: two boxes, From and To' : 'Filter box in Adhoc Query: a pick list of this column’s values');
      var cb = h('input', { type: 'checkbox', checked: on, disabled: !!why, class: 'vbm-box-tick', 'aria-label': 'Filter box in Adhoc Query for ' + colName(c) + (kind ? ' (' + kind + ')' : ''),
        title: tip, onChange: function () { toggleBox(i); },
        style: { width: '15px', height: '15px', margin: '0', accentColor: PURPLE, cursor: why ? 'default' : 'pointer', opacity: why ? '0.45' : '1' } });
      stl.textAlign = 'center';
      return h('td', { style: stl, 'data-vbm-ok': why ? null : '1', 'data-kind': why ? 'none' : kind, title: tip }, cb);
    }
    // "Update boxes" on a live design (the lite prototype's): the button, what Adhoc Query has or what waits, the Yes / No box, the message
    function boxUpdateRow(pane) {
      var waiting = boxesWaiting(), now = boxNames(false), saved = boxNames(true);
      var row = h('div', { class: 'vbm-box-update', 'data-vbm-ok': '1', style: { display: 'flex', flexDirection: 'column', gap: '8px', padding: '10px', borderTop: '1px solid ' + LINE } });
      var ub = btn(st.boxBusy ? 'Updating…' : 'Update boxes', function () { st.boxOpen = !st.boxOpen; st.boxError = ''; st.boxDone = ''; renderSide(); },
        { disabled: !waiting || st.boxBusy, title: waiting ? 'Change the filter boxes of this view’s query in Adhoc Query' : 'Tick or untick Filter box first',
          style: { height: '32px', padding: '0 14px', border: 'none', borderRadius: '3px', background: waiting || st.boxBusy ? PURPLE : '#E9ECEF', color: waiting || st.boxBusy ? '#FFFFFF' : '#5F6770', fontSize: '13px', cursor: waiting ? 'pointer' : 'default' } });
      ub.className = 'vbm-box-update-btn';
      ub.setAttribute('aria-haspopup', 'dialog');
      ub.setAttribute('aria-expanded', st.boxOpen ? 'true' : 'false');
      var text = !waiting
        ? (saved ? 'Adhoc Query has these boxes: ' + saved + '.' : 'No filter boxes yet, so Adhoc Query shows everyone. Tick the columns people should be able to filter on.')
        : (now ? 'Ticked: ' + now + '. Not in Adhoc Query yet.' : 'All boxes unticked. Not in Adhoc Query yet.');
      row.appendChild(h('div', { style: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px 12px' } }, ub,
        h('span', { class: 'vbm-box-status', style: { flex: '1 1 200px', fontSize: '12px', color: '#495057' } }, text)));
      if (st.boxOpen && waiting) {
        var box = h('div', { role: 'dialog', 'aria-label': 'Update the filter boxes', class: 'vbm-in vbm-box-confirm',
          style: { display: 'flex', flexDirection: 'column', gap: '8px', padding: '12px 14px', background: '#FFFFFF', border: '1px solid #E0E0E0', borderRadius: '6px', boxShadow: '0 6px 18px rgba(0,0,0,0.14)', fontSize: '13px', color: '#212529' } },
          h('span', { style: { fontWeight: '500' } }, 'Update the filter boxes of “' + (meta.title || meta.viewName) + '” in Adhoc Query' + (meta.menu ? ', ' + meta.menu.replace(/^Adhoc Query \(NEW\) > /, '') : '') + '?'),
          h('span', { style: { fontSize: '12px', color: '#495057' } }, now ? 'Boxes: ' + now + '.' : 'No boxes: the query goes back to showing everyone.'),
          h('span', { style: { fontSize: '12px', color: MUTED } }, 'Only the boxes change. The view ' + (meta.viewName || '') + ' and its rows stay the same.'));
        if (st.boxError) box.appendChild(h('span', { role: 'alert', class: 'vbm-box-error', style: { fontSize: '12px', color: RED, whiteSpace: 'pre-wrap' } }, st.boxError));
        box.appendChild(h('div', { style: { display: 'flex', gap: '8px', justifyContent: 'flex-end' } },
          btn('No', function () { st.boxOpen = false; st.boxError = ''; renderSide(); }, { disabled: st.boxBusy, style: { minHeight: '32px', padding: '0 12px', fontSize: '13px' } }),
          btn(st.boxBusy ? 'Updating…' : 'Yes, update', startBoxUpdate, { disabled: st.boxBusy,
            style: { minHeight: '32px', padding: '0 14px', border: 'none', borderRadius: '4px', background: '#0078D4', color: '#FFFFFF', fontSize: '13px', fontWeight: '500' } })));
        row.appendChild(box);
      }
      if (st.boxDone) {
        var x = btn('×', function () { st.boxDone = ''; renderSide(); }, { label: 'Close', style: { height: '26px', padding: '0 8px', border: 'none', background: 'transparent', color: '#0E5A0E', fontSize: '16px' } });
        row.appendChild(h('div', { role: 'status', class: 'vbm-box-done', style: { display: 'flex', alignItems: 'center', gap: '8px', padding: '8px 10px', borderRadius: '6px', background: '#DFF6DD', color: '#0E5A0E', fontSize: '12.5px' } },
          h('span', { style: { flex: '1' } }, st.boxDone), x));
      }
      pane.appendChild(row);
    }
    function startBoxUpdate() {
      if (st.boxBusy || typeof api.updateBoxes !== 'function') return;
      st.boxBusy = true; st.boxError = ''; renderSide();
      var p = clone(st.plan);
      delete p.layout;
      p.columns.forEach(function (c, i) { if (boxOn(i)) c.box = true; else delete c.box; });
      var names = boxNames(false);
      Promise.resolve(api.updateBoxes(p)).then(function (res) { if (!dead) boxesDone(res, names); },
        function (err) { if (!dead) boxesDone({ ok: false, errors: ['Update boxes could not run: ' + (err && err.message ? err.message : err)] }, names); });
    }
    function boxesDone(res, names) {
      st.boxBusy = false;
      if (res && res.ok) {
        // what Adhoc Query has now is the design's (the server saved it into the design too)
        st.plan.columns.forEach(function (c, i) { if (boxOn(i)) c.box = true; else delete c.box; });
        st.boxPending = {}; st.boxOpen = false; st.boxError = '';
        st.boxDone = names ? 'Boxes updated in Adhoc Query: ' + names + '. The view did not change.' : 'Boxes removed: Adhoc Query shows everyone again. The view did not change.';
        renderSide();
        return;
      }
      st.boxOpen = true;
      st.boxError = (((res && res.errors) || []).join('\n')) || 'The boxes were not updated.';
      renderSide();
    }

    // The Columns tab: the prototype's table (tick to drop, Column, Caption edited in place, From) plus Total, for the totals the
    // builder can make, and Filter box (8 Dec 2026). Columns are added by ticking them on the map's cards.
    function columnsPane(pane) {
      pane.appendChild(h('div', { style: { padding: '8px 10px 4px', fontSize: '12px', color: MUTED } }, 'The columns in the view, in order. The caption is what Adhoc Query shows. Untick a column to drop it. ' +
        'Tick Filter box for the columns people can filter on in Adhoc Query: dates get From and To, other columns a pick list of their values.' +
        (isLive() ? ' The view is live: only its filter boxes can change here.' : '')));
      if (!st.plan.columns.length) {
        pane.appendChild(h('div', { style: { padding: '8px 10px', fontSize: '13px', color: MUTED } }, 'No columns yet: tick them on the tables on the map.'));
      } else {
        var rows = st.plan.columns.map(function (c, i) {
          // a calculated column: its name, a CALC tag, the caption to edit, and a second line saying what it is in plain words
          if (c.calc) {
            var cw = calcWords(c), kindUp = String(c.calc).toUpperCase(), bg = i % 2 ? '#FAFBFF' : '#FFFFFF';
            var ccap = quietInput({ value: c.caption || c.alias || '', 'aria-label': 'Caption of ' + c.alias, title: 'What Adhoc Query shows for this column',
              onChange: function (e) { c.caption = e.target.value; changed(false, 'Caption of ' + c.alias + ': ' + c.caption, 'cap:calc:' + c.alias); } });
            return [
              h('tr', { class: 'vbm-calc', style: { background: bg } },
                tickCell('Drop ' + c.alias, function () { st.plan.columns.splice(i, 1); changed(true, 'Dropped ' + c.alias); }),
                cell([c.alias || '?', h('span', { title: 'Worked out by the program', style: { marginLeft: '6px', padding: '0 4px', border: '1px solid ' + PURPLE, borderRadius: '3px', color: PURPLE, fontFamily: 'Roboto, Segoe UI, sans-serif', fontSize: '10px', fontWeight: '700' } }, 'CALC')],
                  { fontFamily: "Consolas, 'Courier New', monospace", color: INK, title: cw, borderBottom: '0' }),
                h('td', { style: { padding: '2px 4px' } }, ccap),
                cell(kindUp === 'SUM_WHERE' ? 'Sum of some rows' : kindUp === 'COUNT_WHERE' ? 'Count of some rows'
                     : kindUp === 'SUM_OF' && (st.build && (st.build.columns || []).some(function (x) { return x.calc && x.agg && same(x.alias, c.alias); })) ? 'Sum of totals' : '—', { color: MUTED, borderBottom: '0' }),
                cell(CALC_TEXT[kindUp] || 'calculated', { color: MUTED, title: cw, borderBottom: '0' }),
                boxCell(c, i, { borderBottom: '0' })),
              h('tr', { class: 'vbm-calc-words', style: { background: bg } },
                h('td', { style: { borderBottom: '1px solid #F0F0F0' } }),
                h('td', { colspan: '5', style: { padding: '0 4px 6px', borderBottom: '1px solid #F0F0F0', fontSize: '11.5px', color: MUTED, whiteSpace: 'normal' } }, 'Worked out: ' + cw))
            ];
          }
          var isStar = c.column === '*';
          var what = isStar ? 'the row count' : c.column;
          var k = isStar ? null : colCard(c.table, c.column);
          var aggNow = c.agg === 'DISTINCT COUNT' ? 'COUNT DISTINCT' : (c.agg || '');
          var choices = AGGS.filter(function (a) { return !isStar || a === 'COUNT'; });
          if (choices.indexOf(aggNow) < 0) choices.push(aggNow);         // a total this list does not know: shown as it is
          var total = h('select', { 'aria-label': 'Total for ' + what, disabled: !!c.part, title: c.part ? 'A ' + (PART_TEXT[c.part] || 'date part') + ' column groups the rows; it cannot be totalled' : 'A total makes one row per the other columns',
            onChange: function (e) { if (e.target.value) c.agg = e.target.value; else { delete c.agg; delete c.alias; } changed(true, 'Total of ' + what + ': ' + (AGG_TEXT[c.agg || ''] || c.agg)); },
            style: { width: '100%', height: '26px', padding: '0 2px', border: '1px solid #E0E0E0', borderRadius: '3px', background: '#FFFFFF', fontSize: '12px', boxSizing: 'border-box' } },
            choices.map(function (a) { return h('option', { value: a, selected: aggNow === a ? 'selected' : null }, AGG_TEXT[a] || a); }));
          var caption = quietInput({ value: c.caption || (k && k.caption) || '', 'aria-label': 'Caption of ' + what, title: 'What Adhoc Query shows for this column',
            onChange: function (e) { c.caption = e.target.value; changed(false, 'Caption of ' + what + ': ' + c.caption, 'cap:' + (c.table || '') + '.' + c.column + '.' + (c.agg || '') + '.' + (c.part || '')); } });
          return h('tr', { style: { background: i % 2 ? '#FAFBFF' : '#FFFFFF' } },
            tickCell('Drop ' + what, function () { st.plan.columns.splice(i, 1); changed(true, 'Dropped ' + what); }),
            cell([isStar ? 'rows' : c.column, c.part ? h('span', { style: { color: MUTED, fontFamily: 'Roboto, Segoe UI, sans-serif' } }, ' · ' + (PART_TEXT[c.part] || String(c.part).toLowerCase())) : null],
              { fontFamily: "Consolas, 'Courier New', monospace", color: INK, title: isStar ? 'Counts the rows' : c.column + (c.part ? ' (' + (PART_TEXT[c.part] || c.part) + ')' : '') }),
            h('td', { style: { padding: '2px 4px', borderBottom: '1px solid #F0F0F0' } }, caption),
            h('td', { style: { padding: '2px 4px', borderBottom: '1px solid #F0F0F0' } }, total),
            cell(isStar ? 'all rows' : aliasOf(c.table) + ' · ' + c.table, { color: MUTED, title: isStar ? 'Every row of the view' : c.table }),
            boxCell(c, i));
        });
        pane.appendChild(h('table', { style: { width: '100%', borderCollapse: 'collapse', tableLayout: 'fixed', fontSize: '12px' } },
          // Column, Total and From are shares of the width, so all of them follow the tabs' drag handle (8 Dec 2026, the user: Total
          // stayed put); Caption takes the rest
          h('thead', null, h('tr', null, headCell('', '34px', true), headCell('Column', '22%'), headCell('Caption'), headCell('Total', '22%'), headCell('From', '18%'),
            h('th', { scope: 'col', title: 'Filter box: a box at the top of the query in Adhoc Query (dates get From and To, other columns a pick list)',
              style: { padding: '4px 2px', borderBottom: '1px solid ' + LINE, textAlign: 'center', fontWeight: '700', color: PURPLE, width: '46px', whiteSpace: 'normal', lineHeight: '1.15' } }, 'Filter box'))),
          h('tbody', null, [].concat.apply([], rows))));
        if (st.boxNote) pane.appendChild(h('div', { role: 'alert', class: 'vbm-box-note', style: { margin: '6px 10px 0', fontSize: '12px', color: RED } }, st.boxNote));
        if (isLive() && typeof api.updateBoxes === 'function') boxUpdateRow(pane);
      }
      var hasCount = st.plan.columns.some(function (c) { return c.column === '*'; });
      pane.appendChild(h('div', { style: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px', padding: '10px' } },
        btn('+ Count rows', function () { st.plan.columns.push({ column: '*', agg: 'COUNT', alias: 'ROW_CNT', caption: 'Number of rows' }); changed(true, 'Added a count of rows'); },
          { title: 'Adds a count; the view then totals per the other columns', disabled: hasCount }),
        h('span', { style: { flex: '1 1 180px', fontSize: '11px', color: MUTED } }, 'A total (count, sum...) makes one row per the other columns.')));
    }

    // The Filters tab: the rules that narrow the rows, in the same table style, and a line to add one.
    function filtersPane(pane) {
      pane.appendChild(h('div', { style: { padding: '8px 10px 4px', fontSize: '12px', color: MUTED } }, 'The rules that narrow the rows of the view. Every rule must hold. Untick a rule to drop it.'));
      if (!st.plan.filters.length) {
        pane.appendChild(h('div', { style: { padding: '8px 10px', fontSize: '13px', color: MUTED } }, 'No filters yet: the view gives every row.'));
      } else {
        var rows = st.plan.filters.map(function (f, i) {
          return h('tr', { style: { background: i % 2 ? '#FAFBFF' : '#FFFFFF' } },
            tickCell('Drop the rule on ' + f.column, function () { st.plan.filters.splice(i, 1); changed(true, 'Dropped the rule on ' + f.column); }),
            cell(aliasOf(f.table) + '.' + f.column, { fontFamily: "Consolas, 'Courier New', monospace", color: INK, title: f.table + '.' + f.column }),
            cell(f.op, { fontWeight: '700' }),
            cell(NO_VALUE[f.op] ? '' : (f.value || ''), { fontFamily: "Consolas, 'Courier New', monospace", title: f.value || '' }));
        });
        pane.appendChild(h('table', { style: { width: '100%', borderCollapse: 'collapse', tableLayout: 'fixed', fontSize: '12px' } },
          h('thead', null, h('tr', null, headCell('', '34px', true), headCell('Column'), headCell('Rule', '112px'), headCell('Value', '112px'))),
          h('tbody', null, rows)));
      }
      var allCols = [];
      tables().forEach(function (t) { ((st.cards[t.toUpperCase()] || {}).columns || []).forEach(function (k) { allCols.push({ t: t, k: k }); }); });
      var nf = st.newFilter;
      var field = { height: '28px', padding: '0 4px', border: '1px solid #E0E0E0', borderRadius: '3px', background: '#FFFFFF', fontSize: '12px', boxSizing: 'border-box' };
      var val = h('input', { value: nf.value, placeholder: NO_VALUE[nf.op] ? 'no value needed' : 'value', disabled: !!NO_VALUE[nf.op], 'aria-label': 'Filter value', onInput: function (e) { nf.value = e.target.value; },
        style: Object.assign({ flex: '1 1 90px', minWidth: '0' }, field) });
      var colSel = h('select', { 'aria-label': 'Filter column', onChange: function (e) { nf.col = e.target.value; }, style: Object.assign({ flex: '2 1 150px', minWidth: '0' }, field) },
        [h('option', { value: '' }, 'column...')].concat(allCols.map(function (x) { var v = x.t + '|' + x.k.name; return h('option', { value: v, selected: nf.col === v ? 'selected' : null }, aliasOf(x.t) + '.' + x.k.name); })));
      var opSel = h('select', { 'aria-label': 'Filter rule', onChange: function (e) { nf.op = e.target.value; val.disabled = !!NO_VALUE[nf.op]; val.placeholder = NO_VALUE[nf.op] ? 'no value needed' : 'value'; }, style: Object.assign({ flex: '1 1 104px', minWidth: '0' }, field) },
        OPS.map(function (o) { return h('option', { value: o, selected: nf.op === o ? 'selected' : null }, o); }));
      pane.appendChild(h('div', { style: { padding: '10px 10px 4px', fontSize: '12px', fontWeight: '700', color: INK } }, 'Add a rule'));
      pane.appendChild(h('div', { style: { display: 'flex', alignItems: 'center', gap: '6px', flexWrap: 'wrap', padding: '0 10px' } }, colSel, opSel, val,
        btn('Add filter', function () {
          if (!nf.col) return;
          var parts = nf.col.split('|');
          var rule = { table: parts[0], column: parts[1], op: nf.op, value: NO_VALUE[nf.op] ? '' : nf.value };
          var sk = colCard(parts[0], parts[1]);
          if (sk && sk.sens && !st.plan.sensitiveReason) { askReason({ table: parts[0], column: parts[1], why: sk.reason, filter: rule }); return; }   // 15-Dec-2026
          st.plan.filters.push(rule);
          st.newFilter = { col: '', op: '=', value: '' };
          changed(true, 'Rule: ' + parts[1] + ' ' + nf.op + (NO_VALUE[nf.op] ? '' : ' ' + nf.value));
        })));
      pane.appendChild(h('div', { style: { padding: '6px 10px 10px', fontSize: '11px', color: MUTED } },
        'THIS YEAR needs no value. CURRENT PERIOD: pick the start date column, value = the end date column. LAST / NEXT N DAYS: value = days. IN / NOT IN: the values with commas between them.'));
    }

    function problems(pane) {
      var b = st.build; if (!b) return;
      (b.errors || []).forEach(function (e) { pane.appendChild(h('div', { style: { color: RED, fontSize: '12px', marginBottom: '4px' } }, e)); });
      (b.warnings || []).forEach(function (w) { pane.appendChild(h('div', { style: { color: '#6B4F00', background: AMBER_BG, fontSize: '12px', padding: '4px 6px', borderRadius: '4px', marginBottom: '4px' } }, w)); });
      if ((b.sensitive || []).length) pane.appendChild(h('div', { style: { color: '#6B4F00', fontSize: '12px', marginBottom: '4px' } }, 'Sensitive columns: ' + b.sensitive.join(', ') + '. Reason: ' + (st.plan.sensitiveReason || '(none)')));
    }
    function sqlPane(pane) {
      if (st.sqlEdit) { sqlEditor(pane, st.sqlEdit); return; }
      problems(pane);
      var b = st.build;
      if (!b || !b.sql) { if (!b) pane.appendChild(h('div', { style: { color: MUTED, fontSize: '13px' } }, st.plan.base ? 'Checking...' : 'The SQL appears here once the map has a table.')); return; }
      if (st.sqlNote) pane.appendChild(noteBox(st.sqlNote, false, 'vbm-sql-msg'));
      pane.appendChild(h('pre', { style: { margin: '0 0 8px', whiteSpace: 'pre-wrap', fontFamily: "Consolas, 'Courier New', monospace", fontSize: '12px', background: '#FAFAFC', border: '1px solid ' + LINE, borderRadius: '6px', padding: '8px' } }, b.sql));
      var copyBtn = btn('Copy SQL', function (e) {
        var t = e.currentTarget;
        (navigator.clipboard ? navigator.clipboard.writeText(b.sql) : Promise.reject()).then(function () { t.textContent = 'Copied'; }, function () { t.textContent = 'Select the text to copy'; });
      });
      copyBtn.setAttribute('data-vbm-ok', '1');
      pane.appendChild(h('div', { style: { display: 'flex', flexWrap: 'wrap', gap: '6px' } },
        copyBtn,
        typeof api.fromSql === 'function' && !isLive() ? btn('Edit SQL', function () {
          st.sqlEdit = { text: b.sql, msg: '', warn: false, busy: false };
          renderSide();
          var a = side.querySelector('.vbm-sql-edit'); if (a) a.focus();
        }, { title: 'Change the SQL by hand: the program checks it and redraws the map from it' }) : null));
      pane.appendChild(h('div', { style: { fontSize: '11px', color: MUTED, marginTop: '6px' } }, 'Written and checked by the program. COMP_CODE stays in the view so MecWise locks every read to the reader’s company.' +
        (isLive() && meta.viewName ? ' Published as view ' + meta.viewName + ': Adhoc Query reads it with the captions from the Columns tab.' : '')));
    }
    function noteBox(text, warn, cls) {
      return h('div', { class: cls || null, role: warn ? 'alert' : 'status', style: { flexShrink: '0', margin: '0 0 8px', padding: '7px 10px', borderLeft: '3px solid ' + (warn ? '#B26A00' : '#107C10'), borderRadius: '0 6px 6px 0', background: warn ? '#FFF4E0' : '#DFF6DD', fontSize: '12px', color: '#212529', whiteSpace: 'pre-wrap' } }, text);
    }
    // ---- the SQL tab's editor (the prototype's "Edit SQL" -> "Check and use", 4-Dec-2026). The SQL is checked by the program:
    // one read-only SELECT on tables and views of the catalogue, read back into a plan that the map can show. The map then
    // takes that plan as a new draft and the program writes the SQL again; the text typed here is never run or kept.
    function sqlEditor(pane, ed) {
      pane.style.display = 'flex';
      pane.style.flexDirection = 'column';
      pane.appendChild(h('div', { style: { flexShrink: '0', display: 'flex', alignItems: 'center', gap: '6px', flexWrap: 'wrap', marginBottom: '8px' } },
        h('span', { style: { flex: '1 1 200px', fontSize: '12px', color: MUTED } }, 'Change the SQL, then Check and use: the program checks it and redraws the map from it.'),
        btn(ed.busy ? 'Checking...' : 'Check and use', checkSql, { primary: true, disabled: ed.busy }),
        btn('Cancel', function () { st.sqlEdit = null; renderSide(); }, { disabled: ed.busy })));
      if (ed.msg) pane.appendChild(noteBox(ed.msg, ed.warn, 'vbm-sql-msg'));
      var area = h('textarea', { class: 'vbm-sql-edit', 'aria-label': 'Edit the SQL', spellcheck: 'false', onInput: function (e) { ed.text = e.target.value; },
        style: { flex: '1 1 auto', minHeight: '200px', width: '100%', boxSizing: 'border-box', resize: 'none', margin: '0', padding: '8px 10px', border: '1px solid ' + PURPLE, borderRadius: '6px', fontFamily: "Consolas, 'Courier New', monospace", fontSize: '12px', lineHeight: '1.5', color: '#1F2937', background: '#FFFFFF' } });
      area.value = ed.text;
      if (ed.busy) area.readOnly = true;
      pane.appendChild(area);
    }
    function checkSql() {
      var ed = st.sqlEdit;
      if (!ed || ed.busy) return;
      ed.busy = true; ed.msg = ''; renderSide();
      Promise.resolve(api.fromSql(ed.text, planForBuild())).then(function (res) {
        if (st.sqlEdit !== ed) return;                     // cancelled meanwhile
        ed.busy = false;
        if (!res || !res.ok || !res.plan) {
          ed.warn = true;
          ed.msg = 'Not used. ' + ((((res && res.errors) || []).join('\n')) || 'The SQL could not be read.') + '\nYour text is kept: change it and press Check and use again, or Cancel.';
          renderSide();
          return;
        }
        st.sqlEdit = null;
        usePlan(res.plan, 'Your SQL');
        st.sqlNote = 'Checked and used: the map was redrawn from your SQL, and the program wrote the SQL again in its own form.' +
          (((res.warnings || []).length) ? '\n' + res.warnings.join('\n') : '');
        renderSide();
      }, function (err) {
        if (st.sqlEdit !== ed) return;
        ed.busy = false; ed.warn = true; ed.msg = 'The check could not run: ' + (err && err.message ? err.message : err); renderSide();
      });
    }

    // ---- the preview: captions as the headings (the column's name on hover), numbers on the right, and a check in plain
    // words of what the rows look like (the prototype's preview, 4-Dec-2026)
    var NUM_TYPES = { 'int': 1, 'bigint': 1, 'smallint': 1, 'tinyint': 1, 'decimal': 1, 'numeric': 1, 'money': 1, 'smallmoney': 1, 'float': 1, 'real': 1 };
    function captionFor(b, name) {
      if (name === 'COMP_CODE') return 'Company';
      var bc = (b.columns || []).find(function (c) { return c.alias === name; });
      if (!bc) return name;
      if (bc.calc) {
        var cc = st.plan.columns.find(function (c) { return c.calc && same(c.alias, bc.alias); });
        return (cc && cc.caption) || bc.caption || name;
      }
      var pc = st.plan.columns.find(function (c) {
        var agg = c.agg === 'DISTINCT COUNT' ? 'COUNT DISTINCT' : (c.agg || '');
        if (bc.column === '*') return c.column === '*' && agg === (bc.agg || '');
        return same(c.table, bc.table) && same(c.column, bc.column) && agg === (bc.agg || '') && String(c.part || '').toUpperCase() === String(bc.part || '').toUpperCase();
      });
      if (pc && pc.caption) return pc.caption;
      var cap = bc.caption || name;
      return bc.part ? cap + ' (' + (PART_TEXT[String(bc.part).toUpperCase()] || String(bc.part).toLowerCase()) + ')' : cap;
    }
    function checkWords(b, p) {
      var n = function (x) { return Number(x).toLocaleString(); };
      if (p.rows === 0) return { warn: true, text: 'No rows for your company. Look at the rules, and at any INNER JOIN: it keeps only the rows that have a match.' };
      if (p.rowsIfLeft != null && p.rows != null && p.rowsIfLeft > p.rows) {
        var inner = st.plan.joins.filter(function (j) { return j.type === 'INNER'; });
        var gone = p.rowsIfLeft - p.rows, many = inner.length > 1;
        return { warn: true, text: 'The INNER JOIN' + (many ? 's leave' : ' leaves') + ' out ' + n(gone) + ' row' + (gone === 1 ? '' : 's') + ' with no match in ' +
          inner.map(function (j) { return aliasOf(j.table) + ' · ' + j.table; }).join(', ') + '. A LEFT JOIN keeps them, with blanks.' };
      }
      if (b.grouped) {
        var g = (b.groups || []).map(function (x) { return captionFor(b, x); });
        return { warn: false, text: 'One row per ' + (g.length ? g.join(' and ') : 'company') + ', with the totals for each.' };
      }
      if (p.rows != null && p.distinct != null && p.first) {
        var what = captionFor(b, p.first);
        if (p.distinct === p.rows) return { warn: false, text: 'One row per ' + what + ': no duplicates.' };
        return { warn: true, text: n(p.rows) + ' rows for ' + n(p.distinct) + ' different ' + what + ': some appear more than once. Fine if that is what you want.' };
      }
      if (p.rows == null) return { warn: false, text: 'Counting all the rows took too long, so there is no check this time. The first rows are below.' };
      return null;
    }
    function previewPane(pane) {
      var b = st.build;
      if (!b) { pane.appendChild(h('div', { style: { color: MUTED, fontSize: '13px' } }, st.plan.base ? 'Checking...' : 'Nothing to preview yet.')); return; }
      if (!b.ok) { problems(pane); return; }
      var p = b.preview || {};
      if (!p.ok) { pane.appendChild(h('div', { style: { color: '#6B4F00', fontSize: '12px' } }, 'The preview could not run: ' + (p.error || ''))); return; }
      var line = (p.rows != null ? Number(p.rows).toLocaleString() + ' rows' : 'more than 20 rows') + ' for your company in ' + p.ms + ' ms';
      if (p.distinct != null && p.first) line += ' (' + Number(p.distinct).toLocaleString() + ' distinct ' + p.first + ')';
      if (b.grouped) line += ' - totals per ' + ((b.groups || []).join(', ') || 'company');
      pane.appendChild(h('div', { style: { flexShrink: '0', fontSize: '12px', fontWeight: '700', color: INK, marginBottom: '6px' } }, line));
      var chk = checkWords(b, p);
      if (chk) pane.appendChild(noteBox(chk.text, chk.warn, 'vbm-check'));
      problems(pane);
      // the totals first, so they are seen without scrolling; COMP_CODE (the same on every row) last
      var names0 = p.columnNames || [], rows0 = p.sample || [];
      var measures = (b.columns || []).filter(function (c) { return c.agg; }).map(function (c) { return c.alias; });
      var order = names0.map(function (n, i) { return i; }).sort(function (x, y) {
        var rank = function (i) { var n = names0[i]; return n === 'COMP_CODE' ? 2 : measures.indexOf(n) >= 0 ? 0 : 1; };
        return rank(x) - rank(y) || x - y;
      });
      if (!measures.length) order = names0.map(function (n, i) { return i; }).sort(function (x, y) { return (names0[x] === 'COMP_CODE') - (names0[y] === 'COMP_CODE') || x - y; });
      var names = order.map(function (i) { return names0[i]; }), rows = rows0.map(function (r) { return order.map(function (i) { return r[i]; }); });
      var types = p.columnTypes || [], right = order.map(function (i) { return !!NUM_TYPES[String(types[i] || '').toLowerCase()]; });
      if (!rows.length) { pane.appendChild(h('div', { style: { color: MUTED, fontSize: '12px' } }, p.rows === 0 ? 'No rows for your company.' : 'No sample rows.')); return; }
      var tbl = h('table', { style: { borderCollapse: 'collapse', fontSize: '11.5px', width: 'max-content', minWidth: '100%' } },
        h('thead', null, h('tr', null, names.map(function (n, k) { return h('th', { title: n, style: { position: 'sticky', top: '0', background: '#F7F3FA', textAlign: right[k] ? 'right' : 'left', padding: '4px 6px', borderBottom: '1px solid ' + LINE, whiteSpace: 'nowrap' } }, captionFor(b, n)); }))),
        h('tbody', null, rows.map(function (r) { return h('tr', null, r.map(function (v, k) { return h('td', { style: { padding: '3px 6px', borderBottom: '1px solid #F3F3F3', whiteSpace: 'nowrap', textAlign: right[k] ? 'right' : 'left', color: v === null ? '#AAA' : '#222' } }, v === null ? 'null' : String(v)); })); })));
      // the rows take the room the tab has: the table scrolls inside its box (the headings stay on top), the lines above and
      // below stay in view
      pane.style.display = 'flex';
      pane.style.flexDirection = 'column';
      pane.appendChild(h('div', { class: 'vbm-preview-rows', style: { flex: '0 1 auto', minHeight: '120px', overflow: 'auto', border: '1px solid ' + LINE, borderRadius: '6px' } }, tbl));
      pane.appendChild(h('div', { style: { fontSize: '11px', color: MUTED, marginTop: '6px' } }, 'First 20 rows, read with your company’s filter. Shown to you only; the AI never sees rows.'));
    }

    // ---- a whole plan onto the map. how: 'reset' (the screen opened a design: its drafts start again), 'undo' (back to the
    // draft before: no new draft), or a note (AI Pal's draft, your SQL, an older draft again: a new draft on top). The cards
    // keep the places the user gave them.
    function usePlan(plan, how) {
      // a live design does not change: only the screen opening a design (reset) puts a plan on the map
      if (how !== 'reset' && isLive()) { st.msg = LIVE_MSG; render(); return Promise.resolve(); }
      var keep = how === 'reset' ? {} : (st.plan.layout || {});
      var before = how === 'reset' ? [] : tables();
      // AI Pal's Description line follows the design while the Description is AI Pal's (or empty); a line the user typed stays
      var descFollows = how !== 'reset' && (descFromAi() || !(meta.desc || '').trim());
      var p = Object.assign(emptyPlan(), clone(plan || {}));
      if (!p.layout) p.layout = {};
      ['joins', 'columns', 'filters'].forEach(function (k) { if (!Array.isArray(p[k])) p[k] = []; });
      [p.base].concat(p.joins.map(function (j) { return j.table; })).forEach(function (t) {
        var mine = t && Object.keys(keep).find(function (k) { return same(k, t); });
        if (mine) p.layout[t] = keep[mine];
      });
      st.plan = p;
      st.sens = null; st.joinEdit = null; st.joinOpts = {}; st.joinPair = null; st.joinAt = null; st.joinNew = null; st.msg = '';
      st.build = null;                                      // the last check belonged to the plan that was here before
      st.sqlNote = '';
      if (descFollows && p.description) showDesc(p.description); else paintDescChip();
      if (how === 'reset') {
        st.versions = []; st.verOpen = false; st.sqlEdit = null;
        st.boxPending = {}; st.boxOpen = false; st.boxError = ''; st.boxDone = ''; st.boxNote = '';
        if (p.base) pushVersion('As opened'); else renderVersions();
      }
      else if (how === 'undo') renderVersions();
      else pushVersion(how);
      // drawn in one go (4 Dec 2026): while a card is still being read the map shows "Drawing the map…" instead of half-made cards,
      // then the tables that are new on the map fade in one after another
      var need = tables().filter(function (t) { return !st.cards[t.toUpperCase()]; });
      st.fresh = tables().filter(function (t) { return !before.some(function (b) { return same(b, t); }); });
      st.drawing = need.length > 0;
      var seq = ++drawSeq;
      render();
      return Promise.all(need.map(function (t) {
        return Promise.resolve(api.describe(t)).then(function (cd) { if (cd && cd.ok !== false) st.cards[cd.name.toUpperCase()] = cd; }, function () { });
      })).then(function () {
        if (seq === drawSeq) { st.drawing = false; if (need.length) render(); }   // places every card (fills the layout)
        listeners.forEach(function (fn) { try { fn(clone(st.plan)); } catch (x) { } });
        scheduleBuild();
      });
    }
    function setPlan(plan) { return usePlan(plan, 'reset'); }
    render();
    return {
      getPlan: function () { return clone(st.plan); },
      setPlan: setPlan,
      offerPlan: offerPlan,
      // a short message over the map ("New chat in AI Pal..."); undo: true adds an Undo button
      toast: function (text, undo) { toast(text, undo); },
      // the header strip: { title, desc, status, viewName, queryId, menu } in, { title, desc } out (the two the user types)
      setMeta: setMeta,
      getMeta: function () { return { title: meta.title, desc: meta.desc }; },
      // Publish (7 Dec 2026): the answer handed over by the screen (its Save drew this map after the button was pressed on another),
      // and "Publishing..." on a map drawn while the answer is still on its way
      publishDone: function (res) { if (!dead) publishDone(res); },
      setPublishing: function (on) { if (!dead) setPublishing(on); },
      isLive: isLive,
      // AI Pal beside the map: the slot its window is laid over, and what the screen knows about it
      chatSlot: function () { return chatSlot; },
      setAi: setAi,
      // options.fill: measure again (the screen moved the map into another element, or the page around it changed)
      fit: function (force) { fit(force === true); },
      isEmpty: function () { return !st.plan.base; },
      onChange: function (fn) { listeners.push(fn); },
      rebuild: function () { scheduleBuild(); },
      lastBuild: function () { return st.build; },
      // the look of the join lines: 'elbow' (as SSMS), 'curved' or 'straight' (17 Dec 2026, for the prototype's switch)
      setLineStyle: function (s) { st.lineStyle = s === 'curved' || s === 'straight' ? s : 'elbow'; drawLines(); },
      destroy: function () {
        dead = true;
        clearTimeout(timer); clearTimeout(toastTimer); clearTimeout(addTimer); clearTimeout(hoverTimer);
        fitLater.forEach(clearTimeout);
        window.removeEventListener('resize', fitNow);
        window.removeEventListener('resize', onWindowResize);
        if (headWatch) headWatch.disconnect();
        // the document's listeners and the key's watcher (17 Dec 2026, review: they stayed after the screen made a new map)
        document.removeEventListener('mousedown', onPubDocDown, true);
        document.removeEventListener('mousedown', onDocDown, true);
        if (keyLater) { document.removeEventListener('scroll', keyLater, true); window.removeEventListener('resize', keyLater); }
        if (keyWatch) keyWatch.disconnect();
        if (keyRaf) cancelAnimationFrame(keyRaf);
        root.innerHTML = ''; listeners = [];
      }
    };
  }

  window.ViewBuilderMap = { create: create };
})();

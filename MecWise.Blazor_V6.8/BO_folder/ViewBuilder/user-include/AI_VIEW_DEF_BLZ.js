/*
  AI_VIEW_DEF_BLZ.js - the View Builder screen's glue (4 Dec 2026). Attached to the form AI_VIEW_DEF (INCLUDE_FILES).
  Loads viewbuilder-map.js from the same folder, mounts the map into the LIT_MAP literal, and passes the map's questions
  to the screen's client class (Mecwise.HR.ViewBuilder.Client.AI_VIEW_DEF_BLZ), which asks the server.

  Called from the client class:
    vbScreen.mount(elementId, version, planJson, dotnetRef, notice, metaJson, agentJson)
                                                             -> draw the map with the record's plan
                                                                notice:  a line shown on the map (not an administrator's sign-in)
                                                                meta:    { title, desc, status, viewName } for the header strip
                                                                agent:   { key, name, keys, newDesign } of the user's View
                                                                         Builder agent(s), or ''. keys = every View Builder
                                                                         agent the user may use; newDesign = a new design
                                                                         with nothing on the map (AI Pal starts a fresh chat)
    vbScreen.isMounted(elementId, version)                   -> true when the map is there (moves it into a redrawn element)
    vbScreen.getState(elementId)                             -> JSON { plan, sql, ok, errors, title, desc } for Save
    vbScreen.takeWaiting()                                   -> JSON { plan, seal } of a draft AI Pal's card left for a new design, or ''
    vbScreen.setMeta(elementId, metaJson)                    -> the header strip again (7 Dec 2026: the record turned out to be Live)

  Called from AI Pal's draft card (chat.js):
    vbScreen.isOpen()                                        -> true while the map is on the page
    vbScreen.offerDraft(planText, seal)                      -> Promise<{ ok, error }>: the server checks the seal, then the
                                                                map takes the draft straight away (Undo brings back what was there)
  A draft is only ever put on the map after the SERVER has checked its seal; nothing here trusts the card's text.

  AI PAL ON THE LEFT (the prototype's layout). AI Pal is one window for the whole site (#chatPopup, the layout's), and for an
  agent it is a pop-up in the middle of the page. While this screen is open, wide enough and the user has a View Builder
  agent, that same window is laid over the slot on the left of the map: this file sets its place and size (the pop-up's
  own code writes them on the element, so they are written the same way, again whenever they change) and a few style rules
  under body.vb-screen take away the dimmed background, the drag bar and the resize grips. Nothing of AI Pal is moved in
  the page or changed for other screens: when the map leaves the page the rules go, and AI Pal closes with the screen.

  While AI Pal sits beside the map (body.vb-dock-ready) it is this screen's own AI Pal (user's ask, 4 Dec 2026):
    - no "Back to MecWise AI", no "Chat" (history) and no x: it stays with the map (and the "-" that shows beside the x
      while the agent works goes too). In a narrow window AI Pal is the usual pop-up again, with all of them.
    - its agent list shows only the View Builder agents (agent.keys); the others are hidden and cannot be picked.
    - a NEW design with nothing on the map starts a fresh chat: AI Pal's own New is pressed once, after it has loaded,
      unless its last chat is still empty or an answer is on its way. So an older chat's draft never sits beside an
      empty map, and every draft that arrives lands on the map by itself.
    - AI Pal's own New starts a new chat only: the design stays on the map, and the map says so (4 Dec 2026).

  THE DESIGN ON THE MAP, FOR THE AGENT (4 Dec 2026): after every change the map's plan (no layout) goes to the server (MapPlan), which
  keeps it in memory for the View Builder agent; a change still waiting goes first when a message to AI Pal leaves. So a change asked
  of AI Pal starts from the map as it is, the user's own changes included.

  PUBLISH (7 Dec 2026, the user's OK: one click): the map's Publish -> Yes calls the client class's Publish, which saves the design with
  the screen's own Save and has the server make the view and the Adhoc query from the SAVED design. A new design's first Save draws the
  screen again, so the map that asked may be gone when the answer comes: the answer goes to the map on the page then, and a map drawn
  while it is on its way shows "Publishing...". "Open in Adhoc Query" opens EPFV6_ADHOC_QUERY on the published query.

  FILTER BOXES (8 Dec 2026, the user's OK): the Columns tab's "Filter box" ticks are part of the plan (Save keeps them, Publish makes the
  boxes). On a live design "Update boxes" calls the client class's UpdateBoxes, which has the server change the query's boxes.

  UNPUBLISH (8 Dec 2026, the user's OK): a live design's Unpublish -> Yes calls the client class's Unpublish; the server removes the query
  (with its filter boxes) and the view, unless something else uses the view, and the design is a draft again.
*/
// One copy per page: MecWise may load this file again each time the screen opens, and a second copy would run a second
// watcher over AI Pal's window with its own idea of what is open. The copy already there is kept (same VERSION).
window.vbScreen = window.vbScreen && window.vbScreen.version === 11 ? window.vbScreen : (function () {
  'use strict';
  var inst = {};      // elementId -> { map, version, shell, dotnet, canDock, keys }
  var WAIT_KEY = 'aipal.vb.draft', WAIT_MS = 10 * 60 * 1000;
  var DOCK_MIN_WIDTH = 1540;       // narrower than this the three parts do not fit: AI Pal stays the usual pop-up
  // fresh: the fresh chat for a new design - null, or { state: 'wait' | 'done', since, sig, same }
  var dock = { timer: 0, placed: false, asked: false, gone: 0, raf: 0, fresh: null };
  var waitingTaken = false;        // takeWaiting() just handed a card's draft to the client class: it is the next map's plan
  var publishing = false;          // a Publish is on its way (the screen's Save may draw a new map meanwhile)

  function scriptBase() {
    var tags = document.getElementsByTagName('script');
    for (var i = tags.length - 1; i >= 0; i--) {
      var src = tags[i].getAttribute('src') || '';
      var k = src.toUpperCase().lastIndexOf('AI_VIEW_DEF_BLZ.JS');
      if (k >= 0) return src.substring(0, k);
    }
    return 'js/user-include/';
  }
  function ensureMap() {
    if (window.ViewBuilderMap) return Promise.resolve();
    return new Promise(function (resolve, reject) {
      var s = document.createElement('script');
      s.src = scriptBase() + 'viewbuilder-map.js';
      s.onload = function () { resolve(); };
      s.onerror = function () { reject(new Error('viewbuilder-map.js could not be loaded from ' + s.src)); };
      document.head.appendChild(s);
    });
  }
  function parse(text) { try { return JSON.parse(text || '{}'); } catch (e) { return { ok: false, errors: ['Bad answer from the server.'] }; } }
  function parseOr(text, fallback) { try { return text ? JSON.parse(text) : fallback; } catch (e) { return fallback; } }

  function mount(elementId, version, planJson, dotnet, notice, metaJson, agentJson) {
    return ensureMap().then(function () {
      var el = document.getElementById(elementId);
      if (!el) return false;
      // a refusal from the server (not signed in, not an administrator...) reaches the map as an error with the server's words
      var refused = function (r, fallback) { return new Error((r && ((r.errors && r.errors[0]) || r.error)) || fallback); };
      var api = {
        search: function (q) { return dotnet.invokeMethodAsync('Search', q).then(function (s) { var r = parse(s); if (r && r.ok === false) throw refused(r, 'The search could not run.'); return r.items || []; }); },
        describe: function (t) { return dotnet.invokeMethodAsync('Describe', t).then(parse); },
        joins: function (names) { return dotnet.invokeMethodAsync('Joins', names.join(',')).then(function (s) { var r = parse(s); if (r && r.ok === false) throw refused(r, 'The joins could not be read.'); return r.pairs || []; }); },
        build: function (plan) { return dotnet.invokeMethodAsync('Build', JSON.stringify(plan)).then(parse); },
        // the SQL tab's Check and use: SQL typed by hand, read back into a plan by the server
        fromSql: function (sql, plan) { return dotnet.invokeMethodAsync('FromSql', String(sql || ''), JSON.stringify(plan || {})).then(parse); },
        // "+ Add table": what joins to the tables on the map, before anything is typed (4 Dec 2026)
        neighbours: function (names) { return dotnet.invokeMethodAsync('Neighbours', (names || []).join(',')).then(function (s) { var r = parse(s); if (r && r.ok === false) throw refused(r, 'The suggestions could not be read.'); return r.items || []; }); },
        // Publish (7 Dec 2026): the client class saves the design, then the server publishes the SAVED design
        publish: function () {
          publishing = true;
          return Promise.resolve(dotnet.invokeMethodAsync('Publish')).then(parse, function (err) {
            return { ok: false, errors: ['Publish could not run: ' + (err && err.message ? err.message : err)] };
          }).then(function (res) {
            publishing = false;
            // a new design's first Save drew the screen again: the map that asked is gone, the one on the page hears the answer
            var cur = live();
            if (cur && cur.map !== map) cur.map.publishDone(res);
            return res;
          });
        },
        openAdhoc: function (queryId) { openAdhoc(queryId); },
        // "Update boxes" on a live design (8 Dec 2026): the server takes only the ticks and changes the query's boxes in Adhoc Query
        updateBoxes: function (plan) {
          return Promise.resolve(dotnet.invokeMethodAsync('UpdateBoxes', JSON.stringify(plan || {}))).then(parse, function (err) {
            return { ok: false, errors: ['Update boxes could not run: ' + (err && err.message ? err.message : err)] };
          });
        },
        // "Unpublish" on a live design (8 Dec 2026): the server removes the query and the view; the design is a draft again
        unpublish: function () {
          return Promise.resolve(dotnet.invokeMethodAsync('Unpublish')).then(parse, function (err) {
            return { ok: false, errors: ['Unpublish could not run: ' + (err && err.message ? err.message : err)] };
          });
        }
      };
      var agent = parseOr(agentJson, null);
      if (inst[elementId] && inst[elementId].map) inst[elementId].map.destroy();
      // fill: the map, the tabs and AI Pal reach down to the bottom of the window (620 px at the least)
      // onResize: a drag handle moved (8 Dec 2026) - AI Pal's window follows its slot at once, not at the next 200 ms check
      var map = window.ViewBuilderMap.create(el, api, { height: 620, fill: true, notice: notice ? String(notice) : '', onAskAi: function () { openAi(dotnet); }, onResize: onMove });
      // AI Pal can sit beside the map when the user has a View Builder agent and the sign-in is an administrator's
      var keys = ((agent && agent.keys) || (agent && agent.key ? [agent.key] : [])).map(function (k) { return String(k).toUpperCase(); });
      inst[elementId] = { map: map, version: version, shell: el.firstChild, dotnet: dotnet, canDock: !!(agent && agent.key) && !notice, keys: keys,
                          push: { timer: 0, last: null, plan: null } };
      // the design on the map goes to the server after every change, for the View Builder agent (see sendPlan)
      map.onChange(function (plan) {
        var i = inst[elementId];
        if (!i || i.map !== map) return;
        i.push.plan = plan;
        clearTimeout(i.push.timer);
        i.push.timer = setTimeout(function () { sendPlan(i); }, 150);
      });
      // a new design with nothing on the map: AI Pal starts a fresh chat beside it (decided once AI Pal has loaded, see freshChat)
      if (agent && agent.newDesign === true && !notice) dock.fresh = { state: 'wait', since: Date.now(), sig: '', same: 0 };
      map.setMeta(parseOr(metaJson, {}));
      if (publishing) map.setPublishing(true);           // drawn by the Save of a Publish whose answer is still on its way
      startDock();
      var fromCard = waitingTaken;
      waitingTaken = false;
      return map.setPlan(parseOr(planJson, {})).then(function () {
        // a draft AI Pal's card left for this new design: its line fills the empty Description, as AI Pal's drafts on the map do
        var p = map.getPlan();
        if (fromCard && p.description && !String(map.getMeta().desc || '').trim()) map.setMeta({ desc: p.description });
        return true;
      });
    }, function (err) {
      var el = document.getElementById(elementId);
      if (el) el.textContent = 'The View Builder map could not start: ' + err.message;
      return false;
    });
  }

  function isMounted(elementId, version) {
    var i = inst[elementId];
    if (!i || i.version !== version) return false;
    var el = document.getElementById(elementId);
    if (!el) return false;
    if (el.contains(i.shell)) return true;
    // the screen was redrawn: move the drawn map (with its unsaved changes) into the new element
    el.innerHTML = '';
    el.appendChild(i.shell);
    i.map.fit(true);
    return true;
  }

  // the record turned out to be Live after the map was drawn (MecWise first showed its stored copy): the header strip, and the lock
  function setMeta(elementId, metaJson) {
    var i = inst[elementId] || live();
    if (!i || !i.map) return false;
    i.map.setMeta(parseOr(metaJson, {}));
    return true;
  }

  function getState(elementId) {
    var i = inst[elementId];
    if (!i) return '';
    var b = i.map.lastBuild() || {}, m = i.map.getMeta();
    return JSON.stringify({ plan: i.map.getPlan(), sql: b.sql || '', ok: !!b.ok, errors: b.errors || [], title: m.title, desc: m.desc });
  }

  // ---- a draft from AI Pal's card

  // The card left a draft for a NEW design before it opened this screen: { plan (text), seal, at }. Taken once, and only
  // while fresh; the client class has the server check the seal before the plan reaches the map.
  function takeWaiting() {
    try {
      var raw = window.sessionStorage.getItem(WAIT_KEY);
      if (!raw) return '';
      window.sessionStorage.removeItem(WAIT_KEY);
      var w = JSON.parse(raw);
      if (!w || typeof w.plan !== 'string' || typeof w.seal !== 'string' || !(Date.now() - Number(w.at) < WAIT_MS)) return '';
      waitingTaken = true;
      return JSON.stringify({ plan: w.plan, seal: w.seal });
    } catch (e) { return ''; }
  }

  // the map that is on the page now (a mounted one whose drawing is still in the document)
  function live() {
    var ids = Object.keys(inst);
    for (var k = ids.length - 1; k >= 0; k--) {
      var i = inst[ids[k]];
      if (i && i.map && i.shell && document.body.contains(i.shell)) return i;
    }
    return null;
  }
  function isOpen() { return !!live(); }

  // The card was pressed (or, with AI Pal beside the map, a fresh draft arrived). planText is the card's own text, passed
  // on untouched so the seal still fits.
  function offerDraft(planText, seal) {
    var i = live();
    if (!i) return Promise.resolve({ ok: false, error: 'The View Builder screen is not open.' });
    return i.dotnet.invokeMethodAsync('TakeDraft', String(planText || ''), String(seal || '')).then(parse).then(function (res) {
      if (!res || !res.ok || !res.plan) return { ok: false, error: (res && res.errors && res.errors[0]) || 'The draft could not be opened.' };
      // once it is on the map, the draft's name becomes the title when none was typed yet
      i.map.offerPlan(res.plan, function () { if (!i.map.getMeta().title.trim() && res.name) i.map.setMeta({ title: String(res.name).slice(0, 100) }); });
      return { ok: true };
    }, function (err) { return { ok: false, error: 'The draft could not be opened: ' + (err && err.message ? err.message : err) }; });
  }

  // ---- AI Pal beside the map

  // ---- the design on the map, for the View Builder agent (4 Dec 2026): the server keeps the map's newest plan in memory
  function sendPlan(i) {
    var p = i && i.push;
    if (!p) return;
    clearTimeout(p.timer); p.timer = 0;
    if (!p.plan) return;
    var plan = p.plan; p.plan = null;
    delete plan.layout;
    var text = JSON.stringify(plan);
    if (text === p.last) return;
    p.last = text;
    try { Promise.resolve(i.dotnet.invokeMethodAsync('MapPlan', text)).catch(function () { p.last = null; }); } catch (e) { p.last = null; }
  }
  // a message to AI Pal is about to leave: a change that is still waiting goes first
  function flushPlans() { Object.keys(inst).forEach(function (k) { var i = inst[k]; if (i && i.push && i.push.plan) sendPlan(i); }); }
  document.addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && !e.shiftKey && e.target && e.target.closest && e.target.closest('#agentUserInput')) flushPlans();
  }, true);
  document.addEventListener('pointerdown', function (e) {
    if (e.target && e.target.closest && e.target.closest('#chatPopup fluent-button, #chatPopup button')) flushPlans();
  }, true);
  // AI Pal's own New beside the map starts a new chat only: the design stays on the map, and the map says so (the user's ask,
  // 4 Dec 2026). Only a real click counts: a new design's fresh chat (freshChat) presses it with nothing on the map anyway.
  document.addEventListener('click', function (e) {
    if (!e.isTrusted || !document.body.classList.contains('vb-dock-ready')) return;
    var b = e.target && e.target.closest && e.target.closest('#chatPopup #agentToolbar fluent-button[title="New chat"]');
    var i = b ? live() : null;
    if (i && !i.map.isEmpty()) i.map.toast('New chat in AI Pal. Your design on the map stays as it is.');
  }, true);

  function popup() { return document.getElementById('chatPopup'); }
  // AI Pal showing an agent's chat on a desktop: the pop-up in the middle of the page (the layout's own class names)
  function agentChatOpen() { var p = popup(); return !!p && p.classList.contains('chat-popup-open') && p.classList.contains('chat-popup-center'); }
  function openAi(dotnet) { try { dotnet.invokeMethodAsync('OpenAiPal'); } catch (e) { } }
  // "Open in Adhoc Query" (7 Dec 2026): MecWise's own Adhoc Query screen on the published query, the way its query lists open one
  function openAdhoc(queryId) {
    var id = String(queryId || '').trim();
    if (!id) return;
    var url = 'EpfLaunch/EPFV6_ADHOC_QUERY?QueryType=BRWS&QueryID=' + encodeURIComponent(id);
    try { if (window.Blazor && typeof window.Blazor.navigateTo === 'function') { window.Blazor.navigateTo(url); return; } } catch (e) { }
    window.location.href = url;
  }

  function ensureStyle() {
    if (document.getElementById('vb-dock-style')) return;
    var s = document.createElement('style');
    s.id = 'vb-dock-style';
    s.textContent = [
      'body.vb-screen .chat-popup-backdrop { display: none !important; }',
      // until its place over the slot is set, the pop-up is not shown: no flash in the middle of the page
      'body.vb-screen:not(.vb-dock-ready) #chatPopup.chat-popup-center { visibility: hidden !important; }',
      'body.vb-screen #chatPopup.chat-popup-center { border: 1px solid #E5E8F0 !important; border-radius: 8px !important; box-shadow: none !important; z-index: 20 !important; }',
      'body.vb-screen #chatPopup.chat-popup-center .chat-modal-drag, body.vb-screen #chatPopup.chat-popup-center .chat-modal-resize { display: none !important; }',
      // beside the map AI Pal is this screen's own: no way back to MecWise AI, to other chats or out of it, and only the
      // View Builder agents in its list (the others are marked by markAgents)
      'body.vb-dock-ready #chatPopup #agentToolbar fluent-button[title="Back to MecWise AI"], body.vb-dock-ready #chatPopup #agentToolbar fluent-button[title="Chat history"],' +
      ' body.vb-dock-ready #chatPopup #btnCloseChat, body.vb-dock-ready #agentMinimiseBox, body.vb-dock-ready #agentChatSelect fluent-option[data-vb-other] { display: none !important; }',
      'body.vb-dock-ready #chatPopup #agentToolbar fluent-button[title="New chat"] { margin-left: auto; }'
    ].join('\n');
    document.head.appendChild(s);
  }

  // AI Pal's agent list beside the map: the agents that are not View Builder agents are hidden (the rule above) and turned
  // off, so the arrow keys and typing in the list skip them too. Put back as they were when AI Pal leaves the map.
  function markAgents(i) {
    var sel = document.getElementById('agentChatSelect');
    if (!sel) return;
    [].forEach.call(sel.querySelectorAll('fluent-option'), function (o) {
      var mine = i.keys.indexOf(String(o.getAttribute('value') || '').toUpperCase()) >= 0;
      if (mine) { if (o.hasAttribute('data-vb-other')) unmark(o); return; }
      if (!o.hasAttribute('data-vb-other')) o.setAttribute('data-vb-other', o.hasAttribute('disabled') ? 'was-off' : '1');
      if (!o.hasAttribute('disabled')) o.setAttribute('disabled', '');
    });
  }
  function unmark(o) {
    if (o.getAttribute('data-vb-other') !== 'was-off') o.removeAttribute('disabled');
    o.removeAttribute('data-vb-other');
  }
  function unmarkAgents() {
    [].forEach.call(document.querySelectorAll('#agentChatSelect fluent-option[data-vb-other]'), unmark);
  }

  // A new design with nothing on the map: once AI Pal beside it has loaded the View Builder agent's chat and sat still for
  // a moment, AI Pal's own New is pressed - unless that chat is just the greeting (it is used as it is) or an answer is on
  // its way (it lands on the map by itself). Given up after 20 s, or as soon as a draft is on the map.
  function freshChat(i) {
    var f = dock.fresh;
    if (!f || f.state !== 'wait') return;
    if (Date.now() - f.since > 20000 || !i.map.isEmpty()) { f.state = 'done'; return; }
    var pop = popup(), sel = document.getElementById('agentChatSelect'), box = document.getElementById('agent-chatbox');
    var hist = pop && pop.querySelector('#agentToolbar fluent-button[title="Chat history"]');
    var cur = sel ? String(sel.getAttribute('current-value') || sel.value || '').toUpperCase() : '';
    // still loading: no list yet, another agent, or AI Pal's own "loading" (its Chat button is off until the chat is in)
    if (!sel || !box || !hist || hist.hasAttribute('disabled') || i.keys.indexOf(cur) < 0) { f.sig = ''; f.same = 0; return; }
    if (pop.querySelector('fluent-button[title="Stop response"]')) { f.state = 'done'; return; }
    var lines = [].map.call(box.querySelectorAll('.agent-msg[data-aipal-line]'), function (m) { return m.getAttribute('data-aipal-line'); });
    if (!lines.length) { f.sig = ''; f.same = 0; return; }
    var sig = cur + '#' + lines.join(',');
    if (sig !== f.sig) { f.sig = sig; f.same = 0; return; }
    if (++f.same < 2) return;                                   // the same for three looks in a row (about half a second)
    f.state = 'done';
    if (lines.length <= 1) return;
    var btn = pop.querySelector('#agentToolbar fluent-button[title="New chat"]');
    if (btn && !btn.hasAttribute('disabled')) btn.click();
  }

  // the pop-up's place = the slot's, cut at the bottom of the window so the message box stays in view
  function place(i) {
    var p = popup();
    if (!p) return;
    var r = i.map.chatSlot().getBoundingClientRect();
    if (r.width < 50 || r.height < 50) return;                 // the slot is not laid out yet
    var vh = document.documentElement.clientHeight;
    var bottom = Math.min(r.bottom, vh - 8), height = Math.max(240, Math.round(bottom - r.top));
    // the pop-up's border counts on top of its width unless it is sized border-box: keep the whole box inside the slot
    var cs = window.getComputedStyle(p), inner = cs.boxSizing !== 'border-box';
    var bx = inner ? (parseFloat(cs.borderLeftWidth) || 0) + (parseFloat(cs.borderRightWidth) || 0) : 0;
    var by = inner ? (parseFloat(cs.borderTopWidth) || 0) + (parseFloat(cs.borderBottomWidth) || 0) : 0;
    var want = { left: Math.round(r.left) + 'px', top: Math.round(r.top) + 'px', width: Math.round(r.width - bx) + 'px', height: Math.round(height - by) + 'px' };
    if (p.style.left !== want.left) p.style.left = want.left;
    if (p.style.top !== want.top) p.style.top = want.top;
    if (p.style.height !== want.height) p.style.height = want.height;
    // the pop-up's own code writes its width as "important": only the same weight replaces it
    if (p.style.getPropertyValue('width') !== want.width || p.style.getPropertyPriority('width') !== 'important') p.style.setProperty('width', want.width, 'important');
    if (p.style.right !== 'auto') p.style.right = 'auto';
    if (p.style.bottom !== 'auto') p.style.bottom = 'auto';
    if (p.style.transform !== 'none') p.style.transform = 'none';
    if (p.style.minWidth !== '0px') p.style.minWidth = '0px';
    if (p.style.maxWidth !== 'none') p.style.maxWidth = 'none';
    if (p.style.maxHeight !== 'none') p.style.maxHeight = 'none';
    dock.placed = true;
    document.body.classList.add('vb-dock-ready');
  }

  // AI Pal stays open but leaves the slot (the window got too narrow): back to the middle of the page
  function unplace() {
    dock.placed = false;
    document.body.classList.remove('vb-dock-ready');
    var p = popup();
    if (!p || !agentChatOpen()) return;
    var vw = document.documentElement.clientWidth, vh = document.documentElement.clientHeight;
    var w = Math.min(1000, Math.round(vw * 0.7)), hgt = Math.round(vh * 0.8);
    p.style.setProperty('width', w + 'px', 'important');
    p.style.height = hgt + 'px';
    p.style.left = Math.round((vw - w) / 2) + 'px';
    p.style.top = Math.round((vh - hgt) / 2) + 'px';
  }

  function sync() {
    var i = live();
    if (!i) {
      // a redraw can take the map out of the page for a moment: only a map that stays away has really gone
      if (++dock.gone >= 5) stopDock(true);
      return;
    }
    dock.gone = 0;
    i.map.fit();                     // the row reaches the bottom of the window (measures only when something moved)
    var can = i.canDock && i.shell.getBoundingClientRect().width >= DOCK_MIN_WIDTH;
    document.body.classList.toggle('vb-screen', can);
    var open = agentChatOpen();
    if (can && open) {
      i.map.setAi({ available: true, open: true, docked: true });
      place(i);
      if (dock.placed) { markAgents(i); freshChat(i); }
    } else {
      if (dock.placed) unplace();
      unmarkAgents();
      i.map.setAi({ available: i.canDock, open: open, docked: false });
    }
    // the first time the screen is up and wide enough, AI Pal opens beside the map by itself (once per visit:
    // a user who closes it is not given it back until they ask)
    if (can && !open && !dock.asked) { dock.asked = true; openAi(i.dotnet); }
  }
  function onMove() {
    if (dock.raf) return;
    dock.raf = requestAnimationFrame(function () { dock.raf = 0; var i = live(); if (i && dock.placed && agentChatOpen()) place(i); });
  }
  function startDock() {
    ensureStyle();
    dock.gone = 0;
    if (!dock.timer) {
      dock.timer = setInterval(sync, 200);
      window.addEventListener('scroll', onMove, true);
      window.addEventListener('resize', onMove);
    }
    sync();
  }
  // the map has left the page: AI Pal is the site's ordinary pop-up again, and if it sat beside the map it closes with the
  // screen instead of jumping to the middle of the next page
  function stopDock(leaving) {
    if (dock.timer) { clearInterval(dock.timer); dock.timer = 0; }
    window.removeEventListener('scroll', onMove, true);
    window.removeEventListener('resize', onMove);
    var wasBeside = dock.placed;
    document.body.classList.remove('vb-screen', 'vb-dock-ready');
    unmarkAgents();
    dock.placed = false; dock.asked = false; dock.gone = 0; dock.fresh = null;
    if (leaving && wasBeside && agentChatOpen()) { var x = document.getElementById('btnCloseChat'); if (x) x.click(); }
  }

  return { version: 11, mount: mount, isMounted: isMounted, getState: getState, setMeta: setMeta, takeWaiting: takeWaiting, isOpen: isOpen, offerDraft: offerDraft };
})();

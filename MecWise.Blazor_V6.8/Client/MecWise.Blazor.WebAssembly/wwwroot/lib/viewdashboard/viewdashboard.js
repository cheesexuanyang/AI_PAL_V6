/* View Dashboard (round 2a, 9-Dec-2026): draws the Dashboard component from the server counter's answer
   (DashboardCounter.Run, see _build_dashboard\CONTRACT.md). The drawing is the prototype's own (the one the boss saw), now fed by
   the counter: number boxes, then rows of charts; hover for exact numbers; click a bar, slice, cell, point or range to filter
   the whole dashboard (the counter recounts), click it again or x on its chip to clear. Personal charts (race, religion,
   marital status) cannot be clicked and step aside while a filter is on.
   Plain script, no build step. Use:
     const d = ViewDashboard.mount(element, { view: 'AV_SV_RPT_DIVERSITY', dashboard: savedCardOrNull,
                                              fetch: request => promise of the counter's answer, clickToFilter: true,
                                              onFilterChanged: filters => {} });
     d.refresh(); d.clearFilters(); d.card(); d.filters(); d.slider(); d.destroy();
   Design (round 2b, 9-Dec-2026): mode 'design' adds the prototype's tools - hover a chart to change its type or remove it, drag a
   chart by its title, pull the edge between two, "Add a chart" (the counter's list), Undo (Ctrl+Z), Reset (the program's picks).
   Clicks do not filter while designing. The Design window wraps it with Done / Cancel:
     ViewDashboard.design({ view, dashboard, fetch, label }).then(card => card ? save it with the form : nothing changed);
   "Make my own chart" (14-Dec-2026, mock-up v5): a button at the top of "Add a chart" opens a window like the Form Builder's settings
   window - What to show, Group by, Split by, Year, Only where, Value (type to narrow each list) - with a Preview counted by the server.
   The person picks columns; the program picks the chart (DashboardOwn.cs). No AI.
   The slider (17-Dec-2026, the approved prototype 12Pko7237YhNqh1fVbDZpZ): when the answer carries "slider" (a form's item with
   Slider on, DashboardSlider.cs), a range slider over the whole dashboard sits under "Showing": drag either end (the count changes
   as you drag, from the little bars; the charts count again when you let go), click the range to type exact values, switch the
   column. The request carries slider: { col, min, max, below }; onFilterChanged gets it as a second argument. Nothing is kept:
   every visit opens on the full range. */
(function () {
  'use strict';
  var OTH = '␟all-others', SEP = '␞', BLANK = '(Blank)';
  var PIEC = ['#2a78d6', '#eb6834', '#1baf7a', '#eda100', '#e87ba4', '#008300'], GREY = '#b3b2ab', GREY2 = '#d6d5cf';
  var RAMP = ['#cde2fb', '#b7d3f6', '#9ec5f4', '#86b6ef', '#6da7ec', '#5598e7', '#3987e5', '#2a78d6', '#256abf', '#1c5cab', '#184f95', '#104281'];
  var KIND = { barsAcross: 'across', bars: 'bars', pie: 'pie', donut: 'donut', treemap: 'treemap', stackedBars: 'stacked', heatmap: 'heatmap', line: 'line', spread: 'spread' };
  // the chart types a chart can switch between (by what it counts), their names and the prototype's icons
  // an average (14-Dec-2026) is not a part of a whole: bars or a heatmap only
  function kindsFor(c) { return c.data ? (c.average !== undefined ? ['barsAcross', 'bars'] : ['barsAcross', 'bars', 'pie', 'donut', 'treemap']) : c.groups ? (c.average !== undefined ? ['heatmap'] : ['stackedBars', 'heatmap']) : c.chart === 'stackedBars' || c.chart === 'heatmap' ? ['stackedBars', 'heatmap'] : c.chart === 'line' || c.chart === 'spread' ? [c.chart] : ['barsAcross', 'bars', 'pie', 'donut', 'treemap']; }
  var KNAME = { barsAcross: 'Bars across', bars: 'Bars', pie: 'Pie', donut: 'Donut', treemap: 'Treemap', stackedBars: 'Stacked bars', heatmap: 'Heatmap', line: 'Line', spread: 'Spread' };
  var IK = { barsAcross: '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="3" y="4" width="16" height="4" rx="1"/><rect x="3" y="10" width="11" height="4" rx="1"/><rect x="3" y="16" width="7" height="4" rx="1"/></svg>',
    bars: '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="4" y="5" width="4" height="15" rx="1"/><rect x="10" y="10" width="4" height="10" rx="1"/><rect x="16" y="14" width="4" height="6" rx="1"/></svg>',
    pie: '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M11 3a9 9 0 1 0 9 10h-9z"/><path d="M13 1v10h10A10 10 0 0 0 13 1z"/></svg>',
    donut: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="4"><path d="M12 4a8 8 0 1 1-7.4 5"/><path d="M4.6 9A8 8 0 0 1 12 4" stroke-opacity=".45"/></svg>',
    treemap: '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="3" y="3" width="10" height="18" rx="1"/><rect x="14" y="3" width="7" height="10" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/></svg>',
    stackedBars: '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="3" y="4" width="9" height="4" rx="1"/><rect x="13" y="4" width="7" height="4" rx="1" opacity=".5"/><rect x="3" y="10" width="6" height="4" rx="1"/><rect x="10" y="10" width="6" height="4" rx="1" opacity=".5"/><rect x="3" y="16" width="4" height="4" rx="1"/><rect x="8" y="16" width="4" height="4" rx="1" opacity=".5"/></svg>',
    heatmap: '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="3" y="3" width="5" height="5" opacity=".35"/><rect x="9.5" y="3" width="5" height="5"/><rect x="16" y="3" width="5" height="5" opacity=".6"/><rect x="3" y="9.5" width="5" height="5"/><rect x="9.5" y="9.5" width="5" height="5" opacity=".5"/><rect x="16" y="9.5" width="5" height="5" opacity=".25"/><rect x="3" y="16" width="5" height="5" opacity=".6"/><rect x="9.5" y="16" width="5" height="5" opacity=".3"/><rect x="16" y="16" width="5" height="5"/></svg>' };
  var IX = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M6 6l12 12M18 6 6 18"/></svg>';
  var IPLUS = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M12 5v14M5 12h14"/></svg>';
  var IUNDO = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M9 14 4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 0 11H11"/></svg>';
  var MARKS = [3, 4, 6, 8, 9];
  var MON = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'], VSN = 0;
  // a row's widths add up to 12 (the last row may stop short: its gap is for "Add a chart"); each chart at least a quarter
  function fitSpans(items, last) {
    var s = sum(items.map(function (it) { return it.span; }));
    if (s === 12 || (last && s < 12)) return items;
    var sp = items.map(function (it) { return Math.max(3, Math.round(it.span * 12 / s)); }), d = 12 - sum(sp);
    while (d) { var k = sp.indexOf(Math.max.apply(null, sp)); sp[k] += d > 0 ? 1 : -1; d += d > 0 ? -1 : 1; }
    items.forEach(function (it, k) { it.span = sp[k]; });
    return items;
  }
  function tidyRows(W) { W = W.filter(function (r) { return r.items.length; }); W.forEach(function (r, i) { fitSpans(r.items, i === W.length - 1); }); return W; }

  // ---------- numbers and text, as the prototype writes them ----------
  var nf0 = new Intl.NumberFormat('en-SG', { maximumFractionDigits: 0 }), nf1 = new Intl.NumberFormat('en-SG', { maximumFractionDigits: 1 });
  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
  function fmt(v) { if (v === null || v === undefined || isNaN(v)) return '–'; if (Math.abs(v) < 0.05) v = 0; return Math.abs(v - Math.round(v)) < 1e-9 ? nf0.format(Math.round(v)) : nf1.format(v); }
  function show(v) { if (v === null || v === undefined || isNaN(v)) return '–'; return Math.abs(v) >= 10000 ? nf0.format(Math.round(v / 1000)) + 'K' : nf0.format(Math.round(v) || 0); }
  function showc(c, v) { return c && c.average !== undefined ? fmt(v) : show(v); }   // averages keep one decimal (14-Dec-2026)
  function pct(v, t) { return t ? (v / t * 100 < 1 && v > 0 ? '<1%' : Math.round(v / t * 100) + '%') : ''; }
  function trunc(s, n) { s = String(s); return s.length > n ? s.slice(0, Math.max(1, n - 1)) + '…' : s; }
  function sum(a) { return a.reduce(function (x, y) { return x + y; }, 0); }
  function niceMax(v) { if (v <= 0) return 1; var e = Math.pow(10, Math.floor(Math.log10(v))), m = v / e; return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 2.5 ? 2.5 : m <= 5 ? 5 : 10) * e; }
  // the steps of a value axis (15-Dec-2026): about 4 steps of 1, 2, 2.5 or 5 x 10^n, and whole steps when every value is whole (a count
  // that goes up to 5 had steps of 1.25, shown rounded as 5, 4, 3, 1, 0 - no 2 - so the points looked higher than they were)
  function axisSteps(v, whole) {
    if (!(v > 0)) v = 1;
    var raw = v / 4, e = Math.pow(10, Math.floor(Math.log10(raw))), m = raw / e;
    var step = (m <= 1 ? 1 : m <= 2 ? 2 : m <= 2.5 && !(whole && e < 10) ? 2.5 : m <= 5 ? 5 : 10) * e;
    if (whole) step = Math.max(1, Math.round(step));
    var n = Math.max(1, Math.ceil(v / step - 1e-9));
    return { max: step * n, step: step, n: n };
  }
  function topPath(x, y, w, h) { var r = Math.min(4, w / 2, h); return 'M' + x + ',' + (y + h) + 'V' + (y + r) + 'Q' + x + ',' + y + ' ' + (x + r) + ',' + y + 'H' + (x + w - r) + 'Q' + (x + w) + ',' + y + ' ' + (x + w) + ',' + (y + r) + 'V' + (y + h) + 'Z'; }
  function rampIx(t) { return Math.max(0, Math.min(RAMP.length - 1, Math.round(t * (RAMP.length - 1)))); }

  function mount(el, opts) {
    var st = { el: el, opts: opts || {}, card: (opts && opts.dashboard) || null, filters: [], res: null, seq: 0, addSeq: 0, charts: {}, loading: null, addList: null };
    var ro = new ResizeObserver(function (es) { es.forEach(function (e) { if (e.target._draw) e.target._draw(); }); });
    var design = st.opts.mode === 'design';
    el.classList.add('vdash');
    el.classList.toggle('vd-design', design);
    el.innerHTML = '<div class="vd-main"><div class="vd-tools"></div><div class="vd-chips"></div><div class="vd-note"></div><div class="vd-slider" hidden></div><div class="vd-body"></div><div class="vd-foot"></div></div><div class="vd-tip" hidden></div><div class="vd-toast" role="status" hidden></div>';
    var $ = function (s) { return el.querySelector(s); }, tip = $('.vd-tip');
    var canClick = !design && st.opts.clickToFilter !== false;      // designing: clicks do not filter
    var undoStack = [], drag = null, noClick = false, toastT = null;

    // ---------- talking to the server ----------
    function load() {
      var my = ++st.seq;
      el.classList.add('vd-busy');
      var req = { view: st.opts.view, dashboard: st.card, filters: st.filters.map(function (f) { return { chart: f.ch, where: f.where }; }) };
      if (st.wait) req.wait = true;          // "Keep waiting" was pressed: this and every later count may take the longer time
      var slSent = slReq();
      if (slSent) req.slider = slSent;       // the slider's column and range (the first count: none, the server starts it)
      st.loading = Promise.resolve().then(function () { return st.opts.fetch(req); }).then(function (res) {
        if (my !== st.seq) return;
        st.res = res || { ok: false, error: 'No answer from the server.' };
        if (st.res.ok && st.res.dashboard) st.card = st.res.dashboard;      // later counts reuse the picks (no picking again)
        slAnswer(st.res, slSent);
        render();
        if (st.opts.onAnswer) st.opts.onAnswer(st.res);
      }, function (e) {
        if (my !== st.seq) return;
        st.res = { ok: false, error: 'The server could not be reached (' + (e && e.message || e) + ').' };
        slAnswer(st.res, slSent);
        render();
      }).then(function () { if (my === st.seq) { el.classList.remove('vd-busy'); st.loading = null; } });
      return st.loading;
    }

    // ---------- the page ----------
    function render() {
      ro.disconnect();
      tip.hidden = true;
      var r = st.res, body = $('.vd-body');
      chips();
      tools();
      $('.vd-note').innerHTML = '';
      $('.vd-foot').textContent = '';
      // r.title: "This query has no dashboard" (Ad Hoc), "This dashboard is taking a while" (r.slow: the first try stopped - offer to wait)
      if (!r.ok) { body.innerHTML = box(r.title || 'The dashboard cannot be shown', r.error, r.slow && !r.waited ? '<button class="ob vd-wait" type="button" data-act="wait">Keep waiting</button>' : ''); return; }
      if (r.empty || r.one) { body.innerHTML = box(r.empty ? 'No records' : 'One record', r.message); return; }
      // the slider narrowed to nobody (18-Dec-2026): one line instead of a "… is hidden" line per chart
      var slEmpty = slNarrow() && r.rows === 0;
      var noteHtml = (r.notes || []).filter(function (n) { return !(design || slEmpty) || !/is hidden/.test(n); }).map(function (n) { return '<p>' + esc(n) + '</p>'; });
      if (slEmpty) noteHtml.unshift('<p>No ' + esc(slNoun(0)) + ' in this range. Widen the slider, or press Clear all.</p>');
      $('.vd-note').innerHTML = noteHtml.join('');
      st.charts = {};
      (r.charts || []).forEach(function (c) { st.charts[c.id] = c; });
      var rowBox = slNarrow() ? (r.boxes || []).map(function (b) { return b.count === 'rows' && !b.where && !b.meter && !b.sub; }).indexOf(true) : -1;
      var tiles = (r.boxes || []).map(function (b, i) {      // the slider narrows: the row box says out of how many
        return tileHtml(i === rowBox && sl.a.all != null ? Object.assign({}, b, { sub: 'out of ' + fmt(sl.a.all) }) : b, i);
      }).join('');
      var rows = layout(r.charts || []), gap = 0;
      var cardsHtml = rows.map(function (row, ri) { return row.map(function (it, j) { return cardHtml(it.c, it.span, ri, j, rows.length, row.length); }).join(''); }).join('');
      var addInner = '<button class="addb" type="button" data-act="add">' + IPLUS + 'Add a chart</button>';
      if (design) {
        var last = rows[rows.length - 1];
        gap = last ? 12 - sum(last.map(function (it) { return it.span; })) : 12;
        if (gap) cardsHtml += '<article class="cd add fill" style="--sp:' + gap + '">' + addInner + '</article>';
      }
      body.innerHTML = '<div class="tiles" style="grid-template-columns:repeat(' + Math.max(1, (r.boxes || []).length) + ',minmax(0,1fr))">' + tiles + '</div>' +
                       '<div class="cards">' + cardsHtml + '</div>' + (design ? '<div class="cd add addbar' + (gap ? ' alt' : '') + '">' + addInner + '</div>' : '');
      (r.boxes || []).forEach(function (b, i) {
        var pts = b.spark && b.spark.points;
        var sp = body.querySelector('[data-spark="' + i + '"]');
        if (sp && pts && pts.length >= 2) { sp._draw = function () { drawSpark(sp, pts); }; ro.observe(sp); }
      });
      (r.charts || []).forEach(function (c) {
        var f = body.querySelector('[data-fig="' + c.id + '"]');
        if (f) { f._draw = function () { drawChart(f, c); }; ro.observe(f); }
      });
      var foot = 'Counted from all ' + fmt(r.rowsAll) + ' rows of the view ' + r.view + ' for your company' + (st.filters.length || slNarrow() ? ' (' + fmt(r.rows) + ' after the filters).' : '.');
      if (canClick) foot += st.filters.length ? ' Click the same bar again, or × on its chip, to clear a filter.' : ' Click a bar, slice, cell or point to filter the whole dashboard.';
      if (design) foot = 'Built from all ' + fmt(r.rowsAll) + ' rows of the view ' + r.view + '. Change it here: hover a chart to change its type or remove it, drag a chart by its title, ' +
                         'pull the edge between two, add a chart, Undo. Clicking a bar does not filter while you design; the people using the form can.';
      $('.vd-foot').textContent = foot;
    }
    function box(h, p, more) { return '<div class="vd-empty"><h3>' + esc(h) + '</h3><p>' + esc(p || '') + '</p>' + (more || '') + '</div>'; }

    // the design tools above the dashboard: Undo (when there is something to undo) and Reset
    function tools() {
      if (!design) { $('.vd-tools').innerHTML = ''; return; }
      $('.vd-tools').innerHTML = '<button class="ob" type="button" data-act="undo" title="Undo (Ctrl+Z)"' + (undoStack.length ? '' : ' hidden') + '>' + IUNDO + 'Undo</button>' +
                                 '<button class="ob" type="button" data-act="reset" title="Back to the program\'s picks">Reset</button>';
    }

    function chips() {
      var r = st.res || {}, out = ['<span class="lbl">Showing</span>', '<span class="chip"><i>View:</i>' + esc(r.view || st.opts.view || '') + '</span>'];
      if (!slNarrow()) out.push('<span class="chip">every row your company can see</span>');
      st.filters.forEach(function (f) { out.push('<span class="chip f">' + esc(f.text) + '<button type="button" data-unf="' + esc(f.ch) + '" aria-label="Remove filter ' + esc(f.text) + '">×</button></span>'); });
      if (st.filters.length > 1) out.push('<button type="button" class="vd-clear" data-unf="*">Clear all</button>');
      $('.vd-chips').innerHTML = out.join('');
    }

    // ---------- the slider (17-Dec-2026) ----------
    // st.sl = the reader's range: { col, unit, step, lo, hi, ex } - lo / hi the first and last step (a year, year * 12 + month - 1, or a
    // number; null = from the start / to the end, so a folded end keeps "… or before"), ex the typed exact { from, to } (both kept).
    // sl = the drawing: a = the last answer's slider (kept when a count fails, so the reader can still widen or clear it).
    var sl = { a: null, drag: false, counting: false, wait: false, timer: null, again: false };
    function S(k) { return el.querySelector('.vd-slider [data-s="' + k + '"]'); }
    function slOn() { return !!(sl.a && !sl.a.none); }
    function slFull() { var s = st.sl; return !s || (!s.ex && s.lo === null && s.hi === null); }
    function slNarrow() { return slOn() && !slFull(); }
    function slIsDate() { return sl.a.kind === 'date'; }
    function slSteps() { return sl.a.counts.length; }
    function slF(v) { var a = sl.a; return a.unit === 'month' ? MON[((v % 12) + 12) % 12] + ' ' + Math.floor(v / 12) : a.unit === 'year' ? String(v) : fmt(v); }
    function slDay(d) { return +d.slice(8, 10) + ' ' + MON[+d.slice(5, 7) - 1] + ' ' + d.slice(0, 4); }
    function slNoun(n) { var w = sl.a.noun || 'records'; return n === 1 ? w.replace(/s$/, '') : w; }
    function slCaption(col) {
      var cols = sl.a.cols || [], c = cols.filter(function (k) { return k.col === col; })[0];
      if (!c) return col;
      var same = cols.filter(function (k) { return k.caption === c.caption; }).length > 1;   // the same caption twice: add the column's name
      return (c.caption || c.col) + (same ? ' (' + c.col + ')' : '');
    }
    function slEdge(v) { return Math.round((v - sl.a.lo) / sl.a.step); }
    function slVal(edge) { return +(sl.a.lo + edge * sl.a.step).toFixed(6); }
    // the step a typed value falls in
    function slStepOf(v) {
      var a = sl.a, k;
      if (a.kind === 'date') { var y = +String(v).slice(0, 4), m = +String(v).slice(5, 7); k = a.unit === 'month' ? y * 12 + m - 1 : y; }
      else k = a.lo + Math.floor((+v - a.lo) / a.step) * a.step;
      return Math.max(a.lo, Math.min(a.hi, k));
    }
    // the handles: edges x (0 .. steps - 1) and e (x + 1 .. steps) - N steps are N blocks filling the track, a handle sits between two
    function slRange() {
      var a = sl.a, s = st.sl, n = slSteps(), x, e;
      if (s.ex) { x = slEdge(slStepOf(s.ex.from)); e = slEdge(slStepOf(s.ex.to)) + 1; }
      else { x = s.lo === null ? 0 : slEdge(s.lo); e = s.hi === null ? n : slEdge(s.hi) + 1; }
      x = Math.max(0, Math.min(x, n - 1)); e = Math.max(x + 1, Math.min(e, n));
      return { x: x, e: e, oLo: !s.ex && s.lo === null && a.foldLo, oHi: !s.ex && s.hi === null && a.foldHi };
    }
    function slText() {
      var s = st.sl, d = slIsDate();
      if (slFull()) return 'All';
      if (s.ex) return d ? slDay(s.ex.from) + ' – ' + slDay(s.ex.to) : fmt(s.ex.from) + ' – ' + fmt(s.ex.to);
      var r = slRange(), lo = slVal(r.x), hi = slVal(r.e - 1);
      if (r.oLo) return slF(hi) + (d ? ' or before' : ' or below');
      if (r.oHi) return slF(lo) + (d ? ' or after' : ' and above');
      if (lo === hi) return d ? slF(lo) + ' only' : slF(lo);
      return slF(lo) + ' – ' + slF(hi);
    }
    // the first day of a step (a number: the step's value)
    function slStart(v, unit) {
      if (unit === 'year') return v + '-01-01';
      if (unit === 'month') { var y = Math.floor(v / 12), m = v - y * 12 + 1; return y + '-' + (m < 10 ? '0' : '') + m + '-01'; }
      return +(+v).toFixed(6);
    }
    // what the server is sent: the column, and the range when it is narrowed (min from, below = up to but not including, max typed)
    function slReq() {
      var s = st.sl; if (!s || !s.col) return null;
      var o = { col: s.col };
      if (s.ex) { o.min = s.ex.from; o.max = s.ex.to; }
      else if (s.unit) { if (s.lo !== null) o.min = slStart(s.lo, s.unit); if (s.hi !== null) o.below = slStart(s.hi + s.step, s.unit); }
      return o;
    }
    // what the screen's OnFilterChanged gets: the column, its name, the range as shown, and what was sent
    function slState() {
      if (!slOn()) return null;
      var o = slReq() || {};
      o.caption = slCaption(o.col); o.text = slText();
      return o;
    }
    function filtersChanged() {
      if (st.opts.onFilterChanged) st.opts.onFilterChanged(st.filters.map(function (x) { return { chart: x.ch, text: x.text, where: x.where }; }), slState());
    }
    function slAnswer(r, sent) {
      if (design) return;
      var a = r && r.ok ? r.slider : null;
      sl.counting = false; sl.wait = false;
      if (!a) { if (sl.a) slShow(false); return; }
      if (sl.drag) return;                       // dragging: letting go counts again anyway
      sl.a = a;
      var s = st.sl;
      if (!s || s.col !== a.col || a.none || s.unit !== a.unit || s.step !== a.step) s = st.sl = { col: a.col, unit: a.unit, step: a.step, lo: null, hi: null, ex: null };
      else if (!s.ex) {                          // the steps may have moved (an Ad Hoc query run again): keep the range inside them
        if (s.lo !== null) { s.lo = slVal(slEdge(s.lo)); if (s.lo <= a.lo) s.lo = null; else if (s.lo > a.hi) s.lo = a.hi; }
        if (s.hi !== null) { s.hi = slVal(slEdge(s.hi)); if (s.hi >= a.hi) s.hi = null; else if (s.hi < a.lo) s.hi = a.lo; }
        if (s.lo !== null && s.hi !== null && s.lo > s.hi) s.hi = s.lo;
      }
      slDraw();
      // the charts must be counted with the range the slider shows: when it moved, count once more (the server leaves out the range of
      // a column it does not offer, so then nothing moved)
      var now = JSON.stringify(slReq()), was = sent && sent.col === a.col ? JSON.stringify(sent) : JSON.stringify({ col: a.col });
      if (now !== was && !sl.again) { sl.again = true; setTimeout(load, 0); } else sl.again = false;
    }
    function slBuild() {
      var P = 'vs' + (++VSN), box = $('.vd-slider');
      box.innerHTML = '<div class="vs" role="group" aria-label="Filter the dashboard">' +
        '<label class="vs-l" for="' + P + '-col">Filter by</label><select id="' + P + '-col" data-s="col"></select><span class="one" data-s="one" hidden></span>' +
        '<div class="rwrap"><div class="hist" data-s="hist" aria-hidden="true"></div><div class="rng"><div class="trk"><i data-s="fill"></i></div>' +
        '<input type="range" data-s="lo" aria-label="From"><input type="range" data-s="hi" aria-label="Up to"></div>' +
        '<div class="ends"><span data-s="e0"></span><span data-s="e1"></span></div></div>' +
        '<span class="vbox" data-s="vbox"><button class="val" type="button" data-s="val" aria-expanded="false" aria-controls="' + P + '-ex" title="Click to type exact values">All</button></span>' +
        '<button class="vs-clear" type="button" data-s="all" disabled>Clear all</button>' +
        '<div class="exact" id="' + P + '-ex" data-s="ex" role="group" aria-label="Type exact values" hidden>' +
        '<label>From <input data-s="xf"></label><label>To <input data-s="xt"></label>' +
        '<button class="ob pri" type="button" data-s="xok">Apply</button><button class="ob" type="button" data-s="xno">Cancel</button>' +
        '<span class="xmsg" data-s="xm" role="alert"></span></div>' +
        '<p class="hint" data-s="hint" aria-live="polite" hidden></p></div>';
      box.hidden = false;
      el.classList.add('with-slider');           // one Clear all (the slider's) instead of the dashboard's own
      ['lo', 'hi'].forEach(function (k) {
        S(k).addEventListener('input', function () { sl.drag = true; slMoved(k); slShow(true); });
        S(k).addEventListener('change', function () { sl.drag = false; slMoved(k); slRecount(); });
      });
      S('col').addEventListener('change', function () {
        st.sl = { col: S('col').value, unit: null, step: null, lo: null, hi: null, ex: null };
        slClose(false); sl.wait = true; slRecount();
      });
      S('val').addEventListener('click', function () { if (S('ex').hidden) slOpenExact(); else slClose(true); });
      S('xok').addEventListener('click', slApply);
      S('xno').addEventListener('click', function () { slClose(true); });
      S('ex').addEventListener('keydown', function (e) {
        if (e.key === 'Escape') { e.stopPropagation(); slClose(true); }
        if (e.key === 'Enter' && e.target.tagName === 'INPUT') { e.preventDefault(); slApply(); }
      });
      S('all').addEventListener('click', slClearAll);
    }
    function slDraw() {
      var a = sl.a;
      if (!S('val')) slBuild();
      var cols = a.cols || [], sel = S('col'), lab = el.querySelector('.vd-slider .vs-l');
      sel.innerHTML = cols.map(function (c) { return '<option value="' + esc(c.col) + '">' + esc(slCaption(c.col)) + '</option>'; }).join('');
      sel.value = a.col; sel.hidden = cols.length < 2;
      S('one').hidden = cols.length > 1; S('one').textContent = slCaption(a.col);
      lab.textContent = cols.length < 2 ? 'Filter by:' : 'Filter by';
      if (cols.length < 2) lab.removeAttribute('for'); else lab.setAttribute('for', sel.id);
      if (!a.none) {
        var n = slSteps(), r;
        ['lo', 'hi'].forEach(function (k) { S(k).min = 0; S(k).max = n; S(k).step = 1; });
        r = slRange(); S('lo').value = r.x; S('hi').value = r.e;
        S('lo').dataset.lo = a.lo; S('lo').dataset.step = a.step;      // (for the page checks)
        S('e0').textContent = slF(a.lo) + (a.foldLo ? ' or before' : '');
        S('e1').textContent = slF(a.hi) + (a.foldHi ? (slIsDate() ? ' or after' : ' and above') : '');
        slHist(); slStack(); slRoom();
      }
      slShow(false);
    }
    // the little bars over the track: records per step with the clicked bars, not the slider; one bar per step (past 120 steps, several)
    function slHist() {
      var a = sl.a, steps = slSteps(), g = Math.max(1, Math.ceil(steps / 120)), nb = Math.ceil(steps / g), d = slIsDate(), bars = [], i, j, mx = 1;
      for (i = 0; i < nb; i++) {
        var c = 0, z = Math.min(steps, (i + 1) * g);
        for (j = i * g; j < z; j++) c += a.counts[j] || 0;
        bars.push({ c: c, x: i * g, z: z }); mx = Math.max(mx, c);
      }
      sl.bars = bars;
      S('hist').innerHTML = bars.map(function (b, k) {
        var lo = slVal(b.x), hi = slVal(b.z - 1);
        var name = k === 0 && a.foldLo ? slF(hi) + ' or before' : k === nb - 1 && a.foldHi ? slF(lo) + (d ? ' or after' : ' and above') : lo === hi ? slF(lo) : slF(lo) + ' – ' + slF(hi);
        return '<i style="left:calc(9px + (100% - 18px) * ' + (b.x / steps).toFixed(4) + ' + 0.5px);width:calc((100% - 18px) * ' + ((b.z - b.x) / steps).toFixed(4) + ' - 1px);height:' +
               (b.c ? Math.max(2, Math.round(b.c / mx * 40)) : 0) + 'px" data-tip="' + esc(name + '\n' + fmt(b.c) + ' ' + slNoun(b.c)) + '"></i>';
      }).join('');
    }
    function slStack() { S('lo').style.zIndex = +S('lo').value >= slSteps() - 1 ? 3 : 1; S('hi').style.zIndex = 2; }
    // the range text gets the width of its longest dragged form, so the slider does not change size while it is dragged
    function slRoom() {
      var a = sl.a, d = slIsDate(), cs = getComputedStyle(S('val'));
      var cx = slRoom.c || (slRoom.c = document.createElement('canvas').getContext('2d'));
      cx.font = cs.fontWeight + ' ' + cs.fontSize + ' ' + cs.fontFamily;
      var lo = slF(a.lo), hi = slF(a.hi), long = [lo + ' – ' + hi, hi + ' – ' + hi, 'All', hi + (d ? ' or before' : ' or below'), lo + (d ? ' or after' : ' and above'), d ? hi + ' only' : hi];
      S('vbox').style.minWidth = Math.ceil(Math.max.apply(null, long.map(function (t) { return cx.measureText(t).width; })) + 46) + 'px';
    }
    // the handles keep at least one block between them
    function slMoved(which) {
      var n = slSteps(), x = +S('lo').value, e = +S('hi').value, s = st.sl;
      if (which === 'lo' && x > e - 1) x = e - 1;
      if (which === 'hi' && e < x + 1) e = x + 1;
      x = Math.max(0, Math.min(x, n - 1)); e = Math.max(x + 1, Math.min(e, n));
      S('lo').value = x; S('hi').value = e;
      s.ex = null; s.lo = x === 0 ? null : slVal(x); s.hi = e === n ? null : slVal(e - 1);
      slStack();
    }
    function slShow(dragging) {
      var a = sl.a, s = st.sl, root = el.querySelector('.vd-slider .vs');
      if (!a || !root || !s) return;
      root.classList.toggle('wait', !!sl.wait);
      var none = !!a.none, val = S('val'), h = '', name = slCaption(a.col).toLowerCase();
      S('lo').disabled = S('hi').disabled = val.disabled = none;
      if (none) {
        S('hist').innerHTML = ''; S('fill').style.width = '0'; S('e0').textContent = S('e1').textContent = '';
        val.textContent = 'All'; val.classList.remove('on');
      } else {
        var n = slSteps(), r = slRange(), full = slFull();
        S('fill').style.left = (r.x / n * 100) + '%'; S('fill').style.width = ((r.e - r.x) / n * 100) + '%';
        val.textContent = slText(); val.classList.toggle('on', !full);
        S('lo').setAttribute('aria-valuetext', r.oLo ? slF(slVal(r.x)) + ' or before' : slF(slVal(r.x)));
        S('hi').setAttribute('aria-valuetext', r.oHi ? slF(slVal(r.e - 1)) + (slIsDate() ? ' or after' : ' and above') : slF(slVal(r.e - 1)));
        [].forEach.call(S('hist').children, function (b, i) { var x = sl.bars[i]; b.classList.toggle('in', full || (x.z > r.x && x.x < r.e)); });
      }
      S('all').disabled = slFull() && !st.filters.length;
      if (dragging && !none) {                   // counted from the little bars: no wait, no server
        var rr = slRange(), cnt = slFull() ? (a.total != null ? a.total : sum(a.counts)) : sum(a.counts.slice(rr.x, rr.e));
        h = '<b>' + fmt(cnt) + '</b> ' + esc(slNoun(cnt)) + ' <span class="go">· let go to update the charts</span>';
      } else if (sl.counting) h = '<span class="go">Updating the charts…</span>';
      else if (none) h = 'No ' + esc(slNoun(1)) + ' has a ' + esc(name) + ', so there is nothing to filter by.';
      else if (!slFull() && a.blank) h = 'The <b>' + fmt(a.blank) + '</b> with no ' + esc(name) + ' are not counted.';
      S('hint').innerHTML = h; S('hint').hidden = !h;
    }
    function slRecount() {
      clearTimeout(sl.timer); sl.counting = true; slShow(false);
      sl.timer = setTimeout(function () { filtersChanged(); load(); }, 300);   // keyboard steps: one count after the last one
    }
    // type exact values: dates as day-month-year, numbers as they are
    function slOpenExact() {
      var a = sl.a, s = st.sl, d = slIsDate(), xf = S('xf'), xt = S('xt');
      xf.type = xt.type = d ? 'date' : 'number'; xf.step = xt.step = d ? '' : 'any';
      if (s.ex) { xf.value = s.ex.from; xt.value = s.ex.to; }
      else {
        var r = slRange(), lo = slVal(r.x), hi = slVal(r.e - 1);
        if (d) {
          var mo = a.unit === 'month', y1 = mo ? Math.floor(hi / 12) : hi, m1 = mo ? hi - y1 * 12 + 1 : 12, last = new Date(y1, m1, 0).getDate();
          xf.value = slStart(lo, a.unit); xt.value = y1 + '-' + (m1 < 10 ? '0' : '') + m1 + '-' + (last < 10 ? '0' : '') + last;
        } else { xf.value = lo; xt.value = a.integer && a.step > 1 ? hi + a.step - 1 : hi; }
        // a folded end ("1998 or before", "… and above") starts from the real first or last value, so Apply alone loses nothing
        if (r.oLo && a.first != null) xf.value = a.first;
        if (r.oHi && a.last != null) xt.value = a.last;
      }
      S('xm').textContent = ''; S('ex').hidden = false; S('val').setAttribute('aria-expanded', 'true'); xf.focus();
    }
    function slClose(focus) {
      if (!S('ex')) return;
      S('ex').hidden = true; S('val').setAttribute('aria-expanded', 'false');
      if (focus) S('val').focus();
    }
    function slApply() {
      var d = slIsDate(), A = S('xf').value, Z = S('xt').value, m = S('xm'), day = /^\d{4}-\d{2}-\d{2}$/;
      if (A === '' || Z === '') { m.textContent = 'Fill in both boxes.'; return; }
      if (d && !(day.test(A) && day.test(Z))) { m.textContent = 'Type the dates in full.'; return; }
      if (d && (+A.slice(0, 4) < 1900 || +Z.slice(0, 4) > 2199)) { m.textContent = 'Pick dates from 1900 to 2199.'; return; }
      var a1 = d ? A : +A, z1 = d ? Z : +Z;
      if (!d && !(isFinite(a1) && isFinite(z1))) { m.textContent = 'Type a number in both boxes.'; return; }
      if (a1 > z1) { m.textContent = '“From” must come before “To”.'; return; }
      st.sl.ex = { from: a1, to: z1 }; st.sl.lo = st.sl.hi = null;
      var r = slRange(); S('lo').value = r.x; S('hi').value = r.e; slStack();
      slClose(true); slRecount();
    }
    // one Clear all: the slider and the bars clicked on the charts
    function slClearAll() {
      var s = st.sl; s.lo = s.hi = s.ex = null;
      clearTimeout(sl.timer); slClose(false);
      st.filters = [];
      sl.counting = true; slDraw();
      filtersChanged(); load();
    }

    // a row's widths add up to 12 (the last row may stop short); a chart hidden because the view has nothing to compare leaves the row
    function layout(charts) {
      var rows = [];
      charts.forEach(function (c) {
        if (c.hidden && !c.stepsAside && !design) return;         // designing: shown with its note, so it can be removed
        var r = c.row || 0;
        (rows[r] = rows[r] || []).push({ c: c, span: c.width || 4 });
      });
      rows = rows.filter(Boolean);
      rows.forEach(function (items, i) {
        var s = sum(items.map(function (it) { return it.span; }));
        if (s === 12 || (i === rows.length - 1 && s < 12)) return;
        var sp = items.map(function (it) { return Math.max(3, Math.round(it.span * 12 / s)); }), d = 12 - sum(sp);
        while (d) { var k = sp.indexOf(Math.max.apply(null, sp)); sp[k] += d > 0 ? 1 : -1; d += d > 0 ? -1 : 1; }
        items.forEach(function (it, k) { it.span = sp[k]; });
      });
      return rows;
    }

    function tileHtml(b, i) {
      var val = b.largest !== undefined ? esc(b.text) : b.value === null || b.value === undefined ? '–' : esc(b.average !== undefined ? nf1.format(b.value) : show(b.value));
      var exact = (b.count !== undefined || b.countDistinct !== undefined || b.sum !== undefined) && b.value !== null ? fmt(b.value) : '';
      var sp = b.spark && b.spark.points && b.spark.points.length >= 2
        ? '<div class="spk" data-spark="' + i + '" title="' + esc('Per year (' + b.spark.caption + '), ' + b.spark.points[0].label + '–' + b.spark.points[b.spark.points.length - 1].label) + '"></div>' : '';
      var meter = b.share !== undefined && b.share !== null
        ? '<div class="mtr" role="meter" aria-label="' + esc(b.label) + '" aria-valuemin="0" aria-valuemax="100" aria-valuenow="' + Math.round(b.share * 100) + '"><i style="width:' + Math.min(100, Math.max(0, b.share * 100)).toFixed(1) + '%"></i></div>' : '';
      return '<div class="tile"><div class="tl">' + esc(b.label) + '</div><div class="trow"><div class="tv" title="' + esc(exact || '') + '">' + val + '</div>' + sp + '</div>' + meter +
             (b.sub ? '<div class="ts">' + esc(b.sub) + '</div>' : '') + '</div>';
    }

    // ---------- one chart card ----------
    function clickable(c) { return canClick && c.click !== false; }
    function sel(c) { var f = st.filters.filter(function (x) { return x.ch === c.id; })[0]; return f || null; }
    function unit(c) { return c.unit || (c.sum !== undefined ? '' : 'records'); }
    function tipText(label, v, c, total) {
      var share = total && c.sum === undefined ? ' · ' + pct(v, total) : (total && v > 0 ? ' · ' + pct(v, total) + ' of the total' : '');
      var u = unit(c);
      return label + '\n' + fmt(v) + (u ? ' ' + u : '') + share;
    }
    // what a bar hands out: its key (to click) and its tooltip
    function attrs(c, key, label, v, total) {
      var t = ' data-tip="' + esc(tipText(label, v, c, total)) + '"';
      return clickable(c) ? ' data-ch="' + esc(c.id) + '" data-k="' + esc(key) + '" tabindex="0" role="button" aria-label="' + esc(label + ': ' + fmt(v)) + '"' + t : t;
    }
    // the same for an HTML button or row (it is already focusable; no role or tabindex)
    function hattrs(c, key, label, v, total) {
      var t = ' data-tip="' + esc(tipText(label, v, c, total)) + '" aria-label="' + esc(label + ': ' + fmt(v)) + '"';
      return clickable(c) ? ' data-ch="' + esc(c.id) + '" data-k="' + esc(key) + '"' + t : t;
    }

    function cardHtml(c, span, ri, j, nRows, nInRow) {
      var k = KIND[c.chart] || 'across', wide = c.chart === 'line' || c.chart === 'heatmap';
      var why = c.why || '';
      if (c.points && c.points[0] && c.points[0].fold) why += ' · ' + c.points[0].from + ' to ' + (c.points[0].upto - 1) + ' is mostly empty, so it is one point: ' + c.points[0].label;
      if (c.click === false) why += (why ? ' · ' : '') + 'personal: it cannot be clicked';
      var info = why ? '<span class="info" tabindex="0" role="img" aria-label="' + esc('How this chart was picked: ' + why) + '" data-tip="' + esc(why + '\nHow this chart was picked') + '">i</span>' : '';
      var ck = '';
      if (design) {
        // the chart's tools (shown on hover): its other types, then remove. A pie, donut or treemap cannot show a minus.
        var kinds = kindsFor(c), neg = (c.data || []).some(function (g) { return g.v < 0; });
        var kb = kinds.length > 1 ? kinds.map(function (x) {
          return '<button type="button" data-kind="' + x + '" data-ch="' + esc(c.id) + '" aria-pressed="' + (c.chart === x) + '" title="' + KNAME[x] + '" aria-label="' + KNAME[x] + '"' +
                 ((x === 'pie' || x === 'donut' || x === 'treemap') && neg ? ' disabled' : '') + '>' + IK[x] + '</button>';
        }).join('') + '<span class="vsep"></span>' : '';
        ck = '<div class="ck" role="group" aria-label="Chart options">' + kb + '<button type="button" data-rm="' + esc(c.id) + '" title="Remove from the dashboard" aria-label="Remove chart">' + IX + '</button></div>';
      }
      var head = '<header class="chd"><h3 title="' + esc(c.title) + '">' + esc(c.title) + '</h3>' + info + ck + '</header>';
      var inner;
      if (c.stepsAside) inner = '<div class="vd-aside">' + esc('Shows the whole company only. It comes back when the filters are cleared.') + '</div>';
      else if (c.hidden) inner = '<div class="vd-aside">' + esc((c.note || 'Nothing to compare in this view.') + ' It is hidden on the form; remove it, or keep it for when the view has more.') + '</div>';
      else inner = chartBody(c, k);
      // the edge to pull: between two charts, and after the last chart of the last row (it can grow into the gap)
      var rz = design && (j < nInRow - 1 || ri === nRows - 1) ? '<span class="rzx" title="Drag to change the width"></span>' : '';
      return '<article class="cd' + (wide ? ' w' : '') + '" style="--sp:' + span + '" data-id="' + esc(c.id) + '"' + (design ? ' data-r="' + ri + '" data-i="' + j + '"' : '') + '>' +
             head + '<div class="cb">' + inner + '</div>' + rz + '</article>';
    }

    function chartBody(c, k) {
      var fig = '<div class="fig" data-fig="' + esc(c.id) + '"></div>', s = sel(c);
      if (c.data && k === 'across') {
        var max = Math.max.apply(null, c.data.map(function (g) { return Math.abs(g.v); }).concat([1]));
        return '<div class="hb" role="list">' + c.data.map(function (g) {
          var tag = clickable(c) ? 'button type="button"' : 'div', end = clickable(c) ? 'button' : 'div';
          return '<' + tag + ' role="listitem" class="hbr' + (g.grey ? ' gy' : '') + (s && s.key !== g.key ? ' dm' : '') + (s && s.key === g.key ? ' sel' : '') + '"' + hattrs(c, g.key, g.label, g.v, c.total) + '>' +
                 '<span class="hbl" title="' + esc(g.label) + '">' + esc(g.label) + '</span><span class="hbt"><i style="width:' + (Math.abs(g.v) / max * 100).toFixed(1) + '%"></i></span><span class="hbv">' + esc(showc(c, g.v)) + '</span></' + end + '>';
        }).join('') + '</div>';
      }
      if (c.data && (k === 'pie' || k === 'donut')) {
        var ci = 0;
        c.data.forEach(function (g) { g.col = g.key === OTH ? GREY : g.key === BLANK ? GREY2 : PIEC[ci++ % PIEC.length]; });
        return '<div class="pie">' + fig + '<ul class="lg">' + c.data.map(function (g) {
          var tag = clickable(c) ? 'button type="button"' : 'div', end = clickable(c) ? 'button' : 'div';
          return '<li><' + tag + ' class="' + (s && s.key !== g.key ? 'dm' : '') + '"' + hattrs(c, g.key, g.label, g.v, c.total) + '><i style="background:' + g.col + '"></i><span title="' + esc(g.label) + '">' + esc(g.label) + '</span><em>' + esc(show(g.v)) + ' · ' + pct(g.v, c.total) + '</em></' + end + '></li>';
        }).join('') + '</ul></div>';
      }
      if (c.groups) {
        twoColours(c);
        if (k === 'heatmap') return fig + '<div class="hleg">less ' + RAMP.filter(function (x, i) { return i % 2 === 0; }).map(function (x) { return '<i style="background:' + x + '"></i>'; }).join('') + ' more · darkest = ' + esc(showc(c, c.max)) + (unit(c) ? ' ' + esc(unit(c)) : '') + ' · empty = none</div>';
        var leg = '<div class="sleg">' + c.series.map(function (x) { return '<span><i style="background:' + x.col + '"></i>' + esc(x.label) + '</span>'; }).join('') + '</div>';
        if (c.ordered) return leg + fig;
        return leg + '<div class="hb">' + c.groups.map(function (g, i) {
          return '<div class="sbr"><span class="hbl" title="' + esc(g.label) + '">' + esc(g.label) + '</span><span class="sbt">' + c.series.map(function (x, j) {
            var v = c.cells[i][j]; if (!v) return '';
            var key = g.key + SEP + x.key, dm = s && s.key !== key;
            return '<button type="button" class="' + (dm ? 'dm' : '') + '" style="flex:0 0 calc(' + (v / c.maxTotal * 100).toFixed(2) + '% - 2px);background:' + x.col + '"' +
                   (clickable(c) ? ' data-ch="' + esc(c.id) + '" data-k="' + esc(key) + '"' : '') + ' data-tip="' + esc(g.label + ' · ' + x.label + '\n' + fmt(v) + (unit(c) ? ' ' + unit(c) : '') + ' · ' + pct(v, g.total) + ' of ' + g.label) + '" aria-label="' + esc(g.label + ', ' + x.label + ': ' + fmt(v)) + '"></button>';
          }).join('') + '</span><span class="hbv">' + esc(show(g.total)) + '</span></div>';
        }).join('') + '</div>';
      }
      return fig;
    }
    function twoColours(c) { var ci = 0; c.series.forEach(function (x) { x.col = x.key === OTH ? GREY : x.key === BLANK ? GREY2 : PIEC[ci++ % PIEC.length]; }); }

    function drawChart(f, c) {
      var k = KIND[c.chart], s = sel(c);
      if (c.data && (k === 'pie' || k === 'donut')) drawPie(f, c, s, k === 'donut');
      else if (c.data && k === 'treemap') drawTreemap(f, c, s);
      else if (c.data) drawCols(f, c, c.data, s, c.total);
      else if (c.groups && k === 'heatmap') drawHeat(f, c, s);
      else if (c.groups) drawStackCols(f, c, s);
      else if (c.points) drawLine(f, c, s);
      else if (c.bins) drawSpread(f, c, s);
    }

    // ---------- the drawings (the prototype's, at real pixel size) ----------
    function svg(f, W, H, s, cls) { f.innerHTML = '<svg' + (cls ? ' class="' + cls + '"' : '') + ' width="' + W + '" height="' + H + '">' + s + '</svg>'; }
    function drawCols(f, c, d, s, total) {
      var W = f.clientWidth, H = f.clientHeight; if (!W || !H || !d.length) { f.innerHTML = ''; return; }
      var L = 6, R = 6, T = 20, B = 30, n = d.length, band = (W - L - R) / n, bw = Math.min(24, Math.max(3, band * 0.62));
      var max = niceMax(Math.max.apply(null, d.map(function (g) { return g.v; }).concat([0]))), y = function (v) { return T + (H - T - B) * (1 - Math.max(0, v) / max); }, base = H - B;
      var chars = Math.max(2, Math.floor(band / 6.4)), step = Math.max(1, Math.ceil(n / Math.max(1, Math.floor((W - L - R) / 42)))), showV = n <= 14 && band > 22;
      var o = '<line class="ax" x1="' + L + '" x2="' + (W - R) + '" y1="' + base + '" y2="' + base + '"/>';
      d.forEach(function (g, i) {
        var cx = L + band * (i + 0.5), top = y(g.v), h = Math.max(1, base - top), dim = s && s.key !== g.key;
        o += '<path d="' + topPath(cx - bw / 2, top, bw, h) + '" class="mk' + (g.grey ? ' gy' : '') + (dim ? ' dm' : '') + '"/>';
        if (showV) o += '<text x="' + cx + '" y="' + (top - 5) + '" text-anchor="middle">' + esc(showc(c, g.v)) + '</text>';
        if (i % step === 0) o += '<text class="xl" x="' + cx + '" y="' + (H - B + 17) + '" text-anchor="middle">' + esc(trunc(g.label, Math.max(chars, 4))) + '</text>';
        o += '<rect class="hit" x="' + (cx - band / 2) + '" y="' + (T - 16) + '" width="' + band + '" height="' + (base - T + 16) + '"' + attrs(c, g.key, g.label, g.v, total) + '/>';
      });
      svg(f, W, H, o);
    }
    function drawLine(f, c, s) {
      var pts = c.points, W = f.clientWidth, H = f.clientHeight; if (!W || !H || !pts.length) { f.innerHTML = ''; return; }
      var L = 40, R = 16, T = 14, B = 26, n = pts.length;
      var whole = c.average === undefined && pts.every(function (p) { return Math.abs(p.v - Math.round(p.v)) < 1e-9; });
      var ax = axisSteps(Math.max.apply(null, pts.map(function (p) { return p.v; }).concat([1])), whole), max = ax.max;
      var x = function (i) { return L + (W - L - R) * (n === 1 ? 0.5 : i / (n - 1)); }, y = function (v) { return T + (H - T - B) * (1 - v / max); };
      var o = '';
      for (var t = 0; t <= ax.n; t++) { var v = ax.step * t, yy = y(v); o += '<line class="' + (t ? 'gl' : 'ax') + '" x1="' + L + '" x2="' + (W - R) + '" y1="' + yy + '" y2="' + yy + '"/><text class="yl" x="' + (L - 6) + '" y="' + (yy + 4) + '" text-anchor="end">' + esc(Math.abs(ax.step - Math.round(ax.step)) < 1e-9 ? showc(c, v) : fmt(v)) + '</text>'; }
      var f0 = pts[0].fold && n > 1 ? 1 : 0;
      var path = pts.slice(f0).map(function (p, j) { return (j ? 'L' : 'M') + x(j + f0).toFixed(1) + ',' + y(p.v).toFixed(1); }).join('');
      o += '<path class="ar" d="' + path + 'L' + x(n - 1) + ',' + y(0) + 'L' + x(f0) + ',' + y(0) + 'Z"/><path class="ln" d="' + path + '"/>';
      if (f0) o += '<path class="ln dash" d="M' + x(0).toFixed(1) + ',' + y(pts[0].v).toFixed(1) + 'L' + x(1).toFixed(1) + ',' + y(pts[1].v).toFixed(1) + '"/><circle class="xd" cx="' + x(0).toFixed(1) + '" cy="' + y(pts[0].v).toFixed(1) + '" r="3.5"/>';
      var step = Math.max(1, Math.ceil(n / Math.max(1, Math.floor((W - L - R) / (W < 520 ? 56 : 42)))));
      pts.forEach(function (p, i) {
        if (!(i % step === 0 && !(f0 && i > 0 && i < step && x(i) - x(0) < 46))) return;
        // a label that would run past the right edge ends at the edge instead (15-Dec-2026: "Jul 2026" was cut off)
        var lab = String(p.axis || p.label), half = lab.length * 3.3, atEnd = x(i) + half > W - 2;
        o += '<text class="xl" x="' + (atEnd ? W - 2 : x(i)) + '" y="' + (H - 8) + '" text-anchor="' + (atEnd ? 'end' : 'middle') + '">' + esc(lab) + '</text>';
      });
      o += '<circle class="xd" cx="' + x(n - 1) + '" cy="' + y(pts[n - 1].v) + '" r="4"/>';
      if (s) { var si = pts.findIndex(function (p) { return String(p.key) === s.key; }); if (si >= 0) o += '<line class="xh" x1="' + x(si) + '" x2="' + x(si) + '" y1="' + T + '" y2="' + (H - B) + '"/><circle class="xd" cx="' + x(si) + '" cy="' + y(pts[si].v) + '" r="5"/>'; }
      o += '<line class="xh vd-xh" x1="0" x2="0" y1="' + T + '" y2="' + (H - B) + '" visibility="hidden"/><circle class="xd vd-xd" r="4" visibility="hidden"/>';
      var bw = (W - L - R) / Math.max(1, n - 1);
      pts.forEach(function (p, i) { o += '<rect class="hit" x="' + (x(i) - bw / 2) + '" y="' + T + '" width="' + bw + '" height="' + (H - T - B) + '" data-cx="' + x(i) + '" data-cy="' + y(p.v) + '"' + attrs(c, String(p.key), p.label, p.v, 0) + '/>'; });
      svg(f, W, H, o);
    }
    function drawSpread(f, c, s) {
      var d = c, W = f.clientWidth, H = f.clientHeight; if (!W || !H || !d.bins || !d.bins.length) { f.innerHTML = ''; return; }
      var L = 8, R = 8, T = 18, B = 28, n = d.bins.length, band = (W - L - R) / n;
      var max = niceMax(Math.max.apply(null, d.bins.map(function (b) { return Math.max(b.v, b.curve); }).concat([1]))), y = function (v) { return T + (H - T - B) * (1 - v / max); }, base = H - B;
      var o = '<line class="ax" x1="' + L + '" x2="' + (W - R) + '" y1="' + base + '" y2="' + base + '"/>', labels = '', hits = '';
      d.bins.forEach(function (b, i) {
        var x0 = L + band * i + 1, top = y(b.v), dim = s && s.key !== b.key;
        o += '<path d="' + topPath(x0, top, Math.max(1, band - 2), Math.max(1, base - top)) + '" class="mk lt' + (dim ? ' dm' : '') + '"/>';
        if (b.v && band > 24) labels += '<text x="' + (x0 + band / 2 - 1) + '" y="' + (top - 5) + '" text-anchor="middle">' + esc(show(b.v)) + '</text>';
        if (i % (W < 520 ? 2 : 1) === 0) labels += '<text class="xl" x="' + (L + band * i) + '" y="' + (H - 9) + '" text-anchor="' + (i ? 'middle' : 'start') + '">' + esc(fmt(b.x0)) + '</text>';
        hits += '<rect class="hit" x="' + (L + band * i) + '" y="' + (T - 14) + '" width="' + band + '" height="' + (base - T + 14) + '"' + attrs(c, b.key, b.label, b.v, d.n) + '/>';
      });
      var cp = d.bins.map(function (b, i) { return (i ? 'L' : 'M') + (L + band * (i + 0.5)).toFixed(1) + ',' + y(b.curve).toFixed(1); }).join('');
      o += '<path class="cv" d="' + cp + '"/>' + labels + '<text class="xl" x="' + (L + 2) + '" y="' + (T - 4) + '">average ' + esc(nf1.format(d.mean)) + '</text>' + hits;
      svg(f, W, H, o);
    }
    function drawPie(f, c, s, donut) {
      var W = f.clientWidth, H = f.clientHeight; if (!W || !H) return;
      var d = c.data, tot = sum(d.map(function (g) { return Math.max(0, g.v); })) || 1, r = Math.max(10, Math.min(W, H) / 2 - 6), cx = W / 2, cy = H / 2;
      var a0 = -Math.PI / 2, o = '';
      d.forEach(function (g) {
        var a1 = a0 + Math.max(0, g.v) / tot * Math.PI * 2, dim = s && s.key !== g.key;
        var p = d.length === 1 ? 'M' + cx + ',' + (cy - r) + 'A' + r + ',' + r + ' 0 1 1 ' + (cx - 0.01) + ',' + (cy - r) + 'Z'
              : 'M' + cx + ',' + cy + 'L' + (cx + r * Math.cos(a0)) + ',' + (cy + r * Math.sin(a0)) + 'A' + r + ',' + r + ' 0 ' + (a1 - a0 > Math.PI ? 1 : 0) + ' 1 ' + (cx + r * Math.cos(a1)) + ',' + (cy + r * Math.sin(a1)) + 'Z';
        o += '<path class="sl' + (dim ? ' dm' : '') + '" d="' + p + '" fill="' + g.col + '"' + attrs(c, g.key, g.label, g.v, c.total) + '/>';
        a0 = a1;
      });
      if (donut) o += '<circle cx="' + cx + '" cy="' + cy + '" r="' + (r * 0.58).toFixed(1) + '" fill="#fff" pointer-events="none"/><text class="ctr" x="' + cx + '" y="' + (cy + 3) + '" text-anchor="middle">' + esc(show(c.total)) + '</text><text class="ctr2" x="' + cx + '" y="' + (cy + 18) + '" text-anchor="middle">' + esc(unit(c) || 'in total') + '</text>';
      svg(f, W, H, o);
    }
    function squarify(items, x, y, w, h) {
      var out = [], total = sum(items.map(function (i) { return i.v; })); if (!total || w <= 0 || h <= 0) return out;
      var sc = (w * h) / total, rest = items.map(function (it) { return { it: it, a: it.v * sc }; }), rx = x, ry = y, rw = w, rh = h;
      var worst = function (row, side) { var s = sum(row.map(function (r) { return r.a; })), mx = Math.max.apply(null, row.map(function (r) { return r.a; })), mn = Math.min.apply(null, row.map(function (r) { return r.a; })); return Math.max(side * side * mx / (s * s), (s * s) / (side * side * mn)); };
      while (rest.length) {
        var side = Math.min(rw, rh), row = [rest[0]], i = 1;
        while (i < rest.length && worst(row.concat([rest[i]]), side) <= worst(row, side)) { row.push(rest[i]); i++; }
        var s = sum(row.map(function (r) { return r.a; }));
        if (rw >= rh) { var cw = s / rh, cy = ry; row.forEach(function (r) { var chh = r.a / cw; out.push({ it: r.it, x: rx, y: cy, w: cw, h: chh }); cy += chh; }); rx += cw; rw -= cw; }
        else { var ch2 = s / rw, cx = rx; row.forEach(function (r) { var cww = r.a / ch2; out.push({ it: r.it, x: cx, y: ry, w: cww, h: ch2 }); cx += cww; }); ry += ch2; rh -= ch2; }
        rest = rest.slice(row.length);
      }
      return out;
    }
    function drawTreemap(f, c, s) {
      var W = f.clientWidth, H = f.clientHeight; if (!W || !H) return;
      var o = '';
      squarify(c.data.filter(function (g) { return g.v > 0; }), 0, 0, W, H).forEach(function (r) {
        var g = r.it, dim = s && s.key !== g.key;
        o += '<rect class="tm' + (dim ? ' dm' : '') + '" x="' + r.x.toFixed(1) + '" y="' + r.y.toFixed(1) + '" width="' + Math.max(0.5, r.w).toFixed(1) + '" height="' + Math.max(0.5, r.h).toFixed(1) + '" fill="' + (g.grey ? GREY : '#2a78d6') + '"' + attrs(c, g.key, g.label, g.v, c.total) + '/>';
        if (r.w > 44 && r.h > 20) { o += '<text class="in' + (g.grey ? ' dk' : '') + '" x="' + (r.x + 6).toFixed(1) + '" y="' + (r.y + 15).toFixed(1) + '">' + esc(trunc(g.label, Math.floor((r.w - 10) / 6.4))) + '</text>'; if (r.h > 36) o += '<text class="in' + (g.grey ? ' dk' : '') + '" x="' + (r.x + 6).toFixed(1) + '" y="' + (r.y + 30).toFixed(1) + '" opacity=".85">' + esc(show(g.v)) + '</text>'; }
      });
      svg(f, W, H, o);
    }
    function drawStackCols(f, c, s) {
      var W = f.clientWidth, H = f.clientHeight; if (!W || !H || !c.groups.length) { f.innerHTML = ''; return; }
      var L = 6, R = 6, T = 20, B = 30, n = c.groups.length, band = (W - L - R) / n, bw = Math.min(30, Math.max(4, band * 0.62));
      var max = niceMax(c.maxTotal), y = function (v) { return T + (H - T - B) * (1 - v / max); }, base = H - B, u = unit(c);
      var o = '<line class="ax" x1="' + L + '" x2="' + (W - R) + '" y1="' + base + '" y2="' + base + '"/>';
      c.groups.forEach(function (g, i) {
        var cx = L + band * (i + 0.5), acc = 0;
        c.series.forEach(function (x, j) {
          var v = c.cells[i][j]; if (!v) return;
          var y1 = y(acc + v), y0 = y(acc), key = g.key + SEP + x.key, dim = s && s.key !== key;
          o += '<rect class="hc' + (dim ? ' dm' : '') + '" x="' + (cx - bw / 2).toFixed(1) + '" y="' + y1.toFixed(1) + '" width="' + bw.toFixed(1) + '" height="' + Math.max(1, y0 - y1 - 2).toFixed(1) + '" fill="' + x.col + '"' +
               (clickable(c) ? ' data-ch="' + esc(c.id) + '" data-k="' + esc(key) + '" tabindex="0" role="button"' : '') + ' aria-label="' + esc(g.label + ', ' + x.label + ': ' + fmt(v)) + '" data-tip="' + esc(g.label + ' · ' + x.label + '\n' + fmt(v) + (u ? ' ' + u : '') + ' · ' + pct(v, g.total) + ' of ' + g.label) + '"/>';
          acc += v;
        });
        o += '<text x="' + cx + '" y="' + (y(acc) - 5) + '" text-anchor="middle">' + esc(show(g.total)) + '</text><text class="xl" x="' + cx + '" y="' + (H - B + 17) + '" text-anchor="middle">' + esc(trunc(g.label, Math.max(4, Math.floor(band / 6.4)))) + '</text>';
      });
      svg(f, W, H, o);
    }
    function drawHeat(f, c, s) {
      var W = f.clientWidth, H = f.clientHeight; if (!W || !H || !c.groups.length || !c.series.length) { f.innerHTML = ''; return; }
      var lw = Math.min(180, Math.max(84, W * 0.3)), flat = (W - lw - 4) / c.series.length >= 64, small = H < 220 && !flat, top = flat ? 22 : small ? 46 : 88, rp = flat ? 4 : small ? 26 : 34;
      var rh = Math.max(9, Math.min(24, (H - top - 4) / c.groups.length)), cw = (W - lw - rp) / c.series.length, fs = rh < 16 ? ' style="font-size:9px"' : '', u = unit(c);
      var o = '';
      c.series.forEach(function (x, j) { o += flat ? '<text class="xl"' + fs + ' x="' + (lw + cw * (j + 0.5)).toFixed(1) + '" y="' + (top - 8) + '" text-anchor="middle">' + esc(trunc(x.label, Math.max(5, Math.floor((cw - 8) / 6.2)))) + '</text>'
                                                     : '<text class="xl"' + fs + ' transform="translate(' + (lw + cw * (j + 0.5) + 3).toFixed(1) + ',' + (top - 6) + ') rotate(-50)">' + esc(trunc(x.label, small ? 9 : 16)) + '</text>'; });
      c.groups.forEach(function (g, i) {
        var yy = top + i * rh;
        o += '<text' + fs + ' x="' + (lw - 8) + '" y="' + (yy + rh / 2 + (rh < 16 ? 3 : 4)).toFixed(1) + '" text-anchor="end">' + esc(trunc(g.label, Math.max(6, Math.floor((lw - 12) / (rh < 16 ? 5.2 : 6.4))))) + '</text>';
        c.series.forEach(function (x, j) {
          var v = c.cells[i][j], key = g.key + SEP + x.key, dim = s && s.key !== key, ix = c.max && v > 0 ? rampIx(Math.sqrt(v / c.max)) : -1;
          o += '<rect class="hc' + (dim ? ' dm' : '') + '" x="' + (lw + cw * j + 1).toFixed(1) + '" y="' + (yy + 1).toFixed(1) + '" width="' + Math.max(1, cw - 2).toFixed(1) + '" height="' + Math.max(1, rh - 2).toFixed(1) + '" rx="2" fill="' + (ix < 0 ? '#f1f1ef' : RAMP[ix]) + '" data-tip="' + esc(g.label + ' · ' + x.label + '\n' + fmt(v) + (u ? ' ' + u : '')) + '"' +
               (v > 0 && clickable(c) ? ' data-ch="' + esc(c.id) + '" data-k="' + esc(key) + '" tabindex="0" role="button"' : '') + '/>';
          if (v > 0 && cw >= 30 && rh >= 16) o += '<text class="in' + (ix < 6 ? ' dk' : '') + '" x="' + (lw + cw * (j + 0.5)).toFixed(1) + '" y="' + (yy + rh / 2 + 4) + '" text-anchor="middle">' + esc(showc(c, v)) + '</text>';
        });
      });
      svg(f, W, H, o);
    }
    function drawSpark(el2, pts) {
      var W = el2.clientWidth, H = el2.clientHeight; if (!W || !H || pts.length < 2) { el2.innerHTML = ''; return; }
      var max = Math.max.apply(null, pts.map(function (p) { return p.v; }).concat([1])), L = 28, R = 28, x = function (i) { return L + (W - L - R) * i / (pts.length - 1); }, y = function (v) { return 3 + (H - 6) * (1 - v / max); };
      var d = pts.map(function (p, i) { return (i ? 'L' : 'M') + x(i).toFixed(1) + ',' + y(p.v).toFixed(1); }).join('');
      el2.innerHTML = '<svg width="' + W + '" height="' + H + '"><path d="' + d + '" fill="none" stroke="#9a9aa1" stroke-width="1.5" stroke-linejoin="round"/><circle cx="' + x(pts.length - 1) + '" cy="' + y(pts[pts.length - 1].v) + '" r="3" fill="#2a78d6"/><text class="xl" x="0" y="' + (H / 2 + 4) + '" style="font-size:10px">' + esc(pts[0].label) + '</text><text class="xl" x="' + W + '" y="' + (H / 2 + 4) + '" text-anchor="end" style="font-size:10px">' + esc(pts[pts.length - 1].label) + '</text></svg>';
    }

    // ---------- clicks: a point hands back its conditions; the counter recounts everything else ----------
    function cap(col) { return (st.res && st.res.captions && st.res.captions[col]) || col; }
    function toggle(chId, key) {
      var c = st.charts[chId]; if (!c || !clickable(c)) return;
      var had = st.filters.filter(function (f) { return f.ch === chId; })[0];
      st.filters = st.filters.filter(function (f) { return f.ch !== chId; });
      if (!(had && had.key === key)) {
        var f = filterFor(c, key);
        if (f) st.filters.push(f);
      }
      filtersChanged();
      load();
    }
    function filterFor(c, key) {
      var where = null, text = null;
      if (c.data) {
        var g = c.data.filter(function (x) { return x.key === key; })[0]; if (!g) return null;
        where = g.where; text = cap(c.by) + ': ' + (key === OTH ? 'all others (' + g.others + ')' : g.label);
      } else if (c.groups) {
        var p = key.split(SEP), a = c.groups.filter(function (x) { return x.key === p[0]; })[0], b = c.series.filter(function (x) { return x.key === p[1]; })[0]; if (!a || !b) return null;
        where = (a.where || []).concat(b.where || []); text = cap(c.by) + ': ' + a.label + ' · ' + cap(c.split) + ': ' + b.label;
      } else if (c.points) {
        var pt = c.points.filter(function (x) { return String(x.key) === key; })[0]; if (!pt) return null;
        where = pt.where; text = cap(c.by) + ': ' + (pt.fold ? 'before ' + pt.upto : pt.label);
      } else if (c.bins) {
        var bn = c.bins.filter(function (x) { return x.key === key; })[0]; if (!bn) return null;
        where = bn.where; text = cap(c.by) + ': ' + bn.label;
      }
      if (!where || !where.length) return null;
      return { ch: c.id, key: key, where: where, text: text };
    }

    function tipAt(x, y, text) {
      var p = String(text).split('\n');
      tip.innerHTML = '<b>' + esc(p[1] || '') + '</b><br>' + esc(p[0]);
      tip.hidden = false;
      var w = tip.offsetWidth, h = tip.offsetHeight;
      tip.style.left = Math.max(6, Math.min(innerWidth - w - 6, x + 12)) + 'px';
      tip.style.top = Math.max(6, y - h - 10) + 'px';
    }
    function crosshair(m, on) {
      var svgEl = m.ownerSVGElement; if (!svgEl) return;
      var xh = svgEl.querySelector('.vd-xh'), xd = svgEl.querySelector('.vd-xd');
      if (!xh || !xd) return;
      if (on) { xh.setAttribute('x1', m.dataset.cx); xh.setAttribute('x2', m.dataset.cx); xd.setAttribute('cx', m.dataset.cx); xd.setAttribute('cy', m.dataset.cy); }
      xh.setAttribute('visibility', on ? 'visible' : 'hidden'); xd.setAttribute('visibility', on ? 'visible' : 'hidden');
    }

    // ---------- designing: every change is made on the card (what the form keeps); the counter recounts when the numbers change ----------
    function changed() { tools(); if (st.opts.onChange) st.opts.onChange(st.card); }
    function remember() { undoStack.push(JSON.stringify(st.card)); if (undoStack.length > 40) undoStack.shift(); }
    function findChart(id) {
      var rows = (st.card && st.card.rows) || [];
      for (var r = 0; r < rows.length; r++) for (var j = 0; j < rows[r].length; j++) if (rows[r][j].id === id) return { r: r, j: j, c: rows[r][j] };
      return null;
    }
    function workRows() { return st.card.rows.map(function (r) { return { items: r.map(function (c) { return { id: c.id, span: c.width || 4 }; }) }; }); }
    // a new layout (moved, resized, removed): the numbers do not change, so the answer is laid out again without asking the server
    function commitRows(W) {
      var all = {};
      st.card.rows.forEach(function (r) { r.forEach(function (c) { all[c.id] = c; }); });
      st.card.rows = W.map(function (r) { return r.items.map(function (it) { var c = all[it.id]; c.width = it.span; return c; }); });
      var byId = {}, out = [];
      (st.res.charts || []).forEach(function (c) { byId[c.id] = c; });
      st.card.rows.forEach(function (row, ri) { row.forEach(function (c) { var a = byId[c.id]; if (a) { a.row = ri; a.width = c.width; out.push(a); } }); });
      st.res.charts = out;
      render(); changed();
    }
    function setKind(id, k) { var f = findChart(id); if (!f || f.c.chart === k) return; remember(); f.c.chart = k; load().then(changed); }
    function removeChart(id) {
      var f = findChart(id); if (!f) return;
      remember();
      var W = workRows(); W[f.r].items.splice(f.j, 1);
      commitRows(tidyRows(W));
      toast('Removed “' + f.c.title + '”.', 'Undo', undo);
    }
    function undo() { if (!undoStack.length || drag) return; st.card = JSON.parse(undoStack.pop()); load().then(changed); }
    function reset() { remember(); st.card = null; load().then(function () { changed(); toast('Back to the program\'s picks.', 'Undo', undo); }); }
    // "Add a chart": the counter's list of charts for columns the dashboard does not use yet
    function openAdd(host) {
      var head = '<h4>Add a chart<span class="addh"><button type="button" class="own-open" data-act="ownopen">Make my own chart</button>' +
                 '<button type="button" data-act="addclose" aria-label="Close">×</button></span></h4>';
      host.innerHTML = '<div class="addl">' + head + '<p class="vd-wait">Looking at the view\'s columns…</p></div>';
      var my = ++st.addSeq;
      // the list and the "Make my own chart" boxes' choices come in one answer (ownColumns)
      st.ownCols = null;
      st.ownWait = Promise.resolve().then(function () { return st.opts.fetch({ view: st.opts.view, dashboard: st.card, suggestOnly: true, ownColumns: true }); });
      st.ownWait.then(function (res) {
        if (my !== st.addSeq || !el.contains(host)) return;
        var list = res && res.ok ? res.more || [] : null;
        st.addList = list;
        host.querySelector('.addl').innerHTML = head + (list === null ? '<p>' + esc((res && res.error) || 'The list could not be read.') + '</p>'
          : list.length ? list.map(function (c, i) { return '<button type="button" class="it" data-add="' + i + '">' + esc(c.title) + '<span>' + esc(KNAME[c.chart] || c.chart) + ' · ' + esc(c.why || '') + '</span></button>'; }).join('')
          : '<p>Every column that can be charted is already on the dashboard.</p>');
      }, function (e) { if (el.contains(host)) host.querySelector('.addl').innerHTML = head + '<p>' + esc('The list could not be read (' + (e && e.message || e) + ').') + '</p>'; });
    }
    function addChart(i) {
      var c = st.addList && st.addList[i]; if (!c) return;
      placeChart(c);
    }
    // ---------- "Make my own chart" (14-Dec-2026): the window, its boxes and the Preview ----------
    // The boxes: each lists what matches as you type (every typed word in the name); arrows / Enter / Tab / click pick, Escape closes
    // the list (then the window). The choices come from the server (ownColumns: the view's columns by kind, its years); the Preview
    // is the server's own chart for the boxes (own), counted like any chart; "Add this chart" puts that chart on the dashboard.
    var OWNBOX = [
      { k: 'm', sec: 'Data', label: 'What to show', ph: 'what to count or add up', keep: true, tip: 'Count employees or records, or the total or average of a number column.' },
      { k: 'by', label: 'Group by', ph: 'pick a column', tip: 'The column that makes the bars or slices. A date makes a line, one point per year; a number is grouped into bands.' },
      { k: 'split', label: 'Split by', ph: 'nothing', tip: 'Optional: a second column that splits each bar (or makes the columns of a grid).' },
      { k: 'year', sec: 'Filter', label: 'Year', ph: 'all years', tip: 'Optional: one year only. Which date decides it is set for the view in the View Builder list.' },
      { k: 'oc', label: 'Only where', ph: 'no condition', tip: 'Optional: count only the records where this column has one value.' },
      { k: 'ov', label: 'Value', ph: 'pick a value', tip: 'The value of the column picked in Only where.' }
    ];
    function ownKindOf(col) { var o = st.ownCols || {}; return (o.words || []).some(function (x) { return x.col === col; }) ? 'word' : (o.dates || []).some(function (x) { return x.col === col; }) ? 'date' : (o.numbers || []).some(function (x) { return x.col === col; }) ? 'num' : ''; }
    function ownOptsFor(k, ch) {
      var o = st.ownCols; if (!o) return [];
      var words = (o.words || []).map(function (x) { return { v: x.col, name: x.caption, tag: 'words · ' + fmt(x.values) + ' values' }; });
      var nums = (o.numbers || []).map(function (x) { return { v: x.col, name: x.caption, tag: 'number · in bands' + (x.balance ? ' · a balance' : '') }; });
      if (k === 'm') {
        var m = [];
        if (o.people) m.push({ v: 'emp', name: 'Number of employees', tag: 'count' });
        m.push({ v: 'rows', name: 'Number of records', tag: 'count' });
        (o.numbers || []).forEach(function (x) {
          if (x.total) m.push({ v: 'sum:' + x.col, name: 'Total ' + x.caption, tag: x.balance ? 'a balance: each person\'s latest' : 'adds up' });
          m.push({ v: 'avg:' + x.col, name: 'Average ' + x.caption, tag: x.balance ? 'a balance: each person\'s latest' : 'per record' });
        });
        return m;
      }
      if (k === 'by') return words.concat((o.dates || []).map(function (x) { return { v: x.col, name: x.caption, tag: 'date · a line per year' }; }), nums);
      if (k === 'split') return [{ v: null, name: 'nothing' }].concat(words, nums).filter(function (x) { return x.v === null || x.v !== ch.by; });
      if (k === 'year') return [{ v: null, name: 'all years' }].concat((o.years || []).map(function (y) { return { v: y.v, name: y.name, find: y.find }; }));
      if (k === 'oc') return [{ v: null, name: 'no condition' }].concat(words.filter(function (x) { return x.v !== ch.by && x.v !== ch.split; }));
      if (k === 'ov') {
        if (!ch.oc) return [];
        var vals = st.ownVals && st.ownVals[ch.oc];
        if (!vals) { ownLoadValues(ch.oc); return []; }
        // the value carries its column: picking another column empties it
        return vals.map(function (x) { return { v: JSON.stringify([ch.oc, x.v]), name: x.v, tag: fmt(x.n) + ' records' }; });
      }
      return [];
    }
    function ownLoadValues(col) {
      st.ownVals = st.ownVals || {};
      if (st.ownVals['?' + col]) return;
      st.ownVals['?' + col] = true;
      Promise.resolve().then(function () { return st.opts.fetch({ view: st.opts.view, dashboard: st.card, ownValues: col }); }).then(function (res) {
        st.ownVals[col] = res && res.ok ? res.values || [] : [];
        var ov = st.ownDlg && st.ownDlg.querySelector('[data-own="ov"]');
        if (ov && document.activeElement === ov) ownList(ov, true);
      }, function () { st.ownVals[col] = []; delete st.ownVals['?' + col]; });
    }
    function ownBoxOff(k, ch) {
      if (k === 'split' && ch.split && ch.split === ch.by) delete ch.split;
      if (k === 'oc' && ch.oc && (ch.oc === ch.by || ch.oc === ch.split)) { delete ch.oc; delete ch.ov; }
      if (k === 'ov' && ch.ov !== undefined && (!ch.oc || JSON.parse(ch.ov)[0] !== ch.oc)) delete ch.ov;
      if ((k === 'split' || k === 'year') && ch.by && ownKindOf(ch.by) === 'date') return 'not with a date (it is one line)';
      if (k === 'ov' && !ch.oc) return 'pick a column first';
      return '';
    }
    // what the server is asked for (null + a hint while something is missing)
    function ownMake(ch) {
      if (!ch.by) return { ok: false, hint: 'Pick a column in Group by to see the chart here.' };
      if (ch.oc && ch.ov === undefined) return { ok: false, hint: 'Pick a Value, or set Only where back to “no condition”.' };
      var o = st.ownCols || {}, kb = ownKindOf(ch.by);
      var req = { m: ch.m || 'rows', people: o.people ? o.people.col : null, by: ch.by, byKind: kb };
      if (kb !== 'date') {
        if (ch.split) { req.split = ch.split; req.splitKind = ownKindOf(ch.split); }
        if (ch.year) req.year = ch.year;
      }
      if (ch.oc && ch.ov !== undefined) { req.oc = ch.oc; req.ov = JSON.parse(ch.ov)[1]; }
      return { ok: true, own: req };
    }
    function ownOpts(k) { return ownOptsFor(k, st.own) || []; }
    function ownPick(k) {
      var v = st.own[k] === undefined ? null : st.own[k];
      return ownOpts(k).filter(function (x) { return x.v === v; })[0] || null;
    }
    var PIE = '<svg width="72" height="72" viewBox="0 0 24 24" fill="#c4c4c4" aria-hidden="true"><path d="M11 3a9 9 0 1 0 9 10h-9z"/><path d="M13 1v10h10A10 10 0 0 0 13 1z"/></svg>';
    function ownDialogHtml() {
      var sec = null;
      return '<div class="vdash vo-box" role="dialog" aria-modal="true" aria-labelledby="voT" tabindex="-1">' +
        '<div class="vo-h"><b id="voT">Make my own chart</b><button type="button" class="vo-x" data-vo="cancel" aria-label="Close">×</button></div>' +
        '<div class="vo-body"><div class="own vo-form"><div class="vo-tabs"><span class="on">Chart</span></div>' +
        OWNBOX.map(function (b) {
          var id = 'own-' + b.k, h = '';
          if (b.sec && b.sec !== sec) { sec = b.sec; h = '<div class="vo-sec">' + esc(sec) + '</div>'; }
          return h + '<div class="vo-row" data-row="' + b.k + '"><label for="' + id + '">' + esc(b.label) + (b.tip ? '<i class="vo-i" title="' + esc(b.tip) + '">i</i>' : '') + '</label>' +
            '<span class="ocb"><input type="text" id="' + id + '" role="combobox" aria-autocomplete="list" aria-expanded="false" aria-controls="' + id + '-lb" autocomplete="off" spellcheck="false"' +
            ' placeholder="' + esc(b.ph) + '" value="" data-own="' + b.k + '"><ul class="olb" role="listbox" id="' + id + '-lb" aria-label="' + esc(b.label) + '" hidden></ul></span></div>';
        }).join('') + '</div>' +
        '<div class="vo-right"><div class="vo-prev"><h3>Preview<span class="vo-kind"></span></h3><div class="vo-pv"></div><div class="vo-notes" aria-live="polite"></div></div>' +
        '<div class="vo-btns"><button type="button" class="vo-add" data-vo="add" disabled>Add this chart</button><button type="button" class="vo-cancel" data-vo="cancel">Cancel</button></div></div></div></div>';
    }
    function ownOpen() {
      if (st.ownDlg) return;
      var ov = document.createElement('div');
      ov.className = 'vdash-own';
      ov.innerHTML = ownDialogHtml();
      document.body.appendChild(ov);
      st.ownDlg = ov;
      st.own = {};
      st.ownUnbind = ownBind(ov);
      ov.addEventListener('click', function (e) { var b = e.target.closest('[data-vo]'); if (!b) return; if (b.dataset.vo === 'add') ownAdd(); else ownClose(); });
      // Escape: an open list closes first (ownKey marks it handled); then this window, not the Design window under it
      ov.addEventListener('keydown', function (e) { if (e.key === 'Escape' && !e.defaultPrevented) { e.preventDefault(); e.stopPropagation(); ownClose(); } });
      var bx = ov.querySelector('.vo-box'), form = ov.querySelector('.own');
      setTimeout(function () { if (bx) bx.focus(); }, 0);
      // the boxes' choices: from the "Add a chart" answer (asked for when the list opened)
      if (st.ownCols) { ownStart(form); return; }
      ownEmpty(bx, 'Looking at the view\'s columns…', false);
      [].slice.call(form.querySelectorAll('[data-own]')).forEach(function (i) { i.disabled = true; });
      (st.ownWait || Promise.reject(new Error('no list'))).then(function (res) {
        if (st.ownDlg !== ov) return;
        if (!(res && res.ok && res.own)) { ownEmpty(bx, (res && res.error) || 'The view\'s columns could not be read.', true); return; }
        st.ownCols = res.own; ownStart(form);
      }, function (e) { if (st.ownDlg === ov) ownEmpty(bx, 'The view\'s columns could not be read (' + (e && e.message || e) + ').', true); });
    }
    function ownStart(form) {
      st.own = { m: st.ownCols && st.ownCols.people ? 'emp' : 'rows' };     // each chart starts from the first box only
      [].slice.call(form.querySelectorAll('[data-own]')).forEach(function (i) { i.disabled = false; });
      updateOwn(form);
    }
    function ownClose() {
      var ov = st.ownDlg; if (!ov) return;
      var bx = ov.querySelector('.vo-box');
      if (bx && bx._pv) { bx._pv.destroy(); bx._pv = null; }
      if (st.ownUnbind) st.ownUnbind();
      st.ownSeq = (st.ownSeq || 0) + 1;
      ov.remove(); st.ownDlg = null; st.ownUnbind = null; st.own = null;
      var b = el.querySelector('[data-act="ownopen"]'); if (b) b.focus();
    }
    function ownAdd() {
      var f = st.ownDlg && st.ownDlg.querySelector('.own'), r = f && f._own;
      if (!r) return;
      ownClose();
      if (r.fills) { st.card.fills = st.card.fills || {}; Object.keys(r.fills).forEach(function (k) { if (!st.card.fills[k]) st.card.fills[k] = r.fills[k]; }); }
      placeChart(r.chart, true);
    }
    function ownEmpty(bx, text, no) {
      if (bx._pv) { bx._pv.destroy(); bx._pv = null; }
      bx.querySelector('.vo-kind').textContent = '';
      bx.querySelector('.vo-pv').innerHTML = '<div class="vo-empty' + (no ? ' no' : '') + '">' + PIE + '<p>' + esc(text || '') + '</p></div>';
    }
    // the Preview: the server picks the chart for the boxes and counts it alone; drawn as the dashboard draws it (view only)
    function ownPreview(bx, r) {
      var key = r && r.ok ? JSON.stringify(r.own) : 'x' + ((r && r.hint) || '');
      if (key === bx._pvKey) return;
      bx._pvKey = key;
      var form = bx.querySelector('.own'), add = bx.querySelector('[data-vo="add"]'), notes = bx.querySelector('.vo-notes');
      form._own = null; add.disabled = true; notes.innerHTML = '';
      var my = st.ownSeq = (st.ownSeq || 0) + 1;
      if (!(r && r.ok)) { ownEmpty(bx, r && r.hint, false); return; }
      bx.classList.add('vo-busy');
      if (!bx._pv) ownEmpty(bx, 'Counting…', false);
      Promise.resolve().then(function () { return st.opts.fetch({ view: st.opts.view, dashboard: st.card, own: r.own }); }).then(function (res) {
        if (my !== st.ownSeq || st.ownDlg !== bx.parentNode) return;
        bx.classList.remove('vo-busy');
        var c = res && res.ok && res.charts && res.charts[0];
        notes.innerHTML = (res && res.notes || []).filter(function (n) { return !/is hidden/.test(n); }).map(function (n) { return '<p>' + esc(n) + '</p>'; }).join('');
        if (!res || !res.ok) { ownEmpty(bx, (res && res.error) || 'No answer from the server.', true); return; }
        if (res.own && res.own.message) { ownEmpty(bx, res.own.message, true); return; }
        if (res.empty || res.one) { ownEmpty(bx, res.message, true); return; }
        if (!c || c.hidden) { ownEmpty(bx, (c && c.note) || 'This chart cannot be shown.', true); return; }
        var chart = JSON.parse(JSON.stringify(res.dashboard.rows[0][0]));
        bx.querySelector('.vo-kind').textContent = KNAME[chart.chart] || chart.chart;
        var shown = JSON.parse(JSON.stringify(res));
        shown.notes = [];
        if (bx._pv) { bx._pv.destroy(); bx._pv = null; }
        var pv = bx.querySelector('.vo-pv');
        pv.innerHTML = '<div></div>';
        bx._pv = mount(pv.firstChild, { view: st.opts.view, dashboard: res.dashboard, clickToFilter: false, fetch: function () { return Promise.resolve(shown); } });
        form._own = { chart: chart, fills: res.dashboard.fills };
        add.disabled = false;
      }, function (e) {
        if (my !== st.ownSeq) return;
        bx.classList.remove('vo-busy');
        ownEmpty(bx, 'The server could not be reached (' + (e && e.message || e) + ').', true);
      });
    }
    function ownBind(root) {
      var isBox = function (t) { return t && t.matches && t.matches('.own [data-own]'); };
      var h = {
        input: function (e) { if (isBox(e.target)) ownList(e.target, true); },
        keydown: function (e) { if (isBox(e.target)) ownKey(e); },
        focusin: function (e) { if (isBox(e.target)) { e.target.select(); ownList(e.target, true); } },
        focusout: function (e) { if (isBox(e.target)) ownLeave(e.target); },
        click: function (e) { if (isBox(e.target) && e.target.parentNode.querySelector('.olb').hidden) ownList(e.target, true); },
        mousedown: function (e) {
          var li = e.target.closest && e.target.closest('.olb li[data-i]'); if (!li) return;
          e.preventDefault();
          ownChoose(li.closest('.ocb').querySelector('[data-own]'), li.closest('.olb')._opts[+li.dataset.i]);
        }
      };
      Object.keys(h).forEach(function (k) { root.addEventListener(k, h[k]); });
      var onSc = function () { var i = root.querySelector('.ocb[data-open] [data-own]'); if (i) ownPlace(i); };
      addEventListener('scroll', onSc, { passive: true, capture: true });
      addEventListener('resize', onSc);
      return function () { Object.keys(h).forEach(function (k) { root.removeEventListener(k, h[k]); }); removeEventListener('scroll', onSc, { capture: true }); removeEventListener('resize', onSc); };
    }
    function ownPlace(inp) {   // the list floats over the window (it scrolls), under its box
      var lb = inp.parentNode.querySelector('.olb'), r = inp.getBoundingClientRect(), below = innerHeight - r.bottom;
      lb.style.left = r.left + 'px'; lb.style.minWidth = Math.max(r.width, 260) + 'px';
      if (below < 200 && r.top > below) { lb.style.top = ''; lb.style.bottom = (innerHeight - r.top + 2) + 'px'; lb.style.maxHeight = Math.min(300, r.top - 12) + 'px'; }
      else { lb.style.bottom = ''; lb.style.top = (r.bottom + 2) + 'px'; lb.style.maxHeight = Math.min(300, below - 12) + 'px'; }
    }
    function ownList(inp, show) {
      var k = inp.dataset.own, lb = inp.parentNode.querySelector('.olb');
      if (!show) { lb.hidden = true; inp.setAttribute('aria-expanded', 'false'); inp.removeAttribute('aria-activedescendant'); inp.parentNode.removeAttribute('data-open'); return; }
      var cur = ownPick(k), q = inp.value.trim();
      if (cur && q === cur.name) q = '';                 // the box shows its pick: list everything
      var words = q.toLowerCase().split(/[\s_]+/).filter(Boolean);
      var all = ownOpts(k), opts = all.filter(function (x) { var t = (x.name + ' ' + (x.find || '')).toLowerCase(); return words.every(function (w) { return t.indexOf(w) >= 0; }); });
      // the exact name first, then names with every typed word as a whole word ("total claim amount": Total Claim Amount before
      // Total Claimed Amount), then the rest in their usual order
      var rank = function (x) { var n = x.name.toLowerCase(), ws = n.split(/[^a-z0-9]+/); return n === words.join(' ') ? 0 : words.every(function (w) { return ws.indexOf(w) >= 0; }) ? 1 : 2; };
      if (words.length) opts = opts.map(function (x, i) { return { x: x, r: rank(x), i: i }; }).sort(function (a, b) { return a.r - b.r || a.i - b.i; }).map(function (o) { return o.x; });
      lb._opts = opts;
      var waiting = k === 'ov' && st.own.oc && !(st.ownVals && st.ownVals[st.own.oc]);
      lb.innerHTML = opts.length ? opts.map(function (x, i) {
        return '<li role="option" id="' + inp.id + '-o' + i + '" data-i="' + i + '" aria-selected="' + !!(cur && cur.v === x.v) + '"><span>' + esc(x.name) + '</span>' + (x.tag ? '<em>' + esc(x.tag) + '</em>' : '') + '</li>';
      }).join('') : '<li class="none" role="option" aria-disabled="true">' + (waiting ? 'Reading the values…' : all.length ? 'Nothing matches “' + esc(inp.value.trim()) + '”' : 'Nothing to pick') + '</li>';
      lb.hidden = false; inp.setAttribute('aria-expanded', 'true'); inp.parentNode.setAttribute('data-open', '');
      ownPlace(inp);
      ownActive(inp, words.length ? (opts.length ? 0 : -1) : opts.findIndex(function (x) { return cur && x.v === cur.v; }));
    }
    function ownActive(inp, i) {
      var lb = inp.parentNode.querySelector('.olb'), items = lb.querySelectorAll('li[data-i]');
      for (var j = 0; j < items.length; j++) items[j].classList.toggle('act', j === i);
      if (i >= 0 && items[i]) { inp.setAttribute('aria-activedescendant', items[i].id); items[i].scrollIntoView({ block: 'nearest' }); }
      else inp.removeAttribute('aria-activedescendant');
      lb._act = i;
    }
    function ownRestore(inp) { var cur = ownPick(inp.dataset.own); inp.value = cur ? cur.name : ''; }
    function ownChoose(inp, x) {
      if (!x) return;
      if (x.v === null) delete st.own[inp.dataset.own]; else st.own[inp.dataset.own] = x.v;
      if (inp.dataset.own === 'oc' && st.own.oc) ownLoadValues(st.own.oc);
      ownList(inp, false); ownRestore(inp);
      updateOwn(inp.closest('.own'));
    }
    function ownKey(e) {
      var inp = e.target, lb = inp.parentNode.querySelector('.olb'), open = !lb.hidden, opts = lb._opts || [], act = lb._act === undefined ? -1 : lb._act;
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
        e.preventDefault();
        if (!open) { ownList(inp, true); return; }
        if (opts.length) ownActive(inp, (act + (e.key === 'ArrowDown' ? 1 : -1) + opts.length) % opts.length);
        return;
      }
      if (e.key === 'Enter') { if (open && act >= 0) { e.preventDefault(); ownChoose(inp, opts[act]); } return; }
      if (e.key === 'Tab') { var cur = ownPick(inp.dataset.own); if (open && act >= 0 && inp.value.trim() && !(cur && inp.value.trim() === cur.name)) ownChoose(inp, opts[act]); return; }
      if (e.key === 'Escape') { if (open) { e.preventDefault(); e.stopPropagation(); ownList(inp, false); ownRestore(inp); } }
    }
    function ownLeave(inp) {   // focus leaves a box: its exact name picks it; an emptied box goes back to nothing; anything else goes back to the pick
      var k = inp.dataset.own, q = inp.value.trim().toLowerCase(), b = OWNBOX.filter(function (x) { return x.k === k; })[0];
      ownList(inp, false);
      if (!q) { if (!b.keep && st.own[k] !== undefined) { delete st.own[k]; updateOwn(inp.closest('.own')); } ownRestore(inp); return; }
      var hit = ownOpts(k).filter(function (x) { return x.name.toLowerCase() === q; })[0];
      if (hit && (hit.v === null ? st.own[k] !== undefined : st.own[k] !== hit.v)) { ownChoose(inp, hit); return; }
      ownRestore(inp);
    }
    function updateOwn(form) {
      if (!form || !st.own) return;
      OWNBOX.forEach(function (b) {
        var inp = form.querySelector('[data-own="' + b.k + '"]'), off = ownBoxOff(b.k, st.own);
        if (off && st.own[b.k] !== undefined) delete st.own[b.k];
        inp.disabled = !!off; inp.placeholder = off || b.ph;
        inp.closest('.vo-row').classList.toggle('off', !!off);
        if (document.activeElement !== inp) ownRestore(inp);
        if (off) inp.value = '';
      });
      ownPreview(form.closest('.vo-box'), ownMake(st.own));
    }
    function placeChart(c, fromOwn) {
      remember();
      var nc = JSON.parse(JSON.stringify(c)), ids = {}, n = 1;
      st.card.rows.forEach(function (r) { r.forEach(function (x) { ids[x.id] = 1; }); });
      while (ids['u' + n]) n++;
      nc.id = 'u' + n;
      var span0 = nc.chart === 'line' || nc.chart === 'heatmap' ? 8 : 4, last = st.card.rows[st.card.rows.length - 1];
      nc.width = span0;
      // the last row's gap first (4 charts a row at most), else a new row
      if (last && last.length < 4 && sum(last.map(function (x) { return x.width || 4; })) + span0 <= 12) last.push(nc); else st.card.rows.push([nc]);
      load().then(function () {
        changed(); toast('Added “' + nc.title + '”.', 'Undo', undo);
        var card = el.querySelector('.cards > .cd[data-id="' + nc.id + '"]');      // a chart of your own: show where it went
        if (card && fromOwn) { card.scrollIntoView({ behavior: 'smooth', block: 'center' }); card.classList.add('ask-flash'); setTimeout(function () { card.classList.remove('ask-flash'); }, 2600); }
      });
    }
    function toast(msg, action, fn) {
      var t = $('.vd-toast');
      t.innerHTML = '<span>' + esc(msg) + '</span>' + (action ? '<button type="button">' + esc(action) + '</button>' : '');
      t.hidden = false;
      clearTimeout(toastT); toastT = setTimeout(function () { t.hidden = true; }, action ? 7000 : 3600);
      if (action) t.querySelector('button').onclick = function () { t.hidden = true; fn(); };
    }

    // ---------- move a chart by its title (rearranged when you let go), pull the edge between two (the prototype's) ----------
    function canEdit() {
      var g = $('.cards');
      return design && !st.loading && g && getComputedStyle(g).gridTemplateColumns.split(' ').length === 12;   // a wide place only
    }
    function rowBands() {
      var cards = [].slice.call(el.querySelectorAll('.cards > .cd[data-r]'));
      return st.card.rows.map(function (r, i) {
        var cs = cards.filter(function (c) { return +c.dataset.r === i; }).map(function (c) { return c.getBoundingClientRect(); });
        return { i: i, top: Math.min.apply(null, cs.map(function (b) { return b.top; })), bottom: Math.max.apply(null, cs.map(function (b) { return b.bottom; })), cs: cs };
      }).filter(function (b) { return b.cs.length; });
    }
    function dropTarget(x, y) {
      var bands = rowBands(), EDGE = 26;
      for (var k = 0; k < bands.length; k++) {
        var R = bands[k];
        if (y < R.top) return { type: 'new', r: R.i, y: R.top - 5 };
        if (y > R.bottom) continue;
        if (y < R.top + EDGE) return { type: 'new', r: R.i, y: R.top - 5 };
        if (y > R.bottom - EDGE) return { type: 'new', r: R.i + 1, y: R.bottom + 5 };
        if (R.i !== drag.r && st.card.rows[R.i].length >= 4) return { type: 'new', r: R.i + 1, y: R.bottom + 5 };   // 4 charts a row at most
        var i = 0; R.cs.forEach(function (b, n) { if (x > b.left + b.width / 2) i = n + 1; });
        var xm = i === 0 ? R.cs[0].left - 5 : i >= R.cs.length ? R.cs[R.cs.length - 1].right + 5 : (R.cs[i - 1].right + R.cs[i].left) / 2;
        return { type: 'join', r: R.i, i: i, x: xm, top: R.top, bottom: R.bottom };
      }
      var L = bands[bands.length - 1];
      return { type: 'new', r: st.card.rows.length, y: L.bottom + 5 };
    }
    function movedRows(t) {
      var W = workRows(), src = W[drag.r].items[drag.i], moved = { id: src.id, span: src.span };
      if (t.type === 'join') W[t.r].items.splice(t.i, 0, moved); else W.splice(t.r, 0, { items: [moved] });
      W.forEach(function (r) { var k = r.items.indexOf(src); if (k >= 0) r.items.splice(k, 1); });
      return tidyRows(W);
    }
    function mark(id) { var m = el.querySelector('.' + id); if (!m) { m = document.createElement('div'); m.className = 'dmark ' + id; $('.cards').appendChild(m); } return m; }
    function showMark(t) {
      var g = $('.cards').getBoundingClientRect(), m = mark('vd-dmark');
      if (t.type === 'join') { m.style.left = (t.x - g.left - 2) + 'px'; m.style.top = (t.top - g.top) + 'px'; m.style.width = '4px'; m.style.height = (t.bottom - t.top) + 'px'; m.innerHTML = ''; }
      else { m.style.left = '0px'; m.style.top = (t.y - g.top - 2) + 'px'; m.style.width = g.width + 'px'; m.style.height = '4px'; m.innerHTML = '<span>A new row here</span>'; }
    }
    function scrollBox() { return st.opts.scrollBox || document.scrollingElement; }
    function autoScroll() {
      if (!drag || drag.mode !== 'move' || !drag.on) return;
      var box = scrollBox(), r = box === document.scrollingElement ? { top: 0, bottom: innerHeight } : box.getBoundingClientRect();
      var y = drag.py, EDGE = 60, v = y < r.top + EDGE ? -Math.ceil((r.top + EDGE - y) / 4) : y > r.bottom - EDGE ? Math.ceil((y - r.bottom + EDGE) / 4) : 0;
      if (v) { var before = box.scrollTop; box.scrollTop += v; if (box.scrollTop !== before) { drag.t = dropTarget(drag.px, drag.py); showMark(drag.t); } }
      drag.raf = requestAnimationFrame(autoScroll);
    }
    function endDrag() {
      if (!drag) return;
      if (drag.raf) cancelAnimationFrame(drag.raf);
      if (drag.card) drag.card.classList.remove('dragging');
      [].slice.call(el.querySelectorAll('.vd-dmark, .vd-dguide, .vd-dchip')).forEach(function (x) { x.remove(); });
      document.body.classList.remove('vd-moving', 'vd-sizing');
      drag = null;
    }
    function onDown(e) {
      if (e.button !== 0 || !canEdit()) return;
      var card = e.target.closest('.cards > .cd[data-r]'); if (!card || !el.contains(card)) return;
      var base = { card: card, r: +card.dataset.r, i: +card.dataset.i, x0: e.clientX, y0: e.clientY, on: false };
      if (e.target.closest('.rzx')) {
        var gEl = $('.cards'), g = gEl.getBoundingClientRect(), gap = parseFloat(getComputedStyle(gEl).columnGap) || 10;
        drag = base; drag.mode = 'x'; drag.g = g; drag.gap = gap; drag.colW = (g.width - 11 * gap) / 12; drag.on = true;
        drag.spans = st.card.rows[base.r].map(function (c) { return c.width || 4; }); drag.cur = drag.spans.slice();
        document.body.classList.add('vd-sizing');
        e.preventDefault(); return;
      }
      if (!e.target.closest('.chd') || e.target.closest('button, .info, .ck')) return;
      drag = base; drag.mode = 'move';
    }
    function onDocMove(e) {
      if (!drag) return;
      tip.hidden = true;
      if (drag.mode === 'move') {
        if (!drag.on) {
          if (Math.hypot(e.clientX - drag.x0, e.clientY - drag.y0) < 6) return;
          drag.on = true; drag.card.classList.add('dragging'); document.body.classList.add('vd-moving');
          var chip = document.createElement('div'); chip.className = 'dchip vd-dchip'; chip.textContent = 'Moving “' + drag.card.querySelector('h3').textContent + '”'; el.appendChild(chip);
          drag.raf = requestAnimationFrame(autoScroll);
        }
        drag.px = e.clientX; drag.py = e.clientY;
        var ch = el.querySelector('.vd-dchip'), cw = ch.offsetWidth;
        ch.style.left = (e.clientX + 14 + cw > innerWidth - 6 ? Math.max(6, e.clientX - 14 - cw) : e.clientX + 14) + 'px';    // near the right edge: on the left
        ch.style.top = (e.clientY + 12) + 'px';
        drag.t = dropTarget(e.clientX, e.clientY); showMark(drag.t);
        return;
      }
      // the edge: snaps to a quarter, a third, a half, two thirds, three quarters; the neighbour gives or takes
      var n = drag.spans.length, i = drag.i, start = sum(drag.spans.slice(0, i)), end = i < n - 1 ? start + drag.spans[i] + drag.spans[i + 1] : 12;
      var cands = (i < n - 1 ? MARKS : MARKS.concat([12])).filter(function (m) { return m >= start + 3 && m <= (i < n - 1 ? end - 3 : 12); });
      if (!cands.length) return;
      var pos = (e.clientX - drag.g.left + drag.gap / 2) / (drag.colW + drag.gap);
      var b = cands.reduce(function (a, m) { return Math.abs(m - pos) < Math.abs(a - pos) ? m : a; });
      var ns = drag.spans.slice(); ns[i] = b - start; if (i < n - 1) ns[i + 1] = end - b;
      drag.cur = ns;
      [].slice.call(el.querySelectorAll('.cards > .cd[data-r="' + drag.r + '"]')).forEach(function (c) { c.style.setProperty('--sp', ns[+c.dataset.i]); });
      var fillC = el.querySelector('.cards > .add.fill');
      if (fillC && drag.r === st.card.rows.length - 1) { var gp = 12 - sum(ns); fillC.style.setProperty('--sp', gp); fillC.style.display = gp ? '' : 'none'; }
      var band = rowBands().filter(function (x) { return x.i === drag.r; })[0], gd = mark('vd-dguide'), gx = b * (drag.colW + drag.gap) - drag.gap / 2;
      if (band) { gd.style.left = (gx - 2) + 'px'; gd.style.top = (band.top - drag.g.top) + 'px'; gd.style.width = '4px'; gd.style.height = (band.bottom - band.top) + 'px'; }
    }
    function onDocUp() {
      if (!drag) return;
      var d = drag, W = null;
      if (d.mode === 'move' && !d.on) { drag = null; return; }
      if (d.mode === 'move' && d.t) { var before = JSON.stringify(tidyRows(workRows())), after = movedRows(d.t); if (JSON.stringify(after) !== before) W = after; }
      else if (d.mode === 'x' && d.cur.join() !== d.spans.join()) { W = workRows(); W[d.r].items.forEach(function (it, k) { it.span = d.cur[k]; }); W = tidyRows(W); }
      endDrag();
      noClick = d.mode === 'move'; setTimeout(function () { noClick = false; }, 0);
      if (W) { remember(); commitRows(W); } else if (d.mode !== 'move') render();
    }
    function onClickCapture(e) { if (noClick) { e.stopPropagation(); e.preventDefault(); noClick = false; } }
    function onDocKey(e) {
      if (!design || !el.isConnected) return;
      if (e.key === 'Escape' && drag) { e.preventDefault(); e.stopImmediatePropagation(); endDrag(); render(); return; }   // not the window's Cancel
      if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 'z' && !(e.target.closest && e.target.closest('input, textarea, select'))) { e.preventDefault(); undo(); }
    }

    function onClick(e) {
      if (e.target.closest('[data-act="wait"]')) {
        st.wait = true;
        $('.vd-body').innerHTML = box('Still counting', 'This can take up to 3 minutes. Your other MecWise screens wait until it finishes.');
        load(); return;
      }
      var u = e.target.closest('[data-unf]');
      if (u) {
        st.filters = u.dataset.unf === '*' ? [] : st.filters.filter(function (f) { return f.ch !== u.dataset.unf; });
        filtersChanged();
        load(); return;
      }
      if (design) {
        var a = e.target.closest('[data-act]');
        if (a) {
          var act = a.dataset.act;
          if (act === 'undo') undo();
          else if (act === 'reset') reset();
          else if (act === 'add') openAdd(a.closest('.add'));
          else if (act === 'addclose') render();
          else if (act === 'ownopen') ownOpen();
          return;
        }
        var kb = e.target.closest('[data-kind]'); if (kb) { if (!kb.disabled) setKind(kb.dataset.ch, kb.dataset.kind); return; }
        var rm = e.target.closest('[data-rm]'); if (rm) { removeChart(rm.dataset.rm); return; }
        var ad = e.target.closest('[data-add]'); if (ad) { addChart(+ad.dataset.add); return; }
        return;
      }
      var k = e.target.closest('[data-k]');
      if (k && el.contains(k)) toggle(k.dataset.ch, k.dataset.k);
    }
    function onKey(e) {
      if ((e.key === 'Enter' || e.key === ' ') && e.target.matches && e.target.matches('svg [data-k]')) { e.preventDefault(); toggle(e.target.dataset.ch, e.target.dataset.k); }
    }
    function onOver(e) { var m = e.target.closest && e.target.closest('[data-cx]'); if (m) crosshair(m, true); }
    function onOut(e) { var m = e.target.closest && e.target.closest('[data-cx]'); if (m) crosshair(m, false); }
    function onMove(e) { var m = e.target.closest && e.target.closest('[data-tip]'); if (m && el.contains(m)) tipAt(e.clientX, e.clientY, m.dataset.tip); else tip.hidden = true; }
    function onLeave() { tip.hidden = true; }
    function onFocus(e) { var m = e.target.closest && e.target.closest('[data-tip]'); if (m) { var r = m.getBoundingClientRect(); tipAt(r.left + r.width / 2, r.top, m.dataset.tip); } }
    function onScroll() { tip.hidden = true; }
    el.addEventListener('click', onClick);
    el.addEventListener('keydown', onKey);
    el.addEventListener('pointerover', onOver);
    el.addEventListener('pointerout', onOut);
    el.addEventListener('pointermove', onMove);
    el.addEventListener('pointerleave', onLeave);
    el.addEventListener('focusin', onFocus);
    el.addEventListener('focusout', onLeave);
    addEventListener('scroll', onScroll, { passive: true, capture: true });
    if (design) {
      el.addEventListener('pointerdown', onDown);
      el.addEventListener('click', onClickCapture, true);
      document.addEventListener('pointermove', onDocMove);
      document.addEventListener('pointerup', onDocUp);
      document.addEventListener('keydown', onDocKey, true);
    }

    load();
    return {
      refresh: load,
      clearFilters: function () { st.filters = []; return load(); },
      /** the design: what the form keeps (the counter's card) */
      card: function () { return st.card; },
      filters: function () { return st.filters.map(function (x) { return { chart: x.ch, text: x.text, where: x.where }; }); },
      /** the slider (17-Dec-2026): { col, caption, text, min, max, below }, or null when the dashboard has none */
      slider: slState,
      answer: function () { return st.res; },
      undo: undo,
      reset: reset,
      dragging: function () { return !!drag; },
      /** a promise that settles when no count is running (Done waits for it) */
      idle: function () { return st.loading ? st.loading.then(function () { return st.loading ? st.loading : null; }) : Promise.resolve(); },
      destroy: function () {
        ownClose(); ro.disconnect(); st.seq++; st.addSeq++; endDrag(); clearTimeout(toastT); clearTimeout(sl.timer);
        el.removeEventListener('click', onClick); el.removeEventListener('keydown', onKey); el.removeEventListener('pointerover', onOver);
        el.removeEventListener('pointerout', onOut); el.removeEventListener('pointermove', onMove); el.removeEventListener('pointerleave', onLeave);
        el.removeEventListener('focusin', onFocus); el.removeEventListener('focusout', onLeave); removeEventListener('scroll', onScroll, { capture: true });
        el.removeEventListener('pointerdown', onDown); el.removeEventListener('click', onClickCapture, true);
        document.removeEventListener('pointermove', onDocMove); document.removeEventListener('pointerup', onDocUp); document.removeEventListener('keydown', onDocKey, true);
        el.innerHTML = ''; el.classList.remove('vdash', 'vd-busy', 'vd-design', 'with-slider');
      }
    };
  }

  /** The Design window: the dashboard with its design tools over the whole screen, Done / Cancel. Resolves with the card on Done
   *  (save it with the form), null on Cancel or Escape. opts: { view, dashboard (the saved card, or null = the program's picks),
   *  fetch, label (the component's label, for the heading) }. */
  function design(opts) {
    return new Promise(function (resolve) {
      var ov = document.createElement('div');
      ov.className = 'vdash-ds';
      ov.innerHTML = '<div class="vdash-dsbox" role="dialog" aria-modal="true" aria-labelledby="vdashDsT"><div class="vdash-dsh"><b id="vdashDsT">Design the dashboard</b>' +
                     '<span class="vdash-dsmeta"></span><span class="vdash-sp"></span><button type="button" class="vdash-ob" data-ds="cancel">Cancel</button>' +
                     '<button type="button" class="vdash-ob vdash-ob-main" data-ds="done">Done</button></div><div class="vdash-dsbody"><div class="vdash-dsslot"></div></div></div>';
      document.body.appendChild(ov);
      var meta = ov.querySelector('.vdash-dsmeta'), done = false;
      var d = mount(ov.querySelector('.vdash-dsslot'), {
        view: opts.view, dashboard: opts.dashboard || null, fetch: opts.fetch, mode: 'design', scrollBox: ov.querySelector('.vdash-dsbody'),
        onAnswer: function (r) { if (r && r.ok) meta.textContent = (opts.label ? opts.label + ' · ' : '') + 'view ' + r.view + ' · ' + fmt(r.rowsAll) + ' rows'; }
      });
      function close(keep) {
        if (done) return;
        done = true;
        (keep ? d.idle() : Promise.resolve()).then(function () {
          var card = keep ? JSON.parse(JSON.stringify(d.card())) : null;
          d.destroy(); ov.remove(); document.removeEventListener('keydown', onKey, true);
          resolve(card);
        });
      }
      // Escape cancels this window only (not the Form Builder's settings window under it)
      function onKey(e) {
        if (e.key === 'Escape' && document.querySelector('.vdash-own')) return;     // "Make my own chart" is open: it closes first
        if (e.key === 'Escape' && !d.dragging() && document.body.contains(ov)) { e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation(); close(false); } }
      ov.addEventListener('click', function (e) { var b = e.target.closest('[data-ds]'); if (b) close(b.dataset.ds === 'done'); });
      document.addEventListener('keydown', onKey, true);
      setTimeout(function () { var b = ov.querySelector('[data-ds="done"]'); if (b) b.focus(); }, 0);
    });
  }

  window.ViewDashboard = { mount: mount, design: design };
})();

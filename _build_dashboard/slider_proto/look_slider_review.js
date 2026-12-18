// UI review of the slider: every column, several states, four screen widths.
// Measures the bars against the track and the handles, and takes pictures for a person to look at.
const { chromium } = require('C:/AI_PAL_V5/ui-tests/node_modules/playwright');
const http = require('http'), fs = require('fs'), path = require('path');
const DIR = process.argv[2], OUT = process.argv[3];
fs.mkdirSync(OUT, { recursive: true });
const TYPES = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.json': 'application/json', '.jpg': 'image/jpeg', '.png': 'image/png' };
const srv = http.createServer((q, s) => {
  const u = decodeURIComponent(q.url.split('?')[0]);
  const f = u.startsWith('/__shots/') ? path.join(OUT, u.slice(9)) : path.join(DIR, u.replace(/^\/$/, '/index.html'));
  fs.readFile(f, (e, b) => { if (e) { s.writeHead(404); s.end(); return; } s.writeHead(200, { 'Content-Type': TYPES[path.extname(f)] || 'application/octet-stream' }); s.end(b); });
}).listen(0, async () => {
  const port = srv.address().port, errs = [], problems = [], shots = [];
  const br = await chromium.launch({ channel: 'msedge' });
  const pg = await br.newPage({ viewport: { width: 1366, height: 1000 } });
  pg.on('pageerror', e => errs.push('pageerror: ' + e.message));
  pg.on('console', m => { if (m.type() === 'error') errs.push('console: ' + m.text()); });
  const settle = () => pg.waitForTimeout(1500);

  // measure one slider: bars vs track, fill vs handles, lit bars vs handles, labels, overflow
  const measure = (P) => pg.evaluate((P) => {
    const q = (id) => document.getElementById(P + '-' + id);
    const trk = q('fill').parentElement.getBoundingClientRect(), fill = q('fill').getBoundingClientRect();
    const bs = [...q('hist').children], bars = bs.map(b => b.getBoundingClientRect()), lit = bs.filter(b => b.classList.contains('in')).map(b => b.getBoundingClientRect());
    const lo = q('lo'), hi = q('hi'), ir = lo.getBoundingClientRect();
    const tx = (i) => ir.left + 9 + (ir.width - 18) * (i.value - i.min) / (i.max - i.min);
    const e0 = q('e0').getBoundingClientRect(), e1 = q('e1').getBoundingClientRect();
    const vs = q('hist').closest('.vs'), vr = vs.getBoundingClientRect(), hr = vs.parentElement.getBoundingClientRect();
    const r1 = (x) => Math.round(x * 10) / 10;
    let gap = 0; bars.forEach((b, i) => { if (i) gap = Math.max(gap, Math.abs(b.left - bars[i - 1].right)); });
    return {
      n: bars.length, steps: +lo.max, minW: r1(Math.min(...bars.map(b => b.width))),
      overL: r1(trk.left - bars[0].left), overR: r1(bars[bars.length - 1].right - trk.right),     // < 0 = inside the track
      fillLo: r1(fill.left - tx(lo)), fillHi: r1(fill.right - tx(hi)),                              // 0 = the fill ends at the handle
      litLo: lit.length ? r1(lit[0].left - tx(lo)) : null, litHi: lit.length ? r1(lit[lit.length - 1].right - tx(hi)) : null,
      gap: r1(gap), endsClash: e0.right > e1.left - 6, vsOver: r1(vr.right - hr.right),
      pageOver: document.documentElement.scrollWidth - window.innerWidth, vsH: Math.round(vr.height),
      val: q('val').textContent, valH: Math.round(q('val').getBoundingClientRect().height),
      ends: q('e0').textContent + ' | ' + q('e1').textContent, rngW: r1(ir.width),
    };
  }, P);
  const edges = (P) => pg.$eval('#' + P + '-lo', e => +e.max);
  const put = async (P, which, edge, letGo) => pg.$eval('#' + P + '-' + which, (e, a) => {
    e.value = a[0]; e.dispatchEvent(new Event('input')); if (a[1]) e.dispatchEvent(new Event('change'));
  }, [edge, letGo]);
  const shot = async (P, name, pad = 12) => {
    const r = await pg.$eval('#' + P + '-hist', e => { const b = e.closest('.vs').getBoundingClientRect(); return { x: b.left, y: b.top + window.scrollY, w: b.width, h: b.height }; });
    const file = name + '.png';
    await pg.screenshot({ path: path.join(OUT, file), clip: { x: Math.max(0, r.x - pad), y: Math.max(0, r.y - pad - 4), width: r.w + 2 * pad, height: r.h + 2 * pad + 4 }, fullPage: true });
    shots.push({ file, name });
  };
  let baseW = 0;
  const check = (tag, m, state) => {
    const bad = [];
    if (state === 'full') baseW = m.rngW; else if (Math.abs(m.rngW - baseW) > 1) bad.push('slider width changed ' + baseW + ' -> ' + m.rngW + ' (' + m.val + ')');
    if (m.overL > 0.6 || m.overR > 0.6) bad.push('bars past the track end (' + m.overL + ', ' + m.overR + ')');
    if (Math.abs(m.fillLo) > 1.5 || Math.abs(m.fillHi) > 1.5) bad.push('fill not at the handles (' + m.fillLo + ', ' + m.fillHi + ')');
    if (m.litLo !== null && (Math.abs(m.litLo - 0.5) > 1.5 || Math.abs(m.litHi + 0.5) > 1.5)) bad.push('lit bars not between the handles (' + m.litLo + ', ' + m.litHi + ')');
    if (m.gap > 1.6) bad.push('gap between bars ' + m.gap + 'px');
    if (m.minW < 1.5) bad.push('bars too thin ' + m.minW + 'px');
    if (m.endsClash) bad.push('end labels touch: ' + m.ends);
    if (m.vsOver > 0.5) bad.push('slider wider than the dashboard by ' + m.vsOver + 'px');
    if (m.pageOver > 0) bad.push('page scrolls sideways by ' + m.pageOver + 'px');
    if (m.valH > 40) bad.push('range text wraps (' + m.valH + 'px): ' + m.val);
    if (bad.length) problems.push(tag + ' [' + state + ']: ' + bad.join('; '));
    return bad.length === 0;
  };

  const COLS = [
    { view: 'form', P: 'sf', host: '#dash-form', chart: 'c1', key: 'j', name: 'Join date' },
    { view: 'form', P: 'sf', host: '#dash-form', chart: 'c1', key: 'e', name: 'Last day of service' },
    { view: 'form', P: 'sf', host: '#dash-form', chart: 'c1', key: 'a', name: 'Age' },
    { view: 'form', P: 'sf', host: '#dash-form', chart: 'c1', key: 'rd', name: 'Retire Due date' },
    { view: 'med', P: 'sa', host: '#dash-adhoc', chart: 'm1', key: 'f', name: 'Medical Start Date' },
    { view: 'med', P: 'sa', host: '#dash-adhoc', chart: 'm1', key: 't', name: 'Medical End Date' },
    { view: 'med', P: 'sa', host: '#dash-adhoc', chart: 'm1', key: 'a', name: 'Medical Days' },
    { view: 'apps', P: 'sa', host: '#dash-adhoc', chart: 'a1', key: 't', name: 'Leave Date (months)' },
  ];
  const WIDTHS = [1920, 1366, 768, 420];
  const summary = [];
  await pg.goto('http://localhost:' + port + '/');
  await pg.waitForSelector('#dash-form article.cd[data-id=c3]', { timeout: 15000 });
  // add Retire Due date to the form's slider (the designer ticks it in the settings)
  await pg.click('#v-set'); await pg.waitForTimeout(300); await pg.click('#f-tg'); await pg.waitForTimeout(200);
  await pg.check('#f-opts input[value=rd]');
  let cur = null;
  const go = async (c) => {
    if (c.view === 'form' && cur !== 'form') { await pg.click('#v-form'); await settle(); }
    if (c.view !== 'form' && cur !== c.view) {
      if (cur === null || cur === 'form') { await pg.click('#v-adhoc'); await settle(); }
      await pg.click('[data-q=' + c.view + ']'); await settle();
    }
    cur = c.view;
    const hasSel = await pg.$eval('#' + c.P + '-col', e => !e.hidden);
    if (hasSel) { await pg.selectOption('#' + c.P + '-col', c.key); await settle(); }
  };
  for (const W of WIDTHS) {
    await pg.setViewportSize({ width: W, height: 1000 }); cur = null; await pg.click('#v-set'); await pg.waitForTimeout(200);
    for (const c of COLS) {
      await go(c);
      const tag = W + ' ' + c.name, P = c.P, n = await edges(P), all = [];
      const keep = W === 1366 || c.key === 'e' && c.view === 'form';
      const nm = (s) => W + '_' + c.name.replace(/\W+/g, '-') + '_' + s;
      // 1 full
      let m = await measure(P); all.push(check(tag, m, 'full')); if (keep || W === 420) await shot(P, nm('1full'));
      const meta = { tag, bars: m.n, steps: m.steps, minW: m.minW, ends: m.ends, vsH: m.vsH };
      // 2 narrowed to the middle
      const a = Math.round(n * 0.3), e = Math.max(a + 1, Math.round(n * 0.7));
      await put(P, 'hi', e, true); await put(P, 'lo', a, true); await settle();
      m = await measure(P); all.push(check(tag, m, 'narrowed')); meta.narrow = m.val; if (keep || W === 420) await shot(P, nm('2narrow'));
      // 3 dragging (not let go)
      await put(P, 'lo', Math.max(0, a - 2), false); await pg.waitForTimeout(100);
      m = await measure(P); all.push(check(tag, m, 'dragging')); if (keep) await shot(P, nm('3drag'));
      await pg.$eval('#' + P + '-lo', el => el.dispatchEvent(new Event('change'))); await settle();
      // 4 one step only
      await put(P, 'hi', a + 1, true); await put(P, 'lo', a, true); await settle();
      m = await measure(P); all.push(check(tag, m, 'one step')); meta.one = m.val; if (keep && W === 1366) await shot(P, nm('4one'));
      // 5 both ends at the far edges but narrowed by one (first step only, last step only)
      await put(P, 'lo', 0, true); await put(P, 'hi', 1, true); await settle(); m = await measure(P); all.push(check(tag, m, 'first step')); meta.first = m.val;
      await put(P, 'hi', n, true); await put(P, 'lo', n - 1, true); await settle(); m = await measure(P); all.push(check(tag, m, 'last step')); meta.last = m.val;
      if (keep && W === 1366) await shot(P, nm('5last'));
      // 6 exact box open
      await pg.click('#' + P + '-val'); await pg.waitForTimeout(200);
      m = await measure(P); all.push(check(tag, m, 'exact open')); if (keep || W === 420) await shot(P, nm('6exact'));
      await pg.keyboard.press('Escape'); await pg.waitForTimeout(150);
      // 7 a clicked chart bar + the slider narrowed
      await put(P, 'hi', e, true); await put(P, 'lo', a, true); await settle();
      await pg.click(c.host + ' article.cd[data-id=' + c.chart + '] .hbr[data-k]'); await settle();
      m = await measure(P); all.push(check(tag, m, 'with a click')); if (keep && W === 1366) await shot(P, nm('7click'));
      await pg.click('#' + P + '-all'); await settle();
      meta.ok = all.filter(Boolean).length + '/' + all.length; summary.push(meta);
    }
    // the whole screen at this width, narrowed, for the look in place
    await go(COLS[1]); const n = await edges('sf'); await put('sf', 'hi', n - 3, true); await put('sf', 'lo', 4, true); await settle();
    await pg.screenshot({ path: path.join(OUT, W + '_page_form.png'), fullPage: false }); shots.push({ file: W + '_page_form.png', name: W + ' whole screen (form)', page: true });
    await pg.click('#' + 'sf-all'); await settle();
  }
  summary.forEach(s => console.log(s.tag.padEnd(28), 'checks', s.ok, '| bars', s.bars, 'for', s.steps, 'steps, thinnest', s.minW + 'px | ends', s.ends, '| narrow', s.narrow, '| one', s.one, '| first', s.first, '| last', s.last, '| height', s.vsH));
  console.log('\nPROBLEMS (' + problems.length + '):'); problems.forEach(p => console.log('  ' + p));
  console.log('errors:', errs.length ? errs.join(' | ') : 'none');

  // contact sheets: the small pictures stacked with their names, a few to a page
  const parts = shots.filter(s => !s.page);
  const groups = []; for (let i = 0; i < parts.length; i += 7) groups.push(parts.slice(i, i + 7));
  const sheet = await br.newPage({ viewport: { width: 1500, height: 800 } });
  for (let gi = 0; gi < groups.length; gi++) {
    await sheet.setContent('<body style="margin:8px;font:13px Segoe UI;background:#eee">' + groups[gi].map(s =>
      '<div style="margin:0 0 6px"><div style="font-weight:600;margin:0 0 2px">' + s.name + '</div><img style="max-width:1480px;border:1px solid #bbb;background:#fff" src="http://localhost:' + port + '/__shots/' + s.file + '"></div>').join('') + '</body>');
    await sheet.waitForLoadState('networkidle');
    await sheet.screenshot({ path: path.join(OUT, '_sheet' + String(gi + 1).padStart(2, '0') + '.png'), fullPage: true });
  }
  console.log('sheets:', groups.length, '| whole screens:', shots.filter(s => s.page).map(s => s.file).join(', '));
  await br.close(); srv.close();
});

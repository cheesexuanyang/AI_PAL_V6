// Look check of round 3 (HR changes): names people know, range said once, "Filter by", exact values, one Clear all.
const { chromium } = require('C:/AI_PAL_V5/ui-tests/node_modules/playwright');
const http = require('http'), fs = require('fs'), path = require('path');
const DIR = process.argv[2], OUT = process.argv[3];
const TYPES = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.json': 'application/json', '.jpg': 'image/jpeg' };
const srv = http.createServer((q, s) => {
  const f = path.join(DIR, decodeURIComponent(q.url.split('?')[0]).replace(/^\/$/, '/index.html'));
  fs.readFile(f, (e, b) => { if (e) { s.writeHead(404); s.end(); return; } s.writeHead(200, { 'Content-Type': TYPES[path.extname(f)] || 'application/octet-stream' }); s.end(b); });
}).listen(0, async () => {
  const port = srv.address().port, errs = [];
  const br = await chromium.launch({ channel: 'msedge' });
  const pg = await br.newPage({ viewport: { width: 1500, height: 1000 } });
  pg.on('pageerror', e => errs.push('pageerror: ' + e.message));
  pg.on('console', m => { if (m.type() === 'error') errs.push('console: ' + m.text()); });
  await pg.goto('http://localhost:' + port + '/');
  await pg.waitForSelector('#dash-form article.cd[data-id=c3]', { timeout: 15000 });
  const settle = () => pg.waitForTimeout(1500);
  const tiles = async (h) => (await pg.$$eval(h + ' .tile', e => e.map(x => x.querySelector('.tv').textContent + ' (' + (x.querySelector('.ts') || {}).textContent + ')'))).join(' | ');
  const chips = async (h) => (await pg.$$eval(h + ' .vd-chips .chip', c => c.filter(x => !x.hidden && x.offsetParent).map(x => x.textContent))).join(' · ');
  const st = async (t, P, h) => console.log(t + ':', await tiles(h), '\n    val [' + await pg.textContent('#' + P + '-val') + '] hint [' + (await pg.$eval('#' + P + '-hint', e => e.hidden ? '(hidden)' : e.textContent)) + '] chips [' + await chips(h) + '] clear-all enabled', await pg.$eval('#' + P + '-all', e => !e.disabled));
  const set = async (P, lo, hi) => {
    await pg.$eval('#' + P + '-hi', (e, v) => { const L = document.getElementById(e.id.slice(0, -2) + 'lo'); e.value = Math.round((v - +L.dataset.lo) / +L.dataset.step) + (e.id.endsWith('-hi') ? 1 : 0); e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, hi);
    await pg.$eval('#' + P + '-lo', (e, v) => { const L = document.getElementById(e.id.slice(0, -2) + 'lo'); e.value = Math.round((v - +L.dataset.lo) / +L.dataset.step) + (e.id.endsWith('-hi') ? 1 : 0); e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, lo);
    await settle();
  };
  console.log('label:', await pg.textContent('#dash-form .vs-l'), '| options:', await pg.$$eval('#sf-col option', o => o.map(x => x.textContent).join(' / ')));
  await st('full', 'sf', '#dash-form');
  await set('sf', 2015, 2022); await st('2015-2022', 'sf', '#dash-form');
  // exact dates
  await pg.click('#sf-val'); console.log('exact box open:', !(await pg.$eval('#sf-ex', e => e.hidden)), '| prefilled', await pg.inputValue('#sf-xf'), '-', await pg.inputValue('#sf-xt'));
  await pg.fill('#sf-xf', '2026-03-31'); await pg.fill('#sf-xt', '2025-04-01'); await pg.click('#sf-xok'); console.log('from>to message:', await pg.textContent('#sf-xm'));
  await pg.fill('#sf-xf', '2025-04-01'); await pg.fill('#sf-xt', '2026-03-31'); await pg.click('#sf-xok'); await settle();
  await st('exact 1 Apr 2025 - 31 Mar 2026', 'sf', '#dash-form');
  console.log('    line:', await pg.textContent('#dash-form article.cd[data-id=c3] h3'), '| points', await pg.$$eval('#dash-form article.cd[data-id=c3] [data-k]', p => p.length), '| bars lit', await pg.$$eval('#sf-hist i.in', b => b.length));
  await pg.screenshot({ path: OUT + '_r3_exact.png', fullPage: false });
  await pg.click('#sf-val'); await pg.keyboard.press('Escape'); console.log('Escape closes:', await pg.$eval('#sf-ex', e => e.hidden), '| focus on range button:', await pg.evaluate(() => document.activeElement.id));
  // click a bar + Clear all
  await pg.click('#dash-form article.cd[data-id=c1] .hbr[data-k]'); await settle(); await st('+ clicked bar', 'sf', '#dash-form');
  await pg.click('#sf-all'); await settle(); await st('after Clear all', 'sf', '#dash-form');
  await pg.selectOption('#sf-col', 'a'); await settle();
  await pg.click('#sf-val'); console.log('Age box type:', await pg.$eval('#sf-xf', e => e.type), '| prefilled', await pg.inputValue('#sf-xf'), '-', await pg.inputValue('#sf-xt'));
  await pg.fill('#sf-xf', '20.5'); await pg.fill('#sf-xt', '35'); await pg.press('#sf-xt', 'Enter'); await settle(); await st('Age 20.5-35 (Enter)', 'sf', '#dash-form');
  // settings: no names row any more; the slider shows the View Builder list's names
  await pg.click('#v-set'); await pg.waitForTimeout(300);
  console.log('names row gone:', !(await pg.$('#r-names')), '| rows:', await pg.$$eval('#pg-set .newrow', r => r.filter(x => !x.hidden).map(x => x.textContent.replace(/\s*new.*$/s, '').trim()).join(' / ')), '| start options', await pg.$$eval('#f-start option', o => o.map(x => x.textContent).join(' / ')));
  await pg.click('#f-tg'); await pg.check('#f-opts input[value=wx]');
  await pg.screenshot({ path: OUT + '_r3_settings.png', fullPage: true });
  await pg.click('#v-form'); await settle(); console.log('form options:', await pg.$$eval('#sf-col option', o => o.map(x => x.textContent).join(' / ')));
  // Ad Hoc this-year query: exact days inside one month
  await pg.click('#v-adhoc'); await settle(); await pg.click('[data-q=apps]'); await pg.waitForSelector('#dash-adhoc article.cd[data-id=a3]'); await settle();
  await pg.click('#sa-val'); console.log('apps prefilled', await pg.inputValue('#sa-xf'), '-', await pg.inputValue('#sa-xt'));
  await pg.fill('#sa-xf', '2026-06-01'); await pg.fill('#sa-xt', '2026-06-15'); await pg.click('#sa-xok'); await settle();
  await st('apps 1-15 Jun 2026', 'sa', '#dash-adhoc'); console.log('    line:', await pg.textContent('#dash-adhoc article.cd[data-id=a3] h3'));
  await pg.setViewportSize({ width: 420, height: 900 }); await pg.click('#v-form'); await settle(); await pg.click('#sf-val');
  console.log('scrollWidth at 420:', await pg.evaluate(() => document.documentElement.scrollWidth));
  await pg.screenshot({ path: OUT + '_r3_narrow.png', fullPage: false });
  console.log('errors:', errs.length ? errs.join('\n') : 'none');
  await br.close(); srv.close();
});

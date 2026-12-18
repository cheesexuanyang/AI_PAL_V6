// One look at the Claims dashboard of the slider mock (number slider with a "1,000 and above" end).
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
  const pg = await br.newPage({ viewport: { width: 1400, height: 1000 } });
  pg.on('pageerror', e => errs.push('pageerror: ' + e.message));
  pg.on('console', m => { if (m.type() === 'error') errs.push('console: ' + m.text()); });
  await pg.goto('http://localhost:' + port + '/');
  await pg.waitForSelector('.vdash article.cd[data-id=c3]', { timeout: 15000 });
  const tiles = async () => (await pg.$$eval('.vdash .tile .tv', e => e.map(x => x.textContent + ' (' + x.title + ')'))).join(' | ');
  const settle = () => pg.waitForTimeout(1300);
  const set = async (lo, hi) => {
    await pg.$eval('#hi', (e, v) => { e.value = v; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, hi);
    await pg.$eval('#lo', (e, v) => { e.value = v; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, lo);
    await settle();
  };
  const state = async (t) => console.log(t + ':', await tiles(), '\n   ', await pg.textContent('#rv'), '| ends', await pg.textContent('#e0'), '-', await pg.textContent('#e1'), '|', await pg.textContent('#rh'));
  console.log('staff start:', await tiles());
  await pg.click('#d-claims'); await settle();
  console.log('title:', await pg.textContent('#title'), '| options:', await pg.$$eval('#scol option', o => o.map(x => x.textContent).join(' / '), ), '| modes shown:', await pg.$$eval('.demo .v', b => b.filter(x => !x.hidden).map(x => x.textContent).join(', ')));
  await state('claims full');
  await pg.screenshot({ path: OUT + '_claims_full.png', fullPage: true });
  await set(0, 500); await state('amount 0-500');
  console.log('    amount bars:', await pg.$$eval('article.cd[data-id=k2] .hbr', b => b.slice(0, 3).map(x => x.textContent.replace(/\s+/g, ' ').trim()).join(' / ')));
  await pg.screenshot({ path: OUT + '_claims_500.png', fullPage: true });
  await set(500, 1000); await state('amount 500 and above');
  await pg.selectOption('#scol', 'w'); await settle(); await state('switch Allowed');
  await pg.selectOption('#scol', 't'); await settle(); await set(2019, 2022); await state('Claim date 2019-2022');
  console.log('    line:', await pg.textContent('article.cd[data-id=k3] h3'));
  await set(2020, 2020); await state('Claim date 2020'); console.log('    line:', await pg.textContent('article.cd[data-id=k3] h3'));
  await pg.click('#d-staff'); await settle();
  console.log('back to staff:', await tiles(), '| title', await pg.textContent('#title'), '| col', await pg.inputValue('#scol'), '| modes', await pg.$$eval('.demo .v', b => b.filter(x => !x.hidden).length));
  await pg.click('#m-own'); await settle(); await pg.click('#ureset').catch(() => {}); await pg.click('#m-play'); await settle();
  console.log('staff play still works:', await tiles());
  await pg.setViewportSize({ width: 420, height: 900 }); await pg.click('#d-claims'); await settle();
  console.log('scrollWidth at 420:', await pg.evaluate(() => document.documentElement.scrollWidth));
  await pg.screenshot({ path: OUT + '_claims_narrow.png', fullPage: false });
  console.log('errors:', errs.length ? errs.join('\n') : 'none');
  await br.close(); srv.close();
});

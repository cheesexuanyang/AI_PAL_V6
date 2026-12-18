// One look at the slider's column switch (Joined Date / Last day of service / Years of service).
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
  const tiles = async () => (await pg.$$eval('.vdash .tile .tv', e => e.map(x => x.textContent))).join(' | ');
  const settle = () => pg.waitForTimeout(1300);
  const set = async (lo, hi) => {
    await pg.$eval('#hi', (e, v) => { e.value = v; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, hi);
    await pg.$eval('#lo', (e, v) => { e.value = v; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, lo);
    await settle();
  };
  const state = async (t) => console.log(t + ':', await tiles(), '|', await pg.textContent('#rv'), '| ends', await pg.textContent('#e0'), '-', await pg.textContent('#e1'), '|', await pg.textContent('#rh'), '| line:', await pg.textContent('article.cd[data-id=c3] h3'));
  await state('start (Joined)');
  await set(2015, 2022); await state('Joined 2015-2022');
  await pg.selectOption('#scol', 'e'); await settle(); await state('switch to Last day');
  await set(2023, 2026); await state('Left 2023-2026');
  await pg.screenshot({ path: OUT + '_col_left.png', fullPage: true });
  await pg.selectOption('#scol', 'y'); await settle(); await state('switch to Years');
  await set(3, 25); await state('Years 3-25');
  await pg.screenshot({ path: OUT + '_col_years.png', fullPage: true });
  await pg.click('#rclear'); await settle(); await state('Clear');
  // A: slider on Last day -> its own-filter option is disabled; reset brings Joined back
  await pg.selectOption('#scol', 'e'); await settle();
  await pg.click('#m-own'); await settle();
  await pg.click('#uadd');
  console.log('A options:', await pg.$$eval('#acol option', o => o.map(x => x.textContent + (x.disabled ? ' [off]' : '')).join(' / ')));
  await pg.click('#acancel');
  await pg.click('#ureset'); await settle();
  console.log('A reset ->', await pg.inputValue('#scol'), await tiles());
  // the other modes still work
  await pg.click('#m-top'); await settle(); console.log('top:', await tiles(), '| line:', await pg.textContent('article.cd[data-id=c3] h3'));
  await pg.click('#m-play'); await settle(); console.log('play:', await tiles());
  await pg.setViewportSize({ width: 420, height: 900 }); await pg.click('#m-range'); await settle();
  console.log('scrollWidth at 420:', await pg.evaluate(() => document.documentElement.scrollWidth));
  await pg.screenshot({ path: OUT + '_col_narrow.png', fullPage: false });
  console.log('errors:', errs.length ? errs.join('\n') : 'none');
  await br.close(); srv.close();
});

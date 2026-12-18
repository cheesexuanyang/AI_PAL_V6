// One look at the slider mock: serve the folder, open in Edge, try the 3 modes, screenshot, report script errors.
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
  console.log('range full:', await tiles(), '|', await pg.textContent('#rh'));
  await pg.screenshot({ path: OUT + '_1full.png', fullPage: true });
  // narrow the range: 2015-2022, fire input + change like a drag that ends
  await pg.$eval('#lo', e => { e.value = 2015; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); });
  await pg.$eval('#hi', e => { e.value = 2022; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); });
  await pg.waitForTimeout(1600);
  console.log('range 2015-2022:', await tiles(), '|', await pg.textContent('#rv'), '|', await pg.textContent('#rh'));
  await pg.screenshot({ path: OUT + '_1range.png', fullPage: true });
  // one year -> months
  await pg.$eval('#lo', e => { e.value = 2023; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); });
  await pg.$eval('#hi', e => { e.value = 2023; e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); });
  await pg.waitForTimeout(1600);
  console.log('range 2023:', await tiles(), '|', await pg.textContent('#rv'), '| line title:', await pg.textContent('article.cd[data-id=c3] h3'));
  await pg.click('#m-top');
  await pg.waitForTimeout(500);
  await pg.$eval('#top', e => { e.value = 15; e.dispatchEvent(new Event('input')); });
  await pg.waitForTimeout(500);
  console.log('top 15:', await tiles(), '| bars:', (await pg.$$('article.cd[data-id=c1] .hbr')).length);
  await pg.screenshot({ path: OUT + '_2top.png', fullPage: true });
  await pg.click('#m-play');
  await pg.waitForTimeout(500);
  await pg.click('#play');
  await pg.waitForTimeout(3200);
  console.log('play after ~3s:', await pg.textContent('#yv'), await tiles(), '|', await pg.textContent('#play'));
  await pg.screenshot({ path: OUT + '_3play.png', fullPage: true });
  await pg.click('#play');
  // narrow width
  await pg.setViewportSize({ width: 420, height: 900 });
  await pg.click('#m-range');
  await pg.waitForTimeout(1200);
  const wide = await pg.evaluate(() => document.documentElement.scrollWidth);
  console.log('scrollWidth at 420:', wide);
  await pg.screenshot({ path: OUT + '_narrow.png', fullPage: false });
  console.log('errors:', errs.length ? errs.join('\n') : 'none');
  await br.close(); srv.close();
});

// Look check of the slider prototype: form view, settings window, Ad Hoc tab, narrow screen.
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
  const tiles = async (h) => (await pg.$$eval(h + ' .tile .tv', e => e.map(x => x.textContent))).join(' | ');
  const set = async (P, lo, hi) => {
    await pg.$eval('#' + P + '-hi', (e, v) => { const L = document.getElementById(e.id.slice(0, -2) + 'lo'); e.value = Math.round((v - +L.dataset.lo) / +L.dataset.step) + (e.id.endsWith('-hi') ? 1 : 0); e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, hi);
    await pg.$eval('#' + P + '-lo', (e, v) => { const L = document.getElementById(e.id.slice(0, -2) + 'lo'); e.value = Math.round((v - +L.dataset.lo) / +L.dataset.step) + (e.id.endsWith('-hi') ? 1 : 0); e.dispatchEvent(new Event('input')); e.dispatchEvent(new Event('change')); }, lo);
    await settle();
  };
  const st = async (t, P, h) => console.log(t + ':', await tiles(h), '\n    val', await pg.textContent('#' + P + '-val'), '| ends', await pg.textContent('#' + P + '-e0'), '-', await pg.textContent('#' + P + '-e1'),
    '\n    hint', await pg.textContent('#' + P + '-hint'), '\n    chips', (await pg.$$eval(h + ' .vd-chips .chip', c => c.map(x => x.textContent))).join(' · '));

  console.log('options:', await pg.$$eval('#sf-col option', o => o.map(x => x.textContent).join(' / ')));
  await st('form full', 'sf', '#dash-form');
  await pg.screenshot({ path: OUT + '_form_full.png', fullPage: true });
  await set('sf', 2015, 2022); await st('commencing 2015-2022', 'sf', '#dash-form');
  console.log('    line:', await pg.textContent('#dash-form article.cd[data-id=c3] h3'));
  await pg.screenshot({ path: OUT + '_form_narrow.png', fullPage: true });
  // a click on the top department bar together with the slider
  await pg.click('#dash-form article.cd[data-id=c1] .hbr[data-k]'); await settle();
  await st('+ click top department', 'sf', '#dash-form');
  await set('sf', 2020, 2020); await st('2020 only (+click)', 'sf', '#dash-form');
  console.log('    line:', await pg.textContent('#dash-form article.cd[data-id=c3] h3'));
  await pg.selectOption('#sf-col', 'a'); await settle(); await st('switch to Age', 'sf', '#dash-form');
  await set('sf', 20, 35); await st('Age 20-35', 'sf', '#dash-form');
  await pg.click('#reopen'); await settle(); await st('reopen', 'sf', '#dash-form');
  console.log('    col after reopen:', await pg.inputValue('#sf-col'));

  // settings window
  await pg.click('#v-set'); await pg.waitForTimeout(300);
  console.log('settings chips:', await pg.textContent('#f-cols'), '| start', await pg.inputValue('#f-start'), '|', await pg.textContent('#w-slider'));
  await pg.click('#f-tg'); await pg.waitForTimeout(200);
  console.log('list rows:', await pg.$$eval('#f-opts label', l => l.length), '| first:', await pg.$$eval('#f-opts label', l => l.slice(0, 4).map(x => x.textContent).join(' || ')));
  await pg.screenshot({ path: OUT + '_settings.png', fullPage: true });
  await pg.fill('#f-find', 'retire'); await pg.waitForTimeout(100);
  console.log('find retire:', await pg.$$eval('#f-opts label', l => l.filter(x => !x.hidden).map(x => x.textContent.split('date ·')[0]).join(' / ')));
  await pg.check('#f-opts input[value=rd]'); await pg.uncheck('#f-opts input[value=a]').catch(e => console.log('uncheck a hidden ok'));
  await pg.fill('#f-find', ''); await pg.waitForTimeout(100); await pg.uncheck('#f-opts input[value=a]');
  await pg.selectOption('#f-start', 'e');
  console.log('after edit:', await pg.textContent('#f-cols'), '| start', await pg.inputValue('#f-start'));
  await pg.click('#v-form'); await settle();
  console.log('form options now:', await pg.$$eval('#sf-col option', o => o.map(x => x.textContent).join(' / ')), '| starts on', await pg.inputValue('#sf-col'));
  await st('form on End Date', 'sf', '#dash-form');
  // empty = program picks
  await pg.click('#v-set'); await pg.waitForTimeout(200);
  for (const k of ['j', 'e', 'rd']) await pg.click('#f-cols [data-rm=' + k + ']');
  console.log('empty:', await pg.textContent('#f-cols'), '|', await pg.textContent('#w-slider'), '| start disabled', await pg.$eval('#f-start', e => e.disabled));
  await pg.click('#v-form'); await settle();
  console.log('program picks on the form:', await pg.$$eval('#sf-col option', o => o.map(x => x.textContent).join(' / ')));
  // query mode rows + slider off
  await pg.click('#v-set'); await pg.waitForTimeout(200);
  await pg.selectOption('#f-from', 'query');
  console.log('query mode: cols hidden', await pg.$eval('#r-cols', e => e.hidden), '| view hidden', await pg.$eval('#r-view', e => e.hidden), '|', await pg.textContent('#w-slider'));
  await pg.selectOption('#f-from', 'typed'); await pg.selectOption('#f-slider', 'false');
  await pg.click('#v-form'); await settle();
  console.log('slider off: slider hidden', await pg.$eval('#sl-form', e => e.hidden), '| tiles', await tiles('#dash-form'));
  await pg.click('#v-set'); await pg.selectOption('#f-slider', 'true'); await pg.click('#v-form'); await settle();

  // Ad Hoc
  await pg.click('#v-adhoc'); await pg.waitForSelector('#dash-adhoc article.cd[data-id=m3]'); await settle();
  console.log('adhoc options:', await pg.$$eval('#sa-col option', o => o.map(x => x.textContent).join(' / ')));
  await st('adhoc full', 'sa', '#dash-adhoc');
  await pg.screenshot({ path: OUT + '_adhoc.png', fullPage: true });
  await pg.selectOption('#sa-col', 'a'); await settle(); await set('sa', 5, 30); await st('Days 5+', 'sa', '#dash-adhoc');
  await pg.screenshot({ path: OUT + '_adhoc_days.png', fullPage: true });
  await pg.selectOption('#sa-col', 'f'); await settle(); await set('sa', 2022, 2022); await st('Start 2022 only', 'sa', '#dash-adhoc');
  console.log('    line:', await pg.textContent('#dash-adhoc article.cd[data-id=m3] h3'));
  await pg.click('#exec').catch(() => {}); await settle(); console.log('after Execute (params closed, may not click):', await pg.textContent('#sa-val'));
  await pg.setViewportSize({ width: 420, height: 900 }); await pg.click('#v-form'); await settle();
  console.log('scrollWidth at 420:', await pg.evaluate(() => document.documentElement.scrollWidth));
  await pg.screenshot({ path: OUT + '_narrow.png', fullPage: false });
  console.log('errors:', errs.length ? errs.join('\n') : 'none');
  await br.close(); srv.close();
});

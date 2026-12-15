// Renders the guide's pages with docx-preview in Edge (no Word / LibreOffice on this PC) -> render\page_NN.png
const fs = require('fs');
const path = require('path');
const { chromium } = require('C:/AI_PAL_V5/ui-tests/node_modules/playwright');
const FILE = process.argv[2] || path.join(__dirname, 'View Builder and Dashboard - User Guide.docx');
const OUT = path.join(__dirname, 'render');
(async () => {
  fs.rmSync(OUT, { recursive: true, force: true }); fs.mkdirSync(OUT);
  const browser = await chromium.launch({ channel: 'msedge' });
  const page = await browser.newPage({ viewport: { width: 900, height: 1200 } });
  await page.setContent('<html><body style="background:#ddd"><div id=c></div></body></html>');
  await page.addScriptTag({ path: path.join(__dirname, 'node_modules/jszip/dist/jszip.min.js') });
  await page.addScriptTag({ path: path.join(__dirname, 'node_modules/docx-preview/dist/docx-preview.min.js') });
  const b64 = fs.readFileSync(FILE).toString('base64');
  const n = await page.evaluate(async (b64) => {
    const bin = Uint8Array.from(atob(b64), c => c.charCodeAt(0));
    await docx.renderAsync(new Blob([bin]), document.getElementById('c'), null, { breakPages: true, ignoreLastRenderedPageBreak: false });
    await Promise.all([...document.images].map(i => i.decode().catch(() => {})));
    return document.querySelectorAll('section.docx').length;
  }, b64);
  // docx-preview does not break pages by itself: the one long page is cut into A4-high slices (about one page each)
  const r = await page.locator('section.docx').first().boundingBox();
  await page.setViewportSize({ width: 900, height: Math.ceil(r.y + r.height + 20) });
  const H = Math.round(r.width * 297 / 210);
  for (let y = 0, i = 1; y < r.height; y += H, i++)
    await page.screenshot({ path: path.join(OUT, `page_${String(i).padStart(2, '0')}.png`), clip: { x: r.x, y: r.y + y, width: r.width, height: Math.min(H, r.height - y) } });
  console.log('pages (as docx-preview breaks them): ' + n);
  await browser.close();
})();

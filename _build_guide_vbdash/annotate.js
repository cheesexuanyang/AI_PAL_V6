// Marks the guide pictures (15 Dec 2026): crop + red rounded boxes + red numbered circles (the earlier guides' look).
// node annotate.js            -> img\*.png (the guide's pictures)
// node annotate.js --sheet    -> also review sheets (sheet_N.png, 4 pictures each, small)
const fs = require('fs');
const path = require('path');
const { chromium } = require('C:/AI_PAL_V5/ui-tests/node_modules/playwright');

const SHOTS = 'C:/AI_PAL_V5/ui-tests/shots/';
const VB = SHOTS + 'vbdash_guide_vb_120655/', FB = SHOTS + 'vbdash_guide_fb_120526/';
const CL = SHOTS + (process.env.CLEAN_DIR || 'vbdash_guide_cleanup_121128') + '/';
const OUT = path.join(__dirname, 'img');
// output px per screen (CSS) px (the pictures were taken at 2 px per CSS px): small cut-outs keep the full sharpness
const outScale = c => c.w < 1300 ? 2 : 1.25;
// how wide the picture is shown in the guide (inches): a full screen fills the 6.27 in text width; a cut-out is shown larger
// than its share, but never taller than 4.6 in. The marks are drawn the same size on the page whatever the picture.
const dispIn = c => Math.min(6.27, Math.max(3.2, c.w * 0.0075), 4.6 * c.w / c.h);

// m: recorded mark numbers (renumbered 1..n in this order) or explicit boxes {x,y,w,h} in CSS px
const SPEC = [
  { name: 'vb_list', dir: VB, crop: { x: 0, y: 95, w: 1904, h: 420 }, m: [1] },
  { name: 'vb_new', dir: VB, m: [1, 2, 3, 4] },
  { name: 'vb_draft', dir: VB, m: [{ x: 56, y: 362, w: 232, h: 346 }, 3, 4, { x: 11, y: 148, w: 1568, h: 42 }] },
  { name: 'vb_columns', dir: VB, crop: { x: 1345, y: 190, w: 559, h: 380 }, m: [1, 2] },
  { name: 'vb_preview', dir: VB, crop: { x: 1345, y: 190, w: 559, h: 724 }, m: [1, 2] },
  { name: 'vb_title', dir: VB, crop: { x: 0, y: 136, w: 1000, h: 66 }, m: [1, 2] },
  { name: 'vb_publish_ask', dir: VB, crop: { x: 1000, y: 136, w: 904, h: 260 }, m: [{ x: 1815, y: 152, w: 77, h: 40, left: true }, 1, 2] },
  { name: 'vb_live', dir: VB, crop: { x: 900, y: 136, w: 1004, h: 70 }, m: [1, 2, 3] },
  { name: 'adhoc_list', dir: VB, crop: { x: 0, y: 95, w: 1000, h: 260 }, m: [{ x: 69, y: 219, w: 214, h: 32 }] },
  { name: 'adhoc_table', dir: VB, m: [1, 2] },
  { name: 'adhoc_dashboard', dir: VB, m: [1, 2, 3] },
  { name: 'adhoc_filtered', dir: VB, m: [1, 2] },
  { name: 'fb_builder', dir: FB, m: [1, 2] },
  { name: 'fb_gear', dir: FB, crop: { x: 330, y: 270, w: 1574, h: 220 }, m: [{ x: 1780, y: 300, w: 36, h: 34, left: true }] },
  { name: 'fb_settings', dir: FB, crop: { x: 195, y: 60, w: 750, h: 740 }, m: [1, 2, 3, { x: 209, y: 537, w: 725, h: 36 }, { x: 209, y: 745, w: 725, h: 38 }] },
  { name: 'fb_view_list', dir: FB, crop: { x: 190, y: 20, w: 760, h: 700 }, m: [1] },
  { name: 'fb_design', dir: FB, m: [{ x: 22, y: 26, w: 400, h: 30 }, { x: 26, y: 160, w: 1852, h: 710 }, { x: 1732, y: 23, w: 145, h: 36 }, { x: 1816, y: 76, w: 63, h: 36 }] },
  { name: 'fb_chart_tools', dir: FB, crop: { x: 20, y: 150, w: 960, h: 420 }, m: [1, 2, 3, 4] },
  { name: 'fb_add_chart', dir: FB, crop: { x: 15, y: 630, w: 1889, h: 284 }, m: [1] },
  { name: 'screen_dashboard', dir: FB, m: [] },
  { name: 'vb_reopened', dir: CL, crop: { x: 900, y: 136, w: 1004, h: 70 }, m: [1, 2], optional: true },
  { name: 'vb_unpublish_ask', dir: CL, crop: { x: 1000, y: 136, w: 904, h: 300 }, m: [1, 2], optional: true },
];

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const browser = await chromium.launch({ channel: 'msedge' });
  const page = await browser.newPage();
  await page.setContent('<canvas id=c></canvas>');
  const made = [];
  for (const s of SPEC) {
    const boxesFile = s.dir + 'boxes.json';
    if (!fs.existsSync(boxesFile) || !fs.existsSync(s.dir + s.name + '.png')) { if (!s.optional) console.log('MISSING ' + s.name); continue; }
    const rec = JSON.parse(fs.readFileSync(boxesFile, 'utf8')).shots[s.name];
    const crop = s.crop || rec.crop;
    const marks = s.m.map(k => typeof k === 'number' ? rec.marks.find(r => r.n === k) : k);
    marks.forEach((mk, i) => { if (!mk) console.log(`  ! ${s.name}: mark ${s.m[i]} was not recorded`); });
    const data = 'data:image/png;base64,' + fs.readFileSync(s.dir + s.name + '.png').toString('base64');
    const O = outScale(crop), D = dispIn(crop), PPI = crop.w * O / D;
    const png = await page.evaluate(async ({ data, crop, marks, O, PPI }) => {
      const img = new Image(); img.src = data; await img.decode();
      const c = document.getElementById('c'); const W = Math.round(crop.w * O), H = Math.round(crop.h * O);
      c.width = W; c.height = H;
      const g = c.getContext('2d');
      g.imageSmoothingQuality = 'high';
      g.drawImage(img, crop.x * 2, crop.y * 2, crop.w * 2, crop.h * 2, 0, 0, W, H);
      const notes = [];
      marks.forEach((m, i) => {
        if (!m) return;
        let x = (m.x - crop.x) * O, y = (m.y - crop.y) * O, w = m.w * O, h = m.h * O;
        // keep the box inside the picture
        const x2 = Math.min(W - 3, x + w), y2 = Math.min(H - 3, y + h); x = Math.max(3, x); y = Math.max(3, y); w = x2 - x; h = y2 - y;
        if (w < 6 || h < 6) { notes.push('mark ' + (i + 1) + ' outside the crop'); return; }
        g.lineWidth = 0.02 * PPI; g.strokeStyle = '#E03030';
        g.beginPath(); g.roundRect(x, y, w, h, 0.05 * PPI); g.stroke();
        const r = 0.075 * PPI; let cx = m.left ? x : x + w, cy = y;
        cx = Math.min(W - r - 2, Math.max(r + 2, cx)); cy = Math.min(H - r - 2, Math.max(r + 2, cy));
        g.beginPath(); g.arc(cx, cy, r, 0, Math.PI * 2); g.fillStyle = '#E03030'; g.fill();
        g.lineWidth = 0.012 * PPI; g.strokeStyle = '#fff'; g.stroke();
        g.fillStyle = '#fff'; g.font = 'bold ' + Math.round(0.095 * PPI) + 'px Arial'; g.textAlign = 'center'; g.textBaseline = 'middle';
        g.fillText(String(i + 1), cx, cy + 1);
      });
      // a thin grey frame round the picture
      g.lineWidth = Math.max(2, 0.008 * PPI); g.strokeStyle = '#BBBBBB'; g.strokeRect(1, 1, W - 2, H - 2);
      return { url: c.toDataURL('image/png'), notes, W, H };
    }, { data, crop, marks, O, PPI });
    fs.writeFileSync(path.join(OUT, s.name + '.png'), Buffer.from(png.url.split(',')[1], 'base64'));
    made.push({ name: s.name, w: png.W, h: png.H, inches: +D.toFixed(2), marks: marks.filter(Boolean).length });
    console.log(`${s.name} ${png.W}x${png.H} marks ${marks.filter(Boolean).length}${png.notes.length ? ' ! ' + png.notes.join(', ') : ''}`);
  }
  fs.writeFileSync(path.join(OUT, 'sizes.json'), JSON.stringify(made, null, 1));
  if (process.argv.includes('--sheet')) {
    for (let i = 0; i < made.length; i += 4) {
      const group = made.slice(i, i + 4);
      const html = '<body style="margin:0;background:#fff;width:1400px">' + group.map(m => `<div style="font:14px Arial;margin:6px">${m.name}</div><img style="max-width:1380px;max-height:520px;margin:0 6px" src="data:image/png;base64,${fs.readFileSync(path.join(OUT, m.name + '.png')).toString('base64')}">`).join('') + '</body>';
      await page.setViewportSize({ width: 1400, height: 800 });
      await page.setContent(html);
      await page.waitForTimeout(300);
      await page.screenshot({ path: path.join(__dirname, `sheet_${i / 4 + 1}.png`), fullPage: true });
      await page.setContent('<canvas id=c></canvas>');
    }
  }
  await browser.close();
})();

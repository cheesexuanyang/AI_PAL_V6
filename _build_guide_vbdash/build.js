// Builds "View Builder and Dashboard - User Guide.docx" (15 Dec 2026) in the look of the earlier AI Pal guides
// (Report Design Agent - User Guide.docx): A4, Arial 11, blue headings, numbered steps, marked pictures with captions, callouts.
const fs = require('fs');
const path = require('path');
const {
  Document, Packer, Paragraph, TextRun, ImageRun, Table, TableRow, TableCell, WidthType, ShadingType, AlignmentType,
  LevelFormat, Footer, PageNumber, BorderStyle, HeadingLevel
} = require('docx');

const IMG = path.join(__dirname, 'img');
const SIZES = Object.fromEntries(JSON.parse(fs.readFileSync(path.join(IMG, 'sizes.json'), 'utf8')).map(s => [s.name, s]));
const OUT = process.argv[2] || path.join(__dirname, 'View Builder and Dashboard - User Guide.docx');
const GUIDE = 'View Builder and Dashboard - User Guide';
const BLUE = '1F5FA8';

// text with **bold** parts
const runs = (s, base = {}) => s.split(/(\*\*[^*]+\*\*)/).filter(Boolean).map(p =>
  p.startsWith('**') ? new TextRun({ ...base, text: p.slice(2, -2), bold: true }) : new TextRun({ ...base, text: p }));
const P = (s, opt = {}) => new Paragraph({ children: runs(s), spacing: { after: 160 }, ...opt });
const H1 = s => new Paragraph({ heading: HeadingLevel.HEADING_1, children: [new TextRun(s)] });
let stepList = 0;
const H2 = s => { stepList++; return new Paragraph({ heading: HeadingLevel.HEADING_2, children: [new TextRun(s)] }); };
const N = s => new Paragraph({ children: runs(s), numbering: { reference: 'steps', level: 0, instance: stepList }, spacing: { after: 100 } });
const B = s => new Paragraph({ children: runs(s), numbering: { reference: 'bullets', level: 0 }, spacing: { after: 80 } });
const pic = (name, caption) => {
  const s = SIZES[name];
  if (!s) throw new Error('no picture ' + name);
  let w = s.inches, h = w * s.h / s.w;
  if (h > 8) { h = 8; w = h * s.w / s.h; }
  return [
    new Paragraph({ alignment: AlignmentType.CENTER, keepNext: true, spacing: { before: 120, after: 60 },
      children: [new ImageRun({ type: 'png', data: fs.readFileSync(path.join(IMG, name + '.png')),
        transformation: { width: Math.round(w * 96), height: Math.round(h * 96) }, altText: { title: name, description: caption, name } })] }),
    new Paragraph({ alignment: AlignmentType.CENTER, spacing: { after: 240 }, children: [new TextRun({ text: caption, italics: true, color: '555555', size: 18 })] })];
};
const callout = (label, s, color, fill) => new Paragraph({
  border: { left: { style: BorderStyle.SINGLE, size: 18, color, space: 8 } },
  shading: { type: ShadingType.CLEAR, color: 'auto', fill },
  spacing: { before: 80, after: 200 }, indent: { left: 160 },
  children: [new TextRun({ text: label + ' ', bold: true, color }), ...runs(s)] });
const WATCH = s => callout('Watch out:', s, 'B3261E', 'FDECEA');
const TIP = s => callout('Tip:', s, BLUE, 'E8F1FB');
const KNOW = s => callout('Good to know:', s, BLUE, 'E8F1FB');

const cellBorder = { style: BorderStyle.SINGLE, size: 4, color: 'CCCCCC' };
const cell = (s, w, head, boldFirst) => new TableCell({
  width: { size: w, type: WidthType.DXA },
  borders: { top: cellBorder, bottom: cellBorder, left: cellBorder, right: cellBorder },
  shading: head ? { type: ShadingType.CLEAR, color: 'auto', fill: 'DCE9F7' } : undefined,
  margins: { top: 80, bottom: 80, left: 120, right: 120 },
  children: [new Paragraph({ spacing: { after: 40 }, children: head || boldFirst ? [new TextRun({ text: s, bold: true })] : runs(s) })] });
const table = (widths, head, rows) => new Table({
  width: { size: widths.reduce((a, b) => a + b, 0), type: WidthType.DXA }, columnWidths: widths,
  rows: [new TableRow({ tableHeader: true, children: head.map((h, i) => cell(h, widths[i], true)) }),
    ...rows.map(r => new TableRow({ cantSplit: true, children: r.map((c, i) => cell(c, widths[i], false, i === 0)) }))] });

const body = [
  new Paragraph({ heading: HeadingLevel.TITLE, children: [new TextRun(GUIDE)] }),
  new Paragraph({ spacing: { after: 360 }, children: [new TextRun({ text: 'Make a view by chatting, see it as charts in Ad Hoc Query, and put a dashboard on your own form', color: '555555', size: 26 })] }),

  H1('What this is for'),
  P('A **view** is a ready-made table in the database, built from one or more MecWise tables. Ad Hoc Query, reports and dashboards read their rows from views. This guide has three parts:'),
  table([2300, 4226, 2500], ['Part', 'What you do', 'Does it use the AI?'], [
    ['Part 1 - The View Builder', 'Describe the view you need in plain words. AI Pal drafts it on a map, you check it and publish it. It then shows in Ad Hoc Query.', 'Only when you chat with AI Pal. The map, the preview and Publish don\'t.'],
    ['Part 2 - The dashboard in Ad Hoc Query', 'Open a query and switch to its Dashboard tab: boxes and charts of its rows. Click a chart to filter.', 'No. The program counts the rows.'],
    ['Part 3 - A dashboard on your own form', 'Add a Dashboard to a form in Form Builder, pick a view and design its charts.', 'No.']]),
  new Paragraph({ spacing: { after: 120 }, children: [] }),
  P('Parts 1 and 3 are for administrators. Part 2 is for anyone who uses Ad Hoc Query.'),
  KNOW('Everything is locked to your company: the preview, Ad Hoc Query and the dashboards show only your company\'s rows. The AI never sees the rows themselves, only the names of tables and columns and how many rows there are.'),
  P('The pictures in this guide come from a test site. The names and numbers in them are test data.', { children: [new TextRun({ text: 'The pictures in this guide come from a test site. The names and numbers in them are test data.', color: '555555' })] }),

  H1('Part 1 - Make a view with the View Builder'),
  H2('Step 1 - Open the View Builder'),
  N('Sign in through the **administrator sign-in**. The View Builder is for administrators only.'),
  N('Go to **AI Suite > AI Agent Builder > AI View Builder**. The list of saved view designs opens.'),
  N('Click **New** (1).'),
  ...pic('vb_list', 'The saved view designs. (1) New. Double-click a design to open it again.'),

  H2('Step 2 - Describe the view to AI Pal'),
  P('The new design opens with AI Pal on the left, already talking to the View Builder Agent.'),
  ...pic('vb_new', 'A new design. (1) AI Pal. (2) The title, the description and Publish. (3) The map of the view. (4) Columns, Filters, SQL and Preview.'),
  N('In AI Pal\'s message box, describe the view in plain words and send it. For example: "Show each employee with their department, gender and the date they joined."'),
  N('AI Pal finds the tables and checks its draft. This usually takes under a minute. If it asks you a question, click an answer or type one.'),
  N('Its draft lands on the map by itself. If it doesn\'t, click **Open on the map** under its reply.'),
  ...pic('vb_draft', 'AI Pal\'s draft. (1) The draft under its reply. (2) The draft on the map: the tables, the ticked columns and the join lines. (3) The program has checked it. (4) The title and description, filled in by AI Pal.'),
  TIP('Say what one row should be ("each employee", "each leave application") and the columns you want. Add conditions in the same sentence, such as "this year only".'),
  WATCH('Check that AI Pal picked the right tables. Its reply says which tables it used and why. If one is wrong, tell it, for example "use the employee\'s current department".'),

  H2('Step 3 - Check the view'),
  N('**Columns** (1) lists the view\'s columns in order (2). The **Caption** is the heading people see in Ad Hoc Query; click it to change it. Untick a column to drop it. Tick **Filter box** to give people a filter for that column in Ad Hoc Query: dates get From and To, other columns a pick list of their values.'),
  ...pic('vb_columns', '(1) The Columns tab. (2) Each column with its caption, total and filter box.'),
  N('**Preview** (1) shows the first 20 rows for your company (2) and how many rows there are in all. A green line says when each row is one of what you asked for, such as one row per employee with no duplicates.'),
  ...pic('vb_preview', '(1) The Preview tab. (2) The first rows of the view, for your company only.'),
  N('**SQL** shows the view\'s SQL, for those who read it. **Filters** lists conditions on the rows, such as "this year only".'),
  P('To change the view, ask AI Pal again ("add their job title", "only staff who joined this year"), or change the map yourself: tick or untick columns, click **+ Add table**, or drag a join line (or a dot on a table\'s edge) onto another table to join them.'),
  TIP('Every change makes a new draft. The **Draft** list next to Publish takes you back to an earlier one, and **Undo** steps back one change. They last while the design is open.'),
  WATCH('AI Pal doesn\'t see changes you make by hand on the map. Its next draft starts from its own last draft, so make your own changes last.'),

  H2('Step 4 - Name it and publish it'),
  N('Check the **View title** (1) and **Description** (2). The title becomes the query\'s name in Ad Hoc Query, and the database view is named after it (AV_ and the title).'),
  ...pic('vb_title', '(1) View title. (2) Description.'),
  N('Click **Publish** (1), at the top right. It first says what it will do (2): the view\'s name, where it goes in Ad Hoc Query (Employee Queries), and whether the view has sensitive columns or filter boxes.'),
  N('Click **Yes, publish** (3).'),
  ...pic('vb_publish_ask', '(1) Publish. (2) What Publish will do. (3) Yes, publish.'),
  N('After a few seconds the design is **Live** (1), with the name of its database view (2). Click **Open in Adhoc Query** (3) to see it (Part 2).'),
  ...pic('vb_live', 'A published view. (1) Live. (2) The database view. (3) Open in Adhoc Query.'),
  KNOW('Publish saves the design first. To keep a design without publishing it, click **Save** at the top; it stays in the list as a Draft.'),
  KNOW('Columns with pay, bank details, identity numbers, addresses, contact details and other personal details count as sensitive. The program doesn\'t put one in a view without a reason, and the Publish box says whether the view has any.'),

  H2('Step 5 - Change or remove a published view'),
  P('A published design is locked. To change it, open it from the list and click **Unpublish** (2). Change it, then publish it again.'),
  ...pic('vb_reopened', 'A published design, opened again. (1) Live. (2) Unpublish.'),
  P('Unpublish first says what it removes (1). Click **Yes, unpublish** (2). The design stays in the list as a Draft.'),
  ...pic('vb_unpublish_ask', '(1) What Unpublish removes. (2) Yes, unpublish.'),
  WATCH('Unpublish removes the query from Ad Hoc Query for everyone. Publishing again makes a new query, so report layouts saved on the old one don\'t carry over. If something else in the database still uses the view, Unpublish removes nothing and says what uses it.'),

  H1('Part 2 - See a query as a dashboard in Ad Hoc Query'),
  H2('Step 1 - Open the query'),
  N('Go to **Modules > Adhoc Query > Adhoc Query (NEW)**. Views published from the View Builder are under **Employee Queries** (1). Click the query. (From the View Builder, **Open in Adhoc Query** does the same.)'),
  ...pic('adhoc_list', 'Employee Queries, with a published view (1).'),
  N('The query opens on the **Table** tab with its rows (2), as before. The **Dashboard** tab is next to it (1).'),
  ...pic('adhoc_table', '(1) The Table and Dashboard tabs. (2) The rows.'),

  H2('Step 2 - Switch to the Dashboard tab'),
  P('Click **Dashboard** (1). The program counts all the query\'s rows for your company and shows boxes at the top (2) and charts below them (3): counts by the query\'s columns, and how many per year for a date column.'),
  ...pic('adhoc_dashboard', 'The Dashboard tab. (1) Dashboard. (2) The boxes: the number of records and the biggest values. (3) The charts.'),

  H2('Step 3 - Click a chart to filter'),
  P('Click a bar, slice, cell or point (1). The whole dashboard then counts only those rows, and the filter shows next to **Showing** (2). Click the × on it to remove the filter.'),
  ...pic('adhoc_filtered', 'After a click on M in the gender chart. (1) The part clicked. (2) The filter, with its ×.'),
  TIP('If you change the **Parameters** and click **Execute** on the Table tab, the dashboard is counted again for the new results.'),
  KNOW('The Dashboard tab works for queries that read a view, not only the ones made with the View Builder. A query that reads something else says "This query has no dashboard" and why.'),

  H1('Part 3 - Put a dashboard on your own form'),
  H2('Step 1 - Add the Dashboard to the form'),
  N('Open your form in **Form Builder**, with Views set to **Designer**.'),
  N('Drag **Dashboard** (1) from the Fields list onto the form. Its settings open by themselves.'),
  ...pic('fb_builder', 'Form Builder. (1) Dashboard in the Fields list. (2) A Dashboard on a form.'),
  N('To open the settings of a Dashboard that is already on the form, point at it and click its gear button (1).'),
  ...pic('fb_gear', 'Point at the Dashboard: (1) its gear button opens its settings.'),

  H2('Step 2 - Pick the view'),
  N('Leave **ViewFrom** on "A view I pick". (The other choice, "The query open on the screen", is for the Ad Hoc Query screen.)'),
  N('In **View** (1), pick the view. Views published from the View Builder come first, marked "Published", then the other views on the list. Type to search by name or words.'),
  ...pic('fb_view_list', 'The View list (1). Published views are at the top.'),
  P('The View box says when a name can\'t be used, for example a table, a history copy, or a view without a company column.'),

  H2('Step 3 - Set it up'),
  ...pic('fb_settings', 'The Dashboard\'s settings. (1) View. (2) Design. (3) DesignStatus. (4) Height. (5) ClickToFilter.'),
  B('**Design** (2) opens the design window (Step 4). Without a design, the program picks the charts from the view each time the form opens.'),
  B('**DesignStatus** (3) says what the form will show: your design, with its date and number of charts, or the program\'s picks.'),
  B('**Height** (4) is the dashboard\'s height on the form, in pixels. Give it room, for example 700. With a low height the charts scroll inside the box.'),
  B('**ClickToFilter** (5): True lets people click a chart to filter the dashboard. False is view only.'),

  H2('Step 4 - Design the charts'),
  P('The design window shows the boxes and charts made from all the view\'s rows for your company.'),
  ...pic('fb_design', 'The design window. (1) The view and its number of rows. (2) The boxes and charts. (3) Cancel and Done. (4) Reset.'),
  N('Point at a chart to see its tools. Pick another chart type (2), such as Bars, Bars across, Pie, Donut or Treemap, or remove the chart with × (3). The message that follows has an Undo.'),
  N('Drag a chart by its title (1) to move it. Pull the edge between two charts (4) to make one wider.'),
  ...pic('fb_chart_tools', 'A chart\'s tools. (1) Drag it by its title. (2) Chart types. (3) Remove. (4) The edge to pull.'),
  N('**Add a chart**, under the charts, lists other charts the view can make (1). Click one to add it.'),
  ...pic('fb_add_chart', 'Add a chart (1).'),
  N('**Undo** (Ctrl+Z) steps back one change. **Reset** goes back to the program\'s picks.'),
  N('Click **Done** to keep the design, or **Cancel** to drop the changes.'),
  P('Clicking a bar doesn\'t filter while you design. It does on the form.'),
  WATCH('Done keeps the design in the settings only. Click **Save** in the settings window, then save the form, or the design is lost.'),

  H2('Step 5 - See it on the screen'),
  P('Open the screen as usual. The dashboard shows your design, counted from the view\'s rows for the company you signed in with. If ClickToFilter is True, a click on a chart filters the others, as in Part 2.'),
  ...pic('screen_dashboard', 'A form with its dashboard.'),
  KNOW('For developers: the Events tab of the settings has OnAfterRender and OnFilterChanged, to run code when the dashboard is drawn or filtered.'),

  H1('If something goes wrong'),
  table([3000, 6026], ['What you see', 'What to do'], [
    ['The View Builder shows a notice about the admin sign-in, and AI Pal can\'t help', 'Sign out, then sign in through the administrator sign-in.'],
    ['AI Pal isn\'t beside the map', 'Make the browser window wider (or zoom out), then open the design again. On a narrow window, open AI Pal with its round button and click Open on the map under its draft.'],
    ['AI Pal picked the wrong table, or the Preview says rows repeat', 'Tell AI Pal what is wrong in plain words, or fix the map yourself. Check the Preview again before you publish.'],
    ['Publish or Unpublish says it can\'t', 'Read its red message: it says why, for example that something else in the database still uses the view.'],
    ['The View list in the Dashboard settings is empty', 'The View Builder\'s list of views hasn\'t been built on this site yet. Ask your IT team to finish the View Builder setup.'],
    ['"This query has no dashboard"', 'The query doesn\'t read a view. Use the Table tab.'],
    ['"No records" or "One record" in the design window', 'The view has no rows, or only one, for your company. A dashboard needs more than one. Pick another view.'],
    ['The dashboard on the form is cramped', 'Raise Height in its settings, then save the settings and the form.'],
    ['A screen looks old after an update', 'Clear the browser\'s saved data for the site, then sign in again.']]),
];

const doc = new Document({
  creator: 'AI Pal', title: GUIDE,
  styles: {
    default: { document: { run: { font: 'Arial', size: 22 } } },
    paragraphStyles: [
      { id: 'Title', name: 'Title', basedOn: 'Normal', next: 'Normal', run: { font: 'Arial', size: 48, bold: true, color: BLUE }, paragraph: { spacing: { before: 0, after: 80 } } },
      { id: 'Heading1', name: 'Heading 1', basedOn: 'Normal', next: 'Normal', quickFormat: true, run: { font: 'Arial', size: 30, bold: true, color: BLUE }, paragraph: { spacing: { before: 360, after: 120 }, keepNext: true, outlineLevel: 0 } },
      { id: 'Heading2', name: 'Heading 2', basedOn: 'Normal', next: 'Normal', quickFormat: true, run: { font: 'Arial', size: 24, bold: true }, paragraph: { spacing: { before: 240, after: 100 }, keepNext: true, outlineLevel: 1 } }]
  },
  numbering: { config: [
    { reference: 'steps', levels: [{ level: 0, format: LevelFormat.DECIMAL, text: '%1.', alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 360, hanging: 360 } } } }] },
    { reference: 'bullets', levels: [{ level: 0, format: LevelFormat.BULLET, text: '•', alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 360, hanging: 360 } } } }] }] },
  sections: [{
    properties: { page: { size: { width: 11906, height: 16838 }, margin: { top: 1440, right: 1440, bottom: 1440, left: 1440 } } },
    footers: { default: new Footer({ children: [new Paragraph({ alignment: AlignmentType.RIGHT,
      children: [new TextRun({ text: GUIDE + '   |   Page ', color: '777777', size: 16 }), new TextRun({ children: [PageNumber.CURRENT], color: '777777', size: 16 })] })] }) },
    children: body
  }]
});
Packer.toBuffer(doc).then(buf => { fs.writeFileSync(OUT, buf); console.log('wrote ' + OUT + ' ' + buf.length + ' bytes'); });

// The Report Design agent's own reports (18-Nov-2026, the boss's request: "the plugin is able to generate the report with
// the design on it"). The rows come from a read-only query on the agent's data sources; the AI only plans the report (title,
// column captions, which totals and breakdowns). The program draws it in the house style and works out every number from
// the rows itself. The rows travel inside the layout (a JSON data source), so the .repx shows the same data wherever it is
// opened, and the agent's later changes (looks, edits) work on it like on any uploaded report.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DevExpress.XtraPrinting;
using DevExpress.XtraPrinting.Shape;
using DevExpress.XtraReports.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XC = DevExpress.XtraCharts;
using DxBool = DevExpress.Utils.DefaultBoolean;

namespace MecWise.Blazor.Api.Services.ReportDesign
{
    /// <summary>A column of the report's list: the row field it shows, its title, and how its values print.</summary>
    public sealed class DataReportColumn
    {
        public string Field;
        public string Caption;
        /// <summary>text, number (whole numbers), amount (2 decimals) or date.</summary>
        public string Kind;
        /// <summary>The column's total, printed under it in the list's Total row (20-Nov-2026: the Adhoc Query lightbulb's
        /// column sums - its leave report has 11, too many for boxes); worked out elsewhere, written as printed. Null = none.</summary>
        public string Total;
    }

    /// <summary>A number in the summary boxes: how many rows (count), how many different values of a column (distinct),
    /// or a column added up (sum).</summary>
    public sealed class DataReportTotal
    {
        public string Label;
        public string Kind;
        public string Field;
        /// <summary>The number already worked out elsewhere, written as the box shows it (19-Nov-2026: the Adhoc Query
        /// lightbulb's own count, so its designed report and today's plain one print the same); null = worked out from
        /// the rows.</summary>
        public string Value;
    }

    /// <summary>A breakdown table: how many rows have each value of a column, biggest first.</summary>
    public sealed class DataReportBreakdown
    {
        public string Label;
        public string Field;
    }

    /// <summary>A value on a details page (19-Nov-2026: the Adhoc Query lightbulb's one-record "form"): a column of the
    /// one record, with its label, under its section's caption.</summary>
    public sealed class DataReportField
    {
        public string Section;
        public string Label;
        public string Field;
    }

    /// <summary>A chart in the Charts section on page 1, under the summary (20-Nov-2026, the boss's request: charts as a
    /// summary of the report): how many records have each value of one of the count tables' columns, as bars or a pie, in a
    /// colour. The program counts the values from the report's own rows; no AI.</summary>
    public sealed class DataReportChart
    {
        public string Field;
        /// <summary>bars, across, pie, line (a date column's) or bell (a number column's, 30-Nov-2026).</summary>
        public string Kind = "bars";
        /// <summary>"" = the report's main colour (the agent's); blue, orange, green or violet; many = a colour per slice (pies).</summary>
        public string Colour = "";
    }

    /// <summary>
    /// A bell curve's numbers (30-Nov-2026, the user's wish: a bell curve of a number column): its values in even ranges with
    /// round edges - the first starts at Start, each Width wide, a value on an edge counting in the range it starts - how many
    /// records fall in each, and the average and spread (standard deviation) of the values the curve is drawn from. Records
    /// without a number are left out.
    /// </summary>
    public sealed class BellNumbers
    {
        public double Start, Width, Mean, Spread;
        public int[] Counts;
        /// <summary>How many records have a number.</summary>
        public int Records;
        /// <summary>Every value is a whole number.</summary>
        public bool Whole;
        /// <summary>The decimals the ranges' edges print with.</summary>
        public int Decimals;

        public double End { get { return Start + Counts.Length * Width; } }

        /// <summary>The curve at x: how many records a range as wide as a bar would hold there, if the values followed the bell.</summary>
        public double Expected(double x)
        {
            double z = (x - Mean) / Spread;
            return Records * Width * Math.Exp(-z * z / 2) / (Spread * Math.Sqrt(2 * Math.PI));
        }
    }

    /// <summary>The AI's plan for a report, kept to what the rows really have.</summary>
    public sealed class DataReportPlan
    {
        // MaxColumns 20 -> 30 (20-Nov-2026, the user's OK): the PC's Leave Status Enquiry has 21 columns, and its lightbulb
        // report came out plain; past 20 columns the text is a notch smaller (DataReportBuilder.Build), on a landscape page
        public const int MaxTotals = 4, MaxBreakdowns = 3, MaxColumns = 30;
        public string Title = "Report";
        public string ListTitle = "Details";
        public List<DataReportColumn> Columns = new List<DataReportColumn>();
        public List<DataReportTotal> Totals = new List<DataReportTotal>();
        public List<DataReportBreakdown> Breakdowns = new List<DataReportBreakdown>();
        /// <summary>A details page in the list's place (19-Nov-2026): one record's values by section. Empty = a list.</summary>
        public List<DataReportField> Fields = new List<DataReportField>();
        /// <summary>The charts on page 1 under the summary (20-Nov-2026), each on a count table's column, in the tables'
        /// order; a list only. Empty = none.</summary>
        public List<DataReportChart> Charts = new List<DataReportChart>();

        public bool IsDetailsPage { get { return Fields.Count > 0; } }

        /// <summary>A copy of the plan with the charts asked for ([{field, kind, colour}], e.g. from the lightbulb popup's
        /// picker): only on the count tables' columns (the user's choice, 20-Nov-2026), one per column, in the tables' order,
        /// none on a details page. Unknown kinds are left out, unknown colours become the main colour.</summary>
        public DataReportPlan WithCharts(JArray asked)
        {
            DataReportPlan copy = Restore(ToJson()) ?? new DataReportPlan { Title = Title, ListTitle = ListTitle, Columns = Columns, Totals = Totals, Breakdowns = Breakdowns, Fields = Fields };
            copy.Charts = new List<DataReportChart>();
            if (IsDetailsPage || asked == null) return copy;
            var listed = new HashSet<string>(Columns.Select(c => c.Field), StringComparer.OrdinalIgnoreCase);
            // the first usable one for each column: a line asked of a count table's column (or bars of a date column) is left out
            var wanted = new List<DataReportChart>();
            foreach (JObject a in asked.OfType<JObject>())
            {
                DataReportChart c = DataReportBuilder.ChartOf((string)a["field"], (string)a["kind"], (string)a["colour"]);
                if (c != null) wanted.Add(c);
            }
            foreach (DataReportBreakdown b in Breakdowns)
            {
                DataReportChart c = wanted.FirstOrDefault(w => string.Equals(w.Field, b.Field, StringComparison.OrdinalIgnoreCase) && w.Kind != "line" && w.Kind != "bell");
                if (c == null || !listed.Contains(b.Field ?? "") || copy.Charts.Any(x => string.Equals(x.Field, b.Field, StringComparison.OrdinalIgnoreCase))) continue;
                copy.Charts.Add(new DataReportChart { Field = b.Field, Kind = c.Kind, Colour = c.Colour });
            }
            // then the bell curves (30-Nov-2026): on the list's number columns, in their order
            foreach (DataReportColumn col in Columns.Where(x => x.Kind == "number" || x.Kind == "amount"))
            {
                DataReportChart c = wanted.FirstOrDefault(w => string.Equals(w.Field, col.Field, StringComparison.OrdinalIgnoreCase) && w.Kind == "bell");
                if (c == null || copy.Charts.Any(x => string.Equals(x.Field, col.Field, StringComparison.OrdinalIgnoreCase))) continue;
                copy.Charts.Add(new DataReportChart { Field = col.Field, Kind = "bell", Colour = c.Colour == "many" ? "" : c.Colour });
            }
            // then the lines (21-Nov-2026): on the list's date columns, in their order - always after the count tables' charts
            foreach (DataReportColumn col in Columns.Where(x => x.Kind == "date"))
            {
                DataReportChart c = wanted.FirstOrDefault(w => string.Equals(w.Field, col.Field, StringComparison.OrdinalIgnoreCase) && w.Kind == "line");
                if (c == null || copy.Charts.Any(x => string.Equals(x.Field, col.Field, StringComparison.OrdinalIgnoreCase))) continue;
                copy.Charts.Add(new DataReportChart { Field = col.Field, Kind = "line", Colour = c.Colour == "many" ? "" : c.Colour });
            }
            return copy;
        }

        /// <summary>The plan the AI wrote ({title, listTitle, columns:[{field, caption, kind}], totals:[{label, kind, field}],
        /// breakdowns:[{label, field}]}), checked against the rows: a field the rows don't have is left out (with a warning),
        /// no columns at all = every field of the rows, kinds follow the values, at most 4 totals and 3 breakdowns.</summary>
        public static DataReportPlan From(JObject j, JArray rows, List<string> warnings)
        {
            var plan = new DataReportPlan();
            List<string> fields = DataReportBuilder.FieldsOf(rows);
            string title = Clean((string)j?["title"]);
            if (title.Length > 0) plan.Title = title.Length > 90 ? title.Substring(0, 90) : title;
            string list = Clean((string)j?["listTitle"]);
            if (list.Length > 0) plan.ListTitle = list.Length > 60 ? list.Substring(0, 60) : list;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JObject c in ((j?["columns"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                string f = Find(fields, (string)c["field"]);
                if (f == null) { warnings.Add("column \"" + (string)c["field"] + "\" isn't in the data: left out"); continue; }
                if (!seen.Add(f) || plan.Columns.Count >= MaxColumns) continue;
                string caption = Clean((string)c["caption"]);
                plan.Columns.Add(new DataReportColumn { Field = f, Caption = caption.Length > 0 ? caption : Pretty(f), Kind = KindFor((string)c["kind"], rows, f) });
            }
            if (plan.Columns.Count == 0)
                foreach (string f in fields.Take(MaxColumns))
                    plan.Columns.Add(new DataReportColumn { Field = f, Caption = Pretty(f), Kind = KindFor(null, rows, f) });

            foreach (JObject t in ((j?["totals"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                if (plan.Totals.Count >= MaxTotals) { warnings.Add("only " + MaxTotals + " summary boxes fit: the rest left out"); break; }
                string kind = ((string)t["kind"] ?? "").Trim().ToLowerInvariant();
                string label = Clean((string)t["label"]);
                if (kind == "count")
                {
                    plan.Totals.Add(new DataReportTotal { Kind = "count", Label = label.Length > 0 ? label : "Records" });
                    continue;
                }
                if (kind != "distinct" && kind != "sum") { warnings.Add("total kind \"" + kind + "\" unknown: left out"); continue; }
                string f = Find(fields, (string)t["field"]);
                if (f == null) { warnings.Add("total on \"" + (string)t["field"] + "\" isn't in the data: left out"); continue; }
                if (kind == "sum" && !DataReportBuilder.IsNumeric(rows, f)) { warnings.Add("\"" + f + "\" isn't a number: can't add it up"); continue; }
                plan.Totals.Add(new DataReportTotal { Kind = kind, Field = f, Label = label.Length > 0 ? label : Pretty(f) });
            }

            foreach (JObject b in ((j?["breakdowns"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                if (plan.Breakdowns.Count >= MaxBreakdowns) { warnings.Add("only " + MaxBreakdowns + " breakdowns: the rest left out"); break; }
                string f = Find(fields, (string)b["field"]);
                if (f == null) { warnings.Add("breakdown by \"" + (string)b["field"] + "\" isn't in the data: left out"); continue; }
                string label = Clean((string)b["label"]);
                plan.Breakdowns.Add(new DataReportBreakdown { Field = f, Label = label.Length > 0 ? label : "By " + Pretty(f) });
            }
            return plan;
        }

        /// <summary>The plan as it was drawn, kept with the report's versions (18-Nov-2026): another look draws the report
        /// again from its own rows, exactly as planned (DataReportBuilder.Redraw).</summary>
        public JObject ToJson()
        {
            var j = new JObject
            {
                ["title"] = Title,
                ["listTitle"] = ListTitle,
                ["columns"] = new JArray(Columns.Select(c =>
                {
                    var o = new JObject { ["field"] = c.Field, ["caption"] = c.Caption, ["kind"] = c.Kind };
                    if (c.Total != null) o["total"] = c.Total;
                    return o;
                })),
                ["totals"] = new JArray(Totals.Select(t =>
                {
                    var o = new JObject { ["kind"] = t.Kind, ["field"] = t.Field, ["label"] = t.Label };
                    if (t.Value != null) o["value"] = t.Value;
                    return o;
                })),
                ["breakdowns"] = new JArray(Breakdowns.Select(b => new JObject { ["field"] = b.Field, ["label"] = b.Label }))
            };
            if (Fields.Count > 0) j["fields"] = new JArray(Fields.Select(f => new JObject { ["section"] = f.Section, ["label"] = f.Label, ["field"] = f.Field }));
            // the charts (20-Nov-2026) are kept too, so another look draws them again
            if (Charts.Count > 0) j["charts"] = new JArray(Charts.Select(c => new JObject { ["field"] = c.Field, ["kind"] = c.Kind, ["colour"] = c.Colour ?? "" }));
            return j;
        }

        /// <summary>A plan kept by ToJson, as it was - nothing is worked out again from the rows. Null when it is unusable.</summary>
        public static DataReportPlan Restore(JObject j)
        {
            if (j == null) return null;
            var plan = new DataReportPlan { Title = (string)j["title"] ?? "Report", ListTitle = (string)j["listTitle"] ?? "Details" };
            foreach (JObject c in ((j["columns"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                string f = (string)c["field"], kind = (string)c["kind"];
                if (string.IsNullOrWhiteSpace(f) || (kind != "text" && kind != "number" && kind != "amount" && kind != "date")) return null;
                plan.Columns.Add(new DataReportColumn { Field = f, Caption = (string)c["caption"] ?? Pretty(f), Kind = kind, Total = (string)c["total"] });
            }
            foreach (JObject t in ((j["totals"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                string kind = (string)t["kind"];
                if (kind != "count" && kind != "distinct" && kind != "sum" && kind != "value") return null;
                plan.Totals.Add(new DataReportTotal { Kind = kind, Field = (string)t["field"], Label = (string)t["label"] ?? "", Value = (string)t["value"] });
            }
            foreach (JObject b in ((j["breakdowns"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                plan.Breakdowns.Add(new DataReportBreakdown { Field = (string)b["field"], Label = (string)b["label"] ?? "" });
            }
            foreach (JObject f in ((j["fields"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                string field = (string)f["field"];
                if (string.IsNullOrWhiteSpace(field)) return null;
                plan.Fields.Add(new DataReportField { Section = (string)f["section"] ?? "", Label = (string)f["label"] ?? "", Field = field });
            }
            foreach (JObject c in ((j["charts"] as JArray) ?? new JArray()).OfType<JObject>())
            {
                DataReportChart chart = DataReportBuilder.ChartOf((string)c["field"], (string)c["kind"], (string)c["colour"]);
                if (chart != null && !plan.Charts.Any(x => string.Equals(x.Field, chart.Field, StringComparison.OrdinalIgnoreCase))) plan.Charts.Add(chart);
            }
            return plan.Columns.Count == 0 ? null : plan;
        }

        /// <summary>Whether the report can be drawn again from the rows inside it: those hold only the listed columns, so
        /// every summary box and breakdown must work on one of them.</summary>
        public bool DrawsFromListedColumns()
        {
            var listed = new HashSet<string>(Columns.Select(c => c.Field), StringComparer.OrdinalIgnoreCase);
            return Totals.All(t => t.Kind == "count" || t.Value != null || listed.Contains(t.Field ?? "")) && Breakdowns.All(b => listed.Contains(b.Field ?? "")) &&
                   Fields.All(f => listed.Contains(f.Field ?? "")) && Charts.All(c => listed.Contains(c.Field ?? ""));
        }

        /// <summary>The answer the AI must give for a report from data (strict JSON): the query, the plan, a sentence for the
        /// user, or a refusal.</summary>
        public static JObject Schema()
        {
            Func<string, JObject> str = d => new JObject { ["type"] = "string", ["description"] = d };
            Func<string, JObject> strOrNull = d => new JObject { ["type"] = new JArray("string", "null"), ["description"] = d };
            Func<JObject, string[], JObject> obj = (props, req) => new JObject
            {
                ["type"] = "object", ["additionalProperties"] = false, ["properties"] = props, ["required"] = new JArray(req)
            };
            JObject column = obj(new JObject
            {
                ["field"] = str("the column's name in the query's result"),
                ["caption"] = str("its title on the report, in words a person understands"),
                ["kind"] = new JObject { ["type"] = "string", ["enum"] = new JArray("text", "number", "amount", "date") }
            }, new[] { "field", "caption", "kind" });
            JObject total = obj(new JObject
            {
                ["kind"] = new JObject { ["type"] = "string", ["enum"] = new JArray("count", "distinct", "sum") },
                ["field"] = strOrNull("the column for distinct and sum; null for count"),
                ["label"] = str("the box's caption")
            }, new[] { "kind", "field", "label" });
            JObject breakdown = obj(new JObject
            {
                ["field"] = str("the column to count the records by"),
                ["label"] = str("the table's caption")
            }, new[] { "field", "label" });
            return obj(new JObject
            {
                ["refusal"] = strOrNull("null, or why this report can't be made from these data sources"),
                ["sql"] = str("ONE read-only SELECT on the data sources, or \"\" with a refusal"),
                ["title"] = str("the report's title"),
                ["listTitle"] = str("the caption over the list"),
                ["columns"] = new JObject { ["type"] = "array", ["items"] = column },
                ["totals"] = new JObject { ["type"] = "array", ["items"] = total },
                ["breakdowns"] = new JObject { ["type"] = "array", ["items"] = breakdown },
                ["about"] = str("one short plain sentence for the user: what the report lists, and any filter applied")
            }, new[] { "refusal", "sql", "title", "listTitle", "columns", "totals", "breakdowns", "about" });
        }

        static string Find(List<string> fields, string name)
        {
            name = (name ?? "").Trim();
            return fields.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
        }

        static string KindFor(string asked, JArray rows, string field)
        {
            string a = (asked ?? "").Trim().ToLowerInvariant();
            bool numeric = DataReportBuilder.IsNumeric(rows, field), date = !numeric && DataReportBuilder.IsDate(rows, field);
            if (numeric) return a == "amount" || (a != "number" && DataReportBuilder.HasFractions(rows, field)) ? "amount" : "number";
            return date ? "date" : "text";
        }

        internal static string Clean(string s)
        {
            return Regex.Replace(s ?? "", @"[\r\n\t]+", " ").Trim();
        }

        /// <summary>A field name as a title: EMPE_ID -> "Empe Id", hireDate -> "Hire Date".</summary>
        internal static string Pretty(string field)
        {
            string s = Regex.Replace(field ?? "", "([a-z])([A-Z])", "$1 $2").Replace('_', ' ').Trim();
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());
        }
    }

    public static class DataReportBuilder
    {
        /// <summary>The most rows a report takes: more are left out, and the report says so.</summary>
        public const int MaxRows = 5000;
        const float Margin = 40f;                       // 0.4 in all round (report units: 1/100 in)
        const float PortraitWidth = 827f - 2 * Margin, LandscapeWidth = 1169f - 2 * Margin;
        const int MaxGroups = 20;                       // a breakdown table shows the biggest 19 + "Others"

        /// <summary>The report for the rows and the plan, in the house style. cut: the query had more rows than these (it was
        /// stopped at MaxRows) - the report says so.</summary>
        public static XtraReport Build(JArray rows, DataReportPlan plan, ReportStyle style, string generatedBy, DateTime when, bool cut)
        {
            style = style ?? new ReportStyle();
            var look = new Look(style);
            int count = rows.Count;
            var r = new XtraReport { ReportUnit = ReportUnit.HundredthsOfAnInch, Name = "AiDataReport", DisplayName = plan.Title };
            SetEnum(r, "PaperKind", "A4");
            SetMargins(r, (int)Margin, (int)Margin, (int)Margin, (int)Margin);

            // the columns: as wide as their data needs, the page turned when they don't fit standing up
            // past 20 columns (20-Nov-2026: the lightbulb's 21-column leave report) the text a notch smaller and the cells' inner
            // margins halved, so nearly every word and number keeps to one line
            float size = plan.IsDetailsPage ? 8.5f : plan.Columns.Count > 20 ? 5.5f : plan.Columns.Count > 14 ? 6.5f : plan.Columns.Count > 10 ? 7f : 8f;
            int pad = plan.Columns.Count > 20 ? 3 : 6;
            float[] need = new float[plan.Columns.Count], ideal = new float[plan.Columns.Count], hard = new float[plan.Columns.Count];
            for (int i = 0; i < plan.Columns.Count; i++) Need(rows, plan.Columns[i], look.Font, size, 2 * pad, out need[i], out ideal[i], out hard[i]);
            float usable = PortraitWidth;
            // (a details page always stands up)
            if (!plan.IsDetailsPage && (need.Sum() > PortraitWidth * 1.05f || plan.Columns.Count > 8)) { r.Landscape = true; usable = LandscapeWidth; }
            float[] widths = Fit(need, ideal, hard, usable);
            SetFont(r, look.Font, size, false);

            var top = new TopMarginBand { HeightF = Margin };
            var bottom = new BottomMarginBand { HeightF = Margin };
            var header = new ReportHeaderBand { HeightF = 0 };
            var detail = new DetailBand { HeightF = 0 };
            var pageFooter = new PageFooterBand { HeightF = 30 };
            var footer = new ReportFooterBand { HeightF = 0 };
            r.Bands.AddRange(new Band[] { top, header, detail, pageFooter, footer, bottom });

            // the header: title (and logo), a line or the band, the summary boxes, the list's caption
            float y = 0;
            float logoW = 0;
            if (style.Logo != null && style.Logo.Length > 0)
            {
                var pb = new XRPictureBox { Name = "aiLogo", Sizing = ImageSizeMode.ZoomImage, SizeF = new SizeF(140, 40), LocationF = new PointF(usable - 140, 0) };
                if (SetImage(pb, style.Logo)) { header.Controls.Add(pb); logoW = 150; }
            }
            if (look.Banded)
            {
                XRLabel band = Label("aiTitle", plan.Title, 0, 0, usable, 44, look.Font, 16f, true, look.OnMain);
                band.BackColor = look.Main;
                band.Padding = new PaddingInfo(14, 14, 0, 0, 100f);
                header.Controls.Add(band);
                y = 50;
            }
            else
            {
                header.Controls.Add(Label("aiTitle", plan.Title, 0, 0, usable - logoW, 30, look.Font, 16f, true, look.Main));
                y = 32;
            }
            if (!plan.IsDetailsPage)        // a details page is one record: no count under its title
            {
                XRLabel sub = Label("aiSubtitle", count.ToString("N0") + (count == 1 ? " record" : " records") +
                                    (cut ? " (only the first " + count.ToString("N0") + ": there are more)" : ""),
                                    0, y, usable - logoW, 16, look.Font, 7.5f, false, Grey);
                header.Controls.Add(sub);
                y += 20;
            }
            else y += 6;
            if (!look.Banded)
            {
                header.Controls.Add(new XRLine { Name = "aiTitleLine", LocationF = new PointF(0, y), SizeF = new SizeF(usable, 4), ForeColor = look.Main, LineWidth = 1 });
                y += 12;
            }
            if (plan.Totals.Count > 0)
            {
                header.Controls.Add(look.Caption("aiSummaryCaption", "Summary", 0, y, usable));
                y += 28;
                float gap = 12, w = Math.Min(220f, (usable - gap * (plan.Totals.Count - 1)) / plan.Totals.Count);
                for (int i = 0; i < plan.Totals.Count; i++)
                    SummaryBox(header, "aiBox" + i, plan.Totals[i].Label, TotalText(rows, plan.Totals[i], plan), i * (w + gap), y, w, look);
                y += 64;
            }
            if (plan.IsDetailsPage)
            {
                header.HeightF = y;
                DetailsPage(r, rows, plan, look, usable, size);
            }
            else
            {
                // the list's caption prints with the list (26-Nov-2026, the user's leave report: page 1 full of summary and charts
                // left the caption alone at its foot, the list starting on page 2): in the list's own first band, kept on the page
                // of its column titles and first rows
                header.HeightF = y;
                ListBand(r, rows, plan, look, usable, widths, size, pad, cut, look.Caption("aiListCaption", plan.ListTitle, 0, 0, usable), 28);
            }

            // the breakdowns at the end: two side by side, biggest group first, blanks named
            if (plan.Breakdowns.Count > 0)
            {
                float bw = Math.Min(360f, (usable - 24) / 2), by = 16, rowTop = 16, rowH = 0;
                for (int i = 0; i < plan.Breakdowns.Count; i++)
                {
                    float bx = (i % 2) * (bw + 24);
                    if (i % 2 == 0 && i > 0) { rowTop += rowH + 16; rowH = 0; }
                    by = rowTop;
                    float h = Breakdown(footer, "aiBreakdown" + i, plan.Breakdowns[i], rows, plan, bx, by, bw, size, look);
                    rowH = Math.Max(rowH, h);
                }
                footer.HeightF = rowTop + rowH + 8;
                footer.KeepTogether = true;
            }

            // the page footer: a hairline, who made it and when, page x of y
            pageFooter.Controls.Add(new XRLine { Name = "aiFooterLine", LocationF = new PointF(0, 4), SizeF = new SizeF(usable, 2), ForeColor = Lines, LineWidth = 1 });
            pageFooter.Controls.Add(Label("aiGenerated", "Generated by " + (string.IsNullOrWhiteSpace(generatedBy) ? "AI Pal" : generatedBy) + " on " +
                                          when.ToString("dd-MMM-yyyy hh:mm tt", CultureInfo.InvariantCulture), 0, 10, usable - 220, 16, look.Font, 7f, false, Grey));
            var pageInfo = new XRPageInfo { Name = "aiPageInfo", PageInfo = PageInfo.NumberOfTotal, TextFormatString = "Page {0} of {1}", LocationF = new PointF(usable - 200, 10),
                                            SizeF = new SizeF(200, 16), TextAlignment = TextAlignment.MiddleRight, ForeColor = Grey, Padding = new PaddingInfo(0, 0, 0, 0, 100f) };
            SetFont(pageInfo, look.Font, 7f, false);
            pageFooter.Controls.Add(pageInfo);

            // the charts under the summary (20-Nov-2026): where the list's caption was, the list moving down
            if (plan.Charts.Count > 0 && !plan.IsDetailsPage) AddCharts(r, rows, plan, look.Main);
            return r;
        }

        // The list: the column titles on every page, a row per record, the record count at the end.
        static void ListBand(XtraReport r, JArray rows, DataReportPlan plan, Look look, float usable, float[] widths, float size, int pad, bool cut,
                             XRLabel caption, float captionH)
        {
            int count = rows.Count;
            var list = new DetailReportBand { Name = "aiList" };
            // the caption once, before the column titles, on the page of the first rows (GroupUnion: the band stays with the first
            // detail row - when they don't fit under it, it goes to the next page with them)
            var listCaption = new GroupHeaderBand { Name = "aiListCaptionBand", Level = 1, GroupUnion = GroupUnion.WithFirstDetail, HeightF = captionH };
            listCaption.Controls.Add(caption);
            var listHead = new GroupHeaderBand { Name = "aiListHeader", Level = 0, RepeatEveryPage = true, GroupUnion = GroupUnion.WithFirstDetail };
            var listRow = new DetailBand { Name = "aiListRow" };
            var listEnd = new ReportFooterBand { Name = "aiListEnd" };
            list.Bands.AddRange(new Band[] { listCaption, listHead, listRow, listEnd });
            r.Bands.Add(list);
            object data = JsonData(rows, plan);
            r.ComponentStorage.Add((System.ComponentModel.IComponent)data);
            list.DataSource = data;

            float titleH = plan.Columns.Any(c => Measure(c.Caption, look.Font, size, true) > widths[plan.Columns.IndexOf(c)] - 14) ? 34 : 24;
            XRTable titles = Table("aiTitles", widths, titleH);
            XRTable values = Table("aiValues", widths, 20);
            for (int i = 0; i < plan.Columns.Count; i++)
            {
                DataReportColumn c = plan.Columns[i];
                bool right = c.Kind == "number" || c.Kind == "amount";
                XRTableCell tc = titles.Rows[0].Cells[i];
                tc.Text = c.Caption;
                tc.WordWrap = true;
                tc.Padding = new PaddingInfo(pad, pad, 3, 3, 100f);
                tc.TextAlignment = right ? TextAlignment.MiddleRight : TextAlignment.MiddleLeft;
                look.TitleCell(tc);
                SetFont(tc, look.Font, size, true);
                XRTableCell vc = values.Rows[0].Cells[i];
                vc.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[" + c.Field.Replace("]", "]]") + "]"));
                if (c.Kind == "number") vc.TextFormatString = "{0:#,##0}";
                if (c.Kind == "amount") vc.TextFormatString = "{0:#,##0.00}";
                vc.ForeColor = Ink;
                vc.WordWrap = true;
                vc.CanGrow = true;
                vc.Padding = new PaddingInfo(pad, pad, 3, 3, 100f);
                vc.TextAlignment = right ? TextAlignment.TopRight : TextAlignment.TopLeft;
                look.ValueCell(vc);
                SetFont(vc, look.Font, size, false);
            }
            if (look.Stripes != null)
            {
                var stripe = new XRControlStyle { Name = "aiStripe", BackColor = look.Stripes.Value };
                r.StyleSheet.Add(stripe);
                values.Rows[0].EvenStyleName = "aiStripe";
            }
            if (look.TitleLine)
                listHead.Controls.Add(new XRLine { Name = "aiTitlesLine", LocationF = new PointF(0, titleH), SizeF = new SizeF(usable, 2), ForeColor = look.Main, LineWidth = 1 });
            listHead.Controls.Add(titles);
            listHead.HeightF = titleH + (look.TitleLine ? 2 : 0);
            listRow.Controls.Add(values);
            listRow.HeightF = 20;

            float ly = 6;
            if (cut)
            {
                XRLabel note = Label("aiCutNote", "Only the first " + count.ToString("N0") + " records are listed: there are more.", 0, ly, usable, 16, look.Font, 7f, false, Grey);
                SetFont(note, look.Font, 7f, false, true);
                listEnd.Controls.Add(note);
                ly += 20;
            }
            // The column totals (20-Nov-2026: the lightbulb's leave report sums 11 columns - too many for boxes): a Total row
            // under the list, each total under its own column; the columns before the first total hold the word "Total".
            int first = plan.Columns.FindIndex(c => !string.IsNullOrEmpty(c.Total));
            if (first >= 0)
            {
                var cellWidths = new List<float>();
                if (first > 0) cellWidths.Add(widths.Take(first).Sum());
                cellWidths.AddRange(widths.Skip(first));
                XRTable sums = Table("aiColumnTotals", cellWidths.ToArray(), 22);
                int k = 0;
                if (first > 0)
                {
                    sums.Rows[0].Cells[0].Text = "Total";
                    sums.Rows[0].Cells[0].TextAlignment = TextAlignment.MiddleLeft;
                    k = 1;
                }
                for (int i = first; i < plan.Columns.Count; i++, k++)
                {
                    XRTableCell sc = sums.Rows[0].Cells[k];
                    sc.Text = plan.Columns[i].Total ?? "";
                    sc.TextAlignment = TextAlignment.MiddleRight;
                }
                foreach (XRTableCell c in sums.Rows[0].Cells)
                {
                    c.Padding = new PaddingInfo(pad, pad, 3, 3, 100f);
                    c.WordWrap = true;
                    c.CanGrow = true;
                    look.TotalCell(c);
                    SetFont(c, look.Font, size, true);
                }
                sums.LocationF = new PointF(0, ly);
                listEnd.Controls.Add(sums);
                ly += 22 + 4;
            }
            XRTable totalRow = Table("aiRecordCount", new[] { usable - 160, 160f }, 22);
            totalRow.Rows[0].Cells[0].Text = "Total records";
            totalRow.Rows[0].Cells[1].Text = count.ToString("N0");
            totalRow.Rows[0].Cells[1].TextAlignment = TextAlignment.MiddleRight;
            totalRow.Rows[0].Cells[0].TextAlignment = TextAlignment.MiddleLeft;
            foreach (XRTableCell c in totalRow.Rows[0].Cells)
            {
                c.Padding = new PaddingInfo(6, 6, 3, 3, 100f);
                look.TotalCell(c);
                SetFont(c, look.Font, size, true);
            }
            totalRow.LocationF = new PointF(0, ly);
            listEnd.Controls.Add(totalRow);
            listEnd.HeightF = ly + 22 + 4;
        }

        // A details page (19-Nov-2026: the Adhoc Query lightbulb's one-record "form"): the record's values by section - the
        // section's caption in the look's style, then a row per value, its label in grey and lined or striped like the look's
        // lists. The values are bound to the record kept inside the file (JsonData), so the page shows the real values and
        // draws again in another look.
        static void DetailsPage(XtraReport r, JArray rows, DataReportPlan plan, Look look, float usable, float size)
        {
            var form = new DetailReportBand { Name = "aiForm" };
            var record = new DetailBand { Name = "aiFormRecord" };
            form.Bands.Add(record);
            r.Bands.Add(form);
            object data = JsonData(rows, plan);
            r.ComponentStorage.Add((System.ComponentModel.IComponent)data);
            form.DataSource = data;

            const float rowH = 20;
            float labelW = Math.Max(150f, Math.Min(280f, plan.Fields.Max(f => Measure(f.Label, look.Font, size, true)) + 24));
            float y = 0;
            int s = 0;
            foreach (string section in plan.Fields.Select(f => f.Section ?? "").Distinct().ToList())
            {
                List<DataReportField> fields = plan.Fields.Where(f => (f.Section ?? "") == section).ToList();
                if (section.Length > 0)
                {
                    record.Controls.Add(look.Caption("aiFormCaption" + s, section, 0, y, usable));
                    y += 28;
                }
                var t = new XRTable { Name = "aiFormFields" + s, LocationF = new PointF(0, y), Borders = BorderSide.None };
                t.BeginInit();
                for (int i = 0; i < fields.Count; i++)
                {
                    DataReportColumn col = plan.Columns.FirstOrDefault(c => string.Equals(c.Field, fields[i].Field, StringComparison.OrdinalIgnoreCase));
                    var row = new XRTableRow { HeightF = rowH };
                    var label = new XRTableCell { Text = fields[i].Label, WidthF = labelW, ForeColor = Grey, WordWrap = true, Padding = new PaddingInfo(6, 6, 3, 3, 100f),
                                                  TextAlignment = TextAlignment.TopLeft };
                    var value = new XRTableCell { WidthF = usable - labelW, ForeColor = Ink, WordWrap = true, CanGrow = true, Padding = new PaddingInfo(6, 6, 3, 3, 100f),
                                                  TextAlignment = TextAlignment.TopLeft };
                    value.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[" + fields[i].Field.Replace("]", "]]") + "]"));
                    if (col != null && col.Kind == "number") value.TextFormatString = "{0:#,##0}";
                    if (col != null && col.Kind == "amount") value.TextFormatString = "{0:#,##0.00}";
                    look.ValueCell(label);
                    look.ValueCell(value);
                    if (look.Stripes != null && i % 2 == 1)
                    {
                        label.BackColor = look.Stripes.Value;
                        value.BackColor = look.Stripes.Value;
                    }
                    SetFont(label, look.Font, size, true);
                    SetFont(value, look.Font, size, false);
                    row.Cells.Add(label);
                    row.Cells.Add(value);
                    t.Rows.Add(row);
                }
                t.SizeF = new SizeF(usable, rowH * fields.Count);
                t.EndInit();
                record.Controls.Add(t);
                y += rowH * fields.Count + 16;
                s++;
            }
            record.HeightF = y;
        }

        // ---------------------------------------------------------------------------------------------------- the house look
        static readonly Color Ink = ColorTranslator.FromHtml("#1F2937"), Grey = ColorTranslator.FromHtml("#6B7280"), Lines = ColorTranslator.FromHtml("#D5DBE5");

        /// <summary>The look's recipe (ReportLooks: Classic, Minimal, Banded, Soft) as fixed choices for a report the program
        /// draws itself. Every colour comes from the main colour; only greys, white and near-black are fixed.</summary>
        sealed class Look
        {
            public readonly string Key, Font;
            public readonly Color Main, Dark, Pale, OnMain;
            public readonly Color? Stripes;
            public readonly bool Banded, TitleLine;

            public Look(ReportStyle style)
            {
                string main = style.MainColour ?? "#1F4A9A";
                Key = ReportLooks.Normalise(style.Look) ?? ReportLooks.Default;
                Font = string.IsNullOrWhiteSpace(style.Font) ? "Tahoma" : style.Font;
                Main = ColorTranslator.FromHtml(main);
                Dark = ColorTranslator.FromHtml(ReportLooks.Shade(main));
                Pale = ColorTranslator.FromHtml(Key == "soft" ? ReportLooks.Tint(main, 0.925, 0.45) : ReportLooks.Tint(main, 0.94, 0.55));
                OnMain = ColorTranslator.FromHtml(ReportLooks.TextOn(main));
                Banded = Key == "banded";
                TitleLine = Key == "minimal";
                if (Key == "banded") Stripes = ColorTranslator.FromHtml(ReportLooks.Tint(main, 0.97, 0.40));
                if (Key == "soft") Stripes = ColorTranslator.FromHtml(ReportLooks.Tint(main, 0.975, 0.35));
            }

            /// <summary>A section caption: bold in the main colour, on a pale tint of it (no fill in Minimal).</summary>
            public XRLabel Caption(string name, string text, float x, float y, float w)
            {
                XRLabel l = Label(name, text, x, y, w, 22, Font, 9f, true, Main);
                if (Key != "minimal") l.BackColor = Pale;
                l.Padding = new PaddingInfo(Key == "minimal" ? 0 : 8, 8, 0, 0, 100f);
                return l;
            }

            public void TitleCell(XRTableCell c)
            {
                c.Borders = BorderSide.None;
                if (Key == "minimal") { c.ForeColor = Ink; c.BackColor = Color.Transparent; }
                else if (Key == "soft") { c.ForeColor = Main; c.BackColor = Pale; }
                else { c.ForeColor = Color.White; c.BackColor = Dark; }
            }

            public void ValueCell(XRTableCell c)
            {
                if (Stripes != null || Key == "minimal") { c.Borders = BorderSide.None; return; }
                c.Borders = BorderSide.Bottom;
                c.BorderColor = Lines;
                c.BorderWidth = 1;
            }

            public void TotalCell(XRTableCell c)
            {
                c.ForeColor = Ink;
                c.Borders = BorderSide.None;
                if (Key == "minimal") { c.BackColor = Color.Transparent; c.Borders = BorderSide.Top; c.BorderColor = Ink; c.BorderWidth = 1; }
                else if (Key == "banded") { c.BackColor = Main; c.ForeColor = OnMain; }
                else if (Key == "soft") { c.BackColor = ColorTranslator.FromHtml(ReportLooks.Tint(ColorTranslator.ToHtml(Main), 0.95, 0.45)); c.ForeColor = Main; }
                else c.BackColor = Pale;
            }
        }

        // a summary box, drawn like the agent's summary boxes (ReportDesigner.SummaryBoxes)
        static void SummaryBox(Band b, string name, string caption, string value, float x, float y, float w, Look look)
        {
            float h = 56, inset = 12;
            string main = ColorTranslator.ToHtml(look.Main);
            XRLabel cap = Label(name + "Caption", (caption ?? "").ToUpperInvariant(), x + inset, y + 7, w - 2 * inset, 16, look.Font, 7.5f, true, Grey);
            // a long value (a name, a big amount) gets smaller until it fits the box, and past that goes on two small lines,
            // rather than being cut off (19-Nov-2026)
            float size = 15f, room = w - 2 * inset - 4;
            while (size > 11f && Measure(value, look.Font, size, true) > room) size -= 1f;
            bool twoLines = Measure(value, look.Font, size, true) > room;
            if (twoLines) size = 8.5f;
            XRLabel val = Label(name + "Value", value, x + inset, y + (twoLines ? 22 : 24), w - 2 * inset, twoLines ? 30 : 26, look.Font, size, true, look.Main);
            if (twoLines)
            {
                val.WordWrap = true;
                val.TextAlignment = TextAlignment.TopLeft;
            }
            var box = new XRShape { Name = name, Shape = new ShapeRectangle { Fillet = 14 }, FillColor = ColorTranslator.FromHtml(ReportLooks.Tint(main, 0.975, 0.35)),
                                    ForeColor = ColorTranslator.FromHtml(ReportLooks.Tint(main, 0.86, 0.35)), LineWidth = 1, LocationF = new PointF(x, y), SizeF = new SizeF(w, h) };
            b.Controls.Add(cap);
            b.Controls.Add(val);
            b.Controls.Add(box);            // the last of a band is drawn first: behind its texts
        }

        // a breakdown table: caption, title row, a row per group, the total; returns its height
        static float Breakdown(Band b, string name, DataReportBreakdown bd, JArray rows, DataReportPlan plan, float x, float y, float w, float size, Look look)
        {
            List<KeyValuePair<string, int>> groups = Groups(rows, bd.Field);
            b.Controls.Add(look.Caption(name + "Caption", bd.Label, x, y, w));
            DataReportColumn col = plan.Columns.FirstOrDefault(c => string.Equals(c.Field, bd.Field, StringComparison.OrdinalIgnoreCase));
            string what = col != null ? col.Caption : DataReportPlan.Pretty(bd.Field);
            float[] cw = { w - 170, 90, 80 };
            float rowH = 18, headH = 22, total = 0;
            var t = new XRTable { Name = name, LocationF = new PointF(x, y + 26), Borders = BorderSide.None };
            t.BeginInit();
            var hr = new XRTableRow { HeightF = headH };
            string[] heads = { what, "Records", "Share" };
            for (int i = 0; i < 3; i++)
            {
                var c = new XRTableCell { Text = heads[i], WidthF = cw[i], Padding = new PaddingInfo(6, 6, 2, 2, 100f), TextAlignment = i == 0 ? TextAlignment.MiddleLeft : TextAlignment.MiddleRight };
                look.TitleCell(c);
                SetFont(c, look.Font, size, true);
                hr.Cells.Add(c);
            }
            t.Rows.Add(hr);
            total += headH;
            int all = Math.Max(1, rows.Count);
            foreach (KeyValuePair<string, int> g in groups)
            {
                var row = new XRTableRow { HeightF = rowH };
                double pct = 100.0 * g.Value / all;
                string[] vals = { g.Key, g.Value.ToString("N0"), pct < 0.05 ? "<0.1%" : pct.ToString("0.0", CultureInfo.InvariantCulture) + "%" };
                bool blank = g.Key == Blank;
                for (int i = 0; i < 3; i++)
                {
                    var c = new XRTableCell { Text = vals[i], WidthF = cw[i], ForeColor = blank && i == 0 ? Grey : Ink, Padding = new PaddingInfo(6, 6, 2, 2, 100f),
                                              TextAlignment = i == 0 ? TextAlignment.MiddleLeft : TextAlignment.MiddleRight };
                    look.ValueCell(c);
                    SetFont(c, look.Font, size, false, blank && i == 0);
                    row.Cells.Add(c);
                }
                t.Rows.Add(row);
                total += rowH;
            }
            var tr = new XRTableRow { HeightF = headH };
            string[] tv = { "Total", rows.Count.ToString("N0"), "100.0%" };
            for (int i = 0; i < 3; i++)
            {
                var c = new XRTableCell { Text = tv[i], WidthF = cw[i], Padding = new PaddingInfo(6, 6, 2, 2, 100f), TextAlignment = i == 0 ? TextAlignment.MiddleLeft : TextAlignment.MiddleRight };
                look.TotalCell(c);
                SetFont(c, look.Font, size, true);
                tr.Cells.Add(c);
            }
            t.Rows.Add(tr);
            total += headH;
            t.SizeF = new SizeF(cw.Sum(), total);
            t.EndInit();
            b.Controls.Add(t);
            return 26 + total;
        }

        // ---------------------------------------------------------------------------------------------------- the charts
        // The Charts section (20-Nov-2026, the boss's request; the user picked the design from pictures of real charts): on page 1
        // where the list's caption was - a caption like the summary's, the charts 2.4 in tall, two side by side; one alone: bars
        // the whole width, a pie half the width in the middle; a third on a row of its own. The program counts the values from
        // the report's own rows: bars show up to 9 values (else the biggest 8 and Others), a pie up to 6 (else the biggest 5 and
        // Others); blanks are "(Blank)", and they and Others are grey. The marks take the chart's colour, the titles the report's
        // main colour. Each chart is an XRChart with its points written in (no data binding), so the file shows the same
        // wherever it is opened.
        public const float ChartHeight = 240f, ChartGap = 24f;
        const float ChartCaptionGap = 6f, ChartAfter = 14f;
        public const int BarsShown = 8, PieShown = 5;
        static readonly Color ChartGrey = ColorTranslator.FromHtml("#A3A9B3"), ChartRule = ColorTranslator.FromHtml("#E5E7EB");
        // the colours after the main colour, each at least 3:1 on white: key, colour, name
        static readonly string[,] ChartPresets = { { "blue", "#2A78D6", "Blue" }, { "orange", "#EB6834", "Orange" }, { "green", "#008300", "Green" }, { "violet", "#6250D6", "Violet" } };
        // "many colours" (pies): one per slice in this order
        static readonly string[] ChartMany = { "#2A78D6", "#EB6834", "#1BAF7A", "#EDA100", "#E87BA4", "#008300" };
        // a pie in one colour: its slices in tints of it, biggest darkest
        static readonly double[] ChartShades = { 1.0, 0.72, 0.5, 0.34, 0.22, 0.14 };

        /// <summary>The colour choices for a chart of the kind, the main colour first: [{ key ("" = the main colour), name, hex }]
        /// (hex "" = the main colour; "many" has none).</summary>
        public static JArray ChartColourChoices(string kind)
        {
            var list = new JArray { new JObject { ["key"] = "", ["name"] = "The agent's colour", ["hex"] = "" } };
            for (int i = 0; i < ChartPresets.GetLength(0); i++)
                list.Add(new JObject { ["key"] = ChartPresets[i, 0], ["name"] = ChartPresets[i, 2], ["hex"] = ChartPresets[i, 1] });
            if (kind == "pie") list.Add(new JObject { ["key"] = "many", ["name"] = "Many colours, one per slice", ["hex"] = "", ["many"] = new JArray(ChartMany) });
            return list;
        }

        static string ChartHex(string key)
        {
            for (int i = 0; i < ChartPresets.GetLength(0); i++)
                if (ChartPresets[i, 0] == key) return ChartPresets[i, 1];
            return null;
        }

        /// <summary>A chart as asked for, checked: null when the field is empty or the kind is neither bars nor pie; a colour
        /// that isn't one of the choices becomes the main colour ("many" is for pies only).</summary>
        public static DataReportChart ChartOf(string field, string kind, string colour)
        {
            field = (field ?? "").Trim();
            kind = (kind ?? "").Trim().ToLowerInvariant();
            colour = (colour ?? "").Trim().ToLowerInvariant();
            if (field.Length == 0 || !IsChartKind(kind)) return null;
            if (colour != "" && ChartHex(colour) == null && !(colour == "many" && kind == "pie")) colour = "";
            return new DataReportChart { Field = field, Kind = kind, Colour = colour };
        }

        /// <summary>The kinds of chart (21-Nov-2026: "across" = bars lying across, "line" = records per month of a date column,
        /// the user's wishes after round 2; 30-Nov-2026: "bell" = how a number column's values spread): bars, across and pie
        /// are a count table's; a line is a date column's; a bell curve a number column's.</summary>
        public static bool IsChartKind(string kind)
        {
            return kind == "bars" || kind == "across" || kind == "pie" || kind == "line" || kind == "bell";
        }

        /// <summary>How many records have each value of the field, biggest first (blanks as "(Blank)"), as a chart of the kind
        /// shows them: bars (up or across) up to 9 values, else the biggest 8 and the rest as one "Others"; a pie up to 6, else
        /// the biggest 5 and Others; a line, the records of each month (LineData). all: how many different values (a line's
        /// points) there are.</summary>
        public static List<KeyValuePair<string, int>> ChartData(JArray rows, string field, string kind, out int all)
        {
            if (kind == "line")
            {
                string unit;
                List<KeyValuePair<string, int>> line = LineData(rows, field, out unit);
                all = line.Count;
                return line;
            }
            List<KeyValuePair<string, int>> counts = rows.OfType<JObject>()
                .Select(o => Text(o[field]))
                .Select(v => v.Length == 0 ? Blank : v)
                .GroupBy(v => v)
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Count()))
                .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            all = counts.Count;
            int shown = kind == "pie" ? PieShown : BarsShown;
            if (counts.Count <= shown + 1) return counts;
            var top = counts.Take(shown).ToList();
            string others = OthersName(counts);
            top.Add(new KeyValuePair<string, int>(others, counts.Skip(shown).Sum(kv => kv.Value)));
            return top;
        }

        /// <summary>
        /// A line's points: how many records fall in each month of a date column, oldest first, with the months that have none
        /// in between (0) - by year when the dates span more than 3 years. Dates before 1950 or after 2090 count as blank (the
        /// placeholders some screens use, e.g. 01-Jan-2099). unit: "month" or "year"; empty when the column has no dates.
        /// </summary>
        public static List<KeyValuePair<string, int>> LineData(JArray rows, string field, out string unit)
        {
            unit = null;
            List<DateTime> dates = (rows ?? new JArray()).OfType<JObject>().Select(o => AsDate(o[field])).Where(d => d.HasValue).Select(d => d.Value).ToList();
            var points = new List<KeyValuePair<string, int>>();
            if (dates.Count == 0) return points;
            DateTime min = dates.Min(), max = dates.Max();
            int months = (max.Year - min.Year) * 12 + max.Month - min.Month + 1;
            if (months > 36)
            {
                unit = "year";
                Dictionary<int, int> byYear = dates.GroupBy(d => d.Year).ToDictionary(g => g.Key, g => g.Count());
                for (int y = min.Year; y <= max.Year; y++)
                {
                    int n;
                    points.Add(new KeyValuePair<string, int>(y.ToString(CultureInfo.InvariantCulture), byYear.TryGetValue(y, out n) ? n : 0));
                }
                return points;
            }
            unit = "month";
            Dictionary<int, int> byMonth = dates.GroupBy(d => d.Year * 12 + d.Month - 1).ToDictionary(g => g.Key, g => g.Count());
            for (int m = min.Year * 12 + min.Month - 1; m <= max.Year * 12 + max.Month - 1; m++)
            {
                int n;
                var first = new DateTime(m / 12, m % 12 + 1, 1);
                points.Add(new KeyValuePair<string, int>(first.ToString("MMM yyyy", CultureInfo.InvariantCulture), byMonth.TryGetValue(m, out n) ? n : 0));
            }
            return points;
        }

        static readonly string[] DateFormats =
            { "dd-MMM-yyyy", "d-MMM-yyyy", "dd MMM yyyy", "d MMM yyyy", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss",
              "yyyy-MM-dd HH:mm:ss.fff", "dd/MM/yyyy", "d/M/yyyy", "yyyyMMdd" };

        // a value as a date: as the rows give it (a date, or the text the report prints), within 1950-2090; else null
        static DateTime? AsDate(JToken v)
        {
            if (v == null || v.Type == JTokenType.Null) return null;
            DateTime d;
            if (v.Type == JTokenType.Date) d = (DateTime)v;
            else
            {
                string s = v.Type == JTokenType.String ? ((string)v ?? "").Trim() : "";
                if (s.Length == 0) return null;
                if (!DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) &&
                    !(Regex.IsMatch(s, @"^\d{4}-\d{2}-\d{2}") && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)))
                    return null;
            }
            return d.Year >= 1950 && d.Year <= 2090 ? d : (DateTime?)null;
        }

        /// <summary>The date columns a line can be drawn of: the list's date columns whose dates fall in at least 2 months
        /// (field, caption, points, unit); a details page has none.</summary>
        public static List<Tuple<string, string, int, string>> LineColumns(DataReportPlan plan, JArray rows)
        {
            var list = new List<Tuple<string, string, int, string>>();
            if (plan == null || plan.IsDetailsPage || rows == null) return list;
            foreach (DataReportColumn c in plan.Columns.Where(c => c.Kind == "date"))
            {
                string unit;
                List<KeyValuePair<string, int>> points = LineData(rows, c.Field, out unit);
                if (points.Count >= 2) list.Add(Tuple.Create(c.Field, c.Caption, points.Count, unit));
            }
            return list;
        }

        /// <summary>Why a report can't have a line (the picker's greyed card): no date column, or its dates all in one month.</summary>
        public static string NoLineNote(DataReportPlan plan)
        {
            return plan != null && plan.Columns.Any(c => c.Kind == "date") ? "Its dates are all in one month, so a line has nothing to show."
                                                                             : "Needs a date in the report, e.g. Date Joined.";
        }

        // ---- a bell curve (30-Nov-2026, the user's wish: "a bell curve for the graph" - how a number column's values spread)
        const int BellRangesLeast = 8, BellRangesMost = 12, BellRangesBest = 10, BellCurvePoints = 80;
        // the bars: a light shade of the chart's colour, so the curve in the full colour reads over them
        const double BellBarShade = 0.55;
        static readonly decimal[] RoundSteps = { 1m, 2m, 2.5m, 5m };

        /// <summary>A bell curve's numbers for a column (see BellNumbers); null when fewer than 3 records have a number, or
        /// they all have the same one (no spread to show).</summary>
        public static BellNumbers BellData(JArray rows, string field)
        {
            var values = new List<decimal>();
            foreach (JObject o in (rows ?? new JArray()).OfType<JObject>())
            {
                decimal d;
                if (TryNumber(o[field], out d)) values.Add(d);
            }
            if (values.Count < 3) return null;
            decimal min = values.Min(), max = values.Max();
            if (min == max) return null;
            bool whole = values.All(v => v == decimal.Truncate(v));
            decimal start;
            int ranges;
            decimal width = RangeWidth(min, max, whole, out start, out ranges);
            var counts = new int[ranges];
            foreach (decimal v in values) counts[Math.Max(0, Math.Min(ranges - 1, (int)decimal.Floor((v - start) / width)))]++;
            double mean = values.Average(v => (double)v);
            double spread = Math.Sqrt(values.Sum(v => ((double)v - mean) * ((double)v - mean)) / (values.Count - 1));
            return new BellNumbers
            {
                Start = (double)start, Width = (double)width, Counts = counts, Records = values.Count, Mean = mean, Spread = spread, Whole = whole,
                Decimals = DecimalsOf(width)
            };
        }

        // The ranges' width: a round number - 1, 2, 2.5 or 5 times a power of ten, whole for whole values - that cuts the values
        // into 8 to 12 ranges, as near 10 as it can (fewer when whole values span fewer); start: where the first range starts.
        static decimal RangeWidth(decimal min, decimal max, bool whole, out decimal start, out int ranges)
        {
            decimal best = 0, bestStart = min;
            int bestRanges = 0;
            double bestScore = double.MaxValue;
            int top = (int)Math.Floor(Math.Log10((double)(max - min)));
            for (int k = Math.Max(-20, top - 2); k <= Math.Min(20, top + 1); k++)
                foreach (decimal m in RoundSteps)
                {
                    decimal w = m * Pow10(k);
                    if (w <= 0 || (whole && w != decimal.Truncate(w))) continue;
                    decimal s = decimal.Floor(min / w) * w;
                    decimal n = decimal.Floor((max - s) / w) + 1;
                    if (n > 60) continue;
                    double score = n >= BellRangesLeast && n <= BellRangesMost ? Math.Abs((double)n - BellRangesBest) : 100 + Math.Abs((double)n - BellRangesBest);
                    if (score < bestScore || (score == bestScore && w > best))
                    {
                        best = w;
                        bestStart = s;
                        bestRanges = (int)n;
                        bestScore = score;
                    }
                }
            if (best == 0)
            {
                best = (max - min) / BellRangesBest;
                bestStart = min;
                bestRanges = BellRangesBest + 1;
            }
            start = bestStart;
            ranges = bestRanges;
            return best;
        }

        static decimal Pow10(int k)
        {
            decimal p = 1m;
            for (int i = 0; i < Math.Abs(k); i++) p *= 10m;
            return k >= 0 ? p : 1m / p;
        }

        static int DecimalsOf(decimal d)
        {
            for (int n = 0; n < 10; n++, d *= 10m)
                if (d == decimal.Truncate(d)) return n;
            return 10;
        }

        /// <summary>The number columns a bell curve can be drawn of: the list's number and amount columns whose values spread
        /// (field, caption, numbers); a details page has none.</summary>
        public static List<Tuple<string, string, BellNumbers>> BellColumns(DataReportPlan plan, JArray rows)
        {
            var list = new List<Tuple<string, string, BellNumbers>>();
            if (plan == null || plan.IsDetailsPage || rows == null) return list;
            foreach (DataReportColumn c in plan.Columns.Where(c => c.Kind == "number" || c.Kind == "amount"))
            {
                BellNumbers b = BellData(rows, c.Field);
                if (b != null) list.Add(Tuple.Create(c.Field, c.Caption, b));
            }
            return list;
        }

        /// <summary>Why a report can't have a bell curve (the picker's greyed card): no number column, or no spread in its numbers.</summary>
        public static string NoBellNote(DataReportPlan plan)
        {
            return plan != null && plan.Columns.Any(c => c.Kind == "number" || c.Kind == "amount") ? "Its numbers are all the same, so there's no spread to show."
                                                                                                   : "Needs a number in the report, e.g. Basic Salary.";
        }

        /// <summary>The average as a bell curve's title prints it: 2 decimals when the values have fractions, else 1 below 100.</summary>
        public static string BellAverage(BellNumbers b)
        {
            string f = !b.Whole ? "#,##0.00" : Math.Abs(b.Mean) < 100 ? "#,##0.#" : "#,##0";
            return b.Mean.ToString(f, CultureInfo.InvariantCulture);
        }

        /// <summary>A bell curve's title: its column's title, "spread" and the average ("Basic Salary spread (average 3,513.90)").</summary>
        public static string BellTitle(string label, BellNumbers b)
        {
            return label + " spread" + (b != null ? " (average " + BellAverage(b) + ")" : "");
        }

        /// <summary>The start of a bell curve's title: its column's title ("Basic Salary").</summary>
        public static string BellLabel(DataReportPlan plan, string field)
        {
            DataReportColumn col = plan?.Columns.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase));
            return col != null && !string.IsNullOrWhiteSpace(col.Caption) ? col.Caption : ChartLabel(plan, field);
        }

        // "Others" - unless the column has a value of that name: then "All others", so the two never share a bar
        static string OthersName(List<KeyValuePair<string, int>> counts)
        {
            return counts.Any(kv => string.Equals(kv.Key, "Others", StringComparison.OrdinalIgnoreCase)) ? "All others" : "Others";
        }

        static bool IsGreyPoint(string key, string others)
        {
            return key == Blank || key == others;
        }

        /// <summary>The chart's title: its count table's caption, with "(top 8)" / "(top 5)" when the rest are folded into Others.</summary>
        public static string ChartTitle(DataReportPlan plan, DataReportChart c, int all)
        {
            string title = ChartLabel(plan, c.Field);
            if (c.Kind == "line") return title;
            int shown = c.Kind == "pie" ? PieShown : BarsShown;
            return all > shown + 1 ? title + " (top " + shown + ")" : title;
        }

        /// <summary>The caption of a column's count table, as its chart's title starts: "Race Breakdown", else "By Race"; a date
        /// column's own title ("Date Joined" - its line says "by month" after it).</summary>
        public static string ChartLabel(DataReportPlan plan, string field)
        {
            DataReportBreakdown b = plan?.Breakdowns.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase));
            DataReportColumn col = plan?.Columns.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase));
            if (b != null && !string.IsNullOrWhiteSpace(b.Label)) return b.Label;
            if (col != null && col.Kind == "date" && !string.IsNullOrWhiteSpace(col.Caption)) return col.Caption;
            return "By " + (col != null ? col.Caption : DataReportPlan.Pretty(field));
        }

        /// <summary>The start of a chart's title, as ChartLabel - a bell curve's is its column's title (BellLabel).</summary>
        public static string ChartLabel(DataReportPlan plan, DataReportChart c)
        {
            return c.Kind == "bell" ? BellLabel(plan, c.Field) : ChartLabel(plan, c.Field);
        }

        /// <summary>
        /// Puts the plan's charts on page 1 of a drawn report, where the list's caption was: everything from that caption down
        /// moves down. Works on the program's own drawing and on one the AI restyled with the agent's design template (the
        /// section's caption is a copy of the summary's - or the list's - so it matches either). False when the report has no
        /// list caption to put them before.
        /// </summary>
        public static bool AddCharts(XtraReport r, JArray rows, DataReportPlan plan, Color main)
        {
            if (plan.Charts.Count == 0) return true;
            var list = r.FindControl("aiListCaption", true) as XRLabel;
            if (list == null || list.Band == null) return false;
            XRLabel like = (r.FindControl("aiSummaryCaption", true) as XRLabel) ?? list;
            Band band = list.Band;
            float left = list.LeftF, width = list.WidthF, top = list.TopF;
            // the caption prints with the list since 26-Nov-2026 (its own band, see ListBand): the charts go at the foot of the
            // report header - the same place on the page; a drawing from before keeps it in the header, and they go before it there
            if (!(band is ReportHeaderBand))
            {
                band = r.Bands.OfType<ReportHeaderBand>().FirstOrDefault();
                if (band == null) return false;
                top = band.HeightF;
            }
            string font = FontName(like) ?? "Tahoma";

            // the count tables' charts two side by side (one alone: bars the whole width, a pie half the width in the middle),
            // then each line on a row of its own, the whole width (21-Nov-2026); a chart's name keeps its place in the plan's list
            List<DataReportChart> flat = plan.Charts.Where(c => c.Kind != "line").ToList();
            List<DataReportChart> lineCharts = plan.Charts.Where(c => c.Kind == "line").ToList();
            int n = flat.Count, lines = (n + 1) / 2 + lineCharts.Count;
            float half = (width - ChartGap) / 2, chartsTop = top + like.HeightF + ChartCaptionGap;
            var placed = new List<XRControl>();
            for (int i = 0; i < n; i++)
            {
                DataReportChart c = flat[i];
                int line = i / 2;
                bool alone = i == n - 1 && n % 2 == 1;
                float y = chartsTop + line * (ChartHeight + ChartAfter);
                RectangleF at = alone
                    ? (c.Kind == "pie" ? new RectangleF(left + (width - half) / 2, y, half, ChartHeight) : new RectangleF(left, y, width, ChartHeight))
                    : new RectangleF(left + (i % 2) * (half + ChartGap), y, half, ChartHeight);
                placed.Add(Chart("aiChart" + plan.Charts.IndexOf(c), rows, plan, c, main, font, at));
            }
            for (int k = 0; k < lineCharts.Count; k++)
            {
                float y = chartsTop + ((n + 1) / 2 + k) * (ChartHeight + ChartAfter);
                placed.Add(Chart("aiChart" + plan.Charts.IndexOf(lineCharts[k]), rows, plan, lineCharts[k], main, font, new RectangleF(left, y, width, ChartHeight)));
            }
            var caption = new XRLabel
            {
                Name = "aiChartsCaption", Text = "Charts", LocationF = new PointF(left, top), SizeF = new SizeF(width, like.HeightF),
                BackColor = like.BackColor, ForeColor = like.ForeColor, Padding = like.Padding, Borders = like.Borders, BorderColor = like.BorderColor,
                BorderWidth = like.BorderWidth, TextAlignment = like.TextAlignment, CanGrow = false, WordWrap = false
            };
            CopyFont(like, caption);

            // a band grows by itself when an item moves past its foot: its new height is worked out first and set once. What
            // stands from the list's caption down moves: an item whose middle is below the caption's top - a box a restyle in
            // the chat drew behind the caption starts a little above it (20-Nov-2026, round 2)
            float shift = like.HeightF + ChartCaptionGap + lines * ChartHeight + (lines - 1) * ChartAfter + ChartAfter;
            float height = band.HeightF + shift;
            foreach (XRControl c in band.Controls.Cast<XRControl>().Where(c => c.TopF + c.HeightF / 2 >= top - 0.5f).ToList()) c.TopF += shift;
            band.HeightF = height;
            band.Controls.Add(caption);
            foreach (XRControl c in placed) band.Controls.Add(c);
            return true;
        }

        /// <summary>Where a drawn report's charts go: the printable width (its list caption's) and its captions' font.</summary>
        public static void ChartPlace(XtraReport r, out float width, out string font)
        {
            var list = r.FindControl("aiListCaption", true) as XRLabel;
            XRLabel like = (r.FindControl("aiSummaryCaption", true) as XRLabel) ?? list;
            width = list != null ? list.WidthF : PortraitWidth;
            font = (like != null ? FontName(like) : null) ?? "Tahoma";
        }

        // ---------------------------------------------------------------------------------------------------- charts in a chat
        // Round 2 of the charts (20-Nov-2026): in the AI Pal chat a report made from data carries its charts as ONE operation
        // of its change list - {op: "charts", charts: [{field, kind, colour, label}], main} - which the PROGRAM applies
        // (ReportDesigner.ApplyOps: after the AI's layout and decorations, before the user's own changes on the picture): it
        // takes off the charts the drawing has (a lightbulb report handed over with them) and draws these from the rows inside
        // the report. The AI is never shown it and never writes it; "main" = the colour the main-colour charts take after the
        // user changed the whole report's colour ("use green"), else the house style's.

        /// <summary>The name of the charts operation in a change list.</summary>
        public const string ChartsOpName = "charts";

        /// <summary>A charts operation for these charts, each with its count table's caption as the start of its title.</summary>
        public static JObject ChartsOp(IEnumerable<DataReportChart> charts, DataReportPlan plan, string main)
        {
            var list = new JArray();
            foreach (DataReportChart c in charts ?? Enumerable.Empty<DataReportChart>())
            {
                list.Add(new JObject { ["field"] = c.Field, ["kind"] = c.Kind, ["colour"] = c.Colour ?? "", ["label"] = ChartLabel(plan, c) });
            }
            var op = new JObject { ["op"] = ChartsOpName, ["charts"] = list };
            if (HexColour(main) != null) op["main"] = main.Trim().ToUpperInvariant();
            return op;
        }

        /// <summary>The charts a charts operation asks for, checked (ChartOf), one per column, in its order.</summary>
        public static List<DataReportChart> ChartsIn(JObject op)
        {
            var list = new List<DataReportChart>();
            foreach (JObject c in (op?["charts"] as JArray ?? new JArray()).OfType<JObject>())
            {
                DataReportChart chart = ChartOf((string)c["field"], (string)c["kind"], (string)c["colour"]);
                if (chart != null && !list.Any(x => string.Equals(x.Field, chart.Field, StringComparison.OrdinalIgnoreCase))) list.Add(chart);
            }
            return list;
        }

        /// <summary>
        /// Applies a charts operation to a drawn report (see above): its charts come off, then these go on where the list's
        /// caption is, counted from the rows inside the report, the marks and titles in the operation's main colour (else the
        /// style's). Null = done; else what went wrong, in a few words.
        /// </summary>
        public static string SetCharts(XtraReport r, JObject op, ReportStyle style)
        {
            RemoveCharts(r);
            var plan = new DataReportPlan();
            foreach (JObject c in (op?["charts"] as JArray ?? new JArray()).OfType<JObject>())
            {
                DataReportChart chart = ChartOf((string)c["field"], (string)c["kind"], (string)c["colour"]);
                if (chart == null || plan.Charts.Any(x => string.Equals(x.Field, chart.Field, StringComparison.OrdinalIgnoreCase))) continue;
                plan.Charts.Add(chart);
                plan.Breakdowns.Add(new DataReportBreakdown { Field = chart.Field, Label = ((string)c["label"] ?? "").Trim() });
            }
            if (plan.Charts.Count == 0) return null;
            JArray rows = ReportDesigner.OwnDataRows(r);
            if (rows == null || rows.Count == 0) return "the report has no rows of its own to count";
            Color main = HexColour((string)op["main"]) ?? HexColour(style?.MainColour) ?? ColorTranslator.FromHtml("#1F4A9A");
            return AddCharts(r, rows, plan, main) ? null : "the report has no list caption to put them before";
        }

        /// <summary>
        /// Takes a drawn report's charts off page 1: the Charts caption and the charts go, with what a restyle drew inside the
        /// section (its boxes and lines), and everything under them moves back up by the room they took. False when it has none.
        /// </summary>
        public static bool RemoveCharts(XtraReport r)
        {
            List<XRControl> section = r.AllControls<XRControl>().Where(IsChartPart).ToList();
            if (section.Count == 0) return false;
            Band band = section[0].Band;
            if (band == null || section.Any(c => c.Parent != band))
            {
                foreach (XRControl c in section) c.Parent?.Controls.Remove(c);
                return true;
            }
            float top = section.Min(c => c.TopF), bottom = section.Max(c => c.BottomF);
            float shift = bottom + ChartAfter - top;
            List<XRControl> drawnInside = band.Controls.Cast<XRControl>()
                .Where(c => !section.Contains(c) && (c.Name ?? "").StartsWith("aiDeco", StringComparison.Ordinal) && c.TopF >= top - 12 && c.BottomF <= bottom + 0.5f).ToList();
            foreach (XRControl c in section.Concat(drawnInside)) band.Controls.Remove(c);
            float height = Math.Max(0, band.HeightF - shift);
            foreach (XRControl c in band.Controls.Cast<XRControl>().Where(c => c.TopF + c.HeightF / 2 >= bottom).ToList()) c.TopF -= shift;
            band.HeightF = Math.Max(height, band.Controls.Cast<XRControl>().Select(c => c.BottomF).DefaultIfEmpty(0).Max());
            return true;
        }

        /// <summary>An item of the Charts section the program draws: its caption or one of its charts.</summary>
        public static bool IsChartPart(XRControl c)
        {
            string n = c?.Name ?? "";
            return n == "aiChartsCaption" ? c is XRLabel : c is XRChart && Regex.IsMatch(n, @"^aiChart\d+$");
        }

        /// <summary>A chart's title as drawn ("Race Breakdown (top 8)"), or null.</summary>
        public static string ChartTitleText(XRControl c)
        {
            var chart = c as XRChart;
            return chart != null && chart.Titles.Count > 0 ? chart.Titles[0].Text : null;
        }

        /// <summary>The title of the column a count table counts ("Gender"), else its table's caption.</summary>
        public static string ChartColumnCaption(DataReportPlan plan, string field)
        {
            DataReportColumn col = plan?.Columns.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase));
            return col != null && !string.IsNullOrWhiteSpace(col.Caption) ? col.Caption : ChartLabel(plan, field);
        }

        static Color? HexColour(string s)
        {
            s = (s ?? "").Trim();
            return Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$") ? ColorTranslator.FromHtml(s) : (Color?)null;
        }

        /// <summary>
        /// One chart as a picture, as the page draws it (the lightbulb popup's chart picker, 20-Nov-2026): in a report of its own
        /// at the size it has beside another chart (half the page's width), saved and opened back first - a chart in a report
        /// made in code draws smaller than in an opened file. pageWidth: the page's printable width (report units).
        /// </summary>
        public static byte[] ChartPng(JArray rows, DataReportPlan plan, DataReportChart c, Color main, string font, float pageWidth, int dpi)
        {
            // a line is drawn the whole width, as on the page
            float half = c.Kind == "line" ? pageWidth : (pageWidth - ChartGap) / 2;
            var r = new XtraReport { ReportUnit = ReportUnit.HundredthsOfAnInch, Name = "AiChartCard" };
            SetEnum(r, "PaperKind", "Custom");
            r.PageWidth = (int)Math.Ceiling(half);
            r.PageHeight = (int)Math.Ceiling(ChartHeight);
            SetMargins(r, 0, 0, 0, 0);
            var detail = new DetailBand { HeightF = ChartHeight };
            r.Bands.AddRange(new Band[] { new TopMarginBand { HeightF = 0 }, detail, new BottomMarginBand { HeightF = 0 } });
            detail.Controls.Add(Chart("aiChart0", rows, plan, c, main, font ?? "Tahoma", new RectangleF(0, 0, half, ChartHeight)));
            byte[] repx;
            try { repx = Repx(r); }
            finally { r.Dispose(); }
            using (XtraReport back = ReportDesigner.Open(repx, new List<string>()))
            {
                back.CreateDocument(false);
                return PagePng(back, 1, dpi);
            }
        }

        // a chart: bars or a pie of the column's counts, a line of a date column, or a bell curve of a number column, in its place
        static XRChart Chart(string name, JArray rows, DataReportPlan plan, DataReportChart c, Color main, string font, RectangleF at)
        {
            int all;
            string unit = null, title;
            List<KeyValuePair<string, int>> data;
            BellNumbers bell = null;
            if (c.Kind == "bell")
            {
                bell = BellData(rows, c.Field);
                data = new List<KeyValuePair<string, int>>();
                all = 0;
                title = BellTitle(BellLabel(plan, c.Field), bell);
            }
            else if (c.Kind == "line")
            {
                data = LineData(rows, c.Field, out unit);
                all = data.Count;
                title = ChartLabel(plan, c.Field) + (unit == "year" ? " by year" : " by month");
            }
            else
            {
                data = ChartData(rows, c.Field, c.Kind, out all);
                title = ChartTitle(plan, c, all);
            }
            string others = c.Kind != "line" && data.Count > 0 && all > data.Count ? data[data.Count - 1].Key : null;
            string hex = ChartHex(c.Colour ?? "");
            Color fill = hex != null ? ColorTranslator.FromHtml(hex) : main;
            // Tag: the field it counts - the picture editor's slots know a chart by it (30-Nov-2026)
            var chart = new XRChart { Name = name, LocationF = at.Location, SizeF = at.Size, Borders = BorderSide.None, BackColor = Color.Transparent, Tag = c.Field };
            chart.Legend.Visibility = DxBool.False;
            chart.Titles.Add(new XC.ChartTitle
            {
                Text = title, Font = new Font(font, 8.5f, FontStyle.Bold), TextColor = main, Alignment = StringAlignment.Near,
                Dock = XC.ChartTitleDockStyle.Top, Indent = 2, WordWrap = true, MaxLineCount = 2
            });
            if (bell != null)
            {
                BellSeries(chart, title, bell, fill, font);
                return chart;
            }
            if (data.Count == 0) return chart;
            if (c.Kind == "pie") PieSeries(chart, title, data, others, fill, c.Colour == "many", font);
            else if (c.Kind == "line") LineSeries(chart, title, data, fill, font, at.Width);
            else BarSeries(chart, title, data, others, fill, font, at.Width, c.Kind == "across");
            return chart;
        }

        // across: the bars lie across (21-Nov-2026), the biggest at the top, the names on the left - easier with long names
        static void BarSeries(XRChart chart, string title, List<KeyValuePair<string, int>> data, string others, Color fill, string font, float width, bool across = false)
        {
            var series = new XC.Series(title, XC.ViewType.Bar);
            series.ArgumentScaleType = XC.ScaleType.Qualitative;     // codes like "1", "2" are names, not numbers
            foreach (KeyValuePair<string, int> kv in data)
            {
                var p = new XC.SeriesPoint(kv.Key, kv.Value);
                if (IsGreyPoint(kv.Key, others)) p.Color = ChartGrey;
                series.Points.Add(p);
            }
            var view = (XC.SideBySideBarSeriesView)series.View;
            view.Color = fill;
            view.FillStyle.FillMode = XC.FillMode.Solid;
            view.BarWidth = 0.62;
            view.Border.Visibility = DxBool.False;
            series.LabelsVisibility = DxBool.True;
            var label = (XC.BarSeriesLabel)series.Label;
            label.Position = XC.BarSeriesLabelPosition.Top;
            label.TextPattern = "{V:N0}";
            label.Font = new Font(font, 6.5f);
            label.TextColor = Ink;
            label.BackColor = Color.Transparent;
            label.Border.Visibility = DxBool.False;
            label.LineVisibility = DxBool.False;
            chart.Series.Add(series);
            var d = (XC.XYDiagram)chart.Diagram;
            d.DefaultPane.BackColor = Color.Transparent;
            d.DefaultPane.BorderVisible = false;
            d.AxisX.Color = ChartRule;
            d.AxisX.Tickmarks.Visible = false;
            d.AxisX.Tickmarks.MinorVisible = false;
            d.AxisX.Label.Font = new Font(font, 6.5f);
            d.AxisX.Label.TextColor = Grey;
            // every value's name shows (the axis would hide some), a long one on up to two lines - or, when a word of one is
            // wider than its bar, all on one line and tilted (names never break inside a word)
            d.AxisX.QualitativeScaleOptions.AutoGrid = false;
            d.AxisX.Label.ResolveOverlappingOptions.AllowHide = false;
            d.AxisX.Label.MaxLineCount = 2;
            d.AxisX.Label.MaxWidth = Math.Max(36, (int)(width * 0.96f / data.Count) - 6);
            if (!across && !WordsFit(data.Select(kv => kv.Key), font, d.AxisX.Label.MaxWidth)) TiltWhenNeeded(d.AxisX.Label);
            d.AxisY.Visibility = DxBool.False;
            d.AxisY.GridLines.Visible = true;
            d.AxisY.GridLines.Color = ChartRule;
            d.AxisY.WholeRange.AlwaysShowZeroLevel = true;
            d.AxisY.WholeRange.SideMarginsValue = Math.Max(1, data.Max(kv => kv.Value)) * 0.12;
            if (across)
            {
                d.Rotated = true;
                d.AxisX.Reverse = true;                                       // the first (biggest) at the top
                d.AxisX.Label.MaxLineCount = 1;
                d.AxisX.Label.MaxWidth = Math.Max(60, (int)(width * 0.3f));     // the names: up to 30% of the chart's width
                d.AxisY.WholeRange.SideMarginsValue = Math.Max(1, data.Max(kv => kv.Value)) * 0.16;   // room for the numbers at the ends
            }
        }

        // a line: how many records each month (or year), the points marked while there are few, their numbers shown while
        // there are 12 or fewer; a light scale on the left (21-Nov-2026)
        static void LineSeries(XRChart chart, string title, List<KeyValuePair<string, int>> data, Color fill, string font, float width)
        {
            var series = new XC.Series(title, XC.ViewType.Line);
            series.ArgumentScaleType = XC.ScaleType.Qualitative;     // "2019", "2020" are names, not numbers (no "2019.5" between them)
            foreach (KeyValuePair<string, int> kv in data) series.Points.Add(new XC.SeriesPoint(kv.Key, kv.Value));
            var view = (XC.LineSeriesView)series.View;
            view.Color = fill;
            view.LineStyle.Thickness = 2;
            view.MarkerVisibility = data.Count <= 24 ? DxBool.True : DxBool.False;
            view.LineMarkerOptions.Size = 6;
            view.LineMarkerOptions.Color = fill;
            view.LineMarkerOptions.BorderVisible = false;
            bool numbers = data.Count <= 12;
            series.LabelsVisibility = numbers ? DxBool.True : DxBool.False;
            if (numbers)
            {
                var label = (XC.PointSeriesLabel)series.Label;
                label.TextPattern = "{V:N0}";
                label.Font = new Font(font, 6.5f);
                label.TextColor = Ink;
                label.BackColor = Color.Transparent;
                label.Border.Visibility = DxBool.False;
                label.LineVisibility = DxBool.False;
            }
            chart.Series.Add(series);
            var d = (XC.XYDiagram)chart.Diagram;
            d.DefaultPane.BackColor = Color.Transparent;
            d.DefaultPane.BorderVisible = false;
            d.AxisX.Color = ChartRule;
            d.AxisX.Tickmarks.Visible = false;
            d.AxisX.Tickmarks.MinorVisible = false;
            d.AxisX.Label.Font = new Font(font, 6.5f);
            d.AxisX.Label.TextColor = Grey;
            d.AxisX.QualitativeScaleOptions.AutoGrid = true;                // with many months some names are left out
            d.AxisY.Label.Font = new Font(font, 6.5f);
            d.AxisY.Label.TextColor = Grey;
            d.AxisY.Label.TextPattern = "{V:N0}";
            d.AxisY.Color = ChartRule;
            d.AxisY.Tickmarks.Visible = false;
            d.AxisY.Tickmarks.MinorVisible = false;
            d.AxisY.GridLines.Visible = true;
            d.AxisY.GridLines.Color = ChartRule;
            d.AxisY.WholeRange.AlwaysShowZeroLevel = true;
            d.AxisY.WholeRange.SideMarginsValue = Math.Max(1, data.Max(kv => kv.Value)) * 0.12;
        }

        // A bell curve (30-Nov-2026): how many records fall in each range of the column's values - bars side by side on a number
        // scale, in a light shade of the chart's colour, their numbers on top, the ranges' round edges under them - and the bell
        // from the values' average and spread over them, in the full colour, sized to the bars (the records a range as wide as
        // a bar would hold there). On a number scale a bar's width is in the scale's units: a range's width less a thin gap.
        // A whole value v stands for v - 0.5 up to v + 0.5, so whole values' bars sit half a step to the left of their ranges'
        // edges (the curve's top over the bar of the average): a range of one value has its number under its bar, a wider one
        // its first value at its left edge.
        static void BellSeries(XRChart chart, string title, BellNumbers b, Color fill, string font)
        {
            double shift = b.Whole ? -0.5 : 0;
            var bars = new XC.Series(title, XC.ViewType.Bar) { ArgumentScaleType = XC.ScaleType.Numerical };
            for (int i = 0; i < b.Counts.Length; i++)
                if (b.Counts[i] > 0) bars.Points.Add(new XC.SeriesPoint(b.Start + (i + 0.5) * b.Width + shift, b.Counts[i]));
            var view = (XC.SideBySideBarSeriesView)bars.View;
            view.Color = Tint(fill, BellBarShade);
            view.FillStyle.FillMode = XC.FillMode.Solid;
            view.BarWidth = b.Width * 0.92;
            view.Border.Visibility = DxBool.False;
            bars.LabelsVisibility = DxBool.True;
            var label = (XC.BarSeriesLabel)bars.Label;
            label.Position = XC.BarSeriesLabelPosition.Top;
            label.TextPattern = "{V:N0}";
            label.Font = new Font(font, 6.5f);
            label.TextColor = Ink;
            label.BackColor = Color.Transparent;
            label.Border.Visibility = DxBool.False;
            label.LineVisibility = DxBool.False;
            chart.Series.Add(bars);

            var curve = new XC.Series(title + " - bell", XC.ViewType.Line) { ArgumentScaleType = XC.ScaleType.Numerical };
            double peak = 0;
            for (int k = 0; k <= BellCurvePoints; k++)
            {
                double x = b.Start + shift + (b.End - b.Start) * k / BellCurvePoints, y = b.Expected(x);
                peak = Math.Max(peak, y);
                curve.Points.Add(new XC.SeriesPoint(x, y));
            }
            var line = (XC.LineSeriesView)curve.View;
            line.Color = fill;
            line.LineStyle.Thickness = 2;
            line.MarkerVisibility = DxBool.False;
            curve.LabelsVisibility = DxBool.False;
            chart.Series.Add(curve);

            var d = (XC.XYDiagram)chart.Diagram;
            d.DefaultPane.BackColor = Color.Transparent;
            d.DefaultPane.BorderVisible = false;
            d.AxisX.Color = ChartRule;
            d.AxisX.Tickmarks.Visible = false;
            d.AxisX.Tickmarks.MinorVisible = false;
            d.AxisX.Label.Font = new Font(font, 6.5f);
            d.AxisX.Label.TextColor = Grey;
            // the numbers: on one line, some left out when they would overlap
            d.AxisX.Label.ResolveOverlappingOptions.AllowStagger = false;
            d.AxisX.Label.ResolveOverlappingOptions.AllowRotate = false;
            d.AxisX.Label.ResolveOverlappingOptions.AllowHide = true;
            bool single = b.Whole && b.Width == 1;
            for (int i = 0; i <= b.Counts.Length - (single ? 1 : 0); i++)
            {
                double edge = b.Start + i * b.Width;
                d.AxisX.CustomLabels.Add(new XC.CustomAxisLabel(edge.ToString("N" + b.Decimals, CultureInfo.InvariantCulture), single ? edge : edge + shift));
            }
            d.AxisX.WholeRange.SetMinMaxValues(b.Start + shift, b.End + shift);
            d.AxisX.WholeRange.SideMarginsValue = b.Width * 0.3;            // room for the first and last edges' numbers
            d.AxisY.Visibility = DxBool.False;
            d.AxisY.GridLines.Visible = true;
            d.AxisY.GridLines.Color = ChartRule;
            d.AxisY.WholeRange.AlwaysShowZeroLevel = true;
            d.AxisY.WholeRange.SideMarginsValue = Math.Max(1, Math.Max(b.Counts.Max(), peak)) * 0.12;
        }

        static void PieSeries(XRChart chart, string title, List<KeyValuePair<string, int>> data, string others, Color fill, bool many, string font)
        {
            var series = new XC.Series(title, XC.ViewType.Pie);
            int i = 0;
            foreach (KeyValuePair<string, int> kv in data)
            {
                var p = new XC.SeriesPoint(kv.Key, kv.Value);
                if (IsGreyPoint(kv.Key, others)) p.Color = ChartGrey;
                else p.Color = many ? ColorTranslator.FromHtml(ChartMany[Math.Min(i++, ChartMany.Length - 1)]) : Tint(fill, ChartShades[Math.Min(i++, ChartShades.Length - 1)]);
                series.Points.Add(p);
            }
            var view = (XC.PieSeriesView)series.View;
            view.Border.Visibility = DxBool.True;
            view.Border.Color = Color.White;
            view.Border.Thickness = 1;
            series.LabelsVisibility = DxBool.True;
            var label = (XC.PieSeriesLabel)series.Label;
            label.Position = XC.PieSeriesLabelPosition.TwoColumns;
            label.TextPattern = "{A}: {VP:P1}";
            label.Font = new Font(font, 6.5f);
            label.TextColor = Ink;
            label.BackColor = Color.Transparent;
            label.Border.Visibility = DxBool.False;
            label.LineColor = ChartGrey;
            label.ResolveOverlappingMode = XC.ResolveOverlappingMode.Default;
            label.MaxLineCount = 2;
            label.MaxWidth = 120;
            chart.Series.Add(series);
        }

        // ---------------------------------------------------------------------------------------------------- charts that count when printed
        // Round 3 of the charts (20-Nov-2026, the user's pick: uploaded reports get charts too, in the chat): an uploaded report has
        // no rows of its own - its script loads them from the database when it prints - so its charts are BOUND: each counts a
        // column of the rows the report has when it prints, as the site's printer gives them. Checked with the site's own print
        // code (MecWiseServices / the report job engine, DevExpress 21.1): it opens the file, clears the report's data source,
        // data member and adapter, turns every "TABLE.FIELD" binding into "FIELD", and the script sets a plain table of the rows.
        // So a chart has no data source and no data member of its own and names the bare field: it reads that table (Staff
        // Profile: Gender 237/226/104/65 of its 636 rows). A column the rows don't have draws an empty chart and the report still
        // prints. The points come from the rows, so the colours come from a palette in their order: the biggest first, then the
        // rest as one grey "All others" (the name can't clash with a value called "Others"). Rows with no value are left out.
        // Kinds: bars, bars across, pie - a line needs real dates, and an old report's dates often arrive as text (Staff
        // Profile's Date of Join is varchar), which stops the whole report from printing.
        public const string BoundOthers = "All others";

        /// <summary>The kinds of chart an uploaded report can have (bound charts): bars, across, pie.</summary>
        public static bool IsBoundChartKind(string kind)
        {
            return kind == "bars" || kind == "across" || kind == "pie";
        }

        /// <summary>
        /// A chart that counts a column of the rows the report has when it prints (see above), in its place: bars (up, or across
        /// with the biggest at the top) of up to 8 values and "All others", or a pie of up to 5 and "All others"; the title in the
        /// main colour, the marks in the chart's colour (a pie: shades of it, or many colours), "All others" grey.
        /// </summary>
        public static XRChart BoundChart(string name, string field, string kind, string colour, string title, Color main, string font, RectangleF at)
        {
            bool pie = kind == "pie";
            int shown = pie ? PieShown : BarsShown;
            string hex = ChartHex(colour ?? "");
            Color fill = hex != null ? ColorTranslator.FromHtml(hex) : main;
            // Tag: the field it counts - the picture editor's slots know a chart by it (30-Nov-2026)
            var chart = new XRChart { Name = name, Borders = BorderSide.None, BackColor = Color.Transparent, Tag = field };
            chart.SizeF = at.Size;
            chart.LocationF = at.Location;
            chart.DataMember = "";
            chart.Legend.Visibility = DxBool.False;
            chart.Titles.Add(new XC.ChartTitle
            {
                Text = title, Font = new Font(font, 8.5f, FontStyle.Bold), TextColor = main, Alignment = StringAlignment.Near,
                Dock = XC.ChartTitleDockStyle.Top, Indent = 2, WordWrap = true, MaxLineCount = 2
            });
            // the colours, in the points' order: the shown values, then All others in grey
            var entries = new List<XC.PaletteEntry>();
            for (int i = 0; i < shown; i++)
            {
                Color c = !pie ? fill : colour == "many" ? ColorTranslator.FromHtml(ChartMany[Math.Min(i, ChartMany.Length - 1)]) : Tint(fill, ChartShades[Math.Min(i, ChartShades.Length - 1)]);
                entries.Add(new XC.PaletteEntry(c, c));
            }
            entries.Add(new XC.PaletteEntry(ChartGrey, ChartGrey));
            string palette = "aiColours_" + name;
            chart.PaletteRepository.Add(palette, new XC.Palette(palette, entries.ToArray()));
            chart.PaletteName = palette;

            var series = new XC.Series(title, pie ? XC.ViewType.Pie : XC.ViewType.Bar) { ArgumentDataMember = field, ArgumentScaleType = XC.ScaleType.Qualitative };
            series.QualitativeSummaryOptions.SummaryFunction = "COUNT()";       // how many rows have each value (no value column)
            series.TopNOptions.Enabled = true;
            series.TopNOptions.Count = shown;
            series.TopNOptions.ShowOthers = true;
            series.TopNOptions.OthersArgument = BoundOthers;
            series.SeriesPointsSorting = XC.SortingMode.Descending;
            series.SeriesPointsSortingKey = XC.SeriesPointKey.Value_1;
            series.LabelsVisibility = DxBool.True;
            if (pie)
            {
                var view = (XC.PieSeriesView)series.View;
                view.Border.Visibility = DxBool.True;
                view.Border.Color = Color.White;
                view.Border.Thickness = 1;
                var label = (XC.PieSeriesLabel)series.Label;
                label.Position = XC.PieSeriesLabelPosition.TwoColumns;
                label.TextPattern = "{A}: {VP:P1}";
                label.Font = new Font(font, 6.5f);
                label.TextColor = Ink;
                label.BackColor = Color.Transparent;
                label.Border.Visibility = DxBool.False;
                label.LineColor = ChartGrey;
                label.ResolveOverlappingMode = XC.ResolveOverlappingMode.Default;
                label.MaxLineCount = 2;
                label.MaxWidth = 120;
                chart.Series.Add(series);
                return chart;
            }
            var bars = (XC.SideBySideBarSeriesView)series.View;
            bars.ColorEach = true;                                   // each bar its palette colour: All others grey
            bars.FillStyle.FillMode = XC.FillMode.Solid;
            bars.BarWidth = 0.62;
            bars.Border.Visibility = DxBool.False;
            var bl = (XC.BarSeriesLabel)series.Label;
            bl.Position = XC.BarSeriesLabelPosition.Top;
            bl.TextPattern = "{V:N0}";
            bl.Font = new Font(font, 6.5f);
            bl.TextColor = Ink;
            bl.BackColor = Color.Transparent;
            bl.Border.Visibility = DxBool.False;
            bl.LineVisibility = DxBool.False;
            chart.Series.Add(series);
            var d = (XC.XYDiagram)chart.Diagram;
            d.DefaultPane.BackColor = Color.Transparent;
            d.DefaultPane.BorderVisible = false;
            d.AxisX.Color = ChartRule;
            d.AxisX.Tickmarks.Visible = false;
            d.AxisX.Tickmarks.MinorVisible = false;
            d.AxisX.Label.Font = new Font(font, 6.5f);
            d.AxisX.Label.TextColor = Grey;
            d.AxisX.QualitativeScaleOptions.AutoGrid = false;
            d.AxisY.Visibility = DxBool.False;
            d.AxisY.GridLines.Visible = true;
            d.AxisY.GridLines.Color = ChartRule;
            d.AxisY.WholeRange.AlwaysShowZeroLevel = true;
            if (kind == "across")
            {
                d.Rotated = true;
                d.AxisX.Reverse = true;                                       // the first (biggest) at the top
                d.AxisX.Label.ResolveOverlappingOptions.AllowHide = false;
                d.AxisX.Label.MaxLineCount = 1;
                d.AxisX.Label.MaxWidth = Math.Max(60, (int)(at.Width * 0.3f));
            }
            else TiltWhenNeeded(d.AxisX.Label);                               // the names come with the rows when it prints
            return chart;
        }

        // ------------------------------------------------------------------------------- charts on a report template, in AI Pal
        // 2-Dec-2026 (the user: "go ahead with the build"): a report template from the Adhoc Query (QueryReportTemplate) has no
        // rows inside - its script fetches them when it prints and hands them to its list and, through AqFeedCharts, to every
        // chart without rows of its own. So a chart AI Pal adds to an uploaded template is a BoundChart, and it goes where the
        // lightbulb puts its charts: a Charts section at the foot of the report header, two side by side.

        /// <summary>
        /// Puts charts that count the rows a report has when it prints (BoundChart) on page 1 of a report template, as AddCharts
        /// puts a drawn report's: a "Charts" caption like the summary's (else the list's), then the charts two side by side (one
        /// alone: bars the whole width, a pie half the width in the middle), each titled as given, named aiChart0.. in order.
        /// False when the report has no report header to put them in.
        /// </summary>
        public static bool AddBoundCharts(XtraReport r, IList<DataReportChart> charts, IList<string> titles, Color main)
        {
            if (charts.Count == 0) return true;
            var list = r.FindControl("aiListCaption", true) as XRLabel;
            XRLabel like = (r.FindControl("aiSummaryCaption", true) as XRLabel) ?? list;
            Band band = list?.Band;
            float left, width, top;
            if (band is ReportHeaderBand)
            {
                left = list.LeftF;
                width = list.WidthF;
                top = list.TopF;
            }
            else
            {
                // the list's caption prints with the list (its own band): the foot of the report header, as AddCharts
                band = r.Bands.OfType<ReportHeaderBand>().FirstOrDefault();
                if (band == null) return false;
                left = list?.LeftF ?? 0;
                width = list?.WidthF ?? PortraitWidth;
                top = band.HeightF;
            }
            string font = (like != null ? FontName(like) : null) ?? "Tahoma";
            float captionH = like?.HeightF ?? 22f;
            int n = charts.Count, lines = (n + 1) / 2;
            float half = (width - ChartGap) / 2, chartsTop = top + captionH + ChartCaptionGap;
            var placed = new List<XRControl>();
            for (int i = 0; i < n; i++)
            {
                DataReportChart c = charts[i];
                bool alone = i == n - 1 && n % 2 == 1;
                float y = chartsTop + (i / 2) * (ChartHeight + ChartAfter);
                RectangleF at = alone
                    ? (c.Kind == "pie" ? new RectangleF(left + (width - half) / 2, y, half, ChartHeight) : new RectangleF(left, y, width, ChartHeight))
                    : new RectangleF(left + (i % 2) * (half + ChartGap), y, half, ChartHeight);
                placed.Add(BoundChart("aiChart" + i, c.Field, c.Kind, c.Colour, i < titles.Count ? titles[i] : "By " + DataReportPlan.Pretty(c.Field), main, font, at));
            }
            var caption = new XRLabel { Name = "aiChartsCaption", Text = "Charts", LocationF = new PointF(left, top), SizeF = new SizeF(width, captionH), CanGrow = false, WordWrap = false };
            if (like != null)
            {
                caption.BackColor = like.BackColor;
                caption.ForeColor = like.ForeColor;
                caption.Padding = like.Padding;
                caption.Borders = like.Borders;
                caption.BorderColor = like.BorderColor;
                caption.BorderWidth = like.BorderWidth;
                caption.TextAlignment = like.TextAlignment;
                CopyFont(like, caption);
            }
            // a band grows by itself when an item moves past its foot: its new height first, set once (as AddCharts)
            float shift = captionH + ChartCaptionGap + lines * ChartHeight + (lines - 1) * ChartAfter + ChartAfter;
            float height = band.HeightF + shift;
            foreach (XRControl c in band.Controls.Cast<XRControl>().Where(c => c.TopF + c.HeightF / 2 >= top - 0.5f).ToList()) c.TopF += shift;
            band.HeightF = height;
            band.Controls.Add(caption);
            foreach (XRControl c in placed) band.Controls.Add(c);
            return true;
        }

        /// <summary>
        /// The charts a report has that count its rows when it prints (BoundChart, its column in Tag) in their order (aiChart0,
        /// aiChart1..): each as a chart - column, kind (bars, across, pie), colour (a preset's key, "many", or "" = the main
        /// colour) - and its title. A report template's own charts: what AI Pal's "charts now" starts from.
        /// </summary>
        public static List<KeyValuePair<DataReportChart, string>> BoundChartsIn(XtraReport r)
        {
            var found = new List<KeyValuePair<DataReportChart, string>>();
            foreach (XRChart c in r.AllControls<XRChart>().Where(x => IsChartPart(x)).OrderBy(x => ChartNumber(x.Name)))
            {
                string field = c.Tag as string;
                if (string.IsNullOrEmpty(field) || c.Series.Count == 0) continue;
                bool pie = c.Series[0].View is XC.PieSeriesView;
                string kind = pie ? "pie" : (c.Diagram as XC.XYDiagram)?.Rotated == true ? "across" : "bars";
                if (found.Any(x => string.Equals(x.Key.Field, field, StringComparison.OrdinalIgnoreCase))) continue;
                found.Add(new KeyValuePair<DataReportChart, string>(new DataReportChart { Field = field, Kind = kind, Colour = ColourKeyOf(c, pie) }, ChartTitleText(c) ?? ""));
            }
            return found;
        }

        static int ChartNumber(string name)
        {
            Match m = Regex.Match(name ?? "", @"\d+$");
            return m.Success ? int.Parse(m.Value) : int.MaxValue;
        }

        // A BoundChart's colour choice, read back from its palette (BoundChart: the marks in the chart's colour - a pie in shades
        // of it, or "many" colours, one per slice): a preset's key, "many", or "" (the main colour, or one that isn't a preset).
        static string ColourKeyOf(XRChart c, bool pie)
        {
            XC.Palette p = c.PaletteRepository.Keys.Cast<object>().Any(k => k as string == c.PaletteName) ? c.PaletteRepository[c.PaletteName] : null;
            if (p == null || p.Count == 0) return "";
            Color first = p[0].Color;
            if (pie && p.Count > 1 && SameColour(first, ColorTranslator.FromHtml(ChartMany[0])) && SameColour(p[1].Color, ColorTranslator.FromHtml(ChartMany[1]))) return "many";
            for (int i = 0; i < ChartPresets.GetLength(0); i++)
                if (SameColour(first, ColorTranslator.FromHtml(ChartPresets[i, 1]))) return ChartPresets[i, 0];
            return "";
        }

        static bool SameColour(Color a, Color b)
        {
            return a.R == b.R && a.G == b.G && a.B == b.B;
        }

        // The names under the bars never break inside a word (23-Nov-2026, the user's pick; the site test printed "Chines e"):
        // one line each, up to TiltedNameWidth (a longer one ends in "..."), and all tilted when they would overlap - DevExpress
        // decides when it draws, so it works with names only known when the report prints. Tried with Staff Profile's real rows
        // on the site's print code (21.1) and in the chat's picture (22.2): short names stay level, a row of long ones tilts.
        const int TiltedNameWidth = 110;

        static void TiltWhenNeeded(XC.AxisLabel l)
        {
            l.MaxLineCount = 1;
            l.MaxWidth = TiltedNameWidth;
            l.ResolveOverlappingOptions.AllowHide = false;
            l.ResolveOverlappingOptions.AllowStagger = false;
            l.ResolveOverlappingOptions.AllowRotate = true;
        }

        // every word of every name fits the width (in the names' 6.5 pt font, measured as the chart does)
        static bool WordsFit(IEnumerable<string> names, string font, int width)
        {
            using (var bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            using (var f = new Font(font, 6.5f))
            {
                foreach (string n in names)
                    foreach (string w in (n ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        if (g.MeasureString(w, f).Width > width) return false;
            }
            return true;
        }

        // a colour mixed with white: f = 1 the colour, 0 white
        static Color Tint(Color c, double f)
        {
            return Color.FromArgb((int)Math.Round(c.R * f + 255 * (1 - f)), (int)Math.Round(c.G * f + 255 * (1 - f)), (int)Math.Round(c.B * f + 255 * (1 - f)));
        }

        // an item's font family (a DXFont from DevExpress 22.2, a Font before)
        static string FontName(XRControl c)
        {
            object f = c.GetType().GetProperty("Font")?.GetValue(c, null);
            return f?.GetType().GetProperty("Name")?.GetValue(f, null) as string;
        }

        static void CopyFont(XRControl from, XRControl to)
        {
            PropertyInfo p = from.GetType().GetProperty("Font");
            if (p != null && p.CanWrite) p.SetValue(to, p.GetValue(from, null), null);
        }

        // ---------------------------------------------------------------------------------------------------- the numbers
        public const string Blank = "(Blank)";

        /// <summary>How many rows have each value of the field, biggest first; past MaxGroups the smallest are folded into
        /// "Others (n)", always last.</summary>
        public static List<KeyValuePair<string, int>> Groups(JArray rows, string field)
        {
            var all = rows.OfType<JObject>()
                          .Select(o => Text(o[field]))
                          .Select(v => v.Length == 0 ? Blank : v)
                          .GroupBy(v => v)
                          .Select(g => new KeyValuePair<string, int>(g.Key, g.Count()))
                          .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            if (all.Count <= MaxGroups) return all;
            var top = all.Take(MaxGroups - 1).ToList();
            var rest = all.Skip(MaxGroups - 1).ToList();
            top.Add(new KeyValuePair<string, int>("Others (" + rest.Count + ")", rest.Sum(kv => kv.Value)));
            return top;
        }

        static string TotalText(JArray rows, DataReportTotal t, DataReportPlan plan)
        {
            if (t.Value != null) return t.Value;
            if (t.Kind == "value") return "";               // a single value is always given (19-Nov-2026: the lightbulb's FLAT)
            if (t.Kind == "count") return rows.Count.ToString("N0");
            if (t.Kind == "distinct") return rows.OfType<JObject>().Select(o => Text(o[t.Field])).Where(v => v.Length > 0).Distinct().Count().ToString("N0");
            decimal sum = 0;
            foreach (JObject o in rows.OfType<JObject>()) { decimal d; if (TryNumber(o[t.Field], out d)) sum += d; }
            DataReportColumn col = plan.Columns.FirstOrDefault(c => string.Equals(c.Field, t.Field, StringComparison.OrdinalIgnoreCase));
            bool amount = (col != null && col.Kind == "amount") || HasFractions(rows, t.Field);
            return sum.ToString(amount ? "#,##0.00" : "#,##0", CultureInfo.InvariantCulture);
        }

        public static List<string> FieldsOf(JArray rows)
        {
            var o = rows.OfType<JObject>().FirstOrDefault();
            return o == null ? new List<string>() : o.Properties().Select(p => p.Name).ToList();
        }

        static string Text(JToken v)
        {
            if (v == null || v.Type == JTokenType.Null || v.Type == JTokenType.Undefined) return "";
            if (v.Type == JTokenType.Date) return ((DateTime)v).ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
            return Convert.ToString(((JValue)v).Value, CultureInfo.InvariantCulture).Trim();
        }

        static bool TryNumber(JToken v, out decimal d)
        {
            d = 0;
            if (v == null) return false;
            if (v.Type == JTokenType.Integer || v.Type == JTokenType.Float) { d = Convert.ToDecimal(((JValue)v).Value, CultureInfo.InvariantCulture); return true; }
            return false;
        }

        public static bool IsNumeric(JArray rows, string field)
        {
            bool any = false;
            foreach (JObject o in rows.OfType<JObject>())
            {
                JToken v = o[field];
                if (v == null || v.Type == JTokenType.Null) continue;
                if (v.Type != JTokenType.Integer && v.Type != JTokenType.Float) return false;
                any = true;
            }
            return any;
        }

        public static bool HasFractions(JArray rows, string field)
        {
            foreach (JObject o in rows.OfType<JObject>())
            {
                decimal d;
                if (TryNumber(o[field], out d) && d != Math.Truncate(d)) return true;
            }
            return false;
        }

        public static bool IsDate(JArray rows, string field)
        {
            bool any = false;
            foreach (JObject o in rows.OfType<JObject>())
            {
                JToken v = o[field];
                if (v == null || v.Type == JTokenType.Null) continue;
                if (v.Type == JTokenType.Date) { any = true; continue; }
                DateTime d;
                if (v.Type == JTokenType.String && Regex.IsMatch((string)v, @"^\d{4}-\d{2}-\d{2}") && DateTime.TryParse((string)v, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { any = true; continue; }
                return false;
            }
            return any;
        }

        // ---------------------------------------------------------------------------------------------------- layout helpers
        // How wide a column must be (its title in at most two lines, nearly all its values - the longest 5% may wrap - and its
        // total), would like to be (every value on one line, at most 2.8 in), and can't go below without breaking a word or a
        // number (hard: the title's longest word, a number's or a date's whole value and the column's total, a text's longest
        // word - for nearly all of its values).
        static void Need(JArray rows, DataReportColumn c, string font, float size, float padding, out float min, out float ideal, out float hard)
        {
            string[] words = (c.Caption ?? "").Split(' ');
            float title = Measure(c.Caption, font, size, true);
            for (int i = 1; i < words.Length; i++)
                title = Math.Min(title, Math.Max(Measure(string.Join(" ", words.Take(i)), font, size, true), Measure(string.Join(" ", words.Skip(i)), font, size, true)));
            List<string> texts = rows.OfType<JObject>().Take(2000).Select(o => Display(o[c.Field], c.Kind)).ToList();
            List<float> widths = texts.Select(t => Measure(t, font, size, false)).OrderBy(w => w).ToList();
            float most = widths.Count == 0 ? 0 : widths[Math.Min(widths.Count - 1, (int)Math.Ceiling(widths.Count * 0.95) - 1)];
            float all = widths.Count == 0 ? 0 : widths[widths.Count - 1];
            float total = string.IsNullOrEmpty(c.Total) ? 0 : Measure(c.Total, font, size, true);
            min = Math.Max(45f, Math.Max(Math.Max(title, most), total) + padding + 8);
            ideal = Math.Max(min, Math.Min(280f, Math.Max(Math.Max(title, all), total) + padding + 8));
            // a text breaks where the report breaks it: at a space, a hyphen or a slash ("023-20011976-20011992")
            bool whole = c.Kind == "number" || c.Kind == "amount" || c.Kind == "date";
            char[] breaks = { ' ', '-', '/' };
            List<float> words2 = whole ? widths
                : texts.Select(t => t.Split(breaks).Select(w => Measure(w, font, size, false)).DefaultIfEmpty(0).Max()).OrderBy(w => w).ToList();
            float word = words2.Count == 0 ? 0 : whole ? words2[words2.Count - 1] : words2[Math.Min(words2.Count - 1, (int)Math.Ceiling(words2.Count * 0.95) - 1)];
            float titleWord = words.Select(w => Measure(w, font, size, true)).DefaultIfEmpty(0).Max();
            hard = Math.Min(min, Math.Max(30f, Math.Max(Math.Max(titleWord, word), total) + padding + 3));
        }

        // The widths across the page: every column its ideal width when they all fit (the spare room shared out in
        // proportion), else each its minimum plus a share of the room towards its ideal; when even the minimums don't fit
        // (20-Nov-2026: the lightbulb's 21-column leave report broke "0.00" and "Balance" over two lines), each column keeps
        // what it needs not to break a word or a number, the room left going towards the minimums - the longer texts wrap onto
        // more lines instead; only when that doesn't fit either is everything squeezed.
        static float[] Fit(float[] min, float[] ideal, float[] hard, float usable)
        {
            float sMin = min.Sum(), sIdeal = ideal.Sum();
            if (sIdeal <= usable) { float k = usable / sIdeal; return ideal.Select(w => w * k).ToArray(); }
            if (sMin <= usable)
            {
                float room = usable - sMin, want = sIdeal - sMin;
                return min.Select((m, i) => m + (want > 0 ? room * (ideal[i] - m) / want : 0)).ToArray();
            }
            float sHard = hard.Sum();
            if (sHard <= usable)
            {
                float room = usable - sHard, want = sMin - sHard;
                return hard.Select((h, i) => h + (want > 0 ? room * (min[i] - h) / want : 0)).ToArray();
            }
            float s = usable / sHard;
            return hard.Select(w => w * s).ToArray();
        }

        static string Display(JToken v, string kind)
        {
            decimal d;
            if (TryNumber(v, out d)) return d.ToString(kind == "amount" ? "#,##0.00" : "#,##0", CultureInfo.InvariantCulture);
            return Text(v);
        }

        static readonly Bitmap MeasureBitmap = new Bitmap(1, 1);

        static float Measure(string text, string font, float size, bool bold)
        {
            lock (MeasureBitmap)
            {
                using (Graphics g = Graphics.FromImage(MeasureBitmap))
                using (var f = new Font(font, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point))
                    return g.MeasureString(text ?? "", f, int.MaxValue, StringFormat.GenericTypographic).Width / g.DpiX * 100f;
            }
        }

        static XRLabel Label(string name, string text, float x, float y, float w, float h, string font, float size, bool bold, Color colour)
        {
            var l = new XRLabel { Name = name, Text = text, LocationF = new PointF(x, y), SizeF = new SizeF(w, h), ForeColor = colour, BackColor = Color.Transparent,
                                  Borders = BorderSide.None, Padding = new PaddingInfo(0, 0, 0, 0, 100f), TextAlignment = TextAlignment.MiddleLeft, WordWrap = false };
            SetFont(l, font, size, bold);
            return l;
        }

        static XRTable Table(string name, float[] widths, float h)
        {
            var t = new XRTable { Name = name, LocationF = new PointF(0, 0), Borders = BorderSide.None };
            t.BeginInit();
            var row = new XRTableRow { HeightF = h };
            foreach (float w in widths) row.Cells.Add(new XRTableCell { WidthF = w, Borders = BorderSide.None });
            t.Rows.Add(row);
            t.SizeF = new SizeF(widths.Sum(), h);
            t.EndInit();
            return t;
        }

        // ---------------------------------------------------------------------------------------------- another look
        /// <summary>What a report made from data keeps with its versions, to be drawn again in another look: its plan, who it
        /// was made for and when (the footer says so), and whether its rows were cut at MaxRows.</summary>
        public static JObject Kept(DataReportPlan plan, string generatedBy, DateTime when, bool cut)
        {
            return new JObject
            {
                ["plan"] = plan.ToJson(),
                ["by"] = generatedBy ?? "",
                ["when"] = when.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),   // not ISO: read back as text
                ["cut"] = cut
            };
        }

        /// <summary>A report made from data, drawn again in another look from the rows inside it, exactly as it was planned
        /// (18-Nov-2026: a designer restyling it left Classic's bar over the column titles in Minimal). kept = Kept(...).
        /// Null when it can't be: the rows aren't in the file, the plan is missing, or a summary box or breakdown works on
        /// a column the list doesn't show (the file's rows don't hold it).</summary>
        public static XtraReport Redraw(XtraReport made, JObject kept, ReportStyle style)
        {
            DataReportPlan plan = DataReportPlan.Restore(kept?["plan"] as JObject);
            if (plan == null || !plan.DrawsFromListedColumns()) return null;
            JArray rows = ReportDesigner.OwnDataRows(made);
            if (rows == null || rows.Count == 0) return null;
            DateTime when;
            if (!DateTime.TryParseExact((string)kept["when"] ?? "", "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) return null;
            bool cut = kept["cut"]?.Type == JTokenType.Boolean && (bool)kept["cut"];
            return Build(rows, plan, style, (string)kept["by"] ?? "", when, cut);
        }

        // ---------------------------------------------------------------------------------------------------- the data
        /// <summary>The rows as a JSON data source inside the layout (DevExpress.DataAccess, loaded by name - the project
        /// has no reference to it): only the listed columns, dates already written out, numbers kept as numbers.</summary>
        static object JsonData(JArray rows, DataReportPlan plan)
        {
            var arr = new JArray();
            foreach (JObject o in rows.OfType<JObject>())
            {
                var row = new JObject();
                foreach (DataReportColumn c in plan.Columns)
                {
                    JToken v = o[c.Field];
                    decimal d;
                    if (c.Kind == "date") row[c.Field] = Text(v);
                    else if ((c.Kind == "number" || c.Kind == "amount") && TryNumber(v, out d)) row[c.Field] = d;
                    else if (c.Kind == "number" || c.Kind == "amount") row[c.Field] = JValue.CreateNull();
                    else row[c.Field] = Text(v);
                }
                arr.Add(row);
            }
            AssemblyName xr = typeof(XtraReport).Assembly.GetName();
            string name = "DevExpress.DataAccess.v" + xr.Version.Major + "." + xr.Version.Minor + ", Version=" + xr.Version + ", Culture=neutral, PublicKeyToken=" +
                          string.Concat(xr.GetPublicKeyToken().Select(b => b.ToString("x2")));
            Assembly da = Assembly.Load(name);
            object ds = Activator.CreateInstance(da.GetType("DevExpress.DataAccess.Json.JsonDataSource", true));
            object src = Activator.CreateInstance(da.GetType("DevExpress.DataAccess.Json.CustomJsonSource", true), arr.ToString(Newtonsoft.Json.Formatting.None));
            ds.GetType().GetProperty("JsonSource").SetValue(ds, src, null);
            ds.GetType().GetProperty("Name").SetValue(ds, "aiData", null);
            return ds;
        }

        // ---------------------------------------------------------------------------------------------------- output
        /// <summary>One page as a PNG (pages count from 1). The data is the report's own - no made-up preview values.</summary>
        public static byte[] PagePng(XtraReport r, int page, int dpi)
        {
            var o = new ImageExportOptions();
            PropertyInfo fp = typeof(ImageExportOptions).GetProperty("Format");
            fp.SetValue(o, fp.PropertyType.GetProperty("Png", BindingFlags.Public | BindingFlags.Static).GetValue(null, null), null);
            o.ExportMode = ImageExportMode.SingleFilePageByPage;
            o.PageRange = page.ToString(CultureInfo.InvariantCulture);
            o.Resolution = dpi;
            o.PageBorderWidth = 0;
            using (var ms = new MemoryStream())
            {
                r.ExportToImage(ms, o);
                return ms.ToArray();
            }
        }

        public static byte[] Pdf(XtraReport r)
        {
            using (var ms = new MemoryStream())
            {
                r.ExportToPdf(ms);
                return ms.ToArray();
            }
        }

        public static byte[] Repx(XtraReport r)
        {
            using (var ms = new MemoryStream())
            {
                r.SaveLayoutToXml(ms);
                return ms.ToArray();
            }
        }

        // ---------------------------------------------------------------------------------------------------- DevExpress bits
        // The font, paper and margin types differ by DevExpress version (DXFont, DXPaperKind in 22.2+): reflection.
        static void SetFont(object target, string family, float size, bool bold, bool italic = false)
        {
            PropertyInfo fp = target.GetType().GetProperty("Font");
            Type ft = fp.PropertyType;
            if (ft == typeof(Font))
            {
                fp.SetValue(target, new Font(family, size, (bold ? FontStyle.Bold : 0) | (italic ? FontStyle.Italic : 0), GraphicsUnit.Point), null);
                return;
            }
            Type st = ft.GetConstructors().Select(c => c.GetParameters()).Where(p => p.Length >= 3).Select(p => p[2].ParameterType).First(t => t.IsEnum);
            object style = Enum.ToObject(st, (bold ? 1 : 0) | (italic ? 2 : 0));
            fp.SetValue(target, Activator.CreateInstance(ft, family, size, style), null);
        }

        static void SetEnum(object target, string prop, string value)
        {
            PropertyInfo p = target.GetType().GetProperty(prop);
            p.SetValue(target, Enum.Parse(p.PropertyType, value), null);
        }

        static void SetMargins(XtraReport r, int l, int rt, int t, int b)
        {
            PropertyInfo p = typeof(XtraReport).GetProperty("Margins");
            p.SetValue(r, Activator.CreateInstance(p.PropertyType, l, rt, t, b), null);
        }

        static bool SetImage(XRPictureBox pb, byte[] bytes)
        {
            try
            {
                PropertyInfo ip = typeof(XRPictureBox).GetProperty("ImageSource");
                Type it = ip.PropertyType;
                MethodInfo fromStream = it.GetMethod("FromStream", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Stream) }, null);
                object src = fromStream != null ? fromStream.Invoke(null, new object[] { new MemoryStream(bytes) })
                                                : Activator.CreateInstance(it, Image.FromStream(new MemoryStream(bytes)));
                ip.SetValue(pb, src, null);
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// The data of a report made from data: ONE read-only query the AI writes on the views named in the agent's SQL rows.
    /// Before it runs the program checks it - a single SELECT (AI Pal's SQL tool's own check), no comments or "quoted"
    /// names to hide words in, reading only those views and built-in functions (no other table, view, function or
    /// synonym, no system tables, no other database or server, no variables or temporary tables) - and locks every view
    /// it reads to the user's company: each view is replaced by itself filtered on COMP_CODE (a WITH in front), so no way
    /// of writing the query - joins, sub-queries, UNION - reaches another company's rows. At most MaxRows rows are read.
    /// </summary>
    public static class DataReportQuery
    {
        public const int MaxSqlLength = 4000;
        public const int TimeoutSeconds = 60;

        /// <summary>A view the agent may read, as an SQL row's SCHEMA_HINT names it ("dbo.BV_EMPE_PROFILE"), and its columns
        /// (from the database: Usable).</summary>
        public sealed class View
        {
            public string Schema = "dbo";
            public string Name;
            public HashSet<string> Columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        static readonly Regex PlainName = new Regex(@"^[A-Za-z_][A-Za-z0-9_$#]*$");

        /// <summary>The views the agent's SQL rows name (SCHEMA_HINT JSON: {note, schema: [{name, note, columns}]}), once each.</summary>
        public static List<View> ViewsFrom(IEnumerable<string> schemaHints)
        {
            var views = new List<View>();
            foreach (string hint in schemaHints ?? Enumerable.Empty<string>())
            {
                JObject j;
                try { j = JObject.Parse(hint ?? ""); }
                catch (JsonException) { continue; }
                foreach (JToken s in (j["schema"] as JArray) ?? new JArray())
                {
                    string full = (s.Type == JTokenType.String ? (string)s : s.Type == JTokenType.Object ? (string)s["name"] : null) ?? "";
                    string[] parts = full.Split('.').Select(p => p.Trim().Trim('[', ']').Trim()).ToArray();
                    if (parts.Length == 0 || parts.Length > 2) continue;
                    string name = parts[parts.Length - 1], schema = parts.Length == 2 ? parts[0] : "dbo";
                    if (!PlainName.IsMatch(name) || !PlainName.IsMatch(schema)) continue;
                    if (views.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                    views.Add(new View { Schema = schema, Name = name });
                }
            }
            return views;
        }

        /// <summary>The views that exist and have a COMP_CODE column - the company lock needs it - with their columns; the
        /// others are named in without.</summary>
        public static List<View> Usable(string connectionString, List<View> views, out List<string> without)
        {
            without = new List<string>();
            var ok = new List<View>();
            using (var cn = new System.Data.SqlClient.SqlConnection(connectionString))
            {
                cn.Open();
                foreach (View v in views)
                {
                    var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var cmd = new System.Data.SqlClient.SqlCommand("SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(@o)", cn))
                    {
                        cmd.CommandTimeout = TimeoutSeconds;
                        cmd.Parameters.AddWithValue("@o", "[" + v.Schema + "].[" + v.Name + "]");
                        using (var rd = cmd.ExecuteReader())
                        {
                            while (rd.Read()) columns.Add(rd.GetString(0));
                        }
                    }
                    if (columns.Contains("COMP_CODE")) ok.Add(new View { Schema = v.Schema, Name = v.Name, Columns = columns });
                    else without.Add(v.Name);
                }
            }
            return ok;
        }

        // Words that never belong in a report's query (on the code outside quotes), with what to tell the AI.
        static readonly KeyValuePair<Regex, string>[] Refused =
        {
            Rule(@"\bsys\s*\.|\bINFORMATION_SCHEMA\b", "it may not read system tables"),
            Rule(@"\bOPEN(ROWSET|QUERY|DATASOURCE|XML|JSON)\b", "it may only read this agent's data sources"),
            // built-in functions that tell about the database, its logins and its code rather than the views' rows
            Rule(@"\b(OBJECT_\w+|OBJECTPROPERTY\w*|COL_\w+|COLUMNPROPERTY|SCHEMA_\w+|DB_\w+|USER_\w+|SUSER_\w+|ORIGINAL_LOGIN|HOST_\w+|APP_NAME|" +
                 @"SERVERPROPERTY|DATABASEPROPERTY\w*|CONNECTIONPROPERTY|SESSIONPROPERTY|LOGINPROPERTY|IS_MEMBER|IS_SRVROLEMEMBER|IS_ROLEMEMBER|" +
                 @"HAS_PERMS_BY_NAME|PERMISSIONS|FILE_\w+|FILEGROUP\w*|FILEPROPERTY\w*|TYPE_ID|TYPE_NAME|TYPEPROPERTY|INDEXPROPERTY|INDEX_COL|" +
                 @"STATS_DATE|CERT\w*|DECRYPT\w*|ENCRYPT\w*|SIGNBY\w*|VERIFYSIGNED\w*|KEY_\w+|ASYMKEY\w*|SYMKEY\w*|CONTEXT_INFO|SESSION_CONTEXT|" +
                 @"PWDCOMPARE|PWDENCRYPT|FULLTEXT\w*|SQL_VARIANT_PROPERTY)\s*\(|\b(SESSION_USER|SYSTEM_USER|CURRENT_USER)\b",
                 "it may only read the rows of this agent's data sources, not facts about the database"),
            Rule(@"(\[[^\]]*\]|\b[A-Za-z_][\w$]*)\s*\.\s*((\[[^\]]*\]|\b[A-Za-z_][\w$]*)\s*)?\.", "no other database or server: name the views alone"),
            Rule(@"@", "no variables"),
            Rule(@"#", "no temporary tables"),
            Rule(@"::", "that way of writing is not allowed"),
            Rule(@"\bFOR\s+(XML|JSON|BROWSE|SYSTEM_TIME|UPDATE)\b", "no FOR XML / JSON: return plain rows"),
            Rule(@"\bNEXT\s+VALUE\b", "it may not use sequences"),
            Rule(@"\b(WAITFOR|DBCC|BULK|SHUTDOWN|KILL|RECONFIGURE|BACKUP|RESTORE|DENY|DECLARE|SET|PRINT|RAISERROR|THROW|BEGIN|COMMIT|ROLLBACK|CURSOR|FETCH|DEALLOCATE|USE|GO)\b",
                 "it must be one plain SELECT")
        };

        static KeyValuePair<Regex, string> Rule(string pattern, string say)
        {
            return new KeyValuePair<Regex, string>(new Regex(pattern, RegexOptions.IgnoreCase), say);
        }

        static readonly Regex Token = new Regex(@"\[(?:[^\]]|\]\])*\]|[A-Za-z_][A-Za-z0-9_$]*|''|\d+(?:\.\d+)?|\S");
        static readonly HashSet<string> ClauseWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "SELECT", "WHERE", "GROUP", "HAVING", "ORDER", "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "WINDOW", "PIVOT", "UNPIVOT" };

        // The names in the code (texts in quotes already emptied): those read as tables - after FROM, JOIN or APPLY, or after a
        // comma in a FROM list; of "dbo.X" the last part - and every other one, with whether "(" follows it (a function).
        static void NamesIn(string code, List<string> tables, List<KeyValuePair<string, bool>> others)
        {
            List<string> t = Token.Matches(code).Cast<Match>().Select(m => m.Value).ToList();
            var inFrom = new Stack<bool>();     // per bracket level: inside a FROM list
            inFrom.Push(false);
            bool table = false;                 // the next name is a table
            for (int i = 0; i < t.Count; i++)
            {
                string w = t[i];
                if (w == "(") { inFrom.Push(false); table = false; continue; }
                if (w == ")") { if (inFrom.Count > 1) inFrom.Pop(); table = false; continue; }
                if (w == ",") { table = inFrom.Peek(); continue; }
                if (!IsName(w)) { table = false; continue; }
                if (string.Equals(w, "FROM", StringComparison.OrdinalIgnoreCase))
                {
                    inFrom.Pop();
                    inFrom.Push(true);
                    table = true;
                    continue;
                }
                if (string.Equals(w, "JOIN", StringComparison.OrdinalIgnoreCase) || string.Equals(w, "APPLY", StringComparison.OrdinalIgnoreCase))
                {
                    table = true;
                    continue;
                }
                if (ClauseWords.Contains(w))
                {
                    inFrom.Pop();
                    inFrom.Push(false);
                    table = false;
                    others.Add(new KeyValuePair<string, bool>(w, false));
                    continue;
                }
                if (table)
                {
                    int j = i;
                    while (j + 2 < t.Count && t[j + 1] == "." && IsName(t[j + 2])) j += 2;
                    tables.Add(Unbracket(t[j]));
                    for (int k = i; k < j; k += 2) others.Add(new KeyValuePair<string, bool>(Unbracket(t[k]), false));
                    i = j;
                    table = false;
                    continue;
                }
                others.Add(new KeyValuePair<string, bool>(Unbracket(w), i + 1 < t.Count && t[i + 1] == "("));
            }
        }

        static bool IsName(string token)
        {
            return token.Length > 0 && (token[0] == '[' || token[0] == '_' || char.IsLetter(token[0]));
        }

        static string Unbracket(string token)
        {
            return token.StartsWith("[", StringComparison.Ordinal) ? token.Substring(1, token.Length - 2).Replace("]]", "]").Trim() : token;
        }

        /// <summary>The query as it runs - checked, every view it reads locked to the company - or null, with the problem in
        /// words the AI can act on. objects: every name a query could read (ObjectNames).</summary>
        public static string Prepare(string sql, List<View> views, string compCode, ISet<string> objects, out string problem)
        {
            problem = null;
            string q = (sql ?? "").Trim();
            while (q.EndsWith(";", StringComparison.Ordinal)) q = q.Substring(0, q.Length - 1).TrimEnd();
            if (q.Length == 0) { problem = "there is no query"; return null; }
            if (q.Length > MaxSqlLength) { problem = "the query is too long (at most " + MaxSqlLength + " characters)"; return null; }
            if (string.IsNullOrWhiteSpace(compCode)) { problem = "the user's company is not known, so nothing can be read"; return null; }
            if (views == null || views.Count == 0) { problem = "this agent has no data sources"; return null; }

            List<KeyValuePair<bool, string>> parts = Split(q, out problem);
            if (parts == null) return null;
            string code = CodeOf(parts);
            if (!AzureSearchPlugins.SQLPlugin.IsSafeSelectQuery(code))
            {
                problem = "it must be ONE read-only SELECT (or WITH ... SELECT): no changes to data, no EXEC, no INTO, no second statement";
                return null;
            }
            foreach (KeyValuePair<Regex, string> r in Refused)
            {
                if (r.Key.IsMatch(code)) { problem = r.Value; return null; }
            }

            // What it reads: only the agent's views (and its own WITH parts) as tables, and the built-in functions (they are not
            // objects of the database). Any other table, view, function or synonym is refused - wherever its name is, except a
            // column of a data source that shares its name with a table (BV_EMPE_PROFILE.ORG_UNIT and the ORG_UNIT table).
            var used = new List<View>();
            var tables = new List<string>();
            var others = new List<KeyValuePair<string, bool>>();
            NamesIn(code, tables, others);
            string list = string.Join(", ", views.Select(x => x.Name));
            foreach (string w in tables)
            {
                View v = views.FirstOrDefault(x => string.Equals(x.Name, w, StringComparison.OrdinalIgnoreCase));
                if (v != null)
                {
                    if (!used.Contains(v)) used.Add(v);
                    continue;
                }
                if (objects != null && objects.Contains(w))
                {
                    problem = "it reads " + w + ", which is not one of this agent's data sources (" + list + ")";
                    return null;
                }
            }
            foreach (KeyValuePair<string, bool> o in others)
            {
                View v = views.FirstOrDefault(x => string.Equals(x.Name, o.Key, StringComparison.OrdinalIgnoreCase));
                if (v != null)
                {
                    if (!used.Contains(v)) used.Add(v);
                    continue;
                }
                if (objects == null || !objects.Contains(o.Key)) continue;
                if (!o.Value && views.Any(x => x.Columns.Contains(o.Key))) continue;
                problem = "it reads " + o.Key + ", which is not one of this agent's data sources (" + list + ")";
                return null;
            }
            if (used.Count == 0)
            {
                problem = "it must read one of this agent's data sources: " + string.Join(", ", views.Select(x => x.Name));
                return null;
            }

            // A view named with its schema ("dbo.X") would get past the company lock: the schema is dropped. Any other word
            // in front of a view's name is refused.
            foreach (View v in used)
            {
                var prefix = new Regex(@"(\[\s*" + Regex.Escape(v.Schema) + @"\s*\]|\b" + Regex.Escape(v.Schema) + @"\b)\s*\.\s*(?=\[\s*" + Regex.Escape(v.Name) +
                                       @"\s*\]|\b" + Regex.Escape(v.Name) + @"\b)", RegexOptions.IgnoreCase);
                parts = parts.Select(p => p.Key ? p : new KeyValuePair<bool, string>(false, prefix.Replace(p.Value, ""))).ToList();
            }
            code = CodeOf(parts);
            foreach (View v in used)
            {
                if (Regex.IsMatch(code, @"\.\s*(\[\s*" + Regex.Escape(v.Name) + @"\s*\]|\b" + Regex.Escape(v.Name) + @"\b)", RegexOptions.IgnoreCase))
                {
                    problem = "write " + v.Name + " by its name alone, with nothing in front of it";
                    return null;
                }
            }

            // The company lock: each view it reads becomes itself, filtered on the user's company.
            string comp = compCode.Trim().Replace("'", "''");
            string locks = string.Join(", ", used.Select(v => "[" + v.Name + "] AS (SELECT * FROM [" + v.Schema + "].[" + v.Name + "] WHERE [COMP_CODE] = N'" + comp + "')"));
            string run = string.Concat(parts.Select(p => p.Value)).Trim();
            Match with = Regex.Match(run, @"^WITH\b", RegexOptions.IgnoreCase);
            string final = with.Success ? "WITH " + locks + ", " + run.Substring(with.Length).TrimStart() : "WITH " + locks + " " + run;
            List<KeyValuePair<bool, string>> check = Split(final, out problem);
            if (check == null || !AzureSearchPlugins.SQLPlugin.IsSafeSelectQuery(CodeOf(check)))
            {
                problem = problem ?? "it could not be locked to the user's company";
                return null;
            }
            return final;
        }

        // The query in pieces: code, and texts in single quotes ('...', '' inside), in order. Brackets are names and stay in
        // the code whole. Refused (null): comments and "double-quoted" names - words could hide in them - and an open quote.
        static List<KeyValuePair<bool, string>> Split(string q, out string problem)
        {
            problem = null;
            var parts = new List<KeyValuePair<bool, string>>();
            var code = new StringBuilder();
            int i = 0;
            while (i < q.Length)
            {
                char c = q[i];
                if (c == '\'')
                {
                    if (code.Length > 0) { parts.Add(new KeyValuePair<bool, string>(false, code.ToString())); code.Clear(); }
                    var text = new StringBuilder("'");
                    int j = i + 1;
                    bool closed = false;
                    while (j < q.Length)
                    {
                        if (q[j] == '\'')
                        {
                            if (j + 1 < q.Length && q[j + 1] == '\'') { text.Append("''"); j += 2; continue; }
                            text.Append('\'');
                            j++;
                            closed = true;
                            break;
                        }
                        text.Append(q[j]);
                        j++;
                    }
                    if (!closed) { problem = "a text in quotes is not closed"; return null; }
                    parts.Add(new KeyValuePair<bool, string>(true, text.ToString()));
                    i = j;
                    continue;
                }
                if (c == '[')
                {
                    int j = i + 1;
                    bool closed = false;
                    while (j < q.Length)
                    {
                        if (q[j] == ']')
                        {
                            if (j + 1 < q.Length && q[j + 1] == ']') { j += 2; continue; }
                            closed = true;
                            break;
                        }
                        j++;
                    }
                    if (!closed) { problem = "a [name] is not closed"; return null; }
                    code.Append(q, i, j - i + 1);
                    i = j + 1;
                    continue;
                }
                if ((c == '-' && i + 1 < q.Length && q[i + 1] == '-') || (c == '/' && i + 1 < q.Length && q[i + 1] == '*'))
                {
                    problem = "no comments in the query";
                    return null;
                }
                if (c == '"')
                {
                    problem = "no double quotes: write names plainly or in [brackets], and texts in 'single quotes'";
                    return null;
                }
                code.Append(c);
                i++;
            }
            if (code.Length > 0) parts.Add(new KeyValuePair<bool, string>(false, code.ToString()));
            return parts;
        }

        // The code with every text in quotes emptied: what the checks read.
        static string CodeOf(List<KeyValuePair<bool, string>> parts)
        {
            return string.Concat(parts.Select(p => p.Key ? "''" : p.Value));
        }

        /// <summary>Runs a prepared query: at most maxRows rows (cut = there were more), values as JSON - dates as dates,
        /// numbers as numbers, yes/no as Yes/No; a column without a name is Column1, Column2... and a repeated name gets _2.</summary>
        public static JArray Run(string connectionString, string sql, int maxRows, out bool cut)
        {
            cut = false;
            var rows = new JArray();
            using (var cn = new System.Data.SqlClient.SqlConnection(connectionString))
            using (var cmd = new System.Data.SqlClient.SqlCommand(sql, cn) { CommandTimeout = TimeoutSeconds })
            {
                cn.Open();
                using (System.Data.SqlClient.SqlDataReader rd = cmd.ExecuteReader(System.Data.CommandBehavior.SingleResult))
                {
                    var names = new string[rd.FieldCount];
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < rd.FieldCount; i++)
                    {
                        string n = (rd.GetName(i) ?? "").Trim();
                        if (n.Length == 0) n = "Column" + (i + 1);
                        string u = n;
                        for (int k = 2; !seen.Add(u); k++) u = n + "_" + k;
                        names[i] = u;
                    }
                    while (rd.Read())
                    {
                        if (rows.Count >= maxRows)
                        {
                            cut = true;
                            cmd.Cancel();
                            break;
                        }
                        var o = new JObject();
                        for (int i = 0; i < names.Length; i++) o[names[i]] = rd.IsDBNull(i) ? JValue.CreateNull() : ValueOf(rd.GetValue(i));
                        rows.Add(o);
                    }
                }
            }
            return rows;
        }

        static JToken ValueOf(object v)
        {
            if (v is DateTime) return new JValue((DateTime)v);
            if (v is DateTimeOffset) return new JValue(((DateTimeOffset)v).DateTime);
            if (v is decimal || v is double || v is float || v is int || v is long || v is short || v is byte) return new JValue(v);
            if (v is bool) return new JValue((bool)v ? "Yes" : "No");
            if (v is byte[]) return new JValue("(binary)");
            return new JValue(Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        static readonly object NamesGate = new object();
        static HashSet<string> _names;
        static string _namesFor;
        static DateTime _namesAt;

        /// <summary>Every name a query could read besides the views: the database's tables, views, functions, procedures and
        /// synonyms, and the old system views (sysobjects...) - read once per 10 minutes.</summary>
        public static HashSet<string> ObjectNames(string connectionString)
        {
            lock (NamesGate)
            {
                if (_names != null && _namesFor == connectionString && DateTime.UtcNow - _namesAt < TimeSpan.FromMinutes(10)) return _names;
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            const string sql = "SELECT name FROM sys.all_objects WHERE (schema_id NOT IN (SCHEMA_ID('sys'), SCHEMA_ID('INFORMATION_SCHEMA')) AND " +
                               "type IN ('U','V','IF','TF','FN','FS','FT','SN','P','PC','X','AF','S','IT','SO')) OR (schema_id = SCHEMA_ID('sys') AND name LIKE 'sys%')";
            using (var cn = new System.Data.SqlClient.SqlConnection(connectionString))
            using (var cmd = new System.Data.SqlClient.SqlCommand(sql, cn) { CommandTimeout = TimeoutSeconds })
            {
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                {
                    while (rd.Read()) names.Add(rd.GetString(0));
                }
            }
            lock (NamesGate)
            {
                _names = names;
                _namesFor = connectionString;
                _namesAt = DateTime.UtcNow;
            }
            return names;
        }
    }
}

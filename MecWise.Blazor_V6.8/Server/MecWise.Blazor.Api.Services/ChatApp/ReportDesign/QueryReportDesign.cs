// The Adhoc Query lightbulb's AI report in the house design (19-Nov-2026, the user's request: an API from the Report Design
// agent's code that puts its design on that report, and a popup on the page that previews it). The lightbulb ("Generate Report
// with AI Assistant": EPFV6_BRWS_QUERY and its AI helper) stores a RUN - the query's rows as text (DDM_QUERY_GEN_RPT_TRNS,
// COL_1..COL_50), its columns, and the AI's plan with the numbers worked out from it (DDM_QUERY_AI_RPT, _ATTR) - which one
// plain template prints (DDM-QUERY-AI-RPT.repx). This draws the same run in a Report Design agent's design - look, main colour,
// font, logo - with DataReportBuilder, the drawing the agent uses for its own reports made from data. No AI here: the rows and
// the plan are the lightbulb's, and every number in a summary box is the one the plain report prints. What the drawing can't
// show - the form and header-with-lines layouts, single-value fields, more than its limits - stays plain, with the reason (the
// user's choices, 19-Nov-2026). The page's popup gets page pictures, the PDF and the .repx in any of the four looks, and today's
// plain report beside them (AIPAL_QUERY_REPORT, below).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DevExpress.XtraReports.UI;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Api.Services.AzureSearchPlugins;
using MecWise.Blazor.Api.Services.ReportDesign;
using MecWise.Blazor.Common;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ReportDesign
{
    /// <summary>Why the lightbulb's report can't be shown, as a sentence for the user (not found, rows cleared ...).</summary>
    public sealed class QueryReportException : Exception
    {
        public QueryReportException(string message) : base(message) { }
    }

    public static class QueryReportDesign
    {
        public const string PlainReportId = "DDM-QUERY-AI-RPT";
        public const string PlainReportFile = "DDM-QUERY-AI-RPT.repx";
        /// <summary>The pictures' resolution: an A4 page about 900 px wide, as in the chat's report cards.</summary>
        public const int Dpi = 110;
        const int PlainEdge = 1286;                     // the plain PDF's pages drawn as big as the designed ones (A4's long edge at 110 dpi)
        /// <summary>The look of a report the AI drew by copying the agent's saved design template (round 2, 19-Nov-2026).</summary>
        public const string TemplateLook = "template";
        const int MaxDrawings = 6, MaxPlains = 4;       // kept for a while: another page, a download or a look switched back is quick
        static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(20);
        const string NotFound = "That report wasn't found. Click the lightbulb again to make it afresh.";
        const string RowsGone = "This report's rows aren't kept any more (the lightbulb clears them after a day). Click the lightbulb again to make it afresh.";

        /// <summary>A column of the run: its place (COL_n), its field in the drawn report, title, the query's type and how it prints.</summary>
        public sealed class RunColumn
        {
            public int Order;
            public string Field, Caption, Type;
            public string Kind = "text";
        }

        /// <summary>A lightbulb run as stored. Rows are read only to draw it (LoadRows): values back as numbers and dates.</summary>
        public sealed class Run
        {
            public string CompCode, RunNo, Title, By;
            public DateTime When;
            public int RowCount;
            public List<RunColumn> Columns = new List<RunColumn>();
            public JObject Plan;                        // the AI's answer: layout_type, sections, attributes, grid
            public JArray Attrs = new JArray();         // the numbers the lightbulb worked out from it
            public JArray Rows;
            /// <summary>Print (25-Nov-2026): the lightbulb's AI didn't answer, so Plan is the program's own (ProgramPlan).</summary>
            public bool ByProgram;
        }

        // ------------------------------------------------------------------------------------------------ reading the run
        /// <summary>The user's own run in their company - anyone else's reads as not found (QueryReportException).</summary>
        public static Run ReadRun(DBHelper db, string compCode, string userId, string runNo)
        {
            runNo = (runNo ?? "").Trim();
            if (!Regex.IsMatch(runNo, "^[0-9A-Za-z]{1,10}$")) throw new QueryReportException(NotFound);
            JToken head = First(db.GetRows("SELECT RPT_TITLE, TIME_LOG, USER_LOG FROM SV_DDM_QUERY_GEN_RPT WHERE COMP_CODE = %s AND RPT_RUN_NO = %s", compCode, runNo));
            if (head == null || !string.Equals(head["USER_LOG"].ToStr().Trim(), (userId ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                throw new QueryReportException(NotFound);

            var run = new Run
            {
                CompCode = compCode, RunNo = runNo,
                Title = DataReportPlan.Clean(head["RPT_TITLE"].ToStr()),
                By = head["USER_LOG"].ToStr().Trim(),
                When = DateOf(head["TIME_LOG"]) ?? DateTime.Now
            };
            JToken ai = First(db.GetRows("SELECT TOP 1 AI_RESPONSE FROM SV_DDM_QUERY_AI_RPT WHERE COMP_CODE = %s AND RPT_RUN_NO = %s ORDER BY TIME_LOG DESC", compCode, runNo));
            try
            {
                run.Plan = ai == null ? null : JObject.Parse(ai["AI_RESPONSE"].ToStr());
            }
            catch (Exception)
            {
                run.Plan = null;
            }
            run.Attrs = db.GetRows("SELECT SECTION_ORDER, DISPLAY_SEQ, ATTR_LABEL, ATTR_VALUE FROM SV_DDM_QUERY_AI_RPT_ATTR WHERE COMP_CODE = %s AND RPT_RUN_NO = %s",
                                   compCode, runNo) ?? new JArray();

            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            JArray cols = db.GetRows("SELECT COL_NAME, COL_CAPTION, COL_ORDER, COL_TYPE FROM SV_DDM_QUERY_GEN_RPT_COLUMNS WHERE COMP_CODE = %s AND RPT_RUN_NO = %s ORDER BY COL_ORDER",
                                     compCode, runNo) ?? new JArray();
            foreach (JToken c in cols)
            {
                int order = c["COL_ORDER"].ToInt();
                if (order < 1) continue;
                string name = c["COL_NAME"].ToStr().Trim();
                // the field's name inside the .repx: the query's own column name when it is a plain one
                string field = Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]{0,59}$") ? name : "COL_" + order;
                for (int i = 2; !taken.Add(field); i++) field = "COL_" + order + "_" + i;
                string caption = DataReportPlan.Clean(c["COL_CAPTION"].ToStr());
                run.Columns.Add(new RunColumn
                {
                    Order = order, Field = field,
                    Caption = caption.Length > 0 ? caption : DataReportPlan.Pretty(name),
                    Type = c["COL_TYPE"].ToStr().Trim().ToLowerInvariant()
                });
            }
            JToken n = First(db.GetRows("SELECT COUNT(*) AS N FROM SV_DDM_QUERY_GEN_RPT_TRNS WHERE COMP_CODE = %s AND RPT_RUN_NO = %s", compCode, runNo));
            run.RowCount = n == null ? 0 : n["N"].ToInt();
            return run;
        }

        static readonly string[] DateFormats = { "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss.fffffff", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" };

        /// <summary>The rows, each column's values back as what they were before the lightbulb wrote them as text: a number
        /// column as numbers, a date column as dates (CONVERT style 121) - else text, as stored.</summary>
        public static void LoadRows(DBHelper db, Run run)
        {
            List<RunColumn> cols = run.Columns.Where(c => c.Order <= 50).ToList();     // the table keeps COL_1..COL_50
            string select = string.Concat(cols.Select(c => ", COL_" + c.Order));
            JArray raw = db.GetRows("SELECT LINE_NO" + select + " FROM SV_DDM_QUERY_GEN_RPT_TRNS WHERE COMP_CODE = %s AND RPT_RUN_NO = %s ORDER BY LINE_NO",
                                    run.CompCode, run.RunNo) ?? new JArray();
            var rows = new List<JObject>();
            foreach (JToken r in raw) rows.Add(new JObject());
            foreach (RunColumn c in cols) Fill(raw, rows, c);
            var all = new JArray();
            foreach (JObject r in rows) all.Add(r);
            run.Rows = all;
        }

        static void Fill(JArray raw, List<JObject> rows, RunColumn c)
        {
            string src = "COL_" + c.Order;
            var texts = new List<string>(raw.Count);
            foreach (JToken r in raw)
            {
                JToken v = r[src];
                texts.Add(v == null || v.Type == JTokenType.Null ? null : v.ToString());
            }
            bool any = texts.Any(t => !string.IsNullOrWhiteSpace(t));

            if (c.Type == "number" && any)
            {
                var nums = new decimal?[texts.Count];
                bool ok = true, cents = false;
                for (int i = 0; i < texts.Count && ok; i++)
                {
                    if (string.IsNullOrWhiteSpace(texts[i])) continue;
                    decimal d;
                    if (!decimal.TryParse(texts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) { ok = false; continue; }
                    d = d / 1.000000000000000000000000000000000m;          // no trailing zeros: "12.5000" -> 12.5
                    nums[i] = d;
                    if (d != decimal.Truncate(d)) cents = true;
                }
                if (ok)
                {
                    c.Kind = cents ? "amount" : "number";
                    for (int i = 0; i < rows.Count; i++) rows[i][c.Field] = nums[i].HasValue ? new JValue(nums[i].Value) : JValue.CreateNull();
                    return;
                }
            }
            if ((c.Type.Contains("date") || c.Type.Contains("time")) && any)
            {
                var dates = new DateTime?[texts.Count];
                bool ok = true, clock = false;
                for (int i = 0; i < texts.Count && ok; i++)
                {
                    if (string.IsNullOrWhiteSpace(texts[i])) continue;
                    DateTime d;
                    if (!DateTime.TryParseExact(texts[i].Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { ok = false; continue; }
                    dates[i] = d;
                    if (d.TimeOfDay != TimeSpan.Zero) clock = true;
                }
                if (ok)
                {
                    // dates print as 01-Jan-2026; a column with times of day keeps them, as text
                    c.Kind = clock ? "text" : "date";
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (!dates[i].HasValue) rows[i][c.Field] = JValue.CreateNull();
                        else if (clock) rows[i][c.Field] = new JValue(dates[i].Value.ToString("dd-MMM-yyyy hh:mm tt", CultureInfo.InvariantCulture));
                        else rows[i][c.Field] = new JValue(dates[i].Value);
                    }
                    return;
                }
            }
            c.Kind = "text";
            for (int i = 0; i < rows.Count; i++) rows[i][c.Field] = texts[i] == null ? JValue.CreateNull() : new JValue(texts[i]);
        }

        // ------------------------------------------------------------------------------------------------ the plan
        /// <summary>
        /// The AI's plan for the run as a plan for DataReportBuilder - or null, with why the report stays plain (a phrase:
        /// "the AI laid it out as a form ..."). Its attributes, in the order the plain report prints them (section by
        /// section, only the sections the plan names): COUNT_ALL and COUNT_DISTINCT become summary boxes holding the
        /// lightbulb's own numbers, SUM a total under its column in the list's Total row (a box on a details page), COUNT_EACH a
        /// count table at the end; FLAT (a single value) is a box too in a list when every record has that value, and on the
        /// form layout (one record) FLAT values make a details page by section. Not drawn yet: the header-with-lines layout,
        /// and more columns, rows, boxes or tables than the drawing takes.
        /// </summary>
        public static DataReportPlan PlanFor(Run run, out string plain)
        {
            plain = null;
            JObject ai = run.Plan;
            if (ai == null) { plain = "the AI's plan for it couldn't be read"; return null; }
            string layout = ai["layout_type"].ToStr().Trim().ToUpperInvariant();
            // one record's details (19-Nov-2026, the user: "sure"): a details page; header-with-lines stays plain for now
            bool form = layout == "SINGLE_FORM";
            if (layout == "MASTER_DETAIL") { plain = "the AI laid it out as a header with lines (like a leave form), which the design can't draw yet"; return null; }
            if (!form && layout != "LISTING") { plain = "the AI's layout for it isn't one the design draws"; return null; }
            if (run.Columns.Count == 0) { plain = "it has no columns"; return null; }
            if (form && run.RowCount == 0) { plain = "it has no record to show"; return null; }
            if (!form && run.Columns.Count > DataReportPlan.MaxColumns)
            {
                plain = run.Columns.Count + " columns: the design fits up to " + DataReportPlan.MaxColumns;
                return null;
            }
            if (!form && run.RowCount > DataReportBuilder.MaxRows)
            {
                plain = run.RowCount.ToString("N0") + " records: the design fits up to " + DataReportBuilder.MaxRows.ToString("N0");
                return null;
            }

            string title = run.Title.Length > 0 ? run.Title : "Report";
            string list = DataReportPlan.Clean(ai["grid"]?["grid_name"].ToStr());
            var plan = new DataReportPlan
            {
                Title = title.Length > 90 ? title.Substring(0, 90) : title,
                ListTitle = list.Length == 0 ? "Details" : list.Length > 60 ? list.Substring(0, 60) : list
            };
            foreach (RunColumn c in run.Columns) plan.Columns.Add(new DataReportColumn { Field = c.Field, Caption = c.Caption, Kind = c.Kind ?? "text" });

            JArray sections = ai["sections"] as JArray ?? new JArray();
            JArray attributes = ai["attributes"] as JArray ?? new JArray();
            var names = new Dictionary<int, string>();
            foreach (JToken s in sections)
            {
                int id = s["section_id"].ToInt();
                if (!names.ContainsKey(id)) names[id] = DataReportPlan.Clean(s["section_name"].ToStr());
            }
            foreach (int id in names.Keys.OrderBy(i => i))
            {
                foreach (JToken a in attributes.Where(x => x["section_id"].ToInt() == id).OrderBy(x => x["attribute_order"].ToInt()))
                {
                    string type = a["attribute_type"].ToStr().Trim().ToUpperInvariant();
                    string label = DataReportPlan.Clean(a["attribute_name"].ToStr());
                    int order = a["attribute_order"].ToInt();
                    RunColumn col = ColumnOf(run, a["attribute_col_name"].ToStr());
                    switch (type)
                    {
                        case "COUNT_ALL":
                            plan.Totals.Add(new DataReportTotal { Kind = "count", Label = label.Length > 0 ? label : "Records", Value = Stored(run, id, order, label, null) });
                            break;
                        case "COUNT_DISTINCT":
                        case "SUM":
                            if (col == null) break;             // the plain report has no number for it either
                            // a column added up, in a list: its total under it, in the list's Total row (20-Nov-2026, the user's
                            // OK: the leave report sums 11 columns, far too many for boxes)
                            if (type == "SUM" && !form)
                            {
                                DataReportColumn listed = plan.Columns.FirstOrDefault(c => c.Field == col.Field);
                                if (listed != null)
                                {
                                    listed.Total = Stored(run, id, order, label, col);
                                    break;
                                }
                            }
                            plan.Totals.Add(new DataReportTotal
                            {
                                Kind = type == "SUM" ? "sum" : "distinct", Field = col.Field, Label = label.Length > 0 ? label : col.Caption,
                                Value = Stored(run, id, order, label, type == "SUM" ? col : null)
                            });
                            break;
                        case "COUNT_EACH":
                            if (col == null) break;
                            plan.Breakdowns.Add(new DataReportBreakdown { Field = col.Field, Label = label.Length > 0 ? label : "By " + col.Caption });
                            break;
                        case "FLAT":
                            if (col == null) break;
                            if (form) plan.Fields.Add(new DataReportField { Section = names[id], Label = label.Length > 0 ? label : col.Caption, Field = col.Field });
                            // one value in a list ("Company Code: SDA" in the summary): a box, as the plain report lists it (19-Nov-2026) -
                            // only when every record has that value (20-Nov-2026, the user's OK: the leave report's "Organizational Unit
                            // 0021" was the first employee's, printed as if it were everyone's). The quick check, before the rows are
                            // read, leaves it to the second one.
                            else if (run.Rows != null && SameOnEveryRow(run, col))
                            {
                                // written as the list prints it (a date as 01-Jan-2099, not the stored "2099-01-01 00:00:00.000");
                                // blank on every record = nothing to show
                                string value = ListedValue(run, col);
                                if (value.Length > 0) plan.Totals.Add(new DataReportTotal { Kind = "value", Field = col.Field, Label = label.Length > 0 ? label : col.Caption, Value = value });
                            }
                            break;
                    }
                }
            }
            // a details page the AI gave no fields: every column, under one caption
            if (form && plan.Fields.Count == 0)
                foreach (RunColumn c in run.Columns) plan.Fields.Add(new DataReportField { Section = "Details", Label = c.Caption, Field = c.Field });
            if (plan.Totals.Count > DataReportPlan.MaxTotals)
            {
                plain = plan.Totals.Count + " summary boxes: the design fits up to " + DataReportPlan.MaxTotals;
                return null;
            }
            if (plan.Breakdowns.Count > DataReportPlan.MaxBreakdowns)
            {
                plain = plan.Breakdowns.Count + " count tables: the design fits up to " + DataReportPlan.MaxBreakdowns;
                return null;
            }
            return plan;
        }

        // Whether every record has the same value in the column (a blank counts as a value), letter case aside as the database
        // has it: Employee Profile Testing's 959 rows say "SDA", a few of them "sda".
        static bool SameOnEveryRow(Run run, RunColumn col)
        {
            string seen = null;
            foreach (JToken r in run.Rows)
            {
                JToken v = r[col.Field];
                string s = v == null || v.Type == JTokenType.Null ? "" : Convert.ToString(((JValue)v).Value, CultureInfo.InvariantCulture).Trim();
                if (seen == null) seen = s;
                else if (!string.Equals(s, seen, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return seen != null;
        }

        // A column's value on the first record as the list prints it: a date as 01-Jan-2026, a number with its separators, a
        // text as it is (a code keeps its leading zeros); "" when blank.
        static string ListedValue(Run run, RunColumn col)
        {
            JToken v = run.Rows == null ? null : run.Rows.FirstOrDefault()?[col.Field];
            if (v == null || v.Type == JTokenType.Null) return "";
            if (v.Type == JTokenType.Date) return ((DateTime)v).ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
            if ((v.Type == JTokenType.Float || v.Type == JTokenType.Integer) && (col.Kind == "number" || col.Kind == "amount"))
                return Convert.ToDecimal(((JValue)v).Value, CultureInfo.InvariantCulture).ToString(col.Kind == "amount" ? "#,##0.00" : "#,##0", CultureInfo.InvariantCulture);
            return Convert.ToString(((JValue)v).Value, CultureInfo.InvariantCulture).Trim();
        }

        static RunColumn ColumnOf(Run run, string col)
        {
            Match m = Regex.Match((col ?? "").Trim(), "^COL_([0-9]{1,2})$", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return run.Columns.FirstOrDefault(c => c.Order == n);
        }

        // The value the lightbulb worked out for an attribute (its SQL, as the plain report prints it), written for a box or
        // a column's total: numbers with thousands separators.
        static string Stored(Run run, int section, int order, string label, RunColumn sumOf)
        {
            JToken a = run.Attrs.FirstOrDefault(x => x["SECTION_ORDER"].ToInt() == section && x["DISPLAY_SEQ"].ToInt() == order &&
                                                     string.Equals(DataReportPlan.Clean(x["ATTR_LABEL"].ToStr()), label, StringComparison.OrdinalIgnoreCase));
            if (a == null) return null;
            string v = a["ATTR_VALUE"].ToStr().Trim();
            decimal d;
            if (!decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return v.Length > 0 ? v : null;
            bool cents = d != decimal.Truncate(d) || (sumOf != null && sumOf.Kind == "amount");
            return d.ToString(cents ? "#,##0.00" : "#,##0", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------------------------------------ the drawing
        sealed class Drawn
        {
            public string Key, Title;
            public byte[] Repx, First;
            public XtraReport Report;                   // opened back from Repx, as anyone opening the file gets it; its pages made
            public int Pages, Records;
            public DataReportPlan Plan;
            public JArray Rows;                         // the rows it was drawn from: the charts count them (20-Nov-2026)
            public string Note;                         // the template's place, when it couldn't be copied: why, and which look it is instead
            public bool Ai, Template;                   // the AI copied the agent's design template / it is the template's place
            public DateTime Used;
            public readonly object Gate = new object();
        }

        // A design template being copied (round 2): it runs in the background - a minute or more, longer than a request may
        // take - and the page asks again until it is done.
        sealed class Pending
        {
            public string Title;
            public int Records;
        }

        static readonly object CacheGate = new object();
        static readonly List<Drawn> Drawings = new List<Drawn>();
        static readonly Dictionary<string, Pending> Making = new Dictionary<string, Pending>();
        static readonly Dictionary<string, string> Failed = new Dictionary<string, string>();
        static readonly TimeSpan TemplateKeepFor = TimeSpan.FromMinutes(60);   // a copied template cost the AI: kept longer

        /// <summary>The look the popup opens in: the agent's saved design template when it has one (copied by the AI), else
        /// its preset look.</summary>
        public static string AgentLook(ReportStyle style)
        {
            return style.TemplateJpeg != null ? TemplateLook : ReportLooks.Normalise(style.Look) ?? ReportLooks.Default;
        }

        // The look asked for, as one this agent can draw: "template" only when it has one; anything unknown = its own.
        static string LookFor(ReportStyle style, string asked)
        {
            string a = (asked ?? "").Trim().ToLowerInvariant();
            if (a == TemplateLook) return AgentLook(style);
            return ReportLooks.Normalise(a) ?? AgentLook(style);
        }

        static string KeyOf(string compCode, string userId, string runNo, string agentKey, ReportStyle style, string look)
        {
            return string.Join("|", compCode, userId, runNo, agentKey, StyleKey(style), look).ToUpperInvariant();
        }

        static Drawn Cached(string key)
        {
            lock (CacheGate)
            {
                Drawings.RemoveAll(x => DateTime.Now - x.Used > (x.Template ? TemplateKeepFor : KeepFor));
                Drawn had = Drawings.FirstOrDefault(x => x.Key == key);
                if (had != null) had.Used = DateTime.Now;
                return had;
            }
        }

        static void Keep(Drawn d)
        {
            lock (CacheGate)
            {
                Drawings.RemoveAll(x => x.Key == d.Key);
                Drawings.Add(d);
                // past the limit the least used goes - a copied template last (not disposed here: a page may be drawing from it)
                while (Drawings.Count > MaxDrawings)
                    Drawings.Remove(Drawings.Where(x => !x.Template).OrderBy(x => x.Used).FirstOrDefault() ?? Drawings.OrderBy(x => x.Used).First());
            }
        }

        // The run with its rows and the plan for it, or null with why it stays plain (run: for its title either way).
        static DataReportPlan Ready(DBHelper db, string compCode, string userId, string runNo, out Run run, out string plain)
        {
            return Ready(db, compCode, userId, runNo, false, out run, out plain);
        }

        // rules (Print, 25-Nov-2026): a run the lightbulb's AI gave no plan - it didn't answer - gets the program's own
        static DataReportPlan Ready(DBHelper db, string compCode, string userId, string runNo, bool rules, out Run run, out string plain)
        {
            run = ReadRun(db, compCode, userId, runNo);
            bool program = rules && run.Plan == null;
            plain = null;
            if (!program && PlanFor(run, out plain) == null) return null;   // the quick check, before the rows are read
            if (run.RowCount == 0 && DateTime.Now - run.When > TimeSpan.FromHours(20)) throw new QueryReportException(RowsGone);
            LoadRows(db, run);
            if (program) ProgramPlan(db, run);
            return PlanFor(run, out plain);                             // again, now the columns' kinds are known
        }

        // The run drawn in a preset look, as a saved .repx.
        static byte[] Draw(Run run, DataReportPlan plan, ReportStyle style, string look)
        {
            JArray rows = run.Rows;
            if (plan.IsDetailsPage && rows.Count > 1) rows = new JArray(rows.First());     // the plain report shows the first record too
            XtraReport made = DataReportBuilder.Build(rows, plan, StyleIn(style, look), run.By, run.When, false);
            try
            {
                return ReportDesigner.Save(made);
            }
            finally
            {
                made.Dispose();
            }
        }

        // A .repx opened back as anyone opening the file gets it, its pages made; null when its rows aren't inside it.
        static Drawn Finish(string key, DataReportPlan plan, byte[] repx)
        {
            XtraReport back = ReportDesigner.Open(repx, ReportDesigner.SiteReportFolders());
            int records = ReportDesigner.OwnDataRecords(back);
            if (records < 0) return null;
            int pages;
            ReportDesigner.RenderPreview(back, out pages, Dpi);         // makes its pages, the chat's way
            byte[] first = DataReportBuilder.PagePng(back, 1, Dpi);     // page 1 drawn like every other page (no frame)
            return new Drawn { Key = key, Title = plan.Title, Repx = repx, First = first, Report = back, Pages = pages, Records = records, Plan = plan, Used = DateTime.Now };
        }

        /// <summary>The run drawn in the agent's design and a preset look, or null with why it stays plain (head: the run, for
        /// its title). Kept for a while per user, run, agent, design and look.</summary>
        static Drawn Drawing(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look, out string plain, out Run head)
        {
            return Drawing(db, compCode, userId, runNo, style, agentKey, look, false, out plain, out head);
        }

        // rules: Print's run whose lightbulb AI didn't answer - drawn with the program's own plan, kept apart
        static Drawn Drawing(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look, bool rules,
                             out string plain, out Run head)
        {
            plain = null;
            head = null;
            string key = KeyOf(compCode, userId, runNo, agentKey, style, look) + (rules ? ProgramKey : "");
            Drawn had = Cached(key);
            if (had != null) return had;
            Run run;
            DataReportPlan plan = Ready(db, compCode, userId, runNo, rules, out run, out plain);
            head = run;
            if (plan == null) return null;
            Drawn d = Finish(key, plan, Draw(run, plan, style, look));
            if (d == null) throw new Exception("the rows could not be kept inside the report");
            d.Rows = run.Rows;
            Keep(d);
            return d;
        }

        /// <summary>
        /// The run with the agent's saved design template copied onto it by the AI (round 2): null while that runs in the
        /// background (working), or with why it stays plain, or when it failed (failed: the message, said once). The run's
        /// rows are read here, on the page's request; copier() reads the agent's AI model then too.
        /// </summary>
        static Drawn TemplateDrawing(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey,
                                     Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier,
                                     out string plain, out Run head, out bool working, out string failed)
        {
            return TemplateDrawing(db, compCode, userId, runNo, style, agentKey, copier, false, out plain, out head, out working, out failed);
        }

        static Drawn TemplateDrawing(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey,
                                     Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier, bool rules,
                                     out string plain, out Run head, out bool working, out string failed)
        {
            plain = null;
            head = null;
            working = false;
            failed = null;
            string key = KeyOf(compCode, userId, runNo, agentKey, style, TemplateLook) + (rules ? ProgramKey : "");
            Drawn had = Cached(key);
            if (had != null) return had;
            lock (CacheGate)
            {
                Pending p;
                if (Making.TryGetValue(key, out p))
                {
                    working = true;
                    head = new Run { Title = p.Title, RowCount = p.Records };
                    return null;
                }
                string f;
                if (Failed.TryGetValue(key, out f))
                {
                    Failed.Remove(key);                                 // said once; the next ask starts again
                    failed = f;
                    return null;
                }
            }
            Run run;
            DataReportPlan plan = Ready(db, compCode, userId, runNo, rules, out run, out plain);
            head = run;
            if (plan == null) return null;
            Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>> copy = copier();
            lock (CacheGate)
            {
                if (!Making.ContainsKey(key) && !Drawings.Any(x => x.Key == key))
                {
                    Making[key] = new Pending { Title = plan.Title, Records = run.RowCount };
                    Task.Run(() => MakeTemplateAsync(key, run, plan, style, copy));     // off the request: no request context to come back to
                }
            }
            working = true;
            return null;
        }

        // The background part: the house look drawn, the AI copies the template onto it, the result kept. A copy that fails
        // keeps the house look in the template's place, with why (so the AI isn't asked again for this report).
        static async Task MakeTemplateAsync(string key, Run run, DataReportPlan plan, ReportStyle style, Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>> copy)
        {
            try
            {
                string baseLook = ReportLooks.Normalise(style.Look) ?? ReportLooks.Default;
                byte[] baseRepx = Draw(run, plan, style, baseLook);
                ReportDesignPlugin.TemplateCopy c;
                try
                {
                    c = await copy(FileName(plan.Title) + ".repx", baseRepx).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    c = new ReportDesignPlugin.TemplateCopy { Problem = Short(ex.Message) };
                }
                Drawn d = c != null && c.Repx != null ? Finish(key, plan, c.Repx) : null;
                if (d != null) d.Ai = true;
                else
                {
                    d = Finish(key, plan, baseRepx);
                    if (d == null) throw new Exception("the rows could not be kept inside the report");
                    string why = c != null && c.Repx != null ? "its rows weren't kept" : c?.Problem ?? "no answer from the AI";
                    d.Note = "The design template couldn't be copied this time (" + why.TrimEnd('.') + "), so this is the agent's " + ReportLooks.Name(baseLook) + " look.";
                }
                d.Rows = run.Rows;
                d.Template = true;
                Keep(d);
            }
            catch (Exception ex)
            {
                lock (CacheGate) Failed[key] = "The report could not be drawn (" + Short(ex.Message) + "). Try again in a moment.";
            }
            finally
            {
                lock (CacheGate) Making.Remove(key);
            }
        }

        static string Short(string s)
        {
            s = Regex.Replace(s ?? "", "\\s+", " ").Trim();
            return s.Length > 160 ? s.Substring(0, 160) + "..." : s;
        }

        static string StyleKey(ReportStyle s)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] text = Encoding.UTF8.GetBytes((s.MainColour ?? "") + "|" + (s.Font ?? ""));
                byte[] logo = s.Logo ?? new byte[0];
                byte[] all = new byte[text.Length + logo.Length];
                Buffer.BlockCopy(text, 0, all, 0, text.Length);
                Buffer.BlockCopy(logo, 0, all, text.Length, logo.Length);
                return string.Concat(sha.ComputeHash(all).Take(6).Select(b => b.ToString("x2")));
            }
        }

        static ReportStyle StyleIn(ReportStyle s, string look)
        {
            return new ReportStyle
            {
                MainColour = s.MainColour, Font = s.Font, Logo = s.Logo, LogoName = s.LogoName, ExtraWishes = s.ExtraWishes,
                TemplateJpeg = s.TemplateJpeg, TemplateName = s.TemplateName, TemplateBy = s.TemplateBy, TemplateOn = s.TemplateOn,
                Look = look
            };
        }

        static string NameOf(string look)
        {
            return look == TemplateLook ? "Template" : ReportLooks.Name(look);
        }

        /// <summary>
        /// A page of the designed report as the popup shows it: { ok, mode: "designed" with png (base64), "working" while the
        /// AI copies the design template (ask again), or "plain" with note (why); title, records, pages, page, look, lookName,
        /// agentName, agentLook, agentLookName, colour, font, logo, template, ai (the AI copied the template), templateNote (it
        /// couldn't: why) }. look "" = the agent's own; "template" = its saved design template (round 2). copier: the AI copy of
        /// the template, made when first needed.
        /// </summary>
        public static JObject Design(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string agentName, string look, int page,
                                     Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier)
        {
            return Design(db, compCode, userId, runNo, style, agentKey, agentName, look, page, copier, null);
        }

        /// <summary>The same, with the charts picked in the popup on page 1 (20-Nov-2026; charts: [{field, kind, colour}], none =
        /// null or empty). The answer also says which charts are on the page (charts) and how many columns can have one
        /// (chartColumns: the count tables' columns; 0 = nothing to chart).</summary>
        public static JObject Design(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string agentName, string look, int page,
                                     Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier, JArray charts)
        {
            string agentLook = AgentLook(style);
            look = LookFor(style, look);
            var result = new JObject
            {
                ["ok"] = true,
                ["agentName"] = agentName ?? "",
                ["agentLook"] = agentLook,
                ["agentLookName"] = NameOf(agentLook),
                ["look"] = look,
                ["lookName"] = NameOf(look),
                ["colour"] = style.MainColour,
                ["font"] = style.Font,
                ["logo"] = style.Logo != null,
                ["template"] = style.TemplateJpeg == null ? null : style.TemplateName
            };
            string plain;
            Run head;
            Drawn d;
            if (look == TemplateLook)
            {
                bool working;
                string failed;
                d = TemplateDrawing(db, compCode, userId, runNo, style, agentKey, copier, out plain, out head, out working, out failed);
                if (failed != null) return new JObject { ["ok"] = false, ["message"] = failed };
                if (d == null && working)
                {
                    result["mode"] = "working";
                    result["title"] = head?.Title ?? "";
                    result["records"] = head?.RowCount ?? 0;
                    return result;
                }
            }
            else d = Drawing(db, compCode, userId, runNo, style, agentKey, look, out plain, out head);
            if (d == null)
            {
                result["mode"] = "plain";
                result["note"] = plain ?? "";
                result["title"] = head?.Title ?? "";
                result["records"] = head?.RowCount ?? 0;
                return result;
            }
            result["chartColumns"] = ChartColumns(d.Plan).Count;
            // the date columns a line can be drawn of (21-Nov-2026); a report with neither has nothing to chart
            result["lineColumns"] = DataReportBuilder.LineColumns(d.Plan, d.Rows).Count;
            // and the number columns a bell curve can be drawn of (30-Nov-2026)
            result["bellColumns"] = DataReportBuilder.BellColumns(d.Plan, d.Rows).Count;
            result["detailsPage"] = d.Plan.IsDetailsPage;
            d = WithCharts(d, charts, style);
            result["charts"] = ChartsJson(d.Plan);
            int p = Math.Max(1, Math.Min(page, d.Pages));
            byte[] png;
            if (p == 1 && d.First != null) png = d.First;
            else
                lock (d.Gate)
                    png = DataReportBuilder.PagePng(d.Report, p, Dpi);
            result["mode"] = "designed";
            result["title"] = d.Title;
            result["records"] = d.Records;
            result["pages"] = d.Pages;
            result["page"] = p;
            result["png"] = Convert.ToBase64String(png);
            result["ai"] = d.Ai;
            if (d.Note != null) result["templateNote"] = d.Note;
            return result;
        }

        /// <summary>The designed report in the look as a file: { ok, fileName, mime, data (base64) }; kind "pdf" or "repx".</summary>
        public static JObject DesignedFile(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look, string kind,
                                           Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier, JArray charts = null)
        {
            look = LookFor(style, look);
            string plain;
            Run head;
            Drawn d;
            if (look == TemplateLook)
            {
                bool working;
                string failed;
                d = TemplateDrawing(db, compCode, userId, runNo, style, agentKey, copier, out plain, out head, out working, out failed);
                if (failed != null) throw new QueryReportException(failed);
                if (d == null && working) throw new QueryReportException("The design template is still being copied. Try again in a moment.");
            }
            else d = Drawing(db, compCode, userId, runNo, style, agentKey, look, out plain, out head);
            if (d == null) throw new QueryReportException("This report is shown plain (" + plain + "): download the plain PDF instead.");
            d = WithCharts(d, charts, style);
            string name = FileName(d.Title) + " - " + NameOf(look);
            if (string.Equals(kind, "repx", StringComparison.OrdinalIgnoreCase))
            {
                // its plan inside (23-Nov-2026, ReportRecipe): uploaded to AI Pal unchanged, it is taken as a report made from data
                Run run = ReadRun(db, compCode, userId, runNo);
                byte[] repx = ReportRecipe.Embed(d.Repx, DataReportBuilder.Kept(d.Plan, run.By, run.When, false), RecipeLook(style, look, d));
                return FileResult(name + ".repx", "application/octet-stream", repx);
            }
            byte[] pdf;
            lock (d.Gate)
                using (var ms = new MemoryStream())
                {
                    d.Report.ExportToPdf(ms);
                    pdf = ms.ToArray();
                }
            return FileResult(name + ".pdf", "application/pdf", pdf);
        }

        // ------------------------------------------------------------------------------------------------ to the AI Pal chat
        /// <summary>The designed report as the popup shows it, for "Change it in AI Pal" (round 3, 19-Nov-2026).</summary>
        public sealed class ChatCopy
        {
            public string Title;
            /// <summary>The look it is in: a preset look, or "template" when the AI copied the agent's design template.</summary>
            public string Look;
            public byte[] Repx;
            /// <summary>Its plan, who made it and when (DataReportBuilder.Kept): another look in the chat draws it again from its rows.</summary>
            public JObject Made;
            public int Records, Pages;
            /// <summary>How many charts are on its page 1 (20-Nov-2026).</summary>
            public int Charts;
            /// <summary>Those charts in words, "By Gender (bars), By Race (pie)" ("" = none) - for the chat (23-Nov-2026).</summary>
            public string ChartsText = "";
        }

        /// <summary>
        /// The run designed in the look the popup shows (the same drawing, kept or drawn again) for the AI Pal chat: null while the
        /// AI still copies the design template (working). A run shown plain has no designed report (QueryReportException).
        /// </summary>
        public static ChatCopy ForChat(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look,
                                       Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier, out bool working)
        {
            return ForChat(db, compCode, userId, runNo, style, agentKey, look, copier, null, out working);
        }

        /// <summary>The same with the charts the popup shows (20-Nov-2026): they go along, and stay through the chat's looks.</summary>
        public static ChatCopy ForChat(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look,
                                       Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier, JArray charts, out bool working)
        {
            working = false;
            look = LookFor(style, look);
            string plain;
            Run head;
            Drawn d;
            if (look == TemplateLook)
            {
                string failed;
                d = TemplateDrawing(db, compCode, userId, runNo, style, agentKey, copier, out plain, out head, out working, out failed);
                if (failed != null) throw new QueryReportException(failed);
                if (d == null && working) return null;
            }
            else d = Drawing(db, compCode, userId, runNo, style, agentKey, look, out plain, out head);
            if (d == null) throw new QueryReportException("This report is shown plain (" + plain + "), so there is no designed report to change in AI Pal.");
            d = WithCharts(d, charts, style);
            Run run = ReadRun(db, compCode, userId, runNo);                 // who made it and when: the "Generated by" line it was drawn with
            return new ChatCopy
            {
                Title = d.Title,
                // a design template that couldn't be copied left the agent's own look in its place
                Look = RecipeLook(style, look, d),
                Repx = d.Repx,
                Made = DataReportBuilder.Kept(d.Plan, run.By, run.When, false),
                Records = d.Records,
                Pages = d.Pages,
                Charts = d.Plan.Charts.Count,
                ChartsText = string.Join(", ", d.Plan.Charts.Select(c => DataReportBuilder.ChartLabel(d.Plan, c) + " (" + KindName(c.Kind).ToLowerInvariant() + ")"))
            };
        }

        // the look a drawing is really in: a design template that couldn't be copied left the agent's own look in its place
        static string RecipeLook(ReportStyle style, string look, Drawn d)
        {
            return look == TemplateLook && !d.Ai ? ReportLooks.Normalise(style.Look) ?? ReportLooks.Default : look;
        }

        // ------------------------------------------------------------------------------------------------ the chat it went to
        // (23-Nov-2026, the user's design in the prototype) "Change it in AI Pal" no longer closes the popup: it waits behind AI
        // Pal, and when AI Pal closes it asks how the chat stands (ChatState). When AI Pal has more than the copy it was handed
        // and its newest version isn't the popup's own as shown now, the popup offers a switch to AI Pal's newest version - its
        // pages and downloads drawn again here from the chat's own record of it, no AI (ChatPage, ChatFile). The popup's look
        // and charts change only its own version; "Send to AI Pal" adds that as the chat's next version.

        /// <summary>What a version from the popup came with: { look, charts: [{ field, kind, colour }] } as the popup sent them.</summary>
        public static JObject LightbulbOf(ReportStyle style, string look, JArray charts)
        {
            var list = new JArray();
            foreach (JToken c in charts ?? new JArray())
            {
                if (!(c is JObject)) continue;
                list.Add(new JObject { ["field"] = (string)c["field"] ?? "", ["kind"] = (string)c["kind"] ?? "", ["colour"] = (string)c["colour"] ?? "" });
            }
            return new JObject { ["look"] = LookFor(style, look), ["charts"] = list };
        }

        static bool SameLightbulb(JObject lb, JObject now)
        {
            if (lb == null || now == null) return false;
            if (!string.Equals((string)lb["look"] ?? "", (string)now["look"] ?? "", StringComparison.OrdinalIgnoreCase)) return false;
            Func<JObject, string> sig = j => string.Join(";", (j["charts"] as JArray ?? new JArray()).Select(c =>
                ((string)c["field"] ?? "").ToUpperInvariant() + ":" + ((string)c["kind"] ?? "") + ":" + ((string)c["colour"] ?? "")));
            return sig(lb) == sig(now);
        }

        /// <summary>The chat's versions of the report the popup handed over (the report of its first version that came from the
        /// popup), oldest first; empty when the chat has none.</summary>
        public static List<ReportVersion> LightbulbVersions(List<ReportVersion> versions)
        {
            ReportVersion handed = (versions ?? new List<ReportVersion>()).FirstOrDefault(v => v.Lightbulb != null);
            if (handed == null) return new List<ReportVersion>();
            return versions.Where(v => string.Equals(v.Report, handed.Report, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>
        /// How the chat stands, for the popup when AI Pal closes: { ok, report, count (its versions there), version (the newest's
        /// number), what (what the newest is), lightbulb (what the newest came with from the popup, or null), ahead (the switch:
        /// AI Pal has more than the copy it was handed and its newest isn't the popup's version as shown now: look, charts) }.
        /// </summary>
        public static JObject ChatState(List<ReportVersion> versions, ReportStyle style, string look, JArray charts)
        {
            List<ReportVersion> mine = LightbulbVersions(versions);
            if (mine.Count == 0) return new JObject { ["ok"] = false, ["message"] = "That AI Pal chat has no report from the lightbulb." };
            ReportVersion newest = mine[mine.Count - 1];
            bool ahead = mine.Count > 1 && !SameLightbulb(newest.Lightbulb, LightbulbOf(style, look, charts));
            return new JObject
            {
                ["ok"] = true,
                ["report"] = newest.Report,
                ["count"] = mine.Count,
                ["version"] = newest.Version,
                ["what"] = (newest.Summary ?? "").Trim().TrimEnd('.'),
                ["lightbulb"] = newest.Lightbulb,
                ["ahead"] = ahead
            };
        }

        // A chat's version drawn again (VersionFile: from its original and change list, no AI), its pages made; kept a while
        sealed class ChatDrawn
        {
            public string Key;
            public byte[] Repx;                         // with its plan inside, as the chat's own download gives it
            public XtraReport Report;
            public int Pages, Records;
            public DateTime Used;
            public readonly object Gate = new object();
        }

        static readonly List<ChatDrawn> ChatDrawings = new List<ChatDrawn>();
        const int MaxChatDrawings = 4;

        static ChatDrawn ChatDrawing(string compCode, string userId, string chat, ReportVersion v, ReportDesignPlugin plugin)
        {
            string key = string.Join("|", compCode, userId, chat,
                                     ReportDesignPlugin.ShortHash(Encoding.UTF8.GetBytes(v.ToJson().ToString(Newtonsoft.Json.Formatting.None)))).ToUpperInvariant();
            lock (CacheGate)
            {
                ChatDrawings.RemoveAll(x => DateTime.Now - x.Used > KeepFor);
                ChatDrawn had = ChatDrawings.FirstOrDefault(x => x.Key == key);
                if (had != null)
                {
                    had.Used = DateTime.Now;
                    return had;
                }
            }
            int pages, records;
            byte[] repx = plugin.VersionFile(v, out pages, out records);
            if (repx == null) throw new QueryReportException("AI Pal's version " + v.Version + " can't be drawn: its file is no longer in the chat.");
            XtraReport back = ReportDesigner.Open(repx, ReportDesigner.SiteReportFolders());
            ReportDesigner.RenderPreview(back, out pages, Dpi);         // its pages, as the popup draws every report
            var d = new ChatDrawn { Key = key, Repx = repx, Report = back, Pages = pages, Records = records, Used = DateTime.Now };
            lock (CacheGate)
            {
                ChatDrawings.RemoveAll(x => x.Key == key);
                ChatDrawings.Add(d);
                while (ChatDrawings.Count > MaxChatDrawings) ChatDrawings.Remove(ChatDrawings.OrderBy(x => x.Used).First());
            }
            return d;
        }

        static ReportVersion ChatVersion(List<ReportVersion> versions, int version)
        {
            ReportVersion v = LightbulbVersions(versions).LastOrDefault(x => x.Version == version);
            if (v == null) throw new QueryReportException("AI Pal's version " + version + " isn't in that chat any more.");
            return v;
        }

        /// <summary>A page of AI Pal's version: { ok, version, pages, page, records, png }.</summary>
        public static JObject ChatPage(string compCode, string userId, string chat, List<ReportVersion> versions, ReportDesignPlugin plugin, int version, int page)
        {
            ChatDrawn d = ChatDrawing(compCode, userId, chat, ChatVersion(versions, version), plugin);
            int p = Math.Max(1, Math.Min(page, d.Pages));
            byte[] png;
            lock (d.Gate)
                png = DataReportBuilder.PagePng(d.Report, p, Dpi);
            return new JObject { ["ok"] = true, ["version"] = version, ["pages"] = d.Pages, ["page"] = p, ["records"] = d.Records, ["png"] = Convert.ToBase64String(png) };
        }

        /// <summary>AI Pal's version as a file, kind "pdf" or "repx" (its plan inside): { ok, fileName, mime, data }.</summary>
        public static JObject ChatFile(string compCode, string userId, string chat, List<ReportVersion> versions, ReportDesignPlugin plugin, int version, string kind)
        {
            ReportVersion v = ChatVersion(versions, version);
            ChatDrawn d = ChatDrawing(compCode, userId, chat, v, plugin);
            string name = Path.GetFileNameWithoutExtension(v.Report) + " - AI Pal version " + version;
            if (string.Equals(kind, "repx", StringComparison.OrdinalIgnoreCase)) return FileResult(name + ".repx", "application/octet-stream", d.Repx);
            byte[] pdf;
            lock (d.Gate)
                using (var ms = new MemoryStream())
                {
                    d.Report.ExportToPdf(ms);
                    pdf = ms.ToArray();
                }
            return FileResult(name + ".pdf", "application/pdf", pdf);
        }

        /// <summary>"Minimal look, charts: By Gender (bars)" - the popup's version in words, for the chat.</summary>
        public static string SettingsText(ChatCopy c, ReportStyle style)
        {
            string look = c.Look == TemplateLook ? "the design template \"" + (style.TemplateName ?? "") + "\" copied by the AI" : ReportLooks.Name(c.Look) + " look";
            return look + (c.Charts > 0 ? ", charts: " + c.ChartsText : ", no charts");
        }

        // ------------------------------------------------------------------------------------------------ the charts
        /// <summary>The charts the page asks for: its JSON ([{field, kind, colour}]); none when empty or unreadable.</summary>
        public static JArray ChartsAsked(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new JArray();
            try
            {
                return JToken.Parse(json) as JArray ?? new JArray();
            }
            catch (Exception)
            {
                return new JArray();
            }
        }

        // the count tables' columns a chart can be made of (a list only: the rows inside the report hold its columns)
        static List<DataReportBreakdown> ChartColumns(DataReportPlan plan)
        {
            if (plan == null || plan.IsDetailsPage) return new List<DataReportBreakdown>();
            var listed = new HashSet<string>(plan.Columns.Select(c => c.Field), StringComparer.OrdinalIgnoreCase);
            return plan.Breakdowns.Where(b => listed.Contains(b.Field ?? "")).GroupBy(b => b.Field, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        }

        static JArray ChartsJson(DataReportPlan plan)
        {
            return new JArray(plan.Charts.Select(c => new JObject { ["field"] = c.Field, ["kind"] = c.Kind, ["colour"] = c.Colour ?? "" }));
        }

        /// <summary>
        /// The drawing with the charts asked for on page 1 (20-Nov-2026): made from the drawing's own file and rows - the look's,
        /// or the AI's copy of the design template - so no AI and no new list, and kept like the drawing. No usable charts asked:
        /// the drawing itself.
        /// </summary>
        static Drawn WithCharts(Drawn basis, JArray asked, ReportStyle style)
        {
            if (basis == null || asked == null || asked.Count == 0) return basis;
            DataReportPlan plan = basis.Plan.WithCharts(asked);
            if (plan.Charts.Count == 0) return basis;
            string key = basis.Key + "|CHARTS:" + string.Join(";", plan.Charts.Select(c => c.Field + ":" + c.Kind + ":" + c.Colour)).ToUpperInvariant();
            Drawn had = Cached(key);
            if (had != null) return had;
            byte[] repx;
            using (XtraReport r = ReportDesigner.Open(basis.Repx, ReportDesigner.SiteReportFolders()))
            {
                JArray rows = basis.Rows ?? ReportDesigner.OwnDataRows(r);
                if (rows == null || !DataReportBuilder.AddCharts(r, rows, plan, MainColour(style)))
                    throw new QueryReportException("The charts couldn't be put on this report's first page.");
                repx = ReportDesigner.Save(r);
            }
            Drawn d = Finish(key, plan, repx);
            if (d == null) throw new Exception("the rows could not be kept inside the report");
            d.Rows = basis.Rows;
            d.Ai = basis.Ai;
            d.Note = basis.Note;
            d.Template = basis.Template;
            Keep(d);
            return d;
        }

        static Color MainColour(ReportStyle style)
        {
            try
            {
                return ColorTranslator.FromHtml(string.IsNullOrWhiteSpace(style.MainColour) ? "#1F4A9A" : style.MainColour);
            }
            catch (Exception)
            {
                return ColorTranslator.FromHtml("#1F4A9A");
            }
        }

        // the drawing in the look, as the popup shows it: null while the AI copies the design template (working) or with why it
        // stays plain; a template copy that failed throws its message
        static Drawn LookDrawing(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look,
                                 Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier, out string plain, out Run head, out bool working)
        {
            return LookDrawing(db, compCode, userId, runNo, style, agentKey, look, false, copier, out plain, out head, out working);
        }

        static Drawn LookDrawing(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look, bool rules,
                                 Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier, out string plain, out Run head, out bool working)
        {
            working = false;
            if (look != TemplateLook) return Drawing(db, compCode, userId, runNo, style, agentKey, look, rules, out plain, out head);
            string failed;
            Drawn d = TemplateDrawing(db, compCode, userId, runNo, style, agentKey, copier, rules, out plain, out head, out working, out failed);
            if (failed != null) throw new QueryReportException(failed);
            return d;
        }

        static readonly Dictionary<string, byte[]> CardPictures = new Dictionary<string, byte[]>();
        const int MaxCardPictures = 120;

        // a card's picture: the chart drawn as the page draws it, at its size beside another chart; kept for a while
        static byte[] CardPicture(Drawn d, DataReportChart chart, ReportStyle style)
        {
            string key = d.Key + "|" + chart.Field.ToUpperInvariant() + "|" + chart.Kind + "|" + chart.Colour;
            lock (CacheGate)
            {
                byte[] had;
                if (CardPictures.TryGetValue(key, out had)) return had;
            }
            float width;
            string font;
            lock (d.Gate) DataReportBuilder.ChartPlace(d.Report, out width, out font);
            DataReportPlan plan = d.Plan.WithCharts(new JArray(new JObject { ["field"] = chart.Field, ["kind"] = chart.Kind, ["colour"] = chart.Colour }));
            byte[] png = DataReportBuilder.ChartPng(d.Rows ?? new JArray(), plan, plan.Charts.FirstOrDefault() ?? chart, MainColour(style), font, width, Dpi);
            lock (CacheGate)
            {
                if (CardPictures.Count >= MaxCardPictures) CardPictures.Clear();
                CardPictures[key] = png;
            }
            return png;
        }

        // a PNG's width (at 16) or height (at 20) in pixels, from its header: the picker keeps each picture's place that size
        static int PngSide(byte[] png, int at)
        {
            return png == null || png.Length < 24 ? 0 : (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
        }

        static string Values(int n)
        {
            return n == 1 ? "1 value" : n.ToString("N0") + " values";
        }

        /// <summary>
        /// The popup's chart picker (20-Nov-2026, the design the user picked in the prototype): { ok, mode: "designed", records,
        /// columns: [{ field, caption, label, values, cards: [{ kind, name, detail, suggested, png }] }], colours: { bars, pie }
        /// (the choices, the agent's colour first), agentColour } - two cards for each count table's column, bars (suggested) and
        /// a pie, each a picture of the real chart in the agent's colour; mode "working" while the AI copies the design
        /// template, "plain" with why. Only the count tables' columns get cards (the user's choice, 20-Nov-2026).
        /// </summary>
        public static JObject ChartCards(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look,
                                         Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier)
        {
            look = LookFor(style, look);
            string plain;
            Run head;
            bool working;
            Drawn d = LookDrawing(db, compCode, userId, runNo, style, agentKey, look, copier, out plain, out head, out working);
            if (d == null) return new JObject { ["ok"] = true, ["mode"] = working ? "working" : "plain", ["note"] = plain ?? "" };
            var columns = new JArray();
            foreach (DataReportBreakdown b in ChartColumns(d.Plan))
            {
                DataReportColumn col = d.Plan.Columns.FirstOrDefault(c => string.Equals(c.Field, b.Field, StringComparison.OrdinalIgnoreCase));
                int all;
                DataReportBuilder.ChartData(d.Rows ?? new JArray(), b.Field, "bars", out all);
                var cards = new JArray();
                // bars, bars across (21-Nov-2026, the user's wish) and a pie
                foreach (string kind in new[] { "bars", "across", "pie" })
                {
                    int shown = kind == "pie" ? DataReportBuilder.PieShown : DataReportBuilder.BarsShown;
                    string detail = kind == "pie"
                        ? (all <= shown + 1 ? Values(all) + ": a pie fits" : "top " + shown + ", the rest as Others")
                        : (all <= shown + 1 ? (all == 1 ? "its 1 value" : "all " + Values(all)) : "top " + shown + ", the rest as Others");
                    byte[] png = CardPicture(d, new DataReportChart { Field = b.Field, Kind = kind, Colour = "" }, style);
                    cards.Add(new JObject
                    {
                        ["kind"] = kind, ["name"] = KindName(kind), ["detail"] = detail, ["suggested"] = kind == "bars",
                        ["png"] = Convert.ToBase64String(png), ["w"] = PngSide(png, 16), ["h"] = PngSide(png, 20)
                    });
                }
                columns.Add(new JObject
                {
                    ["field"] = b.Field, ["caption"] = col != null ? col.Caption : DataReportPlan.Pretty(b.Field), ["label"] = b.Label ?? "",
                    ["values"] = all, ["cards"] = cards
                });
            }
            // Spread (30-Nov-2026, the user's wish): a bell curve for each number column whose values spread - the picker shows them
            // in one row, a card each; none = one greyed card that says why, as for a line
            List<Tuple<string, string, BellNumbers>> bells = DataReportBuilder.BellColumns(d.Plan, d.Rows);
            foreach (Tuple<string, string, BellNumbers> b in bells)
            {
                byte[] png = CardPicture(d, new DataReportChart { Field = b.Item1, Kind = "bell", Colour = "" }, style);
                columns.Add(new JObject
                {
                    ["field"] = b.Item1, ["caption"] = b.Item2, ["label"] = "Spread", ["spread"] = true, ["values"] = b.Item3.Records,
                    ["cards"] = new JArray(new JObject
                    {
                        ["kind"] = "bell", ["name"] = b.Item2, ["detail"] = BellDetail(b.Item3), ["suggested"] = false,
                        ["png"] = Convert.ToBase64String(png), ["w"] = PngSide(png, 16), ["h"] = PngSide(png, 20)
                    })
                });
            }
            if (bells.Count == 0 && !d.Plan.IsDetailsPage)
                columns.Add(new JObject { ["field"] = "", ["caption"] = "Spread", ["label"] = "Spread", ["spread"] = true, ["unavailable"] = true,
                                          ["note"] = DataReportBuilder.NoBellNote(d.Plan), ["cards"] = new JArray() });
            // Over time (21-Nov-2026, the user's wish): a line for each date column whose dates span 2 months or more; none =
            // one greyed card that says why (the user: show it blank when it's not available)
            List<Tuple<string, string, int, string>> lines = DataReportBuilder.LineColumns(d.Plan, d.Rows);
            foreach (Tuple<string, string, int, string> l in lines)
            {
                byte[] png = CardPicture(d, new DataReportChart { Field = l.Item1, Kind = "line", Colour = "" }, style);
                string span = l.Item3.ToString("N0") + " " + l.Item4 + (l.Item3 == 1 ? "" : "s");
                columns.Add(new JObject
                {
                    ["field"] = l.Item1, ["caption"] = l.Item2, ["label"] = "Over time", ["overTime"] = true, ["values"] = l.Item3, ["unit"] = l.Item4,
                    ["cards"] = new JArray(new JObject
                    {
                        ["kind"] = "line", ["name"] = "Line", ["detail"] = "records by " + l.Item4 + ", " + span, ["suggested"] = false,
                        ["png"] = Convert.ToBase64String(png), ["w"] = PngSide(png, 16), ["h"] = PngSide(png, 20)
                    })
                });
            }
            if (lines.Count == 0 && !d.Plan.IsDetailsPage)
                columns.Add(new JObject { ["field"] = "", ["caption"] = "Over time", ["label"] = "Over time", ["overTime"] = true, ["unavailable"] = true,
                                          ["note"] = DataReportBuilder.NoLineNote(d.Plan), ["cards"] = new JArray() });
            return new JObject
            {
                ["ok"] = true, ["mode"] = "designed", ["records"] = d.Records, ["columns"] = columns, ["agentColour"] = style.MainColour ?? "",
                ["colours"] = new JObject { ["bars"] = DataReportBuilder.ChartColourChoices("bars"), ["pie"] = DataReportBuilder.ChartColourChoices("pie") }
            };
        }

        /// <summary>A kind of chart as the picker and the page's line name it: Bars, Bars across, Pie, Line, Bell curve.</summary>
        public static string KindName(string kind)
        {
            return kind == "pie" ? "Pie" : kind == "across" ? "Bars across" : kind == "line" ? "Line" : kind == "bell" ? "Bell curve" : "Bars";
        }

        // a bell curve card's words: "bell curve, 11 ranges, average 3,473.35"
        static string BellDetail(BellNumbers b)
        {
            return "bell curve, " + b.Counts.Length + (b.Counts.Length == 1 ? " range" : " ranges") + ", average " + DataReportBuilder.BellAverage(b);
        }

        /// <summary>One card's picture in a colour (the picker's colour swatches): { ok, png } - only for a count table's column.</summary>
        public static JObject ChartCard(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look,
                                        string field, string kind, string colour, Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier)
        {
            look = LookFor(style, look);
            string plain;
            Run head;
            bool working;
            Drawn d = LookDrawing(db, compCode, userId, runNo, style, agentKey, look, copier, out plain, out head, out working);
            if (d == null) throw new QueryReportException(working ? "The design template is still being copied. Try again in a moment." : "This report is shown plain (" + plain + ").");
            DataReportChart chart = DataReportBuilder.ChartOf(field, kind, colour);
            if (chart != null && chart.Kind == "line")
            {
                // a line: only on a date column that has one (21-Nov-2026)
                Tuple<string, string, int, string> l = DataReportBuilder.LineColumns(d.Plan, d.Rows).FirstOrDefault(x => string.Equals(x.Item1, chart.Field, StringComparison.OrdinalIgnoreCase));
                if (l == null) throw new QueryReportException("That column has no dates to draw a line of.");
                chart.Field = l.Item1;
                return new JObject { ["ok"] = true, ["png"] = Convert.ToBase64String(CardPicture(d, chart, style)) };
            }
            if (chart != null && chart.Kind == "bell")
            {
                // a bell curve: only on a number column whose values spread (30-Nov-2026)
                Tuple<string, string, BellNumbers> n = DataReportBuilder.BellColumns(d.Plan, d.Rows).FirstOrDefault(x => string.Equals(x.Item1, chart.Field, StringComparison.OrdinalIgnoreCase));
                if (n == null) throw new QueryReportException("That column has no spread of numbers to draw a bell curve of.");
                chart.Field = n.Item1;
                return new JObject { ["ok"] = true, ["png"] = Convert.ToBase64String(CardPicture(d, chart, style)) };
            }
            DataReportBreakdown b = chart == null ? null : ChartColumns(d.Plan).FirstOrDefault(x => string.Equals(x.Field, chart.Field, StringComparison.OrdinalIgnoreCase));
            if (b == null) throw new QueryReportException("That column has no count table in this report, so it has no chart.");
            chart.Field = b.Field;
            return new JObject { ["ok"] = true, ["png"] = Convert.ToBase64String(CardPicture(d, chart, style)) };
        }

        internal static string FileName(string title)
        {
            string s = Regex.Replace(title ?? "", "[\\\\/:*?\"<>|\\x00-\\x1F]+", " ");
            s = Regex.Replace(s, "\\s+", " ").Trim().TrimEnd('.');
            if (s.Length > 80) s = s.Substring(0, 80).Trim();
            return s.Length > 0 ? s : "AI Report";
        }

        static JObject FileResult(string name, string mime, byte[] data)
        {
            return new JObject { ["ok"] = true, ["fileName"] = name, ["mime"] = mime, ["data"] = Convert.ToBase64String(data) };
        }

        // ------------------------------------------------------------------------------------------------ today's plain report
        sealed class PlainCopy
        {
            public string Key, FileName;
            public byte[] Pdf;
            public int Pages;
            public DateTime Used;
        }

        static readonly List<PlainCopy> Plains = new List<PlainCopy>();

        /// <summary>Today's plain PDF of the user's run, made as the lightbulb made it (JobService, DDM-QUERY-AI-RPT.repx).</summary>
        static async Task<PlainCopy> PlainAsync(SessionState session, DBHelper db, string compCode, string userId, string runNo)
        {
            string key = string.Join("|", compCode, userId, (runNo ?? "").Trim()).ToUpperInvariant();
            lock (CacheGate)
            {
                Plains.RemoveAll(x => DateTime.Now - x.Used > KeepFor);
                PlainCopy had = Plains.FirstOrDefault(x => x.Key == key);
                if (had != null)
                {
                    had.Used = DateTime.Now;
                    return had;
                }
            }
            Run run = ReadRun(db, compCode, userId, runNo);             // the user's own run only
            if (run.RowCount == 0 && DateTime.Now - run.When > TimeSpan.FromHours(20)) throw new QueryReportException(RowsGone);
            JObject made = await new JobService(session).GenerateDirectReportAsync(compCode, PlainReportId, PlainReportFile,
                                                                                    "CompCode=" + compCode + ";RptRunNo=" + run.RunNo, "Pdf");
            byte[] pdf = Convert.FromBase64String(made?["reportFile"].ToStr() ?? "");
            if (pdf.Length == 0) throw new Exception("the plain report came back empty");
            string file = made["reportFileName"].ToStr().Trim();
            var copy = new PlainCopy { Key = key, Pdf = pdf, Pages = PdfPages(pdf), FileName = (file.Length > 0 ? file : "AI_REPORT") + ".pdf", Used = DateTime.Now };
            lock (CacheGate)
            {
                Plains.RemoveAll(x => x.Key == key);
                Plains.Add(copy);
                while (Plains.Count > MaxPlains) Plains.Remove(Plains.OrderBy(x => x.Used).First());
            }
            return copy;
        }

        /// <summary>A page of today's plain report as a picture: { ok, pages, page, png (base64) }.</summary>
        public static async Task<JObject> PlainPage(SessionState session, DBHelper db, string compCode, string userId, string runNo, int page)
        {
            PlainCopy copy = await PlainAsync(session, db, compCode, userId, runNo);
            int p = Math.Max(1, Math.Min(page, Math.Max(1, copy.Pages)));
            byte[] png = PdfPagePng(copy.Pdf, p, PlainEdge);
            return new JObject { ["ok"] = true, ["pages"] = copy.Pages, ["page"] = p, ["png"] = Convert.ToBase64String(png) };
        }

        /// <summary>Today's plain PDF as a file, under the name the lightbulb gives it: { ok, fileName, mime, data }.</summary>
        public static async Task<JObject> PlainFile(SessionState session, DBHelper db, string compCode, string userId, string runNo)
        {
            PlainCopy copy = await PlainAsync(session, db, compCode, userId, runNo);
            return FileResult(copy.FileName, "application/pdf", copy.Pdf);
        }

        // DevExpress' PDF processor (DevExpress.Docs, loaded by name like DataReportBuilder's JSON data source: this project
        // doesn't reference it) draws one page of a PDF as a picture.
        static Type _processor;

        static Type Processor()
        {
            if (_processor != null) return _processor;
            AssemblyName xr = typeof(XtraReport).Assembly.GetName();
            string name = "DevExpress.Docs.v" + xr.Version.Major + "." + xr.Version.Minor + ", Version=" + xr.Version + ", Culture=neutral, PublicKeyToken=" +
                          string.Concat(xr.GetPublicKeyToken().Select(b => b.ToString("x2")));
            _processor = Assembly.Load(name).GetType("DevExpress.Pdf.PdfDocumentProcessor", true);
            return _processor;
        }

        static object OpenPdf(byte[] pdf)
        {
            Type t = Processor();
            object p = Activator.CreateInstance(t);
            t.GetMethod("LoadDocument", new[] { typeof(Stream), typeof(bool) }).Invoke(p, new object[] { new MemoryStream(pdf), true });
            return p;
        }

        static int PdfPages(byte[] pdf)
        {
            object p = OpenPdf(pdf);
            try
            {
                object doc = p.GetType().GetProperty("Document").GetValue(p, null);
                object pages = doc.GetType().GetProperty("Pages").GetValue(doc, null);
                return (int)pages.GetType().GetProperty("Count").GetValue(pages, null);
            }
            finally
            {
                (p as IDisposable)?.Dispose();
            }
        }

        static byte[] PdfPagePng(byte[] pdf, int page, int edge)
        {
            object p = OpenPdf(pdf);
            try
            {
                var bmp = (Bitmap)p.GetType().GetMethod("CreateBitmap", new[] { typeof(int), typeof(int) }).Invoke(p, new object[] { page, edge });
                using (bmp)
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
            finally
            {
                (p as IDisposable)?.Dispose();
            }
        }

        // ------------------------------------------------------------------------------------------------ Print (25-Nov-2026)
        // The Adhoc Query grid's Print button (the user's request, 25-Nov-2026: it should make the designed PDF at once - the
        // Report Design agent's look, a summary and charts the AI picks; prototype board "Print", then the user's answers): the
        // newest Report Design agent the user may use designs it (AgentService.NewestReportDesignAgent); the lightbulb's AI picks
        // the summary - its plan, as for the lightbulb - and the agent's own AI the charts of its count tables. An AI that doesn't
        // answer in time leaves the picking to the program, by simple rules, and the page says so; what the design can't take is
        // today's plain PDF (DDM-QUERY-GEN-RPT, the report Print always made), with why. The page's side: EPFV6_ADHOC_QUERY.js.
        public const string PrintReportId = "DDM-QUERY-GEN-RPT", PrintReportFile = "DDM-QUERY-GEN-RPT.repx";
        /// <summary>How long Print waits for the agent's AI to pick the charts; then the program picks them.</summary>
        public static TimeSpan PrintChartsWait = TimeSpan.FromSeconds(45);
        const string ProgramKey = "|PROGRAM";
        const int ProgramTables = 2;                    // the program's own pick: up to two count tables (one row of charts) ...
        const int ProgramMaxValues = 20;                // ... of columns with 2 to 20 different values
        const string Dot = " · ";

        /// <summary>
        /// Print's first look at its run - the query's records as Print always collected them, no AI yet: { ok, title, records,
        /// columns, ready (the progress line: "959 records ready") } and, when the design can't take them, plain (the progress
        /// line: why, and that it makes the plain PDF) and note (the same for the page, after the download).
        /// </summary>
        public static JObject PrintCheck(DBHelper db, string compCode, string userId, string runNo)
        {
            Run run = ReadRun(db, compCode, userId, runNo);
            int records = run.RowCount, columns = run.Columns.Count;
            var r = new JObject
            {
                ["ok"] = true, ["title"] = run.Title, ["records"] = records, ["columns"] = columns, ["ready"] = Records(records) + " ready"
            };
            string step = null, note = null;
            if (records == 0)
            {
                step = "No records to design: making the plain PDF";
                note = "Plain PDF: the query found no records.";
            }
            else if (columns == 0)
            {
                step = "No columns to design: making the plain PDF";
                note = "Plain PDF: the query has no columns.";
            }
            // one record makes a details page, which takes any number of columns (the AI's plan says so later)
            else if (records > 1 && columns > DataReportPlan.MaxColumns)
            {
                r["ready"] = Records(records) + " ready - " + columns + " columns";
                step = "Too many columns for a designed report (" + columns + "; it fits up to " + DataReportPlan.MaxColumns + "): making the plain PDF";
                note = "Plain PDF: this query has " + columns + " columns, and a designed report fits up to " + DataReportPlan.MaxColumns + ".";
            }
            else if (records > DataReportBuilder.MaxRows)
            {
                step = "Too many records for a designed report (" + N(records) + "; it fits up to " + N(DataReportBuilder.MaxRows) + "): making the plain PDF";
                note = "Plain PDF: this query has " + N(records) + " records, and a designed report fits up to " + N(DataReportBuilder.MaxRows) + ".";
            }
            if (step != null)
            {
                r["plain"] = step;
                r["note"] = note;
            }
            return r;
        }

        /// <summary>Today's Print PDF of the run (DDM-QUERY-GEN-RPT, made as Print always made it): { ok, fileName (as Print names
        /// it, e.g. SDA_XTRA_REPORT_2611251030), extension, data (base64), previewEnable (the report's PDF viewer setting) }.</summary>
        public static async Task<JObject> PrintPlain(SessionState session, DBHelper db, string compCode, string userId, string runNo)
        {
            Run run = ReadRun(db, compCode, userId, runNo);             // the user's own run only
            JObject made = await new JobService(session).GenerateDirectReportAsync(compCode, PrintReportId, PrintReportFile,
                                                                                    "CompCode=" + compCode + ";RptRunNo=" + run.RunNo, "Pdf");
            string data = made?["reportFile"].ToStr() ?? "";
            if (data.Length == 0) throw new Exception("the plain report came back empty");
            return new JObject
            {
                ["ok"] = true, ["fileName"] = made["reportFileName"].ToStr(), ["extension"] = "pdf", ["data"] = data,
                ["previewEnable"] = PdfViewer(made["reportPrefer"])
            };
        }

        // the report's "open PDFs in the viewer" preference, as Print's own download reads it (1 = on)
        static int PdfViewer(JToken prefer)
        {
            JToken p = (prefer as JArray ?? new JArray()).FirstOrDefault(x => x["PREFER_CODE"].ToStr() == "RPT-OUTPUT-PDF-VIEWER-ENABLED");
            return p != null && p["PREFER_VAL"].ToBool() ? 1 : 0;
        }

        /// <summary>
        /// Print's summary and charts for the run. summary: "ai" = the lightbulb's AI planned it (its plan is the run's); "late" /
        /// "failed" = it didn't answer in time / at all, so the program picks the summary too (ProgramPlan). ask: the agent's own
        /// AI (null: it can't be asked - noAsk says why - and the program picks the charts). The answer: { ok, mode "designed",
        /// charts [{field, kind, colour}], step (the progress line: what was picked, and by whom), warn (the program picked some
        /// of it), note (for the page after the download; null = none) } - or mode "plain" with step and note: why the design
        /// can't take it, so it is today's plain PDF.
        /// </summary>
        public static async Task<JObject> PrintPick(DBHelper db, string compCode, string userId, string runNo, string summary,
                                                    Func<string, string, JObject, Task<JObject>> ask, string noAsk)
        {
            summary = (summary ?? "").Trim().ToLowerInvariant();
            Run run;
            string plain;
            DataReportPlan plan = Ready(db, compCode, userId, runNo, ByProgram(summary), out run, out plain);
            if (plan == null) return PrintPlainAnswer(plain);
            JArray rows = run.Rows ?? new JArray();
            List<DataReportBreakdown> tables = ChartColumns(plan);
            List<Tuple<string, string, int, string>> lines = DataReportBuilder.LineColumns(plan, rows);
            JArray asked;
            string chartsBy = null;                             // null: the AI picked them; else why the program did
            if (tables.Count == 0 && lines.Count == 0) asked = new JArray();
            else if (run.ByProgram) asked = RulesCharts(plan, rows);
            else if (ask == null)
            {
                chartsBy = "none";
                asked = RulesCharts(plan, rows);
            }
            else
            {
                try
                {
                    Task<JObject> t = ask(ChartsInstructions, ChartsQuestion(plan, rows, tables, lines), ChartsSchema(tables, lines));
                    if (await Task.WhenAny(t, Task.Delay(PrintChartsWait)) != t)
                    {
                        // its answer, if one comes, comes too late
                        t.ContinueWith(x => { var unused = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        chartsBy = "late";
                        asked = RulesCharts(plan, rows);
                    }
                    else
                    {
                        JObject answer = await t;
                        asked = answer?["charts"] as JArray;
                        if (asked == null) throw new Exception("no charts in the answer");
                    }
                }
                catch (Exception)
                {
                    chartsBy = "failed";
                    asked = RulesCharts(plan, rows);
                }
            }
            DataReportPlan drawn = plan.WithCharts(asked);
            string step, note = null;
            bool warn = false;
            if (run.ByProgram)
            {
                string why = summary == "late" ? "The AI didn’t answer in time" : "The AI didn’t answer";
                warn = true;
                step = why + ", so the program picked: " + PickedText(drawn, rows);
                note = why + ": the program picked the summary and charts by itself.";
            }
            else if (chartsBy != null && drawn.Charts.Count > 0)
            {
                warn = true;
                string why = chartsBy == "late" ? "The AI didn’t pick the charts in time"
                           : chartsBy == "none" ? "The design agent has no AI model set up" : "The AI couldn’t pick the charts";
                List<string> summaryParts = SummaryParts(drawn);
                step = "AI picked: " + (summaryParts.Count > 0 ? string.Join(Dot, summaryParts) : "just the list") + ". " + why +
                       ", so the program picked: " + string.Join(Dot, ChartParts(drawn, rows));
                note = chartsBy == "none" ? why + ": the program picked the charts by itself." : why + ": the program picked them by itself.";
            }
            else step = "AI picked: " + PickedText(drawn, rows);
            return new JObject
            {
                ["ok"] = true, ["mode"] = "designed", ["charts"] = ChartsJson(drawn), ["step"] = step, ["warn"] = warn,
                ["note"] = note == null ? JValue.CreateNull() : new JValue(note)
            };
        }

        /// <summary>
        /// Print's drawing in the agent's design: { ok, mode "designed" with pages, records, templateNote (the design template
        /// couldn't be copied: why, and which look it is instead), or "working" while the AI copies the template (ask again), or
        /// "plain" with step and note }. look "" = the agent's own (its saved design template when it has one); charts:
        /// PrintPick's; rules: the lightbulb's AI didn't answer (the program's plan, as PrintPick made it).
        /// </summary>
        public static JObject PrintDraw(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look,
                                        JArray charts, bool rules, Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier)
        {
            bool working;
            string plain;
            Drawn d = PrintDrawing(db, compCode, userId, runNo, style, agentKey, look, charts, rules, copier, out working, out plain);
            if (d == null) return working ? new JObject { ["ok"] = true, ["mode"] = "working" } : PrintPlainAnswer(plain);
            var r = new JObject { ["ok"] = true, ["mode"] = "designed", ["pages"] = d.Pages, ["records"] = d.Records, ["ai"] = d.Ai };
            if (d.Note != null) r["templateNote"] = d.Note;
            return r;
        }

        /// <summary>Print's designed PDF: { ok, mode "designed", fileName (as Print names its PDF: SDA_XTRA_REPORT_2611251030),
        /// extension "pdf", data (base64), pages, previewEnable (the report's PDF viewer setting, as Print's own download reads
        /// it) } - or mode "working" / "plain" as PrintDraw (the drawing wasn't kept: drawn again).</summary>
        public static async Task<JObject> PrintFile(SessionState session, DBHelper db, string compCode, string userId, string runNo, ReportStyle style,
                                                    string agentKey, string look, JArray charts, bool rules,
                                                    Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier)
        {
            bool working;
            string plain;
            Drawn d = PrintDrawing(db, compCode, userId, runNo, style, agentKey, look, charts, rules, copier, out working, out plain);
            if (d == null) return working ? new JObject { ["ok"] = true, ["mode"] = "working" } : PrintPlainAnswer(plain);
            byte[] pdf;
            lock (d.Gate)
                using (var ms = new MemoryStream())
                {
                    d.Report.ExportToPdf(ms);
                    pdf = ms.ToArray();
                }
            JArray prefer = await new JobService(session).FetchReportPreferences(PrintReportId);
            return new JObject
            {
                ["ok"] = true, ["mode"] = "designed",
                ["fileName"] = compCode + "_XTRA_REPORT_" + DateTime.Now.ToString("yyMMddHHmm", CultureInfo.InvariantCulture),
                ["extension"] = "pdf", ["data"] = Convert.ToBase64String(pdf), ["pages"] = d.Pages, ["previewEnable"] = PdfViewer(prefer)
            };
        }

        /// <summary>Whether Print's summary word means the program picks the summary (the lightbulb's AI didn't answer).</summary>
        public static bool ByProgram(string summary)
        {
            string s = (summary ?? "").Trim().ToLowerInvariant();
            return s == "late" || s == "failed";
        }

        // Print's drawing in the look ("" = the agent's own) with its charts: null while the AI copies the design template
        // (working) or when it stays plain (plain: why)
        static Drawn PrintDrawing(DBHelper db, string compCode, string userId, string runNo, ReportStyle style, string agentKey, string look,
                                  JArray charts, bool rules, Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> copier,
                                  out bool working, out string plain)
        {
            look = LookFor(style, look);
            Run head;
            Drawn d = LookDrawing(db, compCode, userId, runNo, style, agentKey, look, rules, copier, out plain, out head, out working);
            return d == null ? null : WithCharts(d, charts, style);
        }

        // what the design can't take, as Print's progress line and the page's note: today's plain PDF
        static JObject PrintPlainAnswer(string why)
        {
            why = Regex.Replace((why ?? "").Trim().TrimEnd('.'), ": ", "; ");
            if (why.Length == 0) why = "the design can't draw it";
            return new JObject
            {
                ["ok"] = true, ["mode"] = "plain",
                ["step"] = char.ToUpperInvariant(why[0]) + why.Substring(1) + ": making the plain PDF",
                ["note"] = "Plain PDF: " + why + "."
            };
        }

        // ---- the program's own picks (Print, when an AI doesn't answer)
        // The program's plan for Print's run, in the lightbulb AI's shape (PlanFor takes it as it takes the AI's): one record = a
        // details page; else a box with the records' count - named as the lightbulb's AI last named it for this query ("Total
        // Employees"), else "Total Records" - and count tables of up to two group columns (GroupColumns).
        static void ProgramPlan(DBHelper db, Run run)
        {
            var attrs = new JArray();
            bool one = run.Rows.Count == 1;
            if (!one)
            {
                string label = CountLabel(db, run);
                attrs.Add(new JObject { ["section_id"] = 1, ["attribute_order"] = 1, ["attribute_name"] = label, ["attribute_type"] = "COUNT_ALL", ["attribute_col_name"] = "" });
                run.Attrs.Add(new JObject
                {
                    ["SECTION_ORDER"] = 1, ["DISPLAY_SEQ"] = 1, ["ATTR_LABEL"] = label, ["ATTR_VALUE"] = run.Rows.Count.ToString(CultureInfo.InvariantCulture)
                });
                int order = 1;
                foreach (RunColumn c in GroupColumns(run).Take(ProgramTables))
                    attrs.Add(new JObject
                    {
                        ["section_id"] = 2, ["attribute_order"] = order++, ["attribute_name"] = "By " + c.Caption, ["attribute_type"] = "COUNT_EACH",
                        ["attribute_col_name"] = "COL_" + c.Order
                    });
            }
            run.Plan = new JObject
            {
                ["layout_type"] = one ? "SINGLE_FORM" : "LISTING",
                ["sections"] = new JArray(new JObject { ["section_id"] = 1, ["section_type"] = "HEADER", ["section_name"] = "Summary" },
                                          new JObject { ["section_id"] = 2, ["section_type"] = "HEADER", ["section_name"] = "Breakdown" }),
                ["attributes"] = attrs,
                ["grid"] = new JObject { ["grid_name"] = run.Title }
            };
            run.ByProgram = true;
        }

        // the records' box as the lightbulb's AI last named it for this query (same title, before this run), else "Total Records"
        static string CountLabel(DBHelper db, Run run)
        {
            try
            {
                JArray plans = db.GetRows("SELECT TOP 10 AI_RESPONSE, TIME_LOG FROM SV_DDM_QUERY_AI_RPT WHERE COMP_CODE = %s AND RPT_TITLE = %s ORDER BY TIME_LOG DESC",
                                          run.CompCode, run.Title) ?? new JArray();
                foreach (JToken p in plans)
                {
                    DateTime? when = DateOf(p["TIME_LOG"]);
                    if (when.HasValue && when.Value > run.When) continue;
                    JObject ai;
                    try { ai = JObject.Parse(p["AI_RESPONSE"].ToStr()); }
                    catch (Exception) { continue; }
                    JToken count = (ai["attributes"] as JArray ?? new JArray())
                        .FirstOrDefault(a => a["attribute_type"].ToStr().Trim().ToUpperInvariant() == "COUNT_ALL");
                    string label = DataReportPlan.Clean(count?["attribute_name"].ToStr());
                    if (label.Length > 0) return label.Length > 60 ? label.Substring(0, 60) : label;
                }
            }
            catch (Exception)
            {
                // the name is only a nicety
            }
            return "Total Records";
        }

        // The program's own count tables: text columns whose records fall into a few groups (2 to 20 different values, fewer than
        // half the records), worth counting by their words (codes, gender, race, status ... - not ids, names, dates or amounts);
        // gender, race, status and the like first (the chat's own order), then the fewest groups, then the query's order.
        static List<RunColumn> GroupColumns(Run run)
        {
            var found = new List<Tuple<RunColumn, int, bool>>();
            int records = run.Rows.Count;
            foreach (RunColumn c in run.Columns)
            {
                if (c.Kind != "text" || !ReportDesigner.WorthCounting(c.Field, c.Caption)) continue;
                int values = run.Rows.Select(r => CellText(r[c.Field]).ToUpperInvariant()).Distinct().Count();
                if (values < 2 || values > ProgramMaxValues || values * 2 > records) continue;
                bool few = Regex.Split(c.Field + " " + c.Caption, "[^A-Za-z]+").Any(w => ReportDesignPlugin.FewGroupsWords.Contains(w));
                found.Add(Tuple.Create(c, values, few));
            }
            return found.OrderBy(x => x.Item3 ? 0 : 1).ThenBy(x => x.Item2).ThenBy(x => x.Item1.Order).Select(x => x.Item1).ToList();
        }

        // The program's charts: one per count table - a pie for up to 6 values, else bars - in the agent's colour; none of a
        // column with one value (a chart would say nothing). No lines: those are the AI's to suggest.
        static JArray RulesCharts(DataReportPlan plan, JArray rows)
        {
            var list = new JArray();
            foreach (DataReportBreakdown b in ChartColumns(plan))
            {
                int all;
                DataReportBuilder.ChartData(rows ?? new JArray(), b.Field, "bars", out all);
                if (all < 2) continue;
                list.Add(new JObject { ["field"] = b.Field, ["kind"] = all <= DataReportBuilder.PieShown + 1 ? "pie" : "bars", ["colour"] = "" });
            }
            return list;
        }

        // ---- the agent's AI picks the charts
        const string ChartsInstructions =
            "You pick the charts for page 1 of a report, as a report designer would. The report lists records; its summary has count tables - " +
            "how many records have each value of a column. A chart can show one count table's column, or records over time for a date column. " +
            "Kinds: \"bars\" (up to 9 values, else the biggest 8 and Others), \"across\" (bars lying across: best when the values are long names), " +
            "\"pie\" (a share of a whole: only for 2 to 6 values), \"line\" (date columns only: records per month, or per year over long spans). " +
            "Colours: \"\" = the report's own main colour (the usual choice), \"blue\", \"orange\", \"green\", \"violet\", or \"many\" = a colour per " +
            "slice (pies only). Pick what helps a reader most: usually one chart per count table; leave out a chart that would say little (one value, " +
            "or nearly every record the same value). At most one chart per column, at most 4 charts. Answer with the JSON only.";

        static string ChartsQuestion(DataReportPlan plan, JArray rows, List<DataReportBreakdown> tables, List<Tuple<string, string, int, string>> lines)
        {
            var sb = new StringBuilder();
            sb.Append("Report: \"").Append(plan.Title).Append("\", ").Append(Records(rows.Count)).Append(".\n");
            sb.Append("Count tables:\n");
            if (tables.Count == 0) sb.Append("(none)\n");
            foreach (DataReportBreakdown b in tables)
            {
                DataReportColumn col = plan.Columns.FirstOrDefault(c => string.Equals(c.Field, b.Field, StringComparison.OrdinalIgnoreCase));
                int all;
                List<KeyValuePair<string, int>> counts = DataReportBuilder.ChartData(rows, b.Field, "bars", out all);
                sb.Append("- field ").Append(b.Field).Append(": column \"").Append(col != null ? col.Caption : DataReportPlan.Pretty(b.Field)).Append("\", ")
                  .Append(all).Append(all == 1 ? " value: " : " values: ")
                  .Append(string.Join(", ", counts.Select(kv => "\"" + Cut(kv.Key, 40) + "\" " + kv.Value.ToString(CultureInfo.InvariantCulture)))).Append('\n');
            }
            sb.Append("Date columns:\n");
            if (lines.Count == 0) sb.Append("(none, so no line)\n");
            foreach (Tuple<string, string, int, string> l in lines)
                sb.Append("- field ").Append(l.Item1).Append(": column \"").Append(l.Item2).Append("\", a line would have ").Append(l.Item3)
                  .Append(" points, one per ").Append(l.Item4).Append('\n');
            return sb.ToString();
        }

        // the answer's shape: only these columns, kinds and colours
        static JObject ChartsSchema(List<DataReportBreakdown> tables, List<Tuple<string, string, int, string>> lines)
        {
            List<string> fields = tables.Select(b => b.Field).Concat(lines.Select(l => l.Item1)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var chart = new JObject
            {
                ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JArray("field", "kind", "colour"),
                ["properties"] = new JObject
                {
                    ["field"] = new JObject { ["type"] = "string", ["enum"] = JArray.FromObject(fields) },
                    ["kind"] = new JObject { ["type"] = "string", ["enum"] = new JArray("bars", "across", "pie", "line") },
                    ["colour"] = new JObject { ["type"] = "string", ["enum"] = new JArray("", "blue", "orange", "green", "violet", "many") }
                }
            };
            return new JObject
            {
                ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JArray("charts"),
                ["properties"] = new JObject { ["charts"] = new JObject { ["type"] = "array", ["items"] = chart } }
            };
        }

        // ---- the words of what was picked, for the progress line
        static List<string> SummaryParts(DataReportPlan plan)
        {
            var parts = new List<string>();
            if (plan.IsDetailsPage)
            {
                parts.Add("a details page of the record");
                return parts;
            }
            List<string> boxes = plan.Totals.Select(t => (t.Label ?? "").Trim()).Where(l => l.Length > 0).ToList();
            if (boxes.Count > 0) parts.Add(AndList(boxes) + (boxes.Count == 1 ? " box" : " boxes"));
            int totals = plan.Columns.Count(c => c.Total != null);
            if (totals > 0) parts.Add(totals == 1 ? "a total under 1 column" : "totals under " + totals + " columns");
            return parts;
        }

        static List<string> ChartParts(DataReportPlan plan, JArray rows)
        {
            var parts = new List<string>();
            foreach (DataReportChart c in plan.Charts)
            {
                DataReportColumn col = plan.Columns.FirstOrDefault(x => string.Equals(x.Field, c.Field, StringComparison.OrdinalIgnoreCase));
                string name = col != null ? col.Caption : DataReportPlan.Pretty(c.Field);
                int all;
                DataReportBuilder.ChartData(rows, c.Field, c.Kind, out all);
                string top = "";
                if (c.Kind == "pie" && all > DataReportBuilder.PieShown + 1) top = " (top " + DataReportBuilder.PieShown + ")";
                else if ((c.Kind == "bars" || c.Kind == "across") && all > DataReportBuilder.BarsShown + 1) top = " (top " + DataReportBuilder.BarsShown + ")";
                string unit = null;
                if (c.Kind == "line") DataReportBuilder.LineData(rows, c.Field, out unit);
                parts.Add(name + " as " + (c.Kind == "pie" ? "a pie" : c.Kind == "across" ? "bars across" : c.Kind == "line" ? "a line by " + (unit ?? "month") : "bars") + top);
            }
            return parts;
        }

        static string PickedText(DataReportPlan plan, JArray rows)
        {
            List<string> all = SummaryParts(plan).Concat(ChartParts(plan, rows)).ToList();
            return all.Count > 0 ? string.Join(Dot, all) : "just the list";
        }

        static string AndList(List<string> items)
        {
            return items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[items.Count - 1];
        }

        static string CellText(JToken v)
        {
            if (v == null || v.Type == JTokenType.Null) return "";
            var jv = v as JValue;
            return (jv != null ? Convert.ToString(jv.Value, CultureInfo.InvariantCulture) ?? "" : v.ToString()).Trim();
        }

        static string Cut(string s, int max)
        {
            s = Regex.Replace(s ?? "", "\\s+", " ").Trim();
            return s.Length > max ? s.Substring(0, max) + "..." : s;
        }

        static string N(int n)
        {
            return n.ToString("N0", CultureInfo.InvariantCulture);
        }

        static string Records(int n)
        {
            return n == 1 ? "1 record" : N(n) + " records";
        }

        // ------------------------------------------------------------------------------------------------ helpers
        static JToken First(JArray rows)
        {
            return rows == null ? null : rows.FirstOrDefault();
        }

        static DateTime? DateOf(JToken v)
        {
            if (v == null || v.Type == JTokenType.Null) return null;
            if (v.Type == JTokenType.Date) return (DateTime)v;
            DateTime d;
            return DateTime.TryParse(v.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
        }
    }

    // ----------------------------------------------------------------------------------------------------------------------------
    // The lightbulb report as a REPORT TEMPLATE (2-Dec-2026, the user's request: the .repx "will generate the data as well which
    // shouldn't be the case as it should be a template", like a report from the Reports folder that is put back there and run
    // from MecWise's report screen). The .repx keeps the design - look, summary boxes, count tables, charts - but no rows: it
    // carries a copy of the saved Adhoc Query's SQL (later edits of the query don't change it: the user's pick) and one hidden
    // parameter per box of the query, which the report screen (EPF_REPORT_BLZ, the job engine) fills by name. Its script, in the
    // site reports' own pattern (VB: CommonFunctions.CurrentReport -> DBSession.SqlExpr -> GetDataSet), fetches every matching
    // record when it prints - no 1,000 limit - and works out every number then: the count under the title, the summary boxes,
    // the Total row, the count tables (rows rebuilt) and the charts (bound to the rows). Checked with the site's own 21.1 print
    // code (2-Dec-2026): both saved queries print, every number equal to the database's. A line over time or a bell curve can't
    // be drawn by the report printer: left out, with a note. An admin sets the file up like any report (no guide: the user's
    // pick) - the Reports folders, a Report Definition with the same boxes, access, a menu item. Refusals say why, in plain words.
    // ----------------------------------------------------------------------------------------------------------------------------
    public static class QueryReportTemplate
    {
        /// <summary>A box of the saved Adhoc Query (SV_DDM_QUERY_PARAM): type C text, D date, N number.</summary>
        public sealed class Box { public string Name, Type, Default; }

        /// <summary>A column of the query's result as the database describes it (sp_describe_first_result_set).</summary>
        public sealed class SqlColumn { public string Type; public int Scale; }

        /// <summary>The saved Adhoc Query: its title, SQL (EPF_BRWS.BRWS_SQL) and boxes in order.</summary>
        public sealed class Query
        {
            public string Id, Title, Sql;
            public List<Box> Boxes = new List<Box>();
        }

        public sealed class Result
        {
            public byte[] Repx;
            /// <summary>What the user should know about the file, in their words (a chart left out, every record printed).</summary>
            public List<string> Notes = new List<string>();
        }

        /// <summary>The lightbulb's rows stop at the Adhoc Query's page of records (EpfV6BrwsQuery: the site's GRID_ROW_SIZE setting since
        /// 10-Dec-2026, 1,000 before).</summary>
        public static long LightbulbRows { get { return ApiSetting.GridRowSize; } }

        const string Cannot = "The report template can't be made: ";
        // the session values a printed report knows (the print engine's own session): the company and the database owner
        static readonly string[] SessionValues = { "COMP_CODE", "DBOWNER" };
        static readonly Regex Plain = new Regex("^[A-Za-z_][A-Za-z0-9_]{0,59}$");

        static QueryReportException No(string why) { return new QueryReportException(Cannot + why); }

        static JToken First(JArray rows) { return rows == null ? null : rows.FirstOrDefault(); }

        /// <summary>The saved Adhoc Query of that id (the page's QueryID), with its SQL and boxes.</summary>
        public static Query LoadQuery(DBHelper db, string queryId)
        {
            queryId = (queryId ?? "").Trim();
            if (!Regex.IsMatch(queryId, "^[0-9A-Za-z_-]{1,30}$")) throw No("this Adhoc Query isn't saved. Save it, run it and click the lightbulb again.");
            JToken q = First(db.GetRows("SELECT QUERY_ID, QUERY_TITLE, BRWS_ID FROM SV_DDM_QUERY WHERE QUERY_ID = %s", queryId));
            if (q == null) throw No("this Adhoc Query wasn't found.");
            JToken b = First(db.GetRows("SELECT TOP 1 BRWS_SQL FROM EPF_BRWS WHERE BRWS_ID = %s", q["BRWS_ID"].ToStr().Trim()));
            var query = new Query { Id = queryId, Title = q["QUERY_TITLE"].ToStr().Trim(), Sql = b == null ? "" : b["BRWS_SQL"].ToStr() };
            if (string.IsNullOrWhiteSpace(query.Sql)) throw No("this Adhoc Query has no query to copy.");
            foreach (JToken p in db.GetRows("SELECT PARAM_ID, PARAM_TYPE, PARAM_DEF_VALUE FROM SV_DDM_QUERY_PARAM WHERE QUERY_ID = %s ORDER BY PARAM_ORDER", queryId) ?? new JArray())
                query.Boxes.Add(new Box { Name = p["PARAM_ID"].ToStr().Trim(), Type = p["PARAM_TYPE"].ToStr().Trim().ToUpperInvariant(), Default = p["PARAM_DEF_VALUE"].ToStr() });
            return query;
        }

        /// <summary>The run was made from this query as it is now: the same boxes (the run's own user and company are checked when
        /// it is drawn).</summary>
        public static void CheckRun(DBHelper db, string compCode, string runNo, Query q)
        {
            var ran = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken p in db.GetRows("SELECT PARAM_NAME FROM SV_DDM_QUERY_GEN_RPT_PARAM WHERE COMP_CODE = %s AND RPT_RUN_NO = %s", compCode, (runNo ?? "").Trim()) ?? new JArray())
                ran.Add(p["PARAM_NAME"].ToStr().Trim());
            if (!ran.SetEquals(q.Boxes.Select(b => b.Name)))
                throw No("the Adhoc Query's boxes changed since this report was made. Run it again and click the lightbulb.");
        }

        /// <summary>How many records the run kept (0 once the lightbulb has cleared them).</summary>
        public static int RunRows(DBHelper db, string compCode, string runNo)
        {
            JToken n = First(db.GetRows("SELECT COUNT(*) AS N FROM SV_DDM_QUERY_GEN_RPT_TRNS WHERE COMP_CODE = %s AND RPT_RUN_NO = %s", compCode, (runNo ?? "").Trim()));
            return n == null ? 0 : n["N"].ToInt();
        }

        /// <summary>The report's fields that aren't the query's own column names (QueryReportDesign.ReadRun names such a column
        /// COL_n): field -> the column's name in the query's result, for the script to rename.</summary>
        public static Dictionary<string, string> RunFieldNames(DBHelper db, string compCode, string runNo)
        {
            var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            JArray cols = db.GetRows("SELECT COL_NAME, COL_ORDER FROM SV_DDM_QUERY_GEN_RPT_COLUMNS WHERE COMP_CODE = %s AND RPT_RUN_NO = %s ORDER BY COL_ORDER",
                                     compCode, (runNo ?? "").Trim()) ?? new JArray();
            foreach (JToken c in cols)
            {
                int order = c["COL_ORDER"].ToInt();
                if (order < 1) continue;
                string name = c["COL_NAME"].ToStr().Trim();
                string field = Plain.IsMatch(name) ? name : "COL_" + order;
                for (int i = 2; !taken.Add(field); i++) field = "COL_" + order + "_" + i;
                if (!string.Equals(field, name, StringComparison.OrdinalIgnoreCase)) renames[field] = name;
            }
            return renames;
        }

        /// <summary>The query's SQL with its boxes as %s / %d, as the Adhoc screen fills them (EPF_SCRN_Repository.ParseBrwsSql),
        /// and the script's expressions for their values, in order. Session values other than the company are refused: the
        /// report printer doesn't know who prints.</summary>
        public static string SqlTemplate(string sql, List<Box> boxes, List<string> args)
        {
            if (sql.IndexOf("LANG_ID>", StringComparison.OrdinalIgnoreCase) >= 0 || sql.IndexOf("ACCESS_TOKEN>", StringComparison.OrdinalIgnoreCase) >= 0)
                throw No("its query uses the signed-in person's language or sign-in, which a printed report doesn't have.");
            foreach (Match m in Regex.Matches(sql, @"%<=?:([A-Za-z_][A-Za-z0-9_]*)>"))
                if (!SessionValues.Contains(m.Groups[1].Value.ToUpperInvariant()))
                    throw No("its query uses the signed-in person's " + m.Groups[1].Value + ", which a printed report doesn't know.");
            return Regex.Replace(sql, @"%<=([A-Za-z_][A-Za-z0-9_]*)>", m =>
            {
                Box b = boxes.FirstOrDefault(x => string.Equals(x.Name, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                if (b == null) throw No("its query uses " + m.Groups[1].Value + ", which isn't one of its boxes.");
                if (b.Type == "D") { args.Add("AqBoxDate(xr, " + Vb(b.Name) + ")"); return "%d"; }
                if (b.Type == "N") { args.Add("AqBoxNumber(xr, " + Vb(b.Name) + ")"); return "%d"; }
                args.Add("AqBoxText(xr, " + Vb(b.Name) + ")");
                return "%s";
            });
        }

        /// <summary>The query's result columns as the database describes them - the boxes empty, the session values filled -
        /// so the list prints by the columns' own types; null when the database can't describe it (the drawing's kinds then).</summary>
        public static Dictionary<string, SqlColumn> Describe(DBHelper db, Query q)
        {
            try
            {
                string probe = db.SqlExpr(SqlTemplate(q.Sql, q.Boxes, new List<string>()).Replace("%s", "NULL").Replace("%d", "NULL"));
                JArray cols = db.GetRows("EXEC sp_describe_first_result_set %s", probe);
                if (cols == null || cols.Count == 0) return null;
                var all = new Dictionary<string, SqlColumn>(StringComparer.OrdinalIgnoreCase);
                foreach (JToken c in cols)
                {
                    string name = c["name"].ToStr();
                    if (name.Length > 0) all[name] = new SqlColumn { Type = c["system_type_name"].ToStr(), Scale = c["scale"].ToInt() };
                }
                return all.Count > 0 ? all : null;
            }
            catch (QueryReportException)
            {
                throw;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The template, from the report as downloaded (its plan inside: ReportRecipe) - the popup's version or AI Pal's.
        /// columns: Describe (null = not described); renames: RunFieldNames.
        /// </summary>
        public static Result Make(byte[] repx, Query q, Dictionary<string, SqlColumn> columns, Dictionary<string, string> renames)
        {
            JObject made;
            string look;
            if (!ReportRecipe.TryRead(repx, out made, out look)) throw No("it isn't a report made from the Adhoc Query.");
            DataReportPlan plan = DataReportPlan.Restore(made["plan"] as JObject);
            if (plan == null) throw No("its plan is missing.");
            renames = renames ?? new Dictionary<string, string>();
            var args = new List<string>();
            string sqlTpl = SqlTemplate(q.Sql, q.Boxes, args);
            if (columns != null)
                foreach (DataReportColumn c in plan.Columns)
                {
                    string inQuery;
                    if (!renames.TryGetValue(c.Field, out inQuery)) inQuery = c.Field;
                    if (!columns.ContainsKey(inQuery)) throw No("the Adhoc Query no longer gives the column \"" + c.Caption + "\". Run it again and click the lightbulb.");
                }

            // opened as AI Pal opens uploads: a file that runs code when it opens is refused (it may come from AI Pal's card)
            XtraReport rep;
            try { rep = ReportDesigner.Open(repx, new List<string>()); }
            catch (ReportRefusedException) { throw No("it isn't a report made from the Adhoc Query."); }
            if (!string.IsNullOrEmpty(rep.ScriptsSource)) throw No("it already has a script.");
            var result = new Result();
            var body = new StringBuilder();
            foreach (KeyValuePair<string, string> r in renames)
                if (plan.Columns.Any(c => string.Equals(c.Field, r.Key, StringComparison.OrdinalIgnoreCase)))
                    body.AppendLine("  AqRename(dt, " + Vb(r.Value) + ", " + Vb(r.Key) + ")");

            // the rows: no longer inside - the list (or the details page: a page per record) gets the rows the script fetches
            var fed = new List<DetailReportBand>();
            foreach (DetailReportBand band in rep.AllControls<DetailReportBand>().ToList())
                if (band.DataSource != null && band.DataSource.GetType().Name == "JsonDataSource")
                {
                    band.DataSource = null;
                    band.DataMember = "";
                    fed.Add(band);
                }
            foreach (System.ComponentModel.IComponent c in rep.ComponentStorage.OfType<System.ComponentModel.IComponent>().Where(c => c.GetType().Name == "JsonDataSource").ToList())
                rep.ComponentStorage.Remove(c);
            rep.DataSource = null;
            rep.DataMember = "";
            if (fed.Count == 0) throw No("its list wasn't found.");
            foreach (DetailReportBand band in fed)
            {
                body.AppendLine("  AqFeed(xr, " + Vb(band.Name) + ", dt)");
                if (band.Name == "aiForm")
                    foreach (DetailBand d in band.Bands.OfType<DetailBand>()) d.PageBreak = PageBreak.AfterBandExceptLastEntry;
            }

            // the boxes: hidden parameters of the same names, which the report screen fills
            foreach (Box b in q.Boxes)
                rep.Parameters.Add(new global::DevExpress.XtraReports.Parameters.Parameter
                {
                    Name = b.Name, Visible = false,
                    Type = b.Type == "D" ? typeof(DateTime) : b.Type == "N" ? typeof(decimal) : typeof(string),
                    Value = b.Type == "D" ? (object)DateTime.Today : b.Type == "N" ? (object)0m : (b.Default ?? "")
                });
            rep.RequestParameters = false;

            // how each column prints: by the database's own types, not by the values of the day it was made (the review, 2-Dec)
            var formats = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataReportColumn c in plan.Columns)
            {
                string f = FormatOf(c, ColumnOf(c.Field, columns, renames));
                if (f != null) formats[c.Field] = f;
            }
            foreach (XRControl c in rep.AllControls<XRControl>())
                foreach (ExpressionBinding eb in c.ExpressionBindings)
                {
                    if (eb.PropertyName != "Text") continue;
                    Match m = Regex.Match(eb.Expression ?? "", @"^\[(.+)\]$");
                    string f;
                    if (m.Success && formats.TryGetValue(m.Groups[1].Value.Replace("]]", "]"), out f)) c.TextFormatString = "{0:" + f + "}";
                }

            // the count under the title, the summary boxes, the list's totals and its record count: worked out when it prints. None of
            // the run's own numbers stays in the file (2-Dec-2026, the full test: they stayed as plain text and AI Pal's preview showed
            // them): each text the script writes shows a dash until it prints.
            XRControl subtitle = rep.FindControl("aiSubtitle", true);
            if (subtitle != null)
            {
                subtitle.Text = Dash + " records";
                body.AppendLine("  AqText(xr, \"aiSubtitle\", AqRecords(dt.Rows.Count))");
            }
            XRControl cut = rep.FindControl("aiCutNote", true);
            if (cut != null) cut.Parent.Controls.Remove(cut);
            for (int i = 0; i < plan.Totals.Count; i++)
            {
                DataReportTotal t = plan.Totals[i];
                string name = "aiBox" + i + "Value", expr;
                XRControl box = rep.FindControl(name, true);
                if (box == null) throw No("its summary box \"" + t.Label + "\" wasn't found.");
                box.Text = Dash;
                string fmt = NumberFormat(plan, t.Field, columns, renames);
                if (t.Kind == "count") expr = "AqCount(dt)";
                else if (t.Kind == "distinct") expr = "AqDistinct(dt, " + Vb(t.Field) + ")";
                else if (t.Kind == "sum") expr = "AqSum(dt, " + Vb(t.Field) + ", " + Vb(fmt) + ")";
                else if (t.Kind == "value") expr = "AqSame(dt, " + Vb(t.Field) + ", " + Vb(formats.ContainsKey(t.Field ?? "") ? formats[t.Field] : "") + ")";
                else throw No("its summary box \"" + t.Label + "\" is of a kind a template can't work out.");
                body.AppendLine("  AqText(xr, " + Vb(name) + ", " + expr + ")");
            }
            int first = plan.Columns.FindIndex(c => !string.IsNullOrEmpty(c.Total));
            if (first >= 0)
            {
                XRTable totals = rep.FindControl("aiColumnTotals", true) as XRTable;
                if (totals == null) throw No("its Total row wasn't found.");
                for (int i = first, k = first > 0 ? 1 : 0; i < plan.Columns.Count; i++, k++)
                    if (!string.IsNullOrEmpty(plan.Columns[i].Total))
                    {
                        body.AppendLine("  AqCell(xr, \"aiColumnTotals\", " + k + ", AqSum(dt, " + Vb(plan.Columns[i].Field) + ", " +
                                        Vb(NumberFormat(plan, plan.Columns[i].Field, columns, renames)) + "))");
                        DashCell(totals, k);
                    }
            }
            if (rep.FindControl("aiRecordCount", true) != null)
            {
                body.AppendLine("  AqCell(xr, \"aiRecordCount\", 1, AqCount(dt))");
                DashCell(rep.FindControl("aiRecordCount", true) as XRTable, 1);
            }

            // the count tables at the end: their rows made again from the rows it prints (the file's show dashes)
            for (int i = 0; i < plan.Breakdowns.Count; i++)
            {
                XRTable counts = rep.FindControl("aiBreakdown" + i, true) as XRTable;
                if (counts == null) throw No("its table \"" + plan.Breakdowns[i].Label + "\" wasn't found.");
                if (counts.Rows.Count < 3) throw No("its table \"" + plan.Breakdowns[i].Label + "\" has no rows to fill.");
                DashedRows(counts);
                body.AppendLine("  AqBreakdown(xr, \"aiBreakdown" + i + "\", dt, " + Vb(plan.Breakdowns[i].Field) + ")");
            }
            if (plan.Breakdowns.Count > 0) body.AppendLine("  AqFitBand(xr, \"aiBreakdown0\")");

            // the charts: bars and pies count the rows when it prints; a line over time or a bell curve can't be drawn by the
            // report printer - left out, and said so
            foreach (XRChart old in rep.AllControls<XRChart>().Where(ch => (ch.Name ?? "").StartsWith("aiChart", StringComparison.Ordinal)).ToList())
            {
                string field = old.Tag as string ?? "";
                string kind = ChartKind(old, plan, field), colour = "";
                DataReportChart pc = plan.Charts.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase) && x.Kind == kind);
                if (pc != null) colour = pc.Colour ?? "";
                DataReportColumn col = plan.Columns.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase));
                string what = col != null ? col.Caption : DataReportPlan.Pretty(field);
                if (field.Length == 0 || !DataReportBuilder.IsBoundChartKind(kind))
                {
                    RemoveClosingGap(old);
                    result.Notes.Add("The " + (kind == "bell" ? "bell curve" : kind == "line" ? "line over time" : "chart") + " of " + what +
                                     " is left out: the report printer can't draw it.");
                    continue;
                }
                string text = old.Titles.Count > 0 ? old.Titles[0].Text : what;
                Color main = old.Titles.Count > 0 ? old.Titles[0].TextColor : Color.Black;
                string font = FontNameOf(old.Titles.Count > 0 ? old.Titles[0] : null) ?? "Tahoma";
                XRChart bound = DataReportBuilder.BoundChart(old.Name, field, kind, colour, text, main, font, new RectangleF(old.LocationF, old.SizeF));
                XRControl parent = old.Parent;
                parent.Controls.Remove(old);
                parent.Controls.Add(bound);
            }
            if (rep.AllControls<XRChart>().Any(ch => ch.Series.Cast<global::DevExpress.XtraCharts.Series>().Any(s => s.Points.Count > 0)))
                throw No("it has a chart whose numbers are fixed.");
            // every chart without rows of its own counts the rows it prints: the template's, and any the AI Pal chat adds to it
            // later (its charts on uploaded reports read the report's rows, which a template hands to its list instead)
            body.AppendLine("  AqFeedCharts(xr, dt)");

            // when: when it prints (the file kept "Generated by <the maker> on <then>")
            XRControl generated = rep.FindControl("aiGenerated", true);
            if (generated != null)
            {
                generated.Text = "Generated on " + Dash;
                body.AppendLine("  AqText(xr, \"aiGenerated\", \"Generated on \" & DateTime.Now.ToString(\"dd-MMM-yyyy hh:mm tt\", System.Globalization.CultureInfo.InvariantCulture))");
            }

            rep.ScriptLanguage = global::DevExpress.XtraReports.ScriptLanguage.VisualBasic;
            rep.ScriptsSource = Script(q, sqlTpl, args, body.ToString());
            rep.Scripts.OnBeforePrint = "AqTemplate_BeforePrint";
            if (rep.ComponentStorage.OfType<System.ComponentModel.IComponent>().Any(c => c.GetType().Name == "JsonDataSource")) throw No("rows are still inside it.");
            result.Repx = ReportDesigner.Save(rep);
            return result;
        }

        // what a number the script writes when it prints shows in the file until then
        const string Dash = "–";

        // a cell of a one-row table (the list's Total row, the record count) that the script fills (as AqCell finds it)
        static void DashCell(XRTable t, int index)
        {
            if (t != null && t.Rows.Count > 0 && index < t.Rows[0].Cells.Count) t.Rows[0].Cells[index].Text = Dash;
        }

        // a count table as the file keeps it: every group's name, count and share a dash, the title row and "Total" as they are. Its
        // rows stay (AqBreakdown makes them again when it prints): cut down to one row, the 21.1 printer put the tables on a page
        // of their own even where they fit before (2-Dec-2026, Employee Profile: 23 pages instead of 22), though their sizes printed
        // the same.
        static void DashedRows(XRTable t)
        {
            for (int r = 1; r < t.Rows.Count; r++)
            {
                XRTableRow row = t.Rows[r];
                bool total = r == t.Rows.Count - 1;
                for (int i = total ? 1 : 0; i < row.Cells.Count; i++) row.Cells[i].Text = Dash;
            }
        }

        static SqlColumn ColumnOf(string field, Dictionary<string, SqlColumn> columns, Dictionary<string, string> renames)
        {
            if (columns == null || field == null) return null;
            string name;
            if (!renames.TryGetValue(field, out name)) name = field;
            SqlColumn c;
            return columns.TryGetValue(name, out c) ? c : null;
        }

        // a chart's kind: the plan's when the plan has it, else what the chart is
        static string ChartKind(XRChart ch, DataReportPlan plan, string field)
        {
            int i;
            if (int.TryParse((ch.Name ?? "").Substring("aiChart".Length), out i) && i >= 0 && i < plan.Charts.Count &&
                string.Equals(plan.Charts[i].Field, field, StringComparison.OrdinalIgnoreCase))
                return plan.Charts[i].Kind;
            if (ch.Series.Count > 1) return "bell";
            if (ch.Series.Count == 0) return "";
            object view = ch.Series[0].View;
            if (view is global::DevExpress.XtraCharts.PieSeriesView) return "pie";
            if (view is global::DevExpress.XtraCharts.LineSeriesView) return "line";
            var xy = ch.Diagram as global::DevExpress.XtraCharts.XYDiagram;
            return xy != null && xy.Rotated ? "across" : "bars";
        }

        // a number column's format (2-Dec-2026, the review: a column of whole numbers on the day it was made may have halves
        // later): amounts (they had cents) keep 2 decimals; other numbers print whole when they are and show their decimals when
        // the database type has them ("10", "10.5" - never rounded away); whole-number types print whole
        static string NumberFormat(DataReportPlan plan, string field, Dictionary<string, SqlColumn> columns, Dictionary<string, string> renames)
        {
            DataReportColumn col = plan.Columns.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase));
            SqlColumn c = ColumnOf(field, columns, renames);
            string kind = col != null ? col.Kind : "number";
            if (c == null) return kind == "amount" ? "#,##0.00" : "#,##0.##";
            return NumberFormat(kind, c);
        }

        static string NumberFormat(string kind, SqlColumn c)
        {
            if (!Decimals(c)) return "#,##0";
            return kind == "amount" ? "#,##0.00" : "#,##0.##";
        }

        static bool Decimals(SqlColumn c)
        {
            string t = (c.Type ?? "").ToLowerInvariant();
            if (t.StartsWith("float") || t.StartsWith("real") || t.StartsWith("money") || t.StartsWith("smallmoney")) return true;
            if (t.StartsWith("decimal") || t.StartsWith("numeric")) return c.Scale > 0;
            return false;
        }

        static string FormatOf(DataReportColumn col, SqlColumn c)
        {
            if (c == null)
            {
                // not described: by the drawing's own kinds, numbers never rounded away
                if (col.Kind == "date") return "dd-MMM-yyyy";
                if (col.Kind == "amount") return "#,##0.00";
                if (col.Kind == "number") return "#,##0.##";
                return null;
            }
            string t = (c.Type ?? "").ToLowerInvariant();
            bool dated = t.StartsWith("date") || t.StartsWith("smalldatetime");
            bool numeric = t.StartsWith("int") || t.StartsWith("bigint") || t.StartsWith("smallint") || t.StartsWith("tinyint") || t.StartsWith("decimal") ||
                           t.StartsWith("numeric") || t.StartsWith("float") || t.StartsWith("real") || t.StartsWith("money") || t.StartsWith("smallmoney");
            if (col.Kind == "date" && dated) return "dd-MMM-yyyy";
            if ((col.Kind == "number" || col.Kind == "amount") && numeric) return NumberFormat(col.Kind, c);
            return null;    // text: as it comes
        }

        static string FontNameOf(object title)
        {
            if (title == null) return null;
            object f = title.GetType().GetProperty("Font")?.GetValue(title, null);
            return f?.GetType().GetProperty("Name")?.GetValue(f, null) as string;
        }

        // a chart taken out: when nothing else stands beside it, what is under it moves up into its place
        static void RemoveClosingGap(XRControl gone)
        {
            XRControl parent = gone.Parent;
            float top = gone.TopF, bottom = gone.TopF + gone.HeightF;
            parent.Controls.Remove(gone);
            if (parent.Controls.Cast<XRControl>().Any(c => c.TopF < bottom && c.TopF + c.HeightF > top)) return;
            float shift = gone.HeightF + 16;
            foreach (XRControl c in parent.Controls.Cast<XRControl>().Where(c => c.TopF >= bottom)) c.TopF -= shift;
            var band = parent as Band;
            if (band != null) band.HeightF = Math.Max(0, band.HeightF - shift);
        }

        static string Vb(string s) { return s == null ? "\"\"" : "\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\""; }

        // the SQL as a VB string, line by line: not a character of the query changed
        static string VbLines(string s)
        {
            string[] lines = s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            return string.Join(" & vbCrLf & ", lines.Select(l => "\"" + l.Replace("\"", "\"\"") + "\""));
        }

        static string Script(Query q, string sqlTpl, List<string> args, string body)
        {
            var vb = new StringBuilder();
            vb.AppendLine("Imports System.Data");
            vb.AppendLine("Imports System.Collections.Generic");
            vb.AppendLine("Imports ePlatform.CommonClasses");
            vb.AppendLine("Imports MecWise.XtraReportCommon");
            vb.AppendLine("");
            vb.AppendLine("' Report template made by AI Pal from the Adhoc Query " + Vb(q.Title) + " (" + q.Id + ") on " +
                          DateTime.Now.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) + ".");
            vb.AppendLine("' It fetches the rows when it prints, with the report screen's boxes, and works out every number then.");
            vb.AppendLine("Private Sub AqTemplate_BeforePrint(ByVal sender As Object, ByVal e As System.Drawing.Printing.PrintEventArgs)");
            vb.AppendLine("  Dim xr As XtraReport = CType(sender, XtraReport)");
            vb.AppendLine("  Dim rpt As Report = CommonFunctions.CurrentReport");
            vb.AppendLine("  Dim sql As String = " + VbLines(sqlTpl));
            vb.AppendLine("  sql = rpt.DBSession.SqlExpr(sql" + string.Concat(args.Select(a => ", " + a)) + ")");
            vb.AppendLine("  Dim dt As DataTable = rpt.GetDataSet(sql)");
            vb.Append(body);
            vb.AppendLine("End Sub");
            vb.Append(Helpers);
            return vb.ToString();
        }

        // the script's helpers, the same in every template (checked with the site's 21.1 print code, 2-Dec-2026)
        const string Helpers = @"
Private Function AqBoxText(ByVal xr As XtraReport, ByVal name As String) As Object
  Dim v As Object = xr.Parameters(name).Value
  If v Is Nothing OrElse Convert.ToString(v).Trim() = """" Then Return Nothing
  Return Convert.ToString(v)
End Function

Private Function AqBoxDate(ByVal xr As XtraReport, ByVal name As String) As Object
  Dim v As Object = xr.Parameters(name).Value
  If v Is Nothing OrElse Not TypeOf v Is DateTime Then Return Nothing
  If CType(v, DateTime).Year < 1900 Then Return Nothing
  Return v
End Function

Private Function AqBoxNumber(ByVal xr As XtraReport, ByVal name As String) As Object
  Dim v As Object = xr.Parameters(name).Value
  If v Is Nothing OrElse Convert.ToString(v).Trim() = """" Then Return Nothing
  Dim d As Decimal
  If Decimal.TryParse(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, d) Then Return d
  Return Nothing
End Function

Private Sub AqRename(ByVal dt As DataTable, ByVal name As String, ByVal field As String)
  If dt.Columns.Contains(name) AndAlso Not dt.Columns.Contains(field) Then dt.Columns(name).ColumnName = field
End Sub

Private Sub AqFeed(ByVal xr As XtraReport, ByVal name As String, ByVal dt As DataTable)
  Dim b As DetailReportBand = TryCast(xr.FindControl(name, True), DetailReportBand)
  If Not b Is Nothing Then b.DataSource = dt
End Sub

Private Sub AqFeedCharts(ByVal xr As XtraReport, ByVal dt As DataTable)
  For Each c As XRChart In xr.AllControls(Of XRChart)()
    If c.DataSource Is Nothing Then c.DataSource = dt
  Next
End Sub

Private Sub AqText(ByVal xr As XtraReport, ByVal name As String, ByVal text As String)
  Dim c As XRControl = xr.FindControl(name, True)
  If Not c Is Nothing Then c.Text = text
End Sub

Private Sub AqCell(ByVal xr As XtraReport, ByVal name As String, ByVal index As Integer, ByVal text As String)
  Dim t As XRTable = TryCast(xr.FindControl(name, True), XRTable)
  If Not t Is Nothing AndAlso t.Rows.Count > 0 AndAlso index < t.Rows(0).Cells.Count Then t.Rows(0).Cells(index).Text = text
End Sub

Private Function AqRecords(ByVal n As Integer) As String
  Return n.ToString(""N0"", System.Globalization.CultureInfo.InvariantCulture) & If(n = 1, "" record"", "" records"")
End Function

Private Function AqCount(ByVal dt As DataTable) As String
  Return dt.Rows.Count.ToString(""N0"", System.Globalization.CultureInfo.InvariantCulture)
End Function

Private Function AqValue(ByVal v As Object, ByVal fmt As String) As String
  If v Is Nothing OrElse v Is DBNull.Value Then Return """"
  If TypeOf v Is DateTime Then Return CType(v, DateTime).ToString(If(fmt = """", ""dd-MMM-yyyy"", fmt), System.Globalization.CultureInfo.InvariantCulture)
  If fmt <> """" AndAlso (TypeOf v Is Decimal OrElse TypeOf v Is Double OrElse TypeOf v Is Single OrElse TypeOf v Is Integer OrElse TypeOf v Is Long OrElse TypeOf v Is Short OrElse TypeOf v Is Byte) Then
    Return Convert.ToDecimal(v).ToString(fmt, System.Globalization.CultureInfo.InvariantCulture)
  End If
  Return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture).Trim()
End Function

' how many different values, a blank counting as one - as the lightbulb counts them (COUNT(DISTINCT ISNULL(col, ''))), so the
' printed number is the one its preview showed (2-Dec-2026, the first print from the report screen: 19 against the preview's 20)
Private Function AqDistinct(ByVal dt As DataTable, ByVal field As String) As String
  Dim seen As New Dictionary(Of String, Boolean)
  If dt.Columns.Contains(field) Then
    For Each r As DataRow In dt.Rows
      seen(AqValue(r(field), """").ToUpperInvariant()) = True
    Next
  End If
  Return seen.Count.ToString(""N0"", System.Globalization.CultureInfo.InvariantCulture)
End Function

Private Function AqSum(ByVal dt As DataTable, ByVal field As String, ByVal fmt As String) As String
  Dim total As Decimal = 0
  If dt.Columns.Contains(field) Then
    For Each r As DataRow In dt.Rows
      If Not r(field) Is DBNull.Value Then
        Try
          total += Convert.ToDecimal(r(field), System.Globalization.CultureInfo.InvariantCulture)
        Catch
        End Try
      End If
    Next
  End If
  Return total.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture)
End Function

Private Function AqSame(ByVal dt As DataTable, ByVal field As String, ByVal fmt As String) As String
  If Not dt.Columns.Contains(field) OrElse dt.Rows.Count = 0 Then Return """"
  Dim first As String = AqValue(dt.Rows(0)(field), fmt)
  For Each r As DataRow In dt.Rows
    If String.Compare(AqValue(r(field), fmt), first, True) <> 0 Then Return ""Various""
  Next
  Return first
End Function

Private Function AqCopyCell(ByVal p As XRTableCell, ByVal text As String) As XRTableCell
  Dim c As New XRTableCell()
  c.Text = text
  c.WidthF = p.WidthF
  c.Font = p.Font
  c.ForeColor = p.ForeColor
  c.BackColor = p.BackColor
  c.Borders = p.Borders
  c.BorderColor = p.BorderColor
  c.BorderWidth = p.BorderWidth
  c.BorderDashStyle = p.BorderDashStyle
  c.Padding = p.Padding
  c.TextAlignment = p.TextAlignment
  c.WordWrap = p.WordWrap
  c.StyleName = p.StyleName
  Return c
End Function

' a count table: a row per value of the field, biggest first, past 20 the rest as ""Others (n)""; the total row last
Private Sub AqBreakdown(ByVal xr As XtraReport, ByVal name As String, ByVal dt As DataTable, ByVal field As String)
  Dim t As XRTable = TryCast(xr.FindControl(name, True), XRTable)
  If t Is Nothing OrElse t.Rows.Count < 3 Then Return
  Dim counts As New Dictionary(Of String, Integer)
  If dt.Columns.Contains(field) Then
    For Each r As DataRow In dt.Rows
      Dim s As String = AqValue(r(field), """")
      If s = """" Then s = ""(Blank)""
      If counts.ContainsKey(s) Then counts(s) += 1 Else counts(s) = 1
    Next
  End If
  Dim keys As New List(Of String)(counts.Keys)
  keys.Sort(Function(a As String, b As String)
              If counts(a) <> counts(b) Then Return counts(b).CompareTo(counts(a))
              Return String.CompareOrdinal(a, b)
            End Function)
  Dim names As New List(Of String)
  Dim values As New List(Of Integer)
  For i As Integer = 0 To keys.Count - 1
    If keys.Count > 20 AndAlso i >= 19 Then Exit For
    names.Add(keys(i))
    values.Add(counts(keys(i)))
  Next
  If keys.Count > 20 Then
    Dim rest As Integer = 0
    For i As Integer = 19 To keys.Count - 1
      rest += counts(keys(i))
    Next
    names.Add(""Others ("" & (keys.Count - 19).ToString() & "")"")
    values.Add(rest)
  End If
  Dim all As Integer = Math.Max(1, dt.Rows.Count)
  Dim pattern As XRTableRow = t.Rows(1)
  Dim totalRow As XRTableRow = t.Rows(t.Rows.Count - 1)
  Dim height As Single = t.Rows(0).HeightF + totalRow.HeightF
  t.BeginInit()
  While t.Rows.Count > 2
    t.Rows.RemoveAt(1)
  End While
  For i As Integer = 0 To names.Count - 1
    Dim row As New XRTableRow()
    row.HeightF = pattern.HeightF
    Dim pct As Double = 100.0 * values(i) / all
    row.Cells.Add(AqCopyCell(pattern.Cells(0), names(i)))
    row.Cells.Add(AqCopyCell(pattern.Cells(1), values(i).ToString(""N0"", System.Globalization.CultureInfo.InvariantCulture)))
    row.Cells.Add(AqCopyCell(pattern.Cells(2), If(pct < 0.05, ""<0.1%"", pct.ToString(""0.0"", System.Globalization.CultureInfo.InvariantCulture) & ""%"")))
    t.Rows.Insert(t.Rows.Count - 1, row)
    height += pattern.HeightF
  Next
  totalRow.Cells(1).Text = dt.Rows.Count.ToString(""N0"", System.Globalization.CultureInfo.InvariantCulture)
  totalRow.Cells(2).Text = ""100.0%""
  t.EndInit()
  t.HeightF = height
End Sub

' the band of the count tables fits them again: as tall as its lowest item, and a little more
Private Sub AqFitBand(ByVal xr As XtraReport, ByVal name As String)
  Dim c As XRControl = xr.FindControl(name, True)
  If c Is Nothing OrElse c.Band Is Nothing Then Return
  Dim bottom As Single = 0
  For Each x As XRControl In c.Band.Controls
    bottom = Math.Max(bottom, x.TopF + x.HeightF)
  Next
  c.Band.HeightF = bottom + 8
End Sub
";
    }
}

namespace MecWise.Blazor.Api.Services
{
    /// <summary>
    /// The Adhoc Query (NEW) page's calls for its lightbulb report in a Report Design agent's design (19-Nov-2026;
    /// EPFV6_ADHOC_QUERY.js through EpfScreen/ExecServerFunction, assembly MecWise.Blazor.Api.Services). Every call checks
    /// the session again: the agent must be one the user may use (AgentService, the chat's own rule) and the run the user's own.
    /// </summary>
    public class AIPAL_QUERY_REPORT : ScreenService
    {
        /// <summary>The Report Design agents the user may pick: { ok, agents: [{ key, name, look, lookName, colour, font, logo, template }] }.</summary>
        public JObject ReportAgents()
        {
            try
            {
                return new JObject { ["ok"] = true, ["agents"] = new AgentService(ClientSession).ReportDesignAgents() };
            }
            catch (Exception ex)
            {
                WriteLog(ex);
                return new JObject { ["ok"] = false, ["agents"] = new JArray(), ["message"] = "The design agents could not be read." };
            }
        }

        /// <summary>A page of the run drawn in the agent's design and the look ("" = the agent's own): QueryReportDesign.Design.</summary>
        public JObject DesignPage(string runNo, string agentKey, string look, int page)
        {
            return DesignPage(runNo, agentKey, look, page, null);
        }

        /// <summary>The same with the charts picked in the popup on page 1 (20-Nov-2026): charts = JSON [{field, kind, colour}].</summary>
        public JObject DesignPage(string runNo, string agentKey, string look, int page, string charts)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                return QueryReportDesign.Design(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, agentName, look, page, CopierFor(agentKey),
                                                QueryReportDesign.ChartsAsked(charts));
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>The designed report as a file, kind "pdf" or "repx": { ok, fileName, mime, data }.</summary>
        public JObject DesignFile(string runNo, string agentKey, string look, string kind)
        {
            return DesignFile(runNo, agentKey, look, kind, null);
        }

        /// <summary>The same with the charts picked in the popup (20-Nov-2026).</summary>
        public JObject DesignFile(string runNo, string agentKey, string look, string kind, string charts)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                return QueryReportDesign.DesignedFile(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look, kind, CopierFor(agentKey),
                                                      QueryReportDesign.ChartsAsked(charts));
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>The chart picker's cards (20-Nov-2026): QueryReportDesign.ChartCards.</summary>
        public JObject ChartCards(string runNo, string agentKey, string look)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                return QueryReportDesign.ChartCards(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look, CopierFor(agentKey));
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>One card's picture in a colour: { ok, png }.</summary>
        public JObject ChartCard(string runNo, string agentKey, string look, string field, string kind, string colour)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                return QueryReportDesign.ChartCard(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look, field, kind, colour, CopierFor(agentKey));
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>
        /// "Change it in AI Pal" (round 3, 19-Nov-2026): the report as the popup shows it, in that look, put in a new AI Pal chat
        /// with the agent as the agent's own report (version 1, ready for changes in the user's words). { ok, chat (its run
        /// number), agentKey } - the page then opens the agent's chat, which shows its newest conversation: this one;
        /// { ok: false, working: true, message } while the AI still copies the design template; { ok: false, message }.
        /// </summary>
        public JObject HandOver(string runNo, string agentKey, string look)
        {
            return HandOver(runNo, agentKey, look, null);
        }

        /// <summary>The same with the charts the popup shows (20-Nov-2026): they go along to the chat.</summary>
        public JObject HandOver(string runNo, string agentKey, string look, string charts)
        {
            return HandOver(runNo, agentKey, look, charts, null);
        }

        /// <summary>The same with the page's saved Adhoc Query (2-Dec-2026): the chat's report remembers it and its run, so AI
        /// Pal's own download of it is a report template too (QueryReportTemplate; the user's "same rule").</summary>
        public JObject HandOver(string runNo, string agentKey, string look, string charts, string queryId)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                bool working;
                JArray asked = QueryReportDesign.ChartsAsked(charts);
                QueryReportDesign.ChatCopy c = QueryReportDesign.ForChat(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look, CopierFor(agentKey),
                                                                         asked, out working);
                if (c == null)
                    return new JObject { ["ok"] = false, ["working"] = true, ["message"] = "The design template is still being copied. Try again in a moment." };
                RememberQuery(c, runNo, queryId);

                string file = QueryReportDesign.FileName(c.Title) + ".repx";
                bool template = c.Look == QueryReportDesign.TemplateLook;
                string intro = "<p>Here is your report \"" + Html(c.Title) + "\" from Adhoc Query (" + c.Records.ToString("N0") + (c.Records == 1 ? " record" : " records") +
                               "), " + (template ? "with the design template \"" + Html(style.TemplateName) + "\" copied by the AI"
                                                 : "in the " + Html(ReportLooks.Name(c.Look)) + " look") +
                               (c.Charts > 0 ? ", with " + (c.Charts == 1 ? "a chart" : c.Charts + " charts") + " on page 1" : "") +
                               ". Tell me what to change, for example \"use green\" or \"make the title bigger\", or upload a sample report to copy its look.</p>";
                List<string> folders;
                try { folders = ReportDesigner.SiteReportFolders(); }
                catch (Exception) { folders = new List<string>(); }
                // version 1 remembers the popup's look and charts it came with: the popup tells later whether AI Pal's newest is
                // still its own (23-Nov-2026)
                string reply = ReportDesignPlugin.HandedOverReply(file, c.Repx, c.Look, c.Made, "from Adhoc Query: " + c.Title + ", " + c.Records + " records", intro,
                                                                  template ? "design template copied by the AI · from Adhoc Query" : "from Adhoc Query", folders,
                                                                  1, QueryReportDesign.LightbulbOf(style, look, asked), null);
                string problem;
                string chat = new AgentService(ClientSession).HandOverReport(agentKey, c.Title + " (Adhoc Query)", file, c.Repx, reply, out problem);
                if (chat == null) return new JObject { ["ok"] = false, ["message"] = problem + " Try again in a moment." };
                return new JObject { ["ok"] = true, ["chat"] = chat, ["version"] = 1, ["agentKey"] = agentKey, ["agentName"] = agentName };
            }
            catch (Exception ex)
            {
                JObject f = Failed(ex);
                if (!(ex is QueryReportException) && !(ex.InnerException is QueryReportException))
                    f["message"] = ((string)f["message"]).Replace("The report could not be drawn", "The report could not be put in AI Pal");
                return f;
            }
        }

        // ---- the chat the report went to (23-Nov-2026): the popup waits behind AI Pal and asks how it stands when AI Pal closes ----

        /// <summary>How the chat stands (QueryReportDesign.ChatState): look and charts = the popup's version as it shows it now
        /// (charts: JSON [{field, kind, colour}]). { ok: false, gone: true, message } when the chat can't be used any more.</summary>
        public JObject ChatState(string agentKey, string chat, string look, string charts)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                List<ReportVersion> versions;
                string keyCode, problem;
                if (new AgentService(ClientSession).ReportChat(agentKey, chat, out versions, out keyCode, out problem) == null)
                    return new JObject { ["ok"] = false, ["gone"] = true, ["message"] = problem };
                JObject state = QueryReportDesign.ChatState(versions, style, look, QueryReportDesign.ChartsAsked(charts));
                if (state["ok"]?.Type == JTokenType.Boolean && !(bool)state["ok"]) state["gone"] = true;
                return state;
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>A page of AI Pal's version N of the report, drawn again from the chat's record of it (no AI).</summary>
        public JObject ChatPage(string agentKey, string chat, int version, int page)
        {
            try
            {
                string agentName;
                StyleOf(agentKey, out agentName);
                List<ReportVersion> versions;
                string keyCode, problem;
                ReportDesignPlugin plugin = new AgentService(ClientSession).ReportChat(agentKey, chat, out versions, out keyCode, out problem);
                if (plugin == null) return new JObject { ["ok"] = false, ["gone"] = true, ["message"] = problem };
                return QueryReportDesign.ChatPage(DB.CoyID, DB.LogonUser, chat, versions, plugin, version, page);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>AI Pal's version N as a file, kind "pdf" or "repx": { ok, fileName, mime, data }.</summary>
        public JObject ChatFile(string agentKey, string chat, int version, string kind)
        {
            try
            {
                string agentName;
                StyleOf(agentKey, out agentName);
                List<ReportVersion> versions;
                string keyCode, problem;
                ReportDesignPlugin plugin = new AgentService(ClientSession).ReportChat(agentKey, chat, out versions, out keyCode, out problem);
                if (plugin == null) return new JObject { ["ok"] = false, ["gone"] = true, ["message"] = problem };
                return QueryReportDesign.ChatFile(DB.CoyID, DB.LogonUser, chat, versions, plugin, version, kind);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>
        /// The report as a REPORT TEMPLATE (2-Dec-2026, QueryReportTemplate): the look and charts the popup shows, no rows inside -
        /// the saved Adhoc Query's SQL and boxes instead (queryId: the page's QueryID; the run must come from that query as it is
        /// now). { ok, fileName, mime, data, notes: [what the user should know, in plain words] }.
        /// </summary>
        public JObject TemplateFile(string runNo, string agentKey, string look, string charts, string queryId)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                QueryReportTemplate.Query q = QueryReportTemplate.LoadQuery(DB, queryId);
                QueryReportTemplate.CheckRun(DB, DB.CoyID, runNo, q);
                JObject file = QueryReportDesign.DesignedFile(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look, "repx", CopierFor(agentKey),
                                                              QueryReportDesign.ChartsAsked(charts));
                return Template(file, q, runNo);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>AI Pal's version N of the report as a REPORT TEMPLATE (2-Dec-2026, the user: "same rule" for AI Pal):
        /// runNo, queryId - the lightbulb run the chat was made from and its saved Adhoc Query.</summary>
        public JObject ChatTemplateFile(string agentKey, string chat, int version, string runNo, string queryId)
        {
            try
            {
                QueryReportTemplate.Query q = QueryReportTemplate.LoadQuery(DB, queryId);
                QueryReportTemplate.CheckRun(DB, DB.CoyID, runNo, q);
                JObject file = ChatFile(agentKey, chat, version, "repx");
                return Template(file, q, runNo);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        JObject Template(JObject file, QueryReportTemplate.Query q, string runNo)
        {
            if (file == null || (file["ok"]?.Type == JTokenType.Boolean && !(bool)file["ok"]) || file["data"] == null) return file;
            byte[] repx = Convert.FromBase64String((string)file["data"]);
            QueryReportTemplate.Result made = QueryReportTemplate.Make(repx, q, QueryReportTemplate.Describe(DB, q),
                                                                       QueryReportTemplate.RunFieldNames(DB, DB.CoyID, runNo));
            int rows = QueryReportTemplate.RunRows(DB, DB.CoyID, runNo);
            if (rows >= QueryReportTemplate.LightbulbRows)
                made.Notes.Insert(0, "It prints every matching record, not only the first " + rows.ToString("N0", CultureInfo.InvariantCulture) + ".");
            return new JObject
            {
                ["ok"] = true, ["fileName"] = (string)file["fileName"], ["mime"] = "application/octet-stream",
                ["data"] = Convert.ToBase64String(made.Repx), ["notes"] = new JArray(made.Notes)
            };
        }

        /// <summary>
        /// AI Pal's card of a report from the Adhoc Query (2-Dec-2026, the user's "same rule"): its "Report template (.repx)"
        /// button sends the card's own file (chat.js), whose plan says which saved Adhoc Query and run it came from (RememberQuery).
        /// Only the user's own run, and only the query's own SQL from the database - nothing from the file runs.
        /// { ok, fileName, mime, data, notes }.
        /// </summary>
        public JObject TemplateFromReport(string name, string repx)
        {
            try
            {
                byte[] bytes;
                try { bytes = Convert.FromBase64String(repx ?? ""); }
                catch (FormatException) { bytes = new byte[0]; }
                if (bytes.Length == 0) throw new QueryReportException("The report template can't be made: the report didn't arrive. Try again in a moment.");
                JObject made;
                string look;
                if (!ReportRecipe.TryRead(bytes, out made, out look)) throw new QueryReportException("The report template can't be made: it isn't a report made from the Adhoc Query.");
                string queryId = (string)made["query"], runNo = (string)made["run"];
                if (string.IsNullOrWhiteSpace(queryId) || string.IsNullOrWhiteSpace(runNo))
                    throw new QueryReportException("The report template can't be made here: this report was made before templates. Download it from the Adhoc Query's report instead.");
                try { QueryReportDesign.ReadRun(DB, DB.CoyID, DB.LogonUser, runNo); }
                catch (QueryReportException) { throw new QueryReportException("The report template can't be made: the Adhoc Query run it came from isn't yours, or isn't kept."); }
                QueryReportTemplate.Query q = QueryReportTemplate.LoadQuery(DB, queryId);
                QueryReportTemplate.CheckRun(DB, DB.CoyID, runNo, q);
                QueryReportTemplate.Result t = QueryReportTemplate.Make(bytes, q, QueryReportTemplate.Describe(DB, q), QueryReportTemplate.RunFieldNames(DB, DB.CoyID, runNo));
                string file = Path.GetFileName((name ?? "").Trim());
                if (!file.EndsWith(".repx", StringComparison.OrdinalIgnoreCase) || file.Length < 6) file = QueryReportDesign.FileName(q.Title) + ".repx";
                return new JObject
                {
                    ["ok"] = true, ["fileName"] = file, ["mime"] = "application/octet-stream",
                    ["data"] = Convert.ToBase64String(t.Repx), ["notes"] = new JArray(t.Notes)
                };
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        // the chat's report remembers the page's saved Adhoc Query and the run (2-Dec-2026): its plan travels with every version
        // (ReportVersion.Made), so AI Pal's own download of any version can be a report template (TemplateFromReport)
        static void RememberQuery(QueryReportDesign.ChatCopy c, string runNo, string queryId)
        {
            if (c == null || c.Made == null || string.IsNullOrWhiteSpace(queryId) || !Regex.IsMatch(queryId.Trim(), "^[0-9A-Za-z_-]{1,30}$")) return;
            c.Made = (JObject)c.Made.DeepClone();
            c.Made["query"] = queryId.Trim();
            c.Made["run"] = (runNo ?? "").Trim();
        }

        /// <summary>
        /// "Send to AI Pal" (23-Nov-2026): the popup's version - its look and charts now - added to the same chat as the report's
        /// next version, with a line from the user saying so. When AI Pal's newest version carries changes the user asked for
        /// there, the reply asks whether to add them to this one (a button each way; the agent does the rest). { ok, chat,
        /// version, asked (that question was asked) }; { ok: false, working: true, message } while the AI still copies the
        /// design template; { ok: false, gone: true, message } when the chat can't be used any more.
        /// </summary>
        public JObject SendToChat(string runNo, string agentKey, string look, string charts, string chat)
        {
            return SendToChat(runNo, agentKey, look, charts, chat, null);
        }

        /// <summary>The same with the page's saved Adhoc Query (2-Dec-2026, as HandOver).</summary>
        public JObject SendToChat(string runNo, string agentKey, string look, string charts, string chat, string queryId)
        {
            try
            {
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                var service = new AgentService(ClientSession);
                List<ReportVersion> versions;
                string keyCode, problem;
                if (service.ReportChat(agentKey, chat, out versions, out keyCode, out problem) == null)
                    return new JObject { ["ok"] = false, ["gone"] = true, ["message"] = problem };
                List<ReportVersion> mine = QueryReportDesign.LightbulbVersions(versions);
                if (mine.Count == 0) return new JObject { ["ok"] = false, ["gone"] = true, ["message"] = "That AI Pal chat has no report from the lightbulb." };

                bool working;
                JArray asked = QueryReportDesign.ChartsAsked(charts);
                QueryReportDesign.ChatCopy c = QueryReportDesign.ForChat(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look, CopierFor(agentKey), asked, out working);
                if (c == null)
                    return new JObject { ["ok"] = false, ["working"] = true, ["message"] = "The design template is still being copied. Try again in a moment." };
                RememberQuery(c, runNo, queryId);

                string file = mine[0].Report;                       // the same report: its next version
                ReportVersion newest = mine[mine.Count - 1];
                int next = mine.Max(v => v.Version) + 1;
                // the changes the user asked for in AI Pal that this version hasn't got: those AI Pal's newest carries (the charts
                // travel in their own operation, never as a wish - they stay as the popup has them)
                List<string> earlier = newest.Lightbulb != null ? new List<string>() : newest.Wishes.ToList();
                string settings = QueryReportDesign.SettingsText(c, style);
                string intro = "<p>Version " + next + " is the lightbulb's new version (" + Html(settings) + ")." +
                               (earlier.Count > 0
                                   ? " Your earlier changes in AI Pal (" + Html(ReportDesignPlugin.EarlierChangesText(earlier)) + ") are not on it."
                                   : " Tell me what to change.") + "</p>";
                List<string> folders;
                try { folders = ReportDesigner.SiteReportFolders(); }
                catch (Exception) { folders = new List<string>(); }
                string reply = ReportDesignPlugin.HandedOverReply(file, c.Repx, c.Look, c.Made, "sent from the lightbulb: " + settings, intro,
                                                                  "sent from the lightbulb", folders, next, QueryReportDesign.LightbulbOf(style, look, asked), earlier);
                if (!service.AppendReportToChat(keyCode, agentKey, chat, "Sent from the lightbulb: " + settings, file, c.Repx, reply, out problem))
                    return new JObject { ["ok"] = false, ["message"] = problem + " Try again in a moment." };
                return new JObject { ["ok"] = true, ["chat"] = chat, ["version"] = next, ["asked"] = earlier.Count > 0, ["agentKey"] = agentKey, ["agentName"] = agentName };
            }
            catch (Exception ex)
            {
                JObject f = Failed(ex);
                if (!(ex is QueryReportException) && !(ex.InnerException is QueryReportException))
                    f["message"] = ((string)f["message"]).Replace("The report could not be drawn", "The report could not be sent to AI Pal");
                return f;
            }
        }

        static string Html(string s)
        {
            return System.Net.WebUtility.HtmlEncode(s ?? "");
        }

        /// <summary>A page of today's plain report: { ok, pages, page, png }.</summary>
        public async Task<JObject> PlainPage(string runNo, int page)
        {
            try
            {
                CheckPlainAccess();
                return await QueryReportDesign.PlainPage(ClientSession, DB, DB.CoyID, DB.LogonUser, runNo, page);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>Today's plain PDF: { ok, fileName, mime, data }.</summary>
        public async Task<JObject> PlainFile(string runNo)
        {
            try
            {
                CheckPlainAccess();
                return await QueryReportDesign.PlainFile(ClientSession, DB, DB.CoyID, DB.LogonUser, runNo);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        // ------------------------------------------------------------------------------------------------ Print (25-Nov-2026)
        // The grid's Print button (QueryReportDesign, Print): the page collects the records as Print always did (EPFV6_BRWS_QUERY.
        // GenerateDataForReport), then asks the lightbulb's AI for its plan (GenerateDataForAIReport) and calls these. Each call
        // checks again that the user may print the query's report and use the agent.

        /// <summary>The design agent Print uses: { ok, agent } - the newest Report Design agent the user may use ({ key, name, look,
        /// lookName, colour, font, logo, template }), or null (no agent, or the user may not print the query's report): Print then
        /// works as it always did.</summary>
        public JObject PrintAgent()
        {
            try
            {
                JObject agent = new EpfScreenService(ClientSession).IsAuthorizedReport(QueryReportDesign.PrintReportId)
                    ? new AgentService(ClientSession).NewestReportDesignAgent() : null;
                return new JObject { ["ok"] = true, ["agent"] = (JToken)agent ?? JValue.CreateNull() };
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>Print's first look at its records: QueryReportDesign.PrintCheck.</summary>
        public JObject PrintCheck(string runNo)
        {
            try
            {
                CheckPrintAccess();
                return QueryReportDesign.PrintCheck(DB, DB.CoyID, DB.LogonUser, runNo);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>Today's Print PDF of the run: QueryReportDesign.PrintPlain.</summary>
        public async Task<JObject> PrintPlain(string runNo)
        {
            try
            {
                CheckPrintAccess();
                return await QueryReportDesign.PrintPlain(ClientSession, DB, DB.CoyID, DB.LogonUser, runNo);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>Print's summary and charts (summary: "ai", or "late" / "failed" when the lightbulb's AI didn't answer):
        /// QueryReportDesign.PrintPick, with the agent's own AI for the charts.</summary>
        public async Task<JObject> PrintPick(string runNo, string agentKey, string summary)
        {
            try
            {
                CheckPrintAccess();
                string agentName, why;
                StyleOf(agentKey, out agentName);                       // an agent the user may use
                Func<string, string, JObject, Task<JObject>> ask = new AgentService(ClientSession).ReportAgentAsk(agentKey, out why);
                return await QueryReportDesign.PrintPick(DB, DB.CoyID, DB.LogonUser, runNo, summary, ask, why);
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>Print's drawing (look "" = the agent's own, its design template when it has one): QueryReportDesign.PrintDraw.</summary>
        public JObject PrintDraw(string runNo, string agentKey, string look, string charts, string summary)
        {
            try
            {
                CheckPrintAccess();
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                return QueryReportDesign.PrintDraw(DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look, QueryReportDesign.ChartsAsked(charts),
                                                   QueryReportDesign.ByProgram(summary), CopierFor(agentKey));
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        /// <summary>Print's designed PDF: QueryReportDesign.PrintFile.</summary>
        public async Task<JObject> PrintFile(string runNo, string agentKey, string look, string charts, string summary)
        {
            try
            {
                CheckPrintAccess();
                string agentName;
                ReportStyle style = StyleOf(agentKey, out agentName);
                return await QueryReportDesign.PrintFile(ClientSession, DB, DB.CoyID, DB.LogonUser, runNo, style, agentKey, look,
                                                         QueryReportDesign.ChartsAsked(charts), QueryReportDesign.ByProgram(summary), CopierFor(agentKey));
            }
            catch (Exception ex)
            {
                return Failed(ex);
            }
        }

        // Print's PDF needs the access its download always had (Job/GenerateDirectReport of DDM-QUERY-GEN-RPT)
        void CheckPrintAccess()
        {
            if (!new EpfScreenService(ClientSession).IsAuthorizedReport(QueryReportDesign.PrintReportId))
                throw new QueryReportException("You don't have access to this query's report.");
        }

        // The AI copy of the agent's saved design template (round 2), read from the agent when first needed: one that can't be
        // made (no model set up ...) answers with why, and the report keeps the agent's look.
        Func<Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>>> CopierFor(string agentKey)
        {
            return () =>
            {
                string why;
                Func<string, byte[], Task<ReportDesignPlugin.TemplateCopy>> copy = new AgentService(ClientSession).ReportTemplateCopier(agentKey, out why);
                return copy ?? ((name, repx) => Task.FromResult(new ReportDesignPlugin.TemplateCopy { Problem = why }));
            };
        }

        ReportStyle StyleOf(string agentKey, out string agentName)
        {
            ReportStyle style = new AgentService(ClientSession).ReportDesignStyle(agentKey, out agentName);
            if (style == null) throw new QueryReportException("That design agent isn't available to you. Close this and pick another one.");
            return style;
        }

        // the lightbulb's own PDF needs the same access as its download had (Job/GenerateDirectReport)
        void CheckPlainAccess()
        {
            if (!new EpfScreenService(ClientSession).IsAuthorizedReport(QueryReportDesign.PlainReportId))
                throw new QueryReportException("You don't have access to the plain AI report.");
        }

        JObject Failed(Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            if (ex is QueryReportException) return new JObject { ["ok"] = false, ["message"] = ex.Message };
            WriteLog(ex);
            string why = Regex.Replace(ex.Message ?? "", "\\s+", " ").Trim();
            if (why.Length > 160) why = why.Substring(0, 160) + "...";
            return new JObject { ["ok"] = false, ["message"] = "The report could not be drawn (" + why + "). Try again in a moment." };
        }
    }
}

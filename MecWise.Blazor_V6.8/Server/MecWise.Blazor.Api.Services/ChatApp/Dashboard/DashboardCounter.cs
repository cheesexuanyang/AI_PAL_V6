using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>
    /// The Dashboard component's one server call (round 1, 9-Dec-2026). In: { view, dashboard (the saved card, or null for the
    /// program's picks), filters (the clicked bars: [{ chart, where:[conditions] }]) }. Out: the card to save with the form and
    /// the counted numbers - boxes and charts with their labels and values, never rows. See _build_dashboard\CONTRACT.md.
    /// Every count reads all of the view's rows for the reader's company. A click filters the whole dashboard except the chart
    /// that was clicked (it keeps all its bars, so the choice can be seen and changed), as in the prototype.
    /// Charts that read the same rows are counted together in one read (a view with joins costs about the same per read
    /// whatever is counted).
    /// </summary>
    public static partial class DashboardCounter
    {
        /// <summary>The key of an "All others" bar (the prototype's).</summary>
        public const string Others = "␟all-others";
        /// <summary>A filter on every chart (not a clicked bar): an Ad Hoc query's own conditions and filter boxes, made by the server.</summary>
        public const string EveryChart = "*";
        internal const string NotInQuery = "not shown by the query";
        /// <summary>Seconds the whole dashboard may take before it gives up.</summary>
        public static int TimeoutSeconds = 30;
        /// <summary>"Keep waiting" (10-Dec-2026): a request with { wait:true } - the reader chose to wait after the first try stopped -
        /// may take this long. The reader's other screens wait meanwhile (one request per session at a time).</summary>
        public static int WaitSeconds = 180;
        static readonly string[] Mon = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };

        public static JObject Run(string connectionString, string compCode, string requestJson)
        {
            JObject req;
            try { req = JObject.Parse(string.IsNullOrWhiteSpace(requestJson) ? "{}" : requestJson); }
            catch (Exception) { return Fail("The request is not JSON."); }
            return Run(connectionString, compCode, req, null);
        }

        /// <param name="sqlLog">When not null, every statement run is added (tests); msLog gets each one's milliseconds.</param>
        public static JObject Run(string connectionString, string compCode, JObject req, List<string> sqlLog, List<long> msLog = null)
        {
            var sw = Stopwatch.StartNew();
            string viewName = DashCond.Str(req["view"]);
            if (string.IsNullOrWhiteSpace(compCode)) return Fail("No company: sign in again.");
            bool wait = Flag(req["wait"]);
            int limit = wait ? WaitSeconds : TimeoutSeconds;
            try
            {
                using (var db = new DashDb(connectionString) { Timeout = limit, Log = sqlLog, LogMs = msLog })
                {
                    string err;
                    var v = DashboardGate.Open(db, connectionString, compCode, viewName, out err);
                    // 18-Dec-2026: "refused" = the safety check said no (not a slow or failed ask) - the Form Builder holds only this
                    // against a view, and a screen following its form's view words it as the form's view
                    if (v == null) { var no = Fail(err); no["refused"] = true; return no; }
                    viewName = v.Name;
                    // Ad Hoc (10-Dec-2026): a query shows some of its view's columns; the dashboard uses only those ({ columns:[...] },
                    // set by the server from the query, never by the reader)
                    if (req["columns"] is JArray only && only.Count > 0)
                    {
                        var keep = new HashSet<string>(only.Select(t => DashCond.Str(t)), StringComparer.OrdinalIgnoreCase);
                        foreach (var c in v.Columns) if (c.LeftOut == null && !keep.Contains(c.Name)) c.LeftOut = NotInQuery;
                    }
                    var res = new JObject
                    {
                        ["ok"] = true, ["view"] = v.Name, ["caption"] = v.Caption, ["source"] = v.Source,
                        ["leftOut"] = new JArray(v.Columns.Where(c => !c.Usable && c.LeftOut != "the company column" && c.LeftOut != NotInQuery)
                                                          .Select(c => (object)new JObject { ["col"] = c.Name, ["why"] = c.LeftOut }).ToArray()),
                        // personal columns (race, religion, marital status): own chart only, not clickable, whole company only
                        ["personal"] = new JArray(v.Columns.Where(c => c.Usable && c.Personal).Select(c => (object)c.Name).ToArray())
                    };
                    // what people call each column (filter chips: "GENDER_DESC: Male" reads as the view's own caption)
                    var caps = new JObject();
                    foreach (var c in v.Columns.Where(c => c.Usable)) caps[c.Name] = c.Caption;
                    res["captions"] = caps;
                    // the Form Builder's View box: { view, checkOnly:true } -> can it be used, and how many rows (nothing picked or counted)
                    bool checkOnly = Flag(req["checkOnly"]);
                    // "Make my own chart" (14-Dec-2026): the values of one column for its "Only where" box (no copy needed)
                    if (req["ownValues"] != null && req["ownValues"].Type != JTokenType.Null)
                    {
                        string verr;
                        var vals = OwnValues(db, v, compCode, DashCond.Str(req["ownValues"]), req["dashboard"] as JObject, out verr);
                        if (vals == null) return Fail(verr);
                        res["values"] = vals;
                        return Done(res, db, sw);
                    }
                    // a view of up to CopyUpTo rows is read once into a copy, and everything below counts from the copy
                    long all = checkOnly ? -1 : DashboardPicker.Copy(db, v, compCode);
                    if (all < 0) all = DashboardPicker.L(db.Rows("SELECT COUNT_BIG(*) FROM " + DashSql.From(v) + " WHERE [COMP_CODE] = @c", DashDb.P("@c", compCode))[0][0]);
                    res["rowsAll"] = all;
                    if (checkOnly) return Done(res, db, sw);
                    if (all < 2)
                    {
                        res[all == 0 ? "empty" : "one"] = true;
                        res["message"] = all == 0 ? "There are no records in " + v.Name + " for your company."
                                                  : "There is one record in " + v.Name + " for your company: a dashboard needs more than one.";
                        return Done(res, db, sw);
                    }

                    var notes = new List<string>();
                    DashCard card;
                    var saved = req["dashboard"] as JObject;
                    // the Form Builder's slider "Pick columns" list ({ view, dashboard, sliderList:true }, 17-Dec-2026): nothing counted
                    if (Flag(req["sliderList"]))
                    {
                        var lc = saved != null ? DashCard.Parse(saved, v, notes) : DashboardPicker.Pick(db, v, compCode, all);
                        res["slider"] = SliderList(db, v, compCode, all, lc);
                        return Done(res, db, sw);
                    }
                    // the Design window's "Add a chart" list: { view, dashboard, suggestOnly:true } -> { more:[chart, ...] }, nothing counted.
                    // With ownColumns:true it also carries the boxes of "Make my own chart" (the columns, the years) as { own }.
                    if (req["suggestOnly"] != null && req["suggestOnly"].Type == JTokenType.Boolean && (bool)req["suggestOnly"])
                    {
                        var onCard = saved != null ? DashCard.Parse(saved, v, notes) : new DashCard();
                        var more = DashboardPicker.Suggest(db, v, compCode, all, onCard);
                        res["more"] = new JArray(more.Select(c => { var o = c.ToJson(); o.Remove("id"); return (object)o; }).ToArray());
                        if (Flag(req["ownColumns"])) res["own"] = OwnColumns(db, v, compCode, all);
                        return Done(res, db, sw);
                    }
                    // "Make my own chart": { view, dashboard, own:{ m, people, by, byKind, split, splitKind, year, oc, ov } } -> the program
                    // picks the chart for the boxes and counts it alone (the Preview); its "dashboard" is a one-chart card ("pv").
                    var ownReq = req["own"] as JObject;
                    if (ownReq != null)
                    {
                        string none;
                        card = OwnCard(db, v, compCode, ownReq, saved, notes, out none);
                        if (card == null) { res["own"] = new JObject { ["message"] = none }; return Done(res, db, sw); }
                        res["by"] = "own";
                    }
                    else if (saved != null) { card = DashCard.Parse(saved, v, notes); res["by"] = "saved"; }
                    else { card = DashboardPicker.Pick(db, v, compCode, all); res["by"] = "program"; }

                    var filters = ownReq != null ? new List<Filter>() : ParseFilters(req["filters"], card, v, out err);
                    if (filters == null) return Fail(err);
                    // the slider (17-Dec-2026): its range filters every box and chart; what it draws is added after the counts
                    SliderAsk slider = null;
                    if (ownReq == null && req["slider"] is JObject sj)
                    {
                        slider = SliderStart(db, v, compCode, all, sj, card, out err);
                        if (slider == null && err != null) return Fail(err);
                        if (slider != null && slider.Range != null) filters.Add(slider.Range);
                    }

                    var x = new Ctx { Db = db, V = v, Comp = compCode, Card = card, Filters = filters };
                    var plan = Plan(x);
                    long rows;
                    res["boxes"] = Boxes(x, plan, out rows);
                    res["rows"] = rows;
                    res["charts"] = Charts(x, plan, notes);
                    if (slider != null) res["slider"] = SliderAnswer(x, slider, rows);
                    // 14-Dec-2026: why a balance total is each one's latest figure (the own chart's notes already say it)
                    string balNote = ownReq != null ? null : DashSql.BalanceNote(v, card);
                    if (balNote != null) notes.Insert(0, balNote);
                    res["notes"] = new JArray(notes.Cast<object>().ToArray());
                    res["dashboard"] = card.ToJson(v);
                    return Done(res, db, sw);
                }
            }
            catch (SqlException e) when (e.Number == -2)
            {
                // the first try: the reader may choose to wait longer ("Keep waiting" sends { wait:true }); after that, it stops for good
                if (!wait)
                    return new JObject
                    {
                        ["ok"] = false, ["slow"] = true, ["title"] = "This dashboard is taking a while",
                        ["error"] = viewName + " is slow to read, so the dashboard stopped after " + TimeoutSeconds + " seconds. Keep waiting to count it " +
                                    "again for up to " + Minutes(WaitSeconds) + " - your other MecWise screens wait until it finishes."
                    };
                return new JObject
                {
                    ["ok"] = false, ["slow"] = true, ["waited"] = true,
                    ["error"] = "Counting " + viewName + " took longer than " + Minutes(WaitSeconds) + ", so the dashboard stopped. The view is too slow " +
                                "to read in full: a smaller view (fewer rows or joins) will work."
                };
            }
            catch (Exception e)
            {
                return Fail("The dashboard could not be counted: " + e.Message);
            }
        }

        static JObject Fail(string error) { return new JObject { ["ok"] = false, ["error"] = error }; }
        static bool Flag(JToken t) { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
        static string Minutes(int seconds) { return seconds % 60 == 0 ? (seconds / 60) + (seconds == 60 ? " minute" : " minutes") : seconds + " seconds"; }
        static JObject Done(JObject res, DashDb db, Stopwatch sw) { res["ms"] = sw.ElapsedMilliseconds; res["reads"] = db.Queries; return res; }

        // ---------- the clicked bars ----------
        sealed class Filter { public string Chart; public List<DashCond> Where; }

        /// <summary>The filters the screen sends back: each names its chart and the conditions that chart handed out. A filter may only
        /// use the columns its chart shows, so a click cannot narrow the counts to something the dashboard does not show.</summary>
        static List<Filter> ParseFilters(JToken t, DashCard card, DashView v, out string err)
        {
            err = null;
            var list = new List<Filter>();
            if (t == null || t.Type == JTokenType.Null) return list;
            var arr = t as JArray;
            if (arr == null || arr.Count > 10) { err = "The filters are not a list of at most 10."; return null; }
            foreach (var ft in arr)
            {
                var fo = ft as JObject;
                // a filter on every chart (an Ad Hoc query's conditions): any usable, non-personal column; it applies to every chart
                if (fo != null && DashCond.Str(fo["chart"]) == EveryChart)
                {
                    var all = new Filter { Chart = EveryChart, Where = new List<DashCond>() };
                    foreach (var wt in (fo["where"] as JArray ?? new JArray()))
                    {
                        string why;
                        var d = DashCond.Parse(wt, v, out why);
                        if (d == null) { err = "A condition of the query cannot be used: " + why + "."; return null; }
                        all.Where.Add(d);
                    }
                    if (all.Where.Count == 0 || all.Where.Count > 6) { err = "A filter needs 1 to 6 conditions."; return null; }
                    list.Add(all);
                    continue;
                }
                var ch = fo == null ? null : card.Charts.FirstOrDefault(c => c.Id == DashCond.Str(fo["chart"]));
                if (ch == null) { err = "A filter names a chart that is not on the dashboard."; return null; }
                var cols = new HashSet<string>(ch.FilterColumns(), StringComparer.OrdinalIgnoreCase);
                var f = new Filter { Chart = ch.Id, Where = new List<DashCond>() };
                foreach (var wt in (fo["where"] as JArray ?? new JArray()))
                {
                    string why;
                    var d = DashCond.Parse(wt, v, out why);
                    if (d == null) { err = "A filter cannot be used: " + why + "."; return null; }
                    if (!cols.Contains(d.Col)) { err = "A filter may only use the columns of its chart (" + d.Col + " is not on “" + ch.Title + "”)."; return null; }
                    f.Where.Add(d);
                }
                if (f.Where.Count == 0 || f.Where.Count > 6) { err = "A filter needs 1 to 6 conditions."; return null; }
                list.Add(f);
            }
            // every value is a parameter, and one read takes at most 2,100
            if (list.SelectMany(f => f.Where).Sum(d => (d.In ?? d.NotIn ?? new List<string>()).Count + 2) > 1500) { err = "Too many filters at once: clear some and try again."; return null; }
            return list;
        }

        // ---------- what every read shares ----------
        sealed class Sqlw
        {
            public readonly Dictionary<string, object> Ps = new Dictionary<string, object>();
            readonly List<string> _parts = new List<string>(), _pre = new List<string>();
            public string Param(object v) { string n = "@p" + Ps.Count; Ps[n] = v; return n; }
            public void Add(string part) { _parts.Add(part); }
            /// <summary>A view with marked balances (14-Dec-2026): a chart's own conditions choose its records BEFORE each balance's latest
            /// record is found (DashSql.From), so "in force in 2025" reads each one's latest record in 2025. Also kept in the WHERE.</summary>
            public void AddPre(string part) { _pre.Add(part); _parts.Add(part); }
            public string PreSql { get { return _pre.Count == 0 ? null : string.Join(" AND ", _pre); } }
            /// <summary>A line of balances: also one latest record per period (the period of the line's date).</summary>
            public string Part;
            public string Sql { get { return string.Join(" AND ", _parts); } }
            /// <summary>Two WHEREs with the same text and values read the same rows.</summary>
            public string Sig { get { return Sql + "␞" + PreSql + "␞" + Part + "␞" + string.Join("␞", Ps.Values.Select(o => Convert.ToString(o, CultureInfo.InvariantCulture))); } }
        }

        sealed class Ctx
        {
            public DashDb Db; public DashView V; public string Comp; public DashCard Card; public List<Filter> Filters;

            DashColumn FillOf(DashColumn c) { string f; return Card.Fills.TryGetValue(c.Name, out f) ? V.Col(f) : null; }
            /// <summary>The label of a column as charts show it.</summary>
            public string Label(string col) { var c = V.Col(col); return DashSql.L(c, FillOf(c)); }
            /// <summary>The value of a column as text, NULL when blank (a description: its code where it is blank).</summary>
            public string Text(string col)
            {
                var c = V.Col(col); var f = FillOf(c);
                return f == null ? DashSql.T(c) : "COALESCE(" + DashSql.T(c) + ", " + DashSql.T(f) + ")";
            }
            public DashColumn Col(string col) { return V.Col(col); }
            public string From { get { return DashSql.From(V); } }
            /// <summary>What a read with this WHERE reads: the view (or its copy), with its balances found after the chart's own conditions.</summary>
            public string Src(Sqlw w) { return DashSql.From(V, w.PreSql, w.Part); }

            /// <summary>The company lock, the chart's own conditions, and every clicked filter except the chart's own. part: a line of
            /// balances counts each one's latest record per period (Sqlw.Part).</summary>
            public Sqlw Base(IEnumerable<DashCond> own, string exceptChart, string part = null)
            {
                var w = new Sqlw();
                var mine = own == null ? new List<DashCond>() : own.ToList();
                // marked balances: the chart's own conditions choose the records first, then each balance's latest one is found
                bool pre = V.Balances != null && (mine.Count > 0 || part != null);
                string comp = "[COMP_CODE] = " + w.Param(Comp);
                if (pre) w.AddPre(comp); else w.Add(comp);
                foreach (var d in mine) { string s = Cond(w, d); if (pre) w.AddPre(s); else w.Add(s); }
                if (V.Balances != null) w.Part = part;
                foreach (var f in Filters)
                    if (f.Chart != exceptChart) foreach (var d in f.Where) w.Add(Cond(w, d));
                return w;
            }

            public string Cond(Sqlw w, DashCond d)
            {
                if (d.Eq != null) return Label(d.Col) + " = " + w.Param(d.Eq);
                if (d.In != null) return d.In.Count == 0 ? "1 = 0" : Label(d.Col) + " IN (" + string.Join(", ", d.In.Select(s => w.Param(s))) + ")";
                if (d.NotIn != null) return d.NotIn.Count == 0 ? "1 = 1" : Label(d.Col) + " NOT IN (" + string.Join(", ", d.NotIn.Select(s => w.Param(s))) + ")";
                string q = DashSql.Q(d.Col);
                DateTime a, b;
                if (d.InForce.HasValue)
                {
                    // in force in the year: starts before it ends, and ends after it starts (or has no end)
                    a = new DateTime(d.InForce.Value, 1, 1); b = a.AddYears(1);
                    string u = DashSql.Q(d.Until);
                    return "(" + q + " IS NOT NULL AND " + q + " < " + w.Param(b) + " AND (" + u + " IS NULL OR " + u + " >= " + w.Param(a) + "))";
                }
                if (d.IsRange)
                {
                    // the slider's range (17-Dec-2026): blanks are never in it
                    var parts = new List<string>();
                    if (d.DMin.HasValue || d.DMax.HasValue || d.DBelow.HasValue)
                    {
                        if (d.DMin.HasValue) parts.Add(q + " >= " + w.Param(d.DMin.Value));
                        if (d.DMax.HasValue) parts.Add(q + " < " + w.Param(d.DMax.Value.AddDays(1)));
                        if (d.DBelow.HasValue) parts.Add(q + " < " + w.Param(d.DBelow.Value));
                        return "(" + string.Join(" AND ", parts) + ")";
                    }
                    string n = DashSql.Num(Col(d.Col));
                    parts.Add(q + " IS NOT NULL");
                    if (d.NMin.HasValue) parts.Add(n + " >= " + w.Param(d.NMin.Value));
                    if (d.NMax.HasValue) parts.Add(n + " <= " + w.Param(d.NMax.Value));
                    if (d.NBelow.HasValue) parts.Add(n + " < " + w.Param(d.NBelow.Value));
                    return "(" + string.Join(" AND ", parts) + ")";
                }
                if (d.Year.HasValue) { a = new DateTime(d.Year.Value, 1, 1); b = a.AddYears(1); }
                else if (d.Month != null) { a = DateTime.ParseExact(d.Month, "yyyy-MM", CultureInfo.InvariantCulture); b = a.AddMonths(1); }
                else if (d.Before.HasValue) { a = new DateTime(1950, 1, 1); b = new DateTime(d.Before.Value, 1, 1); }
                else
                {
                    string f = DashSql.Num(Col(d.Col));
                    if (d.Above) return "(" + q + " IS NOT NULL AND " + f + " > " + w.Param(d.From.Value) + " AND " + f + " <= " + w.Param(d.To.Value) + ")";
                    return "(" + q + " IS NOT NULL AND " + f + " >= " + w.Param(d.From.Value) + " AND " + f + (d.Last ? " <= " : " < ") + w.Param(d.To.Value) + ")";
                }
                return "(" + q + " >= " + w.Param(a) + " AND " + q + " < " + w.Param(b) + ")";
            }

            // ---------- number bands ("Make my own chart", 14-Dec-2026) ----------
            // A number the chart groups by is shown in bands: below 0, 0, then five round steps (1, 2, 2.5 or 5 x 10^k) that reach the
            // column's 90th percentile of its positive numbers, and "over" the fifth step. Worked out each time from the company's rows,
            // so the bands follow the data. The labels carry "1. " ... "8. " so the charts keep them in order (DashText.Shown hides it).
            readonly Dictionary<string, double> _steps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            public const double Far = 1e300;
            public double Step(string col)
            {
                double s;
                if (_steps.TryGetValue(col, out s)) return s;
                string q = DashSql.Q(col);
                var r = Db.Rows("SELECT TOP 1 t.v FROM (SELECT CONVERT(float, " + q + ") AS v, ROW_NUMBER() OVER (ORDER BY " + q + ") - 1 AS rn, COUNT_BIG(*) OVER () AS n FROM " +
                                From + " WHERE [COMP_CODE] = @c AND " + q + " > 0) t WHERE t.rn = t.n * 9 / 10", DashDb.P("@c", Comp));
                s = r.Count == 0 ? 0 : BandStep(DashboardPicker.D(r[0][0]));
                _steps[col] = s;
                return s;
            }
            /// <summary>A round step: a fifth of the 90th percentile, rounded up to 1, 2, 2.5, 5 or 10 times a power of ten.</summary>
            public static double BandStep(double p90)
            {
                if (!(p90 > 0)) return 0;
                double raw = p90 / 5, e = Math.Pow(10, Math.Floor(Math.Log10(raw))), m = raw / e;
                return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 2.5 ? 2.5 : m <= 5 ? 5 : 10) * e;
            }
            static string N(double v) { return v.ToString("#,##0.##", CultureInfo.InvariantCulture); }
            static string Lit(double v) { return v.ToString("R", CultureInfo.InvariantCulture); }
            /// <summary>The band labels of a column, in order (with their "k. " prefix).</summary>
            public List<string> BandKeys(string col)
            {
                double s = Step(col);
                var k = new List<string> { "1. below 0", "2. 0" };
                if (s > 0)
                {
                    k.Add("3. up to " + N(s));
                    for (int i = 1; i < 5; i++) k.Add((i + 3) + ". " + N(s * i) + " to " + N(s * (i + 1)));
                    k.Add("8. over " + N(s * 5));
                }
                return k;
            }
            /// <summary>The SQL label of a number in its band (NULL when empty).</summary>
            public string BandLabel(string col)
            {
                double s = Step(col);
                var keys = BandKeys(col);
                string f = DashSql.Num(Col(col));
                var sb = new StringBuilder("(CASE WHEN " + DashSql.Q(col) + " IS NULL THEN NULL WHEN " + f + " < 0 THEN N'" + keys[0] + "'");
                if (s > 0)
                {
                    sb.Append(" WHEN " + f + " = 0 THEN N'" + keys[1] + "'");
                    for (int i = 1; i <= 5; i++) sb.Append(" WHEN " + f + " <= " + Lit(s * i) + " THEN N'" + keys[i + 1] + "'");
                    sb.Append(" ELSE N'" + keys[7] + "'");
                }
                else sb.Append(" ELSE N'" + keys[1] + "'");
                return sb.Append(" END)").ToString();
            }
            /// <summary>The condition of one band (a click on it): the same edges as BandLabel.</summary>
            public DashCond BandCond(string col, string key)
            {
                double s = Step(col);
                int i = Math.Max(1, Math.Min(8, int.Parse(key.Substring(0, key.IndexOf('.')), CultureInfo.InvariantCulture)));
                if (i == 1) return new DashCond { Col = col, From = -Far, To = 0 };
                if (i == 2) return s > 0 ? new DashCond { Col = col, From = 0, To = 0, Last = true } : new DashCond { Col = col, From = 0, To = Far, Last = true };
                if (i == 8) return new DashCond { Col = col, From = s * 5, To = Far, Above = true };
                return new DashCond { Col = col, From = s * (i - 3), To = s * (i - 2), Above = true };
            }
            /// <summary>What a chart groups a column by: its labels, or its bands.</summary>
            public string AxisLabel(ChartSpec ch, string col) { return ch.Banded(col) ? BandLabel(col) : Label(col); }
            /// <summary>The condition of one bar / row / column of a chart.</summary>
            public DashCond PointCond(ChartSpec ch, string col, string key) { return ch.Banded(col) ? BandCond(col, key) : new DashCond { Col = col, Eq = key }; }

            /// <summary>A date's period: year (or year*12 + month - 1), -1 outside 1950-2090, NULL when empty.</summary>
            public static string Period(string col, bool month)
            {
                string q = DashSql.Q(col);
                return "CASE WHEN " + q + " IS NULL THEN NULL WHEN YEAR(" + q + ") BETWEEN 1950 AND 2090 THEN " +
                       (month ? "YEAR(" + q + ") * 12 + MONTH(" + q + ") - 1" : "YEAR(" + q + ")") + " ELSE -1 END";
            }
        }

        // ---------- the batch read: every grouping that reads the same rows, in one pass ----------
        /// <summary>One group of rows: its keys (labels A/B, number N) and its count, different values and sums.</summary>
        sealed class G { public string A, B; public double? N; public long Count; public long[] Dist; public double[] Sum; }

        sealed class Batch
        {
            public Sqlw W;
            /// <summary>Each grouping: label A, label B, number N (SQL, or null when unused). (null, null, null) = all the rows.</summary>
            public readonly List<string[]> Dims = new List<string[]>();
            public readonly List<string> Dist = new List<string>(), Sums = new List<string>();
            public List<G>[] Res;
            public int Dim(string a, string b, string n)
            {
                for (int i = 0; i < Dims.Count; i++) if (Dims[i][0] == a && Dims[i][1] == b && Dims[i][2] == n) return i;
                Dims.Add(new[] { a, b, n }); return Dims.Count - 1;
            }
            public int DistOf(string e) { int i = Dist.IndexOf(e); if (i < 0) { Dist.Add(e); i = Dist.Count - 1; } return i; }
            public int SumOf(string e) { int i = Sums.IndexOf(e); if (i < 0) { Sums.Add(e); i = Sums.Count - 1; } return i; }
        }

        /// <summary>Where one chart's (or box's) numbers come from.</summary>
        sealed class Need
        {
            public Batch B;
            public int DimA = -1, DimB = -1, DimAB = -1, DimN = -1, DimAll = -1;
            /// <summary>"count", "distinct", "sum" or "avg", and its index in the batch (avg: the sum, and AggIx2 = how many have a value).</summary>
            public string Agg = "count"; public int AggIx = -1, AggIx2 = -1;
            /// <summary>A personal chart (race, religion, marital status): the index of "different people" in the batch (-1 = a group's size is its rows).</summary>
            public int PeopleIx = -1;
            public long PeopleOf(G g) { return PeopleIx >= 0 ? g.Dist[PeopleIx] : g.Count; }
            public double ValueOf(G g)
            {
                if (Agg == "avg") return g.Sum[AggIx2] > 0 ? g.Sum[AggIx] / g.Sum[AggIx2] : double.NaN;      // no values: no average
                return Agg == "distinct" ? g.Dist[AggIx] : Agg == "sum" ? g.Sum[AggIx] : g.Count;
            }
            /// <summary>An average: its sum and how many values (to put groups together, as "All others").</summary>
            public double SumOf(G g) { return g.Sum[AggIx]; }
            public double NOf(G g) { return g.Sum[AggIx2]; }
            public List<G> Of(int dim) { return dim < 0 ? new List<G>() : B.Res[dim]; }
        }

        sealed class CountPlan
        {
            public readonly List<Batch> Batches = new List<Batch>();
            public readonly Dictionary<string, Need> Charts = new Dictionary<string, Need>();
            public readonly Dictionary<BoxSpec, Need> Tops = new Dictionary<BoxSpec, Need>(), Sparks = new Dictionary<BoxSpec, Need>();
        }

        static Batch BatchFor(CountPlan p, Sqlw w)
        {
            var b = p.Batches.FirstOrDefault(x => x.W.Sig == w.Sig);
            if (b == null) { b = new Batch { W = w }; p.Batches.Add(b); }
            return b;
        }

        static void SetAgg(Ctx x, Need n, string agg, string valCol)
        {
            n.Agg = agg;
            if (agg == "distinct") n.AggIx = n.B.DistOf(x.Text(valCol));
            else if (agg == "sum") n.AggIx = n.B.SumOf(DashSql.Num0(x.Col(valCol)));
            else if (agg == "avg")
            {
                n.AggIx = n.B.SumOf(DashSql.Num(x.Col(valCol)));
                n.AggIx2 = n.B.SumOf("CASE WHEN " + DashSql.Q(valCol) + " IS NULL THEN 0 ELSE 1 END");
            }
        }

        /// <summary>A line of balances counts each one's latest record per period (else the latest of all would leave the earlier years empty).</summary>
        static string PartOf(Ctx x, ChartSpec ch)
        {
            if (ch.Type != "date" || x.V.Balances == null || (ch.Agg != "sum" && ch.Agg != "avg") || !x.V.Balances.Cols.Contains(ch.ValCol)) return null;
            return Ctx.Period(ch.By, ch.Per == "month");
        }

        /// <summary>A chart's WHERE: Base, and its banded numbers must have a value (a balance's older records do not).</summary>
        static Sqlw ChartBase(Ctx x, ChartSpec ch)
        {
            var w = x.Base(ch.Where, ch.Id, PartOf(x, ch));
            foreach (var b in ch.Bands) w.Add(DashSql.Q(b) + " IS NOT NULL");
            return w;
        }

        /// <summary>Works out which reads are needed (usually one: nothing clicked, so every chart reads the same rows), and runs them.</summary>
        static CountPlan Plan(Ctx x)
        {
            var p = new CountPlan();
            foreach (var b in x.Card.Boxes.Where(b => b.Agg == "top" && b.Where == null))
            {
                var n = new Need { B = BatchFor(p, x.Base(null, null)) };
                n.DimA = n.B.Dim(x.Label(b.Col), null, null);
                p.Tops[b] = n;
            }
            foreach (var b in x.Card.Boxes.Where(b => b.Spark != null))
            {
                var n = new Need { B = BatchFor(p, x.Base(null, null)) };
                string q = DashSql.Q(b.Spark);
                n.DimN = n.B.Dim(null, null, "CASE WHEN YEAR(" + q + ") BETWEEN 1950 AND 2090 THEN YEAR(" + q + ") END");
                p.Sparks[b] = n;
            }
            foreach (var ch in x.Card.Charts)
            {
                if (StepsAside(x, ch)) continue;
                var n = new Need { B = BatchFor(p, ChartBase(x, ch)) };
                if (x.Col(ch.By).Personal && x.Card.People != null) n.PeopleIx = n.B.DistOf(x.Text(x.Card.People));
                n.DimAll = n.B.Dim(null, null, null);
                if (ch.Type == "cat") n.DimA = n.B.Dim(x.AxisLabel(ch, ch.By), null, null);
                else if (ch.Type == "two")
                {
                    string la = x.AxisLabel(ch, ch.By), lb = x.AxisLabel(ch, ch.Split);
                    n.DimAB = n.B.Dim(la, lb, null); n.DimA = n.B.Dim(la, null, null); n.DimB = n.B.Dim(null, lb, null);
                }
                else if (ch.Type == "date") n.DimN = n.B.Dim(null, null, Ctx.Period(ch.By, ch.Per == "month"));
                else n.DimN = n.B.Dim(null, null, DashSql.Num(x.Col(ch.By)));
                if (ch.Type != "num") SetAgg(x, n, ch.Agg, ch.ValCol);
                p.Charts[ch.Id] = n;
            }
            foreach (var b in p.Batches) Read(x, b);
            return p;
        }

        static void Read(Ctx x, Batch b)
        {
            var inner = new StringBuilder("SELECT 1 AS one");
            for (int i = 0; i < b.Dims.Count; i++)
            {
                if (b.Dims[i][0] != null) inner.Append(", ").Append(b.Dims[i][0]).Append(" AS a").Append(i);
                if (b.Dims[i][1] != null) inner.Append(", ").Append(b.Dims[i][1]).Append(" AS b").Append(i);
                if (b.Dims[i][2] != null) inner.Append(", ").Append(b.Dims[i][2]).Append(" AS n").Append(i);
            }
            for (int j = 0; j < b.Dist.Count; j++) inner.Append(", ").Append(b.Dist[j]).Append(" AS w").Append(j);
            for (int j = 0; j < b.Sums.Count; j++) inner.Append(", ").Append(b.Sums[j]).Append(" AS s").Append(j);
            inner.Append(" FROM ").Append(x.Src(b.W)).Append(" WHERE ").Append(b.W.Sql);
            var sql = new StringBuilder("SELECT x.d, x.a, x.b, x.n, COUNT_BIG(*)");
            for (int j = 0; j < b.Dist.Count; j++) sql.Append(", COUNT_BIG(DISTINCT t.w").Append(j).Append(")");
            for (int j = 0; j < b.Sums.Count; j++) sql.Append(", SUM(t.s").Append(j).Append(")");
            sql.Append(" FROM (").Append(inner).Append(") t CROSS APPLY (VALUES ");
            for (int i = 0; i < b.Dims.Count; i++)
                sql.Append(i > 0 ? ", " : "").Append("(").Append(i)
                   .Append(", ").Append(b.Dims[i][0] != null ? "t.a" + i : "NULL")
                   .Append(", ").Append(b.Dims[i][1] != null ? "t.b" + i : "NULL")
                   .Append(", ").Append(b.Dims[i][2] != null ? "CONVERT(float, t.n" + i + ")" : "NULL").Append(")");
            sql.Append(") x(d, a, b, n) GROUP BY x.d, x.a, x.b, x.n");
            b.Res = new List<G>[b.Dims.Count];
            for (int i = 0; i < b.Res.Length; i++) b.Res[i] = new List<G>();
            foreach (var r in x.Db.Rows(sql.ToString(), b.W.Ps))
            {
                var g = new G { A = r[1] as string, B = r[2] as string, N = r[3] == null ? (double?)null : Convert.ToDouble(r[3]), Count = DashboardPicker.L(r[4]),
                                Dist = new long[b.Dist.Count], Sum = new double[b.Sums.Count] };
                int k = 5;
                for (int j = 0; j < b.Dist.Count; j++) g.Dist[j] = DashboardPicker.L(r[k++]);
                for (int j = 0; j < b.Sums.Count; j++) g.Sum[j] = DashboardPicker.D(r[k++]);
                b.Res[Convert.ToInt32(r[0])].Add(g);
            }
        }

        static JToken Num(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return JValue.CreateNull();
            return Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e15 ? (JToken)(long)Math.Round(v) : (JToken)v;
        }

        static JArray Where(DashCond first, IEnumerable<DashCond> own)
        {
            var a = new JArray(first.ToJson());
            foreach (var d in own) a.Add(d.ToJson());
            return a;
        }

        static bool IsOrdered(IEnumerable<string> keys)
        {
            var real = keys.Where(k => k != DashSql.Blank && k != Others).ToList();
            return real.Count > 0 && real.All(k => DashboardPicker.OrderedRx.IsMatch(k));
        }

        /// <summary>Labels as a chart sorts them: ordered ones (1. 2. 3.) by their number, the rest biggest first.</summary>
        static List<KeyValuePair<string, double>> Sort(IEnumerable<KeyValuePair<string, double>> groups, bool ordered)
        {
            return ordered ? groups.OrderBy(g => g.Key, DashText.NaturalComparer).ToList()
                           : groups.OrderByDescending(g => g.Value).ThenBy(g => g.Key, DashText.PlainComparer).ToList();
        }

        /// <summary>The condition of an "All others" bar: exactly its labels. Usually "not the top ones"; when a total chart dropped labels
        /// that add up to 0, those are kept out too (as the prototype does) - written the shorter way.</summary>
        static DashCond OthersCond(string col, List<string> top, List<string> rest, List<string> dropped)
        {
            if (dropped.Count == 0) return new DashCond { Col = col, NotIn = top };
            return rest.Count <= top.Count + dropped.Count ? new DashCond { Col = col, In = rest } : new DashCond { Col = col, NotIn = top.Concat(dropped).ToList() };
        }

        /// <summary>One number for a set of rows that a batch cannot give (the different values of several labels together).</summary>
        static double DistinctWhere(Ctx x, ChartSpec ch, DashCond extra)
        {
            var w = ChartBase(x, ch);
            w.Add(x.Cond(w, extra));
            return DashboardPicker.D(x.Db.Rows("SELECT COUNT_BIG(DISTINCT " + x.Text(ch.ValCol) + ") FROM " + x.Src(w) + " WHERE " + w.Sql, w.Ps)[0][0]);
        }

        // ---------- the number boxes (all filters apply) ----------
        static JArray Boxes(Ctx x, CountPlan plan, out long rows)
        {
            var w = x.Base(null, null);
            var sel = new StringBuilder("SELECT COUNT_BIG(*)");
            foreach (var b in x.Card.Boxes)
            {
                string cond = b.Where != null ? x.Cond(w, b.Where) : null;
                Func<string, string> when = e => cond == null ? e : "CASE WHEN " + cond + " THEN " + e + " END";
                switch (b.Agg)
                {
                    case "count": sel.Append(cond == null ? ", COUNT_BIG(*)" : ", COUNT_BIG(" + when("1") + ")"); break;
                    case "distinct": sel.Append(", COUNT_BIG(DISTINCT " + when(x.Text(b.Col)) + ")"); break;
                    case "sum": sel.Append(", SUM(" + when(DashSql.Num0(x.Col(b.Col))) + ")"); break;
                    case "avg": sel.Append(", AVG(" + when(DashSql.Num(x.Col(b.Col))) + "), COUNT_BIG(" + when(DashSql.Num(x.Col(b.Col))) + "), COUNT_BIG(" + when("1") + ")"); break;
                    default: sel.Append(", COUNT_BIG(" + when("1") + ")"); break;
                }
            }
            sel.Append(" FROM ").Append(x.From).Append(" WHERE ").Append(w.Sql);
            var r = x.Db.Rows(sel.ToString(), w.Ps)[0];
            rows = DashboardPicker.L(r[0]);
            var arr = new JArray();
            int k = 1;
            foreach (var b in x.Card.Boxes)
            {
                var o = b.ToJson();
                string sub = null;
                if (b.Agg == "avg")
                {
                    object avg = r[k++]; long nv = DashboardPicker.L(r[k++]), rs = DashboardPicker.L(r[k++]);
                    o["value"] = avg == null ? JValue.CreateNull() : Num(Convert.ToDouble(avg));
                    if (nv < rs) sub = DashText.Fmt(rs - nv) + " have no value";
                }
                else if (b.Agg == "top")
                {
                    k++;
                    Need n;
                    var top = Largest(plan.Tops.TryGetValue(b, out n)
                        ? n.Of(n.DimA).Select(g => new KeyValuePair<string, double>(g.A, g.Count)).ToList()
                        : LabelCounts(x, b));
                    o["value"] = top.Value; o["text"] = top.Key;
                    if (top.Key != "–") sub = DashText.Fmt(top.Value) + " · " + DashText.Pct(top.Value, rows);
                }
                else
                {
                    double val = DashboardPicker.D(r[k++]);
                    o["value"] = Num(val);
                    if (b.Meter && b.Agg == "count") { o["share"] = rows > 0 ? val / rows : 0; sub = DashText.Pct(val, rows) + " of " + DashText.Fmt(rows); }
                }
                if (sub != null) o["sub"] = sub;
                if (b.Spark != null) o["spark"] = Spark(x, b.Spark, plan.Sparks[b]);
                arr.Add(o);
            }
            return arr;
        }

        /// <summary>A box's label counts when it has its own condition (not in the batch).</summary>
        static List<KeyValuePair<string, double>> LabelCounts(Ctx x, BoxSpec b)
        {
            var w = x.Base(null, null);
            w.Add(x.Cond(w, b.Where));
            return x.Db.Rows("SELECT k, COUNT_BIG(*) FROM (SELECT " + x.Label(b.Col) + " AS k FROM " + x.From + " WHERE " + w.Sql + ") t GROUP BY k", w.Ps)
                       .Select(r => new KeyValuePair<string, double>((string)r[0], DashboardPicker.L(r[1]))).ToList();
        }

        /// <summary>The label with the most rows (its text and count), "–" when there are none.</summary>
        static KeyValuePair<string, long> Largest(List<KeyValuePair<string, double>> g)
        {
            if (g.Count == 0) return new KeyValuePair<string, long>("–", 0);
            bool ordered = IsOrdered(g.Select(p => p.Key));
            var top = Sort(g, ordered).OrderByDescending(p => p.Value).First();
            return new KeyValuePair<string, long>(DashText.Shown(top.Key, ordered), (long)top.Value);
        }

        /// <summary>Rows per year over the last 12 years that have dates (the little line in a box).</summary>
        static JObject Spark(Ctx x, string col, Need n)
        {
            var m = n.Of(n.DimN).Where(g => g.N.HasValue).ToDictionary(g => (int)g.N.Value, g => g.Count);
            var pts = new JArray();
            if (m.Count > 0)
            {
                int hi = m.Keys.Max();
                for (int y = hi - 11; y <= hi; y++) { long c; pts.Add(new JObject { ["label"] = y.ToString(CultureInfo.InvariantCulture), ["v"] = m.TryGetValue(y, out c) ? c : 0 }); }
            }
            return new JObject { ["col"] = col, ["caption"] = x.Col(col).Caption, ["points"] = pts };
        }

        // ---------- the charts ----------
        /// <summary>A personal chart (race, religion, marital status) shows the whole company only: while anything is clicked it steps aside (comparing its counts across
        /// clicks could narrow people down).</summary>
        static bool StepsAside(Ctx x, ChartSpec ch) { return x.Col(ch.By).Personal && x.Filters.Count > 0; }

        static JArray Charts(Ctx x, CountPlan plan, List<string> notes)
        {
            var hidden = Lonely(x, plan);
            var arr = new JArray();
            for (int r = 0; r < x.Card.Rows.Count; r++)
                foreach (var ch in x.Card.Rows[r])
                {
                    var o = ch.ToJson();
                    o["row"] = r;
                    if (x.Col(ch.By).Personal) o["click"] = false;
                    if (StepsAside(x, ch))
                    {
                        o["hidden"] = true; o["stepsAside"] = true;
                        o["note"] = "“" + ch.Title + "” shows the whole company only: it comes back when the filters are cleared.";
                        arr.Add(o); continue;
                    }
                    string note;
                    if (hidden.TryGetValue(ch.Id, out note)) { o["hidden"] = true; o["note"] = note; notes.Add(note); arr.Add(o); continue; }
                    var n = plan.Charts[ch.Id];
                    JObject data = ch.Type == "cat" ? CountCat(x, ch, n) : ch.Type == "two" ? CountTwo(x, ch, n) : ch.Type == "date" ? CountDate(x, ch, n) : CountNum(x, ch, n);
                    foreach (var p in data.Properties()) o[p.Name] = p.Value;
                    arr.Add(o);
                }
            return arr;
        }

        /// <summary>Charts with nothing to compare in this view (one value, one period, too few numbers) are hidden with a note. Told on all
        /// the company's rows (clicks do not hide charts): with nothing clicked the batch already read those rows; else one more read.</summary>
        static Dictionary<string, string> Lonely(Ctx x, CountPlan plan)
        {
            var charts = x.Card.Charts.ToList();
            var shape = new Dictionary<string, object[]>();     // chart -> { labels A, one label A, labels B, one label B } / { periods } / { values }
            charts = charts.Where(ch => !StepsAside(x, ch)).ToList();
            if (charts.Count == 0) return new Dictionary<string, string>();
            if (x.Filters.Count == 0)
                foreach (var ch in charts)
                {
                    var n = plan.Charts[ch.Id];
                    if (ch.Type == "cat" || ch.Type == "two")
                    {
                        var a = n.Of(n.DimA); var b = n.Of(n.DimB);
                        shape[ch.Id] = new object[] { (long)a.Count, a.Count == 1 ? a[0].A : null, (long)b.Count, b.Count == 1 ? b[0].B : null };
                    }
                    else if (ch.Type == "date") shape[ch.Id] = new object[] { (long)n.Of(n.DimN).Count(g => g.N.HasValue && g.N.Value >= 0) };
                    else shape[ch.Id] = new object[] { n.Of(n.DimN).Where(g => g.N.HasValue).Sum(g => g.Count) };
                }
            else
            {
                var w = new Sqlw();
                w.Add("[COMP_CODE] = " + w.Param(x.Comp));
                // an Ad Hoc query's own conditions are the rows the dashboard is about: told on those (clicks still don't hide charts)
                foreach (var f in x.Filters) if (f.Chart == EveryChart) foreach (var d in f.Where) w.Add(x.Cond(w, d));
                var sel = new StringBuilder("SELECT COUNT_BIG(*)");
                foreach (var ch in charts)
                {
                    string cw = ch.Where.Count == 0 ? null : string.Join(" AND ", ch.Where.Select(d => x.Cond(w, d)));
                    Func<string, string> when = e => cw == null ? e : "CASE WHEN " + cw + " THEN " + e + " END";
                    string q = DashSql.Q(ch.By);
                    if (ch.Type == "cat" || ch.Type == "two")
                    {
                        string la = x.AxisLabel(ch, ch.By);
                        sel.Append(", COUNT_BIG(DISTINCT ").Append(when(la)).Append("), MIN(").Append(when(la)).Append(")");
                        if (ch.Type == "two") { string lb = x.AxisLabel(ch, ch.Split); sel.Append(", COUNT_BIG(DISTINCT ").Append(when(lb)).Append("), MIN(").Append(when(lb)).Append(")"); }
                    }
                    else if (ch.Type == "date")
                        sel.Append(", COUNT_BIG(DISTINCT CASE WHEN ").Append(cw == null ? "" : cw + " AND ").Append("YEAR(").Append(q).Append(") BETWEEN 1950 AND 2090 THEN ")
                           .Append(Ctx.Period(ch.By, ch.Per == "month")).Append(" END)");
                    else sel.Append(", COUNT_BIG(").Append(when(q)).Append(")");
                }
                sel.Append(" FROM ").Append(x.From).Append(" WHERE ").Append(w.Sql);
                var r = x.Db.Rows(sel.ToString(), w.Ps)[0];
                int k = 1;
                foreach (var ch in charts)
                {
                    if (ch.Type == "cat") { shape[ch.Id] = new[] { r[k], r[k + 1], (object)0L, null }; k += 2; }
                    else if (ch.Type == "two") { shape[ch.Id] = new[] { r[k], r[k + 1], r[k + 2], r[k + 3] }; k += 4; }
                    else shape[ch.Id] = new[] { r[k++] };
                }
            }
            var res = new Dictionary<string, string>();
            foreach (var ch in charts)
            {
                var s = shape[ch.Id];
                string only = null;
                if (ch.Type == "cat" || ch.Type == "two")
                {
                    long na = DashboardPicker.L(s[0]), nb = DashboardPicker.L(s[2]);
                    string ma = s[1] as string, mb = s[3] as string;
                    if (na <= 1) only = na == 0 ? "nothing" : DashText.Shown(ma, IsOrdered(new[] { ma }));
                    else if (ch.Type == "two" && nb <= 1) only = nb == 0 ? "nothing" : DashText.Shown(mb, IsOrdered(new[] { mb }));
                }
                else if (ch.Type == "date") { if (DashboardPicker.L(s[0]) < 2) only = "one period"; }
                else if (DashboardPicker.L(s[0]) < 3) only = "too few values";
                if (only != null) res[ch.Id] = "“" + ch.Title + "” is hidden: only " + only + " in this view.";
            }
            return res;
        }

        /// <summary>One column: bars, bars across, donut, pie, treemap. Top 8 (donut 5-6, treemap 19) + "All others".</summary>
        static JObject CountCat(Ctx x, ChartSpec ch, Need n)
        {
            var groups = n.Of(n.DimA).Where(g => g.A != null).Select(g => new KeyValuePair<string, double>(g.A, n.ValueOf(g))).ToList();
            var all = n.Of(n.DimAll).FirstOrDefault();
            bool isAvg = ch.Agg == "avg";
            double total = all == null || isAvg ? 0 : n.ValueOf(all);         // an average has no total (no shares of it)
            bool isSum = ch.Agg == "sum";
            // a total of 0, or an average of nothing, is not a bar
            Func<double, bool> none = q => isSum ? Math.Abs(q) <= 1e-9 : isAvg && double.IsNaN(q);
            var dropped = groups.Where(g => none(g.Value)).Select(g => g.Key).ToList();
            groups = groups.Where(g => !none(g.Value)).ToList();
            bool ordered = IsOrdered(groups.Select(g => g.Key));
            var a = Sort(groups, ordered);
            // personal (race, religion, marital status): a group of fewer than 5 people is never shown on its own (it goes into "All others"), and nothing can be clicked
            bool personal = x.Col(ch.By).Personal;
            var small = new List<KeyValuePair<string, double>>();
            if (personal)
            {
                var people = n.Of(n.DimA).ToDictionary(g => g.A, n.PeopleOf);
                small = a.Where(g => people[g.Key] < 5).ToList();
                a = a.Where(g => people[g.Key] >= 5).ToList();
            }
            bool round = ch.Kind == "pie" || ch.Kind == "donut";
            int lim = ch.Kind == "treemap" ? 19 : round ? (a.Count <= 6 ? 6 : 5) : ch.Top;
            var data = new JArray();
            List<KeyValuePair<string, double>> rest = null;
            if (a.Count > lim && !ordered) { rest = a.Skip(lim).ToList(); a = a.Take(lim).ToList(); }
            if (small.Count > 0) rest = (rest ?? new List<KeyValuePair<string, double>>()).Concat(small).ToList();
            foreach (var g in a)
                data.Add(new JObject
                {
                    ["key"] = g.Key, ["label"] = DashText.Shown(g.Key, ordered), ["v"] = Num(g.Value), ["grey"] = g.Key == DashSql.Blank,
                    ["where"] = personal ? null : Where(x.PointCond(ch, ch.By, g.Key), ch.Where)
                });
            if (rest != null)
            {
                var notIn = OthersCond(ch.By, a.Select(g => g.Key).ToList(), rest.Select(g => g.Key).ToList(), dropped);
                double ov;
                if (ch.Agg == "distinct") ov = DistinctWhere(x, ch, notIn);
                else if (isAvg)
                {
                    // the average of all the other groups' values together (not an average of averages)
                    var keys = new HashSet<string>(rest.Select(g => g.Key));
                    var gs = n.Of(n.DimA).Where(g => g.A != null && keys.Contains(g.A)).ToList();
                    double cnt = gs.Sum(n.NOf);
                    ov = cnt > 0 ? gs.Sum(n.SumOf) / cnt : double.NaN;
                }
                else ov = rest.Sum(g => g.Value);
                data.Add(new JObject
                {
                    ["key"] = Others, ["label"] = "All others (" + rest.Count + ")", ["v"] = Num(ov), ["grey"] = true, ["others"] = rest.Count,
                    ["where"] = personal ? null : Where(notIn, ch.Where)
                });
            }
            if (isSum) total = data.Sum(g => (double)g["v"]);
            return new JObject { ["data"] = data, ["total"] = Num(total), ["ordered"] = ordered };
        }

        /// <summary>Bands are never folded into "All others" (at most 8, in order); other labels as before.</summary>
        static int Lim(ChartSpec ch, string col, int usual) { return ch.Banded(col) ? 12 : usual;
        }

        /// <summary>Two columns: stacked bars or a heatmap. Down: top 8 (12 when ordered); across: top 3-4 (heatmap 6, 12 ordered).
        /// A cell is clicked with its row's and its column's conditions together.</summary>
        static JObject CountTwo(Ctx x, ChartSpec ch, Need n)
        {
            const string sep = "␞";
            bool isSum = ch.Agg == "sum", isAvg = ch.Agg == "avg";
            // an average: each cell's sum and number of values, so cells put together ("All others") give a true average
            var cells = new Dictionary<string, double[]>();
            foreach (var g in n.Of(n.DimAB).Where(g => g.A != null && g.B != null))
                cells[g.A + sep + g.B] = isAvg ? new[] { n.SumOf(g), n.NOf(g) } : new[] { n.ValueOf(g), 1 };
            Func<double, bool> none = q => isSum ? Math.Abs(q) <= 1e-9 : isAvg && double.IsNaN(q);
            var aAll = n.Of(n.DimA).Where(g => g.A != null).Select(g => new KeyValuePair<string, double>(g.A, n.ValueOf(g))).ToList();
            var bAll = n.Of(n.DimB).Where(g => g.B != null).Select(g => new KeyValuePair<string, double>(g.B, n.ValueOf(g))).ToList();
            var aList = aAll.Where(p => !none(p.Value)).ToList();
            var bList = bAll.Where(p => !none(p.Value)).ToList();
            var aDropped = aAll.Except(aList).Select(p => p.Key).ToList();
            var bDropped = bAll.Except(bList).Select(p => p.Key).ToList();
            bool aOrd = IsOrdered(aList.Select(p => p.Key)), bOrd = IsOrdered(bList.Select(p => p.Key));
            var aS = Sort(aList, aOrd).Select(p => p.Key).ToList();
            var bS = Sort(bList, bOrd).Select(p => p.Key).ToList();
            int aLim = Lim(ch, ch.By, aOrd ? 12 : 8), bLim = Lim(ch, ch.Split, ch.Kind == "heatmap" ? (bOrd ? 12 : 6) : (bS.Count > 4 ? 3 : 4));
            var aO = new HashSet<string>(aS.Count > aLim ? aS.Skip(aLim) : Enumerable.Empty<string>());
            var bO = new HashSet<string>(bS.Count > bLim ? bS.Skip(bLim) : Enumerable.Empty<string>());
            if (aO.Count > 0) { aS = aS.Take(aLim).ToList(); aS.Add(Others); }
            if (bO.Count > 0) { bS = bS.Take(bLim).ToList(); bS.Add(Others); }
            var aTop = aS.Where(s => s != Others).ToList(); var bTop = bS.Where(s => s != Others).ToList();

            var fold = new Dictionary<string, double[]>();
            if (ch.Agg == "distinct" && (aO.Count > 0 || bO.Count > 0))
            {
                // different values of folded cells cannot be added up: one more read with the "All others" labels joined
                var w2 = ChartBase(x, ch);
                string la = x.AxisLabel(ch, ch.By), lb = x.AxisLabel(ch, ch.Split);
                Func<string, List<string>, string> keep = (lab, top) => top == null ? lab
                    : "CASE WHEN " + lab + " IN (" + string.Join(", ", top.Select(s => w2.Param(s))) + ") THEN " + lab + " ELSE N'" + Others + "' END";
                string ka = keep(la, aO.Count > 0 ? aTop : null), kb = keep(lb, bO.Count > 0 ? bTop : null);
                foreach (var r in x.Db.Rows("SELECT t.a, t.b, COUNT_BIG(DISTINCT t.v) FROM (SELECT " + ka + " AS a, " + kb + " AS b, " + x.Text(ch.ValCol) + " AS v FROM " + x.Src(w2) +
                                            " WHERE " + w2.Sql + ") t GROUP BY t.a, t.b", w2.Ps))
                    fold[(string)r[0] + sep + (string)r[1]] = new[] { DashboardPicker.D(r[2]), 1 };
            }
            else
                foreach (var c in cells)
                {
                    int s = c.Key.IndexOf(sep, StringComparison.Ordinal);
                    string a = c.Key.Substring(0, s), b = c.Key.Substring(s + 1);
                    string kk = (aO.Contains(a) ? Others : a) + sep + (bO.Contains(b) ? Others : b);
                    double[] cur;
                    if (!fold.TryGetValue(kk, out cur)) fold[kk] = cur = new double[2];
                    cur[0] += c.Value[0]; cur[1] += c.Value[1];
                }
            // a cell's value: its count / total, or (an average) its sum over its number of values; 0 = empty
            Func<double[], double> val = d => d == null ? 0 : isAvg ? (d[1] > 0 ? d[0] / d[1] : 0) : d[0];
            Func<string, string, double[]> F = (a, b) => { double[] d; return fold.TryGetValue(a + sep + b, out d) ? d : null; };
            Func<string, string, double> V = (a, b) => val(F(a, b));

            var groups = new JArray(); var series = new JArray(); var matrix = new JArray();
            double max = 0, maxTotal = 1, total = 0;
            foreach (var a in aS)
            {
                // a row's total; an average: the average of the whole row
                double t = isAvg ? val(bS.Select(b => F(a, b)).Where(d => d != null).Aggregate(new double[2], (acc, d) => new[] { acc[0] + d[0], acc[1] + d[1] }))
                                 : bS.Sum(b => V(a, b));
                if (!isAvg) { total += t; maxTotal = Math.Max(maxTotal, t); }
                var row = new JArray();
                foreach (var b in bS) { double v = V(a, b); max = Math.Max(max, v); row.Add(Num(v)); }
                matrix.Add(row);
                var cond = a == Others ? OthersCond(ch.By, aTop, aO.ToList(), aDropped) : x.PointCond(ch, ch.By, a);
                groups.Add(new JObject
                {
                    ["key"] = a, ["label"] = a == Others ? "All others (" + aO.Count + ")" : DashText.Shown(a, aOrd), ["grey"] = a == Others || a == DashSql.Blank,
                    ["total"] = Num(t), ["where"] = Where(cond, ch.Where)
                });
            }
            foreach (var b in bS)
            {
                var cond = b == Others ? OthersCond(ch.Split, bTop, bO.ToList(), bDropped) : x.PointCond(ch, ch.Split, b);
                series.Add(new JObject
                {
                    ["key"] = b, ["label"] = b == Others ? "All others (" + bO.Count + ")" : DashText.Shown(b, bOrd), ["grey"] = b == Others || b == DashSql.Blank,
                    ["where"] = new JArray(cond.ToJson())
                });
            }
            return new JObject { ["groups"] = groups, ["series"] = series, ["cells"] = matrix, ["max"] = Num(max), ["maxTotal"] = Num(maxTotal), ["total"] = Num(total), ["ordered"] = aOrd };
        }

        /// <summary>A line over time: one point per year (per month when the dates span 3 years or less). Dates outside 1950-2090 are
        /// left out and counted; a thin start (6+ years holding under 8%) becomes one "Before YYYY" point.</summary>
        static JObject CountDate(Ctx x, ChartSpec ch, Need n)
        {
            bool month = ch.Per == "month", isAvg = ch.Agg == "avg";
            var m = new Dictionary<int, double>();
            long outside = 0;
            foreach (var g in n.Of(n.DimN).Where(g => g.N.HasValue))
            {
                int k = (int)g.N.Value;
                if (k < 0) outside = g.Count; else m[k] = n.ValueOf(g);
            }
            var pts = new List<JObject>();
            if (m.Count > 0)
            {
                int lo = m.Keys.Min(), hi = m.Keys.Max();
                for (int k = lo; k <= hi; k++)
                {
                    double v; m.TryGetValue(k, out v);
                    if (isAvg && (!m.ContainsKey(k) || double.IsNaN(v))) continue;      // an average of nothing is no point
                    string label = month ? Mon[k % 12] + " " + (k / 12) : k.ToString(CultureInfo.InvariantCulture);
                    var cond = month ? new DashCond { Col = ch.By, Month = (k / 12).ToString("0000", CultureInfo.InvariantCulture) + "-" + (k % 12 + 1).ToString("00", CultureInfo.InvariantCulture) }
                                     : new DashCond { Col = ch.By, Year = k };
                    pts.Add(new JObject { ["key"] = k, ["label"] = label, ["v"] = Num(v), ["where"] = Where(cond, ch.Where) });
                }
                // a thin start: 6 or more years that together hold under 8% become one "Before YYYY" point
                if (!month && !isAvg && pts.Count > 12)
                {
                    double tot = pts.Sum(p => (double)p["v"]), cum = 0;
                    int cut = -1;
                    for (int k = 0; k < pts.Count - 6; k++)
                    {
                        cum += (double)pts[k]["v"];
                        if (cum > 0.08 * tot) break;
                        if (k + 1 >= 6 && (double)pts[k + 1]["v"] > 0) cut = k + 1;
                    }
                    if (cut > 0)
                    {
                        int y = (int)pts[cut]["key"];
                        var before = new DashCond { Col = ch.By, Before = y };
                        double fv = ch.Agg == "distinct" ? DistinctWhere(x, ch, before) : pts.Take(cut).Sum(p => (double)p["v"]);
                        var fp = new JObject
                        {
                            ["key"] = "b" + y, ["label"] = "Before " + y, ["axis"] = "<" + y, ["v"] = Num(fv), ["fold"] = true,
                            ["from"] = pts[0]["label"], ["upto"] = y, ["where"] = Where(before, ch.Where)
                        };
                        pts = new[] { fp }.Concat(pts.Skip(cut)).ToList();
                    }
                }
            }
            return new JObject
            {
                ["points"] = new JArray(pts.Cast<object>().ToArray()), ["out"] = outside,
                ["total"] = isAvg ? 0 : Num(pts.Sum(p => (double)p["v"]))
            };
        }

        /// <summary>The spread of a number: equal ranges (about 12), with the bell curve of the same mean and spread. Worked out from
        /// the count of each value, so no second read.</summary>
        static JObject CountNum(Ctx x, ChartSpec ch, Need nd)
        {
            var vals = nd.Of(nd.DimN).Where(g => g.N.HasValue).Select(g => new KeyValuePair<double, long>(g.N.Value, g.Count)).ToList();
            long n = vals.Sum(p => p.Value);
            if (n < 3) return new JObject { ["bins"] = new JArray(), ["n"] = n, ["total"] = 0 };
            double mn = vals.Min(p => p.Key), mx = vals.Max(p => p.Key);
            bool whole = vals.All(p => p.Key == Math.Floor(p.Key));
            double mean = vals.Sum(p => p.Key * p.Value) / n;
            double sd = Math.Sqrt(vals.Sum(p => p.Value * (p.Key - mean) * (p.Key - mean)) / n);
            if (sd == 0) sd = 1;
            double span = Math.Max(mx - mn, 1), wd = 1;
            bool found = false;
            for (int e = -1; e < 7 && !found; e++)
                foreach (var st in new[] { 1, 2, 2.5, 5 })
                {
                    double ww = st * Math.Pow(10, e);
                    if (span / ww <= 12) { wd = ww; found = true; break; }
                }
            if (whole) wd = Math.Max(1, Math.Floor(wd + 0.5));
            double x0 = Math.Floor(mn / wd) * wd;
            int nb = Math.Max(1, (int)Math.Floor((mx - x0) / wd) + 1);
            var counts = new long[nb];
            foreach (var p in vals) counts[Math.Min(nb - 1, (int)Math.Floor((p.Key - x0) / wd))] += p.Value;
            var bins = new JArray();
            for (int j = 0; j < nb; j++)
            {
                double a = x0 + j * wd, b = x0 + (j + 1) * wd, mid = (a + b) / 2 - (whole ? 0.5 : 0);
                double curve = n * wd * Math.Exp(-((mid - mean) * (mid - mean)) / (2 * sd * sd)) / (sd * Math.Sqrt(2 * Math.PI));
                bins.Add(new JObject
                {
                    ["key"] = j.ToString(CultureInfo.InvariantCulture), ["label"] = DashText.Fmt(a) + "–" + DashText.Fmt(whole ? b - 1 : b),
                    ["x0"] = Num(a), ["x1"] = Num(b), ["v"] = counts[j], ["curve"] = curve,
                    ["where"] = Where(new DashCond { Col = ch.By, From = a, To = b, Last = j == nb - 1 }, ch.Where)
                });
            }
            return new JObject { ["bins"] = bins, ["mean"] = mean, ["n"] = n, ["w"] = Num(wd), ["whole"] = whole, ["total"] = n };
        }
    }
}

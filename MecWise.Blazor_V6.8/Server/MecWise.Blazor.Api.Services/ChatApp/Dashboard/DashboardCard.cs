using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>One condition on the rows: a label (eq / in / notIn), a year, a month, "before" a year, or a number range. Charts
    /// hand these out with every bar, slice, cell, point and range, and the screen sends them back when one is clicked.</summary>
    public sealed class DashCond
    {
        public string Col, Eq, Month;
        public List<string> In, NotIn;
        public int? Year, Before;
        public double? From, To;
        public bool Last;
        /// <summary>"Make my own chart" (14-Dec-2026): a number band is from-to with the lower end left out (above From, up to and
        /// including To).</summary>
        public bool Above;
        /// <summary>"Make my own chart": a record IN FORCE in a year - it starts (Col) before the year ends and ends (Until) after it
        /// starts, or has no end. Col and Until are the view's period marks (AI_VIEW_BALANCE YEAR_FROM / YEAR_TO).</summary>
        public int? InForce;
        public string Until;
        /// <summary>The slider (17-Dec-2026): a range on a date or a number, either end open - min (from, included), max (up to,
        /// included; a date's whole day) or below (up to, not included). A date range: DMin/DMax/DBelow; a number range: NMin/NMax/NBelow.
        /// Blanks are never in a range.</summary>
        public DateTime? DMin, DMax, DBelow;
        public double? NMin, NMax, NBelow;
        public bool IsRange { get { return DMin.HasValue || DMax.HasValue || DBelow.HasValue || NMin.HasValue || NMax.HasValue || NBelow.HasValue; } }

        public JObject ToJson()
        {
            var o = new JObject { ["col"] = Col };
            if (Eq != null) o["eq"] = Eq;
            if (In != null) o["in"] = new JArray(In.Cast<object>().ToArray());
            if (NotIn != null) o["notIn"] = new JArray(NotIn.Cast<object>().ToArray());
            if (Year.HasValue) o["year"] = Year.Value;
            if (Month != null) o["month"] = Month;
            if (Before.HasValue) o["before"] = Before.Value;
            if (InForce.HasValue) { o["inForce"] = InForce.Value; o["until"] = Until; }
            if (From.HasValue) { o["from"] = From.Value; o["to"] = To.Value; if (Above) o["above"] = true; else if (Last) o["last"] = true; }
            if (DMin.HasValue) o["min"] = DMin.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (DMax.HasValue) o["max"] = DMax.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (DBelow.HasValue) o["below"] = DBelow.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (NMin.HasValue) o["min"] = NMin.Value;
            if (NMax.HasValue) o["max"] = NMax.Value;
            if (NBelow.HasValue) o["below"] = NBelow.Value;
            return o;
        }

        /// <summary>Reads one condition and checks it against the view: a usable column of the right kind, short values. Null + why when not.</summary>
        public static DashCond Parse(JToken t, DashView v, out string why)
        {
            why = null;
            var o = t as JObject;
            if (o == null) { why = "a condition is not an object"; return null; }
            string col = Str(o["col"]);
            var c = v.Col(col);
            if (c == null) { why = v.WhyNot(col) ?? "no column given"; return null; }
            if (c.Personal) { why = PersonalOnly(c); return null; }
            var d = new DashCond { Col = c.Name };
            int kinds = 0;
            if (o["eq"] != null) { kinds++; d.Eq = Str(o["eq"]); if (d.Eq.Length > 400) { why = "a value is too long"; return null; } }
            if (o["in"] != null || o["notIn"] != null)
            {
                kinds++;
                var arr = (o["in"] ?? o["notIn"]) as JArray;
                if (arr == null || arr.Count > 500 || arr.Any(x => Str(x).Length > 400)) { why = "a list of values is not usable (at most 500 short values)"; return null; }
                var list = arr.Select(Str).ToList();
                if (o["in"] != null) d.In = list; else d.NotIn = list;
            }
            if (kinds > 0 && c.Kind == "date") { why = c.Name + " is a date: use year, month or before"; return null; }
            if (o["year"] != null || o["before"] != null || o["month"] != null)
            {
                kinds++;
                if (c.Kind != "date") { why = c.Name + " is not a date"; return null; }
                int y;
                if (o["year"] != null) { if (!int.TryParse(Str(o["year"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out y) || y < 1950 || y > 2090) { why = "a year is outside 1950-2090"; return null; } d.Year = y; }
                if (o["before"] != null) { if (!int.TryParse(Str(o["before"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out y) || y < 1951 || y > 2091) { why = "a year is outside 1950-2090"; return null; } d.Before = y; }
                if (o["month"] != null)
                {
                    DateTime m;
                    if (!DateTime.TryParseExact(Str(o["month"]), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out m) || m.Year < 1950 || m.Year > 2090) { why = "a month is not yyyy-MM"; return null; }
                    d.Month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                }
                if ((d.Year.HasValue ? 1 : 0) + (d.Before.HasValue ? 1 : 0) + (d.Month != null ? 1 : 0) != 1) { why = "give one of year, month or before"; return null; }
            }
            if (o["inForce"] != null)
            {
                kinds++;
                if (c.Kind != "date") { why = c.Name + " is not a date"; return null; }
                int y;
                if (!int.TryParse(Str(o["inForce"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out y) || y < 1950 || y > 2090) { why = "a year is outside 1950-2090"; return null; }
                var u = v.Col(Str(o["until"]));
                if (u == null || u.Kind != "date" || u.Name == c.Name) { why = "“in force” needs the date a record ends (until)"; return null; }
                d.InForce = y; d.Until = u.Name;
            }
            if (o["from"] != null || o["to"] != null)
            {
                kinds++;
                if (c.Kind != "number") { why = c.Name + " is not a number"; return null; }
                double a, b;
                if (!double.TryParse(Str(o["from"]), NumberStyles.Float, CultureInfo.InvariantCulture, out a) || !double.TryParse(Str(o["to"]), NumberStyles.Float, CultureInfo.InvariantCulture, out b)
                    || double.IsNaN(a) || double.IsInfinity(a) || double.IsNaN(b) || double.IsInfinity(b) || b < a) { why = "a range is not two numbers from-to"; return null; }
                d.From = a; d.To = b;
                d.Above = o["above"] != null && o["above"].Type == JTokenType.Boolean && (bool)o["above"];
                d.Last = !d.Above && o["last"] != null && o["last"].Type == JTokenType.Boolean && (bool)o["last"];
            }
            if (o["min"] != null || o["max"] != null || o["below"] != null)
            {
                kinds++;
                if (!ParseRange(o, c, d, out why)) return null;
            }
            if (kinds != 1) { why = "a condition needs exactly one of eq, in, notIn, year, month, before, inForce, from-to or min/max/below"; return null; }
            return d;
        }

        /// <summary>The slider's range (17-Dec-2026): min and/or max or below, on a date (yyyy-MM-dd) or a number column.</summary>
        static bool ParseRange(JObject o, DashColumn c, DashCond d, out string why)
        {
            why = null;
            if (o["max"] != null && o["below"] != null) { why = "a range has max or below, not both"; return false; }
            if (c.Kind == "date")
            {
                DateTime? a = null, b = null, e = null;
                Func<JToken, DateTime?> day = t =>
                {
                    DateTime x;
                    if (t == null) return null;
                    if (!DateTime.TryParseExact(Str(t), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out x) || x.Year < 1900 || x.Year > 2199) throw new FormatException();
                    return x;
                };
                try { a = day(o["min"]); b = day(o["max"]); e = day(o["below"]); }
                catch (FormatException) { why = "a date of the range is not yyyy-MM-dd (1900-2199)"; return false; }
                if (a.HasValue && (b.HasValue && b < a || e.HasValue && e <= a)) { why = "the range's start comes after its end"; return false; }
                d.DMin = a; d.DMax = b; d.DBelow = e;
                return true;
            }
            if (c.Kind == "number")
            {
                double? a = null, b = null, e = null;
                Func<JToken, double?> num = t =>
                {
                    double x;
                    if (t == null) return null;
                    if (!double.TryParse(Str(t), NumberStyles.Float, CultureInfo.InvariantCulture, out x) || double.IsNaN(x) || double.IsInfinity(x)) throw new FormatException();
                    return x;
                };
                try { a = num(o["min"]); b = num(o["max"]); e = num(o["below"]); }
                catch (FormatException) { why = "a number of the range is not a number"; return false; }
                if (a.HasValue && (b.HasValue && b < a || e.HasValue && e <= a)) { why = "the range's start comes after its end"; return false; }
                d.NMin = a; d.NMax = b; d.NBelow = e;
                return true;
            }
            why = c.Name + " is not a date or a number";
            return false;
        }

        internal static string Str(JToken t) { return t == null || t.Type == JTokenType.Null ? "" : t.Type == JTokenType.Float ? ((double)t).ToString("R", CultureInfo.InvariantCulture) : t.ToString().Trim(); }

        internal static string PersonalOnly(DashColumn c) { return c.Name + " is personal (like race, religion or marital status): it is only shown on its own chart, for the whole company"; }
    }

    /// <summary>A number box: count (of rows), countDistinct, sum, average or largest of a column, with an optional condition.</summary>
    public sealed class BoxSpec
    {
        public string Label, Agg, Col, Spark;
        public DashCond Where;
        /// <summary>Shown with a bar (a share of all rows) and "N% of M" below.</summary>
        public bool Meter;

        public JObject ToJson()
        {
            var o = new JObject { ["label"] = Label };
            switch (Agg)
            {
                case "count": o["count"] = "rows"; break;
                case "distinct": o["countDistinct"] = Col; break;
                case "sum": o["sum"] = Col; break;
                case "avg": o["average"] = Col; break;
                case "top": o["largest"] = Col; break;
            }
            if (Where != null) o["where"] = Where.ToJson();
            if (Meter) o["meter"] = true;
            if (Spark != null) o["spark"] = Spark;
            return o;
        }
    }

    /// <summary>A chart: Type cat (one column), two (two columns), date (a line over time) or num (spread of a number).</summary>
    public sealed class ChartSpec
    {
        public string Id, Type, Kind, Grp, By, Split, Per, Title, Why, Unit;
        /// <summary>count (rows), distinct (different values of ValCol), sum (of ValCol) or avg (the average of ValCol, "Make my own
        /// chart" 14-Dec-2026: bars across, bars, a line or a heatmap only - averages are not parts of a whole).</summary>
        public string Agg = "count";
        public string ValCol;
        public double Score;
        public int Width = 4, Top = 8;
        public List<DashCond> Where = new List<DashCond>();
        /// <summary>"Make my own chart": the number columns (By and/or Split) shown in bands - below 0, 0, five round steps, over -
        /// instead of one bar per value. The steps are worked out from the column's own numbers each time it is counted.</summary>
        public List<string> Bands = new List<string>();
        public bool Banded(string col) { return col != null && Bands.Contains(col, StringComparer.OrdinalIgnoreCase); }

        /// <summary>The prototype's names: across -> barsAcross, stacked -> stackedBars (planJson's KJSON).</summary>
        public static readonly Dictionary<string, string> KindJson = new Dictionary<string, string>
        {
            { "across", "barsAcross" }, { "bars", "bars" }, { "pie", "pie" }, { "donut", "donut" }, { "treemap", "treemap" },
            { "stacked", "stackedBars" }, { "heatmap", "heatmap" }, { "line", "line" }, { "spread", "spread" }
        };

        public bool Wide { get { return Type == "date" || Kind == "heatmap"; } }

        /// <summary>The columns its points filter on (a click may only filter on these).</summary>
        public IEnumerable<string> FilterColumns()
        {
            if (By != null) yield return By;
            if (Split != null) yield return Split;
            foreach (var w in Where) yield return w.Col;
        }

        public JObject ToJson()
        {
            var o = new JObject { ["id"] = Id, ["chart"] = KindJson[Kind], ["by"] = By };
            if (Split != null) o["split"] = Split;
            if (Per != null) o["per"] = Per;
            if (Type != "num")
            {
                if (Agg == "sum") o["sum"] = ValCol;
                else if (Agg == "avg") o["average"] = ValCol;
                else if (Agg == "distinct") o["countDistinct"] = ValCol;
                else o["count"] = "rows";
            }
            if (Bands.Count > 0) o["bands"] = new JArray(Bands.Cast<object>().ToArray());
            if (Where.Count > 0) o["where"] = new JArray(Where.Select(w => (object)w.ToJson()).ToArray());
            o["title"] = Title;
            if (!string.IsNullOrEmpty(Why)) o["why"] = Why;
            if (!string.IsNullOrEmpty(Unit)) o["unit"] = Unit;
            o["width"] = Width;
            return o;
        }
    }

    /// <summary>
    /// The dashboard "card": what to show, saved with the form (the Form Builder keeps it in DDM_FORMS). The numbers are not in
    /// it: they are counted from the view each time. "fills": a description column shows its code where the description is blank.
    /// </summary>
    public sealed class DashCard
    {
        public const int Version = 1;
        public List<BoxSpec> Boxes = new List<BoxSpec>();
        /// <summary>Rows of charts; the widths in a row add up to 12 (the last row may stop short).</summary>
        public List<List<ChartSpec>> Rows = new List<List<ChartSpec>>();
        public Dictionary<string, string> Fills = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The employee column (a personal group's size is its number of people), or null: a group's size is its rows.</summary>
        public string People;

        public IEnumerable<ChartSpec> Charts { get { return Rows.SelectMany(r => r); } }

        public JObject ToJson(DashView v)
        {
            var fills = new JObject();
            foreach (var kv in Fills) fills[kv.Key] = kv.Value;
            return new JObject
            {
                ["version"] = Version,
                ["view"] = v.Name,
                ["fills"] = fills,
                ["people"] = People,
                ["boxes"] = new JArray(Boxes.Select(b => (object)b.ToJson()).ToArray()),
                ["rows"] = new JArray(Rows.Select(r => (object)new JArray(r.Select(c => (object)c.ToJson()).ToArray())).ToArray())
            };
        }

        static readonly Dictionary<string, string> KindFromJson = ChartSpec.KindJson.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Reads a saved card and checks every box and chart against the view as it is today. What cannot be counted any more (a
        /// column gone, now sensitive, of another kind; a chart kind only AI Pal makes) is left out with a note - the rest still shows.
        /// </summary>
        public static DashCard Parse(JObject o, DashView v, List<string> notes)
        {
            var card = new DashCard();
            if (o["fills"] is JObject f)
                foreach (var p in f.Properties())
                {
                    var a = v.Col(p.Name); var b = v.Col(DashCond.Str(p.Value));
                    if (a != null && b != null && a.Kind != "date" && b.Kind != "date") card.Fills[a.Name] = b.Name;
                }
            var pc = v.Col(DashCond.Str(o["people"]));
            if (pc != null && pc.Kind != "date" && !pc.Personal) card.People = pc.Name;

            foreach (var t in (o["boxes"] as JArray ?? new JArray()).Take(6))
            {
                var bo = t as JObject; if (bo == null) continue;
                var b = new BoxSpec { Label = DashCond.Str(bo["label"]) };
                if (b.Label.Length > 80) b.Label = b.Label.Substring(0, 80);
                string why = null;
                if (bo["count"] != null) b.Agg = "count";
                else if (bo["countDistinct"] != null) { b.Agg = "distinct"; b.Col = DashCond.Str(bo["countDistinct"]); }
                else if (bo["sum"] != null) { b.Agg = "sum"; b.Col = DashCond.Str(bo["sum"]); }
                else if (bo["average"] != null) { b.Agg = "avg"; b.Col = DashCond.Str(bo["average"]); }
                else if (bo["largest"] != null) { b.Agg = "top"; b.Col = DashCond.Str(bo["largest"]); }
                else why = "it does not say what to count (count, countDistinct, sum, average or largest)";
                if (why == null && b.Col != null)
                {
                    var c = v.Col(b.Col);
                    if (c == null) why = v.WhyNot(b.Col);
                    else if (c.Personal) why = DashCond.PersonalOnly(c);
                    else if ((b.Agg == "sum" || b.Agg == "avg") && c.Kind != "number") why = c.Name + " is not a number";
                    else if ((b.Agg == "distinct" || b.Agg == "top") && c.Kind == "date") why = c.Name + " is a date";
                    else b.Col = c.Name;
                }
                if (why == null && bo["where"] != null && bo["where"].Type != JTokenType.Null)
                {
                    b.Where = DashCond.Parse(bo["where"], v, out why);
                    if (b.Where != null && b.Where.Eq == null && b.Where.In == null && b.Where.NotIn == null) why = "a box's condition must be on values (eq, in or notIn)";
                }
                if (why == null && bo["spark"] != null && bo["spark"].Type != JTokenType.Null)
                {
                    var sc = v.Col(DashCond.Str(bo["spark"]));
                    if (sc != null && sc.Kind == "date") b.Spark = sc.Name;        // a lost spark line is not worth a note
                }
                b.Meter = bo["meter"] != null && bo["meter"].Type == JTokenType.Boolean && (bool)bo["meter"];
                if (b.Label.Length == 0) b.Label = b.Agg == "count" ? "Records" : (b.Col ?? "");
                if (why != null) { notes.Add("The box “" + b.Label + "” was left out: " + why + "."); continue; }
                card.Boxes.Add(b);
            }

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int n = 0;
            foreach (var rt in (o["rows"] as JArray ?? new JArray()))
            {
                var row = new List<ChartSpec>();
                foreach (var t in (rt as JArray ?? new JArray()))
                {
                    var co = t as JObject; if (co == null) continue;
                    if (n >= 12) { notes.Add("A dashboard shows at most 12 charts: the rest were left out."); break; }
                    string why;
                    var ch = ParseChart(co, v, out why);
                    string title = DashCond.Str(co["title"]);
                    if (ch == null) { notes.Add("The chart “" + (title.Length > 0 ? title : DashCond.Str(co["chart"])) + "” was left out: " + why + "."); continue; }
                    if (string.IsNullOrEmpty(ch.Id) || ids.Contains(ch.Id)) { int k = n + 1; while (ids.Contains("p" + k)) k++; ch.Id = "p" + k; }
                    ids.Add(ch.Id);
                    row.Add(ch); n++;
                }
                if (row.Count > 0) card.Rows.Add(row);
            }
            return card;
        }

        static ChartSpec ParseChart(JObject co, DashView v, out string why)
        {
            why = null;
            string kj = DashCond.Str(co["chart"]), kind;
            if (!KindFromJson.TryGetValue(kj, out kind)) { why = "“" + kj + "” charts are not made by the program"; return null; }
            var ch = new ChartSpec { Kind = kind, Id = DashCond.Str(co["id"]) };
            if (ch.Id.Length > 40 || ch.Id.Any(x => !char.IsLetterOrDigit(x) && x != '-' && x != '_')) ch.Id = "";
            ch.Type = kind == "line" ? "date" : kind == "spread" ? "num" : kind == "stacked" || kind == "heatmap" ? "two" : "cat";
            var by = v.Col(DashCond.Str(co["by"]));
            if (by == null) { why = v.WhyNot(DashCond.Str(co["by"])) ?? "no column given"; return null; }
            ch.By = by.Name;
            if (ch.Type == "date" && by.Kind != "date") { why = by.Name + " is not a date"; return null; }
            if (ch.Type == "num" && by.Kind != "number") { why = by.Name + " is not a number"; return null; }
            if ((ch.Type == "cat" || ch.Type == "two") && by.Kind == "date") { why = by.Name + " is a date: use a line chart"; return null; }
            if (ch.Type == "two")
            {
                var sp = v.Col(DashCond.Str(co["split"]));
                if (sp == null) { why = v.WhyNot(DashCond.Str(co["split"])) ?? "no second column given"; return null; }
                if (sp.Kind == "date") { why = sp.Name + " is a date"; return null; }
                if (by.Personal || sp.Personal) { why = DashCond.PersonalOnly(by.Personal ? by : sp); return null; }
                ch.Split = sp.Name;
            }
            if (ch.Type == "date") ch.Per = DashCond.Str(co["per"]) == "month" ? "month" : "year";
            if (ch.Type != "num")
            {
                if (co["sum"] != null)
                {
                    var c = v.Col(DashCond.Str(co["sum"]));
                    if (c == null) { why = v.WhyNot(DashCond.Str(co["sum"])); return null; }
                    if (c.Kind != "number") { why = c.Name + " is not a number"; return null; }
                    ch.Agg = "sum"; ch.ValCol = c.Name;
                }
                else if (co["average"] != null)
                {
                    var c = v.Col(DashCond.Str(co["average"]));
                    if (c == null) { why = v.WhyNot(DashCond.Str(co["average"])); return null; }
                    if (c.Kind != "number") { why = c.Name + " is not a number"; return null; }
                    if (c.Personal) { why = DashCond.PersonalOnly(c); return null; }
                    ch.Agg = "avg"; ch.ValCol = c.Name;
                    // an average is not a part of a whole: no pie, donut, treemap or stacked bars
                    if (kind == "pie" || kind == "donut" || kind == "treemap") ch.Kind = "across";
                    else if (kind == "stacked") ch.Kind = "heatmap";
                }
                else if (co["countDistinct"] != null)
                {
                    var c = v.Col(DashCond.Str(co["countDistinct"]));
                    if (c == null) { why = v.WhyNot(DashCond.Str(co["countDistinct"])); return null; }
                    if (c.Kind == "date") { why = c.Name + " is a date"; return null; }
                    ch.Agg = "distinct"; ch.ValCol = c.Name;
                }
            }
            foreach (var w in (co["where"] as JArray ?? new JArray()).Take(4))
            {
                var d = DashCond.Parse(w, v, out why);
                if (d == null) return null;
                ch.Where.Add(d);
            }
            if (by.Personal && ch.Where.Count > 0) { why = DashCond.PersonalOnly(by); return null; }
            foreach (var bt in (co["bands"] as JArray ?? new JArray()))
            {
                string bn = DashCond.Str(bt);
                var bc = v.Col(bn);
                bool axis = bc != null && (bc.Name == ch.By || bc.Name == ch.Split);
                if (!axis || bc.Kind != "number" || (ch.Type != "cat" && ch.Type != "two")) { why = "“" + bn + "” cannot be shown in bands here (a number column the chart groups by)"; return null; }
                if (bc.Personal) { why = DashCond.PersonalOnly(bc); return null; }
                if (!ch.Banded(bc.Name)) ch.Bands.Add(bc.Name);
            }
            int width;
            ch.Width = int.TryParse(DashCond.Str(co["width"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out width) && width >= 3 && width <= 12 ? width : (ch.Wide ? 8 : 4);
            ch.Title = DashCond.Str(co["title"]);
            if (ch.Title.Length > 120) ch.Title = ch.Title.Substring(0, 120);
            ch.Why = DashCond.Str(co["why"]);
            ch.Unit = DashCond.Str(co["unit"]);
            if (ch.Title.Length == 0)
            {
                string what = ch.Agg == "sum" ? v.Col(ch.ValCol).Caption : ch.Agg == "avg" ? "Average " + v.Col(ch.ValCol).Caption : "Records";
                ch.Title = ch.Type == "num" ? by.Caption + " spread" : ch.Type == "date" ? what + " per " + ch.Per + " (" + by.Caption + ")"
                         : what + " by " + by.Caption + (ch.Split != null ? " and " + v.Col(ch.Split).Caption : "");
            }
            return ch;
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>
    /// The slider (17-Dec-2026, the user's approved prototype 12Pko7237YhNqh1fVbDZpZ): one range slider over the whole dashboard, on
    /// a date or a number column, like a shopping site's price slider. In (put together by the server from the form's settings -
    /// DashboardShow - with the reader's column and range): { slider: { cols:[the designer's columns] (none = the program's picks),
    /// start, col, min, max, below } }. The range filters every box and chart; blanks are left out while it is narrowed.
    /// Out: { slider: { cols, col, unit, lo, hi, step, foldLo, foldHi, counts, blank, all, total, noun } } - the columns people may switch
    /// between, the one shown, its steps (years, months when the records cover about two years or less, or numbers; ends far from
    /// the rest folded into "… or before" / "… or after" / "… and above"), how many records each step has with the clicked bars but
    /// not the slider (the little bars over the track), and how many have no value. The ends come from all the records (the query's
    /// own conditions only), so they stay put while people click; they are kept 10 minutes.
    /// </summary>
    public static partial class DashboardCounter
    {
        /// <summary>The program picks at most this many columns; a designer at most SliderMostColumns.</summary>
        public const int SliderPickColumns = 4, SliderMostColumns = 8;
        /// <summary>A column the program picks: this share of the records has a value (a number: other than 0).</summary>
        public const double SliderFilled = 0.3;
        static readonly ConcurrentDictionary<string, Tuple<DateTime, List<string>>> SliderPicked = new ConcurrentDictionary<string, Tuple<DateTime, List<string>>>();
        static readonly ConcurrentDictionary<string, Tuple<DateTime, SliderEnds>> SliderEndsKept = new ConcurrentDictionary<string, Tuple<DateTime, SliderEnds>>();
        static readonly TimeSpan SliderKeep = TimeSpan.FromMinutes(10);

        /// <summary>A column's steps: unit year (lo/hi are years), month (lo/hi are year * 12 + month - 1) or num; Base = records per
        /// value (a date: per month) with the query's own conditions only.</summary>
        sealed class SliderEnds
        {
            public string Unit; public double Lo, Hi, Step; public bool FoldLo, FoldHi; public long Blank, All;
            /// <summary>The first and last value (a date as yyyy-MM-dd): the "type exact values" boxes start from them at a folded end.</summary>
            public JToken First, Last;
            public List<Tuple<double, long>> Base;
            public int Steps { get { return (int)Math.Round((Hi - Lo) / Step) + 1; } }
        }

        sealed class SliderAsk { public List<DashColumn> Cols; public DashColumn Col; public Filter Range; }

        // ---------- which columns, which one, which range ----------
        /// <summary>The slider's columns and the reader's range (a filter on every chart), or null with no error when the view has no
        /// column to slide (no slider then).</summary>
        static SliderAsk SliderStart(DashDb db, DashView v, string comp, long rows, JObject sj, DashCard card, out string err)
        {
            err = null;
            var cols = new List<DashColumn>();
            foreach (var t in (sj["cols"] as JArray ?? new JArray()))
            {
                var c = SliderColumn(v, DashCond.Str(t));
                if (c != null && !cols.Contains(c) && cols.Count < SliderMostColumns) cols.Add(c);
            }
            if (cols.Count == 0) cols = SliderPicks(db, v, comp, rows, card).Select(n => SliderColumn(v, n)).Where(c => c != null).ToList();
            if (cols.Count == 0) return null;
            var asked = SliderColumn(v, DashCond.Str(sj["col"]));
            bool reader = asked != null && cols.Contains(asked);
            var col = reader ? asked : SliderColumn(v, DashCond.Str(sj["start"]));
            if (col == null || !cols.Contains(col)) col = cols[0];
            var ask = new SliderAsk { Cols = cols, Col = col };
            // the range applies to the column the reader names (a range sent with no usable column is not applied)
            if (reader)
            {
                var o = new JObject { ["col"] = col.Name };
                foreach (var k in new[] { "min", "max", "below" })
                    if (sj[k] != null && sj[k].Type != JTokenType.Null && DashCond.Str(sj[k]).Length > 0) o[k] = sj[k];
                if (o.Count > 1)
                {
                    string why;
                    var d = DashCond.Parse(o, v, out why);
                    if (d == null) { err = "The slider's range cannot be used: " + why + "."; return null; }
                    ask.Range = new Filter { Chart = EveryChart, Where = new List<DashCond> { d } };
                }
            }
            return ask;
        }

        /// <summary>A column the slider may use: usable (not sensitive), not personal, a date or a number.</summary>
        static DashColumn SliderColumn(DashView v, string name)
        {
            var c = v.Col(name);
            return c != null && !c.Personal && (c.Kind == "date" || c.Kind == "number") ? c : null;
        }

        /// <summary>The program's picks: dates and numbers that most records have (SliderFilled; a number other than 0), leaving out
        /// birth dates, who changed the row and when, line and serial numbers, and years or months written as numbers (the picker's
        /// own roles). The date the dashboard draws as a line comes first, then the other dates, then the numbers, in view order; at
        /// most SliderPickColumns. Kept 10 minutes per company, view and set of columns (an Ad Hoc query shows some).</summary>
        static List<string> SliderPicks(DashDb db, DashView v, string comp, long rows, DashCard card)
        {
            var line = card == null ? null : card.Charts.FirstOrDefault(ch => ch.Kind == "line" && ch.By != null)?.By;
            string key = comp.ToUpperInvariant() + "|" + v.Name.ToUpperInvariant() + "|" + string.Join(",", v.Columns.Where(c => c.Usable).Select(c => c.Name)) + "|" + line;
            Tuple<DateTime, List<string>> hit;
            if (SliderPicked.TryGetValue(key, out hit) && DateTime.UtcNow - hit.Item1 < SliderKeep) return hit.Item2;
            var picks = SliderOffer(db, v, comp, rows).Where(s => s.Pick).Select(s => s.Info).ToList();
            var list = picks.OrderBy(i => string.Equals(i.Name, line, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                            .ThenBy(i => i.C.Kind == "date" ? 0 : 1).ThenBy(i => i.Index)
                            .Take(SliderPickColumns).Select(i => i.Name).ToList();
            SliderPicked[key] = Tuple.Create(DateTime.UtcNow, list);
            if (SliderPicked.Count > 500) foreach (var old in SliderPicked.Where(p => DateTime.UtcNow - p.Value.Item1 >= SliderKeep).Select(p => p.Key).ToList()) SliderPicked.TryRemove(old, out _);
            return list;
        }

        /// <summary>One date or number column as the Form Builder's "Pick columns" list shows it.</summary>
        sealed class SliderSeen { public Info Info; public bool Pick; public string NotOffered; }

        /// <summary>The usable date and number columns with how many records have a value, whether the program would pick each, and why
        /// one may not be offered at all (a personal column, who changed the row and when, no values).</summary>
        static List<SliderSeen> SliderOffer(DashDb db, DashView v, string comp, long rows)
        {
            Info who; bool people;
            var infos = DashboardPicker.Roles(db, v, comp, rows, out who, out people);
            var list = new List<SliderSeen>();
            foreach (var i in infos.Where(i => i.C.Kind == "date" || i.C.Kind == "number"))
            {
                long n = Math.Max(1, i.N), filled = i.C.Kind == "date" ? i.NonBlank : i.NonZero;
                string no = null;
                if (i.C.Personal) no = "personal";
                else if (i.Role == "skip" && i.ServerRule != null) no = i.ServerRule;
                else if (i.Role == "skip") no = "the company";
                else if (filled == 0) no = "no values";
                bool pick = no == null && filled >= SliderFilled * n && (i.Role == "date" || i.Role == "num" || i.Role == "measure");
                list.Add(new SliderSeen { Info = i, Pick = pick, NotOffered = no });
            }
            return list;
        }

        /// <summary>The Form Builder's "Pick columns" list ({ view, sliderList:true }, admin): every date and number column of the view -
        /// offered ones with how many records have a value (and how many are 0), the program's picks marked; the others with why not
        /// (sensitive in the View Builder list, personal, record keeping, no values).</summary>
        static JObject SliderList(DashDb db, DashView v, string comp, long rows, DashCard card)
        {
            var seen = SliderOffer(db, v, comp, rows);
            var picks = SliderPicks(db, v, comp, rows, card);
            var offered = new JArray(); var not = new JArray();
            foreach (var s in seen)
            {
                if (s.NotOffered != null) { not.Add(new JObject { ["col"] = s.Info.Name, ["caption"] = SliderWords(s.Info.Caption, s.Info.Name), ["why"] = s.NotOffered }); continue; }
                offered.Add(new JObject
                {
                    ["col"] = s.Info.Name, ["caption"] = SliderWords(s.Info.Caption, s.Info.Name), ["kind"] = s.Info.C.Kind, ["has"] = s.Info.NonBlank,
                    ["zeros"] = s.Info.C.Kind == "number" ? s.Info.NonBlank - s.Info.NonZero : 0, ["pick"] = picks.Contains(s.Info.Name)
                });
            }
            // date and number columns the dashboard leaves out (sensitive, not checked): named with the reason
            foreach (var c in v.Columns.Where(c => !c.Usable && (c.Kind == "date" || c.Kind == "number") && c.LeftOut != "the company column" && c.LeftOut != NotInQuery))
                not.Add(new JObject { ["col"] = c.Name, ["caption"] = SliderWords(c.Caption, c.Name), ["why"] = c.LeftOut });
            return new JObject { ["rows"] = rows, ["offered"] = offered, ["notOffered"] = not, ["picks"] = new JArray(picks.Cast<object>().ToArray()) };
        }

        // ---------- the steps and the little bars ----------
        /// <summary>The answer's "slider": the columns, the one shown, its steps and the records per step (the clicked bars apply, the
        /// slider does not).</summary>
        static JObject SliderAnswer(Ctx x, SliderAsk a, long rows)
        {
            var c = a.Col;
            var res = new JObject
            {
                ["cols"] = new JArray(a.Cols.Select(k => (object)new JObject { ["col"] = k.Name, ["caption"] = SliderWords(k.Caption, k.Name), ["kind"] = k.Kind }).ToArray()),
                ["col"] = c.Name, ["kind"] = c.Kind, ["integer"] = c.Kind == "number" && c.IsInteger, ["noun"] = SliderNoun(x.Card)
            };
            var query = x.Filters.Where(f => f.Chart == EveryChart && f != a.Range).ToList();
            var e = SliderEndsOf(x, c, query);
            if (e == null) { res["none"] = true; return res; }
            res["unit"] = e.Unit; res["lo"] = e.Lo; res["hi"] = e.Hi; res["step"] = e.Step;
            res["foldLo"] = e.FoldLo; res["foldHi"] = e.FoldHi; res["blank"] = e.Blank; res["first"] = e.First; res["last"] = e.Last;
            // the little bars: the clicked bars and the query, not the slider (no clicks: the counts the ends came from)
            var use = x.Filters.Where(f => f != a.Range).ToList();
            bool clicks = use.Count > query.Count;
            // "all": the records with the query's conditions only (the row box's "out of 959"); "total": with the clicked bars too, not the
            // slider (the count shown while the slider is dragged back to the full range)
            res["all"] = e.All;
            if (a.Range == null) res["total"] = rows;
            else if (!clicks) res["total"] = e.All;
            else { var wt = SliderWhere(x, use); res["total"] = DashboardPicker.L(x.Db.Rows("SELECT COUNT_BIG(*) FROM " + x.Src(wt) + " WHERE " + wt.Sql, wt.Ps)[0][0]); }
            var counts = new long[e.Steps];
            if (c.Kind == "date")
            {
                var per = clicks ? MonthCounts(x, c, use) : e.Base;
                foreach (var p in per) counts[StepOf(e, e.Unit == "year" ? Math.Floor(p.Item1 / 12) : p.Item1)] += p.Item2;
            }
            else
            {
                var w = SliderWhere(x, use);
                string n = DashSql.Num(c), q = DashSql.Q(c.Name);
                string pLo = w.Param(e.Lo), pStep = w.Param(e.Step);
                foreach (var r in x.Db.Rows("SELECT b, COUNT_BIG(*) FROM (SELECT FLOOR((" + n + " - " + pLo + ") / " + pStep + ") AS b FROM " + x.Src(w) +
                                            " WHERE " + w.Sql + " AND " + q + " IS NOT NULL) t GROUP BY b", w.Ps))
                    counts[Clamp(r[0] == null ? 0 : DashboardPicker.D(r[0]), e.Steps)] += DashboardPicker.L(r[1]);
            }
            res["counts"] = new JArray(counts.Cast<object>().ToArray());
            if (a.Range != null) res["range"] = a.Range.Where[0].ToJson();
            return res;
        }

        /// <summary>A column's name as the slider shows it: a caption written as one word in capitals (a query's START_DATE, DAYS) in
        /// words (Start Date, Days); other captions as they are.</summary>
        static string SliderWords(string caption, string name)
        {
            string s = (string.IsNullOrWhiteSpace(caption) ? name : caption).Trim();
            if (s.Any(char.IsLetter) && s == s.ToUpperInvariant() && !s.Contains(" "))
                s = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Replace('_', ' ').Trim().ToLowerInvariant());
            return s;
        }

        static int Clamp(double i, int steps) { return (int)Math.Max(0, Math.Min(steps - 1, i)); }
        static int StepOf(SliderEnds e, double v) { return Clamp(Math.Floor((v - e.Lo) / e.Step), e.Steps); }

        /// <summary>What people count: the dashboard's row box ("Employees", "Records"), in small letters.</summary>
        static string SliderNoun(DashCard card)
        {
            var b = card == null ? null : card.Boxes.FirstOrDefault(x => x.Agg == "count" && x.Where == null && !string.IsNullOrWhiteSpace(x.Label));
            return b == null ? "records" : b.Label.Trim().ToLowerInvariant();
        }

        /// <summary>The company and the given filters.</summary>
        static Sqlw SliderWhere(Ctx x, IEnumerable<Filter> use)
        {
            var w = new Sqlw();
            w.Add("[COMP_CODE] = " + w.Param(x.Comp));
            foreach (var f in use) foreach (var d in f.Where) w.Add(x.Cond(w, d));
            return w;
        }

        /// <summary>Records per month of a date (year * 12 + month - 1); blanks left out.</summary>
        static List<Tuple<double, long>> MonthCounts(Ctx x, DashColumn c, IEnumerable<Filter> use)
        {
            var w = SliderWhere(x, use);
            string q = DashSql.Q(c.Name), k = "YEAR(" + q + ") * 12 + MONTH(" + q + ") - 1";
            return x.Db.Rows("SELECT " + k + ", COUNT_BIG(*) FROM " + x.Src(w) + " WHERE " + w.Sql + " AND " + q + " IS NOT NULL GROUP BY " + k, w.Ps)
                       .Select(r => Tuple.Create(DashboardPicker.D(r[0]), DashboardPicker.L(r[1]))).OrderBy(t => t.Item1).ToList();
        }

        /// <summary>A column's steps from all its records (the query's conditions only), kept 10 minutes; null when no record has a value.</summary>
        static SliderEnds SliderEndsOf(Ctx x, DashColumn c, List<Filter> query)
        {
            var w0 = SliderWhere(x, query);
            string key = x.Comp.ToUpperInvariant() + "|" + x.V.Name.ToUpperInvariant() + "|" + c.Name.ToUpperInvariant() + "|" + w0.Sig;
            Tuple<DateTime, SliderEnds> hit;
            if (SliderEndsKept.TryGetValue(key, out hit) && DateTime.UtcNow - hit.Item1 < SliderKeep) return hit.Item2;
            var e = c.Kind == "date" ? DateEnds(x, c, query) : NumberEnds(x, c, query);
            if (e == null) return null;
            SliderEndsKept[key] = Tuple.Create(DateTime.UtcNow, e);
            if (SliderEndsKept.Count > 500) foreach (var old in SliderEndsKept.Where(p => DateTime.UtcNow - p.Value.Item1 >= SliderKeep).Select(p => p.Key).ToList()) SliderEndsKept.TryRemove(old, out _);
            return e;
        }

        /// <summary>The records, those without a value, and the first and last value, with the query's conditions.</summary>
        static void Extent(Ctx x, DashColumn c, List<Filter> query, SliderEnds e)
        {
            var w = SliderWhere(x, query);
            string q = DashSql.Q(c.Name), v = c.Kind == "date" ? q : DashSql.Num(c);
            var r = x.Db.Rows("SELECT COUNT_BIG(*) - COUNT_BIG(" + q + "), MIN(" + v + "), MAX(" + v + "), COUNT_BIG(*) FROM " + x.Src(w) + " WHERE " + w.Sql, w.Ps)[0];
            e.Blank = DashboardPicker.L(r[0]); e.All = DashboardPicker.L(r[3]);
            Func<object, JToken> one = o => o == null ? null : o is DateTime d ? (JToken)d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                                          : o is DateTimeOffset t ? (JToken)t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : (JToken)DashboardPicker.D(o);
            e.First = one(r[1]); e.Last = one(r[2]);
        }

        /// <summary>A date: years, or months when 96% of the records fall within about two calendar years (the 2nd and 98th percentile
        /// years at most one apart - "this year's" queries). An end more than 5 years (6 months) past the 2nd/98th percentile is folded.</summary>
        static SliderEnds DateEnds(Ctx x, DashColumn c, List<Filter> query)
        {
            var months = MonthCounts(x, c, query);
            long n = months.Sum(m => m.Item2);
            if (n == 0) return null;
            var years = months.GroupBy(m => Math.Floor(m.Item1 / 12)).Select(g => Tuple.Create(g.Key, g.Sum(m => m.Item2))).OrderBy(t => t.Item1).ToList();
            bool byMonth = Rank(years, (long)Math.Ceiling(0.98 * (n - 1))) - Rank(years, (long)Math.Floor(0.02 * (n - 1))) <= 1;
            var vals = byMonth ? months : years;
            double min = vals[0].Item1, max = vals[vals.Count - 1].Item1;
            double p2 = Rank(vals, (long)Math.Floor(0.02 * (n - 1))), p98 = Rank(vals, (long)Math.Ceiling(0.98 * (n - 1)));
            var e = new SliderEnds { Unit = byMonth ? "month" : "year", Lo = min, Hi = max, Step = 1, Base = months };
            Extent(x, c, query, e);
            double far = byMonth ? 6 : 5;
            if (min < p2 - far) { e.Lo = p2; e.FoldLo = true; }
            if (max > p98 + far) { e.Hi = p98; e.FoldHi = true; }
            if (e.Hi <= e.Lo) e.Hi = e.Lo + e.Step;
            return e;
        }

        /// <summary>A number: from its smallest value (rounded down) to its largest, in steps of 1 when they span up to 100, else about 50
        /// round steps (1, 2, 5, 10, 20, ...). A top value more than twice the 98th percentile ("999,999" for "no limit") is folded.</summary>
        static SliderEnds NumberEnds(Ctx x, DashColumn c, List<Filter> query)
        {
            var w = SliderWhere(x, query);
            string n = DashSql.Num(c), q = DashSql.Q(c.Name);
            var rows = x.Db.Rows("SELECT TOP 1 MIN(" + n + ") OVER (), MAX(" + n + ") OVER (), PERCENTILE_DISC(0.98) WITHIN GROUP (ORDER BY " + n + ") OVER () FROM " +
                                 x.Src(w) + " WHERE " + w.Sql + " AND " + q + " IS NOT NULL", w.Ps);
            if (rows.Count == 0 || rows[0][0] == null) return null;
            double min = DashboardPicker.D(rows[0][0]), max = DashboardPicker.D(rows[0][1]), p98 = DashboardPicker.D(rows[0][2]);
            var e = new SliderEnds { Unit = "num", Lo = Math.Floor(min), Hi = max };
            Extent(x, c, query, e);
            if (p98 > 0 && max > 2 * p98) { e.FoldHi = true; e.Hi = p98; }
            double span = Math.Max(1, e.Hi - e.Lo);
            e.Step = span <= 100 ? 1 : NiceStep(span / 50);
            e.Hi = Math.Ceiling(e.Hi / e.Step) * e.Step; e.Lo = Math.Floor(e.Lo / e.Step) * e.Step;
            if (e.Hi <= e.Lo) e.Hi = e.Lo + e.Step;
            return e;
        }

        /// <summary>The value at a 0-based rank of the records, from (value, records) sorted by value.</summary>
        static double Rank(List<Tuple<double, long>> sorted, long rank)
        {
            long seen = 0;
            foreach (var t in sorted) { seen += t.Item2; if (seen > rank) return t.Item1; }
            return sorted[sorted.Count - 1].Item1;
        }

        static double NiceStep(double x)
        {
            double p = Math.Pow(10, Math.Floor(Math.Log10(x))), m = x / p;
            return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * p;
        }
    }
}

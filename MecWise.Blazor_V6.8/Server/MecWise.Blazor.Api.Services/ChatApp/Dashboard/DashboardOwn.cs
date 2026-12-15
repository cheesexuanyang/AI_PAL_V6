using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>
    /// "Make my own chart" (14-Dec-2026; the user's go on mock-up v5, Uof1D4pc4KYLAuWRNHEQrt). In the Design window's "Add a chart",
    /// a small window with six boxes - What to show, Group by, Split by, Year, Only where, Value - and a Preview. The person picks
    /// columns; the PROGRAM picks the chart (no AI): a date makes a line, a number is shown in bands, two columns make stacked bars or a
    /// heatmap, averages are never parts of a whole, a column that overlaps (one employee in two groups) is never a donut. The chart is
    /// then an ordinary saved chart (its kind, columns, bands and conditions), counted like any other.
    /// The view's marks (AI_VIEW_BALANCE) decide what "a year" means (DashMarks) and which numbers are balances (DashBalances).
    /// </summary>
    public static partial class DashboardCounter
    {
        const int OwnYears = 12, OwnValuesMax = 500, OwnLabelsMax = 5000;

        /// <summary>
        /// The boxes' choices, from the same first look as the program's picks: { people: { col, caption } (the employee column, or
        /// null: then only records are counted), numbers: [{ col, caption, total (an amount: may be added up), balance }], words: [{ col,
        /// caption, values }], dates: [{ col, caption }] (dates over 2+ years: a line), years: [{ v: "COL|YYYY", name, find }], unit }.
        /// Personal columns (race, religion, marital status) are left out: they are only shown on their own chart.
        /// </summary>
        static JObject OwnColumns(DashDb db, DashView v, string comp, long rows)
        {
            Info who; bool people;
            var infos = DashboardPicker.Roles(db, v, comp, rows, out who, out people);
            Func<Info, bool> fine = i => i.C.Usable && !i.C.Personal;
            var words = new JArray(); var nums = new JArray(); var dates = new JArray(); var years = new JArray();
            foreach (var i in infos.Where(fine))
            {
                if (i.Role == "cat" && i.Distinct >= 2 && i.Distinct <= OwnLabelsMax)
                    words.Add(new JObject { ["col"] = i.Name, ["caption"] = i.Caption, ["values"] = i.Distinct });
                else if ((i.Role == "measure" || i.Role == "num") && i.C.Kind == "number")
                    nums.Add(new JObject { ["col"] = i.Name, ["caption"] = i.Caption, ["total"] = i.IsMeasure, ["balance"] = v.Balances != null && v.Balances.Cols.Contains(i.Name) });
                else if (i.Role == "date" && i.YearsInRange >= 2)
                    dates.Add(new JObject { ["col"] = i.Name, ["caption"] = i.Caption });
            }
            // the years: the view's mark (a period: "in force in"; one date: "<date> in"), else each date that makes a line
            var m = v.Marks;
            Action<Info, Func<int, string>> addYears = (i, name) =>
            {
                if (i == null || !i.MaxYear.HasValue || !i.MinYear.HasValue) return;
                for (int y = i.MaxYear.Value; y >= Math.Max(i.MinYear.Value, i.MaxYear.Value - OwnYears + 1); y--)
                    years.Add(new JObject { ["v"] = i.Name + "|" + y.ToString(CultureInfo.InvariantCulture), ["name"] = name(y), ["find"] = y.ToString(CultureInfo.InvariantCulture) });
            };
            string yearKind;
            var markFrom = m != null && m.YearFrom != null ? infos.FirstOrDefault(i => i.Name == m.YearFrom) : null;
            if (markFrom != null && m.Period) { yearKind = "period"; addYears(markFrom, y => "in force in " + y); }
            else if (markFrom != null) { yearKind = "date"; addYears(markFrom, y => markFrom.Caption + " in " + y); }
            else
            {
                yearKind = "dates";
                foreach (var i in infos.Where(i => fine(i) && i.Role == "date" && i.YearsInRange >= 2)) addYears(i, y => i.Caption + " in " + y);
            }
            var unit = m != null && m.Unit != null ? v.Col(m.Unit) : null;
            return new JObject
            {
                ["people"] = people && fine(who) ? new JObject { ["col"] = who.Name, ["caption"] = who.Caption } : null,
                ["numbers"] = nums, ["words"] = words, ["dates"] = dates, ["years"] = years, ["yearKind"] = yearKind,
                ["unit"] = unit != null ? new JObject { ["col"] = unit.Name, ["caption"] = unit.Caption } : null
            };
        }

        /// <summary>The "Value" box of "Only where": the column's values with their records, most first (at most 500), as charts label
        /// them (a description: its code where it is blank, as the dashboard's card fills it).</summary>
        static JArray OwnValues(DashDb db, DashView v, string comp, string col, JObject saved, out string err)
        {
            err = null;
            var c = v.Col(col);
            if (c == null) { err = v.WhyNot(col) ?? "No column given."; return null; }
            if (c.Personal) { err = DashCond.PersonalOnly(c) + "."; return null; }
            if (c.Kind == "date") { err = c.Name + " is a date: pick a year instead."; return null; }
            var card = saved != null ? DashCard.Parse(saved, v, new List<string>()) : new DashCard();
            var x = new Ctx { Db = db, V = v, Comp = comp, Card = card, Filters = new List<Filter>() };
            var arr = new JArray();
            foreach (var r in db.Rows("SELECT TOP (" + OwnValuesMax + ") t.k, COUNT_BIG(*) FROM (SELECT " + x.Label(c.Name) + " AS k FROM " + x.From +
                                      " WHERE [COMP_CODE] = @c) t GROUP BY t.k ORDER BY COUNT_BIG(*) DESC, t.k", DashDb.P("@c", comp)))
                arr.Add(new JObject { ["v"] = (string)r[0], ["n"] = DashboardPicker.L(r[1]) });
            return arr;
        }

        static string Lower1(string s) { return string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s.Substring(1); }

        /// <summary>
        /// The chart for the boxes: { m: "emp" | "rows" | "sum:COL" | "avg:COL", people, by, byKind, split, splitKind, year: "COL|YYYY", oc,
        /// ov } -> a one-chart card (chart id "pv") with its notes, or null + why nothing can be shown (no records). The program's
        /// rules (the mock-up's): one read of the chart's rows decides the kind; Run then counts it.
        /// </summary>
        static DashCard OwnCard(DashDb db, DashView v, string comp, JObject own, JObject saved, List<string> notes, out string none)
        {
            none = null;
            var onCard = saved != null ? DashCard.Parse(saved, v, new List<string>()) : new DashCard();
            Func<string, string> cap = c => v.Col(c).Caption;
            Func<string, string> S = k => DashCond.Str(own[k]);

            // ---- the boxes, checked against the view ----
            Func<string, string, string> kindOf = (col, said) =>
            {
                var c = v.Col(col);
                if (c == null || c.Personal) return null;
                if (c.Kind == "date") return "date";
                if (c.Kind == "number" && said != "word") return "num";        // a number with 2 values is listed as a word
                return "word";
            };
            var byC = v.Col(S("by"));
            if (byC == null) { none = v.WhyNot(S("by")) ?? "Pick a column in Group by."; return null; }
            string by = byC.Name, kb = kindOf(by, S("byKind"));
            if (kb == null) { none = DashCond.PersonalOnly(byC) + "."; return null; }
            string split = null, ks = null;
            var spC = v.Col(S("split"));
            if (spC != null && kb != "date" && spC.Name != by)
            {
                split = spC.Name; ks = kindOf(split, S("splitKind"));
                if (ks == null || ks == "date") { split = null; ks = null; }
            }
            string agg = "rows", valCol = null;
            string m = S("m");
            if (m.StartsWith("sum:") || m.StartsWith("avg:"))
            {
                var vc = v.Col(m.Substring(4));
                if (vc == null || vc.Kind != "number" || vc.Personal) { none = "Pick what to show again: " + (v.WhyNot(m.Substring(4)) ?? m.Substring(4) + " is not a number") + "."; return null; }
                agg = m.Substring(0, 3); valCol = vc.Name;
            }
            var pc = v.Col(S("people"));
            if (m == "emp" && pc != null && pc.Kind != "date" && !pc.Personal) { agg = "emp"; valCol = pc.Name; }

            // the year: the view's period mark -> "in force"; else that date's year
            var conds = new List<DashCond>();
            string yearText = null, yearTitle = null;
            string ys = S("year");
            int bar = ys.LastIndexOf('|'), year;
            if (kb != "date" && bar > 0 && int.TryParse(ys.Substring(bar + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out year) && year >= 1950 && year <= 2090)
            {
                var yc = v.Col(ys.Substring(0, bar));
                if (yc != null && yc.Kind == "date")
                {
                    var mk = v.Marks;
                    if (mk != null && mk.Period && mk.YearFrom == yc.Name)
                    {
                        conds.Add(new DashCond { Col = yc.Name, InForce = year, Until = mk.YearTo });
                        yearText = "in force in " + year; yearTitle = "In force in " + year;
                    }
                    else
                    {
                        conds.Add(new DashCond { Col = yc.Name, Year = year });
                        yearText = yc.Caption + " in " + year; yearTitle = yearText;
                    }
                }
            }
            string oc = null, ov = null;
            var ocC = v.Col(S("oc"));
            if (ocC != null && !ocC.Personal && ocC.Kind != "date" && own["ov"] != null && own["ov"].Type != JTokenType.Null)
            {
                oc = ocC.Name; ov = S("ov");
                if (ov.Length > 400) { none = "The value is too long."; return null; }
                conds.Add(new DashCond { Col = oc, Eq = ov });
            }

            // ---- what is counted ----
            if (agg == "emp" && (kb == "num" || ks == "num")) { agg = "rows"; valCol = null; notes.Add("Numbers in bands count records, not employees."); }
            string what = agg == "emp" ? "Employees" : agg == "rows" ? "Records" : (agg == "sum" ? "Total " : "Average ") + cap(valCol);
            var ch = new ChartSpec { Id = "pv", By = by, Where = conds, Per = "year" };
            if (agg == "emp") { ch.Agg = "distinct"; ch.ValCol = valCol; ch.Unit = "employees"; }
            else if (agg == "rows") { ch.Agg = "count"; ch.Unit = "records"; }
            else if (agg == "sum") { ch.Agg = "sum"; ch.ValCol = valCol; }
            else { ch.Agg = "avg"; ch.ValCol = valCol; ch.Unit = "on average"; }
            if (kb == "num") ch.Bands.Add(by);
            if (ks == "num") ch.Bands.Add(split);
            if (kb == "date") { ch.Type = "date"; ch.Kind = "line"; }
            else if (split == null) { ch.Type = "cat"; ch.Kind = "across"; }
            else { ch.Type = "two"; ch.Kind = "heatmap"; ch.Split = split; }

            // a balance is a reading at one time: never added up over a person's records (the balance mark)
            var b = v.Balances;
            var bals = new[] { valCol, kb == "num" ? by : null, ks == "num" ? split : null }
                .Where(c => c != null && b != null && b.Cols.Contains(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (bals.Count > 0)
            {
                var per = b.Per.Where(p => pc == null || !string.Equals(p, pc.Name, StringComparison.OrdinalIgnoreCase))
                               .Select(p => { var c = v.Col(p); return c != null ? c.Caption : p; }).ToList();
                notes.Add("Uses each person's latest record" + (per.Count > 0 ? " per " + string.Join(" and ", per) : "") +
                          (kb == "date" ? " in each year" : yearText != null ? " " + yearText : "") + ", because " + string.Join(" and ", bals.Select(cap)) +
                          (bals.Count > 1 ? " are balances" : " is a balance") + " (a mark in the View Builder list).");
            }

            // ---- one read of the chart's rows: how many values, overlaps, below 0 ----
            var card1 = new DashCard { Fills = onCard.Fills };
            card1.Rows.Add(new List<ChartSpec> { ch });
            var x = new Ctx { Db = db, V = v, Comp = comp, Card = card1, Filters = new List<Filter>() };
            var n = Plan(x).Charts[ch.Id];
            var all = n.Of(n.DimAll).FirstOrDefault();
            if (all == null || all.Count == 0)
            {
                none = "There are no records" + (yearText != null ? " " + yearText : "") + (oc != null ? " where " + cap(oc) + " is " + ov : "") +
                       (ch.Bands.Count > 0 ? " with " + string.Join(" and ", ch.Bands.Select(cap)) : "") + ".";
                return null;
            }
            // the numbers mix units (the unit mark): say so, and how to keep them apart
            var mk2 = v.Marks;
            if (mk2 != null && mk2.Unit != null && (agg == "sum" || agg == "avg" || kb == "num" || ks == "num") && mk2.Unit != by && mk2.Unit != split && mk2.Unit != oc)
            {
                var w = ChartBase(x, ch);
                var units = db.Rows("SELECT TOP 4 t.u FROM (SELECT " + DashSql.T(v.Col(mk2.Unit)) + " AS u FROM " + x.Src(w) + " WHERE " + w.Sql + ") t WHERE t.u IS NOT NULL GROUP BY t.u ORDER BY COUNT_BIG(*) DESC", w.Ps)
                              .Select(r => (string)r[0]).ToList();
                if (units.Count > 1)
                    notes.Add("These numbers mix " + string.Join(" and ", units.Take(3)) + (units.Count > 3 ? " and more" : "") + " (" + cap(mk2.Unit) + "): add “only where " +
                              cap(mk2.Unit) + " is …”, or split by it.");
            }
            string only = oc != null ? " · only " + ov : "";

            if (ch.Type == "date")
            {
                int ny = n.Of(n.DimN).Count(g => g.N.HasValue && g.N.Value >= 0);
                if (ny == 0) { none = "No record has a " + cap(by) + "."; return null; }
                ch.Title = what + " per year (" + cap(by) + ")";
                ch.Why = ny + (ny == 1 ? " year" : " years") + " → one point per year";
            }
            else if (ch.Type == "cat")
            {
                var groups = n.Of(n.DimA).Where(g => g.A != null).ToList();
                int count = groups.Count;
                ch.Title = what + " by " + cap(by);
                if (kb == "num") { ch.Kind = "bars"; ch.Why = "A number, grouped into bands"; }
                else
                {
                    bool overlap = agg == "emp" && groups.Sum(g => n.ValueOf(g)) > n.ValueOf(all);
                    if (overlap && count <= 6)
                        notes.Add("One employee can be in more than one group (they add up to more than " + DashText.Fmt(n.ValueOf(all)) + "), so it is bars, not a donut.");
                    bool allPos = groups.All(g => !(n.ValueOf(g) < 0));
                    ch.Kind = agg != "avg" && !overlap && count <= 6 && allPos ? "donut" : "across";
                    ch.Why = count + (count == 1 ? " value" : " values") + (count > 8 && ch.Kind == "across" ? " → top 8 + all others" : "");
                }
            }
            else
            {
                Func<string, int> nOf = col => col == by ? n.Of(n.DimA).Count(g => g.A != null) : n.Of(n.DimB).Count(g => g.B != null);
                string gCol = by, sCol = split, kg = kb, kss = ks;
                if (kb == "word" && ks == "word")
                {
                    if (nOf(split) > nOf(by))
                    {
                        gCol = split; sCol = by; kg = ks; kss = kb;
                        notes.Add(cap(gCol) + " has more values, so it makes the bars and " + cap(sCol) + " splits them.");
                    }
                }
                else if (kb != ks)
                {
                    string wc = kb == "word" ? by : split, nc = kb == "num" ? by : split;
                    if (nOf(wc) <= 4 && agg != "avg") { gCol = nc; sCol = wc; kg = "num"; kss = "word"; }
                    else { gCol = wc; sCol = nc; kg = "word"; kss = "num"; }
                }
                bool neg = agg == "sum" && n.Of(n.DimAB).Any(g => n.ValueOf(g) < 0);
                bool heat = agg == "avg" || (kg == "num" && kss == "num") || kss == "num" || (kss == "word" && nOf(sCol) > 4) || neg;
                if (heat)
                    notes.Add(agg == "avg" ? "Averages cannot be stacked, so it is a heatmap (darker = higher)."
                            : kg == "num" && kss == "num" ? "Two numbers: each square counts the records in both bands (darker = more)."
                            : neg ? "Some totals are below 0, so it is a heatmap (darker = more)."
                            : kss == "num" ? "The bands make the columns, so it is a heatmap (darker = more)."
                            : cap(sCol) + " has many values, so it is a heatmap (darker = more).");
                ch.Kind = heat ? "heatmap" : "stacked";
                ch.By = gCol; ch.Split = sCol;
                ch.Title = what + " by " + cap(gCol) + " and " + cap(sCol);
                ch.Why = (heat ? cap(gCol) + " down, " + cap(sCol) + " across" : "Each bar split by " + cap(sCol)) + (ch.Bands.Count > 0 ? " · numbers in bands" : "");
            }
            ch.Title += only;
            if (yearTitle != null) { ch.Title = yearTitle + ": " + Lower1(ch.Title); ch.Why += " · only " + yearText; }
            if (oc != null) ch.Why += " · only where " + cap(oc) + " is " + ov;
            if (ch.Title.Length > 120) ch.Title = ch.Title.Substring(0, 119) + "…";
            ch.Width = ch.Wide ? 8 : 4;

            var card = new DashCard { Fills = onCard.Fills, People = agg == "emp" ? valCol : onCard.People };
            card.Rows.Add(new List<ChartSpec> { ch });
            return card;
        }
    }
}

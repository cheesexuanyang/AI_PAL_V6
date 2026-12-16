using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>One label of a column with its rows: count, different people (who), and the sums of the measures.</summary>
    internal sealed class Grp { public string Key; public long N, D; public double[] S; }

    /// <summary>What the picker learnt about one usable column (the prototype's "info").</summary>
    internal sealed class Info
    {
        public DashColumn C; public int Index;
        public long N, NonBlank, Distinct, NonZero, YearsInRange, OutOfRange, NotWhole;
        public double Sum, SumSq;
        public double? Min, Max;
        public int? MinYear, MaxYear;
        /// <summary>The server's own rule that set the role (views have columns the prototype's queries did not), or null.</summary>
        public string ServerRule;
        public bool IsMeasure;
        public string Role = "cat";
        public Info CodeOf;
        public bool CodeFill;
        public int Groups; public long BlankRows; public bool Ordered, Numeric;
        public List<Grp> Labels = new List<Grp>();
        public string Cap { get { return C.Caption + " " + C.Name; } }
        public string Caption { get { return C.Caption; } }
        public string Name { get { return C.Name; } }
    }

    /// <summary>
    /// The program's picks: the prototype's rules (adhoc_dash, 8-Dec-2026 "calmer dashboard"), moved to the server. Three reads
    /// look at the columns (how many values, blanks, which column is a code with its description, the labels with their
    /// counts); then up to 4 number boxes and up to 8 charts are picked, one column leading one chart at most.
    /// </summary>
    public static class DashboardPicker
    {
        static readonly string[] Words = { "balance", "used", "pending", "entitle", "amount", "total", "hours", "days", "cost", "claim", "salary", "pay" };
        static readonly string[] Prio = { "balance", "amount", "total", "used", "pending", "entitle" };
        static readonly string[] Order = { "measure", "donut", "stacked", "bars", "heatmap", "treemap", "line", "spread", "across" };
        const string Sep = "␞";
        /// <summary>A column with more different values than this is not charted (its labels would not be read anyway).</summary>
        const long MaxLabels = 5000;
        /// <summary>Big views (10-Dec-2026): when the company has more rows than this, the picks (and the "Add a chart" list) are made
        /// from a random sample of about SampleSize rows, copied once into a temporary table that lasts for this count only. Every
        /// number shown is still counted from all the rows. The pay slips (21k rows, 74 columns) took 27 s to pick from all rows.
        /// long.MaxValue = never (the prototype comparison). Above 15,000 rows only: views of 5,000-15,000 rows pick from every row in
        /// under 5 s, and on 3 of 4 such views the sample changed the picks; of the 5 bigger views in the 100-view list, 4 picked the same
        /// charts from the sample and 1 differed by one chart (10-Dec-2026).</summary>
        public static long SampleAbove = 15000;
        public static int SampleSize = 5000;

        static readonly Regex CompRx = new Regex(@"comp(any)?[ _]?code", RegexOptions.IgnoreCase);
        static readonly Regex BirthRx = new Regex(@"birth|dob", RegexOptions.IgnoreCase);
        static readonly Regex WhoCapRx = new Regex(@"(^|[\s_])(id|no)\.?$", RegexOptions.IgnoreCase);
        static readonly Regex WhoNameRx = new Regex(@"(^|_)(ID|NO)$");
        static readonly Regex NameRx = new Regex(@"name", RegexOptions.IgnoreCase);
        static readonly Regex DescRx = new Regex(@"desc", RegexOptions.IgnoreCase);
        static readonly Regex PeopleRx = new Regex(@"empe|employee|staff", RegexOptions.IgnoreCase);
        // values with an order of their own: "1. Low", "2. Medium" - and months written as text, 2026-07 or 2026/07 (15-Dec-2026: they
        // were sorted by size, 07 05 06). Ordered values keep their order (DashText.NaturalComparer) and draw as columns.
        internal static readonly Regex OrderedRx = new Regex(@"^[0-9]+\.\s|^(19|20)[0-9]{2}[-/](0[1-9]|1[0-2])$");
        static readonly Regex NumericRx = new Regex(@"^-?[0-9]+(\.[0-9]+)?$");

        /// <summary>The program's card for this view.</summary>
        public static DashCard Pick(DashDb db, DashView v, string comp, long rows)
        {
            return Pick(db, v, comp, rows, null);
        }

        /// <param name="roles">When not null, gets each column's role after the first look (and "@who"): for the prototype comparison.</param>
        public static DashCard Pick(DashDb db, DashView v, string comp, long rows, IDictionary<string, string> roles)
        {
            var s = Look(db, v, comp, rows, roles, false);
            return Plan(s.I, s.N, s.Who, s.People, s.RowPeople, s.Picked, s.Summed, null, null);
        }

        /// <summary>The Design window's "Add a chart" list (round 2b): the charts the program would make for the columns this card does
        /// not use yet - one-column charts, a line per date, a spread per number, stacked bars of two columns, totals split by the
        /// column that splits them most (the prototype's addList). At most 14. Made exactly as picked charts are, so the same
        /// titles and the same personal rules.</summary>
        public static List<ChartSpec> Suggest(DashDb db, DashView v, string comp, long rows, DashCard card)
        {
            var s = Look(db, v, comp, rows, null, true);
            var more = new List<ChartSpec>();
            Plan(s.I, s.N, s.Who, s.People, s.RowPeople, s.Picked, s.Summed, card ?? new DashCard(), more);
            foreach (var c in more) c.Width = c.Wide ? 8 : 4;
            return more;
        }

        /// <summary>"Make my own chart" (14-Dec-2026): each column's role from the same first look as the picks (rows, blanks, different
        /// values, codes with their descriptions; a sample on big views), and the employee column. No labels are read.</summary>
        internal static List<Info> Roles(DashDb db, DashView v, string comp, long rows, out Info who, out bool people)
        {
            string src = rows > SampleAbove ? Sample(db, v, comp, rows) : DashSql.From(v);
            var infos = Profile(db, v, comp, src);
            long n = infos.Count > 0 ? infos[0].N : rows;
            Classify(infos, n);
            who = infos.FirstOrDefault(i => i.Role == "who" && PeopleRx.IsMatch(i.Cap)) ?? infos.FirstOrDefault(i => i.Role == "who");
            Pairs(db, v, comp, infos, src);
            people = who != null && PeopleRx.IsMatch(who.Cap);
            return infos;
        }

        /// <summary>What the first look at the view found.</summary>
        sealed class Seen { public List<Info> I; public long N; public Info Who; public bool People, RowPeople; public List<Measure> Picked; public Info[] Summed; }

        static Seen Look(DashDb db, DashView v, string comp, long rows, IDictionary<string, string> roles, bool sumAll)
        {
            string src = rows > SampleAbove ? Sample(db, v, comp, rows) : DashSql.From(v);
            var infos = Profile(db, v, comp, src);
            long n = infos.Count > 0 ? infos[0].N : rows;
            Classify(infos, n);
            // the employee column counts people when there is one; else the first identifier (the prototype took the first)
            var who = infos.FirstOrDefault(i => i.Role == "who" && PeopleRx.IsMatch(i.Cap)) ?? infos.FirstOrDefault(i => i.Role == "who");
            if (roles != null)
            {
                foreach (var i in infos) roles[i.Name] = i.Role + (i.ServerRule != null ? "|" + i.ServerRule : "") + (i.IsMeasure ? "|measure" : "");
                if (who != null) roles["@who"] = who.Name;
            }
            Pairs(db, v, comp, infos, src);
            bool people = who != null && PeopleRx.IsMatch(who.Cap);
            bool rowPeople = who != null && who.Distinct == n;
            var picked = PickMeasures(infos, n);
            // the picks add up the picked numbers only; the "Add a chart" list offers a total for every number column
            var summed = sumAll ? infos.Where(i => i.Role == "measure" && i.NonZero > 0).ToList() : picked.Select(m => m.I).ToList();
            Labels(db, v, comp, infos, who != null && !rowPeople ? who : null, summed, src);
            return new Seen { I = infos, N = n, Who = who, People = people, RowPeople = rowPeople, Picked = picked, Summed = summed.ToArray() };
        }

        // ---------- 0. a big view: about SampleSize random rows of the company, the picker's columns only, into a temporary table ----------
        // (one SELECT ... INTO #table: the view and the database's own tables are only read; the table goes with the connection).
        // Sent WITHOUT parameters: a statement with parameters runs inside sp_executesql, and a #table made there is gone when it
        // ends - so the company code is written in, and only when it is a plain code (else no sample: the picks read every row).
        static readonly Regex CompCodeRx = new Regex(@"^[A-Za-z0-9_\-]{1,30}$");
        static string Sample(DashDb db, DashView v, string comp, long rows)
        {
            if (comp == null || !CompCodeRx.IsMatch(comp)) return DashSql.From(v);
            string t = "#dash_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            long every = (rows + SampleSize - 1) / SampleSize;                     // about one row in "every"
            var usable = v.Columns.Where(x => x.Usable).Select(c => DashSql.Q(c.Name)).ToList();
            if (usable.Count == 0) return DashSql.From(v);
            // the same rows every time (chosen by their content, not at random), so the picks stay the same until the data changes
            db.Rows("SELECT [COMP_CODE], " + string.Join(", ", usable) + " INTO " + t + " FROM " + DashSql.From(v) +
                    " WHERE [COMP_CODE] = N'" + comp + "' AND ABS(BINARY_CHECKSUM(" + string.Join(", ", usable) + ") % " +
                    every.ToString(CultureInfo.InvariantCulture) + ") = 0", null);
            return t;
        }

        /// <summary>Slow views (10-Dec-2026): a view of at most this many rows for the company is read ONCE into a temporary table, and
        /// every count reads that copy instead of the view. A view joined to a heavy view costs the same per read however few its rows
        /// (AV_SV_RPT_NEW_HIRES: 815 rows, 11-13 s a read through SV_GET_EMPE_APVR, about 6 reads -> past the 30 s limit; copied once:
        /// 13 s, then counts in milliseconds). Bigger views are read as before (the picks from a sample, see SampleAbove).
        /// 0 = never copy (the comparison with the view itself).</summary>
        public static long CopyUpTo = 15000;

        /// <summary>Copies the company's rows - the company column and the usable columns, the only ones a count may use - into a
        /// temporary table and sets v.Copy. Returns the rows copied, or -1 when the view is bigger than CopyUpTo (it is then read as
        /// before; the unused table goes with the connection) or cannot be copied. Sent without parameters, as Sample.</summary>
        public static long Copy(DashDb db, DashView v, string comp)
        {
            if (CopyUpTo <= 0 || comp == null || !CompCodeRx.IsMatch(comp)) return -1;
            if (!v.Columns.Any(x => x.Usable)) return -1;
            string t = "#dash_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            try
            {
                // the company's rows (TOP only tells a view that is too big); marked balances as they are, with the columns that find
                // each one's latest record (DashSql.From finds them on the copy, after a chart's own conditions)
                db.Rows("SELECT TOP (" + (CopyUpTo + 1).ToString(CultureInfo.InvariantCulture) + ") " +
                        (v.Balances != null ? "ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS " + DashSql.RowId + ", " : "") + DashSql.CopyCols(v) +
                        " INTO " + t + " FROM dbo." + DashSql.Q(v.Name) + " WHERE [COMP_CODE] = N'" + comp + "'", null);
            }
            // copying works out every column, which a count alone may not: SV_PAYR_PYMT_CPF_ER_MSO_SDF stops on another company's
            // 'FULL' that cannot become a number. Then the view is read as before (a time-out still stops the dashboard).
            catch (System.Data.SqlClient.SqlException e) when (e.Number != -2) { return -1; }
            long n = L(db.Rows("SELECT COUNT_BIG(*) FROM " + t, null)[0][0]);
            if (n > CopyUpTo) return -1;
            v.Copy = t;
            return n;
        }

        // ---------- 1. two reads: rows, blanks, ranges, years; then the different values of every column in one pass ----------
        static List<Info> Profile(DashDb db, DashView v, string comp, string src)
        {
            var infos = new List<Info>();
            var sel = new StringBuilder("SELECT COUNT_BIG(*)");
            var dist = new List<string>();
            foreach (var c in v.Columns.Where(x => x.Usable))
            {
                var info = new Info { C = c, Index = infos.Count };
                infos.Add(info);
                string q = DashSql.Q(c.Name);
                if (c.Kind == "text")
                {
                    string t = DashSql.T(c);
                    sel.Append(", COUNT_BIG(").Append(t).Append(")");
                    dist.Add("(" + info.Index + ", " + t + ")");
                }
                else if (c.Kind == "number")
                {
                    string f = DashSql.Num(c), f0 = DashSql.Num0(c);
                    sel.Append(", COUNT_BIG(").Append(q).Append("), COUNT_BIG(CASE WHEN ").Append(q).Append(" <> 0 THEN 1 END)")
                       .Append(", SUM(").Append(f0).Append("), SUM(").Append(f0).Append(" * ").Append(f0).Append("), MIN(").Append(f).Append("), MAX(").Append(f)
                       .Append("), COUNT_BIG(CASE WHEN ").Append(f).Append(" <> FLOOR(").Append(f).Append(") THEN 1 END)");
                    dist.Add("(" + info.Index + ", " + DashSql.T(c) + ")");
                }
                else
                {
                    string y = "CASE WHEN YEAR(" + q + ") BETWEEN 1950 AND 2090 THEN YEAR(" + q + ") END";
                    sel.Append(", COUNT_BIG(").Append(q).Append("), MIN(").Append(y).Append("), MAX(").Append(y)
                       .Append("), COUNT_BIG(CASE WHEN ").Append(q).Append(" IS NOT NULL AND YEAR(").Append(q).Append(") NOT BETWEEN 1950 AND 2090 THEN 1 END)");
                    dist.Add("(" + info.Index + ", " + DashSql.T(c) + ")");
                    dist.Add("(" + (100000 + info.Index) + ", CONVERT(nvarchar(4), " + y + ") COLLATE Latin1_General_BIN2)");
                }
            }
            sel.Append(" FROM ").Append(src).Append(" WHERE [COMP_CODE] = @c");
            var r = db.Rows(sel.ToString(), DashDb.P("@c", comp))[0];
            long n = L(r[0]);
            int k = 1;
            foreach (var i in infos)
            {
                i.N = n;
                i.NonBlank = L(r[k++]);
                if (i.C.Kind == "number")
                {
                    i.NonZero = L(r[k++]); i.Sum = D(r[k++]); i.SumSq = D(r[k++]);
                    i.Min = r[k] == null ? (double?)null : D(r[k]); k++;
                    i.Max = r[k] == null ? (double?)null : D(r[k]); k++;
                    i.NotWhole = L(r[k++]);
                }
                else if (i.C.Kind == "date")
                {
                    i.MinYear = r[k] == null ? (int?)null : Convert.ToInt32(r[k]); k++;
                    i.MaxYear = r[k] == null ? (int?)null : Convert.ToInt32(r[k]); k++;
                    i.OutOfRange = L(r[k++]);
                }
            }
            // the different values: one pass, every column unpivoted (60 separate DISTINCT counts took 12 s on a leave view)
            if (dist.Count > 0)
                foreach (var d in db.Rows("SELECT x.c, COUNT_BIG(DISTINCT x.v) FROM " + src + " CROSS APPLY (VALUES " + string.Join(", ", dist) +
                                          ") x(c, v) WHERE [COMP_CODE] = @c GROUP BY x.c", DashDb.P("@c", comp)))
                {
                    int c = Convert.ToInt32(d[0]);
                    if (c >= 100000) infos[c - 100000].YearsInRange = L(d[1]); else infos[c].Distinct = L(d[1]);
                }
            return infos;
        }

        // views carry columns the prototype's hand-made queries did not: who changed the row and when, line and serial numbers,
        // years and months written as numbers. They are not charted (a saved design may still use them).
        static readonly Regex AuditNameRx = new Regex(@"^(USER_LOG|TIME_LOG|CREA_?(BY|DATE|TIME|USER)|CREAT_?(BY|DATE)|CREATED?_?(BY|ON|DATE|USER)|MODIFIED?_?(BY|ON|DATE|USER)|MODIFIER_CODE|UPDATED?_?(BY|ON|DATE)(_ID)?|UPD_(BY|ON|DATE)|LAST_UPD\w*)$", RegexOptions.IgnoreCase);
        static readonly Regex AuditCapRx = new Regex(@"^\s*(created?|modified|updated?)\s*(by|on|date|time)\b", RegexOptions.IgnoreCase);
        static readonly Regex NumIdRx = new Regex(@"(^|_)(NO|ID|SN|SRL|SEQ|SEQ_NO|LINE)$", RegexOptions.IgnoreCase);
        static readonly Regex NumIdCapRx = new Regex(@"(^|\s)(no\.?|id|s/n|serial|sequence)$", RegexOptions.IgnoreCase);
        static readonly Regex MonthRx = new Regex(@"(^|[\s_])(mth|month)s?([\s_]|$)", RegexOptions.IgnoreCase);
        // a number is added up ("Total ...") when it reads like an amount; numbers with decimals are amounts unless they say otherwise
        static readonly Regex AddRx = new Regex(@"amount|amt|balance|\bbal\b|total|used|pending|entitle|hours|days|cost|claim|salary|\bpay\b|qty|quantity", RegexOptions.IgnoreCase);
        static readonly Regex NonAddRx = new Regex(@"rate|\bper\b|percent|\bpct\b|%|\bage\b|height|weight|service|\bsrvc\b", RegexOptions.IgnoreCase);

        // ---------- the roles (the prototype's classify, with the view rules above marked "server") ----------
        static void Classify(List<Info> infos, long n)
        {
            foreach (var i in infos)
            {
                var c = i.C;
                string words = c.Caption + " " + c.Name.Replace('_', ' ');
                bool whole = c.Kind == "number" && i.NotWhole == 0;
                i.IsMeasure = c.Kind == "number" && !NonAddRx.IsMatch(words) && (!c.IsInteger || AddRx.IsMatch(words));
                if (CompRx.IsMatch(i.Cap)) i.Role = "skip";
                else if (AuditNameRx.IsMatch(c.Name) || AuditCapRx.IsMatch(c.Caption)) { i.Role = "skip"; i.ServerRule = "who changed the row and when"; }
                else if (i.NonBlank == 0 || i.Distinct <= 1) i.Role = "fixed";
                else if (c.Kind == "date" && c.Personal) { i.Role = "skip"; i.ServerRule = "a personal date"; }
                else if (c.Kind == "date") i.Role = BirthRx.IsMatch(i.Cap) ? "date2" : "date";
                else if (c.Kind == "number")
                {
                    if (i.Distinct <= 2) i.Role = "cat";
                    else if (c.Personal) { i.Role = "skip"; i.ServerRule = "a personal number"; }
                    else if (NumIdRx.IsMatch(c.Name) || NumIdCapRx.IsMatch(c.Caption)) { i.Role = "skip"; i.ServerRule = "a line or serial number"; }
                    else if (whole && i.Min >= 1900 && i.Max <= 2100) { i.Role = "skip"; i.ServerRule = "a year written as a number"; }
                    else if (whole && i.Min >= 1 && i.Max <= 12 && MonthRx.IsMatch(words)) { i.Role = "skip"; i.ServerRule = "a month written as a number"; }
                    else i.Role = i.IsMeasure ? "measure" : "num";
                }
                else if (WhoCapRx.IsMatch(c.Caption) || WhoNameRx.IsMatch(c.Name)) i.Role = "who";
                else if (NameRx.IsMatch(i.Cap) && i.Distinct > 20) i.Role = "name";
                else if (i.Distinct > 60 && i.Distinct > 0.5 * n) i.Role = "text";
                else if (i.Distinct > MaxLabels) { i.Role = "text"; i.ServerRule = "too many values to chart"; }
            }
        }

        // ---------- 2. one read: columns that repeat another, codes with their description ----------
        static void Pairs(DashDb db, DashView v, string comp, List<Info> infos, string src)
        {
            var cats0 = infos.Where(i => i.Role == "cat").ToList();
            var dupAsk = new List<Tuple<Info, Info>>();
            var codeAsk = new List<Tuple<Info, Info>>();
            foreach (var a in cats0)
                foreach (var b in cats0)
                {
                    if (a == b) continue;
                    if (b.Index > a.Index && a.Distinct == b.Distinct && a.NonBlank == b.NonBlank) dupAsk.Add(Tuple.Create(a, b));
                    if (DescRx.IsMatch(b.Cap) && !DescRx.IsMatch(a.Cap) && b.Distinct <= a.Distinct + 1) codeAsk.Add(Tuple.Create(a, b));
                }
            var same = new HashSet<Tuple<Info, Info>>();
            var maps = new Dictionary<Tuple<Info, Info>, bool>();
            var fill = new Dictionary<Tuple<Info, Info>, bool>();
            if (dupAsk.Count + codeAsk.Count > 0)
            {
                var sel = new StringBuilder("SELECT COUNT_BIG(*)");
                Func<Info, string> e = i => "ISNULL(" + DashSql.T(i.C) + ", N'')";
                foreach (var p in dupAsk) sel.Append(", COUNT_BIG(CASE WHEN ").Append(e(p.Item1)).Append(" <> ").Append(e(p.Item2)).Append(" THEN 1 END)");
                foreach (var p in codeAsk)
                    sel.Append(", COUNT_BIG(DISTINCT ").Append(e(p.Item1)).Append("), COUNT_BIG(DISTINCT ").Append(e(p.Item1)).Append(" + N'").Append(Sep).Append("' + ").Append(e(p.Item2)).Append(")")
                       .Append(", COUNT_BIG(CASE WHEN ").Append(DashSql.T(p.Item2.C)).Append(" IS NULL AND ").Append(DashSql.T(p.Item1.C)).Append(" IS NOT NULL THEN 1 END)");
                sel.Append(" FROM ").Append(src).Append(" WHERE [COMP_CODE] = @c");
                var r = db.Rows(sel.ToString(), DashDb.P("@c", comp))[0];
                int k = 1;
                foreach (var p in dupAsk) if (L(r[k++]) == 0) same.Add(p);
                foreach (var p in codeAsk) { long one = L(r[k++]), two = L(r[k++]); maps[p] = one == two; fill[p] = L(r[k++]) > 0; }
            }
            // the prototype's two loops, in its order (a role changed on the way changes what the next pair sees)
            foreach (var a in infos.Where(i => i.Role == "cat").ToList())
                foreach (var b in infos.Where(i => i.Role == "cat").ToList())
                {
                    if (a == b || a.Role != "cat" || b.Role != "cat" || b.Index < a.Index) continue;
                    if (same.Contains(Tuple.Create(a, b))) b.Role = "dup";
                }
            foreach (var a in infos.Where(i => i.Role == "cat").ToList())
                foreach (var b in infos.Where(i => i.Role == "cat").ToList())
                {
                    if (a == b || a.Role != "cat" || b.Role != "cat") continue;
                    if (!DescRx.IsMatch(b.Cap) || DescRx.IsMatch(a.Cap)) continue;
                    bool ok;
                    var key = Tuple.Create(a, b);
                    // each code has one description (the read above) AND it is really that description's code (15-Dec-2026): the names
                    // match (DEPT_CODE / DEPT_DESC, ORG_UNIT / ORG_UNIT_DESC), or there are about as many codes as descriptions. Without
                    // the second test an employee's name passed as the "code" of their department (each person has one department), and
                    // a blank department showed the person's name ("PT001 Name").
                    if (maps.TryGetValue(key, out ok) && ok && (SameStem(a.Name, b.Name) || a.Distinct <= b.Distinct + 1 + b.Distinct / 10))
                    { a.Role = "code"; b.CodeOf = a; b.CodeFill = fill[key]; }
                }
        }
        static readonly Regex CodeEndRx = new Regex(@"_(CODE|CD|ID|NO)$", RegexOptions.IgnoreCase);
        static readonly Regex DescEndRx = new Regex(@"_(DESC|DESCRIPTION|DESCR|NAME)$", RegexOptions.IgnoreCase);
        /// <summary>DEPT_CODE and DEPT_DESC, ORG_UNIT and ORG_UNIT_DESC: the same name once the code / description ending is taken off.</summary>
        internal static bool SameStem(string code, string desc)
        {
            string a = CodeEndRx.Replace(code ?? "", ""), b = DescEndRx.Replace(desc ?? "", "");
            return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // ---------- the number columns worth adding up (one per word: "Balance" over "ETD Balance") ----------
        sealed class Measure { public Info I; public string W; public double S; }

        static List<Measure> PickMeasures(List<Info> infos, long n)
        {
            var keys = new List<string>();
            var byWord = new Dictionary<string, Measure>();
            foreach (var i in infos.Where(x => x.Role == "measure" && x.NonZero > 0))
            {
                string w = Words.FirstOrDefault(x => i.Caption.ToLowerInvariant().Contains(x)) ?? "";
                var m = new Measure { I = i, W = w, S = (w.Length > 0 ? 1 : 0) + (double)i.NonZero / n };
                string k = w.Length > 0 ? w : i.Name;
                Measure g;
                if (!byWord.TryGetValue(k, out g)) { keys.Add(k); byWord[k] = m; }
                else if (i.Caption.Length < g.I.Caption.Length) byWord[k] = m;
            }
            Func<Measure, int> pr = m => { int x = Array.IndexOf(Prio, m.W) + 1; return x == 0 ? 99 : x; };
            return keys.Select(k => byWord[k]).OrderByDescending(m => m.S).Take(3).OrderBy(pr).ToList();
        }

        // ---------- 3. one read: every label of the columns that can be charted, with counts and sums ----------
        static void Labels(DashDb db, DashView v, string comp, List<Info> infos, Info distinctWho, List<Info> measures, string src)
        {
            var cats = infos.Where(i => i.Role == "cat").ToList();
            if (cats.Count == 0) return;
            var inner = new StringBuilder("SELECT ");
            for (int j = 0; j < cats.Count; j++)
                inner.Append(j > 0 ? ", " : "").Append(DashSql.L(cats[j].C, cats[j].CodeOf == null ? null : cats[j].CodeOf.C)).Append(" AS l").Append(j);
            for (int j = 0; j < measures.Count; j++) inner.Append(", ").Append(DashSql.Num0(measures[j].C)).Append(" AS m").Append(j);
            inner.Append(" FROM ").Append(src).Append(" WHERE [COMP_CODE] = @c");
            var sql = new StringBuilder("SELECT x.c, x.k, COUNT_BIG(*)");
            for (int j = 0; j < measures.Count; j++) sql.Append(", SUM(t.m").Append(j).Append(")");
            sql.Append(" FROM (").Append(inner).Append(") t CROSS APPLY (VALUES ");
            for (int j = 0; j < cats.Count; j++) sql.Append(j > 0 ? ", " : "").Append("(").Append(j).Append(", t.l").Append(j).Append(")");
            sql.Append(") x(c, k) GROUP BY x.c, x.k");
            foreach (var r in db.Rows(sql.ToString(), DashDb.P("@c", comp)))
            {
                var g = new Grp { Key = (string)r[1], N = L(r[2]), S = new double[measures.Count] };
                int k = 3;
                for (int j = 0; j < measures.Count; j++) g.S[j] = D(r[k++]);
                cats[Convert.ToInt32(r[0])].Labels.Add(g);
            }
            foreach (var i in cats)
            {
                i.Groups = i.Labels.Count;
                var blank = i.Labels.FirstOrDefault(g => g.Key == DashSql.Blank);
                i.BlankRows = blank == null ? 0 : blank.N;
                var real = i.Labels.Where(g => g.Key != DashSql.Blank).Select(g => g.Key).ToList();
                i.Ordered = real.Count > 0 && real.All(x => OrderedRx.IsMatch(x));
                i.Numeric = real.Count > 0 && real.All(x => NumericRx.IsMatch(x));
            }
            // different people per label: only the treemap test (9 to 20 values) and the donut test (6 or fewer: do the groups
            // overlap?) use them, and counting them for every column was the slowest read of all (12 s on a payroll view) - so only
            // those columns, in one more read
            var tm = cats.Where(i => !i.Ordered && ((i.Groups >= 9 && i.Groups <= 20) || i.Groups <= 6)).ToList();
            if (distinctWho == null || tm.Count == 0) return;
            var inner2 = new StringBuilder("SELECT ").Append(DashSql.T(distinctWho.C)).Append(" AS w");
            for (int j = 0; j < tm.Count; j++) inner2.Append(", ").Append(DashSql.L(tm[j].C, tm[j].CodeOf == null ? null : tm[j].CodeOf.C)).Append(" AS l").Append(j);
            inner2.Append(" FROM ").Append(src).Append(" WHERE [COMP_CODE] = @c");
            var sql2 = new StringBuilder("SELECT x.c, x.k, COUNT_BIG(DISTINCT t.w) FROM (").Append(inner2).Append(") t CROSS APPLY (VALUES ");
            for (int j = 0; j < tm.Count; j++) sql2.Append(j > 0 ? ", " : "").Append("(").Append(j).Append(", t.l").Append(j).Append(")");
            sql2.Append(") x(c, k) GROUP BY x.c, x.k");
            foreach (var r in db.Rows(sql2.ToString(), DashDb.P("@c", comp)))
            {
                var g = tm[Convert.ToInt32(r[0])].Labels.FirstOrDefault(x => x.Key == (string)r[1]);
                if (g != null) g.D = L(r[2]);
            }
        }

        static double FitScore(Info i)
        {
            return (i.Groups <= 8 ? 3 : i.Groups <= 25 ? 2 : i.Groups <= 60 ? 1 : 0.3) - (double)i.BlankRows / i.N;
        }

        /// <summary>How much of a measure's spread the column's groups explain (eta squared), -1 when it cannot be told.</summary>
        static double Eta2(Info cat, Info m, Info[] measures)
        {
            int j = Array.IndexOf(measures, m);
            long n = m.N;
            if (j < 0 || n < 2 || cat.Labels.Count < 2) return -1;
            double mean = m.Sum / n, st = m.SumSq - m.Sum * m.Sum / n, sb = 0;
            foreach (var g in cat.Labels) { double d = g.S[j] / g.N - mean; sb += g.N * d * d; }
            return st > 1e-9 * Math.Max(1, Math.Abs(m.SumSq)) ? sb / st : -1;
        }

        /// <summary>How many of the column's groups have a total that is not 0 for this measure. A total split by a column needs 2 or
        /// more, or the chart is one bar (the server's own rule: the prototype could pick such a split; found in the 100-view sweep).</summary>
        static int NonZeroGroups(Info cat, Info m, Info[] measures)
        {
            int j = Array.IndexOf(measures, m);
            return j < 0 ? 0 : cat.Labels.Count(g => Math.Abs(g.S[j]) > 1e-9);
        }

        /// <summary>A column's labels sorted as a chart shows them (no top 8): ordered ones by their number, the rest biggest first.</summary>
        internal static List<Grp> Sorted(Info i, bool distinct)
        {
            var list = i.Labels.Select(g => new Grp { Key = g.Key, N = distinct ? g.D : g.N }).ToList();
            return i.Ordered ? list.OrderBy(g => g.Key, DashText.NaturalComparer).ToList()
                             : list.OrderByDescending(g => g.N).ThenBy(g => g.Key, DashText.PlainComparer).ToList();
        }

        static string Cap1(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        // ---------- the picks (the prototype's programPlan) ----------
        /// <param name="measures">The number columns the label read added up (Eta2 and NonZeroGroups look them up by position).</param>
        /// <param name="suggestFor">When given: fill <paramref name="more"/> with the "Add a chart" list for this card instead of picking.</param>
        static DashCard Plan(List<Info> I, long n, Info who, bool people, bool rowPeople, List<Measure> picked, Info[] measures, DashCard suggestFor, List<ChartSpec> more)
        {
            var card = new DashCard();
            foreach (var i in I.Where(x => x.CodeOf != null && x.Role == "cat")) card.Fills[i.Name] = i.CodeOf.Name;
            if (people && who != null) card.People = who.Name;
            var tiles = card.Boxes;
            var dates = I.Where(i => i.Role == "date").OrderByDescending(i => i.NonBlank).ToList();
            string spark = dates.Count > 0 && dates[0].YearsInRange >= 4 ? dates[0].Name : null;
            if (rowPeople) tiles.Add(new BoxSpec { Label = people ? "Employees" : "Records", Agg = "count", Spark = spark });
            else
            {
                tiles.Add(new BoxSpec { Label = "Records", Agg = "count", Spark = spark });
                if (who != null) tiles.Add(new BoxSpec { Label = people ? "Employees" : "Different " + who.Caption, Agg = "distinct", Col = who.Name });
            }
            foreach (var m in picked.Take(Math.Max(0, 4 - tiles.Count)).OrderBy(m => m.I.Index).ToList())
                tiles.Add(new BoxSpec { Label = "Total " + m.I.Caption, Agg = "sum", Col = m.I.Name });
            var cats = I.Where(i => i.Role == "cat").ToList();
            var nums = I.Where(i => i.Role == "num").ToList();
            foreach (var i in nums) if (tiles.Count < 4) tiles.Add(new BoxSpec { Label = "Average " + i.Caption, Agg = "avg", Col = i.Name });
            // personal columns (race, religion, marital status) are only shown on their own chart (DashColumn.Personal): no boxes,
            // no two-column charts, no totals split by them
            foreach (var i in cats.Where(c => c.Groups == 2 && !c.C.Personal))
                if (tiles.Count < 4)
                {
                    var top = Sorted(i, false)[0];
                    tiles.Add(new BoxSpec { Label = i.Caption + " is " + top.Key, Agg = "count", Where = new DashCond { Col = i.Name, Eq = top.Key }, Meter = true });
                }
            var multi = cats.Where(c => c.Groups > 2).OrderByDescending(FitScore).ToList();
            foreach (var i in multi.Where(c => !c.C.Personal)) if (tiles.Count < 4) tiles.Add(new BoxSpec { Label = "Largest " + i.Caption, Agg = "top", Col = i.Name });

            // charts: a column leads one chart at most
            string vAgg = rowPeople || who == null ? "count" : "distinct";
            string vWord = vAgg == "count" ? (rowPeople && people ? "employees" : "records") : (people ? "employees" : "different " + who.Caption);
            string rowWord = rowPeople && people ? "employees" : "records";
            var chosen = new List<ChartSpec>();
            var lead = new List<string>();
            Func<ChartSpec, bool> take = c =>
            {
                if (c == null) return false;
                if (lead.Contains(c.By) || chosen.Count >= 8) return false;
                lead.Add(c.By); chosen.Add(c); return true;
            };
            Func<Info, ChartSpec> catChart = i =>
            {
                int g = i.Groups;
                // counting different people, one person can be in several groups: then the slices would add up to more than the
                // whole, so bars, not a donut (the server's own rule: found in the 100-view sweep)
                bool overlap = vAgg == "distinct" && !i.Ordered && g <= 6 && i.Labels.Sum(x => x.D) > who.Distinct;
                return new ChartSpec
                {
                    Type = "cat", By = i.Name, Agg = vAgg, ValCol = vAgg == "distinct" ? who.Name : null, Unit = vWord,
                    Kind = i.Ordered ? "bars" : g <= 6 && !overlap ? "donut" : "across",
                    Title = Cap1(vWord) + " by " + i.Caption,
                    Why = g + " values" + (g > 8 ? " → top 8 + all others" : "") + (i.CodeFill ? " · the code is shown where the description is blank" : "")
                          + (overlap ? " · one " + (people ? "employee" : "of them") + " can be in more than one group, so bars, not a donut" : "")
                          + (i.C.Personal ? " · groups of fewer than 5 people are in All others; the whole company only" : "")
                };
            };
            Func<Info, List<string>, ChartSpec> measureChart = (m, exclude) =>
            {
                Info best = null; double be = 0;
                foreach (var c in I)
                    if (c.Role == "cat" && c.Groups >= 2 && c.Groups <= 60 && !exclude.Contains(c.Name) && !c.C.Personal && NonZeroGroups(c, m, measures) >= 2)
                    {
                        double e = Eta2(c, m, measures);
                        if (best == null || e > be) { best = c; be = e; }
                    }
                if (best == null || be <= 0) return null;
                return new ChartSpec
                {
                    Type = "cat", By = best.Name, Agg = "sum", ValCol = m.Name, Kind = "across", Grp = "measure",
                    Title = m.Caption + " by " + best.Caption,
                    Why = best.Caption + " splits " + m.Caption + " the most" + (exclude.Count > 0 ? " of the columns no other chart uses" : "") + " · " + best.Groups + " values" + (best.Groups > 8 ? " → top 8 + all others" : "")
                };
            };
            Func<Info, Info, string, ChartSpec> twoChart = (a, b, kind) => new ChartSpec
            {
                Type = "two", By = a.Name, Split = b.Name, Agg = vAgg, ValCol = vAgg == "distinct" ? who.Name : null, Unit = vWord, Kind = kind, Grp = kind, Score = 9,
                Title = Cap1(vWord) + " by " + a.Caption + " and " + b.Caption,
                Why = kind == "heatmap" ? a.Caption + " down, " + b.Caption + " across · darker = more" : "Each bar split by " + b.Caption
            };
            Func<Info, ChartSpec> dateChart = d =>
            {
                int span = d.MinYear.HasValue ? d.MaxYear.Value - d.MinYear.Value : 0;
                string per = span > 3 ? "year" : "month";
                return new ChartSpec
                {
                    Type = "date", By = d.Name, Per = per, Agg = vAgg, ValCol = vAgg == "distinct" ? who.Name : null, Unit = vWord, Kind = "line", Grp = "line", Score = 9,
                    Title = Cap1(vWord) + " per " + per + " (" + d.Caption + ")",
                    Why = (span + 1) + " years → one point per " + per + (d.OutOfRange > 0 ? " · " + d.OutOfRange + " dates outside 1950–2090 left out" : "")
                };
            };
            Func<Info, ChartSpec> numChart = i => new ChartSpec { Type = "num", By = i.Name, Kind = "spread", Grp = "spread", Score = 9, Unit = rowWord, Title = i.Caption + " spread", Why = "A number, grouped into equal ranges" };

            if (suggestFor != null)
            {
                // the "Add a chart" list (the prototype's addList): columns the card does not chart yet, in column order; stacked bars of
                // two columns; a total for every number column not added up yet
                var onCard = suggestFor.Charts.ToList();
                Func<string, bool> used = col => onCard.Any(c => string.Equals(c.By, col, StringComparison.OrdinalIgnoreCase));
                foreach (var i in I)
                {
                    if (i.Role == "cat" && i.Groups > 2 && !used(i.Name)) more.Add(catChart(i));
                    if (i.Role == "date" && !used(i.Name)) more.Add(dateChart(i));
                    if (i.Role == "num" && !used(i.Name)) more.Add(numChart(i));
                }
                var cats2 = I.Where(i => i.Role == "cat" && i.Groups >= 2 && !i.C.Personal).ToList();
                foreach (var sp in cats2.Where(c => c.Groups <= 6 && !c.Ordered && !c.Numeric))
                    foreach (var m in cats2)
                    {
                        if (m == sp || m.Groups > 30 || onCard.Any(x => x.Type == "two" && x.By == m.Name && x.Split == sp.Name)) continue;
                        more.Add(twoChart(m, sp, "stacked"));
                    }
                foreach (var i in I.Where(x => x.Role == "measure" && x.NonZero > 0))
                    if (!onCard.Any(c => c.Agg == "sum" && string.Equals(c.ValCol, i.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var mch = measureChart(i, new List<string>());
                        if (mch != null) more.Add(mch);
                    }
                if (more.Count > 14) more.RemoveRange(14, more.Count - 14);
                return null;
            }

            int mc = 0;
            foreach (var m in picked)
            {
                if (mc == 2) break;
                var ch = measureChart(m.I, lead.ToList());
                if (ch != null && take(ch)) mc++;
            }
            var cands = new List<ChartSpec>();
            foreach (var i in multi)
            {
                var c = catChart(i);
                if (TreemapFits(i, vAgg == "distinct")) { c.Kind = "treemap"; c.Why = i.Groups + " values → every one as a box, sized by its count"; }
                c.Grp = c.Kind; c.Score = FitScore(i);
                cands.Add(c);
            }
            var split = cats.Where(c => c.Groups >= 2 && c.Groups <= 6 && !c.Ordered && !c.Numeric && !c.C.Personal).OrderByDescending(FitScore).FirstOrDefault();
            Info[] pair = null;
            if (split != null)
            {
                var main = multi.Where(c => c != split && c.Groups <= 30 && !c.C.Personal).OrderByDescending(c => c.Ordered ? 1 : 0).ThenByDescending(FitScore).FirstOrDefault();
                if (main != null) { cands.Add(twoChart(main, split, "stacked")); pair = new[] { main, split }; }
            }
            if (picked.Count == 0)
            {
                var pool = multi.Where(c => c.Groups >= 3 && !c.C.Personal).ToList();
                Info[] hp = null;
                for (int x = 0; x < pool.Count && hp == null; x++)
                    for (int y = x + 1; y < pool.Count; y++)
                    {
                        if (pair != null && pair.Contains(pool[x]) && pair.Contains(pool[y])) continue;
                        hp = new[] { pool[x], pool[y] }; break;
                    }
                if (hp != null)
                {
                    var ab = hp[0].Groups >= hp[1].Groups ? hp : new[] { hp[1], hp[0] };
                    cands.Add(twoChart(ab[0], ab[1], "heatmap"));
                }
            }
            if (dates.Count > 0) cands.Add(dateChart(dates[0]));
            if (nums.Count > 0) cands.Add(numChart(nums[0]));

            // one of each kind first (so the dashboard mixes chart types), then the rest by how well they fit; at most 8
            foreach (var g in Order)
                foreach (var c in cands.Where(x => x.Grp == g).OrderByDescending(x => x.Score).ToList())
                    if (take(c)) break;
            foreach (var c in cands.Where(x => !chosen.Contains(x)).OrderByDescending(x => x.Score).ToList()) take(c);
            int tm = 0;
            foreach (var c in chosen)
                if (c.Kind == "treemap" && tm++ > 0) { c.Kind = "across"; c.Grp = "across"; c.Why = catChart(I.First(i => i.Name == c.By)).Why; }
            var charts = chosen.OrderBy(c => Array.IndexOf(Order, c.Grp)).ToList();
            for (int k = 0; k < charts.Count; k++) charts[k].Id = "p" + (k + 1);
            foreach (var row in Pack(charts)) card.Rows.Add(row);
            return card;
        }

        /// <summary>A treemap only when every box is big enough to read: 9 to 19 values, the smallest at least 2% of the total.</summary>
        static bool TreemapFits(Info i, bool distinct)
        {
            if (i.Ordered || i.Groups < 9 || i.Groups > 20) return false;
            var d = Sorted(i, distinct);
            if (d.Count > 19) return false;
            double tot = d.Sum(g => (double)g.N);
            return tot > 0 && d.Min(g => g.N) / tot >= 0.02;
        }

        /// <summary>The prototype's layout: narrow charts a third of the row (4 of 12), wide ones (lines, heatmaps) two thirds; a row
        /// that is not the last is filled to 12 by its last chart.</summary>
        internal static List<List<ChartSpec>> Pack(List<ChartSpec> list)
        {
            Func<ChartSpec, int> span = c => c.Wide ? 8 : 4;
            var rest = list.ToList();
            var rows = new List<List<ChartSpec>>();
            var used = new List<int>();
            while (rest.Count > 0)
            {
                var row = new List<ChartSpec>(); int u = 0;
                for (;;)
                {
                    int k = rest.FindIndex(c => u + span(c) <= 12);
                    if (k < 0) break;
                    row.Add(rest[k]); u += span(rest[k]); rest.RemoveAt(k);
                }
                // two narrow charts and only wide ones left: the second narrow one moves down, next to a wide one
                if (u == 8 && row.Count == 2 && rest.Count > 0)
                {
                    rest.Insert(0, row[1]); row.RemoveAt(1);
                    int k = rest.FindIndex(c => span(c) == 8);
                    row.Add(rest[k]); rest.RemoveAt(k); u = 12;
                }
                rows.Add(row); used.Add(u);
            }
            for (int r = 0; r < rows.Count; r++)
            {
                foreach (var c in rows[r]) c.Width = span(c);
                if (used[r] < 12 && r < rows.Count - 1) rows[r][rows[r].Count - 1].Width += 12 - used[r];
            }
            return rows;
        }

        internal static long L(object o) { return o == null ? 0 : Convert.ToInt64(o); }
        internal static double D(object o) { return o == null ? 0 : Convert.ToDouble(o); }
    }

    /// <summary>Text helpers shared by the picker and the counter: sorting labels and writing numbers as the prototype does.</summary>
    internal static class DashText
    {
        static readonly CompareInfo Cmp = CultureInfo.InvariantCulture.CompareInfo;
        public static readonly IComparer<string> PlainComparer = Comparer<string>.Create((a, b) => Cmp.Compare(a, b, CompareOptions.None));
        /// <summary>"2. 25-34" before "10. x": runs of digits compare as numbers.</summary>
        public static readonly IComparer<string> NaturalComparer = Comparer<string>.Create(Natural);
        static readonly Regex Runs = new Regex(@"[0-9]+|[^0-9]+");

        static int Natural(string a, string b)
        {
            var ma = Runs.Matches(a ?? ""); var mb = Runs.Matches(b ?? "");
            for (int i = 0; i < Math.Min(ma.Count, mb.Count); i++)
            {
                string x = ma[i].Value, y = mb[i].Value;
                int r;
                if (char.IsDigit(x[0]) && char.IsDigit(y[0]))
                {
                    string tx = x.TrimStart('0'), ty = y.TrimStart('0');
                    r = tx.Length != ty.Length ? tx.Length.CompareTo(ty.Length) : string.CompareOrdinal(tx, ty);
                }
                else r = Cmp.Compare(x, y, CompareOptions.None);
                if (r != 0) return r;
            }
            return ma.Count.CompareTo(mb.Count);
        }

        /// <summary>The label without its ordering number: "2. 25-34" -> "25-34".</summary>
        public static string Shown(string key, bool ordered) { return ordered ? Regex.Replace(key, @"^[0-9]+\.\s*", "") : key; }

        static readonly CultureInfo Sg = CultureInfo.InvariantCulture;
        /// <summary>1,234 or 1,234.5 (the prototype's fmt).</summary>
        public static string Fmt(double? v)
        {
            if (!v.HasValue || double.IsNaN(v.Value)) return "–";
            double x = Math.Abs(v.Value) < 0.05 ? 0 : v.Value;
            return Math.Abs(x - Math.Round(x)) < 1e-9 ? Math.Round(x).ToString("#,##0", Sg) : x.ToString("#,##0.#", Sg);
        }

        /// <summary>"12%", "<1%" (the prototype's pct).</summary>
        public static string Pct(double v, double t)
        {
            if (t == 0) return "";
            double p = v / t * 100;
            return p < 1 && v > 0 ? "<1%" : Math.Floor(p + 0.5).ToString("0", Sg) + "%";
        }
    }
}

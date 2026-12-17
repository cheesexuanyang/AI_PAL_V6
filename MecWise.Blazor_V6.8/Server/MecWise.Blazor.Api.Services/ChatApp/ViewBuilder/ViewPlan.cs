using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.ViewBuilder
{
    /// <summary>
    /// The AI's PLAN for a view: which tables, how they join, which columns, which filters.
    /// The AI never writes SQL. The program turns the plan into SQL (ViewSqlBuilder), checks it
    /// against the catalogue, and runs the preview with the company lock added.
    ///
    /// Plan JSON:
    /// { "name": "Leave balance by employee",
    ///   "description": "One row per employee: ...",   (optional: one plain line for the list of views, 4-Dec-2026)
    ///   "base": "SV_LEV_EMPE_PROFILE",
    ///   "joins": [ { "table": "BV_LEV_EMPE_ETLMT_APLN_SUM", "type": "LEFT", "from": "SV_LEV_EMPE_PROFILE", "on": [["EMPE_ID","EMPE_ID"]] } ],
    ///   "columns": [ { "table": "SV_LEV_EMPE_PROFILE", "column": "EMPE_ID", "caption": "Employee ID" }, ... ],
    ///   "filters": [ { "table": "SV_LEV_EMPE_PROFILE", "column": "EMPE_STS", "op": "=", "value": "A" } ],
    ///   "sensitiveReason": "" }
    /// </summary>
    public sealed class ViewPlan
    {
        public string Name = "";
        /// <summary>One plain line for the list of views: what one row is and what it shows. The agent writes it; the screen's
        /// Description field shows it until the user types their own (4-Dec-2026).</summary>
        public string Description = "";
        public string Base = "";
        public List<ViewJoin> Joins = new List<ViewJoin>();
        public List<ViewColumn> Columns = new List<ViewColumn>();
        public List<ViewFilter> Filters = new List<ViewFilter>();
        public string SensitiveReason = "";

        public IEnumerable<string> Tables()
        {
            yield return Base;
            foreach (var j in Joins) yield return j.Table;
        }

        public static ViewPlan Parse(string json, out string error)
        {
            error = null;
            JObject o;
            try { o = JObject.Parse(json ?? ""); }
            catch (Exception ex) { error = "The plan is not valid JSON: " + ex.Message; return null; }
            var p = new ViewPlan
            {
                Name = (o["name"] ?? "").ToString().Trim(),
                Base = (o["base"] ?? "").ToString().Trim(),
                SensitiveReason = (o["sensitiveReason"] ?? "").ToString().Trim()
            };
            string desc = System.Text.RegularExpressions.Regex.Replace((o["description"] ?? "").ToString(), @"\s+", " ").Trim();
            p.Description = desc.Length > 300 ? desc.Substring(0, 300) : desc;
            foreach (var j in o["joins"] as JArray ?? new JArray())
            {
                var vj = new ViewJoin
                {
                    Table = (j["table"] ?? "").ToString().Trim(),
                    From = (j["from"] ?? "").ToString().Trim(),
                    Type = (j["type"] ?? "LEFT").ToString().Trim().ToUpperInvariant()
                };
                foreach (var pair in j["on"] as JArray ?? new JArray())
                {
                    var arr = pair as JArray;
                    if (arr != null && arr.Count == 2)
                        vj.On.Add(new ViewJoinOn { FromColumn = arr[0].ToString().Trim(), ToColumn = arr[1].ToString().Trim() });
                    else if (pair is JObject po)
                        vj.On.Add(new ViewJoinOn { FromColumn = (po["from"] ?? "").ToString().Trim(), ToColumn = (po["to"] ?? "").ToString().Trim() });
                }
                p.Joins.Add(vj);
            }
            foreach (var c in o["columns"] as JArray ?? new JArray())
            {
                var co = c as JObject;
                // a calculated column (7-Dec-2026): "calc" names the kind; its inputs are TABLE.COLUMN references, not "table"/"column"
                var calc = ViewCalc.Parse(co);
                if (calc != null)
                {
                    p.Columns.Add(new ViewColumn
                    {
                        Table = "", Column = "", Calc = calc,
                        Caption = (c["caption"] ?? "").ToString().Trim(),
                        WantAlias = (c["alias"] ?? "").ToString().Trim(),
                        Box = IsYes(c["box"])
                    });
                    continue;
                }
                p.Columns.Add(new ViewColumn
                {
                    Table = (c["table"] ?? "").ToString().Trim(),
                    Column = (c["column"] ?? "").ToString().Trim(),
                    Caption = (c["caption"] ?? "").ToString().Trim(),
                    // totals (4-Dec-2026): a column with "agg" is a measure; every other column becomes a group
                    Agg = System.Text.RegularExpressions.Regex.Replace((c["agg"] ?? "").ToString().Trim().ToUpperInvariant().Replace('_', ' '), @"\s+", " "),
                    WantAlias = (c["alias"] ?? "").ToString().Trim(),
                    // a date column's YEAR or MONTH, e.g. to total per month (4-Dec-2026)
                    Part = (c["part"] ?? "").ToString().Trim().ToUpperInvariant(),
                    // a filter box in Adhoc Query for this column (8-Dec-2026)
                    Box = IsYes(c["box"])
                });
            }
            foreach (var f in o["filters"] as JArray ?? new JArray())
                p.Filters.Add(new ViewFilter
                {
                    Table = (f["table"] ?? "").ToString().Trim(),
                    Column = (f["column"] ?? "").ToString().Trim(),
                    Op = (f["op"] ?? "=").ToString().Trim().ToUpperInvariant(),
                    Value = (f["value"] ?? "").ToString()
                });
            return p;
        }

        /// <summary>The plan as one line of JSON with the known fields only: what the chat's draft card hands to the View Builder
        /// screen ("Open on the map", 4-Dec-2026). A join without "from" names the base table, as the builder reads it.</summary>
        public string ToJson()
        {
            var joins = new JArray();
            foreach (var j in Joins)
            {
                var on = new JArray();
                foreach (var p in j.On) on.Add(new JArray(p.FromColumn ?? "", p.ToColumn ?? ""));
                joins.Add(new JObject
                {
                    ["table"] = j.Table ?? "", ["type"] = j.Type == "INNER" ? "INNER" : "LEFT",
                    ["from"] = string.IsNullOrWhiteSpace(j.From) ? (Base ?? "") : j.From, ["on"] = on
                });
            }
            var cols = new JArray();
            foreach (var c in Columns)
            {
                var co = new JObject();
                if (c.Calc != null)
                {
                    c.Calc.WriteTo(co);
                    if (!string.IsNullOrEmpty(c.WantAlias)) co["alias"] = c.WantAlias;
                    if (!string.IsNullOrEmpty(c.Caption)) co["caption"] = c.Caption;
                    if (c.Box) co["box"] = true;
                    cols.Add(co);
                    continue;
                }
                if (!string.IsNullOrEmpty(c.Table)) co["table"] = c.Table;
                co["column"] = c.Column ?? "";
                if (!string.IsNullOrEmpty(c.Caption)) co["caption"] = c.Caption;
                if (!string.IsNullOrEmpty(c.Agg)) co["agg"] = c.Agg;
                if (!string.IsNullOrEmpty(c.WantAlias)) co["alias"] = c.WantAlias;
                if (!string.IsNullOrEmpty(c.Part)) co["part"] = c.Part;
                if (c.Box) co["box"] = true;
                cols.Add(co);
            }
            var filters = new JArray();
            foreach (var f in Filters)
                filters.Add(new JObject { ["table"] = f.Table ?? "", ["column"] = f.Column ?? "", ["op"] = f.Op ?? "=", ["value"] = f.Value ?? "" });
            var o = new JObject { ["name"] = Name ?? "" };
            if (!string.IsNullOrEmpty(Description)) o["description"] = Description;
            o["base"] = Base ?? ""; o["joins"] = joins; o["columns"] = cols; o["filters"] = filters;
            o["sensitiveReason"] = SensitiveReason ?? "";
            return o.ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>A JSON flag: true, "true", "Y", 1.</summary>
        internal static bool IsYes(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return false;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            string s = t.ToString().Trim();
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "Y", StringComparison.OrdinalIgnoreCase);
        }
    }

    public sealed class ViewJoin
    {
        public string Table, From, Type;
        public List<ViewJoinOn> On = new List<ViewJoinOn>();
    }

    public sealed class ViewJoinOn { public string FromColumn, ToColumn; }

    public sealed class ViewColumn
    {
        public string Table, Column, Caption;
        /// <summary>The output name the program gave it.</summary>
        public string Alias;
        /// <summary>"" for a plain column (a group when the view has totals), or COUNT, COUNT DISTINCT, SUM, AVG, MIN, MAX.</summary>
        public string Agg = "";
        /// <summary>The output name the plan asked for (checked; the program's default when unusable).</summary>
        public string WantAlias = "";
        /// <summary>"" or YEAR / MONTH: the column becomes YEAR(col) or MONTH(col) (a date column only).</summary>
        public string Part = "";
        /// <summary>The plain column expression (A.EMPE_ID): what a group column is grouped by.</summary>
        public string Expr;
        /// <summary>A calculated column (7-Dec-2026): the kind and its inputs; the program writes the SQL (ViewCalcSql). Null for a plain column.</summary>
        public ViewCalc Calc;
        /// <summary>A calculated column's result type (INT, DECIMAL, NVARCHAR), filled by the builder.</summary>
        public string CalcType;
        /// <summary>A calculated column in plain words ("completed years from Birth Date to today"), filled by the builder.</summary>
        public string Describe;
        /// <summary>A BAND's or a YEAR_MONTH's input (A.EMPE_AGE), filled by the builder: in a totals view it must not be a group of its own.</summary>
        public string CalcInput;
        public bool IsMeasure { get { return !string.IsNullOrEmpty(Agg); } }
        /// <summary>A filter box for this column in Adhoc Query (8-Dec-2026): the admin's tick on the Columns tab. The builder keeps
        /// it on plain columns and calculated columns that are not totals (a total cannot be filtered with a box).</summary>
        public bool Box;
    }

    public sealed class ViewFilter { public string Table, Column, Op, Value; }

    /// <summary>What the program made of a plan: the SQL, the output columns, and every problem found.</summary>
    public sealed class ViewSql
    {
        /// <summary>The SELECT of the view itself: no company filter (MecWise adds it when the view is read).</summary>
        public string Sql = "";
        /// <summary>The same SELECT with the company lock and TOP for the preview; @COMP_CODE and @P0.. are parameters.</summary>
        public string PreviewSql = "";
        public string CountSql = "";
        /// <summary>The first output column: the count of its distinct values tells whether the view is one row per it.</summary>
        public string FirstColumn = "";
        public Dictionary<string, object> Parameters = new Dictionary<string, object>();
        public List<ViewColumn> Columns = new List<ViewColumn>();
        public Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Things that stop the view (unknown table, missing column, a function...).</summary>
        public List<string> Errors = new List<string>();
        /// <summary>Things to tell the user (history table used, sensitive columns...).</summary>
        public List<string> Warnings = new List<string>();
        /// <summary>Sensitive columns in the plan, "TABLE.COLUMN (reason)".</summary>
        public List<string> SensitiveColumns = new List<string>();
        /// <summary>Sensitive columns the plan FILTERS on, "TABLE.COLUMN (reason)" (7-Dec-2026). Not shown, but which rows come back - and the
        /// count the AI sees - depend on their values, so the AI's drafts need the user's reason for them too (DraftView). The map's own
        /// rule (a reason when a sensitive column is ticked) is unchanged.</summary>
        public List<string> SensitiveFilters = new List<string>();
        /// <summary>The view totals its rows (GROUP BY): one row per combination of the group columns.</summary>
        public bool IsGrouped;
        /// <summary>The output names of the group columns (empty when not grouped).</summary>
        public List<string> GroupColumns = new List<string>();
        /// <summary>The preview's FROM ... WHERE (the company lock and the filters; @COMP_CODE and @P0.. are parameters): the program's
        /// own checks run on it (7-Dec-2026).</summary>
        public string FromWhere = "";
        /// <summary>The tables whose rows a total adds up (SUM, AVG, COUNT of a column, SUM_WHERE's "of") -> those totals' names. A row of
        /// one of them that meets several rows of a joined table is added once for each (7-Dec-2026, DraftView checks it). COUNT(*) and
        /// COUNT_WHERE count the joined rows themselves; COUNT DISTINCT, MIN and MAX do not change when a row repeats.</summary>
        public Dictionary<string, List<string>> SummedTables = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The GROUP BY expressions (the company column first when the program added it); empty when not grouped.</summary>
        public List<string> GroupExprs = new List<string>();
        /// <summary>Every join as the SQL has it (9-Dec-2026): its company match and its other pairs, with the ones the program added
        /// (DocKey) - the map's join box shows these, and puts the added ones into the design.</summary>
        public List<ViewJoinInfo> Joins = new List<ViewJoinInfo>();
        public bool Ok { get { return Errors.Count == 0; } }
    }

    /// <summary>One join as the SQL has it: Company = its company match (COMP_CODE = COMP_CODE, or REF_COMP_CODE = COMP_CODE for a link
    /// through another document's number; null when one side has no company column), Pairs = the other column pairs (from-table column,
    /// joined-table column), Added = the pairs the program added to the plan's (since 17-Dec-2026 only the company match of a link
    /// through another document's number, REF_COMP_CODE = COMP_CODE, when the plan left it out).</summary>
    public sealed class ViewJoinInfo
    {
        public string Table, From;
        public Tuple<string, string> Company;
        public List<Tuple<string, string>> Pairs = new List<Tuple<string, string>>();
        public List<Tuple<string, string>> Added = new List<Tuple<string, string>>();
    }

    /// <summary>
    /// MecWise's document number (9-Dec-2026, the user's report: a claim payment and its lines were joined on DEPT_CODE alone - 14,430
    /// rows for 222 lines). A MecWise document is one COMP_CODE + DOC_TYPE + DEPT_CODE + RUN_NO, and the company's own views join a
    /// header and its lines on all four (28 of 28 views over SV_CLM_PYMT and SV_CLM_PYMT_DETL). The rule, by column names only:
    ///   a join that matches any of DOC_TYPE, DEPT_CODE, RUN_NO - or of a prefixed set such as REF_DOC_TYPE, REF_DEPT_CODE, REF_RUN_NO
    ///   (a row pointing at another document) - matches all three, when both tables have all three of their set;
    ///   a prefixed set matches its own company column too (REF_COMP_CODE = COMP_CODE, as the company's views do) in place of
    ///   COMP_CODE = COMP_CODE;
    ///   a join that uses none of them is left alone (the job record joins the profile on EMPE_ID, though it has DOC_TYPE...);
    ///   a line number (LINE_NO, SRL_NO) is never added: two line tables do not always number their lines alike.
    /// CompletePlan puts the parts into a plan itself (AI Pal's drafts, typed SQL read back) and the map adds them when a part is
    /// matched; the builder uses a plan's pairs as given (17-Dec-2026: a part the user takes away in the map stays away).
    /// </summary>
    public static class DocKey
    {
        public static readonly string[] Parts = { "DOC_TYPE", "DEPT_CODE", "RUN_NO" };

        /// <summary>One document-number set a join uses: the column prefix on each side ("" or "REF_"...).</summary>
        public sealed class Set { public string FromPrefix, ToPrefix; }

        /// <summary>"REF_RUN_NO" -> prefix "REF_", part "RUN_NO"; "RUN_NO" -> "", "RUN_NO"; false for any other column.</summary>
        public static bool Split(string column, out string prefix, out string part)
        {
            prefix = ""; part = "";
            string c = (column ?? "").Trim().ToUpperInvariant();
            foreach (string p in Parts)
            {
                if (c == p) { part = p; return true; }
                if (c.Length > p.Length + 1 && c.EndsWith("_" + p, StringComparison.Ordinal)) { prefix = c.Substring(0, c.Length - p.Length); part = p; return true; }
            }
            return false;
        }

        /// <summary>The table has the whole set with this prefix.</summary>
        public static bool HasSet(Func<string, bool> has, string prefix)
        {
            return Parts.All(p => has(prefix + p));
        }

        /// <summary>The document-number sets a join's pairs touch (both tables must have the whole set on their side).</summary>
        public static List<Set> SetsOf(IEnumerable<Tuple<string, string>> pairs, Func<string, bool> fromHas, Func<string, bool> toHas)
        {
            var sets = new List<Set>();
            foreach (var pr in pairs)
            {
                string pf, af, pt, at;
                if (!Split(pr.Item1, out pf, out af) || !Split(pr.Item2, out pt, out at) || af != at) continue;
                if (!HasSet(fromHas, pf) || !HasSet(toHas, pt)) continue;
                if (!sets.Any(s => s.FromPrefix == pf && s.ToPrefix == pt)) sets.Add(new Set { FromPrefix = pf, ToPrefix = pt });
            }
            return sets;
        }

        /// <summary>The pairs with every document-number set they touch made whole: the missing parts after the given pairs, in
        /// DOC_TYPE, DEPT_CODE, RUN_NO order. added = the pairs that were missing.</summary>
        public static List<Tuple<string, string>> Complete(IList<Tuple<string, string>> pairs, Func<string, bool> fromHas, Func<string, bool> toHas,
                                                          out List<Tuple<string, string>> added)
        {
            var list = pairs.ToList();
            added = new List<Tuple<string, string>>();
            foreach (var s in SetsOf(pairs, fromHas, toHas))
                foreach (string p in Parts)
                {
                    string f = s.FromPrefix + p, t = s.ToPrefix + p;
                    if (list.Any(x => Same(x.Item1, f) && Same(x.Item2, t))) continue;
                    var add = Tuple.Create(f, t);
                    list.Add(add);
                    added.Add(add);
                }
            return list;
        }

        /// <summary>The company match of a join through a prefixed set (REF_COMP_CODE = COMP_CODE), or null - the usual
        /// COMP_CODE = COMP_CODE then.</summary>
        public static Tuple<string, string> CompanyOf(IEnumerable<Set> sets, Func<string, bool> fromHas, Func<string, bool> toHas)
        {
            foreach (var s in sets)
            {
                if (s.FromPrefix.Length == 0 && s.ToPrefix.Length == 0) continue;
                string f = s.FromPrefix + "COMP_CODE", t = s.ToPrefix + "COMP_CODE";
                if (fromHas(f) && toHas(t)) return Tuple.Create(f, t);
            }
            return null;
        }

        /// <summary>Puts the missing parts into the plan's joins themselves (AI Pal's drafts, typed SQL read back), so the map shows
        /// what the SQL does. Returns what was added, in words ("SV_CLM_PYMT_DETL: DOC_TYPE = DOC_TYPE"); unknown tables are skipped.</summary>
        public static List<string> CompletePlan(ViewPlan plan, ViewCatalog catalog)
        {
            var said = new List<string>();
            if (plan == null || catalog == null) return said;
            foreach (var j in plan.Joins)
            {
                string from = string.IsNullOrWhiteSpace(j.From) ? plan.Base : j.From;
                if (catalog.Get(from) == null || catalog.Get(j.Table) == null) continue;
                Func<string, bool> fromHas = c => catalog.Column(from, c) != null, toHas = c => catalog.Column(j.Table, c) != null;
                var given = j.On.Select(o => Tuple.Create((o.FromColumn ?? "").Trim(), (o.ToColumn ?? "").Trim())).ToList();
                List<Tuple<string, string>> added;
                var pairs = Complete(given, fromHas, toHas, out added);
                var company = CompanyOf(SetsOf(pairs, fromHas, toHas), fromHas, toHas);
                if (company != null && !pairs.Any(p => Same(p.Item1, company.Item1) && Same(p.Item2, company.Item2))) added.Insert(0, company);
                foreach (var a in added)
                {
                    j.On.Add(new ViewJoinOn { FromColumn = a.Item1, ToColumn = a.Item2 });
                    said.Add(j.Table + ": " + a.Item1 + " = " + a.Item2);
                }
            }
            return said;
        }

        public static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>A known join between two tables as one choice. Pairs = (column of a, column of b). DocNumber: the document number
        /// as ONE choice (the company's views use its parts together), with the company match of a link through another document's
        /// number first (REF_COMP_CODE = COMP_CODE).</summary>
        public sealed class Choice
        {
            public List<Tuple<string, string>> Pairs = new List<Tuple<string, string>>();
            public string Source, SampleView;
            public int Evidence;
            public bool DocNumber;
        }

        /// <summary>The known joins between a and b (strongest first, as the catalogue gives them) as choices: the hints that are
        /// parts of one document number become one choice, and a plain COMP_CODE pair is left out (the program adds it).</summary>
        public static List<Choice> Choices(string a, string b, IEnumerable<JoinHint> hints, Func<string, string, bool> has)
        {
            var list = new List<Choice>();
            var sets = new Dictionary<string, Choice>(StringComparer.OrdinalIgnoreCase);
            Func<string, bool> aHas = c => has(a, c), bHas = c => has(b, c);
            foreach (var h in hints)
            {
                bool aFirst = Same(h.ObjA, a);
                string ca = (aFirst ? h.ColA : h.ColB) ?? "", cb = (aFirst ? h.ColB : h.ColA) ?? "";
                if (Same(ca, "COMP_CODE") && Same(cb, "COMP_CODE")) continue;
                string pa = "", pb = "", xa, xb;
                bool doc = Split(ca, out pa, out xa) && Split(cb, out pb, out xb) && xa == xb && HasSet(aHas, pa) && HasSet(bHas, pb);
                if (!doc && ca.EndsWith("COMP_CODE", StringComparison.OrdinalIgnoreCase) && cb.EndsWith("COMP_CODE", StringComparison.OrdinalIgnoreCase))
                {
                    // REF_COMP_CODE = COMP_CODE: the company part of a link through another document's number
                    pa = ca.Substring(0, ca.Length - 9).ToUpperInvariant(); pb = cb.Substring(0, cb.Length - 9).ToUpperInvariant();
                    doc = (pa.Length > 0 || pb.Length > 0) && HasSet(aHas, pa) && HasSet(bHas, pb);
                }
                if (!doc)
                {
                    list.Add(new Choice { Pairs = { Tuple.Create(ca, cb) }, Source = h.Source, SampleView = h.SampleView, Evidence = h.Evidence });
                    continue;
                }
                Choice c;
                if (!sets.TryGetValue(pa + "|" + pb, out c))
                {
                    c = new Choice { DocNumber = true, Source = h.Source, SampleView = h.SampleView, Evidence = h.Evidence };
                    if ((pa.Length > 0 || pb.Length > 0) && aHas(pa + "COMP_CODE") && bHas(pb + "COMP_CODE")) c.Pairs.Add(Tuple.Create(pa + "COMP_CODE", pb + "COMP_CODE"));
                    foreach (string p in Parts) c.Pairs.Add(Tuple.Create(pa + p, pb + p));
                    sets[pa + "|" + pb] = c;
                    list.Add(c);
                }
                else
                {
                    if (Rank(h.Source) > Rank(c.Source)) c.Source = h.Source;
                    if (h.Evidence > c.Evidence) { c.Evidence = h.Evidence; c.SampleView = h.SampleView ?? c.SampleView; }
                }
            }
            return list;
        }

        /// <summary>A choice in words for the agent: "A.EMPE_ID = B.EMPE_ID", or for a document number
        /// "A.DOC_TYPE + DEPT_CODE + RUN_NO = B.DOC_TYPE + DEPT_CODE + RUN_NO (the document number, matched together)".</summary>
        public static string Words(Choice c, string a, string b)
        {
            if (!c.DocNumber) return a + "." + c.Pairs[0].Item1 + " = " + b + "." + c.Pairs[0].Item2;
            return a + "." + string.Join(" + ", c.Pairs.Select(p => p.Item1)) + " = " + b + "." + string.Join(" + ", c.Pairs.Select(p => p.Item2)) +
                   " (the document number: always matched together)";
        }

        static int Rank(string s) { return s == "FK" ? 3 : s == "VIEW" ? 2 : 1; }
    }

    /// <summary>Turns a plan into SQL and checks it against the catalogue. Tables and views only, never functions,
    /// every name must be on a card, every column on its object, the company lock added by the program.</summary>
    public static class ViewSqlBuilder
    {
        /// <summary>The start of the error for a filter on a sensitive column without the user's reason (FromSql words it for Edit SQL).</summary>
        public const string SensitiveFilterNeedsReason = "Filters on sensitive columns need the user's reason before they go in (\"sensitiveReason\"): ";
        static readonly Regex Ident = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
        static readonly HashSet<string> Ops = new HashSet<string> { "=", "<>", "!=", ">", "<", ">=", "<=", "LIKE", "NOT LIKE", "IS NULL", "IS NOT NULL",
                                                                    "IN", "NOT IN", "CURRENT PERIOD", "THIS YEAR", "LAST N DAYS", "NEXT N DAYS" };
        public const int MaxTables = 8, MaxColumns = 60, MaxFilters = 10;

        public static ViewSql Build(ViewPlan plan, ViewCatalog catalog)
        {
            var r = new ViewSql();
            if (plan == null) { r.Errors.Add("No plan."); return r; }
            if (string.IsNullOrWhiteSpace(plan.Base)) { r.Errors.Add("The plan has no base table (\"base\")."); return r; }

            // 1. every table or view must be on a card; functions never are
            var tables = new List<string>();
            foreach (string t in plan.Tables())
            {
                if (!Ident.IsMatch(t ?? "")) { r.Errors.Add("\"" + t + "\" is not a plain table or view name."); continue; }
                if (tables.Contains(t, StringComparer.OrdinalIgnoreCase)) { r.Errors.Add("\"" + t + "\" is used twice; join each table once."); continue; }
                var card = catalog.Get(t);
                if (card == null) { r.Errors.Add("\"" + t + "\" is not in the catalogue (only tables and views listed there can be used; functions cannot)."); continue; }
                if (card.IsHistory) r.Warnings.Add(card.Name + " looks like an audit, archive or temporary copy; make sure the user wants that one.");
                tables.Add(card.Name);
            }
            if (tables.Count > MaxTables) r.Errors.Add("Too many tables (" + tables.Count + "); a view may join up to " + MaxTables + ".");
            if (!r.Ok) return r;

            // aliases A, B, C ... in plan order
            for (int i = 0; i < tables.Count; i++) r.Aliases[tables[i]] = ((char)('A' + i)).ToString();
            Func<string, string> aliasOf = t => { string a; return t != null && r.Aliases.TryGetValue(t, out a) ? a : null; };
            Func<string, string> canon = t => tables.FirstOrDefault(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)) ?? t;

            // 2. joins: FROM base; each join hangs off an earlier table on real columns; COMP_CODE matched when both sides have it
            var placed = new List<string> { tables[0] };
            var written = new List<JoinSql>();
            foreach (var j in plan.Joins)
            {
                string table = canon(j.Table);
                string from = string.IsNullOrWhiteSpace(j.From) ? tables[0] : canon(j.From);
                if (!placed.Contains(from, StringComparer.OrdinalIgnoreCase))
                {
                    r.Errors.Add("Join of " + table + ": \"from\" must be the base table or a table joined before it (got \"" + j.From + "\").");
                    continue;
                }
                string type = j.Type == "INNER" ? "INNER" : "LEFT";
                bool compPaired = false;
                var given = new List<Tuple<string, string>>();      // the plan's pairs, checked against the catalogue
                foreach (var on in j.On)
                {
                    var cf = catalog.Column(from, on.FromColumn);
                    var ct = catalog.Column(table, on.ToColumn);
                    if (cf == null) r.Errors.Add("Join of " + table + ": " + from + " has no column \"" + on.FromColumn + "\".");
                    if (ct == null) r.Errors.Add("Join of " + table + ": " + table + " has no column \"" + on.ToColumn + "\".");
                    if (cf == null || ct == null) continue;
                    if (cf.Name.Equals("COMP_CODE", StringComparison.OrdinalIgnoreCase) && ct.Name.Equals("COMP_CODE", StringComparison.OrdinalIgnoreCase)) compPaired = true;
                    if (!given.Any(g => string.Equals(g.Item1, cf.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(g.Item2, ct.Name, StringComparison.OrdinalIgnoreCase)))
                        given.Add(Tuple.Create(cf.Name, ct.Name));
                }
                if (given.Count == 0 || (given.Count == 1 && compPaired))
                {
                    r.Errors.Add("Join of " + table + ": it needs at least one matching column pair besides COMP_CODE (\"on\": [[\"EMPE_ID\",\"EMPE_ID\"]]).");
                    continue;
                }
                // MecWise's document number (9-Dec-2026, DocKey): its parts go into the plan itself - AI Pal's drafts and typed SQL
                // through DocKey.CompletePlan, the map when a part is matched - so the pairs are used as given: a part the user takes
                // away stays away (17-Dec-2026, the user's pick). A link through another document's number (REF_...) matches that
                // document's company column instead of COMP_CODE = COMP_CODE
                string jFrom = from, jTo = table;
                Func<string, bool> fromHas = c => catalog.Column(jFrom, c) != null, toHas = c => catalog.Column(jTo, c) != null;
                var added = new List<Tuple<string, string>>();
                var pairs = given.ToList();
                var sets = DocKey.SetsOf(pairs, fromHas, toHas);
                var refCompany = DocKey.CompanyOf(sets, fromHas, toHas);
                Tuple<string, string> company = null;
                if (refCompany != null)
                {
                    company = refCompany;
                    if (!pairs.Any(p => DocKey.Same(p.Item1, refCompany.Item1) && DocKey.Same(p.Item2, refCompany.Item2))) { pairs.Insert(0, refCompany); added.Insert(0, refCompany); }
                    if (!sets.Any(s => s.FromPrefix.Length == 0 && s.ToPrefix.Length == 0)) compPaired = true;     // the document's own company column is the match
                }
                var conds = pairs.Select(p => aliasOf(from) + "." + p.Item1 + " = " + aliasOf(table) + "." + p.Item2).ToList();
                if (!compPaired && fromHas("COMP_CODE") && toHas("COMP_CODE"))
                    conds.Insert(0, aliasOf(from) + ".COMP_CODE = " + aliasOf(table) + ".COMP_CODE");
                if (company == null && fromHas("COMP_CODE") && toHas("COMP_CODE")) company = Tuple.Create("COMP_CODE", "COMP_CODE");
                r.Joins.Add(new ViewJoinInfo
                {
                    Table = table, From = from, Company = company, Added = added,
                    Pairs = pairs.Where(p => company == null || !(DocKey.Same(p.Item1, company.Item1) && DocKey.Same(p.Item2, company.Item2))).ToList()
                });
                written.Add(new JoinSql { Table = table, From = from, Type = type, Alias = aliasOf(table), On = string.Join(" AND ", conds) });
                placed.Add(table);
            }
            foreach (string t in tables)
                if (!placed.Contains(t, StringComparer.OrdinalIgnoreCase))
                    r.Errors.Add(t + " is listed but never joined.");
            if (!r.Ok) return r;
            string fromClause = FromJoins(tables[0], written);

            // 3. columns: each on its object; sensitive ones listed; output names unique
            if (plan.Columns.Count == 0) r.Errors.Add("The plan has no columns.");
            if (plan.Columns.Count > MaxColumns) r.Errors.Add("Too many columns (" + plan.Columns.Count + "); up to " + MaxColumns + ".");
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var selects = new List<string>();
            // values become parameters @P0, @P1... - shared by the calculated columns and the filters
            int pi = 0;
            Func<object, string> param = val => { string pn = "@P" + pi++; r.Parameters[pn] = val; return pn; };
            var calcScope = new CalcScope { Catalog = catalog, Result = r, Tables = tables, AliasOf = aliasOf, Param = param };
            foreach (var c in plan.Columns)
            {
                // a calculated column (7-Dec-2026): the program writes its SQL from the menu (ViewCalcSql); the plan only names columns
                if (c.Calc != null)
                {
                    string want = (c.WantAlias ?? "").Trim();
                    if (!Ident.IsMatch(want) || want.Length > 60) { r.Errors.Add("Calculated column " + (want.Length > 0 ? want : c.Calc.Kind) + ": give it an \"alias\" (letters, digits and _, up to 60), e.g. \"alias\":\"SERVICE_YEARS\"."); continue; }
                    if (used.Contains(want)) { r.Errors.Add("Calculated column " + want + ": that name is already a column of the view; pick another alias."); continue; }
                    if (Twice(seen, "CALC|" + c.Calc.Key(), "The calculation " + want, c, r)) continue;
                    string cexpr, ctype, cwords;
                    bool cmeasure;
                    calcScope.Summed = new List<string>();
                    calcScope.LastInput = null;
                    if (!ViewCalcSql.Build(c, calcScope, out cexpr, out ctype, out cwords, out cmeasure)) continue;
                    string calias = want.ToUpperInvariant();
                    used.Add(calias);
                    foreach (string t in calcScope.Summed) Summed(r, t, calias);
                    var cc = new ViewColumn
                    {
                        Table = "", Column = "", Calc = c.Calc, Alias = calias, Expr = cexpr, CalcType = ctype, Describe = cwords,
                        Caption = string.IsNullOrWhiteSpace(c.Caption) ? calias : c.Caption,
                        Agg = !cmeasure ? "" : c.Calc.Kind == "COUNT_WHERE" ? "COUNT" : "SUM",
                        Box = c.Box && !cmeasure,         // a filter box in Adhoc Query (8-Dec-2026); never on a total
                        CalcInput = calcScope.LastInput
                    };
                    r.Columns.Add(cc);
                    selects.Add(cexpr + " AS " + calias);
                    // later calculated columns may use it: a band or flag of a row value, a sum of totals (7-Dec-2026)
                    calcScope.Earlier[calias] = cc;
                    continue;
                }

                string agg = c.Agg ?? "";
                if (agg == "DISTINCT COUNT") agg = "COUNT DISTINCT";
                if (agg.Length > 0 && !Aggs.Contains(agg)) { r.Errors.Add("Column " + c.Column + ": agg \"" + c.Agg + "\" is not allowed (use COUNT, COUNT DISTINCT, SUM, AVG, MIN or MAX)."); continue; }

                // COUNT(*): the number of rows in each group
                if (c.Column == "*")
                {
                    if (agg != "COUNT") { r.Errors.Add("\"*\" is only allowed with agg COUNT (the number of rows)."); continue; }
                    if (Twice(seen, "COUNT|*", "The count of rows (COUNT(*))", c, r)) continue;
                    string ra = UniqueAlias(c.WantAlias, "ROW_CNT", used);
                    r.Columns.Add(new ViewColumn { Table = tables[0], Column = "*", Caption = string.IsNullOrWhiteSpace(c.Caption) ? "Number of rows" : c.Caption, Alias = ra, Agg = agg });
                    selects.Add("COUNT(*) AS " + ra);
                    continue;
                }

                string table = canon(c.Table);
                if (aliasOf(table) == null) { r.Errors.Add("Column " + c.Column + ": \"" + c.Table + "\" is not one of the plan's tables."); continue; }
                var card = catalog.Column(table, c.Column);
                if (card == null) { r.Errors.Add(table + " has no column \"" + c.Column + "\"."); continue; }
                string expr = aliasOf(table) + "." + card.Name;
                string partUp = (c.Part ?? "").ToUpperInvariant();
                string what = agg.Length > 0 ? agg + " of " + table + "." + card.Name
                            : partUp.Length > 0 ? "The " + partUp.ToLowerInvariant() + " of " + table + "." + card.Name
                            : table + "." + card.Name;
                if (Twice(seen, agg + "|" + table + "|" + card.Name + "|" + partUp, what, c, r)) continue;

                if ((agg == "SUM" || agg == "AVG") && !IsNumber(card.DataType)) { r.Errors.Add(agg + " of " + card.Name + ": it needs a number column (" + card.Name + " is " + card.DataType + ")."); continue; }
                if ((agg == "MIN" || agg == "MAX") && !(IsNumber(card.DataType) || IsDate(card.DataType) || IsText(card.DataType))) { r.Errors.Add(agg + " of " + card.Name + ": its type " + card.DataType + " cannot be compared."); continue; }

                // a count shows no values, so it is not sensitive; a plain column, a sum, an average, a smallest or largest value is
                if (card.IsSensitive && agg != "COUNT" && agg != "COUNT DISTINCT")
                    r.SensitiveColumns.Add(table + "." + card.Name + " (" + (card.SensitiveReason ?? "sensitive") + ")");

                string alias;
                string sel;
                string part = c.Part ?? "";
                if (part.Length > 0)
                {
                    // YEAR(col) / MONTH(col): "per month" totals and lists without computing anything else
                    if (part != "YEAR" && part != "MONTH") { r.Errors.Add("Column " + card.Name + ": part \"" + c.Part + "\" is not allowed (use YEAR or MONTH)."); continue; }
                    if (!IsDate(card.DataType)) { r.Errors.Add("Column " + card.Name + ": part " + part + " needs a DATE column (" + card.Name + " is " + card.DataType + ")."); continue; }
                    if (agg.Length > 0) { r.Errors.Add("Column " + card.Name + ": use part (YEAR / MONTH) on a group column, not together with agg."); continue; }
                    expr = part + "(" + expr + ")";
                    alias = UniqueAlias(c.WantAlias, card.Name + (part == "YEAR" ? "_YR" : "_MTH"), used);
                    sel = expr + " AS " + alias;
                }
                else if (agg.Length == 0)
                {
                    alias = card.Name;
                    if (used.Contains(alias)) alias = card.Name + "_" + aliasOf(table);
                    used.Add(alias);
                    sel = expr + (alias == card.Name ? "" : " AS " + alias);
                }
                else
                {
                    string prefix = agg == "COUNT" || agg == "COUNT DISTINCT" ? "CNT_" : agg + "_";
                    alias = UniqueAlias(c.WantAlias, prefix + card.Name, used);
                    sel = (agg == "COUNT DISTINCT" ? "COUNT(DISTINCT " + expr + ")" : agg + "(" + expr + ")") + " AS " + alias;
                }
                var outCol = new ViewColumn
                {
                    Table = table, Column = card.Name, Caption = string.IsNullOrWhiteSpace(c.Caption) ? card.Caption : c.Caption,
                    Alias = alias, Agg = agg, Expr = expr, Part = part,
                    Box = c.Box && agg.Length == 0      // a filter box in Adhoc Query (8-Dec-2026); never on a total
                };
                r.Columns.Add(outCol);
                // a COUNT DISTINCT, a smallest or largest value come out the same however often a row repeats; these do not
                if (agg == "SUM" || agg == "AVG" || agg == "COUNT") Summed(r, table, alias);
                selects.Add(sel);
            }
            if (r.SensitiveColumns.Count > 0 && string.IsNullOrWhiteSpace(plan.SensitiveReason))
                r.Errors.Add("Sensitive columns need the user's reason before they go in (\"sensitiveReason\"): " + string.Join(", ", r.SensitiveColumns) + ".");
            if (!r.Ok) return r;
            // the code-description lookups of calculated columns (LEFT JOIN dbo.SV_MF_DEFA K1 ...): one row per code, so no row is added
            if (calcScope.ExtraJoins.Count > 0) fromClause += "\n" + string.Join("\n", calcScope.ExtraJoins);

            // 4. filters: whitelisted operators, values as parameters
            var wheres = new List<string>();
            if (plan.Filters.Count > MaxFilters) r.Errors.Add("Too many filters (" + plan.Filters.Count + "); up to " + MaxFilters + ".");
            foreach (var f in plan.Filters)
            {
                string table = canon(f.Table);
                if (aliasOf(table) == null) { r.Errors.Add("Filter on " + f.Column + ": \"" + f.Table + "\" is not one of the plan's tables."); continue; }
                var card = catalog.Column(table, f.Column);
                if (card == null) { r.Errors.Add("Filter: " + table + " has no column \"" + f.Column + "\"."); continue; }
                if (card.IsSensitive)
                {
                    string sf = table + "." + card.Name + " (" + (card.SensitiveReason ?? "sensitive") + ")";
                    if (!r.SensitiveFilters.Contains(sf, StringComparer.OrdinalIgnoreCase)) r.SensitiveFilters.Add(sf);
                }
                string op = (f.Op ?? "=").Trim().ToUpperInvariant();
                if (op == "!=") op = "<>";
                if (!Ops.Contains(op)) { r.Errors.Add("Filter on " + card.Name + ": operator \"" + f.Op + "\" is not allowed (use = <> > < >= <= LIKE, IN, NOT IN, IS NULL, IS NOT NULL, CURRENT PERIOD, THIS YEAR, LAST N DAYS, NEXT N DAYS)."); continue; }
                string lhs = aliasOf(table) + "." + card.Name;
                if (op == "IS NULL" || op == "IS NOT NULL") { wheres.Add(lhs + " " + op); continue; }
                // LIKE reads a date as text ('Jan  1 2022 12:00AM'), so a pattern such as '2022%' matches nothing (16-Dec-2026)
                if ((op == "LIKE" || op == "NOT LIKE") && IsDate(card.DataType))
                {
                    r.Errors.Add("Filter " + op + " on " + card.Name + ": it is a date, and LIKE reads a date as text ('Jan  1 2022 12:00AM'), so the pattern matches nothing. " +
                                 "Filter the date with >= and < (a year: >= '2022-01-01' and < '2023-01-01'), or LAST N DAYS / NEXT N DAYS / THIS YEAR.");
                    continue;
                }
                // date rules the view works out itself, so "current year" never needs a fixed value. Each checks the column's
                // type: YEAR() of a number column silently reads it as days since 1900 (YEAR(2026) = 1905) and returns nothing.
                if (op == "CURRENT PERIOD")
                {
                    // today falls between this date column and the one named in value (same table): GETDATE() BETWEEN A.POST_YR_FR AND A.POST_YR_TO
                    var to = catalog.Column(table, f.Value);
                    if (to == null) { r.Errors.Add("Filter CURRENT PERIOD on " + card.Name + ": \"value\" must name the period's end-date column on " + table + " (got \"" + f.Value + "\")."); continue; }
                    if (!IsDate(card.DataType) || !IsDate(to.DataType)) { r.Errors.Add("Filter CURRENT PERIOD needs two DATE columns; " + card.Name + " is " + card.DataType + " and " + to.Name + " is " + to.DataType + "."); continue; }
                    wheres.Add("GETDATE() BETWEEN " + lhs + " AND " + aliasOf(table) + "." + to.Name);
                    continue;
                }
                if (op == "THIS YEAR")
                {
                    if (IsDate(card.DataType)) wheres.Add("YEAR(" + lhs + ") = YEAR(GETDATE())");
                    else if (IsNumber(card.DataType)) wheres.Add(lhs + " = YEAR(GETDATE())");                                          // a year kept as a number: PAY_YR, YEAR
                    else if (IsText(card.DataType)) wheres.Add(lhs + " = CAST(YEAR(GETDATE()) AS NVARCHAR(4))");                       // a year kept as text: '2026'
                    else { r.Errors.Add("Filter THIS YEAR on " + card.Name + ": its type " + card.DataType + " is not a date, a number or text."); continue; }
                    continue;
                }
                if (op == "LAST N DAYS" || op == "NEXT N DAYS")
                {
                    int days;
                    if (!IsDate(card.DataType)) { r.Errors.Add("Filter " + op + " on " + card.Name + ": it needs a DATE column (" + card.Name + " is " + card.DataType + ")."); continue; }
                    if (!int.TryParse((f.Value ?? "").Trim(), out days) || days < 1 || days > 3660) { r.Errors.Add("Filter " + op + " on " + card.Name + ": \"value\" must be a number of days (1-3660)."); continue; }
                    if (op == "LAST N DAYS")
                        wheres.Add(lhs + " >= DATEADD(DAY, -" + days + ", CAST(GETDATE() AS DATE))");
                    else    // from today up to N days ahead: passes expiring, confirmations due, birthdays coming...
                        wheres.Add(lhs + " >= CAST(GETDATE() AS DATE) AND " + lhs + " < DATEADD(DAY, " + (days + 1) + ", CAST(GETDATE() AS DATE))");
                    continue;
                }
                if (op == "IN" || op == "NOT IN")
                {
                    // several codes at once: "spouse and children" = REL_CODE IN ('WIFE', 'HUS', 'SON', 'DAU'); each value is a parameter
                    var vals = (f.Value ?? "").Split(',').Select(x => x.Trim().Trim('\'', '"')).Where(x => x.Length > 0).Distinct().ToList();
                    if (vals.Count == 0 || vals.Count > 50) { r.Errors.Add("Filter " + op + " on " + card.Name + ": \"value\" must be 1 to 50 values separated by commas, e.g. \"WIFE, HUS, SON, DAU\"."); continue; }
                    var names = new List<string>();
                    foreach (string val in vals) { string p = "@P" + pi++; r.Parameters[p] = val; names.Add(p); }
                    wheres.Add(lhs + " " + op + " (" + string.Join(", ", names) + ")");
                    continue;
                }
                string pn = "@P" + pi++;
                r.Parameters[pn] = f.Value ?? "";
                wheres.Add(lhs + " " + op + " " + pn);
            }
            // a filter on a sensitive column needs the reason too, on every path (15-Dec-2026): AI Pal's drafts were already held to it
            // (DraftView), but a rule added on the map's Filters tab or typed in Edit SQL went through without one. Which rows come back
            // depends on the column's values (e.g. "salary over 10,000"), so it shows something about every person in the view.
            if (r.SensitiveFilters.Count > 0 && string.IsNullOrWhiteSpace(plan.SensitiveReason))
                r.Errors.Add(SensitiveFilterNeedsReason + string.Join(", ", r.SensitiveFilters) + ".");
            if (!r.Ok) return r;

            // 5. the company lock: the base table's COMP_CODE, else the first table that has one
            string compAlias = null;
            foreach (string t in tables)
                if (catalog.Column(t, "COMP_CODE") != null) { compAlias = aliasOf(t); break; }
            if (compAlias == null)
                r.Warnings.Add("None of these tables has COMP_CODE: the view cannot be locked to a company (setup tables only?).");

            // the view keeps the company column (first), so MecWise can lock every read of it to the reader's company
            bool compAdded = false;
            if (compAlias != null && !used.Contains("COMP_CODE"))
            {
                selects.Insert(0, compAlias + ".COMP_CODE");
                compAdded = true;
            }

            // totals: every plain column (and the company column) is a group; the measures are worked out per group
            r.IsGrouped = r.Columns.Any(c => c.IsMeasure);
            string groupBy = "";
            if (r.IsGrouped)
            {
                // a raw value beside its own band or month (16-Dec-2026: EMPE_AGE beside AGE_BAND gave 649 rows, one per age, not ~70 per
                // band): every single value becomes a group of its own, so the totals are per value and the band does nothing
                foreach (var bc in r.Columns.Where(c => c.Calc != null && !c.IsMeasure && !string.IsNullOrEmpty(c.CalcInput)))
                {
                    var raw = r.Columns.FirstOrDefault(c => !c.IsMeasure && !ReferenceEquals(c, bc) && string.IsNullOrEmpty(c.Part)
                                                         && string.Equals(c.Expr, bc.CalcInput, StringComparison.OrdinalIgnoreCase));
                    if (raw == null) continue;
                    string per = bc.Calc.Kind == "BAND" ? "band" : "month";
                    r.Errors.Add(raw.Alias + " is grouped beside " + bc.Alias + ", the " + per + " made from it: every single " + raw.Alias +
                                 " value becomes its own group, so the totals come out per value, not per " + per + ". In a totals view by " + per +
                                 ", leave " + raw.Alias + " out.");
                }
                if (!r.Ok) return r;
                var groups = new List<string>();
                if (compAdded) groups.Add(compAlias + ".COMP_CODE");
                foreach (var c in r.Columns.Where(c => !c.IsMeasure))
                {
                    if (!groups.Contains(c.Expr, StringComparer.OrdinalIgnoreCase)) groups.Add(c.Expr);
                    r.GroupColumns.Add(c.Alias);
                }
                if (groups.Count > 0) groupBy = "\nGROUP BY " + string.Join(", ", groups);
                r.GroupExprs = groups;
            }

            string select = "SELECT " + string.Join(",\n       ", selects) + "\n" + fromClause;
            string viewWhere = wheres.Count > 0 ? "\nWHERE " + string.Join("\n  AND ", wheres) : "";
            r.Sql = select + viewWhere + groupBy;

            var pv = new List<string>();
            if (compAlias != null) pv.Add(compAlias + ".COMP_CODE = @COMP_CODE");
            pv.AddRange(wheres);
            string previewWhere = pv.Count > 0 ? "\nWHERE " + string.Join("\n  AND ", pv) : "";
            // OPTION (RECOMPILE): the company comes in as a parameter, and some of the big query views pick a terrible plan for
            // a parameter they have not seen (a TOP 20 on QV_CLM_TRNS_CLM_TYPE_BAL ran for minutes; with the value known it is instant)
            r.PreviewSql = "SELECT TOP 20 " + string.Join(",\n       ", selects) + "\n" + fromClause + previewWhere + groupBy + "\nOPTION (RECOMPILE)";
            r.FromWhere = fromClause + previewWhere;

            // the count, and how many distinct values the first plain column has: the grain check ("796 rows for 133 employees").
            // Not COMP_CODE (4-Dec-2026): a plan that lists the company column first got "1 distinct COMP_CODE", which checks
            // nothing - the first column after it is the one that says what a row is (usually EMPE_ID).
            // a stored column says what a row is better than a calculated one (7-Dec-2026): prefer it
            var firstCol = r.Columns.FirstOrDefault(c => !c.IsMeasure && c.Calc == null && !string.Equals(c.Column, "COMP_CODE", StringComparison.OrdinalIgnoreCase))
                           ?? r.Columns.FirstOrDefault(c => !c.IsMeasure && !string.Equals(c.Column, "COMP_CODE", StringComparison.OrdinalIgnoreCase))
                           ?? r.Columns.FirstOrDefault(c => !c.IsMeasure) ?? r.Columns[0];
            r.FirstColumn = firstCol.Column == "*" || firstCol.Calc != null ? firstCol.Alias : firstCol.Column;
            if (r.IsGrouped)
                r.CountSql = "SELECT COUNT(*), COUNT(DISTINCT x." + firstCol.Alias + ") FROM (SELECT " + string.Join(", ", selects) + " " + fromClause.Replace("\n", " ") +
                             previewWhere.Replace("\n", " ") + groupBy.Replace("\n", " ") + ") x\nOPTION (RECOMPILE)";
            else
                r.CountSql = "SELECT COUNT(*), COUNT(DISTINCT " + firstCol.Expr + ") " + fromClause + previewWhere + "\nOPTION (RECOMPILE)";
            return r;
        }

        static readonly HashSet<string> Aggs = new HashSet<string> { "COUNT", "COUNT DISTINCT", "SUM", "AVG", "MIN", "MAX" };

        /// <summary>One join as the SQL writes it: Type LEFT or INNER, On = its conditions.</summary>
        sealed class JoinSql { public string Table, From, Type, Alias, On; }

        /// <summary>FROM and the joins (17-Dec-2026): each join keeps its own LEFT or INNER, as the map shows it on its line. Written
        /// in a row, an INNER JOIN hanging off a LEFT-joined table also drops the rows that LEFT JOIN keeps (FROM A LEFT JOIN B ..
        /// INNER JOIN C ON B.X = C.X: every A without a B goes). So that table goes in brackets with the tables it INNER-joins, and
        /// theirs in turn - FROM A LEFT JOIN (B INNER JOIN C ON ..) ON A.. = B.. - the way SQL Server Management Studio nests them:
        /// B's rows need a C, A's rows stay. Every other join is written in a row, in the plan's order, as before.</summary>
        static string FromJoins(string baseTable, List<JoinSql> joins)
        {
            var sb = new StringBuilder();
            sb.Append("FROM dbo.").Append(baseTable).Append(" A");
            var done = new HashSet<JoinSql>();
            foreach (var j in joins)
            {
                if (!done.Add(j)) continue;
                var inner = j.Type == "LEFT" ? InnerOf(j.Table, joins) : new List<JoinSql>();
                if (inner.Count == 0)
                {
                    sb.Append("\n").Append(j.Type).Append(" JOIN dbo.").Append(j.Table).Append(" ").Append(j.Alias).Append(" ON ").Append(j.On);
                    continue;
                }
                sb.Append("\nLEFT JOIN (dbo.").Append(j.Table).Append(" ").Append(j.Alias);
                foreach (var m in inner)
                {
                    done.Add(m);
                    sb.Append("\n    INNER JOIN dbo.").Append(m.Table).Append(" ").Append(m.Alias).Append(" ON ").Append(m.On);
                }
                sb.Append(")\n    ON ").Append(j.On);
            }
            return sb.ToString();
        }

        /// <summary>The joins hanging off this table by INNER JOIN, and off those by INNER JOIN in turn, in the plan's order (a join's
        /// "from" always comes before it). A LEFT JOIN among them starts a row of its own after the brackets: the tables inside the
        /// brackets can be named after them.</summary>
        static List<JoinSql> InnerOf(string table, List<JoinSql> joins)
        {
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { table };
            var list = new List<JoinSql>();
            foreach (var j in joins)
                if (j.Type == "INNER" && tables.Contains(j.From)) { list.Add(j); tables.Add(j.Table); }
            return list;
        }

        static void Summed(ViewSql r, string table, string total)
        {
            List<string> list;
            if (!r.SummedTables.TryGetValue(table, out list)) r.SummedTables[table] = list = new List<string>();
            if (!list.Contains(total, StringComparer.OrdinalIgnoreCase)) list.Add(total);
        }

        /// <summary>The same column - or the same total of a column - in the view twice (7-Dec-2026). A second copy gives the same values
        /// under another name: in the drafts it only ever stood in for something the program cannot make (a code again as its
        /// description, "approved" and "pending" as two names for one SUM, eleven pay buckets of one amount). Refused, not renamed.</summary>
        static bool Twice(Dictionary<string, string> seen, string key, string what, ViewColumn c, ViewSql r)
        {
            string name = !string.IsNullOrWhiteSpace(c.WantAlias) ? c.WantAlias.Trim() : (c.Caption ?? "").Trim();
            if (!seen.TryGetValue(key, out string first)) { seen[key] = name; return false; }
            string names = first.Length > 0 && name.Length > 0 && !string.Equals(first, name, StringComparison.OrdinalIgnoreCase)
                ? " (as \"" + first + "\" and \"" + name + "\")" : "";
            r.Errors.Add(what + " is in the view twice" + names + ": a second copy gives the same values under another name. Keep it once.");
            return true;
        }

        /// <summary>The plan's output name when it is a plain, unused identifier; else the default, made unique.</summary>
        static string UniqueAlias(string want, string dflt, HashSet<string> used)
        {
            string a = !string.IsNullOrWhiteSpace(want) && Ident.IsMatch(want) && want.Length <= 60 ? want.ToUpperInvariant() : dflt;
            string b = a;
            for (int i = 2; used.Contains(b); i++) b = a + "_" + i;
            used.Add(b);
            return b;
        }

        internal static bool IsDate(string t) { t = (t ?? "").ToUpperInvariant(); return t == "DATE" || t == "DATETIME" || t == "DATETIME2" || t == "SMALLDATETIME" || t == "DATETIMEOFFSET"; }
        internal static bool IsNumber(string t) { t = (t ?? "").ToUpperInvariant(); return t == "INT" || t == "BIGINT" || t == "SMALLINT" || t == "TINYINT" || t == "NUMERIC" || t == "DECIMAL" || t == "FLOAT" || t == "REAL" || t == "MONEY"; }
        internal static bool IsText(string t) { t = (t ?? "").ToUpperInvariant(); return t == "NVARCHAR" || t == "VARCHAR" || t == "NCHAR" || t == "CHAR"; }

        /// <summary>The SQL with the preview's parameter values written in, for people to read (the preview itself runs with parameters).</summary>
        public static string Readable(ViewSql v)
        {
            string s = v.Sql;
            foreach (var p in v.Parameters)
                s = Regex.Replace(s, Regex.Escape(p.Key) + @"\b", "N'" + (p.Value ?? "").ToString().Replace("'", "''") + "'");
            return s;
        }
    }

    /// <summary>
    /// Hand-written SQL back into a plan: the SQL tab's "Edit SQL" -> "Check and use" (4-Dec-2026). It reads the kind of SELECT
    /// the builder writes: plain columns, YEAR / MONTH of a date, COUNT(*) / COUNT(DISTINCT ..) / SUM / AVG / MIN / MAX, one
    /// table in FROM, LEFT or INNER joins on matching columns (a table in brackets with the tables it joins too, as the builder
    /// writes an INNER JOIN that hangs off a LEFT-joined table, 17-Dec-2026), WHERE rules joined by AND (the builder's operators and date
    /// rules), GROUP BY of the columns that are not totals. Anything else is refused with what it found and why, so whatever
    /// is accepted can be shown on the map. The SQL that is kept is never the user's text: the builder writes it again from
    /// the plan with all its checks (catalogue only, sensitive columns, values as parameters, the company column).
    /// </summary>
    public static class ViewSqlReader
    {
        public const int MaxLength = 20000;

        sealed class ReadError : Exception { public ReadError(string m) : base(m) { } }
        sealed class Tok { public char K; public string T; public int Pos; }        // K: i = name or keyword, s = text, n = number, p = sign, e = end
        sealed class Ref { public string Qual, Name; }                              // A.EMPE_ID: Qual "A", Name "EMPE_ID"
        sealed class Item { public string Kind, Agg, Part, Alias; public Ref Col; }  // Kind: col / part / agg / star

        public static ViewPlan Read(string sql, ViewCatalog catalog, out string error)
        {
            List<string> readAsInner;
            return Read(sql, catalog, out error, out readAsInner);
        }

        /// <summary>readAsInner (17-Dec-2026): the tables whose LEFT JOIN works as an INNER JOIN in this SQL - an INNER JOIN is written
        /// in a row after it - and so is INNER in the plan.</summary>
        public static ViewPlan Read(string sql, ViewCatalog catalog, out string error, out List<string> readAsInner)
        {
            error = null;
            readAsInner = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(sql)) throw new ReadError("There is no SQL to read.");
                if (sql.Length > MaxLength) throw new ReadError("The SQL is too long (over " + MaxLength + " characters).");
                var reader = new Reader(Lex(sql), catalog);
                var plan = reader.Query();
                readAsInner = reader.ReadAsInner;
                return plan;
            }
            catch (ReadError e) { error = e.Message; return null; }
        }

        static List<Tok> Lex(string s)
        {
            var list = new List<Tok>();
            int i = 0, n = s.Length;
            while (i < n)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '-' && i + 1 < n && s[i + 1] == '-') { while (i < n && s[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < n && s[i + 1] == '*')
                {
                    int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (e < 0) throw new ReadError("A comment that starts with /* is never closed.");
                    i = e + 2; continue;
                }
                int start = i;
                if ((c == 'N' || c == 'n') && i + 1 < n && s[i + 1] == '\'') { i++; c = '\''; }
                if (c == '\'')
                {
                    var sb = new StringBuilder();
                    i++;
                    while (true)
                    {
                        if (i >= n) throw new ReadError("A text value that starts with ' is never closed.");
                        if (s[i] == '\'') { if (i + 1 < n && s[i + 1] == '\'') { sb.Append('\''); i += 2; continue; } i++; break; }
                        sb.Append(s[i]); i++;
                    }
                    list.Add(new Tok { K = 's', T = sb.ToString(), Pos = start });
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    while (i < n && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    list.Add(new Tok { K = 'i', T = s.Substring(start, i - start), Pos = start });
                    continue;
                }
                if (c == '[')
                {
                    int e = s.IndexOf(']', i + 1);
                    if (e < 0) throw new ReadError("A name in [brackets] is never closed.");
                    list.Add(new Tok { K = 'i', T = s.Substring(i + 1, e - i - 1).Trim(), Pos = start });   // the builder lets plain names only through
                    i = e + 1; continue;
                }
                if (char.IsDigit(c))
                {
                    while (i < n && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                    list.Add(new Tok { K = 'n', T = s.Substring(start, i - start), Pos = start });
                    continue;
                }
                if (i + 1 < n)
                {
                    string two = s.Substring(i, 2);
                    if (two == "<>" || two == "!=" || two == ">=" || two == "<=") { list.Add(new Tok { K = 'p', T = two == "!=" ? "<>" : two, Pos = start }); i += 2; continue; }
                }
                if ("(),.*=<>;-".IndexOf(c) >= 0) { list.Add(new Tok { K = 'p', T = c.ToString(), Pos = start }); i++; continue; }
                if (c == '@') throw new ReadError("\"@...\" (a variable) cannot be used: write the value itself, e.g. N'AL'.");
                if (c == '"') throw new ReadError("Names in \"double quotes\" cannot be used: write the plain name, e.g. A.EMPE_ID.");
                throw new ReadError("The character \"" + c + "\" cannot be read here.");
            }
            list.Add(new Tok { K = 'e', T = "", Pos = n });
            return list;
        }

        sealed class Reader
        {
            static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "SELECT", "FROM", "WHERE", "GROUP", "ORDER", "BY", "JOIN", "LEFT", "RIGHT", "FULL", "INNER", "OUTER", "CROSS", "ON", "AND", "OR",
                "NOT", "AS", "UNION", "EXCEPT", "INTERSECT", "HAVING", "INTO", "TOP", "DISTINCT", "IS", "NULL", "IN", "LIKE", "BETWEEN", "WITH", "OPTION", "APPLY"
            };
            static readonly HashSet<string> Aggs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "COUNT", "SUM", "AVG", "MIN", "MAX" };

            readonly List<Tok> t; int p; readonly ViewCatalog cat;
            readonly List<string> tables = new List<string>();                                                  // FROM / JOIN order = the builder's A, B, C
            readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // alias or table name -> table

            public Reader(List<Tok> tokens, ViewCatalog catalog) { t = tokens; cat = catalog; }

            Tok Cur { get { return t[Math.Min(p, t.Count - 1)]; } }
            Tok At(int k) { return t[Math.Min(p + k, t.Count - 1)]; }
            bool Kw(string w, int k = 0) { var x = At(k); return x.K == 'i' && string.Equals(x.T, w, StringComparison.OrdinalIgnoreCase); }
            bool Sym(string s, int k = 0) { var x = At(k); return x.K == 'p' && x.T == s; }
            string Near() { var x = Cur; return x.K == 'e' ? "at the end" : "near \"" + (x.K == 's' ? "'" + x.T + "'" : x.T) + "\""; }
            void NeedKw(string w, string why) { if (!Kw(w)) throw new ReadError(why + " (" + Near() + ")"); p++; }
            void NeedSym(string s) { if (!Sym(s)) throw new ReadError("Expected \"" + s + "\" " + Near() + "."); p++; }
            string Name(string what)
            {
                var x = Cur;
                if (x.K != 'i' || Reserved.Contains(x.T)) throw new ReadError("Expected " + what + " " + Near() + ".");
                p++; return x.T;
            }

            public ViewPlan Query()
            {
                if (Kw("WITH")) throw new ReadError("WITH (a named query inside the query) cannot be used: the map reads one plain SELECT.");
                NeedKw("SELECT", "The SQL must start with SELECT");
                if (Kw("DISTINCT")) throw new ReadError("SELECT DISTINCT cannot be used: for one row per value, give the other columns a total (Count, Sum...) in the Columns tab.");
                if (Kw("TOP")) throw new ReadError("TOP cannot be used in a view: how many rows to show is chosen where the view is read (Adhoc Query).");
                var items = new List<Item>();
                while (true)
                {
                    items.Add(SelectItem());
                    if (Sym(",")) { p++; continue; }
                    break;
                }
                if (Kw("INTO")) throw new ReadError("SELECT ... INTO cannot be used: a view only reads.");
                NeedKw("FROM", "Expected FROM after the columns");
                From();
                var filters = new List<ViewFilter>();
                if (Kw("WHERE")) { p++; Where(filters); }
                List<Item> groups = null;
                if (Kw("GROUP")) { p++; NeedKw("BY", "Expected GROUP BY"); groups = new List<Item>(); while (true) { groups.Add(GroupItem()); if (Sym(",")) { p++; continue; } break; } }
                if (Kw("HAVING")) throw new ReadError("HAVING (a rule on a total) cannot be used: the map's rules are on the rows.");
                if (Kw("ORDER")) throw new ReadError("ORDER BY cannot be in a view: Adhoc Query sorts the rows where they are read.");
                if (Kw("UNION") || Kw("EXCEPT") || Kw("INTERSECT")) throw new ReadError(Cur.T.ToUpperInvariant() + " cannot be used: one SELECT only.");
                if (Kw("OPTION")) throw new ReadError("OPTION (...) cannot be used in a view.");
                if (Sym(";")) p++;
                if (Cur.K != 'e') throw new ReadError("Only one SELECT can be read; there is more " + Near() + ".");

                var plan = new ViewPlan { Base = tables[0] };
                plan.Joins.AddRange(InPlanOrder());
                foreach (var it in items)
                {
                    var c = ToColumn(it);
                    if (c != null) plan.Columns.Add(c);
                }
                if (plan.Columns.Count == 0) throw new ReadError("The SELECT has no columns besides COMP_CODE.");
                plan.Filters.AddRange(filters);
                if (groups != null)
                {
                    if (!plan.Columns.Any(c => c.IsMeasure)) throw new ReadError("GROUP BY without a total (COUNT, SUM...) cannot be used: give a column a total in the Columns tab.");
                    // the builder groups by every column that is not a total: the user's GROUP BY must say the same
                    var want = new HashSet<string>(plan.Columns.Where(c => !c.IsMeasure).Select(c => (c.Part ?? "") + "|" + c.Table + "." + c.Column), StringComparer.OrdinalIgnoreCase);
                    var got = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var g in groups)
                    {
                        string tb = Resolve(g.Col);
                        if (string.Equals(g.Col.Name, "COMP_CODE", StringComparison.OrdinalIgnoreCase) && g.Part == null) continue;
                        got.Add((g.Part ?? "") + "|" + tb + "." + g.Col.Name);
                    }
                    if (!want.SetEquals(got)) throw new ReadError("GROUP BY has to list exactly the columns that are not totals (the map groups by all of them).");
                }
                return plan;
            }

            // ---- SELECT list
            Item SelectItem()
            {
                if (Sym("*")) throw new ReadError("SELECT * cannot be used: a view names its columns. Tick the ones you want on the map.");
                if (Cur.K == 's' || Cur.K == 'n') throw new ReadError("A fixed value cannot be a column (" + Near() + ").");
                if (Cur.K == 'i' && Sym("=", 1)) throw new ReadError("\"name = column\" cannot be used: write the column, then AS name.");
                var it = new Item();
                if (Cur.K == 'i' && Sym("(", 1))
                {
                    string fn = Cur.T.ToUpperInvariant();
                    if (Aggs.Contains(fn))
                    {
                        p += 2;
                        it.Kind = "agg"; it.Agg = fn;
                        if (fn == "COUNT" && Sym("*")) { p++; it.Kind = "star"; }
                        else
                        {
                            if (Kw("DISTINCT")) { if (fn != "COUNT") throw new ReadError(fn + "(DISTINCT ...) cannot be used; COUNT(DISTINCT ...) can."); p++; it.Agg = "COUNT DISTINCT"; }
                            it.Col = ColRef();
                        }
                        NeedSym(")");
                    }
                    else if (fn == "YEAR" || fn == "MONTH")
                    {
                        p += 2; it.Kind = "part"; it.Part = fn; it.Col = ColRef(); NeedSym(")");
                    }
                    else throw new ReadError(fn + "(...) cannot be used: a view column is a column, the YEAR or MONTH of a date, or a total (COUNT, SUM, AVG, MIN, MAX).");
                }
                else if (Kw("CASE")) throw new ReadError("CASE cannot be used: a view column is a column, the YEAR or MONTH of a date, or a total.");
                else { it.Kind = "col"; it.Col = ColRef(); }
                if (Sym("(")) throw new ReadError("Something cannot be read " + Near() + ".");
                if (Kw("AS")) { p++; it.Alias = Name("a column name after AS"); }
                else if (Cur.K == 'i' && !Reserved.Contains(Cur.T)) { it.Alias = Cur.T; p++; }
                return it;
            }

            Ref ColRef()
            {
                if (Sym("(") && Kw("SELECT", 1)) throw new ReadError("A query inside the query cannot be used: join the table instead.");
                string a = Name("a column");
                if (Sym(".") && Sym("*", 1)) throw new ReadError(a + ".* cannot be used: tick the columns you want on the map.");
                if (!Sym(".")) return new Ref { Name = a };
                p++;
                string b = Name("a column after \"" + a + ".\"");
                if (!Sym(".")) return new Ref { Qual = a, Name = b };
                p++;
                string c = Name("a column after \"" + a + "." + b + ".\"");
                if (!string.Equals(a, "dbo", StringComparison.OrdinalIgnoreCase)) throw new ReadError("\"" + a + "." + b + "." + c + "\" cannot be read: write A." + c + ".");
                return new Ref { Qual = b, Name = c };
            }

            Item GroupItem()
            {
                var it = new Item();
                if (Cur.K == 'i' && (Kw("YEAR") || Kw("MONTH")) && Sym("(", 1)) { it.Part = Cur.T.ToUpperInvariant(); p += 2; it.Col = ColRef(); NeedSym(")"); }
                else it.Col = ColRef();
                return it;
            }

            // ---- FROM and the joins
            readonly List<ViewJoin> joins = new List<ViewJoin>();
            /// <summary>The LEFT joins read as INNER (17-Dec-2026): an INNER JOIN written in a row after them drops their empty rows.</summary>
            public readonly List<string> ReadAsInner = new List<string>();

            void From()
            {
                Joins(new List<string> { AddTable() });
            }

            // The joins of one level: the FROM itself, or one pair of brackets - the builder writes A LEFT JOIN (B INNER JOIN C ON ..)
            // ON A.. = B.. when an INNER JOIN hangs off a LEFT-joined table (17-Dec-2026). level = the tables of this level so far,
            // its first table first; an ON matches tables of its own level only, as in SQL Server.
            void Joins(List<string> level)
            {
                while (true)
                {
                    string type;
                    if (Kw("LEFT")) { p++; if (Kw("OUTER")) p++; NeedKw("JOIN", "Expected JOIN"); type = "LEFT"; }
                    else if (Kw("INNER")) { p++; NeedKw("JOIN", "Expected JOIN"); type = "INNER"; }
                    else if (Kw("JOIN")) { p++; type = "INNER"; }
                    else if (Kw("RIGHT") || Kw("FULL") || Kw("CROSS") || Kw("OUTER")) throw new ReadError(Cur.T.ToUpperInvariant() + " joins cannot be used: the map has LEFT and INNER joins.");
                    else if (Sym(",")) throw new ReadError("Tables separated by commas cannot be used: write LEFT JOIN or INNER JOIN with ON.");
                    else break;
                    if (Sym("(") && !Kw("SELECT", 1))
                    {
                        // a table in brackets with the tables it joins; its own join comes first in the plan, before theirs
                        p++;
                        int at = joins.Count;
                        var inside = new List<string> { AddTable() };
                        Joins(inside);
                        NeedSym(")");
                        NeedKw("ON", "Expected ON after the brackets");
                        joins.Insert(at, OnPairs(inside[0], type, level, true));
                        level.AddRange(inside);
                        continue;
                    }
                    string table = AddTable();
                    NeedKw("ON", "Expected ON after the joined table");
                    var j = OnPairs(table, type, level, false);
                    joins.Add(j);
                    level.Add(table);
                    if (type == "INNER") ReadInner(j.From, level[0]);
                }
            }

            readonly Dictionary<string, string> letterOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // table -> its short name

            // The plan's order of the joins. The builder names the tables A, B, C... in the plan's order, and since 17-Dec-2026 it
            // writes a table in brackets with the tables it INNER-joins, which can put a later table before an earlier one: its own
            // SQL read back in the letters' order keeps the plan, and so the letters, as they were. Other SQL: the order it is written in.
            List<ViewJoin> InPlanOrder()
            {
                var letters = tables.Select(x => { string a; return letterOf.TryGetValue(x, out a) && a.Length == 1 ? char.ToUpperInvariant(a[0]) : '?'; }).ToList();
                if (letters[0] != 'A' || !letters.OrderBy(c => c).Select((c, i) => c == (char)('A' + i)).All(ok => ok)) return joins;
                var order = joins.OrderBy(j => char.ToUpperInvariant(letterOf[j.Table][0])).ToList();
                var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { tables[0] };
                foreach (var j in order)
                {
                    if (!placed.Contains(j.From)) return joins;
                    placed.Add(j.Table);
                }
                return order;
            }

            // An INNER JOIN written in a row drops every row in which the table it hangs off is empty, so the LEFT joins on the way
            // up to that table work as INNER joins in this SQL: the plan says so. Kept LEFT, the builder would put the INNER JOIN in
            // brackets and keep those rows - not what the SQL said.
            void ReadInner(string from, string levelFirst)
            {
                string t = from;
                for (int n = 0; n <= joins.Count && !Same(t, levelFirst); n++)
                {
                    var up = joins.FirstOrDefault(x => Same(x.Table, t));
                    if (up == null) return;
                    if (up.Type == "LEFT")
                    {
                        up.Type = "INNER";
                        if (!ReadAsInner.Contains(up.Table, StringComparer.OrdinalIgnoreCase)) ReadAsInner.Add(up.Table);
                    }
                    t = up.From;
                }
            }

            string AddTable()
            {
                if (Sym("(")) throw new ReadError("A query inside the query cannot be used: join the table instead.");
                string name = Name("a table or view");
                if (Sym(".")) { p++; if (!string.Equals(name, "dbo", StringComparison.OrdinalIgnoreCase)) throw new ReadError("Only tables and views of dbo can be used (" + name + "."  + Cur.T + ")."); name = Name("a table or view after dbo."); }
                if (Sym("(")) throw new ReadError(name + "(...) is a function: a view can read tables and views only.");
                if (tables.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new ReadError(name + " is used twice; join each table once.");
                string alias = null;
                if (Kw("AS")) { p++; alias = Name("a short name after AS"); }
                else if (Cur.K == 'i' && !Reserved.Contains(Cur.T)) { alias = Cur.T; p++; }
                if (Kw("WITH")) throw new ReadError("Table hints (WITH ...) cannot be used.");
                tables.Add(name);
                if (alias != null)
                {
                    if (names.ContainsKey(alias)) throw new ReadError("The short name \"" + alias + "\" is used twice.");
                    names[alias] = name;
                    letterOf[name] = alias;
                }
                if (!names.ContainsKey(name)) names[name] = name;
                return name;
            }

            // level: the tables before it on its level (17-Dec-2026); afterBrackets: the ON after a pair of brackets, which matches
            // their first table (table) with a table before them
            ViewJoin OnPairs(string table, string type, List<string> level, bool afterBrackets)
            {
                var j = new ViewJoin { Table = table, Type = type };
                string must = afterBrackets ? "The ON after the brackets has to match their first table, " + table + ", with a table before them."
                                            : "Each ON pair has to match " + table + " with a table before it" + (level.Count > 0 && !Same(level[0], tables[0]) ? " in the same brackets." : ".");
                while (true)
                {
                    if (Sym("(")) throw new ReadError("ON can only match columns, one pair after the other with AND (" + Near() + ").");
                    var l = ColRef();
                    if (!Sym("=")) throw new ReadError("ON can only match columns with \"=\" (" + Near() + ").");
                    p++;
                    if (Cur.K != 'i') throw new ReadError("ON can only match two columns; put a rule with a value under WHERE (" + Near() + ").");
                    var r = ColRef();
                    string lt = Resolve(l), rt = Resolve(r);
                    // the plan's pair is [column of the earlier table, column of the joined table]
                    string other, fromCol, toCol;
                    if (Same(lt, table) && !Same(rt, table)) { other = rt; fromCol = r.Name; toCol = l.Name; }
                    else if (Same(rt, table) && !Same(lt, table)) { other = lt; fromCol = l.Name; toCol = r.Name; }
                    else throw new ReadError(must);
                    if (!level.Contains(other, StringComparer.OrdinalIgnoreCase)) throw new ReadError(must);
                    if (j.From == null) j.From = other;
                    else if (!Same(j.From, other)) throw new ReadError("The join of " + table + " matches it with two different tables; a join hangs off one table only.");
                    // COMP_CODE is matched by the builder by itself when both sides have it
                    if (!(string.Equals(fromCol, "COMP_CODE", StringComparison.OrdinalIgnoreCase) && string.Equals(toCol, "COMP_CODE", StringComparison.OrdinalIgnoreCase)))
                        j.On.Add(new ViewJoinOn { FromColumn = fromCol, ToColumn = toCol });
                    if (Kw("AND") && !(Kw("JOIN", 1))) { p++; continue; }
                    if (Kw("OR")) throw new ReadError("OR cannot be used in ON: match the columns with AND.");
                    break;
                }
                if (j.From == null) j.From = tables[0];
                return j;
            }

            static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

            // which table a column belongs to: A.COL / TABLE.COL, or COL alone when only one table has it
            string Resolve(Ref r)
            {
                if (r.Qual != null)
                {
                    string tb;
                    if (!names.TryGetValue(r.Qual, out tb)) throw new ReadError("\"" + r.Qual + "\" in " + r.Qual + "." + r.Name + " is not one of the tables in FROM / JOIN.");
                    return tb;
                }
                if (tables.Count == 1) return tables[0];
                var has = tables.Where(x => cat.Column(x, r.Name) != null).ToList();
                if (has.Count == 1) return has[0];
                if (has.Count == 0) throw new ReadError("None of the tables has a column " + r.Name + ".");
                throw new ReadError(r.Name + " is in more than one table: write it with the table's short name, e.g. A." + r.Name + ".");
            }

            // ---- WHERE: rules joined by AND
            // one half of the builder's NEXT N DAYS; the ">= today" half holds the rule's place among the others (Rule)
            sealed class Half { public string Table, Column; public int Days; public ViewFilter Rule; }
            readonly List<Half> fromToday = new List<Half>(), beforeDay = new List<Half>();

            void Where(List<ViewFilter> filters)
            {
                Rules(filters);
                // NEXT N DAYS is two rules on the same column: >= today, and < today + N + 1
                foreach (var a in fromToday)
                {
                    var b = beforeDay.FirstOrDefault(x => Same(x.Table, a.Table) && Same(x.Column, a.Column));
                    if (b == null) throw new ReadError(a.Column + " >= today needs its other half: " + a.Column + " < DATEADD(DAY, N, CAST(GETDATE() AS DATE)) (the NEXT N DAYS rule).");
                    if (b.Days - 1 < 1) throw new ReadError("The NEXT N DAYS rule on " + a.Column + " needs at least one day.");
                    a.Rule.Value = (b.Days - 1).ToString();
                    beforeDay.Remove(b);
                }
                if (beforeDay.Count > 0) throw new ReadError(beforeDay[0].Column + " < a day ahead needs its other half: " + beforeDay[0].Column + " >= CAST(GETDATE() AS DATE) (the NEXT N DAYS rule).");
            }

            void Rules(List<ViewFilter> filters)
            {
                while (true)
                {
                    if (Sym("(") && !Kw("SELECT", 1)) { p++; Rules(filters); NeedSym(")"); }
                    else Rule(filters);
                    if (Kw("AND")) { p++; continue; }
                    if (Kw("OR")) throw new ReadError("OR cannot be used: every rule of the map has to be true at once (AND). For several values of one column use IN (...).");
                    return;
                }
            }

            void Rule(List<ViewFilter> filters)
            {
                if (Kw("NOT")) throw new ReadError("NOT (...) cannot be used: write <>, NOT LIKE, NOT IN or IS NOT NULL.");
                if (Kw("EXISTS")) throw new ReadError("EXISTS cannot be used: join the table instead.");
                // CURRENT PERIOD: GETDATE() BETWEEN A.FROM_DATE AND A.TO_DATE
                if (Kw("GETDATE") && Sym("(", 1))
                {
                    p += 2; NeedSym(")");
                    NeedKw("BETWEEN", "After GETDATE() the map reads BETWEEN (the CURRENT PERIOD rule)");
                    var fr = ColRef(); NeedKw("AND", "Expected AND in BETWEEN"); var to = ColRef();
                    string tf = Resolve(fr), tt = Resolve(to);
                    if (!Same(tf, tt)) throw new ReadError("CURRENT PERIOD needs both dates on the same table (" + fr.Name + ", " + to.Name + ").");
                    filters.Add(new ViewFilter { Table = tf, Column = fr.Name, Op = "CURRENT PERIOD", Value = to.Name });
                    return;
                }
                // THIS YEAR on a date: YEAR(A.D) = YEAR(GETDATE())
                if ((Kw("YEAR") || Kw("MONTH")) && Sym("(", 1))
                {
                    string fn = Cur.T.ToUpperInvariant();
                    p += 2; var c = ColRef(); NeedSym(")");
                    if (fn == "YEAR" && Sym("=") && Kw("YEAR", 1) && Sym("(", 2) && Kw("GETDATE", 3))
                    {
                        p++; YearOfToday();
                        filters.Add(new ViewFilter { Table = Resolve(c), Column = c.Name, Op = "THIS YEAR", Value = "" });
                        return;
                    }
                    throw new ReadError(fn + "(" + c.Name + ") in a rule can only be YEAR(" + c.Name + ") = YEAR(GETDATE()) (the THIS YEAR rule).");
                }
                if (Cur.K != 'i') throw new ReadError("A rule has to start with a column " + Near() + ".");
                var col = ColRef();
                string table = Resolve(col);
                var f = new ViewFilter { Table = table, Column = col.Name };
                if (Kw("IS"))
                {
                    p++;
                    if (Kw("NOT")) { p++; f.Op = "IS NOT NULL"; } else f.Op = "IS NULL";
                    NeedKw("NULL", "Expected NULL after IS");
                    filters.Add(f); return;
                }
                bool not = false;
                if (Kw("NOT")) { p++; not = true; if (!Kw("IN") && !Kw("LIKE")) throw new ReadError("After NOT the map reads IN or LIKE (" + Near() + ")."); }
                if (Kw("IN"))
                {
                    p++; NeedSym("(");
                    if (Kw("SELECT")) throw new ReadError("IN (SELECT ...) cannot be used: list the values, or join the table instead.");
                    var vals = new List<string>();
                    while (true)
                    {
                        string v = Value("a value in IN (...)");
                        if (v.Contains(",")) throw new ReadError("A value in IN (...) cannot contain a comma.");
                        vals.Add(v);
                        if (Sym(",")) { p++; continue; }
                        break;
                    }
                    NeedSym(")");
                    f.Op = not ? "NOT IN" : "IN"; f.Value = string.Join(", ", vals);
                    filters.Add(f); return;
                }
                if (Kw("LIKE")) { p++; f.Op = not ? "NOT LIKE" : "LIKE"; f.Value = Value("a value after LIKE"); filters.Add(f); return; }
                if (Kw("BETWEEN")) throw new ReadError("BETWEEN two values cannot be used: write two rules, " + col.Name + " >= ... AND " + col.Name + " <= ....");
                if (Cur.K != 'p' || !(Cur.T == "=" || Cur.T == "<>" || Cur.T == ">" || Cur.T == "<" || Cur.T == ">=" || Cur.T == "<="))
                    throw new ReadError("Expected a comparison (=, <>, >, <, >=, <=, LIKE, IN, IS NULL) after " + col.Name + " " + Near() + ".");
                string op = Cur.T; p++;
                // the builder's date rules
                if (Kw("YEAR") && Sym("(", 1) && Kw("GETDATE", 2))
                {
                    if (op != "=") throw new ReadError("With YEAR(GETDATE()) the map reads \"=\" (the THIS YEAR rule).");
                    YearOfToday();
                    f.Op = "THIS YEAR"; f.Value = ""; filters.Add(f); return;
                }
                if (Kw("CAST") && Sym("(", 1) && Kw("YEAR", 2))
                {
                    if (op != "=") throw new ReadError("With CAST(YEAR(GETDATE()) ...) the map reads \"=\" (the THIS YEAR rule).");
                    p += 2; YearOfToday(); NeedKw("AS", "Expected AS in CAST"); TextType(); NeedSym(")");
                    f.Op = "THIS YEAR"; f.Value = ""; filters.Add(f); return;
                }
                if (Kw("CAST") && Sym("(", 1) && Kw("GETDATE", 2))
                {
                    if (op != ">=") throw new ReadError("Today (CAST(GETDATE() AS DATE)) is read with \">=\" (the NEXT N DAYS rule).");
                    Today();
                    // the rule goes in here, in the user's order; its number of days comes from the other half (Where)
                    f.Op = "NEXT N DAYS"; f.Value = "";
                    filters.Add(f);
                    fromToday.Add(new Half { Table = table, Column = col.Name, Rule = f });
                    return;
                }
                if (Kw("DATEADD") && Sym("(", 1))
                {
                    int days = DateAdd();
                    if (op == ">=" && days < 0) { f.Op = "LAST N DAYS"; f.Value = (-days).ToString(); filters.Add(f); return; }
                    if (op == "<" && days > 0) { beforeDay.Add(new Half { Table = table, Column = col.Name, Days = days }); return; }
                    throw new ReadError("DATEADD(...) is read as " + col.Name + " >= DATEADD(DAY, -N, today) (LAST N DAYS) or " + col.Name + " < DATEADD(DAY, N, today) (NEXT N DAYS).");
                }
                if (Cur.K == 'i' && !Kw("NULL") && (Sym(".", 1) || cat.Column(table, Cur.T) != null))
                    throw new ReadError("Comparing two columns (" + col.Name + " " + op + " " + Cur.T + "...) cannot be used in WHERE: join on them instead.");
                if (Kw("NULL")) throw new ReadError("Write IS NULL or IS NOT NULL, not " + op + " NULL.");
                f.Op = op; f.Value = Value("a value after " + op);
                filters.Add(f);
            }

            string Value(string what)
            {
                if (Cur.K == 's') { return t[p++].T; }
                if (Cur.K == 'n') { return t[p++].T; }
                if (Sym("-") && At(1).K == 'n') { p += 2; return "-" + t[p - 1].T; }
                throw new ReadError("Expected " + what + " (a number, or text in quotes) " + Near() + ".");
            }

            void YearOfToday() { NeedKw("YEAR", "Expected YEAR(GETDATE())"); NeedSym("("); NeedKw("GETDATE", "Expected GETDATE()"); NeedSym("("); NeedSym(")"); NeedSym(")"); }
            void Today() { NeedKw("CAST", "Expected CAST(GETDATE() AS DATE)"); NeedSym("("); NeedKw("GETDATE", "Expected GETDATE()"); NeedSym("("); NeedSym(")"); NeedKw("AS", "Expected AS DATE"); NeedKw("DATE", "Expected AS DATE"); NeedSym(")"); }
            void TextType()
            {
                if (!(Kw("NVARCHAR") || Kw("VARCHAR") || Kw("NCHAR") || Kw("CHAR"))) throw new ReadError("Expected a text type (NVARCHAR) " + Near() + ".");
                p++;
                if (Sym("(")) { p++; if (Cur.K != 'n') throw new ReadError("Expected a length " + Near() + "."); p++; NeedSym(")"); }
            }
            int DateAdd()
            {
                NeedKw("DATEADD", "Expected DATEADD"); NeedSym("(");
                if (!(Kw("DAY") || Kw("DD") || Kw("D"))) throw new ReadError("DATEADD is read in days only: DATEADD(DAY, ...).");
                p++; NeedSym(",");
                bool neg = false;
                if (Sym("-")) { p++; neg = true; }
                if (Cur.K != 'n') throw new ReadError("Expected a number of days in DATEADD " + Near() + ".");
                int days;
                if (!int.TryParse(Cur.T, out days) || days > 3661) throw new ReadError("The number of days in DATEADD has to be a whole number up to 3660.");
                p++; NeedSym(",");
                Today();
                NeedSym(")");
                return neg ? -days : days;
            }

            // ---- an item of the SELECT list as a plan column; COMP_CODE (the company column the builder adds) is left out
            ViewColumn ToColumn(Item it)
            {
                if (it.Kind == "star")
                    return new ViewColumn { Table = tables[0], Column = "*", Agg = "COUNT", WantAlias = it.Alias ?? "" };
                string table = Resolve(it.Col);
                int idx = tables.FindIndex(x => Same(x, table));
                string letter = ((char)('A' + idx)).ToString();
                if (it.Kind == "col")
                {
                    if (string.Equals(it.Col.Name, "COMP_CODE", StringComparison.OrdinalIgnoreCase) && (it.Alias == null || Same(it.Alias, "COMP_CODE"))) return null;
                    if (it.Alias != null && !Same(it.Alias, it.Col.Name) && !Same(it.Alias, it.Col.Name + "_" + letter))
                        throw new ReadError(it.Col.Name + " AS " + it.Alias + ": a plain column keeps its own name in the view. To change what Adhoc Query shows, change its Caption in the Columns tab.");
                    return new ViewColumn { Table = table, Column = it.Col.Name };
                }
                if (it.Kind == "part") return new ViewColumn { Table = table, Column = it.Col.Name, Part = it.Part, WantAlias = it.Alias ?? "" };
                return new ViewColumn { Table = table, Column = it.Col.Name, Agg = it.Agg, WantAlias = it.Alias ?? "" };
            }
        }
    }

    /// <summary>The preview's outcome: column names and counts only, never the rows themselves.</summary>
    public sealed class ViewPreviewResult
    {
        public bool Ok;
        public string Error;
        public int RowsFetched;        // of the TOP 20
        public long? RowCount;         // null when the count took too long
        public long? DistinctFirst;    // distinct values of the first column (null with the count)
        public long Ms;
        public List<string> ColumnNames = new List<string>();
        public List<string> ColumnTypes = new List<string>();
        /// <summary>The first rows as text - ONLY for the View Builder screen, which an admin uses (keepRows). The agent never gets them.</summary>
        public List<List<string>> Rows = new List<List<string>>();
    }

    /// <summary>Runs the preview: TOP 20 with the company lock and a 10-second cap, then the count with its own cap.</summary>
    public static class ViewPreview
    {
        public static ViewPreviewResult Run(string connectionString, ViewSql v, string compCode, int timeoutSeconds = 10)
        {
            return Run(connectionString, v, compCode, timeoutSeconds, false);
        }

        /// <summary>keepRows: also return the first rows as text, for the admin's screen. The agent's tools never pass true.</summary>
        public static ViewPreviewResult Run(string connectionString, ViewSql v, string compCode, int timeoutSeconds, bool keepRows)
        {
            var r = new ViewPreviewResult();
            var sw = Stopwatch.StartNew();
            try
            {
                using (var cn = new SqlConnection(connectionString))
                {
                    cn.Open();
                    using (var cmd = new SqlCommand(v.PreviewSql, cn))
                    {
                        cmd.CommandTimeout = timeoutSeconds;
                        if (v.PreviewSql.Contains("@COMP_CODE")) cmd.Parameters.Add("@COMP_CODE", SqlDbType.NVarChar, 10).Value = compCode ?? "";
                        foreach (var p in v.Parameters) cmd.Parameters.Add(p.Key, SqlDbType.NVarChar, 400).Value = p.Value ?? "";
                        using (var rd = cmd.ExecuteReader())
                        {
                            for (int i = 0; i < rd.FieldCount; i++) { r.ColumnNames.Add(rd.GetName(i)); r.ColumnTypes.Add(rd.GetDataTypeName(i)); }
                            while (rd.Read())
                            {
                                r.RowsFetched++;
                                if (!keepRows) continue;
                                var row = new List<string>();
                                for (int i = 0; i < rd.FieldCount; i++)
                                {
                                    if (rd.IsDBNull(i)) { row.Add(null); continue; }
                                    object o = rd.GetValue(i);
                                    string s = o is DateTime ? ((DateTime)o).ToString(((DateTime)o).TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm")
                                             : o is decimal ? ((decimal)o).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)
                                             : Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
                                    row.Add(s != null && s.Length > 200 ? s.Substring(0, 200) + "..." : s);
                                }
                                r.Rows.Add(row);
                            }
                        }
                    }
                    try
                    {
                        using (var cmd = new SqlCommand(v.CountSql, cn))
                        {
                            cmd.CommandTimeout = timeoutSeconds;
                            if (v.CountSql.Contains("@COMP_CODE")) cmd.Parameters.Add("@COMP_CODE", SqlDbType.NVarChar, 10).Value = compCode ?? "";
                            foreach (var p in v.Parameters) cmd.Parameters.Add(p.Key, SqlDbType.NVarChar, 400).Value = p.Value ?? "";
                            using (var rd = cmd.ExecuteReader())
                                if (rd.Read())
                                {
                                    r.RowCount = Convert.ToInt64(rd.GetValue(0));
                                    if (rd.FieldCount > 1 && !rd.IsDBNull(1)) r.DistinctFirst = Convert.ToInt64(rd.GetValue(1));
                                }
                        }
                    }
                    catch (SqlException) { r.RowCount = null; r.DistinctFirst = null; }   // the count took too long: the preview still stands
                }
                r.Ok = true;
            }
            catch (Exception ex)
            {
                r.Ok = false;
                r.Error = ex.Message;
            }
            r.Ms = sw.ElapsedMilliseconds;
            return r;
        }

        /// <summary>Only the number of rows of a plan, with the company lock (the screen's preview check, 4-Dec-2026: how many rows
        /// the INNER joins leave out). Null when it took too long or failed.</summary>
        public static long? Count(string connectionString, ViewSql v, string compCode, int timeoutSeconds)
        {
            try
            {
                using (var cn = new SqlConnection(connectionString))
                {
                    cn.Open();
                    using (var cmd = new SqlCommand(v.CountSql, cn))
                    {
                        cmd.CommandTimeout = timeoutSeconds;
                        if (v.CountSql.Contains("@COMP_CODE")) cmd.Parameters.Add("@COMP_CODE", SqlDbType.NVarChar, 10).Value = compCode ?? "";
                        foreach (var p in v.Parameters) cmd.Parameters.Add(p.Key, SqlDbType.NVarChar, 400).Value = p.Value ?? "";
                        object o = cmd.ExecuteScalar();
                        return o == null || o is DBNull ? (long?)null : Convert.ToInt64(o);
                    }
                }
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>
    /// "A total that is not a total" (10-Dec-2026, the user's test: PAYMENT_TOTAL = SUM(CLM_AMT) beside SRL_NO and CLM_AMT - on every
    /// row the line's own amount). A general check on every totals draft, by two signs, either is enough:
    ///   1. a SUM, AVG, MIN or MAX of a column that is also a plain (group) column - seen in the plan, no data needed;
    ///   2. the totals view has as many rows as the joined rows it adds up - every group is one row, counted on the data.
    /// Counts of rows are not sign 1 (COUNT of a group column is the number of rows in the group). Tiny results (under 5 rows) are
    /// left alone for sign 2: one row per group can be chance there.
    /// </summary>
    public static class TotalCheck
    {
        public const int MinRows = 5;

        /// <summary>Sign 1: "PAYMENT_TOTAL (SUM of CLM_AMT)" for each total whose own column is also a plain column.</summary>
        public static List<string> OwnColumnGrouped(ViewSql v)
        {
            var found = new List<string>();
            if (v == null || !v.IsGrouped) return found;
            foreach (var m in v.Columns.Where(c => c.IsMeasure && c.Calc == null && c.Column != "*" && (c.Agg == "SUM" || c.Agg == "AVG" || c.Agg == "MIN" || c.Agg == "MAX")))
                if (v.Columns.Any(g => !g.IsMeasure && g.Calc == null && string.IsNullOrEmpty(g.Part) &&
                                       string.Equals(g.Table, m.Table, StringComparison.OrdinalIgnoreCase) && string.Equals(g.Column, m.Column, StringComparison.OrdinalIgnoreCase)))
                    found.Add(m.Alias + " (" + m.Agg + " of " + m.Column + ")");
            return found;
        }

        /// <summary>The joined, filtered rows the totals add up (the preview's FROM ... WHERE, before grouping) for the company; null
        /// when not counted in time or on a failure.</summary>
        public static long? JoinedRows(string connectionString, ViewSql v, string compCode, int timeoutSeconds)
        {
            if (v == null || string.IsNullOrEmpty(v.FromWhere)) return null;
            try
            {
                using (var cn = new SqlConnection(connectionString))
                using (var cmd = new SqlCommand("SELECT COUNT_BIG(*)\n" + v.FromWhere + "\nOPTION (RECOMPILE)", cn))
                {
                    cmd.CommandTimeout = timeoutSeconds;
                    if (v.FromWhere.Contains("@COMP_CODE")) cmd.Parameters.Add("@COMP_CODE", SqlDbType.NVarChar, 10).Value = compCode ?? "";
                    foreach (var p in v.Parameters) cmd.Parameters.Add(p.Key, SqlDbType.NVarChar, 400).Value = p.Value ?? "";
                    cn.Open();
                    object o = cmd.ExecuteScalar();
                    return o == null || o is DBNull ? (long?)null : Convert.ToInt64(o);
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>What is wrong, in words for the agent, or null when the totals are real. groups = the totals view's rows (the
        /// preview's count), joinedRows = JoinedRows; either may be null (sign 2 is then not judged).</summary>
        public static string Words(ViewSql v, long? groups, long? joinedRows)
        {
            if (v == null || !v.IsGrouped) return null;
            var own = OwnColumnGrouped(v);
            var plain = v.Columns.Where(c => !c.IsMeasure).Select(c => c.Alias).ToList();
            if (own.Count > 0)
                return string.Join(" and ", own) + (own.Count == 1 ? " is" : " are") + " not a real total: the same column is also a plain column, so every group holds rows with one value of it" +
                       (groups.HasValue && joinedRows.HasValue && groups.Value == joinedRows.Value ? " (and here every group is a single row: " + groups.Value.ToString("#,##0") + " groups for " + joinedRows.Value.ToString("#,##0") + " rows)" : "") + ".";
            if (groups.HasValue && joinedRows.HasValue && groups.Value >= MinRows && groups.Value == joinedRows.Value)
                return "The totals (" + string.Join(", ", v.Columns.Where(c => c.IsMeasure).Select(c => c.Alias)) + ") add up one row each: the view has " + groups.Value.ToString("#,##0") +
                       " rows and the rows it adds up are " + joinedRows.Value.ToString("#,##0") + ", so every group (" + string.Join(", ", plain.Take(8)) + (plain.Count > 8 ? "..." : "") +
                       ") is a single row and each total is just that row's own value.";
            return null;
        }

        /// <summary>How to fix it, for the agent (the same for both signs).</summary>
        public const string Fix =
            "Fix it by what the user asked. (a) A total PER something (per payment, per employee, per month, per type): keep ONLY those as plain columns and take out the " +
            "per-row ones (a line or serial number, the amount itself, a flag or band worked out from the row's amount). (b) A LIST of rows: take the total out. " +
            "(c) A list of rows WITH a total of several rows beside each (every line with its payment's total) cannot be made in one view: draft the list, and name the total " +
            "under \"Not possible in View Builder\". If the source really is one row per group and the user asked for exactly that total, call DraftView again with the plan unchanged.";
    }

    /// <summary>
    /// THIS YEAR is the CURRENT year, whatever its value says (16-Dec-2026, the real-reports test: 6 of 25 asks for 2023, 2024 or 2025
    /// came back as this year's data - THIS YEAR with value "2024", or with no value while the request named the year). A THIS YEAR
    /// filter is changed in the plan itself into the year meant: its own value when that is another year; else, when its value is
    /// empty, the one year the user's newest message with a year in it names ("in 2024", "last year"), unless that message also says
    /// "this year". The plan the map gets is the changed one, so the map, the card and the SQL agree.
    /// </summary>
    public static class ViewYears
    {
        // a year standing alone: not part of a longer number (2,024 / 12024 / 2024.5) nor an amount ($2024)
        static readonly Regex YearIn = new Regex(@"(?<!\d|\d[.,]|\$)(19\d\d|20\d\d)(?!\d|[.,]\d)", RegexOptions.Compiled);
        static readonly Regex OneYear = new Regex(@"^\s*(19\d\d|20\d\d)\s*$", RegexOptions.Compiled);
        /// <summary>A year or a year and month as a date filter's value: 2023, 2023%, %2023%, 2025-03, 2025/03%.</summary>
        static readonly Regex YearMonthValue = new Regex(@"^\s*'?%?(19\d\d|20\d\d)(?:[-/](\d{1,2}))?%?'?\s*$", RegexOptions.Compiled);
        static readonly Regex ThisYearWords = new Regex(@"\b(this|current|present)\s+(calendar\s+|financial\s+|fiscal\s+)?year\b|\bytd\b|\byear[\s-]+to[\s-]+date\b",
                                                        RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex LastYearWords = new Regex(@"\b(last|previous|past)\s+year\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>The years the user's newest message that names any asks for (oldest years first), or empty: newest message first;
        /// a message that says "this year" ends the search with nothing. Years far from now (an amount of 2000) do not count.</summary>
        public static List<int> Asked(IList<string> userMessages, int currentYear)
        {
            var years = new List<int>();
            if (userMessages == null) return years;
            for (int i = userMessages.Count - 1; i >= 0; i--)
            {
                string m = userMessages[i] ?? "";
                if (ThisYearWords.IsMatch(m)) return years;
                foreach (Match x in YearIn.Matches(m))
                {
                    int y = int.Parse(x.Groups[1].Value);
                    if (y >= currentYear - 15 && y <= currentYear + 1 && !years.Contains(y)) years.Add(y);
                }
                if (LastYearWords.IsMatch(m) && !years.Contains(currentYear - 1)) years.Add(currentYear - 1);
                if (years.Count > 0) { years.Sort(); return years; }
            }
            return years;
        }

        /// <summary>Changes the plan's THIS YEAR filters that mean another year; returns what was changed, in words for the agent
        /// (empty when nothing). A date column becomes ">= 'Y-01-01'" and "< 'Y+1-01-01'", a year kept as a number or text "= Y".
        /// advice: a THIS YEAR left alone although the request names several other years (not changed: which one is not clear).</summary>
        public static List<string> Fix(ViewPlan plan, ViewCatalog catalog, IList<string> userMessages, int currentYear, out List<string> advice)
        {
            var notes = new List<string>();
            advice = new List<string>();
            if (plan == null) return notes;
            List<int> asked = null;
            for (int i = 0; i < plan.Filters.Count; i++)
            {
                var f = plan.Filters[i];
                string fop = (f.Op ?? "").Trim().ToUpperInvariant();
                // a date "= '2023'" or "LIKE '2022%'" (16-Dec-2026, the re-run: 0 rows each): = matches midnight of 1 January only, and LIKE
                // reads the date as text ('Jan  1 2022 12:00AM'), so it matches nothing. The year (or month) meant becomes a range.
                if (fop == "=" || fop == "LIKE")
                {
                    var ym = YearMonthValue.Match(f.Value ?? "");
                    if (!ym.Success) continue;
                    var dc = catalog.Column(f.Table, f.Column);
                    if (dc == null || !ViewSqlBuilder.IsDate(dc.DataType)) continue;
                    int y = int.Parse(ym.Groups[1].Value), mth = ym.Groups[2].Success ? int.Parse(ym.Groups[2].Value) : 0;
                    if (mth > 12) continue;
                    var start = new DateTime(y, mth == 0 ? 1 : mth, 1);
                    var end = mth == 0 ? start.AddYears(1) : start.AddMonths(1);
                    // 'yyyy-01-01' reads the same in every date format; a month goes as 'yyyyMMdd', which SQL Server never reads another way
                    Func<DateTime, string> lit = d => d.Month == 1 && d.Day == 1 ? d.ToString("yyyy-MM-dd") : d.ToString("yyyyMMdd");
                    string was = f.Column + " " + fop + " '" + f.Value.Trim() + "'";
                    f.Op = ">=";
                    f.Value = lit(start);
                    plan.Filters.Insert(i + 1, new ViewFilter { Table = f.Table, Column = f.Column, Op = "<", Value = lit(end) });
                    i++;
                    notes.Add(was + " on a date " + (fop == "LIKE" ? "matches nothing (LIKE reads the date as text)" : "matches midnight of " + start.ToString("d MMM yyyy") + " only") +
                              " - changed to the whole of " + (mth == 0 ? y.ToString() : start.ToString("MMM yyyy")) + " (" + f.Column + " >= '" + lit(start) + "' and < '" + lit(end) + "')");
                    continue;
                }
                if (fop != "THIS YEAR") continue;
                int year;
                string why;
                var own = OneYear.Match(f.Value ?? "");
                if (own.Success)
                {
                    year = int.Parse(own.Groups[1].Value);
                    if (year == currentYear) continue;
                    why = "its value is " + year;
                }
                else if (string.IsNullOrWhiteSpace(f.Value))
                {
                    if (asked == null) asked = Asked(userMessages, currentYear);
                    if (asked.Count == 0 || asked.Contains(currentYear)) continue;
                    if (asked.Count > 1)
                    {
                        advice.Add("THIS YEAR on " + f.Column + " means " + currentYear + " only, but the request names " + string.Join(" and ", asked) +
                                  ": if the user meant those years, filter the date with >= and < (e.g. >= '" + asked[0] + "-01-01' and < '" + (asked[asked.Count - 1] + 1) +
                                  "-01-01') instead, and DraftView again.");
                        continue;
                    }
                    year = asked[0];
                    why = "the request asks for " + year;
                }
                else continue;
                var card = catalog.Column(f.Table, f.Column);
                if (card == null) continue;                          // the builder reports it
                string col = f.Column;
                if (ViewSqlBuilder.IsDate(card.DataType))
                {
                    // 'yyyy-01-01' reads the same in every date format (the day and month are both 01)
                    f.Op = ">=";
                    f.Value = year + "-01-01";
                    plan.Filters.Insert(i + 1, new ViewFilter { Table = f.Table, Column = f.Column, Op = "<", Value = (year + 1) + "-01-01" });
                    i++;
                    notes.Add(col + ": THIS YEAR means " + currentYear + ", but " + why + " - changed to the whole of " + year + " (" + col + " >= '" + year + "-01-01' and < '" + (year + 1) + "-01-01')");
                }
                else if (ViewSqlBuilder.IsNumber(card.DataType) || ViewSqlBuilder.IsText(card.DataType))
                {
                    f.Op = "=";
                    f.Value = year.ToString();
                    notes.Add(col + ": THIS YEAR means " + currentYear + ", but " + why + " - changed to " + col + " = " + year);
                }
            }
            return notes;
        }
    }

    /// <summary>
    /// A filter value that is not in the data (16-Dec-2026, the real-reports test: APRV_STS = '0' where the column holds 'NEW', a
    /// nationality &lt;&gt; 'SINGAPOREAN' where it holds codes). Checked on the filter's own source for the user's company, for = &lt;&gt; IN
    /// NOT IN on plain text and number columns; sensitive columns, dates and slow sources are left alone. A value found nowhere there
    /// keeps no row (= / IN) or removes none (&lt;&gt; / NOT IN). The column's values are shown only when it holds a few (a code or a status).
    /// </summary>
    public static class ValueCheck
    {
        public const int MaxShown = 30;

        public sealed class Miss
        {
            public string Table, Column, Op;
            /// <summary>The plan's values that match no row.</summary>
            public List<string> Values = new List<string>();
            /// <summary>The column's values with their rows, commonest first ("NEW (120)"); empty when it holds many (names, numbers).</summary>
            public List<string> Found = new List<string>();
            public bool Many, Empty;

            public string Words()
            {
                bool removes = Op == "<>" || Op == "NOT IN";
                return Table + "." + Column + " " + Op + " " + string.Join(", ", Values.Select(x => "'" + x + "'")) + ": " +
                       (Values.Count == 1 ? "this value matches" : "these values match") + " no row of " + Table + " for the user's company, so the filter " +
                       (removes ? "removes nothing" : "keeps nothing") + ". " +
                       (Empty ? "The column is empty for this company." :
                        Many ? "The column holds many different values (more than " + MaxShown + "), so they are not listed." :
                        "The values it holds (rows): " + string.Join(", ", Found) + ".");
            }
        }

        public static List<Miss> Run(string connectionString, ViewPlan plan, ViewCatalog catalog, string compCode, int timeoutSeconds)
        {
            var misses = new List<Miss>();
            if (plan == null) return misses;
            foreach (var f in plan.Filters)
            {
                string op = (f.Op ?? "=").Trim().ToUpperInvariant();
                if (op == "!=") op = "<>";
                if (op != "=" && op != "<>" && op != "IN" && op != "NOT IN") continue;
                try
                {
                    var obj = catalog.Get(f.Table);
                    var card = obj == null ? null : catalog.Column(obj.Name, f.Column);
                    if (card == null || card.IsSensitive) continue;
                    if (!ViewSqlBuilder.IsText(card.DataType) && !ViewSqlBuilder.IsNumber(card.DataType)) continue;
                    var fact = catalog.Fact(obj.Name);
                    if (fact != null && fact.Status == "slow") continue;
                    var vals = op == "IN" || op == "NOT IN"
                        ? (f.Value ?? "").Split(',').Select(x => x.Trim().Trim('\'', '"')).Where(x => x.Length > 0).Distinct().Take(50).ToList()
                        : new List<string> { f.Value ?? "" };
                    if (vals.Count == 0) continue;
                    bool comp = catalog.Column(obj.Name, "COMP_CODE") != null;
                    string src = "dbo.[" + obj.Name + "] t", colSql = "t.[" + card.Name + "]";
                    var miss = new Miss { Table = obj.Name, Column = card.Name, Op = op };
                    using (var cn = new SqlConnection(connectionString))
                    {
                        cn.Open();
                        var names = vals.Select((x, n) => "@V" + n).ToList();
                        using (var cmd = new SqlCommand("SELECT v.V FROM (VALUES " + string.Join(", ", names.Select(n => "(" + n + ")")) + ") v(V) " +
                                                        "WHERE NOT EXISTS (SELECT 1 FROM " + src + " WHERE " + (comp ? "t.COMP_CODE = @C AND " : "") + colSql + " = v.V) " +
                                                        "OPTION (RECOMPILE)", cn))
                        {
                            cmd.CommandTimeout = timeoutSeconds;
                            if (comp) cmd.Parameters.Add("@C", SqlDbType.NVarChar, 10).Value = compCode ?? "";
                            for (int n = 0; n < vals.Count; n++) cmd.Parameters.Add(names[n], SqlDbType.NVarChar, 400).Value = vals[n];
                            using (var rd = cmd.ExecuteReader())
                                while (rd.Read()) miss.Values.Add(rd.IsDBNull(0) ? "" : rd.GetString(0));
                        }
                        if (miss.Values.Count == 0) continue;
                        using (var cmd = new SqlCommand("SELECT TOP " + (MaxShown + 1) + " CAST(" + colSql + " AS NVARCHAR(100)), COUNT_BIG(*) FROM " + src +
                                                        " WHERE " + (comp ? "t.COMP_CODE = @C AND " : "") + colSql + " IS NOT NULL GROUP BY " + colSql +
                                                        " ORDER BY COUNT_BIG(*) DESC OPTION (RECOMPILE)", cn))
                        {
                            cmd.CommandTimeout = timeoutSeconds;
                            if (comp) cmd.Parameters.Add("@C", SqlDbType.NVarChar, 10).Value = compCode ?? "";
                            var all = new List<string>();
                            using (var rd = cmd.ExecuteReader())
                                while (rd.Read())
                                {
                                    string val = rd.IsDBNull(0) ? "" : rd.GetString(0);
                                    if (val.Length > 40) val = val.Substring(0, 40) + "...";
                                    all.Add("'" + val + "' (" + rd.GetInt64(1).ToString("#,##0") + ")");
                                }
                            miss.Empty = all.Count == 0;
                            miss.Many = all.Count > MaxShown;
                            if (!miss.Many) miss.Found = all.Take(12).ToList();
                        }
                    }
                    misses.Add(miss);
                }
                catch (Exception) { /* a value of the wrong type for a number column, a timeout: not judged */ }
            }
            return misses;
        }

        /// <summary>What to do, for the agent.</summary>
        public const string Fix =
            "Use the value that means what the user asked: the code or status from the values listed (CodeList or ListCodes say what a code means), " +
            "or the column that holds what the user named. If the user typed this exact value, keep it, call DraftView again with the plan unchanged, " +
            "and say plainly that the company has no data with that value.";
    }

    /// <summary>
    /// The user's request read by the program (7-Dec-2026, View Builder step 4): the columns it lists by name, so every draft can be
    /// checked against them. Only an explicit list written like column names counts ("Columns: COMP_CODE, EMPE_ID, PENDING (submitted
    /// not yet approved), BALANCE (= A + B - C), IS_ACTIVE."): plain-word asks are left alone, so the check never guesses.
    /// </summary>
    public static class ViewAsk
    {
        static readonly Regex ListStart = new Regex(@"\bcolumns?\s*:", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Name = new Regex(@"^\s*(?:[-*•]\s*|\d+[.)]\s*)?([A-Z][A-Z0-9_]{1,59})(?![a-z0-9_])", RegexOptions.Compiled);

        /// <summary>The names in the newest message that has a list of 3 or more; empty when none does.</summary>
        public static List<string> AskedColumns(IList<string> userMessages)
        {
            for (int i = (userMessages == null ? 0 : userMessages.Count) - 1; i >= 0; i--)
            {
                var list = ParseColumnList(userMessages[i]);
                if (list.Count >= 3) return list;
            }
            return new List<string>();
        }

        /// <summary>The names after "Columns:", up to the end of that sentence or a blank line; commas inside brackets do not split.</summary>
        public static List<string> ParseColumnList(string text)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(text)) return found;
            var m = ListStart.Match(text);
            if (!m.Success) return found;
            int depth = 0;
            var item = new StringBuilder();
            for (int i = m.Index + m.Length; i <= text.Length; i++)
            {
                char ch = i < text.Length ? text[i] : '\0';
                bool blankLine = ch == '\n' && Regex.IsMatch(text.Substring(i + 1, Math.Min(4, text.Length - i - 1)), @"^\s*(\n|$)");
                bool end = ch == '\0' || (depth == 0 && (blankLine || (ch == '.' && (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1])))));
                if (ch == '(' || ch == '[') depth++;
                else if ((ch == ')' || ch == ']') && depth > 0) depth--;
                if (end || (depth == 0 && (ch == ',' || ch == ';' || ch == '\n')))
                {
                    var nm = Name.Match(item.ToString());
                    if (nm.Success && !found.Contains(nm.Groups[1].Value)) found.Add(nm.Groups[1].Value);
                    item.Clear();
                    if (end) break;
                    continue;
                }
                item.Append(ch);
            }
            return found;
        }

        /// <summary>The asked names no column of the plan answers to: by output name, by caption, or by the column itself, words
        /// matched loosely (DEPT_DESC = "Department description", EMPE_NAME = "Employee name"). The company column is always there.</summary>
        public static List<string> Missing(IList<string> asked, ViewPlan plan)
        {
            var names = new List<string>();
            foreach (var c in plan.Columns)
            {
                if (!string.IsNullOrWhiteSpace(c.WantAlias)) names.Add(c.WantAlias);
                if (!string.IsNullOrWhiteSpace(c.Caption)) names.Add(c.Caption);
                if (!string.IsNullOrWhiteSpace(c.Column) && c.Column != "*") names.Add(c.Column);
            }
            var have = names.Select(Words).Where(w => w.Count > 0).ToList();
            return asked.Where(a => !string.Equals(a, "COMP_CODE", StringComparison.OrdinalIgnoreCase))
                        .Where(a => { var want = Words(a); return want.Count > 0 && !have.Any(h => Answers(h, want)); }).ToList();
        }

        static List<string> Words(string s)
        {
            return Regex.Split((s ?? "").ToUpperInvariant(), "[^A-Z0-9]+").Where(w => w.Length > 0).ToList();
        }

        /// <summary>Every asked word has a counterpart: the same, one the start of the other, or the asked one an abbreviation of it
        /// (its letters in order, the same first letter: DEPT - DEPARTMENT, EMPE - EMPLOYEE, AMT - AMOUNT).</summary>
        static bool Answers(List<string> have, List<string> want)
        {
            return want.All(w => have.Any(h => h == w || (w.Length >= 3 && h.StartsWith(w)) || (h.Length >= 3 && w.StartsWith(h)) || Abbrev(w, h) || Abbrev(h, w)));
        }

        static bool Abbrev(string shortWord, string longWord)
        {
            if (shortWord.Length < 3 || longWord.Length <= shortWord.Length || shortWord[0] != longWord[0]) return false;
            int j = 0;
            foreach (char ch in longWord) if (j < shortWord.Length && ch == shortWord[j]) j++;
            return j == shortWord.Length;
        }
    }
}

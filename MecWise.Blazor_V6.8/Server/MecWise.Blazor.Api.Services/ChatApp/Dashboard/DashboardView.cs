using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MecWise.Blazor.Api.Services.ChatApp.ViewBuilder;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    // The Dashboard component's server side ("the counter", round 1, 9-Dec-2026). A Form Builder Dashboard names a database VIEW;
    // the counter checks the view may be used, picks what to show with the prototype's rules and counts it - all rows, the
    // reader's company only, read-only. Only numbers and chart labels go back, never rows.
    // This file: which views are allowed, their columns, and the one place SQL is run.

    /// <summary>One column of the view, as the dashboard sees it.</summary>
    public sealed class DashColumn
    {
        public string Name, Caption, SqlType;
        /// <summary>text, number or date (bit counts as a number).</summary>
        public string Kind;
        /// <summary>A whole-number type (int, bit, decimal with no decimals): labels and bins need no decimals.</summary>
        public bool IsInteger;
        /// <summary>A number with decimals (decimal, money, float): added up into "Total ..." boxes and charts. Whole-number columns
        /// get an "Average ..." box and a spread chart instead (the prototype's number format did this).</summary>
        public bool IsMeasure;
        /// <summary>Why the dashboard leaves it out (sensitive, the company column, a type it cannot count), or null when it is used.</summary>
        public string LeftOut;
        public bool Usable { get { return LeftOut == null; } }
        /// <summary>Race, religion, marital status (marked "personal" in the View Builder's list; the user's yes, 9-Dec-2026): counted,
        /// but only on its own chart for the whole company - groups under 5 people go into "Others", it cannot be clicked, it is not
        /// in boxes, two-column charts or conditions, and the chart steps aside while anything else is clicked.</summary>
        public bool Personal;
    }

    /// <summary>A view the dashboard may read, with its columns in view order.</summary>
    public sealed class DashView
    {
        public string Name, Caption;
        /// <summary>"list" (the View Builder's list of views), "published" (published from the View Builder for this company) or
        /// "database" (no View Builder list on this database: checked by the dashboard itself, DashboardNoList).</summary>
        public string Source;
        public List<DashColumn> Columns = new List<DashColumn>();
        /// <summary>A copy of the company's rows read once into a temporary table (#dash_...), which every count then reads instead of the
        /// view (DashboardPicker.Copy, 10-Dec-2026); null = read the view itself.</summary>
        public string Copy;
        /// <summary>The view's balance columns as the View Builder list marks them (AI_VIEW_BALANCE, 14-Dec-2026), or null when none
        /// are marked: see DashBalances.</summary>
        public DashBalances Balances;
        /// <summary>"Make my own chart" (14-Dec-2026): which dates make a record's year, and which column holds its numbers' unit
        /// (AI_VIEW_BALANCE YEAR_FROM, YEAR_TO, UNIT_COL); null when not marked.</summary>
        public DashMarks Marks;

        /// <summary>A usable column by name (any case), or null.</summary>
        public DashColumn Col(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var c = Columns.FirstOrDefault(x => string.Equals(x.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            return c != null && c.Usable ? c : null;
        }

        /// <summary>Why a column cannot be used, in a few words (for notes).</summary>
        public string WhyNot(string name)
        {
            var c = Columns.FirstOrDefault(x => string.Equals(x.Name, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
            if (c == null) return "the column " + name + " is no longer in the view";
            return c.LeftOut == null ? null : "the column " + c.Name + " is not used (" + c.LeftOut + ")";
        }
    }

    /// <summary>
    /// Balances (14-Dec-2026, the user's "just fix it"): a balance is a figure at one point in time - a leave balance, a claim
    /// entitlement - written again on every period's record. Adding it up over the records counted the same days several times
    /// (an employee with balances 10, 12 and 14 over three years has 14 days, not 36). For a view the View Builder list marks
    /// (AI_VIEW_BALANCE), each balance column is read on the latest record only - one per PER (employee, and leave type), the newest
    /// by BY - and is empty on the older records. So a total adds each one's current figure once, an average and a spread use
    /// current figures, and a click filters on them. Every other column, and the row counts, are as before.
    /// </summary>
    public sealed class DashBalances
    {
        /// <summary>The balance columns (usable number columns of the view).</summary>
        public HashSet<string> Cols;
        /// <summary>One balance per these columns (e.g. EMPE_ID, LEAV_TYPE); newest first by these (e.g. EFF_DATE_FR, SRL_NO, LINE_NO).</summary>
        public List<string> Per, By;
    }

    /// <summary>
    /// A view's year and unit marks ("Make my own chart", 14-Dec-2026, the user's go on the mock-up): YearFrom alone = each record's
    /// date (a claim: "Claim Date in 2025"); YearFrom + YearTo = each record runs over a period (a leave entitlement: "in force in
    /// 2025" = it starts before 2025 ends and ends after 2025 starts, or has no end). Unit = the column that says what the numbers are
    /// (DAY or HOUR): adding up numbers of two units gets a note. Usable columns of the view only; anything else is dropped.
    /// </summary>
    public sealed class DashMarks
    {
        public string YearFrom, YearTo, Unit;
        public bool Period { get { return YearFrom != null && YearTo != null; } }
    }

    /// <summary>
    /// The safety check: which views may be read (the user's picks, 9-Dec-2026). A view is allowed when it is in the View Builder's
    /// list (AI_VIEW_CATALOG, a VIEW, not a history copy) or was published from the View Builder for the reader's company
    /// (AI_VIEW_DEF, LIVE). It must have a company column (COMP_CODE): every read is kept to the reader's company. Sensitive columns
    /// (the list's marks: pay, identity number, date of birth, personal...) are left out.
    /// A database without the View Builder's list (15-Dec-2026): the same checks, done by the dashboard itself (DashboardNoList).
    /// </summary>
    public static partial class DashboardGate
    {
        static readonly Regex NameRx = new Regex(@"^[A-Za-z_][A-Za-z0-9_]{0,127}$");
        /// <summary>Columns marked "personal" (race, religion, marital status) may be counted (see DashColumn.Personal). False = left out
        /// like every other sensitive column (the prototype comparison runs this way: the prototype has no such rule).</summary>
        public static bool CountPersonal = true;

        /// <summary>"" when fine, "personal" for a column marked personal, else why it is left out.</summary>
        static string Mark(bool sensitive, string reason, params string[] names)
        {
            if (!sensitive) return "";
            if (CountPersonal && string.Equals((reason ?? "").Trim(), "personal", StringComparison.OrdinalIgnoreCase)) return "personal";
            return "sensitive: " + (reason ?? "marked in the View Builder's list");
        }

        public static DashView Open(DashDb db, string connectionString, string comp, string view, out string error)
        {
            error = null;
            string name = (view ?? "").Trim();
            if (name.StartsWith("dbo.", StringComparison.OrdinalIgnoreCase)) name = name.Substring(4);
            if (name.StartsWith("[") && name.EndsWith("]") && name.Length > 2) name = name.Substring(1, name.Length - 2);
            if (name.Length == 0) { error = "Pick a view."; return null; }
            if (!NameRx.IsMatch(name)) { error = "\"" + Short(name) + "\" is not a view name (letters, digits and _ only)."; return null; }

            var obj = db.Rows("SELECT o.name, o.type FROM sys.objects o WHERE o.schema_id = SCHEMA_ID(N'dbo') AND o.name = @n", DashDb.P("@n", name));
            if (obj.Count == 0) { error = "There is no view called " + name + "."; return null; }
            name = (string)obj[0][0];
            string type = ((string)obj[0][1]).Trim();
            if (type != "V") { error = name + " is " + (type == "U" ? "a table" : "not a view") + ". A dashboard is built from a view."; return null; }

            // allowed? published from the View Builder for this company, or on the View Builder's list
            var has = db.Rows("SELECT CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_DEF') IS NULL THEN 0 ELSE 1 END, CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_CATALOG') IS NULL THEN 0 ELSE 1 END, " +
                              "CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_BALANCE') IS NULL THEN 0 ELSE 1 END, CASE WHEN COL_LENGTH(N'dbo.AI_VIEW_BALANCE', N'YEAR_FROM') IS NULL THEN 0 ELSE 1 END", null);
            bool hasDef = Convert.ToInt32(has[0][0]) == 1, hasList = Convert.ToInt32(has[0][1]) == 1, hasBal = Convert.ToInt32(has[0][2]) == 1;
            bool hasYear = Convert.ToInt32(has[0][3]) == 1;
            string planJson = null, title = null;
            if (hasDef)
            {
                var pub = db.Rows("SELECT TOP 1 VIEW_TITLE, PLAN_JSON FROM dbo.AI_VIEW_DEF WHERE VIEW_NAME = @n AND VIEW_STS = N'LIVE' AND COMP_CODE = @c",
                                  DashDb.P("@n", name, "@c", comp));
                if (pub.Count > 0) { title = pub[0][0] as string; planJson = pub[0][1] as string ?? ""; }
            }
            var dv = new DashView { Name = name };
            if (planJson != null) { dv.Source = "published"; dv.Caption = string.IsNullOrWhiteSpace(title) ? name : title.Trim(); }
            else if (!ListReady(db, hasList))
            {
                // no View Builder list on this database (15-Dec-2026): the dashboard does its checks itself (DashboardNoList)
                error = OpenFromDatabase(db, dv);
                if (error != null) return null;
            }
            else
            {
                List<object[]> card = hasList
                    ? db.Rows("SELECT OBJ_TYPE, IS_HISTORY, CAPTION FROM dbo.AI_VIEW_CATALOG WHERE OBJ_NAME = @n", DashDb.P("@n", name))
                    : new List<object[]>();
                // 18-Dec-2026: a form's own view (a form's Base View) that is not on the list yet - a new form whose view was made after
                // the list was built - is checked here with the list's own rules, as on a database without the list
                if (card.Count == 0 && IsFormView(db, name))
                {
                    error = OpenFromDatabase(db, dv);
                    if (error != null) return null;
                }
                else
                {
                    if (card.Count == 0 || !string.Equals(((string)card[0][0] ?? "").Trim(), "VIEW", StringComparison.OrdinalIgnoreCase))
                    {
                        error = name + " is not one of the views offered for dashboards: the views in the View Builder's list, and the views " +
                                "published from the View Builder for your company.";
                        return null;
                    }
                    if (Convert.ToBoolean(card[0][1]))
                    {
                        error = name + " is a history copy (audit, archive, log or backup), so it is not offered for dashboards.";
                        return null;
                    }
                    dv.Source = "list";
                    dv.Caption = card[0][2] is string s && s.Trim().Length > 0 ? s.Trim() : name;
                }
            }

            // the columns as the view has them today
            var cols = db.Rows("SELECT c.name, TYPE_NAME(c.system_type_id), c.scale FROM sys.columns c WHERE c.object_id = OBJECT_ID(@f) ORDER BY c.column_id",
                               DashDb.P("@f", "dbo.[" + name.Replace("]", "]]") + "]"));
            foreach (var r in cols)
            {
                var c = new DashColumn { Name = (string)r[0], SqlType = ((string)r[1] ?? "").ToLowerInvariant(), Caption = (string)r[0] };
                int scale = Convert.ToInt32(r[2]);
                switch (c.SqlType)
                {
                    case "char": case "nchar": case "varchar": case "nvarchar": c.Kind = "text"; break;
                    case "int": case "bigint": case "smallint": case "tinyint": case "bit": c.Kind = "number"; c.IsInteger = true; break;
                    case "decimal": case "numeric": c.Kind = "number"; c.IsInteger = scale == 0; c.IsMeasure = scale > 0; break;
                    case "money": case "smallmoney": case "float": case "real": c.Kind = "number"; c.IsMeasure = true; break;
                    case "date": case "datetime": case "datetime2": case "smalldatetime": case "datetimeoffset": c.Kind = "date"; break;
                    default: c.Kind = "other"; c.LeftOut = "a " + c.SqlType + " column cannot be counted"; break;
                }
                if (string.Equals(c.Name, "COMP_CODE", StringComparison.OrdinalIgnoreCase)) c.LeftOut = "the company column";
                dv.Columns.Add(c);
            }
            var compCol = dv.Columns.FirstOrDefault(c => string.Equals(c.Name, "COMP_CODE", StringComparison.OrdinalIgnoreCase));
            if (compCol == null)
            {
                error = name + " has no company column (COMP_CODE), so a dashboard could show other companies' rows. It is not offered.";
                return null;
            }
            // 53 views on the PC database have a COMP_CODE that is a number (a stand-in, not a company code): nothing in them can
            // be kept to one company (9-Dec-2026 sweep of 100 views)
            if (compCol.Kind != "text")
            {
                error = name + "'s company column (COMP_CODE) holds numbers, not company codes, so a dashboard could show other companies' rows. It is not offered.";
                return null;
            }

            // captions and sensitive marks: a published view from its design, a listed view from the list's column cards
            if (dv.Source == "published") { if (!MarkPublished(dv, connectionString, planJson, out error)) return null; }
            else if (dv.Source == "database") MarkCards(dv, DatabaseCards(db, dv), null);
            else MarkListed(db, dv);

            if (!dv.Columns.Any(c => c.Usable))
            {
                error = name + " has no columns a dashboard can count (" + string.Join("; ", dv.Columns.Where(c => !string.Equals(c.Name, "COMP_CODE", StringComparison.OrdinalIgnoreCase)).Select(c => c.Name + ": " + c.LeftOut).Take(5)) + ").";
                return null;
            }
            string[] bal = null;
            if (BalanceMarks != null) BalanceMarks.TryGetValue(dv.Name, out bal);
            else if (hasBal)
            {
                var b = db.Rows("SELECT BAL_COLS, PER_COLS, LATEST_BY" + (hasYear ? ", YEAR_FROM, YEAR_TO, UNIT_COL" : "") + " FROM dbo.AI_VIEW_BALANCE WHERE OBJ_NAME = @n", DashDb.P("@n", dv.Name));
                if (b.Count > 0) bal = b[0].Select(o => o == null ? null : Convert.ToString(o)).ToArray();
            }
            if (bal != null)
            {
                dv.Balances = Balances(dv, bal[0], bal[1], bal[2]);
                if (bal.Length >= 6) dv.Marks = YearMarks(dv, bal[3], bal[4], bal[5]);
            }
            return dv;
        }

        /// <summary>Is the view some form's own view (a Base View in the Form Builder's forms, DDM_FORMS)? 18-Dec-2026: such a view may
        /// be used before the View Builder's list has it. A database without DDM_FORMS: no.</summary>
        static bool IsFormView(DashDb db, string name)
        {
            try
            {
                return db.Rows("SELECT TOP 1 1 FROM dbo.DDM_FORMS WHERE LTRIM(RTRIM(BASE_VIEW)) = @n", DashDb.P("@n", name)).Count > 0;
            }
            catch (System.Data.SqlClient.SqlException) { return false; }
        }

        /// <summary>Tests only: the marks per view name { BAL_COLS, PER_COLS, LATEST_BY [, YEAR_FROM, YEAR_TO, UNIT_COL] } instead of the
        /// AI_VIEW_BALANCE table (the tests run before the table is on the database). null = read the table.</summary>
        public static Dictionary<string, string[]> BalanceMarks;

        /// <summary>The year and unit marks checked against the view: usable columns of the right kind only (else left out).</summary>
        static DashMarks YearMarks(DashView dv, string from, string to, string unit)
        {
            var f = dv.Col(from); var t = dv.Col(to); var u = dv.Col(unit);
            var m = new DashMarks
            {
                YearFrom = f != null && f.Kind == "date" ? f.Name : null,
                YearTo = t != null && t.Kind == "date" && f != null && t.Name != f.Name ? t.Name : null,
                Unit = u != null && u.Kind == "text" && !u.Personal ? u.Name : null
            };
            if (m.YearFrom == null) m.YearTo = null;
            return m.YearFrom == null && m.Unit == null ? null : m;
        }

        /// <summary>A view's balance marks (comma lists), checked against its columns today. The PER and BY columns must all be in the
        /// view (they are only used to find each latest record, never shown); a balance column that is not a usable number is skipped.
        /// A mark naming a column the view no longer has, or no usable balance column, gives null: the view is read as before.</summary>
        static DashBalances Balances(DashView dv, string cols, string per, string by)
        {
            Func<string, List<string>> names = s => (s ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            Func<string, DashColumn> any = n => dv.Columns.FirstOrDefault(c => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase));
            var p = names(per).Select(any).ToList();
            var o = names(by).Select(any).ToList();
            if (p.Count == 0 || o.Count == 0 || p.Any(c => c == null) || o.Any(c => c == null)) return null;
            var b = names(cols).Select(n => dv.Col(n)).Where(c => c != null && c.Kind == "number").Select(c => c.Name).ToList();
            if (b.Count == 0) return null;
            return new DashBalances { Cols = new HashSet<string>(b, StringComparer.OrdinalIgnoreCase), Per = p.Select(c => c.Name).ToList(), By = o.Select(c => c.Name).ToList() };
        }

        /// <summary>
        /// The Form Builder's View list (10-Dec-2026, the user's pick "B"): the views a dashboard may name - those published from the View
        /// Builder for this company first (with their titles), then the View Builder's list (views that are not history copies and have
        /// a text company column), by name. { ok, published:[{ name, title, desc }], list:[[name, caption, purpose]] }. Picking one still
        /// goes through Open (sensitive columns, rows), as typing did. About 4,800 names, 2 s.
        /// Pick list (14-Dec-2026, the boss's ask): the Form Builder's View box opens a pick list searched by name or description, so the
        /// list also carries each published view's description (VIEW_DESC) and the View Builder's purpose line where one was written
        /// (AI_VIEW_PURPOSE, about 90 views; "" otherwise). Either is left out on a database that does not have it yet.
        /// </summary>
        public static Newtonsoft.Json.Linq.JObject ViewChoices(DashDb db, string comp)
        {
            var pub = new Newtonsoft.Json.Linq.JArray();
            var list = new Newtonsoft.Json.Linq.JArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var has = db.Rows("SELECT CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_DEF') IS NULL THEN 0 ELSE 1 END, CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_CATALOG') IS NULL THEN 0 ELSE 1 END, " +
                              "CASE WHEN COL_LENGTH(N'dbo.AI_VIEW_DEF', N'VIEW_DESC') IS NULL THEN 0 ELSE 1 END, CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_PURPOSE') IS NULL THEN 0 ELSE 1 END", null);
            bool hasDesc = Convert.ToInt32(has[0][2]) == 1, hasPurpose = Convert.ToInt32(has[0][3]) == 1;
            if (Convert.ToInt32(has[0][0]) == 1)
                foreach (var r in db.Rows("SELECT d.VIEW_NAME, d.VIEW_TITLE, " + (hasDesc ? "d.VIEW_DESC" : "N''") + " FROM dbo.AI_VIEW_DEF d WHERE d.VIEW_STS = N'LIVE' AND d.COMP_CODE = @c " +
                                          "AND OBJECTPROPERTY(OBJECT_ID(N'dbo.' + QUOTENAME(d.VIEW_NAME)), 'IsView') = 1 ORDER BY d.VIEW_TITLE, d.VIEW_NAME", DashDb.P("@c", comp)))
                {
                    string n = Convert.ToString(r[0]).Trim();
                    if (n.Length > 0 && seen.Add(n))
                        pub.Add(new Newtonsoft.Json.Linq.JObject { ["name"] = n, ["title"] = Convert.ToString(r[1]).Trim(), ["desc"] = Convert.ToString(r[2]).Trim() });
                }
            bool listReady = ListReady(db, Convert.ToInt32(has[0][1]) == 1);
            if (!listReady) DatabaseChoices(db, seen, list);       // no View Builder list here (15-Dec-2026): the database itself
            else
                foreach (var r in db.Rows("SELECT c.OBJ_NAME, c.CAPTION, " + (hasPurpose ? "p.PURPOSE" : "N''") + " FROM dbo.AI_VIEW_CATALOG c " +
                                          (hasPurpose ? "LEFT JOIN dbo.AI_VIEW_PURPOSE p ON p.OBJ_NAME = c.OBJ_NAME " : "") +
                                          "WHERE c.OBJ_TYPE = N'VIEW' AND ISNULL(c.IS_HISTORY, 0) = 0 " +
                                          "AND OBJECTPROPERTY(OBJECT_ID(N'dbo.' + QUOTENAME(c.OBJ_NAME)), 'IsView') = 1 " +
                                          "AND EXISTS (SELECT 1 FROM sys.columns k WHERE k.object_id = OBJECT_ID(N'dbo.' + QUOTENAME(c.OBJ_NAME)) AND k.name = N'COMP_CODE' " +
                                          "AND TYPE_NAME(k.system_type_id) IN (N'nvarchar', N'varchar', N'char', N'nchar')) ORDER BY c.OBJ_NAME", null))
                {
                    string n = Convert.ToString(r[0]).Trim();
                    if (n.Length == 0 || !seen.Add(n)) continue;
                    string cap = Tidy(r[1] as string, n);
                    list.Add(new Newtonsoft.Json.Linq.JArray(n, cap == n ? "" : cap, Convert.ToString(r[2]).Trim()));
                }
            return new Newtonsoft.Json.Linq.JObject { ["ok"] = true, ["published"] = pub, ["list"] = list, ["from"] = listReady ? "list" : "database" };
        }

        /// <summary>A listed view: the column cards' captions and sensitive marks. A column without a card (added to the view after
        /// the list was built) is left out: nobody has checked it yet.</summary>
        static void MarkListed(DashDb db, DashView dv)
        {
            MarkCards(dv, db.Rows("SELECT COL_NAME, CAPTION, IS_SENSITIVE, SENS_REASON FROM dbo.AI_VIEW_CATALOG_COL WHERE OBJ_NAME = @n", DashDb.P("@n", dv.Name)),
                      "not in the View Builder's list yet, so not checked");
        }

        /// <summary>Column cards { COL_NAME, CAPTION, IS_SENSITIVE, SENS_REASON } -> captions and marks: from the list, or worked out from
        /// the database itself (DashboardNoList.DatabaseCards: every column has one). missing = why a column without a card is left out.</summary>
        static void MarkCards(DashView dv, List<object[]> cards, string missing)
        {
            var map = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in cards) map[(string)r[0]] = r;
            foreach (var c in dv.Columns.Where(x => x.Usable))
            {
                object[] r;
                if (!map.TryGetValue(c.Name, out r)) { c.LeftOut = missing ?? "not checked"; continue; }
                string mark = Mark(Convert.ToBoolean(r[2]), r[3] as string, c.Name, r[1] as string);
                if (mark == "personal") c.Personal = true;
                else if (mark.Length > 0) { c.LeftOut = mark; continue; }
                c.Caption = Tidy(r[1] as string, c.Name);
            }
        }

        /// <summary>A published view: its design says where each column comes from. A plain column has its source column's mark; the
        /// description of a code (CODE_DESC) and a total of columns (SUM_OF, SUM_WHERE) carry the same information as their source, so
        /// they share its mark. Other calculations make a new value (age from a birth date, a band, a flag) and are not marked.
        /// A design that cannot be read leaves nothing to check against, so the view is refused.</summary>
        static bool MarkPublished(DashView dv, string connectionString, string planJson, out string error)
        {
            error = null;
            string perr;
            var plan = ViewPlan.Parse(planJson, out perr);
            ViewSql v = plan == null ? null : ViewSqlBuilder.Build(plan, new ViewCatalog(connectionString));
            if (v == null || !v.Ok)
            {
                error = "The design of " + dv.Name + " could not be read, so its sensitive columns cannot be checked. Open it in the View Builder and publish it again.";
                return false;
            }
            var cat = new ViewCatalog(connectionString);
            var marks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // view column -> reason, "" = not sensitive
            Func<string, string> sourceMark = null;
            sourceMark = reference =>
            {
                string rf = (reference ?? "").Trim();
                int dot = rf.IndexOf('.');
                if (dot > 0)
                {
                    var cc = cat.Column(rf.Substring(0, dot), rf.Substring(dot + 1));
                    if (cc == null) return "its source " + rf + " is not in the View Builder's list";
                    return Mark(cc.IsSensitive, cc.SensitiveReason, cc.Name, cc.Caption);
                }
                string m;
                return marks.TryGetValue(rf, out m) ? m : "";
            };
            for (int pass = 0; pass < 2; pass++)            // twice: a calculation may refer to a later column by its name
                foreach (var bc in v.Columns)
                {
                    string mark;
                    if (bc.Calc == null)
                    {
                        var cc = cat.Column(bc.Table, bc.Column);
                        mark = cc == null ? "its source " + bc.Table + "." + bc.Column + " is not in the View Builder's list"
                             : Mark(cc.IsSensitive, cc.SensitiveReason, cc.Name, cc.Caption, bc.Alias);
                    }
                    else if (bc.Calc.Kind == "CODE_DESC" || bc.Calc.Kind == "SUM_WHERE")
                        mark = sourceMark(bc.Calc.Of);
                    else if (bc.Calc.Kind == "SUM_OF")
                        mark = bc.Calc.Add.Concat(bc.Calc.Subtract).Select(sourceMark).FirstOrDefault(x => x.Length > 0) ?? "";
                    else mark = "";
                    if (bc.Calc != null && bc.Calc.Kind != "CODE_DESC" && mark == "personal") mark = "sensitive: personal";   // a total worked out from a personal column is not shown
                    marks[bc.Alias] = mark;
                }
            foreach (var c in dv.Columns.Where(x => x.Usable))
            {
                var bc = v.Columns.FirstOrDefault(x => string.Equals(x.Alias, c.Name, StringComparison.OrdinalIgnoreCase));
                if (bc == null) { c.LeftOut = "not in the view's design, so not checked"; continue; }
                string mark = marks[bc.Alias];
                if (mark == "personal") c.Personal = true;
                else if (mark.Length > 0) { c.LeftOut = mark; continue; }
                if (!string.IsNullOrWhiteSpace(bc.Caption)) c.Caption = bc.Caption.Trim();
            }
            return true;
        }

        /// <summary>A list caption as people read it: "EMPLOYEE NAME" -> "Employee Name"; none -> the column name.</summary>
        static string Tidy(string caption, string name)
        {
            string s = (caption ?? "").Trim();
            if (s.Length == 0) return name;
            if (s.Any(char.IsLetter) && s == s.ToUpperInvariant() && s.Contains(" "))
                s = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());
            return s;
        }

        static string Short(string s) { return s.Length > 40 ? s.Substring(0, 40) + "..." : s; }
    }

    /// <summary>
    /// The one place the dashboard runs SQL. It only reads: every statement must be one SELECT (no ";"), values are always
    /// parameters, names come from the view's own columns in [brackets]. Each statement has a time limit.
    /// </summary>
    public sealed class DashDb : IDisposable
    {
        readonly SqlConnection _cn;
        /// <summary>Seconds the whole dashboard may take: each statement gets what is left (at least 1 second).</summary>
        public int Timeout = 30;
        readonly DateTime _start = DateTime.UtcNow;
        /// <summary>Statements run, and every statement's text (for the tests).</summary>
        public int Queries;
        public List<string> Log;
        /// <summary>Milliseconds of each statement in Log (tests).</summary>
        public List<long> LogMs;

        public DashDb(string connectionString) { _cn = new SqlConnection(connectionString); _cn.Open(); }
        /// <summary>Which database this is (server and name): what a cache of its dictionary is kept under (DashboardNoList).</summary>
        public string Key { get { return _cn.DataSource + "|" + _cn.Database; } }
        public void Dispose() { _cn.Dispose(); }

        /// <summary>Parameters from name/value pairs: P("@n", "X", "@c", "SDA").</summary>
        public static Dictionary<string, object> P(params object[] nameValue)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < nameValue.Length; i += 2) d[(string)nameValue[i]] = nameValue[i + 1];
            return d;
        }

        public List<object[]> Rows(string sql, IDictionary<string, object> ps)
        {
            string t = (sql ?? "").TrimStart();
            if (!t.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) || sql.IndexOf(';') >= 0)
                throw new InvalidOperationException("The dashboard only reads: a statement that is not one SELECT was refused.");
            Queries++;
            if (Log != null) Log.Add(sql);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var list = new List<object[]>();
            int left = Math.Max(1, (int)Math.Ceiling(Timeout - (DateTime.UtcNow - _start).TotalSeconds));
            using (var cmd = new SqlCommand(sql, _cn) { CommandTimeout = left })
            {
                if (ps != null)
                    foreach (var kv in ps)
                    {
                        var p = cmd.Parameters.Add(kv.Key, TypeOf(kv.Value));
                        if (kv.Value is string) p.Size = 4000;
                        p.Value = kv.Value ?? DBNull.Value;
                    }
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                    {
                        var row = new object[rd.FieldCount];
                        rd.GetValues(row);
                        for (int i = 0; i < row.Length; i++) if (row[i] is DBNull) row[i] = null;
                        list.Add(row);
                    }
            }
            if (Log != null) { if (LogMs == null) LogMs = new List<long>(); LogMs.Add(sw.ElapsedMilliseconds); }
            return list;
        }

        static SqlDbType TypeOf(object v)
        {
            if (v is DateTime) return SqlDbType.DateTime2;
            if (v is double || v is float || v is decimal) return SqlDbType.Float;
            if (v is int || v is long) return SqlDbType.BigInt;
            return SqlDbType.NVarChar;
        }
    }

    /// <summary>The SQL pieces every query shares. Labels are exact (binary): "Male" and "MALE" stay apart, as in the prototype.</summary>
    internal static class DashSql
    {
        public const string Blank = "(Blank)";
        const string Bin = " COLLATE Latin1_General_BIN2";

        public static string Q(string name) { return "[" + name.Replace("]", "]]") + "]"; }

        /// <summary>The copy's record number (DashboardPicker.Copy): breaks a tie between two "latest" records (Cols).</summary>
        public const string RowId = "[dash_rid]";

        /// <summary>What every count reads: the copy, else the view - with its marked balances on the latest records only (Cols).</summary>
        public static string From(DashView v) { return From(v, null, null); }

        /// <summary>The same, with a chart's own conditions applied BEFORE each balance's latest record is found (pre: "in force in
        /// 2025" -> each one's latest record in 2025, not the latest of all), and one latest record per period too (part: a line of
        /// balances). The copy holds the raw figures (CopyCols), so either way the latest record is found here. "Make my own chart",
        /// 14-Dec-2026. A view without marked balances is read as it is (the conditions stay in the WHERE).</summary>
        public static string From(DashView v, string pre, string part)
        {
            string src = v.Copy ?? "dbo." + Q(v.Name);
            if (v.Balances == null) return src;
            return "(SELECT " + Cols(v, part) + " FROM " + src + (string.IsNullOrEmpty(pre) ? "" : " WHERE " + pre) + ") AS [dash_v]";
        }

        /// <summary>The company column and the usable columns, as every count sees them. A marked balance column keeps its value on the
        /// latest record of each PER (newest by BY, per company; and per period when part is given) and is NULL on the older ones (see
        /// DashBalances).</summary>
        public static string Cols(DashView v, string part = null)
        {
            var b = v.Balances;
            // Two records can tie on BY (the leave view: 25 people have two records with the same date, serial and line but a different
            // Leave Scheme). On the copy its record number (RowId, given once when it is made) decides, so every count picks the same
            // one: this runs again in each count, and an open tie made a chart's bars change a little between clicks. (Sorting by every
            // other column instead made the leave view stop at 30 seconds.) The view itself, when there is no copy, is read as before.
            string ties = b != null && v.Copy != null ? ", " + RowId : "";
            string latest = b == null ? null
                : "ROW_NUMBER() OVER (PARTITION BY [COMP_CODE], " + string.Join(", ", b.Per.Select(Q)) + (part != null ? ", " + part : "") +
                  " ORDER BY " + string.Join(", ", b.By.Select(c => Q(c) + " DESC")) + ties + ")";
            var list = new List<string> { "[COMP_CODE]" };
            foreach (var c in v.Columns.Where(x => x.Usable))
                list.Add(latest != null && b.Cols.Contains(c.Name) ? "CASE WHEN " + latest + " = 1 THEN " + Q(c.Name) + " END AS " + Q(c.Name) : Q(c.Name));
            return string.Join(", ", list);
        }

        /// <summary>What the copy keeps (DashboardPicker.Copy): the company column, the usable columns as they are, and the columns that
        /// find each balance's latest record (PER, BY: they may not be usable themselves). From() finds the latest records on it.</summary>
        public static string CopyCols(DashView v)
        {
            var names = new List<string> { "COMP_CODE" };
            names.AddRange(v.Columns.Where(x => x.Usable).Select(c => c.Name));
            if (v.Balances != null) names.AddRange(v.Balances.Per.Concat(v.Balances.By));
            return string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase).Select(Q));
        }

        /// <summary>The dashboard's note when a box or chart on it uses a marked balance, so the reader knows why the total is smaller
        /// than adding every record; null otherwise.</summary>
        public static string BalanceNote(DashView v, DashCard card)
        {
            if (v.Balances == null || card == null) return null;
            var used = new List<string>();
            foreach (var x in card.Boxes) if (x.Agg == "sum" || x.Agg == "avg" || x.Agg == "top") used.Add(x.Col);
            foreach (var x in card.Charts)
            {
                if (x.Agg == "sum" || x.Agg == "avg") used.Add(x.ValCol);
                if (x.Type == "num") used.Add(x.By);
                used.AddRange(x.Bands);
            }
            var caps = used.Where(n => n != null && v.Balances.Cols.Contains(n) && v.Col(n) != null).Distinct(StringComparer.OrdinalIgnoreCase)
                           .Select(n => v.Col(n).Caption).ToList();
            if (caps.Count == 0) return null;
            var per = v.Balances.Per.Select(n => { var c = v.Columns.FirstOrDefault(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase)); return c != null && c.Usable ? c.Caption : n; });
            return (caps.Count == 1 ? caps[0] + " is a balance" : string.Join(", ", caps) + " are balances") +
                   ": counted once from the latest record per " + string.Join(" and ", per) + ", not added up over every record.";
        }

        /// <summary>One value as trimmed text, NULL when blank: a number as people write it (1, 1.5 - not 1.00).</summary>
        public static string T(DashColumn c)
        {
            string q = Q(c.Name);
            if (c.Kind == "text") return "NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(4000), " + q + ")" + Bin + ")), N'')";
            if (c.SqlType == "bit" || c.IsInteger) return "CONVERT(nvarchar(40), " + q + ")" + Bin;
            if (c.Kind != "number") return "CONVERT(nvarchar(40), " + q + ", 126)" + Bin;
            string dec = c.SqlType == "float" || c.SqlType == "real" ? "CONVERT(decimal(38,10), " + q + ")" : q;
            string s = "CONVERT(nvarchar(60), " + dec + ")";
            // 1.50 -> 1.5 (trailing zeros and a trailing point off)
            string trim = "REPLACE(RTRIM(REPLACE(REPLACE(RTRIM(REPLACE(" + s + ", N'0', N' ')), N' ', N'0'), N'.', N' ')), N' ', N'.')";
            return "(CASE WHEN " + q + " IS NULL THEN NULL WHEN " + q + " = FLOOR(" + q + ") THEN CONVERT(nvarchar(40), CONVERT(decimal(38,0), " + q + ")) ELSE " + trim + " END)" + Bin;
        }

        /// <summary>The label a chart shows: the value, else (a description) its code, else "(Blank)".</summary>
        public static string L(DashColumn c, DashColumn fill)
        {
            return "COALESCE(" + T(c) + (fill != null ? ", " + T(fill) : "") + ", N'" + Blank + "'" + Bin + ")";
        }

        /// <summary>A number with empty counted as 0, as a float.</summary>
        public static string Num0(DashColumn c) { return "ISNULL(CONVERT(float, " + Q(c.Name) + "), 0)"; }
        public static string Num(DashColumn c) { return "CONVERT(float, " + Q(c.Name) + ")"; }
    }
}

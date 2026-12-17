using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.ViewBuilder
{
    /// <summary>
    /// A calculated column (7-Dec-2026, View Builder step 2). The AI picks one kind from a short menu and names the columns it
    /// uses; the PROGRAM writes the SQL. The AI never writes an expression, so nothing it writes runs as SQL: names are checked
    /// against the catalogue, numbers are parsed, every text value is a parameter.
    ///   YEARS_BETWEEN  from, to ("TABLE.COLUMN" or "TODAY"), toElseToday, decimals (0 = completed years, as an age; 1-2 = decimal years)
    ///   DAYS_BETWEEN   from, to (days left = from TODAY to the date; negative = already past)
    ///   BAND           of (a number column, or the alias of an earlier calculated column), bands [{below, label} ..., {label}], empty
    ///   FLAG           when [{col, op, value}], match all|any  -> 1 or 0
    ///   YEAR_MONTH     of (a date) or year + month (number columns) -> 'yyyy-MM'
    ///   SUM_WHERE      of (a number column), when, match -> the total of only the rows that match (a measure: the view totals)
    ///   COUNT_WHERE    when, match -> how many rows match (a measure)
    ///   CODE_DESC      of (a code column), list (a code list in SV_MF_DEFA, e.g. MF-SEX) -> the code's description
    ///   SUM_OF         add [...], subtract [...] (number columns, or earlier calculated columns), decimals, emptyAsZero (default true)
    ///                  -> a sum: balance = entitled + brought forward + adjustment - taken (7-Dec-2026: "sums" on the menu; no x or /)
    /// In the plan a calculated column is a column with "calc": {"calc":"YEARS_BETWEEN","from":"SV_EMPE_PROFILE.BIRTH_DATE","to":"TODAY",
    /// "decimals":0,"alias":"AGE","caption":"Age"}.
    /// </summary>
    public sealed class ViewCalc
    {
        public string Kind = "";
        public string From = "", To = "", Of = "", Year = "", Month = "", List = "";
        public string Empty;
        public bool ToElseToday, MatchAny;
        public int Decimals;
        /// <summary>"decimals" was given (SUM_OF rounds only when asked).</summary>
        public bool HasDecimals;
        public List<CalcBand> Bands = new List<CalcBand>();
        public List<CalcCond> When = new List<CalcCond>();
        /// <summary>SUM_OF: the columns added and the columns taken off.</summary>
        public List<string> Add = new List<string>(), Subtract = new List<string>();
        /// <summary>SUM_OF: an empty value counts as 0 (an adjustment never made is 0); false = any empty term leaves the sum empty.</summary>
        public bool EmptyAsZero = true;

        public static readonly string[] Kinds = { "YEARS_BETWEEN", "DAYS_BETWEEN", "BAND", "FLAG", "YEAR_MONTH", "SUM_WHERE", "COUNT_WHERE", "CODE_DESC", "SUM_OF" };

        /// <summary>A total of some rows: the view becomes a totals view, like a column with "agg".</summary>
        public bool IsMeasure { get { return Kind == "SUM_WHERE" || Kind == "COUNT_WHERE"; } }

        /// <summary>The calc fields of one plan column (the column has "calc"), or null.</summary>
        public static ViewCalc Parse(JObject c)
        {
            if (c == null || c["calc"] == null || c["calc"].Type == JTokenType.Null) return null;
            var k = new ViewCalc
            {
                Kind = Regex.Replace(c["calc"].ToString().Trim().ToUpperInvariant(), @"[\s\-]+", "_"),
                From = Str(c["from"]), To = Str(c["to"]), Of = Str(c["of"]), Year = Str(c["year"]), Month = Str(c["month"]), List = Str(c["list"]),
                Empty = c["empty"] == null || c["empty"].Type == JTokenType.Null ? null : c["empty"].ToString(),
                ToElseToday = Bool(c["toElseToday"]),
                MatchAny = string.Equals(Str(c["match"]), "any", StringComparison.OrdinalIgnoreCase)
            };
            int d;
            if (c["decimals"] != null && int.TryParse(c["decimals"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out d)) { k.Decimals = d; k.HasDecimals = true; }
            foreach (var t in c["add"] as JArray ?? new JArray()) if (Str(t).Length > 0) k.Add.Add(Str(t));
            foreach (var t in c["subtract"] as JArray ?? new JArray()) if (Str(t).Length > 0) k.Subtract.Add(Str(t));
            if (c["emptyAsZero"] != null && c["emptyAsZero"].Type != JTokenType.Null) k.EmptyAsZero = Bool(c["emptyAsZero"]);
            foreach (var b in c["bands"] as JArray ?? new JArray())
            {
                var bo = b as JObject;
                if (bo == null) continue;
                decimal below;
                k.Bands.Add(new CalcBand
                {
                    Below = bo["below"] != null && bo["below"].Type != JTokenType.Null && decimal.TryParse(bo["below"].ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out below) ? (decimal?)below : null,
                    BelowText = bo["below"] == null || bo["below"].Type == JTokenType.Null ? null : bo["below"].ToString(),
                    Label = Str(bo["label"])
                });
            }
            foreach (var w in c["when"] as JArray ?? new JArray())
            {
                var wo = w as JObject;
                if (wo == null) continue;
                k.When.Add(new CalcCond
                {
                    Col = Str(wo["col"] ?? wo["column"]),
                    Op = Regex.Replace(Str(wo["op"]).ToUpperInvariant(), @"\s+", " "),
                    Value = wo["value"] == null || wo["value"].Type == JTokenType.Null ? "" : wo["value"].ToString()
                });
            }
            return k;
        }

        /// <summary>Writes the calc fields into a plan column (ViewPlan.ToJson).</summary>
        public void WriteTo(JObject o)
        {
            o["calc"] = Kind;
            if (From.Length > 0) o["from"] = From;
            if (To.Length > 0) o["to"] = To;
            if (ToElseToday) o["toElseToday"] = true;
            if (Kind == "YEARS_BETWEEN" || (Kind == "SUM_OF" && HasDecimals)) o["decimals"] = Decimals;
            if (Add.Count > 0) o["add"] = new JArray(Add.Cast<object>().ToArray());
            if (Subtract.Count > 0) o["subtract"] = new JArray(Subtract.Cast<object>().ToArray());
            if (Kind == "SUM_OF" && !EmptyAsZero) o["emptyAsZero"] = false;
            if (Of.Length > 0) o["of"] = Of;
            if (Year.Length > 0) o["year"] = Year;
            if (Month.Length > 0) o["month"] = Month;
            if (Bands.Count > 0)
            {
                var arr = new JArray();
                foreach (var b in Bands)
                {
                    var bo = new JObject();
                    if (b.Below.HasValue) bo["below"] = b.Below.Value;
                    bo["label"] = b.Label;
                    arr.Add(bo);
                }
                o["bands"] = arr;
            }
            if (Empty != null) o["empty"] = Empty;
            if (When.Count > 0)
            {
                var arr = new JArray();
                foreach (var w in When)
                {
                    var wo = new JObject { ["col"] = w.Col, ["op"] = w.Op };
                    if (!string.IsNullOrEmpty(w.Value)) wo["value"] = w.Value;
                    arr.Add(wo);
                }
                o["when"] = arr;
                o["match"] = MatchAny ? "any" : "all";
            }
            if (List.Length > 0) o["list"] = List;
        }

        /// <summary>What the calculation is, without its name: the same calculation twice is a copy (ViewSqlBuilder.Twice).</summary>
        public string Key()
        {
            var o = new JObject();
            WriteTo(o);
            return o.ToString(Newtonsoft.Json.Formatting.None).ToUpperInvariant();
        }

        static string Str(JToken t) { return t == null || t.Type == JTokenType.Null ? "" : t.ToString().Trim(); }
        static bool Bool(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return false;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            string s = t.ToString().Trim();
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "yes", StringComparison.OrdinalIgnoreCase);
        }
    }

    public sealed class CalcBand { public decimal? Below; public string BelowText; public string Label = ""; }
    public sealed class CalcCond { public string Col = "", Op = "", Value = ""; }

    /// <summary>What the builder needs from the plan around a calculated column (ViewSqlBuilder.Build fills it).</summary>
    internal sealed class CalcScope
    {
        public ViewCatalog Catalog;
        public ViewSql Result;
        public List<string> Tables;                          // the plan's tables, canonical names
        public Func<string, string> AliasOf;                 // table -> A, B, C...
        public Func<object, string> Param;                   // a value -> its parameter name (@P3)
        /// <summary>Earlier row-level calculated columns by alias: BAND "of" and FLAG conditions may use them.</summary>
        public Dictionary<string, ViewColumn> Earlier = new Dictionary<string, ViewColumn>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The code-description joins (LEFT JOIN dbo.SV_MF_DEFA K1 ...), added after the plan's joins.</summary>
        public List<string> ExtraJoins = new List<string>();
        /// <summary>The table whose values the current SUM_WHERE adds up ("of"); set by the builder before each calculated column. Its rows
        /// are checked for repeats in the join (7-Dec-2026). A COUNT_WHERE counts the joined rows themselves, like COUNT(*): not checked.</summary>
        public List<string> Summed = new List<string>();
        /// <summary>What the current BAND or YEAR_MONTH (of a date) groups its rows by (A.EMPE_AGE), else null; set by ViewCalcSql.Build.
        /// The builder refuses that same value as a plain group column beside it in a totals view (16-Dec-2026).</summary>
        public string LastInput;
    }

    /// <summary>Writes the SQL of a calculated column. Every problem goes to the plan's errors, in words the AI and a person follow.</summary>
    internal static class ViewCalcSql
    {
        sealed class In
        {
            public string Sql;          // A.BIRTH_DATE, CAST(GETDATE() AS DATE), or an earlier calc's expression
            public string Type;         // the catalogue's type, or DATE / INT / DECIMAL / NVARCHAR for TODAY and calcs
            public string Words;        // in plain words: the column's caption
            public CatalogColumn Card;  // null for TODAY and calcs
            public string Table;
            public bool Measure;        // an earlier calculated column that is a total (SUM_WHERE, COUNT_WHERE, a SUM_OF of totals)
            public string Raw;          // what a plain column of the view would read: A.EMPE_AGE, or an earlier calc's expression
        }

        static readonly Dictionary<string, int> Weekdays = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            // days since Monday 1 Jan 1900, modulo 7: the same whatever SET DATEFIRST says
            { "MON", 0 }, { "MONDAY", 0 }, { "TUE", 1 }, { "TUESDAY", 1 }, { "WED", 2 }, { "WEDNESDAY", 2 }, { "THU", 3 }, { "THURSDAY", 3 },
            { "FRI", 4 }, { "FRIDAY", 4 }, { "SAT", 5 }, { "SATURDAY", 5 }, { "SUN", 6 }, { "SUNDAY", 6 }
        };
        static readonly HashSet<string> CondOps = new HashSet<string>
        {
            "=", "<>", "!=", ">", "<", ">=", "<=", "IN", "NOT IN", "LIKE", "NOT LIKE", "IS NULL", "IS NOT NULL",
            "BEFORE TODAY", "AFTER TODAY", "TODAY OR BEFORE", "TODAY OR AFTER", "WEEKDAY"
        };
        static readonly Regex CodeListName = new Regex(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,59}$", RegexOptions.Compiled);
        const string Today = "CAST(GETDATE() AS DATE)";

        /// <summary>The column's SQL expression (no alias), its type, its meaning in plain words and whether it is a total; false when refused.</summary>
        public static bool Build(ViewColumn col, CalcScope s, out string expr, out string type, out string words, out bool measure)
        {
            expr = type = words = null;
            measure = col.Calc.Kind == "SUM_WHERE" || col.Calc.Kind == "COUNT_WHERE";
            var k = col.Calc;
            string name = string.IsNullOrWhiteSpace(col.WantAlias) ? k.Kind : col.WantAlias;
            Func<string, bool> fail = m => { s.Result.Errors.Add("Calculated column " + name + ": " + m); return false; };
            if (!ViewCalc.Kinds.Contains(k.Kind))
                return fail("\"" + k.Kind + "\" is not on the menu (YEARS_BETWEEN, DAYS_BETWEEN, BAND, FLAG, YEAR_MONTH, SUM_WHERE, COUNT_WHERE, CODE_DESC, SUM_OF). " +
                            "Other calculations (a ratio or percentage, a date moved by N days...) cannot be made.");

            In a, b;
            switch (k.Kind)
            {
                case "YEARS_BETWEEN":
                case "DAYS_BETWEEN":
                {
                    if (!DateIn(k.From, "from", name, s, out a) || !DateIn(k.To, "to", name, s, out b)) return false;
                    if (a.Card == null && b.Card == null) return fail("\"from\" and \"to\" cannot both be TODAY.");
                    // the same column twice is always 0 (16-Dec-2026: an age from BIRTH_DATE to BIRTH_DATE came out 0 for everyone)
                    if (a.Card != null && b.Card != null && string.Equals(a.Sql, b.Sql, StringComparison.OrdinalIgnoreCase))
                        return fail("\"from\" and \"to\" are the same column (" + a.Words + "), so the result is always 0. For an age or years of service up to today, set \"to\": \"TODAY\".");
                    string f = a.Sql, t = b.Sql;
                    if (k.ToElseToday)
                    {
                        if (b.Card == null) return fail("toElseToday needs \"to\" to be a date column (today is used when it is empty).");
                        t = "ISNULL(" + b.Sql + ", " + Today + ")";
                    }
                    string toWords = b.Words + (k.ToElseToday ? " (today when empty)" : "");
                    if (k.Kind == "DAYS_BETWEEN")
                    {
                        expr = "DATEDIFF(DAY, " + f + ", " + t + ")";
                        type = "INT";
                        words = "days from " + a.Words + " to " + toWords + (a.Card == null ? " (negative = already past)" : "");
                        return true;
                    }
                    if (k.Decimals < 0 || k.Decimals > 2) return fail("\"decimals\" is 0 (completed years, as an age), 1 or 2.");
                    if (k.Decimals == 0)
                    {
                        // completed years: a birthday or anniversary later in the year has not been reached yet
                        expr = "DATEDIFF(YEAR, " + f + ", " + t + ") - CASE WHEN DATEADD(YEAR, DATEDIFF(YEAR, " + f + ", " + t + "), " + f + ") > " + t + " THEN 1 ELSE 0 END";
                        type = "INT";
                        words = "completed years from " + a.Words + " to " + toWords;
                    }
                    else
                    {
                        expr = "CAST(ROUND(DATEDIFF(DAY, " + f + ", " + t + ") / 365.25, " + k.Decimals + ") AS DECIMAL(9, " + k.Decimals + "))";
                        type = "DECIMAL";
                        words = "years from " + a.Words + " to " + toWords + ", " + k.Decimals + " decimal" + (k.Decimals == 1 ? "" : "s");
                    }
                    return true;
                }

                case "BAND":
                {
                    if (!AnyIn(k.Of, "of", name, s, true, out a)) return false;
                    if (a.Measure) return fail("a band of a total (" + a.Words + ") cannot be made: band a value of each row.");
                    if (!IsNum(a.Type)) return fail("BAND needs a number (\"of\" is " + a.Words + ", " + a.Type.ToLowerInvariant() + "): band an age, a number of days or an amount.");
                    if (k.Bands.Count < 2 || k.Bands.Count > 12) return fail("give 2 to 12 bands, e.g. [{\"below\":25,\"label\":\"1. <25\"},{\"below\":35,\"label\":\"2. 25-34\"},{\"label\":\"3. 35+\"}].");
                    // an empty value gets the "empty" label, or stays empty - never the last band (a CASE would otherwise put it there)
                    var sb = new StringBuilder("CASE WHEN ").Append(a.Sql).Append(" IS NULL THEN ").Append(k.Empty != null ? s.Param(Label(k.Empty)) : "NULL");
                    decimal? last = null;
                    for (int i = 0; i < k.Bands.Count; i++)
                    {
                        var band = k.Bands[i];
                        if (string.IsNullOrWhiteSpace(band.Label) || band.Label.Length > 60) return fail("every band needs a label of up to 60 characters.");
                        bool isLast = i == k.Bands.Count - 1;
                        if (isLast)
                        {
                            if (band.Below.HasValue) return fail("the last band has no \"below\": it takes every value from " + Num(band.Below.Value) + " up.");
                            sb.Append(" ELSE ").Append(s.Param(Label(band.Label)));
                            break;
                        }
                        if (!band.Below.HasValue) return fail("band \"" + band.Label + "\" needs \"below\" as a number (only the last band has none)" + (band.BelowText != null ? ", not \"" + band.BelowText + "\"" : "") + ".");
                        if (last.HasValue && band.Below.Value <= last.Value) return fail("the \"below\" limits must go up (" + Num(last.Value) + " then " + Num(band.Below.Value) + ").");
                        last = band.Below;
                        sb.Append(" WHEN ").Append(a.Sql).Append(" < ").Append(Num(band.Below.Value)).Append(" THEN ").Append(s.Param(Label(band.Label)));
                    }
                    sb.Append(" END");
                    expr = sb.ToString();
                    type = "NVARCHAR";
                    s.LastInput = a.Raw;
                    words = a.Words + " in bands: " + string.Join(", ", k.Bands.Select(x => x.Label)) + (k.Empty != null ? " (empty: " + k.Empty + ")" : "");
                    return true;
                }

                case "FLAG":
                {
                    string cond, condWords;
                    if (!Conditions(k, name, s, true, out cond, out condWords)) return false;
                    expr = "CASE WHEN " + cond + " THEN 1 ELSE 0 END";
                    type = "INT";
                    words = "1 when " + condWords + ", else 0";
                    return true;
                }

                case "YEAR_MONTH":
                {
                    if (k.Of.Length > 0)
                    {
                        if (!DateIn(k.Of, "of", name, s, out a)) return false;
                        if (a.Card == null) return fail("\"of\" is a date column, not TODAY.");
                        expr = "CONVERT(CHAR(7), " + a.Sql + ", 120)";
                        s.LastInput = a.Raw;
                        words = "year and month of " + a.Words + " (yyyy-MM)";
                    }
                    else
                    {
                        if (!ColIn(k.Year, "year", name, s, false, out a) || !ColIn(k.Month, "month", name, s, false, out b)) return false;
                        if (!IsNum(a.Type) || !IsNum(b.Type)) return fail("\"year\" and \"month\" are number columns (PAY_YR, PAY_MTH); for a date give \"of\".");
                        expr = "CAST(CAST(" + a.Sql + " AS INT) AS CHAR(4)) + '-' + RIGHT('0' + CAST(CAST(" + b.Sql + " AS INT) AS VARCHAR(2)), 2)";
                        words = "year and month from " + a.Words + " and " + b.Words + " (yyyy-MM)";
                    }
                    type = "NVARCHAR";
                    return true;
                }

                case "SUM_WHERE":
                case "COUNT_WHERE":
                {
                    string cond, condWords;
                    if (!Conditions(k, name, s, false, out cond, out condWords)) return false;
                    if (k.Kind == "COUNT_WHERE")
                    {
                        expr = "COUNT(CASE WHEN " + cond + " THEN 1 END)";
                        type = "INT";
                        words = "number of rows where " + condWords;
                        return true;
                    }
                    if (!ColIn(k.Of, "of", name, s, false, out a)) return false;
                    if (!IsNum(a.Type)) return fail("SUM_WHERE needs a number column (\"of\" is " + a.Words + ", " + a.Type.ToLowerInvariant() + ").");
                    if (a.Table != null && s.Summed != null) s.Summed.Add(a.Table);
                    expr = "SUM(CASE WHEN " + cond + " THEN " + a.Sql + " END)";
                    type = "DECIMAL";
                    words = "total of " + a.Words + " where " + condWords;
                    return true;
                }

                case "SUM_OF":
                {
                    // a sum (7-Dec-2026): columns added and taken off - of each row, or of totals (all terms the same kind)
                    int terms = k.Add.Count + k.Subtract.Count;
                    if (k.Add.Count == 0 || terms < 2 || terms > 12)
                        return fail("give \"add\" (at least one) and \"subtract\" (any): 2 to 12 number columns in all, e.g. {\"add\":[\"T.ENTITLED\",\"T.BROUGHT_FWD\"],\"subtract\":[\"T.TAKEN\"]}.");
                    if (k.HasDecimals && (k.Decimals < 0 || k.Decimals > 4)) return fail("\"decimals\" is 0 to 4.");
                    var sum = new StringBuilder();
                    var said = new StringBuilder();
                    bool? totals = null;
                    foreach (var item in k.Add.Select(x => new { Ref = x, Minus = false }).Concat(k.Subtract.Select(x => new { Ref = x, Minus = true })))
                    {
                        In t;
                        if (!ColIn(item.Ref, item.Minus ? "subtract" : "add", name, s, true, true, out t)) return false;
                        if (!IsNum(t.Type)) return fail(t.Words + " is not a number (" + (t.Type ?? "").ToLowerInvariant() + "): only numbers can be added up.");
                        if (totals.HasValue && totals.Value != t.Measure) return fail("add totals to totals, or columns of each row to each other - not both (" + t.Words + ").");
                        totals = t.Measure;
                        string term = k.EmptyAsZero ? "ISNULL(" + t.Sql + ", 0)" : t.Sql;
                        if (sum.Length == 0) { sum.Append(item.Minus ? "- " : "").Append(term); said.Append(item.Minus ? "minus " : "").Append(t.Words); }
                        else { sum.Append(item.Minus ? " - " : " + ").Append(term); said.Append(item.Minus ? " - " : " + ").Append(t.Words); }
                    }
                    expr = k.HasDecimals ? "CAST(ROUND(" + sum + ", " + k.Decimals + ") AS DECIMAL(18, " + k.Decimals + "))" : "(" + sum + ")";
                    type = "DECIMAL";
                    measure = totals == true;
                    words = said + (k.EmptyAsZero ? " (an empty value counts as 0)" : "") + (k.HasDecimals ? ", " + k.Decimals + " decimal" + (k.Decimals == 1 ? "" : "s") : "");
                    return true;
                }

                case "CODE_DESC":
                {
                    if (!ColIn(k.Of, "of", name, s, false, out a)) return false;
                    if (!CodeListName.IsMatch(k.List ?? "")) return fail("\"list\" is the name of a code list (FIELD_NAME of SV_MF_DEFA, e.g. MF-SEX): look it up with CodeList.");
                    if (!s.Catalog.CodeListExists(k.List)) return fail("there is no code list \"" + k.List + "\" in SV_MF_DEFA: look the name up with CodeList.");
                    if (s.Catalog.Column(a.Table, "COMP_CODE") == null) return fail(a.Table + " has no COMP_CODE, so its codes cannot be looked up per company.");
                    string ka = "K" + (s.ExtraJoins.Count + 1);
                    string tableAlias = a.Sql.Substring(0, a.Sql.IndexOf('.'));
                    // one row per company, list and code in SV_MF_DEFA (checked 7-Dec-2026: 97,296 rows, all unique), so the LEFT JOIN never adds rows
                    s.ExtraJoins.Add("LEFT JOIN dbo.SV_MF_DEFA " + ka + " ON " + ka + ".COMP_CODE = " + tableAlias + ".COMP_CODE AND " + ka + ".FIELD_NAME = " + s.Param(k.List) +
                                     " AND " + ka + ".TYPE_CODE = CAST(" + a.Sql + " AS NVARCHAR(60))");
                    expr = ka + ".TYPE_DESC";
                    type = "NVARCHAR";
                    words = "description of " + a.Words + " from the code list " + k.List;
                    return true;
                }
            }
            return fail("unknown kind.");
        }

        // ---------------------------------------------------------------- inputs

        /// <summary>"TABLE.COLUMN" (or a column name that only one of the plan's tables has); with allowCalc, the alias of an earlier
        /// row-level calculated column.</summary>
        static bool ColIn(string reference, string field, string name, CalcScope s, bool allowCalc, bool record, out In r)
        {
            r = null;
            string refText = (reference ?? "").Trim();
            if (refText.Length == 0) { s.Result.Errors.Add("Calculated column " + name + ": \"" + field + "\" is missing (TABLE.COLUMN)."); return false; }
            if (allowCalc && refText.IndexOf('.') < 0)
            {
                ViewColumn earlier;
                if (s.Earlier.TryGetValue(refText, out earlier))
                {
                    r = new In { Sql = "(" + earlier.Expr + ")", Type = earlier.CalcType ?? "NVARCHAR", Words = earlier.Alias, Measure = earlier.IsMeasure, Raw = earlier.Expr };
                    return true;
                }
            }
            var m = Regex.Match(refText, @"^(?:dbo\.)?([A-Za-z_][A-Za-z0-9_]*)\.([A-Za-z_][A-Za-z0-9_]*)$");
            string table = null, column;
            if (m.Success)
            {
                table = s.Tables.FirstOrDefault(t => string.Equals(t, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                // the letter the SQL card shows for a table (A.CMMC_DATE) means that table
                string letter = m.Groups[1].Value.ToUpperInvariant();
                if (table == null && letter.Length == 1 && letter[0] >= 'A' && letter[0] - 'A' < s.Tables.Count) table = s.Tables[letter[0] - 'A'];
                column = m.Groups[2].Value;
                if (table == null)
                {
                    s.Result.Errors.Add("Calculated column " + name + ": \"" + field + "\" names " + m.Groups[1].Value + ", which is not one of the plan's tables.");
                    return false;
                }
            }
            else if (Regex.IsMatch(refText, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            {
                column = refText;
                var has = s.Tables.Where(t => s.Catalog.Column(t, column) != null).ToList();
                if (has.Count == 1) table = has[0];
                else
                {
                    s.Result.Errors.Add("Calculated column " + name + ": \"" + field + "\" is \"" + refText + "\" - " +
                        (has.Count == 0 ? (allowCalc ? "no table of the plan has that column and no earlier calculated column has that name." : "no table of the plan has that column.")
                                        : "several tables have it (" + string.Join(", ", has) + "): write TABLE.COLUMN."));
                    return false;
                }
            }
            else
            {
                s.Result.Errors.Add("Calculated column " + name + ": \"" + field + "\" must be TABLE.COLUMN (got \"" + refText + "\").");
                return false;
            }
            var card = s.Catalog.Column(table, column);
            if (card == null) { s.Result.Errors.Add("Calculated column " + name + ": " + table + " has no column \"" + column + "\"."); return false; }
            r = new In { Sql = s.AliasOf(table) + "." + card.Name, Type = card.DataType ?? "", Card = card, Table = table, Words = Plain(card), Raw = s.AliasOf(table) + "." + card.Name };
            // a value worked out from a sensitive column shows something about it (an age shows the birth date's year): it needs the
            // reason like the column itself. Conditions decide for themselves (Conditions: a flag shows, a total of some rows filters).
            if (record && card.IsSensitive)
            {
                string sv = table + "." + card.Name + " (" + (card.SensitiveReason ?? "sensitive") + ")";
                if (!s.Result.SensitiveColumns.Contains(sv, StringComparer.OrdinalIgnoreCase)) s.Result.SensitiveColumns.Add(sv);
            }
            return true;
        }

        static bool ColIn(string reference, string field, string name, CalcScope s, bool allowCalc, out In r) { return ColIn(reference, field, name, s, allowCalc, true, out r); }
        static bool AnyIn(string reference, string field, string name, CalcScope s, bool allowCalc, out In r) { return ColIn(reference, field, name, s, allowCalc, true, out r); }

        /// <summary>A date: "TODAY", or a date column (CAST to DATE, so the time of day never counts).</summary>
        static bool DateIn(string reference, string field, string name, CalcScope s, out In r)
        {
            r = null;
            if (string.Equals((reference ?? "").Trim(), "TODAY", StringComparison.OrdinalIgnoreCase))
            {
                r = new In { Sql = Today, Type = "DATE", Words = "today" };
                return true;
            }
            if (!ColIn(reference, field, name, s, false, out r)) return false;
            if (!ViewSqlBuilder.IsDate(r.Type))
            {
                s.Result.Errors.Add("Calculated column " + name + ": \"" + field + "\" must be a date column or TODAY (" + r.Card.Name + " is " + r.Type.ToLowerInvariant() + ").");
                r = null;
                return false;
            }
            r.Sql = "CAST(" + r.Sql + " AS DATE)";
            return true;
        }

        // ---------------------------------------------------------------- conditions (FLAG, SUM_WHERE, COUNT_WHERE)

        static bool Conditions(ViewCalc k, string name, CalcScope s, bool showsValues, out string sql, out string words)
        {
            sql = words = null;
            if (k.When.Count == 0 || k.When.Count > 6) { s.Result.Errors.Add("Calculated column " + name + ": give 1 to 6 conditions in \"when\" ({\"col\":\"TABLE.COLUMN\",\"op\":\"=\",\"value\":\"3\"})."); return false; }
            var parts = new List<string>();
            var said = new List<string>();
            foreach (var w in k.When)
            {
                In a;
                if (!ColIn(w.Col, "col", name, s, true, false, out a)) return false;
                if (a.Measure) { s.Result.Errors.Add("Calculated column " + name + ": a condition on a total (" + a.Words + ") cannot be made: conditions look at each row."); return false; }
                string op = w.Op == "!=" ? "<>" : w.Op;
                if (!CondOps.Contains(op))
                {
                    s.Result.Errors.Add("Calculated column " + name + ": operator \"" + w.Op + "\" is not allowed (= <> > < >= <= IN NOT IN LIKE NOT LIKE IS NULL IS NOT NULL, BEFORE TODAY, AFTER TODAY, TODAY OR BEFORE, TODAY OR AFTER, WEEKDAY).");
                    return false;
                }
                // a condition on a sensitive column: a flag shows the outcome row by row (like the column itself); a total of some
                // rows only tells through its number (like a filter)
                if (a.Card != null && a.Card.IsSensitive)
                {
                    string sv = a.Table + "." + a.Card.Name + " (" + (a.Card.SensitiveReason ?? "sensitive") + ")";
                    var list = showsValues ? s.Result.SensitiveColumns : s.Result.SensitiveFilters;
                    if (!list.Contains(sv, StringComparer.OrdinalIgnoreCase)) list.Add(sv);
                }
                string c, cw;
                if (!Condition(a, op, w.Value, name, s, out c, out cw)) return false;
                parts.Add(c);
                said.Add(cw);
            }
            string glue = k.MatchAny ? " OR " : " AND ";
            sql = "(" + string.Join(glue, parts) + ")";
            words = string.Join(k.MatchAny ? " or " : " and ", said);
            return true;
        }

        static bool Condition(In a, string op, string value, string name, CalcScope s, out string sql, out string words)
        {
            sql = words = null;
            Func<string, bool> fail = m => { s.Result.Errors.Add("Calculated column " + name + ": " + m); return false; };
            string v = (value ?? "").Trim();
            switch (op)
            {
                case "IS NULL": sql = a.Sql + " IS NULL"; words = a.Words + " is empty"; return true;
                case "IS NOT NULL": sql = a.Sql + " IS NOT NULL"; words = a.Words + " is filled in"; return true;
                case "BEFORE TODAY": case "AFTER TODAY": case "TODAY OR BEFORE": case "TODAY OR AFTER":
                {
                    if (!ViewSqlBuilder.IsDate(a.Type)) return fail(op + " needs a date column (" + a.Words + " is " + a.Type.ToLowerInvariant() + ").");
                    string cmp = op == "BEFORE TODAY" ? "<" : op == "AFTER TODAY" ? ">" : op == "TODAY OR BEFORE" ? "<=" : ">=";
                    sql = "CAST(" + a.Sql + " AS DATE) " + cmp + " " + Today;
                    words = a.Words + " is " + op.ToLowerInvariant();
                    return true;
                }
                case "WEEKDAY":
                {
                    if (!ViewSqlBuilder.IsDate(a.Type)) return fail("WEEKDAY needs a date column (" + a.Words + " is " + a.Type.ToLowerInvariant() + ").");
                    int day;
                    if (!Weekdays.TryGetValue(v, out day)) return fail("WEEKDAY's value is MON, TUE, WED, THU, FRI, SAT or SUN (got \"" + v + "\").");
                    // 1 Jan 1900 was a Monday: days since then, modulo 7, give the weekday whatever SET DATEFIRST says
                    sql = "DATEDIFF(DAY, '19000101', " + a.Sql + ") % 7 = " + day;
                    words = a.Words + " is a " + CultureInfo.InvariantCulture.DateTimeFormat.DayNames[(day + 1) % 7];
                    return true;
                }
                case "IN": case "NOT IN":
                {
                    var vals = v.Split(',').Select(x => x.Trim().Trim('\'', '"')).Where(x => x.Length > 0).Distinct().ToList();
                    if (vals.Count == 0 || vals.Count > 50) return fail(op + " needs 1 to 50 values separated by commas.");
                    sql = a.Sql + " " + op + " (" + string.Join(", ", vals.Select(x => Value(a, x, s))) + ")";
                    words = a.Words + (op == "IN" ? " is one of " : " is none of ") + string.Join(", ", vals);
                    return true;
                }
                case "LIKE": case "NOT LIKE":
                    if (v.Length == 0) return fail(op + " needs a value.");
                    sql = a.Sql + " " + op + " " + s.Param(v);
                    words = a.Words + (op == "LIKE" ? " looks like " : " does not look like ") + v;
                    return true;
                default:
                    if (v.Length == 0) return fail(op + " needs a value.");
                    sql = a.Sql + " " + op + " " + Value(a, v.Trim('\'', '"'), s);
                    words = a.Words + " " + op + " " + v.Trim('\'', '"');
                    return true;
            }
        }

        /// <summary>A value to compare with: a number literal for a number column (parsed, so nothing else can get in), else a parameter.</summary>
        static string Value(In a, string v, CalcScope s)
        {
            decimal d;
            if (IsNum(a.Type) && decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out d)) return Num(d);
            return s.Param(v);
        }

        // ---------------------------------------------------------------- small helpers

        static bool IsNum(string t) { return ViewSqlBuilder.IsNumber(t) || string.Equals(t, "DECIMAL", StringComparison.OrdinalIgnoreCase) || string.Equals(t, "INT", StringComparison.OrdinalIgnoreCase); }
        static string Num(decimal d) { return d.ToString("0.############", CultureInfo.InvariantCulture); }
        static string Label(string s) { return (s ?? "").Trim(); }
        static string Plain(CatalogColumn c)
        {
            string cap = (c.Caption ?? "").Trim();
            if (cap.Length == 0 || string.Equals(cap.Replace(' ', '_'), c.Name, StringComparison.OrdinalIgnoreCase)) return c.Name;
            return cap + " (" + c.Name + ")";
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>
    /// The dashboard without the View Builder (15-Dec-2026, the user: "if there is no view builder, it should just look at the db
    /// itself"). On a database where the View Builder's list (AI_VIEW_CATALOG) is missing or has no views - the dev site - the
    /// dashboard does the list's checks itself, with the View Builder's own rules copied here (docs\sql\AI_VIEW_CATALOG.sql,
    /// UP_AI_VIEW_CATALOG_BUILD), so a view is treated as the list would treat it:
    ///   - the views offered: every dbo view with a text company column (COMP_CODE), history copies left out (the same name rule);
    ///   - a column's sensitive mark: the same column-name rules (SQL LIKE, run in SQL so they match the same way; plus the rules
    ///     table when the View Builder's script made it), "personal" ones (race, religion, marital status) counted company-wide only;
    ///   - captions: MecWise's field dictionary (DDM_FIELD) for the view, then for the tables it reads, then the name in words from
    ///     our short forms and MecWise's glossary (DDM_GLOSSARY_TE); a view's caption from DDM_TBL, then its name in words.
    /// Where the list is there (the PC site), nothing changes: it is used as before.
    /// </summary>
    public static partial class DashboardGate
    {
        /// <summary>Tests only: read the database itself even where the View Builder's list is there.</summary>
        public static bool IgnoreViewList;

        /// <summary>The View Builder's list is there and has views: use it. Otherwise the dashboard looks at the database itself.</summary>
        internal static bool ListReady(DashDb db, bool tableThere)
        {
            if (IgnoreViewList || !tableThere) return false;
            return db.Rows("SELECT TOP 1 1 FROM dbo.AI_VIEW_CATALOG WHERE OBJ_TYPE = N'VIEW'", null).Count > 0;
        }

        // ---------- the View Builder's rules (UP_AI_VIEW_CATALOG_BUILD, 4-Dec-2026), copied ----------

        /// <summary>History copies (audit, archive, log, backup, temp, old, copy, test): the list's IS_HISTORY rule, on a name column.</summary>
        static string HistoryWhere(string col)
        {
            string[] p = { "%[_]AD", "%[_]ARCHIVE%", "%[_]BAK%", "%[_]BKUP%", "%[_]HIST%", "%[_]LOG", "%[_]TEMP%", "%[_]TMP%", "%[_]OLD%", "%[_]COPY%", "%[_]TEST%", "%[_]ADT" };
            return "(" + string.Join(" OR ", p.Select(x => col + " LIKE N'" + x + "'")) + ")";
        }

        /// <summary>Column-name patterns that count as sensitive (AI_VIEW_SENSITIVE_RULE's rows). SQL LIKE: % any run, _ any one letter.</summary>
        static readonly string[,] SensitiveRules =
        {
            { "%NRIC%", "identity number" }, { "%PASSPORT%", "identity number" }, { "%PASSPOT%", "identity number" },
            { "%PASS_NO%", "identity number" }, { "%PMT_NO%", "identity number" }, { "%PERMIT_NO%", "identity number" },
            { "%PERMIT_NUMBER%", "identity number" }, { "%FIN_NO%", "identity number" }, { "%IC_NO%", "identity number" },
            { "%BANK%", "bank details" }, { "%ACCT_NO%", "bank details" },
            { "%SAL", "pay" }, { "%SAL_%", "pay" }, { "SAL_%", "pay" }, { "%SALARY%", "pay" }, { "%WAGE%", "pay" }, { "%GROSS%", "pay" },
            { "%NET_PAY%", "pay" }, { "%MVC%", "pay" }, { "%ALLOW%", "pay" }, { "%BONUS%", "pay" }, { "%CPF%", "pay" }, { "%BASIC%", "pay" },
            { "%OVERTIME%", "pay" }, { "%TOTAL_COST%", "pay" }, { "SDF", "pay" }, { "FWL", "pay" },
            { "%EMAIL%", "contact details" }, { "%MOBILE%", "contact details" }, { "%PHONE%", "contact details" },
            { "%TEL_NO%", "contact details" }, { "%HP_NO%", "contact details" },
            { "%ADDR%", "home address" }, { "%POSTAL%", "home address" },
            { "%BIRTH%", "date of birth" }, { "%DOB%", "date of birth" },
            { "%MEDICAL%", "medical" },
            { "%RELIGION%", "personal" }, { "%RACE%", "personal" }, { "%MARITAL%", "personal" },
            { "%PASSWORD%", "secret" }, { "%PWD%", "secret" }, { "%PIN_NO%", "secret" }
        };

        /// <summary>Our own short forms (AI_VIEW_WORD_RULE's rows): they win over MecWise's glossary when a name is put in words.</summary>
        static readonly string[,] ShortForms =
        {
            { "LEV", "LEAVE" }, { "LEAV", "LEAVE" }, { "APLN", "APPLICATION" }, { "APLNS", "APPLICATIONS" },
            { "EMPE", "EMPLOYEE" }, { "EMPES", "EMPLOYEES" }, { "STAFF", "STAFF EMPLOYEE" },
            { "ETLMT", "ENTITLEMENT" }, { "BAL", "BALANCE" }, { "UTD", "USED TO DATE" }, { "ETD", "EARNED TO DATE" },
            { "YR", "YEAR" }, { "CURR", "CURRENT" }, { "PREV", "PREVIOUS" }, { "SUM", "SUMMARY" }, { "DETL", "DETAIL" },
            { "DTL", "DETAIL" }, { "HDR", "HEADER" }, { "TRNS", "TRANSACTION" }, { "TRN", "TRANSACTION" },
            { "APVR", "APPROVER" }, { "APRV", "APPROVAL" }, { "APRVD", "APPROVED" }, { "PEND", "PENDING" },
            { "REJ", "REJECTED" }, { "CANC", "CANCELLED" }, { "STS", "STATUS" }, { "STAT", "STATUS" },
            { "PGRS", "PROGRESSION" }, { "MGT", "MANAGEMENT" }, { "SAL", "SALARY" }, { "BASC", "BASIC" },
            { "MVC", "MVC VARIABLE SALARY" }, { "ALLOW", "ALLOWANCE" }, { "DEDN", "DEDUCTION" }, { "OT", "OVERTIME" },
            { "CLM", "CLAIM" }, { "CLMS", "CLAIMS" }, { "TMS", "TIME MANAGEMENT ATTENDANCE" }, { "ATTN", "ATTENDANCE" },
            { "PAYR", "PAYROLL" }, { "PAY", "PAY PAYROLL" }, { "PRFM", "PERFORMANCE APPRAISAL" }, { "APPRS", "APPRAISAL" },
            { "TRG", "TRAINING" }, { "TRNG", "TRAINING" }, { "OBRD", "ONBOARDING OFFBOARDING" }, { "DECL", "DECLARATION" },
            { "TRVL", "TRAVEL" }, { "RECU", "RECRUITMENT" }, { "ITVW", "INTERVIEW" }, { "CAND", "CANDIDATE" },
            { "ORG", "ORGANISATION" }, { "DEPT", "DEPARTMENT" }, { "POS", "POSITION" }, { "DESIG", "DESIGNATION" },
            { "GRD", "GRADE" }, { "MF", "MASTER FILE SETUP" }, { "SCHM", "SCHEME" }, { "SCH", "SCHEME SCHEDULE" },
            { "SCHDL", "SCHEDULE" }, { "MDULE", "MODULE" }, { "ACES", "ACCESS" }, { "SC", "SECURITY" },
            { "COMP", "COMPANY" }, { "CO", "COMPANY" }, { "CTY", "COUNTRY" }, { "CCY", "CURRENCY" }, { "AMT", "AMOUNT" },
            { "QTY", "QUANTITY" }, { "NO", "NUMBER" }, { "CNT", "COUNT" }, { "DT", "DATE" }, { "FR", "FROM" },
            { "EFF", "EFFECTIVE" }, { "EXP", "EXPIRY" }, { "IND", "INDICATOR FLAG" }, { "FLG", "FLAG" },
            { "DOB", "DATE OF BIRTH BIRTHDAY" }, { "BIRTH", "BIRTH BIRTHDAY" }, { "NRIC", "NRIC IDENTITY NUMBER" },
            { "ADDR", "ADDRESS" }, { "TEL", "TELEPHONE PHONE" }, { "HP", "MOBILE PHONE" }, { "EMAIL", "EMAIL" },
            { "BANK", "BANK" }, { "AC", "ACCOUNT" }, { "ACCT", "ACCOUNT" }, { "CPF", "CPF CONTRIBUTION" },
            { "IR8A", "IR8A TAX IRAS" }, { "IR21", "IR21 TAX IRAS" }, { "TAX", "TAX" }, { "KPI", "KPI TARGET" },
            { "WF", "WORKFLOW" }, { "RTE", "ROUTE" }, { "NOTI", "NOTIFICATION" }, { "MSG", "MESSAGE" },
            { "MED", "MEDICAL" }, { "MC", "MEDICAL CERTIFICATE" }, { "HOSP", "HOSPITALISATION" },
            { "RESIGN", "RESIGNATION" }, { "TERM", "TERMINATION" }, { "CONF", "CONFIRMATION" }, { "PROB", "PROBATION" },
            { "CONTR", "CONTRACT" }, { "SRVC", "SERVICE" }, { "SVC", "SERVICE" }, { "PRJ", "PROJECT" }, { "PROJ", "PROJECT" },
            { "RPT", "REPORT" }, { "RV", "REPORT VIEW" }, { "QV", "QUERY VIEW" }, { "BV", "VIEW" }, { "SV", "SECURE VIEW" }
        };

        /// <summary>The objects the database has (one read): the rules table, the word table, MecWise's dictionary tables.</summary>
        sealed class Have { public bool Rules, Words, Glossary, Field, Tbl, Purpose; }
        static Have Tables(DashDb db)
        {
            var r = db.Rows("SELECT CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_SENSITIVE_RULE') IS NULL THEN 0 ELSE 1 END, CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_WORD_RULE') IS NULL THEN 0 ELSE 1 END, " +
                            "CASE WHEN OBJECT_ID(N'dbo.DDM_GLOSSARY_TE') IS NULL THEN 0 ELSE 1 END, CASE WHEN OBJECT_ID(N'dbo.DDM_FIELD') IS NULL THEN 0 ELSE 1 END, " +
                            "CASE WHEN OBJECT_ID(N'dbo.DDM_TBL') IS NULL THEN 0 ELSE 1 END, CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_PURPOSE') IS NULL THEN 0 ELSE 1 END", null)[0];
            Func<int, bool> on = i => Convert.ToInt32(r[i]) == 1;
            return new Have { Rules = on(0), Words = on(1), Glossary = on(2), Field = on(3), Tbl = on(4), Purpose = on(5) };
        }

        /// <summary>The words each short form stands for: our short forms, then MecWise's glossary (its newest entry), as the list's
        /// build reads them. Kept 10 minutes per database (the glossary rarely changes; about 1,400 entries).</summary>
        static readonly Dictionary<string, Tuple<DateTime, Dictionary<string, string>>> WordsCache = new Dictionary<string, Tuple<DateTime, Dictionary<string, string>>>();
        static Dictionary<string, string> Words(DashDb db, Have have)
        {
            string cacheKey = db.Key;
            lock (WordsCache)
            {
                Tuple<DateTime, Dictionary<string, string>> hit;
                if (cacheKey != null && WordsCache.TryGetValue(cacheKey, out hit) && DateTime.UtcNow - hit.Item1 < TimeSpan.FromMinutes(10)) return hit.Item2;
            }
            var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ShortForms.GetLength(0); i++) own[ShortForms[i, 0]] = ShortForms[i, 1];
            if (have.Words)
                foreach (var r in db.Rows("SELECT UPPER(TOK), UPPER(WORDS) FROM dbo.AI_VIEW_WORD_RULE", null))
                    if (r[0] != null) own[((string)r[0]).Trim()] = (string)r[1];
            var words = new Dictionary<string, string>(own, StringComparer.OrdinalIgnoreCase);
            if (have.Glossary)
            {
                const string clean = "NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(UPPER(KEYWORD), N'(NULL)', N' '), N',', N' '), N'.', N' '), N'/', N' '), N'(', N' '), N')', N' '), N'-', N' '))), N'')";
                foreach (var r in db.Rows("SELECT g.TOK, g.KW FROM (SELECT UPPER(LTRIM(RTRIM(ABBREV))) AS TOK, " + clean + " AS KW, " +
                                          "ROW_NUMBER() OVER (PARTITION BY UPPER(LTRIM(RTRIM(ABBREV))) ORDER BY TIME_LOG DESC) AS RN FROM dbo.DDM_GLOSSARY_TE) g WHERE g.RN = 1", null))
                {
                    string tok = ((r[0] as string) ?? "").Trim();
                    if (tok.Length > 0 && !own.ContainsKey(tok)) words[tok] = r[1] as string;   // a blank keyword keeps the short form itself
                }
            }
            lock (WordsCache) { if (cacheKey != null) WordsCache[cacheKey] = Tuple.Create(DateTime.UtcNow, words); }
            return words;
        }

        /// <summary>A name in words, as the list's build makes it: LEV_APLN_DETL -> LEAVE APPLICATION DETAIL (a view's SV_/BV_/RV_/QV_ dropped).</summary>
        static string InWords(string name, bool isView, Dictionary<string, string> words)
        {
            var toks = (name ?? "").ToUpperInvariant().Split('_').Where(t => t.Length > 0).ToList();
            if (isView && toks.Count > 0 && (toks[0] == "SV" || toks[0] == "BV" || toks[0] == "RV" || toks[0] == "QV")) toks.RemoveAt(0);
            string w;
            return string.Join(" ", toks.Select(t => words.TryGetValue(t, out w) && w != null ? w : t));
        }

        /// <summary>The rules as a SQL table r (PATTERN, REASON): ours, and the rules table's rows when the View Builder's script made it.</summary>
        static string RulesSql(Have have)
        {
            var rows = new List<string>();
            for (int i = 0; i < SensitiveRules.GetLength(0); i++) rows.Add("(N'" + SensitiveRules[i, 0] + "', N'" + SensitiveRules[i, 1] + "')");
            return "(SELECT x.PATTERN, x.REASON FROM (VALUES " + string.Join(", ", rows) + ") AS x (PATTERN, REASON)" +
                   (have.Rules ? " UNION SELECT PATTERN, REASON FROM dbo.AI_VIEW_SENSITIVE_RULE" : "") + ")";
        }

        static string TblDescSql(string nameCol)
        {
            return "(SELECT TOP 1 LEFT(LTRIM(RTRIM(t.TBL_DESC)), 300) FROM dbo.DDM_TBL t WHERE t.TBL_NAME = " + nameCol +
                   " AND NULLIF(LTRIM(RTRIM(t.TBL_DESC)), N'') IS NOT NULL ORDER BY CASE t.PROJ_CODE WHEN N'HR' THEN 0 ELSE 1 END, t.PROJ_CODE)";
        }

        const string TextComp = "EXISTS (SELECT 1 FROM sys.columns k WHERE k.object_id = v.object_id AND k.name = N'COMP_CODE' " +
                                "AND TYPE_NAME(k.system_type_id) IN (N'nvarchar', N'varchar', N'char', N'nchar'))";

        // ---------- what Open and ViewChoices use ----------

        /// <summary>The View box's list without the View Builder's list: every dbo view with a text company column, not a history copy,
        /// in words. Fills list with [name, caption ("" when it is the name), purpose].</summary>
        internal static void DatabaseChoices(DashDb db, HashSet<string> seen, Newtonsoft.Json.Linq.JArray list)
        {
            var have = Tables(db);
            var words = Words(db, have);
            // each table's description (the HR project's first) and each purpose line, read once
            var descs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (have.Tbl)
                foreach (var r in db.Rows("SELECT t.TBL_NAME, LEFT(LTRIM(RTRIM(t.TBL_DESC)), 300) FROM dbo.DDM_TBL t WHERE NULLIF(LTRIM(RTRIM(t.TBL_DESC)), N'') IS NOT NULL " +
                                          "ORDER BY t.TBL_NAME, CASE t.PROJ_CODE WHEN N'HR' THEN 0 ELSE 1 END", null))
                    if (r[0] is string tn && !descs.ContainsKey(tn.Trim())) descs[tn.Trim()] = r[1] as string;
            var purposes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (have.Purpose)
                foreach (var r in db.Rows("SELECT OBJ_NAME, PURPOSE FROM dbo.AI_VIEW_PURPOSE", null))
                    if (r[0] is string pn) purposes[pn.Trim()] = (r[1] as string) ?? "";
            var rows = db.Rows("SELECT v.name FROM sys.views v WHERE v.schema_id = SCHEMA_ID(N'dbo') AND v.is_ms_shipped = 0 AND v.name NOT LIKE N'AI[_]VIEW[_]%' " +
                               "AND NOT " + HistoryWhere("v.name COLLATE DATABASE_DEFAULT") + " AND " + TextComp + " ORDER BY v.name", null);
            foreach (var r in rows)
            {
                string n = ((r[0] as string) ?? "").Trim();
                if (n.Length == 0 || !seen.Add(n)) continue;
                string desc, purpose;
                descs.TryGetValue(n, out desc);
                string cap = Tidy(string.IsNullOrWhiteSpace(desc) ? InWords(n, true, words) : desc, n);
                list.Add(new Newtonsoft.Json.Linq.JArray(n, cap == n ? "" : cap, purposes.TryGetValue(n, out purpose) ? purpose.Trim() : ""));
            }
        }

        /// <summary>Open without the View Builder's list: a history copy is refused (as the list leaves it out); the caption from
        /// MecWise's table dictionary, else the name in words. Returns the error, or null.</summary>
        internal static string OpenFromDatabase(DashDb db, DashView dv)
        {
            var have = Tables(db);
            var r = db.Rows("SELECT CASE WHEN " + HistoryWhere("@n") + " THEN 1 ELSE 0 END, " + (have.Tbl ? TblDescSql("@n") : "NULL"), DashDb.P("@n", dv.Name))[0];
            if (Convert.ToInt32(r[0]) == 1) return dv.Name + " is a history copy (audit, archive, log or backup), so it is not offered for dashboards.";
            string desc = r[1] as string;
            string cap = string.IsNullOrWhiteSpace(desc) ? InWords(dv.Name, true, Words(db, have)) : desc.Trim();
            dv.Source = "database";
            dv.Caption = cap.Length > 0 ? cap : dv.Name;
            return null;
        }

        /// <summary>The column cards the list would hold for this view, worked out now: { COL_NAME, CAPTION, IS_SENSITIVE, SENS_REASON }.
        /// Caption: the field dictionary for the view, else for a table the view reads (through other views, 4 levels deep, as the
        /// list's build does; where several tables name the column - the build took any one - the view's own main table first, the
        /// longest table name inside the view's name: SV_LEV_EMPE_ETLMT_DETL_DESC's unit is "Unit Of Measurement" from
        /// LEV_EMPE_ETLMT_DETL, as in the list, not LEV_MF_TYPE's "Unit of Measurement"), else the name in words. Measured 15-Dec-2026
        /// on 156 views: 98% of the captions as the list has them (the rest: the dictionary's other spellings). Sensitive: the rules, the reason that sorts first when several match.</summary>
        internal static List<object[]> DatabaseCards(DashDb db, DashView dv)
        {
            var have = Tables(db);
            var words = Words(db, have);
            var ps = DashDb.P("@n", dv.Name, "@f", "dbo.[" + dv.Name.Replace("]", "]]") + "]");
            var bases = new List<string>();
            if (have.Field)
            {
                // the tables the view reads: what it names, and what the views it names read (up to 4 levels)
                const string D = "sys.sql_expression_dependencies";
                string l1 = "SELECT d1.referenced_id AS id FROM " + D + " d1 WHERE d1.referencing_id = OBJECT_ID(@f)";
                string j2 = " JOIN sys.objects m1 ON m1.object_id = d1.referenced_id AND m1.type = 'V' JOIN " + D + " d2 ON d2.referencing_id = m1.object_id";
                string j3 = " JOIN sys.objects m2 ON m2.object_id = d2.referenced_id AND m2.type = 'V' JOIN " + D + " d3 ON d3.referencing_id = m2.object_id";
                string j4 = " JOIN sys.objects m3 ON m3.object_id = d3.referenced_id AND m3.type = 'V' JOIN " + D + " d4 ON d4.referencing_id = m3.object_id";
                string w = " WHERE d1.referencing_id = OBJECT_ID(@f)";
                string ids = l1 + " UNION SELECT d2.referenced_id FROM " + D + " d1" + j2 + w +
                             " UNION SELECT d3.referenced_id FROM " + D + " d1" + j2 + j3 + w +
                             " UNION SELECT d4.referenced_id FROM " + D + " d1" + j2 + j3 + j4 + w;
                foreach (var b in db.Rows("SELECT o.name FROM sys.objects o WHERE o.type = 'U' AND o.object_id IN (" + ids + ") ORDER BY o.name", ps))
                    if (b[0] is string s) bases.Add(s);
            }
            string desc = "NULLIF(LTRIM(RTRIM(f.FIELD_DESC)), N'') IS NOT NULL AND UPPER(LTRIM(RTRIM(f.FIELD_DESC))) <> UPPER(f.FIELD_NAME)";
            string own = have.Field
                ? "(SELECT TOP 1 LEFT(LTRIM(RTRIM(f.FIELD_DESC)), 300) FROM dbo.DDM_FIELD f WHERE f.TBL_NAME = @n AND f.FIELD_NAME = c.name COLLATE DATABASE_DEFAULT AND " + desc +
                  " ORDER BY CASE f.PROJ_CODE WHEN N'HR' THEN 0 ELSE 1 END, f.PROJ_CODE)" : "NULL";
            string from = "NULL";
            if (have.Field && bases.Count > 0)
            {
                var names = new List<string>();
                for (int i = 0; i < bases.Count && i < 200; i++) { names.Add("@b" + i); ps["@b" + i] = bases[i]; }
                from = "(SELECT TOP 1 LEFT(LTRIM(RTRIM(f.FIELD_DESC)), 300) FROM dbo.DDM_FIELD f WHERE f.TBL_NAME IN (" + string.Join(", ", names) + ") AND f.FIELD_NAME = c.name COLLATE DATABASE_DEFAULT AND " + desc +
                       " ORDER BY CASE WHEN CHARINDEX(f.TBL_NAME, @n) > 0 THEN -LEN(f.TBL_NAME) ELSE 0 END, CASE f.PROJ_CODE WHEN N'HR' THEN 0 ELSE 1 END, f.TBL_NAME, f.PROJ_CODE)";
            }
            var rows = db.Rows("SELECT c.name, " + own + ", " + from + ", (SELECT MIN(r.REASON) FROM " + RulesSql(have) + " r WHERE c.name COLLATE DATABASE_DEFAULT LIKE r.PATTERN) " +
                               "FROM sys.columns c WHERE c.object_id = OBJECT_ID(@f) ORDER BY c.column_id", ps);
            var cards = new List<object[]>();
            foreach (var r in rows)
            {
                string n = (string)r[0];
                string cap = (r[1] as string) ?? (r[2] as string) ?? InWords(n, false, words);
                string reason = r[3] as string;
                cards.Add(new object[] { n, cap, reason != null, reason });
            }
            return cards;
        }
    }
}

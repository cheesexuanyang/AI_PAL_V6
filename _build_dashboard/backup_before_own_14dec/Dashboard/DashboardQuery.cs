using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>
    /// Ad Hoc Query (NEW) and the Dashboard set to follow the query open on the screen (10-Dec-2026). An Ad Hoc query (DDM_QUERY, V6
    /// "BRWS" type) runs an SQL template (EPF_BRWS.BRWS_SQL) such as
    ///   SELECT COMP_CODE, EMPE_ID, ... FROM %&lt;:DBOWNER&gt;SV_EMPE_PROFILE WHERE COMP_CODE = %&lt;=:COMP_CODE&gt; AND EMPE_ID LIKE %&lt;=EMPE_ID&gt; ORDER BY EMPE_ID
    /// where %&lt;=NAME&gt; is a filter box's value and %&lt;=:NAME&gt; a value of the signed-in session. The dashboard never runs the template:
    /// it reads which ONE view it selects from, which of its columns it shows, and its simple conditions, and the counter makes its
    /// own statements from those (company lock, parameters, read-only) as for any dashboard.
    /// A template that reads a function, several tables, groups or limits its rows, or narrows rows by who is signed in, has no
    /// dashboard. A condition the dashboard cannot follow is named in a note.
    /// </summary>
    public sealed class DashboardQuery
    {
        /// <summary>The view the query reads; null when it has no dashboard (NoDashboard says why).</summary>
        public string View;
        /// <summary>The view's columns the query shows; null = all (SELECT *).</summary>
        public List<string> Columns;
        /// <summary>Simple conditions: a column equal to / LIKE a filter box (Param), or equal to a fixed value (Literal).</summary>
        public List<Cond> Conds = new List<Cond>();
        /// <summary>Conditions the dashboard cannot follow, as written, with the filter boxes each one uses.</summary>
        public List<Tuple<string, List<string>>> Unfollowed = new List<Tuple<string, List<string>>>();
        public string NoDashboard;

        public sealed class Cond { public string Col, Op, Param, Literal; }

        static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;
        const string Ident = @"\[?([A-Za-z_][A-Za-z0-9_]*)\]?";
        static readonly Regex Shape = new Regex(@"^\s*SELECT\s+(?<cols>.+?)\s+FROM\s+(?:%<:DBOWNER>)?(?:\[?dbo\]?\.)?\[?(?<view>[A-Za-z_][A-Za-z0-9_]*)\]?(?<after>.*)$", O);
        static readonly Regex CompLock = new Regex(@"^(?:\w+\.)?\[?COMP_CODE\]?\s*=\s*%<=:COMP_CODE>$", O);
        static readonly Regex ParamCond = new Regex(@"^(?:\w+\.)?" + Ident + @"\s*(?<op>=|LIKE)\s*%<=(?<p>[A-Za-z_][A-Za-z0-9_]*)>$", O);
        static readonly Regex LiteralCond = new Regex(@"^(?:\w+\.)?" + Ident + @"\s*=\s*N?'(?<lit>[^']{0,400})'$", O);
        static readonly Regex Session = new Regex(@"%<=:(?!COMP_CODE>)", O);
        static readonly Regex ParamRef = new Regex(@"%<=([A-Za-z_][A-Za-z0-9_]*)>", O);
        static readonly Regex Plain = new Regex(@"^(?:[A-Za-z_]\w*\.)?" + Ident + @"$", O);

        public static DashboardQuery Parse(string sql)
        {
            var q = new DashboardQuery();
            string s = Regex.Replace(sql ?? "", @"\s+", " ").Trim();
            if (s.Length == 0) return No(q, "The query has no SQL.");
            if (Regex.Matches(s, @"\bFROM\b", O).Count != 1 || Regex.IsMatch(s, @"\bSELECT\b.*\bSELECT\b", O))
                return No(q, "The query reads from more than one place (a sub-query), not one view.");
            if (Regex.IsMatch(s, @"\b(JOIN|UNION|APPLY|INTERSECT|EXCEPT)\b", O)) return No(q, "The query joins several tables or views, not one view.");
            if (Regex.IsMatch(s, @"\b(GROUP\s+BY|HAVING|DISTINCT|TOP)\b", O)) return No(q, "The query groups or limits its rows, so its rows are not the view's rows.");
            if (Session.IsMatch(s)) return No(q, "The query narrows its rows by who is signed in, which the dashboard cannot follow.");
            var m = Shape.Match(s);
            if (!m.Success) return No(q, "The query's SQL is not one SELECT from one view.");
            string after = m.Groups["after"].Value.Trim();
            if (after.StartsWith("(")) return No(q, "The query reads a database function (" + m.Groups["view"].Value + "), not a view.");
            if (after.StartsWith(",")) return No(q, "The query reads several tables or views, not one view.");
            q.View = m.Groups["view"].Value;
            // an alias after the view's name (FROM V a WHERE ...)
            var alias = Regex.Match(after, @"^(?:AS\s+)?([A-Za-z_]\w*)\b", O);
            if (alias.Success && !Regex.IsMatch(alias.Groups[1].Value, @"^(WHERE|ORDER)$", O)) after = after.Substring(alias.Length).Trim();
            // the columns the query shows (plain columns; worked-out ones are not the view's and are left to the table)
            string cols = m.Groups["cols"].Value.Trim();
            if (cols != "*")
            {
                q.Columns = new List<string>();
                foreach (var part in TopLevel(cols, ","))
                {
                    var p = Plain.Match(part.Trim());
                    if (p.Success) q.Columns.Add(p.Groups[1].Value);
                    else if (part.Trim().EndsWith(".*")) { q.Columns = null; break; }
                }
            }
            // the conditions: WHERE ... up to ORDER BY
            var w = Regex.Match(after, @"^WHERE\s+(?<w>.+?)(?:\s+ORDER\s+BY\s+.*)?$", O);
            if (!w.Success)
            {
                if (after.Length > 0 && !Regex.IsMatch(after, @"^ORDER\s+BY\s+", O)) return No(q, "The query's SQL is not one SELECT from one view.");
                return q;
            }
            // an OR outside brackets: AND binds first, so no part can be taken alone - the whole condition is not followed
            if (TopLevel(w.Groups["w"].Value, " OR ").Count > 1)
            {
                string all = w.Groups["w"].Value.Trim();
                q.Unfollowed.Add(Tuple.Create(all, ParamRef.Matches(all).Cast<Match>().Select(x => x.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
                return q;
            }
            foreach (var raw in TopLevel(w.Groups["w"].Value, " AND "))
            {
                string c = raw.Trim();
                while (c.StartsWith("(") && c.EndsWith(")") && TopLevel(c.Substring(1, c.Length - 2), " AND ").Count == 1 && Balanced(c.Substring(1, c.Length - 2))) c = c.Substring(1, c.Length - 2).Trim();
                if (CompLock.IsMatch(c)) continue;
                var pc = ParamCond.Match(c);
                if (pc.Success) { q.Conds.Add(new Cond { Col = pc.Groups[1].Value, Op = pc.Groups["op"].Value.ToUpperInvariant(), Param = pc.Groups["p"].Value }); continue; }
                var lc = LiteralCond.Match(c);
                if (lc.Success) { q.Conds.Add(new Cond { Col = lc.Groups[1].Value, Op = "=", Literal = lc.Groups["lit"].Value }); continue; }
                q.Unfollowed.Add(Tuple.Create(c, ParamRef.Matches(c).Cast<Match>().Select(x => x.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
            }
            return q;
        }

        /// <summary>The counter's conditions for the filter boxes' values ({ PARAM_ID: value }), and notes for what it cannot follow.
        /// A box left empty or "%" (or at its default, for a condition the dashboard cannot follow) narrows nothing.</summary>
        public List<JObject> Conditions(JObject values, IDictionary<string, string> prompts, IDictionary<string, string> defaults, List<string> notes)
        {
            var list = new List<JObject>();
            Func<string, string> val = p => { var t = values == null ? null : values.Properties().FirstOrDefault(x => string.Equals(x.Name, p, StringComparison.OrdinalIgnoreCase)); return t == null ? "" : DashCond.Str(t.Value); };
            Func<string, string> name = p => { string n; return prompts != null && prompts.TryGetValue(p, out n) && !string.IsNullOrWhiteSpace(n) ? n : p; };
            foreach (var c in Conds)
            {
                if (c.Literal != null) { list.Add(new JObject { ["col"] = c.Col, ["eq"] = c.Literal }); continue; }
                string v = val(c.Param);
                if (v.Length == 0 || v == "%") continue;
                if (c.Op == "LIKE" && (v.IndexOf('%') >= 0 || v.IndexOf('_') >= 0))
                {
                    notes.Add("The " + name(c.Param) + " box (\"" + v + "\") is a pattern, which the dashboard cannot follow: it counts as if the box were %.");
                    continue;
                }
                list.Add(new JObject { ["col"] = c.Col, ["eq"] = v });
            }
            foreach (var u in Unfollowed)
            {
                if (u.Item2.Count == 0) { notes.Add("The query also has a condition the dashboard cannot follow (" + Short(u.Item1) + "), so it may count rows the table does not show."); continue; }
                var set = u.Item2.Where(p => { string v = val(p), d; return v.Length > 0 && v != "%" && !(defaults != null && defaults.TryGetValue(p, out d) && string.Equals(v, d, StringComparison.OrdinalIgnoreCase)); }).ToList();
                if (set.Count > 0) notes.Add("The " + string.Join(", ", set.Select(name)) + " box" + (set.Count > 1 ? "es are" : " is") + " not applied: the dashboard cannot follow how the query uses " + (set.Count > 1 ? "them" : "it") + ".");
            }
            return list;
        }

        static DashboardQuery No(DashboardQuery q, string why) { q.NoDashboard = why; q.View = null; return q; }
        static string Short(string s) { return s.Length > 80 ? s.Substring(0, 77) + "..." : s; }

        static bool Balanced(string s) { int d = 0; foreach (char ch in s) { if (ch == '(') d++; else if (ch == ')' && --d < 0) return false; } return d == 0; }

        /// <summary>Splits on a separator outside brackets and quotes (" AND " any case, or ",").</summary>
        static List<string> TopLevel(string s, string sep)
        {
            var parts = new List<string>(); int depth = 0, start = 0; bool quote = false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\'') quote = !quote;
                if (quote) continue;
                if (ch == '(') depth++; else if (ch == ')') depth--;
                else if (depth == 0 && i + sep.Length <= s.Length && string.Compare(s, i, sep, 0, sep.Length, StringComparison.OrdinalIgnoreCase) == 0)
                { parts.Add(s.Substring(start, i - start)); i += sep.Length - 1; start = i + 1; }
            }
            parts.Add(s.Substring(start));
            return parts.Where(p => p.Trim().Length > 0).ToList();
        }
    }
}

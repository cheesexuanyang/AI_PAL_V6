using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Text.RegularExpressions;

namespace MecWise.Blazor.Api.Services.ChatApp.ViewBuilder
{
    /// <summary>
    /// Learns how tables are joined from the views that already exist.
    /// Reads the text of every dbo view, finds "alias.COL = alias.COL" pairs in their JOIN ... ON and
    /// WHERE clauses, resolves the aliases to real tables or views, and writes the pairs to
    /// AI_VIEW_JOIN_HINT as SRC = 'VIEW'. EVIDENCE = how many views use the pair, SAMPLE_VIEW = one of them.
    /// Only names are read and written; no data. Part of the View Builder catalogue
    /// (docs/sql/AI_VIEW_CATALOG.sql); UP_AI_VIEW_CATALOG_BUILD keeps these rows.
    /// Plain .NET (System.Data.SqlClient, Regex) so the same file runs in the API and in a console harness.
    /// </summary>
    public static class JoinMiner
    {
        public class Result
        {
            public int Views;              // views read
            public int ViewsWithPairs;     // views that gave at least one pair
            public int Pairs;              // distinct pairs written
            public int Unresolved;         // "x.COL = y.COL" where x or y was not a known table or alias
            public int BadColumn;          // pairs dropped because the column is not on that object
            public List<string> Notes = new List<string>();
        }

        class Pair
        {
            public string ObjA, ColA, ObjB, ColB;
            public int Evidence;
            public string Sample;
        }

        static readonly Regex Comments = new Regex(@"/\*.*?\*/|--[^\r\n]*", RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly Regex Strings = new Regex(@"'(?:[^']|'')*'", RegexOptions.Compiled);
        // FROM x [AS] a | JOIN x [AS] a | , x [AS] a   (schema and brackets optional)
        static readonly Regex Source = new Regex(
            @"(?:\bFROM\b|\bJOIN\b|,)\s*(?:\[?DBO\]?\s*\.\s*)?\[?([A-Z][A-Z0-9_]*)\]?(?:\s+AS)?(?:\s+\[?([A-Z][A-Z0-9_]*)\]?)?",
            RegexOptions.Compiled);
        // a.COL = b.COL
        static readonly Regex Equality = new Regex(
            @"\[?([A-Z][A-Z0-9_]*)\]?\s*\.\s*\[?([A-Z][A-Z0-9_]*)\]?\s*=\s*\[?([A-Z][A-Z0-9_]*)\]?\s*\.\s*\[?([A-Z][A-Z0-9_]*)\]?",
            RegexOptions.Compiled);
        static readonly HashSet<string> NotAnAlias = new HashSet<string> {
            "ON", "WHERE", "LEFT", "RIGHT", "INNER", "OUTER", "FULL", "CROSS", "JOIN", "GROUP", "ORDER", "UNION", "WITH",
            "SELECT", "SET", "HAVING", "AND", "OR", "NOT", "EXISTS", "IN", "AS", "NOLOCK", "APPLY", "PIVOT", "UNPIVOT",
            "WHEN", "THEN", "ELSE", "END", "CASE", "FOR", "OPTION", "EXCEPT", "INTERSECT", "VALUES", "INTO", "TOP",
            "DISTINCT", "ALL", "IS", "NULL", "LIKE", "BETWEEN", "OUTPUT", "DELETE", "UPDATE", "INSERT", "FROM"
        };

        public static Result Run(string connectionString, Action<string> log)
        {
            if (log == null) log = delegate { };
            Result r = new Result();
            HashSet<string> objects = new HashSet<string>();
            Dictionary<string, HashSet<string>> columns = new Dictionary<string, HashSet<string>>();
            List<KeyValuePair<string, string>> views = new List<KeyValuePair<string, string>>();

            using (SqlConnection cn = new SqlConnection(connectionString))
            {
                cn.Open();
                using (SqlCommand cmd = new SqlCommand(
                    "SELECT o.name, c.name FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id " +
                    "JOIN sys.columns c ON c.object_id = o.object_id WHERE s.name = 'dbo' AND o.type IN ('U','V')", cn))
                {
                    cmd.CommandTimeout = 300;
                    using (SqlDataReader rd = cmd.ExecuteReader())
                        while (rd.Read())
                        {
                            string o = rd.GetString(0).ToUpperInvariant();
                            HashSet<string> cols;
                            if (!columns.TryGetValue(o, out cols)) { cols = new HashSet<string>(); columns[o] = cols; objects.Add(o); }
                            cols.Add(rd.GetString(1).ToUpperInvariant());
                        }
                }
                using (SqlCommand cmd = new SqlCommand(
                    "SELECT v.name, m.definition FROM sys.views v JOIN sys.schemas s ON s.schema_id = v.schema_id " +
                    "JOIN sys.sql_modules m ON m.object_id = v.object_id WHERE s.name = 'dbo' AND m.definition IS NOT NULL", cn))
                {
                    cmd.CommandTimeout = 300;
                    using (SqlDataReader rd = cmd.ExecuteReader())
                        while (rd.Read())
                            views.Add(new KeyValuePair<string, string>(rd.GetString(0).ToUpperInvariant(), rd.GetString(1)));
                }
            }
            r.Views = views.Count;
            log("objects " + objects.Count + ", views " + views.Count);

            Dictionary<string, Pair> pairs = new Dictionary<string, Pair>();
            foreach (KeyValuePair<string, string> v in views)
            {
                HashSet<string> seen = new HashSet<string>();
                string text = Strings.Replace(Comments.Replace(v.Value, " "), "''").ToUpperInvariant();

                // alias -> object
                Dictionary<string, string> alias = new Dictionary<string, string>();
                foreach (Match m in Source.Matches(text))
                {
                    string obj = m.Groups[1].Value;
                    if (!objects.Contains(obj)) continue;              // a column after a comma, a derived table, a function
                    string a = m.Groups[2].Success ? m.Groups[2].Value : null;
                    if (a == null || NotAnAlias.Contains(a)) a = obj;
                    alias[a] = obj;
                    alias[obj] = obj;
                }

                foreach (Match m in Equality.Matches(text))
                {
                    string o1, o2;
                    if (!alias.TryGetValue(m.Groups[1].Value, out o1) || !alias.TryGetValue(m.Groups[3].Value, out o2))
                    {
                        if (objects.Contains(m.Groups[1].Value) && objects.Contains(m.Groups[3].Value))
                        { o1 = m.Groups[1].Value; o2 = m.Groups[3].Value; }
                        else { r.Unresolved++; continue; }
                    }
                    if (o1 == o2) continue;
                    string c1 = m.Groups[2].Value, c2 = m.Groups[4].Value;
                    if (!columns[o1].Contains(c1) || !columns[o2].Contains(c2)) { r.BadColumn++; continue; }

                    string oa = o1, ca = c1, ob = o2, cb = c2;
                    if (string.CompareOrdinal(o1, o2) > 0) { oa = o2; ca = c2; ob = o1; cb = c1; }
                    string key = oa + "|" + ca + "|" + ob + "|" + cb;
                    if (!seen.Add(key)) continue;                       // once per view

                    Pair p;
                    if (!pairs.TryGetValue(key, out p))
                    {
                        p = new Pair { ObjA = oa, ColA = ca, ObjB = ob, ColB = cb, Sample = v.Key };
                        pairs[key] = p;
                    }
                    p.Evidence++;
                }
                if (seen.Count > 0) r.ViewsWithPairs++;
            }
            r.Pairs = pairs.Count;
            log("views with pairs " + r.ViewsWithPairs + ", distinct pairs " + r.Pairs +
                ", unresolved " + r.Unresolved + ", bad column " + r.BadColumn);

            DataTable t = new DataTable();
            t.Columns.Add("OBJ_A", typeof(string)); t.Columns.Add("COL_A", typeof(string));
            t.Columns.Add("OBJ_B", typeof(string)); t.Columns.Add("COL_B", typeof(string));
            t.Columns.Add("SRC", typeof(string)); t.Columns.Add("EVIDENCE", typeof(int));
            t.Columns.Add("SAMPLE_VIEW", typeof(string)); t.Columns.Add("BUILT_ON", typeof(DateTime));
            DateTime now = DateTime.Now;
            foreach (Pair p in pairs.Values)
                t.Rows.Add(p.ObjA, p.ColA, p.ObjB, p.ColB, "VIEW", p.Evidence, p.Sample, now);

            using (SqlConnection cn = new SqlConnection(connectionString))
            {
                cn.Open();
                using (SqlTransaction tx = cn.BeginTransaction())
                {
                    using (SqlCommand del = new SqlCommand("DELETE FROM dbo.AI_VIEW_JOIN_HINT WHERE SRC = N'VIEW'", cn, tx))
                    { del.CommandTimeout = 300; del.ExecuteNonQuery(); }
                    using (SqlBulkCopy bulk = new SqlBulkCopy(cn, SqlBulkCopyOptions.Default, tx))
                    {
                        bulk.DestinationTableName = "dbo.AI_VIEW_JOIN_HINT";
                        foreach (DataColumn c in t.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
                        bulk.BulkCopyTimeout = 300;
                        bulk.WriteToServer(t);
                    }
                    tx.Commit();
                }
            }
            log("written " + t.Rows.Count + " VIEW hints");
            return r;
        }
    }
}

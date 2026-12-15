using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MecWise.Blazor.Api.Services.ChatApp.ViewBuilder
{
    /// <summary>
    /// The fact job (7-Dec-2026, View Builder step 3): measures the sources listed in AI_VIEW_FACT_TARGET, per company, and writes
    /// AI_VIEW_FACT and AI_VIEW_FACT_COL. Counts only, never values: rows, different employees, the fewest key columns that make
    /// every row unique, and per column how many rows have a value and how many different values there are.
    /// One read of each source (GROUP BY COMP_CODE), WITH (NOLOCK) so the site is not held up, a time cap per source; a source that
    /// does not answer is tried once more without the per-column distinct counts, then marked slow (itself worth knowing: its
    /// preview will time out too). Plain System.Data.SqlClient, C# 7.3, like JoinMiner. Run offline (tests\fact_miner).
    /// </summary>
    public static class FactMiner
    {
        static readonly Regex Ident = new Regex(@"^[A-Za-z_][A-Za-z0-9_#$@]*$", RegexOptions.Compiled);
        static readonly HashSet<string> NoDistinctTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "TEXT", "NTEXT", "IMAGE", "XML", "VARBINARY", "BINARY", "GEOGRAPHY", "GEOMETRY", "HIERARCHYID", "SQL_VARIANT", "TIMESTAMP", "ROWVERSION" };

        sealed class Col { public string Name, Type; public int MaxLen, No; public bool IsKey; }

        /// <summary>Measures every target (or the one named in only); returns how many were measured. log gets one line per source.</summary>
        public static int Run(string connectionString, Action<string> log, int capSeconds = 180, string only = null)
        {
            var targets = new List<string>();
            using (var cn = new SqlConnection(connectionString))
            using (var cmd = new SqlCommand("SELECT t.OBJ_NAME FROM dbo.AI_VIEW_FACT_TARGET t JOIN dbo.AI_VIEW_CATALOG c ON c.OBJ_NAME = t.OBJ_NAME " +
                                            "WHERE (@O IS NULL OR t.OBJ_NAME = @O) ORDER BY t.OBJ_NAME", cn))
            {
                cmd.Parameters.Add("@O", SqlDbType.NVarChar, 128).Value = (object)only ?? DBNull.Value;
                cn.Open();
                using (var rd = cmd.ExecuteReader()) while (rd.Read()) targets.Add(rd.GetString(0));
            }
            int done = 0;
            foreach (string obj in targets)
            {
                if (!Ident.IsMatch(obj)) { log("skip " + obj + ": not a plain name"); continue; }
                var sw = Stopwatch.StartNew();
                string outcome;
                try { outcome = Measure(connectionString, obj, capSeconds); }
                catch (Exception ex) { outcome = "ERROR " + ex.Message; WriteStatus(connectionString, obj, "error", Short(ex.Message), sw.Elapsed.TotalSeconds); }
                done++;
                log(done + "/" + targets.Count + "  " + obj + "  " + outcome + "  (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)");
            }
            return done;
        }

        static string Measure(string cn, string obj, int capSeconds)
        {
            var cols = Columns(cn, obj);
            if (cols.Count == 0) { WriteStatus(cn, obj, "error", "no columns in the catalogue", 0); return "no columns"; }
            bool hasComp = cols.Any(c => Same(c.Name, "COMP_CODE"));
            bool hasEmpe = cols.Any(c => Same(c.Name, "EMPE_ID"));
            // the catalogue's key columns in order, without the company and the access column: prefixes of these are tried for "unique"
            var keys = cols.Where(c => c.IsKey && !Same(c.Name, "COMP_CODE") && !Same(c.Name, "DATA_ACES_ID")).OrderBy(c => c.No).Select(c => c.Name).ToList();
            var prefixes = new List<List<string>>();
            for (int n = 1; n <= Math.Min(6, keys.Count); n++) prefixes.Add(keys.Take(n).ToList());
            if (keys.Count > 6) prefixes.Add(keys);
            var measured = cols.Where(c => !Same(c.Name, "COMP_CODE")).ToList();

            // three tries: everything; without the per-column distinct counts; the rows and employees only (7-Dec-2026: a 580,000-row
            // view counted in 2 s for one company but not in full, and a view whose columns overflow for some companies' rows is still
            // readable for the others). A timeout goes to the next try, any other failure straight to the last.
            var sw = Stopwatch.StartNew();
            string why = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                bool withDistinct = attempt == 1, rowsOnly = attempt == 3;
                var parts = new List<string> { "COUNT_BIG(*)" };
                if (hasEmpe) parts.Add("COUNT_BIG(DISTINCT [EMPE_ID])");
                if (!rowsOnly)
                {
                    foreach (var p in prefixes) parts.Add("COUNT_BIG(DISTINCT " + KeyExpr(p) + ")");
                    foreach (var c in measured)
                    {
                        parts.Add("SUM(CASE WHEN " + EmptyTest(c) + " THEN 0 ELSE 1 END)");
                        parts.Add(withDistinct && CanDistinct(c) ? "COUNT_BIG(DISTINCT [" + c.Name + "])" : "CAST(NULL AS BIGINT)");
                    }
                }
                string sql = "SELECT " + (hasComp ? "CAST([COMP_CODE] AS NVARCHAR(10))" : "N'*'") + ", " + string.Join(", ", parts) +
                             " FROM dbo.[" + obj + "] WITH (NOLOCK)" + (hasComp ? " GROUP BY [COMP_CODE]" : "") + " OPTION (MAXDOP 2)";
                try
                {
                    var facts = new DataTable();
                    foreach (var name in new[] { "OBJ_NAME", "COMP_CODE", "ROW_CNT", "EMPE_CNT", "KEY_COLS", "KEY_CNT", "STATUS", "NOTE", "SECONDS", "MEASURED_ON" })
                        facts.Columns.Add(name, name == "ROW_CNT" || name == "EMPE_CNT" || name == "KEY_CNT" ? typeof(long) : name == "SECONDS" ? typeof(decimal) : name == "MEASURED_ON" ? typeof(DateTime) : typeof(string));
                    var colFacts = new DataTable();
                    colFacts.Columns.Add("OBJ_NAME", typeof(string)); colFacts.Columns.Add("COMP_CODE", typeof(string)); colFacts.Columns.Add("COL_NAME", typeof(string));
                    colFacts.Columns.Add("FILLED", typeof(long)); colFacts.Columns.Add("DISTINCT_CNT", typeof(long));
                    int companies = 0;
                    using (var c0 = new SqlConnection(cn))
                    using (var cmd = new SqlCommand(sql, c0) { CommandTimeout = capSeconds })
                    {
                        c0.Open();
                        using (var rd = cmd.ExecuteReader())
                            while (rd.Read())
                            {
                                companies++;
                                int i = 0;
                                string comp = rd.IsDBNull(i) ? "" : rd.GetString(i); i++;
                                long rows = rd.GetInt64(i++);
                                object empe = hasEmpe ? (object)rd.GetInt64(i++) : DBNull.Value;
                                // the fewest key columns that make every row unique; else the longest tried, with its count
                                string keyCols = null; long? keyCnt = null;
                                if (!rowsOnly)
                                    foreach (var p in prefixes)
                                    {
                                        long d = rd.GetInt64(i++);
                                        if (keyCols == null && d == rows) { keyCols = string.Join(",", p); keyCnt = d; }
                                        if (keyCols == null && p == prefixes[prefixes.Count - 1]) { keyCols = string.Join(",", p); keyCnt = d; }
                                    }
                                string note = attempt == 1 ? null : attempt == 2 ? "no per-column distinct counts (the full count took too long)"
                                            : "rows only (" + (why ?? "the full count took too long") + ")";
                                facts.Rows.Add(obj, comp, rows, empe, (object)keyCols ?? DBNull.Value, (object)keyCnt ?? DBNull.Value, "ok",
                                               note == null ? DBNull.Value : (object)Short(note), (decimal)Math.Round(sw.Elapsed.TotalSeconds, 1), DateTime.Now);
                                if (!rowsOnly)
                                    foreach (var c in measured)
                                    {
                                        long filled = rd.IsDBNull(i) ? 0 : Convert.ToInt64(rd.GetValue(i)); i++;
                                        object distinct = rd.IsDBNull(i) ? (object)DBNull.Value : rd.GetInt64(i); i++;
                                        colFacts.Rows.Add(obj, comp, c.Name, filled, distinct);
                                    }
                            }
                    }
                    // a source with no rows at all: one whole-source row with 0, so the agent hears "no rows" rather than nothing
                    if (companies == 0)
                        facts.Rows.Add(obj, "*", 0L, hasEmpe ? (object)0L : DBNull.Value, DBNull.Value, DBNull.Value, "ok", "no rows at all",
                                       (decimal)Math.Round(sw.Elapsed.TotalSeconds, 1), DateTime.Now);
                    Replace(cn, obj, facts, colFacts);
                    return "ok: " + (companies == 0 ? "NO ROWS at all" : companies + " compan" + (companies == 1 ? "y" : "ies")) +
                           (attempt == 1 ? "" : attempt == 2 ? " (no distinct counts)" : " (rows only)");
                }
                catch (SqlException ex) when (ex.Number == -2)
                {
                    if (attempt == 3) { WriteStatus(cn, obj, "slow", "no answer within " + capSeconds + " s, even for the rows only", sw.Elapsed.TotalSeconds); return "SLOW"; }
                }
                catch (SqlException ex)
                {
                    // e.g. an overflow in a column some companies' rows hit: the rows may still count; a view that cannot be read at all fails again
                    if (attempt == 3) throw;
                    why = "reading every column failed: " + ex.Message;
                    attempt = 2;
                }
            }
            return "?";
        }

        static string KeyExpr(List<string> cols)
        {
            if (cols.Count == 1) return "[" + cols[0] + "]";
            return "CONCAT(" + string.Join(", N'|', ", cols.Select(c => "CAST([" + c + "] AS NVARCHAR(200))")) + ")";
        }

        /// <summary>True when the row has no value: null, or blank text (a column of blanks is as empty as a column of nulls).</summary>
        static string EmptyTest(Col c)
        {
            string t = (c.Type ?? "").ToUpperInvariant(), n = "[" + c.Name + "]";
            if (t == "TEXT" || t == "NTEXT") return n + " IS NULL OR DATALENGTH(" + n + ") = 0";
            if (t == "NVARCHAR" || t == "VARCHAR" || t == "NCHAR" || t == "CHAR") return n + " IS NULL OR " + n + " = N''";
            return n + " IS NULL";
        }

        static bool CanDistinct(Col c)
        {
            if (NoDistinctTypes.Contains(c.Type ?? "")) return false;
            string t = (c.Type ?? "").ToUpperInvariant();
            if ((t == "NVARCHAR" || t == "VARCHAR" || t == "NCHAR" || t == "CHAR") && (c.MaxLen < 0 || c.MaxLen > 400)) return false;   // remarks and long text
            return true;
        }

        static List<Col> Columns(string cn, string obj)
        {
            var list = new List<Col>();
            using (var c0 = new SqlConnection(cn))
            using (var cmd = new SqlCommand("SELECT COL_NAME, DATA_TYPE, ISNULL(MAX_LEN, 0), COL_NO, IS_KEY FROM dbo.AI_VIEW_CATALOG_COL WHERE OBJ_NAME = @O ORDER BY COL_NO", c0))
            {
                cmd.Parameters.Add("@O", SqlDbType.NVarChar, 128).Value = obj;
                c0.Open();
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                    {
                        string name = rd.GetString(0);
                        if (!Ident.IsMatch(name)) continue;
                        list.Add(new Col { Name = name, Type = rd.GetString(1), MaxLen = rd.GetInt32(2), No = rd.GetInt32(3), IsKey = rd.GetBoolean(4) });
                    }
            }
            return list;
        }

        static void Replace(string cn, string obj, DataTable facts, DataTable colFacts)
        {
            using (var c0 = new SqlConnection(cn))
            {
                c0.Open();
                using (var tx = c0.BeginTransaction())
                {
                    using (var del = new SqlCommand("DELETE FROM dbo.AI_VIEW_FACT_COL WHERE OBJ_NAME = @O; DELETE FROM dbo.AI_VIEW_FACT WHERE OBJ_NAME = @O;", c0, tx))
                    {
                        del.Parameters.Add("@O", SqlDbType.NVarChar, 128).Value = obj;
                        del.ExecuteNonQuery();
                    }
                    foreach (var t in new[] { new { Table = facts, Name = "dbo.AI_VIEW_FACT" }, new { Table = colFacts, Name = "dbo.AI_VIEW_FACT_COL" } })
                    {
                        if (t.Table.Rows.Count == 0) continue;
                        using (var bulk = new SqlBulkCopy(c0, SqlBulkCopyOptions.Default, tx) { DestinationTableName = t.Name })
                        {
                            foreach (DataColumn c in t.Table.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
                            bulk.WriteToServer(t.Table);
                        }
                    }
                    tx.Commit();
                }
            }
        }

        static void WriteStatus(string cn, string obj, string status, string note, double seconds)
        {
            using (var c0 = new SqlConnection(cn))
            using (var cmd = new SqlCommand("DELETE FROM dbo.AI_VIEW_FACT_COL WHERE OBJ_NAME = @O; DELETE FROM dbo.AI_VIEW_FACT WHERE OBJ_NAME = @O; " +
                                            "INSERT INTO dbo.AI_VIEW_FACT (OBJ_NAME, COMP_CODE, STATUS, NOTE, SECONDS, MEASURED_ON) VALUES (@O, N'*', @S, @N, @T, GETDATE());", c0))
            {
                cmd.Parameters.Add("@O", SqlDbType.NVarChar, 128).Value = obj;
                cmd.Parameters.Add("@S", SqlDbType.NVarChar, 20).Value = status;
                cmd.Parameters.Add("@N", SqlDbType.NVarChar, 400).Value = (object)note ?? DBNull.Value;
                cmd.Parameters.Add("@T", SqlDbType.Decimal).Value = (decimal)Math.Round(seconds, 1);
                c0.Open();
                cmd.ExecuteNonQuery();
            }
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        static string Short(string s) { s = (s ?? "").Replace("\r", " ").Replace("\n", " "); return s.Length > 390 ? s.Substring(0, 390) : s; }
    }
}

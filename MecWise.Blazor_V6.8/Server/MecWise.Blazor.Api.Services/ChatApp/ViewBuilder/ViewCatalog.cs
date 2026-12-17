using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Text;

namespace MecWise.Blazor.Api.Services.ChatApp.ViewBuilder
{
    /// <summary>One card of the catalogue (AI_VIEW_CATALOG).</summary>
    public sealed class CatalogObject
    {
        public string Name, Type, Caption, Modules;
        public long? Rows;
        public int Columns, Sensitive, Refs;
        public bool HasCompCode, IsSecure, IsHistory;
        public string MatchedWords;          // search only
        public int WordsHit, WordsAsked;     // search only
        /// <summary>The curated purpose line (AI_VIEW_PURPOSE), or null: what it holds, one row per what, which scope.</summary>
        public string Purpose, Grain, Scope;
        public bool HasPurpose { get { return !string.IsNullOrEmpty(Purpose); } }
        /// <summary>The purpose line marks a known trap (an old module, a customer-specific subset...): avoid it.</summary>
        public bool IsTrap;
        /// <summary>When its data last changed (MAX(TIME_LOG); a view: its newest base table), or null when unknown.</summary>
        public DateTime? LastChange;
        /// <summary>A view's ROW ID table (17-Dec-2026, ROW_ID_FROM): the table it is named after whose whole key it shows - its
        /// IsRowId columns are that key and pick out one row. Null for a table and for a view without one.</summary>
        public string RowIdFrom;
        /// <summary>No change in two years: likely an old module's table, not the one in use.</summary>
        public bool IsStale { get { return LastChange.HasValue && LastChange.Value < DateTime.Now.AddYears(-2); } }
        /// <summary>"last changed Aug 2020" when older than a year, else "".</summary>
        public string AgeText
        {
            get
            {
                if (!LastChange.HasValue || LastChange.Value >= DateTime.Now.AddYears(-1)) return "";
                return (IsStale ? "STALE - no change since " : "last changed ") + LastChange.Value.ToString("MMM yyyy");
            }
        }
        /// <summary>"medical" when the name carries one claim or leave kind (MED, TPT, TRVL...), else null.</summary>
        public string KindInName
        {
            get
            {
                foreach (string tok in (Name ?? "").ToUpperInvariant().Split('_'))
                    switch (tok)
                    {
                        case "MED": case "MEDICAL": return "medical";
                        case "TPT": return "transport";
                        case "TRVL": case "TRAVEL": return "travel";
                        case "PTY": return "petty claims";
                        case "MOBILE": return "mobile phone";
                        case "HOSP": return "hospitalisation";
                        case "OT": return "overtime";
                        case "LTA": return "LTA";
                        case "MC": return "medical certificate";
                    }
                return null;
            }
        }
    }

    /// <summary>One column card (AI_VIEW_CATALOG_COL).</summary>
    public sealed class CatalogColumn
    {
        public string Object, Name, Caption, DataType, SensitiveReason;
        public int No, MaxLen;
        /// <summary>A table's primary-key column; a view's column named like a key column of a table it reads (the AI's key list).</summary>
        public bool IsKey;
        public bool IsSensitive;
        /// <summary>For the map, views only (17-Dec-2026): IsRowId = one of the fields that together pick out one row of the view
        /// (IS_ROW_ID, the key of the table it is named after); IsLink = the key of another table it shows whole (IS_LINK, EMPE_ID of
        /// EMPE_PROFILE). Both false on a database where docs\sql\AI_VIEW_CATALOG.sql has not been run again yet.</summary>
        public bool IsRowId, IsLink;
    }

    /// <summary>MEASURED facts about one source for the user's company (AI_VIEW_FACT, filled by FactMiner; step 3, 7-Dec-2026).
    /// The catalogue's ROW_CNT of a view is its biggest base table's (563,647 for many unrelated views); these are counted on the
    /// source itself, per company.</summary>
    public sealed class SourceFact
    {
        /// <summary>ok, slow (no answer within the job's time cap), error, or none (measured: no rows for this company).</summary>
        public string Status;
        /// <summary>The company the facts are for; "*" for a source without COMP_CODE.</summary>
        public string Comp;
        public long? Rows, Employees, KeyCount;
        /// <summary>The fewest key columns (in key order) that make every row unique, comma-separated; when KeyCount is less than
        /// Rows, all the key columns tried, and they do not.</summary>
        public string KeyCols;
        /// <summary>How the job went when it was not a plain count: "rows only (...)", the error of a source that cannot be read.</summary>
        public string Note;
        /// <summary>Reading it fails whatever the company: a table or view it needs is missing.</summary>
        public bool IsBroken { get { return Status == "error" && (Note ?? "").IndexOf("Invalid object name", StringComparison.OrdinalIgnoreCase) >= 0; } }
        public bool KeyIsUnique { get { return Status == "ok" && Rows.HasValue && Rows.Value > 0 && KeyCount == Rows && Keys.Count > 0; } }
        public List<string> Keys { get { return (KeyCols ?? "").Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).ToList(); } }

        /// <summary>"959 rows for your company, one per employee" - a few words for the agent; null when nothing useful is known.</summary>
        public string Short()
        {
            if (Status == "none") return "NO ROWS for your company";
            if (Status == "slow") return "SLOW to read (minutes to count; its preview cannot be checked)";
            if (IsBroken) return "BROKEN: reading it fails (a table or view it needs is missing)";
            if (Status != "ok" || !Rows.HasValue) return null;
            string s = Rows.Value.ToString("#,##0") + " rows" + (Comp == "*" ? "" : " for your company");
            if (Employees.HasValue && Employees.Value > 0 && Rows.Value > 0)
                s += Employees.Value == Rows.Value ? ", one per employee"
                   : ", " + Employees.Value.ToString("#,##0") + " employees (about " + ((double)Rows.Value / Employees.Value).ToString("0.#") + " rows each)";
            return s;
        }

        /// <summary>What makes one row: "a row is unique by EMPE_ID + LEAV_TYPE", or that the key columns do not make it unique; null when unknown.</summary>
        public string Identity()
        {
            if (Status != "ok" || !Rows.HasValue || Rows.Value == 0 || Keys.Count == 0) return null;
            if (KeyIsUnique) return "a row is unique by " + string.Join(" + ", Keys);
            return "its key columns (" + string.Join(", ", Keys) + ") do not make a row unique: " + (KeyCount ?? 0).ToString("#,##0") + " different for " + Rows.Value.ToString("#,##0") + " rows";
        }
    }

    /// <summary>One column's measured facts for the user's company (AI_VIEW_FACT_COL): rows with a value, different values.</summary>
    public sealed class ColumnFact { public long Filled; public long? Distinct; }

    /// <summary>One join hint (AI_VIEW_JOIN_HINT): A.ColA = B.ColB, seen in Evidence places.</summary>
    public sealed class JoinHint
    {
        public string ObjA, ColA, ObjB, ColB, Source, SampleView;
        public int Evidence;
    }

    /// <summary>A table or view that joins to one on the map - or, for an empty map, a good place to start: the map's "+ Add table"
    /// suggestions (4-Dec-2026). Via = the map's table it joins to, ViaColumn = that table's column, Column = its own.</summary>
    public sealed class CatalogNeighbour
    {
        public string Name, Type, Caption, Purpose, Via, ViaColumn, Column, Source;
        public long? Rows;
        public bool IsSecure;
        public int Evidence;
    }

    /// <summary>
    /// Reads the View Builder's catalogue ("index cards"): names, captions and counts only, never data.
    /// Built by docs/sql/AI_VIEW_CATALOG.sql. Plain SqlClient so the same file runs in the API and in a console.
    /// </summary>
    public sealed class ViewCatalog
    {
        private readonly string _cn;
        private readonly Dictionary<string, CatalogObject> _objects = new Dictionary<string, CatalogObject>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, CatalogColumn>> _columns = new Dictionary<string, Dictionary<string, CatalogColumn>>(StringComparer.OrdinalIgnoreCase);

        public ViewCatalog(string connectionString) { _cn = connectionString; }

        /// <summary>The user's company: the measured facts (Fact, ColumnFacts) are read for it.</summary>
        public string CompCode = "";
        private readonly Dictionary<string, SourceFact> _facts = new Dictionary<string, SourceFact>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, ColumnFact>> _colFacts = new Dictionary<string, Dictionary<string, ColumnFact>>(StringComparer.OrdinalIgnoreCase);
        private bool _noFacts;      // AI_VIEW_FACT is not on this database (docs\sql\AI_VIEW_FACT.sql not run): no facts, no error

        /// <summary>The measured facts of one source for the user's company, or null when it was not measured.</summary>
        public SourceFact Fact(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            LoadFacts(new[] { name });
            SourceFact f;
            return _facts.TryGetValue(name.Trim(), out f) ? f : null;
        }

        /// <summary>Reads the facts of several sources in one go (FindTables' candidates). A source the job measured for other
        /// companies but not this one has no rows here: Status "none".</summary>
        public void LoadFacts(IEnumerable<string> names)
        {
            var want = (names ?? new string[0]).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
                       .Where(n => !_facts.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
            if (want.Count == 0) return;
            foreach (string n in want) _facts[n] = null;
            if (_noFacts) return;
            var rows = new List<Tuple<string, SourceFact>>();
            try
            {
                using (var cn = new SqlConnection(_cn))
                using (var cmd = new SqlCommand { Connection = cn, CommandTimeout = 10 })
                {
                    var ps = new List<string>();
                    for (int i = 0; i < want.Count; i++) { ps.Add("@N" + i); cmd.Parameters.Add("@N" + i, SqlDbType.NVarChar, 128).Value = want[i]; }
                    cmd.Parameters.Add("@C", SqlDbType.NVarChar, 10).Value = CompCode ?? "";
                    // the company's row, the whole-source row (no COMP_CODE, or slow / error), and one other company's row (measured at all?)
                    cmd.CommandText = "SELECT f.OBJ_NAME, f.COMP_CODE, f.ROW_CNT, f.EMPE_CNT, f.KEY_COLS, f.KEY_CNT, f.STATUS, f.NOTE FROM dbo.AI_VIEW_FACT f " +
                                      "WHERE f.OBJ_NAME IN (" + string.Join(", ", ps) + ") AND (f.COMP_CODE IN (@C, N'*') " +
                                      "OR f.COMP_CODE = (SELECT MIN(g.COMP_CODE) FROM dbo.AI_VIEW_FACT g WHERE g.OBJ_NAME = f.OBJ_NAME))";
                    cn.Open();
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read())
                            rows.Add(Tuple.Create(rd.GetString(0), new SourceFact
                            {
                                Comp = rd.GetString(1), Rows = rd.IsDBNull(2) ? (long?)null : rd.GetInt64(2), Employees = rd.IsDBNull(3) ? (long?)null : rd.GetInt64(3),
                                KeyCols = rd.IsDBNull(4) ? null : rd.GetString(4), KeyCount = rd.IsDBNull(5) ? (long?)null : rd.GetInt64(5), Status = rd.GetString(6),
                                Note = rd.IsDBNull(7) ? null : rd.GetString(7)
                            }));
                }
            }
            catch (SqlException ex) when (ex.Number == 208) { _noFacts = true; return; }       // invalid object name
            catch (Exception) { return; }                                                      // facts help; without them the agent works as before
            foreach (var g in rows.GroupBy(r => r.Item1, StringComparer.OrdinalIgnoreCase))
            {
                string name = want.First(w => string.Equals(w, g.Key, StringComparison.OrdinalIgnoreCase));
                var mine = g.Select(r => r.Item2).FirstOrDefault(f => string.Equals(f.Comp, CompCode ?? "", StringComparison.OrdinalIgnoreCase));
                var whole = g.Select(r => r.Item2).FirstOrDefault(f => f.Comp == "*");
                // a source with no rows at all is "none" for every company
                if (mine == null && whole != null && whole.Status == "ok" && (whole.Rows ?? 0) == 0) whole = null;
                _facts[name] = mine ?? whole ?? new SourceFact { Status = "none", Comp = CompCode ?? "", Rows = 0 };
            }
        }

        /// <summary>Per column of one source: rows with a value and different values, for the user's company (empty when not measured).</summary>
        public Dictionary<string, ColumnFact> ColumnFacts(string name)
        {
            var map = new Dictionary<string, ColumnFact>(StringComparer.OrdinalIgnoreCase);
            var f = Fact(name);
            if (f == null || f.Status != "ok") return map;
            Dictionary<string, ColumnFact> known;
            if (_colFacts.TryGetValue(name.Trim(), out known)) return known;
            try
            {
                using (var cn = new SqlConnection(_cn))
                using (var cmd = new SqlCommand("SELECT COL_NAME, FILLED, DISTINCT_CNT FROM dbo.AI_VIEW_FACT_COL WHERE OBJ_NAME = @N AND COMP_CODE = @C", cn))
                {
                    cmd.CommandTimeout = 10;
                    cmd.Parameters.Add("@N", SqlDbType.NVarChar, 128).Value = name.Trim();
                    cmd.Parameters.Add("@C", SqlDbType.NVarChar, 10).Value = f.Comp;
                    cn.Open();
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read())
                            map[rd.GetString(0)] = new ColumnFact { Filled = rd.IsDBNull(1) ? 0 : rd.GetInt64(1), Distinct = rd.IsDBNull(2) ? (long?)null : rd.GetInt64(2) };
                }
            }
            catch (Exception) { }
            _colFacts[name.Trim()] = map;
            return map;
        }

        /// <summary>Words -> the best matching objects (CF_AI_VIEW_SEARCH).</summary>
        public List<CatalogObject> Search(string ask, int top)
        {
            var list = new List<CatalogObject>();
            if (string.IsNullOrWhiteSpace(ask)) return list;
            using (var cn = new SqlConnection(_cn))
            using (var cmd = new SqlCommand("SELECT OBJ_NAME, OBJ_TYPE, CAPTION, ROW_CNT, COL_CNT, SENS_CNT, IS_SECURE, IS_HISTORY, REF_CNT, WORDS_HIT, WORDS_ASKED, SCORE, MATCHED, PURPOSE, GRAIN, SCOPE, LAST_CHANGE, PREFER " +
                                            "FROM dbo.CF_AI_VIEW_SEARCH(@ASK, @TOP) ORDER BY WORDS_HIT DESC, SCORE DESC, REF_CNT DESC, LEN(OBJ_NAME) - LEN(REPLACE(OBJ_NAME, '_', '')), OBJ_NAME", cn))
            {
                cmd.Parameters.Add("@ASK", SqlDbType.NVarChar, 400).Value = ask.Length > 400 ? ask.Substring(0, 400) : ask;
                cmd.Parameters.Add("@TOP", SqlDbType.Int).Value = top;
                cmd.CommandTimeout = 30;
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                    {
                        var o = new CatalogObject
                        {
                            Name = rd.GetString(0), Type = rd.GetString(1), Caption = rd.IsDBNull(2) ? "" : rd.GetString(2),
                            Rows = rd.IsDBNull(3) ? (long?)null : rd.GetInt64(3), Columns = rd.GetInt32(4), Sensitive = rd.GetInt32(5),
                            IsSecure = rd.GetBoolean(6), IsHistory = rd.GetBoolean(7), Refs = rd.GetInt32(8),
                            WordsHit = rd.GetInt32(9), WordsAsked = rd.GetInt32(10), MatchedWords = rd.IsDBNull(12) ? "" : rd.GetString(12),
                            Purpose = rd.IsDBNull(13) ? null : rd.GetString(13), Grain = rd.IsDBNull(14) ? null : rd.GetString(14), Scope = rd.IsDBNull(15) ? null : rd.GetString(15),
                            LastChange = rd.IsDBNull(16) ? (DateTime?)null : rd.GetDateTime(16),
                            IsTrap = !rd.IsDBNull(17) && !rd.GetBoolean(17)
                        };
                        list.Add(o);
                        _objects[o.Name] = o;
                    }
            }
            return list;
        }

        /// <summary>The card of one object, or null when the name is not in the catalogue.</summary>
        public CatalogObject Get(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            CatalogObject o;
            if (_objects.TryGetValue(name, out o) && o.Modules != null) return o;
            // ROW_ID_FROM (17-Dec-2026) is read when the database has it; where docs\sql\AI_VIEW_CATALOG.sql has not been run again
            // yet, the cards are read without it (no ROW ID table)
            for (bool rowId = true; ; rowId = false)
            {
                try
                {
                    using (var cn = new SqlConnection(_cn))
                    using (var cmd = new SqlCommand("SELECT c.OBJ_NAME, c.OBJ_TYPE, c.CAPTION, c.ROW_CNT, c.COL_CNT, c.SENS_CNT, c.IS_SECURE, c.IS_HISTORY, c.REF_CNT, c.HAS_COMP_CODE, c.MDULE_IDS, " +
                                                    "p.PURPOSE, p.GRAIN, p.SCOPE, c.LAST_CHANGE, p.PREFER" + (rowId ? ", c.ROW_ID_FROM" : "") +
                                                    " FROM dbo.AI_VIEW_CATALOG c LEFT JOIN dbo.AI_VIEW_PURPOSE p ON p.OBJ_NAME = c.OBJ_NAME WHERE c.OBJ_NAME = @N", cn))
                    {
                        cmd.Parameters.Add("@N", SqlDbType.NVarChar, 128).Value = name;
                        cn.Open();
                        using (var rd = cmd.ExecuteReader())
                        {
                            if (!rd.Read()) { _objects.Remove(name); return null; }
                            o = new CatalogObject
                            {
                                Name = rd.GetString(0), Type = rd.GetString(1), Caption = rd.IsDBNull(2) ? "" : rd.GetString(2),
                                Rows = rd.IsDBNull(3) ? (long?)null : rd.GetInt64(3), Columns = rd.GetInt32(4), Sensitive = rd.GetInt32(5),
                                IsSecure = rd.GetBoolean(6), IsHistory = rd.GetBoolean(7), Refs = rd.GetInt32(8), HasCompCode = rd.GetBoolean(9),
                                Modules = rd.IsDBNull(10) ? "" : rd.GetString(10),
                                Purpose = rd.IsDBNull(11) ? null : rd.GetString(11), Grain = rd.IsDBNull(12) ? null : rd.GetString(12), Scope = rd.IsDBNull(13) ? null : rd.GetString(13),
                                LastChange = rd.IsDBNull(14) ? (DateTime?)null : rd.GetDateTime(14),
                                IsTrap = !rd.IsDBNull(15) && !rd.GetBoolean(15),
                                RowIdFrom = rowId && !rd.IsDBNull(16) ? rd.GetString(16) : null
                            };
                        }
                    }
                    break;
                }
                catch (SqlException ex) when (rowId && ex.Number == 207) { }   // invalid column name: the older cards
            }
            _objects[o.Name] = o;
            return o;
        }

        /// <summary>The columns of one object, in column order (empty when the name is unknown).</summary>
        public List<CatalogColumn> Columns(string name)
        {
            var map = ColumnMap(name);
            var list = new List<CatalogColumn>(map.Values);
            list.Sort((a, b) => a.No.CompareTo(b.No));
            return list;
        }

        private readonly Dictionary<string, bool> _codeLists = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Is there a code list of this name in MecWise's general code table (SV_MF_DEFA.FIELD_NAME, any company)? For the
        /// CODE_DESC calculated column (7-Dec-2026): a wrong name would give empty descriptions without a word.</summary>
        public bool CodeListExists(string list)
        {
            if (string.IsNullOrWhiteSpace(list)) return false;
            bool known;
            if (_codeLists.TryGetValue(list.Trim(), out known)) return known;
            using (var cn = new SqlConnection(_cn))
            using (var cmd = new SqlCommand("SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.SV_MF_DEFA WHERE FIELD_NAME = @F) THEN 1 ELSE 0 END", cn))
            {
                cmd.CommandTimeout = 10;
                cmd.Parameters.Add("@F", SqlDbType.NVarChar, 100).Value = list.Trim();
                cn.Open();
                known = Convert.ToInt32(cmd.ExecuteScalar()) == 1;
            }
            _codeLists[list.Trim()] = known;
            return known;
        }

        /// <summary>One column card, or null.</summary>
        public CatalogColumn Column(string objectName, string columnName)
        {
            if (string.IsNullOrWhiteSpace(columnName)) return null;
            CatalogColumn c;
            return ColumnMap(objectName).TryGetValue(columnName.Trim(), out c) ? c : null;
        }

        private Dictionary<string, CatalogColumn> ColumnMap(string name)
        {
            Dictionary<string, CatalogColumn> map;
            if (name != null && _columns.TryGetValue(name.Trim(), out map)) return map;
            map = new Dictionary<string, CatalogColumn>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(name)) return map;
            // IS_ROW_ID and IS_LINK (17-Dec-2026) are read when the database has them, as ROW_ID_FROM in Get
            for (bool rowId = true; ; rowId = false)
            {
                try
                {
                    using (var cn = new SqlConnection(_cn))
                    using (var cmd = new SqlCommand("SELECT COL_NAME, COL_NO, CAPTION, DATA_TYPE, MAX_LEN, IS_KEY, IS_SENSITIVE, SENS_REASON" + (rowId ? ", IS_ROW_ID, IS_LINK" : "") +
                                                    " FROM dbo.AI_VIEW_CATALOG_COL WHERE OBJ_NAME = @N ORDER BY COL_NO", cn))
                    {
                        cmd.Parameters.Add("@N", SqlDbType.NVarChar, 128).Value = name.Trim();
                        cn.Open();
                        using (var rd = cmd.ExecuteReader())
                            while (rd.Read())
                            {
                                var c = new CatalogColumn
                                {
                                    Object = name.Trim(), Name = rd.GetString(0), No = rd.GetInt32(1), Caption = rd.IsDBNull(2) ? "" : rd.GetString(2),
                                    DataType = rd.GetString(3), MaxLen = rd.IsDBNull(4) ? 0 : rd.GetInt32(4), IsKey = rd.GetBoolean(5),
                                    IsSensitive = rd.GetBoolean(6), SensitiveReason = rd.IsDBNull(7) ? null : rd.GetString(7),
                                    IsRowId = rowId && rd.GetBoolean(8), IsLink = rowId && rd.GetBoolean(9)
                                };
                                map[c.Name] = c;
                            }
                    }
                    break;
                }
                catch (SqlException ex) when (rowId && ex.Number == 207) { map.Clear(); }   // invalid column name: the older cards
            }
            _columns[name.Trim()] = map;
            return map;
        }

        /// <summary>The join hints touching one object, strongest first (FK, then the ones most views use, then name matches).
        /// COMP_CODE-only hints are left out: the program adds the company match itself.</summary>
        public List<JoinHint> Hints(string name, int top)
        {
            var list = new List<JoinHint>();
            if (string.IsNullOrWhiteSpace(name)) return list;
            using (var cn = new SqlConnection(_cn))
            using (var cmd = new SqlCommand("SELECT TOP (@TOP) OBJ_A, COL_A, OBJ_B, COL_B, SRC, EVIDENCE, SAMPLE_VIEW FROM dbo.AI_VIEW_JOIN_HINT " +
                                            "WHERE (OBJ_A = @N OR OBJ_B = @N) AND COL_A <> 'COMP_CODE' " +
                                            "ORDER BY CASE SRC WHEN 'FK' THEN 0 WHEN 'VIEW' THEN 1 ELSE 2 END, EVIDENCE DESC, OBJ_A, OBJ_B", cn))
            {
                cmd.Parameters.Add("@N", SqlDbType.NVarChar, 128).Value = name.Trim();
                cmd.Parameters.Add("@TOP", SqlDbType.Int).Value = top;
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                        list.Add(new JoinHint { ObjA = rd.GetString(0), ColA = rd.GetString(1), ObjB = rd.GetString(2), ColB = rd.GetString(3),
                                                Source = rd.GetString(4), Evidence = rd.GetInt32(5), SampleView = rd.IsDBNull(6) ? null : rd.GetString(6) });
            }
            return list;
        }

        /// <summary>The join hints between two objects (either direction), strongest first.</summary>
        public List<JoinHint> HintsBetween(string a, string b)
        {
            var list = new List<JoinHint>();
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return list;
            using (var cn = new SqlConnection(_cn))
            using (var cmd = new SqlCommand("SELECT OBJ_A, COL_A, OBJ_B, COL_B, SRC, EVIDENCE, SAMPLE_VIEW FROM dbo.AI_VIEW_JOIN_HINT " +
                                            "WHERE ((OBJ_A = @A AND OBJ_B = @B) OR (OBJ_A = @B AND OBJ_B = @A)) AND COL_A <> 'COMP_CODE' " +
                                            "ORDER BY CASE SRC WHEN 'FK' THEN 0 WHEN 'VIEW' THEN 1 ELSE 2 END, EVIDENCE DESC", cn))
            {
                cmd.Parameters.Add("@A", SqlDbType.NVarChar, 128).Value = a.Trim();
                cmd.Parameters.Add("@B", SqlDbType.NVarChar, 128).Value = b.Trim();
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                        list.Add(new JoinHint { ObjA = rd.GetString(0), ColA = rd.GetString(1), ObjB = rd.GetString(2), ColB = rd.GetString(3),
                                                Source = rd.GetString(4), Evidence = rd.GetInt32(5), SampleView = rd.IsDBNull(6) ? null : rd.GetString(6) });
            }
            return list;
        }

        /// <summary>The tables and views that join to any of the given ones, one row each (its strongest join), best first: a purpose
        /// line (the catalogue's curated sources) first, then foreign keys, then the joins most views use, then the most used objects.
        /// History objects, the ones marked as traps and the given ones themselves are left out. No names: the purposed objects most
        /// views use (good places to start).</summary>
        public List<CatalogNeighbour> Neighbours(IList<string> names, int top)
        {
            var list = new List<CatalogNeighbour>();
            var given = (names ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Take(8).ToList();
            string sql;
            if (given.Count == 0)
                sql = "SELECT TOP (@TOP) c.OBJ_NAME, c.OBJ_TYPE, c.CAPTION, c.ROW_CNT, c.IS_SECURE, p.PURPOSE, NULL, NULL, NULL, NULL, 0 " +
                      "FROM dbo.AI_VIEW_CATALOG c JOIN dbo.AI_VIEW_PURPOSE p ON p.OBJ_NAME = c.OBJ_NAME " +
                      "WHERE c.IS_HISTORY = 0 AND ISNULL(p.PREFER, 1) = 1 AND p.PURPOSE IS NOT NULL ORDER BY c.REF_CNT DESC, c.OBJ_NAME";
            else
                sql = ";WITH m AS (" + string.Join(" UNION ALL ", given.Select((n, i) => "SELECT @N" + i + " AS N")) + "), " +
                      "h AS (SELECT CASE WHEN j.OBJ_A = m.N THEN j.OBJ_B ELSE j.OBJ_A END AS O, m.N AS P, " +
                      "CASE WHEN j.OBJ_A = m.N THEN j.COL_A ELSE j.COL_B END AS PCOL, CASE WHEN j.OBJ_A = m.N THEN j.COL_B ELSE j.COL_A END AS OCOL, j.SRC, j.EVIDENCE, " +
                      "ROW_NUMBER() OVER (PARTITION BY CASE WHEN j.OBJ_A = m.N THEN j.OBJ_B ELSE j.OBJ_A END " +
                      "ORDER BY CASE j.SRC WHEN 'FK' THEN 0 WHEN 'VIEW' THEN 1 ELSE 2 END, j.EVIDENCE DESC, m.N) AS RN " +
                      "FROM dbo.AI_VIEW_JOIN_HINT j JOIN m ON (j.OBJ_A = m.N OR j.OBJ_B = m.N) WHERE j.COL_A <> 'COMP_CODE') " +
                      "SELECT TOP (@TOP) h.O, c.OBJ_TYPE, c.CAPTION, c.ROW_CNT, c.IS_SECURE, p.PURPOSE, h.P, h.PCOL, h.OCOL, h.SRC, h.EVIDENCE " +
                      "FROM h JOIN dbo.AI_VIEW_CATALOG c ON c.OBJ_NAME = h.O LEFT JOIN dbo.AI_VIEW_PURPOSE p ON p.OBJ_NAME = h.O " +
                      "WHERE h.RN = 1 AND NOT EXISTS (SELECT 1 FROM m WHERE m.N = h.O) AND c.IS_HISTORY = 0 AND ISNULL(p.PREFER, 1) = 1 " +
                      "ORDER BY CASE WHEN p.PURPOSE IS NULL THEN 1 ELSE 0 END, CASE h.SRC WHEN 'FK' THEN 0 WHEN 'VIEW' THEN 1 ELSE 2 END, h.EVIDENCE DESC, c.REF_CNT DESC, h.O";
            using (var cn = new SqlConnection(_cn))
            using (var cmd = new SqlCommand(sql, cn))
            {
                cmd.Parameters.Add("@TOP", SqlDbType.Int).Value = Math.Max(1, Math.Min(top, 30));
                for (int i = 0; i < given.Count; i++) cmd.Parameters.Add("@N" + i, SqlDbType.NVarChar, 128).Value = given[i];
                cmd.CommandTimeout = 30;
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                        list.Add(new CatalogNeighbour
                        {
                            Name = rd.GetString(0), Type = rd.GetString(1), Caption = rd.IsDBNull(2) ? "" : rd.GetString(2),
                            Rows = rd.IsDBNull(3) ? (long?)null : rd.GetInt64(3), IsSecure = rd.GetBoolean(4), Purpose = rd.IsDBNull(5) ? null : rd.GetString(5),
                            Via = rd.IsDBNull(6) ? null : rd.GetString(6), ViaColumn = rd.IsDBNull(7) ? null : rd.GetString(7),
                            Column = rd.IsDBNull(8) ? null : rd.GetString(8), Source = rd.IsDBNull(9) ? null : rd.GetString(9),
                            Evidence = rd.IsDBNull(10) ? 0 : rd.GetInt32(10)
                        });
            }
            return list;
        }

        /// <summary>Objects that have a hint to BOTH a and b: a bridge when they have no direct join. Up to 5, best first.</summary>
        public List<string> Bridges(string a, string b)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return list;
            using (var cn = new SqlConnection(_cn))
            using (var cmd = new SqlCommand(
                "SELECT TOP 5 x.O FROM " +
                "(SELECT CASE WHEN OBJ_A = @A THEN OBJ_B ELSE OBJ_A END AS O, MAX(EVIDENCE) AS E FROM dbo.AI_VIEW_JOIN_HINT WHERE (OBJ_A = @A OR OBJ_B = @A) AND COL_A <> 'COMP_CODE' GROUP BY CASE WHEN OBJ_A = @A THEN OBJ_B ELSE OBJ_A END) x " +
                "JOIN (SELECT CASE WHEN OBJ_A = @B THEN OBJ_B ELSE OBJ_A END AS O, MAX(EVIDENCE) AS E FROM dbo.AI_VIEW_JOIN_HINT WHERE (OBJ_A = @B OR OBJ_B = @B) AND COL_A <> 'COMP_CODE' GROUP BY CASE WHEN OBJ_A = @B THEN OBJ_B ELSE OBJ_A END) y ON y.O = x.O " +
                "JOIN dbo.AI_VIEW_CATALOG c ON c.OBJ_NAME = x.O WHERE c.IS_HISTORY = 0 ORDER BY x.E + y.E DESC, c.REF_CNT DESC", cn))
            {
                cmd.Parameters.Add("@A", SqlDbType.NVarChar, 128).Value = a.Trim();
                cmd.Parameters.Add("@B", SqlDbType.NVarChar, 128).Value = b.Trim();
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read()) list.Add(rd.GetString(0));
            }
            return list;
        }

        /// <summary>A short description of a number of rows for people: 12,048 or "no count" for a view.</summary>
        public static string RowsText(long? rows)
        {
            return rows.HasValue ? rows.Value.ToString("#,##0") + " rows" : "row count unknown";
        }
    }
}

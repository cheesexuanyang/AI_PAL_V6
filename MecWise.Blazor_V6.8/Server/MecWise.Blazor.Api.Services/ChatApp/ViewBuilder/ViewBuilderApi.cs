using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.ViewBuilder
{
    /// <summary>
    /// The View Builder SCREEN's questions, answered as JSON (4-Dec-2026): search the catalogue, describe a table, suggest joins,
    /// build + preview a plan. The same catalogue and builder the agent uses, so the screen and the agent always agree on the SQL.
    /// Unlike the agent's tools, Build can return the preview's first rows: the screen is for admins, the AI never sees them.
    /// No Semantic Kernel or web dependency: the screen's server BO and the dev host both call it.
    /// </summary>
    public static class ViewBuilderApi
    {
        public static JArray Search(ViewCatalog cat, string q)
        {
            var arr = new JArray();
            foreach (var h in cat.Search(q ?? "", 12))
                arr.Add(new JObject
                {
                    ["name"] = h.Name, ["type"] = h.Type, ["caption"] = h.Caption, ["rows"] = h.Rows.HasValue ? (JToken)h.Rows.Value : JValue.CreateNull(),
                    ["cols"] = h.Columns, ["sens"] = h.Sensitive, ["refs"] = h.Refs, ["secure"] = h.IsSecure, ["history"] = h.IsHistory,
                    ["stale"] = h.IsStale, ["age"] = h.AgeText, ["purpose"] = h.Purpose, ["grain"] = h.Grain, ["scope"] = h.Scope,
                    ["kind"] = h.KindInName, ["trap"] = h.IsTrap, ["matched"] = h.MatchedWords, ["hit"] = h.WordsHit, ["asked"] = h.WordsAsked
                });
            return arr;
        }

        public static JObject Describe(ViewCatalog cat, string name)
        {
            var c = cat.Get(name);
            if (c == null) return new JObject { ["ok"] = false, ["error"] = "\"" + name + "\" is not in the catalogue." };
            var cols = new JArray();
            bool isView = string.Equals(c.Type, "VIEW", StringComparison.OrdinalIgnoreCase);
            foreach (var k in cat.Columns(c.Name))
                cols.Add(new JObject
                {
                    // for the map (17-Dec-2026): a view's "key" is its ROW ID (the fields that pick out one row; the catalogue's IsKey
                    // of a view is only "named like a key somewhere", the AI's list) and "link" the key of another table it shows
                    // whole; the map marks the ROW ID and keeps both on top of the card
                    ["name"] = k.Name, ["caption"] = k.Caption, ["type"] = k.DataType, ["maxLen"] = k.MaxLen, ["key"] = isView ? k.IsRowId : k.IsKey,
                    ["link"] = isView && k.IsLink, ["sens"] = k.IsSensitive, ["reason"] = k.SensitiveReason
                });
            var hints = new JArray();
            foreach (var h in cat.Hints(c.Name, 40))
            {
                bool aIsMe = string.Equals(h.ObjA, c.Name, StringComparison.OrdinalIgnoreCase);
                hints.Add(new JObject
                {
                    ["other"] = aIsMe ? h.ObjB : h.ObjA, ["col"] = aIsMe ? h.ColA : h.ColB, ["otherCol"] = aIsMe ? h.ColB : h.ColA,
                    ["source"] = h.Source, ["evidence"] = h.Evidence
                });
            }
            return new JObject
            {
                ["ok"] = true, ["name"] = c.Name, ["type"] = c.Type, ["caption"] = c.Caption, ["rows"] = c.Rows.HasValue ? (JToken)c.Rows.Value : JValue.CreateNull(),
                ["hasComp"] = c.HasCompCode, ["secure"] = c.IsSecure, ["history"] = c.IsHistory, ["stale"] = c.IsStale, ["age"] = c.AgeText,
                ["purpose"] = c.Purpose, ["grain"] = c.Grain, ["scope"] = c.Scope, ["kind"] = c.KindInName, ["trap"] = c.IsTrap,
                ["rowIdFrom"] = c.RowIdFrom == null ? JValue.CreateNull() : (JToken)c.RowIdFrom, ["columns"] = cols, ["hints"] = hints
            };
        }

        /// <summary>For every pair of the given tables: the known joins (strongest first), or bridge tables when there is none.
        /// 9-Dec-2026: the parts of one document number are ONE option (DocKey.Choices) - colA / colB its RUN_NO pair, "pairs" all of
        /// them, "doc" true - so the map joins on the whole number; other options carry one pair.</summary>
        public static JArray Joins(ViewCatalog cat, string names)
        {
            var list = (names ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0)
                                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            var arr = new JArray();
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                {
                    var hints = cat.HintsBetween(list[i], list[j]);
                    var pair = new JObject { ["a"] = list[i], ["b"] = list[j] };
                    var opts = new JArray();
                    foreach (var c in DocKey.Choices(list[i], list[j], hints, (t, col) => cat.Column(t, col) != null).Take(5))
                    {
                        var main = c.Pairs.LastOrDefault(p => !p.Item1.EndsWith("COMP_CODE", StringComparison.OrdinalIgnoreCase)) ?? c.Pairs[0];
                        var o = new JObject
                        {
                            ["colA"] = main.Item1, ["colB"] = main.Item2, ["source"] = c.Source, ["evidence"] = c.Evidence, ["sample"] = c.SampleView
                        };
                        if (c.Pairs.Count > 1 || c.DocNumber)
                        {
                            o["pairs"] = new JArray(c.Pairs.Select(p => (object)new JArray(p.Item1, p.Item2)).ToArray());
                            o["doc"] = c.DocNumber;
                        }
                        opts.Add(o);
                    }
                    pair["options"] = opts;
                    if (opts.Count == 0) pair["bridges"] = new JArray(cat.Bridges(list[i], list[j]).Cast<object>().ToArray());
                    arr.Add(pair);
                }
            return arr;
        }

        /// <summary>The map's "+ Add table" list before anything is typed (4-Dec-2026): the tables and views that join to the ones on
        /// the map (names separated by commas), best first. No names (an empty map): good places to start.</summary>
        public static JArray Neighbours(ViewCatalog cat, string names, int top)
        {
            var list = (names ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0)
                                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            var arr = new JArray();
            foreach (var n in cat.Neighbours(list, top))
                arr.Add(new JObject
                {
                    ["name"] = n.Name, ["type"] = n.Type, ["caption"] = n.Caption, ["rows"] = n.Rows.HasValue ? (JToken)n.Rows.Value : JValue.CreateNull(),
                    ["secure"] = n.IsSecure, ["purpose"] = n.Purpose, ["via"] = n.Via, ["viaCol"] = n.ViaColumn, ["col"] = n.Column,
                    ["source"] = n.Source, ["evidence"] = n.Evidence
                });
            return arr;
        }

        /// <summary>The plan -> checked SQL -> preview. keepRows: the screen (an admin) sees the first rows; never set for the agent.</summary>
        public static JObject Build(ViewCatalog cat, string connectionString, string compCode, string planJson, bool keepRows)
        {
            string err;
            var plan = ViewPlan.Parse(planJson, out err);
            if (plan == null) return new JObject { ["ok"] = false, ["errors"] = new JArray(err) };
            ViewSql v;
            try { v = ViewSqlBuilder.Build(plan, cat); }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The builder failed: " + ex.Message) }; }

            var res = new JObject
            {
                ["ok"] = v.Ok,
                ["errors"] = new JArray(v.Errors.Cast<object>().ToArray()),
                ["warnings"] = new JArray(v.Warnings.Cast<object>().ToArray()),
                ["sensitive"] = new JArray(v.SensitiveColumns.Cast<object>().ToArray()),
                ["grouped"] = v.IsGrouped,
                ["groups"] = new JArray(v.GroupColumns.Cast<object>().ToArray()),
                ["aliases"] = JObject.FromObject(v.Aliases),
                // every join as the SQL has it (9-Dec-2026): the map's join box shows these, and puts the pairs the program added
                // (since 17-Dec-2026 only the company match of a link through another document's number) into the design
                ["joins"] = JoinsJson(v)
            };
            if (!v.Ok) return res;
            res["sql"] = ViewSqlBuilder.Readable(v);
            var cols = new JArray();
            foreach (var c in v.Columns)
            {
                var co = new JObject { ["alias"] = c.Alias, ["table"] = c.Table, ["column"] = c.Column, ["caption"] = c.Caption, ["agg"] = c.Agg, ["part"] = c.Part ?? "" };
                // a calculated column (7-Dec-2026): the map shows its kind and what it is in plain words
                if (c.Calc != null) { co["calc"] = c.Calc.Kind; co["describe"] = c.Describe ?? ""; }
                cols.Add(co);
            }
            res["columns"] = cols;

            var pv = ViewPreview.Run(connectionString, v, compCode, 10, keepRows);
            var p = new JObject { ["ok"] = pv.Ok, ["ms"] = pv.Ms, ["fetched"] = pv.RowsFetched, ["first"] = v.FirstColumn };
            if (!pv.Ok) p["error"] = pv.Error;
            p["rows"] = pv.RowCount.HasValue ? (JToken)pv.RowCount.Value : JValue.CreateNull();
            p["distinct"] = pv.DistinctFirst.HasValue ? (JToken)pv.DistinctFirst.Value : JValue.CreateNull();
            p["columnNames"] = new JArray(pv.ColumnNames.Cast<object>().ToArray());
            if (keepRows)
            {
                var sample = new JArray();
                foreach (var row in pv.Rows) sample.Add(new JArray(row.Cast<object>().ToArray()));
                p["sample"] = sample;
                // the screen's preview (4-Dec-2026): number columns line up on the right, and the check in words says how many
                // rows the INNER joins leave out - the same plan with LEFT joins, counted (not for totals: those count groups)
                p["columnTypes"] = new JArray(pv.ColumnTypes.Cast<object>().ToArray());
                if (pv.Ok && pv.RowCount.HasValue && !v.IsGrouped && plan.Joins.Any(j => j.Type == "INNER"))
                {
                    string e2;
                    var loose = ViewPlan.Parse(plan.ToJson(), out e2);
                    if (loose != null)
                    {
                        foreach (var j in loose.Joins) j.Type = "LEFT";
                        var lv = ViewSqlBuilder.Build(loose, cat);
                        long? all = lv.Ok ? ViewPreview.Count(connectionString, lv, compCode, 10) : null;
                        if (all.HasValue) p["rowsIfLeft"] = all.Value;
                    }
                }
            }
            res["preview"] = p;
            return res;
        }

        /// <summary>The joins of a built plan for the map: [{ table, from, company:[from col, to col] | null, pairs:[[..],..], added:[[..],..] }].</summary>
        public static JArray JoinsJson(ViewSql v)
        {
            Func<Tuple<string, string>, JArray> pair = p => new JArray(p.Item1, p.Item2);
            var arr = new JArray();
            foreach (var j in v.Joins)
                arr.Add(new JObject
                {
                    ["table"] = j.Table, ["from"] = j.From,
                    ["company"] = j.Company == null ? JValue.CreateNull() : (JToken)pair(j.Company),
                    ["pairs"] = new JArray(j.Pairs.Select(p => (object)pair(p)).ToArray()),
                    ["added"] = new JArray(j.Added.Select(p => (object)pair(p)).ToArray())
                });
            return arr;
        }

        /// <summary>
        /// The SQL tab's "Check and use" (4-Dec-2026): SQL typed by hand, read back into a plan (ViewSqlReader), then checked by
        /// the builder like any plan. currentPlanJson = the plan on the map now: its name, its captions (for the columns that stay)
        /// and its reason for sensitive columns are kept. A sensitive column brought in by hand without a reason is refused with
        /// a pointer to the map, which asks for the reason when it is ticked. { ok, plan, warnings } or { ok:false, errors }.
        /// The user's text is never kept: the map takes the plan, and the program writes the SQL again.
        /// </summary>
        public static JObject FromSql(ViewCatalog cat, string sql, string currentPlanJson)
        {
            string err;
            // calculated columns (7-Dec-2026) are written by the program from the menu; the SQL reader does not read them back
            var current = string.IsNullOrWhiteSpace(currentPlanJson) ? null : ViewPlan.Parse(currentPlanJson, out err);
            if (current != null && current.Columns.Any(c => c.Calc != null))
                return new JObject
                {
                    ["ok"] = false,
                    ["errors"] = new JArray("This design has calculated columns (" + string.Join(", ", current.Columns.Where(c => c.Calc != null).Select(c => c.WantAlias)) +
                                            "): Edit SQL cannot read them back. Change them with AI Pal, or drop them on the Columns tab first.")
                };
            List<string> readAsInner;
            var plan = ViewSqlReader.Read(sql, cat, out err, out readAsInner);
            if (plan == null) return new JObject { ["ok"] = false, ["errors"] = new JArray(err) };
            // a document number typed in part goes whole (9-Dec-2026): the map then shows what the SQL does
            var docAdded = DocKey.CompletePlan(plan, cat);
            var now = string.IsNullOrWhiteSpace(currentPlanJson) ? null : ViewPlan.Parse(currentPlanJson, out err);
            if (now != null)
            {
                plan.Name = now.Name;
                plan.Description = now.Description;
                plan.SensitiveReason = now.SensitiveReason;
                foreach (var c in plan.Columns)
                {
                    var was = now.Columns.FirstOrDefault(x => string.Equals(x.Table, c.Table, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Column, c.Column, StringComparison.OrdinalIgnoreCase) && (x.Agg ?? "") == (c.Agg ?? "") && (x.Part ?? "") == (c.Part ?? ""));
                    if (was != null && !string.IsNullOrWhiteSpace(was.Caption)) c.Caption = was.Caption;
                }
            }
            ViewSql v;
            try { v = ViewSqlBuilder.Build(plan, cat); }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The builder failed: " + ex.Message) }; }
            if (!v.Ok)
            {
                var errs = v.Errors.Select(x => x.StartsWith("Sensitive columns need", StringComparison.Ordinal)
                    ? "This SQL brings in a sensitive column (" + string.Join(", ", v.SensitiveColumns) + "). Tick it on the map instead: the map asks for your reason first."
                    : x.StartsWith(ViewSqlBuilder.SensitiveFilterNeedsReason, StringComparison.Ordinal)      // 15-Dec-2026
                    ? "This SQL filters on a sensitive column (" + string.Join(", ", v.SensitiveFilters) + "). Add that rule on the Filters tab instead: it asks for your reason first."
                    : x);
                return new JObject { ["ok"] = false, ["errors"] = new JArray(errs.Cast<object>().ToArray()) };
            }
            var notes = v.Warnings.ToList();
            if (docAdded.Count > 0)
                notes.Insert(0, "Matched on the whole document number (DOC_TYPE, DEPT_CODE and RUN_NO go together): added " + string.Join("; ", docAdded) + ".");
            // 17-Dec-2026: the map keeps each join's own LEFT / INNER, so a LEFT JOIN that the typed SQL turns into an INNER one is
            // read as INNER, and said
            if (readAsInner.Count > 0)
                notes.Insert(0, "Read as INNER JOIN: " + string.Join(", ", readAsInner) + ". In the SQL as typed, an INNER JOIN written in a row after a LEFT JOIN " +
                                "drops the rows the LEFT JOIN keeps. To keep them, switch the join back to LEFT on the map: the program then puts the INNER JOIN in brackets.");
            return new JObject
            {
                ["ok"] = true, ["plan"] = JObject.Parse(plan.ToJson()),
                ["warnings"] = new JArray(notes.Cast<object>().ToArray())
            };
        }

        // ------------------------------------------------------------------ chat card -> screen ("Open on the map", 4-Dec-2026)
        //
        // The chat shows an agent's reply as HTML, so a draft card could be faked by text the model was tricked into writing.
        // The program therefore SEALS every plan it has checked, and the screen only takes a plan whose seal is right:
        // made by DraftView, for this user, in this company, and not changed on the way. The seal is an HMAC keyed from the
        // site's own database login text, which never leaves the server.

        /// <summary>The seal of a checked plan for one user in one company (64 hex characters).</summary>
        public static string Seal(string connectionString, string compCode, string userId, string planJson)
        {
            using (var sha = SHA256.Create())
            {
                byte[] key = sha.ComputeHash(Encoding.UTF8.GetBytes("AIPAL-VIEW-BUILDER-DRAFT-1|" + (connectionString ?? "")));
                using (var mac = new HMACSHA256(key))
                {
                    byte[] sig = mac.ComputeHash(Encoding.UTF8.GetBytes(Who(compCode) + "\n" + Who(userId) + "\n" + (planJson ?? "")));
                    var sb = new StringBuilder(sig.Length * 2);
                    foreach (byte b in sig) sb.Append(b.ToString("x2"));
                    return sb.ToString();
                }
            }
        }

        static string Who(string s) { return (s ?? "").Trim().ToUpperInvariant(); }

        /// <summary>Is this the seal the program gave this plan, for this user and company? Compared in constant time.</summary>
        public static bool SealOk(string connectionString, string compCode, string userId, string planJson, string seal)
        {
            if (string.IsNullOrEmpty(planJson) || string.IsNullOrEmpty(seal)) return false;
            string want = Seal(connectionString, compCode, userId, planJson);
            if (want.Length != seal.Length) return false;
            int diff = 0;
            for (int i = 0; i < want.Length; i++) diff |= want[i] ^ char.ToLowerInvariant(seal[i]);
            return diff == 0;
        }

        /// <summary>The attributes the draft card carries for the hand-over: the checked plan (HTML-encoded) and its seal.</summary>
        public static string DraftAttributes(string connectionString, string compCode, string userId, string planJson)
        {
            return " data-aipal-plan=\"" + WebUtility.HtmlEncode(planJson ?? "") + "\" data-aipal-seal=\"" + Seal(connectionString, compCode, userId, planJson) + "\"";
        }

        /// <summary>The card's button row. chat.js acts on the class "aipal-view-open"; the note beside it shows why a draft could not be opened.</summary>
        public const string OpenOnMapHtml =
            "<div style=\"display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin-top:8px\">" +
            "<button type=\"button\" class=\"aipal-view-open\" style=\"height:30px;padding:0 12px;border:none;border-radius:4px;background:#815496;color:#fff;font-size:12.5px;cursor:pointer\">Open on the map</button>" +
            "<span class=\"aipal-view-note\" role=\"status\" style=\"font-size:12px;color:#777\">Opens this draft in View Builder, where you can change it and save it.</span>" +
            "</div>";

        /// <summary>The screen takes a draft from the chat's card: the seal is checked first, then the plan is read again by the
        /// program (known fields only). { ok, name, plan } or { ok:false, errors }. The screen then builds and previews it as usual.</summary>
        public static JObject TakeDraft(string connectionString, string compCode, string userId, string planJson, string seal)
        {
            if ((planJson ?? "").Length > 200000)
                return new JObject { ["ok"] = false, ["errors"] = new JArray("This draft is too large to open.") };
            if (!SealOk(connectionString, compCode, userId, planJson, seal))
                return new JObject { ["ok"] = false, ["errors"] = new JArray("This draft could not be checked: it was not made by AI Pal for you in this company, or it was changed on the way. Ask AI Pal to draft it again.") };
            string err;
            var plan = ViewPlan.Parse(planJson, out err);
            if (plan == null) return new JObject { ["ok"] = false, ["errors"] = new JArray(err) };
            return new JObject { ["ok"] = true, ["name"] = plan.Name, ["plan"] = JObject.Parse(plan.ToJson()) };
        }

        // ------------------------------------------------------------------ Publish (7-Dec-2026, the user's decision: one click)
        //
        // Publish makes the real view from the saved design and adds it to Adhoc Query (AI_VIEW_DEF_BLZ.Publish, with MecWise's
        // own save code for the browse and the query). These are the parts that need no database, so the tests can check them.

        /// <summary>The view's name in the database (the prototype's rule): AV_ + the title in capitals, every run of other
        /// characters one underscore, at most 40 characters after AV_. "" when the title has no letter or digit.</summary>
        public static string PublishName(string title)
        {
            var sb = new StringBuilder();
            bool gap = false;
            foreach (char ch in (title ?? "").ToUpperInvariant())
            {
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
                {
                    if (gap && sb.Length > 0) sb.Append('_');
                    sb.Append(ch);
                    gap = false;
                }
                else gap = true;
            }
            string b = sb.ToString();
            if (b.Length > 40) b = b.Substring(0, 40).TrimEnd('_');
            return b.Length == 0 ? "" : "AV_" + b;
        }

        public static bool IsPublishName(string name) { return Regex.IsMatch(name ?? "", @"^AV_[A-Z0-9_]{1,40}$"); }

        /// <summary>The SELECT the view is made of: the builder's own SQL with each value written in as text. The builder keeps
        /// values as parameters (@P0, @P1...) and a view cannot have parameters, so each becomes N'...' (quotes doubled) in ONE pass
        /// over the builder's text - a value is never read again, so a value that looks like "@P1" stays plain text. The view has
        /// no company filter of its own: Adhoc Query adds "COMP_CODE = the reader's company" to every read.</summary>
        public static string PublishSelect(ViewSql v)
        {
            if (v == null || !v.Ok || string.IsNullOrWhiteSpace(v.Sql)) throw new InvalidOperationException("The design has problems: it cannot be published.");
            string select = Regex.Replace(v.Sql, @"@P\d+\b", m =>
            {
                object val;
                if (!v.Parameters.TryGetValue(m.Value, out val)) throw new InvalidOperationException("The SQL names a value it does not have (" + m.Value + ").");
                return "N'" + (val ?? "").ToString().Replace("'", "''") + "'";
            });
            // the builder writes no other @ name into a view's SQL; text values are inside N'...' by now
            if (Regex.IsMatch(Regex.Replace(select, @"N'(?:[^']|'')*'", "''"), @"@")) throw new InvalidOperationException("The SQL has a value the program did not write.");
            return select;
        }

        /// <summary>CREATE VIEW dbo.[AV_...] AS + PublishSelect. The name must follow the AV_ rule.</summary>
        public static string CreateViewSql(ViewSql v, string viewName)
        {
            if (!IsPublishName(viewName)) throw new ArgumentException("\"" + viewName + "\" is not a View Builder view name (AV_ + capitals, digits, underscores).");
            return "CREATE VIEW dbo.[" + viewName + "] AS\r\n" + PublishSelect(v);
        }

        /// <summary>One column of the published view's browse (MecWise's grid settings in Adhoc Query).</summary>
        public sealed class PublishColumn
        {
            public string Name, Header, Align = "Left", Format = "";
            public int Width = 1000;
            public bool Visible = true;
        }

        /// <summary>
        /// The browse's columns, in the view's own order (name, SQL type, length, scale of each, read from the new view): the
        /// heading is the caption the design gives the column, else the catalogue's, else the name - the same headings as the
        /// Preview tab (a year or month part says so) - with commas taken out, as MecWise joins the headings with commas.
        /// COMP_CODE stays in, hidden: Adhoc Query keeps every read to the reader's company with it. Numbers on the right, dates
        /// as dd/MM/yyyy, numbers with decimals as #,##0.00; widths from the type, never narrower than the heading.
        /// </summary>
        public static List<PublishColumn> PublishColumns(ViewPlan plan, ViewSql v, IList<Tuple<string, string, int, int>> viewColumns)
        {
            var list = new List<PublishColumn>();
            foreach (var vc in viewColumns)
            {
                string name = vc.Item1, type = (vc.Item2 ?? "").ToLowerInvariant();
                int maxLen = vc.Item3, scale = vc.Item4;
                var c = new PublishColumn { Name = name };
                if (string.Equals(name, "COMP_CODE", StringComparison.OrdinalIgnoreCase))
                {
                    c.Header = "Company Code"; c.Visible = false; list.Add(c); continue;
                }
                c.Header = PublishHeader(plan, v, name);
                if (type == "date" || type == "datetime" || type == "datetime2" || type == "smalldatetime" || type == "datetimeoffset")
                {
                    c.Format = "dd/MM/yyyy"; c.Width = 1100;
                }
                else if (type == "int" || type == "bigint" || type == "smallint" || type == "tinyint")
                {
                    c.Align = "Right"; c.Width = 1000;
                }
                else if (type == "decimal" || type == "numeric" || type == "money" || type == "smallmoney" || type == "float" || type == "real")
                {
                    c.Align = "Right"; c.Width = 1100;
                    if (scale > 0 || type == "money" || type == "smallmoney" || type == "float" || type == "real") c.Format = "#,##0.00";
                }
                else
                {
                    int chars = maxLen < 0 ? 4000 : (type.StartsWith("n", StringComparison.Ordinal) ? maxLen / 2 : maxLen);
                    c.Width = chars <= 12 ? 1000 : chars <= 30 ? 1500 : chars <= 80 ? 2200 : 2800;
                }
                c.Width = Math.Max(c.Width, Math.Min(3000, c.Header.Length * 90));
                list.Add(c);
            }
            return list;
        }

        static string PublishHeader(ViewPlan plan, ViewSql v, string name)
        {
            var bc = v.Columns.FirstOrDefault(x => string.Equals(x.Alias, name, StringComparison.OrdinalIgnoreCase));
            string cap = bc == null ? "" : (bc.Caption ?? "").Trim();
            if (bc != null && bc.Calc == null && !string.IsNullOrEmpty(bc.Part))
            {
                // the design's own caption as it is; the catalogue's gets "(year)" / "(month)", as on the Preview tab
                var pc = plan == null ? null : plan.Columns.FirstOrDefault(x => x.Calc == null && string.Equals(x.Table, bc.Table, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Column, bc.Column, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Part ?? "", bc.Part ?? "", StringComparison.OrdinalIgnoreCase));
                if (pc == null || string.IsNullOrWhiteSpace(pc.Caption)) cap = (cap.Length > 0 ? cap : name) + " (" + bc.Part.ToLowerInvariant() + ")";
            }
            if (cap.Length == 0) cap = name;
            cap = Regex.Replace(cap.Replace(",", " "), @"\s+", " ").Trim();
            return cap.Length > 100 ? cap.Substring(0, 100).TrimEnd() : cap;
        }

        // ------------------------------------------------------------------ Filter boxes (8-Dec-2026, the user's OK)
        //
        // The admin ticks "Filter box" on the Columns tab; the published query in Adhoc Query then shows a box per ticked column at the
        // top (MecWise's query parameters: one DDM_QUERY_PARAM row each, written with MecWise's own procedure UP_DDM_QUERY_PARAM) and
        // the browse's WHERE gets one part per box. A date column gets two boxes, From and To (empty = no limit); any other column one
        // box with a pick list of the view's values ('%' = all, MecWise's usual; % inside a value works as in LIKE). The value a reader
        // types never becomes SQL text: Adhoc Query passes it in as a value (EPF_SCRN_Repository.ParseBrwsSql, quotes doubled).

        /// <summary>Adhoc Query's screen has eight places for boxes (EPFV6_ADHOC_QUERY, BRWS queries: params 1 to 8).</summary>
        public const int MaxBoxes = 8;
        /// <summary>Every read of a published view is kept to the reader's company (":" = the session's value, not a box).</summary>
        public const string CompanyLock = "COMP_CODE = %<=:COMP_CODE>";

        /// <summary>One filter box: its DDM_QUERY_PARAM row and its part of the browse's WHERE.</summary>
        public sealed class PublishBox
        {
            /// <summary>PARAM_ID: the view's column name (+ _FROM / _TO for a date). Letters, digits, _ only (MecWise's %&lt;=...&gt; rule).</summary>
            public string Id;
            /// <summary>The view's column the box filters.</summary>
            public string Column;
            /// <summary>PARAM_PROMPT: the column's heading in Adhoc Query (+ " from" / " to").</summary>
            public string Prompt;
            /// <summary>PARAM_TYPE: C (text box with a pick list) or D (date).</summary>
            public string Type;
            public int Order;
            /// <summary>PARAM_DEF_VALUE: '%' (all) for a pick list, empty for a date.</summary>
            public string Default = "";
            /// <summary>PARAM_SQL_STMT and SQL_COL / SQL_COL_WIDTH: the pick list (the view's values for the reader's company).</summary>
            public string Sql = "", SqlCol = "", SqlColWidth = "";
            /// <summary>The box's part of the browse's WHERE: true for every row while the box is empty or '%'.</summary>
            public string Where;
        }

        static bool IsDateType(string type)
        {
            type = (type ?? "").ToLowerInvariant();
            return type == "date" || type == "datetime" || type == "datetime2" || type == "smalldatetime" || type == "datetimeoffset";
        }
        static bool IsTextType(string type)
        {
            type = (type ?? "").ToLowerInvariant();
            return type == "nvarchar" || type == "varchar" || type == "nchar" || type == "char" || type == "ntext" || type == "text";
        }

        /// <summary>
        /// The filter boxes of a published view, in the design's column order: one per output column the builder kept a Box on (never
        /// a total), two for a date (From, To). viewColumns = the view's columns as the database has them (name, SQL type, length,
        /// scale); cols = the browse's columns (their headings name the boxes). errors: why a box cannot be made, or that there are
        /// more than Adhoc Query's eight places - the caller makes nothing then.
        /// </summary>
        public static List<PublishBox> PublishBoxes(ViewSql v, IList<Tuple<string, string, int, int>> viewColumns, IList<PublishColumn> cols, string viewName, out List<string> errors)
        {
            errors = new List<string>();
            var boxes = new List<PublishBox>();
            if (!IsPublishName(viewName)) { errors.Add("\"" + viewName + "\" is not a View Builder view name."); return boxes; }
            foreach (var bc in v.Columns.Where(c => c.Box && !c.IsMeasure))
            {
                var vc = viewColumns.FirstOrDefault(x => string.Equals(x.Item1, bc.Alias, StringComparison.OrdinalIgnoreCase));
                if (vc == null) { errors.Add("Filter box on " + bc.Alias + ": the view has no column of that name."); continue; }
                string name = vc.Item1;
                if (string.Equals(name, "COMP_CODE", StringComparison.OrdinalIgnoreCase)) continue;   // every read is kept to the company already
                bool date = IsDateType(vc.Item2);
                if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$") || name.Length > (date ? 45 : 50))
                {
                    errors.Add("Filter box on " + name + ": the column's name is too long for a box (letters, digits and _, up to " + (date ? 45 : 50) + ").");
                    continue;
                }
                var pc = cols == null ? null : cols.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                string head = pc != null && !string.IsNullOrWhiteSpace(pc.Header) ? pc.Header : name;
                if (date)
                {
                    boxes.Add(new PublishBox
                    {
                        Id = name + "_FROM", Column = name, Type = "D", Prompt = CutTo(head, 95) + " from",
                        Where = "(%<=" + name + "_FROM> IS NULL OR [" + name + "] >= %<=" + name + "_FROM> )"
                    });
                    boxes.Add(new PublishBox
                    {
                        Id = name + "_TO", Column = name, Type = "D", Prompt = CutTo(head, 97) + " to",
                        Where = "(%<=" + name + "_TO> IS NULL OR [" + name + "] < DATEADD(DAY, 1, %<=" + name + "_TO> ))"
                    });
                }
                else
                {
                    string expr = IsTextType(vc.Item2) ? "[" + name + "]" : "CONVERT(NVARCHAR(4000), [" + name + "])";
                    boxes.Add(new PublishBox
                    {
                        Id = name, Column = name, Type = "C", Prompt = CutTo(head, 100), Default = "%",
                        Sql = "SELECT DISTINCT " + expr + " AS " + name + " FROM dbo.[" + viewName + "] WHERE " + CompanyLock + " AND [" + name + "] IS NOT NULL ORDER BY " + name,
                        SqlCol = CutTo(head.Replace(",", " "), 100), SqlColWidth = "2500",
                        Where = "(%<=" + name + "> IS NULL OR %<=" + name + "> = N'%' OR " + expr + " LIKE %<=" + name + "> )"
                    });
                }
            }
            if (boxes.Count > MaxBoxes)
                errors.Add("Adhoc Query has room for " + MaxBoxes + " filter boxes and the ticked columns need " + boxes.Count + " (a date takes two: From and To). Untick some.");
            for (int i = 0; i < boxes.Count; i++) boxes[i].Order = i + 1;
            return boxes;
        }

        /// <summary>The browse's WHERE: the company lock, then one part per box.</summary>
        public static string BoxesWhere(IEnumerable<PublishBox> boxes)
        {
            return string.Join(" AND ", new[] { CompanyLock }.Concat((boxes ?? Enumerable.Empty<PublishBox>()).Select(b => b.Where)));
        }

        /// <summary>
        /// "Update boxes" on a live design: the SAVED plan (raw JSON, its layout kept) with the box ticks taken from the screen's
        /// plan. The columns must be the saved ones in the same order - a live design cannot change on the map, only its boxes -
        /// else error says so and null comes back.
        /// </summary>
        public static string WithBoxes(string savedPlanJson, string screenPlanJson, out string error)
        {
            error = null;
            JObject saved, screen;
            try { saved = JObject.Parse(savedPlanJson ?? ""); screen = JObject.Parse(screenPlanJson ?? ""); }
            catch (Exception) { error = "The design could not be read."; return null; }
            var a = saved["columns"] as JArray ?? new JArray();
            var b = screen["columns"] as JArray ?? new JArray();
            if (a.Count != b.Count) { error = "The design on the screen is not the published one. Open it again, then update the boxes."; return null; }
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i] as JObject; var y = b[i] as JObject;
                if (x == null || y == null || !JToken.DeepEquals(Identity(x), Identity(y)))
                {
                    error = "The design on the screen is not the published one. Open it again, then update the boxes."; return null;
                }
            }
            for (int i = 0; i < a.Count; i++)
            {
                var x = (JObject)a[i];
                if (ViewPlan.IsYes(b[i]["box"])) x["box"] = true; else x.Remove("box");
            }
            return saved.ToString(Newtonsoft.Json.Formatting.None);
        }

        // a column as the published view has it: everything but its box tick and its caption
        static JObject Identity(JObject col)
        {
            var o = (JObject)col.DeepClone();
            o.Remove("box"); o.Remove("caption");
            return o;
        }

        static string CutTo(string s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s.Substring(0, max).TrimEnd() : s; }
    }
}

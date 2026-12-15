using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Api.Repositories;
using MecWise.Blazor.Api.Services;
using MecWise.Blazor.Api.Services.ChatApp.ViewBuilder;
using Newtonsoft.Json.Linq;
using Engine = MecWise.Blazor.Utilities.Engine;

// The namespace is the assembly's name on purpose: the platform finds a server function's class as "<assembly>.<class>"
// (EpfScreenService.ExecFunction), so this class is "Mecwise.HR.ViewBuilder.Server.AI_VIEW_DEF_BLZ".
// 10-Dec-2026: moved out of MecWise.Blazor.Api.Services into the View Builder module's own server DLL (the screen's server
// class is the module's; the agent's tools, the SQL builder and the catalogue stay in the framework, where the AI chat uses them).
namespace Mecwise.HR.ViewBuilder.Server
{
    /// <summary>
    /// Server side of the View Builder screen (form AI_VIEW_DEF, 4-Dec-2026). The screen's client code calls
    ///   Session.ExecServerFuncAsync&lt;JObject&gt;("Mecwise.HR.ViewBuilder.Server", "AI_VIEW_DEF_BLZ", "&lt;function&gt;", ...)
    /// and passes the answers to the map (viewbuilder-map.js). The questions: Search, Describe, Joins, Neighbours ("+ Add table"
    /// suggestions), Build, FromSql (the SQL tab's hand-written SQL read back into a plan), TakeDraft (a draft handed over by AI Pal's
    /// card) and MapPlan (the map reports its design after every change: kept in memory for the View Builder agent, 4-Dec-2026).
    ///
    /// Who may: admins only (decision of 3 Dec), on top of the screen's module rights that the API already checks before any
    /// server function runs (EpfScreenController.ExecServerFunction). The company is the session's, never an argument.
    /// The catalogue and the previews are read with the site's own login, as the View Builder agent does. Build returns the
    /// preview's first rows: an admin sees them on screen; the AI never does (the agent's tools never ask for rows).
    /// Saving the draft is the form's own Save. Publish (7-Dec-2026, the user's OK: one click), UpdateBoxes (8-Dec-2026, the
    /// user's OK for filter boxes) and Unpublish (8-Dec-2026, the user's OK: the Adhoc query and the view go) are the only functions
    /// that write: the view itself, and the Adhoc Query rows through MecWise's own save code - see them below.
    /// </summary>
    public class AI_VIEW_DEF_BLZ : ScreenService
    {
        private bool Denied(out JObject answer)
        {
            answer = null;
            if (ClientSession == null || string.IsNullOrWhiteSpace(ClientSession.UserID))
            {
                answer = new JObject { ["ok"] = false, ["denied"] = true, ["errors"] = new JArray("Not signed in.") };
                return true;
            }
            if (!ClientSession.IsAdmin)
            {
                answer = new JObject { ["ok"] = false, ["denied"] = true, ["errors"] = new JArray("The View Builder is for administrators only.") };
                return true;
            }
            return false;
        }

        private static string Cn { get { return new DBHelper(ApiSetting.ConnectionString).ConnectionString; } }
        private string Comp { get { return (ClientSession.CompCode ?? "").Trim(); } }

        /// <summary>Tables and views that fit the words: { ok, items: [...] }.</summary>
        public JObject Search(string words)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try { return new JObject { ["ok"] = true, ["items"] = ViewBuilderApi.Search(new ViewCatalog(Cn), words) }; }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The catalogue could not be searched: " + ex.Message) }; }
        }

        /// <summary>One table's card: columns, keys, sensitive flags, known joins, purpose.</summary>
        public JObject Describe(string tableName)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try { return ViewBuilderApi.Describe(new ViewCatalog(Cn), tableName); }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["error"] = "The catalogue could not be read: " + ex.Message }; }
        }

        /// <summary>Known joins between the given tables (names separated by commas): { ok, pairs: [...] }.</summary>
        public JObject Joins(string tableNames)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try { return new JObject { ["ok"] = true, ["pairs"] = ViewBuilderApi.Joins(new ViewCatalog(Cn), tableNames) }; }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The joins could not be read: " + ex.Message) }; }
        }

        /// <summary>"+ Add table" before anything is typed: the tables and views that join to the ones on the map (names separated by
        /// commas), best first; none given = good places to start. { ok, items: [...] }.</summary>
        public JObject Neighbours(string tableNames)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try { return new JObject { ["ok"] = true, ["items"] = ViewBuilderApi.Neighbours(new ViewCatalog(Cn), tableNames, 12) }; }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The suggestions could not be read: " + ex.Message) }; }
        }

        /// <summary>The map reports the design on it after every change (4-Dec-2026). Kept in memory for this user and company only,
        /// for the View Builder agent: when the user chats from this screen, a change starts from the map as it is (their own changes
        /// included), not from the agent's last draft. Known plan fields only (no layout); an empty plan = nothing on the map.</summary>
        public JObject MapPlan(string planJson)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            ViewMapStore.Put(Comp, ClientSession.UserID, planJson);
            return new JObject { ["ok"] = true };
        }

        /// <summary>The plan -> the checked SQL -> the preview for the session's company, with the first rows for the admin.</summary>
        public JObject Build(string planJson)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try { return ViewBuilderApi.Build(new ViewCatalog(Cn), Cn, Comp, planJson, true); }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The check could not run: " + ex.Message) }; }
        }

        /// <summary>The SQL tab's "Check and use": SQL typed by hand read back into a plan for the map ({ ok, plan } or { ok:false,
        /// errors }). Nothing runs the user's text: the plan is checked like any other and the program writes its own SQL.</summary>
        public JObject FromSql(string sql, string planJson)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try { return ViewBuilderApi.FromSql(new ViewCatalog(Cn), sql, planJson); }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The SQL could not be read: " + ex.Message) }; }
        }

        /// <summary>The View Builder agent this user may chat with: { ok, key, name, keys }, or { ok:false, none:true }. The screen
        /// puts AI Pal beside its map, open on that agent; without one the screen is a plain designer. keys = every View Builder
        /// agent this user may use (AI Pal's agent list on the screen shows only these).</summary>
        public JObject Agent()
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try
            {
                JObject agent = new AgentService(ClientSession).ViewBuilderAgent();
                if (agent == null) return new JObject { ["ok"] = false, ["none"] = true };
                return new JObject { ["ok"] = true, ["key"] = agent["key"], ["name"] = agent["name"], ["keys"] = agent["keys"] ?? new JArray(agent["key"]) };
            }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The agent could not be read: " + ex.Message) }; }
        }

        /// <summary>A draft handed over by AI Pal's card ("Open on the map"): taken only when its seal says the program made it
        /// for this user in this company and nothing changed on the way. { ok, name, plan } or { ok:false, errors }.</summary>
        public JObject TakeDraft(string planJson, string seal)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            try { return ViewBuilderApi.TakeDraft(Cn, Comp, ClientSession.UserID, planJson, seal); }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["errors"] = new JArray("The draft could not be opened: " + ex.Message) }; }
        }

        // ------------------------------------------------------------------ Publish (7-Dec-2026, the user's OK: one click)
        //
        // The admin presses Publish on the screen and says Yes. The PROGRAM - never the AI - then makes the real view and adds it to
        // Adhoc Query. The user's OK covers this function only: it may write MecWise's Adhoc tables (DDM_BRWS, DDM_BRWS_COLUMN,
        // DDM_QUERY, and the browse's run-time copy EPF_BRWS that MecWise's own browse save writes with them), always through
        // MecWise's own save code, never through SQL of its own. 8-Dec-2026 (the user's OK): also the filter boxes (DDM_QUERY_PARAM).

        const string PublishProject = "AI_AGENT";     // the View Builder's own project in MecWise's designer (AI_VIEW_DEF lives there)
        const string PublishGroup = "EMPE";           // Modules > Adhoc Query > Adhoc Query (NEW) > Employee Queries (the prototype's "Employee menu")
        const string PublishMenu = "Adhoc Query (NEW) > Employee Queries";
        const string PublishModule = "AI-VIEW-DEF";   // who sees the query in that list at first: users with the View Builder's module

        /// <summary>
        /// Publish a SAVED design (the screen saves it first, then calls this):
        ///   1. the design is read again from the table and checked by the builder like any plan (tables and views of the
        ///      catalogue only, known columns, sensitive columns only with the reason given on the map, the company column kept)
        ///   2. CREATE VIEW dbo.AV_&lt;title&gt; with the builder's SQL, its values written in as text (ViewBuilderApi.CreateViewSql);
        ///      SELECT on it for MecWise's two roles, as MecWise's designer gives its own views
        ///   3. the browse, with MecWise's own code, as the browse designer saves one: DDM_BRWS and its columns (DDM_BRWS.Save),
        ///      then the run-time copy EPF_BRWS that Adhoc Query reads (DDM_SCRIPT_PROVIDER.ExecueBrwsScript); the captions of the
        ///      design are the column headings, COMP_CODE is kept hidden and every read is locked to the reader's company
        ///   4. the query: its number from MecWise's own counter ($SYS / BQRY / EPF, as the Query screen takes it) and the row
        ///      through the Query screen's own save procedure UP_DDM_QUERY, under Adhoc Query (NEW) > Employee Queries
        ///   5. the design: Live, the view's name and SQL; who published it and when (the design's USER_LOG / TIME_LOG, and the
        ///      query and browse rows carry the publisher as CREA_BY)
        /// A step that fails takes back the ones before it. { ok, viewName, queryId, menu } or { ok:false, errors }.
        /// </summary>
        public JObject Publish(string docType, string deptCode, string runNo, string lineNo)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            string user = ClientSession.UserID.Trim();
            decimal line;
            if (!decimal.TryParse((lineNo ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out line)) line = 0;
            string viewName = "", brwsId = "", queryId = "";
            var made = new List<string>();     // what this call made, newest last: taken back when a later step fails
            try
            {
                // 1. the saved design, checked again
                string title, desc, status, planJson;
                using (var cn = new SqlConnection(Cn))
                using (var cmd = new SqlCommand("SELECT VIEW_TITLE, VIEW_DESC, VIEW_STS, VIEW_NAME, PLAN_JSON FROM dbo.AI_VIEW_DEF " +
                                                "WHERE COMP_CODE = @c AND DOC_TYPE = @d AND DEPT_CODE = @p AND RUN_NO = @r AND LINE_NO = @l", cn))
                {
                    cmd.Parameters.AddWithValue("@c", Comp);
                    cmd.Parameters.AddWithValue("@d", (docType ?? "").Trim());
                    cmd.Parameters.AddWithValue("@p", (deptCode ?? "").Trim());
                    cmd.Parameters.AddWithValue("@r", (runNo ?? "").Trim());
                    cmd.Parameters.AddWithValue("@l", line);
                    cn.Open();
                    using (var rd = cmd.ExecuteReader())
                    {
                        if (!rd.Read()) return PublishFail("Save the design first: Publish works from the saved design.");
                        title = Text(rd, 0); desc = Text(rd, 1); status = Text(rd, 2); planJson = Text(rd, 4);
                        if (string.Equals(status, "LIVE", StringComparison.OrdinalIgnoreCase))
                            return PublishFail("This design is live already" + (Text(rd, 3).Length > 0 ? ": view " + Text(rd, 3) : "") + ".");
                    }
                }
                string err;
                var plan = ViewPlan.Parse(planJson, out err);
                if (plan == null || string.IsNullOrWhiteSpace(plan.Base)) return PublishFail("The saved design has no tables yet: put a table on the map, save, then publish.");
                if (title.Length == 0) title = (plan.Name ?? "").Trim();
                viewName = ViewBuilderApi.PublishName(title);
                if (viewName.Length == 0) return PublishFail("Give the view a title first: it becomes the view's name and the query's title in Adhoc Query.");
                brwsId = viewName + "_B";
                var cat = new ViewCatalog(Cn);
                var v = ViewSqlBuilder.Build(plan, cat);
                if (!v.Ok) return PublishFail(new[] { "The design has problems, so it was not published:" }.Concat(v.Errors.Take(4)).ToArray());
                if (!v.Sql.StartsWith("SELECT ", StringComparison.Ordinal) || v.Sql.IndexOf(".COMP_CODE", StringComparison.OrdinalIgnoreCase) < 0 ||
                    v.Warnings.Any(w => w.StartsWith("None of these tables has COMP_CODE", StringComparison.Ordinal)))
                    return PublishFail("None of the tables has a company column (COMP_CODE), so Adhoc Query could not keep the rows to your company. It cannot be published.");
                string create = ViewBuilderApi.CreateViewSql(v, viewName);
                string select = ViewBuilderApi.PublishSelect(v);

                // nothing of the same name may be there already: Publish never changes what it did not make
                if (Scalar("SELECT OBJECT_ID(@n)", 30, P("@n", "dbo." + viewName)) != null)
                    return PublishFail("The database has a view called " + viewName + " already. Change the View title and publish again.");
                if (Convert.ToInt32(Scalar("SELECT (SELECT COUNT(*) FROM dbo.DDM_BRWS WHERE BRWS_ID = @b) + (SELECT COUNT(*) FROM dbo.EPF_BRWS WHERE BRWS_ID = @b)", 30, P("@b", brwsId))) > 0)
                    return PublishFail("MecWise has a browse called " + brwsId + " already. Change the View title and publish again.");

                // 2. the view (the site's own login, as MecWise's designer makes its views)
                Exec(create, 120);
                made.Add("view");
                foreach (string role in new[] { "SDA_ROLE", "HR_ROLE" })
                {
                    try { Exec("IF DATABASE_PRINCIPAL_ID(N'" + role + "') IS NOT NULL GRANT SELECT ON dbo.[" + viewName + "] TO [" + role + "]", 30); }
                    catch (Exception) { /* the view works without it: Adhoc Query reads it with the site's own login */ }
                }
                var viewCols = ReadViewColumns(viewName);
                if (!viewCols.Any(c => string.Equals(c.Item1, "COMP_CODE", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("the new view has no COMP_CODE column.");

                // 3. the browse: MecWise's own save, as its browse designer does it
                var cols = ViewBuilderApi.PublishColumns(plan, v, viewCols);
                var shown = cols.Where(c => c.Visible).ToList();
                if (shown.Count == 0) throw new InvalidOperationException("the view has no column to show.");
                FitHeaders(cols);
                // the filter boxes ticked on the Columns tab (8-Dec-2026): their parts of the browse's WHERE, their rows after the query's
                List<string> boxErrors;
                var boxes = ViewBuilderApi.PublishBoxes(v, viewCols, cols, viewName, out boxErrors);
                if (boxErrors.Count > 0) throw new InvalidOperationException(string.Join(" ", boxErrors));
                DateTime now = DateTime.Now;
                var brws = new Engine.DDM_BRWS
                {
                    PROJ_CODE = PublishProject, BRWS_ID = brwsId, BRWS_TITLE = Cut(title, 80), BRWS_VIEW = viewName,
                    BRWS_WHERE = ViewBuilderApi.BoxesWhere(boxes), BRWS_ORDER = shown[0].Name, BRWS_DISTINCT = false,
                    BRWS_REMK = Cut("Made in View Builder (design " + (runNo ?? "").Trim() + "), published by " + user, 200),
                    CREA_DATE = now, CREA_BY = user, TIME_LOG = now, USER_LOG = user,
                    COLUMNS = cols.Select((c, i) => new Engine.DDM_BRWS_COLUMN
                    {
                        PROJ_CODE = PublishProject, BRWS_ID = brwsId, VIEW_NAME = viewName, COL_NO = i + 1, COL_NAME = c.Name, COL_HDR = c.Header,
                        COL_WIDTH = c.Width, COL_ALIGN = c.Align, COL_FORMAT = c.Format, COL_VISIBLE = c.Visible, COL_ASSIGN = "", CREA_DATE = now
                    }).ToList(),
                    LANG_COLUMNS = new List<Engine.DDM_BRWS_COLUMN_LANG>()
                };
                if (brws.BRWS_SQL.Length > 3000) throw new InvalidOperationException("the view has too many columns for Adhoc Query's SQL (3,000 characters).");
                made.Add("browse");
                brws.Save(DB);
                if (!new Engine.DDM_SCRIPT_PROVIDER(DB).ExecueBrwsScript(PublishProject, brwsId))
                    throw new InvalidOperationException("MecWise could not make the browse's run-time copy.");
                new EPF_BRWS_Repository(DB).DeleteCache(brwsId, 0);

                // 4. the query, with its number from MecWise's own counter (as the Query screen takes it) and its own save procedure
                queryId = (UtilFuncs != null ? UtilFuncs.GetNewRunNo("$SYS", "BQRY", "EPF") : "").Trim();
                if (queryId.Length == 0) throw new InvalidOperationException("MecWise gave no query number.");
                var q = new DBParameterCollection();
                q.Add("CMD", "I");
                q.Add("PROJ_CODE", PublishProject);
                q.Add("QUERY_ID", queryId);
                q.Add("QUERY_TITLE", Cut(title, 100));
                q.Add("QUERY_DESC", Cut(desc.Length > 0 ? desc : "Made in View Builder: view " + viewName, 500));
                q.Add("QUERY_GROUP", PublishGroup);
                q.Add("QUERY_ENABLED", "Y");
                q.Add("EXPATTR_ENABLED", "Y");
                q.Add("MDULE_ID", PublishModule);
                q.Add("BRWS_ID", brwsId);
                q.Add("CREA_DATE", now);
                q.Add("CREA_BY", user);
                q.Add("TIME_LOG", now);
                q.Add("USER_LOG", user);
                made.Add("query");
                DB.ExecProcedure("UP_DDM_QUERY", q);
                if (Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.DDM_QUERY WHERE PROJ_CODE = @p AND QUERY_ID = @q AND BRWS_ID = @b", 30,
                                           P("@p", PublishProject), P("@q", queryId), P("@b", brwsId))) != 1)
                    throw new InvalidOperationException("the query was not saved.");
                // ...and its filter boxes, with the query screen's own procedure (8-Dec-2026)
                if (boxes.Count > 0)
                {
                    made.Add("boxes");
                    SaveBoxes(queryId, boxes, user);
                }

                // 5. the design: Live, with the view's name and SQL
                int n = Exec("UPDATE dbo.AI_VIEW_DEF SET VIEW_STS = N'LIVE', VIEW_NAME = @n, VIEW_SQL = @s, USER_LOG = @u, TIME_LOG = dbo.GetLocDate() " +
                             "WHERE COMP_CODE = @c AND DOC_TYPE = @d AND DEPT_CODE = @p AND RUN_NO = @r AND LINE_NO = @l AND ISNULL(VIEW_STS, N'') <> N'LIVE'", 30,
                             P("@n", viewName), P("@s", select), P("@u", user), P("@c", Comp), P("@d", (docType ?? "").Trim()), P("@p", (deptCode ?? "").Trim()),
                             P("@r", (runNo ?? "").Trim()), P("@l", line));
                if (n != 1) throw new InvalidOperationException("the design could not be marked Live (was it published at the same moment?).");
                return new JObject
                {
                    ["ok"] = true, ["status"] = "LIVE", ["viewName"] = viewName, ["queryId"] = queryId, ["menu"] = PublishMenu,
                    ["sensitive"] = new JArray(v.SensitiveColumns.Cast<object>().ToArray()), ["sql"] = select,
                    ["boxes"] = new JArray(boxes.Select(x => x.Prompt).Cast<object>().ToArray())
                };
            }
            catch (Exception ex)
            {
                string back = TakeBack(made, viewName, brwsId, queryId);
                return PublishFail("Publishing stopped: " + ex.Message, back);
            }
        }

        /// <summary>A saved design's state as the TABLE has it (the screen may first show its own stored copy of the record, from
        /// before a Publish): { ok, status, viewName, queryId, menu } - queryId / menu for "Open in Adhoc Query" when it is Live.</summary>
        public JObject LiveState(string docType, string deptCode, string runNo, string lineNo)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            decimal line;
            if (!decimal.TryParse((lineNo ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out line)) line = 0;
            try
            {
                string status = "", viewName = "";
                using (var cn = new SqlConnection(Cn))
                using (var cmd = new SqlCommand("SELECT VIEW_STS, VIEW_NAME FROM dbo.AI_VIEW_DEF WHERE COMP_CODE = @c AND DOC_TYPE = @d AND DEPT_CODE = @p AND RUN_NO = @r AND LINE_NO = @l", cn))
                {
                    cmd.Parameters.AddWithValue("@c", Comp);
                    cmd.Parameters.AddWithValue("@d", (docType ?? "").Trim());
                    cmd.Parameters.AddWithValue("@p", (deptCode ?? "").Trim());
                    cmd.Parameters.AddWithValue("@r", (runNo ?? "").Trim());
                    cmd.Parameters.AddWithValue("@l", line);
                    cn.Open();
                    using (var rd = cmd.ExecuteReader())
                    {
                        if (!rd.Read()) return new JObject { ["ok"] = false };
                        status = Text(rd, 0); viewName = Text(rd, 1);
                    }
                }
                var res = new JObject { ["ok"] = true, ["status"] = status, ["viewName"] = viewName };
                if (string.Equals(status, "LIVE", StringComparison.OrdinalIgnoreCase) && ViewBuilderApi.IsPublishName(viewName))
                {
                    object q = Scalar("SELECT TOP 1 QUERY_ID FROM dbo.DDM_QUERY WHERE PROJ_CODE = @p AND BRWS_ID = @b ORDER BY CREA_DATE DESC", 30,
                                      P("@p", PublishProject), P("@b", viewName + "_B"));
                    if (q != null) { res["queryId"] = q.ToString().Trim(); res["menu"] = PublishMenu; }
                }
                return res;
            }
            catch (Exception) { return new JObject { ["ok"] = false }; }
        }

        // ------------------------------------------------------------------ Filter boxes (8-Dec-2026, the user's OK)
        //
        // The boxes at the top of a published query in Adhoc Query (MecWise's query parameters, DDM_QUERY_PARAM). The user's OK covers
        // Publish and "Update boxes" writing them, always with MecWise's own procedure UP_DDM_QUERY_PARAM; the browse's WHERE that reads
        // them is saved with MecWise's own browse code, as in Publish. See ViewBuilderApi.PublishBoxes for what a box is.

        /// <summary>
        /// "Update boxes" on a LIVE design: the boxes ticked on the screen replace the query's boxes in Adhoc Query. The view itself
        /// does not change. The design is read again from the table; from the screen only the ticks are taken (the columns must be
        /// the published ones). Then, with MecWise's own code: the browse's WHERE (DDM_BRWS.Save + its run-time copy), the boxes
        /// (UP_DDM_QUERY_PARAM), and the ticks into the design's saved plan. A step that fails puts the old WHERE and boxes back.
        /// { ok, boxes:[prompt...], plan } or { ok:false, errors }.
        /// </summary>
        public JObject UpdateBoxes(string docType, string deptCode, string runNo, string lineNo, string planJson)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            string user = ClientSession.UserID.Trim();
            decimal line;
            if (!decimal.TryParse((lineNo ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out line)) line = 0;
            string status, viewName, savedPlan;
            using (var cn = new SqlConnection(Cn))
            using (var cmd = new SqlCommand("SELECT VIEW_STS, VIEW_NAME, PLAN_JSON FROM dbo.AI_VIEW_DEF " +
                                            "WHERE COMP_CODE = @c AND DOC_TYPE = @d AND DEPT_CODE = @p AND RUN_NO = @r AND LINE_NO = @l", cn))
            {
                cmd.Parameters.AddWithValue("@c", Comp);
                cmd.Parameters.AddWithValue("@d", (docType ?? "").Trim());
                cmd.Parameters.AddWithValue("@p", (deptCode ?? "").Trim());
                cmd.Parameters.AddWithValue("@r", (runNo ?? "").Trim());
                cmd.Parameters.AddWithValue("@l", line);
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                {
                    if (!rd.Read()) return PublishFail("The design was not found. Open it again.");
                    status = Text(rd, 0); viewName = Text(rd, 1); savedPlan = Text(rd, 2);
                }
            }
            if (!string.Equals(status, "LIVE", StringComparison.OrdinalIgnoreCase))
                return PublishFail("This design is not published yet: its ticked boxes go into Adhoc Query when you publish it.");
            if (!ViewBuilderApi.IsPublishName(viewName) || Scalar("SELECT OBJECT_ID(@n)", 30, P("@n", "dbo." + viewName)) == null)
                return PublishFail("The published view " + viewName + " was not found in the database.");
            string brwsId = viewName + "_B";
            object qid = Scalar("SELECT TOP 1 QUERY_ID FROM dbo.DDM_QUERY WHERE PROJ_CODE = @p AND BRWS_ID = @b ORDER BY CREA_DATE DESC", 30,
                                P("@p", PublishProject), P("@b", brwsId));
            if (qid == null) return PublishFail("The view's query in Adhoc Query was not found.");
            string queryId = qid.ToString().Trim();

            string err;
            string newPlan = ViewBuilderApi.WithBoxes(savedPlan, planJson, out err);
            if (newPlan == null) return PublishFail(err);
            var plan = ViewPlan.Parse(newPlan, out err);
            if (plan == null) return PublishFail("The design could not be read: " + err);
            var v = ViewSqlBuilder.Build(plan, new ViewCatalog(Cn));
            if (!v.Ok) return PublishFail(new[] { "The design has problems, so the boxes were not updated:" }.Concat(v.Errors.Take(4)).ToArray());
            var viewCols = ReadViewColumns(viewName);
            var cols = ViewBuilderApi.PublishColumns(plan, v, viewCols);
            FitHeaders(cols);
            List<string> boxErrors;
            var boxes = ViewBuilderApi.PublishBoxes(v, viewCols, cols, viewName, out boxErrors);
            if (boxErrors.Count > 0) return PublishFail(boxErrors.ToArray());

            var brws = Engine.DDM_BRWS.GetBrws(DB, PublishProject, brwsId);
            if (brws == null || !string.Equals((brws.BRWS_VIEW ?? "").Trim(), viewName, StringComparison.OrdinalIgnoreCase))
                return PublishFail("The view's browse " + brwsId + " was not found.");
            string oldWhere = brws.BRWS_WHERE;
            var oldBoxes = ReadBoxRows(queryId);
            DateTime now = DateTime.Now;
            brws.BRWS_WHERE = ViewBuilderApi.BoxesWhere(boxes);
            brws.TIME_LOG = now; brws.USER_LOG = user;
            if (brws.BRWS_SQL.Length > 3000) return PublishFail("The boxes make Adhoc Query's SQL longer than 3,000 characters. Untick some.");
            try
            {
                SaveBrws(brws);
                DeleteBoxes(queryId);
                SaveBoxes(queryId, boxes, user);
                int n = Exec("UPDATE dbo.AI_VIEW_DEF SET PLAN_JSON = @j, USER_LOG = @u, TIME_LOG = dbo.GetLocDate() " +
                             "WHERE COMP_CODE = @c AND DOC_TYPE = @d AND DEPT_CODE = @p AND RUN_NO = @r AND LINE_NO = @l AND VIEW_STS = N'LIVE'", 30,
                             P("@j", newPlan), P("@u", user), P("@c", Comp), P("@d", (docType ?? "").Trim()), P("@p", (deptCode ?? "").Trim()),
                             P("@r", (runNo ?? "").Trim()), P("@l", line));
                if (n != 1) throw new InvalidOperationException("the design could not keep its ticks.");
                ForgetAdhocCache(queryId);
                return new JObject { ["ok"] = true, ["boxes"] = new JArray(boxes.Select(x => x.Prompt).Cast<object>().ToArray()), ["plan"] = newPlan };
            }
            catch (Exception ex)
            {
                string back;
                try
                {
                    brws.BRWS_WHERE = oldWhere;
                    SaveBrws(brws);
                    DeleteBoxes(queryId);
                    foreach (var row in oldBoxes) SaveBoxRow(row);
                    ForgetAdhocCache(queryId);
                    back = "The query's boxes are as they were.";
                }
                catch (Exception ex2) { back = "Could not put the old boxes back (" + ex2.Message + "). Tell your administrator."; }
                return PublishFail("The boxes were not updated: " + ex.Message, back);
            }
        }

        // the view's columns as the database has them: name, SQL type, length, scale
        private static List<Tuple<string, string, int, int>> ReadViewColumns(string viewName)
        {
            var list = new List<Tuple<string, string, int, int>>();
            using (var cn = new SqlConnection(Cn))
            using (var cmd = new SqlCommand("SELECT TOP 0 * FROM dbo.[" + viewName + "]; " +
                                            "SELECT c.name, t.name, c.max_length, c.scale FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id " +
                                            "WHERE c.object_id = OBJECT_ID(@n) ORDER BY c.column_id", cn))
            {
                cmd.CommandTimeout = 60;
                cmd.Parameters.AddWithValue("@n", "dbo." + viewName);
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                {
                    rd.NextResult();
                    while (rd.Read()) list.Add(Tuple.Create(rd.GetString(0), rd.GetString(1), (int)rd.GetInt16(2), (int)rd.GetByte(3)));
                }
            }
            return list;
        }

        // the run-time copy keeps all headings in one text (1600 characters): long headings are shortened to fit
        private static void FitHeaders(List<ViewBuilderApi.PublishColumn> cols)
        {
            int max = 100;
            while (string.Join(",", cols.Select(c => c.Header)).Length > 1600 && max > 12)
            {
                max -= 8;
                foreach (var c in cols) if (c.Header.Length > max) c.Header = c.Header.Substring(0, max).TrimEnd();
            }
            if (string.Join(",", cols.Select(c => c.Header)).Length > 1600) throw new InvalidOperationException("the view has too many columns for Adhoc Query's column list.");
        }

        // the browse with MecWise's own save, then its run-time copy, as the browse designer does it
        private void SaveBrws(Engine.DDM_BRWS brws)
        {
            brws.Save(DB);
            if (!new Engine.DDM_SCRIPT_PROVIDER(DB).ExecueBrwsScript(PublishProject, brws.BRWS_ID))
                throw new InvalidOperationException("MecWise could not make the browse's run-time copy.");
            new EPF_BRWS_Repository(DB).DeleteCache(brws.BRWS_ID, 0);
        }

        // the boxes, with the query screen's own procedure; checked afterwards (the procedure checks the user's rights first)
        private void SaveBoxes(string queryId, List<ViewBuilderApi.PublishBox> boxes, string user)
        {
            DateTime now = DateTime.Now;
            foreach (var b in boxes)
            {
                SaveBoxRow(new JObject
                {
                    ["PARAM_ID"] = b.Id, ["PARAM_PROMPT"] = b.Prompt, ["PARAM_TYPE"] = b.Type, ["PARAM_ORDER"] = b.Order,
                    ["PARAM_DEF_VALUE"] = b.Default.Length > 0 ? b.Default : null, ["PARAM_VISIBLE"] = "Y",
                    ["PARAM_SQL_STMT"] = b.Sql.Length > 0 ? b.Sql : null, ["SQL_COL"] = b.SqlCol.Length > 0 ? b.SqlCol : null,
                    ["SQL_COL_WIDTH"] = b.SqlColWidth.Length > 0 ? b.SqlColWidth : null, ["RSRV_CHAR_1"] = b.Column,
                    ["QUERY_ID"] = queryId, ["CREA_BY"] = user, ["USER_LOG"] = user
                });
            }
            int saved = Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.DDM_QUERY_PARAM WHERE PROJ_CODE = @p AND QUERY_ID = @q", 30, P("@p", PublishProject), P("@q", queryId)));
            if (saved != boxes.Count) throw new InvalidOperationException("the filter boxes were not saved (" + saved + " of " + boxes.Count + ").");
        }

        private void SaveBoxRow(JObject row)
        {
            var p = new DBParameterCollection();
            p.Add("CMD", "I");
            p.Add("PROJ_CODE", PublishProject);
            foreach (string k in new[] { "QUERY_ID", "PARAM_ID", "PARAM_PROMPT", "PARAM_TYPE", "PARAM_ORDER", "PARAM_DEF_VALUE", "PARAM_VISIBLE",
                                         "PARAM_SQL_STMT", "SQL_COL", "SQL_COL_WIDTH", "RSRV_CHAR_1", "CREA_BY", "USER_LOG" })
            {
                // an empty value is left out: the procedure gets NULL for it, as for the RSRV_ columns
                string val = row[k] == null || row[k].Type == JTokenType.Null ? "" : row[k].ToString();
                if (val.Length == 0) continue;
                p.Add(k, k == "PARAM_ORDER" ? (object)Convert.ToDecimal(val, CultureInfo.InvariantCulture) : val);
            }
            p.Add("CREA_DATE", DateTime.Now);
            p.Add("TIME_LOG", DateTime.Now);
            DB.ExecProcedure("UP_DDM_QUERY_PARAM", p);
        }

        // the query's boxes as they are (to put them back if an update fails)
        private static List<JObject> ReadBoxRows(string queryId)
        {
            var list = new List<JObject>();
            using (var cn = new SqlConnection(Cn))
            using (var cmd = new SqlCommand("SELECT QUERY_ID, PARAM_ID, PARAM_PROMPT, PARAM_TYPE, PARAM_ORDER, PARAM_DEF_VALUE, PARAM_VISIBLE, PARAM_SQL_STMT, " +
                                            "SQL_COL, SQL_COL_WIDTH, RSRV_CHAR_1, CREA_BY, USER_LOG FROM dbo.DDM_QUERY_PARAM WHERE PROJ_CODE = @p AND QUERY_ID = @q", cn))
            {
                cmd.Parameters.AddWithValue("@p", PublishProject);
                cmd.Parameters.AddWithValue("@q", queryId);
                cn.Open();
                using (var rd = cmd.ExecuteReader())
                {
                    while (rd.Read())
                    {
                        var o = new JObject();
                        for (int i = 0; i < rd.FieldCount; i++) o[rd.GetName(i)] = rd.IsDBNull(i) ? null : JToken.FromObject(rd.GetValue(i).ToString());
                        list.Add(o);
                    }
                }
            }
            return list;
        }

        // every box of the query, with the query screen's own procedure
        private void DeleteBoxes(string queryId)
        {
            foreach (var row in ReadBoxRows(queryId))
            {
                var p = new DBParameterCollection();
                p.Add("CMD", "D"); p.Add("PROJ_CODE", PublishProject); p.Add("QUERY_ID", queryId); p.Add("PARAM_ID", row["PARAM_ID"].ToString());
                DB.ExecProcedure("UP_DDM_QUERY_PARAM", p);
            }
        }

        // Adhoc Query keeps a query it loaded for an hour per session (EpfV6BrwsQuery): this session's copy goes, so the boxes show at once
        private void ForgetAdhocCache(string queryId)
        {
            try
            {
                string session = DB.ClientSession == null ? "" : (DB.ClientSession.SessionID ?? "");
                if (session.Length > 0) CacheHelper.Delete("EpfV6BrwsQuery-LoadQueryAsync-" + queryId + "-" + session, "EpfV6BrwsQuery");
            }
            catch (Exception) { /* the copy runs out by itself within the hour */ }
        }

        // a later step failed: take back what this call made, newest first - with MecWise's own procedures for its rows
        private string TakeBack(List<string> made, string viewName, string brwsId, string queryId)
        {
            var left = new List<string>();
            for (int i = made.Count - 1; i >= 0; i--)
            {
                try { RemovePart(made[i], viewName, brwsId, queryId); }
                catch (Exception ex) { left.Add(made[i] + " (" + ex.Message + ")"); }
            }
            if (made.Count == 0) return "";
            return left.Count == 0 ? "Nothing was left behind." : "Could not take back: " + string.Join("; ", left) + ". Tell your administrator.";
        }

        // one part of a publish goes - Publish taking itself back and Unpublish use the same: MecWise's own procedures for its rows
        private void RemovePart(string part, string viewName, string brwsId, string queryId)
        {
            if (part == "boxes" && queryId.Length > 0) DeleteBoxes(queryId);
            else if (part == "query" && queryId.Length > 0)
            {
                var q = new DBParameterCollection();
                q.Add("CMD", "D"); q.Add("PROJ_CODE", PublishProject); q.Add("QUERY_ID", queryId);   // the procedure takes its boxes with it
                DB.ExecProcedure("UP_DDM_QUERY", q);
            }
            else if (part == "browse")
            {
                var e = new DBParameterCollection();
                e.Add("CMD", "D"); e.Add("BRWS_ID", brwsId);
                DB.ExecProcedure("UP_EPF_BRWS", e);
                var b = new DBParameterCollection();
                b.Add("CMD", "D"); b.Add("PROJ_CODE", PublishProject); b.Add("BRWS_ID", brwsId);   // its columns go with it
                DB.ExecProcedure("UP_DDM_BRWS", b);
                try { new EPF_BRWS_Repository(DB).DeleteCache(brwsId, 0); } catch (Exception) { }
            }
            else if (part == "view") Exec("DROP VIEW dbo.[" + viewName + "]", 60);
        }

        // ------------------------------------------------------------------ Unpublish (8-Dec-2026, the user's OK: "removing the adhoc query and the view")

        /// <summary>
        /// Unpublish a LIVE design: what Publish made goes again, with the code Publish uses to take itself back -
        ///   1. the query in Adhoc Query with its filter boxes (UP_DDM_QUERY, which takes the boxes with it)
        ///   2. the browse and its run-time copy (UP_EPF_BRWS, UP_DDM_BRWS - its columns go with it)
        ///   3. the view (DROP VIEW)
        ///   4. the design: a Draft again, without the view's name (who and when: its USER_LOG / TIME_LOG, as for Publish)
        /// Before anything goes, the parts must be this design's own (a View Builder name; the browse says it was made from this
        /// design and reads this view; one query on it) and NOTHING ELSE may use the view or the browse (WhoUses): then nothing is
        /// removed and the answer names what uses it. A part that is already gone is skipped, and a step that fails stops the rest
        /// with the design still Live, so pressing Unpublish again carries on. The lightbulb's report runs made on the query
        /// (DDM_QUERY_AI_RPT) stay, as when MecWise's own Query screen deletes a query. { ok, status, viewName, removed } or
        /// { ok:false, errors }.
        /// </summary>
        public JObject Unpublish(string docType, string deptCode, string runNo, string lineNo)
        {
            JObject denied;
            if (Denied(out denied)) return denied;
            string user = ClientSession.UserID.Trim();
            string run = (runNo ?? "").Trim();
            decimal line;
            if (!decimal.TryParse((lineNo ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out line)) line = 0;
            string status, viewName, title;
            try
            {
                using (var cn = new SqlConnection(Cn))
                using (var cmd = new SqlCommand("SELECT VIEW_STS, VIEW_NAME, VIEW_TITLE FROM dbo.AI_VIEW_DEF " +
                                                "WHERE COMP_CODE = @c AND DOC_TYPE = @d AND DEPT_CODE = @p AND RUN_NO = @r AND LINE_NO = @l", cn))
                {
                    cmd.Parameters.AddWithValue("@c", Comp);
                    cmd.Parameters.AddWithValue("@d", (docType ?? "").Trim());
                    cmd.Parameters.AddWithValue("@p", (deptCode ?? "").Trim());
                    cmd.Parameters.AddWithValue("@r", run);
                    cmd.Parameters.AddWithValue("@l", line);
                    cn.Open();
                    using (var rd = cmd.ExecuteReader())
                    {
                        if (!rd.Read()) return PublishFail("The design was not found. Open it again.");
                        status = Text(rd, 0); viewName = Text(rd, 1); title = Text(rd, 2);
                    }
                }
            }
            catch (Exception ex) { return PublishFail("The design could not be read: " + ex.Message); }
            if (!string.Equals(status, "LIVE", StringComparison.OrdinalIgnoreCase)) return PublishFail("This design is not published, so there is nothing to unpublish.");
            if (!ViewBuilderApi.IsPublishName(viewName))
                return PublishFail("The design's view name \"" + viewName + "\" is not one View Builder makes, so nothing was removed.");
            string brwsId = viewName + "_B", queryId = "", queryTitle = "";
            int boxCount = 0;
            var removed = new List<string>();
            try
            {
                // 1. the parts are this design's own
                if (Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.AI_VIEW_DEF WHERE VIEW_NAME = @v AND VIEW_STS = N'LIVE'", 30, P("@v", viewName))) != 1)
                    return PublishFail("More than one design says it published the view " + viewName + ", so nothing was removed. Tell your administrator.");
                string remark = null, brwsView = null, brwsProj = null;
                using (var cn = new SqlConnection(Cn))
                using (var cmd = new SqlCommand("SELECT PROJ_CODE, BRWS_VIEW, BRWS_REMK FROM dbo.DDM_BRWS WHERE BRWS_ID = @b", cn))
                {
                    cmd.Parameters.AddWithValue("@b", brwsId);
                    cn.Open();
                    using (var rd = cmd.ExecuteReader())
                    {
                        if (rd.Read()) { brwsProj = Text(rd, 0); brwsView = Text(rd, 1); remark = Text(rd, 2); }
                        if (rd.Read()) return PublishFail("MecWise has more than one browse called " + brwsId + ", so nothing was removed. Tell your administrator.");
                    }
                }
                if (remark != null && (!string.Equals(brwsProj, PublishProject, StringComparison.OrdinalIgnoreCase) ||
                                       !string.Equals(brwsView, viewName, StringComparison.OrdinalIgnoreCase) ||
                                       !remark.StartsWith("Made in View Builder (design " + run + ")", StringComparison.Ordinal)))
                    return PublishFail("The browse " + brwsId + " in MecWise was not made from this design, so nothing was removed.");
                var queries = new List<Tuple<string, string, string>>();     // project, number, title of every query on the browse
                using (var cn = new SqlConnection(Cn))
                using (var cmd = new SqlCommand("SELECT PROJ_CODE, QUERY_ID, QUERY_TITLE FROM dbo.DDM_QUERY WHERE BRWS_ID = @b ORDER BY CREA_DATE", cn))
                {
                    cmd.Parameters.AddWithValue("@b", brwsId);
                    cn.Open();
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read()) queries.Add(Tuple.Create(Text(rd, 0), Text(rd, 1), Text(rd, 2)));
                }
                if (queries.Count > 1 || queries.Any(q => !string.Equals(q.Item1, PublishProject, StringComparison.OrdinalIgnoreCase)))
                    return PublishFail("Nothing was removed: Adhoc Query has more than one query on this view (" +
                                       string.Join(", ", queries.Select(q => "\"" + q.Item3 + "\"")) + "). Remove the others in MecWise first, then unpublish.");
                if (queries.Count == 1) { queryId = queries[0].Item2; queryTitle = queries[0].Item3; }
                if (queryId.Length > 0)
                    boxCount = Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.DDM_QUERY_PARAM WHERE PROJ_CODE = @p AND QUERY_ID = @q", 30, P("@p", PublishProject), P("@q", queryId)));

                // 2. nothing else uses them
                var users = WhoUses(viewName, brwsId, queryId);
                if (users.Count > 0)
                    return PublishFail("Nothing was removed: the view " + viewName + " is still used by " + string.Join("; ", users) + ".",
                                       "Stop those using it first, then unpublish.");
            }
            catch (Exception ex) { return PublishFail("Nothing was removed: the checks could not run (" + ex.Message + ")."); }

            // 3. the parts go, newest first; each one is checked gone before the next
            string step = "the query";
            try
            {
                if (queryId.Length > 0)
                {
                    RemovePart("query", viewName, brwsId, queryId);
                    if (Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.DDM_QUERY WHERE PROJ_CODE = @p AND QUERY_ID = @q", 30, P("@p", PublishProject), P("@q", queryId))) != 0)
                        throw new InvalidOperationException("MecWise did not remove it");
                    if (Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.DDM_QUERY_PARAM WHERE PROJ_CODE = @p AND QUERY_ID = @q", 30, P("@p", PublishProject), P("@q", queryId))) != 0)
                        RemovePart("boxes", viewName, brwsId, queryId);
                    ForgetAdhocCache(queryId);
                    removed.Add("the query \"" + queryTitle + "\" in Adhoc Query" + (boxCount > 0 ? " with its " + boxCount + " filter box" + (boxCount == 1 ? "" : "es") : ""));
                }
                step = "the browse " + brwsId;
                if (Convert.ToInt32(Scalar("SELECT (SELECT COUNT(*) FROM dbo.DDM_BRWS WHERE BRWS_ID = @b) + (SELECT COUNT(*) FROM dbo.EPF_BRWS WHERE BRWS_ID = @b)", 30, P("@b", brwsId))) > 0)
                {
                    RemovePart("browse", viewName, brwsId, queryId);
                    if (Convert.ToInt32(Scalar("SELECT (SELECT COUNT(*) FROM dbo.DDM_BRWS WHERE BRWS_ID = @b) + (SELECT COUNT(*) FROM dbo.EPF_BRWS WHERE BRWS_ID = @b)", 30, P("@b", brwsId))) != 0)
                        throw new InvalidOperationException("MecWise did not remove it");
                    removed.Add("the browse " + brwsId);
                }
                step = "the view " + viewName;
                if (Scalar("SELECT OBJECT_ID(@n, N'V')", 30, P("@n", "dbo." + viewName)) != null)
                {
                    RemovePart("view", viewName, brwsId, queryId);
                    if (Scalar("SELECT OBJECT_ID(@n)", 30, P("@n", "dbo." + viewName)) != null) throw new InvalidOperationException("it is still in the database");
                    removed.Add("the view " + viewName);
                }
                else if (Scalar("SELECT OBJECT_ID(@n)", 30, P("@n", "dbo." + viewName)) != null)
                    throw new InvalidOperationException("the database has something called " + viewName + " that is not a view - left as it is");
            }
            catch (Exception ex)
            {
                return PublishFail("Unpublish stopped at " + step + ": " + ex.Message + ".",
                                   (removed.Count > 0 ? "Already removed: " + string.Join("; ", removed) + ". " : "Nothing was removed. ") +
                                   "The design stays Live: press Unpublish again, or tell your administrator.");
            }

            // 4. the design: a Draft again
            try
            {
                int n = Exec("UPDATE dbo.AI_VIEW_DEF SET VIEW_STS = N'DRAFT', VIEW_NAME = NULL, USER_LOG = @u, TIME_LOG = dbo.GetLocDate() " +
                             "WHERE COMP_CODE = @c AND DOC_TYPE = @d AND DEPT_CODE = @p AND RUN_NO = @r AND LINE_NO = @l AND VIEW_STS = N'LIVE'", 30,
                             P("@u", user), P("@c", Comp), P("@d", (docType ?? "").Trim()), P("@p", (deptCode ?? "").Trim()), P("@r", run), P("@l", line));
                if (n != 1) throw new InvalidOperationException("the design was not Live any more");
            }
            catch (Exception ex)
            {
                return PublishFail("Removed " + string.Join("; ", removed) + ", but the design could not be made a draft again: " + ex.Message + ". Tell your administrator.");
            }
            return new JObject
            {
                ["ok"] = true, ["status"] = "DRAFT", ["viewName"] = viewName, ["title"] = title,
                ["removed"] = new JArray(removed.Cast<object>().ToArray())
            };
        }

        /// <summary>
        /// What else uses a published view or its browse, in plain words (empty = nothing): database objects whose text names the view,
        /// MecWise's browses, forms, screens, field checks, pick lists, older Adhoc queries, scheduled reports and saved queries that
        /// name it, and any MecWise table that points at the browse (BRWS_ID) other than the browse's own. The view's own query and
        /// its filter boxes do not count. Reports kept as files (.repx) are not read.
        /// </summary>
        private static List<string> WhoUses(string viewName, string brwsId, string queryId)
        {
            var found = new List<string>();
            // the view's name as a whole word in SQL text (a View Builder name is capitals, digits and underscores only)
            string pat = "%[^A-Za-z0-9_]" + viewName.Replace("_", "[_]") + "[^A-Za-z0-9_]%";
            var word = new System.Text.RegularExpressions.Regex("(?<![A-Za-z0-9_])" + viewName + "(?![A-Za-z0-9_])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // the database's own objects (about 11,000): a quick case-blind search on the text, then the whole word here (a LIKE with
            // the word's edges over every object's text took 11 s on the test site, this about 1.5 s)
            const string modules =
                "SELECT OBJECT_SCHEMA_NAME(m.object_id) + N'.' + OBJECT_NAME(m.object_id), m.definition FROM sys.sql_modules m " +
                "WHERE m.object_id <> ISNULL(OBJECT_ID(@full), 0) AND CHARINDEX(@up COLLATE Latin1_General_BIN2, UPPER(m.definition) COLLATE Latin1_General_BIN2) > 0";
            // MecWise's rows that name it (each name in the database's own collation: the system tables' differs)
            const string named =
                "SELECT TOP 12 kind, name FROM (" +
                " SELECT N'the MecWise browse ' AS kind, RTRIM(BRWS_ID) COLLATE DATABASE_DEFAULT AS name FROM dbo.DDM_BRWS WHERE BRWS_ID <> @b AND (BRWS_VIEW = @v OR N' ' + ISNULL(BRWS_SQL, N'') + N' ' LIKE @pat)" +
                " UNION ALL SELECT N'the MecWise browse ', RTRIM(BRWS_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_BRWS WHERE BRWS_ID <> @b AND N' ' + ISNULL(BRWS_SQL, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'the MecWise browse ', RTRIM(BRWS_ID) COLLATE DATABASE_DEFAULT FROM dbo.DDM_BRWS_COLUMN WHERE BRWS_ID <> @b AND VIEW_NAME = @v" +
                " UNION ALL SELECT N'the MecWise browse ', RTRIM(BRWS_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_BRWS_COLUMN WHERE BRWS_ID <> @b AND VIEW_NAME = @v" +
                " UNION ALL SELECT N'the MecWise form ', RTRIM(PROJ_CODE) + N' / ' + RTRIM(FORM_ID) COLLATE DATABASE_DEFAULT FROM dbo.DDM_FORMS WHERE BASE_VIEW = @v" +
                " UNION ALL SELECT N'the MecWise screen ', RTRIM(SCRN_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_SCRN WHERE BASE_VIEW = @v" +
                " UNION ALL SELECT N'a field check on the form ', RTRIM(PROJ_CODE) + N' / ' + RTRIM(FORM_ID) + N'.' + RTRIM(FIELD_ID) COLLATE DATABASE_DEFAULT FROM dbo.DDM_FLD_VLDN WHERE FK_BASE_VIEW = @v OR PK_BASE_VIEW = @v" +
                " UNION ALL SELECT N'a field check on the screen ', RTRIM(SCRN_ID) + N'.' + RTRIM(FIELD_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_FLD_VLDN WHERE FK_BASE_VIEW = @v OR PK_BASE_VIEW = @v" +
                " UNION ALL SELECT N'the older Adhoc query ', RTRIM(QUERY_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_ADHOC_QUERY WHERE SOURCE_VIEW = @v OR N' ' + ISNULL(SOURCE_FUNC, '') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'a pick list of the Adhoc query ', RTRIM(QUERY_ID) + N'.' + RTRIM(PARAM_ID) COLLATE DATABASE_DEFAULT FROM dbo.DDM_QUERY_PARAM WHERE QUERY_ID <> @q AND N' ' + ISNULL(PARAM_SQL_STMT, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'a pick list of the browse ', RTRIM(BRWS_ID) + N'.' + RTRIM(PARAM_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_BRWS_PARAMS WHERE BRWS_ID <> @b AND N' ' + ISNULL(PARAM_SQL, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'the pick list ', RTRIM(PARAM_KEY) + N'.' + RTRIM(PARAM_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_PARAMS WHERE N' ' + ISNULL(PARAM_SQL, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'a pick list of the older Adhoc query ', RTRIM(QUERY_KEY) + N'.' + RTRIM(PARAM_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_ADHQRY_PARAMS WHERE N' ' + ISNULL(PARAM_SQL, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'a pick list of the notification ', RTRIM(EVENT_ID) + N'.' + RTRIM(PARAM_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_NTFN_EVENT_PARAMS WHERE N' ' + ISNULL(PARAM_SQL, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'a pick list of the report ', RTRIM(REPORT_ID) COLLATE DATABASE_DEFAULT FROM dbo.REPORT_DEFN_DETAILS WHERE N' ' + ISNULL(PARAM_SQL_STMT, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'the scheduled report ', RTRIM(RUN_NO) COLLATE DATABASE_DEFAULT FROM dbo.EPF_RPT_SCHDL WHERE N' ' + ISNULL(QBUILDER_SQL_VALUE, N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'the MecWise item ', RTRIM(MP_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_MP WHERE N' ' + ISNULL(CONVERT(NVARCHAR(MAX), SQL_STAT), N'') + N' ' LIKE @pat" +
                " UNION ALL SELECT N'a saved query on the browse ', RTRIM(BRWS_ID) COLLATE DATABASE_DEFAULT FROM dbo.EPF_QUERY WHERE N' ' + ISNULL(SQL_CRITERIA_1, N'') + N' ' + ISNULL(SQL_CRITERIA_2, N'') + N' ' LIKE @pat" +
                ") u";
            using (var cn = new SqlConnection(Cn))
            {
                cn.Open();
                using (var cmd = new SqlCommand(modules, cn) { CommandTimeout = 120 })
                {
                    cmd.Parameters.AddWithValue("@full", "dbo." + viewName);
                    cmd.Parameters.AddWithValue("@up", viewName.ToUpperInvariant());
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read()) if (!rd.IsDBNull(1) && word.IsMatch(rd.GetString(1))) found.Add("the database object " + Text(rd, 0));
                }
                using (var cmd = new SqlCommand(named, cn) { CommandTimeout = 120 })
                {
                    cmd.Parameters.AddWithValue("@v", viewName);
                    cmd.Parameters.AddWithValue("@b", brwsId);
                    cmd.Parameters.AddWithValue("@q", queryId ?? "");
                    cmd.Parameters.AddWithValue("@pat", pat);
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read()) found.Add(Text(rd, 0) + " " + Text(rd, 1));    // Text trims: the space between goes back here
                }
                // any other MecWise table that points at the browse: the browse's own tables and its query (checked before) do not count
                var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DDM_BRWS", "DDM_BRWS_COLUMN", "DDM_BRWS_COLUMN_LANG", "EPF_BRWS",
                    "EPF_BRWS_COLUMN", "EPF_BRWS_HDR", "EPF_BRWS_LANG", "EPF_BRWS_PARAMS", "EPF_BRWS_PARAMS_LANG", "DDM_QUERY" };
                var tables = new List<string>();
                using (var cmd = new SqlCommand("SELECT t.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE c.name = N'BRWS_ID' AND SCHEMA_NAME(t.schema_id) = N'dbo' ORDER BY t.name", cn))
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read()) if (!own.Contains(rd.GetString(0))) tables.Add(rd.GetString(0));
                if (tables.Count > 0)
                {
                    string counts = string.Join(" UNION ALL ", tables.Select(t => "SELECT N'" + t.Replace("'", "''") + "' AS t, COUNT(*) AS n FROM dbo.[" + t.Replace("]", "]]") + "] WHERE BRWS_ID = @b"));
                    using (var cmd = new SqlCommand("SELECT t, n FROM (" + counts + ") x WHERE n > 0", cn) { CommandTimeout = 120 })
                    {
                        cmd.Parameters.AddWithValue("@b", brwsId);
                        using (var rd = cmd.ExecuteReader())
                            while (rd.Read()) found.Add("MecWise's " + rd.GetString(0) + " (" + rd.GetInt32(1) + " row" + (rd.GetInt32(1) == 1 ? "" : "s") + " on the browse " + brwsId + ")");
                    }
                }
            }
            return found.Distinct().Take(12).ToList();
        }

        private static JObject PublishFail(params string[] errors)
        {
            return new JObject { ["ok"] = false, ["errors"] = new JArray(errors.Where(e => !string.IsNullOrEmpty(e)).Cast<object>().ToArray()) };
        }
        private static string Text(SqlDataReader rd, int i) { return rd.IsDBNull(i) ? "" : rd.GetValue(i).ToString().Trim(); }
        private static string Cut(string s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s.Substring(0, max).TrimEnd() : s; }
        private static SqlParameter P(string name, object value) { return new SqlParameter(name, value ?? DBNull.Value); }
        private static object Scalar(string sql, int timeout, params SqlParameter[] ps)
        {
            using (var cn = new SqlConnection(Cn))
            using (var cmd = new SqlCommand(sql, cn) { CommandTimeout = timeout })
            {
                cmd.Parameters.AddRange(ps);
                cn.Open();
                object o = cmd.ExecuteScalar();
                return o == DBNull.Value ? null : o;
            }
        }
        private static int Exec(string sql, int timeout, params SqlParameter[] ps)
        {
            using (var cn = new SqlConnection(Cn))
            using (var cmd = new SqlCommand(sql, cn) { CommandTimeout = timeout })
            {
                cmd.Parameters.AddRange(ps);
                cn.Open();
                return cmd.ExecuteNonQuery();
            }
        }
    }
}

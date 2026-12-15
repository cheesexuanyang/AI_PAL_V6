#region "Imports"
using MecWise.Blazor.Common;
using MecWise.Blazor.Components;
using Microsoft.JSInterop;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#endregion

namespace Mecwise.HR.ViewBuilder.Client
{
    // Client side of the View Builder screen (form AI_VIEW_DEF on table AI_VIEW_DEF), 4 Dec 2026.
    // Program ID on the form: Mecwise.HR.ViewBuilder.Client.AI_VIEW_DEF_BLZ
    //
    // Fields on the form (Form Builder). All of them are HIDDEN on the form; the script draws what the user sees:
    //   VIEW_TITLE, VIEW_DESC     what the view is, in words - typed in the script's header strip, copied here on Save
    //   VIEW_STS, VIEW_NAME       DRAFT / LIVE, and AV_... once published (Publish below, 7-Dec-2026; Unpublish makes it a DRAFT
    //                             again, 8-Dec-2026) - shown in the strip
    //   PLAN_JSON, VIEW_SQL, SENS_REASON   the map's plan, the checked SQL, the reason for sensitive columns
    //   LIT_MAP                   literal - AI_VIEW_DEF_BLZ.js + viewbuilder-map.js draw the strip, the map and the tabs into it
    //
    // AI Pal beside the map (the prototype's layout): the server names the user's View Builder agent (Agent), the script
    // lays AI Pal's window over the slot on the left and asks OpenAiPal below to open it on that agent.
    //
    // Who does what:
    //   viewbuilder-map.js     draws the map (tables, joins, columns, filters, totals) and asks for the checks
    //   AI_VIEW_DEF_BLZ.js     the glue: mounts the map into LIT_MAP, hands its questions to this class
    //   this class             passes the questions to the server and puts the plan into the record on Save
    //   the server             Mecwise.HR.ViewBuilder.Server.AI_VIEW_DEF_BLZ (admins only): the catalogue and the builder
    //
    // Save is the title bar's own Save: ValidEntryAsync copies the map's plan, SQL and reason into the hidden fields and
    // lets the platform save the record as usual. A plan with problems still saves as a draft (with a warning).
    //
    // "Open on the map" (AI Pal's draft card, chat.js): the card's draft comes here in one of two ways, and either way the
    // SERVER checks its seal first (made by the program, for this user and company, unchanged) - see TakeDraft:
    //   - this screen is not open: the card stores the draft in the browser and opens a new design; ShowRecAsync takes it
    //   - this screen is open:     the card calls vbScreen.offerDraft, which asks TakeDraft below and offers it on the map
    public class AI_VIEW_DEF_BLZ : Screen
    {
        #region "Declare Variable"
        const string SERVER_ASM = "Mecwise.HR.ViewBuilder.Server";     // the module's own server DLL (10-Dec-2026; was MecWise.Blazor.Api.Services)
        const string SERVER_CLS = "AI_VIEW_DEF_BLZ";
        const string LIT_ID = "LIT_MAP";
        const string JS_MOUNT = "vbScreen.mount";
        const string JS_IS_MOUNTED = "vbScreen.isMounted";
        const string JS_STATE = "vbScreen.getState";
        const string JS_TAKE_WAITING = "vbScreen.takeWaiting";
        const string JS_SET_META = "vbScreen.setMeta";
        const string NOT_ADMIN = "View Builder is for administrators. You are signed in the ordinary way, so nothing here can be searched, checked or opened from AI Pal. " +
                                 "Sign out and sign in through the admin sign-in (the site address with ?RT=1 at the end).";

        DotNetObjectReference<AI_VIEW_DEF_BLZ>? _jsRef;
        string _loadedKey = "";     // which record the map shows ("NEW" for a new one)
        string _mountedPlan = "";   // the plan the map was last given (the record's, or a draft from AI Pal)
        int _version;               // bumped per mount, so the JS knows a mount is for new data
        string? _agentJson;         // the user's View Builder agent as JSON { key, name, keys }; "" = none; null = not asked yet
        string _agentKey = "";      // its key "COMP|DOC|DEPT|RUN": what AI Pal is opened on
        bool _newDesign;            // the record just loaded is a new design with nothing on the map: told to the script once
        string _liveQueryId = "";   // a published (Live) design: its query in Adhoc Query, for "Open in Adhoc Query" (7-Dec-2026)
        string _liveMenu = "";      // ...and where that query is listed
        string _mapStatus = "";     // the status and view name the map shows (LIVE once published): a Save keeps a live design live
        string _mapViewName = "";
        #endregion

        #region "Screen Events"
        protected override async Task<object> ShowRecAsync()
        {
            // The platform can show the same record more than once (a cached record's background refresh); only a different
            // record, or the first one, mounts the map again - so unsaved changes on the map are kept.
            string key = RecordKey();
            if (key != _loadedKey)
            {
                _loadedKey = key;
                string plan = GetFieldValue<string>("PLAN_JSON").ToStr();
                // a new design: a draft sent over by AI Pal's card may be waiting in the browser - it is taken once
                if (key == "NEW")
                {
                    string draft = await TakeWaitingDraftAsync();
                    if (draft.Length > 0) plan = draft;
                }
                // a new design with nothing on the map: AI Pal beside it starts a fresh chat (only this mount says so - a
                // redraw's mount later must not start another one in the middle of the user's conversation)
                _newDesign = key == "NEW" && plan.Length == 0;
                // AI Pal sits beside the map (the prototype's layout) when this user has a View Builder agent: asked once
                if (_agentJson == null) _agentJson = await AskAgentAsync();
                await MountAsync(plan);
            }
            else if (key != "NEW")
            {
                // the same record shown again (MecWise's refresh of a record it first showed from its own stored copy): the TABLE says
                // whether it is Live. Published since, or unpublished since (8-Dec-2026, perhaps in another window): the map's header
                // strip is told and the map locks or unlocks; the map itself is kept as it is
                await AskLiveStateAsync();
                bool liveNow = IsLive(GetFieldValue<string>("VIEW_STS").ToStr());
                if (liveNow != IsLive(_mapStatus)) await PushMetaAsync();
                else if (liveNow)
                {
                    // a live design shown again: its filter boxes may have been updated since the stored copy was made (8-Dec-2026) -
                    // the map is drawn again only when the record's boxes differ from the ones on the map (nothing else can change)
                    string plan = GetFieldValue<string>("PLAN_JSON").ToStr();
                    if (plan.Length > 0 && BoxTicks(plan) != BoxTicks(_mountedPlan)) await MountAsync(plan);
                }
            }
            return await Task.FromResult<object>(true);
        }

        protected override async Task<object> AfterRenderAsync()
        {
            // A redraw of the screen can replace the Literal's element; isMounted moves the drawn map into the new one when it can.
            FieldLiteral? lit = Literal();
            if (lit != null && _loadedKey.Length > 0 && !await Session.ExecJSAsync<bool>(JS_IS_MOUNTED, lit.ElementID, _version))
            {
                // the drawn map was lost with the old element: draw it again from the record's plan, or (a new design that
                // came from AI Pal and is not saved yet) from the plan it was given
                string saved = GetFieldValue<string>("PLAN_JSON").ToStr();
                await MountAsync(saved.Length > 0 ? saved : _mountedPlan);
            }
            return await base.AfterRenderAsync();
        }

        // The title bar's Save: the map's plan goes into the record, then the platform saves it.
        protected override async Task<bool> ValidEntryAsync()
        {
            FieldLiteral? lit = Literal();
            if (lit != null)
            {
                string stateJson = await Session.ExecJSAsync<string>(JS_STATE, lit.ElementID) ?? "";
                if (!string.IsNullOrWhiteSpace(stateJson))
                {
                    JObject st = JObject.Parse(stateJson);
                    JToken plan = st["plan"] ?? new JObject();
                    SetFieldValue("PLAN_JSON", plan.ToString(Formatting.None));
                    _mountedPlan = plan.ToString(Formatting.None);    // what the map has (a live design's boxes are compared with it)
                    SetFieldValue("VIEW_SQL", st["sql"].ToStr());
                    SetFieldValue("SENS_REASON", plan["sensitiveReason"].ToStr());
                    // the title and "what the view gives" are typed in the header strip the script draws (the form keeps
                    // the fields themselves hidden): what was typed goes into the record's own fields
                    if (st["title"] != null) SetFieldValue("VIEW_TITLE", Cut(st["title"].ToStr().Trim(), 100));
                    if (st["desc"] != null) SetFieldValue("VIEW_DESC", Cut(st["desc"].ToStr().Trim(), 500));
                    // a published design stays Live with its view's name, whatever an older copy of the record on screen says - unless
                    // the TABLE says it was unpublished meanwhile (8-Dec-2026, another window): then it saves as the draft it is now
                    if (IsLive(_mapStatus))
                    {
                        string? table = await AskLiveStateAsync();      // null: the table could not be asked - it stays Live as before
                        if (table == null || IsLive(table))
                        {
                            SetFieldValue("VIEW_STS", "LIVE");
                            if (_mapViewName.Length > 0) SetFieldValue("VIEW_NAME", _mapViewName);
                        }
                        else await PushMetaAsync();
                    }
                    if (!(st["ok"]?.Value<bool>() ?? false) && !string.IsNullOrEmpty(plan["base"].ToStr()))
                    {
                        Session.ToastMessage("Saved as a draft. The map still has problems - see the SQL tab.", ToastMessageType.warning);
                    }
                }
            }
            return await base.ValidEntryAsync();
        }
        #endregion

        #region "Called from AI_VIEW_DEF_BLZ.js (the map's questions)"
        [JSInvokable] public Task<string> Search(string words) { return CallAsync("Search", words); }
        [JSInvokable] public Task<string> Describe(string tableName) { return CallAsync("Describe", tableName); }
        [JSInvokable] public Task<string> Joins(string tableNames) { return CallAsync("Joins", tableNames); }
        [JSInvokable] public Task<string> Build(string planJson) { return CallAsync("Build", planJson); }
        // the SQL tab's "Check and use" (4-Dec-2026): SQL typed by hand, read back into a plan by the server; the map takes the plan
        [JSInvokable] public Task<string> FromSql(string sql, string planJson) { return CallAsync("FromSql", sql, planJson); }
        // "+ Add table" (4-Dec-2026): the tables and views that join to the ones on the map, shown before anything is typed
        [JSInvokable] public Task<string> Neighbours(string tableNames) { return CallAsync("Neighbours", tableNames); }
        // the map reports the design on it after every change; the server keeps it in memory for the View Builder agent (4-Dec-2026)
        [JSInvokable] public Task<string> MapPlan(string planJson) { return CallAsync("MapPlan", planJson); }

        // AI Pal's card was pressed while this screen is open: the server checks the draft's seal; the JS then offers it on the map.
        [JSInvokable] public Task<string> TakeDraft(string planJson, string seal) { return AskDraftAsync(planJson, seal); }

        // The screen's script asks for AI Pal: once when the screen is up and wide enough to hold it on the left, and when
        // the user presses "Ask AI Pal". It opens on the user's View Builder agent (the chat shows that agent's newest talk).
        [JSInvokable]
        public Task<string> OpenAiPal()
        {
            if (_agentKey.Length == 0) return Task.FromResult("none");
            return Task.FromResult(OpenAgentChat(_agentKey) ? "ok" : "unavailable");
        }

        // AI Pal's window is opened through the platform's own service, Screen.AiChatUi.Open(AiChatUiType.AiPalAgent,
        // "AgentId:<key>") - what the Adhoc Query screen does for the Report Design agent. The site's build of the platform
        // has it; the older copy this project compiles against (the shared References folder) does not, so it is reached by
        // name here. A site without it simply has no AI Pal beside the map (false).
        private bool OpenAgentChat(string agentKey)
        {
            try
            {
                object? ui = typeof(Screen).GetProperty("AiChatUi")?.GetValue(this);
                if (ui == null) return false;
                foreach (System.Reflection.MethodInfo m in ui.GetType().GetMethods())
                {
                    System.Reflection.ParameterInfo[] ps = m.GetParameters();
                    if (m.Name != "Open" || ps.Length != 2 || !ps[0].ParameterType.IsEnum || ps[1].ParameterType != typeof(string)) continue;
                    m.Invoke(ui, new object?[] { Enum.Parse(ps[0].ParameterType, "AiPalAgent"), "AgentId:" + agentKey });
                    return true;
                }
            }
            catch (Exception)
            {
                // an older or different platform build: no AI Pal here, the screen still works as a plain designer
            }
            return false;
        }

        // Publish (7-Dec-2026, the user's OK: one click): the map's purple Publish, then Yes. The design is saved first with the
        // screen's own Save (as the title bar's Save does it: the map's plan goes into the record), then the SERVER makes the view
        // and adds it to Adhoc Query from the SAVED design - nothing the browser sends is used for it. A new design's first Save
        // draws the screen again (MecWise opens the saved record); the script carries the answer over to the map that is there then.
        // The answer is JSON for the script: { ok, viewName, queryId, menu } or { ok:false, errors }.
        [JSInvokable]
        public async Task<string> Publish()
        {
            if (!Session.IsAdmin) return Refusal(NOT_ADMIN);
            try
            {
                if (!await ScreenValidEntryAsync()) return Refusal("The design could not be saved, so it was not published. See the message above, then press Publish again.");
                if (!await ScreenSaveRecAsync()) return Refusal("The design could not be saved, so it was not published.");
                string run = GetFieldValue<string>("RUN_NO").ToStr().Trim();
                if (run.Length == 0) return Refusal("The design got no run number when it was saved, so it was not published.");
                JObject? res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "Publish",
                    GetFieldValue<string>("DOC_TYPE").ToStr().Trim(), GetFieldValue<string>("DEPT_CODE").ToStr().Trim(), run,
                    GetFieldValue<string>("LINE_NO").ToStr().Trim());
                if (res == null) return Refusal("No answer from the server.");
                if (res["ok"]?.Value<bool>() ?? false)
                {
                    _liveQueryId = res["queryId"].ToStr();
                    _liveMenu = res["menu"].ToStr();
                    _mapStatus = "LIVE";                      // the script puts the map in its Live state with this answer
                    _mapViewName = res["viewName"].ToStr();
                    // the record now says Live, with the view's name and SQL: the screen's copy of those fields too, so a later Save
                    // keeps what the server wrote (the record's save procedure checks no time stamp)
                    SetFieldValue("VIEW_STS", "LIVE");
                    SetFieldValue("VIEW_NAME", res["viewName"].ToStr());
                    SetFieldValue("VIEW_SQL", res["sql"].ToStr());
                    Refresh();
                }
                return res.ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                return Refusal("Publish could not run: " + ex.Message);
            }
        }

        private static string Refusal(string why)
        {
            return new JObject { ["ok"] = false, ["errors"] = new JArray(why) }.ToString(Formatting.None);
        }

        // "Update boxes" on a live design (8-Dec-2026, the user's OK): the map's Update boxes, then Yes. The SERVER reads the design
        // again and takes only the ticks from this plan; it changes the query's boxes in Adhoc Query (not the view) and keeps the
        // ticks in the saved design. The screen's copy of the plan follows, so a later Save keeps them.
        [JSInvokable]
        public async Task<string> UpdateBoxes(string planJson)
        {
            if (!Session.IsAdmin) return Refusal(NOT_ADMIN);
            string run = GetFieldValue<string>("RUN_NO").ToStr().Trim();
            if (run.Length == 0) return Refusal("Save and publish the design first.");
            try
            {
                JObject? res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "UpdateBoxes",
                    GetFieldValue<string>("DOC_TYPE").ToStr().Trim(), GetFieldValue<string>("DEPT_CODE").ToStr().Trim(), run,
                    GetFieldValue<string>("LINE_NO").ToStr().Trim(), planJson ?? "");
                if (res == null) return Refusal("No answer from the server.");
                if ((res["ok"]?.Value<bool>() ?? false) && res["plan"].ToStr().Length > 0)
                {
                    SetFieldValue("PLAN_JSON", res["plan"].ToStr());
                    _mountedPlan = res["plan"].ToStr();
                }
                return res.ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                return Refusal("Update boxes could not run: " + ex.Message);
            }
        }

        // Unpublish (8-Dec-2026, the user's OK: the Adhoc query and the view go): the map's Unpublish, then Yes. The SERVER checks that
        // nothing else uses the view, removes the query (with its filter boxes), the browse and the view, and makes the design a Draft.
        // The screen's fields follow, so a later Save keeps it a draft; the script unlocks the map with the answer.
        [JSInvokable]
        public async Task<string> Unpublish()
        {
            if (!Session.IsAdmin) return Refusal(NOT_ADMIN);
            string run = GetFieldValue<string>("RUN_NO").ToStr().Trim();
            if (run.Length == 0) return Refusal("This design is not saved, so there is nothing to unpublish.");
            try
            {
                JObject? res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "Unpublish",
                    GetFieldValue<string>("DOC_TYPE").ToStr().Trim(), GetFieldValue<string>("DEPT_CODE").ToStr().Trim(), run,
                    GetFieldValue<string>("LINE_NO").ToStr().Trim());
                if (res == null) return Refusal("No answer from the server.");
                if (res["ok"]?.Value<bool>() ?? false)
                {
                    _liveQueryId = ""; _liveMenu = "";
                    _mapStatus = "DRAFT"; _mapViewName = "";
                    SetFieldValue("VIEW_STS", "DRAFT");
                    SetFieldValue("VIEW_NAME", "");
                }
                return res.ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                return Refusal("Unpublish could not run: " + ex.Message);
            }
        }

        // which columns of a plan have a filter box, e.g. "1,3," ("" for none or a plan that cannot be read)
        private static string BoxTicks(string planJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(planJson)) return "";
                JArray? cols = JObject.Parse(planJson)["columns"] as JArray;
                if (cols == null) return "";
                string ticks = "";
                for (int i = 0; i < cols.Count; i++)
                {
                    JToken? b = cols[i]["box"];
                    if (b != null && (b.Type == JTokenType.Boolean ? b.Value<bool>() : b.ToStr() == "Y" || b.ToStr() == "1" || b.ToStr().ToLower() == "true")) ticks += i + ",";
                }
                return ticks;
            }
            catch (Exception)
            {
                return "";
            }
        }

        // A saved design's state as the TABLE has it (7-Dec-2026): MecWise may first show its own stored copy of the record, from before a
        // Publish - or from before an Unpublish (8-Dec-2026). The table's status and view name go into the screen's fields (so a Save keeps
        // them), and a live design's query in Adhoc Query is kept for the header strip's "Open in Adhoc Query". Returns the table's status
        // ("" when it has none), or null when the table could not be asked (the record's own fields are used then).
        private async Task<string?> AskLiveStateAsync()
        {
            _liveQueryId = ""; _liveMenu = "";
            string run = GetFieldValue<string>("RUN_NO").ToStr().Trim();
            if (!Session.IsAdmin || run.Length == 0) return null;
            try
            {
                JObject? res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "LiveState",
                    GetFieldValue<string>("DOC_TYPE").ToStr().Trim(), GetFieldValue<string>("DEPT_CODE").ToStr().Trim(), run,
                    GetFieldValue<string>("LINE_NO").ToStr().Trim());
                if (res == null || !(res["ok"]?.Value<bool>() ?? false)) return null;
                string status = res["status"].ToStr().Trim();
                if (!IsLive(status))
                {
                    // not published (any more): an older copy of the record on the screen must not say Live
                    if (IsLive(GetFieldValue<string>("VIEW_STS").ToStr()))
                    {
                        SetFieldValue("VIEW_STS", status.Length > 0 ? status : "DRAFT");
                        SetFieldValue("VIEW_NAME", res["viewName"].ToStr());
                    }
                    return status;
                }
                if (!IsLive(GetFieldValue<string>("VIEW_STS").ToStr())) SetFieldValue("VIEW_STS", "LIVE");
                if (GetFieldValue<string>("VIEW_NAME").ToStr().Trim() != res["viewName"].ToStr()) SetFieldValue("VIEW_NAME", res["viewName"].ToStr());
                _liveQueryId = res["queryId"].ToStr();
                _liveMenu = res["menu"].ToStr();
                return status;
            }
            catch (Exception)
            {
                return null;    // the record's own fields are used then
            }
        }

        private static bool IsLive(string? status)
        {
            return string.Equals((status ?? "").Trim(), "LIVE", StringComparison.OrdinalIgnoreCase);
        }

        // The header strip's data for the script: title, description, status, the view's name, and a live design's query.
        private string MetaJson()
        {
            return new JObject
            {
                ["title"] = GetFieldValue<string>("VIEW_TITLE").ToStr(), ["desc"] = GetFieldValue<string>("VIEW_DESC").ToStr(),
                ["status"] = GetFieldValue<string>("VIEW_STS").ToStr(), ["viewName"] = GetFieldValue<string>("VIEW_NAME").ToStr(),
                // a published design: its query in Adhoc Query ("Open in Adhoc Query"), and where it is listed (7-Dec-2026)
                ["queryId"] = _liveQueryId, ["menu"] = _liveMenu
            }.ToString(Formatting.None);
        }

        // The record became Live while the map was on the page (MecWise's refresh brought the published record): the map is told.
        private async Task PushMetaAsync()
        {
            FieldLiteral? lit = Literal();
            if (lit == null) return;
            _mapStatus = GetFieldValue<string>("VIEW_STS").ToStr().Trim();
            _mapViewName = GetFieldValue<string>("VIEW_NAME").ToStr().Trim();
            try { await Session.ExecJSAsync<bool>(JS_SET_META, lit.ElementID, MetaJson()); }
            catch (Exception) { /* an older script: the status shows the next time the design opens */ }
        }

        // The offered draft was put on the map: its name fills an empty View title.
        [JSInvokable]
        public Task<string> DraftApplied(string name)
        {
            FillTitle(name);
            Refresh();
            return Task.FromResult("ok");
        }

        // The answer goes back to the JS as JSON text (the JS parses it).
        private async Task<string> CallAsync(string function, params string[] arguments)
        {
            try
            {
                JObject? res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, function, arguments.Select(a => (object)(a ?? "")).ToArray());
                return res == null ? "{\"ok\":false,\"errors\":[\"No answer from the server.\"]}" : res.ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                return new JObject { ["ok"] = false, ["errors"] = new JArray("The server could not answer: " + ex.Message) }.ToString(Formatting.None);
            }
        }
        #endregion

        #region "A draft from AI Pal's card"
        // The seal check and the re-reading of the plan happen on the server (TakeDraft); the answer is JSON text:
        // { ok, name, plan } or { ok:false, errors }.
        private async Task<string> AskDraftAsync(string planJson, string seal)
        {
            try
            {
                JObject? res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "TakeDraft", planJson ?? "", seal ?? "");
                return res == null ? "{\"ok\":false,\"errors\":[\"No answer from the server.\"]}" : res.ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                return new JObject { ["ok"] = false, ["errors"] = new JArray("The server could not answer: " + ex.Message) }.ToString(Formatting.None);
            }
        }

        // The card stored its draft in the browser before opening this screen ({ plan, seal }): take it once, have the server
        // check it, and return the plan for the map ("" when there is none or it was refused).
        private async Task<string> TakeWaitingDraftAsync()
        {
            try
            {
                string raw = await Session.ExecJSAsync<string>(JS_TAKE_WAITING) ?? "";
                if (string.IsNullOrWhiteSpace(raw)) return "";
                JObject waiting = JObject.Parse(raw);
                JObject res = JObject.Parse(await AskDraftAsync(waiting["plan"].ToStr(), waiting["seal"].ToStr()));
                if (!(res["ok"]?.Value<bool>() ?? false))
                {
                    string why = "";
                    try { why = res["errors"]?[0].ToStr() ?? ""; } catch (Exception) { }
                    Session.ToastMessage(why.Length > 0 ? why : "The draft from AI Pal could not be opened.", ToastMessageType.warning);
                    return "";
                }
                FillTitle(res["name"].ToStr());
                return (res["plan"] ?? new JObject()).ToString(Formatting.None);
            }
            catch (Exception)
            {
                return "";      // no draft is better than a screen that does not open
            }
        }

        // The View Builder agent this user may chat with, as JSON { key, name, keys }; "" when there is none or the sign-in is
        // not an administrator's - the screen is then a plain designer, without AI Pal beside the map. keys = every View
        // Builder agent this user may use: beside the map, AI Pal's agent list shows only these.
        private async Task<string> AskAgentAsync()
        {
            if (!Session.IsAdmin) return "";
            try
            {
                JObject? res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "Agent");
                if (res == null || !(res["ok"]?.Value<bool>() ?? false)) return "";
                _agentKey = res["key"].ToStr().Trim();
                if (_agentKey.Length == 0) return "";
                JArray keys = new JArray();
                foreach (JToken k in (res["keys"] as JArray) ?? new JArray())
                {
                    string one = k.ToStr().Trim();
                    if (one.Length > 0) keys.Add(one);
                }
                if (keys.Count == 0) keys.Add(_agentKey);
                return new JObject { ["key"] = _agentKey, ["name"] = res["name"].ToStr(), ["keys"] = keys }.ToString(Formatting.None);
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static string Cut(string text, int max)
        {
            return text.Length > max ? text.Substring(0, max) : text;
        }

        private void FillTitle(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || GetFieldValue<string>("VIEW_TITLE").ToStr().Trim().Length > 0) return;
            SetFieldValue("VIEW_TITLE", name.Length > 100 ? name.Substring(0, 100) : name);
        }
        #endregion

        #region "Helpers"
        private async Task MountAsync(string planJson)
        {
            FieldLiteral? lit = Literal();
            if (lit == null)
            {
                Session.ToastMessage("This screen is missing its LIT_MAP field - add it in the Form Builder.", ToastMessageType.error);
                return;
            }
            _jsRef ??= DotNetObjectReference.Create(this);
            _version++;
            _mountedPlan = planJson ?? "";
            // published or not, as the table has it (7-Dec-2026): MecWise may show its own stored copy of the record first, from before
            // a Publish. A live design's header strip offers "Open in Adhoc Query".
            if (RecordKey() != "NEW") await AskLiveStateAsync(); else { _liveQueryId = ""; _liveMenu = ""; }
            // The server only answers an administrator's session, and MecWise makes a session an administrator's only when it
            // was signed in through the admin sign-in. Any other sign-in sees the screen but every answer is refused: say so.
            string notice = Session.IsAdmin ? "" : NOT_ADMIN;
            // the header strip (title, what the view gives, status, database view name) is drawn by the script from these
            string meta = MetaJson();
            _mapStatus = GetFieldValue<string>("VIEW_STS").ToStr().Trim();
            _mapViewName = GetFieldValue<string>("VIEW_NAME").ToStr().Trim();
            // newDesign: a NEW design with nothing on the map yet, on the mount right after it loaded. AI Pal then starts a fresh
            // chat beside it (the script presses AI Pal's New once, unless its last chat is still empty), so an older chat's
            // draft never sits beside an empty map.
            string agent = _agentJson ?? "";
            if (agent.Length > 0)
            {
                JObject a = JObject.Parse(agent);
                a["newDesign"] = _newDesign;
                agent = a.ToString(Formatting.None);
            }
            _newDesign = false;
            await Session.ExecJSAsync(JS_MOUNT, lit.ElementID, _version, planJson ?? "", _jsRef, notice, meta, agent);
        }

        private FieldLiteral? Literal()
        {
            return (Fields.Search(LIT_ID) as FieldLiteral) ?? (Fields.Search(LIT_ID + " ") as FieldLiteral);
        }

        private string RecordKey()
        {
            string run = GetFieldValue<string>("RUN_NO").ToStr().Trim();
            return string.IsNullOrEmpty(run) ? "NEW" : string.Join("|", GetFieldValue<string>("COMP_CODE").ToStr().Trim(),
                GetFieldValue<string>("DOC_TYPE").ToStr().Trim(), GetFieldValue<string>("DEPT_CODE").ToStr().Trim(), run);
        }
        #endregion
    }
}

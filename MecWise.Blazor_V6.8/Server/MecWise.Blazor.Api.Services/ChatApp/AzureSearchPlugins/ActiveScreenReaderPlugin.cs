using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Common;
using Microsoft.SemanticKernel;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    // Agent-path "active screen reader": lets an agent see the record the user currently has open,
    // so prompts like "who is the best candidate for THIS requisition?" resolve against the screen.
    //
    // Deliberately a separate class from ActiveScrnPlugin (the chatbot path's version) rather than a
    // second method on it: Semantic Kernel registers EVERY [KernelFunction] on a plugin object, so
    // sharing the class would expose the chatbot's guess-the-record function to agents too.
    //
    // How this differs from ActiveScrnPlugin.RetrieveActiveScrnData:
    //   * That one is given only a screen id and INFERS the record — it reads the newest
    //     SV_SC_SESSION_LOG row for the user/session/screen and string-chops a SQL predicate out of
    //     the log message. It goes stale (cache-served navigation writes no log row) and every
    //     failure is swallowed into an empty result, so the model answers with nothing behind it.
    //   * This one is TOLD the record. The chat page lifts KEYS/PARAM straight off the EpfScreen URL
    //     and sends them each turn, so there is nothing to infer and nothing to go stale.
    //
    // The screen context lives on the instance, never in the function signature: the model calls
    // GetCurrentScreenRecord() with no arguments and so cannot point it at another screen or record.
    public class ActiveScreenReaderPlugin
    {
        private readonly DBHelper _db;
        private readonly string _compCode;
        private readonly string _scrnId;
        private readonly string _scrnKeys;    // comma-separated key field names, from the URL's KEYS
        private readonly string _scrnParam;   // comma-separated key values,     from the URL's PARAM

        // The BO class standing behind the screen, filled in by GetCurrentScreenRecord. Blank is an
        // ordinary state, not a failure: browse screens and metadata-only screens have no BO.
        private string _progId = string.Empty;

        // The screen's module code (MDULE_ID, e.g. RECRUIT-REQ-POS-DETL). Carried alongside the class
        // because the two are easily confused and the base view does not contain it -- asked "which
        // module owns this screen" with only the class in hand, the model answers with the class.
        private string _mduleId = string.Empty;

        // A base view can be very wide; cap what reaches the model.
        private const int MaxScreenDataChars = 8000;

        // Grids are unbounded (a requisition can carry dozens of applicants), so they get their own
        // caps. Truncation is ALWAYS reported: a silently shortened candidate list reads as "these
        // are all of them", which is the worst possible answer to "who are the best candidates?".
        private const int MaxDetailRows = 60;
        private const int MaxDetailChars = 12000;

        // Longest shared value echoed back when a column reads the same on every row. Bounds the
        // worst case: a wide grid of mostly-constant long text columns cannot re-inflate the payload.
        private const int MaxSharedValueChars = 160;

        // Set when a status-action tool is also registered for this turn. The reader stays generic and
        // status-blind — it just stops being the last word on which rows may be put forward.
        private readonly bool _statusActionsAvailable;

        public ActiveScreenReaderPlugin(string compCode, string scrnId, string scrnKeys, string scrnParam,
                                        bool statusActionsAvailable = false)
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _compCode = compCode;
            _scrnId = scrnId;
            _scrnKeys = scrnKeys;
            _scrnParam = scrnParam;
            _statusActionsAvailable = statusActionsAvailable;
        }

        [KernelFunction]
        // The description is what the model routes on, so anything this returns has to be named here
        // or it may as well not exist: before the ProgramClass clause the model answered a
        // "what program is behind this screen" question out of the document index instead, guessing
        // from an indexed .cs file's namespace.
        //
        // Say "program class", never "module": MDULE_ID is a real and different field on the same
        // screen row (RECRUIT-REQ-POS-DETL, not the .NET class), and calling PROG_ID the module
        // made the model report the class name as the answer to "which module owns this screen".
        [Description("Read the record the user currently has open on their MecWise screen, and the " +
                     "program class behind that screen. " +
                     "Takes no arguments — the screen and record are already known. " +
                     "Returns the record's field names and values as JSON under Record, plus the " +
                     "screen's own PROG_ID (the BO class behind the screen, when it has one) and " +
                     "MDULE_ID (the screen's module code). " +
                     "These two are the authoritative answer for which program or module backs the " +
                     "screen — prefer them over searching documents or source code, and over any " +
                     "similar-looking field inside Record, which describes the record rather than " +
                     "the screen. In particular Record may carry an APP_ID: that is not the PROG_ID. " +
                     "PROG_ID and MDULE_ID are different things — never answer about one with the other.")]
        public string GetCurrentScreenRecord()
        {
            Console.WriteLine($"ActiveScreenReaderPlugin -> GetCurrentScreenRecord() invoked. scrnId={_scrnId}");

            if (string.IsNullOrWhiteSpace(_scrnId))
            {
                return Unavailable("the user does not have a record screen open");
            }

            // 1) Screen definition -> which view to read, and which fields are legal record keys.
            string baseView;
            string fieldKeys;
            try
            {
                // PROG_ID is not a column of SV_EPF_SCRN -- it sits on the screen's EPF_FORM event
                // row, which is the platform's own contract and not a form-builder convention:
                // EpfScreen.razor:535 resolves a screen's BO by exactly this predicate, for
                // hand-built and low-code screens alike.
                //
                // Two things about this join are load-bearing, both verified against the live table:
                //  * the OBJ_ID/EVENT_ID tests belong in the ON, not the WHERE. In the WHERE they
                //    turn this into an inner join and every screen with no BO -- roughly a thousand
                //    of them, including every _G browse screen -- loses its BASE_VIEW and starts
                //    reporting itself as unreadable.
                //  * "s.*, e.PROG_ID", never "*": the two views share SCRN_ID, TIME_LOG and
                //    USER_LOG, and a JObject cannot hold a key twice, so one would quietly win.
                string sql = _db.SqlExpr(
                    "SELECT s.*, e.PROG_ID " +
                    "FROM %<:DBOWNER>SV_EPF_SCRN s " +
                    "LEFT JOIN %<:DBOWNER>SV_EPF_SCRN_EVENTS e " +
                    "       ON e.SCRN_ID  = s.SCRN_ID " +
                    "      AND e.OBJ_ID   = 'EPF_FORM' " +
                    "      AND e.EVENT_ID = 'EPF_FORM' " +
                    "WHERE s.SCRN_ID = %s");
                JObject scrnDef = _db.GetARow(sql, _scrnId);
                baseView = scrnDef?["BASE_VIEW"]?.ToString();
                fieldKeys = scrnDef?["FIELD_KEYS"]?.ToString();
                _progId = scrnDef?["PROG_ID"]?.ToString() ?? string.Empty;
                _mduleId = scrnDef?["MDULE_ID"]?.ToString() ?? string.Empty;
            }
            catch (Exception ex)
            {
                return Unavailable($"the definition of screen '{_scrnId}' could not be read ({ex.Message})");
            }

            if (string.IsNullOrWhiteSpace(baseView))
            {
                return Unavailable($"screen '{_scrnId}' has no base view configured");
            }

            // 2) Build the key predicate. KEYS/PARAM arrive from the browser URL, so every field name
            //    is checked against the screen's own declared FIELD_KEYS before it can reach the SQL.
            string predicate;
            List<object> values;
            string rejectReason = BuildKeyPredicate(fieldKeys, out predicate, out values);
            if (rejectReason != null)
            {
                return Unavailable(rejectReason);
            }

            // 3) Read the record.
            JArray data;
            try
            {
                string where = _db.SqlExpr(predicate, values.ToArray());
                string sql = _db.SqlExpr($"SELECT * FROM %<:DBOWNER>{baseView} WHERE {where}");
                data = _db.GetRows(sql);
            }
            catch (Exception ex)
            {
                return Unavailable($"the record could not be read from {baseView} ({ex.Message})");
            }

            if (data == null || data.Count == 0)
            {
                return Unavailable($"no saved record matches what is on screen '{_scrnId}' " +
                                   "(the user may be looking at a new record that has not been saved yet)");
            }

            // The screen shows one record; extra rows would only give the model something to confuse.
            JObject result = new JObject
            {
                ["ScrnId"] = _scrnId,
                ["Record"] = data[0]
            };

            // Named for the columns they are, not prettified. Twice now a renamed key has sent the
            // model to the wrong field: "OwningModule" made it call the class the module, and
            // "ProgramClass" left nothing matching the words the user actually types, so a question
            // about the prog id got answered from the record's APP_ID (SDA_REC_REQ_NEW) instead.
            // Users and screens both speak in column names here; translating only adds a gap to
            // guess across. Both left out when blank, so screens with nothing to say cost nothing
            // from the character budget below.
            if (!string.IsNullOrWhiteSpace(_mduleId))
            {
                result["MDULE_ID"] = _mduleId;
            }
            if (!string.IsNullOrWhiteSpace(_progId))
            {
                result["PROG_ID"] = _progId;
            }

            string json = result.ToString();
            if (json.Length > MaxScreenDataChars)
            {
                json = json.Substring(0, MaxScreenDataChars) +
                       "\n[NOTE: truncated — this record has more fields than fit in one read.]";
            }
            return json;
        }

        [KernelFunction]
        [Description("Read the rows listed in the grids/tabs of the record the user currently has open " +
                     "— for example the applicant list on a recruitment requisition. Call it with no " +
                     "argument to get every grid on the screen, or pass a grid name to get just that one. " +
                     "Returns each grid's rows as JSON.")]
        public string GetCurrentScreenDetailRows(string gridName = "")
        {
            Console.WriteLine($"ActiveScreenReaderPlugin -> GetCurrentScreenDetailRows('{gridName}') invoked. scrnId={_scrnId}");

            if (string.IsNullOrWhiteSpace(_scrnId))
            {
                return Unavailable("the user does not have a record screen open");
            }

            // 1) Screen definition -> which fields are legal record keys.
            string fieldKeys;
            try
            {
                string sql = _db.SqlExpr("SELECT * FROM %<:DBOWNER>SV_EPF_SCRN WHERE SCRN_ID = %s");
                JObject scrnDef = _db.GetARow(sql, _scrnId);
                fieldKeys = scrnDef?["FIELD_KEYS"]?.ToString();
            }
            catch (Exception ex)
            {
                return Unavailable($"the definition of screen '{_scrnId}' could not be read ({ex.Message})");
            }

            // 2) Identify the record. A grid's query carries its own parent-key filter, which the
            //    platform fills from these values. Verified 2026-08-04 by executing ParseBrwsSql:
            //    with the keys it yields "WHERE COMP_CODE=... AND RUN_NO=...", and WITHOUT them it
            //    degrades to "WHERE COMP_CODE IS NULL AND ..." -> zero rows. That fails safe rather
            //    than leaking other records, but "zero rows" would then be indistinguishable from
            //    "this requisition has no applicants". So refuse up front instead of reporting an
            //    empty list the model would relay as fact.
            List<string> rejected;
            var keys = ParseScreenKeys(fieldKeys, out rejected);
            if (keys.Count == 0)
            {
                string detail = rejected.Count > 0
                    ? $" (these are not key fields of that screen: {string.Join(", ", rejected)})"
                    : string.Empty;
                return Unavailable($"the record open on screen '{_scrnId}' could not be identified{detail}");
            }

            JObject dataSource = new JObject();
            foreach (var kv in keys) dataSource[kv.Key] = kv.Value;

            // 3) What grids does this screen have, and what feeds each? A grid names its own query
            //    (BRWS_ID) in the designer, so nothing here is specific to any module.
            List<JObject> allFields;
            try
            {
                string sql = _db.SqlExpr(
                    "SELECT FIELD_ID, BRWS_ID, CTRL_TYPE, CONTAINER_ID, CTRL_PROP_0 " +
                    "FROM %<:DBOWNER>SV_EPF_SCRN_FIELDS WHERE SCRN_ID = %s");
                allFields = (_db.GetRows(sql, _scrnId) ?? new JArray()).OfType<JObject>().ToList();
            }
            catch (Exception ex)
            {
                return Unavailable($"the layout of screen '{_scrnId}' could not be read ({ex.Message})");
            }

            var grids = allFields
                .Where(f => string.Equals(f["CTRL_TYPE"].ToStr(), "EDITGRID", StringComparison.OrdinalIgnoreCase)
                            && !f["BRWS_ID"].ToStr().IsEmpty())
                .ToList();

            if (grids.Count == 0)
            {
                return $"NO_GRIDS: screen '{_scrnId}' has no data grids — it shows a single record only. " +
                       "Use GetCurrentScreenRecord for that record's own fields.";
            }

            // The designer's FIELD_ID for a grid is a developer name ("MIGRATE_RECRUIT_ITVW_APLN");
            // the label the user actually sees is its tab caption. Offer both so the model can match
            // whatever the user says, and so its answers name the tab rather than the field id.
            var named = grids.Select(g => new
            {
                Field = g["FIELD_ID"].ToStr(),
                Brws = g["BRWS_ID"].ToStr(),
                Caption = TabCaptionFor(g, allFields)
            }).ToList();

            if (!string.IsNullOrWhiteSpace(gridName))
            {
                var wanted = named.Where(g =>
                    g.Field.Equals(gridName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(g.Caption) && g.Caption.Equals(gridName.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();

                if (wanted.Count == 0)
                {
                    return $"NO_SUCH_GRID: screen '{_scrnId}' has no grid called '{gridName}'. Available: " +
                           string.Join(", ", named.Select(g => string.IsNullOrEmpty(g.Caption) ? g.Field : $"{g.Caption} ({g.Field})")) + ".";
                }
                named = wanted;
            }

            EpfScreenService scrnService;
            try
            {
                // Same synthetic session FormActionPlugin builds: no interactive screen session exists
                // on the chat thread. No UserID — this reader is anonymous, like its own DBHelper.
                // A plugin that WRITES must carry the real user instead, so USER_LOG names a person.
                scrnService = new EpfScreenService(new SessionState { CompCode = _compCode });
            }
            catch (Exception ex)
            {
                return Unavailable($"the screen service could not be started ({ex.Message})");
            }

            JArray results = new JArray();
            foreach (var g in named)
            {
                JObject entry = new JObject
                {
                    ["Grid"] = g.Field,
                    ["Name"] = string.IsNullOrEmpty(g.Caption) ? g.Field : g.Caption
                };

                try
                {
                    JObject brwsData = scrnService.GetBrwsData(_scrnId, g.Brws, dataSource, null, (string)null, null);
                    JArray rows = brwsData?["rows"] as JArray ?? new JArray();

                    entry["RowCount"] = rows.Count;

                    JObject sameOnEveryRow;
                    rows = StripRecordLevelColumns(rows, out sameOnEveryRow);
                    if (sameOnEveryRow.Count > 0)
                    {
                        // Said once instead of repeated on every row — but SAID, with the value. "Every
                        // row has the same status" is itself an answer, and naming the column without
                        // its value left the model unable to see any status at all when a grid was
                        // uniform, which is exactly the everyone-here-is-already-done case.
                        entry["EveryRowHasTheseValues"] = sameOnEveryRow;
                    }

                    if (rows.Count > MaxDetailRows)
                    {
                        entry["Truncated"] = true;
                        entry["Note"] = $"Showing the first {MaxDetailRows} of {rows.Count} rows — this is NOT the full list, " +
                                        "say so if you summarise or count them.";
                        rows = new JArray(rows.Take(MaxDetailRows));
                    }
                    entry["Rows"] = rows;
                }
                catch (Exception ex)
                {
                    entry["Error"] = $"could not be read ({ex.Message})";
                }

                results.Add(entry);
            }

            JObject result = new JObject
            {
                ["ScrnId"] = _scrnId,
                ["Grids"] = results
            };

            // Where the rule has to live to actually work. Observed in the field: told to rank the rows
            // ("rank from screen only", "from the applicant detail"), the model reads THIS list and
            // ranks it — it never calls the action tool, because nothing about the request sounds like
            // making a change, so the action tool's pre-filtered eligible set is never consulted. A rule
            // in the system prompt lost to the phrasing twice. Stated here it arrives attached to the
            // very rows it governs, at the moment they are about to be ranked. The reader still answers
            // "what is on my screen" completely and honestly — this governs only putting rows FORWARD.
            if (_statusActionsAvailable)
            {
                result["HowToUseTheseRows"] =
                    "These are the RAW rows on the screen, unfiltered: some may be rows whose decision has already " +
                    "been made. If the user simply asks what is on the screen, answer from this list. BUT if you are " +
                    "ranking, recommending, shortlisting, comparing or otherwise putting rows FORWARD for a status — " +
                    "however the request was worded (\"who is best\", \"rank them\", \"top 3\", \"from the applicant " +
                    "detail\", \"from screen only\") — you MUST call ListScreenActions first and answer ONLY from its " +
                    "EligibleRows for that status. A row already at that status must not appear in such an answer at " +
                    "all: not ranked, not described, not named, not mentioned in passing.";
            }

            string json = result.ToString();
            if (json.Length > MaxDetailChars)
            {
                json = json.Substring(0, MaxDetailChars) +
                       "\n[NOTE: truncated — more rows exist than fit in one read. Do not present this as the complete list.]";
            }
            return json;
        }

        // Row-addressing fields, kept even when constant, so every row stays identifiable — a later
        // status update has to name the exact line it is changing.
        private static readonly string[] AlwaysKeepColumns =
            { "COMP_CODE", "DOC_TYPE", "DEPT_CODE", "RUN_NO", "SRL_NO", "LINE_NO", "APLN_NO" };

        // A grid's query usually repeats RECORD-level columns on every row — the full job
        // description, position title, requisition dates. Measured on a real requisition: of 5,463
        // characters returned for six candidates, 5,067 were the same job text copied six times,
        // which alone tripped the size cap and made the model announce a truncated list. At 40
        // candidates it would have pushed real people out of the payload.
        //
        // So collapse any column whose value is identical on every row: it describes the record, not
        // the rows. But COLLAPSE, not delete — the shared value is reported once. Reporting only the
        // column NAMES made the reader blind in one specific and important case: a grid where every
        // row shares a status is precisely the "these are all already dealt with" case, and the model
        // could not see it. It ranked six candidates who were all finished.
        private static JArray StripRecordLevelColumns(JArray rows, out JObject sharedValues)
        {
            sharedValues = new JObject();

            // With a single row every column looks constant, so there is nothing to infer.
            if (rows == null || rows.Count < 2) return rows ?? new JArray();

            var first = rows[0] as JObject;
            if (first == null) return rows;

            var dropped = new List<string>();

            foreach (var prop in first.Properties())
            {
                if (AlwaysKeepColumns.Contains(prop.Name, StringComparer.OrdinalIgnoreCase)) continue;

                string firstVal = prop.Value?.ToString() ?? "";
                bool constant = rows.OfType<JObject>().All(r => (r[prop.Name]?.ToString() ?? "") == firstVal);
                if (!constant) continue;

                dropped.Add(prop.Name);

                // Statuses, codes and dates are short and are the whole point of reporting values.
                // Job descriptions run to thousands of characters, and repeating one in full would
                // undo the saving this method exists for — so long text is capped, not omitted.
                string shown = firstVal.Trim();
                if (shown.Length == 0)
                {
                    // "Blank on every row" is meaningful too: nobody has been given a status yet.
                    shown = "(blank)";
                }
                else if (shown.Length > MaxSharedValueChars)
                {
                    shown = shown.Substring(0, MaxSharedValueChars) +
                            $"… [{firstVal.Length} chars in total — read the record for the rest]";
                }
                sharedValues[prop.Name] = shown;
            }

            if (dropped.Count == 0) return rows;

            var trimmed = new JArray();
            foreach (var row in rows.OfType<JObject>())
            {
                var copy = new JObject();
                foreach (var prop in row.Properties())
                {
                    if (!dropped.Contains(prop.Name)) copy[prop.Name] = prop.Value;
                }
                trimmed.Add(copy);
            }
            return trimmed;
        }

        // A grid sits inside a sub-container inside a tab page, so walk up the container chain until
        // we reach one a tab control lists, and use that tab's caption as the human name.
        private static string TabCaptionFor(JObject grid, List<JObject> allFields)
        {
            var tabs = allFields.Where(f => string.Equals(f["CTRL_TYPE"].ToStr(), "TABCONTROL", StringComparison.OrdinalIgnoreCase));

            var captionByContainer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tab in tabs)
            {
                string[] captions = CtrlProp(tab, "TabCaptions").Split(new[] { "||" }, StringSplitOptions.None);
                string[] containers = CtrlProp(tab, "TabContainerIDS").Split(new[] { "||" }, StringSplitOptions.None);
                for (int i = 0; i < containers.Length && i < captions.Length; i++)
                {
                    string c = containers[i].Trim();
                    if (c.Length > 0 && !captionByContainer.ContainsKey(c)) captionByContainer[c] = captions[i].Trim();
                }
            }
            if (captionByContainer.Count == 0) return "";

            var containerOf = allFields
                .GroupBy(f => f["FIELD_ID"].ToStr(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gr => gr.Key, gr => gr.First()["CONTAINER_ID"].ToStr(), StringComparer.OrdinalIgnoreCase);

            string current = grid["CONTAINER_ID"].ToStr();
            for (int hop = 0; hop < 10 && !string.IsNullOrEmpty(current); hop++)   // guard against a cyclic layout
            {
                if (captionByContainer.TryGetValue(current, out string caption)) return caption;
                if (!containerOf.TryGetValue(current, out string parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
                current = parent;
            }
            return "";
        }

        // Same shape as FormActionPlugin's reader of designer control properties.
        private static string CtrlProp(JObject field, string tag)
        {
            Match m = Regex.Match(field["CTRL_PROP_0"].ToStr(), $"<{tag}>(.*?)</{tag}>", RegexOptions.Singleline);
            return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value) : "";
        }

        // The record's key fields and values, taken from the URL's KEYS/PARAM and validated against
        // the screen's own declared FIELD_KEYS. Shared by the record read and the grid read so both
        // identify "the record the user is looking at" by exactly the same rules.
        private List<KeyValuePair<string, string>> ParseScreenKeys(string fieldKeys, out List<string> rejected)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            rejected = new List<string>();

            // Plain Split on both (no RemoveEmptyEntries): PARAM is positional against KEYS, so
            // dropping a blank value would silently shift every later key onto the wrong field.
            string[] keyNames = (_scrnKeys ?? string.Empty).Split(',');
            string[] keyValues = (_scrnParam ?? string.Empty).Split(',');

            HashSet<string> allowed = new HashSet<string>(
                (fieldKeys ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(k => k.Trim()),
                StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < keyNames.Length && i < keyValues.Length; i++)
            {
                string name = keyNames[i].Trim();
                if (name.Length == 0) continue;

                // Only the screen's own key fields may reach the WHERE clause.
                if (allowed.Count > 0 && !allowed.Contains(name))
                {
                    rejected.Add(name);
                    continue;
                }

                string val = keyValues[i].Replace("%comma%", ",");   // Screen.cs escapes commas in PARAM

                // Never let the browser pick the company — a swapped COMP_CODE would read another
                // company's record through this tool.
                if (string.Equals(name, "COMP_CODE", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(_compCode))
                {
                    val = _compCode;
                }

                pairs.Add(new KeyValuePair<string, string>(name, val));
            }

            return pairs;
        }

        // Returns null on success; otherwise the reason the record could not be identified.
        private string BuildKeyPredicate(string fieldKeys, out string predicate, out List<object> values)
        {
            predicate = string.Empty;
            values = new List<object>();

            List<string> rejected;
            foreach (var pair in ParseScreenKeys(fieldKeys, out rejected))
            {
                string name = pair.Key;
                string val = pair.Value;

                if (predicate.Length > 0) predicate += " AND ";

                // Typing mirrors EpfScreenService.GetScrnKeysForLog so this reads records the same way
                // the rest of the platform does. Caveat inherited from there: a numeric-looking value
                // in a character column (e.g. "0012") is emitted unquoted and loses its leading zeros.
                if (val.IsDate())
                {
                    predicate += name + " = %d";
                    values.Add(val.ToDate());
                }
                else if (val.IsNumeric())
                {
                    predicate += name + " = %d";
                    values.Add(val.ToDec());
                }
                else
                {
                    predicate += name + " = %s";
                    values.Add(val.ToStr());
                }
            }

            if (predicate.Length == 0)
            {
                string detail = rejected.Count > 0
                    ? $" (these are not key fields of that screen: {string.Join(", ", rejected)})"
                    : string.Empty;
                return $"the record open on screen '{_scrnId}' could not be identified{detail}";
            }

            return null;
        }

        // The screen's BO program id, once GetCurrentScreenRecord has run. Note this is the CLIENT
        // class name -- the type EpfScreen.razor loads into the browser -- so it is an address to
        // read, not one the server can call. Its server twin is the same string with ".Client."
        // swapped for ".Server.", which is the (assembly, class) pair ExecFunction takes; that holds
        // for the Blazor screens but not for the older ones, whose names carry no .Client. segment.
        public string ScreenProgId
        {
            get { return _progId; }
        }

        // The chatbot's version of this read swallows every failure into an empty array, which lets
        // the model answer confidently with nothing behind it. Say what went wrong instead, and tell
        // the model what to do about it.
        private static string Unavailable(string reason)
        {
            return "SCREEN_DATA_UNAVAILABLE: " + reason + ". Tell the user you cannot see their screen " +
                   "record right now and ask them to type the details they want you to work with. " +
                   "Do NOT guess, and do NOT answer as though you had read the record.";
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Common;
using MecWise.Blazor.Entities;
using Microsoft.SemanticKernel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    // What the chat pipeline needs from ANY action-capable plugin, regardless of what the action
    // is: the staged-work marker channel (so a proposal survives to the next turn's confirm) and
    // the instruction block. FormActionPlugin (create records) and ScreenActionPlugin (act on the
    // open record) both implement it; the pipeline stamps markers through this interface only.
    public interface IActionStagePlugin
    {
        string PendingAnswersJson { get; }
        bool StageCleared { get; }
        string SavedFormUrl { get; }
        string NavigateUrl { get; }

        // The screen whose open record this turn WROTE to, or null if nothing was written. The
        // screen sitting behind the chat overlay fetched its record when it opened, so after a
        // successful write the user is looking at stale values and cannot tell whether anything
        // happened — the reason this had to be reported as a "refresh yourself" signal rather than
        // left to the user remembering to reload.
        string RecordChangedScrnId { get; }

        string BuildInstruction();
    }

    // Acts on the record the user currently has OPEN — as opposed to FormActionPlugin, which
    // creates new records from collected answers. Two kinds of action, both behind the same
    // propose → show the user → explicit yes → ConfirmAction gate:
    //
    //  * the screen's own declared multi-pick actions (e.g. R5's interview statuses — the screen
    //    names an action set, each choice has its own stored procedure with the value hardcoded,
    //    so the agent structurally cannot write a status the screen does not offer);
    //  * schedule (field) updates — writing the interview timing a calendar suggestion computed,
    //    via a full-row read-modify-write through the platform's own update path (the UP_* procs'
    //    U branch NULLs every column not supplied, proven 2026-08-05).
    //
    // Its whole world is the record on screen: keys come from the URL (COMP_CODE forced to the
    // session's), every named row must belong to that record, and rights are checked as
    // Select+Update on the screen's module — the same check the real screens enforce.
    public class ScreenActionPlugin : IActionStagePlugin
    {
        // Same diagnostics switch as the form plugin: entries can carry personal data, so OFF by
        // default. MECWISE_ACTION_LOG=1 + app-pool restart, or the LOGGING_ON.txt flag file.
        private static readonly bool ActionLogEnabled =
            Environment.GetEnvironmentVariable("MECWISE_ACTION_LOG") == "1" ||
            string.Equals(Environment.GetEnvironmentVariable("MECWISE_ACTION_LOG"), "true", StringComparison.OrdinalIgnoreCase) ||
            PluginLogs.FlagFileOn;

        private static void Log(string message)
        {
            if (ActionLogEnabled) PluginLogs.Write(message);
        }

        private readonly DBHelper _db;
        private readonly string _compCode;
        private readonly string _userId;
        private readonly string _stagedAnswersJson;
        private readonly string _activeScrnId;
        private readonly string _activeScrnKeys;
        private readonly string _activeScrnParam;

        private EpfScreenService _scrnService;
        private bool _stageConsumedThisTurn;          // one apply attempt per turn, model retries refused
        private readonly HashSet<string> _updatePreflightOk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The staged-work marker channel (see IActionStagePlugin). Carried forward by default so a
        // proposal survives turns where the model calls no tool; a completed apply tombstones it.
        public string PendingAnswersJson { get; private set; }
        public bool StageCleared { get; private set; }

        // Deep links are a create-record concept; this plugin never produces them.
        public string SavedFormUrl => null;
        public string NavigateUrl => null;

        // Set once a write has been ATTEMPTED against the open record this turn — not only when it
        // succeeded. A failed write is exactly when the user most needs to see the record's real
        // state rather than the stale copy on screen, and re-reading can only ever show the truth.
        public string RecordChangedScrnId { get; private set; }

        // Per-screen field bindings from the agent's Screen Action settings (the "notes" config).
        // Null/absent = this agent was never configured — every consumer refuses rather than guesses.
        private readonly List<ScreenFieldBinding> _bindings;

        // The agent's calendar settings (nouns, timezone) — the schedule flow words its summaries
        // and invites with these, so a training agent talks about training sessions, not interviews.
        // Null settings = the defaults ("booking"/"attendees"), which is also all a non-calendar
        // agent ever needs here.
        private readonly CalendarPolicy _calPolicy;

        public ScreenActionPlugin(string compCode, string userId, string stagedAnswersJson,
                                  string activeScrnId, string activeScrnKeys, string activeScrnParam,
                                  List<ScreenFieldBinding> fieldBindings = null,
                                  string calendarPolicyJson = null)
        {
            _calPolicy = CalendarPolicy.Parse(calendarPolicyJson);
            // LogonUser = the real user, so ExecProcedure stamps USER_LOG with a person — these
            // procedures record who made the decision.
            _db = new DBHelper(userId, compCode, 0, ApiSetting.ConnectionString, false);
            _compCode = compCode ?? string.Empty;
            _userId = userId ?? string.Empty;
            _stagedAnswersJson = stagedAnswersJson;
            _activeScrnId = activeScrnId ?? string.Empty;
            _activeScrnKeys = activeScrnKeys ?? string.Empty;
            _activeScrnParam = activeScrnParam ?? string.Empty;
            _bindings = fieldBindings;

            PendingAnswersJson = stagedAnswersJson;
            Log($"[ScreenAction] active screen '{_activeScrnId}' param='{_activeScrnParam}' " +
                $"bindings={(_bindings == null ? "none" : string.Join("|", _bindings.Select(b => b.Describe())))}.");
        }

        // ---------------------------------------------------------------- field bindings
        // Which column plays which role on the OPEN screen. The names used to be compiled in
        // (ITVW_STS, START_DATE, ...), which chained the whole plugin to recruitment; now they come
        // from the agent's Screen Action settings — the admin picks the screen's fields and notes
        // what each one is for ("status", "start date", ...). A missing or ambiguous note means the
        // feature REFUSES with instructions, never guesses a column: a guessed column writes into
        // the wrong field and reports success, which is the one outcome this plugin must never produce.

        private ScreenFieldBinding Binding()
            => _bindings?.FirstOrDefault(b => string.Equals(b.ScrnId, _activeScrnId, StringComparison.OrdinalIgnoreCase));

        // Field names are interpolated into SQL column lists, so only plain identifiers are usable —
        // anything else is treated as not configured (and was already flagged at parse time).
        private static bool SafeName(string s)
            => !string.IsNullOrEmpty(s) && Regex.IsMatch(s, @"^[A-Za-z0-9_]{1,128}$");

        private string RequireStatusField(out ScreenFieldBinding binding)
        {
            binding = Binding();
            if (binding != null && SafeName(binding.StatusField)) return null;
            string extra = binding != null && !binding.Problem.IsEmpty() ? " Config problem: " + binding.Problem : "";
            return Error($"Status actions are not set up for screen '{_activeScrnId}': the agent's Screen Action " +
                         "settings must list this screen and note one of its fields as the status (note \"status\" " +
                         "against the status column)." + extra +
                         " Tell the user a status cannot be listed or changed from chat here until that is configured; do not guess.");
        }

        private string RequireScheduleFields(out ScreenFieldBinding binding)
        {
            binding = Binding();
            if (binding != null && SafeName(binding.StartDateField) && SafeName(binding.StartTimeField) &&
                SafeName(binding.SlotDateField) && SafeName(binding.SlotTimeField)) return null;
            string extra = binding != null && !binding.Problem.IsEmpty() ? " Config problem: " + binding.Problem : "";
            return Error($"Schedule updates are not set up for screen '{_activeScrnId}': the agent's Screen Action " +
                         "settings must list this screen and note fields as \"start date\", \"start time\", " +
                         "\"applicant date\" and \"applicant time\"." + extra +
                         " Tell the user the schedule cannot be written from chat here until that is configured; do not guess.");
        }

        // The human name for a row in summaries. Optional by design: with no field noted as the
        // name, rows are identified by LINE_NO and the model correlates names from the screen rows
        // it already reads — a missing label must never block or misdirect a write.
        private static string Cap(string s)
            => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

        // The active screen's own declared keys, and whether the open record supplies them all.
        // The record filter is the SCREEN's business, never a compiled-in shape — the old
        // {COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, SRL_NO} check covered under a tenth of this
        // database's screens. Returns null when identified, else a ready-made refusal.
        private string RequireRecordKeys(Dictionary<string, string> keys, out string fieldKeysCsv)
        {
            fieldKeysCsv = "";
            try
            {
                fieldKeysCsv = (_db.GetARow(_db.SqlExpr(
                    "SELECT FIELD_KEYS FROM %<:DBOWNER>SV_EPF_SCRN WHERE SCRN_ID = %s",
                    _activeScrnId))?["FIELD_KEYS"]).ToStr();
            }
            catch (Exception ex)
            {
                return Error($"Screen '{_activeScrnId}' could not be inspected ({ex.Message}).");
            }
            var declared = fieldKeysCsv.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (declared.Count == 0)
            {
                // An empty declaration must refuse, never widen — same rule as BuildKeyFilter.
                return Error($"Screen '{_activeScrnId}' does not declare which columns identify one record, " +
                             "so nothing can be safely written here.");
            }
            if (declared.Any(k => !keys.ContainsKey(k) || keys[k].IsEmpty()))
            {
                return Error("The record open on screen could not be identified from its keys. Nothing has been staged or changed.");
            }
            return null;
        }

        private static string RowName(ScreenFieldBinding binding, JObject row)
        {
            string d = binding?.DisplayNameField;
            if (SafeName(d))
            {
                string v = row[d].ToStr().Trim();
                if (v.Length > 0) return v;
            }
            return "Row " + row["LINE_NO"].ToStr().Trim();
        }

        // Describes the change waiting for a yes, for the system prompt. Null when nothing is staged.
        // Deliberately says what will happen in the user's own terms, so the model can also answer
        // "what were we about to do?" correctly after a digression.
        private string DescribeStagedChange()
        {
            if (string.IsNullOrWhiteSpace(_stagedAnswersJson)) return null;

            JObject root;
            try { root = JObject.Parse(_stagedAnswersJson); }
            catch { return null; }

            string what = null;

            var act = root["_screenAction"] as JObject;
            if (act != null)
            {
                var rows = act["Rows"] as JArray ?? new JArray();
                var named = rows.OfType<JObject>()
                    .Select(r => $"{r["Name"].ToStr()} (LINE_NO {r["LINE_NO"].ToStr()})")
                    .ToList();
                what = $"set the status '{act["Status"].ToStr()}' on {named.Count} row(s)" +
                       (named.Count > 0 ? ": " + string.Join(", ", named) : "");
            }
            else
            {
                var upd = root["_screenUpdate"] as JObject;
                if (upd != null)
                {
                    int slots = (upd["Slots"] as JArray)?.Count ?? 0;
                    what = $"write the schedule starting {upd["StartDate"].ToStr()} " +
                           $"{upd["StartTime"].ToStr()} onto this record ({slots} slot(s))";
                }
                else if (root["_fieldUpdate"] is JObject fu)
                {
                    var ch = fu["Changes"] as JObject ?? new JObject();
                    what = $"update {ch.Count} field(s) on this record: " +
                           string.Join(", ", ch.Properties().Select(p => $"{p.Name} → '{p.Value.ToStr()}'"));
                }
            }

            if (what == null) return null;

            return "⚠️ A CHANGE IS ALREADY STAGED AND HAS NOT BEEN APPLIED: " + what + ". NOTHING HAS BEEN " +
                   "WRITTEN YET. If the user's latest message agrees to it (\"yes\", \"proceed\", \"confirm\", " +
                   "\"go ahead\", \"do it\"), you MUST call ConfirmAction NOW — that call is the ONLY thing that " +
                   "writes to the record, and no amount of agreement applies the change by itself. " +
                   "NEVER tell the user a change is done, applied, saved or updated unless ConfirmAction has " +
                   "returned a success result to you in THIS turn; if you have not called it, the record is " +
                   "unchanged and you must not say otherwise. If the user declines or asks for something " +
                   "different, say plainly that nothing was changed, and stage the new request instead.\n";
        }

        private static string Error(string message)
        {
            // Every refusal is logged: a guard that declines silently is undiagnosable from the
            // log (learned from a confirm that "vanished" — it was the cross-record guard working).
            Log("[ScreenAction] refused: " + message);
            return new JObject { ["Status"] = "ERROR", ["Message"] = message }.ToString();
        }

        public string BuildInstruction()
        {
            var sa = new StringBuilder();
            sa.Append("You can perform actions on the record the user currently has open (ScreenActionPlugin). ");
            sa.Append("You do NOT collect answers or create records in this mode.\n");

            // A staged change is server-side state the model MUST act on, so it belongs in the prompt
            // that is rebuilt every turn. It used to live only in the SetScreenStatus tool result —
            // and tool results do not survive turn boundaries, only chat text does. So on the very
            // turn the user says "yes", the only surviving cue was a step buried in this static
            // script. Observed failure 2026-08-14 16:51: the model answered "Done — Tan Sarah has
            // been moved to Shortlisted by Div" having never called ConfirmAction; the log shows no
            // confirm entry and the row was untouched in the database. A claimed write that did not
            // happen is the worst outcome this plugin can produce, so the pending stage is stated
            // first, and claiming success without a confirm result is banned outright.
            string staged = DescribeStagedChange();
            if (staged != null) sa.Append(staged);
            sa.Append("STANDING RULE, applying to EVERY answer and not only when a change is being made: whenever you ");
            sa.Append("rank, recommend, shortlist, compare or otherwise put rows of the open record FORWARD for a status, ");
            sa.Append("call ListScreenActions first and build your answer from that status's EligibleRows, then apply ");
            sa.Append("step 3b to its PreviouslyDecidedHere rows. Rows already AT the ");
            sa.Append("status are out of scope entirely — never ranked, described, named or mentioned in passing. This ");
            sa.Append("holds however the request is worded (\"who is best\", \"rank them\", \"top 3\", \"from the ");
            sa.Append("applicant detail\", \"from screen only\") and even when the user has not yet asked for anything ");
            sa.Append("to be changed. Reading the rows from the screen does NOT exempt you: the screen's raw list is ");
            sa.Append("unfiltered and includes rows already decided.\n");
            sa.Append("There are TWO INDEPENDENT flows — never mix their steps:\n");
            sa.Append("FLOW 1 — STATUS CHANGES (screens with declared statuses, e.g. shortlisting):\n");
            sa.Append("1. Call ListScreenActions FIRST. It gives each status this screen allows and, for each, which ");
            sa.Append("rows are still eligible, which already hold it, and which this screen already ruled on ");
            sa.Append("differently. Never offer or attempt a value it does not list.\n");
            sa.Append("2. Call GetCurrentScreenDetailRows for the detail of those rows, and use the LINE_NO values to ");
            sa.Append("identify them. A column listed under 'EveryRowHasTheseValues' is REAL DATA that applies to every ");
            sa.Append("row — it is reported once instead of repeated, so read it as if every row carried that value.\n");
            sa.Append("3. ROWS ALREADY AT THE STATUS DO NOT EXIST for this question. When the user asks which rows should ");
            sa.Append("get a status, a row already holding it is finished: do not rank it, do not describe it, do not name ");
            sa.Append("it, do not mention it at all — not even as 'already done'. The user asked who can still be moved; a ");
            sa.Append("finished row is simply not an answer to that. Build your ranking from EligibleRows, then do 3b. ");
            sa.Append("If EligibleRows is empty AND 3b leaves nothing, say plainly that every row already holds that ");
            sa.Append("status and call nothing further.\n");
            sa.Append("3b. YOU MUST DEAL WITH 'PreviouslyDecidedHere' — NEVER SKIP THE GROUP. These rows were given a ");
            sa.Append("DIFFERENT decision on this same screen, and each one needs a verdict from you, judged on what its ");
            sa.Append("CurrentStatus actually says. A status that reads as a FINAL decision — a rejection, an exclusion, ");
            sa.Append("a bar — means the matter is closed: drop that row silently, exactly like a row already at the ");
            sa.Append("target status. A status that reads as a PROVISIONAL hold — kept in view, deferred, pending, ");
            sa.Append("awaiting something — is NOT a refusal, so you MUST include that row in your recommendation ");
            sa.Append("alongside the eligible ones, with its current status named beside it as a warning (e.g. \"— note: ");
            sa.Append("currently <status>, set aside earlier\") so the user can decide. Including a held row IS the ");
            sa.Append("required behaviour, not an option, and the rule in step 3 does not override this. Judge from the ");
            sa.Append("words of the status itself; nothing in the data records which kind it is. All of this governs only ");
            sa.Append("what YOU volunteer: a row the USER names is staged exactly as asked, whatever status it holds.\n");
            sa.Append("4. A row's CURRENT STATUS IS NEVER EVIDENCE OF MERIT. That a row was already advanced tells you ");
            sa.Append("nothing about how well it meets the user's criteria; ranking it higher for that reason is circular. ");
            sa.Append("Judge only on the criteria the user gave and the row's own data.\n");
            sa.Append("5. RECOMMEND AS MANY ROWS AS QUALIFY, not one. Several rows can be moved in a single change, and ");
            sa.Append("that is the normal case. Give a ranked shortlist of the eligible rows with a reason for each, then ");
            sa.Append("let the user choose any number of them — say so explicitly. If they said how many they want, honour ");
            sa.Append("that number; if they did not and it matters, ask how many rather than assuming one.\n");
            sa.Append("6. Call SetScreenStatus with the status and every chosen LINE_NO (comma-separated — pass them all in ");
            sa.Append("ONE call, never one call per row). This writes NOTHING; it returns a summary.\n");
            sa.Append("7. Show the user that summary in full: every name, its current status and the new one. Ask them to confirm.\n");
            sa.Append("8. ONLY after the user clearly agrees, call ConfirmAction (no arguments). It applies exactly what was shown.\n");
            sa.Append("FLOW 2 — SCHEDULE POPULATE (after the calendar tool suggested windows): ");
            sa.Append("when the user picks a window, call ProposeScheduleUpdate with that window's START (e.g. '2026-08-12 09:00') — ");
            sa.Append("the server has the full details stored, you only name which window. Do NOT call ListScreenActions first; ");
            sa.Append("it does not apply to schedules. If the tool says the stored suggestions expired, SILENTLY call ");
            sa.Append("SuggestMeetingTimes again with the same dates and interval, then retry — never ask the user to re-request. ");
            sa.Append("Show the returned summary (the schedule start, interval, and every row's old and new slot) and ask for ");
            sa.Append("confirmation; only after an explicit yes call ConfirmAction.\n");
            sa.Append("FLOW 3 — FIELD UPDATES (the user names a field and gives its new value, e.g. \"set the venue to Blk 5\"): ");
            sa.Append("call ProposeFieldUpdate with a JSON object of FIELD_ID to new value — ONLY fields the user named ");
            sa.Append("(or unmistakably meant) and values they gave; never invent either. When the user says a label rather ");
            sa.Append("than a FIELD_ID, find the FIELD_ID from the screen you can already read. It returns an old→new summary: ");
            sa.Append("show it in full and ask for confirmation; after an explicit yes call ConfirmAction. Only fields ticked ");
            sa.Append("in the agent's settings can be edited this way; if it refuses, relay exactly what it says. ");
            sa.Append("NEVER use it for statuses or schedules — those belong to FLOW 1 and FLOW 2.\n");
            sa.Append("Never call ConfirmAction without having shown the summary and received an explicit yes. ");
            sa.Append("Only ever act on rows the user asked about or you recommended and they approved — leave every other row alone. ");
            sa.Append("After it completes, report exactly which rows changed, by name, and remind the user to submit on the screen themselves.");
            return sa.ToString();
        }

        // ===================== the screen's own multi-pick actions =====================
        // The screen declares what it can do: a designer BUTTON of type epfMultiPick names an
        // action set (MP_ID), and SV_EPF_MP lists that set's choices with the stored procedure
        // behind each. Nothing module-specific is compiled in — point this at another screen and it
        // offers that screen's actions instead. The status value is hardcoded INSIDE each
        // procedure, so choosing the label chooses the procedure chooses the value.

        private class ScreenActionDef
        {
            public string Label;       // SV_EPF_MP.REMK_0, e.g. "Shortlisted by Div"
            public string Proc;        // SV_EPF_MP.UPD_PROCE
            public string TargetTbl;   // SV_EPF_MP.TRGT_TBL — the rows the procedure updates
            public string SqlStat;     // SV_EPF_MP.SQL_STAT — parent-key filter, e.g. %<COMP_CODE,DOC_TYPE,DEPT_CODE,RUN_NO:v>%s
            public string PkltRtnFlds; // SV_EPF_MP.PKLT_RTN_FLDS — per-row value columns, e.g. SRL_NO,LINE_NO,ITVW_STS
        }

        // BYTE-IDENTICAL to EPF_SCRN_Repository.ExecMultiPickSelection's own parsing (no Trim, no
        // clever template handling): the executor looks dataSource/record values up by these exact
        // split tokens, ordinally and case-sensitively — a name normalised here but not there would
        // silently bind DBNull and the update would match nothing, with no error.
        private static List<string> StatNames(string sqlStat)
            => sqlStat.ToStr().Replace("%<", "").Replace(":v>%s", "").Split(',').ToList();

        private static List<string> RowFieldNames(string pkltRtnFlds)
            => pkltRtnFlds.ToStr().Split(',').ToList();

        // Fail-closed signature check — the price of the executor's POSITIONAL binding. It skips
        // the first three parameter rows (@RETURN_VALUE pseudo-row, @RET_VAL, @CMD — order observed
        // live against sp_procedure_params_100_managed, 2026-08-20) and then binds SQL_STAT names,
        // then PKLT names, to the remaining parameters BY POSITION, with USER_LOG/TIME_LOG matched
        // by name wherever they sit. A procedure whose parameters are ordered differently from its
        // EPF_MP declaration would therefore take values into the WRONG parameters with no error —
        // the one failure mode this plugin must never allow. So: anything that does not line up
        // exactly is refused before a single row is written. This also catches actions configured
        // against procedures that do not exist in the database (REC_DDC's three, found 2026-08-19).
        private string ProcSignatureMismatch(ScreenActionDef action)
        {
            List<string> names;
            try
            {
                names = _db.GetParamInfos(action.Proc).Keys.ToList();
            }
            catch (Exception ex)
            {
                return Error($"The procedure '{action.Proc}' behind this action could not be inspected ({ex.Message}). Nothing has been changed.");
            }

            if (names.Count == 0)
            {
                return Error($"The procedure '{action.Proc}' behind this action does not exist in this database, so the " +
                             "action cannot be performed. Nothing has been changed — tell the user this action is not usable here.");
            }

            var stat = StatNames(action.SqlStat);
            var pklt = RowFieldNames(action.PkltRtnFlds);
            int business = stat.Count + pklt.Count;

            string problem = null;
            int cmdIndex = names.FindIndex(n => string.Equals(n, "CMD", StringComparison.OrdinalIgnoreCase));
            if (cmdIndex != 2)
            {
                problem = $"its CMD parameter sits at position {cmdIndex} instead of 2";
            }
            else if (names.Count < 3 + business)
            {
                problem = $"it takes {names.Count - 3} value parameter(s) but this action's configuration supplies {business}";
            }
            else
            {
                for (int i = 3; i < 3 + business && problem == null; i++)
                {
                    if (names[i].Equals("USER_LOG", StringComparison.OrdinalIgnoreCase) ||
                        names[i].Equals("TIME_LOG", StringComparison.OrdinalIgnoreCase))
                    {
                        problem = $"'{names[i]}' sits among the value parameters and would shift every value after it";
                    }
                }
                for (int i = 3 + business; i < names.Count && problem == null; i++)
                {
                    if (!names[i].Equals("USER_LOG", StringComparison.OrdinalIgnoreCase) &&
                        !names[i].Equals("TIME_LOG", StringComparison.OrdinalIgnoreCase))
                    {
                        problem = $"it takes an extra parameter '{names[i]}' this action's configuration does not supply";
                    }
                }
            }

            if (problem != null)
            {
                return Error($"The procedure '{action.Proc}' does not line up with this action's configuration ({problem}), " +
                             "so values could land in the wrong parameters. NOTHING has been changed — this action cannot " +
                             "be run safely until its setup row is fixed.");
            }

            // The one line that settles the alignment question in the field, whenever logging is on.
            Log($"[ScreenAction] {action.Proc} params=[{string.Join(",", names)}] " +
                $"stat=[{string.Join(",", stat)}] pklt=[{string.Join(",", pklt)}]");
            return null;
        }

        [KernelFunction]
        [Description("List the STATUS values that can be set on rows of the record the user has open " +
                     "(for example candidate statuses on a shortlisting screen), and for each status, " +
                     "exactly which rows are ELIGIBLE for it. Takes no arguments. " +
                     "Call this before proposing a STATUS change only. It has NOTHING to do with " +
                     "schedules — to apply a picked schedule window, call ProposeScheduleUpdate directly.")]
        public string ListScreenActions()
        {
            string problem = LoadScreenActions(out List<ScreenActionDef> actions);
            if (problem != null) return problem;

            // Which column IS the status here comes from the agent's Screen Action settings — the
            // one piece of module knowledge this flow needs (see ScreenFieldConfig).
            string bindProblem = RequireStatusField(out ScreenFieldBinding fb);
            if (bindProblem != null) return bindProblem;

            // Eligibility is DATA, not an instruction the model has to remember to follow. Asking it in
            // prose to "leave out rows that already hold the status" failed in the field: it ranked a
            // finished candidate first and even cited the existing status as evidence of merit. Handing
            // over a pre-filtered pool removes the judgement call — a row it never receives here is a
            // row it cannot put forward. Generic: "not already at this status" needs no module knowledge.
            // THE SCREEN'S OWN LABELS ARE THE TEST for "has this screen already ruled on this row?".
            // A row can only be carrying one of these values because somebody pressed one of these
            // buttons here; any OTHER value must have arrived from an earlier step in the workflow
            // (on the shortlisting screen, "Shortlisted by HR" — a status this screen cannot even
            // set). That comparison needs no module knowledge and no configuration: every screen
            // brings its own list. It is what lets the three groups below be computed rather than
            // guessed, leaving exactly one judgement — final vs provisional — to the model.
            var screenOwnLabels = new HashSet<string>(
                actions.Select(a => a.Label.ToStr().Trim()).Where(l => l.Length > 0),
                StringComparer.OrdinalIgnoreCase);

            var listed = new JArray();
            foreach (var action in actions)
            {
                var entry = new JObject { ["Status"] = action.Label };

                // Degrades quietly: if the rows cannot be read (no keys, missing table) the status is
                // still listed, just without eligibility — never fail the whole listing over it.
                if (LoadActionRows(action, out JArray rows) == null)
                {
                    var eligible = new JArray();
                    var previouslyDecided = new JArray();
                    int alreadyThere = 0;

                    foreach (JObject row in rows.OfType<JObject>())
                    {
                        string current = row[fb.StatusField].ToStr().Trim();

                        if (string.Equals(current, action.Label, StringComparison.OrdinalIgnoreCase))
                        {
                            alreadyThere++;      // finished: this IS the change being considered
                            continue;
                        }

                        var listing = new JObject
                        {
                            ["LINE_NO"] = row["LINE_NO"].ToStr(),
                            ["Name"] = RowName(fb, row),
                            ["CurrentStatus"] = row[fb.StatusField].ToStr()
                        };

                        // Ruled on here already, just differently — a rejection, a hold, a
                        // blacklisting. Whether that ruling can be revisited depends on what it
                        // MEANS, and nothing in the configuration records that (checked: EPF_MP has
                        // no severity, order or terminal-state column), so it is handed over
                        // separately rather than mixed into the recommendable pool.
                        if (screenOwnLabels.Contains(current)) previouslyDecided.Add(listing);
                        else eligible.Add(listing);
                    }

                    entry["EligibleRows"] = eligible;
                    entry["AlreadyAtThisStatus"] = alreadyThere;
                    if (previouslyDecided.Count > 0) entry["PreviouslyDecidedHere"] = previouslyDecided;
                }

                listed.Add(entry);
            }

            Log($"[ScreenAction] ListScreenActions on '{_activeScrnId}': {actions.Count} action(s), " +
                string.Join("; ", listed.OfType<JObject>().Select(e =>
                    $"{e["Status"].ToStr()} eligible={(e["EligibleRows"] as JArray)?.Count.ToString() ?? "?"}" +
                    $" done={e["AlreadyAtThisStatus"].ToStr()}" +
                    $" decided={(e["PreviouslyDecidedHere"] as JArray)?.Count ?? 0}")) + ".");

            return new JObject
            {
                ["ScrnId"] = _activeScrnId,
                ["Actions"] = listed,
                ["Instruction"] = "These are the only values that can be set here; never offer or attempt any other. " +
                                  "'EligibleRows' is the set of rows this screen has not yet ruled on — start your " +
                                  "recommendation from those. Rows counted in 'AlreadyAtThisStatus' already hold it and " +
                                  "are finished: do not rank them, do not discuss them, do not name them. " +
                                  "'PreviouslyDecidedHere' rows were already given a DIFFERENT decision on this same " +
                                  "screen, and you MUST give each of them a verdict — never skip the group. Judge each " +
                                  "by what its CurrentStatus actually says: if it reads as a FINAL decision (a " +
                                  "rejection, an exclusion, a bar), drop that row silently — do not rank, describe or " +
                                  "name it. If it reads as a PROVISIONAL hold (kept in view, deferred, pending, " +
                                  "awaiting something), that is not a refusal: INCLUDE that row in your recommendation " +
                                  "with its current status named beside it as a warning, so the user sees it was set " +
                                  "aside earlier and can decide. Including a held row is required, not optional. " +
                                  "Judge only from the words of the status itself; nothing here records which is which. " +
                                  "If EligibleRows is empty and no held row qualifies, tell the user every row already " +
                                  "holds that status and there is nothing to change. NONE of this restricts the USER: " +
                                  "if they name a row themselves, stage exactly what they asked for whatever its status."
            }.ToString();
        }

        [KernelFunction]
        [Description("Propose setting one of this screen's statuses on specific rows. WRITES NOTHING — it " +
                     "checks the request and returns a summary you MUST show the user for approval. " +
                     "'status' must be one of the values from ListScreenActions. 'lineNumbers' is a " +
                     "comma-separated list of LINE_NO values taken from GetCurrentScreenDetailRows. " +
                     "After the user explicitly agrees, call ConfirmAction.")]
        public string SetScreenStatus(string status, string lineNumbers)
        {
            string problem = LoadScreenActions(out List<ScreenActionDef> actions);
            if (problem != null) return problem;

            string bindProblem = RequireStatusField(out ScreenFieldBinding fb);
            if (bindProblem != null) return bindProblem;

            ScreenActionDef action = actions.FirstOrDefault(a => string.Equals(a.Label, (status ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
            if (action == null)
            {
                return Error($"'{status}' is not something this screen can set. It offers: " +
                             string.Join(", ", actions.Select(a => a.Label)) + ". Tell the user which are available; do not try any other value.");
            }

            var wanted = (lineNumbers ?? "")
                .Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToList();
            if (wanted.Count == 0)
            {
                return Error("No rows were named. Give the LINE_NO values of the rows to change, from GetCurrentScreenDetailRows.");
            }

            problem = LoadActionRows(action, out JArray current);
            if (problem != null) return problem;

            // Every named row must belong to the record on screen. This is what stops a mistaken or
            // invented line number from changing somebody else's application.
            var staged = new JArray();
            var missing = new List<string>();
            var alreadyAtStatus = new List<string>();
            foreach (string line in wanted)
            {
                JObject row = current.OfType<JObject>()
                    .FirstOrDefault(r => r["LINE_NO"].ToStr().Trim() == line);
                if (row == null) { missing.Add(line); continue; }

                // A row that already holds this status is not a change — it is a row somebody has
                // already dealt with. The procedures are idempotent so writing it again is harmless,
                // which is why this used to be allowed with a footnote; but offering it back is how
                // the agent ends up recommending people who were already finished. Dropped here, in
                // code, rather than asked of the model: the row is simply not on the table.
                // Generic by construction — a row never holds the status it is being moved to.
                if (string.Equals(row[fb.StatusField].ToStr().Trim(), action.Label, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyAtStatus.Add(RowName(fb, row));
                    continue;
                }

                staged.Add(new JObject
                {
                    ["SRL_NO"] = row["SRL_NO"].ToStr(),
                    ["LINE_NO"] = row["LINE_NO"].ToStr(),
                    ["Name"] = RowName(fb, row),
                    ["CurrentStatus"] = row[fb.StatusField].ToStr()
                });
            }
            if (missing.Count > 0)
            {
                return Error($"No row with LINE_NO {string.Join(", ", missing)} belongs to the record open on screen. " +
                             "Re-read the list with GetCurrentScreenDetailRows and use the LINE_NO values it returns. Nothing has been changed.");
            }

            // Every named row was already at this status. Deliberately stage NOTHING: with no pending
            // change there is no summary to approve, so no later "yes" can turn a dead end into a
            // pointless write. Any earlier proposal is left untouched rather than tombstoned — a
            // redundant call must not silently discard a good pending change.
            if (staged.Count == 0)
            {
                Log($"[ScreenAction] SetScreenStatus: nothing to change — all {alreadyAtStatus.Count} named row(s) " +
                    $"already at '{action.Label}' on '{_activeScrnId}'. Nothing staged.");
                return new JObject
                {
                    ["Status"] = "NOTHING_TO_CHANGE",
                    ["SetTo"] = action.Label,
                    ["AlreadyAtThisStatus"] = string.Join(", ", alreadyAtStatus),
                    ["Instruction"] = "Nothing was staged and nothing can be confirmed. Tell the user plainly that " +
                                      "these rows are already at this status, naming them, so there is nothing to change. " +
                                      "Do NOT call ConfirmAction. Do NOT propose the same change again."
                }.ToString();
            }

            // Staged through the marker channel, so ConfirmAction applies exactly this and nothing
            // else. The RECORD KEYS are staged too: the user can navigate to a different record of
            // the same screen between propose and confirm, and line numbers repeat across records —
            // without the keys, a stale confirm would write onto whatever record is now open.
            PendingAnswersJson = new JObject
            {
                ["_status"] = "ready",
                ["_screenAction"] = new JObject
                {
                    ["ScrnId"] = _activeScrnId,
                    ["Keys"] = JObject.FromObject(ActiveScreenKeyValues()),
                    ["Status"] = action.Label,
                    ["Rows"] = staged
                }
            }.ToString(Formatting.None);

            Log($"[ScreenAction] SetScreenStatus staged '{action.Label}' for {staged.Count} row(s) on '{_activeScrnId}'.");

            var summary = new JObject
            {
                ["Status"] = "PROPOSED — nothing has been changed yet",
                ["SetTo"] = action.Label,
                ["Rows"] = staged,
                ["Instruction"] = "Show the user this exact list — every name with its current status and the new one — " +
                                  "and ask them to confirm. Only if they explicitly agree, call ConfirmAction. " +
                                  "If they want a different set, call SetScreenStatus again. " +
                                  "IMPORTANT: if the user's LATEST message already clearly agreed to exactly this change " +
                                  "(e.g. 'yes', 'confirm', 'proceed' after seeing this list), call ConfirmAction NOW — " +
                                  "do not show the summary again or re-propose; one shown summary plus one clear yes is enough."
            };
            // Left out, not silently dropped: the user asked for these rows, so they are told why the
            // list they get back is shorter than the one they asked for.
            if (alreadyAtStatus.Count > 0)
            {
                summary["LeftOut"] = string.Join(", ", alreadyAtStatus) +
                                     " — already at this status, so left out of the change. Tell the user this.";
            }
            return summary.ToString();
        }

        [KernelFunction]
        [Description("Apply the change previously proposed by SetScreenStatus or ProposeScheduleUpdate. Takes no " +
                     "arguments — it can only apply exactly what was proposed and shown to the user. Call this ONLY " +
                     "after the user has explicitly agreed to the summary.")]
        public string ConfirmAction()
        {
            JObject stagedRoot = null;
            try { stagedRoot = JObject.Parse(_stagedAnswersJson ?? "{}"); } catch { }

            if (stagedRoot?["_screenUpdate"] is JObject scheduleStage)
            {
                return ConfirmScheduleUpdate(scheduleStage);
            }
            if (stagedRoot?["_fieldUpdate"] is JObject fieldStage)
            {
                return ConfirmFieldUpdate(fieldStage);
            }
            if (stagedRoot?["_screenAction"] is JObject)
            {
                return ConfirmScreenAction();
            }
            return Error("There is no proposed change awaiting confirmation. Call SetScreenStatus, " +
                         "ProposeScheduleUpdate or ProposeFieldUpdate first, show the user the summary, and ask them to confirm.");
        }

        // Applies the staged multi-pick action. Reached only through ConfirmAction.
        private string ConfirmScreenAction()
        {
            Log("[ScreenAction] ConfirmScreenAction called. hasStaged=" + (!string.IsNullOrWhiteSpace(_stagedAnswersJson)));

            JObject stagedRoot;
            try { stagedRoot = JObject.Parse(_stagedAnswersJson); }
            catch { return Error("The proposed change could not be read. Propose it again with SetScreenStatus."); }

            JObject pending = stagedRoot["_screenAction"] as JObject;
            if (pending == null)
            {
                return Error("There is no proposed screen change awaiting confirmation. Call SetScreenStatus first.");
            }

            if (_stageConsumedThisTurn)
            {
                return Error("The proposed change was already processed this turn — do not confirm again. Report the previous result.");
            }
            _stageConsumedThisTurn = true;

            // The staged RECORD must still be the record now open — same screen is not enough,
            // because the user can navigate to a sibling record whose rows reuse the same line
            // numbers. Mismatch (or a pre-upgrade stage without keys) tombstones and refuses.
            string staleProblem = StagedRecordMismatch(pending);
            if (staleProblem != null)
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error(staleProblem);
            }

            // Re-check against the screen rather than trusting what travelled through chat history.
            string problem = LoadScreenActions(out List<ScreenActionDef> actions);
            if (problem != null) return problem;

            string bindProblem = RequireStatusField(out ScreenFieldBinding fb);
            if (bindProblem != null) return bindProblem;

            string label = pending["Status"].ToStr();
            ScreenActionDef action = actions.FirstOrDefault(a => string.Equals(a.Label, label, StringComparison.OrdinalIgnoreCase));
            if (action == null)
            {
                return Error($"'{label}' is no longer offered by this screen. Nothing has been changed.");
            }

            var rows = pending["Rows"] as JArray ?? new JArray();

            // Re-read BEFORE writing. The user approved a summary showing each row's status as it
            // was at propose time, and a colleague can change a row in the seconds between that
            // summary and the yes — writing anyway would silently undo their change. The
            // after-the-write verification below cannot catch this: by then the old value is gone.
            // Any drift refuses the WHOLE batch rather than writing part of it, because the user
            // approved the set as a set.
            string driftProblem = LoadActionRows(action, out JArray beforeRows);
            if (driftProblem != null) return driftProblem;

            var drifted = new List<string>();
            // Each staged row's LIVE source row, captured during the drift pass: the write below
            // feeds the procedure from these (they carry every PKLT column by construction), so
            // what gets written is exactly what the drift check just approved. The drift refusal
            // guarantees every staged row has an entry here by the time the write loop runs.
            var srcByRow = new Dictionary<string, JObject>();
            foreach (JObject row in rows.OfType<JObject>())
            {
                JObject now = beforeRows.OfType<JObject>().FirstOrDefault(r =>
                    r["LINE_NO"].ToStr().Trim() == row["LINE_NO"].ToStr().Trim() &&
                    r["SRL_NO"].ToStr().Trim() == row["SRL_NO"].ToStr().Trim());
                if (now != null)
                {
                    srcByRow[row["SRL_NO"].ToStr().Trim() + "|" + row["LINE_NO"].ToStr().Trim()] = now;
                }

                if (now == null)
                {
                    drifted.Add($"{row["Name"].ToStr()} — this row is no longer on the record");
                }
                else if (!string.Equals(now[fb.StatusField].ToStr().Trim(), row["CurrentStatus"].ToStr().Trim(),
                                        StringComparison.OrdinalIgnoreCase))
                {
                    drifted.Add($"{row["Name"].ToStr()} — was '{row["CurrentStatus"].ToStr()}' when you saw the " +
                                $"summary, is now '{now[fb.StatusField].ToStr()}'");
                }
            }
            if (drifted.Count > 0)
            {
                StageCleared = true; PendingAnswersJson = null;
                Log($"[ScreenAction] Drift refused: {drifted.Count} of {rows.Count} row(s) changed since propose.");
                return Error("These rows changed since the summary the user approved, so NOTHING has been changed: " +
                             string.Join("; ", drifted) + ". Somebody else may have updated them. " +
                             "Tell the user exactly this, then call GetCurrentScreenDetailRows and SetScreenStatus " +
                             "again so they can approve the change against what the record says NOW.");
            }

            // ---- the write: the platform's OWN multi-pick executor — the same code path the
            // screen's button runs — fed by the action's own EPF_MP declaration. Nothing
            // module-shaped remains here: SQL_STAT names the parent keys, PKLT_RTN_FLDS names the
            // row values, and both are parsed exactly as the executor parses them.
            //
            // The executor binds POSITIONALLY (skip 3 rows, then SQL_STAT names, then PKLT names,
            // USER_LOG/TIME_LOG matched by name) — so the signature preflight below is NOT optional:
            // without it, a procedure ordered differently from its declaration would take values
            // into the wrong parameters silently. Fail closed, before any row is touched.
            string sigProblem = ProcSignatureMismatch(action);
            if (sigProblem != null) return sigProblem;

            var activeKeys = ActiveScreenKeyValues();
            var parentKeys = new JObject();
            foreach (string raw in StatNames(action.SqlStat))
            {
                string lookup = raw.Trim();
                if (lookup.Length == 0) continue;
                if (!activeKeys.ContainsKey(lookup))
                {
                    return Error("The record open on screen could not be identified from its keys. Nothing has been changed.");
                }
                // The UNTRIMMED token is the property name: the executor looks dataSource up by the
                // raw split string, ordinally and case-sensitively. (COMP_CODE is safe here —
                // ActiveScreenKeyValues already forces it to the session's company.)
                parentKeys[raw] = activeKeys[lookup];
            }

            var attempted = new JArray();
            JObject failure = null;

            foreach (JObject row in rows.OfType<JObject>())
            {
                try
                {
                    JObject src;
                    if (!srcByRow.TryGetValue(row["SRL_NO"].ToStr().Trim() + "|" + row["LINE_NO"].ToStr().Trim(), out src))
                    {
                        // Cannot happen — drift refuses the batch when any row is missing — but a
                        // write must never proceed on a row nothing was verified against.
                        failure = new JObject { ["Name"] = row["Name"], ["Error"] = "the row vanished between the drift check and the write" };
                        break;
                    }

                    // The procedure's per-row values, straight off the live row the drift check
                    // approved — including the status column, which carries the row's CURRENT
                    // status. That matches the human button exactly; these procedures never read it
                    // (each hardcodes the value it sets). If one is ever rewritten to honour it,
                    // the agent and the button will BOTH pass the old status.
                    var record = new JObject();
                    foreach (string raw in RowFieldNames(action.PkltRtnFlds))
                    {
                        string col = raw.Trim();
                        if (col.Length == 0) continue;
                        record[raw] = src[col];
                    }

                    var postData = new JObject
                    {
                        ["selectedGroup"] = new JObject
                        {
                            ["UPD_PROCE"] = action.Proc,
                            ["SQL_STAT"] = action.SqlStat,
                            ["PKLT_RTN_FLDS"] = action.PkltRtnFlds
                        },
                        ["dataSource"] = parentKeys,
                        ["selectedRecords"] = new JArray { record }
                    };

                    // ONE row per call, deliberately: the executor's own loop has no try/catch and
                    // no transaction, so a whole-batch call would surrender the per-row 'attempted'
                    // tracking — an exception on row 3 of 5 would leave rows 1-2 committed and
                    // unaccounted for. Per-row calls keep the stop-at-first-failure semantics.
                    ScreenService().ExecMultiPickSelection(postData);
                    attempted.Add(row);
                    RecordChangedScrnId = _activeScrnId;   // the screen behind the chat is now stale
                }
                catch (Exception ex)
                {
                    Log($"[ScreenAction] {action.Proc} failed on SRL_NO={row["SRL_NO"].ToStr()} LINE_NO={row["LINE_NO"].ToStr()}: {ex.Message}");
                    failure = new JObject { ["Name"] = row["Name"], ["Error"] = ex.Message };
                    break;   // stop rather than press on half-blind
                }
            }

            // These procedures report only whether SQL errored — NOT how many rows they matched. A
            // wrong key would "succeed" while changing nothing, so read the rows back and report
            // what actually holds now instead of what was attempted.
            var confirmed = new JArray();
            var unchanged = new JArray();
            string verifyProblem = LoadActionRows(action, out JArray after);
            if (verifyProblem == null)
            {
                foreach (JObject row in attempted.OfType<JObject>())
                {
                    JObject now = after.OfType<JObject>().FirstOrDefault(r =>
                        r["LINE_NO"].ToStr().Trim() == row["LINE_NO"].ToStr().Trim() &&
                        r["SRL_NO"].ToStr().Trim() == row["SRL_NO"].ToStr().Trim());

                    if (now != null && string.Equals(now[fb.StatusField].ToStr().Trim(), action.Label, StringComparison.OrdinalIgnoreCase))
                        confirmed.Add(row["Name"]);
                    else
                        unchanged.Add(row["Name"]);
                }
            }

            StageCleared = true;          // tombstone the stage so it cannot be confirmed twice
            PendingAnswersJson = null;

            var result = new JObject
            {
                ["Status"] = (failure == null && unchanged.Count == 0) ? "DONE" : "PARTIAL",
                ["SetTo"] = action.Label,
                ["Changed"] = confirmed,
                ["ChangedCount"] = confirmed.Count
            };
            if (verifyProblem != null)
            {
                result["Warning"] = "The updates ran but the rows could not be re-read to confirm them. Tell the user to check the screen.";
            }
            if (unchanged.Count > 0)
            {
                result["NotActuallyChanged"] = unchanged;
                result["Warning2"] = "These reported no error yet still do not show the new status. Do NOT tell the user they were updated.";
            }
            if (failure != null)
            {
                result["Failed"] = failure;
                result["Note"] = "Stopped at the first failure; rows after it were not attempted. Re-running is safe — " +
                                 "rows already set are simply set again.";
            }
            result["TellUser"] = "Report exactly what changed, by name. Remind the user to submit on the screen themselves.";

            Log($"[ScreenAction] ConfirmScreenAction -> {result["Status"].ToStr()}, changed {confirmed.Count} of {rows.Count}.");
            return result.ToString();
        }

        // The screen's own multi-pick button declares which action set applies here.
        private string LoadScreenActions(out List<ScreenActionDef> actions)
        {
            actions = new List<ScreenActionDef>();

            if (_activeScrnId.IsEmpty())
            {
                return Error("The user does not have a record screen open, so there is nothing to act on. " +
                             "Ask them to open the record first.");
            }

            // Checked here rather than at the write, so it covers listing, proposing and confirming
            // alike — there is no point offering actions the user is not allowed to perform.
            if (!HasUpdateRights(_activeScrnId, out string deniedModule))
            {
                Log($"[ScreenAction] Access denied: user '{_userId}' lacks Select+Update rights on module '{deniedModule}' (screen {_activeScrnId}).");
                return Error("You do not have access to change records on this screen. " +
                             "Please contact your administrator if you believe you should.");
            }

            string mpId = null;
            try
            {
                string sql = _db.SqlExpr("SELECT FIELD_ID, CTRL_PROP_0 FROM %<:DBOWNER>SV_EPF_SCRN_FIELDS " +
                                         "WHERE SCRN_ID = %s AND CTRL_TYPE = 'BUTTON'", _activeScrnId);
                foreach (JObject b in (_db.GetRows(sql) ?? new JArray()).OfType<JObject>())
                {
                    string prop = b["CTRL_PROP_0"].ToStr();
                    if (prop.IndexOf("epfMultiPick", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    Match m = Regex.Match(prop, @"<KeyValues>(.*?)</KeyValues>", RegexOptions.Singleline);
                    if (!m.Success) continue;
                    Match id = Regex.Match(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value), @"MP_ID\s*=\s*([^,]+)", RegexOptions.IgnoreCase);
                    if (id.Success) { mpId = id.Groups[1].Value.Trim(); break; }
                }
            }
            catch (Exception ex)
            {
                return Error($"The layout of screen '{_activeScrnId}' could not be read ({ex.Message}).");
            }

            if (mpId.IsEmpty())
            {
                return Error($"Screen '{_activeScrnId}' has no multi-pick STATUS actions, so no status can be set " +
                             "from chat here. This does NOT affect schedule updates: if the user picked a suggested " +
                             "window, call ProposeScheduleUpdate with that window's start time — it needs no " +
                             "action button. Only for status requests, tell the user the change must be made on the screen itself.");
            }

            try
            {
                string sql = _db.SqlExpr("SELECT REMK_0, UPD_PROCE, TRGT_TBL, SQL_STAT, PKLT_RTN_FLDS FROM %<:DBOWNER>SV_EPF_MP " +
                                         "WHERE MP_ID = %s AND COMP_CODE = %s ORDER BY SERIAL_NO", mpId, _compCode);
                foreach (JObject r in (_db.GetRows(sql) ?? new JArray()).OfType<JObject>())
                {
                    string label = r["REMK_0"].ToStr().Trim();
                    string proc = r["UPD_PROCE"].ToStr().Trim();
                    // SQL_STAT/PKLT_RTN_FLDS are load-bearing for the write: the executor Splits
                    // them on ',', and an EMPTY string splits to [""] — which would shift every
                    // later parameter by one position. A row without them is unusable, so it is
                    // skipped here rather than offered and half-run.
                    if (label.IsEmpty() || proc.IsEmpty() ||
                        r["SQL_STAT"].ToStr().Trim().IsEmpty() || r["PKLT_RTN_FLDS"].ToStr().Trim().IsEmpty()) continue;
                    actions.Add(new ScreenActionDef
                    {
                        Label = label,
                        Proc = proc,
                        TargetTbl = r["TRGT_TBL"].ToStr().Trim(),
                        SqlStat = r["SQL_STAT"].ToStr().Trim(),
                        PkltRtnFlds = r["PKLT_RTN_FLDS"].ToStr().Trim()
                    });
                }
            }
            catch (Exception ex)
            {
                return Error($"The action list '{mpId}' could not be read ({ex.Message}).");
            }

            if (actions.Count == 0)
            {
                return Error($"The action list '{mpId}' is empty for this company, so nothing can be set here.");
            }
            return null;
        }

        // The rows the chosen procedure actually updates, read from the action's OWN declared target
        // table — so what we validate and verify against is what gets written, not a display grid
        // that may be filtered differently.
        private string LoadActionRows(ScreenActionDef action, out JArray rows)
        {
            rows = new JArray();
            if (action.TargetTbl.IsEmpty())
            {
                return Error("This action does not declare which table it updates, so its rows cannot be checked.");
            }

            var keys = ActiveScreenKeyValues();
            // The parent-key filter comes from the action's OWN declaration (SQL_STAT) — the same
            // one the platform executor binds the procedure's leading parameters from, so the rows
            // checked here are exactly the rows the write can address. For REC_SCD this resolves to
            // COMP_CODE,DOC_TYPE,DEPT_CODE,RUN_NO — character-identical to the old hardcoded array.
            string[] filterOn = StatNames(action.SqlStat).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            if (filterOn.Length == 0)
            {
                return Error("This action does not declare which record its rows belong to, so its rows cannot be checked.");
            }
            foreach (string k in filterOn)
            {
                if (!SafeName(k))
                {
                    return Error($"This action's configured key '{k}' is not a usable column name, so its rows cannot be checked.");
                }
            }
            if (filterOn.Any(k => !keys.ContainsKey(k)))
            {
                return Error("The record open on screen could not be identified from its keys, so its rows cannot be listed. " +
                             "Nothing has been changed.");
            }

            // The status column comes from the agent's Screen Action settings; the display name is
            // optional. SRL_NO/LINE_NO stay literal for now — they are the row identity this plugin
            // stages and verifies by, and generalising identity is the platform-write job's business
            // (SV_EPF_MP.PKLT_RTN_FLDS declares it), not this read's.
            var fb = Binding();
            if (fb == null || !SafeName(fb.StatusField))
            {
                return Error("Status actions are not set up for this screen — no field is noted as the status " +
                             "in the agent's Screen Action settings.");
            }

            var cols = new List<string> { "SRL_NO", "LINE_NO", fb.StatusField };
            if (SafeName(fb.DisplayNameField) && !cols.Contains(fb.DisplayNameField, StringComparer.OrdinalIgnoreCase))
            {
                cols.Add(fb.DisplayNameField);
            }
            // Every PKLT column rides along so the write can source the procedure's row values from
            // the same rows the drift check approved. For REC_SCD this adds nothing (SRL_NO, LINE_NO
            // and the status column are already in the list) — recruitment's SQL is unchanged.
            foreach (string raw in RowFieldNames(action.PkltRtnFlds))
            {
                string col = raw.Trim();
                if (col.Length == 0) continue;
                if (!SafeName(col))
                {
                    return Error($"This action's configured row field '{col}' is not a usable column name, so its rows cannot be checked.");
                }
                if (!cols.Contains(col, StringComparer.OrdinalIgnoreCase)) cols.Add(col);
            }

            try
            {
                string where = string.Join(" AND ", filterOn.Select(k => k + " = %s"));
                object[] vals = filterOn.Select(k => (object)keys[k]).ToArray();
                string sql = _db.SqlExpr($"SELECT {string.Join(", ", cols)} FROM %<:DBOWNER>{action.TargetTbl} WHERE {where}", vals);
                rows = _db.GetRows(sql) ?? new JArray();
            }
            catch (Exception ex)
            {
                return Error($"The rows of '{action.TargetTbl}' could not be read ({ex.Message}).");
            }
            return null;
        }

        // ===================== schedule (field) update =====================
        // Writes the interview timing a calendar suggestion computed — the header's
        // START_DATE/START_TIME/interval, plus each applicant row's slot. The model TRANSPORTS the
        // calendar tool's Proposal payload verbatim; it never authors a time.

        [KernelFunction]
        [Description("Stage the schedule window the user picked so it can be written to the record. " +
                     "WRITES NOTHING — it validates and returns a summary you MUST show the user for approval. " +
                     "'windowStart' is the start of the chosen window exactly as SuggestMeetingTimes listed it, " +
                     "e.g. '2026-08-12 09:00' — the server has the full window details stored, you only name which one. " +
                     "After the user explicitly agrees to the summary, call ConfirmAction.")]
        public string ProposeScheduleUpdate(string windowStart)
        {
            Log("[ScreenAction] ProposeScheduleUpdate('" + windowStart + "') on '" + _activeScrnId + "'.");

            // ---- fetch the suggestions the calendar tool stored for THIS user + THIS record.
            // The model only names a window; every time in the proposal comes from the server's
            // own stored computation — the model never transports or authors a timetable.
            JObject stored = CalendarPlugin.TryGetSuggestions(_compCode, _userId, _activeScrnId, _activeScrnParam);
            if (stored == null)
            {
                return Error("No suggested windows are stored for this record (suggestions expire after 30 minutes). " +
                             "Call SuggestMeetingTimes again with the same dates and interval — silently, without asking " +
                             "the user to re-request anything — then call ProposeScheduleUpdate with the chosen window's start.");
            }

            // The stored suggestions must belong to the record now open (same guard as confirm).
            string recordProblem = StagedRecordMismatch(stored);
            if (recordProblem != null)
            {
                return Error("The stored suggestions belong to a different record than the one now open. " +
                             "Call SuggestMeetingTimes again on this record, then retry.");
            }

            DateTime wantedStart;
            if (!DateTime.TryParse((windowStart ?? "").Trim(), out wantedStart))
            {
                return Error("The window start could not be understood. Pass it exactly as listed, e.g. '2026-08-12 09:00'.");
            }

            JObject chosen = (stored["Windows"] as JArray ?? new JArray()).OfType<JObject>()
                .FirstOrDefault(w =>
                {
                    DateTime ws;
                    return DateTime.TryParse(w["WindowStart"].ToStr(), out ws) && ws == wantedStart;
                });
            if (chosen == null)
            {
                string available = string.Join(", ", (stored["Windows"] as JArray ?? new JArray())
                    .OfType<JObject>().Select(w => w["WindowStart"].ToStr()));
                return Error($"No stored window starts at '{windowStart}'. The stored windows are: {available}. " +
                             "Pass one of those, or call SuggestMeetingTimes again for fresh ones.");
            }

            JObject proposal = chosen["Proposal"] as JObject;
            if (proposal == null)
            {
                return Error("The stored window has no proposal payload. Call SuggestMeetingTimes again, then retry.");
            }

            string startDateRaw = proposal["StartDate"].ToStr();
            string startTimeRaw = proposal["StartTime"].ToStr();
            int interval = proposal["IntervalMinutes"].ToInt();
            var slots = (proposal["Slots"] as JArray ?? new JArray()).OfType<JObject>().ToList();

            DateTime startDate, startTime;
            if (!DateTime.TryParse(startDateRaw, out startDate) ||
                !DateTime.TryParse(startDateRaw + " " + startTimeRaw, out startTime))
            {
                return Error("The proposal's StartDate/StartTime could not be understood. Re-run SuggestMeetingTimes " +
                             "and pass a returned Proposal unchanged.");
            }
            if (interval < 5 || interval > 480)
            {
                return Error("The proposal's IntervalMinutes is outside 5-480. Re-run SuggestMeetingTimes.");
            }
            if (slots.Count == 0)
            {
                return Error("The proposal contains no slots. Re-run SuggestMeetingTimes.");
            }

            // ---- the record on screen (identified by the screen's OWN keys), and the rights to change it
            var keys = ActiveScreenKeyValues();
            string keysProblem = RequireRecordKeys(keys, out string hostFieldKeys);
            if (keysProblem != null) return keysProblem;
            if (!HasUpdateRights(_activeScrnId, out string deniedModule))
            {
                Log($"[ScreenAction] Schedule access denied: user '{_userId}' lacks Select+Update on '{deniedModule}'.");
                return Error("You do not have access to change records on this screen.");
            }

            // Where the schedule LANDS — header start fields, per-row slot fields — comes from the
            // agent's Screen Action settings. Unconfigured = refuse; never guess a date column.
            string schedProblem = RequireScheduleFields(out ScreenFieldBinding sched);
            if (schedProblem != null) return schedProblem;

            string aplnScrnId = FindSlotDetailScreen(sched, out string findProblem);
            if (aplnScrnId == null) return Error(findProblem);
            if (!HasUpdateRights(aplnScrnId, out _))
            {
                return Error("You do not have access to change the schedule rows of this screen.");
            }

            // ---- every proposed slot must belong to a real applicant row of THIS record
            JArray current = LoadSlotRows(aplnScrnId, sched, keys, hostFieldKeys, out string rowsProblem);
            if (current == null) return Error(rowsProblem);

            var staged = new JArray();
            var missing = new List<string>();
            foreach (JObject slot in slots)
            {
                string lineNo = slot["LINE_NO"].ToStr().Trim();
                JObject row = current.OfType<JObject>().FirstOrDefault(r => r["LINE_NO"].ToStr().Trim() == lineNo);
                if (row == null) { missing.Add(lineNo); continue; }

                DateTime slotDt;
                if (!DateTime.TryParse(slot["SlotDate"].ToStr() + " " + slot["SlotTime"].ToStr(), out slotDt))
                {
                    return Error($"Slot for LINE_NO {lineNo} has an unreadable date/time. Re-run SuggestMeetingTimes.");
                }

                staged.Add(new JObject
                {
                    ["LINE_NO"] = lineNo,
                    ["Name"] = RowName(sched, row),
                    ["OldDate"] = row[sched.SlotDateField].ToStr(),
                    ["OldTime"] = row[sched.SlotTimeField].ToStr(),
                    ["SlotDate"] = slotDt.ToString("yyyy-MM-dd"),
                    ["SlotTime"] = slotDt.ToString("HH:mm")
                });
            }
            if (missing.Count > 0)
            {
                return Error($"No row with LINE_NO {string.Join(", ", missing)} belongs to the record on " +
                             "screen. Re-run SuggestMeetingTimes — the record's rows may have changed.");
            }

            var stage = new JObject
            {
                ["ScrnId"] = _activeScrnId,
                ["Keys"] = JObject.FromObject(keys),   // see SetScreenStatus — guards against confirm on a different record
                ["StartDate"] = startDate.ToString("yyyy-MM-dd"),
                ["StartTime"] = startTime.ToString("HH:mm"),
                ["IntervalMinutes"] = interval,
                ["Slots"] = staged
            };
            PendingAnswersJson = new JObject { ["_status"] = "ready", ["_screenUpdate"] = stage }.ToString(Formatting.None);

            Log($"[ScreenAction] Schedule staged: {startDate:yyyy-MM-dd} {startTime:HH:mm}, {interval}min × {staged.Count} slot(s).");

            // Disclose the invites up front: the user's yes covers the writes AND the meetings.
            string officerEmail = ResolveOfficerEmail(keys, out string officerId);
            string invitesNote = officerEmail.IsEmpty()
                ? "No calendar invites can be sent: the record's organiser" +
                  (officerId.IsEmpty() ? " is not set." : $" ({officerId}) has no email address.") +
                  " The schedule can still be written."
                : $"On confirm, one Outlook meeting per slot will also be sent from {officerEmail} (the record's organiser) " +
                  $"to the {_calPolicy.AttendeeNoun}.";

            return new JObject
            {
                ["Status"] = "PROPOSED — nothing has been written yet",
                ["ScheduleStart"] = startDate.ToString("yyyy-MM-dd") + " " + startTime.ToString("HH:mm"),
                ["MinutesPerSlot"] = interval,
                ["Slots"] = staged,
                ["Invites"] = invitesNote,
                ["Instruction"] = "Show the user this summary in full — the schedule start, the interval, every " +
                                  "row with its old and new slot, AND the invites note — and ask them to confirm. " +
                                  "Only if they explicitly agree, call ConfirmAction (no arguments)."
            }.ToString();
        }

        // Applies a staged schedule: header timing first, then each applicant's slot, then the
        // calendar invites. Reached only through ConfirmAction.
        private string ConfirmScheduleUpdate(JObject stage)
        {
            Log("[ScreenAction] ConfirmScheduleUpdate called.");

            if (_stageConsumedThisTurn)
            {
                return Error("The proposed schedule was already processed this turn — do not confirm again. Report the previous result.");
            }
            _stageConsumedThisTurn = true;

            var keys = ActiveScreenKeyValues();
            string keysProblem = RequireRecordKeys(keys, out string hostFieldKeys);
            if (keysProblem != null) return keysProblem;

            // The staged RECORD must still be the record the user is on — same screen is not
            // enough, since sibling records reuse line numbers. Mismatch (or a pre-upgrade stage
            // without keys) tombstones and refuses.
            if (!string.Equals(stage["ScrnId"].ToStr(), _activeScrnId, StringComparison.OrdinalIgnoreCase))
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error("The proposed schedule belongs to a different screen than the one now open. " +
                             "Nothing has been changed — propose it again on the right record.");
            }
            string staleProblem = StagedRecordMismatch(stage);
            if (staleProblem != null)
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error(staleProblem);
            }

            if (!HasUpdateRights(_activeScrnId, out _))
            {
                return Error("You do not have access to change records on this screen. Nothing has been changed.");
            }

            string schedProblem = RequireScheduleFields(out ScreenFieldBinding sched);
            if (schedProblem != null) return schedProblem;

            string aplnScrnId = FindSlotDetailScreen(sched, out string findProblem);
            if (aplnScrnId == null) return Error(findProblem);
            if (!HasUpdateRights(aplnScrnId, out _))
            {
                return Error("You do not have access to change the schedule rows. Nothing has been changed.");
            }

            // Re-read BEFORE writing — same reason as the status flow: the user approved a summary
            // showing each applicant's existing slot, and somebody else may have scheduled them in
            // the meantime. Refuse the whole schedule rather than half-overwrite theirs.
            JArray beforeRows = LoadSlotRows(aplnScrnId, sched, keys, hostFieldKeys, out string driftProblem);
            if (beforeRows == null) return Error(driftProblem);

            var drifted = new List<string>();
            foreach (JObject slot in (stage["Slots"] as JArray ?? new JArray()).OfType<JObject>())
            {
                JObject now = beforeRows.OfType<JObject>()
                    .FirstOrDefault(r => r["LINE_NO"].ToStr().Trim() == slot["LINE_NO"].ToStr().Trim());

                if (now == null)
                {
                    drifted.Add($"{slot["Name"].ToStr()} — no longer a row on this record");
                }
                else if (!ValuesMatch(now[sched.SlotDateField], slot["OldDate"]) ||
                         !ValuesMatch(now[sched.SlotTimeField], slot["OldTime"]))
                {
                    drifted.Add($"{slot["Name"].ToStr()} — their existing slot has changed since you saw the summary");
                }
            }
            if (drifted.Count > 0)
            {
                StageCleared = true; PendingAnswersJson = null;
                Log($"[ScreenAction] Schedule drift refused: {drifted.Count} slot(s) changed since propose.");
                return Error("The record changed since the summary the user approved, so NOTHING has been written: " +
                             string.Join("; ", drifted) + ". Somebody else may have scheduled these rows. " +
                             "Tell the user exactly this, then call SuggestMeetingTimes and ProposeScheduleUpdate " +
                             "again so they can approve the schedule against what the record says NOW.");
            }

            DateTime startDate = stage["StartDate"].ToDate();
            DateTime startTime;
            DateTime.TryParse(stage["StartDate"].ToStr() + " " + stage["StartTime"].ToStr(), out startTime);
            int interval = stage["IntervalMinutes"].ToInt();

            // ---- header: the bound start fields (normalised: the date at midnight, zero seconds),
            //      and the interval split into the bound day/hour/minute fields. The interval trio
            //      is OPTIONAL: a module that stores no interval simply doesn't note those fields,
            //      and nothing is written for them.
            var headerChanges = new JObject
            {
                [sched.StartDateField] = startDate.ToString("yyyy-MM-ddT00:00:00"),
                [sched.StartTimeField] = startTime.ToString("yyyy-MM-ddTHH:mm:00")
            };
            if (SafeName(sched.IntervalDaysField)) headerChanges[sched.IntervalDaysField] = "0";
            if (SafeName(sched.IntervalHoursField)) headerChanges[sched.IntervalHoursField] = (interval / 60).ToString();
            if (SafeName(sched.IntervalMinutesField)) headerChanges[sched.IntervalMinutesField] = (interval % 60).ToString();

            string headerProblem = ScreenUpdate(_activeScrnId, keys, headerChanges);
            StageCleared = true;            // one shot at applying, whatever happens next
            PendingAnswersJson = null;
            RecordChangedScrnId = _activeScrnId;   // written or half-written — either way, show the truth

            if (headerProblem != null)
            {
                Log("[ScreenAction] Schedule header update FAILED: " + headerProblem);
                return Error("The schedule timing could not be written (" + headerProblem + "). " +
                             "No row slots were attempted. Nothing may have changed — tell the user to check the screen.");
            }

            var changed = new JArray();
            JObject failed = null;
            foreach (JObject slot in (stage["Slots"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var rowKeys = new Dictionary<string, string>(keys, StringComparer.OrdinalIgnoreCase)
                {
                    ["LINE_NO"] = slot["LINE_NO"].ToStr()
                };
                DateTime slotDt;
                DateTime.TryParse(slot["SlotDate"].ToStr() + " " + slot["SlotTime"].ToStr(), out slotDt);
                var rowChanges = new JObject
                {
                    [sched.SlotDateField] = slotDt.ToString("yyyy-MM-ddT00:00:00"),
                    [sched.SlotTimeField] = slotDt.ToString("yyyy-MM-ddTHH:mm:00")
                };

                string rowProblem = ScreenUpdate(aplnScrnId, rowKeys, rowChanges);
                if (rowProblem != null)
                {
                    Log($"[ScreenAction] Slot update FAILED for LINE_NO={slot["LINE_NO"].ToStr()}: {rowProblem}");
                    failed = new JObject { ["Name"] = slot["Name"], ["Error"] = rowProblem };
                    break;      // stop rather than press on half-blind
                }
                changed.Add(new JObject
                {
                    ["Name"] = slot["Name"],
                    ["Slot"] = slot["SlotDate"].ToStr() + " " + slot["SlotTime"].ToStr()
                });
            }

            var result = new JObject
            {
                ["Status"] = failed == null ? "DONE" : "PARTIAL",
                ["HeaderTiming"] = $"{startDate:yyyy-MM-dd} {startTime:HH:mm}, {interval} min per slot — written and verified",
                ["SlotsWritten"] = changed
            };
            if (failed != null)
            {
                result["Failed"] = failed;
                result["Note"] = "Stopped at the first failure; slots after it were not attempted. " +
                                 "Proposing and confirming again is safe — rows already set are simply set again.";
            }

            // ---- calendar invites: one real Outlook meeting per WRITTEN slot, organised by the
            // record's Officer, panel as attendees. Runs after the record write on purpose — an
            // email problem must never un-schedule an interview.
            if (changed.Count > 0)
            {
                result["Invites"] = SendScheduleInvites(keys, stage, changed, interval);
            }

            result["TellUser"] = "Report exactly what was written, by name, AND how the invites went (sent or failed, with " +
                                 "reasons). The header timing and the listed slots were verified by re-reading the record. " +
                                 "Remind the user to submit on the screen themselves.";
            Log($"[ScreenAction] ConfirmScheduleUpdate -> {result["Status"].ToStr()}, {changed.Count} slot(s) written.");
            return result.ToString();
        }

        // ---- the safe field-update engine: full-row read-modify-write via the platform's own path.
        // Returns null on verified success, else a user-relayable problem string.
        private string ScreenUpdate(string scrnId, Dictionary<string, string> keyValues, JObject fieldChanges)
        {
            EpfScreenService svc;
            EPF_SCRN screen;
            try
            {
                svc = ScreenService();
                screen = svc.GetScreen(scrnId, 0, true).FirstOrDefault();
            }
            catch (Exception ex)
            {
                return $"screen '{scrnId}' could not be loaded ({ex.Message})";
            }
            if (screen == null) return $"screen '{scrnId}' was not found";

            // Pre-flight (once per screen per instance): a proc parameter missing from the base view
            // would be silently NULLed on EVERY update — refuse to write through such a screen.
            if (!_updatePreflightOk.Contains(scrnId))
            {
                try
                {
                    string sql = _db.SqlExpr(
                        "SELECT p.name FROM sys.parameters p " +
                        "WHERE p.object_id = OBJECT_ID(%s) AND p.is_output = 0 " +
                        "AND REPLACE(p.name,'@','') <> 'CMD' " +
                        "AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS c " +
                        "                WHERE c.TABLE_NAME = %s AND c.COLUMN_NAME = REPLACE(p.name,'@',''))",
                        screen.BASE_PROC.ToStr(), screen.BASE_VIEW.ToStr());
                    JArray gaps = _db.GetRows(sql) ?? new JArray();
                    if (gaps.Count > 0)
                    {
                        string names = string.Join(", ", gaps.OfType<JObject>().Select(g => g["name"].ToStr()));
                        return $"screen '{scrnId}' cannot be safely updated: its save procedure expects {names} " +
                               "which its view does not supply, so those columns would be wiped";
                    }
                    _updatePreflightOk.Add(scrnId);
                }
                catch (Exception ex)
                {
                    return $"the safety pre-check for '{scrnId}' failed ({ex.Message})";
                }
            }

            // Fetch the FULL current row — every FIELD_KEYS column must be supplied, or the
            // platform turns the missing one into IS NULL and matches nothing (or the wrong thing).
            var param = new Dictionary<string, object>();
            foreach (string k in screen.FIELD_KEYS.ToStr().Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                if (!keyValues.ContainsKey(k) || keyValues[k].IsEmpty())
                {
                    return $"key '{k}' of screen '{scrnId}' is not known, so the record cannot be identified";
                }
                param[k] = keyValues[k];
            }

            JArray rows;
            try { rows = svc.FetchData(scrnId, param); }
            catch (Exception ex) { return $"the record could not be read ({ex.Message})"; }
            if (rows == null || rows.Count == 0) return "the record was not found";
            if (rows.Count > 1) return "the keys matched more than one record — refusing to update";

            JObject ds = (JObject)rows[0];

            // Overlay ONLY fields the designer marks editable in Update mode — the model can never
            // reach statuses, workflow fields, or anything else through this engine.
            foreach (var prop in fieldChanges.Properties())
            {
                var fld = screen.FIELDS?.FirstOrDefault(f => string.Equals(f.FIELD_ID, prop.Name, StringComparison.OrdinalIgnoreCase));
                string attr = fld?.FIELD_ATTR.ToStr() ?? "";
                bool editable = attr.Length > (int)ScreenMode.Update && attr[(int)ScreenMode.Update] == 'E';
                if (!editable)
                {
                    return $"field '{prop.Name}' is not editable on screen '{scrnId}', so it will not be written";
                }
                ds[prop.Name] = prop.Value;
            }

            string errMsg;
            try
            {
                errMsg = svc.Action(ScreenMode.Update, new JObject { ["scrnId"] = scrnId, ["DataSource"] = ds });
            }
            catch (Exception ex) { errMsg = ex.Message; }
            if (!errMsg.IsEmpty())
            {
                // Strip the designer's %<<FIELD>> tokens minimally rather than resolving labels.
                return Regex.Replace(errMsg, @"%<<([^>]+)>>", "$1");
            }

            // The proc reports errors, not row counts — verify by re-reading before claiming success.
            try
            {
                JArray after = svc.FetchData(scrnId, param);
                JObject now = after != null && after.Count == 1 ? (JObject)after[0] : null;
                if (now == null) return "the update ran but the record could not be re-read to verify it";
                foreach (var prop in fieldChanges.Properties())
                {
                    if (!ValuesMatch(now[prop.Name], prop.Value))
                    {
                        return $"the update ran but '{prop.Name}' still does not show the new value — do not report it as changed";
                    }
                }
            }
            catch (Exception ex)
            {
                return $"the update ran but verification failed ({ex.Message})";
            }
            return null;
        }

        // Dates arrive back in whatever format the view serialises; compare meanings, not strings.
        private static bool ValuesMatch(JToken stored, JToken written)
        {
            string a = stored.ToStr().Trim();
            string b = written.ToStr().Trim();
            DateTime da, db;
            if (DateTime.TryParse(a, out da) && DateTime.TryParse(b, out db)) return da == db;
            decimal na, nb;
            if (decimal.TryParse(a, out na) && decimal.TryParse(b, out nb)) return na == nb;
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // The screen that edits the slot rows: the active screen's grid names its own drill-in
        // screen in the designer, and that screen's proc is the module's only path for changing a
        // slot after insertion. "The right grid" = the one whose detail screen carries BOTH bound
        // slot fields — the binding, not a hardcoded pair, decides.
        private string FindSlotDetailScreen(ScreenFieldBinding sched, out string problem)
        {
            problem = null;
            try
            {
                // EVERY match is collected, never the first. Two grids CAN carry the same pair, and
                // the wrong one is not a visible error — it is a real write into real rows that
                // reports success. On this very database the panel's view already carries interview
                // date and time columns, so exposing those two fields on the panel screen would be
                // the single edit that pointed the schedule at the panelists.
                string sql = _db.SqlExpr(
                    "SELECT FIELD_ID, CTRL_PROP_0 FROM %<:DBOWNER>SV_EPF_SCRN_FIELDS " +
                    "WHERE SCRN_ID = %s AND CTRL_TYPE = 'EDITGRID' ORDER BY FIELD_ID", _activeScrnId);

                var matches = new List<KeyValuePair<string, string>>();   // grid field -> detail screen
                foreach (JObject g in (_db.GetRows(sql) ?? new JArray()).OfType<JObject>())
                {
                    Match m = Regex.Match(g["CTRL_PROP_0"].ToStr(), @"<ScreenId>(.*?)</ScreenId>", RegexOptions.Singleline);
                    string candidate = m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : "";
                    if (candidate.IsEmpty()) continue;

                    string chk = _db.SqlExpr(
                        "SELECT COUNT(DISTINCT FIELD_ID) AS N FROM %<:DBOWNER>SV_EPF_SCRN_FIELDS " +
                        "WHERE SCRN_ID = %s AND FIELD_ID IN (%s, %s)", candidate, sched.SlotDateField, sched.SlotTimeField);
                    if ((_db.GetARow(chk)?["N"]).ToInt() >= 2)
                    {
                        matches.Add(new KeyValuePair<string, string>(g["FIELD_ID"].ToStr().Trim(), candidate));
                    }
                }

                if (matches.Count == 1) return matches[0].Value;

                problem = matches.Count == 0
                    ? $"No grid on screen '{_activeScrnId}' leads to a detail screen carrying the configured " +
                      $"slot fields ({sched.SlotDateField}, {sched.SlotTimeField}), so per-row slots cannot be written here."
                    : $"The rows to schedule cannot be identified on screen '{_activeScrnId}': {matches.Count} of its " +
                      $"grids lead to detail screens carrying both '{sched.SlotDateField}' and '{sched.SlotTimeField}' — " +
                      string.Join(", ", matches.Select(kv => kv.Key + " → " + kv.Value)) +
                      ". Nothing has been changed. Re-note those two roles against columns that exist on only one of them.";
                return null;
            }
            catch (Exception ex)
            {
                problem = $"The screen's grids could not be inspected ({ex.Message}).";
                return null;
            }
        }

        // The slot rows as the detail screen's own view sees them, for validation and summaries.
        // Columns come from the binding; the display name rides along only when one is configured.
        // The rows are narrowed by the HOST screen's own declared keys (BuildKeyFilter) — never a
        // compiled-in recruitment key set.
        private JArray LoadSlotRows(string aplnScrnId, ScreenFieldBinding sched, Dictionary<string, string> headerKeys,
                                    string hostFieldKeys, out string problem)
        {
            problem = null;
            try
            {
                var screen = ScreenService().GetScreen(aplnScrnId, 0, false).FirstOrDefault();
                if (screen == null) { problem = $"Screen '{aplnScrnId}' was not found."; return null; }

                var cols = new List<string> { "LINE_NO", sched.SlotDateField, sched.SlotTimeField };
                if (SafeName(sched.DisplayNameField) && !cols.Contains(sched.DisplayNameField, StringComparer.OrdinalIgnoreCase))
                {
                    cols.Add(sched.DisplayNameField);
                }

                string view = screen.BASE_VIEW.ToStr();
                var viewCols = (_db.GetRows(_db.SqlExpr(
                        "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = %s", view)) ?? new JArray())
                    .OfType<JObject>().Select(r => r["COLUMN_NAME"].ToStr().Trim()).ToList();

                string filterProblem = RecordPeople.BuildKeyFilter(_db, hostFieldKeys, headerKeys, _compCode, viewCols,
                                                                   out string where, out List<object> args);
                if (filterProblem != null) { problem = filterProblem; return null; }

                string sql = _db.SqlExpr(
                    $"SELECT {string.Join(", ", cols)} FROM %<:DBOWNER>{view} WHERE {where} ORDER BY LINE_NO",
                    args.ToArray());
                return _db.GetRows(sql) ?? new JArray();
            }
            catch (Exception ex)
            {
                problem = $"The slot rows could not be read ({ex.Message}).";
                return null;
            }
        }

        // The invite ORGANISER and their mailbox — the one address that must be real for invites,
        // since the meetings live in that calendar. Which column names them is the "organiser"
        // note when the admin set one; un-noted, the historical OFFICER_ID behaviour stands, so
        // existing agents need no reconfiguration. The record filter comes from the screen's own
        // declared keys, never a compiled-in set.
        private string ResolveOfficerEmail(Dictionary<string, string> keys, out string officerId)
        {
            officerId = "";
            try
            {
                var screen = ScreenService().GetScreen(_activeScrnId, 0, false).FirstOrDefault();
                if (screen == null) return null;
                string view = screen.BASE_VIEW.ToStr();

                var binding = Binding();
                string organiserCol = binding != null && SafeName(binding.OrganiserField)
                    ? binding.OrganiserField : "OFFICER_ID";

                var viewCols = (_db.GetRows(_db.SqlExpr(
                        "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = %s", view)) ?? new JArray())
                    .OfType<JObject>().Select(r => r["COLUMN_NAME"].ToStr().Trim()).ToList();
                if (!viewCols.Contains(organiserCol, StringComparer.OrdinalIgnoreCase)) return null;

                string hostFieldKeys = (_db.GetARow(_db.SqlExpr(
                    "SELECT FIELD_KEYS FROM %<:DBOWNER>SV_EPF_SCRN WHERE SCRN_ID = %s",
                    _activeScrnId))?["FIELD_KEYS"]).ToStr();
                string filterProblem = RecordPeople.BuildKeyFilter(_db, hostFieldKeys, keys, _compCode, viewCols,
                                                                   out string where, out List<object> args);
                if (filterProblem != null) { Log("[ScreenAction] Organiser lookup: " + filterProblem); return null; }

                string value = (_db.GetARow(_db.SqlExpr(
                    $"SELECT {organiserCol} FROM %<:DBOWNER>{view} WHERE {where}",
                    args.ToArray()))?[organiserCol]).ToStr().Trim();
                if (value.IsEmpty()) return null;

                // An email-shaped value IS the mailbox; anything else is an employee id to look up.
                officerId = value;
                if (value.Contains("@")) return value;

                string mail = _db.SqlExpr(
                    "SELECT TOP 1 EMAIL_ADDR FROM %<:DBOWNER>EMPE_PROFILE WHERE COMP_CODE = %s AND EMPE_ID = %s",
                    keys.ContainsKey("COMP_CODE") && !keys["COMP_CODE"].IsEmpty() ? keys["COMP_CODE"] : _compCode, value);
                return (_db.GetARow(mail)?["EMAIL_ADDR"]).ToStr().Trim();
            }
            catch (Exception ex)
            {
                Log("[ScreenAction] Organiser email lookup failed: " + ex.Message);
                return null;
            }
        }

        // One meeting per written slot, from the Officer's mailbox to the panel. Candidate names go
        // in the BODY, never the subject — subjects are visible to anyone who can see calendar
        // details. Failures are per-slot warnings; nothing here can undo the schedule write.
        private JObject SendScheduleInvites(Dictionary<string, string> keys, JObject stage, JArray writtenSlots, int intervalMinutes)
        {
            string officerEmail = ResolveOfficerEmail(keys, out string officerId);
            if (officerEmail.IsEmpty())
            {
                return new JObject
                {
                    ["Sent"] = 0,
                    ["Warning"] = "No invites were sent: the record's organiser" +
                                  (officerId.IsEmpty() ? " is not set" : $" ({officerId}) has no email address") +
                                  $". The schedule itself IS written. Tell the user to invite the {_calPolicy.AttendeeNoun} " +
                                  "manually, or fix the organiser's email and confirm the schedule again."
                };
            }

            // The SAME resolution the calendar used to check availability — see RecordPeople. Read
            // separately here, the two would drift apart the moment a second screen was configured,
            // and the failure is silent: times computed around one group, meetings sent to another.
            List<Attendee> people = RecordPeople.Resolve(_db, Binding(), _activeScrnId, keys, _compCode, out string peopleProblem);
            if (people == null)
            {
                return new JObject { ["Sent"] = 0, ["Warning"] = "No invites were sent: " + peopleProblem + " The schedule itself IS written." };
            }

            List<KeyValuePair<string, string>> attendees = people
                .Where(a => !a.Email.IsEmpty())
                .Select(a => new KeyValuePair<string, string>(a.Name, a.Email))
                .ToList();
            if (attendees.Count == 0)
            {
                return new JObject { ["Sent"] = 0, ["Warning"] = "No invites were sent: nobody who must attend has an email address. The schedule itself IS written." };
            }

            int sent = 0;
            var failures = new JArray();
            foreach (JObject slot in writtenSlots.OfType<JObject>())
            {
                DateTime start;
                if (!DateTime.TryParse(slot["Slot"].ToStr(), out start)) continue;
                DateTime end = start.AddMinutes(intervalMinutes);

                // Person names stay in the BODY, never the subject — subjects are visible to
                // anyone who can see calendar details. The nouns come from the agent's calendar
                // settings, so a training agent's invites do not say "interview".
                string eventNoun = _calPolicy.EventNoun;
                string subject = $"{Cap(eventNoun)} — {start:dd MMM yyyy, HH:mm}";
                string bodyText =
                    $"{Cap(eventNoun)} slot booked via the scheduling assistant.\r\n\r\n" +
                    $"For: {slot["Name"].ToStr()}\r\n" +
                    $"Time: {start:dd MMM yyyy HH:mm} - {end:HH:mm} ({_calPolicy.TimeZoneName})\r\n" +
                    (keys.ContainsKey("RUN_NO") && !keys["RUN_NO"].IsEmpty()
                        ? $"Reference No: {keys["RUN_NO"]}\r\n" : "") +
                    $"\r\nIf this {eventNoun} is re-scheduled, this meeting must be updated or cancelled by the organiser.";

                // Sync-over-async via Task.Run to stay off the request's synchronization context —
                // blocking on SendAsync directly can deadlock under classic ASP.NET.
                string problem = System.Threading.Tasks.Task.Run(
                    () => CalendarPlugin.CreateInviteAsync(officerEmail, subject, bodyText, start, end, attendees,
                                                           _calPolicy.TimeZoneName)
                ).GetAwaiter().GetResult();

                if (problem == null) sent++;
                else failures.Add(new JObject { ["Slot"] = slot["Slot"].ToStr(), ["Error"] = problem });
            }

            var invites = new JObject
            {
                ["Sent"] = sent,
                ["From"] = officerEmail + " (the record's organiser)",
                ["To"] = string.Join(", ", attendees.Select(a => a.Key))
            };
            if (failures.Count > 0)
            {
                invites["Failed"] = failures;
                invites["Warning"] = "Some invites failed — the schedule itself IS written; tell the user which slots need manual invites.";
            }
            if (sent > 0)
            {
                invites["Note"] = "If the schedule is changed later, the earlier meetings must be updated or cancelled " +
                                  "by the organiser in Outlook — new confirms send new invites, they do not clean up old ones.";
            }
            return invites;
        }

        // ===================== named field updates =====================
        // The general tool — the plugin's original point: the USER names a field and gives its new
        // value ("set the venue to Blk 5"), so unlike the two computed flows there is nothing for
        // the agent to know beyond guardrails. The admin's ticked list (fields WITHOUT a note in
        // the Screen Action settings) is the permission boundary; the write itself goes through
        // ScreenUpdate — the same editability-checked, platform-proc, verify-by-re-read engine the
        // schedule flow proved in production. Header fields only; grid rows are a later slice.

        [KernelFunction]
        [Description("Propose updating one or more HEADER fields of the record the user has open, to values the USER " +
                     "gave. WRITES NOTHING — it returns an old→new summary you MUST show the user for approval; after " +
                     "an explicit yes, call ConfirmAction. 'fieldValuesJson' is a JSON object of FIELD_ID to new value, " +
                     "e.g. {\"VENUE_ADDR\":\"Blk 5 Ang Mo Kio\"}. Use ONLY fields the user named (or unmistakably " +
                     "meant) and values they gave — never invent either. Only fields ticked in the agent's Screen " +
                     "Action settings are editable this way. Statuses and schedules are NEVER set this way — " +
                     "they have their own flows.")]
        public string ProposeFieldUpdate(string fieldValuesJson)
        {
            Log($"[ScreenAction] ProposeFieldUpdate on '{_activeScrnId}' ({(fieldValuesJson ?? "").Length} chars).");

            if (_activeScrnId.IsEmpty())
            {
                return Error("The user does not have a record screen open, so there is nothing to update.");
            }

            JObject changes;
            try { changes = JObject.Parse(fieldValuesJson ?? ""); }
            catch { return Error("The field values could not be read. Pass a JSON object of FIELD_ID to new value."); }
            if (changes.Count == 0)
            {
                return Error("No fields were given. Pass at least one FIELD_ID with its new value.");
            }

            var binding = Binding();
            if (binding == null || binding.Fields.Count == 0)
            {
                string extra = binding != null && !binding.Problem.IsEmpty() ? " Config problem: " + binding.Problem : "";
                return Error($"Field updates are not set up for screen '{_activeScrnId}': the agent's Screen Action " +
                             "settings must list this screen and tick the fields the AI may edit (fields without a " +
                             "note)." + extra + " Tell the user this change cannot be made from chat here; do not guess.");
            }

            // The ticked list is the permission boundary the admin drew — a field not on it cannot
            // be reached however the request is phrased. Note-bound fields (status, schedule) are
            // deliberately NOT on this list; their flows own them.
            var denied = changes.Properties().Select(p => p.Name)
                .Where(f => !binding.Fields.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
            if (denied.Count > 0)
            {
                return Error($"These fields are not on this screen's editable list: {string.Join(", ", denied)}. " +
                             $"The fields that CAN be edited here are: {string.Join(", ", binding.Fields)}. " +
                             "Statuses and schedules have their own flows and are never edited this way. " +
                             "Tell the user plainly; do not retry with a different field name.");
            }

            if (!HasUpdateRights(_activeScrnId, out _))
            {
                return Error("You do not have access to change records on this screen.");
            }

            // Read the record NOW: proves it exists, the fields are real and editable, and captures
            // the OLD values — the summary the user approves and the drift baseline the confirm
            // re-checks. Same editability rule as the write engine, applied early so a doomed
            // proposal is refused before the user is ever asked to approve it.
            EpfScreenService svc;
            EPF_SCRN screen;
            try
            {
                svc = ScreenService();
                screen = svc.GetScreen(_activeScrnId, 0, true).FirstOrDefault();
            }
            catch (Exception ex) { return Error($"Screen '{_activeScrnId}' could not be loaded ({ex.Message})."); }
            if (screen == null) return Error($"Screen '{_activeScrnId}' was not found.");

            var keys = ActiveScreenKeyValues();
            var param = new Dictionary<string, object>();
            foreach (string k in screen.FIELD_KEYS.ToStr().Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                if (!keys.ContainsKey(k) || keys[k].IsEmpty())
                {
                    return Error("The record open on screen could not be identified from its keys. Nothing has been staged.");
                }
                param[k] = keys[k];
            }

            JObject current;
            try
            {
                JArray rows = svc.FetchData(_activeScrnId, param);
                current = rows != null && rows.Count == 1 ? (JObject)rows[0] : null;
            }
            catch (Exception ex) { return Error($"The record could not be read ({ex.Message})."); }
            if (current == null)
            {
                return Error("The record was not found (or its keys matched more than one). Nothing has been staged.");
            }

            var summary = new JArray();
            var oldVals = new JObject();
            foreach (var prop in changes.Properties())
            {
                var fld = screen.FIELDS?.FirstOrDefault(f => string.Equals(f.FIELD_ID, prop.Name, StringComparison.OrdinalIgnoreCase));
                string attr = fld?.FIELD_ATTR.ToStr() ?? "";
                bool editable = attr.Length > (int)ScreenMode.Update && attr[(int)ScreenMode.Update] == 'E';
                if (fld == null || !editable)
                {
                    return Error($"Field '{prop.Name}' is not an editable field of this screen, so nothing was staged.");
                }
                oldVals[prop.Name] = current[prop.Name];
                summary.Add(new JObject
                {
                    ["Field"] = prop.Name,
                    ["Old"] = current[prop.Name].ToStr(),
                    ["New"] = prop.Value.ToStr()
                });
            }

            PendingAnswersJson = new JObject
            {
                ["_status"] = "ready",
                ["_fieldUpdate"] = new JObject
                {
                    ["ScrnId"] = _activeScrnId,
                    ["Keys"] = JObject.FromObject(keys),   // guards against confirm on a different record
                    ["Changes"] = changes,
                    ["Old"] = oldVals
                }
            }.ToString(Formatting.None);

            Log($"[ScreenAction] Field update staged: {changes.Count} field(s) on '{_activeScrnId}'.");

            return new JObject
            {
                ["Status"] = "PROPOSED — nothing has been written yet",
                ["Fields"] = summary,
                ["Instruction"] = "Show the user every field with its old and new value and ask them to confirm. " +
                                  "Only if they explicitly agree, call ConfirmAction (no arguments). " +
                                  "IMPORTANT: if the user's LATEST message already clearly agreed to exactly this " +
                                  "change, call ConfirmAction NOW — do not show the summary twice."
            }.ToString();
        }

        // Applies a staged field update. Reached only through ConfirmAction.
        private string ConfirmFieldUpdate(JObject stage)
        {
            Log("[ScreenAction] ConfirmFieldUpdate called.");

            if (_stageConsumedThisTurn)
            {
                return Error("The proposed change was already processed this turn — do not confirm again. Report the previous result.");
            }
            _stageConsumedThisTurn = true;

            if (!string.Equals(stage["ScrnId"].ToStr(), _activeScrnId, StringComparison.OrdinalIgnoreCase))
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error("The proposed field update belongs to a different screen than the one now open. " +
                             "Nothing has been changed — propose it again on the right record.");
            }
            string staleProblem = StagedRecordMismatch(stage);
            if (staleProblem != null)
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error(staleProblem);
            }

            if (!HasUpdateRights(_activeScrnId, out _))
            {
                return Error("You do not have access to change records on this screen. Nothing has been changed.");
            }

            JObject changes = stage["Changes"] as JObject ?? new JObject();
            JObject oldVals = stage["Old"] as JObject ?? new JObject();
            if (changes.Count == 0)
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error("The staged update carries no fields. Propose it again.");
            }

            // The permission boundary is re-checked AT THE WRITE, not only at propose — an
            // instruction-level check would be advice; this one is a guarantee.
            var binding = Binding();
            var denied = changes.Properties().Select(p => p.Name)
                .Where(f => binding == null || !binding.Fields.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
            if (denied.Count > 0)
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error($"These fields are not on this screen's editable list: {string.Join(", ", denied)}. Nothing has been changed.");
            }

            // Drift check — the user approved OLD→NEW; if OLD moved meanwhile, write nothing.
            EpfScreenService svc;
            EPF_SCRN screen;
            try
            {
                svc = ScreenService();
                screen = svc.GetScreen(_activeScrnId, 0, true).FirstOrDefault();
            }
            catch (Exception ex) { return Error($"Screen '{_activeScrnId}' could not be loaded ({ex.Message}). Nothing has been changed."); }
            if (screen == null) return Error($"Screen '{_activeScrnId}' was not found. Nothing has been changed.");

            var keys = ActiveScreenKeyValues();
            var param = new Dictionary<string, object>();
            foreach (string k in screen.FIELD_KEYS.ToStr().Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                if (!keys.ContainsKey(k) || keys[k].IsEmpty())
                {
                    return Error("The record open on screen could not be identified. Nothing has been changed.");
                }
                param[k] = keys[k];
            }

            JObject now;
            try
            {
                JArray rows = svc.FetchData(_activeScrnId, param);
                now = rows != null && rows.Count == 1 ? (JObject)rows[0] : null;
            }
            catch (Exception ex) { return Error($"The record could not be re-read ({ex.Message}). Nothing has been changed."); }
            if (now == null)
            {
                StageCleared = true; PendingAnswersJson = null;
                return Error("The record could not be found any more. Nothing has been changed.");
            }

            var drifted = new List<string>();
            foreach (var prop in oldVals.Properties())
            {
                if (!ValuesMatch(now[prop.Name], prop.Value))
                {
                    drifted.Add($"{prop.Name} — was '{prop.Value.ToStr()}' when the user saw the summary, is now '{now[prop.Name].ToStr()}'");
                }
            }
            if (drifted.Count > 0)
            {
                StageCleared = true; PendingAnswersJson = null;
                Log($"[ScreenAction] Field-update drift refused: {drifted.Count} field(s) changed since propose.");
                return Error("The record changed since the summary the user approved, so NOTHING has been written: " +
                             string.Join("; ", drifted) + ". Somebody else may have updated it. " +
                             "Tell the user exactly this, then propose the change again against the current values.");
            }

            // The proven engine: editability re-checked, full-row read-modify-write through the
            // platform's own save (module validations run), verified by re-reading afterwards.
            string problem = ScreenUpdate(_activeScrnId, keys, changes);
            StageCleared = true;            // one shot, whatever happens next
            PendingAnswersJson = null;
            RecordChangedScrnId = _activeScrnId;

            if (problem != null)
            {
                Log("[ScreenAction] Field update FAILED: " + problem);
                return Error("The update could not be written (" + problem + "). Nothing may have changed — tell the user to check the screen.");
            }

            Log($"[ScreenAction] ConfirmFieldUpdate -> DONE, {changes.Count} field(s) written.");
            return new JObject
            {
                ["Status"] = "DONE",
                ["Written"] = new JArray(changes.Properties().Select(p => (JToken)new JObject
                {
                    ["Field"] = p.Name,
                    ["Value"] = p.Value.ToStr()
                })),
                ["TellUser"] = "Report exactly which fields were written — they were verified by re-reading the record. " +
                               "Remind the user to submit on the screen themselves."
            }.ToString();
        }

        // Null when the staged payload's record keys match the record now open; otherwise a
        // user-relayable reason. A stage without keys (pre-upgrade or tampered) always mismatches.
        private string StagedRecordMismatch(JObject stage)
        {
            JObject stagedKeys = stage["Keys"] as JObject;
            if (stagedKeys == null)
            {
                return "The proposed change carries no record identity (it predates this version). " +
                       "Nothing has been changed — propose it again on the record you want.";
            }
            var current = ActiveScreenKeyValues();
            foreach (var prop in stagedKeys.Properties())
            {
                string now = current.ContainsKey(prop.Name) ? current[prop.Name] : "";
                if (!string.Equals(prop.Value.ToStr().Trim(), now.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return "The proposed change belongs to a DIFFERENT record than the one now open " +
                           $"(staged {prop.Name}={prop.Value.ToStr()}, current {prop.Name}={now}). " +
                           "Nothing has been changed — go back to that record, or propose again on this one.";
                }
            }
            return null;
        }

        // ---------------------------------------------------------------- shared plumbing

        private EpfScreenService ScreenService()
        {
            if (_scrnService == null)
            {
                _scrnService = new EpfScreenService(new SessionState
                {
                    UserID = _userId,
                    CompCode = _compCode
                });
            }
            return _scrnService;
        }

        // The screen-action twin of the form plugin's insert-rights guard. Nothing is inserted here —
        // existing rows are changed — so the permission demanded is Select + UPDATE on the screen's
        // module, mirroring the real screens' EpfScreen/Update endpoints. Fail closed.
        private bool HasUpdateRights(string scrnId, out string moduleId)
        {
            moduleId = "";
            try
            {
                var svc = ScreenService();
                moduleId = svc.GetScreenModuleId(scrnId).ToStr().ToUpper();
                if (moduleId.IsEmpty()) return true;   // unguarded on the real endpoints too
                string rights = svc.GetRights(moduleId).ToStr();
                return rights.Contains("S") && rights.Contains("U");
            }
            catch (Exception ex)
            {
                Log($"[ScreenAction] Update-rights check failed for screen {scrnId}: {ex.Message} — denying access.");
                return false;   // fail closed
            }
        }

        // KEYS/PARAM off the EpfScreen URL, paired positionally. COMP_CODE is forced to the session's
        // so a swapped value in the URL cannot reach another company's record.
        private Dictionary<string, string> ActiveScreenKeyValues()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] names = _activeScrnKeys.Split(',');
            string[] values = _activeScrnParam.Split(',');
            for (int i = 0; i < names.Length && i < values.Length; i++)
            {
                string name = names[i].Trim();
                if (name.Length == 0 || map.ContainsKey(name)) continue;
                string val = values[i].Replace("%comma%", ",");
                if (string.Equals(name, "COMP_CODE", StringComparison.OrdinalIgnoreCase) && !_compCode.IsEmpty())
                {
                    val = _compCode;
                }
                map[name] = val;
            }
            return map;
        }
    }

    // ===================== the "notes" config: per-screen field bindings =====================
    // The agent builder's Screen Action settings: the admin picks a screen, ticks its fields, and
    // writes a short plain-English NOTE against the ones the tools must locate on their own — which
    // column is the status, where the schedule's start date goes. Stored on the agent's
    // SCREEN_ACTION row: the screen picker writes {"scrnId":...} into PLUGIN_PARAMS, and the field
    // list lives in RSRV_CHAR_4 as either one object or an array of them:
    //   { "scrnId": "...", "fields": [ "VENUE_ADDR", { "field": "ITVW_STS", "note": "status" } ] }
    // A field WITHOUT a note is a plain editable field (the permission list for the future
    // update-by-name tool). A field WITH a note is resolved to one of a fixed set of ROLES the code
    // understands — the roles are the features' own questions (a status action cannot exist without
    // "which column is the status"), so the ROLE LIST lives in code while every ANSWER lives in
    // config. Common phrasings resolve deterministically right here; anything else is handed ONCE
    // to the model (AzureOpenAIService.ResolveScreenFieldBindingsAsync) and the result cached, so
    // runtime behaviour is fixed. An unresolved or duplicated role stays UNBOUND — and every
    // consumer refuses rather than guesses.
    public class ScreenFieldBinding
    {
        public string ScrnId = "";

        // Ticked fields with no role note: editable by name at the user's own ask. Parsed and
        // carried now; consumed when the update-by-name tool lands.
        public List<string> Fields = new List<string>();

        // Role bindings resolved from the notes. Null/empty = not declared for this screen.
        public string StatusField;
        public string StartDateField;
        public string StartTimeField;
        public string SlotDateField;          // each row's own date (e.g. an applicant's interview date)
        public string SlotTimeField;
        public string IntervalDaysField;      // optional: where a schedule's interval is stored
        public string IntervalHoursField;
        public string IntervalMinutesField;
        public string DisplayNameField;       // optional: the human name shown for a row in summaries

        // ---- who must be free (the calendar's first question) ----
        // WHERE the people are. Either a GRID's field id (a list of attendees) or a plain header
        // field naming ONE person. Which of the two it is comes from the screen's own designer
        // metadata — the ticked field either IS an EDITGRID or it is not — so the code checks a
        // fact rather than inferring a shape.
        //
        // This is DECLARED and never searched for. Hunting for "the grid with an email column"
        // was tried and rejected: on training screens the only such grid is the workflow ROUTING
        // grid, so the tool would have read the approvers' calendars and invited the people who
        // sign the form — one candidate, every guard satisfied, confidently wrong.
        public string AttendeesField;
        public string AttendeeEmailField;     // the mailbox column on that source
        public string AttendeeIdField;        // employee id, when the source carries no mailbox
        public string AttendeeNameField;      // optional: how each attendee is named back to the user
        public string AttendeeRoleField;      // optional: designation, shown when naming a blocker

        // Who SENDS the invites: the header column naming the organiser (an employee id, or an
        // email address outright). Un-noted, the schedule flow falls back to the historical
        // OFFICER_ID column, so existing agents keep working with no new note.
        public string OrganiserField;

        // Noted fields the deterministic table could not place — the model pass takes these.
        // Anything still here after that pass resolves to NOTHING (the consumers refuse).
        public Dictionary<string, string> UnresolvedNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Human-readable configuration trouble (bad names, duplicate roles), surfaced in refusals.
        public string Problem;

        internal string Describe()
            => $"{ScrnId}: sts={StatusField ?? "-"} start={StartDateField ?? "-"}/{StartTimeField ?? "-"} " +
               $"slot={SlotDateField ?? "-"}/{SlotTimeField ?? "-"} name={DisplayNameField ?? "-"} " +
               $"who={AttendeesField ?? "-"}({AttendeeEmailField ?? "-"}/{AttendeeIdField ?? "-"}/" +
               $"{AttendeeNameField ?? "-"}/{AttendeeRoleField ?? "-"}) org={OrganiserField ?? "-"} " +
               $"fields={Fields.Count} unresolved={UnresolvedNotes.Count}" +
               (Problem.IsEmpty() ? "" : " PROBLEM: " + Problem);
    }

    public static class ScreenFieldConfig
    {
        // The fixed role vocabulary, keyed by normalized note text (lowercase alphanumerics only).
        // Deliberately small: it covers the phrasings the builder suggests; anything else goes to
        // the model once. Both passes funnel through AssignRole, so the duplicate rule is one place.
        private static readonly Dictionary<string, string> NotePhrases = BuildPhrases();

        private static Dictionary<string, string> BuildPhrases()
        {
            var map = new Dictionary<string, string>();
            Action<string, string[]> add = (role, phrases) => { foreach (string p in phrases) map[p] = role; };

            add("status", new[] { "status", "interviewstatus", "rowstatus", "applicantstatus", "candidatestatus",
                "statuscolumn", "statusfield", "statusofeachrow", "statusofeachapplicant" });
            add("startdate", new[] { "startdate", "interviewstartdate", "datetheinterviewsstart", "scheduledstartdate",
                "startdateoftheinterviews", "schedulestartdate" });
            add("starttime", new[] { "starttime", "interviewstarttime", "timetheinterviewsstart", "scheduledstarttime",
                "starttimeoftheinterviews", "schedulestarttime" });
            add("slotdate", new[] { "applicantdate", "slotdate", "interviewdate", "applicantinterviewdate",
                "eachapplicantsinterviewdate", "perapplicantdate", "candidateinterviewdate", "rowinterviewdate",
                "eachapplicantsdate" });
            add("slottime", new[] { "applicanttime", "slottime", "interviewtime", "applicantinterviewtime",
                "eachapplicantsinterviewtime", "perapplicanttime", "candidateinterviewtime", "rowinterviewtime",
                "eachapplicantstime" });
            add("intervaldays", new[] { "intervaldays", "intervalday", "interviewintervaldays" });
            add("intervalhours", new[] { "intervalhours", "intervalhour", "interviewintervalhours" });
            add("intervalminutes", new[] { "intervalminutes", "intervalminute", "intervalmins", "intervalmin",
                "interviewintervalminutes", "minutesperapplicant",
                // A single duration column binds via this note alone — the day/hour fields are
                // optional in the composition, so these everyday words must resolve here.
                "duration", "durationminutes", "durationmins", "meetingduration", "meetinglength" });
            add("displayname", new[] { "name", "applicantname", "candidatename", "displayname", "rowname",
                "personname", "employeename" });

            // Who must be free. The phrasings deliberately all say ATTEND — a note that mentions
            // only an email or a name is NOT accepted here, because on this platform the columns
            // that look like people are just as often approvers, recipients or audit stamps.
            add("attendees", new[] { "attendees", "attendeelist", "whoattends", "whomustattend",
                "peoplewhomustattend", "thesepeoplemustattend", "whoisattending", "whoattendsthis",
                "panel", "thepanel", "selectionpanel", "interviewpanel", "whoisinterviewing",
                "peoplewhosecalendarsmatter", "whosecalendarstocheck",
                "whosecalendars", "attendeegrid", "interviewers", "theinterviewers" });
            add("attendeeemail", new[] { "attendeeemail", "attendeesemail", "panelemail", "panelistemail",
                "intervieweremail", "interviewersemail", "emailoftheattendees", "attendeeemailaddress",
                "attendeemailbox", "mailboxoftheattendees", "panelemailaddress" });
            add("attendeeid", new[] { "attendeeid", "attendeeemployeeid", "attendeeempid", "panelemployeeid",
                "employeeidoftheattendees", "attendeestaffid", "panelstaffid" });
            add("attendeename", new[] { "attendeename", "attendeesname", "panelname", "panelistname",
                "nameoftheattendees", "interviewername", "interviewersname" });
            add("attendeerole", new[] { "attendeerole", "panelrole", "panelistrole", "roleoftheattendees",
                "attendeedesignation", "paneldesignation" });

            // Who SENDS the invites (the meetings live in this person's mailbox).
            add("organiser", new[] { "organiser", "organizer", "meetingorganiser", "meetingorganizer",
                "invitesender", "whosendstheinvites", "organiserid", "organizerid", "theorganiser" });
            return map;
        }

        // Bumped whenever a ROLE or a PHRASE above changes. It rides in the binding cache key, so a
        // vocabulary edit invalidates previously cached resolutions by itself. Without it the key
        // hashes only the admin's config text, and a change here would be picked up purely by
        // accident, whenever the app pool next recycled.
        public const string VocabVersion = "v3";

        private static string Normalize(string s)
            => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");

        // The role a note resolves to without the model, or null for "hand it to the model pass".
        public static string RoleForNote(string note)
        {
            string key = Normalize(note);
            string role;
            return key.Length > 0 && NotePhrases.TryGetValue(key, out role) ? role : null;
        }

        // Places a field into a role slot. Role names arrive from the phrase table or from the
        // model ("start_date" ~ "startdate" — normalization absorbs the difference). First writer
        // wins; a second DIFFERENT field for the same role is recorded as a problem, never applied.
        public static void AssignRole(ScreenFieldBinding b, string role, string field)
        {
            if (b == null || string.IsNullOrWhiteSpace(field)) return;
            string slot = Normalize(role);

            string existing;
            switch (slot)
            {
                case "status": existing = b.StatusField; break;
                case "startdate": existing = b.StartDateField; break;
                case "starttime": existing = b.StartTimeField; break;
                case "slotdate": existing = b.SlotDateField; break;
                case "slottime": existing = b.SlotTimeField; break;
                case "intervaldays": existing = b.IntervalDaysField; break;
                case "intervalhours": existing = b.IntervalHoursField; break;
                case "intervalminutes": existing = b.IntervalMinutesField; break;
                case "displayname": existing = b.DisplayNameField; break;
                case "attendees": existing = b.AttendeesField; break;
                case "attendeeemail": existing = b.AttendeeEmailField; break;
                case "attendeeid": existing = b.AttendeeIdField; break;
                case "attendeename": existing = b.AttendeeNameField; break;
                case "attendeerole": existing = b.AttendeeRoleField; break;
                case "organiser": existing = b.OrganiserField; break;
                default: return;   // not a role the code understands — leave unbound
            }

            if (!string.IsNullOrEmpty(existing))
            {
                if (!existing.Equals(field, StringComparison.OrdinalIgnoreCase))
                {
                    b.Problem = ((b.Problem ?? "") + $" two fields are noted as the {slot} ('{existing}' and '{field}') — fix the notes so only one carries it;").Trim();
                    // AMBIGUOUS -> UNBIND. Keeping the first would silently pick one of two
                    // candidate columns, which is exactly the guess this design exists to prevent
                    // (on this very data the two status-shaped columns are ITVW_STS and OFER_STS —
                    // picking the wrong one writes a real column and reports success). Unbound, the
                    // consumers' existing "not configured" refusal fires by itself, and the Problem
                    // text tells the admin which notes to fix.
                    SetSlot(b, slot, null);
                }
                return;
            }

            SetSlot(b, slot, field);
        }

        private static void SetSlot(ScreenFieldBinding b, string slot, string field)
        {
            switch (slot)
            {
                case "status": b.StatusField = field; break;
                case "startdate": b.StartDateField = field; break;
                case "starttime": b.StartTimeField = field; break;
                case "slotdate": b.SlotDateField = field; break;
                case "slottime": b.SlotTimeField = field; break;
                case "intervaldays": b.IntervalDaysField = field; break;
                case "intervalhours": b.IntervalHoursField = field; break;
                case "intervalminutes": b.IntervalMinutesField = field; break;
                case "displayname": b.DisplayNameField = field; break;
                case "attendees": b.AttendeesField = field; break;
                case "attendeeemail": b.AttendeeEmailField = field; break;
                case "attendeeid": b.AttendeeIdField = field; break;
                case "attendeename": b.AttendeeNameField = field; break;
                case "attendeerole": b.AttendeeRoleField = field; break;
                case "organiser": b.OrganiserField = field; break;
            }
        }

        // ---- the direct form: roles named outright, no notes ----
        // FILTER_HINT on an agent row can carry the settings as plain JSON, keyed by ROLE instead of
        // by field-with-a-note:
        //   {"scrnId":"...","attendees":"MIGRATE_SEL_PANEL_GRID","attendeeEmail":"EMAIL_ADDR",
        //    "attendeeName":"EMPE_NAME","startDate":"START_DATE"}
        // Two reasons it exists alongside the notes: the notes box is rewritten wholesale whenever
        // the agent form is saved, and typing a role outright skips the phrase matching entirely.
        //
        // It is not a second code path. Each key is rewritten to the canonical note for its role and
        // folded into the same config the notes produce, so SafeName, the duplicate-role rule and
        // every refusal behave identically whichever way a screen was set up.
        private static readonly Dictionary<string, string> DirectKeys = BuildDirectKeys();

        private static Dictionary<string, string> BuildDirectKeys()
        {
            var map = new Dictionary<string, string>();
            Action<string, string[]> add = (note, keys) => { foreach (string k in keys) map[Normalize(k)] = note; };

            add("who must attend", new[] { "attendees", "attendee", "who", "whoattends", "attendeelist", "attendeegrid", "panel" });
            add("attendee email", new[] { "attendeeEmail", "email", "panelEmail" });
            add("attendee id", new[] { "attendeeId", "empId", "employeeId" });
            add("attendee name", new[] { "attendeeName", "panelName" });
            add("attendee role", new[] { "attendeeRole", "panelRole" });
            add("start date", new[] { "startDate" });
            add("start time", new[] { "startTime" });
            add("interval days", new[] { "intervalDays" });
            add("interval hours", new[] { "intervalHours" });
            add("interval minutes", new[] { "intervalMinutes", "intervalMins", "minutesEach" });
            add("applicant date", new[] { "slotDate", "rowDate" });
            add("applicant time", new[] { "slotTime", "rowTime" });
            add("status", new[] { "status", "statusField" });
            add("applicant name", new[] { "displayName", "rowName" });
            add("organiser", new[] { "organiser", "organizer", "inviteSender" });
            return map;
        }

        // Folds a direct-JSON row into the notes config, returning the combined fields JSON.
        // Anything unparseable is returned as a config PROBLEM rather than thrown away silently —
        // a typo in this box must be visible, not just ineffective.
        public static string MergeDirect(string fieldsJson, string directJson, string defaultScrnId)
        {
            if (string.IsNullOrWhiteSpace(directJson)) return fieldsJson;

            JObject direct;
            try { direct = JObject.Parse(directJson.Trim()); }
            catch (Exception ex)
            {
                // A typo here has to be VISIBLE. Not dropped — the feature would simply not work,
                // with nothing saying why. And not allowed to sink the whole config either, or a
                // slip in this box would disable settings that were typed correctly elsewhere. So
                // it rides along as a stated problem, which every refusal already prints.
                return MergeEntry(fieldsJson, new JObject
                {
                    ["scrnId"] = defaultScrnId ?? "",
                    ["problem"] = "the settings typed in FILTER_HINT are not valid JSON (" + ex.Message + ")",
                    ["fields"] = new JArray()
                });
            }

            string scrn = direct["scrnId"].ToStr().Trim();
            if (scrn.Length == 0) scrn = defaultScrnId ?? "";

            var fields = new JArray();
            foreach (JProperty p in direct.Properties())
            {
                string key = Normalize(p.Name);
                if (key == Normalize("scrnId")) continue;

                // A bare list of editable field names, same meaning as an unnoted tick.
                if (key == Normalize("fields") && p.Value is JArray plain)
                {
                    foreach (JToken t in plain) fields.Add(t.ToStr().Trim());
                    continue;
                }

                string note;
                if (!DirectKeys.TryGetValue(key, out note)) continue;   // unknown key -> unbound, never guessed
                string field = p.Value.ToStr().Trim();
                if (field.Length == 0) continue;

                fields.Add(new JObject { ["field"] = field, ["note"] = note });
            }
            if (fields.Count == 0) return fieldsJson;

            return MergeEntry(fieldsJson, new JObject { ["scrnId"] = scrn, ["fields"] = fields });
        }

        // Appends one entry to whatever the other settings box holds. Deliberately ADDITIVE: a
        // config that already works must never be replaced by one typed somewhere else. Parse keeps
        // the FIRST field to claim a role, so where both boxes answer the same question the existing
        // one wins and the newcomer is ignored rather than silently taking over.
        private static string MergeEntry(string fieldsJson, JObject entry)
        {
            if (string.IsNullOrWhiteSpace(fieldsJson)) return entry.ToString(Formatting.None);

            JToken existing;
            try { existing = JToken.Parse(fieldsJson); }
            catch { return fieldsJson; }        // leave a broken box to report its own error

            JArray all = existing is JArray arr ? arr : new JArray { existing };
            all.Add(entry);
            return all.ToString(Formatting.None);
        }

        // RSRV_CHAR_4 (one object or an array) + PLUGIN_PARAMS (fallback scrnId) -> bindings.
        // Never throws: config trouble comes back as a binding with Problem set, so refusals can
        // say exactly what to fix instead of the feature silently vanishing.
        public static List<ScreenFieldBinding> Parse(string pluginParamsJson, string fieldsJson)
        {
            if (string.IsNullOrWhiteSpace(fieldsJson)) return null;

            string defaultScrn = "";
            try
            {
                if (!string.IsNullOrWhiteSpace(pluginParamsJson))
                {
                    defaultScrn = (JObject.Parse(pluginParamsJson)?["scrnId"]).ToStr().Trim();
                }
            }
            catch { /* the picker's cell is display-shaped JSON; a broken one just loses the fallback */ }

            JToken root;
            try { root = JToken.Parse(fieldsJson); }
            catch (Exception ex)
            {
                return new List<ScreenFieldBinding>
                {
                    new ScreenFieldBinding
                    {
                        ScrnId = defaultScrn,
                        Problem = "the Screen Action field settings are not valid JSON (" + ex.Message + ")"
                    }
                };
            }

            var entries = root is JArray arr ? arr.OfType<JObject>().ToList()
                        : root is JObject one ? new List<JObject> { one }
                        : new List<JObject>();

            var result = new List<ScreenFieldBinding>();
            foreach (JObject entry in entries)
            {
                string scrn = entry["scrnId"].ToStr().Trim();
                if (scrn.Length == 0) scrn = defaultScrn;

                // ONE screen means ONE set of settings, however many entries describe it. The
                // consumers look a screen up by name and take the first match, so a second entry
                // for the same screen would never be reached — its roles simply absent, with the
                // settings visibly present in the box. Roles still go to the first claimant, so
                // where two entries answer the same question the earlier one wins.
                var b = result.FirstOrDefault(x => string.Equals(x.ScrnId, scrn, StringComparison.OrdinalIgnoreCase));
                if (b == null)
                {
                    b = new ScreenFieldBinding { ScrnId = scrn };
                    result.Add(b);
                }

                // A trouble the merge already knew about (see MergeDirect) — carried through so the
                // refusals can say which settings box is at fault.
                string stated = entry["problem"].ToStr().Trim();
                if (stated.Length > 0) b.Problem = ((b.Problem ?? "") + " " + stated).Trim();

                foreach (JToken item in entry["fields"] as JArray ?? new JArray())
                {
                    string field, note;
                    var o = item as JObject;
                    if (o != null)
                    {
                        field = o["field"].ToStr().Trim();
                        note = o["note"].ToStr().Trim();
                    }
                    else
                    {
                        field = item.ToStr().Trim();
                        note = "";
                    }

                    // Field names end up inside SQL column lists — only plain identifiers are usable.
                    if (!Regex.IsMatch(field, @"^[A-Za-z0-9_]{1,128}$"))
                    {
                        if (field.Length > 0)
                        {
                            b.Problem = ((b.Problem ?? "") + $" '{field}' is not a usable field name;").Trim();
                        }
                        continue;
                    }

                    if (note.Length == 0)
                    {
                        if (!b.Fields.Contains(field, StringComparer.OrdinalIgnoreCase)) b.Fields.Add(field);
                        continue;
                    }

                    string role = RoleForNote(note);
                    if (role != null) AssignRole(b, role, field);
                    else b.UnresolvedNotes[field] = note;
                }
                // b is already in result — added when the screen was first seen, so that a later
                // entry for the same screen adds to it rather than becoming an unreachable copy.
            }
            return result;
        }
    }

    // ===================== who must be free =====================
    // ONE answer to "whose calendars matter for the record on screen", because two features depend
    // on it: the calendar checks these people's availability, and the invites are sent to these
    // same people. Answered separately in two places, they would eventually disagree — availability
    // computed against one group, meetings delivered to another — and nothing would report an error.
    //
    // Nothing here searches for the people. The admin's note points at the source; this reads it.

    public class Attendee
    {
        public string Name;
        public string Email;
        public string Role;
        public string Problem;                  // set when this one person has no reachable mailbox
    }

    public static class RecordPeople
    {
        private static bool Safe(string s)
            => !string.IsNullOrEmpty(s) && Regex.IsMatch(s, @"^[A-Za-z0-9_]{1,128}$");

        // BASE_VIEW + FIELD_KEYS, straight from the designer's own definition. Deliberately plain
        // SQL: building an EpfScreenService from a plugin's session-less DBHelper reaches
        // UpdateCacheVersion() through the repository constructor and dereferences a null session —
        // and that call sits behind a "stamp older than three minutes" check, so it survives every
        // local test and then fails in production on a timer.
        private static JObject ScreenRow(DBHelper db, string scrnId)
            => !Safe(scrnId) ? null : db.GetARow(db.SqlExpr(
                "SELECT BASE_VIEW, FIELD_KEYS FROM %<:DBOWNER>SV_EPF_SCRN WHERE SCRN_ID = %s", scrnId));

        private static List<string> ViewColumns(DBHelper db, string view)
            => !Safe(view) ? new List<string>()
                : (db.GetRows(db.SqlExpr(
                       "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = %s", view)) ?? new JArray())
                  .OfType<JObject>().Select(r => r["COLUMN_NAME"].ToStr().Trim()).ToList();

        // The record filter, from the screen's OWN declared keys rather than a compiled-in set —
        // recruitment's five-key shape covers under a tenth of this database's screens.
        //
        // Two rules that must not be relaxed:
        //  * COMP_CODE is always forced from the session when the view has that column, whether or
        //    not the screen lists it as a key. The key values arrive from the browser's URL, so a
        //    screen keyed on something else must still never be readable across companies.
        //  * An empty filter is a REFUSAL, never an unfiltered SELECT. Nineteen screens in this
        //    database declare no keys at all, and "read every row of every record" must not be
        //    something this code can be talked into.
        public static string BuildKeyFilter(DBHelper db, string keysCsv, Dictionary<string, string> keys,
                                        string compCode, List<string> viewCols, out string where, out List<object> args)
        {
            where = "";
            args = new List<object>();
            var parts = new List<string>();
            bool compDone = false;

            foreach (string raw in (keysCsv ?? "").Split(','))
            {
                string name = raw.Trim();
                if (name.Length == 0) continue;
                if (!Safe(name)) return $"the screen declares an unusable key column ('{name}')";

                // A key the view does not have cannot be skipped. Dropping one WIDENS the filter,
                // and a wider filter returns other records' rows while looking like a clean answer:
                // lose SRL_NO here and every interview on the requisition comes back as this
                // record's own people. Refuse instead, and say which column is missing where.
                if (!viewCols.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    return $"the record is identified by '{name}', but the rows being read do not carry that " +
                           "column, so they cannot be narrowed to this record";
                }

                bool isComp = string.Equals(name, "COMP_CODE", StringComparison.OrdinalIgnoreCase);
                string value = isComp && !compCode.IsEmpty()
                    ? compCode
                    : (keys.ContainsKey(name) ? keys[name] : null);
                if (string.IsNullOrWhiteSpace(value))
                {
                    return $"the record on screen is missing its '{name}' value, so the right rows cannot be identified";
                }

                parts.Add(name + " = %s");
                args.Add(value);
                if (isComp) compDone = true;
            }

            if (!compDone && !compCode.IsEmpty() &&
                viewCols.Contains("COMP_CODE", StringComparer.OrdinalIgnoreCase))
            {
                parts.Add("COMP_CODE = %s");
                args.Add(compCode);
            }

            if (parts.Count == 0)
            {
                return "the screen does not declare which columns identify one record, so its people cannot be read safely";
            }
            where = string.Join(" AND ", parts);
            return null;
        }

        // Reads the people the admin pointed at. `scrnId` is the screen the user has open.
        public static List<Attendee> Resolve(DBHelper db, ScreenFieldBinding cfg, string scrnId,
                                             Dictionary<string, string> keys, string compCode, out string problem)
        {
            problem = null;
            compCode = compCode ?? "";

            if (cfg == null || !Safe(cfg.AttendeesField))
            {
                problem = $"nothing on screen '{scrnId}' is marked as the people who must attend. In the agent's " +
                          "Screen Action settings, tick the grid that holds them (or the field naming the person) " +
                          "and note it \"who must attend\"" +
                          (cfg != null && !cfg.Problem.IsEmpty() ? ". Config problem: " + cfg.Problem : "");
                return null;
            }

            JObject host = ScreenRow(db, scrnId);
            if (host == null) { problem = $"screen '{scrnId}' is not defined in this database"; return null; }

            // Is the ticked thing a grid, or a field on this screen? The designer already knows —
            // asking it is a lookup, not a guess about shape.
            JObject noted = db.GetARow(db.SqlExpr(
                "SELECT CTRL_TYPE, CTRL_PROP_0 FROM %<:DBOWNER>SV_EPF_SCRN_FIELDS " +
                "WHERE SCRN_ID = %s AND FIELD_ID = %s", scrnId, cfg.AttendeesField));
            if (noted == null)
            {
                problem = $"screen '{scrnId}' has no field called '{cfg.AttendeesField}' — the note marking who must " +
                          "attend points at something that is not on this screen.";
                return null;
            }

            string sourceScrn = scrnId;
            bool fromGrid = string.Equals(noted["CTRL_TYPE"].ToStr().Trim(), "EDITGRID", StringComparison.OrdinalIgnoreCase);
            if (fromGrid)
            {
                Match m = Regex.Match(noted["CTRL_PROP_0"].ToStr(), @"<ScreenId>(.*?)</ScreenId>", RegexOptions.Singleline);
                sourceScrn = m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : "";
                if (!Safe(sourceScrn))
                {
                    problem = $"the grid '{cfg.AttendeesField}' on screen '{scrnId}' does not open a detail screen, " +
                              "so the people in it cannot be read.";
                    return null;
                }
            }

            JObject src = fromGrid ? ScreenRow(db, sourceScrn) : host;
            if (src == null) { problem = $"screen '{sourceScrn}' is not defined in this database"; return null; }

            string view = src["BASE_VIEW"].ToStr().Trim();
            if (!Safe(view))
            {
                problem = $"screen '{sourceScrn}' has no usable base view, so the people on it cannot be read.";
                return null;
            }

            List<string> cols = ViewColumns(db, view);
            if (cols.Count == 0) { problem = $"'{view}' does not exist in this database."; return null; }

            // Which columns to read. On a grid the noted email/name/role columns live on the detail
            // view; with a single header field, that field itself carries the person.
            string emailCol = Safe(cfg.AttendeeEmailField) ? cfg.AttendeeEmailField : null;
            string idCol = Safe(cfg.AttendeeIdField) ? cfg.AttendeeIdField : null;
            string nameCol = Safe(cfg.AttendeeNameField) ? cfg.AttendeeNameField : null;
            string roleCol = Safe(cfg.AttendeeRoleField) ? cfg.AttendeeRoleField : null;
            if (!fromGrid && emailCol == null && idCol == null) idCol = cfg.AttendeesField;

            var wanted = new[] { emailCol, idCol, nameCol, roleCol }.Where(c => c != null).ToList();
            var absent = wanted.Where(c => !cols.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
            if (absent.Count > 0)
            {
                // Do not let this degrade into "there are no attendees" — say which column is wrong.
                problem = $"the people on screen '{sourceScrn}' are read from '{view}', which has no column " +
                          $"{string.Join(" or ", absent.Select(a => "'" + a + "'"))}. Check the notes name columns that " +
                          "are actually on the grid holding the attendees.";
                return null;
            }
            if (emailCol == null && idCol == null)
            {
                problem = $"nothing tells the tool how to reach the attendees on screen '{sourceScrn}'. Note the " +
                          "column holding their email address as \"attendee email\", or the one holding their " +
                          "employee id as \"attendee id\".";
                return null;
            }

            // The grid's rows belong to the record on screen, so the HOST screen's keys filter them.
            // (A grid's own <ScreenKeys> tag looks like a parent-key list but is not one — the
            // platform reads it positionally against <TargetKeys> to map parent columns onto child
            // ones. Used as a filter it silently drops keys and returns other records' rows.)
            string filterProblem = BuildKeyFilter(db, host["FIELD_KEYS"].ToStr(), keys, compCode, cols,
                                             out string where, out List<object> args);
            if (filterProblem != null) { problem = filterProblem; return null; }

            var people = new List<Attendee>();
            try
            {
                // Keep the record's own order where the view is numbered — the same order the user
                // sees in the grid, and the order the invites then follow.
                string order = cols.Contains("LINE_NO", StringComparer.OrdinalIgnoreCase) ? " ORDER BY LINE_NO" : "";
                string sql = db.SqlExpr(
                    $"SELECT {string.Join(", ", wanted)} FROM %<:DBOWNER>{view} WHERE {where}{order}", args.ToArray());
                foreach (JObject r in (db.GetRows(sql) ?? new JArray()).OfType<JObject>())
                {
                    string email = emailCol == null ? "" : r[emailCol].ToStr().Trim();
                    string empId = idCol == null ? "" : r[idCol].ToStr().Trim();
                    string name = nameCol == null ? "" : r[nameCol].ToStr().Trim();

                    // No address on the record itself: look the person up. Same join the schedule
                    // already uses to find the record's officer.
                    if (email.Length == 0 && empId.Length > 0)
                    {
                        JObject p = db.GetARow(db.SqlExpr(
                            "SELECT TOP 1 EMAIL_ADDR, EMPE_NAME FROM %<:DBOWNER>EMPE_PROFILE " +
                            "WHERE COMP_CODE = %s AND EMPE_ID = %s", compCode, empId));
                        email = (p?["EMAIL_ADDR"]).ToStr().Trim();
                        if (name.Length == 0) name = (p?["EMPE_NAME"]).ToStr().Trim();
                    }

                    if (name.Length == 0) name = empId.Length > 0 ? empId : (email.Length > 0 ? email : "(unnamed)");

                    people.Add(new Attendee
                    {
                        Name = name,
                        Email = email,
                        Role = roleCol == null ? "" : r[roleCol].ToStr().Trim(),
                        // A missing mailbox is ONE person's problem, never the whole call's: the rest
                        // of the group's availability is still worth knowing, as long as the answer
                        // says plainly whose diary was not consulted.
                        Problem = email.Length == 0 ? "no email address on record" : null
                    });
                }
            }
            catch (Exception ex)
            {
                problem = $"the people on screen '{sourceScrn}' could not be read ({ex.Message}).";
                return null;
            }

            if (people.Count == 0)
            {
                problem = fromGrid
                    ? "this record has nobody listed yet as having to attend — ask the user to pick them on the record first."
                    : $"this record's '{cfg.AttendeesField}' is empty, so there is nobody whose calendar to check.";
                return null;
            }
            return people;
        }

        // ---- the queue: the rows that each need a slot of their own ----
        // Declared by the SLOT fields, which the admin already notes so the schedule knows where
        // each row's date and time are written. The grid follows from them: the one whose detail
        // screen carries both. Where two grids could answer, that is a REFUSAL naming both — the
        // panel's own view here carries interview date and time columns, so first-match would be
        // one designer edit away from stamping slots onto the panelists.
        //
        // A queue is OPTIONAL. Plenty of screens book one thing for one group of people, with no
        // list to seat at all; there the answer is simply a single slot.

        public class QueueRow
        {
            public string LineNo;
            public string Name;
        }

        public static List<QueueRow> ResolveQueue(DBHelper db, ScreenFieldBinding cfg, string scrnId,
                                                  Dictionary<string, string> keys, string compCode,
                                                  out bool declared, out string problem)
        {
            problem = null;
            declared = cfg != null && Safe(cfg.SlotDateField) && Safe(cfg.SlotTimeField);
            if (!declared) return new List<QueueRow>();      // one booking, nothing to seat

            JObject host = ScreenRow(db, scrnId);
            if (host == null) { problem = $"screen '{scrnId}' is not defined in this database"; return null; }

            var matches = new List<KeyValuePair<string, string>>();   // grid field -> detail screen
            try
            {
                JArray grids = db.GetRows(db.SqlExpr(
                    "SELECT FIELD_ID, CTRL_PROP_0 FROM %<:DBOWNER>SV_EPF_SCRN_FIELDS " +
                    "WHERE SCRN_ID = %s AND CTRL_TYPE = 'EDITGRID' ORDER BY FIELD_ID", scrnId)) ?? new JArray();

                foreach (JObject g in grids.OfType<JObject>())
                {
                    Match m = Regex.Match(g["CTRL_PROP_0"].ToStr(), @"<ScreenId>(.*?)</ScreenId>", RegexOptions.Singleline);
                    string detail = m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : "";
                    if (!Safe(detail)) continue;

                    JObject n = db.GetARow(db.SqlExpr(
                        "SELECT COUNT(DISTINCT FIELD_ID) AS N FROM %<:DBOWNER>SV_EPF_SCRN_FIELDS " +
                        "WHERE SCRN_ID = %s AND FIELD_ID IN (%s, %s)", detail, cfg.SlotDateField, cfg.SlotTimeField));
                    if ((n?["N"]).ToInt() >= 2)
                    {
                        matches.Add(new KeyValuePair<string, string>(g["FIELD_ID"].ToStr().Trim(), detail));
                    }
                }
            }
            catch (Exception ex)
            {
                problem = $"the grids on screen '{scrnId}' could not be inspected ({ex.Message}).";
                return null;
            }

            if (matches.Count == 0)
            {
                problem = $"no grid on screen '{scrnId}' leads to a detail screen carrying both '{cfg.SlotDateField}' " +
                          $"and '{cfg.SlotTimeField}'. Check those notes name columns on the grid holding the rows " +
                          "that each need their own time.";
                return null;
            }
            if (matches.Count > 1)
            {
                problem = $"the rows needing a time cannot be identified on screen '{scrnId}': " +
                          $"{matches.Count} of its grids lead to detail screens carrying both '{cfg.SlotDateField}' " +
                          $"and '{cfg.SlotTimeField}' — " +
                          string.Join(", ", matches.Select(kv => kv.Key + " → " + kv.Value)) +
                          ". Nothing was read. Re-note those two roles against columns that exist on only one of them.";
                return null;
            }

            JObject src = ScreenRow(db, matches[0].Value);
            string view = (src?["BASE_VIEW"]).ToStr().Trim();
            if (!Safe(view))
            {
                problem = $"screen '{matches[0].Value}' has no usable base view, so its rows cannot be read.";
                return null;
            }

            List<string> cols = ViewColumns(db, view);
            if (cols.Count == 0) { problem = $"'{view}' does not exist in this database."; return null; }
            if (!cols.Contains("LINE_NO", StringComparer.OrdinalIgnoreCase))
            {
                // LINE_NO is how a staged slot is matched back to its row when the schedule is
                // written. Without it the two halves cannot agree which row is which.
                problem = $"the rows on '{view}' are not numbered by LINE_NO, so a time cannot be tied back to a " +
                          "particular row when the schedule is saved.";
                return null;
            }

            string nameCol = Safe(cfg.DisplayNameField) &&
                             cols.Contains(cfg.DisplayNameField, StringComparer.OrdinalIgnoreCase)
                             ? cfg.DisplayNameField : null;

            string filterProblem = BuildKeyFilter(db, host["FIELD_KEYS"].ToStr(), keys, compCode, cols,
                                             out string where, out List<object> args);
            if (filterProblem != null) { problem = filterProblem; return null; }

            var rows = new List<QueueRow>();
            try
            {
                string select = nameCol == null ? "LINE_NO" : "LINE_NO, " + nameCol;
                string sql = db.SqlExpr(
                    $"SELECT {select} FROM %<:DBOWNER>{view} WHERE {where} ORDER BY LINE_NO", args.ToArray());
                foreach (JObject r in (db.GetRows(sql) ?? new JArray()).OfType<JObject>())
                {
                    string line = r["LINE_NO"].ToStr().Trim();
                    string name = nameCol == null ? "" : r[nameCol].ToStr().Trim();
                    rows.Add(new QueueRow { LineNo = line, Name = name.Length > 0 ? name : "Row " + line });
                }
            }
            catch (Exception ex)
            {
                problem = $"the rows needing a time could not be read ({ex.Message}).";
                return null;
            }

            if (rows.Count == 0)
            {
                problem = "this record has no rows needing a time yet — ask the user to add them on the record first.";
                return null;
            }
            return rows;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Common;

namespace MecWise.Blazor.Api.Services.ChatApp.AIAdapters
{
    // ===================== AI form adapters ("actions") =====================
    // An adapter is a small server-side specialist for ONE screen family: it knows that module's
    // save recipe (auto values, validations, derived amounts) and performs it by calling the
    // module's OWN server functions through EpfScreenService.ExecFunction — the same dispatcher
    // the real screens use — so the rules stay in module-owned code and cannot drift.
    //
    // Discovery is by naming convention, so PLUGIN_PARAMS stays "screen IDs only":
    // for screen X the registry looks for class {X}_AI_ADAPTER. No adapter -> the plugin
    // behaves exactly as before (generic metadata-driven save). Adapter present -> ReviewForm
    // gains its Validate() findings and the save is routed through it.

    public interface IAIFormAdapter
    {
        // Returns a list of user-facing problem messages; empty = good to save.
        JArray Validate(JObject header, JArray lines);

        // Performs the module-correct save. Returns:
        //   { "Ok": bool, "Errors": [..], "RunNo": "...", "Keys": {COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO}, "SavedLines": n }
        JObject Save(JObject header, JArray lines);

        // Fields whose designer-metadata options are placeholders because the module computes the
        // real, per-employee list at runtime (e.g. treatment types by scheme+date). The plugin
        // suppresses designer options for these and calls GetFieldOptions instead.
        List<string> DynamicOptionFields { get; }

        // Fields the module fills or derives itself during the adapter's save (BO-stamped values,
        // computed amounts, GL codes). The plugin never asks the user for these and never lists
        // them as open optional fields.
        List<string> SystemManagedFields { get; }

        // The real options for one dynamic field, as [{value, label}]. stagedAnswers is the running
        // answers copy (may be empty) so the adapter can use context like the treatment date.
        JArray GetFieldOptions(string fieldKey, JObject stagedAnswers, string filter);
    }

    public static class AIFormAdapterRegistry
    {
        // v1: adapters are hosted in THIS assembly (they reach module code via ExecFunction, so no
        // compile-time reference to the module is needed). When a module team wants to own theirs,
        // this is the place to add a probe of the module's server assembly first.
        public static IAIFormAdapter Resolve(string scrnId, DBHelper db,
                                             string compCode, string userId, string empeId,
                                             Action<string> log = null)
        {
            if (string.IsNullOrWhiteSpace(scrnId) || db == null) return null;

            var t = typeof(AIFormAdapterRegistry).Assembly.GetType(
                typeof(AIFormAdapterRegistry).Namespace + "." + scrnId.Trim().ToUpper() + "_AI_ADAPTER",
                throwOnError: false, ignoreCase: true);

            if (t == null || !typeof(IAIFormAdapter).IsAssignableFrom(t)) return null;

            return (IAIFormAdapter)Activator.CreateInstance(t, db, compCode, userId, empeId, log);
        }
    }

    // ===================== Medical claim (CLM_TRNS_MEDICAL_BS_BLZ) =====================
    // Save recipe mirrors the real screen's own code paths (BO source reviewed 2026-07-22):
    //  - header: btnSave_OnClick -> ValidEntryAsync (GetNewRunNo) -> server SaveRec("I"),
    //    with the values ShowRecAsync stamps (FORM_TYPE=APPL, APP_ID, originator, CLM_SCHM...).
    //  - lines:  the module's OWN headless path, built for its Scan Receipt feature:
    //    GetOCRTreatType (scheme + treatment type for the date) -> InsertMedicalClmTmp ->
    //    CommonOCRClass.InsertMedicalClaim (validates, computes co-pay/allowable, inserts).
    //  - routing list: WorkflowServer.CommonFunctions.InsertRoutList (what WorkflowClient calls).
    public class CLM_TRNS_MEDICAL_BS_BLZ_AI_ADAPTER : IAIFormAdapter
    {
        const string ASM = "MecWise.HR.IndividualClaims.Server";
        const string HDR_CLS = "CLM_TRNS_MEDICAL_BS_BLZ";
        const string DETL_CLS = "CLM_TRNS_MEDICAL_DETL_BS_BLZ";
        const string OCR_CLS = "CommonOCRClass";
        const string CM_CLS = "CommonFunctions";
        const string WF_ASM = "MecWise.Blazor.Api.WorkflowServer";
        const string WF_CLS = "CommonFunctions";

        const string DOC_TYPE = "MED";
        const string DEPT_CODE = "HRW";
        const string APP_ID = "SDA_MED";

        private readonly DBHelper _db;
        private readonly SessionState _session;
        private readonly string _comp, _user, _empe;
        private readonly Action<string> _log;

        public CLM_TRNS_MEDICAL_BS_BLZ_AI_ADAPTER(DBHelper db, string compCode, string userId, string empeId,
                                                  Action<string> log = null)
        {
            _db = db;
            _comp = compCode;
            _user = userId;
            _empe = empeId;
            _log = log;
            _session = new SessionState { UserID = userId, CompCode = compCode, EmpeID = empeId };
        }

        private void L(string message) => _log?.Invoke("[FormAction:adapter] " + message);

        // Expected wiring failures (no HttpContext on the chat thread) are reported once per
        // adapter instance instead of flooding the log on every module call.
        private readonly HashSet<string> _wiringWarned = new HashSet<string>();
        private void WarnWiringOnce(string what, Exception ex)
        {
            if (_wiringWarned.Add(what))
            {
                L($"[warn] {what} unavailable on this thread (expected off-request): {ex.Message}");
            }
        }

        // Own dispatcher, wired like EpfScreenService.ExecFunction, for two reasons: (1) that
        // method rethrows with `throw ex.InnerException`, which RESETS the stack trace and made
        // failures inside module functions undiagnosable; here the true inner stack is logged.
        // (2) failures name their exact call site.
        private object Exec(string asm, string cls, string method, params object[] args)
        {
            L($"calling {cls}.{method}");

            var assembly = Assembly.Load(asm);
            var type = assembly.GetType(asm + "." + cls);
            if (type == null) throw new Exception($"Server class {asm}.{cls} was not found.");

            var mi = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                         .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
            if (mi == null) throw new Exception($"Server function {cls}.{method} with {args.Length} parameter(s) was not found.");

            var service = (ScreenService)Activator.CreateInstance(type);
            service.DB = _db;
            service.ClientSession = _session;
            // Optional helpers, wired best-effort: SignalRService's ctor reads
            // ApiSetting.WebsiteRootFolderAbsolutePath, which needs the web request context —
            // absent on the chat plugin's background thread (proven NRE 2026-07-23). The module
            // functions this adapter calls use DB/ClientSession only. Expected failures are
            // logged ONCE per adapter instance, not per call — they are noise, not signal.
            try { service.UtilFuncs = new UtilityFunctions(_session); } catch (Exception ex) { WarnWiringOnce("UtilFuncs", ex); }
            try { service.Printing = new PrintingService(_session); } catch (Exception ex) { WarnWiringOnce("Printing", ex); }
            try { service.SignalR = new SignalRService(_session); } catch (Exception ex) { WarnWiringOnce("SignalR", ex); }

            var pis = mi.GetParameters();
            for (int i = 0; i < pis.Length; i++)
            {
                var pt = pis[i].ParameterType;
                if (pt.BaseType != null && pt.BaseType.Name == "Enum")
                {
                    args[i] = Enum.ToObject(pt, args[i]);
                }
                else if (pt.Name == "JObject")
                {
                    args[i] = args[i] == null ? null : JObject.Parse(args[i].ToStr());
                }
                else if (pt.Name == "JArray")
                {
                    args[i] = args[i] == null ? null : JArray.Parse(args[i].ToStr());
                }
                else if (pt.Name == "JToken")
                {
                    args[i] = args[i] == null ? null : JToken.Parse(args[i].ToStr());
                }
                else if (pt.IsArray)
                {
                    args[i] = args[i] == null ? null : JsonConvert.DeserializeObject(args[i].ToString(), pt);
                }
                else
                {
                    args[i] = Convert.ChangeType(args[i], pt);
                }
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                object result = mi.Invoke(service, args);
                sw.Stop();
                // Slow module calls are the main hidden latency in a chat turn — surface them.
                if (sw.ElapsedMilliseconds > 2000)
                {
                    L($"[warn] SLOW call {cls}.{method}: {sw.ElapsedMilliseconds}ms");
                }
                return result;
            }
            catch (TargetInvocationException tie)
            {
                sw.Stop();
                L($"[error] FAILED inside {cls}.{method} after {sw.ElapsedMilliseconds}ms: {tie.InnerException}");
                throw new Exception($"{cls}.{method} failed: {tie.InnerException?.Message}", tie.InnerException);
            }
        }

        public JArray Validate(JObject header, JArray lines)
        {
            var errors = new JArray();

            // Same authorised-list check the screen's save button runs first.
            string validEmpe = Exec(ASM, HDR_CLS, "CheckValidEmpeID", _comp, _empe).ToStr();
            if (validEmpe.IsEmpty())
            {
                errors.Add("This employee is not listed in the authorised list for medical claims.");
                return errors;
            }

            if (lines == null || !lines.OfType<JObject>().Any())
            {
                errors.Add("At least one claim line item (receipt) is required.");
                return errors;
            }

            int i = 0;
            foreach (var line in lines.OfType<JObject>())
            {
                i++;
                if (!TryDate(line["TREAT_DATE"], out DateTime treatDate))
                {
                    errors.Add($"Line {i}: the treatment date is missing or not a valid date.");
                    continue;
                }

                string amt = line["CLM_AMT"].ToStr();
                if (amt.IsEmpty() || !double.TryParse(amt, NumberStyles.Any, CultureInfo.InvariantCulture, out double amtVal) || amtVal <= 0)
                {
                    errors.Add($"Line {i}: the medical expenses amount must be a number greater than zero.");
                }

                // The module's own line validation requires the clinic name (designer marks it
                // optional, so without this the user only finds out AFTER confirming the save).
                if (line["CLNC_NAME"].ToStr().IsEmpty())
                {
                    errors.Add($"Line {i}: the clinic name is required — it is usually printed on the receipt.");
                }

                // The module's own entitlement gate for a treatment date (also yields scheme + type).
                var treat = Exec(ASM, HDR_CLS, "GetOCRTreatType", _comp, _empe, treatDate) as JObject;
                if (treat == null)
                {
                    errors.Add($"Line {i}: no claim entitlement exists for treatment date {treatDate:dd/MM/yyyy}.");
                }

                // Duplicate receipt check, only when the customer has the preference on (as the screen does).
                string recptNo = line["RECPT_NO"].ToStr();
                if (!recptNo.IsEmpty()
                    && Exec(ASM, CM_CLS, "GetPreferValue", _comp, "CLM_TRNS_FBT_DUP").ToStr() == "Y")
                {
                    string dup = Exec(ASM, DETL_CLS, "ChkDuplicate", _comp, DOC_TYPE, DEPT_CODE, "", 0d,
                                      _empe, treatDate.ToString("dd/MM/yyyy"), recptNo).ToStr();
                    if (!dup.IsEmpty() && dup != "0")
                    {
                        errors.Add($"Line {i}: receipt no. {recptNo} has already been claimed (duplicate).");
                    }
                }
            }

            L($"Validate: {errors.Count} problem(s) for {lines.OfType<JObject>().Count()} line(s)" +
              (errors.Count > 0 ? " -> " + string.Join(" | ", errors.Select(e => e.ToStr())) : ""));
            return errors;
        }

        public JObject Save(JObject header, JArray lines)
        {
            var result = new JObject { ["Ok"] = false, ["Errors"] = new JArray() };
            var errors = (JArray)result["Errors"];

            var preErrors = Validate(header, lines);
            if (preErrors.Count > 0)
            {
                result["Errors"] = preErrors;
                return result;
            }

            // Employee display name (the OCR insert wants it, mirrors basWeb.GetEmpeDesc usage).
            string empeName = "";
            try
            {
                var desc = JObject.Parse(Exec(ASM, CM_CLS, "GetEmpeDesc", _comp, _empe).ToStr());
                empeName = desc["FAM_NAME"].ToStr();
                if (empeName.IsEmpty()) empeName = desc["EMPE_NAME"].ToStr();
            }
            catch (Exception) { /* cosmetic only */ }

            // Scheme comes from the module's entitlement setup for the (first) treatment date —
            // the field whose absence made agent-saved records crash the real screen.
            TryDate(lines.OfType<JObject>().First()["TREAT_DATE"], out DateTime firstDate);
            var firstTreat = Exec(ASM, HDR_CLS, "GetOCRTreatType", _comp, _empe, firstDate) as JObject;
            string clmSchm = firstTreat?["CLM_SCHM"].ToStr() ?? "";

            string runNo = Exec(ASM, CM_CLS, "GetNewRunNo", _comp, DOC_TYPE, DEPT_CODE).ToStr();
            if (runNo.IsEmpty())
            {
                errors.Add("A running number could not be generated for the claim.");
                return result;
            }

            // Header exactly as the screen would stamp it (ShowRecAsync/InitFields values).
            var now = DateTime.Now;
            var headerDs = new JObject
            {
                ["COMP_CODE"] = _comp,
                ["DOC_TYPE"] = DOC_TYPE,
                ["DEPT_CODE"] = DEPT_CODE,
                ["RUN_NO"] = runNo,
                ["TRNS_DATE"] = now,
                ["EMPE_ID"] = _empe,
                ["ORIGINATOR_ID"] = _empe,
                ["SUBMIT_BY"] = _empe,
                ["FORM_TYPE"] = "APPL",
                ["APP_ID"] = APP_ID,
                ["CLM_SCHM"] = clmSchm,
                ["CLM_DECL_STS"] = "N",
                ["CIRCULATE_STS"] = "0",
                ["CLM_AMT"] = 0,
                ["ALWD_CLM_AMT"] = 0,
                ["MED_SAVE_AMT"] = 0,
                ["CREA_BY"] = _user,
                ["CREA_DATE"] = now,
                ["USER_LOG"] = _user,
                ["TIME_LOG"] = now,
                ["CLM_REMK"] = header?["CLM_REMK"].ToStr(),
                ["PROJ_ID"] = header?["PROJ_ID"].ToStr(),
                ["PROJ_REF_NO"] = header?["PROJ_REF_NO"].ToStr(),
                ["PROJ_TITLE"] = header?["PROJ_TITLE"].ToStr(),
                ["PROJ_DESC"] = header?["PROJ_DESC"].ToStr(),
                ["TRVL_REQ_RUN_NO"] = header?["TRVL_REQ_RUN_NO"].ToStr()
            };

            bool headerOk = Exec(ASM, HDR_CLS, "SaveRec", headerDs.ToString(), "I", _user).ToBool();
            if (!headerOk)
            {
                errors.Add("The claim header could not be saved.");
                return result;
            }

            // Lines through the module's own headless insert (validates + computes amounts).
            int saved = 0, i = 0;
            foreach (var line in lines.OfType<JObject>())
            {
                i++;
                TryDate(line["TREAT_DATE"], out DateTime treatDate);
                var treat = Exec(ASM, HDR_CLS, "GetOCRTreatType", _comp, _empe, treatDate) as JObject;

                // Honour a user-given treatment type only if it is genuinely one of the allowed
                // codes for this employee/scheme/date; otherwise use the module's default.
                string treatType = treat?["CLM_TYPE"].ToStr() ?? "";
                string requested = line["TREAT_TYPE"].ToStr();
                if (!requested.IsEmpty() && AllowedTreatTypes(clmSchm, line, treatDate).Contains(requested, StringComparer.OrdinalIgnoreCase))
                {
                    treatType = requested;
                }
                // Transparency: a defaulted or overridden treatment type must be RELAYED, never
                // silent — the user should know what the claim was actually filed under.
                if (requested.IsEmpty() && !treatType.IsEmpty())
                {
                    errors.Add($"Note: line {i}'s treatment type was not chosen by the user, so the module's default for that date was used: \"{treatType}\".");
                }
                else if (!requested.IsEmpty() && !treatType.Equals(requested, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Note: line {i}'s requested treatment type \"{requested}\" is not allowed for that date — the module's default \"{treatType}\" was used instead.");
                }

                int srlNo = Exec(ASM, HDR_CLS, "GetNewSRLNo", _comp, DOC_TYPE, DEPT_CODE, runNo).ToInt();

                var data = new JObject
                {
                    ["clinic_name"] = line["CLNC_NAME"].ToStr(),
                    ["receipt_number"] = line["RECPT_NO"].ToStr(),
                    ["patient_id"] = line["PATIENT_ID"].ToStr().IsEmpty() ? _empe : line["PATIENT_ID"].ToStr(),
                    ["date_of_issue"] = treatDate.ToString("yyyy-MM-dd"),
                    ["total_bill_amount"] = line["CLM_AMT"].ToStr(),
                    ["field_key"] = "Medical",
                    ["comp_code"] = _comp,
                    ["doc_type"] = DOC_TYPE,
                    ["dept_code"] = DEPT_CODE,
                    ["run_no"] = runNo,
                    ["upld_file_name"] = $"AIPAL-{runNo}-{srlNo}",
                    ["srlNo"] = srlNo,
                    ["treatType"] = treatType,
                    ["claimScheme"] = clmSchm
                };

                try
                {
                    Exec(ASM, OCR_CLS, "InsertMedicalClmTmp", data);
                    var lineRes = Exec(ASM, OCR_CLS, "InsertMedicalClaim", data, _empe, empeName,
                                       line["MED_SAVE_AMT"].ToStr().IsEmpty() ? "0" : line["MED_SAVE_AMT"].ToStr()) as JObject;
                    if (lineRes != null && lineRes["bOK"].ToBool())
                    {
                        saved++;
                        L($"Save: line {i} OK (SRL_NO={srlNo}, treatType={treatType}, amount={line["CLM_AMT"].ToStr()})");
                    }
                    else
                    {
                        string msg = lineRes?["msg"].ToStr();
                        L($"[error] Save: line {i} REJECTED by InsertMedicalClaim (SRL_NO={srlNo}, treatType={treatType}): {(msg.IsEmpty() ? "(no message)" : msg)}");
                        errors.Add($"Line {i}: {(msg.IsEmpty() ? "the module rejected this claim line." : msg)}");
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"Line {i}: {ex.Message}");
                }
            }

            // Routing list, so Submit works on the real screen (what the screen does after save).
            try
            {
                Exec(WF_ASM, WF_CLS, "InsertRoutList", _comp, DOC_TYPE, DEPT_CODE, runNo,
                     "", "", "", _empe, APP_ID, "", _user);
            }
            catch (Exception)
            {
                errors.Add("Note: the approval routing list could not be prepared automatically — it may need to be set on the form before submitting.");
            }

            result["Ok"] = saved > 0;
            result["RunNo"] = runNo;
            result["SavedLines"] = saved;
            result["Keys"] = new JObject
            {
                ["COMP_CODE"] = _comp,
                ["DOC_TYPE"] = DOC_TYPE,
                ["DEPT_CODE"] = DEPT_CODE,
                ["RUN_NO"] = runNo
            };
            return result;
        }

        // TREAT_TYPE and PATIENT_ID options are computed per employee/scheme/date by the module
        // (FillTreatTypeCom / FillPatients) — the designer rows only carry "Option 1/2/3" fillers.
        public List<string> DynamicOptionFields => new List<string> { "TREAT_TYPE", "PATIENT_ID" };

        // Everything the screen's BO stamps or computes on its own (ShowRec/ValidEntry/OCR insert):
        // asking the user for these only creates noise — and worse, wrong answers.
        public List<string> SystemManagedFields => new List<string>
        {
            // header: stamped by ShowRecAsync / InitFields on the real screen, set by the adapter here
            "FORM_TYPE", "ORIGINATOR_ID", "SUBMIT_BY", "TRNS_DATE", "CLM_DECL_STS",
            // line: BO-derived at save (TRNS_TYPE=TREAT_TYPE, TRNS_DATE=now, names from patient pick)
            "TRNS_TYPE", "PATIENT_NAME", "EMPE_ID", "MEDI_CLM_STS", "CLNC_GRP", "DIV_CODE",
            // computed amounts/balances the entitlement engine produces
            "MSHL_REF_AMT", "MED_REF_AMT", "TOT_REF_AMT", "FMLY_EACH_CLM_BAL", "CLM_STS_REMK",
            // GL / coding values the module resolves itself (GetAccountCode etc.)
            "EXPS_CODE", "PROJ_ID_CODE", "PROJ_CODE", "COST_CTR", "FUND_CODE", "PAY_CTR_CODE",
            // insurer/host reference fields not part of a self-service claim
            "HOST_CODE", "HOST_REG_NUM"
        };

        public JArray GetFieldOptions(string fieldKey, JObject stagedAnswers, string filter)
        {
            // Context: the first collected line's treatment date (today when none yet), and the
            // scheme the module derives for that date.
            DateTime date = DateTime.Today;
            string patient = "";
            var firstLine = (stagedAnswers?["_lines"]?[DETL_CLS] as JArray)?.OfType<JObject>().FirstOrDefault();
            if (firstLine != null)
            {
                if (TryDate(firstLine["TREAT_DATE"], out DateTime d)) date = d;
                patient = firstLine["PATIENT_ID"].ToStr();
            }
            // The screen's BO passes an EMPTY patient for SELF and an id only for dependants
            // (GetTreatmentType: REL_CODE=="SELF" -> ""). Passing the employee's own id shrinks
            // the treatment list — that's what made "BELOW 65" valid one turn, invalid the next.
            if (patient.Equals(_empe, StringComparison.OrdinalIgnoreCase)) patient = "";
            var treat = Exec(ASM, HDR_CLS, "GetOCRTreatType", _comp, _empe, date) as JObject;
            string schm = treat?["CLM_SCHM"].ToStr() ?? "";

            string raw;
            if (fieldKey.Equals("TREAT_TYPE", StringComparison.OrdinalIgnoreCase))
            {
                raw = Exec(ASM, DETL_CLS, "FillTreatTypeCom", _comp, schm, _empe, patient, "MEDICAL", date).ToStr();
            }
            else if (fieldKey.Equals("PATIENT_ID", StringComparison.OrdinalIgnoreCase))
            {
                raw = Exec(ASM, DETL_CLS, "FillPatients", _empe, date, schm).ToStr();
            }
            else
            {
                return null;
            }

            // Empty option lists are a data signal worth flagging: usually no entitlement row
            // covers the treatment date, or the scheme setup is incomplete on this DB.
            // Both module functions return a flat array alternating [code, desc, code, desc, ...].
            var opts = new JArray();
            if (!raw.IsEmpty())
            {
                var arr = JArray.Parse(raw);
                for (int i = 0; i + 1 < arr.Count; i += 2)
                {
                    string v = arr[i].ToStr(), l = arr[i + 1].ToStr();
                    if (!string.IsNullOrEmpty(filter)
                        && v.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                        && l.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    opts.Add(new JObject { ["value"] = v, ["label"] = l });
                }
            }

            if (opts.Count == 0 && string.IsNullOrEmpty(filter))
            {
                L($"[warn] GetFieldOptions {fieldKey}: 0 options (date={date:yyyy-MM-dd}, scheme={(schm.IsEmpty() ? "(none)" : schm)}, patient={(patient.IsEmpty() ? "SELF" : patient)}) — likely no entitlement covers this date.");
            }
            else
            {
                L($"GetFieldOptions {fieldKey}: {opts.Count} option(s) (date={date:yyyy-MM-dd}, scheme={(schm.IsEmpty() ? "(none)" : schm)})");
            }
            return opts;
        }

        private List<string> AllowedTreatTypes(string clmSchm, JObject line, DateTime treatDate)
        {
            var allowed = new List<string>();
            try
            {
                string patient = line["PATIENT_ID"].ToStr();
                if (patient.Equals(_empe, StringComparison.OrdinalIgnoreCase)) patient = "";  // SELF -> empty, as the BO does
                string raw = Exec(ASM, DETL_CLS, "FillTreatTypeCom", _comp, clmSchm, _empe, patient, "MEDICAL", treatDate).ToStr();
                if (!raw.IsEmpty())
                {
                    var arr = JArray.Parse(raw);
                    for (int i = 0; i + 1 < arr.Count; i += 2) allowed.Add(arr[i].ToStr());
                }
            }
            catch (Exception) { }
            return allowed;
        }

        private static bool TryDate(JToken token, out DateTime value)
        {
            value = default;
            string s = token.ToStr();
            return !s.IsEmpty() && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }
    }
}

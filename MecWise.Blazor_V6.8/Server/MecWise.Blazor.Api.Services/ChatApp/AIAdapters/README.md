# AI Form Adapters ("actions")

How the AIPAL agent saves records into BO-heavy modules, and how to add support for a new one.

Code: [ClaimsMedicalAdapter.cs](ClaimsMedicalAdapter.cs) ·
Host plugin: [FormActionPlugin.cs](../AzureSearchPlugins/FormActionPlugin.cs)

---

## 1. The problem this solves

`FormActionPlugin` collects answers conversationally and saves them generically: it reads the
screen's designer metadata (`EPF_SCRN_FIELDS`) to build the question template, then calls
`EpfScreenService.Action(...)` → the screen's `BASE_PROC`. That works for screens whose rules live
in metadata or in the save proc.

It does **not** work for modules whose rules live in the client BO code-behind. The medical-claim
screen proved it decisively:

- the claim's `CLM_SCHM` (scheme) is stamped by the BO, not by the designer or the proc — so an
  agent-saved row had `CLM_SCHM = NULL`;
- opening that row on the real screen made the BO's `GetClaimDesc("")` throw a
  `NullReferenceException`, i.e. **the agent could create records the real screen could not open**;
- claim amounts (co-pay, allowable, MediSave) are computed in BO code, and `UP_CLM_TRNS_MEDICAL`
  trusts the client pipeline — it does not validate or compute anything.

Two directions were tried and rejected:

| Attempt | Why it was dropped |
| --- | --- |
| Extract the BO rules into a JSON `validation` block in `PLUGIN_PARAMS` | Rule *values* live in preference tables / entitlement engine per company+scheme+employee+date. Not statically extractable, and it duplicates module logic → guaranteed drift. |
| Prefill handoff (agent stages values, user finishes on the real screen) | Built and reverted 2026-07-22. It works, but it hands the user back a half-done form instead of finishing the job. |

**The settled answer:** a small server-side specialist per module family that performs the save by
calling **the module's own server functions** — the same code the real screen calls, through the
same dispatcher. The rules stay in module-owned code, so they cannot drift.

This is the standard "actions" pattern: one thin adapter per integration, generic engine underneath.

---

## 2. Architecture

```
chat turn
   │
   ▼
FormActionPlugin                       ← generic, frozen. Knows nothing about any module.
   │  ctor: AIFormAdapterRegistry.Resolve(scrnId)  →  adapter or null
   │
   ├── no adapter  ──►  generic metadata path (unchanged behaviour)
   │
   └── adapter     ──►  IAIFormAdapter
                             │  Exec(asm, class, method, args)   ← own reflection dispatcher
                             ▼
                        module's OWN server BO
                        (MecWise.HR.IndividualClaims.Server, WorkflowServer, …)
```

Three properties this buys us:

1. **Zero config.** Discovery is by naming convention, so `PLUGIN_PARAMS` stays screen-IDs-only.
2. **Zero drift.** Validation and amount computation are executed, not reimplemented.
3. **Zero blast radius.** No adapter → the plugin behaves exactly as it did before.

### Discovery by convention

`AIFormAdapterRegistry.Resolve` ([ClaimsMedicalAdapter.cs:53](ClaimsMedicalAdapter.cs#L53)) looks in
*this* assembly for a type named `{SCRN_ID}_AI_ADAPTER` (case-insensitive) implementing
`IAIFormAdapter`, and constructs it with `(db, compCode, userId, empeId, log)`.

So screen `CLM_TRNS_MEDICAL_BS_BLZ` → class `CLM_TRNS_MEDICAL_BS_BLZ_AI_ADAPTER`. Nothing to
register, no DI, no config row. Adding an adapter is: add a file, add the `<Compile>` entry, build.

Adapters are hosted in `MecWise.Blazor.Api.Services` (not in the module assemblies) because they
reach module code via `Assembly.Load` + reflection and need no compile-time reference. If a module
team later wants to own theirs, `Resolve` is the one place to add a probe of the module's own server
assembly first.

### The interface

`IAIFormAdapter` ([ClaimsMedicalAdapter.cs:24](ClaimsMedicalAdapter.cs#L24)) — five members, kept
deliberately small:

| Member | Purpose |
| --- | --- |
| `JArray Validate(header, lines)` | Run the module's own gates. Returns user-facing problem strings; empty = good to save. |
| `JObject Save(header, lines)` | Perform the module-correct save. Returns `{Ok, Errors, RunNo, Keys, SavedLines}`. |
| `List<string> DynamicOptionFields` | Fields whose designer options are placeholders because the module computes the real list at runtime. |
| `List<string> SystemManagedFields` | Fields the module fills/derives itself — never ask the user, never offer as optional. |
| `JArray GetFieldOptions(fieldKey, stagedAnswers, filter)` | The real options for one dynamic field, as `[{value, label}]`. |

`Keys` flows back out as the post-save deep link (`SavedFormUrl` → the agent's "take me to the
form" offer), so the user lands on the record they just created.

---

## 3. Where the plugin hooks in

Five touch points, all null-guarded. These were the last edits to `FormActionPlugin` — **it is now
treated as a frozen generic template. A new adapter must not require plugin changes; if it does,
that is a design smell to resolve in the adapter.**

| Plugin site | What happens |
| --- | --- |
| [ctor :241](../AzureSearchPlugins/FormActionPlugin.cs#L241) | `Resolve(_scrnId, …)`; logs `AI adapter active for {scrnId}`. Resolve failure is caught and falls back to the generic path. |
| [`ReviewForm` :349](../AzureSearchPlugins/FormActionPlugin.cs#L349) | After generic field validation passes, run `adapter.Validate(...)`. Problems return as `INCOMPLETE` with the stage kept `in_progress` — so business-rule failures surface **in the chat, before confirmation**, not as a failed save. |
| [`Save` :1353](../AzureSearchPlugins/FormActionPlugin.cs#L1353) | `_aiAdapter != null ? AdapterSave(normalized) : ScreenSave(normalized)`. |
| [`AskableFields` :1508](../AzureSearchPlugins/FormActionPlugin.cs#L1508) | Skip every `SystemManagedFields` entry → they are never asked and never offered as still-blank optionals. |
| [`ListFieldOptions` :794](../AzureSearchPlugins/FormActionPlugin.cs#L794) / [template :1571](../AzureSearchPlugins/FormActionPlugin.cs#L1571) / [normalize :1812](../AzureSearchPlugins/FormActionPlugin.cs#L1812) | For `DynamicOptionFields`: designer options are suppressed, the field carries a note telling the model to call `ListFieldOptions`, and typed values are normalised against the adapter's live list. |

Payload shaping into the adapter is done by two small helpers so adapters never see plugin
bookkeeping: [`AdapterHeader`](../AzureSearchPlugins/FormActionPlugin.cs#L1403) strips `_`-prefixed
keys from the header; [`AdapterLines`](../AzureSearchPlugins/FormActionPlugin.cs#L1415) flattens
`_lines[detailScrnId]` into one `JArray`, dropping `_` keys and blanks.

---

## 4. The claims adapter, walked through

`CLM_TRNS_MEDICAL_BS_BLZ_AI_ADAPTER` mirrors the real screen's own code paths (BO source reviewed
2026-07-22; method signatures dumped by reflection off the deployed DLL).

### 4.1 Its own dispatcher — and why not `EpfScreenService.ExecFunction`

`Exec(...)` ([:124](ClaimsMedicalAdapter.cs#L124)) is wired like the platform's
`EpfScreenService.ExecFunction`: `Assembly.Load` → `GetType` → `Activator.CreateInstance` as
`ScreenService` → set `DB` / `ClientSession` → coerce args to the target parameter types
(enums, `JObject`/`JArray`/`JToken`, arrays, primitives) → `Invoke`.

It is a local copy for two reasons found the hard way:

- **The platform version destroys diagnostics.** `ExecFunction` rethrows with
  `throw ex.InnerException`, which **resets the stack trace** — every failure inside a module
  function arrived anonymous. `Exec` logs the true inner exception and names the call site
  (`{cls}.{method} failed: …`). *(Worth reporting upstream; the fix there is
  `ExceptionDispatchInfo.Capture(...).Throw()`.)*
- **Optional helpers must be best-effort.** `SignalRService`'s ctor reads
  `ApiSetting.WebsiteRootFolderAbsolutePath`, which needs the web request context — **absent on the
  chat plugin's background thread**. This was the root cause of the original mystery NRE, and it
  also explains why the platform's own `ExecFunction` failed identically from chat. So
  `UtilFuncs` / `Printing` / `SignalR` are wired in `try/catch` and `DB` / `ClientSession`
  mandatorily; the module functions this adapter calls need only the latter two.

Two logging niceties: expected wiring failures are reported **once per adapter instance**
(`WarnWiringOnce`) instead of per call, and any module call over 2 s is logged as `SLOW` — module
calls are the main hidden latency in a chat turn.

### 4.2 `Validate` — the module's gates, run early

([:198](ClaimsMedicalAdapter.cs#L198)) In order:

1. `CheckValidEmpeID` — the same authorised-list check the screen's save button runs first.
2. At least one line item.
3. Per line: treatment date parseable; `CLM_AMT` numeric and > 0; `CLNC_NAME` present
   (*the module requires it at `InsertMedicalClaim` but the designer marks it optional — without
   this check the user only found out **after** confirming the save*).
4. `GetOCRTreatType(comp, empe, date)` — the module's entitlement gate. `null` ⇒ no entitlement
   covers that treatment date.
5. `ChkDuplicate` — duplicate receipt check, but **only when `GetPreferValue(comp, "CLM_TRNS_FBT_DUP") == "Y"`**, exactly as the screen conditions it.

### 4.3 `Save` — the recipe

([:265](ClaimsMedicalAdapter.cs#L265)) Re-runs `Validate` first (never trust the caller), then:

```
GetEmpeDesc                     → display name (cosmetic; FAM_NAME, fallback EMPE_NAME)
GetOCRTreatType(first date)     → CLM_SCHM  ← the field whose absence crashed the real screen
GetNewRunNo(comp, MED, HRW)     → RUN_NO
SaveRec(headerJson, "I", user)  → header, stamped exactly as ShowRecAsync/InitFields would
  per line:
    GetOCRTreatType(line date)  → default treatment type for that date
    GetNewSRLNo                 → line number
    InsertMedicalClmTmp(data)   ┐ the module's OWN headless line path, built for its
    InsertMedicalClaim(data,…)  ┘ Scan-Receipt OCR feature → validates, computes co-pay/
                                  allowable/MediSave, inserts. Returns {bOK, msg}.
InsertRoutList(...)             → approval routing list, so Submit works on the real screen
```

Constants are module facts, not configuration: `DOC_TYPE=MED`, `DEPT_CODE=HRW`,
`APP_ID=SDA_MED`, header stamps `FORM_TYPE=APPL`, `CLM_DECL_STS=N`, `CIRCULATE_STS=0` (**New —
saved, not submitted**; submitting stays a human action on the real screen).

Reusing `InsertMedicalClmTmp` + `InsertMedicalClaim` is the load-bearing decision here: the module
already had a *headless* insert path for its own OCR receipt-scan feature, so the agent gets the
module's real validation and money math for free.

**Transparency rule.** When a treatment type is defaulted (user gave none) or overridden (user's
value is not allowed for that date), the adapter appends a `Note: …` to `Errors` on an otherwise
successful save; `AdapterSave` relays these as warnings the model must tell the user. A claim must
never be filed under a code the user did not see. `InsertRoutList` failure degrades the same way —
a note, not a failed save.

### 4.4 `GetFieldOptions` — real per-employee lists

([:453](ClaimsMedicalAdapter.cs#L453)) `TREAT_TYPE` → `FillTreatTypeCom`, `PATIENT_ID` →
`FillPatients`. Context (treatment date, hence scheme) comes from the first staged line; both module
functions return a flat array alternating `[code, desc, code, desc, …]`.

The subtle bit: **`PATIENT_ID` must be empty for SELF.** The BO passes `""` for self and an id only
for dependants (`GetTreatmentType: REL_CODE=="SELF" → ""`). Passing the employee's own id shrinks
the returned list — that is what made a treatment type ("BELOW 65") look valid one turn and invalid
the next. Same rule is applied in `AllowedTreatTypes`.

An empty list with no filter is logged as a warning with date/scheme/patient, because it is nearly
always a data signal (no entitlement row covers the date, or incomplete scheme setup) rather than a
code bug.

### 4.5 `SystemManagedFields` — why the list is long

Every field the BO stamps or computes: header stamps, line BO-derived values (`TRNS_TYPE`,
`PATIENT_NAME`, `EMPE_ID`, `MEDI_CLM_STS`, …), entitlement-computed amounts and balances, GL/coding
values (`EXPS_CODE`, `COST_CTR`, `FUND_CODE`, …), insurer `HOST_*` fields.

Before this list existed the agent asked about ~40 optional fields it had no business asking about,
producing long "skip… skip… skip" marathons. Asking a user for a field the module overwrites is not
just noise — it invites wrong answers.

---

## 5. Adding an adapter for a new module

> **Follow [kit/ONBOARDING.md](kit/ONBOARDING.md)** — the step-by-step working checklist, including
> a Phase 0 that decides whether the module needs an adapter at all, the traps table, and a
> per-module worksheet. [kit/Dump-ModuleSignatures.ps1](kit/Dump-ModuleSignatures.ps1) automates
> the signature discovery in steps 1 and 4 below. The summary here is the shape; the kit is the
> procedure.

1. **Get the BO source** for the header and detail screens. Read `ValidEntryAsync` (the validation
   gate — each early `return false` + `ToastMessage` is one rule), `*_onchange` (computed fields),
   `InitFieldsAsync` (defaults for new records), and the `ScreenService` methods called via
   `ExecServerFuncAsync` (DB-backed checks). Ignore `AfterRenderAsync`/`LoadAsync`/`BTN_*_onclick`
   and `ShowRecAsync` display unpacking.
2. **Look for an existing headless path.** Modules with an OCR/import/bulk feature often already
   have one (claims: `CommonOCRClass`). Reusing it beats replaying the client pipeline by hand.
3. **Check whether the save proc validates.** If it trusts the BO (as `UP_CLM_TRNS_MEDICAL` and
   `UP_LEV_APLN` both do), the adapter *must* run the module's checks — nothing downstream will.
4. **Confirm signatures against the deployed DLL** by reflection before writing calls;
   `Exec` matches on name + parameter count.
5. **Write the class** as `{SCRN_ID}_AI_ADAPTER` in this folder, ctor
   `(DBHelper, string comp, string user, string empe, Action<string> log)`. Hardcode only the
   *recipe and wiring* — mirror the module's own constants; never hardcode data.
6. **Add the `<Compile Include="ChatApp\AIAdapters\...cs" />` entry** to
   `MecWise.Blazor.Api.Services.csproj` (this project uses explicit compile items).
7. **Set `PLUGIN_PARAMS`** on the module's `SV_AGENTIC_AI_DETL` `TOOLS` row to screen IDs only:
   `{"scrnId":"…","title":"…","details":[{"scrnId":"…","min":1}]}`.
8. **Deploy `MecWise.Blazor.Api.Services.dll`** only — server-side change, no client DLLs, no
   `_framework` cache bust.
9. **Test** with `MECWISE_ACTION_LOG=1` (restart the app pool), then verify the saved record opens
   and submits on the real screen.

### Design rules to hold the line on

- **Simple modules get no adapter.** Metadata-driven save already works; leave them alone.
- **One adapter per screen *family*,** not per screen — variants share a base where the recipe is
  the same shape.
- **Adapters hardcode recipe, never data.** Anything per-company/per-employee/per-date comes from
  the module at runtime.
- **Engine-validated modules (e.g. leave)** are not adapter candidates yet: `LEV_APLN_BLZ`'s
  validation is an orchestrator of ~20 server calls whose values live in preference tables and the
  leave engine. That needs the ordered `serverFunc` call-sequence design before any agent-save.

---

## 6. Operational notes

**Logging** is off by default because entries can carry personal data. `MECWISE_ACTION_LOG=1`
+ app-pool restart enables `[FormAction]` / `[FormAction:adapter]` lines into
`C:\Logs\DataSourcePlugin_yyyyMMdd.txt` (dir override `MECWISE_PLUGIN_LOG_DIR`). Sibling switches:
`MECWISE_SQL_LOG`, `MECWISE_RAG_LOGS`. *If you ever see "no adapter lines in the log", check this
variable first.*

**Errors on this install** also land in the `BLZ_ERROR_LOG` table (`ErrorLogToDB=true`), which is
usually faster to query than the file log.

**Guards inherited from the plugin** apply to the adapter path too: module-rights check
(`S`+`I` on the screen's module, fail-closed), the confirm gate (`ConfirmSaveForm` saves only the
server-staged payload and refuses anything not in `ready` status), and one save attempt per turn.

### Known limitations

- ⚠️ **Dependant claims silently save as SELF.** `CommonOCRClass.InsertMedicalClmTmp` hardcodes
  `PATIENT_ID = empeId`, and `UP_CLM_MED_VALIDATE_OCR` computes balances with
  `PATIENT_ID = @EMPE_ID`. This affects the real screen's Scan Receipt feature too — it is a module
  limitation, not an adapter bug. **Do not "fix" it by patching `PATIENT_ID` post-save via SQL:**
  the money math would stay self-based. A proper fix is dependant-aware math in the BO + proc, or an
  adapter guardrail that refuses dependant claims.
- **Treatment-date cutoff rules** are not enforced by the adapter (known gap).
- The model occasionally re-offers optional fields, and `FillFormFromDocument` declines while a
  reviewed form is mid-confirmation — LLM pacing, cosmetic.

---

## 7. History

| Date | Milestone |
| --- | --- |
| 2026-07-22 | Prefill handoff reverted; adapter direction chosen. v1 built: interface, registry, claims adapter. |
| 2026-07-23 | v2: own dispatcher (SignalR-NRE root cause found), dynamic options. **First successful save 09:32 — `RUN_NO=2607000017`, 1 line, 0 warnings.** v3: per-index line merge fix, `SystemManagedFields`. v4: SELF→`""` patient fix, `CLNC_NAME` required, `CLM_DECL_STS` system-managed. Architecture accepted; plugin frozen. |
| 2026-07-24 | Multi-line document prefill (`LINE<n>_<FIELD_ID>`, `_lineNo` addressing); dependant-claim limitation found and documented. |

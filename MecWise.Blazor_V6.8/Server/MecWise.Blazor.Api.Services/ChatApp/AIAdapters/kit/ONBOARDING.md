# Onboarding a module to the AI agent — working checklist

The procedure actually followed for medical claims (2026-07-22 → 07-24), written down so the next
module costs hours instead of days, and so the eventual generator has a spec to target.

Read [../README.md](../README.md) first for *why* adapters exist. This file is *how*.

**What actually cost the time on claims was not writing the adapter — it was discovery.** Reading
the BO, working out the save recipe *and its order*, dumping signatures off the deployed DLL,
finding which fields the BO stamps itself, and hitting the thread traps. The checklist is ordered
to front-load exactly those.

> ⚠️ **This is written from one module (claims).** Where a step reflects a claims-specific quirk
> rather than a platform truth it is marked **[n=1]**. When you onboard a module by hand against
> this list, note every place it was wrong or thin — that feedback is the point of doing #2 by hand
> before building any generator.

---

## Phase 0 — Does this module need an adapter at all?

Do this before anything else. The cheapest adapter is the one you don't write.

**An adapter is only justified when the module's rules live in BO code.** If the screen is
metadata-only, `FormActionPlugin`'s generic path already saves it correctly and an adapter is pure
liability.

### 0.1 Find the screens behind the menu items

Menu label → `SCRN_ID` is not always guessable, but the prefix convention helps: recruitment uses
initials (`REC_AJPU_*` = **A**pplicant **J**ob **P**rofile **U**pload, `REC_SCD_*` =
**S**hortlisting of **C**andidates by **D**ivision).

```sql
SELECT SCRN_ID, MDULE_ID, BASE_TBL, BASE_PROC, FORM_TYPE, FIELD_KEYS
FROM   SV_EPF_SCRN
WHERE  BASE_TBL LIKE '%<module table>%'
ORDER  BY SCRN_ID
```

Note `FORM_TYPE`: `BRWS` = a grid/browse (not a save target), `HDR` = an editable form.

### 0.2 Ask whether a BO is even wired

```sql
SELECT DISTINCT SCRN_ID, PROG_ID
FROM   EPF_SCRN_EVENTS
WHERE  SCRN_ID = '<SCRN_ID>' AND PROG_ID <> ''
```

- **Row returned** → `PROG_ID` is the *client* BO (`MecWise.X.Client.FOO`). Swap `.Client.` →
  `.Server.` for the server class. Continue to Phase 1.
- **No row** → no BO. The screen is metadata-driven, the generic path handles it, and you are
  probably done: set `PLUGIN_PARAMS` to screen IDs only (Phase 3.3) and test.

  Do not stop at the one screen, though: check its grid/detail siblings, because in this platform
  several screens commonly share one BO. Recruitment is the example — `REC_REQ_POS_DETL_PERM_BLZ`
  and `REC_ITW_POS_DETL_PERM_BLZ` both point at `RECRUIT_POS_DETL_BLZ`, while the `REC_AJPU_*` and
  `REC_SCD_*` screens carry no BO of their own.

`kit\Dump-ModuleSignatures.ps1 -Screen <SCRN_ID>` does 0.2 and Phase 1.2 in one go, and prints the
"no BO wired" verdict explicitly.

### 0.3 Does the save proc validate, or trust the BO?

Open `BASE_PROC` and look for validation/computation. If the proc merely writes what it is handed —
`UP_CLM_TRNS_MEDICAL` and `UP_LEV_APLN` both do — then **nothing downstream will catch a bad
payload and the adapter must run the module's own checks.** If the proc genuinely validates, the
generic path is safer than you think.

### 0.4 Stop-and-ask cases

- **Engine-validated modules (leave).** Rule *values* live in preference tables and the leave
  engine per company/scheme/employee/date. `LEV_APLN_BLZ.ValidEntryAsync` is an orchestrator of
  ~20 server calls. Not an adapter candidate until the ordered `serverFunc` call-sequence design
  exists. Do not improvise one.
- **The module writes money or entitlement.** Fine, but budget for the dependant-claims class of
  bug (see Phase 4.2).

---

## Phase 1 — Discovery

### 1.1 Get the BO source

Module BOs are **not** in this repo. Sources seen on this machine:

| Module | Path |
| --- | --- |
| Recruitment | `C:\MecWise.HR.Recruitment\` (`.Client` and `.Server`) |
| Declaration | `C:\MecWise.HR.Declaration\` |
| others | `C:\BO_code\`, or ask for the source; failing that, `ilspycmd` the deployed DLL |

Read, in this order, and ignore the rest:

| Read | Why |
| --- | --- |
| `ValidEntryAsync()` / `ValidCheck()` | **The** validation gate. Each early `return false` + `Session.ToastMessage(...)` is one rule. |
| `InitFieldsAsync()` | Defaults stamped on a new record. |
| `*_onchange()` handlers | Computed fields — the agent must compute these, never ask for them. |
| `ScreenService` methods called via `Session.ExecServerFuncAsync` | DB-backed checks; these are your adapter's call list. |
| `btnSave_OnClick` | The **order** of the recipe, which is the part you cannot infer from signatures. |

Ignore: `AfterRenderAsync`, `LoadAsync`, `BTN_*_onclick` (other than save), `ShowRecAsync`
display-unpacking, `Console.WriteLine`.

### 1.2 Dump the callable surface off the *deployed* DLL

```powershell
.\Dump-ModuleSignatures.ps1 -List                              # what modules exist
.\Dump-ModuleSignatures.ps1 -Screen REC_REQ_POS_DETL_PERM_BLZ  # screen -> BO -> signatures
.\Dump-ModuleSignatures.ps1 -Assembly MecWise.HR.Recruitment.Server -Out .\recruit-api.md
```

Reflect over the **deployed** bin, not your build output — what the running site has is what your
adapter will actually call. The script only reads metadata; it executes no module code.

Resolve every trap it reports before writing a single call (see [Traps](#traps)).

### 1.3 Look for an existing headless path — do this before designing anything

This is the highest-leverage question in the whole checklist. Modules with an OCR / import / bulk
-upload feature usually already have a **server-side path that saves without a UI**, and reusing it
gets you the module's real validation and money math for free.

Claims had `CommonOCRClass.InsertMedicalClmTmp` + `InsertMedicalClaim`, built for its Scan-Receipt
feature. Reusing them was the single load-bearing decision in that adapter. Search the dump for
`Ins*`, `Import*`, `Upload*`, `*Tmp`, `*OCR*`, `Batch*`.

### 1.4 Write the recipe down before writing code

Produce this table — it *is* the adapter design, and it is what the future generator must emit:

| # | Call (`class.method(args)`) | Why / what it returns | Order matters? |
| --- | --- | --- | --- |

Then answer, in writing:

- **Module constants** — `DOC_TYPE`, `DEPT_CODE`, `APP_ID`, form type, initial status. Mirror the
  module's own literals; these are module *facts*, not configuration.
- **BO-stamped fields** → `SystemManagedFields`. Be generous. Before claims had this list the agent
  asked about ~40 fields it had no business asking about, producing "skip… skip… skip" marathons.
  Asking for a field the module overwrites is worse than noise — it invites wrong answers.
- **Dynamic-option fields** → `DynamicOptionFields`. Designer options for these are placeholder junk
  ("Option 1/2/3"); the real list is computed at runtime per employee/date/scheme.
- **Required-but-not-marked-required fields.** Claims' `CLNC_NAME` is optional in the designer and
  mandatory at `InsertMedicalClaim` — without an adapter check the user only found out *after*
  confirming the save. Look for these deliberately; they are invisible from metadata.
- **Line counter: `LINE_NO` or `SRL_NO`?** Detail tables use either. Check real rows (both number
  10/20/30). Getting it wrong yields a bare "Error while saving record!".
- **Submit or not.** Save at `CIRCULATE_STS = 0` (New). Submitting stays a human action on the real
  screen — that is a deliberate strategy decision, not an oversight.

---

## Phase 2 — Write the adapter

1. **File**: `AIAdapters\{SCRN_ID}_AI_ADAPTER.cs`, class named exactly `{SCRN_ID}_AI_ADAPTER`
   implementing `IAIFormAdapter`, ctor `(DBHelper, string comp, string user, string empe,
   Action<string> log)`. Discovery is by convention — nothing to register.
2. **Add the `<Compile Include="ChatApp\AIAdapters\....cs" />` entry** to
   `MecWise.Blazor.Api.Services.csproj`. This project uses explicit compile items: **a new `.cs`
   silently does not build until it is listed.**
3. **Copy `Exec` from `ClaimsMedicalAdapter`** rather than calling
   `EpfScreenService.ExecFunction` — reasons under [Traps](#traps).
4. **`Validate` runs the module's gates in the real screen's order**, returning user-facing strings.
   These surface in chat *before* confirmation, which is the whole point.
5. **`Save` re-runs `Validate` first** — never trust the caller — then performs the recipe.
6. **Hardcode recipe and wiring only, never data.** Anything per-company / per-employee / per-date
   comes from the module at runtime.
7. **Transparency rule.** If the adapter defaults or overrides a value the user did not see, append
   a `Note: …` to `Errors` on an otherwise-successful save. A record must never be filed under a
   code the user never saw. Degradable side-effects (routing-list insert) become notes too, not
   failures.
8. **Do not touch `FormActionPlugin`.** It is a frozen generic template. If a new adapter seems to
   need a plugin change, that is a design smell to resolve inside the adapter.

---

## Phase 3 — Deploy and test

### 3.1 Deploy

Server-only change → copy **`MecWise.Blazor.Api.Services.dll`** to
`C:\LowCode\MecWiseHRV68_STD\MecWise.Blazor\APIServices\bin`. No client DLLs, no `_framework`, no
cache bust, no `CM_VERSION_LOG` bump.

⚠️ Copy **every** assembly your change touched. A new `Api.Services.dll` without a matching
`Entities.dll` gives `Agent/GetAgentResponse` → 500 with an empty body (JIT `MissingMethodException`
before the try/catch), which shows in chat as "(no response)".

### 3.2 Turn logging on

`MECWISE_ACTION_LOG=1`, then **restart the app pool** (read once at start-up). Output:
`C:\Logs\DataSourcePlugin_yyyyMMdd.txt`, lines tagged `[FormAction]` / `[FormAction:adapter]`.
Look for `AI adapter active for {scrnId}` — absent means the class name does not match the
convention. *If you ever see "no adapter lines in the log", check this variable first.*

Logging is off by default because entries can carry personal data. Turn it off after testing.

### 3.3 Point the agent at the screen

`SV_AGENTIC_AI_DETL` `TOOLS` row, `PLUGIN_PARAMS` = screen IDs only:

```json
{"scrnId":"<HEADER_SCRN_ID>","title":"<friendly name>","details":[{"scrnId":"<DETAIL_SCRN_ID>","min":1}]}
```

### 3.4 Test, in this order

1. Save one minimal record via chat. Watch the log for the call sequence.
2. **Open it on the real screen.** This is the acceptance test — claims proved the agent could
   create records the real screen could not open (`GetClaimDesc("")` → NRE on a NULL `CLM_SCHM`).
3. **Submit it on the real screen** — that exercises the routing list.
4. Dynamic option lists: are they real values, or designer placeholder junk?
5. Multi-line, then correct one line ("change line 2's amount") — line merging is address-based
   (`_lineNo`), and positional merging silently corrupted line 1 on claims.
6. Business-rule failure: feed something the module should reject, and check the message arrives in
   chat *before* confirmation rather than as a failed save.
7. Regression: an existing simple screen (Declaration) still saves.

Errors land in the **`BLZ_ERROR_LOG`** table (`ErrorLogToDB=true`), usually faster to query than the
file log:

```
sqlcmd -S "DESKTOP-9KCFIUQ\SQL2025" -d MecWiseHRV68_STD -E -C
```

### 3.5 Clean up

Delete the test records. Note the identifiers as you create them — claims accumulated a dozen
strays across three days of testing because nobody wrote them down at the time.

---

## Phase 4 — Record what you learned

### 4.1 Update the docs

Append a row to the history table in [../README.md](../README.md), and **add every new trap to this
file**. The checklist is only worth keeping if it absorbs each module's surprises.

### 4.2 Write down what you could not fix

Claims ships with a known limitation — dependant claims silently save as SELF, because
`InsertMedicalClmTmp` hardcodes `PATIENT_ID = empeId` and the validation proc computes balances the
same way. It affects the real screen's Scan Receipt too, so it is a module limitation, not an
adapter bug.

The rule that came out of it: **do not paper over a module limitation in the adapter.** Patching
`PATIENT_ID` post-save via SQL would have left the money math self-based — a wrong answer that looks
right. Document it, or refuse the case; don't half-fix it.

---

## Traps

Every one of these cost real time. Ordered by how expensive it was.

| Trap | Symptom | What to do |
| --- | --- | --- |
| **`SignalRService` ctor NRE off-request** | Anonymous NRE inside any module call from chat | Its ctor reads `ApiSetting.WebsiteRootFolderAbsolutePath`, which needs the web request context — absent on the chat plugin's background thread. Wire `DB` + `ClientSession` mandatorily; `UtilFuncs` / `Printing` / `SignalR` in `try/catch`. This also breaks the platform's own `ExecFunction` from chat. |
| **`ExecFunction` resets stack traces** | Every module failure looks anonymous | It rethrows with `throw ex.InnerException`. Use the adapter's own `Exec`, which logs the true inner exception and names the call site. *(Upstream fix would be `ExceptionDispatchInfo.Capture(...).Throw()` — worth reporting.)* |
| **`Exec` matches on name + parameter count** | Wrong overload called, silently | `FirstOrDefault` picks whichever reflection returns first. Real today: `LeaveApplication.HasHODRoutingList` and `CheckLeaveInDateRange` each have two same-arity overloads. The dumper flags these `AMBIGUOUS ARITY`. |
| **Client DLL deploys are invisible until `CM_VERSION_LOG` is bumped** | New code "does nothing", zero errors | `sw.js` caches `/_framework/` in CacheStorage; Ctrl+F5 does not evict it. Server-only adapter work avoids this entirely — one more reason to keep adapters server-side. **The version bump is Betsy's to do.** |
| **New `.cs` not in the csproj** | Code silently absent at runtime | Old-style project, explicit `<Compile>` items. |
| **Module BO classes are often `internal`** | You conclude the class isn't there | `GetTypes()` shows them; `GetExportedTypes()` would not. Internal types are reachable — `Assembly.GetType` returns them and `Activator.CreateInstance` constructs them in full trust, which is how the platform reaches them too. `RECRUIT_POS_DETL_BLZ` is internal. |
| **`AssemblyResolve` handler → `StackOverflowException`** | Reflection script dies, exit 253 | Don't add one. `Assembly.LoadFrom` already probes sibling DLLs in the same folder, which is all the deployed bin needs. |
| **`ref`/`out` parameters** | Can't be called at all | `Exec` coerces by value and cannot return them. Find another entry point. The dumper flags these. |
| **`static` methods** | "Method not found" | `Exec` looks up `Public\|Instance` only. The dumper lists statics separately. |
| **Optional parameters** | "Method not found" | Matching is on exact argument count — pass every one. |
| **Detail line counter** | Bare "Error while saving record!" | `SRL_NO` on some tables, `LINE_NO` on others. |
| **Header rows of line-numbered tables** | NOT NULL violation | Need `LINE_NO`/`SRL_NO` = 0. |
| **Designer options are placeholders** | Agent offers "Option 1/2/3" | Declare the field in `DynamicOptionFields` and serve the real list from the module. |
| **Context argument conventions** | List valid one turn, invalid the next | Claims: `PATIENT_ID` must be `""` for SELF and an id only for dependants. Mirror the BO's own argument shaping exactly. |

---

## Per-module worksheet

Copy this into the module's own note and fill it in. When the generator gets built, **this is its
output contract** — the mechanical rows it can produce, and the judgement rows it must draft and
flag for review.

```
Module:                     Onboarded by / date:
Menu items in scope:
Header SCRN_ID:             BASE_TBL:            BASE_PROC:
Detail SCRN_ID(s):          Line counter: LINE_NO | SRL_NO
BO assembly / class:                              (EPF_SCRN_EVENTS.PROG_ID, .Client -> .Server)
BO source path:
Save proc validates?        yes | no (trusts BO)
Headless path found?        (class.method, or "none — replay the client pipeline")

Constants:  DOC_TYPE=        DEPT_CODE=        APP_ID=        initial status=

Recipe (in order):
  1.
  2.

SystemManagedFields:
DynamicOptionFields:         (+ the module call that serves each)
Required-but-not-marked-required:
Known limitations / refused cases:
Test records created (delete these):
Where this checklist was wrong or thin:
```
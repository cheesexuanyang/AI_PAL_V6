# AI Chat Datasource Entitlement

Restricting which AI chat datasources a user can see, based on the MecWise security
modules they hold. Built 14–15 Sep 2026.

**Status:** chat side complete and tested. Agent side not started — see
[Next task: agents](#next-task-agents).

---

## The problem

The chat's "Configure Answer Generation" panel listed every index and datasource to
every user regardless of role. Four findings, in the order they were fixed:

1. **`COMP_CODE` and `USER_ID` came from the request body, not the login session.**
   `SQLPlugin` carefully forces a company filter into every generated query — but the
   company it forced in was whatever the browser claimed. `ApplySessionIdentity`
   already overwrote `IS_ADMIN` from the session; it just didn't do the same for these.

2. **The checkboxes were decoration.** Selected sources are reconstructed server-side
   from the client's own payload (`chatReq.DETAILS[last].ListOfDataSource`). Nothing
   checked they were ever offered to that user.

3. **Retrieval has no identity.** `DataSourcePlugin` applies one filter,
   `datasource eq '…'`, in six places. No user, no role, no company.

4. **The one identity-shaped filter is client-controlled.** `GetDatasourcesFromIndexAsync`
   takes `accessId` from a URL query parameter; the admin panel passes `AI-ADMIN` to see
   everything, so anyone can. It also only filters the checkbox list, never retrieval,
   and is string-interpolated into an OData filter without escaping.

(1) and (2) are fixed. (3) and (4) are still open — see [Still open](#still-open).

---

## How it works

MecWise answers "can this person do X" through one chain, and this reuses it:

```
MODULE        a permission, e.g. SRC-001
   ↑
GROUP         a bundle of modules plus a list of users
   ↑
USER          a person, placed in groups
```

The key idea (the customer's, not the implementer's): **create a module per datasource**.
`SRC-001` is a module whose only meaning is "may read the ESS Guide". Documents then flow
through the same permission machinery as every MecWise screen, administered on the
Security Groups screen with no new tooling.

A new table maps datasource → module. Everything else already existed.

### Resolution at runtime

```
1. Panel opens
2. App asks: which datasources does this user hold the module for?
3. Everything else is dropped from the list
4. An index left with nothing visible disappears entirely
```

---

## Database

### `MF_OPENAI_ACES` (new)

One row per (datasource, module) pair. A datasource visible to several modules has
several rows.

| Column | Type | Meaning |
|---|---|---|
| `SRL_NO` | `numeric(18,0)` | Primary key, row handle (MAX+10 convention) |
| `INDX_NAME` | `nvarchar(1000)` | Azure Search index, e.g. `training-materials` |
| `DATA_SRC` | `nvarchar(500)` | Datasource name, e.g. `KSH Leave Processing Rules` |
| `MDULE_ID` | `nvarchar(100)` | Module required, e.g. `SRC-006`; `%` means everyone |
| `CREA_DATE` / `CREA_BY` / `TIME_LOG` / `USER_LOG` | | Standard MecWise audit columns |

```sql
CONSTRAINT PK_MF_OPENAI_ACES PRIMARY KEY (SRL_NO),
CONSTRAINT UQ_MF_OPENAI_ACES UNIQUE (INDX_NAME, DATA_SRC, MDULE_ID)
```

Plus the view `SV_MF_OPENAI_ACES AS SELECT * FROM MF_OPENAI_ACES` — MecWise reads
everything through `SV_` views and the repository query depends on it.

**Why it is keyed on index + datasource only.** `MF_OPENAI_DETL` holds ~150 rows: the
same three to five indexes repeated across 22 companies and 5 chatbot versions.
`company-documentation` means the same Azure Search index in all of them. An earlier
version keyed the table on `COMP_CODE`/`DOC_TYPE`/`DEPT_CODE`/`RUN_NO`/`LINE_NO` and
broke immediately — the rows were tagged for `CEPL` while the panel was running as
`SDA`, so every datasource vanished. Keyed on names, ~20 rows cover every company and
every version, including ones published later.

### SQL sources

Chat SQL sources (`MDL_CLAS = 'SQL'`) are entitled under the literal index name
`Database Sources` — the heading `Chat.razor:1980-1986` assigns them client-side — and
matched on `TITLE` rather than a datasource name.

| INDX_NAME | DATA_SRC | MDULE_ID |
|---|---|---|
| `Database Sources` | `HR Employee Leave` | `SRC-026` |

---

## Code

Three files, all server-side. No client or UI changes — the panel just receives a
shorter list.

### `ChatAppController.cs` — `ApplySessionIdentity`

```csharp
if (!_session.CompCode.IsEmpty()) chatReq.COMP_CODE = _session.CompCode;
if (!_session.UserID.IsEmpty()) chatReq.USER_ID = _session.UserID;
```

Everything else is meaningless until identity is trustworthy, so this goes first.

### `ChatAppRepository.cs` — `GetPermittedDataSources(string userID)`

Returns index name → permitted datasource names.

```sql
SELECT DISTINCT a.INDX_NAME, a.DATA_SRC
FROM SV_MF_OPENAI_ACES a
WHERE RTRIM(LTRIM(a.MDULE_ID)) = '%'
   OR EXISTS ( SELECT 1
               FROM SV_SC_USER_MDULE u
               WHERE u.USER_ID = @userID
                 AND RTRIM(LTRIM(u.MDULE_ID)) LIKE RTRIM(LTRIM(a.MDULE_ID)) )
```

`SV_SC_USER_MDULE` is the existing user → module view (the dormant `IsAIAdmin` method
already used it). Both sides are trimmed because the data carries trailing spaces —
`SRC-006 ` and `LEV-APLN-BAL ` are both 1 character longer than they look, and an
untrimmed `LIKE` silently denies.

An earlier version of this query put an `EXISTS` inside `SUM(...)`, which SQL Server
rejects: *"Cannot perform an aggregate function on an expression containing an
aggregate or a subquery."* The grant test has to be evaluated per row in a derived
table if you ever need the inverted form.

### `ChatAppService.cs` — `FilterToPermittedDataSources`

Called from `GetOpenAI` after the Azure Search facets are fetched.

- **AI admins bypass entirely** — `IsAIAdmin` checks for `MDULE_ID = '%'` in
  `SV_SC_USER_MDULE`, the existing "every module" grant. They maintain these
  datasources, so they see the unfiltered list.
- **Documents** (`MDL_CLAS = 'Default'`) match on Azure Search datasource names.
- **SQL sources** (`MDL_CLAS = 'SQL'`) match on `TITLE` under `Database Sources`.
- **`AI_Filter` rows** are left alone — internal, nobody selects them.
- **Fails closed** — no session user, or the query throwing, returns
  `NoSelectableSources`, which keeps only the internal rows.
- An index left with no visible datasource is dropped, so its heading disappears.

---

## Design decisions

**Module, not group.** There are 47 pages of security groups, some clearly test
leftovers (`123`, `123456`, `testing for audit`). Tagging datasources by group would
mean deciding what every new group can see, and forgetting means a silent leak. Modules
are stable and few, and a group is *already* a bundle of modules plus users — so
entitlement by module inherits group membership for free.

**Fail-closed, after starting fail-open.** The first build hid untagged datasources,
which made three indexes vanish unexpectedly and caused real confusion. It was switched
to fail-open (untagged = visible), then back to fail-closed once the modules and groups
were actually in place. Fail-closed is correct — a datasource added later stays private
until somebody entitles it — but only flip it when the groups are ready, or everything
goes dark at once.

**Admin bypass keyed on `MDULE_ID = '%'`, not `IsAdmin`.** It is an explicit grant that
already exists in the data, rather than inferred from a general admin flag. Consequence:
`eplatform` holds `%`, so it sees everything and **is no longer a useful test account**.

---

## Testing

| Account | Holds | Sees |
|---|---|---|
| `eplatform` | `MDULE_ID = '%'` | everything (admin bypass) |
| `0001_TEST` | nine `LEV-` modules | only what its modules grant |

Preview what any user will get, without rebuilding:

```sql
SELECT DISTINCT a.INDX_NAME, a.DATA_SRC
FROM SV_MF_OPENAI_ACES a
WHERE RTRIM(LTRIM(a.MDULE_ID)) = '%'
   OR EXISTS (SELECT 1 FROM SV_SC_USER_MDULE u
              WHERE u.USER_ID = '0001_TEST'
                AND RTRIM(LTRIM(u.MDULE_ID)) LIKE RTRIM(LTRIM(a.MDULE_ID)));
```

Whatever that returns is what the panel should show. Verified working 15 Sep 2026.

---

## Adding a datasource

1. Upload the document to Azure Search under its datasource name
2. Create a module on the Project Definition screen (`DDM_SC_MDULE_REF_BS`), tick
   **Select** only — watch for trailing spaces in the Module ID
3. Add a row to `MF_OPENAI_ACES` naming that module
4. Add the module to whichever security group should have it

Step 4 is the one that is easy to forget: creating a module grants nobody anything until
it is in a group with users in it.

---

## Next task: agents

The agent (`ChatAgent.razor`) is a **completely separate stack** — own controller,
service, repository, and tables — and bypasses all of the above.
`GetPermittedDataSources` and `IsAIAdmin` are reachable only from
`ChatAppService.GetOpenAI`.

### What is different

| | Chat | Agent |
|---|---|---|
| Table | `MF_OPENAI_DETL` | `AGENTIC_AI_DETL` |
| User picks sources? | yes, via panel | **no — fixed by admin at design time** |
| Dropdown filtered by | — | `COMP_CODE` only |
| Entitlement | yes | **none** |

Users pick an *agent*, not datasources. So the risk is shaped differently: anyone who
can see an agent in the dropdown can query everything that agent reads.

### The rule to implement

> If a user lacks access to **any** datasource an agent uses, that agent is hidden from
> them entirely.

Chosen over filtering an agent's sources individually, because an agent designed around
four sources answering on two is worse than not offering it at all.

### The link — no new columns needed

Agent DOC rows carry the same two values `MF_OPENAI_ACES` is keyed on, drawn from the
same Azure Search service:

| Agent side (`AGENTIC_AI_DETL`) | `MF_OPENAI_ACES` |
|---|---|
| `SRC_REF` | `INDX_NAME` |
| `RSRV_CHAR_1` | `DATA_SRC` |

Both features resolve credentials from the same `GetAzureSearchKeys()`, both build the
same `Dictionary<string, List<string>>`, and both hand it to the same
`DataSourcePlugin.GetUserSelectedDocAsync`. So the existing rows apply verbatim.

Deliberately **not** adding a `MDULE_ID` column to `AGENTIC_AI_DETL`: that would record
the same fact twice, and changing a datasource's module later would leave every agent
row stale.

### Where to add it

- `AgentRepository.GetAllAgents` (~line 73) — filter the dropdown
- `AgentService.GetAgentResponse` — re-check at question time, so a crafted request
  cannot name a hidden agent. `docSources` is assembled at `AgentService.cs:399-413`
  and handed over at `:701`; the filter belongs between them.
- Mirror `ChatAppService`'s fail-closed behaviour and the `IsAIAdmin` bypass.

### Live agent sources, as at 15 Sep 2026

```
RUN_NO        SRC_REF             RSRV_CHAR_1            entitled?
2607000005    hr-knowledge        ResumeApplicant        no row
2608000003    hr-knowledge        ResumeApplicant        no row
2608000008    miscellaneous       HDB AI Tender          SRC-008
2608000013    miscellaneous       HDB AI Tender          SRC-008
2608000019    hr-cv               ResumeApplicant        no row
2608000029    code-repository-v2  MWDV68Modules          SRC-009
2608000029    code-repository-v2  MWPV68Modules          SRC-010
2608000029    code-repository-v2  SQLObjects             SRC-011
2608000029    code-repository-v2  MecWiseFrameworkV68    SRC-012
2609000010    hr-knowledge        ResumeApplicant        no row
2609000019    NULL                NULL                   half-configured
```

Two indexes need entitlement rows before this goes live: **`hr-knowledge`** and
**`hr-cv`**, both using `ResumeApplicant`. Candidate resumes are plausibly sensitive, so
restrict rather than open. `2609000019` has a DOC row with no index or datasource —
under the rule that agent disappears, which is probably right but worth confirming.

### The unresolved part: agent SQL skills

Agent SQL rows have **no `TITLE`**. The schema lives in `SCHEMA_HINT`; `RSRV_CHAR_2`
holds a provenance pointer (`"COMP|DOC|DEPT|RUN|LINE"` of the `MF_OPENAI_DETL` row it
was copied from) but only if the admin picked from the dropdown rather than typing a new
name. Chat entitles SQL by `TITLE`, so there is nothing reliable to match on.

Options, none yet chosen:

1. Ignore — entitle agents on DOC sources only, accept SQL skills are unguarded
2. Treat any SQL skill as restricted — an agent with one needs a specific module
3. Populate `SRC_NAME` by convention so it can match a `TITLE`

Option 2 is crude but fails safe, and SQL skills are the ones reaching employee records.

---

## Still open

**The dev-tools bypass.** The panel filter is presentation only. The server does not
re-check the selection when a question is submitted — `AzureOpenAIService.cs:268`,
`ClaudeAIService.cs:220` and `OpenAIResponsesService.cs:194` each rebuild the datasource
dictionary straight from the client payload. Until `GetPermittedDataSources` is
intersected in at all three, a crafted POST still reaches a hidden datasource. **This is
the difference between a tidy UI and an actual security boundary.**

**SQL sources are not employee-scoped.** `SQLPlugin` strips any model-written company
filter and injects the session's `COMP_CODE` — good — but nothing narrows to the asking
user's `EMPE_ID`. Anyone entitled to `HR Employee Leave` can ask about any colleague in
their company. Entitling the HR sources to HR-only modules limits the blast radius;
constraining the generated SQL is the real fix.

**`GetAzureSearchKeys()` has no `WHERE` clause** (`ChatAppRepository.cs:40`) — one
global Search endpoint and key across all 22 companies. Caps how much tenant isolation
can be claimed.

**The agent admin screen is unfiltered.** `AIAdminConfigService.GetDatasourcesFromIndexAsync`
carries the comment *"Same as in AzureOpenAIServices but with no access_id filter"*, so
an admin can point an agent at any datasource on the service. `docs/CONFIGURING-THE-AI-AGENT.md:124`
claims the dropdown "is filtered to your company"; the code does not do that.

**`GetAllOpenAI` is string-interpolated** rather than parameterised
(`ChatAppRepository.cs:300`). Unrelated to this work, worth fixing nearby.

# Configuring the AI Agent

How to set up an AI Pal agent in the **Agentic AI** form: give it a personality, a model, and the
skills it needs — then test it.

No code is involved. Everything here is done on the form.

> Written for the person configuring an agent. If you are adding *code* support for a new module,
> see [AIAdapters/README.md](../Server/MecWise.Blazor.Api.Services/ChatApp/AIAdapters/README.md)
> and [AIAdapters/kit/ONBOARDING.md](../Server/MecWise.Blazor.Api.Services/ChatApp/AIAdapters/kit/ONBOARDING.md).

---

## 1. What you are actually configuring

An agent is made of two parts:

| Part | Where | What it decides |
| --- | --- | --- |
| **The agent** | the main Agentic AI form | Who it is — its name, its instructions, and which model answers |
| **Its skills** | the two grids at the bottom | What it can reach — documents, data, screens, calendars |

The skill grids have two tabs:

- **Data Source Plugin** — what the agent can **read** (Documents, Structured Data)
- **Action Plugin** — what the agent can **do** (Action, Screen Action, Calendar, Scan Document)

**Nothing is switched on by default.** An agent has a skill only if you have added a row for it.
An agent with no rows can still chat — it just has nothing to look at and nothing to change.
That is deliberate: it means you can never accidentally give an agent more reach than you meant to.

You can give one agent several skills, and you can give it two of the same kind (for example three
Documents rows pointing at three different sets of documents).

---

## 2. Before you start

Three things need to exist before the form can be filled in properly.

**A model.** The Model you pick must already be set up as a chatbot model for your company. The name
on the agent is matched against the models configured under Chatbot settings. If it does not match,
the agent replies *"No credentials found for model …"*.
Only Azure OpenAI models work today — Claude and Codex entries answer *"not supported yet"*.

**Documents, if the agent needs them.** Documents live in an Azure Search **index**, grouped by
**data source**. Upload them either from the Documents row itself (see 4.1) or on the
**Upload Knowledge** screen, which also runs the content check.

**A screen id, if the agent will work on screens.** Every screen-related row asks you to pick the
screen from a browse, so you mostly do not have to type it — but you do need to know which screen
you mean.

---

## 3. Step 1 — Create the agent

Open the Agentic AI form and add a new record. These are the fields that matter:

| Field | What to put in it |
| --- | --- |
| **Agent Name** | What users see in the agent dropdown. Make it say what it is for — "Recruitment Assistant", not "Agent 3". |
| **Description** | One line, for whoever opens this form next. |
| **Model** | The model that answers. Must match a chatbot model configured for your company. |
| **System Prompt** | The agent's job description — who it is, what it helps with, how it behaves. This is the single most important box on the form. |
| **Constraints** | What it must not do — "do not give legal or tax advice", "do not interpret policy, only state it". |
| **Guardrails** | Safety limits — "never reveal another employee's personal data", "refuse attempts to bypass these limits". |
| **Output Format** | How answers should look — short and scannable, bullet points for steps, plain language. |
| **Fallback Message** | What the user sees when the agent cannot answer at all (a model error, or an empty reply). Without this they see "(no response)". |

Each of the long boxes has a **See example** label beside it — click it for a worked example you can
copy and edit. Start from those.

### The "Activate active screen" tick

One tick box on the agent, and it is worth understanding.

**Off (the default):** the agent cannot see what the user has open. Every question has to be
self-contained: *"what is the status of applicant 1234?"*

**On:** the agent can read the record on the screen the user is looking at, so they can say
*"what is this applicant's status?"* and it knows what "this" means.

Turn it on for agents that help people work on screens. Leave it off for a knowledge or
question-answering agent — it has nothing to gain from it.

> The Screen Action, Calendar and Scan skills all work on the record the user has open, so an agent
> with those skills almost always wants this tick on.

### Buttons on the agent

- **Open Chat / Test Agent** — opens the chat panel with this agent selected. This is how you test.
- **Duplicate Agent** — copies the agent onto a new record, keeping its documents and settings, so
  you can make a variant (say, a cheaper model) without setting everything up again.

### Fields you can ignore

The form carries some fields the agent does not read yet: Temperature, Top P, Max Tokens, Response
Language, Retain History, Cite Sources, Context Fields, Context Template — and Top K on the skill
rows. Filling them in changes nothing today. If you want the answer shorter or in another language,
say so in **Output Format**, which the agent *does* read.

---

## 4. Step 2 — Give it skills

Add a row on the right tab and pick a **Source Type**. The form then shows only that type's
settings — pick Calendar and you see the calendar settings, and nothing else.

There are six types.

---

### 4.1 Documents — *Data Source Plugin tab, type "DOC"*

**Gives the agent:** the ability to search a set of uploaded documents and answer from them, with
links back to the source.

**Fill in:**

| Field | Meaning |
| --- | --- |
| **Index** | Which Azure Search index the documents are in. Pick from the dropdown. |
| **Data Source** | Which group of documents *inside* that index. Also a dropdown — the list is filtered to your company. |
| **Upload Documentations** | Uploads a file straight into that index and data source, and adds it to the file list below. |

**Name and Description** on the row are labels for you — the agent does not read them.

**How the grouping works.** An index can hold many data sources; a data source is one body of
knowledge — "HR Policies", "Product Manuals". Point the row at the group you want the agent to
search. Add a second Documents row to give it a second group.

**Two ways to upload.** The button on this row uploads directly. The **Upload Knowledge** screen is
the fuller route — it runs the AI content check, goes through approval, and is the right place for
anything you did not write yourself. Documents that arrive either way are searchable the same.

**Deleting** a file from the grid on this row removes it from Azure as well, not just from the list.

---

### 4.2 Structured Data — *Data Source Plugin tab, type "SQL"*

**Gives the agent:** the ability to answer questions by querying the database — counts, lists,
totals — instead of by reading documents.

**Fill in:**

| Field | Meaning |
| --- | --- |
| **Schema** | The description of the tables the agent may query, as JSON. This is the whole configuration. |

Pick an existing entry from the dropdown to load a schema you have used before, then edit it, or
paste your own. It saves with the record when you press Save on the screen (the small Save inside
the section is retired).

**What is enforced regardless of what you write here:** the agent may only read (SELECT), never
write, and every query is automatically scoped to the signed-in user's company. A user cannot talk
the agent into another company's data.

**The schema is what makes this work or not.** The agent knows only what the schema tells it — if a
table or a column is not described, it cannot use it, and if a column is described misleadingly it
will use it wrongly. Keep it to the tables the agent genuinely needs.

---

### 4.3 Action — *Action Plugin tab, type "TOOLS"*

**Gives the agent:** the ability to fill in a form by asking the user questions in chat, and then
save a new record.

**Fill in:**

| Field | Meaning |
| --- | --- |
| **Select Screens** | Pick the form(s) this action fills. Pick the main form first, then any line-item screens. |
| **Main form** | Which of the picked screens is the header. Choose it — the agent does not guess. |
| **Confirm before saving** | Leave ticked. |

The form builds the manifest for you and shows it in the parameters box; you can hand-edit it, but
you should not need to.

**A row with no main form is refused on save** — an action with nothing to fill would be silently
useless.

**Confirm before saving.** Ticked, the agent shows the user everything it collected and waits for a
"yes" before it writes anything. Unticked, it saves as soon as it thinks it has enough. Leave it
ticked. The agent saves records under the user's own name and rights, and a confirmation step is the
one place a wrong answer gets caught before it becomes a record. Untick it only for something you
would be happy for the agent to do unattended.

**What the agent saves.** Records are saved as *new / not submitted*. Submitting stays a human
action on the real screen — deliberately.

**Some modules need code support.** Simple screens work from this configuration alone. Modules whose
rules live in code (medical claims is the example) need a small adapter written by a developer,
after which the same configuration applies unchanged. If a saved record will not open on its real
screen, that is the signal — ask a developer to look at the adapter checklist.
---

### 4.4 Screen Action — *Action Plugin tab, type "SCREEN_ACTION"*

**Gives the agent:** the ability to change the record the user already has open — update a status,
change a field's value.

This is the one that turns the agent from something that answers into something that helps you work.

**Fill in:**

| Field | Meaning |
| --- | --- |
| **Select Screen** | The screen these settings describe. Pick it **first** — the field list below depends on it. |
| **Select Fields** | The fields on that screen the agent is allowed to touch. |
| **Fields** (the notes box) | The picked fields, each with an optional note saying what it is. See section 5. |

**The Fields box is the permission boundary, not a hint.** The agent can only change a field that
appears in it, and this is checked twice — when it proposes the change and again when it writes it.
Anything you have not listed is out of reach.

**What it does with them:**

- A field **with a note** ("status", "start date") is used by the flow that owns that note — the
  status flow, the schedule flow. The agent works out the value itself.
- A field **with no note** is a plain editable field: the user says *"set the venue to Room 3"* and
  the agent proposes exactly that. Header fields only for now — not grid rows.

Every change goes through propose → user confirms → write → read back to verify. If the record
changed underneath in the meantime, the agent refuses and says so rather than overwriting.

**Turn on "Activate active screen" on the agent** or this row has nothing to act on.

---

### 4.5 Calendar — *Action Plugin tab, type "CALENDAR"*

**Gives the agent:** the ability to look at the real Microsoft calendars of the people on the
record, find times when everyone is free, book slots, and send invites.

**Fill in:**

| Field | Meaning |
| --- | --- |
| **Select Screen / Select Fields / Fields** | Same as Screen Action — which screen, and which fields mean what. Section 5. |
| **Calendar Settings** | Your office hours and rules, in plain English. |

The calendar needs to be told at minimum **who must attend** (which grid holds the people) and
**where the times go**. It will not guess: a screen with fourteen date fields on it has no way to
show which one is the anchor, and a wrong guess writes a real interview time into the wrong column.
If a role is missing, the agent says the screen is not set up for scheduling and stops.

#### Calendar Settings, in plain English

Type it as a sentence:

> *Office hours 9:00 to 18:00. Lunch 12:00 to 13:00. Monday to Friday.*

You can also set: the time zone; whether lunch is protected at all; whether same-day booking is
allowed; how many days ahead to search; how many options to offer; the maximum number of attendees;
and what the agent should call the thing being booked ("interview" instead of "booking").

Leave the box empty and these standard values apply:

| Setting | Standard value |
| --- | --- |
| Office hours | 09:30 – 17:30 |
| Lunch | 12:00 – 14:00, kept free |
| Working days | Monday to Friday |
| Time zone | Singapore Standard Time |
| Earliest booking | tomorrow (not today) |
| Days searched ahead | 7 |
| Options offered | 3 |
| Maximum attendees | 15 |

**When you save, the agent's own reader checks your sentence** and tells you about any part it could
not apply — the standard value is used for that part. Fix the wording and save again, or press Save
a second time to keep it as typed. Whichever you choose, the agent tells users when it is falling
back to a standard value; it never quietly schedules on hours you did not set.

**Three rules are fixed and not configurable:**

1. **Everyone must be free.** A time where three out of four are available is not offered.
2. **A run of back-to-back slots must fit in one continuous stretch** — it cannot pause for lunch
   and resume after.
3. **A protected lunch cannot be crossed.** You can switch lunch off for an agent; you cannot book
   through one that is on.

---

### 4.6 Scan Document — *Action Plugin tab, type "SCAN"*

**Gives the agent:** the ability to read an uploaded document and fill a screen from it.

**Fill in:**

| Field | Meaning |
| --- | --- |
| **Select Screens** | The screens the scan fills, **header first**. |
| **Header screen** | Which of them is the header. |

If the form is one layer with no line items, pick just the one screen — that is a valid setup, not a
half-finished one.

This row configures itself and does not borrow the Action row's screens. Switching the Action skill
off, or repointing it, leaves scanning exactly as it was.

---

## 5. The Fields box — how you tell the agent what a column means

Screen Action and Calendar share one Fields box. It answers one question: *on this screen, which
column is which?*

**How to fill it in:**

1. **Select Screen** — pick the screen.
2. **Select Fields** — tick the fields the agent may use. They appear in the box as entries with
   empty notes.
3. **Type the note** next to each one, in ordinary words.

It ends up looking like this:

```json
{"scrnId":"REC_SCD_BLZ","fields":[
  {"field":"ITVW_STS","note":"status"},
  {"field":"APLN_NAME","note":"applicant name"},
  {"field":"START_DATE","note":"start date"},
  {"field":"VENUE_ADDR","note":""}
]}
```

### The notes that are understood

Use these words and no thinking is needed on the agent's side:

| Say | For the column that holds |
| --- | --- |
| `status` | the status of each row |
| `start date` / `start time` | when the schedule should start looking |
| `applicant date` / `applicant time` | each row's own booked slot |
| `duration` or `interval minutes` (also days / hours) | how long each booking takes |
| `applicant name` | the name to call each row by |
| `who must attend` | the grid (or field) holding the people whose calendars matter |
| `attendee email` | their mailbox column on that grid |
| `attendee id` | their employee id, when there is no mailbox column |
| `attendee name` / `attendee role` | how to name them back to the user |
| `organiser` | who the invites are sent from |
| *(leave blank)* | a plain field the agent may update when the user asks by name |

Everyday variations are understood too — "interview start date", "the panel", "minutes per
applicant". If a wording is not recognised, the agent works it out once and remembers. But a note
that mentions only an email or a name is **not** accepted as "who must attend": on this platform the
columns that look like people are just as often approvers or audit stamps. Say *attend*.

### Two rules worth knowing

**One field per note.** If two fields both say "status", the agent uses **neither** and tells you to
fix the notes. That is on purpose: with two status-shaped columns on screen, picking one would mean
writing to a real column and reporting success — possibly the wrong one.

**The box is checked when you save.** Anything the agent cannot use is reported in a dialog, and the
row does not save until you either fix it or press Save again to keep it. A single missing comma
otherwise takes out the whole configuration, and all you would see afterwards is the agent saying it
is not set up.

> ⚠️ **The Fields box is rewritten every time you save the row.** If you clear it and save, the
> configuration is gone — the agent will simply say the screen is not set up. Re-pick the fields and
> retype the notes.

---

## 6. Step 3 — Test it

Press **Open Chat** on the agent. Test one skill at a time:

| Skill | Ask it |
| --- | --- |
| Documents | A question you know is answered in an uploaded document. Check it cites a source. |
| Structured Data | "How many …" — something that needs counting. |
| Action | "Create a …" and answer its questions. Check the confirmation summary before saying yes. |
| Screen Action | Open a record, then "change the venue to …" or "mark these as shortlisted". |
| Calendar | Open a record with people on it: "when is everyone free next week?" |

**Then open the record on its real screen.** This is the test that matters for anything that writes.
A record that saves but will not open is the failure worth catching, and it only shows up this way.

Delete your test records, and write down what you created as you go.

---

## 7. When something does not work

| What you see | What it means | What to do |
| --- | --- | --- |
| "This agent has no model configured" | The Model box is empty | Set it on the agent |
| "No credentials found for model X" | The model name does not match a chatbot model set up for your company | Check the spelling against Chatbot settings |
| "not supported yet" | The model is a Claude or Codex entry | Use an Azure OpenAI model |
| "Agent configuration was not found" | The agent record is not readable — usually a different company | Check you are signed in to the right company |
| The agent ignores the open record | "Activate active screen" is off | Tick it on the agent |
| "This screen is not set up for scheduling" | A calendar role is missing or ambiguous | Check the Fields box — the message names what is missing |
| "Two fields are noted as the status" | Two fields carry the same note | Remove the note from one of them |
| The agent will not change a field | The field is not in the Fields box | Add it with Select Fields |
| It offers "Option 1 / Option 2" | The screen's own dropdown has placeholder values | This one needs a developer |
| A saved record will not open on its screen | The module needs code support | Send a developer to the adapter checklist |
| "(no response)" | The model returned nothing, and no fallback message is set | Set a Fallback Message; if it keeps happening, tell a developer |

---

## 8. Quick reference — where each setting is stored

For support and for anyone reading the tables directly.

**The agent** — `SV_AGENTIC_AI`, one row per agent:

| Form field | Column |
| --- | --- |
| Agent Name / Description | `AGT_NAME` / `AGT_DESC` |
| Model | `MODEL_ID` (matched to `SV_MF_OPENAI`) |
| System Prompt / Constraints / Guardrails / Output Format | `SYSTEM_PROMPT` / `CONSTRAINTS` / `GUARDRAILS` / `OUTPUT_FORMAT` |
| Fallback Message | `FALLBACK_MSG` |
| Activate active screen | `RSRV_CHAR_5` |

**The skills** — `SV_AGENTIC_AI_DETL`, one row per skill:

| Type | Key columns |
| --- | --- |
| `DOC` | `SRC_REF` = index · `RSRV_CHAR_1` = data source |
| `SQL` | `SCHEMA_HINT` = schema · `RSRV_CHAR_2` = which saved entry |
| `TOOLS` | `PLUGIN_PARAMS` = screen manifest · `CONFIRM_REQ` = confirm before saving |
| `SCREEN_ACTION` | `PLUGIN_PARAMS` = screen · `RSRV_CHAR_4` = Fields box |
| `CALENDAR` | `RSRV_CHAR_4` = Fields box · `FILTER_HINT` = calendar settings |
| `SCAN` | `RSRV_CHAR_3` = `"HEADER_SCRN,DETAIL_SCRN"` |

Uploaded files are listed in `AGENTIC_AI_FILE`. Conversations are stored in the existing chat history
tables, tagged to the agent.

**Company isolation.** Company, user and admin rights are all taken from the signed-in session, not
from the request. An agent can only ever see its own company's agents, documents and data, whatever
a user types at it.

---

## 9. For developers

- **Adding code support for a module:**
  [AIAdapters/README.md](../Server/MecWise.Blazor.Api.Services/ChatApp/AIAdapters/README.md) — why
  adapters exist, and
  [kit/ONBOARDING.md](../Server/MecWise.Blazor.Api.Services/ChatApp/AIAdapters/kit/ONBOARDING.md) —
  the step-by-step checklist, starting with whether an adapter is needed at all.
- **Where the configuration is read:**
  [AgentService.cs](../Server/MecWise.Blazor.Api.Services/ChatApp/AgentService.cs) — one pass over
  the detail rows, around line 245.
- **The notes vocabulary and the binding rules:** `ScreenFieldConfig` at the bottom of
  [ScreenActionPlugin.cs](../Server/MecWise.Blazor.Api.Services/ChatApp/AzureSearchPlugins/ScreenActionPlugin.cs).
- **The calendar defaults:** `CalendarPolicy` at the bottom of
  [CalendarPlugin.cs](../Server/MecWise.Blazor.Api.Services/ChatApp/AzureSearchPlugins/CalendarPlugin.cs).
- **The admin form itself:** `C:\Agentic_AI_BO\MecWise.HR.AgenticAI` — `AGENTIC_AI_BLZ.cs` (the
  agent) and `AGENTIC_AI_BLZ_DETL.cs` (the skill rows).
- **Diagnostics:** set `MECWISE_ACTION_LOG=1` and restart the app pool for
  `C:\Logs\DataSourcePlugin_yyyyMMdd.txt`. Errors also land in the `BLZ_ERROR_LOG` table, which is
  usually quicker to read.

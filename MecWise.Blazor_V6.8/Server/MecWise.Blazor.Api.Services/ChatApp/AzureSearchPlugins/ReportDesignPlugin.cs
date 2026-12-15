using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DevExpress.XtraReports.UI;
using MecWise.Blazor.Api.Services.ReportDesign;
using MecWise.Blazor.DevExpress;
using Microsoft.SemanticKernel;
using Newtonsoft.Json;
using Formatting = Newtonsoft.Json.Formatting;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    /// <summary>A .repx file in the conversation.</summary>
    public sealed class ReportFile
    {
        public string Name;
        public byte[] Bytes;
    }

    /// <summary>
    /// One version of a report shown in the conversation, read back from the hidden marker on the reply that showed it:
    /// the uploaded file's name, the version number, which upload it was built from, and its full change list. A version
    /// is always rebuilt from the original upload + its change list, so nothing else has to be stored.
    /// </summary>
    public sealed class ReportVersion
    {
        public string Report;
        public int Version;
        public string Original;
        public JArray Ops = new JArray();
        public string Summary = "";
        /// <summary>For a sub-report the agent took from the site's report folder: the report that prints it (else null).</summary>
        public string Main;
        /// <summary>The preset look it was made in (ReportLooks.Keys), "template" when it copied a design template, or null:
        /// made before the looks (5-Nov-2026), with what is now the Classic recipe.</summary>
        public string Look;
        /// <summary>The user's own wishes it carries, oldest first: its request and those of the versions it was built on -
        /// what a switch to another look keeps (a look is made fresh from the original).</summary>
        public List<string> Wishes = new List<string>();
        /// <summary>The report was made by the agent from data (MakeReportFromData, 18-Nov-2026): its original is the agent's
        /// own file, filed on the chat, with the rows inside it.</summary>
        public bool FromData;
        /// <summary>For a report made from data: its plan and when it was made (DataReportBuilder.Kept), so that another look
        /// draws it again from its own rows (18-Nov-2026). Null for any other report, and for reports made before that.</summary>
        public JObject Made;
        /// <summary>A version that came from the Adhoc Query lightbulb's popup - "Change it in AI Pal", or "Send to AI Pal" later
        /// (23-Nov-2026): the popup's look and charts it was sent with ({ look, charts: [{ field, kind, colour }] }, the charts as
        /// the popup sent them), so the popup can tell whether AI Pal's newest is still what it shows. Null for any other version.</summary>
        public JObject Lightbulb;

        public JObject ToJson()
        {
            var j = new JObject { ["r"] = Report, ["v"] = Version, ["o"] = Original, ["s"] = Summary, ["ops"] = Ops };
            if (!string.IsNullOrEmpty(Main)) j["m"] = Main;
            if (!string.IsNullOrEmpty(Look)) j["k"] = Look;
            if (Wishes.Count > 0) j["q"] = new JArray(Wishes);
            if (FromData) j["d"] = true;
            if (FromData && Made != null) j["dm"] = Made;
            if (Lightbulb != null) j["lb"] = Lightbulb;
            return j;
        }

        /// <summary>A copy shown again (go back, or with new sub-reports inside): the same version.</summary>
        public ReportVersion ShownAgain()
        {
            return new ReportVersion { Report = Report, Version = Version, Original = Original, Ops = Ops, Summary = Summary, Main = Main, Look = Look, Wishes = Wishes.ToList(), FromData = FromData, Made = Made, Lightbulb = Lightbulb };
        }

        public static ReportVersion FromJson(JObject j)
        {
            string r = (string)j?["r"];
            int v = j?["v"]?.Type == JTokenType.Integer ? (int)j["v"] : 0;
            if (string.IsNullOrWhiteSpace(r) || v <= 0) return null;
            return new ReportVersion
            {
                Report = r,
                Version = v,
                Original = (string)j["o"] ?? "",
                Summary = (string)j["s"] ?? "",
                Ops = j["ops"] as JArray ?? new JArray(),
                Main = (string)j["m"],
                Look = (string)j["k"],
                Wishes = (j["q"] as JArray ?? new JArray()).Select(t => ((string)t ?? "").Trim()).Where(t => t.Length > 0).ToList(),
                FromData = j["d"]?.Type == JTokenType.Boolean && (bool)j["d"],
                Made = j["dm"] as JObject,
                Lightbulb = j["lb"] as JObject
            };
        }
    }

    /// <summary>The design template a conversation uses: the uploaded file it came from, as its hidden marker names it.</summary>
    public sealed class TemplateRef
    {
        public string Name;
        public string Hash;
    }

    /// <summary>The other looks of one report, drawn for "show me the looks" (ShowLooks), as their hidden marker keeps them:
    /// the one the user picks becomes the next version from its change list, without designing it again.</summary>
    public sealed class LookPreviews
    {
        public string Report;
        public string Original;   // the upload they were made from (short hash)
        public int Version;       // the version the user saw beside them
        public Dictionary<string, JArray> Ops = new Dictionary<string, JArray>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The part of a version's picture the user pointed at in "Edit or ask on the picture" (6-Nov-2026), sent with their
    /// message: the version, the part (its name and items), and the quick changes they made on the picture first - not
    /// saved yet: the agent's next version builds on them.
    /// </summary>
    public sealed class ReportPoint
    {
        public ReportVersion Version;
        public string Part = "";
        public List<string> Ids = new List<string>();
        public JArray Edits = new JArray();
    }

    /// <summary>What the REPORT skill needs for one turn; AgentService builds it.</summary>
    public sealed class ReportDesignContext
    {
        /// <summary>The part of a version the user pointed at on its picture before asking (Edit or ask on the picture), or null.</summary>
        public ReportPoint Point;
        /// <summary>The REPORT row's house style (the defaults when the row has no settings saved).</summary>
        public ReportStyle Style = new ReportStyle();
        public bool StyleIsDefault;
        /// <summary>The .repx files uploaded with this message, in the order attached (a Report Design agent takes up to 10).</summary>
        public List<ReportFile> Uploads = new List<ReportFile>();
        /// <summary>The one .repx uploaded with this message, or null (none, or several).</summary>
        public ReportFile Upload => Uploads.Count == 1 ? Uploads[0] : null;
        /// <summary>The PDFs and pictures uploaded with this message: each may be a design to copy (UseDesignTemplate).</summary>
        public List<ReportFile> DesignFiles = new List<ReportFile>();
        /// <summary>The design template this conversation uses (its newest template marker), or null: none, or stopped.</summary>
        public TemplateRef ChatTemplate;
        /// <summary>The preset look this conversation picked (its newest look marker), or null: it follows the agent's default.</summary>
        public string ChatLook;
        /// <summary>The looks drawn by "show me the looks" in this conversation, newest first.</summary>
        public List<LookPreviews> Previews = new List<LookPreviews>();
        /// <summary>The question under a first version ("Would you like to see other looks...?", OfferLooks) already came in this conversation: it comes once per chat.</summary>
        public bool LooksOffered;
        /// <summary>The reports of the newest reply that showed versions: what "all of them" means in a follow-up.</summary>
        public List<string> LastBatch = new List<string>();
        /// <summary>Every version shown in this conversation, oldest first (see ReportDesignPlugin.VersionsFrom).</summary>
        public List<ReportVersion> Versions = new List<ReportVersion>();
        /// <summary>(file name, original's short hash or null) -> that upload, from the conversation's files; null when gone.
        /// Any uploaded file: the reports' originals, and the PDF or picture of a design template.</summary>
        public Func<string, string, ReportFile> LoadOriginal;
        /// <summary>The site's report folders: an old code-style file opens only when it matches a file in one of them.</summary>
        public List<string> TrustedFolders = new List<string>();
        /// <summary>Reports from data (18-Nov-2026): the agent's SQL rows' schemas (SCHEMA_HINT) - the views a report may read.
        /// Empty = the agent can't make reports from data.</summary>
        public List<string> SqlSchemas = new List<string>();
        /// <summary>The user's company (the session's): every view a report reads is locked to it.</summary>
        public string CompCode;
        /// <summary>Who asks (the session's user), for the report's "Generated by" line.</summary>
        public string UserId;
        /// <summary>The database the views are read from (the site's own connection).</summary>
        public string ConnectionString;
        /// <summary>Files a report the agent made on the conversation, as an upload is filed, so later turns find its original
        /// (LoadOriginal). Null (an unproven chat): it is still shown and can be downloaded, but not changed in a later message.</summary>
        public Action<string, byte[]> FileReport;
    }

    /// <summary>
    /// The REPORT skill: restyle a DevExpress report (.repx) the user uploads, following the house style on the agent's
    /// Report Design row, then take change requests in the chat. Every version stays in the conversation.
    /// </summary>
    /// <remarks>
    /// Shape of a turn (like InspectPlugin):
    ///   1. The model calls RedesignReport(report, request) - on the upload turn, or for "make the title bigger".
    ///   2. The plugin opens the ORIGINAL upload (ReportDesigner.Open: an old code-style file only when it matches a
    ///      report in the site's folders), describes it (outline), and draws the version the user sees now.
    ///   3. A second model call (Responses API, strict JSON) gets that picture + outline + house style + the current
    ///      change list + the request, and returns the NEW full change list (or a refusal) - never the file itself.
    ///   4. The program applies the list to the original, checks nothing that must stay the same changed (names,
    ///      texts, bindings, scripts, parameters, bands), saves, re-opens the saved file and checks again, draws page 1.
    ///   5. The version card (picture + Before switch + Side by side + Download) and a hidden marker (report, version,
    ///      original, change list) are kept on the instance; the service appends both under the model's reply.
    /// Later turns rebuild any version from the original + its marker's change list (GoBackToVersion uses that too).
    /// </remarks>
    public class ReportDesignPlugin
    {
        /// <summary>Hidden marker on a reply that showed a version: base64 JSON {r, v, o, s, ops}.</summary>
        public const string Marker = "AIPAL_REPORT_DESIGN";
        /// <summary>Hidden marker on a reply that started or stopped a design template: base64 JSON {n, h, on}.</summary>
        public const string TemplateMarker = "AIPAL_REPORT_TEMPLATE";
        /// <summary>Hidden marker on a reply that picked a look for the chat: base64 JSON {k} ("" = back to the agent's default).</summary>
        public const string LookMarker = "AIPAL_REPORT_LOOK";
        /// <summary>Hidden marker on a "show me the looks" reply: base64 JSON {r, o, v, looks: {look: change list}}.</summary>
        public const string PreviewsMarker = "AIPAL_REPORT_LOOKS";
        /// <summary>The remark on a report the agent made from data, filed on the chat (FILE_REMARKS): the chat page doesn't
        /// show it as one of the user's uploads.</summary>
        public const string MadeFileRemark = "Made by the Report Design agent";
        // Each report costs a second model call with the page picture; a model stuck in a loop must not run up a bill.
        // 10 = the most reports one message can carry (ChatAgent.razor).
        private const int MaxChangesPerTurn = 10;
        // Reports of one batch worked on at the same time: each waits mostly on the model, but the model's rate limit
        // and the server's drawing are shared.
        private const int ParallelReports = 3;
        private const int PreviewDpi = 110;

        private readonly ReportDesignContext _ctx;
        private readonly string _endpoint;
        private readonly string _apiKey;
        private readonly string _deployment;
        private readonly StringBuilder _html = new StringBuilder();
        private readonly StringBuilder _markers = new StringBuilder();
        private readonly Dictionary<string, ReportFile> _originals = new Dictionary<string, ReportFile>();
        private int _changes;
        // A version shown again under a "No" answer this turn (ShowVersionAgain, 23-Nov-2026): once per turn.
        private bool _shownAgain;
        // A batch works on several reports at once: everything above that they share is touched under this lock.
        private readonly object _gate = new object();
        // The design the reports copy this turn (see ActiveTemplate); loaded once.
        private DesignTemplate _template;
        private bool _templateLoaded;
        // A look picked this turn (UseLook) when _lookSet: null = back to the agent's default.
        private string _lookNow;
        private bool _lookSet;
        // Sub-reports (4-Nov-2026), this turn: the files taken from the site's report folder, which report prints each, each
        // report's folder on the site (null = its file isn't the site's own copy) and the sub-reports it prints, and the
        // newest .repx made of each report - what the main reports' pictures show inside.
        private readonly Dictionary<string, ReportFile> _fetched = new Dictionary<string, ReportFile>();
        private readonly Dictionary<string, string> _mainOf = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _siteFolder = new Dictionary<string, string>();
        private readonly Dictionary<string, List<ReportDesigner.SubReportLink>> _links = new Dictionary<string, List<ReportDesigner.SubReportLink>>();
        private readonly Dictionary<string, byte[]> _builtNow = new Dictionary<string, byte[]>();
        // The versions shown before this turn: what a picture of "the version the user sees" puts inside a report.
        private readonly List<ReportVersion> _versionsBefore;
        // Edit or ask on the picture (6-Nov-2026), this turn: the version the user pointed at with their quick changes in its
        // change list (PointBasis), whether they changed anything and what in words, and whether a version of that report was
        // made (else KeepPointedChanges saves the quick changes when the turn ends).
        private ReportVersion _pointBasis;
        private bool _pointEdited;
        private List<string> _pointSaid = new List<string>();
        private bool _pointKept;

        /// <summary>A design to copy, ready for the designer: page 1 as a JPEG, and where it came from.</summary>
        private sealed class DesignTemplate
        {
            public string Name;
            public string Hash;
            public byte[] Jpeg;
            public bool Saved;        // the agent's saved house style (RPT_SETTINGS), not this chat's own
            public string SavedBy;
            public string SavedOn;
        }

        /// <summary>The cards (and refusal boxes) made this turn, for under the reply; null when none. Read when the turn is
        /// over: the user's quick changes on a picture they pointed at are kept first (KeepPointedChanges).</summary>
        public string RenderedHtml
        {
            get
            {
                KeepPointedChanges();
                return _html.Length == 0 ? null : _html.ToString();
            }
        }
        /// <summary>The hidden markers for the versions shown this turn (empty when none).</summary>
        public string Markers
        {
            get
            {
                KeepPointedChanges();
                return _markers.ToString();
            }
        }
        /// <summary>Tokens the designer calls used this turn (the agent's own reply is counted separately).</summary>
        public int InputTokens { get; private set; }
        public int OutputTokens { get; private set; }

        public ReportDesignPlugin(ReportDesignContext context, string apiKey, string endpoint, string deploymentName)
        {
            _ctx = context ?? new ReportDesignContext();
            _apiKey = apiKey;
            _endpoint = endpoint;
            _deployment = deploymentName;
            _versionsBefore = _ctx.Versions.ToList();
        }

        /// <summary>The system instruction that tells the model when and how to use this skill.</summary>
        public string BuildInstruction()
        {
            ReportStyle s = _ctx.Style;
            var sb = new StringBuilder();
            sb.Append("REPORT DESIGN SKILL. This agent restyles MecWise reports (DevExpress .repx files) that the user uploads, following its house style: ");
            if (s.TemplateJpeg != null)
            {
                sb.Append("the saved DESIGN TEMPLATE \"").Append(s.TemplateName).Append("\" (its colours and fonts are copied; saved by ")
                  .Append(string.IsNullOrEmpty(s.TemplateBy) ? "someone" : s.TemplateBy).Append(string.IsNullOrEmpty(s.TemplateOn) ? "" : " on " + s.TemplateOn).Append(")");
            }
            else
            {
                sb.Append("main colour ").Append(s.MainColour).Append(", font ").Append(s.Font).Append(", in the ").Append(ReportLooks.Name(s.Look)).Append(" look");
            }
            sb.Append(s.Logo != null ? ", the company logo (only on reports without a picture of their own)" : ", no logo")
              .Append(string.IsNullOrWhiteSpace(s.ExtraWishes) ? "" : ", and these wishes: \"" + OneLine(s.ExtraWishes, 300) + "\"")
              .Append(". ");
            if (_ctx.StyleIsDefault)
            {
                sb.Append("(The agent's Report Design row has no settings saved, so these are the defaults - say so if the user asks about the style.) ");
            }
            if (_ctx.ChatTemplate != null)
            {
                sb.Append("THIS CHAT USES ITS OWN DESIGN TEMPLATE \"").Append(_ctx.ChatTemplate.Name)
                  .Append("\": reports redesigned here copy its look instead of the house style's colour and font, until the user says to stop using it. ");
            }
            // The preset looks (5-Nov-2026): the default is the settings' look, a chat can pick its own; a saved design
            // template wins over both (the user's rule).
            if (s.TemplateJpeg != null)
            {
                sb.Append("PRESET LOOKS (Classic, Minimal, Banded, Soft) do NOT apply while the saved design template is the house style: it wins over them. ")
                  .Append("ShowLooks and UseLook say so, and that it can be removed in the agent's Report Design settings. ");
            }
            else
            {
                sb.Append("PRESET LOOKS (every one keeps the main colour, font and logo): ")
                  .Append(string.Join(" ", ReportLooks.Keys.Select(k => ReportLooks.Name(k) + " - " + ReportLooks.Describe(k))))
                  .Append(" The default look, for everyone, is ").Append(ReportLooks.Name(s.Look)).Append(" (the agent's settings). ");
                if (_ctx.ChatLook != null)
                {
                    sb.Append("THIS CHAT USES THE ").Append(ReportLooks.Name(_ctx.ChatLook).ToUpperInvariant()).Append(" LOOK (picked here, for this chat only). ");
                }
            }
            sb.Append("It changes only how a report LOOKS and how it is LAID OUT: fonts, sizes, bold, colours, lines, shading, spacing and column widths, ")
              .Append("moving, resizing and lining up items, alignment, the logo. It cannot add or remove fields, change any wording, the data, totals or ")
              .Append("calculations, the report's code or inputs, or the page size. Every version stays in this chat and can be downloaded. ");
            // Reports from data (18-Nov-2026, the boss's request): the agent also makes new reports itself, from the views of
            // its SQL rows.
            List<DataReportQuery.View> dataViews = DataReportQuery.ViewsFrom(_ctx.SqlSchemas);
            if (dataViews.Count > 0)
            {
                sb.Append("IT ALSO MAKES NEW REPORTS FROM THE COMPANY'S DATA (MakeReportFromData), from ")
                  .Append(dataViews.Count == 1 ? "this data source: " : "these data sources: ").Append(string.Join(", ", dataViews.Select(v => v.Name)))
                  .Append(" - only the user's company's records, never changing any data. The program draws the report in the house style: title, summary ")
                  .Append("boxes, the list, and counts by value at the end, with PDF and .repx downloads. ");
            }
            else
            {
                sb.Append("It cannot make new reports from data: this agent has no data sources (an admin adds an SQL data source row in the agent's settings). ");
            }

            var reports = _ctx.Versions.GroupBy(v => Key(v.Report)).ToList();
            if (reports.Count > 0)
            {
                sb.Append("REPORTS IN THIS CONVERSATION: ");
                foreach (var g in reports)
                {
                    ReportVersion shown = g.Last();
                    List<ReportVersion> each = g.GroupBy(v => v.Version).Select(x => x.First()).OrderBy(v => v.Version).ToList();
                    sb.Append('"').Append(shown.Report).Append("\": versions ").Append(string.Join(", ", each.Select(v => v.Version)))
                      .Append(", the user sees version ").Append(shown.Version).Append(" (");
                    foreach (ReportVersion v in each.Skip(Math.Max(0, each.Count - 6)))
                    {
                        sb.Append("v").Append(v.Version).Append(": ").Append(OneLine(v.Summary, 120)).Append("; ");
                    }
                    sb.Append("). ");
                }
            }

            // The charts (round 2, 20-Nov-2026): what each report made from data can chart and has now - for the version the user
            // pointed at, with their quick changes on the picture
            string lastReport = _ctx.Versions.Count > 0 ? Key(_ctx.Versions[_ctx.Versions.Count - 1].Report) : null;
            foreach (var g in reports)
            {
                ReportVersion v = g.Last();
                bool pointedHere = _ctx.Point?.Version != null && Key(_ctx.Point.Version.Report) == g.Key;
                if (pointedHere) v = _ctx.Point.Version;
                if (!v.FromData)
                {
                    // an uploaded report (round 3, 20-Nov-2026): the columns its charts can count - for the one worked on last (or
                    // pointed at); a chart wish for another gets them from the tool
                    if (!pointedHere && g.Key != lastReport) continue;
                    List<ReportDesigner.ChartColumn> cols;
                    ReportDesigner.QueryTemplateFacts template = null;
                    try
                    {
                        ReportFile file;
                        lock (_gate)
                        {
                            file = OriginalFor(v.Report, v.Original);
                        }
                        cols = ChartColumnsOf(file);
                        template = TemplateFactsOf(file);
                    }
                    catch (Exception)
                    {
                        cols = new List<ReportDesigner.ChartColumn>();
                    }
                    if (cols.Count == 0) continue;
                    List<DataReportChart> shownNow = ChartsNow(pointedHere ? WithChartEdits(v, v.Ops, _ctx.Point.Edits, new List<string>()) : v.Ops, null);
                    // a report template from the Adhoc Query (2-Dec-2026): with no charts change yet, its own charts are the ones now
                    if (template != null && ChartsOpIn(v.Ops) == null) shownNow = template.Charts.Select(x => x.Key).ToList();
                    sb.Append("CHARTS OF \"").Append(v.Report).Append("\" (an uploaded report): printed columns a chart can count ").Append(ChartColumnsText(cols))
                      .Append("; charts now").Append(pointedHere && _ctx.Point.Edits.Count > 0 ? " (with the user's changes on the picture)" : "").Append(": ")
                      .Append(shownNow.Count == 0 ? "none" : string.Join(", ", shownNow.Select(c => c.Field + ":" + c.Kind + ":" + (c.Colour ?? "")))).Append(". ");
                    continue;
                }
                DataReportPlan plan = v.FromData ? MadePlan(v.Made) : null;
                if (plan == null || plan.IsDetailsPage || !HasChartColumns(plan)) continue;
                List<DataReportChart> now = ChartsNow(pointedHere ? WithChartEdits(v, v.Ops, _ctx.Point.Edits, new List<string>()) : v.Ops, v.Made);
                sb.Append("CHARTS OF \"").Append(v.Report).Append("\": count-table columns ").Append(plan.Breakdowns.Count == 0 ? "none" : CountTablesText(plan))
                  .Append("; date columns for a line: ").Append(DateColumnsText(plan)).Append("; number columns for a bell curve: ").Append(NumberColumnsText(plan)).Append("; charts now")
                  .Append(pointedHere && _ctx.Point.Edits.Count > 0 ? " (with the user's changes on the picture)" : "").Append(": ")
                  .Append(now.Count == 0 ? "none" : string.Join(", ", now.Select(c => c.Field + ":" + c.Kind + ":" + (c.Colour ?? "")))).Append(". ");
            }

            if (_ctx.LastBatch.Count > 1)
            {
                sb.Append("THE LAST BATCH (the reports of the newest reply that showed versions): ")
                  .Append(string.Join(", ", _ctx.LastBatch.Select(n => "\"" + n + "\""))).Append(". ");
            }
            // Edit or ask on the picture (6-Nov-2026): the user clicked a part of a version's picture and asked about it
            if (_ctx.Point?.Version != null)
            {
                string chart = PointedChartField();
                sb.Append("THE USER IS POINTING AT a part of the picture of \"").Append(_ctx.Point.Version.Report).Append("\" version ").Append(_ctx.Point.Version.Version)
                  .Append(": ").Append(_ctx.Point.Part).Append(" (they clicked it in Edit or ask on the picture")
                  .Append(_ctx.Point.Edits.Count > 0 ? ", after changing it there themselves - the tool keeps those changes" : "")
                  .Append(chart == null ? "). Their message is about that part: call RedesignReport with that report's name and their words as the request. "
                                        : "). It is the chart of the column " + chart + ": for its kind, colour, or taking it off, call ChangeCharts with all the " +
                                          "report's charts after the change (CHARTS OF above); for anything else, call RedesignReport with their words. ");
            }

            sb.Append("RULES: ");
            sb.Append("When ONE .repx is uploaded with the message (a SYSTEM NOTE says so), call RedesignReport with that file name and the user's wishes as the request ")
              .Append("(leave the request empty when they only uploaded it or asked for a redesign or a new look). ");
            sb.Append("When SEVERAL reports are uploaded together, call RedesignReports ONCE with all of their names; it works on them at the same time. ");
            sb.Append("When the user asks for ANY change to a report - even one you think cannot be done - call RedesignReport with the report's name and their request in their own words; ")
              .Append("it builds the next version from the one the user sees and refuses what would change the report's content. ");
            sb.Append("REPORTS FROM DATA: when the user asks for a report, a list or a summary of records (\"make a report of all employees\", \"a staff list by department ")
              .Append("with gender and race\") and no .repx came with the message, call MakeReportFromData with their request in their own words - do not ask for a file ")
              .Append("and do not answer with a table in the chat. For a report made that way, a change to WHAT it lists (other or more columns, a filter, other totals or ")
              .Append("counts) = MakeReportFromData again with the whole new request (it makes a new report); a change to how it LOOKS = RedesignReport, as for any report. ");
            sb.Append("CHARTS: a report made from data (from the Adhoc Query lightbulb, or MakeReportFromData) can have charts on page 1, under the summary - one ")
              .Append("per count table as bars, bars across (lying across) or a pie, a line over time per date column (how many records each month), and a ")
              .Append("bell curve per number column (how its values spread: how many records in each range of values, with the bell from their average and ")
              .Append("spread) - each in a colour, drawn by the program from the report's own rows. \"Add charts\" with nothing named = ChangeCharts with ")
              .Append("\"suggested\"; any other chart wish (\"add a chart of gender\", \"make gender a pie\", \"Show Gender as a pie\", \"make race bars across\", ")
              .Append("\"add a line chart of the start dates\", \"add a bell curve of the salary\", \"make the race chart green\", \"take the charts off\") = ")
              .Append("ChangeCharts with ALL the charts the report should have after it, starting from CHARTS OF above. Keep each chart's colour unless the ")
              .Append("user names one: another kind keeps its colour, and many colours only when asked. A line needs a date column: a report without one can't ")
              .Append("have a line (say so: it needs a date in the report, e.g. Date Joined); a bell curve needs a number column (e.g. Basic Salary). ")
              .Append("A new colour for the WHOLE report (\"use green\") is RedesignReport: the charts in the main colour follow it by themselves. ")
              .Append("An UPLOADED report can have charts too (ChangeCharts, the same column:kind:colour list): at the top of page 1, above the list, each ")
              .Append("counting one of its printed columns (CHARTS OF lists them) as bars, bars across or a pie - no line: its dates may be text when it ")
              .Append("prints; no bell curve: the curve is worked out from the report's own rows, and an uploaded report only gets its rows when it prints. ")
              .Append("For a line or bell curve wish on an uploaded report still call ChangeCharts with it: it answers why not and which columns to offer ")
              .Append("instead - never offer a chart of a date, a name or a number there (each value would get its own bar). ")
              .Append("Its charts count the report's real rows when it prints on the site; the picture in the chat has made-up rows, so its charts count ")
              .Append("those. \"Add charts\" with nothing named = ChangeCharts with \"suggested\": on an uploaded report it asks which column, with buttons ")
              .Append("for the likeliest few; the user's answer to \"Which column should the chart count?\" (a column's title, clicked or typed) = ChangeCharts with the charts it has now plus ")
              .Append("that column as bars. When a .repx is uploaded together with a chart wish, call RedesignReport for it first (with their other wishes, or ")
              .Append("empty), then ChangeCharts. The charts' size and place are fixed: say so in one sentence when asked. ")
              .Append("\"No, thanks\" under a charts question = ShowVersionAgain (the report as it is, under your answer), then one short friendly sentence. ");
            // 23-Nov-2026: a version sent from the lightbulb's popup ("Send to AI Pal") lacks what the user asked for here before
            sb.Append("THE QUESTION UNDER A VERSION SENT FROM THE LIGHTBULB (\"").Append(EarlierChangesQuestion).Append(" (...)\"): \"").Append(EarlierChangesYes)
              .Append(" (...)\" = RedesignReport for that report with the words in the brackets as the request (the user's own earlier changes, made again on ")
              .Append("the version they sent); \"").Append(EarlierChangesNo).Append("\" = ShowVersionAgain (that version, under your answer), then one short ")
              .Append("sentence: the version stays as they sent it. ");
            sb.Append("A change asked after a batch (e.g. \"make all the titles bigger\") is for EVERY report of the last batch unless the user names some: ")
              .Append("call RedesignReports with all of their names and the request. ");
            sb.Append("When the user asks to undo or go back, call GoBackToVersion (undo = the version before the one the user sees). ");
            sb.Append("THE QUESTION UNDER A FIRST VERSION (\"Would you like to see other looks, or add ...?\"), the user's button: \"See other looks\" = ShowLooks; ")
              .Append("\"Add summary boxes\" = RedesignReport for that report with \"Add summary boxes\"; \"Add pills\" = call NO tool yet: ask in one short ")
              .Append("question which column(s) should get pills (suggest the columns of short codes the tool named, if any) and which colours - for codes ")
              .Append("you may offer to pick distinct colours; for numbers ask the limits (e.g. what counts as high) - then, with their answer, call ")
              .Append("RedesignReport with their words; \"No, thanks\" = ShowVersionAgain, then one short friendly sentence. ");
            sb.Append("LOOKS: when the user asks to see the looks, styles or options (\"show me the looks\", \"See other looks\"), call ShowLooks for that report (the one uploaded with ")
              .Append("the message, else the one worked on last, or the one they name): it lays it out in each look side by side and adds the choice buttons. ")
              .Append("When the user picks a look (\"use the Soft look\", \"Use the Minimal look\", \"go with Banded\"), call UseLook with it - also when a report is ")
              .Append("uploaded with words that name a look (UseLook then restyles the upload, instead of RedesignReport); \"back to the default look\" = UseLook ")
              .Append("with \"default\". \"Keep <look>\" needs no tool: say in one sentence that it stays. A look picked in the chat is for THIS chat only: the ")
              .Append("default look for everyone is changed only in the agent's Report Design settings - never say you changed it. ");
            sb.Append("DESIGN TEMPLATES: the user can give a PDF or a picture of a report design they like and ask to copy its design, look or style, or to use it as a template - ")
              .Append("then call UseDesignTemplate with that file's name FIRST, and then RedesignReports (or RedesignReport) for the reports with an empty request ")
              .Append("(the reports uploaded with it, or all of the last batch). Only the LOOK is copied, never its words or data. ")
              .Append("When a PDF or picture comes together with reports and the user does not say what it is for, do not redesign yet: ask whether to copy its design, ")
              .Append("offering the two choices \"Yes, copy its design\" and \"No, use the house style\". ")
              .Append("When the user says to stop using the template (or that PDF, or that design), call StopDesignTemplate. ")
              .Append("Under a template's card there is a Save as house style button: anyone may press it to make that design the agent's house style for everyone. ");
            sb.Append("SCREENSHOTS OF PROBLEMS: the user can send a picture (or PDF) of a report version - maybe printed with real data, maybe with circles or arrows - ")
              .Append("and say what is wrong (\"the names are cut off\", \"fix this\"). Then call RedesignReport with that report's name (the one they name, or whose title ")
              .Append("shows in the picture; ask if you can't tell), their words as the request, and screenshot = the picture's file name. It is NOT a design template then. ")
              .Append("When a picture comes with no words that say whether it is a design to copy or something to fix, ask which. ");
            sb.Append("When the user asks what you can change, answer from the lists above without calling a tool. ");
            sb.Append("If the tool's answer starts with REFUSED, the reason is already shown to the user in a red box: write one short sentence on what you can do instead. ");
            sb.Append("SUB-REPORTS: a report can print sub-reports that are in the site's report folder. Only when the user asks for a report AND its ")
              .Append("sub-reports, pass includeSubReports = true. Otherwise only the report is restyled and the tool says which sub-reports it found: ask the ")
              .Append("user in one short sentence whether to restyle them too (the choice buttons are added automatically). When the user says yes (\"Yes, ")
              .Append("restyle them too\") or asks for the sub-reports, or the remaining ones, call RedesignSubReports with the report's name; for \"No, just ")
              .Append("this report\" do nothing more. When the tool says some sub-reports were not taken, ask the user to upload them (several can go in one ")
              .Append("message); when it says a sub-report is also printed by other reports, tell the user that copying it into the site changes those too. ");
            sb.Append("After new versions, write 1-3 short sentences in plain words saying what changed, from the tool's summary. ")
              .Append("The pictures, the version switch, Side by side and the Download buttons are shown automatically under your reply (and a .zip of several reports in its download row) - ")
              .Append("do not describe the pictures, list item names, coordinates or colour codes, or paste file contents. ");
            sb.Append("Write the reply as simple HTML (<p>, <b>, <ul><li>), never markdown. Never say a version was made unless the tool made it.");
            if (_ctx.Uploads.Count > 0)
            {
                sb.Append(" The user uploaded ").Append(_ctx.Uploads.Count == 1 ? "the report " : _ctx.Uploads.Count + " reports: ")
                  .Append(string.Join(", ", _ctx.Uploads.Select(u => "\"" + u.Name + "\""))).Append(" WITH this message.");
            }
            if (_ctx.DesignFiles.Count > 0)
            {
                sb.Append(" A PDF or picture came WITH this message too: ").Append(string.Join(", ", _ctx.DesignFiles.Select(u => "\"" + u.Name + "\""))).Append('.');
            }
            return sb.ToString();
        }

        [KernelFunction]
        [Description("Make the next version of ONE report (.repx). The first version applies the agent's house style (or this chat's design template, when one is in use); later versions apply the user's change request to the version the user sees - including summary boxes (a dashboard of the report's own grand totals at the top, one box per total) and pills (values on coloured tags, coloured by their value). To colour values by NUMBER, the request must give the limits (e.g. \"0 green, 1-2 amber, 3 or more red\"): if the user gave none, ask them first - you may offer a few choices - instead of calling this. The picture, comparison and download are shown to the user automatically. Returns a short summary to write the reply from. For several reports at once, use RedesignReports.")]
        public async Task<string> RedesignReport(
            [Description("The report's file name, e.g. \"AD_EMPE_BANK.repx\". Leave empty for the report uploaded with this message, or the one worked on last.")] string reportName,
            [Description("The user's wish in their own words, e.g. \"make the title bigger\". Leave empty for the first restyle with the house style.")] string request = null,
            [Description("The file name of a picture (or PDF) the user sent that shows what is wrong with this report - a screenshot, maybe printed with real data, maybe with their circles or arrows. Leave empty when there is none.")] string screenshot = null,
            [Description("true only when the user asked for the report's sub-reports too (e.g. \"restyle this report and its sub-reports\"); otherwise false - the tool then says which sub-reports it found, to ask the user about.")] bool includeSubReports = false)
        {
            PluginLogs.Write("[Report] RedesignReport CALLED report=\"" + (reportName ?? "") + "\" request=\"" + OneLine(request, 300) + "\"" +
                             (string.IsNullOrWhiteSpace(screenshot) ? "" : " screenshot=\"" + CleanName(screenshot) + "\"") +
                             (includeSubReports ? " with its sub-reports" : "") + UploadsLog());
            // A report uploaded now that prints sub-reports from the site's report folder: restyled with it, as one batch,
            // when the user asked for them (4-Nov-2026); else the reply asks (the user: the agent should suggest it, not just
            // go ahead - they cost a report each and can be printed by other reports too). Never for a screenshot's fix.
            if (string.IsNullOrWhiteSpace(screenshot) && includeSubReports)
            {
                string asked = CleanName(reportName);
                ReportFile up;
                lock (_gate)
                {
                    up = asked.Length == 0 ? _ctx.Upload : _ctx.Uploads.FirstOrDefault(u => Key(u.Name) == Key(asked));
                }
                if (up != null && FindSubReports(new List<string> { CleanName(up.Name) }, MaxChangesPerTurn, new List<string>()).Count > 0)
                {
                    return await BatchAsync(new List<string> { CleanName(up.Name) }, request, true);
                }
            }
            lock (_gate)
            {
                if (++_changes > MaxChangesPerTurn)
                {
                    return "ERROR: that is enough report changes for one message. Ask the user to send the next change in a new message.";
                }
            }
            Outcome o = await RedesignOneAsync(reportName, request, screenshot);
            string ask = o.Version != null && string.IsNullOrWhiteSpace(screenshot) ? AskAboutSubReports(new List<string> { o.Name }, new[] { o }) : "";
            lock (_gate)
            {
                if (o.Version != null && o.Template != null) _html.Append(TemplateNoteHtml(o.Template));
                Commit(o, false);
                if (ask.Length > 0) o.Reply += " " + ask;
                // A report's first version: the other looks are one click away (as the approved prototype offers them) -
                // unless the sub-reports question already holds the choice buttons. Once per chat (the user, 5-Nov-2026: on
                // every new report it gets annoying), and not once the chat has seen the looks or picked one.
                if (o.Version != null && o.First && o.Template == null && string.IsNullOrWhiteSpace(screenshot) && !ask.StartsWith(SubsFoundTag, StringComparison.Ordinal) &&
                    !_ctx.LooksOffered && _ctx.ChatLook == null && _ctx.Previews.Count == 0)
                {
                    o.Reply += " " + OfferLooks(o.Version.Look, CanAddBoxes(o.Built), ReportDesigner.CodeColumns(o.Built?.Repx, _ctx.TrustedFolders));
                    _ctx.LooksOffered = true;
                }
            }
            return o.Reply;
        }

        /// <summary>What CopySavedTemplateAsync made: the new .repx, or why there is none.</summary>
        public sealed class TemplateCopy
        {
            public byte[] Repx;
            public string Problem;
            public string Summary;
        }

        /// <summary>
        /// A report made OUTSIDE any chat, given the agent's saved design template (19-Nov-2026, round 2 of the Adhoc Query
        /// lightbulb's report: QueryReportDesign draws it in the house look, then this copies the template onto it): the same
        /// first version an upload gets here - the designer with the template's picture, then the check rounds. No card and no
        /// marker: the caller keeps the file. Nothing is copied when the context's style has no saved template.
        /// </summary>
        public async Task<TemplateCopy> CopySavedTemplateAsync(string name, byte[] repx)
        {
            if (_ctx.Style?.TemplateJpeg == null) return new TemplateCopy { Problem = "the agent has no saved design template" };
            lock (_gate)
            {
                _ctx.Uploads.Clear();
                _ctx.Uploads.Add(new ReportFile { Name = name, Bytes = repx });
                _changes++;
            }
            PluginLogs.Write("[Report] \"" + name + "\" copies the saved design template \"" + _ctx.Style.TemplateName + "\" outside a chat (the lightbulb's report)");
            Outcome o = await RedesignOneAsync(name, null);
            if (o.Version == null || o.Built?.Repx == null) return new TemplateCopy { Problem = o.Problem ?? OneLine(o.Reply, 200) };
            return new TemplateCopy { Repx = o.Built.Repx, Summary = OneLine(o.Reply, 300) };
        }

        [KernelFunction]
        [Description("Lay ONE report out in each preset look (Classic, Minimal, Banded, Soft) side by side, for the user to pick one for this chat. Call it when the user asks to see the looks, styles or options. The look the report is in now is shown as it is; the others are drawn now. Adds the choice buttons itself. Picking one is UseLook.")]
        public async Task<string> ShowLooks(
            [Description("The report's file name. Leave empty for the report uploaded with this message, or the one worked on last.")] string reportName = null)
        {
            PluginLogs.Write("[Report] ShowLooks CALLED report=\"" + (reportName ?? "") + "\"" + UploadsLog());
            string saved = SavedTemplateWins();
            if (saved != null) return saved;

            // The report, and the version the user sees: an upload without one gets its first version now, as any upload does.
            string asked = CleanName(reportName);
            ReportFile upload;
            lock (_gate)
            {
                upload = asked.Length == 0 ? _ctx.Upload : _ctx.Uploads.FirstOrDefault(u => Key(u.Name) == Key(asked));
                if (upload == null && asked.Length == 0 && _ctx.Uploads.Count > 1) upload = _ctx.Uploads[0];
            }
            string firstReply = "";
            if (upload != null)
            {
                bool carryOn;
                lock (_gate)
                {
                    ReportVersion earlier = Current(upload.Name);
                    carryOn = earlier != null && earlier.Original == ShortHash(upload.Bytes);
                }
                if (!carryOn)
                {
                    lock (_gate)
                    {
                        if (++_changes > MaxChangesPerTurn) return "ERROR: that is enough report changes for one message. Ask the user to send the next change in a new message.";
                    }
                    Outcome first = await RedesignOneAsync(CleanName(upload.Name), null);
                    lock (_gate)
                    {
                        Commit(first, false);
                    }
                    if (first.Version == null) return first.Reply;
                    firstReply = first.Reply + " ";
                }
                asked = CleanName(upload.Name);
            }
            ReportVersion cur;
            ReportFile original;
            lock (_gate)
            {
                // the report worked on last - a report, not a sub-report the agent took from the site (a batch that showed a
                // report with its sub-reports lists the sub-reports last)
                if (asked.Length == 0 && _ctx.Versions.Count > 0) asked = (_ctx.Versions.LastOrDefault(v => string.IsNullOrEmpty(v.Main)) ?? _ctx.Versions.Last()).Report;
                cur = Current(asked);
                original = cur == null ? null : OriginalFor(cur.Report, cur.Original);
            }
            if (cur == null)
            {
                return "ERROR: no report has been restyled in this chat yet" + (asked.Length > 0 ? " (nothing called " + asked + ")" : "") +
                       ". Ask the user to upload the report (.repx) to see it in each look.";
            }
            if (original == null)
            {
                return "ERROR: the original file of " + cur.Report + " is no longer in this conversation. Ask the user to upload it again.";
            }
            string now = LookOf(cur);
            List<string> others = ReportLooks.Keys.Where(k => k != now).ToList();
            lock (_gate)
            {
                if (_changes + others.Count > MaxChangesPerTurn)
                {
                    return firstReply + "ERROR: that is enough report changes for one message. Ask the user to ask for the looks again in a new message.";
                }
                _changes += others.Count;
            }

            // The other looks at the same time, each from the original in its look, without check rounds (the one the user
            // picks gets them - the user's choice, 4-Nov-2026: about half the cost).
            var sw = Stopwatch.StartNew();
            var drawn = new Outcome[others.Count];
            using (var slots = new SemaphoreSlim(ParallelReports))
            {
                await Task.WhenAll(others.Select(async (k, i) =>
                {
                    await slots.WaitAsync();
                    try { drawn[i] = await RedesignOneAsync(cur.Report, null, null, new LookJob { Look = k, Preview = true }); }
                    finally { slots.Release(); }
                }));
            }
            byte[] nowPng = null;
            if (now != null)
            {
                try
                {
                    string unused;
                    nowPng = Rebuild(cur, out unused).Png;
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] ShowLooks: version " + cur.Version + " of \"" + cur.Report + "\" not drawn: " + ex.Message);
                }
            }
            var previews = new LookPreviews { Report = cur.Report, Original = cur.Original, Version = cur.Version };
            var failed = new List<string>();
            for (int i = 0; i < others.Count; i++)
            {
                if (drawn[i]?.PreviewOps != null) previews.Ops[others[i]] = drawn[i].PreviewOps;
                else failed.Add(ReportLooks.Name(others[i]) + (drawn[i]?.Problem != null ? " (" + drawn[i].Problem + ")" : ""));
            }
            PluginLogs.Write("[Report] ShowLooks \"" + cur.Report + "\": " + previews.Ops.Count + " look(s) drawn in " + sw.ElapsedMilliseconds + "ms" +
                             (failed.Count > 0 ? ", not drawn: " + string.Join(", ", failed) : ""));
            string chatLook = EffectiveLook();
            lock (_gate)
            {
                _html.Append(LooksHtml(cur, now, nowPng, others.Select((k, i) => new KeyValuePair<string, Outcome>(k, drawn[i])).ToList(), chatLook));
                _markers.Append(PreviewsMarkerFor(previews));
                List<string> choices = ReportLooks.Keys.Where(k => k != now && previews.Ops.ContainsKey(k)).Select(k => "Use the " + ReportLooks.Name(k) + " look").ToList();
                if (now != null) choices.Add("Keep " + ReportLooks.Name(now));
                if (choices.Count > 0) _markers.Append("<!--" + AzureOpenAIService.OptionsMarker + ":Which look for this chat?::" + string.Join("|", choices) + "-->");
            }
            return firstReply + cur.Report + " is shown to the user in each look, side by side" +
                   (now != null ? ": " + ReportLooks.Name(now) + " is version " + cur.Version + ", the one they see now, and " : ": ") +
                   string.Join(", ", previews.Ops.Keys.Select(ReportLooks.Name)) + " were drawn now from the original, all in the main colour, font and logo. " +
                   (failed.Count > 0 ? "Not drawn: " + string.Join(", ", failed) + ". " : "") +
                   "Ask in one short sentence which look they want for this chat; the choice buttons are added under the reply automatically - do not add your " +
                   "own, and do not describe the pictures. Picking one makes it the next version (UseLook).";
        }

        [KernelFunction]
        [Description("Use a preset look in THIS chat - classic, minimal, banded or soft, or \"default\" for the agent's default look - and make the next version of the reports in it: the reports uploaded with this message, else every report of the last batch, else the report worked on last (or the ones named). Reports restyled later in this chat get it too. Call it when the user picks a look (\"use the Soft look\", \"Use the Minimal look\", \"back to the default look\").")]
        public async Task<string> UseLook(
            [Description("classic, minimal, banded or soft - or default, for the agent's default look.")] string look,
            [Description("The reports' file names separated by commas. Leave empty for the reports described above.")] string reportNames = null)
        {
            PluginLogs.Write("[Report] UseLook CALLED look=\"" + (look ?? "") + "\" reports=\"" + OneLine(reportNames, 300) + "\"" + UploadsLog());
            string k = ReportLooks.Normalise(look);
            if (k == null && !Regex.IsMatch((look ?? "").Trim(), @"^(|default|the default|house|settings|back|normal)(\s+look)?$", RegexOptions.IgnoreCase))
            {
                return "ERROR: \"" + look + "\" is not one of the looks (Classic, Minimal, Banded, Soft). Ask the user which one they mean.";
            }
            string saved = SavedTemplateWins();
            if (saved != null) return saved;
            string target = k ?? ReportLooks.Normalise(_ctx.Style.Look) ?? ReportLooks.Default;
            bool hadTemplate;
            lock (_gate)
            {
                hadTemplate = _ctx.ChatTemplate != null || (_template != null && !_template.Saved);
                _lookNow = k;
                _lookSet = true;
                _markers.Append(LookMarkerFor(k));
                // A look picked in a chat that copies its own design template: the look from now on (no template is saved -
                // SavedTemplateWins said so).
                if (hadTemplate) _markers.Append(TemplateMarkerFor(null, null, false));
                _template = null;
                _templateLoaded = true;
            }
            string what = (k == null ? "This chat is back on the agent's default look, " + ReportLooks.Name(target) + "."
                                     : "This chat now uses the " + ReportLooks.Name(k) + " look (this chat only; the default for everyone stays " +
                                       ReportLooks.Name(_ctx.Style.Look) + " in the agent's settings).") +
                          (hadTemplate ? " Its design template is no longer used." : "") + " Reports restyled later in this chat get it too. ";

            List<string> names = SplitNames(reportNames);
            lock (_gate)
            {
                if (names.Count == 0)
                {
                    names = _ctx.Uploads.Count > 0 ? _ctx.Uploads.Select(u => CleanName(u.Name)).ToList()
                          : _ctx.LastBatch.Count > 1 ? _ctx.LastBatch.ToList()
                          : _ctx.Versions.Count > 0 ? new List<string> { (_ctx.Versions.LastOrDefault(v => string.IsNullOrEmpty(v.Main)) ?? _ctx.Versions.Last()).Report }
                          : new List<string>();
                }
            }
            if (names.Count == 0) return what + "No report has been uploaded in this chat yet: tell the user, and that the next one they upload gets this look.";

            // A report already in that look (and not uploaded again now) needs no new version.
            var todo = new List<string>();
            var already = new List<string>();
            lock (_gate)
            {
                foreach (string n in names)
                {
                    ReportVersion v = Current(n);
                    bool uploadedNow = _ctx.Uploads.Any(u => Key(u.Name) == Key(n) && (v == null || v.Original != ShortHash(u.Bytes)));
                    if (v != null && !uploadedNow && LookOf(v) == target) already.Add(v.Report + " (version " + v.Version + ")");
                    else todo.Add(n);
                }
            }
            if (todo.Count == 0) return what + "Already in the " + ReportLooks.Name(target) + " look: " + string.Join(", ", already) + " - no new version. Tell the user.";
            List<string> now, later;
            lock (_gate)
            {
                int room = Math.Max(0, MaxChangesPerTurn - _changes);
                now = todo.Take(room).ToList();
                later = todo.Skip(now.Count).ToList();
                _changes += now.Count;
            }
            if (now.Count == 0) return what + "ERROR: that is enough report changes for one message. Ask the user to send the next change in a new message.";

            var sw = Stopwatch.StartNew();
            Dictionary<string, Outcome> byKey = await RunStagesAsync(now, null, n => new LookJob { Look = target, StartOps = PreviewOps(n, target) });
            string tail = already.Count > 0 ? " Already in that look (no new version): " + string.Join(", ", already) + "." : "";
            if (now.Count == 1 && later.Count == 0)
            {
                Outcome o = byKey[Key(now[0])];
                string ask = o.Version != null && o.Uploaded ? AskAboutSubReports(new List<string> { o.Name }, new[] { o }) : "";
                lock (_gate)
                {
                    Commit(o, false);
                }
                return what + o.Reply + tail + (ask.Length > 0 ? " " + ask : "");
            }
            string asks = AskAboutSubReports(now.Where(n => byKey[Key(n)].Version != null && byKey[Key(n)].Uploaded).ToList(), byKey.Values);
            return what + BatchReply(now, byKey, new List<SubFound>(), new List<string>(), later, sw.ElapsedMilliseconds) + tail + (asks.Length > 0 ? " " + asks : "");
        }

        [KernelFunction]
        [Description("Make the next version of SEVERAL reports at once (up to 10), working on them at the same time: the reports uploaded together, or every report of the last batch for a follow-up such as \"make all the titles bigger\". The pictures and downloads are shown to the user automatically, one tile per report. Returns a short summary to write the reply from.")]
        public async Task<string> RedesignReports(
            [Description("The reports' file names separated by commas, e.g. \"AD_EMPE_BANK.repx, RPT_TMS_TOT_HRS.repx\".")] string reportNames,
            [Description("The user's wish in their own words, the same for every report. Leave empty for the first restyle (the house style, or the design template in use).")] string request = null,
            [Description("true only when the user asked for the reports' sub-reports too; otherwise false - the tool then says which sub-reports it found, to ask the user about.")] bool includeSubReports = false)
        {
            PluginLogs.Write("[Report] RedesignReports CALLED reports=\"" + OneLine(reportNames, 600) + "\" request=\"" + OneLine(request, 300) + "\"" +
                             (includeSubReports ? " with their sub-reports" : "") + UploadsLog());
            List<string> names = SplitNames(reportNames);
            if (names.Count == 0)
            {
                names = _ctx.Uploads.Count > 0 ? _ctx.Uploads.Select(u => CleanName(u.Name)).ToList() : _ctx.LastBatch.ToList();
            }
            if (names.Count == 0)
            {
                return "ERROR: no reports were named, and none were uploaded with this message. Ask the user which reports to redesign.";
            }
            return await BatchAsync(names, request, includeSubReports);
        }

        [KernelFunction]
        [Description("Restyle the sub-reports that reports print (taken from the site's report folder) to match them, and show each report again with its new sub-reports inside. Call it when the user says yes to restyling the sub-reports (\"Yes, restyle them too\"), or asks for a report's sub-reports or the remaining ones.")]
        public async Task<string> RedesignSubReports(
            [Description("The reports whose sub-reports to restyle (the main reports), separated by commas. Leave empty for the reports of the last batch.")] string reportNames = null)
        {
            PluginLogs.Write("[Report] RedesignSubReports CALLED reports=\"" + OneLine(reportNames, 600) + "\"");
            List<string> names = SplitNames(reportNames);
            if (names.Count == 0) names = _ctx.LastBatch.Where(n => MainOf(n) == null).ToList();
            var roots = new List<SubFound>();
            foreach (string n in names)
            {
                ReportVersion current;
                ReportFile original;
                lock (_gate)
                {
                    current = Current(n);
                    original = current == null ? null : OriginalFor(current.Report, current.Original);
                }
                if (current != null && original != null) roots.Add(new SubFound { Name = current.Report, Source = original, Depth = 0 });
            }
            if (roots.Count == 0)
            {
                return "ERROR: there is no version of " + (names.Count > 0 ? string.Join(", ", names) : "any report") + " in this chat yet. Ask the user which report they mean.";
            }
            var notes = new List<string>();
            int room;
            lock (_gate)
            {
                room = Math.Max(0, MaxChangesPerTurn - _changes);
            }
            List<SubFound> subs = FindSubReportsOf(roots, room, notes);
            if (subs.Count == 0)
            {
                return "NO SUB-REPORTS TO DO: " + (notes.Count > 0 ? string.Join(" ", notes) : "these reports print no sub-reports from the site's report folder, or they were all restyled already.") +
                       " Tell the user in one short sentence.";
            }
            lock (_gate)
            {
                _changes += subs.Count;
                foreach (SubFound s in subs)
                {
                    _fetched[Key(s.Name)] = s.Source;
                    _mainOf[Key(s.Name)] = s.Main;
                }
            }
            PluginLogs.Write("[Report] sub-reports taken from the site: " + string.Join(", ", subs.Select(s => s.Name + " (in " + s.Main + ")")));
            var sw = Stopwatch.StartNew();
            Dictionary<string, Outcome> byKey = await RunStagesAsync(subs.Select(s => s.Name).ToList(), null);

            // Each report again, the version the user sees, with its new sub-reports inside - not a new version (nothing in
            // it changed); "Before" shows it with the old ones.
            foreach (SubFound root in roots)
            {
                var o = new Outcome { Name = root.Name };
                try
                {
                    ReportVersion current;
                    lock (_gate)
                    {
                        current = Current(root.Name);
                    }
                    XtraReport rep = ReportDesigner.Open(root.Source.Bytes, _ctx.TrustedFolders);
                    ReportDesigner.Snap before = ReportDesigner.Snapshot(rep);
                    o.CheckedLine = ReportDesigner.CheckedSentence(rep);
                    o.Built = Build(root.Source.Bytes, current.Ops, before, SubsFor(root.Name, root.Source, false));
                    o.BeforePng = Build(root.Source.Bytes, current.Ops, before, SubsFor(root.Name, root.Source, true)).Png;
                    o.BeforeLabel = "the old sub-reports";
                    o.Version = current.ShownAgain();
                    lock (_gate)
                    {
                        _ctx.Versions.Add(o.Version);
                    }
                    o.Reply = "shown again with its new sub-reports inside";
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] \"" + root.Name + "\" could not be shown with its sub-reports: " + ex.Message);
                    o.Problem = "it could not be drawn with its new sub-reports (" + OneLine(ex.Message, 120) + ")";
                }
                byKey[Key(root.Name)] = o;
            }
            List<string> all = roots.Select(r => r.Name).Concat(subs.Select(s => s.Name)).ToList();
            string reply = BatchReply(all, byKey, subs, notes, new List<string>(), sw.ElapsedMilliseconds);
            return reply + " The reports themselves did not change: they are shown again with their new sub-reports inside (Before = with the old ones).";
        }

        // The sub-reports reports print that could be restyled with them (first versions of reports uploaded now, the site's
        // own copies): a line for the tool's answer saying which, and the choice buttons under the reply ("" when none). The
        // user's choice: the agent asks first.
        private string AskAboutSubReports(List<string> mains, IEnumerable<Outcome> cards = null)
        {
            var notes = new List<string>();
            List<SubFound> found = FindSubReports(mains, int.MaxValue, notes);
            if (found.Count == 0) return string.Join(" ", notes);
            // each report's card says, under its picture, that the sub-report parts in it aren't restyled yet (17-Nov-2026)
            foreach (Outcome card in (cards ?? Enumerable.Empty<Outcome>()).Where(c => c != null && c.Version != null))
            {
                List<SubFound> inside = found.Where(s => s.Depth == 1 && Key(s.Main) == Key(card.Name)).ToList();
                if (inside.Count > 0) card.SubsNote = SubsNoteFor(inside);
            }
            string which = string.Join("; ", found.GroupBy(s => s.Main, StringComparer.OrdinalIgnoreCase)
                                                  .Select(g => g.Key + " prints " + string.Join(", ", g.Select(s => s.Name))));
            lock (_gate)
            {
                _markers.Append("<!--" + AzureOpenAIService.OptionsMarker + ":Restyle the sub-reports too?::Yes, restyle them too|No, just this report-->");
            }
            PluginLogs.Write("[Report] sub-reports found, asking first: " + which);
            return SubsFoundTag + " (not restyled): " + which + " - in the site's report folder (" + found.Count + " more report" + (found.Count == 1 ? "" : "s") +
                   "). ASK the user in one short sentence whether to restyle them too, so they match; the choice buttons (\"Yes, restyle them too\" / " +
                   "\"No, just this report\") are added under the reply automatically - do not add your own. " + string.Join(" ", notes.Where(n => n.StartsWith("SHARED") || n.StartsWith("DEEPER"))
                   .Select(n => "Mention this in the question: " + n));
        }

        // The line under a first version's picture while its sub-reports wait for the user's answer, named by their own titles:
        // "The Company Objectives parts are sub-reports, not restyled yet. Click "Yes, restyle them too" to restyle them."
        private string SubsNoteFor(List<SubFound> inside)
        {
            List<string> titles = inside.Select(s => ReportDesigner.FirstTitle(s.Source.Bytes, _ctx.TrustedFolders))
                                        .Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            string which = titles.Count == 0 ? "The sub-report parts are"
                         : "The " + (titles.Count == 1 ? titles[0] : string.Join(", ", titles.Take(titles.Count - 1)) + " and " + titles[titles.Count - 1]) + " parts are sub-reports,";
            return which + " not restyled yet. Click \"Yes, restyle them too\" to restyle them.";
        }

        // Several reports at once, and - when the user asked for them - the sub-reports they print from the site's report
        // folder (first versions of reports uploaded now): one reply with a tile each - each report, then its sub-reports.
        private async Task<string> BatchAsync(List<string> names, string request, bool includeSubReports)
        {
            List<string> now, later;
            lock (_gate)
            {
                int room = Math.Max(0, MaxChangesPerTurn - _changes);
                now = names.Take(room).ToList();
                later = names.Skip(now.Count).ToList();
                _changes += now.Count;
            }
            if (now.Count == 0)
            {
                return "ERROR: that is enough report changes for one message. Ask the user to send the next change in a new message.";
            }
            var notes = new List<string>();
            var subs = new List<SubFound>();
            if (includeSubReports)
            {
                int subRoom;
                lock (_gate)
                {
                    subRoom = Math.Max(0, MaxChangesPerTurn - _changes);
                }
                subs = FindSubReports(now, subRoom, notes);
                lock (_gate)
                {
                    _changes += subs.Count;
                    foreach (SubFound s in subs)
                    {
                        _fetched[Key(s.Name)] = s.Source;
                        _mainOf[Key(s.Name)] = s.Main;
                    }
                }
                if (subs.Count > 0)
                {
                    PluginLogs.Write("[Report] sub-reports taken from the site: " + string.Join(", ", subs.Select(s => s.Name + " (in " + s.Main + ")")));
                }
            }
            List<string> all = now.Concat(subs.Select(s => s.Name)).ToList();
            var sw = Stopwatch.StartNew();
            Dictionary<string, Outcome> byKey = await RunStagesAsync(all, request);
            string ask = includeSubReports ? "" : AskAboutSubReports(now.Where(n => byKey[Key(n)].Version != null).ToList(), byKey.Values);
            return BatchReply(all, byKey, subs, notes, later, sw.ElapsedMilliseconds) + (ask.Length > 0 ? " " + ask : "");
        }

        // Reports worked on in stages: the deepest sub-reports first and the reports that print them last, so a report's
        // picture shows the new versions of what prints inside it. Within a stage several at once. By report key.
        // jobFor: each report's preset look (UseLook), or null.
        private async Task<Dictionary<string, Outcome>> RunStagesAsync(List<string> all, string request, Func<string, LookJob> jobFor = null)
        {
            Func<string, int> depth = n =>
            {
                int d = 0;
                string at = n;
                for (int hop = 0; hop < 6; hop++)
                {
                    string main = MainOf(at);
                    if (main == null || Key(main) == Key(at) || !all.Any(a => Key(a) == Key(main))) break;
                    d++;
                    at = main;
                }
                return d;
            };
            Dictionary<string, int> depthOf = all.ToDictionary(n => Key(n), n => depth(n));
            var byKey = new Dictionary<string, Outcome>();
            foreach (int stage in depthOf.Values.Distinct().OrderByDescending(d => d))
            {
                List<string> these = all.Where(n => depthOf[Key(n)] == stage).ToList();
                var got = new Outcome[these.Count];
                using (var slots = new SemaphoreSlim(ParallelReports))
                {
                    await Task.WhenAll(these.Select(async (n, i) =>
                    {
                        await slots.WaitAsync();
                        try { got[i] = await RedesignOneAsync(n, request, null, jobFor?.Invoke(n)); }
                        finally { slots.Release(); }
                    }));
                }
                for (int i = 0; i < these.Count; i++) byKey[Key(these[i])] = got[i];
            }
            return byKey;
        }

        // One reply for several reports: the tiles (each report, then the sub-reports it prints, and theirs) under one check
        // line, and the tool's answer to write the reply from.
        private string BatchReply(List<string> all, Dictionary<string, Outcome> byKey, List<SubFound> subs, List<string> notes, List<string> later, long ms)
        {
            var order = new List<string>();
            Action<string> visit = null;
            visit = n =>
            {
                if (order.Any(x => Key(x) == Key(n))) return;
                order.Add(n);
                foreach (string s in all.Where(a => Key(MainOf(a) ?? "") == Key(n))) visit(s);
            };
            foreach (string n in all.Where(a => MainOf(a) == null || !all.Any(x => Key(x) == Key(MainOf(a))))) visit(n);
            foreach (string n in all) visit(n);
            Outcome[] outcomes = order.Select(n => byKey[Key(n)]).ToArray();
            List<Outcome> made = outcomes.Where(o => o.Version != null).ToList();
            DesignTemplate tpl = made.Select(o => o.Template).FirstOrDefault(t => t != null);
            PluginLogs.Write("[Report] batch of " + all.Count + (subs.Count > 0 ? " (" + subs.Count + " sub-reports)" : "") + ": " + made.Count + " made, " +
                             ms + "ms" + (later.Count > 0 ? ", " + later.Count + " over the limit" : ""));

            var reply = new StringBuilder();
            lock (_gate)
            {
                // One reply for the batch: the template line, one check line for all of them, then a tile per report in the
                // order asked - a red one for a report that could not be done.
                _html.Append("<div class=\"aipal-rpt-batch\" style=\"margin-top:10px;\">");
                if (tpl != null) _html.Append(TemplateNoteHtml(tpl));
                if (made.Count > 0)
                {
                    _html.Append("<p style=\"display:flex;align-items:flex-start;gap:6px;font-size:.9em;color:#22412F;margin:0 0 10px;\">").Append(IconCheck).Append("<span>")
                         .Append(Enc(made.Count == 1 ? made[0].CheckedLine : "Checked: in each of the " + made.Count + " reports, every item, the script and the parameters are unchanged."))
                         .Append("</span></p>");
                }
                _html.Append("<div class=\"aipal-rpt-grid\" style=\"display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:10px;align-items:start;\">");
                foreach (Outcome o in outcomes) Commit(o, true);
                _html.Append("</div></div>");

                reply.Append(made.Count == 0
                    ? "No new versions were made. "
                    : "New versions of " + made.Count + " report" + (made.Count == 1 ? " is" : "s are") + " ready and shown to the user (a tile each with its picture, " +
                      "version switch, Side by side and Download; the reply's download row also has a .zip of all of them). ");
                foreach (Outcome o in outcomes)
                {
                    string main = MainOf(o.Name);
                    reply.Append(o.Name).Append(main != null ? " (a sub-report printed inside " + main + ")" : "").Append(": ")
                         .Append(o.Version != null ? "version " + o.Version.Version + " - " + o.Version.Summary : o.Problem ?? o.Refusal ?? "no change").Append(". ");
                }
                if (subs.Count > 0)
                {
                    reply.Append("The sub-reports were taken from the site's report folder by the program and restyled to match; the reports' pictures show them inside. ");
                }
                foreach (string note in notes) reply.Append(note).Append(' ');
            }
            if (later.Count > 0)
            {
                reply.Append("NOT DONE (at most ").Append(MaxChangesPerTurn).Append(" reports a message): ").Append(string.Join(", ", later))
                     .Append(" - ask the user to send those again in the next message. ");
            }
            if (tpl != null)
            {
                reply.Append(tpl.Saved ? "They follow the agent's saved design template \"" + tpl.Name + "\". " : "They copy this chat's design template \"" + tpl.Name + "\". ");
            }
            reply.Append("Write 1-3 short sentences: how many were done (say which were sub-reports taken from the site), and anything that could not be done ")
                 .Append("and why, and any sub-report also printed by other reports. Do not list every report.");
            return reply.ToString().Trim();
        }

        [KernelFunction]
        [Description("Use a PDF or a picture the user uploaded as this chat's DESIGN TEMPLATE: reports redesigned from now on copy its look (colours, fonts, bands, lines) instead of the house style's colour and font. Call it when the user asks to copy a file's design, look or style, or to use it as a template - and then call RedesignReports (or RedesignReport) for the reports. Shows the template with a Save as house style button.")]
        public string UseDesignTemplate(
            [Description("The PDF or picture's file name, as uploaded, e.g. \"Job Profitability Report.pdf\".")] string fileName)
        {
            string asked = CleanName(fileName);
            PluginLogs.Write("[Report] UseDesignTemplate CALLED file=\"" + asked + "\"");
            if (asked.Length > 0 && !IsDesignFileName(asked))
            {
                return "ERROR: \"" + asked + "\" is not a PDF or a picture, so it can't be a design template. Ask the user for a PDF or a picture (PNG or JPG) of the design.";
            }
            ReportFile f = null;
            lock (_gate)
            {
                if (asked.Length == 0 && _ctx.DesignFiles.Count == 1) f = _ctx.DesignFiles[0];
            }
            if (f == null) f = DesignFile(asked, null);
            if (f == null)
            {
                return "ERROR: there is no PDF or picture called \"" + asked + "\" in this conversation. Ask the user to upload the design (a PDF or a picture) again.";
            }
            byte[] jpeg;
            try
            {
                jpeg = TemplatePicture(f);
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] template \"" + f.Name + "\" could not be drawn: " + ex.Message);
                jpeg = null;
            }
            if (jpeg == null)
            {
                return "ERROR: \"" + CleanName(f.Name) + "\" could not be read as a picture. Ask the user for another copy of the design (a PDF or a PNG/JPG picture).";
            }
            var tpl = new DesignTemplate { Name = CleanName(f.Name), Hash = ShortHash(f.Bytes), Jpeg = jpeg };
            lock (_gate)
            {
                _template = tpl;
                _templateLoaded = true;
                _markers.Append(TemplateMarkerFor(tpl.Name, tpl.Hash, true));
                _html.Append(TemplateCardHtml(tpl));
            }
            return "The design of \"" + tpl.Name + "\" is now this chat's design template (shown to the user, with a Save as house style button). Now call RedesignReports " +
                   "with the reports the user wants restyled - the reports uploaded with this message, or all of the last batch - and an empty request unless they asked for more.";
        }

        [KernelFunction]
        [Description("Stop using this chat's design template: reports redesigned from now on follow the house style again. Call it when the user says to stop using the template, that PDF or that design.")]
        public string StopDesignTemplate()
        {
            PluginLogs.Write("[Report] StopDesignTemplate CALLED");
            DesignTemplate saved = SavedTemplate();
            bool had;
            lock (_gate)
            {
                had = _ctx.ChatTemplate != null || (_template != null && !_template.Saved);
                _markers.Append(TemplateMarkerFor(null, null, false));
                _template = saved;
                _templateLoaded = true;
            }
            if (saved != null)
            {
                return "Stopped using " + (had ? "this chat's design template" : "a chat template (none was in use)") + ". But the agent's house style IS a saved design template (\"" +
                       saved.Name + "\"" + (string.IsNullOrEmpty(saved.SavedBy) ? "" : ", saved by " + saved.SavedBy) + (string.IsNullOrEmpty(saved.SavedOn) ? "" : " on " + saved.SavedOn) +
                       "), so reports redesigned from now on still copy that one. Tell the user, and that it can be removed in the agent's Report Design settings. Versions already made stay as they are.";
            }
            return had
                ? "Stopped: reports redesigned from now on follow the house style (main colour " + _ctx.Style.MainColour + ", font " + _ctx.Style.Font + ", the " +
                  ReportLooks.Name(EffectiveLook()) + " look). Versions already made stay as they are - tell the user they can ask to restyle any report with " +
                  "the house style again."
                : "No design template was in use in this chat; the reports already follow the house style. Tell the user.";
        }

        // ------------------------------------------------------------------------------------------------ reports from data

        // 18-Nov-2026, the boss's request ("the plugin is able to generate the report with the design on it"): the agent makes
        // a report itself from its data sources. The AI plans it and writes ONE read-only query (DataReportQuery checks it and
        // locks every view to the user's company); the program reads the rows, draws the report (DataReportBuilder) and works
        // out every number itself. The .repx carries its rows, is filed on the chat like an upload, and from then on is a
        // report like any other: looks, changes, going back.

        [KernelFunction]
        [Description("Make a NEW report from the company's data, when the user asks for a report, a list or a summary of records (e.g. \"make a report of all employees by department\") and has NOT uploaded a .repx for it. The program reads the records through this agent's data sources (the user's company only), draws the report in the house style - title, summary boxes, the list, counts by value at the end - and shows it with its PDF and .repx downloads. Returns a short summary to write the reply from. Later changes to how it looks are RedesignReport, as for any report.")]
        public async Task<string> MakeReportFromData(
            [Description("What the report should show, in the user's own words, e.g. \"all employees with their department, gender and race\".")] string request)
        {
            PluginLogs.Write("[Report] MakeReportFromData CALLED request=\"" + OneLine(request, 300) + "\"");
            List<DataReportQuery.View> named = DataReportQuery.ViewsFrom(_ctx.SqlSchemas);
            if (named.Count == 0)
            {
                return "ERROR: this agent has no data sources to make reports from" + (_ctx.SqlSchemas.Count > 0 ? " (its SQL rows name no views)" : "") +
                       ". Tell the user that an admin must first add an SQL data source row, naming the views to read, in this agent's settings.";
            }
            if (string.IsNullOrWhiteSpace(request))
            {
                return "ERROR: no request. Ask the user what the report should list (which records, which details).";
            }
            lock (_gate)
            {
                if (++_changes > MaxChangesPerTurn) return "ERROR: that is enough report changes for one message. Ask the user to send the next request in a new message.";
            }
            var sw = Stopwatch.StartNew();
            try
            {
                // Only views with a company column can be locked to the user's company.
                List<string> without;
                List<DataReportQuery.View> views = DataReportQuery.Usable(_ctx.ConnectionString, named, out without);
                if (without.Count > 0) PluginLogs.Write("[Report] data sources left out (missing, or no COMP_CODE column): " + string.Join(", ", without));
                if (views.Count == 0)
                {
                    return "ERROR: none of this agent's data sources (" + string.Join(", ", without) + ") can be used for reports: each needs a company column " +
                           "(COMP_CODE) so that only the user's company's records are read. Tell the user an admin must name views that have one.";
                }

                // 1. The AI plans the report and writes its query. A query the program refuses, or that fails - or finds nothing
                //    because of a company filter it wasn't meant to write - goes back to it once, with the reason.
                JObject plan = null;
                JArray rows = null;
                bool cut = false;
                string sql = null, problem = null, input = DataPlannerInput(request, views, null, null);
                for (int attempt = 1; attempt <= 2 && rows == null; attempt++)
                {
                    ReportDesignAI.Answer answer = await ReportDesignAI.AskAsync(_endpoint, _apiKey, _deployment, DataPlannerInstructions, input, null, DataReportPlan.Schema());
                    lock (_gate)
                    {
                        InputTokens += answer.InputTokens;
                        OutputTokens += answer.OutputTokens;
                    }
                    plan = answer.Result;
                    string refusal = ((string)plan["refusal"] ?? "").Trim();
                    sql = ((string)plan["sql"] ?? "").Trim();
                    PluginLogs.Write("[Report] data plan " + answer.ElapsedMs + "ms, tokens " + answer.InputTokens + "/" + answer.OutputTokens +
                                     (refusal.Length > 0 ? ", refusal: " + OneLine(refusal, 200) : ", query: " + OneLine(sql, 800)));
                    if (refusal.Length > 0)
                    {
                        lock (_gate)
                        {
                            _html.Append(RefusalHtml(refusal));
                        }
                        return "REFUSED (the reason is shown to the user in a red box): " + refusal + " No report was made.";
                    }
                    string run = DataReportQuery.Prepare(sql, views, _ctx.CompCode, DataReportQuery.ObjectNames(_ctx.ConnectionString), out problem);
                    if (run != null)
                    {
                        try
                        {
                            JArray got = DataReportQuery.Run(_ctx.ConnectionString, run, DataReportBuilder.MaxRows, out cut);
                            if (got.Count == 0 && attempt == 1 && Regex.IsMatch(sql, @"\bCOMP_CODE\b", RegexOptions.IgnoreCase))
                                problem = "it found no records: do not filter on COMP_CODE (every view already holds only the user's company)";
                            else rows = got;
                        }
                        catch (System.Data.SqlClient.SqlException ex)
                        {
                            problem = "the database said: " + ex.Message;
                        }
                    }
                    if (rows == null)
                    {
                        PluginLogs.Write("[Report] data query not used (attempt " + attempt + "): " + problem);
                        input = DataPlannerInput(request, views, sql, problem);
                    }
                }
                if (rows == null)
                {
                    return "ERROR: the records for that report could not be read (" + problem + "), so no report was made. Tell the user in plain words, and that " +
                           "they can ask again in other words, for example naming the details they want.";
                }
                if (rows.Count == 0)
                {
                    return "NO RECORDS: nothing in the data sources matches that request, so no report was made. Tell the user in one sentence and offer to try a wider request.";
                }

                // 2. The program draws it, checks the plan against the rows, and reads the saved file back as anyone will open it.
                var warnings = new List<string>();
                DataReportPlan p = DataReportPlan.From(plan, rows, warnings);
                string look = EffectiveLook();
                DateTime when = DateTime.Now;
                XtraReport made = DataReportBuilder.Build(rows, p, StyleIn(look), _ctx.UserId, when, cut);
                byte[] repx = ReportDesigner.Save(made);
                XtraReport back = ReportDesigner.Open(repx, _ctx.TrustedFolders);
                int records = ReportDesigner.OwnDataRecords(back);
                if (records < 0) throw new Exception("the records could not be kept inside the report");
                int pages;
                byte[] png = ReportDesigner.RenderPreview(back, out pages, PreviewDpi);

                // 3. Version 1 of a new report: kept on the chat like an upload, shown with its card.
                string file;
                ReportVersion version;
                lock (_gate)
                {
                    file = NewReportName(p.Title);
                    _originals[ShortHash(repx)] = new ReportFile { Name = file, Bytes = repx };
                    version = new ReportVersion
                    {
                        Report = file,
                        Version = NextVersion(file),
                        Original = ShortHash(repx),
                        Ops = new JArray(),
                        Summary = OneLine("made from data: " + p.Title + ", " + rows.Count + " records", 200),
                        Look = look,
                        FromData = true,
                        // the plan, kept: another look draws it again from its rows (never the query - the marker is on the page)
                        Made = DataReportBuilder.Kept(p, _ctx.UserId, when, cut)
                    };
                    _ctx.Versions.Add(version);
                    _builtNow[Key(file)] = repx;
                }
                try
                {
                    _ctx.FileReport?.Invoke(file, repx);
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] \"" + file + "\" not filed on the chat: " + ex.Message);
                }
                var built = new Built { Repx = repx, Png = png, Pages = pages, Records = records };
                string chartsAsk;
                lock (_gate)
                {
                    _markers.Append(MarkerFor(version));
                    _html.Append(CardHtml(file, version.Version, built, null, null, null, look, "made from data", null, version));
                    // the question about charts, with a button (20-Nov-2026): when it has count tables
                    chartsAsk = SetChartsOptions(p, new List<DataReportChart>(), rows);
                }
                PluginLogs.Write("[Report] \"" + file + "\" made from data: " + rows.Count + " records" + (cut ? " (cut)" : "") + ", " + p.Columns.Count + " columns, " +
                                 p.Totals.Count + " boxes, " + p.Breakdowns.Count + " breakdowns, " + pages + " pages, repx " + repx.Length / 1024 + "KB, total " +
                                 sw.ElapsedMilliseconds + "ms" + (warnings.Count > 0 ? "; warnings: " + string.Join(" | ", warnings) : ""));

                string about = DataReportPlan.Clean((string)plan["about"]);
                var reply = new StringBuilder();
                reply.Append("The report \"").Append(p.Title).Append("\" (").Append(file).Append(") was made from ").Append(rows.Count.ToString("N0"))
                     .Append(rows.Count == 1 ? " record" : " records").Append(" and is shown to the user (picture, PDF and .repx downloads). ");
                if (about.Length > 0) reply.Append("About it: ").Append(about.TrimEnd('.')).Append(". ");
                reply.Append("Columns: ").Append(string.Join(", ", p.Columns.Select(c => c.Caption))).Append(". ");
                if (p.Totals.Count > 0) reply.Append("Summary boxes at the top: ").Append(string.Join(", ", p.Totals.Select(t => t.Label))).Append(". ");
                if (p.Breakdowns.Count > 0) reply.Append("Counts at the end: ").Append(string.Join(", ", p.Breakdowns.Select(b => b.Label))).Append(". ");
                reply.Append("It is in the ").Append(ReportLooks.Name(look)).Append(" look, ").Append(pages).Append(pages == 1 ? " page. " : " pages. ");
                if (cut) reply.Append("Only the first " + rows.Count.ToString("N0") + " records fit in one report and there are more: suggest narrowing it down (e.g. one department). ");
                if (_ctx.FileReport == null) reply.Append("This chat could not keep the file, so it can't be changed in a later message; the user can download it. ");
                if (ActiveTemplate() != null)
                {
                    reply.Append("Note: this chat's reports copy a design template, but a report made from data is drawn in the house colours - if the user wants the ")
                         .Append("template's look on it, RedesignReport with its file name and an empty request copies it. ");
                }
                foreach (string w in warnings) reply.Append("Note: ").Append(w).Append(". ");
                if (chartsAsk != null) reply.Append("A question with a button (\"").Append(chartsAsk).Append("\") is added under the reply automatically - do not ask it yourself and do not add your own buttons. ");
                reply.Append("Write 1-2 short plain sentences from this: what it lists and how many records. Do not list every column and never show a query.");
                return reply.ToString();
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] MakeReportFromData FAILED after " + sw.ElapsedMilliseconds + "ms: " + ex.GetType().Name + ": " + ex.Message);
                PluginLogs.Write("[Report] stack: " + OneLine(ex.ToString(), 2000));
                return "ERROR: the report could not be made (" + OneLine(ex.Message, 200) + "). Tell the user it failed and that they can try again.";
            }
        }

        /// <summary>
        /// A report from the Adhoc Query lightbulb handed to the chat ("Change it in AI Pal", round 3 of the lightbulb's report,
        /// 19-Nov-2026): version 1 of a report the agent made from data, shown as MakeReportFromData shows one - the intro, the
        /// card and the hidden marker: the reply a new chat opens on. From then on the chat takes it as a report it made: another
        /// look is drawn again from the rows inside it, a change goes through RedesignReport. The file must be filed on the
        /// conversation under the same name (MadeFileRemark), so later turns find its original. No AI.
        /// </summary>
        public static string HandedOverReply(string file, byte[] repx, string look, JObject made, string summary, string introHtml, string note, List<string> trustedFolders)
        {
            return HandedOverReply(file, repx, look, made, summary, introHtml, note, trustedFolders, 1, null, null);
        }

        /// <summary>
        /// The same for any version of the chat's report from the lightbulb's popup (23-Nov-2026): version 1 = "Change it in AI
        /// Pal", a later one = "Send to AI Pal" (the popup's new look or charts, as the next version of the same report).
        /// lightbulb: the popup's look and charts it came with (ReportVersion.Lightbulb). earlier: the user's own requests in AI
        /// Pal that this version doesn't have (AI Pal's newest's wishes) - then the reply asks whether to add them, a button each
        /// way, instead of the charts question; their answer is the agent's (the rules: RedesignReport with them, or nothing).
        /// </summary>
        public static string HandedOverReply(string file, byte[] repx, string look, JObject made, string summary, string introHtml, string note,
                                             List<string> trustedFolders, int versionNo, JObject lightbulb, List<string> earlier)
        {
            XtraReport back = ReportDesigner.Open(repx, trustedFolders ?? new List<string>());
            int records = ReportDesigner.OwnDataRecords(back);
            if (records < 0) throw new Exception("the records are not inside the report");
            List<string> asked = (earlier ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).Distinct().ToList();
            string options = null;
            if (asked.Count > 0) options = EarlierChangesMarker(asked);
            else if (versionNo <= 1)
            {
                // the question about its charts, with a button (20-Nov-2026): "Add charts" - or, handed over with charts, a pie
                try
                {
                    DataReportPlan plan = MadePlan(made);
                    string said;
                    options = ChartsOptionsMarker(plan, plan?.Charts ?? new List<DataReportChart>(), ReportDesigner.OwnDataRows(back), out said);
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] \"" + file + "\" no charts question: " + ex.Message);
                }
            }
            int pages;
            byte[] png = ReportDesigner.RenderPreview(back, out pages, PreviewDpi);
            var version = new ReportVersion
            {
                Report = file,
                Version = Math.Max(1, versionNo),
                Original = ShortHash(repx),
                Ops = new JArray(),
                Summary = OneLine(summary, 200),
                Look = look,
                FromData = true,
                Made = made,
                Lightbulb = lightbulb
            };
            var built = new Built { Repx = repx, Png = png, Pages = pages, Records = records };
            return (introHtml ?? "") + CardHtml(file, version.Version, built, null, null, null, look, note, null, version) + MarkerFor(version) + (options ?? "");
        }

        // The question after a version sent from the lightbulb's popup when the user had asked for changes in AI Pal since
        // (23-Nov-2026, the user's wording): their requests in their own words, in the question and on the Yes button.
        public const string EarlierChangesQuestion = "Add your earlier changes to this version?";
        public const string EarlierChangesYes = "Yes, add my earlier changes";
        public const string EarlierChangesNo = "No, leave them out";
        const int MaxEarlierChangesText = 160;

        /// <summary>"make the report title bigger; use green" - the requests as the question and its Yes button show them.</summary>
        public static string EarlierChangesText(IEnumerable<string> wishes)
        {
            string words = string.Join("; ", (wishes ?? Enumerable.Empty<string>())
                .Select(w => Regex.Replace(Regex.Replace(w ?? "", @"[|<>]|::|--", " "), @"\s+", " ").Trim().TrimEnd('.'))
                .Where(w => w.Length > 0));
            return words.Length > MaxEarlierChangesText ? words.Substring(0, MaxEarlierChangesText - 1).TrimEnd() + "…" : words;
        }

        private static string EarlierChangesMarker(List<string> wishes)
        {
            string words = EarlierChangesText(wishes);
            return "<!--" + AzureOpenAIService.OptionsMarker + ":" + EarlierChangesQuestion + " (" + words + ")::" + EarlierChangesYes + " (" + words + ")|" +
                   EarlierChangesNo + "-->";
        }

        private const string DataPlannerInstructions =
            "You plan a report made from the company's data, for the Report Design agent of MecWise HR. You get the user's REQUEST and the DATA SOURCES " +
            "this agent may read: views with their columns, and notes on how to use them. Answer in the JSON format.\n" +
            "sql: ONE read-only SELECT (WITH ... SELECT is allowed) that reads only the VIEWS YOU MAY READ. It returns one row per line of the report's " +
            "list (one row per employee, per claim ...) with the columns the report shows; GROUP BY only when the user asks for a summary table instead of " +
            "a list. Follow the notes' rules (mandatory filters, joins, what the codes mean). Write each view by its name alone (BV_EMPE_PROFILE, never " +
            "dbo.BV_EMPE_PROFILE). NEVER filter on COMP_CODE and never select it, even when a note says to: the system already limits every view to the " +
            "user's company. No comments, no double quotes, no variables, no temporary tables, and no functions of the database itself - only built-in " +
            "ones (GETDATE, DATEDIFF, CONVERT, ISNULL, CASE ...). TOP only when the user asks for a top N. ORDER BY the way a person reads the list (e.g. " +
            "by department, then employee id). Give computed columns a short alias.\n" +
            "title: the report's title in plain words, Title Case, at most 60 characters (\"Employee Profile by Department\"). listTitle: the caption over " +
            "the list (\"Employee Listing\").\n" +
            "columns: the list's columns in order, at most 12 (fewer reads better): field = the column's name in the query's result; caption = a short " +
            "title a person understands (\"Employee ID\", \"Department\", \"Date Joined\" - never a raw name like EMPE_ID); kind = text, number (whole " +
            "numbers such as age or headcount), amount (money, values with decimals) or date.\n" +
            "totals: up to 4 summary boxes for the top. The first is always {kind: count, field: null} with a label such as \"Employees\"; distinct = how " +
            "many different values a column has (e.g. \"Departments\"); sum = a number column added up (amounts, hours) - never ids, codes, ages or years.\n" +
            "breakdowns: up to 3 tables at the end that count the records per value of a column - only columns with few different values that matter for " +
            "the request (gender, race, department, status), never ids, names, dates or numbers.\n" +
            "about: one short plain sentence for the user: what the report lists, and any filter you applied.\n" +
            "refusal: null; or, when the report can't be made from these data sources (say in plain words what is missing) or the request asks to change " +
            "data, one short plain sentence - then sql is \"\" and the lists are empty.\n" +
            "When a QUERY THAT FAILED is given with the reason, write a corrected query and keep the rest of the plan unless it no longer fits.";

        // What the planner reads: the request, today's date, the views it may read and the agent's notes on them (the SQL rows'
        // schemas as typed), and - on the second try - the query that failed and why.
        private string DataPlannerInput(string request, List<DataReportQuery.View> views, string failedSql, string problem)
        {
            var sb = new StringBuilder();
            sb.Append("REQUEST: \"").Append(OneLine(request, 1000)).Append("\"\n");
            sb.Append("TODAY: ").Append(DateTime.Now.ToString("dd MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("VIEWS YOU MAY READ: ").Append(string.Join(", ", views.Select(v => v.Name))).Append('\n');
            sb.Append("DATA SOURCES:\n").Append(string.Join("\n---\n", _ctx.SqlSchemas));
            if (failedSql != null) sb.Append("\nQUERY THAT FAILED: ").Append(failedSql).Append("\nWHY: ").Append(problem);
            return sb.ToString();
        }

        // The house style drawn in a look (the settings stay as they are).
        private ReportStyle StyleIn(string look)
        {
            ReportStyle s = _ctx.Style;
            return new ReportStyle { MainColour = s.MainColour, Font = s.Font, Logo = s.Logo, LogoName = s.LogoName, ExtraWishes = s.ExtraWishes, Look = look };
        }

        // A made report's file name, from its title ("Employee Profile" -> "Employee_Profile.repx"); a name this chat already
        // has gets _2, _3... Under _gate.
        private string NewReportName(string title)
        {
            string stem = Regex.Replace(title ?? "", @"[^A-Za-z0-9]+", "_").Trim('_');
            if (stem.Length == 0) stem = "Report";
            if (stem.Length > 60) stem = stem.Substring(0, 60).TrimEnd('_');
            string name = stem + ".repx";
            for (int k = 2; _ctx.Versions.Any(v => Key(v.Report) == Key(name)) || _ctx.Uploads.Any(u => Key(u.Name) == Key(name)); k++)
            {
                name = stem + "_" + k + ".repx";
            }
            return name;
        }

        // ------------------------------------------------------------------------------------------------ one report

        /// <summary>One report's result, for the reply: Commit puts it under the reply, in the order asked.</summary>
        private sealed class Outcome
        {
            public string Name;              // the report, as this conversation names it
            public string Reply;             // what the tool says about it (a single RedesignReport returns this)
            public ReportVersion Version;    // the new version, or null
            public Built Built;
            public byte[] BeforePng;
            public string BeforeLabel;
            public string CheckedLine;
            public string Refusal;           // the red box: the part of the request that needs more than look and layout
            public string Problem;           // why no version was made, in plain words, or null
            public DesignTemplate Template;  // the design it copied, or null
            public string Screenshot;        // the user's screenshot of the problem it was fixed from, or null
            public bool First;               // a first restyle of the report (not a look, not a follow-up)
            public bool Uploaded;            // the report came with this message
            public JArray PreviewOps;        // a look drawn for ShowLooks: its change list (no version is made)
            public string Note;              // the card's word on how it was made ("changed on the picture"), or null
            public string SubsNote;          // the line under the picture: its sub-reports aren't restyled yet (or null)
        }

        /// <summary>A restyle in a preset look (UseLook, ShowLooks): made fresh from the original in that look, the user's
        /// earlier wishes for the report carried over. A preview is only drawn - no check rounds, no version; StartOps = the
        /// preview the user picked, used instead of designing it again.</summary>
        private sealed class LookJob
        {
            public string Look;
            public bool Preview;
            public JArray StartOps;
        }

        // One report, start to finish, without touching the reply. Several can run at once (RedesignReports): what they
        // share is only read or written under _gate. screenshotName: a picture the user sent of what is wrong (or null);
        // job: a preset look (see LookJob), or null.
        private async Task<Outcome> RedesignOneAsync(string reportName, string request, string screenshotName = null, LookJob job = null)
        {
            var o = new Outcome { Name = CleanName(reportName) };
            string name;
            ReportFile original;
            ReportVersion basis;
            string problem;
            bool known;
            lock (_gate)
            {
                string k = Key(reportName);
                known = k.Length == 0 || _ctx.Uploads.Any(u => Key(u.Name) == k) || _fetched.ContainsKey(k) || _ctx.Versions.Any(v => Key(v.Report) == k);
            }
            // A sub-report asked for by name that wasn't done yet ("do the rest of the sub-reports"): from the site's folder.
            if (!known) FetchNamedSub(reportName);
            lock (_gate)
            {
                problem = Resolve(reportName, out name, out original, out basis);
            }
            if (problem != null)
            {
                o.Reply = problem;
                o.Problem = problem.IndexOf("no longer in this conversation", StringComparison.Ordinal) >= 0
                    ? "its original file is no longer in this chat - upload it again"
                    : "no report of that name was uploaded in this chat";
                return o;
            }
            o.Name = name;
            // An upload of a report made from data that still carries its plan (ReportRecipe, 23-Nov-2026, the user's pick): it
            // works like one handed over from the lightbulb - its first version is the file as it is when nothing else is asked
            // (no AI), its looks are drawn again from its own rows, its charts are the program's. The plan rides on a version 0
            // that is never shown: the basis this turn builds on.
            bool fromRecipe = false;
            JObject recipeMade;
            string recipeLook;
            if (basis == null && original != null && ReportRecipe.TryRead(original.Bytes, out recipeMade, out recipeLook))
            {
                fromRecipe = true;
                basis = new ReportVersion
                {
                    Report = name, Version = 0, Original = ShortHash(original.Bytes), Ops = new JArray(), Summary = "uploaded with its plan",
                    // the AI's copy of a design template stays "template" (its file is that copy); else a preset look
                    Look = string.Equals(recipeLook, "template", StringComparison.OrdinalIgnoreCase) ? "template" : ReportLooks.Normalise(recipeLook) ?? ReportLooks.Default,
                    FromData = true, Made = recipeMade
                };
                PluginLogs.Write("[Report] \"" + name + "\" uploaded with its plan inside: a report made from data (" + basis.Look + " look)");
            }
            bool keepAsIs = fromRecipe && job == null && string.IsNullOrWhiteSpace(request) && string.IsNullOrWhiteSpace(screenshotName);
            bool pointed;
            lock (_gate)
            {
                o.Uploaded = _ctx.Uploads.Any(u => Key(u.Name) == Key(name));
                // the version the user pointed at on its picture (Resolve gave it, with their quick changes)
                pointed = !o.Uploaded && IsPointedAt(name) && basis != null && basis == _pointBasis;
            }
            o.First = (basis == null || fromRecipe) && job == null;
            // A preset look (UseLook, ShowLooks) is made fresh from the original in that look, with the user's earlier wishes
            // for the report, and copies no design template. Anything else copies the design template in use, else keeps
            // the look of the version it builds on (a first version: this chat's look). A template's instructions keep the
            // Classic recipe, as before the looks.
            DesignTemplate tpl = job != null || keepAsIs ? null : ActiveTemplate();
            string look = job != null ? job.Look : tpl != null ? null : LookFor(basis);
            string instructions = InstructionsFor(look ?? ReportLooks.Default);
            ReportVersion designBasis = job != null || fromRecipe ? null : basis;
            List<string> carried = basis?.Wishes ?? new List<string>();
            string designRequest = job != null ? (carried.Count > 0 ? string.Join("; ", carried) : null) : request;

            // A report made from data, in a preset look (18-Nov-2026): the program draws it again in that look from the rows
            // inside it, as it was planned - exact, where the designer restyling its first version kept Classic's dark bar
            // over the column titles in Minimal. That drawing is the new original; the user's earlier wishes are then made on
            // it as before, and with none there is nothing for the AI to do (no design, no check rounds).
            bool redrawn = false;
            if (job != null && basis != null && basis.FromData && basis.Made != null)
            {
                try
                {
                    XtraReport again = DataReportBuilder.Redraw(ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders), basis.Made, StyleIn(job.Look));
                    if (again != null)
                    {
                        original = new ReportFile { Name = original.Name, Bytes = ReportDesigner.Save(again) };
                        redrawn = true;
                        PluginLogs.Write("[Report] \"" + name + "\" drawn again in the " + job.Look + " look from its own records" +
                                         (carried.Count > 0 ? ", the wishes before made on it again" : " (no AI)"));
                    }
                    else PluginLogs.Write("[Report] \"" + name + "\" can't be drawn again from its records (a box or breakdown counts a column it doesn't list): restyled instead");
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] \"" + name + "\" not drawn again from its records (" + ex.Message + "): restyled instead");
                }
            }
            // nothing for the AI to do: drawn again in a look with no wishes before, or an upload with its plan kept as it is
            bool noAi = (redrawn && carried.Count == 0) || keepAsIs;

            // The user's screenshot of the problem: page 1 of a PDF, or the picture itself. One that can't be found or read
            // is left out (the reply says so) - the request in words still gets done.
            byte[] shot = null;
            string shotNote = "";
            if (!string.IsNullOrWhiteSpace(screenshotName))
            {
                string asked = CleanName(screenshotName);
                try
                {
                    ReportFile f = DesignFile(asked, null);
                    shot = f == null ? null : TemplatePicture(f);
                    if (shot != null) o.Screenshot = CleanName(f.Name);
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] screenshot \"" + asked + "\" could not be read: " + ex.Message);
                }
                if (shot == null) shotNote = "The screenshot \"" + asked + "\" could not be found or read, so only the words of the request were used. ";
            }

            var sw = Stopwatch.StartNew();
            try
            {
                string hash = ShortHash(original.Bytes);
                XtraReport rep = ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders);
                ReportDesigner.Snap before = ReportDesigner.Snapshot(rep);
                // The AI's numbers (band heights, positions) are absolute, so they must start from the layout the user
                // sees, not the original's - else "more space" can come out tighter than the version before. Without
                // the logo: it is placed last, after every other operation, and moves the top band down itself.
                JObject outline = ReportDesigner.Outline(designBasis == null ? rep : WithoutLogo(original.Bytes, designBasis.Ops), _ctx.Style);
                string checkedLine = ReportDesigner.CheckedSentence(rep);
                bool hasPicture = ReportDesigner.HasHeaderPicture(rep);
                // What prints inside its sub-report boxes: as the user saw it, and with this turn's new versions.
                Func<string, XtraReport> subsBefore = SubsFor(name, original, true);
                Func<string, XtraReport> subsNow = SubsFor(name, original, false);

                // The page as the user sees it now (the original, or the version shown last), and the one the designer
                // starts from: the same, except that a look starts from the original. A preview needs no "Before".
                int pagesNow;
                byte[] originalPng = basis == null || designBasis == null ? ReportDesigner.RenderPreview(rep, out pagesNow, PreviewDpi, subsBefore) : null;
                string unusedLine;
                byte[] nowPng = job != null && job.Preview ? null : basis == null ? originalPng
                              : redrawn ? Rebuild(basis, out unusedLine).Png     // the version the user sees, from its own original
                              : Build(original.Bytes, basis.Ops, before, subsBefore).Png;
                byte[] designPng = designBasis == null ? originalPng : nowPng;

                JArray ops;
                List<string> summary;
                string refusal = "";
                string newMain = null;      // the whole report's new main colour, from the AI (the charts follow it)
                bool tableAsked = false;    // the request asked to change the table's look or the whole report's (the AI says, 3-Dec-2026)
                if (noAi)
                {
                    // drawn again from its records in the look, nothing else asked for: that drawing is the version - or an
                    // upload with its plan, kept as it was downloaded
                    ops = new JArray();
                    summary = keepAsIs
                        ? new List<string> { "Kept as it was downloaded, with its own rows and its plan: its other looks are drawn again from them, without AI." }
                        : new List<string>();
                }
                else if (job?.StartOps != null)
                {
                    // The look the user picked from "show me the looks": its change list as drawn there, then the check rounds.
                    ops = job.StartOps;
                    summary = new List<string>();
                    PluginLogs.Write("[Report] \"" + name + "\" the " + look + " look from its preview: " + ops.Count + " ops");
                }
                else
                {
                    // Pictures, in this order: the version the user sees, the design template (if any), the screenshot (if any).
                    ReportDesignAI.Answer answer = await ReportDesignAI.AskAsync(_endpoint, _apiKey, _deployment, instructions,
                        DesignerInput(name, outline, designBasis, designRequest, hasPicture, tpl, o.Screenshot, look, ChartsNoteFor(basis)), ReportDesigner.ToJpeg(designPng),
                        ReportDesigner.OperationsSchema(), tpl?.Jpeg, shot);
                    lock (_gate)
                    {
                        InputTokens += answer.InputTokens;
                        OutputTokens += answer.OutputTokens;
                    }
                    JObject result = answer.Result;
                    refusal = ((string)result["refusal"] ?? "").Trim();
                    ops = result["ops"] as JArray ?? new JArray();
                    newMain = MainColourOf(result);
                    tableAsked = result["tableChanged"]?.Type == JTokenType.Boolean && (bool)result["tableChanged"];
                    summary = ((result["summary"] as JArray) ?? new JArray())
                        .Select(t => ((string)t ?? "").Trim()).Where(t => t.Length > 0).ToList();
                    PluginLogs.Write("[Report] \"" + name + "\" model " + answer.ElapsedMs + "ms, tokens " + answer.InputTokens + "/" + answer.OutputTokens +
                                     ", " + ops.Count + " ops" + (tpl != null ? ", template \"" + tpl.Name + "\"" : ", " + (look ?? ReportLooks.Default) + " look") +
                                     (job != null ? (job.Preview ? " (preview)" : " (look switch)") : "") +
                                     (refusal.Length > 0 ? ", refusal: " + OneLine(refusal, 200) : ""));
                }
                // A sub-report prints inside its main report, which carries the logo and the summary boxes: never a second one.
                if (IsSub(name)) ops = new JArray(ops.Where(op => (string)op["op"] != "logo" && (string)op["op"] != "summaryBoxes"));
                // The charts of a report made from data are the program's (20-Nov-2026): the version's carry over as they are -
                // recoloured when the AI changed the whole report's main colour.
                ops = WithChartsOp(ops, ChartsOpFor(basis, newMain));
                // where the user dragged the boxes and charts (slots, 30-Nov-2026) is theirs too: it carries over as it is
                ops = ReportDesigner.WithSlotsOp(ops, ReportDesigner.SlotsOpIn(basis?.Ops));
                // and the list's columns - except their widths when the agent changed a column's width itself (the newer
                // instruction wins, 30-Nov-2026): the order and heights the user set stay
                JObject keepColumns = ReportDesigner.ColumnsOpIn(basis?.Ops);
                if (keepColumns?["widths"] != null && original != null && ReportDesigner.ResizesListColumns(original.Bytes, _ctx.TrustedFolders, ops, basis.Ops))
                {
                    keepColumns = (JObject)keepColumns.DeepClone();
                    keepColumns.Remove("widths");
                    PluginLogs.Write("[Report] \"" + name + "\" the agent set column widths itself: the widths dragged on the picture give way");
                }
                ops = ReportDesigner.WithColumnsOp(ops, keepColumns);
                // and the table's look the user set on the Table tab (3-Dec-2026) - unless the report takes a look of its own now
                // (a look switch: the table takes that look) or the request asked to change the table or the whole report's look
                // (the newer instruction wins). The AI says which (tableChanged): comparing its table operations with the ones
                // before let the look go for "make the title a little bigger" - it rewrites the whole list for any request.
                JObject keepTable = ReportDesigner.TableStyleOpIn(basis?.Ops);
                if (keepTable != null && (job != null || tableAsked))
                {
                    keepTable = null;
                    PluginLogs.Write("[Report] \"" + name + "\" " + (job != null ? "a look of its own" : "the request was about the table's look") +
                                     ": the table's look set on the picture gives way");
                }
                ops = ReportDesigner.WithTableStyleOp(ops, keepTable);
                if (newMain != null) PluginLogs.Write("[Report] \"" + name + "\" the AI's new main colour: " + newMain);
                // every new version keeps a gap between table columns (the program's mark, not the AI's - 16-Nov-2026) - but a
                // report drawn again from its records is as the program draws it, like its first version
                if (!noAi) ops = ReportDesigner.WithColumnGaps(ops);
                bool changed = designBasis == null || !SameOps(ops, designBasis.Ops);
                if (!changed) PluginLogs.Write("[Report] \"" + name + "\" no change");
                if (PluginLogs.Enabled) PluginLogs.Write("[Report] ops: " + ops.ToString(Formatting.None));

                if (refusal.Length > 0) o.Refusal = refusal;
                if (!changed && pointed && _pointEdited)
                {
                    // Nothing from their words (refused, or a question back), but the quick changes the user made on the picture
                    // stand: they become the next version, with no check rounds - the user picked them themselves.
                    Outcome kept = EditsOutcome(_ctx.Point.Version, original, _pointBasis.Ops, _pointSaid, "changed on the picture");
                    lock (_gate)
                    {
                        _pointKept = true;
                    }
                    kept.Refusal = o.Refusal;
                    kept.Reply = shotNote + (refusal.Length > 0 ? "REFUSED (the reason is shown to the user in a red box): " + refusal + " "
                                                                : "NO CHANGE from the request itself in " + name + "." +
                                                                  (summary.Count > 0 ? " The designer says: " + string.Join(" ", summary) + " Pass its question on to the user. " : " "))
                                 + "The user's own changes on the picture (" + string.Join("; ", _pointSaid) + ") were saved as version " + kept.Version.Version +
                                 " of " + name + " and are shown to the user.";
                    return kept;
                }
                if (!changed)
                {
                    // The designer's own lines say why - e.g. it needs the limits for pills (6-Nov-2026: "colour NPL Days like a
                    // traffic light" came back as a bare "ask what they would like changed").
                    o.Reply = shotNote + (refusal.Length > 0
                        ? "REFUSED (the reason is shown to the user in a red box): " + refusal + " No new version was made."
                        : "NO CHANGE: that request did not change anything in " + name + "." +
                          (summary.Count > 0 ? " The designer says: " + string.Join(" ", summary) + " Pass its question on to the user (you may offer a few choices)."
                                             : " Ask the user what exactly they would like changed."));
                    o.Problem = refusal.Length > 0 ? null : NoChange;
                    return o;
                }

                Built built = Build(original.Bytes, ops, before, subsNow);
                if (job != null && job.Preview)
                {
                    o.Built = built;
                    o.PreviewOps = ops;
                    PluginLogs.Write("[Report] \"" + name + "\" " + look + " look drawn for the looks, " + sw.ElapsedMilliseconds + "ms");
                    return o;
                }

                // Self-check (2-Nov-2026, every version - the user's choice), in rounds since 3-Nov-2026 (the user: an agent
                // should decide for itself): the designer looks at the version it just made - the page, a close-up of its
                // top, the program's own findings - decides what to fix, and looks again, until it finds nothing clearly
                // wrong or MaxCheckRounds is reached. A round whose fix can't be made safely ends the rounds; the version
                // before it stands.
                var fixedSoFar = new List<string>();
                var checkWatch = Stopwatch.StartNew();
                int rounds = 0;
                bool lastRoundFixed = false;
                SelfCheck lastFix = null;
                JArray opsBeforeLast = null;
                Built builtBeforeLast = null;
                // (none for a report drawn again from its records with nothing else asked for: the program's own drawing)
                for (int round = 1; round <= (noAi ? 0 : MaxCheckRounds); round++)
                {
                    rounds = round;
                    SelfCheck fixedUp = await SelfCheckAsync(name, original.Bytes, before, ops, built, hasPicture, tpl, designRequest, round, fixedSoFar, subsNow, instructions);
                    lastRoundFixed = fixedUp != null;
                    if (fixedUp == null) break;
                    lastFix = fixedUp;
                    opsBeforeLast = ops;
                    builtBeforeLast = built;
                    ops = fixedUp.Ops;
                    built = fixedUp.Built;
                    fixedSoFar.AddRange(fixedUp.Fixed);
                }
                // The last round's fix was not looked at again (16-Nov-2026: RPT-OVER-SUMMARY-CLM's third round widened the Type
                // column and broke "Formula" in the middle): measured once more by the program, no AI, it stands only when it
                // left nothing new wrong - else the version before it does.
                if (lastRoundFixed && lastFix != null)
                {
                    try
                    {
                        List<string> now = Measure(original.Bytes, ops, built, subsNow);
                        List<string> worse = NewProblems(lastFix.Before, now);
                        // ... unless it left fewer problems in all (16-Nov-2026, site test: the fix traded the two totals
                        // "18,887.00" breaking for "1,378.00" alone - one is better than two)
                        Func<List<string>, int> count = l => l.Count(p => !p.StartsWith("put back when", StringComparison.Ordinal));
                        if (worse.Count > 0 && count(now) < count(lastFix.Before))
                        {
                            PluginLogs.Write("[Report] \"" + name + "\" the last round's fix left " + worse.Count + " new finding(s) but fewer in all (" +
                                             count(lastFix.Before) + " -> " + count(now) + "), so it stands");
                        }
                        else if (worse.Count > 0)
                        {
                            PluginLogs.Write("[Report] \"" + name + "\" the last round's fix left something new wrong, so the version before it stands: " +
                                             string.Join(" | ", worse.Take(3)));
                            ops = opsBeforeLast;
                            built = builtBeforeLast;
                            foreach (string f in lastFix.Fixed) fixedSoFar.Remove(f);
                            lastRoundFixed = false;
                        }
                    }
                    catch (Exception ex)
                    {
                        PluginLogs.Write("[Report] \"" + name + "\" the last round's fix not measured again: " + ex.Message);
                    }
                }
                // What still doesn't fit in the columns, the program fits itself (16-Nov-2026, the user's choice): it works out
                // the widths (and, if need be, a little smaller text) - kept only when it leaves fewer findings in all. No AI.
                // (Not on a report drawn again from its records with nothing else asked for: its widths are the program's own.)
                if (!noAi) try
                {
                    Func<List<string>, int> count = l => l.Count(p => !p.StartsWith("put back when", StringComparison.Ordinal));
                    List<string> had = Measure(original.Bytes, ops, built, subsNow);
                    if (count(had) > 0)
                    {
                        List<string> fitSaid;
                        JArray fit = ReportDesigner.FitColumns(built.Repx, _ctx.TrustedFolders, out fitSaid);
                        if (fit.Count > 0)
                        {
                            JArray ops3 = ReportDesigner.WithColumnGaps(new JArray(ReportDesigner.WithoutColumnGaps(ops).Concat(fit)));
                            Built built3 = Build(original.Bytes, ops3, before, subsNow);     // throws when anything that must stay changed
                            List<string> has = Measure(original.Bytes, ops3, built3, subsNow);
                            bool keep = count(has) < count(had);
                            PluginLogs.Write("[Report] \"" + name + "\" the program's column fit (" + fit.Count + " ops): findings " + count(had) + " -> " + count(has) +
                                             (keep ? ", kept" : ", not kept"));
                            if (PluginLogs.Enabled) foreach (string d in OpsDiff(ops, ops3)) PluginLogs.Write("[Report]     change: " + d);
                            if (keep)
                            {
                                ops = ops3;
                                built = built3;
                                fixedSoFar.AddRange(fitSaid.Select(l => "After checking: " + l));
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] \"" + name + "\" the program's column fit not made: " + ex.Message);
                }
                summary.AddRange(fixedSoFar);
                if (job != null)
                {
                    summary.Insert(0, redrawn
                        ? "Drawn again in the " + ReportLooks.Name(look) + " look from its own records" + (carried.Count > 0 ? ", with the changes asked for before made again" : "") + "."
                        : "Restyled in the " + ReportLooks.Name(look) + " look" + (carried.Count > 0 ? ", keeping the changes asked for before" : "") + ".");
                }
                if (PluginLogs.Enabled)
                {
                    // What is left once the rounds end, measured once more - only while logging (a second layout pass).
                    List<string> left = ReportDesigner.LayoutProblems(ReportDesigner.Open(built.Repx, _ctx.TrustedFolders));
                    left.AddRange(ReportDesigner.ValuesThatWrap(built.Repx, _ctx.TrustedFolders));
                    left.AddRange(ReportDesigner.HiddenText(built.Repx, original.Bytes, _ctx.TrustedFolders, ops));
                    left.AddRange(ReportDesigner.PageProblems(built.Repx, original.Bytes, _ctx.TrustedFolders, subsNow, ops));
                    PluginLogs.Write("[Report] \"" + name + "\" checking done: " + rounds + " round(s), " + checkWatch.ElapsedMilliseconds + "ms, " +
                                     fixedSoFar.Count + " fix(es)" + (lastRoundFixed ? ", stopped at the limit of " + MaxCheckRounds + " rounds (the last fix measured again by the program and kept)" : "") +
                                     "; left: " + (left.Count == 0 ? "nothing" : left.Count + " finding(s)"));
                    foreach (string l in left) PluginLogs.Write("[Report]     left: " + l);
                }

                ReportVersion version;
                lock (_gate)
                {
                    version = new ReportVersion
                    {
                        Report = name,
                        Version = NextVersion(name),
                        Original = hash,
                        Ops = ops,
                        Summary = OneLine(summary.Count > 0 ? string.Join(" ", summary) : (tpl != null ? "the design template" : "house style"), 200),
                        Main = MainOf(name),
                        // (an upload kept as it was downloaded is in the look its plan says)
                        Look = tpl != null ? "template" : keepAsIs ? basis.Look : look,
                        Wishes = job != null ? carried.ToList() : WithWish(designBasis?.Wishes, request),
                        FromData = basis != null && basis.FromData,
                        Made = basis != null && basis.FromData ? basis.Made : null
                    };
                    _ctx.Versions.Add(version);
                    _builtNow[Key(name)] = built.Repx;
                    if (pointed) _pointKept = true;
                    // the drawing in the new look is this version's original: kept for this turn...
                    if (redrawn) _originals[hash] = original;
                }
                // ...and filed on the chat like the first one, so later messages find it (under the report's own name)
                if (redrawn)
                {
                    try
                    {
                        _ctx.FileReport?.Invoke(name, original.Bytes);
                    }
                    catch (Exception ex)
                    {
                        PluginLogs.Write("[Report] \"" + name + "\" drawn in the " + look + " look not filed on the chat: " + ex.Message);
                    }
                }
                o.Version = version;
                o.Built = built;
                // an upload kept as it was (with its plan) has nothing to compare: the version is the file
                o.BeforePng = keepAsIs ? null : nowPng;
                o.BeforeLabel = basis == null || fromRecipe ? "your original" : "version " + basis.Version + (pointed && _pointEdited && job == null ? " + your changes" : "");
                o.CheckedLine = checkedLine;
                o.Template = tpl;
                if (pointed && _pointEdited && job == null) o.Note = "changed on the picture and by the agent";
                PluginLogs.Write("[Report] \"" + name + "\" version " + version.Version + " made: " + built.Repx.Length / 1024 + "KB repx, picture " +
                                 built.Png.Length / 1024 + "KB, total " + sw.ElapsedMilliseconds + "ms");

                var reply = new StringBuilder();
                reply.Append("Version ").Append(version.Version).Append(" of ").Append(name)
                     .Append(" is ready and shown to the user (picture, version switch, Side by side, Download). ");
                reply.Append("What changed: ").Append(summary.Count > 0 ? string.Join(" ", summary) : "the house style was applied.").Append(' ');
                if (job != null)
                {
                    reply.Append(redrawn ? "It was drawn again from its own records in the " : "It was made fresh from the original in the ").Append(ReportLooks.Name(look)).Append(" look")
                         .Append(carried.Count > 0 ? ", with the changes the user asked for before: " + string.Join("; ", carried.Select(w => "\"" + w + "\"")) : "")
                         .Append(job.StartOps != null && !noAi ? " (the one shown in the looks, checked again)" : "").Append(". ");
                }
                reply.Append(checkedLine).Append(' ');
                if (tpl != null) reply.Append(tpl.Saved ? "It follows the agent's saved design template \"" + tpl.Name + "\". " : "It copies this chat's design template \"" + tpl.Name + "\". ");
                if (o.Screenshot != null) reply.Append("It was fixed from the user's screenshot \"").Append(o.Screenshot).Append("\". ");
                if (pointed && _pointEdited && job == null)
                {
                    reply.Append("It builds on the changes the user made on the picture themselves (").Append(string.Join("; ", _pointSaid)).Append("), which it keeps. ");
                }
                reply.Append(shotNote);
                if (refusal.Length > 0) reply.Append("Part of the request was refused (shown in a red box): ").Append(refusal).Append(' ');
                if (built.Outcome.LogoKept) reply.Append("The report has its own picture, so it was kept and the settings logo was not added. ");
                foreach (string w in built.Outcome.Warnings) reply.Append("Note: ").Append(w).Append(". ");
                o.Reply = reply.ToString().Trim();
                return o;
            }
            catch (ReportRefusedException ex)
            {
                PluginLogs.Write("[Report] \"" + name + "\" not opened: " + ex.Message);
                o.Reply = "CANNOT OPEN " + name + ": " + ex.Message + ". Tell the user this in plain words.";
                o.Problem = "it can't be opened: " + ex.Message;
                return o;
            }
            catch (IntegrityException ex)
            {
                o.Reply = "ERROR: that change would have altered what the report shows (" + string.Join("; ", ex.Differences.Take(3)) +
                          "), so no version was made. Tell the user it could not be done safely and suggest a simpler change.";
                o.Problem = "that change would have altered what the report shows, so it was not made";
                return o;
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] \"" + name + "\" FAILED after " + sw.ElapsedMilliseconds + "ms: " + ex.GetType().Name + ": " + ex.Message);
                PluginLogs.Write("[Report] stack: " + OneLine(ex.ToString(), 2000));
                o.Reply = "ERROR: the report could not be redesigned (" + ex.Message + "). Tell the user it failed and that they can try again.";
                o.Problem = "it could not be redesigned (" + OneLine(ex.Message, 120) + ") - try again";
                return o;
            }
        }

        // One report's result under the reply: its red box (part of the request refused - or, in a batch, nothing could be
        // made), its card and its hidden marker. In a batch they share one tile of the grid. Under _gate.
        private void Commit(Outcome o, bool inGrid)
        {
            // A follow-up for a whole batch ("make the titles bigger") often changes nothing in a sub-report: no red tile.
            if (inGrid && o.Version == null && o.Refusal == null && o.Problem == NoChange && IsSub(o.Name)) return;
            if (inGrid) _html.Append("<div class=\"aipal-rpt-tile\" style=\"display:grid;gap:6px;min-width:0;\">");
            if (o.Refusal != null) _html.Append(RefusalHtml(inGrid ? o.Name + ": " + o.Refusal : o.Refusal));
            else if (o.Version == null && inGrid) _html.Append(RefusalHtml(o.Name + ": " + (o.Problem ?? "no new version was made") + "."));
            if (o.Version != null)
            {
                _markers.Append(MarkerFor(o.Version));
                // an uploaded report's charts count the picture's made-up rows (round 3, 20-Nov-2026): the line under it says so
                string under = o.SubsNote;
                if (!o.Version.FromData && ReportDesigner.HasBoundCharts(o.Version.Ops)) under = string.IsNullOrEmpty(under) ? BoundChartsPictureNote : under + " " + BoundChartsPictureNote;
                _html.Append(CardHtml(o.Name, o.Version.Version, o.Built, o.BeforePng, o.BeforeLabel, inGrid ? null : o.CheckedLine, o.Version.Look, o.Note, under, o.Version));
            }
            if (inGrid) _html.Append("</div>");
        }

        private const string NoChange = "the request did not change anything";

        // ------------------------------------------------------------------------------------------------ sub-reports

        /// <summary>How deep sub-reports are followed: five levels below the report (17-Nov-2026: COMP_GOAL_STAFF_CGK prints SUB1 >
        /// SUB2 > SUB3 > SUB4 > SUB5; at three, SUB4 and SUB5 were left in the old look without a word). Deeper ones are named
        /// to the user as left out.</summary>
        private const int MaxSubDepth = 5;

        /// <summary>A sub-report to restyle with the report that prints it: its file from the site's report folder.</summary>
        private sealed class SubFound
        {
            public string Name;
            public ReportFile Source;
            public string Main;     // the report that prints it
            public int Depth;       // 1 = printed by a report asked for, 2 = by one of its sub-reports, ...
            public string Folder;   // the site folder it was read from
        }

        // The sub-reports to restyle with these reports (4-Nov-2026): for each one uploaded with this message as a first
        // version AND the same as the site's own copy, the sub-reports its file names that are in that same folder (where
        // the print code loads them from), then theirs - except those this chat already has versions of. An edited file
        // can't make the agent read other reports: a report that isn't the site's copy gets none (a note says so). At most
        // room of them; notes get what the user should know (not taken, not found, over the limit, also printed elsewhere).
        private List<SubFound> FindSubReports(List<string> mains, int room, List<string> notes)
        {
            var roots = new List<SubFound>();
            foreach (string main in mains)
            {
                ReportFile f;
                lock (_gate)
                {
                    f = _ctx.Uploads.FirstOrDefault(u => Key(u.Name) == Key(main));
                    // not uploaded now, or uploaded again and carrying on from an earlier turn's version (its sub-reports were
                    // offered with that one)
                    ReportVersion earlier = f == null ? null : _versionsBefore.LastOrDefault(v => Key(v.Report) == Key(main));
                    if (f == null || (earlier != null && earlier.Original == ShortHash(f.Bytes))) continue;
                }
                roots.Add(new SubFound { Name = CleanName(f.Name), Source = f, Depth = 0 });
            }
            return FindSubReportsOf(roots, room, notes);
        }

        // The same, for these reports (their files as the chat has them).
        private List<SubFound> FindSubReportsOf(List<SubFound> roots, int room, List<string> notes)
        {
            var found = new List<SubFound>();
            var seen = new HashSet<string>(roots.Select(r => Key(r.Name)));
            var queue = new Queue<SubFound>(roots);
            var notSite = new List<string>();
            var missing = new List<string>();
            var over = new List<string>();
            var shared = new List<string>();
            var deeper = new List<string>();
            while (queue.Count > 0)
            {
                SubFound parent = queue.Dequeue();
                List<string> files = LinksOf(parent.Name, parent.Source).Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (files.Count == 0) continue;
                string folder = SiteFolderOf(parent.Name, parent.Source);
                if (folder == null)
                {
                    notSite.Add(parent.Name + " (" + string.Join(", ", files) + ")");
                    continue;
                }
                foreach (string file in files)
                {
                    if (!seen.Add(Key(file))) continue;
                    bool done;
                    lock (_gate)
                    {
                        done = _ctx.Versions.Any(v => Key(v.Report) == Key(file));
                    }
                    if (done) continue;
                    string path = Path.Combine(folder, file);
                    if (!File.Exists(path))
                    {
                        missing.Add(file);
                        continue;
                    }
                    if (found.Count >= room)
                    {
                        over.Add(file);
                        continue;
                    }
                    byte[] bytes;
                    try
                    {
                        bytes = File.ReadAllBytes(path);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        PluginLogs.Write("[Report] sub-report " + path + " could not be read: " + ex.Message);
                        missing.Add(file);
                        continue;
                    }
                    var sub = new SubFound { Name = file, Source = new ReportFile { Name = file, Bytes = bytes }, Main = parent.Name, Depth = parent.Depth + 1, Folder = folder };
                    found.Add(sub);
                    if (sub.Depth < MaxSubDepth) queue.Enqueue(sub);
                    else
                    {
                        // the last level followed: what it prints in turn is left out - and said so
                        List<string> more = LinksOf(sub.Name, sub.Source).Select(l => l.File).Distinct(StringComparer.OrdinalIgnoreCase)
                                                                      .Where(f => !seen.Contains(Key(f))).ToList();
                        if (more.Count > 0) deeper.Add(string.Join(", ", more) + " (printed by " + sub.Name + ")");
                    }
                }
            }
            // Printed by other reports too - not counting those restyled with it now.
            foreach (SubFound sub in found)
            {
                List<string> others = ReportDesigner.ReportsUsing(sub.Folder, sub.Name, sub.Main).Where(r => !seen.Contains(Key(r))).ToList();
                if (others.Count > 0)
                {
                    shared.Add(sub.Name + " is also printed by " + string.Join(", ", others.Take(6)) + (others.Count > 6 ? " and " + (others.Count - 6) + " more" : ""));
                }
            }
            if (notSite.Count > 0)
            {
                notes.Add("SUB-REPORTS NOT TAKEN: the uploaded file of " + string.Join("; ", notSite) + " is not the same as the site's own copy, so its " +
                          "sub-reports were not taken from the site's report folder - ask the user to upload them (several can go in one message).");
            }
            if (missing.Count > 0)
            {
                notes.Add("Named in the report's code but not in the site's report folder (often the other choice of an If ... Else; nothing to do unless the " +
                          "user has them): " + string.Join(", ", missing) + ".");
            }
            if (over.Count > 0)
            {
                notes.Add("SUB-REPORTS NOT DONE (at most " + MaxChangesPerTurn + " reports a message): " + string.Join(", ", over) +
                          " - ask the user to say \"do the remaining sub-reports\" in the next message.");
            }
            if (shared.Count > 0)
            {
                notes.Add("SHARED: " + string.Join("; ", shared) + " - copying the new version into the site changes those reports too; tell the user.");
            }
            if (deeper.Count > 0)
            {
                notes.Add("DEEPER: " + string.Join("; ", deeper) + " - more than " + MaxSubDepth + " levels below the report, so they are not restyled " +
                          "with it; tell the user they were left out (they can upload them to restyle them).");
            }
            return found;
        }

        // A sub-report asked for by name that wasn't done yet ("do the remaining sub-reports"): read from the site folder of a
        // report in this chat that prints it - only a report that is the site's own copy. Never throws.
        private void FetchNamedSub(string reportName)
        {
            string asked = CleanName(reportName);
            if (asked.Length == 0) return;
            try
            {
                List<string> reports;
                lock (_gate)
                {
                    reports = _ctx.Versions.Select(v => v.Report).Concat(_ctx.Uploads.Select(u => CleanName(u.Name)))
                                  .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
                foreach (string r in reports)
                {
                    ReportFile f;
                    lock (_gate)
                    {
                        f = _ctx.Uploads.FirstOrDefault(u => Key(u.Name) == Key(r));
                        ReportVersion v = f == null ? Current(r) : null;
                        if (v != null) f = OriginalFor(v.Report, v.Original);
                    }
                    if (f == null) continue;
                    string file = LinksOf(r, f).Select(l => l.File).FirstOrDefault(x => Key(x) == Key(asked));
                    string folder = file == null ? null : SiteFolderOf(r, f);
                    if (folder == null || !File.Exists(Path.Combine(folder, file))) continue;
                    var sub = new ReportFile { Name = file, Bytes = File.ReadAllBytes(Path.Combine(folder, file)) };
                    lock (_gate)
                    {
                        _fetched[Key(file)] = sub;
                        _mainOf[Key(file)] = r;
                    }
                    PluginLogs.Write("[Report] sub-report " + file + " taken from the site (printed by " + r + ")");
                    return;
                }
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] sub-report \"" + asked + "\" could not be taken from the site: " + ex.Message);
            }
        }

        // The site folder a report's file came from, or null when it isn't the same as a file there (an edited copy, or one
        // from somewhere else). Once a turn per report. Never throws.
        private string SiteFolderOf(string name, ReportFile f)
        {
            string key = Key(name), folder;
            lock (_gate)
            {
                if (_siteFolder.TryGetValue(key, out folder)) return folder;
            }
            try
            {
                string copy = ReportDesigner.TrustedCopyOf(f.Bytes, _ctx.TrustedFolders);
                folder = copy == null ? null : Path.GetDirectoryName(copy);
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] \"" + name + "\" site folder not found: " + ex.Message);
                folder = null;
            }
            lock (_gate)
            {
                _siteFolder[key] = folder;
            }
            return folder;
        }

        // The sub-reports a report prints by its own file (ReportDesigner.SubReportLinks; a box named like a report file
        // counts when its site folder - or, for a file that isn't the site's copy, any of the site's folders - has that
        // file). Once a turn per report. Never throws.
        private List<ReportDesigner.SubReportLink> LinksOf(string name, ReportFile f)
        {
            string key = Key(name);
            List<ReportDesigner.SubReportLink> links;
            lock (_gate)
            {
                if (_links.TryGetValue(key, out links)) return links;
            }
            try
            {
                string folder = SiteFolderOf(name, f);
                List<string> where = folder != null ? new List<string> { folder } : _ctx.TrustedFolders;
                links = ReportDesigner.SubReportLinks(f.Bytes, ReportDesigner.Open(f.Bytes, _ctx.TrustedFolders),
                                                      file => where.Any(d => File.Exists(Path.Combine(d, file))));
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] \"" + name + "\" sub-reports not read: " + ex.Message);
                links = new List<ReportDesigner.SubReportLink>();
            }
            lock (_gate)
            {
                _links[key] = links;
            }
            return links;
        }

        // What a report's picture shows inside its sub-report boxes: for each box, the newest version of its sub-report in
        // this chat (before = as the user saw it before this turn; else with this turn's new ones), or the sub-report's file
        // on the site. A box filled by one of two files (If ... Else) shows the first one there is. Null when there is
        // nothing to show. Each call of the result opens a fresh copy (a picture changes what it draws).
        private Func<string, XtraReport> SubsFor(string name, ReportFile original, bool before)
        {
            List<ReportDesigner.SubReportLink> links = LinksOf(name, original).Where(l => !string.IsNullOrEmpty(l.Box)).ToList();
            if (links.Count == 0) return null;
            string folder = SiteFolderOf(name, original);
            var byBox = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (IGrouping<string, ReportDesigner.SubReportLink> box in links.GroupBy(l => l.Box, StringComparer.OrdinalIgnoreCase))
            {
                foreach (ReportDesigner.SubReportLink l in box)
                {
                    byte[] bytes = SubBytes(l.File, folder, before);
                    if (bytes == null) continue;
                    byBox[box.Key] = bytes;
                    break;
                }
            }
            if (byBox.Count == 0) return null;
            return box =>
            {
                byte[] b;
                return byBox.TryGetValue(box ?? "", out b) ? ReportDesigner.Open(b, _ctx.TrustedFolders) : null;
            };
        }

        // A sub-report as the picture shows it: made this turn, else its version shown last, else its file on the site.
        private byte[] SubBytes(string file, string folder, bool before)
        {
            string key = Key(file);
            ReportVersion v;
            lock (_gate)
            {
                byte[] built;
                if (!before && _builtNow.TryGetValue(key, out built)) return built;
                v = (before ? _versionsBefore : _ctx.Versions).LastOrDefault(x => Key(x.Report) == key);
            }
            try
            {
                if (v != null)
                {
                    ReportFile original;
                    lock (_gate)
                    {
                        original = OriginalFor(v.Report, v.Original);
                    }
                    if (original != null)
                    {
                        XtraReport work = ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders);
                        ReportDesigner.ApplyOps(work, v.Ops, _ctx.Style);
                        return ReportDesigner.Save(work);
                    }
                }
                string path = folder == null ? null : Path.Combine(folder, file);
                return path != null && File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] sub-report " + file + " not drawn inside: " + ex.Message);
                return null;
            }
        }

        // The report that prints this one, when the agent took it from the site as a sub-report (this turn, or before).
        private string MainOf(string name)
        {
            string key = Key(name), main;
            lock (_gate)
            {
                if (_mainOf.TryGetValue(key, out main)) return main;
                return _ctx.Versions.LastOrDefault(v => Key(v.Report) == key && !string.IsNullOrEmpty(v.Main))?.Main;
            }
        }

        // A report that prints inside another: named so (the site's "Sub..." names), or taken from the site as one. A report
        // the agent made from data never is, whatever its title says ("Substitute Teachers").
        private bool IsSub(string name)
        {
            bool made;
            lock (_gate)
            {
                made = _ctx.Versions.Any(v => v.FromData && Key(v.Report) == Key(name));
            }
            return (IsSubReport(name) && !made) || MainOf(name) != null;
        }

        // A report file of the site's folders, read again for a version made from it - only while it is still exactly the
        // file that version was made from (hash). A sub-report the agent took from the site isn't filed with the chat.
        private ReportFile SiteFile(string name, string hash)
        {
            string n = CleanName(name);
            if (n.Length == 0 || string.IsNullOrEmpty(hash) || !n.EndsWith(".repx", StringComparison.OrdinalIgnoreCase) ||
                n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            foreach (string folder in _ctx.TrustedFolders)
            {
                try
                {
                    string path = Path.Combine(folder, n);
                    if (!File.Exists(path)) continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    if (ShortHash(bytes) == hash) return new ReportFile { Name = n, Bytes = bytes };
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // the next folder
                }
            }
            return null;
        }

        // Two change lists alike, numbers compared by value: the designer writes 12 one time and 12.0 the next for the same
        // size, and a check round that changed nothing counted as a fix - one more round for nothing (4-Nov-2026).
        private static bool SameOps(JArray a, JArray b)
        {
            // the program's column-gap mark is no change of the AI's or the user's; the charts (20-Nov-2026) are compared on
            // their own, wherever they stand in the list
            if (a == null || b == null) return false;
            JObject ca = ChartsOpIn(a), cb = ChartsOpIn(b);
            JObject sa = ReportDesigner.SlotsOpIn(a), sb = ReportDesigner.SlotsOpIn(b);      // the slots too (30-Nov-2026)
            JObject la = ReportDesigner.ColumnsOpIn(a), lb = ReportDesigner.ColumnsOpIn(b);  // and the list's columns
            JObject ta = ReportDesigner.TableStyleOpIn(a), tb = ReportDesigner.TableStyleOpIn(b);    // and the table's look (3-Dec-2026)
            return Canonical(ForAI(a)) == Canonical(ForAI(b)) && (ca == null ? cb == null : cb != null && Canonical(ca) == Canonical(cb)) &&
                   (sa == null ? sb == null : sb != null && Canonical(sa) == Canonical(sb)) &&
                   (la == null ? lb == null : lb != null && Canonical(la) == Canonical(lb)) &&
                   (ta == null ? tb == null : tb != null && Canonical(ta) == Canonical(tb));
        }

        private static string Canonical(JToken t)
        {
            switch (t.Type)
            {
                case JTokenType.Integer:
                case JTokenType.Float:
                    return ((double)t).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                case JTokenType.Array:
                    return "[" + string.Join(",", t.Children().Select(Canonical)) + "]";
                case JTokenType.Object:
                    return "{" + string.Join(",", ((JObject)t).Properties().Select(p => JsonConvert.ToString(p.Name) + ":" + Canonical(p.Value))) + "}";
                default:
                    return t.ToString(Formatting.None);
            }
        }

        // ------------------------------------------------------------------------------------------------ design templates

        // The design the reports copy this turn: this chat's own template while it is on (from the newest template marker,
        // or UseDesignTemplate this turn), else the template saved as the house style, else none - the house colour and
        // font. Loaded once a turn; a chat template whose file has gone is skipped (logged).
        private DesignTemplate ActiveTemplate()
        {
            lock (_gate)
            {
                if (_templateLoaded) return _template;
                _templateLoaded = true;
                if (_ctx.ChatTemplate != null)
                {
                    try
                    {
                        ReportFile f = DesignFile(_ctx.ChatTemplate.Name, _ctx.ChatTemplate.Hash);
                        byte[] jpeg = f == null ? null : TemplatePicture(f);
                        if (jpeg != null)
                        {
                            return _template = new DesignTemplate { Name = CleanName(f.Name), Hash = _ctx.ChatTemplate.Hash, Jpeg = jpeg };
                        }
                        PluginLogs.Write("[Report] the chat's design template \"" + _ctx.ChatTemplate.Name + "\" is no longer in the conversation");
                    }
                    catch (Exception ex)
                    {
                        PluginLogs.Write("[Report] the chat's design template could not be read: " + ex.Message);
                    }
                }
                return _template = SavedTemplate();
            }
        }

        private DesignTemplate SavedTemplate()
        {
            ReportStyle s = _ctx.Style;
            return s?.TemplateJpeg == null ? null
                : new DesignTemplate { Name = s.TemplateName, Jpeg = s.TemplateJpeg, Saved = true, SavedBy = s.TemplateBy, SavedOn = s.TemplateOn };
        }

        // A PDF or picture of this conversation: uploaded with this message, or filed on an earlier one. The filed copy of a
        // picture can be smaller than the upload (the platform shrinks big photos), so a name without its hash is accepted
        // when the hash finds nothing.
        private ReportFile DesignFile(string name, string hash)
        {
            string asked = CleanName(name);
            if (asked.Length == 0) return null;
            ReportFile f;
            lock (_gate)
            {
                f = _ctx.DesignFiles.FirstOrDefault(d => string.Equals(CleanName(d.Name), asked, StringComparison.OrdinalIgnoreCase));
            }
            if (f != null) return f;
            if (!string.IsNullOrEmpty(hash)) f = _ctx.LoadOriginal?.Invoke(asked, hash);
            return f ?? _ctx.LoadOriginal?.Invoke(asked, null);
        }

        /// <summary>Page 1 of a PDF, or the picture itself, as a JPEG (longest side maxEdge): what the designer copies from.</summary>
        public static byte[] TemplatePicture(ReportFile f, int maxEdge = 1600)
        {
            if (f?.Bytes == null || f.Bytes.Length == 0) return null;
            bool pdf = f.Bytes.Length > 4 && f.Bytes[0] == '%' && f.Bytes[1] == 'P' && f.Bytes[2] == 'D' && f.Bytes[3] == 'F';
            if (pdf)
            {
                List<byte[]> pages = new ImageHelper().ConvertFromPdfForGpt52(f.Bytes, maxEdge);
                return pages == null || pages.Count == 0 ? null : ReportDesigner.ToJpeg(pages[0], maxEdge);
            }
            return ReportDesigner.ToJpeg(f.Bytes, maxEdge);
        }

        /// <summary>A file that can be a design template: a PDF or a picture.</summary>
        public static bool IsDesignFileName(string name)
        {
            string ext = (Path.GetExtension(CleanName(name)) ?? "").ToLowerInvariant();
            return ext == ".pdf" || ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".tif" || ext == ".tiff";
        }

        private static string TemplateMarkerFor(string name, string hash, bool on)
        {
            var j = new JObject { ["n"] = name ?? "", ["h"] = hash ?? "", ["on"] = on };
            return "<!--" + TemplateMarker + ":" + Convert.ToBase64String(Encoding.UTF8.GetBytes(j.ToString(Formatting.None))) + "-->";
        }

        /// <summary>The design template a conversation uses, from its newest template marker (replies newest first): null = none, or stopped.</summary>
        public static TemplateRef TemplateFrom(IEnumerable<string> assistantRepliesNewestFirst)
        {
            var rx = new Regex("<!--" + TemplateMarker + @":([A-Za-z0-9+/=]+)-->");
            foreach (string reply in assistantRepliesNewestFirst ?? Enumerable.Empty<string>())
            {
                MatchCollection found = rx.Matches(reply ?? "");
                if (found.Count == 0) continue;
                try
                {
                    // The last marker in that reply wins (a stop after a start, in the same answer).
                    JObject j = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(found[found.Count - 1].Groups[1].Value)));
                    bool on = j["on"]?.Type == JTokenType.Boolean && (bool)j["on"];
                    string n = (string)j["n"] ?? "";
                    return on && n.Trim().Length > 0 ? new TemplateRef { Name = n, Hash = (string)j["h"] ?? "" } : null;
                }
                catch
                {
                    return null;   // a damaged marker: no template rather than a wrong one
                }
            }
            return null;
        }

        /// <summary>The reports of the newest reply that showed versions (replies newest first): "all of them" in a follow-up.</summary>
        public static List<string> LastBatchFrom(IEnumerable<string> assistantRepliesNewestFirst)
        {
            foreach (string reply in assistantRepliesNewestFirst ?? Enumerable.Empty<string>())
            {
                List<ReportVersion> shown = VersionsFrom(new[] { reply });
                if (shown.Count > 0) return shown.Select(v => v.Report).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            return new List<string>();
        }

        // ------------------------------------------------------------------------------------------------ preset looks

        private const string SubsFoundTag = "SUB-REPORTS FOUND";

        // The look this turn's reports get when nothing else decides: picked this turn (UseLook), else this chat's own, else
        // the agent's default.
        private string EffectiveLook()
        {
            lock (_gate)
            {
                string chat = _lookSet ? _lookNow : _ctx.ChatLook;
                return ReportLooks.Normalise(chat) ?? ReportLooks.Normalise(_ctx.Style.Look) ?? ReportLooks.Default;
            }
        }

        // A follow-up keeps the look of the version it builds on (one made before the looks = Classic); a first version, or
        // one built on a design template's version, gets this chat's look.
        private string LookFor(ReportVersion basis)
        {
            string k = basis == null ? null : basis.Look == null ? ReportLooks.Default : ReportLooks.Normalise(basis.Look);
            return k ?? EffectiveLook();
        }

        // The look a version is in: null for a design template's.
        private static string LookOf(ReportVersion v)
        {
            return v.Look == null ? ReportLooks.Default : ReportLooks.Normalise(v.Look);
        }

        // A version's wishes: those of the version it was built on, then the user's request for it (the newest 8 kept).
        private static List<string> WithWish(List<string> earlier, string request)
        {
            var list = (earlier ?? new List<string>()).ToList();
            string w = OneLine(request, 200);
            if (w.Length > 0 && (list.Count == 0 || list[list.Count - 1] != w)) list.Add(w);
            return list.Skip(Math.Max(0, list.Count - 8)).ToList();
        }

        // A saved design template wins over the looks (the user's rule, 5-Nov-2026): the tool's answer when there is one.
        private string SavedTemplateWins()
        {
            ReportStyle s = _ctx.Style;
            if (s?.TemplateJpeg == null) return null;
            return "SAVED DESIGN WINS: the agent's house style is the saved design template \"" + s.TemplateName + "\"" +
                   (string.IsNullOrEmpty(s.TemplateBy) ? "" : " (saved by " + s.TemplateBy + (string.IsNullOrEmpty(s.TemplateOn) ? "" : " on " + s.TemplateOn) + ")") +
                   ", and it wins over the preset looks, so they are not used. Nothing was changed. Tell the user in one or two sentences, and that the " +
                   "template can be removed in the agent's Report Design settings - then the looks apply.";
        }

        // The question under a report's first version, once per chat. The user, 16-Nov-2026: "instead of just instantly showing
        // me the suggestion for the multiple design can it ask me if i want to look at other template or even add the
        // pill/dashboard" - one question with a button each (their pick of two mocks): see the other looks, add summary boxes
        // (when the report has grand totals and no boxes yet), add pills (the agent asks which column and colours first), or
        // no. Before, the buttons offered each look straight away. Under _gate.
        private string OfferLooks(string look, bool boxes, List<string> codeColumns)
        {
            string now = ReportLooks.Normalise(look) ?? ReportLooks.Default;
            var choices = new List<string> { SeeLooksChoice };
            if (boxes) choices.Add(AddBoxesChoice);
            choices.Add(AddPillsChoice);
            choices.Add(NoThanksChoice);
            string question = OfferQuestion + (boxes ? ", or add summary boxes or pills?" : ", or add pills?");
            _markers.Append("<!--" + AzureOpenAIService.OptionsMarker + ":" + question + "::" + string.Join("|", choices) + "-->");
            return "It is in the " + ReportLooks.Name(now) + " look. A question with buttons (\"" + question + "\": " + string.Join(", ", choices) +
                   ") is added under the reply automatically - do not ask it yourself, do not add your own buttons, and do not list the looks." +
                   (codeColumns.Count > 0 ? " Columns of this report that hold short codes (for \"" + AddPillsChoice + "\"): " + string.Join("; ", codeColumns.Select(c => "\"" + c + "\"")) + "." : "");
        }

        private const string OfferQuestion = "Would you like to see other looks";
        private const string SeeLooksChoice = "See other looks";
        private const string AddBoxesChoice = "Add summary boxes";
        private const string AddPillsChoice = "Add pills";
        private const string NoThanksChoice = "No, thanks";

        // The version has grand totals a summary box could show, and no boxes yet.
        private bool CanAddBoxes(Built built)
        {
            if (built?.Repx == null) return false;
            try
            {
                XtraReport made = ReportDesigner.Open(built.Repx, _ctx.TrustedFolders);
                return ReportDesigner.HasReportTotals(made) && !ReportDesigner.HasSummaryBoxes(made);
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] could not tell whether the report has totals: " + ex.Message);
                return false;
            }
        }

        // The change list of the look the user picked, as "show me the looks" drew it beside the version they still see (the
        // newest drawing of that report only); null = design it again.
        private JArray PreviewOps(string report, string look)
        {
            lock (_gate)
            {
                ReportVersion cur = Current(report);
                LookPreviews p = _ctx.Previews.FirstOrDefault(x => Key(x.Report) == Key(report));
                JArray ops;
                if (cur == null || p == null || p.Version != cur.Version || p.Original != cur.Original || !p.Ops.TryGetValue(look, out ops)) return null;
                return (JArray)ops.DeepClone();
            }
        }

        private static string LookMarkerFor(string look)
        {
            var j = new JObject { ["k"] = look ?? "" };
            return "<!--" + LookMarker + ":" + Convert.ToBase64String(Encoding.UTF8.GetBytes(j.ToString(Formatting.None))) + "-->";
        }

        private static string PreviewsMarkerFor(LookPreviews p)
        {
            var looks = new JObject();
            foreach (KeyValuePair<string, JArray> kv in p.Ops) looks[kv.Key] = kv.Value;
            var j = new JObject { ["r"] = p.Report, ["o"] = p.Original, ["v"] = p.Version, ["looks"] = looks };
            return "<!--" + PreviewsMarker + ":" + Convert.ToBase64String(Encoding.UTF8.GetBytes(j.ToString(Formatting.None))) + "-->";
        }

        /// <summary>The look a conversation picked, from its newest look marker (replies newest first): null = it follows the agent's default.</summary>
        /// <summary>Did any of these replies carry the offer under a first version (OfferLooks: "Would you like to see other looks...",
        /// or before 16-Nov-2026 "See it in another look...")?</summary>
        public static bool LooksOfferedIn(IEnumerable<string> assistantReplies)
        {
            string tag = "<!--" + AzureOpenAIService.OptionsMarker + ":";
            return (assistantReplies ?? Enumerable.Empty<string>()).Any(r => (r ?? "").Contains(tag + OfferQuestion) || (r ?? "").Contains(tag + "See it in another look"));
        }

        public static string ChatLookFrom(IEnumerable<string> assistantRepliesNewestFirst)
        {
            var rx = new Regex("<!--" + LookMarker + @":([A-Za-z0-9+/=]+)-->");
            foreach (string reply in assistantRepliesNewestFirst ?? Enumerable.Empty<string>())
            {
                MatchCollection found = rx.Matches(reply ?? "");
                if (found.Count == 0) continue;
                try
                {
                    JObject j = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(found[found.Count - 1].Groups[1].Value)));
                    return ReportLooks.Normalise((string)j["k"]);
                }
                catch
                {
                    return null;   // a damaged marker: the default look rather than a wrong one
                }
            }
            return null;
        }

        /// <summary>The looks "show me the looks" drew in a conversation (replies newest first), newest first - the last few.</summary>
        public static List<LookPreviews> PreviewsFrom(IEnumerable<string> assistantRepliesNewestFirst)
        {
            var list = new List<LookPreviews>();
            var rx = new Regex("<!--" + PreviewsMarker + @":([A-Za-z0-9+/=]+)-->");
            foreach (string reply in assistantRepliesNewestFirst ?? Enumerable.Empty<string>())
            {
                foreach (Match m in rx.Matches(reply ?? ""))
                {
                    try
                    {
                        JObject j = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value)));
                        var p = new LookPreviews { Report = (string)j["r"], Original = (string)j["o"] ?? "", Version = j["v"]?.Type == JTokenType.Integer ? (int)j["v"] : 0 };
                        foreach (JProperty look in (j["looks"] as JObject ?? new JObject()).Properties())
                        {
                            string k = ReportLooks.Normalise(look.Name);
                            if (k != null && look.Value is JArray) p.Ops[k] = (JArray)look.Value;
                        }
                        if (!string.IsNullOrWhiteSpace(p.Report) && p.Ops.Count > 0) list.Add(p);
                    }
                    catch
                    {
                        // a damaged marker: that look is designed again if the user picks it
                    }
                }
                if (list.Count >= 6) break;
            }
            return list;
        }

        // "Show me the looks": the report in each look side by side - the version the user sees in its own look, the others as
        // drawn now - each with its name and words, and "Use this look" (chat.js sends it as the user's message).
        private string LooksHtml(ReportVersion cur, string now, byte[] nowPng, List<KeyValuePair<string, Outcome>> drawn, string chatLook)
        {
            string stem = Path.GetFileNameWithoutExtension(cur.Report);
            string def = ReportLooks.Normalise(_ctx.Style.Look) ?? ReportLooks.Default;
            var sb = new StringBuilder();
            sb.Append("<div class=\"aipal-rpt\" data-aipal-rpt=\"").Append(Enc("the looks of " + cur.Report + ": " + string.Join(", ", ReportLooks.Keys.Select(ReportLooks.Name))))
              .Append("\" data-aipal-looks style=\"margin-top:10px;\">");
            sb.Append("<div style=\"display:grid;grid-template-columns:repeat(auto-fill,minmax(190px,1fr));gap:10px;align-items:start;max-width:880px;\">");
            foreach (string k in ReportLooks.Keys)
            {
                bool isNow = k == now;
                Outcome d = drawn.Where(x => x.Key == k).Select(x => x.Value).FirstOrDefault();
                byte[] png = isNow ? nowPng : d?.PreviewOps != null ? d.Built?.Png : null;
                string label = stem + " in the " + ReportLooks.Name(k) + " look" + (isNow ? " (version " + cur.Version + ")" : "");
                sb.Append("<div class=\"aipal-rpt-tile\" style=\"background:#fff;border:1px solid ").Append(isNow ? "#0078D4" : "#E2E2E2")
                  .Append(";border-radius:8px;overflow:hidden;display:grid;grid-template-rows:auto 1fr;color:#24212B;").Append(isNow ? "box-shadow:0 0 0 1px #0078D4;" : "").Append("\">");
                if (png != null)
                {
                    sb.Append("<button type=\"button\" class=\"aipal-rpt-pic\" title=\"Click to enlarge\" style=\"border:0;border-bottom:1px solid #eee;padding:0;margin:0;background:#fff;cursor:zoom-in;display:block;height:170px;overflow:hidden;width:100%;\">")
                      .Append("<img data-aipal-rpt-img=\"new\" data-label=\"").Append(Enc(label)).Append("\" alt=\"").Append(Enc(label))
                      .Append("\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(png)).Append("\" style=\"display:block;width:100%;height:100%;object-fit:cover;object-position:top;\" /></button>");
                }
                else
                {
                    sb.Append("<div style=\"height:170px;display:grid;place-items:center;border-bottom:1px solid #eee;background:#FBEDEC;color:#8A2F2A;font-size:.8em;padding:8px;text-align:center;\">")
                      .Append("Could not be drawn</div>");
                }
                sb.Append("<div style=\"padding:7px 9px 9px;display:grid;gap:4px;align-content:start;\">")
                  .Append("<span style=\"font-size:.86em;font-weight:700;display:flex;align-items:center;gap:6px;\">").Append(Enc(ReportLooks.Name(k)));
                if (k == def) sb.Append("<span style=\"font-size:.8em;font-weight:500;color:#555;\">default</span>");
                sb.Append("</span><span style=\"font-size:.76em;color:#666;line-height:1.35;\">").Append(Enc(ReportLooks.Describe(k))).Append("</span>");
                if (isNow)
                {
                    sb.Append("<span style=\"font-size:.76em;font-weight:500;color:#22412F;display:flex;gap:4px;\">").Append(IconCheck)
                      .Append("<span>").Append(k == chatLook ? "This chat uses it now" : "The version you see now").Append("</span></span>");
                }
                else if (png != null)
                {
                    sb.Append("<button type=\"button\" data-aipal-look=\"").Append(Enc("Use the " + ReportLooks.Name(k) + " look"))
                      .Append("\" style=\"border:0;background:none;padding:0;margin:0;color:#0078D4;font-size:.8em;cursor:pointer;justify-self:start;font-family:inherit;\">Use this look</button>");
                }
                sb.Append("</div></div>");
            }
            sb.Append("</div></div><!--aipal-rpt-end-->");
            return sb.ToString();
        }

        // "A.repx, B.repx" (or one a line, or a list) -> the names, each once, in order.
        private static List<string> SplitNames(string names)
        {
            var list = new List<string>();
            foreach (string part in Regex.Split(names ?? "", "[,;|\\n\\[\\]]"))
            {
                string n = CleanName(part);
                if (n.Length > 0 && !list.Any(x => Key(x) == Key(n))) list.Add(n);
            }
            return list;
        }

        private string UploadsLog()
        {
            return _ctx.Uploads.Count == 0 ? "  no upload this turn"
                : "  uploads=" + string.Join(", ", _ctx.Uploads.Select(u => "\"" + u.Name + "\" " + (u.Bytes.Length / 1024) + "KB"));
        }

        [KernelFunction]
        [Description("Show an earlier version of a report again (undo / go back). The next change then builds on it. Nothing is deleted: every version stays in the chat.")]
        public string GoBackToVersion(
            [Description("The report's file name. Leave empty for the one worked on last.")] string reportName,
            [Description("The version number to go back to (for undo: the version before the one the user sees).")] int version)
        {
            PluginLogs.Write("[Report] GoBackToVersion CALLED report=\"" + (reportName ?? "") + "\" version=" + version);
            string name;
            ReportVersion current, target;
            lock (_gate)
            {
                if (++_changes > MaxChangesPerTurn)
                {
                    return "ERROR: that is enough report changes for one message. Ask the user to send the next change in a new message.";
                }
                string asked = CleanName(reportName);
                if (asked.Length == 0 && _ctx.Versions.Count > 0) asked = _ctx.Versions[_ctx.Versions.Count - 1].Report;
                current = Current(asked);
                if (current == null)
                {
                    return "ERROR: there are no versions of " + (asked.Length > 0 ? asked : "any report") + " in this conversation yet.";
                }
                name = current.Report;
                string key = Key(name);
                target = _ctx.Versions.LastOrDefault(v => Key(v.Report) == key && v.Version == version);
                if (target == null)
                {
                    return "ERROR: there is no version " + version + " of " + name + ". Its versions are " +
                           string.Join(", ", _ctx.Versions.Where(v => Key(v.Report) == key).Select(v => v.Version).Distinct().OrderBy(v => v)) + ".";
                }
            }
            if (target.Version == current.Version)
            {
                return "Version " + version + " of " + name + " is already the one the user sees. Tell the user.";
            }

            try
            {
                string checkedLine, unused;
                Built back = Rebuild(target, out checkedLine);
                Built left = Rebuild(current, out unused);
                ReportVersion shown = target.ShownAgain();
                shown.Report = name;
                lock (_gate)
                {
                    _ctx.Versions.Add(shown);
                    _markers.Append(MarkerFor(shown));
                    _html.Append(CardHtml(name, target.Version, back, left.Png, "version " + current.Version, checkedLine, shown.Look, null,
                                          !shown.FromData && ReportDesigner.HasBoundCharts(shown.Ops) ? BoundChartsPictureNote : null, shown));
                }
                return "Back to version " + target.Version + " of " + name + " (shown to the user, compared with version " + current.Version +
                       "). Every version stays in this chat; the next change builds on version " + target.Version + ".";
            }
            catch (ReportMissingException)
            {
                return "ERROR: the original file of " + name + " is no longer in this conversation. Ask the user to upload it again.";
            }
            catch (ReportRefusedException ex)
            {
                return "CANNOT OPEN " + name + ": " + ex.Message + ". Tell the user this in plain words.";
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] GoBackToVersion FAILED: " + ex.GetType().Name + ": " + ex.Message);
                return "ERROR: version " + version + " could not be shown again (" + ex.Message + "). Tell the user it failed.";
            }
        }

        // A "No" to a question under a report ("No, leave them out", "No, thanks", 23-Nov-2026 - the user: after "No" only the
        // sentence showed, the report was scrolled out of sight): the report the user sees is shown again under the answer, as
        // it is - no change, no new version, so no marker (the versions stay as they were). Its card still works: "Edit or ask
        // on the picture" finds the version by its name and number in the chat (AgentService.ReportEdit).
        [KernelFunction]
        [Description("Show the report as it is again under your answer, when the user says No to a question under it (\"No, leave them out\", \"No, thanks\"). No change and no new version.")]
        public string ShowVersionAgain(
            [Description("The report's file name. Leave empty for the one worked on last.")] string reportName)
        {
            PluginLogs.Write("[Report] ShowVersionAgain CALLED report=\"" + (reportName ?? "") + "\"");
            string name;
            ReportVersion shown;
            lock (_gate)
            {
                if (_shownAgain) return "It is already shown under your answer. Answer in one short sentence.";
                string asked = CleanName(reportName);
                if (asked.Length == 0 && _ctx.Versions.Count > 0) asked = _ctx.Versions[_ctx.Versions.Count - 1].Report;
                shown = Current(asked);
                if (shown == null)
                {
                    return "ERROR: there are no versions of " + (asked.Length > 0 ? asked : "any report") + " in this conversation yet. Answer in one short sentence.";
                }
                name = shown.Report;
            }
            try
            {
                string unused;
                Built b = Rebuild(shown, out unused);
                lock (_gate)
                {
                    if (_shownAgain) return "It is already shown under your answer. Answer in one short sentence.";
                    _shownAgain = true;
                    _html.Append(CardHtml(name, shown.Version, b, null, null, null, shown.Look, null,
                                          !shown.FromData && ReportDesigner.HasBoundCharts(shown.Ops) ? BoundChartsPictureNote : null, shown));
                }
                return "Version " + shown.Version + " of " + name + " is shown again under your answer, unchanged (no new version). " +
                       "Answer in one short sentence; don't describe the picture.";
            }
            catch (ReportMissingException)
            {
                return "ERROR: the original file of " + name + " is no longer in this conversation, so it can't be shown again. Answer in one short sentence.";
            }
            catch (ReportRefusedException ex)
            {
                return "CANNOT OPEN " + name + ": " + ex.Message + ". Answer in one short sentence.";
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] ShowVersionAgain FAILED: " + ex.GetType().Name + ": " + ex.Message);
                return "ERROR: the report could not be shown again (" + ex.Message + "). Answer in one short sentence.";
            }
        }

        // ------------------------------------------------------------------------------------------------ charts

        // Round 2 of the charts (20-Nov-2026, the boss's charts; the user's go for the chat and the picture editor): a report
        // made from data (the Adhoc Query lightbulb's, or MakeReportFromData's) carries its charts as the program's own
        // operation in its change list (DataReportBuilder.ChartsOpName). ChangeCharts and the quick changes on the picture set
        // it; every other new version carries it over as it is - the AI is never shown it - and a new main colour of the whole
        // report from the AI ("use green") recolours the charts in the main colour. A version without one shows the charts its
        // drawing has (a lightbulb report handed over with charts).

        [KernelFunction]
        [Description("Add, change or take off the CHARTS on page 1 of a report. A report made from data (handed over from the Adhoc Query lightbulb, or made here with MakeReportFromData): one chart per count table (the report's counts by value) as bars, bars across or a pie, a line over time per date column (records each month), and a bell curve per number column (how its values spread), drawn by the PROGRAM from the report's own rows under the summary. An UPLOADED .repx: charts at the top of page 1 that count a printed column's values (bars, bars across or a pie - no line, no bell curve) of the rows the report has when it prints. Each in a colour, as the next version, no AI. Call it for \"Add charts\", \"add a chart of gender\", \"make gender a pie\", \"Show Gender as a pie\", \"make race bars across\", \"add a line of the start dates\", \"add a bell curve of the salary\", \"make the race chart green\", \"take the charts off\".")]
        public string ChangeCharts(
            [Description("The report's file name. Leave empty for the one worked on last.")] string reportName,
            [Description("ALL the charts the report should have after the change, as column:kind:colour separated by commas, e.g. \"EMPE_RACE:bars:, EMPE_SEX:pie:many\" - start from the charts it has now (your instructions list them) and change only what the user asked (another kind keeps the chart's colour). column = for a report made from data, one of its count-table columns (kind bars, across or pie), one of its date columns (kind line) or one of its number columns (kind bell); for an uploaded report, one of its printed columns (kind bars, across or pie); colour = empty for the report's main colour, or blue, orange, green, violet, or many (a pie only: one colour per slice - only when the user asks for it). \"suggested\" = \"Add charts\" with nothing named: a bar chart for every count table of a report made from data; on an uploaded report it asks the user which column, with buttons for the likeliest few (the others can be typed). Empty = no charts (take them all off).")] string charts)
        {
            PluginLogs.Write("[Report] ChangeCharts CALLED report=\"" + (reportName ?? "") + "\" charts=\"" + OneLine(charts, 300) + "\"");
            lock (_gate)
            {
                if (++_changes > MaxChangesPerTurn) return "ERROR: that is enough report changes for one message. Ask the user to send the next change in a new message.";
            }
            string name, problem;
            ReportFile original;
            ReportVersion basis;
            bool pointed;
            lock (_gate)
            {
                problem = Resolve(reportName, out name, out original, out basis);
                pointed = problem == null && IsPointedAt(name) && basis != null && basis == _pointBasis;
            }
            if (problem != null) return problem;
            DataReportPlan plan = basis != null && basis.FromData ? MadePlan(basis.Made) : null;
            // an uploaded report (round 3, 20-Nov-2026): charts that count its rows when it prints
            if (plan == null) return BoundChangeCharts(name, original, basis, charts, pointed);
            if (plan.IsDetailsPage || !HasChartColumns(plan))
            {
                return "NOT POSSIBLE: " + name + (plan.IsDetailsPage ? " is a details page (one record), so it has no counts to chart."
                                                                     : " has no count tables, no dates and no numbers, so there's nothing to chart.") +
                       " Nothing was changed. Tell the user in one short sentence.";
            }
            string bad;
            List<DataReportChart> asked = ParseCharts(charts, plan, out bad);
            if (asked == null)
            {
                return "ERROR: " + bad + " The count-table columns of " + name + " are: " + (plan.Breakdowns.Count == 0 ? "none" : CountTablesText(plan)) +
                       "; its date columns for a line: " + DateColumnsText(plan) + "; its number columns for a bell curve: " + NumberColumnsText(plan) +
                       ". Call ChangeCharts again with them.";
            }
            List<DataReportChart> now = ChartsNow(basis.Ops, basis.Made);
            if (SameCharts(now, asked))
            {
                return "NO CHANGE: " + name + " already has " + (asked.Count == 0 ? "no charts" : "these charts: " + string.Join("; ", asked.Select(c => ChartWords(c, plan)))) +
                       ". Nothing was made. Tell the user in one short sentence.";
            }
            var sw = Stopwatch.StartNew();
            try
            {
                JArray ops = WithChartsOp(basis.Ops, DataReportBuilder.ChartsOp(asked, plan, (string)ChartsOpIn(basis.Ops)?["main"]));
                XtraReport rep = ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders);
                ReportDesigner.Snap before = ReportDesigner.Snapshot(rep);
                JArray rows = ReportDesigner.OwnDataRows(rep);
                // a line needs dates over 2 months or more (a column of placeholders like 01-Jan-2099 has none)
                DataReportChart empty = asked.FirstOrDefault(c => c.Kind == "line" && Values(rows, c.Field, "line") < 2);
                if (empty != null)
                {
                    return "NOT POSSIBLE: the dates in " + DataReportBuilder.ChartLabel(plan, empty.Field) + " don't spread over 2 months or more, so a line of " +
                           "them would show nothing. Nothing was changed. Tell the user in one short sentence.";
                }
                // a bell curve needs numbers that spread (30-Nov-2026)
                DataReportChart flat = asked.FirstOrDefault(c => c.Kind == "bell" && DataReportBuilder.BellData(rows, c.Field) == null);
                if (flat != null)
                {
                    return "NOT POSSIBLE: " + DataReportBuilder.BellLabel(plan, flat.Field) + " has too few numbers, or all the same, so a bell curve of it " +
                           "would show nothing. Nothing was changed. Tell the user in one short sentence.";
                }
                Func<string, XtraReport> subs = SubsFor(name, original, false);
                Built built = Build(original.Bytes, ops, before, subs);
                string failed = built.Outcome.Warnings.FirstOrDefault(w => w.StartsWith(ReportDesigner.ChartsWarning, StringComparison.Ordinal));
                if (failed != null)
                {
                    PluginLogs.Write("[Report] \"" + name + "\" charts not drawn: " + failed);
                    return "ERROR: " + failed + ". No version was made. Tell the user it could not be done.";
                }
                Built was = Build(original.Bytes, basis.Ops, before, subs);
                bool edited = pointed && _pointEdited;
                var o = new Outcome
                {
                    Name = name,
                    Built = built,
                    BeforePng = was.Png,
                    BeforeLabel = "version " + basis.Version + (edited ? " + your changes" : ""),
                    CheckedLine = ReportDesigner.CheckedSentence(rep),
                    Note = edited ? "changed on the picture and by the agent" : asked.Count == 0 ? "charts taken off" : "charts drawn from its own rows"
                };
                string summary = asked.Count == 0 ? "charts taken off page 1" : "charts on page 1: " + string.Join("; ", asked.Select(c => ChartWords(c, plan)));
                string options;
                lock (_gate)
                {
                    o.Version = new ReportVersion
                    {
                        Report = name,
                        Version = NextVersion(name),
                        Original = basis.Original,
                        Ops = ops,
                        Summary = OneLine(summary, 200),
                        Main = basis.Main ?? MainOf(name),
                        Look = basis.Look,
                        // the charts travel in their operation: a look switch carries it over, so they are no wish for the AI to redo
                        Wishes = basis.Wishes.ToList(),
                        FromData = true,
                        Made = basis.Made
                    };
                    _ctx.Versions.Add(o.Version);
                    _builtNow[Key(name)] = built.Repx;
                    if (pointed) _pointKept = true;
                    Commit(o, false);
                    options = SetChartsOptions(plan, asked, rows);
                }
                PluginLogs.Write("[Report] \"" + name + "\" version " + o.Version.Version + " with " + (asked.Count == 0 ? "no charts" : summary) + ", " + sw.ElapsedMilliseconds + "ms");

                var reply = new StringBuilder();
                reply.Append("Version ").Append(o.Version.Version).Append(" of ").Append(name).Append(" is ready and shown to the user (picture, version switch, Side by side, Download). ");
                if (asked.Count == 0) reply.Append("The charts were taken off page 1; everything else is the same. ");
                else
                {
                    reply.Append("Page 1 now has ").Append(asked.Count == 1 ? "1 chart" : asked.Count + " charts").Append(", under the summary: ");
                    reply.Append(string.Join("; ", asked.Select(c =>
                    {
                        if (c.Kind == "bell")
                        {
                            BellNumbers b = DataReportBuilder.BellData(rows, c.Field);
                            return ChartWords(c, plan) + (b == null ? "" : " (" + b.Records.ToString("N0") + " values in " + b.Counts.Length + " ranges, average " +
                                                                           DataReportBuilder.BellAverage(b) + ")");
                        }
                        int all = Values(rows, c.Field, c.Kind);
                        if (c.Kind == "line")
                        {
                            string unit;
                            DataReportBuilder.LineData(rows, c.Field, out unit);
                            return ChartWords(c, plan) + " (" + all + " " + (unit ?? "month") + (all == 1 ? "" : "s") + ")";
                        }
                        int shown = c.Kind == "pie" ? DataReportBuilder.PieShown : DataReportBuilder.BarsShown;
                        return ChartWords(c, plan) + " (" + all + (all == 1 ? " value" : " values") +
                               (all > shown + 1 ? ": the biggest " + shown + ", the rest as Others" : "") + ")";
                    }))).Append(". ");
                    reply.Append("The program counted them from the report's own ").Append(rows == null ? "rows" : rows.Count.ToString("N0") + " records").Append(" - no AI. ");
                }
                if (edited) reply.Append("It keeps the changes the user made on the picture themselves (").Append(string.Join("; ", _pointSaid)).Append("). ");
                if (options != null) reply.Append("A question with a button (\"").Append(options).Append("\") is added under the reply automatically - do not ask it yourself and do not add your own buttons. ");
                reply.Append("Write 1-2 short plain sentences from this.");
                return reply.ToString();
            }
            catch (ReportRefusedException ex)
            {
                return "CANNOT OPEN " + name + ": " + ex.Message + ". Tell the user this in plain words.";
            }
            catch (IntegrityException ex)
            {
                PluginLogs.Write("[Report] \"" + name + "\" charts: integrity check failed: " + string.Join("; ", ex.Differences.Take(5)));
                return "ERROR: the charts could not be put on safely, so no version was made. Tell the user it could not be done.";
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] ChangeCharts FAILED after " + sw.ElapsedMilliseconds + "ms: " + ex.GetType().Name + ": " + ex.Message);
                PluginLogs.Write("[Report] stack: " + OneLine(ex.ToString(), 2000));
                return "ERROR: the charts could not be drawn (" + OneLine(ex.Message, 200) + "). Tell the user it failed and that they can try again.";
            }
        }

        // ------------------------------------------------------------------------------------------------ charts on an uploaded report
        // Round 3 of the charts (20-Nov-2026, the user's pick): an uploaded report gets charts too - at the top of page 1, each
        // counting one of its printed columns, as bars, bars across or a pie, in the rows the report has when it PRINTS
        // (ReportDesigner.BoundCharts; proved with the site's own print code: Staff Profile's charts counted its 636 rows). The
        // chat's picture has made-up rows, so its charts count those (a line under the picture says so). They travel as the
        // program's charts operation with bound: true, carried over to every later version - the AI never sees it. "Add
        // charts" with nothing named asks which column: buttons for the likeliest 4, the others named to type (23-Nov-2026).

        private const string ChartColumnQuestion = "Which column should the chart count?";
        // The chat shows at most 5 choices under a reply (ChatAgent.razor MaxOptions, the same rule the AI is given): 4 columns +
        // No, thanks; the reply names the other columns, which can be typed (site test 23-Nov-2026, the user's pick).
        private const int ChartColumnButtons = 4;
        private const int MaxChartColumnsNamed = 10;
        // Words of columns that usually have only a few groups - these get the buttons first, then the report's own order
        // (the user's pick, 23-Nov-2026: gender, race, marital status, citizenship, status, type). Print's own pick of count tables
        // when the AI doesn't answer puts them first too (25-Nov-2026, QueryReportDesign.GroupColumns).
        internal static readonly HashSet<string> FewGroupsWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GENDER", "SEX", "RACE", "MARITAL", "CITIZEN", "CITIZENSHIP", "STATUS", "STS", "TYPE"
        };
        private const string BoundLineRefusal = "A line over time can't go on an uploaded report: its dates often arrive as text when it prints, and then the report would not print at all.";
        // 30-Nov-2026: the curve comes from the average and spread of the report's rows, which an uploaded report only gets when it prints
        private const string BoundBellRefusal = "A bell curve can't go on an uploaded report: the curve is worked out from the report's own rows, and an uploaded report only gets its rows when it prints. A report made from data (the Adhoc Query lightbulb) can have one.";
        private const string BoundChartsPictureNote = "The charts in this picture count its made-up rows. When the report prints on the site, they count its real rows.";

        private static bool FewGroups(ReportDesigner.ChartColumn c)
        {
            return Regex.Split((c.Field ?? "") + " " + (c.Title ?? ""), "[^A-Za-z]+").Any(w => FewGroupsWords.Contains(w));
        }

        // the columns not charted yet that are worth counting (or any, when none is), few-groups columns first, then the report's order
        private static List<ReportDesigner.ChartColumn> ChartColumnsToOffer(List<ReportDesigner.ChartColumn> columns, List<DataReportChart> now)
        {
            Func<ReportDesigner.ChartColumn, bool> free = c => !now.Any(x => string.Equals(x.Field, c.Field, StringComparison.OrdinalIgnoreCase));
            List<ReportDesigner.ChartColumn> pool = columns.Where(c => c.Suggest && free(c)).ToList();
            if (pool.Count == 0) pool = columns.Where(free).ToList();
            return pool.Where(FewGroups).Concat(pool.Where(c => !FewGroups(c))).ToList();
        }

        private string BoundChangeCharts(string name, ReportFile original, ReportVersion basis, string charts, bool pointed)
        {
            // a report template from the Adhoc Query (2-Dec-2026): charts count the rows its script fetches when it prints - only
            // a template made from 2-Dec-2026 ~2 pm hands them to charts added later (AqFeedCharts)
            ReportDesigner.QueryTemplateFacts template = TemplateFactsOf(original);
            if (template != null && !template.FeedsCharts)
            {
                return "NOT POSSIBLE: " + name + " is a report template from the Adhoc Query made before charts could be added to templates, so a chart on it " +
                       "would print empty. Nothing was changed. Tell the user in one or two short sentences to download the template again (Adhoc Query, " +
                       "lightbulb, Download, Report template (.repx)) and upload the new file.";
            }
            List<ReportDesigner.ChartColumn> columns = ChartColumnsOf(original);
            if (columns.Count == 0)
            {
                return "NOT POSSIBLE: " + name + " prints no list of records with a column a chart could count (what it prints comes from its script, or it " +
                       "prints no records). Nothing was changed. Tell the user in one short sentence.";
            }
            JArray basisOps = basis?.Ops ?? new JArray();
            List<DataReportChart> now = ChartsNow(basisOps, null);
            // a template's own charts are the ones now until the first charts change (that change draws them again with the new ones)
            if (template != null && ChartsOpIn(basisOps) == null) now = template.Charts.Select(x => x.Key).ToList();
            string t = (charts ?? "").Trim().Trim('"');
            if (Regex.IsMatch(t, @"^(suggest(ed)?|ask)$", RegexOptions.IgnoreCase))
            {
                // "Add charts" with nothing named: the user picks the column - a button each for the first 4, the others typed
                List<ReportDesigner.ChartColumn> ranked = ChartColumnsToOffer(columns, now);
                if (ranked.Count == 0)
                {
                    return "NO CHANGE: every printed column of " + name + " already has a chart. Nothing was made. Tell the user in one short sentence.";
                }
                List<ReportDesigner.ChartColumn> offer = ranked.Take(ChartColumnButtons).ToList();
                List<ReportDesigner.ChartColumn> rest = columns.Where(c => ranked.Skip(ChartColumnButtons).Contains(c)).ToList();   // the report's order
                lock (_gate)
                {
                    SetChartColumnsOptions(offer);
                }
                PluginLogs.Write("[Report] \"" + name + "\" charts: asked which column (" + string.Join(", ", offer.Select(c => c.Field)) + "; typed: " +
                                 string.Join(", ", rest.Select(c => c.Field)) + ")");
                string others = string.Join(", ", rest.Take(MaxChartColumnsNamed).Select(c => c.Title)) + (rest.Count > MaxChartColumnsNamed ? " and others" : "");
                return "ASKED: a question with a button for each of these columns (" + string.Join(", ", offer.Select(c => c.Title)) + ") is added under the reply " +
                       "automatically. Nothing was made yet. Write one short sentence: charts go at the top of page 1 and count the report's rows when it prints - " +
                       "which column should one count?" +
                       (rest.Count > 0 ? " Then one short sentence: they can also type another column, such as " + others + " (name these)." : "") +
                       " Do not add your own buttons.";
            }
            string bad;
            List<DataReportChart> asked = ParseBoundCharts(t, columns, out bad);
            if (asked == null && bad == BoundBellRefusal)
            {
                return "NOT POSSIBLE: " + bad + " Nothing was changed. If the user asked for other chart changes too, call ChangeCharts again with those only. " +
                       "Tell the user in one or two short sentences that a bell curve can't go on an uploaded report, and why.";
            }
            if (asked == null && bad == BoundLineRefusal)
            {
                // a line: say why, and point to a column of groups - not "the date as bars" (each date its own bar; site test 23-Nov-2026)
                List<string> instead = ChartColumnsToOffer(columns, now).Take(ChartColumnButtons).Select(c => c.Title).ToList();
                return "ERROR: " + bad + " Nothing was changed. If the user asked for other chart changes too, call ChangeCharts again with those only. " +
                       "Tell the user in one short sentence that a line can't go on an uploaded report, and why" +
                       (instead.Count > 0 ? ", and offer a chart that counts a column of groups instead, such as " + string.Join(", ", instead) + " (bars, bars across or a pie)" : "") +
                       ". Never offer a chart of a date, a name or a number: each value would get its own bar.";
            }
            if (asked == null)
            {
                return "ERROR: " + bad + " The printed columns of " + name + " a chart can count: " + ChartColumnsText(columns) + ". Call ChangeCharts again with them.";
            }
            if (SameCharts(now, asked))
            {
                return "NO CHANGE: " + name + " already has " + (asked.Count == 0 ? "no charts" : "these charts: " + string.Join("; ", asked.Select(c => BoundChartWords(c, columns)))) +
                       ". Nothing was made. Tell the user in one short sentence.";
            }
            var sw = Stopwatch.StartNew();
            try
            {
                JObject chartsOp = BoundChartsOp(asked, columns, (string)ChartsOpIn(basisOps)?["main"]);
                // a template's own charts keep their titles ("Gender Breakdown"), the new ones get "By <column>"
                if (template != null) KeepTemplateChartTitles(chartsOp, template);
                JArray ops = WithChartsOp(basisOps, chartsOp);
                XtraReport rep = ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders);
                ReportDesigner.Snap before = ReportDesigner.Snapshot(rep);
                Func<string, XtraReport> subs = SubsFor(name, original, false);
                Built built = Build(original.Bytes, ops, before, subs);
                string failed = built.Outcome.Warnings.FirstOrDefault(w => w.StartsWith(ReportDesigner.ChartsWarning, StringComparison.Ordinal));
                if (failed != null)
                {
                    PluginLogs.Write("[Report] \"" + name + "\" charts not drawn: " + failed);
                    return "ERROR: " + failed + ". No version was made. Tell the user it could not be done.";
                }
                Built was = Build(original.Bytes, basisOps, before, subs);
                bool edited = pointed && _pointEdited;
                var o = new Outcome
                {
                    Name = name,
                    Built = built,
                    BeforePng = was.Png,
                    BeforeLabel = basis == null ? "your original" : "version " + basis.Version + (edited ? " + your changes" : ""),
                    CheckedLine = ReportDesigner.CheckedSentence(rep),
                    Note = edited ? "changed on the picture and by the agent" : asked.Count == 0 ? "charts taken off" : "charts count its rows when it prints"
                };
                string summary = asked.Count == 0 ? "charts taken off page 1" : "charts at the top of page 1: " + string.Join("; ", asked.Select(c => BoundChartWords(c, columns)));
                lock (_gate)
                {
                    o.Version = new ReportVersion
                    {
                        Report = name,
                        Version = NextVersion(name),
                        Original = basis?.Original ?? ShortHash(original.Bytes),
                        Ops = ops,
                        Summary = OneLine(summary, 200),
                        Main = basis?.Main ?? MainOf(name),
                        Look = basis?.Look,
                        // the charts travel in their operation (every later version carries it): no wish for the AI to redo
                        Wishes = basis?.Wishes.ToList() ?? new List<string>()
                    };
                    _ctx.Versions.Add(o.Version);
                    _builtNow[Key(name)] = built.Repx;
                    if (pointed) _pointKept = true;
                    Commit(o, false);
                    SetChartsOptions(null, asked, null);       // a charts question shown before goes
                }
                PluginLogs.Write("[Report] \"" + name + "\" version " + o.Version.Version + " with " + (asked.Count == 0 ? "no charts" : summary) + " (counted when it prints), " +
                                 sw.ElapsedMilliseconds + "ms");

                var reply = new StringBuilder();
                reply.Append("Version ").Append(o.Version.Version).Append(" of ").Append(name).Append(" is ready and shown to the user (picture, version switch, Side by side, Download). ");
                if (asked.Count == 0) reply.Append("The charts were taken off page 1; everything else is the same. ");
                else
                {
                    reply.Append("Page 1 now has ").Append(asked.Count == 1 ? "1 chart" : asked.Count + " charts").Append(" at the top, above the list: ")
                         .Append(string.Join("; ", asked.Select(c => BoundChartWords(c, columns)))).Append(". ");
                    reply.Append("When the report prints on the site, each chart counts the report's real rows - bars show the biggest 8 values, a pie the biggest 5, ")
                         .Append("the rest as \"All others\"; rows with no value are left out. The picture in the chat has made-up rows, so its charts count those ")
                         .Append("(a line under the picture says so). ");
                }
                if (edited) reply.Append("It keeps the changes the user made on the picture themselves (").Append(string.Join("; ", _pointSaid)).Append("). ");
                reply.Append("Write 1-2 short plain sentences from this, saying that the picture's charts show made-up numbers and the printed report counts the real rows.");
                return reply.ToString();
            }
            catch (ReportRefusedException ex)
            {
                return "CANNOT OPEN " + name + ": " + ex.Message + ". Tell the user this in plain words.";
            }
            catch (IntegrityException ex)
            {
                PluginLogs.Write("[Report] \"" + name + "\" charts: integrity check failed: " + string.Join("; ", ex.Differences.Take(5)));
                return "ERROR: the charts could not be put on safely, so no version was made. Tell the user it could not be done.";
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] ChangeCharts FAILED after " + sw.ElapsedMilliseconds + "ms: " + ex.GetType().Name + ": " + ex.Message);
                PluginLogs.Write("[Report] stack: " + OneLine(ex.ToString(), 2000));
                return "ERROR: the charts could not be drawn (" + OneLine(ex.Message, 200) + "). Tell the user it failed and that they can try again.";
            }
        }

        // An uploaded report template from the Adhoc Query (ReportDesigner.QueryTemplate: whether its script feeds charts added
        // later, its own charts), kept by the file's hash like its columns; null when the file isn't one (2-Dec-2026).
        private static readonly Dictionary<string, ReportDesigner.QueryTemplateFacts> _templateFacts = new Dictionary<string, ReportDesigner.QueryTemplateFacts>();

        private ReportDesigner.QueryTemplateFacts TemplateFactsOf(ReportFile original)
        {
            if (original?.Bytes == null) return null;
            string hash = ShortHash(original.Bytes);
            lock (_templateFacts)
            {
                ReportDesigner.QueryTemplateFacts known;
                if (_templateFacts.TryGetValue(hash, out known)) return known;
            }
            ReportDesigner.QueryTemplateFacts found = ReportDesigner.QueryTemplate(original.Bytes, _ctx.TrustedFolders);
            lock (_templateFacts)
            {
                if (_templateFacts.Count >= 64) _templateFacts.Clear();
                _templateFacts[hash] = found;
            }
            return found;
        }

        // A template's own charts keep their titles in a charts change ("Gender Breakdown"); charts it didn't have keep "By <column>".
        private static void KeepTemplateChartTitles(JObject chartsOp, ReportDesigner.QueryTemplateFacts template)
        {
            foreach (JObject c in (chartsOp?["charts"] as JArray ?? new JArray()).OfType<JObject>())
            {
                KeyValuePair<DataReportChart, string> own = template.Charts.FirstOrDefault(x => string.Equals(x.Key.Field, (string)c["field"], StringComparison.OrdinalIgnoreCase));
                if (own.Key != null && !string.IsNullOrWhiteSpace(own.Value)) c["label"] = own.Value;
            }
        }

        // The columns of an uploaded report a chart can count (ReportDesigner.ChartColumns), kept by the file's hash: the agent's
        // instructions list them every turn.
        private static readonly Dictionary<string, List<ReportDesigner.ChartColumn>> _chartColumns = new Dictionary<string, List<ReportDesigner.ChartColumn>>();

        private List<ReportDesigner.ChartColumn> ChartColumnsOf(ReportFile original)
        {
            if (original?.Bytes == null) return new List<ReportDesigner.ChartColumn>();
            string hash = ShortHash(original.Bytes);
            lock (_chartColumns)
            {
                List<ReportDesigner.ChartColumn> known;
                if (_chartColumns.TryGetValue(hash, out known)) return known;
            }
            List<ReportDesigner.ChartColumn> found = ReportDesigner.ChartColumns(original.Bytes, _ctx.TrustedFolders);
            NameInFull(found, _ctx.ConnectionString);
            lock (_chartColumns)
            {
                if (_chartColumns.Count >= 64) _chartColumns.Clear();
                _chartColumns[hash] = found;
            }
            return found;
        }

        // 26-Nov-2026 (the user: the aging report's button "Curr." - "write it out in full, but don't hardcode it"): a column name
        // the report shortens ("Curr.", "Ex. Rate") or doesn't print at all (the field's own words, "Ccy Code") is written out in
        // full on the chat's buttons, in its words and in the chart's title, from MecWise's own field dictionary (DDM_FIELD: each
        // table field's description, as set up in the designer; the most used one that fits) - only when that full name spells
        // the short one word by word (each short word's letters in order, starting the same: Curr -> Currency). The report's
        // own titles stay as they are; the printed name still matches when the agent names the column (PrintedTitle).
        internal static void NameInFull(List<ReportDesigner.ChartColumn> columns, string connectionString)
        {
            List<ReportDesigner.ChartColumn> shortened = (columns ?? new List<ReportDesigner.ChartColumn>())
                .Where(c => c.Untitled || Regex.IsMatch(c.Title ?? "", @"\p{L}\.(\s|$)")).ToList();
            if (shortened.Count == 0) return;
            Dictionary<string, List<string>> names = FieldNames(connectionString);
            foreach (ReportDesigner.ChartColumn c in shortened)
            {
                List<string> said;
                if (!names.TryGetValue(c.Field ?? "", out said)) continue;
                string full = said.Select(DescriptionName).FirstOrDefault(n => n.Length > 0 && n.Length <= 40 && Regex.IsMatch(n, @"\p{L}") &&
                                                                         !SameLetters(n, c.Field) && !SameLetters(n, c.Title) && Spells(c.Title, n, c.Field));
                if (full != null) c.Title = full;
            }
        }

        // MecWise's field dictionary: field name -> its descriptions, most used first. Read once an hour; unreadable = none.
        private static Dictionary<string, List<string>> _fieldNames;
        private static DateTime _fieldNamesRead;
        private static readonly object _fieldNamesGate = new object();

        private static Dictionary<string, List<string>> FieldNames(string connectionString)
        {
            lock (_fieldNamesGate)
            {
                if (_fieldNames != null && DateTime.Now - _fieldNamesRead < TimeSpan.FromHours(1)) return _fieldNames;
            }
            var names = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                try
                {
                    var rows = new List<Tuple<string, string, int>>();
                    using (var cn = new System.Data.SqlClient.SqlConnection(connectionString))
                    using (var cmd = new System.Data.SqlClient.SqlCommand(
                        "SELECT FIELD_NAME, LTRIM(RTRIM(FIELD_DESC)) AS D, COUNT(*) AS N FROM DDM_FIELD " +
                        "WHERE FIELD_DESC IS NOT NULL AND LTRIM(RTRIM(FIELD_DESC)) <> '' GROUP BY FIELD_NAME, LTRIM(RTRIM(FIELD_DESC))", cn))
                    {
                        cmd.CommandTimeout = 30;
                        cn.Open();
                        using (var rd = cmd.ExecuteReader())
                            while (rd.Read())
                                rows.Add(Tuple.Create(Convert.ToString(rd[0]).Trim(), Convert.ToString(rd[1]), Convert.ToInt32(rd[2])));
                    }
                    foreach (IGrouping<string, Tuple<string, string, int>> g in rows.GroupBy(x => x.Item1, StringComparer.OrdinalIgnoreCase))
                        names[g.Key] = g.OrderByDescending(x => x.Item3).Select(x => x.Item2).ToList();
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] the field dictionary could not be read: " + ex.Message);
                }
            }
            lock (_fieldNamesGate)
            {
                _fieldNames = names;
                _fieldNamesRead = DateTime.Now;
            }
            return names;
        }

        // a description as a name: no trailing ":" or ".", single spaces ("Currency Used : " -> "Currency Used")
        private static string DescriptionName(string s)
        {
            return Regex.Replace(s ?? "", @"\s+", " ").Trim().TrimEnd(':', '.', ' ').Trim();
        }

        private static bool SameLetters(string a, string b)
        {
            return string.Equals(Regex.Replace(a ?? "", @"[^A-Za-z0-9]", ""), Regex.Replace(b ?? "", @"[^A-Za-z0-9]", ""), StringComparison.OrdinalIgnoreCase);
        }

        // Whether a full name writes a short one out, word by word: the first short word starts the full name, each short word's
        // letters come in order in a later full word starting with the same letter ("Curr" - "Currency", "Ccy" - "Currency"), at
        // least one of them really shortened ("End Date" is written out already - not "End date of NPL"), and the full name adds no
        // words but the field's own ("Currency Code" for CCY_CODE; not "Receipt No & Date" for RECEIPT_NO) and small ones (of, and)
        private static bool Spells(string shortName, string fullName, string field)
        {
            List<string> s = Regex.Split((shortName ?? "").ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0).ToList();
            List<string> f = Regex.Split((fullName ?? "").ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0).ToList();
            var own = new HashSet<string>(Regex.Split((field ?? "").ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0)) { "of", "and", "the", "in", "for", "to", "by" };
            if (s.Count == 0 || f.Count < s.Count) return false;
            int at = 0;
            bool shortened = false;
            for (int i = 0; i < s.Count; i++)
            {
                while (at < f.Count && !(f[at][0] == s[i][0] && InOrder(s[i], f[at])))
                {
                    if (i == 0 || !own.Contains(f[at])) return false;
                    at++;
                }
                if (at >= f.Count) return false;
                if (s[i].Length < f[at].Length) shortened = true;
                at++;
            }
            for (; at < f.Count; at++)
                if (!own.Contains(f[at])) return false;
            return shortened;
        }

        private static bool InOrder(string letters, string word)
        {
            int k = 0;
            foreach (char ch in word) if (k < letters.Length && ch == letters[k]) k++;
            return k == letters.Length;
        }

        // The charts operation of an uploaded report: each chart with its title's start ("By Gender"), and the main colour the
        // charts in the main colour take (after "use green"), else none (the house style's).
        private static JObject BoundChartsOp(IEnumerable<DataReportChart> charts, List<ReportDesigner.ChartColumn> columns, string main)
        {
            var list = new JArray();
            foreach (DataReportChart c in charts ?? Enumerable.Empty<DataReportChart>())
            {
                ReportDesigner.ChartColumn col = columns?.FirstOrDefault(x => string.Equals(x.Field, c.Field, StringComparison.OrdinalIgnoreCase));
                list.Add(new JObject { ["field"] = c.Field, ["kind"] = c.Kind, ["colour"] = c.Colour ?? "", ["label"] = "By " + (col?.Title ?? c.Field) });
            }
            var op = new JObject { ["op"] = DataReportBuilder.ChartsOpName, ["bound"] = true, ["charts"] = list };
            string m = (main ?? "").Trim();
            if (Regex.IsMatch(m, "^#[0-9A-Fa-f]{6}$")) op["main"] = m.ToUpperInvariant();
            return op;
        }

        // A charts operation with these charts instead, each keeping the title it had ("By Gender") - the picture editor's quick changes.
        private static JObject BoundChartsOp(JObject was, List<DataReportChart> charts)
        {
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JObject c in (was?["charts"] as JArray ?? new JArray()).OfType<JObject>())
            {
                string f = (string)c["field"];
                if (!string.IsNullOrEmpty(f) && !labels.ContainsKey(f)) labels[f] = (string)c["label"] ?? "";
            }
            var list = new JArray();
            foreach (DataReportChart c in charts)
            {
                string label;
                list.Add(new JObject { ["field"] = c.Field, ["kind"] = c.Kind, ["colour"] = c.Colour ?? "", ["label"] = labels.TryGetValue(c.Field, out label) ? label : "By " + c.Field });
            }
            var op = new JObject { ["op"] = DataReportBuilder.ChartsOpName, ["bound"] = true, ["charts"] = list };
            if (was?["main"] != null) op["main"] = was["main"].DeepClone();
            return op;
        }

        // "By Gender as bars in blue"
        private static string BoundChartWords(DataReportChart c, List<ReportDesigner.ChartColumn> columns)
        {
            ReportDesigner.ChartColumn col = columns?.FirstOrDefault(x => string.Equals(x.Field, c.Field, StringComparison.OrdinalIgnoreCase));
            string kind = c.Kind == "pie" ? " as a pie" : c.Kind == "across" ? " as bars across" : " as bars";
            return "By " + (col?.Title ?? c.Field) + kind + " in " + ChartColourWords(c.Colour);
        }

        // A chart's title as the operation has it ("By Gender"), else the column.
        private static string BoundChartLabel(JObject op, string field)
        {
            JObject c = (op?["charts"] as JArray ?? new JArray()).OfType<JObject>().FirstOrDefault(x => string.Equals((string)x["field"], field, StringComparison.OrdinalIgnoreCase));
            string label = ((string)c?["label"] ?? "").Trim();
            return label.Length > 0 ? label : "By " + field;
        }

        // "EMPE_SEX (Gender), RACE_DESC (Race)"
        private static string ChartColumnsText(List<ReportDesigner.ChartColumn> columns)
        {
            return string.Join(", ", columns.Select(c => c.Field + " (" + c.Title + ")"));
        }

        // ChangeCharts' list for an uploaded report ("EMPE_SEX:bars:blue, RACE_DESC:pie:many", a JSON list, or empty = none): its
        // printed columns only (by field or column title), bars, across or pie, one each. Null when something in it is wrong.
        private static List<DataReportChart> ParseBoundCharts(string text, List<ReportDesigner.ChartColumn> columns, out string bad)
        {
            bad = null;
            string t = (text ?? "").Trim().Trim('"');
            var list = new List<DataReportChart>();
            if (t.Length == 0 || t == "[]" || Regex.IsMatch(t, @"^(none|no charts|off)$", RegexOptions.IgnoreCase)) return list;
            var pieces = new List<string[]>();
            if (t.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    foreach (JObject j in JArray.Parse(t).OfType<JObject>())
                        pieces.Add(new[] { (string)j["column"] ?? (string)j["field"] ?? "", (string)j["kind"] ?? "bars", (string)j["colour"] ?? (string)j["color"] ?? "" });
                }
                catch (JsonException)
                {
                    bad = "The charts list could not be read.";
                    return null;
                }
            }
            else
            {
                foreach (string piece in t.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] f = piece.Split(':');
                    pieces.Add(new[] { f[0], f.Length > 1 ? f[1] : "bars", f.Length > 2 ? f[2] : "" });
                }
            }
            Func<string, string, bool> same = (a, b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
            foreach (string[] f in pieces)
            {
                string col = f[0].Trim().Trim('"', '\''), kind = f[1].Trim().Trim('"', '\'').ToLowerInvariant(), colour = f[2].Trim().Trim('"', '\'').ToLowerInvariant();
                if (col.Length == 0) continue;
                if (kind == "" || kind == "bar" || kind == "column" || kind == "columns" || kind == "vertical") kind = "bars";
                if (kind == "pies" || kind == "piechart" || kind == "pie chart") kind = "pie";
                if (kind == "bars across" || kind == "bar across" || kind == "horizontal" || kind == "horizontal bars" || kind == "across bars") kind = "across";
                if (kind == "line" || kind == "lines" || kind == "line chart" || kind == "over time" || kind == "trend")
                {
                    bad = BoundLineRefusal;
                    return null;
                }
                if (IsBellWord(kind))
                {
                    bad = BoundBellRefusal;
                    return null;
                }
                if (!DataReportBuilder.IsBoundChartKind(kind))
                {
                    bad = "\"" + f[1].Trim() + "\" is not a kind of chart (bars, across or pie).";
                    return null;
                }
                ReportDesigner.ChartColumn c = columns.FirstOrDefault(x => same(x.Field, col)) ??
                                               columns.FirstOrDefault(x => same(x.Title, col) || same("By " + x.Title, col)) ??
                                               columns.FirstOrDefault(x => x.PrintedTitle != null && (same(x.PrintedTitle, col) || same("By " + x.PrintedTitle, col)));
                if (c == null)
                {
                    bad = "\"" + col + "\" is not one of the report's printed columns.";
                    return null;
                }
                if (Regex.IsMatch(colour, @"^(main|default|agent|none|the report's main colour)$")) colour = "";
                if (colour == "purple") colour = "violet";
                if (colour == "many" && kind != "pie")
                {
                    bad = "Many colours is for a pie only.";
                    return null;
                }
                if (colour != "" && !DataReportBuilder.ChartColourChoices(kind).OfType<JObject>().Any(x => (string)x["key"] == colour))
                {
                    bad = "\"" + colour + "\" is not one of the chart colours (blue, orange, green, violet, many for a pie, or empty for the main colour).";
                    return null;
                }
                if (list.Any(x => same(x.Field, c.Field))) continue;
                list.Add(new DataReportChart { Field = c.Field, Kind = kind, Colour = colour });
            }
            return list;
        }

        // The question with a button per column under this turn's reply ("Which column should the chart count?"), the newest
        // charts question only. Under _gate.
        private void SetChartColumnsOptions(List<ReportDesigner.ChartColumn> offer)
        {
            SetChartsOptions(null, new List<DataReportChart>(), null);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var choices = new List<string>();
            foreach (ReportDesigner.ChartColumn c in offer)
            {
                string label = Regex.Replace(c.Title ?? "", @"[|<>]|::|--", " ").Trim();
                if (label.Length == 0 || !seen.Add(label)) label = c.Field;
                choices.Add(label);
            }
            choices.Add(NoThanksChoice);
            _markers.Append("<!--" + AzureOpenAIService.OptionsMarker + ":" + ChartColumnQuestion + "::" + string.Join("|", choices) + "-->");
        }

        private static JObject ChartsOpIn(JArray ops)
        {
            return (ops ?? new JArray()).OfType<JObject>().LastOrDefault(o => (string)o["op"] == DataReportBuilder.ChartsOpName);
        }

        // A change list with this charts operation instead of any other (null: with none), just before the program's column-gap
        // mark - so that two lists with the same operations read the same.
        private static JArray WithChartsOp(JArray ops, JObject chartsOp)
        {
            var list = new JArray((ops ?? new JArray()).Where(o => !(o is JObject) || (string)o["op"] != DataReportBuilder.ChartsOpName).Select(o => o.DeepClone()));
            if (chartsOp == null) return list;
            int at = list.Count;
            // before the program's marks at the end (the column gaps; the slots, 30-Nov-2026)
            while (at > 0 && ((string)(list[at - 1] as JObject)?["op"] == ReportDesigner.ColumnGapsOp ||
                              (string)(list[at - 1] as JObject)?["op"] == ReportDesigner.SlotsOpName ||
                              (string)(list[at - 1] as JObject)?["op"] == ReportDesigner.ColumnsOpName)) at--;
            list.Insert(at, chartsOp.DeepClone());
            return list;
        }

        // The change list as the AI is shown it: without the program's own operations (the column-gap mark, the charts, the
        // slots the user dragged the boxes and charts into and the list's columns as the user left them - 30-Nov-2026).
        private static JArray ForAI(JArray ops)
        {
            return new JArray(ReportDesigner.WithoutTableStyle(ReportDesigner.WithoutColumns(ReportDesigner.WithoutSlots(ReportDesigner.WithoutColumnGaps(ops))))
                                  .Where(o => !(o is JObject) || (string)o["op"] != DataReportBuilder.ChartsOpName));
        }

        private static DataReportPlan MadePlan(JObject made)
        {
            var p = made?["plan"] as JObject;
            return p == null ? null : DataReportPlan.Restore(p);
        }

        // The charts a version shows: its charts operation's; without one, those its drawing was made with (the lightbulb's).
        private static List<DataReportChart> ChartsNow(JArray ops, JObject made)
        {
            JObject op = ChartsOpIn(ops);
            if (op != null) return DataReportBuilder.ChartsIn(op);
            return (MadePlan(made)?.Charts ?? new List<DataReportChart>()).Select(c => new DataReportChart { Field = c.Field, Kind = c.Kind, Colour = c.Colour ?? "" }).ToList();
        }

        private static bool SameCharts(List<DataReportChart> a, List<DataReportChart> b)
        {
            return a.Count == b.Count && a.Zip(b, (x, y) => string.Equals(x.Field, y.Field, StringComparison.OrdinalIgnoreCase) && x.Kind == y.Kind &&
                                                            (x.Colour ?? "") == (y.Colour ?? "")).All(same => same);
        }

        // The charts operation a new version of this one carries: the same, with the new main colour when the AI changed the
        // whole report's colour. A version without one gets one only for a new main colour: with the charts its drawing has
        // (maybe none - the colour is kept for charts added later).
        private static JObject ChartsOpFor(ReportVersion basis, string newMain)
        {
            if (basis == null) return null;
            JObject op = ChartsOpIn(basis.Ops);
            // an uploaded report's charts (round 3, 20-Nov-2026) carry over the same way; with none yet, a new main colour is kept
            // for charts added later
            if (!basis.FromData)
            {
                if (op == null || !ReportDesigner.IsBound(op)) return newMain == null ? null : BoundChartsOp(new List<DataReportChart>(), null, newMain);
                op = (JObject)op.DeepClone();
                if (newMain != null) op["main"] = newMain;
                return op;
            }
            if (op != null)
            {
                op = (JObject)op.DeepClone();
                if (newMain != null) op["main"] = newMain;
                return op;
            }
            DataReportPlan plan = MadePlan(basis.Made);
            if (newMain == null || plan == null) return null;
            return DataReportBuilder.ChartsOp(plan.Charts, plan, newMain);
        }

        // The AI's new main colour of the whole report (#RRGGBB), or null.
        private static string MainColourOf(JObject answer)
        {
            string s = ((string)answer?["mainColour"] ?? "").Trim();
            return Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$") ? s.ToUpperInvariant() : null;
        }

        private static string ChartColourWords(string colour)
        {
            return string.IsNullOrEmpty(colour) ? "the report's main colour" : colour == "many" ? "many colours" : colour;
        }

        // "Race Breakdown as bars in blue"
        private static string ChartWords(DataReportChart c, DataReportPlan plan)
        {
            string kind = c.Kind == "pie" ? " as a pie" : c.Kind == "across" ? " as bars across" : c.Kind == "line" ? " as a line over time" :
                          c.Kind == "bell" ? " as a bell curve" : " as bars";
            return DataReportBuilder.ChartLabel(plan, c) + kind + " in " + ChartColourWords(c.Colour);
        }

        // "DATE_FROM (Date From)", or why there is none
        private static string DateColumnsText(DataReportPlan plan)
        {
            List<DataReportColumn> dates = plan.Columns.Where(c => c.Kind == "date").ToList();
            return dates.Count == 0 ? "none (a line needs a date in the report, e.g. Date Joined)" : string.Join(", ", dates.Select(c => c.Field + " (" + c.Caption + ")"));
        }

        // A report made from data's number columns (a bell curve's, 30-Nov-2026): "BASIC_SAL (Basic Salary)", or why there is none.
        private static string NumberColumnsText(DataReportPlan plan)
        {
            List<DataReportColumn> numbers = plan.Columns.Where(IsNumberColumn).ToList();
            return numbers.Count == 0 ? "none (a bell curve needs a number in the report, e.g. Basic Salary)" : string.Join(", ", numbers.Select(c => c.Field + " (" + c.Caption + ")"));
        }

        private static bool IsNumberColumn(DataReportColumn c)
        {
            return c.Kind == "number" || c.Kind == "amount";
        }

        // what a bell curve may be called in a charts list: "bell curve", "histogram", "normal distribution", "spread"...
        private static bool IsBellWord(string kind)
        {
            return Regex.IsMatch(kind ?? "", @"^(bells?|bell[ -]?curves?|bell chart|histograms?|normal( curve| distribution)?|distribution|spread)$");
        }

        // Whether a report made from data has a column a chart can be drawn of: a count table's, a date or a number.
        private static bool HasChartColumns(DataReportPlan plan)
        {
            return plan.Breakdowns.Count > 0 || plan.Columns.Any(c => c.Kind == "date" || IsNumberColumn(c));
        }

        // "EMPE_RACE (Race Breakdown), EMPE_SEX (Gender Breakdown)"
        private static string CountTablesText(DataReportPlan plan)
        {
            return string.Join(", ", plan.Breakdowns.Select(b => b.Field + " (" + DataReportBuilder.ChartLabel(plan, b.Field) + ")"));
        }

        // How many different values a column has in the rows (0 without rows).
        private static int Values(JArray rows, string field, string kind = "bars")
        {
            if (rows == null) return 0;
            int all;
            DataReportBuilder.ChartData(rows, field, kind == "line" ? "line" : "bars", out all);
            return all;
        }

        // ChangeCharts' list ("EMPE_RACE:bars:blue, EMPE_SEX:pie:many", a JSON list, "suggested", or empty = none) as the
        // report's charts: count-table columns only (by field, column title or table caption), one each, in the tables' order.
        // Null when something in it is wrong (bad says what).
        private static List<DataReportChart> ParseCharts(string text, DataReportPlan plan, out string bad)
        {
            bad = null;
            string t = (text ?? "").Trim().Trim('"');
            var asked = new JArray();
            if (t.Length == 0 || t == "[]" || Regex.IsMatch(t, @"^(none|no charts|off)$", RegexOptions.IgnoreCase)) return new List<DataReportChart>();
            if (Regex.IsMatch(t, @"^suggest(ed)?$", RegexOptions.IgnoreCase) && plan.Breakdowns.Count > 0)
            {
                foreach (DataReportBreakdown b in plan.Breakdowns) asked.Add(new JObject { ["field"] = b.Field, ["kind"] = "bars", ["colour"] = "" });
                return plan.WithCharts(asked).Charts;
            }
            var pieces = new List<string[]>();
            if (t.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    foreach (JObject j in JArray.Parse(t).OfType<JObject>())
                        pieces.Add(new[] { (string)j["column"] ?? (string)j["field"] ?? "", (string)j["kind"] ?? "bars", (string)j["colour"] ?? (string)j["color"] ?? "" });
                }
                catch (JsonException)
                {
                    bad = "The charts list could not be read.";
                    return null;
                }
            }
            else
            {
                foreach (string piece in t.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] f = piece.Split(':');
                    pieces.Add(new[] { f[0], f.Length > 1 ? f[1] : "bars", f.Length > 2 ? f[2] : "" });
                }
            }
            Func<string, string, bool> same = (a, b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
            foreach (string[] f in pieces)
            {
                string col = f[0].Trim().Trim('"', '\''), kind = f[1].Trim().Trim('"', '\'').ToLowerInvariant(), colour = f[2].Trim().Trim('"', '\'').ToLowerInvariant();
                if (col.Length == 0) continue;
                if (kind == "" || kind == "bar" || kind == "column" || kind == "columns" || kind == "vertical") kind = "bars";
                if (kind == "pies" || kind == "piechart" || kind == "pie chart") kind = "pie";
                if (kind == "bars across" || kind == "bar across" || kind == "horizontal" || kind == "horizontal bars" || kind == "across bars") kind = "across";
                if (kind == "lines" || kind == "line chart" || kind == "over time" || kind == "trend") kind = "line";
                if (IsBellWord(kind)) kind = "bell";
                if (!DataReportBuilder.IsChartKind(kind))
                {
                    bad = "\"" + f[1].Trim() + "\" is not a kind of chart (bars, across, pie, line or bell).";
                    return null;
                }
                if (kind == "bell")
                {
                    // a bell curve: on a number column (30-Nov-2026)
                    DataReportColumn nc = plan.Columns.FirstOrDefault(x => IsNumberColumn(x) && (same(x.Field, col) || same(x.Caption, col)));
                    if (nc == null)
                    {
                        bad = plan.Columns.Any(IsNumberColumn) ? "\"" + col + "\" is not one of the report's number columns: a bell curve needs one."
                                                               : "This report has no number column, so it can't have a bell curve (it needs a number in the report, e.g. Basic Salary).";
                        return null;
                    }
                    if (Regex.IsMatch(colour, @"^(main|default|agent|none|many|the report's main colour)$")) colour = "";
                    if (colour == "purple") colour = "violet";
                    if (colour != "" && !DataReportBuilder.ChartColourChoices("bell").OfType<JObject>().Any(x => (string)x["key"] == colour))
                    {
                        bad = "\"" + colour + "\" is not one of the chart colours (blue, orange, green, violet, or empty for the main colour).";
                        return null;
                    }
                    asked.Add(new JObject { ["field"] = nc.Field, ["kind"] = "bell", ["colour"] = colour });
                    continue;
                }
                if (kind == "line")
                {
                    // a line: on a date column (21-Nov-2026)
                    DataReportColumn dc = plan.Columns.FirstOrDefault(x => x.Kind == "date" && (same(x.Field, col) || same(x.Caption, col)));
                    if (dc == null)
                    {
                        bad = plan.Columns.Any(x => x.Kind == "date") ? "\"" + col + "\" is not one of the report's date columns: a line needs one."
                                                                       : "This report has no date column, so it can't have a line (it needs a date in the report, e.g. Date Joined).";
                        return null;
                    }
                    if (colour == "many") colour = "";
                    asked.Add(new JObject { ["field"] = dc.Field, ["kind"] = "line", ["colour"] = colour });
                    continue;
                }
                DataReportBreakdown b = plan.Breakdowns.FirstOrDefault(x => same(x.Field, col))
                                        ?? plan.Breakdowns.FirstOrDefault(x => same(DataReportBuilder.ChartColumnCaption(plan, x.Field), col) || same(DataReportBuilder.ChartLabel(plan, x.Field), col));
                if (b == null)
                {
                    bad = "\"" + col + "\" is not one of the report's count-table columns.";
                    return null;
                }
                if (Regex.IsMatch(colour, @"^(main|default|agent|none|the report's main colour)$")) colour = "";
                if (colour == "purple") colour = "violet";
                if (colour == "many" && kind != "pie")
                {
                    bad = "Many colours is for a pie only.";
                    return null;
                }
                if (colour != "" && !DataReportBuilder.ChartColourChoices(kind).OfType<JObject>().Any(x => (string)x["key"] == colour))
                {
                    bad = "\"" + colour + "\" is not one of the chart colours (blue, orange, green, violet, many for a pie, or empty for the main colour).";
                    return null;
                }
                asked.Add(new JObject { ["field"] = b.Field, ["kind"] = kind, ["colour"] = colour });
            }
            return plan.WithCharts(asked).Charts;
        }

        private const string AddChartsQuestion = "Add charts to page 1?";
        private const string AddChartsChoice = "Add charts";
        private const string PieQuestion = "Try a pie chart?";
        private const string BarsQuestion = "Back to bars?";

        // The question with a button under a reply that shows a report made from data, about its charts (the user's "Add charts
        // first, then Show gender as a pie"): "Add charts" when it has count tables and no charts; with charts, the other kind
        // for one of them - a pie for one with 6 values or fewer, else bars again for a pie. Null = none.
        private static string ChartsOptionsMarker(DataReportPlan plan, List<DataReportChart> charts, JArray rows, out string said)
        {
            said = null;
            if (plan == null || plan.IsDetailsPage || plan.Breakdowns.Count == 0) return null;
            charts = charts.Where(c => c.Kind != "line" && c.Kind != "bell").ToList();
            string question, choice;
            if (charts.Count == 0)
            {
                question = AddChartsQuestion;
                choice = AddChartsChoice;
            }
            else
            {
                DataReportChart pie = charts.FirstOrDefault(c => (c.Kind == "bars" || c.Kind == "across") && Values(rows, c.Field) > 0 && Values(rows, c.Field) <= DataReportBuilder.PieShown + 1);
                DataReportChart bars = charts.FirstOrDefault(c => c.Kind == "pie");
                if (pie == null && bars == null) return null;
                question = pie != null ? PieQuestion : BarsQuestion;
                string caption = Regex.Replace(DataReportBuilder.ChartColumnCaption(plan, (pie ?? bars).Field), @"[|<>]|::|--", " ").Trim();
                choice = "Show " + caption + (pie != null ? " as a pie" : " as bars");
            }
            said = question + " " + choice + " | " + NoThanksChoice;
            return "<!--" + AzureOpenAIService.OptionsMarker + ":" + question + "::" + choice + "|" + NoThanksChoice + "-->";
        }

        // The charts question under this turn's reply: the newest one only (a report made and then given charts in one
        // message asks about the charts it has). Under _gate. Returns what it says, or null.
        private string SetChartsOptions(DataReportPlan plan, List<DataReportChart> charts, JArray rows)
        {
            string said;
            string marker = ChartsOptionsMarker(plan, charts, rows, out said);
            string tag = Regex.Escape("<!--" + AzureOpenAIService.OptionsMarker + ":");
            string kept = Regex.Replace(_markers.ToString(), tag + "(?:" + Regex.Escape(AddChartsQuestion) + "|" + Regex.Escape(PieQuestion) + "|" + Regex.Escape(BarsQuestion) + "|" +
                                                             Regex.Escape(ChartColumnQuestion) + ")::.*?-->", "");
            _markers.Clear().Append(kept);
            if (marker != null) _markers.Append(marker);
            return said;
        }

        // The quick changes to charts on the picture ({kind: "chart", key: "chart:<column>", chartKind, chartColour, off}) into
        // the charts operation of the change list; said gets a line for each ("Chart “Race Breakdown” - a pie, in blue").
        private static JArray WithChartEdits(ReportVersion basis, JArray ops, JArray edits, List<string> said)
        {
            List<JObject> asked = (edits ?? new JArray()).OfType<JObject>().Where(e => (string)e["kind"] == "chart").ToList();
            DataReportPlan plan = basis != null && basis.FromData ? MadePlan(basis.Made) : null;
            // an uploaded report's charts (round 3, 20-Nov-2026): what they are and their titles come from their operation
            JObject bound = plan == null && ReportDesigner.IsBound(ChartsOpIn(ops)) ? ChartsOpIn(ops) : null;
            if (asked.Count == 0 || (plan == null && bound == null)) return ops;
            List<DataReportChart> now = ChartsNow(ops, plan == null ? null : basis.Made);
            List<DataReportChart> after = now.Select(c => new DataReportChart { Field = c.Field, Kind = c.Kind, Colour = c.Colour ?? "" }).ToList();
            foreach (JObject e in asked)
            {
                string field = (string)e["field"];
                if (string.IsNullOrEmpty(field)) field = Regex.Replace((string)e["key"] ?? "", "^chart:", "");
                DataReportChart c = after.FirstOrDefault(x => string.Equals(x.Field, field, StringComparison.OrdinalIgnoreCase));
                if (c == null) continue;
                string label = ChartSaidPrefix + (plan != null ? DataReportBuilder.ChartLabel(plan, c) : BoundChartLabel(bound, c.Field)) + "”";
                if (e["off"]?.Type == JTokenType.Boolean && (bool)e["off"])
                {
                    after.Remove(c);
                    said.Add(label + " - taken off");
                    continue;
                }
                var words = new List<string>();
                string kind = ((string)e["chartKind"] ?? "").Trim().ToLowerInvariant();
                if ((kind == "bars" || kind == "across" || kind == "pie") && kind != c.Kind && c.Kind != "line" && c.Kind != "bell")
                {
                    c.Kind = kind;
                    if (kind != "pie" && c.Colour == "many") c.Colour = "";
                    words.Add(kind == "pie" ? "a pie" : kind == "across" ? "bars across" : "bars");
                }
                if (e["chartColour"] != null && e["chartColour"].Type == JTokenType.String)
                {
                    DataReportChart ok = DataReportBuilder.ChartOf(c.Field, c.Kind, (string)e["chartColour"]);
                    if (ok != null && ok.Colour != (c.Colour ?? ""))
                    {
                        c.Colour = ok.Colour;
                        words.Add("in " + ChartColourWords(c.Colour));
                    }
                }
                if (words.Count > 0) said.Add(label + " - " + string.Join(", ", words));
            }
            if (SameCharts(now, after)) return ops;
            return WithChartsOp(ops, plan != null ? DataReportBuilder.ChartsOp(after, plan, (string)ChartsOpIn(ops)?["main"]) : BoundChartsOp(bound, after));
        }

        // How a line about a chart changed on the picture starts: those lines are no wish for the AI (see EditsOutcome).
        private const string ChartSaidPrefix = "Chart “";

        private static List<string> NotCharts(IEnumerable<string> said)
        {
            // nor the boxes and charts dragged into slots (30-Nov-2026): their operation carries them
            return (said ?? Enumerable.Empty<string>()).Where(s => !s.StartsWith(ChartSaidPrefix, StringComparison.Ordinal) &&
                                                                   !s.StartsWith(ReportDesigner.SlotsSaidPrefix, StringComparison.Ordinal)).ToList();
        }

        // The column of the chart the user pointed at on the picture (its place among the charts drawn with their quick changes),
        // or null when they pointed at something else.
        private string PointedChartField()
        {
            ReportPoint p = _ctx.Point;
            if (p?.Version == null || (!p.Version.FromData && !ReportDesigner.HasBoundCharts(p.Version.Ops))) return null;
            Match m = p.Ids.Select(id => Regex.Match(id ?? "", @"^aiChart(\d+)$")).FirstOrDefault(x => x.Success);
            if (m == null) return null;
            List<DataReportChart> shown = ChartsNow(WithChartEdits(p.Version, p.Version.Ops, p.Edits, new List<string>()), p.Version.Made);
            int i = int.Parse(m.Groups[1].Value);
            return i < shown.Count ? shown[i].Field : null;
        }

        /// <summary>Is a part the user pointed at on the picture one of the charts (its ids)?</summary>
        public static bool IsChartPoint(IEnumerable<string> ids)
        {
            return (ids ?? Enumerable.Empty<string>()).Any(id => Regex.IsMatch(id ?? "", @"^aiChart\d+$"));
        }

        // The picture's charts, for the editor's toolbar: each keyed by its column, with what it is now (kind, colour) and the
        // colours a chart can take ("many": pies only); none on a report not made from data.
        private void AnnotateChartParts(JArray parts, ReportVersion basis, JArray ops)
        {
            List<JObject> chartParts = (parts ?? new JArray()).OfType<JObject>().Where(p => (string)p["kind"] == "chart").ToList();
            if (chartParts.Count == 0) return;
            DataReportPlan plan = basis.FromData ? MadePlan(basis.Made) : null;
            bool bound = plan == null && ReportDesigner.IsBound(ChartsOpIn(ops));      // an uploaded report's charts (round 3)
            List<DataReportChart> shown = plan == null && !bound ? new List<DataReportChart>() : ChartsNow(ops, plan == null ? null : basis.Made);
            string main = (string)ChartsOpIn(ops)?["main"] ?? _ctx.Style?.MainColour ?? "#1F4A9A";
            foreach (JObject p in chartParts)
            {
                Match m = Regex.Match((string)(p["ids"] as JArray)?.FirstOrDefault() ?? "", @"^aiChart(\d+)$");
                int i = m.Success ? int.Parse(m.Groups[1].Value) : -1;
                if (i < 0 || i >= shown.Count)
                {
                    p.Remove();
                    continue;
                }
                DataReportChart c = shown[i];
                JArray colours = DataReportBuilder.ChartColourChoices("pie");
                foreach (JObject x in colours.OfType<JObject>().Where(x => (string)x["key"] == "")) x["hex"] = main;
                p["key"] = "chart:" + c.Field;
                p["field"] = c.Field;
                p["chartKind"] = c.Kind;
                p["line"] = c.Kind == "line";
                p["bell"] = c.Kind == "bell";       // a bell curve stays one too (30-Nov-2026): only its colour
                p["chartColour"] = c.Colour ?? "";
                p["detail"] = QueryReportDesign.KindName(c.Kind) + " · " + (string.IsNullOrEmpty(c.Colour) ? "main colour" : c.Colour == "many" ? "many colours" : colours.OfType<JObject>().Where(x => (string)x["key"] == c.Colour).Select(x => (string)x["name"]).FirstOrDefault() ?? c.Colour);
                p["colours"] = colours;
            }
        }

        // ------------------------------------------------------------------------------------------------ editing on the picture

        // "Edit or ask on the picture" (6-Nov-2026, the user's pick: option C of the interactive preview). The chat page asks
        // for a version's picture with the parts that can be clicked (EditPicture, again after each quick change), and saves
        // the quick changes as the next version (SaveEdits) - all without the AI. Asking the agent about a part sends the
        // user's message with that part (ReportDesignContext.Point): the next version builds on the quick changes.

        /// <summary>
        /// A version's picture to edit on: page 1 as the chat draws it, with the user's quick changes so far (edits, see
        /// ReportDesigner.WithEdits), the parts that can be clicked and the toolbar's colours. No AI. Returns { ok, image
        /// (a data: URL), width, height, pages, parts, palette, changes } or { ok: false, message }.
        /// </summary>
        public JObject EditPicture(ReportVersion basis, JArray edits)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                ReportFile original;
                lock (_gate)
                {
                    original = OriginalFor(basis.Report, basis.Original);
                }
                if (original == null) return EditFail("The original file of " + basis.Report + " is no longer in this chat. Upload it again to change it.");
                List<string> said;
                JArray ops = ReportDesigner.WithEdits(original.Bytes, _ctx.TrustedFolders, basis.Ops, edits, _ctx.Style, out said);
                ops = WithChartEdits(basis, ops, edits, said);
                ops = ReportDesigner.WithSlotEdits(ops, edits, PreviewDpi, said);      // the boxes and charts dragged into slots (30-Nov-2026)
                ops = ReportDesigner.WithColumnEdits(ops, edits, PreviewDpi, said);    // the list's columns
                ops = ReportDesigner.WithTableEdits(ops, edits, _ctx.Style, said);     // the table's look (3-Dec-2026)
                XtraReport rep = ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders);
                Built built = Build(original.Bytes, ops, ReportDesigner.Snapshot(rep), SubsFor(basis.Report, original, false), true);
                AnnotateChartParts(built.Parts, basis, ops);
                int width, height;
                using (var ms = new MemoryStream(built.Png))
                using (var img = System.Drawing.Image.FromStream(ms))
                {
                    width = img.Width;
                    height = img.Height;
                }
                PluginLogs.Write("[Report] \"" + basis.Report + "\" v" + basis.Version + " picture to edit on: " + (edits?.Count ?? 0) + " quick change(s), " +
                                 built.Parts.Count + " parts, " + sw.ElapsedMilliseconds + "ms");
                return new JObject
                {
                    ["ok"] = true,
                    ["image"] = "data:image/png;base64," + Convert.ToBase64String(built.Png),
                    ["width"] = width,
                    ["height"] = height,
                    ["pages"] = built.Pages,
                    ["parts"] = built.Parts,
                    ["slots"] = built.Slots ?? (JToken)JValue.CreateNull(),
                    ["list"] = built.List ?? (JToken)JValue.CreateNull(),
                    ["palette"] = ReportDesigner.EditPalette(_ctx.Style),
                    // the look set in the agent's settings (the Table tab marks it "default", 3-Dec-2026)
                    ["houseLook"] = ReportLooks.Normalise(_ctx.Style?.Look) ?? ReportLooks.Default,
                    ["changes"] = new JArray(said.ToArray())
                };
            }
            catch (ReportRefusedException ex)
            {
                return EditFail(basis.Report + " can't be opened: " + ex.Message + ".");
            }
            catch (IntegrityException)
            {
                return EditFail("That change would alter what the report shows, so it can't be made.");
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] picture to edit on FAILED: " + ex.GetType().Name + ": " + ex.Message);
                PluginLogs.Write("[Report] stack: " + OneLine(ex.ToString(), 2000));
                return EditFail("The picture could not be drawn (" + ex.Message + "). Please try again.");
            }
        }

        /// <summary>
        /// Done in Edit or ask on the picture: the quick changes saved as the next version of the report, with no AI - the
        /// reply to show (a line of what changed, the version's card and its hidden marker) for the chat page to save.
        /// Returns { ok, html, version } or { ok: false, message }.
        /// </summary>
        public JObject SaveEdits(ReportVersion basis, JArray edits)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                ReportFile original;
                lock (_gate)
                {
                    original = OriginalFor(basis.Report, basis.Original);
                }
                if (original == null) return EditFail("The original file of " + basis.Report + " is no longer in this chat. Upload it again to change it.");
                List<string> said;
                JArray ops = ReportDesigner.WithEdits(original.Bytes, _ctx.TrustedFolders, basis.Ops, edits, _ctx.Style, out said);
                ops = WithChartEdits(basis, ops, edits, said);
                ops = ReportDesigner.WithSlotEdits(ops, edits, PreviewDpi, said);      // the boxes and charts dragged into slots (30-Nov-2026)
                ops = ReportDesigner.WithColumnEdits(ops, edits, PreviewDpi, said);    // the list's columns
                ops = ReportDesigner.WithTableEdits(ops, edits, _ctx.Style, said);     // the table's look (3-Dec-2026)
                if (SameOps(ops, basis.Ops)) return EditFail("Nothing was changed, so no new version was made.");
                Outcome o = EditsOutcome(basis, original, ops, said, "changed on the picture");
                // the layout lines in the prototype's words ("hid the “Race” column"): "Layout - " only marks them as no wish for the AI
                string intro = "<p>You changed it on the picture: " + Enc(string.Join("; ", said.Select(s => s.StartsWith(ReportDesigner.SlotsSaidPrefix, StringComparison.Ordinal) ? s.Substring(ReportDesigner.SlotsSaidPrefix.Length) : s))) +
                               ". Saved as version " + o.Version.Version + "; the report's data is unchanged.</p>";
                lock (_gate)
                {
                    Commit(o, false);
                }
                PluginLogs.Write("[Report] \"" + o.Name + "\" version " + o.Version.Version + " saved from the picture (" + string.Join("; ", said) + "), " + sw.ElapsedMilliseconds + "ms");
                return new JObject { ["ok"] = true, ["html"] = intro + _html + _markers, ["version"] = o.Version.Version };
            }
            catch (ReportRefusedException ex)
            {
                return EditFail(basis.Report + " can't be opened: " + ex.Message + ".");
            }
            catch (IntegrityException)
            {
                return EditFail("That change would alter what the report shows, so it was not saved.");
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] saving the changes on the picture FAILED: " + ex.GetType().Name + ": " + ex.Message);
                PluginLogs.Write("[Report] stack: " + OneLine(ex.ToString(), 2000));
                return EditFail("Your changes could not be saved (" + ex.Message + "). Please try again.");
            }
        }

        private static JObject EditFail(string message)
        {
            return new JObject { ["ok"] = false, ["message"] = message };
        }

        // A version made of the user's quick changes, with no AI: built and checked like any version, "Before" = the version
        // they changed, numbered next in the chat. Its wishes keep the changes in words, so a later look switch (made fresh
        // from the original) still makes them.
        private Outcome EditsOutcome(ReportVersion basis, ReportFile original, JArray ops, List<string> said, string note)
        {
            string name = basis.Report;
            XtraReport rep = ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders);
            ReportDesigner.Snap before = ReportDesigner.Snapshot(rep);
            Func<string, XtraReport> subs = SubsFor(name, original, false);
            Built built = Build(original.Bytes, ops, before, subs);
            Built was = Build(original.Bytes, basis.Ops, before, subs);
            var o = new Outcome
            {
                Name = name,
                Built = built,
                BeforePng = was.Png,
                BeforeLabel = "version " + basis.Version,
                CheckedLine = ReportDesigner.CheckedSentence(rep),
                Note = note
            };
            string words = string.Join("; ", said);
            // the charts' changes travel in their operation (a look switch carries it over): no wish for the AI to redo
            List<string> styled = NotCharts(said);
            lock (_gate)
            {
                o.Version = new ReportVersion
                {
                    Report = name,
                    Version = NextVersion(name),
                    Original = basis.Original,
                    Ops = ops,
                    Summary = OneLine("changed on the picture by the user: " + words, 200),
                    Main = basis.Main ?? MainOf(name),
                    Look = basis.Look,
                    Wishes = styled.Count > 0 ? WithWish(basis.Wishes, "on the picture: " + string.Join("; ", styled)) : basis.Wishes.ToList(),
                    FromData = basis.FromData,
                    Made = basis.Made
                };
                _ctx.Versions.Add(o.Version);
                _builtNow[Key(name)] = built.Repx;
            }
            return o;
        }

        private bool IsPointedAt(string name)
        {
            return _ctx.Point?.Version != null && Key(name) == Key(_ctx.Point.Version.Report);
        }

        // The version the user pointed at with their quick changes on its picture in its change list (once a turn), or the
        // version itself when they changed nothing there. Under _gate.
        private ReportVersion PointBasis(ReportFile original)
        {
            if (_pointBasis != null) return _pointBasis;
            ReportVersion v = _ctx.Point.Version;
            List<string> said;
            JArray ops = ReportDesigner.WithEdits(original.Bytes, _ctx.TrustedFolders, v.Ops, _ctx.Point.Edits, _ctx.Style, out said);
            ops = WithChartEdits(v, ops, _ctx.Point.Edits, said);
            ops = ReportDesigner.WithSlotEdits(ops, _ctx.Point.Edits, PreviewDpi, said);
            ops = ReportDesigner.WithColumnEdits(ops, _ctx.Point.Edits, PreviewDpi, said);
            _pointSaid = said;
            _pointEdited = !SameOps(ops, v.Ops);
            List<string> styled = NotCharts(said);
            _pointBasis = !_pointEdited ? v : new ReportVersion
            {
                Report = v.Report,
                Version = v.Version,
                Original = v.Original,
                Ops = ops,
                Summary = v.Summary,
                Main = v.Main,
                Look = v.Look,
                Wishes = styled.Count > 0 ? WithWish(v.Wishes, "on the picture: " + string.Join("; ", styled)) : v.Wishes.ToList(),
                FromData = v.FromData,
                Made = v.Made
            };
            PluginLogs.Write("[Report] the user points at " + _ctx.Point.Part + " of \"" + v.Report + "\" v" + v.Version +
                             (_pointEdited ? ", after changing it on the picture: " + string.Join("; ", said) : ""));
            return _pointBasis;
        }

        // When the turn is over: quick changes the user made on the picture they pointed at are kept even when no version of
        // that report came from their words (the agent asked a question, or the work failed) - saved as the next version,
        // with a line saying so. Once a turn; never throws.
        private void KeepPointedChanges()
        {
            ReportPoint point = _ctx.Point;
            if (point?.Version == null || point.Edits == null || point.Edits.Count == 0) return;
            lock (_gate)
            {
                if (_pointKept) return;
                _pointKept = true;
            }
            try
            {
                ReportFile original;
                ReportVersion b;
                lock (_gate)
                {
                    original = OriginalFor(point.Version.Report, point.Version.Original);
                    b = original == null ? null : PointBasis(original);
                }
                if (b == null || !_pointEdited) return;
                Outcome o = EditsOutcome(point.Version, original, b.Ops, _pointSaid, "changed on the picture");
                lock (_gate)
                {
                    _html.Append("<p class=\"aipal-rpt-note\" style=\"font-size:.85em;color:#555;margin:10px 0 6px;\">")
                         .Append(Enc("Your changes on the picture are kept as version " + o.Version.Version + " of " + o.Name + ".")).Append("</p>");
                    Commit(o, false);
                }
                PluginLogs.Write("[Report] \"" + o.Name + "\" the user's changes on the picture kept as version " + o.Version.Version + " (no version came from their words)");
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[Report] the user's changes on the picture could not be kept: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // ------------------------------------------------------------------------------------------------ versions

        /// <summary>Every version shown in the conversation, oldest first, from the assistant replies' hidden markers.</summary>
        public static List<ReportVersion> VersionsFrom(IEnumerable<string> assistantReplies)
        {
            var list = new List<ReportVersion>();
            var rx = new Regex("<!--" + Marker + @":([A-Za-z0-9+/=]+)-->");
            foreach (string reply in assistantReplies ?? Enumerable.Empty<string>())
            {
                foreach (Match m in rx.Matches(reply ?? ""))
                {
                    try
                    {
                        ReportVersion v = ReportVersion.FromJson(JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value))));
                        if (v != null) list.Add(v);
                    }
                    catch
                    {
                        // a damaged marker: that version can't be rebuilt, the others still can
                    }
                }
            }
            return list;
        }

        /// <summary>Short content hash of an upload: which original a version was built from.</summary>
        public static string ShortHash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(bytes ?? new byte[0])).Replace("-", "").Substring(0, 16);
            }
        }

        // Which report, which original and which version to build on. Null = fine, else the tool's error text. Under _gate.
        private string Resolve(string reportName, out string name, out ReportFile original, out ReportVersion basis)
        {
            name = null;
            original = null;
            basis = null;
            string asked = CleanName(reportName);
            ReportFile upload = asked.Length == 0 ? _ctx.Upload : _ctx.Uploads.FirstOrDefault(u => Key(u.Name) == Key(asked));
            ReportFile fetched;
            if (upload == null && asked.Length > 0 && _fetched.TryGetValue(Key(asked), out fetched)) upload = fetched;   // a sub-report from the site
            if (upload != null)
            {
                name = CleanName(upload.Name);
                original = upload;
                _originals[ShortHash(original.Bytes)] = original;
                basis = Current(name);
                // The same file uploaded again carries on from the version shown; a different file starts again from itself.
                if (basis != null && basis.Original != ShortHash(original.Bytes)) basis = null;
                return null;
            }
            // The part the user pointed at on a version's picture (Edit or ask on the picture): that version, with their quick
            // changes there, is what the next one builds on - whichever version the chat showed last.
            ReportPoint point = _ctx.Point;
            if (point?.Version != null && (asked.Length == 0 || Key(asked) == Key(point.Version.Report)))
            {
                name = point.Version.Report;
                original = OriginalFor(name, point.Version.Original);
                if (original == null)
                {
                    return "ERROR: the original file of " + name + " is no longer in this conversation. Ask the user to upload it again.";
                }
                basis = PointBasis(original);
                return null;
            }
            if (asked.Length == 0 && _ctx.Versions.Count > 0) asked = _ctx.Versions[_ctx.Versions.Count - 1].Report;
            if (asked.Length == 0)
            {
                return "ERROR: no report has been uploaded in this conversation. Ask the user to upload the .repx file.";
            }
            basis = Current(asked);
            name = basis != null ? basis.Report : asked;
            original = OriginalFor(name, basis?.Original);
            if (original == null)
            {
                return "ERROR: the original file of " + name + " is no longer in this conversation. Ask the user to upload it again.";
            }
            return null;
        }

        // The version the user sees of a report: the last one shown.
        private ReportVersion Current(string report)
        {
            return string.IsNullOrEmpty(report) ? null : _ctx.Versions.LastOrDefault(v => Key(v.Report) == Key(report));
        }

        private int NextVersion(string report)
        {
            return _ctx.Versions.Where(v => Key(v.Report) == Key(report)).Select(v => v.Version).DefaultIfEmpty(0).Max() + 1;
        }

        private ReportFile OriginalFor(string name, string hash)
        {
            ReportFile file;
            if (!string.IsNullOrEmpty(hash) && _originals.TryGetValue(hash, out file)) return file;
            file = _ctx.LoadOriginal?.Invoke(name, string.IsNullOrEmpty(hash) ? null : hash);
            if (file == null || file.Bytes == null || file.Bytes.Length == 0) file = SiteFile(name, hash);
            if (file == null || file.Bytes == null || file.Bytes.Length == 0) return null;
            _originals[ShortHash(file.Bytes)] = file;
            return file;
        }

        /// <summary>A version of this chat drawn again outside a turn, without AI - the lightbulb popup's "AI Pal · version N"
        /// (23-Nov-2026): the checked .repx (with its plan inside when it is a report made from data: ReportRecipe), its pages and
        /// records. Null when its original is no longer in the chat.</summary>
        public byte[] VersionFile(ReportVersion version, out int pages, out int records)
        {
            pages = records = 0;
            string unused;
            Built b;
            try
            {
                b = Rebuild(version, out unused);
            }
            catch (ReportMissingException)
            {
                return null;
            }
            pages = b.Pages;
            records = b.Records;
            return version.FromData && version.Made != null ? ReportRecipe.Embed(b.Repx, version.Made, version.Look) : b.Repx;
        }

        private Built Rebuild(ReportVersion version, out string checkedLine)
        {
            ReportFile original;
            lock (_gate)
            {
                original = OriginalFor(version.Report, version.Original);
            }
            if (original == null) throw new ReportMissingException();
            XtraReport rep = ReportDesigner.Open(original.Bytes, _ctx.TrustedFolders);
            checkedLine = ReportDesigner.CheckedSentence(rep);
            return Build(original.Bytes, version.Ops, ReportDesigner.Snapshot(rep), SubsFor(version.Report, original, false));
        }

        // Original + change list -> the checked .repx and its picture (with what prints in its sub-report boxes, when subs
        // gives it). Throws IntegrityException when anything that must never change did change - the program's guarantee,
        // whatever the change list says. withParts: the picture to edit on, with what can be clicked on it (EditPicture).
        private Built Build(byte[] original, JArray ops, ReportDesigner.Snap before, Func<string, XtraReport> subs = null, bool withParts = false)
        {
            XtraReport work = ReportDesigner.Open(original, _ctx.TrustedFolders);
            ApplyOutcome outcome = ReportDesigner.ApplyOps(work, ops, _ctx.Style);
            if (outcome.Tidied.Count > 0) PluginLogs.Write("[Report]     tidied: " + string.Join("; ", outcome.Tidied));
            // the columns the user hid on the picture (1-Dec-2026) are the one thing allowed to stop being shown
            HashSet<string> userHidden = ReportDesigner.HiddenSnapKeys(work, outcome);
            List<string> diffs = ReportDesigner.Compare(before, ReportDesigner.Snapshot(work), userHidden);
            if (diffs.Count == 0)
            {
                byte[] repx = ReportDesigner.Save(work);
                // The saved file, opened the way anyone will open it, must still hold everything.
                XtraReport back = ReportDesigner.Open(repx, _ctx.TrustedFolders);
                diffs = ReportDesigner.Compare(before, ReportDesigner.Snapshot(back), userHidden);
                if (diffs.Count == 0)
                {
                    int pages;
                    // a report made from data shows its own rows, and its card says how many (before drawing: it changes the report)
                    int records = ReportDesigner.OwnDataRecords(back);
                    if (withParts)
                    {
                        JArray parts;
                        JObject slots, list;
                        byte[] map = ReportDesigner.RenderParts(back, ops, out pages, out parts, out slots, out list, PreviewDpi, subs, outcome.SlotArea, outcome);
                        return new Built { Repx = repx, Png = map, Pages = pages, Outcome = outcome, Parts = parts, Slots = slots, List = list, Records = records };
                    }
                    byte[] png = ReportDesigner.RenderPreview(back, out pages, PreviewDpi, subs);
                    return new Built { Repx = repx, Png = png, Pages = pages, Outcome = outcome, Records = records };
                }
            }
            PluginLogs.Write("[Report] integrity check FAILED: " + string.Join("; ", diffs.Take(20)));
            throw new IntegrityException(diffs);
        }

        // The original with a version's operations applied, except the logo, the summary boxes, the charts and the slots they
        // were dragged into (they move bands and items after the AI's operations): the layout the AI's numbers refer to.
        private XtraReport WithoutLogo(byte[] original, JArray ops)
        {
            XtraReport work = ReportDesigner.Open(original, _ctx.TrustedFolders);
            ReportDesigner.ApplyOps(work, new JArray(ops.Where(o => (string)o["op"] != "logo" && (string)o["op"] != "summaryBoxes" &&
                                                                    (string)o["op"] != DataReportBuilder.ChartsOpName &&
                                                                    (string)o["op"] != ReportDesigner.SlotsOpName &&
                                                                    (string)o["op"] != ReportDesigner.ColumnsOpName)), _ctx.Style);
            return work;
        }

        private static string MarkerFor(ReportVersion v)
        {
            return "<!--" + Marker + ":" + Convert.ToBase64String(Encoding.UTF8.GetBytes(v.ToJson().ToString(Formatting.None))) + "-->";
        }

        // ------------------------------------------------------------------------------------------------ self-check

        /// <summary>What the self-check changed: the corrected change list, the version built from it, and plain lines saying what was fixed.</summary>
        private sealed class SelfCheck
        {
            public JArray Ops;
            public Built Built;
            public List<string> Fixed = new List<string>();
            public List<string> Before = new List<string>();     // what the program measured on the version this round looked at
        }

        // What the program measures on a version, for a check round: fixed captions that don't fit or touch their bar's edge,
        // dates that need a second line, text hidden under something drawn on top; the page as drawn, sub-reports inside -
        // contrast both ways, double lines, lines that don't meet or run out of their box, tall dark fills, squeezed columns
        // (5-Nov-2026, RPA_PAYR_COMMIT, RPT-OVER-SUMMARY-CLM); and what the program put back while applying the list (a move
        // onto another item, a table row's widths that squeezed a column): the AI must try another way.
        private List<string> Measure(byte[] original, JArray ops, Built built, Func<string, XtraReport> subs)
        {
            List<string> problems = ReportDesigner.LayoutProblems(ReportDesigner.Open(built.Repx, _ctx.TrustedFolders));
            problems.AddRange(ReportDesigner.ValuesThatWrap(built.Repx, _ctx.TrustedFolders));
            problems.AddRange(ReportDesigner.TextsTouching(built.Repx, _ctx.TrustedFolders));
            problems.AddRange(ReportDesigner.CaptionsBroken(built.Repx, original, _ctx.TrustedFolders));
            problems.AddRange(ReportDesigner.LinesLeftBehind(built.Repx, original, _ctx.TrustedFolders));
            problems.AddRange(ReportDesigner.HiddenText(built.Repx, original, _ctx.TrustedFolders, ops));
            problems.AddRange(ReportDesigner.PageProblems(built.Repx, original, _ctx.TrustedFolders, subs, ops));
            problems.AddRange(built.Outcome.Warnings.Select(w => "put back when the list was applied: " + w));
            return problems;
        }

        // The findings in now that were not there before, by what each is about and the kind of problem (its numbers aside):
        // "tableCell30 "Formula": the word ... breaks in the middle". What was put back while applying a list is left out.
        private static List<string> NewProblems(List<string> before, List<string> now)
        {
            Func<string, string> key = p =>
            {
                // "about 131", not "tableCell29" - nor its last digit: "tableCell19" and "tableCell18" were one key, and a last
                // fix that broke tableCell19's total passed as nothing new (16-Nov-2026)
                string k = Regex.Replace(p, @"(?<![A-Za-z_\d])\d[\d.,]*", "#");
                return k.Length > 90 ? k.Substring(0, 90) : k;
            };
            var had = new HashSet<string>(before.Select(key));
            return now.Where(p => !p.StartsWith("put back when", StringComparison.Ordinal) && !had.Contains(key(p))).ToList();
        }

        // One round of the designer's look at the version just made: the page, a close-up of its top, the design template
        // (when one is in use), its outline and change list, and what the program found by measuring - text that doesn't fit
        // its box or touches the edge of its bar, a date that needs a second line, light text on a light background, text
        // hidden under something drawn on top of it. The
        // designer decides what to fix; it returns the list unchanged when nothing is clearly wrong, which ends the rounds.
        // Returns null then, or when the fix couldn't be made safely (the version before it stands). Never throws.
        private async Task<SelfCheck> SelfCheckAsync(string name, byte[] original, ReportDesigner.Snap before, JArray ops, Built built,
                                                     bool hasPicture, DesignTemplate tpl, string request, int round, List<string> fixedSoFar,
                                                     Func<string, XtraReport> subs, string instructions)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                List<string> problems = Measure(original, ops, built, subs);
                JObject outline = ReportDesigner.Outline(WithoutLogo(original, ops), _ctx.Style);
                byte[] closeUp = null;
                try
                {
                    int pages;
                    byte[] sharp = ReportDesigner.RenderPreview(ReportDesigner.Open(built.Repx, _ctx.TrustedFolders), out pages, CloseUpDpi, subs);
                    closeUp = ReportDesigner.ToJpeg(ReportDesigner.TopOf(sharp, 0.4));
                }
                catch (Exception ex)
                {
                    PluginLogs.Write("[Report] \"" + name + "\" no close-up: " + ex.Message);
                }
                PluginLogs.Write("[Report] \"" + name + "\" check round " + round + "/" + MaxCheckRounds + ": the program found " + problems.Count +
                                 (closeUp != null ? ", close-up " + closeUp.Length / 1024 + "KB" : ", no close-up") + " (" + sw.ElapsedMilliseconds + "ms)");
                foreach (string p in problems) PluginLogs.Write("[Report]     found: " + p);

                var sb = new StringBuilder();
                sb.Append("SELF-CHECK, round ").Append(round).Append(" of ").Append(MaxCheckRounds).Append(", of the version of ").Append(name)
                  .Append(" you just made (made-up sample values): the FIRST picture is its page");
                if (closeUp != null) sb.Append(", the SECOND a close-up of the top of that page (title, column titles, first rows)");
                sb.Append(".\n");
                if (tpl != null) sb.Append("DESIGN TEMPLATE: \"").Append(tpl.Name).Append("\" - the ").Append(closeUp != null ? "THIRD" : "SECOND").Append(" picture: the version should look like it.\n");
                sb.Append("WHAT IT WAS FOR: ").Append(string.IsNullOrWhiteSpace(request) ? (tpl != null ? "copy the design template" : "the house style") : "\"" + request.Trim() + "\"").Append('\n');
                if (fixedSoFar.Count > 0) sb.Append("FIXED IN EARLIER ROUNDS (the pictures show the result): ").Append(string.Join(" ", fixedSoFar)).Append('\n');
                sb.Append("THE PROGRAM MEASURED: ").Append(problems.Count == 0
                    ? "no text that doesn't fit its box or touches the edge of its bar, no date that needs a second line, no word broken in the middle, " +
                      "no column title off its column, no column squeezed narrower than its text, no text too close in colour to what is behind it, " +
                      "no text hidden under something drawn on top of it, " +
                      "no double lines, no lines that don't meet or run out of their box, no dark fill taller than a row."
                    : string.Join("; ", problems)).Append('\n');
                // where a table has room to spare, so a fix takes it from there (16-Nov-2026)
                if (problems.Count > 0)
                {
                    foreach (string t in ReportDesigner.TableRoom(built.Repx, _ctx.TrustedFolders).Concat(ReportDesigner.ListRoom(built.Repx, _ctx.TrustedFolders)))
                    {
                        sb.Append(t).Append('\n');
                        PluginLogs.Write("[Report]     room: " + t);
                    }
                }
                sb.Append("CURRENT OPERATIONS (they made the pictures): ").Append(ForAI(ops).ToString(Formatting.None)).Append('\n');
                sb.Append("OUTLINE OF THIS VERSION (before the logo is placed): ").Append(outline.ToString(Formatting.None));

                ReportDesignAI.Answer answer = await ReportDesignAI.AskAsync(_endpoint, _apiKey, _deployment, instructions + SelfCheckInstructions,
                    sb.ToString(), ReportDesigner.ToJpeg(built.Png), ReportDesigner.OperationsSchema(), closeUp ?? tpl?.Jpeg, closeUp != null ? tpl?.Jpeg : null);
                lock (_gate)
                {
                    InputTokens += answer.InputTokens;
                    OutputTokens += answer.OutputTokens;
                }
                JArray ops2 = answer.Result["ops"] as JArray ?? new JArray();
                if (IsSub(name)) ops2 = new JArray(ops2.Where(op => (string)op["op"] != "logo" && (string)op["op"] != "summaryBoxes"));
                // the charts are the program's: the version's stay as they are (the AI isn't shown them)
                bool none = ops2.Count == 0;
                ops2 = WithChartsOp(ops2, ChartsOpIn(ops));
                ops2 = ReportDesigner.WithSlotsOp(ops2, ReportDesigner.SlotsOpIn(ops));     // and the slots the user dragged into (30-Nov-2026)
                ops2 = ReportDesigner.WithColumnsOp(ops2, ReportDesigner.ColumnsOpIn(ops)); // and the list's columns
                ops2 = ReportDesigner.WithTableStyleOp(ops2, ReportDesigner.TableStyleOpIn(ops)); // and the table's look (3-Dec-2026)
                List<string> fixedLines = ((answer.Result["summary"] as JArray) ?? new JArray())
                    .Select(t => ((string)t ?? "").Trim()).Where(t => t.Length > 0).ToList();
                bool changed = !none && !SameOps(ops2, ops);
                PluginLogs.Write("[Report] \"" + name + "\" check round " + round + ": the AI " + answer.ElapsedMs + "ms, tokens " + answer.InputTokens + "/" +
                                 answer.OutputTokens + (changed ? ", " + fixedLines.Count + " fix(es)" : ", nothing clearly wrong - checking ends"));
                foreach (string f in fixedLines) PluginLogs.Write("[Report]     fixed: " + f);
                if (!changed) return null;
                ops2 = ReportDesigner.WithColumnGaps(ops2);           // the program's mark stays on (the AI isn't shown it)
                if (PluginLogs.Enabled) foreach (string d in OpsDiff(ops, ops2)) PluginLogs.Write("[Report]     change: " + d);

                Built built2 = Build(original, ops2, before, subs);   // the same checks as any version: throws when anything that must stay changed
                return new SelfCheck { Ops = ops2, Built = built2, Fixed = fixedLines.Select(l => "After checking: " + l).ToList(), Before = problems };
            }
            catch (Exception ex)
            {
                var integrity = ex as IntegrityException;
                PluginLogs.Write("[Report] \"" + name + "\" check round " + round + " stopped after " + sw.ElapsedMilliseconds + "ms, the version before it stands: " +
                                 (integrity != null ? "its fix would change what the report shows - " + string.Join("; ", integrity.Differences.Take(5))
                                                    : ex.GetType().Name + ": " + ex.Message));
                return null;
            }
        }

        // What one check round changed in the list, for the log: operations dropped (-) and added or altered (+), without
        // their empty fields.
        private static List<string> OpsDiff(JArray before, JArray after)
        {
            Func<JToken, string> key = t =>
            {
                var o = t as JObject;
                if (o == null) return Canonical(t);
                return Canonical(new JObject(o.Properties().Where(p => p.Value.Type != JTokenType.Null && !(p.Value is JArray && ((JArray)p.Value).Count == 0))));
            };
            List<string> was = before.Select(key).ToList(), now = after.Select(key).ToList();
            return was.Where(x => !now.Contains(x)).Select(x => "- " + OneLine(x, 300))
                      .Concat(now.Where(x => !was.Contains(x)).Select(x => "+ " + OneLine(x, 300))).ToList();
        }

        /// <summary>How many times the designer looks at a version and fixes it before the user sees it (3-Nov-2026).</summary>
        private const int MaxCheckRounds = 3;

        /// <summary>The close-up of a page's top is drawn at twice the page picture's resolution.</summary>
        private const int CloseUpDpi = 220;

        private const string SelfCheckInstructions =
            "\nSELF-CHECK (when the input starts with SELF-CHECK): you check the version you just made, in rounds, before the user sees it: the first " +
            "picture is its page, the second (when the input names it) a close-up of the top of that page - look at both closely. Look for what is CLEARLY " +
            "wrong: text cut off or wrapping where it should fit on one line, items overlapping, text you can't read (light on light, dark on dark), " +
            "text that touches or sticks out of the edge of the bar or box behind it, text missing where it should be (an empty filled bar or box), " +
            "column titles not over their columns or not in line with each " +
            "other, things running off the page, and - with a design template - anything that plainly doesn't match it. You decide what to fix and how. The " +
            "program's measurements are facts: fix every one of them. Text touching the top or bottom of its bar: centre it up and down (style " +
            "valign middle) or give the bar more room. Text measured as hidden (something filled is drawn on top of it) must show: colour the items " +
            "or their table cells instead (style background) and drop the operation whose box covers them, or move what covers them. " +
            "Text measured as too close in colour to what is behind it can't be read: change its colour or the fill behind it - rows of values " +
            "never sit on a dark fill. A double line (two lines side by side): drop the item's border (style borders none) where a box's outline " +
            "or a line already runs, or line them up exactly. A line that stops short of another or runs past it: move or resize the item, or drop " +
            "its border, so they meet exactly. A line running out of its box: keep it inside. A dark fill taller than a row: use a pale tint, or " +
            "colour only the caption row. A word breaking in the middle: widen its box (taking room from neighbours with spare space) or make the " +
            "text a little smaller. In a TABLE the row keeps its width: widen a column AND narrow a column of the same row with clearly spare " +
            "room by the same amount (resize both, never move a table cell), and never squeeze a column below what its title and values need (a " +
            "squeezed column is measured too) - sometimes making the text a little smaller is the better fix. A column title off its column: give it the same left edge (right edge for numbers) and width as " +
            "the values under it. " +
            "For text that doesn't fit: first widen its box (resize), taking room from " +
            "neighbours that have spare space (move or narrow them); or let a column title use two lines by making its box taller (and the band or " +
            "bar behind it); make text smaller only a little - never below 7 pt unless the report already uses smaller text there, and keep a row " +
            "of column titles the same size. For unreadable text change its colour or what is behind it. Cells still printing the original's " +
            "lines next to cells whose lines were changed (the program names them; they take the lines from their table, see bordersFrom): give " +
            "them the same treatment as their neighbours, or a deliberate light look of their own - never half a block boxed. VALUES (the user's wishes, 16-Nov-2026): " +
            "numbers, codes, dates and totals must fit on one line in the picture; names and other text of several words may use two lines (the " +
            "row grows) rather than squeeze the other columns - only a word broken in the middle is wrong there. A value the program measured as " +
            "not fitting: widen its box to about the width the program gives, taking the room from a column or neighbour with clearly spare room " +
            "(in a table: that column narrower by the same amount) or free room up to usableWidth, or make its text a little smaller (not below 7 " +
            "pt) - then ALL the values of that row the same smaller size, never one or two columns smaller than the rest (same for a row of " +
            "totals); give a column's values, its title and its total the same width. Neighbouring columns' texts must not touch: keep about 0.08 inch " +
            "between them (the program measures it, and TABLE COLUMNS counts it in what each column needs). " +
            "Return the COMPLETE operation list: the current operations " +
            "with only those fixes - keep every other operation exactly as it is (dropping one undoes it). Do not restyle anything else. If nothing " +
            "is clearly wrong, return the current operations UNCHANGED and an empty summary: that ends the checking. Otherwise you see the result in " +
            "the next round. The summary has one short plain line per fix (no ids, no colour codes). refusal and mainColour are null, tableChanged is false.";

        private sealed class Built
        {
            public byte[] Repx;
            public byte[] Png;
            public int Pages;
            public ApplyOutcome Outcome;
            public JArray Parts;      // what can be clicked on Png (Build with parts: the picture to edit on), else null
            public JObject Slots;     // with parts: the boxes and charts that can be dragged into slots (30-Nov-2026), else null
            public JObject List;      // with parts: the list's columns the user can change (round 2 of dragging, 30-Nov-2026), else null
            public int Records = -1;  // a report that carries its own rows (made from data): how many it lists; else -1 (made-up values)
        }

        private sealed class IntegrityException : Exception
        {
            public readonly List<string> Differences;
            public IntegrityException(List<string> differences) : base("integrity check failed") { Differences = differences; }
        }

        private sealed class ReportMissingException : Exception { }

        // ------------------------------------------------------------------------------------------------ the designer call

        // look: the preset look whose recipe is the HOUSE STYLE of the instructions (null with a design template).
        // What the designer is told about the charts of the version the user sees (a report made from data), or null.
        private static string ChartsNoteFor(ReportVersion seen)
        {
            if (seen != null && !seen.FromData && ReportDesigner.HasBoundCharts(seen.Ops))
            {
                // an uploaded report's charts (round 3, 20-Nov-2026)
                int k = ChartsNow(seen.Ops, null).Count;
                return "CHARTS: page 1 has " + (k == 1 ? "a chart" : k + " charts") + " at the top, above the list's column titles (bars or pies counting a " +
                       "column's values), that the PROGRAM puts in after your operations - with the column titles in a band of their own under them when the " +
                       "title and the column titles share the page header. Leave them to it: never name an aiChart item in an operation - the user changes " +
                       "the charts with the chart tool, not you. The outline does not list them; the items under them stand lower in the picture than in the " +
                       "outline, by the room the charts take. Their numbers in the picture are made up. If the request changes the main colour of the whole " +
                       "report, give mainColour: the charts in the main colour follow it.\n";
            }
            if (seen == null || !seen.FromData) return null;
            int n = ChartsNow(seen.Ops, seen.Made).Count;
            if (n == 0) return null;
            return "CHARTS: page 1 has " + (n == 1 ? "a chart" : n + " charts") + " under the summary (bars or pies of the report's counts by value) that the " +
                   "PROGRAM draws from the report's own rows and puts in after your operations. Leave them to it: never name aiChartsCaption or an aiChart item " +
                   "in an operation - the user changes the charts with the chart tool, not you. The outline may not list them; then the items under them stand " +
                   "lower in the picture than in the outline, by the room the charts take. If the request changes the main colour of the whole report, give " +
                   "mainColour: the charts in the main colour follow it.\n";
        }

        private string DesignerInput(string name, JObject outline, ReportVersion basis, string request, bool hasPicture, DesignTemplate tpl, string screenshot = null,
                                     string look = null, string chartsNote = null)
        {
            ReportStyle s = _ctx.Style;
            var sb = new StringBuilder();
            sb.Append("REPORT: ").Append(name).Append('\n');
            bool sub = IsSub(name);
            string main = MainOf(name);
            // Its lines are a list's lines, printed once per item, even in a group footer and with a total-like field name:
            // shown with one made-up line, the PaySlip's payment and deduction lines got the totals look (4-Nov-2026).
            if (sub) sb.Append("THIS IS A SUB-REPORT: it prints inside ").Append(main != null ? "the report " + main : "a main report")
                       .Append(", which has the logo and the title. Style its columns, rows and totals to match. A sub-report is usually a LIST: its detail ")
                       .Append("and group lines print once per item (one line per payment, per course...), even in a group footer and even when a field is ")
                       .Append("named like a total (e.g. lblTotPymt = that item's amount) - the picture's made-up values often show only ONE such line. ")
                       .Append("Style those lines as list rows (row lines at most); give the totals look (totalBand, bold) only to a line whose caption says ")
                       .Append("it is a total (TOTAL, Sub-total, Grand total).\n");
            sb.Append("HOUSE STYLE: ");
            if (tpl == null && look != null) sb.Append("the ").Append(ReportLooks.Name(look)).Append(" look (see HOUSE STYLE in your instructions); ");
            sb.Append("main colour ").Append(s.MainColour).Append("; font ").Append(s.Font).Append("; logo: ")
              .Append(s.Logo == null ? "none in the settings"
                      : sub ? "none - a sub-report never gets the logo"
                      : hasPicture ? "the report already has its own picture - keep it, do not add the logo"
                      : "yes - add it (op logo)");
            if (!string.IsNullOrWhiteSpace(s.ExtraWishes)) sb.Append("; extra wishes from the settings: \"").Append(s.ExtraWishes.Trim()).Append('"');
            sb.Append('\n');
            if (tpl != null)
            {
                sb.Append("DESIGN TEMPLATE: \"").Append(tpl.Name).Append("\" - the SECOND picture")
                  .Append(tpl.Saved ? " (the agent's saved house style)" : " (chosen in this chat)")
                  .Append(". Copy its look (see DESIGN TEMPLATE in your instructions): its colours and font replace the house style's main colour and font above; ")
                  .Append("the logo rule above still applies.\n");
            }
            if (screenshot != null)
            {
                sb.Append("USER'S SCREENSHOT: \"").Append(screenshot).Append("\" - the ").Append(tpl != null ? "THIRD" : "SECOND")
                  .Append(" (last) picture: this report as the user saw it, showing what the request says is wrong (see USER'S SCREENSHOT in your instructions).\n");
            }
            sb.Append("REQUEST: ").Append(string.IsNullOrWhiteSpace(request)
                ? (basis == null ? "(none - this is the first version: apply the house style)" : "(none - apply the house style again)")
                : "\"" + request.Trim() + "\"").Append('\n');
            // Edit or ask on the picture (6-Nov-2026): the part the user clicked, and what they changed there themselves
            ReportPoint point = _ctx.Point;
            if (basis != null && basis == _pointBasis && point?.Version != null)
            {
                sb.Append("THE USER POINTED AT: ").Append(point.Part).Append(" (outline ids: ").Append(string.Join(", ", point.Ids.Take(40)))
                  .Append(") - they clicked it on the picture of version ").Append(point.Version.Version).Append(". The request is about that part unless it clearly says otherwise.\n");
                List<string> styled = NotCharts(_pointSaid);
                if (_pointEdited && styled.Count > 0)
                {
                    sb.Append("THE USER'S OWN CHANGES ON THE PICTURE (already in the current operations - userStyle operations and the bars' colours - and in the picture): ")
                      .Append(string.Join("; ", styled)).Append(". Keep them, unless the request changes the same thing.\n");
                }
            }
            if (chartsNote != null) sb.Append(chartsNote);
            // the table's look the user set on the picture's Table tab (3-Dec-2026): the program draws it over the operations
            if (ReportDesigner.TableStyleOpIn(basis?.Ops) != null)
            {
                sb.Append("THE TABLE'S LOOK: the user set the list's look (its column titles' bar, the lines or stripes between its rows, its font) themselves " +
                          "on the picture, and the program draws it after your operations - it stays unless you set tableChanged. Copy your operations for the " +
                          "column titles' bar and for the rows' lines or stripes exactly as they are, unless the request is about the table or the whole report's look.\n");
            }
            sb.Append(basis == null
                ? "CURRENT OPERATIONS: none - the picture shows the original report.\n"
                : "CURRENT OPERATIONS (they made version " + basis.Version + ", which the picture shows): " + ForAI(basis.Ops).ToString(Formatting.None) + "\n");
            sb.Append(basis == null ? "OUTLINE OF THE REPORT: " : "OUTLINE OF VERSION " + basis.Version + " (the version the user sees, before the logo is placed): ")
              .Append(outline.ToString(Formatting.None));
            return sb.ToString();
        }

        // The designer's instructions with the look's recipe as their HOUSE STYLE (ReportLooks.Recipe, its colours worked out
        // from the main colour).
        private string InstructionsFor(string look)
        {
            return DesignerIntro + ReportLooks.Recipe(look, _ctx.Style.MainColour) + DesignerInstructions;
        }

        private const string DesignerIntro =
            "You restyle one MecWise report (DevExpress). You never edit the file: you return a list of operations that a program applies to the ORIGINAL report. " +
            "The program refuses anything that would change what the report shows, so only its look and layout can change.\n" +
            "INPUT: the house style, the user's request (empty = apply the house style), the operations that made the version the user sees now (empty for the first version), " +
            "an outline (JSON) of the version the user sees now and a picture of its page 1, drawn with made-up sample values. The outline's positions " +
            "and band heights are the current ones, as if the logo were not there (the program places the logo last and moves the top band down itself): " +
            "give every number as the new absolute value, starting from these.\n" +
            "OUTLINE: positions and sizes are in the outline's units (usually 1/100 inch); y is measured from the top of the item's band. Each item has id, kind, x, y, w, h, " +
            "text (its design text), filledBy (the script expression that fills it when printed, e.g. the real title), data (true = shows values, false = a fixed caption), " +
            "total (Report = a grand total over the whole report; Group or Page = a subtotal), font, align, colour, background, borders. usableWidth = the page width " +
            "inside the margins.\n";

        // The rest of the instructions, after the look's HOUSE STYLE block (InstructionsFor).
        private const string DesignerInstructions =
            "DESIGN TEMPLATE (only when the input names one - it is the SECOND picture, a page of a report someone likes): make this report LOOK like it, with the " +
            "operations below, instead of the house style's colour and font. Copy: the font family (op font; the closest of Tahoma, Segoe UI, Calibri, Arial, Verdana " +
            "unless the template clearly uses another common font); its colours, read as #RRGGBB from the picture; a coloured band across the top of the page behind " +
            "the title and header details (op bar with the ids of this report's top-band items - title, company name, dates, page number - and colour = their text " +
            "colour, e.g. #FFFFFF); the bar behind the column titles and its text colour; row lines or stripes and their colours; how totals look (op totalBand, bold, " +
            "colour); borders and separator lines; bold, sizes and alignment; the general spacing. The rest of the house style rules still apply (the logo rule too). " +
            "Its SUMMARY BOXES and PILLS are copied with this report's own content: op summaryBoxes with this report's grand totals (it has none: say so); when the " +
            "template shows short codes as coloured tags (like IMP/EXP), op pills on EVERY column of this report that holds short codes - one whose title lists its " +
            "codes, like \"Type (ND/OT/RD/PH/TO)\" or \"(P for Payment; D for Deduction)\" - whatever the codes mean, one distinct colour per code; and when it " +
            "colours a value by limits (a margin), op pills only on a column that means the same, with the template's limits (its legend, e.g. \">=40% Good\"). " +
            "Otherwise copy only the LOOK: never the template's words, data or numbers, and never sections this report does not have (legends, extra columns) - " +
            "ALWAYS add one plain line to the summary naming each thing the template has that could not be copied for that reason (colours by limits on a column " +
            "this report lacks, a legend), e.g. \"The template's margin colours were not copied: this report has no margin column.\". This is not a " +
            "refusal: refusal stays null unless the user's own request needs more than look and layout.\n" +
            "USER'S SCREENSHOT (only when the input names one - it is the LAST picture): a picture the user took of this report, maybe printed with their REAL " +
            "data (longer names, bigger numbers than the made-up values in the first picture), maybe a PDF page, maybe with their own marks (circles, arrows, " +
            "crosses, highlights). Find in it what the request says is wrong - or, when the request is vague (\"fix this\"), what the marks point at - match it to " +
            "the outline's items, and fix it with the operations, in the outline's coordinates (the screenshot's scale differs). Text cut off or wrapping with " +
            "real data: widen that item (resize) and move or narrow its neighbours, or let a title use two lines in a taller box; make text smaller only " +
            "a little (never below 7 pt unless the report already uses smaller text there); never let items overlap. Its marks are " +
            "the user's, not part of the report. If what is wrong is the data itself (a wrong number or text), it cannot be fixed here: say so in refusal.\n" +
            "FOLLOW-UP REQUESTS: start from the current operations and change only what the request needs; keep everything else. " +
            "Return the COMPLETE new list (the program does not merge lists).\n" +
            "OPERATIONS (every field is present in every operation; use null for fields an operation does not use; ids are outline ids):\n" +
            "- font {font}: every item's font family; sizes are adjusted so text still fits. font null = the settings font.\n" +
            "- style {ids, size (pt), bold, italic, colour, background (#RRGGBB, or none = see-through), align (left|center|right), valign (top|middle|bottom: " +
            "where the text sits up and down in its box), borders (none|bottom|all), borderColour}: null = keep. LINES: an item's borders in " +
            "the outline are the lines printed round it; bordersFrom says they come from its table, row or style, not from the item itself " +
            "(a value box in a bordered table prints the table's lines) - a style op with borders on the item overrides them, or set borders on " +
            "that table or row. A bar clears the lines of the items it covers, so give the other items of the same table or box the same " +
            "treatment: never leave some in the original's heavy lines while their neighbours are cleared. The items of one block (the labels " +
            "and values of a details box, the cells of a row) get one kind of line: none, thin light lines, light boxes round the values, a line " +
            "under each value, or one light band behind the whole block.\n" +
            "- move {ids, x, y}: new position inside the item's band; null = keep that coordinate.\n" +
            "- resize {ids, w, h}. TABLE COLUMNS (cells): a row keeps its width and its cells sit side by side, so a cell is never moved (its place " +
            "follows the widths of the cells before it) - to widen a column, resize it AND resize a column of the same row with clearly spare room " +
            "narrower by the same amount; the columns in between shift by themselves. Give the matching cells of the column titles' row and the " +
            "values' row the same widths.\n" +
            "- alignTops {ids, y} and alignLefts {ids, x}: y or x null = the smallest of the items.\n" +
            "- bandHeight {band, h}: never smaller than its lowest item.\n" +
            "- bar and totalBand {ids, background, colour}: a filled box behind those items (one band): across the page for items in the band, across the " +
            "table cell or box for items inside one (a cell or box they fill is coloured itself; table cells given as ids are coloured); colour = their " +
            "text colour or null.\n" +
            "- line {band, x, y, w, colour, thickness}: a decorative line (thickness 1-4).\n" +
            "- logo: the settings logo at the top left; the top band grows to make room.\n" +
            "- rowLines {colour} and rowStripes {background}: for the list rows of the detail band.\n" +
            "- recolourLines {colour}: every existing line.\n" +
            "- summaryBoxes {ids, labels, background, colour}: a row of summary boxes across the top of page 1 (printed once, between the title and the column titles), " +
            "each showing one of the report's GRAND totals (items with total = Report) - the real total when it prints. ids = those totals, in the order of their " +
            "columns, at most 5: ONE BOX PER GRAND TOTAL; with more than 5, pick the 5 that matter most (overall totals first, then the biggest amounts) and name the " +
            "others in the summary as left out. labels = one short caption per box using only words already in the report (null = the column title over each total, " +
            "usually right; give your own when column titles repeat, e.g. several \"Total Amount($)\"). background = the boxes' fill and colour = their numbers' colour " +
            "(null = from the main colour). Only when the user asks for summary boxes (a dashboard, KPI or total boxes) or the design template has them. A report " +
            "with no grand totals gets none: say so in the summary - never add or invent a total.\n" +
            "- pills {ids, rules, otherwise}: the values of a list column drawn on small coloured rounded tags, each row's colour picked by its own value (one pills " +
            "op per column, with that column's own values and limits): rules = " +
            "[{value, atLeast, below, colour}] tried in order - value = an exact text (\"OT\", \"P\"), or atLeast and/or below = number limits in the values' own " +
            "units (40 for 40%); colour = green, amber, red, blue, orange, purple, teal or grey; otherwise = the colour when no rule matches (null = grey). The program " +
            "centres and bolds the values: centre their column title too. Only when the user asks (tags, pills, traffic lights, colour by value) or the design " +
            "template shows them. The values and limits come ONLY from the user's words, the design template (its legend) or the column title itself (e.g. \"Type " +
            "(ND/OT/RD/PH/TO)\" lists the codes) - NEVER guess a limit. Missing: add no pills, and end the summary with one line asking the user for them (e.g. " +
            "\"Which NPL Days count as high?\"). For codes you may pick distinct colours yourself (e.g. P green, D red).\n" +
            "- userStyle {ids, size, bold, italic, colour, background, align, valign, borders, borderColour}: changes THE USER made on the picture themselves. Like " +
            "style, but applied after the bars and bands, so they win. Keep every userStyle operation as it is unless the request changes the same thing on those " +
            "items - then change or drop that field of it. Use style, never userStyle, for your own changes.\n" +
            "A move or resize that makes two items overlap is put back. To make room, move the neighbours too or change the band height.\n" +
            "REFUSE when the request needs more than look and layout: adding or removing a field or column, changing the words of a caption or title, the data, adding " +
            "a total the report does not have (summary boxes with its own grand totals are fine), sorting, filters, calculations, the report's inputs or parameters, " +
            "its code, or the page size or orientation. Then set refusal to one or two plain sentences " +
            "saying what cannot be done and why (it would change what the report shows), and return the current operations unchanged. If only part of a request " +
            "cannot be done, do the rest and refuse only that part. Otherwise refusal is null.\n" +
            "MAIN COLOUR: mainColour is null, unless the request changes the main colour of the WHOLE report (\"use green\", \"make it maroon\", \"change the " +
            "colour to teal\"): then it is the new main colour you used, as #RRGGBB. A new colour for one part only (\"make the title red\") is not one.\n" +
            "TABLE CHANGED: tableChanged is true only when the request asks to change the look of the list's table - its column titles' bar or " +
            "colour, the lines or stripes between its rows, its borders, its font or text size - or the look of the WHOLE report (another look, " +
            "the house style again, a new main colour). A request about anything else (the title, a box, a chart, a heading, spacing) is false.\n" +
            "SUMMARY: 1-4 short plain-English lines saying what changed, for a non-technical user: no ids, no coordinates, no colour codes (say blue, light grey).";

        // ------------------------------------------------------------------------------------------------ the chat card

        // A version's card, as the approved chat simulation draws it: the check line, then the file name and size, a
        // "Version N | Before: ..." switch over the picture (click = enlarge), Download .repx and Side by side. The
        // buttons work through chat.js (installReportCard); without it the picture and the download still work.
        // A report made from data (built.Records >= 0, 18-Nov-2026) shows its real rows: the card says how many instead of
        // "made-up values" and adds a PDF of the whole report. Its first version has nothing before it: no Before switch and no
        // Side by side - only the "Version 1" badge, and the Side by side button stays in the page hidden, where chat.js puts
        // "Edit or ask on the picture" (it looks for both).
        private static string CardHtml(string name, int v, Built built, byte[] beforePng, string beforeLabel, string checkedLine, string look = null, string note = null,
                                       string subsNote = null, ReportVersion recipeOf = null)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            string file = stem + "_v" + v + ".repx";
            string nowLabel = "Version " + v;
            string oldLabel = "Before: " + beforeLabel;
            bool hasBefore = beforePng != null;
            // a report made from data carries its plan in its download (ReportRecipe, 23-Nov-2026): uploaded again, it works
            // like "Change it in AI Pal"
            byte[] download = recipeOf != null && recipeOf.FromData && recipeOf.Made != null ? ReportRecipe.Embed(built.Repx, recipeOf.Made, recipeOf.Look) : built.Repx;
            long kb = Math.Max(1, (long)Math.Round(download.Length / 1024.0));
            byte[] pdf = null;
            if (built.Records >= 0)
            {
                try { pdf = ReportDesigner.OwnDataPdf(built.Repx); }
                catch (Exception ex) { PluginLogs.Write("[Report] \"" + name + "\" v" + v + " PDF not made: " + ex.Message); }
                if (pdf != null && pdf.Length > MaxPdfInCard)
                {
                    PluginLogs.Write("[Report] \"" + name + "\" v" + v + " PDF of " + pdf.Length / 1024 + "KB left off the card (too big for the chat)");
                    pdf = null;
                }
            }
            var sb = new StringBuilder();
            // In a batch's grid (checkedLine null) one check line over the grid stands for every card.
            sb.Append("<div class=\"aipal-rpt\" data-aipal-rpt=\"").Append(Enc(name + " version " + v)).Append("\" style=\"margin-top:").Append(checkedLine == null && hasBefore ? "0" : "10px").Append(";\">");
            if (checkedLine != null)
            {
                sb.Append("<p style=\"display:flex;align-items:flex-start;gap:6px;font-size:.9em;color:#22412F;margin:0 0 10px;\">")
                  .Append(IconCheck).Append("<span>").Append(Enc(checkedLine)).Append("</span></p>");
            }
            sb.Append("<div style=\"background:#fff;border:1px solid #E2E2E2;border-radius:10px;padding:10px;display:grid;gap:8px;width:min(100%,480px);box-sizing:border-box;color:#24212B;\">");
            sb.Append("<div style=\"display:flex;align-items:baseline;justify-content:space-between;gap:8px;flex-wrap:wrap;\">")
              .Append("<span style=\"display:flex;align-items:center;gap:6px;font-size:.9em;font-weight:500;\">").Append(IconDoc).Append(Enc(file)).Append("</span>")
              .Append("<span style=\"font-size:.78em;color:#777;font-variant-numeric:tabular-nums;\">").Append(kb).Append(" KB · page 1 of ").Append(built.Pages)
              .Append(built.Records >= 0 ? " · " + built.Records.ToString("N0") + (built.Records == 1 ? " record" : " records") : " · made-up values")
              .Append("</span></div>");
            // The preset look it was made in (versions made before the looks, and a design template's, say nothing here), and
            // how it was made when the user changed it on the picture ("Look: Classic · changed on the picture").
            if (ReportLooks.Normalise(look) != null || !string.IsNullOrEmpty(note))
            {
                sb.Append("<div style=\"display:flex;align-items:center;gap:6px;font-size:.82em;color:#555;\">").Append(IconLook).Append("<span>");
                if (ReportLooks.Normalise(look) != null) sb.Append("Look: <b>").Append(Enc(ReportLooks.Name(look))).Append("</b>").Append(string.IsNullOrEmpty(note) ? "" : " · ");
                if (!string.IsNullOrEmpty(note)) sb.Append(Enc(note));
                sb.Append("</span></div>");
            }
            sb.Append("<div class=\"aipal-rpt-cmp\" role=\"group\" aria-label=\"Which version to show\" style=\"display:inline-flex;justify-self:start;border:1px solid #D1D1D1;border-radius:6px;overflow:hidden;background:#fff;\">")
              .Append("<button type=\"button\" data-aipal-rpt-cmp=\"new\" aria-pressed=\"true\" style=\"").Append(CmpButton).Append(CmpOn).Append("\">").Append(Enc(nowLabel)).Append("</button>");
            if (hasBefore)
            {
                sb.Append("<button type=\"button\" data-aipal-rpt-cmp=\"old\" aria-pressed=\"false\" style=\"").Append(CmpButton).Append(CmpOff).Append("border-left:1px solid #D1D1D1;\">")
                  .Append(Enc(oldLabel)).Append("</button>");
            }
            sb.Append("</div>");
            sb.Append("<button type=\"button\" class=\"aipal-rpt-pic\" title=\"Click to enlarge\" style=\"border:1px solid #E6E6E6;border-radius:4px;padding:0;margin:0;background:#fff;cursor:zoom-in;display:block;overflow:hidden;width:100%;\">")
              .Append("<img data-aipal-rpt-img=\"new\" data-label=\"").Append(Enc(nowLabel)).Append("\" alt=\"").Append(Enc(nowLabel + " of " + stem))
              .Append("\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(built.Png)).Append("\" style=\"display:block;width:100%;height:auto;\" />");
            if (hasBefore)
            {
                sb.Append("<img data-aipal-rpt-img=\"old\" data-label=\"").Append(Enc(oldLabel)).Append("\" alt=\"").Append(Enc(oldLabel))
                  .Append("\" hidden src=\"data:image/png;base64,").Append(Convert.ToBase64String(beforePng)).Append("\" style=\"display:none;width:100%;height:auto;\" />");
            }
            sb.Append("</button>");
            // under the picture: what in it isn't restyled yet (17-Nov-2026, the user: the first picture's Company Objectives
            // parts "still look weird" - they are sub-reports, restyled only after "Yes, restyle them too")
            if (!string.IsNullOrEmpty(subsNote))
            {
                sb.Append("<div class=\"aipal-rpt-subs-note\" style=\"font-size:.82em;line-height:1.4;color:#6B4A00;background:#FFF6DD;border:1px solid #F1DFA8;border-radius:6px;padding:6px 8px;\">")
                  .Append(Enc(subsNote)).Append("</div>");
            }
            sb.Append("<div style=\"display:flex;gap:8px;flex-wrap:wrap;\">");
            if (pdf != null)
            {
                sb.Append("<a class=\"aipal-rpt-dl\" download=\"").Append(Enc(stem + "_v" + v + ".pdf")).Append("\" href=\"data:application/pdf;base64,").Append(Convert.ToBase64String(pdf))
                  .Append("\" style=\"").Append(ActionButton).Append("background:#fff;color:#24212B;border:1px solid #D1D1D1;text-decoration:none;\">").Append(IconDown).Append("Download PDF</a>");
            }
            // a report from the Adhoc Query that remembers its saved query (2-Dec-2026, the user's "same rule"): its .repx is a
            // REPORT TEMPLATE - chat.js sends this file (kept hidden in the card) to AIPAL_QUERY_REPORT.TemplateFromReport, which
            // gives the template back; older reports keep their plain download
            bool fromQuery = recipeOf != null && recipeOf.FromData && recipeOf.Made != null &&
                             !string.IsNullOrEmpty((string)recipeOf.Made["query"]) && !string.IsNullOrEmpty((string)recipeOf.Made["run"]);
            if (fromQuery)
                sb.Append("<a class=\"aipal-rpt-src\" hidden data-name=\"").Append(Enc(file)).Append("\" href=\"data:application/octet-stream;base64,").Append(Convert.ToBase64String(download))
                  .Append("\" style=\"display:none;\"></a>")
                  .Append("<button type=\"button\" class=\"aipal-rpt-qtpl\" title=\"No data inside: an admin puts it in the Reports folder and sets it up, then MecWise's report screen prints it with fresh data\" style=\"")
                  .Append(ActionButton).Append("background:#0078D4;color:#fff;border:1px solid #0078D4;\">").Append(IconDown).Append("Report template (.repx)</button>");
            else
                sb.Append("<a class=\"aipal-rpt-dl\" download=\"").Append(Enc(file)).Append("\" href=\"data:application/octet-stream;base64,").Append(Convert.ToBase64String(download))
                  .Append("\" style=\"").Append(ActionButton).Append("background:#0078D4;color:#fff;border:1px solid #0078D4;text-decoration:none;\">").Append(IconDown).Append("Download .repx</a>");
            sb.Append("<button type=\"button\" class=\"aipal-rpt-side\"").Append(hasBefore ? "" : " hidden").Append(" style=\"").Append(ActionButton)
              .Append("background:#fff;color:#24212B;border:1px solid #D1D1D1;").Append(hasBefore ? "" : "display:none;").Append("\">")
              .Append(IconSide).Append("Side by side</button></div>");
            sb.Append("</div></div><!--aipal-rpt-end-->");
            return sb.ToString();
        }

        // The card under the reply that started a design template: its page (click = enlarge), its name, how to stop it,
        // and Save as house style - chat.js asks first, then saves it through the chat page (ChatAgent.razor
        // SaveDesignTemplate -> Agent/SaveReportTemplate).
        private static string TemplateCardHtml(DesignTemplate t)
        {
            byte[] small = ReportDesigner.ToJpeg(t.Jpeg, 900);
            var sb = new StringBuilder();
            sb.Append("<div class=\"aipal-rpt aipal-rpt-tpl\" data-aipal-rpt=\"").Append(Enc("design template " + t.Name)).Append("\" data-aipal-tpl=\"").Append(Enc(t.Name))
              .Append("\" data-aipal-tpl-hash=\"").Append(Enc(t.Hash ?? "")).Append("\" style=\"margin-top:10px;\">");
            sb.Append("<div style=\"background:#fff;border:1px solid #E2E2E2;border-radius:10px;padding:10px;display:flex;gap:12px;align-items:flex-start;width:min(100%,480px);box-sizing:border-box;color:#24212B;\">");
            sb.Append("<button type=\"button\" class=\"aipal-rpt-pic\" title=\"Click to enlarge\" style=\"border:1px solid #E6E6E6;border-radius:4px;padding:0;margin:0;background:#fff;cursor:zoom-in;display:block;overflow:hidden;width:120px;flex:none;\">")
              .Append("<img data-aipal-rpt-img=\"new\" data-label=\"").Append(Enc("Design template: " + t.Name)).Append("\" alt=\"").Append(Enc("Design template " + t.Name))
              .Append("\" src=\"data:image/jpeg;base64,").Append(Convert.ToBase64String(small)).Append("\" style=\"display:block;width:100%;height:auto;\" /></button>");
            sb.Append("<div style=\"display:grid;gap:6px;font-size:.88em;min-width:0;\">")
              .Append("<span style=\"font-weight:600;\">Design template: ").Append(Enc(t.Name)).Append("</span>")
              .Append("<span style=\"color:#555;\">Its look is copied onto the reports in this chat. Say \"stop using the template\" to go back to the house style.</span>")
              .Append("<span><button type=\"button\" data-aipal-tpl-save style=\"").Append(ActionButton).Append("background:#fff;color:#24212B;border:1px solid #D1D1D1;\">Save as house style</button></span>")
              .Append("<span data-aipal-tpl-confirm hidden style=\"display:none;gap:6px;align-items:center;flex-wrap:wrap;\"><span>This changes the house style for everyone who uses this agent.</span>")
              .Append("<button type=\"button\" data-aipal-tpl-yes style=\"").Append(ActionButton).Append("background:#0078D4;color:#fff;border:1px solid #0078D4;\">Save</button>")
              .Append("<button type=\"button\" data-aipal-tpl-no style=\"").Append(ActionButton).Append("background:#fff;color:#24212B;border:1px solid #D1D1D1;\">Cancel</button></span>")
              .Append("<span data-aipal-tpl-msg style=\"color:#22412F;\"></span>")
              .Append("</div></div></div><!--aipal-rpt-end-->");
            return sb.ToString();
        }

        // The one line over reports made with a design template.
        private static string TemplateNoteHtml(DesignTemplate t)
        {
            string text = t.Saved
                ? "Design copied from " + t.Name + ", the agent's house style template."
                : "Made with the design template from " + t.Name + ". Say \"stop using the template\" to go back to the house style.";
            return "<p class=\"aipal-rpt-tplnote\" style=\"font-size:.85em;color:#555;margin:10px 0 6px;\">" + Enc(text) + "</p>";
        }

        // The red box under a reply when the request needs more than look and layout.
        private static string RefusalHtml(string reason)
        {
            return "<div class=\"aipal-rpt\" data-aipal-rpt=\"" + Enc("refused: " + OneLine(reason, 200)) + "\" style=\"margin-top:10px;\">" +
                   "<p style=\"background:#FBEDEC;border:1px solid #F0C9C5;color:#8A2F2A;border-radius:8px;padding:8px 10px;margin:0;font-size:.95em;\">" +
                   Enc(reason) + "</p></div><!--aipal-rpt-end-->";
        }

        // The card carries its files in the reply itself: a bigger PDF is left off (the .repx is always there).
        private const int MaxPdfInCard = 6 * 1024 * 1024;
        private const string CmpButton = "font-size:.8em;padding:4px 10px;border:0;margin:0;line-height:1.4;cursor:pointer;font-family:inherit;";
        private const string CmpOn = "background:#0078D4;color:#fff;";
        private const string CmpOff = "background:#fff;color:#444;";
        private const string ActionButton = "height:32px;padding:0 12px;margin:0;border-radius:4px;display:inline-flex;align-items:center;gap:6px;font-size:.88em;line-height:1;cursor:pointer;font-family:inherit;box-sizing:border-box;";
        private const string IconDoc = "<svg width=\"16\" height=\"16\" viewBox=\"0 0 16 16\" aria-hidden=\"true\" style=\"flex-shrink:0;\"><path d=\"M4 1.5h5l3 3v10H4zM9 1.5v3h3\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.3\" stroke-linejoin=\"round\"/></svg>";
        private const string IconCheck = "<svg width=\"12\" height=\"12\" viewBox=\"0 0 16 16\" aria-hidden=\"true\" style=\"flex-shrink:0;margin-top:3px;\"><path d=\"M3 8.5l3 3 7-7\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>";
        private const string IconLook = "<svg width=\"14\" height=\"14\" viewBox=\"0 0 16 16\" aria-hidden=\"true\" style=\"flex-shrink:0;\"><rect x=\"1.5\" y=\"1.5\" width=\"13\" height=\"13\" rx=\"2\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.3\"/><path d=\"M1.5 5.5h13\" stroke=\"currentColor\" stroke-width=\"2.2\"/><path d=\"M4 9h8M4 12h5\" stroke=\"currentColor\" stroke-width=\"1.2\" stroke-linecap=\"round\"/></svg>";
        private const string IconDown = "<svg width=\"16\" height=\"16\" viewBox=\"0 0 16 16\" aria-hidden=\"true\" style=\"flex-shrink:0;\"><path d=\"M8 2.5v8M4.5 7 8 10.5 11.5 7M2.5 13.5h11\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.6\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>";
        private const string IconSide = "<svg width=\"16\" height=\"16\" viewBox=\"0 0 16 16\" aria-hidden=\"true\" style=\"flex-shrink:0;\"><rect x=\"1.5\" y=\"2.5\" width=\"5.5\" height=\"11\" rx=\"1\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.4\"/><rect x=\"9\" y=\"2.5\" width=\"5.5\" height=\"11\" rx=\"1\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.4\"/></svg>";

        // ------------------------------------------------------------------------------------------------ helpers

        private static string CleanName(string name)
        {
            string n = (name ?? "").Trim().Trim('"', '\'').Trim();
            try { return Path.GetFileName(n) ?? ""; } catch (ArgumentException) { return n; }
        }

        // The site names its sub-reports "Sub..." / "sub..." or "...-Sub12-...".
        private static bool IsSubReport(string name)
        {
            return Regex.IsMatch(Path.GetFileNameWithoutExtension(CleanName(name)) ?? "", @"(^|[-_.\s])sub", RegexOptions.IgnoreCase);
        }

        // Report names match without case or the .repx ending ("AD_EMPE_BANK" = "ad_empe_bank.repx").
        private static string Key(string name)
        {
            string n = CleanName(name);
            if (n.EndsWith(".repx", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 5);
            return n.ToUpperInvariant();
        }

        private static string Enc(string s) { return WebUtility.HtmlEncode(s ?? ""); }

        private static string OneLine(string s, int max)
        {
            s = Regex.Replace(s ?? "", @"\s+", " ").Trim();
            return s.Length > max ? s.Substring(0, max) + "…" : s;
        }
    }
}

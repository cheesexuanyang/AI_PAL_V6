using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MecWise.Blazor.Api.Services.Inspect;
using Microsoft.SemanticKernel;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    /// <summary>
    /// The INSPECT skill: look at the photo the user uploaded, report findings in the shape the
    /// admin defined on the row, and hand the chat an annotated image + table + JSON.
    /// </summary>
    /// <remarks>
    /// Shape of the turn:
    ///   1. The model calls InspectImage(taskName) - intent-triggered, like FillFormFromDocument,
    ///      so one agent can carry several inspection tasks and the user says which.
    ///   2. The plugin runs the vision model with a STRICT JSON schema built from the row's fields,
    ///      on a gridded copy of the photo (see InspectImaging for why the grid).
    ///   3. It draws the boxes on the clean photo and renders the result panel, kept on the instance.
    ///   4. The MODEL only receives a compact text summary to write its sentence from. The service
    ///      appends the panel under the reply afterwards - the image never travels through the
    ///      model's own output, where a base64 string would be mangled or truncated.
    ///
    /// The photo comes from this turn's upload when there is one; otherwise from the newest image
    /// filed on the conversation (the loader is supplied by AgentService, which knows the folder).
    /// </remarks>
    public class InspectPlugin
    {
        private readonly List<InspectTask> _tasks;
        private readonly InspectImageSource _image;
        private readonly Func<InspectImageSource> _imageLoader;
        private readonly string _endpoint;
        private readonly string _apiKey;
        private readonly string _deployment;
        // The review hand-off (1-Oct-2026): which conversation the waiting package belongs to, and
        // what files it on the Inspection Review screen once the user says yes. Null = not offered.
        private readonly string _conversationKey;
        private readonly Func<InspectReviewPackage, InspectReviewSaved> _reviewSaver;

        // Sizes: the model's copy is capped so the grid labels stay legible and the token cost
        // stays flat; the user's copy is capped so the reply (and the stored message) stays small.
        private const int ModelImageMaxEdge = 1600;
        private const int DisplayImageMaxEdge = 1280;
        private const int MaxFindingsForModelSummary = 12;
        // How many times the model is asked per photo; findings must appear in at least 2 runs to be kept.
        private const int ConsensusRuns = 3;
        /// <summary>
        /// What the trained model can actually report, for the wording of the choice and the warning.
        /// Kept here rather than read from the service so the question can be asked before the first
        /// call; the service states its own classes back in every answer, and those are what the
        /// panel shows.
        /// </summary>
        private static readonly string[] YoloClasses = { "mosaic", "yellowing", "pest damage" };
        // Crop column: 96px at q78 measured ~4.7KB each on a real frame, so even a 90-finding frame
        // costs about 420KB - the annotated photo in the same panel is bigger. Drawn at 48px, so the
        // picture stays sharp on a high-DPI screen.
        private const int ThumbnailPx = 96;
        private const int ThumbnailQuality = 78;
        /// <summary>
        /// A ceiling for a pathological frame, not a display choice: every finding in the table gets
        /// a crop. The low-confidence rows are the ones the picture is most needed for - whether a
        /// 0.21 detection is a real symptom or a plant tag is exactly what the eye settles - so
        /// cropping only the confident ones would drop the column where it earns its place.
        /// </summary>
        private const int MaxThumbnails = 300;

        /// <summary>The HTML panel for the chat, set once an inspection has run this turn.</summary>
        public string RenderedHtml { get; private set; }

        public InspectPlugin(List<InspectTask> tasks, InspectImageSource image, Func<InspectImageSource> imageLoader,
                             string apiKey, string endpoint, string deploymentName,
                             string conversationKey = null, Func<InspectReviewPackage, InspectReviewSaved> reviewSaver = null)
        {
            _tasks = tasks ?? new List<InspectTask>();
            _image = image;
            _imageLoader = imageLoader;
            _apiKey = apiKey;
            _endpoint = endpoint;
            _deployment = deploymentName;
            _conversationKey = conversationKey;
            _reviewSaver = reviewSaver;
        }

        /// <summary>The system instruction that tells the model when and how to use this skill.</summary>
        public string BuildInstruction()
        {
            var sb = new StringBuilder();
            sb.Append("IMAGE INSPECTION SKILL. This agent can inspect a photo the user uploads and report findings in a fixed shape. ");
            sb.Append("Inspection tasks available (call InspectImage with the task name exactly as written):\n");
            foreach (var t in _tasks)
            {
                sb.Append("- \"").Append(t.Name).Append("\": ").Append(OneLine(t.LookFor, 220)).Append('\n');
            }
            sb.Append("RULES: ");
            sb.Append("When the user uploads a photo and asks to check, inspect, analyse, look at or assess it - or when the message is only the upload itself - call InspectImage. ");
            if (_tasks.Count == 1)
            {
                sb.Append("There is one task, so use it without asking. ");
            }
            else
            {
                sb.Append("If the message makes clear which task applies, use that one; otherwise ask the user which task to run, listing the task names. ");
            }
            sb.Append("Pass mode=\"pieces\" ONLY when the user explicitly asks to inspect the photo in pieces / piece by piece / zoomed in on every part of the photo; the photo is then cut into pieces and each piece inspected at full resolution, which costs several times more. ");
            sb.Append("Asking for a detailed reply, a thorough report or a careful look does NOT mean pieces - leave mode empty then. ");
            // Two ways of looking at the photo, and the user chooses. The trained model cannot
            // answer the row's full field list, so the choice is put to them BEFORE it runs rather
            // than explained afterwards, when a short findings list would read as "nothing else
            // is wrong" instead of "nothing else was looked for".
            sb.Append("TWO INSPECTION METHODS ARE AVAILABLE: the vision model (the default, which follows this agent's configured fields) and a trained detection model (mode=\"yolo\"), which runs locally but only finds ")
              .Append(string.Join(", ", YoloClasses))
              .Append(" and does not judge severity itself. ");
            if (InspectVerifier.Enabled)
            {
                double trust = InspectVerifier.TrustYoloSetting;
                if (trust <= 1)
                {
                    sb.Append("Findings it is at least ").Append((trust * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture))
                      .Append("% sure of are accepted as found; the rest are double-checked by two other vision models (Qwen and GPT, with a text model reading their notes), which can take a few minutes. ");
                }
                else
                {
                    sb.Append("Its findings are then double-checked by two other vision models (Qwen and GPT, with a text model reading their notes), which can take a few minutes. ");
                }
            }
            sb.Append("When the user uploads a photo without saying which method to use, ASK THEM which to use before calling the tool, in one short question, and say plainly that the trained model finds only those issues and no severity. ");
            sb.Append("If they choose it, pass mode=\"yolo\". If they ask for the usual/LLM/vision inspection, or tell you to just get on with it, leave mode empty. Do not ask twice in the same conversation - once they have chosen, keep using that choice unless they say otherwise. ");
            if (_reviewSaver != null)
            {
                // Asked AFTER the result, not before (the user's choice, 1-Oct-2026): the result is
                // shown first, then one question, and nothing is saved without a yes.
                sb.Append("REVIEW HAND-OFF: after a trained-model inspection, the tool's summary says how many spots need a person. ");
                sb.Append("If it says some do, end your reply with ONE short question: whether to send those spots to the Inspection Review screen. ");
                sb.Append("When the user agrees (yes, send it, send them for review), call SendToReview and tell them the record number it returns. ");
                sb.Append("If the user asked up front for the photo to be inspected AND sent for review, call InspectImage with mode=\"yolo\" and then SendToReview in the same turn, without asking. ");
                sb.Append("Never call SendToReview without the user's agreement or request. ");
            }
            sb.Append("After the tool returns, write a short natural reply (2-4 sentences): what was found, what matters most, and any caution the tool reported. ");
            sb.Append("Do NOT list every finding, do NOT reproduce the table or the JSON, and do NOT describe box coordinates - the annotated image, the findings table and the JSON are shown to the user automatically beneath your reply. ");
            sb.Append("Never invent findings and never claim something was inspected when the tool was not called or reported an error. ");
            sb.Append("If the tool reports that no photo is available, ask the user to upload one.");
            if (_image != null && !string.IsNullOrWhiteSpace(_image.Name))
            {
                sb.Append(" The user uploaded the photo \"").Append(_image.Name).Append("\" WITH this message.");
            }
            return sb.ToString();
        }

        [KernelFunction]
        [Description("Inspect the photo the user uploaded (this message's upload, or the most recent one in this conversation) using one of the agent's inspection tasks. Returns a short text summary of the findings; the annotated image, table and JSON are shown to the user automatically. taskName must be one of the task names listed in the instructions.")]
        public async Task<string> InspectImage(
            [Description("The inspection task to run - one of the task names listed in the instructions. May be left empty when the agent has only one task.")] string taskName,
            [Description("Leave empty normally. Set to \"pieces\" ONLY when the user explicitly asks to inspect the photo in pieces / piece by piece / zoomed in on every part: the photo is then cut into pieces and each piece inspected at full resolution, which costs several times more. A request for a detailed reply is NOT a request for pieces. Set to \"yolo\" when the user chose the trained detection model: it finds only its own trained issues and does not judge severity itself.")] string mode = null)
        {
            // First line of the turn: what the model actually passed. When an inspection appears to
            // do nothing, the question is almost always whether this was reached at all and with
            // what mode - a missing line here means the model never called the tool.
            PluginLogs.Write("[Inspect] CALLED taskName=\"" + (taskName ?? "") + "\" mode=\"" + (mode ?? "") + "\"" +
                             (_image != null && _image.Bytes != null ? "  upload=" + (_image.Bytes.Length / 1024) + "KB" : "  no upload this turn"));

            InspectTask task = PickTask(taskName);
            if (task == null)
            {
                return "ERROR: unknown inspection task \"" + (taskName ?? "") + "\". Available tasks: " +
                       string.Join(", ", _tasks.Select(t => "\"" + t.Name + "\"")) + ". Ask the user which one to run.";
            }

            InspectImageSource source = _image;
            if (source == null || source.Bytes == null || source.Bytes.Length == 0)
            {
                try { source = _imageLoader?.Invoke(); } catch (Exception ex) { PluginLogs.Write("[Inspect] image loader failed: " + ex.Message); }
            }
            if (source == null || source.Bytes == null || source.Bytes.Length == 0)
            {
                return "ERROR: no photo is available in this conversation. Ask the user to upload the photo to inspect.";
            }

            var swAll = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                JObject schema = task.BuildStrictSchema();
                string instructions = BuildModelInstructions(task);

                SKBitmap original = InspectImaging.DecodeOriented(source.Bytes);
                try
                {
                    // The vote (7-Sep-2026): the model is random per call, so ask ConsensusRuns times at
                    // once and keep only what at least two runs agree on. See InspectConsensus.
                    // Pieces (10-Sep-2026): on request, cut a big photo up and inspect each piece at full
                    // detail - (pieces x runs) calls instead of (runs). See InspectRunner.
                    var client = new InspectVisionClient();
                    bool wantYolo = WantsYolo(mode);
                    bool wantPieces = !wantYolo && WantsPieces(mode);
                    bool bigEnough = Math.Max(original.Width, original.Height) >= InspectRunner.MinLongEdgeForPieces;
                    PluginLogs.Write("[Inspect] path=" + (wantYolo ? "YOLO" : wantPieces && bigEnough ? "PIECES" : "WHOLE") +
                                     "  image=" + original.Width + "x" + original.Height);
                    InspectRunner.Outcome run = wantYolo
                        ? await InspectRunner.YoloAsync(task, original, source.Name)
                        : wantPieces && bigEnough
                            ? await InspectRunner.PiecesAsync(client, _endpoint, _apiKey, _deployment, task, instructions, schema, SchemaName(task.Name), original, ModelImageMaxEdge, ConsensusRuns)
                            : await InspectRunner.WholeAsync(client, _endpoint, _apiKey, _deployment, task, instructions, schema, SchemaName(task.Name), original, ModelImageMaxEdge, ConsensusRuns);
                    var runs = run.RawRuns;
                    JObject result = run.Result;
                    var findings = result["findings"] as JArray ?? new JArray();
                    string consensusNote = run.Note;
                    string modelNote = null;
                    if (wantYolo && source.WasDownsized)
                    {
                        // The only copy left was the 1024px one, so the detector saw a fraction of the
                        // tiles it needs. Say so: a short list from a degraded photo must not read
                        // like a clean result.
                        consensusNote = (consensusNote ?? "") + " WARNING: the original upload was no longer in memory, so the stored 1024px copy was used - the trained model needs the full-size photo and will have missed findings. Upload the photo again in the same message to get a proper run.";
                        modelNote = "IMPORTANT: this ran on a downsized 1024px copy, not the original photo. The trained model needs full resolution and WILL have missed findings. Tell the user to re-upload the photo and ask for the trained model in the same message.";
                        PluginLogs.Write("[Inspect] WARNING: YOLO ran on a downsized copy (" + original.Width + "x" + original.Height + ")");
                    }
                    else if (wantYolo)
                    {
                        // Said again here, after the run, because the instruction above only asks the
                        // model to warn BEFORE choosing. A finding list that is short because only
                        // three issues were looked for must not read as "everything else is fine".
                        modelNote = "This photo was inspected by the TRAINED DETECTION MODEL, not the vision model. It looks for " +
                                    string.Join(", ", YoloClasses) + " only - it cannot report the other issues this task lists, " +
                                    "and it does not judge severity itself. Tell the user that plainly, so a short list is not read as a clean bill of health.";
                    }
                    else if (wantPieces && !bigEnough)
                    {
                        consensusNote = (consensusNote ?? "") + " The photo is too small to cut into pieces, so it was inspected whole.";
                        modelNote = "The user asked for pieces, but the photo is too small to cut up, so it was inspected whole - say so.";
                    }
                    else if (run.Pieces > 1)
                    {
                        modelNote = "The photo was cut into " + run.Pieces + " pieces and each piece inspected at full resolution, as the user asked.";
                    }

                    // Multi-agent verification (30-Sep-2026): the trained model's findings are cropped
                    // and judged by other vision models, with Hermes deciding. Trained-model path only -
                    // the vision model's own vote already is a second opinion. Never fails the inspection.
                    InspectVerifier.Report verify = null;
                    if (wantYolo && findings.Count > 0 && InspectVerifier.Enabled)
                    {
                        try
                        {
                            verify = await InspectVerifier.VerifyAsync(task, findings, original, _endpoint, _apiKey, _deployment, YoloClasses);
                            if (!string.IsNullOrWhiteSpace(verify.ModelLine)) modelNote = (modelNote ?? "") + " " + verify.ModelLine;
                        }
                        catch (Exception ex)
                        {
                            PluginLogs.Write("[Inspect] double-check FAILED, showing the trained model's result alone: " + ex.GetType().Name + ": " + ex.Message);
                        }
                    }
                    // Review hand-off: the spots a person should look at are kept aside for this
                    // conversation and the model offers to send them to the Inspection Review screen.
                    // Nothing is saved until the user says yes (SendToReview).
                    if (wantYolo)
                    {
                        string offer = await PrepareReviewAsync(task, source, findings, verify, original);
                        if (offer != null) modelNote = (modelNote ?? "") + " " + offer;
                    }
                    var outcome = new InspectVisionClient.Outcome { Result = result, InputTokens = run.InputTokens, OutputTokens = run.OutputTokens, ElapsedMs = run.ElapsedMs };

                    // Two copies of the picture: the marked one is what the chat shows; the clean one
                    // travels hidden so the page's full-size viewer can draw the boxes itself (and hide
                    // all but the one the user clicked). See InspectRenderer / chat.js.
                    string annotatedBase64 = null, cleanBase64 = null;
                    List<InspectBox> boxes;
                    using (SKBitmap forDisplay = InspectImaging.Fit(original, DisplayImageMaxEdge))
                    {
                        boxes = BoxesFrom(task, findings);
                        byte[] clean = InspectImaging.EncodeJpeg(forDisplay, 85);
                        byte[] shown = boxes.Count > 0 ? InspectImaging.WithBoxes(forDisplay, boxes) : clean;
                        annotatedBase64 = Convert.ToBase64String(shown);
                        if (boxes.Count > 0) cleanBase64 = Convert.ToBase64String(clean);
                    }

                    // One small square per finding, cut from the FULL-SIZE photo (not the display
                    // copy - at 1280px a leaf-sized box is a few pixels). Only as many as the table
                    // will show: cropping all 60-90 would add megabytes to a message that only
                    // renders twenty rows.
                    List<string> thumbs = ThumbnailsFor(task, findings, original);

                    RenderedHtml = InspectRenderer.Render(task, source.Name, result, annotatedBase64,
                                                          outcome.InputTokens, outcome.OutputTokens, outcome.ElapsedMs, consensusNote,
                                                          boxes, cleanBase64, thumbs, verify?.PanelLine);

                    PluginLogs.Write($"[Inspect] \"{task.Name}\" on \"{source.Name}\": {findings.Count} findings kept " +
                                     $"({(run.Pieces > 1 ? run.Pieces + " pieces, " : "")}{run.Calls} calls, runs {run.RunCounts}, {run.Dropped} dropped by the vote{(run.Pieces > 1 ? ", " + run.Joined + " joined across pieces" : "")}), model {outcome.ElapsedMs}ms, " +
                                     $"tokens {outcome.InputTokens}/{outcome.OutputTokens}, total {swAll.ElapsedMilliseconds}ms");
                    if (PluginLogs.Enabled)
                    {
                        // The raw answers and the exact instructions, so every chat run doubles as a
                        // measurement: re-score them offline when the merge or the wording changes.
                        PluginLogs.Write("[Inspect] instructions: " + OneLine(instructions, 4000));
                        for (int i = 0; i < runs.Count; i++)
                        {
                            PluginLogs.Write("[Inspect] run " + (i + 1) + ": " + ((runs[i]["findings"] as JArray) ?? new JArray()).ToString(Newtonsoft.Json.Formatting.None));
                        }
                        PluginLogs.Write("[Inspect] kept: " + findings.ToString(Newtonsoft.Json.Formatting.None));
                    }

                    return SummaryForModel(task, source.Name, result, findings, modelNote);
                }
                finally
                {
                    original.Dispose();
                }
            }
            catch (Exception ex)
            {
                PluginLogs.Write($"[Inspect] \"{task.Name}\" FAILED on \"{source.Name}\" after {swAll.ElapsedMilliseconds}ms: {ex.GetType().Name}: {ex.Message}");
                PluginLogs.Write("[Inspect] stack: " + OneLine(ex.ToString(), 2000));
                return "ERROR: the photo could not be inspected (" + ex.Message + "). Tell the user the inspection failed and suggest trying again or uploading a clearer photo.";
            }
        }

        [KernelFunction]
        [Description("Send the spots from this conversation's latest trained-model inspection that need a person to the Inspection Review screen. Call it only after the user agrees to that, or when they asked up front for the photo to be sent for review. Returns the record number to tell the user.")]
        public string SendToReview()
        {
            PluginLogs.Write("[Inspect] SendToReview CALLED");
            if (_reviewSaver == null || string.IsNullOrWhiteSpace(_conversationKey))
            {
                return "ERROR: sending to the Inspection Review screen is not available in this conversation. Tell the user.";
            }
            InspectReviewPackage pkg = InspectReviewStore.Waiting(_conversationKey);
            if (pkg == null)
            {
                return "ERROR: no inspection result is waiting in this conversation (the server may have restarted). Ask the user to run the trained-model inspection again, then send it.";
            }
            if (!string.IsNullOrEmpty(pkg.SentAs))
            {
                return "This inspection was already sent to the Inspection Review screen as record " + pkg.SentAs + ". Tell the user; do not send it again.";
            }
            if (pkg.Items.Count == 0)
            {
                return "Nothing to send: no spot of that inspection needs a person. Tell the user.";
            }

            InspectReviewSaved saved;
            try { saved = _reviewSaver(pkg); }
            catch (Exception ex) { saved = new InspectReviewSaved { Error = ex.Message }; }
            if (saved == null || !string.IsNullOrEmpty(saved.Error) || string.IsNullOrEmpty(saved.RunNo))
            {
                string why = saved?.Error ?? "unknown error";
                PluginLogs.Write("[Inspect] SendToReview FAILED: " + why);
                return "ERROR: the spots could not be sent to the Inspection Review screen (" + why + "). Tell the user it failed and that they can try again.";
            }
            pkg.SentAs = saved.RunNo;
            // Under this turn's panel when the inspection ran in the same turn; on its own otherwise.
            RenderedHtml = (RenderedHtml ?? string.Empty) + InspectRenderer.ReviewLine(saved.RunNo, saved.Cards);
            PluginLogs.Write("[Inspect] SendToReview saved " + saved.RunNo + " with " + saved.Cards + " cards");
            return "Sent to the Inspection Review screen as record " + saved.RunNo + " with " + saved.Cards +
                   " spot(s) for a person to check. Tell the user the record number in one sentence.";
        }

        /// <summary>
        /// Keeps the trained-model inspection aside for the review hand-off and returns what the model
        /// is told about it. Only the findings the double-check sent to a person are packed, each with
        /// a clean crop cut now, while the full-size photo is still in memory.
        /// </summary>
        private async Task<string> PrepareReviewAsync(InspectTask task, InspectImageSource source, JArray findings, InspectVerifier.Report verify, SKBitmap original)
        {
            if (_reviewSaver == null || string.IsNullOrWhiteSpace(_conversationKey))
            {
                return "REVIEW HAND-OFF: not available in this conversation - do not offer it.";
            }
            var pkg = new InspectReviewPackage
            {
                TaskName = task.Name,
                PhotoName = source.Name,
                PhotoBytes = source.Bytes,
                ModelName = await InspectYoloClient.WeightsNameAsync(),
                Summary = verify?.PanelLine,
                Found = findings.Count
            };
            string posField = task.PositionFieldName;
            string labelField = task.FieldNames.FirstOrDefault(n => n != posField && n != InspectTask.ConfidenceField);
            int number = 0;
            foreach (var f in findings.OfType<JObject>())
            {
                number++;
                var dc = f[InspectVerifier.Field] as JObject;
                if (dc?["outcome"]?.ToString() != InspectVerifier.NeedsReview) continue;

                var box = new double[4];
                var arr = posField == null ? null : f[posField] as JArray;
                bool hasBox = arr != null && arr.Count == 4;
                for (int i = 0; hasBox && i < 4; i++)
                {
                    float v;
                    if (TryNum(arr[i], out v)) box[i] = v; else hasBox = false;
                }
                double score;
                if (!double.TryParse(f[InspectTask.ConfidenceField]?.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out score)) score = 0;
                pkg.Items.Add(new InspectReviewItem
                {
                    Number = number,
                    Label = labelField == null ? "" : (f[labelField]?.ToString() ?? ""),
                    Score = score > 1 ? score / 100.0 : score,
                    Box = hasBox ? box.Select(v => (int)Math.Round(v)).ToArray() : null,
                    CropJpeg = hasBox ? InspectImaging.CropPadded(original, box, InspectReviewStore.CropPad, InspectReviewStore.CropMaxPx, InspectReviewStore.CropQuality) : null,
                    Result = InspectReviewStore.ResultNeedsReview,
                    Note = ReviewNote(dc)
                });
            }
            InspectReviewStore.Remember(_conversationKey, pkg);
            PluginLogs.Write("[Inspect] review hand-off ready: " + pkg.Items.Count + " of " + findings.Count + " findings need a person");
            if (pkg.Items.Count == 0)
            {
                return "REVIEW HAND-OFF: no spot needs a person, so there is nothing to send to the Inspection Review screen - do not offer it.";
            }
            return "REVIEW HAND-OFF: " + pkg.Items.Count + (pkg.Items.Count == 1 ? " spot needs" : " spots need") +
                   " a person. End your reply with ONE short question asking whether to send them to the Inspection Review screen; if the user agrees, call SendToReview.";
        }

        /// <summary>What the reviewer reads on the card: Hermes's reason, then each checker's verdict and note.</summary>
        private static string ReviewNote(JObject dc)
        {
            var parts = new List<string>();
            string reason = dc?["hermes"]?["reason"]?.ToString();
            if (!string.IsNullOrWhiteSpace(reason)) parts.Add(reason.Trim());
            foreach (string k in InspectVerifier.CheckerKeys)
            {
                var a = dc?[k] as JObject;
                if (a == null) continue;
                string verdict = a["verdict"]?.ToString();
                if (string.IsNullOrWhiteSpace(verdict) || verdict == InspectVerifier.NotNeeded) continue;
                string line = InspectVerifier.NameOf(k) + ": " + verdict.Replace('_', ' ');
                string issue = a["issue"]?.ToString();
                if (verdict == "diseased" && !string.IsNullOrWhiteSpace(issue)) line += " (" + issue + ")";
                string note = a["note"]?.ToString();
                if (!string.IsNullOrWhiteSpace(note)) line += " - " + note.Trim();
                parts.Add(line);
            }
            return OneLine(string.Join(" | ", parts), 4000);
        }

        // ---- helpers ----

        /// <summary>"pieces" mode is asked for by the model from the user's words; only that word (and its plural) switches it on.</summary>
        private static bool WantsPieces(string mode)
        {
            string m = (mode ?? "").Trim().ToLowerInvariant();
            return m == "pieces" || m == "piece" || m == "in pieces" || m == "piece by piece";
        }

        /// <summary>The trained model instead of the vision model, chosen by the user and passed through by the model.</summary>
        private static bool WantsYolo(string mode)
        {
            string m = (mode ?? "").Trim().ToLowerInvariant();
            return m == "yolo" || m == "trained" || m == "trained model" || m == "detection model" || m == "local";
        }

        private InspectTask PickTask(string taskName)
        {
            string wanted = (taskName ?? "").Trim();
            if (wanted.Length == 0) return _tasks.Count == 1 ? _tasks[0] : null;
            var exact = _tasks.FirstOrDefault(t => string.Equals(t.Name, wanted, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var contains = _tasks.Where(t => t.Name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0
                                          || wanted.IndexOf(t.Name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (contains.Count == 1) return contains[0];
            return _tasks.Count == 1 ? _tasks[0] : null;
        }

        private static string BuildModelInstructions(InspectTask task)
        {
            var sb = new StringBuilder();
            sb.Append("You inspect one image and report findings in the required JSON shape. Task: ").Append(task.LookFor).Append('\n');
            sb.Append("Report each distinct thing you find as one finding. Fill every field for every finding. ");
            sb.Append("If nothing relevant is visible, return an empty findings list and explain in the summary. ");
            sb.Append("Never invent detail that is not visible; when unsure, lower the confidence rather than guessing.\n");
            if (task.HasPosition)
            {
                sb.Append("POSITIONS: the image carries a blue labelled grid. Its labels ARE the coordinates: x0..x900 across, y0..y900 down, on a 0-1000 scale of the image width and height, origin top-left. ");
                sb.Append("Give each finding's box as x1,y1,x2,y2 read off the nearest grid lines, interpolating between them, tightly around the finding. ");
                sb.Append("Never place a box where the grid shows the finding is not. Do not correct for rotation.\n");
            }
            if (task.RawFindingSchema == null && task.Fields.Count > 0)
            {
                sb.Append("FIELDS:\n");
                foreach (var f in task.Fields)
                {
                    sb.Append("- ").Append(f.Name).Append(" (").Append(f.Kind);
                    if (f.Kind == "choice" && f.Choices.Count > 0) sb.Append(": ").Append(string.Join(" | ", f.Choices));
                    sb.Append(")");
                    if (!string.IsNullOrWhiteSpace(f.Description)) sb.Append(": ").Append(OneLine(f.Description, 200));
                    sb.Append('\n');
                }
            }
            sb.Append("- confidence (number): how sure you are about that finding, 0 to 1.");
            return sb.ToString();
        }

        /// <summary>
        /// A small square picture of each finding for the table's crop column, in findings order.
        /// </summary>
        /// <remarks>
        /// Both inspection paths get these. The trained model has the stronger case - it fills a
        /// row that would otherwise be a label, a box and two empty columns - but the vision model's
        /// rows are easier to check with the leaf in front of you too, and one behaviour across both
        /// is less surprising than two.
        ///
        /// Every finding gets one. A 65-finding frame costs around 300KB of base64 - less than the
        /// annotated photo already travelling in the same panel - and the cheap-looking alternative
        /// (crop only the most confident rows) hides the column exactly where it is most useful,
        /// since a confident detection rarely needs checking and a 0.21 one always does.
        /// </remarks>
        private static List<string> ThumbnailsFor(InspectTask task, JArray findings, SKBitmap original)
        {
            string posField = task.PositionFieldName;
            if (posField == null || findings == null || findings.Count == 0) return null;

            var thumbs = new List<string>();
            int n = 0;
            foreach (var f in findings.OfType<JObject>())
            {
                if (++n > MaxThumbnails) break;
                var arr = f[posField] as JArray;
                if (arr == null || arr.Count != 4) { thumbs.Add(null); continue; }
                var b = new double[4];
                bool ok = true;
                for (int i = 0; i < 4; i++)
                {
                    float v;
                    if (!TryNum(arr[i], out v)) { ok = false; break; }
                    b[i] = v;
                }
                if (!ok) { thumbs.Add(null); continue; }
                byte[] jpeg = InspectImaging.CropThumbnail(original, b, ThumbnailPx, ThumbnailQuality);
                thumbs.Add(jpeg == null ? null : Convert.ToBase64String(jpeg));
            }
            return thumbs.Any(t => t != null) ? thumbs : null;
        }

        private static List<InspectBox> BoxesFrom(InspectTask task, JArray findings)
        {
            var boxes = new List<InspectBox>();
            string posField = task.PositionFieldName;
            if (posField == null) return boxes;

            var labelFields = task.FieldNames.Where(n => n != posField).ToList();
            // The row's choice list (first choice field) decides the colour order, so one agent always
            // draws the same label in the same colour. Free-text labels get a stable colour from their text.
            var choices = task.Fields.Where(x => x.Kind == "choice" && x.Choices.Count > 0).Select(x => x.Choices).FirstOrDefault();
            int number = 0;
            foreach (var f in findings.OfType<JObject>())
            {
                number++;   // the table row number, kept in step even when a row has no usable box
                var arr = f[posField] as JArray;
                if (arr == null || arr.Count != 4) continue;
                float x1, y1, x2, y2;
                if (!TryNum(arr[0], out x1) || !TryNum(arr[1], out y1) || !TryNum(arr[2], out x2) || !TryNum(arr[3], out y2)) continue;

                // Label: the row number, then the first two short text/choice values, e.g. "3 · Leaf spot · high".
                var parts = new List<string> { number.ToString() };
                foreach (string n in labelFields)
                {
                    var v = f[n];
                    if (v == null || v.Type == JTokenType.Null || v.Type == JTokenType.Array || v.Type == JTokenType.Object) continue;
                    string s = v.Type == JTokenType.Boolean ? ((bool)v ? n : null) : v.ToString();
                    if (string.IsNullOrWhiteSpace(s) || s.Length > 40) continue;
                    parts.Add(s);
                    if (parts.Count == 3) break;
                }
                double conf;
                bool unsure = double.TryParse(f[InspectTask.ConfidenceField]?.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out conf)
                              && (conf > 1 ? conf / 100.0 : conf) < 0.7;
                boxes.Add(new InspectBox
                {
                    X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                    Number = number,
                    Label = string.Join(" · ", parts),
                    Color = InspectImaging.ColorFor(InspectConsensus.LabelKeyOf(task, f), choices),
                    Dashed = unsure
                });
            }
            return boxes;
        }

        private static string SummaryForModel(InspectTask task, string imageName, JObject result, JArray findings, string note = null)
        {
            var sb = new StringBuilder();
            sb.Append("Inspection \"").Append(task.Name).Append("\" completed on \"").Append(imageName).Append("\". ");
            if (!string.IsNullOrWhiteSpace(note)) sb.Append("NOTE: ").Append(note).Append(' ');
            string summary = result["summary"]?.ToString();
            if (!string.IsNullOrWhiteSpace(summary)) sb.Append("Summary: ").Append(OneLine(summary, 400)).Append(' ');
            sb.Append(findings.Count).Append(findings.Count == 1 ? " finding" : " findings").Append(findings.Count > 0 ? ": " : ". ");

            string posField = task.PositionFieldName;
            int i = 0;
            foreach (var f in findings.OfType<JObject>())
            {
                i++;
                if (i > MaxFindingsForModelSummary) { sb.Append("... (").Append(findings.Count - MaxFindingsForModelSummary).Append(" more) "); break; }
                sb.Append(i).Append(") ");
                var bits = new List<string>();
                foreach (var p in f.Properties())
                {
                    if (p.Name == posField) continue;
                    if (p.Name == InspectConsensus.AgreedField) { bits.Add("agreed " + p.Value); continue; }
                    if (p.Name == InspectVerifier.Field)
                    {
                        var dc = p.Value as JObject;
                        string outcome = dc?["outcome"]?.ToString();
                        if (string.IsNullOrEmpty(outcome)) continue;
                        string s = outcome == InspectVerifier.Accepted ? "accepted on the detector's score (not double-checked)"
                                 : outcome == InspectVerifier.FalseAlarm ? "double-check likely false alarm"
                                 : outcome == InspectVerifier.NeedsReview ? "double-check: needs a person"
                                 : "double-check " + outcome.Replace('_', ' ');
                        if (outcome == InspectVerifier.Confirmed)
                        {
                            // What the checkers confirmed, which can differ from the detector's label.
                            string issue = dc["hermes"]?["issue"]?.ToString();
                            string severity = dc["hermes"]?["severity"]?.ToString();
                            if (!string.IsNullOrWhiteSpace(issue)) s += " as " + issue;
                            if (!string.IsNullOrWhiteSpace(severity) && severity != "none") s += ", severity " + severity;
                        }
                        bits.Add(s);
                        continue;
                    }
                    if (p.Name == InspectTask.ConfidenceField)
                    {
                        double c;
                        if (double.TryParse(p.Value.ToString(), out c)) bits.Add("confidence " + (c <= 1 ? c * 100 : c).ToString("0") + "%");
                        continue;
                    }
                    if (p.Value.Type == JTokenType.Array || p.Value.Type == JTokenType.Object) continue;
                    bits.Add(p.Name + "=" + OneLine(p.Value.ToString(), 120));
                }
                sb.Append(string.Join(", ", bits)).Append("; ");
            }
            sb.Append("\nThe annotated image, the findings table and the JSON are shown to the user automatically beneath your reply - do not repeat them. Write a short natural summary.");
            return sb.ToString();
        }

        private static bool TryNum(JToken t, out float v)
        {
            v = 0;
            if (t == null) return false;
            double d;
            if (!double.TryParse(t.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d)) return false;
            v = (float)d;
            return true;
        }

        private static string SchemaName(string taskName)
        {
            var sb = new StringBuilder("inspect_");
            foreach (char c in (taskName ?? "").ToLowerInvariant())
            {
                sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            }
            string s = sb.ToString().Trim('_');
            return s.Length > 60 ? s.Substring(0, 60) : s;
        }

        private static string OneLine(string s, int max)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}

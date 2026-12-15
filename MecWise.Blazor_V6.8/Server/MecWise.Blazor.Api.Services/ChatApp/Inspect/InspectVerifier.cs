using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MecWise.Blazor.Api.Services.AzureSearchPlugins;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// The double-check of the trained model's findings, with Hermes in charge: a finding YOLO is
    /// very sure of is accepted as it is; the rest are cropped and judged by Qwen-VL and GPT, and
    /// settled only when the two agree and Hermes finds nothing odd in what they wrote. Everything
    /// else goes to a person.
    /// </summary>
    /// <remarks>
    /// The flow (agreed with the user on 1-Oct-2026, after the tests below):
    ///   1. YOLO's score at least <see cref="DefaultTrustYolo"/> -> accepted, no check.
    ///   2. Otherwise Qwen (GPU VM) and GPT (Azure) each judge a crop, at the same time.
    ///   3. They agree -> Hermes answers three yes/no questions about their notes (same thing
    ///      described? each note fits its verdict? either note vague?). All fine -> settled
    ///      (confirmed or likely false alarm). Anything off -> a person.
    ///   4. They disagree, or either is unsure or silent -> a person.
    /// Saving the outcome to the review screen / dataset is the next step and not done here.
    ///
    /// Why this shape (tests of 30-Sep / 1-Oct-2026 on 24 crops with known answers, scripts in the
    /// scratchpad named in the project memory):
    /// - A third model as tie-breaker did not help: Llama 3.2 Vision cannot load on the VM's Ollama,
    ///   llava-llama3 gave one canned sentence, and Gemma 3, Gemma 4 and MiniCPM-V scored no better
    ///   on the disputed spots than always answering "diseased". So a split goes to a person.
    /// - YOLO's own score: at 70%+ it matched the hand labels 87% of the time, at 60%+ 72%, below
    ///   that 22-51%. The user chose 60%; it is a setting (INSPECT_VERIFY_TRUST_YOLO).
    /// - Hermes used to give a confidence number; it was a guess (nearly always 0.9). Its three
    ///   yes/no checks are answerable from the text in front of it.
    /// - The question is the "tight" one: the model must name a symptom in its note before it may
    ///   say diseased, and shine, water drops and shadows are listed as not symptoms. Qwen went from
    ///   3/12 to 10/12 real defects found with it. It is built from the task's own description and
    ///   the detector's issue names, not from chilli wording, so it stays generic.
    /// - "Confirmed" also needs the detector and both checkers to name the same issue; a defect
    ///   whose name they dispute goes to a person, because the name is the training label.
    /// - Each answer is written note first, verdict second (see <see cref="CheckSchema"/>).
    /// - Qwen and Hermes share one T4 and fit on it together; GPT runs on Azure alongside.
    /// - Nothing here may fail the inspection: a model that is off, missing or broken shows as
    ///   "unavailable" in its column and the finding goes to a person.
    /// </remarks>
    public static class InspectVerifier
    {
        /// <summary>The object attached to each finding in the result JSON.</summary>
        public const string Field = "double_check";

        public const string Confirmed = "confirmed";
        public const string NeedsReview = "needs_review";
        public const string FalseAlarm = "false_alarm";
        public const string NotChecked = "not_checked";
        /// <summary>YOLO was sure enough that the finding was not checked.</summary>
        public const string Accepted = "accepted";
        /// <summary>A checker's verdict on a finding it was not asked about (YOLO was sure enough).</summary>
        public const string NotNeeded = "not_needed";

        /// <summary>The checker columns, in display order.</summary>
        public static readonly string[] CheckerKeys = { "qwen", "gpt" };

        /// <summary>YOLO's score from which a finding is accepted without a check. Overridden by INSPECT_VERIFY_TRUST_YOLO.</summary>
        public const double DefaultTrustYolo = 0.60;

        private const int CropPx = 448;
        private const int CropQuality = 85;
        // Every spot is checked (the user's call, 1-Oct-2026: a 73-spot photo with 40 left unchecked
        // was not what they wanted). About 5 s per spot, so a drone frame takes 5-6 minutes; lower
        // INSPECT_VERIFY_MAX to trade coverage for time. The time limit is sized for that.
        private const int DefaultMaxFindings = 500;
        private const int DefaultMaxSeconds = 900;
        // A model that fails this many times before its first success is treated as down for the rest of the photo.
        private const int GiveUpAfterFailures = 2;
        // Answer caps for the VM's models. The JSON answers run to well under 150 tokens.
        private const int CheckMaxTokens = 300;
        private const int HermesMaxTokens = 250;

        // Process-wide, so two users inspecting at once do not double the burst on either server.
        private static readonly SemaphoreSlim GptThrottle = new SemaphoreSlim(8);
        private static readonly SemaphoreSlim OllamaThrottle = new SemaphoreSlim(4);

        private static readonly string[] Verdicts = { "diseased", "healthy", "unclear", "not_plant" };
        private static readonly string[] Severities = { "none", "low", "medium", "high" };

        public class CheckerStatus
        {
            public string Key;
            public string Name;
            public string Model;
            /// <summary>Why the whole column is empty (VM off, not installed, no credentials); null when it ran.</summary>
            public string Unavailable;
            public int Answered;
            public int Failed;
            /// <summary>Sum of the model's own working time per call, for the log.</summary>
            public long TotalMs;
            /// <summary>Wall-clock time of this model's stages, added up.</summary>
            public long StageMs;
            /// <summary>Seconds per answer as the user experiences it: the stages' wall-clock over their answers.</summary>
            public string AverageText => Answered > 0 ? (StageMs / (double)Answered / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s" : null;
        }

        public class Report
        {
            public int Found;
            /// <summary>Accepted on YOLO's score alone.</summary>
            public int Accepted;
            /// <summary>Cropped and sent to the checkers.</summary>
            public int Checked;
            /// <summary>Not checked because of the per-photo cap (INSPECT_VERIFY_MAX).</summary>
            public int OverLimit;
            /// <summary>Not checked because the finding had no usable box or its crop failed.</summary>
            public int Uncheckable;
            public int Confirmed;
            public int NeedsReview;
            public int FalseAlarm;
            public double TrustYolo;
            /// <summary>The checkers in display order (<see cref="CheckerKeys"/>).</summary>
            public List<CheckerStatus> Checkers = new List<CheckerStatus>();
            public CheckerStatus Hermes;
            public long ElapsedMs;
            /// <summary>INSPECT_VERIFY_MAX_SECONDS ran out before every call was made.</summary>
            public bool TimedOut;
            public int MaxSeconds;
            /// <summary>The summary line for the panel.</summary>
            public string PanelLine;
            /// <summary>What the chat model is told, to write its reply from.</summary>
            public string ModelLine;
        }

        /// <summary>On unless INSPECT_VERIFY is set to 0/off/false/no.</summary>
        public static bool Enabled
        {
            get
            {
                string v = (Environment.GetEnvironmentVariable("INSPECT_VERIFY") ?? "").Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "false" || v == "no");
            }
        }

        /// <summary>Display name of a checker column.</summary>
        public static string NameOf(string key)
        {
            switch (key)
            {
                case "qwen": return "Qwen";
                case "gpt": return "GPT";
                case "hermes": return "Hermes";
                default: return key;
            }
        }

        /// <summary>
        /// Check the findings in place: each finding gets a <see cref="Field"/> object.
        /// Never throws for a model problem; the report says what ran.
        /// </summary>
        /// <param name="issueNames">What the detector can report (e.g. its classes), offered to the checkers as issue names. May be null.</param>
        public static async Task<Report> VerifyAsync(InspectTask task, JArray findings, SKBitmap original,
                                                     string endpoint, string apiKey, string deployment,
                                                     IList<string> issueNames = null)
        {
            var swAll = Stopwatch.StartNew();
            var report = new Report { Found = findings?.Count ?? 0, TrustYolo = TrustYolo() };
            string posField = task.PositionFieldName;
            string labelField = task.FieldNames.FirstOrDefault(n => n != posField && n != InspectTask.ConfidenceField);
            int maxSeconds = EnvInt("INSPECT_VERIFY_MAX_SECONDS", DefaultMaxSeconds, 30, 3600);
            string prompt = BuildCheckPrompt(task, issueNames);
            JObject schema = CheckSchema(IssueNames(issueNames));

            // 1. YOLO's sure findings are accepted as they are. The rest, up to the cap, are cropped for
            //    the checkers; above the cap the picks are spread across the confidence range, because
            //    the doubtful ones are where a second opinion earns its keep.
            var items = new List<Item>();
            if (findings != null)
            {
                var candidates = new List<Item>();
                foreach (var f in findings.OfType<JObject>())
                {
                    double conf = Conf(f);
                    if (conf >= report.TrustYolo)
                    {
                        f[Field] = AcceptedObject(conf, report.TrustYolo);
                        report.Accepted++;
                        continue;
                    }
                    double[] box = posField == null ? null : Box(f, posField);
                    if (box == null) { report.Uncheckable++; continue; }
                    candidates.Add(new Item { Finding = f, Box = box, Issue = labelField == null ? "" : (f[labelField]?.ToString() ?? ""), Confidence = conf });
                }
                items = Spread(candidates, EnvInt("INSPECT_VERIFY_MAX", DefaultMaxFindings, 1, 500));
                report.OverLimit = candidates.Count - items.Count;
                foreach (var it in items)
                {
                    it.Jpeg = InspectImaging.CropForCheck(original, it.Box, CropPx, CropQuality);
                }
                report.Uncheckable += items.Count(it => it.Jpeg == null);
                items = items.Where(it => it.Jpeg != null).ToList();
            }
            report.Checked = items.Count;

            // 2. Who can answer. One quick call tells whether the VM is on and what it has installed.
            HashSet<string> installed = items.Count > 0 ? await InspectOllamaClient.InstalledModelsAsync() : null;
            var qwen = OllamaChecker("qwen", "INSPECT_QWEN_MODEL", new[] { "qwen3-vl:8b-instruct" }, installed);
            var gpt = new CheckerStatus { Key = "gpt", Name = NameOf("gpt"), Model = deployment };
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(deployment))
            {
                gpt.Unavailable = "the agent has no model credentials";
            }
            var hermes = OllamaChecker("hermes", "INSPECT_HERMES_MODEL", new[] { "hermes3:8b", "hermes3" }, installed);
            report.Checkers.AddRange(new[] { qwen, gpt });
            report.Hermes = hermes;

            if (items.Count > 0)
            {
                // The time limit cancels calls in flight too, not just the ones still waiting to start.
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(maxSeconds)))
                {
                    CancellationToken cancel = cts.Token;

                    // 3. Qwen on the VM and GPT on Azure, at the same time.
                    Task gptStage = gpt.Unavailable == null
                        ? Stage(items, gpt, GptThrottle, cancel, it => AskGptAsync(endpoint, apiKey, deployment, prompt, schema, it, cancel))
                        : Task.FromResult(0);
                    if (qwen.Unavailable == null) await Stage(items, qwen, OllamaThrottle, cancel, it => AskOllamaAsync(qwen.Model, prompt, schema, it, cancel));
                    await gptStage;

                    // 4. Where they agree, Hermes reads both notes for anything odd.
                    var agreed = items.Where(it => WhySplit(it, report.Checkers) == null).ToList();
                    if (hermes.Unavailable == null && agreed.Count > 0)
                    {
                        await Stage(agreed, hermes, OllamaThrottle, cancel, it => AskHermesAsync(hermes.Model, task, it, report.Checkers, cancel));
                    }
                    report.TimedOut = cts.IsCancellationRequested;
                    report.MaxSeconds = maxSeconds;
                }

                // 5. The decision, attached to each finding.
                foreach (var it in items)
                {
                    it.Finding[Field] = Decide(it, report.Checkers, hermes);
                }
            }

            // Findings that were neither accepted nor picked say so, so the JSON never reads as "checked, no opinion".
            if (findings != null)
            {
                foreach (var f in findings.OfType<JObject>())
                {
                    if (f[Field] == null) f[Field] = new JObject { ["outcome"] = NotChecked };
                }
            }
            foreach (var it in items)
            {
                string outcome = it.Finding[Field]?["outcome"]?.ToString();
                if (outcome == Confirmed) report.Confirmed++;
                else if (outcome == FalseAlarm) report.FalseAlarm++;
                else report.NeedsReview++;
            }

            swAll.Stop();
            report.ElapsedMs = swAll.ElapsedMilliseconds;
            report.PanelLine = BuildPanelLine(report);
            report.ModelLine = BuildModelLine(report);
            PluginLogs.Write("[Verify] " + report.PanelLine);
            return report;
        }

        /// <summary>YOLO's score from which a finding is accepted without a check (0-1).</summary>
        public static double TrustYoloSetting => TrustYolo();

        /// <summary>YOLO's score from which a finding is accepted: INSPECT_VERIFY_TRUST_YOLO as 0.6 or 60 (a value over 100 switches acceptance off).</summary>
        private static double TrustYolo()
        {
            double v;
            string s = (Environment.GetEnvironmentVariable("INSPECT_VERIFY_TRUST_YOLO") ?? "").Trim();
            if (!double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return DefaultTrustYolo;
            if (v > 1) v /= 100.0;
            return v <= 0 ? DefaultTrustYolo : v;
        }

        private static JObject AcceptedObject(double conf, double trust)
        {
            return new JObject
            {
                ["qwen"] = new JObject { ["verdict"] = NotNeeded },
                ["gpt"] = new JObject { ["verdict"] = NotNeeded },
                ["hermes"] = new JObject
                {
                    ["decision"] = Accepted,
                    ["reason"] = "YOLO was " + Pct(conf) + " sure; from " + Pct(trust) + " it is trusted without a check."
                },
                ["outcome"] = Accepted
            };
        }

        // ---- the question ----

        /// <summary>
        /// The checkers' question, generic: what the inspection is for comes from the task's own
        /// description and the issue names from the detector, not from fixed crop wording.
        /// </summary>
        private static string BuildCheckPrompt(InspectTask task, IList<string> issueNames)
        {
            var names = IssueNames(issueNames);
            var sb = new StringBuilder();
            sb.Append("You are looking at a close-up crop from a photo taken for this inspection: \"")
              .Append(OneLine(task.LookFor, 300)).Append("\". ");
            sb.Append("Look only at what is inside the magenta box - the rest of the picture is context.\n\n");
            sb.Append("First, in note, describe what is inside the box in one sentence: its colour and any marks you can actually see on it.\n\n");
            sb.Append("Then give verdict:\n");
            sb.Append("  diseased  - you can point to a specific symptom on it: for example holes or chewed edges, clusters of pale or white specks, ")
              .Append("a patchwork of light and dark areas, yellow or brown patches, spots or rot.\n");
            sb.Append("  healthy   - it looks normal. Shine, water droplets, shadows, paler new growth, visible veins and surface texture are NOT symptoms.\n");
            sb.Append("  unclear   - too blurred, too dark or too small to tell.\n");
            sb.Append("  not_plant - the box is not on the plant (ground sheet, plastic tag, wire, pot, stake).\n");
            sb.Append("Only say diseased if your note names the symptom. If you cannot name one, the answer is healthy.\n\n");
            sb.Append("When diseased: issue = ");
            // The detector's own names, so a confirmed finding can be labelled for retraining; a
            // free-text name ("galls", "wilted") would match no class.
            if (names.Count > 0) sb.Append("exactly one of: ").Append(string.Join(", ", names)).Append(" - whichever is closest to what you named - or ").Append(OtherIssue).Append(" if none is close");
            else sb.Append("a short name for what you see");
            sb.Append("; severity = low (a few marks), medium, or high (most of it). Otherwise issue \"\" and severity \"none\".\n\n");
            sb.Append("For reference only - an automatic detector guessed \"<<ISSUE>>\" here, and it is often wrong.\n\n");
            sb.Append("Reply as JSON only: {\"note\": \"...\", \"verdict\": \"...\", \"issue\": \"...\", \"severity\": \"...\"}");
            return sb.ToString();
        }

        private static string PromptFor(string prompt, Item it)
        {
            return prompt.Replace("<<ISSUE>>", string.IsNullOrWhiteSpace(it.Issue) ? "a problem" : it.Issue);
        }

        // ---- the models ----

        private class Item
        {
            public JObject Finding;
            public double[] Box;
            public string Issue;
            public double Confidence;
            public byte[] Jpeg;
            /// <summary>Per model key: the answer shown in the table and kept in the JSON. Concurrent because GPT answers while the VM's models do.</summary>
            public readonly ConcurrentDictionary<string, JObject> Answers = new ConcurrentDictionary<string, JObject>();
        }

        /// <summary>
        /// The checker for one of the VM's models. The env var names an exact model; the default
        /// also accepts the tags the same model is commonly pulled under ("ollama pull hermes3"
        /// stores hermes3:latest). Never widened for Qwen: its other tags are the thinking build,
        /// which is far too slow here (see the handover note of 30-Sep-2026).
        /// </summary>
        private static CheckerStatus OllamaChecker(string key, string envName, string[] defaultModels, HashSet<string> installed)
        {
            string configured = (Environment.GetEnvironmentVariable(envName) ?? "").Trim();
            string[] candidates = configured.Length > 0 ? new[] { configured } : defaultModels;
            var c = new CheckerStatus { Key = key, Name = NameOf(key), Model = candidates[0] };
            if (installed == null)
            {
                c.Unavailable = "the GPU VM is not reachable (is it switched on?)";
                return c;
            }
            string found = candidates.FirstOrDefault(m => installed.Contains(m));
            if (found == null)
            {
                c.Unavailable = c.Model + " is not installed on the GPU VM";
                return c;
            }
            c.Model = found;
            Tuple<DateTime, string> known;
            if (Unusable.TryGetValue(found, out known))
            {
                if (known.Item1 > DateTime.UtcNow) c.Unavailable = known.Item2;
                else Unusable.TryRemove(found, out known);
            }
            return c;
        }

        /// <summary>
        /// Models found unusable on the VM (cannot load, too big), with when to try again and why.
        /// Process-wide: finding out costs a full model load from disk - over a minute for an 11B
        /// model - so one inspection pays it, not every one after it.
        /// </summary>
        private static readonly ConcurrentDictionary<string, Tuple<DateTime, string>> Unusable =
            new ConcurrentDictionary<string, Tuple<DateTime, string>>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan RememberUnusable = TimeSpan.FromMinutes(30);

        /// <summary>
        /// Every item through one model. The first calls go one at a time until one succeeds: that
        /// loads the model once, and a model that cannot run at all (not loadable, out of memory)
        /// is found out after <see cref="GiveUpAfterFailures"/> quick tries instead of a burst of
        /// parallel attempts, each loading it again. The rest then run in parallel, throttled.
        /// </summary>
        private static async Task Stage(List<Item> items, CheckerStatus who, SemaphoreSlim throttle, CancellationToken cancel,
                                        Func<Item, Task<InspectOllamaClient.Answer>> ask)
        {
            string slot = who.Key;
            if (items.Count == 0) return;
            if (cancel.IsCancellationRequested)
            {
                // Out of time before this stage began: do not even queue for the shared throttle.
                foreach (var it in items) it.Answers[slot] = Failure(TimeUp);
                return;
            }
            var sw = Stopwatch.StartNew();
            object gate = new object();
            string lastError = null;

            Func<Item, Task> one = async it =>
            {
                bool held = false;
                try
                {
                    // The throttle is shared by every inspection in the process, so the wait for a slot
                    // must give up at the time limit too, not only the call itself.
                    try { await throttle.WaitAsync(cancel); held = true; }
                    catch (OperationCanceledException) { it.Answers[slot] = Failure(TimeUp); return; }
                    if (cancel.IsCancellationRequested) { it.Answers[slot] = Failure(TimeUp); return; }
                    var answer = await ask(it);
                    lock (gate) { who.Answered++; who.TotalMs += answer.ElapsedMs; }
                    answer.Json["ms"] = answer.ElapsedMs;
                    it.Answers[slot] = answer.Json;
                }
                catch (Exception ex)
                {
                    string msg = ex is OperationCanceledException && cancel.IsCancellationRequested
                        ? TimeUp
                        : ex.GetBaseException().Message;
                    bool unusable = ex is InspectOllamaClient.UnusableModelException;
                    if (unusable) Unusable[who.Model] = Tuple.Create(DateTime.UtcNow.Add(RememberUnusable), msg);
                    // A model that cannot be used at all is not tried again, here or on the next photo.
                    lock (gate) { who.Failed = unusable ? Math.Max(who.Failed + 1, GiveUpAfterFailures) : who.Failed + 1; lastError = msg; }
                    it.Answers[slot] = Failure(msg);
                    PluginLogs.Write("[Verify] " + who.Name + " failed on \"" + it.Issue + "\": " + msg);
                }
                finally
                {
                    if (held) throttle.Release();
                }
            };

            int next = 0;
            while (next < items.Count && who.Answered == 0 && who.Failed < GiveUpAfterFailures)
            {
                await one(items[next++]);
            }
            if (who.Answered == 0)
            {
                for (; next < items.Count; next++) items[next].Answers[slot] = Failure("skipped after repeated errors: " + lastError);
            }
            else
            {
                await Task.WhenAll(items.Skip(next).Select(one).ToList());
            }
            sw.Stop();
            who.StageMs += sw.ElapsedMilliseconds;

            // Given up on: the column reads "unavailable" with the reason, not a row of errors. One
            // failure on a one-finding stage is not enough to write a model off.
            if (who.Answered == 0 && who.Failed >= GiveUpAfterFailures && who.Unavailable == null) who.Unavailable = lastError;
        }

        private const string TimeUp = "skipped: the double-check ran out of time";

        private static async Task<InspectOllamaClient.Answer> AskOllamaAsync(string model, string prompt, JObject schema, Item it, CancellationToken cancel)
        {
            var answer = await InspectOllamaClient.ChatAsync(model, PromptFor(prompt, it), it.Jpeg, schema, CheckMaxTokens, cancel);
            answer.Json = CleanCheck(answer.Json);
            return answer;
        }

        private static async Task<InspectOllamaClient.Answer> AskGptAsync(string endpoint, string apiKey, string deployment, string prompt, JObject schema, Item it, CancellationToken cancel)
        {
            var outcome = await new InspectVisionClient().AnalyzeAsync(endpoint, apiKey, deployment, PromptFor(prompt, it),
                                                                      "Judge what is inside the magenta box.", it.Jpeg, schema, "crop_check", cancel);
            return new InspectOllamaClient.Answer { Json = CleanCheck(outcome.Result), ElapsedMs = outcome.ElapsedMs };
        }

        /// <summary>
        /// Hermes, where Qwen and GPT agree: three yes/no questions it can answer from their notes,
        /// in place of the confidence number it used to give (a guess, nearly always 0.9).
        /// </summary>
        private static async Task<InspectOllamaClient.Answer> AskHermesAsync(string model, InspectTask task, Item it, List<CheckerStatus> checkers, CancellationToken cancel)
        {
            // The two agree either that there is a symptom, or that there is none (healthy, or not the
            // plant at all - both count as no symptom), and Hermes is told which.
            bool sick = checkers.All(c => { JObject x; return it.Answers.TryGetValue(c.Key, out x) && IsSick(x["verdict"]?.ToString()); });
            var sb = new StringBuilder();
            sb.Append("You check two vision models' answers about one spot on a photo taken for the inspection \"")
              .Append(OneLine(task.LookFor, 200)).Append("\". An automatic detector flagged the spot as \"").Append(it.Issue)
              .Append("\" (").Append(Pct(it.Confidence)).Append(" sure). ")
              .Append(sick ? "Both models say the spot shows a symptom:\n" : "Neither model found a symptom (each says healthy, or that the box is not on the plant):\n");
            foreach (var c in checkers)
            {
                JObject a;
                if (!it.Answers.TryGetValue(c.Key, out a)) continue;
                sb.Append("- ").Append(c.Name).Append(": ").Append(a["verdict"]).Append(" - \"").Append(OneLine(a["note"]?.ToString(), 200)).Append("\"\n");
            }
            sb.Append("\nAnswer three questions about their notes:\n");
            sb.Append(sick
                ? "same_thing: do both notes describe the same kind of symptom?\n"
                : "same_thing: do both notes describe something without a symptom - a normal part of the plant, or something that is not the plant?\n");
            sb.Append("notes_fit_verdicts: does each note fit its own verdict? (a note that names a symptom with the verdict healthy or not_plant, or names none with the verdict diseased, does NOT fit)\n");
            sb.Append("vague: is either note vague or hedged (slight, possibly, may, appears to, some) instead of naming what is there?\n");
            sb.Append("reason: one short sentence.\n");
            sb.Append("Reply as JSON: {\"same_thing\": true, \"notes_fit_verdicts\": true, \"vague\": false, \"reason\": \"...\"}");

            var schema = Schema(new JObject
            {
                ["same_thing"] = new JObject { ["type"] = "boolean" },
                ["notes_fit_verdicts"] = new JObject { ["type"] = "boolean" },
                ["vague"] = new JObject { ["type"] = "boolean" },
                ["reason"] = new JObject { ["type"] = "string" }
            });
            var answer = await InspectOllamaClient.ChatAsync(model, sb.ToString(), null, schema, HermesMaxTokens, cancel);
            var j = answer.Json;
            answer.Json = new JObject
            {
                ["same_thing"] = Bool(j["same_thing"], false),
                ["notes_fit_verdicts"] = Bool(j["notes_fit_verdicts"], false),
                ["vague"] = Bool(j["vague"], true),
                ["reason"] = OneLine(j["reason"]?.ToString(), 300)
            };
            return answer;
        }

        /// <summary>
        /// The checkers' answer shape. The NOTE comes first on purpose: the models write the fields in
        /// this order, so with the verdict first a model without its own reasoning step commits before
        /// it has looked. 30-Sep-2026, same 20 crops: Qwen called 0/20 diseased verdict-first and 7/20
        /// note-first (agreeing with GPT on 9/20 instead of 2/20).
        /// </summary>
        /// <remarks>
        /// With the detector's issue names given, "issue" is held to them (plus "other", and "" for a
        /// finding with no symptom): asked in words alone, both models wrote their own names - "pale
        /// speckling", "galls" - on 1-Oct-2026, which match no class to label or retrain with.
        /// </remarks>
        private static JObject CheckSchema(IList<string> issueNames)
        {
            var issue = new JObject { ["type"] = "string" };
            if (issueNames != null && issueNames.Count > 0)
            {
                issue["enum"] = new JArray(issueNames.Concat(new[] { OtherIssue, "" }).Distinct().ToArray());
            }
            return Schema(new JObject
            {
                ["note"] = new JObject { ["type"] = "string" },
                ["verdict"] = new JObject { ["type"] = "string", ["enum"] = new JArray(Verdicts) },
                ["issue"] = issue,
                ["severity"] = new JObject { ["type"] = "string", ["enum"] = new JArray(Severities) }
            });
        }

        private const string OtherIssue = "other";

        private static List<string> IssueNames(IList<string> issueNames)
        {
            return (issueNames ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().ToList();
        }

        /// <summary>Strict object schema: every property required, nothing extra (what Azure's strict mode demands).</summary>
        private static JObject Schema(JObject properties)
        {
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = new JArray(properties.Properties().Select(p => p.Name)),
                ["additionalProperties"] = false
            };
        }

        /// <summary>Hold an answer to the four verdicts and the severity scale, whatever the model sent.</summary>
        private static JObject CleanCheck(JObject j)
        {
            string verdict = Pick(j?["verdict"]?.ToString(), Verdicts, "unclear");
            return new JObject
            {
                ["verdict"] = verdict,
                ["issue"] = verdict == "diseased" ? OneLine(j?["issue"]?.ToString(), 60) : "",
                ["severity"] = verdict == "diseased" ? Pick(j?["severity"]?.ToString(), Severities, "none") : "none",
                ["note"] = OneLine(j?["note"]?.ToString(), 300)
            };
        }

        private static JObject Failure(string message)
        {
            return new JObject { ["verdict"] = "error", ["note"] = OneLine(message, 300) };
        }

        // ---- the decision ----

        /// <summary>Why the checkers do not settle a finding by agreeing; null when they agree.</summary>
        private static string WhySplit(Item it, List<CheckerStatus> checkers)
        {
            var verdicts = new List<string>();
            foreach (var c in checkers)
            {
                JObject a;
                if (!it.Answers.TryGetValue(c.Key, out a) || !IsVerdict(a)) return c.Name + " gave no answer";
                verdicts.Add((string)a["verdict"]);
            }
            for (int i = 0; i < checkers.Count; i++)
            {
                if (verdicts[i] == "unclear") return checkers[i].Name + " was unsure";
            }
            if (verdicts.All(IsSick) || verdicts.All(IsWell)) return null;
            return string.Join(" and ", checkers.Select(c => c.Name)) + " disagree";
        }

        /// <summary>The finding's double_check object: the checkers' answers, Hermes's checks and the outcome.</summary>
        private static JObject Decide(Item it, List<CheckerStatus> checkers, CheckerStatus hermes)
        {
            var dc = new JObject();
            int sick = 0, answered = 0;
            foreach (var c in checkers)
            {
                JObject a;
                if (c.Unavailable != null && c.Answered == 0)
                {
                    dc[c.Key] = new JObject { ["verdict"] = "unavailable", ["note"] = c.Unavailable };
                    continue;
                }
                if (!it.Answers.TryGetValue(c.Key, out a)) a = Failure("no answer");
                dc[c.Key] = a;
                if (!IsVerdict(a)) continue;
                answered++;
                if (IsSick((string)a["verdict"])) sick++;
            }

            string split = WhySplit(it, checkers);
            string outcome;
            JObject h;
            if (split != null)
            {
                outcome = NeedsReview;
                h = new JObject { ["decision"] = NeedsReview, ["reason"] = split + ", so a person should look." };
            }
            else
            {
                string agreed = sick == answered ? Confirmed : FalseAlarm;
                JObject checks;
                if (it.Answers.TryGetValue(hermes.Key, out checks) && checks["same_thing"] != null)
                {
                    bool fine = (bool)checks["same_thing"] && (bool)checks["notes_fit_verdicts"] && !(bool)checks["vague"];
                    outcome = fine ? agreed : NeedsReview;
                    var flags = new List<string>();
                    if (!(bool)checks["same_thing"]) flags.Add("the two notes describe different things");
                    if (!(bool)checks["notes_fit_verdicts"]) flags.Add("a note does not fit its verdict");
                    if ((bool)checks["vague"]) flags.Add("a note is vague");
                    h = new JObject
                    {
                        ["decision"] = outcome,
                        ["checks"] = new JObject { ["same_thing"] = checks["same_thing"], ["notes_fit_verdicts"] = checks["notes_fit_verdicts"], ["vague"] = checks["vague"] },
                        ["reason"] = fine ? "Qwen and GPT agree, and Hermes found nothing odd in their notes."
                                          : "Qwen and GPT agree, but Hermes found " + string.Join(" and ", flags) + ", so a person should look."
                    };
                }
                else
                {
                    // Hermes out: the agreement stands.
                    outcome = agreed;
                    string why = hermes.Unavailable ?? checks?["note"]?.ToString() ?? "no answer";
                    h = new JObject
                    {
                        ["decision"] = outcome,
                        ["reason"] = (hermes.Unavailable != null ? "Hermes unavailable" : "Hermes gave no answer") + " - Qwen and GPT agree.",
                        ["error"] = OneLine(why, 160)
                    };
                }
                if (outcome == Confirmed)
                {
                    // A defect, but which one? The training label matters as much as the box, so
                    // "confirmed" also needs the detector and both checkers to name the SAME issue
                    // (1-Oct-2026: the chat confirmed "mosaic" on a spot YOLO called yellowing, and
                    // "other" where Qwen said yellowing and YOLO pest damage). Otherwise a person names it.
                    var named = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("YOLO", it.Issue) };
                    foreach (var c in checkers)
                    {
                        var a = dc[c.Key] as JObject;
                        if (a != null && (string)a["verdict"] == "diseased") named.Add(new KeyValuePair<string, string>(c.Name, a["issue"]?.ToString()));
                    }
                    var distinct = named.Select(n => IssueKey(n.Value)).Where(k => k.Length > 0).Distinct().ToList();
                    if (distinct.Count > 1)
                    {
                        outcome = NeedsReview;
                        h["decision"] = NeedsReview;
                        h["label_disputed"] = true;
                        h["reason"] = "A defect, but which one? " +
                                      string.Join(", ", named.Select(n => n.Key + " says " + (string.IsNullOrWhiteSpace(n.Value) ? "(no name)" : n.Value.Trim()))) +
                                      " - a person should name it.";
                    }
                    else
                    {
                        // The agreed name, with GPT's severity first, then Qwen's.
                        foreach (string k in new[] { "gpt", "qwen" })
                        {
                            var a = dc[k] as JObject;
                            if (a == null || (string)a["verdict"] != "diseased" || string.IsNullOrWhiteSpace(a["issue"]?.ToString())) continue;
                            h["issue"] = a["issue"];
                            h["severity"] = a["severity"];
                            break;
                        }
                    }
                }
            }
            dc["hermes"] = h;
            dc["agree"] = sick + "/" + answered + " diseased";
            dc["outcome"] = outcome;
            return dc;
        }

        private static bool IsVerdict(JObject a)
        {
            string v = a?["verdict"]?.ToString();
            return v != null && Verdicts.Contains(v);
        }

        /// <summary>"pest_damage", "Pest damage" and "pest damage" are one name.</summary>
        private static string IssueKey(string issue)
        {
            string s = (issue ?? "").Trim().ToLowerInvariant().Replace('_', ' ');
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s;
        }

        private static bool IsSick(string verdict) { return verdict == "diseased"; }

        private static bool IsWell(string verdict) { return verdict == "healthy" || verdict == "not_plant"; }

        // ---- wording ----

        private static string BuildPanelLine(Report r)
        {
            var sb = new StringBuilder("Double-check: YOLO found ").Append(r.Found);
            if (r.Found == 0) return sb.Append('.').ToString();
            sb.Append(" · ").Append(r.Accepted).Append(" accepted (YOLO ").Append(Pct(r.TrustYolo)).Append("+ sure)");
            if (r.Checked > 0)
            {
                sb.Append(" · ").Append(r.Checked).Append(" checked by ").Append(WhoChecked(r)).Append(": ")
                  .Append(r.Confirmed).Append(" confirmed, ")
                  .Append(r.FalseAlarm).Append(r.FalseAlarm == 1 ? " likely false alarm, " : " likely false alarms, ")
                  .Append(r.NeedsReview).Append(" to a person");
            }
            if (r.OverLimit > 0) sb.Append(" · ").Append(r.OverLimit).Append(" not checked (over the limit)");
            if (r.Uncheckable > 0) sb.Append(" · ").Append(r.Uncheckable).Append(" could not be cropped");
            sb.Append('.');
            if (r.Checked > 0)
            {
                var timing = new List<string>();
                foreach (var c in r.Checkers.Concat(new[] { r.Hermes }))
                {
                    if (c.Unavailable != null && c.Answered == 0) timing.Add(c.Name + " unavailable (" + OneLine(c.Unavailable, 90) + ")");
                    else if (c.AverageText != null) timing.Add(c.Name + " " + c.AverageText + (c.Key == "hermes" ? "/check" : "/crop"));
                }
                if (timing.Count > 0) sb.Append(' ').Append(string.Join(" · ", timing)).Append('.');
                sb.Append(' ').Append((r.ElapsedMs / 1000.0).ToString("0", CultureInfo.InvariantCulture)).Append(" s in all.");
            }
            if (r.TimedOut) sb.Append(" Time limit (").Append(r.MaxSeconds).Append(" s) reached - findings without both answers went to a person.");
            return sb.ToString();
        }

        /// <summary>"Qwen and GPT", or only the one that answered.</summary>
        private static string WhoChecked(Report r)
        {
            var ran = r.Checkers.Where(c => c.Answered > 0).Select(c => c.Name).ToList();
            if (ran.Count == r.Checkers.Count) return string.Join(" and ", ran);
            if (ran.Count == 0) return "nobody (no checker could answer)";
            return "only " + string.Join(" and ", ran);
        }

        private static string BuildModelLine(Report r)
        {
            if (r.Found == 0) return null;
            var sb = new StringBuilder("DOUBLE-CHECK: ");
            sb.Append(r.Accepted).Append(r.Accepted == 1 ? " finding was" : " findings were").Append(" accepted because the detector was at least ")
              .Append(Pct(r.TrustYolo)).Append(" sure. ");
            if (r.Checked > 0)
            {
                bool both = r.Checkers.All(c => c.Answered > 0);
                bool hermesRead = r.Hermes != null && r.Hermes.Answered > 0;
                sb.Append(r.Checked).Append(" more were cropped and checked by ").Append(WhoChecked(r))
                  .Append(hermesRead ? ", with Hermes reading their notes where they agreed" : "").Append(": ")
                  .Append(r.Confirmed).Append(" confirmed, ")
                  .Append(r.FalseAlarm).Append(r.FalseAlarm == 1 ? " likely false alarm, " : " likely false alarms, ")
                  .Append(r.NeedsReview).Append(r.NeedsReview == 1 ? " needs" : " need").Append(" a person to look. ");
                if (!both) sb.Append("A finding needs both checkers to agree, so without both every checked finding went to a person - that means NOT VERIFIED, not judged doubtful. ");
                else if (!hermesRead && r.Confirmed + r.FalseAlarm > 0) sb.Append("Hermes did not read their notes this time, so the settled ones rest on the two checkers agreeing alone. ");
                sb.Append("'Confirmed' means both checkers saw a symptom; the issue they name can differ from the detector's label. ");
                var down = r.Checkers.Concat(new[] { r.Hermes }).Where(c => c.Unavailable != null && c.Answered == 0).ToList();
                if (down.Count > 0) sb.Append("Unavailable this time: ").Append(string.Join("; ", down.Select(c => c.Name + " (" + OneLine(c.Unavailable, 90) + ")"))).Append(". ");
            }
            if (r.OverLimit > 0) sb.Append(r.OverLimit).Append(r.OverLimit == 1 ? " was" : " were").Append(" not checked (over the per-photo limit), so they are the detector's word alone. ");
            if (r.Uncheckable > 0) sb.Append(r.Uncheckable).Append(" could not be checked (no usable box or the crop failed). ");
            if (r.TimedOut) sb.Append("The time limit ran out before every model answered; findings sent to a person for that reason were NOT VERIFIED, not judged doubtful. ");
            sb.Append("Mention these counts in one sentence.");
            return sb.ToString();
        }

        // ---- small helpers ----

        /// <summary>At most max items, spread evenly over the confidence order (most confident first).</summary>
        private static List<Item> Spread(List<Item> all, int max)
        {
            if (all.Count <= max) return all;
            var byConf = all.OrderByDescending(x => x.Confidence).ToList();
            double step = byConf.Count / (double)max;
            var picked = new List<Item>();
            for (int i = 0; i < max; i++) picked.Add(byConf[(int)(i * step)]);
            return picked;
        }

        private static double[] Box(JObject f, string posField)
        {
            var arr = f[posField] as JArray;
            if (arr == null || arr.Count != 4) return null;
            var b = new double[4];
            for (int i = 0; i < 4; i++)
            {
                if (!double.TryParse(arr[i].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out b[i])) return null;
            }
            return b;
        }

        private static double Conf(JObject f)
        {
            double d;
            var v = f[InspectTask.ConfidenceField];
            if (v == null || !double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out d)) return 0;
            return d > 1 ? d / 100.0 : d;
        }

        private static string Pct(double fraction)
        {
            return (fraction * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        private static bool Bool(JToken t, bool fallback)
        {
            if (t == null) return fallback;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            bool b;
            return bool.TryParse(t.ToString(), out b) ? b : fallback;
        }

        private static string Pick(string value, string[] allowed, string fallback)
        {
            string v = (value ?? "").Trim().ToLowerInvariant().Replace(' ', '_');
            return allowed.Contains(v) ? v : fallback;
        }

        private static int EnvInt(string name, int fallback, int min, int max)
        {
            int v;
            if (!int.TryParse((Environment.GetEnvironmentVariable(name) ?? "").Trim(), out v)) return fallback;
            return Math.Max(min, Math.Min(max, v));
        }

        private static string OneLine(string s, int max)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}

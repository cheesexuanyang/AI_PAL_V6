#region "Imports"
using MecWise.Blazor.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
#endregion

namespace Mecwise.HR.Labelling.Server
{
    // Export & start training: the right side of the Export tab (the user's design, 16 Oct 2026). SPEC.md, "Export &
    // start training".
    //
    // After an export, StartTraining leaves an order for the training job (BO_folder\Training\TRAIN_JOB.md) in the cloud,
    //     orders/train/<USE_CASE>_v<N>_<yyyyMMdd_HHmmss>.json
    // and rings its doorbell: a message on the storage account's queue train-orders. Azure starts the job when a message
    // arrives (within about a minute); the job takes the oldest order (of its use case, the newest version), turns the
    // GPU VM on, trains, and reports in
    //     models/<USE_CASE>/v<N>/status.json
    // which GetExportInfo reads back for the tab (the last run, and whether one is going). The order and the doorbell
    // use the same connection string as everything else here, so nothing new is configured.
    public partial class LABELLING_BLZ
    {
        const string OrdersPrefix = "orders/train/";
        const string DoorbellQueue = "train-orders";
        const string OrderFormat = "mecwise-train-order/1";
        const int StaleMinutes = 30;                                         // a run that says nothing this long has stopped
        const int MissedOrderMinutes = 5;                                    // the job takes an order within about a minute: one
                                                                             // older than this was missed (too late, or no doorbell)
        const int MaxModelsOffered = 10;                                     // in Start from and ⚙ AI settings' Model in use (2 a run since 30 Nov 2026)
        static readonly TimeSpan LocalOffset = TimeSpan.FromHours(8);       // the job's clock (Malaysia)
        static readonly TimeSpan LatestStart = new TimeSpan(18, 0, 0);      // the VM shuts itself down around 7 pm (17:30 until the user moved it, 16 Oct)
        static readonly HashSet<string> EndStages = new HashSet<string>(StringComparer.Ordinal) { "finished", "failed", "gave_up" };
        static readonly Regex StartFromPattern = new Regex("^models/([A-Za-z0-9_-]{1,10})/v([0-9]{1,6})$");

        /// <summary>
        /// Export & start training, the second half: an order for the training job and its doorbell, for a version the
        /// export has just made. Needs the I right, as Export does.
        ///   in : version "v5"; startFrom "" (RF-DETR's own weights) or "models/PADDY/v4"; epochs 1-300; imgSize a
        ///        multiple of 32 from 320 to 1280; runName optional (100 characters)
        ///   out: ok, order (the order's blob name), useCase, version, rang (the doorbell rang), message
        /// Refused after 18:00 (local), while a run of the use case is going, or while one of its orders waits that was
        /// made in the last 5 minutes (an older one was missed: the new order goes in beside it, and the job trains it).
        /// </summary>
        public JObject StartTraining(string compCode, string useCase, string version, string startFrom, string epochs,
                                     string imgSize, string runName)
        {
            JObject result = new JObject { ["ok"] = false, ["order"] = "", ["useCase"] = "", ["version"] = "", ["rang"] = false, ["message"] = "" };
            try
            {
                if (!HasRight('I'))
                {
                    result["message"] = "You do not have permission to start a training.";
                    return result;
                }
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                if (!UseCaseFolderPattern.IsMatch(uc))
                {
                    result["message"] = "Pick a use case first.";
                    return result;
                }
                result["useCase"] = uc;
                Match vm = ModelFolderPattern.Match((version ?? "").Trim());
                int n;
                if (!vm.Success || !int.TryParse(vm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 1)
                {
                    result["message"] = "The export didn't say which version it made, so no training was started.";
                    return result;
                }
                string v = "v" + n.ToString(CultureInfo.InvariantCulture);
                result["version"] = v;

                int ep, size;
                if (!int.TryParse((epochs ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ep) || ep < 1 || ep > 300)
                {
                    result["message"] = "Epochs: a whole number from 1 to 300, please.";
                    return result;
                }
                if (!int.TryParse((imgSize ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out size) || size < 320 || size > 1280 || size % 32 != 0)
                {
                    result["message"] = "Image size: a multiple of 32 from 320 to 1280, please (640 is the tile size).";
                    return result;
                }
                string from = (startFrom ?? "").Trim();
                Match fm = StartFromPattern.Match(from);
                if (from.Length > 0 && (!fm.Success || !string.Equals(fm.Groups[1].Value, uc, StringComparison.OrdinalIgnoreCase)))
                {
                    result["message"] = "Start from: pick one of the " + uc + " models in the list.";
                    return result;
                }
                if (fm.Success) from = ModelsPrefix + uc + "/v" + int.Parse(fm.Groups[2].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                string name = CleanRunName(runName);

                if (!TrainingOpen())
                {
                    result["message"] = TrainingClosedText();
                    return result;
                }

                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                bool datasetThere = cloud.Files(DatasetPrefix + uc + "/").Any(f => string.Equals(f, v + ".zip", StringComparison.OrdinalIgnoreCase));
                if (!datasetThere)
                {
                    result["message"] = uc + " " + v + " isn't in the cloud, so no training was started. Export again.";
                    return result;
                }
                if (from.Length > 0 && cloud.Get(from + "/report.json") == null)
                {
                    result["message"] = "Start from " + from.Substring(from.LastIndexOf('/') + 1) + ": that model didn't finish training. Pick another.";
                    return result;
                }

                // one run per use case at a time: one going, or an order still waiting for the robot, stops a second
                TrainingState state = ReadTrainingState(cloud, uc);
                if (state.LastRun != null && state.LastRun["running"].ToBool())
                {
                    result["message"] = uc + " " + state.LastRun["version"].ToStr() + " is still training (" + state.LastRun["message"].ToStr() +
                                        "). Start the next one when it's finished.";
                    return result;
                }
                // An order of this use case the robot is about to take (made in the last few minutes) stops a second. One
                // older than that was missed - it came in just before 6 pm, or its doorbell failed - and nothing would ever
                // ring for it again (found in testing, 19 Oct 2026): the new order goes in beside it, and the job trains
                // the newer version (it has every Done photo) and drops the old order. Only this use case's own orders
                // count (PADDY_v5_..., not PADDY_2_v1_...).
                Regex ownOrder = new Regex("^" + Regex.Escape(uc) + "_v([0-9]{1,6})_([0-9]{8}_[0-9]{6})\\.json$", RegexOptions.IgnoreCase);
                DateTime utcNow = DateTime.UtcNow;
                string waiting = null, missed = null;
                foreach (string f in cloud.Files(OrdersPrefix).Where(f => f.IndexOf('/') < 0))
                {
                    Match om = ownOrder.Match(f);
                    DateTime at;
                    if (!om.Success || !DateTime.TryParseExact(om.Groups[2].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at)) continue;
                    if (utcNow - at < TimeSpan.FromMinutes(MissedOrderMinutes)) waiting = f;
                    else missed = "v" + om.Groups[1].Value;
                }
                if (waiting != null)
                {
                    result["message"] = "A training order for " + uc + " is already waiting for the robot (" + waiting + "). It starts within a few minutes.";
                    return result;
                }

                // The models (30 Nov 2026): the ones ticked on the use case's agent row (⚙ AI settings -> Training), one
                // after another, each with its estimate so the robot can skip one that would end after the VM switches off
                List<string> models = AgentTrainModels(CompFor(compCode), uc);
                Dictionary<string, int> minutes = ModelMinutes(cloud, uc);
                JObject plan = TrainPlan(models, minutes, LocalMinuteOfDay());
                if (plan["fit"].ToInt() == 0)
                {
                    result["message"] = "Too late today: " + (models.Count == 1 ? TrainModelName(models[0]) + " can't" : "none of the " + models.Count + " models can") +
                                        " finish before the VM switches itself off at 7 pm. Start the training tomorrow morning.";
                    return result;
                }
                JObject estimates = new JObject();
                foreach (JObject p in ((JArray)plan["models"]).OfType<JObject>()) estimates[p["id"].ToStr()] = p["minutes"].ToInt();

                DateTime utc = DateTime.UtcNow;
                JObject order = new JObject
                {
                    ["format"] = OrderFormat2,
                    ["use_case"] = uc,
                    ["version"] = n,
                    ["epochs"] = ep,
                    ["resolution"] = size,
                    ["start_from"] = from,
                    ["run_name"] = name,
                    ["requested_by"] = CallerUserId,
                    ["requested_at"] = utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    ["company"] = CompFor(compCode),
                    ["site"] = SiteName(),
                    ["models"] = new JArray(models),
                    ["estimates"] = estimates
                };
                result["models"] = models.Count;
                string orderName = OrdersPrefix + uc + "_" + v + "_" + utc.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".json";
                string ignored;
                if (!cloud.TryCreate(orderName, Encoding.UTF8.GetBytes(order.ToString(Formatting.Indented)), out ignored))
                {
                    result["message"] = "An order with the same name was made a moment ago. Wait a minute, then try again.";
                    return result;
                }
                result["order"] = orderName;

                // the doorbell; the order is already safe in the cloud, so a doorbell that fails is said, not undone
                string replaces = missed == null ? "" : " It replaces the " + uc + " " + missed + " order, which the robot never picked up.";
                try
                {
                    cloud.PutQueueMessage(DoorbellQueue, orderName);
                    result["rang"] = true;
                    List<string> skipped = ((JArray)plan["models"]).OfType<JObject>().Where(p => !p["fits"].ToBool()).Select(p => p["name"].ToStr()).ToList();
                    int fit = plan["fit"].ToInt();
                    result["message"] = uc + " " + v + " is on its way to the training robot" +
                                        (models.Count > 1 ? ": " + models.Count + " models, one after another." : ".") + replaces +
                                        " It starts within about a minute and takes about " + MinutesText(plan["minutes"].ToInt()) + "." +
                                        (skipped.Count > 0 ? " " + string.Join(" and ", skipped) + (skipped.Count > 1 ? " don't" : " doesn't") +
                                                             " fit before the VM switches off at 7 pm, so the robot will skip " + (skipped.Count > 1 ? "them" : "it") +
                                                             " and train " + (fit == 1 ? "1 model" : fit + " models") + "." : "");
                }
                catch (Exception ex)
                {
                    LogError("StartTraining (doorbell)", ex);
                    result["message"] = "The order is saved, but the training robot could not be woken (" + CleanMessage(ex) +
                                        "). Press Export & start training again in a few minutes.";
                }
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("StartTraining", ex);
                result["message"] = "The training could not be started: " + CleanMessage(ex);
            }
            return result;
        }

        // A run name for a file and a screen: printable characters only, 100 at most.
        private static string CleanRunName(string text)
        {
            string s = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            return s.Length > 100 ? s.Substring(0, 100).TrimEnd() : s;
        }

        // Set only by test harnesses (30 Nov 2026): the local time to work with, so the 6 pm rule and the 7 pm plan can be
        // tested at any hour
        private static DateTime? _localNowForTests = null;

        private static DateTime LocalNow()
        {
            return _localNowForTests ?? DateTime.UtcNow + LocalOffset;
        }

        // Before 18:00 local time: a training started now usually finishes before the VM's own 7 pm shutdown.
        private static bool TrainingOpen()
        {
            return LocalNow().TimeOfDay < LatestStart;
        }

        private static string TrainingClosedText()
        {
            return "Training can start until 6 pm, because the VM shuts down at 7. Export only works any time; start the training tomorrow.";
        }

        const int MaxRunsListed = 20;

        /// <summary>
        /// The Training runs tab: every training run of a use case, newest first, from the cloud's models/<UC>/v<N>/
        /// folders - a run the job reported on (status.json: stage, progress, the scores per epoch, the log's tail)
        /// or one trained by hand (report.json, with metrics.csv for the scores per epoch). onlyVersion "v6" gives just
        /// that run (the tab polls the run that is going). Needs S.
        ///   ok / denied / configured / message / useCase / running (one of them is going) /
        ///   classes [{code, name, colour}] (Manage classes order) /
        ///   runs [{version, photos, byRobot, stage, message, running, stopped, error, startedText, updatedText,
        ///          elapsedMinutes, epoch, epochs, requestedBy, vm {startedByJob, stopped, note},
        ///          history [{epoch, map50, precision, recall}], logTail [], final {map50, found, of, wrong,
        ///          perClass {code: map50}, epochsRun, trainMinutes} or null}]
        /// </summary>
        public JObject GetTrainingRuns(string compCode, string useCase, string onlyVersion)
        {
            JObject result = new JObject
            {
                ["ok"] = false, ["denied"] = false, ["configured"] = false, ["message"] = "", ["useCase"] = "",
                ["running"] = false, ["classes"] = new JArray(), ["runs"] = new JArray()
            };
            try
            {
                if (!HasRight('S'))
                {
                    result["denied"] = true;
                    result["message"] = "You do not have access to labelling.";
                    return result;
                }
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                if (!UseCaseFolderPattern.IsMatch(uc))
                {
                    result["ok"] = true;
                    result["message"] = "Pick a use case.";
                    return result;
                }
                result["useCase"] = uc;
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                result["configured"] = cloud != null;
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }

                string prefix = ModelsPrefix + uc + "/";
                List<int> versions = new List<int>();
                foreach (string folder in cloud.Folders(prefix))
                {
                    Match m = ModelFolderPattern.Match(folder);
                    int n;
                    if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n)) versions.Add(n);
                }
                Match only = ModelFolderPattern.Match((onlyVersion ?? "").Trim());
                if (only.Success)
                {
                    int wanted = int.Parse(only.Groups[1].Value, CultureInfo.InvariantCulture);
                    versions = versions.Where(n => n == wanted).ToList();
                }

                JArray runs = new JArray();
                HashSet<string> codes = new HashSet<string>(StringComparer.Ordinal);
                foreach (int n in versions.OrderByDescending(x => x).Take(MaxRunsListed))
                {
                    JObject run = ReadRun(cloud, uc, "v" + n.ToString(CultureInfo.InvariantCulture));
                    if (run == null) continue;
                    runs.Add(run);
                    if (run["final"] is JObject fin && fin["perClass"] is JObject pc)
                    {
                        foreach (JProperty p in pc.Properties()) codes.Add(p.Name);
                    }
                }
                result["runs"] = runs;
                result["running"] = runs.OfType<JObject>().Any(r => r["running"].ToBool());
                result["classes"] = new JArray(ExportClassList(CompFor(compCode), uc, codes).Select(c => new JObject
                {
                    ["code"] = c.Code, ["name"] = c.Name, ["colour"] = c.Colour
                }));
                // several models in a run (30 Nov 2026): the colour of each model, the use case's model in use, and whether
                // this user may press Use this model (the right to start a training)
                result["catalogue"] = TrainCatalogueJson();
                result["inUse"] = InUseJson(cloud, CompFor(compCode), uc, runs);
                result["readOnly"] = !HasRight('I');
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetTrainingRuns", ex);
                result["message"] = "The training runs could not be read: " + CleanMessage(ex);
            }
            return result;
        }

        // One run, from its folder in the cloud; null when nothing is there to show (a hand run that never finished).
        // Every run lists its models (30 Nov 2026): models [{id, name, stage (waiting / training / scoring / finished /
        // failed / not_run), message, error, history, epoch, epochs, elapsedMinutes, estMinutes, startMin, endMin (local
        // minutes of the day), logTail, final}]; final is then the best model's. A run of several models has them in its
        // status.json ("models"), each model's files in its own folder; a run from before is one RF-DETR Medium, its
        // report.json in the run's folder itself. startMin / nowMin / vmOffMin: Train the model's timeline.
        private static JObject ReadRun(CloudStore cloud, string useCase, string version)
        {
            string prefix = ModelsPrefix + useCase + "/" + version + "/";
            JObject status = ParseJson(cloud.Get(prefix + "status.json"));
            JArray statusModels = status == null ? null : status["models"] as JArray;
            bool several = statusModels != null && statusModels.Count > 0;
            JObject report = several ? null : ParseJson(cloud.Get(prefix + "report.json"));
            if (status == null && report == null) return null;
            JObject run = ReadRunHead(cloud, useCase, version, prefix, status, report);
            bool live = run["running"].ToBool();
            JArray models = new JArray();
            if (several)
            {
                foreach (JObject m in statusModels.OfType<JObject>()) models.Add(ModelJson(cloud, prefix, m, live, run["error"].ToStr()));
                JObject best = models.OfType<JObject>()
                    .Where(m => m["stage"].ToStr() == "finished" && m["final"] is JObject f && f["map50"] != null && f["map50"].Type != JTokenType.Null)
                    .OrderByDescending(m => m["final"]["map50"].Value<double>()).FirstOrDefault();
                run["final"] = best == null ? null : best["final"].DeepClone();
            }
            else
            {
                run["final"] = report == null ? null : FinalJson(report);
                models.Add(OneModelJson(run, status));
            }
            run["models"] = models;
            // Compare their boxes: a run of several models keeps each finished model's boxes on the test tiles
            run["hasBoxes"] = several && models.OfType<JObject>().Any(m => m["stage"].ToStr() == "finished");
            run["startMin"] = status == null ? JValue.CreateNull() : LocalMinuteOf(status["started"]);
            run["nowMin"] = LocalMinuteOfDay();
            run["vmOffMin"] = VmOffMinute;
            return run;
        }

        // A run of several models: one model's part of status.json -> Train the model's shape. A model the VM was still on
        // when the run went quiet or ended shows as failed; one still waiting, as not trained.
        private static JObject ModelJson(CloudStore cloud, string prefix, JObject m, bool live, string runError)
        {
            string id = m["id"].ToStr().Trim();
            string stage = m["stage"].ToStr().Trim();
            string shown = stage == "preparing" ? "training" : stage == "uploading" ? "scoring" : stage == "skipped" ? "not_run" : stage;
            string message = m["message"].ToStr(), error = m["error"].ToStr();
            if (!live && (shown == "training" || shown == "scoring"))
            {
                shown = "failed";
                if (error.Length == 0) error = runError.Length > 0 ? runError : "The run stopped before this model finished.";
            }
            else if (!live && shown == "waiting")
            {
                shown = "not_run";
                message = "Not trained: the run stopped before its turn.";
            }
            JObject final = null;
            if (shown == "finished")
            {
                JObject res = m["result"] as JObject;
                if (res != null && res["map50"] != null) final = SummaryFinal(res);
                else
                {
                    JObject report = ModelIdPattern.IsMatch(id) ? ParseJson(cloud.Get(prefix + id + "/report.json")) : null;
                    if (report != null) final = FinalJson(report);
                }
            }
            string name = m["name"].ToStr().Trim();
            return new JObject
            {
                ["id"] = id,
                ["name"] = name.Length > 0 ? name : TrainModelName(id),
                ["stage"] = shown,
                ["message"] = message,
                ["error"] = error,
                ["history"] = new JArray((m["history"] as JArray ?? new JArray()).OfType<JObject>().Select(HistoryRow)),
                ["epoch"] = m["epoch"].ToInt(),
                ["epochs"] = m["epochs"].ToInt(),
                ["elapsedMinutes"] = m["elapsed_minutes"].ToInt(),
                ["estMinutes"] = m["est_minutes"] == null || m["est_minutes"].Type == JTokenType.Null ? JValue.CreateNull() : (JToken)m["est_minutes"].ToInt(),
                ["startMin"] = LocalMinuteOf(m["started"]),
                ["endMin"] = shown == "not_run" ? JValue.CreateNull() : LocalMinuteOf(m["finished"]),
                ["logTail"] = new JArray((m["log_tail"] as JArray ?? new JArray()).Select(t => t.ToStr()).Where(t => t.Trim().Length > 0)),
                ["final"] = final
            };
        }

        // A run from before 30 Nov 2026: its one model, RF-DETR Medium, from the run itself
        private static JObject OneModelJson(JObject run, JObject status)
        {
            bool live = run["running"].ToBool();
            string stage = run["stage"].ToStr();
            string shown = live ? (stage == "training" ? "training" : stage == "scoring" || stage == "uploading" ? "scoring" : "waiting")
                         : stage == "finished" && run["final"] is JObject ? "finished" : "failed";
            return new JObject
            {
                ["id"] = DefaultTrainModel,
                ["name"] = TrainModelName(DefaultTrainModel),
                ["stage"] = shown,
                ["message"] = run["message"].ToStr(),
                ["error"] = run["error"].ToStr(),
                ["history"] = run["history"] == null ? new JArray() : run["history"].DeepClone(),
                ["epoch"] = run["epoch"].ToInt(),
                ["epochs"] = run["epochs"].ToInt(),
                ["elapsedMinutes"] = run["elapsedMinutes"].ToInt(),
                ["estMinutes"] = JValue.CreateNull(),
                ["startMin"] = status == null ? JValue.CreateNull() : LocalMinuteOf(status["started"]),
                ["endMin"] = status == null ? JValue.CreateNull() : LocalMinuteOf(status["finished"]),
                ["logTail"] = run["logTail"] == null ? new JArray() : run["logTail"].DeepClone(),
                ["final"] = run["final"] == null || run["final"].Type == JTokenType.Null ? null : run["final"].DeepClone()
            };
        }

        // vm_train.py's summary of a model (status.json models[].result) -> the final numbers, as FinalJson gives them
        private static JObject SummaryFinal(JObject res)
        {
            JObject perClass = new JObject();
            JObject pc = res["per_class"] as JObject;
            if (pc != null)
            {
                foreach (JProperty p in pc.Properties()) perClass[p.Name] = Score(p.Value);
            }
            return new JObject
            {
                ["map50"] = Score(res["map50"]),
                ["found"] = res["found"] == null ? JValue.CreateNull() : res["found"],
                ["of"] = res["of"] == null ? JValue.CreateNull() : res["of"],
                ["wrong"] = res["wrong"] == null ? JValue.CreateNull() : res["wrong"],
                ["perClass"] = perClass,
                ["epochsRun"] = res["epochs_run"] == null ? JValue.CreateNull() : res["epochs_run"],
                ["trainMinutes"] = Score(res["train_minutes"]),
                ["msPerTile"] = MsPerTile(res["ms_per_tile"])
            };
        }

        // "46.2" ms a tile -> 46; null when unknown
        private static JToken MsPerTile(JToken t)
        {
            if (t == null || (t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) return JValue.CreateNull();
            double x = t.Value<double>();
            return double.IsNaN(x) || x <= 0 ? JValue.CreateNull() : (JToken)(int)Math.Round(x);
        }

        // The part of a run every run has (its folder, photos, and what status.json or report.json says of it)
        private static JObject ReadRunHead(CloudStore cloud, string useCase, string version, string prefix, JObject status, JObject report)
        {
            JObject manifest = ParseJson(cloud.Get(DatasetPrefix + useCase + "/" + version + ".json"));
            JToken photos = manifest == null ? null : manifest.SelectToken("counts.photos");

            JToken testPhotos = manifest == null ? null : manifest.SelectToken("counts.val.photos");
            JObject run = new JObject
            {
                ["version"] = version,
                ["photos"] = photos == null || photos.Type == JTokenType.Null ? JValue.CreateNull() : photos,
                // how many of them were kept back to test the models on (Train the model's "on the test photo(s)")
                ["testPhotos"] = testPhotos == null || testPhotos.Type == JTokenType.Null ? JValue.CreateNull() : testPhotos,
                ["byRobot"] = status != null
            };
            if (status != null)
            {
                JObject s = RunJson(version, status);
                foreach (KeyValuePair<string, JToken> kv in s) run[kv.Key] = kv.Value;
                run["elapsedMinutes"] = status["elapsed_minutes"] == null ? 0 : status["elapsed_minutes"].ToInt();
                run["epoch"] = status["epoch"].ToInt();
                run["epochs"] = status["epochs"].ToInt();
                run["requestedBy"] = status.SelectToken("requested.by").ToStr();
                JObject vm = status["vm"] as JObject;
                run["vm"] = vm == null ? null : new JObject
                {
                    ["startedByJob"] = vm["started_by_job"], ["stopped"] = vm["stopped"], ["note"] = vm["note"].ToStr()
                };
                run["history"] = new JArray((status["history"] as JArray ?? new JArray()).OfType<JObject>().Select(HistoryRow));
                run["logTail"] = new JArray((status["log_tail"] as JArray ?? new JArray()).Select(t => t.ToStr()).Where(t => t.Trim().Length > 0));
            }
            else
            {
                run["stage"] = "finished";
                run["message"] = "";
                run["running"] = false;
                run["stopped"] = false;
                run["error"] = "";
                run["startedText"] = DayTimeText(report["started"]);
                run["updatedText"] = "";
                run["elapsedMinutes"] = 0;
                run["epoch"] = 0;
                run["epochs"] = report.SelectToken("model.max_epochs").ToInt();
                run["requestedBy"] = "";
                run["vm"] = null;
                run["history"] = MetricsHistory(cloud.Get(prefix + "metrics.csv"));
                run["logTail"] = new JArray();
            }
            return run;
        }

        // The scores of one finished epoch, for the chart
        private static JObject HistoryRow(JObject e)
        {
            return new JObject
            {
                ["epoch"] = e["epoch"].ToInt(), ["map50"] = Score(e["map50"]), ["precision"] = Score(e["precision"]), ["recall"] = Score(e["recall"])
            };
        }

        // RF-DETR's metrics.csv (one row per logged step; a validated epoch's row has val/mAP_50) -> the rows the chart
        // wants, one per epoch. For the runs trained by hand before the job existed; the job's runs carry the same in
        // status.json.
        private static JArray MetricsHistory(byte[] csv)
        {
            JArray rows = new JArray();
            if (csv == null) return rows;
            string[] lines = Encoding.UTF8.GetString(csv).Split('\n');
            if (lines.Length < 2) return rows;
            List<string> head = lines[0].Trim().Split(',').Select(h => h.Trim()).ToList();
            int iEpoch = head.IndexOf("epoch"), iMap = head.IndexOf("val/mAP_50"), iPrec = head.IndexOf("val/precision"), iRec = head.IndexOf("val/recall");
            if (iEpoch < 0 || iMap < 0) return rows;
            SortedDictionary<int, JObject> byEpoch = new SortedDictionary<int, JObject>();
            foreach (string line in lines.Skip(1))
            {
                string[] cells = line.Trim().Split(',');
                if (cells.Length <= Math.Max(iEpoch, iMap)) continue;
                double epoch, map;
                if (!double.TryParse(cells[iEpoch], NumberStyles.Float, CultureInfo.InvariantCulture, out epoch)) continue;
                if (!double.TryParse(cells[iMap], NumberStyles.Float, CultureInfo.InvariantCulture, out map)) continue;
                JObject row = new JObject { ["epoch"] = (int)epoch + 1, ["map50"] = Math.Round(map, 4) };
                double x;
                row["precision"] = iPrec >= 0 && iPrec < cells.Length && double.TryParse(cells[iPrec], NumberStyles.Float, CultureInfo.InvariantCulture, out x) ? (JToken)Math.Round(x, 4) : JValue.CreateNull();
                row["recall"] = iRec >= 0 && iRec < cells.Length && double.TryParse(cells[iRec], NumberStyles.Float, CultureInfo.InvariantCulture, out x) ? (JToken)Math.Round(x, 4) : JValue.CreateNull();
                byEpoch[(int)epoch] = row;
            }
            foreach (JObject row in byEpoch.Values) rows.Add(row);
            return rows;
        }

        // report.json (train_rfdetr.py) -> the final numbers of a run
        private static JObject FinalJson(JObject report)
        {
            JObject best = report.SelectToken("score.best_point") as JObject ?? new JObject();
            JObject perClass = new JObject();
            JObject classes = report.SelectToken("score.classes") as JObject;
            if (classes != null)
            {
                foreach (JProperty p in classes.Properties()) perClass[p.Name] = Score(p.Value is JObject c ? c["mAP50"] : null);
            }
            return new JObject
            {
                ["map50"] = Score(report.SelectToken("score.mAP50")),
                ["found"] = best["found"] == null ? JValue.CreateNull() : best["found"],
                ["of"] = best["of"] == null ? JValue.CreateNull() : best["of"],
                ["wrong"] = best["wrong"] == null ? JValue.CreateNull() : best["wrong"],
                ["perClass"] = perClass,
                ["epochsRun"] = report.SelectToken("model.epochs_run") == null ? JValue.CreateNull() : report.SelectToken("model.epochs_run"),
                ["trainMinutes"] = Score(report.SelectToken("model.train_minutes")),
                ["msPerTile"] = MsPerTile(report.SelectToken("model.ms_per_tile"))
            };
        }

        // A number from the cloud's JSON, rounded; null when missing or NaN (a class with no test boxes has no score)
        private static JToken Score(JToken t)
        {
            if (t == null || (t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) return JValue.CreateNull();
            double x = t.Value<double>();
            return double.IsNaN(x) || double.IsInfinity(x) ? JValue.CreateNull() : (JToken)Math.Round(x, 4);
        }

        // What the Export tab shows about training for a use case: the models that finished (newest first, for Start
        // from) and the newest run the job reported on (status.json), with whether it is still going.
        private sealed class TrainingState
        {
            public JArray Models = new JArray();     // {version, key, atText, map50}
            public JObject LastRun;                  // {version, stage, message, running, error, map50, startedText, updatedText} or null
        }

        private static TrainingState ReadTrainingState(CloudStore cloud, string useCase)
        {
            TrainingState state = new TrainingState();
            string prefix = ModelsPrefix + useCase + "/";
            List<int> versions = new List<int>();
            foreach (string folder in cloud.Folders(prefix))
            {
                Match m = ModelFolderPattern.Match(folder);
                int n;
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n)) versions.Add(n);
            }
            foreach (int n in versions.OrderByDescending(x => x))
            {
                string v = "v" + n.ToString(CultureInfo.InvariantCulture);
                JObject status = null;
                bool statusRead = false;
                if (state.LastRun == null)
                {
                    status = ParseJson(cloud.Get(prefix + v + "/status.json"));
                    statusRead = true;
                    if (status != null) state.LastRun = RunJson(v, status);
                }
                if (state.Models.Count < MaxModelsOffered)
                {
                    // a run of several models (30 Nov 2026): each finished one, in the run's order; a run from before: its
                    // one RF-DETR Medium, from report.json in the run's folder
                    if (!statusRead) status = ParseJson(cloud.Get(prefix + v + "/status.json"));
                    JArray several = status == null ? null : status["models"] as JArray;
                    if (several != null && several.Count > 0)
                    {
                        foreach (JObject m in several.OfType<JObject>().Where(x => x["stage"].ToStr() == "finished"))
                        {
                            string id = m["id"].ToStr().Trim();
                            JToken score = m.SelectToken("result.map50");
                            double map50 = score != null && (score.Type == JTokenType.Float || score.Type == JTokenType.Integer) ? score.Value<double>() : double.NaN;
                            state.Models.Add(new JObject
                            {
                                ["version"] = v,
                                ["model"] = id,
                                ["modelName"] = TrainModelName(id),
                                ["key"] = prefix + v + "/" + id,
                                ["atText"] = DayText(m["finished"] != null && m["finished"].Type != JTokenType.Null ? m["finished"] : status["started"]),
                                ["map50"] = double.IsNaN(map50) ? JValue.CreateNull() : (JToken)Math.Round(map50, 3)
                            });
                        }
                    }
                    else
                    {
                        JObject report = ParseJson(cloud.Get(prefix + v + "/report.json"));
                        if (report != null)
                        {
                            JToken score = report.SelectToken("score.mAP50");
                            double map50 = score != null && (score.Type == JTokenType.Float || score.Type == JTokenType.Integer)
                                ? score.Value<double>() : double.NaN;                  // NaN: no test boxes, no score
                            state.Models.Add(new JObject
                            {
                                ["version"] = v,
                                ["model"] = DefaultTrainModel,
                                ["modelName"] = TrainModelName(DefaultTrainModel),
                                ["key"] = prefix + v,
                                ["atText"] = DayText(report["started"]),
                                ["map50"] = double.IsNaN(map50) ? JValue.CreateNull() : (JToken)Math.Round(map50, 3)
                            });
                        }
                    }
                }
                if (state.LastRun != null && state.Models.Count >= MaxModelsOffered) break;
            }
            return state;
        }

        // status.json -> what the tab needs. "Running" = not ended, and heard from in the last half hour.
        private static JObject RunJson(string version, JObject status)
        {
            string stage = status["stage"].ToStr();
            DateTime updated;                                   // the job and the VM write it in UTC ("...Z")
            bool fresh = ParseTime(status["updated"], out updated) && updated.Kind == DateTimeKind.Utc
                         && DateTime.UtcNow - updated < TimeSpan.FromMinutes(StaleMinutes);
            JToken map50 = status.SelectToken("result.map50");
            return new JObject
            {
                ["version"] = version,
                ["stage"] = stage,
                ["message"] = status["message"].ToStr(),
                ["running"] = !EndStages.Contains(stage) && fresh,
                ["stopped"] = !EndStages.Contains(stage) && !fresh,       // went silent without saying it ended
                ["error"] = status["error"].ToStr(),
                ["map50"] = map50 == null || map50.Type == JTokenType.Null ? JValue.CreateNull() : map50,
                // a run of several models (30 Nov 2026): the best one's name ("" for a run of one model from before)
                ["bestName"] = status["models"] is JArray ms && ms.Count > 1 ? status.SelectToken("result.name").ToStr() : "",
                ["startedText"] = DayTimeText(status["started"]),
                ["updatedText"] = DayTimeText(status["updated"])
            };
        }

        // "2026-10-16T06:48:34Z" (or a date token, as JObject.Parse makes of it) -> "16 Oct 2026"
        private static string DayText(JToken token)
        {
            DateTime t;
            return ParseTime(token, out t) ? t.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : "";
        }

        // -> "16 Oct, 2:48 PM" in local time
        private static string DayTimeText(JToken token)
        {
            DateTime t;
            return ParseTime(token, out t) ? (t.Kind == DateTimeKind.Utc ? t + LocalOffset : t).ToString("d MMM, h:mm tt", CultureInfo.InvariantCulture) : "";
        }

        private static bool ParseTime(JToken token, out DateTime t)
        {
            t = DateTime.MinValue;
            if (token == null || token.Type == JTokenType.Null) return false;
            if (token.Type == JTokenType.Date)
            {
                t = token.Value<DateTime>();
                return true;
            }
            string s = token.ToString();
            if (s.EndsWith("Z", StringComparison.Ordinal))
            {
                return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t);
            }
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out t);
        }
    }
}

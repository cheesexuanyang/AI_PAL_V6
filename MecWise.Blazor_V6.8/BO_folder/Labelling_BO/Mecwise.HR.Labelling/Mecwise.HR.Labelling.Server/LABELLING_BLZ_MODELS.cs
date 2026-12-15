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
    // Several models in one training run (the boss's ask of 23 Nov 2026: train several detection models on the same
    // training set, compare them, use the best; the user's design agreed 24 Nov; phase 1 - the RF-DETR sizes - built
    // 30 Nov 2026). SPEC.md, "Several models in one run".
    //
    //   - ⚙ AI settings -> Training keeps the models to train on the use case's agent row (TRAIN_SETTINGS "trainModels",
    //     ids in the list's order; a row without it trains RF-DETR Medium alone, as before). Only there: Build training set
    //     shows them and can't change them (the user's call, 24 Nov).
    //   - Export & train sends them in the order (mecwise-train-order/2, with each model's estimate in minutes); the robot
    //     trains them one after another on the GPU VM and skips a model that would end after the VM switches itself off
    //     (never cut off halfway). One folder per model: models/<USE_CASE>/v<N>/<model id>/.
    //   - Train the model shows the run's models side by side (status.json "models"); Compare their boxes reads each
    //     model's boxes.json and the test tiles (models/<USE_CASE>/v<N>/test_tiles/); Use this model keeps the pick as the
    //     row's model in use, "v<N>/<model id>" ("v8" alone, from before, is that run's RF-DETR Medium).
    //   - Old runs (v2-v8: one RF-DETR Medium, its files in the run's folder itself) read as runs of one model.
    // The formats: C:\AI_PAL_V5\_build_multi_model\CONTRACT.md while building, then BO_folder\Training\TRAIN_JOB.md.
    public partial class LABELLING_BLZ
    {
        sealed class TrainModelInfo
        {
            public string Id, Name, About, Speed, Colour;
            public int Minutes;          // a first guess for one model's turn (getting ready, training, scoring, saving)
            public bool Offered;         // in ⚙ AI settings' list (phase 1: RF-DETR Medium and Large)
        }

        const string DefaultTrainModel = "rfdetr-medium";
        const string OrderFormat2 = "mecwise-train-order/2";
        const int MaxTrainModels = 6;
        // The VM's day (local time, the robot's clock): about 5 minutes to start the VM and check the GPU before the first
        // model; the robot starts no model that would end after 18:50 (its FINISH_BY: 10 minutes before the VM's own 7 pm
        // switch-off); the VM costs about $0.75 an hour while it runs.
        const int VmReadyMinutes = 5;
        const int VmOffMinute = 19 * 60;
        const int FinishByMinute = 18 * 60 + 50;
        const double VmDollarsPerHour = 0.75;
        const int MinutesRunsLooked = 6;          // the newest runs a model's estimate is worked out from
        const int MaxBoxTiles = 300;              // Compare their boxes: tiles sent at most

        // The colours follow the model, never its rank (the dataviz palette's slots 1-3, checked with its validator on
        // 23 Nov 2026; D-FINE M keeps slot 3 for phase 2). Nano and Small aren't offered, so they have none.
        static readonly TrainModelInfo[] TrainModelList =
        {
            new TrainModelInfo { Id = "rfdetr-medium", Name = "RF-DETR Medium", About = "Today's model: a good balance of speed and accuracy.",
                                 Speed = "Medium speed", Colour = "#2a78d6", Minutes = 35, Offered = true },
            // At our 640 px tiles Large has Medium's build (33.5M parameters each in rfdetr 1.11.2, measured 30 Nov 2026): it
            // differs by its pretrained weights, so it isn't slower - the prototype's "about twice as slow" was a guess
            new TrainModelInfo { Id = "rfdetr-large", Name = "RF-DETR Large", About = "Starts from RF-DETR's largest pretrained weights; at our tile size, as fast as Medium.",
                                 Speed = "Medium speed", Colour = "#eb6834", Minutes = 40, Offered = true },
            // D-FINE M (phase 2, 7 Dec 2026): another maker's model, trained by train_dfine.py in its own Python on the VM, from
            // D-FINE's COCO weights (its makers say their Objects365 ones may not be cleared for commercial use). Colour = slot 3,
            // kept for it since 23 Nov. First guess 100 min: the VM test measured 2.0 min an epoch on the T4 (RF-DETR Medium ~1)
            new TrainModelInfo { Id = "dfine-m", Name = "D-FINE M", About = "A different maker's model, said to be strong on small defects.",
                                 Speed = "Medium speed", Colour = "#1baf7a", Minutes = 100, Offered = true },
            new TrainModelInfo { Id = "rfdetr-nano", Name = "RF-DETR Nano", About = "The smallest RF-DETR.", Speed = "Fast", Colour = "", Minutes = 20, Offered = false },
            new TrainModelInfo { Id = "rfdetr-small", Name = "RF-DETR Small", About = "A small RF-DETR.", Speed = "Fast", Colour = "", Minutes = 25, Offered = false }
        };

        static readonly Regex ModelInUsePattern = new Regex("^v([0-9]{1,6})(?:/([a-z0-9-]{1,40}))?$");
        static readonly Regex ModelIdPattern = new Regex("^[a-z0-9-]{1,40}$");
        static readonly Regex TileNamePattern = new Regex("^[A-Za-z0-9._-]{1,200}\\.jpg$", RegexOptions.IgnoreCase);
        static readonly Regex TileRowColPattern = new Regex("^(.+)__r([0-9]{1,4})c([0-9]{1,4})\\.jpg$", RegexOptions.IgnoreCase);

        private static TrainModelInfo TrainModelOf(string id)
        {
            return TrainModelList.FirstOrDefault(m => m.Id == (id ?? "").Trim());
        }

        private static string TrainModelName(string id)
        {
            TrainModelInfo m = TrainModelOf(id);
            return m != null ? m.Name : (id ?? "").Trim();
        }

        // The row's "trainModels": the offered models it ticks, in the list's order. A row without them (every row before
        // 30 Nov 2026), or with none left that the list offers, trains RF-DETR Medium alone, as before.
        private static List<string> RowTrainModels(JToken ticks)
        {
            HashSet<string> wanted = new HashSet<string>(StringComparer.Ordinal);
            JArray list = ticks as JArray;
            if (list != null)
            {
                foreach (JToken t in list) wanted.Add(t.ToStr().Trim());
            }
            List<string> ids = TrainModelList.Where(m => m.Offered && wanted.Contains(m.Id)).Select(m => m.Id).ToList();
            return ids.Count > 0 ? ids : new List<string> { DefaultTrainModel };
        }

        // What is wrong with the row's "trainModels", in one sentence; "" when nothing is (missing = RF-DETR Medium).
        private static string TrainModelsTrouble(JToken ticks)
        {
            if (ticks == null || ticks.Type == JTokenType.Null) return "";
            JArray list = ticks as JArray;
            if (list == null) return "Models to train could not be read";
            if (list.Count == 0) return "Tick at least one model to train";
            if (list.Count > MaxTrainModels) return "Tick at most " + MaxTrainModels + " models to train";
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken t in list)
            {
                string id = t.ToStr().Trim();
                TrainModelInfo m = TrainModelOf(id);
                if (m == null || !m.Offered) return "\"" + id + "\" is not a model the training robot can train";
                if (!seen.Add(id)) return m.Name + " is ticked twice";
            }
            return "";
        }

        // The row's model in use: "v11/rfdetr-large", or "v8" from before (that run's RF-DETR Medium). False when it says
        // nothing or can't be read.
        private static bool ParseModelInUse(string text, out string version, out string model)
        {
            version = "";
            model = "";
            Match m = ModelInUsePattern.Match((text ?? "").Trim());
            if (!m.Success) return false;
            version = "v" + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            model = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value : DefaultTrainModel;
            return true;
        }

        // The models a use case trains: those ticked on its agent row; RF-DETR Medium alone when it has no row (the + New
        // page's Export tab, or a company without the agent) or the row ticks none.
        private List<string> AgentTrainModels(string comp, string useCase)
        {
            try
            {
                JArray rows;
                if (TrainSettingsTrouble(0).Length == 0 && TrainRows(comp).TryGetValue(useCase, out rows) && rows.Count > 0)
                {
                    return RowTrainModels(rows.OfType<JObject>().First()["trainModels"]);
                }
            }
            catch (Exception ex)
            {
                LogError("AgentTrainModels", ex);
            }
            return new List<string> { DefaultTrainModel };
        }

        // 105 -> "1 h 45 min", 35 -> "35 min"
        private static string MinutesText(int minutes)
        {
            minutes = Math.Max(0, minutes);
            return minutes >= 60 ? (minutes / 60).ToString(CultureInfo.InvariantCulture) + " h " + (minutes % 60).ToString("00", CultureInfo.InvariantCulture) + " min"
                                 : minutes.ToString(CultureInfo.InvariantCulture) + " min";
        }

        private static string ModelInUseTrouble(JToken t)
        {
            string text = t.ToStr().Trim();
            string v, id;
            if (text.Length == 0) return "";
            return ParseModelInUse(text, out v, out id) ? "" : "Model in use \"" + text + "\" could not be read. Pick one in the list";
        }

        // ---- how long each model takes, and what fits before the VM switches off

        // About how long each model's turn takes for a use case, in whole minutes: the middle one of its last three turns
        // in the newest runs (status.json models[] started -> finished; a run of one model from before 30 Nov 2026:
        // report.json's training minutes + 4 for getting ready, scoring and saving), else the list's first guess.
        private static Dictionary<string, int> ModelMinutes(CloudStore cloud, string useCase)
        {
            Dictionary<string, List<double>> seen = new Dictionary<string, List<double>>(StringComparer.Ordinal);
            Action<string, double> add = (id, minutes) =>
            {
                if (minutes <= 0 || minutes > 600) return;
                List<double> l;
                if (!seen.TryGetValue(id, out l)) seen[id] = l = new List<double>();
                if (l.Count < 3) l.Add(minutes);
            };
            if (cloud != null && UseCaseFolderPattern.IsMatch(useCase ?? ""))
            {
                try
                {
                    string prefix = ModelsPrefix + useCase + "/";
                    foreach (int n in RunVersions(cloud, prefix).Take(MinutesRunsLooked))
                    {
                        string v = "v" + n.ToString(CultureInfo.InvariantCulture);
                        JObject status = ParseJson(cloud.Get(prefix + v + "/status.json"));
                        JArray models = status == null ? null : status["models"] as JArray;
                        if (models != null && models.Count > 0)
                        {
                            foreach (JObject m in models.OfType<JObject>())
                            {
                                DateTime a, b;
                                if (m["stage"].ToStr() == "finished" && ParseTime(m["started"], out a) && ParseTime(m["finished"], out b))
                                {
                                    add(m["id"].ToStr(), (b - a).TotalMinutes);
                                }
                            }
                            continue;
                        }
                        JObject report = ParseJson(cloud.Get(prefix + v + "/report.json"));
                        JToken train = report == null ? null : report.SelectToken("model.train_minutes");
                        if (train != null && (train.Type == JTokenType.Float || train.Type == JTokenType.Integer))
                        {
                            add(DefaultTrainModel, train.Value<double>() + 4);
                        }
                    }
                }
                catch
                {
                    // an estimate is no reason to fail a screen: the first guesses stand in
                }
            }
            Dictionary<string, int> result = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (TrainModelInfo m in TrainModelList)
            {
                List<double> l;
                if (seen.TryGetValue(m.Id, out l) && l.Count > 0)
                {
                    List<double> sorted = l.OrderBy(x => x).ToList();
                    result[m.Id] = Math.Max(1, (int)Math.Ceiling(sorted[sorted.Count / 2]));
                }
                else
                {
                    result[m.Id] = m.Minutes;
                }
            }
            return result;
        }

        // The run folders of a use case (models/<USE_CASE>/v<N>/), newest first
        private static List<int> RunVersions(CloudStore cloud, string prefix)
        {
            List<int> versions = new List<int>();
            foreach (string folder in cloud.Folders(prefix))
            {
                Match m = ModelFolderPattern.Match(folder);
                int n;
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n)) versions.Add(n);
            }
            return versions.OrderByDescending(x => x).ToList();
        }

        // A run started at nowMinute (local minutes of the day), its models one after another: which end before the robot's
        // 18:50 limit (a model that wouldn't is skipped, and a shorter one after it may still fit), when it would be done,
        // and by when a run has to start for all of them to fit.
        //   models [{id, name, colour, minutes, fits}], fit (how many), minutes (the VM's time for those), dollars,
        //   doneBy / startBy (local minutes of the day), doneByText / startByText ("4:35 pm")
        private static JObject TrainPlan(List<string> ids, Dictionary<string, int> minutes, int nowMinute)
        {
            int t = nowMinute + VmReadyMinutes, all = VmReadyMinutes, fit = 0, vm = VmReadyMinutes;
            JArray list = new JArray();
            foreach (string id in ids)
            {
                TrainModelInfo info = TrainModelOf(id);
                int m;
                if (!minutes.TryGetValue(id, out m)) m = info != null ? info.Minutes : 35;
                all += m;
                bool fits = t + m <= FinishByMinute;
                if (fits)
                {
                    t += m;
                    vm += m;
                    fit++;
                }
                list.Add(new JObject
                {
                    ["id"] = id, ["name"] = TrainModelName(id), ["colour"] = info != null ? info.Colour : "", ["minutes"] = m, ["fits"] = fits
                });
            }
            return new JObject
            {
                ["models"] = list, ["fit"] = fit, ["minutes"] = vm,
                // rounded as the panel's script rounds (half up), so both screens say the same cents
                ["dollars"] = Math.Round(vm / 60.0 * VmDollarsPerHour, 2, MidpointRounding.AwayFromZero),
                ["doneBy"] = t, ["doneByText"] = ClockText(t, true),
                ["startBy"] = FinishByMinute - all, ["startByText"] = ClockText(FinishByMinute - all, false),
                ["allMinutes"] = all
            };
        }

        // Local minutes of the day -> "4:35 pm": up to the next 5 minutes for a time something should be done by, down to
        // the last 5 for a time to start by
        private static string ClockText(int minuteOfDay, bool roundUp)
        {
            int n = roundUp ? (int)Math.Ceiling(minuteOfDay / 5.0) * 5 : (int)Math.Floor(minuteOfDay / 5.0) * 5;
            n = ((n % 1440) + 1440) % 1440;
            int h = n / 60, mm = n % 60;
            return ((h % 12) == 0 ? 12 : h % 12).ToString(CultureInfo.InvariantCulture) + ":" + mm.ToString("00", CultureInfo.InvariantCulture) + (h < 12 ? " am" : " pm");
        }

        private static int LocalMinuteOfDay()
        {
            TimeSpan t = LocalNow().TimeOfDay;
            return (int)Math.Floor(t.TotalMinutes);
        }

        // A UTC time from the cloud's JSON -> local minutes of the day; null when there is none
        private static JToken LocalMinuteOf(JToken token)
        {
            DateTime t;
            if (!ParseTime(token, out t)) return JValue.CreateNull();
            DateTime local = t.Kind == DateTimeKind.Utc ? t + LocalOffset : t;
            return (int)Math.Floor(local.TimeOfDay.TotalMinutes);
        }

        // ⚙ AI settings' list: the offered models, with this use case's estimate
        private static JArray TrainModelsJson(Dictionary<string, int> minutes)
        {
            return new JArray(TrainModelList.Where(m => m.Offered).Select(m =>
            {
                int n;
                return new JObject
                {
                    ["id"] = m.Id, ["name"] = m.Name, ["about"] = m.About, ["speed"] = m.Speed, ["colour"] = m.Colour,
                    ["minutes"] = minutes != null && minutes.TryGetValue(m.Id, out n) ? n : m.Minutes
                };
            }));
        }

        // Train the model's colours: every model a run may hold (the colour follows the model)
        private static JArray TrainCatalogueJson()
        {
            return new JArray(TrainModelList.Select(m => new JObject { ["id"] = m.Id, ["name"] = m.Name, ["colour"] = m.Colour }));
        }

        // ---- Use this model

        /// <summary>
        /// Use this model (Train the model): keeps a finished model of a run as the use case's model in use, on its
        /// agent row (⚙ AI settings -> Training shows it). Anyone who can start a training may (the I right; the user's
        /// call, 30 Nov 2026).
        ///   in : useCase "PADDY", version "v12", model "rfdetr-large"
        ///   out: ok, message, modelInUse ("v12/rfdetr-large"), inUse {version, model, name, map50}
        /// </summary>
        public JObject UseTrainedModel(string compCode, string useCase, string version, string model)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["modelInUse"] = "", ["inUse"] = null };
            try
            {
                if (!HasRight('I'))
                {
                    result["message"] = "You can't pick the model in use: that needs the right to start a training.";
                    return result;
                }
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                Match vm = ModelFolderPattern.Match((version ?? "").Trim());
                string id = (model ?? "").Trim();
                if (!UseCaseFolderPattern.IsMatch(uc) || !vm.Success || !ModelIdPattern.IsMatch(id))
                {
                    result["message"] = "That model could not be found.";
                    return result;
                }
                string v = "v" + int.Parse(vm.Groups[1].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                JObject run = ReadRun(cloud, uc, v);
                JObject picked = run == null ? null
                    : (run["models"] as JArray ?? new JArray()).OfType<JObject>().FirstOrDefault(m => m["id"].ToStr() == id);
                if (picked == null || picked["stage"].ToStr() != "finished" || !(picked["final"] is JObject))
                {
                    result["message"] = TrainModelName(id) + " of " + uc + " " + v + " didn't finish training, so it can't be the model in use.";
                    return result;
                }

                string comp = CompFor(compCode);
                JArray rows;
                if (TrainSettingsTrouble(0).Length > 0 || !TrainRows(comp).TryGetValue(uc, out rows) || rows.Count == 0)
                {
                    result["message"] = uc + " has no Training data row in ⚙ AI settings yet, so the model in use can't be kept. Add that row first.";
                    return result;
                }
                JObject row = rows.OfType<JObject>().First();
                decimal lineNo;
                if (!decimal.TryParse(LineNoText(row["lineNo"]), NumberStyles.Number, CultureInfo.InvariantCulture, out lineNo))
                {
                    result["message"] = "The agent row of " + uc + " could not be read.";
                    return result;
                }
                string where = "WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s AND LINE_NO = " +
                               lineNo.ToString(CultureInfo.InvariantCulture) + " AND SRC_TYPE = %s";
                string text = DB.GetAValue("SELECT " + TrainSettingsColumn + " FROM %<:DBOWNER>AGENTIC_AI_DETL " + where,
                    comp, row["docType"].ToStr(), row["deptCode"].ToStr(), row["runNo"].ToStr(), "TRAIN").ToStr();
                JObject settings = ParseForm(text);
                if (settings == null || !string.Equals(settings["useCase"].ToStr().Trim(), uc, StringComparison.OrdinalIgnoreCase))
                {
                    result["message"] = "The agent row of " + uc + " could not be read, so the model in use wasn't changed.";
                    return result;
                }
                // Only the one key changes, in the database itself (JSON_MODIFY): the rest of the row's settings - the
                // instructions, in any language - never travel through here, and a change made meanwhile to another key
                // isn't undone.
                string key = v + "/" + id;
                DB.EPSession.ExecSQL(DB.SqlExpr("UPDATE %<:DBOWNER>AGENTIC_AI_DETL SET " + TrainSettingsColumn + " = JSON_MODIFY(" +
                    TrainSettingsColumn + ", '$.modelInUse', %s), TIME_LOG = dbo.GetLocDate(), USER_LOG = %s " + where + " AND ISJSON(" +
                    TrainSettingsColumn + ") = 1", key, Fit(CallerUserId, 30), comp, row["docType"].ToStr(), row["deptCode"].ToStr(),
                    row["runNo"].ToStr(), "TRAIN"));
                string kept = DB.GetAValue("SELECT JSON_VALUE(" + TrainSettingsColumn + ", '$.modelInUse') FROM %<:DBOWNER>AGENTIC_AI_DETL " + where,
                    comp, row["docType"].ToStr(), row["deptCode"].ToStr(), row["runNo"].ToStr(), "TRAIN").ToStr().Trim();
                if (kept != key)
                {
                    result["message"] = "The model in use could not be kept on " + uc + "'s agent row. Try again, or pick it in ⚙ AI settings.";
                    return result;
                }

                result["ok"] = true;
                result["modelInUse"] = key;
                result["inUse"] = new JObject
                {
                    ["version"] = v, ["model"] = id, ["name"] = TrainModelName(id), ["map50"] = ((JObject)picked["final"])["map50"]
                };
                result["message"] = TrainModelName(id) + " (" + uc + " " + v + ") is now " + uc + "'s model in use. ⚙ AI settings → Training shows it.";
            }
            catch (Exception ex)
            {
                LogError("UseTrainedModel", ex);
                result["message"] = "The model in use could not be kept: " + CleanMessage(ex);
            }
            return result;
        }

        // The use case's model in use, for Train the model: {version, model, name, map50} or null. The run it comes from is
        // read when it isn't among the runs already read.
        private JObject InUseJson(CloudStore cloud, string comp, string useCase, JArray runs)
        {
            try
            {
                JArray rows;
                if (TrainSettingsTrouble(0).Length > 0 || !TrainRows(comp).TryGetValue(useCase, out rows) || rows.Count == 0) return null;
                string v, id;
                if (!ParseModelInUse(rows.OfType<JObject>().First()["modelInUse"].ToStr(), out v, out id)) return null;
                JObject run = (runs ?? new JArray()).OfType<JObject>().FirstOrDefault(r => r["version"].ToStr() == v) ?? ReadRun(cloud, useCase, v);
                JObject m = run == null ? null : (run["models"] as JArray ?? new JArray()).OfType<JObject>().FirstOrDefault(x => x["id"].ToStr() == id);
                JObject fin = m == null ? null : m["final"] as JObject;
                return new JObject
                {
                    ["version"] = v, ["model"] = id, ["name"] = TrainModelName(id),
                    ["map50"] = fin == null ? JValue.CreateNull() : fin["map50"]
                };
            }
            catch (Exception ex)
            {
                LogError("InUseJson", ex);
                return null;
            }
        }

        // ---- Compare their boxes

        /// <summary>
        /// Compare their boxes (Train the model): the run's test tiles with your labels and each finished model's boxes,
        /// from the models' boxes.json. Boxes are shares of the tile (0-1); classes are Manage classes codes.
        ///   ok, message, version, models [ids with boxes], tiles [{no, tile, photo, row, col, labels [{cls, box}],
        ///   models {id: [{cls, box, score}]}}]
        /// </summary>
        public JObject GetRunBoxes(string compCode, string useCase, string version)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["version"] = "", ["models"] = new JArray(), ["tiles"] = new JArray() };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "You do not have access to labelling.";
                    return result;
                }
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                Match vm = ModelFolderPattern.Match((version ?? "").Trim());
                if (!UseCaseFolderPattern.IsMatch(uc) || !vm.Success)
                {
                    result["message"] = "That run could not be found.";
                    return result;
                }
                string v = "v" + int.Parse(vm.Groups[1].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                result["version"] = v;
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                string prefix = ModelsPrefix + uc + "/" + v + "/";
                JObject status = ParseJson(cloud.Get(prefix + "status.json"));
                JArray models = status == null ? null : status["models"] as JArray;
                if (models == null || models.Count == 0)
                {
                    result["message"] = "This run is from before the models' boxes were kept, so there is nothing to compare.";
                    return result;
                }

                Dictionary<string, JObject> tiles = new Dictionary<string, JObject>(StringComparer.Ordinal);
                JArray withBoxes = new JArray();
                foreach (JObject m in models.OfType<JObject>().Where(x => x["stage"].ToStr() == "finished"))
                {
                    string id = m["id"].ToStr().Trim();
                    if (!ModelIdPattern.IsMatch(id)) continue;
                    JObject boxes = ParseJson(cloud.Get(prefix + id + "/boxes.json"));
                    JArray list = boxes == null ? null : boxes["tiles"] as JArray;
                    if (list == null) continue;
                    List<string> codes = (boxes["classes"] as JArray ?? new JArray()).Select(c => c.ToStr()).ToList();
                    withBoxes.Add(id);
                    foreach (JObject t in list.OfType<JObject>())
                    {
                        string name = t["tile"].ToStr().Trim();
                        double w = t["w"] == null ? 0 : t["w"].Value<double>(), h = t["h"] == null ? 0 : t["h"].Value<double>();
                        if (!TileNamePattern.IsMatch(name) || w <= 0 || h <= 0) continue;
                        JObject tile;
                        if (!tiles.TryGetValue(name, out tile))
                        {
                            if (tiles.Count >= MaxBoxTiles) continue;
                            Match rc = TileRowColPattern.Match(name);
                            tile = new JObject
                            {
                                ["tile"] = name,
                                ["photo"] = rc.Success ? rc.Groups[1].Value : "",
                                ["row"] = rc.Success ? int.Parse(rc.Groups[2].Value, CultureInfo.InvariantCulture) + 1 : 0,
                                ["col"] = rc.Success ? int.Parse(rc.Groups[3].Value, CultureInfo.InvariantCulture) + 1 : 0,
                                ["labels"] = new JArray(BoxRows(t["labels"] as JArray, codes, w, h, false)),
                                ["models"] = new JObject()
                            };
                            tiles[name] = tile;
                        }
                        ((JObject)tile["models"])[id] = new JArray(BoxRows(t["boxes"] as JArray, codes, w, h, true));
                    }
                }
                if (withBoxes.Count == 0)
                {
                    result["message"] = "No model of this run has its boxes saved yet.";
                    return result;
                }
                int no = 0;
                JArray ordered = new JArray();
                foreach (JObject tile in tiles.Values.OrderBy(t => t["photo"].ToStr(), StringComparer.Ordinal)
                                                     .ThenBy(t => t["row"].ToInt()).ThenBy(t => t["col"].ToInt()).ThenBy(t => t["tile"].ToStr(), StringComparer.Ordinal))
                {
                    tile.AddFirst(new JProperty("no", ++no));
                    ordered.Add(tile);
                }
                result["models"] = withBoxes;
                result["tiles"] = ordered;
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetRunBoxes", ex);
                result["message"] = "The models' boxes could not be read: " + CleanMessage(ex);
            }
            return result;
        }

        // boxes.json rows [cls, x1, y1, x2, y2(, conf)] in pixels -> {cls (the class code), box [x1, y1, x2, y2] as shares
        // of the tile, score}; a row that can't be read is left out
        private static IEnumerable<JObject> BoxRows(JArray rows, List<string> codes, double w, double h, bool withScore)
        {
            foreach (JArray r in (rows ?? new JArray()).OfType<JArray>())
            {
                if (r.Count < 5) continue;
                double[] n = new double[6];
                bool ok = true;
                for (int i = 0; i < Math.Min(r.Count, 6); i++)
                {
                    if (r[i].Type != JTokenType.Integer && r[i].Type != JTokenType.Float) { ok = false; break; }
                    n[i] = r[i].Value<double>();
                }
                int k = (int)n[0];
                if (!ok || k < 0 || k >= codes.Count) continue;
                Func<double, double> sx = x => Math.Round(Math.Max(0, Math.Min(1, x / w)), 4);
                Func<double, double> sy = y => Math.Round(Math.Max(0, Math.Min(1, y / h)), 4);
                JObject b = new JObject { ["cls"] = codes[k], ["box"] = new JArray(sx(n[1]), sy(n[2]), sx(n[3]), sy(n[4])) };
                if (withScore) b["score"] = r.Count > 5 ? Math.Round(n[5], 3) : 0;
                yield return b;
            }
        }

        /// <summary>
        /// One test tile's picture for Compare their boxes: models/<USE_CASE>/v<N>/test_tiles/<tile>, as the VM saved it
        /// from the training set.
        ///   ok / message / picture (a JPEG data URI)
        /// </summary>
        public JObject GetRunTile(string compCode, string useCase, string version, string tile)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["picture"] = "" };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "You do not have access to labelling.";
                    return result;
                }
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                Match vm = ModelFolderPattern.Match((version ?? "").Trim());
                string name = (tile ?? "").Trim();
                if (!UseCaseFolderPattern.IsMatch(uc) || !vm.Success || !TileNamePattern.IsMatch(name))
                {
                    result["message"] = "That test tile could not be found.";
                    return result;
                }
                string v = "v" + int.Parse(vm.Groups[1].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                string at = ModelsPrefix + uc + "/" + v + "/test_tiles/" + name;
                Shrunk picture = PictureStore.GetOrMake(cloud.ContainerUrl + "/" + at, () =>
                {
                    byte[] data = cloud.Get(at);
                    return data != null && data.Length > 0 && data.Length <= MaxTileBytes ? new Shrunk { Jpeg = data, W = 0, H = 0 } : null;
                });
                if (picture == null)
                {
                    result["message"] = "The tile's picture isn't in the cloud.";
                    return result;
                }
                result["picture"] = JpegDataUri(picture.Jpeg);
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetRunTile", ex);
                result["message"] = "The tile's picture could not be read: " + CleanMessage(ex);
            }
            return result;
        }
    }
}

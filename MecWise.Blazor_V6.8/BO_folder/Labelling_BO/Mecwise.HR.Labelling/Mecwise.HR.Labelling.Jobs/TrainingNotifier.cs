#region "Imports"
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
#endregion

namespace Mecwise.HR.Labelling.Jobs
{
    // One MecWise notification per model of a training run, as its turn ends (the user's ask, 24 Nov 2026: "once its
    // done, for each model send a notification"; their picks: a MecWise notification, to whoever started the run; the
    // wording agreed on the prototype). Built 30 Nov 2026; the formats are in CONTRACT.md (status.json "models",
    // order.json, notified.json).
    //
    // Each check (every 5 minutes, TrainingNotifyJob):
    //   1. For each use case under models/, the newest runs whose status.json changed in the last 24 hours and whose
    //      order.json names this MecWise as its "site" (dev, svstaging and live share the container).
    //   2. The models that reached the end of their turn (finished, failed, not_run) and aren't in notified.json yet.
    //   3. Claim them in notified.json first (If-None-Match: * the first time, If-Match with its ETag after), then send
    //      one notification each to the run's requester. Claim-then-send because several checks can run at once (the
    //      Job Service starts a new process every tick, and after the PC wakes from sleep it starts the missed ones all
    //      together): only the check whose write wins sends, so nobody gets the same notification twice. The price: a
    //      send that fails after its claim isn't tried again (it is logged).
    //
    // Never spam: a run that ended more than 24 hours ago gets nothing, a run already told gets nothing, a requester
    // without an employee id gets nothing (logged), and the employee lookup is checked before the first claim.

    /// <summary>One notification: whom it goes to, and what it says.</summary>
    public sealed class TrainingNotice
    {
        public string UseCase, Version, ModelId, ModelName, Stage;     // PADDY, v12, rfdetr-large, RF-DETR Large, finished
        public string Company, UserId, EmployeeId;                      // SDA, eplatform, C0008004Z
        public string Title, Body;

        /// <summary>The Messenger's tag for an employee of a company: E:SDA-C0008004Z.</summary>
        public string RecipientTag { get { return "E:" + Company + "-" + EmployeeId; } }
    }

    public interface INotificationSender
    {
        /// <summary>Sends one MecWise notification. "" when it went; else what went wrong.</summary>
        string Send(TrainingNotice notice);
    }

    public interface IEmployeeLookup
    {
        /// <summary>"" when the lookup works; else what is wrong with it, in plain words.</summary>
        string Check();

        /// <summary>The MecWise user's employee id; "" when the user has none. Throws when the lookup can't be done.</summary>
        string EmployeeOf(string userId);
    }

    /// <summary>What one check did.</summary>
    public sealed class NotifyResult
    {
        public int Sent;
        public int Failed;
    }

    public sealed class TrainingNotifier
    {
        public const string ModelsPrefix = "models/";
        public const string StatusFile = "status.json";
        public const string OrderFile = "order.json";
        public const string NotifiedFile = "notified.json";
        public const int NewestRunsLooked = 3;                           // per use case: one run a day is usual
        public static readonly TimeSpan Window = TimeSpan.FromHours(24);  // older news isn't sent
        const int ClaimTries = 3;
        const double CloseGap = 0.03;                                    // "about the same": less than this apart in mAP50
        const int MaxReasonLength = 300;                                 // a failed model's error, as the Inbox shows it

        static readonly HashSet<string> EndStages = new HashSet<string>(StringComparer.Ordinal) { "finished", "failed", "not_run" };
        static readonly Regex UseCaseFolderPattern = new Regex("^[A-Za-z0-9_-]{1,10}$");
        static readonly Regex RunFolderPattern = new Regex("^v([0-9]{1,6})$", RegexOptions.IgnoreCase);
        static readonly Regex ModelNamePattern = new Regex("^[A-Za-z0-9 ._()+-]{1,40}$");
        static readonly Regex NotTrainedPrefix = new Regex(@"^\s*not trained\s*:\s*", RegexOptions.IgnoreCase);
        static readonly Regex VmOffPattern = new Regex(@"would have ended after the VM switches (itself )?off at 7 pm", RegexOptions.IgnoreCase);
        const string VmOffText = "It would have ended after the VM switches itself off at 7 pm.";

        // The robot's and the VM's models (CONTRACT.md), for a status.json model without a readable name.
        static readonly Dictionary<string, string> KnownModelNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["rfdetr-nano"] = "RF-DETR Nano", ["rfdetr-small"] = "RF-DETR Small",
            ["rfdetr-medium"] = "RF-DETR Medium", ["rfdetr-large"] = "RF-DETR Large", ["dfine-m"] = "D-FINE M"
        };

        readonly ITrainingCloud _cloud;
        readonly INotificationSender _sender;
        readonly IEmployeeLookup _employees;
        readonly string _site;
        readonly Action<string> _log;
        bool _lookupChecked;

        /// <param name="site">This MecWise as orders name it: its SQL Server and database ("DESKTOP-9KCFIUQ\SQL2025/MecWiseHRV68_STD").</param>
        public TrainingNotifier(ITrainingCloud cloud, INotificationSender sender, IEmployeeLookup employees, string site, Action<string> log)
        {
            _cloud = cloud;
            _sender = sender;
            _employees = employees;
            _site = (site ?? "").Trim();
            _log = log ?? (s => { });
        }

        // The employee lookup doesn't work: the check stops before anything is claimed or sent.
        sealed class StopCheck : Exception
        {
            public StopCheck(string message) : base(message)
            {
            }
        }

        /// <summary>One check of the cloud: sends what is due and returns how many went.</summary>
        public NotifyResult Run(DateTime nowUtc)
        {
            NotifyResult result = new NotifyResult();
            _lookupChecked = false;
            try
            {
                foreach (string useCase in _cloud.List(ModelsPrefix).Folders.Where(f => UseCaseFolderPattern.IsMatch(f)).OrderBy(f => f, StringComparer.Ordinal))
                {
                    List<KeyValuePair<int, string>> runs = new List<KeyValuePair<int, string>>();
                    foreach (string folder in _cloud.List(ModelsPrefix + useCase + "/").Folders)
                    {
                        Match m = RunFolderPattern.Match(folder);
                        if (m.Success) runs.Add(new KeyValuePair<int, string>(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), folder));
                    }
                    foreach (KeyValuePair<int, string> run in runs.OrderByDescending(r => r.Key).Take(NewestRunsLooked))
                    {
                        try
                        {
                            CheckRun(useCase, run.Key, ModelsPrefix + useCase + "/" + run.Value + "/", nowUtc, result);
                        }
                        catch (StopCheck)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _log(useCase + " v" + run.Key + ": could not be checked (" + Reason(ex) + "). Nothing was sent for it.");
                        }
                    }
                }
            }
            catch (StopCheck stop)
            {
                _log(stop.Message);
            }
            return result;
        }

        private void CheckRun(string useCase, int number, string folder, DateTime nowUtc, NotifyResult result)
        {
            string version = "v" + number.ToString(CultureInfo.InvariantCulture);
            string run = useCase + " " + version;

            CloudFile statusFile = _cloud.List(folder).Files.FirstOrDefault(f => f.Name == StatusFile);
            if (statusFile == null || nowUtc - statusFile.ModifiedUtc > Window) return;     // no news in the last 24 hours

            string ignored;
            JObject order = ReadJson(folder + OrderFile, out ignored);
            if (order == null)
            {
                _log(run + ": it has no order.json, so which MecWise ordered it isn't known. Nothing was sent.");
                return;
            }
            string orderSite = Str(order["site"]);
            if (orderSite.Length == 0)
            {
                _log(run + ": its order.json names no site (the MecWise that ordered it). Nothing was sent.");
                return;
            }
            if (!string.Equals(orderSite, _site, StringComparison.OrdinalIgnoreCase)) return;    // another MecWise's run

            JObject status = ReadJson(folder + StatusFile, out ignored);
            JArray list = status == null ? null : status["models"] as JArray;
            List<JObject> models = list == null ? new List<JObject>() : list.OfType<JObject>().Where(m => Str(m["id"]).Length > 0).ToList();
            if (models.Count == 0)
            {
                _log(run + ": its status.json lists no models. Nothing was sent.");
                return;
            }
            DateTime ended;
            if (ParseUtc(status["finished"], out ended) && nowUtc - ended > Window) return;   // ended more than 24 hours ago: too late

            for (int attempt = 1; attempt <= ClaimTries; attempt++)
            {
                string etag;
                JObject notified = ReadJson(folder + NotifiedFile, out etag);
                if (notified != null)
                {
                    string owner = Str(notified["site"]);
                    if (!string.Equals(owner, _site, StringComparison.OrdinalIgnoreCase))
                    {
                        _log(run + ": its notified.json was written by " + (owner.Length == 0 ? "an unknown MecWise" : owner) + ". Nothing was sent.");
                        return;
                    }
                    if (Str(notified["run"]).Length > 0) return;                                 // all of the run's notifications went
                }
                JObject sent = notified == null ? null : notified["sent"] as JObject;
                List<int> due = Enumerable.Range(0, models.Count)
                                          .Where(k => EndStages.Contains(StageOf(models[k])) && (sent == null || sent[Str(models[k]["id"])] == null))
                                          .ToList();
                if (due.Count == 0) return;

                // whom to tell, found before anything is claimed: a lookup that fails loses nothing
                string company = Str(order["company"]);
                string user = Str(order["requested_by"]);
                if (company.Length == 0)
                {
                    _log(run + ": its order.json names no company, so there is no Inbox to send to. Nothing was sent.");
                    return;
                }
                CheckLookupOnce();
                string employee;
                try
                {
                    employee = user.Length == 0 ? "" : (_employees.EmployeeOf(user) ?? "").Trim();
                }
                catch (Exception ex)
                {
                    throw new StopCheck("The employee lookup failed (" + Reason(ex) + "), so nothing was sent this time.");
                }
                if (employee.Length == 0)
                {
                    _log(run + ": " + (user.Length == 0 ? "its order names no requester" : "user " + user + " has no employee id") + ", so " +
                         Count(due.Count, "notification") + (due.Count == 1 ? " was" : " were") + " not sent.");
                    return;
                }

                // claim first, then send
                JObject claim = notified == null ? new JObject { ["site"] = _site, ["sent"] = new JObject(), ["run"] = null } : (JObject)notified.DeepClone();
                JObject claimed = claim["sent"] as JObject;
                if (claimed == null) claim["sent"] = claimed = new JObject();
                foreach (int k in due) claimed[Str(models[k]["id"])] = StageOf(models[k]);
                if (models.All(m => claimed[Str(m["id"])] != null)) claim["run"] = RunStage(models);
                byte[] bytes = Encoding.UTF8.GetBytes(claim.ToString(Formatting.Indented));
                string newTag;
                bool won = notified == null ? _cloud.TryCreate(folder + NotifiedFile, bytes, out newTag)
                                            : _cloud.TryReplace(folder + NotifiedFile, bytes, etag, out newTag);
                if (!won)
                {
                    _log(run + ": another check changed notified.json at the same moment; reading it again.");
                    continue;
                }

                foreach (int k in due)
                {
                    if (SendOne(run, useCase, version, models, k, company, user, employee)) result.Sent++;
                    else result.Failed++;
                }
                return;
            }
            _log(run + ": notified.json kept changing, so nothing was sent this time. The next check looks again.");
        }

        // "Before the first send, the job checks the employee lookup works": once a check, before its first claim.
        private void CheckLookupOnce()
        {
            if (_lookupChecked) return;
            string trouble;
            try
            {
                trouble = _employees.Check() ?? "";
            }
            catch (Exception ex)
            {
                trouble = Reason(ex);
            }
            if (trouble.Length > 0) throw new StopCheck("The employee lookup doesn't work (" + trouble + "), so nothing was sent this time.");
            _lookupChecked = true;
        }

        private bool SendOne(string run, string useCase, string version, List<JObject> models, int k, string company, string user, string employee)
        {
            string title, body;
            NoticeText(useCase, version, models, k, out title, out body);
            TrainingNotice notice = new TrainingNotice
            {
                UseCase = useCase, Version = version, ModelId = Str(models[k]["id"]), ModelName = NameOf(models[k]), Stage = StageOf(models[k]),
                Company = company, UserId = user, EmployeeId = employee, Title = title, Body = body
            };
            string error;
            try
            {
                error = _sender.Send(notice) ?? "";
            }
            catch (Exception ex)
            {
                error = Reason(ex);
            }
            if (error.Length == 0)
            {
                _log(run + ": sent \"" + title + "\" to " + user + " (" + notice.RecipientTag + ").");
                return true;
            }
            _log(run + ": \"" + title + "\" could not be sent (" + error + "). notified.json already counts it, so it isn't tried again.");
            return false;
        }

        #region "The words (the prototype's, agreed 24 Nov 2026)"

        /// <summary>
        /// The notification for model k of a run: "PADDY v12: RF-DETR Large finished" (or "failed", "not trained") and a short
        /// body. The models run one after another, so "trained so far" counts the finished ones up to k; "Next" is the first
        /// later model still to come; the last model's notification also says how the run ended.
        /// </summary>
        public static void NoticeText(string useCase, string version, IList<JObject> models, int k, out string title, out string body)
        {
            JObject m = models[k];
            int n = models.Count;
            string stage = StageOf(m);
            bool last = k == n - 1;
            title = useCase + " " + version + ": " + NameOf(m) + (stage == "finished" ? " finished" : stage == "failed" ? " failed" : " not trained");

            List<JObject> trainedSoFar = models.Take(k + 1).Where(x => StageOf(x) == "finished").ToList();
            if (stage == "finished")
            {
                double? score = ScoreOf(m);
                JObject bestSoFar = Best(trainedSoFar);
                body = score.HasValue
                    ? "mAP50 " + F2(score.Value) + (!last && trainedSoFar.Count > 1 && bestSoFar == m ? ", the best so far" : "") + "."
                    : "It finished.";
            }
            else if (stage == "failed")
            {
                string reason = Str(m["error"]);
                if (reason.Length == 0) reason = Str(m["message"]);
                body = Sentence(reason.Length > 0 ? reason : "It stopped with an error");
            }
            else
            {
                string reason = NotTrainedPrefix.Replace(Str(m["message"]), "").Trim();
                body = reason.Length == 0 || VmOffPattern.IsMatch(reason) ? VmOffText : Sentence(reason);
            }

            if (!last)
            {
                JObject next = models.Skip(k + 1).FirstOrDefault(x => !EndStages.Contains(StageOf(x)));
                body += " " + trainedSoFar.Count + " of " + n + " models trained so far" + (next != null ? ". Next: " + NameOf(next) + "." : ".");
                return;
            }
            List<JObject> trained = models.Where(x => StageOf(x) == "finished").ToList();
            JObject best = Best(trained);
            if (n > 1)
            {
                body += " The run is over: " + (trained.Count == n ? (n == 2 ? "both models trained" : "all " + n + " models trained") : trained.Count + " of " + n + " trained");
                if (best != null && trained.Count > 1)
                {
                    double top = ScoreOf(best).Value;
                    List<JObject> close = trained.Where(x => x != best && ScoreOf(x).HasValue && top - ScoreOf(x).Value < CloseGap - 1e-9).ToList();
                    body += ". Best: " + NameOf(best) + " " + F2(top) +
                            (close.Count > 0 ? " (" + string.Join(", ", close.Select(x => NameOf(x) + " " + F2(ScoreOf(x).Value))) + (close.Count > 1 ? " are" : " is") + " about the same)" : "") + ".";
                }
                else
                {
                    body += best != null ? " (" + NameOf(best) + " " + F2(ScoreOf(best).Value) + ")." : ".";
                }
            }
            if (trained.Count > 0) body += " See Train the model to pick the model in use.";
        }

        // How the run ended, as the robot says it (CONTRACT.md 3): finished when a model finished, else failed when one
        // failed, else gave_up.
        private static string RunStage(List<JObject> models)
        {
            if (models.Any(m => StageOf(m) == "finished")) return "finished";
            return models.Any(m => StageOf(m) == "failed") ? "failed" : "gave_up";
        }

        private static string StageOf(JObject m)
        {
            return Str(m["stage"]).ToLowerInvariant();
        }

        private static string NameOf(JObject m)
        {
            string name = Str(m["name"]);
            if (ModelNamePattern.IsMatch(name)) return name;
            string id = Str(m["id"]), known;
            return KnownModelNames.TryGetValue(id, out known) ? known : id;
        }

        private static double? ScoreOf(JObject m)
        {
            JObject r = m["result"] as JObject;
            JToken t = r == null ? null : r["map50"];
            if (t == null || (t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) return null;
            return t.Value<double>();
        }

        // The model with the highest mAP50 (the first of equals); null when none has one.
        private static JObject Best(IEnumerable<JObject> models)
        {
            JObject best = null;
            foreach (JObject m in models)
            {
                if (ScoreOf(m).HasValue && (best == null || ScoreOf(m).Value > ScoreOf(best).Value)) best = m;
            }
            return best;
        }

        private static string F2(double v)
        {
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }

        // One plain sentence: one line, not too long, a capital first and a full stop at the end.
        private static string Sentence(string text)
        {
            const string More = "…";     // an ellipsis
            string s = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (s.Length > MaxReasonLength) s = s.Substring(0, MaxReasonLength).TrimEnd() + More;
            if (s.Length == 0) return s;
            s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            return s.EndsWith(".") || s.EndsWith("!") || s.EndsWith("?") || s.EndsWith(More) ? s : s + ".";
        }

        private static string Count(int n, string noun)
        {
            return n + " " + noun + (n == 1 ? "" : "s");
        }

        #endregion

        #region "Reading"

        // The file as JSON; null when it isn't there. A file that isn't JSON throws: that run is skipped and logged.
        private JObject ReadJson(string name, out string etag)
        {
            byte[] data = _cloud.Get(name, out etag);
            if (data == null) return null;
            try
            {
                return JObject.Parse(Encoding.UTF8.GetString(data).TrimStart('﻿'));
            }
            catch (JsonException)
            {
                throw new InvalidDataException(name.Substring(name.LastIndexOf('/') + 1) + " is not JSON");
            }
        }

        private static string Str(JToken t)
        {
            return t == null || t.Type == JTokenType.Null ? "" : t.ToString().Trim();
        }

        // "2026-11-30T03:12:00Z" (Json.NET may already have read it as a date).
        private static bool ParseUtc(JToken t, out DateTime utc)
        {
            utc = DateTime.MinValue;
            if (t == null || t.Type == JTokenType.Null) return false;
            if (t.Type == JTokenType.Date)
            {
                DateTime d = t.Value<DateTime>();
                utc = d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Utc);
                return true;
            }
            return DateTime.TryParse(t.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
        }

        private static string Reason(Exception ex)
        {
            Exception e = ex is AggregateException ? ex.GetBaseException() : ex;
            return Regex.Replace(e.Message ?? e.GetType().Name, @"\s+", " ").Trim();
        }

        #endregion
    }
}

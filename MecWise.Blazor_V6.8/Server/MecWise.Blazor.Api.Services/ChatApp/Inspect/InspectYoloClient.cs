using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// Posts one photo to the local YOLO service and returns its findings in the SAME shape
    /// <see cref="InspectRunner"/> produces, so the renderer, the library and the CSV need no changes.
    /// </summary>
    /// <remarks>
    /// The trained model (21-Sep-2026) is a different kind of answer from the vision model's:
    ///   - it knows THREE issues (mosaic, yellowing, pest damage) whatever the task row lists;
    ///   - it has no notion of severity or of a written note - it was never trained on either,
    ///     and a confidence score is "how sure am I this is mosaic", not "how bad is it";
    ///   - it is deterministic, so there is nothing to vote on: one call, no consensus.
    /// The first two are stated back to the user rather than papered over - see the service's
    /// own "note", which is carried through to <see cref="InspectRunner.Outcome.Note"/>.
    ///
    /// Boxes arrive on the 0-1000 scale the row's box field already uses (see InspectTask), so
    /// they drop straight into the position field with no conversion here.
    /// </remarks>
    public static class InspectYoloClient
    {
        /// <summary>Where the service listens. Overridden per deployment by the YOLO_API_URL environment variable.</summary>
        public const string DefaultBaseUrl = "http://127.0.0.1:8000";

        /// <summary>A full photo is ~42 tiles at roughly 140ms each on CPU, so allow generous headroom.</summary>
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

        // One HttpClient for the process: a new one per call exhausts sockets under load.
        private static readonly HttpClient Http = new HttpClient { Timeout = Timeout };

        public static string BaseUrl
        {
            get
            {
                string fromEnv = Environment.GetEnvironmentVariable("YOLO_API_URL");
                return string.IsNullOrWhiteSpace(fromEnv) ? DefaultBaseUrl : fromEnv.TrimEnd('/');
            }
        }

        private static string _weightsName;

        /// <summary>
        /// The weights file the service runs ("chili_v7_best.pt"), from /health, asked once per
        /// process. "trained model" when the service cannot say - it is a label on a review row,
        /// never worth failing for.
        /// </summary>
        public static async Task<string> WeightsNameAsync()
        {
            if (_weightsName != null) return _weightsName;
            try
            {
                using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
                using (var reply = await Http.GetAsync(BaseUrl + "/health", cts.Token))
                {
                    if (reply.IsSuccessStatusCode)
                    {
                        string w = JObject.Parse(await reply.Content.ReadAsStringAsync())["weights"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(w)) { _weightsName = w.Trim(); return _weightsName; }
                    }
                }
            }
            catch { /* see the summary */ }
            return "trained model";
        }

        /// <summary>
        /// Sends the photo as posted bytes (not a URL - MecWise holds the upload in memory) and
        /// maps the reply onto the task's own field names.
        /// </summary>
        public static async Task<JObject> DetectAsync(byte[] jpeg, string fileName, double? conf = null)
        {
            if (jpeg == null || jpeg.Length == 0) throw new ArgumentException("no image bytes", nameof(jpeg));

            string url = BaseUrl + "/detect";
            if (conf.HasValue)
            {
                url += "?conf=" + conf.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            }
            AzureSearchPlugins.PluginLogs.Write("[Yolo] POST " + url + "  (" + (jpeg.Length / 1024) + " KB, \"" + fileName + "\")");
            var sw = System.Diagnostics.Stopwatch.StartNew();

            using (var form = new MultipartFormDataContent())
            using (var part = new ByteArrayContent(jpeg))
            {
                part.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                form.Add(part, "file", string.IsNullOrWhiteSpace(fileName) ? "upload.jpg" : fileName);

                HttpResponseMessage reply;
                try
                {
                    reply = await Http.PostAsync(url, form);
                }
                catch (TaskCanceledException)
                {
                    AzureSearchPlugins.PluginLogs.Write("[Yolo] TIMEOUT after " + sw.ElapsedMilliseconds + "ms");
                    throw new Exception("the detection service at " + BaseUrl + " did not answer in time");
                }
                catch (Exception ex)
                {
                    AzureSearchPlugins.PluginLogs.Write("[Yolo] UNREACHABLE after " + sw.ElapsedMilliseconds + "ms: " + ex.Message);
                    throw new Exception("the detection service at " + BaseUrl + " could not be reached (" + ex.Message + ")");
                }

                string body = await reply.Content.ReadAsStringAsync();
                if (!reply.IsSuccessStatusCode)
                {
                    AzureSearchPlugins.PluginLogs.Write("[Yolo] HTTP " + (int)reply.StatusCode + " after " + sw.ElapsedMilliseconds + "ms: " + Trim(body, 300));
                    throw new Exception("the detection service answered " + (int)reply.StatusCode + ": " + Trim(body, 300));
                }
                var parsed = JObject.Parse(body);
                AzureSearchPlugins.PluginLogs.Write("[Yolo] OK in " + sw.ElapsedMilliseconds + "ms: " +
                    ((parsed["findings"] as JArray)?.Count ?? 0) + " findings, " + (parsed["tiles"] ?? 0) + " tiles");
                return parsed;
            }
        }

        /// <summary>
        /// Turns the service's answer into the {summary, findings[]} object the rest of Inspect expects.
        /// Field names come from the task row, so a row calling its label "issue" and another calling
        /// it "defect" both work.
        /// </summary>
        public static JObject ToResult(InspectTask task, JObject reply, out string note)
        {
            note = reply["note"]?.ToString();
            var findings = new JArray();

            string posField = task.PositionFieldName;
            // The label field is the row's first non-position, non-confidence field - "issue" for
            // the chilli row. Anything else the row asks for (severity, note) is left unset rather
            // than filled with a guess: see the remarks above.
            string labelField = task.FieldNames.FirstOrDefault(n => n != posField && n != InspectTask.ConfidenceField);

            foreach (var f in (reply["findings"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var row = new JObject();
                if (labelField != null) row[labelField] = f["issue"]?.ToString() ?? "";
                if (posField != null)
                {
                    var b = f["box"] as JArray;
                    if (b != null && b.Count == 4) row[posField] = new JArray(b[0], b[1], b[2], b[3]);
                }
                row[InspectTask.ConfidenceField] = f["confidence"] ?? 0;
                findings.Add(row);
            }

            return new JObject
            {
                ["summary"] = BuildSummary(reply, findings.Count),
                ["findings"] = findings,
            };
        }

        private static string BuildSummary(JObject reply, int count)
        {
            var classes = (reply["classes"] as JArray)?.Select(c => c.ToString()).ToList() ?? new List<string>();
            string what = classes.Count > 0 ? string.Join(", ", classes) : "the trained classes";
            return "Inspected by the trained model: " + count + (count == 1 ? " finding" : " findings") +
                   ". Looked for " + what + " only; severity was not assessed.";
        }

        private static string Trim(string s, int max)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}

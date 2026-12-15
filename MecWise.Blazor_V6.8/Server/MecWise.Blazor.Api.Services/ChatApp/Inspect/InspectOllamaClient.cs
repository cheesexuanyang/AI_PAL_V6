using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// One prompt (plus an optional image) -> one JSON answer, from an Ollama server's /api/chat
    /// with the answer held to a JSON schema. Used by <see cref="InspectVerifier"/> for the
    /// open models on the team's GPU VM (Qwen-VL, Llama-VL, Hermes).
    /// </summary>
    /// <remarks>
    /// Settings from 30-Sep-2026 tests against the VM: temperature 0 (the same crop gets the same
    /// answer), num_ctx 4096 (a 448px crop plus the prompt fits with room to spare) and keep_alive
    /// 30m (loading a model onto the T4 takes ~20 s; answering a crop once loaded ~1.5 s).
    /// The prompt goes in the user message, not a system message: some vision models ignore a
    /// system message when an image is attached.
    /// </remarks>
    public static class InspectOllamaClient
    {
        /// <summary>The VM's Ollama. Overridden per deployment by the OLLAMA_URL environment variable.</summary>
        public const string DefaultBaseUrl = "http://40.65.135.44:11434";

        // Loading an 11B vision model from disk can take a minute on its own, so a single call gets
        // generous headroom; an unreachable VM is caught much sooner by the reachability check.
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        private static readonly HttpClient Probe = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };

        public class Answer
        {
            public JObject Json;
            /// <summary>The model's own working time, without the model load or the wait for a free slot. For the log.</summary>
            public long ElapsedMs;
        }

        public static string BaseUrl
        {
            get
            {
                string fromEnv = Environment.GetEnvironmentVariable("OLLAMA_URL");
                return string.IsNullOrWhiteSpace(fromEnv) ? DefaultBaseUrl : fromEnv.Trim().TrimEnd('/');
            }
        }

        /// <summary>
        /// The model names the server has installed, or null when it cannot be reached (the VM is
        /// off). One quick call up front, so an unreachable server costs seconds, not one timeout
        /// per crop.
        /// </summary>
        public static async Task<HashSet<string>> InstalledModelsAsync()
        {
            try
            {
                using (var reply = await Probe.GetAsync(BaseUrl + "/api/tags"))
                {
                    if (!reply.IsSuccessStatusCode) return null;
                    var json = JObject.Parse(await reply.Content.ReadAsStringAsync());
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var m in (json["models"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        string name = m["name"]?.ToString();
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        names.Add(name);
                        // "hermes3:latest" is also reachable as "hermes3"
                        if (name.EndsWith(":latest", StringComparison.OrdinalIgnoreCase)) names.Add(name.Substring(0, name.Length - 7));
                    }
                    return names;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <param name="maxTokens">
        /// A cap on the answer's length. The schema fixes the shape but not the length of a free-text
        /// field, and at temperature 0 a model that starts repeating itself does so on every run -
        /// uncapped, it would hold the GPU (and every call queued behind it) until the timeout.
        /// </param>
        public static async Task<Answer> ChatAsync(string model, string prompt, byte[] jpeg, JObject schema, int maxTokens,
                                                   CancellationToken cancel = default(CancellationToken))
        {
            var message = new JObject { ["role"] = "user", ["content"] = prompt ?? string.Empty };
            if (jpeg != null && jpeg.Length > 0) message["images"] = new JArray(Convert.ToBase64String(jpeg));

            var body = new JObject
            {
                ["model"] = model,
                ["messages"] = new JArray(message),
                ["stream"] = false,
                ["format"] = schema,
                ["keep_alive"] = "30m",
                ["options"] = new JObject { ["temperature"] = 0, ["num_ctx"] = 4096, ["num_predict"] = maxTokens }
            };

            var sw = Stopwatch.StartNew();
            string text;
            using (var content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"))
            {
                HttpResponseMessage reply;
                try
                {
                    reply = await Http.PostAsync(BaseUrl + "/api/chat", content, cancel);
                }
                catch (TaskCanceledException)
                {
                    throw new Exception(cancel.IsCancellationRequested ? "stopped: the double-check ran out of time" : model + " did not answer in time");
                }
                catch (Exception ex)
                {
                    throw new Exception(model + " could not be reached (" + ex.GetBaseException().Message + ")");
                }
                using (reply)
                {
                    text = await reply.Content.ReadAsStringAsync();
                    if (!reply.IsSuccessStatusCode)
                    {
                        throw Explain(model, (int)reply.StatusCode, text);
                    }
                }
            }
            sw.Stop();

            JObject json = JObject.Parse(text);
            if (json["done_reason"]?.ToString() == "length") throw new Exception(model + "'s answer was cut off (too long)");
            string answer = json["message"]?["content"]?.ToString();
            if (string.IsNullOrWhiteSpace(answer)) throw new Exception(model + " returned an empty answer");

            // The model's own working time (reading the image and prompt + writing the answer), in
            // nanoseconds. Wall-clock would also count the wait for a free slot on the server.
            long ms = sw.ElapsedMilliseconds;
            long promptNs, evalNs;
            if (long.TryParse(json["prompt_eval_duration"]?.ToString(), out promptNs) && long.TryParse(json["eval_duration"]?.ToString(), out evalNs))
            {
                ms = (promptNs + evalNs) / 1000000;
            }
            return new Answer { Json = JObject.Parse(answer), ElapsedMs = ms };
        }

        /// <summary>
        /// This server cannot run the model at all. Asking again will not help, so the caller stops
        /// asking. (Not used for "out of memory" or "not found": those can change within minutes.)
        /// </summary>
        public class UnusableModelException : Exception
        {
            public UnusableModelException(string message) : base(message) { }
        }

        /// <summary>A server error in words a reader can act on; the raw text only when there is nothing better.</summary>
        private static Exception Explain(string model, int status, string body)
        {
            string error = null;
            try { error = JObject.Parse(body)["error"]?.ToString(); } catch { /* not JSON */ }
            error = error ?? body ?? "";
            // 30-Sep-2026: Ollama 0.34 on the VM cannot load llama3.2-vision ("mllama") at all, and
            // each attempt first reads the whole 8 GB model from disk.
            if (error.IndexOf("unknown model architecture", StringComparison.OrdinalIgnoreCase) >= 0)
                return new UnusableModelException("the VM's Ollama cannot run " + model);
            if (status == 404 || error.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0)
                return new Exception(model + " is not installed on the GPU VM");
            if (error.IndexOf("out of memory", StringComparison.OrdinalIgnoreCase) >= 0)
                return new Exception(model + " does not fit in the GPU's memory right now");
            return new Exception(model + " answered HTTP " + status + ": " + Trim(error, 160));
        }

        private static string Trim(string s, int max)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}

using System;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// One image + one strict JSON schema -> one JSON answer, over the Azure OpenAI Responses API.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="ResponsesFileClient"/> on purpose: that client answers questions
    /// about files in HTML and has no notion of a response schema. This one does exactly one thing.
    /// The schema is sent as text.format = json_schema with strict = true, which the 4-Sep-2026
    /// spike showed the gpt-5.4 deployment honours every time (api-version 2025-04-01-preview).
    /// </remarks>
    public class InspectVisionClient
    {
        private const string ApiVersion = "2025-04-01-preview";
        private const int MaxOutputTokens = 4000;
        // Transport errors and 5xx get one retry; 429 (rate limit) gets more, spaced out - pieces mode
        // sends dozens of calls at once and a burst of 429s must not all retry in the same second.
        private const int MaxAttempts = 2;
        private const int MaxAttemptsOn429 = 4;

        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        private static readonly Random _jitter = new Random();

        static InspectVisionClient()
        {
            // .NET Framework caps connections per host at 2 by default; pieces mode runs up to 8 at once.
            try
            {
                if (System.Net.ServicePointManager.DefaultConnectionLimit < 64) System.Net.ServicePointManager.DefaultConnectionLimit = 64;
                System.Net.ServicePointManager.Expect100Continue = false;
            }
            catch { /* never let a transport tweak break an inspection */ }
        }

        public class Outcome
        {
            public JObject Result;
            public int InputTokens;
            public int OutputTokens;
            public long ElapsedMs;
        }

        /// <param name="cancel">Optional; the double-check (InspectVerifier) uses it to hold its time limit. Never retried once cancelled.</param>
        public async Task<Outcome> AnalyzeAsync(string endpoint, string apiKey, string deploymentName,
                                                string instructions, string userText, byte[] jpegBytes,
                                                JObject schema, string schemaName,
                                                CancellationToken cancel = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(deploymentName))
            {
                throw new Exception("the agent has no model credentials");
            }

            var body = new JObject
            {
                ["model"] = deploymentName,
                ["instructions"] = instructions ?? string.Empty,
                ["input"] = new JArray
                {
                    new JObject
                    {
                        ["role"] = "user",
                        ["content"] = new JArray
                        {
                            new JObject { ["type"] = "input_text", ["text"] = userText ?? "Inspect this image." },
                            new JObject
                            {
                                ["type"] = "input_image",
                                ["image_url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpegBytes),
                                ["detail"] = "high"
                            }
                        }
                    }
                },
                ["text"] = new JObject
                {
                    ["format"] = new JObject
                    {
                        ["type"] = "json_schema",
                        ["name"] = string.IsNullOrWhiteSpace(schemaName) ? "inspection" : schemaName,
                        ["strict"] = true,
                        ["schema"] = schema
                    }
                },
                ["max_output_tokens"] = MaxOutputTokens
            };

            string url = endpoint.TrimEnd('/') + "/openai/responses?api-version=" + ApiVersion;
            string payload = body.ToString(Formatting.None);
            var sw = Stopwatch.StartNew();

            string lastError = null;
            for (int attempt = 1; attempt <= MaxAttemptsOn429; attempt++)
            {
                HttpResponseMessage response;
                string responseBody;
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        request.Headers.Add("api-key", apiKey);
                        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                        response = await _http.SendAsync(request, cancel);
                    }
                    responseBody = await response.Content.ReadAsStringAsync();
                }
                catch (Exception ex) when (attempt < MaxAttempts && !cancel.IsCancellationRequested)
                {
                    lastError = ex.Message;
                    await Task.Delay(1500, cancel);
                    continue;
                }

                int status = (int)response.StatusCode;
                if (status == 429 && attempt < MaxAttemptsOn429)
                {
                    // Honour Retry-After when given; otherwise back off 2s, 4s, 8s with +-30% jitter so
                    // parallel callers do not all come back at the same instant.
                    lastError = "HTTP 429";
                    double wait = 2000 * Math.Pow(2, attempt - 1);
                    var retryAfter = response.Headers.RetryAfter;
                    if (retryAfter != null)
                    {
                        if (retryAfter.Delta.HasValue) wait = Math.Max(wait, retryAfter.Delta.Value.TotalMilliseconds);
                        else if (retryAfter.Date.HasValue) wait = Math.Max(wait, (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalMilliseconds);
                    }
                    double jitter;
                    lock (_jitter) { jitter = 0.7 + _jitter.NextDouble() * 0.6; }
                    await Task.Delay((int)Math.Min(30000, Math.Max(500, wait * jitter)), cancel);
                    continue;
                }
                if (status >= 500 && attempt < MaxAttempts)
                {
                    lastError = "HTTP " + status;
                    await Task.Delay(2000, cancel);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new Exception("the vision model returned HTTP " + status + ": " + Trim(responseBody, 400));
                }

                JObject json = JObject.Parse(responseBody);
                string text = ExtractOutputText(json);
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw new Exception("the vision model returned no answer" + (json["error"] != null ? ": " + Trim(json["error"].ToString(), 300) : ""));
                }

                sw.Stop();
                return new Outcome
                {
                    Result = JObject.Parse(text),
                    InputTokens = json["usage"]?["input_tokens"]?.ToObject<int>() ?? 0,
                    OutputTokens = json["usage"]?["output_tokens"]?.ToObject<int>() ?? 0,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
            }

            throw new Exception("the vision model could not be reached (" + (lastError ?? "unknown") + ")");
        }

        // The output array may lead with a reasoning item; the answer is the last message's output_text.
        private static string ExtractOutputText(JObject json)
        {
            var output = json["output"] as JArray;
            if (output == null) return null;
            for (int i = output.Count - 1; i >= 0; i--)
            {
                var item = output[i] as JObject;
                if (item?["type"]?.ToString() != "message") continue;
                var content = item["content"] as JArray;
                if (content == null) continue;
                foreach (var part in content)
                {
                    if (part?["type"]?.ToString() == "output_text")
                    {
                        return part["text"]?.ToString();
                    }
                }
            }
            return null;
        }

        private static string Trim(string s, int max)
        {
            s = s ?? string.Empty;
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}

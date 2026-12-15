using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// The Inspect reference library: known crops with their names, kept as image fingerprints in ONE
    /// Azure AI Search index ("inspect-library"; rows carry an agent column and lookups filter on it).
    /// Filled once from confirmed findings (C:\yolo\seed_library.ps1, 11-Sep-2026), later by anything
    /// that confirms a finding; read by InspectPlugin after the vote to add a "matches" column.
    /// </summary>
    /// <remarks>
    /// One index, not one per agent: the search service is Basic tier (15 indexes, 10 in use).
    /// No indexer and no blob container: the fingerprints come from Azure AI Vision (vectorizeImage,
    /// 1024 numbers), which the document indexers here cannot call, and making them in this class on
    /// BOTH sides - fill and lookup - guarantees the same model version for both.
    /// No SkiaSharp in here on purpose: callers hand in crop bytes (the seed script crops with
    /// System.Drawing, the plugin with InspectImaging), so the class also loads in a plain PowerShell host.
    /// </remarks>
    public sealed class InspectLibrary
    {
        public const string IndexName = "inspect-library";
        public const int VectorDims = 1024;
        /// <summary>A box narrower or shorter than this (pixels on the source image) is padded out around
        /// its centre before cropping, so a speck of a box still yields a crop with some leaf in it.</summary>
        public const int MinCropPx = 120;
        public const string SearchApiVersion = "2024-07-01";
        public const string VisionApiVersion = "2024-02-01";
        public const string VisionModelVersion = "2023-04-15";
        private const string VectorProfile = "crops";
        private const string VectorAlgorithm = "hnsw-cosine";
        private const int UploadBatch = 50;

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };

        private readonly string _searchEndpoint, _searchKey, _visionEndpoint, _visionKey;

        public InspectLibrary(string searchEndpoint, string searchKey, string visionEndpoint, string visionKey)
        {
            if (string.IsNullOrWhiteSpace(searchEndpoint) || string.IsNullOrWhiteSpace(searchKey)) throw new ArgumentException("Azure Search endpoint or admin key missing");
            if (string.IsNullOrWhiteSpace(visionEndpoint) || string.IsNullOrWhiteSpace(visionKey)) throw new ArgumentException("Azure AI Vision endpoint or key missing");
            _searchEndpoint = searchEndpoint.Trim().TrimEnd('/');
            _searchKey = searchKey.Trim();
            _visionEndpoint = visionEndpoint.Trim().TrimEnd('/');
            _visionKey = visionKey.Trim();
        }

        /// <summary>The API's own settings: Azure.Search.* (the Basic search service the chat's index rows
        /// point at) and Azure.Computer.Vision.* (the OCR resource, which serves image fingerprints too).</summary>
        public static InspectLibrary FromSettings()
        {
            var s = ConfigurationManager.AppSettings;
            return new InspectLibrary(s["Azure.Search.EndPoint"], s["Azure.Search.AdminKey"],
                                      ApiSetting.Azure_Computer_Vision_EndPoint, ApiSetting.Azure_Computer_Vision_Key);
        }

        /// <summary>True when all four settings are present, so callers can skip the library quietly.</summary>
        public static bool IsConfigured()
        {
            var s = ConfigurationManager.AppSettings;
            return !string.IsNullOrWhiteSpace(s["Azure.Search.EndPoint"]) && !string.IsNullOrWhiteSpace(s["Azure.Search.AdminKey"])
                && !string.IsNullOrWhiteSpace(ApiSetting.Azure_Computer_Vision_EndPoint) && !string.IsNullOrWhiteSpace(ApiSetting.Azure_Computer_Vision_Key);
        }

        /// <summary>One library row before upload. CropJpeg is what gets fingerprinted; ThumbJpeg (optional,
        /// small) is stored in the row so a person can look at an entry.</summary>
        public sealed class Entry
        {
            public string Id { get; set; }
            public string Agent { get; set; }
            public string Label { get; set; }
            public double Confidence { get; set; }
            public string Agreed { get; set; }
            public string Frame { get; set; }
            public string Tile { get; set; }
            /// <summary>x1,y1,x2,y2 on the 0-1000 scale of the image the crop was cut from.</summary>
            public int[] Box { get; set; }
            public string Model { get; set; }
            public string Source { get; set; }
            public byte[] CropJpeg { get; set; }
            public byte[] ThumbJpeg { get; set; }
        }

        /// <summary>One nearest row. Similarity is the cosine similarity (1 = identical), derived from the
        /// index score (Azure scores cosine as 1 / (1 + distance)).</summary>
        public sealed class Match
        {
            public string Id { get; set; }
            public string Label { get; set; }
            public double Confidence { get; set; }
            public string Agreed { get; set; }
            public string Frame { get; set; }
            public string Tile { get; set; }
            public string Model { get; set; }
            public string Source { get; set; }
            public double Score { get; set; }
            public double Similarity { get; set; }
        }

        // ---- geometry shared by fill and lookup ----

        /// <summary>Pixel rectangle (x, y, w, h) for a 0-1000 box on an image, padded out around its centre
        /// to at least minPx on each side and kept inside the image.</summary>
        public static Tuple<int, int, int, int> PaddedBox(int[] box, int imageW, int imageH, int minPx)
        {
            if (box == null || box.Length != 4) throw new ArgumentException("box must be x1,y1,x2,y2");
            double x1 = Clamp(Math.Min(box[0], box[2]), 0, 1000) * imageW / 1000.0;
            double x2 = Clamp(Math.Max(box[0], box[2]), 0, 1000) * imageW / 1000.0;
            double y1 = Clamp(Math.Min(box[1], box[3]), 0, 1000) * imageH / 1000.0;
            double y2 = Clamp(Math.Max(box[1], box[3]), 0, 1000) * imageH / 1000.0;
            Pad(ref x1, ref x2, minPx, imageW);
            Pad(ref y1, ref y2, minPx, imageH);
            int x = (int)Math.Floor(x1), y = (int)Math.Floor(y1);
            int w = Math.Max(1, (int)Math.Ceiling(x2) - x), h = Math.Max(1, (int)Math.Ceiling(y2) - y);
            if (x + w > imageW) w = imageW - x;
            if (y + h > imageH) h = imageH - y;
            return Tuple.Create(x, y, Math.Max(1, w), Math.Max(1, h));
        }

        private static void Pad(ref double a, ref double b, int minPx, int limit)
        {
            if (b - a >= minPx) return;
            double c = (a + b) / 2.0;
            a = c - minPx / 2.0; b = a + minPx;
            if (a < 0) { a = 0; b = Math.Min(limit, minPx); }
            if (b > limit) { b = limit; a = Math.Max(0, limit - minPx); }
        }

        private static double Clamp(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }

        /// <summary>Azure Search document keys allow letters, digits, '_', '-' and '='; anything else becomes '_'.</summary>
        public static string SafeKey(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s) sb.Append(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '=' ? ch : '_');
            return sb.ToString();
        }

        // ---- the index ----

        /// <summary>Creates the index if it is missing; a no-op when it already exists with this shape.</summary>
        public async Task EnsureIndexAsync()
        {
            var fields = new JArray
            {
                Field("id", "Edm.String", key: true, filterable: true),
                Field("agent", "Edm.String", filterable: true),
                Field("label", "Edm.String", filterable: true, facetable: true),
                Field("confidence", "Edm.Double", filterable: true),
                Field("agreed", "Edm.String"),
                Field("frame", "Edm.String", filterable: true),
                Field("tile", "Edm.String"),
                Field("box", "Edm.String"),
                Field("model", "Edm.String", filterable: true),
                Field("source", "Edm.String"),
                Field("created", "Edm.DateTimeOffset", filterable: true, sortable: true),
                Field("thumb", "Edm.String"),
                new JObject
                {
                    ["name"] = "fingerprint", ["type"] = "Collection(Edm.Single)",
                    ["searchable"] = true, ["filterable"] = false, ["retrievable"] = false, ["sortable"] = false, ["facetable"] = false,
                    ["dimensions"] = VectorDims, ["vectorSearchProfile"] = VectorProfile
                }
            };
            var body = new JObject
            {
                ["name"] = IndexName,
                ["fields"] = fields,
                ["vectorSearch"] = new JObject
                {
                    ["algorithms"] = new JArray { new JObject { ["name"] = VectorAlgorithm, ["kind"] = "hnsw",
                        ["hnswParameters"] = new JObject { ["metric"] = "cosine", ["m"] = 4, ["efConstruction"] = 400, ["efSearch"] = 500 } } },
                    ["profiles"] = new JArray { new JObject { ["name"] = VectorProfile, ["algorithm"] = VectorAlgorithm } }
                }
            };
            string url = _searchEndpoint + "/indexes/" + IndexName + "?api-version=" + SearchApiVersion;
            using (var req = new HttpRequestMessage(HttpMethod.Put, url))
            {
                req.Headers.Add("api-key", _searchKey);
                req.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                using (var res = await Http.SendAsync(req).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode)
                        throw new InvalidOperationException("creating index " + IndexName + " failed: " + (int)res.StatusCode + " " + await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }

        private static JObject Field(string name, string type, bool key = false, bool filterable = false, bool facetable = false, bool sortable = false)
        {
            return new JObject
            {
                ["name"] = name, ["type"] = type, ["key"] = key, ["searchable"] = false, ["filterable"] = filterable,
                ["retrievable"] = true, ["sortable"] = sortable, ["facetable"] = facetable
            };
        }

        // ---- fill ----

        /// <summary>Fingerprints each entry's crop and uploads the rows in batches. Returns the number of rows
        /// the index accepted. Entries whose crop cannot be fingerprinted are skipped and logged.</summary>
        public async Task<int> AddEntriesAsync(IEnumerable<Entry> entries, Action<string> log = null)
        {
            var docs = new List<JObject>();
            int accepted = 0, n = 0;
            foreach (var e in entries)
            {
                n++;
                if (e == null || e.CropJpeg == null || e.CropJpeg.Length == 0) { log?.Invoke("entry " + n + " has no crop, skipped"); continue; }
                float[] vector;
                try { vector = await FingerprintAsync(e.CropJpeg).ConfigureAwait(false); }
                catch (Exception ex) { log?.Invoke("entry " + (e.Id ?? n.ToString()) + " fingerprint failed: " + ex.Message); continue; }

                var doc = new JObject
                {
                    ["@search.action"] = "mergeOrUpload",
                    ["id"] = SafeKey(e.Id ?? Guid.NewGuid().ToString("N")),
                    ["agent"] = e.Agent ?? "",
                    ["label"] = e.Label ?? "",
                    ["confidence"] = e.Confidence,
                    ["agreed"] = e.Agreed ?? "",
                    ["frame"] = e.Frame ?? "",
                    ["tile"] = e.Tile ?? "",
                    ["box"] = e.Box == null ? "" : string.Join(",", e.Box),
                    ["model"] = e.Model ?? "",
                    ["source"] = e.Source ?? "",
                    ["created"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    ["thumb"] = e.ThumbJpeg == null ? "" : Convert.ToBase64String(e.ThumbJpeg),
                    ["fingerprint"] = new JArray(vector)
                };
                docs.Add(doc);
                if (docs.Count >= UploadBatch)
                {
                    accepted += await UploadAsync(docs, log).ConfigureAwait(false);
                    log?.Invoke(n + " entries processed, " + accepted + " rows accepted so far");
                    docs.Clear();
                }
            }
            if (docs.Count > 0) accepted += await UploadAsync(docs, log).ConfigureAwait(false);
            return accepted;
        }

        private async Task<int> UploadAsync(List<JObject> docs, Action<string> log)
        {
            string url = _searchEndpoint + "/indexes/" + IndexName + "/docs/index?api-version=" + SearchApiVersion;
            var body = new JObject { ["value"] = new JArray(docs) };
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.Add("api-key", _searchKey);
                req.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                using (var res = await Http.SendAsync(req).ConfigureAwait(false))
                {
                    string text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!res.IsSuccessStatusCode && res.StatusCode != (HttpStatusCode)207)
                        throw new InvalidOperationException("upload to " + IndexName + " failed: " + (int)res.StatusCode + " " + text);
                    int ok = 0;
                    foreach (var r in (JObject.Parse(text)["value"] as JArray) ?? new JArray())
                    {
                        if (r["status"]?.Value<bool>() == true) ok++;
                        else log?.Invoke("row " + r["key"] + " rejected: " + r["errorMessage"]);
                    }
                    return ok;
                }
            }
        }

        // ---- lookup ----

        /// <summary>The nearest library rows of this agent to the crop, best first.</summary>
        public async Task<List<Match>> FindMatchesAsync(string agent, byte[] cropJpeg, int k = 5)
        {
            float[] vector = await FingerprintAsync(cropJpeg).ConfigureAwait(false);
            var body = new JObject
            {
                ["count"] = false,
                ["select"] = "id,label,confidence,agreed,frame,tile,model,source",
                ["filter"] = "agent eq '" + (agent ?? "").Replace("'", "''") + "'",
                ["top"] = k,
                ["vectorQueries"] = new JArray { new JObject { ["kind"] = "vector", ["vector"] = new JArray(vector), ["fields"] = "fingerprint", ["k"] = k, ["exhaustive"] = true } }
            };
            var result = await SearchAsync(body).ConfigureAwait(false);
            var matches = new List<Match>();
            foreach (var r in (result["value"] as JArray) ?? new JArray())
            {
                double score = r["@search.score"]?.Value<double>() ?? 0;
                matches.Add(new Match
                {
                    Id = r["id"]?.ToString(), Label = r["label"]?.ToString(), Confidence = r["confidence"]?.Value<double>() ?? 0,
                    Agreed = r["agreed"]?.ToString(), Frame = r["frame"]?.ToString(), Tile = r["tile"]?.ToString(),
                    Model = r["model"]?.ToString(), Source = r["source"]?.ToString(),
                    Score = score, Similarity = SimilarityFromScore(score)
                });
            }
            return matches;
        }

        /// <summary>How many rows the library holds for an agent.</summary>
        public async Task<int> CountAsync(string agent)
        {
            var body = new JObject { ["count"] = true, ["top"] = 0, ["filter"] = "agent eq '" + (agent ?? "").Replace("'", "''") + "'" };
            var result = await SearchAsync(body).ConfigureAwait(false);
            return result["@odata.count"]?.Value<int>() ?? 0;
        }

        /// <summary>Azure scores a cosine vector query as 1 / (1 + distance) with distance = 1 - cos, so cos = 2 - 1/score.</summary>
        public static double SimilarityFromScore(double score)
        {
            if (score <= 0) return 0;
            return Clamp(2.0 - 1.0 / score, 0, 1);
        }

        private async Task<JObject> SearchAsync(JObject body)
        {
            string url = _searchEndpoint + "/indexes/" + IndexName + "/docs/search?api-version=" + SearchApiVersion;
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.Add("api-key", _searchKey);
                req.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                using (var res = await Http.SendAsync(req).ConfigureAwait(false))
                {
                    string text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!res.IsSuccessStatusCode) throw new InvalidOperationException("search in " + IndexName + " failed: " + (int)res.StatusCode + " " + text);
                    return JObject.Parse(text);
                }
            }
        }

        // ---- fingerprints ----

        /// <summary>The image fingerprint (1024 numbers) from Azure AI Vision's image retrieval API.</summary>
        public async Task<float[]> FingerprintAsync(byte[] jpeg)
        {
            if (jpeg == null || jpeg.Length == 0) throw new ArgumentException("empty image");
            string url = _visionEndpoint + "/computervision/retrieval:vectorizeImage?api-version=" + VisionApiVersion + "&model-version=" + VisionModelVersion;
            for (int attempt = 1; ; attempt++)
            {
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.Add("Ocp-Apim-Subscription-Key", _visionKey);
                    req.Content = new ByteArrayContent(jpeg);
                    req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    using (var res = await Http.SendAsync(req).ConfigureAwait(false))
                    {
                        string text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (res.IsSuccessStatusCode)
                        {
                            var vec = (JObject.Parse(text)["vector"] as JArray)?.Select(v => v.Value<float>()).ToArray();
                            if (vec == null || vec.Length != VectorDims) throw new InvalidOperationException("fingerprint has " + (vec?.Length ?? 0) + " numbers, expected " + VectorDims);
                            return vec;
                        }
                        bool retryable = (int)res.StatusCode == 429 || (int)res.StatusCode >= 500;
                        if (!retryable || attempt >= 4) throw new InvalidOperationException("fingerprint failed: " + (int)res.StatusCode + " " + text);
                        int waitMs = res.Headers.RetryAfter?.Delta.HasValue == true ? (int)res.Headers.RetryAfter.Delta.Value.TotalMilliseconds : 1500 * attempt;
                        await Task.Delay(Math.Min(waitMs, 15000)).ConfigureAwait(false);
                    }
                }
            }
        }
    }
}

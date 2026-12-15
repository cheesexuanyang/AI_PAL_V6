using System;
using System.ComponentModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MecWise.Blazor.Api.Repositories;
using Microsoft.SemanticKernel;
using MecWise.Blazor.Api.DataAccess;
using Newtonsoft.Json.Linq;
using MecWise.Blazor.Common;
using System.Collections.Generic;
using System.Linq;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    public class DataSourcePlugin
    {
        private static readonly HttpClient _sharedHttpClient   = new HttpClient();
        private static readonly HttpClient _expanderHttpClient = new HttpClient();

        // RAG retrieval diagnostics are noisy — they fire on every chatbot document lookup — so they
        // are OFF by default to keep the shared log file readable while debugging the action plugin.
        // Set the environment variable MECWISE_RAG_LOGS=1 to turn them back on when you need to debug
        // document retrieval. This gate covers ONLY this file's logs; action-plugin and SQL logs are
        // unaffected (they call PluginLogs.Write directly).
        private static readonly bool RagLogsEnabled =
            string.Equals(Environment.GetEnvironmentVariable("MECWISE_RAG_LOGS"), "1", StringComparison.OrdinalIgnoreCase);

        private static void Log(string message)
        {
            if (RagLogsEnabled) PluginLogs.Write(message);
        }

        DBHelper _db;
        ChatAppRepository _chatAppRepository;
        CitationCollector _citationCollector;

        // Optional Azure OpenAI credentials for query expansion
        string _expanderEndpoint;
        string _expanderApiKey;
        string _expanderDeployment;

        // Optional company code: enables the SV_AI_GLOSSARY abbreviation lookup.
        // When null (e.g. the agent flow), the glossary feature is fully skipped.
        string _compCode;


        // Tracks, per matched document, its best score + which pieces matched (with each piece's best score)
        private class ParentMatchInfo
        {
            public string IndexName;
            public string DataSource;
            public string ParentId;
            public double Score;                                       // best relevance score seen
            public Dictionary<string, double> MatchedChunks = new Dictionary<string, double>();  // chunk_id -> best score
        }

        private enum RetrievalMode
        {
            Sections,       // FACT: keep only the matched section + neighbours (the default)
            WholeDocument,  // SUMMARY: keep the whole document, in order, up to budget
            Enumerate       // LIST: exact inventory of every document in the datasource(s)
        }

        // One distinct document discovered by the enumeration path, with its first chunk
        // kept as representative content (so headers like "Position applied" survive).
        private class DocumentInventoryEntry
        {
            public string Title;
            public string FileName;
            public string FileUrl;
            public string DataSource;
            public int BestOrder = int.MaxValue;
            public string FirstChunkContent = string.Empty;
        }

        // Pieces trimmed from a document by the per-document cap in pass 1,
        // revisited in pass 2 if budget remains.
        private class TrimmedPieces
        {
            public ParentMatchInfo Parent;
            public List<JsonDocument> OrderedChunks;
            public List<int> Positions;
        }

        // Matches record/document reference codes like UP-2025-088, POL-CO-003, CSA-72, IR-2026-0203.
        // Content-agnostic: uppercase letters, hyphen-separated segments, ending in digits.
        private static readonly Regex IdTokenRegex =
            new Regex(@"\b[A-Z]{2,6}(?:-[A-Z0-9]{1,8}){0,3}-\d{1,8}\b", RegexOptions.Compiled);

        // Short all-caps tokens (GD, HMG, FY...) — likely org-specific abbreviations worth
        // asking the user to spell out when retrieval comes back empty.
        private static readonly Regex AcronymRegex = new Regex(@"\b[A-Z]{2,6}\b", RegexOptions.Compiled);

        // Inventory questions ("list all the documents", "how many files are there") are
        // detected deterministically so the exact-enumeration path never depends on an AI
        // classifier call. Content-agnostic by design: only generic container nouns appear
        // here — questions using domain-specific nouns ("list all the invoices") are routed
        // by the AI classifier's LIST label instead.
        private static readonly Regex EnumerationIntentRegex = new Regex(
            @"\b(?:list|show|name|enumerate|display|count)\b(?:\w*\s+){0,4}?\b(?:all|every)\b[\s\S]{0,40}?\b(?:documents?|files?|docs?|datasources?|data\s+sources?|knowledge\s+base)\b" +
            @"|\bhow\s+many\b[\s\S]{0,40}?\b(?:documents?|files?|docs?)\b" +
            @"|\btotal\s+number\s+of\s+(?:documents?|files?|docs?)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public DataSourcePlugin()
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _chatAppRepository = new ChatAppRepository(_db);
        }
        public DataSourcePlugin(SessionState session)
        {
            _db = new DBHelper(session.UserID, session.CompCode, session.LangId, ApiSetting.ConnectionString, session.IsAdmin);
            _chatAppRepository = new ChatAppRepository(_db);
        }
        public DataSourcePlugin(CitationCollector citationCollector)
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _chatAppRepository = new ChatAppRepository(_db);
            _citationCollector = citationCollector;
        }
        public DataSourcePlugin(CitationCollector citationCollector, string endpoint, string apiKey, string deployment, string compCode = null)
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _chatAppRepository = new ChatAppRepository(_db);
            _citationCollector  = citationCollector;
            _expanderEndpoint   = endpoint;
            _expanderApiKey     = apiKey;
            _expanderDeployment = deployment;
            _compCode           = compCode;
        }

        // Loads the company's abbreviation glossary (SV_AI_GLOSSARY), keeping rows that are
        // global (blank DATA_SRC) or scoped to one of the datasources being searched.
        // Queries via the plugin's own DBHelper so the whole feature lives in THIS assembly
        // (no cross-DLL dependency to go stale on deployment). Returns an empty list when
        // no comp code was provided, the table doesn't exist, or there are no rows —
        // in all cases retrieval proceeds unchanged.
        private List<KeyValuePair<string, string>> LoadGlossary(Dictionary<string, List<string>> dataSourceDictionary)
        {
            var entries = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrEmpty(_compCode)) return entries;

            try
            {
                var wanted = new HashSet<string>(
                    dataSourceDictionary.Values.SelectMany(v => v),
                    StringComparer.OrdinalIgnoreCase);

                var rows = _db.GetRows(
                    "SELECT DATA_SRC, ABBR, FULL_FORM FROM %<:DBOWNER>SV_AI_GLOSSARY WHERE COMP_CODE = %s AND ACTIVE = 'Y'",
                    _compCode);

                foreach (var row in rows)
                {
                    string ds   = row["DATA_SRC"]?.ToString().Trim() ?? string.Empty;
                    string abbr = row["ABBR"]?.ToString().Trim();
                    string full = row["FULL_FORM"]?.ToString().Trim();
                    if (string.IsNullOrEmpty(abbr) || string.IsNullOrEmpty(full)) continue;
                    if (ds.Length > 0 && !wanted.Contains(ds)) continue;   // scoped to a datasource not being searched

                    entries.Add(new KeyValuePair<string, string>(abbr, full));
                }

                if (entries.Count > 0)
                    Log($"[Glossary] Loaded {entries.Count} term(s): {string.Join("; ", entries.Select(e => e.Key + " = " + e.Value))}");
            }
            catch (Exception ex)
            {
                Log($"[Glossary] Lookup skipped (table missing or DB error): {ex.Message}");
            }

            return entries;
        }

        // Deterministic word-boundary translation of the prompt using the glossary
        // ("GD of HMG" -> "Group Director of Housing Management Group"). Guarantees a
        // correctly spelled-out search query even if the AI expander ignores the glossary.
        private static string ApplyGlossary(string prompt, List<KeyValuePair<string, string>> glossary)
        {
            string translated = prompt;
            foreach (var e in glossary)
                translated = Regex.Replace(translated, $@"\b{Regex.Escape(e.Key)}\b", e.Value, RegexOptions.IgnoreCase);
            return translated;
        }

        // Query expansion: generate 3-5 query variants using Azure OpenAI, fall back to original on error.
        // glossaryText (optional, "ABBR = Full Form; ...") pins the meaning of org-specific
        // abbreviations so the expander doesn't guess wrong expansions.
        private async Task<List<string>> ExpandQueriesAsync(string userPrompt, string glossaryText = null)
        {
            if (string.IsNullOrEmpty(_expanderEndpoint) || string.IsNullOrEmpty(_expanderApiKey) || string.IsNullOrEmpty(_expanderDeployment))
            {
                Log("[QueryExpansion] DISABLED — expander credentials not provided; using original query only.");
                return new List<string> { userPrompt };
            }

            Log($"[QueryExpansion] Requesting variants for: \"{userPrompt}\" (deployment: {_expanderDeployment})");

            try
            {
                var url = $"{_expanderEndpoint.TrimEnd('/')}/openai/deployments/{_expanderDeployment}/chat/completions?api-version=2024-02-15-preview";
                bool isGpt5Expander = _expanderDeployment.ToLower().Contains("gpt-5");
                string glossaryRule = string.IsNullOrWhiteSpace(glossaryText)
                    ? ""
                    : "DOMAIN GLOSSARY — when any of these terms appear in the question, use EXACTLY these meanings and do not guess other expansions: " + glossaryText + ". ";

                var expanderMessages = new[]
                {
                    new { role = "system", content =
                        "You are a search query expansion assistant. Generate alternative search queries for the given question to maximize document retrieval coverage from a knowledge base. " +
                        glossaryRule +
                        "Rules: " +
                        "1) If the question contains abbreviations or acronyms, at least one variant must spell out their most likely full forms. " +
                        "2) If the question asks about multiple distinct entities, documents, topics, or time periods, write one focused variant per entity/document/topic/period instead of repeating them all in every variant. " +
                        "3) Generate 3 variants normally, or up to 5 when rule 2 applies. " +
                        "Return ONLY a valid JSON array of strings. No explanation, no markdown, no code blocks." },
                    new { role = "user", content = userPrompt }
                };
                object body = isGpt5Expander
                    ? (object)new { messages = expanderMessages }
                    : new { messages = expanderMessages, max_tokens = 300, temperature = 0.0 };

                var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Add("api-key", _expanderApiKey);
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

                var response = await _expanderHttpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    Log($"[QueryExpansion] Non-success status: {response.StatusCode}. Using original query.");
                    return new List<string> { userPrompt };
                }

                var json = await response.Content.ReadAsStringAsync();
                string content;
                using (var doc = JsonDocument.Parse(json))
                {
                    content = doc.RootElement
                        .GetProperty("choices")[0]
                        .GetProperty("message")
                        .GetProperty("content")
                        .GetString() ?? string.Empty;
                }

                content = content.Trim();
                int start = content.IndexOf('[');
                int end   = content.LastIndexOf(']');
                if (start >= 0 && end > start)
                    content = content.Substring(start, end - start + 1);

                var expanded = JsonSerializer.Deserialize<List<string>>(content);
                if (expanded != null && expanded.Count > 0)
                {
                    var result = new List<string> { userPrompt };
                    result.AddRange(expanded.Where(q => !string.IsNullOrWhiteSpace(q) && q != userPrompt).Take(5));
                    Log($"[QueryExpansion] Expanded to {result.Count} queries: {string.Join(" | ", result)}");
                    return result;
                }
            }
            catch (Exception ex)
            {
                Log($"[QueryExpansion] Failed: {ex.Message}. Using original query.");
            }

            return new List<string> { userPrompt };
        }

        // Classify what the question needs. Its own small AI call, hidden from the user
        // — same pattern as ExpandQueriesAsync. Falls back to the safe Sections mode on
        // any problem, so a failed/slow classify never breaks retrieval.
        private async Task<RetrievalMode> ClassifyRetrievalModeAsync(string userPrompt)
        {
            // Deterministic short-circuit: obvious inventory questions must ALWAYS take the
            // exact-enumeration path — a mislabel here reintroduces the "7 of 10 documents"
            // bug — so they never ride on the AI classifier.
            if (EnumerationIntentRegex.IsMatch(userPrompt))
            {
                Log("[Classify] Enumeration phrasing detected -> LIST -> Enumerate mode (regex, no AI call).");
                return RetrievalMode.Enumerate;
            }

            if (string.IsNullOrEmpty(_expanderEndpoint) || string.IsNullOrEmpty(_expanderApiKey) || string.IsNullOrEmpty(_expanderDeployment))
            {
                Log("[Classify] DISABLED — expander credentials not provided; defaulting to Sections (FACT) mode.");
                return RetrievalMode.Sections;
            }

            try
            {
                var url = $"{_expanderEndpoint.TrimEnd('/')}/openai/deployments/{_expanderDeployment}/chat/completions?api-version=2024-02-15-preview";
                bool isGpt5Classify = _expanderDeployment.ToLower().Contains("gpt-5");
                var classifyMessages = new[]
                {
                    new { role = "system", content =
                        "You label a user's question by what it needs from a document store. " +
                        "Reply with ONE word only, nothing else:\n" +
                        "FACT = wants a specific figure, clause, name, date, or detail from somewhere in a document.\n" +
                        "SUMMARY = wants an overview, summary, or the overall contents of a whole document.\n" +
                        "LIST = wants an inventory of the document store itself: to list, count, or enumerate ALL the stored documents/files — whatever the question calls them (e.g. 'list all the documents', 'how many files are there')." },
                    new { role = "user", content = userPrompt }
                };
                object body = isGpt5Classify
                    ? (object)new { messages = classifyMessages }
                    : new { messages = classifyMessages, max_tokens = 3, temperature = 0 };

                var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Add("api-key", _expanderApiKey);
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

                var response = await _expanderHttpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    Log($"[Classify] Non-success status: {response.StatusCode}. Defaulting to Sections.");
                    return RetrievalMode.Sections;
                }

                var json = await response.Content.ReadAsStringAsync();
                string content;
                using (var doc = JsonDocument.Parse(json))
                {
                    content = doc.RootElement
                        .GetProperty("choices")[0]
                        .GetProperty("message")
                        .GetProperty("content")
                        .GetString() ?? string.Empty;
                }

                string label = content.Trim().ToUpperInvariant();
                RetrievalMode mode;
                if (label.Contains("LIST"))         mode = RetrievalMode.Enumerate;
                else if (label.Contains("SUMMARY")) mode = RetrievalMode.WholeDocument;
                else                                mode = RetrievalMode.Sections;

                Log($"[Classify] Question labelled: {label} -> {mode}");
                return mode;
            }
            catch (Exception ex)
            {
                Log($"[Classify] Failed: {ex.Message}. Defaulting to Sections.");
                return RetrievalMode.Sections;
            }
        }

        // Reads the order number out of an Azure chunk_id ("..._pages_27")
        private static int ExtractPageOrder(string chunkId)
        {
            if (string.IsNullOrEmpty(chunkId)) return int.MaxValue;     // unknown -> sort to end

            const string marker = "_pages_";
            int idx = chunkId.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return int.MaxValue;

            string tail = chunkId.Substring(idx + marker.Length);
            int end = 0;
            while (end < tail.Length && char.IsDigit(tail[end])) end++;

            return (end > 0 && int.TryParse(tail.Substring(0, end), out int n)) ? n : int.MaxValue;
        }

        // Fetch ALL pieces of one document, returned in correct reading order
        private async Task<List<JsonDocument>> FetchParentChunksAsync(
            string searchEndpoint, string indexName, string dataSource, string parentId)
        {
            var collected = new List<(int Order, JsonDocument Doc)>();
            const int PageSize = 1000;     // Azure AI Search max docs per page
            int skip = 0;

            try
            {
                var requestUri = $"{searchEndpoint}/indexes/{indexName}/docs/search?api-version=2024-07-01";

                while (true)
                {
                    var requestBody = new
                    {
                        search = "*",
                        filter = $"datasource eq '{dataSource}' and parent_id eq '{parentId}'",
                        top    = PageSize,
                        skip   = skip,
                        select = "title,chunk_content,file_url,parent_id,chunk_id,file_name"
                    };

                    var content  = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");
                    var response = await _sharedHttpClient.PostAsync(requestUri, content);

                    if (!response.IsSuccessStatusCode)
                    {
                        Log($"[ParentInjection] Failed to fetch parent chunks for {parentId}: {response.StatusCode}");
                        break;
                    }

                    int pageCount = 0;
                    var jsonResponse = await response.Content.ReadAsStringAsync();
                    using (var jsonDoc = JsonDocument.Parse(jsonResponse))
                    {
                        if (jsonDoc.RootElement.TryGetProperty("value", out var valueArray))
                        {
                            foreach (var documentElement in valueArray.EnumerateArray())
                            {
                                pageCount++;
                                string chunkId = documentElement.TryGetProperty("chunk_id", out var ci) ? ci.GetString() : null;
                                var docJson = JsonSerializer.Serialize(documentElement);
                                collected.Add((ExtractPageOrder(chunkId), JsonDocument.Parse(docJson)));
                            }
                        }
                    }

                    if (pageCount < PageSize) break;   // last page
                    skip += PageSize;
                    if (skip >= 100000) break;         // Azure $skip safety limit
                }
            }
            catch (Exception ex)
            {
                Log($"[ParentInjection] Exception fetching parent chunks: {ex.Message}");
            }

            return collected.OrderBy(c => c.Order).Select(c => c.Doc).ToList();
        }

        // Exact inventory of the selected datasource(s). Similarity search returns the best-K
        // matches and can silently miss documents, so list/count questions take this
        // deterministic filter query instead: every chunk is fetched, collapsed to distinct
        // documents (by parent_id), and returned behind an exact-count header so the model
        // reports the complete set. Returns an empty list on any failure — the caller then
        // falls back to normal retrieval.
        private async Task<List<JsonDocument>> EnumerateDataSourceDocumentsAsync(
            Dictionary<string, List<string>> dataSourceDictionary)
        {
            const int PageSize            = 1000;   // Azure AI Search max docs per page
            const int MaxDocsWithContent  = 100;    // tier 1 cutoff: above this, names only — excerpts would blow the context
            const int MaxDocsListed       = 300;    // tier 2 cutoff: above this, exact count + a sample of names only
            const int SampleDocNames      = 50;     // how many names the tier-3 sample shows
            const int PerDocContentChars  = 1500;   // representative (first) chunk excerpt per document
            const int ContentBudgetChars  = 80000;  // same total budget as normal retrieval

            var docs = new Dictionary<string, DocumentInventoryEntry>();

            try
            {
                JObject objKeys       = _chatAppRepository.GetAzureSearchKeys();
                string searchEndpoint = objKeys["END_PT"].ToString();
                string searchApiKey   = objKeys["API_KEY"].ToString();

                _sharedHttpClient.DefaultRequestHeaders.Remove("api-key");
                _sharedHttpClient.DefaultRequestHeaders.Add("api-key", searchApiKey);

                foreach (var kvp in dataSourceDictionary)
                {
                    string indexName = kvp.Key;
                    var requestUri   = $"{searchEndpoint}/indexes/{indexName}/docs/search?api-version=2024-07-01";

                    foreach (var dataSource in kvp.Value)
                    {
                        int skip = 0;
                        while (true)
                        {
                            var requestBody = new
                            {
                                search = "*",
                                filter = $"datasource eq '{dataSource}'",
                                top    = PageSize,
                                skip   = skip,
                                select = "title,chunk_content,file_url,parent_id,chunk_id,file_name"
                            };

                            var content  = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");
                            var response = await _sharedHttpClient.PostAsync(requestUri, content);
                            if (!response.IsSuccessStatusCode)
                            {
                                Log($"[Enumerate] Chunk fetch failed ({response.StatusCode}) — index: {indexName}, datasource: {dataSource}");
                                break;
                            }

                            int pageCount = 0;
                            var jsonResponse = await response.Content.ReadAsStringAsync();
                            using (var jsonDoc = JsonDocument.Parse(jsonResponse))
                            {
                                if (jsonDoc.RootElement.TryGetProperty("value", out var valueArray))
                                {
                                    foreach (var el in valueArray.EnumerateArray())
                                    {
                                        pageCount++;
                                        string parentId = el.TryGetProperty("parent_id", out var pid) ? pid.GetString() : null;
                                        string fileName = el.TryGetProperty("file_name", out var fn) ? fn.GetString() : null;
                                        string title    = el.TryGetProperty("title",     out var t)  ? t.GetString()  : null;
                                        string chunkId  = el.TryGetProperty("chunk_id",  out var ci) ? ci.GetString() : null;

                                        // One entry per document: parent_id when present, else the file itself
                                        string docKey = !string.IsNullOrEmpty(parentId)
                                            ? $"{indexName}|{dataSource}|{parentId}"
                                            : $"{indexName}|{dataSource}|{fileName ?? title ?? chunkId}";

                                        if (!docs.TryGetValue(docKey, out var entry))
                                        {
                                            entry = new DocumentInventoryEntry { DataSource = dataSource };
                                            docs[docKey] = entry;
                                        }

                                        int order = ExtractPageOrder(chunkId);
                                        string chunkContent = el.TryGetProperty("chunk_content", out var cc) ? cc.GetString() ?? string.Empty : string.Empty;

                                        // Keep the earliest-ordered chunk as the representative; a
                                        // non-empty excerpt from a later chunk beats an empty one.
                                        if (order < entry.BestOrder || string.IsNullOrEmpty(entry.FirstChunkContent))
                                        {
                                            entry.BestOrder = Math.Min(order, entry.BestOrder);
                                            entry.Title     = title    ?? entry.Title;
                                            entry.FileName  = fileName ?? entry.FileName;
                                            entry.FileUrl   = el.TryGetProperty("file_url", out var u) ? u.GetString() : entry.FileUrl;
                                            if (!string.IsNullOrEmpty(chunkContent))
                                                entry.FirstChunkContent = chunkContent;
                                        }
                                    }
                                }
                            }

                            if (pageCount < PageSize) break;   // last page
                            skip += PageSize;
                            if (skip >= 100000) break;         // Azure $skip safety limit
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"[Enumerate] Exception during inventory: {ex.Message}");
                return new List<JsonDocument>();
            }

            if (docs.Count == 0) return new List<JsonDocument>();

            var ordered   = docs.Values.OrderBy(d => d.FileName ?? d.Title ?? string.Empty, StringComparer.OrdinalIgnoreCase).ToList();
            // Three tiers by inventory size: names + excerpts / names only / exact count + sample.
            // The count is exact in every tier; only the detail shrinks.
            bool namesOnly   = ordered.Count > MaxDocsWithContent;
            bool sampledOnly = ordered.Count > MaxDocsListed;
            string dsNames = string.Join(", ", dataSourceDictionary.Values.SelectMany(v => v).Distinct());

            string header =
                $"DOCUMENT_INVENTORY: exactly {ordered.Count} distinct document(s) exist in datasource(s) [{dsNames}]. " +
                (sampledOnly
                    ? $"That is too many to list in one answer, so only the first {SampleDocNames} names (alphabetical) follow as a sample. " +
                      "When answering: state the exact total, show the sample, and ask the user for a keyword, date, or other filter to narrow the list down."
                    : "This list is complete and authoritative — when listing or counting documents, report ALL of them and never omit any." +
                      (namesOnly ? " (Document contents omitted because the inventory is large; ask about a specific document for its details.)" : ""));

            var results = new List<JsonDocument>
            {
                JsonDocument.Parse(JsonSerializer.Serialize(new { title = "Document inventory", chunk_content = header }))
            };

            var listed = sampledOnly ? ordered.Take(SampleDocNames).ToList() : ordered;

            int totalChars = header.Length;
            foreach (var d in listed)
            {
                string name = !string.IsNullOrWhiteSpace(d.FileName) ? d.FileName
                            : !string.IsNullOrWhiteSpace(d.Title)    ? d.Title
                            : d.DataSource;

                string excerpt = string.Empty;
                if (!namesOnly && !string.IsNullOrEmpty(d.FirstChunkContent))
                {
                    excerpt = d.FirstChunkContent.Substring(0, Math.Min(d.FirstChunkContent.Length, PerDocContentChars));
                    if (totalChars + excerpt.Length > ContentBudgetChars) excerpt = string.Empty;
                }
                totalChars += excerpt.Length;

                results.Add(JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    title      = string.IsNullOrWhiteSpace(d.Title) ? name : d.Title,
                    file_name  = d.FileName,
                    file_url   = d.FileUrl,
                    chunk_content = excerpt.Length > 0
                        ? $"[Document: {name} — beginning] {excerpt}"
                        : $"[Document: {name}]"
                })));

                _citationCollector?.AddUnique(string.IsNullOrWhiteSpace(d.Title) ? name : d.Title, d.FileUrl ?? string.Empty);
            }

            Log($"[Enumerate] Inventory complete: {ordered.Count} distinct document(s), {totalChars} chars" +
                $"{(sampledOnly ? $" (sample of {listed.Count} names)" : namesOnly ? " (names only)" : "")}.");
            return results;
        }

        private async Task<List<JsonDocument>> FetchDocumentsFromMultipleIndexes(
            Dictionary<string, List<string>> dataSourceDictionary,
            IEnumerable<string> queries,
            RetrievalMode mode = RetrievalMode.Sections)
        {
            JObject objKeys      = _chatAppRepository.GetAzureSearchKeys();
            string searchEndpoint = objKeys["END_PT"].ToString();
            string searchApiKey   = objKeys["API_KEY"].ToString();
            const string ApiVersion          = "2024-07-01";
            const int ContentBudgetChars     = 80000;  // total chars handed to the model (~20k tokens)
            const int NeighbourWindow        = 2;      // pieces kept on EACH side of a match (tune me)
            const int PerDocBudgetChars      = 20000;  // pass-1 cap per document (Sections mode) so one doc can't crowd out the rest
            const int SearchDepth            = 50;     // candidates per query; the semantic reranker scores up to 50
            const double MinRerankerScore    = 1.9;    // hits below this on the semantic reranker's 0-4 scale are treated as noise
            const double IdMatchScoreBoost   = 1000;   // exact-ID hits sort ahead of everything else
            const string SemanticConfigName  = "default";

            var parentMatches = new Dictionary<string, ParentMatchInfo>(); // key -> match info
            var directChunks  = new List<JsonDocument>();                  // chunks with no parent_id
            var seenContent   = new HashSet<string>();

            _sharedHttpClient.DefaultRequestHeaders.Remove("api-key");
            _sharedHttpClient.DefaultRequestHeaders.Add("api-key", searchApiKey);

            // ---- Step 1: search each datasource; record which pieces matched ----
            foreach (string query in queries)
            {
                foreach (var kvp in dataSourceDictionary)
                {
                    string indexName         = kvp.Key;
                    List<string> dataSources = kvp.Value;

                    foreach (var dataSource in dataSources)
                    {
                        try
                        {
                            var requestUri = $"{searchEndpoint}/indexes/{indexName}/docs/search?api-version={ApiVersion}";

                            // Attempt 1: hybrid + semantic ranking
                            var hybridSemanticBody = new
                            {
                                search = query,
                                vectorQueries = new[]
                                {
                                    new { kind = "text", text = query, fields = "text_vector", k = SearchDepth, exhaustive = false }
                                },
                                filter = $"datasource eq '{dataSource}'",
                                top    = SearchDepth,
                                select = "title,chunk_content,file_url,parent_id,chunk_id,file_name",
                                queryType = "semantic",
                                semanticConfiguration = SemanticConfigName
                            };

                            var hybridSemanticContent  = new StringContent(JsonSerializer.Serialize(hybridSemanticBody), Encoding.UTF8, "application/json");
                            var hybridSemanticResponse = await _sharedHttpClient.PostAsync(requestUri, hybridSemanticContent);

                            string jsonResponse = null;
                            if (hybridSemanticResponse.IsSuccessStatusCode)
                            {
                                jsonResponse = await hybridSemanticResponse.Content.ReadAsStringAsync();
                                Log($"[HybridSearch+Semantic] Success — query: '{query}', index: {indexName}, datasource: {dataSource}");
                            }
                            else
                            {
                                // Semantic configuration may not exist on this index yet — retry hybrid search without semantic ranking
                                Log($"[HybridSearch+Semantic] Failed ({hybridSemanticResponse.StatusCode}), retrying hybrid search without semantic ranking.");
                                var hybridBody = new
                                {
                                    search = query,
                                    vectorQueries = new[]
                                    {
                                        new { kind = "text", text = query, fields = "text_vector", k = SearchDepth, exhaustive = false }
                                    },
                                    filter = $"datasource eq '{dataSource}'",
                                    top    = SearchDepth,
                                    select = "title,chunk_content,file_url,parent_id,chunk_id,file_name"
                                };
                                var hybridContent  = new StringContent(JsonSerializer.Serialize(hybridBody), Encoding.UTF8, "application/json");
                                var hybridResponse = await _sharedHttpClient.PostAsync(requestUri, hybridContent);

                                if (hybridResponse.IsSuccessStatusCode)
                                {
                                    jsonResponse = await hybridResponse.Content.ReadAsStringAsync();
                                    Log($"[HybridSearch] Success — query: '{query}', index: {indexName}, datasource: {dataSource}");
                                }
                                else
                                {
                                    // Fall back to keyword-only if hybrid fails
                                    Log($"[HybridSearch] Failed ({hybridResponse.StatusCode}), falling back to keyword search.");
                                    var keywordBody = new
                                    {
                                        search = query,
                                        filter = $"datasource eq '{dataSource}'",
                                        top    = SearchDepth,
                                        select = "title,chunk_content,file_url,parent_id,chunk_id,file_name"
                                    };
                                    var keywordContent  = new StringContent(JsonSerializer.Serialize(keywordBody), Encoding.UTF8, "application/json");
                                    var keywordResponse = await _sharedHttpClient.PostAsync(requestUri, keywordContent);
                                    if (keywordResponse.IsSuccessStatusCode)
                                        jsonResponse = await keywordResponse.Content.ReadAsStringAsync();
                                }
                            }

                            if (jsonResponse != null)
                            {
                                int dropped = ProcessSearchHits(jsonResponse, indexName, dataSource,
                                    scoreOffset: 0, minRerankerScore: MinRerankerScore,
                                    parentMatches, directChunks, seenContent);
                                if (dropped > 0)
                                    Log($"[ScoreFloor] Dropped {dropped} hit(s) below reranker score {MinRerankerScore} — query: '{query}', datasource: {dataSource}");
                            }
                        }
                        catch (Exception ex)
                        {
                            Log($"Exception searching index: {indexName}, datasource: {dataSource}. Error: {ex.Message}");
                        }
                    }
                }
            }

            // ---- Step 1.5: exact-ID lookups. Reference codes (permit/incident/record IDs) must hit
            // their record even when semantic ranking favours prose, so each detected code gets a
            // quoted keyword search and its documents are pinned to the front of the injection order.
            string originalPrompt = queries.FirstOrDefault() ?? string.Empty;
            var idTokens = IdTokenRegex.Matches(originalPrompt).Cast<Match>()
                .Select(m => m.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToList();

            if (idTokens.Count > 0)
            {
                Log($"[IdLookup] Detected reference code(s) in prompt: {string.Join(", ", idTokens)}");
                foreach (string idToken in idTokens)
                {
                    foreach (var kvp in dataSourceDictionary)
                    {
                        string indexName = kvp.Key;
                        foreach (var dataSource in kvp.Value)
                        {
                            try
                            {
                                var requestUri = $"{searchEndpoint}/indexes/{indexName}/docs/search?api-version={ApiVersion}";
                                var idBody = new
                                {
                                    search = "\"" + idToken + "\"",
                                    queryType  = "simple",
                                    searchMode = "all",
                                    // chunk_content only: a code that appears in a document's TITLE is carried by
                                    // every chunk of that document, which would pin arbitrary chunks to the front.
                                    searchFields = "chunk_content",
                                    filter = $"datasource eq '{dataSource}'",
                                    top    = 5,
                                    select = "title,chunk_content,file_url,parent_id,chunk_id"
                                };
                                var idContent  = new StringContent(JsonSerializer.Serialize(idBody), Encoding.UTF8, "application/json");
                                var idResponse = await _sharedHttpClient.PostAsync(requestUri, idContent);
                                if (idResponse.IsSuccessStatusCode)
                                {
                                    var idJson = await idResponse.Content.ReadAsStringAsync();
                                    // No score floor here: keyword scores are on a different scale, and an exact-ID hit is relevant by construction.
                                    ProcessSearchHits(idJson, indexName, dataSource,
                                        scoreOffset: IdMatchScoreBoost, minRerankerScore: 0,
                                        parentMatches, directChunks, seenContent);
                                    Log($"[IdLookup] Exact search done for '{idToken}' — index: {indexName}, datasource: {dataSource}");
                                }
                                else
                                {
                                    Log($"[IdLookup] Exact search failed ({idResponse.StatusCode}) for '{idToken}' — index: {indexName}, datasource: {dataSource}");
                                }
                            }
                            catch (Exception ex)
                            {
                                Log($"[IdLookup] Exception for '{idToken}': {ex.Message}");
                            }
                        }
                    }
                }
            }

            // ---- Step 2: inject matched sections (+ neighbours), best documents first ----
            // Pass 1 caps each document so a single high-scoring document cannot crowd every other
            // matched document out of the budget; pass 2 returns any leftover budget to the pieces
            // trimmed by that cap.
            var documentsList     = new List<JsonDocument>();
            int totalContentChars = 0;

            var sortedParents = parentMatches.Values.OrderByDescending(p => p.Score).ToList();
            Log($"[Injection] {sortedParents.Count} matched doc(s); filling {ContentBudgetChars}-char budget with matched sections (±{NeighbourWindow} pieces, {PerDocBudgetChars}-char cap per doc in pass 1).");

            var trimmed = new List<TrimmedPieces>();

            foreach (var parent in sortedParents)
            {
                if (totalContentChars >= ContentBudgetChars) break;

                var orderedChunks = await FetchParentChunksAsync(searchEndpoint, parent.IndexName, parent.DataSource, parent.ParentId);
                if (orderedChunks.Count == 0) continue;

                // Where did the matched pieces land in this document, and how well did each score?
                var matchedPositions = new List<int>();
                var positionScores   = new Dictionary<int, double>();
                for (int i = 0; i < orderedChunks.Count; i++)
                {
                    string cid = orderedChunks[i].RootElement.TryGetProperty("chunk_id", out var ci) ? ci.GetString() : null;
                    if (cid != null && parent.MatchedChunks.TryGetValue(cid, out var cs))
                    {
                        matchedPositions.Add(i);
                        positionScores[i] = cs;
                    }
                }

                // Which positions to keep depends on the question type. For FACT questions the
                // positions are emitted in PRIORITY order — best-scored matched piece first, each
                // immediately followed by its nearest neighbours — so when the per-document cap
                // trims, it trims the least relevant pieces, not whatever falls last in the file.
                var keepOrdered = new List<int>();
                var keepSeen    = new HashSet<int>();

                if (mode == RetrievalMode.WholeDocument)
                {
                    // SUMMARY: keep the entire document, in order (budget still applies).
                    for (int i = 0; i < orderedChunks.Count; i++)
                        if (keepSeen.Add(i)) keepOrdered.Add(i);
                }
                else if (matchedPositions.Count == 0)
                {
                    // FACT but match not located — keep just the start (budget-safe).
                    for (int i = 0; i < orderedChunks.Count && i <= 2 * NeighbourWindow; i++)
                        if (keepSeen.Add(i)) keepOrdered.Add(i);
                }
                else
                {
                    // FACT: best-scored matched piece + its neighbours (nearest first), then the next.
                    var rankedPositions = matchedPositions
                        .OrderByDescending(pos => positionScores.TryGetValue(pos, out var s) ? s : 0)
                        .ToList();

                    foreach (int pos in rankedPositions)
                    {
                        for (int dist = 0; dist <= NeighbourWindow; dist++)
                        {
                            int left  = pos - dist;
                            int right = pos + dist;
                            if (left >= 0 && left < orderedChunks.Count && keepSeen.Add(left)) keepOrdered.Add(left);
                            if (dist > 0 && right >= 0 && right < orderedChunks.Count && keepSeen.Add(right)) keepOrdered.Add(right);
                        }
                    }
                }

                // Pass 1: inject kept pieces in priority order, respecting the per-document cap
                // (Sections mode only — SUMMARY questions need the whole document) and global budget.
                int docChars = 0;
                var leftoverPositions = new List<int>();
                foreach (int idx in keepOrdered)
                {
                    if (totalContentChars >= ContentBudgetChars) break;
                    if (mode == RetrievalMode.Sections && docChars >= PerDocBudgetChars)
                    {
                        leftoverPositions.Add(idx);
                        continue;
                    }

                    int added = InjectChunk(orderedChunks[idx], parent, documentsList, seenContent);
                    docChars          += added;
                    totalContentChars += added;
                }

                if (leftoverPositions.Count > 0)
                    trimmed.Add(new TrimmedPieces { Parent = parent, OrderedChunks = orderedChunks, Positions = leftoverPositions });
            }

            // Pass 2: hand any leftover budget to the pieces the per-document cap trimmed.
            foreach (var t in trimmed)
            {
                if (totalContentChars >= ContentBudgetChars) break;
                foreach (int idx in t.Positions)
                {
                    if (totalContentChars >= ContentBudgetChars) break;
                    totalContentChars += InjectChunk(t.OrderedChunks[idx], t.Parent, documentsList, seenContent);
                }
            }

            documentsList.AddRange(directChunks);

            Log($"DataSourcePlugin: injected {documentsList.Count} piece(s) ({totalContentChars} chars) from {sortedParents.Count} matched doc(s) + {directChunks.Count} direct chunk(s).");
            return documentsList;
        }

        // Parses one search response and merges its hits into parentMatches / directChunks.
        // scoreOffset pins priority hits (exact-ID lookups) ahead of everything else.
        // minRerankerScore drops noise: it applies only when the hit actually carries a
        // semantic rerankerScore (0-4 scale) — plain keyword/RRF scores are never floored.
        // Returns how many hits the floor dropped.
        private int ProcessSearchHits(
            string jsonResponse, string indexName, string dataSource,
            double scoreOffset, double minRerankerScore,
            Dictionary<string, ParentMatchInfo> parentMatches,
            List<JsonDocument> directChunks, HashSet<string> seenContent)
        {
            int dropped = 0;
            using (var jsonDoc = JsonDocument.Parse(jsonResponse))
            {
                if (!jsonDoc.RootElement.TryGetProperty("value", out var valueArray)) return dropped;

                foreach (var documentElement in valueArray.EnumerateArray())
                {
                    // Best relevance score for this hit
                    double score = 0;
                    bool hasRerankerScore = false;
                    if (documentElement.TryGetProperty("@search.rerankerScore", out var rs) && rs.ValueKind == JsonValueKind.Number)
                    {
                        score = rs.GetDouble();
                        hasRerankerScore = true;
                    }
                    else if (documentElement.TryGetProperty("@search.score", out var ss) && ss.ValueKind == JsonValueKind.Number)
                    {
                        score = ss.GetDouble();
                    }

                    if (hasRerankerScore && minRerankerScore > 0 && score < minRerankerScore)
                    {
                        dropped++;
                        continue;
                    }

                    string parentId = documentElement.TryGetProperty("parent_id", out var pid) ? pid.GetString() : null;

                    if (!string.IsNullOrEmpty(parentId))
                    {
                        string matchedChunkId = documentElement.TryGetProperty("chunk_id", out var mci) ? mci.GetString() : null;

                        string key = $"{indexName}|{dataSource}|{parentId}";
                        if (!parentMatches.TryGetValue(key, out var info))
                        {
                            info = new ParentMatchInfo
                            {
                                IndexName  = indexName,
                                DataSource = dataSource,
                                ParentId   = parentId,
                                Score      = score + scoreOffset
                            };
                            parentMatches[key] = info;
                        }
                        if (score + scoreOffset > info.Score) info.Score = score + scoreOffset;
                        if (!string.IsNullOrEmpty(matchedChunkId))
                        {
                            double chunkScore = score + scoreOffset;
                            if (!info.MatchedChunks.TryGetValue(matchedChunkId, out var prev) || chunkScore > prev)
                                info.MatchedChunks[matchedChunkId] = chunkScore;
                        }
                    }
                    else
                    {
                        // No parent_id — use the chunk directly
                        string chunkContent = documentElement.TryGetProperty("chunk_content", out var cc) ? cc.GetString() ?? string.Empty : string.Empty;
                        if (!seenContent.Contains(chunkContent))
                        {
                            seenContent.Add(chunkContent);
                            directChunks.Add(JsonDocument.Parse(JsonSerializer.Serialize(documentElement)));

                            string title = documentElement.TryGetProperty("title", out var t) ? t.GetString() : null;
                            if (string.IsNullOrWhiteSpace(title)) title = dataSource;
                            string url = documentElement.TryGetProperty("file_url", out var u) ? u.GetString() : string.Empty;
                            _citationCollector?.AddUnique(title, url);
                        }
                    }
                }
            }
            return dropped;
        }

        // Injects one chunk into the outgoing list (deduped by content); returns the chars consumed.
        private int InjectChunk(JsonDocument chunk, ParentMatchInfo parent,
            List<JsonDocument> documentsList, HashSet<string> seenContent)
        {
            string chunkContent = chunk.RootElement.TryGetProperty("chunk_content", out var cc) ? cc.GetString() ?? string.Empty : string.Empty;
            if (seenContent.Contains(chunkContent)) return 0;

            seenContent.Add(chunkContent);
            documentsList.Add(chunk);
            Log($"[InjectedChunk] {chunkContent.Substring(0, Math.Min(chunkContent.Length, 800))}");

            string title = chunk.RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(title)) title = parent.DataSource;
            string url = chunk.RootElement.TryGetProperty("file_url", out var u) ? u.GetString() : string.Empty;
            _citationCollector?.AddUnique(title, url);

            return chunkContent.Length;
        }

        public async Task<List<JsonDocument>> FetchDocumentsAsync(
            Dictionary<string, List<string>> dataSourceDictionary, string query)
        {
            // Direct callers (Claude / OpenAI Responses services) bypass GetUserSelectedDocAsync,
            // so inventory questions are routed here too — regex only, since this path usually
            // has no classifier credentials.
            if (EnumerationIntentRegex.IsMatch(query))
            {
                Log($"[Enumerate] Enumeration phrasing detected in direct fetch: \"{query}\"");
                var inventory = await EnumerateDataSourceDocumentsAsync(dataSourceDictionary);
                if (inventory.Count > 0) return inventory;
                Log("[Enumerate] Inventory came back empty; falling back to normal retrieval.");
            }

            return await FetchDocumentsFromMultipleIndexes(dataSourceDictionary, new List<string> { query });
        }

        public async Task<List<JsonDocument>> FetchDocumentsAsync(
            Dictionary<string, List<string>> dataSourceDictionary, List<string> queries)
        {
            return await FetchDocumentsFromMultipleIndexes(dataSourceDictionary, queries);
        }

        [KernelFunction]
        [Description("MANDATORY: Retrieve documents from user-selected datasources. ALWAYS call this function when DataSourceDictionary is provided in the system message. This function searches Azure Cognitive Search indexes and returns document chunks containing relevant information based on the user prompt.")]
        public async Task<List<JsonDocument>> GetUserSelectedDocAsync(
    Kernel kernel,
    [Description("The user's question or prompt that needs to be answered using the selected datasources")] string userPrompt,
    [Description("Dictionary mapping index names to lists of datasource names. Format: {IndexName: [datasource1, datasource2, ...]}")] Dictionary<string, List<string>> dataSourceDictionary)
        {
            var startTime = DateTime.Now;
            Log("================ GetUserSelectedDocAsync: new retrieval request ================");
            Log($"UserPrompt: {userPrompt}");
            Log($"DataSourceDictionary: {System.Text.Json.JsonSerializer.Serialize(dataSourceDictionary)}");

            var mode = await ClassifyRetrievalModeAsync(userPrompt);   // decide the strategy first

            // LIST questions get an exact inventory — similarity search can silently miss
            // documents, so "list all" / "how many" must never depend on relevance ranking.
            if (mode == RetrievalMode.Enumerate)
            {
                var inventory = await EnumerateDataSourceDocumentsAsync(dataSourceDictionary);
                if (inventory.Count > 0)
                {
                    var enumDuration = (DateTime.Now - startTime).TotalMilliseconds;
                    Log($"GetUserSelectedDocAsync completed in {enumDuration:F0}ms via enumeration, returned {inventory.Count} document(s).");
                    return inventory;
                }
                Log("[Enumerate] Inventory came back empty; falling back to normal retrieval.");
                mode = RetrievalMode.Sections;
            }

            var glossary = LoadGlossary(dataSourceDictionary);
            string glossaryText = glossary.Count > 0
                ? string.Join("; ", glossary.Select(e => e.Key + " = " + e.Value))
                : null;

            var queries = await ExpandQueriesAsync(userPrompt, glossaryText);

            // Deterministic safety net: also search with the glossary-translated question directly,
            // so a correct spelled-out query exists even if the AI expander ignores the glossary.
            if (glossary.Count > 0)
            {
                string translated = ApplyGlossary(userPrompt, glossary);
                if (!string.Equals(translated, userPrompt, StringComparison.OrdinalIgnoreCase) && !queries.Contains(translated))
                {
                    queries.Insert(1, translated);   // right after the original question
                    Log($"[Glossary] Added translated query: {translated}");
                }
            }

            var result = await FetchDocumentsFromMultipleIndexes(dataSourceDictionary, queries, mode);

            // Nothing survived retrieval: instead of an empty list (which the model reports as
            // "unable to retrieve"), return a guidance note so the model asks the user to clarify —
            // especially org-specific abbreviations no search can resolve on its own.
            if (result.Count == 0)
            {
                string withoutIds = IdTokenRegex.Replace(userPrompt, " ");
                var acronyms = AcronymRegex.Matches(withoutIds).Cast<Match>()
                    .Select(m => m.Value)
                    .Distinct(StringComparer.Ordinal)
                    .Take(8)
                    .ToList();

                string guidance =
                    "NO_RESULTS: the document search found nothing relevant to this question. " +
                    "Do NOT answer from general knowledge, and do NOT just say the information is unavailable. " +
                    (acronyms.Count > 0
                        ? $"The question contains short terms or abbreviations ({string.Join(", ", acronyms)}) whose meaning may be specific to the user's organisation. " +
                          "Briefly tell the user nothing was found, ask what these terms stand for, and once clarified, search again using the spelled-out words."
                        : "Briefly tell the user nothing was found and ask them to rephrase or clarify the question (for example, name the document or spell out any abbreviations), then search again.");

                Log($"[NoResults] Returning clarification guidance. Detected abbreviations: {(acronyms.Count > 0 ? string.Join(", ", acronyms) : "(none)")}");

                var note = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    title = "Retrieval guidance",
                    chunk_content = guidance
                }));
                result = new List<JsonDocument> { note };
            }

            var duration = (DateTime.Now - startTime).TotalMilliseconds;
            Log($"GetUserSelectedDocAsync completed in {duration:F0}ms, returned {result.Count} document(s).");
            return result;
        }
    }
}
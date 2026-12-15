using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using MecWise.Blazor.Api.DataAccess;
using Microsoft.SemanticKernel;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    // One SQL-vector module an agent can search (from a SRC_TYPE=VECTOR detail row).
    // Rows live in dbo.VectorEmbedding of the MecWise application database (the one
    // DBHelper/ApiSetting.ConnectionString points at), ingested by the MecWiseSqlVector
    // ingestor with Azure OpenAI text-embedding-3-small (1536 dims).
    public class VectorModuleTarget
    {
        public string Module { get; set; }             // VectorEmbedding.Module value, e.g. "RECRUIT" (SRC_REF)
        public string Description { get; set; }        // what this module's data contains (SRC_DESC) — shown to the model
        public int TopK { get; set; } = 10;            // TOP_K detail column
        // SourceView -> display-name lookup SQL (%s placeholder receives the hit's
        // KeyValue), e.g. resolve an applicant id to the person's name so answers
        // can cite people, not ids: "SELECT TOP (1) name FROM ... WHERE id = %s".
        public Dictionary<string, string> Lookups { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Optional signature-PK column filters (from PLUGIN_PARAMS "Filters"),
        // e.g. { "DOC_TYPE": "POV" } so the recruitment agent only retrieves
        // applicant CVs. Applied as "AND <col> = value" — the VALUE thus lives
        // in the agentic record, never hard-coded here. Only the columns in
        // AllowedFilterColumns are honored (config cannot inject arbitrary SQL).
        public Dictionary<string, string> Filters { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    // Semantic (vector) search over the SQL Server native VECTOR embedding store.
    // Mirrors DataSourcePlugin's shape: plain class + [KernelFunction], registered
    // with builder.Plugins.AddFromObject(...) and auto-invoked by the model.
    public class VectorSearchPlugin
    {
        // Embeddings are tiny requests; one shared client for the process (same pattern as DataSourcePlugin).
        private static readonly HttpClient _httpClient = new HttpClient();

        private readonly DBHelper _dbHelper;
        private readonly string _compCode;
        private readonly List<VectorModuleTarget> _targets;
        private readonly string _embEndpoint;
        private readonly string _embApiKey;
        private readonly string _embDeployment;

        public VectorSearchPlugin(string compCode, List<VectorModuleTarget> targets,
                                  string embeddingEndpoint, string embeddingApiKey, string embeddingDeployment)
        {
            _dbHelper = new DBHelper(ApiSetting.ConnectionString);
            _compCode = compCode ?? string.Empty;
            _targets = targets ?? new List<VectorModuleTarget>();
            _embEndpoint = embeddingEndpoint;
            _embApiKey = embeddingApiKey;
            _embDeployment = embeddingDeployment;
        }

        // Comma-separated "MODULE — description" list for the system prompt.
        public string DescribeModules()
        {
            return string.Join("; ", _targets.Select(t =>
                t.Module + (string.IsNullOrWhiteSpace(t.Description) ? "" : " — " + t.Description)));
        }

        [KernelFunction("SearchVectorData")]
        [Description("Semantic search over a business module's records (positions, applicants, invoice charges...). " +
                     "Finds records by MEANING, not keywords — use it when the user asks about content, experience, " +
                     "skills, descriptions or 'which records are about X'. Returns the most relevant record snippets.")]
        public async Task<string> SearchVectorDataAsync(
            [Description("The user's question or search phrase, as-is")] string userPrompt,
            [Description("Which module to search (its code name, e.g. RECRUIT or ARINV)")] string moduleName)
        {
            try
            {
                VectorModuleTarget target =
                    _targets.FirstOrDefault(t => string.Equals(t.Module, moduleName, StringComparison.OrdinalIgnoreCase))
                    ?? (_targets.Count == 1 ? _targets[0] : null);
                if (target == null)
                {
                    return "NO_RESULTS: unknown module '" + moduleName + "'. Available modules: " +
                           string.Join(", ", _targets.Select(t => t.Module));
                }

                float[] qv = await EmbedAsync(userPrompt);
                string literal = ToVectorLiteral(qv);

                var hits = QueryEmbeddings(target, literal);
                if (hits.Count == 0)
                {
                    return "NO_RESULTS: no records matched. Tell the user what you searched for and ask them to rephrase.";
                }

                ResolveDisplayNames(target, hits);

                // Same labelling the standalone RAG service used: source + name (or key) + snippet.
                var sb = new StringBuilder();
                sb.AppendLine("Most relevant records from module " + target.Module +
                              " (smaller score = closer match). Answer ONLY from these records; cite names when available, otherwise keys:");
                foreach (var h in hits)
                {
                    var label = new StringBuilder(h.SourceView).Append(' ');
                    label.Append(h.DisplayName == null ? h.KeyValue : h.DisplayName + " (key " + h.KeyValue + ")");
                    if (!string.IsNullOrEmpty(h.RefKey1) && h.RefKey1 != h.KeyValue)
                        label.Append(", ref ").Append(h.RefKey1);
                    if (!string.IsNullOrEmpty(h.RefKey2))
                        label.Append(", ").Append(h.RefKey2);
                    sb.AppendLine("- [" + label + "] " + h.ChunkText);
                }
                return sb.ToString();
            }
            catch (Exception ex)
            {
                PluginLogs.Write("[VectorSearch] " + ex.Message);
                return "NO_RESULTS: vector search failed (" + ex.Message + "). Answer without it and mention data could not be retrieved.";
            }
        }

        private sealed class Hit
        {
            public string SourceView, KeyValue, RefKey1, RefKey2, ChunkText, DisplayName;
            public double Score;
        }

        // Exact cosine search against dbo.VectorEmbedding in the MecWise application DB,
        // through DBHelper like SQLPlugin. The vector rides as an NVARCHAR JSON-array
        // literal and is CAST server-side, so no client-side VECTOR type support is needed.
        // Only these columns may be used as configured Filters. A config value can
        // never inject SQL: the column name is whitelisted here, the value rides as %s.
        private static readonly HashSet<string> AllowedFilterColumns =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "COMP_CODE", "DOC_TYPE", "DEPT_CODE", "RUN_NO", "SRL_NO", "LINE_NO" };

        private List<Hit> QueryEmbeddings(VectorModuleTarget target, string vectorLiteral)
        {
            int topK = target.TopK > 0 ? target.TopK : 10;

            // SECURITY: company scoping is MANDATORY, mirroring SQLPlugin.InjectAccessFilter.
            // VectorEmbedding now carries COMP_CODE as its own column, so scoping is an exact
            // match on the session company. Only an empty session company skips the filter.
            bool scopeByComp = !string.IsNullOrWhiteSpace(_compCode);

            // Predicates are built with %s VALUE placeholders; the args list is filled in the
            // same order. Column names in the template are constants / whitelisted — never config.
            var where = new StringBuilder("WHERE Module = %s\n");
            var args = new List<object> { vectorLiteral, target.Module };
            if (scopeByComp) { where.Append("  AND COMP_CODE = %s\n"); args.Add(_compCode); }

            // Optional filters from the agentic record, e.g. DOC_TYPE = 'POV'.
            if (target.Filters != null)
            {
                foreach (var kv in target.Filters)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                    if (!AllowedFilterColumns.Contains(kv.Key))
                    {
                        PluginLogs.Write("[VectorSearch] ignoring non-whitelisted filter column '" + kv.Key + "'");
                        continue;
                    }
                    where.Append("  AND ").Append(kv.Key.ToUpperInvariant()).Append(" = %s\n");
                    args.Add(kv.Value);
                }
            }

            string sql =
                "DECLARE @q VECTOR(1536) = CAST(%s AS VECTOR(1536));\n" +
                "SELECT TOP (" + topK + ") SourceView, KeyValue, RefKey1, RefKey2, ChunkText,\n" +
                "       VECTOR_DISTANCE('cosine', Embedding, @q) AS score\n" +
                "FROM dbo.VectorEmbedding\n" +
                where +
                "ORDER BY score;";

            JArray rows = _dbHelper.GetRows(sql, args.ToArray());

            var hits = new List<Hit>();
            if (rows == null) return hits;

            foreach (JToken row in rows)
            {
                hits.Add(new Hit
                {
                    SourceView = row["SourceView"]?.ToString(),
                    KeyValue = row["KeyValue"]?.ToString(),
                    RefKey1 = row["RefKey1"]?.Type == JTokenType.Null ? null : row["RefKey1"]?.ToString(),
                    RefKey2 = row["RefKey2"]?.Type == JTokenType.Null ? null : row["RefKey2"]?.ToString(),
                    ChunkText = row["ChunkText"]?.ToString(),
                    Score = row["score"]?.ToObject<double?>() ?? 0d
                });
            }
            return hits;
        }

        // Resolve friendly names per distinct (SourceView, KeyValue) via the source's lookup
        // SQL (a %s template that receives the hit's KeyValue), run through DBHelper.
        private void ResolveDisplayNames(VectorModuleTarget target, List<Hit> hits)
        {
            if (target.Lookups == null || target.Lookups.Count == 0) return;

            var names = new Dictionary<string, string>();
            foreach (var grp in hits.GroupBy(h => h.SourceView + "|" + h.KeyValue))
            {
                Hit first = grp.First();
                string lookupSql;
                if (!target.Lookups.TryGetValue(first.SourceView, out lookupSql) || string.IsNullOrWhiteSpace(lookupSql))
                    continue;
                try
                {
                    string name = _dbHelper.GetAValue(lookupSql, first.KeyValue)?.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                        names[grp.Key] = name.Trim();
                }
                catch (Exception ex)
                {
                    // A broken lookup must not break retrieval — keys still identify the record.
                    PluginLogs.Write("[VectorSearch] name lookup failed for " + first.SourceView + ": " + ex.Message);
                }
            }

            foreach (var h in hits)
            {
                string name;
                if (names.TryGetValue(h.SourceView + "|" + h.KeyValue, out name))
                    h.DisplayName = name;
            }
        }

        // Azure OpenAI embeddings via REST (raw HttpClient, matching DataSourcePlugin's style).
        private async Task<float[]> EmbedAsync(string text)
        {
            string url = _embEndpoint.TrimEnd('/') + "/openai/deployments/" + _embDeployment +
                         "/embeddings?api-version=2023-05-15";

            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("api-key", _embApiKey);
            request.Content = new StringContent(new JObject { ["input"] = text }.ToString(), Encoding.UTF8, "application/json");

            HttpResponseMessage response = await _httpClient.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new Exception("embedding request failed (" + (int)response.StatusCode + "): " + body);

            JToken emb = JObject.Parse(body)["data"]?[0]?["embedding"];
            if (emb == null)
                throw new Exception("embedding response had no data");
            return emb.Select(t => (float)t).ToArray();
        }

        // JSON-array literal SQL Server casts to VECTOR. InvariantCulture is CRITICAL —
        // a locale with ',' as decimal separator would corrupt the array.
        private static string ToVectorLiteral(float[] v)
        {
            var sb = new StringBuilder(v.Length * 12);
            sb.Append('[');
            for (int i = 0; i < v.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(v[i].ToString("R", CultureInfo.InvariantCulture));
            }
            sb.Append(']');
            return sb.ToString();
        }
    }
}

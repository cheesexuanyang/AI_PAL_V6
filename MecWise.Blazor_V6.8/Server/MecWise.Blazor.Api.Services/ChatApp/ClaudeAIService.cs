using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Api.Services.AzureSearchPlugins;
using MecWise.Blazor.Entities.ChatApp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Diagnostics;

namespace MecWise.Blazor.Api.Services
{
    /// <summary>
    /// Calls Anthropic Claude models deployed on Azure AI Foundry (Cognitive Services)
    /// using the Anthropic native messages API.
    ///
    /// Endpoint: https://{resource}.cognitiveservices.azure.com
    /// Appends /anthropic/v1/messages automatically.
    ///
    /// Datasource support:
    ///   Default (Azure AI Search) — documents fetched and injected as context in system prompt.
    ///   SQL                       — Anthropic tool use protocol: Claude generates SQL → we execute → Claude formats results.
    ///   Active Screen             — data fetched and injected as context in system prompt.
    /// </summary>
    public class ClaudeAIService
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(120)
        };

        private readonly DBHelper _db;

        private const string AnthropicVersion = "2023-06-01";
        private const string MessagesPath      = "/anthropic/v1/messages";

        public ClaudeAIService()
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
        }

        // -----------------------------------------------------------------------
        // Core HTTP helper
        // -----------------------------------------------------------------------

        private async Task<JObject> PostAsync(string url, string apiKey, JObject requestBody)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("x-api-key", apiKey);
            request.Headers.Add("anthropic-version", AnthropicVersion);
            request.Content = new StringContent(
                requestBody.ToString(Formatting.None),
                Encoding.UTF8,
                "application/json");

            Debug.WriteLine($"[ClaudeAIService] POST {url}");
            var httpResponse = await _httpClient.SendAsync(request);
            string responseContent = await httpResponse.Content.ReadAsStringAsync();

            if (!httpResponse.IsSuccessStatusCode)
            {
                Console.WriteLine($"[ClaudeAIService] HTTP {(int)httpResponse.StatusCode}: {responseContent}");
                throw new HttpRequestException($"Claude API returned {(int)httpResponse.StatusCode}: {responseContent}");
            }

            return JObject.Parse(responseContent);
        }

        private async Task<JObject> CallMessagesAsync(
            string endpoint,
            string apiKey,
            string modelId,
            string systemPrompt,
            List<JObject> messages,
            double temperature = 0.6,
            int maxTokens = 10000)
        {
            string url = BuildMessagesUrl(endpoint);
            var requestBody = new JObject
            {
                ["model"]       = modelId,
                ["messages"]    = JArray.FromObject(messages),
                ["temperature"] = temperature,
                ["max_tokens"]  = maxTokens
            };
            if (!string.IsNullOrWhiteSpace(systemPrompt))
                requestBody["system"] = systemPrompt;

            return await PostAsync(url, apiKey, requestBody);
        }

        private static string BuildMessagesUrl(string endpoint)
        {
            string trimmed = endpoint.TrimEnd('/');
            return trimmed.EndsWith(MessagesPath) ? trimmed : trimmed + MessagesPath;
        }

        // -----------------------------------------------------------------------
        // Response parsing
        // -----------------------------------------------------------------------

        // Anthropic response: { "content": [{ "type": "text", "text": "..." }], "usage": { "input_tokens": N, "output_tokens": N } }
        private static string ExtractContent(JObject response)
        {
            var content = response["content"] as JArray;
            if (content == null || content.Count == 0) return string.Empty;
            // Find first text block (tool_use responses may have no text block at index 0)
            var textBlock = content.FirstOrDefault(c => c["type"]?.ToString() == "text");
            return textBlock?["text"]?.ToString() ?? string.Empty;
        }

        private static (decimal input, decimal output) ExtractTokens(JObject response)
        {
            var usage = response["usage"];
            if (usage == null) return (0, 0);
            return (
                usage["input_tokens"]?.ToObject<decimal>()  ?? 0,
                usage["output_tokens"]?.ToObject<decimal>() ?? 0
            );
        }

        // -----------------------------------------------------------------------
        // Message builders
        // -----------------------------------------------------------------------

        private static JObject UserMsg(string content) =>
            new JObject { ["role"] = "user",      ["content"] = content };

        private static JObject AssistantMsg(string content) =>
            new JObject { ["role"] = "assistant", ["content"] = content };

        // Builds a multimodal user message with file content blocks + text question.
        // Supports: images (vision), PDFs (native document), text/code files (decoded as text).
        private static JObject BuildUserMsgWithFiles(string textContent, List<FileSearchInfo> files)
        {
            var contentArray = new JArray();

            foreach (var file in files)
            {
                string mediaType = file.FileType?.ToLower() ?? string.Empty;

                if (mediaType.Contains("image"))
                {
                    contentArray.Add(new JObject
                    {
                        ["type"] = "image",
                        ["source"] = new JObject
                        {
                            ["type"]       = "base64",
                            ["media_type"] = mediaType,
                            ["data"]       = file.Base64Data
                        }
                    });
                }
                else if (mediaType == "application/pdf")
                {
                    contentArray.Add(new JObject
                    {
                        ["type"] = "document",
                        ["source"] = new JObject
                        {
                            ["type"]       = "base64",
                            ["media_type"] = "application/pdf",
                            ["data"]       = file.Base64Data
                        }
                    });
                }
                else
                {
                    // Text-based files (.txt, .py, .js, .sql, .cs, etc.) — decode and include as text
                    try
                    {
                        string fileText = Encoding.UTF8.GetString(Convert.FromBase64String(file.Base64Data));
                        contentArray.Add(new JObject
                        {
                            ["type"] = "text",
                            ["text"] = $"[File: {file.FileName}]\n{fileText}"
                        });
                    }
                    catch
                    {
                        contentArray.Add(new JObject
                        {
                            ["type"] = "text",
                            ["text"] = $"[File: {file.FileName}] (binary file — unable to decode as text)"
                        });
                    }
                }
            }

            contentArray.Add(new JObject { ["type"] = "text", ["text"] = textContent });

            return new JObject { ["role"] = "user", ["content"] = contentArray };
        }

        private static List<JObject> BuildMessagesFromHistory(ChatRequest chatReq)
        {
            var messages = new List<JObject>();
            if (chatReq.DETAILS != null)
            {
                foreach (var detail in chatReq.DETAILS)
                {
                    if (detail.MESG_ROLE == "User")
                        messages.Add(UserMsg(detail.MESG_CONT));
                    else if (detail.MESG_ROLE.Contains("Assistant"))
                        messages.Add(AssistantMsg(detail.MESG_CONT));
                }
            }
            messages.Add(UserMsg(chatReq.UserPrompt));
            return messages;
        }

        // -----------------------------------------------------------------------
        // Datasource helpers
        // -----------------------------------------------------------------------

        private static (Dictionary<string, List<string>> dataSourceDict, List<JObject> sqlSources)
            ParseDataSources(ChatRequest chatReq)
        {
            var dataSourceDictionary = new Dictionary<string, List<string>>();
            var sqlSources           = new List<JObject>();

            var latestMessage = chatReq.DETAILS?.LastOrDefault();
            if (latestMessage?.ListOfDataSource == null || !latestMessage.ListOfDataSource.Any())
                return (dataSourceDictionary, sqlSources);

            dataSourceDictionary = latestMessage.ListOfDataSource
                .Where(ds => ds.MDL_CLAS == "Default" && !string.IsNullOrEmpty(ds.INDX_NAME))
                .GroupBy(ds => ds.INDX_NAME)
                .ToDictionary(
                    g => g.Key,
                    g => g.SelectMany(ds => ds.DATA_SRC).ToList());

            sqlSources = latestMessage.ListOfDataSource
                .Where(ds => ds.MDL_CLAS == "SQL")
                .SelectMany(ds => ds.DATA_SRC)
                .Select(src => JObject.Parse(src))
                .ToList();

            return (dataSourceDictionary, sqlSources);
        }

        // Fetch Azure AI Search documents and format as context text, also collecting citations
        private async Task<(string context, List<CitationItem> citations)> FetchSearchContextAsync(
            Dictionary<string, List<string>> dataSourceDictionary,
            string userPrompt)
        {
            var collector = new CitationCollector();
            var plugin    = new DataSourcePlugin(collector);
            var docs      = await plugin.FetchDocumentsAsync(dataSourceDictionary, userPrompt);

            if (docs == null || docs.Count == 0) return (string.Empty, new List<CitationItem>());

            var sb = new StringBuilder();
            sb.AppendLine("Retrieved Knowledge Base Documents:");
            foreach (var doc in docs)
            {
                var root    = doc.RootElement;
                string title   = root.TryGetProperty("title",         out var t) ? t.GetString() : "Untitled";
                string content = root.TryGetProperty("chunk_content", out var c) ? c.GetString() : string.Empty;
                sb.AppendLine($"[Source: {title}] {content}");
            }
            return (sb.ToString(), collector.Citations);
        }

        // Execute SQL and return results as an HTML table string
        private string ExecuteSQL(string query)
        {
            try
            {
                JArray rows = _db.GetRows(query);
                if (rows == null || rows.Count == 0)
                    return $"Query executed: {query}\nResult: No data found.";

                var sb = new StringBuilder("<table border='1'><thead><tr>");
                foreach (var col in rows.First().Children<JProperty>())
                    sb.Append($"<th>{col.Name}</th>");
                sb.Append("</tr></thead><tbody>");
                foreach (var row in rows)
                {
                    sb.Append("<tr>");
                    foreach (var col in row.Children<JProperty>())
                        sb.Append($"<td>{col.Value}</td>");
                    sb.Append("</tr>");
                }
                sb.Append("</tbody></table>");
                return $"Query executed: {query}\n{sb}";
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ClaudeAIService] SQL execution error: {ex.Message}");
                return $"Error executing query '{query}': {ex.Message}";
            }
        }

        // Anthropic tool use protocol for SQL:
        //   Round 1 — send request with execute_sql tool defined.
        //   If Claude calls the tool — execute SQL and send result back (Round 2).
        //   Return final text response.
        private async Task<ChatResponse> GetResponseWithSQLToolAsync(
            string endpoint,
            string apiKey,
            string modelId,
            string systemPrompt,
            List<JObject> messages,
            List<string> sqlSchemas,
            string userId,
            double temperature)
        {
            string url = BuildMessagesUrl(endpoint);

            var tools = new JArray
            {
                new JObject
                {
                    ["name"]        = "execute_sql",
                    ["description"] = "Execute a SQL query against the database and return results formatted as an HTML table. Use this to retrieve data when the user asks a database-related question.",
                    ["input_schema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["query"] = new JObject
                            {
                                ["type"]        = "string",
                                ["description"] = "The SQL query to execute"
                            }
                        },
                        ["required"] = new JArray { "query" }
                    }
                }
            };

            string fullSystem = systemPrompt
                + "\n\nAvailable SQL Schema(s):\n" + string.Join("\n", sqlSchemas)
                + $"\nUser ID for query personalisation: {userId}."
                + " Use the execute_sql tool to run queries when the user asks for database information.";

            // Round 1
            var round1Body = new JObject
            {
                ["model"]       = modelId,
                ["system"]      = fullSystem,
                ["messages"]    = JArray.FromObject(messages),
                ["tools"]       = tools,
                ["temperature"] = temperature,
                ["max_tokens"]  = 10000
            };

            JObject response1    = await PostAsync(url, apiKey, round1Body);
            var     content1     = response1["content"] as JArray;
            decimal inputTokens  = response1["usage"]?["input_tokens"]?.ToObject<decimal>()  ?? 0;
            decimal outputTokens = response1["usage"]?["output_tokens"]?.ToObject<decimal>() ?? 0;

            // Check for tool_use block
            var toolUseBlock = content1?.FirstOrDefault(c => c["type"]?.ToString() == "tool_use");
            if (toolUseBlock == null)
            {
                // No tool call — return text directly
                string text = content1?.FirstOrDefault(c => c["type"]?.ToString() == "text")?["text"]?.ToString() ?? string.Empty;
                return new ChatResponse
                {
                    Response     = text,
                    InputTokens  = inputTokens,
                    OutputTokens = outputTokens,
                    TotalTokens  = inputTokens + outputTokens
                };
            }

            // Execute the requested SQL
            string toolUseId  = toolUseBlock["id"]?.ToString();
            string sqlQuery   = toolUseBlock["input"]?["query"]?.ToString();
            string sqlResult  = ExecuteSQL(sqlQuery);

            Console.WriteLine($"[ClaudeAIService] SQL tool executed. Query: {sqlQuery}");

            // Round 2 — send tool result back
            var messagesR2 = new JArray(messages.Select(m => (JToken)m));
            messagesR2.Add(new JObject { ["role"] = "assistant", ["content"] = content1 });
            messagesR2.Add(new JObject
            {
                ["role"] = "user",
                ["content"] = new JArray
                {
                    new JObject
                    {
                        ["type"]        = "tool_result",
                        ["tool_use_id"] = toolUseId,
                        ["content"]     = sqlResult
                    }
                }
            });

            var round2Body = new JObject
            {
                ["model"]       = modelId,
                ["system"]      = fullSystem,
                ["messages"]    = messagesR2,
                ["temperature"] = temperature,
                ["max_tokens"]  = 10000
            };

            JObject response2     = await PostAsync(url, apiKey, round2Body);
            string  finalText     = ExtractContent(response2);
            decimal inputTokens2  = response2["usage"]?["input_tokens"]?.ToObject<decimal>()  ?? 0;
            decimal outputTokens2 = response2["usage"]?["output_tokens"]?.ToObject<decimal>() ?? 0;

            return new ChatResponse
            {
                Response     = finalText,
                InputTokens  = inputTokens  + inputTokens2,
                OutputTokens = outputTokens + outputTokens2,
                TotalTokens  = inputTokens  + inputTokens2 + outputTokens + outputTokens2
            };
        }

        // -----------------------------------------------------------------------
        // Public API  (mirrors AzureOpenAIService signatures)
        // -----------------------------------------------------------------------

        public async Task<ChatResponse> GetChatResponseAsync(
            ChatRequest chatReq,
            string apiKey,
            string endpoint,
            string deploymentName)
        {
            // 1. Parse datasources from the latest message
            var (dataSourceDictionary, sqlSources) = ParseDataSources(chatReq);

            // 2. Fetch Azure AI Search documents (Default sources)
            string searchContext = string.Empty;
            var searchCitations = new List<CitationItem>();
            if (dataSourceDictionary.Any())
            {
                Console.WriteLine($"[ClaudeAIService] Fetching documents from {dataSourceDictionary.Count} index(es)");
                (searchContext, searchCitations) = await FetchSearchContextAsync(dataSourceDictionary, chatReq.UserPrompt);
            }

            // 3. Fetch Active Screen data
            string activeScreenContext = string.Empty;
            if (chatReq.ActiveScreenFlag == 1)
            {
                var activeScrnPlugin = new ActiveScrnPlugin();
                var activeScrnData   = await activeScrnPlugin.RetrieveActiveScrnData(
                    chatReq.ActiveScreenUserID,
                    chatReq.ActiveScreenSessionID,
                    chatReq.ActiveScreenScrnID);
                activeScreenContext =
                    $"Active Screen Data (Screen ID: {chatReq.ActiveScreenScrnID}):\n{activeScrnData}";
            }

            // 4. Extract SQL schemas
            var sqlSchemas = sqlSources
                .Select(s => s["schema"]?.ToString())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();

            // 5. Build system prompt
            var systemParts = new List<string>
            {
                $"You are a {chatReq.SystemPersona} expert.",
                $"User is a {chatReq.UserPersona}.",
                $"Response Length Setting: {chatReq.RespLen}.",
                "Always return responses formatted in valid HTML and as detailed as possible.",
                "Use appropriate HTML tags like <p>, <ul>, <ol>, <li>, <b>, and <table> to structure the content clearly.",
                "Do not enclose the HTML response with code block markers like ```html```; return only the raw HTML content.",
                "Conduct due diligence in determining which datasource provides meaningful response; include only relevant information.",
                "For all datasources accessed, always cite the source at the end of the response in format: 'Knowledge Source: {list of sources that contributed to the final response}'."
            };

            if (chatReq.StrictlyDataSourceFlag == 1)
                systemParts.Add(
                    "StrictlyDataSourceFlag is enabled. Strictly refer only to information from provided datasources. " +
                    "If no relevant information is available, respond with 'Unable to retrieve relevant information from available datasources.'");

            if (!string.IsNullOrEmpty(searchContext))
                systemParts.Add("Use the following retrieved knowledge base documents to answer the user's question:\n" + searchContext);

            if (!string.IsNullOrEmpty(activeScreenContext))
                systemParts.Add(activeScreenContext);

            string systemPrompt = string.Join(" ", systemParts);

            // 6. Build conversation messages (history + current user message)
            var messages = new List<JObject>();
            if (chatReq.DETAILS != null)
            {
                foreach (var detail in chatReq.DETAILS)
                {
                    if (detail.MESG_ROLE == "User")
                    {
                        if (detail.Documents != null && detail.Documents.Any())
                            messages.Add(BuildUserMsgWithFiles(detail.MESG_CONT, detail.Documents));
                        else
                            messages.Add(UserMsg(detail.MESG_CONT));
                    }
                    else if (detail.MESG_ROLE.Contains("Assistant"))
                        messages.Add(AssistantMsg(detail.MESG_CONT));
                }
            }
            // Use multimodal content block when files are attached
            if (chatReq.Files != null && chatReq.Files.Any())
                messages.Add(BuildUserMsgWithFiles(chatReq.UserPrompt, chatReq.Files));
            else
                messages.Add(UserMsg(chatReq.UserPrompt));

            var startTime = DateTime.Now;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ClaudeAIService.GetChatResponseAsync: Starting, model={deploymentName}, defaultSources={dataSourceDictionary.Count}, sqlSources={sqlSchemas.Count}");

            // 7. Dispatch — SQL sources use tool use protocol; everything else is a direct call
            ChatResponse chatResponse;
            if (sqlSchemas.Any())
            {
                chatResponse = await GetResponseWithSQLToolAsync(
                    endpoint, apiKey, deploymentName,
                    systemPrompt, messages,
                    sqlSchemas, chatReq.USER_ID,
                    (double)chatReq.AITemp);
            }
            else
            {
                JObject result = await CallMessagesAsync(
                    endpoint, apiKey, deploymentName,
                    systemPrompt, messages,
                    temperature: (double)chatReq.AITemp,
                    maxTokens: 10000);

                string responseText = ExtractContent(result);
                (decimal input, decimal output) = ExtractTokens(result);

                chatResponse = new ChatResponse
                {
                    Response     = responseText,
                    InputTokens  = input,
                    OutputTokens = output,
                    TotalTokens  = input + output
                };
            }

            chatResponse.Citations = searchCitations;

            // Append citation sources as HTML directly into the response
            if (searchCitations.Any())
            {
                var citSb = new StringBuilder();
                citSb.Append("<div style='margin-top:12px;padding-top:8px;border-top:1px solid rgba(0,0,0,0.15);'>");
                citSb.Append("<p style='font-size:11px;font-weight:600;margin:0 0 4px 0;'>Sources:</p>");
                foreach (var c in searchCitations)
                {
                    citSb.Append("<div style='font-size:11px;margin:2px 0;'>&#128196; ");
                    if (!string.IsNullOrEmpty(c.Url))
                        citSb.Append($"<a href='{c.Url}' target='_blank' style='text-decoration:underline;'>{c.Title}</a>");
                    else
                        citSb.Append(c.Title);
                    citSb.Append("</div>");
                }
                citSb.Append("</div>");
                chatResponse.Response += citSb.ToString();
            }

            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] ClaudeAIService.GetChatResponseAsync: Done in {(DateTime.Now - startTime).TotalMilliseconds:F0}ms");
            return chatResponse;
        }

        public async Task<List<string>> GetChatSuggestionsAsync(
            ChatRequest chatReq,
            string apiKey,
            string endpoint,
            string deploymentName)
        {
            string systemPrompt =
                "Based on the conversation history, provide exactly three actionable suggestions. " +
                "These suggestions could be frequently asked questions or possible follow-up questions. " +
                "Format each suggestion as a numbered list item, e.g., '1. Suggestion one'. " +
                "If there is no conversation history, respond with 'No suggestions available.'";

            var messages = new List<JObject>();
            if (chatReq.DETAILS != null)
            {
                foreach (var detail in chatReq.DETAILS)
                {
                    if (detail.MESG_ROLE == "User")
                        messages.Add(UserMsg(detail.MESG_CONT));
                    else if (detail.MESG_ROLE.Contains("Assistant"))
                        messages.Add(AssistantMsg(detail.MESG_CONT));
                }
            }
            // Anthropic API requires the first message to be from the user
            while (messages.Count > 0 && messages[0]["role"]?.ToString() == "assistant")
                messages.RemoveAt(0);
            if (messages.Count == 0)
                messages.Add(UserMsg("Please provide suggestions."));

            JObject result  = await CallMessagesAsync(endpoint, apiKey, deploymentName, systemPrompt, messages, temperature: 0.7, maxTokens: 300);
            string  content = ExtractContent(result);

            var suggestions = new List<string>();
            if (!string.IsNullOrEmpty(content))
            {
                foreach (var line in content.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("1.") || trimmed.StartsWith("2.") || trimmed.StartsWith("3."))
                        suggestions.Add(trimmed.Substring(2).TrimStart());
                }
            }
            return suggestions;
        }

        public async Task<Dictionary<string, string>> GetChatTopicDesc(
            SV_OPENAI_CHAT_HIST chat,
            string apiKey,
            string endpoint,
            string deploymentName)
        {
            string systemPrompt =
                "Based on the conversation history, provide the following details: " +
                "1. Chat TOPIC: A concise and descriptive title for the conversation. " +
                "2. Chat DESCRIPTION: A brief summary or overview of the conversation. " +
                "Format the response as a JSON object like this: " +
                "{\"Topic\": \"Your Chat Topic\", \"Description\": \"Your Chat Description\"}. " +
                "Return only the raw JSON object — do not wrap it in markdown code fences or any other text.";

            var messages = new List<JObject>();
            if (chat.DETAILS != null)
            {
                foreach (var detail in chat.DETAILS)
                {
                    if (detail.MESG_ROLE == "User")
                        messages.Add(UserMsg(detail.MESG_CONT));
                    else if (detail.MESG_ROLE.Contains("Assistant"))
                        messages.Add(AssistantMsg(detail.MESG_CONT));
                }
            }
            // Anthropic API requires the first message to be from the user
            while (messages.Count > 0 && messages[0]["role"]?.ToString() == "assistant")
                messages.RemoveAt(0);
            if (messages.Count == 0)
                messages.Add(UserMsg("Please generate a topic and description for this conversation."));

            JObject result  = await CallMessagesAsync(endpoint, apiKey, deploymentName, systemPrompt, messages, temperature: 0.7, maxTokens: 300);
            string  content = ExtractContent(result);

            var output = new Dictionary<string, string>();
            try
            {
                // Strip markdown code fences (```json ... ``` or ``` ... ```) that Claude may add
                string jsonContent = content.Trim();
                if (jsonContent.StartsWith("```"))
                {
                    int firstNewLine = jsonContent.IndexOf('\n');
                    int lastFence    = jsonContent.LastIndexOf("```");
                    if (firstNewLine >= 0 && lastFence > firstNewLine)
                        jsonContent = jsonContent.Substring(firstNewLine + 1, lastFence - firstNewLine - 1).Trim();
                }
                var parsed = JObject.Parse(jsonContent);
                output["Topic"]       = parsed["Topic"]?.ToString()       ?? "No Topic Generated";
                output["Description"] = parsed["Description"]?.ToString() ?? "No Description Generated";
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ClaudeAIService] Error parsing topic/desc JSON: {ex.Message}. Raw content: {content}");
                output["Topic"]       = "Error";
                output["Description"] = "Error generating topic and description.";
            }
            return output;
        }

        public async Task<string> GetExcelChatResponseAsync(
            JObject chatReq,
            string apiKey,
            string endpoint,
            string deploymentName)
        {
            string systemPrompt =
                $"You are an Excel Data expert. " +
                $"User is a {chatReq["UserPersona"]}. " +
                $"Response Length Setting: {chatReq["RespLen"]}. " +
                "Always return responses formatted in valid HTML and as detailed as possible. " +
                "Use appropriate HTML tags like <p>, <ul>, <ol>, <li>, <b>, and <table> to structure the content clearly. " +
                "Do not enclose the HTML response with code block markers like ```html```; return only the raw HTML content. " +
                "Appended below is the Data: " + chatReq["rawCsvText"];

            var messages = new List<JObject>
            {
                UserMsg(chatReq["UserPrompt"]?.ToString() ?? string.Empty)
            };

            double temperature = chatReq["AITemp"] != null
                ? (double)chatReq["AITemp"].ToObject<decimal>()
                : 0.6;

            JObject result = await CallMessagesAsync(endpoint, apiKey, deploymentName, systemPrompt, messages, temperature: temperature, maxTokens: 10000);
            return ExtractContent(result);
        }
    }
}

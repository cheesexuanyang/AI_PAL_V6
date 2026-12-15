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

namespace MecWise.Blazor.Api.Services
{
    /// <summary>
    /// Calls Azure OpenAI models that use the Responses API (e.g. gpt-5.x-codex, o-series)
    /// instead of the Chat Completions API.
    ///
    /// Endpoint: POST {endpoint}/openai/deployments/{deployment}/responses?api-version=2025-03-01-preview
    /// </summary>
    public class OpenAIResponsesService
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(120)
        };

        private readonly DBHelper _db;
        private const string ApiVersion = "2025-04-01-preview";

        public OpenAIResponsesService()
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
        }

        // -----------------------------------------------------------------------
        // Core HTTP helper
        // -----------------------------------------------------------------------

        // Azure AI Foundry Responses API: {endpoint}/openai/responses?api-version=...
        // Model is specified in the request body, not in the URL path.
        private static string BuildUrl(string endpoint) =>
            $"{endpoint.TrimEnd('/')}/openai/responses?api-version={ApiVersion}";

        private async Task<JObject> PostAsync(string url, string apiKey, JObject requestBody)
        {
            Console.WriteLine($"[OpenAIResponsesService] POST {url}");

            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("Authorization", $"Bearer {apiKey}");
            request.Content = new StringContent(
                requestBody.ToString(Formatting.None),
                Encoding.UTF8,
                "application/json");

            var httpResponse = await _httpClient.SendAsync(request);
            string responseContent = await httpResponse.Content.ReadAsStringAsync();

            if (!httpResponse.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"OpenAI Responses API returned {(int)httpResponse.StatusCode} for URL [{url}]: {responseContent}");

            return JObject.Parse(responseContent);
        }

        private async Task<JObject> CallResponsesAsync(
            string endpoint,
            string apiKey,
            string deployment,
            string instructions,
            List<JObject> messages,
            int maxOutputTokens = 10000)
        {
            string url = BuildUrl(endpoint);

            var body = new JObject
            {
                ["model"]             = deployment,
                ["input"]             = JArray.FromObject(messages),
                ["max_output_tokens"] = maxOutputTokens
            };
            if (!string.IsNullOrWhiteSpace(instructions))
                body["instructions"] = instructions;

            return await PostAsync(url, apiKey, body);
        }

        // -----------------------------------------------------------------------
        // Response parsing
        // -----------------------------------------------------------------------

        // Responses API shape: { "output": [{ "type": "message", "content": [{ "type": "output_text", "text": "..." }] }] }
        // Fallback Chat Completions shape: { "choices": [{ "message": { "content": "..." } }] }
        private static string ExtractText(JObject response)
        {
            // Responses API format
            var output = response["output"] as JArray;
            if (output != null && output.Count > 0)
            {
                var msgBlock  = output.FirstOrDefault(o => o["type"]?.ToString() == "message");
                var content   = msgBlock?["content"] as JArray;
                var textBlock = content?.FirstOrDefault(c => c["type"]?.ToString() == "output_text");
                if (textBlock != null)
                    return textBlock["text"]?.ToString() ?? string.Empty;
            }

            // Chat Completions fallback
            return response["choices"]?[0]?["message"]?["content"]?.ToString() ?? string.Empty;
        }

        private static (decimal input, decimal output) ExtractTokens(JObject response)
        {
            var usage = response["usage"];
            if (usage == null) return (0, 0);
            // Responses API uses input_tokens/output_tokens; Chat Completions uses prompt_tokens/completion_tokens
            decimal input  = usage["input_tokens"]?.ToObject<decimal>()
                          ?? usage["prompt_tokens"]?.ToObject<decimal>()
                          ?? 0;
            decimal output = usage["output_tokens"]?.ToObject<decimal>()
                          ?? usage["completion_tokens"]?.ToObject<decimal>()
                          ?? 0;
            return (input, output);
        }

        // -----------------------------------------------------------------------
        // Message builders
        // -----------------------------------------------------------------------

        private static JObject UserMsg(string content) =>
            new JObject { ["role"] = "user",      ["content"] = content };

        private static JObject AssistantMsg(string content) =>
            new JObject { ["role"] = "assistant", ["content"] = content };

        // Responses API multimodal: images use input_image, everything else decoded as input_text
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
                        ["type"]      = "input_image",
                        ["image_url"] = $"data:{mediaType};base64,{file.Base64Data}"
                    });
                }
                else
                {
                    // PDFs and text files — decode and include as input_text
                    try
                    {
                        string fileText = mediaType == "application/pdf"
                            ? $"[File: {file.FileName}] (PDF content — please interpret as document context)"
                            : Encoding.UTF8.GetString(Convert.FromBase64String(file.Base64Data));

                        contentArray.Add(new JObject
                        {
                            ["type"] = "input_text",
                            ["text"] = $"[File: {file.FileName}]\n{fileText}"
                        });
                    }
                    catch
                    {
                        contentArray.Add(new JObject
                        {
                            ["type"] = "input_text",
                            ["text"] = $"[File: {file.FileName}] (binary file — unable to decode as text)"
                        });
                    }
                }
            }

            contentArray.Add(new JObject { ["type"] = "input_text", ["text"] = textContent });

            return new JObject { ["role"] = "user", ["content"] = contentArray };
        }

        // -----------------------------------------------------------------------
        // Datasource helpers  (mirrors ClaudeAIService)
        // -----------------------------------------------------------------------

        private static (Dictionary<string, List<string>> dataSourceDict, List<JObject> sqlSources)
            ParseDataSources(ChatRequest chatReq)
        {
            var dict = new Dictionary<string, List<string>>();
            var sql  = new List<JObject>();

            var latest = chatReq.DETAILS?.LastOrDefault();
            if (latest?.ListOfDataSource == null || !latest.ListOfDataSource.Any())
                return (dict, sql);

            dict = latest.ListOfDataSource
                .Where(ds => ds.MDL_CLAS == "Default" && !string.IsNullOrEmpty(ds.INDX_NAME))
                .GroupBy(ds => ds.INDX_NAME)
                .ToDictionary(g => g.Key, g => g.SelectMany(ds => ds.DATA_SRC).ToList());

            sql = latest.ListOfDataSource
                .Where(ds => ds.MDL_CLAS == "SQL")
                .SelectMany(ds => ds.DATA_SRC)
                .Select(src => JObject.Parse(src))
                .ToList();

            return (dict, sql);
        }

        private async Task<string> FetchSearchContextAsync(
            Dictionary<string, List<string>> dataSourceDict,
            string userPrompt)
        {
            var plugin = new DataSourcePlugin();
            var docs   = await plugin.FetchDocumentsAsync(dataSourceDict, userPrompt);
            if (docs == null || docs.Count == 0) return string.Empty;

            var sb = new StringBuilder("Retrieved Knowledge Base Documents:\n");
            foreach (var doc in docs)
            {
                var root    = doc.RootElement;
                string title   = root.TryGetProperty("title",         out var t) ? t.GetString() : "Untitled";
                string content = root.TryGetProperty("chunk_content", out var c) ? c.GetString() : string.Empty;
                sb.AppendLine($"[Source: {title}] {content}");
            }
            return sb.ToString();
        }

        // -----------------------------------------------------------------------
        // Public API
        // -----------------------------------------------------------------------

        public async Task<ChatResponse> GetChatResponseAsync(
            ChatRequest chatReq,
            string apiKey,
            string endpoint,
            string deploymentName)
        {
            var (dataSourceDict, sqlSources) = ParseDataSources(chatReq);

            string searchContext = string.Empty;
            if (dataSourceDict.Any())
                searchContext = await FetchSearchContextAsync(dataSourceDict, chatReq.UserPrompt);

            string activeScreenContext = string.Empty;
            if (chatReq.ActiveScreenFlag == 1)
            {
                object activeScrnData;
                // Read the record directly when the client told us which one is open; otherwise fall
                // back to the legacy plugin, which infers it from the newest session-log row.
                if (!string.IsNullOrWhiteSpace(chatReq.ActiveScreenKeys)
                    && !string.IsNullOrWhiteSpace(chatReq.ActiveScreenParam))
                {
                    activeScrnData = new ActiveScreenReaderPlugin(
                        chatReq.COMP_CODE, chatReq.ActiveScreenScrnID,
                        chatReq.ActiveScreenKeys, chatReq.ActiveScreenParam).GetCurrentScreenRecord();
                }
                else
                {
                    var activeScrnPlugin = new ActiveScrnPlugin();
                    activeScrnData = await activeScrnPlugin.RetrieveActiveScrnData(
                        chatReq.ActiveScreenUserID,
                        chatReq.ActiveScreenSessionID,
                        chatReq.ActiveScreenScrnID);
                }
                activeScreenContext =
                    $"Active Screen Data (Screen ID: {chatReq.ActiveScreenScrnID}):\n{activeScrnData}";
            }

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

            string instructions = string.Join(" ", systemParts);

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
            if (chatReq.Files != null && chatReq.Files.Any())
                messages.Add(BuildUserMsgWithFiles(chatReq.UserPrompt, chatReq.Files));
            else
                messages.Add(UserMsg(chatReq.UserPrompt));

            var result = await CallResponsesAsync(
                endpoint, apiKey, deploymentName,
                instructions, messages,
                maxOutputTokens: 10000);

            string text = ExtractText(result);
            var (input, output) = ExtractTokens(result);

            return new ChatResponse
            {
                Response     = text,
                InputTokens  = input,
                OutputTokens = output,
                TotalTokens  = input + output
            };
        }

        public async Task<List<string>> GetChatSuggestionsAsync(
            ChatRequest chatReq,
            string apiKey,
            string endpoint,
            string deploymentName)
        {
            string instructions =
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
            while (messages.Count > 0 && messages[0]["role"]?.ToString() == "assistant")
                messages.RemoveAt(0);
            if (messages.Count == 0)
                messages.Add(UserMsg("Please provide suggestions."));

            var result  = await CallResponsesAsync(endpoint, apiKey, deploymentName, instructions, messages, maxOutputTokens: 300);
            string content = ExtractText(result);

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
            string instructions =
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
            while (messages.Count > 0 && messages[0]["role"]?.ToString() == "assistant")
                messages.RemoveAt(0);
            if (messages.Count == 0)
                messages.Add(UserMsg("Please generate a topic and description for this conversation."));

            var result  = await CallResponsesAsync(endpoint, apiKey, deploymentName, instructions, messages, maxOutputTokens: 300);
            string content = ExtractText(result);

            var output = new Dictionary<string, string>();
            try
            {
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
                Console.WriteLine($"[OpenAIResponsesService] Error parsing topic/desc JSON: {ex.Message}. Raw: {content}");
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
            string instructions =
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

            var result = await CallResponsesAsync(endpoint, apiKey, deploymentName, instructions, messages,
                maxOutputTokens: 10000);
            return ExtractText(result);
        }
    }
}

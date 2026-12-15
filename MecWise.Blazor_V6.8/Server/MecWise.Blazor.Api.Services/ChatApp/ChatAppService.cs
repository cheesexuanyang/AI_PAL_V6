using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MecWise.Blazor.Entities.ChatApp;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Api.Repositories;
using MecWise.Blazor.Common;
using System.IO;
using Newtonsoft.Json.Linq;
using ePlatform.Storage;
using System.Web.Services.Description;
using System.Net.Http.Headers;
using System.Net.Http;
using System.Net;
using System.Web;
using System.Windows.Controls.Primitives;
using Newtonsoft.Json;
using System.Diagnostics;

//using Microsoft.SemanticKernel;
//using Microsoft.SemanticKernel.ChatCompletion;
//using Microsoft.SemanticKernel.Connectors.OpenAI;
using Azure.Core;
using MecWise.Blazor.DevExpress;

namespace MecWise.Blazor.Api.Services
{
    public class ChatAppService
    {

        DBHelper _db;
        string _sessionUserId = string.Empty;
        string _sessionEmpeId = string.Empty;
        string _sessionCompCode = string.Empty;
        SessionState _session;
        ChatAppRepository _chatAppRepo;
        AzureOpenAIService _azureOpenAIService;
        ClaudeAIService _claudeAIService;
        OpenAIResponsesService _openAIResponsesService;
        AIAdminConfigService _aiAdminConfigService;

        public ChatAppService()
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _chatAppRepo = new ChatAppRepository(_db);
            _azureOpenAIService = new AzureOpenAIService();
            _claudeAIService = new ClaudeAIService();
            _openAIResponsesService = new OpenAIResponsesService();
            _aiAdminConfigService = new AIAdminConfigService();
        }

        public ChatAppService(SessionState session)
        {
            _session = session;
            // Kept for the attachment restore below: a conversation's uploaded documents are only
            // handed back to the user who owns that conversation.
            _sessionUserId = session.UserID;
            _sessionCompCode = session.CompCode;
            // Datasource entitlement is by AI Employee Group, which is keyed on the employee.
            _sessionEmpeId = session.EmpeID;

            _db = new DBHelper(session.UserID, session.CompCode, session.LangId, ApiSetting.ConnectionString, session.IsAdmin);
            _chatAppRepo = new ChatAppRepository(_db);
            _azureOpenAIService = new AzureOpenAIService();
            _claudeAIService = new ClaudeAIService();
            _openAIResponsesService = new OpenAIResponsesService();
            _aiAdminConfigService = new AIAdminConfigService();
        }

        private static bool IsClaudeDeployment(string deploymentName) =>
            !string.IsNullOrWhiteSpace(deploymentName) &&
            deploymentName.IndexOf("claude", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsResponsesApiDeployment(string deploymentName) =>
            !string.IsNullOrWhiteSpace(deploymentName) &&
            deploymentName.IndexOf("codex", StringComparison.OrdinalIgnoreCase) >= 0;


        #region ChatHistory
        // A conversation belongs to the company it was started in. The repository finds the list by
        // model/agent and user, and the messages by chat number alone - and both repeat across
        // companies: models and agents are often set up with the same numbers in several companies,
        // and run numbers are counted per company. So only the logged-in company's rows are handed
        // back. The company comes from the session, never from the browser's request; with no session
        // company (no Session header) nothing is filtered, as before.
        public IEnumerable<SV_OPENAI_CHAT_HIST> Get(string chatBotVer, string userID, bool includeDetails, bool includeDeleted)
        {
            var chats = _chatAppRepo.GetAll(chatBotVer, userID, includeDetails, includeDeleted);
            if (string.IsNullOrWhiteSpace(_sessionCompCode)) return chats;

            return chats.Where(chat => IsSessionCompany(chat.COMP_CODE)).ToList();
        }
        public IEnumerable<SV_OPENAI_CHAT_HIST_DETL> GetChatHistDetl(string runNo)
        {
            var messages = _chatAppRepo.GetChatHistDetl(runNo).ToList();
            if (!string.IsNullOrWhiteSpace(_sessionCompCode))
            {
                messages = messages.Where(message => IsSessionCompany(message.COMP_CODE)).ToList();
            }
            RestoreConversationDocuments(runNo, messages);
            return messages;
        }

        private bool IsSessionCompany(string compCode)
        {
            return string.Equals((compCode ?? string.Empty).Trim(), _sessionCompCode.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // Puts uploaded documents back on the messages they were sent in, so reopening a
        // conversation shows the pictures again instead of bare text.
        //
        // The entity already carries a Documents list and the chat page already renders it — it was
        // simply never persisted, so it came back empty. The files themselves have been filed
        // against the conversation since the attachment work, so this only has to find them and
        // hand them back.
        //
        // Images are returned with their bytes (they are downsized on upload, so ~50-150KB each);
        // anything else is returned as name-only, which is exactly what the chat page draws for a
        // non-image. Never throws: a conversation must still open if its files have gone missing.
        private void RestoreConversationDocuments(string runNo, List<SV_OPENAI_CHAT_HIST_DETL> messages)
        {
            if (messages == null || messages.Count == 0 || string.IsNullOrWhiteSpace(runNo)) return;

            try
            {
                // Ownership: hand a conversation's documents only to the user who owns it. The
                // browser asks by run number alone, so prove it belongs to this session first -
                // in the session's company, as run numbers repeat across companies.
                var chatRows = string.IsNullOrWhiteSpace(_sessionCompCode)
                    ? _db.GetRows(
                        "SELECT COMP_CODE, DOC_TYPE, DEPT_CODE, USER_ID FROM %<:DBOWNER>SV_OPENAI_CHAT_HIST WHERE RUN_NO = %s",
                        runNo)
                    : _db.GetRows(
                        "SELECT COMP_CODE, DOC_TYPE, DEPT_CODE, USER_ID FROM %<:DBOWNER>SV_OPENAI_CHAT_HIST WHERE COMP_CODE = %s AND RUN_NO = %s",
                        _sessionCompCode, runNo);
                var chat = chatRows?.FirstOrDefault() as JObject;
                if (chat == null) return;

                string owner = chat["USER_ID"].ToStr();
                if (!string.IsNullOrWhiteSpace(_sessionUserId) &&
                    !string.Equals(owner, _sessionUserId, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine($"[ChatApp] Documents for chat {runNo} withheld: owned by '{owner}'.");
                    return;
                }

                string keyCode = string.Concat(chat["COMP_CODE"].ToStr(), ":", chat["DOC_TYPE"].ToStr(), ":",
                                               chat["DEPT_CODE"].ToStr(), ":", runNo);

                var files = _db.GetRows(
                    "SELECT * FROM %<:DBOWNER>SV_EPF_UPLD_FILE WHERE KEY_CODE = %s ORDER BY LINE_NO", keyCode);
                if (files == null) return;

                var fileService = new FileService();

                foreach (var row in files)
                {
                    JObject file = row as JObject;
                    if (file == null) continue;

                    // A report the Report Design agent made from data is filed here too (its later turns rebuild from it), but
                    // it is the agent's, shown on its own card under the reply - not one of the user's uploads.
                    if (file["FILE_REMARKS"].ToStr().StartsWith(AzureSearchPlugins.ReportDesignPlugin.MadeFileRemark, StringComparison.Ordinal)) continue;

                    string friendly = file["FRIENDLY_NAME"].ToStr();
                    string stored = file["UPLD_FILENAME"].ToStr();
                    string ext = file["FILE_EXT"].ToStr().TrimStart('.').ToLowerInvariant();
                    bool isImage = ext.In("jpg", "jpeg", "png", "gif", "bmp", "webp", "tif", "tiff");

                    // Which message it was sent in, stamped into FILE_REMARKS when it was filed.
                    // Documents filed before that stamp existed land on the first user message,
                    // which is where a single-upload conversation had it anyway.
                    var target = MessageForDocument(messages, file["FILE_REMARKS"].ToStr());
                    if (target == null) continue;

                    string base64 = null;
                    if (isImage)
                    {
                        byte[] bytes = fileService.GetUploadFileBytes(stored);
                        if (bytes != null && bytes.Length > 0) base64 = Convert.ToBase64String(bytes);
                    }

                    if (target.Documents == null) target.Documents = new List<FileSearchInfo>();
                    target.Documents.Add(new FileSearchInfo
                    {
                        FileName = friendly,
                        FileType = isImage ? "image/" + (ext == "jpg" ? "jpeg" : ext) : ext,
                        Base64Data = base64
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ChatApp] Could not restore documents for chat {runNo}: {ex.Message}");
            }
        }

        // Reads the "[msg <line>]" stamp written when the document was filed and returns that
        // message; falls back to the first user message when there is no stamp (documents uploaded
        // before the stamp existed) or the stamped message has since gone.
        private SV_OPENAI_CHAT_HIST_DETL MessageForDocument(List<SV_OPENAI_CHAT_HIST_DETL> messages, string remarks)
        {
            var stamp = Regex.Match(remarks ?? string.Empty, @"\[msg (\d+(?:\.\d+)?)\]");
            if (stamp.Success && decimal.TryParse(stamp.Groups[1].Value, out decimal lineNo))
            {
                var exact = messages.FirstOrDefault(m => m.LINE_NO == lineNo);
                if (exact != null) return exact;
            }

            return messages.FirstOrDefault(m => (m.MESG_ROLE ?? string.Empty).Contains("User"))
                   ?? messages.FirstOrDefault();
        }

        public IEnumerable<SV_OPENAI_CHAT_HIST> GetLatest()
        {
            return _chatAppRepo.GetLatest();
        }
        public SV_OPENAI_CHAT_HIST GetChatHistory(string compCode, string docType, string deptCode, string runNo, int noOfDetails = 0)
        {
            SV_OPENAI_CHAT_HIST chatHist = _chatAppRepo.GetChatHistory(compCode, docType, deptCode, runNo, noOfDetails);

            return chatHist;
        }

        public bool AddChatHistory(SV_OPENAI_CHAT_HIST newChatHistory)
        {
            return _chatAppRepo.CRUD_ChatHistory(newChatHistory, "I");
        }

        public bool UpdateChatHistory(SV_OPENAI_CHAT_HIST newChatHistory)
        {
            return _chatAppRepo.CRUD_ChatHistory(newChatHistory, "U");
        }
        public bool DeleteChatHistory(SV_OPENAI_CHAT_HIST newChatHistory)
        {
            bool deleted = _chatAppRepo.CRUD_ChatHistory(newChatHistory, "D");
            if (deleted) DeleteConversationAttachments(newChatHistory);
            return deleted;
        }

        // Documents uploaded in a chat are filed against that chat's own record, so they live
        // exactly as long as the conversation does — no age sweep, nothing to tune, and no timer
        // that can delete a receipt from a conversation someone is still working through.
        // Anything already copied onto a saved form is a SEPARATE attachment on that record and is
        // untouched here, so deleting the chat never removes a receipt from a filed claim.
        // Never throws: failing to tidy up must not turn a successful delete into an error.
        private void DeleteConversationAttachments(SV_OPENAI_CHAT_HIST chat)
        {
            if (chat == null) return;

            string keyCode = string.Concat(chat.COMP_CODE, ":", chat.DOC_TYPE, ":", chat.DEPT_CODE, ":", chat.RUN_NO);
            try
            {
                var rows = _db.GetRows("SELECT * FROM %<:DBOWNER>SV_EPF_UPLD_FILE WHERE KEY_CODE = %s", keyCode);
                if (rows == null) return;

                var fileService = new FileService();
                foreach (var row in rows)
                {
                    try
                    {
                        JObject attachment = row as JObject;
                        if (attachment == null) continue;
                        fileService.DeleteUploadFile(ApiSetting.UploadFolderAbsolutePath, attachment);
                    }
                    catch (Exception exRow)
                    {
                        Debug.WriteLine($"[ChatApp] Could not delete attachment on {keyCode}: {exRow.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ChatApp] Attachment cleanup for {keyCode} failed: {ex.Message}");
            }
        }

        public bool AddChatHistoryDetail(SV_OPENAI_CHAT_HIST_DETL newChatHistoryDetail)
        {
            return _chatAppRepo.CRUD_ChatHistoryDetail(newChatHistoryDetail, "I");
        }

        //public bool UpdateChatHistoryDetail(SV_OPENAI_CHAT_HIST_DETL chatHistoryDetail)
        //{
        //    return _chatAppRepo.CRUD_ChatHistoryDetail(chatHistoryDetail, "U");
        //}

        public bool DeleteChatHistoryDetail(SV_OPENAI_CHAT_HIST_DETL chatHistoryDetail)
        {
            return _chatAppRepo.CRUD_ChatHistoryDetail(chatHistoryDetail, "D");
        }
        #endregion


        #region OpenAI
        public JArray GetAllOpenAI(string compCode, string docType)
        {
            return _chatAppRepo.GetAllOpenAI(compCode, docType);
        }
        public async Task<JObject> GetOpenAI(string compCode, string docType, string deptCode, bool includeDetails, string runNo, string accessID)
        {
            JObject obj = _chatAppRepo.GetOpenAI(compCode, docType, deptCode, includeDetails, runNo);


            // combined index -> retrieve datasources
            if (includeDetails && obj.ContainsKey("DETAILS"))
            {
                var details = obj["DETAILS"].ToObject<List<SV_MF_OPENAI_DETL_DOC>>();

                JObject objKeys = _chatAppRepo.GetAzureSearchKeys();
                string DataSourceEndpoint = objKeys["END_PT"].ToString();
                string DataSourceApiKey = objKeys["API_KEY"].ToString();

                foreach (var detail in details)
                {
                    if (!string.IsNullOrEmpty(detail.INDX_NAME))
                    {
                        detail.DATA_SRC = await _azureOpenAIService.GetDatasourcesFromIndexAsync(DataSourceEndpoint, DataSourceApiKey, detail.INDX_NAME, accessID);
                    }
                }

                // Only offer the datasources this user's Data Access IDs allow in the selected AI
                // model. The caller passes no run number when it wants the latest model, so take
                // the one the rows actually came from.
                string resolvedRunNo = runNo.IsEmpty()
                    ? details.Select(d => d.RUN_NO).FirstOrDefault(r => !r.IsEmpty()).ToStr()
                    : runNo;

                details = FilterToPermittedDataSources(details, compCode, docType, deptCode, resolvedRunNo);

                obj["DETAILS"] = JArray.FromObject(details);
            }

            return obj;
        }

        /// <summary>
        /// Keeps only the datasources the session employee's AI Employee Groups grant in the
        /// selected AI model. A source no active group grants today is hidden, so a newly added
        /// source stays private until somebody entitles it. Document sources (MDL_CLAS 'Default') are matched on their Azure Search
        /// datasource names; SQL sources on their TITLE, under the index name 'Database Sources'
        /// that Chat.razor gives them. The internal AI_Filter row is left alone. An index left
        /// with nothing visible is dropped, so its heading disappears from the panel.
        /// NOTE: hiding a SQL source stops it being selected, but SQLPlugin still scopes its
        /// queries by COMP_CODE alone -- whoever CAN select one can ask about any employee in
        /// their company, so entitle the HR sources to HR modules.
        /// </summary>
        private List<SV_MF_OPENAI_DETL_DOC> FilterToPermittedDataSources(
            List<SV_MF_OPENAI_DETL_DOC> details,
            string compCode, string docType, string deptCode, string runNo)
        {
            if (details == null || details.Count == 0) return details;

            Dictionary<string, List<string>> permitted;
            try
            {
                // No session user means no rights to resolve, so nothing can be granted.
                if (_sessionUserId.IsEmpty()) return NoSelectableSources(details);

                // An AI admin holds MDULE_ID '%' -- the existing "every module" grant. They
                // maintain these datasources, so they see the unfiltered list.
                if (_chatAppRepo.IsAIAdmin(_sessionUserId)) return details;

                // Groups list employees; a login with no employee belongs to no group.
                if (_sessionEmpeId.IsEmpty()) return NoSelectableSources(details);

                permitted = _chatAppRepo.GetPermittedDataSources(
                    _sessionEmpeId, compCode, docType, deptCode, runNo);
            }
            catch (Exception ex)
            {
                // Entitlement could not be resolved -- offer nothing selectable rather than
                // unentitled sources. Deliberately fails closed, as the rights checks elsewhere do.
                Debug.WriteLine($"[Entitlement] GetPermittedDataSources failed for {_sessionUserId}: {ex.Message}");
                return NoSelectableSources(details);
            }

            List<string> allowedSqlTitles;
            permitted.TryGetValue(ChatAppRepository.SqlIndexName, out allowedSqlTitles);

            var kept = new List<SV_MF_OPENAI_DETL_DOC>();
            foreach (var detail in details)
            {
                if (detail.MDL_CLAS == "SQL")
                {
                    if (allowedSqlTitles != null &&
                        allowedSqlTitles.Contains(detail.TITLE.ToStr(), StringComparer.OrdinalIgnoreCase))
                    {
                        kept.Add(detail);
                    }
                    continue;
                }

                if (detail.MDL_CLAS != "Default")
                {
                    kept.Add(detail);
                    continue;
                }

                // An index Azure Search returned no facets for has nothing to offer either way.
                if (detail.DATA_SRC == null || detail.DATA_SRC.Length == 0) continue;

                List<string> allowed;
                if (!permitted.TryGetValue(detail.INDX_NAME.ToStr(), out allowed))
                {
                    continue;   // nothing under this index is entitled to anyone
                }

                detail.DATA_SRC = detail.DATA_SRC
                    .Where(src => src != null && allowed.Contains(src, StringComparer.OrdinalIgnoreCase))
                    .ToArray();

                if (detail.DATA_SRC.Length > 0) kept.Add(detail);
            }

            return kept;
        }

        /// <summary>
        /// Everything the panel would offer, minus every source a user could select -- what is
        /// returned when entitlement cannot be resolved. Keeps the internal AI_Filter row, which
        /// the chat needs and nobody picks.
        /// </summary>
        private static List<SV_MF_OPENAI_DETL_DOC> NoSelectableSources(List<SV_MF_OPENAI_DETL_DOC> details)
        {
            return details.Where(d => d.MDL_CLAS != "Default" && d.MDL_CLAS != "SQL").ToList();
        }

        public bool AddOpenAI(JObject newOpenAI)
        {
            return _chatAppRepo.CRUD_OpenAI(newOpenAI, "I");
        }

        public bool UpdateOpenAI(JObject newOpenAI)
        {
            return _chatAppRepo.CRUD_OpenAI(newOpenAI, "U");
        }
        public bool DeleteOpenAI(JObject newOpenAI, bool includeDataSource)
        {
            if (includeDataSource)
            {
                _chatAppRepo.DeleteAllDataSources(newOpenAI);
            }
            return _chatAppRepo.CRUD_OpenAI(newOpenAI, "D");
        }
        #endregion

        #region OpenAI Promo Msg
        public JObject GetPromoMsg(int promoID)
        {
            return _chatAppRepo.GetPromoMsg(promoID);
        }
        #endregion

        #region Azure Search DataSources
        public bool AddDataSource(JObject openAIDetail)
        {
            return _chatAppRepo.CRUD_DataSources(openAIDetail, "I");
        }
        public bool UpdateDataSource(JObject openAIDetail)
        {
            return _chatAppRepo.CRUD_DataSources(openAIDetail, "U");
        }
        public bool DeleteDataSource(JObject openAIDetail)
        {
            return _chatAppRepo.CRUD_DataSources(openAIDetail, "D");
        }
        #endregion


        #region Chat
        //public bool GetResp(ChatRequest chatReq)
        //{
        //    // API connection stuff

        //    // get response

        //    // update chat history detl

        //    // return bool (response received?) 
        //    // return chat information? / refresh client page that calls the chat history? -> need 1 func in repo that returns FULL chat history & user chat history?

        //}
        // AIPal is granted like an agent (AgentService, "AIPal access"). The answering calls check it
        // here as well, so hiding AIPal in the browser is not the only thing keeping it closed.
        public const string AIPalDeniedMessage = "You do not have access to AI Pal. Please contact your administrator.";

        private bool CanUseAIPal()
        {
            AgentService agents = _session == null ? new AgentService() : new AgentService(_session);
            return agents.CanUseAIPal(_sessionCompCode);
        }

        public async Task<ChatResponse> GetChatResponseAsync(ChatRequest chatReq)
        {
            if (!CanUseAIPal()) return new ChatResponse { Response = AIPalDeniedMessage };

            try
            {
                JObject config = _chatAppRepo.GetOpenAIKeys(chatReq.COMP_CODE, chatReq.DOC_TYPE, chatReq.DEPT_CODE, chatReq.RUN_NO);
                string apiKey = config?["API_KEY"]?.ToString() ?? string.Empty;
                string endpoint = config?["END_PT"]?.ToString() ?? string.Empty;
                string deploymentName = config?["DEPL_NAME"]?.ToString() ?? string.Empty;

                if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(deploymentName))
                {
                    ErrorLog.WriteLog("APIServices", "", null, new InvalidOperationException("API key, endpoint, or deployment name is missing."));
                    return new ChatResponse();
                }

                if (IsClaudeDeployment(deploymentName))
                    return await _claudeAIService.GetChatResponseAsync(chatReq, apiKey, endpoint, deploymentName);

                if (IsResponsesApiDeployment(deploymentName))
                    return await _openAIResponsesService.GetChatResponseAsync(chatReq, apiKey, endpoint, deploymentName);

                return await _azureOpenAIService.GetChatResponseAsync(chatReq, apiKey, endpoint, deploymentName);
            }
            catch (Exception ex)
            {
                // Log the error for debugging purposes
                Console.WriteLine($"Error in GetChatResponseAsync: {ex.Message}");
                throw;
            }
        }

        public async Task<List<string>> GetChatSuggestionsAsync(ChatRequest chatReq)
        {
            if (!CanUseAIPal()) return new List<string>();

            try
            {
                JObject config = _chatAppRepo.GetOpenAIKeys(chatReq.COMP_CODE, chatReq.DOC_TYPE, chatReq.DEPT_CODE, chatReq.RUN_NO);
                string apiKey = config?["API_KEY"]?.ToString() ?? string.Empty;
                string endpoint = config?["END_PT"]?.ToString() ?? string.Empty;
                string deploymentName = config?["DEPL_NAME"]?.ToString() ?? string.Empty;

                if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(deploymentName))
                {
                    ErrorLog.WriteLog("APIServices", "", null, new InvalidOperationException("API key, endpoint, or deployment name is missing."));
                    return new List<string>();
                }

                if (IsClaudeDeployment(deploymentName))
                    return await _claudeAIService.GetChatSuggestionsAsync(chatReq, apiKey, endpoint, deploymentName);

                if (IsResponsesApiDeployment(deploymentName))
                    return await _openAIResponsesService.GetChatSuggestionsAsync(chatReq, apiKey, endpoint, deploymentName);

                return await _azureOpenAIService.GetChatSuggestionsAsync(chatReq, apiKey, endpoint, deploymentName);
            }
            catch (Exception ex)
            {
                // Log the error for debugging purposes
                Console.WriteLine($"Error in GetChatSuggestionsAsync: {ex.Message}");
                throw;
            }
        }

        public async Task<Dictionary<string, string>> GetChatTopicDescAsync(SV_OPENAI_CHAT_HIST chat)
        {
            try
            {
                JObject config = _chatAppRepo.GetOpenAIKeys(chat.COMP_CODE, chat.REF_DOC_TYPE, chat.REF_DEPT_CODE, chat.REF_RUN_NO);
                string apiKey = config?["API_KEY"]?.ToString() ?? string.Empty;
                string endpoint = config?["END_PT"]?.ToString() ?? string.Empty;
                string deploymentName = config?["DEPL_NAME"]?.ToString() ?? string.Empty;

                if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(deploymentName))
                {
                    ErrorLog.WriteLog("APIServices", "", null, new InvalidOperationException("API key, endpoint, or deployment name is missing."));
                    return new Dictionary<string, string>();
                }

                if (IsClaudeDeployment(deploymentName))
                    return await _claudeAIService.GetChatTopicDesc(chat, apiKey, endpoint, deploymentName);

                if (IsResponsesApiDeployment(deploymentName))
                    return await _openAIResponsesService.GetChatTopicDesc(chat, apiKey, endpoint, deploymentName);

                return await _azureOpenAIService.GetChatTopicDesc(chat, apiKey, endpoint, deploymentName);
            }
            catch (Exception ex)
            {
                // Log the error for debugging purposes
                Console.WriteLine($"Error in GetChatTopicDescAsync: {ex.Message}");
                throw;
            }
        }

        #endregion


        #region AI Admin Check 

        public bool IsAIAdmin(string userID)
        {
            //call isadmin in repository
            return _chatAppRepo.IsAIAdmin(userID);
        }
        #endregion


        #region helper
        public string GenerateRunNo(string compCode, string docType, string deptCode)
        {
            return _chatAppRepo.GenerateRunNo(compCode, docType, deptCode);
        }

        public string GetCsvRawContent(Stream excelStream)
        {
            SpreadsheetHelper helper = new SpreadsheetHelper();
            return helper.GetCsvRawContent(excelStream);
        }
        #endregion

        public async Task<string> GetExcelChatResponseAsync(JObject chatReq)
        {
            if (!CanUseAIPal()) return AIPalDeniedMessage;

            try
            {
                JObject config = _chatAppRepo.GetOpenAIKeys(chatReq["COMP_CODE"].ToString(), chatReq["DOC_TYPE"].ToString(), chatReq["DEPT_CODE"].ToString(), chatReq["RUN_NO"].ToString());
                string apiKey = config?["API_KEY"]?.ToString() ?? string.Empty;
                string endpoint = config?["END_PT"]?.ToString() ?? string.Empty;
                string deploymentName = config?["DEPL_NAME"]?.ToString() ?? string.Empty;

                if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(deploymentName))
                {
                    throw new InvalidOperationException("API key, endpoint, or deployment name is missing.");
                }

                if (IsClaudeDeployment(deploymentName))
                    return await _claudeAIService.GetExcelChatResponseAsync(chatReq, apiKey, endpoint, deploymentName);

                if (IsResponsesApiDeployment(deploymentName))
                    return await _openAIResponsesService.GetExcelChatResponseAsync(chatReq, apiKey, endpoint, deploymentName);

                return await _azureOpenAIService.GetExcelChatResponseAsync(chatReq, apiKey, endpoint, deploymentName);
            }
            catch (Exception ex)
            {
                // Log the error for debugging purposes
                Console.WriteLine($"Error in GetChatResponseAsync: {ex.Message}");
                throw;
            }
        }


        #region adminConfig
        public async Task<string[]> GetListOfIndexesAsync()
        {
            return await _aiAdminConfigService.GetListOfIndexesAsync();
        }

        public async Task<JArray> FetchDocumentsFromDatasource(string indexName, string dataSource)
        {
            return await _aiAdminConfigService.FetchDocumentsFromDatasource(indexName, dataSource);
        }

        public async Task UploadFileToIndexDatasource(string containerName, string indexName, string dataSource, string fileName, byte[] fileContent, string accessIdField, string userLog, string compCode, string contentType = "application/pdf")
        {
            await _aiAdminConfigService.UploadFileToIndexDatasource(containerName, indexName, dataSource, fileName, fileContent, accessIdField, userLog, compCode, contentType);
        }

        public async Task RunIndexer(string indexName)
        {
            await _aiAdminConfigService.RunIndexer(indexName);
        }

        public async Task DeleteDocFromIndex(string indexName, string parentID)
        {
            await _aiAdminConfigService.DeleteDocFromIndex(indexName, parentID);
        }

        public async Task<bool> DeleteDocFromContainer(string containerName, string indexName, string dataSource, string fileName)
        {
            return await _aiAdminConfigService.DeleteDocFromContainer(containerName, indexName, dataSource, fileName);
        }

        public async Task<bool> CreateNewIndexProcess(string indexName, string containerName)
        {
            return await _aiAdminConfigService.CreateNewIndexProcess(indexName, containerName);
        }

        public async Task<bool> DeleteDatasource(string indxName, string datasource, string containerName)
        {
            return await _aiAdminConfigService.DeleteDatasource(indxName, datasource, containerName, true);
        }

        //public async Task<bool> DeleteIndexProcess(string indexName, string containerName)
        //{
        //    JObject objKeys = _chatAppRepo.GetAzureSearchKeys();
        //    string DataSourceEndpoint = objKeys["END_PT"].ToString();
        //    string DataSourceApiKey = objKeys["API_KEY"].ToString();

        //    string[] datasourceListInIndex = await _aiAdminConfigService.GetDatasourcesFromIndexAsync(DataSourceEndpoint, DataSourceApiKey, indexName);

        //    return await _aiAdminConfigService.DeleteIndexProcess(indexName, datasourceListInIndex, containerName);
        //}

        public async Task<Dictionary<string, object>> DeleteIndexProcess(string indexName, string containerName)
        {
            JObject objKeys = _chatAppRepo.GetAzureSearchKeys();
            string DataSourceEndpoint = objKeys["END_PT"].ToString();
            string DataSourceApiKey = objKeys["API_KEY"].ToString();

            string[] datasourceListInIndex = await _aiAdminConfigService.GetDatasourcesFromIndexAsync(DataSourceEndpoint, DataSourceApiKey, indexName);

            return await _aiAdminConfigService.DeleteIndexProcess(indexName, datasourceListInIndex, containerName);
        }

        #endregion


        #region active_screen
        public JObject ExtractScreenData(string userid, string sessid, string scrnid)
        {
            return _chatAppRepo.ExtractScreenData(userid, sessid, scrnid);
        }
        #endregion


        #region Additional APIs for other modules
        public async Task<ChatResponse> GetAIResponseAsync(ChatRequest chatReq)
        {
            JObject objKeys = _chatAppRepo.GetOpenAIKeys(chatReq.COMP_CODE, chatReq.MDL_NAME);

            if (objKeys == null)
                throw new Exception($"No API config found for COMP_CODE: {chatReq.COMP_CODE}, MDL_NAME: {chatReq.MDL_NAME}");

            string apiKey = objKeys["API_KEY"]?.ToString();
            string endpoint = objKeys["END_PT"]?.ToString();
            string deploymentName = objKeys["DEPL_NAME"]?.ToString();

            if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(deploymentName))
                throw new Exception("Missing OpenAI configuration values (API key, endpoint, or deployment name)");

            if (chatReq.StrictlyDataSourceFlag == 1)
            {
                return await _azureOpenAIService.GetChatResponseWithDataSourceAsync(chatReq, apiKey, endpoint, deploymentName);
            }
            else
            {
                return await _azureOpenAIService.GetAIResponseAsync(chatReq, apiKey, endpoint, deploymentName);
            }
        }


        public async Task UploadFileToIndexDatasourceNoFileContent(string containerName, string indexName, string dataSource, string fileName, string filePath, string accessIdField, string userLog, string compCode, string contentType = "application/pdf")
        {
            await _aiAdminConfigService.UploadFileToIndexDatasourceNoFileContent(containerName, indexName, dataSource, fileName, filePath, accessIdField, userLog, compCode, contentType);
        }
        #endregion
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MecWise.Blazor.Entities.ChatApp;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Api.Repositories;
using MecWise.Blazor.Common;
using System.IO;
using Newtonsoft.Json.Linq;
using ePlatform.Security;
using System.Runtime.InteropServices;
using ePlatform.Mail;
using System.Web;
using System.Security.Cryptography.Xml;
using Azure.Core;
using System.Net;
using System.Reflection.Emit;
using System.Windows.Documents;
using System.Diagnostics;

namespace MecWise.Blazor.Api.Services
{
    public class FileSearchService
    {

        ChatAppRepository _chatAppRepository;
        DBHelper _db;
        SessionState _session;

        // Responses API client. Replaced the Assistants-based FileSearchClient on 1-Sep-2026 when
        // Azure retired that API (HTTP 410 assistants_api_deprecated on every call).
        ResponsesFileClient _fileSearchClient;
        List<string> filePaths = new List<string>();

        public FileSearchService()
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _chatAppRepository = new ChatAppRepository(_db);
        }

        public FileSearchService(SessionState session)
        {
            _session = session;
            _db = new DBHelper(session.UserID, session.CompCode, session.LangId, ApiSetting.ConnectionString, session.IsAdmin);
            _chatAppRepository = new ChatAppRepository(_db);
        }

        public async Task<string> Ask(string deploymentName, string question)
        {
            string result =  await _fileSearchClient.Ask(deploymentName, question);

            return result;
        }

        /// <summary>Why the most recent <see cref="Upload"/> returned false.</summary>
        public string LastUploadError { get; private set; }

        public async Task<bool> Upload(JArray files)
        {
            LastUploadError = null;
            foreach (JObject file in files)
            {
                string fileName = file["fileName"].ToString();
                bool uploaded = await _fileSearchClient.Upload(file["base64Data"].ToString(), fileName);

                // Every file has to make it, not just the last one.
                if (!uploaded)
                {
                    LastUploadError = $"'{fileName}' could not be read" +
                        (string.IsNullOrWhiteSpace(_fileSearchClient.LastError) ? "." : $" - {_fileSearchClient.LastError}.");
                    await _fileSearchClient.CleanUp();
                    return false;
                }
            }
            return true;
        }

        public async Task<bool> Clean()
        {
            bool result = await _fileSearchClient.CleanUp();

            return result;
        }

        public async Task<string> AskFlow(JObject postData)
        {
            // Questions on uploaded files are an AIPal feature: same grant as the chat.
            AgentService agents = _session == null ? new AgentService() : new AgentService(_session);
            if (!agents.CanUseAIPal(_session?.CompCode)) return ChatAppService.AIPalDeniedMessage;

            JObject objKeys = null;
            JArray files = JArray.FromObject(postData["files"]);

            string question = postData["question"].ToString();
            string chatBotVer = postData["chatBotVer"].ToString();

            string[] str = chatBotVer.Split(' ');
            if (str.Length > 0)
            {
                string compCode = postData["compCode"].ToString();
                string docType = str[0];
                string deptCode = str[1];
                string runNo = str[2];
                objKeys = _chatAppRepository.GetOpenAIKeys(compCode, docType, deptCode, runNo);
                Debug.WriteLine($"objkeys -> {objKeys}");
            }
            if (!objKeys.IsNull())
            {
                string endPoint = objKeys["END_PT"].ToString();
                string apiKey = objKeys["API_KEY"].ToString();
                string deplName = objKeys["DEPL_NAME"].ToString();

                _fileSearchClient = new ResponsesFileClient(endPoint, apiKey);

                bool uploadStatus = await Upload(files);
                if (uploadStatus)
                {
                    string response = await Ask(deplName, question);
                    bool cleanStatus = await Clean();
                    return response;
                }
                else
                {
                    // A file the model cannot read is the user's problem to fix, not a server
                    // fault: say which file and why, so the answer is actionable.
                    return string.IsNullOrWhiteSpace(LastUploadError)
                        ? "Files were not uploaded successfully. Please try again."
                        : LastUploadError + " Please try another file, or save it as a PDF and upload that.";
                }
            }

            return "Credentials/API keys were not found.";
        }
    }
}

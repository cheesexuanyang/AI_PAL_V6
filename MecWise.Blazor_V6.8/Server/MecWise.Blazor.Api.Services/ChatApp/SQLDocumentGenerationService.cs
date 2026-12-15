using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MecWise.Blazor.Entities;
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
using MecWise.Blazor.AzureAssistant;
using Azure.Core;
using System.Net;
using System.Reflection.Emit;
using System.Windows.Documents;
using System.Diagnostics;
using MecWise.Blazor.DevExpress;

namespace MecWise.Blazor.Api.Services
{
    public class SQLDocumentGenerationService
    {

        ChatAppRepository _chatAppRepository;
        DBHelper _db;
        SQLDocumentGenerationClient _sqlDocGenClient;
        List<string> filePaths = new List<string>();

        public SQLDocumentGenerationService()
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _chatAppRepository = new ChatAppRepository(_db);
        }

        public SQLDocumentGenerationService(SessionState session)
        {
            _db = new DBHelper(session.UserID, session.CompCode, session.LangId, ApiSetting.ConnectionString, session.IsAdmin);
            _chatAppRepository = new ChatAppRepository(_db);
        }

        public string GenerateDocumentation(JObject postData)
        {
            JObject objKeys = null;
            string query = postData["query"].ToString();
            string result = string.Empty;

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

                _sqlDocGenClient = new SQLDocumentGenerationClient(endPoint, apiKey, deplName);
                result = _sqlDocGenClient.GenerateDocumentation(query);
                return result;
            }

            return "Credentials/API keys were not found.";

        }

        public byte[] GenerateFile(JObject postData) {
            
            int format = postData["format"].ToInt();
            string htmlStr = postData["data"].ToStr();

            RichEditDocumentHelper helper = new RichEditDocumentHelper();
            SpreadsheetHelper spreadsheetHelper = new SpreadsheetHelper();
            if (format == 1)
            {
                return helper.ConvertToDOCX(htmlStr);
            }
            else if (format == 2)
            {
                return helper.ConvertToPDF(htmlStr);
            }
            else if (format == 3)
            {
                return spreadsheetHelper.ConvertHtmlTableToExcel(htmlStr);  
            }
            else
            {
                throw new Exception("Unsupported format requested.");
            }
        }
    }
}

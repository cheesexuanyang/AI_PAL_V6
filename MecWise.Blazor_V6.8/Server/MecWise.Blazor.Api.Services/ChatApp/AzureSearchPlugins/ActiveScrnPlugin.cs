using System;
using System.ComponentModel;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MecWise.Blazor.Api.Repositories;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using MecWise.Blazor.Api.DataAccess;
using Newtonsoft.Json.Linq;
using MecWise.Blazor.Common;
using System.Collections.Generic;
using System.Linq;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    public class ActiveScrnPlugin
    {
        DBHelper _db;
        ChatAppRepository _chatAppRepository;

        public ActiveScrnPlugin()
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _chatAppRepository = new ChatAppRepository(_db);
        }
        public ActiveScrnPlugin(SessionState session)
        {
            _db = new DBHelper(session.UserID, session.CompCode, session.LangId, ApiSetting.ConnectionString, session.IsAdmin);
            _chatAppRepository = new ChatAppRepository(_db);
        }


        public async Task<JObject> RetrieveActiveScrnData(string userid, string sessid, string scrnid)
        {
            // EXTRACT BASE_VIEW, USING SCRN_ID
            JObject epf_scrn_obj = new JObject();
            string base_view = string.Empty;
            try
            {
                //select * from sv_epf_scrn where scrn_id='WF_MF_APPL_GEN_DETL_BLZ'
                string sql = _db.SqlExpr($"SELECT * FROM %<:DBOWNER>SV_EPF_SCRN WHERE SCRN_ID = %s");
                epf_scrn_obj = _db.GetARow(sql, scrnid);

                base_view = epf_scrn_obj["BASE_VIEW"].ToString();
            }
            catch (Exception ex)
            {
                base_view = string.Empty;
            }

            // EXTRACT KEY VALUES, USING USER_ID, SESS_ID, SCRN_ID
            JArray data = new JArray();
            try
            {
                //SELECT EVT_MSG FROM SV_SC_SESSION_LOG WHERE USER_ID = %s AND SESSION_ID = %s AND EVT_OP = %s ORDER BY TIME_LOG DESC
                JArray keyValues = new JArray();
                string sql = _db.SqlExpr($"SELECT EVT_MSG FROM %<:DBOWNER>SV_SC_SESSION_LOG WHERE USER_ID = %s AND SESSION_ID = %s AND EVT_OP = %s ORDER BY TIME_LOG DESC");
                keyValues = _db.GetRows(sql, userid, sessid, scrnid);
                List<string> jsonList = keyValues.Select(token => token.ToString()).ToList();
                string keyValue;

                string jsonString = jsonList[0]; // latest key values
                                                 // Parse the JSON string
                JObject jsonObject = JObject.Parse(jsonString);
                // Extract the value of the "EVT_MSG" property
                string evtMsg = jsonObject["EVT_MSG"].ToString();
                // Find the index of "Key: [" and extract the value inside the brackets
                int startIndex = evtMsg.IndexOf("Key: [") + "Key: [".Length;
                // Find the index of the closing bracket "]"
                int endIndex = evtMsg.LastIndexOf(']');
                // Extract the substring between "Key: [" and "]"
                keyValue = evtMsg.Substring(startIndex, endIndex - startIndex);


                // RETRIEVE DATA, USING BASE_VIEW & KEY VALUES
                //SELECT " + keyFields + " FROM " + baseView + " WHERE " + keyValues

                sql = _db.SqlExpr($"SELECT * FROM %<:DBOWNER>{base_view} WHERE {keyValue}");
                data = _db.GetRows(sql);
            }
            catch (Exception ex)
            {
                data = new JArray();
            }


            // return epf_scrn_obj, & data
            JObject result = new JObject
            {
                ["epf_screen_obj"] = epf_scrn_obj, // Add JObject with key
                ["data"] = data // Add JArray with key
            };

            return result;
        }
        


        [KernelFunction]
        [Description("Provide data from user's active screen.")]
        public async Task<String> GetActiveScreenData(
    Kernel kernel,
    [Description("User ID")] string userid,
    [Description("Session ID")] string sessid,
    [Description("Active Screen ID")] string scrnid)
        {
            Console.WriteLine("ActiveScreenPlugin -> GetActiveScreenData() invoked.");
            JObject data = await RetrieveActiveScrnData(userid, sessid, scrnid);
            return data.ToString();
        }


    }
}


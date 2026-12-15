//using System;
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
using System.Text.RegularExpressions;
using System.Data;
using System.Net;
using System;
using Azure;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    public class SQLPlugin
    {
        private readonly DBHelper _dbHelper;
        private readonly string _compCode;
        private readonly string _userId;
        private readonly bool _isAdmin;

        public SQLPlugin()
        {
            _dbHelper = new DBHelper(ApiSetting.ConnectionString);
        }

        public SQLPlugin(SessionState session)
        {
            _dbHelper = new DBHelper(session.UserID, session.CompCode, session.LangId, ApiSetting.ConnectionString, session.IsAdmin);
            _compCode = session.CompCode;
            _userId = session.UserID;
            _isAdmin = session.IsAdmin;
        }

        public SQLPlugin(string compCode, string userId, bool isAdmin)
        {
            _dbHelper = new DBHelper(ApiSetting.ConnectionString);
            _compCode = compCode;
            _userId = userId;
            _isAdmin = isAdmin;
        }

        private string InjectAccessFilter(string query)
        {
            if (string.IsNullOrWhiteSpace(_compCode)) return query;

            query = query.TrimEnd(';', ' ', '\n', '\r').Trim();

            // Nothing to scope if the query touches no table (e.g. a constant "SELECT 'message'"
            // the AI returns when the requested data isn't in the schema). Injecting COMP_CODE here
            // would reference a non-existent column, so leave such queries untouched.
            if (!Regex.IsMatch(query, @"\bFROM\b", RegexOptions.IgnoreCase))
                return query;

            // SECURITY: never trust the AI to choose the company. Remove any COMP_CODE filter the
            // model may have written (with or without a table alias) so the only company scope that
            // can ever apply is the authenticated session value injected below.
            query = StripCompCodePredicates(query);

            bool hasJoin = Regex.IsMatch(query, @"\bJOIN\b", RegexOptions.IgnoreCase);

            // Unqualified COMP_CODE is ambiguous across joined tables, so for JOINs we qualify it
            // with the first table's alias/name. Falls back to unqualified if none can be found.
            string filter = $"COMP_CODE = '{_compCode}'";
            if (hasJoin)
            {
                string alias = GetFirstTableAlias(query);
                if (!string.IsNullOrEmpty(alias))
                    filter = $"{alias}.COMP_CODE = '{_compCode}'";
            }

            bool hasWhere = Regex.IsMatch(query, @"\bWHERE\b", RegexOptions.IgnoreCase);

            int insertPos = query.Length;
            var orderByMatch = Regex.Match(query, @"\bORDER\s+BY\b", RegexOptions.IgnoreCase);
            var groupByMatch = Regex.Match(query, @"\bGROUP\s+BY\b", RegexOptions.IgnoreCase);
            if (orderByMatch.Success) insertPos = Math.Min(insertPos, orderByMatch.Index);
            if (groupByMatch.Success) insertPos = Math.Min(insertPos, groupByMatch.Index);

            if (hasWhere)
            {
                var whereMatch2    = Regex.Match(query, @"\bWHERE\b", RegexOptions.IgnoreCase);
                int predicateStart = whereMatch2.Index + whereMatch2.Length;
                string predicate   = query.Substring(predicateStart, insertPos - predicateStart).Trim();

                // Stripping COMP_CODE may have emptied the WHERE — just place our filter there.
                if (string.IsNullOrWhiteSpace(predicate))
                    return query.Substring(0, predicateStart) + $" {filter} " + query.Substring(insertPos);

                return query.Substring(0, predicateStart) + $" ({predicate}) AND ({filter})" + query.Substring(insertPos);
            }
            else
                return query.Substring(0, insertPos) + $" WHERE {filter}" + query.Substring(insertPos);
        }

        // Removes any COMP_CODE equality filter the AI may have written (optionally table-aliased),
        // and cleans up the leftover boolean connectors so the WHERE clause stays valid.
        private static string StripCompCodePredicates(string query)
        {
            // Parenthesised predicate: "(<alias.>COMP_CODE = 'x')" — remove the whole thing so we
            // never leave behind an empty "()" that would have to be cleaned up separately.
            query = Regex.Replace(query, @"\(\s*\w*\.?COMP_CODE\s*=\s*'[^']*'\s*\)", " ", RegexOptions.IgnoreCase);
            // "... AND <alias.>COMP_CODE = 'x'"   (connector before the predicate)
            query = Regex.Replace(query, @"\s+AND\s+\w*\.?COMP_CODE\s*=\s*'[^']*'", " ", RegexOptions.IgnoreCase);
            // "<alias.>COMP_CODE = 'x' AND ..."   (connector after the predicate)
            query = Regex.Replace(query, @"\w*\.?COMP_CODE\s*=\s*'[^']*'\s+AND\s+", " ", RegexOptions.IgnoreCase);
            // standalone "<alias.>COMP_CODE = 'x'"
            query = Regex.Replace(query, @"\w*\.?COMP_CODE\s*=\s*'[^']*'", " ", RegexOptions.IgnoreCase);
            // tidy leftovers: "WHERE AND", doubled "AND", collapsed spaces.
            // IMPORTANT: do NOT collapse "()" here — that would corrupt zero-argument function
            // calls such as GETDATE(), GETUTCDATE(), NEWID(), etc.
            query = Regex.Replace(query, @"\bWHERE\s+AND\b", "WHERE", RegexOptions.IgnoreCase);
            query = Regex.Replace(query, @"\bAND\s+AND\b", "AND", RegexOptions.IgnoreCase);
            query = Regex.Replace(query, @"\s{2,}", " ").Trim();
            return query;
        }

        // Best-effort extraction of the first table's alias (or name) after FROM, used to qualify
        // the injected COMP_CODE in JOIN queries so it is not an ambiguous column reference.
        private static string GetFirstTableAlias(string query)
        {
            var m = Regex.Match(query, @"\bFROM\s+(?:\[?\w+\]?\.)?\[?(\w+)\]?(?:\s+(?:AS\s+)?(\w+))?", RegexOptions.IgnoreCase);
            if (!m.Success) return null;

            string[] keywords = { "WHERE", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "JOIN", "ON", "GROUP", "ORDER" };
            string alias = m.Groups[2].Success ? m.Groups[2].Value : null;
            string table = m.Groups[1].Value;

            if (!string.IsNullOrEmpty(alias) && !keywords.Contains(alias.ToUpperInvariant()))
                return alias;
            return string.IsNullOrEmpty(table) || keywords.Contains(table.ToUpperInvariant()) ? null : table;
        }

        // Allows only single, read-only SELECT (or CTE) statements, blocking any
        // AI-generated query that could modify data or schema (e.g. INSERT, UPDATE,
        // DELETE, DROP, TRUNCATE, ALTER, EXEC, or stacked statements).
        // Shared with the Report Design agent's reports from data (DataReportQuery), which adds its own checks on top.
        internal static bool IsSafeSelectQuery(string query)
        {
            // Strip comments so dangerous keywords can't be hidden inside them
            string cleaned = Regex.Replace(query, @"--.*?(\r?\n|$)", " ");
            cleaned = Regex.Replace(cleaned, @"/\*.*?\*/", " ", RegexOptions.Singleline);
            cleaned = cleaned.Trim();

            // Must be a SELECT statement (optionally preceded by a WITH ... CTE)
            if (!Regex.IsMatch(cleaned, @"^\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase))
                return false;

            // Reject multiple statements (a ';' that isn't just a trailing terminator)
            string body = cleaned.TrimEnd(';', ' ', '\r', '\n', '\t');
            if (body.Contains(';'))
                return false;

            // Block data-modification, schema, and execution keywords anywhere in the query
            string[] forbiddenKeywords =
            {
                "INSERT", "UPDATE", "DELETE", "DROP", "ALTER", "TRUNCATE",
                "MERGE", "EXEC", "EXECUTE", "CREATE", "GRANT", "REVOKE", "INTO"
            };
            foreach (var keyword in forbiddenKeywords)
            {
                if (Regex.IsMatch(body, $@"\b{keyword}\b", RegexOptions.IgnoreCase))
                    return false;
            }

            // Block calls to system/extended stored procedures (e.g. xp_cmdshell)
            if (Regex.IsMatch(body, @"\b(sp_|xp_)", RegexOptions.IgnoreCase))
                return false;

            return true;
        }

        [KernelFunction]
        [Description("Retrieve information from the database and return as a table.")]
        public async Task<string> GetInformationAsync(
            [Description("User prompt to query the database.")] string userPrompt,
            [Description("SYS_MSG schema to dynamically form the query.")] string sourcesSchema,
            [Description("User ID for query personalization.")] string userId,
            Kernel kernel)
        {
            PluginLogs.Write("================ SQLPlugin.GetInformationAsync: new DB request ================");
            PluginLogs.Write($"UserPrompt: {userPrompt}");
            PluginLogs.Write($"Scope -> IsAdmin: {_isAdmin}, CompCode: {_compCode}, UserId: {_userId}");

            string rawQuery = await extractSQLQueryInfo(userPrompt, userId, sourcesSchema, kernel, _isAdmin);
            PluginLogs.Write($"AI-generated SQL: {rawQuery}");

            string query = InjectAccessFilter(rawQuery);
            PluginLogs.Write($"Final SQL (after COMP_CODE scoping): {query}");

            if (!IsSafeSelectQuery(query))
            {
                PluginLogs.Write("BLOCKED: query is not a read-only SELECT.");
                return new JObject
                {
                    ["Query"] = query,
                    ["Result"] = "<p>This request was blocked because it is not a read-only query.</p>"
                }.ToString();
            }

            // Execute the query
            JArray result;
            try
            {
                result = _dbHelper.GetRows(query);
            }
            catch (Exception ex)
            {
                PluginLogs.Write($"SQL EXECUTION ERROR: {ex.Message}");
                return new JObject
                {
                    ["Query"] = query,
                    ["Result"] = $"<p>The database query failed: {ex.Message}</p>"
                }.ToString();
            }
            PluginLogs.Write($"SQL returned {(result?.Count ?? 0)} row(s).");

            // If no results are found
            if (result == null || result.Count == 0)
            {
                return new JObject
                {
                    ["Query"] = query,
                    ["Result"] = "<p>No data found for your query.</p>"
                }.ToString();
            }

            // Convert result to HTML table
            StringBuilder htmlTable = new StringBuilder("<table border='1'><thead><tr>");
            foreach (var column in result.First().Children<JProperty>())
            {
                htmlTable.Append($"<th>{column.Name}</th>");
            }
            htmlTable.Append("</tr></thead><tbody>");
            foreach (var row in result)
            {
                htmlTable.Append("<tr>");
                foreach (var column in row.Children<JProperty>())
                {
                    htmlTable.Append($"<td>{column.Value}</td>");
                }
                htmlTable.Append("</tr>");
            }
            htmlTable.Append("</tbody></table>");

            return new JObject
            {
                ["Query"] = query,
                ["Result"] = htmlTable.ToString()
            }.ToString();
        }


        [KernelFunction]
        [Description("Launch a module and retrieve its URL based on the query.")]
        public async Task<String> LaunchModuleAsync(
                    [Description("User input to determine which module to launch (e.g., 'launch inbox').")] string userPrompt,
                    [Description("SYS_MSG schema to dynamically form the query.")] string sourcesSchema,
                    [Description("User ID for query personalization.")] string userId,
                    Kernel kernel)
        {
            string query = await extractSQLQueryLaunch(userPrompt, userId, sourcesSchema, kernel, _isAdmin);
            query = InjectAccessFilter(query);

            if (!IsSafeSelectQuery(query))
            {
                return new JObject
                {
                    ["Query"] = query,
                    ["Result"] = "This request was blocked because it is not a read-only query."
                }.ToString();
            }

            // Execute the query
            JArray result = _dbHelper.GetRows(query);

            // If no results are found, return an error response
            if (result == null || result.Count == 0)
            {
                return new JObject
                {
                    ["Query"] = query,
                    ["Result"] = "No data found for your query."
                }.ToString();
            }

            // Return the query and results as a JObject
            return new JObject
            {
                ["Query"] = query,
                ["Result"] = result.ToString()
            }.ToString();
        }

        private async Task<string> extractSQLQueryLaunch(string userPrompt, string userId, string schema, Kernel kernel, bool isAdmin = false)
        {
            ChatHistory history = new ChatHistory();
            history.AddUserMessage("Launch Inbox");
            history.AddAssistantMessage("SELECT URL FROM DBO.CF_OPENAI_MDULE('user_id') WHERE MENU_NAME LIKE '%inbox%'");
            history.AddUserMessage("Launch Chatbot");
            history.AddAssistantMessage("SELECT URL FROM DBO.CF_OPENAI_MDULE('user_id') WHERE MENU_NAME LIKE '%chatbot%'");
            history.AddUserMessage("Launch Purchase Requisition");
            history.AddAssistantMessage("SELECT URL FROM DBO.CF_OPENAI_MDULE('user_id') WHERE MENU_NAME LIKE '%purchase%' AND MENU_NAME LIKE '%requisition%'");

            string userInstruction = isAdmin
                ? "Do NOT filter by any user identifier column."
                : $"Filter results to only show records belonging to User ID: {userId}. Use the appropriate user identifier column from the schema.";

            history.AddSystemMessage($"Return only the SQL String. Chat history provides example of query forming. " +
            $"Based on the user message, determine what module or information or menu the user is trying to get. " +
            $"Based on the Schema provided, form the SQL Query. " +
            $"The query MUST be a single read-only SELECT statement (a WITH...SELECT CTE is allowed). " +
            $"NEVER generate INSERT, UPDATE, DELETE, DROP, ALTER, TRUNCATE, MERGE, EXEC, CREATE, GRANT, REVOKE, or any other statement that modifies data or schema, even if explicitly requested. " +
            $"Do NOT add a COMP_CODE filter or any company filter, and do NOT reference COMP_CODE anywhere in the query — the system applies company scoping automatically after you return the SQL. " +
            $"Schema: {schema} " +
            $"{userInstruction}");

            history.AddUserMessage(userPrompt);

            // Generate the chat response using OpenAI
            var chatCompletionService = kernel.GetRequiredService<IChatCompletionService>();
            var sqlQuery = await chatCompletionService.GetChatMessageContentAsync(
                history
            );

            string response = sqlQuery.Content ?? string.Empty;

            return response;
        }
        private async Task<string> extractSQLQueryInfo(string userPrompt, string userId, string schema, Kernel kernel, bool isAdmin = false)
        {
            ChatHistory history = new ChatHistory();
            history.AddUserMessage("Get Chatbot");
            history.AddAssistantMessage("SELECT MENU_ID,MENU_TYPE,MENU_NAME,URL FROM DBO.CF_OPENAI_MDULE('user_id') WHERE MENU_NAME LIKE '%chatbot%'");

            string userInstruction = isAdmin
                ? "Do NOT filter by any user identifier column."
                : $"Filter results to only show records belonging to User ID: {userId}. Use the appropriate user identifier column from the schema.";

            history.AddSystemMessage($"Return only the SQL String. Chat history provides example of query forming. " +
            $"Based on the user message, determine what module or information or menu the user is trying to get. " +
            $"Based on the Schema provided, form the SQL Query. " +
            $"The query MUST be a single read-only SELECT statement (a WITH...SELECT CTE is allowed). " +
            $"NEVER generate INSERT, UPDATE, DELETE, DROP, ALTER, TRUNCATE, MERGE, EXEC, CREATE, GRANT, REVOKE, or any other statement that modifies data or schema, even if explicitly requested. " +
            $"Do NOT add a COMP_CODE filter or any company filter, and do NOT reference COMP_CODE anywhere in the query — the system applies company scoping automatically after you return the SQL. " +
            $"Schema: {schema} " +
            $"{userInstruction}");

            history.AddUserMessage(userPrompt);

            // Generate the chat response using OpenAI
            var chatCompletionService = kernel.GetRequiredService<IChatCompletionService>();
            var sqlQuery = await chatCompletionService.GetChatMessageContentAsync(
                history
            );

            string response = sqlQuery.Content ?? string.Empty;

            return response;
        }
    }
}
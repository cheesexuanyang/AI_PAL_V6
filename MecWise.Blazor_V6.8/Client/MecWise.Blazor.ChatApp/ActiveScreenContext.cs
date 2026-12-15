using System;
using System.Linq;
using MecWise.Blazor.Common;

namespace MecWise.Blazor.ChatApp
{
    // Identifies the record open on the screen BEHIND the chat overlay, so the AI can be told what
    // "this" refers to. Shared by both chats: ChatAgent.razor (agent path) and Chat.razor (chatbot).
    //
    // EpfScreen stamps its full URL onto Session.ActiveScrnUrl as it loads, and that URL already
    // carries everything the server needs:
    //     EpfScreen/SDA_RECREQPOSDETLPERM_R3?MODE=2&KEYS=COMP_CODE,DOC_TYPE,...&PARAM=SDA,REC,...
    //
    // KEYS/PARAM are handed on as-is — still positionally paired, %comma% escaping intact. The
    // server validates the field names against the screen's own key list before using them, so
    // nothing here needs to trust or interpret them.
    //
    // Call this per MESSAGE, not once when the chat opens: the user can navigate to a different
    // record without closing the chat, and a snapshot taken at open time would silently go stale.
    public static class ActiveScreenContext
    {
        public static bool TryGet(SessionState session, out string scrnId, out string keys, out string param)
        {
            scrnId = string.Empty;
            keys = string.Empty;
            param = string.Empty;

            string url = session?.ActiveScrnUrl;
            if (string.IsNullOrEmpty(url))
            {
                return false;
            }

            try
            {
                Uri uri = new Uri(url);

                // ".../EpfScreen/SDA_RECREQPOSDETLPERM_R3" -> the screen id is the last segment.
                // A bare "/EpfScreen" means no screen is loaded, so there is no record to report.
                scrnId = Uri.UnescapeDataString(uri.Segments.Last()).Trim('/');
                if (string.IsNullOrEmpty(scrnId)
                    || string.Equals(scrnId, "EpfScreen", StringComparison.OrdinalIgnoreCase))
                {
                    scrnId = string.Empty;
                    return false;
                }

                keys = GetQueryValue(uri.Query, "KEYS");
                param = GetQueryValue(uri.Query, "PARAM");
            }
            catch
            {
                // A malformed or relative ActiveScrnUrl just means no screen context this turn.
                scrnId = string.Empty;
                keys = string.Empty;
                param = string.Empty;
                return false;
            }

            return true;
        }

        private static string GetQueryValue(string query, string name)
        {
            if (string.IsNullOrEmpty(query))
            {
                return string.Empty;
            }

            foreach (string pair in query.TrimStart('?').Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }
                if (!string.Equals(pair.Substring(0, eq), name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                return Uri.UnescapeDataString(pair.Substring(eq + 1));
            }

            return string.Empty;
        }
    }
}

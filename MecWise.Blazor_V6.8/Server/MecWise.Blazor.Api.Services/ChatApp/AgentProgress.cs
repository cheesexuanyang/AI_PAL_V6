using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services
{
    // Live progress of one agent turn, for the streaming route (Agent/StreamAgentResponse).
    // AzureOpenAIService reports what the agent is busy with and the reply's text as the model
    // writes it; the controller turns each report into one line of the response. The chat window
    // picks the words it shows for each kind ("Crunching the numbers…"), so only the kind is sent.
    //
    // A report never fails the turn: if the browser has gone (the user pressed stop or closed the
    // window), the turn finishes exactly as a normal one does and its reply is simply not seen.
    public sealed class AgentProgress
    {
        public const string Thinking = "thinking";
        public const string Writing = "writing";

        private readonly Func<JObject, Task> _send;

        public AgentProgress(Func<JObject, Task> send)
        {
            _send = send;
        }

        public Task StatusAsync(string kind)
        {
            return SendAsync(new JObject { ["type"] = "status", ["kind"] = kind });
        }

        public Task TextAsync(string text)
        {
            return string.IsNullOrEmpty(text)
                ? Task.CompletedTask
                : SendAsync(new JObject { ["type"] = "delta", ["text"] = text });
        }

        private async Task SendAsync(JObject report)
        {
            try
            {
                await _send(report);
            }
            catch
            {
                // The browser is gone; the turn carries on regardless.
            }
        }

        // Which status a tool call shows, by the plugin's class name (the name AddFromObject
        // registers it under). The window shows "working" for any kind it doesn't know.
        public static string ToolKind(string pluginName, string functionName)
        {
            switch (pluginName)
            {
                case "SQLPlugin":
                    return "data";
                case "DataSourcePlugin":
                    return "docs";
                case "ViewBuilderPlugin":
                    // Reads the catalogue cards and previews a draft view: data work.
                    return "data";
                case "InspectPlugin":
                    return "photo";
                case "ReportDesignPlugin":
                    return "report";
                case "CalendarPlugin":
                    return "calendar";
                case "ActiveScreenReaderPlugin":
                    return "screen";
                case "FormActionPlugin":
                    return "form";
                case "ScreenActionPlugin":
                    // The open-record tool also books the panel's meetings.
                    string fn = functionName ?? string.Empty;
                    return fn.IndexOf("Meeting", StringComparison.OrdinalIgnoreCase) >= 0
                        || fn.IndexOf("Schedule", StringComparison.OrdinalIgnoreCase) >= 0
                        ? "calendar"
                        : "form";
                default:
                    return "working";
            }
        }
    }

    // Tells the chat window which tool the model has reached for, and that it is back to writing
    // once the tool returns. Registered on the kernel only for a streamed turn.
    // SKEXP0001: Semantic Kernel 1.18 still marks its function-call filters experimental.
#pragma warning disable SKEXP0001
    internal sealed class ToolProgressFilter : IAutoFunctionInvocationFilter
    {
        private readonly AgentProgress _progress;

        public ToolProgressFilter(AgentProgress progress)
        {
            _progress = progress;
        }

        public async Task OnAutoFunctionInvocationAsync(AutoFunctionInvocationContext context, Func<AutoFunctionInvocationContext, Task> next)
        {
            await _progress.StatusAsync(AgentProgress.ToolKind(context.Function.PluginName, context.Function.Name));
            await next(context);
            await _progress.StatusAsync(AgentProgress.Writing);
        }
    }
#pragma warning restore SKEXP0001

    // Holds back the parts of a streamed reply that the finished reply rewrites or removes, so the
    // browser never shows them even for a moment: HTML comments (the options marker the model
    // writes), [cite:...] markers (turned into links once the whole reply is in) and, when Show
    // Query is off, SQL - the same <pre>, <code> and ``` blocks RemoveSqlBlocks strips from the
    // stored reply. Text that could be the start of one is held until the next piece settles it.
    internal sealed class StreamedReplyFilter
    {
        private readonly string[] _openers;
        private readonly string[] _closers;
        private readonly StringBuilder _held = new StringBuilder();
        private string _closer;   // inside a hidden part: the text that ends it

        public StreamedReplyFilter(bool hideSql)
        {
            _openers = hideSql
                ? new[] { "<!--", "[cite:", "<pre", "<code", "```" }
                : new[] { "<!--", "[cite:" };
            _closers = hideSql
                ? new[] { "-->", "]", "</pre>", "</code>", "```" }
                : new[] { "-->", "]" };
        }

        // Takes the next piece of the reply; returns the part that can be shown now.
        public string Push(string piece)
        {
            _held.Append(piece);
            string text = _held.ToString();
            var shown = new StringBuilder();
            int pos = 0;

            while (pos < text.Length)
            {
                if (_closer != null)
                {
                    int end = text.IndexOf(_closer, pos, StringComparison.OrdinalIgnoreCase);
                    if (end < 0)
                    {
                        // Still inside: keep only enough to spot a closer split across pieces.
                        pos = text.Length - Math.Min(_closer.Length - 1, text.Length - pos);
                        break;
                    }
                    pos = end + _closer.Length;
                    _closer = null;
                    continue;
                }

                int first = -1;
                int which = -1;
                for (int i = 0; i < _openers.Length; i++)
                {
                    int at = text.IndexOf(_openers[i], pos, StringComparison.OrdinalIgnoreCase);
                    if (at >= 0 && (first < 0 || at < first))
                    {
                        first = at;
                        which = i;
                    }
                }

                if (first >= 0)
                {
                    shown.Append(text, pos, first - pos);
                    _closer = _closers[which];
                    pos = first + _openers[which].Length;
                    continue;
                }

                // Nothing hidden ahead: show it all, less a tail that might begin an opener.
                int hold = PartialOpenerLength(text, pos);
                shown.Append(text, pos, text.Length - pos - hold);
                pos = text.Length - hold;
                break;
            }

            _held.Remove(0, pos);
            return shown.ToString();
        }

        // The reply is complete: a tail held back as a possible opener was plain text after all.
        public string Flush()
        {
            string rest = _closer == null ? _held.ToString() : string.Empty;
            _held.Clear();
            _closer = null;
            return rest;
        }

        // Length of the longest tail of text (from pos on) that is the start of an opener.
        private int PartialOpenerLength(string text, int pos)
        {
            int best = 0;
            foreach (string opener in _openers)
            {
                for (int len = Math.Min(opener.Length - 1, text.Length - pos); len > best; len--)
                {
                    if (string.Compare(text, text.Length - len, opener, 0, len, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        best = len;
                        break;
                    }
                }
            }
            return best;
        }
    }
}

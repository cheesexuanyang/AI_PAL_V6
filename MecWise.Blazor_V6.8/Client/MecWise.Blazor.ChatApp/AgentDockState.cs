using MecWise.Blazor.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MecWise.Blazor.ChatApp
{
    public enum AgentActivityState
    {
        Working,    // the agent is answering
        Done,       // answered; nothing needed from the user
        NeedsYou,   // answered and asks something (choices), or has a form ready to open
        Stopped     // stopped from the tab, the card or the chat
    }

    /// <summary>
    /// What the agent chat is doing in the background (26-Nov-2026): one request at a time, so one of these.
    /// </summary>
    public class AgentActivity
    {
        public string AgentKey { get; set; } = string.Empty;     // "comp|doc|dept|run"
        public string AgentName { get; set; } = string.Empty;
        public string ChatRunNo { get; set; } = string.Empty;    // the conversation the request belongs to
        public DateTime Started { get; set; } = DateTime.Now;
        public AgentActivityState State { get; set; } = AgentActivityState.Working;
        public string Kind { get; set; } = "thinking";           // what it is busy with (ChatAgent.StatusPhrases keys)
        public string Phrase { get; set; } = string.Empty;       // the status line shown while it works
        public string Line { get; set; } = string.Empty;         // the answer's first words
        public string Question { get; set; } = string.Empty;     // what it asks (NeedsYou)
        public string NavigateTo { get; set; } = string.Empty;   // a form it wants to open, held until the user says so
        public int Seconds { get; set; }                         // how long it took
        public bool CardClosed { get; set; }                     // a "needs you" card closed with its X: the tab stays

        /// <summary>Opens that agent at that conversation (ChatAgent reads "|Chat:").</summary>
        public string Launch => $"AgentId:{AgentKey}|Chat:{ChatRunNo}";

        public bool Is(string agentKey, string chatRunNo) =>
            string.Equals(AgentKey, agentKey, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ChatRunNo, chatRunNo, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The agent working in the background (26-Nov-2026). "–" in the agent chat shrinks the overlay into a tab at the bottom
    /// of the screen and the page behind can be used; the agent keeps working; when it has answered, a card at the bottom
    /// right says so (and Windows does, when MecWise isn't in front).
    ///
    /// All of it lives in the chat app and chat.js, so the framework and the main app are untouched: chat.js draws the tab,
    /// the cards and the drop zone, hides the overlay while minimised (it stays "open" - AiChatUiService.IsOpen - so a screen
    /// waiting for the chat to close, such as the Adhoc Query lightbulb's report, keeps waiting) and calls back the
    /// JSInvokable methods below. Static because the agent chat may be swapped out (AI Pal's own chat opened over it) while
    /// its request is still on the way; one browser app = one of everything.
    /// </summary>
    public static class AgentDockState
    {
        public static AgentActivity? Current { get; private set; }

        /// <summary>The activity changed (state, status line), or the chat was minimised / brought back.</summary>
        public static event Action? Changed;

        /// <summary>The tab's or card's Stop, or × on another agent chat: the chat that owns the request stops it.</summary>
        public static event Action? StopRequested;

        /// <summary>Brought back from the tab: the agent chat shows the request's conversation.</summary>
        public static event Action? Restored;

        public static bool Busy => Current?.State == AgentActivityState.Working;

        /// <summary>The agent chat is hidden as its tab (the overlay itself is still open, in agent mode).</summary>
        public static bool Minimised { get; private set; }

        private static AiChatUiService? ui;
        private static NavigationManager? nav;
        private static IJSRuntime? js;
        private static IJSObjectReference? module;

        /// <summary>The agent chat hands over the app's services when it opens (before it listens to the overlay itself,
        /// so a minimised chat is known to be back before the chat reacts).</summary>
        public static void Bind(AiChatUiService chatUi, NavigationManager navigation, IJSRuntime jsRuntime)
        {
            nav = navigation;
            js = jsRuntime;
            if (!ReferenceEquals(ui, chatUi))
            {
                if (ui != null)
                {
                    ui.OnChange -= HandleUiChange;
                }
                ui = chatUi;
                ui.OnChange += HandleUiChange;
            }
        }

        // The overlay opened, closed or switched. Our own "–" and coming back don't go through it, so while minimised this is
        // the chat opened from elsewhere (an agent button, AI Pal's own chat) or closed: it is no longer hidden as a tab.
        private static void HandleUiChange()
        {
            if (Minimised)
            {
                Minimised = false;
                _ = CallAsync("dockUnhide", false, ui?.IsOpen ?? false);
                Changed?.Invoke();
            }
            _ = PushAsync();
        }

        public static void Set(AgentActivity? activity)
        {
            Current = activity;
            Changed?.Invoke();
            _ = PushAsync();
        }

        public static void Touch()
        {
            Changed?.Invoke();
            _ = PushAsync();
        }

        public static void RequestStop()
        {
            StopRequested?.Invoke();
        }

        // The agent chat is on screen: open, in agent mode, not minimised. The tab and cards stay out of the way meanwhile.
        public static bool ChatShown => ui != null && ui.IsOpen && ui.CurrentType == AiChatUiType.AiPalAgent && !Minimised;

        private static AgentActivity? stoppedShown;

        /// <summary>Tells chat.js what to show: the tab (working, or waiting for an answer), the "done" card, the Stopped note,
        /// or nothing.</summary>
        public static async Task PushAsync()
        {
            AgentActivity? a = Current;
            string show = "none";
            if (a != null && !ChatShown)
            {
                if (a.State == AgentActivityState.Working || (a.State == AgentActivityState.NeedsYou && a.CardClosed))
                {
                    show = "tab";
                }
                else if (a.State == AgentActivityState.Done || a.State == AgentActivityState.NeedsYou)
                {
                    show = "card";
                }
                else if (a.State == AgentActivityState.Stopped)
                {
                    show = "stopped";
                }
            }
            object payload = a == null
                ? new { show }
                : new
                {
                    show,
                    state = a.State.ToString(),
                    name = a.AgentName,
                    phrase = a.Phrase,
                    elapsedMs = (long)Math.Max(0, (DateTime.Now - a.Started).TotalMilliseconds),
                    line = a.Line,
                    question = a.Question,
                    form = !string.IsNullOrEmpty(a.NavigateTo),
                    seconds = a.Seconds
                };
            await CallAsync("dockRender", payload);

            // Stopped from the tab or a card: the note for a moment, then the overlay closes (nothing left to show).
            if (show == "stopped" && !ReferenceEquals(a, stoppedShown))
            {
                stoppedShown = a;
                await Task.Delay(3500);
                if (ReferenceEquals(Current, a))
                {
                    Set(null);
                }
                CloseMinimisedChat();
            }
        }

        // ---- "–" in the agent chat ----

        /// <summary>
        /// The overlay shrinks into its tab's spot while the dark cover fades, and the page behind can be used; the agent keeps
        /// working. The first time, the browser is asked whether MecWise may show Windows notifications.
        /// </summary>
        public static async Task MinimiseAsync()
        {
            if (ui == null || !ui.IsOpen || ui.CurrentType != AiChatUiType.AiPalAgent || Minimised || !Busy)
            {
                return;
            }
            Minimised = true;
            await CallAsync("dockMinimise");
            await CallAsync("dockAskPermission");
            // The tab shows straight away, and the chat redraws without its "–". (Until 26 Nov the tip's "seen" step did
            // this; with the tips gone the tab only came at the agent's next status - site test M-1b caught it.)
            Changed?.Invoke();
            await PushAsync();
        }

        // Nothing left to show for a minimised agent chat: close the overlay, as its X would.
        private static void CloseMinimisedChat()
        {
            if (ui != null && Minimised && ui.IsOpen && ui.CurrentType == AiChatUiType.AiPalAgent)
            {
                ui.Close();     // HandleUiChange then shows the overlay's parts again for next time
            }
        }

        // ---- called by chat.js (the tab's and cards' buttons, the Windows notification) ----

        /// <summary>Open / Open chat / Answer: "restore" = it was only minimised, chat.js grows it back out of the button;
        /// "open" = it opens at the request's conversation (AI Pal's own chat was opened over it, or it was closed).</summary>
        [JSInvokable]
        public static string AgentDockOpen()
        {
            AgentActivity? a = Current;
            if (ui == null || a == null)
            {
                return "none";
            }
            if (Minimised && ui.IsOpen && ui.CurrentType == AiChatUiType.AiPalAgent)
            {
                Minimised = false;
                Restored?.Invoke();
                Changed?.Invoke();
                _ = PushAsync();
                return "restore";
            }
            ui.Open(AiChatUiType.AiPalAgent, a.Launch);
            return "open";
        }

        /// <summary>The done card's (and the reminder tab's) button: the form the agent prepared, or the chat.</summary>
        [JSInvokable]
        public static string AgentDockAct()
        {
            AgentActivity? a = Current;
            if (a == null)
            {
                return "none";
            }
            if (!string.IsNullOrEmpty(a.NavigateTo) && nav != null)
            {
                string url = a.NavigateTo;
                Set(null);
                CloseMinimisedChat();
                nav.NavigateTo(url);
                return "form";
            }
            return AgentDockOpen();
        }

        [JSInvokable]
        public static void AgentDockStop()
        {
            RequestStop();
        }

        /// <summary>× on the done card: gone (the answer is in the chat). On a "needs you" card: the tab stays as a reminder.</summary>
        [JSInvokable]
        public static void AgentDockDismiss()
        {
            AgentActivity? a = Current;
            if (a == null)
            {
                return;
            }
            if (a.State == AgentActivityState.NeedsYou)
            {
                a.CardClosed = true;
                Touch();
                return;
            }
            Set(null);
            CloseMinimisedChat();
        }

        private static async Task<IJSObjectReference> ModuleAsync()
        {
            module ??= await js!.InvokeAsync<IJSObjectReference>("import", "./_content/MecWise.Blazor.ChatApp/js/chat.js");
            return module;
        }

        private static async Task CallAsync(string name, params object?[] args)
        {
            if (js == null)
            {
                return;
            }
            try
            {
                await (await ModuleAsync()).InvokeVoidAsync(name, args);
            }
            catch
            {
                // an older cached chat.js, or the page is going away: the chat itself keeps working
            }
        }
    }
}

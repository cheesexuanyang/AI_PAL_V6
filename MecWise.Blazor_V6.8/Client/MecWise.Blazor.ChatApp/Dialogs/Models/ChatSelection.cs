using MecWise.Blazor.Entities.ChatApp;

namespace MecWise.Blazor.ChatApp.Dialogs.Models
{
    public class ChatSelection
    {
        public List<SV_OPENAI_CHAT_HIST> ChatHistory{ get; set; }
        public SV_OPENAI_CHAT_HIST SelectedChatHistory { get; set; }
        public SV_OPENAI_CHAT_HIST ToDeleteChatHistory { get; set; }
        public SV_OPENAI_CHAT_HIST? CurrentChat { get; set; } 
    }
}

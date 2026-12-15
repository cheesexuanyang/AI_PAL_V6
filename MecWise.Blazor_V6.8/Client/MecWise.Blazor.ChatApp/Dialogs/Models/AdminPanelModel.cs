using MecWise.Blazor.Entities.ChatApp;

namespace MecWise.Blazor.ChatApp.Dialogs.Models
{
    public class AdminPanelModel
    {
        public SV_MF_OPENAI CurrentChatBotVer { get; set; } = new SV_MF_OPENAI();
        public List<SV_MF_OPENAI_DETL_DOC> DataSourceList { get; set; }
    }
}
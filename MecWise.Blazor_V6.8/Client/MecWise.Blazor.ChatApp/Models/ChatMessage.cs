using MecWise.Blazor.ChatApp.Dialogs.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MecWise.Blazor.ChatApp.Models
{
    public class ChatMessage
    {
        public int NumberOfDocumentsForRetrieval { get; set; }
        public string UserPersona { get; set; }
        public string SystemPersona { get; set; }
        public int ResponseLength { get; set; }
        public decimal Temperature { get; set; }
        public string User { get; set; }
        public string Text { get; set; }
        public List<DocumentInfo> Documents { get; set; }
        public IEnumerable<DataSource>? SelectedDataSource { get; set; }

    }
}

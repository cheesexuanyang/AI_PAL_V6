using MecWise.Blazor.Entities.ChatApp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MecWise.Blazor.ChatApp.Dialogs.Models
{
    public class AnswerGenerationConfiguration
    {
        public int NumberOfDocumentsForRetrieval { get; set; }
        public string UserPersona { get; set; }
        public string SystemPersona { get; set; }
        public int ResponseLength { get; set; }
        public decimal Temperature { get; set; }
        public int StrictlyDataSourceFlag { get; set; }
        public List<SV_MF_OPENAI_DETL_DOC> DataSourceList { get; set; }
        //public IEnumerable<SV_MF_OPENAI_DETL_DOC>? SelectedOptions { get; set; }
        // Updated to Dictionary: Key = INDX_NAME, Value = List of selected DATA_SRC
        public Dictionary<string, List<string>> SelectedOptions { get; set; } = new Dictionary<string, List<string>>();


        // Active Screen
        public int ActiveScreenFlag { get; set; }

        // Flag to indicate if GPT-5-mini model is selected (hide Response Length and Temperature)
        public bool IsGpt5 { get; set; } = false;
    }
}

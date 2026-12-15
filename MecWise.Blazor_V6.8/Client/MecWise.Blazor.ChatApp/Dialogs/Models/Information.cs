using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MecWise.Blazor.ChatApp.Dialogs.Models
{
    public class Information
    {
        public string BuildVersion { get; set; }
        public string Instance { get; set; }
        public string AzureOpenAIGPTDeploymentName { get; set; }
        public string AzureOpenAIGPTModelName { get; set; }
        public string AzureOpenAIGPTModelVersion { get; set; }
        public string OpenSourceEmbeddingsModel { get; set; }
        public string AzureAISearchServiceName { get; set; }
        public string AzureAISearchIndexName { get; set; }
        public string SystemLanguage { get; set; }

    }
}

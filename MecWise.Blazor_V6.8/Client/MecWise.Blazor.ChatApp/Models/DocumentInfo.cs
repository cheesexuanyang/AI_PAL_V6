using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MecWise.Blazor.ChatApp.Models
{
    public class DocumentInfo
    {
        public string FileName { get; set; }
        public string FileType { get; set; }
        public string Base64Data { get; set; }
    }
}

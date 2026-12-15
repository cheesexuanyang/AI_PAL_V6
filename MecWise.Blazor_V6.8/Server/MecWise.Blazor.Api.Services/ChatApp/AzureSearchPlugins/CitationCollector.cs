using System.Collections.Generic;
using System.Linq;
using MecWise.Blazor.Entities.ChatApp;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    public class CitationCollector
    {
        public List<CitationItem> Citations { get; } = new List<CitationItem>();

        public void AddUnique(string title, string url = "")
        {
            if (string.IsNullOrWhiteSpace(title)) return;
            if (Citations.Any(c => c.Title == title)) return;
            Citations.Add(new CitationItem { Title = title, Url = url ?? string.Empty });
        }
    }
}

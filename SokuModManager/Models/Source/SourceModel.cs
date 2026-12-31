using System.Collections.Generic;
using System.Linq;

namespace SokuModManager.Models.Source
{
    public class SourceModel
    {
        public string Name { get; set; }
        public string Url { get; set; } = "";
        public List<SourceModuleSummaryModel> ModuleSummaries { get; set; } = new List<SourceModuleSummaryModel>();
        public List<SourceModuleModel> Modules { get; set; } = new List<SourceModuleModel>();
        public string PreferredDownloadLinkType { get; set; } = "github";
        public bool ListFetched { get; set; }
        // false: mods without an update may just be mods that could not be checked
        public bool IsComplete => ListFetched
            && Modules.Count >= ModuleSummaries.Count
            && Modules.All(x => string.IsNullOrWhiteSpace(x.RecommendedVersionNumber) || x.RecommendedVersion != null);
    }
}

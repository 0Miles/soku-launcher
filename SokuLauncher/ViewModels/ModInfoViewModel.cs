using SokuLauncher.Shared.ViewModels;
using SokuModManager;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace SokuLauncher.ViewModels
{
    public class ModInfoViewModel : ViewModelBase
    {
        // previousList: the list shown so far, its unsaved switches are carried over.
        public static ObservableCollection<ModInfoViewModel> CreateList(ModManager modManager, IEnumerable<ModInfoViewModel> previousList = null)
        {
            var modsToBeDeleted = modManager.GetModsToBeDeleted();
            var result = new ObservableCollection<ModInfoViewModel>();
            foreach (var modInfo in modManager.ModInfoList)
            {
                var previous = previousList?.FirstOrDefault(x => string.Equals(x.FullPath, modInfo.FullPath, StringComparison.OrdinalIgnoreCase));
                result.Add(new ModInfoViewModel()
                {
                    Name = modInfo.Name,
                    FullPath = modInfo.FullPath,
                    RelativePath = modInfo.RelativePath,
                    DirName = modInfo.DirName,
                    savedEnabled = modInfo.Enabled,
                    Enabled = previous != null && previous.Enabled != previous.savedEnabled ? previous.Enabled : modInfo.Enabled,
                    ToBeDeleted = modsToBeDeleted.Contains(modInfo),
                    Version = modInfo.Version,
                    Icon = modInfo.Icon,
                    ConfigFileList = modInfo.ConfigFiles,
                    Desc = modInfo.Description
                });
            }
            return result;
        }

        public void MarkAsSaved()
        {
            savedEnabled = Enabled;
        }

        public string Name { get; set; }
        public string FullPath { get; set; }
        public string RelativePath { get; set; }
        public string Desc { get; set; }
        public string DirName { get; set; }
        private bool savedEnabled;
        private bool _Enabled;
        public bool Enabled
        {
            get
            {
                return _Enabled;
            }
            set
            {
                if (_Enabled != value)
                {
                    _Enabled = value;
                    RaisePropertyChanged("Enabled");
                }
            }
        }

        private bool _ToBeDeleted;
        public bool ToBeDeleted
        {
            get
            {
                return _ToBeDeleted;
            }
            set
            {
                if (_ToBeDeleted != value)
                {
                    _ToBeDeleted = value;
                    RaisePropertyChanged("ToBeDeleted");
                }
            }
        }

        private List<string> _SameDirModPathList;
        public List<string> SameDirModPathList {
            get
            {
                if (_SameDirModPathList == null)
                {
                    string[] dllFiles = Directory.GetFiles(DirName, "*.dll");
                    _SameDirModPathList = dllFiles.Where(filePath => filePath != FullPath).ToList();
                }
                return _SameDirModPathList;
            }
        }

        public List<string> ConfigFileList { get; set; }

        public string Version { get; set; }

        public string Icon { get; set; }

    }
}

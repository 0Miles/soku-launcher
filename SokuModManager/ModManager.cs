
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SokuModManager.Models.Mod;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SokuModManager
{
    public class ModManager
    {
        public const string MOD_VERSION_FILENAME_SUFFIX = ".version.txt";
        public string SokuDirFullPath { get; private set; }

        public List<ModInfoModel> ModInfoList { get; private set; } = new List<ModInfoModel>();

        // False while ModInfoList may be incomplete because reading failed.
        public bool IsLoaded { get; private set; }

        // Kept until ExecuteDelete, also when the list is read again.
        public List<string> ToBeDeletedDirList { get; private set; } = new List<string>();

        private readonly List<string> deletedPathList = new List<string>();

        public string DefaultModsDir { get; private set; }
        public bool SWRSToysD3d9Exist { get { return File.Exists(Path.Combine(SokuDirFullPath, "d3d9.dll")); } }

        public ModManager(string sokuDirFullPath = null)
        {
            SokuDirFullPath = sokuDirFullPath ?? Common.ExecutableDir;
            DefaultModsDir = Path.Combine(SokuDirFullPath, "modules");
        }

        // null: missing or not usable
        private static ModInfoModel ReadModJson(string dirName)
        {
            var modInfoJsonFilename = Path.Combine(dirName, "mod.json");
            if (!File.Exists(modInfoJsonFilename)) return null;

            try
            {
                var json = File.ReadAllText(modInfoJsonFilename, Encoding.UTF8);
                var result = JsonConvert.DeserializeObject<ModInfoModel>(json);
                if (string.IsNullOrWhiteSpace(result?.Main)) throw new InvalidDataException("No \"main\"");

                result.ConfigFiles = result.ConfigFiles?.Select(x => Path.Combine(dirName, x)).ToList();
                if (result.Icon != null)
                {
                    result.Icon = Path.Combine(dirName, result.Icon);
                }
                if (result.Banner != null)
                {
                    result.Banner = Path.Combine(dirName, result.Banner);
                }
                return result;
            }
            catch (Exception ex)
            {
                Logger.LogError($"Read {modInfoJsonFilename} failed", ex);
                return null;
            }
        }

        // null: not a mod of its own, or not readable
        private ModInfoModel GetModInfo(string dllFilePath)
        {
            try
            {
                return ReadModInfo(dllFilePath);
            }
            catch (Exception ex)
            {
                Logger.LogError($"Read {dllFilePath} failed", ex);
                return null;
            }
        }

        private ModInfoModel ReadModInfo(string dllFilePath)
        {
            var dirName = Path.GetDirectoryName(dllFilePath);
            var fullPath = dllFilePath;
            var relativePath = Common.GetRelativePath(dllFilePath, SokuDirFullPath);

            var result = ReadModJson(dirName);

            if (result != null)
            {
                if (Path.GetFileName(dllFilePath).ToLower() != result.Main.ToLower()) return null;

                if (string.IsNullOrWhiteSpace(result.Name))
                {
                    result.Name = Path.GetFileNameWithoutExtension(dllFilePath);
                }
                result.IsFromRegularJson = true;
            }
            else
            {
                // 相容無mod.json模組
                result = new ModInfoModel()
                {
                    Name = Path.GetFileNameWithoutExtension(dllFilePath),
                    Main = Path.GetFileName(dllFilePath),
                    ConfigFiles = Directory.GetFiles(dirName, "*.ini").Concat(Directory.GetFiles(dirName, "*.json")).ToList(),
                    Version = GetVersionFromDllFileOrVersionTxt(fullPath).ToString(),
                    IsFromRegularJson = false,
                };

                string icon = Path.Combine(dirName, "icon.png");
                if (File.Exists(icon))
                {
                    result.Icon = icon;
                }
            }

            result.DirName = dirName;
            result.RelativePath = relativePath;
            result.FullPath = fullPath;

            string[] dllFiles = Directory.GetFiles(dirName, "*.dll");
            result.SameDirModPathList = dllFiles.Where(filePath => filePath != fullPath).ToList();

            return result;
        }

        public void ChangeSokuDir(string sokuDirFullPath)
        {
            SokuDirFullPath = sokuDirFullPath;
            DefaultModsDir = Path.Combine(SokuDirFullPath, "modules");
            ToBeDeletedDirList.Clear();
            Refresh();
            LoadSWRSToysSetting();
        }

        public static Version GetVersionFromDllFileOrVersionTxt(string fileName)
        {
            var fileVersionInfo = File.Exists(fileName) ? FileVersionInfo.GetVersionInfo(fileName) : null;

            string modCurrentVersion = "0.0.0.0";

            if (fileVersionInfo?.FileVersion != null)
            {
                modCurrentVersion = fileVersionInfo.FileVersion;
            }
            else
            {
                string modName = Path.GetFileNameWithoutExtension(fileName);
                string modDir = Path.GetDirectoryName(fileName);
                string modVersionFileName = Path.Combine(modDir, $"{modName}{MOD_VERSION_FILENAME_SUFFIX}");

                if (File.Exists(modVersionFileName))
                {
                    modCurrentVersion = File.ReadAllText(modVersionFileName);
                }
            }

            var (major, minor, build, revision) = (0, 0, 0, 0);
            var m = new Regex("\\d+").Matches(modCurrentVersion);

            if (m.Count > 0)
            {
                _ = int.TryParse(m[0]?.Value ?? "0", out major);
            }
            if (m.Count > 1)
            {
                _ = int.TryParse(m[1]?.Value ?? "0", out minor);
            }
            if (m.Count > 2)
            {
                _ = int.TryParse(m[2]?.Value ?? "0", out build);
            }
            if (m.Count > 3)
            {
                _ = int.TryParse(m[3]?.Value ?? "0", out revision);
            }

            return new Version(major, minor, build, revision);
        }

        public void Refresh()
        {
            IsLoaded = false;

            var modInfoList = new List<ModInfoModel>();
            string[] moduleDirectories = Directory.Exists(DefaultModsDir) ? Directory.GetDirectories(DefaultModsDir) : new string[0];

            foreach (string moduleDir in moduleDirectories)
            {
                string[] dllFiles;
                try
                {
                    dllFiles = Directory.GetFiles(moduleDir, "*.dll");
                }
                catch (Exception ex)
                {
                    Logger.LogError($"Read {moduleDir} failed", ex);
                    continue;
                }

                foreach (string dllFilePath in dllFiles)
                {
                    var modInfo = GetModInfo(dllFilePath);
                    if (modInfo != null)
                    {
                        modInfoList.Add(modInfo);
                    }
                }
            }

            ModInfoList = modInfoList;
        }

        private ModInfoModel GetOrAddModInfo(string fullPath)
        {
            if (!File.Exists(fullPath)) return null;

            var modInfo = GetModInfoByFullPath(fullPath);
            if (modInfo == null)
            {
                modInfo = GetModInfo(fullPath);
                if (modInfo != null)
                {
                    ModInfoList.Add(modInfo);
                }
            }
            return modInfo;
        }

        public void LoadSWRSToysSetting()
        {
            IsLoaded = true;
            string modLoaderSettingsPath = Path.Combine(SokuDirFullPath, "ModLoaderSettings.json");
            if (File.Exists(modLoaderSettingsPath))
            {
                try
                {
                    foreach (var module in ((JObject)ReadModLoaderSettings(modLoaderSettingsPath)["modules"]).Properties())
                    {
                        var modInfo = GetOrAddModInfo(ResolvePath(SokuDirFullPath, module.Name));

                        if (modInfo != null)
                        {
                            var moduleSettings = module.Value as JObject;
                            modInfo.Enabled = bool.TryParse(moduleSettings?["enabled"]?.ToString(), out bool enabled) && enabled;

                            // 若來自啟動器的模組json檔的優先權為0，則不設定優先權
                            if (modInfo.Priority == 0)
                            {
                                modInfo.Priority = null;
                            }
                            // 若ModLoaderSettings.json中有設定自訂優先權，則以ModLoaderSettings.json中的優先權為主
                            if (int.TryParse(moduleSettings?["priority"]?.ToString(), out int priority))
                            {
                                modInfo.Priority = priority;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogError($"Read ModLoaderSettings.json Failed", ex);
                    IsLoaded = false;
                    throw new IOException($"{modLoaderSettingsPath}: {ex.Message}", ex);
                }
            }
            else
            {
                string iniFilePath = Path.Combine(SokuDirFullPath, "SWRSToys.ini");
                try
                {
                    foreach (var entry in new SWRSToysIni(iniFilePath, SokuDirFullPath).Entries)
                    {
                        var modInfo = GetOrAddModInfo(entry.FullPath);
                        if (modInfo != null)
                        {
                            modInfo.Enabled = entry.Enabled;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogError($"Read SWRSToys.ini Failed", ex);
                    IsLoaded = false;
                    throw new IOException($"{iniFilePath}: {ex.Message}", ex);
                }
            }
        }

        // null: not a valid path
        internal static string ResolvePath(string sokuDirFullPath, string path)
        {
            try
            {
                return Path.GetFullPath(Path.Combine(sokuDirFullPath, path.Trim()));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }
        }

        private ModInfoModel GetModInfoByFullPath(string fullPath)
        {
            return ModInfoList.FirstOrDefault(x => string.Equals(x.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
        }

        // If several mods have the name, the one in use is preferred.
        public ModInfoModel GetModInfoByModName(string modName)
        {
            return ModInfoList.OrderByDescending(x => x.Enabled).FirstOrDefault(x => x.Name.ToLower() == modName.ToLower() || x.DirName.ToLower() == modName.ToLower() && x.SameDirModPathList.Count == 0);
        }

        public ModInfoModel GetModInfoByModFileName(string modFileName)
        {
            return ModInfoList.FirstOrDefault(x => x.Name.ToLower() == Path.GetFileNameWithoutExtension(modFileName).ToLower());
        }

        // Enabling a name enables one mod, disabling it disables every mod with that name.
        public void ChangeModEnabled(string modName, bool enabled)
        {
            var modInfo = GetModInfoByModName(modName);
            while (modInfo != null && modInfo.Enabled != enabled)
            {
                modInfo.Enabled = enabled;
                modInfo = GetModInfoByModName(modName);
            }
        }

        public void ChangeModEnabledByFullPath(string fullPath, bool enabled)
        {
            var modInfo = GetModInfoByFullPath(fullPath);
            if (modInfo != null)
            {
                modInfo.Enabled = enabled;
            }
        }

        public void ChangeModIniSetting(string modName, IniSettingModel modIniSetting)
        {
            var modInfo = GetModInfoByModName(modName);
            if (modInfo != null)
            {
                string iniFilePath = Path.Combine(modInfo.DirName, modIniSetting.FileName);
                if (File.Exists(iniFilePath))
                {
                    IniFile iniFile = new IniFile(iniFilePath);
                    if (modIniSetting.Enabled == false)
                    {
                        iniFile.DisableKey(modIniSetting.Key, modIniSetting.Section);
                    }
                    else
                    {
                        iniFile.EnableKey(modIniSetting.Key, modIniSetting.Section);
                        iniFile.Write(modIniSetting.Key, modIniSetting.Value, modIniSetting.Section);
                    }
                }
            }
        }

        public void SaveSWRSToysIni()
        {
            // Mods that were not read would be written as disabled.
            if (!IsLoaded) throw new InvalidOperationException("The mod list was not read completely");

            Directory.SetCurrentDirectory(SokuDirFullPath);

            string iniFilePath = Path.Combine(SokuDirFullPath, "SWRSToys.ini");
            var ini = new SWRSToysIni(iniFilePath, SokuDirFullPath);
            ini.Merge(ModInfoList, IsDeleted);

            string modLoaderSettingsPath = Path.Combine(SokuDirFullPath, "ModLoaderSettings.json");
            if (File.Exists(modLoaderSettingsPath))
            {
                var settings = ReadModLoaderSettings(modLoaderSettingsPath);
                MergeModLoaderSettings((JObject)settings["modules"]);
                AtomicFile.WriteAllText(modLoaderSettingsPath, settings.ToString(Formatting.None));
            }

            ini.Save(iniFilePath);
        }

        private static JObject ReadModLoaderSettings(string path)
        {
            var serializerSettings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };
            var settings = JsonConvert.DeserializeObject<JObject>(File.ReadAllText(path), serializerSettings) ?? throw new InvalidDataException();
            if (settings["modules"] == null || settings["modules"].Type == JTokenType.Null)
            {
                settings["modules"] = new JObject();
            }
            return settings["modules"] is JObject ? settings : throw new InvalidDataException("\"modules\" is not an object");
        }

        // Modules that are not in ModInfoList, unknown fields and the spelling of the paths stay as they are.
        private void MergeModLoaderSettings(JObject modules)
        {
            var switchedOnDirs = GetSwitchedOnDirs(ModInfoList, modules.Properties().Where(x => IsEnabled(x.Value)).Select(x => ResolvePath(SokuDirFullPath, x.Name)));
            var newModInfoList = ModInfoList.ToList();
            foreach (var property in modules.Properties().ToList())
            {
                string fullPath = ResolvePath(SokuDirFullPath, property.Name);
                var modInfo = GetModInfoByFullPath(fullPath);
                if (modInfo != null)
                {
                    SetModule(modules, property.Name, modInfo);
                    newModInfoList.Remove(modInfo);
                }
                else if (fullPath != null && IsDeleted(fullPath))
                {
                    property.Remove();
                }
                else if (fullPath != null && IsEnabled(property.Value) && switchedOnDirs.Contains(Path.GetDirectoryName(fullPath)))
                {
                    property.Value["enabled"] = false;
                }
            }

            foreach (var modInfo in newModInfoList)
            {
                SetModule(modules, modInfo.RelativePath, modInfo);
            }
        }

        private static bool IsEnabled(JToken module)
        {
            return module is JObject && bool.TryParse(module["enabled"]?.ToString(), out bool enabled) && enabled;
        }

        // The folders of the mods that are switched on by this save. The list shows only the main file of their mod.json.
        // The other DLLs there, such as an older version of the mod, could not be switched off by the user.
        internal static HashSet<string> GetSwitchedOnDirs(List<ModInfoModel> modInfoList, IEnumerable<string> enabledBefore)
        {
            var enabledPaths = new HashSet<string>(enabledBefore, StringComparer.OrdinalIgnoreCase);
            return new HashSet<string>(
                modInfoList.Where(x => x.Enabled && x.IsFromRegularJson && !enabledPaths.Contains(x.FullPath)).Select(x => Path.GetDirectoryName(x.FullPath)),
                StringComparer.OrdinalIgnoreCase);
        }

        private static void SetModule(JObject modules, string key, ModInfoModel modInfo)
        {
            if (!(modules[key] is JObject module))
            {
                modules[key] = module = new JObject();
            }
            module["enabled"] = modInfo.Enabled;
            if (modInfo.Priority != null)
            {
                module["priority"] = modInfo.Priority;
            }
        }

        // A mod in its own folder below modules is deleted with that folder.
        // Anywhere else the folder also holds other things (the game itself), so only the DLL is deleted.
        private string GetDeletePath(ModInfoModel modInfo)
        {
            return Path.GetFullPath(IsInside(modInfo.DirName, DefaultModsDir) ? modInfo.DirName : modInfo.FullPath);
        }

        private static bool IsSameOrInside(string path, string dir)
        {
            path = Path.GetFullPath(path).TrimEnd('\\') + '\\';
            dir = Path.GetFullPath(dir).TrimEnd('\\') + '\\';
            return path.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInside(string path, string dir)
        {
            return IsSameOrInside(path, dir) && !IsSameOrInside(dir, path);
        }

        public void AddModToBeDeleted(ModInfoModel modInfo)
        {
            string path = GetDeletePath(modInfo);
            if (!ToBeDeletedDirList.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                ToBeDeletedDirList.Add(path);
            }
        }

        public void AddModToBeDeleted(string modName)
        {
            var modInfo = GetModInfoByModName(modName);
            if (modInfo != null)
            {
                AddModToBeDeleted(modInfo);
            }
        }

        public void RemoveModToBeDeleted(string dllFullPath)
        {
            ToBeDeletedDirList.RemoveAll(path => IsSameOrInside(dllFullPath, path));
        }

        // Deleting a folder also deletes the mods in its subfolders.
        public List<ModInfoModel> GetModsToBeDeleted()
        {
            return ModInfoList.Where(x => ToBeDeletedDirList.Any(path => IsSameOrInside(x.FullPath, path))).ToList();
        }

        // Other missing DLLs were not removed by the user here, so their settings are kept.
        private bool IsDeleted(string fullPath)
        {
            return !File.Exists(fullPath) && deletedPathList.Any(path => IsSameOrInside(fullPath, path));
        }

        // Deletes as much as possible, removes the mods that are gone from ModInfoList, then throws if something failed.
        public void ExecuteDelete()
        {
            var errors = new List<string>();
            foreach (string path in ToBeDeletedDirList)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        if (!IsInside(path, DefaultModsDir)) throw new InvalidOperationException("Not a mod folder");
                        Directory.Delete(path, true);
                    }
                    else if (File.Exists(path))
                    {
                        if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Not a DLL");
                        File.Delete(path);
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogError($"Delete {path} failed", ex);
                    errors.Add($"{path}: {ex.Message}");
                }
            }

            deletedPathList.AddRange(ToBeDeletedDirList);
            ModInfoList.RemoveAll(x => IsDeleted(x.FullPath));
            ToBeDeletedDirList.Clear();

            if (errors.Count > 0)
            {
                throw new IOException(string.Join(Environment.NewLine, errors));
            }
        }

        public void ApplyModSettingGroup(ModSettingGroupModel settingGroup)
        {
            // The files may have been changed since the last read, for example by the config window.
            Refresh();
            LoadSWRSToysSetting();

            if (settingGroup.EnableMods != null)
            {
                foreach (var enableMod in settingGroup.EnableMods)
                {
                    ChangeModEnabled(enableMod, true);
                    if (settingGroup.IniSettingsOverride != null)
                    {
                        settingGroup.IniSettingsOverride.TryGetValue(enableMod.ToLower(), out List<IniSettingModel> iniSettings);
                        if (iniSettings != null)
                        {
                            foreach (var iniSetting in iniSettings)
                            {
                                ChangeModIniSetting(enableMod, iniSetting);
                            }
                        }
                    }
                }
            }
            if (settingGroup.DisableMods != null)
            {
                foreach (var disableMod in settingGroup.DisableMods)
                {
                    ChangeModEnabled(disableMod, false);
                }
            }
            SaveSWRSToysIni();
        }
    }
}

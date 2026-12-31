using Newtonsoft.Json;
using SokuModManager;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using SokuLauncher.Shared;
using SokuModManager.Models;
using SokuLauncher.UpdateCenter.Controls;
using SokuLauncher.UpdateCenter.ViewModels;
using SokuLauncher.Shared.Utils;
using System.Threading;

namespace SokuLauncher.UpdateCenter
{
    public class UpdateManager
    {
        private const string SELF_UPDATE_VERSION_INFO_URL = "https://soku.latte.today/version.json";
        private const string REPLACE_ARGUMENT = "--replace";
        private const string MOD_VERSION_FILENAME_SUFFIX = ".version.txt";

        private readonly string UpdateTempDirPath = Path.Combine(Path.GetTempPath(), "SokuModUpdate");

        public event Action<int> DownloadProgressChanged;
        public event Action<string> StatusChanged;

        public string UpdateSokuLauncherFilePath { get; private set; }

        public Task FetchSourceListTask { get; private set; }

        public Func<string, MessageBoxButton, MessageBoxImage, MessageBoxResult> ShowMessage { get; set; } =
            (text, button, icon) => MessageBox.Show(text, LanguageService.GetString("UpdateManager-MessageBox-Title"), button, icon);

        public ConfigUtil CurrentConfigUtil { get; set; }
        public ModManager CurrentModManager { get; set; }
        public Updater CurrentUpdater { get; set; }
        public SourceManager CurrentSourceManager { get; set; }

        public UpdateManager(ConfigUtil configUtil, ModManager modManager)
        {
            CurrentConfigUtil = configUtil;
            CurrentModManager = modManager;

            SourceConfigManager sourceConfigManager = new SourceConfigManager();

            if (CurrentConfigUtil.Config.Sources?.Count > 0)
            {
                sourceConfigManager.LoadConfigList(CurrentConfigUtil.Config.Sources);
            }
            else
            {
                sourceConfigManager.Refresh();
            }

            CurrentSourceManager = new SourceManager(sourceConfigManager.ConfigList.Where((_, index) => index == 0).ToList());
            CurrentSourceManager.SourceManagerStatusChanged += (sender, e) =>
            {
                DownloadProgressChanged?.Invoke(e.Progress ?? 0);

                switch (e.Status)
                {
                    case SourceManagerStatus.Fetching:
                        StatusChanged?.Invoke(LanguageService.GetString("UpdateManager-GetVersionInfoJson-Message"));
                        break;
                }
            };

            CurrentUpdater = new Updater(modManager);
            CurrentUpdater.UpdaterStatusChanged += (sender, e) =>
            {
                DownloadProgressChanged?.Invoke(e.Progress ?? 0);

                switch (e.Status)
                {
                    case UpdaterStatus.Downloading:
                        StatusChanged?.Invoke(string.Format(LanguageService.GetString("UpdateManager-DownloadAndExtractFile-Downloading"), e.Target) + (e.Progress == null ? "" : $" {e.Progress}%"));
                        break;
                    case UpdaterStatus.Extracting:
                        StatusChanged?.Invoke(string.Format(LanguageService.GetString("UpdateManager-DownloadAndExtractFile-Extracting"), e.Target));
                        break;
                    case UpdaterStatus.CopyingFiles:
                        StatusChanged?.Invoke(LanguageService.GetString("UpdateManager-Updating") + $" {e.Target}...");
                        break;
                    case UpdaterStatus.Pending:
                        StatusChanged?.Invoke(LanguageService.GetString("Common-Pending"));
                        break;
                }
            };

            FetchSourceListTask = Task.Run(async () =>
            {
                await CurrentSourceManager.FetchSourceList();
            });
        }

        private bool isLastCheckIncomplete;
        private readonly List<Guid> checkForUpdatesGuidList = new List<Guid>();

        // Returns null if the check was cancelled, replaced by a newer one or failed; the user already knows about a failure.
        // refetchFailedSource: only for checks started by the user, a source that does not answer takes about 40 seconds.
        public async Task<List<UpdateFileInfoModel>> CheckForUpdates(bool checkForUpdates = true, bool checkForInstallable = false, List<string> modsToCheckList = null, bool refetchFailedSource = false)
        {
            try
            {
                Guid myGuid = Guid.NewGuid();
                checkForUpdatesGuidList.Add(myGuid);

                List<UpdateFileInfoModel> updateList = new List<UpdateFileInfoModel>();
                string selfUpdateError = null;
                bool fetchedEarlier = FetchSourceListTask.IsCompleted;

                if (checkForUpdates && (modsToCheckList == null || modsToCheckList.Contains("SokuLauncher")))
                {
                    try
                    {
                        var selfUpdateFileInfo = await GetAvailableSelfUpdateFileInfo();
                        if (new Version(selfUpdateFileInfo.Version) > new Version(selfUpdateFileInfo.LocalFileVersion))
                        {
                            updateList.Add(selfUpdateFileInfo);
                        }
                    }
                    catch (Exception ex)
                    {
                        // the mods are still checked, the message follows at the end
                        Logger.LogError("Self update check failed", ex);
                        selfUpdateError = ex.Message;
                    }
                }
                if (refetchFailedSource && fetchedEarlier && CurrentSourceManager.SourceList.Any(x => !x.ListFetched))
                {
                    FetchSourceListTask = Task.Run(CurrentSourceManager.FetchSourceList);
                }
                await FetchSourceListTask;

                if (checkForUpdatesGuidList.LastOrDefault() != myGuid)
                {
                    return null;
                }

                foreach (var source in CurrentSourceManager.SourceList)
                {
                    while (source.ModuleSummaries.Count > source.Modules.Count)
                    {
                        var result = ShowMessage(
                            string.Format(LanguageService.GetString("UpdateManager-MessageBox-RetryGetModInfo"), source.ModuleSummaries.Count - source.Modules.Count), 
                            MessageBoxButton.YesNo, 
                            MessageBoxImage.Error);

                        if (result == MessageBoxResult.Yes)
                        {
                            UpdatingWindow updatingWindow = new UpdatingWindow
                            {
                                UpdateManager = this,
                                IsIndeterminate = true,
                            };
                            updatingWindow.Show();
                            try
                            {
                                await CurrentSourceManager.FetchModuleList(
                                        source, 
                                        source.ModuleSummaries.Where(x => !source.Modules.Any(module => module.Name == x.Name)).ToList()
                                    );
                            }
                            catch (Exception ex)
                            {
                                // the question above comes again
                                Logger.LogError("Retry failed", ex);
                            }
                            updatingWindow.Close();
                        }
                        else
                        {
                            break;
                        }
                    }

                    List<UpdateFileInfoModel> sourceUpdateInfoList = CurrentUpdater.GetUpdateFileInfosFromSource(source);
                    CurrentUpdater.RefreshAvailable(sourceUpdateInfoList, modsToCheckList);

                    if (checkForUpdates)
                    {
                        updateList = updateList.Concat(CurrentUpdater.AvailableUpdateList.Where(x => !updateList.Select(updateInfo => updateInfo.Name).Contains(x.Name))).ToList();
                    }
                    if (checkForInstallable)
                    {
                        updateList = updateList.Concat(CurrentUpdater.AvailableInstallList.Where(x => !updateList.Select(updateInfo => updateInfo.Name).Contains(x.Name))).ToList();
                    }
                }

                if (checkForUpdatesGuidList.LastOrDefault() != myGuid)
                {
                    return null;
                }
                else
                {
                    checkForUpdatesGuidList.Clear();
                }

                isLastCheckIncomplete = selfUpdateError != null || !CurrentSourceManager.SourceList.All(x => x.IsComplete);

                if (selfUpdateError != null)
                {
                    ShowMessage(selfUpdateError, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return updateList;
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
        }

        // updateList: the empty or null result of CheckForUpdates. completeMessage: what to say if everything could be checked.
        public void ReportNothingFound(List<UpdateFileInfoModel> updateList, string completeMessage)
        {
            if (updateList == null) return;

            if (isLastCheckIncomplete)
            {
                ShowMessage(LanguageService.GetString("UpdateManager-CheckIncomplete"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                ShowMessage(completeMessage, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        public void CancelCheckForUpdates()
        {
            checkForUpdatesGuidList.Clear();
        }

        public async Task<bool?> SelectAndUpdate(
            List<UpdateFileInfoModel> updateFileInfoList,
            string desc = null,
            string complatedMessage = null,
            bool isAutoUpdates = true,
            bool isShowUpdating = true,
            bool isDefaultAllChecked = true)
        {
            if (updateFileInfoList.Count > 0)
            {
                foreach (var updateFileInfo in updateFileInfoList)
                {
                    if (updateFileInfo.DescriptionI18n != null)
                    {
                        string localDesc =
                            updateFileInfo.DescriptionI18n.FirstOrDefault(x => x.Language == CurrentConfigUtil.Config.Language)?.Content
                            ?? updateFileInfo.DescriptionI18n.FirstOrDefault(x => x.Language != null && x.Language.Split('-')[0] == CurrentConfigUtil.Config.Language.Split('-')[0])?.Content;
                        if (!string.IsNullOrWhiteSpace(localDesc))
                        {
                            updateFileInfo.Description = localDesc;
                        }
                    }

                    if (updateFileInfo.NotesI18n != null)
                    {
                        string localNotes =
                            updateFileInfo.NotesI18n.FirstOrDefault(x => x.Language == CurrentConfigUtil.Config.Language)?.Content
                            ?? updateFileInfo.NotesI18n.FirstOrDefault(x => x.Language != null && x.Language.Split('-')[0] == CurrentConfigUtil.Config.Language.Split('-')[0])?.Content;
                        if (!string.IsNullOrWhiteSpace(localNotes))
                        {
                            updateFileInfo.Notes = localNotes;
                        }
                    }
                }

                UpdateSelectionWindow updateSelectionWindow = new UpdateSelectionWindow
                {
                    Desc = desc,
                    UpdateSelectorNodeList = new ObservableCollection<UpdateSelectorNodeViewModel>(updateFileInfoList.Select(
                        x => new UpdateSelectorNodeViewModel()
                        {
                            Name = x.Name,
                            Desc = x.Description,
                            Notes = x.Notes,
                            Version = x.Version,
                            LocalFileVersion = x.LocalFileVersion,
                            Installed = x.Installed,
                            Icon = x.Icon,
                            Selected = isDefaultAllChecked
                        }
                    )),
                    IsAutoCheckForUpdatesCheckBoxShow = isAutoUpdates,
                    AutoCheckForUpdates = CurrentConfigUtil.Config.AutoCheckForUpdates
                };

                bool isRunUpdate = updateSelectionWindow.ShowDialog() == true;

                if (isAutoUpdates)
                {
                    if (CurrentConfigUtil.Config.AutoCheckForUpdates != updateSelectionWindow.AutoCheckForUpdates)
                    {
                        CurrentConfigUtil.Config.AutoCheckForUpdates = updateSelectionWindow.AutoCheckForUpdates;
                        CurrentConfigUtil.SaveConfig();
                    }
                }

                if (isRunUpdate)
                {
                    var selectedUpdates = updateSelectionWindow.UpdateSelectorNodeList.Where(x => x.Selected).Select(x => updateFileInfoList.First(updateFile => updateFile.Name == x.Name)).ToList();
                    if (selectedUpdates.Count > 0)
                    {
                        var results = await ExecuteUpdates(selectedUpdates, isShowUpdating, complatedMessage);
                        return results.Any(x => x.Success);
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        public async Task<string> GetSelfUpdateVersionInfoJson()
        {
            using (WebClient client = new WebClient())
            {
                client.Encoding = Encoding.UTF8;
                client.DownloadProgressChanged += (sender, e) =>
                {
                    DownloadProgressChanged?.Invoke(e.ProgressPercentage);
                    StatusChanged?.Invoke(LanguageService.GetString("UpdateManager-GetVersionInfoJson-Message") + $" {e.ProgressPercentage}%");
                };
                return await client.DownloadStringTaskAsync(string.IsNullOrWhiteSpace(CurrentConfigUtil.Config.VersionInfoUrl) ? SELF_UPDATE_VERSION_INFO_URL : CurrentConfigUtil.Config.VersionInfoUrl);
            }
        }

        public async Task<List<UpdateResultModel>> ExecuteUpdates(List<UpdateFileInfoModel> selectedUpdates, bool isShowUpdating, string complatedMessage)
        {
            var results = new List<UpdateResultModel>();
            UpdateSokuLauncherFilePath = null;
            CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();

            UpdatingWindow updatingWindow = !isShowUpdating ? null : new UpdatingWindow
            {
                UpdateManager = this,
                CancellationTokenSource = cancellationTokenSource
            };

            var updateTask = Task.Run(async () =>
            {
                try
                {
                    results = await CurrentUpdater.ExecuteUpdates(selectedUpdates, cancellationTokenSource.Token, InstallUpdate);
                    // closing the window below also cancels the token
                    bool cancelled = cancellationTokenSource.IsCancellationRequested;

                    if (isShowUpdating)
                    {
                        updatingWindow.Dispatcher.Invoke(() => updatingWindow.Close());
                    }

                    var failed = results.Where(x => !x.Success).ToList();
                    if (failed.Count > 0)
                    {
                        ShowMessage(
                            LanguageService.GetString("UpdateManager-ExecuteUpdates-Failed") + "\n\n" + string.Join("\n", failed.Select(x => $"{x.Name}: {x.Message}")),
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                    }

                    if (!cancelled && UpdateSokuLauncherFilePath != null)
                    {
                        var processInfo = new ProcessStartInfo
                        {
                            UseShellExecute = true,
                            FileName = UpdateSokuLauncherFilePath
                        };

                        try
                        {
                            Directory.SetCurrentDirectory(Path.GetDirectoryName(UpdateSokuLauncherFilePath));
                            Process.Start(processInfo);
                            Environment.Exit(0);
                        }
                        catch (Exception ex)
                        {
                            ShowMessage(ex.Message, MessageBoxButton.OK, MessageBoxImage.Error);
                            Directory.SetCurrentDirectory(Static.SelfFileDir);
                        }
                    }
                    if (!cancelled && failed.Count == 0 && complatedMessage != null)
                    {
                        ShowMessage(
                            complatedMessage,
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }

                }
                catch (Exception ex)
                {
                    if (!cancellationTokenSource.IsCancellationRequested)
                    {
                        ShowMessage(ex.Message, MessageBoxButton.OK, MessageBoxImage.Error);

                        if (isShowUpdating)
                        {
                            updatingWindow.Dispatcher.Invoke(() => updatingWindow.Close());
                        }
                    }
                }
            }, cancellationTokenSource.Token);

            if (isShowUpdating)
            {
                updatingWindow.ShowDialog();
            }

            await updateTask;
            return results;
        }

        private void InstallUpdate(UpdateFileInfoModel updateFileInfo)
        {
            if (updateFileInfo.IsSelfUpdate)
            {
                File.WriteAllText(Path.Combine(UpdateTempDirPath, updateFileInfo.Name, "replace.txt"), Static.SelfFileName);
                File.WriteAllText(Path.Combine(UpdateTempDirPath, updateFileInfo.Name, "args.txt"), SelfUpdate.JoinArguments(Static.StartupArgs));
                File.Move(Path.Combine(UpdateTempDirPath, updateFileInfo.Name, updateFileInfo.FileName), Path.Combine(UpdateTempDirPath, updateFileInfo.Name, "Updater.exe"));
                UpdateSokuLauncherFilePath = Path.Combine(UpdateTempDirPath, updateFileInfo.Name, "Updater.exe");
            }
            else
            {
                CurrentUpdater.CopyAndReplaceFile(updateFileInfo);
            }
        }

        public async Task UpdateFromFile(string modPackagePath)
        {
            try
            {
                string ext = Path.GetExtension(modPackagePath).ToLower();
                List<UpdateFileInfoModel> updateFileInfoList;
                switch (ext)
                {
                    case ".zip":
                    case ".sokumod":
                        updateFileInfoList = CurrentUpdater.GetUpdateFileInfosFromZip(modPackagePath);
                        break;
                    default:
                        throw new Exception(LanguageService.GetString("Common-UnsupportedFormat"));
                }

                CurrentUpdater.RefreshAvailable(updateFileInfoList, null, true);

                await SelectAndUpdate(
                    CurrentUpdater.AvailableInstallList,
                    LanguageService.GetString("UpdateManager-InstallFromArchive-Desc"),
                    LanguageService.GetString("UpdateManager-InstallFromArchive-Completed"),
                    false,
                    true);

                CurrentModManager.Refresh();
                CurrentModManager.LoadSWRSToysSetting();

                AskToEnableNewMods(updateFileInfoList);
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // offered: the list as it was before the installation. CurrentModManager must have been refreshed since then.
        public void AskToEnableNewMods(List<UpdateFileInfoModel> offered)
        {
            var newMods = offered
                .Where(x => !x.Installed)
                .Select(CurrentUpdater.FindInstalledMod)
                .Where(x => x != null)
                .ToList();
            if (newMods.Count == 0) return;

            if (ShowMessage(
                    LanguageService.GetString("UpdateManager-NewModInstalled"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                foreach (var mod in newMods)
                {
                    CurrentModManager.ChangeModEnabled(mod.Name, true);
                }
                CurrentModManager.SaveSWRSToysIni();
            }
        }

        public async Task<UpdateFileInfoModel> GetAvailableSelfUpdateFileInfo()
        {
            string versionInfoJson = await GetSelfUpdateVersionInfoJson();
            List<UpdateFileInfoModel> selfUpdateVersionInfoList;
            try
            {
                selfUpdateVersionInfoList = JsonConvert.DeserializeObject<List<UpdateFileInfoModel>>(versionInfoJson);
            }
            catch (Exception ex)
            {
                throw new Exception(LanguageService.GetString("UpdateManager-GetAvailableUpdateList-ParsingVersionInfoFailed") + ": " + ex.Message);
            }

            try
            {
                UpdateFileInfoModel updateFileInfo = selfUpdateVersionInfoList.FirstOrDefault(x => x.Name == "SokuLauncher");

                Version latestVersion = new Version(updateFileInfo.Version);

                updateFileInfo.LocalFileName = Static.SelfFileName;
                updateFileInfo.Icon = "%resources%/icon.ico";
                updateFileInfo.Installed = true;
                updateFileInfo.IsSelfUpdate = true;

                Version currentVersion = GetCurrentVersion(updateFileInfo.LocalFileName);
                updateFileInfo.LocalFileVersion = currentVersion.ToString();

                return updateFileInfo;
            }
            catch (Exception ex)
            {
                throw new Exception(LanguageService.GetString("UpdateManager-GetAvailableUpdateList-UpdatesFailed") + ": " + ex.Message);
            }
        }

        public static Version GetCurrentVersion(string fileName)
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
            var m = Regex.Matches(modCurrentVersion, @"\d+");

            if (m.Count > 0)
            {
                int.TryParse(m[0]?.Value ?? "0", out major);
            }
            if (m.Count > 1)
            {
                int.TryParse(m[1]?.Value ?? "0", out minor);
            }
            if (m.Count > 2)
            {
                int.TryParse(m[2]?.Value ?? "0", out build);
            }
            if (m.Count > 3)
            {
                int.TryParse(m[3]?.Value ?? "0", out revision);
            }

            return new Version(major, minor, build, revision);
        }

        // Updater.exe is the new version of the launcher. Every released version starts it without arguments, with replace.txt
        // and args.txt in the current directory, and older ones with administrator rights. They must stay able to update.
        public static async Task CheckSelfIsUpdating()
        {
            string selfName = Path.GetFileNameWithoutExtension(Static.SelfFileName);

            if (selfName == "Updater")
            {
                if (Static.StartupArgs.Length == 2 && Static.StartupArgs[0] == REPLACE_ARGUMENT)
                {
                    ReplaceLauncher(() => SelfUpdate.Replace(Static.SelfFileName, Static.StartupArgs[1]));
                    Environment.Exit(0);
                }

                string replaceTargetPath = File.ReadAllText("replace.txt");

                // closing the window must not end the process before the launcher is started again
                Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                UpdatingWindow updatingWindow = new UpdatingWindow
                {
                    UpdateManager = null,
                    IsIndeterminate = true,
                    Topmost = false, // it would cover the error message
                    Status = LanguageService.GetString("UpdateManager-CheckSelfIsUpdating-WaitProcessClose")
                };

                updatingWindow.Show();

                // normally the old launcher ends by itself
                await Task.Delay(1000);

                updatingWindow.Status = LanguageService.GetString("UpdateManager-Updating") + "...";

                await Task.Run(() =>
                {
                    string args = "";
                    try
                    {
                        args = File.ReadAllText("args.txt");
                    }
                    catch
                    { }
                    ReplaceLauncher(() => SelfUpdate.Replace(Static.SelfFileName, replaceTargetPath, () => ReplaceElevated(replaceTargetPath)));

                    Directory.SetCurrentDirectory(Path.GetDirectoryName(replaceTargetPath));
                    Process.Start(new ProcessStartInfo { FileName = replaceTargetPath, UseShellExecute = true, Arguments = args });
                    Environment.Exit(0);
                });
            }
        }

        // A second copy of this process gets the administrator rights, so that the launcher and the game run without them.
        private static void ReplaceElevated(string replaceTargetPath)
        {
            using (var process = Process.Start(new ProcessStartInfo
            {
                UseShellExecute = true,
                FileName = Static.SelfFileName,
                Arguments = SelfUpdate.JoinArguments(new[] { REPLACE_ARGUMENT, replaceTargetPath }),
                Verb = "runas"
            }))
            {
                process.WaitForExit();
            }
        }

        // After a failure the old launcher is still there and is started again.
        private static void ReplaceLauncher(Action replace)
        {
            try
            {
                replace();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, LanguageService.GetString("UpdateManager-MessageBox-Title"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}


using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SokuModManager.Models;
using SokuModManager.Models.Mod;
using SokuModManager.Models.Source;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Policy;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SokuModManager
{
    public enum UpdaterStatus
    {
        Pending,
        Downloading,
        Extracting,
        CopyingFiles
    }

    public class UpdaterStatusChangedEventArgs : EventArgs
    {
        public UpdaterStatus Status { get; set; }
        public string Target { get; set; }
        public int? Progress { get; set; }
    }

    public class Updater
    {
        public event EventHandler<UpdaterStatusChangedEventArgs> UpdaterStatusChanged;
        private void OnUpdaterStatusChanged(UpdaterStatusChangedEventArgs e)
        {
            UpdaterStatusChanged?.Invoke(this, e);
        }

        public List<UpdateFileInfoModel> AvailableUpdateList { get; private set; } = new List<UpdateFileInfoModel>();
        public List<UpdateFileInfoModel> AvailableInstallList { get; private set; } = new List<UpdateFileInfoModel>();

        private readonly string sokuModUpdateTempDirPath = Path.Combine(Path.GetTempPath(), "SokuModUpdate");

        private ModManager ModManager { get; set; }

        public Updater(string sokuDirFullPath = null)
        {
            ClearUpdateTempDir();
            ModManager = new ModManager(sokuDirFullPath);
        }
        public Updater(ModManager modManager)
        {
            ClearUpdateTempDir();
            ModManager = modManager;
        }

        private void DeleteReadOnlyFilesInDirectory(string directoryPath)
        {
            if (!Directory.Exists(directoryPath))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(directoryPath))
            {
                var fileInfo = new FileInfo(file);
                fileInfo.IsReadOnly = false;
                File.Delete(file);
            }

            foreach (var subDirectory in Directory.GetDirectories(directoryPath))
            {
                DeleteReadOnlyFilesInDirectory(subDirectory);
                Directory.Delete(subDirectory, true);
            }
        }

        private void DeleteDirectory(string directoryPath)
        {
            if (Directory.Exists(directoryPath))
            {
                DeleteReadOnlyFilesInDirectory(directoryPath);
                Directory.Delete(directoryPath, true);
            }
        }

        private void ClearUpdateTempDir()
        {
            try
            {
                DeleteDirectory(sokuModUpdateTempDirPath);
            }
            catch { }
            Directory.CreateDirectory(sokuModUpdateTempDirPath);
        }

        public async Task<List<UpdateResultModel>> ExecuteUpdates(List<UpdateFileInfoModel> selectedUpdates, CancellationToken? cancellationToken = null, Action<UpdateFileInfoModel> install = null)
        {
            var results = new List<UpdateResultModel>();
            // The launcher goes last: a mod that uses the same temporary folder could replace the prepared launcher.
            foreach (var updateFileInfo in selectedUpdates.OrderBy(x => x.IsSelfUpdate))
            {
                if (cancellationToken?.IsCancellationRequested == true) break;

                try
                {
                    await DownloadAndExtractFile(updateFileInfo, cancellationToken);
                    cancellationToken?.ThrowIfCancellationRequested();
                    (install ?? CopyAndReplaceFile)(updateFileInfo);
                    results.Add(new UpdateResultModel
                    {
                        Name = updateFileInfo.Name,
                        Success = true
                    });
                }
                catch (OperationCanceledException) when (cancellationToken?.IsCancellationRequested == true)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.LogError("Update failed", ex);

                    results.Add(new UpdateResultModel
                    {
                        Name = updateFileInfo.Name,
                        Success = false,
                        Message = ex.Message
                    });
                }
            }

            return results;
        }

        public List<UpdateFileInfoModel> GetUpdateFileInfosFromZip(string path)
        {
            var updateFileInfos = new List<UpdateFileInfoModel>();

            using (ZipArchive zip = ZipFile.OpenRead(path))
            {
                // Packages may also contain the manifests of bundled mods, or the version.json of a source, which has no name.
                var manifests = zip.Entries
                    .Where(x => x.Name.ToLower() == "version.json" || x.Name.ToLower() == "mod.json")
                    .OrderBy(x => x.FullName.Count(c => c == '/' || c == '\\'))
                    .ThenBy(x => x.Name.ToLower() == "version.json" ? 0 : 1);

                foreach (ZipArchiveEntry manifest in manifests)
                {
                    updateFileInfos = ReadPackageManifest(manifest);
                    if (updateFileInfos.Count > 0) break;
                }
            }

            if (updateFileInfos.Count == 0)
            {
                throw new Exception("Not mod package");
            }

            foreach (var updateFileInfo in updateFileInfos)
            {
                updateFileInfo.LocalArchiveUri = new Uri(path).AbsoluteUri;
                if (updateFileInfo.FromLocalArchive)
                {
                    // left over when the same archive was opened before
                    DeleteDirectory(GetUpdateFileDir(updateFileInfo));
                }
            }

            CompleteLocalModuleInfo(updateFileInfos);
            return updateFileInfos;
        }

        private static List<UpdateFileInfoModel> ReadPackageManifest(ZipArchiveEntry manifest)
        {
            JToken json;
            using (var reader = new StreamReader(manifest.Open()))
            {
                json = ParseJson(reader.ReadToEnd());
            }

            var updateFileInfos = new List<UpdateFileInfoModel>();
            foreach (var item in (json as JArray ?? new JArray(json)).OfType<JObject>())
            {
                var updateFileInfo = item.ToObject<UpdateFileInfoModel>();
                if (string.IsNullOrWhiteSpace(updateFileInfo.Name)) continue;

                if (string.IsNullOrWhiteSpace(updateFileInfo.FileName))
                {
                    updateFileInfo.FileName = (string)item.GetValue("main", StringComparison.OrdinalIgnoreCase) ?? "";
                }
                if (updateFileInfo.DownloadLinks == null || updateFileInfo.DownloadLinks.Count == 0)
                {
                    updateFileInfo.FromLocalArchive = true;
                }
                if (updateFileInfo.FromLocalArchive)
                {
                    updateFileInfo.Compressed = true;
                }
                updateFileInfo.UpdateWorkingDir = Path.Combine(Path.GetDirectoryName(manifest.FullName), updateFileInfo.UpdateWorkingDir ?? "");
                updateFileInfos.Add(updateFileInfo);
            }
            return updateFileInfos;
        }

        // keeps date-like texts as they are
        private static JToken ParseJson(string json)
        {
            return JsonConvert.DeserializeObject<JToken>(json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
        }

        public List<UpdateFileInfoModel> GetUpdateFileInfosFromSource(SourceModel source)
        {
            var updateFileInfos = source.Modules
                .Where(x => !string.IsNullOrWhiteSpace(x.RecommendedVersionNumber) && x.RecommendedVersion != null)
                .Where(x => PathGuard.IsInside(ModManager.DefaultModsDir, x.Name))
                .Select(module =>
                {
                    UpdateFileInfoModel newUpdateFileInfoModel = new UpdateFileInfoModel()
                    {
                        Name = module.Name,
                        Description = module.Description,
                        DescriptionI18n = module.DescriptionI18n,
                        Version = module.RecommendedVersionNumber,
                        Notes = module.RecommendedVersion?.Notes ?? "",
                        NotesI18n = module.RecommendedVersion?.NotesI18n,
                        FileName = module.RecommendedVersion?.Main ?? "",
                        ConfigFiles = module.RecommendedVersion?.ConfigFiles,
                        DownloadLinks = module.RecommendedVersion?.DownloadLinks,
                        Compressed = true,
                        UpdateWorkingDir = $"./{module.Name}",
                        Icon = module.Icon,
                        Banner = module.Banner
                    };

                    newUpdateFileInfoModel.DownloadLinks = newUpdateFileInfoModel.DownloadLinks?
                        .OrderByDescending(link => string.Equals(link.Type, source.PreferredDownloadLinkType, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    return newUpdateFileInfoModel;
                })
                .ToList();

            CompleteLocalModuleInfo(updateFileInfos);
            return updateFileInfos;
        }

        public void RefreshAvailable(List<UpdateFileInfoModel> updateFileInfos, List<string> checkOnlyTheseMods = null, bool forceAvailableInstall = false)
        {
            try
            {
                AvailableUpdateList.Clear();
                AvailableInstallList.Clear();
                foreach (UpdateFileInfoModel updateFileInfo in updateFileInfos)
                {
                    if (checkOnlyTheseMods != null && !checkOnlyTheseMods.Any(x => x.ToLower() == updateFileInfo.Name.ToLower()))
                    {
                        continue;
                    }

                    if (updateFileInfo.Version != updateFileInfo.LocalFileVersion && updateFileInfo.Installed)
                    {
                        AvailableUpdateList.Add(updateFileInfo);
                    }

                    if (!updateFileInfo.Installed || forceAvailableInstall)
                    {
                        AvailableInstallList.Add(updateFileInfo);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogError("Refresh available failed", ex);
                throw;
            }
        }

        private string GetUpdateFileDir(UpdateFileInfoModel updateFileInfo)
        {
            // the name of an archive can be too long for a path below the temp folder
            return PathGuard.ResolveInside(sokuModUpdateTempDirPath, updateFileInfo.FromLocalArchive ? "zip-" + updateFileInfo.LocalArchiveUri.GetHashCode().ToString("x8") : updateFileInfo.Name);
        }

        public async Task DownloadAndExtractFile(UpdateFileInfoModel updateFileInfo, CancellationToken? cancellationToken = null)
        {
            var token = cancellationToken ?? CancellationToken.None;
            try
            {
                List<string> downloadLinks;
                string updateFileDir = GetUpdateFileDir(updateFileInfo);

                if (updateFileInfo.FromLocalArchive)
                {
                    if (Directory.Exists(updateFileDir))
                    {
                        return;
                    }
                    downloadLinks = new List<string> { updateFileInfo.LocalArchiveUri };
                }
                else
                {
                    if (updateFileInfo.DownloadLinks == null || updateFileInfo.DownloadLinks.Count == 0) throw new Exception("No download link");
                    downloadLinks = updateFileInfo.DownloadLinks.Select(x => x.Url).ToList();
                }

                Exception lastError = null;
                foreach (string downloadLink in downloadLinks)
                {
                    try
                    {
                        // nothing of a previous link may be left when the next one is tried
                        DeleteDirectory(updateFileDir);
                        Directory.CreateDirectory(updateFileDir);

                        Uri uri = new Uri(downloadLink);
                        string downloadToTempFilePath = Path.Combine(updateFileDir, updateFileInfo.Compressed ? "~package.zip" : Path.GetFileName(uri.LocalPath));
                        await DownloadFile(uri, downloadToTempFilePath, updateFileInfo.Name, token);
                        if (!string.IsNullOrWhiteSpace(updateFileInfo.Sha256))
                        {
                            CheckSha256(downloadToTempFilePath, updateFileInfo.Sha256);
                        }

                        if (updateFileInfo.Compressed)
                        {
                            OnUpdaterStatusChanged(new UpdaterStatusChangedEventArgs
                            {
                                Status = UpdaterStatus.Extracting,
                                Target = updateFileInfo.Name
                            });
                            ZipFile.ExtractToDirectory(downloadToTempFilePath, updateFileDir);
                            File.Delete(downloadToTempFilePath);
                        }
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                        Logger.LogError(string.Format("Failed to download {0}", downloadLink), ex);
                        lastError = ex;
                    }
                }

                DeleteDirectory(updateFileDir);
                // the innermost message names the actual cause, e.g. a host that cannot be resolved
                throw new Exception(lastError.GetBaseException().Message, lastError);
            }
            catch (Exception ex)
            {
                Logger.LogError(string.Format("Failed to download {0}", updateFileInfo.FileName), ex);
                throw;
            }
        }

        private async Task DownloadFile(Uri uri, string filePath, string target, CancellationToken token)
        {
            if (uri.IsFile)
            {
                File.Copy(uri.LocalPath, filePath);
                // a read-only copy could not be deleted after extracting it
                File.SetAttributes(filePath, FileAttributes.Normal);
                return;
            }

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            using (HttpResponseMessage response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token))
            // a read that waits for the server ignores the token, only closing the response ends it
            using (token.Register(response.Dispose))
            {
                response.EnsureSuccessStatusCode();

                long? totalBytes = response.Content.Headers.ContentLength;
                long downloadedBytes = 0;

                using (FileStream fileStream = File.Create(filePath))
                using (Stream contentStream = await response.Content.ReadAsStreamAsync())
                {
                    byte[] buffer = new byte[8192];
                    int bytesRead;

                    while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        await fileStream.WriteAsync(buffer, 0, bytesRead);
                        downloadedBytes += bytesRead;

                        OnUpdaterStatusChanged(new UpdaterStatusChangedEventArgs
                        {
                            Status = UpdaterStatus.Downloading,
                            Target = target,
                            Progress = totalBytes > 0 ? (int?)(downloadedBytes * 100 / totalBytes) : null
                        });
                    }
                }
            }
        }

        private static void CheckSha256(string filePath, string expected)
        {
            using (var sha256 = SHA256.Create())
            using (var stream = File.OpenRead(filePath))
            {
                string actual = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", "");
                if (!actual.Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The downloaded file does not match its SHA-256 checksum");
                }
            }
        }

        public void CopyAndReplaceFile(UpdateFileInfoModel updateFileInfo)
        {
            OnUpdaterStatusChanged(new UpdaterStatusChangedEventArgs
            {
                Status = UpdaterStatus.CopyingFiles,
                Target = updateFileInfo.Name
            });
            string updateFileDir = GetUpdateFileDir(updateFileInfo);
            string updateWorkingDir = updateFileDir;
            if (!string.IsNullOrWhiteSpace(updateFileInfo.UpdateWorkingDir))
            {
                updateWorkingDir = PathGuard.ResolveInside(updateFileDir, updateFileInfo.UpdateWorkingDir, true);
            }

            if (string.IsNullOrWhiteSpace(updateFileInfo.FileName) || !File.Exists(PathGuard.ResolveInside(updateWorkingDir, updateFileInfo.FileName)))
            {
                throw new FileNotFoundException($"'{updateFileInfo.FileName}' not found in the package");
            }

            // backup config files
            if (updateFileInfo.ConfigFiles != null)
            {
                foreach (string fileName in updateFileInfo.ConfigFiles.SelectMany(x => ExpandWildcard(updateFileInfo.LocalFileDir, x)))
                {
                    string localFileName = Path.Combine(updateFileInfo.LocalFileDir, fileName);
                    string tempFileName = PathGuard.ResolveInside(updateWorkingDir, fileName);
                    string tempFileDir = Path.GetDirectoryName(fileName);

                    if (File.Exists(localFileName))
                    {
                        Directory.CreateDirectory(Path.Combine(updateWorkingDir, tempFileDir));
                        File.Copy(localFileName, tempFileName, true);
                    }
                }
            }

            // replace main file
            string modJsonFileName = Path.Combine(updateWorkingDir, "mod.json");
            string mainFileName = updateFileInfo.FileName;
            if (!string.IsNullOrWhiteSpace(updateFileInfo.LocalFileName) && updateFileInfo.FileName.ToLower() != Path.GetFileName(updateFileInfo.LocalFileName)?.ToLower())
            {
                mainFileName = Path.GetFileName(updateFileInfo.LocalFileName);
                File.Copy(Path.Combine(updateWorkingDir, updateFileInfo.FileName), Path.Combine(updateWorkingDir, mainFileName), true);
                File.Delete(Path.Combine(updateWorkingDir, updateFileInfo.FileName));
                if (File.Exists(modJsonFileName))
                {
                    ChangeModJsonMain(modJsonFileName, mainFileName);
                }
            }

            // The dll goes first because a running game locks it, and mod.json last because it holds the version:
            // when a file cannot be replaced, the mod still counts as outdated and is offered again.
            CopyFile(Path.Combine(updateWorkingDir, mainFileName), Path.Combine(updateFileInfo.LocalFileDir, mainFileName));
            CopyDirectory(updateWorkingDir, updateFileInfo.LocalFileDir, "mod.json");
            if (File.Exists(modJsonFileName))
            {
                CopyFile(modJsonFileName, Path.Combine(updateFileInfo.LocalFileDir, "mod.json"));
            }

            // The mod was wanted again, saving must not delete the new files.
            ModManager.RemoveModToBeDeleted(Path.Combine(updateFileInfo.LocalFileDir, mainFileName));

            try
            {
                DeleteDirectory(updateWorkingDir);
            }
            catch (Exception ex)
            {
                // the mod is installed at this point
                Logger.LogError("Clear update temp failed", ex);
            }
        }

        // "macros/*" stands for all files the user has in macros and its subfolders.
        // The old dlls and mod.json never belong to them, otherwise "*" would undo the update.
        private static IEnumerable<string> ExpandWildcard(string directoryPath, string fileName)
        {
            string pattern = Path.GetFileName(fileName);
            if (!pattern.Contains("*") && !pattern.Contains("?"))
            {
                return new[] { fileName };
            }

            string subDirectory = Path.GetDirectoryName(fileName);
            var directory = new DirectoryInfo(PathGuard.ResolveInside(directoryPath, subDirectory, true));
            if (!directory.Exists)
            {
                return new string[0];
            }
            return directory.GetFiles(pattern, SearchOption.AllDirectories)
                .Select(x => Path.Combine(subDirectory, x.FullName.Substring(directory.FullName.Length).TrimStart(Path.DirectorySeparatorChar)))
                .Where(x => !x.Equals("mod.json", StringComparison.OrdinalIgnoreCase) && !Path.GetExtension(x).Equals(".dll", StringComparison.OrdinalIgnoreCase));
        }

        // a mod whose mod.json names another file as its main file is not listed at all
        private static void ChangeModJsonMain(string modJsonFileName, string mainFileName)
        {
            if (!(ParseJson(File.ReadAllText(modJsonFileName, Encoding.UTF8)) is JObject modJson)) return;

            string key = modJson.Property("main", StringComparison.OrdinalIgnoreCase)?.Name ?? "main";
            modJson[key] = mainFileName;
            File.WriteAllText(modJsonFileName, modJson.ToString());
        }

        public ModInfoModel FindInstalledMod(UpdateFileInfoModel updateFileInfo)
        {
            var modInfo = ModManager.GetModInfoByModName(updateFileInfo.Name) ?? ModManager.GetModInfoByModFileName(updateFileInfo.FileName);
            return File.Exists(modInfo?.FullPath) ? modInfo : null;
        }

        private void CompleteLocalModuleInfo(List<UpdateFileInfoModel> updateFileInfos)
        {
            if (updateFileInfos.Count == 0) return;

            ModManager.Refresh();
            try
            {
                ModManager.LoadSWRSToysSetting();
            }
            catch (IOException ex)
            {
                // only which mods are enabled is unknown, an update may even be what repairs this
                Logger.LogError("Check for updates without the mod settings", ex);
            }

            foreach (UpdateFileInfoModel updateFileInfo in updateFileInfos)
            {
                switch (updateFileInfo.Name)
                {
                    case "SokuModLoader":
                        updateFileInfo.LocalFileName = Path.Combine(ModManager.SokuDirFullPath, "d3d9.dll");
                        updateFileInfo.LocalFileDir = ModManager.SokuDirFullPath;
                        if (!ModManager.SWRSToysD3d9Exist)
                        {
                            updateFileInfo.Installed = false;
                        }
                        else
                        {
                            var modInfoJsonFilename = Path.Combine(ModManager.SokuDirFullPath, "mod.json");
                            ModInfoModel modLoaderInfo = null;
                            try
                            {
                                if (File.Exists(modInfoJsonFilename))
                                {
                                    var json = File.ReadAllText(modInfoJsonFilename, Encoding.UTF8);
                                    modLoaderInfo = JsonConvert.DeserializeObject<ModInfoModel>(json) ?? new ModInfoModel();
                                }
                            }
                            catch (Exception ex)
                            {
                                // the update replaces the file
                                Logger.LogError($"Read {modInfoJsonFilename} failed", ex);
                            }
                            updateFileInfo.LocalFileVersion = modLoaderInfo != null
                                ? modLoaderInfo.Version
                                : ModManager.GetVersionFromDllFileOrVersionTxt(updateFileInfo.LocalFileName).ToString();

                            updateFileInfo.Installed = true;
                        }
                        break;
                    default:
                        var modInfo = FindInstalledMod(updateFileInfo);
                        if (modInfo == null)
                        {
                            updateFileInfo.Installed = false;
                            updateFileInfo.LocalFileDir = PathGuard.ResolveInside(ModManager.DefaultModsDir, updateFileInfo.Name);
                        }
                        else
                        {
                            updateFileInfo.LocalFileName = modInfo.FullPath;
                            updateFileInfo.LocalFileDir = Path.GetDirectoryName(modInfo.FullPath);
                            updateFileInfo.LocalFileVersion = modInfo.Version;
                            updateFileInfo.Icon = modInfo.Icon;
                            updateFileInfo.Installed = true;
                        }
                        break;
                }
            }
        }

        private static void CopyFile(string sourceFilePath, string targetFilePath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetFilePath));
            var targetFile = new FileInfo(targetFilePath);
            if (targetFile.Exists && targetFile.IsReadOnly)
            {
                targetFile.IsReadOnly = false;
            }
            File.Copy(sourceFilePath, targetFilePath, true);
        }

        private static void CopyDirectory(string sourceDir, string destinationDir, string exceptFileName = null)
        {
            var dir = new DirectoryInfo(sourceDir);
            if (!dir.Exists)
            {
                Logger.LogError($"Source directory not found", new DirectoryNotFoundException(dir.FullName));
                return;
            }

            DirectoryInfo[] dirs = dir.GetDirectories();
            Directory.CreateDirectory(destinationDir);
            foreach (FileInfo file in dir.GetFiles())
            {
                if (file.Name.ToLower() == exceptFileName) continue;
                CopyFile(file.FullName, Path.Combine(destinationDir, file.Name));
            }

            foreach (DirectoryInfo subDir in dirs)
            {
                CopyDirectory(subDir.FullName, Path.Combine(destinationDir, subDir.Name));
            }
        }
    }
}

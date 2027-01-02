using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using SokuLauncher.Shared.Utils;
using SokuLauncher.Tests.Support;
using SokuLauncher.UpdateCenter;
using SokuModManager;
using SokuModManager.Models;
using SokuModManager.Models.Source;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class UpdaterTests
    {
        private GameDir game;
        private LoopbackServer server;

        [TestInitialize]
        public void Setup()
        {
            game = new GameDir();
            server = new LoopbackServer();
        }

        [TestCleanup]
        public void Teardown()
        {
            server.Dispose();
            game.Dispose();
        }

        private static SourceModel Source(string moduleName, params (string Type, string Url)[] links)
        {
            return new SourceModel
            {
                Name = "test",
                PreferredDownloadLinkType = "gitee",
                Modules = new List<SourceModuleModel>
                {
                    new SourceModuleModel
                    {
                        Name = moduleName,
                        RecommendedVersionNumber = "2.0.0",
                        RecommendedVersion = new SourceModuleVersionModel
                        {
                            Version = "2.0.0",
                            Main = moduleName + ".dll",
                            ConfigFiles = new List<string> { moduleName + ".ini" },
                            DownloadLinks = links.Select(x => new SourceModuleVersionDownloadLinkModel { Type = x.Type, Url = x.Url }).ToList()
                        }
                    }
                }
            };
        }

        private async Task<UpdateResultModel> Update(params (string Type, string Url)[] links)
        {
            var updater = new Updater(game.Path);
            return (await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromSource(Source("M", links)))).Single();
        }

        private void AddInstalledMod()
        {
            game.AddMod("M");
            game.Write("modules/M/M.ini", "user config");
        }

        [TestMethod]
        public async Task Update_FallsBackToNextLink_ReplacesDll_KeepsUserConfig()
        {
            AddInstalledMod();
            string good = server.Add("good.zip", LoopbackServer.Zip(("M/M.dll", "NEW"), ("M/M.ini", "default config"), ("M/data/x.txt", "x")));

            var result = await Update(("github", good), ("gitee", server.Url + "missing.zip"));

            Assert.IsTrue(result.Success, result.Message);
            CollectionAssert.AreEqual(new[] { "/missing.zip", "/good.zip" }, server.Requests.ToArray(), "preferred link type goes first");
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
            Assert.AreEqual("user config", game.Read("modules/M/M.ini"));
            Assert.AreEqual("x", game.Read("modules/M/data/x.txt"));
        }

        [TestMethod]
        public async Task Update_AllLinksFail_IsReportedAsFailure()
        {
            AddInstalledMod();

            var result = await Update(("github", server.Url + "a.zip"), ("gitee", server.Url + "b.zip"));

            Assert.AreEqual("OLD", game.Read("modules/M/M.dll"));
            Assert.IsFalse(result.Success);
            Assert.Contains("404", result.Message);
        }

        [TestMethod]
        public async Task Update_PackageWithoutMainDll_IsReportedAsFailure()
        {
            AddInstalledMod();
            string url = server.Add("a.zip", LoopbackServer.Zip(("M/readme.txt", "x")));

            var result = await Update(("github", url));

            Assert.IsFalse(result.Success);
            Assert.Contains("M.dll", result.Message);
            Assert.IsFalse(File.Exists(game.Combine("modules/M/readme.txt")));
        }

        private async Task<UpdateManager> CreateUpdateManager(List<string> messages, MessageBoxResult answer)
        {
            // LanguageService reads the resources of the application
            if (Application.Current == null) new Application();
            var util = new ConfigUtil();
            util.Config.Sources = new List<SourceConfigModel> { new SourceConfigModel { Name = "S", Url = server.Url } };
            var manager = new UpdateManager(util, new ModManager(game.Path));
            await manager.FetchSourceListTask;
            manager.ShowMessage = (text, button, icon) => { messages.Add(text); return answer; };
            return manager;
        }

        [TestMethod]
        [DataRow(MessageBoxResult.Yes)]
        [DataRow(MessageBoxResult.No)]
        public async Task AskToEnableNewMods_OnlyAsksForModsThatAreReallyThere(MessageBoxResult answer)
        {
            game.AddMod("Got");
            game.AddMod("Had");
            // no mod.json, and the dll is not called like the mod
            game.Write("modules/SOKU2-CharacterEngine/Soku2.dll", "x");
            var messages = new List<string>();
            var manager = await CreateUpdateManager(messages, answer);
            manager.CurrentModManager.Refresh();
            manager.CurrentModManager.LoadSWRSToysSetting();

            manager.AskToEnableNewMods(new List<UpdateFileInfoModel>
            {
                new UpdateFileInfoModel { Name = "Got", FileName = "Got.dll" },
                new UpdateFileInfoModel { Name = "SOKU2-CharacterEngine", FileName = "Soku2.dll" },
                new UpdateFileInfoModel { Name = "Cancelled", FileName = "Cancelled.dll" },
                new UpdateFileInfoModel { Name = "Had", FileName = "Had.dll", Installed = true }
            });

            Assert.HasCount(1, messages);
            Assert.AreEqual(answer == MessageBoxResult.Yes, File.Exists(game.Ini));
            CollectionAssert.AreEquivalent(
                answer == MessageBoxResult.Yes ? new[] { "Got", "Soku2" } : new string[0],
                manager.CurrentModManager.ModInfoList.Where(x => x.Enabled).Select(x => x.Name).ToArray());
        }

        // The default source has both mods. The folder says nothing about which of them a dll without mod.json is.
        [TestMethod]
        public async Task Install_OtherModWithoutModJsonInTheFolder_IsKeptButSwitchedOff()
        {
            game.Write("modules/TrialMode/TrialMode-0.5.13.dll", "OLD");
            game.Write("SWRSToys.ini", "[Module]\r\nTrialMode-0.5.13=modules/TrialMode/TrialMode-0.5.13.dll\r\n");
            var source = Source("TrialMode", ("github", server.Add("a.zip", LoopbackServer.Zip(
                ("TrialMode/TrialMode-0.6.1.dll", "NEW"),
                ("TrialMode/mod.json", "{\"name\":\"TrialMode\",\"main\":\"TrialMode-0.6.1.dll\",\"version\":\"2.0.0\"}")))));
            source.Modules.Single().RecommendedVersion.Main = "TrialMode-0.6.1.dll";
            var messages = new List<string>();
            var manager = await CreateUpdateManager(messages, MessageBoxResult.Yes);

            var offered = manager.CurrentUpdater.GetUpdateFileInfosFromSource(source);
            Assert.IsFalse(offered.Single().Installed, "must not be offered as an update");
            await manager.CurrentUpdater.ExecuteUpdates(offered);
            manager.CurrentModManager.Refresh();
            manager.CurrentModManager.LoadSWRSToysSetting();
            manager.AskToEnableNewMods(offered);

            Assert.HasCount(1, messages);
            Assert.AreEqual("OLD", game.Read("modules/TrialMode/TrialMode-0.5.13.dll"));
            Assert.AreEqual("[Module]\r\n;TrialMode-0.5.13=modules/TrialMode/TrialMode-0.5.13.dll\r\nTrialMode=modules/TrialMode/TrialMode-0.6.1.dll\r\n", game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        public async Task AskToEnableNewMods_NothingWasInstalled_DoesNotAsk()
        {
            var messages = new List<string>();
            var manager = await CreateUpdateManager(messages, MessageBoxResult.Yes);

            manager.AskToEnableNewMods(new List<UpdateFileInfoModel> { new UpdateFileInfoModel { Name = "Cancelled", FileName = "Cancelled.dll" } });

            Assert.IsEmpty(messages);
        }

        [TestMethod]
        public async Task UpdateManager_OneModFails_UpdatesTheOthersAndNamesTheFailedOne()
        {
            AddInstalledMod();
            game.AddMod("Broken");
            game.AddMod("Empty");
            var source = Source("Broken", ("github", server.Url + "missing.zip"));
            source.Modules.AddRange(Source("Empty").Modules);
            source.Modules.AddRange(Source("M", ("github", server.Add("a.zip", LoopbackServer.Zip(("M/M.dll", "NEW"))))).Modules);
            var messages = new List<string>();
            var manager = await CreateUpdateManager(messages, MessageBoxResult.OK);

            var results = await manager.ExecuteUpdates(manager.CurrentUpdater.GetUpdateFileInfosFromSource(source), false, "completed");

            CollectionAssert.AreEqual(new[] { false, false, true }, results.Select(x => x.Success).ToArray());
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
            string message = messages.Single();
            Assert.Contains("Broken: ", message);
            Assert.Contains("404", message);
            Assert.Contains("Empty: ", message);
            Assert.DoesNotContain("M: ", message);
        }

        [TestMethod]
        public async Task Update_WithoutContentLength_IsInstalled()
        {
            AddInstalledMod();
            string url = server.Add("a.zip", LoopbackServer.Zip(("M/M.dll", "NEW")), contentLength: null);

            var result = await Update(("github", url));

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
        }

        [TestMethod]
        [DataRow("html")]
        [DataRow("truncated")]
        [DataRow("invalid")]
        public async Task Update_BrokenDownload_UsesTheNextLink(string kind)
        {
            AddInstalledMod();
            byte[] package = LoopbackServer.Zip(("M/M.dll", "NEW"));
            string broken =
                kind == "html" ? server.Add("a.zip", Encoding.UTF8.GetBytes("<html>please sign in</html>")) :
                kind == "truncated" ? server.Add("a.zip", package.Take(package.Length / 2).ToArray(), package.Length) :
                "not a url";

            var result = await Update(("gitee", broken), ("github", server.Add("b.zip", package)));

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
        }

        // A zip that breaks off cannot be extracted anyway, for a plain file only the size tells.
        [TestMethod]
        public async Task Update_UncompressedDownloadBreaksOff_UsesTheNextLink()
        {
            var updater = new Updater(game.Path);
            var info = new UpdateFileInfoModel
            {
                Name = "M",
                FileName = "M.dll",
                LocalFileDir = game.Combine("modules", "M"),
                DownloadLinks = new[]
                {
                    server.Add("1/M.dll", Encoding.UTF8.GetBytes("a longer file that breaks"), 100),
                    server.Add("2/M.dll", Encoding.UTF8.GetBytes("NEW"))
                }.Select(x => new SourceModuleVersionDownloadLinkModel { Url = x }).ToList()
            };

            var result = (await updater.ExecuteUpdates(new List<UpdateFileInfoModel> { info })).Single();

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Update_CancelledWhileTheServerStalls_StopsAtOnce(bool headersArrive)
        {
            AddInstalledMod();
            string stalled = server.AddStalled("a.zip", headersArrive);
            string good = server.Add("b.zip", LoopbackServer.Zip(("M/M.dll", "NEW")));
            var updater = new Updater(game.Path);
            using (var cancellation = new CancellationTokenSource())
            {
                server.RequestReceived += () => cancellation.CancelAfter(500);

                var update = updater.ExecuteUpdates(updater.GetUpdateFileInfosFromSource(Source("M", ("gitee", stalled), ("github", good))), cancellation.Token);

                Assert.AreSame(update, await Task.WhenAny(update, Task.Delay(5000)), "still waiting for the server");
                Assert.IsEmpty(await update);
            }
            CollectionAssert.AreEqual(new[] { "/a.zip" }, server.Requests.ToArray());
            Assert.AreEqual("OLD", game.Read("modules/M/M.dll"));
        }

        [TestMethod]
        [DataRow("SokuMod.dll")]
        [DataRow("z.dat")]
        public async Task Update_FileIsLocked_IsOfferedAgain(string lockedFile)
        {
            game.AddMod("SokuMod", "{\"name\":\"SokuMod\",\"main\":\"SokuMod.dll\",\"version\":\"1.0.0\"}");
            game.Write("modules/SokuMod/a.dat", "OLD");
            game.Write("modules/SokuMod/z.dat", "OLD");
            string url = server.Add("a.zip", LoopbackServer.Zip(
                ("SokuMod/a.dat", "NEW"),
                ("SokuMod/mod.json", "{\"name\":\"SokuMod\",\"main\":\"SokuMod.dll\",\"version\":\"2.0.0\"}"),
                ("SokuMod/SokuMod.dll", "NEW"),
                ("SokuMod/z.dat", "NEW")));
            var updater = new Updater(game.Path);
            var source = Source("SokuMod", ("github", url));

            using (new FileStream(game.Combine("modules/SokuMod", lockedFile), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = (await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromSource(source))).Single();
                Assert.IsFalse(result.Success);
            }

            updater.RefreshAvailable(updater.GetUpdateFileInfosFromSource(source));
            Assert.HasCount(1, updater.AvailableUpdateList);
            if (lockedFile == "SokuMod.dll") Assert.AreEqual("OLD", game.Read("modules/SokuMod/a.dat"), "nothing is replaced when the dll is in use");
        }

        [TestMethod]
        public async Task Update_ReadOnlyUserConfig_IsKeptAndReportedAsSuccess()
        {
            AddInstalledMod();
            string ini = game.Combine("modules/M/M.ini");
            File.SetAttributes(ini, FileAttributes.ReadOnly);
            string url = server.Add("a.zip", LoopbackServer.Zip(("M/M.dll", "NEW"), ("M/M.ini", "default config")));

            try
            {
                var result = await Update(("github", url));

                Assert.IsTrue(result.Success, result.Message);
                Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
                Assert.AreEqual("user config", game.Read("modules/M/M.ini"));
            }
            finally
            {
                File.SetAttributes(ini, FileAttributes.Normal);
            }
        }

        [TestMethod]
        [DataRow("ModLoaderSettings.json", "{\"modules\":")]
        [DataRow("SWRSToys.ini", null)]
        public void GetUpdateFileInfosFromSource_SettingsNotReadable_StillFindsTheMods(string fileName, string content)
        {
            AddInstalledMod();
            string file = game.Write(fileName, content ?? "[Module]\r\n");

            using (content == null ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            {
                Assert.IsTrue(new Updater(game.Path).GetUpdateFileInfosFromSource(Source("M")).Single().Installed);
            }
        }

        [TestMethod]
        public async Task Update_PackageRenamesTheDll_ModStaysVisibleAndEnabled()
        {
            game.AddMod("TrialMode", "{\"name\":\"TrialMode\",\"main\":\"TrialMode.dll\",\"version\":\"1.0.0\"}");
            game.Write("SWRSToys.ini", "[Module]\r\nTrialMode=modules/TrialMode/TrialMode.dll\r\n");
            string url = server.Add("a.zip", LoopbackServer.Zip(
                ("TrialMode/TrialMode-0.6.1.dll", "NEW"),
                ("TrialMode/mod.json", "{\"name\":\"TrialMode\",\"Main\":\"TrialMode-0.6.1.dll\",\"version\":\"2.0.0\",\"released\":\"2024-01-02T03:04:05Z\"}")));
            var source = Source("TrialMode", ("github", url));
            source.Modules.Single().RecommendedVersion.Main = "TrialMode-0.6.1.dll";
            var updater = new Updater(game.Path);

            var result = (await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromSource(source))).Single();

            Assert.IsTrue(result.Success, result.Message);
            var manager = new ModManager(game.Path);
            manager.Refresh();
            manager.LoadSWRSToysSetting();
            var mod = manager.ModInfoList.Single();
            Assert.AreEqual("2.0.0", mod.Version);
            Assert.AreEqual("NEW", File.ReadAllText(mod.FullPath));
            Assert.IsTrue(mod.Enabled);
            Assert.Contains("2024-01-02T03:04:05Z", game.Read("modules/TrialMode/mod.json"), "other fields stay as they are");
        }

        private async Task<List<UpdateResultModel>> InstallZip(Updater updater, string fileName, params (string Name, string Content)[] entries)
        {
            string path = game.Write(fileName, LoopbackServer.Zip(entries));
            return await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromZip(path));
        }

        private static void AssertInstalled(List<UpdateResultModel> results, params string[] names)
        {
            Assert.IsTrue(results.All(x => x.Success), string.Join("\n", results.Select(x => x.Message)));
            CollectionAssert.AreEqual(names, results.Select(x => x.Name).ToArray());
        }

        [TestMethod]
        [DataRow("M/mod.json", "{\"name\":\"M\",\"main\":\"M.dll\",\"version\":\"1.0\"}")]
        [DataRow("M/mod.json", "{\"name\":\"M\",\"main\":\"M.dll\",\"version\":\"1.0\",\"fileName\":\"M.dll\",\"updateWorkingDir\":\".\",\"fromLocalArchive\":true,\"compressed\":true}")]
        [DataRow("version.json", "{\"Name\":\"M\",\"FileName\":\"M.dll\",\"Version\":\"1.0\",\"UpdateWorkingDir\":\"M\"}")]
        [DataRow("version.json", "[{\"Name\":\"M\",\"FileName\":\"M.dll\",\"Version\":\"1.0\",\"UpdateWorkingDir\":\"./M\"}]")]
        public async Task InstallZip_AcceptsTheKnownManifests(string manifest, string json)
        {
            AssertInstalled(await InstallZip(new Updater(game.Path), "a.zip", (manifest, json), ("M/M.dll", "NEW")), "M");

            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
        }

        [TestMethod]
        public async Task InstallZip_UsesTheOutermostManifestThatNamesAMod()
        {
            var results = await InstallZip(new Updater(game.Path), "a.zip",
                ("M/lib/Other/mod.json", "{\"name\":\"Other\",\"main\":\"Other.dll\"}"),
                ("M/lib/Other/Other.dll", "OTHER"),
                ("conversion.json", "{\"name\":\"Wrong\"}"),
                ("version.json", "{\"version\":\"1.0\",\"main\":\"M.dll\",\"downloadLinks\":[{\"type\":\"github\",\"url\":\"http://127.0.0.1:1/x.zip\"}]}"),
                ("M/mod.json", "{\"name\":\"M\",\"main\":\"M.dll\",\"version\":\"1.0\"}"),
                ("M/M.dll", "NEW"));

            AssertInstalled(results, "M");
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
        }

        [TestMethod]
        public async Task InstallZip_TwoModsInOneArchive_InstallsBoth()
        {
            var results = await InstallZip(new Updater(game.Path), "a.zip",
                ("version.json", "[{\"Name\":\"A\",\"FileName\":\"A.dll\",\"UpdateWorkingDir\":\"A\"},{\"Name\":\"B\",\"FileName\":\"B.dll\",\"UpdateWorkingDir\":\"B\"}]"),
                ("A/A.dll", "a"), ("B/B.dll", "b"));

            AssertInstalled(results, "A", "B");
            Assert.AreEqual("a", game.Read("modules/A/A.dll"));
            Assert.AreEqual("b", game.Read("modules/B/B.dll"));
        }

        [TestMethod]
        public async Task InstallZip_WithDownloadLinks_StillDownloads()
        {
            string url = server.Add("b.zip", LoopbackServer.Zip(("M.dll", "FROM LINK")));

            var results = await InstallZip(new Updater(game.Path), "a.zip",
                ("version.json", "{\"Name\":\"M\",\"FileName\":\"M.dll\",\"Compressed\":true,\"DownloadLinks\":[{\"Type\":\"github\",\"Url\":\"" + url + "\"}]}"));

            AssertInstalled(results, "M");
            Assert.AreEqual("FROM LINK", game.Read("modules/M/M.dll"));
        }

        [TestMethod]
        public async Task InstallZip_SameArchiveNameAgain_InstallsTheNewContent()
        {
            var updater = new Updater(game.Path);
            string modJson = "{\"name\":\"M\",\"main\":\"M.dll\",\"configFiles\":[\"M.ini\"],\"updateWorkingDir\":\".\",\"fromLocalArchive\":true,\"compressed\":true,\"fileName\":\"M.dll\"}";
            await InstallZip(updater, "a.zip", ("M/mod.json", modJson), ("M/M.dll", "1"), ("M/M.ini", "x"));

            AssertInstalled(await InstallZip(updater, "a.zip", ("M/mod.json", modJson), ("M/M.dll", "2"), ("M/M.ini", "x")), "M");

            Assert.AreEqual("2", game.Read("modules/M/M.dll"));
        }

        [TestMethod]
        public async Task InstallZip_LongChineseArchiveName_IsInstalled()
        {
            string name = new string('模', 30) + ".zip";

            var results = await InstallZip(new Updater(game.Path), name, ("M/mod.json", "{\"name\":\"M\",\"main\":\"M.dll\",\"fileName\":\"M.dll\",\"updateWorkingDir\":\".\",\"fromLocalArchive\":true,\"compressed\":true}"), ("M/M.dll", "NEW"));

            AssertInstalled(results, "M");
        }

        [TestMethod]
        public void GetUpdateFileInfosFromZip_WithoutManifest_IsRejected()
        {
            string path = game.Write("a.zip", LoopbackServer.Zip(("M/M.dll", "NEW"), ("M/conversion.json", "{\"name\":\"M\"}")));

            var error = Assert.ThrowsExactly<Exception>(() => new Updater(game.Path).GetUpdateFileInfosFromZip(path));

            Assert.AreEqual("Not mod package", error.Message);
        }

        [TestMethod]
        public async Task Update_WildcardConfigFiles_KeepTheUsersFiles()
        {
            AddInstalledMod();
            game.Write("modules/M/macros/a.txt", "user");
            game.Write("modules/M/macros/common/b.txt", "user");

            var result = await UpdateWithMacros();

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
            Assert.AreEqual("user", game.Read("modules/M/macros/a.txt"));
            Assert.AreEqual("user", game.Read("modules/M/macros/common/b.txt"));
            Assert.AreEqual("default", game.Read("modules/M/macros/new.txt"));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Update_WildcardConfigFiles_WorkWithoutALocalFolder(bool installed)
        {
            if (installed) AddInstalledMod();

            var result = await UpdateWithMacros();

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("default", game.Read("modules/M/macros/a.txt"));
        }

        private async Task<UpdateResultModel> UpdateWithMacros()
        {
            string url = server.Add("a.zip", LoopbackServer.Zip(
                ("M/M.dll", "NEW"), ("M/macros/a.txt", "default"), ("M/macros/common/b.txt", "default"), ("M/macros/new.txt", "default")));
            var source = Source("M", ("github", url));
            source.Modules.Single().RecommendedVersion.ConfigFiles = new List<string> { "macros/*" };
            var updater = new Updater(game.Path);
            return (await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromSource(source))).Single();
        }

        [TestMethod]
        [DataRow("*")]
        [DataRow("*.*")]
        [DataRow("*.json")]
        public async Task Update_BroadWildcardConfigFiles_DoNotKeepTheOldMod(string pattern)
        {
            game.AddMod("M", "{\"name\":\"M\",\"main\":\"M.dll\",\"version\":\"1\"}");
            game.Write("modules/M/user.json", "user");
            string url = server.Add("a.zip", LoopbackServer.Zip(
                ("M/M.dll", "NEW"), ("M/mod.json", "{\"name\":\"M\",\"main\":\"M.dll\",\"version\":\"2\"}"), ("M/user.json", "default")));
            var source = Source("M", ("github", url));
            source.Modules.Single().RecommendedVersion.ConfigFiles = new List<string> { pattern };
            var updater = new Updater(game.Path);

            var result = (await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromSource(source))).Single();

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
            StringAssert.Contains(game.Read("modules/M/mod.json"), "\"2\"");
            Assert.AreEqual("user", game.Read("modules/M/user.json"));
        }

        [TestMethod]
        public async Task InstallZip_ReadOnlyArchive_IsInstalled()
        {
            string path = game.Write("a.zip", LoopbackServer.Zip(("mod.json", "{\"name\":\"M\",\"main\":\"M.dll\"}"), ("M.dll", "NEW")));
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                var updater = new Updater(game.Path);

                AssertInstalled(await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromZip(path)), "M");
            }
            finally { File.SetAttributes(path, FileAttributes.Normal); }
        }

        [TestMethod]
        public async Task InstallZip_AbsoluteWorkingDir_IsRejectedAndNotDeleted()
        {
            string buildFolder = game.Combine("build");
            game.Write("build/M.dll", "x");

            var results = await InstallZip(new Updater(game.Path), "a.zip",
                ("mod.json", JsonConvert.SerializeObject(new { name = "M", main = "M.dll", updateWorkingDir = buildFolder })));

            Assert.IsFalse(results.Single().Success);
            Assert.IsTrue(File.Exists(game.Combine("build/M.dll")));
            Assert.IsFalse(File.Exists(game.Combine("modules/M/M.dll")));
        }

        [TestMethod]
        public async Task InstallZip_MainFileOutsideTheMod_IsRejected()
        {
            // relative to the working dir this leads to a file that is in the package
            var results = await InstallZip(new Updater(game.Path), "a.zip",
                ("version.json", "{\"Name\":\"M\",\"FileName\":\"../../d3d9.dll\",\"UpdateWorkingDir\":\"a/b\"}"),
                ("a/b/readme.txt", "x"),
                ("d3d9.dll", "x"));

            Assert.IsFalse(results.Single().Success);
            Assert.IsFalse(File.Exists(game.Combine("d3d9.dll")));
        }

        [TestMethod]
        [DataRow("../victim")]
        [DataRow("..")]
        [DataRow("C:\\victim")]
        public void GetUpdateFileInfosFromZip_NameLeavesTheModsFolder_IsRejected(string name)
        {
            string path = game.Write("a.zip", LoopbackServer.Zip(("mod.json", JsonConvert.SerializeObject(new { name, main = "M.dll" })), ("M.dll", "x")));

            Assert.ThrowsExactly<InvalidDataException>(() => new Updater(game.Path).GetUpdateFileInfosFromZip(path));
        }

        [TestMethod]
        public async Task Update_ConfigFileOutsideTheMod_IsRejected()
        {
            AddInstalledMod();
            game.Write("secret.ini", "secret");
            string url = server.Add("a.zip", LoopbackServer.Zip(("M/M.dll", "NEW")));
            var source = Source("M", ("github", url));
            source.Modules.Single().RecommendedVersion.ConfigFiles = new List<string> { "../../secret.ini" };
            var updater = new Updater(game.Path);

            var result = (await updater.ExecuteUpdates(updater.GetUpdateFileInfosFromSource(source))).Single();

            Assert.IsFalse(result.Success);
            Assert.IsEmpty(Directory.GetFiles(Path.GetTempPath(), "secret.ini", SearchOption.AllDirectories));
        }

        [TestMethod]
        public void GetUpdateFileInfosFromSource_SkipsModulesWithUnusableNames()
        {
            var source = Source("M");
            foreach (string name in new[] { null, "", "../victim", "C:\\victim" }) source.Modules.AddRange(Source(name).Modules);

            var infos = new Updater(game.Path).GetUpdateFileInfosFromSource(source);

            CollectionAssert.AreEqual(new[] { "M" }, infos.Select(x => x.Name).ToArray());
        }

        [TestMethod]
        [DataRow("M", "../../../evil.png")]
        [DataRow("../../evil", "icon.png")]
        public async Task FetchSourceList_ImageOutsideTheCache_IsNotWritten(string name, string icon)
        {
            byte[] image = { 1, 2, 3 };
            server.Add("evil.png", image);
            server.Add("evil/icon.png", image);
            server.Add("modules/M/banner.png", image);
            server.Add("modules-snapshot.json", Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new object[]
            {
                new { name, icon },
                new { name = "M", icon = "banner.png" }
            })));
            var manager = new SourceManager(new List<SourceConfigModel> { new SourceConfigModel { Name = "S", Url = server.Url } });

            await manager.FetchSourceList();

            string[] images = Directory.GetFiles(Path.GetTempPath(), "*.png", SearchOption.AllDirectories);
            CollectionAssert.AreEqual(new[] { Path.Combine(manager.SokuModSourceTempDirPath, "S", "M", "banner.png") }, images);
        }

        [TestMethod]
        [DataRow("gitee", "b", "a")]
        [DataRow(null, "a", "b")]
        public void GetUpdateFileInfosFromSource_AcceptsMissingLinkTypes(string preferred, string first, string second)
        {
            var source = Source("M", (null, "a"), ("Gitee", "b"));
            source.PreferredDownloadLinkType = preferred;

            var links = new Updater(game.Path).GetUpdateFileInfosFromSource(source).Single().DownloadLinks;

            CollectionAssert.AreEqual(new[] { first, second }, links.Select(x => x.Url).ToArray());
        }

        [TestMethod]
        [DataRow("{\"version\":")]
        [DataRow("")]
        public void GetUpdateFileInfosFromSource_ModJsonOfTheModLoaderIsBroken_StillFindsUpdates(string modJson)
        {
            AddInstalledMod();
            game.Write("d3d9.dll", "x");
            game.Write("mod.json", modJson);
            var source = Source("SokuModLoader");
            source.Modules.AddRange(Source("M").Modules);
            var updater = new Updater(game.Path);

            updater.RefreshAvailable(updater.GetUpdateFileInfosFromSource(source));

            CollectionAssert.AreEqual(new[] { "SokuModLoader", "M" }, updater.AvailableUpdateList.Select(x => x.Name).ToArray());
        }

        // Pins the behaviour only: that the mods are scanned just once is not visible from outside.
        [TestMethod]
        public void GetUpdateFileInfosFromSource_FillsInTheLocalStateOfEveryModule()
        {
            game.AddMod("A", "{\"name\":\"A\",\"main\":\"A.dll\",\"version\":\"1.0\"}");
            game.AddMod("C", "{\"name\":\"C\",\"main\":\"C.dll\",\"version\":\"3.0\"}");
            var source = Source("A");
            source.Modules.AddRange(Source("B").Modules.Concat(Source("C").Modules).Concat(Source("SokuModLoader").Modules));

            var infos = new Updater(game.Path).GetUpdateFileInfosFromSource(source);

            CollectionAssert.AreEqual(new[] { true, false, true, false }, infos.Select(x => x.Installed).ToArray());
            CollectionAssert.AreEqual(new[] { "1.0", "", "3.0", "" }, infos.Select(x => x.LocalFileVersion).ToArray());
        }

        // Intentional: any difference in the version text is offered, including older versions.
        [TestMethod]
        [DataRow("1.0.0.0", "1.0.0.0", false)]
        [DataRow("2.0.0", "1.0.0", true)]
        [DataRow("1.0.0", "2.0.0", true)]
        [DataRow("1.0.0", "1.0.0.0", true)]
        public void RefreshAvailable_ComparesVersionsAsText(string remote, string local, bool offered)
        {
            var updater = new Updater(game.Path);

            updater.RefreshAvailable(new List<UpdateFileInfoModel>
            {
                new UpdateFileInfoModel { Name = "M", Version = remote, LocalFileVersion = local, Installed = true }
            });

            Assert.HasCount(offered ? 1 : 0, updater.AvailableUpdateList);
            Assert.IsEmpty(updater.AvailableInstallList);
        }

        [TestMethod]
        public async Task FetchSourceList_ReadsSnapshotAndCachesIcon()
        {
            server.Add("modules-snapshot.json", Encoding.UTF8.GetBytes("[{\"name\":\"M\",\"icon\":\"icon.png\",\"recommendedVersionNumber\":\"2.0.0\",\"recommendedVersion\":{\"main\":\"M.dll\"}}]"));
            server.Add("modules/M/icon.png", new byte[] { 1, 2, 3 });
            var manager = new SourceManager(new List<SourceConfigModel> { new SourceConfigModel { Name = "S", Url = server.Url } });

            await manager.FetchSourceList();

            Assert.AreEqual("M.dll", manager.SourceList.Single().Modules.Single().RecommendedVersion.Main);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, System.IO.File.ReadAllBytes(System.IO.Path.Combine(manager.SokuModSourceTempDirPath, "S", "M", "icon.png")));
        }
    }
}

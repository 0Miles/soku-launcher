using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Shared.Utils;
using SokuLauncher.Tests.Support;
using SokuLauncher.UpdateCenter;
using SokuModManager;
using SokuModManager.Models;
using SokuModManager.Models.Source;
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

        [TestMethod]
        public async Task UpdateManager_OneModFails_UpdatesTheOthersAndNamesTheFailedOne()
        {
            if (Application.Current == null) new Application();
            AddInstalledMod();
            game.AddMod("Broken");
            game.AddMod("Empty");
            var source = Source("Broken", ("github", server.Url + "missing.zip"));
            source.Modules.AddRange(Source("Empty").Modules);
            source.Modules.AddRange(Source("M", ("github", server.Add("a.zip", LoopbackServer.Zip(("M/M.dll", "NEW"))))).Modules);
            var util = new ConfigUtil();
            util.Config.Sources = new List<SourceConfigModel> { new SourceConfigModel { Name = "S", Url = server.Url } };
            var manager = new UpdateManager(util, new ModManager(game.Path));
            await manager.FetchSourceListTask;
            var messages = new List<string>();
            manager.ShowMessage = (text, button, icon) => { messages.Add(text); return MessageBoxResult.OK; };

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

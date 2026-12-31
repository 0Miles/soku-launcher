using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Tests.Support;
using SokuModManager;
using SokuModManager.Models;
using SokuModManager.Models.Source;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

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

        [KnownBug("an update whose links all fail is reported as successful")]
        public async Task Update_AllLinksFail_IsReportedAsFailure()
        {
            AddInstalledMod();

            var result = await Update(("github", server.Url + "a.zip"), ("gitee", server.Url + "b.zip"));

            Assert.AreEqual("OLD", game.Read("modules/M/M.dll"));
            Assert.IsFalse(result.Success);
        }

        [KnownBug("a response without Content-Length is never written to disk")]
        public async Task Update_WithoutContentLength_IsInstalled()
        {
            AddInstalledMod();
            string url = server.Add("a.zip", LoopbackServer.Zip(("M/M.dll", "NEW")), contentLength: false);

            var result = await Update(("github", url));

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("NEW", game.Read("modules/M/M.dll"));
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

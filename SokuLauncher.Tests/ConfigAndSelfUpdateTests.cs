using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SokuLauncher.Shared;
using SokuLauncher.Shared.Utils;
using SokuLauncher.Tests.Support;
using SokuLauncher.UpdateCenter;
using SokuModManager;
using SokuModManager.Models.Source;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class ConfigAndSelfUpdateTests
    {
        // ConfigUtil always uses the folder of the running exe, which is the test output folder here.
        private readonly string configPath = Path.Combine(Static.SelfFileDir, "SokuLauncher.json");
        private readonly string corruptBackupPath = Path.Combine(Static.SelfFileDir, "SokuLauncher.json.corrupt.bak");
        private GameDir game;

        [TestInitialize] public void Setup() { game = new GameDir(); }

        [TestCleanup]
        public void Teardown()
        {
            File.Delete(configPath);
            File.Delete(corruptBackupPath);
            game.Dispose();
        }

        [TestMethod]
        public void ReadConfig_OldFileWithoutIdsAndSources_IsKeptAndCompleted()
        {
            File.WriteAllText(configPath, JsonConvert.SerializeObject(new
            {
                SokuDirPath = game.Path,
                SokuFileName = "th123.exe",
                Language = "en",
                SokuModSettingGroups = new[] { new { Name = "Mine", EnableMods = new[] { "Giuroll" } } }
            }));

            var util = new ConfigUtil();
            util.ReadConfig();

            Assert.AreEqual(Path.GetFullPath(game.Path), Path.GetFullPath(util.SokuDirFullPath));
            Assert.AreEqual("Mine", util.Config.SokuModSettingGroups.Single().Name);
            CollectionAssert.AreEqual(new[] { "SokuCN-github", "SokuCN-gitee" }, util.Config.Sources.Select(x => x.Name).ToArray());
            string savedId = (string)JObject.Parse(File.ReadAllText(configPath))["SokuModSettingGroups"][0]["Id"];
            Assert.AreEqual(util.Config.SokuModSettingGroups.Single().Id, savedId);
        }

        [TestMethod]
        public void ReadConfig_BrokenFile_IsBackedUp()
        {
            const string broken = "{\"SokuModSettingGroups\":[{\"Name\":\"Mine\"}";
            File.WriteAllText(configPath, broken);

            Assert.Throws<JsonException>(() => new ConfigUtil().ReadConfig());

            Assert.AreEqual(broken, File.ReadAllText(corruptBackupPath));
        }

        [TestMethod]
        [DataRow("", DisplayName = "empty")]
        [DataRow("\0\0\0\0", DisplayName = "zeros after a power loss")]
        public void ReadConfig_FileWithoutContent_IsBackedUpBeforeTheAutomaticSave(string content)
        {
            string gameExe = Path.Combine(Static.SelfFileDir, "th123.exe");
            File.WriteAllText(gameExe, "game");
            File.WriteAllText(configPath, content);
            Directory.SetCurrentDirectory(Static.SelfFileDir);
            try
            {
                new ConfigUtil().ReadConfig();
            }
            finally { File.Delete(gameExe); }

            Assert.AreEqual("th123.exe", (string)JObject.Parse(File.ReadAllText(configPath))["SokuFileName"], "nothing was saved automatically");
            Assert.AreEqual(content, File.ReadAllText(corruptBackupPath));
        }

        [TestMethod]
        public void ReadConfig_ValidFile_IsNotBackedUp()
        {
            File.WriteAllText(configPath, JsonConvert.SerializeObject(new { SokuDirPath = game.Path, SokuFileName = "th123.exe" }));

            new ConfigUtil().ReadConfig();

            Assert.IsFalse(File.Exists(corruptBackupPath));
        }

        [TestMethod]
        public void SaveConfig_ReplacesTheFileAsAWhole()
        {
            File.WriteAllText(configPath, "old");
            string link = Path.Combine(Path.GetDirectoryName(configPath), "SokuLauncher.link");
            File.Delete(link);
            GameDir.HardLink(configPath, link);
            try
            {
                new ConfigUtil().SaveConfig();

                Assert.IsNotNull(JObject.Parse(File.ReadAllText(configPath))["AutoCheckForUpdates"]);
                Assert.AreEqual("old", File.ReadAllText(link));
            }
            finally { File.Delete(link); }
        }

        [TestMethod]
        public async Task GetAvailableSelfUpdateFileInfo_ReadsVersionInfoUrl()
        {
            using (var server = new LoopbackServer())
            {
                server.Add("modules-snapshot.json", Encoding.UTF8.GetBytes("[]"));
                var util = new ConfigUtil();
                util.Config.VersionInfoUrl = server.Add("version.json", Encoding.UTF8.GetBytes("[{\"Name\":\"SokuLauncher\",\"Version\":\"99.0.0.0\"}]"));
                util.Config.Sources = new List<SourceConfigModel> { new SourceConfigModel { Name = "S", Url = server.Url } };
                var manager = new UpdateManager(util, new ModManager(game.Path));
                await manager.FetchSourceListTask;

                var info = await manager.GetAvailableSelfUpdateFileInfo();

                Assert.AreEqual("99.0.0.0", info.Version);
                Assert.AreEqual(Static.SelfFileName, info.LocalFileName);
                Assert.IsTrue(info.Installed);
            }
        }
    }
}

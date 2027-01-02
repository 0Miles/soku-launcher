using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SokuLauncher.Shared;
using SokuLauncher.Shared.Utils;
using SokuLauncher.Tests.Support;
using SokuLauncher.UpdateCenter;
using SokuModManager;
using SokuModManager.Models.Mod;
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
        private readonly string backupPath = Path.Combine(Static.SelfFileDir, "SokuLauncher.json.bak");
        private GameDir game;

        [TestInitialize] public void Setup() { game = new GameDir(); }

        [TestCleanup]
        public void Teardown()
        {
            File.Delete(configPath);
            File.Delete(corruptBackupPath);
            File.Delete(backupPath);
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
            CollectionAssert.AreEqual(new[] { "https://soku-cn.latte.today", "https://gitee.com/soku-cn/main-source/raw/main/" }, util.Config.Sources.Select(x => x.Url).ToArray());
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

        // "enable_f62=off, delay=3"
        private static string Show(IEnumerable<IniSettingModel> settings)
        {
            return string.Join(", ", settings.Select(x => $"{x.Key}={x.Value}"));
        }

        private string WriteConfigWithMixedCaseIniSettings()
        {
            object Setting(string key, string value) => new { FileName = "giuroll.ini", Section = "S", Key = key, Value = value, Enabled = true };
            string json = JsonConvert.SerializeObject(new
            {
                SokuDirPath = game.Path,
                SokuFileName = "th123.exe",
                SokuModSettingGroups = new[]
                {
                    new
                    {
                        Id = "1",
                        IniSettingsOverride = new Dictionary<string, object[]>
                        {
                            ["Giuroll"] = new[] { Setting("ENABLE_F62", "on"), Setting("delay", "3") },
                            ["giuroll"] = new[] { Setting("enable_f62", "off") },
                            ["SokuLobbiesMod"] = new[] { Setting("k", "v") },
                            ["Empty"] = null
                        }
                    }
                }
            });
            File.WriteAllText(configPath, json);
            return json;
        }

        private static void AssertMerged(ConfigUtil util)
        {
            var settings = util.Config.SokuModSettingGroups.Single().IniSettingsOverride;
            CollectionAssert.AreEquivalent(new[] { "giuroll", "sokulobbiesmod", "empty" }, settings.Keys);
            Assert.AreEqual("enable_f62=off, delay=3", Show(settings["giuroll"]));
            Assert.AreEqual("k=v", Show(settings["sokulobbiesmod"]));
        }

        [TestMethod]
        public void ReadConfig_MixedCaseIniSettings_AreMergedOnceAndBackedUp()
        {
            string original = WriteConfigWithMixedCaseIniSettings();

            var util = new ConfigUtil();
            util.ReadConfig();
            AssertMerged(util);
            Assert.AreEqual(original, File.ReadAllText(backupPath));

            string saved = File.ReadAllText(configPath);
            Assert.AreNotEqual(original, saved);
            File.Delete(backupPath);
            var second = new ConfigUtil();
            second.ReadConfig();
            AssertMerged(second);
            Assert.IsFalse(File.Exists(backupPath), "merged again");
            Assert.AreEqual(saved, File.ReadAllText(configPath));
        }

        [TestMethod]
        public void ReadConfig_MixedCaseIniSettings_KeepsTheFirstBackup()
        {
            WriteConfigWithMixedCaseIniSettings();
            File.WriteAllText(backupPath, "first");

            var util = new ConfigUtil();
            util.ReadConfig();

            AssertMerged(util);
            Assert.AreEqual("first", File.ReadAllText(backupPath));
        }

        [TestMethod]
        [DataRow(false, DisplayName = "file cannot be replaced")]
        [DataRow(true, DisplayName = "neither backup nor log.txt can be written")]
        public void ReadConfig_MixedCaseIniSettings_AreUsedWhenTheyCannotBeSaved(bool noBackup)
        {
            string original = WriteConfigWithMixedCaseIniSettings();
            Directory.CreateDirectory(game.Combine("log.txt"));
            if (noBackup)
            {
                Directory.CreateDirectory(backupPath);
                Directory.SetCurrentDirectory(game.Path);
            }

            var util = new ConfigUtil();
            try
            {
                using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read)) util.ReadConfig();
            }
            finally { if (noBackup) Directory.Delete(backupPath); }

            AssertMerged(util);
            Assert.AreEqual(original, File.ReadAllText(configPath));
        }

        [TestMethod]
        public void ReadConfig_RemovesLeftoverSokuModLoaderFromSettingGroups()
        {
            File.WriteAllText(configPath, JsonConvert.SerializeObject(new
            {
                SokuDirPath = game.Path,
                SokuFileName = "th123.exe",
                SokuModSettingGroups = new[]
                {
                    new { Id = "1", EnableMods = new[] { "Giuroll", "SokuModLoader", "SokuModLoader" }, DisableMods = new[] { "SokuModLoader", "Autopunch" } },
                    new { Id = "2", EnableMods = (string[])null, DisableMods = (string[])null }
                }
            }));

            new ConfigUtil().ReadConfig();

            var saved = JObject.Parse(File.ReadAllText(configPath))["SokuModSettingGroups"][0];
            Assert.AreEqual("Giuroll", string.Join(", ", saved["EnableMods"]));
            Assert.AreEqual("Autopunch", string.Join(", ", saved["DisableMods"]));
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
        public void ReadConfig_ReplacesOnlyTheDeadSourceUrl()
        {
            const string dead = "https://soku-cn.gitee.io/main-source/";
            File.WriteAllText(configPath, JsonConvert.SerializeObject(new
            {
                SokuDirPath = game.Path,
                SokuFileName = "th123.exe",
                Language = "zh-Hans",
                Sources = new[]
                {
                    new { Name = "Renamed", Url = dead, PreferredDownloadLinkType = "github" },
                    new { Name = "Mine", Url = dead + "fork/", PreferredDownloadLinkType = "gitee" },
                    new { Name = "Empty", Url = (string)null, PreferredDownloadLinkType = "gitee" }
                }
            }));

            var util = new ConfigUtil();
            util.ReadConfig();

            CollectionAssert.AreEqual(
                new[] { "Renamed https://gitee.com/soku-cn/main-source/raw/main/ github", $"Mine {dead}fork/ gitee", "Empty  gitee" },
                util.Config.Sources.Select(x => $"{x.Name} {x.Url} {x.PreferredDownloadLinkType}").ToArray());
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

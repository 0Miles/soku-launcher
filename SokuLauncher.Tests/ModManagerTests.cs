using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Tests.Support;
using SokuModManager;
using SokuModManager.Models.Mod;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class ModManagerTests
    {
        private GameDir game;

        [TestInitialize] public void Setup() { game = new GameDir(); }
        [TestCleanup] public void Teardown() { game.Dispose(); }

        private ModManager Load()
        {
            var manager = new ModManager(game.Path);
            manager.Refresh();
            manager.LoadSWRSToysSetting();
            return manager;
        }

        [TestMethod]
        public void LoadSWRSToysIni_ReadsEnabledStateOnlyFromModuleSection()
        {
            foreach (var name in new[] { "On", "Off", "Commented", "Other", "Unlisted" }) game.AddMod(name);
            game.Write("SWRSToys.ini", string.Join("\r\n",
                "[MODULE]",
                "On=modules/On/On.dll",
                ";Off=modules/Off/Off.dll",
                "Commented = modules/Commented/Commented.dll ; note",
                "Missing=modules/Missing/Missing.dll",
                "[Other]",
                "Other=modules/Other/Other.dll"));

            var enabled = Load().ModInfoList.Where(x => x.Enabled).Select(x => x.Name).ToList();

            CollectionAssert.AreEquivalent(new[] { "On", "Commented" }, enabled);
        }

        [TestMethod]
        public void ApplyModSettingGroup_TogglesModsAndKeepsUnmentionedOnes()
        {
            foreach (var name in new[] { "A", "B", "C" }) game.AddMod(name);
            game.Write("SWRSToys.ini", "[Module]\r\nB=modules/B/B.dll\r\nC=modules/C/C.dll\r\n");

            Load().ApplyModSettingGroup(new ModSettingGroupModel
            {
                EnableMods = new List<string> { "a" },
                DisableMods = new List<string> { "B" }
            });

            Assert.AreEqual("[Module]\r\nA=modules/A/A.dll\r\n;B=modules/B/B.dll\r\nC=modules/C/C.dll\r\n", game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        public void Save_OrdersByPriorityDescendingAndUpdatesModLoaderSettings()
        {
            foreach (var name in new[] { "A", "B", "C" }) game.AddMod(name);
            game.Write("ModLoaderSettings.json",
                "{\"modules\":{\"modules/A/A.dll\":{\"enabled\":true},\"modules/B/B.dll\":{\"enabled\":false,\"priority\":5},\"modules/C/C.dll\":{\"enabled\":true,\"priority\":-1}}}");

            Load().SaveSWRSToysIni();

            Assert.AreEqual("[Module]\r\n;B=modules/B/B.dll\r\nA=modules/A/A.dll\r\nC=modules/C/C.dll\r\n", game.Read("SWRSToys.ini"));
            Assert.AreEqual(
                "{\"modules\":{\"modules/A/A.dll\":{\"enabled\":true},\"modules/B/B.dll\":{\"enabled\":false,\"priority\":5},\"modules/C/C.dll\":{\"enabled\":true,\"priority\":-1}}}",
                game.Read("ModLoaderSettings.json"));
        }

        [TestMethod]
        [DataRow("1.2.3", "1.2.3.0")]
        [DataRow("v2.0-beta4", "2.0.4.0")]
        [DataRow("1.2.3.4.5\n", "1.2.3.4")]
        [DataRow("unknown", "0.0.0.0")]
        [DataRow(null, "0.0.0.0")]
        public void GetVersion_ParsesVersionTxt(string content, string expected)
        {
            game.AddMod("M");
            if (content != null) game.Write("modules/M/M.version.txt", content);

            Assert.AreEqual(expected, ModManager.GetVersionFromDllFileOrVersionTxt(game.Combine("modules", "M", "M.dll")).ToString());
        }

        [TestMethod]
        public void ExecuteDelete_RemovesOnlyTheModFolder()
        {
            game.AddMod("A");
            game.AddMod("B");
            var manager = Load();

            manager.AddModToBeDeleted("A");
            manager.ExecuteDelete();

            Assert.IsFalse(Directory.Exists(game.Combine("modules", "A")));
            Assert.IsTrue(File.Exists(game.Combine("modules", "B", "B.dll")));
            Assert.IsEmpty(manager.ToBeDeletedDirList);
        }

        [KnownBug("deleting a mod whose dll sits in the game folder deletes the game folder")]
        public void ExecuteDelete_NeverDeletesTheGameFolder()
        {
            game.Write("foo.dll", "x");
            game.Write("SWRSToys.ini", "[Module]\r\nfoo=foo.dll\r\n");
            var manager = Load();
            Directory.SetCurrentDirectory(TestEnvironment.SuiteRoot);

            // How the fix refuses (skip or throw) is left open; the game must survive.
            try
            {
                manager.AddModToBeDeleted("foo");
                manager.ExecuteDelete();
            }
            catch (Exception) { }

            Assert.IsTrue(File.Exists(game.Combine("th123.exe")), "th123.exe was deleted");
        }

        [KnownBug("one malformed mod.json aborts Refresh and the next save drops the mods after it")]
        public void MalformedModJson_DoesNotDropOtherModsOnSave()
        {
            game.AddMod("AAA");
            game.AddMod("Bad", "{ broken");
            game.AddMod("ZZZ");
            game.Write("SWRSToys.ini", "[Module]\r\nAAA=modules/AAA/AAA.dll\r\nZZZ=modules/ZZZ/ZZZ.dll\r\n");

            var manager = new ModManager(game.Path);
            // Same shape as MainWindow's constructor: one try around both calls, then the user launches a group.
            try
            {
                manager.Refresh();
                manager.LoadSWRSToysSetting();
            }
            catch (Newtonsoft.Json.JsonException) { }
            manager.ApplyModSettingGroup(new ModSettingGroupModel { EnableMods = new List<string>() });

            StringAssert.Contains(game.Read("SWRSToys.ini"), "ZZZ=modules/ZZZ/ZZZ.dll");
        }

        [TestMethod]
        public void IniOverride_LowerCaseKeyIsApplied()
        {
            Assert.AreEqual("[S]\r\nk=new\r\n", ApplyIniOverride("giuroll"));
        }

        [KnownBug("IniSettingsOverride is looked up with a lower-cased name, so a mixed-case key is ignored")]
        public void IniOverride_MixedCaseKeyIsApplied()
        {
            Assert.AreEqual("[S]\r\nk=new\r\n", ApplyIniOverride("Giuroll"));
        }

        private string ApplyIniOverride(string overrideKey)
        {
            game.AddMod("Giuroll");
            game.Write("modules/Giuroll/giuroll.ini", "[S]\r\nk=old\r\n");
            Load().ApplyModSettingGroup(new ModSettingGroupModel
            {
                EnableMods = new List<string> { "Giuroll" },
                IniSettingsOverride = new Dictionary<string, List<IniSettingModel>>
                {
                    [overrideKey] = new List<IniSettingModel>
                    {
                        new IniSettingModel { FileName = "giuroll.ini", Section = "S", Key = "k", Value = "new", Enabled = true }
                    }
                }
            });
            return game.Read("modules/Giuroll/giuroll.ini");
        }
    }
}

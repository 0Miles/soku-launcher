using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Tests.Support;
using SokuModManager;
using SokuModManager.Models.Mod;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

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

            Assert.AreEqual("[Module]\r\n;B=modules/B/B.dll\r\nC=modules/C/C.dll\r\nA=modules/A/A.dll\r\n", game.Read("SWRSToys.ini"));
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
        public void Save_ReplacesTheFilesAsAWhole()
        {
            game.AddMod("A");
            string ini = GameDir.HardLink(game.Write("SWRSToys.ini", "old ini"), game.Combine("ini.link"));
            string json = GameDir.HardLink(game.Write("ModLoaderSettings.json", "{}"), game.Combine("json.link"));

            Load().SaveSWRSToysIni();

            Assert.AreEqual("old ini\r\n[Module]\r\n;A=modules/A/A.dll\r\n", game.Read("SWRSToys.ini"));
            Assert.AreEqual("{\"modules\":{\"modules/A/A.dll\":{\"enabled\":false}}}", game.Read("ModLoaderSettings.json"));
            Assert.AreEqual("old ini", File.ReadAllText(ini));
            Assert.AreEqual("{}", File.ReadAllText(json));
            Assert.IsEmpty(Directory.GetFiles(game.Path, "*.tmp"));
        }

        [TestMethod]
        public void Save_FileInUse_KeepsItAndLeavesNoTemporaryFile()
        {
            game.AddMod("A");
            game.Write("SWRSToys.ini", "[Module]\r\n");
            var manager = Load();

            using (File.Open(game.Ini, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var ex = Assert.Throws<IOException>(() => manager.SaveSWRSToysIni());
                StringAssert.Contains(ex.Message, game.Ini);
            }

            Assert.AreEqual("[Module]\r\n", game.Read("SWRSToys.ini"));
            Assert.IsEmpty(Directory.GetFiles(game.Path, "*.tmp"));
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

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern int GetPrivateProfileString(string section, string key, string defaultValue, [Out] char[] buffer, int size, string file);

        private string ReadProfile(string key)
        {
            var buffer = new char[4096];
            return new string(buffer, 0, GetPrivateProfileString("Module", key, null, buffer, buffer.Length, game.Ini));
        }

        /// <summary>The paths SWRSToys loads: every key of [Module] in file order, then the value of that key.</summary>
        private string[] LoadedBySWRSToys()
        {
            return ReadProfile(null).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).Select(ReadProfile).ToArray();
        }

        [TestMethod]
        public void Save_ChangesOnlyTheLinesOfToggledMods()
        {
            foreach (var name in new[] { "A", "New", "Off", "Z" }) game.AddMod(name);
            const string ini = "; header\r\n[General]\r\nx=1\r\n[module]\r\n; my notes = important\r\nmyZ = \"modules/Z/Z.dll\" ; note\r\n"
                + "; myOff=modules/Off/Off.dll\r\nA=modules\\A\\A.dll\r\n\r\n[Other]\r\nkeep=1\r\n";
            game.Write("SWRSToys.ini", ini);
            var manager = Load();
            CollectionAssert.AreEquivalent(new[] { "A", "Z" }, manager.ModInfoList.Where(x => x.Enabled).Select(x => x.Name).ToList());

            manager.ChangeModEnabled("Off", true);
            manager.ChangeModEnabled("A", false);
            manager.SaveSWRSToysIni();

            Assert.AreEqual(ini.Replace("; myOff=", "myOff=").Replace("A=modules\\A\\A.dll\r\n", ";A=modules\\A\\A.dll\r\n;New=modules/New/New.dll\r\n"), game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        [DataRow("A=modules/A/A.dll\r\n;A=modules/A/A.dll\r\n", true, DisplayName = "commented copy after the active line")]
        [DataRow("; to turn it on write A=modules/A/A.dll\r\nA=modules/A/A.dll\r\n", true, DisplayName = "example in a comment")]
        [DataRow(";A=modules/A/A.dll\r\n;old=modules/A/A.dll\r\n", false, DisplayName = "only commented lines")]
        public void CommentedLines_NeitherSwitchTheModNorDisappear(string lines, bool enabled)
        {
            game.AddMod("A");
            game.Write("SWRSToys.ini", "[Module]\r\n" + lines);
            var manager = Load();

            Assert.AreEqual(enabled, manager.GetModInfoByModName("A").Enabled);
            manager.SaveSWRSToysIni();

            Assert.AreEqual("[Module]\r\n" + lines, game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        public void Save_SortsByPriorityAndOtherwiseKeepsTheOrderOfTheFile()
        {
            foreach (var name in new[] { "A", "B", "Z" }) game.AddMod(name);
            game.AddMod("Hi", "{\"name\":\"Hi\",\"main\":\"Hi.dll\",\"priority\":10}");
            game.Write("SWRSToys.ini", "[Module]\r\nZ=modules/Z/Z.dll\r\n; note\r\nB=modules/B/B.dll\r\nHi=modules/Hi/Hi.dll\r\nA=modules/A/A.dll\r\n");

            Load().SaveSWRSToysIni();

            Assert.AreEqual("[Module]\r\nHi=modules/Hi/Hi.dll\r\n; note\r\nZ=modules/Z/Z.dll\r\nB=modules/B/B.dll\r\nA=modules/A/A.dll\r\n", game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        public void Save_CommentInTheAnsiCodePage_StaysReadable()
        {
            byte[] comment = { (byte)';', 0xE9, 0x41 }; // not valid UTF-8
            game.Write("SWRSToys.ini", comment.Concat(Encoding.ASCII.GetBytes("\r\n[Module]\r\n")).ToArray());

            Load().SaveSWRSToysIni();

            Assert.AreEqual(Encoding.Default.GetString(comment), File.ReadLines(game.Ini).First());
        }

        [TestMethod]
        public void Save_RepeatedActiveLine_CanBeSwitchedOff()
        {
            game.AddMod("A");
            game.Write("SWRSToys.ini", "[Module]\r\nA=modules/A/A.dll\r\nA2=modules\\a\\A.dll\r\n");
            var manager = Load();

            manager.ChangeModEnabled("A", false);
            manager.SaveSWRSToysIni();

            Assert.IsEmpty(LoadedBySWRSToys());
        }

        [TestMethod]
        public void Save_MissingDll_BecomesAComment()
        {
            game.AddMod("A");
            game.Write("SWRSToys.ini", "[Module]\r\ngone=modules/Gone/Gone.dll\r\nA=modules/A/A.dll\r\n");

            Load().SaveSWRSToysIni();

            Assert.AreEqual("[Module]\r\n;gone=modules/Gone/Gone.dll\r\nA=modules/A/A.dll\r\n", game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void Save_SemicolonInThePath_IsReadBackAndNotAddedAgain(bool enabled)
        {
            game.AddMod("A;1");
            var manager = Load();
            manager.ModInfoList.Single().Enabled = enabled;
            manager.SaveSWRSToysIni();
            string saved = game.Read("SWRSToys.ini");

            manager = Load();
            Assert.AreEqual(enabled, manager.ModInfoList.Single().Enabled);
            manager.SaveSWRSToysIni();

            Assert.AreEqual(saved, game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        public void Save_KeepsDllsThatTheListDoesNotShow()
        {
            // extra.dll is not the main file of its mod.json, so it is not a mod of its own.
            game.AddMod("P", "{\"name\":\"P\",\"main\":\"P.dll\"}");
            game.Write("modules/P/extra.dll", "x");
            const string ini = "[Module]\r\nextra=modules/P/extra.dll\r\nP=modules/P/P.dll\r\n";
            game.Write("SWRSToys.ini", ini);
            const string json = "{\"modules\":{\"modules/P/extra.dll\":{\"enabled\":true},\"modules/P/P.dll\":{\"enabled\":true}}}";
            game.Write("ModLoaderSettings.json", json);

            Load().SaveSWRSToysIni();

            Assert.AreEqual(ini, game.Read("SWRSToys.ini"));
            Assert.AreEqual(json, game.Read("ModLoaderSettings.json"));
        }

        // An update can bring a mod.json that hides the old dll, which would then run next to the new one.
        [TestMethod]
        [DataRow("", "", DisplayName = "new mod")]
        [DataRow(";P=modules/P/P-2.dll\r\n", ",\"modules/P/P-2.dll\":{\"enabled\":false}", DisplayName = "was switched off")]
        public void Save_ModIsSwitchedOn_SwitchesOffTheDllsItHides(string iniLine, string jsonModule)
        {
            game.Write("modules/P/P-1.dll", "x");
            game.Write("modules/P/P-2.dll", "x");
            game.Write("modules/P/mod.json", "{\"name\":\"P\",\"main\":\"P-2.dll\"}");
            game.AddMod("Q");
            game.Write("SWRSToys.ini", "[Module]\r\nP-1=modules/P/P-1.dll\r\n" + iniLine);
            game.Write("ModLoaderSettings.json", "{\"modules\":{\"modules/P/P-1.dll\":{\"enabled\":true,\"priority\":3}" + jsonModule + "}}");
            var manager = Load();

            manager.ChangeModEnabled("Q", true);
            manager.SaveSWRSToysIni();
            Assert.Contains("\r\nP-1=modules/P/P-1.dll\r\n", game.Read("SWRSToys.ini"), "other mods do not matter");

            manager = Load();
            manager.ChangeModEnabled("P", true);
            manager.SaveSWRSToysIni();

            string ini = game.Read("SWRSToys.ini");
            Assert.Contains("\r\n;P-1=modules/P/P-1.dll\r\n", ini);
            Assert.Contains("\r\nP=modules/P/P-2.dll\r\n", ini);
            string json = game.Read("ModLoaderSettings.json");
            Assert.Contains("\"modules/P/P-1.dll\":{\"enabled\":false,\"priority\":3}", json);
        }

        [TestMethod]
        public void Save_KeepsUnknownFieldsOfModLoaderSettings()
        {
            game.AddMod("A");
            game.Write("Foo.dll", "x");
            const string json = "{\"version\":\"2024-01-02T03:04:05\",\"modules\":{\"modules\\\\A\\\\A.dll\":{\"note\":\"n\",\"enabled\":true,\"priority\":7},"
                + "\"Foo.dll\":{\"enabled\":true},\"modules/Gone/Gone.dll\":{\"enabled\":true,\"priority\":3}}}";
            game.Write("ModLoaderSettings.json", json);
            var manager = Load();

            manager.ChangeModEnabled("A", false);
            manager.SaveSWRSToysIni();

            Assert.AreEqual(json.Replace("\"n\",\"enabled\":true", "\"n\",\"enabled\":false"), game.Read("ModLoaderSettings.json"));
        }

        [TestMethod]
        public void Save_ModsWithTheSameName_AreBothLoaded()
        {
            game.AddMod("A", "{\"name\":\"X\",\"main\":\"A.dll\"}");
            game.AddMod("B", "{\"name\":\"X\",\"main\":\"B.dll\"}");
            var manager = Load();

            foreach (var mod in manager.ModInfoList) mod.Enabled = true;
            manager.SaveSWRSToysIni();

            CollectionAssert.AreEqual(new[] { "modules/A/A.dll", "modules/B/B.dll" }, LoadedBySWRSToys());
        }

        [TestMethod]
        [DataRow("utf-8", false)]
        [DataRow("utf-8", true)]
        [DataRow("utf-16", true)]
        public void Save_NonAsciiPath_IsReadableBySWRSToys(string encoding, bool bom)
        {
            const string name = "\u5916\u639b\u00e9";
            game.AddMod(name);
            game.AddMod("Off");
            var source = Encoding.GetEncoding(encoding);
            byte[] ini = source.GetBytes($"[Module]\r\n{name}=modules/{name}/{name}.dll\r\n;Off=modules/Off/Off.dll\r\n");
            game.Write("SWRSToys.ini", bom ? source.GetPreamble().Concat(ini).ToArray() : ini);

            Load().SaveSWRSToysIni();

            CollectionAssert.AreEqual(new[] { $"modules/{name}/{name}.dll" }, LoadedBySWRSToys());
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

        [TestMethod]
        [DataRow("foo.dll", DisplayName = "in the game folder")]
        [DataRow("modules/foo.dll", DisplayName = "directly in modules")]
        [DataRow("modules/../foo.dll", DisplayName = "in the game folder, written with ..")]
        [DataRow("../shared/foo.dll", DisplayName = "outside the game")]
        public void ExecuteDelete_DllWithoutItsOwnFolder_DeletesOnlyTheDll(string dll)
        {
            game.AddMod("Other");
            game.Write(dll, "x");
            string neighbour = game.Write(Path.Combine(Path.GetDirectoryName(dll), "neighbour.txt"), "x");
            game.Write("SWRSToys.ini", $"[Module]\r\nfoo={dll}\r\n");
            var manager = Load();
            Directory.SetCurrentDirectory(TestEnvironment.SuiteRoot);

            manager.AddModToBeDeleted("foo");
            manager.ExecuteDelete();

            Assert.IsFalse(File.Exists(game.Combine(dll)));
            Assert.IsTrue(File.Exists(neighbour), "a neighbouring file was deleted");
            Assert.IsTrue(File.Exists(game.Combine("th123.exe")), "th123.exe was deleted");
            Assert.IsTrue(File.Exists(game.Combine("modules", "Other", "Other.dll")), "another mod was deleted");
        }

        [TestMethod]
        [DataRow("", DisplayName = "game folder")]
        [DataRow("modules", DisplayName = "modules folder")]
        [DataRow("modules/A/..", DisplayName = "modules folder, written with ..")]
        [DataRow("th123.exe", DisplayName = "not a dll")]
        public void ExecuteDelete_RefusesPathsThatAreNotAMod(string path)
        {
            game.AddMod("A");
            var manager = Load();
            Directory.SetCurrentDirectory(TestEnvironment.SuiteRoot);
            manager.ToBeDeletedDirList.Add(game.Combine(path));

            Assert.ThrowsExactly<IOException>(() => manager.ExecuteDelete());

            Assert.IsTrue(File.Exists(game.Combine("th123.exe")), "th123.exe was deleted");
            Assert.IsTrue(File.Exists(game.Combine("modules", "A", "A.dll")), "the mod was deleted");
        }

        [TestMethod]
        public void ExecuteDelete_LockedMod_IsReportedAndKept_WhileTheOthersAreDeleted()
        {
            foreach (var name in new[] { "A", "B", "C" }) game.AddMod(name);
            game.Write("SWRSToys.ini", "[Module]\r\nA=modules/A/A.dll\r\nB=modules/B/B.dll\r\nC=modules/C/C.dll\r\n");
            var manager = Load();
            manager.AddModToBeDeleted("A");
            manager.AddModToBeDeleted("B");

            using (File.Open(game.Combine("modules", "A", "A.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var ex = Assert.ThrowsExactly<IOException>(() => manager.ExecuteDelete());
                StringAssert.Contains(ex.Message, game.Combine("modules", "A"));
            }
            manager.SaveSWRSToysIni();

            Assert.IsFalse(Directory.Exists(game.Combine("modules", "B")));
            Assert.AreEqual("[Module]\r\nA=modules/A/A.dll\r\nC=modules/C/C.dll\r\n", game.Read("SWRSToys.ini"));
            Assert.IsEmpty(manager.ToBeDeletedDirList);
        }

        [TestMethod]
        public void ExecuteDelete_DllGoneButFolderLeft_IsRemovedFromTheSettings()
        {
            game.AddMod("A");
            game.Write("modules/A/z.txt", "x");
            game.Write("SWRSToys.ini", "[Module]\r\nA=modules/A/A.dll\r\n");
            var manager = Load();
            manager.AddModToBeDeleted("A");

            using (File.Open(game.Combine("modules", "A", "z.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsExactly<IOException>(() => manager.ExecuteDelete());
            }
            manager.SaveSWRSToysIni();

            Assert.IsFalse(File.Exists(game.Combine("modules", "A", "A.dll")));
            Assert.AreEqual("[Module]\r\n", game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        public void DeletedMod_IsRemovedFromBothSettingFiles()
        {
            game.AddMod("A");
            game.AddMod("B");
            game.Write("SWRSToys.ini", "[Module]\r\nA=modules/A/A.dll\r\nB=modules/B/B.dll\r\n");
            game.Write("ModLoaderSettings.json", "{\"modules\":{\"modules/A/A.dll\":{\"enabled\":true},\"modules/B/B.dll\":{\"enabled\":true}}}");
            var manager = Load();

            manager.AddModToBeDeleted("A");
            manager.ExecuteDelete();
            manager.SaveSWRSToysIni();

            Assert.AreEqual("[Module]\r\nB=modules/B/B.dll\r\n", game.Read("SWRSToys.ini"));
            Assert.AreEqual("{\"modules\":{\"modules/B/B.dll\":{\"enabled\":true}}}", game.Read("ModLoaderSettings.json"));
        }

        [TestMethod]
        public void GetModsToBeDeleted_IncludesModsInSubfoldersIgnoringCase()
        {
            game.AddMod("Other");
            game.AddMod("PackB");
            game.Write("modules/Pack/main.dll", "x");
            game.Write("modules/Pack/sub/E1.dll", "x");
            game.Write("modules/Pack/sub/E2.dll", "x");
            game.Write("SWRSToys.ini", "[Module]\r\nE1=modules/Pack/sub/E1.dll\r\nE2=Modules/pack/Sub/E2.dll\r\n");
            var manager = Load();
            string[] Marked() => manager.GetModsToBeDeleted().Select(x => x.Name).ToArray();

            manager.AddModToBeDeleted("E1");
            CollectionAssert.AreEquivalent(new[] { "E1", "E2" }, Marked());

            manager.AddModToBeDeleted("main");
            CollectionAssert.AreEquivalent(new[] { "main", "E1", "E2" }, Marked());

            // Keeping main still deletes the subfolder that was marked on its own.
            manager.RemoveModToBeDeleted(manager.GetModInfoByModName("main").FullPath);
            CollectionAssert.AreEquivalent(new[] { "E1", "E2" }, Marked());

            // Keeping E2 has to keep every folder that contains it.
            manager.AddModToBeDeleted("main");
            manager.RemoveModToBeDeleted(manager.GetModInfoByModName("E2").FullPath);
            Assert.IsEmpty(Marked());
        }

        [TestMethod]
        public void ApplyModSettingGroup_KeepsWhatAnotherModManagerSaved()
        {
            game.AddMod("A");
            game.AddMod("B");
            game.Write("SWRSToys.ini", "[Module]\r\nA=modules/A/A.dll\r\nB=modules/B/B.dll\r\n");
            var mainWindow = Load();
            var configWindow = Load();
            configWindow.ChangeModEnabled("B", false);
            configWindow.SaveSWRSToysIni();

            mainWindow.ApplyModSettingGroup(new ModSettingGroupModel());

            Assert.AreEqual("[Module]\r\nA=modules/A/A.dll\r\n;B=modules/B/B.dll\r\n", game.Read("SWRSToys.ini"));
        }

        private const string TwoModsIni = "[Module]\r\nA=modules/A/A.dll\r\nB=modules/B/B.dll\r\n";
        private const string TwoModsJson = "{\"modules\":{\"modules/A/A.dll\":{\"enabled\":true},\"modules/B/B.dll\":{\"enabled\":true}}}";

        [TestMethod]
        [DataRow("SWRSToys.ini", null)]
        [DataRow("ModLoaderSettings.json", TwoModsJson)]
        public void ApplyModSettingGroup_SettingFileLocked_WritesNothing(string lockedFile, string json)
        {
            game.AddMod("A");
            game.AddMod("B");
            game.Write("modules/A/a.ini", "[S]\r\nk=old\r\n");
            game.Write("SWRSToys.ini", TwoModsIni);
            if (json != null) game.Write("ModLoaderSettings.json", json);
            var manager = Load();

            using (File.Open(game.Combine(lockedFile), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var ex = Assert.Throws<IOException>(() => manager.ApplyModSettingGroup(new ModSettingGroupModel
                {
                    EnableMods = new List<string> { "A" },
                    IniSettingsOverride = new Dictionary<string, List<IniSettingModel>>
                    {
                        ["a"] = new List<IniSettingModel> { new IniSettingModel { FileName = "a.ini", Section = "S", Key = "k", Value = "new", Enabled = true } }
                    }
                }));
                StringAssert.Contains(ex.Message, lockedFile);
            }

            Assert.AreEqual(TwoModsIni, game.Read("SWRSToys.ini"));
            Assert.AreEqual("[S]\r\nk=old\r\n", game.Read("modules/A/a.ini"));
            if (json != null) Assert.AreEqual(json, game.Read("ModLoaderSettings.json"));
        }

        [TestMethod]
        [DataRow("{ broken", DisplayName = "broken")]
        [DataRow("", DisplayName = "empty")]
        public void UnusableModLoaderSettings_IsReportedAndNothingIsSaved(string json)
        {
            game.AddMod("A");
            game.AddMod("B");
            game.Write("SWRSToys.ini", TwoModsIni);
            game.Write("ModLoaderSettings.json", json);
            var manager = new ModManager(game.Path);
            manager.Refresh();

            var ex = Assert.Throws<IOException>(() => manager.LoadSWRSToysSetting());
            StringAssert.Contains(ex.Message, game.Combine("ModLoaderSettings.json"));
            Assert.Throws<IOException>(() => manager.ApplyModSettingGroup(new ModSettingGroupModel()));
            // Every mod looks disabled now, so saving would switch them all off.
            Assert.IsFalse(manager.IsLoaded);
            Assert.Throws<InvalidOperationException>(() => manager.SaveSWRSToysIni());

            Assert.AreEqual(TwoModsIni, game.Read("SWRSToys.ini"));
            Assert.AreEqual(json, game.Read("ModLoaderSettings.json"));

            game.Write("ModLoaderSettings.json", TwoModsJson);
            manager.ApplyModSettingGroup(new ModSettingGroupModel { DisableMods = new List<string> { "B" } });
            Assert.AreEqual("[Module]\r\nA=modules/A/A.dll\r\n;B=modules/B/B.dll\r\n", game.Read("SWRSToys.ini"));
        }

        private ModManager LoadTwoModsNamedX(bool aEnabled, bool bEnabled)
        {
            game.AddMod("A", "{\"name\":\"X\",\"main\":\"A.dll\"}");
            game.AddMod("B", "{\"name\":\"X\",\"main\":\"B.dll\"}");
            game.Write("SWRSToys.ini", $"[Module]\r\n{(aEnabled ? "" : ";")}A=modules/A/A.dll\r\n{(bEnabled ? "" : ";")}B=modules/B/B.dll\r\n");
            return Load();
        }

        [TestMethod]
        public void ChangeModEnabledByFullPath_SwitchesOnlyThatCopy()
        {
            var manager = LoadTwoModsNamedX(true, false);

            manager.ChangeModEnabledByFullPath(game.Combine("modules", "A", "A.dll"), false);
            manager.ChangeModEnabledByFullPath(game.Combine("modules", "B", "B.dll"), true);
            manager.SaveSWRSToysIni();

            CollectionAssert.AreEqual(new[] { "modules/B/B.dll" }, LoadedBySWRSToys());
        }

        [TestMethod]
        [DataRow(false, true, "X", null, "modules/B/B.dll", DisplayName = "enable: the copy in use stays")]
        [DataRow(false, false, "X", null, "modules/A/A.dll", DisplayName = "enable: only the first copy")]
        [DataRow(true, true, null, "x", "", DisplayName = "disable: every copy")]
        [DataRow(false, true, "X", "X", "", DisplayName = "enable and disable: disable wins")]
        public void ApplyModSettingGroup_ModsWithTheSameName(bool aEnabled, bool bEnabled, string enable, string disable, string expected)
        {
            LoadTwoModsNamedX(aEnabled, bEnabled).ApplyModSettingGroup(new ModSettingGroupModel
            {
                EnableMods = enable == null ? null : new List<string> { enable },
                DisableMods = disable == null ? null : new List<string> { disable }
            });

            Assert.AreEqual(expected, string.Join(",", LoadedBySWRSToys()));
        }

        [TestMethod]
        [DataRow("{ broken", DisplayName = "broken")]
        [DataRow("", DisplayName = "empty")]
        [DataRow("null", DisplayName = "null")]
        [DataRow("{\"name\":\"Other name\"}", DisplayName = "no main")]
        [DataRow("{\"name\":null,\"main\":\"Bad.dll\"}", DisplayName = "name is null")]
        [DataRow("{\"name\":\"Bad\",\"main\":\"Bad.dll\",\"icon\":\"a|b\"}", DisplayName = "invalid icon path")]
        public void UnusableModJson_ModIsListedByItsDllAndTheOthersWork(string modJson)
        {
            game.AddMod("AAA");
            game.AddMod("Bad", modJson);
            game.AddMod("ZZZ");
            game.Write("SWRSToys.ini", "[Module]\r\nAAA=modules/AAA/AAA.dll\r\nBad=modules/Bad/Bad.dll\r\n");
            var manager = new ModManager(game.Path);

            manager.ApplyModSettingGroup(new ModSettingGroupModel { EnableMods = new List<string> { "ZZZ" } });

            CollectionAssert.AreEqual(new[] { "AAA", "Bad", "ZZZ" }, manager.ModInfoList.Select(x => x.Name).ToList());
            Assert.AreEqual("[Module]\r\nAAA=modules/AAA/AAA.dll\r\nBad=modules/Bad/Bad.dll\r\nZZZ=modules/ZZZ/ZZZ.dll\r\n", game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        [DataRow("modules/A", DisplayName = "in its own folder")]
        [DataRow("extra", DisplayName = "outside modules")]
        public void ModThatCannotBeRead_IsSkippedAndStaysEnabled(string dir)
        {
            game.Write(dir + "/A.dll", "x");
            game.AddMod("Z");
            string ini = $"[Module]\r\nA={dir}/A.dll\r\nZ=modules/Z/Z.dll\r\n";
            game.Write("SWRSToys.ini", ini);

            using (File.Open(game.Write(dir + "/A.version.txt", "1.0"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var manager = Load();
                CollectionAssert.AreEqual(new[] { "Z" }, manager.ModInfoList.Select(x => x.Name).ToList());
                manager.SaveSWRSToysIni();
            }

            Assert.AreEqual(ini, game.Read("SWRSToys.ini"));
        }

        [TestMethod]
        public void ModJsonWithoutItsMainDll_IsNotTakenForAnotherDll()
        {
            game.Write("modules/X/helper.dll", "x");
            game.Write("modules/X/mod.json", "{\"name\":\"X\",\"main\":\"X.dll\"}");

            Assert.IsEmpty(Load().ModInfoList);
        }

        [TestMethod]
        [DataRow("5", DisplayName = "not an object")]
        [DataRow("{\"enabled\":\"?\"}", DisplayName = "enabled is not a boolean")]
        [DataRow("{\"enabled\":false,\"priority\":99999999999}", DisplayName = "priority out of range")]
        [DataRow("{\"enabled\":false,\"priority\":\"high\"}", DisplayName = "priority is not a number")]
        public void UnusableModLoaderSettingsEntry_DoesNotAffectTheOthers(string entry)
        {
            game.AddMod("A");
            game.AddMod("Z");
            game.Write("ModLoaderSettings.json", "{\"modules\":{\"modules/A/A.dll\":" + entry + ",\"modules/Z/Z.dll\":{\"enabled\":true,\"priority\":3}}}");

            var manager = Load();

            Assert.IsFalse(manager.GetModInfoByModName("A").Enabled);
            Assert.IsNull(manager.GetModInfoByModName("A").Priority);
            Assert.IsTrue(manager.GetModInfoByModName("Z").Enabled);
            Assert.AreEqual(3, manager.GetModInfoByModName("Z").Priority);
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

using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Shared;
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
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace SokuLauncher.Tests
{
    // A self-update that gets as far as starting the new launcher ends the test process.
    // Tests that use UpdateManager therefore only offer packages without the exe.
    [TestClass]
    public class SelfUpdateTests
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
            Static.StartupArgs = null;
            server.Dispose();
            game.Dispose();
        }

        private static string StagingFile(string name)
        {
            return Path.Combine(Path.GetTempPath(), "SokuModUpdate", "SokuLauncher", name);
        }

        private async Task<UpdateManager> CreateUpdateManager()
        {
            // LanguageService reads the resources of the application
            if (Application.Current == null) new Application();
            server.Add("modules-snapshot.json", Encoding.UTF8.GetBytes("[]"));
            var util = new ConfigUtil();
            util.Config.VersionInfoUrl = server.Url + "version.json";
            util.Config.Sources = new List<SourceConfigModel> { new SourceConfigModel { Name = "S", Url = server.Url } };
            var manager = new UpdateManager(util, new ModManager(game.Path)) { ShowMessage = (text, button, icon) => MessageBoxResult.OK };
            await manager.FetchSourceListTask;
            return manager;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

        private static string[] ParseArguments(string arguments)
        {
            IntPtr argv = CommandLineToArgvW("x.exe " + arguments, out int count);
            return Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))).ToArray();
        }

        [TestMethod]
        [DataRow("-s", "0f8fad5b-d9cb-469f-a165-70867728950e")]
        [DataRow("-s", "My mods 我的")]
        [DataRow("", "a\"b", "a\\\"b", "C:\\dir with space\\", "C:\\dir\\", "a\\\\ b", "tab\there")]
        [DataRow]
        public async Task SelfUpdate_KeepsTheStartArguments(params string[] args)
        {
            string url = server.Add("a.zip", LoopbackServer.Zip(("readme.txt", "x")));
            server.Add("version.json", Encoding.UTF8.GetBytes(
                "[{\"Name\":\"SokuLauncher\",\"FileName\":\"SokuLauncher.exe\",\"Version\":\"99.0.0.0\",\"Compressed\":true,\"DownloadLinks\":[{\"Url\":\"" + url + "\"}]}]"));
            var manager = await CreateUpdateManager();
            Static.StartupArgs = args;

            var result = (await manager.ExecuteUpdates(new List<UpdateFileInfoModel> { await manager.GetAvailableSelfUpdateFileInfo() }, false, null)).Single();

            Assert.IsFalse(result.Success, "the package has no exe");
            Assert.AreEqual(Static.SelfFileName, File.ReadAllText(StagingFile("replace.txt")));
            CollectionAssert.AreEqual(args, ParseArguments(File.ReadAllText(StagingFile("args.txt"))));
        }
    }
}

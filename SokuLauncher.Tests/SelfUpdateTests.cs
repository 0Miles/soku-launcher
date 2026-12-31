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
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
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

        private void ServeVersionJson(string sha256, params string[] urls)
        {
            string links = string.Join(",", urls.Select(x => "{\"Url\":\"" + x + "\"}"));
            server.Add("version.json", Encoding.UTF8.GetBytes(
                "[{\"Name\":\"SokuLauncher\",\"FileName\":\"SokuLauncher.exe\",\"Version\":\"99.0.0.0\",\"Compressed\":true,"
                + (sha256 == null ? "" : "\"Sha256\":\"" + sha256 + "\",") + "\"DownloadLinks\":[" + links + "]}]"));
        }

        private static string Hash(byte[] content)
        {
            using (var sha256 = SHA256.Create()) return string.Concat(sha256.ComputeHash(content).Select(x => x.ToString("x2")));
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
            ServeVersionJson(null, server.Add("a.zip", LoopbackServer.Zip(("readme.txt", "x"))));
            var manager = await CreateUpdateManager();
            Static.StartupArgs = args;

            var result = (await manager.ExecuteUpdates(new List<UpdateFileInfoModel> { await manager.GetAvailableSelfUpdateFileInfo() }, false, null)).Single();

            Assert.IsFalse(result.Success, "the package has no exe");
            Assert.AreEqual(Static.SelfFileName, File.ReadAllText(StagingFile("replace.txt")));
            CollectionAssert.AreEqual(args, ParseArguments(File.ReadAllText(StagingFile("args.txt"))));
        }

        [TestMethod]
        [DataRow(null, "tampered", DisplayName = "no checksum, first link is used")]
        [DataRow("lower", "good", DisplayName = "checksum does not match the first link")]
        [DataRow("upper", "good", DisplayName = "checksum in capitals")]
        public async Task SelfUpdate_UsesTheFirstDownloadThatMatchesTheChecksum(string checksum, string expected)
        {
            byte[] good = LoopbackServer.Zip(("SokuLauncher.exe", "good"));
            string sha256 = checksum == null ? null : checksum == "upper" ? Hash(good).ToUpper() : Hash(good);
            ServeVersionJson(sha256, server.Add("a.zip", LoopbackServer.Zip(("SokuLauncher.exe", "tampered"))), server.Add("b.zip", good));
            var info = await (await CreateUpdateManager()).GetAvailableSelfUpdateFileInfo();

            var result = (await new Updater(game.Path).ExecuteUpdates(new List<UpdateFileInfoModel> { info }, null, x => { })).Single();

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual(expected, File.ReadAllText(StagingFile("SokuLauncher.exe")));
        }

        [TestMethod]
        public async Task SelfUpdate_NoDownloadMatchesTheChecksum_FailsAndLeavesNothing()
        {
            ServeVersionJson(Hash(new byte[0]), server.Add("a.zip", LoopbackServer.Zip(("SokuLauncher.exe", "tampered"))));
            var info = await (await CreateUpdateManager()).GetAvailableSelfUpdateFileInfo();

            var result = (await new Updater(game.Path).ExecuteUpdates(new List<UpdateFileInfoModel> { info }, null, x => { })).Single();

            Assert.IsFalse(result.Success);
            Assert.Contains("SHA-256", result.Message);
            Assert.IsFalse(File.Exists(StagingFile("SokuLauncher.exe")));
        }

        [TestMethod]
        public async Task ModNamedLikeTheLauncher_IsInstalledAsAMod()
        {
            string zip = game.Write("a.zip", LoopbackServer.Zip(
                ("SokuLauncher/version.json", "{\"Name\":\"SokuLauncher\",\"FileName\":\"x.dll\",\"IsSelfUpdate\":true}"),
                ("SokuLauncher/x.dll", "MOD")));
            var manager = await CreateUpdateManager();

            var result = (await manager.ExecuteUpdates(manager.CurrentUpdater.GetUpdateFileInfosFromZip(zip), false, null)).Single();

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("MOD", game.Read("modules/SokuLauncher/x.dll"));
        }

        [TestMethod]
        public async Task SelfUpdate_IsPreparedAfterTheMods()
        {
            // folder names ignore case, so both use the same temporary folder
            UpdateFileInfoModel Item(string name, string content) => new UpdateFileInfoModel
            {
                Name = name,
                DownloadLinks = new List<SourceModuleVersionDownloadLinkModel>
                {
                    new SourceModuleVersionDownloadLinkModel { Url = server.Add(content + "/SokuLauncher.exe", Encoding.UTF8.GetBytes(content)) }
                }
            };
            var launcher = Item("SokuLauncher", "launcher");
            launcher.IsSelfUpdate = true;

            await new Updater(game.Path).ExecuteUpdates(new List<UpdateFileInfoModel> { launcher, Item("sokulauncher", "mod") }, null, x => { });

            Assert.AreEqual("launcher", File.ReadAllText(StagingFile("SokuLauncher.exe")));
        }

        // Every process with the name of the launcher is closed, so the name must not be a real one.
        private string CreateLauncher()
        {
            return game.Write($"Launcher {Guid.NewGuid():N}.exe", "old");
        }

        private static void MustNotElevate()
        {
            Assert.Fail("asked for administrator rights");
        }

        private static void DenyWriting(string file, AccessControlModification modification)
        {
            var security = File.GetAccessControl(file);
            security.ModifyAccessRule(modification, new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.Write, AccessControlType.Deny), out _);
            File.SetAccessControl(file, security);
        }

        [TestMethod]
        public void Replace_LauncherStillRunning_IsClosedAndReplacedWithoutElevation()
        {
            string launcher = CreateLauncher();
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), launcher, true);
            using (var running = Process.Start(new ProcessStartInfo(launcher, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }))
            {
                try
                {
                    SelfUpdate.Replace(game.Write("Updater.exe", "new"), launcher, MustNotElevate);

                    Assert.IsTrue(running.HasExited);
                    Assert.AreEqual("new", File.ReadAllText(launcher));
                }
                finally
                {
                    if (!running.HasExited) running.Kill();
                    running.WaitForExit();
                }
            }
        }

        [TestMethod]
        [DataRow(FileAttributes.ReadOnly)]
        [DataRow(FileAttributes.Hidden)]
        public void Replace_ReadOnlyOrHiddenLauncher_IsReplacedWithoutElevation(FileAttributes attribute)
        {
            string launcher = CreateLauncher();
            File.SetAttributes(launcher, attribute);
            try
            {
                SelfUpdate.Replace(game.Write("Updater.exe", "new"), launcher, MustNotElevate);

                Assert.AreEqual("new", File.ReadAllText(launcher));
            }
            finally
            {
                File.SetAttributes(launcher, FileAttributes.Normal);
            }
        }

        [TestMethod]
        [DataRow(true, "new")]
        [DataRow(false, "old")]
        public void Replace_WritingIsDenied_AsksForAdministratorRights(bool accepted, string expected)
        {
            string launcher = CreateLauncher();
            string update = game.Write("Updater.exe", "new");
            DenyWriting(launcher, AccessControlModification.Add);
            int requests = 0;
            try
            {
                SelfUpdate.Replace(update, launcher, () =>
                {
                    requests++;
                    if (!accepted) throw new Win32Exception(1223);
                    DenyWriting(launcher, AccessControlModification.Remove);
                    SelfUpdate.Replace(update, launcher);
                });
            }
            finally
            {
                DenyWriting(launcher, AccessControlModification.Remove);
            }

            Assert.AreEqual(1, requests);
            Assert.AreEqual(expected, File.ReadAllText(launcher));
        }

        [TestMethod]
        public void Replace_LauncherIsInUse_FailsWithoutElevation()
        {
            string launcher = CreateLauncher();
            using (new FileStream(launcher, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsExactly<IOException>(() => SelfUpdate.Replace(game.Write("Updater.exe", "new"), launcher, MustNotElevate));
            }
        }
    }
}

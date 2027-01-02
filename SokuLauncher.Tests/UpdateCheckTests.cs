using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Shared;
using SokuLauncher.Shared.Utils;
using SokuLauncher.Tests.Support;
using SokuLauncher.UpdateCenter;
using SokuModManager;
using SokuModManager.Models.Source;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class UpdateCheckTests
    {
        private const string Snapshot = "[{\"name\":\"M\",\"recommendedVersionNumber\":\"2.0.0\",\"recommendedVersion\":{\"main\":\"M.dll\"}}]";

        private readonly List<string> messages = new List<string>();
        private GameDir game;
        private LoopbackServer server;

        [TestInitialize]
        public void Setup()
        {
            game = new GameDir();
            server = new LoopbackServer();

            // LanguageService reads the resources of the application
            if (Application.Current == null) new Application();
            Application.Current.Resources = new ResourceDictionary { Source = new Uri("/SokuLauncher.Shared;component/Resources/Languages/en.xaml", UriKind.Relative) };
        }

        [TestCleanup]
        public void Teardown()
        {
            Application.Current.Resources = null;
            server.Dispose();
            game.Dispose();
        }

        private void Serve(string path, string body)
        {
            server.Add(path, Encoding.UTF8.GetBytes(body));
        }

        private UpdateManager CreateUpdateManager()
        {
            var util = new ConfigUtil();
            util.Config.VersionInfoUrl = server.Url + "version.json";
            util.Config.Sources = new List<SourceConfigModel> { new SourceConfigModel { Name = "S", Url = server.Url } };
            var manager = new UpdateManager(util, new ModManager(game.Path))
            {
                ShowMessage = (text, button, icon) => { messages.Add(text); return MessageBoxResult.No; }
            };
            manager.CurrentSourceManager.RetryDelayMilliseconds = 0;
            return manager;
        }

        [TestMethod]
        [DataRow(null, "404")]
        [DataRow("<html>Please log in</html>", "Parsing VersionInfo failed")]
        public async Task CheckForUpdates_LauncherCheckFails_StillChecksTheMods(string versionJson, string expectedMessage)
        {
            game.AddMod("M", "{\"name\":\"M\",\"main\":\"M.dll\",\"version\":\"1.0.0\"}");
            Serve("modules-snapshot.json", Snapshot);
            if (versionJson != null) Serve("version.json", versionJson);

            var updates = await CreateUpdateManager().CheckForUpdates();

            Assert.AreEqual("M", updates?.Single().Name);
            Assert.HasCount(1, messages);
            Assert.Contains(expectedMessage, messages[0]);
        }

        // If this breaks, released launchers are never updated again, or offer the same version at every start.
        [TestMethod]
        [DataRow("99.0.0.0", true, DisplayName = "newer")]
        [DataRow(null, false, DisplayName = "same")]
        [DataRow("0.0.0.1", false, DisplayName = "older")]
        public async Task CheckForUpdates_OffersOnlyANewerLauncher(string version, bool offered)
        {
            version = version ?? UpdateManager.GetCurrentVersion(Static.SelfFileName).ToString();
            Serve("modules-snapshot.json", "[]");
            Serve("version.json", $"[{{\"Name\":\"SokuLauncher\",\"Version\":\"{version}\"}}]");

            var updates = await CreateUpdateManager().CheckForUpdates();

            Assert.AreEqual(offered ? 1 : 0, updates.Count(x => x.Name == "SokuLauncher"));
            Assert.IsEmpty(messages);
        }

        private async Task<string> CheckAndReport(UpdateManager manager, bool checkForUpdates = false)
        {
            var updates = await manager.CheckForUpdates(checkForUpdates, true);
            Assert.IsEmpty(updates);
            messages.Clear();
            manager.ReportNothingFound(updates, "Nothing to do");
            return messages.Single();
        }

        [TestMethod]
        [DataRow("[]", null)]
        [DataRow(null, "[]")]
        public async Task ReportNothingFound_EverythingChecked_SaysSo(string snapshot, string modules)
        {
            if (snapshot != null) Serve("modules-snapshot.json", snapshot);
            if (modules != null) Serve("modules.json", modules);

            Assert.AreEqual("Nothing to do", await CheckAndReport(CreateUpdateManager()));
        }

        [TestMethod]
        [DataRow(null, null, DisplayName = "source is gone")]
        [DataRow("<html>Please log in</html>", null, DisplayName = "login page instead of the source")]
        [DataRow("[{\"name\":\"M\"}]", null, DisplayName = "mod missing, retry declined")]
        [DataRow("[{\"name\":\"M\"}]", "{\"name\":\"M\",\"recommendedVersionNumber\":\"2.0.0\"}", DisplayName = "version of a mod missing")]
        public async Task ReportNothingFound_SourceNotFullyRead_SaysThatTheCheckIsIncomplete(string modules, string mod)
        {
            if (modules != null) Serve("modules.json", modules);
            if (mod != null) Serve("modules/M/mod.json", mod);

            Assert.Contains("incomplete", await CheckAndReport(CreateUpdateManager()));
        }

        [TestMethod]
        public async Task ReportNothingFound_LauncherCheckFailed_SaysThatTheCheckIsIncomplete()
        {
            Serve("modules-snapshot.json", "[]");

            Assert.Contains("incomplete", await CheckAndReport(CreateUpdateManager(), true));
        }

        [TestMethod]
        public async Task CheckForUpdates_FailedSource_IsOnlyReadAgainOnRequest()
        {
            var manager = CreateUpdateManager();

            await manager.CheckForUpdates(false, true, refetchFailedSource: true);
            Assert.HasCount(2, server.Requests, "a result of this check is not read again");

            await manager.FetchSourceListTask;
            await manager.CheckForUpdates(false, true);
            Assert.HasCount(2, server.Requests, "automatic checks must not wait for a dead source again");

            Serve("modules-snapshot.json", Snapshot);
            var updates = await manager.CheckForUpdates(false, true, refetchFailedSource: true);
            Assert.AreEqual("M", updates.Single().Name);
            Assert.HasCount(3, server.Requests);

            await manager.CheckForUpdates(false, true, refetchFailedSource: true);
            Assert.HasCount(3, server.Requests, "a source that was read is not read again");
        }

        [TestMethod]
        public async Task ReportNothingFound_CancelledCheck_SaysNothing()
        {
            Serve("modules-snapshot.json", "[]");
            var manager = CreateUpdateManager();

            var check = manager.CheckForUpdates();
            manager.CancelCheckForUpdates();
            manager.ReportNothingFound(await check, "Nothing to do");

            Assert.IsEmpty(messages);
        }
    }
}

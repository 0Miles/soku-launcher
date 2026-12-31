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
            return new UpdateManager(util, new ModManager(game.Path))
            {
                ShowMessage = (text, button, icon) => { messages.Add(text); return MessageBoxResult.No; }
            };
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
    }
}

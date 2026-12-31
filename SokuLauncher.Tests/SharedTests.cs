using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Shared.Utils;
using SokuLauncher.Tests.Support;
using SokuLauncher.UpdateCenter;
using SokuModManager;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class SharedTests
    {
        [TestMethod]
        [DataRow("zh-TW", "zh-Hant")]
        [DataRow("zh-CN", "zh-Hans")]
        [DataRow("ja-JP", "ja-JP")]
        [DataRow("fr-FR", "en")]
        public void GetLanguageCode_MapsCulture(string culture, string expected)
        {
            Assert.AreEqual(expected, ConfigUtil.GetLanguageCode(culture));
        }

        [TestMethod]
        public void FindSokuFiles_AcceptsRenamedGameExe()
        {
            using (var game = new GameDir())
            {
                game.Write("th123 (110a).exe", "x");
                game.Write("SokuLauncher.exe", "x");

                CollectionAssert.AreEquivalent(new[] { "th123.exe", "th123 (110a).exe" }, ConfigUtil.FindSokuFiles(game.Path));
            }
        }

        [TestMethod]
        public void UpdateManager_GetCurrentVersion_ReadsVersionTxt()
        {
            using (var game = new GameDir())
            {
                game.AddMod("M");
                game.Write("modules/M/M.version.txt", "1.2.3");

                Assert.AreEqual("1.2.3.0", UpdateManager.GetCurrentVersion(game.Combine("modules", "M", "M.dll")).ToString());
            }
        }

        [TestMethod]
        public void Logger_LogFileCannotBeCreated_IsNotFatal()
        {
            using (var game = new GameDir())
            {
                Directory.CreateDirectory(game.Combine("log.txt"));
                Directory.SetCurrentDirectory(game.Path);

                // Logger is set up once per AppDomain, and this one already has a log file.
                AppDomain domain = AppDomain.CreateDomain("logger", null, AppDomain.CurrentDomain.SetupInformation);
                try
                {
                    domain.DoCallBack(LogSomething);
                }
                finally { AppDomain.Unload(domain); }
            }
        }

        private static void LogSomething()
        {
            Logger.LogError("message", new Exception("x"));
        }

        [TestMethod]
        [DataRow("ja-JP")]
        [DataRow("zh-Hans")]
        [DataRow("zh-Hant")]
        public void LanguageFile_HasTheSameKeysAsEnglish(string language)
        {
            CollectionAssert.AreEquivalent(Keys("en"), Keys(language));
        }

        private static string[] Keys(string language, [CallerFilePath] string thisFile = "")
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            string path = Path.Combine(Path.GetDirectoryName(thisFile), "..", "SokuLauncher.Shared", "Resources", "Languages", language + ".xaml");
            return XDocument.Load(path).Root.Elements().Select(e => (string)e.Attribute(x + "Key")).ToArray();
        }
    }
}

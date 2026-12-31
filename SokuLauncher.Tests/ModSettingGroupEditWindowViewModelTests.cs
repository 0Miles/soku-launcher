using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.ViewModels;
using SokuModManager.Models.Mod;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class ModSettingGroupEditWindowViewModelTests
    {
        [ClassInitialize]
        public static void Setup(TestContext context)
        {
            // The view model reads its texts from the resources of the application.
            if (Application.Current == null) new Application();
        }

        [TestMethod]
        public void EditedIniSettings_AreOnlyKeptWhenTheyAreSet()
        {
            var viewModel = new ModSettingGroupEditWindowViewModel
            {
                IniSettingsOverride = new Dictionary<string, List<IniSettingModel>>
                {
                    ["giuroll"] = new List<IniSettingModel> { new IniSettingModel { Key = "k", Value = "old" } }
                }
            };

            var edited = viewModel.GetIniSettings("giuroll");
            edited[0].Value = "new";
            Assert.AreEqual("old", viewModel.GetIniSettings("giuroll").Single().Value);

            viewModel.SetIniSettings("giuroll", edited);
            Assert.AreEqual("new", viewModel.GetIniSettings("giuroll").Single().Value);
        }

        [TestMethod]
        public void IniSettings_AreFoundAgain_ForANameWithCapitalLetters()
        {
            var viewModel = new ModSettingGroupEditWindowViewModel();

            viewModel.SetIniSettings("Giuroll", new List<IniSettingModel> { new IniSettingModel { Key = "k" } });

            Assert.AreEqual("k", viewModel.GetIniSettings("Giuroll").Single().Key);
            Assert.AreEqual("giuroll", viewModel.IniSettingsOverride.Keys.Single());
        }
    }
}

using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Tests.Support;
using SokuLauncher.ViewModels;
using SokuModManager;
using SokuModManager.Models;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class ModInfoViewModelTests
    {
        private GameDir game;
        private ModManager manager;

        [TestInitialize]
        public void Setup()
        {
            game = new GameDir();
            foreach (var name in new[] { "A", "B", "C", "D" }) game.AddMod(name);
            game.Write("SWRSToys.ini", "[Module]\r\nA=modules/A/A.dll\r\nB=modules/B/B.dll\r\n");
            manager = new ModManager(game.Path);
            Read();
        }

        [TestCleanup] public void Teardown() { game.Dispose(); }

        private void Read()
        {
            manager.Refresh();
            manager.LoadSWRSToysSetting();
        }

        // "A+ Bx": A is on, B is off and marked for deletion.
        private static string Show(IEnumerable<ModInfoViewModel> list)
        {
            return string.Join(" ", list.Select(x => x.Name + (x.Enabled ? "+" : "") + (x.ToBeDeleted ? "x" : "")));
        }

        [TestMethod]
        public void RebuiltList_KeepsUnsavedChanges_AndFollowsTheFilesOtherwise()
        {
            var list = ModInfoViewModel.CreateList(manager);
            Assert.AreEqual("A+ B+ C D", Show(list));
            list[0].Enabled = false;
            list[2].Enabled = true;
            manager.AddModToBeDeleted("C");

            Directory.Delete(game.Combine("modules", "D"), true);
            game.AddMod("E");
            game.Write("SWRSToys.ini", "[Module]\r\nA=modules/A/A.dll\r\n;B=modules/B/B.dll\r\nE=modules/E/E.dll\r\n");
            for (int i = 0; i < 2; i++)
            {
                Read();
                list = ModInfoViewModel.CreateList(manager, list);
                Assert.AreEqual("A B C+x E+", Show(list));
            }
        }

        [TestMethod]
        public void RebuiltList_SavedChangesAreNoLongerPending()
        {
            var list = ModInfoViewModel.CreateList(manager);
            list[0].Enabled = false;
            list[0].MarkAsSaved();

            Assert.AreEqual("A+ B+ C D", Show(ModInfoViewModel.CreateList(manager, list)));
        }

        [TestMethod]
        public async Task UpdatedMod_IsNoLongerMarkedForDeletion()
        {
            string zip = game.Write("a.zip", LoopbackServer.Zip(("A.dll", "NEW"), ("mod.json", "{\"name\":\"A\",\"main\":\"A.dll\"}")));
            manager.AddModToBeDeleted("A");
            manager.AddModToBeDeleted("B");
            var update = new UpdateFileInfoModel
            {
                Name = "A",
                FileName = "A.dll",
                Compressed = true,
                UpdateWorkingDir = ".",
                FromLocalArchive = true,
                LocalArchiveUri = new System.Uri(zip).AbsoluteUri,
                LocalFileName = game.Combine("modules", "A", "A.dll"),
                LocalFileDir = game.Combine("modules", "A")
            };

            var result = (await new Updater(manager).ExecuteUpdates(new List<UpdateFileInfoModel> { update })).Single();
            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual("NEW", game.Read("modules/A/A.dll"));
            Read();

            Assert.AreEqual("A+ B+x C D", Show(ModInfoViewModel.CreateList(manager)));
        }

        [TestMethod]
        public void ChangeSokuDir_ForgetsTheMarksOfTheOldGame()
        {
            manager.AddModToBeDeleted("A");

            manager.ChangeSokuDir(game.Combine("other") + "\\");

            Assert.IsEmpty(manager.ToBeDeletedDirList);
        }
    }
}

using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Tests.Support;
using SokuModManager;
using System.IO;
using System.Text;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class IniFileTests
    {
        private GameDir game;

        [TestInitialize] public void Setup() { game = new GameDir(); }
        [TestCleanup] public void Teardown() { game.Dispose(); }

        [TestMethod]
        public void DisableThenEnable_ChangesOnlyTheKeyInItsSection()
        {
            const string original = "[A]\r\nk=1\r\n[B]\r\nk=2\r\n";
            string path = game.Write("a.ini", original);

            new IniFile(path).DisableKey("k", "B");
            Assert.AreEqual("[A]\r\nk=1\r\n[B]\r\n;k=2\r\n", File.ReadAllText(path));

            new IniFile(path).EnableKey("k", "B");
            Assert.AreEqual(original, File.ReadAllText(path));
        }

        [TestMethod]
        public void WriteAndRead_RoundTripsUtf8Value()
        {
            string path = game.Write("a.ini", "[S]\r\nk=old\r\n");

            new IniFile(path).Write("k", "東方", "S");

            Assert.AreEqual("東方", new IniFile(path).Read("k", "S"));
            Assert.AreEqual("[S]\r\nk=東方\r\n", File.ReadAllText(path, Encoding.UTF8));
        }

        [KnownBug("Enable/DisableKey decode the ini as UTF-8 and destroy Shift-JIS text")]
        public void DisableKey_KeepsShiftJisBytes()
        {
            var shiftJis = Encoding.GetEncoding(932);
            string path = game.Write("a.ini", shiftJis.GetBytes("; 設定ファイル\r\n[S]\r\nfoo=1\r\n"));

            new IniFile(path).DisableKey("foo", "S");

            Assert.AreEqual("; 設定ファイル\r\n[S]\r\n;foo=1\r\n", shiftJis.GetString(File.ReadAllBytes(path)));
        }

        [KnownBug("Enable/DisableKey stop at the first line that merely contains the key")]
        public void DisableKey_MatchesTheWholeKey()
        {
            string path = game.Write("a.ini", "[S]\r\nfoobar=1\r\nfoo=1\r\n");

            new IniFile(path).DisableKey("foo", "S");

            Assert.AreEqual("[S]\r\nfoobar=1\r\n;foo=1\r\n", File.ReadAllText(path));
        }
    }
}

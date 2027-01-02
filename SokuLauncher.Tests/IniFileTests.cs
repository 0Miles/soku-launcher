using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuLauncher.Tests.Support;
using SokuModManager;
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace SokuLauncher.Tests
{
    [TestClass]
    public class IniFileTests
    {
        private static readonly byte[] Utf8Bom = { 0xEF, 0xBB, 0xBF };
        private GameDir game;

        [TestInitialize] public void Setup() { game = new GameDir(); }
        [TestCleanup] public void Teardown() { game.Dispose(); }

        private string Set(string content, string key, string value, string section = "S")
        {
            string path = game.Write("a.ini", content);
            new IniFile(path).SetValue(key, value, section);
            return File.ReadAllText(path);
        }

        private string Disable(string content, string key, string section = "S")
        {
            string path = game.Write("a.ini", content);
            new IniFile(path).DisableKey(key, section);
            return File.ReadAllText(path);
        }

        [TestMethod]
        public void DisableThenSet_ChangesOnlyTheKeyInItsSection()
        {
            const string original = "[A]\r\nk=1\r\n[B]\r\nk=2\r\n";
            string path = game.Write("a.ini", original);

            new IniFile(path).DisableKey("k", "B");
            Assert.AreEqual("[A]\r\nk=1\r\n[B]\r\n;k=2\r\n", File.ReadAllText(path));

            new IniFile(path).SetValue("k", "2", "B");
            Assert.AreEqual(original, File.ReadAllText(path));
        }

        [TestMethod]
        [DataRow("[S]\nfoobar=1\nfoo=1\n", "[S]\nfoobar=1\n;foo=1\n", DisplayName = "longer key first")]
        [DataRow("[S]\n; set foo here\nfoo=1\n", "[S]\n; set foo here\n;foo=1\n", DisplayName = "comment mentions the key")]
        [DataRow("[s]\nFoo=1\n", "[s]\n;Foo=1\n", DisplayName = "other casing")]
        [DataRow("; see [S]\nfoo=0\n[S]\nfoo=1\n", "; see [S]\nfoo=0\n[S]\n;foo=1\n", DisplayName = "comment mentions the section")]
        [DataRow("[ S ] ; note\n foo = 1\n", "[ S ] ; note\n; foo = 1\n", DisplayName = "spaces and a note after the section")]
        [DataRow("[S]\nfoo=1\nfoo=2\n[T]\nfoo=3\n", "[S]\n;foo=1\n;foo=2\n[T]\nfoo=3\n", DisplayName = "repeated key")]
        [DataRow("[T]\nfoo=1\n", "[T]\nfoo=1\n", DisplayName = "section missing")]
        public void DisableKey_CommentsOutEveryLineOfTheKey(string content, string expected)
        {
            Assert.AreEqual(expected, Disable(content, "foo"));
        }

        [TestMethod]
        [DataRow("[S]\nfoobar=1\nfoo=1\n", "[S]\nfoobar=1\nfoo=9\n", DisplayName = "longer key first")]
        [DataRow("[S]\n;foobar=1\n;foo=1\n", "[S]\n;foobar=1\nfoo=9\n", DisplayName = "commented")]
        [DataRow("[S]\n; foo=1\nfoo=2\n", "[S]\n; foo=1\nfoo=9\n", DisplayName = "commented example before the key")]
        [DataRow("[S]\nmode=1 ;foo = x\n", "[S]\nmode=1 ;foo = x\nfoo=9\n", DisplayName = "note after another value")]
        [DataRow("[S]\nfoo=1\nfoo=2\n", "[S]\nfoo=9\nfoo=2\n", DisplayName = "repeated key")]
        [DataRow("[S]\n  foo = 1\n", "[S]\n  foo = 9\n", DisplayName = "spaces")]
        [DataRow("[S]\r\nk=1\r\n\r\n[T]\r\nfoo=1\r\n", "[S]\r\nk=1\r\nfoo=9\r\n\r\n[T]\r\nfoo=1\r\n", DisplayName = "new key")]
        [DataRow("[T]\nfoo=1", "[T]\nfoo=1\n[S]\nfoo=9\n", DisplayName = "new section, no final line ending")]
        [DataRow("", "[S]\r\nfoo=9\r\n", DisplayName = "empty file")]
        [DataRow("[S]\r\na=1\nfoo=2\rb=3", "[S]\r\na=1\nfoo=9\rb=3", DisplayName = "mixed line endings")]
        public void SetValue_ChangesOneLine_AlsoWhenRepeated(string content, string expected)
        {
            Assert.AreEqual(expected, Set(content, "foo", "9"));
            Assert.AreEqual(expected, Set(expected, "foo", "9"));
        }

        [TestMethod]
        [DataRow("a+b")]
        [DataRow("a(")]
        [DataRow("a.b")]
        [DataRow("a$1")]
        public void KeysAndValuesWithSpecialCharacters_AreTakenLiterally(string key)
        {
            Assert.AreEqual($"[S]\naxb=1\n;{key}=1\n", Disable($"[S]\naxb=1\n{key}=1\n", key));
            Assert.AreEqual($"[S]\n{key}=$1$&\n", Set($"[S]\n;{key}=1\n", key, "$1$&"));
        }

        [TestMethod]
        [DataRow(null, "S")]
        [DataRow(" ", "S")]
        [DataRow("a=b", "S")]
        [DataRow(";foo", "S")]
        [DataRow("[x", "S")]
        [DataRow("foo", null)]
        [DataRow("foo", "")]
        public void UnusableKeyOrSection_IsSkippedAndLogged(string key, string section)
        {
            const string content = "[S]\r\nfoo=1\r\na=b=1\r\n";
            Directory.SetCurrentDirectory(game.Path);

            Assert.AreEqual(content, Set(content, key, "2", section));
            Assert.AreEqual(content, Disable(content, key, section));

            StringAssert.Contains(game.Read("log.txt"), game.Combine("a.ini"));
        }

        [TestMethod]
        public void ShiftJisText_IsKept()
        {
            var shiftJis = Encoding.GetEncoding(932);
            string path = game.Write("a.ini", shiftJis.GetBytes("; 設定ファイル\r\n[S]\r\nfoo=1\r\n表=ソ\r\n"));

            new IniFile(path).DisableKey("foo", "S");
            Assert.AreEqual("; 設定ファイル\r\n[S]\r\n;foo=1\r\n表=ソ\r\n", shiftJis.GetString(File.ReadAllBytes(path)));

            new IniFile(path).SetValue("foo", "2", "S");
            Assert.AreEqual("; 設定ファイル\r\n[S]\r\nfoo=2\r\n表=ソ\r\n", shiftJis.GetString(File.ReadAllBytes(path)));
        }

        [TestMethod]
        public void EveryByteOutsideTheLine_IsKept()
        {
            byte[] other = Enumerable.Range(0, 256).Select(x => (byte)x).Where(x => x != '\r' && x != '\n').ToArray();
            byte[] File(string value) => Encoding.ASCII.GetBytes(";").Concat(other)
                .Concat(Encoding.ASCII.GetBytes($"\n[S]\nfoo={value}\n;")).Concat(other).ToArray();
            string path = game.Write("a.ini", File("1"));

            new IniFile(path).SetValue("foo", "2", "S");

            CollectionAssert.AreEqual(File("2"), System.IO.File.ReadAllBytes(path));
        }

        [TestMethod]
        [DataRow("utf-8")]
        [DataRow("utf-16")]
        [DataRow("utf-16BE")]
        public void NonAsciiNames_UseTheEncodingOfTheFile(string encodingName)
        {
            // Without a BOM for UTF-8, which is removed.
            var encoding = encodingName == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(encodingName);
            byte[] File(string text) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
            string path = game.Write("a.ini", File("; 說明\r\n[設定]\r\nà=1\r\nÀ=1\r\nk=1"));

            new IniFile(path).SetValue("À", "東方", "設定");
            new IniFile(path).DisableKey("k", "設定");

            CollectionAssert.AreEqual(File("; 說明\r\n[設定]\r\nà=1\r\nÀ=東方\r\n;k=1"), System.IO.File.ReadAllBytes(path));
        }

        [TestMethod]
        public void AnsiFile_NamesDifferingInASecondByte_AreDifferent()
        {
            // The second byte of a character can look like a letter: in code page 950 these are two unrelated characters.
            // The bytes are not UTF-8, so the file is read in the code page of the user, whatever that is here.
            string key = Encoding.Default.GetString(new byte[] { 0xA4, 0x41 });
            byte[] File(string value) => Encoding.ASCII.GetBytes("[S]\r\n").Concat(new byte[] { 0xA4, 0x61 })
                .Concat(Encoding.ASCII.GetBytes("=1\r\n")).Concat(new byte[] { 0xA4, 0x41 }).Concat(Encoding.ASCII.GetBytes($"={value}\r\n")).ToArray();
            string path = game.Write("a.ini", File("1"));

            new IniFile(path).SetValue(key, "2", "S");

            CollectionAssert.AreEqual(File("2"), System.IO.File.ReadAllBytes(path));
        }

        [TestMethod]
        public void SameValue_IsNotWritten_ExceptToRemoveAUtf8Bom()
        {
            var oldTime = new DateTime(2020, 1, 1);
            byte[] content = Encoding.ASCII.GetBytes("[S]\r\nk=1\r\n");

            string path = game.Write("a.ini", content);
            File.SetLastWriteTime(path, oldTime);
            new IniFile(path).SetValue("k", "1", "S");
            Assert.AreEqual(oldTime, File.GetLastWriteTime(path));

            // Windows does not find a section on the first line after a UTF-8 BOM.
            path = game.Write("bom.ini", Utf8Bom.Concat(content).ToArray());
            new IniFile(path).SetValue("k", "1", "S");
            CollectionAssert.AreEqual(content, File.ReadAllBytes(path));
        }

        [TestMethod]
        public void PathOutsideTheAnsiCodePage_IsWritten()
        {
            string path = game.Write("modules/한국 é ไทย/a.ini", "[S]\r\nk=old\r\n");

            new IniFile(path).SetValue("k", "new", "S");

            Assert.AreEqual("[S]\r\nk=new\r\n", File.ReadAllText(path));
        }

        [TestMethod]
        public void SetValue_ReplacesTheFileAsAWhole()
        {
            string link = GameDir.HardLink(game.Write("a.ini", "[S]\r\nk=old\r\n"), game.Combine("ini.link"));

            new IniFile(game.Combine("a.ini")).SetValue("k", "new", "S");

            Assert.AreEqual("[S]\r\nk=old\r\n", File.ReadAllText(link));
        }
    }
}

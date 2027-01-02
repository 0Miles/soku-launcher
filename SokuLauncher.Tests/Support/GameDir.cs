using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SokuLauncher.Tests.Support
{
    /// <summary>A throwaway game folder with its own %TEMP%. Restores the current directory on dispose.</summary>
    public sealed class GameDir : IDisposable
    {
        private readonly string root;
        private readonly string previousDir = Directory.GetCurrentDirectory();

        public string Path { get; }
        public string Ini => Combine("SWRSToys.ini");

        public GameDir()
        {
            root = System.IO.Path.Combine(TestEnvironment.SuiteRoot, Guid.NewGuid().ToString("N").Substring(0, 8));
            Path = System.IO.Path.Combine(root, "game") + "\\";
            Directory.CreateDirectory(Combine("modules"));
            File.WriteAllText(Combine("th123.exe"), "game");
            TestEnvironment.UseTemp(System.IO.Path.Combine(root, "temp"));
        }

        public string Combine(params string[] parts)
        {
            return System.IO.Path.Combine(Path, System.IO.Path.Combine(parts));
        }

        public string Write(string relativePath, string content)
        {
            return Write(relativePath, new UTF8Encoding(false).GetBytes(content));
        }

        public string Write(string relativePath, byte[] content)
        {
            string file = Combine(relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
            File.WriteAllBytes(file, content);
            return file;
        }

        public void AddMod(string name, string modJson = null, string dll = "OLD")
        {
            Write($"modules/{name}/{name}.dll", dll);
            if (modJson != null) Write($"modules/{name}/mod.json", modJson);
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr securityAttributes);

        /// <summary>
        /// Second name for the same file. It keeps the old content when the file is replaced as a whole,
        /// and changes when the file is overwritten in place, which can leave it half written.
        /// </summary>
        public static string HardLink(string file, string link)
        {
            if (!CreateHardLink(link, file, IntPtr.Zero)) throw new Win32Exception();
            return link;
        }

        public string Read(string relativePath)
        {
            return File.ReadAllText(Combine(relativePath));
        }

        public void Dispose()
        {
            Directory.SetCurrentDirectory(previousDir);
            TestEnvironment.UseTemp(System.IO.Path.Combine(TestEnvironment.SuiteRoot, "temp"));
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SokuModManager
{
    public static class AtomicFile
    {
        private const int MOVEFILE_REPLACE_EXISTING = 1;
        private const int MOVEFILE_WRITE_THROUGH = 8;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);

        // Writes a temporary file next to the target and swaps it in, so an interruption never leaves half a file.
        public static void WriteAllText(string path, string content, Encoding encoding = null)
        {
            path = Path.GetFullPath(path);
            string tempPath = path + ".tmp";
            try
            {
                encoding = encoding ?? new UTF8Encoding(false);
                byte[] preamble = encoding.GetPreamble();
                byte[] bytes = encoding.GetBytes(content);
                using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(preamble, 0, preamble.Length);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                // Not File.Replace: it moves the old file away first, so an interruption can leave no file at all.
                for (int retry = 0; !MoveFileEx(tempPath, path, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH); retry++)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (retry == 5) throw new IOException($"{path}: {new Win32Exception(error).Message}");
                    Thread.Sleep(50); // virus scanners often hold a new file for a moment
                }
            }
            catch
            {
                try { File.Delete(tempPath); } catch { }
                throw;
            }
        }
    }
}

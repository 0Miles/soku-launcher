using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SokuLauncher.UpdateCenter
{
    public static class SelfUpdate
    {
        private const int ERROR_CANCELLED = 1223;

        // Closes all running launchers and replaces the exe.
        public static void Replace(string newFilePath, string launcherPath)
        {
            Process[] launchers;
            while ((launchers = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(launcherPath))).Length > 0)
            {
                foreach (Process launcher in launchers)
                {
                    launcher.Kill();
                    launcher.WaitForExit();
                }
            }

            if (File.Exists(launcherPath))
            {
                // read-only and hidden files cannot be overwritten
                File.SetAttributes(launcherPath, FileAttributes.Normal);
            }
            File.Copy(newFilePath, launcherPath, true);
        }

        // replaceElevated is only called when this process has no right to write the file or to close a launcher.
        public static void Replace(string newFilePath, string launcherPath, Action replaceElevated)
        {
            try
            {
                Replace(newFilePath, launcherPath);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is Win32Exception)
            {
                try
                {
                    replaceElevated();
                }
                catch (Win32Exception declined) when (declined.NativeErrorCode == ERROR_CANCELLED)
                {
                    // the user did not allow it, the old launcher stays
                }
            }
        }

        // The new process splits the text into the same arguments again.
        public static string JoinArguments(IEnumerable<string> args)
        {
            return string.Join(" ", args.Select(Quote));
        }

        private static string Quote(string arg)
        {
            if (Regex.IsMatch(arg, @"^[^\s""]+\z")) return arg;

            // backslashes only have a meaning, and have to be doubled, in front of a quote
            arg = Regex.Replace(arg, @"(\\*)""", @"$1$1\""");
            arg = Regex.Replace(arg, @"(\\+)\z", "$1$1");
            return $"\"{arg}\"";
        }
    }
}

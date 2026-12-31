using System;
using System.IO;

namespace SokuModManager
{
    /// <summary>Names and paths in packages and sources are written by others and must stay in the folder they belong to.</summary>
    internal static class PathGuard
    {
        public static string ResolveInside(string baseDir, string relativePath, bool allowBaseDir = false)
        {
            string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(root, relativePath ?? "")).TrimEnd(Path.DirectorySeparatorChar);

            bool isBaseDir = string.Equals(fullPath + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase);
            if (isBaseDir ? allowBaseDir : fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return fullPath;
            }
            throw new InvalidDataException($"Unsafe path: '{relativePath}'");
        }

        public static bool IsInside(string baseDir, string relativePath)
        {
            try
            {
                ResolveInside(baseDir, relativePath);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

using SokuModManager.Models.Mod;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SokuModManager
{
    // Reads the [Module] section of SWRSToys.ini and changes only the lines of the given mods.
    internal class SWRSToysIni
    {
        public class Entry
        {
            public int LineIndex;
            public string Key;
            public string FullPath;
            public bool Enabled;
        }

        private readonly string sokuDirFullPath;
        private readonly List<string> lines; // null: removed
        private readonly int sectionStart;
        private readonly int sectionEnd;
        private readonly List<Entry> repeatedEntries;

        // One entry per DLL: its first active line, or its first commented line if none is active.
        // All other commented lines are just comments.
        public List<Entry> Entries { get; }

        public SWRSToysIni(string iniFilePath, string sokuDirFullPath)
        {
            this.sokuDirFullPath = sokuDirFullPath;
            lines = File.Exists(iniFilePath) ? Regex.Split(ReadText(iniFilePath), "\r?\n").ToList() : new List<string>();

            // Windows uses the first section with the name, wherever it is.
            sectionStart = lines.FindIndex(x => x.TrimStart().StartsWith("[Module]", StringComparison.OrdinalIgnoreCase));
            sectionEnd = sectionStart < 0 ? -1 : lines.FindIndex(sectionStart + 1, x => x.TrimStart().StartsWith("["));
            if (sectionEnd < 0) sectionEnd = lines.Count;

            var allEntries = sectionStart < 0
                ? new List<Entry>()
                : Enumerable.Range(sectionStart + 1, sectionEnd - sectionStart - 1).Select(ParseLine).Where(x => x != null).ToList();
            Entries = allEntries
                .GroupBy(x => x.FullPath, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.FirstOrDefault(entry => entry.Enabled) ?? x.First())
                .OrderBy(x => x.LineIndex)
                .ToList();
            repeatedEntries = allEntries.Where(x => x.Enabled && !Entries.Contains(x)).ToList();
        }

        private static string Uncomment(string line)
        {
            return line.TrimStart(' ', '\t', ';');
        }

        private Entry ParseLine(int lineIndex)
        {
            string[] keyAndValue = Uncomment(lines[lineIndex]).Split(new[] { '=' }, 2);
            string key = keyAndValue[0].Trim();
            if (keyAndValue.Length < 2 || key == "") return null;

            // A semicolon normally starts a comment, but it can also be part of the path.
            string fullPath = ResolvePath(keyAndValue[1]);
            if (!File.Exists(fullPath)) fullPath = ResolvePath(keyAndValue[1].Split(';')[0]);
            if (fullPath == null) return null;

            return new Entry
            {
                LineIndex = lineIndex,
                Key = key,
                FullPath = fullPath,
                Enabled = !lines[lineIndex].TrimStart().StartsWith(";")
            };
        }

        private string ResolvePath(string value)
        {
            return ModManager.ResolvePath(sokuDirFullPath, value.Trim().Trim('"', '\''));
        }

        public void Merge(List<ModInfoModel> modInfoList, Func<string, bool> isDeleted)
        {
            foreach (var entry in repeatedEntries.Concat(Entries.Where(x => isDeleted(x.FullPath))))
            {
                lines[entry.LineIndex] = null;
            }

            var switchedOnDirs = ModManager.GetSwitchedOnDirs(modInfoList, Entries.Where(x => x.Enabled).Select(x => x.FullPath));
            var entryOfMod = new Dictionary<ModInfoModel, Entry>();
            var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Entries.Where(x => lines[x.LineIndex] != null))
            {
                var modInfo = modInfoList.FirstOrDefault(x => string.Equals(x.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase));
                if (modInfo != null)
                {
                    entryOfMod[modInfo] = entry;
                }
                else if (entry.Enabled && (!File.Exists(entry.FullPath) || switchedOnDirs.Contains(Path.GetDirectoryName(entry.FullPath))))
                {
                    // SWRSToys shows a warning for each missing dll at every start.
                    lines[entry.LineIndex] = ";" + lines[entry.LineIndex];
                }
                else if (entry.Enabled)
                {
                    usedKeys.Add(entry.Key);
                }
            }

            // The mods in the file share their lines by priority, equal ones keep their order. New mods follow.
            var lineIndexes = entryOfMod.Values.Select(x => x.LineIndex).OrderBy(x => x).ToList();
            var modLines = modInfoList
                .OrderBy(x => entryOfMod.TryGetValue(x, out Entry entry) ? entry.LineIndex : int.MaxValue)
                .OrderByDescending(x => x.Priority ?? 0)
                .Select(x => GetModLine(x, entryOfMod.TryGetValue(x, out Entry entry) ? entry : null, usedKeys))
                .ToList();
            for (int i = 0; i < lineIndexes.Count; i++)
            {
                lines[lineIndexes[i]] = modLines[i];
            }

            var newLines = modLines.Skip(lineIndexes.Count).ToList();
            if (sectionStart < 0) newLines.Insert(0, "[Module]");

            int insertIndex = sectionEnd;
            while (insertIndex > 0 && string.IsNullOrWhiteSpace(lines[insertIndex - 1])) insertIndex--;
            lines.InsertRange(insertIndex, newLines);
            lines.RemoveAll(x => x == null);
        }

        private string GetModLine(ModInfoModel modInfo, Entry entry, HashSet<string> usedKeys)
        {
            string key = entry?.Key ?? Regex.Replace(modInfo.Name, @"[=;\[\]\p{Cc}]", "_");
            if (modInfo.Enabled)
            {
                // Windows returns the first value for a repeated key, so the second mod would never be loaded.
                string originalKey = key;
                for (int i = 2; !usedKeys.Add(key); i++) key = $"{originalKey}_{i}";
            }

            if (entry == null) return (modInfo.Enabled ? "" : ";") + $"{key}={modInfo.RelativePath}";

            string line = lines[entry.LineIndex];
            if (key != entry.Key) line = key + line.Substring(line.IndexOf('='));
            else if (modInfo.Enabled && !entry.Enabled) line = Uncomment(line);
            return !modInfo.Enabled && entry.Enabled ? ";" + line : line;
        }

        public void Save(string iniFilePath)
        {
            string content = string.Join(Environment.NewLine, lines);
            if (!content.EndsWith(Environment.NewLine)) content += Environment.NewLine;

            // Without a BOM Windows reads the file in the ANSI code page of the user, which only agrees with UTF-8 on ASCII.
            AtomicFile.WriteAllText(iniFilePath, content, content.All(x => x < 128) ? new UTF8Encoding(false) : Encoding.Unicode);
        }

        private static string ReadText(string iniFilePath)
        {
            byte[] bytes = File.ReadAllBytes(iniFilePath);
            Encoding encoding = new UTF8Encoding(false, true); // throws if it is not UTF-8
            try
            {
                encoding.GetCharCount(bytes);
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.Default;
            }
            using (var reader = new StreamReader(new MemoryStream(bytes), encoding)) // a BOM wins over encoding
            {
                return reader.ReadToEnd();
            }
        }
    }
}

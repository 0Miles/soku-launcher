using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SokuModManager
{
    // Edits single lines of an ini file. All other bytes stay as they are.
    public class IniFile
    {
        // Text that is not UTF-16 is kept as one character per byte, because its encoding is not known for sure.
        // Such text must not be handled with \s, Trim() or a comparison that ignores the case of non-ASCII letters.
        private static readonly Encoding Bytes = Encoding.GetEncoding(28591);
        private static readonly char[] Blanks = { ' ', '\t' };

        private readonly string iniFilePath;
        private readonly Encoding fileEncoding = Bytes;
        private readonly Encoding nameEncoding; // of the names and values in the file; null: UTF-16
        private readonly byte[] bom = new byte[0];
        private readonly List<string> lines = new List<string>(); // with their line endings
        private bool changed;

        public IniFile(string iniPath)
        {
            iniFilePath = Path.GetFullPath(iniPath);

            byte[] data = File.ReadAllBytes(iniFilePath);
            int start = 0;
            if (StartsWith(data, 0xEF, 0xBB, 0xBF))
            {
                // Windows does not find a section on the first line after this BOM, so it is removed.
                nameEncoding = new UTF8Encoding(false);
                start = 3;
                changed = true;
            }
            else if (StartsWith(data, 0xFF, 0xFE) || StartsWith(data, 0xFE, 0xFF))
            {
                fileEncoding = data[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
                bom = fileEncoding.GetPreamble();
                start = bom.Length;
            }
            else
            {
                nameEncoding = IsUtf8(data) ? new UTF8Encoding(false) : Encoding.Default;
            }

            string text = fileEncoding.GetString(data, start, data.Length - start);
            for (int lineStart = 0; lineStart < text.Length;)
            {
                int end = text.IndexOfAny(new[] { '\r', '\n' }, lineStart);
                if (end < 0) end = text.Length;
                else if (string.CompareOrdinal(text, end, "\r\n", 0, 2) == 0) end += 2;
                else end++;
                lines.Add(text.Substring(lineStart, end - lineStart));
                lineStart = end;
            }
        }

        public void SetValue(string key, string value, string section)
        {
            if (!CanBeFound(key, section)) return;
            section = Encode(section);
            key = Encode(key);
            value = Encode(value);

            if (!FindSection(section, out int sectionStart, out int sectionEnd))
            {
                InsertLine(lines.Count, $"[{section}]");
                InsertLine(lines.Count, $"{key}={value}");
            }
            else
            {
                // Windows uses the first line of a repeated key. A commented line is only used if there is no other.
                int index = FindKey(key, sectionStart, sectionEnd, false);
                if (index < 0) index = FindKey(key, sectionStart, sectionEnd, true);
                if (index < 0)
                {
                    while (sectionEnd > sectionStart && GetContent(lines[sectionEnd - 1]).Trim(Blanks) == "") sectionEnd--;
                    InsertLine(sectionEnd, $"{key}={value}");
                }
                else
                {
                    string content = GetContent(lines[index]);
                    int valueStart = content.IndexOf('=') + 1;
                    while (valueStart < content.Length && Blanks.Contains(content[valueStart])) valueStart++;
                    ReplaceLine(index, Uncomment(content.Substring(0, valueStart)) + value + GetLineEnding(lines[index]));
                }
            }
            Save();
        }

        public void DisableKey(string key, string section)
        {
            if (!CanBeFound(key, section)) return;
            section = Encode(section);
            key = Encode(key);

            if (FindSection(section, out int sectionStart, out int sectionEnd))
            {
                // Windows would use the next line of a repeated key.
                for (int i; (i = FindKey(key, sectionStart, sectionEnd, false)) >= 0; sectionStart = i + 1)
                {
                    ReplaceLine(i, ";" + lines[i]);
                }
            }
            Save();
        }

        // A key that is not found again after writing it would be added once more at every start.
        private bool CanBeFound(string key, string section)
        {
            key = key?.Trim();
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrWhiteSpace(section)
                && !key.Contains("=") && key[0] != ';' && key[0] != '[')
            {
                return true;
            }
            Logger.LogInformation($"{iniFilePath}: skipped the setting with section \"{section}\" and key \"{key}\"");
            return false;
        }

        private bool FindSection(string section, out int start, out int end)
        {
            start = lines.FindIndex(x => IsSection(x, section)) + 1;
            end = lines.FindIndex(start, x => x.TrimStart(Blanks).StartsWith("[", StringComparison.Ordinal));
            if (end < 0) end = lines.Count;
            return start > 0;
        }

        private static bool IsSection(string line, string section)
        {
            line = line.TrimStart(Blanks);
            if (!line.StartsWith("[", StringComparison.Ordinal)) return false;
            line = line.Substring(1).TrimStart(Blanks);
            return line.Length > section.Length && IsSameName(line.Substring(0, section.Length), section)
                && line.Substring(section.Length).TrimStart(Blanks).StartsWith("]", StringComparison.Ordinal);
        }

        private int FindKey(string key, int start, int end, bool commented)
        {
            return lines.FindIndex(start, end - start, line =>
            {
                int equalsIndex = line.IndexOf('=');
                return equalsIndex >= 0
                    && line.TrimStart(Blanks).StartsWith(";", StringComparison.Ordinal) == commented
                    && IsSameName(Uncomment(line.Substring(0, equalsIndex)).Trim(Blanks), key);
            });
        }

        // Windows ignores the case. In text of unknown encoding this is only safe for ASCII names,
        // because the second byte of a character can look like a letter.
        private static bool IsSameName(string a, string b)
        {
            return a == b || (a + b).All(x => x < 128) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string Uncomment(string text)
        {
            string trimmed = text.TrimStart(Blanks);
            if (!trimmed.StartsWith(";", StringComparison.Ordinal)) return text;
            return text.Substring(0, text.Length - trimmed.Length) + trimmed.Substring(1).TrimStart(Blanks);
        }

        private static string GetContent(string line)
        {
            return line.TrimEnd('\r', '\n');
        }

        private static string GetLineEnding(string line)
        {
            return line.Substring(GetContent(line).Length);
        }

        private void InsertLine(int index, string content)
        {
            string lineEnding = lines.Count > 0 ? GetLineEnding(lines[0]) : "";
            if (lineEnding == "") lineEnding = "\r\n";

            if (index > 0 && GetLineEnding(lines[index - 1]) == "") lines[index - 1] += lineEnding;
            lines.Insert(index, content + lineEnding);
            changed = true;
        }

        private void ReplaceLine(int index, string line)
        {
            changed |= lines[index] != line;
            lines[index] = line;
        }

        private void Save()
        {
            if (!changed) return;
            AtomicFile.WriteAllBytes(iniFilePath, bom.Concat(fileEncoding.GetBytes(string.Concat(lines))).ToArray());
            changed = false;
        }

        private string Encode(string text)
        {
            text = (text ?? "").Trim();
            if (nameEncoding == null) return text;

            byte[] bytes = nameEncoding.GetBytes(text);
            if (nameEncoding.GetString(bytes) != text) bytes = Encoding.UTF8.GetBytes(text);
            return Bytes.GetString(bytes);
        }

        private static bool StartsWith(byte[] data, params byte[] prefix)
        {
            return data.Take(prefix.Length).SequenceEqual(prefix);
        }

        private static bool IsUtf8(byte[] data)
        {
            try
            {
                new UTF8Encoding(false, true).GetCharCount(data);
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SokuLauncher.UpdateCenter
{
    public static class SelfUpdate
    {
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

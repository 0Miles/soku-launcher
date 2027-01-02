using Microsoft.VisualStudio.TestTools.UnitTesting;
using SokuModManager;
using System;
using System.IO;
using System.Net;

// The code under test uses the process-wide current directory and %TEMP%, so tests must not overlap.
[assembly: DoNotParallelize]

namespace SokuLauncher.Tests.Support
{
    [TestClass]
    public static class TestEnvironment
    {
        public static string SuiteRoot { get; private set; }

        [AssemblyInitialize]
        public static void Initialize(TestContext context)
        {
            SuiteRoot = Path.Combine(Path.GetTempPath(), "SokuLauncher.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(SuiteRoot);
            UseTemp(Path.Combine(SuiteRoot, "temp"));

            // Loopback requests must not go through a system proxy.
            WebRequest.DefaultWebProxy = null;

            // Logger creates log.txt in the current directory from its static constructor.
            Directory.SetCurrentDirectory(SuiteRoot);
            Logger.LogInformation("Test run started");
        }

        [AssemblyCleanup]
        public static void Cleanup()
        {
            Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
            try { Directory.Delete(SuiteRoot, true); } catch (IOException) { }
        }

        public static void UseTemp(string dir)
        {
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("TMP", dir);
            Environment.SetEnvironmentVariable("TEMP", dir);

            // Updater's constructor deletes %TEMP%\SokuModUpdate: never continue with the real %TEMP%.
            if (!Path.GetFullPath(Path.GetTempPath()).StartsWith(SuiteRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("TEMP is not isolated: " + Path.GetTempPath());
            }
        }
    }
}

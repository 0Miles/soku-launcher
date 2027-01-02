using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace SokuLauncher.Tests.Support
{
    /// <summary>
    /// The test describes the correct behaviour and is expected to fail on an assertion until the bug is fixed.
    /// It is reported as skipped while the bug exists, and turns red as soon as the assertion holds,
    /// so the fix has to change it to [TestMethod]. Any other exception is a normal failure.
    /// Set SOKU_KNOWN_BUGS=raw to run it as an ordinary test.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class KnownBugAttribute : TestMethodAttribute
    {
        private readonly string reason;

        public KnownBugAttribute(string reason, [CallerFilePath] string file = "", [CallerLineNumber] int line = -1)
            : base(file, line)
        {
            this.reason = reason;
        }

        public override async Task<TestResult[]> ExecuteAsync(ITestMethod testMethod)
        {
            TestResult[] results = await base.ExecuteAsync(testMethod);
            if (Environment.GetEnvironmentVariable("SOKU_KNOWN_BUGS") == "raw") return results;

            foreach (TestResult result in results)
            {
                if (result.Outcome == UnitTestOutcome.Passed)
                {
                    result.Outcome = UnitTestOutcome.Failed;
                    result.TestFailureException = new Exception($"Known bug no longer reproduces, change [KnownBug] to [TestMethod]: {reason}");
                }
                else if (IsAssertFailure(result.TestFailureException))
                {
                    result.Outcome = UnitTestOutcome.Inconclusive;
                    result.TestFailureException = new AssertInconclusiveException($"Known bug: {reason}");
                }
            }
            return results;
        }

        private static bool IsAssertFailure(Exception ex)
        {
            for (; ex != null; ex = ex.InnerException)
            {
                if (ex is AssertFailedException) return true;
            }
            return false;
        }
    }
}

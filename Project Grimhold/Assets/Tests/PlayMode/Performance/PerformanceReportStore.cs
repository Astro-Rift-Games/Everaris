#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Tests.PlayMode.Performance
{
    /// <summary>Writes run reports to <c>Logs/Performance</c> and reads the versioned baseline and budgets.</summary>
    internal static class PerformanceReportStore
    {
        public const string OutputDirectory = "Logs/Performance";
        public const string VersionedDirectory = "Docs/Performance";

        public static PerformanceReport CreateReport(string scenario) => new()
        {
            Scenario = scenario,
            Repetitions = 1,
            RecordedUtc = DateTime.UtcNow.ToString("o"),
            Commit = Git("rev-parse HEAD"),
            DirtyTree = Git("status --porcelain").Length > 0,
            UnityVersion = Application.unityVersion,
            Processor = SystemInfo.processorType,
            GraphicsDevice = SystemInfo.graphicsDeviceName,
            Resolution = $"{Screen.width}x{Screen.height}",
            Environment = "Editor PlayMode"
        };

        /// <summary>Saves the report and logs its path, the baseline comparison and the budget result.</summary>
        public static void Publish(PerformanceReport report)
        {
            Directory.CreateDirectory(OutputDirectory);
            string path = $"{OutputDirectory}/{report.Scenario}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json";
            File.WriteAllText(path, report.ToJson());
            string baseline = $"{VersionedDirectory}/baseline-{report.Scenario}.json";
            string comparison = File.Exists(baseline)
                ? PerformanceReportComparison.ToMarkdown(PerformanceReport.FromJson(File.ReadAllText(baseline)), report)
                : "No versioned baseline.";
            UnityEngine.Debug.Log($"[Performance] {report.Scenario}: {path}\n{comparison}");
        }

        /// <summary>Fails the benchmark when its versioned budget is exceeded or missing.</summary>
        public static void AssertBudget(PerformanceReport report)
        {
            string path = $"{VersionedDirectory}/budget-{report.Scenario}.json";
            Assert.That(File.Exists(path), Is.True, $"Missing budget: {path}");
            Assert.That(PerformanceBudget.FromJson(File.ReadAllText(path)).Evaluate(report), Is.Empty, "The performance budget was exceeded.");
        }

        private static string Git(string arguments)
        {
            using Process process = Process.Start(new ProcessStartInfo("git", arguments)
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            });
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }
    }
}
#endif

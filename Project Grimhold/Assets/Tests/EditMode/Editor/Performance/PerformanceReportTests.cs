using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Tests.PlayMode.Performance;

namespace Tests.EditMode.Performance
{
    /// <summary>TASK-409 S1: the pure half of the benchmark harness (statistics, report, comparison and budgets).</summary>
    public sealed class PerformanceReportTests
    {
        [Test]
        public void Summary_UsesNearestRankPercentiles_RegardlessOfSampleOrder()
        {
            var samples = new List<double>();
            for (int value = 100; value >= 1; value--) samples.Add(value);

            PerformanceMetric metric = PerformanceMetric.FromSamples("frame", "ms", samples);

            Assert.That(metric.Count, Is.EqualTo(100));
            Assert.That(metric.Mean, Is.EqualTo(50.5).Within(1e-9));
            Assert.That(metric.P50, Is.EqualTo(50));
            Assert.That(metric.P95, Is.EqualTo(95));
            Assert.That(metric.P99, Is.EqualTo(99));
            Assert.That(metric.Max, Is.EqualTo(100));
            Assert.That(metric.Total, Is.EqualTo(5050));
            Assert.That(samples[0], Is.EqualTo(100), "The caller's samples must not be reordered.");
        }

        [Test]
        public void Summary_WithoutSamples_IsRejected()
        {
            Assert.Throws<ArgumentException>(() => PerformanceMetric.FromSamples("frame", "ms", new List<double>()));
        }

        [Test]
        public void Report_SurvivesAJsonRoundTrip()
        {
            PerformanceReport report = Report("dense", ("frame", 8), ("gc", 120));
            report.Commit = "abc";
            report.DirtyTree = true;

            PerformanceReport read = PerformanceReport.FromJson(report.ToJson());

            Assert.That(read.Scenario, Is.EqualTo("dense"));
            Assert.That(read.Commit, Is.EqualTo("abc"));
            Assert.That(read.DirtyTree, Is.True);
            Assert.That(read.TryGetMetric("gc", out PerformanceMetric gc), Is.True);
            Assert.That(gc.P95, Is.EqualTo(120));
        }

        [Test]
        public void MedianRun_TakesTheMedianOfEachStatistic_AndKeepsTheSpread()
        {
            PerformanceReport merged = PerformanceReport.MedianOf(new[]
            {
                Report("dense", ("frame", 30)), Report("dense", ("frame", 10)), Report("dense", ("frame", 12))
            });

            Assert.That(merged.TryGetMetric("frame", out PerformanceMetric frame), Is.True);
            Assert.That(frame.P95, Is.EqualTo(12));
            Assert.That(frame.P95Min, Is.EqualTo(10));
            Assert.That(frame.P95Max, Is.EqualTo(30));
            Assert.That(merged.Repetitions, Is.EqualTo(3));
        }

        [Test]
        public void MedianRun_RejectsRunsOfDifferentScenariosOrMetrics()
        {
            Assert.Throws<ArgumentException>(() => PerformanceReport.MedianOf(new[] { Report("a", ("x", 1)), Report("b", ("x", 1)) }));
            Assert.Throws<ArgumentException>(() => PerformanceReport.MedianOf(new[] { Report("a", ("x", 1)), Report("a", ("y", 1)) }));
        }

        [Test]
        public void Comparison_ReportsTheRelativeChange_AndMetricsMissingFromEitherRun()
        {
            string table = PerformanceReportComparison.ToMarkdown(
                Report("dense", ("frame", 10), ("old", 1)), Report("dense", ("frame", 8), ("new", 1)));

            Assert.That(table, Does.Contain("| frame | ms | 10 | 8 | -20.0% |"));
            Assert.That(table, Does.Contain("| old | ms | 1 | missing | n/a |"));
            Assert.That(table, Does.Contain("| new | ms | missing | 1 | n/a |"));
        }

        [Test]
        public void Budget_FlagsExceededAndMissingMetrics_AndAcceptsTheExactLimit()
        {
            var budget = new PerformanceBudget
            {
                Scenario = "dense",
                Limits = new List<PerformanceBudgetLimit>
                {
                    new() { Metric = "frame", Statistic = PerformanceStatistic.P95, Max = 10 },
                    new() { Metric = "gc", Statistic = PerformanceStatistic.P95, Max = 5 },
                    new() { Metric = "gone", Statistic = PerformanceStatistic.Mean, Max = 5 }
                }
            };

            List<string> violations = budget.Evaluate(Report("dense", ("frame", 10), ("gc", 6)));

            Assert.That(violations.Count, Is.EqualTo(2));
            Assert.That(violations[0], Does.Contain("gc"));
            Assert.That(violations[1], Does.Contain("gone"), "A metric that stopped being measured must not pass silently.");
        }

        [Test]
        public void Budget_OfAnotherScenario_IsRejected()
        {
            var budget = new PerformanceBudget { Scenario = "other" };
            Assert.Throws<ArgumentException>(() => budget.Evaluate(Report("dense", ("frame", 1))));
        }

        private static PerformanceReport Report(string scenario, params (string name, double value)[] metrics)
        {
            var report = new PerformanceReport { Scenario = scenario, Repetitions = 1 };
            foreach ((string name, double value) in metrics)
                report.Metrics.Add(PerformanceMetric.FromSamples(name, "ms", new List<double> { value }));
            return report;
        }

        [TestCase("dense-combat")]
        [TestCase("multilayer-pursuit")]
        [TestCase("isolated-allocations")]
        [TestCase("host-client-traffic")]
        public void VersionedBudget_IsNotLooserThanItsBaselineAllows(string scenario)
        {
            PerformanceReport baseline = PerformanceReport.FromJson(File.ReadAllText($"Docs/Performance/baseline-{scenario}.json"));
            PerformanceBudget budget = PerformanceBudget.FromJson(File.ReadAllText($"Docs/Performance/budget-{scenario}.json"));

            Assert.That(baseline.Scenario, Is.EqualTo(scenario));
            Assert.That(budget.Limits, Is.Not.Empty);
            // The baseline is the state before US-108, so an improved limit is below it. 1.8 is only a loose sanity cap.
            foreach (PerformanceBudgetLimit limit in budget.Limits)
            {
                PerformanceMetric metric = baseline.Metrics.Find(candidate => candidate.Name == limit.Metric);
                // Metrics added after the baseline; the benchmark itself fails when a limited metric is not measured.
                if (metric == null) continue;
                Assert.That(limit.Max, Is.LessThanOrEqualTo(metric.Get(limit.Statistic) * 1.8), $"{limit.Metric} {limit.Statistic}");
            }
        }
    }
}

#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Tests.PlayMode.Performance
{
    /// <summary>Structured output of one benchmark scenario, comparable between runs on the same machine.</summary>
    [Serializable]
    public sealed class PerformanceReport
    {
        public string Scenario;
        public int Repetitions;
        public string RecordedUtc;
        public string Commit;
        public bool DirtyTree;
        public string UnityVersion;
        public string Processor;
        public string GraphicsDevice;
        public string Resolution;
        public string Environment;
        public List<PerformanceMetric> Metrics = new();

        public string ToJson() => JsonUtility.ToJson(this, true);

        public static PerformanceReport FromJson(string json) => JsonUtility.FromJson<PerformanceReport>(json);

        public bool TryGetMetric(string name, out PerformanceMetric metric)
        {
            metric = Metrics.Find(candidate => candidate.Name == name);
            return metric != null;
        }

        /// <summary>Merges repetitions of one scenario: the median of every statistic, plus the P95 spread.</summary>
        public static PerformanceReport MedianOf(IReadOnlyList<PerformanceReport> runs)
        {
            if (runs == null || runs.Count == 0) throw new ArgumentException("No runs to merge.", nameof(runs));
            PerformanceReport merged = FromJson(runs[0].ToJson());
            merged.Repetitions = runs.Count;
            foreach (PerformanceReport run in runs)
            {
                if (run.Scenario != merged.Scenario || run.Metrics.Count != merged.Metrics.Count)
                    throw new ArgumentException("Only repetitions of the same scenario and metrics can be merged.", nameof(runs));
            }

            foreach (PerformanceMetric target in merged.Metrics)
            {
                List<PerformanceMetric> samples = runs.Select(run => run.TryGetMetric(target.Name, out PerformanceMetric metric)
                    ? metric
                    : throw new ArgumentException($"Metric '{target.Name}' is missing from a repetition.", nameof(runs))).ToList();
                target.Count = (int)Median(samples, metric => metric.Count);
                target.Mean = Median(samples, metric => metric.Mean);
                target.P50 = Median(samples, metric => metric.P50);
                target.P95 = Median(samples, metric => metric.P95);
                target.P99 = Median(samples, metric => metric.P99);
                target.Max = Median(samples, metric => metric.Max);
                target.Total = Median(samples, metric => metric.Total);
                target.P95Min = samples.Min(metric => metric.P95Min);
                target.P95Max = samples.Max(metric => metric.P95Max);
            }

            return merged;
        }

        private static double Median(IEnumerable<PerformanceMetric> metrics, Func<PerformanceMetric, double> selector)
        {
            List<double> values = metrics.Select(selector).OrderBy(value => value).ToList();
            int middle = values.Count / 2;
            return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
        }
    }
}
#endif

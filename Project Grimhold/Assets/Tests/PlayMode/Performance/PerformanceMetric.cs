#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;

namespace Tests.PlayMode.Performance
{
    public enum PerformanceStatistic { Mean, P50, P95, P99, Max, Total }

    /// <summary>Summary of one measured quantity over a benchmark window. Percentiles use the nearest-rank method.</summary>
    [Serializable]
    public sealed class PerformanceMetric
    {
        public string Name;
        public string Unit;
        public int Count;
        public double Mean;
        public double P50;
        public double P95;
        public double P99;
        public double Max;
        public double Total;
        /// <summary>Lowest and highest P95 across the merged repetitions: the run-to-run noise of this metric.</summary>
        public double P95Min;
        public double P95Max;

        public static PerformanceMetric FromSamples(string name, string unit, IReadOnlyList<double> samples)
        {
            if (samples == null || samples.Count == 0)
                throw new ArgumentException($"Metric '{name}' has no samples.", nameof(samples));

            var sorted = new double[samples.Count];
            double total = 0;
            for (int index = 0; index < sorted.Length; index++)
            {
                sorted[index] = samples[index];
                total += samples[index];
            }

            Array.Sort(sorted);
            double p95 = Percentile(sorted, 95);
            return new PerformanceMetric
            {
                Name = name,
                Unit = unit,
                Count = sorted.Length,
                Mean = total / sorted.Length,
                P50 = Percentile(sorted, 50),
                P95 = p95,
                P99 = Percentile(sorted, 99),
                Max = sorted[^1],
                Total = total,
                P95Min = p95,
                P95Max = p95
            };
        }

        public double Get(PerformanceStatistic statistic) => statistic switch
        {
            PerformanceStatistic.Mean => Mean,
            PerformanceStatistic.P50 => P50,
            PerformanceStatistic.P95 => P95,
            PerformanceStatistic.P99 => P99,
            PerformanceStatistic.Max => Max,
            PerformanceStatistic.Total => Total,
            _ => throw new ArgumentOutOfRangeException(nameof(statistic), statistic, null)
        };

        private static double Percentile(double[] sorted, int percentile) =>
            sorted[Math.Max(0, (int)Math.Ceiling(percentile * sorted.Length / 100.0) - 1)];
    }
}
#endif

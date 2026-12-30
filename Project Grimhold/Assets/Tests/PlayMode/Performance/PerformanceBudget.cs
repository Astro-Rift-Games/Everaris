#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Tests.PlayMode.Performance
{
    [Serializable]
    public sealed class PerformanceBudgetLimit
    {
        public string Metric;
        public PerformanceStatistic Statistic;
        public double Max;
    }

    /// <summary>Regression limits of one scenario. A metric that is no longer measured is a violation, not a pass.</summary>
    [Serializable]
    public sealed class PerformanceBudget
    {
        public string Scenario;
        public List<PerformanceBudgetLimit> Limits = new();

        public static PerformanceBudget FromJson(string json) => JsonUtility.FromJson<PerformanceBudget>(json);

        public List<string> Evaluate(PerformanceReport report)
        {
            if (report.Scenario != Scenario)
                throw new ArgumentException($"Budget of '{Scenario}' cannot evaluate '{report.Scenario}'.", nameof(report));

            var violations = new List<string>();
            foreach (PerformanceBudgetLimit limit in Limits)
            {
                if (!report.TryGetMetric(limit.Metric, out PerformanceMetric metric))
                {
                    violations.Add($"{limit.Metric}: not measured.");
                    continue;
                }

                double value = metric.Get(limit.Statistic);
                if (value > limit.Max)
                    violations.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1}: {2:0.###} {3} exceeds {4:0.###}.",
                        limit.Metric, limit.Statistic, value, metric.Unit, limit.Max));
            }

            return violations;
        }
    }
}
#endif

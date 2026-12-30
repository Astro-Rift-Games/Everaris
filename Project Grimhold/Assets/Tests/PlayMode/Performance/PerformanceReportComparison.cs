#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Globalization;
using System.Text;

namespace Tests.PlayMode.Performance
{
    /// <summary>Before/after table of the P95 of every metric in two reports.</summary>
    public static class PerformanceReportComparison
    {
        public static string ToMarkdown(PerformanceReport before, PerformanceReport after)
        {
            var table = new StringBuilder("| Metric (P95) | Unit | Before | After | Change |\n| --- | --- | --- | --- | --- |\n");
            foreach (PerformanceMetric metric in before.Metrics)
            {
                bool found = after.TryGetMetric(metric.Name, out PerformanceMetric other);
                string change = !found || metric.P95 == 0
                    ? "n/a"
                    : ((other.P95 - metric.P95) / metric.P95 * 100).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%";
                AppendRow(table, metric, Format(metric.P95), found ? Format(other.P95) : "missing", change);
            }

            foreach (PerformanceMetric metric in after.Metrics)
            {
                if (!before.TryGetMetric(metric.Name, out _)) AppendRow(table, metric, "missing", Format(metric.P95), "n/a");
            }

            return table.ToString();
        }

        private static void AppendRow(StringBuilder table, PerformanceMetric metric, string before, string after, string change) =>
            table.Append($"| {metric.Name} | {metric.Unit} | {before} | {after} | {change} |\n");

        private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
#endif

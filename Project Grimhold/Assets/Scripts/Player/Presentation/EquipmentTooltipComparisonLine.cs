/// <summary>One line of the comparison block. An empty label is a note.</summary>
public readonly struct EquipmentTooltipComparisonLine
{
    public string Label { get; }
    public string Value { get; }
    public EquipmentStatTrend Trend { get; }

    public EquipmentTooltipComparisonLine(string label, string value, EquipmentStatTrend trend)
    {
        Label = label ?? string.Empty;
        Value = value ?? string.Empty;
        Trend = trend;
    }
}

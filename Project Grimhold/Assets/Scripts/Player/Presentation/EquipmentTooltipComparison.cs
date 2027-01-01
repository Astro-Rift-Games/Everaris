using System;
using System.Collections.Generic;

/// <summary>What changes when the hovered piece replaces the equipped one. Built on hover and never stored in a cell.</summary>
public sealed class EquipmentTooltipComparison
{
    public string Heading { get; }
    public IReadOnlyList<EquipmentTooltipComparisonLine> Lines { get; }

    public EquipmentTooltipComparison(string heading, IReadOnlyList<EquipmentTooltipComparisonLine> lines)
    {
        Heading = heading ?? string.Empty;
        Lines = lines ?? Array.Empty<EquipmentTooltipComparisonLine>();
    }
}

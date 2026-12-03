/// <summary>One resource of the upgrade cost (Gold or an Inventory material) against what the player owns.</summary>
public readonly struct UpgradeCostLine
{
    public string Label { get; }
    public int Required { get; }
    /// <summary>Gold owned, or the amount in the Inventory for a material (the Stash is never consumed).</summary>
    public int Owned { get; }
    public bool Affordable { get; }
    /// <summary>Extra hint, e.g. "3 en Stash, no se usan"; empty when there is nothing to add.</summary>
    public string Note { get; }

    public UpgradeCostLine(string label, int required, int owned, bool affordable, string note)
    {
        Label = label ?? string.Empty;
        Required = required;
        Owned = owned;
        Affordable = affordable;
        Note = note ?? string.Empty;
    }
}

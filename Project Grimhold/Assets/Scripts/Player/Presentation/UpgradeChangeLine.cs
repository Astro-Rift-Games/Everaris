/// <summary>One "before -> after" row of the Mejoras detail panel; <see cref="Changed"/> flags the values worth highlighting.</summary>
public readonly struct UpgradeChangeLine
{
    public string Label { get; }
    public string Current { get; }
    /// <summary>Empty when the operation has no next step (limit reached), so only the current value is shown.</summary>
    public string Projected { get; }
    public bool Changed { get; }
    public bool HasProjection => !string.IsNullOrEmpty(Projected);

    public UpgradeChangeLine(string label, string current, string projected, bool changed)
    {
        Label = label ?? string.Empty;
        Current = current ?? string.Empty;
        Projected = projected ?? string.Empty;
        Changed = changed;
    }
}

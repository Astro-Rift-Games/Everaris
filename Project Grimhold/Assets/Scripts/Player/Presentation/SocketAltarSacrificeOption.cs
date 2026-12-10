/// <summary>
/// One backpack equipment piece the player can offer as the sacrifice payment (TASK-349 S4, S7), with its instance value from
/// <see cref="NpcUpgradeRules.TryGetInstanceObjectValue"/>. It is selectable only when <see cref="SocketAltarRules.Evaluate"/>
/// accepts it for the selected target; presentation compares no thresholds itself.
/// </summary>
public readonly struct SocketAltarSacrificeOption
{
    public readonly int Slot;
    public readonly int CatalogIndex;
    public readonly string Name;
    public readonly int Value;
    public readonly bool IsSelectable;
    /// <summary>Why the piece cannot be offered; null while it can.</summary>
    public readonly string UnavailableReason;
    /// <summary>Minimum instance value the next socket asks of a sacrifice, read from the rule row of the selected target; 0 when unknown.</summary>
    public readonly int MinimumValue;

    public SocketAltarSacrificeOption(int slot, int catalogIndex, string name, int value, bool isSelectable, string unavailableReason, int minimumValue = 0)
    {
        Slot = slot;
        CatalogIndex = catalogIndex;
        Name = name;
        Value = value;
        IsSelectable = isSelectable;
        UnavailableReason = unavailableReason;
        MinimumValue = minimumValue;
    }
}

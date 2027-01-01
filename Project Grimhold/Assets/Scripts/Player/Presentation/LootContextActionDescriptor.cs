/// <summary>
/// Local presentation descriptor for one contextual inventory action.
/// </summary>
public readonly struct LootContextActionDescriptor
{
    public LootContextActionId Id { get; }
    public string Label { get; }
    public bool IsEnabled { get; }
    public ILootContextActionProvider Provider { get; }

    /// <summary>The slot an equip action targets; None for every other action.</summary>
    public EquipmentSlot EquipDestination { get; }

    /// <summary>The direct input that runs the same action, shown beside the label; null when there is none.</summary>
    public string Shortcut { get; }

    public LootContextActionDescriptor(
        LootContextActionId id,
        string label,
        bool isEnabled,
        ILootContextActionProvider provider,
        EquipmentSlot equipDestination = EquipmentSlot.None,
        string shortcut = null)
    {
        Id = id;
        Label = label;
        IsEnabled = isEnabled;
        Provider = provider;
        EquipDestination = equipDestination;
        Shortcut = shortcut;
    }

    public LootContextActionDescriptor WithShortcut(string shortcut) =>
        new(Id, Label, IsEnabled, Provider, EquipDestination, shortcut);
}

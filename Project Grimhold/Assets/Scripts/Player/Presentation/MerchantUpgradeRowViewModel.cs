using UnityEngine;

/// <summary>One upgradable item in the Mejoras list.</summary>
public readonly struct MerchantUpgradeRowViewModel
{
    /// <summary>Single-line plain-text summary (name, level, grade, sockets, "(Equipado)").</summary>
    public string Title { get; }
    public bool IsSelected { get; }
    public string Name { get; }
    /// <summary>Secondary line: armor level, weapon grade and sockets, or "Sin mejoras".</summary>
    public string Subtitle { get; }
    public bool IsEquipped { get; }
    /// <summary>True when at least one operation of the item can be confirmed right now.</summary>
    public bool IsAvailable { get; }
    public string AvailabilityLabel { get; }
    /// <summary>Catalog id of the item, the key of its icon lookup.</summary>
    public string LootId { get; }
    /// <summary>Catalog icon (<see cref="LootDefinition.Icon"/>), the only thing a slot draws; null when the item has none.</summary>
    public Sprite Icon { get; }
    public string TooltipTitle => Name;
    /// <summary>Hover text under the name: secondary line, "Equipado" and availability, one per line.</summary>
    public string TooltipBody { get; }

    public MerchantUpgradeRowViewModel(string title, bool isSelected, string name, string subtitle, bool isEquipped,
        bool isAvailable, string availabilityLabel, string lootId, Sprite icon, string tooltipBody)
    {
        Title = title;
        IsSelected = isSelected;
        Name = name ?? string.Empty;
        Subtitle = subtitle ?? string.Empty;
        IsEquipped = isEquipped;
        IsAvailable = isAvailable;
        AvailabilityLabel = availabilityLabel ?? string.Empty;
        LootId = lootId ?? string.Empty;
        Icon = icon;
        TooltipBody = tooltipBody ?? string.Empty;
    }
}

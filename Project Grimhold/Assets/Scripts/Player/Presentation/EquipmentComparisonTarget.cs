/// <summary>The slot a hovered piece is compared with, and what equipping it there would also involve.</summary>
public readonly struct EquipmentComparisonTarget
{
    public EquipmentSlot Slot { get; }

    /// <summary>The off-hand piece a two-handed weapon would also displace.</summary>
    public EquipmentSlot AlsoDisplaced { get; }

    /// <summary>The two-handed weapon that keeps the off hand unavailable.</summary>
    public EquipmentSlot BlockedBy { get; }

    public EquipmentComparisonTarget(EquipmentSlot slot, EquipmentSlot alsoDisplaced = EquipmentSlot.None,
        EquipmentSlot blockedBy = EquipmentSlot.None)
    {
        Slot = slot;
        AlsoDisplaced = alsoDisplaced;
        BlockedBy = blockedBy;
    }
}

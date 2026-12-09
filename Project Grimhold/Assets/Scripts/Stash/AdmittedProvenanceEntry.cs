using System;

/// <summary>
/// One stack of loot a participant carried into a Raid, with the provenance it was admitted with (FIX-104). Host-side,
/// non-networked data: it travels in the verified admission ticket and is used to map surviving carried units back to their
/// provenance when the extraction result is published. Origin and expedition use the local tokens of <see cref="ItemProvenance"/>.
/// </summary>
public readonly struct AdmittedProvenanceEntry
{
    public LootId LootId { get; }
    public string Origin { get; }
    public string ExpeditionId { get; }
    public int Amount { get; }

    public AdmittedProvenanceEntry(LootId lootId, string origin, string expeditionId, int amount)
    {
        LootId = lootId;
        bool dungeon = ItemProvenance.IsDungeon(origin) && !string.IsNullOrEmpty(expeditionId);
        Origin = dungeon ? ItemProvenance.DungeonToken : ItemProvenance.TownToken;
        ExpeditionId = dungeon ? expeditionId : string.Empty;
        Amount = amount;
    }

    /// <summary>The admitted provenance of the stackable stacks of a reservation (unique instances carry none), in slot order.</summary>
    public static AdmittedProvenanceEntry[] FromStashItems(System.Collections.Generic.IReadOnlyList<StashItem> items)
    {
        var entries = new System.Collections.Generic.List<AdmittedProvenanceEntry>();
        if (items == null) return entries.ToArray();
        var ordered = new System.Collections.Generic.List<StashItem>(items);
        ordered.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        foreach (StashItem item in ordered)
        {
            if (item.IsUniqueInstance || !item.IsValid) continue;
            entries.Add(new AdmittedProvenanceEntry(item.LootId, item.Origin, item.ExpeditionId, item.Amount));
        }
        return entries.ToArray();
    }

    public bool IsValid => LootId.IsValid && Amount > 0;
    public bool IsDungeon => ItemProvenance.IsDungeon(Origin);
}

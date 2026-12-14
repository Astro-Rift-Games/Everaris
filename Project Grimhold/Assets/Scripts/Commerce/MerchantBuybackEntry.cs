using System;
using System.Collections.Generic;

/// <summary>A backend-owned sale line from the current account's Town buy-back epoch.</summary>
public readonly struct MerchantBuybackEntry
{
    public string EntryId { get; }
    public LootId LootId { get; }
    public int Amount { get; }
    public long UnitPrice { get; }

    /// <summary>
    /// Provenance of the sold stackable (<see cref="ItemProvenance"/> local tokens, FIX-104): a buy-back restores it, so the capacity
    /// preview must key the returning units like the backend does. Town and empty for anything without a complete Dungeon provenance.
    /// </summary>
    public string Origin { get; }
    public string ExpeditionId { get; }
    /// <summary>Schema 8 ordered FIFO traceability lots of the sold stackable.</summary>
    public IReadOnlyList<LootTraceabilityLot> TraceabilityLots { get; }

    public MerchantBuybackEntry(string entryId, LootId lootId, int amount, long unitPrice, string origin = null, string expeditionId = null,
        IReadOnlyList<LootTraceabilityLot> traceabilityLots = null)
    {
        EntryId = entryId;
        LootId = lootId;
        Amount = amount;
        UnitPrice = unitPrice;
        Origin = origin ?? string.Empty;
        ExpeditionId = expeditionId ?? string.Empty;
        if (traceabilityLots != null && traceabilityLots.Count > 0)
        {
            var copy = new LootTraceabilityLot[traceabilityLots.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = traceabilityLots[i];
            TraceabilityLots = copy;
        }
        else
        {
            TraceabilityLots = Array.Empty<LootTraceabilityLot>();
        }
    }
}

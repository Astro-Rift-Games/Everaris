using System;
using System.Collections.Generic;
using Grimhold.Backend;

/// <summary>Application-owned, memory-only read model. Never persisted or shared through Fusion.</summary>
public sealed class BuybackLedger
{
    private IReadOnlyList<MerchantBuybackEntry> _entries = Array.Empty<MerchantBuybackEntry>();
    public IReadOnlyList<MerchantBuybackEntry> Entries => _entries;
    public event Action Changed;

    public void Replace(BuybackData data)
    {
        var rows = new List<MerchantBuybackEntry>();
        if (data.entries != null)
            foreach (var entry in data.entries)
            {
                LootTraceabilityLot[] lots = null;
                string origin, expeditionId;
                if (entry.lots != null && entry.lots.Length > 0 &&
                    LootTraceabilityLotData.TryToLots(entry.lots, entry.amount, out lots, out _))
                {
                    var synth = new StashItem(new LootId(entry.lootId), entry.amount, -1, traceabilityLots: lots);
                    origin = synth.Origin;
                    expeditionId = synth.ExpeditionId;
                }
                else
                {
                    ItemProvenance.FromWire(entry.origin, entry.expeditionId, out origin, out expeditionId);
                }
                rows.Add(new MerchantBuybackEntry(entry.entryId, new LootId(entry.lootId), entry.amount, entry.unitPrice, origin, expeditionId, lots));
            }
        _entries = rows.AsReadOnly();
        Changed?.Invoke();
    }

    public void Clear()
    {
        _entries = Array.Empty<MerchantBuybackEntry>();
        Changed?.Invoke();
    }
}

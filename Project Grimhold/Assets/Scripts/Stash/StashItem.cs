using System;
using System.Collections.Generic;

/// <summary>
/// One physical Town entry. Equipment carries one immutable instance and every gem its own <see cref="GemInstance"/>
/// (Amount 1, never merged or split); stackable loot carries FIFO <see cref="TraceabilityLots"/> in schema 8.
/// </summary>
public readonly struct StashItem : IEquatable<StashItem>
{
    private readonly LootTraceabilityLot[] _traceabilityLots;

    public LootId LootId { get; }
    public int Amount { get; }
    /// <summary>Physical Town location; -1 denotes an aggregate input awaiting placement.</summary>
    public int Slot { get; }

    public EquipmentInstance Instance { get; }
    public string ExpeditionId { get; }
    /// <summary>Expedition provenance of a stack; unrelated to <see cref="GemInstance.Origin"/>.</summary>
    public string Origin { get; }
    /// <summary>Identity of a gem unit; absent for non-gems and for legacy stacked gems.</summary>
    public GemInstance GemInstance { get; }
    /// <summary>Ordered schema 8 per-unit traceability lots; empty on unique instances and pre-v8 items.</summary>
    public IReadOnlyList<LootTraceabilityLot> TraceabilityLots =>
        _traceabilityLots != null ? _traceabilityLots : Array.Empty<LootTraceabilityLot>();
    public bool HasTraceabilityLots => _traceabilityLots != null && _traceabilityLots.Length > 0;
    /// <summary>Schema 8 single-unit traceability for unminted loose gem extraction entries.</summary>
    public LootTraceability? UnitTraceability { get; }
    public bool HasUnitTraceability => UnitTraceability.HasValue && UnitTraceability.Value.IsValidWire;

    /// <summary>True for entries that are one unique unit and therefore never merge or split.</summary>
    public bool IsUniqueInstance => Instance != null || GemInstance.IsPresent;
    public bool IsValid => LootId.IsValid && Amount > 0 && (!IsUniqueInstance || Amount == 1) &&
                           (!HasTraceabilityLots || (!IsUniqueInstance && LootTraceabilityLotRules.IsValidLots(_traceabilityLots, Amount))) &&
                           (!UnitTraceability.HasValue || (Amount == 1 && !HasTraceabilityLots && UnitTraceability.Value.IsValidWire));

    public StashItem(LootId lootId, int amount) : this(lootId, amount, -1, null, string.Empty, string.Empty) { }

    public StashItem(LootId lootId, int amount, int slot, EquipmentInstance instance = null, string expeditionId = null, string origin = null,
        GemInstance gemInstance = default, IReadOnlyList<LootTraceabilityLot> traceabilityLots = null, LootTraceability? unitTraceability = null)
    {
        LootId = lootId;
        Amount = amount;
        Slot = slot;
        Instance = instance;
        GemInstance = gemInstance;
        UnitTraceability = unitTraceability;

        if (traceabilityLots != null && traceabilityLots.Count > 0)
        {
            var copy = new LootTraceabilityLot[traceabilityLots.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = traceabilityLots[i];
            _traceabilityLots = copy;
            DeriveCompatProvenance(copy, origin, expeditionId, out string compatOrigin, out string compatExpeditionId);
            Origin = compatOrigin;
            ExpeditionId = compatExpeditionId;
        }
        else
        {
            _traceabilityLots = null;
            ExpeditionId = expeditionId ?? string.Empty;
            Origin = origin ?? string.Empty;
        }
    }

    public StashItem AtSlot(int slot) => new(LootId, Amount, slot, Instance, ExpeditionId, Origin, GemInstance, _traceabilityLots, UnitTraceability);
    public StashItem WithOrigin(string expeditionId, string origin) => new(LootId, Amount, Slot, Instance, expeditionId ?? string.Empty, origin ?? string.Empty, GemInstance);
    public StashItem WithLots(IReadOnlyList<LootTraceabilityLot> lots)
    {
        int total = lots != null && lots.Count > 0 ? LootTraceabilityLotRules.TotalAmount(lots) : Amount;
        return new(LootId, total, Slot, Instance, null, null, GemInstance, lots);
    }

    public IReadOnlyList<LootTraceabilityLot> GetEffectiveLots()
    {
        if (HasTraceabilityLots) return _traceabilityLots;
        return IsUniqueInstance ? Array.Empty<LootTraceabilityLot>() : LootTraceabilityLotRules.LegacyFromV7Provenance(Amount, Origin, ExpeditionId);
    }

    private static void DeriveCompatProvenance(LootTraceabilityLot[] lots, string explicitOrigin, string explicitExpeditionId,
        out string origin, out string expeditionId)
    {
        if (explicitOrigin != null || explicitExpeditionId != null)
        {
            origin = explicitOrigin ?? string.Empty;
            expeditionId = explicitExpeditionId ?? string.Empty;
            return;
        }

        bool anyDungeon = false;
        bool anyNonDungeon = false;
        string uniformExpedition = null;
        bool mixedExpedition = false;
        for (int i = 0; i < lots.Length; i++)
        {
            LootTraceability t = lots[i].Traceability;
            if (string.Equals(t.Origin, ItemProvenance.WireDungeon, StringComparison.Ordinal))
            {
                anyDungeon = true;
                string exp = t.ToCompatExpeditionId();
                if (uniformExpedition == null) uniformExpedition = exp;
                else if (!string.Equals(uniformExpedition, exp, StringComparison.Ordinal)) mixedExpedition = true;
            }
            else
            {
                anyNonDungeon = true;
            }
        }

        if (anyDungeon && !anyNonDungeon)
        {
            origin = ItemProvenance.DungeonToken;
            expeditionId = mixedExpedition ? string.Empty : (uniformExpedition ?? string.Empty);
        }
        else
        {
            origin = ItemProvenance.TownToken;
            expeditionId = string.Empty;
        }
    }

    public bool Equals(StashItem other)
    {
        return LootId.Equals(other.LootId) &&
               Amount == other.Amount &&
               Slot == other.Slot &&
               Equals(Instance, other.Instance) &&
               GemInstance.Equals(other.GemInstance) &&
               string.Equals(ExpeditionId, other.ExpeditionId, StringComparison.Ordinal) &&
               string.Equals(Origin, other.Origin, StringComparison.Ordinal) &&
               LootTraceabilityLotRules.LotsEqual(_traceabilityLots, other._traceabilityLots);
    }

    public override bool Equals(object obj)
    {
        return obj is StashItem other && Equals(other);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = ((((LootId.GetHashCode() * 397) ^ Amount) * 397) ^ Slot) * 397 ^ (Instance?.GetHashCode() ?? 0);
            hash = (hash * 397) ^ (ExpeditionId != null ? StringComparer.Ordinal.GetHashCode(ExpeditionId) : 0);
            hash = (hash * 397) ^ (Origin != null ? StringComparer.Ordinal.GetHashCode(Origin) : 0);
            hash = (hash * 397) ^ GemInstance.GetHashCode();
            if (_traceabilityLots != null)
            {
                for (int i = 0; i < _traceabilityLots.Length; i++)
                {
                    hash = (hash * 397) ^ _traceabilityLots[i].GetHashCode();
                }
            }
            return hash;
        }
    }

    public static bool operator ==(StashItem left, StashItem right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(StashItem left, StashItem right)
    {
        return !left.Equals(right);
    }
}

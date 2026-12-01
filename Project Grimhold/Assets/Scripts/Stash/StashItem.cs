using System;

/// <summary>
/// One physical Town entry. Equipment carries one immutable instance and every gem its own <see cref="GemInstance"/>
/// (Amount 1, never merged or split); stackable loot has neither.
/// </summary>
public readonly struct StashItem : IEquatable<StashItem>
{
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
    /// <summary>True for entries that are one unique unit and therefore never merge or split.</summary>
    public bool IsUniqueInstance => Instance != null || GemInstance.IsPresent;
    public bool IsValid => LootId.IsValid && Amount > 0 && (!IsUniqueInstance || Amount == 1);

    public StashItem(LootId lootId, int amount) : this(lootId, amount, -1, null, string.Empty, string.Empty) { }

    public StashItem(LootId lootId, int amount, int slot, EquipmentInstance instance = null, string expeditionId = null, string origin = null,
        GemInstance gemInstance = default)
    {
        LootId = lootId;
        Amount = amount;
        Slot = slot;
        Instance = instance;
        ExpeditionId = expeditionId ?? string.Empty;
        Origin = origin ?? string.Empty;
        GemInstance = gemInstance;
    }

    public StashItem AtSlot(int slot) => new(LootId, Amount, slot, Instance, ExpeditionId, Origin, GemInstance);
    public StashItem WithOrigin(string expeditionId, string origin) => new(LootId, Amount, Slot, Instance, expeditionId ?? string.Empty, origin ?? string.Empty, GemInstance);

    public bool Equals(StashItem other)
    {
        return LootId.Equals(other.LootId) &&
               Amount == other.Amount &&
               Slot == other.Slot &&
               Equals(Instance, other.Instance) &&
               GemInstance.Equals(other.GemInstance) &&
               string.Equals(ExpeditionId, other.ExpeditionId, StringComparison.Ordinal) &&
               string.Equals(Origin, other.Origin, StringComparison.Ordinal);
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

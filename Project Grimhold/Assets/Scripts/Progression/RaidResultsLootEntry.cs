using System;

/// <summary>
/// One LootId and quantity shown on the Results screen. An equipment piece is always its own entry of amount 1 and the
/// same <see cref="LootId"/> repeats for equipment only (TASK-344 S13); every other loot is one entry per LootId.
/// </summary>
public readonly struct RaidResultsLootEntry : IEquatable<RaidResultsLootEntry>
{
    public RaidResultsLootEntry(LootId lootId, int amount)
    {
        LootId = lootId;
        Amount = amount;
    }

    public LootId LootId { get; }
    public int Amount { get; }
    public bool IsValid => LootId.IsValid && Amount > 0;

    public bool Equals(RaidResultsLootEntry other) =>
        LootId == other.LootId && Amount == other.Amount;
    public override bool Equals(object obj) => obj is RaidResultsLootEntry other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(LootId, Amount);
}

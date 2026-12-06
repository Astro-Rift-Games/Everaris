using System;

/// <summary>
/// One gem resolved by the loot rule: its type, its size and the catalog loot id <c>GEM_TYPE_SIZE</c> that selects it.
/// The Raid carries it as a plain loot id; the instance (identity and Origin) is created by the backend at the extraction commit.
/// </summary>
public readonly struct GemLootDrop : IEquatable<GemLootDrop>
{
    public GemType Type { get; }
    public GemSize Size { get; }
    public string LootId { get; }

    public GemLootDrop(GemType type, GemSize size, string lootId)
    {
        Type = type;
        Size = size;
        LootId = lootId;
    }

    public bool Equals(GemLootDrop other) =>
        Type == other.Type && Size == other.Size && string.Equals(LootId, other.LootId, StringComparison.Ordinal);

    public override bool Equals(object obj) => obj is GemLootDrop other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Type, Size, LootId);
}

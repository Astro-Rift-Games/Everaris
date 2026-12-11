using System;

/// <summary>Bit packing for 8-bit catalog index, 5-bit stable origin slot and positive int amount.</summary>
public static class RaidLootOriginPackedBuffer
{
    public const int CatalogIndexBits = 8;
    public const int OriginSlotBits = 5;
    public const int MaximumCatalogEntries = 1 << CatalogIndexBits;
    public const int MaximumPlayerOrigins = RaidSessionRules.MaxParticipants;
    public const int OriginsPerLoot = MaximumPlayerOrigins + 1;
    /// <summary>
    /// Maximum distinct loot stacks tracked in a container origin buffer.
    /// Accommodates player corpse loot capacity: 30 backpack slots plus one item per Equipment slot (nine with the Necklace, US-95),
    /// every one of them a distinct template in the worst case. Derived from the slot rules, so a new slot widens it by itself.
    /// </summary>
    public const int MaximumStacks = LootInventoryRules.PhysicalSlotCount + EquipmentSlotRules.SlotCount;
    public const int MaximumBuckets = MaximumStacks * OriginsPerLoot;
    public const int KeyBits = CatalogIndexBits + OriginSlotBits;
    public const int AmountBits = 31;
    public const int BitsPerBucket = KeyBits + AmountBits;
    public const int WordCapacity = (MaximumBuckets * BitsPerBucket + 31) / 32;

    public static int PackKey(int catalogIndex, int originSlot) =>
        (catalogIndex << OriginSlotBits) | originSlot;

    public static bool TryUnpackKey(int key, out int catalogIndex, out int originSlot)
    {
        originSlot = key & ((1 << OriginSlotBits) - 1);
        catalogIndex = key >> OriginSlotBits;
        return catalogIndex >= 0 && catalogIndex < MaximumCatalogEntries &&
            originSlot >= 0 && originSlot <= MaximumPlayerOrigins;
    }

    public static RaidLootOriginCompactBucket Read(in RaidLootOriginPackedState state, int bucketIndex)
    {
        int bitOffset = checked(bucketIndex * BitsPerBucket);
        return new RaidLootOriginCompactBucket
        {
            CatalogIndexAndOriginSlot = (int)ReadBits(state, bitOffset, KeyBits),
            Amount = unchecked((int)ReadBits(state, bitOffset + KeyBits, AmountBits))
        };
    }

    public static void Write(ref RaidLootOriginPackedState state, int bucketIndex, in RaidLootOriginCompactBucket bucket)
    {
        int bitOffset = checked(bucketIndex * BitsPerBucket);
        WriteBits(ref state, bitOffset, KeyBits, unchecked((uint)bucket.CatalogIndexAndOriginSlot));
        WriteBits(ref state, bitOffset + KeyBits, AmountBits, unchecked((uint)bucket.Amount));
    }

    public static void Clear(ref RaidLootOriginPackedState state, int bucketIndex)
    {
        Write(ref state, bucketIndex, default);
    }

    private static ulong ReadBits(in RaidLootOriginPackedState state, int bitOffset, int bitCount)
    {
        ulong result = 0;
        int copied = 0;
        while (copied < bitCount)
        {
            int wordIndex = bitOffset >> 5;
            int withinWord = bitOffset & 31;
            int take = Math.Min(bitCount - copied, 32 - withinWord);
            uint mask = take == 32 ? uint.MaxValue : (1u << take) - 1u;
            uint value = unchecked((uint)state.GetWord(wordIndex));
            result |= (ulong)((value >> withinWord) & mask) << copied;
            copied += take;
            bitOffset += take;
        }

        return result;
    }

    private static void WriteBits(ref RaidLootOriginPackedState state, int bitOffset, int bitCount, ulong value)
    {
        int written = 0;
        while (written < bitCount)
        {
            int wordIndex = bitOffset >> 5;
            int withinWord = bitOffset & 31;
            int take = Math.Min(bitCount - written, 32 - withinWord);
            uint rawMask = take == 32 ? uint.MaxValue : (1u << take) - 1u;
            uint mask = rawMask << withinWord;
            uint current = unchecked((uint)state.GetWord(wordIndex));
            uint incoming = unchecked((uint)(value >> written)) & rawMask;
            state.SetWord(wordIndex, unchecked((int)((current & ~mask) | (incoming << withinWord))));
            written += take;
            bitOffset += take;
        }
    }
}

using System;

/// <summary>
/// Pure gem socket rules per equipment piece (Doc 25 section 6): the maximum sockets, how many of them an NPC
/// unlocks, their Gold cost and the merchant that performs the unlock. The remaining sockets up to the maximum
/// are unlocked at the Dungeon Altar, not by these rules. Mirrors backend/src/config/gemSockets.js;
/// backend/tests/gem.sockets.parity.test.js keeps both in sync.
/// </summary>
public static class GemSocketRules
{
    /// <summary>Gold per NPC-unlocked socket ordinal (index 0 is the first socket); no additional materials.</summary>
    private static readonly int[] NpcUnlockGold = { 100, 250 };

    /// <summary>
    /// The single loot category to socket piece mapping (Armor is the Chest piece). False for every category that
    /// cannot hold gem sockets, so callers never infer a piece kind on their own.
    /// </summary>
    public static bool TryGetPieceKind(LootCategory category, out GemSocketPieceKind kind)
    {
        switch (category)
        {
            case LootCategory.Weapon: kind = GemSocketPieceKind.Weapon; return true;
            case LootCategory.Shield: kind = GemSocketPieceKind.Shield; return true;
            case LootCategory.Armor: kind = GemSocketPieceKind.Chest; return true;
            case LootCategory.Helmet: kind = GemSocketPieceKind.Helmet; return true;
            case LootCategory.Gloves: kind = GemSocketPieceKind.Gloves; return true;
            case LootCategory.Boots: kind = GemSocketPieceKind.Boots; return true;
            case LootCategory.Necklace: kind = GemSocketPieceKind.Necklace; return true;
            default: kind = default; return false;
        }
    }

    public static int MaxSockets(GemSocketPieceKind kind) => kind switch
    {
        GemSocketPieceKind.Weapon => 4,
        GemSocketPieceKind.Shield => 4,
        GemSocketPieceKind.Chest => 5,
        GemSocketPieceKind.Gloves => 2,
        GemSocketPieceKind.Helmet => 1,
        GemSocketPieceKind.Boots => 2,
        GemSocketPieceKind.Necklace => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown gem socket piece kind.")
    };

    /// <summary>How many sockets, counted from the first, an NPC can unlock for the piece.</summary>
    public static int NpcUnlockableSocketCount(GemSocketPieceKind kind) => kind switch
    {
        GemSocketPieceKind.Weapon => 2,
        GemSocketPieceKind.Shield => 2,
        GemSocketPieceKind.Chest => 2,
        GemSocketPieceKind.Gloves => 1,
        GemSocketPieceKind.Helmet => 0,
        GemSocketPieceKind.Boots => 1,
        GemSocketPieceKind.Necklace => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown gem socket piece kind.")
    };

    /// <summary>Gold cost of the 1-based socket ordinal at an NPC; false when the NPC does not unlock that ordinal.</summary>
    public static bool TryGetNpcUnlockGoldCost(int socketOrdinal, out int gold)
    {
        if (socketOrdinal < 1 || socketOrdinal > NpcUnlockGold.Length)
        {
            gold = 0;
            return false;
        }

        gold = NpcUnlockGold[socketOrdinal - 1];
        return true;
    }

    /// <summary>
    /// The next socket an NPC can unlock given the sockets already unlocked; false when the count is negative
    /// or the NPC has none left (including every Helmet and every Necklace).
    /// </summary>
    public static bool TryGetNextNpcUnlock(GemSocketPieceKind kind, int currentSocketCount, out int socketOrdinal, out int gold)
    {
        socketOrdinal = 0;
        gold = 0;
        if (currentSocketCount < 0 || currentSocketCount >= NpcUnlockableSocketCount(kind))
        {
            return false;
        }

        int ordinal = currentSocketCount + 1;
        if (!TryGetNpcUnlockGoldCost(ordinal, out gold))
        {
            return false;
        }

        socketOrdinal = ordinal;
        return true;
    }

    /// <summary>
    /// Merchant that performs the NPC unlock: the Blacksmith for every unlockable piece, physical or magic (Doc 25
    /// section 6). False (merchant General) when the piece has no NPC unlock (Helmet, Necklace). The merchant is single-valued,
    /// so an unlock is never charged at two NPCs; the Arcanist keeps the scaling of magic weapons but never unlocks sockets.
    /// </summary>
    public static bool TryResolveUnlockMerchant(GemSocketPieceKind kind, out TownMerchantType merchant)
    {
        if (NpcUnlockableSocketCount(kind) == 0)
        {
            merchant = TownMerchantType.General;
            return false;
        }

        merchant = TownMerchantType.Blacksmith;
        return true;
    }
}

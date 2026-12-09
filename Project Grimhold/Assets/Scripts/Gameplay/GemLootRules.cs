using System.Collections.Generic;

/// <summary>
/// Pure gem loot rule (Doc 25 section 4). Given a source profile and a deterministic random source it decides whether a roll
/// yields a gem and resolves it: the family by the profile split, then the specific type uniformly inside the family, then the
/// size, which selects the loot id <c>GEM_TYPE_SIZE</c>. Conventional gems follow the size split
/// Fragmento 55%, Esquirla 30%, Gema 12%, Perfecta 3%; elemental and special gems have a single size (Gema) and skip the size roll
/// (Doc 25 section 4). Every call resolves one gem
/// independently of the others drawn from the same random source.
/// The 10% secondary effect of a Perfect obtained as loot is not rolled here: the Raid carries no gem identity, so the backend
/// assigns it when the loose gem receives its instance at the extraction commit.
/// </summary>
public static class GemLootRules
{
    private const ulong Denominator = GemLootProfileValues.BasisPointsDenominator;

    // Doc 25 section 4, size split of conventional gems, in basis points (adds up to 10000).
    private static readonly GemSize[] LadderSizes = { GemSize.Fragment, GemSize.Shard, GemSize.Gem, GemSize.Perfect };
    private static readonly int[] LadderSizeBasisPoints = { 5500, 3000, 1200, 300 };

    /// <summary>
    /// Rolls the chance of the profile and, on success, resolves the gem. The chance, family, type and size are drawn in
    /// that order from <paramref name="random"/>; elemental and special gems draw no size.
    /// </summary>
    internal static bool TryRoll(
        in GemLootProfileValues profile,
        ref LootContainerContentRoller.DeterministicRandom random,
        out GemLootDrop drop)
    {
        drop = default;
        if (random.NextBelow(Denominator) >= (ulong)System.Math.Max(0, profile.ChanceBasisPoints))
        {
            return false;
        }

        GemFamily family = PickFamily(profile, random.NextBelow(Denominator));
        IReadOnlyList<GemType> types = GemCatalogRules.GetTypes(family);
        if (types.Count == 0)
        {
            return false;
        }

        GemType type = types[(int)random.NextBelow((ulong)types.Count)];
        GemSize size = family == GemFamily.Conventional ? PickLadderSize(random.NextBelow(Denominator)) : GemSize.Gem;
        if (!GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry))
        {
            return false;
        }

        drop = new GemLootDrop(type, size, entry.Id);
        return true;
    }

    private static GemFamily PickFamily(in GemLootProfileValues profile, ulong roll)
    {
        ulong threshold = (ulong)System.Math.Max(0, profile.ConventionalBasisPoints);
        if (roll < threshold)
        {
            return GemFamily.Conventional;
        }

        threshold += (ulong)System.Math.Max(0, profile.ElementalBasisPoints);
        if (roll < threshold)
        {
            return GemFamily.Elemental;
        }

        threshold += (ulong)System.Math.Max(0, profile.SpecialBasisPoints);
        return roll < threshold ? GemFamily.Special : GemFamily.None;
    }

    private static GemSize PickLadderSize(ulong roll)
    {
        ulong threshold = 0;
        for (int i = 0; i < LadderSizes.Length; i++)
        {
            threshold += (ulong)LadderSizeBasisPoints[i];
            if (roll < threshold)
            {
                return LadderSizes[i];
            }
        }

        return LadderSizes[LadderSizes.Length - 1];
    }
}

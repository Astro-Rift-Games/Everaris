using System;

/// <summary>
/// Immutable values of one gem loot source profile (Doc 25 section 4): the chance that a roll of the source yields a gem
/// and the split of that gem between the three families. All values are basis points (10000 = 100%); the family split adds up
/// to 10000. A plain value so the rule stays engine-light and testable without an asset.
/// </summary>
public readonly struct GemLootProfileValues : IEquatable<GemLootProfileValues>
{
    public const int BasisPointsDenominator = 10_000;

    public int ChanceBasisPoints { get; }
    public int ConventionalBasisPoints { get; }
    public int ElementalBasisPoints { get; }
    public int SpecialBasisPoints { get; }

    public GemLootProfileValues(int chanceBasisPoints, int conventionalBasisPoints, int elementalBasisPoints, int specialBasisPoints)
    {
        ChanceBasisPoints = chanceBasisPoints;
        ConventionalBasisPoints = conventionalBasisPoints;
        ElementalBasisPoints = elementalBasisPoints;
        SpecialBasisPoints = specialBasisPoints;
    }

    public bool TryValidate(out string error)
    {
        if (ChanceBasisPoints < 0 || ChanceBasisPoints > BasisPointsDenominator)
        {
            error = $"Gem chance must be between 0 and {BasisPointsDenominator} basis points.";
            return false;
        }

        if (ConventionalBasisPoints < 0 || ElementalBasisPoints < 0 || SpecialBasisPoints < 0 ||
            (long)ConventionalBasisPoints + ElementalBasisPoints + SpecialBasisPoints != BasisPointsDenominator)
        {
            error = $"The family split must be non-negative and add up to {BasisPointsDenominator} basis points.";
            return false;
        }

        error = null;
        return true;
    }

    public bool Equals(GemLootProfileValues other) =>
        ChanceBasisPoints == other.ChanceBasisPoints && ConventionalBasisPoints == other.ConventionalBasisPoints &&
        ElementalBasisPoints == other.ElementalBasisPoints && SpecialBasisPoints == other.SpecialBasisPoints;

    public override bool Equals(object obj) => obj is GemLootProfileValues other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(ChanceBasisPoints, ConventionalBasisPoints, ElementalBasisPoints, SpecialBasisPoints);
}

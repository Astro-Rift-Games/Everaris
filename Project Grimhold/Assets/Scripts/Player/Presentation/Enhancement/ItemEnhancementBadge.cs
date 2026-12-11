using UnityEngine;

/// <summary>
/// What a slot reads from the item instance it holds (presentation only): the investment tier of the frame ornaments and their
/// tint, the imbuing element, the weapon grade, the armor level and the socketed gems in socket order. Empty sockets are not
/// listed: the slot shows nothing for them. A plain value with fixed capacity, so reading or copying it never allocates.
/// </summary>
public readonly struct ItemEnhancementBadge
{
    /// <summary>The most gems a piece can hold.</summary>
    public const int MaxGems = ItemEnhancementFxParams.MaxGems;

    private readonly Color _gem0;
    private readonly Color _gem1;
    private readonly Color _gem2;
    private readonly Color _gem3;
    private readonly Color _gem4;

    internal ItemEnhancementBadge(int tier, Color frameTint, int gemCount, Color gem0, Color gem1, Color gem2, Color gem3, Color gem4,
        ImbueElement imbue, Color imbueColor, WeaponScalingGrade grade, int armorLevel)
    {
        Tier = tier;
        FrameTint = frameTint;
        GemCount = gemCount;
        _gem0 = gem0;
        _gem1 = gem1;
        _gem2 = gem2;
        _gem3 = gem3;
        _gem4 = gem4;
        Imbue = imbue;
        ImbueColor = imbueColor;
        Grade = grade;
        ArmorLevel = armorLevel;
    }

    /// <summary>The plain item: nothing to show.</summary>
    public static ItemEnhancementBadge None => default;

    /// <summary>Investment tier 0..3: which frame ornament grows. 0 draws none.</summary>
    public int Tier { get; }

    /// <summary>The element color of an imbued item, the neutral frame tint of the style otherwise.</summary>
    public Color FrameTint { get; }

    /// <summary>Socketed gems; empty sockets do not count.</summary>
    public int GemCount { get; }

    public ImbueElement Imbue { get; }
    public bool HasImbue => Imbue != ImbueElement.None;

    /// <summary>The element color of the imbuing; meaningful only when <see cref="HasImbue"/>.</summary>
    public Color ImbueColor { get; }

    public WeaponScalingGrade Grade { get; }
    public bool HasGrade => Grade != WeaponScalingGrade.None;

    /// <summary>Armor upgrade level 1..3, otherwise 0.</summary>
    public int ArmorLevel { get; }
    public bool HasArmorLevel => ArmorLevel >= 1 && ArmorLevel <= 3;

    public bool IsNone => GemCount == 0 && !HasImbue && !HasGrade && !HasArmorLevel;

    /// <summary>The color of the n-th socketed gem in socket order, transparent black outside the list.</summary>
    public Color GetGemColor(int index)
    {
        if (index < 0 || index >= GemCount) return default;
        return index switch
        {
            0 => _gem0,
            1 => _gem1,
            2 => _gem2,
            3 => _gem3,
            _ => _gem4
        };
    }
}

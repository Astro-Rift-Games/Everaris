using TMPro;
using UnityEngine;

/// <summary>
/// The preparation panel's text hierarchy (S4c, S5), sized for the 1920x1080 reference resolution of the view's
/// canvas. One place for sizes and colours so every region reads from the same scale.
/// </summary>
public static class TownRaidPreparationTextStyle
{
    /// <summary>Smallest size any panel text may take: below it the alagard pixel font stops being legible.</summary>
    public const float MinimumFontSize = 15f;

    private static readonly Color Primary = Rgb(0xE8, 0xE2, 0xD4);
    private static readonly Color Gold = Rgb(0xD9, 0xB3, 0x5A);
    private static readonly Color SecondaryColor = Rgb(0xB9, 0xB2, 0xA2);
    private static readonly Color CaptionColor = Rgb(0x9A, 0x95, 0x87);
    private static readonly Color Ready = Rgb(0x7F, 0xC2, 0x7A);
    private static readonly Color Pending = Rgb(0xE0, 0xA8, 0x4A);
    private static readonly Color Failed = Rgb(0xD9, 0x73, 0x5F);

    public static float Size(TownRaidPreparationTextRole role) => role switch
    {
        TownRaidPreparationTextRole.Title => 30f,
        TownRaidPreparationTextRole.SectionHeader => 18f,
        TownRaidPreparationTextRole.Body => 18f,
        TownRaidPreparationTextRole.Secondary => 16f,
        _ => MinimumFontSize
    };

    public static Color TextColor(TownRaidPreparationTextRole role) => role switch
    {
        TownRaidPreparationTextRole.Title => Primary,
        TownRaidPreparationTextRole.SectionHeader => Gold,
        TownRaidPreparationTextRole.Body => Primary,
        TownRaidPreparationTextRole.Secondary => SecondaryColor,
        _ => CaptionColor
    };

    public static bool Uppercase(TownRaidPreparationTextRole role) => role == TownRaidPreparationTextRole.SectionHeader;

    public static Color ToneColor(TownRaidPreparationTone tone) => tone switch
    {
        TownRaidPreparationTone.Ready => Ready,
        TownRaidPreparationTone.Pending => Pending,
        TownRaidPreparationTone.Failed => Failed,
        _ => SecondaryColor
    };

    /// <summary>Applies the role's size, colour and casing to <paramref name="text"/>.</summary>
    public static void Apply(TMP_Text text, TownRaidPreparationTextRole role)
    {
        if (text == null) return;
        text.enableAutoSizing = false;
        text.fontSize = Size(role);
        text.color = TextColor(role);
        text.fontStyle = Uppercase(role) ? FontStyles.UpperCase : FontStyles.Normal;
    }

    /// <summary>The Host accent: the same gold as section headers.</summary>
    public static Color Accent => Gold;

    internal static Color PrimaryText => Primary;

    private static Color Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1f);
}

using UnityEngine;

/// <summary>
/// Single source of colors for the Town upgrade UI (Mejoras tab, and the gem socketing modal that reuses it).
/// Presentation only; no gameplay value depends on a color.
/// </summary>
public static class UpgradeUiPalette
{
    public static readonly Color Text = Hex(0xE3E3E3);
    public static readonly Color Muted = Hex(0x9A9A9A);
    /// <summary>Highlights values that change after the upgrade and the selected row or operation.</summary>
    public static readonly Color Accent = Hex(0xF2C14E);
    public static readonly Color Positive = Hex(0x6FCF7F);
    public static readonly Color Negative = Hex(0xE5675B);
    public static readonly Color Warning = Hex(0xF0A94B);
    public static readonly Color Info = Hex(0x7FB8E8);

    /// <summary>Tint over a selected row or operation (drawn on a dedicated highlight image).</summary>
    public static readonly Color SelectedHighlight = new Color(Accent.r, Accent.g, Accent.b, 0.16f);
    /// <summary>Border drawn around the selected slot of the item grid.</summary>
    public static readonly Color SelectedSlotBorder = Accent;
    public static readonly Color NoHighlight = new Color(Accent.r, Accent.g, Accent.b, 0f);
    /// <summary>Translucent plate behind the warning and feedback boxes.</summary>
    private const float BoxAlpha = 0.18f;

    /// <summary>Text color of a feedback line.</summary>
    public static Color ForFeedback(UpgradeFeedbackKind kind) => kind switch
    {
        UpgradeFeedbackKind.Success => Positive,
        UpgradeFeedbackKind.Error => Negative,
        UpgradeFeedbackKind.Progress => Warning,
        UpgradeFeedbackKind.Info => Info,
        _ => Text
    };

    /// <summary>Plate color behind a feedback line; fully transparent when there is nothing to show.</summary>
    public static Color FeedbackPlate(UpgradeFeedbackKind kind) =>
        kind == UpgradeFeedbackKind.None ? Color.clear : WithAlpha(ForFeedback(kind), BoxAlpha);

    public static Color BlockReasonPlate => WithAlpha(Warning, BoxAlpha);

    public static Color ForAvailability(bool available) => available ? Positive : Muted;

    public static Color ForAffordability(bool affordable) => affordable ? Positive : Negative;

    /// <summary>"RRGGBB" for TextMeshPro rich-text color tags.</summary>
    public static string RichHex(Color color) => ColorUtility.ToHtmlStringRGB(color);

    private static Color WithAlpha(Color color, float alpha) => new Color(color.r, color.g, color.b, alpha);

    private static Color Hex(int rgb) =>
        new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
}

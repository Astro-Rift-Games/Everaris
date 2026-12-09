using System;

/// <summary>
/// What the gem socketing modal shows about one install (Doc 25 section 12: preview before any confirmation): the gem, the
/// piece and the sockets used before and after. Gems carry no stat effect yet and the catalog description is generic, so
/// no effect text is shown. Plain values only, so it is testable without a scene; the sessions build it
/// from the rules' own output and the view only maps it to text.
/// </summary>
public sealed class GemInstallPreview
{
    public const string SocketsLabel = "Ranuras:";
    private const string Arrow = "→";

    public string GemName { get; }
    /// <summary>"Ofensiva", "Defensiva" or "Utilidad"; empty when the gem type has no effect category.</summary>
    public string CategoryLabel { get; }
    public string PieceName { get; }
    public int SocketsUsedBefore { get; }
    public int SocketsUsedAfter { get; }
    public int SocketsTotal { get; }
    public bool SocketsChanged => SocketsUsedAfter != SocketsUsedBefore;

    private GemInstallPreview(string gemName, string categoryLabel, string pieceName,
        int usedBefore, int usedAfter, int total)
    {
        GemName = gemName ?? string.Empty;
        CategoryLabel = categoryLabel ?? string.Empty;
        PieceName = pieceName ?? string.Empty;
        SocketsUsedBefore = usedBefore;
        SocketsUsedAfter = usedAfter;
        SocketsTotal = total;
    }

    public static GemInstallPreview Create(string gemName, GemEffectCategory? category, string pieceName,
        int usedBefore, int usedAfter, int total) =>
        new GemInstallPreview(gemName, category.HasValue ? LabelFor(category.Value) : string.Empty, pieceName,
            usedBefore, usedAfter, total);

    /// <summary>The same blocks with the sockets as they were: what a failed install leaves behind.</summary>
    public GemInstallPreview WithoutChange() =>
        new GemInstallPreview(GemName, CategoryLabel, PieceName, SocketsUsedBefore, SocketsUsedBefore, SocketsTotal);

    /// <summary>"Ranuras: 1/2 → 2/2", or "Ranuras: 1/2" when nothing changes.</summary>
    public string SocketsPlainText => Sockets(highlight: false);

    /// <summary>The same line for a rich-text label, with the changed value in the accent color.</summary>
    public string SocketsRichText => Sockets(highlight: true);

    private string Sockets(bool highlight)
    {
        string before = $"{SocketsUsedBefore}/{SocketsTotal}";
        if (!SocketsChanged) return $"{SocketsLabel} {before}";
        string after = $"{SocketsUsedAfter}/{SocketsTotal}";
        if (highlight) after = $"<color=#{UpgradeUiPalette.RichHex(UpgradeUiPalette.Accent)}>{after}</color>";
        return $"{SocketsLabel} {before} {Arrow} {after}";
    }

    /// <summary>"Ofensiva", "Defensiva" or "Utilidad": the one name of an effect category, also used by the gem tooltip.</summary>
    public static string LabelFor(GemEffectCategory category) => category switch
    {
        GemEffectCategory.Offensive => "Ofensiva",
        GemEffectCategory.Defensive => "Defensiva",
        GemEffectCategory.Utility => "Utilidad",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown gem effect category.")
    };
}

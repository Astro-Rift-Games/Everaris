using System;
using System.Collections.Generic;

/// <summary>Detail panel of the Mejoras tab for the selected item and operation; the view only maps it to visuals.</summary>
public sealed class MerchantUpgradeDetailViewModel
{
    public static readonly MerchantUpgradeDetailViewModel Empty = new(string.Empty, string.Empty, false,
        Array.Empty<UpgradeChangeLine>(), Array.Empty<UpgradeCostLine>(), string.Empty, DefaultConfirmLabel);

    public const string DefaultConfirmLabel = "Confirmar mejora";

    public string Name { get; }
    public string Subtitle { get; }
    public bool IsEquipped { get; }
    public IReadOnlyList<UpgradeChangeLine> Changes { get; }
    public IReadOnlyList<UpgradeCostLine> Costs { get; }
    /// <summary>Why the selected operation cannot be confirmed; empty when it can. Kept apart from the preview lines.</summary>
    public string BlockReason { get; }
    public string ConfirmLabel { get; }
    public bool HasBlockReason => !string.IsNullOrEmpty(BlockReason);

    public MerchantUpgradeDetailViewModel(string name, string subtitle, bool isEquipped, IReadOnlyList<UpgradeChangeLine> changes,
        IReadOnlyList<UpgradeCostLine> costs, string blockReason, string confirmLabel)
    {
        Name = name ?? string.Empty;
        Subtitle = subtitle ?? string.Empty;
        IsEquipped = isEquipped;
        Changes = changes ?? Array.Empty<UpgradeChangeLine>();
        Costs = costs ?? Array.Empty<UpgradeCostLine>();
        BlockReason = blockReason ?? string.Empty;
        ConfirmLabel = string.IsNullOrEmpty(confirmLabel) ? DefaultConfirmLabel : confirmLabel;
    }
}

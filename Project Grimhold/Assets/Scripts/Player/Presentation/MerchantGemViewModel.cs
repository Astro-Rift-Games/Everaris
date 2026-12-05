using System;
using System.Collections.Generic;

/// <summary>Everything the Gemas tab renders; computed by <see cref="TownGemOperationsPresentation"/>, never by the UI.</summary>
public sealed class MerchantGemViewModel
{
    /// <summary>What the primary button does next: ask for the operation, confirm it, or resend an unconfirmed one.</summary>
    public enum PrimaryAction
    {
        Begin = 0,
        Confirm = 1,
        Retry = 2
    }

    /// <summary>One operation of the merchant, shown as a mode button.</summary>
    public readonly struct Mode
    {
        public MerchantGemOperation Operation { get; }
        public string Label { get; }
        public bool IsSelected { get; }

        public Mode(MerchantGemOperation operation, string label, bool isSelected)
        {
            Operation = operation;
            Label = label ?? string.Empty;
            IsSelected = isSelected;
        }
    }

    public static readonly MerchantGemViewModel Empty = new(Array.Empty<MerchantUpgradeRowViewModel>(), Array.Empty<Mode>(),
        MerchantGemOperation.Fusion, string.Empty, string.Empty, Array.Empty<string>(), Array.Empty<UpgradeCostLine>(), string.Empty,
        string.Empty, UpgradeFeedbackKind.None, PrimaryAction.Begin, MerchantGemOperationText.ConfirmLabel(MerchantGemOperation.Fusion),
        false, false, false, false, false);

    public IReadOnlyList<MerchantUpgradeRowViewModel> Rows { get; }
    public IReadOnlyList<Mode> Modes { get; }
    public MerchantGemOperation SelectedOperation { get; }
    public string Title { get; }
    /// <summary>Selection progress ("2/3 gemas seleccionadas") or the selected piece name.</summary>
    public string Subtitle { get; }
    public IReadOnlyList<string> PreviewLines { get; }
    public string PreviewText => string.Join("\n", PreviewLines);
    /// <summary>Gold charged by a fusion; empty for the free operations.</summary>
    public IReadOnlyList<UpgradeCostLine> Costs { get; }
    /// <summary>Why the operation cannot be asked for right now; empty when it can. Kept apart from the preview lines.</summary>
    public string BlockReason { get; }
    public string Message { get; }
    public UpgradeFeedbackKind Feedback { get; }
    public PrimaryAction Primary { get; }
    public string PrimaryLabel { get; }
    public bool CanPrimary { get; }
    public bool CanCancel { get; }
    public bool IsPending { get; }
    public bool IsConfirming { get; }
    /// <summary>The selected piece is equipped (extraction and removal only).</summary>
    public bool SelectedIsEquipped { get; }
    public bool HasBlockReason => !string.IsNullOrEmpty(BlockReason);

    public MerchantGemViewModel(IReadOnlyList<MerchantUpgradeRowViewModel> rows, IReadOnlyList<Mode> modes, MerchantGemOperation selectedOperation,
        string title, string subtitle, IReadOnlyList<string> previewLines, IReadOnlyList<UpgradeCostLine> costs, string blockReason,
        string message, UpgradeFeedbackKind feedback, PrimaryAction primary, string primaryLabel, bool canPrimary, bool canCancel,
        bool isPending, bool isConfirming, bool selectedIsEquipped)
    {
        Rows = rows ?? Array.Empty<MerchantUpgradeRowViewModel>();
        Modes = modes ?? Array.Empty<Mode>();
        SelectedOperation = selectedOperation;
        Title = title ?? string.Empty;
        Subtitle = subtitle ?? string.Empty;
        PreviewLines = previewLines ?? Array.Empty<string>();
        Costs = costs ?? Array.Empty<UpgradeCostLine>();
        BlockReason = blockReason ?? string.Empty;
        Message = message ?? string.Empty;
        Feedback = string.IsNullOrEmpty(Message) ? UpgradeFeedbackKind.None : feedback;
        Primary = primary;
        PrimaryLabel = primaryLabel ?? string.Empty;
        CanPrimary = canPrimary;
        CanCancel = canCancel;
        IsPending = isPending;
        IsConfirming = isConfirming;
        SelectedIsEquipped = selectedIsEquipped;
    }
}

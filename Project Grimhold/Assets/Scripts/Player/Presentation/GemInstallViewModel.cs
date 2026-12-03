/// <summary>Which of the modal's states is on screen.</summary>
public enum GemInstallStage
{
    /// <summary>Nothing to show.</summary>
    Hidden,
    /// <summary>The preview, waiting for the player to confirm or cancel.</summary>
    Preview,
    /// <summary>The confirmed request is in flight; the modal stays and both buttons are disabled.</summary>
    Pending,
    /// <summary>The outcome (success or error); the modal stays until the player closes it.</summary>
    Result
}

/// <summary>
/// Everything the gem socketing modal needs for one frame, as plain data. The sessions own the state; the view only maps this
/// to visuals, so every rule about what is visible, enabled or colored lives here and is unit-tested.
/// </summary>
public sealed class GemInstallViewModel
{
    public const string Title = "Incrustar gema";
    public const string ConfirmLabel = "Incrustar";
    public const string CancelLabel = "Cancelar";
    public const string CloseLabel = "Cerrar";
    public const string PermanentWarning = "Es permanente";

    public static readonly GemInstallViewModel Hidden = new GemInstallViewModel(GemInstallStage.Hidden, null,
        UpgradeFeedbackKind.None, string.Empty, ConfirmLabel);

    public GemInstallStage Stage { get; }
    /// <summary>The gem and piece blocks; null when the outcome has nothing to preview.</summary>
    public GemInstallPreview Preview { get; }
    public UpgradeFeedbackKind FeedbackKind { get; }
    public string FeedbackMessage { get; }
    public string ConfirmText { get; }

    public bool IsVisible => Stage != GemInstallStage.Hidden;
    public bool HasPreview => Preview != null;
    public bool ShowConfirm => Stage == GemInstallStage.Preview || Stage == GemInstallStage.Pending;
    public bool ShowCancel => ShowConfirm;
    public bool ShowClose => Stage == GemInstallStage.Result;
    public bool ShowWarning => ShowConfirm;
    public bool ConfirmInteractable => Stage == GemInstallStage.Preview;
    public bool CancelInteractable => Stage == GemInstallStage.Preview;
    public bool HasFeedback => FeedbackKind != UpgradeFeedbackKind.None;
    public string WarningText => PermanentWarning;
    public string CloseText => CloseLabel;

    private GemInstallViewModel(GemInstallStage stage, GemInstallPreview preview, UpgradeFeedbackKind kind, string message,
        string confirmText)
    {
        Stage = stage;
        Preview = preview;
        FeedbackKind = kind;
        FeedbackMessage = message ?? string.Empty;
        ConfirmText = string.IsNullOrEmpty(confirmText) ? ConfirmLabel : confirmText;
    }

    public static GemInstallViewModel ForPreview(GemInstallPreview preview) =>
        new GemInstallViewModel(GemInstallStage.Preview, preview, UpgradeFeedbackKind.None, string.Empty, ConfirmLabel);

    /// <param name="pendingLabel">The session's own in-flight text, shown on the confirm button.</param>
    public static GemInstallViewModel ForPending(GemInstallPreview preview, string pendingLabel) =>
        new GemInstallViewModel(GemInstallStage.Pending, preview, UpgradeFeedbackKind.None, string.Empty, pendingLabel);

    /// <summary>
    /// The outcome. An error shows the sockets as they still are, because a rejection installs nothing; a success shows what
    /// changed.
    /// </summary>
    public static GemInstallViewModel ForResult(GemInstallPreview preview, UpgradeFeedbackKind kind, string message) =>
        new GemInstallViewModel(GemInstallStage.Result,
            kind == UpgradeFeedbackKind.Error ? preview?.WithoutChange() : preview, kind, message, ConfirmLabel);
}

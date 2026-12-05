/// <summary>Status line, caption and action visibility of the Waiting-state preparation footer.</summary>
public static class TownRaidPreparationFooterRules
{
    public const string Caption =
        "Equipos provisionales: siguen a las Party y se fijan al iniciar la expedición.";
    public const string LeaveLabel = "Abandonar";
    public const string StartLabel = "Iniciar Expedición";
    public const string WaitingForHostText = "Esperando al Host de la Raid";
    public const string WeaponRequiredMessage =
        "Necesitás un arma equipada para salir de expedición. Pedile una al Entrenador.";

    /// <summary>
    /// The one status line, by priority: a rejection/cancellation notice, a transient message (Código copiado),
    /// the awaiting-party lock, the launch status, a missing weapon and finally the readiness summary.
    /// Notices never replace the checklist or the roster; they only take this line, in <paramref name="noticeTone"/>
    /// (a refusal is a failure, a cancellation only a wait).
    /// </summary>
    public static TownRaidPreparationFooterStatus Resolve(
        in TownRaidPreparationPresentation presentation,
        string notice,
        string transientMessage,
        bool awaitingPartyCompletion,
        TownRaidPreparationTone noticeTone = TownRaidPreparationTone.Failed)
    {
        if (!string.IsNullOrEmpty(notice))
        {
            return new TownRaidPreparationFooterStatus(notice, noticeTone);
        }

        if (!string.IsNullOrEmpty(transientMessage))
        {
            return new TownRaidPreparationFooterStatus(transientMessage, TownRaidPreparationTone.Neutral);
        }

        if (awaitingPartyCompletion)
        {
            return new TownRaidPreparationFooterStatus(
                TownRaidPreparationView.AwaitingPartyCompletionMessage, TownRaidPreparationTone.Pending);
        }

        if (presentation.IsLaunching)
        {
            return TownRaidPreparationLaunchRules.FooterStatus(presentation);
        }

        if (!presentation.LocalReady &&
            presentation.LocalWeaponReadiness == TownRaidPreparationPresentation.WeaponReadiness.Missing)
        {
            return new TownRaidPreparationFooterStatus(WeaponRequiredMessage, TownRaidPreparationTone.Failed);
        }

        int total = presentation.Members?.Count ?? 0;
        int missing = total - TownRaidPreparationPanelRules.ReadyCount(presentation);
        if (missing > 0)
        {
            return new TownRaidPreparationFooterStatus(
                "No se puede iniciar: " + DescribeMissing(presentation.LocalReady, missing),
                TownRaidPreparationTone.Pending);
        }

        return new TownRaidPreparationFooterStatus(
            presentation.IsHost
                ? "Todos listos. Podés iniciar la expedición."
                : "Todos listos. Falta que el Host inicie la expedición.",
            TownRaidPreparationTone.Ready);
    }

    /// <summary>The footer caption: the provisional-teams rule while Waiting, the fixed-teams rule while launching.</summary>
    public static string CaptionFor(in TownRaidPreparationPresentation presentation) =>
        presentation.IsLaunching ? TownRaidPreparationLaunchRules.FooterCaption : Caption;

    public static string ReadyButtonLabel(bool localReady) => localReady ? "Cancelar Listo" : "Estoy Listo";

    public static bool ShowStartButton(in TownRaidPreparationPresentation presentation) => presentation.IsHost;

    public static bool ShowWaitingForHost(in TownRaidPreparationPresentation presentation) => !presentation.IsHost;

    private static string DescribeMissing(bool localReady, int missing)
    {
        if (localReady)
        {
            return missing == 1 ? "falta 1 participante." : $"faltan {missing} participantes.";
        }

        int others = missing - 1;
        return others == 0 ? "faltás vos." : $"faltás vos y {others} más.";
    }
}

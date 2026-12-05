/// <summary>
/// Texts, progress and the view switch of the launch of an expedition: the "Iniciando la expedición" overlay over the
/// locked panel and the "Conectando" view once every member confirmed. Everything derives from the presentation
/// (<see cref="TownRaidPreparationPresentation.IsLaunching"/>, the frozen teams and the members' launch
/// acknowledgements); nothing here is simulated. Pure; the waiting panel view only applies it.
/// </summary>
public static class TownRaidPreparationLaunchRules
{
    public const string Title = "Iniciando la expedición";
    public const string ConfirmCaption = "No cierres el juego. La preparación ya no se puede modificar.";
    public const string ConnectingTitle = "Conectando";
    public const string ConnectedCaption = "La expedición ya comenzó para todos los participantes.";
    public const string NoActionsCaption = "No hay acciones disponibles durante la conexión.";
    public const string FooterCaption = "Equipos fijados: ya no cambian aunque cambie una Party.";
    public const string LocalTeamFixedTitle = "Tu equipo · fijado";
    public const string OtherTeamsFixedTitle = "LOS DEMÁS EQUIPOS · FIJADOS";
    public const string ProgressTitle = "PROGRESO";
    public const string EquipmentReservedText = "Equipamiento reservado";
    public const string EnteringText = "Entrando a la expedición…";

    public static string TeamsFixedText(int teamCount, int participantCount)
    {
        string teams = teamCount == 1 ? "1 equipo" : $"{teamCount} equipos";
        string participants = participantCount == 1 ? "1 participante" : $"{participantCount} participantes";
        return (teamCount == 1 ? "El equipo quedó fijado: " : "Los equipos quedaron fijados: ") + teams + ", " + participants + ".";
    }

    public static string ConfirmingText(int acknowledged, int total) => $"Confirmando participantes: {acknowledged} de {total}";

    /// <summary>Fraction of the roster that confirmed, clamped to the bar.</summary>
    public static float ProgressFraction(int acknowledged, int total)
    {
        if (total <= 0 || acknowledged <= 0) return 0f;
        return acknowledged >= total ? 1f : (float)acknowledged / total;
    }

    /// <summary>Launching and every member confirmed: the "Conectando" view takes over.</summary>
    public static bool IsConnecting(in TownRaidPreparationPresentation presentation)
    {
        int total = presentation.Members?.Count ?? 0;
        return presentation.IsLaunching && total > 0 && presentation.AcknowledgedCount >= total;
    }

    public static string LocalTeamTitle(bool launching) =>
        launching ? LocalTeamFixedTitle : TownRaidPreparationPanelRules.LocalTeamTitle;

    public static string OtherTeamsTitle(bool launching) =>
        launching ? OtherTeamsFixedTitle : TownRaidPreparationPanelRules.OtherTeamsTitle;

    /// <summary>"Expedición iniciada por Brunhild." in the footer while the panel is locked.</summary>
    public static TownRaidPreparationFooterStatus FooterStatus(in TownRaidPreparationPresentation presentation) =>
        new($"Expedición iniciada por {TownRaidPreparationPanelRules.HostName(presentation)}.", TownRaidPreparationTone.Ready);

    /// <summary>
    /// The one-paragraph launch status of the flat text view (Editor source of the feedback tests): the overlay's title
    /// and confirmation count, or the connecting message once everybody confirmed.
    /// </summary>
    public static string SummaryText(in TownRaidPreparationPresentation presentation)
    {
        int total = presentation.Members?.Count ?? 0;
        if (!presentation.IsLaunching || total == 0) return string.Empty;
        return IsConnecting(presentation)
            ? $"{ConnectingTitle}. {ConnectedCaption}"
            : $"{Title}. {ConfirmingText(presentation.AcknowledgedCount, total)}";
    }

    /// <summary>"Raid 482 913 · 16 participantes".</summary>
    public static string ConnectingSubtitle(in TownRaidPreparationPresentation presentation)
    {
        int total = presentation.Members?.Count ?? 0;
        string participants = total == 1 ? "1 participante" : $"{total} participantes";
        return $"Raid {TownRaidPreparationPanelRules.FormatCode(presentation.Snapshot.RaidCode.Value)} · {participants}";
    }

    /// <summary>
    /// The three progress rows of "Conectando". A member acknowledges its launch only after its loadout reservation was
    /// created and persisted, so the local member's own acknowledgement is the real signal that its equipment is reserved.
    /// </summary>
    public static TownRaidPreparationChecklistItem[] ConnectingChecklist(in TownRaidPreparationPresentation presentation)
    {
        int total = presentation.Members?.Count ?? 0;
        int acknowledged = presentation.AcknowledgedCount;
        return new[]
        {
            new TownRaidPreparationChecklistItem(
                EquipmentReservedText,
                LocalAcknowledged(presentation) ? TownRaidPreparationTone.Ready : TownRaidPreparationTone.Pending),
            new TownRaidPreparationChecklistItem(
                $"Participantes confirmados: {acknowledged} de {total}",
                total > 0 && acknowledged >= total ? TownRaidPreparationTone.Ready : TownRaidPreparationTone.Pending),
            new TownRaidPreparationChecklistItem(EnteringText, TownRaidPreparationTone.Pending)
        };
    }

    private static bool LocalAcknowledged(in TownRaidPreparationPresentation presentation)
    {
        if (presentation.Members == null) return false;
        for (int index = 0; index < presentation.Members.Count; index++)
        {
            if (presentation.Members[index].IsLocal) return presentation.Members[index].LaunchAcknowledged;
        }

        return false;
    }
}

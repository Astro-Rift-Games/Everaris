/// <summary>
/// Texts and decisions of the no-preparation panel ("Tablón de la expedición": create or join a Raid by code) and its
/// "Tu Party" block. Pure; <see cref="TownRaidPreparationNoPreparationPanelView"/> only applies them.
/// </summary>
public static class TownRaidPreparationNoPreparationRules
{
    /// <summary>The underlying status of the panel while nothing needs the player's attention; the subtitle already says it.</summary>
    public const string DefaultStatus = "Creá una raid o ingresá el código de una sesión existente.";

    public const string Subtitle = "Creá una Raid o ingresá el código de una existente";
    public const string CreateTitle = "Crear una Raid";
    public const string CreateButtonLabel = "Crear Raid";
    public const string JoinTitle = "Unirse a una Raid";
    public const string CodeLabel = "Código de 6 números";
    public const string CodeHelper = "Te lo comparte quien creó la Raid.";
    public const string JoinButtonLabel = "Unirse con este código";
    public const string PartyTitle = "Tu Party";
    public const string PartyRule = "La Party no entra sola a la Raid: cada integrante se une con el código.";
    public const string ReconnectLabel = "Volver a la raid";
    public const string DiscardReconnectLabel = "Descartar reconexión";

    private const string UnresolvedLocalName = "Vos";
    private const string UnresolvedCompanionName = "Compañero";

    /// <summary>The explanation of creating a Raid, one entry per line.</summary>
    public static readonly string[] CreateLines =
    {
        "Vas a ser el Host de la Raid.",
        "Vas a recibir un código de 6 números para compartirlo con quien quieras.",
        $"Entran hasta {TownRaidPreparationRules.MaxMembers} participantes."
    };

    /// <summary>"Dúo con Kael", "Solo", or empty without a resolved Town party.</summary>
    public static string PartyHeadline(in TownRaidPreparationPartySummary summary) => summary.Kind switch
    {
        TownRaidPreparationPartySummaryKind.Duo => summary.CompanionDisplayName.Length > 0
            ? "Dúo con " + summary.CompanionDisplayName
            : TownRaidPreparationPanelRules.TeamKindLabel(TownRaidPreparationTeamKind.Duo),
        TownRaidPreparationPartySummaryKind.Solo => TownRaidPreparationPanelRules.TeamKindLabel(TownRaidPreparationTeamKind.Solo),
        _ => string.Empty
    };

    /// <summary>Without a resolved Town party the block is hidden rather than guessed.</summary>
    public static bool ShowParty(in TownRaidPreparationPartySummary summary) =>
        summary.Kind != TownRaidPreparationPartySummaryKind.None;

    public static int PortraitCount(in TownRaidPreparationPartySummary summary) => summary.Kind switch
    {
        TownRaidPreparationPartySummaryKind.Duo => 2,
        TownRaidPreparationPartySummaryKind.Solo => 1,
        _ => 0
    };

    /// <summary>"Aldric · vos"; an unresolved name reads just "Vos" (the marker would repeat it).</summary>
    public static string LocalPortraitLabel(in TownRaidPreparationPartySummary summary) =>
        summary.LocalDisplayName.Length > 0
            ? summary.LocalDisplayName + TownRaidPreparationPanelRules.LocalMarker
            : UnresolvedLocalName;

    public static string CompanionPortraitLabel(in TownRaidPreparationPartySummary summary) =>
        summary.CompanionDisplayName.Length > 0 ? summary.CompanionDisplayName : UnresolvedCompanionName;

    /// <summary>
    /// Whether <paramref name="status"/> deserves the notice line: the default hint is already the subtitle and the
    /// invalid-code message is shown under the code field itself.
    /// </summary>
    public static bool ShowsNotice(string status) =>
        !string.IsNullOrEmpty(status) && status != DefaultStatus && status != TownRaidPreparationCodeRules.InvalidCodeMessage;
}

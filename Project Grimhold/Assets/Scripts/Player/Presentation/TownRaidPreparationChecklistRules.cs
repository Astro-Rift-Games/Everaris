/// <summary>The "PARA INICIAR LA EXPEDICIÓN" checklist of the Waiting-state panel.</summary>
public static class TownRaidPreparationChecklistRules
{
    public const string Title = "PARA INICIAR LA EXPEDICIÓN";
    public const string ChangeLabel = "Cambiar";
    public const string WeaponText = "Tu arma equipada";

    public static TownRaidPreparationChecklistItem[] Build(in TownRaidPreparationPresentation presentation)
    {
        int total = presentation.Members?.Count ?? 0;
        int ready = TownRaidPreparationPanelRules.ReadyCount(presentation);
        return new[]
        {
            new TownRaidPreparationChecklistItem(WeaponText, WeaponTone(presentation.LocalWeaponReadiness)),
            new TownRaidPreparationChecklistItem(
                $"Participantes listos: {ready} de {total}",
                total > 0 && ready == total ? TownRaidPreparationTone.Ready : TownRaidPreparationTone.Pending),
            new TownRaidPreparationChecklistItem(
                $"Inicia el Host de la Raid: {TownRaidPreparationPanelRules.HostName(presentation)}",
                TownRaidPreparationTone.Neutral),
            // Friendly Fire is a setting, not a prerequisite: it never takes the failed or pending tone.
            new TownRaidPreparationChecklistItem(
                presentation.FriendlyFireEnabled ? "Fuego amigo: Activado" : "Fuego amigo: Desactivado",
                TownRaidPreparationTone.Neutral)
        };
    }

    /// <summary>Only the Host may change Friendly Fire, and only while the roster is still open.</summary>
    public static bool ShowFriendlyFireChange(in TownRaidPreparationPresentation presentation) =>
        presentation.CanToggleFriendlyFire;

    private static TownRaidPreparationTone WeaponTone(TownRaidPreparationPresentation.WeaponReadiness readiness) =>
        readiness switch
        {
            TownRaidPreparationPresentation.WeaponReadiness.Ready => TownRaidPreparationTone.Ready,
            TownRaidPreparationPresentation.WeaponReadiness.Missing => TownRaidPreparationTone.Failed,
            _ => TownRaidPreparationTone.Neutral
        };
}

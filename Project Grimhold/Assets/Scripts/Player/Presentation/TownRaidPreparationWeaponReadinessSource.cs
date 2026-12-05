/// <summary>
/// Where the "Tu arma equipada" checklist item comes from: the local profile's prepared equipment, read through the
/// application stash context. Readiness is judged only when the context serves the profile and the loot catalog exists;
/// until then it is <see cref="TownRaidPreparationPresentation.WeaponReadiness.Unknown"/> and the loadout is never read,
/// so polling it every Render while the services start costs one cheap check.
/// </summary>
public static class TownRaidPreparationWeaponReadinessSource
{
    /// <summary>Whether <paramref name="context"/> can say if <paramref name="localProfile"/> has a usable weapon prepared.</summary>
    public static bool CanJudge(ApplicationStashContext context, ProfileId localProfile) =>
        context != null && context.IsAvailable && context.Store != null && context.LoadoutService != null &&
        context.ProfileId == localProfile && context.Store.LootCatalog != null;

    public static TownRaidPreparationPresentation.WeaponReadiness Resolve(
        ApplicationStashContext context, ProfileId localProfile)
    {
        if (!CanJudge(context, localProfile)) return TownRaidPreparationPresentation.WeaponReadiness.Unknown;
        return TownRaidPreparationPresentation.ResolveWeaponReadiness(
            context.LoadoutService.GetPreparedEquipment(localProfile),
            context.Store.LootCatalog);
    }
}

/// <summary>
/// Pure rules for what an ability costs to start (Doc 25 section 8). Concentración reduces the Mana cost only: other
/// resources and the cooldown are never reduced by gems.
/// </summary>
public static class AbilityCostRules
{
    /// <summary>
    /// The cost to pay for an ability whose definition costs <paramref name="baseCost"/> of <paramref name="resource"/>.
    /// Mana is a float pool and its payment takes a float, so the Concentración reduction is applied exactly, without
    /// rounding: rounding up would leave the 3% Fragmento gem without effect on every ability that costs 33 Mana or less.
    /// The reduction is held between 0 and 100% (see <see cref="GemEffectRules.ApplyReduction"/>), so a cost never rises
    /// and a free ability stays free.
    /// </summary>
    public static float ResolveCost(AbilityResourceType resource, int baseCost, float focusReduction) =>
        resource == AbilityResourceType.Mana ? GemEffectRules.ApplyReduction(baseCost, focusReduction) : baseCost;
}

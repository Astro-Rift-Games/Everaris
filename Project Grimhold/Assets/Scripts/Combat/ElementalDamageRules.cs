/// <summary>
/// Pure elemental rules of an imbued weapon hit (Doc 25 section 10, TASK-367), with no Fusion or Unity state so they run on the State
/// Authority tick and under EditMode tests alike.
/// <para>
/// An imbued weapon assigns an element to the whole hit and adds no damage of its own: the hit keeps its amount and its physical or
/// magical type, and the target scales the amount once, before its mitigations, by
/// <c>D_adjusted = D_hit x affinity x (1 - resistance)</c>. The affinity is the PvE one of an enemy (a player has none, x1), the
/// resistance the capped elemental resistance of a player (an enemy has none). The target's mitigation chain (defense, gem
/// protection, shield block and the rest) then runs once on the adjusted amount. Nothing is floored here: a Normal affinity without
/// resistance gives back the amount bit for bit, fractional hits included, and rounding stays where the mitigation chain does it.
/// </para>
/// </summary>
public static class ElementalDamageRules
{
    public const float NormalAffinityMultiplier = GemImbuingRules.NormalAffinityMultiplier;

    /// <summary>True for a defined element; none and every undefined value are not an elemental component.</summary>
    public static bool IsValidComponent(ImbueElement element) => GemImbuingRules.GetElementToken(element) != null;

    /// <summary>The multiplier of an affinity; an undefined value reads as Normal (the configuration is reported by its owner).</summary>
    public static float GetAffinityMultiplier(ElementalAffinity affinity) => affinity switch
    {
        ElementalAffinity.Vulnerable => GemImbuingRules.VulnerableAffinityMultiplier,
        ElementalAffinity.Resistant => GemImbuingRules.ResistantAffinityMultiplier,
        ElementalAffinity.Immune => GemImbuingRules.ImmuneAffinityMultiplier,
        _ => GemImbuingRules.NormalAffinityMultiplier
    };

    /// <summary>
    /// The multiplier an imbued hit takes on a target: <c>affinityMultiplier x (1 - resistance)</c>. The resistance is clamped to 0 to
    /// <see cref="GemImbuingRules.ElementalResistanceCap"/> (a non-numeric value counts as none). An affinity multiplier that is not
    /// finite or is negative reads as Normal: the whole hit rides on this value, so a corrupt one must not erase it; only a real Immune (0)
    /// does.
    /// </summary>
    public static float GetMultiplier(float affinityMultiplier, float resistance)
    {
        bool isValid = !float.IsNaN(affinityMultiplier) && !float.IsInfinity(affinityMultiplier) && affinityMultiplier >= 0f;
        double affinity = isValid ? affinityMultiplier : NormalAffinityMultiplier;
        return (float)(affinity * (1d - ElementalResistanceRules.Cap(resistance)));
    }

    /// <summary>
    /// The request the target mitigates: the same hit with its amount scaled by <paramref name="multiplier"/> (see
    /// <see cref="GetMultiplier"/>). A request without an element is returned as it is, and so is any request when the multiplier is not a
    /// finite non-negative number. The damage type, knockback and every other field are untouched. The amount is not rounded.
    /// </summary>
    public static DamageRequest Adjust(in DamageRequest request, float multiplier)
    {
        if (!request.HasElementalComponent || float.IsNaN(multiplier) || float.IsInfinity(multiplier) || multiplier < 0f)
        {
            return request;
        }

        return request.WithAmount(request.Amount * multiplier);
    }
}

using System;

/// <summary>
/// Pure elemental damage rules of an imbued weapon hit (Doc 25 section 10, TASK-348 S3 and S4), with no Fusion or Unity state so
/// they run on the State Authority tick and under EditMode tests alike.
/// <para>
/// <c>D_elem = floor(D_hit_base x level percent x affinity x (1 - resistance))</c>. <c>D_hit_base</c> is the weapon hit amount of the
/// request itself, already scaled by attributes (and by any Empower or friendly-fire multiplier), before the target's mitigation.
/// The attacker only carries the element and the level; the target resolves the amount with its own affinity and resistance, so
/// physical and magic defense, gem protection and every other defense layer never touch it.
/// </para>
/// The floor follows Doc 09 section 8.3 (assumption A1). It is computed in double with the table percentages taken at their
/// decimal value, then floored with a tolerance for binary noise, so a product that is an exact integer in decimal (25 x 12% = 3)
/// never drops a unit.
/// </summary>
public static class ElementalDamageRules
{
    public const float NormalAffinityMultiplier = GemImbuingRules.NormalAffinityMultiplier;

    // Absorbs the error of the last binary digits only; no real product lies within it of an integer without being one.
    private const double FloorTolerance = 1e-6;

    /// <summary>True for a defined element and a level 1 to 4; every other pair is not an elemental component.</summary>
    public static bool IsValidComponent(ImbueElement element, int level) =>
        GemImbuingRules.GetElementToken(element) != null &&
        level >= EquipmentImbue.MinLevel && level <= EquipmentImbue.MaxLevel;

    /// <summary>
    /// The unfloored elemental base of a hit: <c>hitAmount x level percent</c>. Zero for a level outside 1 to 4 and for an amount
    /// that is not finite and positive.
    /// </summary>
    public static float GetElementalBase(float hitAmount, int level) => (float)GetBase(hitAmount, level);

    /// <summary>The multiplier of an affinity; an undefined value reads as Normal (the configuration is reported by its owner).</summary>
    public static float GetAffinityMultiplier(ElementalAffinity affinity) => affinity switch
    {
        ElementalAffinity.Vulnerable => GemImbuingRules.VulnerableAffinityMultiplier,
        ElementalAffinity.Resistant => GemImbuingRules.ResistantAffinityMultiplier,
        ElementalAffinity.Immune => GemImbuingRules.ImmuneAffinityMultiplier,
        _ => GemImbuingRules.NormalAffinityMultiplier
    };

    /// <summary>
    /// The elemental damage a target takes from one hit: <c>floor(hitAmount x percent x affinityMultiplier x (1 - resistance))</c>.
    /// The resistance is clamped to 0 to <see cref="GemImbuingRules.ElementalResistanceCap"/> (a non-numeric value counts as none);
    /// an affinity multiplier that is not finite and positive, a level outside 1 to 4 and an invalid amount all give zero.
    /// </summary>
    public static float Resolve(float hitAmount, int level, float affinityMultiplier, float resistance)
    {
        double elementalBase = GetBase(hitAmount, level);
        if (elementalBase <= 0d || float.IsNaN(affinityMultiplier) || float.IsInfinity(affinityMultiplier) ||
            affinityMultiplier <= 0f)
        {
            return 0f;
        }

        double value = elementalBase * affinityMultiplier * (1d - ElementalResistanceRules.Cap(resistance));
        return (float)Math.Floor(value + FloorTolerance);
    }

    /// <summary>The elemental damage of a request, or zero when it carries no elemental component.</summary>
    public static float Resolve(in DamageRequest request, float affinityMultiplier, float resistance) =>
        request.HasElementalComponent
            ? Resolve(request.Amount, request.ElementalLevel, affinityMultiplier, resistance)
            : 0f;

    /// <summary>
    /// The part of the damage that was actually applied which belongs to the elemental component, when less than the whole lands
    /// (the Health floor, the friendly-fire clamp, an exhausted Downed reserve): the mitigated base part is applied first and the
    /// elemental part takes what remains, never more than <paramref name="elementalDamage"/>. Everything that was applied beyond
    /// the base part is elemental; nothing is when the applied total does not reach the base part.
    /// </summary>
    public static float AppliedElementalPart(float appliedTotal, float baseDamage, float elementalDamage)
    {
        if (!(appliedTotal > 0f) || !(elementalDamage > 0f) || float.IsInfinity(appliedTotal))
        {
            return 0f;
        }

        float beyondBase = appliedTotal - Math.Max(0f, baseDamage);
        return beyondBase <= 0f ? 0f : Math.Min(beyondBase, elementalDamage);
    }

    private static double GetBase(float hitAmount, int level)
    {
        if (float.IsNaN(hitAmount) || float.IsInfinity(hitAmount) || hitAmount <= 0f)
        {
            return 0d;
        }

        // A float percentage widened to double carries its binary error (0.12f is 0.1199999973...); through decimal it is the
        // 7-digit value the table states.
        return hitAmount * (double)(decimal)GemImbuingRules.GetPercentForLevel(level);
    }
}

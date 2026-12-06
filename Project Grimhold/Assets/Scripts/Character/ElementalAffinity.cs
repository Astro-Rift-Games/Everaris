/// <summary>
/// PvE affinity of an enemy against one element (Doc 25 section 10): Vulnerable x2, Normal x1, Resistant x0.5, Immune x0. The
/// multipliers live in <see cref="GemImbuingRules"/>; <see cref="ElementalDamageRules.GetAffinityMultiplier"/> maps them.
/// <see cref="Normal"/> is the zero value on purpose: a serialized profile that was never edited, and a prefab saved before this
/// field existed, read Normal for every element until Game Design assigns values (GD-28, FIX-162).
/// </summary>
public enum ElementalAffinity
{
    Normal = 0,
    Vulnerable = 1,
    Resistant = 2,
    Immune = 3
}

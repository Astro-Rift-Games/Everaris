using System;
using UnityEngine;

/// <summary>
/// The affinity of an enemy against each of the four elements (Doc 25 section 10, TASK-348 S4): serialized configuration on the
/// enemy, Normal for every element until Game Design assigns values (GD-28, FIX-162). An enemy has affinity only: its resistance
/// term is always zero. The profile answers the multiplier the whole imbued hit takes (TASK-367), never a damage amount.
/// </summary>
[Serializable]
public struct ElementalAffinityProfile
{
    [SerializeField] private ElementalAffinity _fire;
    [SerializeField] private ElementalAffinity _ice;
    [SerializeField] private ElementalAffinity _lightning;
    [SerializeField] private ElementalAffinity _toxic;

    public ElementalAffinityProfile(
        ElementalAffinity fire, ElementalAffinity ice, ElementalAffinity lightning, ElementalAffinity toxic)
    {
        _fire = fire;
        _ice = ice;
        _lightning = lightning;
        _toxic = toxic;
    }

    /// <summary>The affinity against an element; no element (or an undefined one) is Normal.</summary>
    public readonly ElementalAffinity GetAffinity(ImbueElement element) => element switch
    {
        ImbueElement.Fire => _fire,
        ImbueElement.Ice => _ice,
        ImbueElement.Lightning => _lightning,
        ImbueElement.Toxic => _toxic,
        _ => ElementalAffinity.Normal
    };

    /// <summary>
    /// The multiplier an imbued hit of this element takes on this enemy (Doc 25 section 10): its affinity multiplier, with no
    /// resistance term (enemies have none). No element and an undefined affinity read as Normal (x1).
    /// </summary>
    public readonly float GetMultiplier(ImbueElement element) =>
        ElementalDamageRules.GetMultiplier(ElementalDamageRules.GetAffinityMultiplier(GetAffinity(element)), 0f);

    /// <summary>Whether every element holds a defined affinity; an undefined one is a configuration error.</summary>
    public readonly bool TryValidate(out string error)
    {
        if (!IsDefined(_fire) || !IsDefined(_ice) || !IsDefined(_lightning) || !IsDefined(_toxic))
        {
            error = "Elemental affinity profile holds an undefined affinity.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsDefined(ElementalAffinity affinity) => Enum.IsDefined(typeof(ElementalAffinity), affinity);
}

using System;
using UnityEngine;

/// <summary>
/// The affinity of an enemy against each of the four elements (Doc 25 section 10, TASK-348 S4): serialized configuration on the
/// enemy, Normal for every element until Game Design assigns values (GD-28, FIX-162). An enemy has affinity only: its resistance
/// term is always zero.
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

    /// <summary>
    /// The elemental damage this profile lets through for one hit: the request's elemental base times the affinity multiplier, floored
    /// (no resistance, enemies have none). <paramref name="isImmuneToHitByState"/> is true when the enemy's current state makes it
    /// immune to the hit's damage type (the base part resolves to zero for a positive amount, as the Specter rules do while it is
    /// incorporeal or fading): the elemental component is then zero too, so an imbued weapon cannot bypass a state immunity
    /// (TASK-348 assumption A4).
    /// </summary>
    public readonly float ResolveDamage(in DamageRequest request, bool isImmuneToHitByState)
    {
        if (!request.HasElementalComponent || isImmuneToHitByState)
        {
            return 0f;
        }

        return ElementalDamageRules.Resolve(
            request,
            ElementalDamageRules.GetAffinityMultiplier(GetAffinity(request.ElementalElement)),
            0f);
    }

    private static bool IsDefined(ElementalAffinity affinity) => Enum.IsDefined(typeof(ElementalAffinity), affinity);
}

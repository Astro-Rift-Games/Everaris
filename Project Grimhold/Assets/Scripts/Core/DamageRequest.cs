using UnityEngine;

/// <summary>
/// Contiene la información de una solicitud para aplicar daño.
/// Es inmutable y no contiene estado mutable en tiempo de ejecución.
/// </summary>
public readonly struct DamageRequest
{
    /// <summary>Optional presentation metadata; never used by damage resolution.</summary>
    public WeaponAttackTag WeaponTag { get; }
    public EntityId AttackerId { get; }
    public EntityId TargetId { get; }
    public float Amount { get; }
    /// <summary>Resolved initial-team direct damage; protects normal and Downed HP.</summary>
    public bool IsAllyDirectDamage { get; }
    public DamageType DamageType { get; }
    public Vector2 Direction { get; }
    public Vector2 HitPoint { get; }
    public int SimulationTick { get; }
    /// <summary>Supporter of an empowered basic attack. Abilities leave this unset.</summary>
    public RaidParticipantId EmpowerSourceId { get; }

    /// <summary>
    /// Knockback power (PE original, Doc 18), converted to displacement by KnockbackCurveConfig after RE mitigation.
    /// A value of 0 produces no knockback. Clamped to [0, ∞).
    /// </summary>
    public float KnockbackForce { get; }

    /// <summary>
    /// Environmental hazard applying this damage (Doc 19 §8.1); default when not hazard damage. The direct
    /// source stays the environment; the target resolves any indirect causal pusher from this id.
    /// </summary>
    public EntityId EnvironmentalHazardId { get; }

    /// <summary>
    /// True for unmitigated environmental TrueDamage such as fall damage (Doc 24 §8) that must never be
    /// blocked or scaled by friendly-fire rules even when an ally caused the push.
    /// </summary>
    public bool BypassFriendlyFire { get; }

    /// <summary>
    /// Element of the imbued weapon this hit comes from (TASK-348); <see cref="ImbueElement.None"/> for every other hit. The hit keeps its amount: the target scales it by its affinity and resistance (TASK-367). Only a
    /// player weapon hit (melee or projectile) carries it: abilities, hazards, traps and enemies never do.
    /// </summary>
    public ImbueElement ElementalElement { get; }

    /// <summary>Optional hybrid secondary magical damage component resolved independently from physical corporeity.</summary>
    public float SecondaryMagicalAmount { get; }

    /// <summary>Optional element carried by <see cref="SecondaryMagicalAmount"/>.</summary>
    public ImbueElement SecondaryElementalElement { get; }

    /// <summary>True when the hit carries an elemental component: a defined element.</summary>
    public bool HasElementalComponent => ElementalElement != ImbueElement.None;

    /// <summary>True when the hit carries a hybrid secondary magical component.</summary>
    public bool HasSecondaryMagicalComponent => SecondaryMagicalAmount > 0f;

    /// <summary>
    /// The same hit with another amount: every other field is copied as it is (no renormalization, no clamping), including the
    /// knockback, which is not scaled with the amount. The target mitigates the elemental adjustment of an imbued hit on this copy.
    /// </summary>
    public DamageRequest WithAmount(float amount) => new DamageRequest(this, amount);

    private DamageRequest(in DamageRequest source, float amount)
    {
        WeaponTag = source.WeaponTag;
        AttackerId = source.AttackerId;
        TargetId = source.TargetId;
        Amount = amount;
        IsAllyDirectDamage = source.IsAllyDirectDamage;
        DamageType = source.DamageType;
        Direction = source.Direction;
        HitPoint = source.HitPoint;
        SimulationTick = source.SimulationTick;
        EmpowerSourceId = source.EmpowerSourceId;
        KnockbackForce = source.KnockbackForce;
        EnvironmentalHazardId = source.EnvironmentalHazardId;
        BypassFriendlyFire = source.BypassFriendlyFire;
        ElementalElement = source.ElementalElement;
        if (source.SecondaryMagicalAmount > 0f && source.Amount > 0f)
        {
            SecondaryMagicalAmount = source.SecondaryMagicalAmount * (amount / source.Amount);
        }
        else
        {
            SecondaryMagicalAmount = source.SecondaryMagicalAmount;
        }
        SecondaryElementalElement = source.SecondaryElementalElement;
    }

    public DamageRequest(
        EntityId attackerId,
        EntityId targetId,
        float amount,
        DamageType damageType,
        Vector2 direction,
        Vector2 hitPoint,
        int simulationTick,
        float knockbackForce = 0f,
        bool isAllyDirectDamage = false,
        RaidParticipantId empowerSourceId = default,
        EntityId environmentalHazardId = default,
        WeaponAttackTag weaponTag = default,
        bool bypassFriendlyFire = false,
        ImbueElement elementalElement = ImbueElement.None,
        float secondaryMagicalAmount = 0f,
        ImbueElement secondaryElementalElement = ImbueElement.None)
    {
        WeaponTag = weaponTag;
        AttackerId     = attackerId;
        TargetId       = targetId;
        Amount         = amount;
        IsAllyDirectDamage = isAllyDirectDamage;
        DamageType     = damageType;
        Direction      = direction.normalized;
        HitPoint       = hitPoint;
        SimulationTick = simulationTick;
        EmpowerSourceId = empowerSourceId;
        KnockbackForce = Mathf.Max(0f, knockbackForce);
        EnvironmentalHazardId = environmentalHazardId;
        BypassFriendlyFire = bypassFriendlyFire;
        // An undefined element is no elemental component.
        ElementalElement = ElementalDamageRules.IsValidComponent(elementalElement) ? elementalElement : ImbueElement.None;
        SecondaryMagicalAmount = !float.IsNaN(secondaryMagicalAmount) && !float.IsInfinity(secondaryMagicalAmount) && secondaryMagicalAmount > 0f
            ? secondaryMagicalAmount
            : 0f;
        SecondaryElementalElement = ElementalDamageRules.IsValidComponent(secondaryElementalElement)
            ? secondaryElementalElement
            : ImbueElement.None;
    }
}

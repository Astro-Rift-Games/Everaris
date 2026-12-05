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
    /// Element of the imbued weapon this hit comes from (TASK-348); <see cref="ImbueElement.None"/> for every other hit. Only a
    /// player weapon hit (melee or projectile) carries it: abilities, hazards, traps and enemies never do.
    /// </summary>
    public ImbueElement ElementalElement { get; }

    /// <summary>Imbuing level 1 to 4 of <see cref="ElementalElement"/>; zero when the hit has no elemental component.</summary>
    public int ElementalLevel { get; }

    /// <summary>True when the hit carries an elemental component: a defined element and a level 1 to 4.</summary>
    public bool HasElementalComponent => ElementalLevel != 0;

    /// <summary>
    /// The elemental base of the hit: <see cref="Amount"/> times the level percentage, before the target's affinity and resistance.
    /// It follows <see cref="Amount"/> on purpose, so every multiplier the hit gets after the attacker built it (Empower, the
    /// friendly-fire multiplier of the resolver) scales the elemental component with it. Zero without an elemental component.
    /// </summary>
    public float ElementalBase => HasElementalComponent
        ? ElementalDamageRules.GetElementalBase(Amount, ElementalLevel)
        : 0f;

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
        int elementalLevel = 0)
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
        // A pair that is not a valid element and level is no elemental component, never a partial one.
        bool hasElementalComponent = ElementalDamageRules.IsValidComponent(elementalElement, elementalLevel);
        ElementalElement = hasElementalComponent ? elementalElement : ImbueElement.None;
        ElementalLevel = hasElementalComponent ? elementalLevel : 0;
    }
}

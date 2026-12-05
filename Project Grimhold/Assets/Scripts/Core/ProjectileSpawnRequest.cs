using Fusion;
using UnityEngine;

/// <summary>
/// Representa una solicitud inmutable para generar un proyectil.
/// Contiene únicamente datos pertenecientes al core de simulación.
/// </summary>
public readonly struct ProjectileSpawnRequest
{
    /// <summary>Optional player weapon presentation identity; unrelated to flight rules.</summary>
    public WeaponAttackTag WeaponTag { get; }
    public EntityId OwnerId { get; }
    public Vector2 Origin { get; }
    public Vector2 Direction { get; }
    public float Damage { get; }
    public DamageType DamageType { get; }
    public float Speed { get; }
    public float LifetimeSeconds { get; }
    public float MaximumRange { get; }
    public int SimulationTick { get; }
    // Optional committed projectile configuration. Legacy consumers still use the spawner's config.
    public NetworkPrefabRef ProjectilePrefab { get; }
    public int ImpactLayerMask { get; }
    // Explicit opt-ins; existing weapon/enemy requests retain bounded, all-damageable impacts.
    public bool IsUnbounded { get; }
    public bool EnemyOnly { get; }

    /// <summary>
    /// Environmental hazard originating this projectile (Doc 19 §8.1, TASK-247, FIX-89); default for weapon/creature shots.
    /// Forwarded to <see cref="DamageRequest.EnvironmentalHazardId"/> on impact for causal attribution.
    /// </summary>
    public EntityId EnvironmentalHazardId { get; }

    /// <summary>
    /// Knockback power (PE original, Doc 18), converted to displacement by KnockbackCurveConfig after RE mitigation.
    /// Stored in the projectile's networked state and forwarded to the
    /// <see cref="DamageRequest"/> when the projectile hits a damageable entity.
    /// </summary>
    public float KnockbackForce { get; }

    /// <summary>
    /// Element of the imbued weapon that fired this projectile (TASK-348); <see cref="ImbueElement.None"/> for every other
    /// projectile (enemies, traps, abilities). Committed when the shot is fired, so a later weapon change cannot alter it.
    /// </summary>
    public ImbueElement ElementalElement { get; }

    /// <summary>Imbuing level 1 to 4 of <see cref="ElementalElement"/>; zero without an elemental component.</summary>
    public int ElementalLevel { get; }

    public bool HasElementalComponent => ElementalLevel != 0;

    public ProjectileSpawnRequest(
        EntityId ownerId,
        Vector2 origin,
        Vector2 direction,
        float damage,
        DamageType damageType,
        float speed,
        float lifetimeSeconds,
        float maximumRange,
        int simulationTick,
        float knockbackForce = 0f,
        NetworkPrefabRef projectilePrefab = default,
        int impactLayerMask = 0,
        bool isUnbounded = false,
        bool enemyOnly = false,
        WeaponAttackTag weaponTag = default,
        EntityId environmentalHazardId = default,
        ImbueElement elementalElement = ImbueElement.None,
        int elementalLevel = 0)
    {
        WeaponTag = weaponTag;
        OwnerId        = ownerId;
        Origin         = origin;
        Direction      = direction.sqrMagnitude > 0f ? direction.normalized : Vector2.zero;
        Damage         = damage;
        DamageType     = damageType;
        Speed          = speed;
        LifetimeSeconds = lifetimeSeconds;
        MaximumRange   = maximumRange;
        SimulationTick = simulationTick;
        KnockbackForce = Mathf.Max(0f, knockbackForce);
        ProjectilePrefab = projectilePrefab;
        ImpactLayerMask = impactLayerMask;
        IsUnbounded = isUnbounded;
        EnemyOnly = enemyOnly;
        EnvironmentalHazardId = environmentalHazardId;
        // A pair that is not a valid element and level is no elemental component at all, never a partial one.
        bool hasElementalComponent = ElementalDamageRules.IsValidComponent(elementalElement, elementalLevel);
        ElementalElement = hasElementalComponent ? elementalElement : ImbueElement.None;
        ElementalLevel = hasElementalComponent ? elementalLevel : 0;
    }

    public bool TryValidate() =>
        AttackTiming.IsFinite(Origin) && AttackTiming.IsFinite(Direction) && Direction.sqrMagnitude > 0.0001f &&
        AttackTiming.IsFinite(Damage) && Damage > 0f && System.Enum.IsDefined(typeof(DamageType), DamageType) &&
        AttackTiming.IsFinite(Speed) && Speed > 0f &&
        AttackTiming.IsFinite(LifetimeSeconds) && (IsUnbounded ? LifetimeSeconds >= 0f : LifetimeSeconds > 0f) &&
        AttackTiming.IsFinite(MaximumRange) && (IsUnbounded ? MaximumRange >= 0f : MaximumRange > 0f) &&
        AttackTiming.IsFinite(KnockbackForce) && KnockbackForce >= 0f;
}

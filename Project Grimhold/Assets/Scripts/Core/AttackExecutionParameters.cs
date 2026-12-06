using System;
using UnityEngine;

/// <summary>
/// Local resolved statistics consumed by one attack executor.
/// Equipment derives this locally. An accepted ranged shot copies only required values into
/// its network snapshot; the mutable executor and shared configuration are never replicated.
/// </summary>
[Serializable]
public struct AttackExecutionParameters
{
    [SerializeField, Min(0f)] private float _damage;
    [SerializeField] private DamageType _damageType;
    [SerializeField, Min(0f)] private float _cooldownSeconds;
    [SerializeField, Min(0f)] private float _range;
    [SerializeField, Min(0f)] private float _knockbackForce;

    [SerializeField, Min(0f)] private float _releaseDelaySeconds;
    [SerializeField] private bool _hasProjectileSpawnDistance;
    [SerializeField, Min(0f)] private float _projectileSpawnDistance;
    [SerializeField] private bool _wearsBreakableFloorAsHeavyAttack;

    // Runtime only, never serialized: Equipment derives the weapon's elemental imbuing locally (TASK-348), so a prefab's
    // _defaultParameters keep exactly the fields they had and read "no imbuing".
    [NonSerialized] private ImbueElement _imbueElement;
    [NonSerialized] private int _imbueLevel;

    /// <summary>
    /// Element of the imbued weapon these parameters belong to (TASK-348); <see cref="ImbueElement.None"/> for an enemy, a trap or a
    /// weapon without an imbuing. An accepted swing or shot copies it into its own release so it never follows the shared executor.
    /// </summary>
    public ImbueElement ImbueElement => _imbueElement;

    /// <summary>Imbuing level 1 to 4 of <see cref="ImbueElement"/>; zero without an imbuing.</summary>
    public int ImbueLevel => _imbueLevel;

    public float ReleaseDelaySeconds => _releaseDelaySeconds;

    /// <summary>
    /// Whether the equipped weapon owns where its projectile leaves from. Without it the ranged config's spawn
    /// offset applies, as it does for enemies and traps.
    /// </summary>
    public bool HasProjectileSpawnDistance => _hasProjectileSpawnDistance;

    /// <summary>Distance along the aim from the attack origin to the projectile spawn. Meaningful only when set.</summary>
    public float ProjectileSpawnDistance => _projectileSpawnDistance;
    public float Damage => _damage;
    public DamageType DamageType => _damageType;
    public float CooldownSeconds => _cooldownSeconds;
    public float Range => _range;
    /// <summary>Knockback power (PE original, Doc 18), converted by KnockbackCurveConfig after RE mitigation.</summary>
    public float KnockbackForce => _knockbackForce;

    /// <summary>
    /// Whether melee swings using these parameters count as heavy attacks that wear breakable floors
    /// (-3 integrity) and emit HeavyImpact noise (Doc 24 §3.1, §9.1).
    /// </summary>
    public bool WearsBreakableFloorAsHeavyAttack => _wearsBreakableFloorAsHeavyAttack;

    public AttackExecutionParameters(
        float damage,
        DamageType damageType,
        float cooldownSeconds,
        float range,
        float knockbackForce,
        float releaseDelaySeconds = 0f,
        float? projectileSpawnDistance = null,
        bool wearsBreakableFloorAsHeavyAttack = false,
        ImbueElement imbueElement = ImbueElement.None,
        int imbueLevel = 0)
    {
        _hasProjectileSpawnDistance = projectileSpawnDistance.HasValue;
        _projectileSpawnDistance = projectileSpawnDistance ?? 0f;
        _damage = damage;
        _damageType = damageType;
        _cooldownSeconds = cooldownSeconds;
        _range = range;
        _knockbackForce = knockbackForce;
        _releaseDelaySeconds = releaseDelaySeconds;
        _wearsBreakableFloorAsHeavyAttack = wearsBreakableFloorAsHeavyAttack;
        // A pair that is not a valid element and level is no imbuing at all, never half of one.
        bool imbued = ElementalDamageRules.IsValidComponent(imbueElement, imbueLevel);
        _imbueElement = imbued ? imbueElement : ImbueElement.None;
        _imbueLevel = imbued ? imbueLevel : 0;
    }

    public bool TryValidate(out string error)
    {
        if (!IsFinite(_releaseDelaySeconds) || _releaseDelaySeconds < 0f)
        {
            error = "Release delay must be finite and non-negative.";
            return false;
        }

        if (_hasProjectileSpawnDistance && (!IsFinite(_projectileSpawnDistance) || _projectileSpawnDistance < 0f))
        {
            error = "Projectile spawn distance must be finite and non-negative.";
            return false;
        }

        if (!IsFinite(_damage) || _damage <= 0f)
        {
            error = $"{nameof(Damage)} must be finite and greater than zero (current: {_damage}).";
            return false;
        }

        if (!IsFinite(_cooldownSeconds) || _cooldownSeconds < 0f)
        {
            error = $"{nameof(CooldownSeconds)} must be finite and non-negative (current: {_cooldownSeconds}).";
            return false;
        }

        if (!Enum.IsDefined(typeof(DamageType), _damageType))
        {
            error = $"{nameof(DamageType)} has an unsupported value (current: {(int)_damageType}).";
            return false;
        }

        if (!IsFinite(_range) || _range <= 0f)
        {
            error = $"{nameof(Range)} must be finite and greater than zero (current: {_range}).";
            return false;
        }

        if (!IsFinite(_knockbackForce) || _knockbackForce < 0f)
        {
            error = $"{nameof(KnockbackForce)} must be finite and non-negative (current: {_knockbackForce}).";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsFinite(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value);
}

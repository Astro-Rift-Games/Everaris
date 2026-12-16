using UnityEngine;

/// <summary>
/// Concrete strategy for ranged attacks.
/// Translates an <see cref="AttackRequest"/> into a <see cref="ProjectileSpawnRequest"/>
/// and delegates creation to the projectile spawner.
/// Entity-type agnostic: works for both Player and Enemy entities since it resolves
/// dependencies through the GameObject hierarchy and delegates to interface-based components.
/// </summary>
[DisallowMultipleComponent]
public sealed class RangedAttack : MonoBehaviour, IAttack
{
    [Header("Configuration")]
    [SerializeField]
    private RangedAttackConfig _config;

    [SerializeField]
    private AttackExecutionParameters _defaultParameters;

    [Header("Support Components")]
    [SerializeField]
    private MonoBehaviour _projectileSpawnerSource;

    private IProjectileSpawner _projectileSpawner;
    private AttackExecutionParameters _runtimeParameters;
    private bool _isValid;

    public AttackType Type => AttackType.Ranged;
    public float CooldownSeconds => _runtimeParameters.CooldownSeconds;
    public AttackInputMode InputMode => _config != null ? _config.InputMode : AttackInputMode.Press;

    /// <summary>
    /// Captures a player wind-up without spawning. Executor reconfiguration cannot mutate it. The committed
    /// projectile damage is the weapon damage scaled by <paramref name="damageMultiplier"/> at acceptance, so the
    /// fired projectile keeps it whatever happens during the wind-up or flight.
    /// </summary>
    public bool TryAcceptRelease(in AttackRequest request, float deltaTime, out RangedAttackRelease release,
        float? releaseDelayOverrideSeconds = null, float damageMultiplier = 1f)
    {
        release = default;
        if (!AttackTiming.IsFinite(damageMultiplier) || damageMultiplier < 0f ||
            !(_isValid || TryInitialize()) ||
            !release.TryAccept(request, _config, _runtimeParameters, deltaTime, releaseDelayOverrideSeconds))
        {
            return false;
        }

        release.Damage *= damageMultiplier;
        return true;
    }

    private void Awake()
    {
        _runtimeParameters = _defaultParameters;
        CacheDependencies();
    }

    private void CacheDependencies()
    {
        if (_projectileSpawnerSource != null)
        {
            _projectileSpawner = _projectileSpawnerSource as IProjectileSpawner;
        }

        if (_projectileSpawner == null)
        {
            _projectileSpawner = GetComponent<IProjectileSpawner>() ?? GetComponentInChildren<IProjectileSpawner>() ?? GetComponentInParent<IProjectileSpawner>();
            if (_projectileSpawner == null)
            {
                _projectileSpawner = FindAnyObjectByType<FusionProjectileSpawner>(FindObjectsInactive.Exclude);
            }
            if (_projectileSpawner is MonoBehaviour spawnerMb)
            {
                _projectileSpawnerSource = spawnerMb;
            }
        }
    }

    private bool TryInitialize()
    {
        CacheDependencies();
        _isValid = ValidateDependencies();
        return _isValid;
    }

    /// <summary>
    /// Applies an equipped weapon's ranged configuration to the existing strategy.
    /// </summary>
    public bool TryConfigure(RangedAttackConfig config, in AttackExecutionParameters parameters)
    {
        _config = config;
        _runtimeParameters = parameters;
        CacheDependencies();
        _isValid = ValidateDependencies();
        return _isValid;
    }

    private bool ValidateDependencies()
    {
        if (_config == null)
        {
            Debug.LogError($"{nameof(RangedAttack)}: Missing RangedAttackConfig on GameObject {gameObject.name}.", this);
            return false;
        }

        if (!_config.TryValidate(out string error))
        {
            Debug.LogError($"{nameof(RangedAttack)}: Invalid configuration on GameObject {gameObject.name}. Error: {error}", this);
            return false;
        }

        if (!_runtimeParameters.TryValidate(out string parameterError))
        {
            Debug.LogError($"{nameof(RangedAttack)}: Invalid runtime parameters on GameObject {gameObject.name}. Error: {parameterError}", this);
            return false;
        }

        if (_projectileSpawner == null)
        {
            Debug.LogError($"{nameof(RangedAttack)}: Projectile spawner component does not implement {nameof(IProjectileSpawner)} on GameObject {gameObject.name}.", this);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Executes the ranged attack strategy authoritatively on the State Authority.
    /// Builds the projectile spawn request and delegates it to the spawner.
    /// </summary>
    public AttackResult Execute(in AttackRequest request)
    {
        if (!_isValid && !TryInitialize())
        {
            return AttackResult.Rejected(
                AttackFailureReason.MissingConfiguration);
        }

        // Validate attack direction
        if (!AttackTiming.IsFinite(request.Origin) ||
            !PlayerAimMath.TryNormalizeDirection(request.Direction, out Vector2 normalizedDirection))
        {
            return AttackResult.Rejected(
                AttackFailureReason.InvalidDirection);
        }

        Vector2 projectileOrigin =
            request.Origin +
            normalizedDirection *
            (_runtimeParameters.HasProjectileSpawnDistance
                ? _runtimeParameters.ProjectileSpawnDistance
                : _config.ProjectileSpawnOffset);

        ProjectileSpawnRequest spawnRequest =
            new ProjectileSpawnRequest(
                request.AttackerId,
                projectileOrigin,
                normalizedDirection,
                _runtimeParameters.Damage,
                _runtimeParameters.DamageType,
                _config.ProjectileSpeed,
                _config.LifetimeSeconds,
                _runtimeParameters.Range,
                request.SimulationTick,
                _runtimeParameters.KnockbackForce,
                _config.ProjectilePrefab,
                _config.ImpactLayerMask.value,
                elementalElement: _runtimeParameters.ImbueElement,
                lockSameElevationTrajectory: _config.LockSameElevationTrajectory);

        ProjectileSpawnResult spawnResult =
            _projectileSpawner.Spawn(in spawnRequest);

        return spawnResult.WasSpawned
            ? AttackResult.Executed()
            : AttackResult.Rejected(
                AttackFailureReason.ExecutionFailed);
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        CacheDependencies();
        _isValid = false;
    }
#endif
}

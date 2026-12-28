using Fusion;
using UnityEngine;

/// <summary>
/// Abstract base class for all game characters (Players, Enemies, and NPCs).
/// Implements the identity and damage contracts under an authoritative network model.
///
/// This class is part of the network and gameplay integration layer.
/// Manages the health, lifecycle, and death of the networked entity.
/// </summary>
[DisallowMultipleComponent]
public abstract class CharacterBase : NetworkBehaviour, ICharacter, IDamageable, IHealable, IKnockbackReceiver
{
    [Header("Health Configuration")]
    [SerializeField, Min(0.1f)]
    private float _maxHealth = 100f;

    [Header("Damage Collision")]
    [SerializeField]
    private Collider2D[] _damageHitboxes;

    private Collider2D[] _cachedColliders;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;

    /// <summary>
    /// Cached knockback motor resolved in <see cref="Awake"/>.
    /// May be null for characters whose movement controller does not implement
    /// <see cref="IKnockbackMotor"/> (e.g., future non-moveable character types).
    /// </summary>
    private IKnockbackMotor _knockbackMotor;

    [Networked]
    public float Health { get; protected set; }

    /// <summary>
    /// Gets the effective maximum health for this character.
    /// This value is derived locally and is not duplicated network state.
    /// </summary>
    public float MaxHealth => ResolveMaximumHealth();

    /// <summary>
    /// Stable entity identifier in the gameplay core.
    /// Mapped from the network identifier assigned by Photon Fusion.
    /// </summary>
    public new EntityId Id => new EntityId(unchecked((int)Object.Id.Raw));

    /// <summary>
    /// Indicates whether the character is currently alive.
    /// </summary>
    public virtual bool IsAlive => Object != null && Object.IsValid ? Health > 0f : true;

    /// <summary>
    /// Indicates whether the character can receive damage at this moment.
    /// Can be overridden to apply temporary invulnerability states.
    /// </summary>
    public virtual bool CanReceiveDamage => IsAlive;

    /// <summary>
    /// Indicates whether conventional healing may restore Health at this moment.
    /// Can be overridden by states that reject healing (e.g. Downed).
    /// </summary>
    protected virtual bool CanReceiveHealing => IsAlive;

    protected virtual void Awake()
    {
        _cachedColliders = GetComponentsInChildren<Collider2D>(true);
        _knockbackMotor  = GetComponent<IKnockbackMotor>();
    }

    /// <summary>
    /// Initializes character state on the network and registers it with the EntityRegistry.
    /// </summary>
    public override void Spawned()
    {
        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            Health = ResolveMaximumHealth();
        }

        // Keep identity mapped through every collider, but expose only the configured
        // body hitboxes to damage queries so movement collision cannot receive hits.
        _registry = Runner.GetComponent<EntityRegistry>();
        if (_registry != null)
        {
            _registeredId = Id;
            _isRegistered = _registry.TryRegisterDamageable(
                _registeredId,
                this,
                _cachedColliders,
                _damageHitboxes);

            if (!_isRegistered)
            {
                Debug.LogError(
                    $"{GetType().Name} could not register its damage hitboxes for entity '{_registeredId}'.",
                    this);
            }
        }
    }

    /// <summary>
    /// Removes the entity and its colliders from the EntityRegistry when despawned.
    /// </summary>
    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (_isRegistered && _registry != null)
        {
            _registry.Unregister(_registeredId, _cachedColliders);
            _isRegistered = false;
        }
    }

    /// <summary>
    /// Processes and applies a damage request to the character.
    /// This method requires State Authority to execute authoritatively.
    /// </summary>
    /// <param name="request">The detailed damage request.</param>
    /// <returns>The result of the processed damage.</returns>
    public DamageResult ApplyDamage(in DamageRequest request)
    {
        // Attackers or local clients cannot authoritatively confirm damage.
        if (!HasStateAuthority)
        {
            return new DamageResult(Id, false, 0f, Health, false, DamageFailureReason.MissingAuthority);
        }

        if (!IsAlive)
        {
            return new DamageResult(Id, false, 0f, Health, false, DamageFailureReason.TargetDead);
        }

        if (!CanReceiveDamage)
        {
            return new DamageResult(Id, false, 0f, Health, false, DamageFailureReason.TargetUnavailable);
        }

        if (request.Amount <= 0f)
        {
            return new DamageResult(Id, false, 0f, Health, false, DamageFailureReason.InvalidAmount);
        }

        // An imbued weapon hit adds no damage of its own (Doc 25 section 10, TASK-367): its element scales the whole hit by this target's
        // affinity and resistance first, and the mitigation chain below then runs once on that adjusted amount. The adjusted copy keeps
        // the damage type, so every type-dependent rule (defense, Specter states) reads the hit as it was swung. A hit without an
        // element is mitigated as it always was; the hooks that follow keep receiving the original request.
        DamageRequest mitigationRequest = request.HasElementalComponent
            ? ElementalDamageRules.Adjust(request, ResolveElementalMultiplier(request))
            : request;

        // An adjusted amount of zero (an Immune affinity) is an accepted, fully mitigated hit unless a hybrid magical component exists.
        if (request.HasElementalComponent && !(mitigationRequest.Amount > 0f) && request.HasSecondaryMagicalComponent)
        {
            mitigationRequest = mitigationRequest.WithAmount(0f);
        }

        float finalDamage = request.HasElementalComponent && !(mitigationRequest.Amount > 0f) && !request.HasSecondaryMagicalComponent
            ? 0f
            : CalculateMitigatedDamage(mitigationRequest);
        if (finalDamage <= 0f)
        {
            OnDamageFullyMitigated(request);
        }

        if (TryApplyAlternateDamage(request, finalDamage, out DamageResult alternateResult))
        {
            if (alternateResult.AppliedDamage > 0f)
            {
                OnDamageApplied(alternateResult.AppliedDamage);
                OnDamageApplied(request, alternateResult.AppliedDamage);
            }
            return alternateResult;
        }

        finalDamage = FriendlyFireRules.ClampDamage(Health, finalDamage, request.IsAllyDirectDamage);
        float previousHealth = Health;
        Health = Mathf.Max(0f, Health - finalDamage);
        float actualDamageApplied = previousHealth - Health;

        if (actualDamageApplied > 0f)
        {
            OnDamageApplied(actualDamageApplied);
            OnDamageApplied(request, actualDamageApplied);
        }

        bool isFatal = !request.IsAllyDirectDamage && Health <= 0f;

        if (isFatal && TryInterceptFatalDamage(request))
        {
            // Defeat was deferred (e.g. Downed); excess damage is discarded.
            return new DamageResult(
                Id,
                true,
                actualDamageApplied,
                Health,
                false,
                DamageFailureReason.None
            );
        }

        if (isFatal)
        {
            HandleDeath();
        }

        return new DamageResult(
            Id,
            true,
            actualDamageApplied,
            Health,
            isFatal,
            DamageFailureReason.None
        );
    }

    /// <summary>
    /// Processes and applies a heal request to the character.
    /// </summary>
    public HealResult ApplyHealing(in HealRequest request)
    {
        if (!HasStateAuthority)
        {
            return new HealResult(Id, false, 0f, Health, HealFailureReason.MissingAuthority);
        }

        if (!CanReceiveHealing)
        {
            return new HealResult(Id, false, 0f, Health, HealFailureReason.TargetDead);
        }

        if (request.Amount <= 0f)
        {
            return new HealResult(Id, false, 0f, Health, HealFailureReason.InvalidAmount);
        }

        float maximumHealth = ResolveMaximumHealth();
        if (Health >= maximumHealth)
        {
            return new HealResult(Id, false, 0f, Health, HealFailureReason.HealthFull);
        }

        // The received amount is resolved before the clamp, so the maximum Health still bounds the applied healing.
        float receivedAmount = ResolveReceivedHealing(request.Amount);
        float previousHealth = Health;
        Health = Mathf.Min(maximumHealth, Health + receivedAmount);
        float actualHealed = Health - previousHealth;

        return new HealResult(
            Id,
            true,
            actualHealed,
            Health,
            HealFailureReason.None
        );
    }

    /// <summary>
    /// Resolves the healing this character actually receives from a validated, positive request, before the maximum Health
    /// clamp. Non-player characters receive exactly the requested amount; revives that restore Health directly do not pass here.
    /// </summary>
    protected virtual float ResolveReceivedHealing(float requestedAmount) => requestedAmount;

    /// <summary>True when this character ignores all received knockback effects.</summary>
    public virtual bool IsKnockbackImmune => false;

    /// <summary>Current eligibility, captured by callers before damage is applied.</summary>
    public virtual bool IsKnockbackEligible => IsAlive && !IsKnockbackImmune;

    /// <summary>Mitigates original PE by RE and delegates using the pre-damage eligibility snapshot.</summary>
    public KnockbackDecision ReceiveKnockback(in KnockbackRequest request)
    {
        if (IsKnockbackImmune || _knockbackMotor == null)
        {
            return KnockbackDecision.Absorbed;
        }

        float effectivePower = KnockbackRules.ComputeEffectivePower(
            request.OriginalPower, ResolveKnockbackResistance());
        return _knockbackMotor.TryApplyKnockback(request.Direction, effectivePower, request.WasEligibleAtImpact);
    }

    /// <summary>Resolves knockback resistance (RE), independently of damage defenses.</summary>
    protected virtual float ResolveKnockbackResistance() => 0f;

    /// <summary>Computes effective knockback power after this character's knockback resistance (RE).</summary>
    internal float ComputeEffectiveKnockbackPower(float originalPower) =>
        IsKnockbackImmune
            ? 0f
            : KnockbackRules.ComputeEffectivePower(originalPower, ResolveKnockbackResistance());

    /// <summary>
    /// Allows calculation of specific damage mitigations.
    /// Can be overridden by derived classes to incorporate armor, resistances, etc.
    /// </summary>
    /// <param name="request">Original damage request.</param>
    /// <returns>The final damage amount after mitigations have been applied.</returns>
    protected virtual float CalculateMitigatedDamage(in DamageRequest request)
    {
        float primary = Mathf.Max(0f, request.Amount);
        if (request.HasSecondaryMagicalComponent)
        {
            float secondary = request.SecondaryMagicalAmount * ResolveSecondaryElementalMultiplier(request);
            return primary + Mathf.Max(0f, secondary);
        }

        return primary;
    }

    /// <summary>
    /// Multiplier for optional hybrid secondary magical damage against this character.
    /// </summary>
    protected virtual float ResolveSecondaryElementalMultiplier(in DamageRequest request) => 1f;

    /// <summary>
    /// The multiplier an imbued weapon hit takes on this target (Doc 25 section 10, TASK-367):
    /// <c>affinity x (1 - elemental resistance)</c>, built with <see cref="ElementalDamageRules.GetMultiplier"/>. It scales the whole hit
    /// before <see cref="CalculateMitigatedDamage"/> runs, so the physical or magical defense and the other layers of the chain
    /// act once, on the adjusted amount. The default is Normal affinity and no resistance (x1), which also covers the training dummy;
    /// enemies bring an affinity and players an equipment resistance. Called on the State Authority only, once per accepted hit that
    /// carries an element.
    /// </summary>
    protected virtual float ResolveElementalMultiplier(in DamageRequest request) =>
        ElementalDamageRules.GetMultiplier(ElementalDamageRules.NormalAffinityMultiplier, 0f);

    /// <summary>
    /// State Authority notification that an accepted hit was mitigated to no damage (for example a physical hit
    /// through the incorporeal Specter). Called before damage resolution continues; it must not change the result.
    /// </summary>
    protected virtual void OnDamageFullyMitigated(in DamageRequest request) { }

    /// <summary>Authoritative gameplay hook, invoked only after positive damage was committed.</summary>
    protected virtual void OnDamageApplied(float amount) { }

    /// <summary>Authoritative gameplay hook, invoked with the originating request only after positive damage was committed.</summary>
    protected virtual void OnDamageApplied(in DamageRequest request, float amount) { }

    /// <summary>
    /// Resolves the locally derived maximum used by fresh initialization and healing.
    /// Non-player characters retain their immutable prefab configuration.
    /// </summary>
    protected virtual float ResolveMaximumHealth()
    {
        return _maxHealth;
    }

    /// <summary>Clamps current Health after an authoritative maximum decrease without healing.</summary>
    protected void ClampCurrentHealthToMaximum(float maximumHealth)
    {
        if (HasStateAuthority && maximumHealth >= 0f && Health > maximumHealth)
        {
            Health = maximumHealth;
        }
    }

    /// <summary>
    /// Sets Health authoritatively for a state transition that is not conventional healing
    /// (e.g. recovering from Downed). Requires State Authority and a finite positive value;
    /// the result is clamped to the effective maximum.
    /// </summary>
    protected void RestoreHealthAuthoritatively(float health)
    {
        if (!HasStateAuthority || float.IsNaN(health) || float.IsInfinity(health) || health <= 0f)
        {
            return;
        }

        Health = Mathf.Min(health, ResolveMaximumHealth());
    }

    /// <summary>
    /// Called when mitigated damage brings Health to zero, before <see cref="HandleDeath"/>.
    /// Return true to defer definitive defeat (e.g. enter Downed); excess damage is discarded.
    /// </summary>
    protected virtual bool TryInterceptFatalDamage(in DamageRequest request)
    {
        return false;
    }

    /// <summary>
    /// Called after mitigation and before Health is touched. Return true when an alternate
    /// reserve absorbed the damage and <paramref name="result"/> describes the outcome.
    /// </summary>
    protected virtual bool TryApplyAlternateDamage(
        in DamageRequest request,
        float mitigatedDamage,
        out DamageResult result)
    {
        result = default;
        return false;
    }

    /// <summary>
    /// Method called when character health reaches 0 on the State Authority.
    /// </summary>
    protected virtual void HandleDeath()
    {
        // Base behavior for character death
    }
}

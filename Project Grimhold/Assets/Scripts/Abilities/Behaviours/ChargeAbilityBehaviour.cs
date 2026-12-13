using Fusion;
using UnityEngine;

/// <summary>
/// Charge (Embestida): a straight, fast forced displacement along the aim captured when the ability was
/// accepted. It ends at the full distance, at the first Environment obstacle, or at the first valid enemy,
/// which it damages and pushes through the existing damage pipeline. It never passes through an enemy.
/// The movement controller owns the displacement; this behavior only starts it, watches it and ends it.
/// A confirmed rival player is a valid enemy (never a teammate, an unaffiliated player or the caster, whatever the
/// Friendly Fire setting; Doc 11 §14.1, Doc 15 §7.4). The surviving creature or rival receives configurable Stun
/// after any valid impact (including zero-damage or fully mitigated impacts unless blocked by integral checks or
/// individual Stun immunity; see <see cref="ChargeStunRules"/>), and zero disables it.
/// </summary>
[DisallowMultipleComponent]
public sealed class ChargeAbilityBehaviour : AbilityExecutionBehaviour
{
    private const int HitBufferSize = 32;
    private const float MinimumSweepDistance = 0.0001f;

    [Header("Charge")]
    [SerializeField, Min(0.01f)] private float _distance = 4f;
    [SerializeField, Min(0.01f)] private float _speed = 18f;

    [Header("Impact")]
    [Tooltip("Stun duration on the first surviving enemy hit. Zero disables Stun.")]
    [SerializeField, Min(0f)] private float _stunSeconds = 1f;
    [Tooltip("Zero is allowed: the enemy is still pushed, without damage.")]
    [SerializeField, Min(0f)] private float _damage = 5f;
    [SerializeField] private DamageType _damageType = DamageType.Physical;
    [Tooltip("Knockback power (PE original, Doc 18), converted to displacement by KnockbackCurveConfig after RE mitigation.")]
    [SerializeField, Min(0f)] private float _knockbackForce = 8f;
    [Tooltip("Layers holding the enemies' damage colliders.")]
    [SerializeField] private LayerMask _targetLayerMask;

    private readonly RaycastHit2D[] _hits = new RaycastHit2D[HitBufferSize];
    private readonly ChargeHitCandidate[] _candidates = new ChargeHitCandidate[HitBufferSize];
    private readonly IDamageable[] _candidateDamageables = new IDamageable[HitBufferSize];

    private PlayerMovementNetworkController _movement;
    private EntityElevationNetworkController _casterElevation;
    private Collider2D _collider;
    private IDamageResolver _damageResolver;
    private EntityRegistry _registry;
    private NetworkRunner _registryRunner;
    private NetworkSpawnManager _spawnManager;
    private uint _lastResolvedSequence;

    public override bool TryPlanStart(in AbilityExecutionContext context, out AbilityExecutionPlan plan)
    {
        // An unusable configuration is not a normal rejection: it yields an invalid plan (a configuration error).
        plan = new AbilityExecutionPlan(AbilityExecutionPhase.Idle);
        if (!IsConfigurationValid()) return true;
        ChargeRules.TryComputeDuration(_distance, _speed, out float seconds);
        plan = new AbilityExecutionPlan(AbilityExecutionPhase.Executing, seconds);
        return true;
    }

    public override void Begin(in AbilityExecutionContext context, in AbilityExecutionSnapshot snapshot)
    {
        if (!TryResolveReferences(context) || !IsConfigurationValid()) return;
        // The direction was captured with the sequence and never re-read, so later aiming cannot bend the charge.
        if (!_movement.TryBeginForcedDisplacement(snapshot.AimDirection, _speed))
        {
            Debug.LogError($"{nameof(ChargeAbilityBehaviour)} could not start the forced displacement; the charge completes without moving.", this);
        }
    }

    public override AbilityExecutionPlan Simulate(in AbilityExecutionContext context, in AbilityExecutionSnapshot snapshot)
    {
        var idle = new AbilityExecutionPlan(AbilityExecutionPhase.Idle);
        if (!TryResolveReferences(context)) return idle;

        bool active = _movement.IsForcedDisplacementActive;
        int hit = active && snapshot.Sequence != _lastResolvedSequence ? FindFirstEnemy(context) : -1;
        ChargeOutcome outcome = ChargeRules.Decide(active, hit >= 0, _movement.WasForcedDisplacementBlocked,
            snapshot.PhaseDeadline.Expired(context.Runner));
        if (outcome == ChargeOutcome.Continue) return new AbilityExecutionPlan(snapshot.Phase);

        if (outcome == ChargeOutcome.EnemyHit)
        {
            _lastResolvedSequence = snapshot.Sequence;
            ApplyImpact(context, snapshot, hit);
        }
        return idle;
    }

    public override bool CanInterrupt(AbilityExecutionStopReason reason) =>
        reason == AbilityExecutionStopReason.Knockback || reason == AbilityExecutionStopReason.Stun;

    public override void Stop(in AbilityExecutionContext context, in AbilityExecutionSnapshot snapshot,
        AbilityExecutionStopReason reason)
    {
        // Idempotent and unconditional: every stop reason releases the displacement.
        if (TryResolveReferences(context)) _movement.EndForcedDisplacement();
    }

    public override void Rebind(in AbilityExecutionContext context, in AbilityExecutionSnapshot snapshot) =>
        TryResolveReferences(context);

    private bool IsConfigurationValid()
    {
        bool valid = ChargeRules.TryValidateConfiguration(_distance, _speed, _damage, _knockbackForce, _targetLayerMask.value,
            out string error);
        if (valid && (!(_stunSeconds >= 0f) || float.IsInfinity(_stunSeconds)))
        {
            valid = false;
            error = "Charge Stun duration must be finite and not negative.";
        }
        if (valid) return true;
        Debug.LogError($"{nameof(ChargeAbilityBehaviour)} configuration is invalid: {error}", this);
        return false;
    }

    private bool TryResolveReferences(in AbilityExecutionContext context)
    {
        PlayerCharacter character = context.Character;
        if (character == null) return false;
        if (_movement == null || _movement.gameObject != character.gameObject)
        {
            _movement = character.GetComponent<PlayerMovementNetworkController>();
            _casterElevation = character.GetComponent<EntityElevationNetworkController>();
            _collider = character.GetComponent<Collider2D>();
            _damageResolver = character.GetComponent<IDamageResolver>() ??
                              character.GetComponentInChildren<IDamageResolver>() ??
                              character.GetComponentInParent<IDamageResolver>();
        }
        if (_registry == null || _registryRunner != context.Runner)
        {
            _registry = context.Runner != null ? context.Runner.GetComponent<EntityRegistry>() : null;
            _registryRunner = context.Runner;
            _spawnManager = null;
        }
        // Resolved once per runner; looked up again only while still missing (never per candidate).
        if (_spawnManager == null && context.Runner != null)
            _spawnManager = context.Runner.GetComponent<NetworkSpawnManager>();
        return _movement != null;
    }

    /// <summary>
    /// Sweeps the path the caster covered during the last motor step and returns the index of the first valid
    /// enemy in <see cref="_candidates"/>, or -1. The motor does not collide with entities, so this is the only
    /// place an enemy can stop the charge.
    /// </summary>
    private int FindFirstEnemy(in AbilityExecutionContext context)
    {
        if (_collider == null || _registry == null) return -1;
        Vector2 step = _movement.LastAppliedDisplacement;
        float length = step.magnitude;
        if (!(length > MinimumSweepDistance)) return -1;

        var filter = new ContactFilter2D { useLayerMask = true, useTriggers = true };
        filter.SetLayerMask(_targetLayerMask);
        Vector2 end = _collider.transform.TransformPoint(_collider.offset);
        int hitCount = Physics2D.BoxCast(end - step, _collider.bounds.size, 0f, step / length, filter, _hits, length);

        PlayerCharacter caster = context.Character;
        SpatialIdentity casterSpatial = _casterElevation != null
            ? _casterElevation.SpatialIdentity
            : SpatialIdentity.DefaultBase(end);
        ElevationConfig casterConfig = _casterElevation != null ? _casterElevation.Config : null;
        int candidateCount = 0;
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D collider = _hits[i].collider;
            if (collider == null || !_registry.TryGetEntityId(collider, out EntityId id) ||
                !_registry.IsDamageCollider(id, collider) ||
                !_registry.TryGetDamageable(id, out IDamageable damageable) ||
                !AbilityTargetPredicate.IsValidEnemy(caster, damageable, _spawnManager)) continue;
            SpatialIdentity targetSpatial = _registry.ResolveSpatialIdentityOrDefault(id, collider.transform.position);
            if (!ElevationCombatRules.CanMeleeHit(in casterSpatial, in targetSpatial, casterConfig))
            {
                continue;
            }
            _candidates[candidateCount] = new ChargeHitCandidate(id, _hits[i].distance, i);
            _candidateDamageables[candidateCount] = damageable;
            candidateCount++;
        }
        return ChargeRules.SelectFirstHit(_candidates, candidateCount);
    }

    private void ApplyImpact(in AbilityExecutionContext context, in AbilityExecutionSnapshot snapshot, int candidateIndex)
    {
        ChargeHitCandidate candidate = _candidates[candidateIndex];
        IDamageable target = _candidateDamageables[candidateIndex];
        Vector2 direction = snapshot.AimDirection.normalized;
        Vector2 hitPoint = _hits[candidate.HitIndex].collider.ClosestPoint(_collider.bounds.center);

        // Doc 24 §3.1: Ground-impact charge impact wears breakable floors on the caster's cota (-6).
        byte floorIdx = _casterElevation != null ? _casterElevation.FloorIndex : (byte)0;
        ElevationBand band = _casterElevation != null ? _casterElevation.EffectiveBand : ElevationBand.Base;
        NetworkBreakableFloor.ApplyWearInAreaAuthoritative(
            floorIdx, band, hitPoint, 0.75f, BreakableFloorWearSource.GroundImpactAbility);

        if (!AbilityImpact.TryApply(_damageResolver, context.Character.Id, candidate.Id, target, _damage, _damageType,
                _knockbackForce, direction, hitPoint, context.Runner.Tick.Raw, this, out DamageResult impact,
                hasSecondaryEffects: _stunSeconds > 0f))
            return;
        if (target is Component targetComponent && target is ICharacter character &&
            ChargeStunRules.ShouldApplyStun(_stunSeconds, _damage, impact, character.IsAlive))
            TryApplyStun(context.Character, targetComponent, context.Runner.Tick.Raw);
    }

    /// <summary>
    /// Players receive the authoritative player Stun (which itself refuses a Downed, protected or defeated owner);
    /// creatures receive the creature Stun.
    /// </summary>
    private void TryApplyStun(PlayerCharacter caster, Component target, int tick)
    {
        if (target is PlayerCharacter player) ApplyPlayerStun(caster, player, _stunSeconds, tick);
        else target.GetComponent<EnemyStunNetworkEffect>()?.TryApply(_stunSeconds);
    }

    /// <summary>
    /// Shared player Stun path: only an accepted application is effective crowd control, so refusals (Downed,
    /// protected, invalid) record no contribution for the caster.
    /// </summary>
    internal static bool ApplyPlayerStun(PlayerCharacter caster, PlayerCharacter target, float seconds, int tick)
    {
        if (target == null || !target.TryGetComponent(out PlayerStunNetworkEffect stun)) return false;
        if (!stun.TryApply(seconds)) return false;
        PlayerPvpCombatCreditNetworkController.RecordCrowdControlContribution(caster, target, tick);
        return true;
    }

#if UNITY_EDITOR
    private void Reset()
    {
        _targetLayerMask = LayerMask.GetMask("Character");
    }

    private void OnValidate()
    {
        _distance = Mathf.Max(0.01f, _distance);
        _speed = Mathf.Max(0.01f, _speed);
        _damage = Mathf.Max(0f, _damage);
        _stunSeconds = Mathf.Max(0f, _stunSeconds);
        _knockbackForce = Mathf.Max(0f, _knockbackForce);
    }
#endif
}

using System;
using Fusion;
using UnityEngine;

/// <summary>
/// Network component responsible for processing enemy AI combat decisions
/// and delegating attack execution to the active attack strategy.
///
/// Authoritative timing (TASK-41 / TASK-316):
/// - State Authority owns a configurable <see cref="TickTimer"/> anticipation window before
///   executing damage or spawning projectiles.
/// - Animation and presentation layers observe replicated anticipation state
///   (<see cref="IsPreparingAttack"/>, <see cref="PreparedAttackDirection"/>,
///   <see cref="PreparationSequence"/>) and NEVER decide when damage executes.
/// - Disabling Animator or presenters has zero impact on combat cadence or hit timing.
/// </summary>
[DisallowMultipleComponent]
public sealed class EnemyCombatAIController : NetworkBehaviour, ICombatController
{
    [Header("Authoritative Anticipation")]
    [Tooltip("Configurable wind-up window in seconds before damage or projectile release (driven by Fusion TickTimer).")]
    [SerializeField, Min(0.05f)]
    private float _anticipationDurationSeconds = 0.35f;

    [Tooltip("When true, consuming AttackCooldown happens on Stun/cancel as well (US-105).")]
    [SerializeField]
    private bool _consumeCooldownOnCancel = false;

    [Tooltip("When true, aim tracks a visible alive target while winding up instead of freezing at preparation start.")]
    [SerializeField]
    private bool _trackAimDuringPreparation = false;

    [Tooltip("When false (US-105 Slimes & Skeleton Ranged), target/LOS loss during anticipation does not cancel the committed attack; it resolves along the last valid aim.")]
    [SerializeField]
    private bool _cancelPreparationOnTargetOrSightLoss = true;

    [Header("Authoritative Recovery (GD-28)")]
    [Tooltip("Seconds after attack execution during which the enemy stays stationary and cannot move or initiate another attack (0 disables recovery lock).")]
    [SerializeField, Min(0f)]
    private float _recoveryDurationSeconds = 0f;

    [Header("Dependencies")]
    [SerializeField]
    private MonoBehaviour _characterSource;

    [SerializeField]
    private Transform _attackOrigin;

    [SerializeField]
    private MonoBehaviour _activeAttackSource;

    [SerializeField]
    private EnemyMovementAIController _movementController;

    private EnemyStunNetworkEffect _stun;
    private EntityElevationNetworkController _elevationController;
    private EnemyContactDamageController _contactDamageController;
    private IDamageResolver _damageResolver;
    private ICharacter _character;
    private IAttack _activeAttack;
    private IPreparedAttackLifecycleListener _preparedAttackListener;
    private ISequentialAttackController _sequentialAttack;
    private EntityRegistry _entityRegistry;
    private bool _dependenciesValid;
    private int _lastObservedSequence;

    // Pending attack payload frozen on State Authority at preparation start and committed when AnticipationTimer expires.
    private AttackRequest _pendingDamageRequest;
    private EntityId _pendingTargetId;
    private bool _hasPendingDamage;

    [Networked]
    private TickTimer AttackCooldown { get; set; }

    [Networked]
    private TickTimer AnticipationTimer { get; set; }

    [Networked]
    private TickTimer RecoveryTimer { get; set; }

    [Networked]
    public NetworkBool IsAttackEnabled { get; private set; }

    /// <summary>True while an authoritative anticipation window is active before hit/shot release.</summary>
    [Networked]
    public NetworkBool IsPreparingAttack { get; private set; }

    /// <summary>Normalized direction of the attack currently being prepared (readable by proxies).</summary>
    [Networked]
    public Vector2 PreparedAttackDirection { get; private set; }

    /// <summary>Monotonic counter incremented each time a new anticipation window begins.</summary>
    [Networked]
    public int PreparationSequence { get; private set; }

    /// <summary>Serialized <see cref="AttackType"/> value of the prepared attack (Melee vs Ranged).</summary>
    [Networked]
    private int PreparedAttackTypeValue { get; set; }

    // Replicated state for presentation layers on execution
    [Networked]
    private int AttackSequence { get; set; }

    [Networked]
    private Vector2 LastAttackOrigin { get; set; }

    [Networked]
    private Vector2 LastAttackDirection { get; set; }

    [Networked]
    private int LastAttackTypeValue { get; set; }

    [Networked]
    private int LastAttackTick { get; set; }

    /// <summary>Configured anticipation duration in seconds.</summary>
    public float AnticipationDurationSeconds => _anticipationDurationSeconds;

    /// <summary>Attack type currently being prepared (for differentiated Melee/Ranged presentation).</summary>
    public AttackType PreparedAttackType => (AttackType)PreparedAttackTypeValue;

    /// <summary>True when winding up without aim tracking (fixed telegraph orientation, e.g. Slimes).</summary>
    public bool IsHoldingFixedAimDuringPreparation =>
        IsPreparingAttack && !_trackAimDuringPreparation;

    /// <summary>True when a committed wind-up must complete even if the target leaves range or LOS (until stunned or dead).</summary>
    public bool IsCommittedToActivePreparation =>
        IsPreparingAttack && !_cancelPreparationOnTargetOrSightLoss && (_stun == null || !_stun.IsActive);

    /// <summary>True on State Authority while AttackCooldown is active.</summary>
    public bool HasActiveAttackCooldown =>
        Runner != null && !AttackCooldown.ExpiredOrNotRunning(Runner);

    /// <summary>True while post-impact recovery holds the enemy stationary (GD-28 §§4, 5).</summary>
    public bool IsInRecovery =>
        Object != null && Object.IsValid && Runner != null && !RecoveryTimer.ExpiredOrNotRunning(Runner);

    /// <summary>True while a sequential multi-hit attack is between cuts (e.g. Offensive double slash).</summary>
    public bool IsSequentialAttackInProgress =>
        _sequentialAttack != null && _sequentialAttack.IsSequenceInProgress;

    /// <summary>True across anticipation, inter-cut execution and post-impact recovery (locks target switching).</summary>
    public bool IsAttackSequenceActive =>
        IsPreparingAttack || IsSequentialAttackInProgress || IsInRecovery;

    /// <summary>World-space transform used as the attack origin.</summary>
    public Transform AttackOrigin => _attackOrigin != null ? _attackOrigin : transform;

    /// <summary>
    /// Normalized [0..1] anticipation progress derived from the replicated <see cref="AnticipationTimer"/>.
    /// Safe to read from presentation on Host, Client, and Proxies.
    /// </summary>
    public float PreparationProgress
    {
        get
        {
            if (Object == null || !Object.IsValid || !IsPreparingAttack || Runner == null)
            {
                return 0f;
            }

            if (AnticipationTimer.ExpiredOrNotRunning(Runner))
            {
                return 1f;
            }

            float remaining = AnticipationTimer.RemainingTime(Runner) ?? 0f;
            return EnemyAttackAnticipationRules.ComputeProgress(remaining, _anticipationDurationSeconds);
        }
    }

    /// <summary>
    /// Local event raised during Render when a successful attack execution is detected in simulation.
    /// </summary>
    public event Action<AttackPerformedEvent> AttackPerformed;

    private void Awake()
    {
        CacheDependencies();
    }

    public override void Spawned()
    {
        // Fusion invokes Spawned even on disabled behaviours. Variants such as
        // Specter replace standard combat and intentionally have no IAttack.
        if (!enabled)
        {
            _dependenciesValid = false;
            return;
        }

        CacheDependencies();
        _entityRegistry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _dependenciesValid = ValidateDependencies();

        _lastObservedSequence = AttackSequence;

        if (HasStateAuthority)
        {
            RecoveryTimer = TickTimer.None;
            if (!HostMigrationRestoreUtility.IsRestoreSpawn(this))
            {
                IsAttackEnabled = false;
                ClearPreparationState();
            }
            else
            {
                AttackCooldown = TickTimer.None;
                ClearPreparationState();
            }
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!_dependenciesValid || !HasStateAuthority)
        {
            return;
        }

        if (_movementController == null || _character == null)
        {
            return;
        }

        bool isAlive = _character.IsAlive;
        bool isStunned = _stun != null && _stun.IsActive;
        bool blockedByElevation = _elevationController != null && !_elevationController.CanPerformOffensiveActions;
        bool blockedByActivation = _movementController.IsDormant || _movementController.IsActivating;
        bool effectiveIsAlive = isAlive && !blockedByElevation && !blockedByActivation;
        bool attackEnabled = IsAttackEnabled;
        bool attackRequested = _movementController.IsAttacking;
        bool isPreparing = IsPreparingAttack && _hasPendingDamage;

        if (IsSequentialAttackInProgress)
        {
            if (!effectiveIsAlive || isStunned || !attackEnabled)
            {
                _sequentialAttack.InterruptSequenceAuthoritative(consumeFullCooldown: isStunned && _consumeCooldownOnCancel);
            }
            return;
        }

        // Reconcile stale replicated preparation flag if local payload is absent (e.g. after restore).
        if (IsPreparingAttack && !_hasPendingDamage)
        {
            ClearPreparationState();
            isPreparing = false;
        }

        EntityId targetId = default;
        Transform targetTransform = null;
        bool hasCurrentTarget = _movementController.TryGetCurrentTarget(out targetId, out targetTransform);
        if (!hasCurrentTarget && targetId.Value != 0)
        {
            _movementController.TryInvalidateCurrentTarget(targetId);
        }

        bool targetMatchesPending = !isPreparing || targetId == _pendingTargetId;
        bool targetEligible = hasCurrentTarget && targetMatchesPending && TryResolveEligibleTarget(targetId);
        if (hasCurrentTarget && !targetEligible && targetId.Value != 0)
        {
            _movementController.TryInvalidateCurrentTarget(targetId);
        }

        bool hasLOS = targetEligible && targetTransform != null &&
                      _movementController.HasLineOfSightTo(targetTransform.position);

        bool anticipationExpired = isPreparing && AnticipationTimer.ExpiredOrNotRunning(Runner);
        bool cooldownReady = AttackCooldown.ExpiredOrNotRunning(Runner) && !IsInRecovery;

        EnemyAnticipationStepOutcome outcome = EnemyAttackAnticipationRules.EvaluateStep(
            effectiveIsAlive,
            isStunned,
            attackEnabled,
            attackRequested,
            isPreparing,
            targetEligible,
            hasLOS,
            anticipationExpired,
            cooldownReady,
            _cancelPreparationOnTargetOrSightLoss);

        switch (outcome)
        {
            case EnemyAnticipationStepOutcome.StartPreparation:
                if (_anticipationDurationSeconds <= 0f)
                {
                    ExecuteImmediateAttack(ResolveAimDirection(targetTransform), targetId);
                }
                else
                {
                    BeginPreparation(ResolveAimDirection(targetTransform), targetId);
                }
                break;

            case EnemyAnticipationStepOutcome.ContinuePreparation:
                if (_trackAimDuringPreparation && targetEligible && hasLOS && targetTransform != null)
                {
                    Vector2 trackedDir = ResolveAimDirection(targetTransform);
                    if (trackedDir.sqrMagnitude >= 0.0001f)
                    {
                        Vector2 normalizedTracked = trackedDir.normalized;
                        Vector2 currentOrigin = _attackOrigin != null
                            ? (Vector2)_attackOrigin.position
                            : (Vector2)transform.position;
                        _pendingDamageRequest = new AttackRequest(
                            _character.Id,
                            currentOrigin,
                            normalizedTracked,
                            (int)Runner.Tick);
                        PreparedAttackDirection = normalizedTracked;
                    }
                }
                break;

            case EnemyAnticipationStepOutcome.Execute:
                ExecutePreparedAttack();
                break;

            case EnemyAnticipationStepOutcome.Cancel:
                CancelPreparation(applyCooldownIfConfigured: true);
                break;
        }

        if (_contactDamageController != null && _contactDamageController.IsEnabled && _character != null)
        {
            float baseDamage = _activeAttack is MeleeAttack melee ? melee.EffectiveDamage : 0f;
            _contactDamageController.StepContactDamage(
                Runner,
                _character,
                _character.Id,
                _movementController,
                _entityRegistry,
                _damageResolver,
                IsPreparingAttack,
                isStunned,
                baseDamage);
        }
    }

    /// <summary>An enemy that returns to the area of interest of a Client must not present the attacks of its absence.</summary>
    private void OnEnable()
    {
        if (StateBufferIsValid) _lastObservedSequence = AttackSequence;
    }

    public override void Render()
    {
        if (!_dependenciesValid)
        {
            return;
        }

        if (AttackSequence != _lastObservedSequence)
        {
            AttackPerformedEvent performedEvent = new AttackPerformedEvent(
                _character.Id,
                (AttackType)LastAttackTypeValue,
                LastAttackOrigin,
                LastAttackDirection,
                LastAttackTick,
                scheduledWindupSeconds: _anticipationDurationSeconds
            );

            AttackPerformed?.Invoke(performedEvent);
            _lastObservedSequence = AttackSequence;
        }
    }

    private Vector2 ResolveAimDirection(Transform targetTransform)
    {
        Vector2 facingDirection = _movementController.FacingDirection;

        if (targetTransform == null || _activeAttack == null)
        {
            return facingDirection;
        }

        if (_activeAttack.Type != AttackType.Ranged && _anticipationDurationSeconds > 0f)
        {
            return facingDirection;
        }

        Vector2 originPosition = _attackOrigin != null
            ? (Vector2)_attackOrigin.position
            : (Vector2)transform.position;

        return PlayerAimMath.TryResolveDirection(originPosition, targetTransform.position, out Vector2 aimDirection)
            ? aimDirection
            : facingDirection;
    }

    private void ExecuteImmediateAttack(Vector2 aimDirection, EntityId targetId)
    {
        if (!HasStateAuthority || _activeAttack == null || _character == null)
        {
            return;
        }

        Vector2 normalizedDirection = aimDirection.sqrMagnitude >= 0.0001f
            ? aimDirection.normalized
            : Vector2.down;
        Vector2 originPos = _attackOrigin != null ? (Vector2)_attackOrigin.position : (Vector2)transform.position;
        AttackRequest request = new AttackRequest(
            _character.Id,
            originPos,
            normalizedDirection,
            (int)Runner.Tick);

        float cooldownSeconds = _activeAttack.CooldownSeconds;
        AttackCooldown = cooldownSeconds > 0f
            ? TickTimer.CreateFromSeconds(Runner, cooldownSeconds)
            : TickTimer.None;
        RecoveryTimer = _recoveryDurationSeconds > 0f
            ? TickTimer.CreateFromSeconds(Runner, _recoveryDurationSeconds)
            : TickTimer.None;

        CommitAttack(in request);
        _activeAttack.Execute(in request);
    }

    /// <summary>
    /// Arms a one-shot initial stagger cooldown when transitioning from passive to engaged
    /// (e.g. Catacombs Bat 0–0.5 s initial bite stagger, GD-28 §4). Never shortens an active cooldown.
    /// </summary>
    public void ApplyInitialAttackStaggerAuthoritative(float staggerSeconds)
    {
        if (!HasStateAuthority || Runner == null || staggerSeconds <= 0f || HasActiveAttackCooldown)
        {
            return;
        }

        AttackCooldown = TickTimer.CreateFromSeconds(Runner, staggerSeconds);
    }

    private void BeginPreparation(Vector2 aimDirection, EntityId targetId)
    {
        if (aimDirection.sqrMagnitude < 0.0001f)
        {
            aimDirection = Vector2.down;
        }

        Vector2 normalizedDirection = aimDirection.normalized;
        Vector2 originPos = _attackOrigin != null ? (Vector2)_attackOrigin.position : (Vector2)transform.position;

        _pendingDamageRequest = new AttackRequest(
            _character.Id,
            originPos,
            normalizedDirection,
            (int)Runner.Tick
        );
        _pendingTargetId = targetId;
        _hasPendingDamage = true;

        IsPreparingAttack = true;
        PreparedAttackDirection = normalizedDirection;
        PreparedAttackTypeValue = (int)_activeAttack.Type;
        PreparationSequence++;
        AnticipationTimer = TickTimer.CreateFromSeconds(Runner, _anticipationDurationSeconds);
        _preparedAttackListener?.OnPreparationStarted(in _pendingDamageRequest);
    }

    private void ExecutePreparedAttack()
    {
        if (!HasStateAuthority || !_hasPendingDamage)
        {
            ClearPreparationState();
            return;
        }

        // Preserve frozen origin for area telegraph attacks whose strike center was locked at preparation start.
        bool keepFrozenOrigin = _preparedAttackListener != null && _preparedAttackListener.PreserveFrozenOriginOnExecute;
        Vector2 originToUse = keepFrozenOrigin
            ? _pendingDamageRequest.Origin
            : (_attackOrigin != null ? (Vector2)_attackOrigin.position : (Vector2)transform.position);
        AttackRequest request = new AttackRequest(
            _pendingDamageRequest.AttackerId,
            originToUse,
            _pendingDamageRequest.Direction,
            (int)Runner.Tick
        );

        ClearPreparationState();

        bool defersTimers = _sequentialAttack != null && _sequentialAttack.DefersRecoveryAndCooldownToSequence;
        if (!defersTimers)
        {
            float cooldownSeconds = _activeAttack.CooldownSeconds;
            AttackCooldown = cooldownSeconds > 0f
                ? TickTimer.CreateFromSeconds(Runner, cooldownSeconds)
                : TickTimer.None;
            RecoveryTimer = _recoveryDurationSeconds > 0f
                ? TickTimer.CreateFromSeconds(Runner, _recoveryDurationSeconds)
                : TickTimer.None;
        }

        CommitAttack(in request);
        _activeAttack.Execute(in request);
    }

    private void CancelPreparation(bool applyCooldownIfConfigured)
    {
        bool hadPreparation = IsPreparingAttack || _hasPendingDamage;
        ClearPreparationState();

        if (hadPreparation)
        {
            _preparedAttackListener?.OnPreparationCancelled();
        }

        if (applyCooldownIfConfigured && _consumeCooldownOnCancel && _activeAttack != null)
        {
            float cooldownSeconds = _activeAttack.CooldownSeconds;
            AttackCooldown = cooldownSeconds > 0f
                ? TickTimer.CreateFromSeconds(Runner, cooldownSeconds)
                : TickTimer.None;
        }
    }

    /// <summary>
    /// Legacy Animation Event hook retained as a no-op so existing AnimationClips do not log
    /// MissingReceiver warnings. Authoritative attack timing is driven exclusively by
    /// <see cref="AnticipationTimer"/> in <see cref="FixedUpdateNetwork"/> (TASK-41 / TASK-316).
    /// </summary>
    public void ExecutePendingDamage()
    {
        // Intentionally empty: animation never decides when authoritative damage or projectiles fire.
    }

    public bool TrySetAttackEnabled(bool enabled)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        IsAttackEnabled = enabled;
        if (!enabled && (IsPreparingAttack || _hasPendingDamage))
        {
            CancelPreparation(applyCooldownIfConfigured: true);
        }
        if (!enabled && IsSequentialAttackInProgress)
        {
            _sequentialAttack.InterruptSequenceAuthoritative(consumeFullCooldown: _consumeCooldownOnCancel);
        }
        return true;
    }

    public bool TrySetActiveAttack(MonoBehaviour attackSource)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        if (attackSource == null)
        {
            Debug.LogError($"{nameof(EnemyCombatAIController)}: Cannot set active attack to null.", this);
            return false;
        }

        if (attackSource is IAttack newAttack)
        {
            _activeAttackSource = attackSource;
            _activeAttack = newAttack;
            _preparedAttackListener = newAttack as IPreparedAttackLifecycleListener;
            _sequentialAttack = newAttack as ISequentialAttackController;
            return true;
        }

        Debug.LogError($"{nameof(EnemyCombatAIController)}: Component {attackSource.name} does not implement {nameof(IAttack)}.", this);
        return false;
    }

    private void CacheDependencies()
    {
        if (_stun == null) _stun = GetComponent<EnemyStunNetworkEffect>();
        if (_elevationController == null) _elevationController = GetComponent<EntityElevationNetworkController>();
        if (_contactDamageController == null) _contactDamageController = GetComponent<EnemyContactDamageController>();
        if (_damageResolver == null) _damageResolver = GetComponent<IDamageResolver>() ?? GetComponentInParent<IDamageResolver>();
        if (_characterSource != null)
        {
            _character = _characterSource as ICharacter;
        }

        if (_character == null)
        {
            _character = GetComponent<ICharacter>() ?? GetComponentInParent<ICharacter>();
        }

        if (_activeAttackSource != null)
        {
            _activeAttack = _activeAttackSource as IAttack;
        }

        if (_activeAttack == null)
        {
            _activeAttack = GetComponent<IAttack>() ?? GetComponentInChildren<IAttack>();
            if (_activeAttack is MonoBehaviour attackMb)
            {
                _activeAttackSource = attackMb;
            }
        }

        _preparedAttackListener = _activeAttack as IPreparedAttackLifecycleListener;
        _sequentialAttack = _activeAttack as ISequentialAttackController;

        if (_attackOrigin == null)
        {
            _attackOrigin = transform;
        }

        if (_movementController == null)
        {
            _movementController = GetComponent<EnemyMovementAIController>();
        }
    }

    private bool ValidateDependencies()
    {
        if (_character == null)
        {
            Debug.LogError($"{nameof(EnemyCombatAIController)} requires a component implementing {nameof(ICharacter)}.", this);
            return false;
        }

        if (_attackOrigin == null)
        {
            Debug.LogError($"{nameof(EnemyCombatAIController)} requires an assigned {nameof(_attackOrigin)} Transform.", this);
            return false;
        }

        if (_activeAttack == null)
        {
            Debug.LogError($"{nameof(EnemyCombatAIController)} requires a component implementing {nameof(IAttack)}.", this);
            return false;
        }

        if (_movementController == null)
        {
            Debug.LogError($"{nameof(EnemyCombatAIController)} requires an assigned {nameof(EnemyMovementAIController)}.", this);
            return false;
        }

        if (_entityRegistry == null)
        {
            Debug.LogError($"{nameof(EnemyCombatAIController)} requires a runner-scoped {nameof(EntityRegistry)}.", this);
            return false;
        }

        return true;
    }

    private bool TryResolveEligibleTarget(EntityId targetId)
    {
        return targetId.Value != 0 &&
            _entityRegistry != null &&
            _entityRegistry.TryGetCharacter(targetId, out ICharacter character) &&
            character != null &&
            character is PlayerCharacter &&
            character.IsAlive &&
            _entityRegistry.TryGetDamageable(targetId, out IDamageable damageable) &&
            damageable != null &&
            damageable.CanReceiveDamage;
    }

    /// <summary>Starts post-sequence recovery and cooldown when the final hit of a sequential combo resolves.</summary>
    internal void CompleteSequentialAttackAuthoritative(in AttackRequest finalSlashRequest)
    {
        if (!HasStateAuthority || Runner == null || _activeAttack == null)
        {
            return;
        }

        float cooldownSeconds = _activeAttack.CooldownSeconds;
        AttackCooldown = cooldownSeconds > 0f
            ? TickTimer.CreateFromSeconds(Runner, cooldownSeconds)
            : TickTimer.None;
        RecoveryTimer = _recoveryDurationSeconds > 0f
            ? TickTimer.CreateFromSeconds(Runner, _recoveryDurationSeconds)
            : TickTimer.None;

        CommitAttack(in finalSlashRequest);
    }

    /// <summary>Starts full cooldown immediately when CC interrupts an active attack or inter-cut sequence.</summary>
    internal void StartCooldownFromCancellationAuthoritative()
    {
        if (!HasStateAuthority || Runner == null || _activeAttack == null)
        {
            return;
        }

        float cooldownSeconds = _activeAttack.CooldownSeconds;
        AttackCooldown = cooldownSeconds > 0f
            ? TickTimer.CreateFromSeconds(Runner, cooldownSeconds)
            : TickTimer.None;
    }

    /// <summary>Immediately discard wind-up or pending combo hits on authoritative Stun application.</summary>
    internal void CancelAttackForStun()
    {
        if (!HasStateAuthority || Runner == null || !Runner.IsSimulationUpdating || !Runner.IsForward) return;
        if (IsSequentialAttackInProgress)
        {
            _sequentialAttack.InterruptSequenceAuthoritative(consumeFullCooldown: _consumeCooldownOnCancel);
        }
        CancelPreparation(applyCooldownIfConfigured: true);
    }

    /// <summary>Immediately discard wind-up and pending combo hits on authoritative death.</summary>
    internal void CancelAttackForDeath()
    {
        if (!HasStateAuthority) return;
        CancelPreparation(applyCooldownIfConfigured: false);
        _sequentialAttack?.InterruptSequenceAuthoritative(consumeFullCooldown: false);
    }

    /// <summary>Immediately discard wind-up and pending combo hits on authoritative forced fall (GD-24).</summary>
    internal void CancelAttackForFall()
    {
        if (!HasStateAuthority) return;
        CancelPreparation(applyCooldownIfConfigured: false);
        _sequentialAttack?.InterruptSequenceAuthoritative(consumeFullCooldown: false);
    }

    private void ClearPreparationState()
    {
        _hasPendingDamage = false;
        _pendingTargetId = default;
        if (Object != null && Object.IsValid && HasStateAuthority)
        {
            IsPreparingAttack = false;
            AnticipationTimer = TickTimer.None;
        }
    }

    private void CommitAttack(in AttackRequest request)
    {
        LastAttackOrigin = request.Origin;
        LastAttackDirection = request.Direction;
        LastAttackTypeValue = (int)_activeAttack.Type;
        LastAttackTick = request.SimulationTick;
        AttackSequence++;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_characterSource == null)
        {
            _characterSource = GetComponent<MonoBehaviour>() as ICharacter != null ? GetComponent<MonoBehaviour>() : null;
        }

        if (_movementController == null)
        {
            _movementController = GetComponent<EnemyMovementAIController>();
        }

        if (_activeAttackSource == null)
        {
            IAttack foundAttack = GetComponent<IAttack>() ?? GetComponentInChildren<IAttack>();
            if (foundAttack is MonoBehaviour attackMb)
            {
                _activeAttackSource = attackMb;
            }
        }

        CacheDependencies();
    }
#endif
}

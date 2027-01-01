using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Network component responsible for processing player attack intentions
/// and delegating execution to the active attack strategy.
///
/// This controller operates with any strategy implementing the
/// <see cref="IAttack"/> contract, or with no strategy while the player is neutral.
/// Authoritative strategy presence is replicated independently from the local implementation,
/// isolating gameplay simulation from visual presentation.
/// </summary>
[DisallowMultipleComponent]
// Movement writes the final-tick FacingDirection before combat consumes it.
[DefaultExecutionOrder(-7)]
public sealed class PlayerCombatNetworkController : NetworkBehaviour,
    ICombatController,
    IResolvedDamageFeedbackSink
{
    [Header("Dependencies")]
    [SerializeField]
    private MonoBehaviour _characterSource;

    [SerializeField]
    private Transform _attackOrigin;

    [SerializeField]
    private MonoBehaviour _activeAttackSource;

    [SerializeField]
    private PlayerMovementNetworkController _movementController;

    [SerializeField]
    private PlayerShieldDefenseNetworkController _shieldDefenseController;

    [Tooltip("Required same-avatar effect when this avatar composes Empower. Optional only on avatars without Empower capability; those use multiplier 1.")]
    [SerializeField]
    private EmpowerNetworkEffect _empowerEffect;

    [SerializeField, Tooltip("Optional damage-type tint for confirmed weapon impact particles. Target body color takes precedence; white preserves the profile color.")]
    private AttackVfxTintPalette _impactTintPalette;

    private ICharacter _character;
    private IAttack _activeAttack;
    private bool _dependenciesValid;
    private NetworkMatchController _matchController;
    private NetworkSpawnManager _spawnManager;
    private PlayerWeaponEquipmentNetworkController _equipmentController;
    private NetworkMatchController.MatchPhase _lastObservedPhase;
    private int _lastObservedSequence;
    private bool _resumePendingPresentation;
    private IProjectileSpawner _releaseSpawner;

    [Networked, Capacity(4)] private NetworkArray<WeaponHandAttackState> HandAttacks => default;
    [Networked] private int WeaponExecutionEndTick { get; set; }
    private readonly int[] _observedHandSequences = new int[4];
    private readonly bool[] _resumeHandPresentation = new bool[4];
    private PlayerStaminaNetworkController _stamina;
    private PlayerAbilityRuntimeNetworkController _abilityRuntime;

    public bool IsExecutingWeaponAttack => Object != null && Object.IsValid && Runner != null &&
        Runner.Tick < WeaponExecutionEndTick;

    [Networked] private RangedAttackRelease PendingRangedRelease { get; set; }
    [Networked] private MeleeAttackRelease PendingMeleeRelease { get; set; }
    [Networked] private int LastAttackReleaseTick { get; set; }
    [Networked] private int LastAttackCancellationTick { get; set; }

    /// <summary>
    /// Simulation tick of the last accepted ability use or thrown consumable, plus one; zero means none, so a fresh spawn needs
    /// no initialization and Host Migration restores it with <c>CopyStateFrom</c> (never written in <c>Spawned()</c>). Written
    /// only by State Authority through <see cref="RecordOffensiveAction"/>.
    /// </summary>
    [Networked] private int LastUtilityOffensiveTickPlusOne { get; set; }

    /// <summary>
    /// Simulation tick of the most recent offensive action this player took, or -1 when there was none: a weapon attack release
    /// (it may lie ahead of the current tick during a wind-up), an ability use, or a thrown consumable (TASK-344 T6b: the Raid gem
    /// socketing rule measures its five seconds from it). A never-written networked int reads 0, which is no action either (an
    /// action at simulation tick 0 cannot happen), so zero and below both mean none. Restored by Host Migration.
    /// </summary>
    public int LastOffensiveActionTick
    {
        get
        {
            if (Object == null || !Object.IsValid) return -1;
            int weapon = LastAttackReleaseTick > 0 ? LastAttackReleaseTick : -1;
            int utility = LastUtilityOffensiveTickPlusOne > 0 ? LastUtilityOffensiveTickPlusOne - 1 : -1;
            return weapon > utility ? weapon : utility;
        }
    }

    /// <summary>
    /// State Authority only: records an accepted ability use or thrown consumable at the current simulation tick. Called from the
    /// two accepted-action points (<c>PlayerAbilityRuntimeNetworkController</c> and <c>PlayerConsumableNetworkController</c>),
    /// never from a presentation or a rejected request.
    /// </summary>
    public void RecordOffensiveAction()
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid || Runner == null) return;
        LastUtilityOffensiveTickPlusOne = Runner.Tick.Raw + 1;
    }
    public bool HasPendingAttackRelease
    {
        get
        {
            if (Object == null || !Object.IsValid) return false;
            if (PendingRangedRelease.Pending || PendingMeleeRelease.Pending) return true;
            for (int i = 0; i < 4; i++)
                if (HandAttacks[i].HasPendingRelease) return true;
            return false;
        }
    }
    private readonly Queue<CombatPresentationEvent> _pendingFeedbackEvents = new();

    // Synchronous melee scope; asynchronous weapon projectiles carry their own committed tag.
    private WeaponAttackTag _weaponFeedbackScope;
    private readonly AttackHitstop[] _hitstop = new AttackHitstop[5]; // Four hands + legacy.
    private readonly HitstopTargetFreeze _targetFreeze = new();
    private readonly MeleeImpactParticleEmitter _impactParticles = new();
    private EntityRegistry _hitstopRegistry;
    private EntityId _hitstopTargetId;
    private Transform _hitstopTargetRoot;
    private int _targetFreezeTimeline = -1;
    private int _lastHitstopFeedbackSequence;
    private double _lastHitstopRenderTime;
    private readonly ObservedImpactTracker _observedImpacts = new();

    [Networked]
    private NetworkButtons PreviousButtons { get; set; }

    [Networked]
    private TickTimer AttackCooldown { get; set; }

    [Networked]
    private NetworkBool HasActiveAttack { get; set; }

    [Networked]
    private float AttackCooldownDurationSeconds { get; set; }

    [Networked]
    public NetworkBool IsAttackEnabled { get; private set; }

    // Replicated state for local presentation layers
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

    [Networked]
    private NetworkBool LastAttackAimed { get; set; }

    [Networked]
    private int LastAttackWeaponCatalogIndexPlusOne { get; set; }

    [Networked]
    private int CombatFeedbackSequence { get; set; }

    // Latest confirmed impact for peers without Input Authority (they never receive the feedback RPC).
    [Networked]
    private ObservedImpactSnapshot LastObservedImpact { get; set; }

    /// <summary>
    /// Local event raised during Render for a confirmed attack acceptance (melee or ranged), before its release tick.
    /// </summary>
    public event Action<AttackPerformedEvent> AttackPerformed;

    // Reconstruct an in-flight wind-up on spawn/migration without replaying attack-start audio.
    public event Action<AttackPerformedEvent> AttackPresentationResumed;

    /// <summary>
    /// Local event raised during Render for authoritative combat feedback addressed
    /// to this object's Input Authority.
    /// </summary>
    public event Action<CombatPresentationEvent> CombatFeedbackResolved;

    /// <summary>
    /// Local event raised during Render for a confirmed weapon impact recorded by another peer's State Authority,
    /// only on peers WITHOUT Input Authority for this avatar. Audio-only: never replaces <see cref="CombatFeedbackResolved"/>.
    /// </summary>
    public event Action<ObservedImpactSnapshot> ObservedImpactPresented;

    /// <summary>
    /// Gets the latest authoritative feedback sequence for non-replaying presenter binding.
    /// </summary>
    public int CurrentCombatFeedbackSequence => CombatFeedbackSequence;

    /// <summary>Latest replicated confirmed impact (sequence 0 when none).</summary>
    public ObservedImpactSnapshot CurrentObservedImpact => LastObservedImpact;

    private void Awake()
    {
        CacheDependencies();
    }

    public override void Spawned()
    {
        CacheDependencies();
        _dependenciesValid = ValidateDependencies();
        _spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        _matchController = _spawnManager != null ? _spawnManager.MatchController : Runner.GetComponent<NetworkMatchController>();
        _lastObservedPhase = _matchController != null
            ? _matchController.Phase
            : NetworkMatchController.MatchPhase.InProgress;

        // Initialize the local observed sequence with the current network sequence
        // to prevent triggering events from attacks performed before this proxy spawned.
        _lastObservedSequence = AttackSequence;
        _resumePendingPresentation = PendingRangedRelease.Pending || PendingMeleeRelease.Pending;
        _pendingFeedbackEvents.Clear();
        _impactParticles.Dispose();
        ClearHitstop(true);
        _hitstopRegistry = Runner.GetComponent<EntityRegistry>();
        _lastHitstopFeedbackSequence = CombatFeedbackSequence;
        // A snapshot already replicated at spawn (late join, CopyStateFrom restore) was heard before: never replay it.
        _observedImpacts.Seed(LastObservedImpact.Sequence);
        _lastHitstopRenderTime = AttackRenderTime;
        for (int i = 0; i < 4; i++)
        {
            _observedHandSequences[i] = HandAttacks[i].Sequence;
            _resumeHandPresentation[i] = HandAttacks[i].HasPendingRelease;
        }

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            for (int i = 0; i < 4; i++) HandAttacks.Set(i, default);
            WeaponExecutionEndTick = 0;
            HasActiveAttack = _activeAttack != null;
            AttackCooldown = TickTimer.None;
            AttackCooldownDurationSeconds = 0f;
            PendingRangedRelease = default;
            PendingMeleeRelease = default;
            LastAttackReleaseTick = -1;
            LastAttackCancellationTick = -1;
            LastAttackAimed = false;
            IsAttackEnabled = _matchController == null ||
                              _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!_dependenciesValid)
        {
            return;
        }

        // Restore order may spawn the avatar before the match object; resolve again before ticking.
        _matchController ??= _spawnManager != null ? _spawnManager.MatchController : Runner.GetComponent<NetworkMatchController>();
        bool gameplayPhaseActive = _matchController == null ||
                                    _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;
        if (HasStateAuthority && _matchController != null &&
            _lastObservedPhase != NetworkMatchController.MatchPhase.InProgress &&
            _matchController.Phase == NetworkMatchController.MatchPhase.InProgress)
        {
            IsAttackEnabled = true;
        }

        _lastObservedPhase = _matchController != null
            ? _matchController.Phase
            : NetworkMatchController.MatchPhase.InProgress;

        // Pending work is authority-only, forward-only, and independent of input/current equipment.
        if (HasStateAuthority && Runner.IsForward)
        {
            if (!gameplayPhaseActive || !IsAttackEnabled || !_character.IsAlive ||
                PlayerDownedGate.IsDowned(_character) || PlayerConsumptionGate.IsConsuming(_character) ||
                PlayerStunGate.IsStunned(_character) || PlayerElevationActionGate.IsActionBlocked(_character))
            {
                CancelPendingRelease();
                AdvanceHandReleases(true);
                WeaponExecutionEndTick = 0;
            }
            else
            {
                AdvancePendingRelease();
                AdvanceHandReleases(false);
            }
            // Consumption cancels releases above, but is not a Reload interruption rule.
            AdvanceHandReloads(gameplayPhaseActive && IsAttackEnabled && _character.IsAlive &&
                !PlayerDownedGate.IsDowned(_character));
        }

        // Input absence must not stall an already accepted release.
        if (!GetInput(out PlayerNetworkInput input))
        {
            return;
        }

        if (_equipmentController != null && _equipmentController.ActiveWeaponSetSlot != WeaponSetSlot.None)
        {
            NetworkButtons previous = PreviousButtons;
            PreviousButtons = input.Buttons;
            if (HasStateAuthority && Runner.IsForward && gameplayPhaseActive)
                ProcessHandInput(input.Buttons, previous);
            return;
        }

        NetworkButtons currentButtons = input.Buttons;
        bool defenseRequested = PlayerShieldDefenseGate.IsDefending(_character) ||
            PlayerManaFountainGate.IsChanneling(_character) ||
            (_shieldDefenseController != null && _shieldDefenseController.CanDefend(currentButtons));
        bool attackPressedThisTick = currentButtons.WasPressed(
            PreviousButtons,
            PlayerInputButton.PrimaryAttack);
        bool attackPressed = false;

        if (!defenseRequested && HasActiveAttack && _activeAttack != null)
        {
            if (_activeAttack.InputMode == AttackInputMode.Press)
            {
                attackPressed = attackPressedThisTick;
            }
            else
            {
                attackPressed = currentButtons.IsSet(PlayerInputButton.PrimaryAttack);
            }
        }

        // Save previous buttons state even if combat is disabled or on cooldown,
        // to prevent interpreting an old press when combat gets re-enabled.
        PreviousButtons = currentButtons;

        // Only State Authority decides and executes the authoritative attack strategy.
        if (!HasStateAuthority || !Runner.IsForward)
        {
            return;
        }

        if (!gameplayPhaseActive || !HasActiveAttack || _activeAttack == null || !attackPressed)
        {
            return;
        }

        PlayerReviveGate.InterruptIfReviving(_character);
        AttackFailureReason prerequisiteFailure = GetPrimaryAttackFailureReason();
        if (prerequisiteFailure != AttackFailureReason.None)
        {
            if (attackPressedThisTick && prerequisiteFailure == AttackFailureReason.CooldownActive)
            {
                RecordCombatFeedback(
                    CombatFeedbackKind.AttackRejected,
                    default,
                    default,
                    0f,
                    Runner.Tick,
                    prerequisiteFailure);
            }
            return;
        }

        TryExecuteAttack();
    }

    public override void Render()
    {
        if (!_dependenciesValid)
        {
            return;
        }

        AdvanceHitstop();
        RenderHandAttacks();
        // Use the projectile timeframe even on an Input-Authority client (player movement is predicted,
        // projectiles are not). Do not present an acceptance ahead of that render timeline.
        AttackPerformedEvent performedEvent = GetLastAttackEvent();
        if ((AttackSequence != _lastObservedSequence || _resumePendingPresentation) &&
            (!performedEvent.HasReleaseTimeline || GetAttackElapsedSeconds(performedEvent) >= 0f))
        {
            bool resume = _resumePendingPresentation && AttackSequence == _lastObservedSequence;
            _resumePendingPresentation = false;
            _lastObservedSequence = AttackSequence;
            if (!performedEvent.HasReleaseTimeline || TryGetAttackPresentationSeconds(performedEvent, out _))
            {
                if (resume) AttackPresentationResumed?.Invoke(performedEvent);
                else AttackPerformed?.Invoke(performedEvent);
            }
        }

        // Render never runs during resimulation. Peers with Input Authority hear the impact through the feedback RPC.
        ObservedImpactSnapshot observedImpact = LastObservedImpact;
        if (_observedImpacts.TryAccept(HasInputAuthority, observedImpact.Sequence))
        {
            ObservedImpactPresented?.Invoke(observedImpact);
        }

        if (_character != null && !_character.IsAlive)
        {
            _pendingFeedbackEvents.Clear();
            return;
        }

        while (_pendingFeedbackEvents.Count > 0)
        {
            // Dequeue first: `?.` skips argument evaluation when nothing is subscribed.
            CombatPresentationEvent feedbackEvent = _pendingFeedbackEvents.Dequeue();
            if (feedbackEvent.Sequence > _lastHitstopFeedbackSequence)
            {
                _lastHitstopFeedbackSequence = feedbackEvent.Sequence;
                TryScheduleHitstop(feedbackEvent, out float delay, out float hold);
                TryPlayWeaponReaction(feedbackEvent, delay, hold);
                TryEmitWeaponImpactParticles(feedbackEvent);
            }
            CombatFeedbackResolved?.Invoke(feedbackEvent);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _pendingFeedbackEvents.Clear();
        _impactParticles.Dispose();
        ClearHitstop(true);
        _hitstopRegistry = null;
    }

    private void OnDisable() => ClearHitstop();
    private void OnDestroy() => _impactParticles.Dispose();

    /// <summary>
    /// Reads the current primary-attack availability and cooldown for presentation.
    /// This query has no simulation side effects and is valid on replicated proxies.
    /// </summary>
    public bool TryGetPrimaryAttackStatus(out PrimaryAttackStatus status)
    {
        if (_equipmentController != null && _equipmentController.ActiveWeaponSetSlot != WeaponSetSlot.None)
            return TryGetAttackStatus(_equipmentController.GetActiveHandSlot(false), out status);
        status = default;
        if (Runner == null || !Runner.IsRunning || !_dependenciesValid ||
            _character == null || !HasActiveAttack)
        {
            return false;
        }

        float remainingSeconds = AttackCooldown.RemainingTime(Runner) ?? 0f;
        status = new PrimaryAttackStatus(
            GetPrimaryAttackFailureReason() == AttackFailureReason.None,
            AttackCooldownDurationSeconds,
            remainingSeconds);
        return true;
    }

    /// <summary>
    /// Records an exact resolved damage result for local attacker feedback.
    /// Rejected or zero-damage results never become confirmed impacts.
    /// </summary>
    public void RecordResolvedDamage(in DamageResolvedEvent resolvedDamage)
    {
        if (!HasStateAuthority || _character == null ||
            resolvedDamage.Request.AttackerId != _character.Id ||
            !resolvedDamage.Result.IsApplied ||
            resolvedDamage.Result.AppliedDamage <= 0f)
        {
            return;
        }

        RecordCombatFeedback(
            CombatFeedbackKind.ConfirmedImpact,
            resolvedDamage.Result.TargetId,
            resolvedDamage.Request.HitPoint,
            resolvedDamage.Result.AppliedDamage,
            resolvedDamage.Request.SimulationTick,
            AttackFailureReason.None,
            resolvedDamage.Request.WeaponTag.HasWeaponTag ? resolvedDamage.Request.WeaponTag : _weaponFeedbackScope,
            resolvedDamage.Request.Direction,
            resolvedDamage.Result.IsFatal,
            resolvedDamage.Request.DamageType);
    }

    /// <summary>
    /// Attempts to execute the active attack after shared readiness prerequisites
    /// have been evaluated by the authoritative simulation flow.
    /// </summary>
    private void TryExecuteAttack()
    {
        if (!HasActiveAttack || _activeAttack == null || _movementController == null)
        {
            return;
        }

        Vector2 originPos = GetAttackOriginPosition();

        // Ranged shots follow the shared continuous aim; melee keeps the locomotion facing.
        if (!PlayerAimMath.TryResolveAttackDirection(
                _activeAttack is RangedAttack,
                _movementController.FacingDirection,
                _movementController.AimDirection,
                out Vector2 direction))
        {
            return;
        }

        AttackRequest request = new AttackRequest(
            _character.Id,
            originPos,
            direction,
            (int)Runner.Tick
        );

        IAttack executedAttack = _activeAttack;
        bool accepted;
        int releaseTick = -1;
        bool aimedRelease = false;
        if (executedAttack is RangedAttack rangedAttack)
        {
            RangedAttackRelease release = default;
            // A fully drawn aim stance releases after the weapon's short aimed delay; otherwise the normal one.
            float? aimedSeconds = TryResolveAimedReleaseSeconds(request.SimulationTick, out float seconds)
                ? seconds
                : null;
            aimedRelease = aimedSeconds.HasValue;
            accepted = _releaseSpawner != null &&
                rangedAttack.TryAcceptRelease(request, Runner.DeltaTime, out release, aimedSeconds,
                    GetBasicAttackDamageMultiplier());
            if (!accepted) return;
            // Capture all projectile data before the shared executor can be reconfigured.
            release.EmpowerSourceParticipantValue = GetBasicAttackEmpowerSource().Value;
            PendingRangedRelease = release;
            releaseTick = release.ReleaseTick;
        }
        else if (executedAttack is MeleeAttack meleeAttack)
        {
            // The swing resolves damage on its release tick; origin is sampled then, not at acceptance.
            accepted = meleeAttack.TryAcceptRelease(
                request,
                GetActiveWeaponCatalogIndexPlusOne(),
                Runner.DeltaTime,
                out MeleeAttackRelease meleeRelease);
            if (!accepted) return;
            PendingMeleeRelease = meleeRelease;
            releaseTick = meleeRelease.ReleaseTick;
        }
        else
        {
            accepted = executedAttack.Execute(in request).WasExecuted;
        }

        if (accepted)
        {
            float cooldownSeconds = executedAttack.CooldownSeconds;
            AttackCooldownDurationSeconds = cooldownSeconds;
            if (cooldownSeconds > 0f)
            {
                AttackCooldown = TickTimer.CreateFromSeconds(Runner, cooldownSeconds);
            }
            else
            {
                AttackCooldown = TickTimer.None;
            }

            LastAttackOrigin = request.Origin;
            LastAttackDirection = request.Direction;
            LastAttackTypeValue = (int)executedAttack.Type;
            LastAttackTick = request.SimulationTick;
            LastAttackReleaseTick = releaseTick;
            LastAttackCancellationTick = -1;
            LastAttackAimed = aimedRelease;
            LastAttackWeaponCatalogIndexPlusOne = GetActiveWeaponCatalogIndexPlusOne();

            // Increment sequence last to ensure correct replication of all related fields
            AttackSequence++;
            // Zero-delay configurations retain same-tick release, still through consume-before-spawn.
            AdvancePendingRelease();
        }
    }

    private bool TryResolveAimedReleaseSeconds(int tick, out float seconds)
    {
        seconds = 0f;
        if (_equipmentController == null || !_equipmentController.TryGetEquippedDefinition(out LootDefinition loot))
        {
            return false;
        }

        WeaponDefinition weapon = loot.WeaponDefinition;
        bool fullyDrawn = weapon != null &&
            _movementController.IsAimStanceFullyDrawn(tick, weapon.AimStanceDrawSeconds);
        return AimStanceDraw.TrySelectAimedReleaseSeconds(weapon, fullyDrawn, out seconds);
    }

    private Vector2 GetAttackOriginPosition() => _attackOrigin != null
        ? (Vector2)_attackOrigin.position
        : (Vector2)transform.position;

    // Applies to the player's basic weapon attacks only: enemies and abilities never go through this controller.
    private float GetBasicAttackDamageMultiplier() => _empowerEffect != null
        ? _empowerEffect.GetBasicAttackDamageMultiplier()
        : 1f;

    private RaidParticipantId GetBasicAttackEmpowerSource()
    {
        return _empowerEffect != null && _empowerEffect.TryGetBasicAttackEmpowerSource(out RaidParticipantId id)
            ? id : default;
    }

    private bool TrySpawnBasicAttackProjectile(in ProjectileSpawnRequest request, int sourceValue)
    {
        RaidParticipantId.TryCreate(sourceValue, out RaidParticipantId sourceId);
        return _releaseSpawner is FusionProjectileSpawner spawner
            ? spawner.Spawn(request, sourceId).WasSpawned
            : _releaseSpawner != null && _releaseSpawner.Spawn(request).WasSpawned;
    }

    private int GetActiveWeaponCatalogIndexPlusOne() => _equipmentController != null
        ? _equipmentController.GetActiveWeaponCatalogIndexPlusOne()
        : 0;

    private void AdvancePendingRelease()
    {
        AdvancePendingMeleeRelease();
        AdvancePendingRangedRelease();
    }

    private void AdvancePendingMeleeRelease()
    {
        MeleeAttackRelease release = PendingMeleeRelease;
        if (!release.Pending) return;

        // A swing belongs to the weapon that started it; swapping weapons discards it immediately.
        if (release.CancelIfWeaponChanged(GetActiveWeaponCatalogIndexPlusOne()))
        {
            PendingMeleeRelease = release;
            LastAttackCancellationTick = Runner.Tick;
            return;
        }

        if (Runner.Tick < release.ReleaseTick) return;

        bool valid = release.TryConsume(
            Runner.Tick,
            GetActiveWeaponCatalogIndexPlusOne(),
            out Vector2 direction);
        PendingMeleeRelease = release; // Commit consumption BEFORE the irreversible damage, even on failure.
        LastAttackCancellationTick = Runner.Tick;
        if (valid && _activeAttack is MeleeAttack meleeAttack)
        {
            AttackRequest request = new AttackRequest(
                _character.Id,
                GetAttackOriginPosition(),
                direction,
                (int)Runner.Tick);
            _weaponFeedbackScope = new WeaponAttackTag(EquipmentSlot.None, AttackSequence,
                LastAttackWeaponCatalogIndexPlusOne, AttackType.Melee);
            try
            {
                if (meleeAttack.Execute(in request, GetBasicAttackDamageMultiplier(), GetBasicAttackEmpowerSource()).WasExecuted)
                    LastAttackCancellationTick = -1;
            }
            finally { _weaponFeedbackScope = default; }
        }
    }

    private void AdvancePendingRangedRelease()
    {
        RangedAttackRelease release = PendingRangedRelease;
        if (!release.Pending || Runner.Tick < release.ReleaseTick) return;
        bool valid = release.TryConsume(Runner.Tick, _character.Id, _attackOrigin.position, out ProjectileSpawnRequest request,
            new WeaponAttackTag(EquipmentSlot.None, AttackSequence, LastAttackWeaponCatalogIndexPlusOne, AttackType.Ranged));
        PendingRangedRelease = release; // Commit consumption BEFORE the irreversible spawn, even on failure.
        // A throwing adapter must also leave a consumed/cancelled shot; do not hide its exception.
        LastAttackCancellationTick = Runner.Tick;
        if (valid && TrySpawnBasicAttackProjectile(request, release.EmpowerSourceParticipantValue))
            LastAttackCancellationTick = -1;
    }

    /// <summary>
    /// Force-cancels any pending melee/ranged attack wind-ups (legacy and hand-slot) on State Authority
    /// when an involuntary interruption occurs (e.g. floor rupture or forced fall, Doc 24 §11, TASK-353).
    /// </summary>
    public void InterruptActiveAttacksAuthoritative()
    {
        if (!HasStateAuthority || Runner == null || Object == null || !Object.IsValid)
        {
            return;
        }

        CancelPendingRelease();
        AdvanceHandReleases(cancel: true);
    }

    private void CancelPendingRelease()
    {
        RangedAttackRelease release = PendingRangedRelease;
        if (release.Pending)
        {
            release.Cancel();
            PendingRangedRelease = release;
            LastAttackCancellationTick = Runner.Tick;
        }

        MeleeAttackRelease meleeRelease = PendingMeleeRelease;
        if (meleeRelease.Pending)
        {
            meleeRelease.Cancel();
            PendingMeleeRelease = meleeRelease;
            LastAttackCancellationTick = Runner.Tick;
        }
        // AttackCooldown and its duration are deliberately untouched.
    }

    private AttackPerformedEvent GetLastAttackEvent() => new AttackPerformedEvent(
        _character.Id, (AttackType)LastAttackTypeValue, LastAttackOrigin, LastAttackDirection,
        LastAttackTick, LastAttackWeaponCatalogIndexPlusOne, AttackSequence, LastAttackReleaseTick,
        LastAttackReleaseTick >= LastAttackTick ? (LastAttackReleaseTick - LastAttackTick) * Runner.DeltaTime : 0f,
        LastAttackAimed);

    private double AttackRenderTime => HasStateAuthority ? Runner.LocalRenderTime : Runner.RemoteRenderTime;

    private float GetAttackElapsedSeconds(in AttackPerformedEvent attack) =>
        AttackTiming.ElapsedSeconds(AttackRenderTime, attack.SimulationTick, Runner.DeltaTime);

    /// <summary>One confirmed ranged clock shared by animation/stringing/VFX, never receipt-relative.</summary>
    public bool TryGetAttackPresentationSeconds(in AttackPerformedEvent attack, out float seconds)
    {
        seconds = 0f;
        if (EquipmentSlotRules.IsHandSlot(attack.SourceSlot))
        {
            if (Runner == null || !Runner.IsRunning || Object == null || !Object.IsValid ||
                _character == null || !_character.IsAlive || PlayerDownedGate.IsDowned(_character) ||
                PlayerConsumptionGate.IsConsuming(_character) || PlayerStunGate.IsStunned(_character)) return false;
            int index = HandIndex(attack.SourceSlot);
            WeaponHandAttackState state = HandAttacks[index];
            if (attack.Sequence != _observedHandSequences[index]) return false;
            float rawSeconds = GetAttackElapsedSeconds(attack);
            if (rawSeconds < 0f || (state.Sequence == attack.Sequence && state.CancellationTick >= 0 &&
                AttackRenderTime >= (double)state.CancellationTick * Runner.DeltaTime)) return false;
            seconds = _hitstop[index].Map(attack.Sequence, rawSeconds);
            return true;
        }
        if (Runner == null || !Runner.IsRunning || Object == null || !Object.IsValid ||
            attack.Sequence != _lastObservedSequence || !_character.IsAlive || (PlayerDownedGate.IsDowned(_character) ||
                PlayerConsumptionGate.IsConsuming(_character) || PlayerStunGate.IsStunned(_character)))
            return false;
        float rawElapsed = GetAttackElapsedSeconds(attack);
        // Cancellation and acceptance always use raw render time, never the paused visual clock.
        if (rawElapsed < 0f || (attack.Sequence == AttackSequence && LastAttackCancellationTick >= 0 &&
            AttackRenderTime >= (double)LastAttackCancellationTick * Runner.DeltaTime)) return false;
        seconds = _hitstop[4].Map(attack.Sequence, rawElapsed);
        return true;
    }

    /// <summary>
    /// Read-only audio view of the real replicated hand reload, gated by the confirmed render clock.
    /// Legacy strategies have no reload state and deliberately do not synthesize one from cooldown.
    /// </summary>
    public bool TryGetAttackReloadPresentation(in AttackPerformedEvent attack, out WeaponReloadState reload)
    {
        reload = default;
        int index = HandIndex(attack.SourceSlot);
        if (index < 0 || Runner == null || !Runner.IsRunning || Object == null || !Object.IsValid ||
            _equipmentController == null) return false;
        WeaponHandAttackState state = HandAttacks[index];
        if (state.Sequence != attack.Sequence || state.WeaponCatalogIndexPlusOne != attack.WeaponCatalogIndexPlusOne ||
            !_equipmentController.TryGetWeaponByCatalogIndexPlusOne(attack.WeaponCatalogIndexPlusOne, out LootDefinition loot) ||
            !loot.WeaponDefinition.UsesReload) return false;
        reload = state.Reload;
        if (reload.Reloading &&
            (!AttackTiming.TryGetReleaseTick(0, loot.WeaponDefinition.ReloadSeconds, Runner.DeltaTime, out int durationTicks) ||
             AttackRenderTime < (double)(reload.ReloadEndTick - durationTicks) * Runner.DeltaTime))
            reload = default;
        return true;
    }

    /// <summary>
    /// Read-only load state of the weapon in the active main hand, on the render clock. False when that hand has no reload weapon.
    /// </summary>
    public bool TryGetPrimaryReloadPresentation(out WeaponReloadPresentation reload)
    {
        reload = default;
        if (Runner == null || !Runner.IsRunning || Object == null || !Object.IsValid || _equipmentController == null ||
            _equipmentController.ActiveWeaponSetSlot == WeaponSetSlot.None) return false;
        EquipmentSlot slot = _equipmentController.GetActiveHandSlot(false);
        int index = HandIndex(slot);
        if (index < 0 || !_equipmentController.TryGetSlotDefinition(slot, out LootDefinition loot) ||
            loot.WeaponDefinition == null || !loot.WeaponDefinition.UsesReload) return false;
        WeaponHandAttackState state = HandAttacks[index];
        // State left by another weapon does not belong to this one, which is Loaded (same rule as TryGetAttackStatus).
        WeaponReloadState current = state.WeaponCatalogIndexPlusOne == _equipmentController.GetWeaponCatalogIndexPlusOne(slot)
            ? state.Reload : default;
        reload = WeaponReloadPresentation.Resolve(current, AttackRenderTime, Runner.DeltaTime, loot.WeaponDefinition.ReloadSeconds);
        return true;
    }

    private AttackFailureReason GetPrimaryAttackFailureReason()
    {
        if (Runner == null || !Runner.IsRunning || !_dependenciesValid ||
            _character == null)
        {
            return AttackFailureReason.MissingConfiguration;
        }

        if (!IsAttackEnabled || !_character.IsAlive || (PlayerDownedGate.IsDowned(_character) ||
            PlayerConsumptionGate.IsConsuming(_character) || PlayerStunGate.IsStunned(_character) ||
            PlayerElevationActionGate.IsActionBlocked(_character)))
        {
            return AttackFailureReason.ControlDisabled;
        }

        if (_abilityRuntime != null && _abilityRuntime.HasActiveExecution)
            return AttackFailureReason.AbilityInProgress;

        if (PendingRangedRelease.Pending || PendingMeleeRelease.Pending) return AttackFailureReason.CooldownActive;

        return AttackCooldown.ExpiredOrNotRunning(Runner)
            ? AttackFailureReason.None
            : AttackFailureReason.CooldownActive;
    }

    private static int HandIndex(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => 0, EquipmentSlot.WeaponSetAOffHand => 1,
        EquipmentSlot.WeaponSetBMainHand => 2, EquipmentSlot.WeaponSetBOffHand => 3,
        _ => -1
    };

    private static EquipmentSlot HandSlot(int index) => index switch
    {
        0 => EquipmentSlot.WeaponSetAMainHand, 1 => EquipmentSlot.WeaponSetAOffHand,
        2 => EquipmentSlot.WeaponSetBMainHand, _ => EquipmentSlot.WeaponSetBOffHand
    };

    public bool TryGetAttackStatus(EquipmentSlot slot, out PrimaryAttackStatus status)
    {
        status = default;
        int index = HandIndex(slot);
        if (index < 0 || Runner == null || !Runner.IsRunning || Object == null || !Object.IsValid ||
            !_dependenciesValid || _equipmentController == null) return false;
        int identity = _equipmentController.GetWeaponCatalogIndexPlusOne(slot);
        if (identity == 0 || !_equipmentController.TryGetSlotDefinition(slot, out LootDefinition loot) ||
            loot.WeaponDefinition == null || loot.WeaponDefinition.PrimaryAttack == null) return false;
        WeaponDefinition weapon = loot.WeaponDefinition;
        WeaponHandAttackState state = HandAttacks[index];
        bool available = IsAttackEnabled && _character.IsAlive && !PlayerDownedGate.IsDowned(_character) &&
            !PlayerConsumptionGate.IsConsuming(_character) && !PlayerStunGate.IsStunned(_character) &&
            !PlayerElevationActionGate.IsActionBlocked(_character) &&
            (_abilityRuntime == null || !_abilityRuntime.HasActiveExecution) &&
            EquipmentSlotRules.GetWeaponSet(slot) == _equipmentController.ActiveWeaponSetSlot &&
            !IsExecutingWeaponAttack && state.Timing.IsReady(Runner.Tick) && !state.HasPendingRelease &&
            (!weapon.UsesReload || state.WeaponCatalogIndexPlusOne != identity || !state.Reload.Unloaded);
        if (available && weapon.StaminaCost > 0f)
            available = _stamina != null && _stamina.CanSpend(weapon.StaminaCost);
        status = new PrimaryAttackStatus(available, state.Timing.IntervalSeconds,
            Mathf.Max(0f, (state.Timing.IntervalEndTick - Runner.Tick) * Runner.DeltaTime));
        return true;
    }

    /// <summary>
    /// Read-only equipped-hand intent preflight for Movement, which runs before Combat updates PreviousButtons.
    /// Input Authority can evaluate it without configuring or executing an authority-only attack strategy.
    /// </summary>
    public bool IsOffensiveStartRequested(NetworkButtons buttons)
    {
        if (_equipmentController == null || _equipmentController.ActiveWeaponSetSlot == WeaponSetSlot.None ||
            (_matchController != null && _matchController.Phase != NetworkMatchController.MatchPhase.InProgress) ||
            PlayerManaFountainGate.IsChanneling(_character) ||
            (_shieldDefenseController != null && _shieldDefenseController.CanDefend(buttons))) return false;
        return IsHandStartRequested(_equipmentController.GetActiveHandSlot(false), PlayerInputButton.PrimaryAttack, buttons) ||
            IsHandStartRequested(_equipmentController.GetActiveHandSlot(true), PlayerInputButton.SecondaryAction, buttons);
    }

    private bool IsHandStartRequested(EquipmentSlot slot, PlayerInputButton button, NetworkButtons buttons)
    {
        if (!buttons.IsSet(button) ||
            (EquipmentSlotRules.IsOffHandSlot(slot) && _equipmentController.IsOffHandBlocked(_equipmentController.ActiveWeaponSetSlot)) ||
            !_equipmentController.TryGetSlotDefinition(slot, out LootDefinition loot) ||
            loot.WeaponDefinition == null || loot.WeaponDefinition.PrimaryAttack == null ||
            !TryGetAttackStatus(slot, out PrimaryAttackStatus status) || !status.IsAvailable) return false;
        AttackInputMode mode = loot.WeaponDefinition.PrimaryAttack.InputMode;
        return mode == AttackInputMode.Hold ||
            (mode == AttackInputMode.Press && buttons.WasPressed(PreviousButtons, button));
    }

    private void ProcessHandInput(NetworkButtons buttons, NetworkButtons previous)
    {
        if (PlayerShieldDefenseGate.IsDefending(_character) ||
            PlayerManaFountainGate.IsChanneling(_character) ||
            (_shieldDefenseController != null && _shieldDefenseController.CanDefend(buttons))) return;
        // Stable Main-first arbitration. Never accept two starts in one tick, including a zero-length window.
        if (TryStartHand(_equipmentController.GetActiveHandSlot(false), PlayerInputButton.PrimaryAttack, buttons, previous)) return;
        TryStartHand(_equipmentController.GetActiveHandSlot(true), PlayerInputButton.SecondaryAction, buttons, previous);
    }

    private bool TryStartHand(EquipmentSlot slot, PlayerInputButton button, NetworkButtons buttons, NetworkButtons previous)
    {
        int index = HandIndex(slot);
        if (index < 0 || !buttons.IsSet(button) ||
            !_equipmentController.TryPrepareAttack(slot, out IAttack attack, out WeaponDefinition weapon)) return false;
        bool pressed = buttons.WasPressed(previous, button);
        if (attack.InputMode == AttackInputMode.Press && !pressed) return false;
        if (!TryGetAttackStatus(slot, out PrimaryAttackStatus status) || !status.IsAvailable)
        {
            // Consumption disables control; it is not a weapon cooldown rejection.
            if (pressed && !PlayerConsumptionGate.IsConsuming(_character) && !PlayerStunGate.IsStunned(_character) &&
                !PlayerElevationActionGate.IsActionBlocked(_character))
                RecordCombatFeedback(CombatFeedbackKind.AttackRejected, default, default, 0f,
                    Runner.Tick, _abilityRuntime != null && _abilityRuntime.HasActiveExecution
                        ? AttackFailureReason.AbilityInProgress : AttackFailureReason.CooldownActive);
            return false;
        }
        // A paid weapon cannot bypass an absent/uninitialized Stamina owner.
        if (weapon.StaminaCost > 0f && (_stamina == null || !_stamina.CanSpend(weapon.StaminaCost))) return false;
        if (!PlayerAimMath.TryResolveAttackDirection(attack is RangedAttack, _movementController.FacingDirection,
            _movementController.AimDirection, out Vector2 direction)) return false;
        WeaponHandAttackState state = HandAttacks[index];
        if (!state.Timing.TryStart(Runner.Tick, Runner.DeltaTime, attack.CooldownSeconds,
            weapon.ExecutionWindowSeconds, out int windowEnd)) return false;
        AttackRequest request = new(_character.Id, GetAttackOriginPosition(), direction, Runner.Tick);
        state.ReleaseTick = -1;
        state.Aimed = false;
        int identity = _equipmentController.GetWeaponCatalogIndexPlusOne(slot);
        if (attack is MeleeAttack melee)
        {
            if (!melee.TryAcceptRelease(request, identity, Runner.DeltaTime, out state.Melee)) return false;
            state.ReleaseTick = state.Melee.ReleaseTick;
        }
        else if (attack is RangedAttack ranged)
        {
            float? aimed = !EquipmentSlotRules.IsOffHandSlot(slot) &&
                TryResolveAimedReleaseSeconds(Runner.Tick, out float seconds) ? seconds : null;
            if (_releaseSpawner == null || !ranged.TryAcceptRelease(request, Runner.DeltaTime,
                out state.Ranged, aimed, GetBasicAttackDamageMultiplier())) return false;
            state.Ranged.EmpowerSourceParticipantValue = GetBasicAttackEmpowerSource().Value;
            state.ReleaseTick = state.Ranged.ReleaseTick;
            state.Aimed = aimed.HasValue;
        }
        else return false;
        // Acceptance above has no external effects. Commit payment once before publishing any release.
        if (weapon.StaminaCost > 0f && !_stamina.TrySpend(weapon.StaminaCost)) return false;
        if (weapon.UsesReload) state.Reload.MarkShot();
        PlayerReviveGate.InterruptIfReviving(_character);
        WeaponExecutionEndTick = windowEnd;
        state.Sequence = ++AttackSequence;
        state.StartTick = Runner.Tick;
        state.CancellationTick = -1;
        state.WeaponCatalogIndexPlusOne = identity;
        state.TypeValue = (int)attack.Type;
        state.Origin = request.Origin;
        state.Direction = direction;
        HandAttacks.Set(index, state);
        // Compatibility readback for existing Main-hand consumers, never the source of equipped-hand timers.
        if (!EquipmentSlotRules.IsOffHandSlot(slot))
        {
            AttackCooldown = attack.CooldownSeconds > 0f ? TickTimer.CreateFromSeconds(Runner, attack.CooldownSeconds) : TickTimer.None;
            AttackCooldownDurationSeconds = attack.CooldownSeconds;
        }
        AdvanceHandReleases(false);
        return true;
    }

    private void AdvanceHandReloads(bool allowed)
    {
        if (_equipmentController == null) return;
        for (int index = 0; index < 4; index++)
        {
            EquipmentSlot slot = HandSlot(index);
            WeaponHandAttackState state = HandAttacks[index];
            WeaponDefinition weapon = _equipmentController.TryGetSlotDefinition(slot, out LootDefinition loot)
                ? loot.WeaponDefinition : null;
            // Catalog/template identity only: replacing a unit with another of the same template is not detectable.
            if (weapon == null || !weapon.UsesReload ||
                _equipmentController.GetWeaponCatalogIndexPlusOne(slot) != state.WeaponCatalogIndexPlusOne)
                state.Reload = default;
            else
                state.Reload.Advance(Runner.Tick, Runner.DeltaTime, weapon.ReloadSeconds,
                    allowed && EquipmentSlotRules.GetWeaponSet(slot) == _equipmentController.ActiveWeaponSetSlot &&
                    !_movementController.IsSprinting && !state.HasPendingRelease);
            HandAttacks.Set(index, state);
        }
    }

    private void AdvanceHandReleases(bool cancel)
    {
        if (Runner == null) return;
        for (int index = 0; index < 4; index++)
        {
            WeaponHandAttackState state = HandAttacks[index];
            if (!state.HasPendingRelease) continue;
            if (cancel)
            {
                state.Melee.Cancel();
                state.Ranged.Cancel();
                state.CancellationTick = Runner.Tick;
                HandAttacks.Set(index, state);
                continue;
            }
            EquipmentSlot slot = HandSlot(index);
            if (state.Melee.Pending)
            {
                int identity = _equipmentController != null &&
                    EquipmentSlotRules.GetWeaponSet(slot) == _equipmentController.ActiveWeaponSetSlot
                    ? _equipmentController.GetWeaponCatalogIndexPlusOne(slot) : 0;
                if (state.Melee.CancelIfWeaponChanged(identity))
                {
                    state.CancellationTick = Runner.Tick;
                    HandAttacks.Set(index, state);
                }
                else if (Runner.Tick >= state.Melee.ReleaseTick)
                {
                    MeleeAttackRelease release = state.Melee;
                    bool valid = state.Melee.TryConsume(Runner.Tick, identity, out Vector2 direction);
                    state.CancellationTick = Runner.Tick;
                    HandAttacks.Set(index, state); // Consume BEFORE irreversible damage, also on failure/exception.
                    if (valid && _equipmentController.TryPrepareAttack(slot, out IAttack strategy, out _) && strategy is MeleeAttack melee)
                    {
                        AttackRequest request = new(_character.Id, GetAttackOriginPosition(), direction, Runner.Tick);
                        AttackExecutionParameters parameters = release.ExecutionParameters;
                        _weaponFeedbackScope = new WeaponAttackTag(slot, state.Sequence,
                            state.WeaponCatalogIndexPlusOne, AttackType.Melee);
                        try
                        {
                            if (melee.Execute(request, parameters, GetBasicAttackDamageMultiplier(), GetBasicAttackEmpowerSource()).WasExecuted)
                            {
                                state.CancellationTick = -1;
                                HandAttacks.Set(index, state);
                            }
                        }
                        finally { _weaponFeedbackScope = default; }
                    }
                }
            }
            if (state.Ranged.Pending && Runner.Tick >= state.Ranged.ReleaseTick)
            {
                bool valid = state.Ranged.TryConsume(Runner.Tick, _character.Id, GetAttackOriginPosition(), out ProjectileSpawnRequest request,
                    new WeaponAttackTag(slot, state.Sequence, state.WeaponCatalogIndexPlusOne, AttackType.Ranged));
                state.CancellationTick = Runner.Tick;
                HandAttacks.Set(index, state);
                if (valid && TrySpawnBasicAttackProjectile(request, state.Ranged.EmpowerSourceParticipantValue))
                {
                    state.CancellationTick = -1;
                    HandAttacks.Set(index, state);
                }
            }
        }
    }

    private void RenderHandAttacks()
    {
        // Snapshots from different sets can arrive together. Dispatch by acceptance sequence, not slot,
        // so every consumer finishes on the newest timeline for its hand. Four slots need no allocations.
        for (int delivered = 0; delivered < 4; delivered++)
        {
            int next = -1;
            int nextSequence = int.MaxValue;
            for (int index = 0; index < 4; index++)
            {
                WeaponHandAttackState candidate = HandAttacks[index];
                if (candidate.Sequence == 0 ||
                    (candidate.Sequence == _observedHandSequences[index] && !_resumeHandPresentation[index])) continue;
                AttackPerformedEvent notification = candidate.ToEvent(_character.Id, HandSlot(index), Runner.DeltaTime);
                if (GetAttackElapsedSeconds(notification) < 0f) continue;
                if (next < 0 || candidate.Sequence < nextSequence)
                {
                    next = index;
                    nextSequence = candidate.Sequence;
                }
            }
            if (next < 0) break;
            WeaponHandAttackState state = HandAttacks[next];
            AttackPerformedEvent attack = state.ToEvent(_character.Id, HandSlot(next), Runner.DeltaTime);
            bool resume = _resumeHandPresentation[next] && state.Sequence == _observedHandSequences[next];
            _observedHandSequences[next] = state.Sequence;
            _resumeHandPresentation[next] = false;
            if (!TryGetAttackPresentationSeconds(attack, out _)) continue;
            if (resume) AttackPresentationResumed?.Invoke(attack);
            else AttackPerformed?.Invoke(attack);
        }
        // Equipment attacks use their independent snapshots, not the legacy single-strategy event.
        for (int index = 0; index < 4; index++)
            if (HandAttacks[index].Sequence > 0 && HandAttacks[index].Sequence == AttackSequence)
                _lastObservedSequence = AttackSequence;
    }

    private bool CanPresentHitstop => HasInputAuthority && _character != null && _character.IsAlive &&
        IsAttackEnabled && !PlayerDownedGate.IsDowned(_character) && !PlayerConsumptionGate.IsConsuming(_character) &&
        !PlayerStunGate.IsStunned(_character) &&
        (_matchController == null || _matchController.Phase == NetworkMatchController.MatchPhase.InProgress);

    private bool TryGetHitstopAttack(int index, int sequence, out AttackPerformedEvent attack)
    {
        attack = default;
        if (!CanPresentHitstop) return false;
        int cancellationTick;
        if (index < 4)
        {
            WeaponHandAttackState state = HandAttacks[index];
            EquipmentSlot slot = HandSlot(index);
            if (state.Sequence != sequence || _equipmentController == null ||
                EquipmentSlotRules.GetWeaponSet(slot) != _equipmentController.ActiveWeaponSetSlot ||
                _equipmentController.GetWeaponCatalogIndexPlusOne(slot) != state.WeaponCatalogIndexPlusOne) return false;
            attack = state.ToEvent(_character.Id, slot, Runner.DeltaTime);
            cancellationTick = state.CancellationTick;
        }
        else
        {
            if (AttackSequence != sequence ||
                (_equipmentController != null && _equipmentController.ActiveWeaponSetSlot != WeaponSetSlot.None) ||
                GetActiveWeaponCatalogIndexPlusOne() != LastAttackWeaponCatalogIndexPlusOne) return false;
            attack = GetLastAttackEvent();
            cancellationTick = LastAttackCancellationTick;
        }
        return attack.AttackType == AttackType.Melee && attack.HasReleaseTimeline &&
            (cancellationTick < 0 || AttackRenderTime < (double)cancellationTick * Runner.DeltaTime);
    }

    private void TryEmitWeaponImpactParticles(in CombatPresentationEvent feedback)
    {
        if (!HasInputAuthority || !feedback.IsWeaponImpact ||
            feedback.Kind != CombatFeedbackKind.ConfirmedImpact || !(feedback.AppliedDamage > 0f) ||
            _character == null || feedback.TargetId == _character.Id || _equipmentController == null ||
            !_equipmentController.TryGetWeaponByCatalogIndexPlusOne(feedback.WeaponCatalogIndexPlusOne, out LootDefinition loot) ||
            loot.WeaponDefinition == null ||
            (feedback.IsMeleeImpact && loot.WeaponDefinition.PrimaryAttack is not MeleeAttackConfig) ||
            _hitstopRegistry == null || !_hitstopRegistry.TryGetCharacter(feedback.TargetId, out _) ||
            !_hitstopRegistry.TryGetTransform(feedback.TargetId, out Transform target) || target == null ||
            target == transform || target.IsChildOf(transform) || transform.IsChildOf(target)) return;

        // Unlike target deformation/freezing, contact VFX also survive a killing blow. The unparented
        // emitter keeps existing bursts alive when another target is hit or the victim is pooled.
        var generic = target.GetComponentInChildren<CharacterDamageParticlePresenter>(true);
        MeleeImpactParticleProfile profile = loot.WeaponDefinition.Presentation.ImpactParticles;
        Color? colorOverride = generic != null && generic.TryGetMeleeImpactColor(out Color color)
            ? color : (Color?)null;
        if (!colorOverride.HasValue && _impactTintPalette != null &&
            _impactTintPalette.TryGetTint(feedback.DamageType, out Color tint) && tint != Color.white)
            colorOverride = tint;
        if (!_impactParticles.Emit(profile,
            feedback.HitPoint, feedback.HitDirection, colorOverride)) return;
        if (generic != null) generic.AbsorbConfirmedMeleeImpact(feedback.AppliedDamage);
    }

    private void TryScheduleHitstop(in CombatPresentationEvent feedback, out float delay, out float hold)
    {
        delay = hold = 0f;
        if (!feedback.IsMeleeImpact || !CanPresentHitstop || _equipmentController == null) return;
        int index = feedback.SourceSlot == EquipmentSlot.None ? 4 : HandIndex(feedback.SourceSlot);
        if (index < 0 || !TryGetHitstopAttack(index, feedback.AttackSequence, out AttackPerformedEvent attack) ||
            attack.WeaponCatalogIndexPlusOne != feedback.WeaponCatalogIndexPlusOne ||
            !_equipmentController.TryGetWeaponByCatalogIndexPlusOne(feedback.WeaponCatalogIndexPlusOne, out LootDefinition loot) ||
            loot.WeaponDefinition == null || loot.WeaponDefinition.PrimaryAttack is not MeleeAttackConfig) return;
        float raw = GetAttackElapsedSeconds(attack);
        bool scheduled = _hitstop[index].TrySchedule(attack.Sequence, attack.ScheduledWindupSeconds, raw,
            loot.WeaponDefinition.Presentation.HitstopSeconds);

        if (feedback.TargetId == _character.Id || _hitstopRegistry == null ||
            !_hitstopRegistry.TryGetTransform(feedback.TargetId, out Transform target) ||
            target == transform || target.IsChildOf(transform) || transform.IsChildOf(target) ||
            (_hitstopRegistry.TryGetCharacter(feedback.TargetId, out ICharacter character) &&
                (!character.IsAlive || PlayerDownedGate.IsDowned(character)))) return;
        // A second target can share an already scheduled hold, but never schedules another freeze.
        if (scheduled || _hitstop[index].Sequence == attack.Sequence)
            _hitstop[index].GetRemaining(raw, out delay, out hold);
        if (scheduled)
        {
            _targetFreeze.Freeze(target, delay, hold);
            _hitstopTargetId = feedback.TargetId;
            _hitstopTargetRoot = target;
            _targetFreezeTimeline = index;
        }
    }

    private void TryPlayWeaponReaction(in CombatPresentationEvent feedback, float delay, float hold)
    {
        if (!feedback.IsWeaponImpact || !CanPresentHitstop || !(feedback.AppliedDamage > 0f) ||
            _equipmentController == null ||
            !_equipmentController.TryGetWeaponByCatalogIndexPlusOne(feedback.WeaponCatalogIndexPlusOne, out LootDefinition loot) ||
            loot.WeaponDefinition == null ||
            (feedback.IsMeleeImpact && loot.WeaponDefinition.PrimaryAttack is not MeleeAttackConfig) ||
            feedback.TargetId == _character.Id || _hitstopRegistry == null ||
            !_hitstopRegistry.TryGetTransform(feedback.TargetId, out Transform target) || target == null ||
            target == transform || target.IsChildOf(transform) || transform.IsChildOf(target)) return;
        if (feedback.IsMeleeImpact)
        {
            int index = feedback.SourceSlot == EquipmentSlot.None ? 4 : HandIndex(feedback.SourceSlot);
            if (index < 0 || !TryGetHitstopAttack(index, feedback.AttackSequence, out AttackPerformedEvent attack) ||
                attack.WeaponCatalogIndexPlusOne != feedback.WeaponCatalogIndexPlusOne) return;
        }
        if (target.gameObject.activeInHierarchy &&
            _hitstopRegistry.TryGetCharacter(feedback.TargetId, out ICharacter reactionTarget) &&
            reactionTarget.IsAlive && !PlayerDownedGate.IsDowned(reactionTarget))
        {
            var presenter = target.GetComponentInChildren<DamageFeedbackPresenter>(true);
            if (presenter != null)
                presenter.TryPlayWeaponReaction(loot.WeaponDefinition.Presentation.HitReaction,
                    feedback.HitDirection, delay, hold);
        }
    }

    private void AdvanceHitstop()
    {
        double now = AttackRenderTime;
        float delta = (float)Math.Max(0d, now - _lastHitstopRenderTime);
        _lastHitstopRenderTime = now;
        if (!CanPresentHitstop)
        {
            ClearHitstop();
            return;
        }
        for (int index = 0; index < _hitstop.Length; index++)
        {
            if (_hitstop[index].HoldSeconds <= 0f ||
                TryGetHitstopAttack(index, _hitstop[index].Sequence, out _)) continue;
            _hitstop[index].Cancel();
            if (_targetFreezeTimeline == index) RestoreHitstopTarget();
        }
        if (_targetFreezeTimeline >= 0)
        {
            if (_hitstopRegistry == null || _hitstopTargetRoot == null ||
                !_hitstopTargetRoot.gameObject.activeInHierarchy ||
                !_hitstopRegistry.TryGetTransform(_hitstopTargetId, out Transform current) || current != _hitstopTargetRoot ||
                (_hitstopRegistry.TryGetCharacter(_hitstopTargetId, out ICharacter character) &&
                    (!character.IsAlive || PlayerDownedGate.IsDowned(character))))
                RestoreHitstopTarget();
            else
            {
                _targetFreeze.Tick(delta);
                if (!_targetFreeze.IsActive) RestoreHitstopTarget();
            }
        }
    }

    private void RestoreHitstopTarget()
    {
        _targetFreeze.Restore();
        _targetFreezeTimeline = -1;
        _hitstopTargetId = default;
        _hitstopTargetRoot = null;
    }

    private void ClearHitstop(bool forgetSequences = false)
    {
        // Interruptions consume this sequence too: later multi-target feedback cannot restart it.
        if (forgetSequences) Array.Clear(_hitstop, 0, _hitstop.Length);
        else for (int i = 0; i < _hitstop.Length; i++) _hitstop[i].Cancel();
        RestoreHitstopTarget();
    }

    private void RecordCombatFeedback(
        CombatFeedbackKind kind,
        EntityId targetId,
        Vector2 hitPoint,
        float appliedDamage,
        int simulationTick,
        AttackFailureReason failureReason,
        WeaponAttackTag weaponTag = default,
        Vector2 hitDirection = default,
        bool isFatal = false,
        DamageType damageType = DamageType.Physical)
    {
        CombatFeedbackSequence++;
        if (kind == CombatFeedbackKind.ConfirmedImpact && appliedDamage > 0f)
        {
            // One snapshot per avatar: impacts an observer has not yet received coalesce into the newest one.
            LastObservedImpact = new ObservedImpactSnapshot
            {
                Sequence = CombatFeedbackSequence,
                TargetIdValue = targetId.Value,
                HitPoint = hitPoint,
                WeaponCatalogIndexPlusOne = weaponTag.WeaponCatalogIndexPlusOne,
                HitDirection = hitDirection,
                SourceSlotValue = (byte)weaponTag.SourceSlot,
                AttackTypePlusOne = weaponTag.HasWeaponTag ? (byte)((int)weaponTag.AttackType + 1) : (byte)0
            };
        }
        RPC_ReceiveCombatFeedback(
            CombatFeedbackSequence,
            (int)kind,
            targetId.Value,
            hitPoint,
            appliedDamage,
            simulationTick,
            (int)failureReason,
            (int)weaponTag.SourceSlot,
            weaponTag.AttackSequence,
            weaponTag.WeaponCatalogIndexPlusOne,
            (int)weaponTag.AttackType,
            hitDirection,
            isFatal,
            (int)damageType);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveCombatFeedback(
        int sequence,
        int kindValue,
        int targetIdValue,
        Vector2 hitPoint,
        float appliedDamage,
        int simulationTick,
        int failureReasonValue,
        int sourceSlotValue,
        int attackSequence,
        int weaponCatalogIndexPlusOne,
        int attackTypeValue,
        Vector2 hitDirection,
        bool isFatal,
        int damageTypeValue)
    {
        _pendingFeedbackEvents.Enqueue(new CombatPresentationEvent(
            sequence,
            (CombatFeedbackKind)kindValue,
            new EntityId(targetIdValue),
            hitPoint,
            appliedDamage,
            simulationTick,
            (AttackFailureReason)failureReasonValue,
            new WeaponAttackTag((EquipmentSlot)sourceSlotValue, attackSequence, weaponCatalogIndexPlusOne, (AttackType)attackTypeValue),
            HitReactionMath.NormalizeDirection(hitDirection),
            isFatal,
            (DamageType)damageTypeValue));
    }

    /// <summary>
    /// Authortatively changes the combat enabled state.
    /// </summary>
    public bool TrySetAttackEnabled(bool enabled)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        IsAttackEnabled = enabled;
        if (!enabled)
        {
            CancelPendingRelease();
            AdvanceHandReleases(true);
            WeaponExecutionEndTick = 0;
        }
        return true;
    }

    /// <summary>
    /// Authoritatively assigns a validated active attack strategy without changing
    /// an already running cooldown. Requires State Authority.
    /// </summary>
    public bool TrySetActiveAttack(MonoBehaviour attackSource)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        if (attackSource == null)
        {
            Debug.LogError($"{nameof(PlayerCombatNetworkController)}: Cannot set active attack to null.", this);
            return false;
        }

        if (attackSource is IAttack newAttack)
        {
            _activeAttackSource = attackSource;
            _activeAttack = newAttack;
            HasActiveAttack = true;
            return true;
        }

        Debug.LogError($"{nameof(PlayerCombatNetworkController)}: The component {attackSource.name} does not implement {nameof(IAttack)}.", this);
        return false;
    }

    /// <summary>
    /// Authoritatively removes the active attack strategy without cancelling an
    /// already running cooldown. Requires State Authority.
    /// </summary>
    public bool TryClearActiveAttack()
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        _activeAttackSource = null;
        _activeAttack = null;
        HasActiveAttack = false;
        return true;
    }

    private void CacheDependencies()
    {
        if (_characterSource != null)
        {
            _character = _characterSource as ICharacter;
        }

        if (_character == null)
        {
            _character = GetComponent<ICharacter>() ?? GetComponentInParent<ICharacter>();
        }

        _activeAttack = _activeAttackSource as IAttack;
        _equipmentController ??= GetComponent<PlayerWeaponEquipmentNetworkController>();
        _releaseSpawner ??= GetComponent<IProjectileSpawner>();
        _stamina ??= GetComponent<PlayerStaminaNetworkController>();
        _abilityRuntime ??= GetComponent<PlayerAbilityRuntimeNetworkController>();

        if (_attackOrigin == null)
        {
            _attackOrigin = transform;
        }

        if (_movementController == null)
        {
            _movementController = GetComponent<PlayerMovementNetworkController>();
        }

        if (_shieldDefenseController == null)
        {
            _shieldDefenseController = GetComponent<PlayerShieldDefenseNetworkController>();
        }
    }

    private bool ValidateDependencies()
    {
        if (_character == null)
        {
            Debug.LogError($"{nameof(PlayerCombatNetworkController)} requires a component implementing {nameof(ICharacter)}.", this);
            return false;
        }

        if (_attackOrigin == null)
        {
            Debug.LogError($"{nameof(PlayerCombatNetworkController)} requires an assigned {nameof(_attackOrigin)} Transform.", this);
            return false;
        }

        if (_movementController == null)
        {
            Debug.LogError($"{nameof(PlayerCombatNetworkController)} requires an assigned {nameof(PlayerMovementNetworkController)}.", this);
            return false;
        }

        // This is a one-time composition check, never a gameplay search or an implicit assignment.
        // Generic combat avatars/fixtures deliberately without Empower remain valid with multiplier 1.
        if (_empowerEffect == null &&
            (GetComponent<EmpowerNetworkEffect>() != null || GetComponent<EmpowerAbilityBehaviour>() != null))
        {
            Debug.LogError($"{nameof(PlayerCombatNetworkController)} requires an assigned same-avatar {nameof(EmpowerNetworkEffect)} on an Empower-capable avatar.", this);
            return false;
        }

        if (_empowerEffect != null &&
            (_empowerEffect.gameObject != gameObject || !_empowerEffect.IsOwnerConfigured))
        {
            Debug.LogError($"{nameof(PlayerCombatNetworkController)} requires its assigned {nameof(EmpowerNetworkEffect)} to have a valid same-avatar owner.", this);
            return false;
        }

        return true;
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
            _movementController = GetComponent<PlayerMovementNetworkController>();
        }

        CacheDependencies();
    }
#endif
}

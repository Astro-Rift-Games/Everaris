using System;
using Fusion;
using UnityEngine;

/// <summary>Owns the authoritative initialization of the productive avatar's ability slots.</summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-8)]
public sealed class PlayerAbilityRuntimeNetworkController : NetworkBehaviour
{
    [SerializeField] private RaidAvatarParticipantLink _participantLink;
    [SerializeField] private AbilityDefinitionCatalog _catalog;
    [SerializeField] private PlayerCharacter _playerCharacter;
    [SerializeField] private PlayerStaminaNetworkController _staminaController;
    [SerializeField] private PlayerManaNetworkController _manaController;
    [SerializeField] private PlayerMovementNetworkController _movementController;
    [SerializeField] private AbilityAreaTargetFinder _areaTargetFinder;
    [SerializeField] private AbilityExecutionBehaviour[] _executionBehaviours = System.Array.Empty<AbilityExecutionBehaviour>();

    [Networked] private NetworkBool InitializationConfirmed { get; set; }
    [Networked] private NetworkButtons PreviousAbilityButtons { get; set; }
    [Networked] private AbilityExecutionSnapshot Slot1Execution { get; set; }
    [Networked] private AbilityExecutionSnapshot Slot2Execution { get; set; }

    private AbilityRuntimeSlots _slots;
    private NetworkRaidParticipant _boundParticipant;
    private RaidParticipantConnectivity _boundConnectivity;
    private NetworkString<_32> _boundGeneration;
    private NetworkSpawnManager _spawnManager;
    private PlayerCombatNetworkController _combat;
    private PlayerWeaponEquipmentNetworkController _equipment;
    private PlayerInteractionNetworkController _interaction;
    private PlayerLootReceiver _lootReceiver;
    private bool _spawned;
    private bool _restoreSpawn;
    private bool _ended;
    private bool _invalid;
    private bool _baselineAbilityInput;
    private bool _restoreInputBaselined;
    private NetworkButtons _activationRequests;
    private int _requestTick;
    private AbilityExecutionBehaviour _slot1Behaviour;
    private AbilityExecutionBehaviour _slot2Behaviour;
    private bool _rebindExecutions;
    private AbilityActivationFailure _slot1Failure;
    private AbilityActivationFailure _slot2Failure;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private bool _hasSandboxSlotOverride;
    private PreparedAbilityLoadout _sandboxLoadout;
    private bool _sandboxIgnoreSessionRules;
#endif

    /// <summary>True only for the confirmed, resolved runtime of the current productive avatar.</summary>
    public bool IsInitialized => isActiveAndEnabled && _spawned && Object != null && Object.IsValid &&
        InitializationConfirmed && !_ended && !_invalid && _slots != null &&
        TryResolveCurrentParticipant(out _);

    public override void Spawned()
    {
        _spawned = true;
        _restoreSpawn = HostMigrationRestoreUtility.IsRestoreSpawn(this);
        _baselineAbilityInput = _restoreSpawn;
        _restoreInputBaselined = false;
        _activationRequests = default;
        _spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        _combat = GetComponent<PlayerCombatNetworkController>();
        _equipment = GetComponent<PlayerWeaponEquipmentNetworkController>();
        _interaction = GetComponent<PlayerInteractionNetworkController>();
        _lootReceiver = GetComponent<PlayerLootReceiver>();
        _ended = false;
        _invalid = false;
        ClearLocalBinding();
        if (_participantLink == null || _catalog == null || _playerCharacter == null || _staminaController == null ||
            _manaController == null || _movementController == null || _areaTargetFinder == null ||
            !_areaTargetFinder.IsConfigured)
        {
            RejectConfiguration("Raid ability runtime requires participant, catalog, character, Stamina, Mana, movement and a configured area target finder.");
            return;
        }
        ValidateBehaviours();
    }

    public override void FixedUpdateNetwork()
    {
        _activationRequests = default;
        RefreshBinding();
        if (!isActiveAndEnabled || !HasStateAuthority || _ended || _invalid) return;
        if (IsInitialized && Runner.IsForward)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_pendingSandboxOverride)
            {
                _pendingSandboxOverride = false;
                SandboxSetIgnoreSessionRules(true);
                SandboxOverrideSlots(_pendingOverrideSlot1, _pendingOverrideSlot2, out string err);
                if (err != null) Debug.LogWarning($"[AbilityDebug] Override slots failed: {err}", this);
                else Debug.Log($"[AbilityDebug] Overrode slots to: {_pendingOverrideSlot1.Value}, {_pendingOverrideSlot2.Value}", this);
            }
            if (_pendingSandboxResetCooldowns)
            {
                _pendingSandboxResetCooldowns = false;
                SandboxResetCooldowns();
            }
            if (_pendingDebugSpawnProjectile)
            {
                _pendingDebugSpawnProjectile = false;
                SpawnDebugHostileProjectile();
            }
#endif
            RebindExecutions();
            ProgressExecution(UniversalAbilitySlot.Slot1);
            ProgressExecution(UniversalAbilitySlot.Slot2);
        }
        if (!GetInput(out PlayerNetworkInput input)) return;

        NetworkButtons current = default;
        current.Set(PlayerInputButton.AbilitySlot1, input.Buttons.IsSet(PlayerInputButton.AbilitySlot1));
        current.Set(PlayerInputButton.AbilitySlot2, input.Buttons.IsSet(PlayerInputButton.AbilitySlot2));
        NetworkButtons previous = PreviousAbilityButtons;
        // Consume edges before availability so held input cannot queue for binding.
        PreviousAbilityButtons = current;
        if (_baselineAbilityInput || (_restoreSpawn && !_restoreInputBaselined))
        {
            _baselineAbilityInput = false;
            _restoreInputBaselined = true;
            return;
        }
        _requestTick = Runner.Tick.Raw;
        _activationRequests.Set(PlayerInputButton.AbilitySlot1,
            current.WasPressed(previous, PlayerInputButton.AbilitySlot1) && IsSlotAvailable(UniversalAbilitySlot.Slot1));
        _activationRequests.Set(PlayerInputButton.AbilitySlot2,
            current.WasPressed(previous, PlayerInputButton.AbilitySlot2) && IsSlotAvailable(UniversalAbilitySlot.Slot2));
        if (!Runner.IsForward) return;
        // Stable authoritative processing order, not cross-slot exclusivity.
        if (WasActivationRequested(UniversalAbilitySlot.Slot1)) _slot1Failure = TryStartExecution(UniversalAbilitySlot.Slot1);
        if (WasActivationRequested(UniversalAbilitySlot.Slot2)) _slot2Failure = TryStartExecution(UniversalAbilitySlot.Slot2);
    }

    public override void Render()
    {
        if (!HasStateAuthority)
        {
            RefreshBinding();
        }
    }

    public bool TryGetSlot(UniversalAbilitySlot slot, out AbilityRuntimeSlot state)
    {
        state = default;
        return IsInitialized && _slots.TryGetSlot(slot, out state);
    }

    /// <summary>Reports prepared-slot availability, not activation eligibility or affordability.</summary>
    public bool IsSlotAvailable(UniversalAbilitySlot slot) =>
        TryGetSlot(slot, out var state) && state.IsPrepared;

    /// <summary>Reads copied execution even while local bindings are disabled or awaiting restore fixup.</summary>
    public bool HasActiveExecution
    {
        get
        {
            if (!_spawned || Object == null || !Object.IsValid || _ended || _invalid || !InitializationConfirmed)
                return false;
            if (_participantLink != null && _participantLink.TryResolveParticipant(out var participant) &&
                (participant.State != RaidParticipantState.Raiding ||
                 (_boundGeneration.Length > 0 && (!participant.RaidGenerationId.Equals(_boundGeneration) ||
                                                 participant.CurrentAvatarId != Object.Id)))) return false;
            return Slot1Execution.IsActive || Slot2Execution.IsActive;
        }
    }

    /// <summary>Derived from copied phases on every simulating peer, including prediction and restore; no second modifier state.</summary>
    public float VoluntaryMovementSpeedMultiplier
    {
        get
        {
            if (!HasActiveExecution) return 1f;
            return Mathf.Min(ReadMovementMultiplier(UniversalAbilitySlot.Slot1),
                ReadMovementMultiplier(UniversalAbilitySlot.Slot2));
        }
    }

    private float ReadMovementMultiplier(UniversalAbilitySlot slot)
    {
        var state = ReadExecution(slot);
        if (!state.IsActive) return 1f;
        var behaviour = ReadBehaviour(slot);
        // Movement precedes runtime binding. Resolve only the immutable definition during restore/prediction;
        // this query must never initialize, pay, rebind an execution, or change its deadlines.
        if (behaviour == null && _participantLink != null && _executionBehaviours != null &&
            _participantLink.TryResolveParticipant(out var participant) && participant.CurrentAvatarId == Object.Id &&
            TryResolvePreparedLoadout(participant, out var prepared))
        {
            foreach (var candidate in _executionBehaviours)
                if (candidate != null && candidate.Definition != null && candidate.Definition.AbilityId == prepared.Get(slot))
                { behaviour = candidate; break; }
        }
        if (behaviour == null || !behaviour.isActiveAndEnabled) return 1f;
        float multiplier = behaviour.GetVoluntaryMovementSpeedMultiplier(state);
        return AttackTiming.IsFinite(multiplier) ? Mathf.Clamp01(multiplier) : 1f;
    }

    public bool TryGetExecutionSnapshot(UniversalAbilitySlot slot, out AbilityExecutionSnapshot snapshot)
    {
        snapshot = default;
        if (!TryGetSlot(slot, out _)) return false;
        snapshot = ReadExecution(slot);
        return true;
    }

    public bool IsOnCooldown(UniversalAbilitySlot slot) =>
        TryGetExecutionSnapshot(slot, out var snapshot) && !snapshot.Cooldown.ExpiredOrNotRunning(Runner);

    public float GetRemainingCooldownSeconds(UniversalAbilitySlot slot) =>
        TryGetExecutionSnapshot(slot, out var snapshot) ? Mathf.Max(0f, snapshot.Cooldown.RemainingTime(Runner) ?? 0f) : 0f;

    /// <summary>Last local authoritative attempt, not a replicated presentation notification.</summary>
    public AbilityActivationFailure GetLastActivationFailure(UniversalAbilitySlot slot) => slot switch
    {
        UniversalAbilitySlot.Slot1 => _slot1Failure,
        UniversalAbilitySlot.Slot2 => _slot2Failure,
        _ => AbilityActivationFailure.PlayerUnavailable
    };

    /// <summary>
    /// Explicit simulation operation scoped to one accepted execution identity. Reasons after
    /// <see cref="AbilityExecutionStopReason.Fall"/> belong to the runtime and cannot be requested.
    /// </summary>
    public bool TryInterrupt(UniversalAbilitySlot slot, uint sequence, AbilityExecutionStopReason reason)
    {
        if (!HasStateAuthority || Runner == null || !Runner.IsSimulationUpdating || !Runner.IsForward ||
            reason == AbilityExecutionStopReason.Completed || reason > AbilityExecutionStopReason.Fall ||
            !TryGetExecutionSnapshot(slot, out var snapshot) ||
            !snapshot.IsActive || snapshot.Sequence != sequence) return false;
        if (!MustStopFor(ReadBehaviour(slot), reason)) return false;
        StopExecution(slot, reason);
        return true;
    }

    // A continuous ability declares in its definition which crowd control it tolerates (Doc 11 §8.1, §9). For the others
    // Stun is always mandatory and Knockback is the behaviour's decision.
    private static bool MustStopFor(AbilityExecutionBehaviour behaviour, AbilityExecutionStopReason reason)
    {
        if (IsContinuous(behaviour)) return !behaviour.Definition.ToleratesInterruption(reason);
        bool mandatory = reason == AbilityExecutionStopReason.ParticipationEnded ||
                         reason == AbilityExecutionStopReason.ConfigurationUnavailable ||
                         reason == AbilityExecutionStopReason.Downed ||
                         reason == AbilityExecutionStopReason.Stun ||
                         reason == AbilityExecutionStopReason.Fall;
        return mandatory || (behaviour != null && behaviour.CanInterrupt(reason));
    }

    private static bool IsContinuous(AbilityExecutionBehaviour behaviour) =>
        behaviour != null && behaviour.Definition != null && behaviour.Definition.IsContinuous;

    /// <summary>
    /// Asks every active execution, Slot1 then Slot2, to stop for <paramref name="reason"/> through
    /// <see cref="TryInterrupt"/>, so each behavior still decides whether a non-mandatory reason applies.
    /// Returns how many executions stopped. Same authority and forward-simulation rules as <see cref="TryInterrupt"/>.
    /// </summary>
    public int InterruptActiveExecutions(AbilityExecutionStopReason reason)
    {
        int interrupted = 0;
        if (TryInterruptActive(UniversalAbilitySlot.Slot1, reason)) interrupted++;
        if (TryInterruptActive(UniversalAbilitySlot.Slot2, reason)) interrupted++;
        return interrupted;
    }

    private bool TryInterruptActive(UniversalAbilitySlot slot, AbilityExecutionStopReason reason) =>
        TryGetExecutionSnapshot(slot, out var snapshot) && snapshot.IsActive &&
        TryInterrupt(slot, snapshot.Sequence, reason);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>Sandbox query: true when a catalog ability has an avatar execution behaviour bound.</summary>
    public bool SandboxHasBehaviour(AbilityId abilityId)
    {
        if (_executionBehaviours == null || !abilityId.IsValid) return false;
        foreach (var behaviour in _executionBehaviours)
            if (behaviour != null && behaviour.Definition != null && behaviour.Definition.AbilityId == abilityId) return true;
        return false;
    }

    /// <summary>
    /// Sandbox-only: replaces the prepared pair, bypassing Town and the prepared loadout. State Authority,
    /// forward simulation only. Active executions are stopped first (mandatory reason); changed slots lose
    /// their cooldown. Empty ids clear a slot. The override survives rebinding.
    /// </summary>
    public bool SandboxOverrideSlots(AbilityId slot1, AbilityId slot2, out string error)
    {
        error = null;
        if (!_spawned || _invalid || _ended || _catalog == null || !HasStateAuthority || Runner == null ||
            !Runner.IsSimulationUpdating || !Runner.IsForward)
        {
            error = "Slot override requires a spawned runtime and State Authority forward simulation.";
            return false;
        }
        if (!SandboxLoadoutRules.TryValidateAbilityPair(slot1, slot2,
                id => _catalog.TryGet(id, out _) && SandboxHasBehaviour(id), out error)) return false;
        var loadout = new PreparedAbilityLoadout(slot1, slot2);
        if (!AbilityRuntimeSlots.TryCreate(loadout, _catalog, out var resolved, out error)) return false;
        if (_slots != null)
        {
            InterruptActiveExecutions(AbilityExecutionStopReason.ConfigurationUnavailable);
            if (Slot1Execution.IsActive || Slot2Execution.IsActive)
            {
                error = "An active ability execution could not be stopped.";
                return false;
            }
        }
        _sandboxLoadout = loadout;
        _hasSandboxSlotOverride = true;
        if (_slots == null) return true; // Applied by the next binding.
        _slots = resolved;
        _slot1Behaviour = ResolveBehaviour(UniversalAbilitySlot.Slot1);
        _slot2Behaviour = ResolveBehaviour(UniversalAbilitySlot.Slot2);
        ClearSandboxExecution(UniversalAbilitySlot.Slot1);
        ClearSandboxExecution(UniversalAbilitySlot.Slot2);
        _slot1Failure = AbilityActivationFailure.None;
        _slot2Failure = AbilityActivationFailure.None;
        return true;
    }

    /// <summary>Sandbox-only: true while cast-time attribute requirements are ignored.</summary>
    public bool SandboxIgnoreSessionRules => _sandboxIgnoreSessionRules;

    /// <summary>
    /// Sandbox-only: when enabled, the cast-time attribute-requirement check is skipped. Alive/downed, match
    /// phase, action compatibility, cooldown, resource and aim rules still apply. State Authority only; off by default.
    /// </summary>
    public bool SandboxSetIgnoreSessionRules(bool enabled)
    {
        if (!HasStateAuthority) return false;
        _sandboxIgnoreSessionRules = enabled;
        return true;
    }

    /// <summary>Sandbox-only: clears both slot cooldowns without touching active phases. State Authority.</summary>
    public bool SandboxResetCooldowns()
    {
        if (!HasStateAuthority || !IsInitialized) return false;
        ClearSandboxCooldown(UniversalAbilitySlot.Slot1);
        ClearSandboxCooldown(UniversalAbilitySlot.Slot2);
        return true;
    }

    /// <summary>
    /// Sandbox-only: starts <paramref name="slot"/> through the real <c>TryStartExecution</c> path, exactly as an
    /// accepted rising-edge input would. Must be called from State Authority forward simulation
    /// (<c>FixedUpdateNetwork</c>). The outcome is also stored as the slot's last activation failure.
    /// </summary>
    public AbilityActivationFailure SandboxCast(UniversalAbilitySlot slot)
    {
        if (!_spawned || _invalid || _ended || !HasStateAuthority || Runner == null || !Runner.IsSimulationUpdating ||
            !Runner.IsForward || !IsInitialized) return AbilityActivationFailure.PlayerUnavailable;
        if (!IsSlotAvailable(slot)) return AbilityActivationFailure.MissingBehaviour; // Empty slot.
        var failure = TryStartExecution(slot);
        if (slot == UniversalAbilitySlot.Slot1) _slot1Failure = failure;
        else _slot2Failure = failure;
        return failure;
    }

    private void ClearSandboxCooldown(UniversalAbilitySlot slot)
    {
        var state = ReadExecution(slot);
        state.Cooldown = TickTimer.None;
        WriteExecution(slot, state);
    }

    // Keeps the sequence so identities stay monotonic; the slot content changed, so nothing else carries over.
    private void ClearSandboxExecution(UniversalAbilitySlot slot)
    {
        var state = ReadExecution(slot);
        state.Phase = AbilityExecutionPhase.Idle;
        state.PhaseDeadline = TickTimer.None;
        state.NextPeriodicCost = TickTimer.None;
        state.Cooldown = TickTimer.None;
        state.AimDirection = default;
        WriteExecution(slot, state);
    }

    private bool _pendingSandboxOverride;
    private AbilityId _pendingOverrideSlot1;
    private AbilityId _pendingOverrideSlot2;
    private bool _pendingSandboxResetCooldowns;
    private bool _pendingDebugSpawnProjectile;

    public void RequestDebugOverrideSlots(AbilityId slot1, AbilityId slot2)
    {
        if (HasStateAuthority)
        {
            _pendingOverrideSlot1 = slot1;
            _pendingOverrideSlot2 = slot2;
            _pendingSandboxOverride = true;
        }
        else
        {
            RPC_RequestDebugOverrideSlots(slot1.Value, slot2.Value);
        }
    }

    public void RequestDebugOverrideSlot(UniversalAbilitySlot slot, AbilityId abilityId)
    {
        AbilityId currentSlot1 = _slots != null && _slots.TryGetSlot(UniversalAbilitySlot.Slot1, out var s1) ? s1.AbilityId : default;
        AbilityId currentSlot2 = _slots != null && _slots.TryGetSlot(UniversalAbilitySlot.Slot2, out var s2) ? s2.AbilityId : default;

        if (slot == UniversalAbilitySlot.Slot1)
            RequestDebugOverrideSlots(abilityId, currentSlot2.IsValid && currentSlot2 != abilityId ? currentSlot2 : default);
        else
            RequestDebugOverrideSlots(currentSlot1.IsValid && currentSlot1 != abilityId ? currentSlot1 : default, abilityId);
    }

    public void RequestDebugResetCooldowns()
    {
        if (HasStateAuthority) _pendingSandboxResetCooldowns = true;
        else RPC_RequestDebugResetCooldowns();
    }

    public void RequestDebugSpawnHostileProjectileTowardMe()
    {
        if (HasStateAuthority) _pendingDebugSpawnProjectile = true;
        else RPC_RequestDebugSpawnHostileProjectile();
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    private void RPC_RequestDebugOverrideSlots(string slot1, string slot2)
    {
        _pendingOverrideSlot1 = new AbilityId(slot1);
        _pendingOverrideSlot2 = new AbilityId(slot2);
        _pendingSandboxOverride = true;
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    private void RPC_RequestDebugResetCooldowns()
    {
        _pendingSandboxResetCooldowns = true;
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    private void RPC_RequestDebugSpawnHostileProjectile()
    {
        _pendingDebugSpawnProjectile = true;
    }

    private void SpawnDebugHostileProjectile()
    {
        var arcane = GetComponent<ArcaneProjectileAbilityBehaviour>();
        var spawner = GetComponent<FusionProjectileSpawner>() ?? FindAnyObjectByType<FusionProjectileSpawner>();
        if (arcane == null || spawner == null)
        {
            Debug.LogWarning("[PlayerAbilityRuntimeNetworkController] Missing ArcaneProjectileAbilityBehaviour or FusionProjectileSpawner.", this);
            return;
        }

        Vector2 playerPos = transform.position;
        Vector2 facing = _movementController != null ? _movementController.FacingDirection : Vector2.right;
        if (facing.sqrMagnitude < 0.001f) facing = Vector2.right;

        Vector2 spawnOrigin = playerPos + facing * 4f;
        Vector2 dir = -facing;

        var request = new ProjectileSpawnRequest(
            new EntityId(0),
            spawnOrigin,
            dir,
            10f,
            DamageType.Magical,
            8f,
            3f,
            10f,
            Runner.Tick.Raw,
            projectilePrefab: arcane.ProjectilePrefab,
            impactLayerMask: arcane.ImpactLayerMask.value,
            isUnbounded: false,
            enemyOnly: false
        );

        var result = spawner.Spawn(request);
        Debug.Log($"[PlayerAbilityRuntimeNetworkController] Spawned hostile test projectile towards player: {result.WasSpawned}", this);
    }
#endif

    /// <summary>Raised on the owning Input Authority peer when State Authority rejected a slot activation.</summary>
    public event Action<UniversalAbilitySlot, AbilityActivationFailure> ActivationRejected;

    /// <summary>Raised on the owning Input Authority peer when State Authority stopped an active execution early.</summary>
    public event Action<UniversalAbilitySlot, AbilityExecutionStopReason> ExecutionInterrupted;

    // One-shot presentation notices: not state, never read by simulation, never replayed on restore or rebind.
    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_NotifyActivationRejected(byte slot, byte failure) =>
        ActivationRejected?.Invoke((UniversalAbilitySlot)slot, (AbilityActivationFailure)failure);

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_NotifyExecutionInterrupted(byte slot, byte reason) =>
        ExecutionInterrupted?.Invoke((UniversalAbilitySlot)slot, (AbilityExecutionStopReason)reason);

    private AbilityActivationFailure TryStartExecution(UniversalAbilitySlot slot)
    {
        // The slot of an active continuous ability ends it instead of starting another one.
        var failure = ReadExecution(slot).IsActive && IsContinuous(ReadBehaviour(slot))
            ? TryDeactivate(slot)
            : TryStartExecutionCore(slot);
        if (HasStateAuthority && Runner != null && Runner.IsForward && AbilityFeedbackPolicy.ShouldNotifyRejection(failure))
            RPC_NotifyActivationRejected((byte)slot, (byte)failure);
        return failure;
    }

    /// <summary>
    /// Voluntary end of an active continuous ability: free, and separated from the previous and the next use of the
    /// slot by the toggle cooldown. A player who cannot act cannot use the slot for this either.
    /// </summary>
    private AbilityActivationFailure TryDeactivate(UniversalAbilitySlot slot)
    {
        if (!_playerCharacter.IsAlive || PlayerDownedGate.IsDowned(_playerCharacter) ||
            PlayerStunGate.IsStunned(_playerCharacter)) return AbilityActivationFailure.PlayerUnavailable;
        var state = ReadExecution(slot);
        if (!state.Cooldown.ExpiredOrNotRunning(Runner)) return AbilityActivationFailure.Cooldown;
        state.Cooldown = TickTimer.CreateFromSeconds(Runner, ReadBehaviour(slot).Definition.CooldownSeconds);
        WriteExecution(slot, state);
        StopExecution(slot, AbilityExecutionStopReason.Deactivated);
        return AbilityActivationFailure.None;
    }

    private AbilityActivationFailure TryStartExecutionCore(UniversalAbilitySlot slot)
    {
        bool isLockpicking = _interaction != null && _interaction.HasActiveChanneledInteraction;
        bool hasAltarRitual = _lootReceiver != null && _lootReceiver.HasActiveAltarRitual;
        if (!TryBuildContext(slot, out var context) || !_playerCharacter.IsAlive ||
            (PlayerDownedGate.IsDowned(_playerCharacter) ||
             !CombatActionCompatibilityRules.CanStartAbility(
                 PlayerConsumptionGate.IsConsuming(_playerCharacter), isLockpicking, hasAltarRitual) ||
             PlayerStunGate.IsStunned(_playerCharacter) || PlayerShieldDefenseGate.IsDefending(_playerCharacter) ||
             PlayerElevationActionGate.IsActionBlocked(_playerCharacter))) return AbilityActivationFailure.PlayerUnavailable;
        var match = _spawnManager != null ? _spawnManager.MatchController : null;
        if (match != null && match.Phase != NetworkMatchController.MatchPhase.InProgress)
            return AbilityActivationFailure.PlayerUnavailable;
        // Reject the new intention without altering the accepted weapon execution or its release.
        if (_combat != null && (_combat.IsExecutingWeaponAttack || _combat.HasPendingAttackRelease))
            return AbilityActivationFailure.AttackInProgress;
        var behaviour = ReadBehaviour(slot);
        if (behaviour == null || !behaviour.isActiveAndEnabled) return AbilityActivationFailure.MissingBehaviour;
        bool requirementsMet = context.Definition.AreAttributeRequirementsSatisfiedBy(context.Attributes);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        requirementsMet = SandboxRuleBypass.EvaluateRequirements(_sandboxIgnoreSessionRules, requirementsMet);
#endif
        if (!requirementsMet) return AbilityActivationFailure.RequirementsNotMet;
        var state = ReadExecution(slot);
        if (state.IsActive) return AbilityActivationFailure.AlreadyExecuting;
        if (state.Sequence == uint.MaxValue) return AbilityActivationFailure.PlayerUnavailable;
        if (!state.Cooldown.ExpiredOrNotRunning(Runner)) return AbilityActivationFailure.Cooldown;
        // Resolved before planning so a behavior can validate against the direction this execution will capture,
        // and before payment so an unusable direction rejects without cost, sequence or cooldown.
        if (!AbilityAimResolver.TryResolve(_movementController.FacingDirection, out Vector2 aimDirection))
            return AbilityActivationFailure.AimUnavailable;
        if (!behaviour.TryPlanStart(context.WithAim(aimDirection), out var plan)) return AbilityActivationFailure.BehaviourRejected;
        if (!plan.IsValidStart) return AbilityActivationFailure.InvalidPlan;
        var payment = TryPay(context.Definition.Resource, context.Definition.Cost);
        if (payment != AbilityActivationFailure.None) return payment;

        state.Sequence++;
        state.Phase = plan.Phase;
        state.PhaseDeadline = CreateDeadline(plan.DurationSeconds);
        state.NextPeriodicCost = CreatePeriodicCostTimer(context.Definition, plan.Phase);
        state.Cooldown = TickTimer.CreateFromSeconds(Runner, context.Definition.CooldownSeconds);
        state.AimDirection = aimDirection; // Captured once with the sequence; never re-read for this execution.
        WriteExecution(slot, state);
        // Any accepted ability use restarts the Raid gem socketing combat window (TASK-344 T6b).
        _combat?.RecordOffensiveAction();
        PlayerReviveGate.InterruptIfReviving(_playerCharacter);
        behaviour.Begin(context.WithAim(aimDirection), state);
        return AbilityActivationFailure.None;
    }

    /// <summary>
    /// Pays one whole ability cost, on activation or for a period, or nothing at all. It never takes part of a cost.
    /// </summary>
    private AbilityActivationFailure TryPay(AbilityResourceType resource, int baseCost)
    {
        switch (resource)
        {
            case AbilityResourceType.Stamina:
                return _staminaController.CanSpend(baseCost) && _staminaController.TrySpend(baseCost)
                    ? AbilityActivationFailure.None
                    : AbilityActivationFailure.InsufficientResource;
            case AbilityResourceType.Mana:
                if (!_manaController.IsInitialized) return AbilityActivationFailure.ResourceUnavailable;
                // Concentración reduces the cost once; the same value decides affordability and is the one paid.
                if (!TryResolveManaCost(resource, baseCost, out float manaCost)) return AbilityActivationFailure.ResourceUnavailable;
                return _manaController.CanSpend(manaCost) && _manaController.TrySpend(manaCost)
                    ? AbilityActivationFailure.None
                    : AbilityActivationFailure.InsufficientResource;
            default:
                return AbilityActivationFailure.ResourceUnavailable;
        }
    }

    // The gem totals derive from the replicated equipment (cached by revision), so this is cheap and allocation-free per payment.
    // An unresolvable gem configuration was already reported once: the cost is unknown, so the payment is refused, not defaulted.
    private bool TryResolveManaCost(AbilityResourceType resource, int baseCost, out float cost)
    {
        GemEffectTotals gemEffects = GemEffectTotals.None;
        if (_equipment != null && !_equipment.TryGetGemEffects(out gemEffects))
        {
            cost = 0f;
            return false;
        }

        cost = AbilityCostRules.ResolveCost(resource, baseCost, gemEffects.FocusReduction);
        return true;
    }

    private void ProgressExecution(UniversalAbilitySlot slot)
    {
        var state = ReadExecution(slot);
        if (!state.IsActive) return;
        if (!_playerCharacter.IsAlive || (PlayerDownedGate.IsDowned(_playerCharacter) || PlayerConsumptionGate.IsConsuming(_playerCharacter)))
        {
            StopExecution(slot, AbilityExecutionStopReason.Downed);
            return;
        }
        var behaviour = ReadBehaviour(slot);
        if (behaviour == null || !behaviour.isActiveAndEnabled)
        {
            StopExecution(slot, AbilityExecutionStopReason.ConfigurationUnavailable);
            return;
        }
        if (!TryBuildContext(slot, out var context, state.AimDirection)) return; // Temporary restore dependencies remain pending.
        if (context.Definition.IsContinuous && !TryKeepContinuousExecution(slot, context.Definition, ref state)) return;
        var step = behaviour.Simulate(context, state);
        if (step.Phase == AbilityExecutionPhase.Idle)
        {
            StopExecution(slot, AbilityExecutionStopReason.Completed);
            return;
        }
        if (step.Phase == state.Phase) return; // Preserve original timer; never restart it each tick.
        if (!step.IsValidStart || state.Phase != AbilityExecutionPhase.Preparing ||
            step.Phase != AbilityExecutionPhase.Executing || !state.PhaseDeadline.Expired(Runner))
        {
            StopExecution(slot, AbilityExecutionStopReason.ConfigurationUnavailable);
            return;
        }
        state.Phase = step.Phase;
        state.PhaseDeadline = CreateDeadline(step.DurationSeconds);
        state.NextPeriodicCost = CreatePeriodicCostTimer(context.Definition, step.Phase);
        WriteExecution(slot, state);
    }

    /// <summary>
    /// Charges an active continuous ability when a full second has passed, and ends it when it cannot go on. Returns
    /// false when it ended. While Mana is still waiting for its restored state, the payment stays due and is
    /// charged once afterwards.
    /// </summary>
    private bool TryKeepContinuousExecution(UniversalAbilitySlot slot, AbilityDefinition definition,
        ref AbilityExecutionSnapshot state)
    {
        bool usesMana = definition.Resource == AbilityResourceType.Mana;
        // Doc 21 §8.2: only the periodic Mana abilities end with the connection.
        if (usesMana && _boundConnectivity != null && _boundConnectivity.IsDisconnected)
        {
            StopExecution(slot, AbilityExecutionStopReason.Disconnected);
            return false;
        }

        if (!state.NextPeriodicCost.Expired(Runner) || (usesMana && !_manaController.IsInitialized)) return true;
        var payment = TryPay(definition.Resource, definition.CostPerSecond);
        if (payment != AbilityActivationFailure.None)
        {
            StopExecution(slot, payment == AbilityActivationFailure.InsufficientResource
                ? AbilityExecutionStopReason.ResourceDepleted
                : AbilityExecutionStopReason.ConfigurationUnavailable);
            return false;
        }

        state.NextPeriodicCost = CreatePeriodicCostTimer(definition, state.Phase);
        WriteExecution(slot, state);
        return true;
    }

    private TickTimer CreatePeriodicCostTimer(AbilityDefinition definition, AbilityExecutionPhase phase) =>
        definition.IsContinuous && phase == AbilityExecutionPhase.Executing
            ? TickTimer.CreateFromSeconds(Runner, 1f)
            : TickTimer.None;

    private void StopExecution(UniversalAbilitySlot slot, AbilityExecutionStopReason reason)
    {
        var state = ReadExecution(slot);
        if (!state.IsActive) return;
        var stopped = state;
        state.Phase = AbilityExecutionPhase.Idle;
        state.PhaseDeadline = TickTimer.None;
        state.NextPeriodicCost = TickTimer.None;
        state.AimDirection = default; // The callback still receives the captured direction through `stopped`.
        WriteExecution(slot, state); // Commit before callback: no repeated completion/reentrant stop.
        if (Runner != null && Runner.IsForward && AbilityFeedbackPolicy.ShouldNotifyInterruption(reason))
            RPC_NotifyExecutionInterrupted((byte)slot, (byte)reason);
        var behaviour = ReadBehaviour(slot);
        // Stop must not depend on live slot binding: the cached behaviour survives a transient unresolve.
        if (behaviour != null && TryBuildStopContext(slot, behaviour, stopped.AimDirection, out var context))
            behaviour.Stop(context, stopped, reason);
    }

    private bool TryBuildStopContext(UniversalAbilitySlot slot, AbilityExecutionBehaviour behaviour, Vector2 aimDirection,
        out AbilityExecutionContext context)
    {
        context = default;
        if (behaviour.Definition == null || !_participantLink.TryGetCharacterAttributeState(out var attributes)) return false;
        context = new AbilityExecutionContext(Runner, _playerCharacter, slot, behaviour.Definition, attributes, _areaTargetFinder,
            aimDirection);
        return true;
    }

    private void RebindExecutions()
    {
        if (!_rebindExecutions) return;
        if (!_participantLink.TryGetCharacterAttributeState(out _)) return;
        _rebindExecutions = false;
        RebindExecution(UniversalAbilitySlot.Slot1);
        RebindExecution(UniversalAbilitySlot.Slot2);
    }

    private void RebindExecution(UniversalAbilitySlot slot)
    {
        var state = ReadExecution(slot);
        var behaviour = ReadBehaviour(slot);
        if (state.IsActive && behaviour != null && TryBuildContext(slot, out var context, state.AimDirection))
            behaviour.Rebind(context, state);
    }

    private bool TryBuildContext(UniversalAbilitySlot slot, out AbilityExecutionContext context, Vector2 aimDirection = default)
    {
        context = default;
        if (_slots == null || !_slots.TryGetSlot(slot, out var prepared) || !prepared.IsPrepared ||
            !_participantLink.TryGetCharacterAttributeState(out var attributes)) return false;
        context = new AbilityExecutionContext(Runner, _playerCharacter, slot, prepared.Definition, attributes, _areaTargetFinder,
            aimDirection);
        return true;
    }

    private TickTimer CreateDeadline(float seconds) => seconds > 0f ? TickTimer.CreateFromSeconds(Runner, seconds) : TickTimer.None;
    private AbilityExecutionSnapshot ReadExecution(UniversalAbilitySlot slot) =>
        slot == UniversalAbilitySlot.Slot1 ? Slot1Execution : Slot2Execution;
    private AbilityExecutionBehaviour ReadBehaviour(UniversalAbilitySlot slot) =>
        slot == UniversalAbilitySlot.Slot1 ? _slot1Behaviour : _slot2Behaviour;
    private void WriteExecution(UniversalAbilitySlot slot, in AbilityExecutionSnapshot state)
    {
        if (slot == UniversalAbilitySlot.Slot1) Slot1Execution = state;
        else Slot2Execution = state;
    }

    private void ValidateBehaviours()
    {
        if (_executionBehaviours == null)
        {
            RejectConfiguration("Raid ability execution bindings must be an explicit array; empty is supported.");
            return;
        }
        for (int index = 0; index < _executionBehaviours.Length; index++)
        {
            var behaviour = _executionBehaviours[index];
            if (behaviour == null || behaviour.gameObject != gameObject || !_catalog.TryGetId(behaviour.Definition, out _))
            {
                RejectConfiguration("Raid ability execution binding must reference an avatar behavior and canonical catalog definition.");
                return;
            }
            for (int previous = 0; previous < index; previous++)
            {
                if (_executionBehaviours[previous].Definition != behaviour.Definition) continue;
                RejectConfiguration("Raid ability execution bindings contain a duplicate definition.");
                return;
            }
        }
    }

    private AbilityExecutionBehaviour ResolveBehaviour(UniversalAbilitySlot slot)
    {
        if (!_slots.TryGetSlot(slot, out var prepared) || !prepared.IsPrepared) return null;
        foreach (var behaviour in _executionBehaviours)
            if (behaviour.Definition == prepared.Definition) return behaviour;
        return null;
    }

    /// <summary>Reports a slot intention only within the current authoritative simulation tick.</summary>
    public bool WasActivationRequested(UniversalAbilitySlot slot)
    {
        if (!isActiveAndEnabled || !_spawned || Object == null || !Object.IsValid ||
            !HasStateAuthority || !Runner.IsSimulationUpdating || _requestTick != Runner.Tick.Raw ||
            !IsSlotAvailable(slot)) return false;
        return slot switch
        {
            UniversalAbilitySlot.Slot1 => _activationRequests.IsSet(PlayerInputButton.AbilitySlot1),
            UniversalAbilitySlot.Slot2 => _activationRequests.IsSet(PlayerInputButton.AbilitySlot2),
            _ => false
        };
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _spawned = false;
        ClearLocalBinding();
    }

    private void OnDisable()
    {
        _activationRequests = default;
        _baselineAbilityInput = true;
        _slots = null;
        _boundParticipant = null;
        _rebindExecutions = true;
    }
    private void OnDestroy() => ClearLocalBinding();

    private void RefreshBinding()
    {
        if (!isActiveAndEnabled || !_spawned || Object == null || !Object.IsValid || _ended || _invalid)
        {
            return;
        }

        NetworkMatchController match = _spawnManager != null ? _spawnManager.MatchController : null;
        if (match != null && (match.Phase == NetworkMatchController.MatchPhase.Closing ||
                              match.Phase == NetworkMatchController.MatchPhase.Finished))
        {
            EndParticipation();
            return;
        }

        if (_participantLink == null || !_participantLink.TryResolveParticipant(out var participant))
        {
            // Missing references may be temporary during restore fixup; never reset copied state.
            _slots = null;
            _rebindExecutions = true;
            return;
        }

        NetworkString<_32> generation = participant.RaidGenerationId;
        if (participant.State != RaidParticipantState.Raiding ||
            (_boundGeneration.Length > 0 && !_boundGeneration.Equals(generation)) ||
            (_boundGeneration.Length > 0 && participant.CurrentAvatarId != Object.Id))
        {
            EndParticipation();
            return;
        }

        if (generation.Length == 0 || participant.CurrentAvatarId != Object.Id)
        {
            _slots = null;
            return;
        }

        if (_slots != null && _boundParticipant == participant)
        {
            return;
        }

        if (!InitializationConfirmed && (!HasStateAuthority || _restoreSpawn))
        {
            return;
        }

        if (!TryResolvePreparedLoadout(participant, out var prepared))
        {
            return;
        }

        if (!AbilityRuntimeSlots.TryCreate(prepared, _catalog, out var resolved, out string error))
        {
            RejectConfiguration(error);
            return;
        }

        _slots = resolved;
        _boundParticipant = participant;
        _boundConnectivity = participant.GetComponent<RaidParticipantConnectivity>();
        _boundGeneration = generation;
        _slot1Behaviour = ResolveBehaviour(UniversalAbilitySlot.Slot1);
        _slot2Behaviour = ResolveBehaviour(UniversalAbilitySlot.Slot2);
        _rebindExecutions = true;
        if (HasStateAuthority && !_restoreSpawn && !InitializationConfirmed)
        {
            InitializationConfirmed = true;
            Slot1Execution = default;
            Slot2Execution = default;
        }
    }

    private bool TryResolvePreparedLoadout(NetworkRaidParticipant participant, out PreparedAbilityLoadout prepared)
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (_hasSandboxSlotOverride)
        {
            prepared = _sandboxLoadout;
            return true;
        }
#endif
        return participant.TryGetPreparedAbilityLoadout(out prepared);
    }

    private bool TryResolveCurrentParticipant(out NetworkRaidParticipant participant)
    {
        participant = null;
        return _participantLink != null && _participantLink.TryResolveParticipant(out participant) &&
            participant == _boundParticipant && participant.State == RaidParticipantState.Raiding &&
            participant.CurrentAvatarId == Object.Id &&
            participant.RaidGenerationId.Equals(_boundGeneration);
    }

    private void EndParticipation()
    {
        if (HasStateAuthority)
        {
            StopExecution(UniversalAbilitySlot.Slot1, AbilityExecutionStopReason.ParticipationEnded);
            StopExecution(UniversalAbilitySlot.Slot2, AbilityExecutionStopReason.ParticipationEnded);
            Slot1Execution = default;
            Slot2Execution = default;
            InitializationConfirmed = false;
            PreviousAbilityButtons = default;
        }
        _ended = true;
        ClearLocalBinding();
    }

    private void RejectConfiguration(string error)
    {
        _invalid = true;
        ClearLocalBinding();
        Debug.LogError(error, this);
    }

    private void ClearLocalBinding()
    {
        _slots = null;
        _boundParticipant = null;
        _boundConnectivity = null;
        _boundGeneration = default;
    }
}

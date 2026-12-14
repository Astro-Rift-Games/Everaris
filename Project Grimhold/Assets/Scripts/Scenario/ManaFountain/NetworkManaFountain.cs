using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Authoritative, replicated Dungeon Mana Fountain (Doc 21 §5.3-5.6, Doc 17 §7.3, US-97 / TASK-372).
/// Supports shared configurable recharge, instant bounded restoration at channel completion,
/// mutual combat exclusivity, interruption on damage/movement/incapacitation, and Host Migration
/// preservation of remaining recharge time.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class NetworkManaFountain : NetworkBehaviour, IInteractable, IAfterTick
{
    private const int InteractableLayer = 8;

    [Header("Balance (Configurable, Doc 21 §13)")]
    [SerializeField, Min(0.01f)]
    private float _restoreAmount = ManaFountainRules.DefaultRestoreAmount;

    [SerializeField, Min(0.05f)]
    private float _interactionDurationSeconds = ManaFountainRules.DefaultInteractionDurationSeconds;

    [SerializeField, Min(0.05f)]
    private float _rechargeDurationSeconds = ManaFountainRules.DefaultRechargeDurationSeconds;

    [Header("Interaction Setup")]
    [SerializeField]
    private Collider2D _interactionCollider;

    [SerializeField]
    private PlayerInteractionConfig _interactionConfig;

    [Networked] private TickTimer ChannelTimer { get; set; }
    [Networked] private TickTimer RechargeTimer { get; set; }
    [Networked] public NetworkId OccupantAvatarId { get; private set; }
    [Networked] private Vector2 OccupantStartPosition { get; set; }
    [Networked] private int OccupantDamageBaselinePlusOne { get; set; }
    [Networked] public int UseSequence { get; private set; }

    private struct Occupant
    {
        public NetworkObject Object;
        public PlayerCharacter Character;
        public PlayerManaNetworkController Mana;
        public PlayerInteractionNetworkController Interaction;
        public PlayerAbilityRuntimeNetworkController AbilityRuntime;
        public PlayerCombatNetworkController Combat;
        public PlayerExtractionController Extraction;
        public PlayerLootReceiver LootReceiver;
        public IInteractionTargetQuery Query;
    }

    private EntityRegistry _registry;
    private NetworkMatchController _matchController;
    private EntityId _registeredId;
    private bool _isRegistered;
    private bool _channelStartedHere;
    private Occupant _occupant;

    public new EntityId Id => Object != null && Object.IsValid
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    public bool IsReady => _isRegistered && Object != null && Object.IsValid;

    public bool IsInUse => Object != null && Object.IsValid && Runner != null &&
        OccupantAvatarId.IsValid && ChannelTimer.IsRunning;

    public bool IsRecharging => Object != null && Object.IsValid && Runner != null &&
        RechargeTimer.IsRunning && !RechargeTimer.Expired(Runner);

    public bool IsAvailable => IsReady && !IsInUse && !IsRecharging;

    public ManaFountainState CurrentState => ManaFountainPromptText.ResolveState(IsInUse, IsRecharging);

    public float RestoreAmount => _restoreAmount;
    public float InteractionDurationSeconds => _interactionDurationSeconds;
    public float RechargeDurationSeconds => _rechargeDurationSeconds;

    public float ChannelRemainingSeconds =>
        IsInUse && ChannelTimer.IsRunning ? Mathf.Max(0f, ChannelTimer.RemainingTime(Runner) ?? 0f) : 0f;

    public float ChannelProgress =>
        IsInUse && _interactionDurationSeconds > 0f
            ? Mathf.Clamp01(1f - ChannelRemainingSeconds / _interactionDurationSeconds)
            : 0f;

    public float RechargeRemainingSeconds =>
        IsRecharging ? Mathf.Max(0f, RechargeTimer.RemainingTime(Runner) ?? 0f) : 0f;

    public float RechargeProgress =>
        IsRecharging && _rechargeDurationSeconds > 0f
            ? Mathf.Clamp01(1f - RechargeRemainingSeconds / _rechargeDurationSeconds)
            : 0f;

    public string PromptText => ManaFountainPromptText.Prompt(CurrentState, RechargeRemainingSeconds);

    public bool IsOccupiedBy(NetworkObject avatar) =>
        avatar != null && avatar.IsValid && IsInUse && OccupantAvatarId.Raw == avatar.Id.Raw;

    internal void ConfigureForTest(float restoreAmount, float interactionDurationSeconds, float rechargeDurationSeconds)
    {
        _restoreAmount = Mathf.Max(0.01f, restoreAmount);
        _interactionDurationSeconds = Mathf.Max(0.05f, interactionDurationSeconds);
        _rechargeDurationSeconds = Mathf.Max(0.05f, rechargeDurationSeconds);
    }

    public override void Spawned()
    {
        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _matchController = Runner != null ? Runner.GetComponent<NetworkMatchController>() : null;
        _isRegistered = false;
        _channelStartedHere = false;
        _occupant = default;

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            ChannelTimer = TickTimer.None;
            RechargeTimer = TickTimer.None;
            OccupantAvatarId = default;
            OccupantStartPosition = default;
            OccupantDamageBaselinePlusOne = 0;
            UseSequence = 0;
        }

        if (!ValidateDependencies())
        {
            LogConfigurationError();
            return;
        }

        _registeredId = Id;
        _isRegistered = _registry.TryRegisterEntity(_registeredId, this, new[] { _interactionCollider });
        if (!_isRegistered)
        {
            LogConfigurationError();
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        Unregister();
        if (HasStateAuthority && _occupant.Interaction != null)
        {
            _occupant.Interaction.NotifyManaFountainChannelEnded(this, completed: false);
        }

        _channelStartedHere = false;
        _occupant = default;
    }

    private void OnDestroy() => Unregister();

    public bool CanInteract(in InteractionRequest request) =>
        IsReady && request.TargetId == Id && request.InteractorId.Value != 0;

    public InteractionResult Interact(in InteractionRequest request)
    {
        if (!HasStateAuthority || Runner == null)
        {
            return InteractionResult.Rejected(InteractionFailureReason.MissingStateAuthority);
        }

        if (!CanInteract(request))
        {
            return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        if (_matchController != null && _matchController.Phase != NetworkMatchController.MatchPhase.InProgress)
        {
            return InteractionResult.Rejected(InteractionFailureReason.InteractionDisabled);
        }

        float currentMana = 0f;
        float maximumMana = 0f;
        bool actorEligible = TryResolveActor(request.InteractorId, out Occupant actor) &&
            IsActorEligibleToStart(in actor, out currentMana, out maximumMana);

        ManaFountainStartVerdict verdict = ManaFountainRules.EvaluateStart(
            ManaFountainRules.IsValidConfiguration(_restoreAmount, _interactionDurationSeconds, _rechargeDurationSeconds),
            IsRecharging,
            IsInUse,
            actorEligible,
            currentMana,
            maximumMana);

        switch (verdict)
        {
            case ManaFountainStartVerdict.Recharging:
                return InteractionResult.Rejected(InteractionFailureReason.ManaFountainRecharging);
            case ManaFountainStartVerdict.InUse:
                return InteractionResult.Rejected(InteractionFailureReason.ManaFountainInUse);
            case ManaFountainStartVerdict.ManaAlreadyFull:
                return InteractionResult.Rejected(InteractionFailureReason.ManaAlreadyFull);
            case ManaFountainStartVerdict.InvalidConfiguration:
                return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
            case ManaFountainStartVerdict.InteractorUnavailable:
                return InteractionResult.Rejected(InteractionFailureReason.InteractorUnavailable);
        }

        _occupant = actor;
        _channelStartedHere = true;
        OccupantAvatarId = actor.Object.Id;
        OccupantStartPosition = actor.Object.transform.position;
        OccupantDamageBaselinePlusOne = actor.Character.LastDamageTickPlusOne;
        ChannelTimer = TickTimer.CreateFromSeconds(Runner, _interactionDurationSeconds);
        actor.Interaction.NotifyManaFountainChannelStarted(this, _interactionDurationSeconds);
        return InteractionResult.InProgress(InteractionFailureReason.ManaFountainStarted);
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !_isRegistered || Runner == null || !Runner.IsForward)
        {
            return;
        }

        if (!IsInUse && RechargeTimer.IsRunning && RechargeTimer.Expired(Runner))
        {
            RechargeTimer = TickTimer.None;
        }
    }

    public void AfterTick()
    {
        if (!HasStateAuthority || !_isRegistered || Runner == null || !Runner.IsForward || !IsInUse)
        {
            return;
        }

        if (ManaFountainRules.ShouldDiscardInheritedChannel(true, _channelStartedHere))
        {
            ReleaseChannel(completed: false);
            return;
        }

        if (_matchController != null && _matchController.Phase != NetworkMatchController.MatchPhase.InProgress)
        {
            ReleaseChannel(completed: false);
            return;
        }

        ManaFountainActorSnapshot snapshot = BuildOccupantSnapshot();
        ManaFountainTickVerdict verdict = ManaFountainRules.EvaluateTick(ChannelTimer.Expired(Runner), in snapshot);
        switch (verdict.Action)
        {
            case ManaFountainTickAction.Interrupt:
                ReleaseChannel(completed: false);
                break;
            case ManaFountainTickAction.Complete:
                CompleteChannel();
                break;
        }
    }

    internal void CancelActiveChannelFor(NetworkId avatarId)
    {
        if (!HasStateAuthority || Runner == null || !IsInUse || OccupantAvatarId.Raw != avatarId.Raw)
        {
            return;
        }

        ReleaseChannel(completed: false);
    }

    private void CompleteChannel()
    {
        if (_occupant.Character == null ||
            !_occupant.Character.TryRestoreMana(_restoreAmount, out _))
        {
            ReleaseChannel(completed: false);
            return;
        }

        RechargeTimer = TickTimer.CreateFromSeconds(Runner, _rechargeDurationSeconds);
        UseSequence++;
        ReleaseChannel(completed: true);
    }

    private void ReleaseChannel(bool completed)
    {
        Occupant previousOccupant = _occupant;
        _channelStartedHere = false;
        _occupant = default;
        ChannelTimer = TickTimer.None;
        OccupantAvatarId = default;
        OccupantStartPosition = default;
        OccupantDamageBaselinePlusOne = 0;

        if (previousOccupant.Interaction != null)
        {
            previousOccupant.Interaction.NotifyManaFountainChannelEnded(this, completed);
        }
    }

    private bool TryResolveActor(EntityId interactorId, out Occupant actor)
    {
        actor = default;
        if (_registry == null || !_registry.TryGetDamageable(interactorId, out IDamageable damageable) ||
            damageable is not PlayerCharacter character)
        {
            return false;
        }

        NetworkObject avatar = character.Object;
        if (avatar == null || !avatar.IsValid ||
            !avatar.TryGetComponent(out PlayerManaNetworkController mana) ||
            !avatar.TryGetComponent(out PlayerInteractionNetworkController interaction) ||
            !avatar.TryGetComponent(out IInteractionTargetQuery query))
        {
            return false;
        }

        actor = new Occupant
        {
            Object = avatar,
            Character = character,
            Mana = mana,
            Interaction = interaction,
            AbilityRuntime = avatar.GetComponent<PlayerAbilityRuntimeNetworkController>(),
            Combat = avatar.GetComponent<PlayerCombatNetworkController>(),
            Extraction = avatar.GetComponent<PlayerExtractionController>(),
            LootReceiver = avatar.GetComponent<PlayerLootReceiver>(),
            Query = query
        };
        return true;
    }

    private static bool IsActorEligibleToStart(in Occupant actor, out float currentMana, out float maximumMana)
    {
        currentMana = 0f;
        maximumMana = 0f;
        if (actor.Character == null || !actor.Character.IsAlive ||
            PlayerDownedGate.IsDowned(actor.Character) ||
            PlayerStunGate.IsStunned(actor.Character) ||
            PlayerShieldDefenseGate.IsDefending(actor.Character) ||
            PlayerElevationActionGate.IsActionBlocked(actor.Character) ||
            (actor.Extraction != null && actor.Extraction.State == ExtractionState.Extracted) ||
            HasIncompatibleRunningAction(in actor))
        {
            return false;
        }

        if (actor.Mana == null || !actor.Mana.IsInitialized || !actor.Mana.TryGetMaximumMana(out maximumMana))
        {
            return false;
        }

        currentMana = actor.Mana.CurrentMana;
        return true;
    }

    private static bool HasIncompatibleRunningAction(in Occupant actor) =>
        PlayerConsumptionGate.IsConsuming(actor.Character) ||
        (actor.AbilityRuntime != null && actor.AbilityRuntime.HasActiveExecution) ||
        (actor.Combat != null && (actor.Combat.IsExecutingWeaponAttack || actor.Combat.HasPendingAttackRelease)) ||
        (actor.Interaction != null && actor.Interaction.HasActiveChanneledInteraction) ||
        (actor.LootReceiver != null && actor.LootReceiver.HasActiveAltarRitual);

    private static bool HasIncompatibleActiveActionDuringChannel(in Occupant actor) =>
        PlayerConsumptionGate.IsConsuming(actor.Character) ||
        (actor.AbilityRuntime != null && actor.AbilityRuntime.HasActiveExecution) ||
        (actor.Combat != null && (actor.Combat.IsExecutingWeaponAttack || actor.Combat.HasPendingAttackRelease)) ||
        (actor.Interaction != null && actor.Interaction.IsLockpicking) ||
        (actor.LootReceiver != null && actor.LootReceiver.HasActiveAltarRitual);

    private ManaFountainActorSnapshot BuildOccupantSnapshot()
    {
        if (_occupant.Object == null || !_occupant.Object.IsValid || _occupant.Character == null ||
            !Runner.TryFindObject(OccupantAvatarId, out NetworkObject found) || found != _occupant.Object)
        {
            return default;
        }

        Vector2 movementIntent = _occupant.Interaction != null &&
            _occupant.Interaction.TryReadCurrentMovementIntent(out Vector2 move)
            ? move
            : Vector2.zero;

        bool hasMoved = LockpickChannelRules.HasMoved(
            OccupantStartPosition,
            _occupant.Object.transform.position,
            movementIntent);

        bool tookDamage = SocketAltarRitualRules.WasDamagedSince(
            OccupantDamageBaselinePlusOne,
            _occupant.Character.LastDamageTickPlusOne);

        bool hasManaRoom = _occupant.Mana != null && _occupant.Mana.IsInitialized &&
            _occupant.Mana.TryGetMaximumMana(out float maxMana) &&
            ManaFountainRules.HasManaRoom(_occupant.Mana.CurrentMana, maxMana);

        return new ManaFountainActorSnapshot(
            isPresent: true,
            isAlive: _occupant.Character.IsAlive,
            isDowned: PlayerDownedGate.IsDowned(_occupant.Character),
            isStunned: PlayerStunGate.IsStunned(_occupant.Character),
            isDefending: PlayerShieldDefenseGate.IsDefending(_occupant.Character),
            isExtracted: _occupant.Extraction != null && _occupant.Extraction.State == ExtractionState.Extracted,
            hasIncompatibleAction: HasIncompatibleActiveActionDuringChannel(in _occupant),
            tookDamage: tookDamage,
            hasMoved: hasMoved,
            isInRange: IsInRange(in _occupant),
            hasManaRoom: hasManaRoom);
    }

    private bool IsInRange(in Occupant occupant)
    {
        if (occupant.Query == null || _interactionConfig == null)
        {
            return false;
        }

        var query = new InteractionTargetQuery(
            occupant.Character.Id,
            occupant.Object.transform.position,
            _interactionConfig.MaximumDistance,
            _interactionConfig.TargetLayerMask);
        IReadOnlyList<InteractionTarget> targets = occupant.Query.FindTargets(in query);
        EntityId fountainId = Id;
        for (int index = 0; index < targets.Count; index++)
        {
            if (targets[index].TargetId == fountainId &&
                targets[index].Distance <= _interactionConfig.MaximumDistance)
            {
                return true;
            }
        }

        return false;
    }

    private bool ValidateDependencies() =>
        _registry != null &&
        _interactionCollider != null &&
        _interactionCollider.isTrigger &&
        _interactionCollider.enabled &&
        _interactionCollider.gameObject.activeInHierarchy &&
        _interactionCollider.gameObject.layer == InteractableLayer &&
        _interactionCollider.GetComponentInParent<NetworkObject>() == Object &&
        _interactionConfig != null &&
        _interactionConfig.MaximumDistance > 0f &&
        ManaFountainRules.IsValidConfiguration(_restoreAmount, _interactionDurationSeconds, _rechargeDurationSeconds);

    private void LogConfigurationError()
    {
        Debug.LogError(
            $"{nameof(NetworkManaFountain)} requires a runner EntityRegistry, an enabled Interactable-layer trigger " +
            "collider under its NetworkObject, a PlayerInteractionConfig and valid positive restore/duration values.",
            this);
    }

    private void Unregister()
    {
        if (_isRegistered && _registry != null)
        {
            _registry.TryUnregisterEntity(_registeredId, this);
        }

        _isRegistered = false;
        _registry = null;
    }
}

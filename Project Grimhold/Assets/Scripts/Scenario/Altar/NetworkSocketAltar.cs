using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// The Dungeon socket Altar (Doc 25 section 7, TASK-349 T2): one world object per Raid where a player pays to unlock one more gem
/// socket on a piece. State Authority resolves everything and ALL of the Altar's state is replicated: the spent flag (S2), the
/// occupant that holds the exclusive reservation (S3), the ritual timer, the accepted request and the last outcome.
/// <para>
/// Flow: the interaction pipeline only decides whether the local panel opens (<see cref="Interact"/> changes no state). The player
/// then sends <see cref="TryRequestRitual"/>; State Authority validates the request against the AUTHORITATIVE backpack and equipped
/// record (never a record the client sent), takes the reservation and starts the 5 s timer. Each tick it interrupts the ritual when
/// the occupant took damage, left the interaction range, cancelled, died, is Downed or disconnected: the reservation is released and
/// nothing is consumed. When the timer expires the unlock rule runs again on the state of that tick and, if it still holds, the
/// backpack and the equipped record are written in the same tick, the Altar is spent and the outcome is published.
/// </para>
/// <para>
/// Host Migration (S6): the spent flag and the outcome are restored by state copy and <see cref="Spawned"/> initializes nothing on a
/// restore spawn. A ritual that was in flight when the Host was lost was started by another instance, so it is cancelled without cost
/// on the first forward tick of the new Host (the way a restored lockpick channel is) and the Altar stays available.
/// </para>
/// Presentation reads the replicated properties and listens to <see cref="OutcomeObserved"/>, raised in Render; it never advances the
/// simulation.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class NetworkSocketAltar : NetworkBehaviour, IInteractable, IAfterTick
{
    private const int InteractableLayer = 8;
    private const int MaximumQueuedCommands = 8;

    [SerializeField]
    private Collider2D _interactionCollider;

    [Tooltip("The player's interaction configuration: the reach and the layers the ritual is held to, so leaving the range interrupts " +
        "exactly when the interaction pipeline would stop offering the Altar.")]
    [SerializeField]
    private PlayerInteractionConfig _interactionConfig;

    [SerializeField, Min(0.1f)]
    private float _ritualDurationSeconds = SocketAltarRules.RitualDurationSeconds;

    [Networked] private NetworkBool Spent { get; set; }
    [Networked] private TickTimer RitualTimer { get; set; }
    [Networked] private int RitualDamageBaselinePlusOne { get; set; }
    [Networked] private SocketAltarNetworkRequest PendingRequest { get; set; }

    /// <summary>The avatar that holds the reservation; invalid when the Altar is free.</summary>
    [Networked] public NetworkId OccupantAvatarId { get; private set; }

    /// <summary>The player of the occupant avatar, so a disconnect is detected; <see cref="PlayerRef.None"/> when free.</summary>
    [Networked] public PlayerRef OccupantPlayer { get; private set; }

    /// <summary>Counts completed and interrupted rituals; presentation observes a change of it (see <see cref="OutcomeObserved"/>).</summary>
    [Networked] public int OutcomeSequence { get; private set; }
    [Networked] public SocketAltarOutcomeKind OutcomeKind { get; private set; }
    [Networked] public SocketAltarOutcomeReason OutcomeReason { get; private set; }
    [Networked] public SocketAltarFailure OutcomeRuleFailure { get; private set; }
    /// <summary>The occupant the last outcome concerns.</summary>
    [Networked] public PlayerRef OutcomePlayer { get; private set; }
    [Networked] public int OutcomeTick { get; private set; }

    private struct Occupant
    {
        public NetworkObject Object;
        public PlayerCharacter Character;
        public PlayerLootReceiver Receiver;
        public PlayerWeaponEquipmentNetworkController Equipment;
        public IInteractionTargetQuery Query;
        public PlayerAbilityRuntimeNetworkController AbilityRuntime;
        public PlayerInteractionNetworkController Interaction;
    }

    private struct QueuedCommand
    {
        public bool IsCancel;
        public NetworkObject Avatar;
        public PlayerRef Player;
        public SocketAltarRitualRequest Request;
    }

    private struct ResolvedRitual
    {
        public SocketAltarRequest Rule;
        public int TargetCatalogIndex;
        public EquipmentUnitNetworkData TargetRecord;
        public int SacrificeCatalogIndexPlusOne;
        public EquipmentUnitNetworkData SacrificeRecord;
        public EquipmentUnitNetworkData GrownRecord;
    }

    private readonly QueuedCommand[] _commands = new QueuedCommand[MaximumQueuedCommands];
    private readonly Queue<SocketAltarOutcomeEvent> _pendingEvents = new();
    private int _commandCount;
    private Occupant _occupant;
    private bool _ritualStartedHere;
    private int _observedOutcomeSequence;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;

    public new EntityId Id => Object != null && Object.IsValid ? new EntityId(unchecked((int)Object.Id.Raw)) : default;

    public bool IsReady => _isRegistered && Object != null && Object.IsValid;

    /// <summary>S2: once a ritual completed the Altar rejects every player for the rest of the Raid.</summary>
    public bool IsSpent => Object != null && Object.IsValid && Spent;

    /// <summary>True while a player holds the Altar, from the accepted request until the ritual ends.</summary>
    public bool IsReserved => Object != null && Object.IsValid && OccupantAvatarId.IsValid;

    /// <summary>True while <paramref name="avatar"/> holds the reservation. Read-only presentation helper: the panel of the local player asks it.</summary>
    public bool IsOccupiedBy(NetworkObject avatar) =>
        avatar != null && avatar.IsValid && IsReserved && OccupantAvatarId.Raw == avatar.Id.Raw;

    /// <summary>The state the interaction prompt tells apart, from the replicated spent and reservation flags (presentation only).</summary>
    public SocketAltarPromptState PromptState => SocketAltarText.PromptState(IsSpent, IsReserved);

    /// <summary>The prompt text of the current state (<c>Altar de ranuras</c>, <c>Altar en uso</c>, <c>Altar agotado</c>).</summary>
    public string PromptText => SocketAltarText.Prompt(PromptState);

    public float RitualDurationSeconds => _ritualDurationSeconds;

    /// <summary>Seconds left of the running ritual; zero while the Altar is free.</summary>
    public float RitualRemainingSeconds => IsReserved && RitualTimer.IsRunning ? RitualTimer.RemainingTime(Runner) ?? 0f : 0f;

    /// <summary>Progress of the running ritual from 0 to 1; zero while the Altar is free.</summary>
    public float RitualProgress => IsReserved ? Mathf.Clamp01(1f - RitualRemainingSeconds / _ritualDurationSeconds) : 0f;

    /// <summary>
    /// Raised on every peer from Render, once per observable result: a completed or interrupted ritual (from the replicated
    /// <see cref="OutcomeSequence"/>) and a rejection (delivered only to the requesting player, locally on State Authority's own
    /// player and through a targeted RPC to a client). Presentation shows an outcome to the player in
    /// <see cref="SocketAltarOutcomeEvent.Player"/>. It never advances the simulation.
    /// </summary>
    public event Action<SocketAltarOutcomeEvent> OutcomeObserved;

    public override void Spawned()
    {
        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _isRegistered = false;
        _ritualStartedHere = false;
        _commandCount = 0;
        _pendingEvents.Clear();
        // Never replay an outcome that already existed when this peer or this restored Host appeared.
        _observedOutcomeSequence = OutcomeSequence;

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            Spent = false;
            ReleaseReservation();
            OutcomeSequence = 0;
            OutcomeKind = SocketAltarOutcomeKind.None;
            OutcomeReason = SocketAltarOutcomeReason.None;
            OutcomeRuleFailure = SocketAltarFailure.None;
            OutcomePlayer = PlayerRef.None;
            OutcomeTick = 0;
            _observedOutcomeSequence = 0;
        }

        if (!ValidateDependencies())
        {
            LogConfigurationError();
            return;
        }

        _registeredId = Id;
        _isRegistered = _registry.TryRegisterEntity(_registeredId, this, new[] { _interactionCollider });
        if (!_isRegistered) LogConfigurationError();
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        Unregister();
        _commandCount = 0;
        _occupant.Receiver?.NotifyAltarRitualEnded();
        _occupant = default;
        _pendingEvents.Clear();
    }

    private void OnDestroy() => Unregister();

    /// <summary>
    /// The pipeline reaches <see cref="Interact"/> for any registered Altar so the rejection of a spent or reserved one can be
    /// reported, instead of the target silently disappearing from the candidates.
    /// </summary>
    public bool CanInteract(in InteractionRequest request) =>
        IsReady && request.TargetId == Id && request.InteractorId.Value != 0;

    /// <summary>
    /// Changes no state. Succeeds when the Altar is usable by this interactor (the local panel may open, T4) and rejects with
    /// <see cref="InteractionFailureReason.TargetUnavailable"/> when it is spent or reserved by another player. The reservation
    /// starts only when the player confirms the ritual (<see cref="TryRequestRitual"/>).
    /// </summary>
    public InteractionResult Interact(in InteractionRequest request)
    {
        if (!HasStateAuthority) return InteractionResult.Rejected(InteractionFailureReason.MissingStateAuthority);
        if (!CanInteract(request)) return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);

        bool interactorIsOccupant = IsReserved && new EntityId(unchecked((int)OccupantAvatarId.Raw)) == request.InteractorId;
        return SocketAltarRitualRules.IsUsable(IsSpent, IsReserved, interactorIsOccupant)
            ? InteractionResult.Succeeded()
            : InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
    }

    // ---- requests from any peer ------------------------------------------------------------------------------------------

    /// <summary>
    /// Asks State Authority to start a ritual for <paramref name="avatar"/>, which must be the avatar of the local player: the
    /// request is honored only when the avatar's Input Authority is the RPC sender. Nothing changes here; the answer is the
    /// reservation (<see cref="IsReserved"/>) or a rejection delivered through <see cref="OutcomeObserved"/>. False when the request
    /// never left this peer.
    /// </summary>
    public bool TryRequestRitual(NetworkObject avatar, in SocketAltarRitualRequest request)
    {
        if (!IsReady || avatar == null || !avatar.IsValid) return false;
        int expectedRevision = request.ExpectedInventoryRevision >= 0
            ? request.ExpectedInventoryRevision
            : (avatar.TryGetComponent(out PlayerLootReceiver receiver) ? receiver.Revision : -1);
        RpcInvokeInfo result = RPC_RequestRitual(avatar.Id, request.TargetIsEquipped,
            request.TargetIsEquipped ? (int)request.EquippedSlot : request.TargetSlot, (int)request.Payment, request.SacrificeSlot,
            expectedRevision);
        return result.SendMessageResult == RpcSendMessageResult.Sent ||
            HasStateAuthority && result.LocalInvokeResult == RpcLocalInvokeResult.Invoked;
    }

    /// <summary>
    /// Asks State Authority to cancel the ritual of <paramref name="avatar"/>. Only the occupant can: a cancel from anybody else is
    /// ignored. Closing the Altar panel cancels (there is no input action for it).
    /// </summary>
    public bool TryCancelRitual(NetworkObject avatar)
    {
        if (!IsReady || avatar == null || !avatar.IsValid) return false;
        RpcInvokeInfo result = RPC_CancelRitual(avatar.Id);
        return result.SendMessageResult == RpcSendMessageResult.Sent ||
            HasStateAuthority && result.LocalInvokeResult == RpcLocalInvokeResult.Invoked;
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority, InvokeLocal = true, HostMode = RpcHostMode.SourceIsHostPlayer, Channel = RpcChannel.Reliable)]
    private RpcInvokeInfo RPC_RequestRitual(NetworkId avatarId, bool targetIsEquipped, int targetSlot, int payment, int sacrificeSlot,
        int expectedInventoryRevision, RpcInfo info = default)
    {
        if (!HasStateAuthority || Runner == null) return default;
        // A Host that raises the RPC itself may arrive without a source: that is its own local player.
        PlayerRef source = info.Source.IsNone ? Runner.LocalPlayer : info.Source;
        if (!Runner.TryFindObject(avatarId, out NetworkObject avatar) || avatar == null ||
            !SocketAltarRitualRules.IsAvatarOfSender(avatar.InputAuthority, source) ||
            !SocketAltarRitualRequest.TryCreate(targetIsEquipped, targetSlot, payment, sacrificeSlot,
                out SocketAltarRitualRequest request, expectedInventoryRevision))
        {
            Reject(source, SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return default;
        }

        SubmitAuthorityRequest(avatar, source, request);
        return default;
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority, InvokeLocal = true, HostMode = RpcHostMode.SourceIsHostPlayer, Channel = RpcChannel.Reliable)]
    private RpcInvokeInfo RPC_CancelRitual(NetworkId avatarId, RpcInfo info = default)
    {
        if (!HasStateAuthority || Runner == null) return default;
        PlayerRef source = info.Source.IsNone ? Runner.LocalPlayer : info.Source;
        if (Runner.TryFindObject(avatarId, out NetworkObject avatar) && avatar != null &&
            SocketAltarRitualRules.IsAvatarOfSender(avatar.InputAuthority, source))
        {
            SubmitAuthorityCancel(avatar);
        }

        return default;
    }

    /// <summary>
    /// State Authority: queues a request whose sender was already resolved to <paramref name="avatar"/> and <paramref name="player"/>
    /// (the RPC does it; a test acting for an avatar that has no player passes <see cref="PlayerRef.None"/>). Requests are resolved
    /// in arrival order on the next simulation tick, so two requests of one tick get "reserved" for the second, never a lost one.
    /// </summary>
    internal void SubmitAuthorityRequest(NetworkObject avatar, PlayerRef player, in SocketAltarRitualRequest request) =>
        Enqueue(new QueuedCommand { IsCancel = false, Avatar = avatar, Player = player, Request = request });

    /// <summary>State Authority: queues a cancel of <paramref name="avatar"/>; it is honored only from the occupant.</summary>
    internal void SubmitAuthorityCancel(NetworkObject avatar) =>
        Enqueue(new QueuedCommand { IsCancel = true, Avatar = avatar });

    private void Enqueue(in QueuedCommand command)
    {
        if (!HasStateAuthority || !_isRegistered) return;
        if (_commandCount >= MaximumQueuedCommands)
        {
            if (!command.IsCancel) Reject(command.Player, SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return;
        }

        _commands[_commandCount++] = command;
    }

    // ---- simulation -------------------------------------------------------------------------------------------------------

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !_isRegistered || Runner == null || !Runner.IsForward) return;
        // The queue is consumed in order; a command may run another and a handler never enqueues, so a plain index loop suffices.
        int count = _commandCount;
        _commandCount = 0;
        for (int index = 0; index < count; index++)
        {
            QueuedCommand command = _commands[index];
            _commands[index] = default;
            if (command.IsCancel) ProcessCancel(command.Avatar);
            else ProcessRequest(command.Avatar, command.Player, command.Request);
        }
    }

    /// <summary>
    /// Runs after every simulation callback, as the lockpick channel does: damage or movement committed on the deadline tick
    /// interrupts before the ritual can complete.
    /// </summary>
    public void AfterTick()
    {
        if (!HasStateAuthority || !_isRegistered || Runner == null || !Runner.IsForward || !IsReserved) return;

        if (SocketAltarRitualRules.ShouldDiscardInheritedRitual(true, _ritualStartedHere))
        {
            // Copied from the previous Host: its occupant ids mean nothing here. Cancel without cost; the Altar stays available.
            ReleaseReservation();
            return;
        }

        if (HostMigrationLootGate.IsSuspended(Runner))
        {
            Interrupt(SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return;
        }

        bool occupantResolved = TryRefreshOccupant();
        SocketAltarActorSnapshot actor = occupantResolved
            ? Snapshot(_occupant, OccupantPlayer, RitualDamageBaselinePlusOne, ritualRunning: true)
            : new SocketAltarActorSnapshot(false, false, false, false, false);
        SocketAltarTickVerdict verdict = SocketAltarRitualRules.EvaluateTick(RitualTimer.Expired(Runner), actor);
        switch (verdict.Action)
        {
            case SocketAltarTickAction.Interrupt:
                Interrupt(verdict.Reason, SocketAltarFailure.None);
                break;
            case SocketAltarTickAction.Complete:
                Complete();
                break;
        }
    }

    private void ProcessRequest(NetworkObject avatar, PlayerRef player, in SocketAltarRitualRequest request)
    {
        if (HostMigrationLootGate.IsSuspended(Runner) || !TryResolveOccupant(avatar, out Occupant requester))
        {
            Reject(player, SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return;
        }

        if (!CombatActionCompatibilityRules.CanStartAltarRitual(
                requester.AbilityRuntime != null && requester.AbilityRuntime.HasActiveExecution,
                PlayerConsumptionGate.IsConsuming(requester.Character),
                requester.Interaction != null && requester.Interaction.HasActiveChanneledInteraction))
        {
            Reject(player, SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return;
        }

        SocketAltarOutcomeReason reason = SocketAltarRitualRules.EvaluateRequest(IsSpent, IsReserved,
            Snapshot(requester, player, 0, ritualRunning: false));
        if (reason != SocketAltarOutcomeReason.None)
        {
            Reject(player, reason, SocketAltarFailure.None);
            return;
        }

        if (request.ExpectedInventoryRevision < 0 || request.ExpectedInventoryRevision != requester.Receiver.Revision)
        {
            Reject(player, SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return;
        }

        SocketAltarFailure failure = Resolve(requester, request, out ResolvedRitual resolved);
        if (failure != SocketAltarFailure.None)
        {
            Reject(player, SocketAltarOutcomeReason.RuleRejected, failure);
            return;
        }

        // Accepted: from here the Altar is held, whatever the panel does. Nothing is consumed until the timer expires.
        _occupant = requester;
        requester.Receiver.NotifyAltarRitualStarted();
        _ritualStartedHere = true;
        OccupantAvatarId = avatar.Id;
        OccupantPlayer = player;
        RitualDamageBaselinePlusOne = requester.Character.LastDamageTickPlusOne;
        PendingRequest = SocketAltarNetworkRequest.Create(request, resolved.TargetCatalogIndex + 1, resolved.TargetRecord,
            resolved.SacrificeCatalogIndexPlusOne, resolved.SacrificeRecord);
        RitualTimer = TickTimer.CreateFromSeconds(Runner, _ritualDurationSeconds);
    }

    private void ProcessCancel(NetworkObject avatar)
    {
        if (avatar == null || !avatar.IsValid) return;
        if (SocketAltarRitualRules.AcceptsCancel(IsReserved, OccupantAvatarId.Raw, avatar.Id.Raw))
            Interrupt(SocketAltarOutcomeReason.Cancelled, SocketAltarFailure.None);
    }

    /// <summary>
    /// The timer expired and nothing interrupted. The unlock rule runs again on the state of this tick and every fallible step is
    /// resolved before the first write: the backpack and the equipped record are both validated, then both committed in this same
    /// synchronous call, so either both change or neither does. A failure here (the materials were dropped during the ritual, the
    /// piece changed) releases the reservation without consuming anything and without spending the Altar.
    /// </summary>
    private void Complete()
    {
        if (!PendingRequest.TryRead(out SocketAltarRitualRequest request))
        {
            Interrupt(SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return;
        }

        SocketAltarFailure failure = Resolve(_occupant, request, out ResolvedRitual resolved);
        if (failure == SocketAltarFailure.None &&
            !PendingRequest.PinsMatch(resolved.TargetCatalogIndex + 1, resolved.TargetRecord, resolved.SacrificeCatalogIndexPlusOne,
                resolved.SacrificeRecord))
        {
            // The piece or the sacrifice is no longer the one the player accepted: never consume something else.
            failure = SocketAltarFailure.InvalidTarget;
        }

        if (failure != SocketAltarFailure.None)
        {
            Interrupt(SocketAltarOutcomeReason.RuleRejected, failure);
            return;
        }

        if (_occupant.Receiver.TryApplySocketAltar(resolved.Rule, true, out EquipmentUnitNetworkData grown) != SocketAltarFailure.None)
        {
            // Validated one call ago in the same tick with nothing in between: unreachable, and nothing was written.
            Interrupt(SocketAltarOutcomeReason.RuleRejected, SocketAltarFailure.InvalidRequest);
            return;
        }

        if (request.TargetIsEquipped &&
            !_occupant.Equipment.TryRewriteSlotRecord(request.EquippedSlot, resolved.TargetCatalogIndex, resolved.TargetRecord, grown))
        {
            Debug.LogError($"{nameof(NetworkSocketAltar)}: the equipped record rewrite failed after the backpack was committed.", this);
            throw new InvalidOperationException("The socket Altar equipped rewrite preconditions changed after successful validation.");
        }

        PlayerRef occupantPlayer = OccupantPlayer;
        Spent = true;
        ReleaseReservation();
        PublishOutcome(SocketAltarOutcomeKind.Completed, SocketAltarOutcomeReason.None, SocketAltarFailure.None, occupantPlayer);
    }

    private void Interrupt(SocketAltarOutcomeReason reason, SocketAltarFailure ruleFailure)
    {
        PlayerRef occupantPlayer = OccupantPlayer;
        ReleaseReservation();
        PublishOutcome(SocketAltarOutcomeKind.Interrupted, reason, ruleFailure, occupantPlayer);
    }

    private void ReleaseReservation()
    {
        _occupant.Receiver?.NotifyAltarRitualEnded();
        OccupantAvatarId = default;
        OccupantPlayer = PlayerRef.None;
        RitualTimer = TickTimer.None;
        RitualDamageBaselinePlusOne = 0;
        PendingRequest = default;
        _occupant = default;
        _ritualStartedHere = false;
    }

    private void PublishOutcome(SocketAltarOutcomeKind kind, SocketAltarOutcomeReason reason, SocketAltarFailure ruleFailure, PlayerRef player)
    {
        OutcomeSequence++;
        OutcomeKind = kind;
        OutcomeReason = reason;
        OutcomeRuleFailure = ruleFailure;
        OutcomePlayer = player;
        OutcomeTick = Runner.Tick.Raw;
    }

    // ---- resolving the request against the authoritative state --------------------------------------------------------

    /// <summary>
    /// Reads the target, the sacrifice and their records from the occupant's AUTHORITATIVE backpack and equipment (the request only
    /// names slots), then validates the unlock without writing anything: the backpack rule on copies and, for an equipped target,
    /// the compare-and-set of the equipment record. Everything a later commit needs comes back in <paramref name="resolved"/>.
    /// </summary>
    private static SocketAltarFailure Resolve(in Occupant occupant, in SocketAltarRitualRequest request, out ResolvedRitual resolved)
    {
        resolved = default;
        if (occupant.Receiver == null || occupant.Receiver.LootCatalog == null) return SocketAltarFailure.InvalidRequest;
        PlayerLootReceiver receiver = occupant.Receiver;
        LootDefinitionCatalog catalog = receiver.LootCatalog;

        if (request.Payment == SocketAltarPaymentKind.Sacrifice)
        {
            if (!receiver.TryGetInventorySlot(request.SacrificeSlot, out LootInventorySlot offered) || !offered.IsValid ||
                !receiver.TryGetInventorySlotRecord(request.SacrificeSlot, out resolved.SacrificeRecord))
                return SocketAltarFailure.InvalidSacrifice;
            resolved.SacrificeCatalogIndexPlusOne = offered.CatalogIndex + 1;
        }

        if (request.TargetIsEquipped)
        {
            if (occupant.Equipment == null || !occupant.Equipment.TryGetSlotDefinition(request.EquippedSlot, out LootDefinition equipped) ||
                !catalog.TryGetIndex(equipped.LootId, out int equippedIndex) ||
                !occupant.Equipment.TryGetSlotRecord(request.EquippedSlot, out resolved.TargetRecord))
                return SocketAltarFailure.InvalidTarget;
            resolved.TargetCatalogIndex = equippedIndex;
            resolved.Rule = SocketAltarRequest.ForEquippedTarget(equippedIndex, resolved.TargetRecord, request.Payment, request.SacrificeSlot);
        }
        else
        {
            if (!receiver.TryGetInventorySlot(request.TargetSlot, out LootInventorySlot target) || !target.IsValid ||
                !receiver.TryGetInventorySlotRecord(request.TargetSlot, out resolved.TargetRecord))
                return SocketAltarFailure.InvalidTarget;
            resolved.TargetCatalogIndex = target.CatalogIndex;
            resolved.Rule = SocketAltarRequest.ForBackpackTarget(request.TargetSlot, request.Payment, request.SacrificeSlot);
        }

        SocketAltarFailure failure = receiver.TryApplySocketAltar(resolved.Rule, false, out resolved.GrownRecord);
        if (failure != SocketAltarFailure.None) return failure;
        return !request.TargetIsEquipped || occupant.Equipment.TryRewriteSlotRecord(request.EquippedSlot, resolved.TargetCatalogIndex,
            resolved.TargetRecord, resolved.GrownRecord, false)
            ? SocketAltarFailure.None
            : SocketAltarFailure.InvalidTarget;
    }

    private static bool TryResolveOccupant(NetworkObject avatar, out Occupant occupant)
    {
        occupant = default;
        if (avatar == null || !avatar.IsValid || !avatar.TryGetComponent(out PlayerCharacter character) ||
            !avatar.TryGetComponent(out PlayerLootReceiver receiver) || !avatar.TryGetComponent(out IInteractionTargetQuery query))
            return false;
        occupant = new Occupant
        {
            Object = avatar,
            Character = character,
            Receiver = receiver,
            Equipment = avatar.GetComponent<PlayerWeaponEquipmentNetworkController>(),
            Query = query,
            AbilityRuntime = avatar.GetComponent<PlayerAbilityRuntimeNetworkController>(),
            Interaction = avatar.GetComponent<PlayerInteractionNetworkController>()
        };
        return true;
    }

    /// <summary>True while the cached occupant is still the live avatar that holds the reservation.</summary>
    private bool TryRefreshOccupant() =>
        _occupant.Object != null && _occupant.Object.IsValid && _occupant.Character != null &&
        Runner.TryFindObject(OccupantAvatarId, out NetworkObject found) && found == _occupant.Object;

    private SocketAltarActorSnapshot Snapshot(in Occupant occupant, PlayerRef player, int damageBaselinePlusOne, bool ritualRunning)
    {
        bool connected = occupant.Object != null && occupant.Object.IsValid && occupant.Character != null &&
            (player.IsNone || player == Runner.LocalPlayer || Runner.IsPlayerValid(player));
        if (!connected) return new SocketAltarActorSnapshot(false, false, false, false, false);
        return new SocketAltarActorSnapshot(true, occupant.Character.IsAlive, PlayerDownedGate.IsDowned(occupant.Character),
            IsInRange(occupant),
            ritualRunning && SocketAltarRitualRules.WasDamagedSince(damageBaselinePlusOne, occupant.Character.LastDamageTickPlusOne));
    }

    /// <summary>
    /// The interaction pipeline's own criterion: the Altar is among the targets the avatar's query reaches with the configured
    /// distance and layers, which also matches floor and cota.
    /// </summary>
    private bool IsInRange(in Occupant occupant)
    {
        var query = new InteractionTargetQuery(occupant.Character.Id, occupant.Object.transform.position,
            _interactionConfig.MaximumDistance, _interactionConfig.TargetLayerMask);
        IReadOnlyList<InteractionTarget> targets = occupant.Query.FindTargets(in query);
        EntityId altarId = Id;
        for (int index = 0; index < targets.Count; index++)
        {
            if (targets[index].TargetId == altarId && targets[index].Distance <= _interactionConfig.MaximumDistance) return true;
        }

        return false;
    }

    // ---- presentation -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A request that never started a ritual concerns only the requesting player: it is queued locally when that player is the one
    /// running this peer and sent through a targeted RPC otherwise, mirroring how interaction results reach their owner.
    /// </summary>
    private void Reject(PlayerRef player, SocketAltarOutcomeReason reason, SocketAltarFailure ruleFailure)
    {
        if (Runner == null) return;
        int tick = Runner.Tick.Raw;
        if (SocketAltarRitualRules.DeliversRejectionLocally(player, Runner.LocalPlayer))
        {
            _pendingEvents.Enqueue(new SocketAltarOutcomeEvent(0, SocketAltarOutcomeKind.Rejected, reason, ruleFailure, player, tick));
            return;
        }

        if (Runner.IsPlayerValid(player)) RPC_DeliverRejection(player, (int)reason, (int)ruleFailure, tick);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All, Channel = RpcChannel.Reliable)]
    private void RPC_DeliverRejection([RpcTarget] PlayerRef target, int reason, int ruleFailure, int tick)
    {
        if (reason < (int)SocketAltarOutcomeReason.None || reason > (int)SocketAltarOutcomeReason.RuleRejected ||
            ruleFailure < (int)SocketAltarFailure.None || ruleFailure > (int)SocketAltarFailure.InsufficientSacrificeValue)
            return;
        _pendingEvents.Enqueue(new SocketAltarOutcomeEvent(0, SocketAltarOutcomeKind.Rejected, (SocketAltarOutcomeReason)reason,
            (SocketAltarFailure)ruleFailure, Runner != null ? Runner.LocalPlayer : target, tick));
    }

    public override void Render()
    {
        // Dispatch only what existed when this pass began, so a subscriber cannot extend its own dispatch.
        int pending = _pendingEvents.Count;
        for (int index = 0; index < pending; index++)
        {
            // Dequeue first: `?.` skips argument evaluation when nothing is subscribed.
            SocketAltarOutcomeEvent rejection = _pendingEvents.Dequeue();
            OutcomeObserved?.Invoke(rejection);
        }

        if (Object == null || !Object.IsValid || OutcomeSequence == _observedOutcomeSequence) return;
        _observedOutcomeSequence = OutcomeSequence;
        OutcomeObserved?.Invoke(new SocketAltarOutcomeEvent(OutcomeSequence, OutcomeKind, OutcomeReason, OutcomeRuleFailure,
            OutcomePlayer, OutcomeTick));
    }

    // ---- composition ------------------------------------------------------------------------------------------------------

    private bool ValidateDependencies() =>
        _registry != null && _interactionCollider != null && _interactionCollider.isTrigger && _interactionCollider.enabled &&
        _interactionCollider.gameObject.activeInHierarchy && _interactionCollider.gameObject.layer == InteractableLayer &&
        _interactionCollider.GetComponentInParent<NetworkObject>() == Object &&
        _interactionConfig != null && _interactionConfig.MaximumDistance > 0f &&
        _ritualDurationSeconds > 0f && !float.IsNaN(_ritualDurationSeconds) && !float.IsInfinity(_ritualDurationSeconds);

    private void LogConfigurationError()
    {
        Debug.LogError($"{nameof(NetworkSocketAltar)} requires a runner EntityRegistry, an enabled Interactable-layer trigger collider " +
            "under its NetworkObject, a player interaction configuration and a finite positive ritual duration.", this);
    }

    private void Unregister()
    {
        if (_isRegistered && _registry != null) _registry.TryUnregisterEntity(_registeredId, this);
        _isRegistered = false;
        _registry = null;
    }
}

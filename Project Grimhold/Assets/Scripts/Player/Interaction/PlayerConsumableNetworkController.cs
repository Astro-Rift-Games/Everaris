using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Owns timed and aimed authoritative consumable execution (Doc 14 TASK-233).
/// Presentation observes replicated state. Immediate consumption rule applies
/// to AimedQuickSlot throwables (Explosive Bomb, Throwing Dagger, Smoke Bomb).
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(PlayerLootReceiver))]
public sealed class PlayerConsumableNetworkController : NetworkBehaviour,
    IUtilityCooldownProvider,
    IUtilityCooldownReceiver
{
    public static readonly LootId ExplosiveBombId = new("CON_EXPLOSIVE_BOMB");
    public static readonly LootId ThrowingDaggerId = new("CON_THROWING_DAGGER");
    public static readonly LootId SmokeBombId = new("CON_SMOKE_BOMB");
    public static readonly LootId RuneCompassId = new("UTL_RUNE_COMPASS");
    public static readonly LootId ArcaneDetectorId = new("UTL_ARCANE_DETECTOR");
    public static readonly LootId PortableLadderId = new(ElevationUtilityItemIds.PortableLadder);
    public static readonly LootId RopeId = new(ElevationUtilityItemIds.Rope);
    private const float DeployableInstallMaxDistance = 3.2f;

    [SerializeField] private LootDefinitionCatalog _lootCatalog;
    [SerializeField] private MonoBehaviour _characterSource;

    [Header("Throwables (Doc 14 TASK-233)")]
    [SerializeField] private NetworkPrefabRef _throwingDaggerPrefab;
    [SerializeField] private NetworkPrefabRef _explosiveBombPrefab;
    [SerializeField] private NetworkPrefabRef _smokeZonePrefab;
    [SerializeField] private LayerMask _throwableImpactLayerMask;
    [SerializeField, Min(1f)] private float _maxThrowDistance = 7f;

    [Header("Explosive Bomb Configuration")]
    [SerializeField, Min(0f)] private float _explosiveBombDamage = 50f;
    [SerializeField, Min(0.1f)] private float _explosiveBombRadius = 2.5f;
    [SerializeField, Min(0.1f)] private float _explosiveBombFuseSeconds = 1.5f;
    [SerializeField, Min(1f)] private float _explosiveBombMaxDistance = 7f;

    [Header("Smoke Bomb Configuration")]
    [SerializeField, Min(0.1f)] private float _smokeBombRadius = 3f;
    [SerializeField, Min(0.1f)] private float _smokeBombDuration = 8f;
    [SerializeField, Min(0.05f)] private float _smokeBombActivationSeconds = 0.5f;
    [SerializeField, Min(1f)] private float _smokeBombMaxDistance = 7f;

    [Header("Throwing Dagger Configuration")]
    [SerializeField, Min(0f)] private float _throwingDaggerDamage = 20f;
    [SerializeField, Min(1f)] private float _throwingDaggerRange = 12f;
    [SerializeField, Min(1f)] private float _throwingDaggerSpeed = 16f;

    private ICharacter _character;
    private PlayerLootReceiver _lootReceiver;
    private NetworkMatchController _matchController;
    private PlayerAbilityRuntimeNetworkController _abilityRuntime;
    private PlayerInteractionNetworkController _interaction;
    private PlayerCombatNetworkController _combat;
    private PlayerExtractionController _extraction;
    private IMovementState _movementState;
    private EntityElevationNetworkController _elevationController;
    private NetworkDeployableConnection _activeDeployableInstall;
    private FusionProjectileSpawner _projectileSpawner;
    private EntityRegistry _registry;
    private bool _dependenciesValid;
    private bool _spawned;
    private uint _clientNextSequence = 1;
    private uint _clientInFlightSequence;
    private uint _pendingSequence;
    private int _pendingCatalogIndex;
    private Vector2 _pendingTargetPosition;
    private readonly Queue<Confirmation> _confirmations = new();

    [Networked] private TickTimer ConsumptionTimer { get; set; }
    [Networked] private int ConsumptionCatalogIndex { get; set; }
    [Networked] private uint ConsumptionRequestSequence { get; set; }
    [Networked] private uint ServerLastProcessedSequence { get; set; }
    [Networked] private Vector2 AimTargetPosition { get; set; }
    [Networked] private NetworkBool IsAimedThrowActive { get; set; }
    [Networked] private TickTimer RuneCompassCooldown { get; set; }
    [Networked] private TickTimer ArcaneDetectorCooldown { get; set; }

    public event Action<LootId> ConsumeConfirmed;
    public event Action<ConsumableFailureReason> ConsumeRejected;
    public event Action<CardinalDirection, float> RuneCompassActivated;
    public event Action<int, float> ArcaneDetectorActivated;
    public bool HasRequestInFlight => _clientInFlightSequence > 0;
    // Keep the gate closed through the completion tick, until the authoritative transaction clears it.
    public bool IsConsuming => _spawned && Object != null && Object.IsValid && ConsumptionTimer.IsRunning;
    public float VoluntaryMovementSpeedMultiplier
    {
        get
        {
            if (IsAimedThrowActive) return 0.5f;
            if (IsConsuming && TryGetConsumingDefinition(out LootDefinition def))
            {
                if (def.LootId == ArcaneDetectorId) return 0.5f;
                if (def.LootId == PortableLadderId || def.LootId == RopeId) return 0f;
                if (def.ConsumableDefinition != null) return def.ConsumableDefinition.MovementSpeedMultiplier;
            }
            return 1f;
        }
    }

    public float ExplosiveBombDamage { get => _explosiveBombDamage; set => _explosiveBombDamage = value; }
    public float ExplosiveBombRadius { get => _explosiveBombRadius; set => _explosiveBombRadius = value; }
    public float ExplosiveBombFuseSeconds { get => _explosiveBombFuseSeconds; set => _explosiveBombFuseSeconds = value; }
    public float ExplosiveBombMaxDistance { get => _explosiveBombMaxDistance; set => _explosiveBombMaxDistance = value; }

    public float SmokeBombRadius { get => _smokeBombRadius; set => _smokeBombRadius = value; }
    public float SmokeBombDuration { get => _smokeBombDuration; set => _smokeBombDuration = value; }
    public float SmokeBombActivationSeconds { get => _smokeBombActivationSeconds; set => _smokeBombActivationSeconds = value; }
    public float SmokeBombMaxDistance { get => _smokeBombMaxDistance; set => _smokeBombMaxDistance = value; }

    public float ThrowingDaggerDamage { get => _throwingDaggerDamage; set => _throwingDaggerDamage = value; }
    public float ThrowingDaggerRange { get => _throwingDaggerRange; set => _throwingDaggerRange = value; }
    public float ThrowingDaggerSpeed { get => _throwingDaggerSpeed; set => _throwingDaggerSpeed = value; }

    public float GetMaxThrowDistance(LootId lootId)
    {
        if (lootId == ExplosiveBombId) return _explosiveBombMaxDistance;
        if (lootId == SmokeBombId) return _smokeBombMaxDistance;
        if (lootId == ThrowingDaggerId) return _throwingDaggerRange;
        return _maxThrowDistance;
    }

    private void Awake() => CacheDependencies();

    public override void Spawned()
    {
        CacheDependencies();
        _dependenciesValid = ValidateDependencies();
        _matchController = Runner.GetComponent<NetworkMatchController>();
        _registry = Runner.GetComponent<EntityRegistry>();
        _spawned = true;
        _clientNextSequence = ServerLastProcessedSequence + 1;
        _clientInFlightSequence = 0;
        _pendingSequence = 0;
        _pendingTargetPosition = Vector2.zero;
        _confirmations.Clear();

        if (_throwableImpactLayerMask.value == 0)
        {
            _throwableImpactLayerMask = (1 << 6) | (1 << 7) | (1 << 10) | (1 << 11);
        }
        // Copied execution and deadlines are deliberately not reset during restoration.
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _spawned = false;
        _clientInFlightSequence = 0;
        _pendingSequence = 0;
        _pendingTargetPosition = Vector2.zero;
        _confirmations.Clear();
    }

    /// <summary>
    /// Seconds left on the replicated consumption timer, measured on the render timeline so every peer presents
    /// the same phase. Presentation only.
    /// </summary>
    public bool TryGetConsumptionRemainingSeconds(out float seconds)
    {
        seconds = 0f;
        if (!IsConsuming || Runner == null || !Runner.IsRunning || !ConsumptionTimer.TargetTick.HasValue) return false;

        int targetTick = ConsumptionTimer.TargetTick.Value;
        double renderTime = HasStateAuthority ? Runner.LocalRenderTime : Runner.RemoteRenderTime;
        seconds = Mathf.Max(0f, -AttackTiming.ElapsedSeconds(renderTime, targetTick, Runner.DeltaTime));
        return true;
    }

    public bool TryGetConsumingDefinition(out LootDefinition definition)
    {
        definition = null;
        return IsConsuming && _lootCatalog != null &&
            _lootCatalog.TryGetByIndex(ConsumptionCatalogIndex, out definition);
    }

    public bool TryRequestConsume(LootId lootId, Vector2 targetPosition = default)
    {
        if (!_spawned || !HasInputAuthority || !_dependenciesValid || !IsGameplayPhaseActive()) return false;
        if (PlayerDownedGate.IsDowned(_character))
        {
            _confirmations.Enqueue(new Confirmation(-1, false, ConsumableFailureReason.Downed));
            return false;
        }
        if (PlayerStunGate.IsStunned(_character) || PlayerElevationActionGate.IsActionBlocked(_character))
        {
            _confirmations.Enqueue(new Confirmation(-1, false, ConsumableFailureReason.Stunned));
            return false;
        }
        if (_abilityRuntime != null && _abilityRuntime.HasActiveExecution)
        {
            _confirmations.Enqueue(new Confirmation(-1, false, ConsumableFailureReason.AbilityInProgress));
            return false;
        }
        bool isLockpicking = _interaction != null && _interaction.HasActiveChanneledInteraction;
        bool hasAltarRitual = _lootReceiver != null && _lootReceiver.HasActiveAltarRitual;
        if (isLockpicking || hasAltarRitual || PlayerShieldDefenseGate.IsDefending(_character))
        {
            _confirmations.Enqueue(new Confirmation(-1, false, ConsumableFailureReason.TargetUnavailable));
            return false;
        }
        if (HasRequestInFlight || IsConsuming)
        {
            _confirmations.Enqueue(new Confirmation(-1, false, ConsumableFailureReason.ConsumptionInProgress));
            return false;
        }
        if (_lootCatalog == null || !_lootCatalog.TryGetIndex(lootId, out int catalogIndex)) return false;
        if (_lootReceiver != null && _lootReceiver.GetLootAmount(lootId) <= 0)
        {
            _confirmations.Enqueue(new Confirmation(catalogIndex, false, ConsumableFailureReason.InsufficientAmount));
            return false;
        }

        if (lootId == RuneCompassId && !RuneCompassCooldown.ExpiredOrNotRunning(Runner))
        {
            _confirmations.Enqueue(new Confirmation(catalogIndex, false, ConsumableFailureReason.CooldownActive));
            return false;
        }

        if (lootId == ArcaneDetectorId && !ArcaneDetectorCooldown.ExpiredOrNotRunning(Runner))
        {
            _confirmations.Enqueue(new Confirmation(catalogIndex, false, ConsumableFailureReason.CooldownActive));
            return false;
        }

        if (_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) &&
            definition.UseMode == ItemUseMode.AimedQuickSlot)
        {
            float maxDist = GetMaxThrowDistance(definition.LootId);
            if (targetPosition == default)
            {
                Vector2 dir = _movementState != null ? _movementState.FacingDirection : Vector2.down;
                if (dir.sqrMagnitude < 0.001f) dir = Vector2.down;
                targetPosition = (Vector2)transform.position + dir * Mathf.Min(3f, maxDist);
            }
            else
            {
                Vector2 offset = targetPosition - (Vector2)transform.position;
                if (offset.magnitude > maxDist)
                {
                    targetPosition = (Vector2)transform.position + offset.normalized * maxDist;
                }
            }
        }

        uint sequence = _clientNextSequence++;
        _clientInFlightSequence = sequence;
        RpcInvokeInfo info = RPC_RequestConsume(catalogIndex, sequence, targetPosition);
        if (WasAccepted(info, HasStateAuthority)) return true;
        _clientInFlightSequence = 0;
        return false;
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !Runner.IsForward || !_dependenciesValid) return;

        if (IsConsuming)
        {
            LootDefinition currentDef = null;
            bool hasCurrentDef = _lootCatalog != null &&
                _lootCatalog.TryGetByIndex(ConsumptionCatalogIndex, out currentDef) &&
                currentDef != null;
            bool isArcaneDetector = hasCurrentDef && currentDef.LootId == ArcaneDetectorId;
            bool isDeployableUtility = hasCurrentDef &&
                (currentDef.LootId == PortableLadderId || currentDef.LootId == RopeId);

            bool movedDuringChannel = (isArcaneDetector || isDeployableUtility) &&
                ((_movementState != null && _movementState.IsMoving) ||
                 (GetInput(out PlayerNetworkInput input) && input.MoveDirection.sqrMagnitude > 0.0001f));

            if (movedDuringChannel || !IsGameplayPhaseActive() || _character == null || !_character.IsAlive ||
                PlayerDownedGate.IsDowned(_character) || PlayerStunGate.IsStunned(_character) ||
                PlayerElevationActionGate.IsActionBlocked(_character) ||
                _extraction != null && _extraction.State == ExtractionState.Extracted)
            {
                CancelConsumption();
            }
            else if (ConsumptionTimer.Expired(Runner))
            {
                uint sequence = ConsumptionRequestSequence;
                int index = ConsumptionCatalogIndex;
                ConsumptionTimer = TickTimer.None;

                if (IsAimedThrowActive)
                {
                    IsAimedThrowActive = false;
                }
                else if (_lootCatalog != null && _lootCatalog.TryGetByIndex(index, out LootDefinition def) && def != null && def.LootId == ArcaneDetectorId)
                {
                    ExecuteArcaneDetector(def.UtilityCooldownSeconds);
                    RPC_ReceiveConsumeConfirmation(sequence, index, true, (int)ConsumableFailureReason.None);
                }
                else if (_lootCatalog != null && _lootCatalog.TryGetByIndex(index, out LootDefinition deployDef) && deployDef != null &&
                         (deployDef.LootId == PortableLadderId || deployDef.LootId == RopeId))
                {
                    // Installation completion & atomic 1-unit consumption are executed by NetworkDeployableConnection.
                    bool installed = _activeDeployableInstall != null && _activeDeployableInstall.IsInstalled;
                    _activeDeployableInstall = null;
                    RPC_ReceiveConsumeConfirmation(sequence, index, installed,
                        (int)(installed ? ConsumableFailureReason.None : ConsumableFailureReason.Interrupted));
                }
                else
                {
                    ConsumableResult result = ProcessAuthoritativeConsume(index);
                    RPC_ReceiveConsumeConfirmation(sequence, index, result.Success, (int)result.FailureReason);
                }
            }
        }

        if (_pendingSequence == 0) return;
        uint pending = _pendingSequence;
        int catalogIndex = _pendingCatalogIndex;
        Vector2 targetPosition = _pendingTargetPosition;
        _pendingSequence = 0;

        ConsumableFailureReason failure = ValidateStart(catalogIndex, out LootDefinition definition);
        if (failure != ConsumableFailureReason.None)
        {
            RPC_ReceiveConsumeConfirmation(pending, catalogIndex, false, (int)failure);
            return;
        }

        PlayerReviveGate.InterruptIfReviving(_character);

        if (definition.Category == LootCategory.Utility)
        {
            if (definition.LootId == RuneCompassId)
            {
                if (!RuneCompassCooldown.ExpiredOrNotRunning(Runner))
                {
                    RPC_ReceiveConsumeConfirmation(pending, catalogIndex, false, (int)ConsumableFailureReason.CooldownActive);
                    return;
                }

                RuneCompassCooldown = TickTimer.CreateFromSeconds(Runner, definition.UtilityCooldownSeconds);
                CardinalDirection direction = ExecuteRuneCompass(out Vector2 sanctuaryPos);
                RPC_ReceiveCompassActivation(pending, (byte)direction, sanctuaryPos, CardinalDirectionHelper.DisplayDuration);
                RPC_ReceiveConsumeConfirmation(pending, catalogIndex, true, (int)ConsumableFailureReason.None);
                return;
            }
            else if (definition.LootId == ArcaneDetectorId)
            {
                if (!ArcaneDetectorCooldown.ExpiredOrNotRunning(Runner))
                {
                    RPC_ReceiveConsumeConfirmation(pending, catalogIndex, false, (int)ConsumableFailureReason.CooldownActive);
                    return;
                }

                ConsumptionCatalogIndex = catalogIndex;
                ConsumptionRequestSequence = pending;
                ConsumptionTimer = TickTimer.CreateFromSeconds(Runner, 2.0f);
                return;
            }
            else if (definition.LootId == PortableLadderId || definition.LootId == RopeId)
            {
                ElevationConnectionType requestedType = definition.LootId == PortableLadderId
                    ? ElevationConnectionType.PortableLadder
                    : ElevationConnectionType.Rope;

                if (!TryResolveDeployableInstallTarget(requestedType, out NetworkDeployableConnection targetConn))
                {
                    RPC_ReceiveConsumeConfirmation(pending, catalogIndex, false, (int)ConsumableFailureReason.EffectFailed);
                    return;
                }

                _elevationController ??= GetComponent<EntityElevationNetworkController>();
                SpatialIdentity actorId = _elevationController != null
                    ? _elevationController.SpatialIdentity
                    : SpatialIdentity.DefaultBase(transform.position);
                VerticalMovementState vState = _elevationController != null
                    ? _elevationController.VerticalState
                    : VerticalMovementState.Grounded;

                DeployableInstallRejectReason reject = targetConn.TryBeginInstallAuthoritative(
                    _character.Id,
                    in actorId,
                    _character.IsAlive,
                    PlayerDownedGate.IsDowned(_character),
                    vState,
                    requestedType,
                    actorHasRequiredItem: _lootReceiver.GetLootAmount(definition.LootId) >= 1,
                    consumeItemOnComplete: ConsumeDeployableUtilityUnitAuthoritative);

                if (reject != DeployableInstallRejectReason.None)
                {
                    RPC_ReceiveConsumeConfirmation(pending, catalogIndex, false, (int)ConsumableFailureReason.EffectFailed);
                    return;
                }

                ElevationConfig cfg = _elevationController != null ? _elevationController.Config : null;
                float duration = requestedType == ElevationConnectionType.PortableLadder
                    ? (cfg != null ? cfg.PortableLadderInstallSeconds : 2.0f)
                    : (cfg != null ? cfg.RopeInstallSeconds : 1.5f);
                _activeDeployableInstall = targetConn;
                ConsumptionCatalogIndex = catalogIndex;
                ConsumptionRequestSequence = pending;
                // Wait 1 extra tick past connection InstallEndTick so connection completes right before confirmation.
                ConsumptionTimer = TickTimer.CreateFromSeconds(Runner, duration + Runner.DeltaTime);
                return;
            }
        }

        if (definition.UseMode == ItemUseMode.AimedQuickSlot)
        {
            // Immediate consumption rule (TASK-233): 1 unit deducted immediately at throw start
            var request = new LootTransferRequest(_character.Id, _character.Id, definition.LootId, 1, Runner.Tick);
            if (_lootReceiver.ValidateExtraction(request) != LootTransferFailureReason.None ||
                !_lootReceiver.TryResolveRaidLootOriginTransfer(request, RaidLootOriginSelectionOrder.PlayerFirst,
                    out RaidLootOriginTransfer origin))
            {
                RPC_ReceiveConsumeConfirmation(pending, catalogIndex, false, (int)ConsumableFailureReason.InsufficientAmount);
                return;
            }
            _lootReceiver.CommitRaidLootExtraction(request, origin);
            if (Runner != null && RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
                ledger.ConsumeStackable(RaidTraceabilityOwnerKey.PlayerBackpack(_character.Id), catalogIndex, request.RequestedAmount);
            // Any accepted throw (dagger, bomb, smoke bomb) restarts the Raid gem socketing combat window (TASK-344 T6b).
            _combat?.RecordOffensiveAction();
            RPC_ReceiveConsumeConfirmation(pending, catalogIndex, true, (int)ConsumableFailureReason.None);

            targetPosition = ResolveAimedTargetPosition(targetPosition, definition.LootId);

            if (definition.LootId == ThrowingDaggerId)
            {
                Vector2 dir = targetPosition - (Vector2)transform.position;
                if (dir.sqrMagnitude < 0.0001f)
                {
                    dir = _movementState != null ? _movementState.FacingDirection : Vector2.down;
                    if (dir.sqrMagnitude < 0.0001f) dir = Vector2.down;
                }
                else
                {
                    dir.Normalize();
                }
                ExecuteThrowingDagger(dir);
            }
            else if (definition.LootId == ExplosiveBombId)
            {
                ExecuteExplosiveBomb(targetPosition);
            }
            else if (definition.LootId == SmokeBombId)
            {
                ConsumptionCatalogIndex = catalogIndex;
                ConsumptionRequestSequence = pending;
                AimTargetPosition = targetPosition;
                IsAimedThrowActive = true;
                ConsumptionTimer = TickTimer.CreateFromSeconds(Runner, _smokeBombActivationSeconds);
                ExecuteSmokeZone((Vector2)transform.position, targetPosition);
            }
        }
        else
        {
            ConsumptionCatalogIndex = catalogIndex;
            ConsumptionRequestSequence = pending;
            ConsumptionTimer = TickTimer.CreateFromSeconds(Runner, definition.ConsumableDefinition.ConsumptionDurationSeconds);
        }
    }

    /// <summary>Called directly by authoritative damage resolution, never by a presentation event.</summary>
    public void CancelConsumption()
    {
        if (!_spawned || !HasStateAuthority || Runner == null || !Runner.IsForward || !IsConsuming) return;
        uint sequence = ConsumptionRequestSequence;
        int index = ConsumptionCatalogIndex;
        ConsumptionTimer = TickTimer.None;
        IsAimedThrowActive = false;
        if (_activeDeployableInstall != null)
        {
            _activeDeployableInstall.CancelInstallationAuthoritative(_character != null ? _character.Id : default);
            _activeDeployableInstall = null;
        }
        RPC_ReceiveConsumeConfirmation(sequence, index, false, (int)ConsumableFailureReason.Interrupted);
    }

    private bool TryResolveDeployableInstallTarget(ElevationConnectionType requestedType, out NetworkDeployableConnection target)
    {
        _elevationController ??= GetComponent<EntityElevationNetworkController>();
        byte floorIndex = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
        ElevationBand band = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
        return NetworkDeployableConnection.TryFindNearestForInstall(
            floorIndex,
            band,
            transform.position,
            requestedType,
            DeployableInstallMaxDistance,
            out target);
    }

    internal bool ConsumeDeployableUtilityUnitAuthoritative(EntityId actorId, string lootIdValue)
    {
        if (_lootReceiver == null || _character == null || Runner == null)
        {
            return false;
        }

        LootId itemId = new LootId(lootIdValue);
        var request = new LootTransferRequest(_character.Id, _character.Id, itemId, 1, Runner.Tick);
        if (_lootReceiver.ValidateExtraction(request) != LootTransferFailureReason.None ||
            !_lootReceiver.TryResolveRaidLootOriginTransfer(request, RaidLootOriginSelectionOrder.PlayerFirst,
                out RaidLootOriginTransfer origin))
        {
            return false;
        }

        _lootReceiver.CommitRaidLootExtraction(request, origin);
        if (Runner != null && _lootReceiver.LootCatalog != null &&
            _lootReceiver.LootCatalog.TryGetIndex(itemId, out int usedCatalogIndex) &&
            RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
            ledger.ConsumeStackable(RaidTraceabilityOwnerKey.PlayerBackpack(_character.Id), usedCatalogIndex, request.RequestedAmount);
        return true;
    }

    private bool IsGameplayPhaseActive() => _matchController == null ||
        _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, InvokeLocal = true,
        HostMode = RpcHostMode.SourceIsHostPlayer)]
    private RpcInvokeInfo RPC_RequestConsume(int catalogIndex, uint requestSequence, Vector2 targetPosition, RpcInfo info = default)
    {
        if (!HasStateAuthority || info.Source != Object.InputAuthority || requestSequence == 0 ||
            requestSequence <= ServerLastProcessedSequence) return default;
        ServerLastProcessedSequence = requestSequence;
        if (_pendingSequence != 0 || IsConsuming)
        {
            RPC_ReceiveConsumeConfirmation(requestSequence, catalogIndex, false,
                (int)ConsumableFailureReason.ConsumptionInProgress);
            return default;
        }
        _pendingSequence = requestSequence;
        _pendingCatalogIndex = catalogIndex;
        _pendingTargetPosition = targetPosition;
        return default;
    }

    private ConsumableFailureReason ValidateStart(int catalogIndex, out LootDefinition definition)
    {
        definition = null;
        if (!_dependenciesValid || !IsGameplayPhaseActive()) return ConsumableFailureReason.TargetUnavailable;
        if (_character == null || !_character.IsAlive) return ConsumableFailureReason.TargetDead;
        if (PlayerDownedGate.IsDowned(_character)) return ConsumableFailureReason.Downed;
        if (PlayerStunGate.IsStunned(_character)) return ConsumableFailureReason.Stunned;
        if (PlayerShieldDefenseGate.IsDefending(_character)) return ConsumableFailureReason.TargetUnavailable;
        if (_abilityRuntime != null && _abilityRuntime.HasActiveExecution) return ConsumableFailureReason.AbilityInProgress;
        bool isLockpicking = _interaction != null && _interaction.HasActiveChanneledInteraction;
        bool hasAltarRitual = _lootReceiver != null && _lootReceiver.HasActiveAltarRitual;
        if (isLockpicking || hasAltarRitual) return ConsumableFailureReason.TargetUnavailable;
        if (IsConsuming) return ConsumableFailureReason.ConsumptionInProgress;
        if (_extraction != null && _extraction.State == ExtractionState.Extracted) return ConsumableFailureReason.TargetUnavailable;
        if (_combat != null && (_combat.IsExecutingWeaponAttack || _combat.HasPendingAttackRelease))
            return ConsumableFailureReason.TargetUnavailable;
        if (_lootCatalog == null || !_lootCatalog.TryGetByIndex(catalogIndex, out definition))
            return ConsumableFailureReason.InvalidLoot;
        if (_lootReceiver.GetLootAmount(definition.LootId) <= 0)
            return ConsumableFailureReason.InsufficientAmount;

        if (definition.UseMode == ItemUseMode.AimedQuickSlot)
        {
            return ConsumableFailureReason.None;
        }

        if (definition.Category == LootCategory.Utility)
        {
            if (definition.LootId == RuneCompassId && !RuneCompassCooldown.ExpiredOrNotRunning(Runner))
            {
                return ConsumableFailureReason.CooldownActive;
            }
            if (definition.LootId == ArcaneDetectorId && !ArcaneDetectorCooldown.ExpiredOrNotRunning(Runner))
            {
                return ConsumableFailureReason.CooldownActive;
            }
            if (definition.LootId == PortableLadderId)
            {
                return TryResolveDeployableInstallTarget(ElevationConnectionType.PortableLadder, out _)
                    ? ConsumableFailureReason.None
                    : ConsumableFailureReason.EffectFailed;
            }
            if (definition.LootId == RopeId)
            {
                return TryResolveDeployableInstallTarget(ElevationConnectionType.Rope, out _)
                    ? ConsumableFailureReason.None
                    : ConsumableFailureReason.EffectFailed;
            }
            return ConsumableFailureReason.None;
        }

        if (definition.ConsumableDefinition == null || !definition.ConsumableDefinition.TryValidate(out _))
            return ConsumableFailureReason.InvalidLoot;
        if (!definition.ConsumableDefinition.Effect.CanApply(_character, out string reason))
        {
            return reason switch
            {
                "La salud ya está al máximo." => ConsumableFailureReason.HealthFull,
                "El maná ya está al máximo." => ConsumableFailureReason.ManaFull,
                "El objetivo está muerto." => ConsumableFailureReason.TargetDead,
                "El objetivo está derribado." => ConsumableFailureReason.Downed,
                _ => ConsumableFailureReason.EffectFailed
            };
        }
        return ConsumableFailureReason.None;
    }

    // Retains the existing completion seam for deterministic integration tests.
    private ConsumableResult ProcessAuthoritativeConsume(int catalogIndex)
    {
        ConsumableFailureReason failure = ValidateStart(catalogIndex, out LootDefinition definition);
        if (failure != ConsumableFailureReason.None) return ConsumableResult.Rejected(failure);
        var request = new LootTransferRequest(_character.Id, _character.Id, definition.LootId, 1, Runner.Tick);
        // Resolve every fallible inventory/provenance condition BEFORE applying the irreversible effect.
        if (_lootReceiver.ValidateExtraction(request) != LootTransferFailureReason.None ||
            !_lootReceiver.TryResolveRaidLootOriginTransfer(request, RaidLootOriginSelectionOrder.PlayerFirst,
                out RaidLootOriginTransfer origin))
            return ConsumableResult.Rejected(ConsumableFailureReason.InsufficientAmount);
        if (!definition.ConsumableDefinition.Effect.TryApplyEffect(_character, out string reason))
        {
            failure = reason switch
            {
                "El objetivo está muerto." => ConsumableFailureReason.TargetDead,
                "La salud ya está al máximo." => ConsumableFailureReason.HealthFull,
                "El maná ya está al máximo." => ConsumableFailureReason.ManaFull,
                "No hay autoridad para curar." => ConsumableFailureReason.MissingAuthority,
                _ => ConsumableFailureReason.EffectFailed
            };
            return ConsumableResult.Rejected(failure);
        }
        _lootReceiver.CommitRaidLootExtraction(request, origin);
        if (Runner != null && _lootReceiver.LootCatalog != null &&
            _lootReceiver.LootCatalog.TryGetIndex(request.LootId, out int consumedIndex) &&
            RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
            ledger.ConsumeStackable(RaidTraceabilityOwnerKey.PlayerBackpack(_character.Id), consumedIndex, request.RequestedAmount);
        return ConsumableResult.Ok();
    }

    private Vector2 ResolveAimedTargetPosition(Vector2 rawTarget, LootId lootId = default)
    {
        float maxDist = !string.IsNullOrEmpty(lootId.Value) ? GetMaxThrowDistance(lootId) : _maxThrowDistance;
        Vector2 origin = (Vector2)transform.position;
        Vector2 offset = rawTarget - origin;
        float dist = offset.magnitude;
        if (dist > maxDist)
        {
            dist = maxDist;
            offset = offset.normalized * dist;
        }

        if (dist < 0.001f)
        {
            Vector2 facing = _movementState != null ? _movementState.FacingDirection : Vector2.down;
            if (facing.sqrMagnitude < 0.001f) facing = Vector2.down;
            return origin + facing * Mathf.Min(3f, maxDist);
        }

        int obstacleMask = (1 << 6) | (1 << 11);
        RaycastHit2D hit = Physics2D.Raycast(origin, offset.normalized, dist, obstacleMask);
        if (hit.collider != null)
        {
            return hit.point - offset.normalized * 0.2f;
        }

        return origin + offset;
    }

    private void ExecuteThrowingDagger(Vector2 direction)
    {
        if (_projectileSpawner == null)
        {
            _projectileSpawner = GetComponent<FusionProjectileSpawner>();
        }

        NetworkPrefabRef prefab = _throwingDaggerPrefab;

        int mask = _throwableImpactLayerMask.value != 0 ? _throwableImpactLayerMask.value : ((1 << 6) | (1 << 7) | (1 << 10) | (1 << 11));

        ProjectileSpawnRequest request = new ProjectileSpawnRequest(
            ownerId: _character.Id,
            origin: (Vector2)transform.position,
            direction: direction,
            damage: _throwingDaggerDamage,
            damageType: DamageType.Physical,
            speed: _throwingDaggerSpeed,
            maximumRange: _throwingDaggerRange,
            lifetimeSeconds: 2f,
            projectilePrefab: prefab,
            impactLayerMask: mask,
            simulationTick: Runner.Tick,
            knockbackForce: 0f,
            isUnbounded: false,
            enemyOnly: false
        );

        if (_projectileSpawner != null && prefab.IsValid)
        {
            _projectileSpawner.Spawn(in request);
        }
        else if (prefab.IsValid && Runner != null)
        {
            Quaternion rot = Quaternion.Euler(0, 0, Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg);
            Runner.TrySpawn(prefab, out NetworkObject _, (Vector2)transform.position, rot, null, (_, no) =>
            {
                if (no.TryGetComponent(out NetworkProjectile proj))
                {
                    proj.InitializeNetworkState(in request, mask);
                    proj.SetRuntimeDependencies(GetComponent<IDamageResolver>());
                }
            });
        }
    }

    private void ExecuteExplosiveBomb(Vector2 targetPosition)
    {
        if (!_explosiveBombPrefab.IsValid || Runner == null) return;

        Vector2 startPos = (Vector2)transform.position;
        byte floorIdx = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
        ElevationBand band = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
        ElevationConfig cfg = _elevationController != null ? _elevationController.Config : null;
        Runner.TrySpawn(_explosiveBombPrefab, out NetworkObject _, startPos, Quaternion.identity, null, (_, no) =>
        {
            if (no.TryGetComponent(out NetworkExplosiveBomb bomb))
            {
                bomb.Configure(_explosiveBombDamage, _explosiveBombRadius, _explosiveBombFuseSeconds);
                bomb.InitializeNetworkState(_character.Id, startPos, targetPosition, GetComponent<IDamageResolver>(), floorIdx, band, cfg);
            }
        });
    }

    private void ExecuteSmokeZone(Vector2 startPos, Vector2 targetPosition)
    {
        if (!_smokeZonePrefab.IsValid || Runner == null) return;

        byte floorIdx = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
        ElevationBand band = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
        Runner.TrySpawn(_smokeZonePrefab, out NetworkObject _, startPos, Quaternion.identity, null, (_, no) =>
        {
            if (no.TryGetComponent(out NetworkSmokeZone zone))
            {
                zone.Configure(_smokeBombRadius, _smokeBombDuration, _smokeBombActivationSeconds);
                zone.InitializeThrow(startPos, targetPosition, _smokeBombRadius, _smokeBombDuration, _smokeBombActivationSeconds, floorIdx, band);
            }
        });
    }

    private void ExecuteSmokeZone(Vector2 targetPosition)
    {
        ExecuteSmokeZone((Vector2)transform.position, targetPosition);
    }

    internal void ConfigureThrowables(NetworkPrefabRef daggerPrefab, NetworkPrefabRef bombPrefab, NetworkPrefabRef smokeZonePrefab)
    {
        _throwingDaggerPrefab = daggerPrefab;
        _explosiveBombPrefab = bombPrefab;
        _smokeZonePrefab = smokeZonePrefab;
    }

    public TickTimer GetUtilityCooldown(LootId lootId)
    {
        if (lootId == RuneCompassId) return RuneCompassCooldown;
        if (lootId == ArcaneDetectorId) return ArcaneDetectorCooldown;
        return default;
    }

    public void ClearUtilityCooldown(LootId lootId)
    {
        if (lootId == RuneCompassId) RuneCompassCooldown = TickTimer.None;
        else if (lootId == ArcaneDetectorId) ArcaneDetectorCooldown = TickTimer.None;
    }

    public void SetUtilityCooldown(LootId lootId, TickTimer timer)
    {
        if (lootId == RuneCompassId)
        {
            if (RuneCompassCooldown.ExpiredOrNotRunning(Runner) || timer.TargetTick > RuneCompassCooldown.TargetTick)
            {
                RuneCompassCooldown = timer;
            }
        }
        else if (lootId == ArcaneDetectorId)
        {
            if (ArcaneDetectorCooldown.ExpiredOrNotRunning(Runner) || timer.TargetTick > ArcaneDetectorCooldown.TargetTick)
            {
                ArcaneDetectorCooldown = timer;
            }
        }
    }

    private CardinalDirection ExecuteRuneCompass(out Vector2 sanctuaryPosition)
    {
        Vector2 playerPos = (Vector2)transform.position;
        if (_registry != null && _registry.TryGetNearestExtractionSanctuary(playerPos, out _, out Vector2 sanctuaryPos))
        {
            sanctuaryPosition = sanctuaryPos;
            return CardinalDirectionHelper.GetCardinalDirection(playerPos, sanctuaryPos);
        }

        sanctuaryPosition = Vector2.zero;
        return CardinalDirection.None;
    }

    private void ExecuteArcaneDetector(float cooldownSeconds)
    {
        ArcaneDetectorCooldown = TickTimer.CreateFromSeconds(Runner, cooldownSeconds);
        Vector2 playerPos = (Vector2)transform.position;
        Collider2D[] hits = Physics2D.OverlapCircleAll(playerPos, ArcaneElementDetectionRules.DetectionRadius);
        var detectedNetworkIds = new List<NetworkId>();
        var seenObjects = new HashSet<NetworkObject>();

        for (int i = 0; i < hits.Length; i++)
        {
            if (hits[i] == null) continue;
            NetworkObject no = hits[i].GetComponentInParent<NetworkObject>();
            if (no == null || !no.IsValid || !seenObjects.Add(no)) continue;

            if (no.TryGetComponent(out NetworkLootPickup pickup))
            {
                if (pickup.IsAvailable && ArcaneElementDetectionRules.IsArcaneDefinition(pickup.LootDefinition))
                {
                    detectedNetworkIds.Add(no.Id);
                }
            }
            else if (no.TryGetComponent(out NetworkLootContainer container))
            {
                if (container.IsAvailable && ContainerHasArcaneContent(container))
                {
                    detectedNetworkIds.Add(no.Id);
                }
            }
        }

        RPC_ReceiveArcaneDetection(detectedNetworkIds.ToArray(), ArcaneElementDetectionRules.HighlightDuration);
    }

    private bool ContainerHasArcaneContent(NetworkLootContainer container)
    {
        if (_lootCatalog == null || !container.TryGetLootContent(out var content) || content == null)
            return false;

        for (int i = 0; i < content.Count; i++)
        {
            if (_lootCatalog.TryGet(content[i].LootId.Value, out LootDefinition def) &&
                ArcaneElementDetectionRules.IsArcaneDefinition(def))
            {
                return true;
            }
        }
        return false;
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveCompassActivation(uint sequence, byte directionValue, Vector2 sanctuaryPos, float duration)
    {
        var direction = (CardinalDirection)directionValue;
        RuneCompassActivated?.Invoke(direction, duration);

        if (direction != CardinalDirection.None)
        {
            Vector2 dirVec = CardinalDirectionHelper.GetDirectionVector(direction);
            if (!TryGetComponent(out RuneCompassPointerEffect pointer))
            {
                pointer = gameObject.AddComponent<RuneCompassPointerEffect>();
            }
            pointer.Initialize(sanctuaryPos, dirVec, duration);
        }
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveArcaneDetection(NetworkId[] detectedIds, float duration)
    {
        int count = detectedIds != null ? detectedIds.Length : 0;
        if (detectedIds != null && Runner != null)
        {
            for (int i = 0; i < detectedIds.Length; i++)
            {
                if (Runner.TryFindObject(detectedIds[i], out NetworkObject no) && no != null)
                {
                    if (!no.TryGetComponent(out ArcaneHighlightEffect effect))
                    {
                        effect = no.gameObject.AddComponent<ArcaneHighlightEffect>();
                    }
                    effect.Initialize(duration, new Color(0.2f, 0.85f, 1f, 1f));
                }
            }
        }

        ArcaneDetectorActivated?.Invoke(count, duration);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveConsumeConfirmation(uint sequence, int index, bool success, int failure)
    {
        if (sequence != _clientInFlightSequence) return;
        _clientInFlightSequence = 0;
        _confirmations.Enqueue(new Confirmation(index, success, (ConsumableFailureReason)failure));
    }

    public override void Render()
    {
        while (_confirmations.Count > 0)
        {
            Confirmation confirmation = _confirmations.Dequeue();
            if (confirmation.Success && _lootCatalog.TryGetByIndex(confirmation.Index, out LootDefinition definition))
                ConsumeConfirmed?.Invoke(definition.LootId);
            else if (!confirmation.Success) ConsumeRejected?.Invoke(confirmation.Failure);
        }
    }

    private void CacheDependencies()
    {
        _character = _characterSource != null ? _characterSource as ICharacter : GetComponent<ICharacter>();
        _lootReceiver = GetComponent<PlayerLootReceiver>();
        _abilityRuntime = GetComponent<PlayerAbilityRuntimeNetworkController>();
        _interaction = GetComponent<PlayerInteractionNetworkController>();
        _combat = GetComponent<PlayerCombatNetworkController>();
        _extraction = GetComponent<PlayerExtractionController>();
        _movementState = GetComponent<IMovementState>();
        _projectileSpawner = GetComponent<FusionProjectileSpawner>();
    }

    private bool ValidateDependencies()
    {
        if (_character != null && _lootReceiver != null && _lootCatalog != null) return true;
        Debug.LogError($"{nameof(PlayerConsumableNetworkController)} requires character, loot receiver and catalog.", this);
        return false;
    }

    private readonly struct Confirmation
    {
        public readonly int Index;
        public readonly bool Success;
        public readonly ConsumableFailureReason Failure;
        public Confirmation(int index, bool success, ConsumableFailureReason failure)
        { Index = index; Success = success; Failure = failure; }
    }

    private static bool WasAccepted(in RpcInvokeInfo invokeInfo, bool hasStateAuthority)
    {
        return invokeInfo.SendMessageResult == RpcSendMessageResult.Sent ||
            hasStateAuthority && invokeInfo.LocalInvokeResult == RpcLocalInvokeResult.Invoked;
    }

#if UNITY_EDITOR
    private void OnValidate() => CacheDependencies();
#endif
}

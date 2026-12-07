using System;
using Fusion;
using UnityEngine;

/// <summary>
/// Authoritative deployable traversal connection (Portable Ladder or Rope) attached to an open
/// floor aperture or <see cref="NetworkBreakableFloor"/> (Doc 24 §3.2, §7, §11, CA-06, TASK-356).
/// - Installed exclusively from the upper cota; interruptible channel (0 consumption on cancel).
/// - Atomic State-Authority completion consumes 1 item and prevents duplicate consumption on concurrent installs.
/// - Persistent for the entire expedition; usable by any player in both directions without fall damage.
/// - Enforces strict single-entity occupancy; preserved across Host Migration.
/// </summary>
[DisallowMultipleComponent]
public sealed class NetworkDeployableConnection : NetworkBehaviour
{
    private static readonly System.Collections.Generic.List<NetworkDeployableConnection> ActiveConnections =
        new System.Collections.Generic.List<NetworkDeployableConnection>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        ActiveConnections.Clear();
    }

    [SerializeField] private ElevationConfig _config;
    [SerializeField] private NetworkBreakableFloor _breakableFloor;
    [SerializeField] private byte _floorIndex;
    [SerializeField] private ElevationBand _upperBand = ElevationBand.Upper;
    [SerializeField] private ElevationBand _lowerBand = ElevationBand.Base;
    [SerializeField] private ElevationReceptorMarker _lowerReceptor;
    [SerializeField] private bool _permanentOpening;

    [Networked] public ElevationConnectionType InstalledType { get; private set; }
    [Networked] public int CurrentOccupantEntityIdValue { get; private set; }
    [Networked] public int InstallingEntityIdValue { get; private set; }
    [Networked] public ElevationConnectionType PendingInstallType { get; private set; }
    [Networked] public int InstallEndTick { get; private set; }
    [Networked] public Vector2 InstallerAnchorPosition { get; private set; }

    private const float MaxInstallerDriftSqrDistance = 0.75f * 0.75f;

    private Func<EntityId, string, bool> _consumeItemCallback;
    private EntityRegistry _registry;
    private PathfindingGrid _pathfindingGrid;

    public bool IsOpeningOpen => _permanentOpening || (_breakableFloor != null && _breakableFloor.IsOpenAperture);
    public bool IsInstalled => InstalledType == ElevationConnectionType.PortableLadder || InstalledType == ElevationConnectionType.Rope;
    public bool IsOccupied => CurrentOccupantEntityIdValue != 0;
    public bool IsInstallationInProgress => InstallingEntityIdValue != 0 && PendingInstallType != ElevationConnectionType.None;

    public byte FloorIndex => _breakableFloor != null ? _breakableFloor.FloorIndex : _floorIndex;
    public ElevationBand UpperBand => _breakableFloor != null ? _breakableFloor.UpperBand : ElevationMath.ClampBand((int)_upperBand);
    public ElevationBand LowerBand => _breakableFloor != null ? _breakableFloor.LowerBand : ElevationMath.ClampBand((int)_lowerBand);
    // UpperAnchor sits on the solid NORTH (+Y) rim of the hole; LowerAnchor sits at the SOUTH (-Y)
    // base of the hanging ladder/rope on the lower floor so holding W (+Y) climbs UP and S (-Y) climbs DOWN.
    public Vector2 UpperAnchor => _breakableFloor != null
        ? (Vector2)transform.position + new Vector2(0f, _breakableFloor.FootprintHalfExtents.y + 0.35f)
        : (Vector2)transform.position + new Vector2(0f, 1.35f);
    public Vector2 LowerAnchor => _breakableFloor != null
        ? _breakableFloor.ReceptorPosition + new Vector2(0f, -(_breakableFloor.FootprintHalfExtents.y + 0.40f))
        : (_lowerReceptor != null
            ? _lowerReceptor.WorldPosition + new Vector2(0f, -1.40f)
            : (Vector2)transform.position + new Vector2(0f, -1.40f));

    public static System.Collections.Generic.IReadOnlyList<NetworkDeployableConnection> Active => ActiveConnections;

    private void OnEnable()
    {
        if (!ActiveConnections.Contains(this))
        {
            ActiveConnections.Add(this);
        }
    }

    private void OnDisable()
    {
        ActiveConnections.Remove(this);
    }

    private void OnDestroy()
    {
        ActiveConnections.Remove(this);
    }

    public static bool TryFindNearestForInstall(
        byte floorIndex,
        ElevationBand actorBand,
        Vector2 actorPos,
        ElevationConnectionType requestedType,
        float maxDistance,
        out NetworkDeployableConnection best)
    {
        best = null;
        float bestSqr = maxDistance * maxDistance;
        for (int i = 0; i < ActiveConnections.Count; i++)
        {
            NetworkDeployableConnection conn = ActiveConnections[i];
            if (conn == null || !conn.IsOpeningOpen || conn.IsInstalled || conn.IsInstallationInProgress)
                continue;
            if (conn.FloorIndex != floorIndex || conn.UpperBand != actorBand)
                continue;
            int span = (int)conn.UpperBand - (int)conn.LowerBand;
            if (requestedType == ElevationConnectionType.PortableLadder && span != 1)
                continue;
            if (requestedType == ElevationConnectionType.Rope && (span < 1 || span > 2))
                continue;

            float sqr = ((Vector2)conn.transform.position - actorPos).sqrMagnitude;
            if (sqr <= bestSqr)
            {
                bestSqr = sqr;
                best = conn;
            }
        }
        return best != null;
    }

    public static bool TryFindNearestForClimb(
        byte floorIndex,
        ElevationBand actorBand,
        Vector2 actorPos,
        float maxDistance,
        out NetworkDeployableConnection best)
    {
        best = null;
        float bestSqr = maxDistance * maxDistance;
        for (int i = 0; i < ActiveConnections.Count; i++)
        {
            NetworkDeployableConnection conn = ActiveConnections[i];
            if (conn == null || !conn.IsInstalled || conn.IsOccupied || conn.FloorIndex != floorIndex)
                continue;
            if (conn.UpperBand != actorBand && conn.LowerBand != actorBand)
                continue;

            Vector2 primaryAnchor = conn.UpperBand == actorBand ? conn.UpperAnchor : conn.LowerAnchor;
            float sqr = Mathf.Min(
                (primaryAnchor - actorPos).sqrMagnitude,
                ((Vector2)conn.transform.position - actorPos).sqrMagnitude);
            if (sqr <= bestSqr)
            {
                bestSqr = sqr;
                best = conn;
            }
        }
        return best != null;
    }

    public override void Spawned()
    {
        if (_breakableFloor == null)
        {
            _breakableFloor = GetComponent<NetworkBreakableFloor>();
        }

        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _pathfindingGrid = FindAnyObjectByType<PathfindingGrid>(FindObjectsInactive.Exclude);

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            InstalledType = ElevationConnectionType.None;
            CurrentOccupantEntityIdValue = 0;
            InstallingEntityIdValue = 0;
            PendingInstallType = ElevationConnectionType.None;
            InstallEndTick = 0;
        }
        else if (HasStateAuthority && IsInstalled)
        {
            RegisterDynamicNavLink();
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid || Runner == null || !Runner.IsForward)
        {
            return;
        }

        ValidateActiveOccupancyAuthoritative();
        ValidateActiveInstallationAuthoritative();

        if (IsInstallationInProgress && Runner.Tick >= InstallEndTick)
        {
            CompleteInstallationAuthoritative();
        }
    }

    /// <summary>
    /// Ensures a ladder or rope can never stay permanently locked when the climber dies, gets downed,
    /// disconnects, despawns, or exits Climbing through another path (TASK-356).
    /// </summary>
    private void ValidateActiveOccupancyAuthoritative()
    {
        if (CurrentOccupantEntityIdValue == 0)
        {
            return;
        }

        EntityId occupantId = new EntityId(CurrentOccupantEntityIdValue);
        if (_registry == null)
        {
            _registry = Runner.GetComponent<EntityRegistry>();
        }

        if (_registry == null ||
            !_registry.TryGetElevationProvider(occupantId, out IElevationProvider provider) ||
            provider is not EntityElevationNetworkController occupantElevation ||
            occupantElevation == null ||
            occupantElevation.Object == null ||
            !occupantElevation.Object.IsValid)
        {
            ReleaseOccupancyAuthoritative(default);
            return;
        }

        int myNetId = unchecked((int)Object.Id.Raw);
        bool stillClimbingThisConnection =
            occupantElevation.VerticalState == VerticalMovementState.Climbing &&
            occupantElevation.ActiveConnectionNetworkIdValue == myNetId;

        bool stillAliveAndActive = true;
        if (_registry.TryGetDamageable(occupantId, out IDamageable dmg) && dmg is ICharacter ch)
        {
            stillAliveAndActive = ch.IsAlive && !PlayerDownedGate.IsDowned(ch);
        }

        if (!stillClimbingThisConnection || !stillAliveAndActive)
        {
            ReleaseOccupancyAuthoritative(default);
        }
    }

    /// <summary>
    /// Cancels an active installation cleanly (0 consumption) if the installer dies, disconnects,
    /// falls, or moves away from the installation anchor.
    /// </summary>
    private void ValidateActiveInstallationAuthoritative()
    {
        if (!IsInstallationInProgress)
        {
            return;
        }

        EntityId installerId = new EntityId(InstallingEntityIdValue);
        if (_registry == null)
        {
            _registry = Runner.GetComponent<EntityRegistry>();
        }

        if (_registry == null ||
            !_registry.TryGetElevationProvider(installerId, out IElevationProvider provider) ||
            provider == null)
        {
            CancelInstallationAuthoritative();
            return;
        }

        bool aliveAndUp = true;
        if (_registry.TryGetDamageable(installerId, out IDamageable dmg) && dmg is ICharacter ch)
        {
            aliveAndUp = ch.IsAlive && !PlayerDownedGate.IsDowned(ch);
        }

        SpatialIdentity id = provider.SpatialIdentity;
        bool drifted = (id.Position - InstallerAnchorPosition).sqrMagnitude > MaxInstallerDriftSqrDistance;
        if (!aliveAndUp ||
            provider.VerticalState != VerticalMovementState.Grounded ||
            id.FloorIndex != FloorIndex ||
            id.EffectiveBand != UpperBand ||
            drifted)
        {
            CancelInstallationAuthoritative();
        }
    }

    /// <summary>
    /// Attempts to start a channeled installation from the upper cota (State Authority).
    /// Item is NOT consumed until installation completes cleanly (CA-06).
    /// </summary>
    public DeployableInstallRejectReason TryBeginInstallAuthoritative(
        EntityId actorId,
        in SpatialIdentity actorIdentity,
        bool actorAlive,
        bool actorDowned,
        VerticalMovementState actorVerticalState,
        ElevationConnectionType requestedType,
        bool actorHasRequiredItem,
        Func<EntityId, string, bool> consumeItemOnComplete)
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid || Runner == null)
        {
            return DeployableInstallRejectReason.ActorCannotInstall;
        }

        DeployableInstallRejectReason rejection = DeployableConnectionRules.ValidateInstallStart(
            requestedType,
            IsOpeningOpen,
            InstalledType,
            InstallingEntityIdValue,
            FloorIndex,
            UpperBand,
            LowerBand,
            in actorIdentity,
            actorAlive,
            actorDowned,
            actorVerticalState,
            actorHasRequiredItem);

        if (rejection != DeployableInstallRejectReason.None)
        {
            return rejection;
        }

        int durationTicks = DeployableConnectionRules.ComputeInstallDurationTicks(requestedType, Runner.DeltaTime, _config);
        InstallingEntityIdValue = actorId.Value;
        PendingInstallType = requestedType;
        InstallEndTick = Runner.Tick + durationTicks;
        InstallerAnchorPosition = actorIdentity.Position;
        _consumeItemCallback = consumeItemOnComplete;
        return DeployableInstallRejectReason.None;
    }

    /// <summary>
    /// Cancels an active installation without consuming the item (Doc 24 §3.2, CA-06).
    /// </summary>
    public void CancelInstallationAuthoritative(EntityId expectedInstallerId = default)
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid)
        {
            return;
        }

        if (expectedInstallerId.Value != 0 && InstallingEntityIdValue != expectedInstallerId.Value)
        {
            return;
        }

        InstallingEntityIdValue = 0;
        PendingInstallType = ElevationConnectionType.None;
        InstallEndTick = 0;
        _consumeItemCallback = null;
    }

    /// <summary>
    /// Attempts to enter the installed connection to climb up or down (1 entity at a time, Doc 24 §3.2).
    /// </summary>
    public bool TryEnterConnectionAuthoritative(
        EntityId actorId,
        EntityElevationNetworkController actorElevation,
        bool actorAlive,
        bool actorDowned)
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid || actorElevation == null)
        {
            return false;
        }

        SpatialIdentity identity = actorElevation.SpatialIdentity;
        if (!DeployableConnectionRules.CanEnterConnection(
                InstalledType,
                CurrentOccupantEntityIdValue,
                FloorIndex,
                UpperBand,
                LowerBand,
                in identity,
                actorAlive,
                actorDowned,
                actorElevation.VerticalState,
                out bool startingAtTop))
        {
            return false;
        }

        if (!actorElevation.TryBeginClimbAuthoritative(
                InstalledType,
                unchecked((int)Object.Id.Raw),
                LowerBand,
                UpperBand,
                LowerAnchor,
                UpperAnchor,
                startingAtTop))
        {
            return false;
        }

        CurrentOccupantEntityIdValue = actorId.Value;
        ResolveLayeredGraph()?.SetLinkOccupancy(GetLinkId(), true);
        return true;
    }

    public void ReleaseOccupancyAuthoritative(EntityId occupantId)
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid)
        {
            return;
        }

        if (occupantId.Value != 0 && CurrentOccupantEntityIdValue != occupantId.Value)
        {
            return;
        }

        CurrentOccupantEntityIdValue = 0;
        ResolveLayeredGraph()?.SetLinkOccupancy(GetLinkId(), false);
    }

    // Host Migration EntityId fixup hooks.
    internal int GetRestoredOccupantIdValue() => CurrentOccupantEntityIdValue;
    internal int GetRestoredInstallerIdValue() => InstallingEntityIdValue;
    internal void SetRestoredOccupantId(EntityId remapped)
    {
        if (HasStateAuthority)
        {
            CurrentOccupantEntityIdValue = remapped.Value;
            ResolveLayeredGraph()?.SetLinkOccupancy(GetLinkId(), remapped.Value != 0);
        }
    }

    internal void SetRestoredInstallerId(EntityId remapped)
    {
        if (HasStateAuthority)
        {
            if (remapped.Value == 0)
            {
                CancelInstallationAuthoritative();
            }
            else
            {
                InstallingEntityIdValue = remapped.Value;
            }
        }
    }

    private void CompleteInstallationAuthoritative()
    {
        if (InstalledType != ElevationConnectionType.None)
        {
            CancelInstallationAuthoritative();
            return;
        }

        ElevationConnectionType typeToInstall = PendingInstallType;
        EntityId installer = new EntityId(InstallingEntityIdValue);
        string requiredLootId = typeToInstall == ElevationConnectionType.PortableLadder
            ? ElevationUtilityItemIds.PortableLadder
            : ElevationUtilityItemIds.Rope;

        bool consumed = TryConsumeInstallerItemAuthoritative(installer, requiredLootId);
        InstallingEntityIdValue = 0;
        PendingInstallType = ElevationConnectionType.None;
        InstallEndTick = 0;
        _consumeItemCallback = null;

        if (!consumed)
        {
            return;
        }

        InstalledType = typeToInstall;
        RegisterDynamicNavLink();
    }

    /// <summary>
    /// Consumes 1 unit of <paramref name="requiredLootId"/> from <paramref name="installer"/>.
    /// Never assumes success when the transient C# delegate is null (e.g. after Host Migration):
    /// falls back to resolving the installer's <see cref="PlayerConsumableNetworkController"/> via
    /// <see cref="EntityRegistry"/> and fails closed if consumption cannot be proven.
    /// </summary>
    internal bool TryConsumeInstallerItemAuthoritative(EntityId installer, string requiredLootId)
    {
        if (_consumeItemCallback != null)
        {
            return _consumeItemCallback(installer, requiredLootId);
        }

        if (installer.Value == 0)
        {
            return false;
        }

        if (_registry == null && Runner != null)
        {
            _registry = Runner.GetComponent<EntityRegistry>();
        }

        if (_registry != null &&
            _registry.TryGetTransform(installer, out Transform installerTransform) &&
            installerTransform != null &&
            installerTransform.TryGetComponent(out PlayerConsumableNetworkController consumableController))
        {
            return consumableController.ConsumeDeployableUtilityUnitAuthoritative(installer, requiredLootId);
        }

        return false;
    }

    private LayeredNavigationGraph ResolveLayeredGraph() =>
        _pathfindingGrid != null && _pathfindingGrid.LayeredGraph != null
            ? _pathfindingGrid.LayeredGraph
            : LayeredNavigationGraph.Active;

    private void RegisterDynamicNavLink()
    {
        ResolveLayeredGraph()?.RegisterDynamicConnectionLink(
            GetLinkId(),
            FloorIndex,
            LowerBand,
            LowerAnchor,
            UpperBand,
            UpperAnchor,
            InstalledType,
            IsOccupied);
    }

    private int GetLinkId() => Object != null && Object.IsValid ? unchecked((int)Object.Id.Raw) : GetHashCode();

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>
    /// Dev-only sandbox reset clearing any installed ladder/rope or active installation channel.
    /// </summary>
    public void SandboxResetAuthoritative()
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid)
        {
            return;
        }

        InstalledType = ElevationConnectionType.None;
        CurrentOccupantEntityIdValue = 0;
        InstallingEntityIdValue = 0;
        PendingInstallType = ElevationConnectionType.None;
        InstallEndTick = 0;
        _consumeItemCallback = null;
    }
#endif
}

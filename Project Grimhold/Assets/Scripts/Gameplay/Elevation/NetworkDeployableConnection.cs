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

    private Func<EntityId, string, bool> _consumeItemCallback;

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

        if (IsInstallationInProgress && Runner.Tick >= InstallEndTick)
        {
            CompleteInstallationAuthoritative();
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
        LayeredNavigationGraph.Active?.SetLinkOccupancy(GetLinkId(), true);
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
        LayeredNavigationGraph.Active?.SetLinkOccupancy(GetLinkId(), false);
    }

    // Host Migration EntityId fixup hooks.
    internal int GetRestoredOccupantIdValue() => CurrentOccupantEntityIdValue;
    internal int GetRestoredInstallerIdValue() => InstallingEntityIdValue;
    internal void SetRestoredOccupantId(EntityId remapped)
    {
        if (HasStateAuthority)
        {
            CurrentOccupantEntityIdValue = remapped.Value;
            LayeredNavigationGraph.Active?.SetLinkOccupancy(GetLinkId(), remapped.Value != 0);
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

        bool consumed = _consumeItemCallback == null || _consumeItemCallback(installer, requiredLootId);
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

    private void RegisterDynamicNavLink()
    {
        LayeredNavigationGraph.Active?.RegisterDynamicConnectionLink(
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
}

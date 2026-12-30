using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Manages the lifecycle of a single enemy's active path on State Authority:
/// shared-solver queries, partial-path fallback for unreachable targets, tick-based repath cadence,
/// arrival detection, no-progress stuck detection, and invalidation when <see cref="PathfindingGrid.TopologyVersion"/> changes (e.g. doors).
/// Every search waits for its turn in the grid's <see cref="PathRequestScheduler"/>.
///
/// Resimulation safety: all timers, waypoint advances, and progress checks are keyed to
/// Fusion's <c>Runner.Tick</c> rather than frame time.
/// </summary>
[DisallowMultipleComponent]
public sealed class EnemyPathfindingNavigator : MonoBehaviour
{
    [SerializeField]
    private PathfindingGridConfig _config;

    [Header("Navigation Cadence")]
    [Tooltip("How often to recalculate the path, in seconds.")]
    [SerializeField, Min(0.05f)]
    private float _repathIntervalSeconds = 0.5f;

    [Tooltip("Distance from the current waypoint at which the agent advances to the next.")]
    [SerializeField, Min(0.05f)]
    private float _waypointReachRadius = 0.3f;

    [Tooltip("A goal that jumps farther than this between two queries is a new destination and drops the current path.")]
    [SerializeField, Min(0.1f)]
    private float _targetMovedThreshold = 1.5f;

    [Header("Stuck Detection & Logging")]
    [Tooltip("Seconds without meaningful progress before reporting IsStuck so callers can discard the destination.")]
    [SerializeField, Min(0.25f)]
    private float _stuckTimeoutSeconds = 2.0f;

    [Tooltip("Minimum displacement in world units required to reset the stuck progress timer.")]
    [SerializeField, Min(0.05f)]
    private float _stuckMinProgressDistance = 0.25f;

    [Tooltip("Minimum seconds between iteration-limit warning logs for this navigator.")]
    [SerializeField, Min(0.5f)]
    private float _warningCooldownSeconds = 5.0f;

    [Header("Path Smoothing")]
    [Tooltip("If true, applies CircleCast path smoothing to remove grid zig-zag.")]
    [SerializeField]
    private bool _enablePathSmoothing = false;

    private AStarPathSolver _solver;
    private PathfindingGrid _grid;
    private EntityElevationNetworkController _elevationController;

    private readonly List<Vector2> _waypointBuffer = new List<Vector2>(32);
    private readonly List<LayeredNodeCoord> _layeredPathBuffer = new List<LayeredNodeCoord>(64);
    private ElevationBand _lastKnownTargetBand = ElevationBand.Base;
    private int _waypointCount;
    private int _waypointIndex;

    private bool _hasValidPath;
    private bool _hasAttemptedPath;
    private bool _forceRepathOnNextQuery;
    private bool _isRouteCut;
    private bool _hasReachedDestination;
    private bool _isStuck;
    private bool _lastSearchHitIterationLimit;
    private AStarPathStatus _lastPathStatus;

    private int _lastRepathTick = int.MinValue;
    private int _lastWaypointAdvanceTick = int.MinValue;
    private int _lastWarningTick = int.MinValue;
    private int _observedTopologyVersion = -1;

    private uint _requestKey;
    private Vector2 _lastQueriedTargetPosition;
    private Vector2 _lastKnownTargetPosition;
    private Vector2 _progressAnchorPosition;
    private int _progressAnchorTick = int.MinValue;
    private int _lastProgressEvalTick = int.MinValue;

    private NetworkRunner _runner;

    /// <summary>True when a valid complete or partial path is cached with remaining waypoints.</summary>
    public bool HasValidPath => _hasValidPath && _waypointCount > 0;

    /// <summary>True when the agent reached the final waypoint of a complete path.</summary>
    public bool HasReachedDestination => _hasReachedDestination;

    /// <summary>True when the active path is a partial fallback toward the closest reachable node.</summary>
    public bool IsPathPartial => _lastPathStatus == AStarPathStatus.Partial;

    /// <summary>True when no meaningful progress has been made for the configured stuck timeout.</summary>
    public bool IsStuck => _isStuck;

    /// <summary>True when the most recent A* search hit the iteration limit.</summary>
    public bool LastSearchHitIterationLimit => _lastSearchHitIterationLimit;

    /// <summary>Active scene pathfinding grid discovered during initialization.</summary>
    public PathfindingGrid Grid => _grid;

    /// <summary>
    /// Initializes the navigator after the network object spawns.
    /// Infers authority from the attached <see cref="NetworkObject"/> when available.
    /// </summary>
    public void Initialize(NetworkRunner runner)
    {
        NetworkObject netObj = GetComponent<NetworkObject>();
        bool hasAuthority = netObj != null && netObj.IsValid
            ? netObj.HasStateAuthority
            : runner == null || runner.IsServer;
        uint? seed = netObj != null && netObj.IsValid ? netObj.Id.Raw : (uint?)null;
        Initialize(runner, hasAuthority, seed);
    }

    /// <summary>
    /// Explicit authority and request-key initialization for runtime and deterministic EditMode tests.
    /// </summary>
    public void Initialize(NetworkRunner runner, bool hasStateAuthority, uint? requestKeyOverride = null)
    {
        _runner = runner;
        _grid = UnityEngine.Object.FindFirstObjectByType<PathfindingGrid>();
        _elevationController = GetComponent<EntityElevationNetworkController>();

        if (_config == null)
        {
            Debug.LogError(
                $"{nameof(EnemyPathfindingNavigator)} on '{name}' has no " +
                $"{nameof(PathfindingGridConfig)} assigned.",
                this);
            return;
        }

        if (_grid == null)
        {
            if (hasStateAuthority && runner != null)
            {
                Debug.LogWarning(
                    $"{nameof(EnemyPathfindingNavigator)} on '{name}': no " +
                    $"{nameof(PathfindingGrid)} found in the scene. Pathfinding will not be available.",
                    this);
            }
            return;
        }

        ResetState();

        _requestKey = requestKeyOverride ?? ResolveNetworkObjectSeed();
    }

    /// <summary>
    /// Returns the normalized direction toward the next waypoint for <paramref name="targetPos"/>.
    /// Respects repath cadence even when unreachable, falls back to the closest reachable point,
    /// drops the path on map topology changes, and tracks arrival and stuck status.
    /// </summary>
    public Vector2 GetDirectionToTarget(
        Vector2 currentPos,
        Vector2 targetPos,
        int currentTick,
        PathRequestActivity activity = PathRequestActivity.Routine)
        => GetDirectionToTarget(currentPos, targetPos, currentTick, null, null, activity);

    /// <summary>
    /// Elevation-aware overload that uses <see cref="LayeredNavigationGraph"/> and <see cref="LayeredAStarSolver"/>
    /// whenever the agent and target are on different cotas and the agent's vertical capabilities permit traversal.
    /// </summary>
    public Vector2 GetDirectionToTarget(
        Vector2 currentPos,
        Vector2 targetPos,
        int currentTick,
        ElevationBand? targetBandOverride,
        EnemyVerticalCapabilities? capabilitiesOverride,
        PathRequestActivity activity = PathRequestActivity.Routine)
    {
        if (_grid == null || !_grid.IsBuilt)
        {
            return Vector2.zero;
        }

        if (_solver == null)
        {
            _solver = _grid.SharedSolver ?? new AStarPathSolver(_grid.Width, _grid.Height, _config);
        }

        ElevationBand agentBand = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
        ElevationBand resolvedTargetBand = targetBandOverride ?? agentBand;
        bool targetBandChanged = _hasAttemptedPath && resolvedTargetBand != _lastKnownTargetBand;

        // A walking target never jumps: this is another destination, and neither the path nor the arrival belong to it.
        if (_hasAttemptedPath && IsFartherThanThreshold(targetPos, _lastQueriedTargetPosition)) InvalidatePath();
        _lastQueriedTargetPosition = targetPos;

        bool topologyInvalidated = CheckTopologyInvalidation(currentPos);
        bool isPathUnusable = !_hasAttemptedPath || _forceRepathOnNextQuery || topologyInvalidated;
        if (isPathUnusable || targetBandChanged || ShouldRepath(currentTick))
        {
            bool isRouteCut = _isRouteCut || topologyInvalidated || targetBandChanged;
            if (_grid.RequestScheduler.TryAcquire(
                this, _requestKey, activity, isRouteCut, Vector2.SqrMagnitude(targetPos - currentPos), currentTick))
            {
                RequestPath(currentPos, targetPos, currentTick, resolvedTargetBand, capabilitiesOverride);
            }
            else if (isPathUnusable)
            {
                // The old path may cross a closed door or a broken floor, so wait in place. Waiting is not being stuck.
                PauseProgressTracking(currentTick);
                return Vector2.zero;
            }
        }

        // The target walked away from the point that this path leads to.
        bool hasGoalDrifted = IsFartherThanThreshold(targetPos, _lastKnownTargetPosition);
        if (hasGoalDrifted) _hasReachedDestination = false;

        if (_hasReachedDestination)
        {
            return Vector2.zero;
        }

        if (!_hasValidPath || _waypointCount == 0)
        {
            UpdateProgressTracking(currentPos, currentTick);
            return hasGoalDrifted ? SteerToDriftedGoal(currentPos, targetPos, agentBand, resolvedTargetBand) : Vector2.zero;
        }

        // Advance waypoints (including the final waypoint!) at most once per simulation tick.
        if (currentTick != _lastWaypointAdvanceTick)
        {
            float reachSqr = _waypointReachRadius * _waypointReachRadius;

            // If the agent is already within reach of the final waypoint (e.g., pushed past intermediate
            // nodes by knockback), mark arrival directly instead of walking backwards to earlier nodes.
            if (_lastPathStatus == AStarPathStatus.Complete &&
                Vector2.SqrMagnitude(_waypointBuffer[_waypointCount - 1] - currentPos) < reachSqr)
            {
                _waypointIndex = _waypointCount;
                _lastWaypointAdvanceTick = currentTick;
            }
            else
            {
                bool advanced = false;

                while (_waypointIndex < _waypointCount &&
                       Vector2.SqrMagnitude(_waypointBuffer[_waypointIndex] - currentPos) < reachSqr)
                {
                    _waypointIndex++;
                    advanced = true;
                }

                if (advanced)
                {
                    _lastWaypointAdvanceTick = currentTick;
                }
            }
        }

        if (_waypointIndex >= _waypointCount)
        {
            _hasValidPath = false;
            _hasReachedDestination = _lastPathStatus == AStarPathStatus.Complete && !hasGoalDrifted;
            if (_hasReachedDestination)
            {
                _isStuck = false;
            }
            else
            {
                // Reached the end of a partial fallback path: evaluate stuck progress so callers can recover.
                UpdateProgressTracking(currentPos, currentTick);
            }
            return hasGoalDrifted ? SteerToDriftedGoal(currentPos, targetPos, agentBand, resolvedTargetBand) : Vector2.zero;
        }

        UpdateProgressTracking(currentPos, currentTick);

        Vector2 direction = _waypointBuffer[_waypointIndex] - currentPos;
        if (direction.sqrMagnitude < 0.0001f)
        {
            return Vector2.zero;
        }

        return direction.normalized;
    }

    /// <summary>
    /// Immediately invalidates the current path, arrival flag, and stuck timer so the next
    /// query requests a fresh path to the new destination.
    /// </summary>
    /// <param name="isRouteCut">True when the map changed under the enemy, which puts its request first.</param>
    public void InvalidatePath(bool isRouteCut = false)
    {
        _isRouteCut |= isRouteCut;
        _hasValidPath = false;
        _waypointCount = 0;
        _waypointIndex = 0;
        _hasReachedDestination = false;
        _isStuck = false;
        _lastSearchHitIterationLimit = false;
        _lastPathStatus = AStarPathStatus.NoPath;
        _forceRepathOnNextQuery = true;
        _progressAnchorTick = int.MinValue;
        _lastProgressEvalTick = int.MinValue;
    }

    /// <summary>
    /// Resets only the stuck-progress window without dropping the cached path.
    /// </summary>
    public void ResetProgressTracking()
    {
        _isStuck = false;
        _progressAnchorTick = int.MinValue;
        _lastProgressEvalTick = int.MinValue;
    }

    private uint ResolveNetworkObjectSeed()
    {
        NetworkObject networkObject = GetComponent<NetworkObject>();
        return networkObject != null && networkObject.IsValid ? networkObject.Id.Raw : 0u;
    }

    private float SimulationDeltaTime => _runner != null && _runner.DeltaTime > 0f ? _runner.DeltaTime : 0.02f;

    private int RepathIntervalTicks => Mathf.Max(1, Mathf.CeilToInt(_repathIntervalSeconds / SimulationDeltaTime));

    private int StuckTimeoutTicks => Mathf.Max(1, Mathf.CeilToInt(_stuckTimeoutSeconds / SimulationDeltaTime));

    private int WarningCooldownTicks => Mathf.Max(1, Mathf.CeilToInt(_warningCooldownSeconds / SimulationDeltaTime));

    private bool CheckTopologyInvalidation(Vector2 currentPos)
    {
        int currentVersion = _grid.TopologyVersion;
        if (_observedTopologyVersion < 0)
        {
            _observedTopologyVersion = currentVersion;
            return false;
        }

        if (currentVersion == _observedTopologyVersion)
        {
            return false;
        }

        // If we had no complete path (NoPath or Partial), a newly opened door might unlock a path.
        if (!_hasValidPath || _lastPathStatus != AStarPathStatus.Complete || _waypointCount == 0)
        {
            return true;
        }

        int startIdx = Mathf.Clamp(_waypointIndex, 0, _waypointCount - 1);
        if (_grid.HasTopologyChangedNearSegment(_observedTopologyVersion, currentPos, _waypointBuffer[startIdx]))
        {
            return true;
        }

        for (int i = startIdx; i < _waypointCount - 1; i++)
        {
            if (_grid.HasTopologyChangedNearSegment(_observedTopologyVersion, _waypointBuffer[i], _waypointBuffer[i + 1]))
            {
                return true;
            }
        }

        // Topology changed elsewhere on the map; keep our unaffected cached path.
        _observedTopologyVersion = currentVersion;
        return false;
    }

    private bool ShouldRepath(int currentTick)
    {
        return _lastRepathTick == int.MinValue || (currentTick - _lastRepathTick) >= RepathIntervalTicks;
    }

    private bool IsFartherThanThreshold(Vector2 a, Vector2 b)
        => Vector2.SqrMagnitude(a - b) > _targetMovedThreshold * _targetMovedThreshold;

    /// <summary>
    /// The path ended and the target walked on. Until the cadence allows a new search, follow it in a straight line when the grid
    /// allows it, so a close chase does not stop.
    /// </summary>
    private Vector2 SteerToDriftedGoal(Vector2 currentPos, Vector2 targetPos, ElevationBand agentBand, ElevationBand targetBand)
        => _lastPathStatus == AStarPathStatus.Complete && agentBand == targetBand && _grid.IsWalkableLine(currentPos, targetPos, agentBand)
            ? (targetPos - currentPos).normalized
            : Vector2.zero;

    private void PauseProgressTracking(int currentTick)
    {
        if (_progressAnchorTick == int.MinValue || currentTick <= _lastProgressEvalTick) return;
        _progressAnchorTick += currentTick - _lastProgressEvalTick;
        _lastProgressEvalTick = currentTick;
    }

    private void RequestPath(
        Vector2 currentPos,
        Vector2 targetPos,
        int currentTick,
        ElevationBand targetBand,
        EnemyVerticalCapabilities? capabilitiesOverride)
    {
        _hasAttemptedPath = true;
        _forceRepathOnNextQuery = false;
        _isRouteCut = false;
        _lastRepathTick = currentTick;
        _lastKnownTargetPosition = targetPos;
        _lastKnownTargetBand = targetBand;
        _observedTopologyVersion = _grid.TopologyVersion;

        ElevationBand agentBand = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
        byte agentFloor = _elevationController != null ? _elevationController.FloorIndex : (byte)0;

        AStarPathStatus status;
        LayeredNavigationGraph layeredGraph = _grid.LayeredGraph;
        EnemyVerticalCapabilities caps = capabilitiesOverride ?? EnemyVerticalCapabilities.TerrestrialStandard;

        // Cross-cota pursuit / navigation via LayeredNavigationGraph (Doc 24 §9, CA-09, TASK-359),
        // or same-cota aerial navigation over openings/broken floors (GD-28 §7, US-107).
        if (layeredGraph != null && (agentBand != targetBand || caps.CanFlyOverOpenings))
        {
            _waypointBuffer.Clear();
            bool hasStart = caps.CanFlyOverOpenings
                ? TryGetNearestTraversableLayeredNode(layeredGraph, currentPos, agentBand, in caps, out int sx, out int sy)
                : _grid.TryGetNearestWalkableNode(currentPos, agentBand, out sx, out sy);
            bool hasGoal = caps.CanFlyOverOpenings
                ? TryGetNearestTraversableLayeredNode(layeredGraph, targetPos, targetBand, in caps, out int gx, out int gy)
                : _grid.TryGetNearestWalkableNode(targetPos, targetBand, out gx, out gy);
            int maxIterations = _config != null ? Mathf.Max(64, _config.MaxPathIterations) : 2048;
            if (hasStart && hasGoal)
            {
                var startCoord = new LayeredNodeCoord(agentFloor, agentBand, sx, sy);
                var goalCoord = new LayeredNodeCoord(agentFloor, targetBand, gx, gy);
                if (_grid.SharedLayeredSolver.TryFindPath(layeredGraph, in startCoord, in goalCoord, in caps, _layeredPathBuffer, maxIterations) &&
                    _layeredPathBuffer.Count > 0)
                {
                    for (int i = 0; i < _layeredPathBuffer.Count; i++)
                    {
                        LayeredNodeCoord node = _layeredPathBuffer[i];
                        _waypointBuffer.Add(layeredGraph.GetWorldPosition(node.X, node.Y));
                    }
                    status = AStarPathStatus.Complete;
                    _lastSearchHitIterationLimit = false;
                }
                else
                {
                    status = AStarPathStatus.NoPath;
                    _lastSearchHitIterationLimit = false;
                }
            }
            else
            {
                status = AStarPathStatus.NoPath;
                _lastSearchHitIterationLimit = false;
            }

            // When no cross-cota path exists, fall back to a same-cota partial approach so enemies advance
            // toward the edge/target instead of freezing in place (TASK-359).
            if (status == AStarPathStatus.NoPath)
            {
                _grid.RequestScheduler.Charge(1, currentTick);
                status = _solver.FindPathWithStatus(
                    _grid,
                    currentPos,
                    targetPos,
                    _enablePathSmoothing,
                    _config != null ? _config.PathSmoothingRadius : 0.4f,
                    _waypointBuffer,
                    allowPartialPath: true,
                    logIterationWarning: false,
                    elevationBand: agentBand,
                    floorIndex: agentFloor);
                _lastSearchHitIterationLimit = _solver.LastSearchHitIterationLimit;
                if (status == AStarPathStatus.Complete)
                {
                    status = AStarPathStatus.Partial;
                }
            }
        }
        else
        {
            status = _solver.FindPathWithStatus(
                _grid,
                currentPos,
                targetPos,
                _enablePathSmoothing,
                _config.PathSmoothingRadius,
                _waypointBuffer,
                allowPartialPath: true,
                logIterationWarning: false,
                elevationBand: agentBand,
                floorIndex: agentFloor);
            _lastSearchHitIterationLimit = _solver.LastSearchHitIterationLimit;

            if (_lastSearchHitIterationLimit &&
                (_lastWarningTick == int.MinValue || (currentTick - _lastWarningTick) >= WarningCooldownTicks))
            {
                _lastWarningTick = currentTick;
                Debug.LogWarning(
                    $"[{nameof(EnemyPathfindingNavigator)}] '{name}' path search hit {_config.MaxPathIterations} iterations " +
                    $"(start={currentPos}, end={targetPos}, status={status}).",
                    this);
            }
        }

        _lastPathStatus = status;

        if (status != AStarPathStatus.NoPath && _waypointBuffer.Count > 0)
        {
            _waypointCount = _waypointBuffer.Count;
            _waypointIndex = 0;
            _hasValidPath = true;
            _hasReachedDestination = false;

            // Skip starting node if we are already standing right on it (when further waypoints exist).
            float reachSqr = _waypointReachRadius * _waypointReachRadius;
            if (_waypointCount > 1 && Vector2.SqrMagnitude(_waypointBuffer[0] - currentPos) < reachSqr)
            {
                _waypointIndex = 1;
            }
        }
        else
        {
            _hasValidPath = false;
            _waypointCount = 0;
            _waypointIndex = 0;
            _hasReachedDestination = false;
        }
    }

    private void UpdateProgressTracking(Vector2 currentPos, int currentTick)
    {
        if (_progressAnchorTick == int.MinValue)
        {
            _progressAnchorPosition = currentPos;
            _progressAnchorTick = currentTick;
            _lastProgressEvalTick = currentTick;
            _isStuck = false;
            return;
        }

        // Resimulation guard: do not evaluate backwards or duplicate ticks.
        if (currentTick <= _lastProgressEvalTick)
        {
            return;
        }

        _lastProgressEvalTick = currentTick;

        float minProgressSqr = _stuckMinProgressDistance * _stuckMinProgressDistance;
        if (Vector2.SqrMagnitude(currentPos - _progressAnchorPosition) >= minProgressSqr)
        {
            _progressAnchorPosition = currentPos;
            _progressAnchorTick = currentTick;
            _isStuck = false;
            return;
        }

        if ((currentTick - _progressAnchorTick) >= StuckTimeoutTicks)
        {
            _isStuck = true;
        }
    }

    private static bool TryGetNearestTraversableLayeredNode(
        LayeredNavigationGraph graph,
        Vector2 worldPos,
        ElevationBand band,
        in EnemyVerticalCapabilities caps,
        out int x,
        out int y)
    {
        x = 0;
        y = 0;
        if (graph == null)
        {
            return false;
        }

        graph.TryWorldToCell(worldPos, out int cx, out int cy);
        cx = Mathf.Clamp(cx, 0, graph.Width - 1);
        cy = Mathf.Clamp(cy, 0, graph.Height - 1);
        if (graph.IsTraversable(band, cx, cy, in caps))
        {
            x = cx;
            y = cy;
            return true;
        }

        int maxRadius = Mathf.Max(graph.Width, graph.Height);
        for (int r = 1; r <= maxRadius; r++)
        {
            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Mathf.Abs(dx) != r && Mathf.Abs(dy) != r) continue;
                    int nx = cx + dx;
                    int ny = cy + dy;
                    if (!graph.IsInBounds(nx, ny)) continue;
                    if (graph.IsTraversable(band, nx, ny, in caps))
                    {
                        x = nx;
                        y = ny;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private void ResetState()
    {
        _waypointBuffer.Clear();
        _waypointCount = 0;
        _waypointIndex = 0;
        _hasValidPath = false;
        _hasAttemptedPath = false;
        _forceRepathOnNextQuery = false;
        _isRouteCut = false;
        _hasReachedDestination = false;
        _isStuck = false;
        _lastSearchHitIterationLimit = false;
        _lastPathStatus = AStarPathStatus.NoPath;
        _lastRepathTick = int.MinValue;
        _lastWaypointAdvanceTick = int.MinValue;
        _lastWarningTick = int.MinValue;
        _observedTopologyVersion = _grid != null ? _grid.TopologyVersion : -1;
        _lastQueriedTargetPosition = Vector2.zero;
        _lastKnownTargetPosition = Vector2.zero;
        _progressAnchorPosition = Vector2.zero;
        _progressAnchorTick = int.MinValue;
        _lastProgressEvalTick = int.MinValue;
    }

#if UNITY_EDITOR
    private void OnDrawGizmos()
    {
        if (_config != null)
        {
            Gizmos.color = new Color(1f, 0.5f, 0f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, _config.AgentRadius);
        }

        if (!_hasValidPath || _waypointCount == 0) return;

        Gizmos.color = _lastPathStatus == AStarPathStatus.Partial ? Color.magenta : Color.cyan;
        for (int i = 0; i < _waypointCount - 1; i++)
        {
            Gizmos.DrawLine(
                new Vector3(_waypointBuffer[i].x, _waypointBuffer[i].y, 0f),
                new Vector3(_waypointBuffer[i + 1].x, _waypointBuffer[i + 1].y, 0f));
        }

        if (_waypointIndex < _waypointCount)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawSphere(
                new Vector3(_waypointBuffer[_waypointIndex].x,
                    _waypointBuffer[_waypointIndex].y, 0f),
                0.15f);
        }

        Vector2 last = _waypointBuffer[_waypointCount - 1];
        Gizmos.color = Color.red;
        Gizmos.DrawSphere(new Vector3(last.x, last.y, 0f), 0.2f);
    }
#endif
}

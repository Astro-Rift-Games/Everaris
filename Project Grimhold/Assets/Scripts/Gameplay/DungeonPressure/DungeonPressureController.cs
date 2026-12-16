using Fusion;
using UnityEngine;

public enum DungeonPressureState : byte
{
    NotStarted = 0,
    Running = 1,
    Stopped = 2
}

[DisallowMultipleComponent]
public sealed class DungeonPressureController : NetworkBehaviour, IDungeonInstabilitySink
{
    [SerializeField]
    private DungeonPressureConfig _config;

    [Networked]
    private int ReplicatedRemainingTicks { get; set; }

    [Networked]
    private int ReplicatedCollapseRemainingTicks { get; set; }

    [Networked]
    public DungeonPressurePhase Phase { get; set; }

    [Networked]
    public DungeonPressureState State { get; set; }

    [Networked]
    public int CurrentInstability { get; set; }

    [Networked]
    private int ReplicatedPhaseElapsedTicks { get; set; }

    [Networked]
    private int ReplicatedTotalElapsedTicks { get; set; }

    private int _exactRemainingTicks;
    private int _exactCollapseRemainingTicks;
    private int _exactPhaseElapsedTicks;
    private int _exactTotalElapsedTicks;
    private int _ticksSinceLastSync;
    private bool _hasAuthoritativeClock;

    public int RemainingTicks
    {
        get => _hasAuthoritativeClock
            ? _exactRemainingTicks
            : (HasReadableState ? ReplicatedRemainingTicks : 0);
        set
        {
            _exactRemainingTicks = value;
            if (HasReadableState && HasStateAuthority)
            {
                _hasAuthoritativeClock = true;
                ReplicatedRemainingTicks = value;
                _ticksSinceLastSync = 0;
            }
        }
    }

    public int CollapseRemainingTicks
    {
        get => _hasAuthoritativeClock
            ? _exactCollapseRemainingTicks
            : (HasReadableState ? ReplicatedCollapseRemainingTicks : 0);
        set
        {
            _exactCollapseRemainingTicks = value;
            if (HasReadableState && HasStateAuthority)
            {
                _hasAuthoritativeClock = true;
                ReplicatedCollapseRemainingTicks = value;
                _ticksSinceLastSync = 0;
            }
        }
    }

    public int PhaseElapsedTicks
    {
        get => _hasAuthoritativeClock
            ? _exactPhaseElapsedTicks
            : (HasReadableState ? ReplicatedPhaseElapsedTicks : 0);
        set
        {
            _exactPhaseElapsedTicks = value;
            if (HasReadableState && HasStateAuthority)
            {
                _hasAuthoritativeClock = true;
                ReplicatedPhaseElapsedTicks = value;
                _ticksSinceLastSync = 0;
            }
        }
    }

    public int TotalElapsedTicks
    {
        get => _hasAuthoritativeClock
            ? _exactTotalElapsedTicks
            : (HasReadableState ? ReplicatedTotalElapsedTicks : 0);
        set
        {
            _exactTotalElapsedTicks = value;
            if (HasReadableState && HasStateAuthority)
            {
                _hasAuthoritativeClock = true;
                ReplicatedTotalElapsedTicks = value;
                _ticksSinceLastSync = 0;
            }
        }
    }

    private NetworkMatchController _matchController;
    private NetworkSpawnManager _spawnManager;
    private EntityRegistry _registry;
    private CollapseHazardDirector _hazardDirector;
    private bool _isSpawned;

    public bool IsSpawned => _isSpawned;
    public bool HasReadableState => _isSpawned && Object != null && Object.IsValid;

    public bool TryGetPhase(out DungeonPressurePhase phase)
    {
        if (HasReadableState)
        {
            try
            {
                phase = Phase;
                return true;
            }
            catch (System.InvalidOperationException)
            {
                phase = DungeonPressurePhase.Normal;
                return false;
            }
        }

        phase = DungeonPressurePhase.Normal;
        return false;
    }

    private void OnDestroy()
    {
        _isSpawned = false;
        _hasAuthoritativeClock = false;
    }

    public bool IsRunning => HasReadableState && State == DungeonPressureState.Running;
    
    public int RemainingSeconds => Runner != null && HasReadableState
        ? Mathf.CeilToInt((Phase == DungeonPressurePhase.Collapse ? CollapseRemainingTicks : RemainingTicks) * Runner.DeltaTime) 
        : 0;

    public int InstabilityThreshold => _config != null && HasReadableState ? _config.GetInstabilityThreshold(Phase) : int.MaxValue;
    public int MinIntervalSeconds => _config != null && HasReadableState ? _config.GetMinIntervalSeconds(Phase) : 0;
    public float InstabilityProgress => InstabilityThreshold > 0 && InstabilityThreshold < int.MaxValue && HasReadableState
        ? Mathf.Clamp01((float)CurrentInstability / InstabilityThreshold)
        : 0f;

    public override void Spawned()
    {
        _isSpawned = true;
        _matchController = GetComponent<NetworkMatchController>();
        _hazardDirector = GetComponent<CollapseHazardDirector>();
        _spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        _registry = Runner.GetComponent<EntityRegistry>();
        _registry?.TryRegisterDungeonInstabilitySink(this);

        if (HasStateAuthority)
        {
            if (_spawnManager != null && _spawnManager.ShouldInitializeMatchPhase)
            {
                State = DungeonPressureState.NotStarted;
                Phase = DungeonPressurePhase.Normal;
                CurrentInstability = 0;
                _exactPhaseElapsedTicks = 0;
                _exactTotalElapsedTicks = 0;
                
                if (_config == null)
                {
                    Debug.LogError("[DungeonPressureController] _config is NULL! Timer will not start.");
                    State = DungeonPressureState.Stopped;
                    _exactRemainingTicks = 0;
                    _exactCollapseRemainingTicks = 0;
                }
                else if (!_config.Validate(out string error))
                {
                    Debug.LogError($"[DungeonPressureController] Config is invalid! Timer will not start. Reason: {error}");
                    State = DungeonPressureState.Stopped;
                    _exactRemainingTicks = 0;
                    _exactCollapseRemainingTicks = 0;
                }
                else
                {
                    _exactRemainingTicks = Mathf.CeilToInt(_config.TotalDurationSeconds / Runner.DeltaTime);
                    _exactCollapseRemainingTicks = Mathf.CeilToInt(_config.CollapseDurationSeconds / Runner.DeltaTime);
                    Debug.Log($"[DungeonPressureController] Initialized RemainingTicks to {_exactRemainingTicks} and CollapseRemainingTicks to {_exactCollapseRemainingTicks}");
                }

                _hasAuthoritativeClock = true;
                SyncReplicatedClock();
            }
            else
            {
                _exactRemainingTicks = ReplicatedRemainingTicks;
                _exactCollapseRemainingTicks = ReplicatedCollapseRemainingTicks;
                _exactPhaseElapsedTicks = ReplicatedPhaseElapsedTicks;
                _exactTotalElapsedTicks = ReplicatedTotalElapsedTicks;
                _ticksSinceLastSync = 0;
                _hasAuthoritativeClock = true;
            }
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _isSpawned = false;
        _hasAuthoritativeClock = false;
        if (_registry != null)
        {
            _registry.TryUnregisterDungeonInstabilitySink(this);
            _registry = null;
        }
    }

    public bool TryRecordEnemyDefeat(CreatureTier tier, Spawning.EnemyPopulationOrigin origin)
    {
        if (!HasStateAuthority || State != DungeonPressureState.Running || Phase == DungeonPressurePhase.Collapse || _config == null)
        {
            return false;
        }

        int points = _config.GetEnemyPoints(tier, origin);
        if (points <= 0) return false;

        AddInstability(points);
        return true;
    }

    public bool TryRecordTreasureFirstAcquisition(string treasureFamily)
    {
        if (!HasStateAuthority || State != DungeonPressureState.Running || Phase == DungeonPressurePhase.Collapse || _config == null)
        {
            return false;
        }

        int points = _config.GetTreasurePoints(treasureFamily);
        if (points <= 0) return false;

        AddInstability(points);
        return true;
    }

    private void AddInstability(int points)
    {
        int threshold = _config.GetInstabilityThreshold(Phase);
        int newInstability = CurrentInstability + points;
        CurrentInstability = Mathf.Min(newInstability, threshold);
        Debug.Log($"[DungeonPressureController] Added {points} instability points. CurrentInstability: {CurrentInstability}/{threshold} in phase {Phase}.");
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || _matchController == null || _spawnManager == null)
        {
            return;
        }

        if (_spawnManager.IsHostMigrationRecoveryInProgress)
        {
            return;
        }

        if (_config == null || State == DungeonPressureState.Stopped)
        {
            return;
        }

        var state = State;
        var phase = Phase;
        var remainingTicks = _exactRemainingTicks;
        var collapseRemainingTicks = _exactCollapseRemainingTicks;
        var currentInstability = CurrentInstability;
        var phaseElapsedTicks = _exactPhaseElapsedTicks;
        var totalElapsedTicks = _exactTotalElapsedTicks;
        bool editorTimeSkipped = false;
        
        bool isInProgress = _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;
        bool isClosingOrFinished = _matchController.Phase == NetworkMatchController.MatchPhase.Closing || 
                                   _matchController.Phase == NetworkMatchController.MatchPhase.Finished;

#if UNITY_EDITOR
        if (_forceStartRequested)
        {
            _forceStartRequested = false;
            if (state == DungeonPressureState.NotStarted)
            {
                state = DungeonPressureState.Running;
                Debug.Log("[DungeonPressureController] Force started RUNNING via debug request.");
            }
        }

        if (_advancePhaseRequested)
        {
            _advancePhaseRequested = false;
            AdvancePhaseInternal();
            phase = Phase;
            state = State;
            remainingTicks = _exactRemainingTicks;
            collapseRemainingTicks = _exactCollapseRemainingTicks;
            currentInstability = CurrentInstability;
            phaseElapsedTicks = _exactPhaseElapsedTicks;
            totalElapsedTicks = _exactTotalElapsedTicks;
            editorTimeSkipped = true;
        }

        if (EditorTimeMultiplier > 1f && state == DungeonPressureState.Running)
        {
            _editorAccumulatedExtraTime += (EditorTimeMultiplier - 1f) * Runner.DeltaTime;
            int ticksToDeduct = Mathf.FloorToInt(_editorAccumulatedExtraTime / Runner.DeltaTime);
            if (ticksToDeduct > 0)
            {
                editorTimeSkipped = true;
                if (phase == DungeonPressurePhase.Collapse)
                {
                    collapseRemainingTicks -= ticksToDeduct;
                    if (collapseRemainingTicks < 0) collapseRemainingTicks = 0;
                }
                else
                {
                    remainingTicks -= ticksToDeduct;
                    if (remainingTicks < 0) remainingTicks = 0;
                }
                _editorAccumulatedExtraTime -= ticksToDeduct * Runner.DeltaTime;
            }
        }
#endif

        DungeonPressureClock.Step(
            ref remainingTicks,
            ref collapseRemainingTicks,
            ref state,
            ref phase,
            ref currentInstability,
            ref phaseElapsedTicks,
            ref totalElapsedTicks,
            isInProgress,
            isClosingOrFinished,
            _config.ReinforcementsThresholdSeconds,
            _config.CriticalPressureThresholdSeconds,
            _config.CollapseDurationSeconds,
            _config.TotalDurationSeconds,
            _config.GetInstabilityThreshold(phase),
            _config.GetMinIntervalSeconds(phase),
            _config.MinCollapseStartElapsedSeconds,
            Runner.DeltaTime);

        bool shouldTriggerAbsoluteClosure = State == DungeonPressureState.Running &&
                                             state == DungeonPressureState.Stopped &&
                                             phase == DungeonPressurePhase.Collapse;

        bool stateChanged = State != state;
        bool phaseChanged = Phase != phase;
        bool instabilityChanged = CurrentInstability != currentInstability;

        if (stateChanged)
        {
            State = state;
            if (state == DungeonPressureState.Running)
            {
                Debug.Log($"[DungeonPressureController] State changed to RUNNING.");
            }
            else if (state == DungeonPressureState.Stopped)
            {
                Debug.Log($"[DungeonPressureController] State changed to STOPPED.");
            }
        }
        
        if (phaseChanged)
        {
            Phase = phase;
            Debug.Log($"[DungeonPressureController] Phase changed to {phase}.");
        }

        if (instabilityChanged)
        {
            CurrentInstability = currentInstability;
        }

        bool ticksChanged = remainingTicks != _exactRemainingTicks ||
                            collapseRemainingTicks != _exactCollapseRemainingTicks ||
                            phaseElapsedTicks != _exactPhaseElapsedTicks ||
                            totalElapsedTicks != _exactTotalElapsedTicks;

        _exactRemainingTicks = remainingTicks;
        _exactCollapseRemainingTicks = collapseRemainingTicks;
        _exactPhaseElapsedTicks = phaseElapsedTicks;
        _exactTotalElapsedTicks = totalElapsedTicks;
        if (ticksChanged)
        {
            _ticksSinceLastSync++;
        }

        int syncIntervalTicks = DungeonPressureClockSyncPolicy.ResolveSyncIntervalTicks(Runner.DeltaTime);
        if (DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(
                _ticksSinceLastSync,
                syncIntervalTicks,
                stateChanged,
                phaseChanged,
                instabilityChanged,
                editorTimeSkipped,
                shouldTriggerAbsoluteClosure))
        {
            SyncReplicatedClock();
        }

        if (shouldTriggerAbsoluteClosure)
        {
            Debug.Log("[DungeonPressureController] Absolute collapse deadline reached. Closing collapse hazards and defeating remaining raiding participants.");
            _hazardDirector?.HandleAbsoluteClosure();
            _spawnManager.DefeatRemainingRaidingParticipantsForAbsoluteClosure();
        }
    }

    private void SyncReplicatedClock()
    {
        ReplicatedRemainingTicks = _exactRemainingTicks;
        ReplicatedCollapseRemainingTicks = _exactCollapseRemainingTicks;
        ReplicatedPhaseElapsedTicks = _exactPhaseElapsedTicks;
        ReplicatedTotalElapsedTicks = _exactTotalElapsedTicks;
        _ticksSinceLastSync = 0;
    }

#if UNITY_EDITOR
    [HideInInspector]
    public float EditorTimeMultiplier = 1f;
    private float _editorAccumulatedExtraTime;
    private bool _advancePhaseRequested;
    private bool _forceStartRequested;

    public void AdvancePhase()
    {
        _advancePhaseRequested = true;
    }

    public void ForceStartTimer()
    {
        _forceStartRequested = true;
    }

    public void ForceAddInstability(int points)
    {
        if (HasStateAuthority && State == DungeonPressureState.Running)
        {
            AddInstability(points);
        }
    }

    private void AdvancePhaseInternal()
    {
        if (!HasStateAuthority || State == DungeonPressureState.Stopped || _config == null) return;
        
        if (State == DungeonPressureState.NotStarted)
        {
            State = DungeonPressureState.Running;
            Debug.Log("[DungeonPressureController] Force started RUNNING state via AdvancePhase.");
        }

        CurrentInstability = 0;
        _exactPhaseElapsedTicks = 0;

        if (Phase == DungeonPressurePhase.Normal)
        {
            Phase = DungeonPressurePhase.Reinforcements;
            _exactRemainingTicks = Mathf.CeilToInt(_config.ReinforcementsThresholdSeconds / Runner.DeltaTime);
            Debug.Log($"[DungeonPressureController] Advanced phase to {Phase}. RemainingTicks: {_exactRemainingTicks}");
        }
        else if (Phase == DungeonPressurePhase.Reinforcements)
        {
            Phase = DungeonPressurePhase.CriticalPressure;
            _exactRemainingTicks = Mathf.CeilToInt(_config.CriticalPressureThresholdSeconds / Runner.DeltaTime);
            Debug.Log($"[DungeonPressureController] Advanced phase to {Phase}. RemainingTicks: {_exactRemainingTicks}");
        }
        else if (Phase == DungeonPressurePhase.CriticalPressure)
        {
            Phase = DungeonPressurePhase.Collapse;
            _exactRemainingTicks = 0;
            int totalClosureTicks = Mathf.CeilToInt((_config.TotalDurationSeconds + _config.CollapseDurationSeconds) / Runner.DeltaTime);
            _exactCollapseRemainingTicks = Mathf.Max(0, totalClosureTicks - _exactTotalElapsedTicks);
            Debug.Log($"[DungeonPressureController] Advanced phase to {Phase}. CollapseRemainingTicks: {_exactCollapseRemainingTicks}");
        }
        else if (Phase == DungeonPressurePhase.Collapse)
        {
            _exactCollapseRemainingTicks = 0;
            State = DungeonPressureState.Stopped;
            _hazardDirector?.HandleAbsoluteClosure();
            _spawnManager?.DefeatRemainingRaidingParticipantsForAbsoluteClosure();
            Debug.Log("[DungeonPressureController] Advanced phase past Collapse -> Absolute Closure executed.");
        }

        SyncReplicatedClock();
    }
#endif
}

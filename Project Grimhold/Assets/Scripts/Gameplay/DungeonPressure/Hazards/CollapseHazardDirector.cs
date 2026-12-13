using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Single State-Authority director for Collapse environmental hazards (Doc 20 §3-§6, §10-§12;
/// TASK-335, TASK-336, TASK-339). Co-located on NetworkMatchController with
/// <see cref="DungeonPressureController"/> so up to <see cref="MaxFloorRifts"/> floor rifts
/// replicate via a single delta-compressed Fusion NetworkArray without adding physics colliders
/// or altering dungeon navigation.
/// </summary>
[DisallowMultipleComponent]
// Runs after DungeonPressureController (default order 0) on the shared NetworkMatchController object: the controller's
// absolute closure (HandleAbsoluteClosure) must be visible to this tick's rockfall/rift/wave stepping (Doc 20 section 11).
[DefaultExecutionOrder(1)]
public sealed class CollapseHazardDirector : NetworkBehaviour, ICollapseRiftActivationSink
{
    public const int MaxFloorRifts = 256;

    [Header("Configuration")]
    [SerializeField] private CollapseHazardConfig _config;

    [Header("Dependencies (Optional Overrides)")]
    [SerializeField] private DungeonPressureController _pressureController;
    [SerializeField] private NetworkMatchController _matchController;

    [Networked, Capacity(MaxFloorRifts)]
    public NetworkArray<CollapseRiftNetState> FloorRifts => default;

    [Networked] public int FloorRiftCount { get; set; }
    [Networked] public int PlacementSeed { get; set; }
    [Networked] public DungeonPressurePhase LastAppliedPhase { get; set; }
    [Networked] public int WaveSequence { get; set; }
    [Networked] public NetworkBool WaveWarningActive { get; set; }
    [Networked] public int WaveWarningEndTick { get; set; }
    [Networked] public int NextWaveTick { get; set; }
    [Networked] public NetworkBool IsClosed { get; set; }

    // TASK-338: harmful Collapse rockfalls (State-Authority written; presentation and tests read via TryGetRockfallState).
    [Networked, Capacity(CollapseRockfallRules.MaxRockfalls)]
    public NetworkArray<CollapseRockfallNetState> Rockfalls => default;

    [Networked] public int RockfallSequence { get; set; }

    private readonly List<CollapseRiftPlacement> _floorPlacements = new();
    private readonly List<CollapseRiftPlacement> _wallPlacements = new();
    private readonly List<Vector2> _floorPositions = new();
    private readonly List<CollapseRiftNetState> _waveStatesScratch = new();
    private readonly List<int> _waveSelectedIndices = new();
    private readonly List<EntityId> _processedTargets = new();
    private readonly List<Vector2> _walkableFloorPositions = new();
    private readonly List<Vector2> _rockfallWallLandings = new();
    private readonly List<Vector2> _rockfallSanctuaryCenters = new();
    private readonly List<CollapseRockfallNetState> _rockfallActiveScratch = new();
    private readonly List<CollapseRockfallPlayer> _rockfallPlayers = new();
    private readonly List<CollapseRockfallSelection> _rockfallSelected = new();
    private readonly List<int> _rockfallPlayerOrder = new();
    private readonly EnvironmentalKnockbackProtectionTracker _envKnockbackProtection = new();

    private NetworkSpawnManager _spawnManager;
    private EntityRegistry _registry;
    private IDamageResolver _damageResolver;
    private Collider2D[] _colliderBuffer;
    private ContactFilter2D _contactFilter;
    private ICollapseSurfaceGrid _customGrid;
    private IReadOnlyList<CollapseRiftPlacement> _customFloorPlacements;
    private IReadOnlyList<CollapseRiftPlacement> _customWallPlacements;
    private ICollapseRockfallPlayerPositionSource _rockfallPlayerSource;
    private IReadOnlyList<Vector2> _customSanctuaryCenters;
    private float _rockfallSanctuaryRadius;
    private string _generatedRaidId = string.Empty;
    private bool _placementsBuilt;
    private bool _isSpawned;
    private bool _loggedInvalidConfig;

    public CollapseHazardConfig Config => _config;
    public bool IsSpawned => _isSpawned;
    public bool HasReadableState => _isSpawned && Object != null && Object.IsValid;
    public IReadOnlyList<CollapseRiftPlacement> FloorPlacements => _floorPlacements;
    public IReadOnlyList<CollapseRiftPlacement> WallPlacements => _wallPlacements;

    public void ConfigureForTests(
        CollapseHazardConfig config,
        IDamageResolver damageResolver = null,
        IReadOnlyList<CollapseRiftPlacement> customFloorPlacements = null,
        ICollapseSurfaceGrid customGrid = null,
        DungeonPressureController pressureController = null,
        NetworkMatchController matchController = null,
        IReadOnlyList<CollapseRiftPlacement> customWallPlacements = null,
        ICollapseRockfallPlayerPositionSource rockfallPlayerSource = null,
        IReadOnlyList<Vector2> sanctuaryExclusionCenters = null)
    {
        _config = config;
        _customSanctuaryCenters = sanctuaryExclusionCenters;
        _damageResolver = damageResolver;
        _customFloorPlacements = customFloorPlacements;
        _customWallPlacements = customWallPlacements;
        _rockfallPlayerSource = rockfallPlayerSource;
        _customGrid = customGrid;
        if (pressureController != null) _pressureController = pressureController;
        if (matchController != null) _matchController = matchController;
        _placementsBuilt = false;
        _loggedInvalidConfig = false;
        RebuildBufferFromConfig();

        if (HasReadableState && HasStateAuthority)
        {
            BuildPlacementsForCurrentRaid(initializeNetStates: true, immediate: true);
        }
    }

    public override void Spawned()
    {
        _isSpawned = true;
        ResolveDependencies();
        RebuildBufferFromConfig();

        _registry?.TryRegisterCollapseRiftActivationSink(this);

        bool isFreshStart = HasStateAuthority &&
            (_spawnManager == null || _spawnManager.ShouldInitializeMatchPhase) &&
            !HostMigrationRestoreUtility.IsRestoreSpawn(this);

        if (isFreshStart)
        {
            IsClosed = false;
            WaveSequence = 0;
            WaveWarningActive = false;
            WaveWarningEndTick = 0;
            NextWaveTick = 0;
            LastAppliedPhase = DungeonPressurePhase.Normal;
            FloorRiftCount = 0;
            PlacementSeed = 0;
            RockfallSequence = 0;
            for (int i = 0; i < CollapseRockfallRules.MaxRockfalls; i++)
            {
                Rockfalls.Set(i, default);
            }
            _envKnockbackProtection.Clear();
        }

        if (ValidateConfig())
        {
            BuildPlacementsForCurrentRaid(initializeNetStates: isFreshStart, immediate: !isFreshStart);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _isSpawned = false;
        if (_registry != null)
        {
            _registry.TryUnregisterCollapseRiftActivationSink(this);
            _registry = null;
        }
        _envKnockbackProtection.Clear();
    }

    private void OnDestroy()
    {
        _isSpawned = false;
    }

    public bool TryGetFloorRiftState(int index, out CollapseRiftNetState state)
    {
        state = default;
        if (!HasReadableState || index < 0 || index >= FloorRiftCount || index >= MaxFloorRifts)
        {
            return false;
        }

        try
        {
            state = FloorRifts[index];
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public bool TryGetRockfallState(int slot, out CollapseRockfallNetState state)
    {
        state = default;
        if (!HasReadableState || slot < 0 || slot >= CollapseRockfallRules.MaxRockfalls)
        {
            return false;
        }

        try
        {
            state = Rockfalls[slot];
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public bool TryGetWaveWarningState(out int sequence, out bool active, out int warningEndTick)
    {
        sequence = 0;
        active = false;
        warningEndTick = 0;
        if (!HasReadableState)
        {
            return false;
        }

        try
        {
            sequence = WaveSequence;
            active = WaveWarningActive;
            warningEndTick = WaveWarningEndTick;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Ensures local client placement list matches the authoritative <see cref="PlacementSeed"/>
    /// so presentation indices map 1:1 to <see cref="FloorRifts"/>.
    /// </summary>
    public void EnsureClientPlacementsSynced()
    {
        if (!HasReadableState || _config == null)
        {
            return;
        }

        string raidId = ReadRaidGenerationId();
        if (!_placementsBuilt || (!string.IsNullOrWhiteSpace(raidId) && raidId != _generatedRaidId))
        {
            BuildPlacementsForCurrentRaid(initializeNetStates: false, immediate: true);
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !ValidateConfig())
        {
            return;
        }

        if (_spawnManager != null && _spawnManager.IsHostMigrationRecoveryInProgress)
        {
            return;
        }

        EnsureAuthoritativePlacementsUpToDate();

        int currentTick = Runner.Tick.Raw;
        float dt = Runner.DeltaTime;

        // 1. Apply phase transitions from DungeonPressureController when not closed
        if (!IsClosed && _pressureController != null && _pressureController.TryGetPhase(out DungeonPressurePhase currentPhase))
        {
            if (currentPhase != LastAppliedPhase)
            {
                ApplyPhaseTransitionToAllRifts(currentPhase, currentTick, immediate: false);
                ScheduleNextWaveOnPhaseChange(currentPhase, currentTick, dt);
                LastAppliedPhase = currentPhase;
            }
        }

#if UNITY_EDITOR
        ProcessEditorDebugRequests(currentTick, dt);
#endif

        // 2. Mandatory pre-damage causal exposure reporting for all visible activatable rifts (Doc 19 §8)
        ReportHazardPresenceForAllActiveRifts();

        // 3. Global rupture waves (TASK-336): never run after closure or before CriticalPressure
        if (!IsClosed)
        {
            StepGlobalWaveScheduler(currentTick, dt);
        }

        // 4. Step every floor rift lifecycle and resolve single-shot eruption effects
        int eruptionTicks = SecondsToTicks(_config.EruptionDurationSeconds, dt);
        int cooldownTicks = SecondsToTicks(_config.CooldownDurationSeconds, dt);
        int count = Mathf.Min(FloorRiftCount, _floorPositions.Count);

        for (int i = 0; i < count; i++)
        {
            CollapseRiftNetState state = FloorRifts[i];
            CollapseRiftLifecycleRules.Step(
                ref state,
                currentTick,
                eruptionTicks,
                cooldownTicks,
                IsClosed,
                out _);

            if (state.Stage == CollapseRiftAuthoritativeStage.Erupting && !state.EffectApplied)
            {
                ResolveEruptionImpact(i, _floorPositions[i], currentTick, dt);
                state.EffectApplied = true;
            }

            FloorRifts.Set(i, state);
        }

        // 5. Step rockfall slots: Warning presence, single impact, linger end (TASK-338)
        StepRockfalls(currentTick, dt);
    }

    /// <summary>
    /// Authoritative activation of a single floor rift by index (used by tests, waves, and local triggers).
    /// Returns false if closed, harmless, or occupied.
    /// </summary>
    public bool TryActivateFloorRift(int riftIndex)
    {
        if (!HasStateAuthority || !HasReadableState || IsClosed || _config == null)
        {
            return false;
        }

        if (riftIndex < 0 || riftIndex >= FloorRiftCount || riftIndex >= MaxFloorRifts)
        {
            return false;
        }

        int telegraphTicks = SecondsToTicks(_config.TelegraphDurationSeconds, Runner.DeltaTime);
        CollapseRiftNetState state = FloorRifts[riftIndex];
        if (!CollapseRiftLifecycleRules.TryActivate(ref state, Runner.Tick.Raw, telegraphTicks, IsClosed))
        {
            return false;
        }

        FloorRifts.Set(riftIndex, state);
        return true;
    }

    /// <summary>
    /// Seam for compatible local abilities (e.g. Seismic Strike in TASK-337).
    /// Activates all activatable Dormant rifts within <paramref name="radius"/> of <paramref name="center"/>
    /// with full local telegraph warning, without triggering a global wave.
    /// </summary>
    public int TryActivateRiftsInRadius(Vector2 center, float radius)
    {
        if (!HasStateAuthority || !HasReadableState || IsClosed || _config == null || radius <= 0f)
        {
            return 0;
        }

        int telegraphTicks = SecondsToTicks(_config.TelegraphDurationSeconds, Runner.DeltaTime);
        int currentTick = Runner.Tick.Raw;
        int count = Mathf.Min(FloorRiftCount, _floorPositions.Count);
        int activated = 0;

        for (int i = 0; i < count; i++)
        {
            if (!CollapseRiftLifecycleRules.IsWithinActivationRadius(_floorPositions[i], center, radius))
            {
                continue;
            }

            CollapseRiftNetState state = FloorRifts[i];
            if (CollapseRiftLifecycleRules.TryActivate(ref state, currentTick, telegraphTicks, IsClosed))
            {
                FloorRifts.Set(i, state);
                activated++;
            }
        }

        return activated;
    }

    /// <summary>
    /// Deterministic absolute-closure cutoff (Doc 20 §11, TASK-339).
    /// Cancels waves and telegraphs, disables dormant/cooldown rifts, and allows already-erupting
    /// rifts to finish their single functional eruption before transitioning directly to Disabled.
    /// </summary>
    public void HandleAbsoluteClosure()
    {
        if (!HasStateAuthority || !HasReadableState || IsClosed)
        {
            return;
        }

        int currentTick = Runner.Tick.Raw;
        float dt = Runner.DeltaTime;
        IsClosed = true;
        WaveWarningActive = false;
        WaveWarningEndTick = currentTick;
        NextWaveTick = 0;

        int count = Mathf.Min(FloorRiftCount, _floorPositions.Count);
        int inFlightEruptions = 0;
        int cancelledTelegraphs = 0;
        int cancelledRockfalls = 0;

        for (int i = 0; i < count; i++)
        {
            CollapseRiftNetState state = FloorRifts[i];
            if (state.Stage == CollapseRiftAuthoritativeStage.Telegraph)
            {
                cancelledTelegraphs++;
            }
            else if (state.Stage == CollapseRiftAuthoritativeStage.Erupting)
            {
                inFlightEruptions++;
                // Ensure any eruption already in-flight at the closure tick applies its functional
                // effect deterministically before participants are defeated by closure if still unapplied.
                if (!state.EffectApplied && ValidateConfig())
                {
                    ResolveEruptionImpact(i, _floorPositions[i], currentTick, dt);
                    state.EffectApplied = true;
                }
            }

            CollapseRiftLifecycleRules.ApplyAbsoluteClosure(ref state, currentTick);
            FloorRifts.Set(i, state);
        }

        // Doc 20 §11 (TASK-338): pending rockfall warnings are cancelled without damage; landed impacts linger harmlessly.
        for (int i = 0; i < CollapseRockfallRules.MaxRockfalls; i++)
        {
            CollapseRockfallNetState rockfall = Rockfalls[i];
            if (rockfall.Stage != CollapseRockfallStage.Warning)
            {
                continue;
            }

            CollapseRockfallRules.ApplyAbsoluteClosure(ref rockfall);
            Rockfalls.Set(i, rockfall);
            cancelledRockfalls++;
        }

        Debug.Log($"[CollapseHazardDirector] Absolute closure applied at tick {currentTick}. InFlightEruptionsPreserved={inFlightEruptions}, TelegraphsCancelled={cancelledTelegraphs}, RockfallsCancelled={cancelledRockfalls}.");
    }

    private void StepGlobalWaveScheduler(int currentTick, float dt)
    {
        DungeonPressurePhase phase = LastAppliedPhase;
        if (!CollapseWaveScheduler.AreGlobalWavesEnabled(phase))
        {
            WaveWarningActive = false;
            NextWaveTick = 0;
            return;
        }

        if (WaveWarningActive)
        {
            if (currentTick >= WaveWarningEndTick)
            {
                WaveWarningActive = false;
                ExecuteGlobalWaveActivation(currentTick, dt);
                ScheduleNextWaveTick(phase, currentTick, dt);
            }
            return;
        }

        if (NextWaveTick <= 0)
        {
            ScheduleNextWaveTick(phase, currentTick, dt);
            return;
        }

        if (currentTick >= NextWaveTick)
        {
            BeginGlobalWaveWarning(currentTick, dt);
        }
    }

    private void BeginGlobalWaveWarning(int currentTick, float dt)
    {
        int warningTicks = SecondsToTicks(_config.GlobalWaveWarningSeconds, dt);
        WaveSequence++;
        WaveWarningActive = true;
        WaveWarningEndTick = currentTick + warningTicks;
        Debug.Log($"[CollapseHazardDirector] Global rupture wave #{WaveSequence} warning started (phase={LastAppliedPhase}, executes at tick {WaveWarningEndTick}).");
    }

    private void ExecuteGlobalWaveActivation(int currentTick, float dt)
    {
        int count = Mathf.Min(FloorRiftCount, _floorPositions.Count);
        _waveStatesScratch.Clear();
        for (int i = 0; i < count; i++)
        {
            _waveStatesScratch.Add(FloorRifts[i]);
        }

        CollapseWaveScheduler.SelectEligibleRiftIndicesForWave(
            _waveStatesScratch,
            _floorPositions,
            _config.MaxConcurrentActiveRifts,
            _config.MinSimultaneousRiftSpacing,
            _waveSelectedIndices);

        int telegraphTicks = SecondsToTicks(_config.TelegraphDurationSeconds, dt);
        int activatedCount = 0;
        for (int i = 0; i < _waveSelectedIndices.Count; i++)
        {
            int idx = _waveSelectedIndices[i];
            CollapseRiftNetState state = FloorRifts[idx];
            if (CollapseRiftLifecycleRules.TryActivate(ref state, currentTick, telegraphTicks, IsClosed))
            {
                FloorRifts.Set(idx, state);
                activatedCount++;
            }
        }

        Debug.Log($"[CollapseHazardDirector] Global rupture wave #{WaveSequence} activated {activatedCount}/{count} rifts.");

        SpawnWaveRockfalls(currentTick, dt, count);
    }

    /// <summary>
    /// TASK-338: places harmful rockfalls for this wave (Collapse only, never after closure). Runs right after the rift
    /// telegraphs so freshly telegraphing rifts count for the spacing rule (Doc 20 §4).
    /// </summary>
    private void SpawnWaveRockfalls(int currentTick, float dt, int riftCount)
    {
        if (IsClosed ||
            _config.RockfallsPerWave <= 0 ||
            !CollapseRockfallRules.AreRockfallsEnabled(LastAppliedPhase))
        {
            return;
        }

        int freeSlots = 0;
        _rockfallActiveScratch.Clear();
        for (int i = 0; i < CollapseRockfallRules.MaxRockfalls; i++)
        {
            CollapseRockfallNetState slotState = Rockfalls[i];
            _rockfallActiveScratch.Add(slotState);
            if (!slotState.IsActive)
            {
                freeSlots++;
            }
        }

        int requested = Mathf.Min(_config.RockfallsPerWave, freeSlots);
        if (requested <= 0)
        {
            return;
        }

        // Refill after rift activation so Telegraph rifts started this tick are seen as active.
        _waveStatesScratch.Clear();
        for (int i = 0; i < riftCount; i++)
        {
            _waveStatesScratch.Add(FloorRifts[i]);
        }

        _rockfallPlayers.Clear();
        _rockfallPlayerSource ??= new RaidAvatarCollapseRockfallPlayerSource(Runner);
        _rockfallPlayerSource.CollectPlayers(_rockfallPlayers);

        var settings = new CollapseRockfallSelectionSettings(
            PlacementSeed,
            WaveSequence,
            requested,
            _config.RockfallWallSourceWeight,
            _config.RockfallPlayerScatterRadius,
            _config.MinRockfallSpacing);

        CollapseRockfallRules.SelectRockfallPositions(
            settings,
            _rockfallWallLandings,
            _walkableFloorPositions,
            _rockfallPlayers,
            _rockfallActiveScratch,
            _waveStatesScratch,
            _floorPositions,
            _rockfallSelected,
            _rockfallPlayerOrder,
            _rockfallSanctuaryCenters,
            _rockfallSanctuaryRadius);

        int warningTicks = SecondsToTicks(_config.RockfallWarningSeconds, dt);
        int lingerTicks = SecondsToTicks(_config.RockfallImpactLingerSeconds, dt);
        int spawned = 0;
        int wallCount = 0;
        int slot = 0;

        for (int s = 0; s < _rockfallSelected.Count; s++)
        {
            while (slot < CollapseRockfallRules.MaxRockfalls && Rockfalls[slot].IsActive)
            {
                slot++;
            }

            if (slot >= CollapseRockfallRules.MaxRockfalls)
            {
                break;
            }

            CollapseRockfallSelection selection = _rockfallSelected[s];
            CollapseRockfallNetState state = default;
            if (!CollapseRockfallRules.TryStart(
                    ref state, RockfallSequence + 1, selection.Source, selection.Position, currentTick, warningTicks, lingerTicks, IsClosed))
            {
                continue;
            }

            RockfallSequence++;
            Rockfalls.Set(slot, state);
            spawned++;
            if (selection.Source == CollapseRockfallSource.Wall)
            {
                wallCount++;
            }
            slot++;
        }

        Debug.Log($"[CollapseHazardDirector] Global rupture wave #{WaveSequence} spawned {spawned}/{requested} rockfalls (wall={wallCount}, player={spawned - wallCount}).");
    }

    /// <summary>
    /// TASK-338 per-tick rockfall lifecycle: reports pre-damage hazard presence while Warning (Doc 19 section 8),
    /// resolves the single damage-only impact, and retires lingering impacts.
    /// Closure ordering (Doc 20 section 11): this director runs after <see cref="DungeonPressureController"/> (see the
    /// execution order attribute), so a rockfall whose impact tick is the closure tick is already cancelled by
    /// <see cref="HandleAbsoluteClosure"/> when it is stepped. Host Migration: a Warning whose impact tick passed while
    /// the recovery window kept this method from running restarts its full warning instead of impacting unannounced.
    /// </summary>
    private void StepRockfalls(int currentTick, float dt)
    {
        int warningTicks = SecondsToTicks(_config.RockfallWarningSeconds, dt);
        int lingerTicks = SecondsToTicks(_config.RockfallImpactLingerSeconds, dt);

        for (int i = 0; i < CollapseRockfallRules.MaxRockfalls; i++)
        {
            CollapseRockfallNetState state = Rockfalls[i];
            if (!state.IsActive)
            {
                continue;
            }

            if (IsClosed)
            {
                CollapseRockfallRules.ApplyAbsoluteClosure(ref state);
            }
            else if (CollapseRockfallRules.RearmOverdueWarning(ref state, currentTick, warningTicks, lingerTicks))
            {
                Debug.LogWarning($"[CollapseHazardDirector] Rockfall slot {i} (sequence {state.Sequence}) was overdue after a simulation gap (Host Migration recovery); its warning restarts and impacts at tick {state.ImpactTick}.");
            }

            CollapseRockfallRules.Step(ref state, currentTick, out bool enteredImpact);

            EntityId hazardId = CollapseHazardIdUtility.ForRockfall(Object != null ? Object.Id.Raw : 1u, i);
            if (enteredImpact)
            {
                ReportHazardPresenceAt(state.Position, _config.RockfallRadius, hazardId);
                ResolveRockfallImpact(state.Position, hazardId, currentTick);
            }
            else if (state.Stage == CollapseRockfallStage.Warning)
            {
                ReportHazardPresenceAt(state.Position, _config.RockfallRadius, hazardId);
            }

            Rockfalls.Set(i, state);
        }
    }

    /// <summary>Rockfalls are damage-only (L2 "Solo daño"): no knockback force is ever requested.</summary>
    private void ResolveRockfallImpact(Vector2 center, EntityId hazardId, int currentTick)
    {
        ResolveAreaDamage(
            center,
            _config.RockfallRadius,
            _config.RockfallDamage,
            _config.RockfallDamageType,
            knockbackForceSetting: 0f,
            protectionTicks: 0,
            hazardId,
            currentTick);
    }

    private void ScheduleNextWaveOnPhaseChange(DungeonPressurePhase newPhase, int currentTick, float dt)
    {
        if (!CollapseWaveScheduler.AreGlobalWavesEnabled(newPhase))
        {
            WaveWarningActive = false;
            NextWaveTick = 0;
            return;
        }

        if (!WaveWarningActive)
        {
            ScheduleNextWaveTick(newPhase, currentTick, dt);
        }
    }

    private void ScheduleNextWaveTick(DungeonPressurePhase phase, int currentTick, float dt)
    {
        int intervalTicks = CollapseWaveScheduler.ComputeNextWaveIntervalTicks(
            phase,
            _config.CriticalPressureWaveIntervalRange,
            _config.CollapseWaveIntervalRange,
            PlacementSeed,
            WaveSequence,
            dt);

        NextWaveTick = intervalTicks > 0 ? currentTick + intervalTicks : 0;
    }

    private void ReportHazardPresenceForAllActiveRifts()
    {
        if (_registry == null || _colliderBuffer == null)
        {
            return;
        }

        int count = Mathf.Min(FloorRiftCount, _floorPositions.Count);
        float radius = _config.EruptionRadius;
        uint networkIdRaw = Object != null ? Object.Id.Raw : 1u;

        for (int i = 0; i < count; i++)
        {
            CollapseRiftNetState state = FloorRifts[i];
            if (!state.IsActivatable && state.Stage != CollapseRiftAuthoritativeStage.Erupting)
            {
                continue;
            }

            if (state.Stage == CollapseRiftAuthoritativeStage.Hidden ||
                state.Stage == CollapseRiftAuthoritativeStage.Disabled)
            {
                continue;
            }

            ReportHazardPresenceAt(_floorPositions[i], radius, CollapseHazardIdUtility.ForFloorRift(networkIdRaw, i));
        }
    }

    /// <summary>Reports pre-damage hazard exposure (Doc 19 §8) for every player inside the circle.</summary>
    private void ReportHazardPresenceAt(Vector2 center, float radius, EntityId hazardId)
    {
        if (_registry == null || _colliderBuffer == null)
        {
            return;
        }

        int hitCount = OverlapTargets(center, radius);
        if (hitCount <= 0)
        {
            return;
        }

        for (int h = 0; h < hitCount; h++)
        {
            if (TryResolveTarget(_colliderBuffer[h], out _, out IDamageable damageable) &&
                damageable is PlayerCharacter player &&
                player.HazardExposureCausality != null)
            {
                player.HazardExposureCausality.ReportHazardPresence(hazardId);
            }
        }

        Array.Clear(_colliderBuffer, 0, hitCount);
    }

    private void ResolveEruptionImpact(int riftIndex, Vector2 center, int currentTick, float dt)
    {
        EntityId hazardId = CollapseHazardIdUtility.ForFloorRift(Object != null ? Object.Id.Raw : 1u, riftIndex);
        int protectionTicks = _config.EnvironmentalKnockbackProtectionSeconds > 0f
            ? Mathf.CeilToInt(_config.EnvironmentalKnockbackProtectionSeconds / Mathf.Max(0.001f, dt))
            : 0;

        ResolveAreaDamage(
            center,
            _config.EruptionRadius,
            _config.EruptionDamage,
            _config.EruptionDamageType,
            _config.EruptionKnockbackForce,
            protectionTicks,
            hazardId,
            currentTick);
    }

    /// <summary>
    /// Shared single-shot area damage (TASK-335 eruptions, TASK-338 rockfalls): each valid target inside the circle is
    /// damaged once by the environment (<c>attackerId 0</c>) tagged with <paramref name="hazardId"/> for causal attribution.
    /// Knockback is requested only when <paramref name="knockbackForce"/> &gt; 0 and the target's environmental protection allows it.
    /// </summary>
    private void ResolveAreaDamage(
        Vector2 center,
        float radius,
        float damage,
        DamageType damageType,
        float knockbackForceSetting,
        int protectionTicks,
        EntityId hazardId,
        int currentTick)
    {
        if (_registry == null || _colliderBuffer == null)
        {
            return;
        }

        if (_damageResolver == null)
        {
            ResolveDamageResolver();
            if (_damageResolver == null)
            {
                return;
            }
        }

        int hitCount = OverlapTargets(center, radius);
        if (hitCount <= 0)
        {
            return;
        }

        for (int h = 0; h < hitCount; h++)
        {
            Collider2D col = _colliderBuffer[h];
            if (!TryResolveTarget(col, out EntityId targetId, out IDamageable damageable))
            {
                continue;
            }

            if (!damageable.CanReceiveDamage)
            {
                continue;
            }

            // Consistency rule (Doc 20 §11): never mutate already-extracted participants during closure.
            if (damageable is PlayerCharacter player && IsParticipantExtracted(player))
            {
                continue;
            }

            Vector2 targetPos = col.bounds.center;
            Vector2 hitPoint = col.ClosestPoint(center);
            Vector2 knockbackDir = CollapseHazardIdUtility.ResolveRadialKnockbackDirection(center, targetPos);

            float knockbackForce = 0f;
            if (knockbackForceSetting > 0f &&
                _envKnockbackProtection.CanApplyEnvironmentalKnockback(targetId, currentTick, protectionTicks))
            {
                knockbackForce = knockbackForceSetting;
            }

            var request = new DamageRequest(
                attackerId: new EntityId(0),
                targetId: targetId,
                amount: damage,
                damageType: damageType,
                direction: knockbackDir,
                hitPoint: hitPoint,
                simulationTick: currentTick,
                knockbackForce: knockbackForce,
                environmentalHazardId: hazardId);

            DamageResult result = _damageResolver.Resolve(in request);
            if (knockbackForce > 0f && DamageImpactRules.IsValidImpactForSecondaryEffects(damage, in result))
            {
                _envKnockbackProtection.RecordEnvironmentalKnockbackApplied(targetId, currentTick);
            }
        }

        Array.Clear(_colliderBuffer, 0, hitCount);
    }

    private static bool IsParticipantExtracted(PlayerCharacter player)
    {
        RaidAvatarParticipantLink link = player.GetComponent<RaidAvatarParticipantLink>();
        return link != null &&
            link.TryResolveParticipant(out NetworkRaidParticipant participant) &&
            participant != null &&
            participant.State == RaidParticipantState.Extracted;
    }

    private int OverlapTargets(Vector2 center, float radius)
    {
        _contactFilter.SetLayerMask(_config.TargetLayerMask);
        _processedTargets.Clear();
        return Physics2DOverlapUtility.OverlapCircleAllNonAlloc(center, radius, _contactFilter, ref _colliderBuffer);
    }

    private bool TryResolveTarget(Collider2D col, out EntityId targetId, out IDamageable damageable)
    {
        damageable = null;
        targetId = default;
        if (col == null ||
            !_registry.TryGetEntityId(col, out targetId) ||
            targetId.Value == 0 ||
            !_registry.IsDamageCollider(targetId, col) ||
            _processedTargets.Contains(targetId))
        {
            return false;
        }

        _processedTargets.Add(targetId);
        return _registry.TryGetDamageable(targetId, out damageable) &&
            (damageable is not ICharacter character || character.IsAlive);
    }

    private void EnsureAuthoritativePlacementsUpToDate()
    {
        string raidId = ReadRaidGenerationId();
        if (_placementsBuilt && (string.IsNullOrWhiteSpace(raidId) || raidId == _generatedRaidId))
        {
            return;
        }

        bool shouldInitStates = !_placementsBuilt || (!string.IsNullOrWhiteSpace(raidId) && raidId != _generatedRaidId);
        BuildPlacementsForCurrentRaid(initializeNetStates: shouldInitStates, immediate: false);
    }

    private void BuildPlacementsForCurrentRaid(bool initializeNetStates, bool immediate)
    {
        _floorPlacements.Clear();
        _wallPlacements.Clear();
        _floorPositions.Clear();
        _walkableFloorPositions.Clear();

        string raidId = ReadRaidGenerationId();
        if (!string.IsNullOrWhiteSpace(raidId))
        {
            _generatedRaidId = raidId;
        }

        int seed = HasStateAuthority
            ? CollapseRiftPhaseRules.ComputeDeterministicSeed(_generatedRaidId, 1337)
            : (PlacementSeed != 0 ? PlacementSeed : CollapseRiftPhaseRules.ComputeDeterministicSeed(_generatedRaidId, 1337));

        ICollapseSurfaceGrid grid = _customGrid;
        if (_customFloorPlacements != null)
        {
            for (int i = 0; i < _customFloorPlacements.Count && i < MaxFloorRifts; i++)
            {
                _floorPlacements.Add(_customFloorPlacements[i]);
            }
        }
        else if (_config != null && _config.RiftConfig != null)
        {
            grid ??= TilemapCollapseSurfaceGrid.BuildFromTilemaps(FindObjectsByType<Tilemap>());

            List<Vector2> floorExclusions = CollectSortedFloorExclusions();
            List<Vector2> wallExclusions = CollectSortedWallExclusions();

            CollapseRiftPlacementService.GeneratePlacements(
                grid,
                _config.RiftConfig.BuildPlacementSettings(),
                floorExclusions,
                wallExclusions,
                seed,
                _floorPlacements,
                _wallPlacements);

            if (_floorPlacements.Count > MaxFloorRifts)
            {
                _floorPlacements.RemoveRange(MaxFloorRifts, _floorPlacements.Count - MaxFloorRifts);
            }
        }

        if (_customWallPlacements != null)
        {
            _wallPlacements.Clear();
            for (int i = 0; i < _customWallPlacements.Count; i++)
            {
                _wallPlacements.Add(_customWallPlacements[i]);
            }
        }

        for (int i = 0; i < _floorPlacements.Count; i++)
        {
            _floorPositions.Add(_floorPlacements[i].WorldPosition);
        }

        RebuildWalkableFloorPositions(grid);
        RebuildRockfallWallLandings(grid);
        RebuildRockfallSanctuaryExclusions();

        _placementsBuilt = true;

        if (HasStateAuthority && HasReadableState)
        {
            PlacementSeed = seed;
            FloorRiftCount = _floorPlacements.Count;

            if (initializeNetStates)
            {
                DungeonPressurePhase currentPhase = _pressureController != null && _pressureController.TryGetPhase(out DungeonPressurePhase p)
                    ? p
                    : DungeonPressurePhase.Normal;
                int currentTick = Runner.Tick.Raw;
                int spawnTicks = SecondsToTicks(_config.SpawnDurationSeconds, Runner.DeltaTime);

                for (int i = 0; i < FloorRiftCount; i++)
                {
                    CollapseRiftNetState state = default;
                    CollapseRiftLifecycleRules.Initialize(ref state, _floorPlacements[i].Batch);
                    CollapseRiftLifecycleRules.ApplyPhaseTransition(ref state, currentPhase, currentTick, spawnTicks, immediate, IsClosed);
                    FloorRifts.Set(i, state);
                }

                LastAppliedPhase = currentPhase;
                ScheduleNextWaveOnPhaseChange(currentPhase, currentTick, Runner.DeltaTime);
            }
        }
    }

    /// <summary>
    /// Walkable floor cell centers (floor tile present, no blocking overlay) used for player-sourced rockfalls.
    /// Built once with the placements and only when rockfalls are configured, so disabled setups pay nothing.
    /// </summary>
    private void RebuildWalkableFloorPositions(ICollapseSurfaceGrid grid)
    {
        _walkableFloorPositions.Clear();
        if (grid == null || _config == null || _config.RockfallsPerWave <= 0)
        {
            return;
        }

        BoundsInt bounds = grid.CellBounds;
        for (int y = bounds.yMin; y < bounds.yMax; y++)
        {
            for (int x = bounds.xMin; x < bounds.xMax; x++)
            {
                var cell = new Vector2Int(x, y);
                if (grid.HasFloorTile(cell) && !grid.HasBlockingFloorOverlay(cell))
                {
                    _walkableFloorPositions.Add(grid.CellToWorldCenter(cell));
                }
            }
        }
    }

    /// <summary>
    /// Wall-sourced rockfall landing points: the walkable floor row in front of every wall rift, resolved once from the same
    /// grid and placement geometry the rifts were generated from. A wall rift without validated floor in front is not a rockfall source.
    /// </summary>
    private void RebuildRockfallWallLandings(ICollapseSurfaceGrid grid)
    {
        _rockfallWallLandings.Clear();
        if (grid == null || _config == null || _config.RockfallsPerWave <= 0)
        {
            return;
        }

        int rejected = 0;
        for (int i = 0; i < _wallPlacements.Count; i++)
        {
            if (CollapseRockfallRules.TryResolveWallLanding(grid, _wallPlacements[i], out Vector2 landing))
            {
                _rockfallWallLandings.Add(landing);
            }
            else
            {
                rejected++;
            }
        }

        if (rejected > 0)
        {
            Debug.LogWarning($"[CollapseHazardDirector] {rejected}/{_wallPlacements.Count} wall rifts have no walkable floor row in front and cannot source rockfalls.", this);
        }
    }

    /// <summary>
    /// Extraction Sanctuary exclusion for rockfalls (owner decision "Excluir Santuarios"): the same sanctuary centers
    /// and radius the floor rifts exclude (<see cref="CollectSanctuaryCenters"/>, <see cref="CollapseRiftPlacementSettings.SanctuaryExclusionRadius"/>).
    /// </summary>
    private void RebuildRockfallSanctuaryExclusions()
    {
        _rockfallSanctuaryCenters.Clear();
        _rockfallSanctuaryRadius = 0f;
        if (_config == null || _config.RockfallsPerWave <= 0)
        {
            return;
        }

        if (_customSanctuaryCenters != null)
        {
            for (int i = 0; i < _customSanctuaryCenters.Count; i++)
            {
                _rockfallSanctuaryCenters.Add(_customSanctuaryCenters[i]);
            }
        }
        else
        {
            _rockfallSanctuaryCenters.AddRange(CollectSanctuaryCenters());
        }

        if (_config.RiftConfig != null)
        {
            _rockfallSanctuaryRadius = _config.RiftConfig.BuildPlacementSettings().SanctuaryExclusionRadius;
        }
    }

    private void ApplyPhaseTransitionToAllRifts(DungeonPressurePhase newPhase, int currentTick, bool immediate)
    {
        int spawnTicks = SecondsToTicks(_config.SpawnDurationSeconds, Runner.DeltaTime);
        int count = Mathf.Min(FloorRiftCount, _floorPositions.Count);
        for (int i = 0; i < count; i++)
        {
            CollapseRiftNetState state = FloorRifts[i];
            CollapseRiftLifecycleRules.ApplyPhaseTransition(ref state, newPhase, currentTick, spawnTicks, immediate, IsClosed);
            FloorRifts.Set(i, state);
        }
    }

    private List<Vector2> CollectSortedFloorExclusions()
    {
        return _customGrid != null ? new List<Vector2>() : CollectSanctuaryCenters();
    }

    /// <summary>Extraction Sanctuary centers, sorted by (x, y) so every peer sees the same list whatever FindObjectsByType returns.</summary>
    private static List<Vector2> CollectSanctuaryCenters()
    {
        var centers = new List<Vector2>();
        ExtractionSanctuary[] sanctuaries = FindObjectsByType<ExtractionSanctuary>();
        for (int i = 0; i < sanctuaries.Length; i++)
        {
            if (sanctuaries[i] != null)
            {
                Vector3 pos = sanctuaries[i].transform.position;
                centers.Add(new Vector2(pos.x, pos.y));
            }
        }
        CollapseRiftPlacementService.SortExclusionCenters(centers);
        return centers;
    }

    private List<Vector2> CollectSortedWallExclusions()
    {
        var centers = new List<Vector2>();
        if (_customGrid != null) return centers;

        DungeonLightProp[] lightProps = FindObjectsByType<DungeonLightProp>();
        for (int i = 0; i < lightProps.Length; i++)
        {
            if (lightProps[i] != null)
            {
                Vector3 pos = lightProps[i].transform.position;
                centers.Add(new Vector2(pos.x, pos.y));
            }
        }
        CollapseRiftPlacementService.SortExclusionCenters(centers);
        return centers;
    }

    private string ReadRaidGenerationId()
    {
        if (_matchController != null && _matchController.Object != null && _matchController.Object.IsValid)
        {
            try
            {
                return _matchController.RaidGenerationId.ToString();
            }
            catch (InvalidOperationException)
            {
                return string.Empty;
            }
        }

        return string.Empty;
    }

    private void ResolveDependencies()
    {
        if (_pressureController == null) _pressureController = GetComponent<DungeonPressureController>();
        if (_matchController == null) _matchController = GetComponent<NetworkMatchController>();
        if (Runner != null)
        {
            _spawnManager = Runner.GetComponent<NetworkSpawnManager>();
            _registry = Runner.GetComponent<EntityRegistry>();
        }
        ResolveDamageResolver();
    }

    private void ResolveDamageResolver()
    {
        if (_damageResolver != null) return;
        _damageResolver = GetComponent<IDamageResolver>()
            ?? (Runner != null ? Runner.GetComponent<IDamageResolver>() : null)
            ?? FindAnyObjectByType<DamageResolver>(FindObjectsInactive.Exclude);
    }

    private void RebuildBufferFromConfig()
    {
        int size = _config != null ? Mathf.Max(4, _config.MaxTargetsPerQuery) : 32;
        if (_colliderBuffer == null || _colliderBuffer.Length != size)
        {
            _colliderBuffer = new Collider2D[size];
        }

        _contactFilter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = true
        };
        if (_config != null)
        {
            _contactFilter.SetLayerMask(_config.TargetLayerMask);
        }
    }

    private bool ValidateConfig()
    {
        if (_config != null && _config.Validate(out _))
        {
            return true;
        }

        if (!_loggedInvalidConfig)
        {
            _loggedInvalidConfig = true;
            string reason = _config == null ? "_config is NULL" : (_config.Validate(out string err) ? "" : err);
            Debug.LogError($"[CollapseHazardDirector] Invalid CollapseHazardConfig ({reason}). Collapse hazards disabled.", this);
        }

        return false;
    }

    private static int SecondsToTicks(float seconds, float deltaTime)
    {
        if (seconds <= 0f || deltaTime <= 0f) return 1;
        return Mathf.Max(1, Mathf.CeilToInt(seconds / deltaTime));
    }

#if UNITY_EDITOR
    private bool _forceWaveRequested;

    public void ForceTriggerGlobalWave()
    {
        _forceWaveRequested = true;
    }

    private void ProcessEditorDebugRequests(int currentTick, float dt)
    {
        if (_forceWaveRequested)
        {
            _forceWaveRequested = false;
            if (!IsClosed && !WaveWarningActive)
            {
                BeginGlobalWaveWarning(currentTick, dt);
            }
        }
    }
#endif
}

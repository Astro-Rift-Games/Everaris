using Fusion;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using Spawning;

/// <summary>
/// Server-authoritative manager responsible for admitting players and spawning characters/entities.
/// Lives on the persistent runner GameObject and maintains its lifecycle strictly aligned with the associated runner.
/// </summary>
[DisallowMultipleComponent]
public sealed class NetworkSpawnManager : NetworkRunnerCallbacksAdapter
{
    internal enum HostMigrationRecoveryWindowState
    {
        Inactive,
        Open,
        Sealing,
        Closed,
        Failed
    }

    internal enum HostMigrationCompletionStatus
    {
        Success,
        Failure,
        Timeout
    }

    internal readonly struct HostMigrationCompletionResult
    {
        public HostMigrationCompletionStatus Status { get; }
        public string Details { get; }

        public bool Succeeded => Status == HostMigrationCompletionStatus.Success;

        public HostMigrationCompletionResult(
            HostMigrationCompletionStatus status,
            string details)
        {
            Status = status;
            Details = details ?? string.Empty;
        }
    }

    private enum SceneLoadProcessingState
    {
        None,
        Pending,
        Processing,
        Completed,
        Failed,
        AwaitingHostMigrationRestore,
        SnapshotRestoredAwaitingRuntimeRebind,
        HostMigrationRestoreFailed
    }

    public enum SceneSpawnConfigurationStatus
    {
        None,
        SpawnPointsNotRequired,
        SpawnPointsReady,
        Invalid
    }

    private enum InitialRaidBootstrapState
    {
        NotStarted,
        Running,
        Completed,
        Failed
    }

    private NetworkPrefabRef _raidPlayerPrefab;
    private NetworkPrefabRef _raidParticipantPrefab;
    private NetworkPrefabRef[] _enemyPrefabs;

    [SerializeField]
    private string _dungeonEnvironment;

    private Spawning.EnemySpawnCandidate<NetworkPrefabRef>[] _enemyCandidates;
    private Spawning.PostMvpEnemyFlags _postMvpEnemyFlags;

    public Spawning.PostMvpEnemyFlags ActivePostMvpEnemyFlags => _postMvpEnemyFlags;

    public void SetPostMvpEnemyFlags(Spawning.PostMvpEnemyFlags flags)
    {
        if (_postMvpEnemyFlags != flags)
        {
            _postMvpEnemyFlags = flags;
            _enemyCandidates = null;
        }
    }

    public string DungeonEnvironment
    {
        get
        {
            if (!string.IsNullOrEmpty(_dungeonEnvironment))
            {
                return _dungeonEnvironment;
            }

            if (_runner != null && _runner.SimulationUnityScene.IsValid())
            {
                return Spawning.DungeonEnvironmentResolver.ResolveEnvironment(_runner.SimulationUnityScene.name);
            }

            return Spawning.DungeonEnvironmentResolver.ResolveEnvironment(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
        }
        set => _dungeonEnvironment = value;
    }

    public void RefreshEnemyCandidates()
    {
        if (_enemyPrefabs == null || _enemyPrefabs.Length == 0)
        {
            _enemyCandidates = System.Array.Empty<Spawning.EnemySpawnCandidate<NetworkPrefabRef>>();
            return;
        }

        _enemyCandidates = new Spawning.EnemySpawnCandidate<NetworkPrefabRef>[_enemyPrefabs.Length];
        for (int i = 0; i < _enemyPrefabs.Length; i++)
        {
            _enemyCandidates[i] = Spawning.EnemySpawnCandidateResolver.ResolveCandidate(_runner, _enemyPrefabs[i], _postMvpEnemyFlags);
        }
    }

    public void SetEnemyCandidates(Spawning.EnemySpawnCandidate<NetworkPrefabRef>[] candidates)
    {
        _enemyCandidates = candidates;
    }

    [SerializeField]
    private NetworkPrefabRef _lootContainerPrefab;

    [SerializeField]
    private NetworkPrefabRef _lockedChestPrefab;

    [SerializeField, Range(0, 100)]
    private int _lockedChestChancePercent;

    [Tooltip("Editor/development builds only: force the first chest point to use the locked variant when its chance is positive.")]
    [SerializeField]
    private bool _guaranteeFirstLockedChestForTesting;

    [Tooltip("Visual variant of the standard loot container. Same content rules, different look.")]
    [SerializeField]
    private NetworkPrefabRef _coffinContainerPrefab;

    [Tooltip("Share of standard (not locked) container points that spawn as a coffin.")]
    [SerializeField, Range(0, 100)]
    private int _coffinContainerChancePercent;

    [SerializeField]
    private NetworkPrefabRef _breakablePrefab;

    [Tooltip("Visual variant of the breakable crate. Same drop rules, different look.")]
    [SerializeField]
    private NetworkPrefabRef _jarBreakablePrefab;

    [Tooltip("Share of breakable points that spawn as a jar instead of a crate.")]
    [SerializeField, Range(0, 100)]
    private int _jarBreakableChancePercent;

    [Tooltip("Dungeon socket Altar (TASK-349). Optional: a scene without a SocketAltar spawn group, or without this reference, spawns none.")]
    [SerializeField]
    private NetworkPrefabRef _socketAltarPrefab;

    [SerializeField]
    private LootDefinitionCatalog _lootCatalog;

    [SerializeField]
    private AbilityDefinitionCatalog _abilityCatalog;

    [SerializeField]
    private ReconnectBudgetConfig _reconnectBudgetConfig;

    private readonly HashSet<PlayerRef> _admittedPlayers = new();
    private readonly Dictionary<PlayerRef, NetworkObject> _spawnedPlayers = new();
    private readonly Dictionary<PlayerRef, NetworkObject> _spawnedAvatars = new();
    private readonly DisconnectedParticipantRegistry _disconnectedRegistry = new();
    private readonly Dictionary<ProfileId, NetworkObject> _retainedPendingExtractionParticipants = new();
    private readonly Dictionary<ProfileId, NetworkObject> _retainedPendingExtractionAvatars = new();
    private readonly Dictionary<PlayerRef, RaidAdmissionData> _admissionData = new();
    private readonly ControlledReturnRegistry _controlledReturns = new();
    private readonly Dictionary<string, PlayerRef> _admittedProfiles = new();
    // FIX-03: required cohort profiles that joined this Raid session and left or were rejected before
    // the Raid started. Read by NetworkMatchController to abort the admission on the next tick.
    private readonly HashSet<string> _lostRequiredAdmissionProfiles = new();
    private readonly Dictionary<ProfileId, PlayerRef> _earlyHostMigrationReconnects = new();
    private readonly Dictionary<ProfileId, NetworkObject> _restoredHostMigrationParticipants = new();
    private readonly HashSet<ProfileId> _hostMigrationEligibleProfiles = new();
    private readonly HashSet<ProfileId> _hostMigrationUnresolvedProfiles = new();
    private readonly HashSet<ProfileId> _hostMigrationDepartedTerminalProfiles = new();
    private readonly HashSet<ProfileId> _hostMigrationRetainedProfiles = new();
    private readonly Dictionary<ProfileId, PlayerRef> _hostMigrationRecoveredProfiles = new();
    private readonly List<NetworkObject> _spawnedEnemies = new();

    // Reused by every Encounter reactivation attempt (State Authority, cadence-bound), never allocated per attempt.
    private readonly List<EncounterPlayerPresence> _encounterPresenceBuffer = new();
    private readonly List<EncounterSpawnAssignment<NetworkPrefabRef>> _reactivationAssignments = new();
    private readonly List<uint> _reactivationMemberIndices = new();
    private int _nextEnemyLootSpawnIndex;
    private readonly HashSet<Transform> _usedEnemySpawnPoints = new();
    private readonly List<NetworkObject> _cleanupBuffer = new();
    private readonly InitialLootSpawnState _lootSpawnState = new();
    private readonly InitialBreakableSpawnState _breakableSpawnState = new();
    private readonly SocketAltarSpawnState _socketAltarSpawnState = new();
    private readonly List<Transform> _socketAltarPointBuffer = new();
    private bool _resultsWorldCleanupAttempted;
    private int _resultsWorldCleanupFailureCount;

    private ulong _lootSessionSeed;
    private bool _hasLootSessionSeed;

    private readonly Dictionary<SpawnGroupType, Transform[]> _spawnPointLookup = new();
    private IReadOnlyList<PlayerSpawnAreaDefinition> _playerSpawnAreas;

    private NetworkRunner _runner;
    private NetworkMatchController _matchController;
    private EncounterRegistry _encounterRegistry;
    private NetworkSpawnSceneConfiguration _sceneSpawnPointConfiguration;
    private SessionStartupContext _startupContext;
    private RaidLaunchContext _launchContext;
    // Projection of _launchContext, rebuilt only when the bound context instance changes.
    private RaidLaunchContext _affiliationsLaunchContext;
    private RaidInitialAffiliationSnapshot _affiliations;

    private int _currentSceneLoadGeneration = 0;
    private int _lastCompletedSceneLoadGeneration = -1;
    private SceneLoadProcessingState _sceneLoadState = SceneLoadProcessingState.None;
    private SceneSpawnConfigurationStatus _sceneSpawnStatus = SceneSpawnConfigurationStatus.None;
    private bool _spawnsBlocked = true;
    private InitialRaidBootstrapState _initialRaidBootstrapState = InitialRaidBootstrapState.NotStarted;

    private bool _resumedScenePipelineReady;
    private bool _snapshotRestoreReported;
    private bool _snapshotRestoreSucceeded;
    private IReadOnlyDictionary<ProfileId, NetworkObject> _restoredParticipantsAwaitingRebind;
    private TaskCompletionSource<HostMigrationCompletionResult> _hostMigrationCompletion;
    private TaskCompletionSource<bool> _hostMigrationRosterChanged;
    private HostMigrationRecoveryWindowState _hostMigrationRecoveryState;
    private bool _hostMigrationSnapshotHadRaidingParticipant;
    private ProfileId _hostMigrationSourceHostProfileId;
    private IRaidAdmissionVerifier _admissionVerifier;

    public void SetAdmissionVerifierForTesting(IRaidAdmissionVerifier verifier)
    {
        _admissionVerifier = verifier;
    }

    internal HostMigrationRecoveryWindowState HostMigrationRecoveryState =>
        _hostMigrationRecoveryState;
    private bool IsHostMigrationResume =>
        _startupContext.IsValid && _startupContext.Mode == SessionStartupMode.HostMigrationResume;

    /// <summary>Until the roster is sealed, arrivals follow the migration recovery boundary (FIX-51).</summary>
    private bool UsesHostMigrationArrivalBoundary =>
        HostMigrationRetentionPolicy.UsesMigrationArrivalBoundary(
            IsHostMigrationResume,
            _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Closed);

    private bool IsHostMigrationRecoverySealed =>
        _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Closed ||
        _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Failed;

    /// <summary>FIX-51: the reconnect budget does not tick until the recovery roster is sealed.</summary>
    internal bool IsReconnectBudgetPausedByHostMigration =>
        HostMigrationRetentionPolicy.IsReconnectBudgetPaused(
            IsHostMigrationResume,
            IsHostMigrationRecoverySealed);

    internal bool IsHostMigrationRecoveryInProgress =>
        _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Open ||
        _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Sealing;

    /// <summary>True on the outgoing Host from its handoff snapshot until the shutdown, or until the handoff is abandoned.</summary>
    internal bool IsHostHandoffInProgress { get; set; }

    /// <summary>TASK-403: no loot may change while the session migrates or reconciles authority.</summary>
    internal bool IsLootMutationSuspended(bool isServer) =>
        HostMigrationLootSuspensionPolicy.IsSuspended(
            isServer,
            IsHostMigrationResume,
            _hostMigrationRecoveryState,
            IsHostHandoffInProgress);

    /// <summary>
    /// Exposes the linked coordinator.
    /// </summary>
    public NetworkMatchController MatchController => _matchController;

    /// <summary>
    /// Runner-scoped replicated Encounter state, composed on the match controller prefab. Bound when the registry spawns
    /// (every peer) and cleared when it despawns or the runner shuts down.
    /// </summary>
    public EncounterRegistry EncounterRegistry => _encounterRegistry;

    public Spawning.ReinforcementPointRegistry ReinforcementRegistry { get; } = new Spawning.ReinforcementPointRegistry();
    public PvePopulationTracker PopulationTracker { get; } = new PvePopulationTracker();
    public bool HasAdmittedRaidParticipants => _admittedProfiles.Count > 0;

    /// <summary>A required cohort member joined and then left or was rejected before the Raid started (FIX-03).</summary>
    public bool HasLostRequiredAdmissionMember => _lostRequiredAdmissionProfiles.Count > 0;
    public System.Collections.Generic.IEnumerable<NetworkObject> ActiveAvatarObjects => _spawnedAvatars.Values;

    /// <summary>Returns whether an admitted participant is still actively raiding.</summary>
    public bool HasRaidingParticipants
    {
        get
        {
            foreach (NetworkObject participantObject in _spawnedPlayers.Values)
            {
                if (participantObject != null &&
                    participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                    participant.State == RaidParticipantState.Raiding)
                {
                    return true;
                }
            }

            return _disconnectedRegistry.HasUnresolvedRetainedParticipant();
        }
    }

    /// <summary>
    /// Returns whether disconnected participants are still Raiding, and the longest reconnection time any of
    /// them has left (0 when all of them exhausted it). Host only: the registry is authoritative state.
    /// </summary>
    public bool TryGetAbsentRaiders(out float longestReconnectSeconds)
    {
        longestReconnectSeconds = 0f;
        if (_runner == null || !_runner.IsServer)
        {
            return false;
        }

        bool found = false;
        IReadOnlyList<NetworkObject> retained = _disconnectedRegistry.RetainedParticipants;
        for (int index = 0; index < retained.Count; index++)
        {
            NetworkObject participantObject = retained[index];
            if (participantObject == null || !participantObject.IsValid ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                participant.State != RaidParticipantState.Raiding)
            {
                continue;
            }

            found = true;
            if (participantObject.TryGetBehaviour(out RaidParticipantConnectivity connectivity))
            {
                longestReconnectSeconds = Mathf.Max(
                    longestReconnectSeconds,
                    connectivity.RemainingBudgetTicks * _runner.DeltaTime);
            }
        }

        return found;
    }

    /// <summary>Returns whether any participant still awaits durable local finalization.</summary>
    public bool HasPendingExtractionCommits
    {
        get
        {
            foreach (NetworkObject participantObject in _spawnedPlayers.Values)
            {
                if (participantObject != null &&
                    participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                    ShouldAwaitExtractionCommit(participant.State, participant.IsExtractionProgressionComplete,
                        participantObject.InputAuthority != PlayerRef.None))
                {
                    return true;
                }
            }

            foreach (NetworkObject participantObject in _retainedPendingExtractionParticipants.Values)
            {
                if (participantObject != null &&
                    participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                    ShouldAwaitExtractionCommit(participant.State, participant.IsExtractionProgressionComplete,
                        participantObject.InputAuthority != PlayerRef.None))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal static bool ShouldAwaitExtractionCommit(RaidParticipantState state, bool complete, bool canAcknowledge) =>
        state == RaidParticipantState.Extracted && !complete && canAcknowledge;

    public IReadOnlyDictionary<ProfileId, NetworkObject> RetainedPendingExtractionParticipants =>
        _retainedPendingExtractionParticipants;

    public IReadOnlyDictionary<ProfileId, NetworkObject> RetainedPendingExtractionAvatars =>
        _retainedPendingExtractionAvatars;

    public bool IsPendingExtractionRetained(ProfileId profileId) =>
        _retainedPendingExtractionParticipants.ContainsKey(profileId);

    /// <summary>
    /// Testing seam used ONLY to inject artificially spawned participants into the local roster
    /// during PlayMode tests, since tests bypass the real Join/Spawn flow.
    /// </summary>
    internal void Test_RegisterParticipant(PlayerRef player, NetworkObject participantObject)
    {
        _spawnedPlayers[player] = participantObject;
    }

    /// <summary>Testing seam: tracks an artificially spawned player avatar as this runner's avatar of <paramref name="player"/>.</summary>
    internal void Test_RegisterAvatar(PlayerRef player, NetworkObject avatarObject)
    {
        _spawnedAvatars[player] = avatarObject;
    }

    /// <summary>
    /// Testing seam: while set (0 or more), an Encounter reactivation spawns at most this many enemies and counts the rest as failed
    /// spawns, which a real run only gets from a broken loot configuration. -1 (default) is production behavior.
    /// </summary>
    internal int Test_ReactivationSpawnLimit = -1;

    /// <summary>Testing seam: runs after a reactivation spawned its enemies and before the registry is asked to start the cycle.</summary>
    internal Action Test_BeforeReactivationCommit;

    /// <summary>Testing seam: puts the Host Migration recovery window in <paramref name="state"/> without a real migration.</summary>
    internal void Test_SetHostMigrationRecoveryState(HostMigrationRecoveryWindowState state)
    {
        _hostMigrationRecoveryState = state;
    }

    /// <summary>Testing seam: maps an admitted profile to its player, as a real admission would, so the frozen cohort's Luck resolves.</summary>
    internal void Test_AdmitProfile(ProfileId profileId, PlayerRef player)
    {
        _admittedProfiles[profileId.Value] = player;
    }

    /// <summary>
    /// Testing seam (TASK-349): runs the Altar step of the initial Raid bootstrap, the very method the bootstrap calls, over
    /// <paramref name="groups"/> with <paramref name="lootSessionSeed"/> as the Raid's loot session seed, without the match, scene
    /// and participant machinery the full bootstrap needs. Running it again in the same Raid reuses the same seed.
    /// </summary>
    internal bool Test_RunSocketAltarBootstrapStep(IReadOnlyList<SpawnGroupDefinition> groups, ulong lootSessionSeed)
    {
        Test_SetLootSessionSeed(lootSessionSeed);
        return SpawnConfiguredSocketAltar(_runner, groups);
    }

    /// <summary>
    /// Testing seam (TASK-349): fixes the Raid's loot session seed, the value <see cref="EnsureLootSessionSeed"/> would otherwise draw
    /// from the system RNG, so a test that runs the real initial bootstrap decides its Altar from a seed it chose. It changes nothing
    /// else and runs no bootstrap step.
    /// </summary>
    internal void Test_SetLootSessionSeed(ulong lootSessionSeed)
    {
        _lootSessionSeed = lootSessionSeed;
        _hasLootSessionSeed = true;
    }

    /// <summary>
    /// Resolves an active participant object exclusively from this runner's tracked roster,
    /// without relying on scene-wide queries (FindObjectsByType).
    /// </summary>
    public bool TryGetRaidParticipant(RaidParticipantId participantId, out NetworkRaidParticipant participant)
    {
        return TryGetRaidParticipantCore(
            participantId,
            ReadNetworkedRaidParticipantId,
            out _,
            out participant);
    }

    /// <summary>
    /// Authoritative participant lookup across connected players (<c>_spawnedPlayers</c>,
    /// <c>_runner.ActivePlayers</c>) AND retained disconnected participants
    /// (<c>_disconnectedRegistry</c>, FIX-47).
    /// </summary>
    internal bool TryGetRaidParticipantCore(
        RaidParticipantId participantId,
        System.Func<NetworkObject, RaidParticipantId> idReader,
        out NetworkObject participantObject,
        out NetworkRaidParticipant participant)
    {
        participantObject = null;
        participant = null;
        if (!participantId.IsValid || idReader == null)
        {
            return false;
        }

        foreach (NetworkObject candidateObj in _spawnedPlayers.Values)
        {
            if (candidateObj != null && idReader(candidateObj) == participantId)
            {
                participantObject = candidateObj;
                if (!candidateObj.TryGetBehaviour(out participant))
                {
                    candidateObj.TryGetComponent(out participant);
                }
                return true;
            }
        }

        if (_runner != null)
        {
            foreach (PlayerRef player in _runner.ActivePlayers)
            {
                NetworkObject playerObject = _runner.GetPlayerObject(player);
                if (playerObject != null && idReader(playerObject) == participantId)
                {
                    participantObject = playerObject;
                    if (!playerObject.TryGetBehaviour(out participant))
                    {
                        playerObject.TryGetComponent(out participant);
                    }
                    return true;
                }
            }
        }

        // FIX-47: Retained disconnected teammates remain part of the active Raid cohort until they
        // reconnect or are definitively defeated via the absence protocol.
        IReadOnlyList<NetworkObject> retained = _disconnectedRegistry.RetainedParticipants;
        for (int index = 0; index < retained.Count; index++)
        {
            NetworkObject retainedObj = retained[index];
            if (retainedObj != null && idReader(retainedObj) == participantId)
            {
                participantObject = retainedObj;
                if (!retainedObj.TryGetBehaviour(out participant))
                {
                    retainedObj.TryGetComponent(out participant);
                }
                return true;
            }
        }

        return false;
    }

    private static RaidParticipantId ReadNetworkedRaidParticipantId(NetworkObject obj)
    {
        if (obj != null && obj.IsValid && obj.TryGetBehaviour(out NetworkRaidParticipant participant))
        {
            return participant.RaidParticipantId;
        }

        return default;
    }

    /// <summary>
    /// Counts remote peers still connected to this runner whose participant is actively Raiding;
    /// these are the only valid targets of a voluntary Host handoff (FIX-50).
    /// </summary>
    public int CountConnectedRaidingRemoteParticipants()
    {
        if (_runner == null)
        {
            return 0;
        }

        PlayerRef localPlayer = _runner.LocalPlayer;
        int count = 0;
        foreach (KeyValuePair<PlayerRef, NetworkObject> entry in _spawnedPlayers)
        {
            if (entry.Key == localPlayer ||
                entry.Value == null ||
                !_runner.IsPlayerValid(entry.Key) ||
                !entry.Value.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                participant.State != RaidParticipantState.Raiding)
            {
                continue;
            }

            count++;
        }

        return count;
    }

    /// <summary>
    /// Replicated display name of the Raid participant owning <paramref name="profileId"/>, read
    /// from this runner's replicated state; empty when unavailable.
    /// </summary>
    public string GetParticipantDisplayName(ProfileId profileId)
    {
        if (_runner == null || !profileId.IsValid)
        {
            return string.Empty;
        }

        foreach (NetworkRaidParticipant participant in _runner.GetAllBehaviours<NetworkRaidParticipant>())
        {
            if (participant != null && participant.ProfileId.ToString() == profileId.Value)
            {
                return participant.DisplayName.ToString();
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Replicated display name of the participant controlled by the current State Authority of
    /// the Raid (the Host of this runner); empty when it is not (yet) replicated.
    /// </summary>
    public string GetCurrentHostDisplayName()
    {
        if (_runner == null || _matchController == null || _matchController.Object == null)
        {
            return string.Empty;
        }

        PlayerRef host = _runner.IsServer ? _runner.LocalPlayer : _matchController.Object.StateAuthority;
        if (host.IsNone)
        {
            return string.Empty;
        }

        foreach (NetworkRaidParticipant participant in _runner.GetAllBehaviours<NetworkRaidParticipant>())
        {
            if (participant != null && participant.Object != null &&
                participant.Object.InputAuthority == host)
            {
                return participant.DisplayName.ToString();
            }
        }

        return string.Empty;
    }

    /// <summary>Whether the local Host participant already resolved its own exit with an accepted Return.</summary>
    public bool IsLocalHostExitResolved()
    {
        if (_runner == null ||
            !_spawnedPlayers.TryGetValue(_runner.LocalPlayer, out NetworkObject participantObject) ||
            participantObject == null ||
            !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
        {
            return false;
        }

        // FIX-49: the handoff starts only after the Host's accepted Return, never on Abandon alone.
        return participant.IsReturnAuthorized;
    }

    /// <summary>
    /// Reports remote peers that still belong to this runner. Player routing is retained until
    /// OnPlayerLeft, and ActivePlayers protects the same boundary if an object mapping is absent.
    /// </summary>
    public bool HasConnectedRemoteParticipants
    {
        get
        {
            if (_runner == null)
            {
                return false;
            }

            PlayerRef localPlayer = _runner.LocalPlayer;
            foreach (PlayerRef player in _spawnedPlayers.Keys)
            {
                if (player != localPlayer)
                {
                    return true;
                }
            }

            foreach (PlayerRef player in _runner.ActivePlayers)
            {
                if (player != localPlayer)
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal bool IsResultsReturnPhaseCompatible => _matchController != null &&
        (_matchController.Phase == NetworkMatchController.MatchPhase.InProgress ||
         _matchController.Phase == NetworkMatchController.MatchPhase.Closing ||
         _matchController.Phase == NetworkMatchController.MatchPhase.Finished);

    public NetworkPrefabRef LootContainerPrefab => _lootContainerPrefab;
    public NetworkPrefabRef LockedChestPrefab => _lockedChestPrefab;
    public int LockedChestChancePercent => _lockedChestChancePercent;
    public bool GuaranteeFirstLockedChestForTesting
    {
        get
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            return _guaranteeFirstLockedChestForTesting;
#else
            return false;
#endif
        }
    }
    public NetworkPrefabRef CoffinContainerPrefab => _coffinContainerPrefab;
    public int CoffinContainerChancePercent => _coffinContainerChancePercent;
    public NetworkPrefabRef BreakablePrefab => _breakablePrefab;
    public NetworkPrefabRef JarBreakablePrefab => _jarBreakablePrefab;
    public int JarBreakableChancePercent => _jarBreakableChancePercent;
    public NetworkPrefabRef SocketAltarPrefab => _socketAltarPrefab;

    /// <summary>
    /// Reads the expedition's frozen Friendly Fire policy. If the context is unavailable,
    /// returns false and outputs false; callers must treat unavailable policy as disabled.
    /// </summary>
    public bool TryGetRaidFriendlyFireEnabled(out bool friendlyFireEnabled)
    {
        friendlyFireEnabled = _launchContext != null && _launchContext.FriendlyFireEnabled;
        return _launchContext != null;
    }

    /// <summary>
    /// Projects the immutable launch cohort into its canonical initial affiliation snapshot.
    /// The launch context remains the sole source of this runner-local projection; both are
    /// immutable, so the projection is built once per bound context and reused on every read.
    /// </summary>
    public bool TryGetRaidInitialAffiliations(out RaidInitialAffiliationSnapshot affiliations)
    {
        affiliations = null;
        if (_launchContext == null)
        {
            return false;
        }

        if (ReferenceEquals(_affiliationsLaunchContext, _launchContext) && _affiliations != null)
        {
            affiliations = _affiliations;
            return true;
        }

        if (!RaidInitialAffiliationSnapshot.TryCreate(_launchContext.Participants, out affiliations))
        {
            return false;
        }

        _affiliationsLaunchContext = _launchContext;
        _affiliations = affiliations;
        return true;
    }

    /// <summary>
    /// Projects the immutable launch cohort into its canonical team roster using the default team capacity ceiling.
    /// </summary>
    public bool TryGetRaidTeamRoster(out RaidTeamRoster roster)
    {
        roster = null;
        return _launchContext != null &&
            RaidTeamRoster.TryCreate(_launchContext.Participants, out roster);
    }

    /// <summary>
    /// Projects the immutable launch cohort into its canonical team roster using the specified max teams limit.
    /// </summary>
    public bool TryGetRaidTeamRoster(int maxTeamsPerRaid, out RaidTeamRoster roster)
    {
        roster = null;
        return _launchContext != null &&
            RaidTeamRoster.TryCreate(_launchContext.Participants, maxTeamsPerRaid, out roster, out _);
    }
    
    public bool ShouldInitializeMatchPhase => _startupContext.IsValid && _startupContext.ShouldInitializeMatchPhase;
    public bool IsScenePrepared => _sceneLoadState == SceneLoadProcessingState.Completed &&
                                   _sceneSpawnStatus != SceneSpawnConfigurationStatus.Invalid;
    public bool HasCompletedInitialRaidBootstrap => _initialRaidBootstrapState == InitialRaidBootstrapState.Completed;

    /// <summary>
    /// Resolves a connected RPC source to the exact participant PlayerObject and its
    /// operational Host role. After migration the operational Host may differ from the
    /// historical Host stored in the frozen launch context.
    /// </summary>
    internal bool TryResolveReturnRequester(
        NetworkRaidParticipant participant,
        PlayerRef source,
        out bool isOperationalHost,
        out string rejectionReason)
    {
        isOperationalHost = false;
        rejectionReason = null;
        if (_runner == null || !_runner.IsServer || participant == null || source.IsNone ||
            participant.Runner != _runner || participant.Object == null)
        {
            rejectionReason = "Runner, authority, participant, or RPC source is invalid.";
            return false;
        }

        NetworkObject requesterObject = _runner.GetPlayerObject(source);
        if (requesterObject == null || requesterObject != participant.Object ||
            !requesterObject.TryGetBehaviour(out NetworkRaidParticipant requester) || requester != participant)
        {
            rejectionReason = "RPC source does not resolve to the receiving participant PlayerObject.";
            return false;
        }

        string profileId = participant.ProfileId.ToString();
        string generationId = participant.RaidGenerationId.ToString();
        if (_launchContext == null || !_launchContext.HostProfileId.IsValid ||
            string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(generationId) ||
            _matchController == null ||
            !string.Equals(
                generationId,
                _matchController.RaidGenerationId.ToString(),
                StringComparison.Ordinal))
        {
            rejectionReason = "Canonical raid identity is unavailable or inconsistent.";
            return false;
        }

        isOperationalHost = source == _runner.LocalPlayer || string.Equals(
            profileId,
            _launchContext.HostProfileId.Value,
            StringComparison.Ordinal);
        return true;
    }

    /// <summary>
    /// Registers the one-shot departure evidence required before authorizing a defeated Client return.
    /// </summary>
    internal bool TryRegisterControlledReturn(
        NetworkRaidParticipant participant,
        out string rejectionReason)
    {
        rejectionReason = null;
        if (participant == null || participant.Runner != _runner ||
            participant.State != RaidParticipantState.Defeated || _matchController == null ||
            (_matchController.Phase != NetworkMatchController.MatchPhase.InProgress &&
             _matchController.Phase != NetworkMatchController.MatchPhase.Closing &&
             _matchController.Phase != NetworkMatchController.MatchPhase.Finished))
        {
            rejectionReason = "Participant is not a defeated member of an active raid.";
            return false;
        }

        var key = new ControlledReturnKey(
            participant.ProfileId.ToString(),
            participant.RaidGenerationId.ToString());
        if (!_controlledReturns.TryRegister(in key))
        {
            rejectionReason = "Controlled Return identity is invalid or already pending.";
            return false;
        }

        return true;
    }

    private void Awake()
    {
        // No global static instance registration or DontDestroyOnLoad here.
        // The Launcher adds this component to the persistent runner GameObject, which handles DontDestroyOnLoad.
    }

    private void OnDestroy()
    {
        _admittedPlayers.Clear();
        _spawnedPlayers.Clear();
        _spawnedAvatars.Clear();
        _disconnectedRegistry.Clear();
        _retainedPendingExtractionParticipants.Clear();
        _retainedPendingExtractionAvatars.Clear();
        _admissionData.Clear();
        _controlledReturns.Clear();
        _admittedProfiles.Clear();
        _lostRequiredAdmissionProfiles.Clear();
        _spawnedEnemies.Clear();
        _usedEnemySpawnPoints.Clear();
        _lootSpawnState.Clear();
        _breakableSpawnState.Clear();
        _socketAltarSpawnState.Clear();
        _resultsWorldCleanupAttempted = false;
        _resultsWorldCleanupFailureCount = 0;
        _lootSessionSeed = 0;
        _hasLootSessionSeed = false;
        _spawnPointLookup.Clear();
        _playerSpawnAreas = null;
        _matchController = null;
        _encounterRegistry = null;
        _runner = null;
        _sceneSpawnPointConfiguration = null;
        _startupContext = default;
        _launchContext = null;
        _affiliationsLaunchContext = null;
        _affiliations = null;
        ClearHostMigrationRoster();
        _cleanupBuffer.Clear();
    }

    /// <summary>
    /// Explicitly binds the manager with a single active NetworkRunner instance.
    /// This must be called before starting the session and registering callbacks.
    /// </summary>
    public bool InitializeForRunner(
        NetworkRunner runner,
        NetworkPrefabRef raidPlayerPrefab,
        NetworkPrefabRef raidParticipantPrefab,
        NetworkPrefabRef[] enemyPrefab,
        SessionStartupContext startupContext,
        RaidLaunchContext launchContext)
    {
        if (runner == null)
        {
            Debug.LogError("[NetworkSpawnManager] InitializeForRunner: runner is null.");
            return false;
        }

        if (!startupContext.IsValid)
        {
            Debug.LogError("[NetworkSpawnManager] InitializeForRunner: Invalid startup context.");
            return false;
        }

        // Return true if already initialized for the same active runner (idempotent)
        if (_runner == runner)
        {
            return true;
        }

        // Reject if trying to associate with a different runner when previous is active
        if (_runner != null && _runner.IsRunning)
        {
            Debug.LogError("[NetworkSpawnManager] InitializeForRunner: Manager is already associated with another active runner.");
            return false;
        }

        _runner = runner;
        _raidPlayerPrefab = raidPlayerPrefab;
        _raidParticipantPrefab = raidParticipantPrefab;
        _enemyPrefabs = enemyPrefab;
        // Candidates are resolved on first use (TryEnsureEnemyCandidates), once StartGame has given the runner its prefab
        // table: resolving here would read no prefab and lose every configured threat cost, weight and environment (TASK-375).
        _enemyCandidates = null;
        _startupContext = startupContext;
        _launchContext = launchContext;

        _admittedPlayers.Clear();
        _spawnedPlayers.Clear();
        _spawnedAvatars.Clear();
        _disconnectedRegistry.Clear();
        _retainedPendingExtractionParticipants.Clear();
        _retainedPendingExtractionAvatars.Clear();
        _admissionData.Clear();
        _controlledReturns.Clear();
        _admittedProfiles.Clear();
        _lostRequiredAdmissionProfiles.Clear();
        ClearHostMigrationRoster();
        _spawnedEnemies.Clear();
        _usedEnemySpawnPoints.Clear();
        _lootSpawnState.Clear();
        _breakableSpawnState.Clear();
        _socketAltarSpawnState.Clear();
        _lootSessionSeed = 0;
        _hasLootSessionSeed = false;
        _spawnPointLookup.Clear();
        _playerSpawnAreas = null;
        _matchController = null;
        _encounterRegistry = null;
        _sceneSpawnPointConfiguration = null;

        _currentSceneLoadGeneration = 0;
        _lastCompletedSceneLoadGeneration = -1;
        _sceneLoadState = SceneLoadProcessingState.None;
        _sceneSpawnStatus = SceneSpawnConfigurationStatus.None;
        _spawnsBlocked = true;
        _initialRaidBootstrapState = InitialRaidBootstrapState.NotStarted;

        _resumedScenePipelineReady = false;
        _snapshotRestoreReported = false;
        _snapshotRestoreSucceeded = false;
        _restoredParticipantsAwaitingRebind = null;
        _hostMigrationCompletion = startupContext.Mode == SessionStartupMode.HostMigrationResume
            ? new TaskCompletionSource<HostMigrationCompletionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        _hostMigrationRosterChanged = startupContext.Mode == SessionStartupMode.HostMigrationResume
            ? CreateRosterSignal()
            : null;
        _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Inactive;
        _hostMigrationSnapshotHadRaidingParticipant = false;
        _hostMigrationSourceHostProfileId = default;

        Debug.Log($"[NetworkSpawnManager] Initialized for runner: {runner.name}");
        return true;
    }

    /// <summary>
    /// Merges scene-owned prefab references into this runner-scoped persistent manager.
    /// Existing launcher-owned player and enemy references remain unchanged.
    /// </summary>
    public bool CopyReferencesFrom(NetworkSpawnManager configuredManager)
    {
        if (configuredManager == null || ReferenceEquals(configuredManager, this))
        {
            return false;
        }

        _lootContainerPrefab = configuredManager._lootContainerPrefab;
        _lockedChestPrefab = configuredManager._lockedChestPrefab;
        _lockedChestChancePercent = configuredManager._lockedChestChancePercent;
        _guaranteeFirstLockedChestForTesting = configuredManager._guaranteeFirstLockedChestForTesting;
        _coffinContainerPrefab = configuredManager._coffinContainerPrefab;
        _coffinContainerChancePercent = configuredManager._coffinContainerChancePercent;
        _breakablePrefab = configuredManager._breakablePrefab;
        _jarBreakablePrefab = configuredManager._jarBreakablePrefab;
        _jarBreakableChancePercent = configuredManager._jarBreakableChancePercent;
        _socketAltarPrefab = configuredManager._socketAltarPrefab;
        _lootCatalog = configuredManager._lootCatalog;
        _abilityCatalog = configuredManager._abilityCatalog;
        if (configuredManager._reconnectBudgetConfig != null)
        {
            _reconnectBudgetConfig = configuredManager._reconnectBudgetConfig;
        }
#if UNITY_EDITOR
        if (_reconnectBudgetConfig == null)
        {
            _reconnectBudgetConfig = UnityEditor.AssetDatabase.LoadAssetAtPath<ReconnectBudgetConfig>(
                "Assets/Scriptable Objects/ReconnectBudgetConfig.asset");
        }
#endif
        if (!_lootContainerPrefab.IsValid)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Scene manager '{configuredManager.name}' has no valid loot-container prefab. Loot groups will be skipped.",
                configuredManager);
            return false;
        }

        if (_lockedChestChancePercent > 0 && !_lockedChestPrefab.IsValid)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Scene manager '{configuredManager.name}' enables locked chests but has no valid locked-chest prefab. Loot groups will be skipped.",
                configuredManager);
            return false;
        }

        if (_coffinContainerChancePercent > 0 && !_coffinContainerPrefab.IsValid)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Scene manager '{configuredManager.name}' enables coffin containers but has no valid coffin prefab. Loot groups will be skipped.",
                configuredManager);
            return false;
        }

        if (_jarBreakableChancePercent > 0 && !_jarBreakablePrefab.IsValid)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Scene manager '{configuredManager.name}' enables jar breakables but has no valid jar prefab. Breakable groups will be skipped.",
                configuredManager);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Explicitly binds the match coordinator to this manager.
    /// </summary>
    public bool BindMatchController(NetworkMatchController coordinator)
    {
        if (_runner == null)
        {
            Debug.LogError("[NetworkSpawnManager] BindMatchController: Manager has not been initialized for a runner.");
            return false;
        }

        if (coordinator == null)
        {
            Debug.LogError("[NetworkSpawnManager] BindMatchController: Match coordinator is null.");
            return false;
        }

        if (coordinator.Runner != _runner)
        {
            Debug.LogError("[NetworkSpawnManager] BindMatchController: Coordinator belongs to a different runner.");
            return false;
        }

        if (_matchController != null && _matchController != coordinator)
        {
            Debug.LogError("[NetworkSpawnManager] BindMatchController: Another coordinator is already bound to this manager.");
            return false;
        }

        _matchController = coordinator;
        Debug.Log($"[NetworkSpawnManager] Coordinator bound successfully to runner {_runner.name}");
        return true;
    }

    /// <summary>
    /// Binds the Encounter registry hosted on the match controller prefab. Scene preparation and registry spawn happen in
    /// either order (a fresh raid prepares the scene first, a Host Migration restore may spawn the registry first); the
    /// registry receives the scene's rooms as soon as both exist (<see cref="TryBindEncounterRooms"/>).
    /// </summary>
    public bool BindEncounterRegistry(EncounterRegistry registry)
    {
        if (_runner == null)
        {
            Debug.LogError("[NetworkSpawnManager] BindEncounterRegistry: Manager has not been initialized for a runner.");
            return false;
        }

        if (registry == null)
        {
            Debug.LogError("[NetworkSpawnManager] BindEncounterRegistry: Encounter registry is null.");
            return false;
        }

        if (registry.Runner != _runner)
        {
            Debug.LogError("[NetworkSpawnManager] BindEncounterRegistry: Registry belongs to a different runner.");
            return false;
        }

        if (_encounterRegistry != null && _encounterRegistry != registry)
        {
            Debug.LogError("[NetworkSpawnManager] BindEncounterRegistry: Another Encounter registry is already bound to this manager.");
            return false;
        }

        _encounterRegistry = registry;
        TryBindEncounterRooms();
        return true;
    }

    public void UnbindEncounterRegistry(EncounterRegistry registry)
    {
        if (_encounterRegistry == registry)
        {
            _encounterRegistry = null;
        }
    }

    /// <summary>
    /// Publishes the configured scene's rooms to the bound registry when both are present, whichever came last. The
    /// room index in the registry is the room's position in <see cref="NetworkSpawnSceneConfiguration.EncounterRooms"/>.
    /// Only State Authority binds rooms; other peers read the replicated result.
    /// </summary>
    private void TryBindEncounterRooms()
    {
        if (_encounterRegistry == null || !_encounterRegistry.HasStateAuthority || _sceneSpawnPointConfiguration == null)
        {
            return;
        }

        IReadOnlyList<EncounterRoom> rooms = _sceneSpawnPointConfiguration.EncounterRooms;
        if (rooms == null || rooms.Count == 0)
        {
            // Both exist and there is nothing to bind: a restored registry would wait for a Configure that never comes.
            _encounterRegistry.DiscardUnadoptedRestore("the restored scene has no Encounter rooms");
            return;
        }

        var definitions = new List<EncounterRoomDefinition>(rooms.Count);
        foreach (EncounterRoom room in rooms)
        {
            if (room == null || !room.Id.IsValid)
            {
                Debug.LogError("[NetworkSpawnManager] The scene's Encounter rooms contain a null or invalid room; the Encounter registry was not bound.", this);
                _encounterRegistry.DiscardUnadoptedRestore("the scene's Encounter rooms contain a null or invalid room");
                return;
            }

            definitions.Add(new EncounterRoomDefinition(room.Id, room.LifecycleSettings));
        }

        _encounterRegistry.Configure(definitions);
    }

    /// <summary>Moves a room spawned at bootstrap to Active with the member keys of its enemies.</summary>
    public bool TryActivateEncounterRoom(EncounterId id, IReadOnlyList<uint> memberKeys, out string failure)
    {
        if (_encounterRegistry == null)
        {
            failure = $"{nameof(EncounterRegistry)} is not bound; compose it on the NetworkMatchController prefab.";
            return false;
        }

        if (!_encounterRegistry.IsConfigured)
        {
            failure = $"{nameof(EncounterRegistry)} has not bound the scene's Encounter rooms, so {id} cannot be activated.";
            return false;
        }

        if (!_encounterRegistry.TryActivate(id, memberKeys))
        {
            failure = $"{id} could not be activated: unknown room, invalid member keys or the room was already activated.";
            return false;
        }

        failure = null;
        return true;
    }

    /// <summary>
    /// Runtime reactivation of one Reactivable room (Doc 10 §9.2, TASK-330 T5). State Authority only; called by
    /// <see cref="EncounterRegistry"/> at its reactivation cadence with the room's index in the scene configuration.
    /// Measures the conditions the lifecycle cannot know (players in the generation zone, Spawn Population Budget), plans a new
    /// composition (seed = session seed + scene generation + EncounterId + cycle) and spawns it on distinct room markers through
    /// the same spawn path as the initial activation, then asks the registry to start the cycle. Reactivated enemies keep
    /// <see cref="Spawning.EnemyPopulationOrigin.Bootstrap"/>: they are room population, not pressure Reinforcements, so they use
    /// the global capacity but not the Reinforcement budget. A partial spawn activates the room with the enemies that spawned.
    /// <paramref name="detail"/> is only set when the outcome is worth logging.
    /// </summary>
    internal EncounterReactivationOutcome TryReactivateEncounterRoom(int roomIndex, bool phaseAllowsGeneration, int maxGlobalEnemies, out string detail)
    {
        detail = null;
        IReadOnlyList<EncounterRoom> rooms = _sceneSpawnPointConfiguration != null ? _sceneSpawnPointConfiguration.EncounterRooms : null;
        if (_runner == null || _encounterRegistry == null || !_encounterRegistry.IsConfigured || !_encounterRegistry.HasStateAuthority ||
            rooms == null || roomIndex < 0 || roomIndex >= rooms.Count || rooms[roomIndex] == null)
        {
            return EncounterReactivationOutcome.Blocked;
        }

        EncounterRoom room = rooms[roomIndex];
        EncounterId id = room.Id;
        if (!_encounterRegistry.TryGetStatus(id, out EncounterStatus status) || status.State != EncounterState.Reactivable)
        {
            return EncounterReactivationOutcome.Blocked;
        }

        // Cheap conditions first: the planner only runs for a room that could take at least its smallest composition.
        // Presence was measured once for the whole pass (RefreshEncounterPresence).
        bool playersInZone = EncounterZoneOccupancy.HasPlayerInside(room.GenerationZone, _encounterPresenceBuffer);
        int availableCapacity = PopulationTracker.GetAvailableGlobalCapacity(maxGlobalEnemies);
        EncounterReactivationContext minimal = EncounterReactivationRules.BuildContext(playersInZone, availableCapacity, room.Composition.MinEnemies, phaseAllowsGeneration);
        if (_encounterRegistry.EvaluateReactivation(id, minimal) != EncounterReactivationBlock.None)
        {
            return EncounterReactivationOutcome.Blocked;
        }

        if (!TryEnsureEnemyCandidates() || !EnsureLootSessionSeed(_runner))
        {
            detail = "Enemy prefabs or the authoritative session seed are unavailable.";
            return EncounterReactivationOutcome.SpawnFailed;
        }

        int cycle = status.ReactivationCount + 1;
        EncounterPlanResult plan = EncounterBootstrapPlanner.Plan(
            _enemyCandidates,
            DungeonEnvironment,
            room.Composition,
            room.SpawnPoints.Count,
            _lootSessionSeed,
            _currentSceneLoadGeneration,
            id,
            _reactivationAssignments,
            cycle,
            _postMvpEnemyFlags);

        if (plan == EncounterPlanResult.NoEncounter)
        {
            detail = $"Cycle {cycle}: the initial weighted validation decided the room has no Encounter. It stays Reactivable and is not retried (the seed would decide the same).";
            return EncounterReactivationOutcome.NoEncounter;
        }

        if (plan == EncounterPlanResult.Invalid)
        {
            detail = $"Cycle {cycle}: no valid composition for environment '{DungeonEnvironment}'. It stays Reactivable and is not retried.";
            return EncounterReactivationOutcome.InvalidComposition;
        }

        // The whole planned composition has to fit the Spawn Population Budget.
        EncounterReactivationContext planned = EncounterReactivationRules.BuildContext(playersInZone, availableCapacity, _reactivationAssignments.Count, phaseAllowsGeneration);
        if (_encounterRegistry.EvaluateReactivation(id, planned) != EncounterReactivationBlock.None)
        {
            return EncounterReactivationOutcome.Blocked;
        }

        int firstSpawnedIndex = _spawnedEnemies.Count;
        _reactivationMemberIndices.Clear();
        foreach (EncounterSpawnAssignment<NetworkPrefabRef> assignment in _reactivationAssignments)
        {
            if (!EncounterMemberKeyCodec.TryCompose(cycle, assignment.MemberKey, out uint memberKey))
            {
                continue;
            }

            if ((Test_ReactivationSpawnLimit < 0 || _reactivationMemberIndices.Count < Test_ReactivationSpawnLimit) &&
                SpawnSelectedEnemy(
                    _runner,
                    room.SpawnPoints[assignment.SpawnPointIndex],
                    Spawning.EnemyPopulationOrigin.Bootstrap,
                    disableLoot: false,
                    assignment.Candidate,
                    id.Value,
                    memberKey,
                    out _))
            {
                _reactivationMemberIndices.Add(assignment.MemberKey);
            }
        }

        int spawned = _reactivationMemberIndices.Count;
        int plannedCount = _reactivationAssignments.Count;
        if (spawned == 0)
        {
            detail = $"Cycle {cycle}: none of the {plannedCount} planned enemies could be spawned. It stays Reactivable and is retried after a backoff.";
            return EncounterReactivationOutcome.SpawnFailed;
        }

        // A composition below the room's MinEnemies is not an Encounter the room is authored for: no partial activation under it.
        if (spawned < room.Composition.MinEnemies)
        {
            DespawnEnemiesFrom(firstSpawnedIndex);
            detail = $"Cycle {cycle}: only {spawned} of {plannedCount} planned enemies could be spawned, below the room's MinEnemies ({room.Composition.MinEnemies}); " +
                     "they were despawned. It stays Reactivable, no reactivation is consumed, and it is retried after a backoff.";
            return EncounterReactivationOutcome.SpawnFailed;
        }

        Test_BeforeReactivationCommit?.Invoke();
        if (!_encounterRegistry.TryReactivate(id, planned, _reactivationMemberIndices))
        {
            DespawnEnemiesFrom(firstSpawnedIndex);
            detail = $"Cycle {cycle}: the {spawned} spawned enemies were despawned because the registry refused the reactivation. It stays Reactivable and is not retried.";
            return EncounterReactivationOutcome.ActivationRejected;
        }

        detail = spawned == plannedCount
            ? $"Cycle {cycle}: {spawned} enemies spawned."
            : $"Cycle {cycle}: only {spawned} of {plannedCount} planned enemies could be spawned; the room is Active with those.";
        return EncounterReactivationOutcome.Reactivated;
    }

    /// <summary>
    /// Measures where the raiding players are, once, for a reactivation pass. Must be called before
    /// <see cref="TryReactivateEncounterRoom"/> (the registry does it once per pass, only when a room is eligible).
    /// </summary>
    internal void RefreshEncounterPresence() => FillPlayerPresence(_encounterPresenceBuffer);

    private void FillPlayerPresence(List<EncounterPlayerPresence> buffer)
    {
        buffer.Clear();
        foreach (NetworkObject avatar in _spawnedAvatars.Values)
        {
            if (avatar == null || !avatar.IsValid)
            {
                continue;
            }

            // Dead avatars and participants that already left the Raid (Extracted, Defeated, Aborted: an extracted avatar is rebound
            // after a Host Migration) are not players to protect. Without a resolvable participant the avatar counts.
            bool isPresent = (!avatar.TryGetBehaviour(out CharacterBase character) || character.IsAlive) &&
                             (!avatar.TryGetBehaviour(out RaidAvatarParticipantLink link) ||
                              !link.TryResolveParticipant(out NetworkRaidParticipant participant) ||
                              participant.State == RaidParticipantState.Raiding);
            buffer.Add(new EncounterPlayerPresence(avatar.transform.position, isPresent));
        }
    }

    /// <summary>Despawns the enemies this manager spawned from <paramref name="firstIndex"/> on and forgets them.</summary>
    private void DespawnEnemiesFrom(int firstIndex)
    {
        for (int i = _spawnedEnemies.Count - 1; i >= firstIndex; i--)
        {
            NetworkObject enemy = _spawnedEnemies[i];
            _spawnedEnemies.RemoveAt(i);
            if (enemy != null && enemy.IsValid)
            {
                _runner.Despawn(enemy);
            }
        }
    }

    /// <summary>
    /// Configures spawn points and groups using the scene's spatial configuration.
    /// </summary>
    public void ConfigureForScene(NetworkSpawnSceneConfiguration config)
    {
        if (config == null) return;

        if (!config.Validate(out string error))
        {
            Debug.LogError($"[NetworkSpawnManager] Scene configuration validation failed: {error}");
            return;
        }

        // Validate that all spawn points belong strictly to the config's scene.
        if (config.PlayerSpawnAreas != null)
        {
            foreach (PlayerSpawnAreaDefinition area in config.PlayerSpawnAreas)
            {
                if (area?.SpawnPoints == null)
                {
                    continue;
                }

                foreach (Transform spawnPoint in area.SpawnPoints)
                {
                    if (spawnPoint != null && spawnPoint.gameObject.scene != config.gameObject.scene)
                    {
                        Debug.LogError($"[NetworkSpawnManager] Player spawn point '{spawnPoint.name}' does not belong to scene '{config.gameObject.scene.name}'. Spawning aborted.");
                        return;
                    }
                }
            }
        }

        if (config.SpawnGroups != null)
        {
            foreach (var definition in config.SpawnGroups)
            {
                if (definition != null && definition.SpawnPoints != null)
                {
                    foreach (var sp in definition.SpawnPoints)
                    {
                        if (sp != null && sp.gameObject.scene != config.gameObject.scene)
                        {
                            Debug.LogError($"[NetworkSpawnManager] Spawn point '{sp.name}' does not belong to scene '{config.gameObject.scene.name}'. Spawning aborted.");
                            return;
                        }
                    }
                }
            }
        }

        if (config.EncounterRooms != null)
        {
            foreach (EncounterRoom room in config.EncounterRooms)
            {
                if (room == null)
                {
                    continue;
                }

                foreach (Transform sp in room.SpawnPoints)
                {
                    if (sp != null && sp.gameObject.scene != config.gameObject.scene)
                    {
                        Debug.LogError($"[NetworkSpawnManager] Encounter room '{room.name}' spawn point '{sp.name}' does not belong to scene '{config.gameObject.scene.name}'. Spawning aborted.", room);
                        return;
                    }
                }
            }
        }

        _sceneSpawnPointConfiguration = config;
        _spawnPointLookup.Clear();
        _playerSpawnAreas = config.PlayerSpawnAreas;

        if (config.SpawnGroups != null)
        {
            Transform[] reinforcementPoints = null;
            Transform[] enemyPoints = null;

            foreach (var definition in config.SpawnGroups)
            {
                if (definition != null && definition.SpawnPoints != null)
                {
                    if (!_spawnPointLookup.ContainsKey(definition.Group))
                    {
                        // Markers owned by an Encounter room are spawned only by that room (TASK-330 hybrid).
                        Transform[] groupPoints = definition.Group == SpawnGroupType.Enemies
                            ? EncounterMarkerOwnership.ExcludeOwned(definition.SpawnPoints, config.EncounterRooms)
                            : definition.SpawnPoints;
                        _spawnPointLookup.Add(definition.Group, groupPoints);
                    }
                    if (definition.Group == SpawnGroupType.Reinforcements)
                    {
                        reinforcementPoints = definition.SpawnPoints;
                    }
                    else if (definition.Group == SpawnGroupType.Enemies)
                    {
                        enemyPoints = definition.SpawnPoints;
                    }
                }
            }

            if (reinforcementPoints != null)
            {
                if (!ReinforcementRegistry.Initialize(reinforcementPoints, enemyPoints, out var diagnostics))
                {
                    foreach (var diag in diagnostics)
                    {
                        Debug.LogError($"[NetworkSpawnManager] ReinforcementRegistry validation failed in scene '{config.gameObject.scene.name}': {diag}");
                    }
                }
            }
        }
        Debug.Log("[NetworkSpawnManager] Scene configuration applied successfully.");
        TryBindEncounterRooms();
    }

    public override void OnSceneLoadStart(NetworkRunner runner)
    {
        if (runner != _runner)
            return;

        // Invalidate previous scene configs and transforms immediately
        _spawnPointLookup.Clear();
        _playerSpawnAreas = null;
        _sceneSpawnPointConfiguration = null;
        _lootSpawnState.Clear();
        _breakableSpawnState.Clear();
        _socketAltarSpawnState.Clear();
        _usedEnemySpawnPoints.Clear();

        // Encounter state never carries over to another scene (TASK-330).
        if (_encounterRegistry != null)
        {
            _encounterRegistry.ResetForSceneChange();
        }

        // Increment scene load generation to build a unique load identity
        _currentSceneLoadGeneration++;
        _sceneLoadState = SceneLoadProcessingState.Pending;
        _sceneSpawnStatus = SceneSpawnConfigurationStatus.None;
        _spawnsBlocked = true;
        _initialRaidBootstrapState = InitialRaidBootstrapState.NotStarted;

        Debug.Log($"[NetworkSpawnManager] OnSceneLoadStart: Starting load generation {_currentSceneLoadGeneration} (State: {_sceneLoadState}). Blocked spawning and cleared spatial config.");
    }

    public override void OnSceneLoadDone(NetworkRunner runner)
    {
        if (runner != _runner)
            return;

        if (_startupContext.IsValid &&
            _startupContext.Mode == SessionStartupMode.HostMigrationResume)
        {
            SignalRosterChanged();
        }

        if (!runner.IsServer)
            return;

        int thisLoadIdentity = _currentSceneLoadGeneration;

        // Reject if not pending or already completed
        if (_sceneLoadState != SceneLoadProcessingState.Pending)
        {
            Debug.LogWarning($"[NetworkSpawnManager] OnSceneLoadDone: Load state is {_sceneLoadState} (expected Pending). Skipping duplicate spawn processing.");
            return;
        }

        if (thisLoadIdentity == _lastCompletedSceneLoadGeneration)
        {
            Debug.LogWarning($"[NetworkSpawnManager] OnSceneLoadDone: Generation {thisLoadIdentity} is already marked completed. Skipping.");
            return;
        }

        // Change state to Processing immediately to prevent concurrent callback execution
        _sceneLoadState = SceneLoadProcessingState.Processing;

        // Ensure runner has a valid SceneManager
        if (runner.SceneManager == null)
        {
            Debug.LogError("[NetworkSpawnManager] OnSceneLoadDone: runner.SceneManager is null. Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }

        // Resolve runnerScene
        Scene runnerScene = runner.SceneManager.MainRunnerScene;
        if (!runnerScene.IsValid() || !runnerScene.isLoaded || !runner.SceneManager.IsRunnerScene(runnerScene))
        {
            Debug.LogError($"[NetworkSpawnManager] OnSceneLoadDone: MainRunnerScene is invalid, not loaded, or not a runner scene. Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }

        // Find configurations strictly within root objects of the runnerScene and their children
        NetworkSpawnSceneConfiguration sceneConfig = null;
        NetworkSpawnManager configuredSceneManager = null;
        int configCount = 0;
        int configuredManagerCount = 0;
        try
        {
            GameObject[] rootObjects = runnerScene.GetRootGameObjects();
            foreach (var go in rootObjects)
            {
                if (go == null) continue;
                var configsInRoot = go.GetComponentsInChildren<NetworkSpawnSceneConfiguration>(true);
                foreach (var c in configsInRoot)
                {
                    if (c != null)
                    {
                        sceneConfig = c;
                        configCount++;
                    }
                }

                var managersInRoot = go.GetComponentsInChildren<NetworkSpawnManager>(true);
                foreach (NetworkSpawnManager manager in managersInRoot)
                {
                    if (manager != null && !ReferenceEquals(manager, this) && manager.gameObject.scene == runnerScene)
                    {
                        configuredSceneManager = manager;
                        configuredManagerCount++;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[NetworkSpawnManager] Exception resolving scene configurations: {ex.Message}. Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }

        // Apply explicit scene spawning policy
        if (configCount == 0)
        {
            // Cero configuraciones: no asumimos éxito. Tratamos como inválida/falla (política no declarada).
            Debug.LogError($"[NetworkSpawnManager] Scene '{runnerScene.name}' does not contain any NetworkSpawnSceneConfiguration. Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }
        else if (configCount > 1)
        {
            Debug.LogError($"[NetworkSpawnManager] Multiple NetworkSpawnSceneConfiguration components found in scene '{runnerScene.name}'! Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }

        // Validate and apply configuration
        if (sceneConfig.gameObject.scene != runnerScene)
        {
            Debug.LogError($"[NetworkSpawnManager] Config '{sceneConfig.name}' belongs to a different scene. Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }

        if (configuredManagerCount > 1)
        {
            Debug.LogError($"[NetworkSpawnManager] Multiple scene-configured NetworkSpawnManager components found in '{runnerScene.name}'. Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }

        if (configuredSceneManager != null)
        {
            CopyReferencesFrom(configuredSceneManager);
            Destroy(configuredSceneManager);
        }

        if (!sceneConfig.Validate(out string validationError))
        {
            Debug.LogError($"[NetworkSpawnManager] Scene configuration validation failed: {validationError}. Spawning aborted.");
            FailSceneLoadPipeline();
            return;
        }

        // Determine spawn configuration status
        if (sceneConfig.SpawnPointPolicy == SceneSpawnPointPolicy.NotRequired)
        {
            _sceneSpawnStatus = SceneSpawnConfigurationStatus.SpawnPointsNotRequired;
            _spawnPointLookup.Clear();
            _playerSpawnAreas = null;
            _sceneSpawnPointConfiguration = null;
            if (_encounterRegistry != null)
            {
                _encounterRegistry.DiscardUnadoptedRestore("the restored scene does not require spawn points, so it has no Encounter rooms");
            }

            Debug.Log($"[NetworkSpawnManager] Scene '{runnerScene.name}' loaded. Scene does not require configured spawn points.");
        }
        else
        {
            _sceneSpawnStatus = SceneSpawnConfigurationStatus.SpawnPointsReady;
            ConfigureForScene(sceneConfig);
            if (_startupContext.Mode == SessionStartupMode.FreshSession &&
                !TryValidatePlayerSpawnPreflight(out string playerSpawnFailure))
            {
                Debug.LogError($"[NetworkSpawnManager] Player spawn preflight failed: {playerSpawnFailure}");
                FailSceneLoadPipeline();
                return;
            }
        }

        // Start processing spawns
        try
        {
            // Scene loading prepares spatial state and admits already-registered players.
            // Initial PvPvE content is deliberately deferred until Start Raid.
            if (_startupContext.Mode == SessionStartupMode.FreshSession &&
                _sceneSpawnStatus == SceneSpawnConfigurationStatus.SpawnPointsReady)
            {
                foreach (PlayerRef player in runner.ActivePlayers)
                {
                    if (_admittedPlayers.Contains(player))
                    {
                        SpawnPlayer(runner, player);
                    }
                }
            }

            if (_startupContext.ShouldExecuteInitialSceneBootstrap)
            {
                // Mark scene preparation complete. Initial PvPvE content is not part of this callback.
                _lastCompletedSceneLoadGeneration = thisLoadIdentity;
                _sceneLoadState = SceneLoadProcessingState.Completed;
                _spawnsBlocked = false;
                Debug.Log($"[NetworkSpawnManager] OnSceneLoadDone: Load generation {thisLoadIdentity} prepared successfully (Status: {_sceneSpawnStatus}). Participant spawns unblocked; initial PvPvE bootstrap is pending Start Raid.");
            }
            else
            {
                _resumedScenePipelineReady = true;
                TryAdvanceHostMigrationRestoreState();
                Debug.Log($"[NetworkSpawnManager] OnSceneLoadDone: Scene load pipeline ready. Awaiting Host Migration Restore. Spawns remain blocked.");
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[NetworkSpawnManager] Exception during spawn processing: {ex.Message}");
            FailSceneLoadPipeline();
        }
    }

    /// <summary>
    /// Builds the pathfinding grid once, before any enemy spawns, so that EnemyPathfindingNavigator can request
    /// paths from the first tick. It blocks the Host for seconds: with a Client connected, that plus the initial
    /// spawn can exceed Fusion's connection timeout, so a fresh Host builds it before opening the session (FIX-17).
    /// Only the server builds the grid.
    /// </summary>
    public void BuildPathfindingGrid()
    {
        if (_runner == null || !_runner.IsServer)
        {
            return;
        }

        PathfindingGrid pathfindingGrid = UnityEngine.Object.FindFirstObjectByType<PathfindingGrid>();
        if (pathfindingGrid == null || pathfindingGrid.IsBuilt)
        {
            return;
        }

        // SyncTransforms ensures CompositeCollider2D and TilemapCollider2D
        // are fully generated before the OverlapBox walkability queries run.
        Physics2D.SyncTransforms();
        pathfindingGrid.Build();
    }

    /// <summary>
    /// Executes the one-time initial PvPvE content bootstrap after the authoritative
    /// match has entered Starting. Scene preparation and participant spawning are
    /// intentionally completed before this method is called.
    /// </summary>
    public bool TryExecuteInitialRaidBootstrap(out string failure)
    {
        failure = null;
        if (_runner == null || !_runner.IsServer)
        {
            failure = "Initial raid bootstrap requires the active server runner.";
            return false;
        }

        if (_startupContext.Mode != SessionStartupMode.FreshSession)
        {
            failure = "Host Migration Resume cannot execute a fresh raid bootstrap.";
            return false;
        }

        if (_matchController == null || _matchController.Phase != NetworkMatchController.MatchPhase.Starting)
        {
            failure = "Initial raid bootstrap requires the match to be in Starting.";
            return false;
        }

        if (!IsScenePrepared)
        {
            failure = "Initial raid bootstrap requires a prepared Gameplay scene.";
            return false;
        }

        if (_initialRaidBootstrapState != InitialRaidBootstrapState.NotStarted)
        {
            failure = $"Initial raid bootstrap is already {_initialRaidBootstrapState}.";
            return false;
        }

        _initialRaidBootstrapState = InitialRaidBootstrapState.Running;
        try
        {
            // The launcher already built it before opening the session, unless the scene was not ready yet.
            BuildPathfindingGrid();

            // Doc 24 §3.1 / TASK-355: Select active breakable floor sites (e.g. 6 of 12) once on fresh Raid start.
            int breakableSeed = _runner != null ? unchecked((int)_runner.Tick.Raw ^ UnityEngine.Random.Range(1, int.MaxValue)) : 1;
            NetworkBreakableFloor.SelectExpeditionActiveSitesAuthoritative(breakableSeed);

            if (_sceneSpawnPointConfiguration?.SpawnGroups == null)
            {
                _initialRaidBootstrapState = InitialRaidBootstrapState.Completed;
                return true;
            }

            foreach (SpawnGroupDefinition group in _sceneSpawnPointConfiguration.SpawnGroups)
            {
                if (group == null)
                {
                    continue;
                }

                switch (InitialSpawnGroupPolicy.Resolve(group.Group))
                {
                    case InitialSpawnGroupPolicy.SpawnKind.Enemies:
                        int remainingBudget = group.ThreatBudget > 0 ? group.ThreatBudget : int.MaxValue;
                        int groupAmount = _spawnPointLookup.TryGetValue(group.Group, out Transform[] groupPoints) && group.SpawnPoints != null
                            ? EncounterMarkerOwnership.EffectiveGroupAmount(group.Amount, group.SpawnPoints.Length, groupPoints.Length)
                            : group.Amount;
                        for (int index = 0; index < groupAmount; index++)
                        {
                            if (remainingBudget <= 0)
                            {
                                break;
                            }

                            if (!SpawnEnemy(_runner, group.Group, Spawning.EnemyPopulationOrigin.Bootstrap, remainingBudget, out int spawnedCost))
                            {
                                if (group.ThreatBudget > 0 && remainingBudget < EnemyThreatCost.DefaultCost)
                                {
                                    break;
                                }

                                failure = $"Enemy bootstrap failed for group '{group.Group}'.";
                                _initialRaidBootstrapState = InitialRaidBootstrapState.Failed;
                                return false;
                            }

                            remainingBudget -= spawnedCost;
                        }
                        break;
                    case InitialSpawnGroupPolicy.SpawnKind.LootContainers:
                        if (!SpawnConfiguredLootContainers(_runner, group))
                        {
                            failure = $"Loot bootstrap failed for group '{group.Group}'.";
                            _initialRaidBootstrapState = InitialRaidBootstrapState.Failed;
                            return false;
                        }
                        break;
                    case InitialSpawnGroupPolicy.SpawnKind.Breakables:
                        if (!SpawnConfiguredBreakables(_runner, group))
                        {
                            failure = $"Breakables bootstrap failed for group '{group.Group}'.";
                            _initialRaidBootstrapState = InitialRaidBootstrapState.Failed;
                            return false;
                        }
                        break;
                    case InitialSpawnGroupPolicy.SpawnKind.ReinforcementPoints:
                        // Silently skipped during bootstrap. They are consumed by the dynamic reinforcement director.
                        break;
                    case InitialSpawnGroupPolicy.SpawnKind.SocketAltar:
                        // One roll per Raid over the points of every Altar group: it runs once after this loop.
                        break;
                    default:
                        Debug.LogWarning(
                            $"[NetworkSpawnManager] Initial spawning for group '{group.Group}' is not implemented. The group was skipped.",
                            this);
                        break;
                }
            }

            // TASK-349 S1: the Altar is rolled here and only here. This pass runs once per Raid and a resumed (Host Migration)
            // runner refuses it, so the new Host never rolls again; its Altar, if any, comes back by state copy.
            if (!SpawnConfiguredSocketAltar(_runner, _sceneSpawnPointConfiguration.SpawnGroups))
            {
                failure = "Socket Altar bootstrap failed.";
                _initialRaidBootstrapState = InitialRaidBootstrapState.Failed;
                return false;
            }

            if (!TrySpawnEncounterRooms(out failure))
            {
                _initialRaidBootstrapState = InitialRaidBootstrapState.Failed;
                return false;
            }

            _initialRaidBootstrapState = InitialRaidBootstrapState.Completed;
            Debug.Log("[NetworkSpawnManager] Initial PvPvE bootstrap completed successfully.", this);
            return true;
        }
        catch (Exception exception)
        {
            _initialRaidBootstrapState = InitialRaidBootstrapState.Failed;
            failure = exception.Message;
            Debug.LogException(exception, this);
            return false;
        }
    }

    private void FailSceneLoadPipeline()
    {
        _sceneSpawnStatus = SceneSpawnConfigurationStatus.Invalid;
        _sceneLoadState = SceneLoadProcessingState.Failed;
        _spawnsBlocked = true;
        _spawnPointLookup.Clear();
        _playerSpawnAreas = null;
        _sceneSpawnPointConfiguration = null;
        CompleteHostMigration(
            HostMigrationCompletionStatus.Failure,
            "The resumed scene load pipeline failed.");
    }

    /// <summary>
    /// Waits for this replacement runner's snapshot restore and runtime rebind pipeline
    /// to reach a one-shot terminal state.
    /// </summary>
    internal async Task<HostMigrationCompletionResult> WaitForHostMigrationCompletionAsync(
        TimeSpan timeout)
    {
        return await WaitForHostMigrationCompletionAsync(timeout, CancellationToken.None);
    }

    internal async Task<HostMigrationCompletionResult> WaitForHostMigrationCompletionAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        TaskCompletionSource<HostMigrationCompletionResult> completion =
            _hostMigrationCompletion;
        if (completion == null)
        {
            return new HostMigrationCompletionResult(
                HostMigrationCompletionStatus.Failure,
                "This spawn manager was not initialized for Host Migration Resume.");
        }

        if (completion.Task.IsCompleted)
        {
            return await completion.Task;
        }

        if (timeout <= TimeSpan.Zero)
        {
            completion.TrySetResult(CreateHostMigrationTimeoutResult());
            return await completion.Task;
        }

        long lifecycleDeadline = System.Diagnostics.Stopwatch.GetTimestamp() +
            (long)(timeout.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        while (!completion.Task.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Open)
            {
                TimeSpan remaining = GetRemaining(lifecycleDeadline);
                TimeSpan recoveryWindow = remaining < HostMigrationReconnectWindow
                    ? remaining
                    : HostMigrationReconnectWindow;
                await RunHostMigrationRecoveryWindowAsync(
                    recoveryWindow,
                    lifecycleDeadline,
                    cancellationToken);
                continue;
            }

            TimeSpan wait = GetRemaining(lifecycleDeadline);
            if (wait <= TimeSpan.Zero)
            {
                completion.TrySetResult(CreateHostMigrationTimeoutResult());
                break;
            }

            Task rosterChanged = GetRosterChangedTask();
            Task delay = Task.Delay(wait, cancellationToken);
            await Task.WhenAny(completion.Task, rosterChanged, delay);
        }

        return await completion.Task;
    }

    internal async Task WaitForHostMigrationRecoveryWindowOpenAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (_hostMigrationCompletion == null || _runner == null || !_runner.IsServer)
        {
            throw new InvalidOperationException(
                "Only a replacement server can await the recovery window.");
        }

        long deadline = System.Diagnostics.Stopwatch.GetTimestamp() +
            (long)(timeout.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        while (_hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Inactive)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan remaining = GetRemaining(deadline);
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException(
                    "Snapshot restore did not open the recovery window within the restore budget.");
            }

            Task changed = GetRosterChangedTask();
            Task delay = Task.Delay(remaining, cancellationToken);
            await Task.WhenAny(_hostMigrationCompletion.Task, changed, delay);
        }

        if (_hostMigrationRecoveryState != HostMigrationRecoveryWindowState.Open &&
            _hostMigrationRecoveryState != HostMigrationRecoveryWindowState.Closed)
        {
            HostMigrationCompletionResult completion =
                _hostMigrationCompletion.Task.IsCompleted
                    ? await _hostMigrationCompletion.Task
                    : default;
            throw new InvalidOperationException(
                $"Snapshot restore could not open recovery. State={_hostMigrationRecoveryState}. " +
                completion.Details);
        }
    }

    public void ReportSnapshotRestoreResult(
        bool success,
        IReadOnlyDictionary<ProfileId, NetworkObject> restoredParticipants = null)
    {
        if (_snapshotRestoreReported)
        {
            Debug.LogWarning("[NetworkSpawnManager] Snapshot restore result already reported. Ignoring duplicate.");
            return;
        }

        _snapshotRestoreReported = true;
        _snapshotRestoreSucceeded = success;
        _restoredParticipantsAwaitingRebind = restoredParticipants;
        Debug.Log(
            $"[HM-MULTI] Snapshot restore reported. Success={success}.",
            this);
        TryAdvanceHostMigrationRestoreState(restoredParticipants);
    }

    private void TryAdvanceHostMigrationRestoreState(
        IReadOnlyDictionary<ProfileId, NetworkObject> restoredParticipants = null)
    {
        if (_sceneLoadState == SceneLoadProcessingState.Failed || _sceneLoadState == SceneLoadProcessingState.HostMigrationRestoreFailed)
            return;
        if (_hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Failed)
            return;

        restoredParticipants ??= _restoredParticipantsAwaitingRebind;

        if (_snapshotRestoreReported && !_snapshotRestoreSucceeded)
        {
            _sceneLoadState = SceneLoadProcessingState.HostMigrationRestoreFailed;
            _spawnsBlocked = true;
            Debug.LogError("[NetworkSpawnManager] Host Migration Restore failed.");
            CompleteHostMigration(
                HostMigrationCompletionStatus.Failure,
                "Snapshot restoration reported failure.");
            _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Failed;
            SignalRosterChanged();
            return;
        }

        if (!_resumedScenePipelineReady || !_snapshotRestoreReported)
        {
            if (_sceneLoadState != SceneLoadProcessingState.Pending &&
                _sceneLoadState != SceneLoadProcessingState.Processing)
            {
                _sceneLoadState = SceneLoadProcessingState.AwaitingHostMigrationRestore;
            }
            _spawnsBlocked = true;
            return;
        }

        if (_snapshotRestoreSucceeded)
        {
            try
            {
                _sceneLoadState = SceneLoadProcessingState.SnapshotRestoredAwaitingRuntimeRebind;
                InitializeHostMigrationRoster(restoredParticipants);
                _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Open;
                DrainEarlyHostMigrationReconnects();
                SignalRosterChanged();
                Debug.Log(
                    $"[HM-MULTI] Recovery window opened. " +
                    $"Eligible={_hostMigrationEligibleProfiles.Count}, " +
                    $"Recovered={_hostMigrationRecoveredProfiles.Count}.",
                    this);
            }
            catch (Exception exception)
            {
                _sceneLoadState = SceneLoadProcessingState.HostMigrationRestoreFailed;
                _spawnsBlocked = true;
                Debug.LogException(exception, this);
                CompleteHostMigration(
                    HostMigrationCompletionStatus.Failure,
                    $"Runtime rebind failed: {exception.Message}");
                _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Failed;
                SignalRosterChanged();
            }
        }
        else
        {
            _sceneLoadState = SceneLoadProcessingState.HostMigrationRestoreFailed;
            _spawnsBlocked = true;
            Debug.LogError("[NetworkSpawnManager] Host Migration Restore failed.");
            CompleteHostMigration(
                HostMigrationCompletionStatus.Failure,
                "Snapshot restoration reported failure.");
            _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Failed;
            SignalRosterChanged();
        }
    }

    private void ClearPendingHostMigrationRebindData()
    {
        _restoredParticipantsAwaitingRebind = null;
    }

    private void ClearHostMigrationRoster()
    {
        _earlyHostMigrationReconnects.Clear();
        _restoredHostMigrationParticipants.Clear();
        _hostMigrationEligibleProfiles.Clear();
        _hostMigrationUnresolvedProfiles.Clear();
        _hostMigrationDepartedTerminalProfiles.Clear();
        _hostMigrationRetainedProfiles.Clear();
        _hostMigrationRecoveredProfiles.Clear();
        _hostMigrationSnapshotHadRaidingParticipant = false;
        _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Inactive;
        _hostMigrationRosterChanged = CreateRosterSignal();
        ClearPendingHostMigrationRebindData();
    }

    private async Task RunHostMigrationRecoveryWindowAsync(
        TimeSpan recoveryWindow,
        long lifecycleDeadline,
        CancellationToken cancellationToken)
    {
        long recoveryDeadline = System.Diagnostics.Stopwatch.GetTimestamp() +
            (long)(recoveryWindow.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);

        while (_hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Open)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (AreAllEligibleProfilesRecovered())
            {
                SealHostMigrationRoster();
                return;
            }

            long effectiveDeadline = Math.Min(recoveryDeadline, lifecycleDeadline);
            TimeSpan remaining = GetRemaining(effectiveDeadline);
            if (remaining <= TimeSpan.Zero)
            {
                SealHostMigrationRoster();
                return;
            }

            Task rosterChanged = GetRosterChangedTask();
            Task delay = Task.Delay(remaining, cancellationToken);
            await Task.WhenAny(rosterChanged, delay);
        }
    }

    private void InitializeHostMigrationRoster(
        IReadOnlyDictionary<ProfileId, NetworkObject> restoredParticipants)
    {
        if (_runner == null || !_runner.IsServer || _matchController == null ||
            _launchContext == null || restoredParticipants == null)
        {
            throw new InvalidOperationException(
                "Host Migration roster requires the replacement server, MatchController, launch context, and restored participants.");
        }

        string generationId = _matchController.RaidGenerationId.ToString();
        if (string.IsNullOrWhiteSpace(generationId))
        {
            throw new InvalidOperationException("Restored RaidGenerationId is invalid.");
        }

        _restoredHostMigrationParticipants.Clear();
        _hostMigrationEligibleProfiles.Clear();
        _hostMigrationUnresolvedProfiles.Clear();
        _hostMigrationDepartedTerminalProfiles.Clear();
        _hostMigrationRetainedProfiles.Clear();
        _hostMigrationRecoveredProfiles.Clear();
        _hostMigrationSnapshotHadRaidingParticipant = false;
        RecordReplacementHost();
        var restoredAvatarIds = new HashSet<NetworkId>();

        foreach (KeyValuePair<ProfileId, NetworkObject> pair in restoredParticipants)
        {
            ProfileId profileId = pair.Key;
            NetworkObject participantObject = pair.Value;
            if (!profileId.IsValid || participantObject == null ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                !string.Equals(
                    participant.RaidGenerationId.ToString(),
                    generationId,
                    StringComparison.Ordinal) ||
                !RaidSessionRules.ContainsProfile(_launchContext.ParticipantProfileIds, profileId) ||
                !_restoredHostMigrationParticipants.TryAdd(profileId, participantObject))
            {
                throw new InvalidOperationException(
                    $"Restored participant '{profileId}' is duplicated or inconsistent with the Raid generation.");
            }

            if (participant.State == RaidParticipantState.Raiding &&
                (!participant.TryResolveCurrentAvatar(out NetworkObject restoredAvatar) ||
                 restoredAvatar == null ||
                 !restoredAvatarIds.Add(restoredAvatar.Id)))
            {
                throw new InvalidOperationException(
                    $"Restored Raiding participant '{profileId}' has a missing or duplicated avatar.");
            }

            bool extractionCommitPending =
                HostMigrationRetentionPolicy.IsExtractionCommitPending(
                    participant.State,
                    participant.ExtractionExperiencePhase);
            bool completedTerminalState =
                (participant.State == RaidParticipantState.Extracted && !extractionCommitPending) ||
                participant.State == RaidParticipantState.Aborted;
            bool terminal = participant.IsReturnAuthorized || completedTerminalState;
            _hostMigrationSnapshotHadRaidingParticipant |=
                participant.State == RaidParticipantState.Raiding;

            if (IsDepartedHostProfile(profileId))
            {
                if (HostMigrationRosterPolicy.ClassifyHistoricHost(
                        participant.State,
                        participant.FinalizationCause,
                        participant.IsReturnAuthorized) ==
                    HistoricHostRosterClass.DepartedTerminal)
                {
                    // FIX-50: the outgoing Host resolved its own exit before handing off.
                    _hostMigrationDepartedTerminalProfiles.Add(profileId);
                    _controlledReturns.MarkTerminal(
                        new ControlledReturnKey(profileId.Value, generationId));
                }
                else
                {
                    _hostMigrationUnresolvedProfiles.Add(profileId);
                }

                continue;
            }

            bool hasConnectivity = participantObject.TryGetBehaviour(
                out RaidParticipantConnectivity connectivity);
            if (hasConnectivity &&
                HostMigrationRetentionPolicy.Classify(
                    participant.State,
                    participant.IsReturnAuthorized,
                    connectivity.IsDisconnected,
                    connectivity.RemainingBudgetTicks,
                    connectivity.IsAbsenceConfirmed,
                    participant.ExtractionExperiencePhase) ==
                HostMigrationParticipantDisposition.Retain)
            {
                // FIX-51: a disconnected Raider with budget left survives the handoff; the budget
                // stays paused until the roster is sealed.
                _hostMigrationRetainedProfiles.Add(profileId);
                _disconnectedRegistry.Retain(participantObject);
                Debug.Log(
                    $"[HM-MULTI] FIX-51 re-retained disconnected participant. ProfileId={profileId}, " +
                    $"RemainingBudgetTicks={connectivity.RemainingBudgetTicks}.",
                    this);
            }
            else if (IsHostMigrationRecoveryEligible(
                    profileId,
                    _hostMigrationSourceHostProfileId,
                    participant.State,
                    participant.IsReturnAuthorized,
                    terminalKnown: terminal,
                    extractionCommitPending: extractionCommitPending))
            {
                _hostMigrationEligibleProfiles.Add(profileId);
                _hostMigrationUnresolvedProfiles.Add(profileId);
                if (extractionCommitPending)
                {
                    Debug.Log(
                        $"[HM-MULTI] FIX-51 Extracted participant with pending commit is recoverable. " +
                        $"ProfileId={profileId}, ExtractionPhase={participant.ExtractionExperiencePhase}.",
                        this);
                }
            }
            else
            {
                _hostMigrationUnresolvedProfiles.Add(profileId);
                _controlledReturns.MarkTerminal(
                    new ControlledReturnKey(profileId.Value, generationId));
            }
        }
    }

    /// <summary>Longest time a restored participant has to reconnect before the roster is sealed without it.</summary>
    internal static readonly TimeSpan HostMigrationReconnectWindow = TimeSpan.FromSeconds(30);

    /// <summary>The profile that currently runs the Raid: the last replacement Host, or the Host frozen at launch.</summary>
    internal ProfileId OperationalHostProfileId =>
        HostMigrationRosterPolicy.ResolveOperationalHost(
            _launchContext,
            _matchController != null && _matchController.Object != null && _matchController.Object.IsValid
                ? _matchController.OperationalHostParticipantId
                : default);

    /// <summary>
    /// Keeps the Host the snapshot came from, then replaces it with this peer so that a later migration knows who departed. It is
    /// written before the seal because an automatic snapshot can be taken during the recovery window.
    /// </summary>
    private void RecordReplacementHost()
    {
        _hostMigrationSourceHostProfileId = OperationalHostProfileId;
        if (!RaidParticipantIdAssignment.TryResolve(
                _launchContext.ParticipantProfileIds,
                _launchContext.LocalProfileId,
                out RaidParticipantId replacementHost))
        {
            throw new InvalidOperationException("The replacement Host has no participant identity in the frozen roster.");
        }

        _matchController.SetOperationalHost(replacementHost);
    }

    /// <summary>
    /// A previous Host never rejoins through the recovery window. The frozen Host also counts after a chained migration: it can still
    /// be in the snapshot when the intermediate Host dropped before sealing its roster.
    /// </summary>
    private bool IsDepartedHostProfile(ProfileId profileId) =>
        profileId.IsValid &&
        (profileId == _launchContext.HostProfileId || profileId == _hostMigrationSourceHostProfileId);

    internal static bool IsLootableCorpse(NetworkObject body) =>
        body.TryGetBehaviour(out NetworkLootContainer container) && container.IsInitialized && container.IsAvailable;

    internal static bool IsHostMigrationRecoveryEligible(
        ProfileId profileId,
        ProfileId oldHostProfileId,
        RaidParticipantState state,
        bool isReturnAuthorized,
        bool terminalKnown,
        bool extractionCommitPending = false)
    {
        if (!profileId.IsValid || profileId == oldHostProfileId || terminalKnown)
        {
            return false;
        }

        if (state == RaidParticipantState.Raiding || state == RaidParticipantState.Defeated)
        {
            return !isReturnAuthorized;
        }

        if (state == RaidParticipantState.Extracted && extractionCommitPending)
        {
            return !isReturnAuthorized;
        }

        if (state == RaidParticipantState.Extracted || state == RaidParticipantState.Aborted)
        {
            return isReturnAuthorized;
        }

        return false;
    }

    private bool AreAllEligibleProfilesRecovered()
    {
        foreach (ProfileId profileId in _hostMigrationEligibleProfiles)
        {
            if (!_hostMigrationRecoveredProfiles.ContainsKey(profileId))
            {
                return false;
            }
        }

        return true;
    }

    private void DrainEarlyHostMigrationReconnects()
    {
        if (_hostMigrationRecoveryState != HostMigrationRecoveryWindowState.Open)
        {
            return;
        }

        var arrivals = new List<KeyValuePair<ProfileId, PlayerRef>>(
            _earlyHostMigrationReconnects);
        for (int index = 0; index < arrivals.Count; index++)
        {
            KeyValuePair<ProfileId, PlayerRef> arrival = arrivals[index];
            if (!TryRebindHostMigrationProfile(arrival.Key, arrival.Value) &&
                !_hostMigrationEligibleProfiles.Contains(arrival.Key) &&
                !_hostMigrationRetainedProfiles.Contains(arrival.Key))
            {
                _earlyHostMigrationReconnects.Remove(arrival.Key);
                if (arrival.Value != _runner.LocalPlayer)
                {
                    _runner.Disconnect(arrival.Value);
                }
            }
        }
    }

    private bool TryRebindHostMigrationProfile(ProfileId profileId, PlayerRef player)
    {
        bool isRetained = _hostMigrationRetainedProfiles.Contains(profileId) &&
            !_hostMigrationRecoveredProfiles.ContainsKey(profileId);
        if (_hostMigrationRecoveryState != HostMigrationRecoveryWindowState.Open ||
            (!isRetained &&
             (!_hostMigrationEligibleProfiles.Contains(profileId) ||
              !_hostMigrationUnresolvedProfiles.Contains(profileId))) ||
            !_restoredHostMigrationParticipants.TryGetValue(
                profileId,
                out NetworkObject participantObject) ||
            participantObject == null ||
            !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
        {
            return false;
        }

        foreach (KeyValuePair<ProfileId, PlayerRef> recovered in _hostMigrationRecoveredProfiles)
        {
            if (recovered.Value == player && recovered.Key != profileId)
            {
                return false;
            }
        }

        if (!TryBindRetainedParticipant(profileId, player, participantObject, participant))
        {
            return false;
        }

        _hostMigrationRecoveredProfiles[profileId] = player;
        _hostMigrationUnresolvedProfiles.Remove(profileId);
        _earlyHostMigrationReconnects.Remove(profileId);
        if (isRetained)
        {
            _disconnectedRegistry.Remove(profileId);
        }

        return true;
    }

    private void SealHostMigrationRoster()
    {
        if (_hostMigrationRecoveryState != HostMigrationRecoveryWindowState.Open)
        {
            return;
        }

        _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Sealing;
        try
        {
            ReconcileRecoveredProfilesWithActivePlayers();
            LogRetainedProfilesSkippedAtSeal();
            FinalizeUnrecoveredHostMigrationProfiles();
            ReleaseDepartedTerminalHostMigrationProfiles();
            if (!ValidateSealedHostMigrationRoster(out string failure))
            {
                throw new InvalidOperationException(failure);
            }

            _earlyHostMigrationReconnects.Clear();
            _hostMigrationUnresolvedProfiles.Clear();
            _sceneLoadState = SceneLoadProcessingState.Completed;
            _spawnsBlocked = false;

            // Rebuild the pathfinding grid for the replacement host so that enemies
            // can navigate immediately after migration. The grid is not networked state;
            // it is reconstructed locally from scene geometry on the new host.
            PathfindingGrid pathfindingGrid = UnityEngine.Object.FindFirstObjectByType<PathfindingGrid>();
            if (pathfindingGrid != null)
            {
                Physics2D.SyncTransforms();
                if (!pathfindingGrid.IsBuilt)
                {
                    pathfindingGrid.Build();
                }
                pathfindingGrid.ReconcileElevationTopology();
            }

            // The session gate (UpdateMatchSessionGate) owns IsOpen after the seal.
            _runner.SessionInfo.IsVisible = false;
            _matchController.RestoreHostMigrationParticipantObservation(
                _hostMigrationSnapshotHadRaidingParticipant);
            // FIX-51: stay joinable while a retained participant may still reconnect.
            UpdateMatchSessionGate();
            _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Closed;
            ClearPendingHostMigrationRebindData();
            CompleteHostMigration(
                HostMigrationCompletionStatus.Success,
                "Snapshot restored, recovery roster sealed, and runtime mappings rebound.");
            Debug.Log("[HM-MULTI] Recovery roster sealed successfully.", this);
        }
        catch (Exception exception)
        {
            _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Failed;
            _spawnsBlocked = true;
            Debug.LogException(exception, this);
            CompleteHostMigration(
                HostMigrationCompletionStatus.Failure,
                $"Recovery roster sealing failed: {exception.Message}");
        }
        finally
        {
            SignalRosterChanged();
        }
    }

    private void LogRetainedProfilesSkippedAtSeal()
    {
        foreach (ProfileId profileId in _hostMigrationRetainedProfiles)
        {
            if (_hostMigrationRecoveredProfiles.ContainsKey(profileId) ||
                !_restoredHostMigrationParticipants.TryGetValue(
                    profileId,
                    out NetworkObject participantObject) ||
                participantObject == null ||
                !participantObject.TryGetBehaviour(out RaidParticipantConnectivity connectivity))
            {
                continue;
            }

            Debug.Log(
                $"[HM-MULTI] FIX-51 retained participant skipped at seal (not finalized). " +
                $"ProfileId={profileId}, RemainingBudgetTicks={connectivity.RemainingBudgetTicks}.",
                this);
        }
    }

    private void ReconcileRecoveredProfilesWithActivePlayers()
    {
        var activePlayers = new HashSet<PlayerRef>(_runner.ActivePlayers);
        var recovered = new List<KeyValuePair<ProfileId, PlayerRef>>(
            _hostMigrationRecoveredProfiles);
        for (int index = 0; index < recovered.Count; index++)
        {
            ProfileId profileId = recovered[index].Key;
            PlayerRef player = recovered[index].Value;
            NetworkObject expected = _restoredHostMigrationParticipants[profileId];
            if (!expected.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                !HostMigrationRetentionPolicy.IsRecoveredStateValid(
                    participant.State,
                    participant.IsReturnAuthorized))
            {
                RemoveRecoveredHostMigrationProfile(profileId, player, requeue: false);
                _hostMigrationEligibleProfiles.Remove(profileId);
                _hostMigrationUnresolvedProfiles.Add(profileId);
                continue;
            }

            bool playerObjectMatches =
                _runner.TryGetPlayerObject(player, out NetworkObject actual) &&
                actual == expected;
            if (!IsRecoveredMappingCurrent(
                    player,
                    activePlayers,
                    playerObjectMatches))
            {
                RemoveRecoveredHostMigrationProfile(profileId, player, requeue: true);
            }
        }
    }

    internal static bool IsRecoveredMappingCurrent(
        PlayerRef player,
        ISet<PlayerRef> activePlayers,
        bool playerObjectMatches)
    {
        return !player.IsNone && activePlayers != null &&
               activePlayers.Contains(player) && playerObjectMatches;
    }

    private void FinalizeUnrecoveredHostMigrationProfiles()
    {
        var unresolved = new List<ProfileId>(_hostMigrationUnresolvedProfiles);
        string generationId = _matchController.RaidGenerationId.ToString();
        for (int index = 0; index < unresolved.Count; index++)
        {
            ProfileId profileId = unresolved[index];
            if (!_restoredHostMigrationParticipants.TryGetValue(
                    profileId,
                    out NetworkObject participantObject) ||
                participantObject == null ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
            {
                throw new InvalidOperationException(
                    $"Unrecovered participant '{profileId}' is missing during sealing.");
            }

            if (HostMigrationRetentionPolicy.ClassifyUnrecoveredAtSeal(
                    participant.State,
                    participant.ExtractionExperiencePhase,
                    IsDepartedHostProfile(profileId)) ==
                HostMigrationUnrecoveredSealAction.KeepObjectsTerminal)
            {
                // FIX-51: same rule as a non-migration disconnect of an Extracted participant whose
                // commit is pending: authority is cleared and the objects are kept, never despawned.
                if (participant.TryResolveCurrentAvatar(out NetworkObject pendingAvatar) &&
                    pendingAvatar != null && !pendingAvatar.InputAuthority.IsNone)
                {
                    pendingAvatar.AssignInputAuthority(PlayerRef.None);
                }

                participantObject.AssignInputAuthority(PlayerRef.None);
                _controlledReturns.MarkTerminal(
                    new ControlledReturnKey(profileId.Value, generationId));
                _restoredHostMigrationParticipants.Remove(profileId);
                _retainedPendingExtractionParticipants[profileId] = participantObject;
                if (pendingAvatar != null)
                {
                    _retainedPendingExtractionAvatars[profileId] = pendingAvatar;
                }
                Debug.LogWarning(
                    $"[HM-MULTI] FIX-51 unrecovered Extracted participant kept without despawn. " +
                    $"ProfileId={profileId}, ExtractionPhase={participant.ExtractionExperiencePhase}.",
                    this);
                continue;
            }

            NetworkObject avatar = null;
            participant.TryResolveCurrentAvatar(out avatar);
            if (avatar == null && participant.State != RaidParticipantState.Defeated)
            {
                TryFindLinkedAvatarOrCorpse(participantObject.Id, out avatar);
            }

            NetworkObject defeatedCorpse = null;
            if (participant.State == RaidParticipantState.Defeated &&
                (!TryFindLinkedAvatarOrCorpse(participantObject.Id, out defeatedCorpse) ||
                 defeatedCorpse == null ||
                 !defeatedCorpse.HasStateAuthority ||
                 defeatedCorpse.InputAuthority != PlayerRef.None ||
                 defeatedCorpse.GetComponent<NetworkLootContainer>() == null))
            {
                throw new InvalidOperationException(
                    $"Unrecovered Defeated profile '{profileId}' has no authoritative lootable corpse.");
            }

            if (participant.State == RaidParticipantState.Raiding && avatar != null)
            {
                _runner.Despawn(avatar);
                avatar = null;
            }

            if (participant.State == RaidParticipantState.Raiding)
            {
                PlayerExpeditionProgressionFinalizationResult progressionResult =
                    participant.TryFinalizeDefinitiveDisconnectAfterMaterialClosure();
                if (!progressionResult.IsCompleted)
                {
                    throw new InvalidOperationException(
                        $"Unrecovered Raiding participant '{profileId}' could not finalize " +
                        $"Progression ({progressionResult.Status}).");
                }
            }

            RaidParticipantState finalizedState = participant.State;

            participantObject.AssignInputAuthority(PlayerRef.None);
            if (avatar != null)
            {
                avatar.AssignInputAuthority(PlayerRef.None);
            }

            _controlledReturns.MarkTerminal(
                new ControlledReturnKey(profileId.Value, generationId));

            // TASK-403: a body that already became a lootable corpse (an Abandon) belongs to the room, as after a normal departure.
            if (finalizedState != RaidParticipantState.Defeated && avatar != null && !IsLootableCorpse(avatar))
            {
                _runner.Despawn(avatar);
            }

            _runner.Despawn(participantObject);
            _restoredHostMigrationParticipants.Remove(profileId);

            Debug.Log(
                $"[HM-MULTI] Unrecovered participant finalized. ProfileId={profileId}, " +
                $"State={finalizedState}.",
                this);
        }
    }

    /// <summary>
    /// Releases an outgoing Host that already resolved its exit, following the client departure
    /// rule: its participant object goes away, while its corpse (if any) stays lootable and the
    /// persisted result is not re-finalized or aborted.
    /// </summary>
    private void ReleaseDepartedTerminalHostMigrationProfiles()
    {
        foreach (ProfileId profileId in _hostMigrationDepartedTerminalProfiles)
        {
            if (!_restoredHostMigrationParticipants.TryGetValue(
                    profileId,
                    out NetworkObject participantObject) ||
                participantObject == null)
            {
                continue;
            }

            if (TryFindLinkedAvatarOrCorpse(participantObject.Id, out NetworkObject body) &&
                body != null && !body.InputAuthority.IsNone)
            {
                body.AssignInputAuthority(PlayerRef.None);
            }

            _runner.Despawn(participantObject);
            _restoredHostMigrationParticipants.Remove(profileId);
            Debug.Log(
                $"[HM-MULTI] Departed Host released without re-finalization. ProfileId={profileId}.",
                this);
        }

        _hostMigrationDepartedTerminalProfiles.Clear();
    }

    private bool ValidateSealedHostMigrationRoster(out string failure)
    {
        var activePlayers = new HashSet<PlayerRef>(_runner.ActivePlayers);
        foreach (KeyValuePair<ProfileId, PlayerRef> recovered in _hostMigrationRecoveredProfiles)
        {
            if (!activePlayers.Contains(recovered.Value) ||
                !_restoredHostMigrationParticipants.TryGetValue(
                    recovered.Key,
                    out NetworkObject participantObject) ||
                participantObject == null ||
                !_runner.TryGetPlayerObject(recovered.Value, out NetworkObject playerObject) ||
                playerObject != participantObject ||
                participantObject.InputAuthority != recovered.Value ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
            {
                failure = $"Recovered profile '{recovered.Key}' has an invalid PlayerObject mapping.";
                return false;
            }

            if (!HostMigrationRetentionPolicy.IsRecoveredStateValid(
                    participant.State,
                    participant.IsReturnAuthorized))
            {
                failure = $"Recovered profile '{recovered.Key}' is terminal and cannot remain operational.";
                return false;
            }

            if (participant.State == RaidParticipantState.Raiding &&
                (!participant.TryResolveCurrentAvatar(out NetworkObject avatar) ||
                 avatar == null || avatar.InputAuthority != recovered.Value))
            {
                failure = $"Recovered Raiding profile '{recovered.Key}' has invalid avatar authority.";
                return false;
            }

            if (participant.State == RaidParticipantState.Extracted &&
                participant.TryResolveCurrentAvatar(out NetworkObject extractedAvatar) &&
                extractedAvatar != null && extractedAvatar.InputAuthority != recovered.Value)
            {
                failure = $"Recovered Extracted profile '{recovered.Key}' has invalid avatar authority.";
                return false;
            }

            if (participant.State == RaidParticipantState.Defeated &&
                (!TryFindLinkedAvatarOrCorpse(participantObject.Id, out NetworkObject corpse) ||
                 corpse == null || !corpse.HasStateAuthority ||
                 corpse.InputAuthority != PlayerRef.None ||
                 corpse.GetComponent<NetworkLootContainer>() == null))
            {
                failure = $"Recovered Defeated profile '{recovered.Key}' has an invalid corpse or loot authority.";
                return false;
            }
        }

        foreach (KeyValuePair<ProfileId, NetworkObject> restored in
                 _restoredHostMigrationParticipants)
        {
            if (restored.Value != null &&
                restored.Value.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                participant.State == RaidParticipantState.Raiding &&
                !_hostMigrationRetainedProfiles.Contains(restored.Key) &&
                !_hostMigrationRecoveredProfiles.ContainsKey(restored.Key))
            {
                failure = $"Raiding profile '{restored.Key}' has no recovered peer.";
                return false;
            }
        }

        failure = null;
        return true;
    }

    /// <summary>
    /// A retained participant that rebound during the window and dropped again returns to the
    /// retained set with its remaining (still paused) budget instead of being finalized at seal.
    /// </summary>
    private void ReRetainHostMigrationProfile(ProfileId profileId)
    {
        if (!_restoredHostMigrationParticipants.TryGetValue(
                profileId,
                out NetworkObject participantObject) ||
            participantObject == null ||
            !participantObject.TryGetBehaviour(out RaidParticipantConnectivity connectivity))
        {
            return;
        }

        connectivity.IsDisconnected = true;
        _disconnectedRegistry.Retain(participantObject);
        _hostMigrationUnresolvedProfiles.Remove(profileId);
        Debug.Log(
            $"[HM-MULTI] FIX-51 re-retained disconnected participant. ProfileId={profileId}, " +
            $"RemainingBudgetTicks={connectivity.RemainingBudgetTicks}.",
            this);
    }

    private void RemoveRecoveredHostMigrationProfile(
        ProfileId profileId,
        PlayerRef player,
        bool requeue)
    {
        if (_restoredHostMigrationParticipants.TryGetValue(
                profileId,
                out NetworkObject participantObject) &&
            participantObject != null)
        {
            if (participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                participant.TryResolveCurrentAvatar(out NetworkObject avatar) &&
                avatar != null)
            {
                avatar.AssignInputAuthority(PlayerRef.None);
            }

            participantObject.AssignInputAuthority(PlayerRef.None);
        }

        if (!player.IsNone)
        {
            bool playerIsActive = false;
            foreach (PlayerRef activePlayer in _runner.ActivePlayers)
            {
                if (activePlayer == player)
                {
                    playerIsActive = true;
                    break;
                }
            }

            if (playerIsActive &&
                _runner.TryGetPlayerObject(player, out NetworkObject mappedObject) &&
                mappedObject != null)
            {
                _runner.SetPlayerObject(player, null);
            }

            _admittedPlayers.Remove(player);
            _spawnedPlayers.Remove(player);
            _spawnedAvatars.Remove(player);
            _admissionData.Remove(player);
        }

        _admittedProfiles.Remove(profileId.Value);
        _hostMigrationRecoveredProfiles.Remove(profileId);
        if (requeue && _hostMigrationEligibleProfiles.Contains(profileId))
        {
            _hostMigrationUnresolvedProfiles.Add(profileId);
        }

        SignalRosterChanged();
    }

    private void TryBindRecoveredLocalPresentation(
        ProfileId profileId,
        PlayerRef player,
        NetworkRaidParticipant participant)
    {
        if (player != _runner.LocalPlayer || participant == null)
        {
            return;
        }

        NetworkObject presentationObject = null;
        if (participant.State == RaidParticipantState.Raiding)
        {
            participant.TryResolveCurrentAvatar(out presentationObject);
        }
        else if (participant.State == RaidParticipantState.Defeated)
        {
            TryFindLinkedAvatarOrCorpse(participant.Object.Id, out presentationObject);
        }

        if (presentationObject == null)
        {
            return;
        }

        presentationObject.GetComponent<LocalPlayerCameraBinder>()?.TryBindAsLocalPlayer();
        presentationObject.GetComponent<LocalPlayerHudBinder>()?.TryBindAsLocalPlayer();
        Debug.Log($"[HM-MULTI] Local presentation rebound. ProfileId={profileId}.", this);
    }

    private bool TryFindLinkedAvatarOrCorpse(
        NetworkId participantId,
        out NetworkObject linkedObject)
    {
        linkedObject = null;
        _cleanupBuffer.Clear();
        _runner.GetAllNetworkObjects(_cleanupBuffer);
        for (int index = 0; index < _cleanupBuffer.Count; index++)
        {
            NetworkObject candidate = _cleanupBuffer[index];
            if (candidate != null &&
                candidate.TryGetBehaviour(out RaidAvatarParticipantLink link) &&
                link.ParticipantId == participantId)
            {
                linkedObject = candidate;
                _cleanupBuffer.Clear();
                return true;
            }
        }

        _cleanupBuffer.Clear();
        return false;
    }

    private static TimeSpan GetRemaining(long deadline)
    {
        long remainingTicks = deadline - System.Diagnostics.Stopwatch.GetTimestamp();
        return remainingTicks <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(
                (double)remainingTicks / System.Diagnostics.Stopwatch.Frequency);
    }

    /// <summary>
    /// Waits for the replacement Client's replicated PlayerObject mapping without
    /// participating in server snapshot restore or authoritative completion.
    /// </summary>
    internal async Task WaitForLocalHostMigrationRecoveryAsync(
        ProfileId expectedProfileId,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (_runner == null || _runner.IsServer || !expectedProfileId.IsValid)
        {
            throw new InvalidOperationException(
                "Local Client recovery requires a running non-server replacement and a valid ProfileId.");
        }

        long deadline = System.Diagnostics.Stopwatch.GetTimestamp() +
            (long)(timeout.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        while (!TryValidateAndBindLocalHostMigrationRecovery(
                   expectedProfileId,
                   out string failure))
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan remaining = GetRemaining(deadline);
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException(
                    $"Replacement Client local recovery timed out. {failure}");
            }

            Task changed = GetRosterChangedTask();
            Task timeoutTask = Task.Delay(remaining, cancellationToken);
            await Task.WhenAny(changed, timeoutTask);
        }
    }

    internal bool TryValidateAndBindLocalHostMigrationRecovery(
        ProfileId expectedProfileId,
        out string failure)
    {
        if (_runner == null || !_runner.IsRunning || _runner.IsServer ||
            _runner.LocalPlayer.IsNone ||
            !_runner.TryGetPlayerObject(
                _runner.LocalPlayer,
                out NetworkObject participantObject) ||
            participantObject == null ||
            !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
        {
            failure = "Local PlayerObject/participant has not replicated yet.";
            return false;
        }

        if (participant.ProfileId.ToString() != expectedProfileId.Value ||
            participantObject.InputAuthority != _runner.LocalPlayer ||
            _matchController == null ||
            !string.Equals(
                participant.RaidGenerationId.ToString(),
                _matchController.RaidGenerationId.ToString(),
                StringComparison.Ordinal))
        {
            failure = "Local ProfileId, generation, or participant authority is inconsistent.";
            return false;
        }

        if (participant.State == RaidParticipantState.Raiding &&
            (!participant.TryResolveCurrentAvatar(out NetworkObject avatar) ||
             avatar == null || avatar.InputAuthority != _runner.LocalPlayer))
        {
            failure = "Local Raiding avatar authority has not replicated yet.";
            return false;
        }

        if (participant.State == RaidParticipantState.Extracted &&
            participant.TryResolveCurrentAvatar(out NetworkObject extractedAvatar) &&
            extractedAvatar != null && extractedAvatar.InputAuthority != _runner.LocalPlayer)
        {
            failure = "Local Extracted avatar authority has not replicated yet.";
            return false;
        }

        if (!HostMigrationRetentionPolicy.IsRecoveredStateValid(
                participant.State,
                participant.IsReturnAuthorized))
        {
            failure = $"Local participant is terminal ({participant.State}).";
            return false;
        }

        TryBindRecoveredLocalPresentation(expectedProfileId, _runner.LocalPlayer, participant);
        failure = null;
        return true;
    }

    public override void OnObjectEnterAOI(
        NetworkRunner runner,
        NetworkObject networkObject,
        PlayerRef player)
    {
        if (runner == _runner &&
            _startupContext.IsValid &&
            _startupContext.Mode == SessionStartupMode.HostMigrationResume &&
            !runner.IsServer)
        {
            SignalRosterChanged();
        }
    }

    private Task GetRosterChangedTask()
    {
        if (_hostMigrationRosterChanged == null ||
            _hostMigrationRosterChanged.Task.IsCompleted)
        {
            _hostMigrationRosterChanged = CreateRosterSignal();
        }

        return _hostMigrationRosterChanged.Task;
    }

    private void SignalRosterChanged()
    {
        _hostMigrationRosterChanged?.TrySetResult(true);
    }

    private static TaskCompletionSource<bool> CreateRosterSignal()
    {
        return new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void CompleteHostMigration(
        HostMigrationCompletionStatus status,
        string details)
    {
        TaskCompletionSource<HostMigrationCompletionResult> completion =
            _hostMigrationCompletion;
        if (completion == null)
        {
            return;
        }

        var result = new HostMigrationCompletionResult(status, details);
        if (!completion.TrySetResult(result))
        {
            Debug.LogWarning(
                $"[HM-MULTI] Ignored duplicate migration completion. " +
                $"Attempted={status}, Existing={completion.Task.Result.Status}.",
                this);
            return;
        }

        Debug.Log(
            $"[HM-MULTI] Runtime rebind completion={status}. {details}",
            this);
    }

    private HostMigrationCompletionResult CreateHostMigrationTimeoutResult()
    {
        Scene runnerScene = _runner != null && _runner.SceneManager != null
            ? _runner.SceneManager.MainRunnerScene
            : default;
        string sceneState = runnerScene.IsValid()
            ? $"{runnerScene.name}:loaded={runnerScene.isLoaded}"
            : "unavailable";
        string matchPhase = "unavailable";
        if (_matchController != null && _matchController.Object != null &&
            _matchController.Object.IsValid)
        {
            matchPhase = _matchController.Phase.ToString();
        }

        string details =
            $"RunnerRunning={_runner != null && _runner.IsRunning}, " +
            $"RunnerServer={_runner != null && _runner.IsServer}, " +
            $"Scene={sceneState}, " +
            $"SnapshotReported={_snapshotRestoreReported}, " +
            $"SnapshotSucceeded={_snapshotRestoreSucceeded}, " +
            $"RebindState={_sceneLoadState}, MatchPhase={matchPhase}.";
        return new HostMigrationCompletionResult(
            HostMigrationCompletionStatus.Timeout,
            details);
    }

    public override void OnConnectRequest(
        NetworkRunner runner,
        NetworkRunnerCallbackArgs.ConnectRequest request,
        byte[] token)
    {
        // [AUDIT] Log every connect request received by the Host
        RaidAdmissionTicket auditTicket = default;
        bool tokenValid = _launchContext != null && TryValidateRaidAdmissionHandshake(token, out auditTicket);
        string auditProfileId = tokenValid ? auditTicket.ProfileId.Value : "n/a";
        Debug.Log(
            $"[AUDIT][NetworkSpawnManager.OnConnectRequest] RemoteAddress={request.RemoteAddress}. " +
            $"IsServer={runner.IsServer}. LaunchContextPresent={_launchContext != null}. " +
            $"TokenValid={tokenValid}. " +
            $"AdmittedProfileId={auditProfileId}. " +
            $"MatchPhase={_matchController?.Phase}. " +
            $"MatchControllerPresent={_matchController != null}.",
            this);


        if (!runner.IsServer || runner != _runner)
            return;

        if (UsesHostMigrationArrivalBoundary)
        {
            if (_hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Sealing ||
                _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Failed ||
                _launchContext == null ||
                !TryValidateEarlyHostMigrationToken(
                    token,
                    out ProfileId migrationProfileId) ||
                IsDepartedHostProfile(migrationProfileId))
            {
                Debug.LogWarning(
                    "[HM-MULTI] Refusing reconnect outside the open recovery boundary or for an invalid profile.",
                    this);
                request.Refuse();
            }

            return;
        }

        if (TryValidateReconnectToken(token, out RaidReconnectPayload reconnectPayload))
        {
            var returnKey = new ControlledReturnKey(reconnectPayload.ProfileId.Value, reconnectPayload.RaidGenerationId);
            TryResolveRetainedReconnectParticipant(
                reconnectPayload,
                out _,
                out NetworkRaidParticipant participant);
            RaidReconnectAdmissionDecision admission = RaidReconnectAdmissionRules.EvaluateConnectionRequest(
                _controlledReturns.IsTerminal(in returnKey),
                participant != null ? participant.State : (RaidParticipantState?)null,
                DoesReconnectGenerationMatch(participant, reconnectPayload));
            if (admission == RaidReconnectAdmissionDecision.Reject)
            {
                Debug.LogWarning($"[NetworkSpawnManager] Refusing reconnect request: invalid, terminal or not retained profile {reconnectPayload.ProfileId.Value}.");
                request.Refuse();
            }
            else
            {
                Debug.Log($"[NetworkSpawnManager] Accepting reconnect request for profile {reconnectPayload.ProfileId.Value} ({admission}).");
            }
            return;
        }

        if (_launchContext != null && !TryValidateRaidAdmissionHandshake(token, out _))
        {
            Debug.LogWarning("[NetworkSpawnManager] Refusing connection request with an invalid raid admission token.");
            request.Refuse();
            return;
        }

        bool allowJoin = _matchController != null &&
                         _matchController.Phase == NetworkMatchController.MatchPhase.WaitingForPlayers;

        if (!allowJoin)
        {
            Debug.LogWarning($"[NetworkSpawnManager] Refusing connection request from {request.RemoteAddress} because the match has already started (Phase: {_matchController?.Phase}) and it's not a valid Host Migration window.");
            request.Refuse();
        }
    }

    public override void OnPlayerJoined(NetworkRunner runner, PlayerRef player)
    {
        Debug.Log($"PlayerJoined: {player}");

        if (_startupContext.IsValid && _startupContext.Mode == SessionStartupMode.HostMigrationResume)
        {
            Debug.Log($"[HM-MULTI] Replacement player joined: PlayerRef={player}.", this);
        }

        if (!runner.IsServer || runner != _runner)
        {
            if (runner == _runner &&
                _startupContext.IsValid &&
                _startupContext.Mode == SessionStartupMode.HostMigrationResume)
            {
                SignalRosterChanged();
            }

            return;
        }

        TraceAdmission(
            "PlayerJoined",
            player,
            detail: $"local={player == runner.LocalPlayer} matchController={(_matchController != null)} " +
                    $"phase={(_matchController != null ? _matchController.Phase.ToString() : "none")} " +
                    $"registered={_admittedPlayers.Contains(player)}");

        if (UsesHostMigrationArrivalBoundary)
        {
            HandleHostMigrationPlayerJoined(runner, player);
            return;
        }

        // Reject remote connections if coordinator is not ready
        if (_matchController == null)
        {
            if (player == runner.LocalPlayer)
            {
                Debug.Log("[NetworkSpawnManager] OnPlayerJoined: Coordinator not ready, deferring local Host admission.");
                return;
            }
            else
            {
                Debug.LogWarning("[NetworkSpawnManager] OnPlayerJoined: Coordinator not ready. Disconnecting remote player.");
                TraceAdmission("DisconnectIssued", player, detail: "reason=coordinator_not_ready");
                runner.Disconnect(player);
                return;
            }
        }

        // Try to admit player
        if (TryAdmitPlayer(runner, player))
        {
            if (_spawnedPlayers.ContainsKey(player))
            {
                Debug.Log($"[NetworkSpawnManager] Player {player} joined and is already spawned (restored). Skipping SpawnPlayer.");
            }
            else if (_admissionData.ContainsKey(player))
            {
                if (!SpawnPlayer(runner, player))
                {
                    RemoveAdmissionRecord(player);
                    if (player != runner.LocalPlayer)
                    {
                        TraceAdmission("DisconnectIssued", player, detail: "reason=spawn_failed");
                        runner.Disconnect(player);
                    }
                }
            }
            else
            {
                TraceAdmission(
                    "AwaitingPayload",
                    player,
                    AdmittedProfileOf(player),
                    "remote player registered; no payload processed yet");
                Debug.Log($"[NetworkSpawnManager] Remote player {player} admitted via ticket. Awaiting admission RPC payload before spawn.");
            }

            return;
        }

        if (player != runner.LocalPlayer)
        {
            Debug.LogWarning($"[NetworkSpawnManager] Disconnecting player {player} after admission was rejected.");
            Debug.Log($"[HM-MULTI] FIX-51 reconnect/admission rejected; Host disconnects PlayerRef={player}.", this);
            TraceAdmission("DisconnectIssued", player, detail: "reason=admission_rejected_on_join");
            runner.Disconnect(player);
        }
        else
        {
            Debug.LogError("[NetworkSpawnManager] Local Host admission was rejected.");
        }
    }

    public bool TryAdmitPlayer(NetworkRunner runner, PlayerRef player)
    {
        if (!runner.IsServer || runner != _runner)
            return false;

        if (player.IsNone)
            return false;

        if (UsesHostMigrationArrivalBoundary)
        {
            return false;
        }

        if (_matchController == null)
            return false;

        byte[] token = runner.GetPlayerConnectionToken(player);
        if (TryValidateReconnectToken(token, out RaidReconnectPayload reconnectPayload))
        {
            if (TryHandleReconnectArrival(player, reconnectPayload))
            {
                return true;
            }
            return false;
        }

        if (!TryGetJoinData(runner, player, out PlayerJoinData joinData))
        {
            TraceAdmission("AdmissionRejected", player, detail: "reason=join_data_unavailable");
            return false;
        }

        RaidAdmissionData admission = default;
        bool hasFullAdmission = false;
        if (_launchContext != null)
        {
            if (player == runner.LocalPlayer)
            {
                LocalPlayerJoinContext localContext = runner.GetComponent<LocalPlayerJoinContext>();
                if (localContext != null && localContext.HasRaidAdmission && IsRaidAdmissionValid(localContext.RaidAdmission))
                {
                    // The local Host is the State Authority: its own session name is trusted.
                    admission = localContext.RaidAdmission.WithDisplayName(
                        ApplicationAuthContext.Instance != null
                            ? ApplicationAuthContext.Instance.CharacterName
                            : null);
                    hasFullAdmission = true;
                }
                else
                {
                    Debug.LogWarning("[NetworkSpawnManager] Local Host is missing valid admission data.");
                    TraceAdmission("AdmissionRejected", player, joinData.ProfileId.Value, "reason=local_host_admission_missing");
                    return false;
                }
            }
            else
            {
                // In case full admission token was sent directly (e.g. unit tests)
                if (RaidAdmissionDataCodec.TryDecode(token, _lootCatalog, out admission) &&
                    IsRaidAdmissionValid(admission) &&
                    admission.TryProjectLoadout(
                        _lootCatalog,
                        LocalProfileSnapshot.MaxLoadoutSlots,
                        out _, out _,
                        out _) &&
                    PreparedAbilityLoadout.TryValidateAdmission(
                        admission.PreparedAbilities,
                        admission.CharacterAttributes,
                        _abilityCatalog,
                        out _))
                {
                    hasFullAdmission = true;
                }
            }
        }

        var admissionKey = new ControlledReturnKey(
            joinData.ProfileId.Value,
            _matchController.RaidGenerationId.ToString());
        if (_controlledReturns.IsTerminal(in admissionKey))
        {
            Debug.LogWarning($"[NetworkSpawnManager] Rejected departed profile '{joinData.ProfileId.Value}' from re-entering this raid.");
            TraceAdmission("AdmissionRejected", player, joinData.ProfileId.Value, "reason=profile_departed");
            return false;
        }

        if (_admittedPlayers.Contains(player))
            return true;

        string profileKey = joinData.ProfileId.Value;
        if (_admittedProfiles.TryGetValue(profileKey, out PlayerRef admittedProfilePlayer) && admittedProfilePlayer != player)
        {
            Debug.LogWarning($"[NetworkSpawnManager] Rejected duplicate admitted profile '{profileKey}'.");
            TraceAdmission("AdmissionRejected", player, profileKey, "reason=duplicate_profile");
            return false;
        }

        bool admissionPhaseIsOpen = _matchController.Phase == NetworkMatchController.MatchPhase.WaitingForPlayers;
        if (!admissionPhaseIsOpen)
        {
            TraceAdmission("AdmissionRejected", player, profileKey, $"reason=admission_phase_closed phase={_matchController.Phase}");
            return false;
        }

        _admittedPlayers.Add(player);
        _admittedProfiles[profileKey] = player;
        if (hasFullAdmission)
        {
            _admissionData[player] = admission;
        }
        Debug.Log($"[NetworkSpawnManager] Player {player} registered as an admitted participant (hasFullAdmission={hasFullAdmission}).");
        TraceAdmission("AdmissionRegistered", player, profileKey, $"hasFullAdmission={hasFullAdmission}");
        return true;
    }

    private void HandleHostMigrationPlayerJoined(NetworkRunner runner, PlayerRef player)
    {
        bool acceptingArrivals =
            _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Inactive ||
            _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Open;
        if (!acceptingArrivals)
        {
            if (player != runner.LocalPlayer)
            {
                runner.Disconnect(player);
            }

            return;
        }

        if (TryGetJoinData(runner, player, out PlayerJoinData resolvedJoinData) &&
            _hostMigrationRecoveredProfiles.TryGetValue(
                resolvedJoinData.ProfileId,
                out PlayerRef recoveredPlayer))
        {
            if (recoveredPlayer == player)
            {
                SignalRosterChanged();
                return;
            }

            if (player != runner.LocalPlayer)
            {
                runner.Disconnect(player);
            }
            else
            {
                FailHostMigrationRecovery(
                    "Local replacement arrival conflicts with an already recovered ProfileId.");
            }

            return;
        }

        if (!TryGetJoinData(runner, player, out PlayerJoinData joinData) ||
            !joinData.ProfileId.IsValid ||
            _launchContext == null ||
            IsDepartedHostProfile(joinData.ProfileId) ||
            !RaidSessionRules.ContainsProfile(
                _launchContext.ParticipantProfileIds,
                joinData.ProfileId) ||
            (_earlyHostMigrationReconnects.TryGetValue(
                 joinData.ProfileId,
                 out PlayerRef existingPlayer) && existingPlayer != player))
        {
            Debug.LogWarning(
                $"[HM-MULTI] Rejected replacement arrival PlayerRef={player}.",
                this);
            if (player != runner.LocalPlayer)
            {
                runner.Disconnect(player);
            }
            else
            {
                FailHostMigrationRecovery(
                    "Local replacement arrival has invalid recovery identity data.");
            }

            return;
        }

        _earlyHostMigrationReconnects[joinData.ProfileId] = player;
        if (_hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Open)
        {
            TryRebindHostMigrationProfile(joinData.ProfileId, player);
        }

        Debug.Log(
            $"[HM-MULTI] Queued recovery arrival ProfileId={joinData.ProfileId.Value}, PlayerRef={player}, State={_hostMigrationRecoveryState}.",
            this);
        SignalRosterChanged();
    }

    private void FailHostMigrationRecovery(string details)
    {
        _hostMigrationRecoveryState = HostMigrationRecoveryWindowState.Failed;
        _spawnsBlocked = true;
        CompleteHostMigration(HostMigrationCompletionStatus.Failure, details);
        SignalRosterChanged();
    }

    public void NotifyPendingReconnectCharacterDefeated(NetworkObject obj)
    {
        if (obj == null || !IsHostMigrationRecoveryInProgress ||
            !obj.TryGetBehaviour(out RaidAvatarParticipantLink link) ||
            !link.TryResolveParticipant(out NetworkRaidParticipant participant))
        {
            return;
        }

        ProfileId profileId = new ProfileId(participant.ProfileId.ToString());
        if (_hostMigrationRecoveredProfiles.TryGetValue(
                profileId,
                out PlayerRef player))
        {
            _spawnedAvatars.Remove(player);
        }

        // Defeat changes the recovered shape from avatar gameplay authority to
        // participant-only spectator authority while preserving the corpse object.
        SignalRosterChanged();
    }

    internal void NotifyHostMigrationAuthorityChanged()
    {
        if (_startupContext.IsValid &&
            _startupContext.Mode == SessionStartupMode.HostMigrationResume)
        {
            SignalRosterChanged();
        }
    }

    public HostBootstrapResult TryBootstrapHost(
        NetworkRunner runner,
        NetworkMatchController matchController)
    {
        if (runner == null || _runner != runner)
            return HostBootstrapResult.InvalidRunner;

        if (!runner.IsServer)
            return HostBootstrapResult.NoAuthority;

        if (runner.LocalPlayer.IsNone)
            return HostBootstrapResult.InvalidRunner;

        if (matchController == null || matchController.Phase != NetworkMatchController.MatchPhase.WaitingForPlayers)
            return HostBootstrapResult.InvalidCoordinator;

        // Try to admit the Host player idempotently
        if (!TryAdmitPlayer(runner, runner.LocalPlayer))
            return HostBootstrapResult.AdmissionFailed;

        // If Host character is already spawned, bootstrap is complete
        if (_spawnedPlayers.ContainsKey(runner.LocalPlayer))
            return HostBootstrapResult.BootstrapCompleted;

        // Verify if we have a valid completed loading state and spatial configuration
        if (_spawnsBlocked || _sceneLoadState != SceneLoadProcessingState.Completed || _sceneSpawnStatus != SceneSpawnConfigurationStatus.SpawnPointsReady)
        {
            Debug.Log("[NetworkSpawnManager] Host admitted, but player spawn is pending scene load.");
            return HostBootstrapResult.HostAdmittedSpawnPending;
        }

        // Spawn points are configured, spawn immediately
        if (!SpawnPlayer(runner, runner.LocalPlayer))
        {
            RemoveAdmissionRecord(runner.LocalPlayer);
            return HostBootstrapResult.AdmissionFailed;
        }
        if (_spawnedPlayers.ContainsKey(runner.LocalPlayer))
        {
            return HostBootstrapResult.BootstrapCompleted;
        }

        return HostBootstrapResult.HostAdmittedSpawnPending;
    }

    private bool TryGetJoinData(
        NetworkRunner runner,
        PlayerRef player,
        out PlayerJoinData joinData)
    {
        byte[] token = runner.GetPlayerConnectionToken(player);

        if (_launchContext != null && RaidAdmissionTicketCodec.TryDecode(token, out RaidAdmissionTicket ticket))
        {
            if (RaidAdmissionRules.IsAdmitted(_launchContext, ticket))
            {
                joinData = ticket.ToPlayerJoinData();
                return true;
            }

            joinData = default;
            return false;
        }

        if (_launchContext != null && RaidAdmissionDataCodec.TryDecode(token, _lootCatalog, out RaidAdmissionData raidAdmission))
        {
            if (IsRaidAdmissionValid(raidAdmission))
            {
                joinData = raidAdmission.ToPlayerJoinData();
                return true;
            }

            joinData = default;
            return false;
        }

        if (PlayerJoinDataCodec.TryDecode(token, out joinData))
        {
            return true;
        }

        if (!runner.IsServer || player != runner.LocalPlayer)
        {
            joinData = default;
            return false;
        }

        LocalPlayerJoinContext context = runner.GetComponent<LocalPlayerJoinContext>();

        if (context == null ||
            (_launchContext != null && (!context.HasRaidAdmission || !IsRaidAdmissionValid(context.RaidAdmission))))
        {
            joinData = default;
            return false;
        }

        joinData = context.JoinData;
        return true;
    }

    private bool TryGetAdmissionData(
        NetworkRunner runner,
        PlayerRef player,
        out RaidAdmissionData admission)
    {
        admission = default;
        byte[] token = runner.GetPlayerConnectionToken(player);
        if (!RaidAdmissionDataCodec.TryDecode(token, _lootCatalog, out admission) || !IsRaidAdmissionValid(admission))
        {
            return false;
        }

        if (!admission.TryProjectLoadout(
                _lootCatalog,
                LocalProfileSnapshot.MaxLoadoutSlots,
                out _, out _,
                out string validationError))
        {
            Debug.LogWarning($"[NetworkSpawnManager] Rejected loadout for profile '{admission.ProfileId.Value}': {validationError}.");
            return false;
        }

        if (!PreparedAbilityLoadout.TryValidateAdmission(
                admission.PreparedAbilities,
                admission.CharacterAttributes,
                _abilityCatalog,
                out string abilityValidationError))
        {
            Debug.LogWarning(
                $"[NetworkSpawnManager] Rejected prepared abilities for profile '{admission.ProfileId.Value}': {abilityValidationError}.");
            return false;
        }

        return true;
    }

    public int ExpectedRaidAdmissionCount =>
        _launchContext != null
            ? _launchContext.ParticipantProfileIds.Count
            : 0;
    public int AdmittedRaidProfileCount => _admittedProfiles.Count;
    public int ReadyRaidProfileCount => _spawnedPlayers.Count;

    private bool TryValidateRaidAdmissionHandshake(byte[] token, out RaidAdmissionTicket ticket)
    {
        ticket = default;
        if (_launchContext == null)
        {
            return false;
        }

        if (AuthoritativeRaidAdmissionTicketCodec.TryDecode(token, out AuthoritativeRaidAdmissionTicket authTicket))
        {
            if (RaidAdmissionRules.IsAdmitted(_launchContext, authTicket) &&
                !authTicket.IsExpired(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            {
                ticket = new RaidAdmissionTicket(authTicket.RaidCode, authTicket.ProfileId, authTicket.ReservationId);
                return true;
            }

            return false;
        }

        if (RaidAdmissionTicketCodec.TryDecode(token, out ticket))
        {
            return RaidAdmissionRules.IsAdmitted(_launchContext, ticket);
        }

        if (RaidAdmissionDataCodec.TryDecode(token, _lootCatalog, out RaidAdmissionData admission))
        {
            if (RaidAdmissionRules.IsAdmitted(_launchContext, admission) &&
                admission.TryProjectLoadout(
                    _lootCatalog,
                    LocalProfileSnapshot.MaxLoadoutSlots,
                    out _, out _,
                    out _) &&
                PreparedAbilityLoadout.TryValidateAdmission(
                    admission.PreparedAbilities,
                    admission.CharacterAttributes,
                    _abilityCatalog,
                    out _))
            {
                ticket = RaidAdmissionTicket.FromAdmissionData(in admission);
                return true;
            }
        }

        return false;
    }

    private bool TryValidateRaidAdmissionToken(byte[] token, out RaidAdmissionData admission)
    {
        return RaidAdmissionDataCodec.TryDecode(token, _lootCatalog, out admission) &&
               IsRaidAdmissionValid(admission) &&
               admission.TryProjectLoadout(
                   _lootCatalog,
                   LocalProfileSnapshot.MaxLoadoutSlots,
                   out _, out _,
                   out _) &&
               PreparedAbilityLoadout.TryValidateAdmission(
                   admission.PreparedAbilities,
                   admission.CharacterAttributes,
                   _abilityCatalog,
                   out _);
    }

    internal static bool IsAuthoritativeHostMigrationTicketValid(
        in AuthoritativeRaidAdmissionTicket authTicket,
        RaidLaunchContext launchContext,
        long currentUnixTimeSeconds)
    {
        return authTicket.IsValid &&
               authTicket.ProfileId.IsValid &&
               !authTicket.IsExpired(currentUnixTimeSeconds) &&
               launchContext != null &&
               authTicket.RaidCode == launchContext.RaidCode &&
               RaidSessionRules.ContainsProfile(
                   launchContext.ParticipantProfileIds,
                   authTicket.ProfileId);
    }

    private bool TryValidateEarlyHostMigrationToken(
        byte[] token,
        out ProfileId profileId)
    {
        profileId = default;
        if (AuthoritativeRaidAdmissionTicketCodec.TryDecode(token, out AuthoritativeRaidAdmissionTicket authTicket))
        {
            if (IsAuthoritativeHostMigrationTicketValid(
                    in authTicket,
                    _launchContext,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            {
                profileId = authTicket.ProfileId;
                return true;
            }

            return false;
        }

        if (RaidAdmissionTicketCodec.TryDecode(token, out RaidAdmissionTicket ticket))
        {
            if (ticket.ProfileId.IsValid &&
                _launchContext != null &&
                ticket.RaidCode == _launchContext.RaidCode &&
                RaidSessionRules.ContainsProfile(
                    _launchContext.ParticipantProfileIds,
                    ticket.ProfileId))
            {
                profileId = ticket.ProfileId;
                return true;
            }
        }

        if (RaidAdmissionDataCodec.TryDecode(token, _lootCatalog, out RaidAdmissionData admission))
        {
            if (admission.ProfileId.IsValid &&
                IsRaidAdmissionValid(admission) &&
                _launchContext != null &&
                RaidSessionRules.ContainsProfile(
                    _launchContext.ParticipantProfileIds,
                    admission.ProfileId))
            {
                profileId = admission.ProfileId;
                return true;
            }
        }

        return false;
    }

    private bool IsRaidAdmissionValid(in RaidAdmissionData admission)
    {
        return RaidAdmissionRules.IsAdmitted(_launchContext, admission);
    }

    /// <summary>FIX-06: single greppable trace line for the Host-side admission arrival order.</summary>
    private void TraceAdmission(string traceEvent, PlayerRef player, string profile = null, string detail = null) =>
        RaidAdmissionDiagnostics.Trace(_runner, traceEvent, player, profile, detail, this);

    private string AdmittedProfileOf(PlayerRef player)
    {
        foreach (KeyValuePair<string, PlayerRef> pair in _admittedProfiles)
        {
            if (pair.Value == player)
            {
                return pair.Key;
            }
        }

        return null;
    }

    public bool TryHandleRemoteAdmissionPayload(PlayerRef player, byte[] admissionPayload)
    {
        if (_runner == null || !_runner.IsServer || player.IsNone)
        {
            return false;
        }

        bool senderRegistered = _admittedPlayers.Contains(player);
        TraceAdmission(
            "PayloadReceived",
            player,
            AdmittedProfileOf(player),
            $"senderRegistered={senderRegistered} spawned={_spawnedPlayers.ContainsKey(player)} " +
            $"phase={(_matchController != null ? _matchController.Phase.ToString() : "none")} " +
            $"bytes={admissionPayload?.Length ?? 0}");

        if (!senderRegistered)
        {
            Debug.LogWarning($"[NetworkSpawnManager] Received admission RPC from non-admitted player {player}.");
            TraceAdmission(
                "PayloadRejected",
                player,
                detail: "reason=sender_not_registered (payload arrived before admission registration or after a rejected join)");
            return false;
        }

        if (_spawnedPlayers.ContainsKey(player))
        {
            Debug.LogWarning($"[NetworkSpawnManager] Player {player} already spawned; ignoring duplicate admission RPC.");
            TraceAdmission("PayloadIgnored", player, AdmittedProfileOf(player), "reason=already_spawned");
            return true;
        }

        IRaidAdmissionVerifier activeVerifier = _admissionVerifier ?? ApplicationAuthContext.Instance?.RaidAdmissionVerifier;
        if (!TryEvaluateRemoteAdmissionTicket(
                admissionPayload,
                _launchContext,
                activeVerifier,
                player.ToString(),
                out RaidAdmissionData resolvedAdmission,
                out Task<(bool valid, AuthoritativeRaidAdmissionTicket ticket, string error)> pendingVerificationTask,
                _lootCatalog))
        {
            if (pendingVerificationTask != null)
            {
                TraceAdmission("PayloadDeferred", player, AdmittedProfileOf(player), "reason=ticket_verification_pending");
                _ = CompleteRemoteAdmissionVerificationAsync(player, pendingVerificationTask);
                return true;
            }

            TraceAdmission(
                "PayloadRejected",
                player,
                AdmittedProfileOf(player),
                "reason=ticket_evaluation_failed (see the preceding [SECURITY]/[NetworkSpawnManager] warning)");
            return false;
        }

        bool finalized = TryFinalizeRemoteAdmission(player, resolvedAdmission);
        TraceAdmission(
            finalized ? "PayloadAccepted" : "PayloadRejected",
            player,
            AdmittedProfileOf(player),
            finalized ? "reason=none" : "reason=finalize_failed (see the preceding warning)");
        return finalized;
    }

    internal static bool TryEvaluateRemoteAdmissionTicket(
        byte[] admissionPayload,
        RaidLaunchContext launchContext,
        IRaidAdmissionVerifier verifier,
        string playerIdentifierForLogging,
        out RaidAdmissionData resolvedAdmission,
        out Task<(bool valid, AuthoritativeRaidAdmissionTicket ticket, string error)> pendingVerificationTask,
        LootDefinitionCatalog catalog = null)
    {
        resolvedAdmission = default;
        pendingVerificationTask = null;

        if (verifier == null)
        {
            Debug.LogWarning($"[SECURITY] Raid admission rejected: no authoritative verifier configured for player {playerIdentifierForLogging}.");
            return false;
        }

        // 1. Authoritative ticket verification (SEC-59.3)
        if (AuthoritativeRaidAdmissionTicketCodec.TryDecode(admissionPayload, out AuthoritativeRaidAdmissionTicket authTicket))
        {
            if (!RaidAdmissionRules.IsAdmitted(launchContext, authTicket))
            {
                Debug.LogWarning($"[SECURITY] Authoritative ticket failed cohort admission check for player {playerIdentifierForLogging}.");
                return false;
            }

            if (authTicket.IsExpired(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            {
                Debug.LogWarning($"[SECURITY] Authoritative ticket has expired for player {playerIdentifierForLogging}.");
                return false;
            }

            if (verifier != null)
            {
                var verifyTask = verifier.VerifyRaidAdmissionTicketAsync(authTicket.RawTicket, launchContext.RaidCode);
                if (!verifyTask.IsCompleted)
                {
                    Debug.Log($"[SECURITY] Authoritative ticket verification in progress for player {playerIdentifierForLogging}; deferring admission until verifier completes.");
                    pendingVerificationTask = verifyTask;
                    return false;
                }

                if (verifyTask.IsFaulted || verifyTask.IsCanceled)
                {
                    Debug.LogWarning($"[SECURITY] Authoritative ticket verifier task faulted/canceled for player {playerIdentifierForLogging}.");
                    return false;
                }

                var (valid, verifiedTicket, error) = verifyTask.Result;
                if (!valid)
                {
                    Debug.LogWarning($"[SECURITY] Authoritative ticket rejected by verifier for player {playerIdentifierForLogging}: {error}");
                    return false;
                }
                authTicket = WithDecodedCharacterName(verifiedTicket);
            }

            // Hydrate state exclusively from backend verified snapshot
            if (!TryHydrateAdmission(authTicket, catalog, out resolvedAdmission))
            {
                Debug.LogWarning($"[SECURITY] Failed to hydrate canonical RaidAdmissionData from authoritative ticket for player {playerIdentifierForLogging}.");
                return false;
            }

            return true;
        }

        if (RaidAdmissionDataCodec.TryDecode(admissionPayload, catalog, out _))
        {
            Debug.LogWarning($"[SECURITY] Client-declared admission payload without authoritative ticket rejected for player {playerIdentifierForLogging}.");
            return false;
        }

        Debug.LogWarning($"[NetworkSpawnManager] Could not resolve valid admission for {playerIdentifierForLogging}.");
        return false;
    }

    /// <summary>
    /// Projects the verified ticket into canonical admission data and attaches the display-only
    /// character name, sanitized at this State Authority boundary.
    /// </summary>
    private static bool TryHydrateAdmission(
        in AuthoritativeRaidAdmissionTicket ticket,
        LootDefinitionCatalog catalog,
        out RaidAdmissionData admission)
    {
        if (!ticket.TryToRaidAdmissionData(out admission, catalog: catalog) || !admission.IsValid)
        {
            return false;
        }

        admission = admission.WithDisplayName(RaidDisplayNamePolicy.Sanitize(ticket.CharacterName));
        return true;
    }

    /// <summary>
    /// The backend verify response carries no character name, so the verified ticket regains the
    /// display-only claim from the (now authenticated) raw ticket it was verified from.
    /// </summary>
    private static AuthoritativeRaidAdmissionTicket WithDecodedCharacterName(
        in AuthoritativeRaidAdmissionTicket verified)
    {
        if (!AuthoritativeRaidAdmissionTicketCodec.TryDecode(verified.RawTicket, out var decoded)) return verified;
        AuthoritativeRaidAdmissionTicket named = verified.WithCharacterName(decoded.CharacterName);
        // The verify response may not repeat the schema 7 provenance / schema 8 traceability of the carried units; the authenticated raw ticket always does.
        if (named.CarriedProvenance.Length == 0 && decoded.CarriedProvenance.Length > 0)
            named = named.WithCarriedProvenance(decoded.CarriedProvenance);
        if (named.CarriedTraceability.Length == 0 && decoded.CarriedTraceability.Length > 0)
            named = named.WithCarriedTraceability(decoded.CarriedTraceability);
        return named;
    }

    private async Task CompleteRemoteAdmissionVerificationAsync(
        PlayerRef player,
        Task<(bool valid, AuthoritativeRaidAdmissionTicket ticket, string error)> verifyTask)
    {
        try
        {
            var (valid, verifiedTicket, error) = await verifyTask;
            if (this == null || _runner == null || !_runner.IsRunning || !_runner.IsServer || player.IsNone)
            {
                return;
            }

            TraceAdmission(
                "DeferredVerificationCompleted",
                player,
                AdmittedProfileOf(player),
                $"valid={valid} error={error ?? "none"} senderStillRegistered={_admittedPlayers.Contains(player)}");

            if (!_admittedPlayers.Contains(player) || _spawnedPlayers.ContainsKey(player))
            {
                return;
            }

            RaidAdmissionData resolvedAdmission = default;
            if (!valid ||
                !RaidAdmissionRules.IsAdmitted(_launchContext, verifiedTicket) ||
                verifiedTicket.IsExpired(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ||
                !TryHydrateAdmission(WithDecodedCharacterName(verifiedTicket), _lootCatalog, out resolvedAdmission) ||
                !TryFinalizeRemoteAdmission(player, resolvedAdmission))
            {
                Debug.LogWarning($"[SECURITY] Deferred authoritative ticket verification failed for player {player}: {error ?? "ADMISSION_FINALIZATION_FAILED"}. Disconnecting.");
                TraceAdmission("DisconnectIssued", player, AdmittedProfileOf(player), "reason=deferred_verification_failed");
                _runner.Disconnect(player);
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex, this);
            if (this != null && _runner != null && _runner.IsRunning && _runner.IsServer && !player.IsNone)
            {
                _runner.Disconnect(player);
            }
        }
    }

    private bool TryFinalizeRemoteAdmission(PlayerRef player, in RaidAdmissionData resolvedAdmission)
    {
        if (!resolvedAdmission.IsValid)
        {
            Debug.LogWarning($"[NetworkSpawnManager] Could not resolve valid admission for {player}.");
            return false;
        }

        if (!_admittedProfiles.TryGetValue(resolvedAdmission.ProfileId.Value, out PlayerRef admittedPlayer) ||
            admittedPlayer != player)
        {
            Debug.LogWarning($"[NetworkSpawnManager] Profile mismatch in admission RPC from {player}: expected profile registered to this player.");
            return false;
        }

        if (!resolvedAdmission.TryProjectLoadout(
                _lootCatalog,
                LocalProfileSnapshot.MaxLoadoutSlots,
                out _, out _,
                out string loadoutError))
        {
            Debug.LogWarning($"[NetworkSpawnManager] Loadout validation failed for {player}: {loadoutError}");
            return false;
        }

        if (!PreparedAbilityLoadout.TryValidateAdmission(
                resolvedAdmission.PreparedAbilities,
                resolvedAdmission.CharacterAttributes,
                _abilityCatalog,
                out string abilityError))
        {
            Debug.LogWarning($"[NetworkSpawnManager] Ability validation failed for {player}: {abilityError}");
            return false;
        }

        _admissionData[player] = resolvedAdmission;
        Debug.Log($"[NetworkSpawnManager] Remote admission data registered for player {player} (Profile: {resolvedAdmission.ProfileId.Value}).");

        if (CanSpawnPlayer(_runner, player))
        {
            if (!SpawnPlayer(_runner, player))
            {
                Debug.LogError($"[NetworkSpawnManager] Failed to spawn remote player {player} after receiving admission RPC.");
                RemoveAdmissionRecord(player);
                return false;
            }
        }
        else
        {
            Debug.Log($"[NetworkSpawnManager] Remote player {player} admitted via RPC; spawn pending scene readiness.");
        }

        return true;
    }

    private bool CanSpawnPlayer(NetworkRunner runner, PlayerRef player)
    {
        if (runner != _runner)
            return false;

        if (!runner.IsServer)
            return false;

        if (player.IsNone)
            return false;

        // Allow spawning during Processing (only if it's the internal pipeline doing it)
        // or when Completed with a valid spatial configuration
        bool loadStateValid = _sceneLoadState == SceneLoadProcessingState.Processing || 
                              (_sceneLoadState == SceneLoadProcessingState.Completed && _sceneSpawnStatus == SceneSpawnConfigurationStatus.SpawnPointsReady);
        if (!loadStateValid)
            return false;

        if (_matchController == null || _matchController.Runner != runner)
            return false;

        if (!_admittedPlayers.Contains(player))
            return false;

        if (_launchContext != null && !_admissionData.ContainsKey(player))
            return false;

        if (_spawnedPlayers.ContainsKey(player))
            return false;

        if (runner.GetPlayerObject(player) != null)
            return false;

        if (!_raidPlayerPrefab.IsValid)
            return false;

        if (!_raidParticipantPrefab.IsValid)
            return false;

        bool phaseAllowsSpawning = _matchController.Phase == NetworkMatchController.MatchPhase.WaitingForPlayers ||
                                   _matchController.Phase == NetworkMatchController.MatchPhase.Starting ||
                                   _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;

        return phaseAllowsSpawning;
    }

    /// <summary>
    /// Records that a required remote member of the frozen cohort joined this Raid session and left or was
    /// rejected before the Raid started, so the match controller aborts the admission instead of waiting out
    /// the Host window (FIX-03). The profile comes from the admission bookkeeping; a player that never reached
    /// it (refused at connect, duplicate profile, closed phase) has no reliable mapping and is not a member loss.
    /// A member that has not joined yet records nothing and stays covered by the Host window.
    /// </summary>
    private void RecordRequiredAdmissionLoss(PlayerRef player, string cause)
    {
        if (_launchContext == null || _runner == null || player == _runner.LocalPlayer ||
            _matchController == null ||
            _matchController.Phase != NetworkMatchController.MatchPhase.WaitingForPlayers)
        {
            return;
        }

        foreach (KeyValuePair<string, PlayerRef> pair in _admittedProfiles)
        {
            if (pair.Value != player)
            {
                continue;
            }

            if (RaidAdmissionAbortPolicy.IsRequiredMemberLoss(
                    _launchContext.ParticipantProfileIds,
                    _launchContext.HostProfileId,
                    new ProfileId(pair.Key)) &&
                _lostRequiredAdmissionProfiles.Add(pair.Key))
            {
                Debug.LogWarning(
                    $"[NetworkSpawnManager] Required member '{pair.Key}' (PlayerRef={player}) {cause}. " +
                    "The Raid admission will be aborted on the next tick.",
                    this);
            }

            return;
        }
    }

    private void RemoveAdmissionRecord(PlayerRef player)
    {
        // A rejected admission is disconnected right after this call; keep the loss before the mapping goes.
        RecordRequiredAdmissionLoss(player, "was rejected during admission");
        _admittedPlayers.Remove(player);
        _admissionData.Remove(player);

        string profileToRemove = null;
        foreach (var pair in _admittedProfiles)
        {
            if (pair.Value == player)
            {
                profileToRemove = pair.Key;
                break;
            }
        }

        if (profileToRemove != null)
        {
            _admittedProfiles.Remove(profileToRemove);
        }
    }

    /// <summary>
    /// Materializes ownership on a fresh admitted avatar. On failure the caller must discard
    /// the avatar; this is not an initializer for restored or already admitted players.
    /// </summary>
    public static bool TryInitializeRaidAdmission(
        in RaidAdmissionData admission,
        LootDefinitionCatalog catalog,
        RaidParticipantId participantId,
        PlayerLootReceiver lootReceiver,
        PlayerWeaponEquipmentNetworkController equipment,
        out string error)
    {
        if (lootReceiver == null || equipment == null ||
            lootReceiver.gameObject != equipment.gameObject ||
            !lootReceiver.HasStateAuthority || !equipment.HasStateAuthority ||
            equipment.HasAnyEquipment)
        {
            error = "Raid admission requires fresh Inventory and Equipment under State Authority.";
            return false;
        }
        // Equipment is never an amount: a legacy stack is split into units before anything is staged (TASK-344 S13).
        if (!admission.TryNormalizeEquipmentUnits(catalog, out RaidAdmissionData units, out error) ||
            !units.TryProjectLoadout(catalog, lootReceiver.SlotCapacity,
                out LootEntry[] backpack, out LootEntry[] equipmentUnits, out error)) return false;

        // Stage only the referenced units. Equipping consumes all of them, leaving the
        // physical inventory empty before its independent backpack payload is admitted.
        if (!lootReceiver.TryInitializeRaidLoadout(equipmentUnits, participantId, out error) ||
            !equipment.TryInitializePreparedEquipment(units.ReservedLoadout,
                units.EntryIndicesPlusOne, units.ActiveWeaponSet, out error)) return false;
        if (!lootReceiver.TryInitializeRaidLoadout(backpack, participantId, out error)) return false;
        // FIX-104: keep the provenance the carried units were admitted with, Host-side and non-networked, so extraction can map the
        // surviving carried units back and never re-stamps them with the current expedition.
        // A failed write leaves it empty, which resolves every carried unit to Town: never a reason to reject the admission.
        lootReceiver.TrySetAdmittedProvenance(participantId, admission.CarriedProvenance);
        RaidLootTraceabilityLedger ledger = RaidLootTraceabilityLedger.GetOrCreate(lootReceiver.Runner, admission.RaidCode.RaidId);
        if (ledger != null)
        {
            PreparedEquipmentLoadout seededPrepared = BuildPreparedForLedger(units.ReservedLoadout, units.EntryIndicesPlusOne);
            ledger.SeedAdmittedPlayer(lootReceiver.Id, admission.ProfileId, participantId, backpack, seededPrepared, admission.CarriedTraceability, catalog);
        }
        return true;
    }

    private static PreparedEquipmentLoadout BuildPreparedForLedger(
        IReadOnlyList<LootEntry> reservedLoadout,
        IReadOnlyList<int> entryIndicesPlusOne)
    {
        PreparedEquipmentLoadout built = default;
        if (reservedLoadout == null || entryIndicesPlusOne == null) return built;
        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        for (int i = 0; i < slots.Length && i < entryIndicesPlusOne.Count; i++)
        {
            int idx = entryIndicesPlusOne[i] - 1;
            if (idx < 0 || idx >= reservedLoadout.Count) continue;
            LootEntry entry = reservedLoadout[idx];
            EquipmentInstance builtInst = new EquipmentInstance(
                null,
                entry.Modifiers,
                entry.ArmorUpgradeLevel,
                entry.GemSockets,
                entry.PieceImbue,
                entry.PieceShape);
            built = built.With(slots[i], entry.LootId, builtInst);
        }
        return built;
    }

    private bool SpawnPlayer(NetworkRunner runner, PlayerRef player)
    {
        if (_startupContext.IsValid && _startupContext.Mode == SessionStartupMode.HostMigrationResume)
        {
            Debug.LogWarning(
                $"[HM-MULTI] Fresh SpawnPlayer rejected during recovery. PlayerRef={player}.",
                this);
            return false;
        }

        if (!CanSpawnPlayer(runner, player))
        {
            Debug.LogWarning($"[NetworkSpawnManager] Rejecting spawn for player {player}: validation failed.");
            return false;
        }

        if (!TryGetJoinData(runner, player, out PlayerJoinData joinData))
        {
            Debug.LogError($"Rejecting spawn for player {player}: Invalid or missing join data.");
            return false;
        }

        _admissionData.TryGetValue(player, out RaidAdmissionData admission);
        bool hasAdmission = _launchContext != null;
        bool loadoutInitialized = !hasAdmission;

        if (_launchContext == null ||
            !RaidParticipantSpawnRules.TryResolveSpawnAssignment(
                _launchContext.Participants,
                joinData.ProfileId,
                _playerSpawnAreas,
                out int areaIndex,
                out int pointIndex,
                out _) ||
            !TryGetPlayerSpawnTransform(
                areaIndex,
                pointIndex,
                out Vector3 position,
                out Quaternion rotation))
        {
            Debug.LogError(
                $"Rejecting spawn for profile '{joinData.ProfileId.Value}': frozen spawn mapping is unavailable.");
            return false;
        }

        if (!RaidParticipantIdAssignment.TryResolve(
                _launchContext.ParticipantProfileIds,
                joinData.ProfileId,
                out RaidParticipantId raidParticipantId))
        {
            Debug.LogError($"Rejecting spawn for profile '{joinData.ProfileId.Value}': stable RaidParticipantId is unavailable.");
            return false;
        }

        NetworkObject participantObject = runner.Spawn(
            _raidParticipantPrefab,
            position,
            rotation,
            player,
            (r, obj) => {
                if (obj.TryGetBehaviour(out NetworkRaidParticipant participant))
                {
                    int baselineSequence = admission.LastAppliedProgressionResultSequence;
                    if (player == runner.LocalPlayer)
                    {
                        var localContext = runner.GetComponent<LocalPlayerJoinContext>();
                        if (localContext != null && localContext.HasRaidAdmission &&
                            localContext.RaidAdmission.LastAppliedProgressionResultSequence > baselineSequence)
                        {
                            baselineSequence = localContext.RaidAdmission.LastAppliedProgressionResultSequence;
                        }
                    }

                    participant.Initialize(
                        joinData.ProfileId.Value,
                        raidParticipantId,
                        admission.CharacterAttributes,
                        admission.Level,
                        admission.CurrentExperience,
                        _matchController != null ? _matchController.RaidGenerationId.ToString() : null,
                        hasAdmission ? admission.ReservationId : null,
                        baselineSequence,
                        admission.PreparedAbilities,
                        admission.DisplayName);
                }
            });

        if (participantObject == null || !participantObject.TryGetBehaviour(out NetworkRaidParticipant raidParticipant))
        {
            if (participantObject != null)
            {
                runner.Despawn(participantObject);
            }

            Debug.LogError($"Rejecting spawn for player {player}: participant prefab is missing {nameof(NetworkRaidParticipant)}.");
            return false;
        }

        NetworkObject avatarObject = runner.Spawn(
            _raidPlayerPrefab,
            position,
            rotation,
            player,
            (r, obj) => {
                if (obj.TryGetBehaviour(out PlayerCharacter playerCharacter))
                {
                    playerCharacter.ProfileIdString = joinData.ProfileId.Value;
                }

                if (obj.TryGetBehaviour(out RaidAvatarParticipantLink avatarLink))
                {
                    avatarLink.Initialize(participantObject);
                }

                if (hasAdmission)
                {
                    if (!obj.TryGetBehaviour(out PlayerLootReceiver lootReceiver) ||
                        !obj.TryGetBehaviour(out PlayerWeaponEquipmentNetworkController equipment))
                    {
                        loadoutInitialized = false;
                        return;
                    }

                    loadoutInitialized = TryInitializeRaidAdmission(admission, _lootCatalog,
                        raidParticipantId, lootReceiver, equipment, out string loadoutError);
                    if (!loadoutInitialized)
                    {
                        Debug.LogError($"[NetworkSpawnManager] Failed to initialize loadout for player {player}: {loadoutError}.", obj);
                    }
                }
            });

        if (avatarObject == null || !avatarObject.TryGetBehaviour(out RaidAvatarParticipantLink _))
        {
            if (avatarObject != null)
            {
                runner.Despawn(avatarObject);
            }

            runner.Despawn(participantObject);
            Debug.LogError($"Rejecting spawn for player {player}: avatar prefab is missing {nameof(RaidAvatarParticipantLink)}.");
            return false;
        }

        if (!loadoutInitialized)
        {
            runner.Despawn(avatarObject);
            runner.Despawn(participantObject);
            return false;
        }

        if (!raidParticipant.TrySetCurrentAvatar(avatarObject))
        {
            runner.Despawn(avatarObject);
            runner.Despawn(participantObject);
            Debug.LogError($"Rejecting spawn for player {player}: participant initialization failed.");
            return false;
        }

        if (participantObject.TryGetBehaviour(out RaidParticipantConnectivity connectivity))
        {
            connectivity.InitializeBudget(_reconnectBudgetConfig);
        }
        else
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Participant prefab is missing {nameof(RaidParticipantConnectivity)}.",
                participantObject);
        }

        runner.SetPlayerObject(player, participantObject);

        _spawnedPlayers.Add(player, participantObject);
        _spawnedAvatars.Add(player, avatarObject);

        Debug.Log($"Spawned participant and avatar for player {player} with profile {joinData.ProfileId.Value}.");
        return true;
    }

    /// <summary>
    /// Aborts every currently active participant for a Host-requested raid closure.
    /// </summary>
    public void AbortRaidingParticipantsForClosure()
    {
        if (_runner == null || !_runner.IsServer)
        {
            return;
        }

        foreach (NetworkObject participantObject in _spawnedPlayers.Values)
        {
            if (participantObject != null &&
                participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
            {
                participant.TryAbortForClosure();
            }
        }

        foreach (NetworkObject participantObject in _disconnectedRegistry.RetainedParticipants)
        {
            if (participantObject != null &&
                participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
            {
                participant.TryAbortForClosure();
            }
        }
    }

    /// <summary>
    /// Forces definitive defeat on the disconnected participants still Raiding when the resolved Host closes a
    /// Raid nobody else is playing (FIX-17). The Raid ends with it, so they become terminal instead of staying
    /// readmittable, and natural completion follows because no participant remains Raiding.
    /// </summary>
    public void DefeatAbsentRaidersForHostClosure()
    {
        if (_runner == null || !_runner.IsServer)
        {
            return;
        }

        IReadOnlyList<NetworkObject> retained = _disconnectedRegistry.RetainedParticipants;
        for (int i = retained.Count - 1; i >= 0; i--)
        {
            NetworkObject participantObject = retained[i];
            if (participantObject == null || !participantObject.IsValid ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                participant.State != RaidParticipantState.Raiding)
            {
                continue;
            }

            if (participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar != null &&
                avatar.TryGetBehaviour(out PlayerCharacter character))
            {
                character.ForceDefinitiveDefeatFromAbsence();
            }

            if (participant.State == RaidParticipantState.Raiding && !participant.TryMarkDefeatedWithoutAvatar())
            {
                Debug.LogError(
                    $"[RAID-ABSENCE] Host closure could not defeat absent participant '{participant.ProfileId}'; it remains retained.",
                    participant);
                continue;
            }

            if (participant.TryGetBehaviour(out RaidParticipantConnectivity connectivity))
            {
                connectivity.IsAbsenceConfirmed = true;
            }

            string profileId = participant.ProfileId.ToString();
            _controlledReturns.MarkTerminal(new ControlledReturnKey(profileId, participant.RaidGenerationId.ToString()));
            _disconnectedRegistry.Remove(new ProfileId(profileId));
            Debug.Log($"[RAID-ABSENCE] Absent participant '{profileId}' defeated because the resolved Host closed the Raid.", this);
        }

        UpdateMatchSessionGate();
        SignalRosterChanged();
    }

    /// <summary>
    /// Forces definitive defeat on all remaining raiding participants upon absolute dungeon collapse.
    /// Generates corpses, resolves loot and progression, marks disconnected participants terminal,
    /// and transitions match towards natural completion.
    /// </summary>
    public void DefeatRemainingRaidingParticipantsForAbsoluteClosure()
    {
        if (_runner == null || !_runner.IsServer)
        {
            return;
        }

        Debug.Log("[NetworkSpawnManager] Defeating all remaining raiding participants for absolute dungeon closure.");

        // 1. Resolve connected raiding participants
        foreach (NetworkObject participantObject in _spawnedPlayers.Values)
        {
            if (participantObject == null || !participantObject.IsValid ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                !AbsoluteClosureRules.ShouldDefeat(participant.State))
            {
                continue;
            }

            if (participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar != null &&
                avatar.TryGetBehaviour(out PlayerCharacter character))
            {
                character.ForceDefinitiveDefeatFromCollapse();
            }

            if (participant.State == RaidParticipantState.Raiding)
            {
                participant.TryMarkDefeatedWithoutAvatar();
            }

            if (participant.State == RaidParticipantState.Raiding)
            {
                Debug.LogError($"[NetworkSpawnManager] Absolute closure could not complete canonical defeat for '{participant.ProfileId}'; participant remains tracked.", participant);
            }
        }

        // 2. Resolve disconnected retained raiding participants
        IReadOnlyList<NetworkObject> retained = _disconnectedRegistry.RetainedParticipants;
        for (int i = retained.Count - 1; i >= 0; i--)
        {
            NetworkObject participantObject = retained[i];
            if (participantObject == null || !participantObject.IsValid ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                !AbsoluteClosureRules.ShouldDefeat(participant.State))
            {
                continue;
            }

            string profileId = participant.ProfileId.ToString();
            string generationId = participant.RaidGenerationId.ToString();
            var departureKey = new ControlledReturnKey(profileId, generationId);

            if (participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar != null &&
                avatar.TryGetBehaviour(out PlayerCharacter character))
            {
                character.ForceDefinitiveDefeatFromCollapse();
            }

            if (participant.State == RaidParticipantState.Raiding)
            {
                participant.TryMarkDefeatedWithoutAvatar();
            }

            if (participant.State == RaidParticipantState.Raiding)
            {
                Debug.LogError($"[NetworkSpawnManager] Absolute closure could not complete canonical defeat for '{profileId}'; disconnected participant remains retained.", participant);
                continue;
            }

            if (participant.TryGetBehaviour(out RaidParticipantConnectivity connectivity))
            {
                connectivity.IsAbsenceConfirmed = true;
            }

            _controlledReturns.MarkTerminal(in departureKey);
            _disconnectedRegistry.Remove(new ProfileId(profileId));
        }

        UpdateMatchSessionGate();
        SignalRosterChanged();
    }

    /// <summary>
    /// Cleans gameplay world state once while retaining connected participant Results objects.
    /// The runner shutdown remains the definitive generation cleanup boundary.
    /// </summary>
    public bool TryCleanupRaidWorldForResults(out int failureCount)
    {
        if (_resultsWorldCleanupAttempted)
        {
            failureCount = _resultsWorldCleanupFailureCount;
            return failureCount == 0;
        }

        _resultsWorldCleanupAttempted = true;
        failureCount = 0;
        if (_runner == null || !_runner.IsServer)
        {
            failureCount = 1;
            _resultsWorldCleanupFailureCount = failureCount;
            return false;
        }

        _spawnsBlocked = true;
        _cleanupBuffer.Clear();
        _runner.GetAllNetworkObjects(_cleanupBuffer);

        for (int index = 0; index < _cleanupBuffer.Count; index++)
        {
            NetworkObject networkObject = _cleanupBuffer[index];
            if (networkObject == null || !networkObject.IsValid ||
                networkObject.TryGetBehaviour(out NetworkMatchController _) ||
                networkObject.NetworkTypeId.IsSceneObject ||
                IsRetainedResultsObject(networkObject))
            {
                continue;
            }

            try
            {
                _runner.Despawn(networkObject);
            }
            catch (Exception exception)
            {
                failureCount++;
                Debug.LogException(exception, networkObject);
            }
        }

        _spawnedEnemies.Clear();
        _usedEnemySpawnPoints.Clear();
        _lootSpawnState.Clear();
        _breakableSpawnState.Clear();
        _socketAltarSpawnState.Clear();
        _lootSessionSeed = 0;
        _hasLootSessionSeed = false;
        _spawnPointLookup.Clear();
        _playerSpawnAreas = null;
        _sceneSpawnPointConfiguration = null;
        _sceneSpawnStatus = SceneSpawnConfigurationStatus.None;
        _sceneLoadState = SceneLoadProcessingState.None;
        _runner.GetComponent<EntityRegistry>()?.ClearForRaidClosure();
        _runner.GetComponent<ExtractionSanctuaryAssignmentService>()?.ResetForRaidClosure();
        ReinforcementRegistry.ResetForRaidClosure();
        PopulationTracker.ResetForRaidClosure();
        if (_encounterRegistry != null)
        {
            _encounterRegistry.ResetForRaidClosure();
        }

        _cleanupBuffer.Clear();
        _resultsWorldCleanupFailureCount = failureCount;

        return failureCount == 0;
    }

    public void ReconcilePopulationTracker(IReadOnlyCollection<NetworkObject> restoredObjects)
    {
        if (PopulationTracker == null || restoredObjects == null)
            return;

        int restoredVivos = 0;
        foreach (var obj in restoredObjects)
        {
            if (obj != null && obj.IsValid && obj.TryGetBehaviour(out EnemyCharacter enemy) && enemy.IsAlive)
            {
                restoredVivos++;
            }
        }

        if (!PvePopulationTracker.TryReconcile(restoredVivos, PopulationTracker.TotalActivePopulation, out string log))
        {
            Debug.LogWarning($"[NetworkSpawnManager] {log}");
        }
        else
        {
            Debug.Log($"[NetworkSpawnManager] {log}");
        }
    }

    /// <summary>
    /// After a Host Migration restore: compares the restored Encounter state with the restored enemies (which keep their
    /// EncounterId and member key although their NetworkIds changed) and logs every discrepancy. The registry stays
    /// authoritative; see <see cref="EncounterRegistry.Reconcile"/>.
    /// </summary>
    public void ReconcileEncounterRegistry(IReadOnlyCollection<NetworkObject> restoredObjects)
    {
        if (restoredObjects == null)
            return;

        var observations = new List<EncounterMemberObservation>();
        foreach (var obj in restoredObjects)
        {
            if (obj != null && obj.IsValid && obj.TryGetBehaviour(out EnemyCharacter enemy) && enemy.EncounterIdValue > 0)
            {
                observations.Add(new EncounterMemberObservation(enemy.EncounterIdValue, enemy.EncounterMemberKey, enemy.IsAlive));
            }
        }

        if (_encounterRegistry == null)
        {
            if (observations.Count > 0)
            {
                Debug.LogWarning($"[NetworkSpawnManager] {observations.Count} restored enemies belong to an Encounter but the restored match controller has no {nameof(EncounterRegistry)}.");
            }

            return;
        }

        _encounterRegistry.Reconcile(observations);
    }

    private bool IsRetainedResultsObject(NetworkObject networkObject)
    {
        foreach (NetworkObject participantObject in _spawnedPlayers.Values)
        {
            if (participantObject == networkObject)
            {
                return true;
            }
        }

        foreach (NetworkObject avatarObject in _spawnedAvatars.Values)
        {
            if (avatarObject == networkObject)
            {
                return true;
            }
        }

        foreach (NetworkObject participantObject in _retainedPendingExtractionParticipants.Values)
        {
            if (participantObject == networkObject)
            {
                return true;
            }
        }

        foreach (NetworkObject avatarObject in _retainedPendingExtractionAvatars.Values)
        {
            if (avatarObject == networkObject)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The enemy candidates the reinforcement planner chooses from (TASK-375), resolved on first use after StartGame.
    /// False (with an error logged) when no enemy prefab is configured or the runner has no prefab table yet.
    /// </summary>
    internal bool TryGetEnemyCandidates(out IReadOnlyList<Spawning.EnemySpawnCandidate<NetworkPrefabRef>> candidates)
    {
        candidates = null;
        if (!TryEnsureEnemyCandidates())
        {
            return false;
        }

        candidates = _enemyCandidates;
        return true;
    }

    /// <summary>
    /// Spawns one reinforcement of a candidate the planner already chose, so the threat it consumes is the one the plan
    /// accounted for. <paramref name="spawnedCost"/> is that candidate's threat cost on success.
    /// </summary>
    internal bool TrySpawnReinforcement(
        NetworkRunner runner,
        Transform spawnPoint,
        bool disableLoot,
        Spawning.EnemySpawnCandidate<NetworkPrefabRef> plannedCandidate,
        out int spawnedCost)
    {
        spawnedCost = 0;
        if (spawnPoint == null) return false;
        return SpawnSelectedEnemy(runner, spawnPoint, Spawning.EnemyPopulationOrigin.Reinforcement, disableLoot, plannedCandidate, 0, 0u, out spawnedCost);
    }

    private bool SpawnEnemyAtTransform(NetworkRunner runner, Transform spawnPoint, Spawning.EnemyPopulationOrigin origin, bool disableLoot = false)
    {
        return SpawnEnemyAtTransform(runner, spawnPoint, origin, disableLoot, int.MaxValue, out _);
    }

    private bool TryEnsureEnemyCandidates()
    {
        if (_enemyPrefabs == null || _enemyPrefabs.Length <= 0)
        {
            Debug.LogError("Cannot spawn enemy: Enemy prefab reference is missing.");
            return false;
        }

        if (_enemyCandidates == null || _enemyCandidates.Length != _enemyPrefabs.Length)
        {
            if (_runner == null || _runner.Config == null || _runner.Config.PrefabTable == null)
            {
                Debug.LogError("Cannot resolve enemy candidates: the runner has no prefab table yet. Enemy candidates resolve only after StartGame.", this);
                return false;
            }

            RefreshEnemyCandidates();
        }

        return true;
    }

    private bool SpawnEnemyAtTransform(
        NetworkRunner runner,
        Transform spawnPoint,
        Spawning.EnemyPopulationOrigin origin,
        bool disableLoot,
        int remainingThreatBudget,
        out int spawnedThreatCost)
    {
        spawnedThreatCost = 0;
        if (!TryEnsureEnemyCandidates())
        {
            return false;
        }

        if (!Spawning.WeightedEnemySelector.TrySelect(
                _enemyCandidates,
                DungeonEnvironment,
                remainingThreatBudget,
                null,
                out var selectedCandidate,
                requireDefinedThreatCost: false,
                postMvpFlags: _postMvpEnemyFlags))
        {
            Debug.LogWarning($"[NetworkSpawnManager] No eligible enemy candidate for environment '{DungeonEnvironment}' with remaining threat budget {remainingThreatBudget}.");
            return false;
        }

        return SpawnSelectedEnemy(runner, spawnPoint, origin, disableLoot, selectedCandidate, 0, 0u, out spawnedThreatCost);
    }

    /// <summary>
    /// Initial Encounter spawn of every authored room: each room plans its own composition with a per-room
    /// deterministic seed and spawns every planned enemy at a distinct room spawn point. NoEncounter spawns nothing;
    /// an Invalid composition is reported and skipped without failing the raid.
    /// </summary>
    private bool TrySpawnEncounterRooms(out string failure)
    {
        failure = null;
        IReadOnlyList<EncounterRoom> rooms = _sceneSpawnPointConfiguration != null ? _sceneSpawnPointConfiguration.EncounterRooms : null;
        if (rooms == null || rooms.Count == 0)
        {
            return true;
        }

        if (!TryEnsureEnemyCandidates())
        {
            failure = "Encounter bootstrap requires enemy prefabs.";
            return false;
        }

        if (!EnsureLootSessionSeed(_runner))
        {
            failure = "Encounter bootstrap requires the authoritative session seed.";
            return false;
        }

        // Rooms spawn enemies bound to a registry entry. Without a bound registry their deaths could never resolve them.
        if (_encounterRegistry == null || !_encounterRegistry.IsConfigured)
        {
            failure = $"Encounter bootstrap requires the {nameof(EncounterRegistry)} on the match controller to hold the scene's Encounter rooms.";
            return false;
        }

        var memberKeys = new List<uint>();
        var assignments = new List<EncounterSpawnAssignment<NetworkPrefabRef>>();
        foreach (EncounterRoom room in rooms)
        {
            if (room == null)
            {
                continue;
            }

            EncounterPlanResult plan = EncounterBootstrapPlanner.Plan(
                _enemyCandidates,
                DungeonEnvironment,
                room.Composition,
                room.SpawnPoints.Count,
                _lootSessionSeed,
                _currentSceneLoadGeneration,
                room.Id,
                assignments,
                postMvpFlags: _postMvpEnemyFlags);

            if (plan == EncounterPlanResult.Invalid)
            {
                Debug.LogWarning($"[NetworkSpawnManager] Encounter room '{room.name}' ({room.Id}) has no valid composition for environment '{DungeonEnvironment}'. It spawns nothing.", room);
                continue;
            }

            if (plan == EncounterPlanResult.NoEncounter)
            {
                continue;
            }

            memberKeys.Clear();
            foreach (EncounterSpawnAssignment<NetworkPrefabRef> assignment in assignments)
            {
                Transform spawnPoint = room.SpawnPoints[assignment.SpawnPointIndex];
                if (!SpawnSelectedEnemy(
                        _runner,
                        spawnPoint,
                        Spawning.EnemyPopulationOrigin.Bootstrap,
                        disableLoot: false,
                        assignment.Candidate,
                        room.Id.Value,
                        assignment.MemberKey,
                        out _))
                {
                    failure = $"Enemy bootstrap failed for encounter room '{room.name}' ({room.Id}).";
                    return false;
                }

                memberKeys.Add(assignment.MemberKey);
            }

            if (!TryActivateEncounterRoom(room.Id, memberKeys, out string activationFailure))
            {
                failure = $"Encounter room '{room.name}' ({room.Id}) spawned its enemies but could not be activated. {activationFailure}";
                return false;
            }
        }

        return true;
    }

    private bool SpawnSelectedEnemy(
        NetworkRunner runner,
        Transform spawnPoint,
        Spawning.EnemyPopulationOrigin origin,
        bool disableLoot,
        Spawning.EnemySpawnCandidate<NetworkPrefabRef> selectedCandidate,
        int encounterId,
        uint encounterMemberKey,
        out int spawnedThreatCost)
    {
        spawnedThreatCost = 0;
        if (!EnsureLootSessionSeed(runner))
        {
            Debug.LogError(
                "Cannot spawn enemy: authoritative Loot seed is unavailable.",
                this);
            return false;
        }

        if (!TryCalculateEffectiveAdditionalLootChance(
                out int additionalLootChanceBasisPoints,
                out string luckError))
        {
            Debug.LogError(
                $"Cannot spawn enemy: effective Luck is unavailable. {luckError}",
                this);
            return false;
        }

        int enemyLootSpawnIndex = _nextEnemyLootSpawnIndex;
        unchecked
        {
            _nextEnemyLootSpawnIndex++;
        }

        ulong enemyLootSeed = LootContainerSeedRules.Derive(
            _lootSessionSeed,
            _currentSceneLoadGeneration,
            (int)SpawnGroupType.Enemies,
            enemyLootSpawnIndex);

        Vector3 position = spawnPoint.position;
        Quaternion rotation = spawnPoint.rotation;

        EnemyPatrolRoute resolvedRoute = null;
        if (spawnPoint != null)
        {
            EnemySpawnPoint es = spawnPoint.GetComponent<EnemySpawnPoint>();
            if (es != null)
            {
                resolvedRoute = es.PatrolRoute;
            }
        }

        if (!disableLoot)
        {
            NetworkPrefabId enemyPrefabId = runner.Config.PrefabTable.GetId((NetworkObjectGuid)selectedCandidate.Prefab);
            NetworkObject enemyTemplate = enemyPrefabId.IsValid
                ? runner.Config.PrefabTable.Load(enemyPrefabId, true)
                : null;
            float dropProbabilityMultiplier =
                EnemyReinforcementRewardRules.ResolveLootDropProbabilityMultiplier(origin);
            if (!TryValidateEnemyLootConfiguration(
                    runner,
                    enemyTemplate,
                    enemyLootSeed,
                    additionalLootChanceBasisPoints,
                    dropProbabilityMultiplier,
                    out _,
                    out string precheckError))
            {
                Debug.LogError(
                    $"Cannot spawn enemy: pre-spawn loot validation failed. {precheckError}",
                    this);
                return false;
            }
        }

        NetworkObject enemyObject = runner.Spawn(
            selectedCandidate.Prefab,
            position,
            rotation,
            inputAuthority: null,
            onBeforeSpawned: (callbackRunner, instance) =>
            {
                if (instance != null)
                {
                    if (instance.TryGetBehaviour(out EnemyCharacter character))
                    {
                        character.PopulationOrigin = origin;
                        character.ThreatCost = selectedCandidate.ThreatCost;
                        character.EnemyLootSeed = enemyLootSeed;
                        character.EnemyAdditionalLootChanceBasisPoints = additionalLootChanceBasisPoints;
                        character.EnemyLootDisabled = disableLoot;
                        if (encounterId > 0)
                        {
                            character.EncounterIdValue = encounterId;
                            character.EncounterMemberKey = encounterMemberKey;
                        }
                    }

                    if (instance.TryGetBehaviour(out EnemyMovementAIController controller))
                    {
                        controller.InitializePatrolRoute(resolvedRoute);
                    }
                    else
                    {
                        if (instance.TryGetBehaviour(out ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController _))
                        {
                            // Specter uses leashed floating locomotion and annular displacement
                        }
                        else
                        {
                            Debug.LogError("[NetworkSpawnManager] Spawned enemy has no EnemyMovementAIController or SpecterAIController.", instance);
                        }
                    }
                }
            });

        if (enemyObject == null)
        {
            Debug.LogError("Cannot spawn enemy: Fusion returned a null NetworkObject.", this);
            return false;
        }

        _spawnedEnemies.Add(enemyObject);
        spawnedThreatCost = selectedCandidate.ThreatCost;
        return true;
    }

    internal static bool TryValidateEnemyLootConfiguration(
        NetworkRunner runner,
        NetworkObject enemyObject,
        ulong seed,
        int additionalLootChanceBasisPoints,
        out IReadOnlyList<LootEntry> content,
        out string error)
    {
        return TryValidateEnemyLootConfiguration(
            runner,
            enemyObject,
            seed,
            additionalLootChanceBasisPoints,
            dropProbabilityMultiplier: 1f,
            out content,
            out error);
    }

    internal static bool TryValidateEnemyLootConfiguration(
        NetworkRunner runner,
        NetworkObject enemyObject,
        ulong seed,
        int additionalLootChanceBasisPoints,
        float dropProbabilityMultiplier,
        out IReadOnlyList<LootEntry> content,
        out string error)
    {
        content = Array.Empty<LootEntry>();
        error = null;
        if (runner == null || enemyObject == null)
        {
            error = "The runner or enemy NetworkObject is missing.";
            return false;
        }

        EnemyCharacter enemyCharacter = enemyObject.GetComponent<EnemyCharacter>();
        LootContainerRandomContentConfig randomConfig = enemyObject.GetComponent<LootContainerRandomContentConfig>();
        NetworkPrefabId corpsePrefabId = enemyCharacter != null && enemyCharacter.CorpseLootContainerPrefab.IsValid
            ? runner.Config.PrefabTable.GetId((NetworkObjectGuid)enemyCharacter.CorpseLootContainerPrefab)
            : default;
        NetworkObject corpseTemplate = corpsePrefabId.IsValid
            ? runner.Config.PrefabTable.Load(corpsePrefabId, true)
            : null;
        NetworkLootContainer corpseTemplateContainer = corpseTemplate != null
            ? corpseTemplate.GetComponent<NetworkLootContainer>()
            : null;

        if (corpseTemplateContainer == null)
        {
            error = $"Enemy prefab '{enemyObject.name}' has no valid corpse {nameof(NetworkLootContainer)} prefab.";
            return false;
        }

        return TryRollEnemyLootContent(
            randomConfig,
            corpseTemplateContainer.LootCatalog,
            corpseTemplateContainer.SlotCapacity,
            seed,
            additionalLootChanceBasisPoints,
            dropProbabilityMultiplier,
            out content,
            out error);
    }

    internal static bool TryConfigureEnemyLootBeforeSpawn(
        NetworkRunner runner,
        NetworkObject instance,
        ulong seed,
        int additionalLootChanceBasisPoints,
        out string error)
    {
        return TryConfigureEnemyLootBeforeSpawn(
            runner,
            instance,
            seed,
            additionalLootChanceBasisPoints,
            dropProbabilityMultiplier: 1f,
            out error);
    }

    internal static bool TryConfigureEnemyLootBeforeSpawn(
        NetworkRunner runner,
        NetworkObject instance,
        ulong seed,
        int additionalLootChanceBasisPoints,
        float dropProbabilityMultiplier,
        out string error)
    {
        error = null;
        if (instance == null || !instance.TryGetBehaviour(out EnemyCharacter character))
        {
            error = $"The enemy {nameof(EnemyCharacter)} is missing.";
            return false;
        }

        if (!TryValidateEnemyLootConfiguration(
                runner,
                instance,
                seed,
                additionalLootChanceBasisPoints,
                dropProbabilityMultiplier,
                out _,
                out error))
        {
            return false;
        }

        character.EnemyLootSeed = seed;
        character.EnemyAdditionalLootChanceBasisPoints = additionalLootChanceBasisPoints;
        character.EnemyLootDisabled = false;
        return true;
    }

    internal static bool TryRollEnemyLootContent(
        LootContainerRandomContentConfig randomConfig,
        LootDefinitionCatalog catalog,
        int slotCapacity,
        ulong seed,
        int additionalLootChanceBasisPoints,
        out IReadOnlyList<LootEntry> content,
        out string error)
    {
        return TryRollEnemyLootContent(
            randomConfig,
            catalog,
            slotCapacity,
            seed,
            additionalLootChanceBasisPoints,
            dropProbabilityMultiplier: 1f,
            out content,
            out error);
    }

    internal static bool TryRollEnemyLootContent(
        LootContainerRandomContentConfig randomConfig,
        LootDefinitionCatalog catalog,
        int slotCapacity,
        ulong seed,
        int additionalLootChanceBasisPoints,
        float dropProbabilityMultiplier,
        out IReadOnlyList<LootEntry> content,
        out string error)
    {
        content = Array.Empty<LootEntry>();
        error = null;
        if (randomConfig == null || !randomConfig.enabled)
        {
            error = $"Enemy prefab requires an enabled {nameof(LootContainerRandomContentConfig)}.";
            return false;
        }

        if (!LootContainerContentTableValidation.TryCreateSnapshot(
                randomConfig.Table,
                catalog,
                slotCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                randomConfig.GemProfile,
                out ValidatedLootContainerContentSnapshot snapshot,
                out GemLootSnapshot gemSnapshot,
                out error) ||
            !LootContainerContentTableValidation.HasAdditionalStackCapacity(snapshot, out error) ||
            !LootContainerContentRoller.TryRoll(
                snapshot,
                gemSnapshot,
                seed,
                additionalLootChanceBasisPoints,
                hasChaosCoin: false,
                dropProbabilityMultiplier: dropProbabilityMultiplier,
                out content,
                out error) ||
            !LootContainerInitializationRules.TryBuild(
                content,
                catalog,
                slotCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                out _,
                out error))
        {
            return false;
        }

        if (content.Count == 0 && !snapshot.AllowEmpty && dropProbabilityMultiplier >= 1f)
        {
            error = "Non-empty enemy loot table produced zero entries.";
            return false;
        }

        return true;
    }
    private bool SpawnEnemy(NetworkRunner runner, SpawnGroupType groupType, Spawning.EnemyPopulationOrigin origin = Spawning.EnemyPopulationOrigin.Bootstrap)
    {
        return SpawnEnemy(runner, groupType, origin, int.MaxValue, out _);
    }

    private bool SpawnEnemy(
        NetworkRunner runner,
        SpawnGroupType groupType,
        Spawning.EnemyPopulationOrigin origin,
        int remainingThreatBudget,
        out int spawnedCost)
    {
        spawnedCost = 0;
        if (!_spawnPointLookup.TryGetValue(groupType, out Transform[] spawnPoints) || spawnPoints == null || spawnPoints.Length == 0)
        {
            Debug.LogError($"Cannot spawn enemy: No spawn points found for {groupType}.");
            return false;
        }

        System.Collections.Generic.List<int> availableIndices = new System.Collections.Generic.List<int>();
        for (int i = 0; i < spawnPoints.Length; i++)
        {
            if (!_usedEnemySpawnPoints.Contains(spawnPoints[i]))
            {
                availableIndices.Add(i);
            }
        }

        if (availableIndices.Count == 0)
        {
            Debug.LogWarning($"Cannot spawn enemy: No available spawn points remaining for {groupType}.");
            return false;
        }

        int selectedIndex = availableIndices[UnityEngine.Random.Range(0, availableIndices.Count)];
        Transform spawnPoint = spawnPoints[selectedIndex];

        if (SpawnEnemyAtTransform(runner, spawnPoint, origin, disableLoot: false, remainingThreatBudget, out spawnedCost))
        {
            _usedEnemySpawnPoints.Add(spawnPoint);
            Debug.Log($"Spawned enemy at {spawnPoint.position}.");
            return true;
        }

        return false;
    }

    private bool SpawnConfiguredLootContainers(NetworkRunner runner, SpawnGroupDefinition definition)
    {
        if (!_lootContainerPrefab.IsValid)
        {
            Debug.LogError(
                "[NetworkSpawnManager] Loot group skipped because LootContainer.prefab is not configured on the Gameplay scene manager.",
                this);
            return false;
        }

        if (!TryPrepareLootContentSnapshot(
                runner,
                _lootContainerPrefab,
                requireLocked: false,
                out ValidatedLootContainerContentSnapshot snapshot,
                out string preparationError))
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Loot group skipped because its random-content configuration is invalid. {preparationError}",
                this);
            return false;
        }

        if (_lockedChestChancePercent > 0 &&
            !TryPrepareLootContentSnapshot(
                runner,
                _lockedChestPrefab,
                requireLocked: true,
                out _,
                out string lockedPreparationError))
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Loot group skipped because its locked-chest configuration is invalid. {lockedPreparationError}",
                this);
            return false;
        }

        if (_coffinContainerChancePercent > 0 &&
            !TryPrepareLootContentSnapshot(
                runner,
                _coffinContainerPrefab,
                requireLocked: false,
                out _,
                out string coffinPreparationError))
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Loot group skipped because its coffin-container configuration is invalid. {coffinPreparationError}",
                this);
            return false;
        }

        if (!TryCalculateEffectiveAdditionalLootChance(
                out int additionalLootChanceBasisPoints,
                out string luckError))
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Loot group skipped because effective Luck could not be calculated. {luckError}",
                this);
            return false;
        }

        if (!EnsureLootSessionSeed(runner))
        {
            Debug.LogError("[NetworkSpawnManager] Loot group skipped because a server-owned session seed could not be created.", this);
            return false;
        }

        bool completed = true;

        int spawnCount = InitialSpawnGroupPolicy.GetLootSpawnCount(definition, out bool wasClamped);
        if (wasClamped)
        {
            Debug.LogWarning(
                $"[NetworkSpawnManager] Loot group requested {definition.Amount} containers but has only {definition.SpawnPoints.Length} points. Spawning was limited to {spawnCount}.",
                this);
        }

        for (int spawnIndex = 0; spawnIndex < spawnCount; spawnIndex++)
        {
            if (_lootSpawnState.ContainsPoint(spawnIndex))
            {
                continue;
            }

            ulong containerSeed = LootContainerSeedRules.Derive(
                _lootSessionSeed,
                _currentSceneLoadGeneration,
                (int)SpawnGroupType.Loot,
                spawnIndex);
            NetworkObject lootContainer = SpawnLootContainer(
                runner,
                SpawnGroupType.Loot,
                spawnIndex,
                containerSeed,
                additionalLootChanceBasisPoints,
                out bool fatalIntegrationFailure);
            if (lootContainer == null)
            {
                if (fatalIntegrationFailure)
                {
                    completed = false;
                    break;
                }

                continue;
            }

            _lootSpawnState.TryRecordSuccessfulSpawn(spawnIndex, lootContainer);
        }

        return completed;
    }

    /// <summary>An unset coffin reference must never match another unset prefab reference.</summary>
    private bool IsCoffinContainerPrefab(NetworkPrefabRef prefab)
    {
        return _coffinContainerPrefab.IsValid && prefab == _coffinContainerPrefab;
    }

    private bool IsJarBreakablePrefab(NetworkPrefabRef prefab)
    {
        return _jarBreakablePrefab.IsValid && prefab == _jarBreakablePrefab;
    }

    private NetworkObject SpawnLootContainer(
        NetworkRunner runner,
        SpawnGroupType group,
        int spawnIndex,
        ulong containerSeed,
        int additionalLootChanceBasisPoints,
        out bool fatalIntegrationFailure)
    {
        fatalIntegrationFailure = false;
        if (runner == null || runner != _runner || !runner.IsServer ||
            group != SpawnGroupType.Loot || !_lootContainerPrefab.IsValid)
        {
            return null;
        }

        // A locked chest keeps its own look; the coffin only replaces the standard container's look.
        NetworkPrefabRef selectedPrefab = LockedChestSpawnRules.ShouldSpawnLocked(
            containerSeed,
            _lockedChestChancePercent,
            spawnIndex,
            GuaranteeFirstLockedChestForTesting)
            ? _lockedChestPrefab
            : CoffinContainerSpawnRules.ShouldSpawnCoffin(containerSeed, _coffinContainerChancePercent)
                ? _coffinContainerPrefab
                : _lootContainerPrefab;
        if (!selectedPrefab.IsValid)
        {
            return null;
        }

        GetSpawnTransform(group, spawnIndex, out Vector3 position, out Quaternion rotation);
        bool callbackApplied = false;
        NetworkObject callbackObject = null;
        NetworkLootContainer callbackContainer = null;
        NetworkObject lootContainer = runner.Spawn(
            selectedPrefab,
            position,
            rotation,
            inputAuthority: null,
            onBeforeSpawned: (callbackRunner, instance) =>
            {
                callbackObject = instance;
                callbackContainer = instance != null
                    ? instance.GetComponent<NetworkLootContainer>()
                    : null;
                callbackApplied = callbackContainer != null &&
                    callbackContainer.TrySetRandomGenerationOverride(
                        callbackRunner,
                        instance,
                        containerSeed,
                        additionalLootChanceBasisPoints);
            });

        if (lootContainer == null)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Loot container spawn failed at point {spawnIndex}, position {position}.",
                this);
            return null;
        }

        bool initializedSuccessfully = lootContainer.Id.IsValid &&
            ReferenceEquals(callbackObject, lootContainer) &&
            callbackContainer != null &&
            callbackContainer.Object == lootContainer &&
            callbackApplied &&
            callbackContainer.IsInitialized &&
            callbackContainer.IsAvailable &&
            callbackContainer.GenerationState == LootSourceGenerationState.Pending;

        if (!initializedSuccessfully)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Loot container initialization failed at point {spawnIndex}, position {position}, seed {containerSeed}. " +
                $"objectValid={lootContainer.Id.IsValid}, callbackApplied={callbackApplied}, " +
                $"initialized={callbackContainer != null && callbackContainer.IsInitialized}, " +
                $"available={callbackContainer != null && callbackContainer.IsAvailable}. The instance will be despawned.",
                lootContainer);

            if (lootContainer.Id.IsValid)
            {
                NetworkId spawnedId = lootContainer.Id;
                try
                {
                    runner.Despawn(lootContainer);
                    if (runner.TryFindObject(spawnedId, out NetworkObject remainingObject) &&
                        ReferenceEquals(remainingObject, lootContainer))
                    {
                        fatalIntegrationFailure = true;
                        Debug.LogError(
                            $"[NetworkSpawnManager] Compensating despawn did not remove loot object {spawnedId}. Remaining Loot points will not be processed.",
                            lootContainer);
                    }
                }
                catch (Exception exception)
                {
                    fatalIntegrationFailure = true;
                    Debug.LogException(exception, lootContainer);
                    Debug.LogError(
                        $"[NetworkSpawnManager] Compensating despawn failed for loot object {spawnedId}. Remaining Loot points will not be processed.",
                        lootContainer);
                }
            }

            return null;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log(
            $"[NetworkSpawnManager] Loot roll generation={_currentSceneLoadGeneration}, point={spawnIndex}, sessionSeed={_lootSessionSeed}, containerSeed={containerSeed}.",
            lootContainer);
#endif
        Debug.Log(
            $"[NetworkSpawnManager] Spawned loot container at point {spawnIndex}, position {position}.",
            lootContainer);
        return lootContainer;
    }

    private bool TryPrepareLootContentSnapshot(
        NetworkRunner runner,
        NetworkPrefabRef prefab,
        bool requireLocked,
        out ValidatedLootContainerContentSnapshot snapshot,
        out string error)
    {
        snapshot = null;
        error = null;

        if (runner == null || runner != _runner || !runner.IsServer || runner.Config == null)
        {
            error = "Runner is missing, mismatched, or lacks server authority.";
            return false;
        }

        NetworkPrefabId prefabId = runner.Config.PrefabTable.GetId((NetworkObjectGuid)prefab);
        if (!prefabId.IsValid)
        {
            error = "The configured loot prefab is not registered in Fusion's prefab table.";
            return false;
        }

        NetworkObject prefabObject = runner.Config.PrefabTable.Load(prefabId, true);
        if (prefabObject == null)
        {
            error = "Fusion could not synchronously resolve the configured loot prefab.";
            return false;
        }

        NetworkLootContainer container = prefabObject.GetComponent<NetworkLootContainer>();
        LootContainerRandomContentConfig randomConfig = prefabObject.GetComponent<LootContainerRandomContentConfig>();
        if (container == null)
        {
            error = "The configured loot prefab has no NetworkLootContainer on its root.";
            return false;
        }

        if (requireLocked && !container.StartsLocked)
        {
            error = "The configured locked-chest prefab must start locked.";
            return false;
        }

        if (randomConfig == null || !randomConfig.enabled)
        {
            error = "The configured loot prefab has no enabled random-content configuration on its root.";
            return false;
        }

        if (!container.StartsAvailable)
        {
            error = "The production loot prefab must start available after successful initialization.";
            return false;
        }

        if (!LootContainerContentTableValidation.TryCreateSnapshot(
                randomConfig.Table,
                container.LootCatalog,
                container.SlotCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                randomConfig.GemProfile,
                out snapshot,
                out _,
                out error))
        {
            return false;
        }

        return LootContainerContentTableValidation.HasAdditionalStackCapacity(
            snapshot,
            out error);
    }

    private bool EnsureLootSessionSeed(NetworkRunner runner)
    {
        if (_hasLootSessionSeed)
        {
            return true;
        }

        if (runner == null || runner != _runner || !runner.IsServer)
        {
            return false;
        }

        var bytes = new byte[sizeof(ulong)];
        using (RandomNumberGenerator generator = RandomNumberGenerator.Create())
        {
            generator.GetBytes(bytes);
        }

        _lootSessionSeed = BitConverter.ToUInt64(bytes, 0);
        _hasLootSessionSeed = true;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log($"[NetworkSpawnManager] Created authoritative loot session seed {_lootSessionSeed}.", this);
#endif
        return true;
    }

    private bool TryCalculateEffectiveAdditionalLootChance(
        out int additionalLootChanceBasisPoints,
        out string error)
    {
        additionalLootChanceBasisPoints = 0;
        error = null;
        if (_launchContext?.ParticipantProfileIds == null ||
            _launchContext.ParticipantProfileIds.Count == 0)
        {
            error = "The frozen initial Raid cohort is unavailable.";
            return false;
        }

        var participantAttributes = new List<CharacterAttributeState>(
            _launchContext.ParticipantProfileIds.Count);
        for (int index = 0; index < _launchContext.ParticipantProfileIds.Count; index++)
        {
            ProfileId profileId = _launchContext.ParticipantProfileIds[index];
            if (!_admittedProfiles.TryGetValue(profileId.Value, out PlayerRef player) ||
                !_spawnedPlayers.TryGetValue(player, out NetworkObject participantObject) ||
                participantObject == null ||
                !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                !participant.TryGetCharacterAttributeState(out CharacterAttributeState attributes))
            {
                error = $"Participant attributes are unavailable for initial profile '{profileId.Value}'.";
                return false;
            }

            participantAttributes.Add(attributes);
        }

        if (!RaidEffectiveLuckCalculator.TryCalculateAdditionalLootChanceBasisPoints(
                participantAttributes,
                ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration,
                out additionalLootChanceBasisPoints))
        {
            error = "The admitted attribute snapshots could not produce effective Luck.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Rolls the Dungeon socket Altar once for this Raid (15%, at most one, one authored point) and spawns it. Returns false only
    /// for an integration failure that must stop the bootstrap; a missing group, an unset prefab or a roll that passes nothing spawn
    /// nothing and return true.
    /// </summary>
    private bool SpawnConfiguredSocketAltar(NetworkRunner runner, IReadOnlyList<SpawnGroupDefinition> groups)
    {
        if (runner == null || runner != _runner || !runner.IsServer)
        {
            return false;
        }

        if (SocketAltarSpawnRules.CollectPoints(groups, _socketAltarPointBuffer) == 0)
        {
            // The scene has no Altar markers (Gameplay and the elevation sandbox among them): nothing to do, nothing to log.
            return true;
        }

        if (!_socketAltarPrefab.IsValid)
        {
            Debug.LogWarning(
                "[NetworkSpawnManager] The scene has Socket Altar markers but its manager has no Altar prefab. No Altar will spawn in this Raid.",
                this);
            return true;
        }

        if (!EnsureLootSessionSeed(runner))
        {
            Debug.LogError("[NetworkSpawnManager] The Altar roll was skipped because a server-owned session seed could not be created.", this);
            return false;
        }

        if (!SocketAltarSpawnRules.TryRoll(
                _socketAltarSpawnState,
                groups,
                _lootSessionSeed,
                _currentSceneLoadGeneration,
                _socketAltarPointBuffer,
                out Transform point))
        {
            return true;
        }

        NetworkObject altar = SpawnSocketAltar(runner, point, out bool fatalIntegrationFailure);
        if (altar != null)
        {
            _socketAltarSpawnState.RecordSpawn(altar);
        }

        return !fatalIntegrationFailure;
    }

    private NetworkObject SpawnSocketAltar(NetworkRunner runner, Transform point, out bool fatalIntegrationFailure)
    {
        fatalIntegrationFailure = false;
        if (runner == null || runner != _runner || !runner.IsServer || point == null || !_socketAltarPrefab.IsValid)
        {
            return null;
        }

        NetworkPrefabId prefabId = runner.Config != null
            ? runner.Config.PrefabTable.GetId((NetworkObjectGuid)_socketAltarPrefab)
            : default;
        if (!prefabId.IsValid)
        {
            Debug.LogError("[NetworkSpawnManager] The configured Altar prefab is not registered in Fusion's prefab table. No Altar will spawn in this Raid.", this);
            return null;
        }

        Vector3 position = point.position;
        bool callbackApplied = false;
        NetworkObject callbackObject = null;
        NetworkSocketAltar callbackAltar = null;
        NetworkObject altarObject = runner.Spawn(
            _socketAltarPrefab,
            position,
            point.rotation,
            inputAuthority: null,
            onBeforeSpawned: (_, instance) =>
            {
                callbackObject = instance;
                callbackAltar = instance != null ? instance.GetComponent<NetworkSocketAltar>() : null;
                callbackApplied = callbackAltar != null;
            });

        if (altarObject == null)
        {
            Debug.LogError($"[NetworkSpawnManager] Altar spawn failed at point '{point.name}', position {position}.", this);
            return null;
        }

        bool initializedSuccessfully = altarObject.Id.IsValid &&
            ReferenceEquals(callbackObject, altarObject) &&
            callbackApplied &&
            callbackAltar.Object == altarObject;
        if (!initializedSuccessfully)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Altar initialization failed at point '{point.name}', position {position}. The instance will be despawned.",
                altarObject);
            CompensateFailedSpawn(runner, altarObject, "altar", ref fatalIntegrationFailure);
            return null;
        }

        Debug.Log($"[NetworkSpawnManager] Spawned socket Altar at point '{point.name}', position {position}.", altarObject);
        return altarObject;
    }

    private bool SpawnConfiguredBreakables(NetworkRunner runner, SpawnGroupDefinition definition)
    {
        if (!_breakablePrefab.IsValid)
        {
            Debug.LogError(
                "[NetworkSpawnManager] Breakables group skipped because its network prefab is not configured.",
                this);
            return false;
        }

        if (!TryPrepareBreakableContentSnapshot(
                runner,
                _breakablePrefab,
                out ValidatedLootContainerContentSnapshot snapshot,
                out string preparationError))
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Breakables group skipped because its configuration is invalid. {preparationError}",
                this);
            return false;
        }

        if (_jarBreakableChancePercent > 0 &&
            !TryPrepareBreakableContentSnapshot(
                runner,
                _jarBreakablePrefab,
                out _,
                out string jarPreparationError))
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Breakables group skipped because its jar configuration is invalid. {jarPreparationError}",
                this);
            return false;
        }

        if (!TryCalculateEffectiveAdditionalLootChance(
                out int additionalLootChanceBasisPoints,
                out string luckError))
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Breakables group skipped because effective Luck could not be calculated. {luckError}",
                this);
            return false;
        }

        if (!EnsureLootSessionSeed(runner))
        {
            Debug.LogError(
                "[NetworkSpawnManager] Breakables group skipped because a server-owned session seed could not be created.",
                this);
            return false;
        }

        bool completed = true;

        int spawnCount = InitialSpawnGroupPolicy.GetPointBoundedSpawnCount(
            definition,
            out bool wasClamped);
        if (wasClamped)
        {
            Debug.LogWarning(
                $"[NetworkSpawnManager] Breakables group requested {definition.Amount} objects but has only {definition.SpawnPoints.Length} points. Spawning was limited to {spawnCount}.",
                this);
        }

        for (int spawnIndex = 0; spawnIndex < spawnCount; spawnIndex++)
        {
            if (_breakableSpawnState.ContainsPoint(spawnIndex))
            {
                continue;
            }

            ulong dropSeed = LootContainerSeedRules.Derive(
                _lootSessionSeed,
                _currentSceneLoadGeneration,
                (int)SpawnGroupType.Breakables,
                spawnIndex);
            NetworkObject breakableObject = SpawnBreakable(
                runner,
                spawnIndex,
                dropSeed,
                additionalLootChanceBasisPoints,
                out bool fatalIntegrationFailure);
            if (breakableObject == null)
            {
                if (fatalIntegrationFailure)
                {
                    completed = false;
                    break;
                }

                continue;
            }

            _breakableSpawnState.TryRecordSuccessfulSpawn(spawnIndex, breakableObject);
        }

        return completed;
    }

    private NetworkObject SpawnBreakable(
        NetworkRunner runner,
        int spawnIndex,
        ulong dropSeed,
        int additionalLootChanceBasisPoints,
        out bool fatalIntegrationFailure)
    {
        fatalIntegrationFailure = false;
        if (runner == null || runner != _runner || !runner.IsServer ||
            !_breakablePrefab.IsValid)
        {
            return null;
        }

        GetSpawnTransform(
            SpawnGroupType.Breakables,
            spawnIndex,
            out Vector3 position,
            out Quaternion rotation);
        NetworkPrefabRef prefab = JarBreakableSpawnRules.ShouldSpawnJar(dropSeed, _jarBreakableChancePercent)
            ? _jarBreakablePrefab
            : _breakablePrefab;
        bool callbackApplied = false;
        NetworkObject callbackObject = null;
        BreakableObject callbackBreakable = null;
        NetworkObject breakableObject = runner.Spawn(
            prefab,
            position,
            rotation,
            inputAuthority: null,
            onBeforeSpawned: (callbackRunner, instance) =>
            {
                callbackObject = instance;
                callbackBreakable = instance != null
                    ? instance.GetComponent<BreakableObject>()
                    : null;
                callbackApplied = callbackBreakable != null &&
                    callbackBreakable.TrySetRandomGenerationOverride(
                        callbackRunner,
                        instance,
                        dropSeed,
                        additionalLootChanceBasisPoints);
            });

        if (breakableObject == null)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Breakable spawn failed at point {spawnIndex}, position {position}.",
                this);
            return null;
        }

        bool initializedSuccessfully = breakableObject.Id.IsValid &&
            ReferenceEquals(callbackObject, breakableObject) &&
            callbackBreakable != null &&
            callbackBreakable.Object == breakableObject &&
            callbackApplied &&
            callbackBreakable.GenerationState == LootSourceGenerationState.Pending;
        if (!initializedSuccessfully)
        {
            Debug.LogError(
                $"[NetworkSpawnManager] Breakable initialization failed at point {spawnIndex}, position {position}, seed {dropSeed}. The instance will be despawned.",
                breakableObject);
            CompensateFailedSpawn(
                runner,
                breakableObject,
                "breakable",
                ref fatalIntegrationFailure);
            return null;
        }

        Debug.Log(
            $"[NetworkSpawnManager] Spawned breakable at point {spawnIndex}, position {position}.",
            breakableObject);
        return breakableObject;
    }

    private bool TryPrepareBreakableContentSnapshot(
        NetworkRunner runner,
        NetworkPrefabRef breakablePrefab,
        out ValidatedLootContainerContentSnapshot snapshot,
        out string error)
    {
        snapshot = null;
        error = null;

        if (runner == null || runner != _runner || !runner.IsServer || runner.Config == null)
        {
            error = "Runner is missing, mismatched, or lacks server authority.";
            return false;
        }

        NetworkPrefabId prefabId = runner.Config.PrefabTable.GetId((NetworkObjectGuid)breakablePrefab);
        if (!prefabId.IsValid)
        {
            error = "The configured breakable prefab is not registered in Fusion's prefab table.";
            return false;
        }

        NetworkObject prefabObject = runner.Config.PrefabTable.Load(prefabId, true);
        BreakableObject breakable = prefabObject != null
            ? prefabObject.GetComponent<BreakableObject>()
            : null;
        if (breakable == null)
        {
            error = "The configured prefab has no BreakableObject on its root.";
            return false;
        }

        if (!breakable.PickupPrefab.IsValid)
        {
            error = "The breakable has no valid pickup prefab.";
            return false;
        }

        NetworkPrefabId pickupPrefabId =
            runner.Config.PrefabTable.GetId((NetworkObjectGuid)breakable.PickupPrefab);
        NetworkObject pickupPrefab = pickupPrefabId.IsValid
            ? runner.Config.PrefabTable.Load(pickupPrefabId, true)
            : null;
        NetworkLootPickup pickup = pickupPrefab != null
            ? pickupPrefab.GetComponent<NetworkLootPickup>()
            : null;
        if (pickup == null || pickup.LootCatalog != breakable.LootCatalog)
        {
            error = "The pickup prefab is missing, unregistered, or uses a different loot catalog.";
            return false;
        }

        if (breakable.DropCapacity <= 0 ||
            breakable.LootTable == null ||
            breakable.LootTable.MaximumDistinctStacks > breakable.DropCapacity)
        {
            error = "The breakable table and drop offsets have incompatible capacities.";
            return false;
        }

        if (!LootContainerContentTableValidation.TryCreateSnapshot(
                breakable.LootTable,
                breakable.LootCatalog,
                breakable.DropCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                breakable.GemProfile,
                out snapshot,
                out _,
                out error))
        {
            return false;
        }

        return LootContainerContentTableValidation.HasAdditionalStackCapacity(
            snapshot,
            out error);
    }

    private static void CompensateFailedSpawn(
        NetworkRunner runner,
        NetworkObject spawnedObject,
        string objectKind,
        ref bool fatalIntegrationFailure)
    {
        if (runner == null || spawnedObject == null || !spawnedObject.Id.IsValid)
        {
            return;
        }

        NetworkId spawnedId = spawnedObject.Id;
        try
        {
            runner.Despawn(spawnedObject);
            if (runner.TryFindObject(spawnedId, out NetworkObject remainingObject) &&
                ReferenceEquals(remainingObject, spawnedObject))
            {
                fatalIntegrationFailure = true;
                Debug.LogError(
                    $"[NetworkSpawnManager] Compensating despawn did not remove {objectKind} object {spawnedId}.",
                    spawnedObject);
            }
        }
        catch (Exception exception)
        {
            fatalIntegrationFailure = true;
            Debug.LogException(exception, spawnedObject);
        }
    }

    public override void OnPlayerLeft(NetworkRunner runner, PlayerRef player)
    {
        if (!runner.IsServer || runner != _runner)
            return;

        if (_startupContext.IsValid &&
            _startupContext.Mode == SessionStartupMode.HostMigrationResume &&
            (_hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Open ||
             _hostMigrationRecoveryState == HostMigrationRecoveryWindowState.Sealing) &&
            TryResolveHostMigrationProfile(player, out ProfileId migrationProfileId))
        {
            bool terminal = false;
            if (_restoredHostMigrationParticipants.TryGetValue(
                    migrationProfileId,
                    out NetworkObject restoredParticipant) &&
                restoredParticipant != null &&
                restoredParticipant.TryGetBehaviour(out NetworkRaidParticipant migrationParticipant))
            {
                var key = new ControlledReturnKey(
                    migrationProfileId.Value,
                    migrationParticipant.RaidGenerationId.ToString());
                bool completedTerminalState =
                    (migrationParticipant.State == RaidParticipantState.Extracted &&
                     !HostMigrationRetentionPolicy.IsExtractionCommitPending(
                         migrationParticipant.State,
                         migrationParticipant.ExtractionExperiencePhase)) ||
                    migrationParticipant.State == RaidParticipantState.Aborted;
                terminal |= migrationParticipant.IsReturnAuthorized ||
                            completedTerminalState ||
                            _controlledReturns.IsTerminal(in key);
            }

            _earlyHostMigrationReconnects.Remove(migrationProfileId);
            RemoveRecoveredHostMigrationProfile(
                migrationProfileId,
                player,
                requeue: !terminal);
            if (!terminal && _hostMigrationRetainedProfiles.Contains(migrationProfileId))
            {
                ReRetainHostMigrationProfile(migrationProfileId);
            }

            if (terminal)
            {
                _hostMigrationEligibleProfiles.Remove(migrationProfileId);
                _hostMigrationUnresolvedProfiles.Add(migrationProfileId);
            }

            Debug.Log(
                $"[HM-MULTI] PlayerLeft invalidated recovered profile '{migrationProfileId.Value}' during {_hostMigrationRecoveryState}.",
                this);
            return;
        }

        if (!_spawnedPlayers.TryGetValue(player, out NetworkObject participantObject) ||
            participantObject == null ||
            !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
        {
            // FIX-03: the mapping must be read before RemovePlayerRouting drops it.
            RecordRequiredAdmissionLoss(player, "left before being admitted and spawned");
            RemovePlayerRouting(player);
            Debug.LogWarning(
                $"[NetworkSpawnManager] Player {player} left without an authoritative participant mapping. " +
                "The departure was not classified as a Controlled Return.",
                this);
            return;
        }

        string profileId = participant.ProfileId.ToString();
        string generationId = participant.RaidGenerationId.ToString();
        var departureKey = new ControlledReturnKey(profileId, generationId);
        bool controlledReturn = participant.State == RaidParticipantState.Defeated &&
            _controlledReturns.TryConsume(in departureKey);

        _spawnedPlayers.Remove(player);
        _spawnedAvatars.Remove(player, out NetworkObject avatarObject);
        RemovePlayerRouting(player);

        if (participant.State == RaidParticipantState.Defeated)
        {
            if (controlledReturn)
            {
                _controlledReturns.MarkTerminal(in departureKey);
                Debug.Log(
                    $"[RAID-SPECTATOR] Controlled Return consumed for ProfileId={profileId}, " +
                    $"RaidGenerationId={generationId}. Participant and corpse remain authoritative.",
                    participant);
            }
            else
            {
                Debug.LogWarning(
                    $"[RAID-SPECTATOR] Defeated participant '{profileId}' disconnected without a " +
                    "Controlled Return authorization. Preserving state for future recovery policy.",
                    participant);
            }

            return;
        }

        if (participant.State == RaidParticipantState.Extracted &&
             !participant.IsExtractionProgressionComplete)
        {
            _controlledReturns.MarkTerminal(in departureKey);
            if (avatarObject != null && !avatarObject.InputAuthority.IsNone)
            {
                avatarObject.AssignInputAuthority(PlayerRef.None);
            }

            var retainedProfileId = new ProfileId(profileId);
            _retainedPendingExtractionParticipants[retainedProfileId] = participantObject;
            if (avatarObject != null)
            {
                _retainedPendingExtractionAvatars[retainedProfileId] = avatarObject;
            }

            Debug.LogWarning(
                $"Participant '{profileId}' left while local progression durability remains " +
                $"pending; authoritative objects were retained. State={participant.State}; " +
                $"ExtractionPhase={participant.ExtractionExperiencePhase}.",
                participant);
            return;
        }

        bool isAvatarDowned = IsAvatarDowned(avatarObject);
#if UNITY_EDITOR
        if (_reconnectBudgetConfig == null)
        {
            _reconnectBudgetConfig = UnityEditor.AssetDatabase.LoadAssetAtPath<ReconnectBudgetConfig>(
                "Assets/Scriptable Objects/ReconnectBudgetConfig.asset");
        }
#endif
        bool hasValidBudgetConfig = _reconnectBudgetConfig != null && _reconnectBudgetConfig.TryValidate(out _);
        bool configValid = participant.TryGetBehaviour(out RaidParticipantConnectivity connectivity) && hasValidBudgetConfig;

        if (!hasValidBudgetConfig && participant.State == RaidParticipantState.Raiding)
        {
            Debug.LogError(
                $"[RAID-DISCONNECT] ReconnectBudgetConfig is missing or invalid on Host. " +
                $"Retaining participant '{profileId}' disabled; falling back to definitive disconnect.",
                this);
        }

        PlayerDepartureAction action = RaidPlayerDeparturePolicy.EvaluateDeparture(
            participant.State,
            isAvatarDowned,
            configValid);

        switch (action)
        {
            case PlayerDepartureAction.RetainDisconnected:
                if (avatarObject != null && !avatarObject.InputAuthority.IsNone)
                {
                    avatarObject.AssignInputAuthority(PlayerRef.None);
                }
                if (!participantObject.InputAuthority.IsNone)
                {
                    participantObject.AssignInputAuthority(PlayerRef.None);
                }

                if (connectivity != null)
                {
                    connectivity.IsDisconnected = true;
                }

                _disconnectedRegistry.Retain(participantObject);
                Debug.Log(
                    $"[RAID-DISCONNECT] Participant '{profileId}' disconnected. " +
                    $"Objects retained (State={participant.State}, Downed={isAvatarDowned}).",
                    participant);
                
                ReevaluateRetainedParticipantsFallback();
                UpdateMatchSessionGate();
                return;

            case PlayerDepartureAction.FinalizeDefeated:
            case PlayerDepartureAction.FinalizeExtracted:
            case PlayerDepartureAction.FinalizeAborted:
                _controlledReturns.MarkTerminal(in departureKey);
                break;

            case PlayerDepartureAction.FinalizeDefinitiveDisconnect:
                _controlledReturns.MarkTerminal(in departureKey);
                break;
        }

        bool preserveMaterialBody = participant.State == RaidParticipantState.Aborted &&
            participant.FinalizationCause ==
                ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed;

        if (avatarObject != null)
        {
            if (preserveMaterialBody)
            {
                if (!avatarObject.InputAuthority.IsNone)
                {
                    avatarObject.AssignInputAuthority(PlayerRef.None);
                }
            }
            else
            {
                runner.Despawn(avatarObject);
            }
        }

        if (participant.State == RaidParticipantState.Raiding)
        {
            PlayerExpeditionProgressionFinalizationResult progressionResult =
                participant.TryFinalizeDefinitiveDisconnectAfterMaterialClosure();
            if (!progressionResult.IsCompleted)
            {
                Debug.LogError(
                    $"Definitive disconnect for '{profileId}' could not finalize Progression " +
                    $"({progressionResult.Status}). Participant retained.",
                    participant);
                return;
            }
        }

        runner.Despawn(participantObject);

        Debug.Log($"Despawned participant for player {player}.");

        ReevaluateRetainedParticipantsFallback();
        UpdateMatchSessionGate();
    }

    private void ReevaluateRetainedParticipantsFallback()
    {
        IReadOnlyList<NetworkObject> retained = _disconnectedRegistry.RetainedParticipants;
        for (int i = retained.Count - 1; i >= 0; i--)
        {
            NetworkObject participantObject = retained[i];
            if (participantObject == null || !participantObject.IsValid || !participantObject.TryGetBehaviour(out NetworkRaidParticipant participant))
            {
                continue;
            }

            if (participant.State != RaidParticipantState.Raiding)
            {
                continue;
            }

            bool isAvatarDowned = false;
            NetworkObject avatarObject = null;
            if (participant.TryResolveCurrentAvatar(out avatarObject))
            {
                isAvatarDowned = IsAvatarDowned(avatarObject);
            }

            bool hasValidBudgetConfig = _reconnectBudgetConfig != null && _reconnectBudgetConfig.TryValidate(out _);
            bool configValid = participant.TryGetBehaviour(out RaidParticipantConnectivity connectivity) && hasValidBudgetConfig;

            PlayerDepartureAction action = RaidPlayerDeparturePolicy.EvaluateDeparture(
                participant.State,
                isAvatarDowned,
                configValid);

            if (action == PlayerDepartureAction.FinalizeDefinitiveDisconnect)
            {
                string profileId = participant.ProfileId.ToString();
                Debug.Log($"[RAID-DISCONNECT] Retained participant '{profileId}' has lost their decider. Finalizing definitively.", participant);
                
                string generationId = participant.RaidGenerationId.ToString();
                var departureKey = new ControlledReturnKey(profileId, generationId);
                _controlledReturns.MarkTerminal(in departureKey);

                if (avatarObject != null)
                {
                    _runner.Despawn(avatarObject);
                }

                PlayerExpeditionProgressionFinalizationResult progressionResult =
                    participant.TryFinalizeDefinitiveDisconnectAfterMaterialClosure();
                if (!progressionResult.IsCompleted)
                {
                    Debug.LogError(
                        $"Definitive disconnect fallback for '{profileId}' could not finalize Progression " +
                        $"({progressionResult.Status}).",
                        participant);
                }

                _disconnectedRegistry.Remove(new ProfileId(profileId));
                _runner.Despawn(participantObject);
                UpdateMatchSessionGate();
            }
        }
    }

    private static bool IsAvatarDowned(NetworkObject avatarObject) =>
        avatarObject != null &&
        avatarObject.TryGetBehaviour(out PlayerCharacter character) &&
        character.IsDowned;

    private bool TryResolveHostMigrationProfile(
        PlayerRef player,
        out ProfileId profileId)
    {
        foreach (KeyValuePair<ProfileId, PlayerRef> pair in _hostMigrationRecoveredProfiles)
        {
            if (pair.Value == player)
            {
                profileId = pair.Key;
                return true;
            }
        }

        foreach (KeyValuePair<ProfileId, PlayerRef> pair in _earlyHostMigrationReconnects)
        {
            if (pair.Value == player)
            {
                profileId = pair.Key;
                return true;
            }
        }

        profileId = default;
        return false;
    }

    private void RemovePlayerRouting(PlayerRef player)
    {
        _admittedPlayers.Remove(player);
        _admissionData.Remove(player);

        string profileToRemove = null;
        foreach (KeyValuePair<string, PlayerRef> pair in _admittedProfiles)
        {
            if (pair.Value == player)
            {
                profileToRemove = pair.Key;
                break;
            }
        }

        if (profileToRemove != null)
        {
            _admittedProfiles.Remove(profileToRemove);
        }
    }
    public override void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason)
    {
        if (runner == _runner)
        {
            if (_hostMigrationCompletion != null &&
                !_hostMigrationCompletion.Task.IsCompleted)
            {
                CompleteHostMigration(
                    HostMigrationCompletionStatus.Failure,
                    $"Replacement runner shut down before migration completion. Reason={shutdownReason}.");
            }
            _admittedPlayers.Clear();
            _spawnedPlayers.Clear();
            _spawnedAvatars.Clear();
            _disconnectedRegistry.Clear();
            _controlledReturns.Clear();
            _admittedProfiles.Clear();
            _lostRequiredAdmissionProfiles.Clear();
            _spawnedEnemies.Clear();
        _usedEnemySpawnPoints.Clear();
            _lootSpawnState.Clear();
            _breakableSpawnState.Clear();
            _socketAltarSpawnState.Clear();
            _lootSessionSeed = 0;
            _hasLootSessionSeed = false;
            _spawnPointLookup.Clear();
            _playerSpawnAreas = null;
            _matchController = null;
            _encounterRegistry = null;
            _runner = null;
            _sceneSpawnPointConfiguration = null;
            _currentSceneLoadGeneration = 0;
            _lastCompletedSceneLoadGeneration = -1;
            _sceneLoadState = SceneLoadProcessingState.None;
            _sceneSpawnStatus = SceneSpawnConfigurationStatus.None;
            _spawnsBlocked = true;

            _resumedScenePipelineReady = false;
            _snapshotRestoreReported = false;
            _snapshotRestoreSucceeded = false;
            ClearPendingHostMigrationRebindData();
            _hostMigrationCompletion = null;
            ClearHostMigrationRoster();
            RaidLootTraceabilityLedger.Clear(runner);
            Debug.Log("[NetworkSpawnManager] Shutdown complete. Cleared all states and references.");
        }
    }

    private bool CanUseCurrentSceneSpawnPoints(NetworkRunner runner)
    {
        if (runner != _runner)
            return false;

        if (_spawnsBlocked)
            return false;

        if (_sceneLoadState != SceneLoadProcessingState.Completed)
            return false;

        if (_sceneSpawnStatus != SceneSpawnConfigurationStatus.SpawnPointsReady)
            return false;

        if (_matchController == null || _matchController.Runner != runner)
            return false;

        NetworkMatchController.MatchPhase phase = _matchController.Phase;
        bool phaseAllowsSpawning = phase == NetworkMatchController.MatchPhase.WaitingForPlayers ||
                                   phase == NetworkMatchController.MatchPhase.Starting ||
                                   phase == NetworkMatchController.MatchPhase.InProgress;
        if (!phaseAllowsSpawning)
            return false;

        if (_sceneSpawnPointConfiguration == null)
            return false;

        return true;
    }

    /// <summary>
    /// Validates spawning that does not consume the current scene spawn-point configuration.
    /// </summary>
    private bool CanSpawnAtExplicitTransform(NetworkRunner runner)
    {
        if (runner == null || runner != _runner)
            return false;

        if (!runner.IsServer)
            return false;

        if (_matchController == null)
            return false;

        NetworkMatchController.MatchPhase phase = _matchController.Phase;
        return phase == NetworkMatchController.MatchPhase.WaitingForPlayers ||
               phase == NetworkMatchController.MatchPhase.Starting ||
               phase == NetworkMatchController.MatchPhase.InProgress;
    }

    public NetworkObject Spawn(
        NetworkPrefabRef prefab,
        SpawnGroupType group)
    {
        return Spawn(prefab, group, UnityEngine.Random.Range(0, int.MaxValue));
    }

    public NetworkObject Spawn(
        NetworkPrefabRef prefab,
        SpawnGroupType group,
        int spawnSeed)
    {
        if (_runner == null)
        {
            Debug.LogError("NetworkRunner not initialized.");
            return null;
        }

        if (!_runner.IsServer)
        {
            Debug.LogWarning("Only the server can spawn NetworkObjects.");
            return null;
        }

        if (group == SpawnGroupType.Loot ||
            group == SpawnGroupType.Breakables ||
            prefab == _lootContainerPrefab ||
            prefab == _lockedChestPrefab ||
            IsCoffinContainerPrefab(prefab) ||
            IsJarBreakablePrefab(prefab) ||
            prefab == _breakablePrefab)
        {
            Debug.LogError("[NetworkSpawnManager] Randomized scene entities must use their dedicated initial spawn pipeline.", this);
            return null;
        }

        if (!CanUseCurrentSceneSpawnPoints(_runner))
        {
            Debug.LogError("[NetworkSpawnManager] Spawn failed: Scene spawn points are unavailable or blocked.");
            return null;
        }

        GetSpawnTransform(
            group,
            spawnSeed,
            out Vector3 position,
            out Quaternion rotation);

        return _runner.Spawn(
            prefab,
            position,
            rotation);
    }

    public NetworkObject Spawn(
        NetworkPrefabRef prefab,
        Vector3 position,
        Quaternion rotation)
    {
        if (prefab == _lootContainerPrefab || prefab == _lockedChestPrefab || IsCoffinContainerPrefab(prefab) ||
            IsJarBreakablePrefab(prefab) || prefab == _breakablePrefab)
        {
            Debug.LogError("[NetworkSpawnManager] Randomized scene entities cannot bypass their dedicated initial-content pipeline.", this);
            return null;
        }

        if (!CanSpawnAtExplicitTransform(_runner))
        {
            Debug.LogError("[NetworkSpawnManager] Spawn failed: Runner is not initialized or lacks authority.");
            return null;
        }

        return _runner.Spawn(
            prefab,
            position,
            rotation);
    }

    private Transform GetSpawnTransform(
        SpawnGroupType group,
        int seed,
        out Vector3 position,
        out Quaternion rotation)
    {
        if (!_spawnPointLookup.TryGetValue(group, out Transform[] spawnPoints))
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            return null;
        }

        if (spawnPoints == null || spawnPoints.Length == 0)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            return null;
        }

        int spawnIndex = Mathf.Abs(seed) % spawnPoints.Length;

        Transform spawnPoint = spawnPoints[spawnIndex];

        position = spawnPoint.position;
        rotation = spawnPoint.rotation;
        
        return spawnPoint;
    }

    private bool TryGetPlayerSpawnTransform(
        int areaIndex,
        int pointIndex,
        out Vector3 position,
        out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.identity;
        if (_playerSpawnAreas == null || areaIndex < 0 || areaIndex >= _playerSpawnAreas.Count)
        {
            return false;
        }

        PlayerSpawnAreaDefinition area = _playerSpawnAreas[areaIndex];
        if (area?.SpawnPoints == null || pointIndex < 0 || pointIndex >= area.SpawnPoints.Count ||
            area.SpawnPoints[pointIndex] == null)
        {
            return false;
        }

        Transform spawnPoint = area.SpawnPoints[pointIndex];
        position = spawnPoint.position;
        rotation = spawnPoint.rotation;
        return true;
    }

    private bool TryValidatePlayerSpawnPreflight(out string failure)
    {
        return RaidParticipantSpawnRules.ValidateFreshSpawnPreflight(
            _launchContext,
            _playerSpawnAreas,
            out failure);
    }
    internal static bool IsReconnectReservationProofValid(string participantReservationId, string payloadReservationId)
    {
        if (string.IsNullOrEmpty(participantReservationId))
        {
            return true;
        }

        return !string.IsNullOrEmpty(payloadReservationId) &&
               string.Equals(participantReservationId, payloadReservationId, StringComparison.Ordinal);
    }

    private bool TryValidateReconnectToken(byte[] token, out RaidReconnectPayload payload)
    {
        return RaidReconnectPayloadCodec.TryDecode(token, out payload) && payload.IsValid;
    }

    /// <summary>
    /// Resolves the participant retained for the payload's profile. <paramref name="participant"/> is
    /// null when none is retained, which the admission rule treats as a rejection.
    /// </summary>
    private bool TryResolveRetainedReconnectParticipant(
        RaidReconnectPayload payload,
        out NetworkObject participantObject,
        out NetworkRaidParticipant participant)
    {
        participant = null;
        return _disconnectedRegistry.TryGetRetainedParticipant(payload.ProfileId, out participantObject) &&
               participantObject != null &&
               participantObject.TryGetBehaviour(out participant);
    }

    private static bool DoesReconnectGenerationMatch(
        NetworkRaidParticipant participant,
        RaidReconnectPayload payload)
    {
        return participant != null &&
               participant.RaidGenerationId.ToString() == payload.RaidGenerationId;
    }

    private bool TryHandleReconnectArrival(PlayerRef player, RaidReconnectPayload payload)
    {
        TryResolveRetainedReconnectParticipant(
            payload,
            out NetworkObject participantObject,
            out NetworkRaidParticipant participant);

        // SEC-59.4: Hardening reconnect proof against participant reservation
        string participantReservation = participant != null ? participant.LoadoutReservationId.ToString() : null;
        bool isReservationProofValid = participant == null ||
            IsReconnectReservationProofValid(participantReservation, payload.ReservationId);

        var returnKey = new ControlledReturnKey(payload.ProfileId.Value, payload.RaidGenerationId);
        RaidReconnectAdmissionDecision admission = RaidReconnectAdmissionRules.EvaluateArrival(
            _controlledReturns.IsTerminal(in returnKey),
            participant != null ? participant.State : (RaidParticipantState?)null,
            DoesReconnectGenerationMatch(participant, payload),
            isReservationProofValid);

        if (admission == RaidReconnectAdmissionDecision.Reject)
        {
            if (!isReservationProofValid)
            {
                Debug.LogWarning($"[SECURITY] Reconnect arrival rejected for {payload.ProfileId.Value}: ReservationId proof mismatch (expected '{participantReservation}', got '{payload.ReservationId}').");
            }
            else
            {
                Debug.LogWarning($"[NetworkSpawnManager] Reconnect arrival rejected for {payload.ProfileId.Value}.");
            }

            return false;
        }

        if (!TryBindRetainedParticipant(payload.ProfileId, player, participantObject, participant))
        {
            return false;
        }

        _disconnectedRegistry.Remove(payload.ProfileId);
        if (admission == RaidReconnectAdmissionDecision.AdmitDefeated)
        {
            Debug.Log(
                $"[RAID-RECONNECT] Defeated participant readmitted without an avatar. ProfileId={payload.ProfileId.Value}, " +
                $"NewPlayerRef={player}. Its defeat result was resolved while disconnected.",
                this);
        }

        UpdateMatchSessionGate();
        return true;
    }

    private bool TryBindRetainedParticipant(
        ProfileId profileId, 
        PlayerRef player, 
        NetworkObject participantObject, 
        NetworkRaidParticipant participant)
    {
        participantObject.AssignInputAuthority(player);
        _runner.SetPlayerObject(player, participantObject);
        _admittedPlayers.Add(player);
        _spawnedPlayers[player] = participantObject;
        _admittedProfiles[profileId.Value] = player;
        _retainedPendingExtractionParticipants.Remove(profileId);
        _retainedPendingExtractionAvatars.Remove(profileId);

        if (participant.State == RaidParticipantState.Raiding)
        {
            if (!participant.TryResolveCurrentAvatar(out NetworkObject avatar) || avatar == null)
            {
                throw new InvalidOperationException(
                    $"Raiding participant '{profileId}' has no restored avatar.");
            }

            avatar.AssignInputAuthority(player);
            _spawnedAvatars[player] = avatar;
        }
        else if (participant.State == RaidParticipantState.Extracted &&
                 participant.TryResolveCurrentAvatar(out NetworkObject extractedAvatar) &&
                 extractedAvatar != null)
        {
            // FIX-51: the pending extraction commit RPC/ACK target the avatar's Input Authority.
            extractedAvatar.AssignInputAuthority(player);
            _spawnedAvatars[player] = extractedAvatar;
            Debug.Log(
                $"[HM-MULTI] FIX-51 Extracted participant rebound for pending commit. " +
                $"ProfileId={profileId}, ExtractionPhase={participant.ExtractionExperiencePhase}.",
                this);
        }

        if (participantObject.TryGetBehaviour(out RaidParticipantConnectivity connectivity) &&
            connectivity.IsDisconnected)
        {
            connectivity.IsDisconnected = false;
            Debug.Log(
                $"[HM-MULTI] FIX-51 rebind cleared IsDisconnected. ProfileId={profileId}, " +
                $"RemainingBudgetTicks={connectivity.RemainingBudgetTicks}.",
                this);
        }

        TryBindRecoveredLocalPresentation(profileId, player, participant);
        SignalRosterChanged();
        Debug.Log(
            $"[NetworkSpawnManager] Participant rebound. ProfileId={profileId}, NewPlayerRef={player}, State={participant.State}.",
            this);
        return true;
    }

    private readonly RaidSessionGateTracker _sessionGateTracker = new();

    private void UpdateMatchSessionGate()
    {
        if (_matchController == null)
        {
            return;
        }

        // TASK-327: the session stays open for a retained participant defeated while disconnected too,
        // otherwise Fusion would refuse its reconnect before the Host admission gates run.
        bool hasRetained = _disconnectedRegistry.HasReadmittableRetainedParticipant();
        RaidSessionGateDecision decision = _matchController.SetSessionReopenState(hasRetained, _sessionGateTracker);
        _sessionGateTracker.Record(decision);
        LogSessionGateDecision(hasRetained, decision);
    }

    /// <summary>
    /// Re-applies a session gate decision that was deferred because the match controller was not
    /// ready (authority/phase) when it was made. No-op, and silent, when nothing is pending.
    /// </summary>
    internal void ReapplyDeferredSessionGate()
    {
        if (_sessionGateTracker.HasPendingDecision)
        {
            UpdateMatchSessionGate();
        }
    }

    private void LogSessionGateDecision(bool hasRetained, RaidSessionGateDecision decision)
    {
        bool isOpen = _runner != null && _runner.SessionInfo != null && _runner.SessionInfo.IsOpen;
        string signature =
            $"{hasRetained}|{_matchController.HasStateAuthority}|{_matchController.Phase}|{isOpen}|{_sessionGateTracker.LastRequestedIsOpen}|{decision.Deferral}";
        if (!_sessionGateTracker.ShouldLog(signature))
        {
            return;
        }

        Debug.Log(
            $"[HM-MULTI] FIX-51 session gate: hasRetained={hasRetained}, " +
            $"HasStateAuthority={_matchController.HasStateAuthority}, Phase={_matchController.Phase}, " +
            $"IsOpen={isOpen}, LastRequested={_sessionGateTracker.LastRequestedIsOpen}, Deferral={decision.Deferral}.",
            this);
    }

    /// <summary>
    /// Evaluates and executes the authoritative "continue without teammate" decision when a teammate's
    /// reconnection budget is exhausted. Forces target defeat, converts body to corpse loot and keeps the
    /// participant retained as Defeated so it can be readmitted if it reconnects (TASK-327); it is neither
    /// marked terminal nor removed from the disconnected registry. A target that is no longer a
    /// disconnected Raiding participant is rejected with no effect by <see cref="RaidTeammateAbsenceDecisionRules"/>.
    /// </summary>
    public bool TryConfirmTeammateAbsence(
        NetworkRaidParticipant requester,
        NetworkId targetParticipantId,
        out TeammateAbsenceDecisionResult result)
    {
        result = TeammateAbsenceDecisionResult.RejectedAlreadyResolved;
        if (_runner == null || !_runner.IsServer || requester == null)
        {
            return false;
        }

        if (!_runner.TryFindObject(targetParticipantId, out NetworkObject targetObject) ||
            targetObject == null ||
            !targetObject.TryGetBehaviour(out NetworkRaidParticipant targetParticipant))
        {
            result = TeammateAbsenceDecisionResult.RejectedAlreadyResolved;
            return false;
        }

        bool isTeammate = false;
        if (TryGetRaidInitialAffiliations(out RaidInitialAffiliationSnapshot affiliations))
        {
            isTeammate = affiliations.TryAreInitialTeammates(
                requester.RaidParticipantId,
                targetParticipant.RaidParticipantId,
                out bool areTeammates) && areTeammates;
        }

        bool isConfirmerConnected = !_disconnectedRegistry.IsRetained(new ProfileId(requester.ProfileId.ToString()));

        RaidConnectivitySnapshot targetSnapshot;
        if (targetObject.TryGetBehaviour(out RaidParticipantConnectivity targetConnectivity))
        {
            targetSnapshot = targetConnectivity.CreateSnapshot();
        }
        else
        {
            targetSnapshot = new RaidConnectivitySnapshot(
                _disconnectedRegistry.IsRetained(new ProfileId(targetParticipant.ProfileId.ToString())),
                0,
                targetParticipant.State);
        }

        bool isAvatarResolvable = targetParticipant.TryResolveCurrentAvatar(out NetworkObject avatarObject) && avatarObject != null;

        result = RaidTeammateAbsenceDecisionRules.Evaluate(
            targetSnapshot,
            isTeammate,
            isConfirmerConnected,
            requester.State,
            isAvatarResolvable);

        if (result != TeammateAbsenceDecisionResult.Confirmable)
        {
            Debug.LogWarning(
                $"[RAID-ABSENCE] Teammate absence confirmation rejected for target '{targetParticipant.ProfileId}' by requester '{requester.ProfileId}'. Reason={result}.",
                this);
            return false;
        }

        string targetProfileId = targetParticipant.ProfileId.ToString();

        bool defeatApplied = false;
        if (avatarObject.TryGetBehaviour(out PlayerCharacter character))
        {
            character.ForceDefinitiveDefeatFromAbsence();
            defeatApplied = targetParticipant.State == RaidParticipantState.Defeated;
        }

        if (!defeatApplied)
        {
            // Absence confirmation already required a resolvable avatar above.
            defeatApplied = targetParticipant.TryMarkDefeated(avatarObject);
        }

        if (!defeatApplied)
        {
            result = TeammateAbsenceDecisionResult.RejectedAlreadyResolved;
            Debug.LogWarning(
                $"[RAID-ABSENCE] Teammate absence confirmation rejected for target '{targetParticipant.ProfileId}' by requester '{requester.ProfileId}'. Forced defeat could not transition participant to Defeated.",
                this);
            return false;
        }

        if (targetConnectivity != null)
        {
            targetConnectivity.IsAbsenceConfirmed = true;
        }

        // TASK-327: the profile is neither marked terminal nor removed from the disconnected registry.
        // The confirmed-absent participant stays retained as Defeated and may be readmitted without an
        // avatar if it reconnects while the expedition continues (Raid Connectivity Continuity doc).
        UpdateMatchSessionGate();
        SignalRosterChanged();

        Debug.Log(
            $"[RAID-ABSENCE] Teammate absence confirmed for target '{targetProfileId}' by requester '{requester.ProfileId}'. Defeat executed; participant stays retained for a possible reconnect.",
            this);
        return true;
    }
}

public enum HostBootstrapResult
{
    BootstrapCompleted,
    HostAdmittedSpawnPending,
    AdmissionFailed,
    InvalidRunner,
    NoAuthority,
    InvalidCoordinator
}

using Fusion;
using Fusion.Photon.Realtime;
using Grimhold.Backend;
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class FusionSessionLauncher : MonoBehaviour, ISessionRunnerOwner
{
    private const float LocalAdmissionTimeoutSeconds = RaidAdmissionWindows.ClientAdmissionSeconds;
    [Header("Session")]
    [SerializeField]
    private string _sessionName;

    [Header("Spawning Configuration")]
    [SerializeField]
    private NetworkPrefabRef _raidPlayerPrefab;

    [SerializeField]
    private NetworkPrefabRef _raidParticipantPrefab;

    [SerializeField]
    private NetworkPrefabRef[] _enemyPrefabs;

    [Header("Post-MVP Enemies (Option A — disabled by default)")]
    [SerializeField]
    private Spawning.PostMvpEnemyConfig _postMvpEnemyConfig;

    private NetworkPrefabRef[] ResolveEffectiveEnemyPrefabs() =>
        _postMvpEnemyConfig != null
            ? _postMvpEnemyConfig.ResolveEffectiveEnemyPrefabs(_enemyPrefabs)
            : _enemyPrefabs;

    private Spawning.PostMvpEnemyFlags ResolvePostMvpEnemyFlags() =>
        _postMvpEnemyConfig != null
            ? _postMvpEnemyConfig.ActiveFlags
            : Spawning.PostMvpEnemyFlags.None;

    [Header("Coordinator Configuration")]
    [SerializeField]
    private NetworkPrefabRef _matchControllerPrefab;

    private NetworkRunner _runner;

    /// <summary>FIX-06: authoritative-ticket trace; no ticket contents or credentials are ever logged.</summary>
    private void TraceTicket(string traceEvent, string profile, string detail) =>
        RaidAdmissionDiagnostics.Trace(_runner, traceEvent, default, profile, detail, this);

    private async Task TraceTicketVerificationAsync(
        Task<(bool valid, AuthoritativeRaidAdmissionTicket ticket, string error)> verifyTask,
        string profile,
        float startedAt)
    {
        try
        {
            var (valid, _, error) = await verifyTask;
            TraceTicket(
                "TicketVerificationCompleted",
                profile,
                $"valid={valid} error={error ?? "none"} elapsedSeconds={(Time.realtimeSinceStartup - startedAt).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}");
        }
        catch (Exception ex)
        {
            TraceTicket("TicketVerificationFaulted", profile, $"exception={ex.GetType().Name}");
        }
    }
    private GameObject _runnerObject;
    private NetworkSpawnManager _spawnManager;
    private NetworkMatchController _matchController;
    private ExtractionSanctuaryAssignmentService _sanctuaryAssignmentService;
    private bool _isStarting;
    private LauncherShutdownListener _shutdownListener;
    private NetworkRunner _hostMigrationSourceRunner;

    private IRaidLaunchBackend _launchBackend = new RaidLaunchBackend();

    /// <summary>Overrides the HTTP boundary without replacing admission, storage or runner lifecycle.</summary>
    public void InitializeLaunchBackend(IRaidLaunchBackend backend) =>
        _launchBackend = backend ?? throw new ArgumentNullException(nameof(backend));

    public NetworkRunner Runner => _runner;
    public static int RaidPlayerCapacity => RaidSessionRules.MaxParticipants;
    public NetworkMatchController MatchController => _matchController;
    public ShutdownReason LastStartShutdownReason { get; private set; } = ShutdownReason.Ok;
    public SessionTransitionResult? LastLaunchFailure { get; private set; }
    public bool LastLaunchWasUnauthorized { get; private set; }
    public event Action<NetworkRunner, ShutdownReason> RunnerShutdownObserved;

    /// <summary>
    /// Returns whether a coordinated Client should keep waiting for its exact Host session.
    /// The Host creates the coordinated session initially closed and hidden until its
    /// initial scene and bootstrap are ready, so both GameNotFound and GameClosed
    /// represent transient availability states during coordinated launch.
    /// </summary>
    public static bool IsSessionAvailabilityPending(ShutdownReason shutdownReason) =>
        shutdownReason == ShutdownReason.GameNotFound || shutdownReason == ShutdownReason.GameClosed;

    /// <summary>
    /// Raid Host/Client arguments. The content-versioned app settings place the session in the Photon
    /// world of builds with the same catalogs; they are required, never defaulted.
    /// </summary>
    internal static StartGameArgs BuildSessionStartGameArgs(
        GameMode mode,
        string sessionName,
        byte[] connectionToken,
        INetworkSceneManager sceneManager,
        INetworkObjectProvider objectProvider,
        int initialSceneBuildIndex,
        FusionAppSettings appSettings)
    {
        if (appSettings == null) throw new ArgumentNullException(nameof(appSettings));
        if (objectProvider == null) throw new ArgumentNullException(nameof(objectProvider));

        var args = new StartGameArgs
        {
            GameMode = mode,
            SessionName = sessionName,
            PlayerCount = RaidPlayerCapacity,
            ConnectionToken = connectionToken,
            SceneManager = sceneManager,
            ObjectProvider = objectProvider,
            CustomPhotonAppSettings = appSettings
        };

        if (initialSceneBuildIndex >= 0)
        {
            var sceneInfo = new NetworkSceneInfo();
            sceneInfo.AddSceneRef(
                SceneRef.FromIndex(initialSceneBuildIndex),
                LoadSceneMode.Single);
            args.Scene = sceneInfo;
        }

        if (mode == GameMode.Client)
        {
            args.EnableClientSessionCreation = false;
        }
        else if (mode == GameMode.Host)
        {
            // Create host session initially closed and hidden to prevent race conditions
            args.IsOpen = false;
            args.IsVisible = false;
        }

        return args;
    }

    /// <summary>Raid reconnect Client arguments; same content-versioned app settings as the original session.</summary>
    internal static StartGameArgs BuildReconnectStartGameArgs(
        string sessionName,
        byte[] connectionToken,
        INetworkSceneManager sceneManager,
        INetworkObjectProvider objectProvider,
        FusionAppSettings appSettings)
    {
        if (appSettings == null) throw new ArgumentNullException(nameof(appSettings));
        if (objectProvider == null) throw new ArgumentNullException(nameof(objectProvider));

        return new StartGameArgs
        {
            GameMode = GameMode.Client,
            SessionName = sessionName,
            PlayerCount = RaidPlayerCapacity,
            ConnectionToken = connectionToken,
            SceneManager = sceneManager,
            ObjectProvider = objectProvider,
            EnableClientSessionCreation = false,
            CustomPhotonAppSettings = appSettings
        };
    }

    public Task<bool> StartCoordinatedSessionAsync(
        string sessionName,
        GameMode mode,
        string gameplaySceneName,
        RaidLaunchContext launchContext,
        PendingLoadoutReservation loadoutReservation = null,
        CancellationToken cancellationToken = default)
    {
        return StartSessionInternalAsync(
            sessionName,
            mode,
            SessionStartupContext.FreshSession,
            gameplaySceneName,
            launchContext,
            loadoutReservation,
            cancellationToken);
    }

    public async Task<bool> StartReconnectClientSessionAsync(
        RaidReconnectTicket ticket,
        CancellationToken cancellationToken = default)
    {
        if (!ticket.IsValid)
        {
            throw new ArgumentException("Cannot reconnect with an invalid ticket.", nameof(ticket));
        }

        if (!RaidReconnectPayloadCodec.TryEncode(ticket.ToPayload(), out byte[] token))
        {
            throw new InvalidOperationException("Failed to encode reconnect token.");
        }

        var profileId = ticket.ProfileId;
        var joinData = new PlayerJoinData(profileId);

        if (_isStarting || _runner != null)
        {
            LastStartShutdownReason = ShutdownReason.Error;
            return false;
        }

        _isStarting = true;
        LastStartShutdownReason = ShutdownReason.Ok;

        try
        {
            if (!SessionAppSettings.TryCreate(this, out FusionAppSettings appSettings))
            {
                LastStartShutdownReason = ShutdownReason.Error;
                return false;
            }

            if (!NetworkRunnerFactory.TryCreate(
                GameMode.Client,
                SessionStartupContext.FreshSession,
                _raidPlayerPrefab,
                _raidParticipantPrefab,
                ResolveEffectiveEnemyPrefabs(),
                in joinData,
                token,
                launchContext: null,
                loadoutReservation: null,
                this,
                appSettings,
                out var composition,
                postMvpEnemyFlags: ResolvePostMvpEnemyFlags()))
            {
                LastStartShutdownReason = ShutdownReason.Error;
                Debug.LogError("[FusionSessionLauncher] Failed to create runner composition via factory for reconnect.", this);
                return false;
            }

            _runnerObject = composition.RunnerObject;
            _runner = composition.Runner;
            _spawnManager = composition.SpawnManager;
            _sanctuaryAssignmentService = composition.SanctuaryAssignmentService;

            _shutdownListener = _runnerObject.AddComponent<LauncherShutdownListener>();
            _shutdownListener.Initialize(_runner, HandleRunnerShutdown);

            StartGameArgs args = BuildReconnectStartGameArgs(
                ticket.SessionName,
                token,
                composition.SceneManager,
                composition.ObjectProvider,
                appSettings);

            StartGameResult result = await _runner.StartGame(args);
            cancellationToken.ThrowIfCancellationRequested();

            if (!result.Ok)
            {
                LastStartShutdownReason = result.ShutdownReason;
                string auditMessage =
                    $"[AUDIT][FusionSessionLauncher] Reconnect StartGame {(IsSessionAvailabilityPending(result.ShutdownReason) ? "pending availability" : "FAILED")}. " +
                    $"Reason={result.ShutdownReason}. ErrorMessage={(result.ErrorMessage ?? "none")}. SessionName={ticket.SessionName}.";

                if (IsSessionAvailabilityPending(result.ShutdownReason))
                {
                    Debug.Log(auditMessage, this);
                }
                else
                {
                    Debug.LogError(auditMessage, this);
                }

                await ShutdownAndDestroyRunnerAsync();
                return false;
            }

            LastStartShutdownReason = ShutdownReason.Ok;

            if (!await WaitForLocalReconnectAdmissionAsync(profileId, cancellationToken))
            {
                // FIX-51: a runner that ended before the deadline was disconnected by the Host
                // (admission rejected); report it as terminal instead of looking like "no error".
                LastStartShutdownReason = RaidReconnectPolicy.ClassifyAdmissionFailure(_lastReconnectRunnerEnded);
                Debug.LogError(
                    $"[HM-MULTI] FIX-51 reconnect admission rejected by Host or timed out. " +
                    $"ProfileId={profileId.Value}, Reason={LastStartShutdownReason}.",
                    this);
                await ShutdownAndDestroyRunnerAsync();
                return false;
            }

            Debug.Log(
                $"Fusion reconnect session started. " +
                $"Session: {_runner.SessionInfo.Name}. " +
                $"Peer: Client.",
                this);

            return true;
        }
        catch (OperationCanceledException)
        {
            LastStartShutdownReason = ShutdownReason.Error;
            await ShutdownAndDestroyRunnerAsync();
            return false;
        }
        catch (Exception ex)
        {
            LastStartShutdownReason = ShutdownReason.Error;
            Debug.LogException(ex, this);
            await ShutdownAndDestroyRunnerAsync();
            throw;
        }
        finally
        {
            _isStarting = false;
        }
    }

    private async Task<bool> StartSessionInternalAsync(
        string sessionName,
        GameMode mode,
        SessionStartupContext startupContext,
        string initialSceneName,
        RaidLaunchContext launchContext = null,
        PendingLoadoutReservation loadoutReservation = null,
        CancellationToken cancellationToken = default)
    {
        LastLaunchFailure = null;
        LastLaunchWasUnauthorized = false;
        LastStartShutdownReason = ShutdownReason.Ok;

        if (!startupContext.IsValid)
            throw new ArgumentException("Invalid startup context provided to session launcher.");

        if (launchContext == null)
            throw new ArgumentNullException(nameof(launchContext), "Raid startup requires a canonical launch context.");

        if (string.IsNullOrEmpty(sessionName) || string.IsNullOrWhiteSpace(sessionName))
            throw new Exception("Invalid session code. The code cannot be empty or null.");

        // Acepta exclusivamente Host y Client
        if (mode != GameMode.Host && mode != GameMode.Client)
        {
            throw new ArgumentException($"Unsupported game mode: {mode}. Only GameMode.Host and GameMode.Client are supported.");
        }

        int initialSceneBuildIndex = -1;
        if (!string.IsNullOrWhiteSpace(initialSceneName))
        {
            initialSceneBuildIndex = NetworkSceneBuildIndexResolver.Resolve(initialSceneName);
            if (initialSceneBuildIndex < 0)
            {
                throw new ArgumentException(
                    $"Raid scene '{initialSceneName}' is not enabled in build settings.",
                    nameof(initialSceneName));
            }
        }

        // Valida el prefab del coordinador en modo Host, sólo si se requiere bootstrap del Host
        if (mode == GameMode.Host && startupContext.ShouldExecuteHostBootstrap && !_matchControllerPrefab.IsValid)
        {
            throw new InvalidOperationException("[FusionSessionLauncher] Match coordinator prefab is invalid or missing.");
        }

        // Resolved before any backend reservation or ticket work so a missing catalog aborts cleanly.
        if (!SessionAppSettings.TryCreate(this, out FusionAppSettings appSettings))
        {
            LastStartShutdownReason = ShutdownReason.Error;
            return false;
        }

        var profileId = LocalProfileProvider.GetOrCreateLocalProfile();
        var joinData = new PlayerJoinData(profileId);
        byte[] token;
        RaidAdmissionData admissionData = default;
        RaidAdmissionData localAdmissionData = default;
        LootDefinitionCatalog lootCatalog = null;
        AuthoritativeRaidAdmissionTicket authoritativeAdmissionTicket = default;
        if (launchContext != null)
        {
            if (loadoutReservation == null)
            {
                throw new ArgumentException("A coordinated raid requires a reserved loadout.", nameof(loadoutReservation));
            }

            ApplicationStashContext profileContext =
                FindAnyObjectByType<ApplicationStashContext>();

            // [AUDIT] Validate ApplicationStashContext before building admission token
            Debug.Log(
                $"[AUDIT][FusionSessionLauncher] Building admission token. " +
                $"StashContext={(profileContext != null ? "found" : "NULL")}. " +
                $"StoreProfileId={(profileContext?.Store != null ? profileContext.Store.ProfileId.Value : "null")}. " +
                $"LocalProfileId={profileId.Value}. " +
                $"ProfileInManifest={RaidSessionRules.ContainsProfile(launchContext.ParticipantProfileIds, profileId)}. " +
                $"LoadoutReservationId={(loadoutReservation?.ReservationId ?? "null")}. " +
                $"Mode={mode}.",
                this);

            string abilityAdmissionError = null;
            if (profileContext?.Store == null ||
                profileContext.Store.ProfileId != profileId ||
                !RaidSessionRules.ContainsProfile(launchContext.ParticipantProfileIds, profileId) ||
                !profileContext.Store.TryGetRaidAdmissionAbilitySnapshot(
                    out CharacterAttributeState characterAttributes,
                    out PreparedAbilityLoadout preparedAbilities,
                    out abilityAdmissionError) ||
                !RaidAdmissionData.TryCreate(
                    launchContext.RaidCode,
                    profileId,
                    loadoutReservation,
                    characterAttributes,
                    preparedAbilities,
                    profileContext.Store.GetLevel(),
                    profileContext.Store.GetCurrentExperience(),
                    profileContext.Store.GetLastAppliedProgressionResultSequence(),
                    out admissionData))
            {
                Debug.LogError(
                    $"[AUDIT][FusionSessionLauncher] Admission token build FAILED. " +
                    $"Store={(profileContext?.Store != null ? "ok" : "null")}. " +
                    $"StoreIdMatch={(profileContext?.Store?.ProfileId == profileId)}. " +
                    $"ProfileInManifest={RaidSessionRules.ContainsProfile(launchContext.ParticipantProfileIds, profileId)}. " +
                    $"AbilityAdmissionError={abilityAdmissionError ?? "none"}.",
                    this);
                throw new ArgumentException("The local profile is not admitted by the supplied raid manifest.");
            }

            localAdmissionData = admissionData;
            lootCatalog = profileContext.Store.LootCatalog;
            ApplicationAuthContext authContext = ApplicationAuthContext.Instance;
            if (RaidLaunchBackend.RequiresConfirmation(authContext))
            {
                var save = await _launchBackend.SaveReservationAsync(profileContext, loadoutReservation);
                cancellationToken.ThrowIfCancellationRequested();
                if (!save.success)
                {
                    return AbortRequiredTicket(profileId, save.error, "reservation_save");
                }

                var (ticketOk, ticketData, ticketError) = await _launchBackend.RequestTicketAsync(
                    authContext, launchContext, loadoutReservation);
                cancellationToken.ThrowIfCancellationRequested();

                if (!ticketOk && ticketError.error == BackendErrorUtility.Unauthorized)
                {
                    TraceTicket("TicketFailed", profileId.Value, $"category={ticketError.error} fallback=none (session handled as unauthorized)");
                    authContext.HandleUnauthorizedSession();
                    return AbortRequiredTicket(profileId, ticketError, "ticket_request");
                }
                else if (ticketOk && !string.IsNullOrEmpty(ticketData.ticket) &&
                         AuthoritativeRaidAdmissionTicketCodec.TryDecode(ticketData.ticket, out AuthoritativeRaidAdmissionTicket decodedAuthTicket) &&
                         decodedAuthTicket.TryToRaidAdmissionData(out RaidAdmissionData canonicalAdmissionData, preparedAbilities, profileContext.Store.LootCatalog))
                {
                    authoritativeAdmissionTicket = decodedAuthTicket;
                    TraceTicket("TicketObtained", profileId.Value, $"ticketChars={ticketData.ticket.Length}");
                    int localWatermark = profileContext.Store.GetLastAppliedProgressionResultSequence();
                    int localLevel = profileContext.Store.GetLevel();
                    long localExp = profileContext.Store.GetCurrentExperience();

                    if (localWatermark > canonicalAdmissionData.LastAppliedProgressionResultSequence ||
                        localLevel > canonicalAdmissionData.Level ||
                        (localLevel == canonicalAdmissionData.Level && localExp > canonicalAdmissionData.CurrentExperience))
                    {
                        admissionData = new RaidAdmissionData(
                            canonicalAdmissionData.RaidCode,
                            canonicalAdmissionData.ProfileId,
                            canonicalAdmissionData.ReservationId,
                            canonicalAdmissionData.ReservedLoadout,
                            canonicalAdmissionData.CharacterAttributes,
                            canonicalAdmissionData.EntryIndicesPlusOne,
                            Math.Max(canonicalAdmissionData.Level, localLevel),
                            localLevel > canonicalAdmissionData.Level ? localExp : Math.Max(canonicalAdmissionData.CurrentExperience, localExp),
                            Math.Max(canonicalAdmissionData.LastAppliedProgressionResultSequence, localWatermark),
                            canonicalAdmissionData.ActiveWeaponSet,
                            canonicalAdmissionData.PreparedAbilities,
                            canonicalAdmissionData.CarriedProvenance,
                            canonicalAdmissionData.CarriedTraceability);
                    }
                    else
                    {
                        admissionData = canonicalAdmissionData;
                    }
                    if (authContext.RaidAdmissionVerifier != null)
                    {
                        // Fire-and-forget as before; the continuation only logs the outcome (FIX-06 diagnostics).
                        _ = TraceTicketVerificationAsync(
                            authContext.RaidAdmissionVerifier.VerifyRaidAdmissionTicketAsync(
                                authoritativeAdmissionTicket.RawTicket,
                                launchContext.RaidCode),
                            profileId.Value,
                            Time.realtimeSinceStartup);
                    }
                }
                else
                {
                    return AbortRequiredTicket(profileId,
                        ticketOk ? new BackendError { error = "EMPTY_OR_DECODE_FAILED" } : ticketError,
                        ticketOk ? "ticket_decode" : "ticket_request");
                }
            }
            else
            {
                TraceTicket(
                    "TicketSkipped",
                    profileId.Value,
                    $"authContext={authContext != null} authenticated={authContext != null && authContext.IsAuthenticated} " +
                    $"backendConfig={authContext != null && authContext.BackendConfig != null} " +
                    $"token={authContext != null && !string.IsNullOrEmpty(authContext.Token)} outcome=local_snapshot_used");
            }

            var ticket = new RaidAdmissionTicket(
                launchContext.RaidCode,
                profileId,
                loadoutReservation.ReservationId);

            if (!RaidAdmissionTicketCodec.TryEncode(ticket, out token))
            {
                Debug.LogError("[FusionSessionLauncher] Failed to encode admission ticket.", this);
                throw new ArgumentException("Could not encode admission ticket for the local profile.");
            }

            Debug.Log($"[AUDIT][FusionSessionLauncher] Admission ticket built successfully ({token.Length} bytes).", this);
        }
        else if (!PlayerJoinDataCodec.TryEncode(joinData, out token))
        {
            throw new ArgumentException($"Invalid or unsupported local profile id.");
        }

        if (_isStarting || _runner != null)
        {
            LastStartShutdownReason = ShutdownReason.Error;
            return false;
        }

        _isStarting = true;
        LastStartShutdownReason = ShutdownReason.Ok;

        try
        {
            if (!NetworkRunnerFactory.TryCreate(
                mode,
                startupContext,
                _raidPlayerPrefab,
                _raidParticipantPrefab,
                ResolveEffectiveEnemyPrefabs(),
                in joinData,
                token,
                launchContext,
                loadoutReservation,
                this,
                appSettings,
                out var composition,
                in admissionData,
                in authoritativeAdmissionTicket,
                ResolvePostMvpEnemyFlags()))
            {
                LastStartShutdownReason = ShutdownReason.Error;
                Debug.LogError("[FusionSessionLauncher] Failed to create runner composition via factory.", this);
                return false;
            }

            _runnerObject = composition.RunnerObject;
            _runner = composition.Runner;
            _spawnManager = composition.SpawnManager;
            _sanctuaryAssignmentService = composition.SanctuaryAssignmentService;

            _shutdownListener = _runnerObject.AddComponent<LauncherShutdownListener>();
            _shutdownListener.Initialize(_runner, HandleRunnerShutdown);

            StartGameArgs args = BuildSessionStartGameArgs(
                mode,
                sessionName,
                token,
                composition.SceneManager,
                composition.ObjectProvider,
                initialSceneBuildIndex,
                appSettings);

            StartGameResult result = await _runner.StartGame(args);
            cancellationToken.ThrowIfCancellationRequested();

            if (!result.Ok)
            {
                LastStartShutdownReason = result.ShutdownReason;

                // [AUDIT] Log full failure details for clients to distinguish ConnectionRefused causes
                string auditMessage =
                    $"[AUDIT][FusionSessionLauncher] Fusion StartGame {(IsSessionAvailabilityPending(result.ShutdownReason) ? "pending availability" : "FAILED")}. " +
                    $"Mode={mode}. Reason={result.ShutdownReason}. " +
                    $"ErrorMessage={(result.ErrorMessage ?? "none")}. " +
                    $"SessionName={sessionName}. " +
                    $"IsSessionAvailabilityPending={IsSessionAvailabilityPending(result.ShutdownReason)}.";

                if (IsSessionAvailabilityPending(result.ShutdownReason))
                {
                    Debug.Log(auditMessage, this);
                }
                else
                {
                    Debug.LogError(auditMessage, this);
                }

                await ShutdownAndDestroyRunnerAsync();
                return false;
            }

            LastStartShutdownReason = ShutdownReason.Ok;

            // TASK-309: analytics only. The coordinator re-runs this method while a Client waits for its Host
            // session, so the report sits after a successful StartGame (once per connected attempt), on the final
            // admission handed to the runner, before the Host bootstrap/admission can refuse it. Fire-and-forget.
            RaidAdmissionTransportBlockReporter.ForSession(ApplicationAuthContext.Instance)
                .ReportIfBlocked(in admissionData, lootCatalog);

            if (initialSceneBuildIndex >= 0 &&
                !await _shutdownListener.WaitForInitialSceneAsync(cancellationToken))
            {
                Debug.LogError("[FusionSessionLauncher] Gameplay scene did not finish loading on the active runner.", this);
                await ShutdownAndDestroyRunnerAsync();
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();

            Debug.Log(
                $"Fusion session started. " +
                $"Session: {_runner.SessionInfo.Name}. " +
                $"Peer: {(_runner.IsServer ? "Host" : "Client")}.",
                this);

            if (_runner.IsServer)
            {
                if (startupContext.ShouldExecuteHostBootstrap)
                {
                    string generationId = launchContext != null
                        ? launchContext.RaidCode.RaidId
                        : Guid.NewGuid().ToString("N");
                    NetworkObject coordObj = _runner.Spawn(
                        _matchControllerPrefab,
                        flags: NetworkSpawnFlags.DontDestroyOnLoad);
                    if (coordObj == null)
                    {
                        Debug.LogError("[FusionSessionLauncher] Host bootstrap failed: Could not spawn match coordinator prefab.");
                        await ShutdownAndDestroyRunnerAsync();
                        return false;
                    }

                    _matchController = coordObj.GetComponent<NetworkMatchController>();
                    if (_matchController == null)
                    {
                        Debug.LogError("[FusionSessionLauncher] Host bootstrap failed: NetworkMatchController component not found on spawned prefab.");
                        await ShutdownAndDestroyRunnerAsync();
                        return false;
                    }

                    _matchController.InitializeRaidGeneration(generationId);

                    // 2. Bind coordinator to NetworkSpawnManager
                    if (!_spawnManager.BindMatchController(_matchController))
                    {
                        Debug.LogError("[FusionSessionLauncher] Host bootstrap failed: Could not bind coordinator to spawn manager.");
                        await ShutdownAndDestroyRunnerAsync();
                        return false;
                    }

                    // 3. Atomically perform Host player bootstrap (admission + spawn attempt)
                    HostBootstrapResult bootstrapResult = _spawnManager.TryBootstrapHost(_runner, _matchController);
                    if (bootstrapResult != HostBootstrapResult.BootstrapCompleted && bootstrapResult != HostBootstrapResult.HostAdmittedSpawnPending)
                    {
                        Debug.LogError($"[FusionSessionLauncher] Host bootstrap failed: {bootstrapResult}.");
                        await ShutdownAndDestroyRunnerAsync();
                        return false;
                    }

                    // 4. Freeze for the pathfinding grid while no Client is connected (FIX-17).
                    _spawnManager.BuildPathfindingGrid();

                    // 5. Open the session after successful coordinator and Host initialization.
                    _runner.SessionInfo.IsOpen = true;
                    _runner.SessionInfo.IsVisible = false;
                    _matchController.ConfigurePreloadedRaidAdmission(
                        launchContext.ParticipantProfileIds.Count);

                    Debug.Log($"[FusionSessionLauncher] Host bootstrap completed ({bootstrapResult}). Session is now open.");
                }
                else
                {
                    // Host Migration Resume
                    Debug.Log("[FusionSessionLauncher] Host Migration Resume: skipping fresh host bootstrap (coordinator creation & opening session handled by restore).");
                }
            }

            if (launchContext != null &&
                !await WaitForLocalRaidAdmissionAsync(loadoutReservation, localAdmissionData, authoritativeAdmissionTicket, cancellationToken))
            {
                Debug.LogError("[FusionSessionLauncher] Local raid admission did not complete with the exact reserved loadout.", this);
                await ShutdownAndDestroyRunnerAsync();
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            LastStartShutdownReason = ShutdownReason.Error;
            await ShutdownAndDestroyRunnerAsync();
            return false;
        }
        catch (Exception ex)
        {
            LastStartShutdownReason = ShutdownReason.Error;
            Debug.LogException(ex, this);
            await ShutdownAndDestroyRunnerAsync();
            throw;
        }
        finally
        {
            _isStarting = false;
        }
    }

    private bool AbortRequiredTicket(ProfileId profile, BackendError error, string stage)
    {
        LastStartShutdownReason = ShutdownReason.Error;
        LastLaunchWasUnauthorized = error.error == BackendErrorUtility.Unauthorized;
        LastLaunchFailure = BackendErrorUtility.IsTransportFailure(error.error)
            ? SessionTransitionResult.ServiceUnavailable
            : SessionTransitionResult.LoadoutReservationFailed;
        TraceTicket("TicketRequiredAbort", profile.Value,
            $"stage={stage} category={error.error ?? "UNKNOWN"} outcome=launch_aborted");
        return false;
    }

    private async Task<bool> WaitForLocalRaidAdmissionAsync(
        PendingLoadoutReservation reservation,
        RaidAdmissionData localAdmission,
        AuthoritativeRaidAdmissionTicket authoritativeTicket,
        CancellationToken cancellationToken)
    {
        if (_runner == null || reservation == null)
        {
            return false;
        }

        ProfileId localProfile = LocalProfileProvider.GetOrCreateLocalProfile();
        _lastReconnectRunnerEnded = false;
        var waitState = default(RaidAdmissionWaitState);
        float deadline = Time.realtimeSinceStartup + LocalAdmissionTimeoutSeconds;
        while (_runner != null && _runner.IsRunning && Time.realtimeSinceStartup < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NetworkObject participantObject = _runner.GetPlayerObject(_runner.LocalPlayer);
            bool localAdmitted = IsLocalRaidAdmissionMatched(
                participantObject, localProfile, reservation, localAdmission, authoritativeTicket);
            bool matchObserved = TryReadAdmissionMatchState(
                out NetworkMatchController.MatchPhase phase, out RaidClosureReason closureReason);

            // FIX-17: a Host frozen for longer than Fusion's connection timeout loses its Clients, whose runners keep running.
            bool connectionLost = _runner.IsClient && !_runner.IsConnectedToServer && _hostMigrationSourceRunner == null;

            // FIX-03: leave within one poll once the Host closed or aborted the admission.
            switch (RaidAdmissionWaitPolicy.Evaluate(
                        ref waitState, Time.realtimeSinceStartup,
                        localAdmitted, participantObject != null, matchObserved, phase, closureReason, connectionLost))
            {
                case RaidAdmissionWaitDecision.Admitted:
                    return true;
                case RaidAdmissionWaitDecision.Abort:
                    Debug.LogWarning(
                        $"[FusionSessionLauncher] Raid admission closed without admitting the local participant " +
                        $"(Phase={phase}, ClosureReason={closureReason}, ConnectionLost={connectionLost}); leaving the admission wait.",
                        this);
                    return false;
            }

            await Task.Delay(50, cancellationToken);
        }

        return false;
    }

    private static bool IsLocalRaidAdmissionMatched(
        NetworkObject participantObject,
        ProfileId localProfile,
        PendingLoadoutReservation reservation,
        RaidAdmissionData localAdmission,
        AuthoritativeRaidAdmissionTicket authoritativeTicket)
    {
        return participantObject != null &&
               participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) &&
               string.Equals(participant.ProfileId.ToString(), localProfile.Value, StringComparison.Ordinal) &&
               string.Equals(participant.LoadoutReservationId.ToString(), reservation.ReservationId, StringComparison.Ordinal) &&
               participant.TryResolveCurrentAvatar(out NetworkObject avatarObject) &&
               avatarObject.TryGetBehaviour(out PlayerLootReceiver receiver) &&
               avatarObject.TryGetBehaviour(out PlayerWeaponEquipmentNetworkController equipment) &&
               PlayerExpeditionLootSnapshot.TryCapture(
                   receiver,
                   equipment,
                   out PlayerExpeditionLootSnapshot ownership,
                   out _) &&
               ((localAdmission.ProfileId == localProfile &&
                 RaidAdmissionLoadoutMatcher.Matches(localAdmission, ownership, equipment, receiver.LootCatalog)) ||
                (authoritativeTicket.IsValid && authoritativeTicket.ProfileId == localProfile &&
                 string.Equals(authoritativeTicket.ReservationId, reservation.ReservationId, StringComparison.Ordinal) &&
                 authoritativeTicket.TryToRaidAdmissionData(out RaidAdmissionData canonicalAdmission,
                     catalog: receiver.LootCatalog) &&
                 RaidAdmissionLoadoutMatcher.Matches(canonicalAdmission, ownership, equipment, receiver.LootCatalog)));
    }

    /// <summary>
    /// Reads the replicated match state through the controller bound to this runner's spawn manager
    /// (<c>_matchController</c> exists on the Host only). False until the controller is spawned and bound.
    /// </summary>
    private bool TryReadAdmissionMatchState(
        out NetworkMatchController.MatchPhase phase,
        out RaidClosureReason closureReason)
    {
        NetworkMatchController controller = _spawnManager != null ? _spawnManager.MatchController : null;
        if (controller == null || controller.Object == null || !controller.Object.IsValid)
        {
            phase = NetworkMatchController.MatchPhase.WaitingForPlayers;
            closureReason = RaidClosureReason.NaturalCompletion;
            return false;
        }

        phase = controller.Phase;
        closureReason = controller.ClosureReason;
        return true;
    }

    private async Task<bool> WaitForLocalReconnectAdmissionAsync(
        ProfileId localProfile,
        CancellationToken cancellationToken)
    {
        if (_runner == null)
        {
            return false;
        }

        _lastReconnectRunnerEnded = false;
        float deadline = Time.realtimeSinceStartup + LocalAdmissionTimeoutSeconds;
        while (_runner != null && _runner.IsRunning && Time.realtimeSinceStartup < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NetworkObject participantObject = _runner.GetPlayerObject(_runner.LocalPlayer);
            if (participantObject != null &&
                participantObject.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                RaidReconnectLocalAdmissionRules.IsAdmitted(
                    string.Equals(participant.ProfileId.ToString(), localProfile.Value, StringComparison.Ordinal),
                    participant.State,
                    participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar != null))
            {
                return true;
            }

            await Task.Delay(50, cancellationToken);
        }

        _lastReconnectRunnerEnded = _runner == null || !_runner.IsRunning;
        return false;
    }

    private bool _lastReconnectRunnerEnded;

    public async Task<bool> ShutdownAndDestroyRunnerAsync()
    {
        NetworkRunner runner = _runner;
        GameObject runnerObject = _runnerObject;
        if (runner == null && runnerObject == null)
        {
            return true;
        }

        _shutdownListener?.Detach();
        _shutdownListener = null;
        bool succeeded = await RunnerShutdownUtility.ShutdownAndDestroyAsync(runner, runnerObject);
        ClearReferencesOnShutdown(runner);
        _hostMigrationSourceRunner = null;
        return succeeded;
    }

    /// <summary>
    /// Marks the current Client runner as the source of an in-progress Host Migration.
    /// </summary>
    internal bool TryBeginHostMigration(NetworkRunner sourceRunner)
    {
        if (sourceRunner == null || _runner != sourceRunner || _hostMigrationSourceRunner != null)
        {
            return false;
        }

        _hostMigrationSourceRunner = sourceRunner;
        Debug.Log("[HM-MULTI] Launcher marked the current Raid runner as migrating.", this);
        return true;
    }

    /// <summary>
    /// Adopts a successfully started and restored Host Migration composition.
    /// </summary>
    internal bool TryAdoptMigratedRunner(
        NetworkRunner sourceRunner,
        in NetworkRunnerFactory.RunnerComposition replacement)
    {
        NetworkMatchController restoredMatchController = replacement.SpawnManager != null
            ? replacement.SpawnManager.MatchController
            : null;
        if (_hostMigrationSourceRunner != sourceRunner || replacement.RunnerObject == null ||
            replacement.Runner == null || replacement.SpawnManager == null ||
            replacement.SanctuaryAssignmentService == null || restoredMatchController == null)
        {
            return false;
        }

        _shutdownListener?.Detach();
        _runnerObject = replacement.RunnerObject;
        _runner = replacement.Runner;
        _spawnManager = replacement.SpawnManager;
        _matchController = restoredMatchController;
        _sanctuaryAssignmentService = replacement.SanctuaryAssignmentService;
        _shutdownListener = _runnerObject.AddComponent<LauncherShutdownListener>();
        _shutdownListener.Initialize(_runner, HandleRunnerShutdown);
        if (_runner.IsRunning)
        {
            _runner.AddCallbacks(_shutdownListener);
        }
        _hostMigrationSourceRunner = null;

        Debug.Log("[HM-MULTI] Launcher adopted replacement runner and shutdown listener.", this);
        return true;
    }

    /// <summary>
    /// Routes a failed Host Migration back through the launcher's normal shutdown observer.
    /// </summary>
    internal void ReportHostMigrationFailure(NetworkRunner sourceRunner, string reason)
    {
        if (_hostMigrationSourceRunner != sourceRunner)
        {
            return;
        }

        _hostMigrationSourceRunner = null;
        Debug.LogError($"[HM-MULTI] Host Migration failed: {reason}", this);
        RunnerShutdownObserved?.Invoke(sourceRunner, ShutdownReason.Error);
    }

    public void ClearReferencesOnShutdown(NetworkRunner shutdownRunner)
    {
        if (_runner != shutdownRunner)
        {
            return;
        }

        _runner = null;
        _runnerObject = null;
        _spawnManager = null;
        _matchController = null;
        _sanctuaryAssignmentService = null;
        _shutdownListener = null;
    }

    private void HandleRunnerShutdown(NetworkRunner runner, ShutdownReason shutdownReason)
    {
        if (_runner != runner)
        {
            return;
        }

        Debug.Log(
            $"[HM-MULTI] FusionSessionLauncher observed runner shutdown. " +
            $"Reason={shutdownReason}.",
            this);
        ClearReferencesOnShutdown(runner);
        RunnerShutdownObserved?.Invoke(runner, shutdownReason);
    }
}

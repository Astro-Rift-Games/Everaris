using Fusion;
using Fusion.Photon.Realtime;
using Grimhold.Backend;
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class HubSessionLauncher : MonoBehaviour, ISessionRunnerOwner
{
    public const string LobbyTownSessionName = "Lobby-Town";

    private NetworkRunner _runner;
    private GameObject _runnerObject;
    private LauncherShutdownListener _shutdownListener;
    private bool _isStarting;

    [Header("Spawning")]
    [SerializeField]
    private NetworkPrefabRef _socialPlayerPrefab;

    public NetworkRunner Runner => _runner;
    public ShutdownReason LastStartShutdownReason { get; private set; } = ShutdownReason.Ok;
    public event Action<NetworkRunner, ShutdownReason> RunnerShutdownObserved;

    public Task<bool> StartHubSessionAsync()
    {
        return StartHubSessionAsync("Lobby-Town");
    }

    public async Task<bool> StartHubSessionAsync(
        string townSceneName,
        CancellationToken cancellationToken = default)
    {
        var profileId = LocalProfileProvider.GetOrCreateLocalProfile();
        var joinData = new PlayerJoinData(profileId);
        
        if (!PlayerJoinDataCodec.TryEncode(joinData, out byte[] token))
        {
            throw new ArgumentException($"Invalid or unsupported local profile id.");
        }

        int sceneBuildIndex = NetworkSceneBuildIndexResolver.Resolve(townSceneName);
        if (sceneBuildIndex < 0)
        {
            throw new ArgumentException($"Town scene '{townSceneName}' is not enabled in build settings.", nameof(townSceneName));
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
            cancellationToken.ThrowIfCancellationRequested();
            if (!SessionAppSettings.TryCreate(this, out FusionAppSettings appSettings))
            {
                LastStartShutdownReason = ShutdownReason.Error;
                return false;
            }

            await EnsureValidTownSessionTicketAsync();
            cancellationToken.ThrowIfCancellationRequested();

            if (!HubRunnerFactory.TryCreate(in joinData, _socialPlayerPrefab, out var composition))
            {
                LastStartShutdownReason = ShutdownReason.Error;
                Debug.LogError("[HubSessionLauncher] Failed to create runner composition via factory.", this);
                return false;
            }

            _runnerObject = composition.RunnerObject;
            _runner = composition.Runner;

            _shutdownListener = _runnerObject.AddComponent<LauncherShutdownListener>();
            _shutdownListener.Initialize(_runner, HandleRunnerShutdown);

            var sceneInfo = new NetworkSceneInfo();
            sceneInfo.AddSceneRef(SceneRef.FromIndex(sceneBuildIndex), LoadSceneMode.Single);

            StartGameArgs args = BuildStartGameArgs(sceneInfo, composition.SceneManager, token, appSettings);

            StartGameResult result = await _runner.StartGame(args);
            cancellationToken.ThrowIfCancellationRequested();

            if (!result.Ok)
            {
                LastStartShutdownReason = result.ShutdownReason;
                Debug.LogError($"[HubSessionLauncher] Fusion failed to start Shared Mode. Reason: {result.ShutdownReason}", this);
                await ShutdownAndDestroyRunnerAsync();
                return false;
            }

            bool initialSceneReady = await _shutdownListener.WaitForInitialSceneAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!initialSceneReady)
            {
                Debug.LogError("[HubSessionLauncher] Town scene did not finish loading on the active runner.", this);
                await ShutdownAndDestroyRunnerAsync();
                return false;
            }

            Debug.Log($"[HubSessionLauncher] Fusion session started in Shared Mode. Session: {_runner.SessionInfo.Name}.", this);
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

    /// <summary>
    /// Town Shared Mode arguments. The content-versioned app settings place the session in the Photon
    /// world of builds with the same catalogs; they are required, never defaulted.
    /// </summary>
    internal static StartGameArgs BuildStartGameArgs(
        NetworkSceneInfo scene,
        INetworkSceneManager sceneManager,
        byte[] connectionToken,
        FusionAppSettings appSettings)
    {
        if (appSettings == null) throw new ArgumentNullException(nameof(appSettings));

        return new StartGameArgs
        {
            GameMode = GameMode.Shared,
            SessionName = LobbyTownSessionName,
            PlayerCount = RaidSessionRules.MaxParticipants,
            ConnectionToken = connectionToken,
            Scene = scene,
            SceneManager = sceneManager,
            CustomPhotonAppSettings = appSettings
        };
    }

    private static async Task EnsureValidTownSessionTicketAsync()
    {
        ApplicationAuthContext authContext = ApplicationAuthContext.Instance;
        if (authContext == null || !authContext.IsAuthenticated ||
            authContext.BackendConfig == null || string.IsNullOrEmpty(authContext.Token))
        {
            return;
        }

        long nowUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (authContext.ActiveTownTicket.IsValid && !authContext.ActiveTownTicket.IsExpired(nowUnixSeconds + 30))
        {
            return;
        }

        var (ticketOk, ticketData, ticketError) = await CharacterClient.GetTownSessionTicketAsync(
            authContext.BackendConfig,
            authContext.Token);
        if (!ticketOk && ticketError.error == BackendErrorUtility.Unauthorized)
        {
            authContext.HandleUnauthorizedSession();
            return;
        }

        if (ticketOk && !string.IsNullOrEmpty(ticketData.ticket))
        {
            var refreshedTicket = new TownSessionTicket(
                ticketData.ticket,
                new ProfileId(ticketData.characterId),
                ticketData.characterName,
                ticketData.sessionName,
                ticketData.expiresAt);
            authContext.SetTownSessionTicket(refreshedTicket);
            // A new Town ticket starts a new, empty buy-back epoch on the backend.
            UnityEngine.Object.FindAnyObjectByType<ApplicationStashContext>()?.BuybackLedger.Replace(default);
        }
    }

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
        return succeeded;
    }

    public void ClearReferencesOnShutdown(NetworkRunner shutdownRunner)
    {
        if (_runner != shutdownRunner)
        {
            return;
        }

        _runner = null;
        _runnerObject = null;
        _shutdownListener = null;
    }

    private void HandleRunnerShutdown(NetworkRunner runner, ShutdownReason shutdownReason)
    {
        if (_runner != runner)
        {
            return;
        }

        ClearReferencesOnShutdown(runner);
        RunnerShutdownObserved?.Invoke(runner, shutdownReason);
    }
}

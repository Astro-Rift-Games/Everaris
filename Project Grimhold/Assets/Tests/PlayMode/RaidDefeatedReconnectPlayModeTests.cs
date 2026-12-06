#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Fusion;
using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Scenario
{
    /// <summary>
    /// TASK-327 state-level integration proof: a Client that is defeated while it is disconnected reconnects, is readmitted as
    /// <c>Defeated</c> without an avatar, and its local defeat commit runs once. A real Host peer and a real Client peer run side
    /// by side in one process (<c>PeerMode.Multiple</c>, Photon room), with the harness of
    /// <c>SocketAltarReplicationPlayModeTests</c> and <c>ProtectiveOrbsAbilityPlayModeTests</c>. That harness needs configured
    /// Photon connectivity, so the fixture is Explicit: select it by name to run it.
    ///
    /// Composition (every step is the one the launcher performs; nothing bypasses the gates under test):
    /// <list type="bullet">
    /// <item>Both runner objects carry a <see cref="NetworkSpawnManager"/> initialized before <c>StartGame</c>, as
    /// <c>NetworkRunnerFactory.TryCreate</c> does, so the Host runner answers <c>OnConnectRequest</c>, <c>OnPlayerJoined</c> and
    /// <c>OnPlayerLeft</c> itself. The Host has the frozen <see cref="RaidLaunchContext"/>, a spawn configuration in its peer scene
    /// and the match controller prefab, spawned, bound and bootstrapped in the launcher's order.</item>
    /// <item>The Client joins through the real path: a <see cref="RaidAdmissionTicket"/> connection token (the 128-byte limit)
    /// and the authoritative ticket submitted by its match controller through RPC chunks, verified by the Host's
    /// <see cref="IRaidAdmissionVerifier"/> test seam. The Host spawns its participant and avatar in <c>SpawnPlayer</c>. Retention
    /// happens in the real <c>OnPlayerLeft</c> when the Client runner shuts down. The reconnect is a fresh Client runner whose
    /// connection token is a <see cref="RaidReconnectPayload"/>.</item>
    /// <item>Reflection only READS private state (retention registry, spawn maps, commit flags) or supplies the catalogs and the
    /// reconnect budget the real game injects through the Inspector.</item>
    /// </list>
    ///
    /// Compatibility: the fixture references only members that exist at the production commit before TASK-327 and at TASK-327, so
    /// that the same file can be run against both. Against the earlier production code the failure is behavioral (the Host refuses
    /// the reconnect of the Defeated participant, or the Client is never readmitted), never a compile error.
    ///
    /// Not covered here: the launcher's client-side wait (<c>WaitForLocalReconnectAdmissionAsync</c>), the camera focus on the corpse
    /// and the Results/spectator presentation. Those are presentation and local-session concerns pinned elsewhere; this fixture
    /// proves the authoritative state and the Client peer's commit.
    ///
    /// Observing the Client's commit: <c>ApplicationStashContext</c> is found process-wide (<c>FindAnyObjectByType</c>), so both
    /// peers see the one in-memory store this fixture creates for the Client's profile. It is the Client peer's state because only
    /// the Client-runner instance of the participant holds Input Authority (<c>Render</c> returns early otherwise) and the store's
    /// profile id gates the write; the Host-runner instance of the same participant is asserted NOT to have committed. The store
    /// is idempotent by receipt, so a repeated commit would be invisible: after the commit the fixture removes the applied
    /// receipt from the repository (without a store event) and observes that no second commit appears, which is the only store-boundary
    /// observation that detects a second attempt. Neither the Client's HUD nor any other peer writes this store.
    /// </summary>
    [Explicit("Requires configured Photon connectivity for a real Host + Client room; Single mode rejects connections.")]
    public sealed class RaidDefeatedReconnectPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string MatchControllerGuid = "b91f8c7e96a4d784a92c3bd1a88dfec8";
        private const string PeerScenePath = "Assets/Settings/Scenes/URP2DSceneTemplate.unity";
        private const string LootCatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string AbilityCatalogPath = "Assets/Scriptable Objects/Abilities/Catalogs/AbilityDefinitionCatalog.asset";
        private const string RaidCodeText = "123456";
        private const string HostProfileText = "host_profile_11111";
        private const string ClientProfileText = "client_profile_22222";
        private const string GenerationId = "task327gen";
        private const string WeaponId = "training_short_sword";
        private const float LongBudgetSeconds = 120f;
        private const float ShortBudgetSeconds = 3f;
        private const float DefaultWaitSeconds = 30f;
        private const float RefusalWaitSeconds = 90f;

        private NetworkRunner _host;
        private ForwardTickDriver _hostDriver;
        private PeerSceneManager _hostScenes;
        private NetworkSpawnManager _hostManager;
        private NetworkMatchController _match;
        private readonly List<ClientPeer> _clients = new();
        private readonly List<GameObject> _sceneObjects = new();
        private readonly List<ScriptableObject> _scriptableObjects = new();
        private readonly List<string> _diagnostics = new();
        private ApplicationStashContext[] _suspendedStashContexts = Array.Empty<ApplicationStashContext>();
        private InMemoryLocalProfileRepository _clientRepository;
        private LocalProfileStore _clientStore;
        private int _clientProgressionCommits;

        private LootDefinitionCatalog _lootCatalog;
        private AbilityDefinitionCatalog _abilityCatalog;
        private RaidCode _raidCode;
        private ProfileId _hostProfile;
        private ProfileId _clientProfile;
        private RaidLaunchContext _launchContext;
        private string _clientReservationId;
        private AuthoritativeRaidAdmissionTicket _hostTicket;
        private AuthoritativeRaidAdmissionTicket _clientTicket;
        private RaidAdmissionData _hostAdmission;
        private RaidAdmissionData _clientAdmission;

        private NetworkRaidParticipant _hostParticipant;
        private NetworkRaidParticipant _clientParticipantOnHost;
        private RaidParticipantConnectivity _clientConnectivityOnHost;
        private NetworkObject _clientAvatarOnHost;
        private NetworkId _clientAvatarId;
        private PlayerRef _firstClientPlayer;
        private ClientPeer _reconnected;
        private bool _lastAbsenceApplied;
        private TeammateAbsenceDecisionResult _lastAbsenceResult;

        // ---- AC3 and harness sanity: a living participant that reconnects is unchanged ------------------------------------

        [UnityTest]
        public IEnumerator LivingParticipant_Reconnect_IsReadmittedWithItsAvatar()
        {
            yield return StartRaid(LongBudgetSeconds);
            yield return DisconnectTheClient();
            yield return ReconnectTheClient();
            AssertReconnectAccepted("A living participant that reconnects within its budget is readmitted.");
            PlayerRef returning = _reconnected.Runner.LocalPlayer;
            yield return WaitUntil(() => _host.IsPlayerValid(returning), "the Host never saw the returning Client");
            yield return WaitUntil(() => _clientParticipantOnHost.Object.InputAuthority == returning,
                "the Host never gave the returning Client its participant");

            Assert.That(_clientParticipantOnHost.State, Is.EqualTo(RaidParticipantState.Raiding));
            Assert.That((bool)_clientConnectivityOnHost.IsDisconnected, Is.False, "Readmission clears the disconnected flag.");
            Assert.That(_clientParticipantOnHost.TryResolveCurrentAvatar(out NetworkObject avatar), Is.True);
            Assert.That(avatar.Id.Raw, Is.EqualTo(_clientAvatarId.Raw), "The returning Client keeps its own avatar, not a new one.");
            yield return WaitUntil(() => avatar.InputAuthority == returning, "the Host never rebound the avatar to the returning Client");
            Assert.That(IsRetainedOnHost(), Is.False, "Readmission removes the participant from the retention registry.");
            Assert.That(HostSpawnedAvatars().ContainsKey(returning), Is.True);
            Assert.That(HostSpawnedPlayers().ContainsKey(returning), Is.True);

            NetworkRaidParticipant onClient = null;
            yield return WaitUntil(() => _reconnected.Runner.TryFindObject(_clientParticipantOnHost.Object.Id, out NetworkObject found) &&
                found.TryGetComponent(out onClient) && onClient.HasInputAuthority, "the Client peer never owned its participant");
            Assert.That(_reconnected.Runner.TryFindObject(_clientAvatarId, out NetworkObject avatarOnClient), Is.True);
            yield return WaitUntil(() => avatarOnClient.HasInputAuthority, "the Client peer never owned its avatar");
            Assert.That(CommitCompleted(onClient), Is.False, "A living participant never runs the defeat commit.");
        }

        // ---- AC1/AC2: natural defeat on the Host while the Client is disconnected -----------------------------------------

        [UnityTest]
        public IEnumerator ParticipantDefeatedWhileDisconnected_Reconnects_AsDefeatedWithoutAvatar()
        {
            yield return StartRaid(LongBudgetSeconds);
            yield return DisconnectTheClient();
            yield return DefeatTheClientAvatarOnTheHost();

            yield return ReconnectTheClient();
            AssertReconnectAccepted("TASK-327: a participant defeated while it was disconnected must be readmitted.");
            yield return AssertReadmittedAsDefeatedWithoutAvatar();
            yield return AssertTheClientPeerCommittedTheDefeatOnce();
        }

        // ---- AC1/AC2: forced defeat by "Continuar sin compañero" ------------------------------------------------------------

        [UnityTest]
        public IEnumerator ParticipantDefeatedByAbsenceConfirmation_Reconnects_AsDefeatedWithoutAvatar()
        {
            yield return StartRaid(ShortBudgetSeconds);
            yield return DisconnectTheClient();
            yield return WaitUntil(() => _clientConnectivityOnHost.IsBudgetExhausted,
                "the reconnection budget of the disconnected participant never ran out");

            yield return ConfirmTheAbsenceOnTheHost();
            Assert.That(_lastAbsenceApplied, Is.True, $"The confirmation must apply (decision: {_lastAbsenceResult}).");
            yield return WaitUntil(() => _clientParticipantOnHost.State == RaidParticipantState.Defeated,
                "the forced defeat never reached the participant");
            Assert.That((bool)_clientConnectivityOnHost.IsAbsenceConfirmed, Is.True);
            int sequenceAfterDefeat = _clientParticipantOnHost.ResultSequence;

            yield return ReconnectTheClient();
            AssertReconnectAccepted("TASK-327: a participant forced into defeat by the confirmation must be readmitted.");
            yield return AssertReadmittedAsDefeatedWithoutAvatar();
            yield return AssertTheClientPeerCommittedTheDefeatOnce();

            // A second confirmation after the readmission changes nothing.
            yield return ConfirmTheAbsenceOnTheHost();
            Assert.That(_lastAbsenceApplied, Is.False, $"A repeated confirmation must have no effect (decision: {_lastAbsenceResult}).");
            Assert.That(_clientParticipantOnHost.State, Is.EqualTo(RaidParticipantState.Defeated));
            Assert.That(_clientParticipantOnHost.ResultSequence, Is.EqualTo(sequenceAfterDefeat), "The result is not resolved twice.");
            Assert.That(_clientRepository.Snapshot.AppliedProgressionReceipts.Count, Is.EqualTo(1));
            Assert.That(_clientProgressionCommits, Is.EqualTo(1));
        }

        // ---- shared assertions -----------------------------------------------------------------------------------------------

        /// <summary>
        /// The Host-side outcome of a readmitted Defeated participant: bound to the returning Client, still Defeated, with no
        /// avatar of the Client's anywhere and a corpse that the Client does not control.
        /// </summary>
        private IEnumerator AssertReadmittedAsDefeatedWithoutAvatar()
        {
            PlayerRef returning = _reconnected.Runner.LocalPlayer;
            yield return WaitUntil(() => _host.IsPlayerValid(returning), "the Host never saw the returning Client");
            yield return WaitUntil(() => _clientParticipantOnHost.Object.InputAuthority == returning,
                "the Host never gave the returning Client its Defeated participant");

            Assert.That(_clientParticipantOnHost.State, Is.EqualTo(RaidParticipantState.Defeated), "The participant stays Defeated.");
            Assert.That(_clientParticipantOnHost.CurrentAvatarId.IsValid, Is.False, "A Defeated participant has no current avatar.");
            Assert.That(_clientParticipantOnHost.TryResolveCurrentAvatar(out _), Is.False);
            Assert.That((bool)_clientConnectivityOnHost.IsDisconnected, Is.False, "Readmission clears the disconnected flag.");
            Assert.That(_host.GetPlayerObject(returning), Is.SameAs(_clientParticipantOnHost.Object),
                "The returning Client's player object is its participant.");

            Assert.That(_clientAvatarOnHost != null && _clientAvatarOnHost.IsValid, Is.True, "The corpse remains in the Raid.");
            Assert.That(_clientAvatarOnHost.InputAuthority.IsNone, Is.True,
                $"The corpse must have no Input Authority (it has {_clientAvatarOnHost.InputAuthority}).");
            Assert.That(HostSpawnedPlayers().ContainsKey(returning), Is.True, "The Host tracks the returning participant.");
            Assert.That(HostSpawnedAvatars().ContainsKey(returning), Is.False, "No avatar is registered for the returning Client.");
            Assert.That(IsRetainedOnHost(), Is.False, "Readmission removes the participant from the retention registry.");
            Assert.That(CountAvatarsControlledBy(_host, returning), Is.Zero, "The Host spawned no avatar for the returning Client.");

            // The Client peer owns the participant and has nothing to control.
            NetworkRaidParticipant onClient = null;
            yield return WaitUntil(() => _reconnected.Runner.TryFindObject(_clientParticipantOnHost.Object.Id, out NetworkObject found) &&
                found.TryGetComponent(out onClient) && onClient.HasInputAuthority, "the Client peer never owned its Defeated participant");
            Assert.That(onClient.State, Is.EqualTo(RaidParticipantState.Defeated));
            Assert.That(onClient.CurrentAvatarId.IsValid, Is.False);
            yield return WaitTicks(_reconnected.Runner, 30);
            Assert.That(CountAvatarsControlledBy(_reconnected.Runner, returning), Is.Zero,
                "The Client peer controls no avatar after its readmission.");
        }

        /// <summary>
        /// The Client-runner instance of the participant ran the local defeat commit, the Host-runner instance did not, the profile
        /// holds one receipt for this Raid, and no further attempt happens afterwards.
        /// </summary>
        private IEnumerator AssertTheClientPeerCommittedTheDefeatOnce()
        {
            NetworkRaidParticipant onClient = null;
            Assert.That(_reconnected.Runner.TryFindObject(_clientParticipantOnHost.Object.Id, out NetworkObject found), Is.True);
            onClient = found.GetComponent<NetworkRaidParticipant>();
            Assert.That(onClient.HasInputAuthority, Is.True, "Only the owner's peer commits.");
            Assert.That(ReferenceEquals(onClient, _clientParticipantOnHost), Is.False, "The two peers hold different instances.");

            yield return WaitUntil(() => CommitCompleted(onClient),
                "the readmitted owner never ran its local defeat commit (the defeat result never reached it)", RefusalWaitSeconds);
            Assert.That(CommitCompleted(_clientParticipantOnHost), Is.False,
                "The Host peer's instance has no Input Authority and must not commit.");

            IReadOnlyList<ProgressionReceipt> receipts = _clientRepository.Snapshot.AppliedProgressionReceipts;
            Assert.That(receipts.Count, Is.EqualTo(1), "The profile holds exactly one receipt for the Raid.");
            Assert.That(receipts[0].RaidId, Is.EqualTo(GenerationId));
            Assert.That(receipts[0].ProfileId, Is.EqualTo(_clientProfile));
            Assert.That(_clientStore.GetLastAppliedProgressionResultSequence(), Is.EqualTo(_clientParticipantOnHost.ResultSequence),
                "The profile applied the sequence the Host resolved.");
            Assert.That(_clientProgressionCommits, Is.EqualTo(1), "The store committed the progression once.");

            // The store is idempotent by receipt, so a second attempt that hits the same receipt changes nothing and is invisible. Re-arm
            // it instead: remove the applied receipt (a direct repository save fires no store event). A second commit attempt by the
            // Client peer would now apply again, raise ProgressionCommitted and write a receipt.
            LocalProfileSnapshot committed = _clientRepository.Snapshot.Clone();
            LocalProfileSnapshot rearmed = committed.Clone();
            rearmed.AppliedProgressionReceipts.Clear();
            rearmed.LastProgressionReceipt = null;
            rearmed.PendingDefeatCommit = null;
            Assert.That(_clientRepository.TrySave(rearmed, out string saveError), Is.True, saveError);
            yield return WaitRealSeconds(3.5f); // more than three retry intervals of the participant
            yield return WaitTicks(_reconnected.Runner, 60);
            Assert.That(CommitCompleted(onClient), Is.True);
            Assert.That(_clientProgressionCommits, Is.EqualTo(1), "The Client peer attempted a second defeat commit.");
            Assert.That(_clientRepository.Snapshot.AppliedProgressionReceipts.Count, Is.Zero,
                "The Client peer applied the defeat again after the receipt was removed.");
            Assert.That(_clientRepository.TrySave(committed, out saveError), Is.True, saveError);
            Assert.That(_clientRepository.Snapshot.AppliedProgressionReceipts.Count, Is.EqualTo(1));
        }

        private void AssertReconnectAccepted(string expectation)
        {
            StartGameResult result = _reconnected.Start.Result;
            Assert.That(result.Ok, Is.True,
                $"{expectation} The reconnect StartGame was not accepted (ShutdownReason={result.ShutdownReason}, " +
                $"ErrorMessage={result.ErrorMessage}). Host log: {Diagnose()}");
        }

        // ---- the Raid ------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Composes the Host, runs the launcher's Host sequence, joins the Client through the admission path and waits until the
        /// Raid is in progress with both participants spawned.
        /// </summary>
        private IEnumerator StartRaid(float budgetSeconds)
        {
            _diagnostics.Clear();
            Application.logMessageReceived += CaptureLog;
            ComposeIdentities();
            ComposeClientProfileStore();

            NetworkProjectConfig config = CloneRunnerConfig(NetworkProjectConfig.Global);
            config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
            string room = $"task-327-defeated-reconnect-{Guid.NewGuid():N}";
            NetworkSceneInfo scene = PeerSceneInfo();

            var hostObject = new GameObject("RaidDefeatedReconnectHost");
            _sceneObjects.Add(hostObject);
            _host = hostObject.AddComponent<NetworkRunner>();
            ComposeRunnerCapabilities(_host, GameMode.Host);
            // The Raid scene's map layout, resolved process-wide by every local HUD (exactly one is required); the team extraction
            // progress is NOT faked: the real match controller prefab spawns it on both peers.
            PlayModeRunnerComposition.AddRaidSceneMinimap(_host);
            _hostDriver = hostObject.AddComponent<ForwardTickDriver>();
            _hostScenes = hostObject.AddComponent<PeerSceneManager>();
            _hostScenes.AfterSceneLoaded = BuildSpawnConfiguration;
            hostObject.AddComponent<LocalPlayerJoinContext>().Initialize(new PlayerJoinData(_hostProfile), _hostAdmission, _hostTicket);
            _hostManager = hostObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_hostManager.InitializeForRunner(_host, new NetworkPrefabRef(PlayerGuid), new NetworkPrefabRef(ParticipantGuid),
                Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, _launchContext), Is.True);
            InjectInspectorDependencies(_hostManager, budgetSeconds);
            _hostManager.SetAdmissionVerifierForTesting(new AcceptingTicketVerifier());

            Task<StartGameResult> hostStart = _host.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Host,
                Config = config,
                SessionName = room,
                Scene = scene,
                SceneManager = _hostScenes,
                ObjectProvider = hostObject.AddComponent<NetworkObjectProviderDefault>(),
                IsOpen = false,
                IsVisible = false
            });
            yield return WaitForTask(hostStart, "Host startup");
            Assert.That(hostStart.Result.Ok, Is.True, hostStart.Result.ShutdownReason.ToString());
            yield return WaitUntil(() => _host.IsRunning && !_host.SceneManager.IsBusy, "the Host scene never finished loading");
            Assert.That(_host.IsServer, Is.True);

            // The launcher's Host sequence: match controller, generation, binding, Host bootstrap, open session, expected cohort.
            NetworkObject matchObject = _host.Spawn(Load(MatchControllerGuid));
            Assert.That(matchObject, Is.Not.Null, "The match controller prefab must spawn.");
            _match = matchObject.GetComponent<NetworkMatchController>();
            _match.InitializeRaidGeneration(GenerationId);
            Assert.That(_hostManager.BindMatchController(_match), Is.True);
            HostBootstrapResult bootstrap = _hostManager.TryBootstrapHost(_host, _match);
            Assert.That(bootstrap, Is.EqualTo(HostBootstrapResult.BootstrapCompleted),
                $"The Host bootstrap must admit and spawn the Host. Log: {Diagnose()}");
            _host.SessionInfo.IsOpen = true;
            _host.SessionInfo.IsVisible = false;
            _match.ConfigurePreloadedRaidAdmission(_launchContext.ParticipantProfileIds.Count);

            ClientPeer first = StartClient("RaidDefeatedReconnectClient", room, config, scene, ClientConnectionToken(), withAdmission: true);
            yield return WaitForTask(first.Start, "Client startup");
            Assert.That(first.Start.Result.Ok, Is.True, $"{first.Start.Result.ShutdownReason}. Host log: {Diagnose()}");
            yield return WaitUntil(() => first.Runner.IsRunning && !first.Runner.SceneManager.IsBusy, "the Client scene never finished loading");
            _firstClientPlayer = first.Runner.LocalPlayer;
            yield return WaitUntil(() => _host.IsPlayerValid(_firstClientPlayer), "the Host never saw the Client join");

            // The admission RPC, the spawn and the automatic start of the Raid all run on the real code.
            yield return WaitUntil(() => _match.Phase == NetworkMatchController.MatchPhase.InProgress,
                "the Raid never started after both participants were admitted", 60f);

            NetworkObject hostParticipantObject = _host.GetPlayerObject(_host.LocalPlayer);
            NetworkObject clientParticipantObject = _host.GetPlayerObject(_firstClientPlayer);
            Assert.That(hostParticipantObject, Is.Not.Null, "The Host's participant.");
            Assert.That(clientParticipantObject, Is.Not.Null, "The Client's participant.");
            _hostParticipant = hostParticipantObject.GetComponent<NetworkRaidParticipant>();
            _clientParticipantOnHost = clientParticipantObject.GetComponent<NetworkRaidParticipant>();
            _clientConnectivityOnHost = clientParticipantObject.GetComponent<RaidParticipantConnectivity>();
            Assert.That(_clientParticipantOnHost.ProfileId.ToString(), Is.EqualTo(ClientProfileText));
            Assert.That(_clientParticipantOnHost.State, Is.EqualTo(RaidParticipantState.Raiding));
            Assert.That(_clientParticipantOnHost.TryResolveCurrentAvatar(out _clientAvatarOnHost), Is.True);
            _clientAvatarId = _clientAvatarOnHost.Id;
            Assert.That(_clientConnectivityOnHost.RemainingBudgetTicks, Is.GreaterThan(0), "The reconnect budget must be configured.");
            yield return WaitUntil(() => !_host.SessionInfo.IsOpen, "the Raid start never closed the session");
            Assert.That(ApplicationAuthContext.Instance == null || !ApplicationAuthContext.Instance.IsAuthenticated, Is.True,
                "The fixture relies on the local-publish path of an unauthenticated session.");

            // The Client peer replicated its own participant and avatar with Input Authority.
            yield return WaitUntil(() => first.Runner.TryFindObject(clientParticipantObject.Id, out NetworkObject p) && p.HasInputAuthority &&
                first.Runner.TryFindObject(_clientAvatarId, out NetworkObject a) && a.HasInputAuthority,
                "the Client never owned its participant and avatar");
        }

        /// <summary>The Client runner shuts down; the real <c>OnPlayerLeft</c> retains its participant and reopens the session.</summary>
        private IEnumerator DisconnectTheClient()
        {
            ClientPeer first = _clients[0];
            yield return ShutdownPeer(first);
            yield return WaitUntil(() => _clientConnectivityOnHost.IsDisconnected,
                $"the Host never marked the departed participant as disconnected. Log: {Diagnose()}");
            Assert.That(IsRetainedOnHost(), Is.True, "The real departure path must retain the Raiding participant.");
            Assert.That(_clientParticipantOnHost.State, Is.EqualTo(RaidParticipantState.Raiding));
            Assert.That(_clientParticipantOnHost.Object.InputAuthority.IsNone, Is.True, "A retained participant has no Input Authority.");
            Assert.That(_clientAvatarOnHost.InputAuthority.IsNone, Is.True, "A retained avatar has no Input Authority.");
            // The Raid start closed the session (asserted in StartRaid); only the retention of a participant reopens it.
            yield return WaitUntil(() => _host.SessionInfo.IsOpen, "the Host never reopened the session for the retained participant");
        }

        private IEnumerator ReconnectTheClient()
        {
            var payload = new RaidReconnectPayload(_raidCode, _clientProfile, GenerationId, _clientReservationId);
            Assert.That(RaidReconnectPayloadCodec.TryEncode(payload, out byte[] token), Is.True);
            Assert.That(token.Length, Is.LessThanOrEqualTo(RaidAdmissionTicketCodec.MaximumTokenBytes), "Fusion's connection token limit.");

            NetworkProjectConfig config = CloneRunnerConfig(NetworkProjectConfig.Global);
            config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
            _reconnected = StartClient("RaidDefeatedReconnectReturningClient", _host.SessionInfo.Name, config, PeerSceneInfo(), token,
                withAdmission: false);
            yield return WaitForTask(_reconnected.Start, "reconnect Client startup", RefusalWaitSeconds);
            if (_reconnected.Start.Result.Ok)
            {
                yield return WaitUntil(() => _reconnected.Runner.IsRunning && !_reconnected.Runner.SceneManager.IsBusy,
                    "the returning Client's scene never finished loading");
            }
        }

        private IEnumerator DefeatTheClientAvatarOnTheHost()
        {
            PlayerCharacter character = _clientAvatarOnHost.GetComponent<PlayerCharacter>();
            PlayerDownedStateNetworkController downed = _clientAvatarOnHost.GetComponent<PlayerDownedStateNetworkController>();
            yield return OnPeer(_host, _hostDriver, () =>
            {
                // The same fatal hit the corpse fixtures use: the damage pipeline reaches HandleDeath, the corpse conversion and
                // the participant's defeat on its own (no Downed entry, so the defeat is immediate).
                downed.TestDisableEntry = true;
                character.ApplyDamage(new DamageRequest(new EntityId(int.MaxValue), character.Id, 1000f, DamageType.TrueDamage,
                    Vector2.down, character.transform.position, _host.Tick));
            });
            yield return WaitUntil(() => _clientParticipantOnHost.State == RaidParticipantState.Defeated,
                $"the disconnected participant was never defeated. Log: {Diagnose()}");
            Assert.That((bool)_clientConnectivityOnHost.IsDisconnected, Is.True, "The participant was still disconnected when it was defeated.");
        }

        private IEnumerator ConfirmTheAbsenceOnTheHost()
        {
            yield return OnPeer(_host, _hostDriver, () =>
                _lastAbsenceApplied = _hostManager.TryConfirmTeammateAbsence(
                    _hostParticipant, _clientParticipantOnHost.Object.Id, out _lastAbsenceResult));
        }

        // ---- composition ----------------------------------------------------------------------------------------------------

        private void ComposeIdentities()
        {
            Assert.That(RaidCode.TryParse(RaidCodeText, out _raidCode), Is.True);
            _hostProfile = new ProfileId(HostProfileText);
            _clientProfile = new ProfileId(ClientProfileText);
            _lootCatalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(LootCatalogPath);
            _abilityCatalog = AssetDatabase.LoadAssetAtPath<AbilityDefinitionCatalog>(AbilityCatalogPath);
            Assert.That(_lootCatalog, Is.Not.Null, LootCatalogPath);
            Assert.That(_abilityCatalog, Is.Not.Null, AbilityCatalogPath);

            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId team), Is.True);
            Assert.That(RaidLaunchContext.TryCreate(_raidCode, _hostProfile,
                new[] { new RaidLaunchParticipant(_hostProfile, team), new RaidLaunchParticipant(_clientProfile, team) },
                _hostProfile, 1, out _launchContext), Is.True, "Both participants share a team (initial teammates).");

            string hostReservation = Guid.NewGuid().ToString("N");
            _clientReservationId = Guid.NewGuid().ToString("N");
            _hostTicket = CreateTicket(_hostProfile, hostReservation);
            _clientTicket = CreateTicket(_clientProfile, _clientReservationId);
            Assert.That(_hostTicket.TryToRaidAdmissionData(out _hostAdmission, catalog: _lootCatalog), Is.True);
            Assert.That(_clientTicket.TryToRaidAdmissionData(out _clientAdmission, catalog: _lootCatalog), Is.True);
        }

        /// <summary>A ticket of the shape the backend issues, with the training weapon the admission requires.</summary>
        private AuthoritativeRaidAdmissionTicket CreateTicket(ProfileId profile, string reservationId)
        {
            Assert.That(_lootCatalog.TryGet(WeaponId, out var definition), Is.True, WeaponId);
            PreparedEquipmentLoadout equipment = default(PreparedEquipmentLoadout).With(
                EquipmentSlot.WeaponSetAMainHand, new LootId(WeaponId), EquipmentInstance.PlainCache(definition));
            string raw = AuthoritativeRaidAdmissionTicketCodec.CreateTestTicket(profile, _raidCode, reservationId, 1, 0,
                ProgressionBalanceDefaults.InitialCharacterAttributeState, default, Array.Empty<LootEntry>(), equipment);
            Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(raw, out AuthoritativeRaidAdmissionTicket ticket), Is.True);
            return ticket;
        }

        private byte[] ClientConnectionToken()
        {
            var ticket = new RaidAdmissionTicket(_raidCode, _clientProfile, _clientReservationId);
            Assert.That(RaidAdmissionTicketCodec.TryEncode(in ticket, out byte[] token), Is.True);
            Assert.That(token.Length, Is.LessThanOrEqualTo(RaidAdmissionTicketCodec.MaximumTokenBytes), "Fusion's connection token limit.");
            return token;
        }

        /// <summary>
        /// The Client profile's in-memory store, found by the participant through <c>ApplicationStashContext</c>. It has no remote
        /// inventory service, so the commit stays local; existing contexts are suspended so this is the only one.
        /// </summary>
        private void ComposeClientProfileStore()
        {
            _suspendedStashContexts = Object.FindObjectsByType<ApplicationStashContext>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (ApplicationStashContext existing in _suspendedStashContexts) existing.gameObject.SetActive(false);

            _clientRepository = new InMemoryLocalProfileRepository();
            Assert.That(_clientRepository.Initialize(_clientProfile, _lootCatalog), Is.True);
            _clientStore = new LocalProfileStore(_clientRepository, _clientProfile, _lootCatalog);
            _clientProgressionCommits = 0;
            _clientStore.ProgressionCommitted += (_, _) => _clientProgressionCommits++;

            var owner = new GameObject("RaidDefeatedReconnect client profile store");
            _sceneObjects.Add(owner);
            var stash = owner.AddComponent<InMemoryPlayerStashService>();
            stash.Initialize(_clientStore);
            var loadout = owner.AddComponent<InMemoryPlayerLoadoutService>();
            loadout.Initialize(_clientStore);
            var currency = owner.AddComponent<InMemoryPlayerCurrencyService>();
            currency.Initialize(_clientStore);
            owner.AddComponent<ApplicationStashContext>().Initialize(_clientStore, stash, loadout, currency, null);
        }

        /// <summary>The catalogs and the reconnect budget the scene's configured manager injects into the real manager.</summary>
        private void InjectInspectorDependencies(NetworkSpawnManager manager, float budgetSeconds)
        {
            var budget = ScriptableObject.CreateInstance<ReconnectBudgetConfig>();
            _scriptableObjects.Add(budget);
            SetField(budget, "_durationSeconds", budgetSeconds);
            SetField(manager, "_lootCatalog", _lootCatalog);
            SetField(manager, "_abilityCatalog", _abilityCatalog);
            SetField(manager, "_reconnectBudgetConfig", budget);
        }

        /// <summary>One player area with two points (the two teammates) and one marker group, in the Host's peer scene.</summary>
        private void BuildSpawnConfiguration(Scene scene)
        {
            var root = new GameObject("RaidDefeatedReconnect spawn configuration");
            SceneManager.MoveGameObjectToScene(root, scene);
            Transform[] players = CreatePoints(root.transform, "Player point", 2, new Vector3(-60f, -60f, 0f));
            Transform[] markers = CreatePoints(root.transform, "Marker", 1, new Vector3(60f, 60f, 0f));
            var config = root.AddComponent<NetworkSpawnSceneConfiguration>();
            SetField(config, "_playerSpawnAreas", new[] { new PlayerSpawnAreaDefinition(players) });
            // The marker group has no Altar prefab: the bootstrap only logs a warning and spawns nothing.
            SetField(config, "_spawnGroups", new[]
            {
                new SpawnGroupDefinition { Group = SpawnGroupType.SocketAltar, SpawnPoints = markers, Amount = 1 }
            });
            Assert.That(config.Validate(out string error), Is.True, error);
        }

        private static Transform[] CreatePoints(Transform parent, string name, int count, Vector3 origin)
        {
            var points = new Transform[count];
            for (int index = 0; index < count; index++)
            {
                points[index] = new GameObject($"{name} {index}").transform;
                points[index].SetParent(parent, false);
                points[index].position = origin + new Vector3(3f * index, 0f, 0f);
            }

            return points;
        }

        /// <summary>
        /// The runner-scoped components <c>NetworkRunnerFactory.TryCreate</c> adds to every runner object, in its order
        /// (<c>NetworkRunnerFactory.cs:61</c> EntityRegistry, <c>:63-69</c> ExtractionSanctuaryAssignmentService initialized for the mode,
        /// <c>:71</c> LocalInputContext). The spawn manager and the join context (<c>:77-112</c>) are composed by the callers.
        /// Not composed: <c>HostMigrationLifecycleController</c> and <c>HostMigrationSnapshotRestorer</c> (<c>:119-134</c>), which only
        /// react to Host Migration callbacks and are not resolved by any Spawned/Render path (the only
        /// <c>GetComponent&lt;HostMigrationSnapshotRestorer&gt;</c> is inside the migration restore, <c>HostMigrationSnapshotRestorer.cs:549</c>),
        /// and <c>FusionInputProvider</c>/<c>PlayerInputReader</c>, deliberately absent: without an input reader the local HUD skips its
        /// Quick Slot and inventory binding, which would otherwise need a stash context for each local profile while this fixture can
        /// supply only one process-wide context (the Client's, which the commit observation needs).
        /// </summary>
        private static void ComposeRunnerCapabilities(NetworkRunner runner, GameMode mode)
        {
            runner.gameObject.AddComponent<EntityRegistry>();
            var sanctuaryAssignment = runner.gameObject.AddComponent<ExtractionSanctuaryAssignmentService>();
            Assert.That(sanctuaryAssignment.Initialize(runner, mode), Is.True, "ExtractionSanctuaryAssignmentService.Initialize");
            PlayModeRunnerComposition.AddLocalInputContext(runner);
        }

        private ClientPeer StartClient(string name, string room, NetworkProjectConfig hostConfig, NetworkSceneInfo scene, byte[] token,
            bool withAdmission)
        {
            var clientObject = new GameObject(name);
            _sceneObjects.Add(clientObject);
            var peer = new ClientPeer { Object = clientObject };
            peer.Runner = clientObject.AddComponent<NetworkRunner>();
            ComposeRunnerCapabilities(peer.Runner, GameMode.Client);
            peer.Scenes = clientObject.AddComponent<PeerSceneManager>();
            var join = clientObject.AddComponent<LocalPlayerJoinContext>();
            if (withAdmission) join.Initialize(new PlayerJoinData(_clientProfile), _clientAdmission, _clientTicket);
            else join.Initialize(new PlayerJoinData(_clientProfile));

            // As NetworkRunnerFactory composes a Client: a manager bound to the runner, with no launch context.
            var manager = clientObject.AddComponent<NetworkSpawnManager>();
            Assert.That(manager.InitializeForRunner(peer.Runner, new NetworkPrefabRef(PlayerGuid), new NetworkPrefabRef(ParticipantGuid),
                Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);

            peer.Start = peer.Runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Client,
                SessionName = room,
                Config = CloneRunnerConfig(hostConfig),
                ConnectionToken = token,
                EnableClientSessionCreation = false,
                Scene = scene,
                SceneManager = peer.Scenes,
                ObjectProvider = clientObject.AddComponent<NetworkObjectProviderDefault>()
            });
            _clients.Add(peer);
            return peer;
        }

        // ---- private state, read only --------------------------------------------------------------------------------------

        private Dictionary<PlayerRef, NetworkObject> HostSpawnedAvatars() => ReadPrivate<Dictionary<PlayerRef, NetworkObject>>(_hostManager, "_spawnedAvatars");

        private Dictionary<PlayerRef, NetworkObject> HostSpawnedPlayers() => ReadPrivate<Dictionary<PlayerRef, NetworkObject>>(_hostManager, "_spawnedPlayers");

        private bool IsRetainedOnHost() =>
            ReadPrivate<DisconnectedParticipantRegistry>(_hostManager, "_disconnectedRegistry").IsRetained(_clientProfile);

        private static bool CommitCompleted(NetworkRaidParticipant participant) => ReadPrivate<bool>(participant, "_localDefeatCommitCompleted");

        private static T ReadPrivate<T>(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            return (T)field.GetValue(target);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }

        private static int CountAvatarsControlledBy(NetworkRunner runner, PlayerRef player)
        {
            int count = 0;
            foreach (PlayerCharacter character in Object.FindObjectsByType<PlayerCharacter>(FindObjectsSortMode.None))
            {
                if (character.Runner == runner && character.Object != null && character.Object.IsValid &&
                    character.Object.InputAuthority == player)
                {
                    count++;
                }
            }

            return count;
        }

        // ---- diagnostics ---------------------------------------------------------------------------------------------------

        private void CaptureLog(string condition, string stackTrace, UnityEngine.LogType type)
        {
            if (type == UnityEngine.LogType.Log) return;
            bool relevant = type == UnityEngine.LogType.Error || type == UnityEngine.LogType.Exception || type == UnityEngine.LogType.Assert ||
                condition.Contains("[NetworkSpawnManager]") || condition.Contains("[SECURITY]") || condition.Contains("[RAID-");
            if (!relevant) return;
            if (_diagnostics.Count >= 60) _diagnostics.RemoveAt(0);
            _diagnostics.Add($"{type}: {condition}");
        }

        private string Diagnose()
        {
            int from = Math.Max(0, _diagnostics.Count - 8);
            return _diagnostics.Count == 0 ? "(no warnings captured)" : string.Join(" || ", _diagnostics.GetRange(from, _diagnostics.Count - from));
        }

        // ---- teardown --------------------------------------------------------------------------------------------------------

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Application.logMessageReceived -= CaptureLog;
            try
            {
                for (int index = _clients.Count - 1; index >= 0; index--) yield return ShutdownPeer(_clients[index]);
                if (_host != null) yield return ShutdownRunner(_host, _hostScenes);
            }
            finally
            {
                foreach (GameObject sceneObject in _sceneObjects)
                {
                    if (sceneObject != null) Object.Destroy(sceneObject);
                }

                foreach (ScriptableObject scriptableObject in _scriptableObjects)
                {
                    if (scriptableObject != null) Object.DestroyImmediate(scriptableObject);
                }

                foreach (ApplicationStashContext suspended in _suspendedStashContexts)
                {
                    if (suspended != null) suspended.gameObject.SetActive(true);
                }

                _sceneObjects.Clear();
                _scriptableObjects.Clear();
                _clients.Clear();
                _suspendedStashContexts = Array.Empty<ApplicationStashContext>();
                _host = null;
                _hostManager = null;
                _match = null;
                _reconnected = null;
            }
        }

        // ---- harness (the Altar fixture's, with an owned-scene lookup that survives a second peer) -------------------------

        private NetworkObject Load(string guid) =>
            _host.Config.PrefabTable.Load(_host.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        /// <summary>Runs <paramref name="action"/> inside one simulation tick of <paramref name="runner"/> and rethrows what it threw.</summary>
        private IEnumerator OnPeer(NetworkRunner runner, ForwardTickDriver driver, Action action)
        {
            driver.ClearException();
            driver.PendingAction = _ => action();
            yield return WaitUntil(() => driver.PendingAction == null, $"no simulation tick of the {runner.GameMode} ran the test action");
            Assert.That(driver.LastException, Is.Null, driver.LastException?.ToString());
        }

        private IEnumerator WaitTicks(NetworkRunner runner, int count)
        {
            int until = runner.Tick.Raw + count;
            yield return WaitUntil(() => runner.Tick.Raw >= until, "the simulation did not advance");
        }

        private static IEnumerator WaitRealSeconds(float seconds)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < deadline) yield return null;
        }

        private IEnumerator WaitUntil(Func<bool> condition, string failure, float seconds = DefaultWaitSeconds)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, $"Timed out after {seconds} seconds: {failure}. Host log: {Diagnose()}");
        }

        private static IEnumerator WaitForTask(Task task, string operation, float seconds = 60f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, $"Timed out after {seconds} seconds: {operation}.");
            task.GetAwaiter().GetResult();
        }

        private IEnumerator ShutdownPeer(ClientPeer peer) => ShutdownRunner(peer.Runner, peer.Scenes);

        private IEnumerator ShutdownRunner(NetworkRunner runner, PeerSceneManager scenes)
        {
            if (runner == null) yield break;
            if (scenes != null) yield return WaitUntil(() => scenes == null || !scenes.HasPendingSceneWork, "scene work never settled", 60f);
            if (runner != null && runner.IsRunning) yield return WaitForTask(runner.Shutdown(destroyGameObject: false), $"{runner.name} shutdown");
        }

        private static NetworkSceneInfo PeerSceneInfo()
        {
            var scene = new NetworkSceneInfo();
            scene.AddSceneRef(SceneRef.FromPath(PeerScenePath), LoadSceneMode.Additive, LocalPhysicsMode.None, true);
            return scene;
        }

        private static NetworkProjectConfig CloneRunnerConfig(NetworkProjectConfig source)
        {
            // Same shallow clone as the Orbs fixture: only PeerMode changes and the loaded prefab table is preserved.
            MethodInfo clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
            return (NetworkProjectConfig)clone.Invoke(source, null);
        }

        private sealed class ClientPeer
        {
            public GameObject Object;
            public NetworkRunner Runner;
            public PeerSceneManager Scenes;
            public Task<StartGameResult> Start;
        }

        /// <summary>
        /// The Host's verifier seam: it accepts a ticket that decodes and names the Raid, as the backend verifier would for an
        /// authentic ticket. The Client-declared payload without a ticket is still rejected by the production code.
        /// </summary>
        private sealed class AcceptingTicketVerifier : IRaidAdmissionVerifier
        {
            public Task<(bool valid, AuthoritativeRaidAdmissionTicket ticket, string error)> VerifyRaidAdmissionTicketAsync(
                string rawTicket, RaidCode expectedRaidCode)
            {
                bool valid = AuthoritativeRaidAdmissionTicketCodec.TryDecode(rawTicket, out AuthoritativeRaidAdmissionTicket ticket) &&
                    ticket.RaidCode == expectedRaidCode;
                return Task.FromResult((valid, ticket, valid ? (string)null : "ticket does not decode or names another Raid"));
            }
        }

        /// <summary>
        /// Runs one test action in the first forward tick of its runner. A Client also executes <c>FixedUpdateNetwork</c> while it
        /// resimulates, and an RPC raised there is not invokable, so the action must wait for a forward tick.
        /// </summary>
        private sealed class ForwardTickDriver : SimulationBehaviour
        {
            public Action<NetworkRunner> PendingAction { get; set; }
            public Exception LastException { get; private set; }

            public override void FixedUpdateNetwork()
            {
                Action<NetworkRunner> action = PendingAction;
                if (action == null || !Runner.IsForward) return;
                PendingAction = null;
                try
                {
                    action(Runner);
                }
                catch (Exception exception)
                {
                    LastException = exception;
                }
            }

            public void ClearException() => LastException = null;
        }

        /// <summary>
        /// Loads the shipped peer scene into Fusion's isolated peer scene, as the Altar fixture does. The loaded scene is the one
        /// that was not loaded before (several peers load the same path in this fixture), and the Host's scene receives its spawn
        /// configuration before Fusion adopts it.
        /// </summary>
        private sealed class PeerSceneManager : NetworkSceneManagerDefault
        {
            private int _activeSceneLoads;
            public bool HasPendingSceneWork => _activeSceneLoads != 0;
            public Action<Scene> AfterSceneLoaded { get; set; }

            protected override IEnumerator LoadSceneCoroutine(SceneRef sceneRef, NetworkLoadSceneParameters sceneParams)
            {
                _activeSceneLoads++;
                try
                {
                    Assert.That(sceneRef.IsPath(PeerScenePath), Is.True);
                    Runner.InvokeSceneLoadStart(sceneRef);
                    Scene loadedScene;
                    using (MakeLoadingScope())
                    {
                        var before = new HashSet<Scene>();
                        for (int index = 0; index < SceneManager.sceneCount; index++) before.Add(SceneManager.GetSceneAt(index));

                        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(PeerScenePath,
                            new LoadSceneParameters(LoadSceneMode.Additive, LocalPhysicsMode.None));

                        loadedScene = default;
                        for (int index = 0; index < SceneManager.sceneCount; index++)
                        {
                            Scene candidate = SceneManager.GetSceneAt(index);
                            if (candidate.path == PeerScenePath && candidate.isLoaded && !before.Contains(candidate))
                            {
                                loadedScene = candidate;
                                break;
                            }
                        }

                        Assert.That(loadedScene.IsValid() && loadedScene.isLoaded, Is.True);
                        MarkSceneAsOwned(sceneRef, loadedScene);
                        foreach (GameObject root in loadedScene.GetRootGameObjects()) root.SetActive(false);
                        AfterSceneLoaded?.Invoke(loadedScene);
                    }

                    yield return base.OnSceneLoaded(sceneRef, loadedScene, sceneParams);
                }
                finally
                {
                    _activeSceneLoads--;
                }
            }
        }
    }
}
#endif

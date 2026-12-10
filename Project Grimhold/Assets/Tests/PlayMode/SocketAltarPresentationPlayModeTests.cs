#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Tests.PlayMode;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Scenario
{
    /// <summary>
    /// TASK-349 T4 (S7): the local presentation of the Altar against a real Altar, the real player prefab and the real adapters of the
    /// panel. A single runner is Host and Client at once, so these prove the prompt per Altar state, that the adapters read the replicated
    /// state the panel needs and that the session drives one complete ritual (request, reservation, timer, completion, close) through the
    /// existing Altar requests; they do NOT prove a remote client's targeted rejection or the panel's look (manual checks).
    /// </summary>
    public sealed class SocketAltarPresentationPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const float RitualSeconds = 0.6f;
        private const int TargetSlot = 0;
        private const int FragmentSlot = 1;
        private const int GemSlot = 2;

        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Fragment = new(SocketAltarRules.FragmentLootId);
        private static readonly LootId AttunementGem = new(SocketAltarRules.AttunementGemLootId);

        private static NetworkObject s_altarPrefab;
        private static string s_altarPrefabGuid;

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private LootDefinitionCatalog _catalog;
        private PlayerInteractionConfig _interactionConfig;
        private NetworkObject _avatar;
        private PlayerLootReceiver _receiver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private NetworkSocketAltar _altar;
        private readonly List<Object> _ownedAssets = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(SocketAltarPresentationPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-349-t4-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            NetworkObject playerPrefab = Load(PlayerGuid);
            LootDefinitionCatalog source = playerPrefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            _interactionConfig = (PlayerInteractionConfig)typeof(PlayerInteractionNetworkController)
                .GetField("_config", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(playerPrefab.GetComponent<PlayerInteractionNetworkController>());
            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _ownedAssets.Add(_catalog);
            SetField(_catalog, "_definitions", new List<LootDefinition> { Clone(source, Chest), Clone(source, Fragment), Clone(source, AttunementGem) });
            Assert.That(_catalog.TryValidate(out string error), Is.True, error);

            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participantId), Is.True);
            NetworkRaidParticipant participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize("altar-ui", participantId,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "altar-ui-test"))
                .GetComponent<NetworkRaidParticipant>();
            _avatar = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer, onBeforeSpawned: (_, instance) =>
            {
                instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object);
                SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog);
                SetField(instance.GetComponent<NetworkLootContainer>(), "_lootCatalog", _catalog);
                SetField(instance.GetComponent<PlayerWeaponEquipmentNetworkController>(), "_lootCatalog", _catalog);
            });
            Assert.That(participant.TrySetCurrentAvatar(_avatar), Is.True);
            _receiver = _avatar.GetComponent<PlayerLootReceiver>();
            _equipment = _avatar.GetComponent<PlayerWeaponEquipmentNetworkController>();
            yield return null;

            var loadout = new List<LootEntry>
            {
                new(Chest, 1, isEquipmentUnit: true),
                new(Fragment, 2),
                new(AttunementGem, 1)
            };
            yield return Execute(() => Assert.That(_receiver.TryInitializeRaidLoadout(loadout, participantId, out string e), Is.True, e));

            _altar = SpawnAltar(Vector3.right, RitualSeconds);
            yield return null;
            Assert.That(_altar.HasStateAuthority, Is.True);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
            foreach (Object asset in _ownedAssets) Object.DestroyImmediate(asset);
            _ownedAssets.Clear();
            _runner = null;
        }

        [UnityTest]
        public IEnumerator Prompt_NamesTheThreeStatesOfTheAltar()
        {
            var candidates = _avatar.GetComponent<LocalInteractionCandidateSource>();
            yield return WaitFor(() => candidates.HasCandidate && candidates.CurrentCandidateObject == _altar.Object, "the Altar never became the candidate");
            yield return WaitFor(() => candidates.CurrentPromptText == "Altar de ranuras", "a free Altar is prompted as 'Altar de ranuras'");
            Assert.That(_altar.PromptState, Is.EqualTo(SocketAltarPromptState.Available));

            Assert.That(SocketAltarRitualRequest.TryCreate(false, TargetSlot, (int)SocketAltarPaymentKind.Materials, -1, out SocketAltarRitualRequest request), Is.True);
            yield return Execute(() => Assert.That(_altar.TryRequestRitual(_avatar, request), Is.True));
            yield return WaitFor(() => _altar.IsReserved, "the Altar never reserved");
            yield return WaitFor(() => candidates.CurrentPromptText == "Altar en uso", "a reserved Altar is prompted as 'Altar en uso'");
            Assert.That(_altar.PromptState, Is.EqualTo(SocketAltarPromptState.Reserved));

            yield return WaitFor(() => _altar.IsSpent, "the ritual never completed");
            yield return WaitFor(() => candidates.CurrentPromptText == "Altar agotado", "a spent Altar is prompted as 'Altar agotado'");
            Assert.That(_altar.PromptState, Is.EqualTo(SocketAltarPromptState.Spent));
        }

        [UnityTest]
        public IEnumerator TheAdapters_ReadWhatThePanelNeeds_AndTheSessionDrivesOneCompleteRitual()
        {
            var endpoint = new SocketAltarEndpointAdapter(_altar, _avatar, _runner.LocalPlayer);
            var session = new SocketAltarSession(new SocketAltarBackpackAdapter(_receiver), new SocketAltarEquipmentAdapter(_equipment));
            var notices = new List<string>();
            session.Notice += (text, _) => notices.Add(text);
            _altar.OutcomeObserved += session.Observe;

            session.Open(endpoint);
            Assert.That(endpoint.IsReservedByLocalPlayer, Is.False);
            int target = -1;
            for (int index = 0; index < session.Targets.Count; index++)
                if (!session.Targets[index].IsEquipped && session.Targets[index].BackpackSlot == TargetSlot) target = index;
            Assert.That(target, Is.GreaterThanOrEqualTo(0), "the plain Chest in the backpack is a candidate");
            Assert.That(session.Targets[target].IsSelectable, Is.True);
            session.SelectTarget(target);
            Assert.That(session.Materials.FragmentsOwned, Is.EqualTo(2));
            Assert.That(session.Materials.AttunementGemsOwned, Is.EqualTo(1));
            Assert.That(session.CanConfirm, Is.True, session.Verdict);

            yield return Execute(session.Confirm);
            yield return WaitFor(() => endpoint.IsReservedByLocalPlayer, "the reservation of the local avatar never showed");
            session.Refresh();
            Assert.That(session.Stage, Is.EqualTo(SocketAltarStage.Ritual));
            yield return WaitFor(() => session.Progress > 0.05f, "the progress never followed the Altar's timer");

            yield return WaitFor(() => notices.Count > 0, "the completion never reached the panel");
            Assert.That(notices, Is.EqualTo(new[] { "Ranura desbloqueada." }));
            Assert.That(session.Stage, Is.EqualTo(SocketAltarStage.Closed));
            Assert.That(_altar.IsSpent, Is.True);
            Assert.That(_receiver.TryGetInventorySlotRecord(TargetSlot, out EquipmentUnitNetworkData record), Is.True);
            Assert.That(record.TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets, out _, out string error), Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(1));

            _altar.OutcomeObserved -= session.Observe;
            session.Dispose();
        }

        [UnityTest]
        public IEnumerator ClosingThePanelDuringTheRitual_CancelsItThroughTheAltar_AndTheAltarStaysAvailable()
        {
            var endpoint = new SocketAltarEndpointAdapter(_altar, _avatar, _runner.LocalPlayer);
            var session = new SocketAltarSession(new SocketAltarBackpackAdapter(_receiver), new SocketAltarEquipmentAdapter(_equipment));
            var notices = new List<string>();
            session.Notice += (text, _) => notices.Add(text);
            _altar.OutcomeObserved += session.Observe;
            session.Open(endpoint);
            for (int index = 0; index < session.Targets.Count; index++)
                if (!session.Targets[index].IsEquipped && session.Targets[index].BackpackSlot == TargetSlot) session.SelectTarget(index);
            Assert.That(session.CanConfirm, Is.True, session.Verdict);
            yield return Execute(session.Confirm);
            yield return WaitFor(() => endpoint.IsReservedByLocalPlayer, "the reservation of the local avatar never showed");

            yield return Execute(session.Close);

            yield return WaitFor(() => notices.Count > 0, "the cancellation never reached the HUD");
            Assert.That(notices, Is.EqualTo(new[] { "Ritual cancelado. No se consumió nada." }));
            Assert.That(_altar.IsReserved, Is.False);
            Assert.That(_altar.IsSpent, Is.False, "an interrupted ritual does not spend the Altar");
            Assert.That(_receiver.GetLootAmount(Fragment), Is.EqualTo(2), "nothing is consumed");

            _altar.OutcomeObserved -= session.Observe;
            session.Dispose();
        }

        [UnityTest]
        public IEnumerator ThePresenter_SendsEveryAltarMessage_ToTheDungeonHudNotice()
        {
            var notices = new List<string>();
            var rejections = new List<string>();
            var host = new GameObject("Altar presenter host");
            var readerObject = new GameObject("Altar presenter input reader");
            try
            {
                var presenter = host.AddComponent<SocketAltarPresenter>();
                SetField(presenter, "_panelPrefab", AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/SocketAltarPanel.prefab"));
                presenter.Bind(_runner, _avatar, _receiver, _equipment, _avatar.GetComponent<PlayerInteractionNetworkController>(),
                    _avatar.GetComponent<PlayerCharacter>(), readerObject.AddComponent<PlayerInputReader>(), notices.Add, rejections.Add);
                Assert.That(presenter.IsBound, Is.True);

                // The player interacts with the Altar: the real controller delivers the authoritative result and the presenter opens the panel.
                yield return DeliverInteraction(1, success: true, InteractionFailureReason.None);
                Assert.That(presenter.IsOpen, Is.True);
                SocketAltarSession session = presenter.Session;

                // A rejection that arrives with the panel open is told on the HUD as well, not only inside the panel.
                session.Observe(new SocketAltarOutcomeEvent(0, SocketAltarOutcomeKind.Rejected, SocketAltarOutcomeReason.Reserved,
                    SocketAltarFailure.None, _runner.LocalPlayer, 5));
                Assert.That(rejections, Is.EqualTo(new[] { "Altar en uso: otro jugador está realizando el ritual. Espera a que termine." }));
                Assert.That(notices, Is.Empty, "a rejection travels on the negative channel, never the neutral one");

                // Closing the panel during the ritual cancels it; the interruption arrives with the panel closed.
                notices.Clear();
                rejections.Clear();
                for (int index = 0; index < session.Targets.Count; index++)
                    if (!session.Targets[index].IsEquipped && session.Targets[index].BackpackSlot == TargetSlot) session.SelectTarget(index);
                Assert.That(session.CanConfirm, Is.True, session.Verdict);
                yield return Execute(session.Confirm);
                yield return WaitFor(() => _altar.IsReserved, "the ritual never started");
                yield return Execute(session.Close);
                yield return WaitFor(() => rejections.Count > 0, "the cancellation never reached the HUD notice");
                Assert.That(rejections, Is.EqualTo(new[] { "Ritual cancelado. No se consumió nada." }));

                // A refused Interact on an Altar nobody can use is told on the same channel.
                rejections.Clear();
                yield return DeliverInteraction(2, success: false, InteractionFailureReason.TargetUnavailable);
                Assert.That(rejections, Is.EqualTo(new[] { SocketAltarText.InteractionRejected(_altar.PromptState) }));
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(readerObject);
            }
        }

        private IEnumerator DeliverInteraction(int sequence, bool success, InteractionFailureReason reason)
        {
            var controller = _avatar.GetComponent<PlayerInteractionNetworkController>();
            MethodInfo enqueue = typeof(PlayerInteractionNetworkController).GetMethod(
                "EnqueueInteractionResult", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(enqueue, Is.Not.Null, "The interaction result delivery seam changed.");
            enqueue.Invoke(controller, new object[]
            {
                sequence, unchecked((int)_altar.Object.Id.Raw), 0, success, success, (int)reason, (int)LootTransferFailureReason.None
            });
            yield return null;
            yield return null;
        }

        // ---- helpers ----------------------------------------------------------------------------------------------------

        private NetworkSocketAltar SpawnAltar(Vector3 position, float seconds)
        {
            LoadAltarPrefab();
            NetworkObject loaded = Load(s_altarPrefabGuid);
            NetworkObject instance = _runner.Spawn(loaded, position, Quaternion.identity, inputAuthority: null, onBeforeSpawned: (_, spawned) =>
            {
                var altar = spawned.GetComponent<NetworkSocketAltar>();
                SetField(altar, "_ritualDurationSeconds", seconds);
                if (typeof(NetworkSocketAltar).GetField("_interactionConfig", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(altar) == null)
                    SetField(altar, "_interactionConfig", _interactionConfig);
            });
            Physics2D.SyncTransforms();
            return instance.GetComponent<NetworkSocketAltar>();
        }

        private static NetworkObject LoadAltarPrefab()
        {
            if (s_altarPrefab != null) return s_altarPrefab;
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab SocketAltar"))
            {
                var candidate = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (candidate != null && candidate.TryGetComponent(out NetworkSocketAltar _) && candidate.TryGetComponent(out NetworkObject networkObject))
                {
                    s_altarPrefabGuid = guid;
                    return s_altarPrefab = networkObject;
                }
            }

            Assert.Fail("No prefab named like 'SocketAltar' carries a NetworkSocketAltar and a NetworkObject.");
            return null;
        }

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private LootDefinition Clone(LootDefinitionCatalog source, LootId id)
        {
            Assert.That(source.TryGet(id.Value, out LootDefinition original), Is.True, id.Value);
            LootDefinition clone = Object.Instantiate(original);
            _ownedAssets.Add(clone);
            SetField(clone, "_maxTransportable", 0);
            return clone;
        }

        private IEnumerator Execute(Action action)
        {
            _driver.ClearException();
            _driver.PendingAction = _ => action();
            yield return WaitFor(() => _driver.PendingAction == null, "No authoritative simulation tick executed the test action.");
            Assert.That(_driver.LastException, Is.Null, _driver.LastException?.ToString());
        }

        private static IEnumerator WaitFor(Func<bool> condition, string failure, float seconds = 10f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, failure);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }
    }
}
#endif

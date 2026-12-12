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
    /// TASK-349 T2 (S2, S3, S4, S5, S6, S8): the networked socket Altar and its authoritative ritual, through the real player prefab and
    /// the Altar prefab of T3 (found by its <see cref="NetworkSocketAltar"/> component; without it the fixture fails with a clear
    /// message). A single runner is Host and Client at once, so these tests prove State Authority behavior, the RPC wiring of the local
    /// player and the state copy that Host Migration restores with; they do NOT prove a real multi-process Host Migration or a remote
    /// client receiving a targeted rejection.
    /// The pure decisions (order of interruptions, who may cancel, restore rule) are pinned in <c>SocketAltarRitualRulesTests</c>; the
    /// disconnect path (a player that left the session) is covered there only, because a single runner cannot lose a player.
    /// </summary>
    public sealed class SocketAltarPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const float RitualSeconds = 0.6f;

        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Helmet = new("heavy_armor_helmet");
        private static readonly LootId Sacrifice = new("light_armor_chain_mail_armor");
        private static readonly LootId Fragment = new(SocketAltarRules.FragmentLootId);
        private static readonly LootId AttunementGem = new(SocketAltarRules.AttunementGemLootId);
        private static readonly LootId Ruby = new("GEM_FORTITUDE_FRAGMENT");

        // Backpack as the fixture lays it out.
        private const int TargetSlot = 0;       // plain Chest: the next socket is the first one (2 Fragments + 1 Attunement Gem)
        private const int MaximumSlot = 1;      // Helmet already holding its single socket
        private const int SacrificeSlot = 2;    // equipment piece worth 400
        private const int FragmentSlot = 3;     // 2 Rune Fragments
        private const int GemSlot = 4;          // 1 Attunement Gem
        private const int SocketTargetSlot = 5; // Chest with two empty sockets, for the preserved Raid gem socketing
        private const int RubySlot = 6;         // the gem that Raid socketing installs

        private static NetworkObject s_altarPrefab;
        private static string s_altarPrefabGuid;

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private LootDefinitionCatalog _catalog;
        private PlayerInteractionConfig _interactionConfig;
        private NetworkObject _avatar;
        private PlayerCharacter _character;
        private PlayerLootReceiver _receiver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private NetworkSocketAltar _altar;
        private readonly List<Object> _ownedAssets = new();
        private readonly List<SocketAltarOutcomeEvent> _events = new();
        private LootInventorySlot[] _initialSlots;
        private EquipmentUnitNetworkData[] _initialRecords;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _events.Clear();
            var holder = new GameObject(nameof(SocketAltarPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-349-t2-{Guid.NewGuid():N}",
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
            LootDefinition sacrifice = Clone(source, Sacrifice);
            SetField(sacrifice, "_objectValue", 400);
            SetField(_catalog, "_definitions", new List<LootDefinition>
            {
                Clone(source, Chest), Clone(source, Helmet), sacrifice, Clone(source, Fragment), Clone(source, AttunementGem),
                Clone(source, Ruby)
            });
            Assert.That(_catalog.TryValidate(out string error), Is.True, error);

            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participantId), Is.True);
            NetworkRaidParticipant participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize("altar-player", participantId,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "altar-test"))
                .GetComponent<NetworkRaidParticipant>();
            _avatar = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                {
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object);
                    UseCatalog(instance);
                });
            Assert.That(participant.TrySetCurrentAvatar(_avatar), Is.True);
            _character = _avatar.GetComponent<PlayerCharacter>();
            _receiver = _avatar.GetComponent<PlayerLootReceiver>();
            _equipment = _avatar.GetComponent<PlayerWeaponEquipmentNetworkController>();
            yield return null;
            Assert.That(_receiver.HasStateAuthority, Is.True);
            Assert.That(_receiver.HasInputAuthority, Is.True);

            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, 1, out GemSocketSet helmetSockets, out error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 2, out GemSocketSet chestSockets, out error), Is.True, error);
            var loadout = new List<LootEntry>
            {
                new(Chest, 1, isEquipmentUnit: true),
                new(Helmet, 1, null, true, helmetSockets, 0),
                new(Sacrifice, 1, isEquipmentUnit: true),
                new(Fragment, 2),
                new(AttunementGem, 1),
                new(Chest, 1, null, true, chestSockets, 0),
                new(Ruby, 1)
            };
            yield return Execute(() => Assert.That(_receiver.TryInitializeRaidLoadout(loadout, participantId, out string e), Is.True, e));
            AssertLayout();
            CaptureBackpack();

            _altar = SpawnAltar(Vector3.right, RitualSeconds);
            _altar.OutcomeObserved += _events.Add;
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

        // ---- the interaction pipeline ------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Interact_OnAFreeAltar_Succeeds_AndChangesNoState()
        {
            yield return Execute(() =>
            {
                IInteractable interactable = _altar;
                var request = new InteractionRequest(_character.Id, _altar.Id, _runner.Tick);
                Assert.That(interactable.CanInteract(request), Is.True);
                InteractionResult result = interactable.Interact(request);
                Assert.That(result.Success, Is.True);
                Assert.That(_altar.IsReserved, Is.False, "opening the panel reserves nothing: the reservation starts when the ritual is confirmed");
                Assert.That(_altar.IsSpent, Is.False);
            });
        }

        [UnityTest]
        public IEnumerator Interact_WhileAnotherPlayerHoldsTheAltar_IsRejectedAsTargetUnavailable_AndTheOccupantStillGetsIn()
        {
            PlayerCharacter second = SpawnSecondAvatar().GetComponent<PlayerCharacter>();
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() =>
            {
                IInteractable interactable = _altar;
                var other = new InteractionRequest(second.Id, _altar.Id, _runner.Tick);
                Assert.That(interactable.CanInteract(other), Is.True, "the pipeline reaches Interact so the rejection can be reported");
                InteractionResult rejected = interactable.Interact(other);
                Assert.That(rejected.Success, Is.False);
                Assert.That(rejected.FailureReason, Is.EqualTo(InteractionFailureReason.TargetUnavailable));
                Assert.That(interactable.Interact(new InteractionRequest(_character.Id, _altar.Id, _runner.Tick)).Success, Is.True);
            });
        }

        // ---- the ritual -------------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator RitualDuration_DefaultsToFiveSeconds()
        {
            float serialized = (float)typeof(NetworkSocketAltar).GetField("_ritualDurationSeconds", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(LoadAltarPrefab().GetComponent<NetworkSocketAltar>());
            Assert.That(serialized, Is.EqualTo(SocketAltarRules.RitualDurationSeconds));
            Assert.That(SocketAltarRules.RitualDurationSeconds, Is.EqualTo(5));
            yield return null;
        }

        [UnityTest]
        public IEnumerator MaterialsRitual_CompletesAfterTheTimer_TargetGainsOneSocket_ExactMaterialsLeave_AltarIsSpent()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));

            Assert.That(_altar.IsReserved, Is.True);
            Assert.That(_altar.OccupantAvatarId, Is.EqualTo(_avatar.Id));
            Assert.That(_receiver.GetLootAmount(Fragment), Is.EqualTo(2), "nothing is consumed until the ritual finishes");
            Assert.That(_receiver.GetLootAmount(AttunementGem), Is.EqualTo(1));
            Assert.That(DecodeBackpack(TargetSlot, GemSocketPieceKind.Chest).Count, Is.Zero);

            yield return WaitFor(() => _altar.IsSpent, "the Altar never completed the ritual");

            Assert.That(_altar.IsReserved, Is.False, "completion releases the reservation");
            Assert.That(DecodeBackpack(TargetSlot, GemSocketPieceKind.Chest).Count, Is.EqualTo(1));
            Assert.That(Slot(FragmentSlot).IsEmpty, Is.True, "exactly the two fragments leave");
            Assert.That(Slot(GemSlot).IsEmpty, Is.True, "exactly the Attunement Gem leaves");
            Assert.That(Slot(MaximumSlot), Is.EqualTo(_initialSlots[MaximumSlot]));
            Assert.That(Slot(SacrificeSlot), Is.EqualTo(_initialSlots[SacrificeSlot]), "a materials payment never touches the sacrifice candidate");
            Assert.That(Slot(SocketTargetSlot), Is.EqualTo(_initialSlots[SocketTargetSlot]));
            Assert.That(Slot(RubySlot), Is.EqualTo(_initialSlots[RubySlot]));
            Assert.That(_altar.OutcomeKind, Is.EqualTo(SocketAltarOutcomeKind.Completed));
            Assert.That(_altar.OutcomeSequence, Is.EqualTo(1));
            yield return WaitFor(() => _events.Exists(e => e.Kind == SocketAltarOutcomeKind.Completed), "presentation never observed the completion");
            SocketAltarOutcomeEvent completed = _events.Find(e => e.Kind == SocketAltarOutcomeKind.Completed);
            Assert.That(completed.Player, Is.EqualTo(_runner.LocalPlayer));
            Assert.That(completed.Sequence, Is.EqualTo(1));
            Assert.That(completed.Reason, Is.EqualTo(SocketAltarOutcomeReason.None));
        }

        [UnityTest]
        public IEnumerator SacrificeRitual_Completes_SacrificedSlotIsCleared_TargetGainsOneSocket_MaterialsStay()
        {
            yield return StartRitual(BackpackRequest(TargetSlot, SocketAltarPaymentKind.Sacrifice, SacrificeSlot));
            Assert.That(Slot(SacrificeSlot), Is.EqualTo(_initialSlots[SacrificeSlot]), "the piece is destroyed only when the ritual finishes");

            yield return WaitFor(() => _altar.IsSpent, "the Altar never completed the ritual");

            Assert.That(Slot(SacrificeSlot).IsEmpty, Is.True, "the sacrificed instance is destroyed whole");
            Assert.That(Record(SacrificeSlot).IsEmpty, Is.True, "with its record");
            Assert.That(DecodeBackpack(TargetSlot, GemSocketPieceKind.Chest).Count, Is.EqualTo(1));
            Assert.That(_receiver.GetLootAmount(Fragment), Is.EqualTo(2));
            Assert.That(_receiver.GetLootAmount(AttunementGem), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator EquippedTarget_Completes_ItsNetworkedRecordGainsASocket_AndEquipmentRevisionChanges()
        {
            yield return Execute(() => Assert.That(_equipment.SandboxSetEquipment(Index(Chest), EquipmentSlot.Armor, out string e), Is.True, e));
            Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.Armor, out EquipmentUnitNetworkData before), Is.True);
            Assert.That(before.IsEmpty, Is.True, "control: the equipped chest is plain");
            int revision = _equipment.EquipmentRevision;

            yield return StartRitual(EquippedRequest(EquipmentSlot.Armor));
            Assert.That(_equipment.EquipmentRevision, Is.EqualTo(revision), "nothing is written until the ritual finishes");

            yield return WaitFor(() => _altar.IsSpent, "the Altar never completed the ritual");

            Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.Armor, out EquipmentUnitNetworkData after), Is.True);
            Assert.That(after.TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets, out _, out string error), Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(1));
            Assert.That(_equipment.EquipmentRevision, Is.GreaterThan(revision));
            Assert.That(Slot(FragmentSlot).IsEmpty && Slot(GemSlot).IsEmpty, Is.True, "the materials left the backpack in the same completion");
            Assert.That(Record(TargetSlot), Is.EqualTo(_initialRecords[TargetSlot]), "the backpack chest is a different instance and is untouched");
        }

        [UnityTest]
        public IEnumerator Request_ForAPieceAtItsMaximum_IsRejectedAtTheRequest_AndNothingChanges()
        {
            yield return Execute(() => Assert.That(_altar.TryRequestRitual(_avatar, BackpackRequest(MaximumSlot)), Is.True));
            yield return WaitFor(() => _events.Count > 0, "the requesting player never heard the rejection");

            SocketAltarOutcomeEvent rejected = _events[0];
            Assert.That(rejected.Kind, Is.EqualTo(SocketAltarOutcomeKind.Rejected));
            Assert.That(rejected.Reason, Is.EqualTo(SocketAltarOutcomeReason.RuleRejected));
            Assert.That(rejected.RuleFailure, Is.EqualTo(SocketAltarFailure.MaximumReached));
            Assert.That(rejected.Player, Is.EqualTo(_runner.LocalPlayer));
            Assert.That(_altar.IsReserved, Is.False);
            Assert.That(_altar.IsSpent, Is.False);
            AssertBackpackUnchanged();
        }

        [UnityTest]
        public IEnumerator Request_NamingTheAvatarOfAnotherPlayer_IsRejected_AndReservesNothing()
        {
            NetworkObject second = SpawnSecondAvatar();
            yield return Execute(() => Assert.That(_altar.TryRequestRitual(second, BackpackRequest(TargetSlot)), Is.True));
            yield return WaitFor(() => _events.Count > 0, "the sender never heard the rejection");

            Assert.That(_events[0].Kind, Is.EqualTo(SocketAltarOutcomeKind.Rejected));
            Assert.That(_events[0].Reason, Is.EqualTo(SocketAltarOutcomeReason.RuleRejected));
            Assert.That(_events[0].RuleFailure, Is.EqualTo(SocketAltarFailure.InvalidRequest));
            Assert.That(_altar.IsReserved, Is.False, "nobody can reserve the Altar for an avatar that is not theirs");
            AssertBackpackUnchanged();
        }

        [UnityTest]
        public IEnumerator Request_WhileAnotherPlayerHoldsTheReservation_IsRejectedAsReserved_AndTheFirstRitualContinues()
        {
            NetworkObject second = SpawnSecondAvatar();
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() => _altar.SubmitAuthorityRequest(second, PlayerRef.None,
                BackpackRequest(TargetSlot, second.GetComponent<PlayerLootReceiver>().Revision)));
            yield return WaitFor(() => _events.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected), "the second player never heard the rejection");

            SocketAltarOutcomeEvent rejected = _events.Find(e => e.Kind == SocketAltarOutcomeKind.Rejected);
            Assert.That(rejected.Reason, Is.EqualTo(SocketAltarOutcomeReason.Reserved));
            Assert.That(_altar.OccupantAvatarId, Is.EqualTo(_avatar.Id), "the first player keeps the reservation");

            yield return WaitFor(() => _altar.IsSpent, "the first ritual never completed");
            Assert.That(DecodeBackpack(TargetSlot, GemSocketPieceKind.Chest).Count, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator Request_ToASpentAltar_IsRejectedAsSpent_ForEveryPlayer()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));
            yield return WaitFor(() => _altar.IsSpent, "the Altar never completed the ritual");
            _events.Clear();

            yield return Execute(() => Assert.That(_altar.TryRequestRitual(_avatar, BackpackRequest(SocketTargetSlot)), Is.True));
            yield return WaitFor(() => _events.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected), "the player never heard the rejection");
            Assert.That(_events.Find(e => e.Kind == SocketAltarOutcomeKind.Rejected).Reason, Is.EqualTo(SocketAltarOutcomeReason.Spent));

            NetworkObject second = SpawnSecondAvatar();
            _events.Clear();
            yield return Execute(() => _altar.SubmitAuthorityRequest(second, PlayerRef.None,
                BackpackRequest(TargetSlot, second.GetComponent<PlayerLootReceiver>().Revision)));
            yield return WaitFor(() => _events.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected), "the second player never heard the rejection");
            Assert.That(_events.Find(e => e.Kind == SocketAltarOutcomeKind.Rejected).Reason, Is.EqualTo(SocketAltarOutcomeReason.Spent));

            yield return Execute(() =>
            {
                InteractionResult result = ((IInteractable)_altar).Interact(new InteractionRequest(_character.Id, _altar.Id, _runner.Tick));
                Assert.That(result.Success, Is.False);
                Assert.That(result.FailureReason, Is.EqualTo(InteractionFailureReason.TargetUnavailable));
            });
            Assert.That(DecodeBackpack(SocketTargetSlot, GemSocketPieceKind.Chest).Count, Is.EqualTo(2), "the rejected request changed nothing");
        }

        // ---- interruptions (each frees the Altar and consumes nothing) --------------------------------------------------

        [UnityTest]
        public IEnumerator Damage_InterruptsTheRitual_AndConsumesNothing()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() => _character.ApplyDamage(new DamageRequest(new EntityId(int.MaxValue), _character.Id, 1f,
                DamageType.TrueDamage, Vector2.down, _character.transform.position, _runner.Tick)));

            yield return AssertInterrupted(SocketAltarOutcomeReason.Damage);
        }

        [UnityTest]
        public IEnumerator Damage_BeforeTheRitualStarted_DoesNotInterruptIt()
        {
            yield return Execute(() => _character.ApplyDamage(new DamageRequest(new EntityId(int.MaxValue), _character.Id, 1f,
                DamageType.TrueDamage, Vector2.down, _character.transform.position, _runner.Tick)));
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return WaitFor(() => _altar.IsSpent, "an old hit must not interrupt a ritual that started after it");
        }

        [UnityTest]
        public IEnumerator LeavingTheInteractionRange_InterruptsTheRitual_AndConsumesNothing()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() => _avatar.transform.position += Vector3.right * 40f);

            yield return AssertInterrupted(SocketAltarOutcomeReason.OutOfRange);
        }

        [UnityTest]
        public IEnumerator Cancel_FromTheOccupant_InterruptsTheRitual_AndConsumesNothing()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() => Assert.That(_altar.TryCancelRitual(_avatar), Is.True));

            yield return AssertInterrupted(SocketAltarOutcomeReason.Cancelled);
        }

        [UnityTest]
        public IEnumerator Cancel_FromAnotherPlayer_IsIgnored_AndTheRitualCompletes()
        {
            NetworkObject second = SpawnSecondAvatar();
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() => _altar.SubmitAuthorityCancel(second));
            yield return WaitTicks(5);
            Assert.That(_altar.IsReserved, Is.True, "a cancel that does not come from the occupant is ignored");
            Assert.That(_altar.OccupantAvatarId, Is.EqualTo(_avatar.Id));

            yield return WaitFor(() => _altar.IsSpent, "the ritual never completed");
        }

        [UnityTest]
        public IEnumerator Downed_InterruptsTheRitual_AndConsumesNothing()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() => Assert.That(_avatar.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True));

            yield return AssertInterrupted(SocketAltarOutcomeReason.Downed);
        }

        [UnityTest]
        public IEnumerator TheAvatarDisappearing_InterruptsTheRitual_AndConsumesNothing()
        {
            NetworkObject second = SpawnSecondAvatar(new Vector3(1f, 0.5f, 0f));
            var secondReceiver = second.GetComponent<PlayerLootReceiver>();
            Assert.That(RaidParticipantId.TryCreate(2, out RaidParticipantId participantId), Is.True);
            yield return Execute(() => Assert.That(secondReceiver.TryInitializeRaidLoadout(new List<LootEntry>
            {
                new(Chest, 1, isEquipmentUnit: true), new(Fragment, 2), new(AttunementGem, 1)
            }, participantId, out string e), Is.True, e));
            yield return Execute(() => _altar.SubmitAuthorityRequest(second, PlayerRef.None,
                BackpackRequest(0, second.GetComponent<PlayerLootReceiver>().Revision)));
            yield return WaitFor(() => _altar.IsReserved, "the second player never took the reservation");
            Assert.That(_altar.OccupantAvatarId, Is.EqualTo(second.Id));

            yield return Execute(() => _runner.Despawn(second));

            yield return WaitFor(() => !_altar.IsReserved, "the reservation outlived its avatar");
            Assert.That(_altar.IsSpent, Is.False);
            Assert.That(_events.Exists(e => e.Kind == SocketAltarOutcomeKind.Interrupted && e.Reason == SocketAltarOutcomeReason.Disconnected), Is.True);
            AssertBackpackUnchanged();
        }

        [UnityTest]
        public IEnumerator MaterialsRemovedDuringTheRitual_FailsTheCompletion_ConsumesNothingAndKeepsTheAltarAvailable()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));

            yield return Execute(() =>
            {
                var removal = new LootTransferRequest(_character.Id, _character.Id, Fragment, 2, _runner.Tick);
                Assert.That(_receiver.TryResolveRaidLootOriginTransfer(removal, RaidLootOriginSelectionOrder.PlayerFirst, out RaidLootOriginTransfer origins), Is.True);
                _receiver.CommitRaidLootExtraction(removal, origins);
            });

            yield return WaitFor(() => _events.Exists(e => e.Kind == SocketAltarOutcomeKind.Interrupted), "the ritual never ended");
            SocketAltarOutcomeEvent ended = _events.Find(e => e.Kind == SocketAltarOutcomeKind.Interrupted);
            Assert.That(ended.Reason, Is.EqualTo(SocketAltarOutcomeReason.RuleRejected));
            Assert.That(ended.RuleFailure, Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            Assert.That(_altar.IsReserved, Is.False);
            Assert.That(_altar.IsSpent, Is.False);
            Assert.That(_receiver.GetLootAmount(AttunementGem), Is.EqualTo(1), "the gem was not consumed by a ritual that failed");
            Assert.That(DecodeBackpack(TargetSlot, GemSocketPieceKind.Chest).Count, Is.Zero);
        }

        [UnityTest]
        public IEnumerator AfterAnInterruption_TheAltarIsAvailableAgain()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));
            yield return Execute(() => Assert.That(_altar.TryCancelRitual(_avatar), Is.True));
            yield return AssertInterrupted(SocketAltarOutcomeReason.Cancelled);

            yield return StartRitual(BackpackRequest(TargetSlot));
            yield return WaitFor(() => _altar.IsSpent, "an interruption must not spend the Altar");
        }

        // ---- Host Migration state copy (S6, A4) ------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator StateCopy_KeepsTheSpentFlagAndTheOutcome()
        {
            yield return StartRitual(BackpackRequest(TargetSlot));
            yield return WaitFor(() => _altar.IsSpent, "the Altar never completed the ritual");
            NetworkSocketAltar restored = SpawnAltar(Vector3.up * 6f, RitualSeconds);
            Assert.That(restored.IsSpent, Is.False, "control: a fresh Altar is available");

            yield return Execute(() => restored.CopyStateFrom(_altar));

            Assert.That(restored.IsSpent, Is.True);
            Assert.That(restored.OutcomeSequence, Is.EqualTo(_altar.OutcomeSequence));
            Assert.That(restored.OutcomeKind, Is.EqualTo(SocketAltarOutcomeKind.Completed));
            Assert.That(restored.IsReserved, Is.False);
        }

        [UnityTest]
        public IEnumerator StateCopy_OfAnAvailableAltar_StaysAvailable()
        {
            NetworkSocketAltar restored = SpawnAltar(Vector3.up * 6f, RitualSeconds);

            yield return Execute(() => restored.CopyStateFrom(_altar));
            yield return WaitTicks(5);

            Assert.That(restored.IsSpent, Is.False);
            Assert.That(restored.IsReserved, Is.False);
        }

        [UnityTest]
        public IEnumerator StateCopy_OfARitualInFlight_IsCancelledWithoutCost_OnTheFirstForwardTick_AndTheAltarStaysAvailable()
        {
            _altar = SpawnAltar(Vector3.right * 1.5f, 3f);
            _altar.OutcomeObserved += _events.Add;
            yield return StartRitual(BackpackRequest(TargetSlot));
            NetworkSocketAltar restored = SpawnAltar(Vector3.up * 6f, 3f);

            bool copiedInFlight = false;
            yield return Execute(() =>
            {
                restored.CopyStateFrom(_altar);
                copiedInFlight = restored.IsReserved;
            });
            Assert.That(copiedInFlight, Is.True, "control: the copy carries the ritual of the previous Host");

            yield return WaitFor(() => !restored.IsReserved, "a ritual this instance never started must be discarded");

            Assert.That(restored.IsSpent, Is.False, "the Altar stays available");
            Assert.That(restored.OccupantAvatarId.IsValid, Is.False);
            AssertBackpackUnchanged();
            yield return Execute(() => Assert.That(_altar.TryCancelRitual(_avatar), Is.True));
        }

        // ---- preserve (S8) ---------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Preserve_RaidGemSocketing_StillWorksOnTheSameReceiver()
        {
            var results = new List<RaidGemSocketFailure>();
            _receiver.GemSocketResolved += results.Add;
            var request = new RaidGemSocketRequest(RubySlot, SocketTargetSlot, Slot(RubySlot).CatalogIndex, Slot(SocketTargetSlot).CatalogIndex,
                Record(SocketTargetSlot));

            Assert.That(_receiver.TryRequestSocketGem(request), Is.True);
            yield return WaitFor(() => results.Count > 0, "State Authority never answered the socketing request");

            Assert.That(results, Is.EqualTo(new[] { RaidGemSocketFailure.None }));
            Assert.That(Slot(RubySlot).IsEmpty, Is.True, "the gem left its slot");
            DecodeBackpack(SocketTargetSlot, GemSocketPieceKind.Chest).TryGetSocket(0, out WeaponGemSocket first);
            Assert.That(first.GemLootId, Is.EqualTo(Ruby));
        }

        [UnityTest]
        public IEnumerator Preserve_AnEquippedRecordIsUnchanged_WhenNoAltarIsUsed()
        {
            yield return Execute(() => Assert.That(_equipment.SandboxSetEquipment(Index(Chest), EquipmentSlot.Armor, out string e), Is.True, e));
            Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.Armor, out EquipmentUnitNetworkData before), Is.True);
            int revision = _equipment.EquipmentRevision;

            yield return WaitTicks(30);

            Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.Armor, out EquipmentUnitNetworkData after), Is.True);
            Assert.That(after, Is.EqualTo(before));
            Assert.That(_equipment.EquipmentRevision, Is.EqualTo(revision));
            Assert.That(_altar.IsReserved || _altar.IsSpent, Is.False, "an Altar nobody asked for stays idle");
        }

        // ---- helpers ----------------------------------------------------------------------------------------------------

        private IEnumerator StartRitual(SocketAltarRitualRequest request)
        {
            yield return Execute(() => Assert.That(_altar.TryRequestRitual(_avatar, request), Is.True, "the request never left this peer"));
            yield return WaitFor(() => _altar.IsReserved || _events.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected),
                "the Altar neither reserved nor rejected the request");
            Assert.That(_events.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected), Is.False, "fixture: the ritual request was rejected");
        }

        private IEnumerator AssertInterrupted(SocketAltarOutcomeReason reason)
        {
            yield return WaitFor(() => _events.Exists(e => e.Kind == SocketAltarOutcomeKind.Interrupted), "the ritual was never interrupted");
            SocketAltarOutcomeEvent ended = _events.Find(e => e.Kind == SocketAltarOutcomeKind.Interrupted);
            Assert.That(ended.Reason, Is.EqualTo(reason));
            Assert.That(_altar.IsReserved, Is.False, "an interruption releases the reservation");
            Assert.That(_altar.OccupantAvatarId.IsValid, Is.False);
            Assert.That(_altar.IsSpent, Is.False, "an interrupted ritual does not spend the Altar");
            yield return WaitTicks((int)(RitualSeconds * _runner.TickRate) + 10);
            Assert.That(_altar.IsSpent, Is.False, "the timer must not complete a ritual that was interrupted");
            AssertBackpackUnchanged();
        }

        private void AssertLayout()
        {
            Assert.That(Slot(TargetSlot).CatalogIndex, Is.EqualTo(Index(Chest)), "fixture layout: target");
            Assert.That(Slot(MaximumSlot).CatalogIndex, Is.EqualTo(Index(Helmet)), "fixture layout: helmet at its maximum");
            Assert.That(Slot(SacrificeSlot).CatalogIndex, Is.EqualTo(Index(Sacrifice)), "fixture layout: sacrifice");
            Assert.That(Slot(FragmentSlot).CatalogIndex, Is.EqualTo(Index(Fragment)), "fixture layout: fragments");
            Assert.That(Slot(FragmentSlot).Quantity, Is.EqualTo(2));
            Assert.That(Slot(GemSlot).CatalogIndex, Is.EqualTo(Index(AttunementGem)), "fixture layout: gem");
            Assert.That(Slot(SocketTargetSlot).CatalogIndex, Is.EqualTo(Index(Chest)), "fixture layout: second chest");
            Assert.That(Slot(RubySlot).CatalogIndex, Is.EqualTo(Index(Ruby)), "fixture layout: ruby");
        }

        private void CaptureBackpack()
        {
            _initialSlots = new LootInventorySlot[PlayerLootReceiver.PhysicalSlotCount];
            _initialRecords = new EquipmentUnitNetworkData[PlayerLootReceiver.PhysicalSlotCount];
            for (int index = 0; index < _initialSlots.Length; index++)
            {
                _initialSlots[index] = Slot(index);
                _initialRecords[index] = Record(index);
            }
        }

        private void AssertBackpackUnchanged()
        {
            for (int index = 0; index < _initialSlots.Length; index++)
            {
                Assert.That(Slot(index), Is.EqualTo(_initialSlots[index]), $"backpack slot {index}");
                Assert.That(Record(index), Is.EqualTo(_initialRecords[index]), $"record of backpack slot {index}");
            }
        }

        private static SocketAltarRitualRequest BackpackRequest(int target, int expectedRevision) =>
            BackpackRequest(target, SocketAltarPaymentKind.Materials, -1, expectedRevision);

        private static SocketAltarRitualRequest BackpackRequest(int target,
            SocketAltarPaymentKind payment = SocketAltarPaymentKind.Materials, int sacrifice = -1, int expectedRevision = -1)
        {
            Assert.That(SocketAltarRitualRequest.TryCreate(false, target, (int)payment, sacrifice, out SocketAltarRitualRequest request, expectedRevision), Is.True);
            return request;
        }

        private static SocketAltarRitualRequest EquippedRequest(EquipmentSlot slot)
        {
            Assert.That(SocketAltarRitualRequest.TryCreate(true, (int)slot, (int)SocketAltarPaymentKind.Materials, -1, out SocketAltarRitualRequest request), Is.True);
            return request;
        }

        private GemSocketSet DecodeBackpack(int slot, GemSocketPieceKind kind)
        {
            Assert.That(Record(slot).TryResolve(kind, _catalog, out GemSocketSet sockets, out _, out string error), Is.True, error);
            return sockets;
        }

        private LootInventorySlot Slot(int index)
        {
            Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
            return slot;
        }

        private EquipmentUnitNetworkData Record(int index)
        {
            Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
            return record;
        }

        private int Index(LootId id)
        {
            Assert.That(_catalog.TryGetIndex(id, out int index), Is.True, id.Value);
            return index;
        }

        private NetworkObject SpawnSecondAvatar(Vector3? position = null) => _runner.Spawn(Load(PlayerGuid), position ?? Vector3.up * 1.5f,
            Quaternion.identity, inputAuthority: null, onBeforeSpawned: (_, instance) => UseCatalog(instance));

        private void UseCatalog(NetworkObject instance)
        {
            SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog);
            SetField(instance.GetComponent<NetworkLootContainer>(), "_lootCatalog", _catalog);
            SetField(instance.GetComponent<PlayerWeaponEquipmentNetworkController>(), "_lootCatalog", _catalog);
        }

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

        /// <summary>The Altar prefab T3 authors: the first prefab asset whose root carries a <see cref="NetworkSocketAltar"/>.</summary>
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

            Assert.Fail("No prefab named like 'SocketAltar' carries a NetworkSocketAltar and a NetworkObject: the Altar prefab belongs to TASK-349 T3.");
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

        private IEnumerator WaitTicks(int count)
        {
            int until = _runner.Tick.Raw + count;
            yield return WaitFor(() => _runner.Tick.Raw >= until, "The simulation did not advance.");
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

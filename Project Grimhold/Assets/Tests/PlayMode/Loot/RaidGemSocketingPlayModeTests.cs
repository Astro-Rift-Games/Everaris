#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    /// <summary>
    /// TASK-344 T6b (S4, S6): socketing a gem from the Raid backpack, through the real player prefab. State Authority validates the
    /// request on a simulation tick (immobile, five seconds out of combat), installs immediately and atomically, and the open
    /// preview window is the pending action that damage closes. The boundary of the 5 s window is pinned in
    /// <c>RaidGemSocketRulesTests</c>; here the wiring is proved: the RPC, the gates, the commit and the damage cancel.
    /// </summary>
    public sealed class RaidGemSocketingPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Ruby = new("GEM_FORTITUDE_FRAGMENT");
        private const int ChestSlot = 0;
        private const int GemSlot = 1;
        private const int ElementalSlot = 2;
        private static readonly LootId Fire = new("GEM_FIRE_GEM");
        private static readonly LootId Swiftness = new("GEM_SWIFTNESS_FRAGMENT");
        private static readonly LootId Helmet = new("placeholder_helmet");
        private const int OffensiveGemSlot = 3;
        private const int PlainHelmetSlot = 4;

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private MoveInputDriver _input;
        private NetworkObject _prefab;
        private LootDefinitionCatalog _catalog;
        private PlayerLootReceiver _receiver;
        private PlayerCharacter _character;
        private readonly List<UnityEngine.Object> _ownedAssets = new();
        private readonly List<RaidGemSocketFailure> _results = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(RaidGemSocketingPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            _input = holder.AddComponent<MoveInputDriver>();
            _runner.AddCallbacks(_input);
            _runner.ProvideInput = true;
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-344-t6b-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid));
            _prefab = _runner.Config.PrefabTable.Load(id, true);
            LootDefinitionCatalog source = _prefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _ownedAssets.Add(_catalog);
            SetField(_catalog, "_definitions", new List<LootDefinition> { Clone(source, Chest), Clone(source, Ruby), Clone(source, Fire), Clone(source, Swiftness), Clone(source, Helmet) });
            Assert.That(_catalog.TryValidate(out string error), Is.True, error);

            NetworkObject avatar = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                {
                    SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog);
                    SetField(instance.GetComponent<NetworkLootContainer>(), "_lootCatalog", _catalog);
                });
            _receiver = avatar.GetComponent<PlayerLootReceiver>();
            _character = avatar.GetComponent<PlayerCharacter>();
            yield return null;
            Assert.That(_receiver.HasStateAuthority, Is.True);
            Assert.That(_receiver.HasInputAuthority, Is.True);

            // Backpack: a Chest with two empty sockets in slot 0 and one gem in slot 1.
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 2, out GemSocketSet sockets, out error), Is.True, error);
            var loadout = new List<LootEntry> { new(Chest, 1, null, true, sockets, 0), new(Ruby, 1), new(Fire, 1), new(Swiftness, 1), new(Helmet, 1) };
            yield return Execute(() => Assert.That(_receiver.TryInitializeRaidLoadout(loadout, Participant(1), out string e), Is.True, e));
            // NUnit keeps one fixture instance for every test: answers of the previous test must not leak into this one.
            _results.Clear();
            State = string.Empty;
            _receiver.GemSocketResolved += _results.Add;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner.IsRunning) yield return null;
            }

            if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            foreach (UnityEngine.Object asset in _ownedAssets) UnityEngine.Object.DestroyImmediate(asset);
            _ownedAssets.Clear();
        }

        [UnityTest]
        public IEnumerator Request_WhenStillAndOutOfCombat_InstallsTheGemAndTheGemLeavesItsSlot()
        {
            AssertBackpackIsAsSetUp();

            yield return Request();

            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.None }), State);
            Assert.That(Slot(GemSlot).IsEmpty, Is.True, "the gem left its slot: no duplicate stays in the backpack");
            Assert.That(Slot(ChestSlot).CatalogIndex, Is.EqualTo(Index(Chest)), "the piece keeps its slot");
            GemSocketSet sockets = DecodeChest();
            sockets.TryGetSocket(0, out WeaponGemSocket first);
            sockets.TryGetSocket(1, out WeaponGemSocket second);
            Assert.That(first.GemLootId, Is.EqualTo(Ruby), "the gem is in the lowest empty socket");
            Assert.That(second.IsOccupied, Is.False);
        }

        [UnityTest]
        public IEnumerator Request_WhileMoving_IsRejectedAndChangesNothing()
        {
            _input.MoveRight = true;
            yield return Frames(10);

            yield return Request();

            _input.MoveRight = false;
            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.Moving }), State);
            AssertBackpackIsAsSetUp();
        }

        [UnityTest]
        public IEnumerator Request_RightAfterDamage_IsRejectedAndChangesNothing()
        {
            Assert.That(_character.LastDamageTickPlusOne, Is.Zero, "a fresh avatar was never damaged");
            yield return Damage();
            Assert.That(_character.LastDamageTickPlusOne, Is.GreaterThan(0), "State Authority recorded the tick of the damage");

            yield return Request();

            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.InCombat }));
            AssertBackpackIsAsSetUp();
        }

        [UnityTest]
        public IEnumerator Window_WhenDamageArrivesWhileOpen_ClosesAndSendsNothing()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            Assert.That(session.Drop(GemSlot, Ruby, ChestSlot), Is.True);
            Assert.That(session.IsConfirming, Is.True, session.Message);

            yield return Damage();
            session.Observe();

            Assert.That(session.IsConfirming, Is.False);
            Assert.That(session.Message, Is.EqualTo("El daño canceló el engarce. No se instaló nada; vuelve a intentarlo fuera de combate."));
            session.Confirm();
            yield return Frames(10);
            Assert.That(_receiver.SocketRequestsSent, Is.Zero, "a closed window sends nothing");
            Assert.That(_results, Is.Empty, ActorState());
            AssertBackpackIsAsSetUp();
        }

        [UnityTest]
        public IEnumerator Window_WhenCancelled_SendsNothingAndChangesNothing()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            Assert.That(session.Drop(GemSlot, Ruby, ChestSlot), Is.True);
            Assert.That(session.IsConfirming, Is.True, session.Message);

            session.Cancel();
            session.Confirm();
            yield return Frames(10);

            Assert.That(session.IsConfirming, Is.False);
            Assert.That(_receiver.SocketRequestsSent, Is.Zero);
            Assert.That(_results, Is.Empty, ActorState());
            AssertBackpackIsAsSetUp();
        }

        [UnityTest]
        public IEnumerator Window_WhenConfirmed_SendsOneRequestAndTheHostInstalls()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            Assert.That(session.Drop(GemSlot, Ruby, ChestSlot), Is.True);

            session.Confirm();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;

            Assert.That(_receiver.SocketRequestsSent, Is.EqualTo(1));
            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.None }), State);
            Assert.That(session.Message, Is.EqualTo("Gema engarzada."));
            Assert.That(Slot(GemSlot).IsEmpty, Is.True);
        }

        // ---- modal view model: preview, pending, result ------------------------------------------------------------------

        [UnityTest]
        public IEnumerator ViewModel_WhenTheWindowOpens_PreviewsTheGemThePieceAndTheSocketChange()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            Assert.That(session.ViewModel.IsVisible, Is.False);
            Assert.That(session.Drop(GemSlot, Ruby, ChestSlot), Is.True);
            _catalog.TryGet(Ruby.Value, out LootDefinition gem);
            _catalog.TryGet(Chest.Value, out LootDefinition chest);

            GemInstallViewModel model = session.ViewModel;

            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Preview));
            Assert.That(model.Preview.GemName, Is.EqualTo(gem.DisplayName));
            Assert.That(model.Preview.PieceName, Is.EqualTo(chest.DisplayName));
            Assert.That(model.Preview.CategoryLabel, Is.EqualTo("Defensiva"));
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 0/2 → 1/2"));
            Assert.That(model.ConfirmInteractable && model.CancelInteractable, Is.True);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Drop_OfAnElementalGemOnAPiece_IsNotIgnored_ItSaysTheGemIsImbuedNotSocketed()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            int changes = 0;
            session.Changed += () => changes++;

            Assert.That(session.Drop(ElementalSlot, Fire, ChestSlot), Is.True, "the gesture is consumed, not silently ignored");

            Assert.That(session.Message, Is.EqualTo("Las gemas elementales no se engarzan: el Herrero las usa para imbuir equipamiento."));
            Assert.That(changes, Is.EqualTo(1), "the presenter is told, so it shows the message");
            Assert.That(session.IsConfirming || session.IsPending || session.LocksMutations, Is.False);
            Assert.That(session.ViewModel.IsVisible, Is.False, "nothing opens: there is no install to preview");
            Assert.That(Slot(ElementalSlot).CatalogIndex, Is.EqualTo(Index(Fire)), "the elemental gem is untouched");
            AssertBackpackIsAsSetUp();
            yield return null;
        }

        [UnityTest]
        public IEnumerator Drop_OfAnOffensiveGemOnAChest_NamesThePiecesItFits_AndOpensNothing()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            var rejected = new List<string>();
            session.Rejected += rejected.Add;

            Assert.That(session.Drop(OffensiveGemSlot, Swiftness, ChestSlot), Is.True, "the gesture is consumed");

            Assert.That(session.Message, Is.EqualTo("Una gema Ofensiva solo se engarza en armas, escudos, guantes y collares."));
            Assert.That(rejected, Is.EqualTo(new[] { session.Message }));
            Assert.That(session.IsConfirming || session.IsPending || session.ViewModel.IsVisible, Is.False);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Drop_OnAPieceNoNpcUnlocks_SaysTheAltarUnlocksItsSockets_NotThatItIsFull()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);

            Assert.That(session.Drop(GemSlot, Ruby, PlainHelmetSlot), Is.True);

            Assert.That(session.Message,
                Is.EqualTo("Esta pieza no tiene ranuras desbloqueadas. Se desbloquean en el Altar de la Dungeon."));
            Assert.That(session.IsConfirming || session.IsPending, Is.False);
            yield return null;
        }

        // ---- rejection notice (Dungeon toast, audit C6): the session tells the HUD, whether or not the inventory is open --------

        [UnityTest]
        public IEnumerator Rejected_AnElementalDrop_RaisesTheNoticeOnce()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            var rejected = new List<string>();
            session.Rejected += rejected.Add;

            session.Drop(ElementalSlot, Fire, ChestSlot);

            Assert.That(rejected, Is.EqualTo(new[] { "Las gemas elementales no se engarzan: el Herrero las usa para imbuir equipamiento." }));
            yield return null;
        }

        [UnityTest]
        public IEnumerator Rejected_DamageClosingTheWindow_RaisesTheNotice_ButACancelAndAPreviewDoNot()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            var rejected = new List<string>();
            session.Rejected += rejected.Add;
            session.Drop(GemSlot, Ruby, ChestSlot);
            session.Cancel();
            session.Drop(GemSlot, Ruby, ChestSlot);
            Assert.That(rejected, Is.Empty, "a preview and a plain cancel are not rejections");

            yield return Damage();
            session.Observe();

            Assert.That(rejected, Is.EqualTo(new[] { "El daño canceló el engarce. No se instaló nada; vuelve a intentarlo fuera de combate." }));
            session.Observe();
            Assert.That(rejected, Has.Count.EqualTo(1), "the closed window does not repeat it");
        }

        [UnityTest]
        public IEnumerator Rejected_AStateAuthorityRejection_RaisesTheNotice()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            var rejected = new List<string>();
            session.Rejected += rejected.Add;
            session.Drop(GemSlot, Ruby, ChestSlot);
            _input.MoveRight = true;
            yield return Frames(10);

            session.Confirm();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            _input.MoveRight = false;

            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.Moving }), State);
            Assert.That(rejected, Is.EqualTo(new[] { "No puedes engarzar en movimiento. Quédate quieto y vuelve a intentarlo." }));
        }

        [UnityTest]
        public IEnumerator Rejected_ASuccessfulInstall_RaisesNothing()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            var rejected = new List<string>();
            session.Rejected += rejected.Add;
            session.Drop(GemSlot, Ruby, ChestSlot);

            session.Confirm();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;

            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.None }), State);
            Assert.That(rejected, Is.Empty, "a success is not a rejection");
        }

        [UnityTest]
        public IEnumerator ViewModel_WhenCancelled_HidesWithoutAResult()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            session.Drop(GemSlot, Ruby, ChestSlot);

            session.Cancel();

            Assert.That(session.ViewModel.IsVisible, Is.False);
            Assert.That(session.HasResult, Is.False);
            Assert.That(session.Message, Is.Null);
            AssertBackpackIsAsSetUp();
            yield return null;
        }

        [UnityTest]
        public IEnumerator ViewModel_WhenDamageClosesTheWindow_ShowsTheExistingTextAsAnErrorUntilDismissed()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            session.Drop(GemSlot, Ruby, ChestSlot);

            yield return Damage();
            session.Observe();

            GemInstallViewModel model = session.ViewModel;
            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Result));
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(model.FeedbackMessage, Is.EqualTo("El daño canceló el engarce. No se instaló nada; vuelve a intentarlo fuera de combate."));
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 0/2"));
            Assert.That(session.IsConfirming, Is.False);
            Assert.That(session.LocksMutations, Is.False);

            session.DismissResult();

            Assert.That(session.ViewModel.IsVisible, Is.False);
            Assert.That(session.HasResult, Is.False);
            AssertBackpackIsAsSetUp();
        }

        [UnityTest]
        public IEnumerator ViewModel_WhenConfirmed_ShowsPendingThenTheSuccessPlateAndStaysOpen()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            session.Drop(GemSlot, Ruby, ChestSlot);

            session.Confirm();

            GemInstallViewModel pending = session.ViewModel;
            Assert.That(pending.Stage, Is.EqualTo(GemInstallStage.Pending));
            Assert.That(pending.ConfirmText, Is.EqualTo("Engarzando gema…"));
            Assert.That(pending.ConfirmInteractable || pending.CancelInteractable, Is.False);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;

            GemInstallViewModel model = session.ViewModel;
            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.None }), State);
            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Result));
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(model.FeedbackMessage, Is.EqualTo("Gema engarzada."));
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 0/2 → 1/2"));

            session.DismissResult();
            Assert.That(session.ViewModel.IsVisible, Is.False);
        }

        [UnityTest]
        public IEnumerator ViewModel_WhenStateAuthorityRejects_ShowsTheExistingTextAsAnErrorWithUnchangedSockets()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            session.Drop(GemSlot, Ruby, ChestSlot);
            _input.MoveRight = true;
            yield return Frames(10);

            session.Confirm();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            _input.MoveRight = false;

            GemInstallViewModel model = session.ViewModel;
            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.Moving }), State);
            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Result));
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(model.FeedbackMessage, Is.EqualTo("No puedes engarzar en movimiento. Quédate quieto y vuelve a intentarlo."));
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 0/2"));
            AssertBackpackIsAsSetUp();
        }

        [UnityTest]
        public IEnumerator ViewModel_ANewDropClearsAStaleResult()
        {
            using var session = new RaidGemSocketSession(_receiver, _catalog);
            session.Drop(GemSlot, Ruby, ChestSlot);
            yield return Damage();
            session.Observe();
            Assert.That(session.HasResult, Is.True);

            session.Drop(GemSlot, Ruby, ChestSlot);

            Assert.That(session.HasResult, Is.False);
            Assert.That(session.ViewModel.Stage, Is.Not.EqualTo(GemInstallStage.Result));
        }

        // ---- correction batch: reconnect, interruption, state copy -------------------------------------------------------------

        [UnityTest]
        public IEnumerator Request_AfterReconnect_WithAFreshClientSequence_IsAnswered()
        {
            // The host avatar survives a reconnect and remembers the sequences it processed; the reconnecting client gets a fresh
            // receiver whose counter restarts, so its first request carries sequence 1 (single runner: host and client share the
            // instance, so the "fresh client" is the counter put back to zero).
            SetUnsigned("_socketLastProcessed", 7);
            SetUnsigned("_socketNextSequence", 0);

            yield return Request();

            Assert.That(_results, Has.Count.EqualTo(1), "every request is answered exactly once");
            Assert.That(_receiver.HasSocketRequestInFlight, Is.False, "the client is never left waiting for an answer");
            Assert.That(_results[0], Is.Not.EqualTo(RaidGemSocketFailure.None), "a replayed sequence is rejected, not installed");
            AssertBackpackIsAsSetUp();

            // The answer carries the host's counter, so the very next request goes through.
            _results.Clear();
            yield return Request();
            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.None }), State);
            Assert.That(Slot(GemSlot).IsEmpty, Is.True);
        }

        [UnityTest]
        public IEnumerator Request_DamagedBeforeTheNextForwardTick_AnswersInterruptedByDamage()
        {
            Assert.That(_receiver.TryGetInventorySlotRecord(ChestSlot, out EquipmentUnitNetworkData record), Is.True);
            var request = new RaidGemSocketRequest(GemSlot, ChestSlot, Index(Ruby), Index(Chest), record);

            // One simulation step: the request is accepted and queued, and the damage lands before the host processes it.
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryRequestSocketGem(request), Is.True);
                _character.ApplyDamage(new DamageRequest(new EntityId(int.MaxValue), _character.Id, 1f, DamageType.TrueDamage,
                    Vector2.down, _character.transform.position, _runner.Tick));
            });
            yield return Frames(10);

            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.InterruptedByDamage }), ActorState());
            Assert.That(_receiver.HasSocketRequestInFlight, Is.False);
            AssertBackpackIsAsSetUp();
        }

        [UnityTest]
        public IEnumerator LastDamageTickPlusOne_SurvivesCopyStateFrom()
        {
            yield return Damage();
            int recorded = _character.LastDamageTickPlusOne;
            Assert.That(recorded, Is.GreaterThan(0));
            PlayerCharacter restored = SpawnSecondAvatar().GetComponent<PlayerCharacter>();
            Assert.That(restored.LastDamageTickPlusOne, Is.Zero, "control: a fresh avatar was never damaged");

            yield return Execute(() => restored.CopyStateFrom(_character));

            Assert.That(restored.LastDamageTickPlusOne, Is.EqualTo(recorded));
        }

        private NetworkObject SpawnSecondAvatar() => _runner.Spawn(_prefab, Vector3.right * 4f, Quaternion.identity,
            inputAuthority: null, onBeforeSpawned: (_, instance) =>
            {
                SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog);
                SetField(instance.GetComponent<NetworkLootContainer>(), "_lootCatalog", _catalog);
            });

        private void SetUnsigned(string field, uint value) =>
            typeof(PlayerLootReceiver).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_receiver, value);

        // ---- helpers --------------------------------------------------------------------------------------------------

        private IEnumerator Request()
        {
            Assert.That(_receiver.TryGetInventorySlotRecord(ChestSlot, out EquipmentUnitNetworkData record), Is.True);
            var request = new RaidGemSocketRequest(GemSlot, ChestSlot, Index(Ruby), Index(Chest), record);
            Assert.That(_receiver.TryRequestSocketGem(request), Is.True);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_results, Is.Not.Empty, "State Authority never answered the request");
            State = ActorState();
        }

        /// <summary>The replicated values the host's rules read, kept for the failure message of every assertion.</summary>
        private string State = string.Empty;

        private string ActorState()
        {
            var combat = _receiver.GetComponent<PlayerCombatNetworkController>();
            var movement = _receiver.GetComponent<PlayerMovementNetworkController>();
            return $"[tick {_runner.Tick.Raw}, rate {_runner.TickRate}, damage+1 {_character.LastDamageTickPlusOne}, " +
                $"offensive {combat.LastOffensiveActionTick}, moving {(bool)movement.IsMoving}]";
        }

        private IEnumerator Damage()
        {
            yield return Execute(() => _character.ApplyDamage(new DamageRequest(new EntityId(int.MaxValue), _character.Id, 1f,
                DamageType.TrueDamage, Vector2.down, _character.transform.position, _runner.Tick)));
            yield return Frames(2);
        }

        private void AssertBackpackIsAsSetUp()
        {
            Assert.That(Slot(GemSlot).Quantity, Is.EqualTo(1), "the gem is untouched");
            Assert.That(Slot(GemSlot).CatalogIndex, Is.EqualTo(Index(Ruby)));
            Assert.That(DecodeChest().TryGetSocket(0, out WeaponGemSocket first) && !first.IsOccupied, Is.True, "no gem was installed");
            Assert.That(DecodeChest().Count, Is.EqualTo(2));
        }

        private GemSocketSet DecodeChest()
        {
            Assert.That(_receiver.TryGetInventorySlotRecord(ChestSlot, out EquipmentUnitNetworkData record), Is.True);
            Assert.That(record.TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets, out _, out string error),
                Is.True, error);
            return sockets;
        }

        private LootInventorySlot Slot(int index)
        {
            Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
            return slot;
        }

        private int Index(LootId id)
        {
            Assert.That(_catalog.TryGetIndex(id, out int index), Is.True, id.Value);
            return index;
        }

        private IEnumerator Execute(Action action)
        {
            _driver.ClearException();
            _driver.PendingAction = _ => action();
            int frames = 120;
            while (_driver.PendingAction != null && frames-- > 0) yield return null;
            Assert.That(_driver.PendingAction, Is.Null, "No authoritative simulation tick executed the test action.");
            Assert.That(_driver.LastException, Is.Null, _driver.LastException?.ToString());
        }

        private static IEnumerator Frames(int count)
        {
            for (int index = 0; index < count; index++) yield return null;
        }

        private LootDefinition Clone(LootDefinitionCatalog source, LootId id)
        {
            Assert.That(source.TryGet(id.Value, out LootDefinition original), Is.True, id.Value);
            LootDefinition clone = UnityEngine.Object.Instantiate(original);
            _ownedAssets.Add(clone);
            SetField(clone, "_maxTransportable", 0);
            return clone;
        }

        private static RaidParticipantId Participant(int value)
        {
            Assert.That(RaidParticipantId.TryCreate(value, out RaidParticipantId participant), Is.True);
            return participant;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }

        /// <summary>
        /// TASK-344 T6b correction (user decision "Habilidades y arrojables (Recomendado)"): any ability use and any thrown
        /// consumable restart the five seconds, like a weapon attack. Real avatar, real catalog, real start paths.
        /// </summary>
        public sealed class OffensiveActions
        {
            private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
            private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
            private const string DaggerGuid = "8a414d957a3ff4a4986d927015eb8733";
            private const string BombGuid = "56d18b8e310b7684ba426e653d32a627";
            private const string SmokeGuid = "6b30ec697296f084ba882dba18790102";
            private static readonly LootId Dagger = PlayerConsumableNetworkController.ThrowingDaggerId;
            private const int ChestSlot = 0;
            private const int GemSlot = 1;
        private const int ElementalSlot = 2;
        private static readonly LootId Fire = new("GEM_FIRE_GEM");

            private NetworkRunner _runner;
            private PlayerAbilityRuntimeSimulationDriver _driver;
            private PlayerLootReceiver _receiver;
            private PlayerCharacter _character;
            private PlayerAbilityRuntimeNetworkController _ability;
            private PlayerConsumableNetworkController _consume;
            private PlayerCombatNetworkController _combat;
            private LootDefinitionCatalog _catalog;
            private readonly List<RaidGemSocketFailure> _results = new();

            [UnitySetUp]
            public IEnumerator SetUp()
            {
                var owner = new GameObject("RaidGemSocketingOffensiveActions");
                _runner = owner.AddComponent<NetworkRunner>();
                PlayModeRunnerComposition.AddLocalInputContext(_runner);
                owner.AddComponent<EntityRegistry>();
                _driver = owner.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
                Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
                Assert.That(RaidTeamId.TryCreate(1, out var firstTeam), Is.True);
                Assert.That(RaidTeamId.TryCreate(2, out var secondTeam), Is.True);
                var host = new ProfileId("socketing-player-1");
                var roster = new[]
                {
                    new RaidLaunchParticipant(host, firstTeam),
                    new RaidLaunchParticipant(new ProfileId("socketing-player-2"), secondTeam)
                };
                Assert.That(RaidLaunchContext.TryCreate(code, host, roster, host, 1, out var launch), Is.True);
                Assert.That(owner.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner, default, default,
                    Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);
                var start = _runner.StartGame(new StartGameArgs
                {
                    GameMode = GameMode.Single,
                    SessionName = $"task-344-t6b-offensive-{Guid.NewGuid():N}",
                    SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                    ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
                });
                while (!start.IsCompleted) yield return null;
                Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

                Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
                Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participantId), Is.True);
                var participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize("socketing-player-1", participantId, attributes,
                        ExperienceCurve.InitialLevel, 0, "socketing-test",
                        preparedAbilities: new PreparedAbilityLoadout(new AbilityId("charge"), default)))
                    .GetComponent<NetworkRaidParticipant>();
                NetworkObject avatar = _runner.Spawn(Load(PlayerGuid), Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                    onBeforeSpawned: (_, instance) =>
                    {
                        instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object);
                        var runtime = instance.GetComponent<PlayerAbilityRuntimeNetworkController>();
                        SetField(runtime, "_playerCharacter", instance.GetComponent<PlayerCharacter>());
                        SetField(runtime, "_staminaController", instance.GetComponent<PlayerStaminaNetworkController>());
                        SetField(instance.GetComponent<PlayerStaminaNetworkController>(), "_regenerationPerSecond", 0f);
                        var abilities = (AbilityDefinitionCatalog)typeof(PlayerAbilityRuntimeNetworkController)
                            .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(runtime);
                        Assert.That(abilities.TryGet(new AbilityId("charge"), out var definition), Is.True);
                        var behaviour = instance.GetComponent<ChargeAbilityBehaviour>();
                        typeof(AbilityExecutionBehaviour).GetField("_definition", BindingFlags.Instance | BindingFlags.NonPublic)
                            .SetValue(behaviour, definition);
                        SetField(behaviour, "_distance", 1f);
                        SetField(behaviour, "_speed", 20f);
                        SetField(behaviour, "_damage", 0f);
                        SetField(behaviour, "_targetLayerMask", (LayerMask)LayerMask.GetMask("Character"));
                        SetField(runtime, "_executionBehaviours", new AbilityExecutionBehaviour[] { behaviour });
                    });
                ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
                Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
                _receiver = avatar.GetComponent<PlayerLootReceiver>();
                _character = avatar.GetComponent<PlayerCharacter>();
                _ability = avatar.GetComponent<PlayerAbilityRuntimeNetworkController>();
                _consume = avatar.GetComponent<PlayerConsumableNetworkController>();
                _combat = avatar.GetComponent<PlayerCombatNetworkController>();
                _catalog = _receiver.LootCatalog;
                _consume.ConfigureThrowables(new NetworkPrefabRef(DaggerGuid), new NetworkPrefabRef(BombGuid),
                    new NetworkPrefabRef(SmokeGuid));
                float deadline = Time.realtimeSinceStartup + 8f;
                while (!_ability.IsInitialized && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(_ability.IsInitialized, Is.True, "the ability runtime never initialized");

                // Backpack: a Chest with two empty sockets (slot 0), one gem (slot 1) and one throwing dagger.
                Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 2, out GemSocketSet sockets, out string error), Is.True, error);
                var loadout = new List<LootEntry>
                {
                    new(new LootId("heavy_armor_breastplate"), 1, null, true, sockets, 0),
                    new(new LootId("GEM_FORTITUDE_FRAGMENT"), 1),
                    new(Dagger, 1)
                };
                yield return InSimulation(() => Assert.That(_receiver.TryInitializeRaidLoadout(loadout, participantId, out string e),
                    Is.True, e));
                _results.Clear();
                _receiver.GemSocketResolved += _results.Add;
            }

            [UnityTearDown]
            public IEnumerator TearDown()
            {
                SmokeZoneRegistry.Clear();
                if (_runner == null) yield break;
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
                UnityEngine.Object.Destroy(_runner.gameObject);
            }

            [UnityTest]
            public IEnumerator Request_WithNoOffensiveActionYet_IsAccepted()
            {
                // Control: the fixture itself must not be what blocks the install.
                Assert.That(_combat.LastOffensiveActionTick, Is.EqualTo(-1));

                yield return Request();

                Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.None }), Describe());
            }

            [UnityTest]
            public IEnumerator Request_RightAfterAnAbilityEnds_IsRejectedInCombat()
            {
                yield return InSimulation(() => Assert.That(_ability.SandboxCast(UniversalAbilitySlot.Slot1),
                    Is.EqualTo(AbilityActivationFailure.None)));
                float deadline = Time.realtimeSinceStartup + 8f;
                while (_ability.HasActiveExecution && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(_ability.HasActiveExecution, Is.False, "the charge did not finish");
                Assert.That(_combat.LastOffensiveActionTick, Is.GreaterThan(0), "the ability use is an offensive action");

                yield return Request();

                Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.InCombat }), Describe());
                Assert.That(Slot(GemSlot).Quantity, Is.EqualTo(1), "the gem is untouched");
            }

            [UnityTest]
            public IEnumerator Request_RightAfterAThrownConsumable_IsRejectedInCombat()
            {
                Assert.That(_consume.TryRequestConsume(Dagger, new Vector2(3f, 0f)), Is.True);
                float deadline = Time.realtimeSinceStartup + 8f;
                while (_receiver.GetLootAmount(Dagger) > 0 && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(_receiver.GetLootAmount(Dagger), Is.Zero, "the throw was accepted and paid");
                Assert.That(_combat.LastOffensiveActionTick, Is.GreaterThan(0), "a thrown consumable is an offensive action");

                yield return Request();

                Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.InCombat }), Describe());
                Assert.That(Slot(GemSlot).Quantity, Is.EqualTo(1), "the gem is untouched");
            }

            [UnityTest]
            public IEnumerator LastOffensiveActionTick_SurvivesCopyStateFrom()
            {
                yield return InSimulation(() => Assert.That(_ability.SandboxCast(UniversalAbilitySlot.Slot1),
                    Is.EqualTo(AbilityActivationFailure.None)));
                float deadline = Time.realtimeSinceStartup + 8f;
                while (_ability.HasActiveExecution && Time.realtimeSinceStartup < deadline) yield return null;
                int recorded = _combat.LastOffensiveActionTick;
                Assert.That(recorded, Is.GreaterThan(0));
                NetworkObject other = _runner.Spawn(Load(PlayerGuid), Vector3.right * 4f, Quaternion.identity, (PlayerRef?)null);
                var restored = other.GetComponent<PlayerCombatNetworkController>();
                Assert.That(restored.LastOffensiveActionTick, Is.EqualTo(-1), "control: a fresh avatar never acted");

                yield return InSimulation(() => restored.CopyStateFrom(_combat));

                Assert.That(restored.LastOffensiveActionTick, Is.EqualTo(recorded));
            }

            private IEnumerator Request()
            {
                Assert.That(_receiver.TryGetInventorySlot(ChestSlot, out LootInventorySlot chest), Is.True);
                Assert.That(_receiver.TryGetInventorySlot(GemSlot, out LootInventorySlot gem), Is.True);
                Assert.That(_receiver.TryGetInventorySlotRecord(ChestSlot, out EquipmentUnitNetworkData record), Is.True);
                var request = new RaidGemSocketRequest(GemSlot, ChestSlot, gem.CatalogIndex, chest.CatalogIndex, record);
                Assert.That(_receiver.TryRequestSocketGem(request), Is.True);
                float deadline = Time.realtimeSinceStartup + 5f;
                while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(_results, Is.Not.Empty, "State Authority never answered the request");
            }

            private string Describe() =>
                $"[tick {_runner.Tick.Raw}, rate {_runner.TickRate}, offensive {_combat.LastOffensiveActionTick}, " +
                $"damage+1 {_character.LastDamageTickPlusOne}]";

            private LootInventorySlot Slot(int index)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                return slot;
            }

            private IEnumerator InSimulation(Action operation)
            {
                int previous = _driver.CompletionSequence;
                _driver.RequestOperation(operation);
                float deadline = Time.realtimeSinceStartup + 8f;
                while (_driver.CompletionSequence == previous && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(_driver.CompletionSequence, Is.Not.EqualTo(previous), "the simulation never ran the operation");
            }

            private NetworkObject Load(string guid) =>
                _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);
        }

        private sealed class MoveInputDriver : NetworkRunnerCallbacksAdapter
        {
            public bool MoveRight { get; set; }

            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                PlayerNetworkInput playerInput = default;
                playerInput.MoveDirection = MoveRight ? Vector2.right : Vector2.zero;
                input.Set(playerInput);
            }
        }
    }
}
#endif

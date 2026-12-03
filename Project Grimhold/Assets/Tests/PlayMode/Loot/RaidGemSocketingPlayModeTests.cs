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
            SetField(_catalog, "_definitions", new List<LootDefinition> { Clone(source, Chest), Clone(source, Ruby) });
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
            var loadout = new List<LootEntry> { new(Chest, 1, null, true, sockets, 0), new(Ruby, 1) };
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
            Assert.That(session.Message, Is.EqualTo("El daño canceló el engarce"));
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
            Assert.That(session.Message, Is.EqualTo("Gema engarzada"));
            Assert.That(Slot(GemSlot).IsEmpty, Is.True);
        }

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

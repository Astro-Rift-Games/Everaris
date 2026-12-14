#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using Fusion.Sockets;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Scenario
{
    /// <summary>
    /// Authoritative Host + Fusion simulation tests for US-97 / TASK-372 (Doc 21 §5.3-5.6 &amp; §12, Doc 17 §7.3):
    /// - Instant clamped restoration (+40 on 80/100 -> 100/100), shared recharge, reuse after expiry, no passive regen
    /// - Rejection when Mana is already full without consuming fountain charge
    /// - Interruption on damage and movement without restoring Mana or starting recharge
    /// - Simultaneous requests from two avatars produce one use and shared recharge
    /// - Mutual combat exclusivity &amp; HUD/candidate prompt integration
    /// - Host Migration state copy: preserves active recharge timer, discards inherited in-flight channel
    /// </summary>
    public sealed class ManaFountainPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string FountainPrefabGuid = "b52e8ccc5bfb6fb43bb73320487dd886";

        private sealed class FountainInputDriver : MonoBehaviour, INetworkRunnerCallbacks
        {
            public PlayerRef ControllerPlayer;
            public NetworkButtons Buttons;
            public Vector2 MoveDirection;
            public Vector2 AimWorldPosition = Vector2.right * 5f;

            public void OnInput(NetworkRunner runner, NetworkInput input)
            {
                if (runner.LocalPlayer != ControllerPlayer)
                {
                    return;
                }

                input.Set(new PlayerNetworkInput
                {
                    MoveDirection = MoveDirection,
                    AimWorldPosition = AimWorldPosition,
                    Buttons = Buttons
                });
            }

            public void OnPlayerJoined(NetworkRunner runner, PlayerRef player) { }
            public void OnPlayerLeft(NetworkRunner runner, PlayerRef player) { }
            public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
            public void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason) { }
            public void OnConnectedToServer(NetworkRunner runner) { }
            public void OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason) { }
            public void OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token) { }
            public void OnConnectFailed(NetworkRunner runner, NetAddress remoteAddress, NetConnectFailedReason reason) { }
            public void OnUserSimulationMessage(NetworkRunner runner, SimulationMessagePtr message) { }
            public void OnSessionListUpdated(NetworkRunner runner, List<SessionInfo> sessionList) { }
            public void OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data) { }
            public void OnHostMigration(NetworkRunner runner, HostMigrationToken hostMigrationToken) { }
            public void OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ReadOnlySpan<byte> data) { }
            public void OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress) { }
            public void OnSceneLoadDone(NetworkRunner runner) { }
            public void OnSceneLoadStart(NetworkRunner runner) { }
            public void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
            public void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
        }

        private NetworkRunner _runner;
        private PlayerEquipmentSimulationDriver _equipDriver;
        private ExtractionProgressSimulationDriver _simDriver;
        private FountainInputDriver _inputDriver;
        private LootDefinitionCatalog _catalog;
        private LootDefinition _sword;
        private LootDefinition _shield;
        private LootDefinition _potion;
        private PlayerCharacter _character;
        private PlayerManaNetworkController _mana;
        private PlayerInteractionNetworkController _interaction;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private PlayerLootReceiver _receiver;
        private PlayerCombatNetworkController _combat;
        private PlayerShieldDefenseNetworkController _defense;
        private PlayerMovementNetworkController _movement;
        private PlayerConsumableNetworkController _consumable;
        private bool _previousIgnoreFailingMessages;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            LogAssert.ignoreFailingMessages = _previousIgnoreFailingMessages;
        }

        [SetUp]
        public void SetUp()
        {
            LogAssert.ignoreFailingMessages = true;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = true;
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted)
                {
                    yield return null;
                }
            }

            if (_runner != null)
            {
                Object.DestroyImmediate(_runner.gameObject);
            }

            EquipmentTestContent.Cleanup();
            yield return new WaitForSecondsRealtime(0.15f);
        }

        [UnityTest]
        public IEnumerator CompletedUse_RestoresClampedMana_StartsSharedRecharge_AndAllowsReuseAfterExpiry()
        {
            yield return StartRaidPlayer();
            NetworkManaFountain fountain = SpawnFountain(Vector3.right * 0.8f, restoreAmount: 40f, channelSeconds: 0.2f, rechargeSeconds: 0.35f);
            Assert.That(fountain.IsAvailable, Is.True);
            Assert.That(fountain.PromptText, Is.EqualTo("Fuente de maná"));

            // 80 / 100 + 40 -> 100 / 100 (excess lost)
            yield return SpendMana(20f);
            Assert.That(_mana.CurrentMana, Is.EqualTo(80f).Within(0.01f));

            // No passive regeneration before interacting
            yield return new WaitForSecondsRealtime(0.2f);
            Assert.That(_mana.CurrentMana, Is.EqualTo(80f).Within(0.01f));

            yield return PressInteract();
            yield return WaitUntil(() => fountain.IsInUse && _interaction.IsChannelingManaFountain, "Fountain channel did not start.");
            Assert.That(fountain.PromptText, Is.EqualTo("Fuente en uso"));

            yield return WaitUntil(() => fountain.UseSequence == 1 && !fountain.IsInUse, "Fountain channel did not complete.");
            Assert.That(_mana.CurrentMana, Is.EqualTo(100f).Within(0.01f));
            Assert.That((bool)_interaction.IsChannelingManaFountain, Is.False);
            Assert.That(fountain.IsRecharging, Is.True);
            Assert.That(fountain.CurrentState, Is.EqualTo(ManaFountainState.Recharging));
            Assert.That(fountain.PromptText, Does.StartWith("Fuente recargando"));

            // Blocked while recharging
            yield return SpendMana(50f);
            InteractionResult rejectedDuringRecharge = default;
            yield return InSimulation(() =>
                rejectedDuringRecharge = fountain.Interact(new InteractionRequest(_character.Id, fountain.Id, _runner.Tick)));
            Assert.That(rejectedDuringRecharge.Success, Is.False);
            Assert.That(rejectedDuringRecharge.FailureReason, Is.EqualTo(InteractionFailureReason.ManaFountainRecharging));
            Assert.That(_mana.CurrentMana, Is.EqualTo(50f).Within(0.01f));

            // Wait for recharge expiry -> reusable again
            yield return WaitUntil(() => !fountain.IsRecharging && fountain.IsAvailable, "Fountain did not finish recharging.");
            yield return SpendMana(20f); // now 30 / 100

            yield return PressInteract();
            yield return WaitUntil(() => fountain.UseSequence == 2 && !fountain.IsInUse, "Second fountain use did not complete.");
            Assert.That(_mana.CurrentMana, Is.EqualTo(70f).Within(0.01f));
        }

        [UnityTest]
        public IEnumerator FullMana_IsRejectedWithoutStartingChannelOrRecharge()
        {
            yield return StartRaidPlayer();
            NetworkManaFountain fountain = SpawnFountain(Vector3.right * 0.8f, 40f, 0.25f, 10f);
            Assert.That(_mana.CurrentMana, Is.EqualTo(100f).Within(0.01f));

            InteractionResult result = default;
            yield return InSimulation(() =>
                result = fountain.Interact(new InteractionRequest(_character.Id, fountain.Id, _runner.Tick)));

            Assert.That(result.Success, Is.False);
            Assert.That(result.FailureReason, Is.EqualTo(InteractionFailureReason.ManaAlreadyFull));
            Assert.That(fountain.IsInUse, Is.False);
            Assert.That(fountain.IsRecharging, Is.False);
            Assert.That(fountain.UseSequence, Is.Zero);
            Assert.That((bool)_interaction.IsChannelingManaFountain, Is.False);
        }

        [UnityTest]
        public IEnumerator InterruptedChannel_DamageAndMovementCancelWithoutRestoringManaOrRecharging()
        {
            yield return StartRaidPlayer();
            NetworkManaFountain fountain = SpawnFountain(Vector3.right * 0.8f, 40f, 0.35f, 10f);
            yield return SpendMana(60f); // 40 / 100

            // 1. Damage interrupts channel without restoring or recharging
            yield return PressInteract();
            yield return WaitUntil(() => fountain.IsInUse && _interaction.IsChannelingManaFountain, "Channel did not start before damage.");

            DamageResult hit = default;
            yield return InSimulation(() =>
                hit = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, 10f, DamageType.Physical, Vector2.left, Vector3.zero, _runner.Tick)));
            Assert.That(hit.IsApplied, Is.True);

            yield return WaitUntil(() => !fountain.IsInUse && !_interaction.IsChannelingManaFountain, "Damage did not cancel fountain channel.");
            Assert.That(_mana.CurrentMana, Is.EqualTo(40f).Within(0.01f));
            Assert.That(fountain.IsRecharging, Is.False);
            Assert.That(fountain.UseSequence, Is.Zero);

            // 2. Movement interrupts channel without restoring or recharging
            yield return PressInteract();
            yield return WaitUntil(() => fountain.IsInUse && _interaction.IsChannelingManaFountain, "Channel did not start before move.");

            _inputDriver.MoveDirection = Vector2.left;
            yield return WaitUntil(() => !fountain.IsInUse && !_interaction.IsChannelingManaFountain, "Movement did not cancel fountain channel.");
            _inputDriver.MoveDirection = Vector2.zero;

            Assert.That(_mana.CurrentMana, Is.EqualTo(40f).Within(0.01f));
            Assert.That(fountain.IsRecharging, Is.False);
            Assert.That(fountain.UseSequence, Is.Zero);
        }

        [UnityTest]
        public IEnumerator SimultaneousInteractions_FromTwoPlayers_ProduceSingleUseAndSharedRecharge()
        {
            yield return StartRaidPlayer();
            NetworkManaFountain fountain = SpawnFountain(Vector3.right * 0.8f, 40f, 0.2f, 5f);

            NetworkObject p2Participant = SpawnParticipant(participantIndex: 2);
            NetworkObject p2Obj = _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                Vector3.right * 1.4f,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(p2Participant));
            Assert.That(p2Participant.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(p2Obj), Is.True);
            PlayerCharacter p2Char = p2Obj.GetComponent<PlayerCharacter>();
            PlayerManaNetworkController p2Mana = p2Obj.GetComponent<PlayerManaNetworkController>();
            yield return WaitUntil(() => p2Mana.IsInitialized, "Second player Mana did not initialize.");

            yield return InSimulation(() =>
            {
                Assert.That(_mana.TrySpend(50f), Is.True);
                Assert.That(p2Mana.TrySpend(50f), Is.True);
            });

            InteractionResult r1 = default;
            InteractionResult r2 = default;
            yield return InSimulation(() =>
            {
                r1 = fountain.Interact(new InteractionRequest(_character.Id, fountain.Id, _runner.Tick));
                r2 = fountain.Interact(new InteractionRequest(p2Char.Id, fountain.Id, _runner.Tick));
            });

            Assert.That(r1.Success, Is.True);
            Assert.That(r1.FailureReason, Is.EqualTo(InteractionFailureReason.ManaFountainStarted));
            Assert.That(r2.Success, Is.False);
            Assert.That(r2.FailureReason, Is.EqualTo(InteractionFailureReason.ManaFountainInUse));

            yield return WaitUntil(() => fountain.UseSequence == 1 && !fountain.IsInUse, "First player channel did not complete.");
            Assert.That(_mana.CurrentMana, Is.EqualTo(90f).Within(0.01f));
            Assert.That(p2Mana.CurrentMana, Is.EqualTo(50f).Within(0.01f));
            Assert.That(fountain.IsRecharging, Is.True);

            InteractionResult r2AfterUse = default;
            yield return InSimulation(() =>
                r2AfterUse = fountain.Interact(new InteractionRequest(p2Char.Id, fountain.Id, _runner.Tick)));
            Assert.That(r2AfterUse.Success, Is.False);
            Assert.That(r2AfterUse.FailureReason, Is.EqualTo(InteractionFailureReason.ManaFountainRecharging));
        }

        [UnityTest]
        public IEnumerator CombatExclusivity_ChannelBlocksCombatActionsAndDefenseBlocksStart()
        {
            yield return StartRaidPlayer();
            yield return EquipSwordAndShield();
            NetworkManaFountain fountain = SpawnFountain(Vector3.right * 0.8f, 40f, 0.5f, 5f);
            yield return SpendMana(50f);

            // Start channel -> combat actions rejected while channeling
            yield return PressInteract();
            yield return WaitUntil(() => fountain.IsInUse && _interaction.IsChannelingManaFountain, "Channel did not start.");

            _inputDriver.Buttons.Set(PlayerInputButton.PrimaryAttack, true);
            _inputDriver.Buttons.Set(PlayerInputButton.SecondaryAction, true);
            _inputDriver.Buttons.Set(PlayerInputButton.Sprint, true);
            yield return WaitTicks(4);

            Assert.That(_combat.IsExecutingWeaponAttack, Is.False, "Attack must be blocked while channeling fountain.");
            Assert.That(_combat.IsOffensiveStartRequested(_inputDriver.Buttons), Is.False);
            Assert.That((bool)_defense.IsDefending, Is.False, "Shield defense must be blocked while channeling fountain.");
            Assert.That((bool)_movement.IsSprinting, Is.False, "Sprint must be blocked while channeling fountain.");
            Assert.That(_consumable.TryRequestConsume(_potion.LootId), Is.False, "Consumable must be blocked while channeling fountain.");

            _inputDriver.Buttons = default;

            // Cancel by movement, then raise shield and confirm defending blocks starting the fountain
            _inputDriver.MoveDirection = Vector2.left;
            yield return WaitUntil(() => !fountain.IsInUse, "Channel did not cancel on move.");
            _inputDriver.MoveDirection = Vector2.zero;

            _inputDriver.Buttons.Set(PlayerInputButton.SecondaryAction, true);
            yield return WaitUntil(() => _defense.IsDefending, "Shield did not raise.");

            InteractionResult blockedWhileDefending = default;
            yield return InSimulation(() =>
                blockedWhileDefending = fountain.Interact(new InteractionRequest(_character.Id, fountain.Id, _runner.Tick)));
            Assert.That(blockedWhileDefending.Success, Is.False);
            Assert.That(blockedWhileDefending.FailureReason, Is.EqualTo(InteractionFailureReason.InteractorUnavailable));
            Assert.That(fountain.IsInUse, Is.False);
        }

        [UnityTest]
        public IEnumerator StateCopy_PreservesActiveRechargeTimer_AndDiscardsInheritedInFlightChannel()
        {
            yield return StartRaidPlayer();
            NetworkManaFountain rechargingSource = SpawnFountain(Vector3.right * 0.8f, 40f, 0.15f, 0.5f);
            yield return SpendMana(50f);

            yield return PressInteract();
            yield return WaitUntil(() => rechargingSource.UseSequence == 1 && rechargingSource.IsRecharging,
                "Source fountain did not enter recharge.");

            NetworkManaFountain restoredRecharge = SpawnFountain(Vector3.up * 5f, 40f, 0.15f, 0.5f);
            Assert.That(restoredRecharge.IsRecharging, Is.False);

            yield return InSimulation(() => restoredRecharge.CopyStateFrom(rechargingSource));
            Assert.That(restoredRecharge.IsRecharging, Is.True, "Host Migration copy must preserve active recharge timer.");
            Assert.That(restoredRecharge.UseSequence, Is.EqualTo(1));
            Assert.That(restoredRecharge.RechargeRemainingSeconds, Is.GreaterThan(0.05f));

            yield return WaitUntil(() => !restoredRecharge.IsRecharging && restoredRecharge.IsAvailable,
                "Copied recharge timer never expired.");

            // Now copy an in-flight channel -> must discard cleanly on first forward tick
            NetworkManaFountain inFlightSource = SpawnFountain(Vector3.right * 0.8f, 40f, 3f, 5f);
            yield return InSimulation(() =>
                Assert.That(inFlightSource.Interact(new InteractionRequest(_character.Id, inFlightSource.Id, _runner.Tick)).Success, Is.True));
            Assert.That(inFlightSource.IsInUse, Is.True);

            NetworkManaFountain restoredInFlight = SpawnFountain(Vector3.up * 8f, 40f, 3f, 5f);
            bool wasInUseAtCopy = false;
            yield return InSimulation(() =>
            {
                restoredInFlight.CopyStateFrom(inFlightSource);
                wasInUseAtCopy = restoredInFlight.IsInUse;
            });
            Assert.That(wasInUseAtCopy, Is.True);

            yield return WaitUntil(() => !restoredInFlight.IsInUse, "Inherited in-flight channel was not discarded on forward tick.");
            Assert.That(restoredInFlight.IsRecharging, Is.False);
            Assert.That(restoredInFlight.UseSequence, Is.Zero);
            Assert.That(_mana.CurrentMana, Is.EqualTo(90f).Within(0.01f));
        }

        // ---- helpers ----

        private IEnumerator StartRaidPlayer()
        {
            var runnerObject = new GameObject("ManaFountainTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            _equipDriver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _simDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            _inputDriver = runnerObject.AddComponent<FountainInputDriver>();
            _runner.ProvideInput = true;
            _runner.AddCallbacks(_inputDriver);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"us97-mana-fountain-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            _inputDriver.ControllerPlayer = _runner.LocalPlayer;

            NetworkObject participant = SpawnParticipant(participantIndex: 1);
            NetworkObject playerObj = _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));
            Assert.That(participant.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(playerObj), Is.True);

            _character = playerObj.GetComponent<PlayerCharacter>();
            _mana = playerObj.GetComponent<PlayerManaNetworkController>();
            _interaction = playerObj.GetComponent<PlayerInteractionNetworkController>();
            _equipment = playerObj.GetComponent<PlayerWeaponEquipmentNetworkController>();
            _receiver = playerObj.GetComponent<PlayerLootReceiver>();
            _combat = playerObj.GetComponent<PlayerCombatNetworkController>();
            _defense = playerObj.GetComponent<PlayerShieldDefenseNetworkController>();
            _movement = playerObj.GetComponent<PlayerMovementNetworkController>();
            _consumable = playerObj.GetComponent<PlayerConsumableNetworkController>();

            LootDefinitionCatalog baseCatalog = _receiver.LootCatalog;
            _sword = LoadDefinition("ArmingSword");
            _shield = LoadDefinition("Shield");
            _potion = LoadDefinition("CON_HEALTH_POTION");
            _catalog = EquipmentTestContent.CreateCatalog(_sword, _shield, _potion);
            SetField(_equipment, "_lootCatalog", _catalog);
            SetField(_receiver, "_lootCatalog", _catalog);

            yield return WaitUntil(() => _mana.IsInitialized, "Mana controller did not initialize.");
        }

        private NetworkObject SpawnParticipant(int participantIndex)
        {
            Assert.That(CharacterAttributeState.TryCreate(5, 5, 5, 5, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            RaidParticipantId.TryCreate(participantIndex, out RaidParticipantId id);
            return _runner.Spawn(
                LoadPrefab(ParticipantPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    $"us97-test-{participantIndex}", id, attributes, ExperienceCurve.InitialLevel, 0, "us97-gen"));
        }

        private NetworkManaFountain SpawnFountain(Vector3 position, float restoreAmount, float channelSeconds, float rechargeSeconds)
        {
            NetworkObject obj = _runner.Spawn(
                LoadPrefab(FountainPrefabGuid),
                position,
                Quaternion.identity);
            NetworkManaFountain fountain = obj.GetComponent<NetworkManaFountain>();
            Assert.That(fountain, Is.Not.Null);
            fountain.ConfigureForTest(restoreAmount, channelSeconds, rechargeSeconds);
            return fountain;
        }

        private IEnumerator EquipSwordAndShield()
        {
            int previous = _equipDriver.CompletionSequence;
            _equipDriver.RequestForceSyncLoadout(_receiver, new[] { new LootEntry(_sword.LootId, 1), new LootEntry(_shield.LootId, 1) });
            yield return WaitUntil(() => _equipDriver.CompletionSequence != previous, "Loadout sync did not complete.");

            yield return Equip(_sword, EquipmentSlot.WeaponSetAMainHand);
            yield return Equip(_shield, EquipmentSlot.WeaponSetAOffHand);
        }

        private IEnumerator Equip(LootDefinition def, EquipmentSlot slot)
        {
            EquipmentOperationResult result = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult r) => result = r;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(_equipment.TryRequestEquip(def.LootId, slot), Is.True);
                yield return WaitUntil(() => result != EquipmentOperationResult.None, $"Equip {def.Id} did not resolve.");
                Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }
        }

        private IEnumerator SpendMana(float amount)
        {
            yield return InSimulation(() => Assert.That(_mana.TrySpend(amount), Is.True));
        }

        private IEnumerator PressInteract()
        {
            _inputDriver.Buttons.Set(PlayerInputButton.Interact, true);
            yield return WaitTicks(3);
            _inputDriver.Buttons.Set(PlayerInputButton.Interact, false);
        }

        private IEnumerator InSimulation(Action action)
        {
            _simDriver.ClearException();
            _simDriver.PendingAction = _ => action();
            yield return WaitUntil(() => _simDriver.PendingAction == null, "Simulation action did not execute.");
            Assert.That(_simDriver.LastException, Is.Null, _simDriver.LastException?.ToString());
        }

        private NetworkObject LoadPrefab(string prefabGuid)
        {
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid));
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, prefabGuid);
            return prefab;
        }

        private static LootDefinition LoadDefinition(string name)
        {
            LootDefinition def = AssetDatabase.LoadAssetAtPath<LootDefinition>($"Assets/Scriptable Objects/Loot/Definitions/{name}.asset");
            Assert.That(def, Is.Not.Null, name);
            return def;
        }

        private static void SetField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }

        private static IEnumerator WaitTicks(int count)
        {
            for (int i = 0; i < count; i++) yield return null;
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            float deadline = Time.realtimeSinceStartup + 6f;
            while (!predicate() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }
    }
}
#endif

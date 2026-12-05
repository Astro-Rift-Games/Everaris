#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    /// <summary>
    /// TASK-350 S1 end to end in the Raid (Doc 25 section 4): a container whose roll yields a gem holds it as a plain single-unit
    /// loot id, the player loots it into the backpack with the existing transfer, and the existing Raid socketing installs it. The
    /// Raid format is unchanged: no identity, Origin or secondary effect crosses it (the backend assigns them at extraction).
    /// </summary>
    public sealed class GemLootContainerPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ContainerPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private const int ChestSlot = 0;

        // A profile that always yields a conventional gem, so the roll does not depend on the production rates.
        private static readonly GemLootProfileValues Certain = new(10_000, 10_000, 0, 0);

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private MoveInputDriver _input;
        private NetworkObject _playerPrefab;
        private NetworkObject _containerPrefab;
        private PlayerLootReceiver _receiver;
        private LootDefinitionCatalog _catalog;
        private readonly List<UnityEngine.Object> _ownedAssets = new();
        private readonly List<RaidGemSocketFailure> _results = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(GemLootContainerPlayModeTests));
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
                SessionName = $"task-350-gem-loot-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            _playerPrefab = Load(PlayerPrefabGuid);
            _containerPrefab = Load(ContainerPrefabGuid);
            _catalog = _playerPrefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            NetworkObject avatar = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer);
            _receiver = avatar.GetComponent<PlayerLootReceiver>();
            yield return null;
            Assert.That(_receiver.HasStateAuthority, Is.True);

            // Backpack: one Chest with two empty sockets in slot 0; the gem will arrive from the container.
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 2, out GemSocketSet sockets, out string error), Is.True, error);
            var loadout = new List<LootEntry> { new(Chest, 1, null, true, sockets, 0) };
            yield return Execute(() => Assert.That(_receiver.TryInitializeRaidLoadout(loadout, Participant(1), out string e), Is.True, e));
            _results.Clear();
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
        public IEnumerator ContainerWhoseRollYieldsAGem_HoldsExactlyOnePlainGemUnit()
        {
            NetworkLootContainer container = SpawnGemContainer(seed: 144);

            yield return Execute(() => Assert.That(container.TryResolveRandomContent(out string error), Is.True, error));

            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.Resolved));
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> content), Is.True);
            LootEntry[] gems = content.Where(IsGem).ToArray();
            Assert.That(gems, Has.Length.EqualTo(1));
            Assert.That(gems[0].Amount, Is.EqualTo(1));
            Assert.That(gems[0].IsEquipmentUnit, Is.False, "a loose gem is not an equipment unit in the Raid");
            Assert.That(_catalog.TryGet(gems[0].LootId.Value, out LootDefinition definition), Is.True);
            Assert.That(definition.GemDefinition, Is.Not.Null);
            Assert.That(content.Count, Is.LessThanOrEqualTo(container.SlotCapacity));
        }

        [UnityTest]
        public IEnumerator TheRolledGem_IsLootedIntoTheBackpack_AndInstalledWithTheExistingRaidSocketing()
        {
            // The chest takes every conventional gem except Rapidez (offensive); the rule is the source of the type for the seed.
            ulong seed = FindSeedWithADefensiveOrUtilityGem();
            NetworkLootContainer container = SpawnGemContainer(seed);
            yield return Execute(() => Assert.That(container.TryResolveRandomContent(out string error), Is.True, error));
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> content), Is.True);
            LootId gem = content.Single(IsGem).LootId;

            LootTransferResult transfer = default;
            yield return Execute(() => transfer = LootTransferTransaction.Execute(
                container, _receiver, new LootTransferRequest(container.Id, _receiver.Id, gem, 1, _runner.Tick)));
            Assert.That(transfer.FailureReason, Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(_receiver.GetLootAmount(gem), Is.EqualTo(1), "the gem is in the backpack");
            Assert.That(container.GetLootAmount(gem), Is.Zero, "and left the container");

            int gemSlot = FindSlot(gem);
            Assert.That(_receiver.TryGetInventorySlotRecord(ChestSlot, out EquipmentUnitNetworkData record), Is.True);
            var request = new RaidGemSocketRequest(gemSlot, ChestSlot, Index(gem), Index(Chest), record);
            Assert.That(_receiver.TryRequestSocketGem(request), Is.True);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (_results.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;

            Assert.That(_results, Is.EqualTo(new[] { RaidGemSocketFailure.None }));
            Assert.That(_receiver.GetLootAmount(gem), Is.Zero, "the installed gem left the backpack slot");
            Assert.That(_receiver.TryGetInventorySlotRecord(ChestSlot, out record), Is.True);
            Assert.That(record.TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets, out _, out string error),
                Is.True, error);
            sockets.TryGetSocket(0, out WeaponGemSocket first);
            Assert.That(first.GemLootId, Is.EqualTo(gem), "the rolled gem sits in the lowest empty socket");
        }

        private ulong FindSeedWithADefensiveOrUtilityGem()
        {
            for (ulong seed = 1; seed < 1_000; seed++)
            {
                var random = new LootContainerContentRoller.DeterministicRandom(seed ^ LootContainerContentRoller.GemLootSalt);
                if (GemLootRules.TryRoll(Certain, ref random, out GemLootDrop drop) && drop.Type != GemType.Swiftness) return seed;
            }

            Assert.Fail("no seed found");
            return 0;
        }

        private NetworkLootContainer SpawnGemContainer(ulong seed)
        {
            GemLootSourceProfile profile = ScriptableObject.CreateInstance<GemLootSourceProfile>();
            _ownedAssets.Add(profile);
            SetField(profile, "_gemChanceBasisPoints", Certain.ChanceBasisPoints);
            SetField(profile, "_conventionalBasisPoints", Certain.ConventionalBasisPoints);
            SetField(profile, "_elementalBasisPoints", Certain.ElementalBasisPoints);
            SetField(profile, "_specialBasisPoints", Certain.SpecialBasisPoints);
            NetworkObject spawned = _runner.Spawn(_containerPrefab, Vector3.right * 2f, Quaternion.identity,
                onBeforeSpawned: (runner, instance) =>
                {
                    // Only the spawned clone changes: the production prefab keeps its own profile.
                    SetField(instance.GetComponent<LootContainerRandomContentConfig>(), "_gemProfile", profile);
                    Assert.That(instance.GetComponent<NetworkLootContainer>().TrySetRandomGenerationOverride(runner, instance, seed, 0), Is.True);
                });
            Assert.That(spawned, Is.Not.Null);
            return spawned.GetComponent<NetworkLootContainer>();
        }

        private static bool IsGem(LootEntry entry) => entry.LootId.Value.StartsWith("GEM_", StringComparison.Ordinal);

        private int FindSlot(LootId id)
        {
            int index = Index(id);
            for (int slot = 0; slot < 64; slot++)
            {
                if (_receiver.TryGetInventorySlot(slot, out LootInventorySlot candidate) && !candidate.IsEmpty &&
                    candidate.CatalogIndex == index) return slot;
            }

            Assert.Fail($"{id.Value} is in no backpack slot");
            return -1;
        }

        private int Index(LootId id)
        {
            Assert.That(_catalog.TryGetIndex(id, out int index), Is.True, id.Value);
            return index;
        }

        private NetworkObject Load(string guid)
        {
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(id.IsValid, Is.True, guid);
            return _runner.Config.PrefabTable.Load(id, true);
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
            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                PlayerNetworkInput playerInput = default;
                playerInput.MoveDirection = Vector2.zero;
                input.Set(playerInput);
            }
        }
    }
}
#endif

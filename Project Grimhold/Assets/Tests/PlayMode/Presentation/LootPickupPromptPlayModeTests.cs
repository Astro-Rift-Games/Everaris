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

namespace Tests.PlayMode.Presentation
{
    /// <summary>
    /// The local F candidate prompt of a ground pickup shows the item name (plus ` xN` above one) instead of the
    /// default action, against the real player prefab, the real pickup prefab and the real candidate source. A single
    /// runner proves the local presentation only, not a remote client's view.
    /// </summary>
    public sealed class LootPickupPromptPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string LootPickupGuid = "5d26f13a358d7894b9419465e4ba1869";
        private const string BoneName = "Hueso marchito";
        private static readonly LootId Bone = new("RES_WITHERED_BONE");

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private NetworkObject _playerPrefab;
        private NetworkObject _pickupPrefab;
        private LootDefinitionCatalog _catalog;
        private readonly List<UnityEngine.Object> _ownedAssets = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(LootPickupPromptPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"loot-pickup-prompt-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            _playerPrefab = Load(PlayerPrefabGuid);
            _pickupPrefab = Load(LootPickupGuid);
            LootDefinitionCatalog source = _playerPrefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            Assert.That(source.TryGet(Bone.Value, out LootDefinition original), Is.True);
            LootDefinition bone = UnityEngine.Object.Instantiate(original);
            _ownedAssets.Add(bone);
            SetField(bone, "_displayName", BoneName);
            SetField(bone, "_stackMax", 10);
            SetField(bone, "_maxTransportable", 0);
            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _ownedAssets.Add(_catalog);
            SetField(_catalog, "_definitions", new List<LootDefinition> { bone });
            Assert.That(_catalog.TryValidate(out string error), Is.True, error);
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
        public IEnumerator SingleUnitPickup_PromptsTheItemName()
        {
            LocalInteractionCandidateSource candidates = SpawnLocalAvatar().GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(1);

            yield return WaitFor(() => candidates.HasCandidate && candidates.CurrentCandidateObject == pickup.Object,
                "the pickup never became the F candidate");
            Assert.That(candidates.CurrentPromptText, Is.EqualTo(BoneName));
            Assert.That(InteractionPromptText.Format(candidates.CurrentPromptText), Is.EqualTo($"[F] {BoneName}"));
        }

        [UnityTest]
        public IEnumerator StackedPickup_PromptsTheItemNameAndTheQuantity()
        {
            LocalInteractionCandidateSource candidates = SpawnLocalAvatar().GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(3);

            yield return WaitFor(() => candidates.HasCandidate && candidates.CurrentCandidateObject == pickup.Object,
                "the pickup never became the F candidate");
            Assert.That(candidates.CurrentPromptText, Is.EqualTo($"{BoneName} x3"));
            Assert.That(InteractionPromptText.Format(candidates.CurrentPromptText), Is.EqualTo($"[F] {BoneName} x3"));
        }

        [UnityTest]
        public IEnumerator PartialPickup_RefreshesTheQuantityWhileTheSamePickupStaysTheCandidate()
        {
            NetworkObject avatar = SpawnLocalAvatar();
            var candidates = avatar.GetComponent<LocalInteractionCandidateSource>();
            PlayerLootReceiver receiver = avatar.GetComponent<PlayerLootReceiver>();
            yield return LimitToOneSlotHolding(receiver, 7);
            NetworkLootPickup pickup = SpawnPickup(10);

            yield return WaitFor(() => candidates.HasCandidate && candidates.CurrentCandidateObject == pickup.Object,
                "the pickup never became the F candidate");
            yield return WaitFor(() => candidates.CurrentPromptText == $"{BoneName} x10", "the full stack is prompted as 'x10'");

            InteractionResult result = default;
            yield return Execute(() => result = pickup.Interact(new InteractionRequest(receiver.Id, pickup.Id, _runner.Tick)));
            Assert.That(result.Success, Is.True);
            Assert.That(result.IsConsumed, Is.False, "the remainder stays in the world");
            Assert.That(pickup.Amount, Is.EqualTo(7));

            yield return WaitFor(() => candidates.CurrentPromptText == $"{BoneName} x7",
                "the prompt must follow the replicated amount while the candidate stays the same");
            Assert.That(candidates.CurrentCandidateObject, Is.SameAs(pickup.Object));
        }

        // ---- helpers ----------------------------------------------------------------------------------------------------

        private NetworkObject SpawnLocalAvatar()
        {
            return _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) => SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog));
        }

        private NetworkLootPickup SpawnPickup(int amount)
        {
            bool accepted = false;
            NetworkObject instance = _runner.Spawn(_pickupPrefab, new Vector3(0.5f, 0f, 0f), Quaternion.identity,
                onBeforeSpawned: (runner, spawned) =>
                {
                    var pickup = spawned.GetComponent<NetworkLootPickup>();
                    SetField(pickup, "_lootCatalog", _catalog);
                    accepted = pickup.TrySetSpawnContentOverride(runner, spawned, new LootEntry(Bone, amount), true,
                        amount, RaidLootOriginTransfer.Dungeon(amount));
                });
            Assert.That(accepted, Is.True);
            Physics2D.SyncTransforms();
            var result = instance.GetComponent<NetworkLootPickup>();
            Assert.That(result.IsAvailable, Is.True);
            return result;
        }

        private IEnumerator LimitToOneSlotHolding(PlayerLootReceiver receiver, int amount)
        {
            SetField(receiver, "_slotCapacity", 1);
            yield return Execute(() =>
            {
                var request = new LootTransferRequest(new EntityId(int.MaxValue), receiver.Id, Bone, amount, _runner.Tick);
                RaidLootOriginTransfer origin = RaidLootOriginTransfer.Dungeon(amount);
                Assert.That(receiver.ValidateRaidLootOriginReceive(request, origin), Is.EqualTo(LootTransferFailureReason.None));
                receiver.CommitRaidLootReceive(request, origin);
            });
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

        private static IEnumerator WaitFor(Func<bool> condition, string failure, float seconds = 10f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, failure);
        }

        private NetworkObject Load(string guid)
        {
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(id.IsValid, Is.True, guid);
            NetworkObject prefab = _runner.Config.PrefabTable.Load(id, true);
            Assert.That(prefab, Is.Not.Null, guid);
            return prefab;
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

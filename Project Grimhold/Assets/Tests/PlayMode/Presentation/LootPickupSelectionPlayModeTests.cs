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
    /// The ground pickup that is the local F candidate shows its definition's Interactable sprite and reverts to the
    /// world sprite when it stops being the candidate, against the real player prefab, the real pickup prefab and
    /// the real candidate source. A single runner proves the local presentation only, not a remote client's view.
    /// </summary>
    public sealed class LootPickupSelectionPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string LootPickupGuid = "5d26f13a358d7894b9419465e4ba1869";
        private static readonly LootId BoneA = new("RES_WITHERED_BONE");
        private static readonly LootId BoneB = new("RES_WITHERED_BONE_B");
        private static readonly LootId PlainBone = new("RES_PLAIN_BONE");

        private NetworkRunner _runner;
        private NetworkObject _playerPrefab;
        private NetworkObject _pickupPrefab;
        private LootDefinitionCatalog _catalog;
        private Sprite _worldA, _interactableA, _worldB, _interactableB, _worldPlain;
        private readonly List<UnityEngine.Object> _ownedAssets = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(LootPickupSelectionPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"loot-pickup-selection-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            _playerPrefab = Load(PlayerPrefabGuid);
            _pickupPrefab = Load(LootPickupGuid);
            LootDefinitionCatalog source = _playerPrefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            Assert.That(source.TryGet(BoneA.Value, out LootDefinition original), Is.True);

            var texture = new Texture2D(8, 8);
            _ownedAssets.Add(texture);
            _worldA = NewSprite(texture, 0);
            _interactableA = NewSprite(texture, 1);
            _worldB = NewSprite(texture, 2);
            _interactableB = NewSprite(texture, 3);
            _worldPlain = NewSprite(texture, 4);

            LootDefinition a = Clone(original, BoneA.Value, "Hueso A", _worldA, _interactableA);
            LootDefinition b = Clone(original, BoneB.Value, "Hueso B", _worldB, _interactableB);
            LootDefinition plain = Clone(original, PlainBone.Value, "Hueso liso", _worldPlain, null);
            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _ownedAssets.Add(_catalog);
            SetField(_catalog, "_definitions", new List<LootDefinition> { a, b, plain });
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
        public IEnumerator PickupBecomingTheCandidate_ShowsItsInteractableSprite_AndKeepsItAcrossRenders()
        {
            LocalInteractionCandidateSource candidates = SpawnLocalAvatar().GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(BoneA, new Vector3(0.5f, 0f, 0f));

            yield return WaitForCandidate(candidates, pickup);
            yield return WaitFor(() => WorldSpriteOf(pickup) == _interactableA, "the candidate never showed its Interactable sprite");

            // The pickup re-resolves its sprite on every Render; the swap must survive those refreshes.
            for (int i = 0; i < 20; i++) yield return null;
            Assert.That(candidates.CurrentCandidateObject, Is.SameAs(pickup.Object));
            Assert.That(WorldSpriteOf(pickup), Is.SameAs(_interactableA));
        }

        [UnityTest]
        public IEnumerator CandidateMovingToAnotherPickup_RevertsTheFirstAndHighlightsTheSecond()
        {
            LocalInteractionCandidateSource candidates = SpawnLocalAvatar().GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup first = SpawnPickup(BoneA, new Vector3(0.8f, 0f, 0f));
            yield return WaitForCandidate(candidates, first);
            yield return WaitFor(() => WorldSpriteOf(first) == _interactableA, "the first pickup is not highlighted");

            NetworkLootPickup second = SpawnPickup(BoneB, new Vector3(0.2f, 0f, 0f));
            yield return WaitForCandidate(candidates, second);
            yield return WaitFor(() => WorldSpriteOf(second) == _interactableB, "the second pickup is not highlighted");
            yield return WaitFor(() => WorldSpriteOf(first) == _worldA, "the first pickup kept its highlight");

            // Removing the closer pickup hands the candidate back, and with it the highlight.
            _runner.Despawn(second.Object);
            yield return WaitForCandidate(candidates, first);
            yield return WaitFor(() => WorldSpriteOf(first) == _interactableA, "the first pickup is not highlighted again");
        }

        [UnityTest]
        public IEnumerator CandidateLeavingRange_RevertsToTheWorldSprite()
        {
            NetworkObject avatar = SpawnLocalAvatar();
            var candidates = avatar.GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(BoneA, new Vector3(0.5f, 0f, 0f));
            yield return WaitForCandidate(candidates, pickup);
            yield return WaitFor(() => WorldSpriteOf(pickup) == _interactableA, "the pickup is not highlighted");

            pickup.transform.position = new Vector3(40f, 0f, 0f);
            Physics2D.SyncTransforms();

            yield return WaitFor(() => !candidates.HasCandidate, "the pickup stayed the candidate out of range");
            yield return WaitFor(() => WorldSpriteOf(pickup) == _worldA, "the pickup kept its highlight without being the candidate");
        }

        [UnityTest]
        public IEnumerator PickupDespawnedWhileSelected_LeavesNoStaleStateAndANewPickupStartsUnhighlighted()
        {
            LocalInteractionCandidateSource candidates = SpawnLocalAvatar().GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(BoneA, new Vector3(0.5f, 0f, 0f));
            yield return WaitForCandidate(candidates, pickup);
            yield return WaitFor(() => WorldSpriteOf(pickup) == _interactableA, "the pickup is not highlighted");

            _runner.Despawn(pickup.Object);
            yield return WaitFor(() => !candidates.HasCandidate, "the despawned pickup stayed the candidate");
            for (int i = 0; i < 5; i++) yield return null;

            // A new pickup of the same definition is highlighted only because it is the candidate, never inherited.
            NetworkLootPickup fresh = SpawnPickup(BoneA, new Vector3(0.5f, 0f, 0f));
            yield return WaitForCandidate(candidates, fresh);
            yield return WaitFor(() => WorldSpriteOf(fresh) == _interactableA, "the new candidate is not highlighted");
        }

        [UnityTest]
        public IEnumerator PickupDespawnCallback_ClearsTheSelectionSoAReusedInstanceStartsUnhighlighted()
        {
            // No avatar and no candidate source: the selection is pushed directly so only the pickup's own lifecycle acts.
            NetworkLootPickup pickup = SpawnPickup(BoneA, new Vector3(0.5f, 0f, 0f));
            pickup.SetLocallySelected(true);
            yield return WaitFor(() => WorldSpriteOf(pickup) == _interactableA, "the selected pickup is not highlighted");

            // A pooled provider reuses the instance after Despawned; the callback alone must drop the selection.
            pickup.Despawned(_runner, false);
            for (int i = 0; i < 10; i++) yield return null;

            Assert.That(WorldSpriteOf(pickup), Is.SameAs(_worldA), "the despawned instance kept the highlight");
        }

        [UnityTest]
        public IEnumerator DisablingTheLocalSource_RevertsTheHighlight()
        {
            LocalInteractionCandidateSource candidates = SpawnLocalAvatar().GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(BoneA, new Vector3(0.5f, 0f, 0f));
            yield return WaitForCandidate(candidates, pickup);
            yield return WaitFor(() => WorldSpriteOf(pickup) == _interactableA, "the pickup is not highlighted");

            candidates.enabled = false;

            yield return WaitFor(() => WorldSpriteOf(pickup) == _worldA, "the highlight outlived the disabled source");
        }

        [UnityTest]
        public IEnumerator DespawningTheLocalAvatar_RevertsTheHighlight()
        {
            NetworkObject avatar = SpawnLocalAvatar();
            var candidates = avatar.GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(BoneA, new Vector3(0.5f, 0f, 0f));
            yield return WaitForCandidate(candidates, pickup);
            yield return WaitFor(() => WorldSpriteOf(pickup) == _interactableA, "the pickup is not highlighted");

            _runner.Despawn(avatar);

            yield return WaitFor(() => WorldSpriteOf(pickup) == _worldA, "the highlight outlived the despawned source");
        }

        [UnityTest]
        public IEnumerator DefinitionWithoutAVariant_KeepsItsWorldSpriteWhileTheCandidate()
        {
            LocalInteractionCandidateSource candidates = SpawnLocalAvatar().GetComponent<LocalInteractionCandidateSource>();
            NetworkLootPickup pickup = SpawnPickup(PlainBone, new Vector3(0.5f, 0f, 0f));

            yield return WaitForCandidate(candidates, pickup);
            for (int i = 0; i < 10; i++) yield return null;

            Assert.That(WorldSpriteOf(pickup), Is.SameAs(_worldPlain));
            Assert.That(candidates.CurrentCandidateObject, Is.SameAs(pickup.Object));
        }

        // ---- helpers ----------------------------------------------------------------------------------------------------

        private static Sprite WorldSpriteOf(NetworkLootPickup pickup)
        {
            if (pickup == null) return null;
            var renderer = (SpriteRenderer)GetField(pickup, "_worldRenderer");
            return renderer != null ? renderer.sprite : null;
        }

        private Sprite NewSprite(Texture2D texture, int slot)
        {
            Sprite sprite = Sprite.Create(texture, new Rect(slot, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f);
            _ownedAssets.Add(sprite);
            return sprite;
        }

        private LootDefinition Clone(LootDefinition original, string id, string displayName, Sprite world, Sprite interactable)
        {
            LootDefinition clone = UnityEngine.Object.Instantiate(original);
            _ownedAssets.Add(clone);
            SetField(clone, "_id", id);
            SetField(clone, "_displayName", displayName);
            SetField(clone, "_worldSprite", world);
            SetField(clone, "_interactableWorldSprite", interactable);
            SetField(clone, "_stackMax", 10);
            SetField(clone, "_maxTransportable", 0);
            return clone;
        }

        private NetworkObject SpawnLocalAvatar()
        {
            return _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) => SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog));
        }

        private NetworkLootPickup SpawnPickup(LootId id, Vector3 position)
        {
            bool accepted = false;
            NetworkObject instance = _runner.Spawn(_pickupPrefab, position, Quaternion.identity,
                onBeforeSpawned: (runner, spawned) =>
                {
                    var pickup = spawned.GetComponent<NetworkLootPickup>();
                    SetField(pickup, "_lootCatalog", _catalog);
                    accepted = pickup.TrySetSpawnContentOverride(runner, spawned, new LootEntry(id, 1), true,
                        1, RaidLootOriginTransfer.Dungeon(1));
                });
            Assert.That(accepted, Is.True);
            Physics2D.SyncTransforms();
            var result = instance.GetComponent<NetworkLootPickup>();
            Assert.That(result.IsAvailable, Is.True);
            return result;
        }

        private static IEnumerator WaitForCandidate(LocalInteractionCandidateSource candidates, NetworkLootPickup pickup)
        {
            return WaitFor(() => candidates.HasCandidate && candidates.CurrentCandidateObject == pickup.Object,
                "the pickup never became the F candidate");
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

        private static object GetField(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            return field.GetValue(target);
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

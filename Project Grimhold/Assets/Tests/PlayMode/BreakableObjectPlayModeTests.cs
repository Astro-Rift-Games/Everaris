#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    public sealed class BreakableObjectPlayModeTests
    {
        private const string BreakablePrefabGuid = "8b5a2dd483fd42b48fd1863cf21fc690";
        private const string JarPrefabPath = "Assets/Prefabs/JarBreakable.prefab";

        private NetworkRunner _runner;
        private NetworkObject _prefab;
        private BreakableDamageSimulationDriver _damageDriver;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner != null && _runner.IsRunning)
                {
                    yield return null;
                }
            }

            if (_runner != null)
            {
                UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            }

            _runner = null;
            _prefab = null;
            _damageDriver = null;
        }

        [UnityTest]
        public IEnumerator PartialFatalAndRepeatedDamage_GeneratesOnePickupBatch()
        {
            yield return StartRunner();

            BreakableObject partialTarget = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 2), Vector3.zero);
            float initialHealth = partialTarget.Health;
            _damageDriver.Target = partialTarget;
            _damageDriver.DamageAmount = 5f;
            _damageDriver.RequestedHits = 1;
            yield return WaitForRequests(1);

            Assert.That(_damageDriver.LastResult.IsApplied, Is.True);
            Assert.That(_damageDriver.LastResult.IsFatal, Is.False);
            Assert.That(partialTarget.Health, Is.EqualTo(initialHealth - 5f));
            Assert.That((bool)partialTarget.IsDestroyed, Is.False);
            Assert.That(FindSpawnedPickups(), Has.Length.Zero);

            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 2;
            yield return WaitForRequests(3);
            yield return null;

            Assert.That((bool)partialTarget.IsDestroyed, Is.True);
            Assert.That(partialTarget.Health, Is.Zero);
            Assert.That(_damageDriver.FatalResult.IsApplied, Is.True);
            Assert.That(_damageDriver.FatalResult.IsFatal, Is.True);
            Assert.That(_damageDriver.FirstResult.IsFatal, Is.False);
            Assert.That(_damageDriver.LastResult.IsApplied, Is.False);
            Assert.That(_damageDriver.LastResult.FailureReason, Is.EqualTo(DamageFailureReason.TargetDead));
            Assert.That(partialTarget.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled));
            Assert.That(partialTarget.GetComponentsInChildren<SpriteRenderer>(true),
                Has.All.Matches<SpriteRenderer>(renderer => !renderer.enabled));

            NetworkLootPickup[] pickups = FindSpawnedPickups();
            Assert.That(pickups, Has.Length.EqualTo(1));
            Assert.That((bool)pickups[0].IsInitialized, Is.True);
            Assert.That(pickups[0].LootDefinition.LootId, Is.EqualTo(new LootId("RES_WITHERED_BONE")));
            Assert.That(pickups[0].Amount, Is.EqualTo(2));
            Assert.That(pickups[0].IsAvailable, Is.True);

            var receiver = new StubLootReceiver(new EntityId(999));
            EntityRegistry registry = _runner.GetComponent<EntityRegistry>();
            Assert.That(registry.TryRegisterLootReceiver(receiver.Id, receiver), Is.True);
            _damageDriver.PickupTarget = pickups[0];
            _damageDriver.PickupInteractorId = receiver.Id;
            _damageDriver.IsPickupRequested = true;
            int framesRemaining = 120;
            while (_damageDriver.IsPickupRequested && framesRemaining-- > 0)
            {
                yield return null;
            }
            yield return null;

            Assert.That(_damageDriver.LastInteractionResult.Success, Is.True);
            Assert.That(_damageDriver.LastInteractionResult.IsConsumed, Is.True);
            Assert.That(receiver.CommittedAmount, Is.EqualTo(2));
            Assert.That(FindSpawnedPickups(), Has.Length.Zero);
        }

        // TASK-344 T6a-3 (S13): a drop that names N equipment pieces is N single-piece pickups, never a pickup of amount N.
        [UnityTest]
        public IEnumerator ExactDrops_OfEquipmentPieces_ExpandIntoOnePickupPerPiece()
        {
            yield return StartRunner();
            var boots = new LootId("heavy_armor_leg_plate");

            BreakableObject target = SpawnBreakable(new LootEntry(boots, 3), Vector3.zero);
            _damageDriver.Target = target;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;
            yield return WaitForRequests(1);
            yield return null;

            NetworkLootPickup[] pickups = FindSpawnedPickups();
            Assert.That(pickups, Has.Length.EqualTo(3), "Three plain boots are three pickups.");
            foreach (NetworkLootPickup pickup in pickups)
            {
                Assert.That((bool)pickup.IsInitialized, Is.True);
                Assert.That(pickup.LootDefinition.LootId, Is.EqualTo(boots));
                Assert.That(pickup.Amount, Is.EqualTo(1), "Each pickup holds exactly one piece.");
                Assert.That(pickup.Modifiers.IsEmpty, Is.True, "A plain piece carries the zero record.");
                Assert.That(pickup.IsAvailable, Is.True);
            }
        }

        [UnityTest]
        public IEnumerator Jar_FatalDamage_ExplodesOnceAndHoldsTheRemains()
        {
            yield return StartRunner();
            _prefab = LoadNetworkPrefab(JarPrefabPath);

            BreakableObject jar = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(jar);
            yield return null;
            Assert.That(view.Presenter.IsPlaying, Is.False, "Nothing plays while the jar is intact.");
            Assert.That(view.Intact.sprite, Is.SameAs(view.IntactSprite), "A fresh jar shows its intact look.");

            _damageDriver.Target = jar;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;
            var sample = new ExplosionSample();
            yield return SampleExplosion(view, sample);

            AssertExplosionPlayedOnce(jar, view, sample);
        }

        [UnityTest]
        public IEnumerator Jar_NonFatalDamage_CracksTheIntactJar_ThenFatalDamageExplodesIt()
        {
            yield return StartRunner();
            _prefab = LoadNetworkPrefab(JarPrefabPath);

            BreakableObject jar = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(jar);
            Assert.That(jar.MaximumHealth, Is.GreaterThan(1f));
            _damageDriver.Target = jar;
            _damageDriver.DamageAmount = 1f;
            _damageDriver.RequestedHits = 1;
            yield return WaitForRequests(1);
            for (int frame = 0; frame < 3; frame++)
            {
                yield return null;
            }

            Assert.That(jar.Health, Is.GreaterThan(0f).And.LessThan(jar.MaximumHealth));
            Assert.That((bool)jar.IsDestroyed, Is.False);
            Assert.That(view.Intact.enabled, Is.True);
            Assert.That(view.Intact.sprite, Is.SameAs(view.CrackedSprite), "The first hit cracks the jar.");
            Assert.That(view.Remains.enabled, Is.False);
            Assert.That(view.Shards.enabled, Is.False);
            Assert.That(view.Presenter.IsPlaying, Is.False, "Cracking is a look, not a playback.");
            Assert.That(jar.GetComponentsInChildren<Collider2D>(true),
                Has.Some.Matches<Collider2D>(collider => collider.enabled), "A cracked jar still blocks and takes hits.");
            Assert.That(FindSpawnedPickups(), Is.Empty);

            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;
            var sample = new ExplosionSample();
            yield return SampleExplosion(view, sample);

            AssertExplosionPlayedOnce(jar, view, sample);
        }

        [UnityTest]
        public IEnumerator Jar_SeededWhileAlreadyDestroyed_ShowsTheRemainsWithoutPlayingTheSequence()
        {
            yield return StartRunner();
            _prefab = LoadNetworkPrefab(JarPrefabPath);

            BreakableObject jar = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(jar);
            _damageDriver.Target = jar;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;

            float startedAt = Time.unscaledTime;
            while (!view.Presenter.IsPlaying && Time.unscaledTime - startedAt < 5f)
            {
                yield return null;
            }

            Assert.That(view.Presenter.IsPlaying, Is.True, "The sequence started for the local destruction.");
            Assert.That((bool)jar.IsDestroyed, Is.True);

            // A late join or a Host Migration restore spawns the jar with IsDestroyed already replicated:
            // Spawned() seeds the presenter from that state, and the sequence must not play.
            view.Presenter.Spawned();
            Assert.That(view.Presenter.IsPlaying, Is.False);
            Assert.That(view.Remains.sprite, Is.SameAs(view.ExplosionFrames[view.ExplosionFrames.Length - 1]));
            Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[view.ShardFrames.Length - 1]));

            for (int frame = 0; frame < 6; frame++)
            {
                yield return null;
                Assert.That(view.Remains.enabled, Is.True, $"frame {frame}");
                Assert.That(view.Shards.enabled, Is.True, $"frame {frame}");
                Assert.That(view.Remains.sprite, Is.SameAs(view.ExplosionFrames[view.ExplosionFrames.Length - 1]), $"frame {frame}");
                Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[view.ShardFrames.Length - 1]), $"frame {frame}");
                Assert.That(view.Presenter.IsPlaying, Is.False, $"frame {frame}");
                Assert.That(view.Intact.enabled, Is.False);
            }

            Assert.That(jar.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled));
        }

        [UnityTest]
        public IEnumerator Jar_SeededWhileDamagedAndAlive_ShowsTheCrackedFrameDirectly()
        {
            yield return StartRunner();
            _prefab = LoadNetworkPrefab(JarPrefabPath);

            BreakableObject jar = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(jar);
            _damageDriver.Target = jar;
            _damageDriver.DamageAmount = 1f;
            _damageDriver.RequestedHits = 1;
            yield return WaitForRequests(1);
            yield return null;
            Assert.That(jar.Health, Is.GreaterThan(0f).And.LessThan(jar.MaximumHealth));

            // A peer that spawns into a damaged-but-alive jar starts from the intact look: reseeding must
            // crack it straight away, with no frame in between and no playback.
            view.Intact.sprite = view.IntactSprite;
            view.Presenter.Spawned();

            Assert.That(view.Intact.sprite, Is.SameAs(view.CrackedSprite));
            Assert.That(view.Presenter.IsPlaying, Is.False);
            for (int frame = 0; frame < 3; frame++)
            {
                yield return null;
                Assert.That(view.Intact.sprite, Is.SameAs(view.CrackedSprite), $"frame {frame}");
                Assert.That(view.Intact.enabled, Is.True);
                Assert.That(view.Remains.enabled, Is.False);
            }
        }

        [UnityTest]
        public IEnumerator RandomDrops_ResolveOnFatalDamageAndOnlyOnce()
        {
            yield return StartRunner();

            const ulong seed = 144;
            BreakableObject target = SpawnRandomBreakable(seed, 10_000, Vector3.zero);
            Assert.That(target.GenerationState, Is.EqualTo(LootSourceGenerationState.Pending));
            Assert.That(target.HasInitialDrops, Is.False);

            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                target.LootTable,
                target.LootCatalog,
                target.DropCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                target.GemProfile,
                out ValidatedLootContainerContentSnapshot snapshot,
                out GemLootSnapshot gemSnapshot,
                out string error), Is.True, error);
            Assert.That(LootContainerContentRoller.TryRoll(
                snapshot,
                gemSnapshot,
                seed,
                10_000,
                hasChaosCoin: false,
                out IReadOnlyList<LootEntry> expected,
                out error), Is.True, error);

            _damageDriver.Target = target;
            _damageDriver.DamageAmount = 5f;
            _damageDriver.RequestedHits = 1;
            yield return WaitForRequests(1);
            Assert.That(target.GenerationState, Is.EqualTo(LootSourceGenerationState.Pending));
            Assert.That(FindSpawnedPickups(), Is.Empty);

            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 2;
            yield return WaitForRequests(3);
            yield return null;

            Assert.That((bool)target.IsDestroyed, Is.True);
            Assert.That(target.GenerationState, Is.EqualTo(LootSourceGenerationState.Resolved));
            Assert.That(_damageDriver.FatalResult.IsFatal, Is.True);
            Assert.That(_damageDriver.LastResult.FailureReason,
                Is.EqualTo(DamageFailureReason.TargetDead));

            NetworkLootPickup[] pickups = FindSpawnedPickups();
            Assert.That(pickups, Has.Length.EqualTo(expected.Count));
            for (int index = 0; index < expected.Count; index++)
            {
                LootEntry expectedEntry = expected[index];
                Assert.That(Array.Exists(pickups, pickup =>
                    pickup.LootDefinition.LootId == expectedEntry.LootId &&
                    pickup.Amount == expectedEntry.Amount), Is.True);
            }
        }

        [UnityTest]
        public IEnumerator RandomDrops_SingleWeaponsRollDeterministicDungeonVariants()
        {
            yield return StartRunner();

            BreakableObject template = _prefab.GetComponent<BreakableObject>();
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                template.LootTable, template.LootCatalog, template.DropCapacity,
                NetworkLootContainer.MaxDistinctLootTypes, template.GemProfile,
                out ValidatedLootContainerContentSnapshot snapshot, out GemLootSnapshot gemSnapshot,
                out string error), Is.True, error);

            ulong seed = 0;
            IReadOnlyList<LootEntry> rolled = null;
            for (ulong candidate = 1; candidate <= 5000 && seed == 0; candidate++)
            {
                if (!LootContainerContentRoller.TryRoll(snapshot, gemSnapshot, candidate, 0, false,
                        out IReadOnlyList<LootEntry> content, out _))
                {
                    continue;
                }

                foreach (LootEntry entry in content)
                {
                    if (entry.Amount == 1 && template.LootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition) &&
                        definition.Category == LootCategory.Weapon)
                    {
                        seed = candidate;
                        rolled = content;
                        break;
                    }
                }
            }

            Assert.That(seed, Is.Not.Zero, "The breakable table must be able to roll a single weapon.");
            BreakableObject target = SpawnRandomBreakable(seed, 0, Vector3.zero);
            _damageDriver.Target = target;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;
            yield return WaitForRequests(1);
            yield return null;

            var expected = new List<EquipmentUnitNetworkData>();
            for (int index = 0; index < rolled.Count; index++)
            {
                LootEntry entry = rolled[index];
                if (template.LootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition) &&
                    definition.Category == LootCategory.Weapon)
                {
                    Assert.That(WeaponInstanceGenerationDefaults.TryRollPickupModifiers(
                        template.LootCatalog, entry, seed, index,
                        out WeaponInstanceModifiersNetworkData data, out error), Is.True, error);
                    Assert.That(data.TryWiden(out EquipmentUnitNetworkData record, out error), Is.True, error);
                    expected.Add(record);
                }
            }

            var actual = new List<EquipmentUnitNetworkData>();
            foreach (NetworkLootPickup pickup in FindSpawnedPickups())
            {
                if (pickup.LootDefinition.Category == LootCategory.Weapon)
                {
                    actual.Add(pickup.Modifiers);
                }
            }

            Assert.That(actual, Is.EquivalentTo(expected));
        }

        [UnityTest]
        public IEnumerator RandomDrops_FailureStillDestroysAndNeverRetries()
        {
            yield return StartRunner();

            BreakableObject target = SpawnRandomBreakable(144, 0, Vector3.zero);
            var serialized = new SerializedObject(target);
            serialized.FindProperty("_lootTable").objectReferenceValue = null;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            LogAssert.Expect(UnityEngine.LogType.Error,
                "BreakableObject consumed Loot generation for 'BreakableObject(Clone)' as Failed. Loot content table is missing.");
            _damageDriver.Target = target;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 2;
            yield return WaitForRequests(2);
            yield return null;

            Assert.That(_damageDriver.FirstResult.IsApplied, Is.True);
            Assert.That(_damageDriver.FirstResult.IsFatal, Is.True);
            Assert.That(_damageDriver.LastResult.IsApplied, Is.False);
            Assert.That(_damageDriver.LastResult.FailureReason,
                Is.EqualTo(DamageFailureReason.TargetDead));
            Assert.That((bool)target.IsDestroyed, Is.True);
            Assert.That(target.Health, Is.Zero);
            Assert.That(target.GenerationState, Is.EqualTo(LootSourceGenerationState.Failed));
            Assert.That(FindSpawnedPickups(), Is.Empty);
            Assert.That(target.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled));
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("BreakableTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _damageDriver = runnerObject.AddComponent<BreakableDamageSimulationDriver>();
            var sceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>();
            var objectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>();

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task35-{Guid.NewGuid():N}",
                SceneManager = sceneManager,
                ObjectProvider = objectProvider
            });
            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.IsFaulted, Is.False, startTask.Exception?.ToString());
            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());

            NetworkObjectGuid prefabGuid = NetworkObjectGuid.Parse(BreakablePrefabGuid);
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(prefabGuid);
            Assert.That(prefabId.IsValid, Is.True);
            _prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(_prefab, Is.Not.Null);
        }

        private NetworkObject LoadNetworkPrefab(string assetPath)
        {
            string assetGuid = AssetDatabase.AssetPathToGUID(assetPath);
            Assert.That(assetGuid, Is.Not.Empty, assetPath);
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(assetGuid));
            Assert.That(prefabId.IsValid, Is.True, $"{assetPath} is registered in Fusion's prefab table");
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null);
            return prefab;
        }

        private BreakableObject SpawnBreakable(LootEntry drop, Vector3 position)
        {
            bool callbackApplied = false;
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    BreakableObject breakable = instance.GetComponent<BreakableObject>();
                    callbackApplied = breakable.TrySetInitialDropsOverride(
                        callbackRunner,
                        instance,
                        new[] { drop });
                });

            Assert.That(callbackApplied, Is.True);
            Assert.That(spawned, Is.Not.Null);
            BreakableObject result = spawned.GetComponent<BreakableObject>();
            Assert.That(result.HasInitialDrops, Is.True);
            return result;
        }

        private BreakableObject SpawnRandomBreakable(
            ulong seed,
            int additionalLootChanceBasisPoints,
            Vector3 position)
        {
            bool callbackApplied = false;
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    BreakableObject breakable = instance.GetComponent<BreakableObject>();
                    callbackApplied = breakable.TrySetRandomGenerationOverride(
                        callbackRunner,
                        instance,
                        seed,
                        additionalLootChanceBasisPoints);
                });

            Assert.That(callbackApplied, Is.True);
            Assert.That(spawned, Is.Not.Null);
            BreakableObject result = spawned.GetComponent<BreakableObject>();
            Assert.That(result.GenerationState, Is.EqualTo(LootSourceGenerationState.Pending));
            return result;
        }

        private IEnumerator WaitForRequests(int expectedCount)
        {
            int framesRemaining = 120;
            while (_damageDriver.AppliedRequests < expectedCount && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(_damageDriver.AppliedRequests, Is.EqualTo(expectedCount));
        }

        private static NetworkLootPickup[] FindSpawnedPickups()
        {
            return UnityEngine.Object.FindObjectsByType<NetworkLootPickup>(
                FindObjectsInactive.Exclude);
        }

        private sealed class StubLootReceiver : ILootReceiver, IRaidLootOriginReceiver
        {
            public EntityId Id { get; }
            public int CommittedAmount { get; private set; }

            public StubLootReceiver(EntityId id)
            {
                Id = id;
            }

            public LootTransferFailureReason ValidateReceive(in LootTransferRequest request)
            {
                return request.DestinationId == Id
                    ? LootTransferFailureReason.None
                    : LootTransferFailureReason.DestinationNotFound;
            }

            public void CommitReceive(in LootTransferRequest request)
            {
                CommittedAmount += request.RequestedAmount;
            }

            // Pickups deliver through the Raid provenance capability; this stub only counts the delivered amount.
            public bool IsRaidLootOriginAware => true;

            public LootTransferFailureReason ValidateRaidLootOriginReceive(
                in LootTransferRequest request,
                RaidLootOriginTransfer transfer) => ValidateReceive(request);

            public void CommitRaidLootReceive(in LootTransferRequest request, RaidLootOriginTransfer transfer) =>
                CommitReceive(request);
        }

        private sealed class ExplosionSample
        {
            public readonly List<int> ShownFrames = new();
            public bool PlayingFrameSeen;
            public int PickupsWhilePlaying = -1;
        }

        private sealed class JarView
        {
            public BreakableDestructionPresenter Presenter;
            public SpriteRenderer Intact;
            public SpriteRenderer Remains;
            public SpriteRenderer Shards;
            public Sprite IntactSprite;
            public Sprite CrackedSprite;
            public Sprite[] ExplosionFrames;
            public Sprite[] ShardFrames;
        }

        private static JarView ReadJar(BreakableObject jar)
        {
            BreakableDestructionPresenter presenter = jar.GetComponent<BreakableDestructionPresenter>();
            Assert.That(presenter, Is.Not.Null);
            var serialized = new SerializedObject(presenter);
            var view = new JarView
            {
                Presenter = presenter,
                Intact = (SpriteRenderer)serialized.FindProperty("_intactRenderer").objectReferenceValue,
                Remains = (SpriteRenderer)serialized.FindProperty("_remainsRenderer").objectReferenceValue,
                Shards = (SpriteRenderer)serialized.FindProperty("_shardsRenderer").objectReferenceValue,
                IntactSprite = (Sprite)serialized.FindProperty("_intactSprite").objectReferenceValue,
                CrackedSprite = (Sprite)serialized.FindProperty("_crackedSprite").objectReferenceValue,
                ExplosionFrames = ReadSprites(serialized, "_baseFrames"),
                ShardFrames = ReadSprites(serialized, "_shardFrames"),
            };
            Assert.That(view.Intact.enabled, Is.True);
            Assert.That(view.Remains.enabled, Is.False);
            Assert.That(view.Shards.enabled, Is.False);
            return view;
        }

        // Samples the remains every frame from the fatal hit until the sequence ended and held for a while.
        private IEnumerator SampleExplosion(JarView view, ExplosionSample sample)
        {
            float startedAt = Time.unscaledTime;
            int framesHeldAfterEnd = 0;
            while (Time.unscaledTime - startedAt < 10f && framesHeldAfterEnd < 5)
            {
                yield return null;
                if (!view.Remains.enabled)
                {
                    continue;
                }

                int frame = Array.IndexOf(view.ExplosionFrames, view.Remains.sprite);
                Assert.That(frame, Is.GreaterThanOrEqualTo(0), "The remains only ever show explosion frames.");
                Assert.That(view.Shards.enabled, Is.True, "Both remains renderers are enabled together.");
                Assert.That(Array.IndexOf(view.ShardFrames, view.Shards.sprite), Is.EqualTo(frame),
                    "The shards advance in lockstep with the base.");
                if (!sample.PlayingFrameSeen && view.Presenter.IsPlaying)
                {
                    sample.PlayingFrameSeen = true;
                    sample.PickupsWhilePlaying = FindSpawnedPickups().Length;
                }

                sample.ShownFrames.Add(frame);
                framesHeldAfterEnd = view.Presenter.IsPlaying ? 0 : framesHeldAfterEnd + 1;
            }
        }

        private static void AssertExplosionPlayedOnce(BreakableObject jar, JarView view, ExplosionSample sample)
        {
            int last = view.ExplosionFrames.Length - 1;
            Assert.That((bool)jar.IsDestroyed, Is.True);
            Assert.That(sample.ShownFrames, Is.Not.Empty, "The remains became visible.");
            Assert.That(sample.ShownFrames[0], Is.Zero, "Playback starts on the first explosion frame.");
            Assert.That(sample.ShownFrames, Is.Ordered, "Frames never go backwards, so the sequence plays once.");
            Assert.That(sample.ShownFrames.Distinct().Count(), Is.GreaterThanOrEqualTo(3), "The sequence animates.");
            Assert.That(sample.ShownFrames[sample.ShownFrames.Count - 1], Is.EqualTo(last));
            Assert.That(view.Presenter.IsPlaying, Is.False);
            Assert.That(view.Remains.sprite, Is.SameAs(view.ExplosionFrames[last]), "The last frame stays as the remains.");
            Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[last]), "The last shards frame stays too.");
            Assert.That(sample.PlayingFrameSeen, Is.True, "The presenter reported the sequence as playing.");
            Assert.That(sample.PickupsWhilePlaying, Is.EqualTo(1), "Loot exists while the explosion is still playing.");
            Assert.That(jar.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled));
            Assert.That(view.Intact.enabled, Is.False);
            Assert.That(view.Remains.enabled, Is.True);
            Assert.That(view.Shards.enabled, Is.True);
        }

        private static Sprite[] ReadSprites(SerializedObject serialized, string propertyName)
        {
            SerializedProperty property = serialized.FindProperty(propertyName);
            Assert.That(property, Is.Not.Null, propertyName);
            var sprites = new Sprite[property.arraySize];
            for (int index = 0; index < sprites.Length; index++)
            {
                sprites[index] = (Sprite)property.GetArrayElementAtIndex(index).objectReferenceValue;
            }

            return sprites;
        }

        private static List<SpriteRenderer> ReadRenderers(SerializedObject serialized, string propertyName)
        {
            SerializedProperty property = serialized.FindProperty(propertyName);
            Assert.That(property, Is.Not.Null, propertyName);
            var renderers = new List<SpriteRenderer>();
            for (int index = 0; index < property.arraySize; index++)
            {
                renderers.Add(property.GetArrayElementAtIndex(index).objectReferenceValue as SpriteRenderer);
            }

            return renderers;
        }
    }
}
#endif

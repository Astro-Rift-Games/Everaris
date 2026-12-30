#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Assert = NUnit.Framework.Assert;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Tests.PlayMode.Loot
{
    public sealed class BreakableObjectPlayModeTests
    {
        private const string BreakablePrefabGuid = "8b5a2dd483fd42b48fd1863cf21fc690";
        private const string JarPrefabPath = "Assets/Prefabs/JarBreakable.prefab";

        private NetworkRunner _runner;
        private NetworkObject _prefab;
        private BreakableDamageSimulationDriver _damageDriver;
        private readonly List<GameObject> _walkers = new();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (GameObject walker in _walkers)
            {
                if (walker != null)
                {
                    UnityEngine.Object.DestroyImmediate(walker);
                }
            }

            _walkers.Clear();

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
            // The crate leaves a stump and debris: only its two remains renderers stay visible, plus the debris
            // pieces once the static debris is handed over to them (they are enabled exactly while they live).
            BreakableDebrisPresenter partialDebris = partialTarget.GetComponent<BreakableDebrisPresenter>();
            Assert.That(partialTarget.GetComponentsInChildren<SpriteRenderer>(true),
                Has.All.Matches<SpriteRenderer>(renderer => renderer.name.StartsWith("DebrisPiece")
                    ? renderer.enabled == partialDebris.HasLivePieces
                    : renderer.enabled == (renderer.name == "Remains" || renderer.name == "RemainsShards")));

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
            Assert.That(view.Debris.HasLivePieces, Is.False, "A seeded-destroyed jar keeps the static shards and gets no pieces.");

            for (int frame = 0; frame < 6; frame++)
            {
                yield return null;
                Assert.That(view.Remains.enabled, Is.True, $"frame {frame}");
                Assert.That(view.Shards.enabled, Is.True, $"frame {frame}");
                Assert.That(view.Remains.sprite, Is.SameAs(view.ExplosionFrames[view.ExplosionFrames.Length - 1]), $"frame {frame}");
                Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[view.ShardFrames.Length - 1]), $"frame {frame}");
                Assert.That(view.Presenter.IsPlaying, Is.False, $"frame {frame}");
                Assert.That(view.Debris.HasLivePieces, Is.False, $"frame {frame}");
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
        public IEnumerator Crate_Fresh_ShowsItsIntactSprite()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            yield return null;

            Assert.That(view.Presenter.IsPlaying, Is.False, "Nothing plays while the crate is intact.");
            Assert.That(view.Intact.sprite, Is.SameAs(view.IntactSprite));
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(view.IntactSprite, false).name, Is.EqualTo("Crate-Intact"));
        }

        [UnityTest]
        public IEnumerator Crate_NonFatalDamage_ShowsTheDamagedSprite()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            _damageDriver.Target = crate;
            _damageDriver.DamageAmount = 1f;
            _damageDriver.RequestedHits = 1;
            yield return WaitForRequests(1);
            for (int frame = 0; frame < 3; frame++)
            {
                yield return null;
            }

            Assert.That(crate.Health, Is.GreaterThan(0f).And.LessThan(crate.MaximumHealth));
            Assert.That((bool)crate.IsDestroyed, Is.False);
            Assert.That(view.Intact.enabled, Is.True);
            Assert.That(view.Intact.sprite, Is.SameAs(view.CrackedSprite), "The first hit damages the crate.");
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(view.CrackedSprite, false).name, Is.EqualTo("Crate-Damaged"));
            Assert.That(view.Remains.enabled, Is.False);
            Assert.That(view.Shards.enabled, Is.False);
            Assert.That(view.Presenter.IsPlaying, Is.False, "Damage is a look, not a playback.");
            Assert.That(crate.GetComponentsInChildren<Collider2D>(true),
                Has.Some.Matches<Collider2D>(collider => collider.enabled), "A damaged crate still blocks and takes hits.");
            Assert.That(FindSpawnedPickups(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator Crate_FatalDamage_ShowsStumpAndDebrisAndRemovesItsColliders()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            _damageDriver.Target = crate;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;
            var sample = new ExplosionSample();
            yield return SampleExplosion(view, sample);

            // The crate has no break animation: its single frame is both the first and the held frame.
            Assert.That((bool)crate.IsDestroyed, Is.True);
            Assert.That(sample.ShownFrames, Is.Not.Empty, "The remains became visible.");
            Assert.That(sample.ShownFrames, Has.All.Zero, "The one-frame sequence only ever shows frame 0.");
            Assert.That(sample.PlayingFrameSeen, Is.True, "The presenter reported the hold as playing.");
            Assert.That(sample.PickupsWhilePlaying, Is.EqualTo(1), "Loot exists while the remains first show.");
            Assert.That(view.Presenter.IsPlaying, Is.False);
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(view.Remains.sprite, false).name, Is.EqualTo("Crate-Broken-Base"));
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(view.ShardFrames[0], false).name, Is.EqualTo("Crate-Broken-Debris"));
            Assert.That(view.Remains.sprite, Is.SameAs(view.ExplosionFrames[0]));
            // The static debris shows first and is then replaced by the individual pieces of the same image.
            Assert.That(sample.StaticShardFrames, Is.GreaterThan(0), "The static debris shows until the hand-off.");
            Assert.That(sample.HandedOffFrames, Is.GreaterThan(0));
            Assert.That(view.Shards.sprite, Is.Null);
            AssertPiecesAtRest(view);
            Assert.That(view.Remains.enabled, Is.True);
            Assert.That(view.Shards.enabled, Is.True);
            Assert.That(view.Intact.enabled, Is.False);
            Assert.That(crate.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled));
        }

        [UnityTest]
        public IEnumerator Crate_SeededWhileAlreadyDestroyed_ShowsStumpAndDebrisWithoutPlaying()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            _damageDriver.Target = crate;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;

            float startedAt = Time.unscaledTime;
            while (!view.Presenter.IsPlaying && Time.unscaledTime - startedAt < 5f)
            {
                yield return null;
            }

            Assert.That(view.Presenter.IsPlaying, Is.True, "The hold started for the local destruction.");
            Assert.That((bool)crate.IsDestroyed, Is.True);

            // A late join or a Host Migration restore spawns the crate with IsDestroyed already replicated:
            // Spawned() seeds the presenter from that state, and nothing must play.
            view.Presenter.Spawned();
            Assert.That(view.Presenter.IsPlaying, Is.False);
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(view.Remains.sprite, false).name, Is.EqualTo("Crate-Broken-Base"));
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(view.Shards.sprite, false).name, Is.EqualTo("Crate-Broken-Debris"));

            for (int frame = 0; frame < 6; frame++)
            {
                yield return null;
                Assert.That(view.Remains.enabled, Is.True, $"frame {frame}");
                Assert.That(view.Shards.enabled, Is.True, $"frame {frame}");
                Assert.That(view.Remains.sprite, Is.SameAs(view.ExplosionFrames[0]), $"frame {frame}");
                Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[0]), $"frame {frame}");
                Assert.That(view.Presenter.IsPlaying, Is.False, $"frame {frame}");
                Assert.That(view.Debris.HasLivePieces, Is.False, $"frame {frame}");
                Assert.That(view.Intact.enabled, Is.False, $"frame {frame}");
            }

            Assert.That(crate.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled));
        }

        // Debris pieces: a break that played to its end hands the static debris image over to pieces.
        [UnityTest]
        public IEnumerator Crate_Break_HandsTheStaticDebrisOverToPiecesWithoutAJump()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), new Vector3(3f, -2f, 0f));
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);

            Assert.That(view.Debris.PieceCount, Is.EqualTo(12), "the crate debris has twelve loose pieces");
            AssertPiecesAtRest(view);
            Assert.That((bool)crate.IsDestroyed, Is.True, "gameplay state is untouched by the presentation");
            Assert.That(crate.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled), "no collider was added or enabled");
        }

        [UnityTest]
        public IEnumerator Jar_Break_HandsTheLandedShardsOverToPiecesUnderItsScale()
        {
            yield return StartRunner();
            _prefab = LoadNetworkPrefab(JarPrefabPath);

            BreakableObject jar = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), new Vector3(-1f, 4f, 0f));
            JarView view = ReadJar(jar);
            yield return BreakAndWaitForPieces(jar, view);

            Assert.That(jar.transform.lossyScale.x, Is.EqualTo(2f), "the jar variant is twice the crate's scale");
            Assert.That(view.Debris.PieceCount, Is.EqualTo(6), "the landed jar shards are six pieces");
            AssertPiecesAtRest(view);
        }

        [UnityTest]
        public IEnumerator Crate_ReseededAfterTheHandOff_ShowsTheStaticDebrisAgainAndNoPieces()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);

            // A re-spawned or restored breakable that is already destroyed shows the static image and no pieces.
            view.Presenter.Spawned();
            Assert.That(view.Debris.HasLivePieces, Is.False);
            Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[view.ShardFrames.Length - 1]));
            for (int frame = 0; frame < 5; frame++)
            {
                yield return null;
                Assert.That(view.Debris.HasLivePieces, Is.False, $"frame {frame}");
                Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[view.ShardFrames.Length - 1]), $"frame {frame}");
                AssertPieceRenderers(view, enabled: false);
            }
        }

        [UnityTest]
        public IEnumerator Crate_Despawned_DropsThePiecesAndTheStaticImageIsNotRestoredOntoAGoneObject()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);

            view.Presenter.Despawned(_runner, false);

            Assert.That(view.Debris.HasLivePieces, Is.False);
            AssertPieceRenderers(view, enabled: false);
            yield return null;
            Assert.That(view.Debris.HasLivePieces, Is.False, "nothing brings the pieces back");
        }

        [UnityTest]
        public IEnumerator Crate_DisablingThePresenter_HidesThePiecesAndRestoresTheStaticDebris()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);

            view.Presenter.enabled = false;

            Assert.That(view.Debris.HasLivePieces, Is.False);
            AssertPieceRenderers(view, enabled: false);
            Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[view.ShardFrames.Length - 1]),
                "never a state with neither the static image nor the pieces");
        }

        [UnityTest]
        public IEnumerator Crate_Pieces_FollowTheEntityFog()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);
            var visibility = crate.GetComponent<ProjectGrimhold.Gameplay.Visibility.EntityVisibilityPresenter>();

            visibility.ApplyVisibility(0f);
            yield return null;
            for (int index = 0; index < view.Debris.PieceCount; index++)
            {
                Assert.That(view.Debris.GetPieceRenderer(index).forceRenderingOff, Is.True, $"piece {index} hidden in fog");
            }

            visibility.ApplyVisibility(0.5f);
            yield return null;
            for (int index = 0; index < view.Debris.PieceCount; index++)
            {
                SpriteRenderer piece = view.Debris.GetPieceRenderer(index);
                Assert.That(piece.forceRenderingOff, Is.False, $"piece {index}");
                Assert.That(piece.color.a, Is.EqualTo(0.5f).Within(0.001f), $"piece {index} fades with the entity");
            }

            visibility.ApplyVisibility(1f);
            yield return null;
            for (int index = 0; index < view.Debris.PieceCount; index++)
            {
                Assert.That(view.Debris.GetPieceRenderer(index).forceRenderingOff, Is.False);
                Assert.That(view.Debris.GetPieceRenderer(index).color.a, Is.EqualTo(1f).Within(0.001f));
            }
        }

        [UnityTest]
        public IEnumerator Crate_CharacterWalkingThroughTheDebris_PushesPiecesThatThenFadeAway_AndAStandingOneDoesNot()
        {
            yield return StartRunner();

            Vector3 origin = new Vector3(5f, 5f, 0f);
            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), origin);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);

            int count = view.Debris.PieceCount;
            var rest = new Vector3[count];
            for (int index = 0; index < count; index++)
            {
                rest[index] = view.Debris.GetPieceRenderer(index).transform.position;
            }

            // A character standing inside the debris does not push anything.
            const int Board = 3;
            Rigidbody2D standing = CreateWalker(rest[Board]);
            yield return new WaitForFixedUpdate();
            float standingUntil = Time.time + 0.5f;
            while (Time.time < standingUntil)
            {
                yield return null;
            }

            for (int index = 0; index < count; index++)
            {
                Assert.That(view.Debris.GetPieceRenderer(index).transform.position, Is.EqualTo(rest[index]), $"piece {index}");
                Assert.That(view.Debris.GetPieceRenderer(index).enabled, Is.True);
            }

            UnityEngine.Object.DestroyImmediate(standing.gameObject);
            yield return new WaitForFixedUpdate();

            // Walking through them pushes the pieces along the walking direction.
            Vector2 start = new Vector2(origin.x - 2.4f, rest[Board].y);
            Rigidbody2D walker = CreateWalker(start);
            yield return new WaitForFixedUpdate();
            yield return Walk(walker, new Vector2(4f, 0f), 1.4f);

            int moved = 0;
            for (int index = 0; index < count; index++)
            {
                SpriteRenderer piece = view.Debris.GetPieceRenderer(index);
                Vector3 delta = piece.transform.position - rest[index];
                if (delta.magnitude > 0.05f)
                {
                    moved++;
                    Assert.That(delta.x, Is.GreaterThan(0f), $"piece {index} was pushed along the walking direction");
                }
            }

            Assert.That(moved, Is.GreaterThanOrEqualTo(1), "the walker moved pieces");
            Assert.That(view.Debris.GetPieceRenderer(Board).transform.position.x, Is.GreaterThan(rest[Board].x + 0.2f));

            // Pieces far from the path stay exactly where they were.
            for (int index = 0; index < count; index++)
            {
                if (Mathf.Abs(rest[index].y - rest[Board].y) > 1.1f)
                {
                    SpriteRenderer far = view.Debris.GetPieceRenderer(index);
                    Assert.That(far.transform.position, Is.EqualTo(rest[index]), $"untouched piece {index}");
                    Assert.That(far.enabled, Is.True);
                    Assert.That(far.color.a, Is.EqualTo(1f));
                }
            }

            // The pieces that travelled far enough fade out for good.
            float deadline = Time.time + 4f;
            SpriteRenderer pushed = view.Debris.GetPieceRenderer(Board);
            while (pushed.enabled && Time.time < deadline)
            {
                yield return null;
            }

            Assert.That(pushed.enabled, Is.False, "a pushed piece disappears");
            Assert.That(view.Debris.HasLivePieces, Is.True, "untouched pieces stay");
            for (int frame = 0; frame < 10; frame++)
            {
                yield return null;
                Assert.That(pushed.enabled, Is.False, "and it does not come back");
            }

            Assert.That(crate.GetComponentsInChildren<Collider2D>(true), Has.All.Matches<Collider2D>(collider => !collider.enabled));
            Assert.That(crate.GetComponentsInChildren<Rigidbody2D>(true), Is.Empty);
        }

        [UnityTest]
        public IEnumerator Crate_DebrisLoop_AllocatesNoManagedMemory_AndIdlesOnceNothingIsLeft()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), new Vector3(8f, 8f, 0f));
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);

            // A character stands in the debris, so the frame loop reads it, simulates and applies every frame.
            CreateWalker(view.Debris.GetPieceRenderer(3).transform.position);
            yield return new WaitForFixedUpdate();
            yield return null;
            MethodInfo lateUpdate = typeof(BreakableDebrisPresenter).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(lateUpdate, Is.Not.Null);
            var frame = (TestDelegate)Delegate.CreateDelegate(typeof(TestDelegate), view.Debris, lateUpdate);
            for (int warmUp = 0; warmUp < 5; warmUp++)
            {
                frame();
            }

            Assert.That(frame, Is.Not.AllocatingGCMemory());
            Assert.That(view.Debris.HasLivePieces, Is.True);

            // Once every piece is gone the presenter has nothing to do: the loop returns before any work.
            view.Debris.Clear();
            Assert.That(view.Debris.HasLivePieces, Is.False);
            Assert.That(frame, Is.Not.AllocatingGCMemory());
            AssertPieceRenderers(view, enabled: false);
        }

        // The pieces at rest are the static image, texel for texel, whatever the root's rotation and scale.
        [UnityTest]
        public IEnumerator Break_HandOffCompositesToTheStaticImage([Values(false, true)] bool jar, [Values(0f, 90f)] float rotationZ)
        {
            yield return StartRunner();
            if (jar)
            {
                _prefab = LoadNetworkPrefab(JarPrefabPath);
            }

            BreakableObject breakable = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), new Vector3(2f, 7f, 0f), rotationZ);
            JarView view = ReadJar(breakable);
            yield return BreakAndWaitForPieces(breakable, view);

            Assert.That(Quaternion.Angle(view.Shards.transform.rotation, Quaternion.Euler(0f, 0f, rotationZ)), Is.LessThan(0.01f));
            Sprite reference = view.ShardFrames[view.ShardFrames.Length - 1];
            Texture2D staticTexture = ReadTexture(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(reference, false));
            Texture2D piecesTexture = null;
            try
            {
                int width = (int)reference.rect.width;
                int height = (int)reference.rect.height;
                var composite = new Color32[width * height];
                var covered = new int[width * height];
                int outside = 0;
                int overlaps = 0;
                Matrix4x4 worldToStatic = view.Shards.transform.worldToLocalMatrix;
                for (int index = 0; index < view.Debris.PieceCount; index++)
                {
                    SpriteRenderer piece = view.Debris.GetPieceRenderer(index);
                    Sprite sprite = piece.sprite;
                    piecesTexture ??= ReadTexture(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(sprite, false));
                    Matrix4x4 pieceToWorld = piece.transform.localToWorldMatrix;
                    for (int py = 0; py < (int)sprite.rect.height; py++)
                    {
                        for (int px = 0; px < (int)sprite.rect.width; px++)
                        {
                            Color32 color = piecesTexture.GetPixel((int)sprite.rect.x + px, (int)sprite.rect.y + py);
                            if (color.a == 0)
                            {
                                continue;
                            }

                            // Centre of the piece's texel in world space, then in the static sprite's texel grid.
                            var local = new Vector3((px + 0.5f - sprite.pivot.x) / sprite.pixelsPerUnit,
                                (py + 0.5f - sprite.pivot.y) / sprite.pixelsPerUnit, 0f);
                            Vector3 inStatic = worldToStatic.MultiplyPoint3x4(pieceToWorld.MultiplyPoint3x4(local));
                            int x = Mathf.RoundToInt(inStatic.x * reference.pixelsPerUnit + reference.pivot.x - 0.5f);
                            int y = Mathf.RoundToInt(inStatic.y * reference.pixelsPerUnit + reference.pivot.y - 0.5f);
                            if (x < 0 || y < 0 || x >= width || y >= height)
                            {
                                outside++;
                                continue;
                            }

                            if (covered[y * width + x]++ > 0)
                            {
                                overlaps++;
                            }

                            composite[y * width + x] = color;
                        }
                    }
                }

                int different = 0;
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        Color32 expected = staticTexture.GetPixel((int)reference.rect.x + x, (int)reference.rect.y + y);
                        Color32 actual = composite[y * width + x];
                        bool same = expected.a == 0 ? actual.a == 0 : expected.Equals(actual);
                        if (!same)
                        {
                            different++;
                        }
                    }
                }

                Assert.That(outside, Is.Zero, "no piece texel lands outside the static image");
                Assert.That(overlaps, Is.Zero, "no two piece texels land on the same static texel");
                Assert.That(different, Is.Zero, "the pieces at rest composite to the static image");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(staticTexture);
                if (piecesTexture != null)
                {
                    UnityEngine.Object.DestroyImmediate(piecesTexture);
                }
            }
        }

        [UnityTest]
        public IEnumerator Crate_HiddenCharacterWalkingThroughTheDebris_DoesNotPushIt_ButAVisibleOneDoes()
        {
            yield return StartRunner();

            Vector3 origin = new Vector3(-9f, 6f, 0f);
            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), origin);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);
            Vector3[] rest = ReadPiecePositions(view);
            const int Board = 3;
            Vector2 start = new Vector2(origin.x - 2.4f, rest[Board].y);

            // Out of this client's sight the character keeps its collider and transform but is not rendered.
            Rigidbody2D hidden = CreateWalker(start);
            var visibility = AddVisibility(hidden.gameObject);
            visibility.ApplyVisibility(0f);
            yield return new WaitForFixedUpdate();
            yield return Walk(hidden, new Vector2(4f, 0f), 1.4f);
            for (int index = 0; index < rest.Length; index++)
            {
                Assert.That(view.Debris.GetPieceRenderer(index).transform.position, Is.EqualTo(rest[index]),
                    $"piece {index}: a hidden character must not reveal itself by pushing");
            }

            // The same character, once seen, pushes.
            hidden.position = start;
            hidden.transform.position = start;
            visibility.ApplyVisibility(1f);
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            yield return Walk(hidden, new Vector2(4f, 0f), 1.4f);
            Assert.That(view.Debris.GetPieceRenderer(Board).transform.position.x, Is.GreaterThan(rest[Board].x + 0.2f),
                "a visible character pushes the pieces");
        }

        [UnityTest]
        public IEnumerator Crate_ManyStationaryBodiesInTheArea_DoNotCrowdOutAWalkingCharacter()
        {
            yield return StartRunner();

            Vector3 origin = new Vector3(9f, 6f, 0f);
            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), origin);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);
            Vector3[] rest = ReadPiecePositions(view);
            const int Board = 3;

            Rigidbody2D walker = CreateWalker(new Vector2(origin.x - 2.4f, rest[Board].y));

            // Intact neighbours and idle mobs: solid bodies on the pusher layers that never move. They come
            // after the walker, so a query that fills its buffer in creation order would drop the walker.
            for (int index = 0; index < 24; index++)
            {
                Vector2 spot = new Vector2(origin.x - 1f + (index % 8) * 0.28f, origin.y + 0.7f + (index / 8) * 0.2f);
                Rigidbody2D idle = CreateWalker(spot);
                if (index % 2 == 0)
                {
                    UnityEngine.Object.DestroyImmediate(idle);
                }
            }

            yield return new WaitForFixedUpdate();
            yield return Walk(walker, new Vector2(4f, 0f), 1.4f);

            Assert.That(view.Debris.GetPieceRenderer(Board).transform.position.x, Is.GreaterThan(rest[Board].x + 0.2f),
                "the walking character still pushes with many stationary bodies around");
        }

        [UnityTest]
        public IEnumerator Crate_DisablingOnlyTheDebrisPresenter_RestoresTheStaticImage()
        {
            yield return StartRunner();

            BreakableObject crate = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), Vector3.zero);
            JarView view = ReadJar(crate);
            yield return BreakAndWaitForPieces(crate, view);

            view.Debris.enabled = false;
            yield return null;

            Assert.That(view.Debris.HasLivePieces, Is.False);
            AssertPieceRenderers(view, enabled: false);
            Assert.That(view.Shards.sprite, Is.SameAs(view.ShardFrames[view.ShardFrames.Length - 1]),
                "never a state with neither the static image nor the pieces");
        }

        [UnityTest]
        public IEnumerator Jar_CharacterWalkingThroughTheShards_PushesThemInWorldUnits()
        {
            yield return StartRunner();
            _prefab = LoadNetworkPrefab(JarPrefabPath);

            Vector3 origin = new Vector3(-6f, 3f, 0f);
            BreakableObject jar = SpawnBreakable(new LootEntry(new LootId("RES_WITHERED_BONE"), 1), origin);
            JarView view = ReadJar(jar);
            yield return BreakAndWaitForPieces(jar, view);

            int count = view.Debris.PieceCount;
            var rest = new Vector3[count];
            for (int index = 0; index < count; index++)
            {
                rest[index] = view.Debris.GetPieceRenderer(index).transform.position;
            }

            // Walk along the row of the first piece, from its left, at the same speed as the crate scenario.
            Rigidbody2D walker = CreateWalker(new Vector2(rest[0].x - 1.5f, rest[0].y));
            yield return new WaitForFixedUpdate();
            yield return Walk(walker, new Vector2(4f, 0f), 1.0f);

            Vector3 delta = view.Debris.GetPieceRenderer(0).transform.position - rest[0];
            Assert.That(delta.x, Is.GreaterThan(0.2f), "the jar's piece moved by world units, not by its scaled local units");
            Assert.That(delta.x, Is.LessThan(8f));
        }

        private static Vector3[] ReadPiecePositions(JarView view)
        {
            var positions = new Vector3[view.Debris.PieceCount];
            for (int index = 0; index < positions.Length; index++)
            {
                positions[index] = view.Debris.GetPieceRenderer(index).transform.position;
            }

            return positions;
        }

        private static Texture2D ReadTexture(Texture source)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            ImageConversion.LoadImage(texture, System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(source)));
            return texture;
        }

        // A character as the local client sees it: the entity visibility presenter fades or hides its renderer.
        private static ProjectGrimhold.Gameplay.Visibility.EntityVisibilityPresenter AddVisibility(GameObject character)
        {
            SpriteRenderer body = character.AddComponent<SpriteRenderer>();
            var visibility = character.AddComponent<ProjectGrimhold.Gameplay.Visibility.EntityVisibilityPresenter>();
            var serialized = new SerializedObject(visibility);
            SerializedProperty renderers = serialized.FindProperty("_renderers");
            renderers.arraySize = 1;
            renderers.GetArrayElementAtIndex(0).objectReferenceValue = body;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return visibility;
        }

        private IEnumerator BreakAndWaitForPieces(BreakableObject target, JarView view)
        {
            _damageDriver.Target = target;
            _damageDriver.DamageAmount = 1000f;
            _damageDriver.RequestedHits = 1;
            float startedAt = Time.unscaledTime;
            while (!view.Debris.HasLivePieces && Time.unscaledTime - startedAt < 10f)
            {
                yield return null;
            }

            Assert.That((bool)target.IsDestroyed, Is.True);
            Assert.That(view.Debris.HasLivePieces, Is.True, "the break played to its end and handed over to pieces");
            Assert.That(view.Presenter.IsPlaying, Is.False);
        }

        private Rigidbody2D CreateWalker(Vector2 position)
        {
            // Like a player or an enemy: a kinematic interpolated body with a solid box on the Character layer.
            var walker = new GameObject("TestWalker") { layer = LayerMask.NameToLayer("Character") };
            walker.transform.position = position;
            Rigidbody2D body = walker.AddComponent<Rigidbody2D>();
            body.bodyType = RigidbodyType2D.Kinematic;
            body.interpolation = RigidbodyInterpolation2D.Interpolate;
            body.gravityScale = 0f;
            BoxCollider2D box = walker.AddComponent<BoxCollider2D>();
            box.size = new Vector2(0.6f, 0.5f);
            _walkers.Add(walker);
            return body;
        }

        private static IEnumerator Walk(Rigidbody2D body, Vector2 velocity, float seconds)
        {
            float until = Time.time + seconds;
            while (Time.time < until)
            {
                body.MovePosition(body.position + velocity * Time.fixedDeltaTime);
                yield return new WaitForFixedUpdate();
            }
        }

        private static Vector3 RestPosition(JarView view, Sprite piece)
        {
            // Where the static image's pixels are: the piece's centre texel measured from the static sprite's pivot.
            Sprite reference = view.ShardFrames[view.ShardFrames.Length - 1];
            Vector2 local = (piece.rect.center - reference.pivot) / reference.pixelsPerUnit;
            return view.Shards.transform.TransformPoint(local.x, local.y, 0f);
        }

        private static void AssertPieceRenderers(JarView view, bool enabled)
        {
            for (int index = 0; index < view.Debris.PieceCount; index++)
            {
                Assert.That(view.Debris.GetPieceRenderer(index).enabled, Is.EqualTo(enabled), $"piece {index}");
            }
        }

        private static void AssertPiecesAtRest(JarView view)
        {
            Sprite[] pieces = ReadSprites(new SerializedObject(view.Debris), "_pieceSprites");
            Assert.That(view.Debris.HasLivePieces, Is.True);
            Assert.That(view.Debris.PieceCount, Is.EqualTo(pieces.Length));

            Bounds union = default;
            for (int index = 0; index < pieces.Length; index++)
            {
                SpriteRenderer piece = view.Debris.GetPieceRenderer(index);
                Assert.That(piece.enabled, Is.True, $"piece {index}");
                Assert.That(piece.sprite, Is.SameAs(pieces[index]), $"piece {index}");
                Assert.That(piece.sortingLayerID, Is.EqualTo(view.Shards.sortingLayerID), $"piece {index} sorts like the static shards");
                Assert.That(piece.sortingOrder, Is.EqualTo(view.Shards.sortingOrder), $"piece {index}");
                Assert.That(piece.sharedMaterial, Is.SameAs(view.Shards.sharedMaterial), $"piece {index} is lit like the static shards");
                Assert.That(piece.gameObject.layer, Is.EqualTo(view.Shards.gameObject.layer), $"piece {index}");
                Assert.That(piece.color.a, Is.EqualTo(1f), $"piece {index}");
                Assert.That(piece.forceRenderingOff, Is.False, $"piece {index}");
                Assert.That(Quaternion.Angle(piece.transform.rotation, view.Shards.transform.rotation), Is.LessThan(0.01f),
                    $"piece {index} starts at the static shards renderer's world rotation");
                Assert.That(Vector3.Distance(piece.transform.position, RestPosition(view, pieces[index])), Is.LessThan(0.0001f),
                    $"piece {index} rests exactly on its place in the static image");
                Assert.That(piece.GetComponent<Collider2D>(), Is.Null, $"piece {index} has no collider");
                Assert.That(piece.GetComponent<Rigidbody2D>(), Is.Null, $"piece {index} has no body");
                if (index == 0)
                {
                    union = piece.bounds;
                }
                else
                {
                    union.Encapsulate(piece.bounds);
                }
            }

            // Together the pieces cover exactly the area of the static image they replace: the extent of its opaque
            // pixels, read from the texture on disk and placed through the static renderer's own transform.
            Sprite reference = view.ShardFrames[view.ShardFrames.Length - 1];
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                ImageConversion.LoadImage(texture, System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(reference, false))));
                Rect cell = reference.rect;
                Color32[] pixels = texture.GetPixels32();
                int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
                for (int y = (int)cell.yMin; y < (int)cell.yMax; y++)
                {
                    for (int x = (int)cell.xMin; x < (int)cell.xMax; x++)
                    {
                        if (pixels[y * texture.width + x].a == 0)
                        {
                            continue;
                        }

                        minX = Mathf.Min(minX, x);
                        minY = Mathf.Min(minY, y);
                        maxX = Mathf.Max(maxX, x + 1);
                        maxY = Mathf.Max(maxY, y + 1);
                    }
                }

                Vector2 low = (new Vector2(minX, minY) - cell.min - reference.pivot) / reference.pixelsPerUnit;
                Vector2 high = (new Vector2(maxX, maxY) - cell.min - reference.pivot) / reference.pixelsPerUnit;
                Vector3 worldLow = view.Shards.transform.TransformPoint(low.x, low.y, 0f);
                Vector3 worldHigh = view.Shards.transform.TransformPoint(high.x, high.y, 0f);
                const float Tolerance = 0.0005f;
                Assert.That(union.min.x, Is.EqualTo(worldLow.x).Within(Tolerance));
                Assert.That(union.min.y, Is.EqualTo(worldLow.y).Within(Tolerance));
                Assert.That(union.max.x, Is.EqualTo(worldHigh.x).Within(Tolerance));
                Assert.That(union.max.y, Is.EqualTo(worldHigh.y).Within(Tolerance));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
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

        private BreakableObject SpawnBreakable(LootEntry drop, Vector3 position, float rotationZ = 0f)
        {
            bool callbackApplied = false;
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                position,
                Quaternion.Euler(0f, 0f, rotationZ),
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
            public int StaticShardFrames;
            public int HandedOffFrames;
            public bool PlayingFrameSeen;
            public int PickupsWhilePlaying = -1;
        }

        // The view of a breakable's destruction presenter: the jar's and, with one frame, the crate's.
        private sealed class JarView
        {
            public BreakableDestructionPresenter Presenter;
            public BreakableDebrisPresenter Debris;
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
                Debris = jar.GetComponent<BreakableDebrisPresenter>(),
                Intact = (SpriteRenderer)serialized.FindProperty("_intactRenderer").objectReferenceValue,
                Remains = (SpriteRenderer)serialized.FindProperty("_remainsRenderer").objectReferenceValue,
                Shards = (SpriteRenderer)serialized.FindProperty("_shardsRenderer").objectReferenceValue,
                IntactSprite = (Sprite)serialized.FindProperty("_intactSprite").objectReferenceValue,
                CrackedSprite = (Sprite)serialized.FindProperty("_crackedSprite").objectReferenceValue,
                ExplosionFrames = ReadSprites(serialized, "_baseFrames"),
                ShardFrames = ReadSprites(serialized, "_shardFrames"),
            };
            Assert.That(view.Debris, Is.Not.Null, "the breakable carries the debris presenter");
            Assert.That(view.Debris.HasLivePieces, Is.False, "no pieces before a live break");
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
                if (view.Shards.sprite == null)
                {
                    // The playback ended and the static shards image was handed over to the debris pieces in the
                    // same frame: there is never a frame with neither of them, and never a hand-off mid-playback.
                    Assert.That(view.Presenter.IsPlaying, Is.False, "Pieces only replace the static image after the playback.");
                    Assert.That(view.Debris.HasLivePieces, Is.True, "No frame without the static shards and without pieces.");
                    sample.HandedOffFrames++;
                    sample.ShownFrames.Add(frame);
                    framesHeldAfterEnd++;
                    continue;
                }

                Assert.That(view.Debris.HasLivePieces, Is.False, "Never the static shards and the pieces together.");
                Assert.That(Array.IndexOf(view.ShardFrames, view.Shards.sprite), Is.EqualTo(frame),
                    "The shards advance in lockstep with the base.");
                sample.StaticShardFrames++;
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
            Assert.That(sample.StaticShardFrames, Is.GreaterThan(0), "The static shards play the sequence first.");
            Assert.That(sample.HandedOffFrames, Is.GreaterThan(0), "Then the pieces take over from the last shards frame.");
            Assert.That(view.Shards.sprite, Is.Null, "The static shards show nothing once the pieces exist.");
            AssertPiecesAtRest(view);
            Assert.That(sample.PlayingFrameSeen, Is.True, "The presenter reported the sequence as playing.");
            Assert.That(sample.PickupsWhilePlaying, Is.EqualTo(1), "Loot exists while the explosion is still playing.");
            Assert.That(jar.GetComponentsInChildren<Collider2D>(true),
                Has.All.Matches<Collider2D>(collider => !collider.enabled));
            Assert.That(view.Intact.enabled, Is.False);
            Assert.That(view.Remains.enabled, Is.True);
            Assert.That(view.Shards.enabled, Is.True, "BreakableObject keeps owning the renderer enabling.");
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

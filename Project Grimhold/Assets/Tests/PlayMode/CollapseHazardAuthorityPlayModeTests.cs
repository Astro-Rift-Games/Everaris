#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.DungeonPressure
{
    /// <summary>
    /// End-to-end Fusion PlayMode verification for US-91:
    /// - TASK-335: Authoritative floor rift cycle, damage + radial knockback to Player & PvE,
    ///             environmental knockback protection window, Doc 19 indirect causal attribution, no colliders.
    /// - TASK-336: Global rupture wave warning preceding local telegraph, zero direct wave damage, occupied ignored.
    /// - TASK-339: Absolute closure cancels telegraphs and lets in-flight eruptions finish once then stay Disabled.
    /// - TASK-338: Collapse-only harmful rockfalls: wall rockfalls land on the floor row in front of the wall, no
    ///             Sanctuary landings, one damage request per target, damage-only, no colliders, causal attribution,
    ///             Downed then definitive defeat, closure-tick and Host Migration determinism, and no waves after closure.
    /// </summary>
    public sealed class CollapseHazardAuthorityPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string MatchControllerPrefabPath = "Assets/Prefabs/NetworkMatchController.prefab";
        private const float RockfallTestTimeoutSeconds = 10f;

        private NetworkRunner _runner;
        private CollapseHazardDirector _director;
        private DungeonPressureController _pressure;
        private CollapseHazardConfig _hazardConfig;
        private CollapseRiftConfig _riftConfig;
        private RecordingDamageResolver _recorder;
        private readonly List<GameObject> _scratchObjects = new();

        private static int CharacterMask => LayerMask.GetMask("Character");

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
                Object.Destroy(_runner.gameObject);
            }

            if (_hazardConfig != null)
            {
                Object.Destroy(_hazardConfig);
                _hazardConfig = null;
            }

            if (_riftConfig != null)
            {
                Object.Destroy(_riftConfig);
                _riftConfig = null;
            }

            _recorder = null;
            foreach (GameObject scratch in _scratchObjects)
            {
                if (scratch != null)
                {
                    Object.Destroy(scratch);
                }
            }

            _scratchObjects.Clear();
        }

        [UnityTest]
        public IEnumerator Task335_Eruption_DamagesAndKnocksBackPlayerAndEnemyOnce_WithoutColliders()
        {
            var riftPos = new Vector2(15f, 0f);
            yield return BeginMatch(
                new[] { new CollapseRiftPlacement(riftPos, Vector2Int.zero, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage2Initial, 0f) },
                eruptionDamage: 15f,
                eruptionKnockback: 20f,
                telegraphSeconds: 0.25f,
                eruptionSeconds: 0.25f,
                cooldownSeconds: 0.5f,
                kbProtectionSeconds: 1.5f);

            var playerObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(riftPos.x + 0.4f, riftPos.y, 0f));
            var player = playerObj.GetComponent<PlayerCharacter>();
            var playerMove = playerObj.GetComponent<PlayerMovementNetworkController>();
            var enemyObj = SpawnPrefab(GreenSlimePrefabGuid, new Vector3(riftPos.x - 0.4f, riftPos.y, 0f));
            var enemy = enemyObj.GetComponent<EnemyCharacter>();
            Physics2D.SyncTransforms();

            float playerStartHp = player.Health;
            float enemyStartHp = enemy.Health;
            Vector2 playerStartPos = player.transform.position;

            // Advance to CriticalPressure so Stage2Initial batch is activatable
            yield return AdvanceToPhase(DungeonPressurePhase.CriticalPressure);
            Assert.That(_director.TryGetFloorRiftState(0, out CollapseRiftNetState state), Is.True);
            Assert.That(state.IsActivatable, Is.True);
            Assert.That(state.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Dormant));

            // Director must never attach physics colliders to block movement
            Assert.That(_director.GetComponentInChildren<Collider2D>(true), Is.Null);

            // Activate rift -> Telegraph -> Erupting -> Cooldown
            Assert.That(_director.TryActivateFloorRift(0), Is.True);
            Assert.That(_director.TryActivateFloorRift(0), Is.False, "Occupied rift must ignore duplicate activation.");

            yield return WaitUntil(() => _director.TryGetFloorRiftState(0, out var s) && s.Stage == CollapseRiftAuthoritativeStage.Erupting);
            yield return WaitTicks(4);

            // Damage applied ONCE per cycle to both player and PvE enemy
            Assert.That(player.Health, Is.LessThan(playerStartHp));
            Assert.That(enemy.Health, Is.LessThan(enemyStartHp));
            float playerHpAfterEruption = player.Health;
            float enemyHpAfterEruption = enemy.Health;

            // Knockback pushed player radially away (+X)
            Assert.That(playerMove.KnockbackSequence, Is.GreaterThan(0));

            yield return WaitUntil(() => _director.TryGetFloorRiftState(0, out var s) && s.Stage == CollapseRiftAuthoritativeStage.Cooldown);
            yield return WaitTicks(3);

            // Still only one hit during the entire eruption phase
            Assert.That(player.Health, Is.EqualTo(playerHpAfterEruption).Within(0.01f));
            Assert.That(enemy.Health, Is.EqualTo(enemyHpAfterEruption).Within(0.01f));
            Assert.That(player.transform.position.x, Is.GreaterThan(playerStartPos.x + 0.05f));
        }

        [UnityTest]
        public IEnumerator Task335_ConsecutiveEruptionsWithinProtectionWindow_AccumulateDamageButSuppressSecondKnockback()
        {
            var riftA = new Vector2(20f, 0f);
            var riftB = new Vector2(20.1f, 0f);
            yield return BeginMatch(
                new[]
                {
                    new CollapseRiftPlacement(riftA, Vector2Int.zero, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage2Initial, 0f),
                    new CollapseRiftPlacement(riftB, Vector2Int.one, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage2Initial, 0f)
                },
                eruptionDamage: 10f,
                eruptionKnockback: 20f,
                telegraphSeconds: 0.15f,
                eruptionSeconds: 0.15f,
                cooldownSeconds: 2.0f,
                kbProtectionSeconds: 3.0f);

            var playerObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(riftA.x + 0.2f, riftA.y, 0f));
            var player = playerObj.GetComponent<PlayerCharacter>();
            var playerMove = playerObj.GetComponent<PlayerMovementNetworkController>();
            Physics2D.SyncTransforms();

            yield return AdvanceToPhase(DungeonPressurePhase.CriticalPressure);

            // Trigger rift A first
            Assert.That(_director.TryActivateFloorRift(0), Is.True);
            yield return WaitUntil(() => _director.TryGetFloorRiftState(0, out var s) && s.Stage == CollapseRiftAuthoritativeStage.Erupting);
            yield return WaitTicks(3);

            int kbSeqAfterFirst = playerMove.KnockbackSequence;
            float hpAfterFirst = player.Health;
            Assert.That(kbSeqAfterFirst, Is.GreaterThan(0));

            // Reposition player over rift B while still inside the 3s protection window and trigger rift B
            player.transform.position = new Vector3(riftB.x + 0.2f, riftB.y, 0f);
            Physics2D.SyncTransforms();
            Assert.That(_director.TryActivateFloorRift(1), Is.True);
            yield return WaitUntil(() => _director.TryGetFloorRiftState(1, out var s) && s.Stage == CollapseRiftAuthoritativeStage.Erupting);
            yield return WaitTicks(3);

            // Second eruption STILL deals damage, but knockback is suppressed by environmental protection window
            Assert.That(player.Health, Is.LessThan(hpAfterFirst));
            Assert.That(playerMove.KnockbackSequence, Is.EqualTo(kbSeqAfterFirst));
        }

        [UnityTest]
        public IEnumerator Task335_PlayerKnockedIntoRift_ResolvesIndirectCausalAttributionPerDoc19()
        {
            var riftPos = new Vector2(25f, 0f);
            yield return BeginMatch(
                new[] { new CollapseRiftPlacement(riftPos, Vector2Int.zero, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage2Initial, 0f) },
                eruptionDamage: 500f,
                eruptionKnockback: 0f,
                telegraphSeconds: 0.15f,
                eruptionSeconds: 0.2f,
                cooldownSeconds: 1.0f,
                kbProtectionSeconds: 0f);

            var pusherObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(riftPos.x - 6f, 0f, 0f));
            var pusher = pusherObj.GetComponent<PlayerCharacter>();
            var victimObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(riftPos.x - 1.8f, 0f, 0f));
            var victim = victimObj.GetComponent<PlayerCharacter>();
            var victimMove = victimObj.GetComponent<PlayerMovementNetworkController>();
            Physics2D.SyncTransforms();

            yield return AdvanceToPhase(DungeonPressurePhase.CriticalPressure);

            // Pusher knocks victim toward the rift (outside rift initially, entering while displaced)
            Assert.That(victimMove.TryApplyKnockback(Vector2.right, 35f, true), Is.EqualTo(KnockbackDecision.Started));
            victim.HazardExposureCausality.RecordAcceptedKnockback(pusher.Id);

            // Move victim inside the rift during the knockback and wait for director presence reporting
            victim.transform.position = new Vector3(riftPos.x, riftPos.y, 0f);
            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            EntityId riftHazardId = CollapseHazardIdUtility.ForFloorRift(_director.Object.Id.Raw, 0);
            Assert.That(victim.HazardExposureCausality.TryResolveHazardCauser(riftHazardId, out EntityId resolvedPusher), Is.True);
            Assert.That(resolvedPusher, Is.EqualTo(pusher.Id));
        }

        [UnityTest]
        public IEnumerator Task336_GlobalWave_EmitsWarningBeforeTelegraph_DealsZeroDirectDamage_AndActivatesOnlyDormant()
        {
            var riftA = new Vector2(30f, 0f);
            var riftB = new Vector2(40f, 0f);
            yield return BeginMatch(
                new[]
                {
                    new CollapseRiftPlacement(riftA, Vector2Int.zero, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage2Initial, 0f),
                    new CollapseRiftPlacement(riftB, Vector2Int.one, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage3Secondary, 0f)
                },
                eruptionDamage: 15f,
                eruptionKnockback: 10f,
                telegraphSeconds: 0.5f,
                eruptionSeconds: 0.25f,
                cooldownSeconds: 1.0f,
                kbProtectionSeconds: 0f,
                globalWaveWarningSeconds: 0.25f,
                criticalWaveRange: new Vector2(0.85f, 0.95f),
                collapseWaveRange: new Vector2(0.5f, 0.6f));

            var playerObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(riftA.x, riftA.y, 0f));
            var player = playerObj.GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;

            // In CriticalPressure, Batch 1 (index 0) is active; Batch 2 (index 1) is harmless
            yield return AdvanceToPhase(DungeonPressurePhase.CriticalPressure);

            // Wait for global wave warning to start
            yield return WaitUntil(() => _director.WaveSequence >= 1 && _director.WaveWarningActive);

            // During global warning: no rift has started Telegraph yet, and player took zero wave damage
            Assert.That(_director.TryGetFloorRiftState(0, out var s0Warn), Is.True);
            Assert.That(s0Warn.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Dormant));
            Assert.That(player.Health, Is.EqualTo(startHp));

            // After global warning ends: rift 0 enters Telegraph, harmless rift 1 stays Dormant/Spawning
            yield return WaitUntil(() => !_director.WaveWarningActive);
            Assert.That(_director.TryGetFloorRiftState(0, out var s0After), Is.True);
            Assert.That(_director.TryGetFloorRiftState(1, out var s1After), Is.True);
            Assert.That(s0After.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Telegraph));
            Assert.That(s1After.IsActivatable, Is.False);
            Assert.That(s1After.Stage, Is.Not.EqualTo(CollapseRiftAuthoritativeStage.Telegraph));
            Assert.That(player.Health, Is.EqualTo(startHp), "The wave itself must inflict zero direct damage.");
        }

        [UnityTest]
        public IEnumerator Task339_AbsoluteClosure_CancelsTelegraph_AndLetsInFlightEruptionFinishOnceThenDisable()
        {
            var riftErupting = new Vector2(50f, 0f);
            var riftTelegraph = new Vector2(60f, 0f);
            yield return BeginMatch(
                new[]
                {
                    new CollapseRiftPlacement(riftErupting, Vector2Int.zero, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage2Initial, 0f),
                    new CollapseRiftPlacement(riftTelegraph, Vector2Int.one, CollapseRiftSurfaceType.Floor, CollapseRiftBatch.Stage2Initial, 0f)
                },
                eruptionDamage: 15f,
                eruptionKnockback: 0f,
                telegraphSeconds: 0.2f,
                eruptionSeconds: 0.35f,
                cooldownSeconds: 1.0f,
                kbProtectionSeconds: 0f,
                criticalWaveRange: new Vector2(30f, 35f),
                collapseWaveRange: new Vector2(30f, 35f));

            var enemyInErupting = SpawnPrefab(GreenSlimePrefabGuid, new Vector3(riftErupting.x, riftErupting.y, 0f)).GetComponent<EnemyCharacter>();
            var enemyInTelegraph = SpawnPrefab(GreenSlimePrefabGuid, new Vector3(riftTelegraph.x, riftTelegraph.y, 0f)).GetComponent<EnemyCharacter>();
            Physics2D.SyncTransforms();

            float hpEruptingBefore = enemyInErupting.Health;
            float hpTelegraphBefore = enemyInTelegraph.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);

            // Start rift 0 first so it reaches Erupting while rift 1 is still in Telegraph
            Assert.That(_director.TryActivateFloorRift(0), Is.True);
            yield return WaitUntil(() => _director.TryGetFloorRiftState(0, out var s0) && s0.Stage == CollapseRiftAuthoritativeStage.Erupting);
            Assert.That(_director.TryActivateFloorRift(1), Is.True);
            Assert.That(_director.TryGetFloorRiftState(1, out var s1Before), Is.True);
            Assert.That(s1Before.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Telegraph));

            // Force absolute closure right now
            _director.HandleAbsoluteClosure();

            Assert.That((bool)_director.IsClosed, Is.True);
            Assert.That(_director.TryGetFloorRiftState(0, out var s0AtClosure), Is.True);
            Assert.That(_director.TryGetFloorRiftState(1, out var s1AtClosure), Is.True);
            Assert.That(s0AtClosure.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Erupting), "In-flight eruption must complete.");
            Assert.That(s1AtClosure.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Disabled), "Telegraph must be cancelled immediately.");
            Assert.That(enemyInErupting.Health, Is.LessThan(hpEruptingBefore), "In-flight eruption must apply its effect.");
            Assert.That(enemyInTelegraph.Health, Is.EqualTo(hpTelegraphBefore), "Cancelled telegraph must not deal damage.");

            // Wait for eruption duration to end -> transitions straight to Disabled (never Cooldown)
            yield return WaitUntil(() => _director.TryGetFloorRiftState(0, out var s0End) && s0End.Stage == CollapseRiftAuthoritativeStage.Disabled);
            yield return WaitTicks(10);

            Assert.That(_director.TryGetFloorRiftState(0, out var s0Final), Is.True);
            Assert.That(s0Final.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Disabled));
            Assert.That(enemyInTelegraph.Health, Is.EqualTo(hpTelegraphBefore));
            Assert.That(_director.TryActivateFloorRift(0), Is.False, "No activations allowed after closure.");
        }

        [UnityTest]
        public IEnumerator Task338_CollapseWave_SpawnsWarningThenSingleDamageOnlyImpact_ThenDisappearsWithoutColliders()
        {
            var face = WallFace.At(70, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f);

            var playerObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f));
            var player = playerObj.GetComponent<PlayerCharacter>();
            var playerMove = playerObj.GetComponent<PlayerMovementNetworkController>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;
            int startKnockbackSequence = playerMove.KnockbackSequence;
            ObjectSnapshot before = ObjectSnapshot.Capture();

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);

            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);
            Assert.That(_director.TryGetRockfallState(slot, out CollapseRockfallNetState warning), Is.True);
            Assert.That(warning.Source, Is.EqualTo(CollapseRockfallSource.Wall));
            Assert.That(warning.Position, Is.EqualTo(face.Landing));
            Assert.That(warning.Sequence, Is.EqualTo(1));
            Assert.That(_director.RockfallSequence, Is.EqualTo(1));
            Assert.That(player.Health, Is.EqualTo(startHp), "Damage must never land before the warning ends.");
            before.AssertUnchanged("during the warning");

            yield return WaitUntil(() => _director.TryGetRockfallState(slot, out var s) && s.Stage == CollapseRockfallStage.Impact, RockfallTestTimeoutSeconds);
            before.AssertUnchanged("during the impact");
            yield return WaitTicks(3);
            Assert.That(player.Health, Is.LessThan(startHp), "The rockfall must damage the player inside its radius.");
            float hpAfterImpact = player.Health;

            yield return WaitUntil(() => _director.TryGetRockfallState(slot, out var s) && s.Stage == CollapseRockfallStage.Inactive, RockfallTestTimeoutSeconds);
            yield return WaitTicks(5);

            Assert.That(player.Health, Is.EqualTo(hpAfterImpact).Within(0.01f), "Damage resolves once per rockfall.");
            Assert.That(playerMove.KnockbackSequence, Is.EqualTo(startKnockbackSequence), "Rockfalls are damage-only (no knockback).");
            before.AssertUnchanged("after the rockfall disappeared");
        }

        [UnityTest]
        public IEnumerator Task338_WallRockfall_LandsOnTheWalkableFloorRowInFrontOfTheWall_NotInsideTheWall()
        {
            // Real placement service output on a wall-over-floor grid: the anchor sits half a sprite above the floor/wall seam.
            var face = WallFace.At(300, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f);
            Assert.That(face.Placement.WorldPosition.y, Is.EqualTo(face.Seam.y + 1.5f).Within(1e-4f), "Fixture sanity: anchor is seam + sprite half height.");

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            Assert.That(_director.TryGetRockfallState(FindRockfallSlot(CollapseRockfallStage.Warning), out CollapseRockfallNetState warning), Is.True);

            var cell = new Vector2Int(Mathf.FloorToInt(warning.Position.x), Mathf.FloorToInt(warning.Position.y));
            Assert.That(face.Grid.HasFloorTile(cell), Is.True, "The impact centre must be on walkable floor.");
            Assert.That(face.Grid.HasWallTile(cell), Is.False, "The impact centre must not be inside a wall row.");
            Assert.That(warning.Position.y, Is.LessThan(face.Seam.y), "The impact centre is in front of the wall seam.");
            Assert.That(warning.Position, Is.EqualTo(face.Landing));
        }

        [UnityTest]
        public IEnumerator Task338_CriticalPressureWave_SpawnsNoRockfalls()
        {
            var face = WallFace.At(80, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f, criticalWaveRange: new Vector2(2.2f, 2.4f));

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.CriticalPressure);
            yield return WaitUntil(() => _director.WaveSequence >= 1 && !_director.WaveWarningActive, RockfallTestTimeoutSeconds);
            yield return WaitTicks(3);

            Assert.That(FindRockfallSlot(CollapseRockfallStage.Warning), Is.LessThan(0));
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Impact), Is.LessThan(0));
            Assert.That(_director.RockfallSequence, Is.EqualTo(0));
            Assert.That(player.Health, Is.EqualTo(startHp));
        }

        [UnityTest]
        public IEnumerator Task338_Impact_DamagesTargetJustInsideTheRadius_AndNeverRequestsDamageForOneJustOutside()
        {
            var face = WallFace.At(90, 1);
            const float radius = 1.25f;
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f, rockfallRadius: radius, recordDamage: true);

            var insidePlayer = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            var outsidePlayer = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            // The overlap tests colliders, not transforms: place each collider's closest point a hair inside / outside the radius.
            PlaceColliderAtDistance(insidePlayer, face.Landing, Vector2.right, radius - 0.05f);
            PlaceColliderAtDistance(outsidePlayer, face.Landing, Vector2.left, radius + 0.05f);
            float insideStartHp = insidePlayer.Health;
            float outsideStartHp = outsidePlayer.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Impact) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Impact);
            yield return WaitTicks(3);

            Assert.That(ColliderDistanceTo(insidePlayer, face.Landing), Is.LessThan(radius), "Fixture sanity: inside target stayed inside.");
            Assert.That(ColliderDistanceTo(outsidePlayer, face.Landing), Is.GreaterThan(radius), "Fixture sanity: outside target stayed outside.");
            Assert.That(insidePlayer.Health, Is.LessThan(insideStartHp), "A target just inside the radius takes the impact.");
            EntityId hazardId = CollapseHazardIdUtility.ForRockfall(_director.Object.Id.Raw, slot);
            Assert.That(_recorder.Count(insidePlayer.Id, hazardId), Is.EqualTo(1));
            Assert.That(_recorder.Count(outsidePlayer.Id, hazardId), Is.EqualTo(0), "No damage request may name a target just outside the radius.");
            Assert.That(outsidePlayer.Health, Is.EqualTo(outsideStartHp));
        }

        [UnityTest]
        public IEnumerator Task338_Impact_RequestsDamageOncePerTarget_EvenForATargetWithSeveralDamageCollidersInRange()
        {
            var face = WallFace.At(140, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f, recordDamage: true);

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x + 0.3f, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            var registry = _runner.GetComponent<EntityRegistry>();

            // A target whose body is made of three overlapping damage colliders, all mapped to one entity.
            var multiObject = new GameObject("MultiColliderTarget");
            _scratchObjects.Add(multiObject);
            multiObject.layer = LayerMask.NameToLayer("Character");
            multiObject.transform.position = new Vector3(face.Landing.x - 0.3f, face.Landing.y, 0f);
            var multi = multiObject.AddComponent<MultiColliderDamageable>();
            multi.Id = new EntityId(987654);
            var colliders = new List<Collider2D>();
            for (int i = 0; i < 3; i++)
            {
                var col = multiObject.AddComponent<CircleCollider2D>();
                col.radius = 0.3f;
                col.offset = new Vector2(0.1f * i, 0f);
                colliders.Add(col);
            }
            Assert.That(registry.TryRegister(multi.Id, multi, colliders), Is.True);
            Physics2D.SyncTransforms();

            // Precondition: the overlap really returns several damage colliders of that one entity, so deduplication is exercised.
            var hits = new List<Collider2D>();
            var filter = new ContactFilter2D { useLayerMask = true, useTriggers = true };
            filter.SetLayerMask(CharacterMask);
            Physics2D.OverlapCircle(face.Landing, 1.25f, filter, hits);
            int multiHits = 0;
            foreach (Collider2D hit in hits)
            {
                if (registry.TryGetEntityId(hit, out EntityId hitId) && hitId == multi.Id && registry.IsDamageCollider(hitId, hit))
                {
                    multiHits++;
                }
            }
            Assert.That(multiHits, Is.EqualTo(3), "Fixture: the overlap must return every damage collider of the multi-collider target.");

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Impact) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Impact);
            yield return WaitTicks(3);
            EntityId hazardId = CollapseHazardIdUtility.ForRockfall(_director.Object.Id.Raw, slot);

            Assert.That(_recorder.Count(multi.Id, hazardId), Is.EqualTo(1), "Several colliders of one target still mean one damage request.");
            Assert.That(multi.ApplyDamageCalls, Is.EqualTo(1));
            Assert.That(_recorder.Count(player.Id, hazardId), Is.EqualTo(1));

            yield return WaitUntil(() => _director.TryGetRockfallState(slot, out var s) && s.Stage == CollapseRockfallStage.Inactive, RockfallTestTimeoutSeconds);
            yield return WaitTicks(5);
            Assert.That(_recorder.Count(multi.Id, hazardId), Is.EqualTo(1), "The impact never resolves again while it lingers or disappears.");
            Assert.That(multi.ApplyDamageCalls, Is.EqualTo(1));
            Assert.That(_recorder.Count(player.Id, hazardId), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator Task338_PlayerKnockedIntoRockfallDuringWarning_ResolvesIndirectCausalAttribution()
        {
            var face = WallFace.At(100, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 500f, rockfallRadius: 2.5f);

            var pusher = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x - 8f, 0f, 0f)).GetComponent<PlayerCharacter>();
            var victimObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x - 3.5f, 0f, 0f));
            var victim = victimObj.GetComponent<PlayerCharacter>();
            var victimMove = victimObj.GetComponent<PlayerMovementNetworkController>();
            Physics2D.SyncTransforms();

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);

            Assert.That(victimMove.TryApplyKnockback(Vector2.right, 35f, true), Is.EqualTo(KnockbackDecision.Started));
            victim.HazardExposureCausality.RecordAcceptedKnockback(pusher.Id);
            victim.transform.position = new Vector3(face.Landing.x, face.Landing.y, 0f);
            Physics2D.SyncTransforms();

            // Causality needs presence within the 1-tick grace while the knockback still sustains exposure,
            // so poll until the director's per-tick Warning presence report links the pusher (bounded by the timeout).
            EntityId rockfallHazardId = CollapseHazardIdUtility.ForRockfall(_director.Object.Id.Raw, slot);
            EntityId resolvedPusher = default;
            yield return WaitUntil(
                () => victim.HazardExposureCausality.TryResolveHazardCauser(rockfallHazardId, out resolvedPusher),
                2f);
            Assert.That(resolvedPusher, Is.EqualTo(pusher.Id));
        }

        [UnityTest]
        public IEnumerator Task338_LethalRockfall_DownsThePlayerThroughTheNormalPipeline_AndTheImpactResolvesOnlyOnce()
        {
            var face = WallFace.At(130, 1);
            // Far above any player health: the lethal hit must be intercepted into Downed by the regular damage pipeline.
            // Waves are far apart so a single rockfall is in play.
            yield return BeginWallFaceMatch(face, rockfallDamage: 10000f);

            var playerObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f));
            var player = playerObj.GetComponent<PlayerCharacter>();
            var downed = playerObj.GetComponent<PlayerDownedStateNetworkController>();
            Assert.That(downed, Is.Not.Null, "The player prefab must compose the Downed state controller.");
            Physics2D.SyncTransforms();
            Assert.That(player.IsDowned, Is.False);

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);
            Assert.That(player.IsDowned, Is.False, "No damage before the warning ends.");

            yield return WaitUntil(() => player.IsDowned, RockfallTestTimeoutSeconds);
            Assert.That(downed.DownedCycle, Is.EqualTo(1));
            Assert.That(player.IsAlive, Is.True, "A Downed player is still alive (reserve active).");

            yield return WaitUntil(() => _director.TryGetRockfallState(slot, out var s) && s.Stage == CollapseRockfallStage.Inactive, RockfallTestTimeoutSeconds);
            yield return WaitTicks(10);

            // A second resolution of the same 10000-damage rockfall would deplete the Downed reserve and defeat the player.
            Assert.That(player.IsDowned, Is.True, "The impact must resolve only once.");
            Assert.That(downed.DownedCycle, Is.EqualTo(1));
            Assert.That((int)downed.DefeatedCycle, Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator Task338_SecondLethalRockfall_ConfirmsDefinitiveDefeatOfTheDownedPlayer_AttributedToTheEnvironment()
        {
            var face = WallFace.At(150, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 10000f, recordDamage: true);

            var playerObj = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f));
            var player = playerObj.GetComponent<PlayerCharacter>();
            var downed = playerObj.GetComponent<PlayerDownedStateNetworkController>();
            Physics2D.SyncTransforms();

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => player.IsDowned, RockfallTestTimeoutSeconds);
            Assert.That(downed.DownedCycle, Is.EqualTo(1));
            Assert.That(downed.DefeatedCycle, Is.EqualTo(0));
            int sequenceWhenDowned = _director.RockfallSequence;

            // The next wave drops a second rockfall on the same spot: a Downed player still receives damage.
            yield return WaitUntil(() => _director.RockfallSequence > sequenceWhenDowned, RockfallTestTimeoutSeconds);
            yield return WaitUntil(() => downed.DefeatedCycle == 1, RockfallTestTimeoutSeconds);

            Assert.That(downed.DefeatedCycle, Is.EqualTo(1), "The second rockfall depletes the Downed reserve: definitive defeat.");
            Assert.That(player.IsDowned, Is.False);
            Assert.That(player.IsAlive, Is.False, "Definitive defeat by rockfall leaves the character not alive.");
            Assert.That(downed.DefeatCauserEntityId, Is.EqualTo(0), "Environmental damage has no attacker (Doc 20 section 10).");
            Assert.That(_recorder.CountForTarget(player.Id), Is.EqualTo(2), "One damage request per rockfall: down, then defeat.");
        }

        [UnityTest]
        public IEnumerator Task338_AbsoluteClosureDuringWarning_CancelsRockfallWithoutDamage()
        {
            var face = WallFace.At(110, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f);

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);

            _director.HandleAbsoluteClosure();

            Assert.That(_director.TryGetRockfallState(slot, out CollapseRockfallNetState cancelled), Is.True);
            Assert.That(cancelled.Stage, Is.EqualTo(CollapseRockfallStage.Inactive), "A pending warning is cancelled at closure.");

            yield return WaitTicks(60);

            Assert.That(player.Health, Is.EqualTo(startHp), "A cancelled rockfall must never deal damage.");
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Impact), Is.LessThan(0));
        }

        [UnityTest]
        public IEnumerator Task338_RealControllerClosure_StartsNoNewWavesOrRockfalls_EvenAfterSeveralWaveIntervals()
        {
            var face = WallFace.At(160, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 5f, collapseWaveRange: new Vector2(0.5f, 0.6f));

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => _director.RockfallSequence >= 1, RockfallTestTimeoutSeconds);

            // Let the real clock reach the absolute closure (DungeonPressureController -> HandleAbsoluteClosure).
            _pressure.CollapseRemainingTicks = 4;
            yield return WaitUntil(() => _director.IsClosed, RockfallTestTimeoutSeconds);
            Assert.That(_pressure.State, Is.EqualTo(DungeonPressureState.Stopped));
            yield return WaitTicks(2);
            int waveAtClosure = _director.WaveSequence;
            int rockfallAtClosure = _director.RockfallSequence;

            // Several collapse wave intervals (0.5-0.6 s each) plus the global warning: any surviving scheduler would start a wave.
            int ticksForSeveralWaves = Mathf.CeilToInt(3f / _runner.DeltaTime);
            yield return WaitTicks(ticksForSeveralWaves);

            Assert.That(_director.WaveSequence, Is.EqualTo(waveAtClosure), "No new wave may start after closure.");
            Assert.That(_director.RockfallSequence, Is.EqualTo(rockfallAtClosure), "No new rockfall may start after closure.");
            Assert.That((bool)_director.WaveWarningActive, Is.False);
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Warning), Is.LessThan(0));
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Impact), Is.LessThan(0), "Landed impacts only finish their linger.");
        }

        [UnityTest]
        public IEnumerator Task338_RockfallDueOnTheClosureTick_IsCancelledBeforeAnyDamage_WhateverTheNetworkBehaviourOrder()
        {
            var face = WallFace.At(170, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f, rockfallWarningSeconds: 1.0f, recordDamage: true);

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);
            Assert.That(_director.TryGetRockfallState(slot, out CollapseRockfallNetState warning), Is.True);

            // Make the real clock hit zero on exactly the tick the rockfall would impact: DungeonPressureController closes
            // (HandleAbsoluteClosure) while CollapseHazardDirector steps the same tick.
            int remaining = warning.ImpactTick - _runner.Tick.Raw;
            Assert.That(remaining, Is.GreaterThan(6), "Fixture: enough ticks left to align the closure.");
            _pressure.CollapseRemainingTicks = remaining;

            yield return WaitUntil(() => _director.IsClosed, RockfallTestTimeoutSeconds);
            Assert.That(_director.WaveWarningEndTick, Is.EqualTo(warning.ImpactTick),
                "Fixture sanity: the closure happened on the rockfall's impact tick.");
            yield return WaitTicks(20);

            EntityId hazardId = CollapseHazardIdUtility.ForRockfall(_director.Object.Id.Raw, slot);
            Assert.That(_recorder.Count(player.Id, hazardId), Is.EqualTo(0), "A rockfall due on the closure tick never damages.");
            Assert.That(player.Health, Is.EqualTo(startHp));
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Impact), Is.LessThan(0));
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Warning), Is.LessThan(0));
        }

        [UnityTest]
        public IEnumerator Task338_WarningOverdueAfterHostMigrationRecovery_RestartsItsFullWarning_BeforeAnyImpact()
        {
            var face = WallFace.At(180, 1);
            yield return BeginWallFaceMatch(face, rockfallDamage: 20f, rockfallWarningSeconds: 1.0f, recordDamage: true);

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(face.Landing.x, face.Landing.y, 0f)).GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);
            Assert.That(_director.TryGetRockfallState(slot, out CollapseRockfallNetState warning), Is.True);
            int warningTicks = warning.ImpactTick - warning.StartTick;

            // A Host Migration recovery window opens: the authority simulates nothing while Fusion ticks keep passing.
            var spawnManager = _runner.GetComponent<NetworkSpawnManager>();
            spawnManager.Test_SetHostMigrationRecoveryState(NetworkSpawnManager.HostMigrationRecoveryWindowState.Open);
            yield return WaitUntil(() => _runner.Tick.Raw > warning.ImpactTick + 5, RockfallTestTimeoutSeconds);
            Assert.That(_director.TryGetRockfallState(slot, out CollapseRockfallNetState frozen), Is.True);
            Assert.That(frozen.Stage, Is.EqualTo(CollapseRockfallStage.Warning), "Nothing steps during recovery; the restored state is intact.");
            Assert.That(frozen.ImpactTick, Is.EqualTo(warning.ImpactTick));
            Assert.That(player.Health, Is.EqualTo(startHp));

            int resumeTick = _runner.Tick.Raw;
            spawnManager.Test_SetHostMigrationRecoveryState(NetworkSpawnManager.HostMigrationRecoveryWindowState.Inactive);

            int impactSeenAtTick = -1;
            float deadline = Time.realtimeSinceStartup + RockfallTestTimeoutSeconds;
            while (impactSeenAtTick < 0)
            {
                Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "The rockfall never landed after recovery.");
                if (_director.TryGetRockfallState(slot, out CollapseRockfallNetState current) && current.Stage == CollapseRockfallStage.Impact)
                {
                    impactSeenAtTick = _runner.Tick.Raw;
                }
                else
                {
                    yield return null;
                }
            }

            Assert.That(impactSeenAtTick - resumeTick, Is.GreaterThanOrEqualTo(warningTicks - 3),
                "After recovery the impact lands only once the full warning has been shown again.");
            yield return WaitTicks(3);
            EntityId hazardId = CollapseHazardIdUtility.ForRockfall(_director.Object.Id.Raw, slot);
            Assert.That(_recorder.Count(player.Id, hazardId), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator Task338_PlayerSourcedRockfall_LandsOnWalkableFloorNearInjectedPlayerAndDamagesOnce()
        {
            var floorCell = new Vector2Int(122, 2);
            var expectedPosition = new Vector2(122.5f, 2.5f);
            var playerSource = new FakeRockfallPlayerSource();
            playerSource.Players.Add(new CollapseRockfallPlayer(42, expectedPosition));

            yield return BeginRockfallMatch(
                customWallPlacements: Array.Empty<CollapseRiftPlacement>(),
                rockfallDamage: 20f,
                rockfallWallSourceWeight: 0f,
                customGrid: new SingleFloorCellGrid(floorCell),
                rockfallPlayerSource: playerSource);

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(expectedPosition.x, expectedPosition.y, 0f)).GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);
            Assert.That(_director.TryGetRockfallState(slot, out CollapseRockfallNetState state), Is.True);
            Assert.That(state.Source, Is.EqualTo(CollapseRockfallSource.Player));
            Assert.That(state.Position, Is.EqualTo(expectedPosition));

            yield return WaitUntil(() => _director.TryGetRockfallState(slot, out var s) && s.Stage == CollapseRockfallStage.Impact, RockfallTestTimeoutSeconds);
            yield return WaitTicks(3);
            Assert.That(player.Health, Is.LessThan(startHp));
        }

        [UnityTest]
        public IEnumerator Task338_PlayerSourcedRockfall_NeverLandsInsideAnExtractionSanctuaryExclusionRadius()
        {
            var floorCell = new Vector2Int(222, 2);
            var cellCenter = new Vector2(222.5f, 2.5f);
            var playerSource = new FakeRockfallPlayerSource();
            playerSource.Players.Add(new CollapseRockfallPlayer(42, cellCenter));
            // Same source the floor rifts exclude (Extraction Sanctuary centers) and the same radius (CollapseRiftConfig, default 4.5).
            var sanctuary = new[] { new Vector2(224f, 3f) };

            yield return BeginRockfallMatch(
                customWallPlacements: Array.Empty<CollapseRiftPlacement>(),
                rockfallDamage: 20f,
                rockfallWallSourceWeight: 0f,
                customGrid: new SingleFloorCellGrid(floorCell),
                rockfallPlayerSource: playerSource,
                sanctuaryExclusionCenters: sanctuary,
                useDefaultRiftConfig: true);

            var player = SpawnPrefab(PlayerPrefabGuid, new Vector3(cellCenter.x, cellCenter.y, 0f)).GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            float startHp = player.Health;

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => _director.WaveSequence >= 1 && !_director.WaveWarningActive, RockfallTestTimeoutSeconds);
            yield return WaitTicks(Mathf.CeilToInt(1.5f / _runner.DeltaTime));

            Assert.That(_director.RockfallSequence, Is.EqualTo(0), "The only walkable cell near the player is inside the Sanctuary exclusion radius.");
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Warning), Is.LessThan(0));
            Assert.That(FindRockfallSlot(CollapseRockfallStage.Impact), Is.LessThan(0));
            Assert.That(player.Health, Is.EqualTo(startHp));
        }

        [UnityTest]
        public IEnumerator Task338_PlayerSourcedRockfall_OutsideTheSanctuaryExclusionRadius_StillLands()
        {
            var floorCell = new Vector2Int(232, 2);
            var cellCenter = new Vector2(232.5f, 2.5f);
            var playerSource = new FakeRockfallPlayerSource();
            playerSource.Players.Add(new CollapseRockfallPlayer(42, cellCenter));
            var distantSanctuary = new[] { new Vector2(232.5f + 6f, 2.5f) };

            yield return BeginRockfallMatch(
                customWallPlacements: Array.Empty<CollapseRiftPlacement>(),
                rockfallDamage: 20f,
                rockfallWallSourceWeight: 0f,
                customGrid: new SingleFloorCellGrid(floorCell),
                rockfallPlayerSource: playerSource,
                sanctuaryExclusionCenters: distantSanctuary,
                useDefaultRiftConfig: true);

            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            int slot = FindRockfallSlot(CollapseRockfallStage.Warning);
            Assert.That(_director.TryGetRockfallState(slot, out CollapseRockfallNetState state), Is.True);
            Assert.That(state.Position, Is.EqualTo(cellCenter));
        }

        [UnityTest]
        public IEnumerator Task338_ProductionPlayerSource_ReportsTheRaidingAvatar_AndDrivesPlayerSourcedRockfalls()
        {
            var floorCell = new Vector2Int(242, 2);
            var cellCenter = new Vector2(242.5f, 2.5f);

            // No injected source: the director builds RaidAvatarCollapseRockfallPlayerSource over the runner at wave time.
            yield return BeginRockfallMatch(
                customWallPlacements: Array.Empty<CollapseRiftPlacement>(),
                rockfallDamage: 20f,
                rockfallWallSourceWeight: 0f,
                customGrid: new SingleFloorCellGrid(floorCell),
                rockfallPlayerSource: null);

            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            RaidParticipantId.TryCreate(1, out var participantId);
            var participantPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(AssetDatabase.GUIDToAssetPath(ParticipantPrefabGuid));
            Assert.That(participantPrefab, Is.Not.Null);
            NetworkObject participantObj = _runner.Spawn(participantPrefab,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    "rockfall-source", participantId, attributes, ExperienceCurve.InitialLevel, 0, "rockfall-source-test"));
            var participant = participantObj.GetComponent<NetworkRaidParticipant>();
            _runner.SetPlayerObject(_runner.LocalPlayer, participantObj);

            string playerPath = AssetDatabase.GUIDToAssetPath(PlayerPrefabGuid);
            var playerPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(playerPath);
            NetworkObject avatarObj = _runner.Spawn(playerPrefab, new Vector3(cellCenter.x, cellCenter.y, 0f), Quaternion.identity,
                _runner.LocalPlayer, onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj));
            Assert.That(participant.TrySetCurrentAvatar(avatarObj), Is.True);
            var avatar = avatarObj.GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            Assert.That(participant.State, Is.EqualTo(RaidParticipantState.Raiding));

            var source = new RaidAvatarCollapseRockfallPlayerSource(_runner);
            var players = new List<CollapseRockfallPlayer>();
            source.CollectPlayers(players);
            Assert.That(players.Count, Is.EqualTo(1), "The Raiding participant's alive avatar is reported.");
            Assert.That(players[0].EntityIdValue, Is.EqualTo(avatar.Id.Value));
            Assert.That(players[0].Position, Is.EqualTo(cellCenter).Using(Vector2EqualityComparer.Instance));

            float startHp = avatar.Health;
            yield return AdvanceToPhase(DungeonPressurePhase.Collapse);
            yield return WaitUntil(() => FindRockfallSlot(CollapseRockfallStage.Warning) >= 0, RockfallTestTimeoutSeconds);
            Assert.That(_director.TryGetRockfallState(FindRockfallSlot(CollapseRockfallStage.Warning), out CollapseRockfallNetState state), Is.True);
            Assert.That(state.Source, Is.EqualTo(CollapseRockfallSource.Player));
            Assert.That(state.Position, Is.EqualTo(cellCenter));
            yield return WaitUntil(() => avatar.Health < startHp, RockfallTestTimeoutSeconds);
        }

        private IEnumerator BeginWallFaceMatch(
            WallFace face,
            float rockfallDamage,
            float rockfallRadius = 1.25f,
            Vector2? criticalWaveRange = null,
            Vector2? collapseWaveRange = null,
            float rockfallWarningSeconds = 0.6f,
            bool recordDamage = false)
        {
            yield return BeginRockfallMatch(
                new[] { face.Placement },
                rockfallDamage,
                rockfallRadius,
                criticalWaveRange: criticalWaveRange,
                customGrid: face.Grid,
                collapseWaveRange: collapseWaveRange,
                rockfallWarningSeconds: rockfallWarningSeconds,
                recordDamage: recordDamage);
        }

        private IEnumerator BeginRockfallMatch(
            IReadOnlyList<CollapseRiftPlacement> customWallPlacements,
            float rockfallDamage,
            float rockfallRadius = 1.25f,
            float rockfallWallSourceWeight = 1f,
            Vector2? criticalWaveRange = null,
            ICollapseSurfaceGrid customGrid = null,
            ICollapseRockfallPlayerPositionSource rockfallPlayerSource = null,
            Vector2? collapseWaveRange = null,
            float rockfallWarningSeconds = 0.6f,
            bool recordDamage = false,
            IReadOnlyList<Vector2> sanctuaryExclusionCenters = null,
            bool useDefaultRiftConfig = false)
        {
            yield return BeginMatch(
                Array.Empty<CollapseRiftPlacement>(),
                eruptionDamage: 15f,
                eruptionKnockback: 0f,
                telegraphSeconds: 0.25f,
                eruptionSeconds: 0.25f,
                cooldownSeconds: 0.5f,
                kbProtectionSeconds: 0f,
                criticalWaveRange: criticalWaveRange ?? new Vector2(30f, 35f),
                collapseWaveRange: collapseWaveRange ?? new Vector2(2.0f, 2.1f),
                rockfallsPerWave: 1,
                rockfallWarningSeconds: rockfallWarningSeconds,
                rockfallRadius: rockfallRadius,
                rockfallDamage: rockfallDamage,
                rockfallImpactLingerSeconds: 0.3f,
                rockfallWallSourceWeight: rockfallWallSourceWeight,
                customWallPlacements: customWallPlacements,
                customGrid: customGrid,
                rockfallPlayerSource: rockfallPlayerSource,
                recordDamage: recordDamage,
                sanctuaryExclusionCenters: sanctuaryExclusionCenters,
                useDefaultRiftConfig: useDefaultRiftConfig);
        }

        private int FindRockfallSlot(CollapseRockfallStage stage)
        {
            for (int i = 0; i < CollapseRockfallRules.MaxRockfalls; i++)
            {
                if (_director.TryGetRockfallState(i, out CollapseRockfallNetState state) && state.Stage == stage)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// Moves a player along <paramref name="direction"/> from <paramref name="center"/> until its damage collider's closest point
        /// to the centre is exactly <paramref name="distance"/> away (bisection: that distance grows monotonically with the offset).
        /// </summary>
        private void PlaceColliderAtDistance(PlayerCharacter player, Vector2 center, Vector2 direction, float distance)
        {
            Vector2 dir = direction.normalized;
            float low = 0f;
            float high = distance + 3f;
            for (int i = 0; i < 40; i++)
            {
                float mid = (low + high) * 0.5f;
                Vector2 position = center + dir * mid;
                player.transform.position = new Vector3(position.x, position.y, 0f);
                Physics2D.SyncTransforms();
                if (ColliderDistanceTo(player, center) < distance)
                {
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            Vector2 final = center + dir * high;
            player.transform.position = new Vector3(final.x, final.y, 0f);
            Physics2D.SyncTransforms();
            Assert.That(ColliderDistanceTo(player, center), Is.EqualTo(distance).Within(0.005f), "Could not place the collider at the requested distance.");
        }

        /// <summary>Distance from <paramref name="center"/> to the nearest point of the player's damage colliders (the ones the overlap can hit).</summary>
        private float ColliderDistanceTo(PlayerCharacter player, Vector2 center)
        {
            var registry = _runner.GetComponent<EntityRegistry>();
            float best = float.MaxValue;
            foreach (Collider2D col in player.GetComponentsInChildren<Collider2D>())
            {
                if (registry.TryGetEntityId(col, out EntityId id) && id == player.Id && registry.IsDamageCollider(id, col))
                {
                    best = Mathf.Min(best, (col.ClosestPoint(center) - center).magnitude);
                }
            }

            Assert.That(best, Is.LessThan(float.MaxValue), "The player must expose a damage collider.");
            return best;
        }

        /// <summary>Minimal damageable with an explicit identity, used to give one entity several damage colliders.</summary>
        private sealed class MultiColliderDamageable : MonoBehaviour, IDamageable
        {
            public EntityId Id { get; set; }
            public int ApplyDamageCalls { get; private set; }
            public bool CanReceiveDamage => true;

            public DamageResult ApplyDamage(in DamageRequest request)
            {
                ApplyDamageCalls++;
                return new DamageResult(Id, true, request.Amount, 100f, false, DamageFailureReason.None);
            }
        }

        private sealed class FakeRockfallPlayerSource : ICollapseRockfallPlayerPositionSource
        {
            public readonly List<CollapseRockfallPlayer> Players = new();

            public void CollectPlayers(List<CollapseRockfallPlayer> buffer) => buffer.AddRange(Players);
        }

        private sealed class Vector2EqualityComparer : IEqualityComparer<Vector2>
        {
            public static readonly Vector2EqualityComparer Instance = new();

            public bool Equals(Vector2 a, Vector2 b) => (a - b).sqrMagnitude < 1e-6f;

            public int GetHashCode(Vector2 v) => v.GetHashCode();
        }

        /// <summary>Forwards to the real damage pipeline and records what the hazard director asked for.</summary>
        private sealed class RecordingDamageResolver : IDamageResolver
        {
            private readonly Func<IDamageResolver> _resolveInner;
            private readonly List<DamageRequest> _requests = new();
            private IDamageResolver _inner;

            public RecordingDamageResolver(Func<IDamageResolver> resolveInner) => _resolveInner = resolveInner;

            public DamageResult Resolve(in DamageRequest request)
            {
                _requests.Add(request);
                _inner ??= _resolveInner();
                Assert.That(_inner, Is.Not.Null, "Recording needs the real damage pipeline.");
                return _inner.Resolve(request);
            }

            public int Count(EntityId target, EntityId hazardId)
            {
                int count = 0;
                foreach (DamageRequest request in _requests)
                {
                    if (request.TargetId == target && request.EnvironmentalHazardId == hazardId)
                    {
                        count++;
                    }
                }

                return count;
            }

            public int CountForTarget(EntityId target)
            {
                int count = 0;
                foreach (DamageRequest request in _requests)
                {
                    if (request.TargetId == target)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        /// <summary>Every collider (including inactive) and Network Object in the scene, to prove rockfalls add none.</summary>
        private sealed class ObjectSnapshot
        {
            private readonly HashSet<Collider2D> _colliders;
            private readonly HashSet<NetworkObject> _networkObjects;

            private ObjectSnapshot(HashSet<Collider2D> colliders, HashSet<NetworkObject> networkObjects)
            {
                _colliders = colliders;
                _networkObjects = networkObjects;
            }

            public static ObjectSnapshot Capture()
            {
                var colliders = new HashSet<Collider2D>();
                foreach (Collider2D c in Object.FindObjectsByType<Collider2D>(FindObjectsInactive.Include))
                {
                    colliders.Add(c);
                }

                var networkObjects = new HashSet<NetworkObject>();
                foreach (NetworkObject n in Object.FindObjectsByType<NetworkObject>(FindObjectsInactive.Include))
                {
                    networkObjects.Add(n);
                }

                return new ObjectSnapshot(colliders, networkObjects);
            }

            public void AssertUnchanged(string moment)
            {
                ObjectSnapshot now = Capture();
                Assert.That(now._colliders, Is.EquivalentTo(_colliders), $"Rockfalls must add or remove no Collider2D ({moment}).");
                Assert.That(now._networkObjects, Is.EquivalentTo(_networkObjects), $"Rockfalls must spawn no Network Object ({moment}).");
            }
        }

        /// <summary>
        /// One wall face built by the real <see cref="CollapseRiftPlacementService"/> on a wall-over-floor grid
        /// (unit cells, centre = cell + 0.5): the anchor sits half a sprite above the floor/wall seam.
        /// </summary>
        private sealed class WallFace
        {
            public ICollapseSurfaceGrid Grid { get; private set; }
            public CollapseRiftPlacement Placement { get; private set; }
            public Vector2 Seam { get; private set; }
            /// <summary>Centre of the floor row in front of the wall, computed from the cell size without the rules under test.</summary>
            public Vector2 Landing { get; private set; }

            public static WallFace At(int originX, int wallBaseY)
            {
                var grid = new WallOverFloorGrid(originX, originX + 8, wallBaseY - 4, wallBaseY - 1, wallBaseY, wallBaseY + 6);
                var settings = new CollapseRiftPlacementSettings(0, 0, 1, 1, 3, 3, 1, 1, 2f, 2.5f, 0f, 0f);
                var floors = new List<CollapseRiftPlacement>();
                var walls = new List<CollapseRiftPlacement>();
                CollapseRiftPlacementService.GeneratePlacements(grid, settings, null, null, 1337, floors, walls);
                Assert.That(walls.Count, Is.EqualTo(1), "The real placement service must place one wall rift on the fixture grid.");

                CollapseRiftPlacement wall = walls[0];
                return new WallFace
                {
                    Grid = grid,
                    Placement = wall,
                    Seam = grid.CellToWorldBottomLeft(wall.AnchorCell),
                    Landing = new Vector2(wall.WorldPosition.x, wall.AnchorCell.y - 0.5f)
                };
            }
        }

        private sealed class WallOverFloorGrid : ICollapseSurfaceGrid
        {
            private readonly int _minX;
            private readonly int _maxX;
            private readonly int _floorFromY;
            private readonly int _floorToY;
            private readonly int _wallFromY;
            private readonly int _wallToY;

            public WallOverFloorGrid(int minX, int maxX, int floorFromY, int floorToY, int wallFromY, int wallToY)
            {
                _minX = minX;
                _maxX = maxX;
                _floorFromY = floorFromY;
                _floorToY = floorToY;
                _wallFromY = wallFromY;
                _wallToY = wallToY;
            }

            public BoundsInt CellBounds => new BoundsInt(_minX, _floorFromY, 0, _maxX - _minX + 1, _wallToY - _floorFromY + 1, 1);
            public bool HasFloorTile(Vector2Int cell) => cell.x >= _minX && cell.x <= _maxX && cell.y >= _floorFromY && cell.y <= _floorToY;
            public bool HasWallTile(Vector2Int cell) => cell.x >= _minX && cell.x <= _maxX && cell.y >= _wallFromY && cell.y <= _wallToY;
            public bool HasBlockingFloorOverlay(Vector2Int cell) => false;
            public Vector2 CellToWorldCenter(Vector2Int cell) => new Vector2(cell.x + 0.5f, cell.y + 0.5f);
            public Vector2 CellToWorldBottomLeft(Vector2Int cell) => new Vector2(cell.x, cell.y);
        }

        /// <summary>Surface grid with exactly one walkable floor cell and no walls (unit cells at the origin).</summary>
        private sealed class SingleFloorCellGrid : ICollapseSurfaceGrid
        {
            private readonly Vector2Int _floorCell;

            public SingleFloorCellGrid(Vector2Int floorCell) => _floorCell = floorCell;

            public BoundsInt CellBounds => new BoundsInt(_floorCell.x - 2, _floorCell.y - 2, 0, 5, 5, 1);
            public bool HasFloorTile(Vector2Int cell) => cell == _floorCell;
            public bool HasWallTile(Vector2Int cell) => false;
            public bool HasBlockingFloorOverlay(Vector2Int cell) => false;
            public Vector2 CellToWorldCenter(Vector2Int cell) => new Vector2(cell.x + 0.5f, cell.y + 0.5f);
            public Vector2 CellToWorldBottomLeft(Vector2Int cell) => new Vector2(cell.x, cell.y);
        }

        private IEnumerator BeginMatch(
            IReadOnlyList<CollapseRiftPlacement> customFloorPlacements,
            float eruptionDamage,
            float eruptionKnockback,
            float telegraphSeconds,
            float eruptionSeconds,
            float cooldownSeconds,
            float kbProtectionSeconds,
            float globalWaveWarningSeconds = 0.25f,
            Vector2? criticalWaveRange = null,
            Vector2? collapseWaveRange = null,
            int rockfallsPerWave = 0,
            float rockfallWarningSeconds = 0.5f,
            float rockfallRadius = 1.25f,
            float rockfallDamage = 12f,
            float rockfallImpactLingerSeconds = 0.3f,
            float rockfallWallSourceWeight = 0.5f,
            IReadOnlyList<CollapseRiftPlacement> customWallPlacements = null,
            ICollapseSurfaceGrid customGrid = null,
            ICollapseRockfallPlayerPositionSource rockfallPlayerSource = null,
            bool recordDamage = false,
            IReadOnlyList<Vector2> sanctuaryExclusionCenters = null,
            bool useDefaultRiftConfig = false)
        {
            var runnerGo = new GameObject("CollapseHazardTestRunner");
            _runner = runnerGo.AddComponent<NetworkRunner>();
            runnerGo.AddComponent<EntityRegistry>();
            _runner.ProvideInput = false;

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "collapse-hazards-test-" + Guid.NewGuid().ToString("N"),
                SceneManager = runnerGo.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerGo.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!startTask.IsCompleted) yield return null;
            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ErrorMessage);

            Assert.That(runnerGo.AddComponent<NetworkSpawnManager>().InitializeForRunner(
                _runner, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);

            if (useDefaultRiftConfig)
            {
                // Default CollapseRiftConfig values: the Sanctuary exclusion radius the floor rifts already use.
                _riftConfig = ScriptableObject.CreateInstance<CollapseRiftConfig>();
            }

            _hazardConfig = ScriptableObject.CreateInstance<CollapseHazardConfig>();
            _hazardConfig.ConfigureForTests(
                riftConfig: _riftConfig,
                eruptionRadius: 1.5f,
                eruptionDamage: eruptionDamage,
                damageType: DamageType.Magical,
                eruptionKnockbackForce: eruptionKnockback,
                environmentalKnockbackProtectionSeconds: kbProtectionSeconds,
                telegraphDurationSeconds: telegraphSeconds,
                eruptionDurationSeconds: eruptionSeconds,
                cooldownDurationSeconds: cooldownSeconds,
                globalWaveWarningSeconds: globalWaveWarningSeconds,
                criticalWaveRange: criticalWaveRange ?? new Vector2(20f, 25f),
                collapseWaveRange: collapseWaveRange ?? new Vector2(10f, 12f),
                maxConcurrentActiveRifts: 0,
                minSimultaneousRiftSpacing: 0f,
                targetLayerMask: CharacterMask,
                rockfallsPerWave: rockfallsPerWave,
                rockfallWarningSeconds: rockfallWarningSeconds,
                rockfallRadius: rockfallRadius,
                rockfallDamage: rockfallDamage,
                rockfallImpactLingerSeconds: rockfallImpactLingerSeconds,
                rockfallWallSourceWeight: rockfallWallSourceWeight,
                rockfallPlayerScatterRadius: 1f);

            var matchPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(MatchControllerPrefabPath);
            Assert.That(matchPrefab, Is.Not.Null, $"Missing prefab at {MatchControllerPrefabPath}");

            NetworkObject matchObj = _runner.Spawn(matchPrefab, Vector3.zero, Quaternion.identity);
            _pressure = matchObj.GetComponent<DungeonPressureController>();
            _director = matchObj.GetComponent<CollapseHazardDirector>();
            Assert.That(_pressure, Is.Not.Null);
            Assert.That(_director, Is.Not.Null, "CollapseHazardDirector must be attached to NetworkMatchController.prefab.");

            IDamageResolver resolver = null;
            if (recordDamage)
            {
                // The real pipeline only exists in the scene once a damageable spawns, so the wrapper resolves it on first use
                // with the same lookups the director itself uses.
                _recorder = new RecordingDamageResolver(() =>
                    matchObj.GetComponent<IDamageResolver>() ??
                    _runner.GetComponent<IDamageResolver>() ??
                    Object.FindAnyObjectByType<DamageResolver>());
                resolver = _recorder;
            }

            _director.ConfigureForTests(
                _hazardConfig,
                damageResolver: resolver,
                customFloorPlacements,
                customGrid: customGrid,
                pressureController: _pressure,
                customWallPlacements: customWallPlacements,
                rockfallPlayerSource: rockfallPlayerSource,
                sanctuaryExclusionCenters: sanctuaryExclusionCenters);
            yield return WaitTicks(2);
        }

        private IEnumerator AdvanceToPhase(DungeonPressurePhase targetPhase)
        {
            int guard = 0;
            while (_pressure.Phase < targetPhase && guard++ < 8)
            {
                _pressure.AdvancePhase();
                yield return WaitTicks(3);
            }

            Assert.That(_pressure.Phase, Is.EqualTo(targetPhase));
            yield return WaitUntil(() => _director.LastAppliedPhase == targetPhase);
            // Wait for any newly visible rifts to finish Spawning -> Dormant before activating them.
            if (targetPhase >= DungeonPressurePhase.Reinforcements && _director.FloorRiftCount > 0)
            {
                yield return WaitUntil(() =>
                {
                    for (int i = 0; i < _director.FloorRiftCount; i++)
                    {
                        if (_director.TryGetFloorRiftState(i, out var s) && s.Stage == CollapseRiftAuthoritativeStage.Spawning)
                        {
                            return false;
                        }
                    }
                    return true;
                });
            }
            yield return WaitTicks(2);
        }

        private NetworkObject SpawnPrefab(string guid, Vector3 position)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var prefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(path);
            Assert.That(prefab, Is.Not.Null, $"Missing prefab for GUID {guid} ({path})");
            NetworkObject spawned = _runner.Spawn(prefab, position, Quaternion.identity);
            foreach (var behaviour in spawned.GetComponents<NetworkBehaviour>())
            {
                if (behaviour is EnemyFSM || behaviour is EnemyCombatAIController)
                {
                    behaviour.enabled = false;
                }
            }
            return spawned;
        }

        private IEnumerator WaitTicks(int count = 2)
        {
            int target = _runner.Tick.Raw + count;
            while (_runner.Tick.Raw < target) yield return null;
        }

        private IEnumerator WaitUntil(Func<bool> predicate, float timeoutSeconds = 5f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate())
            {
                Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "Timed out waiting for condition.");
                yield return null;
            }
        }
    }
}
#endif

using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Enemies
{
    public sealed class Us105SkeletonRangedParityTests
    {
        private const string SkeletonRangedPath = "Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab";
        private const string RangedConfigPath = "Assets/Scriptable Objects/RangeEnemyAttackConfig.asset";

        [Test]
        public void RangeEnemyAttackConfig_LocksSameElevationTrajectory_WithEightSpeed()
        {
            RangedAttackConfig config = AssetDatabase.LoadAssetAtPath<RangedAttackConfig>(RangedConfigPath);
            Assert.That(config, Is.Not.Null);
            Assert.That(config.ProjectileSpeed, Is.EqualTo(8f).Within(0.001f));
            Assert.That(config.LockSameElevationTrajectory, Is.True);
        }

        [Test]
        public void SkeletonRangedPrefab_MatchesDocPrototypeParameters_AndDedicatedLoot()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SkeletonRangedPath);
            Assert.That(prefab, Is.Not.Null);

            EnemyCharacter character = prefab.GetComponent<EnemyCharacter>();
            using (var so = new SerializedObject(character))
            {
                Assert.That(so.FindProperty("_maxHealth").floatValue, Is.EqualTo(80f).Within(0.01f));
            }

            RangedAttack ranged = prefab.GetComponent<RangedAttack>();
            Assert.That(ranged, Is.Not.Null);
            using (var so = new SerializedObject(ranged))
            {
                SerializedProperty p = so.FindProperty("_defaultParameters");
                Assert.That(p.FindPropertyRelative("_damage").floatValue, Is.EqualTo(7.5f).Within(0.001f));
                Assert.That(p.FindPropertyRelative("_cooldownSeconds").floatValue, Is.EqualTo(3f).Within(0.001f));
                Assert.That(p.FindPropertyRelative("_range").floatValue, Is.EqualTo(10f).Within(0.001f));
                Assert.That(p.FindPropertyRelative("_knockbackForce").floatValue, Is.EqualTo(6f).Within(0.001f));
            }

            EnemyCombatAIController combat = prefab.GetComponent<EnemyCombatAIController>();
            Assert.That(combat.AnticipationDurationSeconds, Is.EqualTo(0.75f).Within(0.001f));
            using (var so = new SerializedObject(combat))
            {
                Assert.That(so.FindProperty("_consumeCooldownOnCancel").boolValue, Is.True);
                Assert.That(so.FindProperty("_trackAimDuringPreparation").boolValue, Is.True);
                Assert.That(so.FindProperty("_cancelPreparationOnTargetOrSightLoss").boolValue, Is.False);
            }

            EnemyMovementAIController movement = prefab.GetComponent<EnemyMovementAIController>();
            using (var so = new SerializedObject(movement))
            {
                float patrolSpeed = so.FindProperty("_patrolSpeed").floatValue;
                float pursuitMult = so.FindProperty("_pursuitSpeedMultiplier").floatValue;
                Assert.That(patrolSpeed, Is.EqualTo(0.75f).Within(0.001f));
                Assert.That(patrolSpeed * pursuitMult, Is.EqualTo(1.5f).Within(0.001f));
                Assert.That(so.FindProperty("_detectionRange").floatValue, Is.EqualTo(6f).Within(0.001f));
                Assert.That(so.FindProperty("_leashRadius").floatValue, Is.EqualTo(14f).Within(0.001f));
                Assert.That(so.FindProperty("_attackRange").floatValue, Is.EqualTo(5f).Within(0.001f));
                Assert.That(so.FindProperty("_useRangedPositioning").boolValue, Is.True);
                Assert.That(so.FindProperty("_rangedRetreatDistance").floatValue, Is.EqualTo(2.0f).Within(0.001f));
                Assert.That(so.FindProperty("_rangedPreferredMinDistance").floatValue, Is.EqualTo(3.75f).Within(0.001f));
                Assert.That(so.FindProperty("_rangedOptimalDistance").floatValue, Is.EqualTo(3.75f).Within(0.001f));
                Assert.That(so.FindProperty("_positionToOptimalRangeOnCooldown").boolValue, Is.True);
                Assert.That(so.FindProperty("_targetReevaluationIntervalSeconds").floatValue, Is.EqualTo(1.0f).Within(0.001f));
                Assert.That(so.FindProperty("_lostTargetSearchDurationSeconds").floatValue, Is.EqualTo(3.0f).Within(0.001f));
                Assert.That(so.FindProperty("_requireSameElevationForAttack").boolValue, Is.True);
            }

            KillExperienceSource xp = prefab.GetComponent<KillExperienceSource>();
            Assert.That(xp.BaseKillExperience, Is.EqualTo(15f).Within(0.001f));

            LootContainerRandomContentConfig loot = prefab.GetComponent<LootContainerRandomContentConfig>();
            Assert.That(loot.Table, Is.Not.Null);
            Assert.That(loot.Table.name, Is.EqualTo("SkeletonRangedLootTable"));
            Assert.That(loot.Table.AllowEmpty, Is.True);
            Assert.That(loot.Table.MinimumDistinctStacks, Is.EqualTo(0));

            EnemySpawnMetadata meta = prefab.GetComponent<EnemySpawnMetadata>();
            Assert.That(meta, Is.Not.Null);
            Assert.That(meta.EnemyId, Is.EqualTo(MvpEnemyCatalog.SkeletonRangedId));
            Assert.That(meta.SpawnWeight, Is.EqualTo(40));
            Assert.That(meta.ThreatCost, Is.EqualTo(6));
        }

        [Test]
        public void ProjectileSpawnRequest_CarriesLockSameElevationTrajectory()
        {
            var req = new ProjectileSpawnRequest(
                new EntityId(1),
                Vector2.zero,
                Vector2.right,
                7.5f,
                DamageType.Physical,
                8f,
                2f,
                10f,
                1,
                lockSameElevationTrajectory: true);

            Assert.That(req.LockSameElevationTrajectory, Is.True);
        }
    }
}

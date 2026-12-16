using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Enemies
{
    public sealed class Us105SlimeParityTests
    {
        private const string GreenSlimePath = "Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab";
        private const string RedSlimePath = "Assets/Prefabs/Enemies/Slimes/RedSlime.prefab";
        private const string SlimeAttackConfigPath = "Assets/Scriptable Objects/SlimeAttackConfig.asset";

        [Test]
        public void SlimeAttackConfig_UsesCenteredOnePointFiveRadius_AndMultiTargetMask()
        {
            MeleeAttackConfig config = AssetDatabase.LoadAssetAtPath<MeleeAttackConfig>(SlimeAttackConfigPath);
            Assert.That(config, Is.Not.Null);
            Assert.That(config.Radius, Is.EqualTo(1.5f).Within(0.001f));
            Assert.That(config.MaximumTargets, Is.GreaterThanOrEqualTo(4));
            Assert.That(config.TargetLayerMask.value, Is.EqualTo(1 << 7));
        }

        [Test]
        public void GreenAndRedSlimePrefabs_MatchDocPrototypeParameters_AndCenteredAoE()
        {
            AssertSlimePrefab(
                GreenSlimePath,
                expectedDamage: 10f,
                expectedPatrolSpeed: 0.75f,
                expectedPursuitSpeed: 1.5f,
                expectedXp: 10f,
                expectedTableName: "GreenSlimeLootTable",
                expectedEnemyId: MvpEnemyCatalog.GreenSlimeId,
                expectedThreatCost: 4);

            AssertSlimePrefab(
                RedSlimePath,
                expectedDamage: 12.5f,
                expectedPatrolSpeed: 0.8625f,
                expectedPursuitSpeed: 1.725f,
                expectedXp: 12.5f,
                expectedTableName: "RedSlimeLootTable",
                expectedEnemyId: MvpEnemyCatalog.RedSlimeId,
                expectedThreatCost: 5);
        }

        [Test]
        public void ContactDamageRules_EnforcesTwentyPercentDamage_CooldownAndStateBlocks()
        {
            Assert.That(EnemyContactDamageRules.ComputeContactDamage(10f, 0.20f), Is.EqualTo(2.0f).Within(0.001f));
            Assert.That(EnemyContactDamageRules.ComputeContactDamage(12.5f, 0.20f), Is.EqualTo(2.5f).Within(0.001f));

            Assert.That(EnemyContactDamageRules.CanTriggerContactDamage(true, false, false, false, false), Is.True);
            Assert.That(EnemyContactDamageRules.CanTriggerContactDamage(false, false, false, false, false), Is.False);
            Assert.That(EnemyContactDamageRules.CanTriggerContactDamage(true, true, false, false, false), Is.False);
            Assert.That(EnemyContactDamageRules.CanTriggerContactDamage(true, false, true, false, false), Is.False);
            Assert.That(EnemyContactDamageRules.CanTriggerContactDamage(true, false, false, true, false), Is.False);
            Assert.That(EnemyContactDamageRules.CanTriggerContactDamage(true, false, false, false, true), Is.False);

            Assert.That(EnemyContactDamageRules.IsPlayerCooldownReady(100, -1, 60), Is.True);
            Assert.That(EnemyContactDamageRules.IsPlayerCooldownReady(159, 100, 60), Is.False);
            Assert.That(EnemyContactDamageRules.IsPlayerCooldownReady(160, 100, 60), Is.True);
        }

        [Test]
        public void AnticipationRules_WithCancelOnLossDisabled_CompletesPreparedAttack()
        {
            EnemyAnticipationStepOutcome expiredNoSight = EnemyAttackAnticipationRules.EvaluateStep(
                isAlive: true,
                isStunned: false,
                isAttackEnabled: true,
                isAttackRequested: false,
                isPreparing: true,
                hasValidTarget: false,
                hasLineOfSight: false,
                anticipationExpired: true,
                cooldownReady: true,
                cancelOnTargetOrSightLoss: false);

            Assert.That(expiredNoSight, Is.EqualTo(EnemyAnticipationStepOutcome.Execute));
        }

        private static void AssertSlimePrefab(
            string path,
            float expectedDamage,
            float expectedPatrolSpeed,
            float expectedPursuitSpeed,
            float expectedXp,
            string expectedTableName,
            string expectedEnemyId,
            int expectedThreatCost)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);

            EnemyCharacter character = prefab.GetComponent<EnemyCharacter>();
            using (var so = new SerializedObject(character))
            {
                Assert.That(so.FindProperty("_maxHealth").floatValue, Is.EqualTo(100f).Within(0.01f), path);
            }

            MeleeAttack melee = prefab.GetComponent<MeleeAttack>();
            Assert.That(melee, Is.Not.Null, path);
            Assert.That(melee.EditorEffectiveRange, Is.EqualTo(1.5f).Within(0.001f), path);
            Assert.That(melee.EditorDetectionCenterOffset, Is.EqualTo(0f).Within(0.001f), path);
            using (var so = new SerializedObject(melee))
            {
                SerializedProperty p = so.FindProperty("_defaultParameters");
                Assert.That(p.FindPropertyRelative("_damage").floatValue, Is.EqualTo(expectedDamage).Within(0.001f), path);
                Assert.That(p.FindPropertyRelative("_cooldownSeconds").floatValue, Is.EqualTo(2f).Within(0.001f), path);
                Assert.That(p.FindPropertyRelative("_knockbackForce").floatValue, Is.EqualTo(7f).Within(0.001f), path);
            }

            EnemyCombatAIController combat = prefab.GetComponent<EnemyCombatAIController>();
            Assert.That(combat.AnticipationDurationSeconds, Is.EqualTo(0.5f).Within(0.001f), path);
            using (var so = new SerializedObject(combat))
            {
                Assert.That(so.FindProperty("_consumeCooldownOnCancel").boolValue, Is.True, path);
                Assert.That(so.FindProperty("_trackAimDuringPreparation").boolValue, Is.False, path);
                Assert.That(so.FindProperty("_cancelPreparationOnTargetOrSightLoss").boolValue, Is.False, path);
            }

            EnemyContactDamageController contact = prefab.GetComponent<EnemyContactDamageController>();
            Assert.That(contact, Is.Not.Null, path);
            Assert.That(contact.IsEnabled, Is.True, path);
            Assert.That(contact.ContactDamageRatio, Is.EqualTo(0.20f).Within(0.001f), path);
            Assert.That(contact.PerPlayerCooldownSeconds, Is.EqualTo(1.0f).Within(0.001f), path);

            EnemyMovementAIController movement = prefab.GetComponent<EnemyMovementAIController>();
            using (var so = new SerializedObject(movement))
            {
                float patrolSpeed = so.FindProperty("_patrolSpeed").floatValue;
                float pursuitMult = so.FindProperty("_pursuitSpeedMultiplier").floatValue;
                Assert.That(patrolSpeed, Is.EqualTo(expectedPatrolSpeed).Within(0.001f), path);
                Assert.That(patrolSpeed * pursuitMult, Is.EqualTo(expectedPursuitSpeed).Within(0.001f), path);
                Assert.That(so.FindProperty("_detectionRange").floatValue, Is.EqualTo(4f).Within(0.001f), path);
                Assert.That(so.FindProperty("_leashRadius").floatValue, Is.EqualTo(12f).Within(0.001f), path);
                Assert.That(so.FindProperty("_attackRange").floatValue, Is.EqualTo(1.25f).Within(0.001f), path);
                Assert.That(so.FindProperty("_targetReevaluationIntervalSeconds").floatValue, Is.EqualTo(1.0f).Within(0.001f), path);
                Assert.That(so.FindProperty("_lostTargetSearchDurationSeconds").floatValue, Is.EqualTo(3.0f).Within(0.001f), path);
                Assert.That(so.FindProperty("_requireSameElevationForAttack").boolValue, Is.True, path);
                Assert.That(so.FindProperty("_chaseDuringAttackCooldown").boolValue, Is.True, path);
            }

            KillExperienceSource xp = prefab.GetComponent<KillExperienceSource>();
            Assert.That(xp.BaseKillExperience, Is.EqualTo(expectedXp).Within(0.001f), path);

            LootContainerRandomContentConfig loot = prefab.GetComponent<LootContainerRandomContentConfig>();
            Assert.That(loot.Table, Is.Not.Null, path);
            Assert.That(loot.Table.name, Is.EqualTo(expectedTableName), path);
            Assert.That(loot.Table.AllowEmpty, Is.True, path);
            Assert.That(loot.Table.MinimumDistinctStacks, Is.EqualTo(0), path);

            EnemySpawnMetadata meta = prefab.GetComponent<EnemySpawnMetadata>();
            Assert.That(meta, Is.Not.Null, path);
            Assert.That(meta.EnemyId, Is.EqualTo(expectedEnemyId), path);
            Assert.That(meta.SpawnWeight, Is.EqualTo(40), path);
            Assert.That(meta.ThreatCost, Is.EqualTo(expectedThreatCost), path);
        }
    }
}

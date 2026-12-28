using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior;
using Spawning;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Enemies
{
    public sealed class Us103SkeletonWarriorTests
    {
        private const string DefensivePrefabPath = "Assets/Prefabs/Enemies/SkeletonWarriorDefensive.prefab";
        private const string OffensivePrefabPath = "Assets/Prefabs/Enemies/SkeletonWarriorOffensive.prefab";
        private const string DefensiveConfigPath = "Assets/Scriptable Objects/SkeletonWarriorDefensiveConfig.asset";
        private const string OffensiveConfigPath = "Assets/Scriptable Objects/SkeletonWarriorOffensiveConfig.asset";
        private const string LootTablePath = "Assets/Scriptable Objects/Loot/Tables/SkeletonWarriorLootTable.asset";
        private const string AudioConfigPath = "Assets/Scriptable Objects/Audio/SkeletonWarriorAudioConfig.asset";
        private const string LootCatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";

        [Test]
        public void ProfileRules_ManualAndRandom5050Assignment_AreDeterministicAndBalanced()
        {
            Assert.That(
                SkeletonWarriorProfileRules.ResolveProfile(SkeletonWarriorProfileAssignmentMode.ManualDefensive, null),
                Is.EqualTo(SkeletonWarriorProfileType.Defensive));
            Assert.That(
                SkeletonWarriorProfileRules.ResolveProfile(SkeletonWarriorProfileAssignmentMode.ManualOffensive, null),
                Is.EqualTo(SkeletonWarriorProfileType.Offensive));
            Assert.Throws<ArgumentNullException>(() =>
                SkeletonWarriorProfileRules.ResolveProfile(SkeletonWarriorProfileAssignmentMode.Random5050, null));

            var rng = new System.Random(2026);
            int defensive = 0;
            int offensive = 0;
            const int samples = 4000;
            for (int i = 0; i < samples; i++)
            {
                if (SkeletonWarriorProfileRules.ResolveProfile(SkeletonWarriorProfileAssignmentMode.Random5050, rng)
                    == SkeletonWarriorProfileType.Defensive)
                {
                    defensive++;
                }
                else
                {
                    offensive++;
                }
            }

            float defRatio = defensive / (float)samples;
            Assert.That(defRatio, Is.InRange(0.46f, 0.54f), "Random assignment must split 50/50.");
            Assert.That(offensive, Is.EqualTo(samples - defensive));
            Assert.That(SkeletonWarriorProfileRules.GetMvpProfileId(SkeletonWarriorProfileType.Defensive),
                Is.EqualTo(MvpEnemyCatalog.SkeletonWarriorDefensiveId));
            Assert.That(SkeletonWarriorProfileRules.GetMvpProfileId(SkeletonWarriorProfileType.Offensive),
                Is.EqualTo(MvpEnemyCatalog.SkeletonWarriorOffensiveId));
            Assert.That(SkeletonWarriorProfileRules.MatchesArchetypeOrProfile("skeleton-warrior"), Is.True);
            Assert.That(SkeletonWarriorProfileRules.MatchesArchetypeOrProfile("esqueleto-guerrero"), Is.True);
            Assert.That(SkeletonWarriorProfileRules.UsesTerrestrialStandardCapabilities(EnemyVerticalCapabilities.TerrestrialStandard), Is.True);
        }

        [Test]
        public void EncounterCompositionSpec_ArchetypeKeyAllowsBothProfiles_WithoutDuplicatingSpawnWeight()
        {
            var archetypeSpec = new EncounterCompositionSpec(
                encounterChance: 1f,
                minEnemies: 1,
                maxEnemies: 2,
                threatBudget: 12,
                allowedEnemyIds: new[] { "skeleton-warrior" },
                profile: null);

            Assert.That(archetypeSpec.IsAllowed(MvpEnemyCatalog.SkeletonWarriorDefensiveId), Is.True);
            Assert.That(archetypeSpec.IsAllowed(MvpEnemyCatalog.SkeletonWarriorOffensiveId), Is.True);
            Assert.That(archetypeSpec.IsAllowed(MvpEnemyCatalog.GreenSlimeId), Is.False);

            var manualDefSpec = new EncounterCompositionSpec(
                encounterChance: 1f,
                minEnemies: 1,
                maxEnemies: 2,
                threatBudget: 12,
                allowedEnemyIds: new[] { MvpEnemyCatalog.SkeletonWarriorDefensiveId },
                profile: null);

            Assert.That(manualDefSpec.IsAllowed(MvpEnemyCatalog.SkeletonWarriorDefensiveId), Is.True);
            Assert.That(manualDefSpec.IsAllowed(MvpEnemyCatalog.SkeletonWarriorOffensiveId), Is.False);

            var spanishAliasSpec = new EncounterCompositionSpec(
                encounterChance: 1f,
                minEnemies: 1,
                maxEnemies: 2,
                threatBudget: 12,
                allowedEnemyIds: new[] { "esqueleto-guerrero" },
                profile: null);

            Assert.That(spanishAliasSpec.IsAllowed(MvpEnemyCatalog.SkeletonWarriorDefensiveId), Is.True);
            Assert.That(spanishAliasSpec.IsAllowed(MvpEnemyCatalog.SkeletonWarriorOffensiveId), Is.True);

            var candidates = new[]
            {
                new EnemySpawnCandidate<string>("green-slime", MvpEnemyCatalog.GreenSlimeId, 40, 4),
                new EnemySpawnCandidate<string>("def", MvpEnemyCatalog.SkeletonWarriorDefensiveId, 40, 6),
                new EnemySpawnCandidate<string>("off", MvpEnemyCatalog.SkeletonWarriorOffensiveId, 40, 6),
            };
            var rng = new System.Random(103);
            int slimeCount = 0;
            int warriorDefCount = 0;
            int warriorOffCount = 0;
            const int samples = 3000;
            for (int i = 0; i < samples; i++)
            {
                Assert.That(WeightedEnemySelector.TrySelect(candidates, "catacombs", 100, rng, out var picked), Is.True);
                if (picked.EnemyId == MvpEnemyCatalog.GreenSlimeId) slimeCount++;
                else if (picked.EnemyId == MvpEnemyCatalog.SkeletonWarriorDefensiveId) warriorDefCount++;
                else if (picked.EnemyId == MvpEnemyCatalog.SkeletonWarriorOffensiveId) warriorOffCount++;
            }

            Assert.That(slimeCount / (float)samples, Is.InRange(0.45f, 0.55f));
            Assert.That((warriorDefCount + warriorOffCount) / (float)samples, Is.InRange(0.45f, 0.55f));
            Assert.That(warriorDefCount / (float)(warriorDefCount + warriorOffCount), Is.InRange(0.45f, 0.55f));
        }

        [Test]
        public void ShieldRules_ActivationRespectsPhaseAndStun_WhileKeepingShieldOnSlowAndRoot()
        {
            // Pursuit / positioning / remaining cooldown (Grounded, not attacking, not stunned) => RAISED
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, isAlive: true, isOnPursuit: true, isReturningHome: false,
                isPreparingAttack: false, isResolvingAttackImpact: false, isInRecovery: false,
                isStunned: false, verticalState: VerticalMovementState.Grounded), Is.True);

            // Offensive never raises shield
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Offensive, true, true, false, false, false, false, false,
                VerticalMovementState.Grounded), Is.False);

            // Idle / Patrol / ReturnHome / Dead / Attack phases / Stun / Falling / Landing / Climbing => LOWERED
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, false, true, false, false, false, false, false,
                VerticalMovementState.Grounded), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, false, false, false, false, false, false,
                VerticalMovementState.Grounded), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, true, true, false, false, false, false,
                VerticalMovementState.Grounded), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, true, false, true, false, false, false,
                VerticalMovementState.Grounded), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, true, false, false, true, false, false,
                VerticalMovementState.Grounded), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, true, false, false, false, true, false,
                VerticalMovementState.Grounded), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, true, false, false, false, false, true,
                VerticalMovementState.Grounded), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, true, false, false, false, false, false,
                VerticalMovementState.Falling), Is.False);
            Assert.That(SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                SkeletonWarriorProfileType.Defensive, true, true, false, false, false, false, false,
                VerticalMovementState.Landing), Is.False);

            // Guard speed multiplier: 0.7 * 1.2 = 0.84 u/s
            Assert.That(SkeletonWarriorShieldRules.ResolveGuardMovementSpeedMultiplier(true, 0.7f),
                Is.EqualTo(0.7f).Within(0.001f));
            Assert.That(SkeletonWarriorShieldRules.ResolveGuardMovementSpeedMultiplier(false, 0.7f),
                Is.EqualTo(1.0f).Within(0.001f));
        }

        [Test]
        public void ShieldRules_Directional120Arc_EvaluatesImpactDirection_Physical100_Magical35_TrueDamageUnblocked()
        {
            var facing = Vector2.right;
            var id = new EntityId(1);
            var target = new EntityId(2);

            // Frontal incoming attack travels LEFT toward right-facing warrior
            var frontPhys = new DamageRequest(id, target, 25f, DamageType.Physical, Vector2.left, Vector2.zero, 1, knockbackForce: 7f);
            float mitigatedFront = SkeletonWarriorShieldRules.CalculateMitigatedDamage(
                true, 120f, 1.0f, 0.35f, facing, in frontPhys, 25f, out bool blockedFront);
            Assert.That(blockedFront, Is.True);
            Assert.That(mitigatedFront, Is.EqualTo(0f).Within(0.001f));

            // Boundary at +59 deg (inside 120 deg cone) vs +61 deg (outside)
            Vector2 insideOriginDir = new Vector2(Mathf.Cos(59f * Mathf.Deg2Rad), Mathf.Sin(59f * Mathf.Deg2Rad));
            var insideReq = new DamageRequest(id, target, 20f, DamageType.Physical, -insideOriginDir, Vector2.zero, 1);
            float mitigatedInside = SkeletonWarriorShieldRules.CalculateMitigatedDamage(
                true, 120f, 1.0f, 0.35f, facing, in insideReq, 20f, out bool blockedInside);
            Assert.That(blockedInside, Is.True);
            Assert.That(mitigatedInside, Is.EqualTo(0f).Within(0.001f));

            Vector2 outsideOriginDir = new Vector2(Mathf.Cos(61f * Mathf.Deg2Rad), Mathf.Sin(61f * Mathf.Deg2Rad));
            var outsideReq = new DamageRequest(id, target, 20f, DamageType.Physical, -outsideOriginDir, Vector2.zero, 1);
            float mitigatedOutside = SkeletonWarriorShieldRules.CalculateMitigatedDamage(
                true, 120f, 1.0f, 0.35f, facing, in outsideReq, 20f, out bool blockedOutside);
            Assert.That(blockedOutside, Is.False);
            Assert.That(mitigatedOutside, Is.EqualTo(20f).Within(0.001f));

            // Rear attack travels RIGHT (same as facing)
            var rearReq = new DamageRequest(id, target, 20f, DamageType.Physical, Vector2.right, Vector2.zero, 1);
            float mitigatedRear = SkeletonWarriorShieldRules.CalculateMitigatedDamage(
                true, 120f, 1.0f, 0.35f, facing, in rearReq, 20f, out bool blockedRear);
            Assert.That(blockedRear, Is.False);
            Assert.That(mitigatedRear, Is.EqualTo(20f).Within(0.001f));

            // Magical attack inside cone: 35% absorption => 65% remaining
            var frontMagic = new DamageRequest(id, target, 100f, DamageType.Magical, Vector2.left, Vector2.zero, 1);
            float mitigatedMagic = SkeletonWarriorShieldRules.CalculateMitigatedDamage(
                true, 120f, 1.0f, 0.35f, facing, in frontMagic, 100f, out bool blockedMagic);
            Assert.That(blockedMagic, Is.True);
            Assert.That(mitigatedMagic, Is.EqualTo(65f).Within(0.01f));

            // Hybrid secondary magical component inside cone
            float secondaryMitigated = SkeletonWarriorShieldRules.CalculateHybridSecondaryMagicalMitigation(
                true, 120f, 0.35f, facing, in frontPhys, 20f, out bool secondaryBlocked);
            Assert.That(secondaryBlocked, Is.True);
            Assert.That(secondaryMitigated, Is.EqualTo(13f).Within(0.01f));

            // TrueDamage (e.g. fall damage) is never blocked
            var trueDmg = new DamageRequest(default, target, 10f, DamageType.TrueDamage, Vector2.left, Vector2.zero, 1);
            float mitigatedTrue = SkeletonWarriorShieldRules.CalculateMitigatedDamage(
                true, 120f, 1.0f, 0.35f, facing, in trueDmg, 10f, out bool blockedTrue);
            Assert.That(blockedTrue, Is.False);
            Assert.That(mitigatedTrue, Is.EqualTo(10f).Within(0.001f));
        }

        [Test]
        public void CombatRules_SectorsKnockbackAndTimings_MatchGd28Table()
        {
            Vector2 origin = Vector2.zero;
            Vector2 dir = Vector2.up;

            // Defensive 90° sector, reach 1.5 u
            Assert.That(SkeletonWarriorCombatRules.IsTargetWithinSlashSector(origin, dir, new Vector2(0f, 1.5f), 1.5f, 90f), Is.True);
            Assert.That(SkeletonWarriorCombatRules.IsTargetWithinSlashSector(origin, dir, new Vector2(0f, 1.55f), 1.5f, 90f), Is.False);
            Assert.That(SkeletonWarriorCombatRules.IsTargetWithinSlashSector(origin, dir, new Vector2(0.7f, 0.7f), 1.5f, 90f), Is.True); // 45°
            Assert.That(SkeletonWarriorCombatRules.IsTargetWithinSlashSector(origin, dir, new Vector2(0.8f, 0.7f), 1.5f, 90f), Is.False); // ~48.8°

            // Offensive 120° sector, reach 1.5 u
            Assert.That(SkeletonWarriorCombatRules.IsTargetWithinSlashSector(origin, dir, new Vector2(0.8f, 0.7f), 1.5f, 120f), Is.True); // ~48.8° <= 60°
            Assert.That(SkeletonWarriorCombatRules.IsTargetWithinSlashSector(origin, dir, new Vector2(1.0f, 0.4f), 1.5f, 120f), Is.False); // ~68.2° > 60°

            // Knockback: Defensive slash 0 = 7; Offensive slash 0 = 0, slash 1 = 7
            Assert.That(SkeletonWarriorCombatRules.GetKnockbackForSlashIndex(SkeletonWarriorProfileType.Defensive, 0, 7f), Is.EqualTo(7f));
            Assert.That(SkeletonWarriorCombatRules.GetKnockbackForSlashIndex(SkeletonWarriorProfileType.Offensive, 0, 7f), Is.EqualTo(0f));
            Assert.That(SkeletonWarriorCombatRules.GetKnockbackForSlashIndex(SkeletonWarriorProfileType.Offensive, 1, 7f), Is.EqualTo(7f));

            // Timings from GD-28 §4 & §9
            Assert.That(SkeletonWarriorCombatRules.ComputeMinimumIntervalBetweenSequences(0.75f, 1, 0f, 2.5f),
                Is.EqualTo(3.25f).Within(0.001f));
            Assert.That(SkeletonWarriorCombatRules.ComputeTotalComboActiveDuration(0.5f, 2, 0.3f, 0.5f),
                Is.EqualTo(1.3f).Within(0.001f));
            Assert.That(SkeletonWarriorCombatRules.ComputeMinimumIntervalBetweenSequences(0.5f, 2, 0.3f, 2.0f),
                Is.EqualTo(2.8f).Within(0.001f));
            Assert.That(SkeletonWarriorCombatRules.HasFollowUpSlash(0, 2), Is.True);
            Assert.That(SkeletonWarriorCombatRules.HasFollowUpSlash(1, 2), Is.False);
            Assert.That(SkeletonWarriorCombatRules.HasFollowUpSlash(0, 1), Is.False);
        }

        [Test]
        public void DefensiveAndOffensivePrefabs_MatchGd28StatsAndAuditParameters()
        {
            AssertWarriorPrefab(
                DefensivePrefabPath,
                DefensiveConfigPath,
                MvpEnemyCatalog.SkeletonWarriorDefensiveId,
                SkeletonWarriorProfileType.Defensive,
                expectedHp: 125f,
                expectedPatrolSpeed: 0.6f,
                expectedPursuitSpeed: 1.2f,
                expectedWindup: 0.75f,
                expectedRecovery: 0.75f,
                expectedCooldown: 2.5f,
                expectedSlashCount: 1,
                expectedSlashArc: 90f,
                expectedDamage: 15f,
                expectShieldController: true);

            AssertWarriorPrefab(
                OffensivePrefabPath,
                OffensiveConfigPath,
                MvpEnemyCatalog.SkeletonWarriorOffensiveId,
                SkeletonWarriorProfileType.Offensive,
                expectedHp: 100f,
                expectedPatrolSpeed: 0.75f,
                expectedPursuitSpeed: 1.5f,
                expectedWindup: 0.5f,
                expectedRecovery: 0.5f,
                expectedCooldown: 2.0f,
                expectedSlashCount: 2,
                expectedSlashArc: 120f,
                expectedDamage: 10f,
                expectShieldController: false);
        }

        [Test]
        public void SharedLootTableAndAudioConfig_AreValidAndExcludeCarriedWeapons()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(LootTablePath);
            LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(LootCatalogPath);
            Assert.That(table, Is.Not.Null, "Missing SkeletonWarriorLootTable.asset");
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                table, catalog, 6, NetworkLootContainer.MaxDistinctLootTypes, out var snapshot, out string error), Is.True, error);

            bool hasWitheredBone = false;
            bool hasAncientArmor = false;
            SerializedObject soTable = new SerializedObject(table);
            SerializedProperty entries = soTable.FindProperty("_entries");
            Assert.That(entries.arraySize, Is.GreaterThanOrEqualTo(2));

            for (int i = 0; i < entries.arraySize; i++)
            {
                LootDefinition def = entries.GetArrayElementAtIndex(i).FindPropertyRelative("_definition").objectReferenceValue as LootDefinition;
                Assert.That(def, Is.Not.Null);
                Assert.That(def.WeaponDefinition, Is.Null, $"Warrior loot table must not guarantee carried weapons ({def.Id}).");
                Assert.That(def.ShieldDefinition, Is.Null, $"Warrior loot table must not guarantee carried shields ({def.Id}).");

                if (def.Id == "RES_WITHERED_BONE")
                {
                    hasWitheredBone = true;
                    Assert.That(def.StackMax, Is.EqualTo(10));
                    Assert.That(def.ObjectValue, Is.EqualTo(10));
                    Assert.That(def.Rarity, Is.EqualTo(LootRarity.Common));
                }
                else if (def.Id == "RES_ANCIENT_ARMOR")
                {
                    hasAncientArmor = true;
                    Assert.That(def.StackMax, Is.EqualTo(5));
                    Assert.That(def.ObjectValue, Is.EqualTo(30));
                    Assert.That(def.Rarity, Is.EqualTo(LootRarity.Uncommon));
                }
            }

            Assert.That(hasWitheredBone, Is.True, "Missing RES_WITHERED_BONE in SkeletonWarriorLootTable.");
            Assert.That(hasAncientArmor, Is.True, "Missing RES_ANCIENT_ARMOR in SkeletonWarriorLootTable.");
            Assert.That(snapshot.EntryCount, Is.GreaterThanOrEqualTo(2));

            // Collapse reinforcement reward rules: 25% of 15 = 3.75 -> 4; assist 7.5 * 0.25 = 1.875 -> 2.
            Assert.That(EnemyReinforcementRewardRules.ResolveKillExperience(15f, EnemyPopulationOrigin.Bootstrap), Is.EqualTo(15L));
            Assert.That(EnemyReinforcementRewardRules.ResolveKillExperience(15f, EnemyPopulationOrigin.Reinforcement), Is.EqualTo(4L));
            Assert.That(EnemyReinforcementRewardRules.ResolveAssistExperience(15f, EnemyPopulationOrigin.Reinforcement), Is.EqualTo(2L));
            Assert.That(EnemyReinforcementRewardRules.ResolveLootDropProbabilityMultiplier(EnemyPopulationOrigin.Reinforcement),
                Is.EqualTo(0.25f).Within(0.001f));

            EnemyAudioConfig audio = AssetDatabase.LoadAssetAtPath<EnemyAudioConfig>(AudioConfigPath);
            Assert.That(audio, Is.Not.Null, "Missing SkeletonWarriorAudioConfig.asset");
            Assert.That(audio.EnemyType, Is.EqualTo(EnemyAudioType.Skeleton));
            Assert.That(audio.TryGetWwiseEventId("warrior_shield_block", out _), Is.True);
            Assert.That(audio.TryGetWwiseEventId("warrior_slash", out _), Is.True);
        }

        private static void AssertWarriorPrefab(
            string prefabPath,
            string configPath,
            string expectedProfileId,
            SkeletonWarriorProfileType expectedProfile,
            float expectedHp,
            float expectedPatrolSpeed,
            float expectedPursuitSpeed,
            float expectedWindup,
            float expectedRecovery,
            float expectedCooldown,
            int expectedSlashCount,
            float expectedSlashArc,
            float expectedDamage,
            bool expectShieldController)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, $"Missing prefab at {prefabPath}");

            SkeletonWarriorProfileConfig config = AssetDatabase.LoadAssetAtPath<SkeletonWarriorProfileConfig>(configPath);
            Assert.That(config, Is.Not.Null, $"Missing config at {configPath}");
            Assert.That(config.TryValidate(out string configErr), Is.True, configErr);
            Assert.That(config.Profile, Is.EqualTo(expectedProfile));
            Assert.That(config.MaxHealth, Is.EqualTo(expectedHp).Within(0.001f));
            Assert.That(config.PatrolSpeed, Is.EqualTo(expectedPatrolSpeed).Within(0.001f));
            Assert.That(config.PursuitSpeed, Is.EqualTo(expectedPursuitSpeed).Within(0.001f));
            Assert.That(config.SlashCount, Is.EqualTo(expectedSlashCount));
            Assert.That(config.SlashArcDegrees, Is.EqualTo(expectedSlashArc).Within(0.001f));
            Assert.That(config.SlashReach, Is.EqualTo(1.5f).Within(0.001f));
            Assert.That(config.DamagePerSlash, Is.EqualTo(expectedDamage).Within(0.001f));
            Assert.That(config.FinalSlashKnockback, Is.EqualTo(7f).Within(0.001f));
            Assert.That(config.WindupSeconds, Is.EqualTo(expectedWindup).Within(0.001f));
            Assert.That(config.RecoverySeconds, Is.EqualTo(expectedRecovery).Within(0.001f));
            Assert.That(config.CooldownFromLastImpactSeconds, Is.EqualTo(expectedCooldown).Within(0.001f));

            EnemyCharacter character = prefab.GetComponent<EnemyCharacter>();
            Assert.That(character, Is.Not.Null);
            Assert.That(character.MaxHealth, Is.EqualTo(expectedHp).Within(0.001f));
            Assert.That(character.IsKnockbackImmune, Is.False);
            Assert.That(character.IsStunImmune, Is.False);

            // Neutral elemental affinities (x1)
            FieldInfo affinityField = typeof(EnemyCharacter).GetField("_elementalAffinity", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(affinityField, Is.Not.Null);
            var affinity = (ElementalAffinityProfile)affinityField.GetValue(character);
            Assert.That(affinity.GetMultiplier(ImbueElement.Fire), Is.EqualTo(1.0f));
            Assert.That(affinity.GetMultiplier(ImbueElement.Ice), Is.EqualTo(1.0f));
            Assert.That(affinity.GetMultiplier(ImbueElement.Lightning), Is.EqualTo(1.0f));
            Assert.That(affinity.GetMultiplier(ImbueElement.Toxic), Is.EqualTo(1.0f));

            EnemyMovementAIController move = prefab.GetComponent<EnemyMovementAIController>();
            Assert.That(move, Is.Not.Null);
            SerializedObject soMove = new SerializedObject(move);
            Assert.That(soMove.FindProperty("_patrolSpeed").floatValue, Is.EqualTo(expectedPatrolSpeed).Within(0.001f));
            float pursuitMult = soMove.FindProperty("_pursuitSpeedMultiplier").floatValue;
            Assert.That(expectedPatrolSpeed * pursuitMult, Is.EqualTo(expectedPursuitSpeed).Within(0.01f));
            Assert.That(soMove.FindProperty("_detectionRange").floatValue, Is.EqualTo(5f).Within(0.001f));
            Assert.That(soMove.FindProperty("_leashRadius").floatValue, Is.EqualTo(12f).Within(0.001f));
            Assert.That(soMove.FindProperty("_attackRange").floatValue, Is.EqualTo(1.25f).Within(0.001f));
            Assert.That(soMove.FindProperty("_attackExitRangeMargin").floatValue, Is.EqualTo(0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_minAttackStateDurationSeconds").floatValue, Is.EqualTo(0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_enableSurroundSlots").boolValue, Is.False);
            Assert.That(soMove.FindProperty("_chaseDuringAttackCooldown").boolValue, Is.True);
            Assert.That(soMove.FindProperty("_targetReevaluationIntervalSeconds").floatValue, Is.EqualTo(1f).Within(0.001f));
            Assert.That(soMove.FindProperty("_lostTargetSearchDurationSeconds").floatValue, Is.EqualTo(3f).Within(0.001f));
            Assert.That(soMove.FindProperty("_requireSameElevationForAttack").boolValue, Is.True);
            Assert.That(soMove.FindProperty("_aggroAlertDuration").floatValue, Is.EqualTo(3f).Within(0.001f));
            Assert.That(soMove.FindProperty("_scanInterval").floatValue, Is.EqualTo(0.1f).Within(0.001f));
            Assert.That(SkeletonWarriorProfileRules.UsesTerrestrialStandardCapabilities(move.VerticalCapabilities), Is.True);

            EnemyCombatAIController combat = prefab.GetComponent<EnemyCombatAIController>();
            Assert.That(combat, Is.Not.Null);
            SerializedObject soCombat = new SerializedObject(combat);
            Assert.That(soCombat.FindProperty("_anticipationDurationSeconds").floatValue, Is.EqualTo(expectedWindup).Within(0.001f));
            Assert.That(soCombat.FindProperty("_recoveryDurationSeconds").floatValue, Is.EqualTo(expectedRecovery).Within(0.001f));
            Assert.That(soCombat.FindProperty("_consumeCooldownOnCancel").boolValue, Is.True);
            Assert.That(soCombat.FindProperty("_trackAimDuringPreparation").boolValue, Is.False);
            Assert.That(soCombat.FindProperty("_cancelPreparationOnTargetOrSightLoss").boolValue, Is.False);

            SkeletonWarriorSlashAttack slash = prefab.GetComponent<SkeletonWarriorSlashAttack>();
            Assert.That(slash, Is.Not.Null);
            Assert.That(soCombat.FindProperty("_activeAttackSource").objectReferenceValue, Is.EqualTo(slash));

            SkeletonWarriorShieldDefenseController shield = prefab.GetComponent<SkeletonWarriorShieldDefenseController>();
            if (expectShieldController)
            {
                Assert.That(shield, Is.Not.Null);
                Assert.That(shield.ProfileConfig, Is.EqualTo(config));
            }
            else
            {
                Assert.That(shield, Is.Null);
            }

            EnemyCombatPresenter combatPresenter = prefab.GetComponentInChildren<EnemyCombatPresenter>(true);
            Assert.That(combatPresenter, Is.Not.Null);
            SerializedObject soPresenter = new SerializedObject(combatPresenter);
            Assert.That(soPresenter.FindProperty("_hideWeaponAtEnd").boolValue, Is.False);

            EnemyContactDamageController contact = prefab.GetComponent<EnemyContactDamageController>();
            Assert.That(contact, Is.Not.Null);
            Assert.That(contact.IsEnabled, Is.False);

            EnemySpawnMetadata spawnMeta = prefab.GetComponent<EnemySpawnMetadata>();
            Assert.That(spawnMeta, Is.Not.Null);
            Assert.That(spawnMeta.EnemyId, Is.EqualTo(expectedProfileId));
            Assert.That(spawnMeta.ThreatCost, Is.EqualTo(6));
            Assert.That(spawnMeta.SpawnWeight, Is.EqualTo(40));

            KillExperienceSource xp = prefab.GetComponent<KillExperienceSource>();
            Assert.That(xp, Is.Not.Null);
            Assert.That(xp.BaseKillExperience, Is.EqualTo(15f).Within(0.001f));

            ExtractionProgressDefeatSource progress = prefab.GetComponent<ExtractionProgressDefeatSource>();
            Assert.That(progress, Is.Not.Null);
            Assert.That(progress.DefeatProgressReward, Is.EqualTo(15));

            EnemyMissionProgressDefeatSource mission = prefab.GetComponent<EnemyMissionProgressDefeatSource>();
            Assert.That(mission, Is.Not.Null);
            Assert.That(mission.TargetId, Is.EqualTo("skeleton"));
            Assert.That(mission.AdditionalTargetIds, Does.Contain("skeleton-warrior"));
            Assert.That(mission.AdditionalTargetIds, Does.Contain(expectedProfileId));

            LootContainerRandomContentConfig lootCfg = prefab.GetComponent<LootContainerRandomContentConfig>();
            Assert.That(lootCfg, Is.Not.Null);
            SerializedObject soLoot = new SerializedObject(lootCfg);
            Assert.That(soLoot.FindProperty("_table").objectReferenceValue,
                Is.EqualTo(AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(LootTablePath)));

            Assert.That(prefab.GetComponent<SkeletonWarriorVisualPresenter>(), Is.Not.Null);
        }
    }
}

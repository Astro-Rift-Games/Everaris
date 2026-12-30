using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Enemies
{
    public sealed class Us105MvpCatalogAndRewardsTests
    {
        [Test]
        public void MvpEnemyCatalog_DefinesSevenProfilesAcrossFourFamilies_AndExcludesLegacyEnemies()
        {
            Assert.That(MvpEnemyCatalog.AllProfiles.Count, Is.EqualTo(7));
            Assert.That(MvpEnemyCatalog.AllProfiles.Select(p => p.Family).Distinct().Count(), Is.EqualTo(4));

            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("green-slime"), Is.True);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("red-slime"), Is.True);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("skeleton-ranged"), Is.True);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("skeleton-warrior-defensive"), Is.True);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("skeleton-warrior-offensive"), Is.True);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("specter"), Is.True);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("bone-golem"), Is.True);

            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("blue-slime"), Is.False);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("goblin"), Is.False);
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("bat"), Is.False);
            Assert.That(MvpEnemyCatalog.IsExcludedLegacyEnemy("blue-slime"), Is.True);
            Assert.That(MvpEnemyCatalog.IsExcludedLegacyEnemy("goblin"), Is.True);
            Assert.That(MvpEnemyCatalog.IsExcludedLegacyEnemy("bat"), Is.True);
        }

        [Test]
        public void WeightedEnemySelector_GroupsWarriorVariantsByArchetype_WithoutDoublingArchetypeWeight()
        {
            var candidates = new[]
            {
                new EnemySpawnCandidate<string>("green-slime", MvpEnemyCatalog.GreenSlimeId, 40, 4),
                new EnemySpawnCandidate<string>("warrior-def", MvpEnemyCatalog.SkeletonWarriorDefensiveId, 40, 6),
                new EnemySpawnCandidate<string>("warrior-off", MvpEnemyCatalog.SkeletonWarriorOffensiveId, 40, 6),
            };

            int slimeCount = 0;
            int warriorDefCount = 0;
            int warriorOffCount = 0;
            var rng = new System.Random(2026);

            const int samples = 3000;
            for (int i = 0; i < samples; i++)
            {
                Assert.That(WeightedEnemySelector.TrySelect(candidates, "catacombs", 100, rng, out var picked), Is.True);
                if (picked.EnemyId == MvpEnemyCatalog.GreenSlimeId) slimeCount++;
                else if (picked.EnemyId == MvpEnemyCatalog.SkeletonWarriorDefensiveId) warriorDefCount++;
                else if (picked.EnemyId == MvpEnemyCatalog.SkeletonWarriorOffensiveId) warriorOffCount++;
            }

            float slimeRatio = slimeCount / (float)samples;
            float totalWarriorRatio = (warriorDefCount + warriorOffCount) / (float)samples;
            Assert.That(slimeRatio, Is.InRange(0.45f, 0.55f), "Slime vs Warrior archetype must be ~50/50.");
            Assert.That(totalWarriorRatio, Is.InRange(0.45f, 0.55f), "Both warrior profiles share one archetype weight.");
            Assert.That(warriorDefCount, Is.GreaterThan(600));
            Assert.That(warriorOffCount, Is.GreaterThan(600));
        }

        [Test]
        public void SystemsPrefab_ContainsOnlyTheSevenUniqueMvpPrefabs()
        {
            GameObject systems = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Systems.prefab");
            Assert.That(systems, Is.Not.Null);
            FusionSessionLauncher launcher = systems.GetComponentInChildren<FusionSessionLauncher>(true);
            Assert.That(launcher, Is.Not.Null);

            FieldInfo field = typeof(FusionSessionLauncher).GetField(
                "_enemyPrefabs",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            NetworkPrefabRef[] refs = field.GetValue(launcher) as NetworkPrefabRef[];
            Assert.That(refs, Is.Not.Null);
            Assert.That(refs.Length, Is.EqualTo(7));

            var guids = new HashSet<string>();
            var resolvedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (NetworkPrefabRef prefabRef in refs)
            {
                Assert.That(prefabRef.IsValid, Is.True);
                string guid = ((NetworkObjectGuid)prefabRef).ToUnityGuidString();
                Assert.That(guids.Add(guid), Is.True, "Duplicate enemy prefab in Systems.prefab.");
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Assert.That(path, Does.Not.Contain("BlueSlime"));
                GameObject enemyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.That(enemyPrefab, Is.Not.Null, $"Missing enemy prefab at {path}");
                var candidate = EnemySpawnCandidateResolver.ResolveCandidateFromGameObject(path, enemyPrefab);
                resolvedIds.Add(MvpEnemyCatalog.NormalizeId(candidate.EnemyId));
            }

            foreach (MvpEnemyProfile profile in MvpEnemyCatalog.AllProfiles)
            {
                Assert.That(resolvedIds, Does.Contain(profile.ProfileId),
                    $"Missing MVP profile prefab in Systems.prefab: {profile.ProfileId}");
            }
        }

        [Test]
        public void DefaultDungeonPressureConfig_ScalesBudgetsFourfold()
        {
            DungeonPressureConfig cfg = AssetDatabase.LoadAssetAtPath<DungeonPressureConfig>(
                "Assets/Scriptable Objects/DefaultDungeonPressureConfig.asset");
            Assert.That(cfg, Is.Not.Null);
            Assert.That(cfg.Validate(out string error), Is.True, error);
            Assert.That(cfg.GetPolicy(DungeonPressurePhase.Reinforcements).PopulationBudget, Is.EqualTo(20));
            Assert.That(cfg.GetPolicy(DungeonPressurePhase.CriticalPressure).PopulationBudget, Is.EqualTo(40));
            Assert.That(cfg.GetPolicy(DungeonPressurePhase.Collapse).PopulationBudget, Is.EqualTo(48));
        }

        [Test]
        public void ReinforcementRewardRules_PreservesFloatDecimalsBeforeRounding()
        {
            Assert.That(EnemyReinforcementRewardRules.ResolveKillExperience(12.5f, EnemyPopulationOrigin.Bootstrap), Is.EqualTo(13L));
            Assert.That(EnemyReinforcementRewardRules.ResolveAssistExperience(12.5f, EnemyPopulationOrigin.Bootstrap), Is.EqualTo(6L));

            // Red Slime: 12.5 * 0.25 = 3.125 -> 3; Assist: 12.5 * 0.5 * 0.25 = 1.5625 -> 2.
            Assert.That(EnemyReinforcementRewardRules.ResolveKillExperience(12.5f, EnemyPopulationOrigin.Reinforcement), Is.EqualTo(3L));
            Assert.That(EnemyReinforcementRewardRules.ResolveAssistExperience(12.5f, EnemyPopulationOrigin.Reinforcement), Is.EqualTo(2L));
        }

        [Test]
        public void LootRoller_QuarterProbabilityMultiplier_ScalesFrequencyWithoutShrinkingStackQuantities()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(
                "Assets/Scriptable Objects/Loot/Tables/GreenSlimeLootTable.asset");
            LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                table, catalog, 6, NetworkLootContainer.MaxDistinctLootTypes, out var snapshot, out string error), Is.True, error);

            int nonEmptyFull = 0;
            int nonEmptyQuarter = 0;
            for (ulong seed = 1; seed <= 400; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, null, seed, 0, false, 1f, out var full, out error), Is.True, error);
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, null, seed, 0, false, 0.25f, out var quarter, out error), Is.True, error);

                if (full.Count > 0) nonEmptyFull++;
                if (quarter.Count > 0) nonEmptyQuarter++;

                foreach (LootEntry q in quarter)
                {
                    Assert.That(q.Amount, Is.GreaterThanOrEqualTo(1));
                }
            }

            Assert.That(nonEmptyFull, Is.GreaterThan(nonEmptyQuarter * 2));
            Assert.That(nonEmptyQuarter, Is.LessThan(nonEmptyFull));
        }
    }
}

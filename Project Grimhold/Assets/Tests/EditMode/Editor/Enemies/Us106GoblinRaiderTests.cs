using System;
using System.Collections.Generic;
using System.Linq;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.GoblinRaider;
using Spawning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Enemies
{
    public sealed class Us106GoblinRaiderTests
    {
        private const string GoblinPrefabPath = "Assets/Prefabs/Enemies/GoblinRaider.prefab";
        private const string GoblinCorpsePath = "Assets/Prefabs/Enemies/GoblinCorpseLootContainer.prefab";
        private const string GoblinConfigPath = "Assets/Scriptable Objects/GoblinRaiderConfig.asset";
        private const string GoblinLootTablePath = "Assets/Scriptable Objects/Loot/Tables/GoblinRaiderLootTable.asset";
        private const string PostMvpConfigPath = "Assets/Scriptable Objects/PostMvpEnemyConfig.asset";
        private const string SystemsPrefabPath = "Assets/Prefabs/Systems.prefab";
        private const string SandboxScenePath = "Assets/Scenes/AbilitySandbox.unity";
        private const string ScrapPath = "Assets/Scriptable Objects/Loot/Definitions/RES_GOBLIN_SCRAP.asset";
        private const string InsigniaPath = "Assets/Scriptable Objects/Loot/Definitions/RES_GOBLIN_INSIGNIA.asset";

        [Test]
        public void ProfileRules_AndConfig_MatchApprovedGd28Constants()
        {
            Assert.That(GoblinRaiderProfileRules.MaxHealth, Is.EqualTo(60f));
            Assert.That(GoblinRaiderProfileRules.PatrolSpeed, Is.EqualTo(0.9f));
            Assert.That(GoblinRaiderProfileRules.PursuitSpeed, Is.EqualTo(1.8f));
            Assert.That(GoblinRaiderProfileRules.FleeSpeed, Is.EqualTo(2.25f));
            Assert.That(GoblinRaiderProfileRules.DetectionRange, Is.EqualTo(5f));
            Assert.That(GoblinRaiderProfileRules.PickupDetectionRange, Is.EqualTo(4f));
            Assert.That(GoblinRaiderProfileRules.CombatLeashRadius, Is.EqualTo(12f));
            Assert.That(GoblinRaiderProfileRules.EscapeLeashRadius, Is.EqualTo(18f));
            Assert.That(GoblinRaiderProfileRules.AttackStartRange, Is.EqualTo(1f));
            Assert.That(GoblinRaiderProfileRules.AttackReach, Is.EqualTo(1.25f));
            Assert.That(GoblinRaiderProfileRules.AttackArcDegrees, Is.EqualTo(90f));
            Assert.That(GoblinRaiderProfileRules.AnticipationSeconds, Is.EqualTo(0.35f));
            Assert.That(GoblinRaiderProfileRules.RecoverySeconds, Is.EqualTo(0.25f));
            Assert.That(GoblinRaiderProfileRules.AttackCooldownSeconds, Is.EqualTo(1.5f));
            Assert.That(GoblinRaiderProfileRules.DaggerDamage, Is.EqualTo(6f));
            Assert.That(GoblinRaiderProfileRules.DaggerKnockback, Is.EqualTo(3f));
            Assert.That(GoblinRaiderProfileRules.DislodgeChance, Is.EqualTo(0.10f).Within(0.0001f));
            Assert.That(GoblinRaiderProfileRules.DislodgeSharedCooldownSeconds, Is.EqualTo(15f));
            Assert.That(GoblinRaiderProfileRules.MaxDislodgedSlots, Is.EqualTo(3));
            Assert.That(GoblinRaiderProfileRules.DislodgeMinDistance, Is.EqualTo(1f));
            Assert.That(GoblinRaiderProfileRules.DislodgeMaxDistance, Is.EqualTo(2f));
            Assert.That(GoblinRaiderProfileRules.PickupCollectRange, Is.EqualTo(0.75f));
            Assert.That(GoblinRaiderProfileRules.PickupCollectDurationSeconds, Is.EqualTo(0.5f));
            Assert.That(GoblinRaiderProfileRules.InternalBagCapacity, Is.EqualTo(3));
            Assert.That(GoblinRaiderProfileRules.MaxFleeDurationSeconds, Is.EqualTo(8f));
            Assert.That(GoblinRaiderProfileRules.SafeFleeDistance, Is.EqualTo(6f));
            Assert.That(GoblinRaiderProfileRules.ThreatCost, Is.EqualTo(3));
            Assert.That(GoblinRaiderProfileRules.SpawnWeight, Is.EqualTo(40));
            Assert.That(GoblinRaiderProfileRules.KillExperience, Is.EqualTo(7.5f));
            Assert.That(GoblinRaiderProfileRules.ExtractionProgress, Is.EqualTo(7.5f));
            Assert.That(GoblinRaiderProfileRules.CorpseOwnSlots, Is.EqualTo(6));
            Assert.That(GoblinRaiderProfileRules.CorpseReservedSlots, Is.EqualTo(3));
            Assert.That(GoblinRaiderProfileRules.CorpseTotalSlots, Is.EqualTo(9));

            var config = AssetDatabase.LoadAssetAtPath<GoblinRaiderConfig>(GoblinConfigPath);
            Assert.That(config, Is.Not.Null);
            Assert.That(config.DaggerDamage, Is.EqualTo(6f));
            Assert.That(config.DislodgeChance, Is.EqualTo(0.10f).Within(0.0001f));
            Assert.That(config.DislodgeSharedCooldownSeconds, Is.EqualTo(15f));
            Assert.That(config.EscapeLeashRadius, Is.EqualTo(18f));
        }

        [Test]
        public void DislodgeRules_EnforcesImpactAndDefinitionExclusions_DistinctSelection_AndDivergentAngles()
        {
            Assert.That(GoblinDislodgeRules.IsImpactEligibleForDislodge(6f, false, false, true, false), Is.True);
            Assert.That(GoblinDislodgeRules.IsImpactEligibleForDislodge(0f, false, false, true, false), Is.False, "Zero damage cannot dislodge.");
            Assert.That(GoblinDislodgeRules.IsImpactEligibleForDislodge(6f, true, false, true, false), Is.False, "Full block cannot dislodge.");
            Assert.That(GoblinDislodgeRules.IsImpactEligibleForDislodge(6f, false, true, true, true), Is.False, "Downed target cannot dislodge.");
            Assert.That(GoblinDislodgeRules.IsImpactEligibleForDislodge(6f, false, false, false, false), Is.False, "Fatal hit cannot dislodge.");
            Assert.That(GoblinDislodgeRules.IsImpactEligibleForDislodge(6f, false, false, true, true), Is.False, "Hit that downs target cannot dislodge.");

            var scrap = AssetDatabase.LoadAssetAtPath<LootDefinition>(ScrapPath);
            Assert.That(GoblinDislodgeRules.IsDefinitionEligibleForDislodge(scrap), Is.True);

            var restrictedDef = ScriptableObject.CreateInstance<LootDefinition>();
            try
            {
                var so = new SerializedObject(restrictedDef);
                so.FindProperty("_category").enumValueIndex = (int)LootCategory.Resource;
                so.FindProperty("_canBeDiscarded").boolValue = true;
                so.FindProperty("_canBeTransferred").boolValue = true;
                so.FindProperty("_missionCompatible").boolValue = true;
                so.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(GoblinDislodgeRules.IsDefinitionEligibleForDislodge(restrictedDef), Is.False, "MissionCompatible must be excluded.");

                so.FindProperty("_missionCompatible").boolValue = false;
                so.FindProperty("_isTrainingWeapon").boolValue = true;
                so.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(GoblinDislodgeRules.IsDefinitionEligibleForDislodge(restrictedDef), Is.False, "Training weapon must be excluded.");

                so.FindProperty("_isTrainingWeapon").boolValue = false;
                so.FindProperty("_canBeDiscarded").boolValue = false;
                so.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(GoblinDislodgeRules.IsDefinitionEligibleForDislodge(restrictedDef), Is.False, "Non-discardable must be excluded.");

                so.FindProperty("_canBeDiscarded").boolValue = true;
                so.FindProperty("_canBeTransferred").boolValue = false;
                so.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(GoblinDislodgeRules.IsDefinitionEligibleForDislodge(restrictedDef), Is.False, "Non-transferable must be excluded.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(restrictedDef);
            }

            // Distinct selection up to 3 slots without duplicates
            var picked = new List<int>();
            GoblinDislodgeRules.SelectDistinctSlotIndices(new[] { 0, 2, 5, 7, 11 }, 3, 123456UL, picked);
            Assert.That(picked.Count, Is.EqualTo(3));
            Assert.That(picked.Distinct().Count(), Is.EqualTo(3));

            GoblinDislodgeRules.SelectDistinctSlotIndices(new[] { 4, 9 }, 3, 123456UL, picked);
            Assert.That(picked.Count, Is.EqualTo(2));

            // Divergent radial offsets in [1, 2]
            Span<Vector2> c0 = stackalloc Vector2[3];
            Span<Vector2> c1 = stackalloc Vector2[3];
            Span<Vector2> c2 = stackalloc Vector2[3];
            GoblinDislodgeRules.ComputeSectorCandidateOffsets(0, 3, 1f, 2f, 999UL, c0);
            GoblinDislodgeRules.ComputeSectorCandidateOffsets(1, 3, 1f, 2f, 999UL, c1);
            GoblinDislodgeRules.ComputeSectorCandidateOffsets(2, 3, 1f, 2f, 999UL, c2);
            Assert.That(c0[0].magnitude, Is.InRange(1f, 2f));
            Assert.That(c1[0].magnitude, Is.InRange(1f, 2f));
            Assert.That(c2[0].magnitude, Is.InRange(1f, 2f));
            Assert.That(Vector2.Angle(c0[0], c1[0]), Is.GreaterThan(90f));
            Assert.That(Vector2.Angle(c1[0], c2[0]), Is.GreaterThan(90f));
        }

        [Test]
        public void LootBagRules_EnforcesThreeSlots_StackMax_PartialAdmission_AndEquipmentPerSlot()
        {
            Span<GoblinLootBagRules.SlotView> emptyBag = stackalloc GoblinLootBagRules.SlotView[3];
            for (int i = 0; i < 3; i++) emptyBag[i] = new GoblinLootBagRules.SlotView(-1, 0, false);

            Assert.That(GoblinLootBagRules.ComputeAdmissibleAmount(emptyBag, 5, stackMax: 4, isEquipment: false, requestedAmount: 20), Is.EqualTo(12));
            Assert.That(GoblinLootBagRules.ComputeAdmissibleAmount(emptyBag, 8, stackMax: 1, isEquipment: true, requestedAmount: 1), Is.EqualTo(1));

            Span<GoblinLootBagRules.SlotView> partialBag = stackalloc GoblinLootBagRules.SlotView[3];
            partialBag[0] = new GoblinLootBagRules.SlotView(5, 8, false);
            partialBag[1] = new GoblinLootBagRules.SlotView(9, 1, true);
            partialBag[2] = new GoblinLootBagRules.SlotView(12, 5, false);

            // Can only top off slot 0 (10 - 8 = 2)
            Assert.That(GoblinLootBagRules.ComputeAdmissibleAmount(partialBag, 5, stackMax: 10, isEquipment: false, requestedAmount: 7), Is.EqualTo(2));
            // Full for distinct stackable and equipment
            Assert.That(GoblinLootBagRules.ComputeAdmissibleAmount(partialBag, 99, stackMax: 10, isEquipment: false, requestedAmount: 1), Is.Zero);
            Assert.That(GoblinLootBagRules.ComputeAdmissibleAmount(partialBag, 88, stackMax: 1, isEquipment: true, requestedAmount: 1), Is.Zero);
        }

        [Test]
        public void PostMvpCatalog_ExcludesGoblinByDefault_AndEnablesWithExactPackAndCollapseRules()
        {
            Assert.That(MvpEnemyCatalog.IsExcludedEnemy("goblin-raider", PostMvpEnemyFlags.None), Is.True);
            Assert.That(MvpEnemyCatalog.IsEnabled("goblin-raider", PostMvpEnemyFlags.None), Is.False);
            Assert.That(MvpEnemyCatalog.IsExcludedEnemy("goblin-raider", PostMvpEnemyFlags.GoblinRaider), Is.False);
            Assert.That(MvpEnemyCatalog.IsEnabled("goblin-raider", PostMvpEnemyFlags.GoblinRaider), Is.True);
            Assert.That(MvpEnemyCatalog.TryGetProfile("goblin-saqueador", PostMvpEnemyFlags.GoblinRaider, out MvpEnemyProfile profile), Is.True);
            Assert.That(profile.ThreatCost, Is.EqualTo(3));
            Assert.That(profile.BaseSpawnWeight, Is.EqualTo(40));
            Assert.That(profile.RequiredEnvironment, Is.EqualTo(DungeonEnvironmentResolver.Catacombs));

            // Encounter planner excludes Goblin under MVP default
            var candidates = new List<EnemySpawnCandidate<string>>
            {
                new EnemySpawnCandidate<string>("goblin", MvpEnemyCatalog.GoblinRaiderId, weight: 100, threatCost: 3,
                    requiredEnvironment: DungeonEnvironmentResolver.Catacombs, hasDefinedThreatCost: true,
                    minPackSize: 3, maxPackSize: 4, maxInstancesPerEncounter: 6)
            };
            var spec = new EncounterCompositionSpec(1f, 1, 6, 30, new[] { MvpEnemyCatalog.GoblinRaiderId }, null);
            var result = new List<EnemySpawnCandidate<string>>();
            Assert.That(EncounterCompositionPlanner.Plan(candidates, DungeonEnvironmentResolver.Catacombs, spec, 10, new System.Random(1), result, PostMvpEnemyFlags.None),
                Is.EqualTo(EncounterPlanResult.Invalid));
            Assert.That(result.Count, Is.Zero);

            Assert.That(EncounterCompositionPlanner.Plan(candidates, DungeonEnvironmentResolver.Catacombs, spec, 10, new System.Random(1), result, PostMvpEnemyFlags.GoblinRaider),
                Is.EqualTo(EncounterPlanResult.Planned));
            Assert.That(result.Count, Is.InRange(3, 6));

            // Collapse reinforcement reward reduction (25% XP, 25% loot drop probability multiplier)
            Assert.That(EnemyReinforcementRewardRules.ResolveExactKillExperience(7.5f, EnemyPopulationOrigin.Bootstrap), Is.EqualTo(7.5d).Within(0.0001d));
            Assert.That(EnemyReinforcementRewardRules.ResolveExactKillExperience(7.5f, EnemyPopulationOrigin.Reinforcement), Is.EqualTo(1.875d).Within(0.0001d));
            Assert.That(EnemyReinforcementRewardRules.ResolveLootDropProbabilityMultiplier(EnemyPopulationOrigin.Reinforcement), Is.EqualTo(0.25f).Within(0.0001f));
        }

        [Test]
        public void PrefabsAndAssets_MatchSpecification_AndKeepMvpCatalogClean()
        {
            var postMvp = AssetDatabase.LoadAssetAtPath<PostMvpEnemyConfig>(PostMvpConfigPath);
            Assert.That(postMvp, Is.Not.Null);
            Assert.That(postMvp.EnableGoblinRaider, Is.False, "Goblin Raider MUST remain disabled by default in MVP.");
            Assert.That(postMvp.GoblinRaiderPrefab.IsValid, Is.True);

            var systems = AssetDatabase.LoadAssetAtPath<GameObject>(SystemsPrefabPath);
            var launcher = systems.GetComponentInChildren<FusionSessionLauncher>(true);
            var lSo = new SerializedObject(launcher);
            Assert.That(lSo.FindProperty("_enemyPrefabs").arraySize, Is.EqualTo(7), "Systems.prefab must keep strictly the 7 MVP enemy prefabs.");

            var corpse = AssetDatabase.LoadAssetAtPath<GameObject>(GoblinCorpsePath);
            Assert.That(corpse, Is.Not.Null);
            var container = corpse.GetComponent<NetworkLootContainer>();
            Assert.That(container, Is.Not.Null);
            Assert.That(container.SlotCapacity, Is.EqualTo(9));
            Assert.That(container.OwnLootSlotCapacity, Is.EqualTo(6));
            Assert.That(container.ReservedBonusSlotCapacity, Is.EqualTo(3));
            foreach (var col in corpse.GetComponentsInChildren<Collider2D>(true))
            {
                Assert.That(col.isTrigger, Is.True, "Corpse container must have zero blocking colliders.");
            }

            var table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(GoblinLootTablePath);
            Assert.That(table, Is.Not.Null);
            var tSo = new SerializedObject(table);
            var entries = tSo.FindProperty("_entries");
            var ids = new HashSet<string>();
            for (int i = 0; i < entries.arraySize; i++)
            {
                var def = entries.GetArrayElementAtIndex(i).FindPropertyRelative("_definition").objectReferenceValue as LootDefinition;
                if (def != null) ids.Add(def.Id);
            }
            Assert.That(ids, Does.Contain("RES_GOBLIN_SCRAP"));
            Assert.That(ids, Does.Contain("RES_GOBLIN_INSIGNIA"));
            Assert.That(ids, Does.Not.Contain("RES_GOBLIN_ARROWHEAD"));

            var goblin = AssetDatabase.LoadAssetAtPath<GameObject>(GoblinPrefabPath);
            Assert.That(goblin, Is.Not.Null);
            Assert.That(goblin.GetComponent<EnemyCharacter>().MaxHealth, Is.EqualTo(60f));
            Assert.That(goblin.GetComponent<GoblinRaiderDaggerAttack>(), Is.Not.Null);
            Assert.That(goblin.GetComponent<GoblinLootBagController>(), Is.Not.Null);
            Assert.That(goblin.GetComponent<GoblinLootBagController>().LootCatalog, Is.Not.Null);
            Assert.That(goblin.GetComponent<GoblinRaiderAIController>(), Is.Not.Null);
            Assert.That(goblin.GetComponent<GoblinRaiderVisualPresenter>(), Is.Not.Null);
            Assert.That(goblin.GetComponent<EnemyContactDamageController>(), Is.Null);
            Assert.That(goblin.GetComponent<ExtractionProgressDefeatSource>().ExactDefeatProgressReward, Is.EqualTo(7.5f));
            Assert.That(goblin.GetComponent<KillExperienceSource>().BaseKillExperience, Is.EqualTo(7.5f));

            // Ice x2 Vulnerable affinity
            var ecSo = new SerializedObject(goblin.GetComponent<EnemyCharacter>());
            Assert.That(ecSo.FindProperty("_elementalAffinity").FindPropertyRelative("_ice").enumValueIndex, Is.EqualTo((int)ElementalAffinity.Vulnerable));
        }

        [Test]
        public void AbilitySandbox_HasGoblinRaiderPrefabWired()
        {
            var prev = EditorSceneManager.GetActiveScene().path;
            var scene = EditorSceneManager.OpenScene(SandboxScenePath, OpenSceneMode.Single);
            try
            {
                var spawner = UnityEngine.Object.FindAnyObjectByType<SandboxEnemySpawner>();
                Assert.That(spawner, Is.Not.Null);
                var so = new SerializedObject(spawner);
                var prop = so.FindProperty("_goblinRaiderPrefab");
                Assert.That(prop, Is.Not.Null);
                var rawProp = prop.FindPropertyRelative("RawGuidValue");
                Assert.That(rawProp.GetFixedBufferElementAtIndex(0).longValue != 0L || rawProp.GetFixedBufferElementAtIndex(1).longValue != 0L, Is.True);
            }
            finally
            {
                if (!string.IsNullOrEmpty(prev) && prev != SandboxScenePath)
                {
                    EditorSceneManager.OpenScene(prev, OpenSceneMode.Single);
                }
            }
        }
    }
}

using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.BoneGolem;
using Spawning;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Enemies
{
    public sealed class Us104BoneGolemTests
    {
        private const string BoneGolemPrefabPath = "Assets/Prefabs/Enemies/BoneGolem.prefab";
        private const string SlamConfigPath = "Assets/Scriptable Objects/BoneGolemSeismicSlamConfig.asset";
        private const string LootTablePath = "Assets/Scriptable Objects/Loot/Tables/BoneGolemLootTable.asset";
        private const string AudioConfigPath = "Assets/Scriptable Objects/Audio/BoneGolemAudioConfig.asset";
        private const string GolemCoreLootPath = "Assets/Scriptable Objects/Loot/Definitions/RES_GOLEM_CORE.asset";
        private const string LootCatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";

        [Test]
        public void BoneGolemPrefab_IsConfiguredAccordingToGd28Spec()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(BoneGolemPrefabPath);
            Assert.That(prefab, Is.Not.Null);

            EnemyCharacter character = prefab.GetComponent<EnemyCharacter>();
            Assert.That(character, Is.Not.Null);
            Assert.That(character.MaxHealth, Is.EqualTo(250f));
            Assert.That(character.IsKnockbackImmune, Is.True);
            Assert.That(character.IsStunImmune, Is.True);
            Assert.That(character.IsKnockbackEligible, Is.False);

            FieldInfo affinityField = typeof(EnemyCharacter).GetField("_elementalAffinity", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(affinityField, Is.Not.Null);
            var affinity = (ElementalAffinityProfile)affinityField.GetValue(character);
            Assert.That(affinity.GetMultiplier(ImbueElement.Fire), Is.EqualTo(1.0f));
            Assert.That(affinity.GetMultiplier(ImbueElement.Ice), Is.EqualTo(0.5f));
            Assert.That(affinity.GetMultiplier(ImbueElement.Lightning), Is.EqualTo(0.0f));
            Assert.That(affinity.GetMultiplier(ImbueElement.Toxic), Is.EqualTo(2.0f));

            EnemyMovementAIController movement = prefab.GetComponent<EnemyMovementAIController>();
            Assert.That(movement, Is.Not.Null);
            SerializedObject soMove = new SerializedObject(movement);
            Assert.That(soMove.FindProperty("_patrolSpeed").floatValue, Is.EqualTo(0.9f).Within(0.001f));
            Assert.That(soMove.FindProperty("_pursuitSpeedMultiplier").floatValue, Is.EqualTo(1.0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_useConstantSpeedWithoutAcceleration").boolValue, Is.True);
            Assert.That(soMove.FindProperty("_startsDormant").boolValue, Is.True);
            Assert.That(soMove.FindProperty("_activationDurationSeconds").floatValue, Is.EqualTo(1.0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_detectionRange").floatValue, Is.EqualTo(5.0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_leashRadius").floatValue, Is.EqualTo(12.0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_attackRange").floatValue, Is.EqualTo(4.0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_targetReevaluationIntervalSeconds").floatValue, Is.EqualTo(1.0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_lostTargetSearchDurationSeconds").floatValue, Is.EqualTo(3.0f).Within(0.001f));
            Assert.That(soMove.FindProperty("_requireSameElevationForAttack").boolValue, Is.True);
            Assert.That(soMove.FindProperty("_chaseDuringAttackCooldown").boolValue, Is.True);

            EnemyCombatAIController combat = prefab.GetComponent<EnemyCombatAIController>();
            Assert.That(combat, Is.Not.Null);
            SerializedObject soCombat = new SerializedObject(combat);
            Assert.That(soCombat.FindProperty("_anticipationDurationSeconds").floatValue, Is.EqualTo(1.5f).Within(0.001f));
            Assert.That(soCombat.FindProperty("_recoveryDurationSeconds").floatValue, Is.EqualTo(1.5f).Within(0.001f));
            Assert.That(soCombat.FindProperty("_consumeCooldownOnCancel").boolValue, Is.True);
            Assert.That(soCombat.FindProperty("_trackAimDuringPreparation").boolValue, Is.False);
            Assert.That(soCombat.FindProperty("_cancelPreparationOnTargetOrSightLoss").boolValue, Is.False);

            BoneGolemSeismicSlamAttack slam = prefab.GetComponent<BoneGolemSeismicSlamAttack>();
            Assert.That(slam, Is.Not.Null);
            Assert.That(soCombat.FindProperty("_activeAttackSource").objectReferenceValue, Is.EqualTo(slam));
            Assert.That(slam.Type, Is.EqualTo(AttackType.AreaOfEffect));
            Assert.That(slam.CooldownSeconds, Is.EqualTo(4.0f).Within(0.001f));

            EnemyContactDamageController contact = prefab.GetComponent<EnemyContactDamageController>();
            Assert.That(contact, Is.Not.Null);
            Assert.That(contact.IsEnabled, Is.False);

            EnemySpawnMetadata spawnMeta = prefab.GetComponent<EnemySpawnMetadata>();
            Assert.That(spawnMeta, Is.Not.Null);
            Assert.That(spawnMeta.EnemyId, Is.EqualTo(MvpEnemyCatalog.BoneGolemId));
            Assert.That(spawnMeta.ThreatCost, Is.EqualTo(12));
            Assert.That(spawnMeta.SpawnWeight, Is.EqualTo(10));

            Assert.That(prefab.GetComponent<EnemyMissionProgressDefeatSource>().TargetId, Is.EqualTo("bone-golem"));
            Assert.That(prefab.GetComponent<BoneGolemSeismicSlamVfxPresenter>(), Is.Not.Null);
            Assert.That(AssetDatabase.LoadAssetAtPath<BoneGolemSeismicSlamConfig>(SlamConfigPath), Is.Not.Null);
        }

        [Test]
        public void BoneGolemActivationRules_EnforceDormantToActivatingAndReturnToDormant()
        {
            Assert.That(BoneGolemActivationRules.ShouldBeginActivation(true, true, false, true), Is.True);
            Assert.That(BoneGolemActivationRules.ShouldBeginActivation(true, false, true, true), Is.False);
            Assert.That(BoneGolemActivationRules.CanEngageCombatOrMove(true, false), Is.False);
            Assert.That(BoneGolemActivationRules.CanEngageCombatOrMove(false, true), Is.False);
            Assert.That(BoneGolemActivationRules.CanEngageCombatOrMove(false, false), Is.True);
            Assert.That(BoneGolemActivationRules.ShouldReturnToDormant(true, true, true), Is.True);
            Assert.That(BoneGolemActivationRules.ShouldReturnToDormant(true, false, true), Is.False);
        }

        [Test]
        public void BoneGolemSeismicSlamRules_ValidateOffsetCenterZonesAndWavePropagation()
        {
            Vector2 center = BoneGolemSeismicSlamRules.ComputeImpactCenter(new Vector2(2f, 3f), new Vector2(1f, 0f), 1.5f);
            Assert.That(center, Is.EqualTo(new Vector2(3.5f, 3f)));

            Assert.That(BoneGolemSeismicSlamRules.IsWithinDirectImpact(center, new Vector2(6.0f, 3f), 2.5f), Is.True);
            Assert.That(BoneGolemSeismicSlamRules.IsWithinDirectImpact(center, new Vector2(6.1f, 3f), 2.5f), Is.False);

            // Wave spans [2.5, 4.5] over 0.5 s -> midpoint 0.5 gives radius 3.5 u.
            float rMid = BoneGolemSeismicSlamRules.ComputeWaveRadius(0.5f, 2.5f, 4.5f);
            Assert.That(rMid, Is.EqualTo(3.5f).Within(0.001f));

            Assert.That(BoneGolemSeismicSlamRules.IsWithinWaveFront(center, new Vector2(center.x + 3.4f, center.y), 3.1f, rMid, 2.5f, 4.5f), Is.True);
            Assert.That(BoneGolemSeismicSlamRules.IsWithinWaveFront(center, new Vector2(center.x + 4.4f, center.y), 3.1f, rMid, 2.5f, 4.5f), Is.False);
            Assert.That(BoneGolemSeismicSlamRules.IsWithinWaveFront(center, new Vector2(center.x + 1.5f, center.y), 3.1f, rMid, 2.5f, 4.5f), Is.False);

            Assert.That(BoneGolemSeismicSlamRules.CanStartSlam(true, false, false, false, true, false, true, true, true, 4.0f, 4.0f), Is.True);
            Assert.That(BoneGolemSeismicSlamRules.CanStartSlam(true, false, false, false, false, false, true, true, true, 2.0f, 4.0f), Is.False);
            Assert.That(BoneGolemSeismicSlamRules.ShouldCancelAnticipation(false, false, true), Is.True);
            Assert.That(BoneGolemSeismicSlamRules.ShouldCancelAnticipation(true, false, false), Is.True);
        }

        [Test]
        public void BreakableFloorRules_IntegrityDamageBreaksOnTwoSlams_OnlyOnIntactSurfaces()
        {
            BreakableFloorState state = BreakableFloorState.Intact;
            int integrity = BreakableFloorRules.DefaultInitialIntegrity; // 6

            bool warnedFirst = BreakableFloorRules.TryApplyIntegrityDamage(ref state, ref integrity, 3);
            Assert.That(warnedFirst, Is.False);
            Assert.That(integrity, Is.EqualTo(3));
            Assert.That(state, Is.EqualTo(BreakableFloorState.Intact));

            bool warnedSecond = BreakableFloorRules.TryApplyIntegrityDamage(ref state, ref integrity, 3);
            Assert.That(warnedSecond, Is.True);
            Assert.That(integrity, Is.EqualTo(0));
            Assert.That(state, Is.EqualTo(BreakableFloorState.Warning));

            bool completed = BreakableFloorRules.TryCompleteWarning(ref state, currentTick: 30, warningEndTick: 30);
            Assert.That(completed, Is.True);
            Assert.That(state, Is.EqualTo(BreakableFloorState.Broken));
        }

        [Test]
        public void SafeAlternativeRestAnchor_AndSpatialRules_ExcludeFragileFloor()
        {
            var identity = new SpatialIdentity(0, Vector2.zero, ElevationBand.Upper, 1f);
            bool found = EnemyVerticalPursuitRules.TryResolveSafeAlternativeHomeAnchor(
                in identity,
                pos => pos.sqrMagnitude >= 0.5f, // origin is unsafe/fragile, surrounding solid surface at >= 0.75 u is safe
                out SpatialIdentity anchor);

            Assert.That(found, Is.True);
            Assert.That(anchor.FloorIndex, Is.EqualTo(0));
            Assert.That(anchor.EffectiveBand, Is.EqualTo(ElevationBand.Upper));
            Assert.That(anchor.Position.sqrMagnitude, Is.GreaterThanOrEqualTo(0.5f));

            Assert.That(MvpEnemyCatalog.TryGetProfile(MvpEnemyCatalog.BoneGolemId, out MvpEnemyProfile profile), Is.True);
            Assert.That(profile.AllowsFragileFloorSpawn, Is.False);
            Assert.That(profile.ThreatCost, Is.EqualTo(12));
            Assert.That(profile.BaseSpawnWeight, Is.EqualTo(10));
        }

        [Test]
        public void BoneGolemLootAndAudio_AreAlignedWithGd28()
        {
            LootDefinition golemCore = AssetDatabase.LoadAssetAtPath<LootDefinition>(GolemCoreLootPath);
            Assert.That(golemCore, Is.Not.Null);
            Assert.That(golemCore.Rarity, Is.EqualTo(LootRarity.Uncommon));

            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(LootTablePath);
            LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(LootCatalogPath);
            Assert.That(table, Is.Not.Null);
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                table, catalog, 6, NetworkLootContainer.MaxDistinctLootTypes, out var snapshot, out string err), Is.True, err);
            Assert.That(snapshot.EntryCount, Is.GreaterThanOrEqualTo(2));

            EnemyAudioConfig audio = AssetDatabase.LoadAssetAtPath<EnemyAudioConfig>(AudioConfigPath);
            Assert.That(audio, Is.Not.Null);
            Assert.That(audio.EnemyType, Is.EqualTo(EnemyAudioType.BoneGolem));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.BoneGolem), Is.EqualTo(WwiseIdHash.EnemyTypeBoneGolemSwitchId));
            Assert.That(audio.TryGetWwiseEventId("golem_slam_anticipation", out _), Is.True);
            Assert.That(audio.TryGetWwiseEventId("golem_slam_impact", out _), Is.True);
            Assert.That(audio.TryGetWwiseEventId("golem_slam_wave", out _), Is.True);
        }
    }
}

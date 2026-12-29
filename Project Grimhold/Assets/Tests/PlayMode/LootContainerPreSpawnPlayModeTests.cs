#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    public sealed class LootContainerPreSpawnPlayModeTests
    {
        private const string LootContainerPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string LockedChestPrefabGuid = "d3073f98b1bfb53448989241f9087814";
        private const string EnemyMeleePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        // The dedicated MVP creature tables roll no weapons; the general enemy table still does.
        private const string GeneralEnemyTablePath = "Assets/Scriptable Objects/Loot/Tables/EnemyLootContainerContentTable.asset";
        private NetworkRunner _runner;
        private NetworkObject _prefab;
        private EnemyFatalDamageSimulationDriver _damageDriver;
        private BreakableDamageSimulationDriver _interactionDriver;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return ShutdownRunner(_runner);
            _runner = null;
            _prefab = null;
            _damageDriver = null;
            _interactionDriver = null;
        }

        [UnityTest]
        public IEnumerator FirstOpenBeforeFirstPresentationFrame_StillPlaysAndOpenBaselineDoesNotReplay()
        {
            return VerifyFirstOpenBeforeFirstPresentationFrame(LootContainerPrefabGuid, "Chest-Open-Sheet_3");
        }

        [UnityTest]
        public IEnumerator LockedChestFirstOpenBeforeFirstPresentationFrame_StillPlaysAndOpenBaselineDoesNotReplay()
        {
            return VerifyFirstOpenBeforeFirstPresentationFrame(LockedChestPrefabGuid, "LockedChest-Open-Sheet_3");
        }

        private IEnumerator VerifyFirstOpenBeforeFirstPresentationFrame(
            string prefabGuid,
            string expectedFinalSpriteName)
        {
            yield return StartRunnerAndLoadPrefab(prefabGuid);
            NetworkObject spawned = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity);
            ChestOpeningPresenter presenter = spawned.GetComponent<ChestOpeningPresenter>();
            NetworkLootContainerInteractable interactable = spawned.GetComponent<NetworkLootContainerInteractable>();
            Assert.That(presenter, Is.Not.Null);
            Assert.That(presenter.IsOpening, Is.False);

            // Simulate an authoritative first-open snapshot before any LateUpdate.
            typeof(NetworkLootContainerInteractable).GetProperty(nameof(NetworkLootContainerInteractable.FirstOpenResolved))
                .SetValue(interactable, (NetworkBool)true);
            presenter.ObserveConfirmedOpen();
            Assert.That(presenter.IsOpening, Is.True);
            presenter.ObserveConfirmedOpen();
            Assert.That(presenter.IsOpening, Is.True);

            // A newly captured already-open baseline must not replay a transient.
            presenter.Spawned();
            Assert.That(presenter.IsOpening, Is.False);
            Assert.That(spawned.GetComponentInChildren<SpriteRenderer>().sprite.name,
                Is.EqualTo(expectedFinalSpriteName));
            presenter.ObserveConfirmedOpen();
            Assert.That(presenter.IsOpening, Is.False);
            _runner.Despawn(spawned);
        }

        [UnityTest]
        public IEnumerator AuthoritativeCallback_AppliesEmptyOverrideBeforeSpawned()
        {
            yield return StartRunnerAndLoadPrefab(LootContainerPrefabGuid);

            bool callbackApplied = false;
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    NetworkLootContainer container = instance.GetComponent<NetworkLootContainer>();
                    callbackApplied = container != null &&
                        container.TrySetInitialContentOverride(
                            callbackRunner,
                            instance,
                            Array.Empty<LootEntry>());
                });

            Assert.That(callbackApplied, Is.True);
            Assert.That(spawned, Is.Not.Null);
            NetworkLootContainer spawnedContainer = spawned.GetComponent<NetworkLootContainer>();
            Assert.That((bool)spawnedContainer.IsInitialized, Is.True);
            Assert.That((bool)spawnedContainer.IsAvailable, Is.True);
            Assert.That(spawnedContainer.IsEmpty, Is.True);
            Assert.That(spawnedContainer.LootChangeSequence, Is.Zero);

            NetworkId spawnedId = spawned.Id;
            _runner.Despawn(spawned);
            Assert.That(_runner.TryFindObject(spawnedId, out _), Is.False);
        }

        [UnityTest]
        public IEnumerator RejectedCallback_FailsClosedAndCanBeCompensated()
        {
            yield return StartRunnerAndLoadPrefab(LootContainerPrefabGuid);

            bool callbackApplied = true;
            LogAssert.Expect(
                UnityEngine.LogType.Error,
                "NetworkLootContainer: The requested initial-content override was rejected for 'LootContainer(Clone)'. Manual content will not be used as a fallback.");
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    NetworkLootContainer container = instance.GetComponent<NetworkLootContainer>();
                    callbackApplied = container != null &&
                        container.TrySetInitialContentOverride(
                            callbackRunner,
                            instance,
                            new[] { default(LootEntry) });
                });

            Assert.That(callbackApplied, Is.False);
            Assert.That(spawned, Is.Not.Null);
            NetworkLootContainer spawnedContainer = spawned.GetComponent<NetworkLootContainer>();
            Assert.That((bool)spawnedContainer.IsInitialized, Is.False);
            Assert.That((bool)spawnedContainer.IsAvailable, Is.False);

            NetworkId spawnedId = spawned.Id;
            _runner.Despawn(spawned);
            Assert.That(_runner.TryFindObject(spawnedId, out _), Is.False);
        }

        [UnityTest]
        public IEnumerator RandomContent_ResolvesOnlyOnFirstInteraction()
        {
            yield return StartRunnerAndLoadPrefab(LootContainerPrefabGuid);

            const ulong seed = 144;
            NetworkLootContainer container = SpawnRandomContainer(seed, 10_000);
            NetworkLootContainerInteractable interactable =
                container.GetComponent<NetworkLootContainerInteractable>();
            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.Pending));
            Assert.That(container.IsEmpty, Is.True);
            Assert.That(container.LootChangeSequence, Is.Zero);

            LootContainerRandomContentConfig config =
                container.GetComponent<LootContainerRandomContentConfig>();
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                config.Table,
                container.LootCatalog,
                container.SlotCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                config.GemProfile,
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

            yield return Interact(interactable);

            Assert.That(_interactionDriver.LastContainerInteractionResult.Success, Is.True);
            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.Resolved));
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> actual), Is.True);
            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(container.LootChangeSequence, Is.EqualTo(1));

            yield return Interact(interactable);
            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.Resolved));
            Assert.That(container.TryGetLootContent(out actual), Is.True);
            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(container.LootChangeSequence, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator RandomContent_WeaponUnitsRollDeterministicDungeonVariants()
        {
            yield return StartRunnerAndLoadPrefab(LootContainerPrefabGuid);

            var template = _prefab.GetComponent<NetworkLootContainer>();
            var config = _prefab.GetComponent<LootContainerRandomContentConfig>();
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                config.Table, template.LootCatalog, template.SlotCapacity,
                NetworkLootContainer.MaxDistinctLootTypes, config.GemProfile,
                out ValidatedLootContainerContentSnapshot snapshot, out GemLootSnapshot gemSnapshot,
                out string error), Is.True, error);
            Assert.That(WeaponInstanceGenerationDefaults.TryGetRules(
                template.LootCatalog, out WeaponInstanceGenerationRules rules), Is.True);

            ulong seed = 0;
            IReadOnlyList<LootEntry> rolled = null;
            for (ulong candidate = 1; candidate <= 2000 && seed == 0; candidate++)
            {
                if (!LootContainerContentRoller.TryRoll(snapshot, gemSnapshot, candidate, 0, false,
                        out IReadOnlyList<LootEntry> content, out _))
                {
                    continue;
                }

                foreach (LootEntry entry in content)
                {
                    if (template.LootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition) &&
                        definition.Category == LootCategory.Weapon)
                    {
                        seed = candidate;
                        rolled = content;
                        break;
                    }
                }
            }

            Assert.That(seed, Is.Not.Zero, "The chest table must be able to roll a weapon.");
            NetworkLootContainer container = SpawnRandomContainer(seed, 0);
            yield return Interact(container.GetComponent<NetworkLootContainerInteractable>());
            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.Resolved));

            var expectedByTemplate = new Dictionary<int, List<EquipmentUnitNetworkData>>();
            foreach (LootEntry entry in rolled)
            {
                template.LootCatalog.TryGetIndex(entry.LootId, out int index);
                template.LootCatalog.TryGetByIndex(index, out LootDefinition definition);
                if (definition.Category != LootCategory.Weapon)
                {
                    continue;
                }

                var expected = new List<EquipmentUnitNetworkData>();
                for (int unit = 0; unit < entry.Amount; unit++)
                {
                    Assert.That(WeaponInstanceGenerationDefaults.TryGenerateUnit(
                        template.LootCatalog, rules, index, seed, unit,
                        out WeaponInstanceModifiersNetworkData data, out error), Is.True, error);
                    Assert.That(data.TryWiden(out EquipmentUnitNetworkData record, out error), Is.True, error);
                    expected.Add(record);
                }

                expectedByTemplate[index] = expected;
            }

            var actualByTemplate = new Dictionary<int, List<EquipmentUnitNetworkData>>();
            for (int unitIndex = 0; unitIndex < NetworkLootContainer.MaxWeaponUnits; unitIndex++)
            {
                Assert.That(container.TryGetWeaponUnit(unitIndex, out ContainerWeaponUnit unit), Is.True);
                // Only the weapon templates roll a variant; other equipment pieces are plain units of their own.
                if (unit.IsEmpty || !expectedByTemplate.ContainsKey(unit.CatalogIndex))
                {
                    continue;
                }

                Assert.That(unit.Origin, Is.EqualTo(RaidLootOrigin.Dungeon));
                if (!actualByTemplate.TryGetValue(unit.CatalogIndex, out var list))
                {
                    actualByTemplate[unit.CatalogIndex] = list = new List<EquipmentUnitNetworkData>();
                }

                list.Add(unit.Record);
            }

            Assert.That(actualByTemplate.Keys, Is.EquivalentTo(expectedByTemplate.Keys));
            foreach (var pair in expectedByTemplate)
            {
                Assert.That(actualByTemplate[pair.Key], Is.EquivalentTo(pair.Value));
            }
        }

        // TASK-344 T6a-3 (S10, S13): with variants on, only weapons roll a variant; every other equipment piece is a plain unit
        // with the zero record, and every piece (weapons included) takes its own container entry.
        [UnityTest]
        public IEnumerator TableRolledContent_EveryEquipmentPieceIsAUnit_OnlyWeaponsRollVariants()
        {
            yield return StartRunnerAndLoadPrefab(LootContainerPrefabGuid);

            var sword = new LootId("arming_sword");
            var helmet = new LootId("heavy_armor_helmet");
            var shield = new LootId("shield");
            var bone = new LootId("RES_WITHERED_BONE");
            var template = _prefab.GetComponent<NetworkLootContainer>();
            Assert.That(WeaponInstanceGenerationDefaults.TryGetRules(
                template.LootCatalog, out WeaponInstanceGenerationRules rules), Is.True);
            Assert.That(template.LootCatalog.TryGetIndex(sword, out int swordIndex), Is.True);
            bool initialized = false;
            NetworkObject spawned = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    var spawnedContainer = instance.GetComponent<NetworkLootContainer>();
                    initialized = spawnedContainer.TrySetInitialContentOverride(callbackRunner, instance, new[]
                    {
                        new LootEntry(sword, 2), new LootEntry(helmet, 1), new LootEntry(shield, 1), new LootEntry(bone, 3)
                    }, 77UL);
                });
            Assert.That(initialized, Is.True);
            NetworkLootContainer container = spawned.GetComponent<NetworkLootContainer>();

            int swords = 0;
            int plainArmorUnits = 0;
            var rolledSwords = new List<EquipmentUnitNetworkData>();
            for (int unitIndex = 0; unitIndex < NetworkLootContainer.MaxWeaponUnits; unitIndex++)
            {
                Assert.That(container.TryGetWeaponUnit(unitIndex, out ContainerWeaponUnit unit), Is.True);
                if (unit.IsEmpty) continue;
                if (unit.CatalogIndex == swordIndex)
                {
                    swords++;
                    rolledSwords.Add(unit.Record);
                }
                else
                {
                    plainArmorUnits++;
                    Assert.That(unit.Record.IsEmpty, Is.True, "Only weapons roll a variant; the other pieces are plain units.");
                }
            }

            Assert.That(swords, Is.EqualTo(2));
            Assert.That(plainArmorUnits, Is.EqualTo(2), "The helmet and the shield are one unit each.");
            for (int unit = 0; unit < 2; unit++)
            {
                Assert.That(WeaponInstanceGenerationDefaults.TryGenerateUnit(template.LootCatalog, rules, swordIndex, 77UL,
                    unit, out WeaponInstanceModifiersNetworkData word, out string error), Is.True, error);
                Assert.That(word.TryWiden(out EquipmentUnitNetworkData expected, out error), Is.True, error);
                Assert.That(rolledSwords, Does.Contain(expected), "The same seed still yields the same weapon variant.");
            }

            Assert.That(container.GetLootAmount(sword), Is.EqualTo(2));
            Assert.That(container.GetLootAmount(helmet), Is.EqualTo(1));
            Assert.That(container.GetLootAmount(bone), Is.EqualTo(3));
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(5), "Two swords, a helmet, a shield and the bone stack.");
        }

        [UnityTest]
        public IEnumerator EnemyDrops_WeaponUnitsRollDeterministicDungeonVariants()
        {
            yield return StartRunnerAndLoadPrefab(EnemyMeleePrefabGuid);

            EnemyCharacter enemyTemplate = _prefab.GetComponent<EnemyCharacter>();
            var generalTable = UnityEditor.AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(GeneralEnemyTablePath);
            Assert.That(generalTable, Is.Not.Null, GeneralEnemyTablePath);
            FieldInfo tableField = typeof(LootContainerRandomContentConfig).GetField("_table", BindingFlags.Instance | BindingFlags.NonPublic);
            // Same authored configuration as the creature, over the general table, without touching the prefab asset.
            var configOwner = new GameObject("GeneralEnemyLootConfig");
            configOwner.transform.SetParent(_runner.transform);
            var randomConfig = configOwner.AddComponent<LootContainerRandomContentConfig>();
            UnityEditor.EditorUtility.CopySerialized(_prefab.GetComponent<LootContainerRandomContentConfig>(), randomConfig);
            tableField.SetValue(randomConfig, generalTable);
            NetworkPrefabId corpsePrefabId = _runner.Config.PrefabTable.GetId(
                (NetworkObjectGuid)enemyTemplate.CorpseLootContainerPrefab);
            NetworkLootContainer template = _runner.Config.PrefabTable.Load(corpsePrefabId, true)
                .GetComponent<NetworkLootContainer>();
            Assert.That(WeaponInstanceGenerationDefaults.TryGetRules(
                template.LootCatalog, out WeaponInstanceGenerationRules rules), Is.True);

            ulong seed = 0;
            IReadOnlyList<LootEntry> rolled = null;
            for (ulong candidate = 1; candidate <= 5000 && seed == 0; candidate++)
            {
                if (!NetworkSpawnManager.TryRollEnemyLootContent(
                        randomConfig,
                        template.LootCatalog,
                        template.SlotCapacity,
                        candidate,
                        0,
                        out IReadOnlyList<LootEntry> content,
                        out _))
                {
                    continue;
                }

                foreach (LootEntry entry in content)
                {
                    if (template.LootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition) &&
                        definition.Category == LootCategory.Weapon)
                    {
                        seed = candidate;
                        rolled = content;
                        break;
                    }
                }
            }

            Assert.That(seed, Is.Not.Zero, "The enemy table must be able to roll a weapon.");
            bool configured = false;
            string error = null;
            NetworkObject spawned = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    tableField.SetValue(instance.GetComponent<LootContainerRandomContentConfig>(), generalTable);
                    configured = NetworkSpawnManager.TryConfigureEnemyLootBeforeSpawn(
                        callbackRunner, instance, seed, 0, out error);
                });
            Assert.That(configured, Is.True, error);
            EnemyCharacter enemy = spawned.GetComponent<EnemyCharacter>();
            Assert.That(spawned.GetComponent<NetworkLootContainer>(), Is.Null);

            _damageDriver.Target = enemy;
            _damageDriver.IsRequested = true;
            int framesRemaining = 120;
            while (enemy.IsAlive && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(enemy.IsAlive, Is.False);
            Assert.That(enemy.TryGetSpawnedCorpseLootContainer(out NetworkLootContainer container), Is.True);

            var expected = new List<EquipmentUnitNetworkData>();
            var weaponIndices = new HashSet<int>();
            foreach (LootEntry entry in rolled)
            {
                template.LootCatalog.TryGetIndex(entry.LootId, out int index);
                template.LootCatalog.TryGetByIndex(index, out LootDefinition definition);
                if (definition.Category != LootCategory.Weapon)
                {
                    continue;
                }

                weaponIndices.Add(index);
                for (int unit = 0; unit < entry.Amount; unit++)
                {
                    Assert.That(WeaponInstanceGenerationDefaults.TryGenerateUnit(
                        template.LootCatalog, rules, index, seed, unit,
                        out WeaponInstanceModifiersNetworkData data, out error), Is.True, error);
                    Assert.That(data.TryWiden(out EquipmentUnitNetworkData record, out error), Is.True, error);
                    expected.Add(record);
                }
            }

            var actual = new List<EquipmentUnitNetworkData>();
            for (int unitIndex = 0; unitIndex < NetworkLootContainer.MaxWeaponUnits; unitIndex++)
            {
                Assert.That(container.TryGetWeaponUnit(unitIndex, out ContainerWeaponUnit unit), Is.True);
                // Other equipment pieces are plain units of their own; only the weapons roll a variant.
                if (!unit.IsEmpty && weaponIndices.Contains(unit.CatalogIndex))
                {
                    actual.Add(unit.Record);
                }
            }

            Assert.That(actual, Is.EquivalentTo(expected));
        }

        [UnityTest]
        public IEnumerator RandomContent_FailedIsTerminalAndStillOpensEmpty()
        {
            yield return StartRunnerAndLoadPrefab(LootContainerPrefabGuid);

            NetworkLootContainer container = SpawnRandomContainer(144, 0);
            NetworkLootContainerInteractable interactable =
                container.GetComponent<NetworkLootContainerInteractable>();
            var serializedConfig = new SerializedObject(
                container.GetComponent<LootContainerRandomContentConfig>());
            serializedConfig.FindProperty("_table").objectReferenceValue = null;
            serializedConfig.ApplyModifiedPropertiesWithoutUndo();

            LogAssert.Expect(UnityEngine.LogType.Error,
                "NetworkLootContainerInteractable consumed Loot generation for 'LootContainer(Clone)' as Failed. Loot content table is missing.");
            yield return Interact(interactable);

            Assert.That(_interactionDriver.LastContainerInteractionResult.Success, Is.True);
            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.Failed));
            Assert.That(container.IsEmpty, Is.True);
            Assert.That(container.LootChangeSequence, Is.Zero);

            yield return Interact(interactable);
            Assert.That(_interactionDriver.LastContainerInteractionResult.Success, Is.True);
            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.Failed));
            Assert.That(container.IsEmpty, Is.True);
            Assert.That(container.LootChangeSequence, Is.Zero);
        }

        [UnityTest]
        public IEnumerator EnemyCombatSpawn_SpecterSkipsDisabledStandardCombat()
        {
            string guid = AssetDatabase.AssetPathToGUID("Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab");
            yield return StartRunnerAndLoadPrefab(guid);

            NetworkObject spawned = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity);
            EnemyCombatAIController combat = spawned.GetComponent<EnemyCombatAIController>();
            Assert.That(combat, Is.Not.Null);
            Assert.That(combat.enabled, Is.False);
            Assert.That(spawned.GetComponent<ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController>().enabled, Is.True);
            Assert.That(spawned.GetComponent<IAttack>(), Is.Null);
            Assert.That((bool)combat.IsAttackEnabled, Is.False);
            yield return null;
        }

        [UnityTest]
        public IEnumerator EnemyCombatSpawn_EnabledMissingAttackStillReportsConfigurationError()
        {
            string guid = AssetDatabase.AssetPathToGUID("Assets/Prefabs/Enemies/NetworkEnemy.prefab");
            yield return StartRunnerAndLoadPrefab(guid);
            LogAssert.Expect(UnityEngine.LogType.Error, "EnemyCombatAIController requires a component implementing IAttack.");

            NetworkObject spawned = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity);

            Assert.That(spawned.GetComponent<EnemyCombatAIController>().enabled, Is.True);
            Assert.That(spawned.GetComponent<IAttack>(), Is.Null);
            yield return null;
        }

        [UnityTest]
        public IEnumerator EnemyCombatSpawn_StandardMeleeStillInitializes()
        {
            yield return StartRunnerAndLoadPrefab(EnemyMeleePrefabGuid);
            NetworkObject spawned = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity);
            EnemyCombatAIController combat = spawned.GetComponent<EnemyCombatAIController>();

            Assert.That(combat.enabled, Is.True);
            Assert.That(spawned.GetComponent<IAttack>(), Is.Not.Null);
            Assert.That((bool)combat.IsAttackEnabled, Is.False);
            Assert.That(combat.TrySetAttackEnabled(true), Is.True);
            Assert.That((bool)combat.IsAttackEnabled, Is.True);
            yield return null;
        }

        [UnityTest]
        public IEnumerator FatalEnemy_SpawnsDedicatedCorpseLootContainerAndIsIdempotent()
        {
            yield return StartRunnerAndLoadPrefab(EnemyMeleePrefabGuid);

            bool lootConfigured = false;
            string lootError = null;
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    lootConfigured = NetworkSpawnManager.TryConfigureEnemyLootBeforeSpawn(
                        callbackRunner,
                        instance,
                        145_976UL,
                        0,
                        out lootError);
                });

            Assert.That(spawned, Is.Not.Null);
            Assert.That(lootConfigured, Is.True, lootError);
            NetworkId originalNetworkId = spawned.Id;
            EnemyCharacter enemy = spawned.GetComponent<EnemyCharacter>();
            EnemyMovementAIController movement = spawned.GetComponent<EnemyMovementAIController>();
            EnemyCombatAIController combat = spawned.GetComponent<EnemyCombatAIController>();
            Assert.That(enemy, Is.Not.Null);
            Assert.That(spawned.GetComponent<NetworkLootContainer>(), Is.Null);
            Assert.That(spawned.GetComponent<NetworkLootContainerInteractable>(), Is.Null);
            Assert.That(enemy.CorpseLootContainerId.IsValid, Is.False);
            Assert.That(NetworkSpawnManager.TryValidateEnemyLootConfiguration(
                _runner, spawned, 145_976UL, 0, out IReadOnlyList<LootEntry> rolledContent, out string rollError),
                Is.True, rollError);

            _damageDriver.Target = enemy;
            _damageDriver.IsRequested = true;
            int framesRemaining = 120;
            while (enemy.IsAlive && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(enemy.IsAlive, Is.False);
            Assert.That(_damageDriver.LastResult.IsFatal, Is.True);
            Assert.That((bool)movement.IsControlEnabled, Is.False);
            Assert.That((bool)combat.IsAttackEnabled, Is.False);
            Assert.That(enemy.TryGetSpawnedCorpseLootContainer(out NetworkLootContainer container), Is.True);
            NetworkLootContainerInteractable interactable = container.GetComponent<NetworkLootContainerInteractable>();
            Assert.That(interactable, Is.Not.Null);
            Assert.That(container.Object.Id, Is.Not.EqualTo(originalNetworkId));
            Assert.That((bool)container.IsInitialized, Is.True);
            Assert.That((bool)container.IsAvailable, Is.True);
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> contentAfterDeath), Is.True);
            CollectionAssert.AreEqual(rolledContent, contentAfterDeath);
            Assert.That(_runner.TryFindObject(originalNetworkId, out NetworkObject sameObject), Is.True);
            Assert.That(sameObject, Is.SameAs(spawned));
            Assert.That(interactable.CanInteract(new InteractionRequest(
                new EntityId(int.MaxValue), container.Id, _runner.Tick)), Is.True);
            Assert.That(spawned.gameObject.activeInHierarchy, Is.True);

            yield return Interact(interactable);
            Assert.That(_interactionDriver.LastContainerInteractionResult.Success, Is.True);
            Assert.That(container.GenerationState, Is.EqualTo(LootSourceGenerationState.NotApplicable));
            int contentChangeSequence = container.LootChangeSequence;
            Assert.That(container.TryGetLootContent(out contentAfterDeath), Is.True);
            CollectionAssert.AreEqual(rolledContent, contentAfterDeath);

            yield return Interact(interactable);
            Assert.That(_interactionDriver.LastContainerInteractionResult.Success, Is.True);
            Assert.That(container.LootChangeSequence, Is.EqualTo(contentChangeSequence));
            Assert.That(container.TryGetLootContent(out contentAfterDeath), Is.True);
            CollectionAssert.AreEqual(rolledContent, contentAfterDeath);

            yield return new WaitForSeconds(2.1f);
            Transform body = spawned.transform.Find("Body");
            Assert.That(body, Is.Not.Null);
            Assert.That(body.gameObject.activeSelf, Is.True);
            Assert.That(container.TryGetLootContent(out contentAfterDeath), Is.True);
            CollectionAssert.AreEqual(rolledContent, contentAfterDeath);
        }

        [UnityTest]
        public IEnumerator FatalEnemy_WithEmptyLootRoll_StillSpawnsInteractableCorpseContainer()
        {
            yield return StartRunnerAndLoadPrefab(EnemyMeleePrefabGuid);

            ulong emptyRollSeed = 0UL;
            bool foundEmptySeed = false;
            for (ulong candidateSeed = 1UL; candidateSeed <= 512UL; candidateSeed++)
            {
                if (NetworkSpawnManager.TryValidateEnemyLootConfiguration(
                        _runner,
                        _prefab,
                        candidateSeed,
                        0,
                        out IReadOnlyList<LootEntry> preview,
                        out _) &&
                    preview.Count == 0)
                {
                    emptyRollSeed = candidateSeed;
                    foundEmptySeed = true;
                    break;
                }
            }

            Assert.That(foundEmptySeed, Is.True, "Expected GreenSlime loot table to produce an empty roll seed.");

            bool lootConfigured = false;
            string lootError = null;
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    lootConfigured = NetworkSpawnManager.TryConfigureEnemyLootBeforeSpawn(
                        callbackRunner,
                        instance,
                        emptyRollSeed,
                        0,
                        out lootError);
                });

            Assert.That(spawned, Is.Not.Null);
            Assert.That(lootConfigured, Is.True, lootError);

            EnemyCharacter enemy = spawned.GetComponent<EnemyCharacter>();
            Assert.That(enemy, Is.Not.Null);
            Assert.That((bool)enemy.EnemyLootDisabled, Is.False);

            _damageDriver.Target = enemy;
            _damageDriver.IsRequested = true;
            int framesRemaining = 120;
            while (enemy.IsAlive && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(enemy.IsAlive, Is.False);
            Assert.That(
                enemy.TryGetSpawnedCorpseLootContainer(out NetworkLootContainer corpseContainer),
                Is.True,
                "A defeated enemy with loot enabled must still spawn its corpse loot container even when the table roll is empty.");
            Assert.That((bool)corpseContainer.IsInitialized, Is.True);
            Assert.That((bool)corpseContainer.IsAvailable, Is.True);
            Assert.That(corpseContainer.IsEmpty, Is.True);

            Physics2D.SyncTransforms();

            PlayerInteractionConfig interactionConfig = AssetDatabase.LoadAssetAtPath<PlayerInteractionConfig>(
                "Assets/Scriptable Objects/PlayerInteractionConfig.asset");
            Assert.That(interactionConfig, Is.Not.Null);

            EntityRegistry registry = _runner.GetComponent<EntityRegistry>();
            Assert.That(registry, Is.Not.Null);

            var queryObject = new GameObject("CorpsePromptQuery");
            queryObject.transform.SetParent(_runner.transform, false);
            Physics2DInteractionTargetQuery query = queryObject.AddComponent<Physics2DInteractionTargetQuery>();
            typeof(Physics2DInteractionTargetQuery)
                .GetField("_registry", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.SetValue(query, registry);

            var interactorId = new EntityId(int.MaxValue);
            var targetQuery = new InteractionTargetQuery(
                interactorId,
                new Vector2(0.5f, 0f),
                interactionConfig.MaximumDistance,
                interactionConfig.TargetLayerMask);
            IReadOnlyList<InteractionTarget> candidates = query.FindTargets(targetQuery);

            bool selected = InteractionResolver.TrySelect(
                interactorId,
                _runner.Tick.Raw,
                interactionConfig.MaximumDistance,
                candidates,
                registry.TryGetInteractionHandler,
                out InteractionTarget selectedTarget,
                out _,
                out _);

            Assert.That(selected, Is.True, "Expected the empty corpse container to be selectable via Physics2D interaction query.");
            Assert.That(selectedTarget.TargetId, Is.EqualTo(corpseContainer.Id));

            InteractionPromptMetadata promptMetadata = corpseContainer.GetComponent<InteractionPromptMetadata>();
            Assert.That(promptMetadata, Is.Not.Null);
            Assert.That(promptMetadata.PromptText, Is.EqualTo("Saquear cadaver"));
        }

        private IEnumerator StartRunnerAndLoadPrefab(string prefabGuidValue)
        {
            var runnerObject = new GameObject("LootContainerPreSpawnTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _damageDriver = runnerObject.AddComponent<EnemyFatalDamageSimulationDriver>();
            _interactionDriver = runnerObject.AddComponent<BreakableDamageSimulationDriver>();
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

            NetworkObjectGuid prefabGuid = NetworkObjectGuid.Parse(prefabGuidValue);
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(prefabGuid);
            Assert.That(prefabId.IsValid, Is.True);
            _prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(_prefab, Is.Not.Null);
        }

        private NetworkLootContainer SpawnRandomContainer(
            ulong seed,
            int additionalLootChanceBasisPoints)
        {
            bool callbackApplied = false;
            NetworkObject spawned = _runner.Spawn(
                _prefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    NetworkLootContainer container =
                        instance.GetComponent<NetworkLootContainer>();
                    callbackApplied = container != null &&
                        container.TrySetRandomGenerationOverride(
                            callbackRunner,
                            instance,
                            seed,
                            additionalLootChanceBasisPoints);
                });

            Assert.That(callbackApplied, Is.True);
            Assert.That(spawned, Is.Not.Null);
            return spawned.GetComponent<NetworkLootContainer>();
        }

        private IEnumerator Interact(NetworkLootContainerInteractable interactable)
        {
            _interactionDriver.ContainerTarget = interactable;
            _interactionDriver.ContainerInteractorId = new EntityId(int.MaxValue);
            _interactionDriver.IsContainerInteractionRequested = true;
            int framesRemaining = 120;
            while (_interactionDriver.IsContainerInteractionRequested && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(_interactionDriver.IsContainerInteractionRequested, Is.False);
            yield return null;
        }

        private static IEnumerator ShutdownRunner(NetworkRunner runner)
        {
            if (runner != null && runner.IsRunning)
            {
                runner.Shutdown();
                while (runner != null && runner.IsRunning)
                {
                    yield return null;
                }
            }

            if (runner != null)
            {
                UnityEngine.Object.DestroyImmediate(runner.gameObject);
            }
        }
    }
}
#endif

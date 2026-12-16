using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using NetworkBehaviour = Fusion.NetworkBehaviour;
using NetworkObject = Fusion.NetworkObject;
using NetworkTransform = Fusion.NetworkTransform;

namespace Tests.EditMode.Loot
{
    public sealed class LootContainerPrefabTests
    {
        [Test]
        public void LockedChest_UsesAnimatedSpriteSheetAt16PpuAndExistingLootPipeline()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LockedChest.prefab");
            Assert.That(prefab, Is.Not.Null);
            NetworkLootContainer container = prefab.GetComponent<NetworkLootContainer>();
            Assert.That(container.StartsLocked, Is.True);
            Assert.That(container.StartsAvailable, Is.True);
            Assert.That(prefab.GetComponent<NetworkLootContainerInteractable>(), Is.Not.Null);
            GameObject normal = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LootContainer.prefab");
            Assert.That(prefab.GetComponent<LootContainerRandomContentConfig>().Table,
                Is.SameAs(normal.GetComponent<LootContainerRandomContentConfig>().Table));
            const string sheetPath = "Assets/Art/Props/LockedChest-Open-Sheet.png";
            Sprite[] sheetSprites = AssetDatabase.LoadAllAssetsAtPath(sheetPath).OfType<Sprite>().ToArray();
            Assert.That(sheetSprites.Length, Is.EqualTo(4));
            SpriteRenderer renderer = prefab.GetComponentInChildren<SpriteRenderer>(true);
            Assert.That(renderer, Is.Not.Null);
            Assert.That(renderer.sprite, Is.Not.Null);
            Assert.That(renderer.sprite.name, Is.EqualTo("LockedChest-Open-Sheet_0"));
            Assert.That(AssetDatabase.GetAssetPath(renderer.sprite), Is.EqualTo(sheetPath));
            BoxCollider2D interactionCollider = prefab.GetComponent<BoxCollider2D>();
            Assert.That(interactionCollider, Is.Not.Null);
            Assert.That(interactionCollider.isTrigger, Is.True);
            Assert.That(renderer.sprite.bounds.size.x * renderer.transform.localScale.x,
                Is.EqualTo(1.1222f).Within(0.002f));
            Assert.That(renderer.sprite.bounds.size.y * renderer.transform.localScale.y,
                Is.EqualTo(0.6663f).Within(0.002f));
            ChestOpeningPresenter presenter = prefab.GetComponent<ChestOpeningPresenter>();
            Assert.That(presenter, Is.Not.Null);
            Assert.That(prefab.GetComponent<NetworkObject>().NetworkedBehaviours, Does.Contain(presenter));
            var presentation = new SerializedObject(presenter);
            SerializedProperty frames = presentation.FindProperty("_openingFrames");
            Assert.That(frames.arraySize, Is.EqualTo(4));
            for (int index = 0; index < 4; index++)
            {
                Sprite frame = frames.GetArrayElementAtIndex(index).objectReferenceValue as Sprite;
                Assert.That(frame, Is.Not.Null);
                Assert.That(frame.name, Is.EqualTo($"LockedChest-Open-Sheet_{index}"));
                Assert.That(sheetSprites, Does.Contain(frame));
            }
            Assert.That(presentation.FindProperty("_framesPerSecond").floatValue, Is.EqualTo(12f));
            var importer = (TextureImporter)AssetImporter.GetAtPath(sheetPath);
            Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Point));
            Assert.That(importer.mipmapEnabled, Is.False);
            Assert.That(importer.spritePixelsPerUnit, Is.EqualTo(16));
            Assert.That(AssetDatabase.GetLabels(prefab), Does.Contain("FusionPrefab"));
        }

        [TestCase("Assets/Prefabs/LootContainer.prefab")]
        [TestCase("Assets/Prefabs/LockedChest.prefab")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemy.prefab")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/BlueSlime.prefab")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/RedSlime.prefab")]
        public void ProductiveWorldContainerCapacity_IsSix(string prefabPath)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, prefabPath);
            NetworkLootContainer container = prefab.GetComponent<NetworkLootContainer>();
            ContainerRaidLootOriginState origins = prefab.GetComponent<ContainerRaidLootOriginState>();
            NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
            Assert.That(container, Is.Not.Null, prefabPath);
            Assert.That(origins, Is.Not.Null, prefabPath);
            Assert.That(networkObject, Is.Not.Null, prefabPath);
            Assert.That(container.SlotCapacity, Is.EqualTo(NetworkLootContainer.DefaultWorldSlotCapacity), prefabPath);
            Assert.That(container.SupportsFullPlayerInventory, Is.False, prefabPath);
            AssertNetworkBehaviourIsBaked(networkObject, origins);
        }

        [TestCase("Assets/Prefabs/NetworkPlayer.prefab")]
        public void ProductivePlayerReceiverCapacity_IsThirty(string prefabPath)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, prefabPath);
            PlayerLootReceiver receiver = prefab.GetComponent<PlayerLootReceiver>();
            Assert.That(receiver, Is.Not.Null, prefabPath);
            Assert.That(receiver.SlotCapacity, Is.EqualTo(LocalProfileSnapshot.MaxLoadoutSlots), prefabPath);
        }

        [Test]
        public void ContainerPrefab_HasRequiredProductionComponentsAndLayer()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LootContainer.prefab");

            Assert.That(prefab, Is.Not.Null);
            Assert.That(prefab.layer, Is.EqualTo(8));
            BoxCollider2D interactionCollider = prefab.GetComponent<BoxCollider2D>();
            Assert.That(interactionCollider, Is.Not.Null);
            Assert.That(interactionCollider.isTrigger, Is.True);
            Assert.That(prefab.GetComponent<NetworkObject>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<NetworkTransform>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<NetworkLootContainer>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<ContainerRaidLootOriginState>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<NetworkLootContainerInteractable>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<LootContainerRandomContentConfig>(), Is.Not.Null);
        }

        [Test]
        public void ProductiveContainerTable_ContainsCataloguedSingleUnitWeapon()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LootContainer.prefab");

            Assert.That(prefab, Is.Not.Null);
            NetworkLootContainer container = prefab.GetComponent<NetworkLootContainer>();
            LootContainerContentTable table = prefab.GetComponent<LootContainerRandomContentConfig>().Table;
            Assert.That(container, Is.Not.Null);
            Assert.That(table, Is.Not.Null);

            LootContainerContentTableEntry[] weaponEntries = table.Entries
                .Where(entry => entry.Definition != null && entry.Definition.Category == LootCategory.Weapon)
                .ToArray();

            Assert.That(weaponEntries, Is.Not.Empty);
            LootContainerContentTableEntry weaponEntry = weaponEntries[0];
            LootDefinition weapon = weaponEntry.Definition;
            Assert.That(weapon.TryValidate(out string validationError), Is.True, validationError);
            Assert.That(weapon.Icon, Is.Not.Null);
            Assert.That(weapon.DefaultPickupQuantity, Is.EqualTo(1));
            Assert.That(weaponEntry.Weight, Is.GreaterThan(0));
            Assert.That(weaponEntry.MinimumAmount, Is.EqualTo(1));
            Assert.That(weaponEntry.MaximumAmount, Is.EqualTo(1));
            Assert.That(container.LootCatalog.TryGet(weapon.Id, out LootDefinition cataloguedWeapon), Is.True);
            Assert.That(cataloguedWeapon, Is.SameAs(weapon));
            Assert.That(
                LootContainerContentTableValidation.TryCreateSnapshot(
                    table,
                    container.LootCatalog,
                    container.SlotCapacity,
                    NetworkLootContainer.MaxDistinctLootTypes,
                    out ValidatedLootContainerContentSnapshot snapshot,
                    out string snapshotError),
                Is.True,
                snapshotError);
            Assert.That(
                LootContainerContentTableValidation.HasAdditionalStackCapacity(
                    snapshot,
                    out string capacityError),
                Is.True,
                capacityError);
            Assert.That(
                Enumerable.Range(0, snapshot.EntryCount).Select(snapshot.GetEntry),
                Has.Some.Matches<ValidatedLootContainerContentSnapshot.Entry>(entry =>
                    entry.LootId == weapon.LootId && entry.MinimumAmount == 1 && entry.MaximumAmount == 1));

            RaidInventorySlotData slotData = RaidInventorySlotData.Create(
                new LootEntry(weapon.LootId, 1),
                weapon,
                null);
            Assert.That(slotData.DisplayName, Is.EqualTo(weapon.DisplayName));
            Assert.That(slotData.Icon, Is.SameAs(weapon.Icon));
            Assert.That(slotData.Amount, Is.EqualTo(1));
        }

        [TestCase("Assets/Prefabs/Enemies/NetworkEnemy.prefab")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/BlueSlime.prefab")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/RedSlime.prefab")]
        public void EnemyPrefab_PersistsAsItsOwnInitiallyUnavailableLootContainer(string prefabPath)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);

            Assert.That(prefab, Is.Not.Null, prefabPath);
            Assert.That(prefab.GetComponentsInChildren<NetworkObject>(true), Has.Length.EqualTo(1), prefabPath);
            Assert.That(prefab.GetComponent<EnemyCharacter>(), Is.Not.Null, prefabPath);

            NetworkLootContainer container = prefab.GetComponent<NetworkLootContainer>();
            EnemyDefeatPresenter defeatPresenter = prefab.GetComponent<EnemyDefeatPresenter>();
            CircleCollider2D physicalCollider = prefab.GetComponent<CircleCollider2D>();
            Transform damageHitboxTransform = prefab.transform.Find("DamageHitbox");
            Transform lootInteractionTransform = prefab.transform.Find("LootInteraction");

            Assert.That(container, Is.Not.Null, prefabPath);
            Assert.That(container.StartsAvailable, Is.False, prefabPath);
            NetworkLootContainerInteractable interactable = prefab.GetComponent<NetworkLootContainerInteractable>();
            Assert.That(interactable, Is.Not.Null, prefabPath);
            Assert.That(container.SlotCapacity, Is.EqualTo(NetworkLootContainer.DefaultWorldSlotCapacity), prefabPath);
            Assert.That(container.LootCatalog, Is.Not.Null, prefabPath);
            LootContainerRandomContentConfig randomConfig = prefab.GetComponent<LootContainerRandomContentConfig>();
            Assert.That(randomConfig, Is.Not.Null, prefabPath);
            Assert.That(randomConfig.enabled, Is.True, prefabPath);
            Assert.That(randomConfig.Table, Is.Not.Null, prefabPath);
            string expectedTableName = prefabPath.EndsWith("GreenSlime.prefab")
                ? "GreenSlimeLootTable"
                : prefabPath.EndsWith("RedSlime.prefab")
                    ? "RedSlimeLootTable"
                    : prefabPath.EndsWith("NetworkEnemyRanged.prefab")
                        ? "SkeletonRangedLootTable"
                        : "EnemyLootContainerContentTable";
            Assert.That(randomConfig.Table.name, Is.EqualTo(expectedTableName), prefabPath);
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                randomConfig.Table,
                container.LootCatalog,
                container.SlotCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                out ValidatedLootContainerContentSnapshot snapshot,
                out string validationError), Is.True, $"{prefabPath}: {validationError}");
            Assert.That(LootContainerContentTableValidation.HasAdditionalStackCapacity(
                snapshot,
                out string capacityError), Is.True, $"{prefabPath}: {capacityError}");
            Assert.That(defeatPresenter, Is.Not.Null, prefabPath);
            Assert.That(physicalCollider, Is.Not.Null, prefabPath);
            Assert.That(physicalCollider.isTrigger, Is.False, prefabPath);
            Assert.That(damageHitboxTransform, Is.Not.Null, prefabPath);
            Assert.That(lootInteractionTransform, Is.Not.Null, prefabPath);

            Collider2D damageHitbox = damageHitboxTransform.GetComponent<Collider2D>();
            Collider2D interactionCollider = lootInteractionTransform.GetComponent<Collider2D>();
            Assert.That(damageHitbox, Is.Not.Null, prefabPath);
            Assert.That(damageHitbox.isTrigger, Is.True, prefabPath);
            Assert.That(interactionCollider, Is.Not.Null, prefabPath);
            Assert.That(interactionCollider.enabled, Is.True, prefabPath);
            Assert.That(interactionCollider.isTrigger, Is.True, prefabPath);
            Assert.That(interactionCollider.gameObject.layer, Is.EqualTo(8), prefabPath);

            var serializedDefeatPresenter = new SerializedObject(defeatPresenter);
            SerializedProperty defeatColliders = serializedDefeatPresenter.FindProperty("_colliders");
            Assert.That(defeatColliders.arraySize, Is.EqualTo(2), prefabPath);
            var configuredDefeatColliders = new List<Collider2D>(defeatColliders.arraySize);
            for (int index = 0; index < defeatColliders.arraySize; index++)
            {
                Collider2D collider =
                    defeatColliders.GetArrayElementAtIndex(index).objectReferenceValue as Collider2D;
                Assert.That(collider, Is.Not.Null, prefabPath);
                configuredDefeatColliders.Add(collider);
            }

            Assert.That(configuredDefeatColliders.Contains(physicalCollider), Is.True, prefabPath);
            Assert.That(configuredDefeatColliders.Contains(damageHitbox), Is.True, prefabPath);
            Assert.That(configuredDefeatColliders.Contains(interactionCollider), Is.False, prefabPath);

            var serializedInteractable = new SerializedObject(interactable);
            Assert.That(serializedInteractable.FindProperty("_firstOpenProgressReward").intValue,
                Is.Zero, prefabPath);
            Assert.That(serializedInteractable.FindProperty("_firstOpenExperienceReward").longValue,
                Is.Zero, prefabPath);

            var serializedContainer = new SerializedObject(container);
            SerializedProperty interactionColliders = serializedContainer.FindProperty("_interactionColliders");
            Assert.That(interactionColliders.arraySize, Is.EqualTo(1), prefabPath);
            Assert.That(
                interactionColliders.GetArrayElementAtIndex(0).objectReferenceValue,
                Is.SameAs(interactionCollider),
                prefabPath);
            Assert.That(serializedContainer.FindProperty("_initialContent").arraySize, Is.Zero, prefabPath);
        }

        [TestCase("Assets/Prefabs/NetworkPlayer.prefab")]
        public void PlayerPrefab_ComposesOneUnavailableLootEndpointOnItsNetworkRoot(string prefabPath)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);

            Assert.That(prefab, Is.Not.Null);
            Assert.That(prefab.GetComponentsInChildren<NetworkObject>(true), Has.Length.EqualTo(1));
            NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
            PlayerCharacter character = prefab.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = prefab.GetComponent<PlayerLootReceiver>();
            PlayerCorpseGenerationController generationController =
                prefab.GetComponent<PlayerCorpseGenerationController>();
            NetworkLootContainer container = prefab.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable interactable = prefab.GetComponent<NetworkLootContainerInteractable>();
            PlayerWeaponEquipmentNetworkController equipment =
                prefab.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerShieldDefenseNetworkController shieldDefense =
                prefab.GetComponent<PlayerShieldDefenseNetworkController>();
            PlayerRaidLootOriginState playerOrigins = prefab.GetComponent<PlayerRaidLootOriginState>();
            ContainerRaidLootOriginState corpseOrigins = prefab.GetComponent<ContainerRaidLootOriginState>();

            Assert.That(networkObject, Is.Not.Null);
            Assert.That(character, Is.Not.Null);
            Assert.That(receiver, Is.Not.Null);
            Assert.That(generationController, Is.Not.Null);
            Assert.That(container, Is.Not.Null);
            Assert.That(interactable, Is.Not.Null);
            Assert.That(equipment, Is.Not.Null);
            Assert.That(shieldDefense, Is.Not.Null);
            Assert.That(playerOrigins, Is.Not.Null);
            Assert.That(corpseOrigins, Is.Not.Null);
            Assert.That(character.gameObject, Is.SameAs(networkObject.gameObject));
            Assert.That(receiver.gameObject, Is.SameAs(networkObject.gameObject));
            Assert.That(generationController.gameObject, Is.SameAs(networkObject.gameObject));
            Assert.That(container.gameObject, Is.SameAs(networkObject.gameObject));
            Assert.That(interactable.gameObject, Is.SameAs(networkObject.gameObject));

            Assert.That(container.StartsAvailable, Is.False);
            Assert.That(container.SlotCapacity, Is.EqualTo(NetworkLootContainer.MaxDistinctLootTypes));
            Assert.That(container.SupportsFullPlayerInventory, Is.True);
            var serializedContainer = new SerializedObject(container);
            Assert.That(serializedContainer.FindProperty("_initialContent").arraySize, Is.Zero);

            InteractionPromptMetadata metadata = prefab.GetComponent<InteractionPromptMetadata>();
            Assert.That(metadata, Is.Not.Null);
            Assert.That(string.IsNullOrWhiteSpace(metadata.PromptText), Is.False);
            Assert.That(prefab.GetComponent<LootContainerRandomContentConfig>(), Is.Null);
            Assert.That(typeof(ILootReceiver).IsAssignableFrom(typeof(NetworkLootContainer)), Is.True);

            SerializedProperty interactionColliders = serializedContainer.FindProperty("_interactionColliders");
            Assert.That(interactionColliders.arraySize, Is.GreaterThan(0));
            for (int index = 0; index < interactionColliders.arraySize; index++)
            {
                Collider2D collider =
                    interactionColliders.GetArrayElementAtIndex(index).objectReferenceValue as Collider2D;
                Assert.That(collider, Is.Not.Null);
                Assert.That(collider.isTrigger, Is.True);
                Assert.That(collider.gameObject.layer, Is.EqualTo(8));
            }

            AssertNetworkBehaviourIsBaked(networkObject, character);
            AssertNetworkBehaviourIsBaked(networkObject, receiver);
            AssertNetworkBehaviourIsBaked(networkObject, generationController);
            AssertNetworkBehaviourIsBaked(networkObject, container);
            AssertNetworkBehaviourIsBaked(networkObject, interactable);
            AssertNetworkBehaviourIsBaked(networkObject, equipment);
            AssertNetworkBehaviourIsBaked(networkObject, shieldDefense);
            AssertNetworkBehaviourIsBaked(networkObject, playerOrigins);
            AssertNetworkBehaviourIsBaked(networkObject, corpseOrigins);
        }

        [Test]
        public void ProductivePlayerLootEndpoint_AcceptsCatalogBeyondDistinctStackCapacity()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkPlayer.prefab");
            Assert.That(prefab, Is.Not.Null);

            NetworkLootContainer container = prefab.GetComponent<NetworkLootContainer>();
            Assert.That(container, Is.Not.Null);
            Assert.That(container.LootCatalog.DefinitionCount,
                Is.GreaterThan(NetworkLootContainer.MaxDistinctLootTypes));

            bool valid = LootContainerInitializationRules.TryBuild(
                Array.Empty<LootEntry>(),
                container.LootCatalog,
                container.SlotCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                out IReadOnlyList<KeyValuePair<int, int>> entries,
                out string error);

            Assert.That(valid, Is.True, error);
            Assert.That(entries, Is.Empty);
        }

        [Test]
        public void PlayerPrefabs_DoNotReferenceASeparateCorpsePrefab()
        {
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/PlayerCorpse.prefab"), Is.Null);
        }

        [Test]
        public void DebugHarnessPrefab_IsSeparateAndHasNoNetworkGameplayEndpoint()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Prefabs/Debug/LootContainerTransferDebugHarness.prefab");

            Assert.That(prefab, Is.Not.Null);
            Assert.That(prefab.GetComponent<NetworkObject>(), Is.Null);
            Assert.That(prefab.GetComponent<PlayerLootReceiver>(), Is.Null);
        }

        private static void AssertNetworkBehaviourIsBaked(
            NetworkObject networkObject,
            NetworkBehaviour expected)
        {
            Assert.That(networkObject.NetworkedBehaviours, Does.Contain(expected));
        }
    }
}

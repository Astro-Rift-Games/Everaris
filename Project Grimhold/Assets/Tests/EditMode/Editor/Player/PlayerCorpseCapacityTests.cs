using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Player
{
    public sealed class PlayerCorpseCapacityTests
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        // A corpse holds everything a player carries: every backpack slot plus one unit per Equipment slot, all of them distinct
        // templates in the worst case. Derived from the slot rules, so a new slot (the Necklace, US-95) widens it by itself.
        private const int RequiredCorpseCapacity = LootInventoryRules.PhysicalSlotCount + EquipmentSlotRules.SlotCount;
        // The authored cells of the container panel prefab: 30 backpack slots plus the eight original equipment slots (FIX-39). Any
        // further cell is cloned at runtime by RaidLootPanelView.EnsureSlotCount.
        private const int AuthoredContainerPanelCells = LootInventoryRules.PhysicalSlotCount + 8;

        [Test]
        public void RequiredCorpseCapacity_IsThirtyBackpackSlotsPlusNineEquipmentSlots()
        {
            Assert.That(RequiredCorpseCapacity, Is.EqualTo(39));
        }

        [Test]
        public void NetworkLootContainer_DistinctLootCapacity_CoversTheBackpackAndEveryEquipmentSlot()
        {
            Assert.That(NetworkLootContainer.MaxDistinctLootTypes, Is.GreaterThanOrEqualTo(RequiredCorpseCapacity));
            Assert.That(RaidLootOriginPackedBuffer.MaximumStacks, Is.GreaterThanOrEqualTo(RequiredCorpseCapacity));
            Assert.That(RaidLootOriginPackedBuffer.MaximumStacks,
                Is.EqualTo(LootInventoryRules.PhysicalSlotCount + EquipmentSlotRules.SlotCount), "Derived from the slot rules, never a literal.");
            Assert.That(NetworkLootContainer.MaxDistinctLootTypes, Is.EqualTo(RaidLootOriginPackedBuffer.MaximumStacks));
        }

        [Test]
        public void NetworkPlayerPrefab_CorpseContainer_HoldsTheBackpackPlusEveryEquipmentSlot()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null, PlayerPrefabPath);

            NetworkLootContainer corpseContainer = prefab.GetComponent<NetworkLootContainer>();
            Assert.That(corpseContainer, Is.Not.Null, "NetworkPlayer must have NetworkLootContainer.");
            Assert.That(corpseContainer.SlotCapacity, Is.EqualTo(RequiredCorpseCapacity),
                "The serialized capacity is the one the corpse really loads against.");
            Assert.That(corpseContainer.SlotCapacity, Is.EqualTo(NetworkLootContainer.MaxDistinctLootTypes));
            Assert.That(corpseContainer.SupportsFullPlayerInventory, Is.True);

            PlayerLootReceiver playerReceiver = prefab.GetComponent<PlayerLootReceiver>();
            Assert.That(playerReceiver, Is.Not.Null, "NetworkPlayer must have PlayerLootReceiver.");
            Assert.That(playerReceiver.SlotCapacity, Is.EqualTo(LootInventoryRules.PhysicalSlotCount));
        }

        [Test]
        public void LootContainerInitializationRules_AcceptsOneDistinctEntryPerCorpseSlot()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog, Is.Not.Null);
            Assert.That(catalog.DefinitionCount, Is.GreaterThanOrEqualTo(RequiredCorpseCapacity));

            var entries = new List<LootEntry>(RequiredCorpseCapacity);
            for (int i = 0; i < RequiredCorpseCapacity; i++)
            {
                Assert.That(catalog.TryGetByIndex(i, out LootDefinition def), Is.True);
                entries.Add(new LootEntry(def.LootId, 1));
            }

            bool built = LootContainerInitializationRules.TryBuild(
                entries,
                catalog,
                RequiredCorpseCapacity,
                NetworkLootContainer.MaxDistinctLootTypes,
                out IReadOnlyList<KeyValuePair<int, int>> resolvedEntries,
                out string error);

            Assert.That(built, Is.True, error);
            Assert.That(resolvedEntries.Count, Is.EqualTo(RequiredCorpseCapacity));
        }

        [Test]
        public void ContainerLootPanelPrefab_AuthorsThirtyEightCells_AndGrowsToTheNinthEquipmentUnitAtRuntime()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Prefabs/UI/PlayerUI/ContainerLootPanel.prefab");
            Assert.That(prefab, Is.Not.Null);

            RaidLootPanelView panelView = prefab.GetComponent<RaidLootPanelView>();
            Assert.That(panelView, Is.Not.Null);
            Assert.That(panelView.AuthoredSlotCount, Is.GreaterThanOrEqualTo(AuthoredContainerPanelCells));

            // The ninth equipment slot has no authored cell (the panel layout is a UI task): the panel clones one at runtime.
            GameObject instance = Object.Instantiate(prefab);
            try
            {
                var view = instance.GetComponent<RaidLootPanelView>();
                Assert.That(view.EnsureSlotCount(RequiredCorpseCapacity), Is.True);
                Assert.That(view.SlotCount, Is.EqualTo(RequiredCorpseCapacity), "Every corpse unit gets a cell.");
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }
    }
}

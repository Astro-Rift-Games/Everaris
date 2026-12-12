#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// US-95 / TASK-368 T8 (U5): one Spanish name per equipment slot, shared by the Raid and Town equip context actions, the cell
    /// tooltips of the shared panel and the Stash. Before, three private tables disagreed: the context actions printed the enum
    /// name ("Equipar en Necklace", "Equipar en Helmet"), the shared panel had no necklace and the Stash had the only complete table.
    /// </summary>
    public sealed class EquipmentSlotLabelsTests
    {
        private LootDefinitionCatalog _catalog;
        private readonly List<Object> _owned = new();

        [SetUp]
        public void SetUp() =>
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in _owned) if (item != null) Object.DestroyImmediate(item);
            _owned.Clear();
        }

        private static readonly (EquipmentSlot slot, string label)[] Names =
        {
            (EquipmentSlot.WeaponSetAMainHand, "Set A / Mano principal"),
            (EquipmentSlot.WeaponSetAOffHand, "Set A / Mano secundaria"),
            (EquipmentSlot.WeaponSetBMainHand, "Set B / Mano principal"),
            (EquipmentSlot.WeaponSetBOffHand, "Set B / Mano secundaria"),
            (EquipmentSlot.Helmet, "Casco"),
            (EquipmentSlot.Armor, "Armadura"),
            (EquipmentSlot.Gloves, "Guantes"),
            (EquipmentSlot.Boots, "Botas"),
            (EquipmentSlot.Necklace, "Collar")
        };

        [Test]
        public void EverySlotHasItsSpanishName_AndNoSlotIsLeftOut()
        {
            foreach ((EquipmentSlot slot, string label) in Names)
            {
                Assert.That(EquipmentSlotLabels.For(slot), Is.EqualTo(label), slot.ToString());
                Assert.That(EquipmentSlotLabels.EquipAction(slot), Is.EqualTo("Equipar en " + label), slot.ToString());
            }

            Assert.That(Names.Select(n => n.slot), Is.EquivalentTo(EquipmentSlotRules.AllSlots),
                "a new slot must get a name here; the table is the single source");
            Assert.That(EquipmentSlotRules.AllSlots.Select(EquipmentSlotLabels.For).Distinct().Count(), Is.EqualTo(EquipmentSlotRules.AllSlots.Length));
        }

        [Test]
        public void ARaidEquipmentPieceOffersItsSpanishSlotName_NotTheEnumName()
        {
            var provider = new LootEquipContextActionProvider();

            Assert.That(RaidLabelFor(provider, "army_ranger_hat"), Is.EqualTo("Equipar en Casco"));
            Assert.That(RaidLabelFor(provider, "heavy_armor_breastplate"), Is.EqualTo("Equipar en Armadura"));
            Assert.That(RaidLabelFor(provider, "army_ranger_gloves"), Is.EqualTo("Equipar en Guantes"));
            Assert.That(RaidLabelFor(provider, "army_ranger_trousers"), Is.EqualTo("Equipar en Botas"));
            Assert.That(RaidLabelFor(provider, "vitality_necklace"), Is.EqualTo("Equipar en Collar"));
        }

        [Test]
        public void ATownEquipmentPieceOffersItsSpanishSlotName_NotTheEnumName()
        {
            var provider = new TownLootEquipContextActionProvider();
            provider.Bind(new AcceptingEndpoint());

            Assert.That(LabelsFor(provider, "army_ranger_hat"), Is.EqualTo(new[] { "Equipar en Casco" }));
            Assert.That(LabelsFor(provider, "heavy_armor_breastplate"), Is.EqualTo(new[] { "Equipar en Armadura" }));
            Assert.That(LabelsFor(provider, "army_ranger_gloves"), Is.EqualTo(new[] { "Equipar en Guantes" }));
            Assert.That(LabelsFor(provider, "army_ranger_trousers"), Is.EqualTo(new[] { "Equipar en Botas" }));
            Assert.That(LabelsFor(provider, "vitality_necklace"), Is.EqualTo(new[] { "Equipar en Collar" }));
            Assert.That(LabelsFor(provider, "arming_sword"), Is.EqualTo(new[]
            {
                "Equipar en Set A / Mano principal", "Equipar en Set A / Mano secundaria",
                "Equipar en Set B / Mano principal", "Equipar en Set B / Mano secundaria"
            }), "the weapon labels never changed");
            Assert.That(LabelsFor(provider, "shield"), Is.EqualTo(new[]
            {
                "Equipar en Set A / Mano secundaria", "Equipar en Set B / Mano secundaria"
            }));
        }

        [Test]
        public void ARaidWeaponAndShield_KeepTheirPinnedLabels()
        {
            var provider = new LootEquipContextActionProvider();

            Assert.That(RaidLabels(provider, "arming_sword"), Is.EqualTo(new[]
            {
                "Equipar en Set A / Mano principal", "Equipar en Set A / Mano secundaria",
                "Equipar en Set B / Mano principal", "Equipar en Set B / Mano secundaria"
            }));
            Assert.That(RaidLabels(provider, "shield"), Is.EqualTo(new[]
            {
                "Equipar en Set A / Mano secundaria", "Equipar en Set B / Mano secundaria"
            }));
        }

        [Test]
        public void TheEmptyCellOfEverySlot_NamesItWithTheSharedLabel_InTheTooltip()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/PlayerUI/EquipmentPanel.prefab");
            GameObject root = Object.Instantiate(prefab);
            _owned.Add(root);
            RaidInventorySlotView cell = root.GetComponentsInChildren<RaidInventorySlotView>(true).First(c => c.name == "Helmet");
            var titles = new List<string>();
            cell.TooltipRequested += (tooltip, _) => titles.Add(tooltip.Title);

            foreach ((EquipmentSlot slot, string label) in Names)
            {
                cell.PresentEquipmentSlot(slot, RaidInventorySlotData.Empty, false, false);
                cell.OnPointerEnter(null);
            }

            Assert.That(titles, Is.EqualTo(Names.Select(n => n.label).ToArray()));
        }

        private string RaidLabelFor(LootEquipContextActionProvider provider, string lootId)
        {
            string[] labels = RaidLabels(provider, lootId);
            Assert.That(labels, Has.Length.EqualTo(1), lootId);
            return labels[0];
        }

        private string[] RaidLabels(LootEquipContextActionProvider provider, string lootId)
        {
            Assert.That(_catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
            var actions = new List<LootContextActionDescriptor>();
            provider.CollectActions(new LootContextActionContext(new LootEntry(definition.LootId, 1), definition), actions);
            return actions.Select(action => action.Label).ToArray();
        }

        private string[] LabelsFor(TownLootEquipContextActionProvider provider, string lootId)
        {
            Assert.That(_catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
            var actions = new List<LootContextActionDescriptor>();
            provider.CollectActions(new LootContextActionContext(new LootEntry(definition.LootId, 1), definition), actions);
            return actions.Select(action => action.Label).ToArray();
        }

        private sealed class AcceptingEndpoint : ITownEquipmentMutationEndpoint
        {
            public bool CanMutate => true;
            public bool CanEquip(LootId lootId, EquipmentSlot slot) => true;
            public StashOperationResult TryEquip(LootId lootId, EquipmentSlot slot) => StashOperationResult.Success;
            public StashOperationResult TryUnequip(EquipmentSlot slot) => StashOperationResult.Success;
            public System.Threading.Tasks.Task<StashOperationResult> RequestTrainingWeaponAsync(LootId trainingWeaponId, EquipmentSlot targetSlot = EquipmentSlot.None) =>
                System.Threading.Tasks.Task.FromResult(StashOperationResult.Success);
        }
    }
}
#endif

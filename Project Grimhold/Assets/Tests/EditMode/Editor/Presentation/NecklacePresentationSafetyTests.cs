#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// US-95 / TASK-368 T3 (K12) and T8 (S15): the Necklace is the ninth slot and, since T8, has its own authored cell
    /// (<c>NecklaceInventoryCellTests</c> pins the layout and the wiring). Every view that walks <see cref="EquipmentSlotRules.AllSlots"/>
    /// must keep every slot in its own cell: no error, no exception, no misindexing and never the necklace shown in another slot's
    /// cell (nor another piece in the necklace cell). T3 pinned the same properties with eight cells and a null ninth entry.
    /// </summary>
    public sealed class NecklacePresentationSafetyTests
    {
        private const string InventoryScreenPrefab = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";
        private const string EquipmentPanelPrefab = "Assets/Prefabs/UI/PlayerUI/EquipmentPanel.prefab";
        private const string NecklaceAsset = "Assets/Scriptable Objects/Loot/Definitions/VitalityNecklace.asset";

        private static readonly string[] EightCellFields =
        {
            "_weaponSetAMainHandView", "_weaponSetBMainHandView", "_helmetView", "_armorView", "_glovesView", "_bootsView",
            "_weaponSetAOffHandView", "_weaponSetBOffHandView"
        };

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int index = _owned.Count - 1; index >= 0; index--) Object.DestroyImmediate(_owned[index]);
            _owned.Clear();
        }

        private GameObject Instance(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            GameObject instance = Object.Instantiate(prefab);
            _owned.Add(instance);
            return instance;
        }

        private static LootDefinition Necklace()
        {
            var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(NecklaceAsset);
            Assert.That(definition, Is.Not.Null, NecklaceAsset);
            return definition;
        }

        private static RaidInventorySlotView Cell(RaidInventoryView view, string field)
        {
            SerializedProperty property = new SerializedObject(view).FindProperty(field);
            Assert.That(property, Is.Not.Null, field);
            return (RaidInventorySlotView)property.objectReferenceValue;
        }

        [Test]
        public void RaidInventoryView_NineSlotsOverNineCells_PresentsTheNecklaceInItsOwnCell_AndNeverInAnotherOne()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            var view = root.GetComponent<RaidInventoryView>();
            LootDefinition necklace = Necklace();
            var data = new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length];
            Assert.That(data, Has.Length.EqualTo(9));
            data[System.Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Necklace)] =
                RaidInventorySlotData.Create(new LootEntry(necklace.LootId, 1), necklace, null);

            // An error log would fail this test: the view refuses every slot when a cell is missing or the counts differ.
            view.PresentEquipmentSlots(data, WeaponSetSlot.SetA, true);

            foreach (string field in EightCellFields)
            {
                RaidInventorySlotView cell = Cell(view, field);
                Assert.That(cell, Is.Not.Null, field);
                Assert.That(cell.IsOccupied, Is.False, $"{field} must not show the necklace.");
                Assert.That(cell.LootId, Is.Not.EqualTo(necklace.LootId), field);
            }

            RaidInventorySlotView necklaceCell = Cell(view, "_necklaceView");
            Assert.That(necklaceCell, Is.Not.Null);
            Assert.That(necklaceCell.IsOccupied, Is.True);
            Assert.That(necklaceCell.LootId, Is.EqualTo(necklace.LootId));

            var background = (Image)new SerializedObject(Cell(view, "_weaponSetAMainHandView")).FindProperty("_background").objectReferenceValue;
            Assert.That(background.sprite.name, Is.EqualTo("slot_active"), "The eight weapon and armor cells still present their state.");
            Assert.That(view.IsEquipmentDropReserved(EquipmentSlot.Necklace), Is.False);
            view.PresentEquipmentSlots(data, WeaponSetSlot.SetB, false);
        }

        [Test]
        public void RaidInventoryView_AnOccupiedAuthoredCell_StillPresentsItsPiece_BesideTheNecklace()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            var view = root.GetComponent<RaidInventoryView>();
            LootDefinition necklace = Necklace();
            var piece = AssetDatabase.LoadAssetAtPath<LootDefinition>("Assets/Scriptable Objects/Loot/Definitions/ArmingSword.asset");
            var data = new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length];
            data[0] = RaidInventorySlotData.Create(new LootEntry(piece.LootId, 1), piece, null);
            data[8] = RaidInventorySlotData.Create(new LootEntry(necklace.LootId, 1), necklace, null);

            view.PresentEquipmentSlots(data, WeaponSetSlot.SetA, true);

            Assert.That(Cell(view, "_weaponSetAMainHandView").LootId, Is.EqualTo(piece.LootId), "Slot index 0 is still Set A main hand.");
            Assert.That(Cell(view, "_weaponSetBOffHandView").IsOccupied, Is.False, "Slot index 7 is still Set B off hand, not the necklace.");
            Assert.That(Cell(view, "_necklaceView").LootId, Is.EqualTo(necklace.LootId), "Slot index 8 is the necklace cell.");
            Assert.That(Cell(view, "_necklaceView").LootId, Is.Not.EqualTo(piece.LootId));
        }

        [Test]
        public void SlotCell_OnTheNecklaceSlot_ProducesAStateTooltipNamedCollar_WithoutThrowing()
        {
            GameObject root = Instance(EquipmentPanelPrefab);
            RaidInventorySlotView helmetCell = root.GetComponentsInChildren<RaidInventorySlotView>(true).First(c => c.name == "Helmet");
            EquipmentTooltipPresentation? shown = null;
            helmetCell.TooltipRequested += (tooltip, _) => shown = tooltip;
            RaidInventorySlotData empty = RaidInventorySlotData.Empty;

            helmetCell.PresentEquipmentSlot(EquipmentSlot.Necklace, in empty, false, true);
            helmetCell.OnPointerEnter(null);

            Assert.That(shown.HasValue, Is.True);
            Assert.That(shown.Value.Title, Is.EqualTo("Collar"), "the ninth slot has its own name, not the generic fallback.");
        }

        [Test]
        public void LobbyStashUI_HasOneEquipAction_ForEveryEquipmentSlot()
        {
            FieldInfo field = typeof(LobbyStashUI).GetField("EquipActionIds", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "LobbyStashUI.EquipActionIds");
            var ids = (LootContextActionId[])field.GetValue(null);

            Assert.That(ids, Has.Length.EqualTo(EquipmentSlotRules.AllSlots.Length),
                "A context menu indexes this table by slot: a necklace right-click must not run past its end.");
            Assert.That(System.Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Necklace), Is.InRange(0, ids.Length - 1),
                "The table covers the necklace slot (the slot list lists it).");
            Assert.That(ids.Select(id => id.Value).Distinct().Count(), Is.EqualTo(ids.Length));
        }
    }
}
#endif

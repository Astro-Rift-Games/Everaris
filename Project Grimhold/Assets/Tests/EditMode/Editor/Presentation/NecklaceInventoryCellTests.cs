#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using System.Text.RegularExpressions;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// US-95 / TASK-368 T8 (S15), unit 1 of the inventory redesign: the Necklace has its own cell in every equipment grid, in the empty
    /// position between the Helmet and the Armor (decision L42: the current 3-column grid plus the necklace, the slot "more
    /// rectangular than square"). The cell is authored in the prefabs, wired to its serialized view and shown in Town and in Raid.
    ///
    /// Layout contract pinned here: the grid child at the old Spacer4 position is a bare wrapper (no Graphic) that the
    /// GridLayoutGroup drives to the full grid cell, and its only child is the real slot cell, wider than tall, centred in it. The slot
    /// view lives on that child so the enhancement layers (socket, gem and imbue badges), which measure the slot view's own rect,
    /// follow the visible rectangle and not the square grid cell.
    /// </summary>
    public sealed class NecklaceInventoryCellTests
    {
        private const string EquipmentPanelPath = "Assets/Prefabs/UI/PlayerUI/EquipmentPanel.prefab";
        private const string InventoryScreenPath = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";
        private const string AttributesPath = "Assets/Prefabs/TownAttributeAssignmentView.prefab";
        private const string StashPath = "Assets/Prefabs/UI/StashInventory.prefab";
        private const string SocialPlayerPath = "Assets/Prefabs/SocialPlayer.prefab";
        private const string GameplayHudPath = "Assets/Prefabs/UI/PlayerUI/LocalGameplayHud.prefab";
        private const string EffectsPath = "Assets/Prefabs/UI/ItemEnhancementEffects.prefab";
        private const string NecklaceAsset = "Assets/Scriptable Objects/Loot/Definitions/VitalityNecklace.asset";

        private const string EquipmentPanelGrid = "EquipmentGrid";
        private const string InventoryScreenGrid = "RaidInventoryScreen/PanelsRow/EquipmentPanel/EquipmentGrid";
        private const string AttributesGrid = "Content/EquipmentColumn/EquipmentGrid";
        private const string StashGrid = "PanelsRow/EquipmentPanel/EquipmentGrid";

        /// <summary>The nine serialized views of <see cref="RaidInventoryView"/>, in <see cref="EquipmentSlotRules.AllSlots"/> order.</summary>
        private static readonly string[] ViewFields =
        {
            "_weaponSetAMainHandView", "_weaponSetBMainHandView", "_helmetView", "_armorView", "_glovesView", "_bootsView",
            "_weaponSetAOffHandView", "_weaponSetBOffHandView", "_necklaceView"
        };

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int index = _owned.Count - 1; index >= 0; index--) if (_owned[index] != null) Object.DestroyImmediate(_owned[index]);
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

        private static GridLayoutGroup Grid(GameObject root, string path)
        {
            Transform grid = root.transform.Find(path);
            Assert.That(grid, Is.Not.Null, path);
            return grid.GetComponent<GridLayoutGroup>();
        }

        private static string[] ChildNames(Transform parent) =>
            Enumerable.Range(0, parent.childCount).Select(index => parent.GetChild(index).name).ToArray();

        private static LootDefinition Necklace()
        {
            var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(NecklaceAsset);
            Assert.That(definition, Is.Not.Null, NecklaceAsset);
            return definition;
        }

        private static T Reference<T>(Object owner, string field) where T : Object
        {
            SerializedProperty property = new SerializedObject(owner).FindProperty(field);
            Assert.That(property, Is.Not.Null, $"{owner.GetType().Name} must serialize '{field}'");
            return (T)property.objectReferenceValue;
        }

        // ---- the grids -------------------------------------------------------------------------------------------------

        [TestCase(EquipmentPanelPath, EquipmentPanelGrid, "")]
        [TestCase(InventoryScreenPath, InventoryScreenGrid, "")]
        [TestCase(AttributesPath, AttributesGrid, "Slot_")]
        public void ThreeColumnGrid_PutsTheNecklaceWhereSpacer4Was_AndKeepsEveryOtherCell(string prefab, string gridPath, string prefix)
        {
            GridLayoutGroup grid = Grid(Instance(prefab), gridPath);

            Assert.That(ChildNames(grid.transform), Is.EqualTo(new[]
            {
                "Spacer0", prefix + "Helmet", "Spacer2",
                prefix + "WeaponSetAMainHand", prefix + "Necklace", prefix + "WeaponSetAOffHand",
                prefix + "Gloves", prefix + "Armor", prefix + "Boots",
                prefix + "WeaponSetBMainHand", "Spacer10", prefix + "WeaponSetBOffHand"
            }));
            Assert.That(grid.cellSize, Is.EqualTo(new Vector2(130f, 130f)));
            Assert.That(grid.spacing, Is.EqualTo(new Vector2(12f, 12f)));
            Assert.That(grid.constraint, Is.EqualTo(GridLayoutGroup.Constraint.FixedColumnCount));
            Assert.That(grid.constraintCount, Is.EqualTo(3));
        }

        [TestCase(EquipmentPanelPath, EquipmentPanelGrid, "Necklace")]
        [TestCase(InventoryScreenPath, InventoryScreenGrid, "Necklace")]
        [TestCase(AttributesPath, AttributesGrid, "Slot_Necklace")]
        [TestCase(StashPath, StashGrid, "Necklace")]
        public void TheNecklaceGridChild_IsABareWrapper_HoldingOneWiderThanTallCell(string prefab, string gridPath, string name)
        {
            GridLayoutGroup grid = Grid(Instance(prefab), gridPath);
            Transform wrapper = grid.transform.Find(name);
            Assert.That(wrapper, Is.Not.Null, name);

            Assert.That(wrapper.GetComponents<Graphic>(), Is.Empty, "the grid-driven cell draws and intercepts nothing");
            Assert.That(wrapper.GetComponent<RaidInventorySlotView>(), Is.Null);
            Assert.That(wrapper.GetComponent<TownEquipmentSlotView>(), Is.Null);
            Assert.That(wrapper.childCount, Is.EqualTo(1));

            var frame = (RectTransform)wrapper.GetChild(0);
            Assert.That(frame.name, Is.EqualTo(name));
            Assert.That(frame.anchorMin, Is.EqualTo(new Vector2(0.5f, 0.5f)));
            Assert.That(frame.anchorMax, Is.EqualTo(new Vector2(0.5f, 0.5f)));
            Assert.That(frame.pivot, Is.EqualTo(new Vector2(0.5f, 0.5f)));
            Assert.That(frame.anchoredPosition, Is.EqualTo(Vector2.zero), "centred in the grid cell");
            Assert.That(frame.sizeDelta.x, Is.EqualTo(grid.cellSize.x), "as wide as the grid cell");
            // 64x64 icon box + the 8 px frame border on each side is the smallest frame that does not crowd the icon.
            Assert.That(frame.sizeDelta.y, Is.InRange(80f, grid.cellSize.y * 0.8f), "visibly rectangular and still holding the 64x64 icon box");
            Assert.That(frame.sizeDelta.x / frame.sizeDelta.y, Is.GreaterThanOrEqualTo(1.4f));

            var icon = (RectTransform)frame.Find("Icon");
            Assert.That(icon, Is.Not.Null);
            Assert.That(icon.sizeDelta, Is.EqualTo(new Vector2(64f, 64f)), "the icon box rule of SlotIconBoxSizingTests");
            Assert.That(icon.anchorMin, Is.EqualTo(new Vector2(0.5f, 0.5f)));
            Assert.That(icon.anchoredPosition, Is.EqualTo(Vector2.zero));
        }

        [TestCase(EquipmentPanelPath, EquipmentPanelGrid)]
        [TestCase(StashPath, StashGrid)]
        public void TheNecklaceCell_IsComposedLikeTheOtherCells(string prefab, string gridPath)
        {
            GridLayoutGroup grid = Grid(Instance(prefab), gridPath);
            Transform helmet = grid.transform.Find("Helmet");
            var reference = helmet.GetComponent<RaidInventorySlotView>();
            var cell = grid.transform.Find("Necklace/Necklace").GetComponent<RaidInventorySlotView>();
            Assert.That(cell, Is.Not.Null);

            Assert.That(cell.GetComponent<UnityEngine.UI.Button>(), Is.Not.Null);
            Assert.That(cell.GetComponent<UiButtonFeedback>(), Is.Not.Null);
            var frame = cell.GetComponent<Image>();
            var referenceFrame = helmet.GetComponent<Image>();
            Assert.That(frame.sprite, Is.SameAs(referenceFrame.sprite), "same frame art as the armor cells");
            Assert.That(frame.type, Is.EqualTo(referenceFrame.type));
            Assert.That(frame.raycastTarget, Is.True);

            Assert.That(Reference<Object>(cell, "_icon"), Is.SameAs(cell.transform.Find("Icon").GetComponent<Image>()));
            Assert.That(Reference<Object>(cell, "_background"), Is.SameAs(frame), "the visible rectangle is the cell's own background");
            Assert.That(Reference<Object>(cell, "_button"), Is.SameAs(cell.GetComponent<UnityEngine.UI.Button>()));
            var name = Reference<TMPro.TMP_Text>(cell, "_nameText");
            Assert.That(name, Is.Not.Null, "SessionCompositionConfigurationTests requires the reference on every cell");
            Assert.That(name.gameObject.activeSelf, Is.False, "equipment cells draw no name");
            Assert.That(new SerializedObject(cell).FindProperty("_amountText").objectReferenceValue, Is.Null, "equipment cells carry no quantity");

            var effects = AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeView>(EffectsPath);
            Assert.That(Reference<ItemEnhancementBadgeView>(cell, "_enhancementEffectsPrefab"), Is.SameAs(effects));
            Assert.That(Reference<ItemEnhancementBadgeView>(reference, "_enhancementEffectsPrefab"), Is.SameAs(effects));
            Assert.That(cell.transform.Find("Icon").childCount, Is.Zero, "the icon keeps no children");
        }

        [TestCase(EquipmentPanelPath, EquipmentPanelGrid)]
        [TestCase(AttributesPath, AttributesGrid)]
        public void TheNecklaceCell_SitsBetweenTheHelmetAndTheArmor_InsideItsGridCell(string prefab, string gridPath)
        {
            GameObject root = Instance(prefab);
            Grid(root, gridPath);
            var canvasRoot = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            _owned.Add(canvasRoot);
            root.transform.SetParent(canvasRoot.transform, false);
            Canvas.ForceUpdateCanvases();
            Transform grid = root.transform.Find(gridPath);
            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)grid);
            string prefix = prefab == AttributesPath ? "Slot_" : string.Empty;

            Rect helmet = WorldRect(grid.Find(prefix + "Helmet"));
            Rect armor = WorldRect(grid.Find(prefix + "Armor"));
            Rect wrapper = WorldRect(grid.Find(prefix + "Necklace"));
            Rect frame = WorldRect(grid.Find(prefix + "Necklace/" + prefix + "Necklace"));
            Rect setAMainHand = WorldRect(grid.Find(prefix + "WeaponSetAMainHand"));

            Assert.That(wrapper.center.x, Is.EqualTo(helmet.center.x).Within(0.01f), "same column as the Helmet");
            Assert.That(wrapper.center.x, Is.EqualTo(armor.center.x).Within(0.01f), "same column as the Armor");
            Assert.That(wrapper.center.y, Is.LessThan(helmet.center.y), "below the Helmet");
            Assert.That(wrapper.center.y, Is.GreaterThan(armor.center.y), "above the Armor");
            Assert.That(wrapper.center.y, Is.EqualTo(setAMainHand.center.y).Within(0.01f), "in the row of the main hand, where Spacer4 was");
            Assert.That(wrapper.size, Is.EqualTo(new Vector2(130f, 130f)));
            Assert.That(frame.center.x, Is.EqualTo(wrapper.center.x).Within(0.01f));
            Assert.That(frame.center.y, Is.EqualTo(wrapper.center.y).Within(0.01f));
            Assert.That(frame.width, Is.GreaterThan(frame.height));
            Assert.That(frame.yMin, Is.GreaterThanOrEqualTo(wrapper.yMin - 0.01f));
            Assert.That(frame.yMax, Is.LessThanOrEqualTo(wrapper.yMax + 0.01f));
        }

        private static Rect WorldRect(Transform transform)
        {
            var corners = new Vector3[4];
            ((RectTransform)transform).GetWorldCorners(corners);
            return Rect.MinMaxRect(corners[0].x, corners[0].y, corners[2].x, corners[2].y);
        }

        // ---- the attributes tab ----------------------------------------------------------------------------------------

        [Test]
        public void AttributesTab_ListsTheNecklaceCell_AsTheNinthSlot()
        {
            var view = Instance(AttributesPath).GetComponent<TownAttributeAssignmentView>();
            SerializedProperty slots = new SerializedObject(view).FindProperty("_equipmentSlots");
            Assert.That(slots.arraySize, Is.EqualTo(9));

            TownEquipmentSlotView[] listed = Enumerable.Range(0, slots.arraySize)
                .Select(index => (TownEquipmentSlotView)slots.GetArrayElementAtIndex(index).objectReferenceValue).ToArray();
            Assert.That(listed, Has.None.Null);
            Assert.That(listed.Select(cell => cell.Slot), Is.EquivalentTo(EquipmentSlotRules.AllSlots));
            TownEquipmentSlotView necklace = listed.Single(cell => cell.Slot == EquipmentSlot.Necklace);
            Assert.That(necklace.name, Is.EqualTo("Slot_Necklace"));
            Assert.That((int)necklace.Slot, Is.EqualTo(9));
            Assert.That(necklace.transform.parent.name, Is.EqualTo("Slot_Necklace"));
            Assert.That(necklace.transform.parent.parent.name, Is.EqualTo("EquipmentGrid"));
        }

        [Test]
        public void AttributesTab_ShowsTheEquippedNecklace_OrTheEmptyState()
        {
            GameObject root = Instance(AttributesPath);
            var view = root.GetComponent<TownAttributeAssignmentView>();
            TownEquipmentSlotView necklace = root.GetComponentsInChildren<TownEquipmentSlotView>(true).Single(cell => cell.Slot == EquipmentSlot.Necklace);
            var icon = (Image)new SerializedObject(necklace).FindProperty("_icon").objectReferenceValue;
            Sprite art = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            _owned.Add(art);

            var entry = new TownEquipmentSlotEntry(EquipmentSlot.Necklace, Necklace().LootId, "Collar de Vitalidad", art);
            view.PresentStatistics(new TownCharacterStatisticsPresentation(
                new TownStatBreakdown(100, 15), new TownStatBreakdown(100, 0), new TownStatBreakdown(100, 0),
                0, 0, 0f, 0f, 0f, new TownWeaponStatistics[0], new[] { entry }));
            Assert.That(necklace.HasItem, Is.True);
            Assert.That(necklace.ItemName, Is.EqualTo("Collar de Vitalidad"));
            Assert.That(icon.sprite, Is.SameAs(art));
            Assert.That(icon.enabled, Is.True);
            Assert.That(root.GetComponentsInChildren<TownEquipmentSlotView>(true).Where(cell => cell != necklace).Any(cell => cell.HasItem), Is.False,
                "no other cell shows the necklace");

            view.PresentStatistics(new TownCharacterStatisticsPresentation(
                new TownStatBreakdown(100, 0), new TownStatBreakdown(100, 0), new TownStatBreakdown(100, 0),
                0, 0, 0f, 0f, 0f, new TownWeaponStatistics[0], new TownEquipmentSlotEntry[0]));
            Assert.That(necklace.HasItem, Is.False);
            Assert.That(icon.enabled, Is.False, "the empty necklace shows its frame only: there is no category glyph for it yet");
        }

        // ---- the shared Raid / Town panel --------------------------------------------------------------------------------

        [Test]
        public void SharedPanel_WiresTheNecklaceView_ToTheCellOfItsEquipmentGrid()
        {
            var screen = AssetDatabase.LoadAssetAtPath<GameObject>(InventoryScreenPath);
            var view = screen.GetComponent<RaidInventoryView>();

            RaidInventorySlotView necklace = Reference<RaidInventorySlotView>(view, "_necklaceView");
            Assert.That(necklace, Is.Not.Null);
            Transform grid = screen.transform.Find(InventoryScreenGrid);
            Assert.That(necklace.transform, Is.SameAs(grid.Find("Necklace/Necklace")));
            foreach (string field in ViewFields) Assert.That(Reference<RaidInventorySlotView>(view, field), Is.Not.Null, field);
            Assert.That(ViewFields.Select(field => Reference<RaidInventorySlotView>(view, field)).Distinct().Count(), Is.EqualTo(9),
                "one distinct cell per slot");
        }

        [Test]
        public void SharedPanel_HoldsNineEquipmentCells_AndEveryOneIsListedByTheView()
        {
            GameObject root = Instance(InventoryScreenPath);
            RaidInventorySlotView[] cells = root.transform.Find(InventoryScreenGrid).GetComponentsInChildren<RaidInventorySlotView>(true);
            var view = root.GetComponent<RaidInventoryView>();

            Assert.That(cells, Has.Length.EqualTo(9));
            Assert.That(cells, Is.EquivalentTo(ViewFields.Select(field => Reference<RaidInventorySlotView>(view, field))),
                "no authored equipment cell is left unreferenced and none is listed twice");
        }

        [TestCase(SocialPlayerPath)]
        [TestCase(GameplayHudPath)]
        public void BothHosts_StillBindEveryEquipmentView_TheNecklaceCellIncluded(string hostPath)
        {
            var host = AssetDatabase.LoadAssetAtPath<GameObject>(hostPath);
            Assert.That(host, Is.Not.Null, hostPath);
            RaidInventoryView[] views = host.GetComponentsInChildren<RaidInventoryView>(true);
            Assert.That(views, Has.Length.EqualTo(1), hostPath);

            foreach (string field in ViewFields)
            {
                var cell = Reference<RaidInventorySlotView>(views[0], field);
                Assert.That(cell, Is.Not.Null, $"{hostPath} {field}");
                Assert.That(cell.transform.IsChildOf(views[0].transform), Is.True, $"{hostPath} {field} belongs to the hosted screen");
            }

            var necklace = Reference<RaidInventorySlotView>(views[0], "_necklaceView");
            Assert.That(necklace.name, Is.EqualTo("Necklace"));
            Assert.That(necklace.transform.parent.parent.name, Is.EqualTo("EquipmentGrid"));
        }

        [Test]
        public void PresentEquipmentSlots_ShowsTheNecklaceInItsOwnCell_WithItsIconAndTheEmptyStateOtherwise()
        {
            GameObject root = Instance(InventoryScreenPath);
            var view = root.GetComponent<RaidInventoryView>();
            RaidInventorySlotView cell = Reference<RaidInventorySlotView>(view, "_necklaceView");
            LootDefinition necklace = Necklace();
            var data = new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length];
            int index = System.Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Necklace);
            Assert.That(index, Is.EqualTo(8));
            data[index] = RaidInventorySlotData.Create(new LootEntry(necklace.LootId, 1), necklace, null);

            view.PresentEquipmentSlots(data, WeaponSetSlot.SetA, true);

            Assert.That(cell.IsOccupied, Is.True);
            Assert.That(cell.LootId, Is.EqualTo(necklace.LootId));
            var icon = Reference<Image>(cell, "_icon");
            Assert.That(necklace.Icon, Is.Not.Null, "the shipped necklaces carry an icon");
            Assert.That(icon.sprite, Is.SameAs(necklace.Icon), "the cell draws the icon of its definition");
            Assert.That(icon.enabled, Is.True);
            foreach (string field in ViewFields.Take(8))
                Assert.That(Reference<RaidInventorySlotView>(view, field).IsOccupied, Is.False, $"{field} never shows the necklace");

            view.PresentEquipmentSlots(new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length], WeaponSetSlot.SetA, true);
            Assert.That(cell.IsOccupied, Is.False);
            EquipmentTooltipPresentation? shown = null;
            cell.TooltipRequested += (tooltip, _) => shown = tooltip;
            cell.OnPointerEnter(null);
            Assert.That(shown.HasValue, Is.True);
            Assert.That(shown.Value.Title, Is.EqualTo("Collar"));
            Assert.That(shown.Value.Body, Is.EqualTo("Vacío"));
        }

        [Test]
        public void ANecklaceCell_ShowsItsBonusInTheTooltip_WhenHovered()
        {
            GameObject root = Instance(InventoryScreenPath);
            var view = root.GetComponent<RaidInventoryView>();
            RaidInventorySlotView cell = Reference<RaidInventorySlotView>(view, "_necklaceView");
            LootDefinition necklace = Necklace();
            var data = new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length];
            data[8] = RaidInventorySlotData.Create(new LootEntry(necklace.LootId, 1), necklace, null);
            view.PresentEquipmentSlots(data, WeaponSetSlot.SetA, true);
            EquipmentTooltipPresentation? shown = null;
            cell.TooltipRequested += (tooltip, _) => shown = tooltip;

            cell.OnPointerEnter(null);

            Assert.That(shown.HasValue, Is.True);
            Assert.That(shown.Value.Title, Is.EqualTo("Collar de Vitalidad"));
            Assert.That(shown.Value.Details.Subtitle, Is.EqualTo("Collar"));
            Assert.That(shown.Value.Body, Is.EqualTo("Bono: +15 Vida máxima"));
        }

        [Test]
        public void AMissingNecklaceView_IsReportedLikeAnyOtherMissingEquipmentView()
        {
            GameObject root = Instance(InventoryScreenPath);
            var view = root.GetComponent<RaidInventoryView>();
            var serialized = new SerializedObject(view);
            SerializedProperty property = serialized.FindProperty("_necklaceView");
            Assert.That(property, Is.Not.Null, "RaidInventoryView must serialize _necklaceView");
            property.objectReferenceValue = null;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            LogAssert.Expect(LogType.Error, new Regex("no serialized view for Necklace"));
            view.PresentEquipmentSlots(new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length], WeaponSetSlot.SetA, true);
        }

        // ---- the stash -------------------------------------------------------------------------------------------------

        [Test]
        public void Stash_HasTheNecklaceCell_WiredToItsView_AndMatchesTheThreeColumnEquipmentLayout()
        {
            GameObject root = Instance(StashPath);
            var stash = root.GetComponent<LobbyStashUI>();
            var panel = (RectTransform)root.transform.Find("PanelsRow/EquipmentPanel");
            GridLayoutGroup grid = Grid(root, StashGrid);

            Assert.That(panel.sizeDelta, Is.EqualTo(new Vector2(372f, 700f)));
            Assert.That(grid.constraint, Is.EqualTo(GridLayoutGroup.Constraint.FixedColumnCount));
            Assert.That(grid.constraintCount, Is.EqualTo(3));

            RaidInventorySlotView necklace = Reference<RaidInventorySlotView>(stash, "_necklaceView");
            Assert.That(necklace, Is.Not.Null);
            Assert.That(necklace.transform, Is.SameAs(grid.transform.Find("Necklace/Necklace")));
            Assert.That(ChildNames(grid.transform), Is.EqualTo(new[]
            {
                "Spacer0", "Helmet", "Spacer2",
                "WeaponSetAMainHand", "Necklace", "WeaponSetAOffHand",
                "Gloves", "Armor", "Boots",
                "WeaponSetBMainHand", "Spacer10", "WeaponSetBOffHand"
            }));
            foreach (string field in new[] { "_weaponSetAMainHandView", "_weaponSetBMainHandView", "_helmetView", "_armorView", "_glovesView",
                "_bootsView", "_weaponSetAOffHandView", "_weaponSetBOffHandView" })
                Assert.That(Reference<RaidInventorySlotView>(stash, field), Is.Not.Null, field);
        }

        [Test]
        public void Stash_EveryEquipmentCell_StaysInsideItsPanel_BelowTheTitle()
        {
            GameObject root = Instance(StashPath);
            var canvasRoot = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            _owned.Add(canvasRoot);
            root.transform.SetParent(canvasRoot.transform, false);
            Canvas.ForceUpdateCanvases();
            var panel = (RectTransform)root.transform.Find("PanelsRow/EquipmentPanel");
            var grid = (RectTransform)panel.Find("EquipmentGrid");
            LayoutRebuilder.ForceRebuildLayoutImmediate(grid);
            var title = (RectTransform)panel.Find("RaidEquipmentTitle");
            Rect titleRect = LocalRect(panel, title);
            Rect panelRect = panel.rect;

            foreach (Transform wrapper in grid)
            {
                Rect cell = LocalRect(panel, (RectTransform)wrapper);
                Assert.That(cell.yMin, Is.GreaterThanOrEqualTo(panelRect.yMin - 0.01f), $"{wrapper.name} bottom inside the panel");
                Assert.That(cell.yMax, Is.LessThanOrEqualTo(titleRect.yMin + 0.01f), $"{wrapper.name} stays below the title");
                Assert.That(cell.xMin, Is.GreaterThanOrEqualTo(panelRect.xMin - 0.01f), wrapper.name);
                Assert.That(cell.xMax, Is.LessThanOrEqualTo(panelRect.xMax + 0.01f), wrapper.name);
            }
        }

        private static Rect LocalRect(RectTransform space, RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector3 min = space.InverseTransformPoint(corners[0]);
            Vector3 max = space.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
    }
}
#endif

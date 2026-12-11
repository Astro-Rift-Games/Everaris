#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Inventory slot legibility (visual polish, Town and Raid share the same slot prefabs): empty cells must read as a
    /// frame against their panel, cells show the stack count at a legible size, and the item name lives in the tooltip.
    /// </summary>
    public sealed class InventorySlotLegibilityTests
    {
        private const string Atlas = "Assets/Art/UI/Charcoal/grimhold-ui-charcoal.png";
        private const string SlotPrefab = "Assets/Prefabs/UI/RaidInventorySlot.prefab";
        private const string PlayerPanelPrefab = "Assets/Prefabs/UI/PlayerUI/PlayerInventoryPanel.prefab";
        private const string ContainerPanelPrefab = "Assets/Prefabs/UI/PlayerUI/ContainerLootPanel.prefab";
        private const string StashPrefab = "Assets/Prefabs/UI/StashInventory.prefab";
        private const string InventoryScreenPrefab = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";

        // Relative luminance ratios (WCAG formula) between an empty cell and the panel that hosts it. The charcoal palette
        // is deliberately low-key, so the thresholds are the lowest values at which both the 1px frame ring and the cell
        // interior stay distinguishable at the 960x540 half-scale render of the 1920x1080 reference.
        private const float MinFrameRingContrast = 2.5f;
        private const float MinCellWellContrast = 1.25f;

        // Alagard 16 is the Label token of UiDesignSystemArchitecture.md and the target stack-count size at the 1920x1080 reference.
        private const float MinStackCountFontSize = 16f;

        private readonly List<Object> _owned = new();
        private Texture2D _atlasPixels;

        [SetUp]
        public void SetUp()
        {
            _atlasPixels = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            Assert.That(ImageConversion.LoadImage(_atlasPixels, File.ReadAllBytes(Atlas)), Is.True);
            _owned.Add(_atlasPixels);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in _owned) if (item != null) Object.DestroyImmediate(item);
            _owned.Clear();
        }

        [TestCase(PlayerPanelPrefab, "PlayerInventoryPanel")]
        [TestCase(StashPrefab, "PlayerInventoryPanel")]
        [TestCase(StashPrefab, "StashInventoryPanel")]
        [TestCase(ContainerPanelPrefab, "ContainerLootPanel")]
        public void EmptyCellFrameContrastsWithTheHostPanel(string prefabPath, string panelName)
        {
            GameObject root = Instance(prefabPath);
            Image panel = root.GetComponentsInChildren<Image>(true).First(i => i.name.Replace("(Clone)", "") == panelName); // Instantiate renames the root to "<Name>(Clone)"
            RaidInventorySlotView cell = GridCells(root).First();

            Sprite empty = (Sprite)Field(cell, "_emptySprite").objectReferenceValue;
            Color panelInterior = Effective(Pixel(panel.sprite, Interior), panel.color);
            Color cellInterior = Effective(Pixel(empty, Interior), Background(cell).color);
            Color cellRing = Effective(BrightestBorderPixel(empty), Background(cell).color);

            Assert.That(Contrast(cellRing, panelInterior), Is.GreaterThanOrEqualTo(MinFrameRingContrast),
                $"{prefabPath}:{panelName} empty-cell frame ring vs panel '{panel.sprite.name}'");
            Assert.That(Contrast(cellInterior, panelInterior), Is.GreaterThanOrEqualTo(MinCellWellContrast),
                $"{prefabPath}:{panelName} empty-cell interior vs panel '{panel.sprite.name}'");
        }

        [Test]
        public void EveryCellOfThePersonalGridIsAFramedEmptySlotWhenCleared()
        {
            GameObject root = Instance(PlayerPanelPrefab);
            RaidInventorySlotView[] cells = GridCells(root).ToArray();
            Assert.That(cells, Has.Length.EqualTo(30));
            foreach (RaidInventorySlotView cell in cells)
            {
                cell.Clear();
                Image background = Background(cell);
                Assert.That(background.enabled, Is.True, cell.name);
                Assert.That(background.color.a, Is.EqualTo(1f), cell.name);
                Assert.That(background.sprite, Is.Not.Null, cell.name);
                Assert.That(background.sprite.name, Is.EqualTo("slot_empty"), cell.name);
                Assert.That(AssetDatabase.GetAssetPath(background.sprite), Is.EqualTo(Atlas), cell.name);
            }
        }

        [Test]
        public void QuickSlotsShowTheSlotFrameWhenEmptyAndWhenBound()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            var view = root.GetComponent<RaidInventoryView>();
            Sprite icon = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 1, 1), Vector2.zero);
            _owned.Add(icon);
            RaidInventorySlotView[] quickSlots = QuickSlots(view);
            Assert.That(quickSlots, Has.Length.EqualTo(4));
            for (int index = 0; index < quickSlots.Length; index++)
            {
                RaidInventorySlotView slot = quickSlots[index];
                Image background = Background(slot);
                slot.PresentQuickSlot(index, false, default, null, null, 0, false);
                Assert.That(background.enabled, Is.True, slot.name);
                Assert.That(background.sprite.name, Is.EqualTo("slot_empty"), slot.name + " empty");
                slot.PresentQuickSlot(index, true, new LootId("quick-test"), icon, "Potion", 3, true);
                Assert.That(background.enabled, Is.True, slot.name);
                Assert.That(background.sprite.name, Is.EqualTo("slot_occupied"), slot.name + " bound");
            }
        }

        // L8: Quick Slots show the icon and the amount only; "Quick Slot N" and the item name live in the tooltip.
        [Test]
        public void QuickSlotsShowNoLabelAndKeepALegibleAmount()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            LootDefinition definition = Definition("quick-test", "Poción de prueba");
            var view = root.GetComponent<RaidInventoryView>();
            RaidInventorySlotView[] slots = QuickSlots(view);
            for (int index = 0; index < slots.Length; index++)
            {
                RaidInventorySlotView slot = slots[index];
                var label = (TMP_Text)Field(slot, "_nameText").objectReferenceValue;
                Assert.That(label.gameObject.activeSelf, Is.False, slot.name + " name label is hidden");

                view.PresentQuickSlot(index, true, definition.LootId, null, definition.DisplayName, 3, true);
                Assert.That(label.text, Is.Empty, slot.name + " bound");
                view.PresentQuickSlot(index, false, default, null, null, 0, false);
                Assert.That(label.text, Is.Empty, slot.name + " empty");

                var amount = (TMP_Text)Field(slot, "_amountText").objectReferenceValue;
                Assert.That(amount.enableAutoSizing, Is.False, slot.name);
                Assert.That(amount.fontSize, Is.GreaterThanOrEqualTo(MinStackCountFontSize), slot.name);
            }
        }

        [Test]
        public void BoundQuickSlotAmountStaysVisibleOnTheCell()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            LootDefinition definition = Definition("quick-test", "Poción de prueba");
            var view = root.GetComponent<RaidInventoryView>();

            view.PresentQuickSlot(2, true, definition.LootId, null, definition.DisplayName, 7, true);

            Assert.That(((TMP_Text)Field(QuickSlots(view)[2], "_amountText").objectReferenceValue).text, Is.EqualTo("× 7"));
        }

        [Test]
        public void EmptyQuickSlotTooltipNamesTheSlotAndItsState()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            var view = root.GetComponent<RaidInventoryView>();
            RaidInventorySlotView slot = QuickSlots(view)[1];
            var requested = new List<EquipmentTooltipPresentation>();
            slot.TooltipRequested += (tooltip, _) => requested.Add(tooltip);

            view.PresentQuickSlot(1, false, default, null, null, 0, false);
            slot.OnPointerEnter(null);

            Assert.That(requested, Has.Count.EqualTo(1), "an empty Quick Slot must request a tooltip on hover");
            Assert.That(requested[0].Title, Is.EqualTo("Quick Slot 2"));
            Assert.That(requested[0].Body, Is.EqualTo("Vacío"));
        }

        [Test]
        public void BoundQuickSlotTooltipIsTheItemTooltipPlusTheSlotNumber()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            LootDefinition definition = Definition("quick-test", "Poción de prueba");
            var view = root.GetComponent<RaidInventoryView>();
            RaidInventorySlotView slot = QuickSlots(view)[0];
            EquipmentTooltipPresentation itemTooltip = EquipmentTooltipPresentationBuilder.Build(definition);
            var requested = new List<EquipmentTooltipPresentation>();
            slot.TooltipRequested += (tooltip, _) => requested.Add(tooltip);

            view.PresentQuickSlot(0, true, definition.LootId, null, definition.DisplayName, 3, true, itemTooltip);
            slot.OnPointerEnter(null);

            Assert.That(requested, Has.Count.EqualTo(1));
            Assert.That(requested[0].Title, Is.EqualTo("Poción de prueba"));
            Assert.That(requested[0].Body, Does.StartWith("Quick Slot 1"));
            Assert.That(requested[0].Body, Does.Contain(itemTooltip.Body));
        }

        [TestCase(PlayerPanelPrefab)]
        [TestCase(StashPrefab)]
        [TestCase(ContainerPanelPrefab)]
        [TestCase(SlotPrefab)]
        public void CellNameLabelsAreHiddenInEveryGridCell(string prefabPath)
        {
            GameObject root = Instance(prefabPath);
            RaidInventorySlotView[] cells = root.GetComponentsInChildren<RaidInventorySlotView>(true);
            Assert.That(cells, Is.Not.Empty);
            foreach (RaidInventorySlotView cell in cells)
            {
                var label = (TMP_Text)Field(cell, "_nameText").objectReferenceValue;
                Assert.That(label, Is.Not.Null, cell.name + " keeps its serialized name reference");
                Assert.That(label.gameObject.activeSelf, Is.False, cell.name + " draws no name");
            }
        }

        [TestCase(PlayerPanelPrefab)]
        [TestCase(StashPrefab)]
        [TestCase(ContainerPanelPrefab)]
        [TestCase(SlotPrefab)]
        public void StackCountIsLegibleAndFitsItsRectangle(string prefabPath)
        {
            GameObject root = Instance(prefabPath);
            RaidInventorySlotView[] cells = prefabPath == SlotPrefab
                ? new[] { root.GetComponent<RaidInventorySlotView>() }
                : GridCells(root).ToArray();
            Assert.That(cells, Is.Not.Empty);
            foreach (RaidInventorySlotView cell in cells)
            {
                var amount = (TMP_Text)Field(cell, "_amountText").objectReferenceValue;
                Assert.That(amount.enableAutoSizing, Is.False, cell.name + " autosizing shrinks the count inside its rectangle");
                Assert.That(amount.fontSize, Is.GreaterThanOrEqualTo(MinStackCountFontSize), cell.name);
                Vector2 preferred = amount.GetPreferredValues("× 999");
                Assert.That(amount.rectTransform.rect.width, Is.GreaterThanOrEqualTo(preferred.x), cell.name + " width");
                Assert.That(amount.rectTransform.rect.height, Is.GreaterThanOrEqualTo(preferred.y), cell.name + " height");
            }
        }

        [Test]
        public void ResolvedInventoryCellShowsStackCountButNoItemNameWhileTheTooltipCarriesTheName()
        {
            LootDefinition definition = Definition("potion-test", "Poción de prueba");
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(definition.LootId, 12), definition, null);
            RaidInventorySlotView cell = Instance(SlotPrefab).GetComponent<RaidInventorySlotView>();

            EquipmentTooltipPresentation? shown = null;
            cell.TooltipRequested += (tooltip, _) => shown = tooltip;
            cell.Present(in data);
            cell.OnPointerEnter(null);

            Assert.That(((TMP_Text)Field(cell, "_nameText").objectReferenceValue).text, Is.Empty);
            Assert.That(((TMP_Text)Field(cell, "_amountText").objectReferenceValue).text, Is.EqualTo("× 12"));
            Assert.That(shown.HasValue, Is.True, "hovering an occupied cell must request its tooltip");
            Assert.That(shown.Value.CanShow, Is.True);
            Assert.That(shown.Value.Title, Is.EqualTo("Poción de prueba"));
        }

        // User decision (2026-12-11): "los objetos que no son stackeables no deberían mostrar la cantidad".
        [Test]
        public void UnstackableItemCellShowsNoAmount_WhileAStackableOneShowsItsCountAlsoForOneUnit()
        {
            LootDefinition sword = Definition("sword-test", "Espada de prueba");
            LootDefinition potion = Definition("potion-test", "Poción de prueba");
            var stackable = new SerializedObject(potion);
            stackable.FindProperty("_stackMax").intValue = 20;
            stackable.ApplyModifiedPropertiesWithoutUndo();
            RaidInventorySlotView cell = Instance(SlotPrefab).GetComponent<RaidInventorySlotView>();
            var amount = (TMP_Text)Field(cell, "_amountText").objectReferenceValue;

            RaidInventorySlotData one = RaidInventorySlotData.Create(new LootEntry(potion.LootId, 1), potion, null);
            cell.Present(in one);
            Assert.That(amount.text, Is.EqualTo("× 1"));

            RaidInventorySlotData piece = RaidInventorySlotData.Create(new LootEntry(sword.LootId, 1), sword, null);
            cell.Present(in piece);
            Assert.That(amount.text, Is.Empty, "the cell must also drop the count the previous stack left");

            cell.PresentEquipmentSlot(EquipmentSlot.Helmet, in piece, false, true);
            Assert.That(amount.text, Is.Empty, "an equipped piece shows no count either");
        }

        // L8 + RaidInventoryUIArchitecture.md: an unresolved catalog definition shows no name on the cell and no tooltip.
        [Test]
        public void UnresolvedInventoryCellShowsNoNameAndNoTooltip()
        {
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(new LootId("unknown-id"), 1), null, null);
            RaidInventorySlotView cell = Instance(SlotPrefab).GetComponent<RaidInventorySlotView>();
            var requested = new List<EquipmentTooltipPresentation>();
            cell.TooltipRequested += (tooltip, _) => requested.Add(tooltip);

            cell.Present(in data);
            cell.OnPointerEnter(null);

            Assert.That(data.Tooltip.CanShow, Is.False);
            Assert.That(((TMP_Text)Field(cell, "_nameText").objectReferenceValue).text, Is.Empty);
            Assert.That(requested, Is.Empty, "an unresolved definition must not invent tooltip content");
        }

        [Test]
        public void EquipmentAndQuickSlotPresentationWriteNoNameText()
        {
            LootDefinition definition = Definition("sword-test", "Espada de prueba");
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(definition.LootId, 1), definition, null);
            RaidInventorySlotView cell = Instance(SlotPrefab).GetComponent<RaidInventorySlotView>();
            var label = (TMP_Text)Field(cell, "_nameText").objectReferenceValue;

            cell.PresentEquipmentSlot(EquipmentSlot.Helmet, in data, false, true);
            Assert.That(label.text, Is.Empty);

            cell.PresentQuickSlot(1, true, definition.LootId, null, definition.DisplayName, 2, true);
            Assert.That(label.text, Is.Empty);
        }

        private GameObject Instance(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            GameObject instance = Object.Instantiate(prefab);
            _owned.Add(instance);
            return instance;
        }

        private LootDefinition Definition(string id, string displayName)
        {
            var definition = ScriptableObject.CreateInstance<LootDefinition>();
            _owned.Add(definition);
            var so = new SerializedObject(definition);
            so.FindProperty("_id").stringValue = id;
            so.FindProperty("_displayName").stringValue = displayName;
            so.FindProperty("_category").enumValueIndex = (int)LootCategory.Consumable;
            so.ApplyModifiedPropertiesWithoutUndo();
            return definition;
        }

        /// <summary>Authored grid cells (not the equipment or quick slot views).</summary>
        private static IEnumerable<RaidInventorySlotView> GridCells(GameObject root) =>
            root.GetComponentsInChildren<RaidInventorySlotView>(true).Where(v => v.name.StartsWith("Slot"));

        private static RaidInventorySlotView[] QuickSlots(RaidInventoryView view)
        {
            var so = new SerializedObject(view);
            return new[] { "_quickSlot1View", "_quickSlot2View", "_quickSlot3View", "_quickSlot4View" }
                .Select(name => (RaidInventorySlotView)so.FindProperty(name).objectReferenceValue).ToArray();
        }

        private static SerializedProperty Field(Object target, string name)
        {
            SerializedProperty property = new SerializedObject(target).FindProperty(name);
            Assert.That(property, Is.Not.Null, name);
            return property;
        }

        private static Image Background(RaidInventorySlotView view) => (Image)Field(view, "_background").objectReferenceValue;

        private static readonly Vector2 Interior = new(0.5f, 0.5f);

        private Color Pixel(Sprite sprite, Vector2 normalized)
        {
            Rect rect = sprite.rect;
            return _atlasPixels.GetPixel(
                Mathf.RoundToInt(rect.x + rect.width * normalized.x), Mathf.RoundToInt(rect.y + rect.height * normalized.y));
        }

        /// <summary>The brightest pixel inside the sliced border band, i.e. the visible frame ring.</summary>
        private Color BrightestBorderPixel(Sprite sprite)
        {
            Rect rect = sprite.rect;
            int y = Mathf.RoundToInt(rect.y + rect.height / 2f);
            Color best = Color.black;
            for (int x = (int)rect.x; x < (int)rect.x + sprite.border.x; x++)
            {
                Color pixel = _atlasPixels.GetPixel(x, y);
                if (Luminance(pixel) > Luminance(best)) best = pixel;
            }

            return best;
        }

        private static Color Effective(Color pixel, Color tint) => new(pixel.r * tint.r, pixel.g * tint.g, pixel.b * tint.b, 1f);

        private static float Luminance(Color srgb)
        {
            Color linear = srgb.linear;
            return 0.2126f * linear.r + 0.7152f * linear.g + 0.0722f * linear.b;
        }

        private static float Contrast(Color a, Color b)
        {
            float la = Luminance(a), lb = Luminance(b);
            return (Mathf.Max(la, lb) + 0.05f) / (Mathf.Min(la, lb) + 0.05f);
        }
    }
}
#endif

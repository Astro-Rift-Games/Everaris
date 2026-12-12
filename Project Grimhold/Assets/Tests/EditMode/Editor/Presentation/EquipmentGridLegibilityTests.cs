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
    /// Equipment grid legibility shared by the Inventory tab, the Stash screen and the Attributes tab: empty cells read as
    /// frames against their panel, spacers draw nothing, labels are legible and the active weapon set is unmistakable.
    /// Layout parity between the Inventory and Attributes grids stays pinned by <c>EquipmentLayoutParityTests</c>.
    /// </summary>
    public sealed class EquipmentGridLegibilityTests
    {
        private const string Atlas = "Assets/Art/UI/Charcoal/grimhold-ui-charcoal.png";
        private const string EquipmentPanelPrefab = "Assets/Prefabs/UI/PlayerUI/EquipmentPanel.prefab";
        private const string AttributesPrefab = "Assets/Prefabs/TownAttributeAssignmentView.prefab";
        private const string StashPrefab = "Assets/Prefabs/UI/StashInventory.prefab";
        private const string InventoryScreenPrefab = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";

        // Same thresholds and method as InventorySlotLegibilityTests: the lowest contrasts at which both the frame ring and
        // the cell interior stay distinguishable from the panel at the 960x540 half-scale of the 1920x1080 reference.
        private const float MinFrameRingContrast = 2.5f;
        private const float MinCellWellContrast = 1.25f;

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

        [TestCase(EquipmentPanelPrefab, "EquipmentPanel")]
        [TestCase(StashPrefab, "EquipmentPanel")]
        [TestCase(AttributesPrefab, "EquipmentColumn")]
        public void EmptyEquipmentCellFrameContrastsWithTheHostPanel(string prefabPath, string panelName)
        {
            GameObject root = Instance(prefabPath);
            Image panel = root.GetComponentsInChildren<Image>(true).First(i => i.name.Replace("(Clone)", "") == panelName); // Instantiate renames the root to "<Name>(Clone)"
            Image cell = Cells(root).First().GetComponent<Image>();

            Color panelInterior = Effective(Pixel(panel.sprite), panel.color);
            Color cellInterior = Effective(Pixel(cell.sprite), cell.color);
            Color cellRing = Effective(BrightestBorderPixel(cell.sprite), cell.color);

            Assert.That(cell.sprite.name, Is.EqualTo("slot_empty"));
            Assert.That(Contrast(cellRing, panelInterior), Is.GreaterThanOrEqualTo(MinFrameRingContrast),
                $"{prefabPath}:{panelName} equipment frame ring vs panel '{panel.sprite.name}'");
            Assert.That(Contrast(cellInterior, panelInterior), Is.GreaterThanOrEqualTo(MinCellWellContrast),
                $"{prefabPath}:{panelName} equipment cell interior vs panel '{panel.sprite.name}'");
        }

        /// <summary>
        /// Spacers keep their place in the grid (EquipmentLayoutParityTests pins the order, spacers included) and carry no
        /// Graphic at all: there is nothing to draw, to tint or to raycast at any scale.
        /// </summary>
        [TestCase(EquipmentPanelPrefab)]
        [TestCase(AttributesPrefab)]
        public void SpacersDrawNothing(string prefabPath)
        {
            GameObject root = Instance(prefabPath);
            Transform[] spacers = root.GetComponentsInChildren<Transform>(true)
                .Where(t => t.name.StartsWith("Spacer") && t.parent != null && t.parent.name == "EquipmentGrid").ToArray();

            Assert.That(spacers, Is.Not.Empty);
            foreach (Transform spacer in spacers)
            {
                Assert.That(spacer.GetComponents<Graphic>().Where(g => g.enabled && g.color.a > 0f || g.raycastTarget), Is.Empty,
                    spacer.name + " must not render or intercept pointers");
                Assert.That(spacer.childCount, Is.Zero, spacer.name);
            }
        }

        // L8: equipment cells show the icon only. No slot name, state, item name or quantity is drawn on the cell.
        [TestCase(EquipmentPanelPrefab)]
        [TestCase(StashPrefab)]
        public void EquipmentCellsShowOnlyTheIcon(string prefabPath)
        {
            GameObject root = Instance(prefabPath);
            LootDefinition sword = Definition("sword-test", "Espada de prueba");
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(sword.LootId, 1), sword, null);
            RaidInventorySlotView[] views = Cells(root).Select(c => c.GetComponent<RaidInventorySlotView>()).ToArray();
            Assert.That(views, Has.Length.EqualTo(9));
            foreach (RaidInventorySlotView view in views)
            {
                var so = new SerializedObject(view);
                var label = (TMP_Text)so.FindProperty("_nameText").objectReferenceValue;
                Assert.That(label.gameObject.activeSelf, Is.False, view.name + " name label is hidden");
                Assert.That(so.FindProperty("_amountText").objectReferenceValue, Is.Null, view.name + " equipment cells carry no quantity");

                view.PresentEquipmentSlot(EquipmentSlot.Helmet, in data, true, true);
                Assert.That(label.text, Is.Empty, view.name + " occupied");
                view.PresentEquipmentSlot(EquipmentSlot.Helmet, default, false, true);
                Assert.That(label.text, Is.Empty, view.name + " empty");
                view.PresentEquipmentSlot(EquipmentSlot.WeaponSetAOffHand, in data, true, false, isBlocked: true);
                Assert.That(label.text, Is.Empty, view.name + " reserved");
            }
        }

        [Test]
        public void AttributesSheetCellsShowOnlyTheIcon()
        {
            GameObject root = Instance(AttributesPrefab);
            Transform[] cells = Cells(root).ToArray();
            Assert.That(cells, Has.Length.EqualTo(9));
            foreach (Transform cell in cells)
            {
                Assert.That(cell.Find("SlotLabel").gameObject.activeSelf, Is.False, cell.name + " slot name is hidden");
                Assert.That(cell.Find("ItemName").gameObject.activeSelf, Is.False, cell.name + " item name is hidden");
                Assert.That(cell.GetComponentsInChildren<TMP_Text>(false), Is.Empty, cell.name + " draws no text");
            }
        }

        [Test]
        public void EmptyEquipmentSlotTooltipNamesTheSlotAndItsState()
        {
            RaidInventorySlotView helmet = EquipmentCell(Instance(EquipmentPanelPrefab), "Helmet");
            RaidInventorySlotView setBOffHand = EquipmentCell(Instance(EquipmentPanelPrefab), "WeaponSetBOffHand");
            var requested = new List<EquipmentTooltipPresentation>();
            helmet.TooltipRequested += (tooltip, _) => requested.Add(tooltip);
            setBOffHand.TooltipRequested += (tooltip, _) => requested.Add(tooltip);

            helmet.PresentEquipmentSlot(EquipmentSlot.Helmet, default, false, true);
            helmet.OnPointerEnter(null);
            setBOffHand.PresentEquipmentSlot(EquipmentSlot.WeaponSetBOffHand, default, false, true, isInactiveSet: true);
            setBOffHand.OnPointerEnter(null);

            Assert.That(requested.Select(t => (t.Title, t.Body)), Is.EqualTo(new[]
            {
                ("Casco", "Vacío"),
                ("Set B / Mano secundaria", "Vacío")
            }));
        }

        [Test]
        public void ReservedOffHandTooltipSaysItIsReservedByTheTwoHandedItem()
        {
            RaidInventorySlotView offHand = EquipmentCell(Instance(EquipmentPanelPrefab), "WeaponSetAOffHand");
            LootDefinition greatsword = Definition("greatsword-test", "Mandoble de prueba");
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(greatsword.LootId, 1), greatsword, null);
            EquipmentTooltipPresentation? shown = null;
            offHand.TooltipRequested += (tooltip, _) => shown = tooltip;

            offHand.PresentEquipmentSlot(EquipmentSlot.WeaponSetAOffHand, in data, true, false, isBlocked: true);
            offHand.OnPointerEnter(null);

            Assert.That(shown.HasValue, Is.True, "the reserved off-hand must request a tooltip");
            Assert.That(shown.Value.Title, Is.EqualTo("Set A / Mano secundaria"));
            Assert.That(shown.Value.Body, Is.EqualTo("Reservado por el mismo equipamiento: Mandoble de prueba"));
        }

        [Test]
        public void EquippedItemTooltipIsTheNormalItemTooltip()
        {
            RaidInventorySlotView helmet = EquipmentCell(Instance(EquipmentPanelPrefab), "Helmet");
            LootDefinition item = Definition("helmet-test", "Casco de prueba");
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(item.LootId, 1), item, null);
            EquipmentTooltipPresentation? shown = null;
            helmet.TooltipRequested += (tooltip, _) => shown = tooltip;

            helmet.PresentEquipmentSlot(EquipmentSlot.Helmet, in data, false, true);
            helmet.OnPointerEnter(null);

            Assert.That(shown.HasValue && shown.Value.Title == "Casco de prueba", Is.True);
            Assert.That(shown.Value.Body, Is.EqualTo(data.Tooltip.Body));
        }

        [Test]
        public void ActiveWeaponSetUsesTheActiveSlotSpriteAndTheInactiveSetStaysEmptyAndDimmed()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            var view = root.GetComponent<RaidInventoryView>();
            var data = new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length];

            view.PresentEquipmentSlots(data, WeaponSetSlot.SetA, true);

            foreach (string active in new[] { "_weaponSetAMainHandView", "_weaponSetAOffHandView" })
                Assert.That(Background(view, active).sprite.name, Is.EqualTo("slot_active"), active);
            foreach (string inactive in new[] { "_weaponSetBMainHandView", "_weaponSetBOffHandView" })
            {
                Image background = Background(view, inactive);
                Assert.That(background.sprite.name, Is.EqualTo("slot_empty"), inactive);
                Assert.That(background.color.a, Is.LessThan(1f), inactive + " stays dimmed");
            }

            Assert.That(Background(view, "_helmetView").sprite.name, Is.EqualTo("slot_empty"), "armor cells never use the active frame");

            view.PresentEquipmentSlots(data, WeaponSetSlot.SetB, true);
            Assert.That(Background(view, "_weaponSetBMainHandView").sprite.name, Is.EqualTo("slot_active"));
            Assert.That(Background(view, "_weaponSetAMainHandView").sprite.name, Is.EqualTo("slot_empty"));

            view.PresentEquipmentSlots(data, WeaponSetSlot.None, true);
            Assert.That(Background(view, "_weaponSetAMainHandView").sprite.name, Is.EqualTo("slot_empty"));
            Assert.That(Background(view, "_weaponSetBMainHandView").sprite.name, Is.EqualTo("slot_empty"));
        }

        [Test]
        public void ReservedOffHandKeepsItsReservedFrameInsideTheActiveSet()
        {
            GameObject root = Instance(InventoryScreenPrefab);
            var view = root.GetComponent<RaidInventoryView>();
            var data = new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length];

            view.PresentEquipmentSlots(data, WeaponSetSlot.SetA, true, setAOffHandBlocked: true);

            Assert.That(Background(view, "_weaponSetAOffHandView").sprite.name, Is.EqualTo("slot_reserved"));
            Assert.That(Background(view, "_weaponSetAMainHandView").sprite.name, Is.EqualTo("slot_active"));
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

        private static RaidInventorySlotView EquipmentCell(GameObject root, string cellName) =>
            Cells(root).Single(c => c.name == cellName).GetComponent<RaidInventorySlotView>();

        /// <summary>
        /// The nine slot cells of the equipment grid, in grid order (spacers excluded). The necklace cell is narrower than its grid
        /// cell, so it sits inside a bare grid-driven wrapper that carries no Graphic: the cell itself is the wrapper's child.
        /// </summary>
        private static IEnumerable<Transform> Cells(GameObject root)
        {
            Transform grid = root.GetComponentsInChildren<GridLayoutGroup>(true).First(g => g.name == "EquipmentGrid").transform;
            return grid.Cast<Transform>().Where(t => !t.name.StartsWith("Spacer"))
                .Select(t => t.GetComponent<Graphic>() != null ? t : t.GetChild(0));
        }

        private static Image Background(RaidInventoryView view, string viewField)
        {
            var slot = (RaidInventorySlotView)new SerializedObject(view).FindProperty(viewField).objectReferenceValue;
            Assert.That(slot, Is.Not.Null, viewField);
            return (Image)new SerializedObject(slot).FindProperty("_background").objectReferenceValue;
        }

        private Color Pixel(Sprite sprite)
        {
            Rect rect = sprite.rect;
            return _atlasPixels.GetPixel(Mathf.RoundToInt(rect.center.x), Mathf.RoundToInt(rect.center.y));
        }

        /// <summary>The brightest pixel inside the sliced border band, i.e. the visible frame ring.</summary>
        private Color BrightestBorderPixel(Sprite sprite)
        {
            Rect rect = sprite.rect;
            int y = Mathf.RoundToInt(rect.center.y);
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

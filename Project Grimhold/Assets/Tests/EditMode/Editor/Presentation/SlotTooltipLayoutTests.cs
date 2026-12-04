#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Slot tooltip layout (inventory polish U5): the tooltip authored in the Inventory and Stash screens sizes to its
    /// content, wraps at a capped width, uses the UI pixel font at integer sizes, stays non-interactive and never covers
    /// the cell it describes. Every case goes through the public <see cref="EquipmentTooltipView.Show"/> path.
    /// </summary>
    public sealed class SlotTooltipLayoutTests
    {
        private const string InventoryScreenPrefab = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";
        private const string StashPrefab = "Assets/Prefabs/UI/StashInventory.prefab";
        private const string Atlas = "Assets/Art/UI/Charcoal/grimhold-ui-charcoal.png";

        // The tooltip used to be a fixed 280 x 210 box whatever it said.
        private static readonly Vector2 OldFixedSize = new(280f, 210f);

        // Alagard is authored at 16 (UiDesignSystemArchitecture.md, Title and Label roles); its integer multiples keep the pixel grid.
        private const float MinTitleFontSize = 16f;
        private const float MinBodyFontSize = 12f;
        private const float Epsilon = 0.51f;

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in _owned) if (item != null) Object.DestroyImmediate(item);
            _owned.Clear();
        }

        private static EquipmentTooltipPresentation Short() =>
            new(EquipmentTooltipPresentationStatus.NoEquipmentStatistics, "Casco", "Vacío");

        private static EquipmentTooltipPresentation Long() =>
            new(EquipmentTooltipPresentationStatus.FunctionalStatistics, "Espada corta de prueba",
                "Daño físico: 30 - 34\nEscalado: Fuerza 1,2 / Destreza 0,8\nDaño efectivo: 41\n" +
                "Gemas: Rubí menor, Zafiro menor\nPeso: 4\nRequiere: Nivel 3");

        private static EquipmentTooltipPresentation Wrapping() =>
            new(EquipmentTooltipPresentationStatus.NoEquipmentStatistics, "Set A / Mano secundaria",
                "Reservado por el mismo equipamiento: Mandoble de prueba con un nombre extraordinariamente largo " +
                "que obliga al texto a repartirse en varias líneas");

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void ShortTooltipIsSmallerThanLongTooltipAndTheOldFixedSize(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab, new Vector2(1580f, 880f));
            RectTransform anchor = Anchor(canvas, new Vector2(-600f, 100f), new Vector2(96f, 96f));

            Assert.That(view.Show(Short(), anchor), Is.True);
            Vector2 shortSize = Root(view).rect.size;
            Assert.That(view.Show(Long(), anchor), Is.True);
            Vector2 longSize = Root(view).rect.size;

            Assert.That(shortSize.x, Is.LessThan(longSize.x), "a short tooltip is narrower than a long one");
            Assert.That(shortSize.y, Is.LessThan(longSize.y), "a short tooltip is shorter than a long one");
            Assert.That(shortSize.x, Is.LessThan(OldFixedSize.x), "no wider than the old fixed box");
            Assert.That(shortSize.y, Is.LessThan(OldFixedSize.y), "no taller than the old fixed box");
        }

        [TestCase(InventoryScreenPrefab, "short")]
        [TestCase(InventoryScreenPrefab, "long")]
        [TestCase(InventoryScreenPrefab, "wrapping")]
        [TestCase(StashPrefab, "short")]
        [TestCase(StashPrefab, "long")]
        [TestCase(StashPrefab, "wrapping")]
        public void TextFitsItsRectWithNoOverflowAndNoLargeEmptyArea(string prefab, string kind)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab, new Vector2(1580f, 880f));
            RectTransform anchor = Anchor(canvas, new Vector2(-600f, 100f), new Vector2(96f, 96f));

            Assert.That(view.Show(Presentation(kind), anchor), Is.True);

            TMP_Text text = view.ContentText;
            Rect rect = text.rectTransform.rect;
            Vector2 preferred = text.GetPreferredValues(text.text, rect.width, 0f);
            Assert.That(preferred.y, Is.LessThanOrEqualTo(rect.height + Epsilon), "text taller than its rect");
            Assert.That(preferred.x, Is.LessThanOrEqualTo(rect.width + Epsilon), "a line wider than its rect");
            Assert.That(rect.height - preferred.y, Is.LessThanOrEqualTo(4f), "no empty band below the text");
            Assert.That(rect.width - preferred.x, Is.LessThanOrEqualTo(72f), "no empty band beside the text");
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void WidthIsCappedAndLongTextWrapsInsteadOfWideningTheBox(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab, new Vector2(1580f, 880f));
            RectTransform anchor = Anchor(canvas, new Vector2(-600f, 100f), new Vector2(96f, 96f));
            SerializedProperty cap = new SerializedObject(view).FindProperty("_maxWidth");
            Assert.That(cap, Is.Not.Null, "the tooltip authors its width cap");
            Assert.That(cap.floatValue, Is.InRange(200f, 480f), "a cap that keeps the tooltip a tooltip");

            view.Show(Wrapping(), anchor);
            RectTransform root = Root(view);
            float singleLine = view.ContentText.GetPreferredValues(Wrapping().Body, 100000f, 0f).y;

            Assert.That(root.rect.width, Is.LessThanOrEqualTo(cap.floatValue + Epsilon));
            Assert.That(root.rect.width, Is.GreaterThan(cap.floatValue - 48f), "a wrapping tooltip uses the cap");
            Assert.That(view.ContentText.rectTransform.rect.height, Is.GreaterThan(singleLine * 1.5f), "the body wraps onto several lines");
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void UsesAlagardAtIntegerSizesWithoutAutoSizing(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab, new Vector2(1580f, 880f));
            RectTransform anchor = Anchor(canvas, new Vector2(-600f, 100f), new Vector2(96f, 96f));

            view.Show(Long(), anchor);
            TMP_Text text = view.ContentText;

            Assert.That(text.font.name, Is.EqualTo("alagard SDF"));
            Assert.That(text.enableAutoSizing, Is.False, "auto-sizing would scale the pixel font off its grid");
            Assert.That(text.fontSize, Is.EqualTo(Mathf.Round(text.fontSize)), "integer font size");
            Assert.That(text.fontSize, Is.GreaterThanOrEqualTo(MinTitleFontSize), "title size");
            Assert.That(text.fontSize, Is.GreaterThanOrEqualTo(MinBodyFontSize), "body size");
            Assert.That(text.text, Does.Not.Contain("<size"), "no markup that shrinks the body or title off the grid");
            Assert.That(text.text, Does.Not.Contain("<b>"), "pixel fonts have no faux-bold");
            Assert.That(text.text, Does.Contain("Espada corta de prueba").And.Contain("Daño efectivo: 41"));
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void TooltipIsNeverInteractiveAndUsesTheDarkCharcoalPanel(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab, new Vector2(1580f, 880f));
            RectTransform anchor = Anchor(canvas, new Vector2(-600f, 100f), new Vector2(96f, 96f));

            view.Show(Short(), anchor);
            RectTransform root = Root(view);

            foreach (Graphic graphic in root.GetComponentsInChildren<Graphic>(true))
            {
                Assert.That(graphic.raycastTarget, Is.False, graphic.name);
            }

            Assert.That(root.GetComponentsInChildren<Selectable>(true), Is.Empty);
            var frame = root.GetComponent<Image>();
            Assert.That(frame, Is.Not.Null);
            Assert.That(AssetDatabase.GetAssetPath(frame.sprite), Is.EqualTo(Atlas));
            Assert.That(frame.sprite.name, Is.EqualTo("panel_main"), "darkest Charcoal interior with a thin edge");
            Assert.That(frame.type, Is.EqualTo(Image.Type.Sliced));
        }

        [TestCase(InventoryScreenPrefab, "short", -700f, 0f, 1580f, 880f)]
        [TestCase(InventoryScreenPrefab, "long", 0f, 0f, 1580f, 880f)]
        [TestCase(InventoryScreenPrefab, "long", 690f, 380f, 1580f, 880f)]
        [TestCase(InventoryScreenPrefab, "long", 0f, 0f, 520f, 500f)]
        [TestCase(InventoryScreenPrefab, "wrapping", 0f, 0f, 520f, 500f)]
        [TestCase(StashPrefab, "long", 0f, 0f, 520f, 500f)]
        [TestCase(StashPrefab, "long", -700f, -400f, 1580f, 880f)]
        public void TooltipStaysInsideTheCanvasAndNeverCoversItsCell(
            string prefab, string kind, float x, float y, float canvasWidth, float canvasHeight)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab, new Vector2(canvasWidth, canvasHeight));
            RectTransform anchor = Anchor(canvas, new Vector2(x, y), new Vector2(96f, 60f));

            Assert.That(view.Show(Presentation(kind), anchor), Is.True);

            Rect tooltip = RectIn(canvas, Root(view));
            Rect cell = RectIn(canvas, anchor);
            Rect bounds = canvas.rect;
            Assert.That(tooltip.Overlaps(cell), Is.False, $"tooltip {tooltip} covers its cell {cell}");
            Assert.That(tooltip.xMin, Is.GreaterThanOrEqualTo(bounds.xMin - Epsilon));
            Assert.That(tooltip.xMax, Is.LessThanOrEqualTo(bounds.xMax + Epsilon));
            Assert.That(tooltip.yMin, Is.GreaterThanOrEqualTo(bounds.yMin - Epsilon));
            Assert.That(tooltip.yMax, Is.LessThanOrEqualTo(bounds.yMax + Epsilon));
        }

        /// <summary>
        /// Hosts that did not opt in (no <c>_maxWidth</c>: Merchant upgrade, Raid preparation inspection) keep the legacy
        /// rule: right side, flipped left when it leaves the canvas, then clamped, even where that covers the cell.
        /// </summary>
        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void TooltipWithoutMaxWidthKeepsTheLegacyFixedSizeAndPosition(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab, new Vector2(520f, 500f));
            var serialized = new SerializedObject(view);
            serialized.FindProperty("_maxWidth").floatValue = 0f;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            RectTransform anchor = Anchor(canvas, Vector2.zero, new Vector2(96f, 60f));

            Assert.That(view.Show(Short(), anchor), Is.True);

            Rect tooltip = RectIn(canvas, Root(view));
            Assert.That(tooltip.size, Is.EqualTo(OldFixedSize), "no fit: the authored fixed size");
            Assert.That(view.ContentText.text, Does.Contain("<b>Casco</b>"), "legacy bold title");
            // Right edge 336 > canvas 260: flipped left to centre -196, then clamped to -120 (the legacy outcome).
            Assert.That(tooltip.center.x, Is.EqualTo(-120f).Within(Epsilon));
            Assert.That(tooltip.center.y, Is.EqualTo(0f).Within(Epsilon));
            Assert.That(tooltip.Overlaps(RectIn(canvas, anchor)), Is.True, "legacy placement is unchanged, overlap included");
        }

        private static EquipmentTooltipPresentation Presentation(string kind) => kind switch
        {
            "short" => Short(),
            "long" => Long(),
            _ => Wrapping()
        };

        private static RectTransform Root(EquipmentTooltipView view) =>
            (RectTransform)new SerializedObject(view).FindProperty("_tooltipRoot").objectReferenceValue;

        private (EquipmentTooltipView View, RectTransform Canvas) Tooltip(string path, Vector2 canvasSize)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            GameObject instance = Object.Instantiate(prefab);
            _owned.Add(instance);
            var view = instance.GetComponentInChildren<EquipmentTooltipView>(true);
            Assert.That(view, Is.Not.Null, path);
            var canvas = (RectTransform)new SerializedObject(view).FindProperty("_canvasRoot").objectReferenceValue;
            canvas.anchorMin = canvas.anchorMax = canvas.pivot = new Vector2(0.5f, 0.5f);
            canvas.anchoredPosition = Vector2.zero;
            canvas.sizeDelta = canvasSize;
            return (view, canvas);
        }

        private RectTransform Anchor(RectTransform canvas, Vector2 position, Vector2 size)
        {
            var anchor = new GameObject("Anchor", typeof(RectTransform)).GetComponent<RectTransform>();
            anchor.SetParent(canvas, false);
            anchor.anchorMin = anchor.anchorMax = anchor.pivot = new Vector2(0.5f, 0.5f);
            anchor.anchoredPosition = position;
            anchor.sizeDelta = size;
            _owned.Add(anchor.gameObject);
            return anchor;
        }

        private static Rect RectIn(RectTransform canvas, RectTransform target)
        {
            var corners = new Vector3[4];
            target.GetWorldCorners(corners);
            Vector3 min = canvas.InverseTransformPoint(corners[0]);
            Vector3 max = canvas.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
    }
}
#endif

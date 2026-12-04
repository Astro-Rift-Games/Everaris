#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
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
    /// Item icons keep one pixel density per slot type (S7, L11): every source pixel of every item sprite maps to the same
    /// whole number of canvas units, so a 8x8 bone and a 11x27 sword are drawn at the same scale instead of both being
    /// stretched until their longest side fills a fixed rect. The factor is the largest integer at which the tallest and
    /// widest real icon still fits the cell and stays clear of the stack count (UiScalingArchitecture.md "Mixed density").
    /// The icons come from the real LootDefinition assets; nothing is mocked.
    /// </summary>
    public sealed class SlotIconPixelDensityTests
    {
        private const string PlayerPanel = "Assets/Prefabs/UI/PlayerUI/PlayerInventoryPanel.prefab";
        private const string ContainerPanel = "Assets/Prefabs/UI/PlayerUI/ContainerLootPanel.prefab";
        private const string EquipmentPanel = "Assets/Prefabs/UI/PlayerUI/EquipmentPanel.prefab";
        private const string InventoryScreen = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";
        private const string Stash = "Assets/Prefabs/UI/StashInventory.prefab";
        private const string Attributes = "Assets/Prefabs/TownAttributeAssignmentView.prefab";

        // Thickness of the slot frame (dark edge, lip, dark edge of slot_empty): an icon must not be drawn over it.
        private const float FrameInset = 3f;

        public static readonly string[] SlotKinds =
        {
            "PersonalGrid", "ContainerGrid", "StashPersonalGrid", "StashGrid", "QuickSlot",
            "InventoryEquipment", "StashEquipment", "AttributesEquipment"
        };

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in _owned) if (item != null) Object.DestroyImmediate(item);
            _owned.Clear();
        }

        [TestCaseSource(nameof(SlotKinds))]
        public void EverySourcePixelMapsToTheSameWholeNumberOfCanvasUnitsForEveryItem(string kind)
        {
            LootDefinition[] pair = { Smallest(), Tallest() };
            Assert.That(pair[0].Icon.rect.size, Is.Not.EqualTo(pair[1].Icon.rect.size),
                "the probe needs two sprites of different native size");

            foreach (Slot slot in Slots(kind))
            {
                var scales = new List<float>();
                foreach (LootDefinition definition in pair)
                {
                    slot.PresentItem(definition);
                    Vector2 native = definition.Icon.rect.size;
                    Vector2 rendered = slot.Icon.rectTransform.rect.size;
                    Assert.That(slot.Icon.sprite, Is.SameAs(definition.Icon), $"{kind}:{slot.Name} shows the item sprite");
                    Assert.That(rendered.x / native.x, Is.EqualTo(rendered.y / native.y).Within(1e-4f),
                        $"{kind}:{slot.Name} {definition.name} is not stretched");
                    scales.Add(rendered.x / native.x);
                }

                Assert.That(scales[0], Is.EqualTo(scales[1]).Within(1e-4f),
                    $"{kind}:{slot.Name} {pair[0].name} and {pair[1].name} share one pixel density");
                Assert.That(scales[0], Is.GreaterThanOrEqualTo(1f), $"{kind}:{slot.Name}");
                Assert.That(scales[0] % 1f, Is.EqualTo(0f).Within(1e-4f), $"{kind}:{slot.Name} density is an integer");
                Assert.That(scales[0], Is.EqualTo(slot.SerializedScale),
                    $"{kind}:{slot.Name} density comes from the serialized _iconPixelScale of the prefab");
            }
        }

        // Equipment category placeholders and the reserved off-hand glyph follow the same rule as item icons.
        [TestCase("InventoryEquipment")]
        [TestCase("StashEquipment")]
        [TestCase("AttributesEquipment")]
        public void EquipmentPlaceholdersUseTheSamePixelDensityAsItems(string kind)
        {
            foreach (Slot slot in Slots(kind))
            {
                slot.PresentItem(Tallest());
                float itemScale = slot.Icon.rectTransform.rect.size.x / slot.Icon.sprite.rect.size.x;

                slot.PresentEmpty();
                Assert.That(slot.Icon.enabled, Is.True, $"{kind}:{slot.Name} placeholder is shown");
                Vector2 native = slot.Icon.sprite.rect.size;
                Assert.That(slot.Icon.rectTransform.rect.size.x / native.x, Is.EqualTo(itemScale).Within(1e-4f), $"{kind}:{slot.Name} placeholder width");
                Assert.That(slot.Icon.rectTransform.rect.size.y / native.y, Is.EqualTo(itemScale).Within(1e-4f), $"{kind}:{slot.Name} placeholder height");

                if (slot.PresentReserved == null) continue;
                slot.PresentReserved(Smallest());
                native = slot.Icon.sprite.rect.size;
                Assert.That(slot.Icon.rectTransform.rect.size.x / native.x, Is.EqualTo(itemScale).Within(1e-4f), $"{kind}:{slot.Name} reserved width");
                Assert.That(slot.Icon.rectTransform.rect.size.y / native.y, Is.EqualTo(itemScale).Within(1e-4f), $"{kind}:{slot.Name} reserved height");
            }
        }

        // L8 / AC3: the cell never draws the stack count over the icon, whatever the item is.
        [TestCaseSource(nameof(SlotKinds))]
        public void EveryRealIconFitsInsideTheCellAndClearOfTheStackCount(string kind)
        {
            LootDefinition[] all = IconDefinitions();
            foreach (Slot slot in Slots(kind))
            {
                slot.PresentItem(all[0]);
                float scale = slot.Icon.rectTransform.rect.size.x / all[0].Icon.rect.width;
                Rect inner = new Rect(FrameInset, FrameInset, slot.CellSize.x - 2 * FrameInset, slot.CellSize.y - 2 * FrameInset);
                Vector2 center = Local(slot.Icon, slot.CellSize).center;

                foreach (LootDefinition definition in all)
                {
                    Rect box = Box(center, definition.Icon.rect.size * scale);
                    Assert.That(Contains(inner, box), Is.True,
                        $"{kind}:{slot.Name} {definition.name} {box} leaves the cell interior {inner}");
                    if (slot.Count != null)
                        Assert.That(box.Overlaps(Local(slot.Count, slot.CellSize)), Is.False,
                            $"{kind}:{slot.Name} {definition.name} {box} overlaps the stack count {Local(slot.Count, slot.CellSize)}");
                }
            }
        }

        // The factor is the largest integer that satisfies the rule above: one more would push the tallest icon out.
        [TestCaseSource(nameof(SlotKinds))]
        public void NoLargerWholeFactorWouldFitTheLargestIcon(string kind)
        {
            LootDefinition tallest = Tallest();
            foreach (Slot slot in Slots(kind))
            {
                slot.PresentItem(tallest);
                float scale = slot.Icon.rectTransform.rect.size.x / tallest.Icon.rect.width;
                Rect inner = new Rect(FrameInset, FrameInset, slot.CellSize.x - 2 * FrameInset, slot.CellSize.y - 2 * FrameInset);
                Vector2 center = Local(slot.Icon, slot.CellSize).center;

                Rect larger = Box(center, tallest.Icon.rect.size * (scale + 1f));
                bool fits = Contains(inner, larger) &&
                    (slot.Count == null || !larger.Overlaps(Local(slot.Count, slot.CellSize)));
                Assert.That(fits, Is.False, $"{kind}:{slot.Name} would also fit the tallest icon at x{scale + 1f}");
            }
        }

        // Point anchors keep the icon from being stretched by its parent, whatever style the category swap applies.
        [TestCaseSource(nameof(SlotKinds))]
        public void IconsAreAnchoredToAPointAndPreserveTheirAspect(string kind)
        {
            foreach (Slot slot in Slots(kind))
            {
                slot.PresentItem(Tallest());
                Assert.That(slot.Icon.rectTransform.anchorMin, Is.EqualTo(slot.Icon.rectTransform.anchorMax), $"{kind}:{slot.Name}");
                Assert.That(slot.Icon.preserveAspect, Is.True, $"{kind}:{slot.Name}");
                slot.PresentEmpty();
                Assert.That(slot.Icon.rectTransform.anchorMin, Is.EqualTo(slot.Icon.rectTransform.anchorMax), $"{kind}:{slot.Name} empty");
            }
        }

        private LootDefinition[] IconDefinitions() => AssetDatabase.FindAssets("t:LootDefinition")
            .Select(guid => AssetDatabase.LoadAssetAtPath<LootDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
            .Where(d => d != null && d.Icon != null)
            .OrderBy(d => d.name, StringComparer.Ordinal)
            .ToArray();

        private LootDefinition Smallest() => IconDefinitions().OrderBy(d => d.Icon.rect.width * d.Icon.rect.height).First();

        private LootDefinition Tallest() => IconDefinitions()
            .OrderByDescending(d => d.Icon.rect.height).ThenByDescending(d => d.Icon.rect.width).First();

        private IEnumerable<Slot> Slots(string kind)
        {
            switch (kind)
            {
                case "PersonalGrid": return Views(PlayerPanel, v => true).Select(GridCell);
                case "ContainerGrid": return Views(ContainerPanel, v => true).Select(GridCell);
                case "StashPersonalGrid": return Views(Stash, v => v.transform.parent.name == "InventoryGrid").Select(GridCell);
                case "StashGrid": return Views(Stash, v => v.transform.parent.name == "StashSlotsGrid").Select(GridCell);
                case "QuickSlot": return Views(InventoryScreen, v => v.name.StartsWith("QuickSlot")).Select(QuickCell);
                case "InventoryEquipment": return Views(EquipmentPanel, v => true).Select(EquipmentCell);
                case "StashEquipment": return Views(Stash, v => v.transform.parent.name == "EquipmentGrid").Select(EquipmentCell);
                case "AttributesEquipment": return AttributesSlots();
                default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }
        }

        private RaidInventorySlotView[] Views(string prefabPath, Func<RaidInventorySlotView, bool> filter)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, prefabPath);
            GameObject instance = Object.Instantiate(prefab);
            _owned.Add(instance);
            RaidInventorySlotView[] views = instance.GetComponentsInChildren<RaidInventorySlotView>(true).Where(filter).ToArray();
            Assert.That(views, Is.Not.Empty, prefabPath);
            return views;
        }

        private static Slot GridCell(RaidInventorySlotView view) => new(view)
        {
            Presenter = d => view.Present(RaidInventorySlotData.Create(new LootEntry(d.LootId, 1), d, null)),
            Empty = view.Clear
        };

        private static Slot QuickCell(RaidInventorySlotView view) => new(view)
        {
            Presenter = d => view.PresentQuickSlot(0, true, d.LootId, d.Icon, d.DisplayName, 3, true),
            Empty = () => view.PresentQuickSlot(0, false, default, null, null, 0, false)
        };

        private static Slot EquipmentCell(RaidInventorySlotView view)
        {
            EquipmentSlot equipment = Enum.Parse<EquipmentSlot>(view.name);
            return new Slot(view)
            {
                Presenter = d =>
                {
                    RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(d.LootId, 1), d, null);
                    view.PresentEquipmentSlot(equipment, in data, false, true);
                },
                Empty = () => view.PresentEquipmentSlot(equipment, default, false, true),
                PresentReserved = d =>
                {
                    RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(d.LootId, 1), d, null);
                    view.PresentEquipmentSlot(equipment, in data, false, false, isBlocked: true);
                }
            };
        }

        private IEnumerable<Slot> AttributesSlots()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Attributes);
            Assert.That(prefab, Is.Not.Null, Attributes);
            GameObject instance = Object.Instantiate(prefab);
            _owned.Add(instance);
            TownEquipmentSlotView[] views = instance.GetComponentsInChildren<TownEquipmentSlotView>(true);
            Assert.That(views, Has.Length.EqualTo(8));
            return views.Select(view => new Slot(view)
            {
                Presenter = d => view.Present((TownEquipmentSlotEntry)Activator.CreateInstance(
                    typeof(TownEquipmentSlotEntry),
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                    null, new object[] { view.Slot, d.LootId, d.DisplayName, d.Icon }, null)),
                Empty = view.PresentEmpty
            });
        }

        private static Rect Box(Vector2 center, Vector2 size) => new(center - size / 2f, size);

        private static bool Contains(Rect outer, Rect inner) =>
            inner.xMin >= outer.xMin && inner.yMin >= outer.yMin && inner.xMax <= outer.xMax && inner.yMax <= outer.yMax;

        /// <summary>The rect of a point-anchored child in the bottom-left origin space of its cell.</summary>
        private static Rect Local(RectTransform rect, Vector2 cell)
        {
            Assert.That(rect.anchorMin, Is.EqualTo(rect.anchorMax), rect.name + " must be anchored to a point");
            Vector2 anchor = new(rect.anchorMin.x * cell.x, rect.anchorMin.y * cell.y);
            Vector2 size = rect.sizeDelta;
            return new Rect(anchor + rect.anchoredPosition - Vector2.Scale(rect.pivot, size), size);
        }

        private static Rect Local(Graphic graphic, Vector2 cell) => Local(graphic.rectTransform, cell);

        /// <summary>One slot cell with the public presentation path that fills it.</summary>
        private sealed class Slot
        {
            private readonly Component _view;

            public Slot(Component view) => _view = view;

            public Action<LootDefinition> Presenter;
            public Action Empty;
            public Action<LootDefinition> PresentReserved;

            public string Name => _view.name;
            public Image Icon => (Image)new SerializedObject(_view).FindProperty("_icon").objectReferenceValue;
            public RectTransform Count =>
                (new SerializedObject(_view).FindProperty("_amountText")?.objectReferenceValue as TMP_Text)?.rectTransform;

            public int SerializedScale
            {
                get
                {
                    SerializedProperty property = new SerializedObject(_view).FindProperty("_iconPixelScale");
                    Assert.That(property, Is.Not.Null, _view.GetType().Name + " must serialize _iconPixelScale");
                    return property.intValue;
                }
            }

            public Vector2 CellSize
            {
                get
                {
                    var cell = (RectTransform)_view.transform;
                    return cell.parent != null && cell.parent.TryGetComponent(out GridLayoutGroup grid) ? grid.cellSize : cell.sizeDelta;
                }
            }

            public void PresentItem(LootDefinition definition) => Presenter(definition);

            public void PresentEmpty() => Empty();
        }
    }
}
#endif

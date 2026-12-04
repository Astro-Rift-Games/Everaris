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
    /// Item icons are shown inside a 64x64 box centred in the cell's icon area (S11, L23 and L24; it supersedes the uniform
    /// density of S7). Each sprite is drawn at its own largest whole factor k = max(1, floor(min(64 / w, 64 / h))) of its
    /// native pixel size, so it fits the box without being stretched: the pixels stay square and crisp, and items of
    /// different art size end up at different pixel sizes on purpose. The icons come from the real LootDefinition assets;
    /// nothing is mocked.
    /// </summary>
    public sealed class SlotIconBoxSizingTests
    {
        private const int Box = 64;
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

        // The rule itself, restated independently of the production helper.
        private static int ExpectedFactor(Vector2 native) =>
            Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(Box / native.x, Box / native.y)));

        [TestCaseSource(nameof(SlotKinds))]
        public void EveryRealIconIsDrawnAtItsOwnLargestWholeFactorThatFitsTheBox(string kind)
        {
            LootDefinition[] all = IconDefinitions();
            LootDefinition[] probes =
            {
                Smallest(), Tallest(), Widest(), all.First(d => d.Icon.rect.size == new Vector2(16, 16))
            };
            Assert.That(all, Has.Length.GreaterThan(100), "the real icon set is loaded");

            int cell = 0;
            foreach (Slot slot in Slots(kind))
            {
                // Every definition on the first cell of the kind, the extreme sprites on every other cell.
                foreach (LootDefinition definition in cell++ == 0 ? all : probes)
                {
                    slot.PresentItem(definition);
                    Vector2 native = definition.Icon.rect.size;
                    int expected = ExpectedFactor(native);
                    string at = $"{kind}:{slot.Name} {definition.name} {native}";
                    Assert.That(slot.Icon.sprite, Is.SameAs(definition.Icon), at + " shows the item sprite");
                    Assert.That(slot.IconRect.rect.size, Is.EqualTo(native * expected), at + $" is drawn at x{expected}, never stretched");
                    Assert.That(expected, Is.GreaterThanOrEqualTo(1), at);
                    Assert.That(slot.SerializedBoxSize, Is.EqualTo(Box), at + " box size comes from the serialized _iconBoxSize");
                }
            }
        }

        [Test]
        public void TheRuleReproducesTheExamplesOfTheUser()
        {
            Assert.That(ExpectedFactor(new Vector2(8, 8)), Is.EqualTo(8), "coins 8x8 fills the box at x8");
            Assert.That(ExpectedFactor(new Vector2(11, 27)), Is.EqualTo(2), "sword 11x27 at x2 is 22x54");
            Assert.That(ExpectedFactor(new Vector2(6, 6)), Is.EqualTo(10), "gloves 6x6 at x10 is 60x60");
            Assert.That(ExpectedFactor(new Vector2(17, 33)), Is.EqualTo(1), "hammer 17x33 stays at x1");
            Assert.That(ExpectedFactor(new Vector2(16, 16)), Is.EqualTo(4), "a 16x16 icon fills the box at x4");
        }

        [TestCaseSource(nameof(SlotKinds))]
        public void TheIconFitsTheBoxAndOneMoreFactorWouldNot(string kind)
        {
            Slot slot = Slots(kind).First();
            foreach (LootDefinition definition in IconDefinitions())
            {
                slot.PresentItem(definition);
                Vector2 native = definition.Icon.rect.size;
                Vector2 rendered = slot.IconRect.rect.size;
                int k = Mathf.RoundToInt(rendered.x / native.x);
                string at = $"{kind}:{slot.Name} {definition.name}";
                Assert.That(rendered.x, Is.LessThanOrEqualTo(Box), at + " width");
                Assert.That(rendered.y, Is.LessThanOrEqualTo(Box), at + " height");
                Assert.That(native.x * (k + 1) > Box || native.y * (k + 1) > Box, Is.True, at + $" x{k + 1} would also fit the box");
            }
        }

        // AC3: the 64x64 box, wherever the icon sits, stays inside the cell interior and clear of the stack count.
        [TestCaseSource(nameof(SlotKinds))]
        public void TheBoxIsCentredInsideTheCellAndClearOfTheFrameAndTheStackCount(string kind)
        {
            foreach (Slot slot in Slots(kind))
            {
                Rect inner = new Rect(FrameInset, FrameInset, slot.CellSize.x - 2 * FrameInset, slot.CellSize.y - 2 * FrameInset);
                Vector2? centre = null;
                foreach (LootDefinition definition in new[] { Smallest(), Tallest(), Widest() })
                {
                    slot.PresentItem(definition);
                    Rect icon = Local(slot.IconRect, slot.CellSize);
                    centre ??= icon.center;
                    Assert.That(icon.center, Is.EqualTo(centre.Value), $"{kind}:{slot.Name} {definition.name} is centred on the box");
                }

                Rect box = new Rect(centre.Value - Vector2.one * (Box / 2f), Vector2.one * Box);
                bool inside = box.xMin >= inner.xMin && box.yMin >= inner.yMin && box.xMax <= inner.xMax && box.yMax <= inner.yMax;
                Assert.That(inside, Is.True, $"{kind}:{slot.Name} box {box} leaves the cell interior {inner}");
                if (slot.Count != null)
                    Assert.That(box.Overlaps(Local(slot.Count, slot.CellSize)), Is.False,
                        $"{kind}:{slot.Name} box {box} overlaps the stack count {Local(slot.Count, slot.CellSize)}");
            }
        }

        // AC2: equipment category placeholders and the reserved off-hand glyph follow the same box rule as item icons.
        [TestCase("InventoryEquipment")]
        [TestCase("StashEquipment")]
        [TestCase("AttributesEquipment")]
        public void EquipmentPlaceholdersAndTheReservedGlyphFollowTheBoxRule(string kind)
        {
            foreach (Slot slot in Slots(kind))
            {
                slot.PresentEmpty();
                Assert.That(slot.Icon.enabled, Is.True, $"{kind}:{slot.Name} placeholder is shown");
                Vector2 native = slot.Icon.sprite.rect.size;
                Assert.That(slot.IconRect.rect.size, Is.EqualTo(native * ExpectedFactor(native)), $"{kind}:{slot.Name} placeholder");
                Assert.That(slot.IconRect.rect.size, Is.EqualTo(new Vector2(Box, Box)), $"{kind}:{slot.Name} a 16x16 glyph fills the box");

                if (slot.PresentReserved == null) continue;
                foreach (LootDefinition definition in new[] { Smallest(), Tallest() })
                {
                    slot.PresentReserved(definition);
                    native = slot.Icon.sprite.rect.size;
                    Assert.That(slot.IconRect.rect.size, Is.EqualTo(native * ExpectedFactor(native)), $"{kind}:{slot.Name} reserved {definition.name}");
                }
            }
        }

        // EquipmentLayoutParityTests keeps the serialized grids equal; this keeps what they draw equal.
        [Test]
        public void InventoryAndAttributesEquipmentGridsDrawTheSameIconsAtTheSameRects()
        {
            Slot[] inventory = Slots("InventoryEquipment").ToArray();
            Slot[] attributes = Slots("AttributesEquipment").ToArray();
            Assert.That(attributes, Has.Length.EqualTo(inventory.Length));
            foreach (Slot a in attributes)
            {
                Slot i = inventory.Single(s => "Slot_" + s.Name == a.Name);
                Assert.That(a.CellSize, Is.EqualTo(i.CellSize), a.Name + " cell size");
                foreach (LootDefinition definition in new[] { Smallest(), Tallest(), Widest() })
                {
                    i.PresentItem(definition);
                    a.PresentItem(definition);
                    AssertSameIcon(i, a, $"{a.Name} {definition.name}");
                }

                i.PresentEmpty();
                a.PresentEmpty();
                AssertSameIcon(i, a, a.Name + " placeholder");
            }
        }

        // Point anchors keep the icon from being stretched by its parent, whatever style the category swap applies.
        [TestCaseSource(nameof(SlotKinds))]
        public void IconsAreAnchoredToAPointAndPreserveTheirAspect(string kind)
        {
            foreach (Slot slot in Slots(kind))
            {
                slot.PresentItem(Tallest());
                Assert.That(slot.IconRect.anchorMin, Is.EqualTo(slot.IconRect.anchorMax), $"{kind}:{slot.Name}");
                Assert.That(slot.Icon.preserveAspect, Is.True, $"{kind}:{slot.Name}");
                slot.PresentEmpty();
                Assert.That(slot.IconRect.anchorMin, Is.EqualTo(slot.IconRect.anchorMax), $"{kind}:{slot.Name} empty");
            }
        }

        private static void AssertSameIcon(Slot a, Slot b, string at)
        {
            Assert.That(b.IconRect.rect.size, Is.EqualTo(a.IconRect.rect.size), at + " size");
            Assert.That(Local(b.IconRect, b.CellSize), Is.EqualTo(Local(a.IconRect, a.CellSize)), at + " rect in the cell");
            Assert.That(b.Icon.sprite, Is.SameAs(a.Icon.sprite), at + " sprite");
        }

        private LootDefinition[] IconDefinitions() => AssetDatabase.FindAssets("t:LootDefinition")
            .Select(guid => AssetDatabase.LoadAssetAtPath<LootDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
            .Where(d => d != null && d.Icon != null)
            .OrderBy(d => d.name, StringComparer.Ordinal)
            .ToArray();

        private LootDefinition Smallest() => IconDefinitions().OrderBy(d => d.Icon.rect.width * d.Icon.rect.height).First();

        private LootDefinition Tallest() => IconDefinitions()
            .OrderByDescending(d => d.Icon.rect.height).ThenByDescending(d => d.Icon.rect.width).First();

        private LootDefinition Widest() => IconDefinitions()
            .OrderByDescending(d => d.Icon.rect.width).ThenByDescending(d => d.Icon.rect.height).First();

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
            }).ToArray();
        }

        /// <summary>The rect of a point-anchored child in the bottom-left origin space of its cell.</summary>
        private static Rect Local(RectTransform rect, Vector2 cell)
        {
            Assert.That(rect.anchorMin, Is.EqualTo(rect.anchorMax), rect.name + " must be anchored to a point");
            Vector2 anchor = new(rect.anchorMin.x * cell.x, rect.anchorMin.y * cell.y);
            Vector2 size = rect.sizeDelta;
            return new Rect(anchor + rect.anchoredPosition - Vector2.Scale(rect.pivot, size), size);
        }

        /// <summary>One slot cell with the public presentation path that fills it.</summary>
        private sealed class Slot
        {
            private readonly Component _view;

            public Slot(Component view)
            {
                _view = view;
                var so = new SerializedObject(view);
                Icon = (Image)so.FindProperty("_icon").objectReferenceValue;
                Count = (so.FindProperty("_amountText")?.objectReferenceValue as TMP_Text)?.rectTransform;
            }

            public Action<LootDefinition> Presenter;
            public Action Empty;
            public Action<LootDefinition> PresentReserved;

            public string Name => _view.name;
            public Image Icon { get; }
            public RectTransform IconRect => Icon.rectTransform;
            public RectTransform Count { get; }

            public int SerializedBoxSize
            {
                get
                {
                    SerializedProperty property = new SerializedObject(_view).FindProperty("_iconBoxSize");
                    Assert.That(property, Is.Not.Null, _view.GetType().Name + " must serialize _iconBoxSize");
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

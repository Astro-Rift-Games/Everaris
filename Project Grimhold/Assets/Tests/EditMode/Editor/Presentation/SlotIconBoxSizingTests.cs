#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools.Utils;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Item icons are shown inside a 64x64 box centred in the cell's icon area (S11, L23 and L24; it supersedes the uniform
    /// density of S7). Each sprite is drawn at its own largest whole factor k = max(1, floor(min(64 / w, 64 / h))) of its
    /// native pixel size, so it fits the box without being stretched: the pixels stay square and crisp, and items of
    /// different art size end up at different pixel sizes on purpose. The box is the authored Icon rect of the prefab (S12,
    /// L27 to L30: "la caja tiene que medir 64x64"), or the authored sizeDelta of the active equipment style; the code owns
    /// no size of its own, and the Icon rect is never overwritten: the per-item fit is a uniform localScale on it, so clones,
    /// pooling and style switches cannot capture a fitted size as their box (U8 correction, L32). Tests read the effective
    /// drawn size of the sprite (preserveAspect fit into the rect, times the scale). The icons come from the real LootDefinition assets; nothing is mocked.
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

        // Tolerance of the float chain rect fit x localScale; a wrong factor differs by whole units.
        private static readonly Vector2EqualityComparer Near = new(0.001f);

        // The rule itself, restated independently of the production helper.
        private static int ExpectedFactor(Vector2 native) => ExpectedFactor(native, new Vector2(Box, Box));

        private static int ExpectedFactor(Vector2 native, Vector2 box) =>
            Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(box.x / native.x, box.y / native.y)));

        // S12: the authored rects ARE the box. Every slot prefab Icon and, on equipment cells, both category styles are 64x64.
        [TestCaseSource(nameof(SlotKinds))]
        public void EveryAuthoredIconRectAndStyleIsTheSixtyFourBox(string kind)
        {
            foreach (Slot slot in Slots(kind))
                foreach ((string what, Vector2 size) in slot.AuthoredRects())
                    Assert.That(size, Is.EqualTo(new Vector2(Box, Box)), $"{kind}:{slot.Name} authored {what}");
        }

        // No hidden constant: whatever size the prefab authors becomes the box, square or not.
        [TestCaseSource(nameof(SlotKinds))]
        public void ADifferentAuthoredRectDrivesADifferentBox(string kind)
        {
            foreach (Vector2 authored in new[] { new Vector2(72, 72), new Vector2(56, 40) })
            {
                foreach (Slot slot in Slots(kind, authored))
                {
                    foreach (LootDefinition definition in new[] { Smallest(), Tallest(), Widest(), ByName("Coins") })
                    {
                        slot.PresentItem(definition);
                        Vector2 native = definition.Icon.rect.size;
                        int expected = ExpectedFactor(native, authored);
                        Assert.That(slot.Drawn, Is.EqualTo(native * expected).Using(Near),
                            $"{kind}:{slot.Name} {definition.name} {native} in an authored {authored} box");
                    }

                    if (slot.EmptyBox == null) continue;
                    slot.PresentEmpty();
                    Vector2 glyph = slot.Icon.sprite.rect.size;
                    Assert.That(slot.Drawn, Is.EqualTo(glyph * ExpectedFactor(glyph, authored)).Using(Near),
                        $"{kind}:{slot.Name} placeholder in an authored {authored} box");
                }
            }
        }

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
                    int expected = ExpectedFactor(native, slot.ItemBox);
                    string at = $"{kind}:{slot.Name} {definition.name} {native}";
                    Assert.That(slot.Icon.sprite, Is.SameAs(definition.Icon), at + " shows the item sprite");
                    Assert.That(slot.Drawn, Is.EqualTo(native * expected).Using(Near), at + $" is drawn at x{expected}, never stretched");
                    Assert.That(slot.IconRect.localScale.x, Is.EqualTo(slot.IconRect.localScale.y), at + " is scaled uniformly");
                    Assert.That(slot.IconRect.sizeDelta, Is.EqualTo(slot.ItemBox), at + " leaves the authored Icon rect intact");
                    Assert.That(expected, Is.GreaterThanOrEqualTo(1), at);
                    Assert.That(slot.ItemBox, Is.EqualTo(new Vector2(Box, Box)), at + " the authored box is 64x64");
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
                Vector2 rendered = slot.Drawn;
                int k = Mathf.RoundToInt(rendered.x / native.x);
                string at = $"{kind}:{slot.Name} {definition.name}";
                Assert.That(rendered.x, Is.LessThanOrEqualTo(Box + 0.001f), at + " width");
                Assert.That(rendered.y, Is.LessThanOrEqualTo(Box + 0.001f), at + " height");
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
            foreach (Slot slot in Slots(kind).Where(s => s.HasGlyph))
            {
                slot.PresentEmpty();
                Assert.That(slot.Icon.enabled, Is.True, $"{kind}:{slot.Name} placeholder is shown");
                Vector2 native = slot.Icon.sprite.rect.size;
                Assert.That(slot.Drawn, Is.EqualTo(native * ExpectedFactor(native)).Using(Near), $"{kind}:{slot.Name} placeholder");
                Assert.That(slot.Drawn, Is.EqualTo(new Vector2(Box, Box)).Using(Near), $"{kind}:{slot.Name} a 16x16 glyph fills the box");

                if (slot.PresentReserved == null) continue;
                foreach (LootDefinition definition in new[] { Smallest(), Tallest() })
                {
                    slot.PresentReserved(definition);
                    native = slot.Icon.sprite.rect.size;
                    Assert.That(slot.Drawn, Is.EqualTo(native * ExpectedFactor(native)).Using(Near), $"{kind}:{slot.Name} reserved {definition.name}");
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

                if (!i.HasGlyph)
                {
                    Assert.That(a.HasGlyph, Is.False, a.Name + " has a glyph in the Attributes sheet only");
                    continue;
                }

                i.PresentEmpty();
                a.PresentEmpty();
                AssertSameIcon(i, a, a.Name + " placeholder");
            }
        }

        // The necklace has no category glyph (no art for it yet): its box is still 64x64, an item is drawn by the same rule and an
        // empty cell shows its frame only, in every screen that has the cell.
        [TestCase("InventoryEquipment")]
        [TestCase("StashEquipment")]
        [TestCase("AttributesEquipment")]
        public void TheNecklaceCellKeepsTheBoxRule_AndShowsNoGlyphWhileEmpty(string kind)
        {
            Slot necklace = Slots(kind).Single(s => s.Name.EndsWith("Necklace"));
            Assert.That(necklace.HasGlyph, Is.False, "no glyph exists for it: the category atlas has exactly six");
            Assert.That(necklace.AuthoredIcon, Is.EqualTo(new Vector2(Box, Box)));
            Assert.That(necklace.ItemBox, Is.EqualTo(new Vector2(Box, Box)));

            foreach (LootDefinition definition in new[] { Smallest(), Tallest(), Widest() })
            {
                necklace.PresentItem(definition);
                Vector2 native = definition.Icon.rect.size;
                Assert.That(necklace.Icon.sprite, Is.SameAs(definition.Icon), $"{kind}:{necklace.Name} shows the item sprite");
                Assert.That(necklace.Drawn, Is.EqualTo(native * ExpectedFactor(native)).Using(Near), $"{kind}:{necklace.Name} {definition.name}");
            }

            necklace.PresentEmpty();
            Assert.That(necklace.Icon.enabled, Is.False, $"{kind}:{necklace.Name} empty shows the frame only");
        }

        // L32 root cause: the Icon rect is the box and is never overwritten, so a clone made from a slot that already
        // presented a large sprite still has the authored box.
        [Test]
        public void ASlotClonedFromAPresentedSlotDrawsAtTheAuthoredBox()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ContainerPanel);
            GameObject instance = Object.Instantiate(prefab);
            _owned.Add(instance);
            var panel = instance.GetComponentInChildren<RaidLootPanelView>(true);
            RaidInventorySlotView[] authored = instance.GetComponentsInChildren<RaidInventorySlotView>(true);
            Vector2 authoredRect = ((RectTransform)authored[0].transform.Find("Icon")).sizeDelta;

            // Whichever slot the panel clones from has just drawn the tallest sprite.
            LootDefinition tall = Tallest();
            foreach (RaidInventorySlotView slot in authored)
                slot.Present(RaidInventorySlotData.Create(new LootEntry(tall.LootId, 1), tall, null));
            Assert.That(panel.EnsureSlotCount(authored.Length + 2), Is.True);

            RaidInventorySlotView[] all = instance.GetComponentsInChildren<RaidInventorySlotView>(true);
            Assert.That(all, Has.Length.EqualTo(authored.Length + 2), "the pool grew by cloning");
            LootDefinition sixteen = IconDefinitions().First(d => d.Icon.rect.size == new Vector2(16, 16));
            foreach (RaidInventorySlotView clone in all.Skip(authored.Length))
            {
                clone.Present(RaidInventorySlotData.Create(new LootEntry(sixteen.LootId, 1), sixteen, null));
                var icon = (RectTransform)clone.transform.Find("Icon");
                Assert.That(icon.sizeDelta, Is.EqualTo(authoredRect), clone.name + " keeps the authored Icon rect");
                Assert.That(DrawnSize(icon.GetComponent<Image>()), Is.EqualTo(new Vector2(Box, Box)).Using(Near),
                    clone.name + " draws a 16x16 icon at x4 = 64x64");
                clone.Present(RaidInventorySlotData.Create(new LootEntry(tall.LootId, 1), tall, null));
                Assert.That(DrawnSize(icon.GetComponent<Image>()), Is.EqualTo(tall.Icon.rect.size).Using(Near), clone.name + " tall icon at x1");
            }
        }

        // A styled equipment cell that goes through other presentation paths keeps its box on the way back.
        [TestCase("InventoryEquipment")]
        [TestCase("StashEquipment")]
        public void AStyledEquipmentCellKeepsItsBoxAcrossStyledAndUnstyledRepresents(string kind)
        {
            foreach (Slot slot in Slots(kind).Where(s => s.HasGlyph))
            {
                Vector2 box = slot.ItemBox;
                LootDefinition tall = Tallest();
                LootDefinition sixteen = IconDefinitions().First(d => d.Icon.rect.size == new Vector2(16, 16));
                Action[] steps =
                {
                    () => slot.PresentItem(tall),
                    () => slot.PresentQuick(sixteen),          // the unstyled Quick Slot path on the same view
                    () => slot.PresentItem(sixteen),
                    () => slot.PresentQuick(tall),
                    () => slot.PresentEmpty(),
                    () => slot.PresentReserved(sixteen),
                    () => slot.PresentQuick(sixteen),
                    () => slot.PresentItem(sixteen)
                };
                for (int i = 0; i < steps.Length; i++)
                {
                    steps[i]();
                    Vector2 native = slot.Icon.sprite.rect.size;
                    Assert.That(slot.Drawn, Is.EqualTo(native * ExpectedFactor(native, box)).Using(Near), $"{kind}:{slot.Name} step {i}");
                }
            }
        }

        // The Icon rect is the box and the fit never touches it, whatever is presented.
        [TestCaseSource(nameof(SlotKinds))]
        public void PresentingNeverOverwritesTheAuthoredIconRect(string kind)
        {
            foreach (Slot slot in Slots(kind))
            {
                Vector2 before = slot.IconRect.sizeDelta;
                foreach (LootDefinition definition in new[] { Tallest(), Smallest(), Widest(), ByName("Coins") })
                {
                    slot.PresentItem(definition);
                    Assert.That(slot.IconRect.sizeDelta, Is.EqualTo(before), $"{kind}:{slot.Name} after {definition.name}");
                }

                slot.PresentEmpty();
                Assert.That(slot.IconRect.sizeDelta, Is.EqualTo(before), $"{kind}:{slot.Name} after clearing");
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
            Assert.That(b.Drawn, Is.EqualTo(a.Drawn).Using(Near), at + " drawn size");
            Assert.That(b.IconRect.sizeDelta, Is.EqualTo(a.IconRect.sizeDelta), at + " authored rect");
            Assert.That(b.IconRect.localScale, Is.EqualTo(a.IconRect.localScale).Using(new Vector3EqualityComparer(0.0001f)), at + " scale");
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

        private LootDefinition ByName(string name) => IconDefinitions().Single(d => d.name == name);

        // authored: overrides the authored Icon rect and equipment styles of every cell before anything is presented.
        private IEnumerable<Slot> Slots(string kind, Vector2? authored)
        {
            foreach (Slot slot in Slots(kind))
            {
                slot.Author(authored.Value);
                yield return slot;
            }
        }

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
                case "StashEquipment": return Views(Stash, v => v.transform.parent.name == "EquipmentGrid" || v.transform.parent.parent.name == "EquipmentGrid").Select(EquipmentCell);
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
                PresentQuick = d => view.PresentQuickSlot(0, true, d.LootId, d.Icon, d.DisplayName, 3, true),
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
            Assert.That(views, Has.Length.EqualTo(9));
            return views.Select(view => new Slot(view)
            {
                Presenter = d => view.Present((TownEquipmentSlotEntry)Activator.CreateInstance(
                    typeof(TownEquipmentSlotEntry),
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                    null, new object[] { view.Slot, d.LootId, d.DisplayName, d.Icon }, null)),
                Empty = view.PresentEmpty
            }).ToArray();
        }

        /// <summary>
        /// The size the sprite is actually drawn at: preserveAspect fits it into the Icon rect, then the rect's uniform scale
        /// applies (the Icon is a Simple Image with no children).
        /// </summary>
        private static Vector2 DrawnSize(Image icon)
        {
            Assert.That(icon.preserveAspect, Is.True);
            Assert.That(icon.type, Is.EqualTo(Image.Type.Simple));
            Vector2 box = icon.rectTransform.rect.size;
            Vector2 native = icon.sprite.rect.size;
            float fit = Mathf.Min(box.x / native.x, box.y / native.y);
            Assert.That(icon.rectTransform.localScale.x, Is.EqualTo(icon.rectTransform.localScale.y).Within(1e-6f), "uniform scale");
            return native * fit * icon.rectTransform.localScale.x;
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
                AuthoredIcon = Icon.rectTransform.sizeDelta;
                if (so.FindProperty("_emptyCategory._sprite").objectReferenceValue != null)
                {
                    EmptyBox = so.FindProperty("_emptyCategory._emptyStyle._sizeDelta").vector2Value;
                    ItemStyleBox = so.FindProperty("_emptyCategory._itemStyle._sizeDelta").vector2Value;
                }
            }

            public Action<LootDefinition> Presenter;
            public Action Empty;
            public Action<LootDefinition> PresentReserved;
            public Action<LootDefinition> PresentQuick;

            public string Name => _view.name;
            public Image Icon { get; }
            public RectTransform IconRect => Icon.rectTransform;
            public Vector2 Drawn => DrawnSize(Icon);
            public RectTransform Count { get; }

            // Authored sizes, read from the fresh instance before anything is presented (presenting resizes the Icon).
            public Vector2 AuthoredIcon { get; private set; }
            public Vector2? EmptyBox { get; private set; }
            public Vector2? ItemStyleBox { get; private set; }

            /// <summary>True when the cell swaps a category glyph in while empty. The necklace has none yet (no art exists for it).</summary>
            public bool HasGlyph => EmptyBox.HasValue;

            // The box of an item: the authored item style on styled equipment cells, the authored Icon rect elsewhere.
            public Vector2 ItemBox => ItemStyleBox ?? AuthoredIcon;

            public IEnumerable<(string, Vector2)> AuthoredRects()
            {
                yield return ("Icon", AuthoredIcon);
                if (EmptyBox.HasValue) yield return ("_emptyStyle", EmptyBox.Value);
                if (ItemStyleBox.HasValue) yield return ("_itemStyle", ItemStyleBox.Value);
            }

            public void Author(Vector2 size)
            {
                IconRect.sizeDelta = size;
                var so = new SerializedObject(_view);
                if (EmptyBox.HasValue)
                {
                    so.FindProperty("_emptyCategory._emptyStyle._sizeDelta").vector2Value = size;
                    so.FindProperty("_emptyCategory._itemStyle._sizeDelta").vector2Value = size;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EmptyBox = size;
                    ItemStyleBox = size;
                }

                AuthoredIcon = size;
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

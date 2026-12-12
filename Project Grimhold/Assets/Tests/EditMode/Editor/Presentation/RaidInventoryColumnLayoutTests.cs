#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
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
    /// US-95 / TASK-368 T8 (S16), unit 2 of the inventory redesign. The Raid host (LocalGameplayHud) arranges the shared inventory
    /// screen as ONE column docked to the right edge, top to bottom: the equipment grid, the four quick slots in one row, the
    /// backpack header (title, "n / capacity" counter, "Ordenar"), the 6x5 backpack grid and the total value; the container panel
    /// docks to the left edge while looting. The Town tab keeps the spread row. The arrangement is authored as property overrides
    /// of the nested screen in each host (PanelsRow layout group on or off, anchors, sizes, grid cells), so every case here
    /// instantiates the real host prefab under an explicit 1920x1080 world canvas and measures real rects.
    /// </summary>
    public sealed class RaidInventoryColumnLayoutTests
    {
        private const string GameplayHud = "Assets/Prefabs/UI/PlayerUI/LocalGameplayHud.prefab";
        private const string NetworkPlayer = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string SocialPlayer = "Assets/Prefabs/SocialPlayer.prefab";
        private const string SharedScreen = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";

        private const float Eps = 0.05f;
        private const float DockMargin = 24f;
        private const float MaxColumnWidth = 640f;
        private const float IconBox = 64f;
        private const float IconBorder = 8f;

        private static readonly string[] EquipmentFields =
        {
            "_helmetView", "_necklaceView", "_armorView", "_weaponSetAMainHandView", "_weaponSetAOffHandView", "_glovesView",
            "_bootsView", "_weaponSetBMainHandView", "_weaponSetBOffHandView"
        };

        private static readonly string[] QuickFields = { "_quickSlot1View", "_quickSlot2View", "_quickSlot3View", "_quickSlot4View" };

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _owned.Count - 1; i >= 0; i--) if (_owned[i] != null) Object.DestroyImmediate(_owned[i]);
            _owned.Clear();
        }

        // ---- harness ---------------------------------------------------------------------------------------------------

        private sealed class Host
        {
            public RectTransform CanvasRect;
            public RaidInventoryView View;
            public Transform Row;
            public RectTransform Equipment, QuickSlots, Backpack, Container;
            public Rect Screen => CanvasRect.rect;

            public Rect Of(Transform t)
            {
                var corners = new Vector3[4];
                ((RectTransform)t).GetWorldCorners(corners);
                Vector3 min = CanvasRect.InverseTransformPoint(corners[0]);
                Vector3 max = CanvasRect.InverseTransformPoint(corners[2]);
                return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }

            public RaidInventorySlotView[] EquipmentCells => EquipmentFields.Select(f => Cell(f)).ToArray();
            public RaidInventorySlotView[] QuickCells => QuickFields.Select(f => Cell(f)).ToArray();
            public RaidInventorySlotView[] BackpackCells =>
                Enumerable.Range(0, View.PlayerPanel.AuthoredSlotCount).Select(i => View.PlayerPanel.GetAuthoredSlot(i)).ToArray();

            public RaidInventorySlotView Cell(string field)
            {
                SerializedProperty property = new SerializedObject(View).FindProperty(field);
                Assert.That(property, Is.Not.Null, field);
                return (RaidInventorySlotView)property.objectReferenceValue;
            }

            public void Layout()
            {
                UnityEngine.Canvas.ForceUpdateCanvases();
                foreach (GridLayoutGroup grid in Row.GetComponentsInChildren<GridLayoutGroup>(false))
                    LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)grid.transform);
                UnityEngine.Canvas.ForceUpdateCanvases();
            }

            public Rect Column => Union(Of(Equipment), Of(QuickSlots), Of(Backpack));
        }

        private Host Open(string prefabPath, bool looting = false, bool sortVisible = true, int containerSlots = 39)
        {
            var canvasObject = new GameObject("Canvas1080", typeof(RectTransform), typeof(Canvas));
            _owned.Add(canvasObject);
            canvasObject.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var canvas = (RectTransform)canvasObject.transform;
            canvas.pivot = new Vector2(0.5f, 0.5f);
            canvas.sizeDelta = new Vector2(1920f, 1080f);
            canvas.position = Vector3.zero;
            canvas.localScale = Vector3.one;

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, prefabPath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            _owned.Add(instance);
            var view = instance.GetComponentInChildren<RaidInventoryView>(true);
            Assert.That(view, Is.Not.Null, prefabPath);
            RectTransform hosted;
            if (prefabPath == SocialPlayer)
            {
                // Mirrors TownPlayerMenuPresenter.HostContent: the screen root is stretched into the host area at scale one.
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                hosted = view.ScreenRootRect;
                hosted.SetParent(canvas, false);
            }
            else if (prefabPath == NetworkPlayer)
            {
                // NetworkPlayer nests LocalGameplayHud which nests RaidInventoryUI; verify the real runtime HUD root as bound by LocalPlayerHudBinder.
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                hosted = (RectTransform)view.transform.parent;
                hosted.SetParent(canvas, false);
            }
            else
            {
                // The Raid binder reveals the HUD root (authored at scale zero) when the local player binds.
                hosted = (RectTransform)instance.transform;
                hosted.SetParent(canvas, false);
            }
            hosted.localScale = Vector3.one;
            hosted.anchorMin = Vector2.zero; hosted.anchorMax = Vector2.one; hosted.offsetMin = hosted.offsetMax = Vector2.zero;
            for (Transform t = view.transform; t != null && t != canvas; t = t.parent) t.gameObject.SetActive(true);
            hosted.gameObject.SetActive(true);
            view.SetScreenVisible(true);
            view.SetEquipmentPanelVisible(true);
            view.SetContainerPanelVisible(looting);
            view.SetSortVisible(sortVisible);
            if (looting) Assert.That(view.ContainerPanel.EnsureSlotCount(containerSlots), Is.True);

            Transform row = view.ScreenRootRect.Find("PanelsRow");
            var host = new Host
            {
                CanvasRect = canvas, View = view, Row = row,
                Equipment = (RectTransform)row.Find("EquipmentPanel"),
                QuickSlots = (RectTransform)row.Find("QuickSlots"),
                Backpack = (RectTransform)row.Find("PlayerInventoryPanel"),
                Container = (RectTransform)row.Find("ContainerLootPanel")
            };
            host.Layout();
            return host;
        }

        private static Rect Union(params Rect[] rects)
        {
            Rect result = rects[0];
            foreach (Rect r in rects.Skip(1))
                result = Rect.MinMaxRect(Mathf.Min(result.xMin, r.xMin), Mathf.Min(result.yMin, r.yMin),
                    Mathf.Max(result.xMax, r.xMax), Mathf.Max(result.yMax, r.yMax));
            return result;
        }

        private static bool Inside(Rect outer, Rect inner, float margin = 0f) =>
            inner.xMin >= outer.xMin + margin - Eps && inner.xMax <= outer.xMax - margin + Eps &&
            inner.yMin >= outer.yMin + margin - Eps && inner.yMax <= outer.yMax - margin + Eps;

        private static bool Overlap(Rect a, Rect b) =>
            a.xMin < b.xMax - Eps && b.xMin < a.xMax - Eps && a.yMin < b.yMax - Eps && b.yMin < a.yMax - Eps;

        // ---- V1: the Raid column ----------------------------------------------------------------------------------------

        [Test]
        public void RaidHost_ArrangesOneRightDockedColumn_EquipmentThenQuickSlotsThenTheBackpack()
        {
            Host host = Open(GameplayHud);
            Rect equipment = host.Of(host.Equipment), quick = host.Of(host.QuickSlots), backpack = host.Of(host.Backpack);

            Assert.That(equipment.yMin, Is.GreaterThanOrEqualTo(quick.yMax - Eps), "equipment above the quick slots");
            Assert.That(quick.yMin, Is.GreaterThanOrEqualTo(backpack.yMax - Eps), "quick slots above the backpack");
            Assert.That(Overlap(equipment, quick) || Overlap(quick, backpack) || Overlap(equipment, backpack), Is.False, "no two blocks overlap");

            Rect column = host.Column;
            Assert.That(host.Screen.xMax - column.xMax, Is.InRange(0f, DockMargin), "docked to the right edge with a small margin");
            Assert.That(column.width, Is.LessThanOrEqualTo(MaxColumnWidth), "one column, not a spread row");
            Assert.That(equipment.xMax, Is.EqualTo(backpack.xMax).Within(Eps), "every block shares the column's right edge");
            Assert.That(Inside(host.Screen, column), Is.True, $"the column {column} fits the 1920x1080 screen {host.Screen}");
            Assert.That(host.Screen.yMax - column.yMax, Is.InRange(0f, DockMargin), "small top margin");
            Assert.That(column.yMin - host.Screen.yMin, Is.InRange(0f, DockMargin), "small bottom margin");
        }

        [Test]
        public void RaidHost_BackpackBlock_HoldsTheHeaderThenTheGridThenTheValue_InsideTheScreen()
        {
            Host host = Open(GameplayHud);
            PlayerPanelParts parts = Parts(host);
            Rect backpack = host.Of(host.Backpack);

            Rect header = Union(host.Of(parts.Title), host.Of(parts.Counter), host.Of(parts.Sort));
            Rect grid = Union(host.BackpackCells.Select(c => host.Of(c.transform)).ToArray());
            Rect value = host.Of(parts.Value);

            Assert.That(header.yMin, Is.GreaterThanOrEqualTo(grid.yMax - Eps), "header above the grid");
            Assert.That(grid.yMin, Is.GreaterThanOrEqualTo(value.yMax - Eps), "value below the grid");
            foreach ((string name, Rect rect) in new[] { ("header", header), ("grid", grid), ("value", value) })
                Assert.That(Inside(backpack, rect), Is.True, $"{name} {rect} stays inside the backpack panel {backpack}");
            Assert.That(grid.width, Is.EqualTo(6 * host.BackpackCells[0].GetComponent<RectTransform>().rect.width +
                5 * host.Backpack.GetComponentInChildren<GridLayoutGroup>().spacing.x).Within(Eps), "six columns");
            Assert.That(host.BackpackCells.Length, Is.EqualTo(30));
            Assert.That(host.BackpackCells.Select(c => Mathf.Round(host.Of(c.transform).yMax * 100f)).Distinct().Count(), Is.EqualTo(5), "five rows");
        }

        [Test]
        public void RaidHost_EveryCellAndText_IsInsideTheScreen()
        {
            Host host = Open(GameplayHud);
            var rects = new List<(string, Rect)>();
            foreach (RaidInventorySlotView cell in host.EquipmentCells.Concat(host.QuickCells).Concat(host.BackpackCells))
                rects.Add((cell.name, host.Of(cell.transform)));
            PlayerPanelParts parts = Parts(host);
            foreach (Transform text in new[] { parts.Title, parts.Counter, parts.Value, parts.Sort })
                rects.Add((text.name, host.Of(text)));
            foreach ((string name, Rect rect) in rects)
                Assert.That(Inside(host.Screen, rect), Is.True, $"{name} {rect} is outside {host.Screen}");
        }

        [TestCase("equipment")]
        [TestCase("quick")]
        [TestCase("backpack")]
        public void RaidHost_EveryCell_KeepsTheSixtyFourIconBoxWithEightPixelsAround_AndClearOfTheCount(string group)
        {
            Host host = Open(GameplayHud);
            RaidInventorySlotView[] cells = group == "equipment" ? host.EquipmentCells : group == "quick" ? host.QuickCells : host.BackpackCells;
            Assert.That(cells, Has.Length.GreaterThan(0));
            foreach (RaidInventorySlotView cell in cells)
            {
                var icon = (RectTransform)cell.transform.Find("Icon");
                Assert.That(icon.sizeDelta, Is.EqualTo(new Vector2(IconBox, IconBox)), $"{cell.name} authored icon box");
                Assert.That(icon.lossyScale.x, Is.EqualTo(1f).Within(0.001f));
                Rect box = host.Of(icon), frame = host.Of(cell.transform);
                Assert.That(Inside(frame, box, IconBorder), Is.True, $"{cell.name}: box {box} needs {IconBorder} px inside {frame}");
                Transform amount = cell.transform.Find("Amount");
                if (amount != null)
                    Assert.That(Overlap(box, host.Of(amount)), Is.False, $"{cell.name}: the stack count must not cover the icon box");
            }
        }

        [Test]
        public void RaidHost_CellSizes_AreIntegers_AndEquipmentCellsAreNotSmallerThanBackpackCells()
        {
            Host host = Open(GameplayHud);
            Vector2 backpack = host.Of(host.BackpackCells[0].transform).size;
            foreach (RaidInventorySlotView cell in host.EquipmentCells.Concat(host.QuickCells).Concat(host.BackpackCells))
            {
                Vector2 size = host.Of(cell.transform).size;
                Assert.That(size.x, Is.EqualTo(Mathf.Round(size.x)).Within(Eps), cell.name);
                Assert.That(size.y, Is.EqualTo(Mathf.Round(size.y)).Within(Eps), cell.name);
                Assert.That(size.x, Is.GreaterThanOrEqualTo(80f), cell.name);
                Assert.That(size.y, Is.GreaterThanOrEqualTo(80f), cell.name);
            }
            foreach (RaidInventorySlotView cell in host.EquipmentCells.Where(c => c.name != "Necklace"))
            {
                Vector2 size = host.Of(cell.transform).size;
                Assert.That(size.x, Is.GreaterThanOrEqualTo(backpack.x - Eps), cell.name);
                Assert.That(size.y, Is.GreaterThanOrEqualTo(backpack.y - Eps), cell.name);
            }
        }

        [Test]
        public void RaidHost_TheNecklaceCell_SitsBetweenHelmetAndArmor_InTheMiddleColumn_WiderThanTall()
        {
            Host host = Open(GameplayHud);
            Rect helmet = host.Of(host.Cell("_helmetView").transform), armor = host.Of(host.Cell("_armorView").transform);
            Rect mainHand = host.Of(host.Cell("_weaponSetAMainHandView").transform), offHand = host.Of(host.Cell("_weaponSetAOffHandView").transform);
            RaidInventorySlotView necklaceView = host.Cell("_necklaceView");
            Rect frame = host.Of(necklaceView.transform), wrapper = host.Of(necklaceView.transform.parent);

            Assert.That(wrapper.center.x, Is.EqualTo(helmet.center.x).Within(Eps), "middle column, like the Helmet");
            Assert.That(wrapper.center.x, Is.EqualTo(armor.center.x).Within(Eps), "middle column, like the Armor");
            Assert.That(wrapper.center.y, Is.LessThan(helmet.center.y), "below the Helmet");
            Assert.That(wrapper.center.y, Is.GreaterThan(armor.center.y), "above the Armor");
            Assert.That(wrapper.center.y, Is.EqualTo(mainHand.center.y).Within(Eps), "in the row of the weapon set A");
            Assert.That(mainHand.xMax, Is.LessThanOrEqualTo(wrapper.xMin + Eps), "between the two hands");
            Assert.That(wrapper.xMax, Is.LessThanOrEqualTo(offHand.xMin + Eps));
            Assert.That(frame.width, Is.GreaterThan(frame.height), "the necklace frame is wider than tall");
            Assert.That(frame.height, Is.GreaterThanOrEqualTo(80f), "and still holds the 64 icon box with its border");
            Assert.That(Inside(wrapper, frame), Is.True, "inside its grid cell");
        }

        // ---- the header (title, counter and "Ordenar" on one line) -----------------------------------------------------

        private struct PlayerPanelParts { public Transform Title, Counter, Sort, Value; }

        private static PlayerPanelParts Parts(Host host)
        {
            TMP_Text counter = host.View.PlayerPanel.SlotCountText;
            Assert.That(counter, Is.Not.Null, "the personal inventory header authors the n / capacity counter");
            Assert.That(host.View.SortButton, Is.Not.Null, "the header authors the Ordenar button");
            Assert.That(host.View.PlayerPanel.TotalValueText, Is.Not.Null);
            return new PlayerPanelParts
            {
                Title = host.Backpack.Find("RaidInventoryTitle"),
                Counter = counter.transform,
                Sort = host.View.SortButton.transform,
                Value = host.View.PlayerPanel.TotalValueText.transform
            };
        }

        [TestCase(GameplayHud, true)]
        [TestCase(GameplayHud, false)]
        [TestCase(SocialPlayer, true)]
        [TestCase(SocialPlayer, false)]
        public void Header_TitleCounterAndSort_ShareOneLine_WithoutOverlap_AndTheTextFits(string hostPath, bool sortVisible)
        {
            Host host = Open(hostPath, sortVisible: sortVisible);
            host.View.PlayerPanel.PresentSlotCount(30, 30);
            host.Layout();
            PlayerPanelParts parts = Parts(host);
            Rect panel = host.Of(host.Backpack);
            Rect title = host.Of(parts.Title), counter = host.Of(parts.Counter), sort = host.Of(parts.Sort);

            Assert.That(parts.Sort.gameObject.activeSelf, Is.EqualTo(sortVisible));
            Assert.That(Overlap(title, counter), Is.False, "title versus counter");
            if (sortVisible)
            {
                Assert.That(Overlap(title, sort), Is.False, "title versus Ordenar");
                Assert.That(Overlap(counter, sort), Is.False, "counter versus Ordenar");
                Assert.That(sort.size, Is.EqualTo(new Vector2(130f, 36f)), "Ordenar keeps its authored size");
            }
            foreach (Rect rect in sortVisible ? new[] { title, counter, sort } : new[] { title, counter })
                Assert.That(Inside(panel, rect), Is.True, $"{rect} inside the backpack panel {panel}");

            var counterText = (TMP_Text)parts.Counter.GetComponent<TMP_Text>();
            var titleText = parts.Title.GetComponent<TMP_Text>();
            Assert.That(counterText.text, Is.EqualTo("30 / 30"));
            Assert.That(counterText.GetPreferredValues(counterText.text).x, Is.LessThanOrEqualTo(counter.width + Eps), "the counter text fits its rect");
            Assert.That(titleText.GetPreferredValues(titleText.text).x, Is.LessThanOrEqualTo(title.width + Eps), "the title text fits its rect");
            Assert.That(counter.center.y, Is.EqualTo(title.center.y).Within(2f), "title and counter read on one line");
            if (sortVisible) Assert.That(sort.center.y, Is.EqualTo(title.center.y).Within(2f), "Ordenar sits on the same line");
            Assert.That(title.xMax, Is.LessThanOrEqualTo(counter.xMin + Eps), "the counter follows the title");
        }

        // ---- V2: the container panel -----------------------------------------------------------------------------------

        [Test]
        public void RaidHost_WhileLooting_TheContainerDocksLeft_Centred_OnScreen_AndClearOfTheColumn_AtCorpseCapacity()
        {
            Host host = Open(GameplayHud, looting: true, containerSlots: 39);
            Rect container = host.Of(host.Container);

            Assert.That(host.Container.gameObject.activeInHierarchy, Is.True);
            Assert.That(container.xMin - host.Screen.xMin, Is.InRange(0f, DockMargin), "docked to the left edge");
            Assert.That(container.center.y, Is.EqualTo(host.Screen.center.y).Within(1f), "vertically centred");
            Assert.That(Inside(host.Screen, container), Is.True, $"the panel {container} is fully on screen");
            Assert.That(Overlap(container, host.Column), Is.False, "never overlaps the column");
            Assert.That(container.xMax, Is.LessThan(host.Column.xMin), "left of the column");

            RaidInventorySlotView[] cells = Enumerable.Range(0, host.View.ContainerPanel.AuthoredSlotCount)
                .Select(i => host.View.ContainerPanel.GetAuthoredSlot(i)).Where(c => c.gameObject.activeSelf).ToArray();
            Assert.That(cells, Has.Length.EqualTo(39), "a corpse shows 30 backpack units plus nine equipped pieces");
            foreach (RaidInventorySlotView cell in cells)
            {
                Rect rect = host.Of(cell.transform);
                Assert.That(Inside(host.Screen, rect), Is.True, $"{cell.name} {rect} is on screen");
                Assert.That(Inside(container, rect), Is.True, $"{cell.name} {rect} stays inside the container panel {container}");
            }
            Rect takeAll = host.Of(host.View.TakeAllButton.transform);
            Assert.That(Inside(container, takeAll), Is.True, "Tomar todo inside the panel");
            Assert.That(Overlap(takeAll, Union(cells.Select(c => host.Of(c.transform)).ToArray())), Is.False, "Tomar todo clear of the cells");
        }

        [Test]
        public void RaidHost_WhenNotLooting_TheContainerPanelIsHidden_AndTheColumnDoesNotMove()
        {
            Host host = Open(GameplayHud, looting: false);
            Rect before = host.Column;
            Assert.That(UiPanelVisibility.IsVisible(host.Container.gameObject), Is.False);

            host.View.SetContainerPanelVisible(true);
            host.View.ContainerPanel.EnsureSlotCount(6);
            host.Layout();
            Assert.That(host.Column.position, Is.EqualTo(before.position), "opening the container never shifts the column");
            Assert.That(host.Column.size, Is.EqualTo(before.size));
        }

        [Test]
        public void RaidHost_TransferFeedback_StaysClearOfTheColumn_AndOnScreen()
        {
            Host host = Open(GameplayHud, looting: true);
            Rect feedback = host.Of(host.View.ScreenRootRect.Find("TransferFeedback"));
            Assert.That(Inside(host.Screen, feedback), Is.True, $"feedback {feedback} on screen");
            Assert.That(Overlap(feedback, host.Column), Is.False, "the transient message never lands under the column");
            Assert.That(Overlap(feedback, host.Of(host.Container)), Is.False, "nor under the container panel");
        }

        // ---- V6: the tooltip beside the hovered cell -------------------------------------------------------------------

        private static EquipmentTooltipPresentation SomeTooltip() =>
            new(EquipmentTooltipPresentationStatus.FunctionalStatistics, "Espada corta de prueba", "flat",
                new EquipmentTooltipDetails("Arma · 1 mano", new[]
                {
                    new EquipmentTooltipProperty("Daño físico", "30 - 34"),
                    new EquipmentTooltipProperty("Escalado", "Fuerza 1,2 / Destreza 0,8"),
                    new EquipmentTooltipProperty("Gemas", "Rubí menor, Zafiro menor")
                }, "Nivel 3", "Una hoja corta y bien equilibrada.", "120"));

        [TestCase("equipment", 0)]
        [TestCase("equipment", 1)]
        [TestCase("quick", 0)]
        [TestCase("backpack", 0)]
        [TestCase("backpack", 5)]
        [TestCase("backpack", 29)]
        public void RaidHost_ATooltipOnAColumnCell_SitsToItsLeft_OnScreen(string group, int index)
        {
            Host host = Open(GameplayHud);
            RaidInventorySlotView cell = group == "equipment" ? host.EquipmentCells[index] : group == "quick" ? host.QuickCells[index] : host.BackpackCells[index];
            Assert.That(host.View.TooltipView.Show(SomeTooltip(), (RectTransform)cell.transform), Is.True);
            var root = (RectTransform)new SerializedObject(host.View.TooltipView).FindProperty("_tooltipRoot").objectReferenceValue;
            Rect tip = host.Of(root), anchor = host.Of(cell.transform);

            Assert.That(Inside(host.Screen, tip), Is.True, $"tooltip {tip} stays on screen");
            Assert.That(Overlap(tip, anchor), Is.False, "never covers the cell it describes");
            Assert.That(tip.xMax, Is.LessThanOrEqualTo(anchor.xMin + Eps), "beside the cell, on its left");
        }

        [Test]
        public void RaidHost_ATooltipOnAContainerCell_SitsBesideIt_OnScreen()
        {
            Host host = Open(GameplayHud, looting: true);
            foreach (int index in new[] { 0, 5, 38 })
            {
                RaidInventorySlotView cell = host.View.ContainerPanel.GetAuthoredSlot(index);
                Assert.That(host.View.TooltipView.Show(SomeTooltip(), (RectTransform)cell.transform), Is.True);
                var root = (RectTransform)new SerializedObject(host.View.TooltipView).FindProperty("_tooltipRoot").objectReferenceValue;
                Rect tip = host.Of(root), anchor = host.Of(cell.transform);
                Assert.That(Inside(host.Screen, tip), Is.True, $"slot {index}: tooltip {tip} stays on screen");
                Assert.That(Overlap(tip, anchor), Is.False, $"slot {index}: never covers its cell");
                Assert.That(tip.xMin >= anchor.xMax - Eps || tip.xMax <= anchor.xMin + Eps, Is.True, $"slot {index}: beside the cell");
            }
        }

        // ---- D1: one explicit choice per host ---------------------------------------------------------------------------

        [Test]
        public void TheArrangement_IsOneExplicitChoicePerHost_TheRaidColumnVersusTheTownSpreadRow()
        {
            HorizontalLayoutGroup Row(string path) => AssetDatabase.LoadAssetAtPath<GameObject>(path)
                .GetComponentsInChildren<HorizontalLayoutGroup>(true).Single(g => g.name == "PanelsRow");

            HorizontalLayoutGroup shared = Row(SharedScreen), raid = Row(GameplayHud), town = Row(SocialPlayer);
            Assert.That(shared.enabled, Is.True, "the shared screen keeps the spread row by default");
            Assert.That(town.enabled, Is.True, "the Town tab keeps the spread row");
            Assert.That(town.spacing, Is.EqualTo(shared.spacing), "with the shared spacing");
            Assert.That(raid.enabled, Is.False, "the Raid host switches the row off and docks the panels by hand");
            var rect = (RectTransform)raid.transform;
            Assert.That(rect.anchorMin, Is.EqualTo(Vector2.zero), "the docking space is the whole screen");
            Assert.That(rect.anchorMax, Is.EqualTo(Vector2.one));
        }

        // ---- V3: the Town tab is what it was, plus the counter ----------------------------------------------------------

        [Test]
        public void TownHost_KeepsTheSpreadRow_CellSizesAndOrder_AndGainsTheCounter()
        {
            Host host = Open(SocialPlayer);
            Assert.That(host.Row.Cast<Transform>().Select(t => t.name).Where(n => n != "TransferFeedback"),
                Is.EqualTo(new[] { "ContainerLootPanel", "EquipmentPanel", "PlayerInventoryPanel", "QuickSlots" }));
            Assert.That(host.Row.GetComponent<HorizontalLayoutGroup>().enabled, Is.True);

            var equipmentGrid = host.Equipment.Find("EquipmentGrid").GetComponent<GridLayoutGroup>();
            Assert.That(equipmentGrid.cellSize, Is.EqualTo(new Vector2(130f, 130f)));
            Assert.That(equipmentGrid.spacing, Is.EqualTo(new Vector2(12f, 12f)));
            var backpackGrid = host.Backpack.GetComponentInChildren<GridLayoutGroup>();
            Assert.That(backpackGrid.cellSize, Is.EqualTo(new Vector2(100f, 100f)));
            Assert.That(backpackGrid.spacing, Is.EqualTo(new Vector2(5f, 5f)));
            Assert.That(backpackGrid.constraintCount, Is.EqualTo(6));
            Assert.That(host.View.PlayerPanel.SlotCountText, Is.Not.Null, "Town shows the same counter");
            Assert.That(host.View.PlayerPanel.SlotCountText.transform.IsChildOf(host.Backpack), Is.True);
        }

        // ---- V4: the counter on the view --------------------------------------------------------------------------------

        [TestCase(0, 30, "0 / 30")]
        [TestCase(13, 30, "13 / 30")]
        [TestCase(30, 30, "30 / 30")]
        [TestCase(7, 24, "7 / 24")]
        public void TheCounter_ShowsOccupiedOverTheGivenCapacity(int occupied, int capacity, string expected)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(SharedScreen));
            _owned.Add(instance);
            RaidLootPanelView panel = instance.GetComponent<RaidInventoryView>().PlayerPanel;
            Assert.That(panel.SlotCountText, Is.Not.Null);

            panel.PresentSlotCount(occupied, capacity);

            Assert.That(panel.SlotCountText.text, Is.EqualTo(expected));
        }

        [Test]
        public void TheCounter_ClearsWhileThePanelHasNoValidContent_AndPanelsWithoutALabelIgnoreIt()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(SharedScreen));
            _owned.Add(instance);
            var view = instance.GetComponent<RaidInventoryView>();

            view.PlayerPanel.PresentSlotCount(5, 30);
            view.PlayerPanel.ClearContent();
            Assert.That(view.PlayerPanel.SlotCountText.text, Is.Empty, "ClearContent empties it");

            view.PlayerPanel.PresentSlotCount(5, 30);
            view.PlayerPanel.ShowUnavailable();
            Assert.That(view.PlayerPanel.SlotCountText.text, Is.Empty, "ShowUnavailable empties it");

            Assert.That(view.ContainerPanel.SlotCountText, Is.Null, "the container panel has no counter");
            Assert.DoesNotThrow(() => view.ContainerPanel.PresentSlotCount(3, 6));
            Assert.DoesNotThrow(() => view.ContainerPanel.ClearSlotCount());
        }

        // ---- V5: NetworkPlayer nested HUD preserves LocalGameplayHud's Raid layout without stale overrides ------------

        [Test]
        public void NetworkPlayer_RaidInventoryColumn_IsOnScreenRightDocked_AndMatchesLocalGameplayHudLayout()
        {
            Host host = Open(NetworkPlayer, looting: false);
            Rect equipment = host.Of(host.Equipment), quick = host.Of(host.QuickSlots), backpack = host.Of(host.Backpack);

            Assert.That(Inside(host.Screen, equipment), Is.True, $"equipment {equipment} must stay inside {host.Screen}");
            Assert.That(Inside(host.Screen, quick), Is.True, $"quick slots {quick} must stay inside {host.Screen}");
            Assert.That(Inside(host.Screen, backpack), Is.True, $"backpack {backpack} must stay inside {host.Screen}");
            Assert.That(equipment.yMin, Is.GreaterThanOrEqualTo(quick.yMax - Eps), "equipment above the quick slots");
            Assert.That(quick.yMin, Is.GreaterThanOrEqualTo(backpack.yMax - Eps), "quick slots above the backpack");
            Assert.That(Overlap(equipment, quick) || Overlap(quick, backpack) || Overlap(equipment, backpack), Is.False, "no two blocks overlap");

            Rect column = host.Column;
            Assert.That(host.Screen.xMax - column.xMax, Is.InRange(0f, DockMargin), "docked to the right edge with a small margin");
            Assert.That(column.width, Is.LessThanOrEqualTo(MaxColumnWidth), "one column, not a spread row");
            Assert.That(Inside(host.Screen, column), Is.True, $"the column {column} fits the 1920x1080 screen {host.Screen}");

            Rect[] quickCells = host.QuickCells.Select(c => host.Of(c.transform)).ToArray();
            for (int i = 0; i < quickCells.Length; i++)
            {
                Assert.That(Inside(quick, quickCells[i]), Is.True, $"QuickSlot{i + 1} {quickCells[i]} must stay inside {quick}");
                if (i > 0)
                    Assert.That(quickCells[i].xMin, Is.GreaterThanOrEqualTo(quickCells[i - 1].xMax - Eps), $"QuickSlot{i + 1} sits right of QuickSlot{i}");
            }
        }

        [Test]
        public void NetworkPlayer_RaidInventoryLooting_ContainerIsOnScreenLeftDocked_AndDisjointFromColumn()
        {
            Host host = Open(NetworkPlayer, looting: true, containerSlots: 39);
            Rect container = host.Of(host.Container);
            Rect column = host.Column;

            Assert.That(Inside(host.Screen, container), Is.True, $"container {container} must stay inside {host.Screen}");
            Assert.That(container.xMin - host.Screen.xMin, Is.InRange(0f, DockMargin), "container docked to the left edge");
            Assert.That(Overlap(container, column), Is.False, "container and right column must not overlap");
        }

        // ---- T1: Dynamic chest/enemy container height ------------------------------------------------------------------

        [Test]
        public void RaidHost_WhileLootingAChest_ContainerShrinksToOneRow_WithoutExcessEmptySpace()
        {
            Host host = Open(GameplayHud, looting: true, containerSlots: 6);
            Rect container = host.Of(host.Container);

            Assert.That(container.height, Is.InRange(220f, 280f), "6-slot chest shrinks to a single 6-cell row");
            Assert.That(container.xMin - host.Screen.xMin, Is.InRange(0f, DockMargin), "docked to the left edge");
            Assert.That(container.center.y, Is.EqualTo(host.Screen.center.y).Within(1f), "vertically centred");
            Assert.That(Inside(host.Screen, container), Is.True);
            Assert.That(Overlap(container, host.Column), Is.False);

            RaidInventorySlotView[] cells = Enumerable.Range(0, host.View.ContainerPanel.AuthoredSlotCount)
                .Select(i => host.View.ContainerPanel.GetAuthoredSlot(i)).Where(c => c.gameObject.activeSelf).ToArray();
            Assert.That(cells, Has.Length.EqualTo(6));
            foreach (RaidInventorySlotView cell in cells)
                Assert.That(Inside(container, host.Of(cell.transform)), Is.True, cell.name);

            Rect header = host.Of(host.Container.Find("ContainerHeader"));
            Rect takeAll = host.Of(host.View.TakeAllButton.transform);
            Rect cellUnion = Union(cells.Select(c => host.Of(c.transform)).ToArray());
            Assert.That(Inside(container, header), Is.True);
            Assert.That(Inside(container, takeAll), Is.True);
            Assert.That(Overlap(takeAll, cellUnion), Is.False, "Tomar todo stays clear of the single row");
            Assert.That(Overlap(header, cellUnion), Is.False, "header stays clear of the single row");
        }

        [Test]
        public void RaidHost_WhileLootingDifferentCapacities_ContainerHeightScalesWithRowCount()
        {
            Host h6Host = Open(GameplayHud, looting: true, containerSlots: 6);
            float h6 = h6Host.Of(h6Host.Container).height;

            Host h12Host = Open(GameplayHud, looting: true, containerSlots: 12);
            float h12 = h12Host.Of(h12Host.Container).height;

            Host h30Host = Open(GameplayHud, looting: true, containerSlots: 30);
            float h30 = h30Host.Of(h30Host.Container).height;

            Host h39Host = Open(GameplayHud, looting: true, containerSlots: 39);
            float h39 = h39Host.Of(h39Host.Container).height;

            Assert.That(h6, Is.LessThan(h12 - 50f), "2 rows taller than 1 row");
            Assert.That(h12, Is.LessThan(h30 - 200f), "5 rows taller than 2 rows");
            Assert.That(h30, Is.LessThan(h39 - 100f), "7 rows taller than 5 rows");
            Assert.That(h39, Is.LessThanOrEqualTo(885f), "39 slots never exceed authored 880+epsilon height");

            foreach (Host host in new[] { h6Host, h12Host, h30Host, h39Host })
            {
                Rect container = host.Of(host.Container);
                RaidInventorySlotView[] cells = Enumerable.Range(0, host.View.ContainerPanel.AuthoredSlotCount)
                    .Select(i => host.View.ContainerPanel.GetAuthoredSlot(i)).Where(c => c.gameObject.activeSelf).ToArray();
                Rect cellUnion = Union(cells.Select(c => host.Of(c.transform)).ToArray());
                Rect takeAll = host.Of(host.View.TakeAllButton.transform);
                Assert.That(Inside(container, cellUnion), Is.True);
                Assert.That(Inside(container, takeAll), Is.True);
                Assert.That(Overlap(takeAll, cellUnion), Is.False);
            }
        }

        [Test]
        public void NetworkPlayer_WhileLootingAChest_ContainerShrinksToOneRow()
        {
            Host host = Open(NetworkPlayer, looting: true, containerSlots: 6);
            Rect container = host.Of(host.Container);

            Assert.That(container.height, Is.InRange(220f, 280f));
            Assert.That(Inside(host.Screen, container), Is.True);
            Assert.That(container.xMin - host.Screen.xMin, Is.InRange(0f, DockMargin));
            Assert.That(Overlap(container, host.Column), Is.False);
        }

        // ---- T3: Mirrored corpse left column (CorpseEquipmentPanel + 30-slot ContainerLootPanel) --------------------

        private static readonly string[] CorpseEquipmentFields =
        {
            "_corpseHelmetView", "_corpseNecklaceView", "_corpseArmorView",
            "_corpseWeaponSetAMainHandView", "_corpseWeaponSetAOffHandView",
            "_corpseGlovesView", "_corpseBootsView",
            "_corpseWeaponSetBMainHandView", "_corpseWeaponSetBOffHandView"
        };

        private static RectTransform CorpseEquipmentRect(Host host)
        {
            Assert.That(host.View.CorpseEquipmentPanelRoot, Is.Not.Null, "CorpseEquipmentPanelRoot must be wired.");
            return (RectTransform)host.View.CorpseEquipmentPanelRoot.transform;
        }

        private static RaidInventorySlotView[] CorpseEquipmentCells(Host host) =>
            CorpseEquipmentFields.Select(f => host.Cell(f)).ToArray();

        [Test]
        public void RaidHost_WhileLootingAPlayerCorpse_ShowsCorpseEquipmentAboveThirtySlotBackpack_OnLeftColumn()
        {
            Host host = Open(GameplayHud, looting: true, containerSlots: 30);
            host.View.SetContainerCorpseMode(true);
            Assert.That(host.View.ContainerPanel.EnsureSlotCount(30), Is.True);
            host.Layout();

            RectTransform corpseEquipmentRt = CorpseEquipmentRect(host);
            Assert.That(corpseEquipmentRt.gameObject.activeInHierarchy, Is.True, "corpse equipment must appear in corpse mode");
            Assert.That(host.View.HasCorpseEquipmentSlots, Is.True);

            Rect corpseEquipment = host.Of(corpseEquipmentRt);
            Rect backpack = host.Of(host.Container);

            Assert.That(corpseEquipment.xMin - host.Screen.xMin, Is.InRange(0f, DockMargin), "corpse equipment docked left");
            Assert.That(backpack.xMin, Is.EqualTo(corpseEquipment.xMin).Within(1f), "corpse backpack aligns to same left edge");
            Assert.That(backpack.width, Is.EqualTo(corpseEquipment.width).Within(1f), "both left panels share the same width");
            Assert.That(corpseEquipment.width, Is.EqualTo(592f).Within(1f), "mirrors player column width");
            Assert.That(corpseEquipment.yMin, Is.GreaterThanOrEqualTo(backpack.yMax - Eps), "corpse equipment sits cleanly above corpse backpack");
            Assert.That(Inside(host.Screen, corpseEquipment), Is.True, $"corpse equipment {corpseEquipment} stays on screen");
            Assert.That(Inside(host.Screen, backpack), Is.True, $"corpse backpack {backpack} stays on screen");
            Assert.That(Overlap(corpseEquipment, backpack), Is.False, "corpse equipment and backpack never overlap");
            Assert.That(Overlap(corpseEquipment, host.Column), Is.False, "never overlaps right player column");
            Assert.That(Overlap(backpack, host.Column), Is.False, "never overlaps right player column");

            RaidInventorySlotView[] eqCells = CorpseEquipmentCells(host);
            Assert.That(eqCells, Has.Length.EqualTo(9));
            foreach (RaidInventorySlotView cell in eqCells)
            {
                Rect cellRect = host.Of(cell.transform);
                Assert.That(Inside(host.Screen, cellRect), Is.True, cell.name);
                Assert.That(Inside(corpseEquipment, cellRect), Is.True, cell.name);
            }

            Rect helmet = host.Of(host.Cell("_corpseHelmetView").transform);
            Rect armor = host.Of(host.Cell("_corpseArmorView").transform);
            Rect necklace = host.Of(host.Cell("_corpseNecklaceView").transform);
            Rect necklaceWrapper = host.Of(host.Cell("_corpseNecklaceView").transform.parent);
            Assert.That(necklaceWrapper.center.x, Is.EqualTo(helmet.center.x).Within(Eps));
            Assert.That(necklaceWrapper.center.x, Is.EqualTo(armor.center.x).Within(Eps));
            Assert.That(necklaceWrapper.center.y, Is.LessThan(helmet.center.y));
            Assert.That(necklaceWrapper.center.y, Is.GreaterThan(armor.center.y));
            Assert.That(necklace.width, Is.GreaterThan(necklace.height), "corpse necklace frame keeps wide rectangle");

            RaidInventorySlotView[] bagCells = Enumerable.Range(0, host.View.ContainerPanel.AuthoredSlotCount)
                .Select(i => host.View.ContainerPanel.GetAuthoredSlot(i)).Where(c => c.gameObject.activeSelf).ToArray();
            Assert.That(bagCells, Has.Length.EqualTo(30), "corpse backpack displays all 30 slots");
            Rect bagUnion = Union(bagCells.Select(c => host.Of(c.transform)).ToArray());
            Assert.That(Inside(backpack, bagUnion), Is.True);
            Rect takeAll = host.Of(host.View.TakeAllButton.transform);
            Assert.That(Inside(backpack, takeAll), Is.True);
            Assert.That(Overlap(takeAll, bagUnion), Is.False);
        }

        [Test]
        public void NetworkPlayer_WhileLootingAPlayerCorpse_ShowsCorpseEquipmentAboveBackpack_OnScreen()
        {
            Host host = Open(NetworkPlayer, looting: true, containerSlots: 30);
            host.View.SetContainerCorpseMode(true);
            Assert.That(host.View.ContainerPanel.EnsureSlotCount(30), Is.True);
            host.Layout();

            Rect corpseEquipment = host.Of(CorpseEquipmentRect(host));
            Rect backpack = host.Of(host.Container);
            Assert.That(host.View.CorpseEquipmentPanelRoot.activeInHierarchy, Is.True);
            Assert.That(corpseEquipment.yMin, Is.GreaterThanOrEqualTo(backpack.yMax - Eps));
            Assert.That(Inside(host.Screen, corpseEquipment), Is.True);
            Assert.That(Inside(host.Screen, backpack), Is.True);
            Assert.That(Overlap(corpseEquipment, host.Column), Is.False);
            Assert.That(Overlap(backpack, host.Column), Is.False);
        }

        [Test]
        public void RaidHost_SwitchingFromCorpseToChest_HidesCorpseEquipment_AndShrinksContainerToChestRows()
        {
            Host host = Open(GameplayHud, looting: true, containerSlots: 30);
            host.View.SetContainerCorpseMode(true);
            Assert.That(host.View.ContainerPanel.EnsureSlotCount(30), Is.True);
            host.Layout();
            Assert.That(CorpseEquipmentRect(host).gameObject.activeInHierarchy, Is.True);

            host.View.SetContainerCorpseMode(false);
            Assert.That(host.View.ContainerPanel.EnsureSlotCount(6), Is.True);
            host.Layout();

            Assert.That(host.View.CorpseEquipmentPanelRoot.activeSelf, Is.False, "chest mode hides corpse equipment");
            Rect chest = host.Of(host.Container);
            Assert.That(chest.width, Is.EqualTo(660f).Within(1f), "restores authored chest width");
            Assert.That(chest.height, Is.InRange(220f, 280f), "shrinks to 1 row for 6-slot chest");
            Assert.That(chest.center.y, Is.EqualTo(host.Screen.center.y).Within(1f), "restores vertical centering");
            Assert.That(Inside(host.Screen, chest), Is.True);
            RaidInventorySlotView[] cells = Enumerable.Range(0, host.View.ContainerPanel.AuthoredSlotCount)
                .Select(i => host.View.ContainerPanel.GetAuthoredSlot(i)).Where(c => c.gameObject.activeSelf).ToArray();
            Assert.That(cells, Has.Length.EqualTo(6));
            Rect cellUnion = Union(cells.Select(c => host.Of(c.transform)).ToArray());
            Assert.That(Inside(chest, cellUnion), Is.True);
            Assert.That(Overlap(host.Of(host.View.TakeAllButton.transform), cellUnion), Is.False);
            Assert.That(Overlap(host.Of(host.Container.Find("ContainerHeader")), cellUnion), Is.False);
        }
    }
}
#endif

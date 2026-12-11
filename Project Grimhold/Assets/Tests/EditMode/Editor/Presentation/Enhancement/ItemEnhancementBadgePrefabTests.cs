#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Tests.PlayMode.Presentation.Enhancement;
using Object = UnityEngine.Object;
using static Tests.PlayMode.Presentation.Enhancement.EnhancementItemFixture;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): no slot cell prefab bakes effect layers; every cell references the one effects prefab,
    /// which holds the layers wired to the shared profile and badge style. The first enhanced item of a cell creates them around its
    /// icon in the draw order, placed on whole pixels, with no socket row and no text. Reads the real prefab assets.
    /// </summary>
    public sealed class ItemEnhancementBadgePrefabTests
    {
        private const string ProfilePath = "Assets/Data/Presentation/EquipmentEnhancementProfile.asset";
        private const string SlotPrefab = "Assets/Prefabs/UI/RaidInventorySlot.prefab";
        private const string EffectsPath = "Assets/Prefabs/UI/ItemEnhancementEffects.prefab";
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";

        // Every prefab that holds slot cells (the Raid and Town backpack, loot containers, stash and loadout, paperdoll).
        private static readonly string[] CellPrefabs =
        {
            SlotPrefab,
            "Assets/Prefabs/UI/StashInventory.prefab",
            "Assets/Prefabs/UI/RaidInventoryScreen.prefab",
            "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab",
            "Assets/Prefabs/UI/PlayerUI/PlayerInventoryPanel.prefab",
            "Assets/Prefabs/UI/PlayerUI/EquipmentPanel.prefab",
            "Assets/Prefabs/UI/PlayerUI/ContainerLootPanel.prefab"
        };

        // The avatar nests the HUD: it must not bake effect layers into the cells either.
        private static readonly string[] NoEffectPrefabs = CellPrefabs.Append("Assets/Prefabs/NetworkPlayer.prefab").ToArray();

        private readonly List<Object> _created = new();
        private EnhancementItemFixture _fixture;

        [SetUp]
        public void SetUp() => _fixture = new EnhancementItemFixture();

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
            _fixture.Dispose();
        }

        private static ItemEnhancementBadgeView LoadEffects() => AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeView>(EffectsPath);

        private static string[] ChildNames(Transform parent) => Enumerable.Range(0, parent.childCount).Select(index => parent.GetChild(index).name).ToArray();

        // A real record of a graded, imbued weapon with four socketed gems: every layer and the frame have something to draw.
        private RaidInventorySlotData Enhanced(Sprite icon = null, WeaponScalingGrade grade = WeaponScalingGrade.S, ImbueElement imbue = ImbueElement.Fire,
            WeaponGemSocket[] sockets = null)
        {
            // The cell draws the icon of its definition: give the fixture sword the sprite under test.
            if (icon != null)
                typeof(LootDefinition).GetField("_icon", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_fixture.Sword, icon);
            return RaidInventorySlotData.CreateInventorySlot(new LootEntry(_fixture.Sword.LootId, 1), _fixture.Sword, icon ?? _fixture.Icon, 0, 1,
                RaidLootOrigin.Dungeon,
                _fixture.WeaponRecord(grade, imbue, sockets ?? new[] { Gem(GemType.Mana), Gem(GemType.Fortitude), Gem(GemType.Agility), Gem(GemType.Focus) }),
                null, _fixture.Catalog);
        }

        private static IEnumerable<Image> Layers(ItemEnhancementBadgeView badge)
        {
            yield return badge.AuraImage;
            yield return badge.OrbitBackImage;
            yield return badge.OrbitFrontImage;
            yield return badge.FxImage;
            yield return badge.ApplyImage;
            for (int corner = 0; corner < 4; corner++) yield return badge.GetCornerImage(corner);
        }

        // ---- the prefabs bake nothing, the cells reference the one effects prefab (A1, A2) -----------------------------

        [TestCaseSource(nameof(NoEffectPrefabs))]
        public void NoPrefabBakesAnEffectLayer_AnywhereInItsCells(string path)
        {
            GameObject root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(root.GetComponentsInChildren<ItemEnhancementGlow>(true), Is.Empty, path + ": no baked effect layer");
            Assert.That(root.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Is.Empty, path + ": no baked badge view");
            foreach (RaidInventorySlotView cell in root.GetComponentsInChildren<RaidInventorySlotView>(true))
            {
                foreach (Transform part in cell.GetComponentsInChildren<Transform>(true))
                    Assert.That(part.name, Does.Not.StartWith("Enhancement"), $"{path}: {cell.name}/{part.name}");
            }
        }

        [TestCaseSource(nameof(CellPrefabs))]
        public void EveryCell_ReferencesTheOneSharedEffectsPrefab(string path)
        {
            ItemEnhancementBadgeView effects = LoadEffects();
            Assert.That(effects, Is.Not.Null, EffectsPath);
            GameObject root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            RaidInventorySlotView[] cells = root.GetComponentsInChildren<RaidInventorySlotView>(true);
            Assert.That(cells, Is.Not.Empty, path);

            foreach (RaidInventorySlotView cell in cells)
            {
                SerializedProperty reference = new SerializedObject(cell).FindProperty("_enhancementEffectsPrefab");
                Assert.That(reference, Is.Not.Null, $"{path}: {cell.name} declares the effects prefab reference");
                Assert.That(reference.objectReferenceValue, Is.SameAs(effects), $"{path}: {cell.name} references the shared effects prefab");
            }
        }

        [Test]
        public void TheEffectsPrefab_HoldsOneBadgeView_NineLayers_AndTheSharedProfileAndStyle()
        {
            ItemEnhancementBadgeView badge = LoadEffects();
            Assert.That(badge, Is.Not.Null, EffectsPath);
            GameObject root = badge.gameObject;
            Assert.That(root.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1), "exactly one badge view");
            Assert.That(root.GetComponentsInChildren<ItemEnhancementGlow>(true), Has.Length.EqualTo(9), "five layers and four corners");
            Assert.That(root.GetComponentsInChildren<TMP_Text>(true), Is.Empty, "no text");
            Assert.That(root.activeSelf, Is.False, "the badge root starts hidden");
            Assert.That(badge.Profile, Is.SameAs(AssetDatabase.LoadAssetAtPath<EquipmentEnhancementProfile>(ProfilePath)), "the shared profile");
            Assert.That(badge.Style, Is.SameAs(AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeStyle>(ItemEnhancementBadgeStyleTests.StylePath)), "the shared style");

            Image[] layers = Layers(badge).ToArray();
            Assert.That(layers, Has.Length.EqualTo(9));
            Assert.That(layers.Distinct().Count(), Is.EqualTo(9), "nine distinct layers");
            foreach (Image layer in layers)
            {
                Assert.That(layer, Is.Not.Null);
                Assert.That(layer.transform.IsChildOf(root.transform), Is.True, $"{layer.name} belongs to the effects prefab");
                Assert.That(layer.GetComponent<ItemEnhancementGlow>(), Is.Not.Null, $"{layer.name} carries its effect");
                Assert.That(layer.gameObject.activeSelf, Is.False, $"{layer.name} starts hidden");
                Assert.That(layer.raycastTarget, Is.False, $"{layer.name} never catches the pointer");
                Assert.That(layer.name, Does.StartWith("Enhancement"), layer.name);
            }

            foreach (Transform part in root.GetComponentsInChildren<Transform>(true))
            {
                if (part == root.transform) continue;
                Assert.That(part.name, Does.Not.Contain("Socket"), part.name);
                Assert.That(part.name, Does.Not.Contain("Gem"), part.name);
                Assert.That(part.name, Does.Not.Contain("Seal"), part.name);
            }
        }

        // ---- on demand: the first enhanced item creates the layers around the icon, in the draw order (A5) ----------

        [TestCaseSource(nameof(CellPrefabs))]
        public void OnceCreated_TheLayersSitInDrawOrderAroundTheIcon_WithoutTouchingTheOtherChildren(string path)
        {
            GameObject canvas = NewCanvas();
            GameObject instance = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path), canvas.transform, false);
            RaidInventorySlotView[] cells = instance.GetComponentsInChildren<RaidInventorySlotView>(true);
            Assert.That(cells, Is.Not.Empty, path);

            foreach (RaidInventorySlotView cell in cells)
            {
                string where = $"{path}: {cell.name}";
                var icon = (Image)new SerializedObject(cell).FindProperty("_icon").objectReferenceValue;
                string[] before = ChildNames(cell.transform);
                Assert.That(cell.EnhancementBadge, Is.Null, where + " starts without effects");
                Assert.That(cell.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Is.Empty, where + " owns no badge view yet");

                cell.Present(Enhanced());

                ItemEnhancementBadgeView badge = cell.EnhancementBadge;
                Assert.That(badge, Is.Not.Null, where + " created its effects for an enhanced item");
                Assert.That(cell.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1), where);
                Assert.That(cell.GetComponentsInChildren<ItemEnhancementGlow>(true), Has.Length.EqualTo(9), where);
                Assert.That(cell.transform.childCount, Is.EqualTo(before.Length + 6), where + " adds the five layers and the frame root");
                foreach (Component part in new Component[] { badge, badge.AuraImage, badge.OrbitBackImage, badge.OrbitFrontImage, badge.FxImage, badge.ApplyImage })
                    Assert.That(part.transform.parent, Is.SameAs(cell.transform), $"{where} {part.name} is a direct child of the cell");
                for (int corner = 0; corner < 4; corner++)
                    Assert.That(badge.GetCornerImage(corner).transform.parent, Is.SameAs(badge.transform), $"{where} corner {corner} belongs to the frame root");

                int Index(Component component) => component.transform.GetSiblingIndex();
                Assert.That(Index(badge.AuraImage), Is.LessThan(Index(badge.OrbitBackImage)), where + " aura under the orbit");
                Assert.That(Index(badge.OrbitBackImage), Is.LessThan(Index(icon)), where + " the orbit gems of the upper half draw behind the item");
                Assert.That(Index(icon), Is.LessThan(Index(badge.OrbitFrontImage)), where + " the lower half draws in front of it");
                Assert.That(Index(badge.OrbitFrontImage), Is.LessThan(Index(badge.FxImage)), where);
                Assert.That(Index(badge.FxImage), Is.LessThan(Index(badge)), where + " the item effects under the frame ornaments");
                Assert.That(Index(badge), Is.LessThan(Index(badge.ApplyImage)), where + " the apply ring on top of everything");
                Assert.That(Index(badge.ApplyImage), Is.EqualTo(cell.transform.childCount - 1), where + " the apply ring is the last sibling");
                Assert.That(Index(badge.AuraImage), Is.EqualTo(Index(icon) - 2), where + " the two behind layers sit right before the icon");
                foreach (Transform sibling in new[] { ((Component)new SerializedObject(cell).FindProperty("_nameText").objectReferenceValue)?.transform,
                             ((Component)new SerializedObject(cell).FindProperty("_amountText").objectReferenceValue)?.transform })
                {
                    if (sibling == null || sibling.parent != cell.transform) continue;
                    Assert.That(Index(sibling), Is.GreaterThan(Index(icon)).And.LessThan(Index(badge.OrbitFrontImage)),
                        $"{where} {sibling.name} keeps its place between the icon and the front layers");
                }

                var created = new HashSet<Transform>
                {
                    badge.transform, badge.AuraImage.transform, badge.OrbitBackImage.transform, badge.OrbitFrontImage.transform,
                    badge.FxImage.transform, badge.ApplyImage.transform
                };
                string[] after = Enumerable.Range(0, cell.transform.childCount).Select(index => cell.transform.GetChild(index))
                    .Where(child => !created.Contains(child)).Select(child => child.name).ToArray();
                Assert.That(after, Is.EqualTo(before), where + " the existing children keep their relative order");
                Assert.That(icon.transform.childCount, Is.Zero, where + " the icon keeps no children, so the integer fit still applies");
            }

            Object.DestroyImmediate(canvas);
        }

        [TestCaseSource(nameof(CellPrefabs))]
        public void TheIconKeepsNoChildren_SoTheIntegerFitStillApplies(string path)
        {
            GameObject root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            foreach (RaidInventorySlotView cell in root.GetComponentsInChildren<RaidInventorySlotView>(true))
            {
                var icon = (Image)new SerializedObject(cell).FindProperty("_icon").objectReferenceValue;
                Assert.That(icon.transform.childCount, Is.Zero, $"{path}: {cell.name}");
            }
        }

        [TestCase(64f, 64f, 1)]
        [TestCase(100f, 100f, 2)]
        [TestCase(110f, 110f, 2)]
        [TestCase(125f, 125f, 2)]
        [TestCase(150f, 96f, 2)]
        [TestCase(200f, 200f, 3)]
        [TestCase(600f, 600f, 4)]
        [TestCase(0f, 0f, 1)]
        public void ThePixelScale_IsTheWholeNumberOfCanvasPixelsPerNativeSlotPixel(float width, float height, int expected)
        {
            Assert.That(ItemEnhancementBadgeView.ComputePixelScale(new Vector2(width, height)), Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(CellPrefabs))]
        public void AtTheRealCellSizes_EveryLayerLandsOnWholePixels_CenteredOnTheItem(string path)
        {
            var sizes = new HashSet<Vector2>();
            GameObject canvas = NewCanvas();
            GameObject instance = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path), canvas.transform, false);
            var rootRect = (RectTransform)instance.transform;
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.sizeDelta = Vector2.zero;
            instance.SetActive(true);
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(rootRect);
            foreach (LayoutGroup group in instance.GetComponentsInChildren<LayoutGroup>(true)) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)group.transform);
            Sprite sword = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath) is { } catalog && catalog.TryGet("arming_sword", out LootDefinition definition) ? definition.Icon : null;
            Assert.That(sword, Is.Not.Null, "a real item icon to place the layers around");
            RaidInventorySlotData rich = Enhanced(sword);
            int checkedCells = 0;

            foreach (RaidInventorySlotView cell in instance.GetComponentsInChildren<RaidInventorySlotView>(true))
            {
                var cellRect = (RectTransform)cell.transform;
                if (cellRect.rect.width < 32f || cellRect.rect.height < 32f) continue;
                sizes.Add(cellRect.rect.size);
                var icon = (Image)new SerializedObject(cell).FindProperty("_icon").objectReferenceValue;
                cell.Present(rich);
                cell.OnPointerEnter(new PointerEventData(null));
                ItemEnhancementBadgeView badge = cell.EnhancementBadge;
                Assert.That(badge, Is.Not.Null, $"{path}: {cell.name} created its effects");
                Assert.That(badge.IsHighlighted, Is.True, $"{path}: {cell.name} hovered");
                int k = badge.PixelScale;
                string where = $"{path}: {cell.name} {cellRect.rect.size} k={k}";
                Assert.That(k, Is.EqualTo(ItemEnhancementBadgeView.ComputePixelScale(cellRect.rect.size)), where);

                for (int corner = 0; corner < 4; corner++)
                {
                    RectTransform part = badge.GetCornerImage(corner).rectTransform;
                    AssertWhole(part.anchoredPosition.x, k, where + $" corner {corner} x");
                    AssertWhole(part.anchoredPosition.y, k, where + $" corner {corner} y");
                    AssertWhole(part.sizeDelta.x, k, where + $" corner {corner} width");
                    AssertWhole(part.sizeDelta.y, k, where + $" corner {corner} height");
                    Rect bounds = RectIn(cell.transform, part);
                    Assert.That(cellRect.rect.Contains(bounds.min + Vector2.one * 0.01f) && cellRect.rect.Contains(bounds.max - Vector2.one * 0.01f), Is.True,
                        $"{where} corner {corner} {bounds} stays inside the cell");
                }

                float grid = badge.GridPx;
                Assert.That(grid, Is.GreaterThanOrEqualTo(1f), where);
                Vector2 iconCenter = cell.transform.InverseTransformPoint(icon.rectTransform.TransformPoint(icon.rectTransform.rect.center));
                badge.PlayApply(GemType.Mana, icon);
                foreach (Image layer in new[] { badge.OrbitBackImage, badge.OrbitFrontImage, badge.FxImage, badge.ApplyImage })
                {
                    Assert.That(layer.gameObject.activeSelf, Is.True, $"{where} {layer.name} is showing");
                    RectTransform part = layer.rectTransform;
                    AssertWhole(part.anchoredPosition.x, 1, where + $" {layer.name} x");
                    AssertWhole(part.anchoredPosition.y, 1, where + $" {layer.name} y");
                    AssertWhole(part.sizeDelta.x, grid, where + $" {layer.name} width");
                    AssertWhole(part.sizeDelta.y, grid, where + $" {layer.name} height");
                    Rect bounds = RectIn(cell.transform, part);
                    Assert.That(Vector2.Distance(bounds.center, iconCenter), Is.LessThanOrEqualTo(0.75f), $"{where} {layer.name} is centered on the item");
                }

                Assert.That(badge.FxImage.sprite, Is.SameAs(sword), where + " the effect layer samples the item sprite");
                checkedCells++;
            }

            Assert.That(checkedCells, Is.GreaterThan(0), path);
            TestContext.Out.WriteLine($"{path}: {checkedCells} cells, sizes {string.Join(", ", sizes.Select(size => size.ToString()))}");
            Object.DestroyImmediate(canvas);
        }

        [Test]
        public void TheCornerOrnaments_SitInsideTheSlotBorder_MirroredFromTheTopLeftSprite()
        {
            GameObject canvas = NewCanvas();
            RaidInventorySlotView cell = NewCell(canvas, 100f);
            cell.Present(Enhanced(null, WeaponScalingGrade.B, ImbueElement.None, new WeaponGemSocket[0]));
            ItemEnhancementBadgeView badge = cell.EnhancementBadge;
            Assert.That(badge, Is.Not.Null, "a graded item creates the frame");
            var cellRect = (RectTransform)cell.transform;

            Rect topLeft = RectIn(cell.transform, badge.GetCornerImage(0).rectTransform);
            Rect topRight = RectIn(cell.transform, badge.GetCornerImage(1).rectTransform);
            Rect bottomLeft = RectIn(cell.transform, badge.GetCornerImage(2).rectTransform);
            Rect bottomRight = RectIn(cell.transform, badge.GetCornerImage(3).rectTransform);

            Assert.That(topLeft.xMin, Is.GreaterThanOrEqualTo(cellRect.rect.xMin + 8f - 0.01f), "inside the 8 px frame border");
            Assert.That(topLeft.yMax, Is.LessThanOrEqualTo(cellRect.rect.yMax - 8f + 0.01f));
            Assert.That(topRight.xMax, Is.EqualTo(-topLeft.xMin).Within(0.01f));
            Assert.That(topRight.yMax, Is.EqualTo(topLeft.yMax).Within(0.01f));
            Assert.That(bottomLeft.yMin, Is.EqualTo(-topLeft.yMax).Within(0.01f));
            Assert.That(bottomRight.xMax, Is.EqualTo(-topLeft.xMin).Within(0.01f));
            Assert.That(bottomRight.yMin, Is.EqualTo(-topLeft.yMax).Within(0.01f));
            Assert.That(badge.GetCornerImage(1).rectTransform.localScale.x, Is.EqualTo(-1f));
            Assert.That(badge.GetCornerImage(2).rectTransform.localScale.y, Is.EqualTo(-1f));
            Assert.That(badge.GetCornerImage(3).rectTransform.localScale, Is.EqualTo(new Vector3(-1f, -1f, 1f)));
            Assert.That(badge.GetCornerImage(0).rectTransform.localScale, Is.EqualTo(Vector3.one));
            Object.DestroyImmediate(canvas);
        }

        // ---- helpers ----------------------------------------------------------------------------------------------

        private static GameObject NewCanvas() =>
            new("BadgePrefabCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));

        private RaidInventorySlotView NewCell(GameObject canvas, float size)
        {
            GameObject instance = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(SlotPrefab), canvas.transform, false);
            var rect = (RectTransform)instance.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(size, size);
            return instance.GetComponent<RaidInventorySlotView>();
        }

        private static void AssertWhole(float value, float scale, string label)
        {
            float units = value / scale;
            Assert.That(Mathf.Abs(units - Mathf.Round(units)), Is.LessThan(1e-3f), $"{label} = {value} is not a multiple of {scale}");
        }

        /// <summary>The bounds of <paramref name="rect"/> (rotation and mirroring included) in the local space of <paramref name="space"/>.</summary>
        private static Rect RectIn(Transform space, RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 min = space.InverseTransformPoint(corners[0]);
            Vector2 max = min;
            for (int index = 1; index < 4; index++)
            {
                Vector2 corner = space.InverseTransformPoint(corners[index]);
                min = Vector2.Min(min, corner);
                max = Vector2.Max(max, corner);
            }

            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
    }
}
#endif

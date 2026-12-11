#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static Tests.PlayMode.Presentation.Enhancement.EnhancementItemFixture;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the effect layers are created ON DEMAND from the one shared effects prefab. A cell that
    /// is empty or only ever shows plain items instantiates nothing; the first enhanced item (or socketing ceremony) creates the
    /// layers once, the cell keeps and reuses them, and they take the draw order around the icon without touching its other children.
    /// </summary>
    public sealed class RaidInventorySlotLazyEffectsTests
    {
        private const string SlotPrefab = "Assets/Prefabs/UI/RaidInventorySlot.prefab";
        private const string EffectsPath = "Assets/Prefabs/UI/ItemEnhancementEffects.prefab";

        private readonly List<GameObject> _roots = new();
        private EnhancementItemFixture _fixture;
        private RaidInventorySlotView _slot;
        private string[] _plainChildren;

        [SetUp]
        public void SetUp()
        {
            _fixture = new EnhancementItemFixture();
            _slot = NewSlot();
            _plainChildren = ChildNames(_slot.transform);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject root in _roots) Object.DestroyImmediate(root);
            _roots.Clear();
            _fixture.Dispose();
        }

        private RaidInventorySlotView NewSlot()
        {
            var canvas = new GameObject("LazyCanvas", typeof(RectTransform), typeof(Canvas));
            _roots.Add(canvas);
            GameObject instance = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(SlotPrefab), canvas.transform, false);
            ((RectTransform)instance.transform).sizeDelta = new Vector2(110f, 110f);
            return instance.GetComponent<RaidInventorySlotView>();
        }

        private static string[] ChildNames(Transform parent) =>
            Enumerable.Range(0, parent.childCount).Select(index => parent.GetChild(index).name).ToArray();

        private static T Field<T>(RaidInventorySlotView slot, string name) where T : class =>
            (T)typeof(RaidInventorySlotView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(slot);

        private RaidInventorySlotData Weapon(WeaponScalingGrade grade, ImbueElement imbue, params WeaponGemSocket[] sockets) =>
            RaidInventorySlotData.CreateInventorySlot(new LootEntry(_fixture.Sword.LootId, 1), _fixture.Sword, _fixture.Icon, 0, 1,
                RaidLootOrigin.Dungeon, _fixture.WeaponRecord(grade, imbue, sockets), null, _fixture.Catalog);

        private RaidInventorySlotData Enhanced() => Weapon(WeaponScalingGrade.S, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude));

        private RaidInventorySlotData OtherEnhanced() => Weapon(WeaponScalingGrade.B, ImbueElement.Ice, Gem(GemType.Focus));

        private RaidInventorySlotData Plain() =>
            RaidInventorySlotData.Create(new LootEntry(_fixture.Coin.LootId, 3), _fixture.Coin, _fixture.Icon, null, null, _fixture.Catalog);

        private RaidInventorySlotData PlainArmorWithEmptySockets() =>
            RaidInventorySlotData.CreateInventorySlot(new LootEntry(_fixture.Chest.LootId, 1), _fixture.Chest, _fixture.Icon, 0, 1,
                RaidLootOrigin.Dungeon, _fixture.PieceRecord(GemSocketPieceKind.Chest, 0, ImbueElement.None, default, default, default), null, _fixture.Catalog);

        private void AssertNothingCreated(RaidInventorySlotView slot, string because)
        {
            Assert.That(slot.EnhancementBadge, Is.Null, because);
            Assert.That(slot.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Is.Empty, because);
            Assert.That(slot.GetComponentsInChildren<ItemEnhancementGlow>(true), Is.Empty, because);
            Assert.That(ChildNames(slot.transform), Is.EqualTo(_plainChildren), because + ": the cell keeps its authored children only");
        }

        // ---- nothing to draw: nothing is instantiated ----------------------------------------------------------------------

        [Test]
        public void ACellThatWasNeverPresented_HoldsTheAuthoredChildrenOnly_AndTheEffectsPrefabReference()
        {
            Assert.That(_plainChildren, Is.EqualTo(new[] { "Icon", "Name", "Amount" }), "no baked effect layer");
            AssertNothingCreated(_slot, "a fresh cell");
            var prefab = Field<ItemEnhancementBadgeView>(_slot, "_enhancementEffectsPrefab");
            Assert.That(prefab, Is.Not.Null, "the cell references the effects prefab");
            Assert.That(prefab, Is.SameAs(AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeView>(EffectsPath)));
        }

        [Test]
        public void AnEmptyCell_InEveryEmptyPath_CreatesNothing()
        {
            _slot.Present(RaidInventorySlotData.EmptyInventorySlot(0, 1));
            AssertNothingCreated(_slot, "an empty inventory cell");

            _slot.Present(RaidInventorySlotData.Empty);
            _slot.Clear();
            _slot.PresentEquipmentSlot(EquipmentSlot.Armor, RaidInventorySlotData.Empty, false, false);
            _slot.PresentEquipmentSlot(EquipmentSlot.Armor, Enhanced(), false, false, isBlocked: true);
            _slot.PresentQuickSlot(0, true, _fixture.Coin.LootId, _fixture.Icon, "coin", 2, true);
            _slot.OnPointerEnter(new PointerEventData(null));
            AssertNothingCreated(_slot, "empty, cleared, reserved and quick-slot cells, even hovered");
        }

        [Test]
        public void PlainItems_CreateNothing_EvenHoveredPickedOrRefreshedManyTimes()
        {
            for (int repeat = 0; repeat < 3; repeat++) _slot.Present(Plain());
            _slot.Present(PlainArmorWithEmptySockets());
            _slot.OnPointerEnter(new PointerEventData(null));
            _slot.SetInteraction(true, true);
            _slot.PresentEquipmentSlot(EquipmentSlot.Armor, PlainArmorWithEmptySockets(), true, true);

            AssertNothingCreated(_slot, "plain items and unused sockets");
        }

        [Test]
        public void ACeremonyOnAnEmptyCell_CreatesNothing()
        {
            _slot.PlayEnhancementApply(GemType.Mana);
            AssertNothingCreated(_slot, "a cell that was never presented");

            _slot.Present(RaidInventorySlotData.EmptyInventorySlot(0, 1));
            _slot.PlayEnhancementApply(GemType.Mana);
            AssertNothingCreated(_slot, "an empty cell has nothing to put the ring around");
        }

        // ---- the first enhanced item creates the layers once ----------------------------------------------------------------

        [Test]
        public void TheFirstEnhancedItem_CreatesExactlyOneInstance_OfFiveLayersAndTheFrameRoot()
        {
            _slot.Present(Enhanced());

            ItemEnhancementBadgeView badge = _slot.EnhancementBadge;
            Assert.That(badge, Is.Not.Null);
            Assert.That(_slot.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1));
            Assert.That(_slot.GetComponentsInChildren<ItemEnhancementGlow>(true), Has.Length.EqualTo(9), "five layers and four frame corners");
            Assert.That(_slot.transform.childCount, Is.EqualTo(_plainChildren.Length + 6), "five layers and the frame root, all children of the cell");
            Assert.That(badge.name, Does.Not.Contain("(Clone)"));
            Assert.That(badge.IsShowing, Is.True);
            Assert.That(badge.Profile, Is.SameAs(AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeView>(EffectsPath).Profile), "the shared profile, no second copy");
        }

        [Test]
        public void RepresentingEnhancedItems_ReusesTheInstance_NeverCreatingAnotherOne()
        {
            _slot.Present(Enhanced());
            ItemEnhancementBadgeView first = _slot.EnhancementBadge;
            int children = _slot.transform.childCount;

            _slot.Present(Enhanced());
            _slot.Present(OtherEnhanced());
            _slot.OnPointerEnter(new PointerEventData(null));
            _slot.PlayEnhancementApply(GemType.Mana);
            _slot.PresentEquipmentSlot(EquipmentSlot.WeaponSetAMainHand, Enhanced(), true, true);

            Assert.That(_slot.EnhancementBadge, Is.SameAs(first));
            Assert.That(_slot.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1));
            Assert.That(_slot.transform.childCount, Is.EqualTo(children));
        }

        [Test]
        public void APlainItemAfterwards_HidesTheInstance_WithoutDestroyingIt()
        {
            _slot.Present(Enhanced());
            ItemEnhancementBadgeView first = _slot.EnhancementBadge;
            Image fx = first.FxImage;

            _slot.Present(Plain());

            Assert.That(_slot.EnhancementBadge, Is.SameAs(first), "kept, not destroyed");
            Assert.That(first != null && fx != null, Is.True, "the Unity objects are alive");
            Assert.That(first.IsShowing, Is.False);
            Assert.That(fx.gameObject.activeSelf, Is.False);
            Assert.That(_slot.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1));

            _slot.Present(Enhanced());
            Assert.That(_slot.EnhancementBadge, Is.SameAs(first), "shown again by the same instance");
            Assert.That(first.IsShowing, Is.True);
            Assert.That(fx.gameObject.activeSelf, Is.True);
        }

        [Test]
        public void ClearingTheCell_HidesTheInstance_WithoutDestroyingIt()
        {
            _slot.Present(Enhanced());
            ItemEnhancementBadgeView first = _slot.EnhancementBadge;

            _slot.Clear();

            Assert.That(_slot.EnhancementBadge, Is.SameAs(first));
            Assert.That(first != null, Is.True);
            Assert.That(first.IsShowing, Is.False);
            Assert.That(first.FxImage.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void EachCell_CreatesItsOwnInstance_OnlyWhenItHoldsAnEnhancedItem()
        {
            RaidInventorySlotView other = NewSlot();

            _slot.Present(Enhanced());
            other.Present(Plain());

            Assert.That(_slot.EnhancementBadge, Is.Not.Null);
            Assert.That(other.EnhancementBadge, Is.Null, "the neighbour cell holds a plain item");
            other.Present(OtherEnhanced());
            Assert.That(other.EnhancementBadge, Is.Not.Null.And.Not.SameAs(_slot.EnhancementBadge));
        }

        // ---- a clone of a live cell (RaidLootPanelView.EnsureSlotCount clones its first authored cell) ------------------

        [Test]
        public void ACloneOfACellThatCreatedItsEffects_OwnsItsOwnCopy_AndNeverCreatesASecondSet()
        {
            _slot.Present(Enhanced());
            ItemEnhancementBadgeView source = _slot.EnhancementBadge;

            RaidInventorySlotView clone = Object.Instantiate(_slot, _slot.transform.parent);

            ItemEnhancementBadgeView copy = clone.EnhancementBadge;
            Assert.That(copy, Is.Not.Null, "the clone knows the layers it was copied with");
            Assert.That(copy, Is.Not.SameAs(source), "its own copy, not the layers of the template");
            Assert.That(copy.transform.parent, Is.SameAs(clone.transform));
            clone.Clear();
            Assert.That(copy.IsShowing, Is.False);
            Assert.That(copy.FxImage.gameObject.activeSelf, Is.False, "the clone hides the layers it was copied with");
            Assert.That(source.IsShowing, Is.True, "the template keeps drawing");
            clone.Present(OtherEnhanced());
            Assert.That(clone.EnhancementBadge, Is.SameAs(copy), "reused, not created a second time");
            Assert.That(clone.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1));
        }

        [Test]
        public void ACloneMadeWhileTheTemplateIsInactive_AlsoHidesItsCopiedLayers()
        {
            _slot.Present(Enhanced());
            _slot.gameObject.SetActive(false);

            RaidInventorySlotView clone = Object.Instantiate(_slot, _slot.transform.parent);
            clone.Clear();

            Assert.That(clone.EnhancementBadge, Is.Not.Null.And.Not.SameAs(_slot.EnhancementBadge));
            Assert.That(clone.EnhancementBadge.IsShowing, Is.False);
            Assert.That(clone.EnhancementBadge.FxImage.gameObject.activeSelf, Is.False, "no ghost layers on the clone");
        }

        // ---- highlight set before the instance exists --------------------------------------------------------------------

        [Test]
        public void AHoverBeforeTheFirstEnhancedItem_AppliesOnceTheInstanceIsCreated()
        {
            _slot.Present(Plain());
            _slot.OnPointerEnter(new PointerEventData(null));
            AssertNothingCreated(_slot, "hovering a plain item creates nothing");

            _slot.Present(Enhanced());

            Assert.That(_slot.EnhancementBadge.IsHighlighted, Is.True);
            Assert.That(_slot.EnhancementBadge.OrbitBackImage.gameObject.activeSelf, Is.True, "the gem orbit of the hovered cell");
            Assert.That(_slot.EnhancementBadge.FxImage.GetComponent<ItemEnhancementGlow>().Params.Highlighted, Is.True);
        }

        [Test]
        public void APickBeforeTheFirstEnhancedItem_AppliesOnceTheInstanceIsCreated()
        {
            _slot.Present(Plain());
            _slot.SetInteraction(true, true);

            _slot.Present(Enhanced());

            Assert.That(_slot.EnhancementBadge.IsHighlighted, Is.True);
        }

        [Test]
        public void ANewInstance_IsNotHighlighted_WhenNobodyHoversOrPicks()
        {
            _slot.Present(Enhanced());

            Assert.That(_slot.EnhancementBadge.IsHighlighted, Is.False);
            Assert.That(_slot.EnhancementBadge.OrbitBackImage.gameObject.activeSelf, Is.False);
        }

        // ---- the socketing ceremony creates them too ------------------------------------------------------------------------

        [Test]
        public void TheCeremonyOnAnOccupiedCellWithoutEffects_CreatesThemAndPlaysTheRing()
        {
            _slot.Present(Plain());
            AssertNothingCreated(_slot, "before the ceremony");

            _slot.PlayEnhancementApply(GemType.Fortitude);

            ItemEnhancementBadgeView badge = _slot.EnhancementBadge;
            Assert.That(badge, Is.Not.Null, "the ceremony creates the effects");
            Assert.That(_slot.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1));
            Assert.That(badge.IsApplyPlaying, Is.True);
            Assert.That(badge.ApplyImage.gameObject.activeSelf, Is.True);
            var ring = badge.ApplyImage.GetComponent<ItemEnhancementGlow>().Params;
            Assert.That(ring.Mode, Is.EqualTo(ItemEnhancementFxMode.Apply));
            Assert.That(badge.Profile.TryGetGemColor(GemType.Fortitude, out Color color), Is.True);
            Assert.That(ring.Color, Is.EqualTo(color));
            Assert.That(badge.IsShowing, Is.False, "a plain item still draws no other layer");
        }

        [Test]
        public void TheCeremonyThenTheRefreshWithTheNewGem_KeepsOneInstanceAndTheRing()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.None));
            _slot.PlayEnhancementApply(GemType.Mana);
            ItemEnhancementBadgeView badge = _slot.EnhancementBadge;

            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.None, Gem(GemType.Mana)));

            Assert.That(_slot.EnhancementBadge, Is.SameAs(badge));
            Assert.That(badge.IsApplyPlaying, Is.True);
            Assert.That(badge.IsShowing, Is.True);
            Assert.That(_slot.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Has.Length.EqualTo(1));
        }

        // ---- draw order, stacking with the authored children ---------------------------------------------------------------

        [Test]
        public void TheLayers_SitAroundTheIcon_AsSiblings_AndKeepTheNameAndAmountWhereTheyWere()
        {
            Image icon = Field<Image>(_slot, "_icon");

            _slot.Present(Enhanced());

            ItemEnhancementBadgeView badge = _slot.EnhancementBadge;
            string[] order = ChildNames(_slot.transform);
            string[] expected =
            {
                badge.AuraImage.name, badge.OrbitBackImage.name, "Icon", "Name", "Amount",
                badge.OrbitFrontImage.name, badge.FxImage.name, badge.name, badge.ApplyImage.name
            };
            Assert.That(order, Is.EqualTo(expected), "behind the icon: aura, orbit back; in front of name and amount: orbit front, fx, frame, ring");
            Assert.That(icon.transform.childCount, Is.Zero, "the icon keeps no children");
            Assert.That(badge.transform.parent, Is.SameAs(_slot.transform), "the cell stays the parent the geometry reads");
            for (int corner = 0; corner < 4; corner++)
                Assert.That(badge.GetCornerImage(corner).transform.parent, Is.SameAs(badge.transform));
        }
    }
}
#endif

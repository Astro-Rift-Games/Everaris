#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static Tests.PlayMode.Presentation.Enhancement.EnhancementItemFixture;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the item layers sample the item icon by texel, so they need a whole, unpacked texture.
    /// A sliced icon gets no item-layer effects (the cell still draws the plain icon and its frame) and the authoring error is
    /// reported once per sprite, with the sprite as the log context, never once per refresh.
    /// </summary>
    public sealed class RaidInventorySlotIconGuardTests
    {
        private const string SlotPrefab = "Assets/Prefabs/UI/RaidInventorySlot.prefab";

        private readonly List<GameObject> _roots = new();
        private EnhancementItemFixture _fixture;

        [SetUp]
        public void SetUp() => _fixture = new EnhancementItemFixture();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject root in _roots) Object.DestroyImmediate(root);
            _roots.Clear();
            _fixture.Dispose();
        }

        private RaidInventorySlotView NewSlot()
        {
            var canvas = new GameObject("GuardCanvas", typeof(RectTransform), typeof(Canvas));
            _roots.Add(canvas);
            GameObject instance = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(SlotPrefab), canvas.transform, false);
            ((RectTransform)instance.transform).sizeDelta = new Vector2(110f, 110f);
            return instance.GetComponent<RaidInventorySlotView>();
        }

        // A 4x4 piece of a 16x16 texture: a sprite cut out of a sheet, like a sliced or atlased icon.
        private Sprite SlicedIcon(string name)
        {
            Texture2D sheet = _fixture.Own(new Texture2D(16, 16));
            Sprite sprite = _fixture.Own(Sprite.Create(sheet, new Rect(4, 4, 4, 4), new Vector2(0.5f, 0.5f)));
            sprite.name = name;
            return sprite;
        }

        // The cell draws the icon of its definition: give the sword the sprite under test.
        private RaidInventorySlotData Weapon(Sprite icon)
        {
            typeof(LootDefinition).GetField("_icon", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(_fixture.Sword, icon);
            return RaidInventorySlotData.CreateInventorySlot(new LootEntry(_fixture.Sword.LootId, 1), _fixture.Sword, icon, 0, 1,
                RaidLootOrigin.Dungeon, _fixture.WeaponRecord(WeaponScalingGrade.S, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude)),
                null, _fixture.Catalog);
        }

        private static Image IconOf(RaidInventorySlotView slot) =>
            (Image)typeof(RaidInventorySlotView).GetField("_icon", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(slot);

        private static void ExpectReport(string spriteName) =>
            LogAssert.Expect(LogType.Error, new Regex($"item icon '{spriteName}' is .*whole.*unpacked"));

        [Test]
        public void ASlicedIcon_GetsNoItemLayerEffects_ButKeepsItsPlainIconAndTheFrame()
        {
            RaidInventorySlotView slot = NewSlot();
            Sprite icon = SlicedIcon("guard_sliced_a");
            ExpectReport("guard_sliced_a");

            slot.Present(Weapon(icon));
            slot.OnPointerEnter(new PointerEventData(null));
            slot.PlayEnhancementApply(GemType.Mana);
            ItemEnhancementBadgeView badge = slot.EnhancementBadge;
            Assert.That(badge, Is.Not.Null, "the enhanced item still created its frame");

            Image image = IconOf(slot);
            Assert.That(image.sprite, Is.SameAs(icon), "the cell still draws the plain icon");
            Assert.That(image.enabled, Is.True);
            Assert.That(image.material, Is.SameAs(Graphic.defaultGraphicMaterial));
            Assert.That(badge.FxImage.gameObject.activeSelf, Is.False, "no item layer");
            Assert.That(badge.AuraImage.gameObject.activeSelf, Is.False, "no aura");
            Assert.That(badge.OrbitBackImage.gameObject.activeSelf, Is.False, "no orbit, hovered or not");
            Assert.That(badge.OrbitFrontImage.gameObject.activeSelf, Is.False);
            Assert.That(badge.IsApplyPlaying, Is.False, "no socketing ring over an icon it cannot sample");
            Assert.That(badge.ApplyImage.gameObject.activeSelf, Is.False);
            for (int corner = 0; corner < 4; corner++)
                Assert.That(badge.GetCornerImage(corner).gameObject.activeSelf, Is.True, "the frame corners do not sample the icon");
        }

        [Test]
        public void TheProblem_IsReportedOncePerSprite_NotPerPresentHoverOrCeremony_NorPerCell()
        {
            RaidInventorySlotView first = NewSlot();
            RaidInventorySlotView second = NewSlot();
            Sprite icon = SlicedIcon("guard_sliced_b");
            ExpectReport("guard_sliced_b");

            for (int repeat = 0; repeat < 3; repeat++) first.Present(Weapon(icon));
            first.OnPointerEnter(new PointerEventData(null));
            first.OnPointerExit(new PointerEventData(null));
            first.PlayEnhancementApply(GemType.Mana);
            first.PlayEnhancementApply(GemType.Mana);
            second.Present(Weapon(icon));
            second.PlayEnhancementApply(GemType.Mana);

            // Any second report would be an unexpected error log and fail this test.
            Assert.That(first.EnhancementBadge.FxImage.gameObject.activeSelf, Is.False);
            Assert.That(second.EnhancementBadge.FxImage.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void EachUnusableSprite_IsReportedOnItsOwn()
        {
            RaidInventorySlotView slot = NewSlot();
            Sprite first = SlicedIcon("guard_sliced_c");
            Sprite second = SlicedIcon("guard_sliced_d");
            ExpectReport("guard_sliced_c");
            ExpectReport("guard_sliced_d");

            slot.Present(Weapon(first));
            slot.Present(Weapon(second));
            slot.Present(Weapon(first));

            Assert.That(slot.EnhancementBadge.FxImage.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void AWholeIcon_StillGetsEveryItemLayer_AndLogsNothing()
        {
            RaidInventorySlotView slot = NewSlot();

            slot.Present(Weapon(_fixture.Icon));
            slot.OnPointerEnter(new PointerEventData(null));

            Assert.That(slot.EnhancementBadge.FxImage.gameObject.activeSelf, Is.True);
            Assert.That(slot.EnhancementBadge.AuraImage.gameObject.activeSelf, Is.True);
            Assert.That(slot.EnhancementBadge.OrbitBackImage.gameObject.activeSelf, Is.True);
        }
    }
}
#endif

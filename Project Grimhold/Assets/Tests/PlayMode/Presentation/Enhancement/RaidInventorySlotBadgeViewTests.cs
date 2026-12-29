#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static Tests.PlayMode.Presentation.Enhancement.EnhancementItemFixture;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the real slot cell prefab shows exactly the effect layers of the item it presents on
    /// every present path (the layers are created on demand from the shared effects prefab, see RaidInventorySlotLazyEffectsTests),
    /// the highlight (hover or selected) adds the outline and the gem orbit, the apply ceremony plays once, and everything is
    /// hidden whenever the cell stops showing that item.
    /// </summary>
    public sealed class RaidInventorySlotBadgeViewTests
    {
        private const string SlotPrefab = "Assets/Prefabs/UI/RaidInventorySlot.prefab";
        private const string EffectsPath = "Assets/Prefabs/UI/ItemEnhancementEffects.prefab";

        private readonly List<GameObject> _roots = new();
        private EnhancementItemFixture _fixture;
        private RaidInventorySlotView _slot;
        // The cell creates its layers when it first shows an enhanced item: read the instance after presenting.
        private ItemEnhancementBadgeView _badge => _slot.EnhancementBadge;
        private EquipmentEnhancementProfile _profile;
        private ItemEnhancementBadgeStyle _style;

        [SetUp]
        public void SetUp()
        {
            _fixture = new EnhancementItemFixture();
            _slot = NewSlot();
            var effects = AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeView>(EffectsPath);
            Assert.That(effects, Is.Not.Null, "the shared effects prefab exists");
            _profile = effects.Profile;
            _style = effects.Style;
            Assert.That(_profile, Is.Not.Null, "the effects read the shared enhancement profile");
            Assert.That(_style, Is.Not.Null, "the effects read the shared badge style");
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
            var canvas = new GameObject("BadgeCanvas", typeof(RectTransform), typeof(Canvas));
            _roots.Add(canvas);
            GameObject instance = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(SlotPrefab), canvas.transform, false);
            ((RectTransform)instance.transform).sizeDelta = new Vector2(110f, 110f);
            return instance.GetComponent<RaidInventorySlotView>();
        }

        private static Image IconOf(RaidInventorySlotView slot) =>
            (Image)typeof(RaidInventorySlotView).GetField("_icon", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(slot);

        private static ItemEnhancementGlow GlowOf(Image layer) => layer.GetComponent<ItemEnhancementGlow>();

        private RaidInventorySlotData Weapon(WeaponScalingGrade grade, ImbueElement imbue, params WeaponGemSocket[] sockets) =>
            RaidInventorySlotData.CreateInventorySlot(new LootEntry(_fixture.Sword.LootId, 1), _fixture.Sword, _fixture.Icon, 0, 1,
                RaidLootOrigin.Dungeon, _fixture.WeaponRecord(grade, imbue, sockets), null, _fixture.Catalog);

        private RaidInventorySlotData Armor(LootDefinition definition, GemSocketPieceKind kind, int level, ImbueElement imbue,
            params WeaponGemSocket[] sockets) =>
            RaidInventorySlotData.CreateInventorySlot(new LootEntry(definition.LootId, 1), definition, _fixture.Icon, 0, 1,
                RaidLootOrigin.Dungeon, _fixture.PieceRecord(kind, level, imbue, sockets), null, _fixture.Catalog);

        private RaidInventorySlotData Plain() =>
            RaidInventorySlotData.Create(new LootEntry(_fixture.Coin.LootId, 3), _fixture.Coin, _fixture.Icon, null, null, _fixture.Catalog);

        private Color ImbueColor(ImbueElement element)
        {
            Assert.That(_profile.TryGetImbueColor(element, out Color color), Is.True);
            return color;
        }

        private Color GemColor(GemType type)
        {
            Assert.That(_profile.TryGetGemColor(type, out Color color), Is.True);
            return color;
        }

        // A cell that never held an enhanced item has created nothing at all.
        private static void AssertNothingCreated(RaidInventorySlotView slot)
        {
            Assert.That(slot.EnhancementBadge, Is.Null, "no effects were created");
            Assert.That(slot.GetComponentsInChildren<ItemEnhancementBadgeView>(true), Is.Empty);
            Assert.That(slot.GetComponentsInChildren<ItemEnhancementGlow>(true), Is.Empty);
            Assert.That(IconOf(slot).material, Is.SameAs(Graphic.defaultGraphicMaterial), "the item icon itself is never re-materialed");
        }

        // A cell that held an enhanced item keeps its created effects, hidden.
        private void AssertNothingShown(RaidInventorySlotView slot = null)
        {
            slot ??= _slot;
            ItemEnhancementBadgeView badge = slot.EnhancementBadge;
            Assert.That(badge, Is.Not.Null, "the effects of an enhanced item are kept, only hidden");
            Assert.That(badge.IsShowing, Is.False);
            Assert.That(badge.gameObject.activeSelf, Is.False);
            foreach (Image layer in new[] { badge.AuraImage, badge.OrbitBackImage, badge.OrbitFrontImage, badge.FxImage, badge.ApplyImage })
            {
                Assert.That(layer.gameObject.activeSelf, Is.False, layer.name);
                Assert.That(GlowOf(layer).IsGlowing, Is.False, layer.name);
            }

            Assert.That(badge.IsApplyPlaying, Is.False);
            Assert.That(IconOf(slot).material, Is.SameAs(Graphic.defaultGraphicMaterial), "the item icon itself is never re-materialed");
        }

        private void Hover(RaidInventorySlotView slot = null) => (slot ?? _slot).OnPointerEnter(new PointerEventData(null));
        private void Unhover(RaidInventorySlotView slot = null) => (slot ?? _slot).OnPointerExit(new PointerEventData(null));

        [Test]
        public void EnhancedWeapon_ShowsTheItemEffectsTheAuraAndTheFrame_AndNothingElse()
        {
            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Fire,
                Gem(GemType.Mana), Gem(GemType.Fortitude), default, Gem(GemType.Agility)));

            Assert.That(_badge.IsShowing, Is.True);
            Image icon = IconOf(_slot);
            Assert.That(_badge.FxImage.gameObject.activeSelf, Is.True);
            Assert.That(_badge.FxImage.sprite, Is.SameAs(icon.sprite), "the item layer samples the item sprite");
            ItemEnhancementFxParams item = GlowOf(_badge.FxImage).Params;
            Assert.That(item.Mode, Is.EqualTo(ItemEnhancementFxMode.Item));
            Assert.That(item.Element, Is.EqualTo(ImbueElement.Fire));
            Assert.That(item.Color, Is.EqualTo(ImbueColor(ImbueElement.Fire)));
            Assert.That(item.Grade, Is.EqualTo(6));
            Assert.That(item.Tier, Is.EqualTo(3));
            Assert.That(item.Highlighted, Is.False);
            Assert.That(item.GemCount, Is.EqualTo(3));
            Assert.That(item.GetGem(0), Is.EqualTo(GemColor(GemType.Mana)));
            Assert.That(item.GetGem(1), Is.EqualTo(GemColor(GemType.Fortitude)));
            Assert.That(item.GetGem(2), Is.EqualTo(GemColor(GemType.Agility)));
            Assert.That(_badge.AuraImage.gameObject.activeSelf, Is.True);
            Assert.That(GlowOf(_badge.AuraImage).Params.Mode, Is.EqualTo(ItemEnhancementFxMode.Aura));
            for (int corner = 0; corner < 4; corner++)
            {
                Image image = _badge.GetCornerImage(corner);
                Assert.That(image.gameObject.activeSelf, Is.True, $"corner {corner}");
                Assert.That(image.sprite.name, Is.EqualTo("frame_corner_t3"));
                Assert.That(image.color, Is.EqualTo(ImbueColor(ImbueElement.Fire)), "an imbued frame wears the element color");
                Assert.That(GlowOf(image).Params.Mode, Is.EqualTo(ItemEnhancementFxMode.Corner));
            }

            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.False, "idle: no orbit");
            Assert.That(_badge.OrbitFrontImage.gameObject.activeSelf, Is.False);
            Assert.That(_badge.ApplyImage.gameObject.activeSelf, Is.False);
            Assert.That(IconOf(_slot).material, Is.SameAs(Graphic.defaultGraphicMaterial));
        }

        [Test]
        public void EveryLayer_WearsTheOneSharedMaterial()
        {
            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Fire, Gem(GemType.Mana)));

            foreach (Image layer in new[] { _badge.AuraImage, _badge.FxImage, _badge.GetCornerImage(0), _badge.GetCornerImage(3) })
                Assert.That(layer.material, Is.SameAs(_style.GlowMaterial), layer.name);
        }

        [Test]
        public void UpgradedArmor_ShowsItsItemEffect_AndANeutralFrame_WithoutAnAura()
        {
            _slot.Present(Armor(_fixture.Chest, GemSocketPieceKind.Chest, 3, ImbueElement.None, Gem(GemType.Guardian), default, default));

            Assert.That(_badge.IsShowing, Is.True);
            ItemEnhancementFxParams item = GlowOf(_badge.FxImage).Params;
            Assert.That(item.Element, Is.EqualTo(ImbueElement.None));
            Assert.That(item.ArmorLevel, Is.EqualTo(3));
            Assert.That(item.Color, Is.EqualTo(_profile.ArmorRimColor));
            Assert.That(_badge.AuraImage.gameObject.activeSelf, Is.False, "the aura needs an element");
            for (int corner = 0; corner < 4; corner++)
            {
                Assert.That(_badge.GetCornerImage(corner).sprite.name, Is.EqualTo("frame_corner_t2"), "+3 and one gem is tier 2 (7 points)");
                Assert.That(_badge.GetCornerImage(corner).color, Is.EqualTo(_style.NeutralFrameTint));
                Assert.That(GlowOf(_badge.GetCornerImage(corner)).Params.ArmorLevel, Is.EqualTo(3), "the corners pulse with the armor level");
            }
        }

        [Test]
        public void OneGemAlone_IsTierOne_AndTwinklesOnTheItem()
        {
            _slot.Present(Armor(_fixture.Helmet, GemSocketPieceKind.Helmet, 0, ImbueElement.None, Gem(GemType.Focus)));

            Assert.That(_badge.FxImage.gameObject.activeSelf, Is.True);
            Assert.That(GlowOf(_badge.FxImage).Params.GemCount, Is.EqualTo(1));
            for (int corner = 0; corner < 4; corner++) Assert.That(_badge.GetCornerImage(corner).sprite.name, Is.EqualTo("frame_corner_t1"));
            Assert.That(_badge.AuraImage.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void NoGems_NoTwinkles()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Ice));

            Assert.That(_badge.FxImage.gameObject.activeSelf, Is.True);
            Assert.That(GlowOf(_badge.FxImage).Params.GemCount, Is.Zero);
        }

        [Test]
        public void EmptySockets_AddNothing()
        {
            _slot.Present(Armor(_fixture.Chest, GemSocketPieceKind.Chest, 0, ImbueElement.None, default, default, default));

            AssertNothingCreated(_slot);
        }

        [Test]
        public void PlainItem_ShowsNothing()
        {
            _slot.Present(Plain());

            AssertNothingCreated(_slot);
        }

        [Test]
        public void SwitchingTheCellToAPlainItem_HidesEveryLayer()
        {
            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Ice, Gem(GemType.Mana)));
            Assert.That(_badge.IsShowing, Is.True);

            _slot.Present(Plain());

            AssertNothingShown();
        }

        [Test]
        public void SwitchingBetweenEnhancedItems_ShowsOnlyTheNewOnes()
        {
            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Ice, Gem(GemType.Mana), Gem(GemType.Fortitude)));

            _slot.Present(Armor(_fixture.Helmet, GemSocketPieceKind.Helmet, 1, ImbueElement.None, Gem(GemType.Focus)));

            ItemEnhancementFxParams item = GlowOf(_badge.FxImage).Params;
            Assert.That(item.Element, Is.EqualTo(ImbueElement.None));
            Assert.That(item.Grade, Is.Zero);
            Assert.That(item.ArmorLevel, Is.EqualTo(1));
            Assert.That(item.GemCount, Is.EqualTo(1));
            Assert.That(_badge.AuraImage.gameObject.activeSelf, Is.False);
            Assert.That(_badge.GetCornerImage(0).color, Is.EqualTo(_style.NeutralFrameTint));
        }

        [Test]
        public void AnEmptySlot_Clear_Reserved_AndQuickSlot_HideEverything()
        {
            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Ice, Gem(GemType.Mana)));
            _slot.Present(RaidInventorySlotData.EmptyInventorySlot(0, 1));
            AssertNothingShown();

            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Ice, Gem(GemType.Mana)));
            _slot.Clear();
            AssertNothingShown();

            RaidInventorySlotData twoHander = Weapon(WeaponScalingGrade.S, ImbueElement.Fire, Gem(GemType.Mana));
            _slot.PresentEquipmentSlot(EquipmentSlot.WeaponSetAOffHand, twoHander, false, true);
            Assert.That(_badge.IsShowing, Is.True);
            _slot.PresentEquipmentSlot(EquipmentSlot.WeaponSetAOffHand, twoHander, false, false, isBlocked: true);
            AssertNothingShown();

            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Fire));
            _slot.PresentQuickSlot(0, true, _fixture.Coin.LootId, _fixture.Icon, "coin", 2, true);
            AssertNothingShown();
        }

        [Test]
        public void Refreshing_WithTheSameItem_KeepsTheLayers_WithoutRewritingTheMeshes()
        {
            RaidInventorySlotData data = Weapon(WeaponScalingGrade.C, ImbueElement.Toxic, Gem(GemType.Mana));
            _slot.Present(data);
            int version = GlowOf(_badge.FxImage).Version;

            _slot.Present(data);

            Assert.That(_badge.IsShowing, Is.True);
            Assert.That(GlowOf(_badge.FxImage).IsGlowing, Is.True);
            Assert.That(GlowOf(_badge.FxImage).Version, Is.EqualTo(version), "a refresh of the same item leaves the meshes alone");
        }

        [Test]
        public void PaperdollSlots_ShowTheEquippedPiecesEffects()
        {
            _slot.PresentEquipmentSlot(EquipmentSlot.Armor,
                Armor(_fixture.Chest, GemSocketPieceKind.Chest, 2, ImbueElement.Lightning, Gem(GemType.Guardian)), false, true);
            Assert.That(_badge.IsShowing, Is.True);
            Assert.That(GlowOf(_badge.FxImage).Params.Element, Is.EqualTo(ImbueElement.Lightning));

            _slot.PresentWeaponSetSlot(WeaponSetSlot.SetA, Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)), true, true);
            Assert.That(GlowOf(_badge.FxImage).Params.Grade, Is.EqualTo(4));

            _slot.PresentEquipmentSlot(EquipmentSlot.Armor, RaidInventorySlotData.Empty, false, false);
            AssertNothingShown();
        }

        // ---- highlight: hover or selected --------------------------------------------------------------------------

        [Test]
        public void Hover_AddsTheOutlineAndTheGemOrbit_AndLeavingRemovesThem()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude)));
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.False, "idle shows only the twinkles");

            Hover();

            Assert.That(_badge.IsHighlighted, Is.True);
            Assert.That(GlowOf(_badge.FxImage).Params.Highlighted, Is.True, "the cream outline");
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.True);
            Assert.That(_badge.OrbitFrontImage.gameObject.activeSelf, Is.True);
            ItemEnhancementFxParams back = GlowOf(_badge.OrbitBackImage).Params;
            ItemEnhancementFxParams front = GlowOf(_badge.OrbitFrontImage).Params;
            Assert.That(back.Mode, Is.EqualTo(ItemEnhancementFxMode.OrbitBack));
            Assert.That(front.Mode, Is.EqualTo(ItemEnhancementFxMode.OrbitFront));
            Assert.That(back.GemCount, Is.EqualTo(2));
            Assert.That(back.GetGem(0), Is.EqualTo(GemColor(GemType.Mana)));
            Assert.That(front.GetGem(1), Is.EqualTo(GemColor(GemType.Fortitude)));

            Unhover();

            Assert.That(_badge.IsHighlighted, Is.False);
            Assert.That(GlowOf(_badge.FxImage).Params.Highlighted, Is.False);
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.False);
            Assert.That(_badge.OrbitFrontImage.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void Selected_BehavesLikeHover_UntilItIsReleased()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.None, Gem(GemType.Mana)));

            _slot.SetInteraction(true, true);

            Assert.That(_badge.IsHighlighted, Is.True);
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.True);
            Assert.That(GlowOf(_badge.FxImage).Params.Highlighted, Is.True);

            _slot.SetInteraction(true, false);

            Assert.That(_badge.IsHighlighted, Is.False);
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void HoverOnAnItemWithoutGems_OutlinesItButHasNoOrbit()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Ice));

            Hover();

            Assert.That(GlowOf(_badge.FxImage).Params.Highlighted, Is.True);
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.False);
            Assert.That(_badge.OrbitFrontImage.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void HoverOnAPlainItemOrAnEmptyCell_ShowsNothing()
        {
            _slot.Present(Plain());
            Hover();
            AssertNothingCreated(_slot);
            Unhover();

            _slot.Present(RaidInventorySlotData.EmptyInventorySlot(0, 1));
            Hover();
            AssertNothingCreated(_slot);
        }

        [Test]
        public void TheHighlight_IsKept_WhenTheHoveredCellRefreshes_AndEndsWhenItBecomesPlain()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)));
            Hover();

            _slot.Present(Weapon(WeaponScalingGrade.A, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude)));

            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.True);
            Assert.That(GlowOf(_badge.OrbitBackImage).Params.GemCount, Is.EqualTo(2));

            _slot.Present(Plain());
            AssertNothingShown();
        }

        // ---- the active weapon set is not a highlight --------------------------------------------------------------

        private static T Field<T>(RaidInventorySlotView slot, string name) where T : class =>
            (T)typeof(RaidInventorySlotView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(slot);

        private void AssertNotHighlighted()
        {
            Assert.That(_badge.IsHighlighted, Is.False);
            Assert.That(GlowOf(_badge.FxImage).Params.Highlighted, Is.False, "no cream outline");
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.False, "no gem orbit");
            Assert.That(_badge.OrbitFrontImage.gameObject.activeSelf, Is.False, "no gem orbit");
        }

        [Test]
        public void TheActiveWeaponSet_WithoutHover_IsNotHighlighted_AndKeepsItsActiveFrame()
        {
            RaidInventorySlotData sword = Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude));

            _slot.PresentWeaponSetSlot(WeaponSetSlot.SetA, sword, true, true);

            Assert.That(_badge.IsShowing, Is.True, "the idle twinkles and frame are still drawn");
            AssertNotHighlighted();
            // The active-set frame is drawn exactly as before: the active sprite, or the selected one when none is authored.
            Sprite active = Field<Sprite>(_slot, "_activeSprite");
            Sprite expected = active != null ? active : Field<Sprite>(_slot, "_selectedSprite");
            Assert.That(expected, Is.Not.Null);
            Assert.That(Field<Image>(_slot, "_background").sprite, Is.SameAs(expected));
        }

        [Test]
        public void TheActiveWeaponSet_IsHighlightedOnlyWhileHovered()
        {
            _slot.PresentWeaponSetSlot(WeaponSetSlot.SetA, Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)), true, true);

            Hover();
            Assert.That(_badge.IsHighlighted, Is.True);
            Assert.That(GlowOf(_badge.FxImage).Params.Highlighted, Is.True);
            Assert.That(_badge.OrbitBackImage.gameObject.activeSelf, Is.True);

            Unhover();
            AssertNotHighlighted();
        }

        [Test]
        public void AnInactiveWeaponSet_IsHighlightedOnlyWhileHovered_AndStaysDimmed()
        {
            _slot.PresentEquipmentSlot(EquipmentSlot.WeaponSetBMainHand,
                Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)), false, true, isInactiveSet: true);
            AssertNotHighlighted();

            Hover();
            Assert.That(_badge.IsHighlighted, Is.True);

            Unhover();
            AssertNotHighlighted();
            Assert.That(Field<Image>(_slot, "_background").color.a, Is.EqualTo(0.45f).Within(0.001f), "the inactive set is still dimmed");
        }

        [Test]
        public void ASelectionTheCallerMakesOnAWeaponSetCell_IsHighlighted_EvenWhileItsSetIsActive()
        {
            _slot.PresentWeaponSetSlot(WeaponSetSlot.SetA, Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)), true, true);

            _slot.SetInteraction(true, true);
            Assert.That(_badge.IsHighlighted, Is.True, "selected by the player, not merely active");

            _slot.SetInteraction(true, false);
            AssertNotHighlighted();
        }

        [Test]
        public void ARepresentedActiveWeaponSet_StaysUnhighlighted_AfterTheEquipmentRefreshes()
        {
            RaidInventorySlotData sword = Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana));
            _slot.PresentWeaponSetSlot(WeaponSetSlot.SetA, sword, true, true);

            _slot.PresentWeaponSetSlot(WeaponSetSlot.SetA, sword, true, false);
            _slot.PresentWeaponSetSlot(WeaponSetSlot.SetA, Weapon(WeaponScalingGrade.A, ImbueElement.Ice, Gem(GemType.Focus)), true, true);

            AssertNotHighlighted();
        }

        // ---- apply ceremony ----------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator TheApplyCeremony_PlaysOnce_TintedWithTheGemColor_ThenEnds()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)));
            // URP feeds _Time from Time.time; the scene clock falls behind it after every scene change.
            float before = Time.time;

            _slot.PlayEnhancementApply(GemType.Fortitude);

            Assert.That(_badge.IsApplyPlaying, Is.True);
            Assert.That(_badge.ApplyImage.gameObject.activeSelf, Is.True);
            ItemEnhancementFxParams ring = GlowOf(_badge.ApplyImage).Params;
            Assert.That(ring.Mode, Is.EqualTo(ItemEnhancementFxMode.Apply));
            Assert.That(ring.Color, Is.EqualTo(GemColor(GemType.Fortitude)));
            Assert.That(ring.StartTime, Is.GreaterThanOrEqualTo(before).And.LessThanOrEqualTo(Time.time + 0.01f), "the shader clock");
            Assert.That(ring.Duration, Is.EqualTo(ItemEnhancementBadgeView.ApplyDuration));
            Assert.That(_badge.ApplyImage.sprite, Is.SameAs(IconOf(_slot).sprite));
            Assert.That(_badge.ApplyImage.material, Is.SameAs(_style.GlowMaterial));

            yield return new WaitForSeconds(ItemEnhancementBadgeView.ApplyDuration + 0.25f);

            Assert.That(_badge.IsApplyPlaying, Is.False);
            Assert.That(_badge.ApplyImage.gameObject.activeSelf, Is.False, "the ring is gone once it has played");
        }

        [UnityTest]
        public IEnumerator TheApplyCeremony_StartsOnTheShaderClock_AfterASceneChange()
        {
            const string scenePath = "Assets/Settings/Scenes/URP2DSceneTemplate.unity";
            foreach (GameObject root in _roots) Object.DontDestroyOnLoad(root);
            while (Time.time < 1f) yield return null;
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(scenePath, new LoadSceneParameters(LoadSceneMode.Single));
            // Leave an empty scene for the next fixtures; the scene clock stays restarted.
            Scene loaded = SceneManager.GetSceneByPath(scenePath);
            SceneManager.SetActiveScene(SceneManager.CreateScene("BadgeViewRestored"));
            yield return SceneManager.UnloadSceneAsync(loaded);
            Assert.That(Time.time - Time.timeSinceLevelLoad, Is.GreaterThan(0.5f), "Precondition: the scene clock was restarted.");

            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)));
            _slot.PlayEnhancementApply(GemType.Mana);

            Assert.That(GlowOf(_badge.ApplyImage).Params.StartTime, Is.EqualTo(Time.time).Within(0.01f),
                "URP feeds the shader clock from Time.time: a ring started on the scene clock has already ended.");
            Assert.That(_badge.IsApplyPlaying, Is.True);
        }

        [Test]
        public void TheApplyCeremony_StopsWhenTheCellClears()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)));
            _slot.PlayEnhancementApply(GemType.Mana);

            _slot.Clear();

            AssertNothingShown();
        }

        [Test]
        public void TheApplyCeremony_SurvivesTheRefreshThatFollowsTheInstall()
        {
            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Fire));
            _slot.PlayEnhancementApply(GemType.Mana);

            _slot.Present(Weapon(WeaponScalingGrade.B, ImbueElement.Fire, Gem(GemType.Mana)));

            Assert.That(_badge.IsApplyPlaying, Is.True, "the cell is refreshed with the new gem while the ring plays");
        }

        // ---- shared material, no badge ----------------------------------------------------------------------------

        [Test]
        public void EveryGlowingCell_SharesOneMaterial_NoInstancePerCell()
        {
            int before = Resources.FindObjectsOfTypeAll<Material>().Count(material => material.name.Contains(_style.GlowMaterial.name));
            RaidInventorySlotView second = NewSlot();
            RaidInventorySlotView third = NewSlot();

            _slot.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Fire));
            second.Present(Weapon(WeaponScalingGrade.C, ImbueElement.Ice, Gem(GemType.Mana)));
            third.Present(Armor(_fixture.Chest, GemSocketPieceKind.Chest, 1, ImbueElement.None));
            Hover(second);

            foreach (RaidInventorySlotView cell in new[] { _slot, second, third })
                Assert.That(cell.EnhancementBadge.FxImage.material, Is.SameAs(_style.GlowMaterial));
            Assert.That(second.EnhancementBadge.OrbitBackImage.material, Is.SameAs(_style.GlowMaterial));
            Assert.That(Resources.FindObjectsOfTypeAll<Material>().Count(material => material.name.Contains(_style.GlowMaterial.name)), Is.EqualTo(before),
                "no per-cell material instance");
        }

        [Test]
        public void ASlotWithoutABadge_StillPresents_HoversAndPlaysTheCeremonySafely()
        {
            var bare = new GameObject("BareSlot", typeof(RectTransform));
            _roots.Add(bare);
            RaidInventorySlotView view = bare.AddComponent<RaidInventorySlotView>();

            Assert.DoesNotThrow(() => view.Present(Weapon(WeaponScalingGrade.S, ImbueElement.Fire)), "a cell without an effects prefab shows none");
            Assert.DoesNotThrow(() => view.OnPointerEnter(new PointerEventData(null)));
            Assert.DoesNotThrow(() => view.PlayEnhancementApply(GemType.Mana));
            Assert.DoesNotThrow(() => view.Clear());
            Assert.That(view.EnhancementBadge, Is.Null);
        }
    }
}
#endif

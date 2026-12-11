#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the parameters of every effect layer of a slot, derived from the item state. Colors
    /// come only from the shared profile; every layer carries the tier, grade and armor level the shader scales its effects with.
    /// </summary>
    public sealed class ItemEnhancementFxRulesTests
    {
        private EquipmentEnhancementProfile _profile;
        private ItemEnhancementBadgeStyle _style;

        [SetUp]
        public void SetUp()
        {
            _profile = ScriptableObject.CreateInstance<EquipmentEnhancementProfile>();
            _style = ScriptableObject.CreateInstance<ItemEnhancementBadgeStyle>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_profile);
            Object.DestroyImmediate(_style);
        }

        private (EquipmentEnhancementState state, ItemEnhancementBadge badge) Item(ImbueElement imbue, WeaponScalingGrade grade, int level, params GemType[] gems)
        {
            EquipmentEnhancementState state = EquipmentEnhancementStateFactory.Create(imbue, grade, level, gems);
            return (state, ItemEnhancementBadgeRules.Evaluate(state, _profile, _style));
        }

        private Color GemColor(GemType type)
        {
            Assert.That(_profile.TryGetGemColor(type, out Color color), Is.True, type.ToString());
            return color;
        }

        [Test]
        public void APlainItem_HasNoLayers()
        {
            var (state, badge) = Item(ImbueElement.None, WeaponScalingGrade.None, 0);

            Assert.That(ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.3f, false, out _), Is.False);
            Assert.That(ItemEnhancementFxRules.TryAura(badge, 2f, 0.3f, out _), Is.False);
            Assert.That(ItemEnhancementFxRules.TryCorner(badge, 2f, 0.3f, out _), Is.False);
            Assert.That(ItemEnhancementFxRules.TryOrbit(ItemEnhancementFxMode.OrbitBack, badge, 2f, 44f, 0.3f, out _), Is.False);
        }

        [Test]
        public void EmptySockets_AddNoLayer()
        {
            var (state, badge) = Item(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.None, GemType.None, GemType.None);

            Assert.That(ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.3f, false, out _), Is.False);
            Assert.That(ItemEnhancementFxRules.TryOrbit(ItemEnhancementFxMode.OrbitFront, badge, 2f, 44f, 0.3f, out _), Is.False);
        }

        [Test]
        public void ImbuedGradedWeaponWithGems_CarriesEveryValueTheShaderNeeds()
        {
            var (state, badge) = Item(ImbueElement.Fire, WeaponScalingGrade.S, 0, GemType.Mana, GemType.None, GemType.Fortitude, GemType.Agility, GemType.Focus);

            Assert.That(ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.37f, false, out ItemEnhancementFxParams fx), Is.True);

            Assert.That(fx.Mode, Is.EqualTo(ItemEnhancementFxMode.Item));
            Assert.That(fx.Element, Is.EqualTo(ImbueElement.Fire));
            Assert.That(_profile.TryGetImbueColor(ImbueElement.Fire, out Color fire), Is.True);
            Assert.That(fx.Color, Is.EqualTo(fire));
            EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(state, _profile);
            Assert.That(fx.RimStrength, Is.EqualTo(look.RimIntensity));
            Assert.That(fx.RimStrength, Is.GreaterThan(0f));
            EquipmentEnhancementProfile.GradeShine shine = _profile.GetGradeShine(WeaponScalingGrade.S);
            Assert.That(fx.ShineStrength, Is.EqualTo(shine.Intensity));
            Assert.That(fx.ShinePeriod, Is.EqualTo(shine.PeriodSeconds));
            Assert.That(fx.Grade, Is.EqualTo(6));
            Assert.That(fx.ArmorLevel, Is.Zero);
            Assert.That(fx.Tier, Is.EqualTo(3));
            Assert.That(fx.GridPx, Is.EqualTo(2f));
            Assert.That(fx.MarginPx, Is.EqualTo(12f));
            Assert.That(fx.Seed, Is.EqualTo(0.37f));
            Assert.That(fx.Highlighted, Is.False);
        }

        [Test]
        public void TheGems_AreListedInSocketOrder_WithoutTheEmptySockets()
        {
            var (state, badge) = Item(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.Mana, GemType.None, GemType.Fortitude, GemType.Agility);

            Assert.That(ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.1f, false, out ItemEnhancementFxParams fx), Is.True);

            Assert.That(fx.GemCount, Is.EqualTo(3));
            Assert.That(fx.GetGem(0), Is.EqualTo(GemColor(GemType.Mana)));
            Assert.That(fx.GetGem(1), Is.EqualTo(GemColor(GemType.Fortitude)));
            Assert.That(fx.GetGem(2), Is.EqualTo(GemColor(GemType.Agility)));
        }

        [Test]
        public void NoGems_NoTwinkles_NoOrbit()
        {
            var (state, badge) = Item(ImbueElement.Ice, WeaponScalingGrade.B, 0);

            Assert.That(ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.1f, false, out ItemEnhancementFxParams fx), Is.True);
            Assert.That(fx.GemCount, Is.Zero, "no gems means the shader draws no twinkle");
            Assert.That(ItemEnhancementFxRules.TryOrbit(ItemEnhancementFxMode.OrbitBack, badge, 2f, 44f, 0.1f, out _), Is.False);
        }

        [Test]
        public void ArmorWithoutAnElement_RimsInTheArmorColor_ByLevel()
        {
            var (state, badge) = Item(ImbueElement.None, WeaponScalingGrade.None, 2);

            Assert.That(ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.1f, false, out ItemEnhancementFxParams fx), Is.True);

            Assert.That(fx.Element, Is.EqualTo(ImbueElement.None));
            Assert.That(fx.Color, Is.EqualTo(_profile.ArmorRimColor));
            Assert.That(fx.RimStrength, Is.EqualTo(_profile.GetArmorRimIntensity(2)));
            Assert.That(fx.ArmorLevel, Is.EqualTo(2));
            Assert.That(fx.Grade, Is.Zero);
            Assert.That(fx.ShineStrength, Is.Zero);
            Assert.That(ItemEnhancementFxRules.TryAura(badge, 2f, 0.1f, out _), Is.False, "the aura needs an element");
        }

        [Test]
        public void AWeaponWithAGradeOnly_ShinesButHasNoRim()
        {
            var (state, badge) = Item(ImbueElement.None, WeaponScalingGrade.C, 0);

            Assert.That(ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.1f, false, out ItemEnhancementFxParams fx), Is.True);

            Assert.That(fx.RimStrength, Is.Zero);
            Assert.That(fx.ShineStrength, Is.EqualTo(_profile.GetGradeShine(WeaponScalingGrade.C).Intensity));
        }

        [Test]
        public void TheHighlight_IsCarriedToTheItemLayer()
        {
            var (state, badge) = Item(ImbueElement.Fire, WeaponScalingGrade.None, 0, GemType.Mana);

            ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.1f, false, out ItemEnhancementFxParams idle);
            ItemEnhancementFxRules.TryItem(state, badge, _profile, 2f, 12f, 0.1f, true, out ItemEnhancementFxParams highlighted);

            Assert.That(idle.Highlighted, Is.False);
            Assert.That(highlighted.Highlighted, Is.True);
        }

        [Test]
        public void TheAura_NeedsAnElementAndATier_AndTintsInTheElementColor()
        {
            var (_, badge) = Item(ImbueElement.Toxic, WeaponScalingGrade.None, 0);

            Assert.That(ItemEnhancementFxRules.TryAura(badge, 2f, 0.2f, out ItemEnhancementFxParams fx), Is.True);

            Assert.That(fx.Mode, Is.EqualTo(ItemEnhancementFxMode.Aura));
            Assert.That(_profile.TryGetImbueColor(ImbueElement.Toxic, out Color toxic), Is.True);
            Assert.That(fx.Color, Is.EqualTo(toxic));
            Assert.That(fx.Tier, Is.EqualTo(badge.Tier));
            Assert.That(fx.MarginPx, Is.Zero);
        }

        [Test]
        public void TheCorners_CarryTheTierAndTheArmorLevel_AndNeedATier()
        {
            var (_, badge) = Item(ImbueElement.None, WeaponScalingGrade.None, 3, GemType.Guardian);

            Assert.That(ItemEnhancementFxRules.TryCorner(badge, 2f, 0.2f, out ItemEnhancementFxParams fx), Is.True);

            Assert.That(fx.Mode, Is.EqualTo(ItemEnhancementFxMode.Corner));
            Assert.That(fx.Tier, Is.EqualTo(badge.Tier));
            Assert.That(fx.ArmorLevel, Is.EqualTo(3));
            Assert.That(fx.GridPx, Is.EqualTo(2f));
        }

        [TestCase(ItemEnhancementFxMode.OrbitBack)]
        [TestCase(ItemEnhancementFxMode.OrbitFront)]
        public void TheOrbit_CarriesTheGemsInSocketOrder(ItemEnhancementFxMode mode)
        {
            var (_, badge) = Item(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.Focus, GemType.None, GemType.Energy);

            Assert.That(ItemEnhancementFxRules.TryOrbit(mode, badge, 2f, 44f, 0.6f, out ItemEnhancementFxParams fx), Is.True);

            Assert.That(fx.Mode, Is.EqualTo(mode));
            Assert.That(fx.GemCount, Is.EqualTo(2));
            Assert.That(fx.GetGem(0), Is.EqualTo(GemColor(GemType.Focus)));
            Assert.That(fx.GetGem(1), Is.EqualTo(GemColor(GemType.Energy)));
            Assert.That(fx.MarginPx, Is.EqualTo(44f));
            Assert.That(fx.Seed, Is.EqualTo(0.6f));
        }

        [Test]
        public void TheOrbit_IsOnlyForTheTwoOrbitLayers()
        {
            var (_, badge) = Item(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.Focus);

            Assert.That(ItemEnhancementFxRules.TryOrbit(ItemEnhancementFxMode.Item, badge, 2f, 44f, 0.6f, out _), Is.False);
            Assert.That(ItemEnhancementFxRules.TryOrbit(ItemEnhancementFxMode.Apply, badge, 2f, 44f, 0.6f, out _), Is.False);
        }

        [Test]
        public void TheApplyRing_IsTintedWithTheGemColor_AndStartsAtTheGivenClock()
        {
            ItemEnhancementFxParams fx = ItemEnhancementFxRules.Apply(GemColor(GemType.Fortitude), 12.5f, 0.9f, 2f, 28f, 0.4f);

            Assert.That(fx.Mode, Is.EqualTo(ItemEnhancementFxMode.Apply));
            Assert.That(fx.Color, Is.EqualTo(GemColor(GemType.Fortitude)));
            Assert.That(fx.StartTime, Is.EqualTo(12.5f));
            Assert.That(fx.Duration, Is.EqualTo(0.9f));
            Assert.That(fx.GridPx, Is.EqualTo(2f));
            Assert.That(fx.MarginPx, Is.EqualTo(28f));
        }
    }
}
#endif

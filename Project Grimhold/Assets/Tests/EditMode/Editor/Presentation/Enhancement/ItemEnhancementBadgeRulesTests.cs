#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): what a slot reads from the state of its item. Colors come from the shared profile,
    /// the investment tier and the neutral frame tint from the badge style. Empty sockets show nothing.
    /// </summary>
    public sealed class ItemEnhancementBadgeRulesTests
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

        [Test]
        public void PlainItem_IsNone_AtTierZero()
        {
            ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(EquipmentEnhancementState.None, _profile, _style);

            Assert.That(badge.IsNone, Is.True);
            Assert.That(badge.Tier, Is.Zero);
            Assert.That(badge.GemCount, Is.Zero);
            Assert.That(badge.HasImbue, Is.False);
            Assert.That(badge.HasGrade, Is.False);
            Assert.That(badge.HasArmorLevel, Is.False);
        }

        [Test]
        public void MissingProfileOrStyle_IsNone()
        {
            var state = State(ImbueElement.Fire, WeaponScalingGrade.S, 0, GemType.Mana);

            Assert.That(ItemEnhancementBadgeRules.Evaluate(state, null, _style).IsNone, Is.True);
            Assert.That(ItemEnhancementBadgeRules.Evaluate(state, _profile, null).IsNone, Is.True);
        }

        // score = filled sockets + grade rank + 2 x armor level + 2 if imbued; default thresholds 1 / 4 / 8.
        [TestCase(ImbueElement.None, WeaponScalingGrade.None, 0, 0, 0)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.E, 0, 0, 1)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.B, 0, 0, 2)]
        [TestCase(ImbueElement.Fire, WeaponScalingGrade.C, 0, 0, 2)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.None, 1, 0, 1)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.None, 0, 1, 1)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.None, 0, 3, 1)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.None, 2, 0, 2)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.None, 3, 0, 2)]
        [TestCase(ImbueElement.None, WeaponScalingGrade.None, 3, 2, 3)]
        [TestCase(ImbueElement.Ice, WeaponScalingGrade.None, 2, 2, 3)]
        [TestCase(ImbueElement.Fire, WeaponScalingGrade.S, 0, 4, 3)]
        public void Tier_RisesWithTheInvestmentInTheItem(ImbueElement imbue, WeaponScalingGrade grade, int armorLevel, int filledSockets, int expectedTier)
        {
            var gems = new GemType[filledSockets];
            for (int index = 0; index < gems.Length; index++) gems[index] = GemType.Mana;

            ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(State(imbue, grade, armorLevel, gems), _profile, _style);

            Assert.That(badge.Tier, Is.EqualTo(expectedTier));
        }

        [Test]
        public void EmptyUnlockedSockets_ShowNothing_AndAreNoInvestment()
        {
            ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(
                State(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.None, GemType.None), _profile, _style);

            Assert.That(badge.IsNone, Is.True, "the exact socket count lives in the tooltip, not on the slot");
            Assert.That(badge.GemCount, Is.Zero);
            Assert.That(badge.Tier, Is.Zero);
        }

        [Test]
        public void TierWeightsAndThresholds_AreConfiguration()
        {
            SetField(_style, "_tierThresholds", new[] { 2, 3, 100 });
            SetField(_style, "_socketWeight", 5);

            var oneGem = State(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.Mana);

            Assert.That(ItemEnhancementBadgeRules.Evaluate(oneGem, _profile, _style).Tier, Is.EqualTo(2), "5 points reach the second threshold only");
            SetField(_style, "_socketWeight", 0);
            Assert.That(ItemEnhancementBadgeRules.Evaluate(oneGem, _profile, _style).Tier, Is.Zero);
        }

        [Test]
        public void FrameTint_IsTheElementColorWhenImbued_ElseTheNeutralTint()
        {
            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                Assert.That(_profile.TryGetImbueColor(element, out Color expected), Is.True);
                ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(State(element, WeaponScalingGrade.B, 0), _profile, _style);

                Assert.That(badge.HasImbue, Is.True);
                Assert.That(badge.Imbue, Is.EqualTo(element));
                Assert.That(badge.ImbueColor, Is.EqualTo(expected));
                Assert.That(badge.FrameTint, Is.EqualTo(expected), element.ToString());
            }

            ItemEnhancementBadge plain = ItemEnhancementBadgeRules.Evaluate(State(ImbueElement.None, WeaponScalingGrade.B, 0), _profile, _style);
            Assert.That(plain.HasImbue, Is.False);
            Assert.That(plain.FrameTint, Is.EqualTo(_style.NeutralFrameTint));
        }

        [Test]
        public void Gems_AreTheFilledSockets_InSocketOrder_EmptySocketsSkipped()
        {
            var state = State(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.Mana, GemType.None, GemType.Fortitude, GemType.None, GemType.Agility);

            ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(state, _profile, _style);

            Assert.That(badge.GemCount, Is.EqualTo(3));
            Assert.That(_profile.TryGetGemColor(GemType.Mana, out Color mana), Is.True);
            Assert.That(_profile.TryGetGemColor(GemType.Fortitude, out Color fortitude), Is.True);
            Assert.That(_profile.TryGetGemColor(GemType.Agility, out Color agility), Is.True);
            Assert.That(badge.GetGemColor(0), Is.EqualTo(mana));
            Assert.That(badge.GetGemColor(1), Is.EqualTo(fortitude));
            Assert.That(badge.GetGemColor(2), Is.EqualTo(agility));
            Assert.That(badge.GetGemColor(3), Is.EqualTo(default(Color)), "outside the gem list");
            Assert.That(badge.GetGemColor(-1), Is.EqualTo(default(Color)));
        }

        [Test]
        public void FiveGems_AreAllKept()
        {
            var state = State(ImbueElement.None, WeaponScalingGrade.None, 0,
                GemType.Mana, GemType.Fortitude, GemType.Agility, GemType.Focus, GemType.Energy);

            ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(state, _profile, _style);

            Assert.That(badge.GemCount, Is.EqualTo(5));
            Assert.That(badge.IsNone, Is.False);
        }

        [TestCase(WeaponScalingGrade.E)]
        [TestCase(WeaponScalingGrade.D)]
        [TestCase(WeaponScalingGrade.C)]
        [TestCase(WeaponScalingGrade.B)]
        [TestCase(WeaponScalingGrade.A)]
        [TestCase(WeaponScalingGrade.S)]
        public void WeaponGrade_IsKept(WeaponScalingGrade grade)
        {
            ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(State(ImbueElement.None, grade, 0), _profile, _style);

            Assert.That(badge.IsNone, Is.False);
            Assert.That(badge.HasGrade, Is.True);
            Assert.That(badge.Grade, Is.EqualTo(grade));
            Assert.That(badge.HasArmorLevel, Is.False);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void ArmorLevel_IsKept(int level)
        {
            ItemEnhancementBadge badge = ItemEnhancementBadgeRules.Evaluate(State(ImbueElement.None, WeaponScalingGrade.None, level), _profile, _style);

            Assert.That(badge.IsNone, Is.False);
            Assert.That(badge.HasArmorLevel, Is.True);
            Assert.That(badge.ArmorLevel, Is.EqualTo(level));
            Assert.That(badge.HasGrade, Is.False);
        }

        [TestCase(0)]
        [TestCase(4)]
        [TestCase(-1)]
        public void ArmorLevelOutsideOneToThree_IsIgnored(int level)
        {
            var badge = ItemEnhancementBadgeRules.Evaluate(State(ImbueElement.None, WeaponScalingGrade.None, level), _profile, _style);

            Assert.That(badge.HasArmorLevel, Is.False);
            Assert.That(badge.IsNone, Is.True);
        }

        [Test]
        public void GradeArmorImbueAndGems_AreKeptTogether()
        {
            var badge = ItemEnhancementBadgeRules.Evaluate(State(ImbueElement.Ice, WeaponScalingGrade.A, 2, GemType.Guardian), _profile, _style);

            Assert.That(badge.HasGrade, Is.True);
            Assert.That(badge.HasArmorLevel, Is.True);
            Assert.That(badge.HasImbue, Is.True);
            Assert.That(badge.GemCount, Is.EqualTo(1));
        }

        private static EquipmentEnhancementState State(ImbueElement imbue, WeaponScalingGrade grade, int level, params GemType[] gems) =>
            EquipmentEnhancementStateFactory.Create(imbue, grade, level, gems);

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }
    }
}
#endif

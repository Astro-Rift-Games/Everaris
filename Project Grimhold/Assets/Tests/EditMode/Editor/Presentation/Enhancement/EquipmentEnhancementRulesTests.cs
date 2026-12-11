#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>Equipment enhancement visuals (S1-S4): the pure mapping from a piece state to its overlay look.</summary>
    public sealed class EquipmentEnhancementRulesTests
    {
        private EquipmentEnhancementProfile _profile;

        [SetUp]
        public void SetUp() => _profile = ScriptableObject.CreateInstance<EquipmentEnhancementProfile>();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_profile);

        [Test]
        public void PlainPiece_ShowsNothing()
        {
            EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(EquipmentEnhancementState.None, _profile);

            Assert.That(look.IsNone, Is.True);
            Assert.That(look.AuraEnabled, Is.False);
            Assert.That(look.GlintCount, Is.Zero);
        }

        [Test]
        public void MissingProfile_ShowsNothing()
        {
            var state = State(ImbueElement.Fire, WeaponScalingGrade.S, 0);

            Assert.That(EquipmentEnhancementRules.Evaluate(state, null).IsNone, Is.True);
        }

        [Test]
        public void UnlockedButEmptySockets_ShowNothing()
        {
            Assert.That(EquipmentEnhancementRules.Evaluate(State(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.None, GemType.None), _profile).IsNone,
                Is.True);
        }

        [TestCase(ImbueElement.Fire)]
        [TestCase(ImbueElement.Ice)]
        [TestCase(ImbueElement.Lightning)]
        [TestCase(ImbueElement.Toxic)]
        public void Imbue_DrawsRimAndAuraInTheProfileElementColor(ImbueElement element)
        {
            Assert.That(_profile.TryGetImbueColor(element, out Color expected), Is.True);

            EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(State(element, WeaponScalingGrade.None, 0), _profile);

            Assert.That(look.IsNone, Is.False);
            Assert.That(look.RimColor, Is.EqualTo(expected));
            Assert.That(look.RimIntensity, Is.GreaterThan(0f));
            Assert.That(look.AuraEnabled, Is.True);
            Assert.That(look.AuraColor, Is.EqualTo(expected));
        }

        [Test]
        public void TheFourElements_HaveDistinctColors()
        {
            var colors = new HashSet<Color>();
            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                Assert.That(_profile.TryGetImbueColor(element, out Color color), Is.True);
                Assert.That(colors.Add(color), Is.True, $"{element} must not share a color");
            }
        }

        [Test]
        public void HigherWeaponGrade_ShinesStrictlyStrongerAndMoreOften()
        {
            WeaponScalingGrade[] grades =
            {
                WeaponScalingGrade.E, WeaponScalingGrade.D, WeaponScalingGrade.C,
                WeaponScalingGrade.B, WeaponScalingGrade.A, WeaponScalingGrade.S
            };
            EquipmentEnhancementLook previous = EquipmentEnhancementRules.Evaluate(State(ImbueElement.None, grades[0], 0), _profile);
            Assert.That(previous.ShineIntensity, Is.GreaterThan(0f), "even grade E shines");
            Assert.That(previous.IsNone, Is.False);

            for (int index = 1; index < grades.Length; index++)
            {
                EquipmentEnhancementLook current = EquipmentEnhancementRules.Evaluate(State(ImbueElement.None, grades[index], 0), _profile);

                Assert.That(current.ShineIntensity, Is.GreaterThan(previous.ShineIntensity), $"{grades[index]} stronger than {grades[index - 1]}");
                Assert.That(current.ShinePeriodSeconds, Is.LessThan(previous.ShinePeriodSeconds), $"{grades[index]} more frequent than {grades[index - 1]}");
                previous = current;
            }
        }

        [Test]
        public void WeaponGradeAlone_DrawsNoRimAndNoAura()
        {
            EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(State(ImbueElement.None, WeaponScalingGrade.A, 0), _profile);

            Assert.That(look.RimIntensity, Is.Zero);
            Assert.That(look.AuraEnabled, Is.False);
        }

        [Test]
        public void ArmorLevels_HaveStrictlyIncreasingRim()
        {
            float one = Rim(1), two = Rim(2), three = Rim(3);

            Assert.That(one, Is.GreaterThan(0f));
            Assert.That(two, Is.GreaterThan(one));
            Assert.That(three, Is.GreaterThan(two));
        }

        [Test]
        public void ArmorLevel_WithoutImbue_UsesTheArmorRimColorAndNoAura()
        {
            EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(State(ImbueElement.None, WeaponScalingGrade.None, 2), _profile);

            Assert.That(look.RimColor, Is.EqualTo(_profile.ArmorRimColor));
            Assert.That(look.AuraEnabled, Is.False);
            Assert.That(look.ShineIntensity, Is.Zero);
        }

        [Test]
        public void ImbuedArmor_KeepsTheElementColor_AndTheStrongerOfBothRims()
        {
            EquipmentEnhancementLook imbuedOnly = EquipmentEnhancementRules.Evaluate(State(ImbueElement.Ice, WeaponScalingGrade.None, 0), _profile);
            EquipmentEnhancementLook both = EquipmentEnhancementRules.Evaluate(State(ImbueElement.Ice, WeaponScalingGrade.None, 3), _profile);

            Assert.That(_profile.TryGetImbueColor(ImbueElement.Ice, out Color ice), Is.True);
            Assert.That(both.RimColor, Is.EqualTo(ice));
            Assert.That(both.RimIntensity, Is.GreaterThanOrEqualTo(imbuedOnly.RimIntensity));
        }

        [Test]
        public void SocketedGems_GlintInTheirOwnColorsInSocketOrder_SkippingEmptySockets()
        {
            var state = State(ImbueElement.None, WeaponScalingGrade.None, 0, GemType.Mana, GemType.None, GemType.Fortitude, GemType.Agility);
            Assert.That(_profile.TryGetGemColor(GemType.Mana, out Color mana), Is.True);
            Assert.That(_profile.TryGetGemColor(GemType.Fortitude, out Color fortitude), Is.True);
            Assert.That(_profile.TryGetGemColor(GemType.Agility, out Color agility), Is.True);

            EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(state, _profile);

            Assert.That(look.IsNone, Is.False);
            Assert.That(look.GlintCount, Is.EqualTo(3));
            Assert.That(look.GetGlintColor(0), Is.EqualTo(mana));
            Assert.That(look.GetGlintColor(1), Is.EqualTo(fortitude));
            Assert.That(look.GetGlintColor(2), Is.EqualTo(agility));
            Assert.That(look.GlintRate, Is.EqualTo(_profile.GlintRate));
            Assert.That(look.RimIntensity, Is.Zero);
        }

        [Test]
        public void FiveGems_AreAllCarried()
        {
            var state = State(ImbueElement.None, WeaponScalingGrade.None, 0,
                GemType.Swiftness, GemType.Fortitude, GemType.Mana, GemType.Guardian, GemType.Focus);

            EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(state, _profile);

            Assert.That(look.GlintCount, Is.EqualTo(5));
            Assert.That(_profile.TryGetGemColor(GemType.Focus, out Color focus), Is.True);
            Assert.That(look.GetGlintColor(4), Is.EqualTo(focus));
        }

        [Test]
        public void EverySocketableGemType_HasADistinctGlintColor()
        {
            var colors = new HashSet<Color>();
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                if (!GemCatalogRules.IsSocketable(entry.Type)) continue;
                Assert.That(_profile.TryGetGemColor(entry.Type, out Color color), Is.True, entry.Type.ToString());
                colors.Add(color);
            }

            Assert.That(colors.Count, Is.EqualTo(12), "9 conventional and 3 special types, each with its own hue");
        }

        [Test]
        public void ElementalGemTypes_HaveNoGlintColor_BecauseTheyAreNeverSocketed()
        {
            Assert.That(_profile.TryGetGemColor(GemType.Fire, out _), Is.False);
            Assert.That(_profile.TryGetGemColor(GemType.None, out _), Is.False);
        }

        private float Rim(int level) =>
            EquipmentEnhancementRules.Evaluate(State(ImbueElement.None, WeaponScalingGrade.None, level), _profile).RimIntensity;

        private static EquipmentEnhancementState State(ImbueElement imbue, WeaponScalingGrade grade, int level, params GemType[] gems) =>
            EquipmentEnhancementStateFactory.Create(imbue, grade, level, gems);
    }

    /// <summary>Builds a state without a record, for rules that only read values.</summary>
    internal static class EquipmentEnhancementStateFactory
    {
        public static EquipmentEnhancementState Create(ImbueElement imbue, WeaponScalingGrade grade, int level, GemType[] gems)
        {
            GemType At(int index) => index < gems.Length ? gems[index] : GemType.None;
            return new EquipmentEnhancementState(imbue, grade, level, gems.Length, At(0), At(1), At(2), At(3), At(4));
        }
    }
}
#endif

#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    /// <summary>Doc 25 section 8: physical and magic protection are independent, multiplicative and applied after the equipment defense.</summary>
    public sealed class GemProtectionMitigationTests
    {
        private const float Tolerance = 0.0001f;

        private static GemEffectTotals Protections(float physical, float magic) =>
            new GemEffectTotals(0f, 0f, 0f, 0f, 0f, physical, magic, 0f, 0f);

        [Test]
        public void PhysicalProtection_ReducesPhysicalDamageOnly()
        {
            GemEffectTotals gems = Protections(0.05f, 0f);

            Assert.That(GemProtectionMitigation.Apply(40f, DamageType.Physical, gems), Is.EqualTo(38f).Within(Tolerance));
            Assert.That(GemProtectionMitigation.Apply(40f, DamageType.Magical, gems), Is.EqualTo(40f));
        }

        [Test]
        public void MagicProtection_ReducesMagicalDamageOnly()
        {
            GemEffectTotals gems = Protections(0f, 0.045f);

            Assert.That(GemProtectionMitigation.Apply(40f, DamageType.Magical, gems), Is.EqualTo(38.2f).Within(Tolerance));
            Assert.That(GemProtectionMitigation.Apply(40f, DamageType.Physical, gems), Is.EqualTo(40f));
        }

        [Test]
        public void BothProtections_AreIndependentOfEachOther()
        {
            GemEffectTotals gems = Protections(0.10f, 0.02f);

            Assert.That(GemProtectionMitigation.Apply(100f, DamageType.Physical, gems), Is.EqualTo(90f).Within(Tolerance));
            Assert.That(GemProtectionMitigation.Apply(100f, DamageType.Magical, gems), Is.EqualTo(98f).Within(Tolerance));
        }

        [Test]
        public void TrueDamage_IsNeverReducedByProtections()
        {
            Assert.That(GemProtectionMitigation.Apply(25f, DamageType.TrueDamage, Protections(0.5f, 0.5f)), Is.EqualTo(25f));
        }

        [TestCase(DamageType.Physical)]
        [TestCase(DamageType.Magical)]
        [TestCase(DamageType.TrueDamage)]
        public void WithoutGemEffects_DamageIsExactlyUnchanged(DamageType type)
        {
            Assert.That(GemProtectionMitigation.Apply(37.5f, type, GemEffectTotals.None), Is.EqualTo(37.5f));
        }

        [Test]
        public void Protection_AppliesAfterEquipmentDefense_NotBefore()
        {
            // 50 incoming, defense 10 (constant 100) floors to 45; the protection then takes 5% of that (42.75).
            Assert.That(EquipmentDamageMitigationCalculator.TryCalculate(50f, 10, 100f, out float afterDefense), Is.True);
            Assert.That(afterDefense, Is.EqualTo(45f));

            float gemLast = GemProtectionMitigation.Apply(afterDefense, DamageType.Physical, Protections(0.05f, 0f));

            Assert.That(gemLast, Is.EqualTo(42.75f).Within(Tolerance));
            Assert.That(EquipmentDamageMitigationCalculator.TryCalculate(
                GemProtectionMitigation.Apply(50f, DamageType.Physical, Protections(0.05f, 0f)), 10, 100f, out float gemFirst), Is.True);
            Assert.That(gemFirst, Is.Not.EqualTo(gemLast).Within(Tolerance), "Protection before the defense would floor to a different value.");
        }

        [Test]
        public void FullProtection_LeavesNoDamage_AndTheResultIsNeverNegative()
        {
            Assert.That(GemProtectionMitigation.Apply(30f, DamageType.Physical, Protections(1f, 0f)), Is.EqualTo(0f));
            Assert.That(GemProtectionMitigation.Apply(30f, DamageType.Physical, Protections(1.5f, 0f)), Is.EqualTo(0f));
            Assert.That(GemProtectionMitigation.Apply(0f, DamageType.Physical, Protections(0.05f, 0f)), Is.EqualTo(0f));
        }
    }
}
#endif

#if UNITY_INCLUDE_TESTS
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEngine;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S4: an enemy has a per-element affinity (Vulnerable x2, Normal x1, Resistant x0.5, Immune x0), configurable, Normal for
    /// every element until Game Design assigns values; its resistance term is zero. Assumption A4: while the enemy's state makes it
    /// immune to the hit, the elemental component is zero too.
    /// </summary>
    public sealed class ElementalAffinityProfileTests
    {
        private static DamageRequest Hit(ImbueElement element, int level, float amount = 100f, DamageType type = DamageType.Physical) =>
            new(new EntityId(11), new EntityId(22), amount, type, Vector2.right, Vector2.zero, 1,
                elementalElement: element, elementalLevel: level);

        [Test]
        public void ADefaultProfile_IsNormalForEveryElement()
        {
            ElementalAffinityProfile profile = default;

            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                Assert.That(profile.GetAffinity(element), Is.EqualTo(ElementalAffinity.Normal), element.ToString());
                Assert.That(profile.ResolveDamage(Hit(element, 3), false), Is.EqualTo(12f), $"{element}: 12% of 100, x1.");
            }
        }

        [Test]
        public void AProfile_AssignsOneAffinityToEachElement()
        {
            var profile = new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Resistant, ElementalAffinity.Immune, ElementalAffinity.Normal);

            Assert.That(profile.GetAffinity(ImbueElement.Fire), Is.EqualTo(ElementalAffinity.Vulnerable));
            Assert.That(profile.GetAffinity(ImbueElement.Ice), Is.EqualTo(ElementalAffinity.Resistant));
            Assert.That(profile.GetAffinity(ImbueElement.Lightning), Is.EqualTo(ElementalAffinity.Immune));
            Assert.That(profile.GetAffinity(ImbueElement.Toxic), Is.EqualTo(ElementalAffinity.Normal));
            Assert.That(profile.GetAffinity(ImbueElement.None), Is.EqualTo(ElementalAffinity.Normal));
        }

        [Test]
        public void TheDamage_FollowsTheAffinityOfTheElementOfTheHit()
        {
            var profile = new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Resistant, ElementalAffinity.Immune, ElementalAffinity.Normal);

            Assert.That(profile.ResolveDamage(Hit(ImbueElement.Fire, 3), false), Is.EqualTo(24f), "Vulnerable x2");
            Assert.That(profile.ResolveDamage(Hit(ImbueElement.Ice, 3), false), Is.EqualTo(6f), "Resistant x0.5");
            Assert.That(profile.ResolveDamage(Hit(ImbueElement.Lightning, 3), false), Is.Zero, "Immune x0");
            Assert.That(profile.ResolveDamage(Hit(ImbueElement.Toxic, 3), false), Is.EqualTo(12f), "Normal x1");
        }

        [Test]
        public void TheFloor_AppliesAfterTheAffinity()
        {
            var resistant = new ElementalAffinityProfile(default, ElementalAffinity.Resistant, default, default);

            // 25 x 9% = 2.25 x 0.5 = 1.125 -> 1; and 10 x 5% x 0.5 = 0.25 -> 0.
            Assert.That(resistant.ResolveDamage(Hit(ImbueElement.Ice, 2, 25f), false), Is.EqualTo(1f));
            Assert.That(resistant.ResolveDamage(Hit(ImbueElement.Ice, 1, 10f), false), Is.Zero);
        }

        [Test]
        public void AnEnemy_HasNoResistance_SoTheBaseOfTheHitIsAllThereIs() =>
            Assert.That(default(ElementalAffinityProfile).ResolveDamage(Hit(ImbueElement.Fire, 4, 100f), false), Is.EqualTo(14f));

        [Test]
        public void ARequestWithoutAnElementalComponent_ResolvesToZero() =>
            Assert.That(default(ElementalAffinityProfile).ResolveDamage(Hit(ImbueElement.None, 0), false), Is.Zero);

        [Test]
        public void WhenTheStateMakesTheEnemyImmuneToTheHit_TheElementalPartIsZeroToo()
        {
            var vulnerable = new ElementalAffinityProfile(ElementalAffinity.Vulnerable, default, default, default);

            Assert.That(vulnerable.ResolveDamage(Hit(ImbueElement.Fire, 4), true), Is.Zero,
                "A4: an imbued weapon cannot bypass a state immunity, even against a Vulnerable element.");
            Assert.That(vulnerable.ResolveDamage(Hit(ImbueElement.Fire, 4), false), Is.EqualTo(28f));
        }

        [Test]
        public void ADefinedProfile_Validates_AndAnUndefinedAffinityDoesNot()
        {
            Assert.That(default(ElementalAffinityProfile).TryValidate(out string error), Is.True, error);

            var broken = new ElementalAffinityProfile(default, (ElementalAffinity)9, default, default);
            Assert.That(broken.TryValidate(out error), Is.False);
            Assert.That(error, Does.Contain("affinity"));
            Assert.That(broken.ResolveDamage(Hit(ImbueElement.Ice, 3), false), Is.EqualTo(12f), "An undefined affinity reads as Normal.");
        }

        // ---- the Specter state immunity (A4) -----------------------------------------------------------------------------------

        [TestCase(SpecterStateType.Reposo, DamageType.Physical, true)]
        [TestCase(SpecterStateType.Persecucion, DamageType.Physical, true)]
        [TestCase(SpecterStateType.Reaparicion, DamageType.Physical, true)]
        [TestCase(SpecterStateType.Canalizacion, DamageType.Physical, false)]
        [TestCase(SpecterStateType.Detonacion, DamageType.Physical, false)]
        [TestCase(SpecterStateType.Recuperacion, DamageType.Physical, false)]
        [TestCase(SpecterStateType.Desvanecimiento, DamageType.Physical, true)]
        [TestCase(SpecterStateType.Desvanecido, DamageType.Physical, true)]
        [TestCase(SpecterStateType.Muerte, DamageType.Physical, true)]
        [TestCase(SpecterStateType.Desvanecimiento, DamageType.Magical, true)]
        [TestCase(SpecterStateType.Persecucion, DamageType.Magical, false)]
        public void TheSpecterStateRules_DecideWhetherTheEnemyIsImmuneToTheHit(SpecterStateType state, DamageType type, bool immune) =>
            Assert.That(EnemyCharacter.IsImmuneToHitByState(state, 100f, type), Is.EqualTo(immune));

        [Test]
        public void AHitWithoutAPositiveAmount_IsNeverAStateImmunity() =>
            Assert.That(EnemyCharacter.IsImmuneToHitByState(SpecterStateType.Persecucion, 0f, DamageType.Physical), Is.False);
    }
}
#endif

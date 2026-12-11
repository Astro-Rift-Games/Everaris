#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S4 and TASK-367 S2: an enemy has a per-element affinity (Vulnerable x2, Normal x1, Resistant x0.5, Immune x0),
    /// configurable, Normal for every element until Game Design assigns values (GD-28, FIX-162); its resistance term is zero. The profile
    /// answers the multiplier the whole imbued hit takes; the damage itself is adjusted by the target (see
    /// <c>ElementalDamageRulesTests</c> and the PlayMode pipeline fixture).
    /// </summary>
    public sealed class ElementalAffinityProfileTests
    {
        private static readonly ImbueElement[] Elements = { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic };

        [Test]
        public void ADefaultProfile_IsNormalForEveryElement()
        {
            ElementalAffinityProfile profile = default;

            foreach (ImbueElement element in Elements)
            {
                Assert.That(profile.GetAffinity(element), Is.EqualTo(ElementalAffinity.Normal), element.ToString());
                Assert.That(profile.GetMultiplier(element), Is.EqualTo(1f), $"{element}: S1, the hit is not changed.");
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
        public void TheMultiplier_FollowsTheAffinityOfTheElementOfTheHit()
        {
            var profile = new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Resistant, ElementalAffinity.Immune, ElementalAffinity.Normal);

            Assert.That(profile.GetMultiplier(ImbueElement.Fire), Is.EqualTo(2f), "Vulnerable x2");
            Assert.That(profile.GetMultiplier(ImbueElement.Ice), Is.EqualTo(0.5f), "Resistant x0.5");
            Assert.That(profile.GetMultiplier(ImbueElement.Lightning), Is.Zero, "Immune x0");
            Assert.That(profile.GetMultiplier(ImbueElement.Toxic), Is.EqualTo(1f), "Normal x1");
        }

        [Test]
        public void AnEnemy_HasNoResistance_SoTheMultiplierIsTheAffinityAlone()
        {
            // 2 x (1 - 0): the multiplier is exactly the affinity one, with no resistance term shaving it.
            var profile = new ElementalAffinityProfile(ElementalAffinity.Vulnerable, default, default, default);

            Assert.That(profile.GetMultiplier(ImbueElement.Fire), Is.EqualTo(ElementalDamageRules.GetAffinityMultiplier(ElementalAffinity.Vulnerable)));
        }

        [Test]
        public void NoElement_IsNeverAffinityScaled() =>
            Assert.That(new ElementalAffinityProfile(ElementalAffinity.Immune, ElementalAffinity.Immune, ElementalAffinity.Immune,
                ElementalAffinity.Immune).GetMultiplier(ImbueElement.None), Is.EqualTo(1f));

        [Test]
        public void ADefinedProfile_Validates_AndAnUndefinedAffinityDoesNot()
        {
            Assert.That(default(ElementalAffinityProfile).TryValidate(out string error), Is.True, error);

            var broken = new ElementalAffinityProfile(default, (ElementalAffinity)9, default, default);
            Assert.That(broken.TryValidate(out error), Is.False);
            Assert.That(error, Does.Contain("affinity"));
            Assert.That(broken.GetMultiplier(ImbueElement.Ice), Is.EqualTo(1f), "An undefined affinity reads as Normal.");
        }
    }
}
#endif

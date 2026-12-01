using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;

namespace Tests.EditMode.Enemies
{
    /// <summary>
    /// ART-32 Dispersión (TASK-361): which hits the incorporeal Specter absorbs, and when a peer presents the
    /// replicated absorbed-hit count as a scatter.
    /// </summary>
    [TestFixture]
    public sealed class SpecterScatterRulesTests
    {
        [TestCase(SpecterStateType.Reposo)]
        [TestCase(SpecterStateType.Persecucion)]
        [TestCase(SpecterStateType.Reaparicion)]
        public void PhysicalHitOnTheIncorporealBody_IsAbsorbed(SpecterStateType state)
        {
            Assert.That(SpecterRules.AbsorbsPhysicalHit(state, DamageType.Physical, 10f), Is.True);
        }

        [TestCase(SpecterStateType.Canalizacion)]
        [TestCase(SpecterStateType.Detonacion)]
        [TestCase(SpecterStateType.Recuperacion)]
        public void PhysicalHitOnTheManifestedBody_IsNotAbsorbed_ItDealsDamage(SpecterStateType state)
        {
            Assert.That(SpecterRules.AbsorbsPhysicalHit(state, DamageType.Physical, 10f), Is.False);
            Assert.That(SpecterRules.CalculateMitigatedDamage(state, 10f, DamageType.Physical), Is.EqualTo(10f));
        }

        [TestCase(SpecterStateType.Desvanecimiento)]
        [TestCase(SpecterStateType.Desvanecido)]
        [TestCase(SpecterStateType.Muerte)]
        public void FadesAndDeath_NeverScatter(SpecterStateType state)
        {
            Assert.That(SpecterRules.AbsorbsPhysicalHit(state, DamageType.Physical, 10f), Is.False);
        }

        [TestCase(DamageType.Magical)]
        [TestCase(DamageType.TrueDamage)]
        public void NonPhysicalHits_AreNotAbsorbed(DamageType damageType)
        {
            Assert.That(SpecterRules.AbsorbsPhysicalHit(SpecterStateType.Persecucion, damageType, 10f), Is.False);
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        public void EmptyHits_AreNotAbsorbed(float amount)
        {
            Assert.That(SpecterRules.AbsorbsPhysicalHit(SpecterStateType.Persecucion, DamageType.Physical, amount), Is.False);
        }

        [Test]
        public void Observer_FirstValidSample_IsBaselineOnly()
        {
            var observer = new SpecterScatterObserver();

            Assert.That(observer.Observe(true, 3), Is.False, "A count present at spawn or restore never replays.");
        }

        [Test]
        public void Observer_EachNewAbsorbedHit_ScattersOnce()
        {
            var observer = new SpecterScatterObserver();
            observer.Observe(true, 0);

            Assert.That(observer.Observe(true, 1), Is.True);
            Assert.That(observer.Observe(true, 1), Is.False);
            Assert.That(observer.Observe(true, 3), Is.True, "Coalesced hits between two samples scatter once.");
        }

        [Test]
        public void Observer_InvalidSamples_NeitherScatterNorMoveTheBaseline()
        {
            var observer = new SpecterScatterObserver();
            observer.Observe(true, 2);

            Assert.That(observer.Observe(false, 5), Is.False);
            Assert.That(observer.Observe(true, 2), Is.False);
        }

        [Test]
        public void Observer_LowerCountAfterARestore_IsANewBaseline()
        {
            var observer = new SpecterScatterObserver();
            observer.Observe(true, 5);

            Assert.That(observer.Observe(true, 2), Is.False);
            Assert.That(observer.Observe(true, 3), Is.True);
        }

        [Test]
        public void Observer_Reset_MakesTheNextSampleABaseline()
        {
            var observer = new SpecterScatterObserver();
            observer.Observe(true, 1);

            observer.Reset();

            Assert.That(observer.Observe(true, 4), Is.False);
        }
    }
}

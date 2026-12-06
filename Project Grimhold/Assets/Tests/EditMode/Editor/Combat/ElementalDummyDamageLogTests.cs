#if UNITY_EDITOR || DEVELOPMENT_BUILD
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348: the training dummy (Normal affinity) logs the total of a hit and, apart, the elemental part inside it. A hit without an
    /// elemental part is logged exactly as before.
    /// </summary>
    public sealed class ElementalDummyDamageLogTests
    {
        [Test]
        public void AHitWithAnElementalPart_LogsTheTotal_AndTheElementalPartInsideIt()
        {
            var log = new DummyDamageLog();

            log.Record(17f, 5f);

            Assert.That(log.LastDamage, Is.EqualTo(17f), "The total.");
            Assert.That(log.TotalDamage, Is.EqualTo(17f));
            Assert.That(log.LastElementalDamage, Is.EqualTo(5f));
            Assert.That(log.TotalElementalDamage, Is.EqualTo(5f));
            Assert.That(log.HitCount, Is.EqualTo(1));
        }

        [Test]
        public void AHitWithoutAnElementalPart_IsLoggedAsBefore()
        {
            var log = new DummyDamageLog();
            log.Record(10f, 3f);

            log.Record(5.5f);

            Assert.That(log.LastDamage, Is.EqualTo(5.5f));
            Assert.That(log.TotalDamage, Is.EqualTo(15.5f).Within(0.0001f));
            Assert.That(log.LastElementalDamage, Is.Zero, "The last hit had no elemental part.");
            Assert.That(log.TotalElementalDamage, Is.EqualTo(3f));
            Assert.That(log.HitCount, Is.EqualTo(2));
        }

        [TestCase(-2f, 0f)]
        [TestCase(float.NaN, 0f)]
        [TestCase(float.PositiveInfinity, 0f)]
        [TestCase(40f, 10f)]
        public void TheElementalPart_IsNeverNegative_NorNonNumeric_NorLargerThanTheHit(float elemental, float expected)
        {
            var log = new DummyDamageLog();

            log.Record(10f, elemental);

            Assert.That(log.LastElementalDamage, Is.EqualTo(expected));
        }

        [Test]
        public void AnIgnoredHit_LeavesTheElementalLogUntouched()
        {
            var log = new DummyDamageLog();
            log.Record(10f, 4f);

            log.Record(0f, 2f);
            log.Record(float.NaN, 2f);

            Assert.That(log.TotalElementalDamage, Is.EqualTo(4f));
            Assert.That(log.HitCount, Is.EqualTo(1));
        }

        [Test]
        public void Reset_ClearsTheElementalLogToo()
        {
            var log = new DummyDamageLog();
            log.Record(10f, 4f);

            log.Reset();

            Assert.That(log.LastElementalDamage, Is.Zero);
            Assert.That(log.TotalElementalDamage, Is.Zero);
            Assert.That(log.TotalDamage, Is.Zero);
        }
    }
}
#endif

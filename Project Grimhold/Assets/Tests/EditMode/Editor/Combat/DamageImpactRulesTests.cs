#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    public sealed class DamageImpactRulesTests
    {
        private static readonly EntityId Target = new EntityId(7);

        [TestCase(0f, true)]
        [TestCase(5f, true)]
        [TestCase(-0.01f, false)]
        [TestCase(float.NaN, false)]
        [TestCase(float.PositiveInfinity, false)]
        [TestCase(float.NegativeInfinity, false)]
        public void IsValidDamageAmount_RejectsNegativeAndNonFiniteOnly(float amount, bool expected)
        {
            Assert.That(DamageImpactRules.IsValidDamageAmount(amount), Is.EqualTo(expected));
        }

        [Test]
        public void IsValidImpactForSecondaryEffects_PositiveAppliedDamage_ReturnsTrue()
        {
            var result = new DamageResult(Target, true, 5f, 15f, false, DamageFailureReason.None);
            Assert.That(DamageImpactRules.IsValidImpactForSecondaryEffects(5f, in result), Is.True);
        }

        [Test]
        public void IsValidImpactForSecondaryEffects_MitigatedToZeroAppliedDamage_ReturnsTrue()
        {
            var result = new DamageResult(Target, true, 0f, 20f, false, DamageFailureReason.None);
            Assert.That(DamageImpactRules.IsValidImpactForSecondaryEffects(5f, in result), Is.True);
        }

        [Test]
        public void IsValidImpactForSecondaryEffects_ZeroBaseDamageWithInvalidAmount_ReturnsTrue()
        {
            var result = new DamageResult(Target, false, 0f, 20f, false, DamageFailureReason.InvalidAmount);
            Assert.That(DamageImpactRules.IsValidImpactForSecondaryEffects(0f, in result), Is.True);
        }

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        public void IsValidImpactForSecondaryEffects_NegativeOrNaNBaseDamage_ReturnsFalse(float requested)
        {
            var result = new DamageResult(Target, false, 0f, 20f, false, DamageFailureReason.InvalidAmount);
            Assert.That(DamageImpactRules.IsValidImpactForSecondaryEffects(requested, in result), Is.False);
        }

        [TestCase(DamageFailureReason.FriendlyFireBlocked)]
        [TestCase(DamageFailureReason.TargetUnavailable)]
        [TestCase(DamageFailureReason.TargetDead)]
        [TestCase(DamageFailureReason.InvalidTarget)]
        [TestCase(DamageFailureReason.SelfDamageRejected)]
        [TestCase(DamageFailureReason.MissingAuthority)]
        [TestCase(DamageFailureReason.RejectedByTarget)]
        public void IsValidImpactForSecondaryEffects_IntegralRejections_ReturnFalse(DamageFailureReason reason)
        {
            var result = new DamageResult(Target, false, 0f, 20f, false, reason);
            Assert.That(DamageImpactRules.IsValidImpactForSecondaryEffects(0f, in result), Is.False);
            Assert.That(DamageImpactRules.IsValidImpactForSecondaryEffects(5f, in result), Is.False);
        }

        [Test]
        public void IsValidImpactForSecondaryEffects_DefaultResult_ReturnsFalse()
        {
            Assert.That(DamageImpactRules.IsValidImpactForSecondaryEffects(0f, default), Is.False);
        }
    }
}
#endif

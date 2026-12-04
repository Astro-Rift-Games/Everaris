#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Character
{
    /// <summary>
    /// Movement dust is presentation only: footstep puffs follow the observed planar speed and the shared footstep
    /// cadence, and landing puffs follow the fall height. Both stay small and clamped so they never hide gameplay.
    /// </summary>
    public sealed class MovementDustRulesTests
    {
        private const float Reference = FootstepCadenceRules.DefaultReferenceSpeed;

        [TestCase(0f)]
        [TestCase(0.05f)]
        [TestCase(FootstepCadenceRules.MovingSpeedThreshold)]
        [TestCase(-2f)]
        [TestCase(float.NaN)]
        public void Footstep_StationaryOrInvalidSpeed_EmitsNothing(float speed)
        {
            Assert.That(MovementDustRules.TryResolveFootstep(speed, Reference, false, true, out _), Is.False);
        }

        [Test]
        public void Footstep_SnapSpeed_EmitsNothing()
        {
            float snap = Reference * FootstepCadenceRules.MaxPlausibleSpeedMultiplier + 1f;
            Assert.That(MovementDustRules.TryResolveFootstep(snap, Reference, false, true, out _), Is.False);
        }

        [Test]
        public void Footstep_Airborne_EmitsNothing()
        {
            Assert.That(MovementDustRules.TryResolveFootstep(Reference, Reference, true, true, out _), Is.False);
        }

        [Test]
        public void Footstep_InvalidReferenceSpeed_EmitsNothing()
        {
            Assert.That(MovementDustRules.TryResolveFootstep(Reference, 0f, false, true, out _), Is.False);
        }

        [Test]
        public void Footstep_Walking_EmitsASmallPuff()
        {
            Assert.That(MovementDustRules.TryResolveFootstep(Reference, Reference, false, true, out DustPuff puff), Is.True);
            Assert.That(puff.Count, Is.InRange(MovementDustRules.FootstepMinCount, MovementDustRules.FootstepMaxCount));
            Assert.That(puff.Size, Is.InRange(MovementDustRules.FootstepMinSize, MovementDustRules.FootstepMaxSize));
            Assert.That(puff.Alpha, Is.InRange(MovementDustRules.FootstepMinAlpha, MovementDustRules.FootstepMaxAlpha));
        }

        [Test]
        public void Footstep_ScalesWithSpeed()
        {
            MovementDustRules.TryResolveFootstep(Reference * 0.5f, Reference, false, true, out DustPuff slow);
            MovementDustRules.TryResolveFootstep(Reference * 1.5f, Reference, false, true, out DustPuff fast);

            Assert.That(fast.Size, Is.GreaterThan(slow.Size));
            Assert.That(fast.Alpha, Is.GreaterThan(slow.Alpha));
            Assert.That(fast.Count, Is.GreaterThanOrEqualTo(slow.Count));
        }

        [Test]
        public void Footstep_IsClampedAtTheMaximum()
        {
            float nearSnap = Reference * FootstepCadenceRules.MaxPlausibleSpeedMultiplier;
            Assert.That(MovementDustRules.TryResolveFootstep(nearSnap, Reference, false, true, out DustPuff puff), Is.True);
            Assert.That(puff.Count, Is.EqualTo(MovementDustRules.FootstepMaxCount));
            Assert.That(puff.Size, Is.EqualTo(MovementDustRules.FootstepMaxSize).Within(1e-5f));
            Assert.That(puff.Alpha, Is.EqualTo(MovementDustRules.FootstepMaxAlpha).Within(1e-5f));
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void Landing_NoOrInvalidFall_EmitsNothing(float fallHeight)
        {
            Assert.That(MovementDustRules.TryResolveLanding(fallHeight, true, out _), Is.False);
        }

        [Test]
        public void Landing_GrowsWithFallHeight()
        {
            MovementDustRules.TryResolveLanding(1f, true, out DustPuff small);
            MovementDustRules.TryResolveLanding(2f, true, out DustPuff big);

            Assert.That(big.Count, Is.GreaterThan(small.Count));
            Assert.That(big.Size, Is.GreaterThan(small.Size));
            Assert.That(big.Alpha, Is.GreaterThan(small.Alpha));
        }

        [Test]
        public void Landing_IsClampedAtTheMaximum()
        {
            MovementDustRules.TryResolveLanding(MovementDustRules.LandingMaxFallHeight, true, out DustPuff atMax);
            MovementDustRules.TryResolveLanding(MovementDustRules.LandingMaxFallHeight * 10f, true, out DustPuff huge);

            Assert.That(huge.Count, Is.EqualTo(MovementDustRules.LandingMaxCount));
            Assert.That(huge.Count, Is.EqualTo(atMax.Count));
            Assert.That(huge.Size, Is.EqualTo(atMax.Size).Within(1e-5f));
            Assert.That(huge.Alpha, Is.EqualTo(atMax.Alpha).Within(1e-5f));
        }

        [Test]
        public void Landing_IsStrongerThanAnyFootstep()
        {
            MovementDustRules.TryResolveFootstep(
                Reference * FootstepCadenceRules.MaxPlausibleSpeedMultiplier, Reference, false, true, out DustPuff step);
            MovementDustRules.TryResolveLanding(0.1f, true, out DustPuff landing);

            Assert.That(landing.Count, Is.GreaterThan(step.Count));
            Assert.That(landing.Size, Is.GreaterThanOrEqualTo(step.Size));
        }

        [Test]
        public void Footstep_Hidden_EmitsNothing()
        {
            Assert.That(MovementDustRules.TryResolveFootstep(Reference, Reference, false, false, out _), Is.False);
        }

        [Test]
        public void Landing_Hidden_EmitsNothing()
        {
            Assert.That(MovementDustRules.TryResolveLanding(2f, false, out _), Is.False);
        }

        [Test]
        public void StepTimer_FiresImmediatelyThenWaitsTheInterval()
        {
            float timer = 0f;
            Assert.That(MovementDustRules.AdvanceStepTimer(ref timer, 0.016f, 0.35f), Is.True);
            Assert.That(timer, Is.EqualTo(0.35f).Within(1e-5f));
            Assert.That(MovementDustRules.AdvanceStepTimer(ref timer, 0.2f, 0.35f), Is.False);
            Assert.That(MovementDustRules.AdvanceStepTimer(ref timer, 0.2f, 0.35f), Is.True);
        }

        [Test]
        public void StepTimer_ShorterIntervalAfterSpeedingUp_DoesNotWaitForTheOldInterval()
        {
            float timer = 0.35f;
            Assert.That(MovementDustRules.AdvanceStepTimer(ref timer, 0.05f, 0.15f), Is.False);
            Assert.That(timer, Is.LessThanOrEqualTo(0.1f + 1e-5f));
        }
    }
}
#endif

#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Character
{
    /// <summary>
    /// The enemy death effect is presentation only: it follows the confirmed alive-to-dead transition once, only while
    /// the local viewer sees the enemy, and never for an enemy that is already dead when first observed.
    /// </summary>
    public sealed class EnemyDeathVfxRulesTests
    {
        private static bool Observe(HealthAudioObserver observer, bool isAlive, bool isVisible, EnemyDeathVfxStyle style)
        {
            HealthAudioCue cue = observer.Observe(true, isAlive, isAlive ? 10f : 0f);
            return EnemyDeathVfxRules.ShouldPlay(cue, style, isVisible);
        }

        [Test]
        public void StyleFor_Undead_IsAshDissolve()
        {
            Assert.That(EnemyDeathVfxRules.StyleFor(EnemyDeathVfxFamily.Undead), Is.EqualTo(EnemyDeathVfxStyle.AshDissolve));
        }

        [Test]
        public void StyleFor_Slime_IsSlimeSplash()
        {
            Assert.That(EnemyDeathVfxRules.StyleFor(EnemyDeathVfxFamily.Slime), Is.EqualTo(EnemyDeathVfxStyle.SlimeSplash));
        }

        [Test]
        public void StyleFor_Unknown_IsNone()
        {
            Assert.That(EnemyDeathVfxRules.StyleFor(EnemyDeathVfxFamily.Unknown), Is.EqualTo(EnemyDeathVfxStyle.None));
            Assert.That(EnemyDeathVfxRules.StyleFor((EnemyDeathVfxFamily)99), Is.EqualTo(EnemyDeathVfxStyle.None));
        }

        [Test]
        public void AliveToDead_WhileVisible_PlaysOnce()
        {
            var observer = new HealthAudioObserver();
            Assert.That(Observe(observer, true, true, EnemyDeathVfxStyle.AshDissolve), Is.False, "Baseline sample.");
            Assert.That(Observe(observer, false, true, EnemyDeathVfxStyle.AshDissolve), Is.True);
            Assert.That(Observe(observer, false, true, EnemyDeathVfxStyle.AshDissolve), Is.False, "Repeated dead samples must not replay.");
            Assert.That(Observe(observer, false, true, EnemyDeathVfxStyle.AshDissolve), Is.False);
        }

        [Test]
        public void AliveToDead_WhileHidden_DoesNotPlay_NorLaterWhenVisible()
        {
            var observer = new HealthAudioObserver();
            Observe(observer, true, false, EnemyDeathVfxStyle.SlimeSplash);
            Assert.That(Observe(observer, false, false, EnemyDeathVfxStyle.SlimeSplash), Is.False, "Hidden: no leak.");
            Assert.That(Observe(observer, false, true, EnemyDeathVfxStyle.SlimeSplash), Is.False, "Seen later: the death was already consumed.");
        }

        [Test]
        public void AlreadyDeadAtFirstObservation_DoesNotPlay()
        {
            var observer = new HealthAudioObserver();
            Assert.That(Observe(observer, false, true, EnemyDeathVfxStyle.AshDissolve), Is.False, "Late join or Host Migration restore.");
            Assert.That(Observe(observer, false, true, EnemyDeathVfxStyle.AshDissolve), Is.False);
        }

        [Test]
        public void StyleNone_NeverPlays()
        {
            var observer = new HealthAudioObserver();
            Observe(observer, true, true, EnemyDeathVfxStyle.None);
            Assert.That(Observe(observer, false, true, EnemyDeathVfxStyle.None), Is.False);
        }

        [Test]
        public void NonDeathCues_NeverPlay()
        {
            Assert.That(EnemyDeathVfxRules.ShouldPlay(HealthAudioCue.None, EnemyDeathVfxStyle.AshDissolve, true), Is.False);
            Assert.That(EnemyDeathVfxRules.ShouldPlay(HealthAudioCue.TakeDamage, EnemyDeathVfxStyle.AshDissolve, true), Is.False);
        }

        [Test]
        public void IsVisible_FollowsAppliedAlphaAboveZero()
        {
            Assert.That(EnemyDeathVfxRules.IsVisible(0f), Is.False);
            Assert.That(EnemyDeathVfxRules.IsVisible(0.05f), Is.True);
            Assert.That(EnemyDeathVfxRules.IsVisible(1f), Is.True);
        }
    }
}
#endif

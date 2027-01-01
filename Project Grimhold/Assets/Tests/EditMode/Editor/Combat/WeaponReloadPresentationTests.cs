#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    public sealed class WeaponReloadPresentationTests
    {
        private const float DeltaTime = 0.02f;
        private const float ReloadSeconds = 1f; // 50 ticks

        [Test]
        public void LoadedWeapon_IsLoadedWithoutProgress()
        {
            AssertPhase(Resolve(default, 100), WeaponReloadPhase.Loaded, 0f, 0f);
        }

        [Test]
        public void Shot_IsUnloadedUntilTheReloadStarts()
        {
            WeaponReloadState state = default;
            state.MarkShot();
            AssertPhase(Resolve(state, 100), WeaponReloadPhase.Unloaded, 0f, 0f);
        }

        [TestCase(100, 1f, 1f)]
        [TestCase(125, 0.5f, 0.5f)]
        [TestCase(149, 0.02f, 0.02f)]
        public void Reload_ReportsRemainingTimeOnTheRenderClock(int renderTick, float remaining, float normalized)
        {
            AssertPhase(Resolve(ReloadingFrom(100), renderTick), WeaponReloadPhase.Reloading, remaining, normalized);
        }

        [Test]
        public void ReloadNotStartedOnTheRenderClock_IsStillUnloaded()
        {
            AssertPhase(Resolve(ReloadingFrom(100), 98), WeaponReloadPhase.Unloaded, 0f, 0f);
        }

        [Test]
        public void ExpiredDeadline_NeverShowsLoadedBeforeTheAuthorityConfirmsIt()
        {
            WeaponReloadState state = ReloadingFrom(100);
            AssertPhase(Resolve(state, 160), WeaponReloadPhase.Reloading, 0f, 0f);
            state.Advance(150, DeltaTime, ReloadSeconds, true);
            AssertPhase(Resolve(state, 160), WeaponReloadPhase.Loaded, 0f, 0f);
        }

        [Test]
        public void Cancellation_DiscardsProgress_AndTheNextReloadStartsFull()
        {
            WeaponReloadState state = ReloadingFrom(100);
            state.Advance(125, DeltaTime, ReloadSeconds, false);
            AssertPhase(Resolve(state, 126), WeaponReloadPhase.Unloaded, 0f, 0f);
            state.Advance(200, DeltaTime, ReloadSeconds, true);
            AssertPhase(Resolve(state, 200), WeaponReloadPhase.Reloading, 1f, 1f);
        }

        [TestCase(-1f, DeltaTime)]
        [TestCase(float.NaN, DeltaTime)]
        [TestCase(0f, DeltaTime)]
        [TestCase(1f, 0f)]
        [TestCase(1f, float.NaN)]
        public void InvalidTiming_ShowsUnloadedWithoutProgress(float seconds, float deltaTime)
        {
            WeaponReloadPresentation result = WeaponReloadPresentation.Resolve(ReloadingFrom(100), 2.2d, deltaTime, seconds);
            AssertPhase(result, WeaponReloadPhase.Unloaded, 0f, 0f);
        }

        private static WeaponReloadState ReloadingFrom(int tick)
        {
            WeaponReloadState state = default;
            state.MarkShot();
            state.Advance(tick, DeltaTime, ReloadSeconds, true);
            return state;
        }

        private static WeaponReloadPresentation Resolve(WeaponReloadState state, int renderTick) =>
            WeaponReloadPresentation.Resolve(state, (double)renderTick * DeltaTime, DeltaTime, ReloadSeconds);

        private static void AssertPhase(WeaponReloadPresentation actual, WeaponReloadPhase phase, float remaining, float normalized)
        {
            Assert.That(actual.Phase, Is.EqualTo(phase));
            Assert.That(actual.RemainingSeconds, Is.EqualTo(remaining).Within(0.0001f));
            Assert.That(actual.NormalizedRemaining, Is.EqualTo(normalized).Within(0.0001f));
        }
    }
}
#endif

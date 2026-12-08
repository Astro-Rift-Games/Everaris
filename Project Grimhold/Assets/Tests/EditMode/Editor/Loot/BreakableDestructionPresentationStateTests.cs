using NUnit.Framework;

namespace Tests.EditMode.Loot
{
    public sealed class BreakableDestructionPresentationStateTests
    {
        // Explosion: sheet frames 2..7 (split, burst, fall, impact, settle, remains); total 0.47 s.
        private static readonly float[] Durations = { 0.06f, 0.06f, 0.06f, 0.07f, 0.07f, 0.15f };
        private const int LastFrame = 5;

        [Test]
        public void SeededIntact_IsNeitherCrackedNorPlaying()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(destroyed: false, damaged: false);

            Assert.That(state.IsCracked, Is.False);
            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Advance(5f, Durations), Is.Zero);
        }

        [Test]
        public void SeededDamagedAlive_IsCrackedWithoutPlaying()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(destroyed: false, damaged: true);

            Assert.That(state.IsCracked, Is.True);
            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Advance(5f, Durations), Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SeededAlreadyDestroyed_ShowsTheLastFrameAndNeverPlays(bool damaged)
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(destroyed: true, damaged: damaged);

            Assert.That(state.IsCracked, Is.False, "A destroyed breakable is not cracked.");
            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Advance(0f, Durations), Is.EqualTo(LastFrame));
            Assert.That(state.Observe(true, false), Is.False);
            Assert.That(state.Advance(0.1f, Durations), Is.EqualTo(LastFrame));
            Assert.That(state.IsPlaying, Is.False);
        }

        [Test]
        public void ObservedDamage_CracksWithoutPlayingAndHealingUncracks()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(destroyed: false, damaged: false);

            Assert.That(state.Observe(destroyed: false, damaged: true), Is.False);
            Assert.That(state.IsCracked, Is.True);
            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Observe(destroyed: false, damaged: true), Is.False);
            Assert.That(state.IsCracked, Is.True, "Cracked is a state, not a one-shot.");

            Assert.That(state.Observe(destroyed: false, damaged: false), Is.False);
            Assert.That(state.IsCracked, Is.False);
        }

        [Test]
        public void ObservingBeforeInitialization_OnlySeedsTheBaseline()
        {
            var destroyedFirst = new BreakableDestructionPresentationState();
            Assert.That(destroyedFirst.Observe(true, false), Is.False);
            Assert.That(destroyedFirst.IsPlaying, Is.False);
            Assert.That(destroyedFirst.Advance(0f, Durations), Is.EqualTo(LastFrame));

            var crackedFirst = new BreakableDestructionPresentationState();
            Assert.That(crackedFirst.Observe(false, true), Is.False);
            Assert.That(crackedFirst.IsCracked, Is.True);
            Assert.That(crackedFirst.Observe(true, false), Is.True, "A later transition still plays.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DestroyedEdge_FromIntactOrCracked_StartsTheExplosionAtItsFirstFrame(bool crackedBefore)
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(destroyed: false, damaged: crackedBefore);

            Assert.That(state.Observe(destroyed: true, damaged: false), Is.True);
            Assert.That(state.IsPlaying, Is.True);
            Assert.That(state.IsCracked, Is.False, "The explosion replaces the cracked look.");
            Assert.That(state.Advance(0f, Durations), Is.Zero);
        }

        [Test]
        public void DestroyedEdge_ReportingDamagedToo_IsStillNotCracked()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(destroyed: false, damaged: true);

            Assert.That(state.Observe(destroyed: true, damaged: true), Is.True);
            Assert.That(state.IsCracked, Is.False);
        }

        [TestCase(0.0f, 0)]
        [TestCase(0.059f, 0)]
        [TestCase(0.061f, 1)]
        [TestCase(0.119f, 1)]
        [TestCase(0.121f, 2)]
        [TestCase(0.179f, 2)]
        [TestCase(0.181f, 3)]
        [TestCase(0.249f, 3)]
        [TestCase(0.251f, 4)]
        [TestCase(0.319f, 4)]
        [TestCase(0.321f, 5)]
        [TestCase(0.469f, 5)]
        public void Playback_AdvancesByCumulativeFrameDurations(float elapsed, int expectedFrame)
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            state.Observe(true, false);

            Assert.That(state.Advance(elapsed, Durations), Is.EqualTo(expectedFrame));
            Assert.That(state.IsPlaying, Is.True, "The last frame still holds for its own duration.");
        }

        [Test]
        public void AfterTheTotalDuration_HoldsTheLastFrameAndStopsPlaying()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            state.Observe(true, false);

            Assert.That(state.Advance(0.48f, Durations), Is.EqualTo(LastFrame));
            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Advance(10f, Durations), Is.EqualTo(LastFrame));
        }

        [Test]
        public void AccumulatesDeltaTimeAcrossCalls()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            state.Observe(true, false);

            state.Advance(0.04f, Durations);
            Assert.That(state.Advance(0.04f, Durations), Is.EqualTo(1));
        }

        [Test]
        public void RepeatedObservationOfDestruction_NeverRestartsPlayback()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            Assert.That(state.Observe(true, false), Is.True);
            state.Advance(0.25f, Durations);

            Assert.That(state.Observe(true, false), Is.False);
            Assert.That(state.Observe(false, false), Is.False);
            Assert.That(state.Observe(true, false), Is.False);
            Assert.That(state.Advance(0f, Durations), Is.EqualTo(4));

            state.Advance(1f, Durations);
            Assert.That(state.Observe(true, false), Is.False);
            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Advance(0f, Durations), Is.EqualTo(LastFrame));
        }

        [Test]
        public void NegativeDeltaTime_NeverRewinds()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            state.Observe(true, false);
            state.Advance(0.1f, Durations);

            Assert.That(state.Advance(-1f, Durations), Is.EqualTo(1));
        }

        [Test]
        public void Complete_SnapsToTheLastFrameAndDoesNotReplayOnReenable()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            state.Observe(true, false);
            state.Complete();

            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Advance(0f, Durations), Is.EqualTo(LastFrame));
            Assert.That(state.Observe(true, false), Is.False);
        }

        [Test]
        public void Complete_BeforeDestruction_KeepsTheCurrentLook()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, true);
            state.Complete();

            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.IsCracked, Is.True);
            Assert.That(state.Advance(0f, Durations), Is.Zero);
        }

        [Test]
        public void PlayedToEnd_IsFalseUntilALiveExplosionRunsThroughAllItsFrames()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            Assert.That(state.PlayedToEnd, Is.False);

            Assert.That(state.Observe(true, false), Is.True);
            Assert.That(state.PlayedToEnd, Is.False);
            state.Advance(0.3f, Durations);
            Assert.That(state.PlayedToEnd, Is.False, "mid-playback");
            state.Advance(0.169f, Durations);
            Assert.That(state.PlayedToEnd, Is.False, "the last frame still holds for its own duration");

            state.Advance(0.01f, Durations);
            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.PlayedToEnd, Is.True);
            state.Advance(5f, Durations);
            Assert.That(state.PlayedToEnd, Is.True, "stays true once reached");
        }

        [Test]
        public void PlayedToEnd_IsNeverSetByCompletingEarly()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            state.Observe(true, false);
            state.Advance(0.1f, Durations);
            state.Complete();

            Assert.That(state.IsPlaying, Is.False);
            Assert.That(state.Advance(5f, Durations), Is.EqualTo(LastFrame));
            Assert.That(state.PlayedToEnd, Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PlayedToEnd_IsNeverSetForABreakableSeededAlreadyDestroyed(bool damaged)
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(destroyed: true, damaged: damaged);

            state.Advance(0f, Durations);
            state.Advance(5f, Durations);
            Assert.That(state.Observe(true, false), Is.False);
            Assert.That(state.PlayedToEnd, Is.False);

            var observedFirst = new BreakableDestructionPresentationState();
            observedFirst.Observe(true, false);
            observedFirst.Advance(5f, Durations);
            Assert.That(observedFirst.PlayedToEnd, Is.False, "the first observation only seeds the baseline");
        }

        [Test]
        public void Initialize_ClearsPlayedToEnd()
        {
            var state = new BreakableDestructionPresentationState();
            state.Initialize(false, false);
            state.Observe(true, false);
            state.Advance(5f, Durations);
            Assert.That(state.PlayedToEnd, Is.True);

            state.Initialize(true, false);
            Assert.That(state.PlayedToEnd, Is.False);
        }
    }
}

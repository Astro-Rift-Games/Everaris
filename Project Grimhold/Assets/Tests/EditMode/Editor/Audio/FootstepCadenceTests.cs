#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Audio
{
    /// <summary>
    /// Footstep cadence follows the observed planar speed: the authored walk interval at the reference
    /// speed, proportionally shorter when faster (sprint), and silence when standing still.
    /// </summary>
    public sealed class FootstepCadenceTests
    {
        private const float BaseInterval = 0.35f;
        private const float ReferenceSpeed = 4f;
        private const float MinInterval = 0.15f;
        private const float WalkSpeed = 4f;
        private const float SprintSpeed = 6f;

        private GameObject _host;

        [TearDown]
        public void TearDown()
        {
            if (_host != null) Object.DestroyImmediate(_host);
        }

        private static bool Resolve(float observedSpeed, out float interval)
        {
            return FootstepCadenceRules.TryResolveInterval(BaseInterval, ReferenceSpeed, observedSpeed, MinInterval, out interval);
        }

        [Test]
        public void ReferenceSpeed_KeepsTheAuthoredInterval()
        {
            Assert.That(Resolve(WalkSpeed, out float interval), Is.True);
            Assert.That(interval, Is.EqualTo(BaseInterval).Within(1e-5f));
        }

        [Test]
        public void SprintSpeed_ShortensTheIntervalProportionally()
        {
            Assert.That(Resolve(SprintSpeed, out float interval), Is.True);
            Assert.That(interval, Is.EqualTo(BaseInterval * ReferenceSpeed / SprintSpeed).Within(1e-5f));
        }

        [TestCase(0f)]
        [TestCase(0.05f)]
        [TestCase(FootstepCadenceRules.MovingSpeedThreshold)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        public void StandingStillOrInvalidSpeed_EmitsNoSteps(float observedSpeed)
        {
            Assert.That(Resolve(observedSpeed, out _), Is.False);
        }

        [Test]
        public void VeryFastMotion_IsClampedToTheMinimumInterval()
        {
            // 15 u/s -> raw 0.0933 s, below the 0.15 s floor but still plausible walking/running motion.
            Assert.That(Resolve(15f, out float interval), Is.True);
            Assert.That(interval, Is.EqualTo(MinInterval).Within(1e-5f));
        }

        [Test]
        public void VerySlowMotion_IsClampedToTwiceTheAuthoredInterval()
        {
            // 1 u/s -> raw 1.4 s; creeping still steps, but never slower than 2x the authored interval.
            Assert.That(Resolve(1f, out float interval), Is.True);
            Assert.That(interval, Is.EqualTo(BaseInterval * FootstepCadenceRules.MaxIntervalMultiplier).Within(1e-5f));
        }

        [Test]
        public void SnapSpeeds_AboveThePlausibleMaximum_AreNotWalking()
        {
            float justOver = ReferenceSpeed * FootstepCadenceRules.MaxPlausibleSpeedMultiplier + 0.5f;
            Assert.That(Resolve(justOver, out _), Is.False, "A teleport or respawn snap must not read as running.");
        }

        [TestCase(0f, 4f)]
        [TestCase(-0.35f, 4f)]
        [TestCase(0.35f, 0f)]
        [TestCase(0.35f, -4f)]
        public void InvalidConfiguration_EmitsNoSteps(float baseInterval, float referenceSpeed)
        {
            bool resolved = FootstepCadenceRules.TryResolveInterval(baseInterval, referenceSpeed, 4f, MinInterval, out _);
            Assert.That(resolved, Is.False);
        }

        [Test]
        public void MinIntervalAboveTheBaseInterval_NeverInvertsTheClamp()
        {
            bool resolved = FootstepCadenceRules.TryResolveInterval(0.1f, ReferenceSpeed, SprintSpeed, 0.2f, out float interval);
            Assert.That(resolved, Is.True);
            Assert.That(interval, Is.EqualTo(0.2f).Within(1e-5f));
        }

        // --- Presenter wiring -------------------------------------------------

        [Test]
        public void Presenter_AtSprintSpeed_StepsEveryShortenedInterval()
        {
            PlayerAudioPresenter presenter = CreatePresenter();
            float sprintInterval = BaseInterval * ReferenceSpeed / SprintSpeed;

            Assert.That(presenter.PollTimerFootstep(true, 0.01f, SprintSpeed), Is.EqualTo(AudioKeys.Step), "first step is immediate");
            Assert.That(presenter.PollTimerFootstep(true, sprintInterval - 0.03f, SprintSpeed), Is.Null, "inside the sprint interval");
            Assert.That(presenter.PollTimerFootstep(true, 0.04f, SprintSpeed), Is.EqualTo(AudioKeys.Step), "sprint interval elapsed, well before the walk interval");
        }

        [Test]
        public void Presenter_AtWalkSpeed_KeepsTheAuthoredCadence()
        {
            PlayerAudioPresenter presenter = CreatePresenter();

            Assert.That(presenter.PollTimerFootstep(true, 0.01f, WalkSpeed), Is.EqualTo(AudioKeys.Step));
            Assert.That(presenter.PollTimerFootstep(true, BaseInterval - 0.03f, WalkSpeed), Is.Null);
            Assert.That(presenter.PollTimerFootstep(true, 0.04f, WalkSpeed), Is.EqualTo(AudioKeys.Step));
        }

        [Test]
        public void Presenter_ZeroObservedSpeed_EmitsNothing_AndRestartsImmediatelyOnMovement()
        {
            PlayerAudioPresenter presenter = CreatePresenter();

            Assert.That(presenter.PollTimerFootstep(true, 0.01f, WalkSpeed), Is.EqualTo(AudioKeys.Step));
            Assert.That(presenter.PollTimerFootstep(true, 1f, 0f), Is.Null, "IsMoving but not displacing (blocked): silent");
            Assert.That(presenter.PollTimerFootstep(true, 0.01f, WalkSpeed), Is.EqualTo(AudioKeys.Step), "timer was reset");
        }

        [Test]
        public void Presenter_StartingToSprintMidInterval_DoesNotWaitForTheOldWalkInterval()
        {
            PlayerAudioPresenter presenter = CreatePresenter();
            float sprintInterval = BaseInterval * ReferenceSpeed / SprintSpeed;

            Assert.That(presenter.PollTimerFootstep(true, 0.01f, WalkSpeed), Is.EqualTo(AudioKeys.Step), "walking step arms a 0.35 s timer");
            Assert.That(presenter.PollTimerFootstep(true, 0.01f, SprintSpeed), Is.Null);
            Assert.That(presenter.PollTimerFootstep(true, sprintInterval, SprintSpeed), Is.EqualTo(AudioKeys.Step),
                "the pending timer is capped to the sprint interval");
        }

        [Test]
        public void Presenter_TwoArgumentOverload_StillUsesTheReferenceSpeed()
        {
            PlayerAudioPresenter presenter = CreatePresenter();

            Assert.That(presenter.PollTimerFootstep(true, 0.1f), Is.EqualTo(AudioKeys.Step));
            Assert.That(presenter.PollTimerFootstep(true, 0.1f), Is.Null);
            Assert.That(presenter.PollTimerFootstep(true, 0.3f), Is.EqualTo(AudioKeys.Step));
        }

        [Test]
        public void Presenter_Disabled_NeverStepsAtAnySpeed()
        {
            PlayerAudioPresenter presenter = CreatePresenter(enableTimerFootsteps: false);

            Assert.That(presenter.PollTimerFootstep(true, 1f, SprintSpeed), Is.Null);
        }

        // --- Observed speed from rendered positions (frame rate independence) ---

        /// <summary>
        /// Drives the presenter with real transform positions the way LateUpdate does. A tick rate above zero steps
        /// the position only on ticks (render position repeats between them); zero moves it every frame.
        /// </summary>
        private List<float> SimulateSteps(
            PlayerAudioPresenter presenter, float speed, float tickRate, float fps, float seconds, float jumpAtSecond = -1f, float jumpDistance = 0f)
        {
            var stepTimes = new List<float>();
            float dt = 1f / fps;
            int frames = Mathf.RoundToInt(seconds * fps);
            float jump = 0f;
            for (int frame = 1; frame <= frames; frame++)
            {
                float time = frame * dt;
                float simulated = tickRate > 0f ? Mathf.Floor(time * tickRate + 1e-4f) / tickRate : time;
                if (jumpAtSecond >= 0f && time >= jumpAtSecond)
                {
                    jump = jumpDistance;
                }

                _host.transform.position = new Vector3(speed * simulated + jump, 0f, 0f);
                float observed = presenter.SampleObservedPlanarSpeed(dt);
                if (presenter.PollTimerFootstep(true, dt, observed) != null)
                {
                    stepTimes.Add(time);
                }
            }

            return stepTimes;
        }

        private static float MeanInterval(List<float> stepTimes)
        {
            Assert.That(stepTimes.Count, Is.GreaterThanOrEqualTo(4), "the presenter must keep stepping");
            return (stepTimes[stepTimes.Count - 1] - stepTimes[0]) / (stepTimes.Count - 1);
        }

        [TestCase(6f, 64f, 240f, 0.2333f)]
        [TestCase(6f, 64f, 144f, 0.2333f)]
        [TestCase(6f, 64f, 360f, 0.2333f)]
        [TestCase(6f, 64f, 60f, 0.2333f)]
        [TestCase(4f, 32f, 240f, 0.35f)]
        [TestCase(4f, 32f, 60f, 0.35f)]
        [TestCase(6f, 0f, 144f, 0.2333f)]
        [TestCase(4f, 0f, 60f, 0.35f)]
        public void Presenter_RenderPositionsSteppedOnTicks_KeepTheCadenceAtAnyFrameRate(float speed, float tickRate, float fps, float expectedInterval)
        {
            PlayerAudioPresenter presenter = CreatePresenter();

            List<float> steps = SimulateSteps(presenter, speed, tickRate, fps, seconds: 4f);

            Assert.That(MeanInterval(steps), Is.EqualTo(expectedInterval).Within(0.02f));
        }

        [Test]
        public void Presenter_StandingStill_NeverSteps_EvenWhenTheStateSaysMoving()
        {
            PlayerAudioPresenter presenter = CreatePresenter();

            List<float> steps = SimulateSteps(presenter, speed: 0f, tickRate: 64f, fps: 240f, seconds: 2f);

            Assert.That(steps, Is.Empty);
        }

        [Test]
        public void Presenter_TeleportFromStandstill_DoesNotStep()
        {
            PlayerAudioPresenter presenter = CreatePresenter();

            List<float> steps = SimulateSteps(presenter, speed: 0f, tickRate: 64f, fps: 144f, seconds: 3f, jumpAtSecond: 1f, jumpDistance: 50f);

            Assert.That(steps, Is.Empty, "a single large jump is a snap, not walking");
        }

        [Test]
        public void Presenter_TeleportWhileSprinting_DoesNotBurstSteps()
        {
            PlayerAudioPresenter presenter = CreatePresenter();

            List<float> steps = SimulateSteps(presenter, speed: 6f, tickRate: 64f, fps: 144f, seconds: 4f, jumpAtSecond: 2f, jumpDistance: 50f);

            float shortest = float.MaxValue;
            for (int i = 1; i < steps.Count; i++)
            {
                shortest = Mathf.Min(shortest, steps[i] - steps[i - 1]);
            }

            Assert.That(shortest, Is.GreaterThanOrEqualTo(0.2f), "no step may follow another faster than the sprint cadence");
        }

        private PlayerAudioPresenter CreatePresenter(bool enableTimerFootsteps = true)
        {
            _host = new GameObject("FootstepCadenceTestHost");
            var presenter = _host.AddComponent<PlayerAudioPresenter>();
            var serialized = new SerializedObject(presenter);
            serialized.FindProperty("_enableTimerFootsteps").boolValue = enableTimerFootsteps;
            serialized.FindProperty("_stepInterval").floatValue = BaseInterval;
            serialized.FindProperty("_referenceSpeed").floatValue = ReferenceSpeed;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return presenter;
        }
    }
}
#endif

using NUnit.Framework;
using UnityEngine;

public sealed class ObservedMotionTests
{
    private const float Frame = 1f / 60f;

    [Test]
    public void Observe_FirstPosition_IsOnlyABaseline()
    {
        var motion = new ObservedMotion();

        motion.Observe(new Vector2(3f, 4f), Frame);

        Assert.That(motion.HasRecentMotion, Is.False);
        Assert.That(motion.Direction, Is.EqualTo(Vector2.zero));
        Assert.That(motion.Speed, Is.EqualTo(0f));
    }

    [Test]
    public void Observe_Movement_ReportsDirectionAndSpeed()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);

        // 0.06 + 0.08 along a 3-4-5 triangle: 0.1 units in 1/60 s is the 6 u/s sprint speed.
        motion.Observe(new Vector2(0.06f, 0.08f), Frame);

        Assert.That(motion.HasRecentMotion, Is.True);
        Assert.That(motion.Direction.x, Is.EqualTo(0.6f).Within(0.0001f));
        Assert.That(motion.Direction.y, Is.EqualTo(0.8f).Within(0.0001f));
        Assert.That(motion.Speed, Is.EqualTo(6f).Within(0.01f));
    }

    [Test]
    public void Observe_RepeatedRenderPosition_HoldsTheMotionThenReleasesIt()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);
        motion.Observe(new Vector2(0.1f, 0f), Frame);

        for (int frame = 0; frame < 6; frame++)
        {
            motion.Observe(new Vector2(0.1f, 0f), Frame);
        }

        Assert.That(motion.HasRecentMotion, Is.True, "0.1 s without a new position is still inside the hold");
        Assert.That(motion.Speed, Is.EqualTo(6f).Within(0.01f), "a repeated position is not a stop");

        for (int frame = 0; frame < 12; frame++)
        {
            motion.Observe(new Vector2(0.1f, 0f), Frame);
        }

        Assert.That(motion.HasRecentMotion, Is.False, "0.3 s standing still releases the motion");
        Assert.That(motion.Speed, Is.EqualTo(0f));
    }

    [Test]
    public void Observe_TeleportSnapWhileMoving_IsIgnored()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);
        motion.Observe(new Vector2(0.1f, 0f), Frame);

        motion.Observe(new Vector2(0.1f, 40f), Frame);

        Assert.That(motion.Direction.x, Is.EqualTo(1f).Within(0.0001f), "the direction still points along the walk, not at the teleport");
        Assert.That(motion.Direction.y, Is.EqualTo(0f).Within(0.0001f));
        Assert.That(motion.Speed, Is.EqualTo(6f).Within(0.01f));
    }

    [Test]
    public void Observe_TeleportSnapFromStandstill_IsNotMotion()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);
        motion.Observe(new Vector2(50f, 0f), Frame);

        Assert.That(motion.HasRecentMotion, Is.False);
        Assert.That(motion.Speed, Is.EqualTo(0f));
    }

    [Test]
    public void Observe_TeleportAfterAHoldWindowOfStandingStill_IsNotMotion()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);
        for (int frame = 0; frame < 60; frame++)
        {
            motion.Observe(Vector2.zero, Frame);
        }

        // Even a small displacement after a stop is only a new baseline: the time it took is unknown.
        motion.Observe(new Vector2(0.5f, 0f), Frame);

        Assert.That(motion.HasRecentMotion, Is.False);
        Assert.That(motion.Speed, Is.EqualTo(0f));
    }

    [Test]
    public void Observe_SlowDriftBelowTheMovingThreshold_IsStandingStill()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);

        for (int frame = 1; frame <= 60; frame++)
        {
            motion.Observe(new Vector2(0.05f * frame * Frame, 0f), Frame);
        }

        Assert.That(motion.HasRecentMotion, Is.False);
    }

    [Test]
    public void Observe_NonPositiveDeltaTime_IsIgnored()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);
        motion.Observe(new Vector2(0.1f, 0f), Frame);

        motion.Observe(new Vector2(0.2f, 0f), 0f);
        motion.Observe(new Vector2(0.3f, 0f), -Frame);

        Assert.That(motion.Speed, Is.EqualTo(6f).Within(0.01f));
        Assert.That(float.IsNaN(motion.Speed) || float.IsInfinity(motion.Speed), Is.False);
    }

    [Test]
    public void Reset_ForgetsThePositionAndTheMotion()
    {
        var motion = new ObservedMotion();
        motion.Observe(Vector2.zero, Frame);
        motion.Observe(new Vector2(0.1f, 0f), Frame);

        motion.Reset();
        motion.Observe(new Vector2(40f, 0f), Frame);

        Assert.That(motion.HasRecentMotion, Is.False, "after a reset the first position is only a baseline");
        Assert.That(motion.Direction, Is.EqualTo(Vector2.zero));
        Assert.That(motion.Speed, Is.EqualTo(0f));
    }

    // --- Network tick granularity: the render position only changes on some frames ---

    [TestCase(6f, 64f, 30f)]
    [TestCase(6f, 64f, 60f)]
    [TestCase(6f, 64f, 144f)]
    [TestCase(6f, 64f, 240f)]
    [TestCase(6f, 64f, 360f)]
    [TestCase(6f, 64f, 500f)]
    [TestCase(4f, 32f, 60f)]
    [TestCase(4f, 32f, 240f)]
    [TestCase(4f, 32f, 500f)]
    public void Observe_PositionsSteppedOnTicks_ReportTheTrueSpeedAtAnyFrameRate(float speed, float tickRate, float fps)
    {
        var motion = new ObservedMotion();
        float deltaTime = 1f / fps;
        int frames = Mathf.RoundToInt(3f * fps);

        for (int frame = 1; frame <= frames; frame++)
        {
            float time = frame * deltaTime;
            motion.Observe(new Vector2(speed * Mathf.Floor(time * tickRate + 1e-4f) / tickRate, 0f), deltaTime);

            if (time > 0.5f)
            {
                Assert.That(motion.HasRecentMotion, Is.True, $"frame {frame} must not drop the motion");
                Assert.That(motion.Speed, Is.EqualTo(speed).Within(1f), $"frame {frame}");
                Assert.That(motion.Direction.x, Is.EqualTo(1f).Within(0.0001f), $"frame {frame}");
            }
        }
    }

    [TestCase(240f)]
    [TestCase(60f)]
    public void Observe_MotionStartingAfterALongStop_NeverReportsABogusSlowSpeed(float fps)
    {
        var motion = new ObservedMotion();
        float deltaTime = 1f / fps;
        motion.Observe(Vector2.zero, deltaTime);
        for (int frame = 0; frame < Mathf.RoundToInt(2f * fps); frame++)
        {
            motion.Observe(Vector2.zero, deltaTime);
        }

        float time = 0f;
        float reportedAfterOneSecond = 0f;
        for (int frame = 1; frame <= Mathf.RoundToInt(1f * fps); frame++)
        {
            time += deltaTime;
            motion.Observe(new Vector2(6f * Mathf.Floor(time * 64f + 1e-4f) / 64f, 0f), deltaTime);

            if (motion.HasRecentMotion)
            {
                Assert.That(motion.Speed, Is.GreaterThan(4f), $"frame {frame}: a speed below the true one must not be reported");
            }

            reportedAfterOneSecond = motion.Speed;
        }

        Assert.That(reportedAfterOneSecond, Is.EqualTo(6f).Within(1f));
    }

    [Test]
    public void Observe_StopAfterTickSteppedMotion_ReleasesWithinTheHoldWindow()
    {
        var motion = new ObservedMotion();
        const float fps = 240f;
        const float deltaTime = 1f / fps;
        float time = 0f;
        for (int frame = 0; frame < 240; frame++)
        {
            time += deltaTime;
            motion.Observe(new Vector2(6f * Mathf.Floor(time * 64f + 1e-4f) / 64f, 0f), deltaTime);
        }

        Vector2 stopped = new Vector2(6f * Mathf.Floor(time * 64f + 1e-4f) / 64f, 0f);
        int framesToRelease = 0;
        while (motion.HasRecentMotion && framesToRelease < 240)
        {
            motion.Observe(stopped, deltaTime);
            framesToRelease++;
        }

        Assert.That(framesToRelease * deltaTime, Is.InRange(ObservedMotion.HoldSeconds - 0.02f, ObservedMotion.HoldSeconds + 0.02f));
        Assert.That(motion.Speed, Is.EqualTo(0f));
    }
}

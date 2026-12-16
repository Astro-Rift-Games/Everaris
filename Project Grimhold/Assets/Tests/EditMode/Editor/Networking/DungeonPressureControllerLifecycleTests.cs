using NUnit.Framework;
using UnityEngine;

public sealed class DungeonPressureControllerLifecycleTests
{
    private GameObject _controllerGo;
    private DungeonPressureController _controller;

    [SetUp]
    public void SetUp()
    {
        _controllerGo = new GameObject("TestDungeonPressureController");
        _controller = _controllerGo.AddComponent<DungeonPressureController>();
    }

    [TearDown]
    public void TearDown()
    {
        if (_controllerGo != null)
        {
            Object.DestroyImmediate(_controllerGo);
        }
    }

    [Test]
    public void WhenNotSpawned_HasReadableStateIsFalse()
    {
        Assert.That(_controller.HasReadableState, Is.False);
    }

    [Test]
    public void WhenNotSpawned_TryGetPhase_ReturnsFalseAndNormal()
    {
        bool success = _controller.TryGetPhase(out DungeonPressurePhase phase);
        Assert.That(success, Is.False);
        Assert.That(phase, Is.EqualTo(DungeonPressurePhase.Normal));
    }

    [Test]
    public void WhenNotSpawned_RemainingSeconds_ReturnsZeroWithoutThrowing()
    {
        Assert.DoesNotThrow(() =>
        {
            int remaining = _controller.RemainingSeconds;
            Assert.That(remaining, Is.EqualTo(0));
        });
    }

    [Test]
    public void WhenNotSpawned_InstabilityThreshold_ReturnsDefaultWithoutThrowing()
    {
        Assert.DoesNotThrow(() =>
        {
            int threshold = _controller.InstabilityThreshold;
            Assert.That(threshold, Is.EqualTo(int.MaxValue));
        });
    }

    [Test]
    public void WhenNotSpawned_MinIntervalSeconds_ReturnsZeroWithoutThrowing()
    {
        Assert.DoesNotThrow(() =>
        {
            int minInterval = _controller.MinIntervalSeconds;
            Assert.That(minInterval, Is.EqualTo(0));
        });
    }

    [Test]
    public void SyncPolicy_ResolveSyncIntervalTicks_UsesOneSecondCadence()
    {
        Assert.That(DungeonPressureClockSyncPolicy.ResolveSyncIntervalTicks(1f / 64f), Is.EqualTo(64));
        Assert.That(DungeonPressureClockSyncPolicy.ResolveSyncIntervalTicks(1f / 60f), Is.EqualTo(60));
        Assert.That(DungeonPressureClockSyncPolicy.ResolveSyncIntervalTicks(0f), Is.EqualTo(1));
    }

    [Test]
    public void SyncPolicy_SkipsIntermediateTicksWithoutTransitions_AndSyncsAtIntervalOrTransition()
    {
        const int interval = 64;

        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(
                ticksSinceLastSync: 1,
                syncIntervalTicks: interval,
                stateChanged: false,
                phaseChanged: false,
                instabilityChanged: false,
                editorTimeSkipped: false,
                absoluteClosureTriggered: false),
            Is.False);

        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(
                ticksSinceLastSync: 63,
                syncIntervalTicks: interval,
                stateChanged: false,
                phaseChanged: false,
                instabilityChanged: false,
                editorTimeSkipped: false,
                absoluteClosureTriggered: false),
            Is.False);

        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(
                ticksSinceLastSync: 64,
                syncIntervalTicks: interval,
                stateChanged: false,
                phaseChanged: false,
                instabilityChanged: false,
                editorTimeSkipped: false,
                absoluteClosureTriggered: false),
            Is.True);

        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(1, interval, true, false, false, false, false),
            Is.True);
        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(1, interval, false, true, false, false, false),
            Is.True);
        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(1, interval, false, false, true, false, false),
            Is.True);
        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(1, interval, false, false, false, true, false),
            Is.True);
        Assert.That(
            DungeonPressureClockSyncPolicy.ShouldSyncReplicatedTicks(1, interval, false, false, false, false, true),
            Is.True);
    }

    [Test]
    public void DebugOverlay_StartsHidden_AndTogglesVisibility()
    {
        var overlayGo = new GameObject("TestDungeonPressureDebugOverlay");
        try
        {
            var overlay = overlayGo.AddComponent<DungeonPressureDebugOverlay>();
            Assert.That(overlay.IsOverlayVisible, Is.False);

            overlay.ToggleOverlay();
            Assert.That(overlay.IsOverlayVisible, Is.True);

            overlay.ToggleOverlay();
            Assert.That(overlay.IsOverlayVisible, Is.False);
        }
        finally
        {
            Object.DestroyImmediate(overlayGo);
        }
    }
}

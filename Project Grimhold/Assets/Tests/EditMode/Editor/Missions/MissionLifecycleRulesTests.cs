using NUnit.Framework;
using System.Collections.Generic;

namespace Tests.EditMode.Missions
{
    public class MissionLifecycleRulesTests
    {
    [TestCase(MissionState.Disponible, MissionState.Activa, ExpectedResult = true)]
    [TestCase(MissionState.Activa, MissionState.Completada, ExpectedResult = true)]
    [TestCase(MissionState.Activa, MissionState.Abandonada, ExpectedResult = true)]
    [TestCase(MissionState.Completada, MissionState.PendienteDeReclamar, ExpectedResult = true)]
    [TestCase(MissionState.PendienteDeReclamar, MissionState.Reclamada, ExpectedResult = true)]
    public bool CanTransitionTo_ValidTransitions_ReturnsTrue(MissionState current, MissionState target)
    {
        return MissionLifecycleRules.CanTransitionTo(current, target);
    }

    [TestCase(MissionState.Disponible, MissionState.Completada, ExpectedResult = false)]
    [TestCase(MissionState.Activa, MissionState.Reclamada, ExpectedResult = false)]
    [TestCase(MissionState.Activa, MissionState.PendienteDeReclamar, ExpectedResult = false)]
    [TestCase(MissionState.Completada, MissionState.Reclamada, ExpectedResult = false)]
    [TestCase(MissionState.Reclamada, MissionState.Completada, ExpectedResult = false)]
    [TestCase(MissionState.Abandonada, MissionState.Activa, ExpectedResult = false)]
    public bool CanTransitionTo_InvalidTransitions_ReturnsFalse(MissionState current, MissionState target)
    {
        return MissionLifecycleRules.CanTransitionTo(current, target);
    }

    [Test]
    public void CanAcceptMission_UnderLimit_ReturnsTrue()
    {
        var activeTypes = new List<MissionType> { MissionType.Normal, MissionType.Unica };
        Assert.IsTrue(MissionLifecycleRules.CanAcceptMission(MissionType.Normal, activeTypes));
    }

    [Test]
    public void CanAcceptMission_AtLimit_ReturnsFalse()
    {
        var activeTypes = new List<MissionType> { MissionType.Normal, MissionType.Normal, MissionType.Unica };
        Assert.IsFalse(MissionLifecycleRules.CanAcceptMission(MissionType.Normal, activeTypes));
    }

    [Test]
    public void CanAcceptMission_Semanal_IgnoresLimit()
    {
        var activeTypes = new List<MissionType> { MissionType.Normal, MissionType.Normal, MissionType.Normal };
        Assert.IsTrue(MissionLifecycleRules.CanAcceptMission(MissionType.Semanal, activeTypes));
    }

    [Test]
    public void CanAcceptMission_ActiveSemanal_DoesNotCountTowardsLimit()
    {
        var activeTypes = new List<MissionType> { MissionType.Normal, MissionType.Normal, MissionType.Semanal };
        Assert.IsTrue(MissionLifecycleRules.CanAcceptMission(MissionType.Normal, activeTypes));
    }

    [TestCase(MissionState.Reclamada, "")]
    [TestCase(MissionState.Reclamada, "2026-12-01T00:00Z")]
    [TestCase(MissionState.Abandonada, "")]
    [TestCase(MissionState.Abandonada, "2026-12-01T00:00Z")]
    public void IsBlockedInCurrentRotation_ClosedSemanal_StaysBlocked_BecauseWeeklyContractsAreNotReacceptableInTheirCycle(
        MissionState closedState, string closedWindowId)
    {
        // Doc 12 §4.2/§12.3: weeklies activate automatically each weekly cycle and are never re-accepted.
        // The code has no weekly window concept, so a closed weekly must stay blocked regardless of the daily window.
        var instance = new MissionInstanceState(new MissionId("WEEK_001"), closedState, closedWindowId);
        Assert.That(MissionLifecycleRules.IsBlockedInCurrentRotation(MissionType.Semanal, instance, "2026-12-08T00:00Z"), Is.True);
    }

    [TestCase(MissionState.Reclamada)]
    [TestCase(MissionState.Abandonada)]
    public void IsBlockedInCurrentRotation_ClosedNormalWithoutWindow_IsBlocked_UntilItIsStampedByTheStore(MissionState closedState)
    {
        // A daily closed before ClosedRotationWindowId existed has no window; it must not be re-acceptable
        // in the same rotation by default (the store stamps it on load so it frees up next rotation).
        var legacy = new MissionInstanceState(new MissionId("CON_E_001"), closedState);
        Assert.That(MissionLifecycleRules.IsBlockedInCurrentRotation(MissionType.Normal, legacy, "2026-12-07T00:00Z"), Is.True);
    }

    [Test]
    public void StampLegacyClosedWindows_StampsOnlyClosedNormalMissionsWithoutWindow()
    {
        var legacyClaimed = new MissionInstanceState(new MissionId("CON_E_001"), MissionState.Reclamada);
        var legacyAbandoned = new MissionInstanceState(new MissionId("CON_E_002"), MissionState.Abandonada);
        var alreadyStamped = new MissionInstanceState(new MissionId("CON_E_003"), MissionState.Reclamada, "2026-12-01T00:00Z");
        var active = new MissionInstanceState(new MissionId("CON_E_004"), MissionState.Activa);
        var unique = new MissionInstanceState(new MissionId("UNI_001"), MissionState.Reclamada);
        var instances = new List<MissionInstanceState> { legacyClaimed, legacyAbandoned, alreadyStamped, active, unique };

        MissionType? Resolve(MissionId id) => id.Value == "UNI_001" ? MissionType.Unica : MissionType.Normal;
        bool changed = MissionLifecycleRules.StampLegacyClosedWindows(instances, Resolve, "2026-12-07T00:00Z");

        Assert.That(changed, Is.True);
        Assert.That(legacyClaimed.ClosedRotationWindowId, Is.EqualTo("2026-12-07T00:00Z"));
        Assert.That(legacyAbandoned.ClosedRotationWindowId, Is.EqualTo("2026-12-07T00:00Z"));
        Assert.That(alreadyStamped.ClosedRotationWindowId, Is.EqualTo("2026-12-01T00:00Z"));
        Assert.That(active.ClosedRotationWindowId, Is.Empty);
        Assert.That(unique.ClosedRotationWindowId, Is.Empty);
        Assert.That(MissionLifecycleRules.StampLegacyClosedWindows(instances, Resolve, "2026-12-07T00:00Z"), Is.False,
            "Stamping is idempotent.");
    }
}
}

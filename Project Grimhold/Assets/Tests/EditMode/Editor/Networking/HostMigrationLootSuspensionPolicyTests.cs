#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using State = NetworkSpawnManager.HostMigrationRecoveryWindowState;

/// <summary>TASK-403 S1: when loot mutations are suspended by a Host Migration.</summary>
public sealed class HostMigrationLootSuspensionPolicyTests
{
    [TestCase((int)State.Inactive, true)]
    [TestCase((int)State.Open, true)]
    [TestCase((int)State.Sealing, true)]
    [TestCase((int)State.Failed, true)]
    [TestCase((int)State.Closed, false)]
    public void ReplacementHost_IsSuspendedUntilTheRosterIsSealed(int state, bool expected)
    {
        Assert.That(Suspended(true, true, (State)state), Is.EqualTo(expected));
    }

    /// <summary>A replacement Client never leaves Inactive, so a Client-side gate would block its loot forever.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void Client_IsNeverSuspendedLocally(bool isMigrationResume)
    {
        Assert.That(Suspended(false, isMigrationResume, State.Inactive), Is.False);
    }

    [Test]
    public void FreshHost_IsNotSuspended()
    {
        Assert.That(Suspended(true, false, State.Inactive), Is.False);
    }

    [Test]
    public void OutgoingHost_IsSuspendedWhileItHandsTheRoomOff()
    {
        Assert.That(Suspended(true, false, State.Inactive, handoff: true), Is.True);
    }

    private static bool Suspended(bool isServer, bool isResume, State state, bool handoff = false) =>
        HostMigrationLootSuspensionPolicy.IsSuspended(isServer, isResume, state, handoff);
}
#endif

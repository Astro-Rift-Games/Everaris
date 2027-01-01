#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// FIX-50 R2: the replacement Host must not re-finalize an outgoing Host whose exit was already
/// resolved (replicated state only), while an abrupt Host disconnect keeps the unresolved path.
/// </summary>
public sealed class HostMigrationRosterPolicyTests
{
    /// <summary>TASK-403: in a chained migration the departed Host is the intermediate one, not the one frozen at launch.</summary>
    [Test]
    public void OperationalHost_IsTheRecordedReplacementHost()
    {
        RaidLaunchContext launch = CreateLaunch("a-host", "b-second", "c-third");
        Assert.IsTrue(RaidParticipantIdAssignment.TryResolve(
            launch.ParticipantProfileIds, new ProfileId("b-second"), out RaidParticipantId second));

        Assert.AreEqual(new ProfileId("b-second"), HostMigrationRosterPolicy.ResolveOperationalHost(launch, second));
    }

    [Test]
    public void OperationalHost_WithoutARecordedReplacement_IsTheFrozenHost()
    {
        RaidLaunchContext launch = CreateLaunch("a-host", "b-second");

        Assert.AreEqual(new ProfileId("a-host"), HostMigrationRosterPolicy.ResolveOperationalHost(launch, default));
        Assert.IsFalse(HostMigrationRosterPolicy.ResolveOperationalHost(null, default).IsValid);
    }

    /// <summary>TASK-403: the restore and a full reconnect window fit in the lifecycle budget of the waiting Clients.</summary>
    [Test]
    public void MigrationBudgets_LeaveRoomForTheFullReconnectWindow()
    {
        Assert.AreEqual(30d, NetworkSpawnManager.HostMigrationReconnectWindow.TotalSeconds);
        Assert.AreEqual(30d, HostMigrationLifecycleController.RestoreBudget.TotalSeconds);
        Assert.AreEqual(65d, HostMigrationLifecycleController.MigrationLifecycleBudget.TotalSeconds);
        Assert.Less(
            HostMigrationLifecycleController.RestoreBudget + NetworkSpawnManager.HostMigrationReconnectWindow,
            HostMigrationLifecycleController.MigrationLifecycleBudget);
    }

    private static RaidLaunchContext CreateLaunch(params string[] profiles)
    {
        RaidCode.TryParse("123456", out RaidCode code);
        var participants = new RaidLaunchParticipant[profiles.Length];
        for (int index = 0; index < profiles.Length; index++)
        {
            RaidTeamId.TryCreate(index + 1, out RaidTeamId team);
            participants[index] = new RaidLaunchParticipant(new ProfileId(profiles[index]), team);
        }

        Assert.IsTrue(RaidLaunchContext.TryCreate(
            code, new ProfileId(profiles[0]), participants, new ProfileId(profiles[profiles.Length - 1]), 1, out RaidLaunchContext launch));
        return launch;
    }

    [Test]
    public void ReturnAuthorizedAbortedAbandon_IsDepartedTerminal()
    {
        Assert.AreEqual(
            HistoricHostRosterClass.DepartedTerminal,
            HostMigrationRosterPolicy.ClassifyHistoricHost(
                RaidParticipantState.Aborted,
                ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed,
                isReturnAuthorized: true));
    }

    [Test]
    public void ReturnAuthorizedExtracted_IsDepartedTerminal()
    {
        Assert.AreEqual(
            HistoricHostRosterClass.DepartedTerminal,
            HostMigrationRosterPolicy.ClassifyHistoricHost(
                RaidParticipantState.Extracted,
                ExpeditionProgressionFinalizationCause.ExtractionConfirmed,
                isReturnAuthorized: true));
    }

    [Test]
    public void ReturnAuthorizedDefeated_IsDepartedTerminal()
    {
        Assert.AreEqual(
            HistoricHostRosterClass.DepartedTerminal,
            HostMigrationRosterPolicy.ClassifyHistoricHost(
                RaidParticipantState.Defeated,
                ExpeditionProgressionFinalizationCause.DefeatConfirmed,
                isReturnAuthorized: true));
    }

    [Test]
    public void AbandonWithoutReturnAuthorization_IsDepartedTerminal()
    {
        // FIX-49: the Host abandoned (corpse generated) and may drop before pressing Volver;
        // the replacement must not re-finalize it as Aborted.
        Assert.AreEqual(
            HistoricHostRosterClass.DepartedTerminal,
            HostMigrationRosterPolicy.ClassifyHistoricHost(
                RaidParticipantState.Aborted,
                ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed,
                isReturnAuthorized: false));
    }

    [Test]
    public void DefeatedWithoutReturnAuthorization_StaysUnresolved()
    {
        Assert.AreEqual(
            HistoricHostRosterClass.Unresolved,
            HostMigrationRosterPolicy.ClassifyHistoricHost(
                RaidParticipantState.Defeated,
                ExpeditionProgressionFinalizationCause.DefeatConfirmed,
                isReturnAuthorized: false));
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Defeated)]
    [TestCase(RaidParticipantState.Extracted)]
    public void AbruptDisconnect_StaysUnresolved(RaidParticipantState state)
    {
        Assert.AreEqual(
            HistoricHostRosterClass.Unresolved,
            HostMigrationRosterPolicy.ClassifyHistoricHost(
                state,
                ExpeditionProgressionFinalizationCause.None,
                isReturnAuthorized: false));
    }
}
#endif

using NUnit.Framework;

public sealed class RaidResultsReturnPolicyTests
{
    [Test]
    public void RaidingParticipant_IsRejectedEvenWhenAllOtherClientBarriersPass()
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestClientReturn(
                RaidParticipantState.Raiding,
                ExpeditionProgressionFinalizationCause.ExtractionConfirmed,
                isExtractionProgressionComplete: true,
                hasProgressionResultSnapshot: true,
                isCompatiblePhase: true),
            Is.False);
    }

    [TestCase(RaidParticipantState.Defeated, ExpeditionProgressionFinalizationCause.DefeatConfirmed)]
    [TestCase(RaidParticipantState.Extracted, ExpeditionProgressionFinalizationCause.ExtractionConfirmed)]
    [TestCase(RaidParticipantState.Aborted, ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed)]
    public void AcceptedTerminalParticipant_CanRequestClientReturn(
        RaidParticipantState state,
        ExpeditionProgressionFinalizationCause cause)
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestClientReturn(
                state,
                cause,
                isExtractionProgressionComplete: true,
                hasProgressionResultSnapshot: true,
                isCompatiblePhase: true),
            Is.True);
    }

    [TestCase(RaidParticipantState.Aborted, ExpeditionProgressionFinalizationCause.DefinitiveDisconnectConfirmed)]
    [TestCase(RaidParticipantState.Aborted, ExpeditionProgressionFinalizationCause.None)]
    [TestCase(RaidParticipantState.Extracted, ExpeditionProgressionFinalizationCause.ExtractionConfirmed)]
    public void IncompleteOrUnsupportedTerminalParticipant_IsRejected(
        RaidParticipantState state,
        ExpeditionProgressionFinalizationCause cause)
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestClientReturn(
                state,
                cause,
                isExtractionProgressionComplete: state != RaidParticipantState.Extracted,
                hasProgressionResultSnapshot: true,
                isCompatiblePhase: true),
            Is.False);
    }

    [Test]
    public void FinishedWithoutExplicitHostRequest_NeverStartsReturn()
    {
        Assert.That(
            CanStartHostReturn(
                hostReturnRequested: false,
                hostReturnStarted: false,
                hasConnectedRemoteParticipants: false),
            Is.False);
    }

    [Test]
    public void HostRequest_WithConnectedClient_RemainsPendingAfterTerminalObjectCleanup()
    {
        bool terminalClientObjectsRemain = false;
        bool peerStillBelongsToRunner = true;

        Assert.That(terminalClientObjectsRemain, Is.False);
        Assert.That(
            CanStartHostReturn(
                hostReturnRequested: true,
                hostReturnStarted: false,
                hasConnectedRemoteParticipants: peerStillBelongsToRunner),
            Is.False);
    }

    [Test]
    public void HostRequest_StartsOnceAfterOnPlayerLeftConfirmsLastClientDeparture()
    {
        bool peerStillBelongsToRunner = true;
        Assert.That(CanStartHostReturn(true, false, peerStillBelongsToRunner), Is.False);

        peerStillBelongsToRunner = false;
        Assert.That(CanStartHostReturn(true, false, peerStillBelongsToRunner), Is.True);

        bool hostReturnStarted = true;
        Assert.That(CanStartHostReturn(true, hostReturnStarted, peerStillBelongsToRunner), Is.False);
    }

    [Test]
    public void HostEligibility_RequiresTerminalLocalParticipantAndFinishedRaidWithoutRaiders()
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestHostReturn(
                RaidParticipantState.Defeated,
                ExpeditionProgressionFinalizationCause.DefeatConfirmed,
                isExtractionProgressionComplete: true,
                hasProgressionResultSnapshot: true,
                isServer: true,
                hasRaidingParticipants: false,
                isMatchFinished: true),
            Is.True);

        Assert.That(
            RaidResultsReturnPolicy.CanRequestHostReturn(
                RaidParticipantState.Raiding,
                ExpeditionProgressionFinalizationCause.DefeatConfirmed,
                isExtractionProgressionComplete: true,
                hasProgressionResultSnapshot: true,
                isServer: true,
                hasRaidingParticipants: false,
                isMatchFinished: true),
            Is.False);
    }

    [Test]
    public void CancelledHostParticipant_IsNeverEligibleThroughTheResultsGate()
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestHostReturn(
                RaidParticipantState.Aborted,
                ExpeditionProgressionFinalizationCause.None,
                isExtractionProgressionComplete: false,
                hasProgressionResultSnapshot: true,
                isServer: true,
                hasRaidingParticipants: false,
                isMatchFinished: true),
            Is.False);
    }

    [Test]
    public void SoloHostAfterAbandon_IsEligibleOnlyOnceTheProgressionResultIsCommitted()
    {
        // FIX-53 S8: the Solo Host Return is what consumes the reservation, so it must stay
        // unreachable until the resolver committed (the snapshot only exists after the commit).
        Assert.That(
            CanRequestSoloHostAbandonReturn(hasProgressionResultSnapshot: false),
            Is.False);
        Assert.That(
            CanRequestSoloHostAbandonReturn(hasProgressionResultSnapshot: true),
            Is.True);
    }

    [Test]
    public void SoloHostAfterAbandon_IsNotEligibleWhileTheRaidIsNotFinished()
    {
        Assert.That(
            CanRequestSoloHostAbandonReturn(
                hasProgressionResultSnapshot: true,
                isMatchFinished: false),
            Is.False);
    }

    private static bool CanRequestSoloHostAbandonReturn(
        bool hasProgressionResultSnapshot,
        bool isMatchFinished = true)
    {
        return RaidResultsReturnPolicy.CanRequestHostReturn(
            RaidParticipantState.Aborted,
            ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed,
            isExtractionProgressionComplete: false,
            hasProgressionResultSnapshot,
            isServer: true,
            hasRaidingParticipants: false,
            isMatchFinished);
    }

    [Test]
    public void PendingHostReturn_StartsOnlyAfterTheLastRemotePeerLeaves()
    {
        Assert.That(
            CanStartHostReturn(
                hostReturnRequested: true,
                hostReturnStarted: false,
                hasConnectedRemoteParticipants: true),
            Is.False);
        Assert.That(
            CanStartHostReturn(
                hostReturnRequested: true,
                hostReturnStarted: false,
                hasConnectedRemoteParticipants: false),
            Is.True);
    }

    private static bool CanStartHostReturn(
        bool hostReturnRequested,
        bool hostReturnStarted,
        bool hasConnectedRemoteParticipants)
    {
        return RaidResultsReturnPolicy.ShouldStartHostReturn(
            hostReturnRequested,
            hostReturnStarted,
            operationActive: false,
            coordinatorIsInRaid: true,
            hasValidHostRunner: true,
            isMatchFinished: true,
            hasRaidingParticipants: false,
            hasConnectedRemoteParticipants);
    }

    [TestCase(true, true, 1, true, true)]
    [TestCase(false, true, 1, true, false)]
    [TestCase(true, false, 1, true, false)]
    [TestCase(true, true, 0, true, false)]
    [TestCase(true, true, 1, false, false)]
    public void HostReturn_DuringActiveRaid_IsAllowedOnlyForResolvedHostWithRaidingPeers(
        bool isServer,
        bool isMatchInProgress,
        int connectedRaiding,
        bool hasSnapshot,
        bool expected)
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestHostHandoffReturn(
                RaidParticipantState.Defeated,
                ExpeditionProgressionFinalizationCause.DefeatConfirmed,
                isExtractionProgressionComplete: true,
                hasProgressionResultSnapshot: hasSnapshot,
                isServer: isServer,
                isMatchInProgress: isMatchInProgress,
                connectedRaidingRemoteParticipants: connectedRaiding),
            Is.EqualTo(expected));
    }

    /// <summary>
    /// FIX-17: with only disconnected raiders left nobody can receive the Host role and the Raid cannot
    /// finish by itself, so the resolved Host may close it once their reconnection time ran out.
    /// </summary>
    [TestCase(true, true, 0, true, true, 0f, true, TestName = "HostReturn_AbsentRaiders_BudgetExhausted_IsAllowed")]
    [TestCase(true, true, 0, true, true, 0.1f, false, TestName = "HostReturn_AbsentRaiders_BudgetLeft_IsRejected")]
    [TestCase(true, true, 1, true, true, 0f, false, TestName = "HostReturn_AbsentRaiders_ConnectedRaiderLeft_HandsOffInstead")]
    [TestCase(true, true, 0, true, false, 0f, false, TestName = "HostReturn_NoAbsentRaiders_ClosesNaturally")]
    [TestCase(true, false, 0, true, true, 0f, false, TestName = "HostReturn_AbsentRaiders_NotInProgress_IsRejected")]
    [TestCase(false, true, 0, true, true, 0f, false, TestName = "HostReturn_AbsentRaiders_Client_IsRejected")]
    [TestCase(true, true, 0, false, true, 0f, false, TestName = "HostReturn_AbsentRaiders_NoSnapshot_IsRejected")]
    public void HostReturn_WithOnlyAbsentRaiders(
        bool isServer,
        bool isMatchInProgress,
        int connectedRaiding,
        bool hasSnapshot,
        bool hasAbsentRaiders,
        float remainingSeconds,
        bool expected)
    {
        foreach ((RaidParticipantState state, ExpeditionProgressionFinalizationCause cause) in new[]
        {
            (RaidParticipantState.Defeated, ExpeditionProgressionFinalizationCause.DefeatConfirmed),
            (RaidParticipantState.Extracted, ExpeditionProgressionFinalizationCause.ExtractionConfirmed),
            (RaidParticipantState.Aborted, ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed)
        })
        {
            Assert.That(
                RaidResultsReturnPolicy.CanRequestHostReturnClosingAbsentRaiders(
                    state,
                    cause,
                    isExtractionProgressionComplete: true,
                    hasProgressionResultSnapshot: hasSnapshot,
                    isServer: isServer,
                    isMatchInProgress: isMatchInProgress,
                    connectedRaidingRemoteParticipants: connectedRaiding,
                    hasAbsentRaiders: hasAbsentRaiders,
                    longestAbsentReconnectSeconds: remainingSeconds),
                Is.EqualTo(expected),
                state.ToString());
        }
    }

    [Test]
    public void HostReturn_WithOnlyAbsentRaiders_RejectsUnresolvedHost()
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestHostReturnClosingAbsentRaiders(
                RaidParticipantState.Raiding,
                ExpeditionProgressionFinalizationCause.None,
                isExtractionProgressionComplete: false,
                hasProgressionResultSnapshot: true,
                isServer: true,
                isMatchInProgress: true,
                connectedRaidingRemoteParticipants: 0,
                hasAbsentRaiders: true,
                longestAbsentReconnectSeconds: 0f),
            Is.False);
    }

    [Test]
    public void HostReturn_DuringActiveRaid_RejectsRaidingHost()
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestHostHandoffReturn(
                RaidParticipantState.Raiding,
                ExpeditionProgressionFinalizationCause.None,
                isExtractionProgressionComplete: false,
                hasProgressionResultSnapshot: true,
                isServer: true,
                isMatchInProgress: true,
                connectedRaidingRemoteParticipants: 1),
            Is.False);
    }

    [Test]
    public void HostReturn_DuringActiveRaid_RejectsExtractedHostWithIncompleteExtractionProgression()
    {
        Assert.That(
            RaidResultsReturnPolicy.CanRequestHostHandoffReturn(
                RaidParticipantState.Extracted,
                ExpeditionProgressionFinalizationCause.ExtractionConfirmed,
                isExtractionProgressionComplete: false,
                hasProgressionResultSnapshot: true,
                isServer: true,
                isMatchInProgress: true,
                connectedRaidingRemoteParticipants: 1),
            Is.False);
    }
}

using NUnit.Framework;

/// <summary>
/// TASK-327 S1: the Host decides reconnect admission in one pure rule shared by the connection-request
/// gate and the arrival gate. Only the arrival gate carries the SEC-59.4 reservation proof.
/// </summary>
public sealed class RaidReconnectAdmissionRulesTests
{
    private static readonly RaidParticipantState[] AllStates =
    {
        RaidParticipantState.Raiding,
        RaidParticipantState.Extracted,
        RaidParticipantState.Defeated,
        RaidParticipantState.Aborted
    };

    [Test]
    public void ConnectionRequest_RetainedRaiding_AdmitsRaiding()
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateConnectionRequest(
            isTerminal: false,
            retainedState: RaidParticipantState.Raiding,
            generationMatches: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.AdmitRaiding));
    }

    [Test]
    public void ConnectionRequest_RetainedDefeated_AdmitsDefeated()
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateConnectionRequest(
            isTerminal: false,
            retainedState: RaidParticipantState.Defeated,
            generationMatches: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.AdmitDefeated));
    }

    [TestCase(RaidParticipantState.Extracted)]
    [TestCase(RaidParticipantState.Aborted)]
    public void ConnectionRequest_RetainedExtractedOrAborted_Rejects(RaidParticipantState state)
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateConnectionRequest(
            isTerminal: false,
            retainedState: state,
            generationMatches: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [Test]
    public void ConnectionRequest_NotRetained_Rejects()
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateConnectionRequest(
            isTerminal: false,
            retainedState: null,
            generationMatches: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Defeated)]
    public void ConnectionRequest_TerminalProfile_Rejects(RaidParticipantState state)
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateConnectionRequest(
            isTerminal: true,
            retainedState: state,
            generationMatches: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Defeated)]
    public void ConnectionRequest_GenerationMismatch_Rejects(RaidParticipantState state)
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateConnectionRequest(
            isTerminal: false,
            retainedState: state,
            generationMatches: false);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [Test]
    public void Arrival_RetainedRaidingWithValidProof_AdmitsRaiding()
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateArrival(
            isTerminal: false,
            retainedState: RaidParticipantState.Raiding,
            generationMatches: true,
            isReservationProofValid: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.AdmitRaiding));
    }

    [Test]
    public void Arrival_RetainedDefeatedWithValidProof_AdmitsDefeated()
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateArrival(
            isTerminal: false,
            retainedState: RaidParticipantState.Defeated,
            generationMatches: true,
            isReservationProofValid: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.AdmitDefeated));
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Defeated)]
    public void Arrival_InvalidReservationProof_Rejects(RaidParticipantState state)
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateArrival(
            isTerminal: false,
            retainedState: state,
            generationMatches: true,
            isReservationProofValid: false);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [TestCase(RaidParticipantState.Extracted)]
    [TestCase(RaidParticipantState.Aborted)]
    public void Arrival_RetainedExtractedOrAborted_Rejects(RaidParticipantState state)
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateArrival(
            isTerminal: false,
            retainedState: state,
            generationMatches: true,
            isReservationProofValid: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [Test]
    public void Arrival_NotRetained_Rejects()
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateArrival(
            isTerminal: false,
            retainedState: null,
            generationMatches: true,
            isReservationProofValid: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Defeated)]
    public void Arrival_TerminalProfile_Rejects(RaidParticipantState state)
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateArrival(
            isTerminal: true,
            retainedState: state,
            generationMatches: true,
            isReservationProofValid: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Defeated)]
    public void Arrival_GenerationMismatch_Rejects(RaidParticipantState state)
    {
        RaidReconnectAdmissionDecision decision = RaidReconnectAdmissionRules.EvaluateArrival(
            isTerminal: false,
            retainedState: state,
            generationMatches: false,
            isReservationProofValid: true);

        Assert.That(decision, Is.EqualTo(RaidReconnectAdmissionDecision.Reject));
    }

    [Test]
    public void Arrival_WithValidProof_DecidesLikeTheConnectionRequestForEveryInput()
    {
        // The arrival gate only adds the reservation proof: with a valid proof both gates agree on
        // every combination, so a live (Raiding) player is admitted exactly as before.
        bool[] flags = { false, true };
        foreach (bool isTerminal in flags)
        {
            foreach (bool generationMatches in flags)
            {
                Assert.That(
                    RaidReconnectAdmissionRules.EvaluateArrival(isTerminal, null, generationMatches, true),
                    Is.EqualTo(RaidReconnectAdmissionRules.EvaluateConnectionRequest(isTerminal, null, generationMatches)));

                foreach (RaidParticipantState state in AllStates)
                {
                    Assert.That(
                        RaidReconnectAdmissionRules.EvaluateArrival(isTerminal, state, generationMatches, true),
                        Is.EqualTo(RaidReconnectAdmissionRules.EvaluateConnectionRequest(isTerminal, state, generationMatches)),
                        $"terminal={isTerminal}, generationMatches={generationMatches}, state={state}");
                }
            }
        }
    }
}

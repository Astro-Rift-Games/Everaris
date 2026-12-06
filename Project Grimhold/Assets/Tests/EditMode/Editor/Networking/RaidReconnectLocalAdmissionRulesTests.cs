using NUnit.Framework;

/// <summary>
/// TASK-327 S6: the reconnecting Client accepts its local admission with a playable avatar when the
/// participant is still Raiding, and without any avatar when it was defeated during the disconnection.
/// </summary>
public sealed class RaidReconnectLocalAdmissionRulesTests
{
    [Test]
    public void Raiding_WithCurrentAvatar_IsAdmitted()
    {
        Assert.That(
            RaidReconnectLocalAdmissionRules.IsAdmitted(
                profileMatches: true,
                RaidParticipantState.Raiding,
                hasCurrentAvatar: true),
            Is.True);
    }

    [Test]
    public void Raiding_WithoutCurrentAvatar_IsNotAdmittedYet()
    {
        Assert.That(
            RaidReconnectLocalAdmissionRules.IsAdmitted(
                profileMatches: true,
                RaidParticipantState.Raiding,
                hasCurrentAvatar: false),
            Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Defeated_WithMatchingProfile_IsAdmittedRegardlessOfAvatar(bool hasCurrentAvatar)
    {
        Assert.That(
            RaidReconnectLocalAdmissionRules.IsAdmitted(
                profileMatches: true,
                RaidParticipantState.Defeated,
                hasCurrentAvatar),
            Is.True);
    }

    [TestCase(RaidParticipantState.Raiding, true)]
    [TestCase(RaidParticipantState.Defeated, false)]
    [TestCase(RaidParticipantState.Defeated, true)]
    [TestCase(RaidParticipantState.Extracted, true)]
    [TestCase(RaidParticipantState.Aborted, false)]
    public void ProfileMismatch_IsNeverAdmitted(RaidParticipantState state, bool hasCurrentAvatar)
    {
        Assert.That(
            RaidReconnectLocalAdmissionRules.IsAdmitted(
                profileMatches: false,
                state,
                hasCurrentAvatar),
            Is.False);
    }

    [TestCase(RaidParticipantState.Extracted, false)]
    [TestCase(RaidParticipantState.Extracted, true)]
    [TestCase(RaidParticipantState.Aborted, false)]
    [TestCase(RaidParticipantState.Aborted, true)]
    public void ExtractedOrAborted_IsNeverAdmitted(RaidParticipantState state, bool hasCurrentAvatar)
    {
        Assert.That(
            RaidReconnectLocalAdmissionRules.IsAdmitted(
                profileMatches: true,
                state,
                hasCurrentAvatar),
            Is.False);
    }
}

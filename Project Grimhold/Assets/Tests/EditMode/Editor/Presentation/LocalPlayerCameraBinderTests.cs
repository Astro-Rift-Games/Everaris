using NUnit.Framework;

/// <summary>
/// TASK-327 S6: a player that reconnects after being defeated never owned a playable avatar on this runner,
/// so its camera was never aimed at anything. The corpse is focused once so the defeated presentation shows
/// the place of the defeat, like the camera of a connected player that was defeated (which stays where the
/// avatar was when it lost Input Authority).
/// </summary>
public sealed class LocalPlayerCameraBinderTests
{
    [Test]
    public void LocalDefeatedParticipant_NeverFollowedAsLocalPlayer_FocusesTheCorpseOnce()
    {
        Assert.That(
            LocalPlayerCameraBinder.ShouldFocusDefeatedCorpse(
                participantHasInputAuthority: true,
                RaidParticipantState.Defeated,
                wasLocalTarget: false,
                alreadyFocused: false),
            Is.True);
    }

    [Test]
    public void ConnectedDefeatedPlayer_WhoFollowedItsAvatar_KeepsItsCameraBehaviour()
    {
        Assert.That(
            LocalPlayerCameraBinder.ShouldFocusDefeatedCorpse(
                participantHasInputAuthority: true,
                RaidParticipantState.Defeated,
                wasLocalTarget: true,
                alreadyFocused: false),
            Is.False);
    }

    [Test]
    public void AlreadyFocusedCorpse_IsNotFocusedAgain()
    {
        Assert.That(
            LocalPlayerCameraBinder.ShouldFocusDefeatedCorpse(
                participantHasInputAuthority: true,
                RaidParticipantState.Defeated,
                wasLocalTarget: false,
                alreadyFocused: true),
            Is.False);
    }

    [Test]
    public void ParticipantOfAnotherPlayer_IsNeverFocused()
    {
        Assert.That(
            LocalPlayerCameraBinder.ShouldFocusDefeatedCorpse(
                participantHasInputAuthority: false,
                RaidParticipantState.Defeated,
                wasLocalTarget: false,
                alreadyFocused: false),
            Is.False);
    }

    [Test]
    public void CorpseWhoseParticipantBelongsToAnotherActivePlayer_StopsTheLookup()
    {
        Assert.That(
            LocalPlayerCameraBinder.IsCorpseOfAnotherConnectedPlayer(
                participantHasInputAuthority: false,
                participantAuthorityIsNone: false,
                participantAuthorityIsActivePlayer: true),
            Is.True);
    }

    [Test]
    public void ReadmittedOwnersParticipantStillPointingAtThePreviousConnection_KeepsLookingUp()
    {
        // The previous connection left the session, so its PlayerRef is not an active player: the authority
        // is not settled and the readmitted owner may still receive it a few frames later.
        Assert.That(
            LocalPlayerCameraBinder.IsCorpseOfAnotherConnectedPlayer(
                participantHasInputAuthority: false,
                participantAuthorityIsNone: false,
                participantAuthorityIsActivePlayer: false),
            Is.False);
    }

    [Test]
    public void ParticipantWithoutAnyInputAuthorityYet_KeepsLookingUp()
    {
        Assert.That(
            LocalPlayerCameraBinder.IsCorpseOfAnotherConnectedPlayer(
                participantHasInputAuthority: false,
                participantAuthorityIsNone: true,
                participantAuthorityIsActivePlayer: false),
            Is.False);
    }

    [Test]
    public void ParticipantOwnedByThisClient_IsNeverLatchedAsAnotherPlayers()
    {
        Assert.That(
            LocalPlayerCameraBinder.IsCorpseOfAnotherConnectedPlayer(
                participantHasInputAuthority: true,
                participantAuthorityIsNone: false,
                participantAuthorityIsActivePlayer: true),
            Is.False);
    }

    [Test]
    public void LateInputAuthority_AfterKeepingLookingUp_StillFocusesTheCorpseOnce()
    {
        // Frame N: authority still on the previous connection; the lookup continues and nothing is focused.
        Assert.That(
            LocalPlayerCameraBinder.IsCorpseOfAnotherConnectedPlayer(false, false, false), Is.False);
        Assert.That(
            LocalPlayerCameraBinder.ShouldFocusDefeatedCorpse(
                participantHasInputAuthority: false,
                RaidParticipantState.Defeated,
                wasLocalTarget: false,
                alreadyFocused: false),
            Is.False);

        // Frame N+k: authority arrives; the corpse is focused.
        Assert.That(
            LocalPlayerCameraBinder.ShouldFocusDefeatedCorpse(
                participantHasInputAuthority: true,
                RaidParticipantState.Defeated,
                wasLocalTarget: false,
                alreadyFocused: false),
            Is.True);
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Extracted)]
    [TestCase(RaidParticipantState.Aborted)]
    public void NotDefeatedParticipant_IsNeverFocused(RaidParticipantState state)
    {
        Assert.That(
            LocalPlayerCameraBinder.ShouldFocusDefeatedCorpse(
                participantHasInputAuthority: true,
                state,
                wasLocalTarget: false,
                alreadyFocused: false),
            Is.False);
    }
}

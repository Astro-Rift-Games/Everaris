using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// TASK-327 S5: the owner commits its defeat locally only after the State Authority published the matching
/// result sequence, which now reaches the owner as replicated state instead of a one-shot RPC. A player that
/// was disconnected while the result was published therefore still commits once after it reconnects.
/// </summary>
public sealed class RaidDefeatCommitGateTests
{
    [Test]
    public void Defeated_PublishedSequenceMatchesResult_Commits()
    {
        Assert.That(
            NetworkRaidParticipant.ShouldCommitDefeatLocally(
                hasInputAuthority: true,
                RaidParticipantState.Defeated,
                resultSequence: 3,
                publishedDefeatSequence: 3,
                commitAlreadyCompleted: false),
            Is.True);
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(4)]
    public void Defeated_PublishedSequenceDiffersFromResult_DoesNotCommit(int publishedDefeatSequence)
    {
        Assert.That(
            NetworkRaidParticipant.ShouldCommitDefeatLocally(
                hasInputAuthority: true,
                RaidParticipantState.Defeated,
                resultSequence: 3,
                publishedDefeatSequence,
                commitAlreadyCompleted: false),
            Is.False);
    }

    [Test]
    public void Defeated_AfterTheCommitCompleted_DoesNotCommitAgain()
    {
        Assert.That(
            NetworkRaidParticipant.ShouldCommitDefeatLocally(
                hasInputAuthority: true,
                RaidParticipantState.Defeated,
                resultSequence: 3,
                publishedDefeatSequence: 3,
                commitAlreadyCompleted: true),
            Is.False);
    }

    [Test]
    public void Defeated_WithoutInputAuthority_DoesNotCommit()
    {
        Assert.That(
            NetworkRaidParticipant.ShouldCommitDefeatLocally(
                hasInputAuthority: false,
                RaidParticipantState.Defeated,
                resultSequence: 3,
                publishedDefeatSequence: 3,
                commitAlreadyCompleted: false),
            Is.False);
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Extracted)]
    [TestCase(RaidParticipantState.Aborted)]
    public void NotDefeated_NeverCommitsTheDefeat(RaidParticipantState state)
    {
        Assert.That(
            NetworkRaidParticipant.ShouldCommitDefeatLocally(
                hasInputAuthority: true,
                state,
                resultSequence: 3,
                publishedDefeatSequence: 3,
                commitAlreadyCompleted: false),
            Is.False);
    }

    [Test]
    public void NoResultYet_NeverCommits()
    {
        Assert.That(
            NetworkRaidParticipant.ShouldCommitDefeatLocally(
                hasInputAuthority: true,
                RaidParticipantState.Defeated,
                resultSequence: 0,
                publishedDefeatSequence: 0,
                commitAlreadyCompleted: false),
            Is.False);
    }

    [Test]
    public void AcceptedCommit_ClosesTheGateForTheSameReplicatedSequence()
    {
        var go = new GameObject("defeat commit gate test");
        try
        {
            var participant = go.AddComponent<NetworkRaidParticipant>();
            Assert.That(
                NetworkRaidParticipant.ShouldCommitDefeatLocally(
                    true, RaidParticipantState.Defeated, 3, 3, !participant.ShouldRetryLocalDefeatCommit),
                Is.True);

            Assert.That(participant.AcceptLocalDefeatCommitResult(StashOperationResult.Success), Is.True);

            Assert.That(
                NetworkRaidParticipant.ShouldCommitDefeatLocally(
                    true, RaidParticipantState.Defeated, 3, 3, !participant.ShouldRetryLocalDefeatCommit),
                Is.False);
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }
}

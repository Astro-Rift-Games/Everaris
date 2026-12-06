using System;
using System.IO;
using NUnit.Framework;

/// <summary>
/// TASK-327 S1/S4 regression probes. Both Host reconnect gates go through the shared admission rule, the
/// SEC-59.4 reservation proof still guards the arrival, and a Defeated participant is bound without ever
/// receiving an avatar or corpse Input Authority.
/// </summary>
public sealed class RaidReconnectGateSourceTests
{
    private const string SpawnManagerPath =
        "Assets/Scripts/Networking/NetworkSpawnManager.cs";

    [Test]
    public void ConnectionRequestGate_DecidesThroughTheSharedAdmissionRule()
    {
        string body = ReadMethodBody(
            File.ReadAllText(SpawnManagerPath),
            "public override void OnConnectRequest");

        int tokenCheck = Anchor(body, "TryValidateReconnectToken");
        int rule = Anchor(body, "RaidReconnectAdmissionRules.EvaluateConnectionRequest");
        int refuse = Anchor(body, "request.Refuse()", rule);

        Assert.That(rule, Is.GreaterThan(tokenCheck));
        Assert.That(refuse, Is.GreaterThan(rule));
        Assert.That(body, Does.Contain("RaidReconnectAdmissionDecision.Reject"));
        // The connection-request gate has no reservation proof (S1): the arrival gate owns it.
        Assert.That(body, Does.Not.Contain("RaidReconnectAdmissionRules.EvaluateArrival"));
    }

    [Test]
    public void ArrivalGate_ChecksTheReservationProofThroughTheSharedRuleBeforeBinding()
    {
        string body = ReadMethodBody(
            File.ReadAllText(SpawnManagerPath),
            "private bool TryHandleReconnectArrival");

        int proof = Anchor(body, "IsReconnectReservationProofValid");
        int rule = Anchor(body, "RaidReconnectAdmissionRules.EvaluateArrival");
        int rejection = Anchor(body, "RaidReconnectAdmissionDecision.Reject");
        int bind = Anchor(body, "TryBindRetainedParticipant(");

        Assert.That(rule, Is.GreaterThan(proof));
        Assert.That(rejection, Is.GreaterThan(rule));
        Assert.That(bind, Is.GreaterThan(rejection));
        Assert.That(body, Does.Not.Contain("RaidReconnectAdmissionRules.EvaluateConnectionRequest"));
    }

    [Test]
    public void RetainedBind_AssignsAvatarAuthorityOnlyForRaidingAndExtractedParticipants()
    {
        string body = ReadMethodBody(
            File.ReadAllText(SpawnManagerPath),
            "private bool TryBindRetainedParticipant");

        int raiding = Anchor(body, "RaidParticipantState.Raiding");
        int extracted = Anchor(body, "RaidParticipantState.Extracted");
        Assert.That(extracted, Is.GreaterThan(raiding));

        // Participant authority, the Raiding avatar and the Extracted avatar: nothing else receives it.
        int participantAssignment = Anchor(body, "AssignInputAuthority(");
        int raidingAvatarAssignment = Anchor(body, "AssignInputAuthority(", participantAssignment + 1);
        int extractedAvatarAssignment = Anchor(body, "AssignInputAuthority(", raidingAvatarAssignment + 1);
        // The one that must NOT exist: -1 is the expected answer here.
        int unexpectedAssignment = body.IndexOf("AssignInputAuthority(", extractedAvatarAssignment + 1, StringComparison.Ordinal);

        Assert.That(participantAssignment, Is.LessThan(raiding));
        Assert.That(raidingAvatarAssignment, Is.GreaterThan(raiding).And.LessThan(extracted));
        Assert.That(extractedAvatarAssignment, Is.GreaterThan(extracted));
        Assert.That(unexpectedAssignment, Is.LessThan(0));
    }

    [Test]
    public void RetainedBind_HasNoDefeatedBranchAndCreatesNoAvatar()
    {
        string body = ReadMethodBody(
            File.ReadAllText(SpawnManagerPath),
            "private bool TryBindRetainedParticipant");

        Assert.That(body, Does.Not.Contain("RaidParticipantState.Defeated"));
        Assert.That(body, Does.Not.Contain("Corpse"));
        Assert.That(body, Does.Not.Contain(".Spawn("));
        Assert.That(body, Does.Contain("IsDisconnected = false"));
    }

    /// <summary>
    /// Index of <paramref name="anchor"/> in <paramref name="text"/> from <paramref name="from"/>. Fails with a readable message
    /// when the anchor is absent, instead of letting a later slice throw on a negative index.
    /// </summary>
    private static int Anchor(string text, string anchor, int from = 0)
    {
        int index = text.IndexOf(anchor, from, StringComparison.Ordinal);
        Assert.That(index, Is.GreaterThanOrEqualTo(0),
            $"Expected the source to contain '{anchor}' (searched from offset {from}).");
        return index;
    }

    /// <summary>
    /// Returns the text of the method body: from the opening brace at the class member indentation to the
    /// first closing brace at the same indentation (nested blocks are indented deeper). Works for LF and CRLF.
    /// </summary>
    private static string ReadMethodBody(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), $"Method '{signature}' not found.");
        int open = source.IndexOf("\n    {", start, StringComparison.Ordinal);
        Assert.That(open, Is.GreaterThanOrEqualTo(0), $"Body of '{signature}' not found.");
        int close = source.IndexOf("\n    }", open + 1, StringComparison.Ordinal);
        Assert.That(close, Is.GreaterThan(open), $"End of '{signature}' not found.");
        return source.Substring(open, close - open);
    }
}

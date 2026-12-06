using System;
using System.IO;
using NUnit.Framework;

/// <summary>
/// TASK-327 S3 regression probes. "Continuar sin compañero" must leave the forced-defeated participant
/// readmittable (not terminal, still retained), while the dungeon Collapse stays terminal.
/// </summary>
public sealed class RaidTeammateAbsenceRetentionSourceTests
{
    private const string SpawnManagerPath =
        "Assets/Scripts/Networking/NetworkSpawnManager.cs";

    [Test]
    public void AbsenceConfirmation_KeepsTheParticipantReadmittable()
    {
        string body = ReadMethodBody(
            File.ReadAllText(SpawnManagerPath),
            "public bool TryConfirmTeammateAbsence");

        Assert.That(body, Does.Not.Contain("_controlledReturns.MarkTerminal"));
        Assert.That(body, Does.Not.Contain("_disconnectedRegistry.Remove"));
        Assert.That(body, Does.Contain("IsAbsenceConfirmed = true"));
    }

    [Test]
    public void AbsenceConfirmation_StillExecutesTheForcedDefeat()
    {
        string body = ReadMethodBody(
            File.ReadAllText(SpawnManagerPath),
            "public bool TryConfirmTeammateAbsence");

        Assert.That(body, Does.Contain("ForceDefinitiveDefeatFromAbsence"));
        Assert.That(body, Does.Contain("RaidTeammateAbsenceDecisionRules.Evaluate"));
    }

    [Test]
    public void AbsoluteClosure_StillMarksRetainedDefeatedParticipantsTerminal()
    {
        string body = ReadMethodBody(
            File.ReadAllText(SpawnManagerPath),
            "public void DefeatRemainingRaidingParticipantsForAbsoluteClosure");

        int retainedLoop = body.IndexOf("_disconnectedRegistry.RetainedParticipants", StringComparison.Ordinal);
        Assert.That(retainedLoop, Is.GreaterThanOrEqualTo(0));
        Assert.That(body, Does.Contain("ForceDefinitiveDefeatFromCollapse"));
        Assert.That(body, Does.Contain("TryMarkDefeatedWithoutAvatar"));

        string retainedPart = body.Substring(retainedLoop);
        Assert.That(retainedPart, Does.Contain("_controlledReturns.MarkTerminal"));
        Assert.That(retainedPart, Does.Contain("_disconnectedRegistry.Remove"));
        Assert.That(
            retainedPart.IndexOf("TryMarkDefeatedWithoutAvatar", StringComparison.Ordinal),
            Is.LessThan(retainedPart.IndexOf("_controlledReturns.MarkTerminal", StringComparison.Ordinal)));
    }

    [Test]
    public void Evaluate_RejectsConfirmationAgainstAnAlreadyDefeatedTarget()
    {
        // Snapshot: disconnected, budget exhausted, but the target was already defeated (for example by a
        // previous confirmation): the second confirmation must have no effect.
        TeammateAbsenceDecisionResult result = RaidTeammateAbsenceDecisionRules.Evaluate(
            new RaidConnectivitySnapshot(true, 0, RaidParticipantState.Defeated),
            isTeammate: true,
            isConfirmerConnected: true,
            confirmerState: RaidParticipantState.Raiding,
            isTargetAvatarResolvable: true);

        Assert.That(result, Is.EqualTo(TeammateAbsenceDecisionResult.RejectedAlreadyResolved));
    }

    [Test]
    public void Evaluate_RejectsConfirmationAgainstAReconnectedTarget()
    {
        TeammateAbsenceDecisionResult result = RaidTeammateAbsenceDecisionRules.Evaluate(
            new RaidConnectivitySnapshot(false, 0, RaidParticipantState.Raiding),
            isTeammate: true,
            isConfirmerConnected: true,
            confirmerState: RaidParticipantState.Raiding,
            isTargetAvatarResolvable: true);

        Assert.That(result, Is.EqualTo(TeammateAbsenceDecisionResult.RejectedReconnected));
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

using Fusion;
using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// TASK-327 S2: a retained participant that was defeated while disconnected stays in the registry
/// so it can be readmitted, but it never counts as an unresolved Raiding participant.
/// </summary>
public sealed class DisconnectedParticipantRegistryTests
{
    private GameObject _unspawned;

    [TearDown]
    public void TearDown()
    {
        if (_unspawned != null)
        {
            Object.DestroyImmediate(_unspawned);
        }
    }

    [Test]
    public void ClassifyEntry_RaidingResolvable_IsUnresolved()
    {
        Assert.That(
            DisconnectedParticipantRegistry.ClassifyEntry(isResolvable: true, RaidParticipantState.Raiding),
            Is.EqualTo(RetainedParticipantDisposition.KeepUnresolved));
    }

    [Test]
    public void ClassifyEntry_DefeatedResolvable_StaysReadmittableWithoutBeingUnresolved()
    {
        Assert.That(
            DisconnectedParticipantRegistry.ClassifyEntry(isResolvable: true, RaidParticipantState.Defeated),
            Is.EqualTo(RetainedParticipantDisposition.KeepReadmittable));
    }

    [TestCase(RaidParticipantState.Extracted)]
    [TestCase(RaidParticipantState.Aborted)]
    public void ClassifyEntry_ExtractedOrAborted_IsDropped(RaidParticipantState state)
    {
        Assert.That(
            DisconnectedParticipantRegistry.ClassifyEntry(isResolvable: true, state),
            Is.EqualTo(RetainedParticipantDisposition.Drop));
    }

    [TestCase(RaidParticipantState.Raiding)]
    [TestCase(RaidParticipantState.Defeated)]
    [TestCase(RaidParticipantState.Extracted)]
    [TestCase(RaidParticipantState.Aborted)]
    public void ClassifyEntry_UnresolvableEntry_IsDroppedWhateverItsState(RaidParticipantState state)
    {
        Assert.That(
            DisconnectedParticipantRegistry.ClassifyEntry(isResolvable: false, state),
            Is.EqualTo(RetainedParticipantDisposition.Drop));
    }

    [Test]
    public void EmptyRegistry_HasNeitherUnresolvedNorReadmittableParticipants()
    {
        var registry = new DisconnectedParticipantRegistry();

        Assert.That(registry.HasUnresolvedRetainedParticipant(), Is.False);
        Assert.That(registry.HasReadmittableRetainedParticipant(), Is.False);
    }

    [Test]
    public void UnspawnedEntry_IsPrunedByBothQueries()
    {
        _unspawned = new GameObject("UnspawnedParticipant");
        NetworkObject unspawned = _unspawned.AddComponent<NetworkObject>();
        var registry = new DisconnectedParticipantRegistry();
        registry.Retain(unspawned);
        Assert.That(registry.RetainedParticipants.Count, Is.EqualTo(1));

        Assert.That(registry.HasReadmittableRetainedParticipant(), Is.False);
        Assert.That(registry.RetainedParticipants.Count, Is.EqualTo(0));

        registry.Retain(unspawned);
        Assert.That(registry.HasUnresolvedRetainedParticipant(), Is.False);
        Assert.That(registry.RetainedParticipants.Count, Is.EqualTo(0));
    }
}

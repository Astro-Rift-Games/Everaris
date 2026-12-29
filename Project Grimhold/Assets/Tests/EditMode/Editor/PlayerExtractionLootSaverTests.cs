#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

public sealed class PlayerExtractionLootSaverTests
{
    [Test]
    public void SnapshotCapacity_CoversInventoryAndEveryEquipmentSlot()
    {
        Assert.That(PlayerExtractionLootSaver.MaximumSnapshotEntries,
            Is.EqualTo(PlayerLootReceiver.MaxDistinctLootTypes + EquipmentSlotRules.SlotCount));
    }

    [Test]
    public void PayloadShape_AllowsEmptySnapshot()
    {
        Assert.That(
            PlayerExtractionLootSaver.ValidatePayloadShape(
                new int[0],
                new int[0],
                PlayerLootReceiver.MaxDistinctLootTypes,
                PlayerLootReceiver.MaxCatalogEntries,
                _ => true),
            Is.True);
    }

    [Test]
    public void PayloadShape_RejectsMismatchedArraysAndDuplicates()
    {
        Assert.That(
            PlayerExtractionLootSaver.ValidatePayloadShape(
                new[] { 1 },
                new int[0],
                PlayerLootReceiver.MaxDistinctLootTypes,
                PlayerLootReceiver.MaxCatalogEntries,
                _ => true),
            Is.False);

        Assert.That(
            PlayerExtractionLootSaver.ValidatePayloadShape(
                new[] { 1, 1 },
                new[] { 2, 3 },
                PlayerLootReceiver.MaxDistinctLootTypes,
                PlayerLootReceiver.MaxCatalogEntries,
                _ => true),
            Is.False);
    }

    [Test]
    public void PayloadShape_RejectsUnknownIndexesAndInvalidAmounts()
    {
        Assert.That(
            PlayerExtractionLootSaver.ValidatePayloadShape(
                new[] { 4 },
                new[] { 1 },
                PlayerLootReceiver.MaxDistinctLootTypes,
                PlayerLootReceiver.MaxCatalogEntries,
                index => index == 2),
            Is.False);

        Assert.That(
            PlayerExtractionLootSaver.ValidatePayloadShape(
                new[] { 2 },
                new[] { 0 },
                PlayerLootReceiver.MaxDistinctLootTypes,
                PlayerLootReceiver.MaxCatalogEntries,
                _ => true),
            Is.False);
    }

    [Test]
    public void PayloadShape_AllowsCatalogIndexBeyondDistinctEntryCapacity()
    {
        Assert.That(
            PlayerExtractionLootSaver.ValidatePayloadShape(
                new[] { PlayerLootReceiver.MaxCatalogEntries - 1 },
                new[] { 1 },
                PlayerLootReceiver.MaxDistinctLootTypes,
                PlayerLootReceiver.MaxCatalogEntries,
                _ => true),
            Is.True);
    }

    [Test]
    public void ExperienceCandidate_MustBelongToAckPendingAndParticipantSequence()
    {
        var candidate = new ExtractedLootExperienceCandidate(
            3,
            new ExtractedLootExperienceCalculation(100, 10));

        Assert.That(
            PlayerExtractionLootSaver.CandidateMatchesPendingTransaction(candidate, 3, 3, 3),
            Is.True);
        Assert.That(
            PlayerExtractionLootSaver.CandidateMatchesPendingTransaction(candidate, 2, 3, 3),
            Is.False);
        Assert.That(
            PlayerExtractionLootSaver.CandidateMatchesPendingTransaction(candidate, 3, 2, 3),
            Is.False);
        Assert.That(
            PlayerExtractionLootSaver.CandidateMatchesPendingTransaction(candidate, 3, 3, 4),
            Is.False);
    }

    // ---- FIX-27: a repeated commit after the ACK -----------------------------------------------------------------

    [Test]
    public void DuplicateAfterConfirmation_KeepsCommittedAndLeavesNoBufferedHalf()
    {
        WithCommittedSaver(resultSequence: 3, saver =>
        {
            bool acknowledgeAgain = Deliver(saver, resultSequence: 3, confirmedResultSequence: 3);

            Assert.That(saver.LocalSaveStatus, Is.EqualTo(ExtractionLootSaveStatus.Committed));
            Assert.That(acknowledgeAgain, Is.False, "State Authority already confirmed this extraction.");
            AssertResultsShowNoError(saver);
            AssertNoBufferedHalf(saver);
        });
    }

    [Test]
    public void DuplicateAfterConfirmation_CommitHalfFirst_KeepsCommitted()
    {
        WithCommittedSaver(resultSequence: 3, saver =>
        {
            CreateHalves(3, out var stage, out var commit);
            saver.ReceiveCommitHalf(commit, 0L, 1, 0L, confirmedResultSequence: 3);
            saver.ReceiveUnitStage(stage, confirmedResultSequence: 3);

            Assert.That(saver.LocalSaveStatus, Is.EqualTo(ExtractionLootSaveStatus.Committed));
            AssertNoBufferedHalf(saver);
        });
    }

    [Test]
    public void DuplicateBeforeConfirmation_KeepsCommittedAndAcknowledgesAgain()
    {
        WithCommittedSaver(resultSequence: 3, saver =>
        {
            bool acknowledgeAgain = Deliver(saver, resultSequence: 3, confirmedResultSequence: 0);

            Assert.That(saver.LocalSaveStatus, Is.EqualTo(ExtractionLootSaveStatus.Committed),
                "The local commit is not processed a second time.");
            Assert.That(acknowledgeAgain, Is.True,
                "State Authority retries until it accepts an ACK, so a silent discard could strand the extraction.");
            AssertNoBufferedHalf(saver);
        });
    }

    [Test]
    public void MalformedCommitOfAnUnconfirmedExtraction_IsStillRejected()
    {
        WithCommittedSaver(resultSequence: 3, saver =>
        {
            CreateHalves(4, out _, out var commit);

            bool acknowledgeAgain = saver.ReceiveCommitHalf(commit, -1L, 1, 0L, confirmedResultSequence: 0);

            Assert.That(acknowledgeAgain, Is.False);
            Assert.That(saver.LocalSaveStatus, Is.EqualTo(ExtractionLootSaveStatus.PersistenceFailed));
        });
    }

    private static void WithCommittedSaver(int resultSequence, System.Action<PlayerExtractionLootSaver> assertion)
    {
        var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/Prefabs/NetworkPlayer.prefab");
        UnityEngine.GameObject avatar = UnityEngine.Object.Instantiate(prefab);
        try
        {
            PlayerExtractionLootSaver saver = avatar.GetComponent<PlayerExtractionLootSaver>();
            SetField(saver, "_lootReceiver", avatar.GetComponent<PlayerLootReceiver>());
            SetField(saver, "_pendingResultSequence", resultSequence);
            typeof(PlayerExtractionLootSaver).GetProperty(nameof(PlayerExtractionLootSaver.LocalSaveStatus))
                .SetValue(saver, ExtractionLootSaveStatus.Committed);
            assertion(saver);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(avatar);
        }
    }

    private static bool Deliver(PlayerExtractionLootSaver saver, int resultSequence, int confirmedResultSequence)
    {
        CreateHalves(resultSequence, out var stage, out var commit);
        saver.ReceiveUnitStage(stage, confirmedResultSequence);
        return saver.ReceiveCommitHalf(commit, 0L, 1, 0L, confirmedResultSequence);
    }

    /// <summary>Two consistent halves of an extraction that carries nothing.</summary>
    private static void CreateHalves(
        int resultSequence,
        out ExtractionPayloadBuilder.StagedHalf stage,
        out ExtractionPayloadBuilder.CommitHalf commit)
    {
        var none = new int[0];
        var slotWords = new int[ExtractionPayloadBuilder.SlotWordCount];
        var slotIndices = new int[ExtractionPayloadBuilder.SlotCount];
        for (int i = 0; i < slotIndices.Length; i++) slotIndices[i] = -1;
        int digest = ExtractionPayloadBuilder.ComputeDigest(resultSequence, none, none, slotIndices, slotWords);
        stage = new ExtractionPayloadBuilder.StagedHalf(resultSequence, none, none, slotWords);
        commit = new ExtractionPayloadBuilder.CommitHalf(resultSequence, none, none, slotIndices, 0, digest);
    }

    private static void AssertResultsShowNoError(PlayerExtractionLootSaver saver)
    {
        string feedback = RaidMenuPresenter.ResolveExtractionPersistenceFeedback(
            saver.LocalSaveStatus, false, null, out bool canRetry);
        Assert.That(feedback, Is.EqualTo("Botín asegurado."));
        Assert.That(canRetry, Is.False);
    }

    private static void AssertNoBufferedHalf(PlayerExtractionLootSaver saver)
    {
        Assert.That(GetField(saver, "_incomingStage"), Is.Null);
        Assert.That(GetField(saver, "_incomingCommit"), Is.Null);
    }

    private static object GetField(PlayerExtractionLootSaver saver, string name) => Field(name).GetValue(saver);

    private static void SetField(PlayerExtractionLootSaver saver, string name, object value) => Field(name).SetValue(saver, value);

    private static System.Reflection.FieldInfo Field(string name)
    {
        var field = typeof(PlayerExtractionLootSaver).GetField(
            name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, name);
        return field;
    }
}
#endif

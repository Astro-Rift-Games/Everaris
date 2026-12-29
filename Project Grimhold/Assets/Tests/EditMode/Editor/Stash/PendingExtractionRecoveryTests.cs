#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Login replay of a pending extraction: only <c>NO_AUTHORITATIVE_RESULT</c> retires the matching
/// record (the backend can no longer credit it); every other outcome retains it unchanged.
/// </summary>
public sealed class PendingExtractionRecoveryTests
{
    private const string RetiredWarning =
        "[ApplicationStashServiceBootstrapper] Pending extraction retired: the backend can no longer credit this result. " +
        "The loot of this raid is lost; backend inventory remains authoritative.";

    private static readonly Regex ReplayFailureLog = new(@"Failed to recover pending extraction commit: ");

    private LootDefinitionCatalog _catalog;
    private ProfileId _profile;
    private FaultingRepository _repository;
    private LocalProfileStore _store;
    private ExtractionReceipt _receipt;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        _profile = new ProfileId("pending_extraction_profile");
        _repository = new FaultingRepository();
        Assert.That(_repository.Initialize(_profile, _catalog), Is.True);
        _store = new LocalProfileStore(_repository, _profile, _catalog);
        Assert.That(_store.ReconcileRemoteState(BackendInventory(3), null, _catalog, null),
            Is.EqualTo(StashOperationResult.Success));
        _receipt = new ExtractionReceipt("raid_extraction_pending", _profile, 1);
    }

    [Test]
    public async Task MissingAuthoritativeResult_RetiresMatchingPending_WarnsOnce_ThenReconcilesToBackend()
    {
        CommitPending(_receipt, new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0));
        Assert.That(_store.GetLoadout(), Is.Not.Empty, "The extracted loot is optimistic local state.");
        Assert.That(_store.ApplyConfirmedTransferAll(EmptyTransferAll(10)), Is.EqualTo(StashOperationResult.InvalidInventory),
            "A pending extraction blocks bulk transfer.");
        int commits = 0, commitsAtReconcile = -1, reconciles = 0, requests = 0;
        _store.ProfileCommitted += _ => commits++;
        LogAssert.Expect(LogType.Warning, RetiredWarning);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            request =>
            {
                requests++;
                Assert.That(request.raidId, Is.EqualTo(_receipt.RaidId));
                Assert.That(request.resultSequence, Is.EqualTo(_receipt.ResultSequence));
                Assert.That(request.items, Has.Length.EqualTo(1));
                Assert.That(request.items[0].lootId, Is.EqualTo("RES_WITHERED_BONE"));
                Assert.That(request.items[0].amount, Is.EqualTo(2));
                return Task.FromResult((false, default(CommitExtractionUnifiedResult),
                    new BackendError { error = "NO_AUTHORITATIVE_RESULT" }));
            },
            (_, _) => throw new Exception("Nothing was credited, so nothing can be completed."),
            () =>
            {
                reconciles++;
                commitsAtReconcile = commits;
                Assert.That(_store.PendingExtractionCommit, Is.Null, "Retirement must precede reconciliation.");
                return Task.FromResult(_store.ReconcileRemoteState(BackendInventory(5), null, _catalog, null) ==
                                       StashOperationResult.Success);
            });

        Assert.That(saved, Is.False, "An uncreditable extraction must never be reported as saved.");
        Assert.That(requests, Is.EqualTo(1));
        Assert.That(reconciles, Is.EqualTo(1));
        Assert.That(commitsAtReconcile, Is.EqualTo(1), "Retirement is exactly one store write.");
        Assert.That(commits, Is.EqualTo(2), "One write to retire, one to reconcile.");
        Assert.That(_store.PendingExtractionCommit, Is.Null);
        Assert.That(_store.GetLoadout(), Is.Empty, "The loot of that raid is treated as lost.");
        Assert.That(_store.RemoteRevision, Is.EqualTo(5));
        Assert.That(_store.ApplyConfirmedTransferAll(EmptyTransferAll(10)), Is.EqualTo(StashOperationResult.Success),
            "Operations gated on the pending extraction are unblocked.");
        string after = LocalProfileSaveCodec.Encode(_repository.Snapshot);
        Assert.That(await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            _ => throw new Exception("A retired record must not replay."), null, null), Is.True);
        Assert.That(LocalProfileSaveCodec.Encode(_repository.Snapshot), Is.EqualTo(after));
        LogAssert.NoUnexpectedReceived();
    }

    [TestCase("TIMEOUT")]
    [TestCase("CONCURRENT_MUTATION")]
    [TestCase("RESULT_CONFLICT")]
    [TestCase("REVISION_CONFLICT")]
    public async Task OtherFailures_RetainExactPendingState_WithoutReconciling(string code)
    {
        CommitPending(_receipt, new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0));
        string before = LocalProfileSaveCodec.Encode(_repository.Snapshot);
        LogAssert.Expect(LogType.Error, ReplayFailureLog);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult), new BackendError { error = code })),
            (_, _) => throw new Exception("A failed commit must not complete."),
            () => throw new Exception("A retained record must not reconcile."));

        Assert.That(saved, Is.False);
        Assert.That(LocalProfileSaveCodec.Encode(_repository.Snapshot), Is.EqualTo(before));
        Assert.That(_store.PendingExtractionCommit.Receipt, Is.EqualTo(_receipt));
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public async Task Success_CompletesWithAcknowledgedRevision_AndDoesNotRetireOrReconcile()
    {
        CommitPending(_receipt, new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0));
        ExtractionReceipt? completedReceipt = null;
        int completedRevision = -1;
        LogAssert.Expect(LogType.Log, "[ApplicationStashServiceBootstrapper] Successfully recovered pending extraction commit.");

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            _ => Task.FromResult((true, new CommitExtractionUnifiedResult { revision = 8 }, default(BackendError))),
            (receipt, revision) =>
            {
                completedReceipt = receipt;
                completedRevision = revision;
                return Task.FromResult(true);
            },
            () => throw new Exception("A completed extraction hydrates through the completion path."));

        Assert.That(saved, Is.True);
        Assert.That(completedReceipt, Is.EqualTo(_receipt));
        Assert.That(completedRevision, Is.EqualTo(8));
        Assert.That(_store.PendingExtractionCommit, Is.Not.Null, "Completion belongs to the injected hydration delegate.");
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public async Task Success_WithFailedHydration_RetainsPending_WithoutReconciling()
    {
        CommitPending(_receipt, new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0));
        string before = LocalProfileSaveCodec.Encode(_repository.Snapshot);
        LogAssert.Expect(LogType.Error, new Regex("authoritative hydration failed"));

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            _ => Task.FromResult((true, new CommitExtractionUnifiedResult { revision = 8 }, default(BackendError))),
            (_, _) => Task.FromResult(false),
            () => throw new Exception("Failed hydration keeps the record; it must not reconcile."));

        Assert.That(saved, Is.False);
        Assert.That(LocalProfileSaveCodec.Encode(_repository.Snapshot), Is.EqualTo(before));
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public async Task MissingAuthoritativeResult_RetirementWriteFailure_RetainsPending_WithoutReconciling()
    {
        CommitPending(_receipt, new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0));
        string before = LocalProfileSaveCodec.Encode(_repository.Snapshot);
        _repository.FailSave = true;
        LogAssert.Expect(LogType.Error,
            "[LocalProfileStore] Commit failed. Available=True; Status=Ready; Error=Injected atomic-write failure.");
        LogAssert.Expect(LogType.Error, ReplayFailureLog);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult),
                new BackendError { error = "NO_AUTHORITATIVE_RESULT" })),
            (_, _) => throw new Exception("A failed commit must not complete."),
            () => throw new Exception("Failed retirement must not reconcile."));

        Assert.That(saved, Is.False);
        Assert.That(LocalProfileSaveCodec.Encode(_repository.Snapshot), Is.EqualTo(before));
        Assert.That(_store.PendingExtractionCommit.Receipt, Is.EqualTo(_receipt));
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public async Task MissingAuthoritativeResult_ReceiptMismatch_RetiresNothing()
    {
        CommitPending(_receipt);
        var replacement = new ExtractionReceipt("raid_replacement", _profile, 1);
        LogAssert.Expect(LogType.Error, ReplayFailureLog);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            _ =>
            {
                // The pending record is superseded between the request and its response.
                Assert.That(_store.ClearPendingExtractionCommit(), Is.EqualTo(StashOperationResult.Success));
                CommitPending(replacement);
                return Task.FromResult((false, default(CommitExtractionUnifiedResult),
                    new BackendError { error = "NO_AUTHORITATIVE_RESULT" }));
            },
            (_, _) => throw new Exception("A failed commit must not complete."),
            () => throw new Exception("A mismatched receipt must not reconcile."));

        Assert.That(saved, Is.False);
        Assert.That(_store.PendingExtractionCommit, Is.Not.Null);
        Assert.That(_store.PendingExtractionCommit.Receipt, Is.EqualTo(replacement));
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void TryRetireExtractionCommit_IsReceiptGuarded()
    {
        CommitPending(_receipt, new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0));
        string before = LocalProfileSaveCodec.Encode(_repository.Snapshot);
        int commits = 0;
        _store.ProfileCommitted += _ => commits++;

        Assert.That(_store.TryRetireExtractionCommit(new ExtractionReceipt("other_raid", _profile, 1)),
            Is.EqualTo(StashOperationResult.InvalidInventory));
        Assert.That(_store.TryRetireExtractionCommit(new ExtractionReceipt(_receipt.RaidId, _profile, 2)),
            Is.EqualTo(StashOperationResult.InvalidInventory));
        Assert.That(LocalProfileSaveCodec.Encode(_repository.Snapshot), Is.EqualTo(before));
        Assert.That(commits, Is.Zero);

        Assert.That(_store.TryRetireExtractionCommit(_receipt), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.PendingExtractionCommit, Is.Null);
        Assert.That(commits, Is.EqualTo(1));
        Assert.That(_store.TryRetireExtractionCommit(_receipt), Is.EqualTo(StashOperationResult.InvalidInventory),
            "A retired record cannot be retired twice.");
    }

    // ---- Interrupted raid: the optimistic raid equipment has no backend instance ----------------------------
    // These tests use the production repository (codec-validated saves) over an in-memory file store; the
    // in-memory repository above never validates what it saves and cannot see the rejected retirement.

    private const string StaleReservationId = "70ae1a60894e476aa67e804df8fab89d";
    private const string NewReservationId = "2ef3ddf3a1b24c8e9a7c5d6e7f801234";
    private const string BackendWeaponInstance = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ReservedWeaponInstance = "bbbbbbbbbbbbbbbbbbbbbbbb";

    [Test]
    public void TryRetireExtractionCommit_WithInstanceLessOptimisticEquipment_PersistsAndRequiresHydration()
    {
        MemoryFileStore files = new();
        LocalProfileStore store = CreateInterruptedRaidStore(files, staleReservation: false);
        Assert.That(store.GetPreparedEquipment().Helmet.IsValid, Is.True, "The raid left optimistic equipment.");
        Assert.That(store.GetPreparedEquipment().GetInstance(EquipmentSlot.Helmet), Is.Null,
            "The optimistic equipment has no backend instance.");

        Assert.That(store.TryRetireExtractionCommit(_receipt), Is.EqualTo(StashOperationResult.Success));

        Assert.That(store.PendingExtractionCommit, Is.Null);
        Assert.That(store.RequiresEquipmentHydration, Is.True,
            "Retiring keeps instance-less equipment, so it must await authoritative hydration.");
        var reopened = new LocalProfileRepository(files, ".");
        Assert.That(reopened.Initialize(_profile, _catalog), Is.True);
        Assert.That(reopened.Snapshot.PendingExtractionCommit, Is.Null, "The retirement was persisted.");
        Assert.That(reopened.Snapshot.RequiresEquipmentHydration, Is.True);
    }

    [Test]
    public async Task MissingAuthoritativeResult_WithInstanceLessOptimisticEquipment_RetiresThenReconciles()
    {
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), staleReservation: false);
        int reconciles = 0;
        LogAssert.Expect(LogType.Warning, RetiredWarning);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult),
                new BackendError { error = "NO_AUTHORITATIVE_RESULT" })),
            (_, _) => throw new Exception("Nothing was credited, so nothing can be completed."),
            () =>
            {
                reconciles++;
                return Task.FromResult(store.ReconcileRemoteState(BackendWithEquipment(5), null, _catalog, null) ==
                                       StashOperationResult.Success);
            });

        Assert.That(saved, Is.False);
        Assert.That(reconciles, Is.EqualTo(1), "A persisted retirement must reach reconciliation.");
        Assert.That(store.PendingExtractionCommit, Is.Null);
        Assert.That(store.RequiresEquipmentHydration, Is.False);
        Assert.That(store.GetPreparedEquipment().GetInstance(EquipmentSlot.WeaponSetAMainHand).InstanceId,
            Is.EqualTo(BackendWeaponInstance), "The backend equipment replaced the optimistic one.");
        LogAssert.NoUnexpectedReceived();
    }

    [TestCase(false, TestName = "RetiredRaid_BackendHoldsNoReservation_NextRaidCanStart")]
    [TestCase(true, TestName = "RetiredRaid_BackendStillHoldsReservation_NextRaidCanStart")]
    public async Task RetiredRaid_StaleReservationDoesNotBlockNextRaid(bool backendStillHoldsReservation)
    {
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), staleReservation: true);
        // Login: the id is captured, then the local reservation is dropped without rollback (the raid was played).
        string staleId = store.PendingReservation.ReservationId;
        Assert.That(staleId, Is.EqualTo(StaleReservationId));
        Assert.That(store.TryConfirmLoadoutReservation(staleId), Is.EqualTo(StashOperationResult.Success));
        InventoryData backend = BackendWithEquipment(5, backendStillHoldsReservation ? StaleReservationId : null);
        var cleared = new System.Collections.Generic.List<string>();
        LogAssert.Expect(LogType.Warning, RetiredWarning);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult),
                new BackendError { error = "NO_AUTHORITATIVE_RESULT" })),
            (_, _) => throw new Exception("Nothing was credited, so nothing can be completed."),
            () => Task.FromResult(store.ReconcileRemoteState(backend, null, _catalog, null) == StashOperationResult.Success),
            staleId,
            id =>
            {
                // Backend loss clear: guarded by the expected id, a no-op when nothing is reserved.
                cleared.Add(id);
                if (backend.pendingReservation.reservationId == id) backend.pendingReservation = default;
                return Task.FromResult(true);
            });

        Assert.That(saved, Is.False);
        Assert.That(cleared, Is.EqualTo(new[] { StaleReservationId }), "Only the retired raid's reservation is released.");
        Assert.That(store.PendingReservation, Is.Null, "The retired raid's reservation must not come back from the backend.");
        Assert.That(store.TryCreateLoadoutReservation(NewReservationId, out PendingLoadoutReservation next),
            Is.EqualTo(StashOperationResult.Success), "The player can start the next raid.");
        Assert.That(next.ReservationId, Is.EqualTo(NewReservationId));
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public async Task RetiredRaid_FailedReservationRelease_StillReconciles_AndNeverReportsSaved()
    {
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), staleReservation: true);
        int reconciles = 0;
        LogAssert.Expect(LogType.Warning, RetiredWarning);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult),
                new BackendError { error = "NO_AUTHORITATIVE_RESULT" })),
            (_, _) => throw new Exception("Nothing was credited, so nothing can be completed."),
            () =>
            {
                reconciles++;
                return Task.FromResult(true);
            },
            StaleReservationId,
            _ => Task.FromResult(false));

        Assert.That(saved, Is.False);
        Assert.That(reconciles, Is.EqualTo(1), "A failed release leaves an orphan for the next login; it must not skip reconciliation.");
        Assert.That(store.PendingExtractionCommit, Is.Null);
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public async Task OtherFailures_NeverReleaseTheReservation()
    {
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), staleReservation: true);
        LogAssert.Expect(LogType.Error, ReplayFailureLog);

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult), new BackendError { error = "TIMEOUT" })),
            (_, _) => throw new Exception("A failed commit must not complete."),
            () => throw new Exception("A retained record must not reconcile."),
            StaleReservationId,
            _ => throw new Exception("The raid may still be creditable; its reservation must stay."));

        Assert.That(saved, Is.False);
        Assert.That(store.PendingExtractionCommit, Is.Not.Null);
        Assert.That(store.PendingReservation.ReservationId, Is.EqualTo(StaleReservationId));
        LogAssert.NoUnexpectedReceived();
    }

    // ---- FIX-25: only the reservation of the extracted raid belongs to the pending extraction ----------------

    private const string OtherRaid = "raid_other";

    [Test]
    public void Login_ConfirmsTheReservationOfTheExtractedRaid()
    {
        InventoryData backend = BackendWithEquipment(3, StaleReservationId, _receipt.RaidId);
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), backend);

        Assert.That(ApplicationStashServiceBootstrapper.ConfirmPlayedReservationOnLogin(store, backend),
            Is.EqualTo(StaleReservationId));
        Assert.That(store.PendingReservation, Is.Null);
    }

    [TestCase(OtherRaid)]
    [TestCase("")]
    [TestCase(null)]
    public void Login_LeavesAReservationNotProvenToBeOfTheExtractedRaid(string raidId)
    {
        InventoryData backend = BackendWithEquipment(3, NewReservationId, raidId);
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), backend);
        int commits = 0;
        store.ProfileCommitted += _ => commits++;

        Assert.That(ApplicationStashServiceBootstrapper.ConfirmPlayedReservationOnLogin(store, backend), Is.Null);
        Assert.That(store.PendingReservation.ReservationId, Is.EqualTo(NewReservationId));
        Assert.That(commits, Is.Zero);
    }

    [Test]
    public void Login_WithoutBackendInventory_LeavesTheReservation()
    {
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), staleReservation: true);

        Assert.That(ApplicationStashServiceBootstrapper.ConfirmPlayedReservationOnLogin(store, null), Is.Null);
        Assert.That(store.PendingReservation.ReservationId, Is.EqualTo(StaleReservationId));
    }

    [Test]
    public void Login_WithAPendingDefeat_LeavesTheReservationToItsReceiptBoundCompletion()
    {
        InventoryData backend = BackendWithEquipment(3, StaleReservationId, _receipt.RaidId);
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), backend);
        Assert.That(store.TryCommitDefeatProgression(new ProgressionReceipt(OtherRaid, _profile, 1, 10, 1), 1, 10),
            Is.EqualTo(StashOperationResult.Success));
        // Login hydration brings the reservation back while both commits are pending.
        Assert.That(store.ReconcileRemoteState(backend, null, _catalog, null), Is.EqualTo(StashOperationResult.Success));
        Assert.That(store.PendingDefeatCommit, Is.Not.Null);
        Assert.That(store.PendingReservation.ReservationId, Is.EqualTo(StaleReservationId));

        Assert.That(ApplicationStashServiceBootstrapper.ConfirmPlayedReservationOnLogin(store, backend), Is.Null);
        Assert.That(store.PendingReservation.ReservationId, Is.EqualTo(StaleReservationId));
    }

    [TestCase("NO_AUTHORITATIVE_RESULT")]
    [TestCase("RESULT_RESERVATION_MISMATCH")]
    public async Task RetiredExtraction_NeverReleasesTheReservationOfAnotherRaid(string code)
    {
        InventoryData backend = BackendWithEquipment(5, NewReservationId, OtherRaid);
        LocalProfileStore store = CreateInterruptedRaidStore(new MemoryFileStore(), backend);
        LogAssert.Expect(LogType.Warning, new Regex("not proven to belong to the pending extraction"));
        string playedId = ApplicationStashServiceBootstrapper.ConfirmPlayedReservationOnLogin(store, backend);
        LogAssert.Expect(LogType.Warning, new Regex("Pending extraction retired"));

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult), new BackendError { error = code })),
            (_, _) => throw new Exception("Nothing was credited, so nothing can be completed."),
            () => Task.FromResult(store.ReconcileRemoteState(backend, null, _catalog, null) == StashOperationResult.Success),
            playedId,
            _ => throw new Exception("The other raid's reservation must not be cleared as a loss."));

        Assert.That(saved, Is.False);
        Assert.That(store.PendingExtractionCommit, Is.Null);
        Assert.That(store.PendingReservation.ReservationId, Is.EqualTo(NewReservationId));
        Assert.That(store.PendingReservation.PreparedEquipment.GetInstance(EquipmentSlot.WeaponSetAMainHand).InstanceId,
            Is.EqualTo(ReservedWeaponInstance), "The reserved equipment is intact.");
        LogAssert.NoUnexpectedReceived();
    }

    [TestCase("RESULT_ALREADY_CONSUMED")]
    [TestCase("RESULT_RESERVATION_MISMATCH")]
    public async Task SettledResult_RetiresAndReconciles_WithoutClearingAnyReservation(string code)
    {
        CommitPending(_receipt, new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0));
        int reconciles = 0;
        LogAssert.Expect(LogType.Warning, new Regex($"Pending extraction retired: .*{code}"));

        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync(_store,
            _ => Task.FromResult((false, default(CommitExtractionUnifiedResult), new BackendError { error = code })),
            (_, _) => throw new Exception("A failed commit must not complete."),
            () =>
            {
                reconciles++;
                return Task.FromResult(_store.ReconcileRemoteState(BackendInventory(5), null, _catalog, null) ==
                                       StashOperationResult.Success);
            },
            StaleReservationId,
            _ => throw new Exception("The commit that consumed the result may still be writing; nothing is released."));

        Assert.That(saved, Is.False);
        Assert.That(reconciles, Is.EqualTo(1));
        Assert.That(_store.PendingExtractionCommit, Is.Null);
        Assert.That(_store.RemoteRevision, Is.EqualTo(5));
        LogAssert.NoUnexpectedReceived();
    }

    [TestCase("TOO_MANY_REQUESTS", 2, true)]
    [TestCase("REVISION_CONFLICT", 2, true)]
    [TestCase("NO_AUTHORITATIVE_RESULT", 1, false)]
    public async Task LoginReplay_RetriesTransientFailures_ButNotAMissingResult(string code, int expectedCalls, bool succeeds)
    {
        Func<int, Task> previousDelay = RemoteIdempotentRetryPolicy.DelayAsync;
        RemoteIdempotentRetryPolicy.DelayAsync = _ => Task.CompletedTask;
        try
        {
            int calls = 0;
            var outcome = await ApplicationStashServiceBootstrapper.CommitPendingExtractionWithRetryAsync(() =>
                Task.FromResult(++calls == 1
                    ? (false, default(CommitExtractionUnifiedResult), new BackendError { error = code })
                    : (true, new CommitExtractionUnifiedResult { revision = 8 }, default(BackendError))));
            Assert.That(outcome.success, Is.EqualTo(succeeds));
            Assert.That(calls, Is.EqualTo(expectedCalls));
        }
        finally { RemoteIdempotentRetryPolicy.DelayAsync = previousDelay; }
    }

    [TestCase(OtherRaid, false)]
    [TestCase("raid_extraction_pending", true)]
    [TestCase(null, true)]
    public void ServerPendingExtraction_DoesNotClaimTheReservationOfAnotherRaid(string reservationRaid, bool recovers)
    {
        InventoryData backend = BackendWithEquipment(3, NewReservationId, reservationRaid);
        backend.pendingAuthoritativeExtraction = new ExtractionReceiptData { raidId = _receipt.RaidId, resultSequence = 1 };

        Assert.That(ApplicationStashServiceBootstrapper.HasPendingServerAuthoritativeExtraction(backend, out _),
            Is.EqualTo(recovers));
    }

    [Test]
    public void PendingExtraction_BlocksANewReservation_UntilItIsResolved()
    {
        LocalProfileStore store = StoreWithArmedPendingExtraction(_profile);
        int commits = 0;
        store.ProfileCommitted += _ => commits++;

        Assert.That(store.TryPrepareExpeditionEquipment(), Is.EqualTo(ExpeditionPreparationResult.ExtractionPending));
        Assert.That(store.TryCreateLoadoutReservation(NewReservationId, out PendingLoadoutReservation refused),
            Is.EqualTo(StashOperationResult.ReservationPending));
        Assert.That(refused, Is.Null);
        Assert.That(store.PendingReservation, Is.Null);
        Assert.That(commits, Is.Zero);

        Assert.That(store.ClearPendingExtractionCommit(), Is.EqualTo(StashOperationResult.Success));
        Assert.That(store.TryPrepareExpeditionEquipment(), Is.EqualTo(ExpeditionPreparationResult.Success));
        Assert.That(store.TryCreateLoadoutReservation(NewReservationId, out _), Is.EqualTo(StashOperationResult.Success));
    }

    [Test]
    public void OfflineDevelopmentProfile_HasNoBackendToWaitFor_AndCanReserveAgain()
    {
        Assert.That(DevelopmentProfileIdentity.TryCreate("fix-25", out ProfileId development), Is.True);
        LocalProfileStore store = StoreWithArmedPendingExtraction(development);

        Assert.That(store.TryPrepareExpeditionEquipment(), Is.EqualTo(ExpeditionPreparationResult.Success));
        Assert.That(store.TryCreateLoadoutReservation(NewReservationId, out _), Is.EqualTo(StashOperationResult.Success));
    }

    private LocalProfileStore StoreWithArmedPendingExtraction(ProfileId profile)
    {
        var repository = new InMemoryLocalProfileRepository();
        Assert.That(repository.Initialize(profile, _catalog), Is.True);
        var store = new LocalProfileStore(repository, profile, _catalog);
        PreparedEquipmentLoadout armed = default(PreparedEquipmentLoadout)
            .With(EquipmentSlot.WeaponSetAMainHand, new LootId("rapier"));
        Assert.That(store.TryCommitExtraction(new ExtractionReceipt(_receipt.RaidId, profile, 1),
            Array.Empty<StashItem>(), armed, 0, 1, 0), Is.EqualTo(StashOperationResult.Success));
        return store;
    }

    /// <summary>
    /// The state an abruptly stopped raid leaves behind: the backend inventory (with instances), an optional
    /// reservation for the raid, and a pending extraction whose optimistic equipment has no backend instance.
    /// </summary>
    private LocalProfileStore CreateInterruptedRaidStore(MemoryFileStore files, bool staleReservation) =>
        CreateInterruptedRaidStore(files, BackendWithEquipment(3, staleReservation ? StaleReservationId : null));

    private LocalProfileStore CreateInterruptedRaidStore(MemoryFileStore files, InventoryData backend)
    {
        var repository = new LocalProfileRepository(files, ".");
        Assert.That(repository.Initialize(_profile, _catalog), Is.True);
        var store = new LocalProfileStore(repository, _profile, _catalog);
        Assert.That(store.ReconcileRemoteState(backend, null, _catalog, null),
            Is.EqualTo(StashOperationResult.Success));
        PreparedEquipmentLoadout optimistic = default(PreparedEquipmentLoadout)
            .With(EquipmentSlot.Helmet, new LootId("placeholder_helmet"));
        Assert.That(store.TryCommitExtraction(_receipt, new[] { new StashItem(new LootId("RES_WITHERED_BONE"), 2, 0) },
            optimistic, 0, 1, 0), Is.EqualTo(StashOperationResult.Success));
        return store;
    }

    private static InventoryData BackendWithEquipment(int revision, string reservationId = null, string raidId = null)
    {
        InventoryData data = BackendInventory(revision);
        data.preparedEquipment = WeaponEquipment(BackendWeaponInstance);
        if (reservationId != null)
            data.pendingReservation = new PendingReservationData
            {
                reservationId = reservationId,
                raidId = raidId,
                items = new InventoryItemData[0],
                preparedEquipment = WeaponEquipment(ReservedWeaponInstance)
            };
        return data;
    }

    private static PreparedEquipmentData WeaponEquipment(string instanceId) => PreparedEquipmentData.FromLoadout(
        default(PreparedEquipmentLoadout).With(EquipmentSlot.WeaponSetAMainHand, new LootId("rapier"),
            new EquipmentInstance(instanceId, default(WeaponInstanceModifiers))));

    private sealed class MemoryFileStore : ILocalProfileFileStore
    {
        private readonly System.Collections.Generic.Dictionary<string, string> _files = new();
        public bool Exists(string path) => _files.ContainsKey(path);
        public bool TryRead(string path, out string contents, out string error)
        {
            error = null;
            return _files.TryGetValue(path, out contents);
        }
        public bool TryWriteAtomically(string mainPath, string temporaryPath, string backupPath, string contents, out string error)
        {
            if (_files.TryGetValue(mainPath, out string previous)) _files[backupPath] = previous;
            _files[mainPath] = contents;
            error = null;
            return true;
        }
        public bool TryRestoreMainFromBackup(string mainPath, string backupPath, out string error)
        {
            error = null;
            if (!_files.TryGetValue(backupPath, out string contents)) return false;
            _files[mainPath] = contents;
            return true;
        }
    }

    private void CommitPending(ExtractionReceipt receipt, params StashItem[] items) =>
        Assert.That(_store.TryCommitExtraction(receipt, items, default, 0, 1, 0), Is.EqualTo(StashOperationResult.Success));

    private static TransferAllResult EmptyTransferAll(int revision) => new TransferAllResult
    {
        stash = new InventoryItemData[0], loadout = new InventoryItemData[0], revision = revision
    };

    private static InventoryData BackendInventory(int revision) => new InventoryData
    {
        inventorySchemaVersion = 3, stash = new InventoryItemData[0], loadout = new InventoryItemData[0], revision = revision
    };

    private sealed class FaultingRepository : ILocalProfileRepository
    {
        private readonly InMemoryLocalProfileRepository _inner = new InMemoryLocalProfileRepository();
        public bool FailSave;
        public LocalProfilePersistenceStatus Status => _inner.Status;
        public string LastError => _inner.LastError;
        public LocalProfileSnapshot Snapshot => _inner.Snapshot;
        public bool Initialize(ProfileId profileId, LootDefinitionCatalog catalog) => _inner.Initialize(profileId, catalog);
        public bool TrySave(LocalProfileSnapshot snapshot, out string error)
        {
            if (FailSave) { error = "Injected atomic-write failure"; return false; }
            return _inner.TrySave(snapshot, out error);
        }
    }
}
#endif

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
    [TestCase("RESULT_ALREADY_CONSUMED")]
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

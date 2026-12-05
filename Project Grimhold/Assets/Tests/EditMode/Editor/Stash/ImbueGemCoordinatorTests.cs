#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// TASK-348 S1, S2, S5, S6: the Town coordinator applies a confirmed imbuing as one authoritative snapshot (lists, server Gold and,
/// for an equipped piece, prepared equipment), never applies a local preview, and the remote service reaches the imbuing
/// endpoint behind the same gates as the other gem operations. The profile is on inventory schema 6.
/// </summary>
public sealed class ImbueGemCoordinatorTests
{
    private const string WeaponId = "0123456789abcdef01234567";
    private const string FireShardGem = "1123456789abcdef01234567";
    private const string IceFragmentGem = "2123456789abcdef01234567";
    private const string FireShard = "GEM_FIRE_SHARD";
    private const string IceFragment = "GEM_ICE_FRAGMENT";
    private const string Fire2 = "{\"element\":\"FIRE\",\"level\":2}";
    private const string Ice4 = "{\"element\":\"ICE\",\"level\":4}";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");

    private LootDefinitionCatalog _catalog;
    private InMemoryLocalProfileRepository _repository;
    private LocalProfileStore _store;
    private GameObject _owner;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        _owner = new GameObject("ImbueGemCoordinatorTest");
        UseSnapshot(Items(WeaponEntry(null)), default);
    }

    /// <summary>Schema 6, revision 9, 400 Gold, a Fire Shard and an Ice Fragment in the Inventory; the given Stash and prepared equipment.</summary>
    private void UseSnapshot(InventoryItemData[] stash, PreparedEquipmentData prepared, int schema = 6)
    {
        _repository = new InMemoryLocalProfileRepository();
        Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
        var snapshot = _repository.Snapshot.Clone();
        snapshot.RequiresEquipmentHydration = true;
        var data = new InventoryData
        {
            inventorySchemaVersion = schema, revision = 9, currency = 400, loadout = TwoGems(), stash = stash, preparedEquipment = prepared
        };
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, _catalog, null), Is.True);
        Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
        _store = new LocalProfileStore(_repository, Profile, _catalog);
    }

    [TearDown]
    public void TearDown() => UnityEngine.Object.DestroyImmediate(_owner);

    // ---- fixtures ----------------------------------------------------------------------------------------------------

    private static string GemEntry(int slot, string lootId, string id) =>
        "{\"slot\":" + slot + ",\"lootId\":\"" + lootId + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + id + "\",\"origin\":\"town\"}}";

    private static string WeaponModifiers(string imbue) =>
        "{\"gemSocketCount\":2,\"gems\":[null,null]" + (imbue == null ? "" : ",\"imbue\":" + imbue) + "}";

    private static string WeaponEntry(string imbue) =>
        "{\"slot\":9,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId + "\",\"modifiers\":" + WeaponModifiers(imbue) + "}}";

    private static InventoryItemData[] Items(params string[] entries) =>
        JsonConvert.DeserializeObject<InventoryItemData[]>("[" + string.Join(",", entries) + "]");

    private static InventoryItemData[] TwoGems() => Items(GemEntry(3, FireShard, FireShardGem), GemEntry(4, IceFragment, IceFragmentGem));
    private static InventoryItemData[] OnlyTheIceFragment() => Items(GemEntry(4, IceFragment, IceFragmentGem));

    /// <summary>The prepared-equipment wire shape of the response: <c>{ lootId, instance }</c> per equipped slot, null otherwise.</summary>
    private static PreparedEquipmentData Equipped(string imbue) => JsonConvert.DeserializeObject<PreparedEquipmentData>(
        "{\"weaponSlot1\":{\"lootId\":\"rapier\",\"instance\":{\"instanceId\":\"" + WeaponId + "\",\"modifiers\":" + WeaponModifiers(imbue) +
        "}},\"weaponSlot2\":null,\"helmet\":null,\"armor\":null,\"gloves\":null,\"boots\":null}");

    private static PreparedEquipmentData NothingEquipped() => JsonConvert.DeserializeObject<PreparedEquipmentData>(
        "{\"weaponSlot1\":null,\"weaponSlot2\":null,\"helmet\":null,\"armor\":null,\"gloves\":null,\"boots\":null}");

    private static GemOperationResult Done(InventoryItemData[] stash, int revision = 10, long currency = 250, bool alreadySecured = false) => new()
    {
        stash = stash, loadout = OnlyTheIceFragment(), revision = revision, goldSpent = 150, currency = currency, alreadySecured = alreadySecured,
        imbue = JsonConvert.DeserializeObject<EquipmentImbueData>(Fire2), consumedGemInstanceId = FireShardGem
    };

    private static ImbueGemRequest StoredRequest(int revision = 9) => new()
    {
        transactionId = "1767225600000_0123456789abcdef0123456789abcdef", expectedRevision = revision,
        pieceList = InventoryList.Stash, pieceSlot = 9, instanceId = WeaponId,
        gem = new ImbueGemRequest.Gem { list = InventoryList.Loadout, slot = 3, lootId = FireShard, instanceId = FireShardGem }
    };

    private static ImbueGemRequest EquippedRequest() => new()
    {
        transactionId = "1767225600002_0123456789abcdef0123456789abcdef", expectedRevision = 9, equipped = true,
        equipmentSlot = EquipmentSlot.WeaponSetAMainHand, instanceId = WeaponId,
        gem = new ImbueGemRequest.Gem { list = InventoryList.Loadout, slot = 3, lootId = FireShard, instanceId = FireShardGem }
    };

    private StashTransferCoordinator Coordinator(FakeRemote remote, IProfileReconciliation reconciliation = null)
    {
        var stash = _owner.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
        var loadout = _owner.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
        return new StashTransferCoordinator(Profile, stash, loadout, remote, reconciliation);
    }

    private void AssertStateUntouched()
    {
        Assert.That(_store.RemoteRevision, Is.EqualTo(9));
        Assert.That(_store.GetCurrency(), Is.EqualTo(400));
        Assert.That(_store.GetLoadout().Select(item => item.GemInstance.InstanceId), Is.EqualTo(new[] { FireShardGem, IceFragmentGem }));
        Assert.That(_store.GetStash().Single().Instance.InstanceId, Is.EqualTo(WeaponId));
    }

    // ---- applying a confirmed imbuing ---------------------------------------------------------------------------------

    [Test]
    public async Task Imbue_AppliesTheAuthoritativeListsRevisionGoldAndTheImbuing_KeepingThePieceIdentity()
    {
        var remote = new FakeRemote { Imbue = Done(Items(WeaponEntry(Fire2))) };

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "imbue" }));
        Assert.That(remote.LastImbue.gem.instanceId, Is.EqualTo(FireShardGem));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(6));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.GetCurrency(), Is.EqualTo(250));
        Assert.That(_store.GetLoadout().Select(item => item.GemInstance.InstanceId), Is.EqualTo(new[] { IceFragmentGem }), "The consumed gem is gone.");
        StashItem piece = _store.GetStash().Single();
        Assert.That(piece.Instance.InstanceId, Is.EqualTo(WeaponId), "The Blacksmith keeps the identity of the piece.");
        Assert.That(piece.Slot, Is.EqualTo(9));
        Assert.That(piece.Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire, 2)));
        Assert.That(piece.Instance.Modifiers.Value.GemSocketCount, Is.EqualTo(2), "The imbuing does not use a gem socket.");
    }

    [Test]
    public async Task Imbue_AppliesTheServerBalance_NotLocalArithmetic()
    {
        var remote = new FakeRemote { Imbue = Done(Items(WeaponEntry(Fire2)), currency: 237) };

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(_store.GetCurrency(), Is.EqualTo(237));
    }

    [Test]
    public async Task Imbue_ReplacesThePreviousImbuing_WithoutAccumulatingIt()
    {
        UseSnapshot(Items(WeaponEntry(Ice4)), default);
        Assert.That(_store.GetStash().Single().Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice, 4)));
        var remote = new FakeRemote { Imbue = Done(Items(WeaponEntry(Fire2))) };
        remote.Imbue.replacedImbue = JsonConvert.DeserializeObject<EquipmentImbueData>(Ice4);

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(_store.GetStash().Single().Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire, 2)));
    }

    [Test]
    public async Task Imbue_OfAnEquippedPiece_TakesThePreparedEquipmentFromTheResponse()
    {
        UseSnapshot(Items(), Equipped(null));
        var remote = new FakeRemote { Imbue = Done(Items()) };
        remote.Imbue.preparedEquipment = Equipped(Fire2);

        var outcome = await Coordinator(remote).ImbueGemAsync(EquippedRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.LastImbue.equipped, Is.True);
        var equipped = _store.GetPreparedEquipment();
        Assert.That(equipped.Get(EquipmentSlot.WeaponSetAMainHand).Value, Is.EqualTo("rapier"));
        Assert.That(equipped.GetInstance(EquipmentSlot.WeaponSetAMainHand).InstanceId, Is.EqualTo(WeaponId));
        Assert.That(equipped.GetInstance(EquipmentSlot.WeaponSetAMainHand).Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire, 2)));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.GetCurrency(), Is.EqualTo(250));
    }

    [Test]
    public async Task Imbue_OfAStoredPiece_KeepsTheLocalPreparedEquipment()
    {
        UseSnapshot(Items(WeaponEntry(null)), default);
        var remote = new FakeRemote { Imbue = Done(Items(WeaponEntry(Fire2))) };

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(_store.GetPreparedEquipment().Get(EquipmentSlot.WeaponSetAMainHand).IsValid, Is.False);
    }

    [Test]
    public async Task Imbue_OfAnEquippedPiece_WhoseResponseNoLongerHoldsIt_AppliesNothing()
    {
        UseSnapshot(Items(), Equipped(null));
        var remote = new FakeRemote { Imbue = Done(Items()) };
        remote.Imbue.preparedEquipment = NothingEquipped();

        var outcome = await Coordinator(remote).ImbueGemAsync(EquippedRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(_store.RemoteRevision, Is.EqualTo(9));
        Assert.That(_store.GetCurrency(), Is.EqualTo(400));
        Assert.That(_store.GetPreparedEquipment().Get(EquipmentSlot.WeaponSetAMainHand).IsValid, Is.True, "Imbuing never removes the piece.");
    }

    [Test]
    public async Task Imbue_AResponseBalanceAboveTheLocalOne_AppliesNothing()
    {
        // An imbuing only charges Gold: a higher balance than the local one cannot come from it.
        var remote = new FakeRemote { Imbue = Done(Items(WeaponEntry(Fire2)), currency: 401) };

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        AssertStateUntouched();
    }

    [Test]
    public async Task Imbue_ARevisionThatDoesNotAdvance_AppliesNothing()
    {
        var remote = new FakeRemote { Imbue = Done(Items(WeaponEntry(Fire2)), revision: 9) };

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        AssertStateUntouched();
    }

    [Test]
    public async Task Imbue_WithAStaleRevision_IsRejectedWithoutReachingTheBackend()
    {
        var remote = new FakeRemote();

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(revision: 8), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("REVISION_CONFLICT"));
        Assert.That(remote.Calls, Is.Empty);
        AssertStateUntouched();
    }

    [Test]
    public async Task Imbue_RepeatedWithTheSameRequest_IsNeverAppliedOrChargedTwice()
    {
        var remote = new FakeRemote { Imbue = Done(Items(WeaponEntry(Fire2)), alreadySecured: true) };
        var coordinator = Coordinator(remote);
        var request = StoredRequest();

        var first = await coordinator.ImbueGemAsync(request, _store);
        var second = await coordinator.ImbueGemAsync(request, _store);

        Assert.That(first.IsSuccess, Is.True, first.RemoteErrorCode);
        Assert.That(second.IsSuccess, Is.False);
        Assert.That(second.RemoteErrorCode, Is.EqualTo("REVISION_CONFLICT"));
        Assert.That(remote.Calls, Is.EqualTo(new[] { "imbue" }), "The stale repeat never reaches the backend.");
        Assert.That(_store.GetCurrency(), Is.EqualTo(250), "Gold is debited once.");
        Assert.That(_store.GetStash().Single().Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire, 2)));
    }

    // ---- rejections --------------------------------------------------------------------------------------------------

    [TestCase(BackendErrorUtility.GemNotElemental)]
    [TestCase(BackendErrorUtility.ImbuePieceNotEligible)]
    [TestCase("GEM_NOT_AVAILABLE")]
    [TestCase("INSTANCE_MISMATCH")]
    [TestCase("INSUFFICIENT_FUNDS")]
    [TestCase("INVENTORY_MIGRATION_REQUIRED")]
    [TestCase("VALIDATION_FAILED")]
    public async Task ARejectionThatProvesNothingWasApplied_ChangesNothing_AndDoesNotReconcile(string code)
    {
        var reconciliation = new RecordingReconciliation(true);
        var remote = new FakeRemote { ImbueError = new BackendError { error = code, message = "rejected" } };

        var outcome = await Coordinator(remote, reconciliation).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.Status, Is.EqualTo(StashTransferStatus.RemoteFailed));
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo(code));
        Assert.That(reconciliation.Calls, Is.EqualTo(0));
        AssertStateUntouched();
    }

    [TestCase("REVISION_CONFLICT")]
    [TestCase("NETWORK_ERROR")]
    [TestCase("TIMEOUT")]
    public async Task AFailureThatMayFollowACommit_ReconcilesInsteadOfRetrying(string code)
    {
        var reconciliation = new RecordingReconciliation(true);
        var remote = new FakeRemote { ImbueError = new BackendError { error = code } };

        var outcome = await Coordinator(remote, reconciliation).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.Status, Is.EqualTo(StashTransferStatus.RemoteFailed));
        Assert.That(reconciliation.Calls, Is.EqualTo(1));
        Assert.That(remote.Calls, Is.EqualTo(new[] { "imbue" }), "An imbuing is never retried by the coordinator.");
    }

    [Test]
    public async Task AnExceptionFromTheRemote_ReconcilesAndReportsAnUnknownResult()
    {
        var reconciliation = new RecordingReconciliation(true);
        var remote = new FakeRemote { Throw = true };

        var outcome = await Coordinator(remote, reconciliation).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("REMOTE_RESULT_UNKNOWN"));
        Assert.That(reconciliation.Calls, Is.EqualTo(1));
        AssertStateUntouched();
    }

    [Test]
    public async Task ARemoteThatCannotImbue_IsReconciledAsUnknown_NeverAppliedLocally()
    {
        var stash = _owner.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
        var loadout = _owner.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
        var reconciliation = new RecordingReconciliation(true);
        var coordinator = new StashTransferCoordinator(Profile, stash, loadout, new RemoteWithoutImbuing(), reconciliation);

        var outcome = await coordinator.ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("REMOTE_RESULT_UNKNOWN"));
        AssertStateUntouched();
    }

    [Test]
    public async Task APendingRaidReservation_BlocksTheOperationBeforeTheBackend()
    {
        var snapshot = _repository.Snapshot.Clone();
        snapshot.PendingReservation = new PendingLoadoutReservation("reserved", Array.Empty<StashItem>());
        Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
        var remote = new FakeRemote();

        var outcome = await Coordinator(remote).ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("RESERVATION_PENDING"));
        Assert.That(remote.Calls, Is.Empty);
    }

    [Test]
    public async Task APendingFlagCoversTheWholeOperation_AndRaisesItsEvent()
    {
        var remote = new FakeRemote { Gate = new TaskCompletionSource<bool>(), Imbue = Done(Items(WeaponEntry(Fire2))) };
        var coordinator = Coordinator(remote);
        int changes = 0;
        coordinator.GemOperationPendingChanged += () => changes++;
        Assert.That(coordinator.HasGemOperationPending, Is.False);

        Task<StashTransferOutcome> running = coordinator.ImbueGemAsync(StoredRequest(), _store);

        Assert.That(coordinator.HasGemOperationPending, Is.True);
        remote.Gate.SetResult(true);
        Assert.That((await running).IsSuccess, Is.True);
        Assert.That(coordinator.HasGemOperationPending, Is.False);
        Assert.That(changes, Is.EqualTo(2));
    }

    [Test]
    public async Task ARemoteWithoutGemOperations_IsUnavailable()
    {
        var stash = _owner.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
        var loadout = _owner.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
        var coordinator = new StashTransferCoordinator(Profile, stash, loadout, new InventoryOnlyRemote(), null);

        var outcome = await coordinator.ImbueGemAsync(StoredRequest(), _store);

        Assert.That(outcome.Status, Is.EqualTo(StashTransferStatus.Unavailable));
        AssertStateUntouched();
    }

    // ---- real HTTP service: same gates as the other gem operations ----------------------------------------------------

    [Test]
    public async Task RemoteService_PostsTheImbuingToItsEndpointWithTheExactBody()
    {
        using var server = new LoopbackBackendServer(request => LoopbackBackendServer.Reply.Ok(
            "{\"stash\":[],\"loadout\":[],\"revision\":10,\"goldSpent\":150,\"currency\":250," +
            "\"imbue\":" + Fire2 + ",\"replacedImbue\":" + Ice4 + ",\"consumedGemInstanceId\":\"" + FireShardGem + "\"}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store);

        var stored = await fixture.Service.ImbueGemAsync(StoredRequest());
        var equipped = await fixture.Service.ImbueGemAsync(EquippedRequest());

        Assert.That(stored.success && equipped.success, Is.True);
        Assert.That(stored.data.imbue.element, Is.EqualTo("FIRE"));
        Assert.That(stored.data.replacedImbue.level, Is.EqualTo(4));
        Assert.That(server.Requests.Select(request => (request.Method, request.Path)), Is.EqualTo(new[]
        {
            ("POST", "/character/me/inventory/gems/imbue"), ("POST", "/character/me/inventory/gems/imbue")
        }));
        JObject storedBody = JObject.Parse(server.Requests[0].Body);
        Assert.That(storedBody.Value<string>("pieceList"), Is.EqualTo("stash"));
        Assert.That(storedBody.Value<int>("pieceSlot"), Is.EqualTo(9));
        Assert.That(storedBody.Value<string>("transactionId"), Is.EqualTo(StoredRequest().transactionId));
        Assert.That(storedBody["gem"].Value<string>("instanceId"), Is.EqualTo(FireShardGem));
        JObject equippedBody = JObject.Parse(server.Requests[1].Body);
        Assert.That(equippedBody.Value<string>("pieceList"), Is.EqualTo("equipment"));
        Assert.That(equippedBody.Value<string>("equipmentSlot"), Is.EqualTo("weaponSlot1"));
        Assert.That(equippedBody["pieceSlot"], Is.Null);
    }

    [Test]
    public async Task RemoteService_WithoutAHydratedInstanceStore_ReportsMigrationRequiredWithoutSending()
    {
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Ok("{\"revision\":10}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, null);

        Assert.That((await fixture.Service.ImbueGemAsync(StoredRequest())).error.error, Is.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That(server.Requests, Is.Empty);
    }

    [TestCase(BackendErrorUtility.GemNotElemental)]
    [TestCase(BackendErrorUtility.ImbuePieceNotEligible)]
    public async Task RemoteService_ARejection_IsReturnedAsTheBackendCode(string code)
    {
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Rejected(409, code));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store);

        var result = await fixture.Service.ImbueGemAsync(StoredRequest());

        Assert.That(result.success, Is.False);
        Assert.That(result.error.error, Is.EqualTo(code));
    }

    // ---- fakes -------------------------------------------------------------------------------------------------------

    private sealed class RecordingReconciliation : IProfileReconciliation
    {
        private readonly bool _result;
        public int Calls;
        public RecordingReconciliation(bool result) => _result = result;
        public Task<bool> ReconcileAsync() { Calls++; return Task.FromResult(_result); }
    }

    private class InventoryOnlyRemote : IRemoteInventoryService
    {
        public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> lootIds) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId lootId, int amount) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> MoveToStashAsync(LootId lootId, int amount) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
    }

    /// <summary>A gem operation service whose imbuing is not available: it fails like any unsupported remote call.</summary>
    private sealed class RemoteWithoutImbuing : InventoryOnlyRemote, IRemoteGemOperationService
    {
        public Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(ImbueGemRequest request) => throw new NotSupportedException();
        public Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request) => throw new NotSupportedException();
        public Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request) => throw new NotSupportedException();
        public Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request) => throw new NotSupportedException();
    }

    private sealed class FakeRemote : InventoryOnlyRemote, IRemoteGemOperationService
    {
        public readonly List<string> Calls = new();
        public GemOperationResult Imbue;
        public BackendError ImbueError;
        public ImbueGemRequest LastImbue;
        public TaskCompletionSource<bool> Gate;
        public bool Throw;

        public Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request) => throw new NotSupportedException();
        public Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request) => throw new NotSupportedException();
        public Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request) => throw new NotSupportedException();

        public async Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(ImbueGemRequest request)
        {
            LastImbue = request;
            Calls.Add("imbue");
            if (Throw) throw new InvalidOperationException("transport failure");
            if (Gate != null) await Gate.Task;
            return string.IsNullOrEmpty(ImbueError.error) ? (true, Imbue, default) : (false, default, ImbueError);
        }
    }
}
#endif

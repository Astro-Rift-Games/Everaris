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
/// TASK-347 S1, S5, S6, S7: the Town coordinator applies a confirmed fusion, extraction or removal as one authoritative
/// snapshot, never applies a local preview, and the remote service reaches the three new endpoints behind the install gates.
/// </summary>
public sealed class GemOperationCoordinatorTests
{
    private const string WeaponId = "0123456789abcdef01234567";
    private const string GemA = "1123456789abcdef01234567";
    private const string GemB = "2123456789abcdef01234567";
    private const string GemC = "3123456789abcdef01234567";
    private const string GemD = "4123456789abcdef01234567";
    private const string GemE = "5123456789abcdef01234567";
    private const string NewGem = "6123456789abcdef01234567";
    private const string Fragment = "GEM_FORTITUDE_FRAGMENT";
    private const string Shard = "GEM_FORTITUDE_SHARD";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");

    private LootDefinitionCatalog _catalog;
    private InMemoryLocalProfileRepository _repository;
    private LocalProfileStore _store;
    private GameObject _owner;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        _owner = new GameObject("GemOperationCoordinatorTest");
        UseSnapshot(WeaponWithGems(), default);
    }

    /// <summary>Schema 4, revision 9, 100 Gold, three Fragments in the Inventory; the given Stash and prepared equipment.</summary>
    private void UseSnapshot(InventoryItemData[] stash, PreparedEquipmentData prepared)
    {
        _repository = new InMemoryLocalProfileRepository();
        Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
        var snapshot = _repository.Snapshot.Clone();
        snapshot.RequiresEquipmentHydration = true;
        var data = new InventoryData
        {
            inventorySchemaVersion = 4, revision = 9, currency = 100, loadout = ThreeFragments(), stash = stash, preparedEquipment = prepared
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

    private static string Socketed(string id) => "{\"instanceId\":\"" + id + "\",\"lootId\":\"" + Fragment + "\",\"origin\":\"town\"}";

    private static string WeaponEntry(string gems) =>
        "{\"slot\":9,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
        "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[" + gems + "]}}}";

    private static InventoryItemData[] Items(params string[] entries) =>
        JsonConvert.DeserializeObject<InventoryItemData[]>("[" + string.Join(",", entries) + "]");

    private static InventoryItemData[] ThreeFragments() =>
        Items(GemEntry(3, Fragment, GemA), GemEntry(4, Fragment, GemB), GemEntry(5, Fragment, GemC));

    /// <summary>The prepared-equipment wire shape of the upgrade response: <c>{ lootId, instance }</c> per equipped slot, null otherwise.</summary>
    private static PreparedEquipmentData Equipped(string gems) => JsonConvert.DeserializeObject<PreparedEquipmentData>(
        "{\"weaponSlot1\":{\"lootId\":\"rapier\",\"instance\":{\"instanceId\":\"" + WeaponId +
        "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[" + gems + "]}}},\"weaponSlot2\":null,\"helmet\":null," +
        "\"armor\":null,\"gloves\":null,\"boots\":null}");

    private static PreparedEquipmentData NothingEquipped() => JsonConvert.DeserializeObject<PreparedEquipmentData>(
        "{\"weaponSlot1\":null,\"weaponSlot2\":null,\"helmet\":null,\"armor\":null,\"gloves\":null,\"boots\":null}");

    private static InventoryItemData[] WeaponWithGems() => Items(WeaponEntry(Socketed(GemD) + "," + Socketed(GemE)));
    private static InventoryItemData[] WeaponWithoutGems() => Items(WeaponEntry("null,null"));
    private static InventoryItemData[] FusedShard() => Items(GemEntry(3, Shard, NewGem));

    private static InventoryItemData[] AllFiveGemsInLoadout() => Items(
        GemEntry(3, Fragment, GemA), GemEntry(4, Fragment, GemB), GemEntry(5, Fragment, GemC),
        GemEntry(6, Fragment, GemD), GemEntry(7, Fragment, GemE));

    private static FuseGemsRequest FuseRequest(int revision = 9) => new FuseGemsRequest
    {
        transactionId = "1767225600000_0123456789abcdef0123456789abcdef", expectedRevision = revision,
        gems = new[]
        {
            new FuseGemsRequest.Gem { list = InventoryList.Loadout, slot = 3, lootId = Fragment, instanceId = GemA },
            new FuseGemsRequest.Gem { list = InventoryList.Loadout, slot = 4, lootId = Fragment, instanceId = GemB },
            new FuseGemsRequest.Gem { list = InventoryList.Loadout, slot = 5, lootId = Fragment, instanceId = GemC }
        }
    };

    private static GemPieceOperationRequest EquippedRequest() => new GemPieceOperationRequest
    {
        transactionId = "1767225600002_0123456789abcdef0123456789abcdef", expectedRevision = 9,
        equipped = true, equipmentSlot = EquipmentSlot.WeaponSetAMainHand, instanceId = WeaponId
    };

    private static GemPieceOperationRequest PieceRequest(int revision = 9) => new GemPieceOperationRequest
    {
        transactionId = "1767225600001_0123456789abcdef0123456789abcdef", expectedRevision = revision,
        pieceList = InventoryList.Stash, pieceSlot = 9, instanceId = WeaponId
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
        Assert.That(_store.GetCurrency(), Is.EqualTo(100));
        Assert.That(_store.GetLoadout().Select(item => item.GemInstance.InstanceId), Is.EqualTo(new[] { GemA, GemB, GemC }));
        Assert.That(_store.GetStash().Single().Instance.InstanceId, Is.EqualTo(WeaponId));
    }

    // ---- fusion ------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Fusion_AppliesTheAuthoritativeListsRevisionAndChargedGold()
    {
        var remote = new FakeRemote
        { Fuse = new GemOperationResult { stash = WeaponWithGems(), loadout = FusedShard(), revision = 10, goldSpent = 50, currency = 50 } };

        var outcome = await Coordinator(remote).FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "fuse" }));
        Assert.That(remote.LastFuse.gems.Select(gem => gem.instanceId), Is.EqualTo(new[] { GemA, GemB, GemC }));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.GetCurrency(), Is.EqualTo(50));
        var fused = _store.GetLoadout().Single();
        Assert.That(fused.GemInstance.InstanceId, Is.EqualTo(NewGem));
        Assert.That(fused.GemInstance.Origin, Is.EqualTo(GemOrigin.Town));
        Assert.That(_store.GetStash().Single().Instance.InstanceId, Is.EqualTo(WeaponId));
    }

    [Test]
    public async Task Fusion_AppliesTheServerBalance_NotLocalArithmetic()
    {
        var remote = new FakeRemote
        { Fuse = new GemOperationResult { stash = WeaponWithGems(), loadout = FusedShard(), revision = 10, goldSpent = 50, currency = 37 } };

        var outcome = await Coordinator(remote).FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(_store.GetCurrency(), Is.EqualTo(37));
    }

    [Test]
    public async Task Fusion_ConsumesTheInputsAndGoldOnlyThroughTheConfirmedSnapshot()
    {
        var remote = new FakeRemote { FuseError = new BackendError { error = BackendErrorUtility.GemFusionMismatch, message = "mismatch" } };

        var outcome = await Coordinator(remote).FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo(BackendErrorUtility.GemFusionMismatch));
        AssertStateUntouched();
    }

    [Test]
    public async Task Fusion_WithAStaleRevision_IsRejectedWithoutReachingTheBackend()
    {
        var remote = new FakeRemote();

        var outcome = await Coordinator(remote).FuseGemsAsync(FuseRequest(revision: 8), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("REVISION_CONFLICT"));
        Assert.That(remote.Calls, Is.Empty);
        AssertStateUntouched();
    }

    [Test]
    public async Task Fusion_AResponseBalanceAboveTheLocalOne_AppliesNothing()
    {
        // A fusion only charges Gold: a higher balance than the local one cannot come from it.
        var remote = new FakeRemote
        { Fuse = new GemOperationResult { stash = WeaponWithGems(), loadout = FusedShard(), revision = 10, goldSpent = 50, currency = 101 } };

        var outcome = await Coordinator(remote).FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        AssertStateUntouched();
    }

    [Test]
    public async Task Fusion_ARevisionThatDoesNotAdvance_AppliesNothing()
    {
        var remote = new FakeRemote
        { Fuse = new GemOperationResult { stash = WeaponWithGems(), loadout = FusedShard(), revision = 9, goldSpent = 50, currency = 50 } };

        var outcome = await Coordinator(remote).FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        AssertStateUntouched();
    }

    [Test]
    public async Task Fusion_RepeatedWithTheSameRequest_IsNeverAppliedTwice()
    {
        var remote = new FakeRemote
        { Fuse = new GemOperationResult { stash = WeaponWithGems(), loadout = FusedShard(), revision = 10, goldSpent = 50, currency = 50, alreadySecured = true } };
        var coordinator = Coordinator(remote);
        var request = FuseRequest();

        var first = await coordinator.FuseGemsAsync(request, _store);
        var second = await coordinator.FuseGemsAsync(request, _store);

        Assert.That(first.IsSuccess, Is.True, first.RemoteErrorCode);
        Assert.That(second.IsSuccess, Is.False);
        Assert.That(second.RemoteErrorCode, Is.EqualTo("REVISION_CONFLICT"));
        Assert.That(remote.Calls, Is.EqualTo(new[] { "fuse" }), "The stale repeat never reaches the backend.");
        Assert.That(_store.GetCurrency(), Is.EqualTo(50), "Gold is debited once.");
        Assert.That(_store.GetLoadout().Single().GemInstance.InstanceId, Is.EqualTo(NewGem));
    }

    // ---- extraction --------------------------------------------------------------------------------------------------

    [Test]
    public async Task Extraction_AppliesTheRecoveredGemsAndRemovesThePiece()
    {
        var remote = new FakeRemote
        {
            Extract = new GemOperationResult
            {
                stash = Items(), loadout = AllFiveGemsInLoadout(), revision = 10, destroyedInstanceId = WeaponId,
                extractedGems = new[]
                {
                    new GemOperationResult.ExtractedGem { slot = 6, lootId = Fragment, instanceId = GemD },
                    new GemOperationResult.ExtractedGem { slot = 7, lootId = Fragment, instanceId = GemE }
                }
            }
        };

        var outcome = await Coordinator(remote).ExtractGemsAsync(PieceRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "extract" }));
        Assert.That(remote.LastPiece.instanceId, Is.EqualTo(WeaponId));
        Assert.That(_store.GetStash(), Is.Empty);
        Assert.That(_store.GetLoadout().Select(item => item.GemInstance.InstanceId),
            Is.EqualTo(new[] { GemA, GemB, GemC, GemD, GemE }));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100), "Extraction is free.");
    }

    [Test]
    public async Task Extraction_RejectedForCapacity_ChangesNothing()
    {
        var remote = new FakeRemote { ExtractError = new BackendError { error = "INVENTORY_FULL" } };

        var outcome = await Coordinator(remote).ExtractGemsAsync(PieceRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("INVENTORY_FULL"));
        AssertStateUntouched();
    }

    [Test]
    public async Task Extraction_WithAStaleRevision_IsRejectedWithoutReachingTheBackend()
    {
        var remote = new FakeRemote();

        var outcome = await Coordinator(remote).ExtractGemsAsync(PieceRequest(revision: 10), _store);

        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("REVISION_CONFLICT"));
        Assert.That(remote.Calls, Is.Empty);
        AssertStateUntouched();
    }

    [Test]
    public async Task Extraction_OfAnEquippedPiece_EmptiesItsEquipmentSlotFromTheResponse()
    {
        UseSnapshot(Items(), Equipped(Socketed(GemD) + "," + Socketed(GemE)));
        Assert.That(_store.GetPreparedEquipment().Get(EquipmentSlot.WeaponSetAMainHand).IsValid, Is.True);
        var remote = new FakeRemote
        {
            Extract = new GemOperationResult
            {
                stash = Items(), loadout = AllFiveGemsInLoadout(), revision = 10, destroyedInstanceId = WeaponId,
                preparedEquipment = NothingEquipped(),
                extractedGems = new[]
                {
                    new GemOperationResult.ExtractedGem { slot = 6, lootId = Fragment, instanceId = GemD },
                    new GemOperationResult.ExtractedGem { slot = 7, lootId = Fragment, instanceId = GemE }
                }
            }
        };

        var outcome = await Coordinator(remote).ExtractGemsAsync(EquippedRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.LastPiece.equipped, Is.True);
        Assert.That(_store.GetPreparedEquipment().Get(EquipmentSlot.WeaponSetAMainHand).IsValid, Is.False);
        Assert.That(_store.GetLoadout().Select(item => item.GemInstance.InstanceId),
            Is.EqualTo(new[] { GemA, GemB, GemC, GemD, GemE }));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100), "Extraction is free.");
    }

    [Test]
    public async Task Removal_OfAnEquippedPiece_KeepsItEquippedWithEmptySockets()
    {
        UseSnapshot(Items(), Equipped(Socketed(GemD) + "," + Socketed(GemE)));
        var remote = new FakeRemote
        {
            Remove = new GemOperationResult
            { stash = Items(), loadout = ThreeFragments(), revision = 10, destroyedGemCount = 2, preparedEquipment = Equipped("null,null") }
        };

        var outcome = await Coordinator(remote).RemoveGemsAsync(EquippedRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        var equipped = _store.GetPreparedEquipment();
        Assert.That(equipped.Get(EquipmentSlot.WeaponSetAMainHand).Value, Is.EqualTo("rapier"));
        Assert.That(equipped.GetInstance(EquipmentSlot.WeaponSetAMainHand).InstanceId, Is.EqualTo(WeaponId));
        Assert.That(equipped.GetInstance(EquipmentSlot.WeaponSetAMainHand).Modifiers.Value.TryGetGemSocket(0, out var socket), Is.True);
        Assert.That(socket.IsOccupied, Is.False);
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100), "Removal is free.");
    }

    [Test]
    public async Task EquippedOperation_ARejection_LeavesTheEquipmentUntouched()
    {
        UseSnapshot(Items(), Equipped(Socketed(GemD) + "," + Socketed(GemE)));
        var remote = new FakeRemote { ExtractError = new BackendError { error = "INVENTORY_FULL" } };

        var outcome = await Coordinator(remote).ExtractGemsAsync(EquippedRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(_store.GetPreparedEquipment().Get(EquipmentSlot.WeaponSetAMainHand).IsValid, Is.True);
        Assert.That(_store.RemoteRevision, Is.EqualTo(9));
    }

    // ---- removal -----------------------------------------------------------------------------------------------------

    [Test]
    public async Task Removal_KeepsThePieceInPlaceWithEmptySockets()
    {
        var remote = new FakeRemote
        { Remove = new GemOperationResult { stash = WeaponWithoutGems(), loadout = ThreeFragments(), revision = 10, destroyedGemCount = 2 } };

        var outcome = await Coordinator(remote).RemoveGemsAsync(PieceRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "remove" }));
        var piece = _store.GetStash().Single();
        Assert.That(piece.Instance.InstanceId, Is.EqualTo(WeaponId));
        Assert.That(piece.Slot, Is.EqualTo(9));
        Assert.That(piece.Instance.Modifiers.Value.TryGetGemSocket(0, out var socket), Is.True);
        Assert.That(socket.IsOccupied, Is.False);
        Assert.That(_store.GetLoadout(), Has.Count.EqualTo(3));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100), "Removal is free.");
    }

    [Test]
    public async Task Removal_RejectedAsWrongMerchantByAnOlderBackend_ChangesNothing()
    {
        // TASK-366: the current backend serves magic weapons at the Blacksmith; a backend older than that still sends this code.
        var remote = new FakeRemote { RemoveError = new BackendError { error = BackendErrorUtility.GemRemoveWrongMerchant } };

        var outcome = await Coordinator(remote).RemoveGemsAsync(PieceRequest(), _store);

        Assert.That(outcome.IsSuccess, Is.False);
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo(BackendErrorUtility.GemRemoveWrongMerchant));
        AssertStateUntouched();
    }

    // ---- shared failure handling -------------------------------------------------------------------------------------

    [TestCase(BackendErrorUtility.GemFusionInvalidInput)]
    [TestCase(BackendErrorUtility.GemFusionMaxSize)]
    [TestCase(BackendErrorUtility.NoGemsInstalled)]
    [TestCase("INSUFFICIENT_FUNDS")]
    [TestCase("INVENTORY_FULL")]
    public async Task ARejectionThatProvesNothingWasApplied_DoesNotReconcile(string code)
    {
        var reconciliation = new RecordingReconciliation(true);
        var remote = new FakeRemote
        { FuseError = new BackendError { error = code }, ExtractError = new BackendError { error = code } };
        var coordinator = Coordinator(remote, reconciliation);

        var fusion = await coordinator.FuseGemsAsync(FuseRequest(), _store);
        var extraction = await coordinator.ExtractGemsAsync(PieceRequest(), _store);

        Assert.That(fusion.Status, Is.EqualTo(StashTransferStatus.RemoteFailed));
        Assert.That(extraction.Status, Is.EqualTo(StashTransferStatus.RemoteFailed));
        Assert.That(reconciliation.Calls, Is.EqualTo(0));
    }

    [TestCase("REVISION_CONFLICT")]
    [TestCase("NETWORK_ERROR")]
    [TestCase("TIMEOUT")]
    public async Task AFailureThatMayFollowACommit_ReconcilesInsteadOfRetrying(string code)
    {
        var reconciliation = new RecordingReconciliation(true);
        var remote = new FakeRemote { FuseError = new BackendError { error = code } };

        var outcome = await Coordinator(remote, reconciliation).FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.Status, Is.EqualTo(StashTransferStatus.RemoteFailed));
        Assert.That(outcome.RemoteErrorCode, Is.EqualTo(code));
        Assert.That(reconciliation.Calls, Is.EqualTo(1));
        Assert.That(remote.Calls, Is.EqualTo(new[] { "fuse" }), "A gem operation is never retried by the coordinator.");
    }

    [Test]
    public async Task AnExceptionFromTheRemote_ReconcilesAndReportsAnUnknownResult()
    {
        var reconciliation = new RecordingReconciliation(true);
        var remote = new FakeRemote { Throw = true };

        var outcome = await Coordinator(remote, reconciliation).RemoveGemsAsync(PieceRequest(), _store);

        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("REMOTE_RESULT_UNKNOWN"));
        Assert.That(reconciliation.Calls, Is.EqualTo(1));
        AssertStateUntouched();
    }

    [Test]
    public async Task APendingRaidReservation_BlocksTheOperationBeforeTheBackend()
    {
        var snapshot = _repository.Snapshot.Clone();
        snapshot.PendingReservation = new PendingLoadoutReservation("reserved", Array.Empty<StashItem>());
        Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
        var remote = new FakeRemote();

        var outcome = await Coordinator(remote).FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.RemoteErrorCode, Is.EqualTo("RESERVATION_PENDING"));
        Assert.That(remote.Calls, Is.Empty);
    }

    [Test]
    public async Task APendingFlagCoversTheWholeOperation_AndRaisesItsEvent()
    {
        var remote = new FakeRemote
        {
            Gate = new TaskCompletionSource<bool>(),
            Remove = new GemOperationResult { stash = WeaponWithoutGems(), loadout = ThreeFragments(), revision = 10 }
        };
        var coordinator = Coordinator(remote);
        int changes = 0;
        coordinator.GemOperationPendingChanged += () => changes++;
        Assert.That(coordinator.HasGemOperationPending, Is.False);

        Task<StashTransferOutcome> running = coordinator.RemoveGemsAsync(PieceRequest(), _store);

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

        var outcome = await coordinator.FuseGemsAsync(FuseRequest(), _store);

        Assert.That(outcome.Status, Is.EqualTo(StashTransferStatus.Unavailable));
        AssertStateUntouched();
    }

    // ---- real HTTP service: same gates as install, three new endpoints -------------------------------------------------

    [Test]
    public async Task RemoteService_PostsEachOperationToItsEndpointWithTheExactBody()
    {
        using var server = new LoopbackBackendServer(request => LoopbackBackendServer.Reply.Ok(
            "{\"stash\":[],\"loadout\":[],\"revision\":10,\"goldSpent\":50,\"destroyedGemCount\":2}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store);

        var fused = await fixture.Service.FuseGemsAsync(FuseRequest());
        var extracted = await fixture.Service.ExtractGemsAsync(PieceRequest());
        var removed = await fixture.Service.RemoveGemsAsync(PieceRequest());

        Assert.That(fused.success && extracted.success && removed.success, Is.True);
        Assert.That(fused.data.goldSpent, Is.EqualTo(50));
        Assert.That(removed.data.destroyedGemCount, Is.EqualTo(2));
        Assert.That(server.Requests.Select(request => (request.Method, request.Path)), Is.EqualTo(new[]
        {
            ("POST", "/character/me/inventory/gems/fuse"),
            ("POST", "/character/me/inventory/gems/extract"),
            ("POST", "/character/me/inventory/gems/remove")
        }));
        var fuseBody = JObject.Parse(server.Requests[0].Body);
        Assert.That(fuseBody["gems"], Has.Count.EqualTo(3));
        Assert.That(fuseBody.Value<string>("transactionId"), Is.EqualTo(FuseRequest().transactionId));
        Assert.That(JObject.Parse(server.Requests[1].Body).Value<string>("pieceList"), Is.EqualTo("stash"));

        await fixture.Service.RemoveGemsAsync(EquippedRequest());
        var equippedBody = JObject.Parse(server.Requests[3].Body);
        Assert.That(equippedBody.Value<string>("pieceList"), Is.EqualTo("equipment"));
        Assert.That(equippedBody.Value<string>("equipmentSlot"), Is.EqualTo("weaponSlot1"));
        Assert.That(equippedBody["pieceSlot"], Is.Null);
    }

    [Test]
    public async Task RemoteService_WithoutAHydratedInstanceStore_ReportsMigrationRequiredWithoutSending()
    {
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Ok("{\"revision\":10}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, null);

        Assert.That((await fixture.Service.FuseGemsAsync(FuseRequest())).error.error, Is.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That((await fixture.Service.ExtractGemsAsync(PieceRequest())).error.error, Is.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That((await fixture.Service.RemoveGemsAsync(PieceRequest())).error.error, Is.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That(server.Requests, Is.Empty);
    }

    [Test]
    public async Task RemoteService_ASessionRejection_IsReturnedAsTheBackendCode()
    {
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Rejected(409, BackendErrorUtility.NoGemsInstalled));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store);

        var result = await fixture.Service.ExtractGemsAsync(PieceRequest());

        Assert.That(result.success, Is.False);
        Assert.That(result.error.error, Is.EqualTo(BackendErrorUtility.NoGemsInstalled));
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

    private sealed class FakeRemote : InventoryOnlyRemote, IRemoteGemOperationService
    {
        public readonly List<string> Calls = new();
        public GemOperationResult Fuse, Extract, Remove;
        public BackendError FuseError, ExtractError, RemoveError;
        public FuseGemsRequest LastFuse;
        public GemPieceOperationRequest LastPiece;
        public TaskCompletionSource<bool> Gate;
        public bool Throw;

        public Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request)
        { LastFuse = request; return Run("fuse", Fuse, FuseError); }

        public Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request)
        { LastPiece = request; return Run("extract", Extract, ExtractError); }

        public Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request)
        { LastPiece = request; return Run("remove", Remove, RemoveError); }

        public Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(ImbueGemRequest request) =>
            throw new NotSupportedException("These tests never imbue.");

        private async Task<(bool success, GemOperationResult data, BackendError error)> Run(string call, GemOperationResult data, BackendError error)
        {
            Calls.Add(call);
            if (Throw) throw new InvalidOperationException("transport failure");
            if (Gate != null) await Gate.Task;
            return string.IsNullOrEmpty(error.error) ? (true, data, default) : (false, default, error);
        }
    }
}
#endif

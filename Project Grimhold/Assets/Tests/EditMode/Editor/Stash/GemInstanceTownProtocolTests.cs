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
/// TASK-343 T6b (S2, S5): Town runs on a v4 snapshot. Every operation that was gated on schema 3 accepts 4, results keep
/// the snapshot's schema, v3 keeps working, and local removal never crosses gem instances. Install by instance is T6c.
/// </summary>
public sealed class GemInstanceTownProtocolTests
{
    private const string WeaponId = "0123456789abcdef01234567";
    private const string GemA = "1123456789abcdef01234567";
    private const string GemB = "2123456789abcdef01234567";
    private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");

    private LootDefinitionCatalog _catalog;
    private InMemoryLocalProfileRepository _repository;
    private LocalProfileStore _store;
    private GameObject _owner;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        _owner = new GameObject("GemTownProtocolTest");
        UseSnapshot(4);
    }

    [TearDown]
    public void TearDown() => UnityEngine.Object.DestroyImmediate(_owner);

    private static string GemEntry(int slot, string id) =>
        "{\"slot\":" + slot + ",\"lootId\":\"" + Fortitude + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + id + "\",\"origin\":\"town\"}}";

    private static string SocketedGem(string id) =>
        "{\"instanceId\":\"" + id + "\",\"lootId\":\"" + Fortitude + "\",\"origin\":\"town\"}";

    private static string WeaponEntry(int slot, string gems) =>
        "{\"slot\":" + slot + ",\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
        "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[" + gems + "]}}}";

    private static InventoryItemData[] Items(params string[] entries) =>
        JsonConvert.DeserializeObject<InventoryItemData[]>("[" + string.Join(",", entries) + "]");

    private static InventoryItemData[] BothGems() => Items(GemEntry(3, GemA), GemEntry(5, GemB));
    private static InventoryItemData[] EmptyWeapon() => Items(WeaponEntry(9, "null,null"));
    private static InventoryItemData[] WeaponWithGemA() => Items(WeaponEntry(9, SocketedGem(GemA) + ",null"));
    private static InventoryItemData[] OnlyGemB() => Items(GemEntry(5, GemB));

    /// <summary>Loadout: two same-lootId gems (slots 3, 5). Stash: a weapon with two empty sockets (slot 9). Revision 9.</summary>
    private void UseSnapshot(int schema)
    {
        _repository = new InMemoryLocalProfileRepository();
        Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
        var snapshot = _repository.Snapshot.Clone();
        snapshot.RequiresEquipmentHydration = true;
        var data = new InventoryData { inventorySchemaVersion = schema, revision = 9, currency = 100, loadout = BothGems(), stash = EmptyWeapon() };
        if (schema < 4) data.loadout = JsonConvert.DeserializeObject<InventoryItemData[]>(
            "[{\"slot\":3,\"lootId\":\"RES_WITHERED_BONE\",\"amount\":2}]");
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, _catalog, null), Is.True);
        Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
        _store = new LocalProfileStore(_repository, Profile, _catalog);
    }

    private void AssertLoadoutGems(params (int slot, string id)[] expected) =>
        Assert.That(_store.GetLoadout().Select(i => (i.Slot, i.GemInstance.InstanceId)), Is.EqualTo(expected));

    // ---- protocol header -------------------------------------------------------------------------------------------

    [Test]
    public void EveryRequestFactory_SendsInventoryProtocolFive()
    {
        Assert.That(InventoryProtocol.Version, Is.EqualTo("5"));
        using var get = InventoryProtocol.Get("http://localhost/inventory");
        Assert.That(get.GetRequestHeader(InventoryProtocol.Header), Is.EqualTo("5"));
    }

    // ---- store: authoritative snapshots keep schema 4 ---------------------------------------------------------------

    [Test]
    public void V4_ConfirmedGemInstall_IsApplied_AndKeepsSchemaFour()
    {
        var result = new MoveItemResult { stash = WeaponWithGemA(), loadout = OnlyGemB(), revision = 10 };
        Assert.That(_store.ApplyConfirmedGemInstall(result, 9), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        AssertLoadoutGems((5, GemB));
        _store.GetStash().Single().Instance.Modifiers.Value.TryGetGemSocket(0, out var socket);
        Assert.That(socket.Instance.InstanceId, Is.EqualTo(GemA));
    }

    [Test]
    public void V4_ConfirmedUpgrade_IsApplied_AndKeepsSchemaFour()
    {
        var result = new UpgradeItemResult { currency = 50, stash = EmptyWeapon(), loadout = BothGems(), revision = 10 };
        Assert.That(_store.ApplyConfirmedUpgrade(result, 9), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(_store.GetCurrency(), Is.EqualTo(50));
        AssertLoadoutGems((3, GemA), (5, GemB));
    }

    [Test]
    public void V4_ConfirmedTransferAll_IsApplied_AndKeepsSchemaFour()
    {
        var result = new TransferAllResult
        {
            stash = Items(), loadout = Items(GemEntry(3, GemA), GemEntry(5, GemB), WeaponEntry(9, "null,null")), revision = 10
        };
        Assert.That(_store.ApplyConfirmedTransferAll(result), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(_store.GetStash(), Is.Empty);
        Assert.That(_store.GetLoadout(), Has.Count.EqualTo(3));
    }

    [Test]
    public void V4_BuybackAcknowledgement_HydratesSnapshotAndReceipt_KeepingSchemaFour()
    {
        var response = new ShopTransactionResult { currency = 120, revision = 10, loadout = BothGems(), stash = EmptyWeapon() };
        var id = new ShopTransactionId(2000, Guid.NewGuid());
        Assert.That(_store.ApplyBuybackAcknowledgement(Profile, id, response), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(_store.GetCurrency(), Is.EqualTo(120));
        AssertLoadoutGems((3, GemA), (5, GemB));
        Assert.That(_store.IsTradeApplied(Profile, id), Is.True);
    }

    [Test]
    public void V3_ConfirmedUpgrade_StillAppliedAndKeepsSchemaThree()
    {
        UseSnapshot(3);
        var result = new UpgradeItemResult { currency = 50, stash = EmptyWeapon(), loadout = Items("{\"slot\":3,\"lootId\":\"RES_WITHERED_BONE\",\"amount\":2}"), revision = 10 };
        Assert.That(_store.ApplyConfirmedUpgrade(result, 9), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(3));
    }

    // ---- local mutations never cross gem instances ------------------------------------------------------------------

    [Test]
    public void TryRemove_OfOneUnit_RemovesExactlyTheLowestSlotInstance_AndKeepsTheOtherIntact()
    {
        var items = new List<StashItem>(_store.GetLoadout());
        Assert.That(ProfileInventoryRules.TryRemove(items, new LootId(Fortitude), 1), Is.True);
        Assert.That(items.Select(i => (i.Slot, i.GemInstance.InstanceId)), Is.EqualTo(new[] { (5, GemB) }));
        Assert.That(items.Single().GemInstance.Origin, Is.EqualTo(GemOrigin.Town));
    }

    [Test]
    public void LocalSale_OfOneOfTwoSameLootGems_RemovesExactlyThatInstance()
    {
        var ticket = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            Array.Empty<MerchantPricedTradeLine>(), new[] { new MerchantPricedTradeLine(new LootId(Fortitude), 1, 15) });
        Assert.That(_store.TryCommitTrade(Profile, ticket), Is.EqualTo(StashOperationResult.Success));
        AssertLoadoutGems((5, GemB));
        Assert.That(_store.GetCurrency(), Is.EqualTo(115));
    }

    [Test]
    public void LocalSale_OfTwoGemsInOneLine_IsRejectedWithoutTouchingEitherInstance()
    {
        var ticket = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            Array.Empty<MerchantPricedTradeLine>(), new[] { new MerchantPricedTradeLine(new LootId(Fortitude), 2, 15) });
        Assert.That(_store.EvaluateTrade(Profile, ticket), Is.EqualTo(StashOperationResult.InvalidInventory));
        AssertLoadoutGems((3, GemA), (5, GemB));
    }

    [Test]
    public void V4_LocalPlanning_NeverMintsGemUnitsFromPurchaseOrBuyback()
    {
        var gem = new LootId(Fortitude);
        var purchase = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(gem, 1, 50) }, Array.Empty<MerchantPricedTradeLine>());
        Assert.That(_store.EvaluateTrade(Profile, purchase), Is.EqualTo(StashOperationResult.InvalidInventory));
        Assert.That(_store.EvaluateBuyback(Profile, new ShopTransactionId(1001, Guid.NewGuid()), gem, 1, 15),
            Is.EqualTo(StashOperationResult.InvalidInventory));
        AssertLoadoutGems((3, GemA), (5, GemB));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100));
    }

    // ---- shop service ----------------------------------------------------------------------------------------------

    [Test]
    public async Task V4_SaleOfOneGem_SendsItsSlot_AndAppliesTheAcknowledgedSnapshot()
    {
        ShopTradeRequest sent = default;
        var service = _owner.AddComponent<RemoteShopTransactionService>();
        service.Initialize(_store, request =>
        {
            sent = request;
            return Task.FromResult((true, new ShopTransactionResult
            { currency = 115, revision = 10, loadout = OnlyGemB(), stash = EmptyWeapon() }, new BackendError()));
        }, () => Task.FromResult(true));
        var ticket = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            Array.Empty<MerchantPricedTradeLine>(), new[] { new MerchantPricedTradeLine(new LootId(Fortitude), 1, 15) });

        Assert.That(await service.ExecuteTradeAsync(Profile, ticket), Is.EqualTo(StashOperationResult.Success));

        Assert.That(sent.sales.Select(s => (s.lootId, s.amount, s.sourceSlot)), Is.EqualTo(new[] { (Fortitude, 1, 3) }));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        AssertLoadoutGems((5, GemB));
        Assert.That(_store.GetCurrency(), Is.EqualTo(115));
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.IsTradeApplied(Profile, ticket.TransactionId), Is.True);
    }

    // ---- coordinator -----------------------------------------------------------------------------------------------

    private StashTransferCoordinator Coordinator(FakeRemote remote)
    {
        var stash = _owner.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
        var loadout = _owner.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
        return new StashTransferCoordinator(Profile, stash, loadout, remote, null);
    }

    [Test]
    public async Task V4_Coordinator_InstallsGemRemoteFirst_AndKeepsSchemaFour()
    {
        var remote = new FakeRemote { Install = new MoveItemResult { stash = WeaponWithGemA(), loadout = OnlyGemB(), revision = 10 } };
        var request = new InstallGemRequest { expectedRevision = 9, gemLootId = Fortitude };
        var outcome = await Coordinator(remote).InstallGemAsync(request, _store);
        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "install" }));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        AssertLoadoutGems((5, GemB));
    }

    [Test]
    public async Task V4_Coordinator_UpgradesRemoteFirst_AndKeepsSchemaFour()
    {
        var remote = new FakeRemote { Upgrade = new UpgradeItemResult { currency = 50, stash = EmptyWeapon(), loadout = BothGems(), revision = 10 } };
        var outcome = await Coordinator(remote).UpgradeItemAsync(new UpgradeItemRequest { expectedRevision = 9 }, _store);
        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "upgrade" }));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
    }

    [Test]
    public async Task V4_Coordinator_TakeAll_IsAppliedAsOneSnapshot()
    {
        var remote = new FakeRemote
        {
            Bulk = new TransferAllResult
            { stash = Items(), loadout = Items(GemEntry(3, GemA), GemEntry(5, GemB), WeaponEntry(9, "null,null")), revision = 10,
                results = new[] { new TransferAllStackResult { slot = 9, lootId = "rapier", amount = 1, moved = true } } }
        };
        var outcome = await Coordinator(remote).TakeAllAsync();
        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "bulk" }));
        Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(_store.GetStash(), Is.Empty);
    }

    [Test]
    public async Task V4_Coordinator_SortsSlots_RemoteFirst()
    {
        var remote = new FakeRemote();
        var outcome = await Coordinator(remote).SortAsync(InventoryList.Loadout, _catalog);
        Assert.That(outcome.IsSuccess, Is.True, outcome.RemoteErrorCode);
        Assert.That(remote.Calls, Is.EqualTo(new[] { "order" }));
        AssertLoadoutGems((0, GemA), (1, GemB));
    }

    private sealed class FakeRemote : IRemoteInventoryService, ISlotRemoteInventoryService, IRemoteBulkTransferService,
        IRemoteGemInstallService, IRemoteUpgradeService
    {
        public readonly List<string> Calls = new();
        public MoveItemResult Install;
        public UpgradeItemResult Upgrade;
        public TransferAllResult Bulk;

        public Task<(bool success, MoveItemResult data, BackendError error)> InstallGemAsync(InstallGemRequest request)
        { Calls.Add("install"); return Task.FromResult((true, Install, default(BackendError))); }
        public Task<(bool success, UpgradeItemResult data, BackendError error)> UpgradeItemAsync(UpgradeItemRequest request)
        { Calls.Add("upgrade"); return Task.FromResult((true, Upgrade, default(BackendError))); }
        public Task<(bool success, TransferAllResult data, BackendError error)> TransferAllAsync(bool fromStash)
        { Calls.Add("bulk"); return Task.FromResult((true, Bulk, default(BackendError))); }
        public Task<(bool success, BackendError error)> SplitSlotAsync(InventoryList list, int sourceSlot, int amount, int destinationSlot, LootId id) => Ok("split");
        public Task<(bool success, BackendError error)> OrderSlotsAsync(InventoryList list, IReadOnlyList<int> slots) => Ok("order");
        public Task<(bool success, BackendError error)> TransferAsync(int slot, LootId id, int amount, bool fromStash) => Ok("transfer");
        public Task<(bool success, BackendError error)> MoveSlotsAsync(InventoryList from, int fromSlot, InventoryList to, int toSlot, LootId id) => Ok("move");
        public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> lootIds) => Ok("order");
        public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId lootId, int amount) => Ok("toLoadout");
        public Task<(bool success, BackendError error)> MoveToStashAsync(LootId lootId, int amount) => Ok("toStash");
        public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => Ok("equipment");
        private Task<(bool success, BackendError error)> Ok(string call) { Calls.Add(call); return Task.FromResult((true, default(BackendError))); }
    }

    // ---- real HTTP service: the gates admit v4 and the prepared-equipment body carries instances -------------------------

    [Test]
    public async Task V4_RemoteService_ReachesTheBackend_ForEveryFormerlyGatedOperation()
    {
        using var server = new LoopbackBackendServer(request => LoopbackBackendServer.Reply.Ok(
            request.Path.EndsWith("/equipment") || request.Path.EndsWith("/prepared-equipment") ? "{\"revision\":10}"
                : "{\"stash\":[],\"loadout\":[],\"results\":[],\"revision\":10}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store);
        var service = fixture.Service;

        Assert.That((await service.TransferAllAsync(true)).error.error, Is.Not.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That((await service.InstallGemAsync(new InstallGemRequest { instanceId = WeaponId, expectedRevision = 9 })).error.error, Is.Not.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That((await service.UpgradeItemAsync(new UpgradeItemRequest { instanceId = WeaponId, expectedRevision = 9 })).error.error, Is.Not.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That((await ((ISlotRemoteInventoryService)service).OrderSlotsAsync(InventoryList.Loadout, new[] { 5, 3 })).error.error,
            Is.Not.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That(server.Requests, Has.Count.EqualTo(4), "Every operation reached the wire instead of the schema gate.");
    }

    [Test]
    public async Task V4_PreparedEquipment_SendsInstanceIntent_LikeV3()
    {
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Ok("{\"preparedEquipment\":{},\"revision\":10}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store);
        var equipment = new PreparedEquipmentLoadout(new LootId("rapier"), default,
            mainAInstance: new EquipmentInstance(WeaponId, default(WeaponInstanceModifiers)));
        await fixture.Service.UpdatePreparedEquipmentAsync(equipment);
        var body = JObject.Parse(server.Requests.Single().Body);
        Assert.That(body["weaponSlot1"]?["instanceId"]?.Value<string>(), Is.EqualTo(WeaponId));
    }
}
#endif

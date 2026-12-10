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
using UnityEngine.TestTools;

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
    public void EveryRequestFactory_SendsInventoryProtocolSeven()
    {
        Assert.That(InventoryProtocol.Version, Is.EqualTo("7"));
        using var get = InventoryProtocol.Get("http://localhost/inventory");
        Assert.That(get.GetRequestHeader(InventoryProtocol.Header), Is.EqualTo("7"));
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
    public void V4_LocalCommit_NeverMintsGemUnitsFromPurchaseOrBuyback()
    {
        // Only an authoritative snapshot can place a gem: the local commit paths never create an identity (TASK-350 T5 keeps this).
        var gem = new LootId(Fortitude);
        var purchase = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(gem, 1, 50) }, Array.Empty<MerchantPricedTradeLine>());
        Assert.That(_store.TryCommitTrade(Profile, purchase), Is.EqualTo(StashOperationResult.InvalidInventory));
        Assert.That(_store.TryApplyBuyback(Profile, new ShopTransactionId(1001, Guid.NewGuid()), gem, 1, 15),
            Is.EqualTo(StashOperationResult.InvalidInventory));
        AssertLoadoutGems((3, GemA), (5, GemB));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100));
    }

    [Test]
    public void V4_DryRun_OfAGemPurchaseOrBuyback_Passes_WithoutChangingTheProfile()
    {
        var gem = new LootId(Fortitude);
        var purchase = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(gem, 2, 50) }, Array.Empty<MerchantPricedTradeLine>(), null, "2026-11-16");
        var buyback = new MerchantTradeTicket(new ShopTransactionId(1002, Guid.NewGuid()),
            Array.Empty<MerchantPricedTradeLine>(), Array.Empty<MerchantPricedTradeLine>(),
            new[] { new MerchantPricedBuybackLine("entry-1", gem, 1, 23) });

        Assert.That(_store.EvaluateTrade(Profile, purchase), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.EvaluateTrade(Profile, buyback), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.EvaluateBuyback(Profile, new ShopTransactionId(1001, Guid.NewGuid()), gem, 1, 15),
            Is.EqualTo(StashOperationResult.Success));
        AssertLoadoutGems((3, GemA), (5, GemB));
        Assert.That(_store.GetCurrency(), Is.EqualTo(100));
        Assert.That(_store.IsTradeApplied(Profile, purchase.TransactionId), Is.False);
    }

    [Test]
    public void V4_DryRun_NeedsOneFreeSlotPerGem()
    {
        UseFullLoadout(occupied: 28, currency: 1000); // 28 of 30 slots: two free; Gold for every cart, so only the slots decide
        var gem = new LootId(Fortitude);
        MerchantTradeTicket Buy(int amount) => new(new ShopTransactionId(1000 + amount, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(gem, amount, 50) }, Array.Empty<MerchantPricedTradeLine>());

        Assert.That(_store.EvaluateTrade(Profile, Buy(2)), Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.EvaluateTrade(Profile, Buy(3)), Is.EqualTo(StashOperationResult.InventoryFull));
        Assert.That(_store.EvaluateBuyback(Profile, new ShopTransactionId(1100, Guid.NewGuid()), gem, 3, 45),
            Is.EqualTo(StashOperationResult.InventoryFull));
        Assert.That(_store.EvaluateBuyback(Profile, new ShopTransactionId(1101, Guid.NewGuid()), gem, 2, 30),
            Is.EqualTo(StashOperationResult.Success));
        Assert.That(_store.GetLoadout().Count, Is.EqualTo(28));
    }

    [Test]
    public void V4_DryRun_CountsTheSlotAGemSaleFrees()
    {
        UseFullLoadout(occupied: 29); // one free slot; selling one gem frees another
        var gem = new LootId(Fortitude);
        var swap = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(gem, 2, 50) }, new[] { new MerchantPricedTradeLine(gem, 1, 15) });

        Assert.That(_store.EvaluateTrade(Profile, swap), Is.EqualTo(StashOperationResult.Success));
    }

    [Test]
    public void V4_ANonGemTradeThatDoesNotFit_KeepsItsPreviousResult()
    {
        UseFullLoadout(occupied: 30);
        var overflow = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId("RES_WITHERED_BONE"), 1, 5) }, Array.Empty<MerchantPricedTradeLine>());

        Assert.That(_store.EvaluateTrade(Profile, overflow), Is.EqualTo(StashOperationResult.InvalidInventory));
    }

    /// <summary>A v4 loadout of <paramref name="occupied"/> distinct gem instances in slots 0..n-1 (stash empty) and <paramref name="currency"/> Gold.</summary>
    private void UseFullLoadout(int occupied, long currency = 100)
    {
        _repository = new InMemoryLocalProfileRepository();
        Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
        var snapshot = _repository.Snapshot.Clone();
        snapshot.RequiresEquipmentHydration = true;
        var entries = Enumerable.Range(0, occupied).Select(i => GemEntry(i, (0x100 + i).ToString("x24"))).ToArray();
        var data = new InventoryData { inventorySchemaVersion = 4, revision = 9, currency = currency, loadout = Items(entries), stash = Items() };
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, _catalog, null), Is.True);
        Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
        _store = new LocalProfileStore(_repository, Profile, _catalog);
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

    // ---- gem purchase and buyback through the shop service (TASK-350 T5) ----------------------------------------------------

    private const string ServerGemA = "3123456789abcdef01234567";
    private const string ServerGemB = "4123456789abcdef01234567";
    private const string WeekId = "2026-11-16";

    private (RemoteShopTransactionService service, Func<int> calls, Func<ShopTradeRequest> sent) GemService(
        Func<ShopTradeRequest, (bool, ShopTransactionResult, BackendError)> backend)
    {
        int calls = 0;
        ShopTradeRequest sent = default;
        var service = _owner.AddComponent<RemoteShopTransactionService>();
        service.Initialize(_store, request =>
        {
            calls++;
            sent = request;
            return Task.FromResult(backend(request));
        }, () => Task.FromResult(true));
        return (service, () => calls, () => sent);
    }

    private static MerchantTradeTicket GemPurchase(int amount, string weekId = WeekId) =>
        new(new ShopTransactionId(2000 + amount, Guid.NewGuid()), new[] { new MerchantPricedTradeLine(new LootId(Fortitude), amount, 50) },
            Array.Empty<MerchantPricedTradeLine>(), null, weekId);

    [Test]
    public async Task V4_GemPurchase_PassesTheDryRun_SendsTheWeekId_AndTakesTheInstancesFromTheServersResponse()
    {
        var (service, calls, sent) = GemService(_ => (true, new ShopTransactionResult
        {
            currency = 0, revision = 10, stash = EmptyWeapon(),
            loadout = Items(GemEntry(3, GemA), GemEntry(5, GemB), GemEntry(6, ServerGemA), GemEntry(7, ServerGemB))
        }, new BackendError()));
        MerchantTradeTicket ticket = GemPurchase(2);

        Assert.That(await service.ExecuteTradeAsync(Profile, ticket), Is.EqualTo(StashOperationResult.Success));

        Assert.That(sent().weekId, Is.EqualTo(WeekId));
        Assert.That(sent().purchases.Select(p => (p.lootId, p.amount)), Is.EqualTo(new[] { (Fortitude, 2) }));
        AssertLoadoutGems((3, GemA), (5, GemB), (6, ServerGemA), (7, ServerGemB));
        Assert.That(_store.GetLoadout().Where(i => i.Slot >= 6).All(i => i.GemInstance.Origin == GemOrigin.Town), Is.True);
        Assert.That(_store.GetCurrency(), Is.EqualTo(0), "the server's Gold");
        Assert.That(_store.IsTradeApplied(Profile, ticket.TransactionId), Is.True);
        Assert.That(calls(), Is.EqualTo(1));
    }

    [Test]
    public async Task V4_ATradeWithoutGemLines_SendsNoWeekId()
    {
        var (service, _, sent) = GemService(_ => (false, default, new BackendError { error = "VALIDATION_FAILED" }));
        var bone = new MerchantTradeTicket(new ShopTransactionId(2500, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId("RES_WITHERED_BONE"), 1, 5) }, Array.Empty<MerchantPricedTradeLine>());

        await service.ExecuteTradeAsync(Profile, bone);

        Assert.That(sent().weekId, Is.Null.Or.Empty);
    }

    [Test]
    public async Task V4_GemPurchaseWithoutFreeSlots_IsRejectedLocallyAsInventoryFull_AndNothingIsSent()
    {
        UseFullLoadout(occupied: 29);
        var (service, calls, _) = GemService(_ => (true, default, new BackendError()));

        Assert.That(await service.ExecuteTradeAsync(Profile, GemPurchase(2)), Is.EqualTo(StashOperationResult.InventoryFull));

        Assert.That(calls(), Is.EqualTo(0));
        Assert.That(_store.GetLoadout().Count, Is.EqualTo(29));
    }

    [TestCase("STOCK_EXHAUSTED", StashOperationResult.StockExhausted)]
    [TestCase("INVENTORY_FULL", StashOperationResult.InventoryFull)]
    [TestCase("INVENTORY_MIGRATION_REQUIRED", StashOperationResult.InventoryMigrationRequired)]
    [TestCase("ITEM_NOT_OFFERED", StashOperationResult.ItemNotOffered)]
    [TestCase("ROTATION_EXPIRED", StashOperationResult.RotationExpired)]
    [TestCase("REVISION_CONFLICT", StashOperationResult.InvalidInventory)]
    public async Task V4_AGemPurchaseRejection_EachBackendCodeHasItsOwnResult(string code, StashOperationResult expected)
    {
        var (service, _, _) = GemService(_ => (false, default, new BackendError { error = code }));

        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("RemoteShopTransactionService"));
        Assert.That(await service.ExecuteTradeAsync(Profile, GemPurchase(1)), Is.EqualTo(expected));
    }

    [TestCase("INVENTORY_FULL", StashOperationResult.PersistenceFailed)]
    [TestCase("INVENTORY_MIGRATION_REQUIRED", StashOperationResult.PersistenceFailed)]
    [TestCase("ITEM_NOT_OFFERED", StashOperationResult.InvalidInventory)]
    [TestCase("ROTATION_EXPIRED", StashOperationResult.RotationExpired)]
    [TestCase("INSUFFICIENT_FUNDS", StashOperationResult.InvalidInventory)]
    public async Task V4_ANonGemPurchaseRejection_KeepsItsExistingMapping(string code, StashOperationResult expected)
    {
        var (service, _, _) = GemService(_ => (false, default, new BackendError { error = code }));
        var bone = new MerchantTradeTicket(new ShopTransactionId(2600, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId("RES_WITHERED_BONE"), 1, 5) }, Array.Empty<MerchantPricedTradeLine>());

        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("RemoteShopTransactionService"));
        Assert.That(await service.ExecuteTradeAsync(Profile, bone), Is.EqualTo(expected));
    }

    [Test]
    public async Task V4_StockExhausted_OfANonGemPurchase_IsStockExhausted_SoTheGeneralMerchantsFiniteOffersSayWhy()
    {
        // The Rune Fragment and the weekly utilities have a weekly stock per player too (TASK-365 S5), enforced by the same STOCK_EXHAUSTED.
        var (service, _, _) = GemService(_ => (false, default, new BackendError { error = "STOCK_EXHAUSTED" }));
        var rune = new MerchantTradeTicket(new ShopTransactionId(2601, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId("RES_RUNE_FRAGMENT"), 1, 40) }, Array.Empty<MerchantPricedTradeLine>());

        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("RemoteShopTransactionService"));
        Assert.That(await service.ExecuteTradeAsync(Profile, rune), Is.EqualTo(StashOperationResult.StockExhausted));
    }

    [Test]
    public async Task V4_StockExhausted_OfATradeWithoutPurchases_KeepsItsExistingMapping()
    {
        var (service, calls, _) = GemService(_ => (false, default, new BackendError { error = "STOCK_EXHAUSTED" }));
        // A sale of a gem the loadout holds (UseSnapshot: two Fortitude fragments), so the ticket passes the dry run and reaches the backend.
        var sale = new MerchantTradeTicket(new ShopTransactionId(2602, Guid.NewGuid()), Array.Empty<MerchantPricedTradeLine>(),
            new[] { new MerchantPricedTradeLine(new LootId(Fortitude), 1, 15) });

        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("RemoteShopTransactionService"));
        Assert.That(await service.ExecuteTradeAsync(Profile, sale), Is.EqualTo(StashOperationResult.PersistenceFailed));
        Assert.That(calls(), Is.EqualTo(1), "the rejection came from the backend, not from the local dry run");
    }

    [Test]
    public async Task V4_GemBuyback_PassesTheDryRun_AndTheServersInstanceReturnsToTheProfile()
    {
        ShopBuybackSent sent = default;
        var service = _owner.AddComponent<RemoteShopTransactionService>();
        service.Initialize(_store, _ => Task.FromResult((true, default(ShopTransactionResult), new BackendError())), () => Task.FromResult(true));
        service.InitializeBuyback(new BuybackLedger(), (transactionId, entryId, amount, revision) =>
        {
            sent = new ShopBuybackSent(entryId, amount, revision);
            return Task.FromResult((true, new ShopTransactionResult
            {
                currency = 77, revision = 10, stash = EmptyWeapon(),
                loadout = Items(GemEntry(3, GemA), GemEntry(5, GemB), GemEntry(6, ServerGemA))
            }, new BackendError()));
        });
        var request = new MerchantBuybackRequest(new ShopTransactionId(3000, Guid.NewGuid()), "entry-1", new LootId(Fortitude), 1, 23);

        Assert.That(await service.ExecuteBuybackAsync(Profile, request), Is.EqualTo(StashOperationResult.Success));

        Assert.That(sent.EntryId, Is.EqualTo("entry-1"));
        AssertLoadoutGems((3, GemA), (5, GemB), (6, ServerGemA));
        Assert.That(_store.GetCurrency(), Is.EqualTo(77));
    }

    [Test]
    public async Task V4_GemBuybackWithoutAFreeSlot_IsRejectedLocallyAsInventoryFull_AndNothingIsSent()
    {
        UseFullLoadout(occupied: 30);
        int calls = 0;
        var service = _owner.AddComponent<RemoteShopTransactionService>();
        service.Initialize(_store, _ => Task.FromResult((true, default(ShopTransactionResult), new BackendError())), () => Task.FromResult(true));
        service.InitializeBuyback(new BuybackLedger(), (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult((true, default(ShopTransactionResult), new BackendError()));
        });
        var request = new MerchantBuybackRequest(new ShopTransactionId(3001, Guid.NewGuid()), "entry-1", new LootId(Fortitude), 1, 23);

        Assert.That(await service.ExecuteBuybackAsync(Profile, request), Is.EqualTo(StashOperationResult.InventoryFull));
        Assert.That(calls, Is.EqualTo(0));
    }

    private readonly struct ShopBuybackSent
    {
        public readonly string EntryId;
        public readonly int Amount;
        public readonly int Revision;

        public ShopBuybackSent(string entryId, int amount, int revision)
        {
            EntryId = entryId;
            Amount = amount;
            Revision = revision;
        }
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

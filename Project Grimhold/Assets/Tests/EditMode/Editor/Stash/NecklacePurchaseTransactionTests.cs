using System;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// US-95 T5 (S6, P5): a necklace purchase through the real shop transaction service. The ticket the merchant session builds becomes one
/// <c>shopTrade</c> request with the purchase line and the week of the shop state; on success the local profile takes the necklace
/// instance, the Gold and the revision from the server's response; on a rejection nothing changes locally and each code maps to the
/// result the existing feedback explains. The service itself is unchanged by this task: these tests pin how the necklace travels it.
/// A ticket that buys only a necklace is not a gem ticket, so the gem-only codes keep the generic mappings (reported, not changed).
/// </summary>
public sealed class NecklacePurchaseTransactionTests
{
    private const string Vitality = "vitality_necklace";
    private const string WeekId = "2026-11-16";
    private const string ServerInstance = "5123456789abcdef01234567";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");

    private LootDefinitionCatalog _catalog;
    private InMemoryLocalProfileRepository _repository;
    private LocalProfileStore _store;
    private GameObject _owner;
    private RemoteShopTransactionService _service;
    private int _calls;
    private int _reconciliations;
    private ShopTradeRequest _sent;
    private (bool success, ShopTransactionResult data, BackendError error) _answer;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        _repository = new InMemoryLocalProfileRepository();
        Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
        LocalProfileSnapshot snapshot = _repository.Snapshot.Clone();
        snapshot.RequiresEquipmentHydration = true;
        var data = new InventoryData
        {
            inventorySchemaVersion = 7, revision = 9, currency = 500,
            loadout = JsonConvert.DeserializeObject<InventoryItemData[]>("[]"),
            stash = JsonConvert.DeserializeObject<InventoryItemData[]>("[]")
        };
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, _catalog, null), Is.True);
        Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
        _store = new LocalProfileStore(_repository, Profile, _catalog);

        _owner = new GameObject("NecklacePurchaseTest");
        _service = _owner.AddComponent<RemoteShopTransactionService>();
        _calls = _reconciliations = 0;
        _sent = default;
        _service.Initialize(_store, request =>
        {
            _calls++;
            _sent = request;
            return Task.FromResult(_answer);
        }, () => { _reconciliations++; return Task.FromResult(true); });
    }

    [TearDown]
    public void TearDown() => UnityEngine.Object.DestroyImmediate(_owner);

    private static MerchantTradeTicket NecklacePurchase(int id = 3000) =>
        new(new ShopTransactionId(id, Guid.NewGuid()), new[] { new MerchantPricedTradeLine(new LootId(Vitality), 1, 120) },
            Array.Empty<MerchantPricedTradeLine>(), null, WeekId);

    private static ShopTransactionResult ServerResponseWithTheNecklace() => JsonConvert.DeserializeObject<ShopTransactionResult>(
        "{\"revision\":10,\"currency\":380,\"stash\":[],\"loadout\":[{\"slot\":0,\"lootId\":\"" + Vitality + "\",\"amount\":1," +
        "\"instance\":{\"instanceId\":\"" + ServerInstance + "\"}}]}");

    [Test]
    public async Task ThePurchase_SendsOneShopTradeLine_WithTheWeekOfTheState_AndTheProfileTakesTheServersResponse()
    {
        _answer = (true, ServerResponseWithTheNecklace(), new BackendError());
        MerchantTradeTicket ticket = NecklacePurchase();

        Assert.That(await _service.ExecuteTradeAsync(Profile, ticket), Is.EqualTo(StashOperationResult.Success));

        Assert.That(_calls, Is.EqualTo(1));
        Assert.That(_sent.purchases.Select(p => (p.lootId, p.amount)), Is.EqualTo(new[] { (Vitality, 1) }));
        Assert.That(_sent.sales, Is.Empty);
        Assert.That(_sent.weekId, Is.EqualTo(WeekId));
        Assert.That(_sent.expectedRevision, Is.EqualTo(9));
        Assert.That(_sent.transactionId, Is.EqualTo(ticket.TransactionId.ToString()));
        string body = InventoryRequestJson.Encode(_sent);
        Assert.That(body, Does.Contain("\"weekId\":\"" + WeekId + "\"").And.Contain("\"lootId\":\"" + Vitality + "\""));

        Assert.That(_store.GetCurrency(), Is.EqualTo(380), "the server's Gold, not a local projection");
        Assert.That(_store.GetLoadout().Select(i => (i.LootId.Value, i.Amount)), Is.EqualTo(new[] { (Vitality, 1) }));
        Assert.That(_store.GetLoadout().Single().Instance?.InstanceId, Is.EqualTo(ServerInstance), "the instance the backend issued");
        Assert.That(_store.RemoteRevision, Is.EqualTo(10));
        Assert.That(_store.IsTradeApplied(Profile, ticket.TransactionId), Is.True);
        Assert.That(_reconciliations, Is.Zero);

        Assert.That(await _service.ExecuteTradeAsync(Profile, ticket), Is.EqualTo(StashOperationResult.AlreadyApplied), "a replay is not sent again");
        Assert.That(_calls, Is.EqualTo(1));
    }

    [TestCase("STOCK_EXHAUSTED", StashOperationResult.StockExhausted)]
    [TestCase("ROTATION_EXPIRED", StashOperationResult.RotationExpired)]
    [TestCase("ITEM_NOT_OFFERED", StashOperationResult.InvalidInventory)]
    [TestCase("INSUFFICIENT_FUNDS", StashOperationResult.InvalidInventory)]
    [TestCase("REVISION_CONFLICT", StashOperationResult.InvalidInventory)]
    public async Task ARejectedPurchase_MapsToTheExistingResult_AndChangesNothingLocally(string code, StashOperationResult expected)
    {
        _answer = (false, default, new BackendError { error = code });
        MerchantTradeTicket ticket = NecklacePurchase(3100);

        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("RemoteShopTransactionService"));
        Assert.That(await _service.ExecuteTradeAsync(Profile, ticket), Is.EqualTo(expected));

        Assert.That(_calls, Is.EqualTo(1));
        Assert.That(_sent.weekId, Is.EqualTo(WeekId));
        Assert.That(_store.GetCurrency(), Is.EqualTo(500));
        Assert.That(_store.GetLoadout(), Is.Empty);
        Assert.That(_store.RemoteRevision, Is.EqualTo(9));
        Assert.That(_store.IsTradeApplied(Profile, ticket.TransactionId), Is.False);
        Assert.That(_reconciliations, Is.EqualTo(1), "the profile is re-read from the server");
    }

    [Test]
    public async Task WithoutTheGold_TheDryRunRejectsItLocally_AndNothingIsSent()
    {
        LocalProfileSnapshot poor = _repository.Snapshot.Clone();
        poor.Currency = 119;
        Assert.That(_repository.TrySave(poor, out string error), Is.True, error);

        Assert.That(await _service.ExecuteTradeAsync(Profile, NecklacePurchase(3200)), Is.EqualTo(StashOperationResult.InvalidInventory));

        Assert.That(_calls, Is.Zero);
        Assert.That(_store.GetCurrency(), Is.EqualTo(119));
        Assert.That(_store.GetLoadout(), Is.Empty);
    }
}

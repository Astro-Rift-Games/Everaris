#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// TASK-350 T5 (S6): the Arcanist's gem offers arrive from the backend shop state (<c>GET shop/state?merchant=arcanist</c>), never
/// from the Fusion-replicated merchant stock. The backend fixture <c>gem-shop-wire-contract.json</c> is parsed with the same reader
/// the client uses (<see cref="JsonConvert"/>) into the client model; a state without the new lists still parses, and a failed fetch
/// leaves a usable, empty book.
/// </summary>
public sealed class GemShopStateTests
{
    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "gem-shop-wire-contract.json"));

    private static JObject Contract()
    {
        Assert.That(File.Exists(ContractPath), Is.True, $"{ContractPath} is missing");
        return JObject.Parse(File.ReadAllText(ContractPath));
    }

    private static JObject StateResponse(string name) =>
        (JObject)((JArray)Contract()["stateResponses"]).Single(r => (string)r["name"] == name)["response"];

    private static ShopStateData Parse(JToken response) => JsonConvert.DeserializeObject<ShopStateData>(response.ToString());

    [Test]
    public void FreshPlayerState_ParsesTheEighteenPermanentOffersWithPriceAndStock()
    {
        JObject response = StateResponse("freshPlayer");
        MerchantGemOfferBook book = MerchantGemOfferBook.FromState(Parse(response));

        MerchantGemOffer[] permanent = book.Offers.Where(o => !o.IsRotating).ToArray();
        Assert.That(permanent.Length, Is.EqualTo(18));
        Assert.That(permanent.Select(o => o.LootId.Value),
            Is.EqualTo(((JArray)response["offers"]["permanentGems"]).Select(o => (string)o["lootId"])), "the server's order");
        foreach (MerchantGemOffer offer in permanent)
        {
            bool fragment = offer.LootId.Value.EndsWith("_FRAGMENT", StringComparison.Ordinal);
            Assert.That(offer.BuyPrice, Is.EqualTo(fragment ? 50 : 200), offer.LootId.Value);
            Assert.That(offer.Stock, Is.EqualTo(fragment ? 6 : 3), offer.LootId.Value);
            Assert.That(offer.RemainingStock, Is.EqualTo(offer.Stock), offer.LootId.Value);
            Assert.That(offer.IsExhausted, Is.False, offer.LootId.Value);
        }
    }

    [Test]
    public void FreshPlayerState_ParsesTheRotatingOffersMarkedAsWeekly()
    {
        JObject response = StateResponse("freshPlayer");
        MerchantGemOfferBook book = MerchantGemOfferBook.FromState(Parse(response));

        MerchantGemOffer[] rotating = book.Offers.Where(o => o.IsRotating).ToArray();
        Assert.That(rotating.Select(o => o.LootId.Value),
            Is.EqualTo(((JArray)response["offers"]["rotatingGems"]).Select(o => (string)o["lootId"])));
        Assert.That(rotating.Length, Is.EqualTo(5), "three conventional and two elemental Gema-size types (TASK-365)");
        Assert.That(rotating.All(o => o.BuyPrice == 750 && o.Stock == 1 && o.RemainingStock == 1), Is.True);
        Assert.That(book.Offers.Take(18).All(o => !o.IsRotating), Is.True, "permanent offers first, then the weekly ones");
        Assert.That(book.WeekId, Is.EqualTo((string)Contract()["weekId"]));
    }

    [Test]
    public void AfterPurchasesState_ReportsTheServersRemainingStock_PerOffer()
    {
        JObject response = StateResponse("afterPurchases");
        MerchantGemOfferBook book = MerchantGemOfferBook.FromState(Parse(response));

        foreach (JToken row in ((JArray)response["offers"]["permanentGems"]).Concat((JArray)response["offers"]["rotatingGems"]))
        {
            Assert.That(book.TryGet(new LootId((string)row["lootId"]), out MerchantGemOffer offer), Is.True, (string)row["lootId"]);
            Assert.That(offer.RemainingStock, Is.EqualTo((int)row["remainingStock"]), (string)row["lootId"]);
            Assert.That(offer.Stock, Is.EqualTo((int)row["stock"]), (string)row["lootId"]);
        }

        Assert.That(book.TryGet(new LootId("GEM_FORTITUDE_FRAGMENT"), out MerchantGemOffer fortitude), Is.True);
        Assert.That(fortitude.RemainingStock, Is.EqualTo(0), "six of six bought");
        Assert.That(fortitude.IsExhausted, Is.True);
    }

    [Test]
    public void AStateWithoutTheGemLists_StillParses_AsAnEmptyBook()
    {
        ShopStateData withoutLists = JsonConvert.DeserializeObject<ShopStateData>(
            "{\"merchant\":\"general\",\"weekId\":\"2026-11-16\",\"currency\":5,\"revision\":1,\"offers\":{\"weapons\":[]}}");
        ShopStateData withoutOffers = JsonConvert.DeserializeObject<ShopStateData>("{\"merchant\":\"general\",\"weekId\":\"2026-11-16\"}");

        Assert.That(MerchantGemOfferBook.FromState(withoutLists).Offers, Is.Empty);
        Assert.That(MerchantGemOfferBook.FromState(withoutOffers).Offers, Is.Empty);
        Assert.That(MerchantGemOfferBook.FromState(withoutLists).WeekId, Is.EqualTo("2026-11-16"));
    }

    [Test]
    public void AnOfferTheServerSentWithoutAUsablePrice_IsNeverShown()
    {
        ShopStateData state = JsonConvert.DeserializeObject<ShopStateData>(
            "{\"weekId\":\"w\",\"offers\":{\"permanentGems\":[" +
            "{\"lootId\":\"GEM_SWIFTNESS_FRAGMENT\",\"buyPrice\":50,\"stock\":6,\"remainingStock\":6}," +
            "{\"lootId\":\"GEM_FORTITUDE_FRAGMENT\",\"buyPrice\":0,\"stock\":6,\"remainingStock\":6}," +
            "{\"lootId\":\"\",\"buyPrice\":50,\"stock\":6,\"remainingStock\":6}]}}");

        Assert.That(MerchantGemOfferBook.FromState(state).Offers.Select(o => o.LootId.Value), Is.EqualTo(new[] { "GEM_SWIFTNESS_FRAGMENT" }));
    }

    [Test]
    public void ARowWithANullEmptyOrBlankLootId_IsSkippedWithoutThrowing_AndTheOthersSurvive()
    {
        ShopStateData state = JsonConvert.DeserializeObject<ShopStateData>(
            "{\"weekId\":\"w\",\"offers\":{\"permanentGems\":[" +
            "{\"buyPrice\":50,\"stock\":6,\"remainingStock\":6}," +
            "{\"lootId\":null,\"buyPrice\":50,\"stock\":6,\"remainingStock\":6}," +
            "{\"lootId\":\"\",\"buyPrice\":50,\"stock\":6,\"remainingStock\":6}," +
            "{\"lootId\":\"   \",\"buyPrice\":50,\"stock\":6,\"remainingStock\":6}," +
            "{\"lootId\":\"GEM_SWIFTNESS_FRAGMENT\",\"buyPrice\":50,\"stock\":6,\"remainingStock\":6}]," +
            "\"rotatingGems\":[{\"lootId\":\"\",\"buyPrice\":750,\"stock\":1,\"remainingStock\":1}," +
            "{\"lootId\":\"GEM_TOXIC_GEM\",\"buyPrice\":750,\"stock\":1,\"remainingStock\":1}]}}");

        MerchantGemOfferBook book = null;
        Assert.DoesNotThrow(() => book = MerchantGemOfferBook.FromState(state));
        Assert.That(book.Offers.Select(o => o.LootId.Value), Is.EqualTo(new[] { "GEM_SWIFTNESS_FRAGMENT", "GEM_TOXIC_GEM" }));
    }

    [Test]
    public async Task ASuccessfulFetch_ReturnsTheBookOfTheServersState()
    {
        ShopStateData state = Parse(StateResponse("freshPlayer"));
        var source = new MerchantGemOfferSource(() => Task.FromResult((true, state, default(BackendError))));

        MerchantGemOfferLoad load = await source.LoadAsync();

        Assert.That(load.Success, Is.True);
        Assert.That(load.Book.Offers.Count, Is.EqualTo(23), "18 permanent offers and 5 weekly ones");
    }

    [Test]
    public async Task AFailedFetch_ReportsFailureWithAnEmptyBook_AndNeverThrows()
    {
        var rejected = new MerchantGemOfferSource(() =>
            Task.FromResult((false, default(ShopStateData), new BackendError { error = "REQUEST_FAILED" })));
        var thrown = new MerchantGemOfferSource(() => throw new InvalidOperationException("Transport lost"));

        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("MerchantGemOfferSource"));
        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("MerchantGemOfferSource"));
        MerchantGemOfferLoad first = await rejected.LoadAsync();
        MerchantGemOfferLoad second = await thrown.LoadAsync();

        Assert.That(first.Success, Is.False);
        Assert.That(first.Book.Offers, Is.Empty);
        Assert.That(second.Success, Is.False);
        Assert.That(second.Book.Offers, Is.Empty);
    }
}
#endif

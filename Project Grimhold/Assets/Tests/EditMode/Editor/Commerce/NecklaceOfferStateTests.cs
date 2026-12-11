using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

/// <summary>
/// US-95 T5 (S6, P3): the Arcanist's weekly necklace offer arrives in the backend shop state (<c>offers.necklaces</c>), read by the same
/// reader as the gem offers. The wire fixture <c>gem-shop-wire-contract.json</c> is the backend's own output; a state without the list
/// (another merchant, an older backend) yields no necklace offer and no error. The gem lists of the book stay what they were.
/// </summary>
public sealed class NecklaceOfferStateTests
{
    private const string Vitality = "vitality_necklace";

    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "gem-shop-wire-contract.json"));

    private static JObject StateResponse(string name)
    {
        Assert.That(File.Exists(ContractPath), Is.True, $"{ContractPath} is missing");
        return (JObject)((JArray)JObject.Parse(File.ReadAllText(ContractPath))["stateResponses"]).Single(r => (string)r["name"] == name)["response"];
    }

    private static ShopStateData Parse(JToken response) => JsonConvert.DeserializeObject<ShopStateData>(response.ToString());

    [Test]
    public void TheShopStateDto_DeserializesTheNecklaceOfferOfTheFixture_WithPriceAndRemainingStock()
    {
        ShopStateData state = Parse(StateResponse("freshPlayer"));

        Assert.That(state.offers.necklaces, Is.Not.Null);
        ShopOfferData row = state.offers.necklaces.Single();
        Assert.That((row.lootId, row.merchant, row.objectValue, row.buyPrice, row.sellPrice, row.stock, row.remainingStock),
            Is.EqualTo((Vitality, "arcanist", 60, 120, 60, 1, 1)));
    }

    [Test]
    public void TheBook_ReadsTheNecklaceOffer_AsAWeeklyOfferWithTheServersPriceAndStock()
    {
        JObject response = StateResponse("freshPlayer");
        MerchantGemOfferBook book = MerchantGemOfferBook.FromState(Parse(response));

        MerchantGemOffer offer = book.NecklaceOffers.Single();
        Assert.That(offer.LootId.Value, Is.EqualTo((string)response["offers"]["necklaces"][0]["lootId"]));
        Assert.That(offer.IsRotating, Is.True, "a weekly offer: it carries the [Semanal] mark and the weekly stock text");
        Assert.That((offer.BuyPrice, offer.SellPrice, offer.Stock, offer.RemainingStock), Is.EqualTo((120, 60, 1, 1)));
        Assert.That(offer.IsExhausted, Is.False);
        Assert.That(book.Contains(offer.LootId), Is.True);
        Assert.That(book.TryGet(offer.LootId, out MerchantGemOffer found) && found.BuyPrice == 120, Is.True);
        Assert.That(book.WeekId, Is.EqualTo((string)response["weekId"]));
    }

    [Test]
    public void TheNecklaceOffer_DoesNotJoinTheGemOffers_SoTheGemListsKeepTheirContents()
    {
        MerchantGemOfferBook book = MerchantGemOfferBook.FromState(Parse(StateResponse("freshPlayer")));

        Assert.That(book.Offers.Count, Is.EqualTo(23), "18 permanent and 5 weekly gems, as before the necklace");
        Assert.That(book.Offers.Any(o => o.LootId.Value == Vitality), Is.False);
    }

    [Test]
    public void ABoughtNecklace_IsReportedWithZeroRemainingStock_AsExhausted()
    {
        ShopStateData state = JsonConvert.DeserializeObject<ShopStateData>(
            "{\"weekId\":\"2026-11-16\",\"offers\":{\"necklaces\":[" +
            "{\"lootId\":\"vitality_necklace\",\"merchant\":\"arcanist\",\"objectValue\":60,\"buyPrice\":120,\"sellPrice\":60,\"stock\":1,\"remainingStock\":0}]}}");

        MerchantGemOffer offer = MerchantGemOfferBook.FromState(state).NecklaceOffers.Single();

        Assert.That(offer.Stock, Is.EqualTo(1));
        Assert.That(offer.RemainingStock, Is.EqualTo(0));
        Assert.That(offer.IsExhausted, Is.True);
    }

    [Test]
    public void TheNextWeeksState_CarriesItsOwnWeekIdAndAFreshStock()
    {
        MerchantGemOfferBook book = MerchantGemOfferBook.FromState(Parse(StateResponse("nextWeek")));

        Assert.That(book.WeekId, Is.EqualTo("2026-11-23"));
        Assert.That(book.NecklaceOffers.Single().RemainingStock, Is.EqualTo(1));
    }

    [Test]
    public void AStateWithoutTheNecklaceList_YieldsNoNecklaceOffer_AndNoError()
    {
        ShopStateData withoutList = JsonConvert.DeserializeObject<ShopStateData>(
            "{\"merchant\":\"general\",\"weekId\":\"2026-11-16\",\"offers\":{\"permanent\":[],\"rotating\":[]}}");
        ShopStateData withoutOffers = JsonConvert.DeserializeObject<ShopStateData>("{\"merchant\":\"blacksmith\",\"weekId\":\"2026-11-16\"}");
        ShopStateData nullList = JsonConvert.DeserializeObject<ShopStateData>("{\"weekId\":\"w\",\"offers\":{\"necklaces\":null}}");

        foreach (ShopStateData state in new[] { withoutList, withoutOffers, nullList })
        {
            MerchantGemOfferBook book = null;
            Assert.DoesNotThrow(() => book = MerchantGemOfferBook.FromState(state));
            Assert.That(book.NecklaceOffers, Is.Empty);
            Assert.That(book.Offers, Is.Empty);
        }
    }

    [Test]
    public void ARowWithoutAnIdOrAPrice_IsNeverShown_AsAGemRowIsNot()
    {
        ShopStateData state = JsonConvert.DeserializeObject<ShopStateData>(
            "{\"weekId\":\"w\",\"offers\":{\"necklaces\":[" +
            "{\"lootId\":\"\",\"buyPrice\":120,\"stock\":1,\"remainingStock\":1}," +
            "{\"buyPrice\":120,\"stock\":1,\"remainingStock\":1}," +
            "{\"lootId\":\"endurance_necklace\",\"buyPrice\":0,\"stock\":1,\"remainingStock\":1}," +
            "{\"lootId\":\"arcane_necklace\",\"buyPrice\":120,\"stock\":1,\"remainingStock\":1}]}}");

        Assert.That(MerchantGemOfferBook.FromState(state).NecklaceOffers.Select(o => o.LootId.Value), Is.EqualTo(new[] { "arcane_necklace" }));
    }

    [Test]
    public async Task TheSource_ReturnsTheNecklaceOfferOfTheServersState_AndAFailedFetchReturnsNone()
    {
        ShopStateData state = Parse(StateResponse("freshPlayer"));
        var ok = new MerchantGemOfferSource(() => Task.FromResult((true, state, default(BackendError))));
        var failed = new MerchantGemOfferSource(() =>
            Task.FromResult((false, default(ShopStateData), new BackendError { error = "REQUEST_FAILED" })));

        MerchantGemOfferLoad loaded = await ok.LoadAsync();
        Assert.That(loaded.Success, Is.True);
        Assert.That(loaded.Book.NecklaceOffers.Select(o => o.LootId.Value), Is.EqualTo(new[] { Vitality }));

        UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("MerchantGemOfferSource"));
        MerchantGemOfferLoad lost = await failed.LoadAsync();
        Assert.That(lost.Success, Is.False);
        Assert.That(lost.Book.NecklaceOffers, Is.Empty, "a failed load never keeps a stale offer");
    }
}

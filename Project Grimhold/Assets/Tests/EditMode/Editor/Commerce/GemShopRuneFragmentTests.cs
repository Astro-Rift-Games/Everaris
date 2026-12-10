using System.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-350 user decision: the Rune Fragment is a permanent offer of the General Merchant at 40 Gold, bought through the existing
/// non-gem route (Fusion merchant stock and authority). TASK-365 S5 (Docs 23 section 5.1 and 25 section 13): its stock is finite,
/// 10 units per week and player. The backend is authoritative per player and the shop reads its remaining stock; the shared merchant
/// stock is seeded unlimited for the General merchant. It is not a gem:
/// the backend's gem offers never list it.
/// </summary>
public sealed class GemShopRuneFragmentTests
{
    private const string RuneId = "RES_RUNE_FRAGMENT";
    private const string ConfigPath = "Assets/Scriptable Objects/Commerce/TownCommerceConfiguration.asset";
    private static readonly LootId Rune = new(RuneId);

    private TownCommerceConfiguration _config;
    private LootDefinitionCatalog _catalog;
    private LootDefinition _rune;

    [OneTimeSetUp]
    public void Load()
    {
        _config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>(ConfigPath);
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        Assert.That(_config, Is.Not.Null);
        Assert.That(_catalog.TryGet(RuneId, out _rune), Is.True);
    }

    [Test]
    public void TheGeneralsStock_HasTheRuneFragmentAt40_WithTheWeeklyStockOf10KeptByTheBackend()
    {
        var stock = _config.BuildInitialStockForMerchant(TownMerchantType.General);

        MerchantStockItem offer = stock.Single(item => item.Item != null && item.Item.Id == RuneId);
        Assert.That(offer.Item.BuyValuePerUnit, Is.EqualTo(40));
        PermanentCommerceOfferConfig configured = _config.PermanentOffers.Single(o => o.Item != null && o.Item.Id == RuneId);
        Assert.That(configured.BuyPrice, Is.EqualTo(40));
        Assert.That(configured.UnlimitedStock, Is.False, "the configuration mirrors the backend: 10 per week and player");
        Assert.That(configured.StockQuantity, Is.EqualTo(10));
        Assert.That(offer.BackendWeeklyStock, Is.True, "the shop limits it by the backend's remaining stock of the player");
        Assert.That(offer.InitialQuantity, Is.EqualTo(MerchantStockItem.UnlimitedQuantity), "the shared stock is not a per-player quota");
    }

    [Test]
    public void TheOtherPermanentOffers_StayUnlimited_AndAreNotLimitedByTheBackend()
    {
        var stock = _config.BuildInitialStockForMerchant(TownMerchantType.General);

        foreach (PermanentCommerceOfferConfig configured in _config.PermanentOffers.Where(o => o.Item != null && o.Item.Id != RuneId))
        {
            Assert.That(configured.UnlimitedStock, Is.True, configured.Item.Id);
            MerchantStockItem offer = stock.Single(item => item.Item.Id == configured.Item.Id);
            Assert.That(offer.InitialQuantity, Is.EqualTo(MerchantStockItem.UnlimitedQuantity), configured.Item.Id);
            Assert.That(offer.BackendWeeklyStock, Is.False, configured.Item.Id);
        }
    }

    [Test]
    public void TheWeeklyUtilities_AreAlsoLimitedByTheBackendPerPlayer_AndNothingOfTheOtherMerchantsIs()
    {
        var utilities = _config.UtilitiesPool.Where(u => u.Item != null).Select(u => u.Item.Id).ToList();
        Assert.That(utilities, Is.Not.Empty);
        foreach (MerchantStockItem offer in _config.BuildInitialStockForMerchant(TownMerchantType.General).Where(i => utilities.Contains(i.Item.Id)))
        {
            Assert.That(offer.BackendWeeklyStock, Is.True, offer.Item.Id);
            Assert.That(offer.InitialQuantity, Is.EqualTo(MerchantStockItem.UnlimitedQuantity), offer.Item.Id);
        }

        foreach (TownMerchantType other in new[] { TownMerchantType.Blacksmith, TownMerchantType.Arcanist })
            Assert.That(_config.BuildInitialStockForMerchant(other).Any(i => i.BackendWeeklyStock), Is.False, other.ToString());
    }

    [Test]
    public void TheArcanistsAndTheBlacksmithsStock_DoNotHaveIt()
    {
        foreach (TownMerchantType other in new[] { TownMerchantType.Arcanist, TownMerchantType.Blacksmith })
        {
            Assert.That(_config.BuildInitialStockForMerchant(other).Any(item => item.Item != null && item.Item.Id == RuneId), Is.False, other.ToString());
            Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(other, _rune), Is.False, other.ToString());
        }

        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.General, _rune), Is.True);
    }

    [Test]
    public void TheAttunementGem_IsNeverOffered()
    {
        Assert.That(_catalog.TryGet("RES_ATTUNEMENT_GEM", out LootDefinition attunement), Is.True);
        Assert.That(_config.BuildInitialStockForMerchant(TownMerchantType.General).Any(i => i.Item != null && i.Item.Id == attunement.Id), Is.False);
        Assert.That(attunement.BuyValuePerUnit, Is.Zero);
    }

    [TestCase(1)]
    [TestCase(3)]
    [TestCase(10)]
    public void APurchasePreviewOfNRuneFragments_Costs40TimesN_AndStacksInOneSlot(int amount)
    {
        var draft = new MerchantTradeDraft();
        Assert.That(draft.TryAddPurchase(Rune, amount), Is.True);

        MerchantTradePreview preview = MerchantTradePreview.Calculate(new System.Collections.Generic.List<LootEntry>(), 20, 1000, draft,
            _ => MerchantStockItem.UnlimitedQuantity, _catalog, null, TownMerchantType.General);

        Assert.That(preview.Blocks, Is.Empty);
        Assert.That(preview.PurchaseTotal, Is.EqualTo(40 * amount));
        Assert.That(preview.ProjectedOccupiedSlots, Is.EqualTo(1), "a stackable material, not one slot per unit like a gem");
        Assert.That(preview.ProjectedInventory.Single().Amount, Is.EqualTo(amount));
        Assert.That(_rune.StackMax, Is.EqualTo(10));
    }

    [Test]
    public void TheRuneFragment_IsNotAGem_SoItNeverTakesTheGemPath()
    {
        Assert.That(MerchantGemShopRules.IsGem(Rune), Is.False);
        Assert.That(GemCatalogRules.TryGetEntry(RuneId, out _), Is.False);
        var book = new MerchantGemOfferBook("2026-11-16", new[] { new MerchantGemOffer(new LootId("GEM_SWIFTNESS_FRAGMENT"), false, 50, 15, 6, 6) });
        Assert.That(book.Contains(Rune), Is.False);
    }
}

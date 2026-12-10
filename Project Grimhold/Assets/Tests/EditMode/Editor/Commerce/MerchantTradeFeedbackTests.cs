using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

public class MerchantTradeFeedbackTests
{
    private static readonly LootId Potion = new LootId("CON_HEALTH_POTION");
    private static readonly LootId Hat = new LootId("placeholder_helmet");

    private LootDefinition _potion;
    private LootDefinition _hat;

    [SetUp]
    public void SetUp()
    {
        _potion = MerchantTestContent.CreateDefinition(Potion.Value, buyValue: 30, sellValue: 20);
        _hat = MerchantTestContent.CreateDefinition(Hat.Value, buyValue: 10, sellValue: 5);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(_potion);
        Object.DestroyImmediate(_hat);
    }

    [Test]
    public void InsufficientCurrency_NamesTheShortfall()
    {
        string message = Describe(projectedCurrency: -40, new MerchantTradeBlock(MerchantTradeBlockReason.InsufficientCurrency));

        Assert.That(message, Is.EqualTo("Oro insuficiente: te faltan 40 Oro"));
    }

    [TestCase(MerchantTradeBlockReason.CapacityExceeded, "Inventario lleno: libera espacio en el Inventario para recibir los objetos.")]
    [TestCase(MerchantTradeBlockReason.SubmissionInFlight, "Transacción en curso…")]
    [TestCase(MerchantTradeBlockReason.Overflow, "Valores fuera de rango")]
    [TestCase(MerchantTradeBlockReason.EmptyDraft, "Agrega objetos a la transacción")]
    public void TradeWideBlocks_HaveTheirMessage(MerchantTradeBlockReason reason, string expected)
    {
        Assert.That(Describe(0, new MerchantTradeBlock(reason)), Is.EqualTo(expected));
    }

    [Test]
    public void InsufficientStock_NamesThePurchasedItem()
    {
        string message = Describe(0, new MerchantTradeBlock(MerchantTradeBlockReason.InsufficientStock, Potion));

        Assert.That(message, Is.EqualTo("Stock insuficiente: CON_HEALTH_POTION"));
    }

    [Test]
    public void InsufficientOwnedUnits_NamesTheSoldItem()
    {
        string message = Describe(0, new MerchantTradeBlock(MerchantTradeBlockReason.InsufficientOwnedUnits, Hat));

        Assert.That(message, Is.EqualTo("Unidades no disponibles: placeholder_helmet"));
    }

    [Test]
    public void ASaleTheMerchantDoesNotBuy_SaysSo_NotThatItCannotBePurchased()
    {
        string message = Describe(0, new MerchantTradeBlock(MerchantTradeBlockReason.NotSellable, Hat));

        Assert.That(message, Is.EqualTo("Este mercader no compra este objeto: placeholder_helmet"));
        Assert.That(message, Does.Not.Contain("compra:").And.Not.Contain("para compra"));
    }

    [Test]
    public void TheRejectedByProfileResult_SaysWhatToCheckAndThatTheCartIsKept()
    {
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.RejectedByProfile),
            Is.EqualTo("La transacción no se pudo aplicar. Comprueba que tienes Oro, objetos y espacio suficientes y confirma de nuevo."));
    }

    [Test]
    public void TheInventoryFullResult_UsesTheSameTextAsTheGemOperations() =>
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.InventoryFull),
            Is.EqualTo("Inventario lleno: libera espacio en el Inventario para recibir las gemas."));

    [Test]
    public void TheMigrationResult_UsesNoInternalJargon() =>
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.MigrationRequired),
            Is.EqualTo("Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo."));

    [Test]
    public void StockExhausted_NamesTheGem_WhenExactlyOneWeeklyGemIsInTheCart()
    {
        MerchantShopViewModel view = ViewWithWeeklyGems(Potion);

        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.StockExhausted, view),
            Is.EqualTo("Se agotó el stock semanal de CON_HEALTH_POTION; revisa tu carrito"));
    }

    [Test]
    public void StockExhausted_DoesNotGuess_WhenSeveralWeeklyGemsOrNoneAreInTheCart()
    {
        string generic = "Se agotó el stock semanal de una gema; revisa tu carrito";

        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.StockExhausted, ViewWithWeeklyGems(Potion, Hat)), Is.EqualTo(generic));
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.StockExhausted, ViewWithWeeklyGems()), Is.EqualTo(generic));
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.StockExhausted), Is.EqualTo(generic));
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.StockExhausted, null), Is.EqualTo(generic));
    }

    [Test]
    public void StockExhausted_AtTheGeneralMerchant_NeverTalksAboutGems()
    {
        var merchant = new List<MerchantShopRowViewModel>
        {
            new(_potion, Potion, true, 30, 0, 1, 30, false, 1, isWeekly: true), new(_hat, Hat, true, 30, 0, 1, 30, false, 1, isWeekly: true)
        };
        var view = new MerchantShopViewModel(true, 100, 100, 0, 0, 0, 1, 1, 10, true, false, false,
            new MerchantTradeBlock[0], merchant, new List<MerchantShopRowViewModel>(), TownMerchantType.General);

        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.StockExhausted, view),
            Is.EqualTo("Se agotó el stock semanal de un objeto; revisa tu carrito"));
    }

    [Test]
    public void WeeklyStockLine_SaysWhatRemainsAndWhenItResets()
    {
        var row = new MerchantShopRowViewModel(_potion, Potion, true, 30, 2, 0, 0, true, 2, isWeekly: true);
        var exhausted = new MerchantShopRowViewModel(_potion, Potion, true, 30, 0, 0, 0, false, 0, isWeekly: true);
        var permanent = new MerchantShopRowViewModel(_potion, Potion, true, 30, 2, 0, 0, true, 2);

        Assert.That(MerchantTradeFeedback.DescribeWeeklyStock(row, "5d 1h 2m"),
            Is.EqualTo("Stock semanal: quedan 2. Se renueva el lunes a las 00:00 UTC (en 5d 1h 2m)."));
        Assert.That(MerchantTradeFeedback.DescribeWeeklyStock(row, string.Empty),
            Is.EqualTo("Stock semanal: quedan 2. Se renueva el lunes a las 00:00 UTC."));
        Assert.That(MerchantTradeFeedback.DescribeWeeklyStock(exhausted, "5d 1h 2m"),
            Is.EqualTo("Stock semanal agotado. Se renueva el lunes a las 00:00 UTC (en 5d 1h 2m)."));
        Assert.That(MerchantTradeFeedback.DescribeWeeklyStock(permanent, "5d 1h 2m"), Is.Empty);
    }

    [Test]
    public void BuybackRule_ExplainsHowTheRepurchasePriceIsSet_OnlyForABuybackRow()
    {
        var buyback = new MerchantShopRowViewModel(_potion, Potion, true, 45, 1, 0, 0, true, 1, buybackEntryId: "entry-1");
        var stock = new MerchantShopRowViewModel(_potion, Potion, true, 30, 2, 0, 0, true, 2);

        Assert.That(MerchantTradeFeedback.DescribeBuybackRule(buyback),
            Is.EqualTo("Recompra: pagas 1,5 veces el Oro que recibiste al venderlo, redondeado hacia arriba por unidad."));
        Assert.That(MerchantTradeFeedback.DescribeBuybackRule(stock), Is.Empty);
    }

    [Test]
    public void BuybackRule_QuotesTheMultiplierThatThePricingConfigurationUses()
    {
        var config = UnityEditor.AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>("Assets/Scriptable Objects/Commerce/TownCommerceConfiguration.asset");

        Assert.That(config, Is.Not.Null);
        Assert.That(MerchantTradeFeedback.BuybackPriceMultiplier, Is.EqualTo(config.BuybackPriceMultiplier));
    }

    [TestCase(MerchantTradeBlockReason.UnknownItem, "Objeto inválido: missing")]
    [TestCase(MerchantTradeBlockReason.NotPurchasable, "Objeto no disponible para compra: missing")]
    public void InvalidItemOrConfiguration_NamesTheLoot(MerchantTradeBlockReason reason, string expected)
    {
        Assert.That(Describe(0, new MerchantTradeBlock(reason, new LootId("missing"))), Is.EqualTo(expected));
    }

    [Test]
    public void EveryBlockReason_HasADedicatedMessage()
    {
        foreach (MerchantTradeBlockReason reason in Enum.GetValues(typeof(MerchantTradeBlockReason)))
        {
            string message = Describe(0, new MerchantTradeBlock(reason));
            Assert.That(message, Is.Not.Empty.And.Not.EqualTo("Transacción no disponible"), reason.ToString());
        }
    }

    [Test]
    public void InFlight_IsThePrimaryBlockOverAnyOther()
    {
        MerchantShopViewModel view = View(0,
            new MerchantTradeBlock(MerchantTradeBlockReason.CapacityExceeded),
            new MerchantTradeBlock(MerchantTradeBlockReason.SubmissionInFlight));

        Assert.That(MerchantTradeFeedback.DescribePrimaryBlock(view), Is.EqualTo("Transacción en curso…"));
    }

    [Test]
    public void CurrencyOutranksCapacityAndEmptyDraft()
    {
        Assert.That(MerchantTradeFeedback.TryGetPrimaryBlock(new[]
        {
            new MerchantTradeBlock(MerchantTradeBlockReason.EmptyDraft),
            new MerchantTradeBlock(MerchantTradeBlockReason.CapacityExceeded),
            new MerchantTradeBlock(MerchantTradeBlockReason.InsufficientCurrency)
        }, out MerchantTradeBlock primary), Is.True);

        Assert.That(primary.Reason, Is.EqualTo(MerchantTradeBlockReason.InsufficientCurrency));
    }

    [Test]
    public void NoBlock_HasNoMessage()
    {
        Assert.That(MerchantTradeFeedback.TryGetPrimaryBlock(Array.Empty<MerchantTradeBlock>(), out _), Is.False);
        Assert.That(MerchantTradeFeedback.DescribePrimaryBlock(View(0)), Is.Empty);
    }

    [Test]
    public void UnavailableTrade_SaysSo()
    {
        Assert.That(MerchantTradeFeedback.DescribePrimaryBlock(MerchantShopViewModel.Unavailable), Is.EqualTo("Comercio no disponible"));
    }

    [Test]
    public void EveryTransactionResult_HasAMessage()
    {
        foreach (MerchantTransactionResult result in Enum.GetValues(typeof(MerchantTransactionResult)))
        {
            Assert.That(MerchantTradeFeedback.DescribeResult(result), Is.Not.Empty, result.ToString());
        }
    }

    private MerchantShopViewModel ViewWithWeeklyGems(params LootId[] inCart)
    {
        var merchant = new List<MerchantShopRowViewModel>();
        foreach (LootId id in inCart)
            merchant.Add(new MerchantShopRowViewModel(id == Potion ? _potion : _hat, id, true, 30, 0, 1, 30, false, 1, isWeekly: true));
        return new MerchantShopViewModel(true, 100, 100, 0, 0, 0, 1, 1, 10, true, false, false,
            new MerchantTradeBlock[0], merchant, new List<MerchantShopRowViewModel>(), TownMerchantType.Arcanist);
    }

    private string Describe(long projectedCurrency, MerchantTradeBlock block) =>
        MerchantTradeFeedback.Describe(block, View(projectedCurrency, block));

    private MerchantShopViewModel View(long projectedCurrency, params MerchantTradeBlock[] blocks)
    {
        var merchant = new List<MerchantShopRowViewModel>
        {
            new MerchantShopRowViewModel(_potion, Potion, true, 30, 3, 0, 0, true, 3)
        };
        var inventory = new List<MerchantShopRowViewModel>
        {
            new MerchantShopRowViewModel(_hat, Hat, false, 5, 1, 0, 0, true, 1)
        };

        return new MerchantShopViewModel(
            true, 100, projectedCurrency, 0, 0, 0, 1, 1, 10, true, false, blocks.Length == 0, blocks, merchant, inventory);
    }
}

using System.Collections.Generic;

/// <summary>
/// Presentation messages of the merchant trade. It picks the main block of an already computed
/// <see cref="MerchantShopViewModel"/> and names it for the player; it decides no rule and the
/// messages are never read back as domain state.
/// </summary>
public static class MerchantTradeFeedback
{
    // Most actionable first: the in-flight state explains every other disabled control.
    private static readonly MerchantTradeBlockReason[] Priority =
    {
        MerchantTradeBlockReason.SubmissionInFlight,
        MerchantTradeBlockReason.BuybackMustBeAlone,
        MerchantTradeBlockReason.InsufficientCurrency,
        MerchantTradeBlockReason.CapacityExceeded,
        MerchantTradeBlockReason.InsufficientStock,
        MerchantTradeBlockReason.InsufficientOwnedUnits,
        MerchantTradeBlockReason.UnknownItem,
        MerchantTradeBlockReason.NotPurchasable,
        MerchantTradeBlockReason.NotSellable,
        MerchantTradeBlockReason.Overflow,
        MerchantTradeBlockReason.EmptyDraft
    };

    /// <summary>The block shown to the player, when the preview has any.</summary>
    public static bool TryGetPrimaryBlock(IReadOnlyList<MerchantTradeBlock> blocks, out MerchantTradeBlock primary)
    {
        primary = default;
        if (blocks == null)
        {
            return false;
        }

        foreach (MerchantTradeBlockReason reason in Priority)
        {
            foreach (MerchantTradeBlock block in blocks)
            {
                if (block.Reason == reason)
                {
                    primary = block;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Message of the main block of the view model, or empty when Confirm is allowed.</summary>
    public static string DescribePrimaryBlock(MerchantShopViewModel viewModel)
    {
        if (viewModel == null || !viewModel.IsAvailable)
        {
            return "Comercio no disponible";
        }

        return TryGetPrimaryBlock(viewModel.Blocks, out MerchantTradeBlock block)
            ? Describe(block, viewModel)
            : string.Empty;
    }

    public static string Describe(MerchantTradeBlock block, MerchantShopViewModel viewModel)
    {
        string item = FindItemName(block, viewModel);
        return block.Reason switch
        {
            MerchantTradeBlockReason.SubmissionInFlight => "Transacción en curso…",
            MerchantTradeBlockReason.BuybackMustBeAlone => "La recompra se confirma por separado",
            MerchantTradeBlockReason.InsufficientCurrency =>
                $"Oro insuficiente: te faltan {viewModel?.CurrencyShortfall ?? 0} Oro",
            MerchantTradeBlockReason.CapacityExceeded => "Inventario lleno: libera espacio en el Inventario para recibir los objetos.",
            MerchantTradeBlockReason.InsufficientStock => WithItem("Stock insuficiente", item),
            MerchantTradeBlockReason.InsufficientOwnedUnits => WithItem("Unidades no disponibles", item),
            MerchantTradeBlockReason.UnknownItem => WithItem("Objeto inválido", item),
            MerchantTradeBlockReason.NotPurchasable => WithItem("Objeto no disponible para compra", item),
            MerchantTradeBlockReason.NotSellable => WithItem("Este mercader no compra este objeto", item),
            MerchantTradeBlockReason.Overflow => "Valores fuera de rango",
            MerchantTradeBlockReason.EmptyDraft => "Agrega objetos a la transacción",
            _ => "No se puede completar esta transacción. Revisa el carrito."
        };
    }

    /// <summary>
    /// Explains a weekly gem offer: what is left of its weekly stock and when the stock resets (every Monday 00:00 UTC, Doc 23 section 11).
    /// Empty for a row that is not a weekly offer. <paramref name="countdown"/> is the shop's own rotation countdown, when it has one.
    /// </summary>
    public static string DescribeWeeklyStock(MerchantShopRowViewModel row, string countdown)
    {
        if (!row.IsWeekly) return string.Empty;
        string reset = "Se renueva el lunes a las 00:00 UTC" + (string.IsNullOrEmpty(countdown) ? "." : $" (en {countdown}).");
        return (row.IsExhausted ? "Stock semanal agotado. " : $"Stock semanal: quedan {row.Available}. ") + reset;
    }

    /// <summary>
    /// The one weekly gem in the cart, by name; null when the cart has none or several, because the server does not say which offer ran out
    /// and the message must not guess.
    /// </summary>
    private static string SingleWeeklyGemInCart(MerchantShopViewModel viewModel)
    {
        if (viewModel == null) return null;
        MerchantShopRowViewModel found = default;
        int count = 0;
        foreach (MerchantShopRowViewModel row in viewModel.MerchantRows)
        {
            if (!row.IsWeekly || row.DraftAmount <= 0) continue;
            found = row;
            count++;
        }

        if (count != 1) return null;
        return found.Definition != null && !string.IsNullOrWhiteSpace(found.Definition.DisplayName) ? found.Definition.DisplayName : found.LootId.Value;
    }

    /// <summary>The factor of the repurchase price the backend applies (<c>buybackPriceMultiplier</c> of commerceConfig.json, applied as ceil(unit sale value x factor)); a test pins it to the pricing configuration.</summary>
    public const float BuybackPriceMultiplier = 1.5f;

    /// <summary>How the price of a repurchase row is set; empty for any other row.</summary>
    public static string DescribeBuybackRule(MerchantShopRowViewModel row)
    {
        if (!row.IsBuyback) return string.Empty;
        string factor = BuybackPriceMultiplier.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');
        return $"Recompra: pagas {factor} veces el Oro que recibiste al venderlo, redondeado hacia arriba por unidad.";
    }

    public static string DescribeResult(MerchantTransactionResult result) => DescribeResult(result, null);

    public static string DescribeResult(MerchantTransactionResult result, MerchantShopViewModel viewModel) => result switch
    {
        MerchantTransactionResult.Success => "Transacción completada",
        MerchantTransactionResult.AlreadyApplied => "Transacción ya aplicada",
        MerchantTransactionResult.RejectedByMerchant => "El comerciante rechazó la transacción",
        MerchantTransactionResult.RejectedByProfile =>
            "La transacción no se pudo aplicar. Comprueba que tienes Oro, objetos y espacio suficientes y confirma de nuevo.",
        MerchantTransactionResult.PersistenceFailed => "No se pudo guardar la transacción",
        MerchantTransactionResult.SubmissionFailed => "No se pudo enviar la transacción",
        MerchantTransactionResult.NoResponse => "Sin respuesta del comerciante; puedes reintentar",
        MerchantTransactionResult.RotationExpired => "La rotación semanal ha cambiado. Por favor reconfirma tu carrito.",
        MerchantTransactionResult.StockExhausted =>
            $"Se agotó el stock semanal de {SingleWeeklyGemInCart(viewModel) ?? (CartHasNecklace(viewModel) || viewModel is { IsAvailable: true } && viewModel.MerchantType != TownMerchantType.Arcanist ? "un objeto" : "una gema")}; revisa tu carrito",
        MerchantTransactionResult.InventoryFull => CartHasNecklace(viewModel)
            ? "Inventario lleno: libera espacio en el Inventario para recibir los objetos."
            : "Inventario lleno: libera espacio en el Inventario para recibir las gemas.",
        MerchantTransactionResult.MigrationRequired =>
            "Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo.",
        MerchantTransactionResult.ItemNotOffered => CartHasNecklace(viewModel)
            ? "Un objeto del carrito ya no está en oferta; revisa tu carrito"
            : "Una gema del carrito ya no está en oferta; revisa tu carrito",
        _ => string.Empty
    };

    /// <summary>
    /// True when a merchant row of the cart (a purchase or a buy-back) is a necklace. The Arcanist's weekly offers are gems and one
    /// necklace: a cart that holds a necklace, alone or beside gems, is explained with "objeto" and never with "gema". A gem-only cart,
    /// and a result described without a view, keep the gem wording.
    /// </summary>
    private static bool CartHasNecklace(MerchantShopViewModel viewModel)
    {
        if (viewModel == null) return false;
        foreach (MerchantShopRowViewModel row in viewModel.MerchantRows)
            if (row.DraftAmount > 0 && row.Definition != null && row.Definition.Category == LootCategory.Necklace) return true;
        return false;
    }

    private static string WithItem(string message, string item) =>
        string.IsNullOrEmpty(item) ? message : $"{message}: {item}";

    private static string FindItemName(MerchantTradeBlock block, MerchantShopViewModel viewModel)
    {
        if (viewModel == null || !block.LootId.IsValid)
        {
            return string.Empty;
        }

        // Purchase blocks name merchant rows and sale blocks Inventory rows.
        bool fromStock = block.Reason != MerchantTradeBlockReason.InsufficientOwnedUnits && block.Reason != MerchantTradeBlockReason.NotSellable;
        IReadOnlyList<MerchantShopRowViewModel> rows = fromStock ? viewModel.MerchantRows : viewModel.InventoryRows;
        foreach (MerchantShopRowViewModel row in rows)
        {
            if (row.LootId == block.LootId)
            {
                return row.Definition != null && !string.IsNullOrWhiteSpace(row.Definition.DisplayName)
                    ? row.Definition.DisplayName
                    : row.LootId.Value;
            }
        }

        return block.LootId.Value;
    }
}

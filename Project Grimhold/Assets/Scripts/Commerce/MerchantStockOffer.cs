/// <summary>
/// One finite-or-unlimited offer of the General merchant's backend shop state (TASK-365 S5): the server's weekly stock per player and the
/// units this player can still buy. <see cref="MerchantStockItem.UnlimitedQuantity"/> means no limit.
/// </summary>
public readonly struct MerchantStockOffer
{
    public LootId LootId { get; }
    public int Stock { get; }
    public int RemainingStock { get; }
    public bool IsUnlimited => RemainingStock == MerchantStockItem.UnlimitedQuantity;

    public MerchantStockOffer(LootId lootId, int stock, int remainingStock)
    {
        LootId = lootId;
        Stock = stock;
        RemainingStock = remainingStock < MerchantStockItem.UnlimitedQuantity ? 0 : remainingStock;
    }
}

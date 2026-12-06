/// <summary>
/// One gem offer of the backend shop state (TASK-350, S6). Price and stock are the server's; the client never derives them.
/// <see cref="RemainingStock"/> is per player and resets with the week; rotating offers are the weekly ones.
/// </summary>
public readonly struct MerchantGemOffer
{
    public LootId LootId { get; }
    public bool IsRotating { get; }
    public int BuyPrice { get; }
    public int SellPrice { get; }
    public int Stock { get; }
    public int RemainingStock { get; }
    public bool IsExhausted => RemainingStock <= 0;

    public MerchantGemOffer(LootId lootId, bool isRotating, int buyPrice, int sellPrice, int stock, int remainingStock)
    {
        LootId = lootId;
        IsRotating = isRotating;
        BuyPrice = buyPrice;
        SellPrice = sellPrice;
        Stock = stock;
        RemainingStock = remainingStock < 0 ? 0 : remainingStock;
    }
}

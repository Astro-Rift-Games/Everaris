/// <summary>Outcome of loading the General merchant's stock: a failed load carries an empty book, never a stale one.</summary>
public readonly struct MerchantStockOfferLoad
{
    public bool Success { get; }
    public MerchantStockOfferBook Book { get; }

    public MerchantStockOfferLoad(bool success, MerchantStockOfferBook book)
    {
        Success = success;
        Book = book ?? MerchantStockOfferBook.Empty;
    }
}

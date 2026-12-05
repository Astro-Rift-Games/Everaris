/// <summary>Outcome of loading the gem offers: a failed load carries an empty book, never a stale one.</summary>
public readonly struct MerchantGemOfferLoad
{
    public bool Success { get; }
    public MerchantGemOfferBook Book { get; }

    public MerchantGemOfferLoad(bool success, MerchantGemOfferBook book)
    {
        Success = success;
        Book = book ?? MerchantGemOfferBook.Empty;
    }
}

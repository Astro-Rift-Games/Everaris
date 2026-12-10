using System.Threading.Tasks;

/// <summary>Loads the weekly stock the backend shows the General merchant's player. It never throws: a failure is a failed load.</summary>
public interface IMerchantStockOfferSource
{
    Task<MerchantStockOfferLoad> LoadAsync();
}

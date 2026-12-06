using System.Threading.Tasks;

/// <summary>Loads the gem offers the backend shows the Arcanist's player. It never throws: a failure is a failed load.</summary>
public interface IMerchantGemOfferSource
{
    Task<MerchantGemOfferLoad> LoadAsync();
}

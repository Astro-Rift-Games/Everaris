using System;
using System.Threading.Tasks;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Reads the General merchant's weekly stock per player from the backend shop state. The fetch is injected so the source stays testable;
/// <see cref="CreateRemote"/> composes the real one from the application's backend configuration and session token.
/// </summary>
public sealed class MerchantStockOfferSource : IMerchantStockOfferSource
{
    public const string GeneralMerchant = "general";

    private readonly Func<Task<(bool success, ShopStateData data, BackendError error)>> _fetch;

    public MerchantStockOfferSource(Func<Task<(bool success, ShopStateData data, BackendError error)>> fetch)
    {
        _fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
    }

    /// <summary>The real source, or null when the backend is not configured (the shop then keeps the merchant's own stock).</summary>
    public static MerchantStockOfferSource CreateRemote()
    {
        BackendConfiguration config = BackendConfigurationProvider.Resolve();
        if (config == null) return null;
        return new MerchantStockOfferSource(() =>
            InventoryClient.GetShopStateAsync(config, ApplicationAuthContext.Instance?.Token, GeneralMerchant));
    }

    public async Task<MerchantStockOfferLoad> LoadAsync()
    {
        try
        {
            (bool success, ShopStateData data, BackendError error) response = await _fetch();
            if (response.success) return new MerchantStockOfferLoad(true, MerchantStockOfferBook.FromState(response.data));
            if (response.error.error == BackendErrorUtility.Unauthorized) ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            Debug.LogWarning($"[MerchantStockOfferSource] The weekly stock could not be loaded: {response.error.error}");
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[MerchantStockOfferSource] The weekly stock could not be loaded: {exception.Message}");
        }

        return new MerchantStockOfferLoad(false, MerchantStockOfferBook.Empty);
    }
}

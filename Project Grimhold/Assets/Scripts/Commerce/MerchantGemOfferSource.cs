using System;
using System.Threading.Tasks;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Reads the Arcanist's gem offers from the backend shop state. The fetch is injected so the source stays testable;
/// <see cref="CreateRemote"/> composes the real one from the application's backend configuration and session token.
/// </summary>
public sealed class MerchantGemOfferSource : IMerchantGemOfferSource
{
    public const string ArcanistMerchant = "arcanist";

    private readonly Func<Task<(bool success, ShopStateData data, BackendError error)>> _fetch;

    public MerchantGemOfferSource(Func<Task<(bool success, ShopStateData data, BackendError error)>> fetch)
    {
        _fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
    }

    /// <summary>The real source, or null when the backend is not configured (the shop then simply has no gem offers).</summary>
    public static MerchantGemOfferSource CreateRemote()
    {
        BackendConfiguration config = BackendConfigurationProvider.Resolve();
        if (config == null) return null;
        return new MerchantGemOfferSource(() =>
            InventoryClient.GetShopStateAsync(config, ApplicationAuthContext.Instance?.Token, ArcanistMerchant));
    }

    public async Task<MerchantGemOfferLoad> LoadAsync()
    {
        try
        {
            (bool success, ShopStateData data, BackendError error) response = await _fetch();
            if (response.success) return new MerchantGemOfferLoad(true, MerchantGemOfferBook.FromState(response.data));
            if (response.error.error == BackendErrorUtility.Unauthorized) ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            Debug.LogWarning($"[MerchantGemOfferSource] The gem offers could not be loaded: {response.error.error}");
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[MerchantGemOfferSource] The gem offers could not be loaded: {exception.Message}");
        }

        return new MerchantGemOfferLoad(false, MerchantGemOfferBook.Empty);
    }
}

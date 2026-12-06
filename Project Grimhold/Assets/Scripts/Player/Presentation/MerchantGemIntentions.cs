using System;
using System.Threading.Tasks;

/// <summary>What the Gemas tab may ask for; the presenter-owned implementation talks to the gem sessions.</summary>
public interface IMerchantGemIntentions
{
    MerchantGemViewModel Current { get; }
    event Action<MerchantGemViewModel> Changed;
    void SelectMode(MerchantGemOperation operation);
    /// <summary>Toggles the gem (fusion) or selects the piece (extraction, removal) at the row index.</summary>
    void SelectItem(int index);
    /// <summary>Asks for the operation, confirms it, or resends an unconfirmed one, depending on <see cref="MerchantGemViewModel.Primary"/>.</summary>
    Task PrimaryAsync();
    void Cancel();
}

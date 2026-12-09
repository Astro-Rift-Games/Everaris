using System.Collections.Generic;

/// <summary>
/// A mission claim sent to the backend whose outcome is not yet known (FIX-104 N1). It is persisted with the mission in the local save:
/// the backend may already hold the claim and have consumed the delivered units, so the same request (transaction id, claim key, window
/// and delivery) is resumed until the backend answers, and nothing that synchronizes or reconciles may reopen the contract meanwhile.
/// </summary>
public sealed class PendingMissionClaim
{
    public string TransactionId { get; }
    public string ClaimKey { get; }
    /// <summary>The rotation window of <see cref="ClaimKey"/>, stamped on the contract when the claim closes.</summary>
    public string WindowId { get; }
    public IReadOnlyList<MissionDeliveryLine> Delivery { get; }

    public PendingMissionClaim(string transactionId, string claimKey, string windowId, IReadOnlyList<MissionDeliveryLine> delivery)
    {
        TransactionId = transactionId ?? string.Empty;
        ClaimKey = claimKey ?? string.Empty;
        WindowId = windowId ?? string.Empty;
        Delivery = delivery != null ? new List<MissionDeliveryLine>(delivery).AsReadOnly() : new List<MissionDeliveryLine>().AsReadOnly();
    }

    public bool IsValid => !string.IsNullOrEmpty(TransactionId) && !string.IsNullOrEmpty(ClaimKey);
}

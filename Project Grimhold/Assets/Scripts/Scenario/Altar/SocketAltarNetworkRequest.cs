using Fusion;

/// <summary>
/// The request the Altar accepted, stored in its replicated state while the ritual runs (TASK-349 S3, S6). Besides the request it
/// pins what State Authority read at acceptance (the catalog index and unit record of the target and of the sacrifice) so the
/// completion fails, without cost, if the player moved or changed those pieces during the five seconds: the ritual consumes
/// exactly what was accepted. Nothing here comes from the client except the request itself.
/// </summary>
public struct SocketAltarNetworkRequest : INetworkStruct
{
    public NetworkBool IsSet;
    public NetworkBool TargetIsEquipped;
    /// <summary>Backpack slot of the target, or the <see cref="EquipmentSlot"/> value when it is equipped.</summary>
    public int TargetSlot;
    public int Payment;
    public int SacrificeSlot;
    public int TargetCatalogIndexPlusOne;
    public int TargetWord0;
    public int TargetWord1;
    public int SacrificeCatalogIndexPlusOne;
    public int SacrificeWord0;
    public int SacrificeWord1;

    public static SocketAltarNetworkRequest Create(in SocketAltarRitualRequest request, int targetCatalogIndexPlusOne,
        in EquipmentUnitNetworkData targetRecord, int sacrificeCatalogIndexPlusOne, in EquipmentUnitNetworkData sacrificeRecord) => new()
    {
        IsSet = true,
        TargetIsEquipped = request.TargetIsEquipped,
        TargetSlot = request.TargetIsEquipped ? (int)request.EquippedSlot : request.TargetSlot,
        Payment = (int)request.Payment,
        SacrificeSlot = request.SacrificeSlot,
        TargetCatalogIndexPlusOne = targetCatalogIndexPlusOne,
        TargetWord0 = targetRecord.Word0,
        TargetWord1 = targetRecord.Word1,
        SacrificeCatalogIndexPlusOne = sacrificeCatalogIndexPlusOne,
        SacrificeWord0 = sacrificeRecord.Word0,
        SacrificeWord1 = sacrificeRecord.Word1
    };

    /// <summary>The stored request; false for the empty value and for a corrupted one.</summary>
    public readonly bool TryRead(out SocketAltarRitualRequest request)
    {
        request = default;
        return IsSet && SocketAltarRitualRequest.TryCreate(TargetIsEquipped, TargetSlot, Payment, SacrificeSlot, out request);
    }

    /// <summary>True when the pieces now in the target and sacrifice slots are the ones read at acceptance.</summary>
    public readonly bool PinsMatch(int targetCatalogIndexPlusOne, in EquipmentUnitNetworkData targetRecord, int sacrificeCatalogIndexPlusOne,
        in EquipmentUnitNetworkData sacrificeRecord) =>
        TargetCatalogIndexPlusOne == targetCatalogIndexPlusOne && TargetWord0 == targetRecord.Word0 && TargetWord1 == targetRecord.Word1 &&
        SacrificeCatalogIndexPlusOne == sacrificeCatalogIndexPlusOne && SacrificeWord0 == sacrificeRecord.Word0 &&
        SacrificeWord1 == sacrificeRecord.Word1;
}

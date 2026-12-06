/// <summary>
/// The verdict of validating a socket Altar unlock without committing it: the failure, the resolved cost row (for the preview)
/// and the record the target would hold. <see cref="Cost"/> is resolved once the target and its ordinal are known, so a failed
/// payment still reports what was missing; <see cref="UpgradedRecord"/> is the zero record unless <see cref="Failure"/> is None.
/// </summary>
public readonly struct SocketAltarEvaluation
{
    public readonly SocketAltarFailure Failure;
    public readonly SocketAltarCost Cost;
    public readonly EquipmentUnitNetworkData UpgradedRecord;

    public SocketAltarEvaluation(SocketAltarFailure failure, SocketAltarCost cost, in EquipmentUnitNetworkData upgradedRecord)
    {
        Failure = failure;
        Cost = cost;
        UpgradedRecord = upgradedRecord;
    }
}

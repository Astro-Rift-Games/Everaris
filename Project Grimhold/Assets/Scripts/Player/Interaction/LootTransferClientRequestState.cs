/// <summary>
/// Tracks one legitimate Input Authority request in flight and advances sequence only after accepted transport.
/// </summary>
public sealed class LootTransferClientRequestState
{
    private uint _lastSentSequence;
    private bool _hasInFlight;
    private LootTransferRequestIdentity _expected;

    public bool HasInFlight => _hasInFlight;

    public bool TryCreateCandidate(
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode,
        out LootTransferRequestIdentity identity) =>
        TryCreateCandidateCore(sourceId, destinationId, catalogIndex, quantityMode, -1, -1, out identity);

    public bool TryCreateCandidate(
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode,
        int sourceInventorySlotIndex,
        int expectedInventoryRevision,
        out LootTransferRequestIdentity identity)
    {
        identity = default;
        return LootTransferRequest.IsValidInventorySlotAddress(sourceInventorySlotIndex, expectedInventoryRevision) &&
            TryCreateCandidateCore(sourceId, destinationId, catalogIndex, quantityMode,
                sourceInventorySlotIndex, expectedInventoryRevision, out identity);
    }

    public bool TryCreateUnitCandidate(
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        int sourceUnitIndex,
        EquipmentUnitNetworkData expectedRecord,
        out LootTransferRequestIdentity identity)
    {
        identity = default;
        if (!LootTransferRequest.IsValidSourceUnitAddress(sourceUnitIndex) ||
            !TryCreateCandidateCore(sourceId, destinationId, catalogIndex, LootTransferQuantityMode.SingleUnit,
                -1, -1, out LootTransferRequestIdentity plain))
            return false;
        identity = LootTransferRequestIdentity.ForSourceUnit(plain.RequestSequence, sourceId, destinationId,
            catalogIndex, LootTransferQuantityMode.SingleUnit, sourceUnitIndex, expectedRecord);
        return true;
    }

    private bool TryCreateCandidateCore(
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode,
        int sourceInventorySlotIndex,
        int expectedInventoryRevision,
        out LootTransferRequestIdentity identity)
    {
        identity = default;
        if (_hasInFlight || sourceId.Value == 0 || destinationId.Value == 0 ||
            sourceId == destinationId || catalogIndex < 0 ||
            (quantityMode != LootTransferQuantityMode.SingleUnit &&
             quantityMode != LootTransferQuantityMode.FullStack))
        {
            return false;
        }

        uint sequence = unchecked(_lastSentSequence + 1);
        if (sequence == 0)
        {
            sequence = 1;
        }

        identity = new LootTransferRequestIdentity(
            sequence,
            sourceId,
            destinationId,
            catalogIndex,
            quantityMode,
            sourceInventorySlotIndex,
            expectedInventoryRevision);
        return true;
    }

    public void MarkSent(in LootTransferRequestIdentity identity)
    {
        _lastSentSequence = identity.RequestSequence;
        _expected = identity;
        _hasInFlight = true;
    }

    public bool TryRelease(uint requestSequence, out LootTransferRequestIdentity expected)
    {
        expected = _expected;
        if (!_hasInFlight || requestSequence != _expected.RequestSequence)
        {
            return false;
        }

        _hasInFlight = false;
        _expected = default;
        return true;
    }

    public bool TryGetExpected(out LootTransferRequestIdentity expected)
    {
        expected = _expected;
        return _hasInFlight;
    }

    public void Reset()
    {
        _lastSentSequence = 0;
        _hasInFlight = false;
        _expected = default;
    }
}

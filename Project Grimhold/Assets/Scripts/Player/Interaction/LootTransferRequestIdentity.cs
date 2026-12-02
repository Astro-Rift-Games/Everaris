using System;

/// <summary>
/// Compact identity used by the local transport queue and bounded idempotency cache.
/// </summary>
public readonly struct LootTransferRequestIdentity : IEquatable<LootTransferRequestIdentity>
{
    public uint RequestSequence { get; }
    public EntityId SourceId { get; }
    public EntityId DestinationId { get; }
    public int CatalogIndex { get; }
    public LootTransferQuantityMode QuantityMode { get; }
    public int SourceInventorySlotIndex { get; }
    public int ExpectedInventoryRevision { get; }
    public int SourceUnitIndex { get; }
    /// <summary>The two-word record the addressed container unit was observed to hold (compared in full, never truncated).</summary>
    public EquipmentUnitNetworkData SourceUnitRecord { get; }
    public bool HasInventorySlotAddress => SourceInventorySlotIndex != -1 || ExpectedInventoryRevision != -1;
    public bool HasSourceUnitAddress => SourceUnitIndex != -1;

    public LootTransferRequestIdentity(
        uint requestSequence,
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode)
        : this(requestSequence, sourceId, destinationId, catalogIndex, quantityMode, -1, -1)
    {
    }

    public LootTransferRequestIdentity(
        uint requestSequence,
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode,
        int sourceInventorySlotIndex,
        int expectedInventoryRevision)
    {
        SourceInventorySlotIndex = sourceInventorySlotIndex;
        ExpectedInventoryRevision = expectedInventoryRevision;
        SourceUnitIndex = -1;
        SourceUnitRecord = default;
        RequestSequence = requestSequence;
        SourceId = sourceId;
        DestinationId = destinationId;
        CatalogIndex = catalogIndex;
        QuantityMode = quantityMode;
    }

    private LootTransferRequestIdentity(
        uint requestSequence,
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode,
        int sourceUnitIndex,
        EquipmentUnitNetworkData sourceUnitRecord,
        bool _)
        : this(requestSequence, sourceId, destinationId, catalogIndex, quantityMode)
    {
        SourceUnitIndex = sourceUnitIndex;
        SourceUnitRecord = sourceUnitRecord;
    }

    /// <summary>A withdrawal of one addressed container equipment unit.</summary>
    public static LootTransferRequestIdentity ForSourceUnit(
        uint requestSequence,
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode,
        int sourceUnitIndex,
        EquipmentUnitNetworkData sourceUnitRecord) =>
        new(requestSequence, sourceId, destinationId, catalogIndex, quantityMode, sourceUnitIndex, sourceUnitRecord, true);

    /// <summary>
    /// Same withdrawal for a caller that still holds the one-word weapon view. The word widens into its record; a word that
    /// cannot widen (reserved bits) becomes a record that matches no unit, so the request is rejected, never read as plain.
    /// </summary>
    [System.Obsolete("Pass the unit's EquipmentUnitNetworkData record.")]
    public static LootTransferRequestIdentity ForSourceUnit(
        uint requestSequence,
        EntityId sourceId,
        EntityId destinationId,
        int catalogIndex,
        LootTransferQuantityMode quantityMode,
        int sourceUnitIndex,
        WeaponInstanceModifiersNetworkData sourceUnitModifiers) =>
        ForSourceUnit(requestSequence, sourceId, destinationId, catalogIndex, quantityMode, sourceUnitIndex,
            sourceUnitModifiers.TryWiden(out EquipmentUnitNetworkData record, out _)
                ? record
                : EquipmentUnitNetworkData.FromWords(int.MinValue, int.MinValue));

    public bool Equals(LootTransferRequestIdentity other) =>
        RequestSequence == other.RequestSequence &&
        SourceId == other.SourceId &&
        DestinationId == other.DestinationId &&
        CatalogIndex == other.CatalogIndex &&
        QuantityMode == other.QuantityMode &&
        SourceInventorySlotIndex == other.SourceInventorySlotIndex &&
        ExpectedInventoryRevision == other.ExpectedInventoryRevision &&
        SourceUnitIndex == other.SourceUnitIndex &&
        SourceUnitRecord.Equals(other.SourceUnitRecord);

    public override bool Equals(object obj) => obj is LootTransferRequestIdentity other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hashCode = (int)RequestSequence;
            hashCode = (hashCode * 397) ^ SourceId.GetHashCode();
            hashCode = (hashCode * 397) ^ DestinationId.GetHashCode();
            hashCode = (hashCode * 397) ^ CatalogIndex;
            hashCode = (hashCode * 397) ^ (int)QuantityMode;
            hashCode = (hashCode * 397) ^ SourceInventorySlotIndex;
            hashCode = (hashCode * 397) ^ ExpectedInventoryRevision;
            hashCode = (hashCode * 397) ^ SourceUnitIndex;
            hashCode = (hashCode * 397) ^ SourceUnitRecord.Word0;
            return (hashCode * 397) ^ SourceUnitRecord.Word1;
        }
    }

    public static bool operator ==(LootTransferRequestIdentity left, LootTransferRequestIdentity right) => left.Equals(right);
    public static bool operator !=(LootTransferRequestIdentity left, LootTransferRequestIdentity right) => !left.Equals(right);
}

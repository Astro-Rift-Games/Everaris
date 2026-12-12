using System;
using Fusion;

/// <summary>
/// One equipment unit held by a <see cref="NetworkLootContainer"/>: its template, Raid origin and two-word
/// <see cref="EquipmentUnitNetworkData"/> record (ItemInstanceArchitecture section 6.4). Every equipment piece of every kind,
/// plain ones included, is its own unit with its own record (TASK-344 S13); the zero record is a plain unit. A zero key is an
/// empty unit address. The type keeps its original name, which two older fixtures still reference; it no longer means
/// "weapon only".
/// </summary>
public struct ContainerWeaponUnit : INetworkStruct, IEquatable<ContainerWeaponUnit>
{
    private const int OriginBits = 5;
    private const int OriginMask = (1 << OriginBits) - 1;
    private const int CatalogIndexPlusOneBits = 9;
    private const int CatalogIndexPlusOneMask = (1 << CatalogIndexPlusOneBits) - 1;
    private const int EquippedSlotShift = OriginBits + CatalogIndexPlusOneBits;
    private const int EquippedSlotMask = 0xF;

    private int _catalogIndexPlusOneAndOrigin;
    private EquipmentUnitNetworkData _record;

    public bool IsEmpty => _catalogIndexPlusOneAndOrigin == 0;
    public int CatalogIndex => IsEmpty ? -1 : ((_catalogIndexPlusOneAndOrigin >> OriginBits) & CatalogIndexPlusOneMask) - 1;
    public EquipmentSlot EquippedSlot => IsEmpty ? EquipmentSlot.None : (EquipmentSlot)((_catalogIndexPlusOneAndOrigin >> EquippedSlotShift) & EquippedSlotMask);

    /// <summary>The exact record of this unit: sockets, weapon scaling and armor level. Zero for a plain unit.</summary>
    public EquipmentUnitNetworkData Record => _record;

    /// <summary>
    /// The one-word weapon view of <see cref="Record"/>, kept for callers that still read a word. A record the word cannot hold
    /// answers <see cref="WeaponInstanceModifiersNetworkData.Unrepresentable"/>, which never decodes: read <see cref="Record"/>.
    /// </summary>
    [Obsolete("Read Record: the unit holds the two-word record.")]
    public WeaponInstanceModifiersNetworkData Modifiers => WeaponInstanceModifiersNetworkData.FromRecordOrUnrepresentable(_record);

    public RaidLootOrigin Origin
    {
        get
        {
            if (IsEmpty) return default;
            int originSlot = _catalogIndexPlusOneAndOrigin & OriginMask;
            if (originSlot == 0) return RaidLootOrigin.Dungeon;
            RaidParticipantId.TryCreate(originSlot, out RaidParticipantId participantId);
            RaidLootOrigin.TryCreatePlayer(participantId, out RaidLootOrigin origin);
            return origin;
        }
    }

    public static bool TryCreate(int catalogIndex, RaidLootOrigin origin,
        EquipmentUnitNetworkData record, out ContainerWeaponUnit unit) =>
        TryCreate(catalogIndex, origin, record, EquipmentSlot.None, out unit);

    public static bool TryCreate(int catalogIndex, RaidLootOrigin origin,
        EquipmentUnitNetworkData record, EquipmentSlot equippedSlot, out ContainerWeaponUnit unit)
    {
        unit = default;
        if (catalogIndex < 0 || catalogIndex >= RaidLootOriginPackedBuffer.MaximumCatalogEntries || !origin.IsValid)
            return false;
        if (equippedSlot != EquipmentSlot.None && !EquipmentSlotRules.IsValidSlotValue((int)equippedSlot))
            return false;
        int originSlot = origin.IsDungeon ? 0 : origin.PlayerParticipantId.Value;
        if (originSlot > OriginMask) return false;
        unit._catalogIndexPlusOneAndOrigin =
            (((int)equippedSlot & EquippedSlotMask) << EquippedSlotShift) |
            ((catalogIndex + 1) << OriginBits) |
            originSlot;
        unit._record = record;
        return true;
    }

    public bool Equals(ContainerWeaponUnit other) =>
        _catalogIndexPlusOneAndOrigin == other._catalogIndexPlusOneAndOrigin && _record.Equals(other._record);

    public override bool Equals(object obj) => obj is ContainerWeaponUnit other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_catalogIndexPlusOneAndOrigin, _record);
}

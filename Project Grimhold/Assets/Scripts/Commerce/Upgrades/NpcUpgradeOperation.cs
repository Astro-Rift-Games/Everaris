/// <summary>Town NPC upgrade operations (Doc 23 §9, Doc 25 §6; wire names in NpcUpgradeRules.WireName).</summary>
public enum NpcUpgradeOperation
{
    PrimaryScaling,
    /// <summary>Unlocks the next NPC-unlockable gem socket of any socketable piece (wire name unlock_socket).</summary>
    UnlockSocket,
    ArmorLevel
}

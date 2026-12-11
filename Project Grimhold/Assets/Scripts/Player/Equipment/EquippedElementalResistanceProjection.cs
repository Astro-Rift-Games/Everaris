/// <summary>
/// Projects the elemental imbuings of what a player has equipped into <see cref="ElementalResistanceSet"/> (Doc 25 section 10,
/// TASK-348 S4, US-95 T7): an imbued shield, armor piece or necklace gives resistance to its element, as the fixed defensive imbuing
/// resistance. Armor pieces (Helmet, Armor, Gloves, Boots) and the necklace always count while equipped, whatever the Weapon Set
/// (<see cref="GemEffectRules.IsSlotActive"/>); a shield counts only while its Weapon Set is the active one, in either hand, as the
/// shield defense itself does (assumption A3). An imbued weapon never gives resistance: its imbuing is damage.
/// <para>
/// Nothing is replicated for the result: every peer derives the same set from the same replicated unit records. It is cached by
/// equipment revision and active Weapon Set, as <see cref="EquippedGemEffectProjection"/> is, so a steady state costs two
/// comparisons and no allocation. A record whose imbuing cannot be read is an explicit failure with the slot named and is never
/// cached, so it is never mistaken for "no resistance".
/// </para>
/// Not thread safe: one instance per owner.
/// </summary>
public sealed class EquippedElementalResistanceProjection
{
    private bool _hasCache;
    private int _cachedRevision;
    private WeaponSetSlot _cachedActiveSet;
    private ElementalResistanceSet _cached;

    /// <summary>
    /// The resistances for the equipment state identified by <paramref name="equipmentRevision"/> and <paramref name="activeSet"/>.
    /// False with <paramref name="error"/> when a record cannot be read.
    /// </summary>
    public bool TryGet(IEquippedUnitSource source, int equipmentRevision, WeaponSetSlot activeSet,
        out ElementalResistanceSet resistances, out string error)
    {
        if (source == null) throw new System.ArgumentNullException(nameof(source));
        error = null;
        if (_hasCache && _cachedRevision == equipmentRevision && _cachedActiveSet == activeSet)
        {
            resistances = _cached;
            return true;
        }

        _hasCache = false;
        ElementalResistanceSet collected = default;
        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        for (int index = 0; index < slots.Length; index++)
        {
            EquipmentSlot slot = slots[index];
            if (!GemEffectRules.IsSlotActive(slot, activeSet) ||
                !source.TryGetSlotRecord(slot, out EquipmentUnitNetworkData record) || !record.HasImbue ||
                !source.TryGetSlotDefinition(slot, out LootDefinition piece) || !GivesResistance(piece))
            {
                continue;
            }

            if (!record.TryGetImbue(out EquipmentImbue imbue, out string imbueError))
            {
                resistances = default;
                error = $"The {slot} unit record cannot be read for its elemental resistance: {imbueError}";
                return false;
            }

            collected.Add(imbue);
        }

        resistances = collected;
        _cached = collected;
        _cachedRevision = equipmentRevision;
        _cachedActiveSet = activeSet;
        _hasCache = true;
        return true;
    }

    // A weapon keeps its imbuing as damage; only a shield, an armor piece or a necklace turns it into resistance. The necklace is
    // listed on its own: it is equipment but never an armor piece.
    private static bool GivesResistance(LootDefinition piece) =>
        piece != null && (piece.Category == LootCategory.Shield || piece.Category == LootCategory.Necklace ||
                          EquipmentInstance.IsArmorPiece(piece));
}

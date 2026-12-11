/// <summary>Exclusive Equipment assignments for two Weapon Sets, four armor slots and the Necklace.</summary>
public readonly struct PreparedEquipmentLoadout
{
    public LootId WeaponSetAMainHand { get; }
    public LootId WeaponSetAOffHand { get; }
    public LootId WeaponSetBMainHand { get; }
    public LootId WeaponSetBOffHand { get; }
    public LootId Helmet { get; }
    public LootId Armor { get; }
    public LootId Gloves { get; }
    public LootId Boots { get; }
    public LootId Necklace { get; }

    private readonly EquipmentInstance _mainA, _offA, _mainB, _offB, _helmet, _armor, _gloves, _boots, _necklace;

    public EquipmentInstance GetInstance(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => _mainA,
        EquipmentSlot.WeaponSetAOffHand => _offA,
        EquipmentSlot.WeaponSetBMainHand => _mainB,
        EquipmentSlot.WeaponSetBOffHand => _offB,
        EquipmentSlot.Helmet => _helmet,
        EquipmentSlot.Armor => _armor,
        EquipmentSlot.Gloves => _gloves,
        EquipmentSlot.Boots => _boots,
        EquipmentSlot.Necklace => _necklace,
        _ => null
    };

    /// <summary>
    /// The Weapon Set a Raid starts in: Set A when it has a Main Hand, else Set B when it has one, else the set that holds an
    /// Off Hand (Set A first). The Raid admission data uses the same order, so Town previews gem effects for the set the
    /// character will fight with.
    /// </summary>
    public WeaponSetSlot StartingWeaponSet =>
        WeaponSetAMainHand.IsValid
            ? WeaponSetSlot.SetA
            : WeaponSetBMainHand.IsValid
                ? WeaponSetSlot.SetB
                : WeaponSetAOffHand.IsValid
                    ? WeaponSetSlot.SetA
                    : WeaponSetSlot.SetB;

    public bool HasAnyMainHand => WeaponSetAMainHand.IsValid || WeaponSetBMainHand.IsValid;
    public bool HasWeaponSetAMainHand => WeaponSetAMainHand.IsValid;
    public bool HasWeaponSetBMainHand => WeaponSetBMainHand.IsValid;
    public bool HasAnyWeapon => HasAnyMainHand || WeaponSetAOffHand.IsValid || WeaponSetBOffHand.IsValid;

    public bool HasAnyEquipment
    {
        get
        {
            EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
            for (int index = 0; index < slots.Length; index++)
            {
                if (Get(slots[index]).IsValid) return true;
            }

            return false;
        }
    }

    // The first six parameters retain the historical serialized constructor order. New callers
    // should use named arguments for the two Off Hand values. The necklace (US-95) is a trailing optional pair, so every
    // existing call keeps compiling and an unset necklace is simply empty.
    public PreparedEquipmentLoadout(
        LootId weaponSetAMainHand,
        LootId weaponSetBMainHand,
        LootId helmet = default,
        LootId armor = default,
        LootId gloves = default,
        LootId boots = default,
        LootId weaponSetAOffHand = default,
        LootId weaponSetBOffHand = default,
        EquipmentInstance mainAInstance = null, EquipmentInstance mainBInstance = null,
        EquipmentInstance helmetInstance = null, EquipmentInstance armorInstance = null,
        EquipmentInstance glovesInstance = null, EquipmentInstance bootsInstance = null,
        EquipmentInstance offAInstance = null, EquipmentInstance offBInstance = null,
        LootId necklace = default, EquipmentInstance necklaceInstance = null)
    {
        WeaponSetAMainHand = weaponSetAMainHand;
        WeaponSetAOffHand = weaponSetAOffHand;
        WeaponSetBMainHand = weaponSetBMainHand;
        WeaponSetBOffHand = weaponSetBOffHand;
        Helmet = helmet;
        Armor = armor;
        Gloves = gloves;
        Boots = boots;
        Necklace = necklace;
        _mainA = mainAInstance; _mainB = mainBInstance;
        _helmet = helmetInstance; _armor = armorInstance; _gloves = glovesInstance; _boots = bootsInstance;
        _offA = offAInstance; _offB = offBInstance;
        _necklace = necklaceInstance;
    }

    public LootId Get(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => WeaponSetAMainHand,
        EquipmentSlot.WeaponSetAOffHand => WeaponSetAOffHand,
        EquipmentSlot.WeaponSetBMainHand => WeaponSetBMainHand,
        EquipmentSlot.WeaponSetBOffHand => WeaponSetBOffHand,
        EquipmentSlot.Helmet => Helmet,
        EquipmentSlot.Armor => Armor,
        EquipmentSlot.Gloves => Gloves,
        EquipmentSlot.Boots => Boots,
        EquipmentSlot.Necklace => Necklace,
        _ => default
    };

    public PreparedEquipmentLoadout With(EquipmentSlot slot, LootId lootId, EquipmentInstance instance = null) => new(
        slot == EquipmentSlot.WeaponSetAMainHand ? lootId : WeaponSetAMainHand,
        slot == EquipmentSlot.WeaponSetBMainHand ? lootId : WeaponSetBMainHand,
        slot == EquipmentSlot.Helmet ? lootId : Helmet,
        slot == EquipmentSlot.Armor ? lootId : Armor,
        slot == EquipmentSlot.Gloves ? lootId : Gloves,
        slot == EquipmentSlot.Boots ? lootId : Boots,
        slot == EquipmentSlot.WeaponSetAOffHand ? lootId : WeaponSetAOffHand,
        slot == EquipmentSlot.WeaponSetBOffHand ? lootId : WeaponSetBOffHand,
        slot == EquipmentSlot.WeaponSetAMainHand ? instance : _mainA,
        slot == EquipmentSlot.WeaponSetBMainHand ? instance : _mainB,
        slot == EquipmentSlot.Helmet ? instance : _helmet,
        slot == EquipmentSlot.Armor ? instance : _armor,
        slot == EquipmentSlot.Gloves ? instance : _gloves,
        slot == EquipmentSlot.Boots ? instance : _boots,
        slot == EquipmentSlot.WeaponSetAOffHand ? instance : _offA,
        slot == EquipmentSlot.WeaponSetBOffHand ? instance : _offB,
        slot == EquipmentSlot.Necklace ? lootId : Necklace,
        slot == EquipmentSlot.Necklace ? instance : _necklace);

    public PreparedEquipmentLoadout Without(EquipmentSlot slot) => With(slot, default);

    public static bool TryValidate(
        in PreparedEquipmentLoadout loadout,
        LootDefinitionCatalog catalog,
        bool requireWeapon,
        out string error)
    {
        error = null;
        if (catalog == null)
        {
            error = "Prepared equipment validation dependencies are unavailable.";
            return false;
        }

        if (requireWeapon && !HasUsableWeapon(loadout, catalog))
        {
            error = "At least one prepared weapon is required.";
            return false;
        }

        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        for (int index = 0; index < slots.Length; index++)
        {
            EquipmentSlot slot = slots[index];
            LootId lootId = loadout.Get(slot);
            if (lootId.IsValid && !IsUsableEquipmentDefinition(lootId, slot, catalog))
            {
                error = $"Prepared '{lootId.Value}' cannot occupy {slot}.";
                return false;
            }
        }

        if (!TryValidateSet(loadout, WeaponSetSlot.SetA, catalog, out error) ||
            !TryValidateSet(loadout, WeaponSetSlot.SetB, catalog, out error))
        {
            return false;
        }

        return true;
    }

    public static bool HasUsableWeapon(in PreparedEquipmentLoadout loadout, LootDefinitionCatalog catalog)
    {
        foreach (EquipmentSlot slot in EquipmentSlotRules.HandSlots)
            if (IsUsableWeaponDefinition(loadout.Get(slot), catalog)) return true;
        return false;
    }

    public static bool IsUsableEquipmentDefinition(
        LootId lootId,
        EquipmentSlot slot,
        LootDefinitionCatalog catalog)
    {
        if (!lootId.IsValid || catalog == null || !EquipmentSlotRules.IsEquipmentSlot(slot) ||
            !catalog.TryGet(lootId.Value, out LootDefinition definition) || definition == null ||
            !EquipmentSlotRules.IsCompatible(definition, slot))
        {
            return false;
        }

        return true;
    }

    public static bool IsUsableWeaponDefinition(LootId lootId, LootDefinitionCatalog catalog) =>
        lootId.IsValid && catalog != null &&
        catalog.TryGet(lootId.Value, out LootDefinition definition) && definition != null &&
        definition.Category == LootCategory.Weapon && definition.WeaponDefinition != null &&
        definition.WeaponDefinition.TryValidate(out _);

    public static bool TryValidateWeaponRequirements(
        in PreparedEquipmentLoadout loadout,
        in CharacterAttributeState attributes,
        LootDefinitionCatalog catalog,
        out string error)
    {
        error = null;
        if (catalog == null)
        {
            error = "Prepared weapon requirement validation needs a loot catalog.";
            return false;
        }

        EquipmentSlot[] slots = EquipmentSlotRules.HandSlots;
        for (int index = 0; index < slots.Length; index++)
        {
            LootId lootId = loadout.Get(slots[index]);
            if (!lootId.IsValid) continue;
            if (!catalog.TryGet(lootId.Value, out LootDefinition definition) || definition == null)
            {
                error = $"Prepared hand equipment '{lootId.Value}' cannot be resolved.";
                return false;
            }

            if (definition.Category == LootCategory.Shield)
            {
                continue;
            }

            if (definition.Category != LootCategory.Weapon || definition.WeaponDefinition == null)
            {
                error = $"Prepared weapon '{lootId.Value}' cannot be resolved.";
                return false;
            }

            if (!definition.WeaponDefinition.AreAttributeRequirementsSatisfiedBy(attributes))
            {
                error = $"Character attributes do not satisfy prepared weapon '{lootId.Value}'.";
                return false;
            }
        }

        return true;
    }

    public static bool IsOffHandBlocked(
        in PreparedEquipmentLoadout loadout,
        WeaponSetSlot set,
        LootDefinitionCatalog catalog)
    {
        LootId main = loadout.Get(EquipmentSlotRules.GetMainHandSlot(set));
        return TryGetWeapon(main, catalog, out WeaponDefinition weapon) &&
            weapon.Handedness == WeaponHandedness.TwoHanded;
    }

    private static bool TryValidateSet(
        in PreparedEquipmentLoadout loadout,
        WeaponSetSlot set,
        LootDefinitionCatalog catalog,
        out string error)
    {
        error = null;
        if (!IsOffHandBlocked(loadout, set, catalog)) return true;
        EquipmentSlot offHand = EquipmentSlotRules.GetOffHandSlot(set);
        if (!loadout.Get(offHand).IsValid) return true;
        error = $"{offHand} is blocked by a two-handed Main Hand weapon.";
        return false;
    }

    private static bool TryGetWeapon(
        LootId lootId,
        LootDefinitionCatalog catalog,
        out WeaponDefinition weapon)
    {
        weapon = null;
        if (!lootId.IsValid || catalog == null || !catalog.TryGet(lootId.Value, out LootDefinition definition) ||
            definition == null || definition.Category != LootCategory.Weapon)
        {
            return false;
        }

        weapon = definition.WeaponDefinition;
        return weapon != null;
    }
}

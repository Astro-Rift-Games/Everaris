/// <summary>Reads the numeric statistics of one piece from its definition and its instance.</summary>
public static class EquipmentStatSheetFactory
{
    /// <summary>
    /// Null when the definition is not valid equipment. Effective damage needs the confirmed attributes; without
    /// them the weapon still compares by its base statistics.
    /// </summary>
    public static EquipmentStatSheet Create(LootDefinition definition, WeaponInstanceModifiers? instance,
        CharacterAttributeState? attributes, int armorUpgradeLevel, int socketCount)
    {
        if (definition == null) return null;
        var sheet = new EquipmentStatSheet
        {
            Name = string.IsNullOrWhiteSpace(definition.DisplayName) ? definition.name : definition.DisplayName,
            Category = definition.Category
        };
        switch (definition.Category)
        {
            case LootCategory.Weapon:
                if (!AddWeapon(sheet, definition.WeaponDefinition, instance, attributes)) return null;
                break;
            case LootCategory.Shield:
                ShieldDefinition shield = definition.ShieldDefinition;
                if (shield == null || !shield.TryValidate(out _)) return null;
                sheet.Set(EquipmentStatId.DamageReduction, shield.DamageReduction);
                sheet.Set(EquipmentStatId.DefensiveCone, shield.DefensiveConeDegrees);
                break;
            case LootCategory.Helmet:
            case LootCategory.Armor:
            case LootCategory.Gloves:
            case LootCategory.Boots:
                ArmorDefinition armor = definition.ArmorDefinition;
                if (armor == null || !armor.TryValidate(out _)) return null;
                sheet.Set(EquipmentStatId.PhysicalDefense, ArmorUpgradeDefense.Apply(armor.PhysicalDefense, armorUpgradeLevel));
                sheet.Set(EquipmentStatId.MagicalDefense, ArmorUpgradeDefense.Apply(armor.MagicalDefense, armorUpgradeLevel));
                AddResource(sheet, armor.MaximumResourceModifier.Resource, armor.MaximumResourceModifier.Amount);
                break;
            case LootCategory.Necklace:
                NecklaceDefinition necklace = definition.NecklaceDefinition;
                if (necklace == null || !necklace.TryValidate(out _)) return null;
                AddNecklace(sheet, necklace);
                break;
            default:
                return null;
        }

        if (socketCount > 0) sheet.Set(EquipmentStatId.Sockets, socketCount);
        return sheet;
    }

    private static bool AddWeapon(EquipmentStatSheet sheet, WeaponDefinition weapon, WeaponInstanceModifiers? instance,
        CharacterAttributeState? attributes)
    {
        if (weapon == null || !weapon.TryValidate(out _)) return false;
        sheet.IsTwoHanded = weapon.Handedness == WeaponHandedness.TwoHanded;
        sheet.DamageType = weapon.DamageType;
        sheet.Set(EquipmentStatId.BaseDamage, weapon.BaseDamage);
        sheet.Set(EquipmentStatId.AttackInterval, weapon.AttackIntervalSeconds);
        sheet.Set(EquipmentStatId.Range, weapon.Range);
        sheet.Set(EquipmentStatId.StaminaCost, weapon.StaminaCost);
        // Same rule as the authoritative hit: a unit without scaling of its own takes the one of its template.
        WeaponInstanceModifiers modifiers = instance ?? default;
        if (!modifiers.HasPrimary && !modifiers.HasSecondary)
            modifiers = EquipmentInstance.PlainCache(weapon).Modifiers ?? default;
        if (attributes.HasValue &&
            WeaponScalingContributionsResolver.TryResolve(modifiers, weapon.NaturalScalingAttribute,
                out WeaponScalingContributions contributions) &&
            WeaponDamageCalculator.TryCalculate(weapon.BaseDamage, attributes.Value, contributions, out float effectiveDamage))
            sheet.Set(EquipmentStatId.EffectiveDamage, effectiveDamage);
        return true;
    }

    private static void AddNecklace(EquipmentStatSheet sheet, NecklaceDefinition necklace)
    {
        EquipmentStatId id = necklace.BonusType switch
        {
            NecklaceBonusType.MaximumHealth => EquipmentStatId.MaximumHealth,
            NecklaceBonusType.MaximumStamina => EquipmentStatId.MaximumStamina,
            NecklaceBonusType.MaximumMana => EquipmentStatId.MaximumMana,
            NecklaceBonusType.MagicalDefense => EquipmentStatId.MagicalDefense,
            _ => EquipmentStatId.PhysicalDefense
        };
        sheet.Set(id, necklace.Amount);
    }

    private static void AddResource(EquipmentStatSheet sheet, MaximumResourceType resource, int amount)
    {
        if (amount == 0) return;
        sheet.Set(resource switch
        {
            MaximumResourceType.Stamina => EquipmentStatId.MaximumStamina,
            MaximumResourceType.Mana => EquipmentStatId.MaximumMana,
            _ => EquipmentStatId.MaximumHealth
        }, amount);
    }
}

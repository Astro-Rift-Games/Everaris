using System;
using System.Collections.Generic;

/// <summary>
/// Pure projection of confirmed attributes and prepared equipment into the Town character sheet.
/// It reuses the calculators the Raid player uses, so Town and Raid numbers match.
/// </summary>
public static class TownCharacterStatisticsBuilder
{
    /// <summary>
    /// Fallback mitigation constant. The authoritative value is the serialized
    /// <c>PlayerCharacter._defenseMitigationConstant</c> (currently 100).
    /// </summary>
    public const float DefaultDefenseMitigationConstant = 100f;

    private static readonly EquipmentSlot[] SheetSlotOrder =
    {
        EquipmentSlot.Helmet, EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots,
        EquipmentSlot.WeaponSetAMainHand, EquipmentSlot.WeaponSetAOffHand,
        EquipmentSlot.WeaponSetBMainHand, EquipmentSlot.WeaponSetBOffHand,
        EquipmentSlot.Necklace
    };

    public static bool TryBuild(
        in CharacterAttributeState attributes,
        in PreparedEquipmentLoadout equipment,
        Func<LootId, LootDefinition> resolveLoot,
        in CharacterDerivedStatisticsConfiguration configuration,
        GemEffectTable gemEffects,
        float defenseMitigationConstant,
        out TownCharacterStatisticsPresentation presentation,
        out string failure)
    {
        presentation = default;
        failure = null;

        if (configuration == null)
        {
            failure = "Character-derived-statistics configuration is unavailable.";
            return false;
        }

        if (gemEffects == null)
        {
            failure = $"{nameof(GemEffectTable)} is unavailable; the conventional gem effects cannot be resolved.";
            return false;
        }

        if (float.IsNaN(defenseMitigationConstant) || float.IsInfinity(defenseMitigationConstant) ||
            defenseMitigationConstant < 0f)
        {
            failure = "The defense mitigation constant must be finite and non-negative.";
            return false;
        }

        var slots = new TownEquipmentSlotEntry[SheetSlotOrder.Length];
        var definitions = new Dictionary<EquipmentSlot, LootDefinition>(SheetSlotOrder.Length);
        for (int index = 0; index < SheetSlotOrder.Length; index++)
        {
            EquipmentSlot slot = SheetSlotOrder[index];
            LootId lootId = equipment.Get(slot);
            LootDefinition definition = Resolve(resolveLoot, lootId);
            if (definition != null) definitions[slot] = definition;
            slots[index] = new TownEquipmentSlotEntry(
                slot,
                lootId,
                definition != null ? definition.DisplayName : lootId.IsValid ? lootId.Value : string.Empty,
                definition != null ? definition.Icon : null);
        }

        if (!EquipmentStatisticsCalculator.TryCalculate(
                ArmorFor(definitions, equipment, EquipmentSlot.Helmet),
                ArmorFor(definitions, equipment, EquipmentSlot.Armor),
                ArmorFor(definitions, equipment, EquipmentSlot.Gloves),
                ArmorFor(definitions, equipment, EquipmentSlot.Boots),
                NecklaceFor(definitions),
                out EquipmentStatisticsModifiers modifiers,
                out EquipmentStatisticsCalculationFailure equipmentFailure))
        {
            failure = $"Equipment statistics could not be calculated: {equipmentFailure}.";
            return false;
        }

        if (!CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes,
                configuration,
                out CharacterDerivedStatistics attributeStatistics,
                out CharacterDerivedStatisticsCalculationFailure attributeFailure))
        {
            failure = $"Character statistics could not be calculated: {attributeFailure}.";
            return false;
        }

        // The same aggregation the Raid avatar runs over its replicated equipment, so Town and Raid show the same maxima.
        GemEffectTotals gemTotals = AggregateGemEffects(equipment, definitions, resolveLoot, gemEffects);
        if (!PlayerRuntimeStatisticsCalculator.TryCalculate(
                attributes,
                configuration,
                modifiers,
                gemTotals,
                out PlayerRuntimeStatistics runtimeStatistics,
                out CharacterDerivedStatisticsCalculationFailure runtimeFailure))
        {
            failure = $"Character statistics with equipment could not be calculated: {runtimeFailure}.";
            return false;
        }

        presentation = new TownCharacterStatisticsPresentation(
            new TownStatBreakdown(
                attributeStatistics.MaximumHealth,
                runtimeStatistics.MaximumHealth - attributeStatistics.MaximumHealth),
            new TownStatBreakdown(
                attributeStatistics.MaximumStamina,
                runtimeStatistics.MaximumStamina - attributeStatistics.MaximumStamina),
            new TownStatBreakdown(
                attributeStatistics.MaximumMana,
                runtimeStatistics.MaximumMana - attributeStatistics.MaximumMana),
            runtimeStatistics.PhysicalDefense,
            runtimeStatistics.MagicalDefense,
            MitigationPercent(runtimeStatistics.PhysicalDefense, defenseMitigationConstant),
            MitigationPercent(runtimeStatistics.MagicalDefense, defenseMitigationConstant),
            runtimeStatistics.AdditionalLootChanceBasisPoints / 100f,
            BuildWeapons(attributes, equipment, definitions, resolveLoot),
            slots,
            gemTotals);
        return true;
    }

    /// <summary>
    /// Combines the installed conventional gems of every resolved piece: armor and the necklace always, weapons and shields only
    /// for the Weapon Set a Raid starts in. A slot without a resolved, compatible definition or blocked by a two-handed Main Hand contributes
    /// nothing, like in the rest of the sheet.
    /// </summary>
    private static GemEffectTotals AggregateGemEffects(
        in PreparedEquipmentLoadout equipment,
        Dictionary<EquipmentSlot, LootDefinition> definitions,
        Func<LootId, LootDefinition> resolveLoot,
        GemEffectTable gemEffects)
    {
        var equipped = new Dictionary<EquipmentSlot, GemSocketSet>(SheetSlotOrder.Length);
        for (int index = 0; index < SheetSlotOrder.Length; index++)
        {
            EquipmentSlot slot = SheetSlotOrder[index];
            EquipmentInstance instance = equipment.GetInstance(slot);
            if (instance == null ||
                !definitions.TryGetValue(slot, out LootDefinition definition) ||
                !EquipmentSlotRules.IsCompatible(definition, slot) ||
                EquipmentSlotRules.IsOffHandSlot(slot) && IsTwoHanded(definitions, EquipmentSlotRules.GetMainHandSlot(slot)))
            {
                continue;
            }

            GemSocketSet sockets = instance.Modifiers.HasValue ? instance.Modifiers.Value.GemSockets : instance.GemSockets;
            if (sockets.Count > 0) equipped[slot] = sockets;
        }

        return GemEffectAggregator.Aggregate(
            equipped, equipment.StartingWeaponSet, id => Resolve(resolveLoot, id), gemEffects);
    }

    private static LootDefinition Resolve(Func<LootId, LootDefinition> resolveLoot, LootId lootId) =>
        resolveLoot != null && lootId.IsValid ? resolveLoot(lootId) : null;

    private static ArmorPieceStatistics ArmorFor(
        Dictionary<EquipmentSlot, LootDefinition> definitions,
        in PreparedEquipmentLoadout equipment,
        EquipmentSlot slot) =>
        definitions.TryGetValue(slot, out LootDefinition definition) &&
        EquipmentSlotRules.IsCompatible(definition.Category, slot)
            ? new ArmorPieceStatistics(definition.ArmorDefinition, equipment.GetInstance(slot)?.ArmorUpgradeLevel ?? 0)
            : default;

    /// <summary>The equipped necklace's bonus source: only a necklace that is valid for its slot applies (none otherwise).</summary>
    private static NecklaceDefinition NecklaceFor(Dictionary<EquipmentSlot, LootDefinition> definitions) =>
        definitions.TryGetValue(EquipmentSlot.Necklace, out LootDefinition definition) &&
        EquipmentSlotRules.IsCompatible(definition, EquipmentSlot.Necklace)
            ? definition.NecklaceDefinition
            : null;

    private static float MitigationPercent(int defense, float constant)
    {
        if (defense <= 0) return 0f;
        return defense / (defense + constant) * 100f;
    }

    private static TownWeaponStatistics[] BuildWeapons(
        in CharacterAttributeState attributes,
        in PreparedEquipmentLoadout equipment,
        Dictionary<EquipmentSlot, LootDefinition> definitions,
        Func<LootId, LootDefinition> resolveLoot)
    {
        var weapons = new List<TownWeaponStatistics>(EquipmentSlotRules.HandSlots.Length);
        EquipmentSlot[] handSlots = EquipmentSlotRules.HandSlots;
        for (int index = 0; index < handSlots.Length; index++)
        {
            EquipmentSlot slot = handSlots[index];
            if (!definitions.TryGetValue(slot, out LootDefinition definition) ||
                definition.Category != LootCategory.Weapon ||
                definition.WeaponDefinition == null ||
                !EquipmentSlotRules.IsCompatible(definition.WeaponDefinition, slot))
            {
                continue;
            }

            if (EquipmentSlotRules.IsOffHandSlot(slot) &&
                IsTwoHanded(definitions, EquipmentSlotRules.GetMainHandSlot(slot)))
            {
                continue;
            }

            WeaponDefinition weapon = definition.WeaponDefinition;
            WeaponInstanceModifiers instance = (equipment.GetInstance(slot) ?? EquipmentInstance.PlainCache(definition))
                .Modifiers ?? default;
            // Same canonical calculation as equipment and the instance tooltip; the template is not runtime scaling.
            float effectiveDamage =
                WeaponScalingContributionsResolver.TryResolve(
                    instance,
                    weapon.NaturalScalingAttribute,
                    out WeaponScalingContributions contributions) &&
                WeaponGemLootLookup.TryValidateInstalledGems(instance, resolveLoot) &&
                WeaponDamageCalculator.TryCalculate(
                    weapon.BaseDamage,
                    attributes,
                    contributions,
                    out float calculated)
                    ? calculated
                    : 0f;
            weapons.Add(new TownWeaponStatistics(
                slot,
                equipment.Get(slot),
                definition.DisplayName,
                weapon.DamageType,
                weapon.BaseDamage,
                effectiveDamage));
        }

        return weapons.ToArray();
    }

    private static bool IsTwoHanded(
        Dictionary<EquipmentSlot, LootDefinition> definitions,
        EquipmentSlot mainHand) =>
        definitions.TryGetValue(mainHand, out LootDefinition main) &&
        main.Category == LootCategory.Weapon && main.WeaponDefinition != null &&
        main.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded;
}

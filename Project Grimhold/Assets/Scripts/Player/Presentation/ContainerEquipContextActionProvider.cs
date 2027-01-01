using System;
using System.Collections.Generic;

/// <summary>Offers to equip a container item directly, through the same request as dragging it to Equipment.</summary>
public sealed class ContainerEquipContextActionProvider : ILootContextActionProvider
{
    private const string EquipPrefix = "container.equip.";

    // The order of the Raid and Town equip menus.
    private static readonly EquipmentSlot[] MenuOrder =
    {
        EquipmentSlot.WeaponSetAMainHand, EquipmentSlot.WeaponSetAOffHand,
        EquipmentSlot.WeaponSetBMainHand, EquipmentSlot.WeaponSetBOffHand,
        EquipmentSlot.Helmet, EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots, EquipmentSlot.Necklace
    };

    private Func<LootId, EquipmentSlot, bool> _canEquip;
    private Func<LootId, EquipmentSlot, bool> _equip;

    public void Bind(Func<LootId, EquipmentSlot, bool> canEquip, Func<LootId, EquipmentSlot, bool> equip)
    {
        _canEquip = canEquip;
        _equip = equip;
    }

    public void CollectActions(in LootContextActionContext context, List<LootContextActionDescriptor> actions)
    {
        if (!context.IsValid || actions == null || _canEquip == null) return;
        for (int index = 0; index < MenuOrder.Length; index++)
        {
            EquipmentSlot slot = MenuOrder[index];
            if (!IsOffered(context.Definition, slot)) continue;
            actions.Add(new LootContextActionDescriptor(new LootContextActionId(EquipPrefix + slot),
                EquipmentSlotLabels.EquipAction(slot), _canEquip(context.Entry.LootId, slot), this, slot));
        }
    }

    public bool TryExecute(LootContextActionId actionId, in LootContextActionContext context)
    {
        if (!context.IsValid || _canEquip == null || _equip == null) return false;
        for (int index = 0; index < MenuOrder.Length; index++)
        {
            EquipmentSlot slot = MenuOrder[index];
            if (actionId != new LootContextActionId(EquipPrefix + slot)) continue;
            return IsOffered(context.Definition, slot) &&
                _canEquip(context.Entry.LootId, slot) && _equip(context.Entry.LootId, slot);
        }

        return false;
    }

    // The equip menus offer a shield only for the off hand.
    private static bool IsOffered(LootDefinition definition, EquipmentSlot slot) =>
        EquipmentSlotRules.IsCompatible(definition, slot) &&
        (definition.Category != LootCategory.Shield || EquipmentSlotRules.IsOffHandSlot(slot));
}

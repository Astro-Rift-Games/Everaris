using System;
using System.Collections.Generic;

/// <summary>Picks, among the actions a menu offers, the one that Ctrl + click runs.</summary>
public static class ItemShortcutActions
{
    /// <summary>
    /// The first enabled destination that is free, then the first enabled one, then any destination even if disabled, so an
    /// equippable item is never used by accident. Without destinations, the use action. Destinations are tried in one
    /// order on every screen, whatever the order of the menu: Set A main and off hand, then Set B. An item for the off
    /// hand, such as a shield, tries both off hands first.
    /// </summary>
    /// <returns>The index in <paramref name="actions"/>, or -1 when the item can be neither equipped nor used.</returns>
    public static int FindEquipOrUse(
        IReadOnlyList<LootContextActionDescriptor> actions,
        Func<EquipmentSlot, bool> isOccupied,
        bool prefersOffHand = false)
    {
        int best = -1;
        int bestCost = int.MaxValue;
        for (int index = 0; index < actions.Count; index++)
        {
            LootContextActionDescriptor action = actions[index];
            int cost;
            if (action.EquipDestination != EquipmentSlot.None)
            {
                int state = !action.IsEnabled ? 2 : isOccupied(action.EquipDestination) ? 1 : 0;
                cost = state * 100 + Order(action.EquipDestination, prefersOffHand);
            }
            else if (action.Id == LootConsumeContextActionProvider.ConsumeId)
            {
                cost = 1000;
            }
            else
            {
                continue;
            }

            if (cost >= bestCost) continue;
            best = index;
            bestCost = cost;
        }

        return best;
    }

    public static int IndexOf(IReadOnlyList<LootContextActionDescriptor> actions, LootContextActionId id)
    {
        for (int index = 0; index < actions.Count; index++)
            if (actions[index].Id == id) return index;
        return -1;
    }

    /// <summary>Marks the entry that Ctrl + click would run, so the menu teaches the shortcut.</summary>
    public static void MarkEquipOrUse(
        List<LootContextActionDescriptor> actions,
        Func<EquipmentSlot, bool> isOccupied,
        bool prefersOffHand = false)
    {
        int index = FindEquipOrUse(actions, isOccupied, prefersOffHand);
        if (index >= 0 && actions[index].IsEnabled)
            actions[index] = actions[index].WithShortcut(ItemGestures.EquipOrUseShortcut);
    }

    private static int Order(EquipmentSlot slot, bool prefersOffHand)
    {
        int order = slot switch
        {
            EquipmentSlot.WeaponSetAMainHand => 0,
            EquipmentSlot.WeaponSetAOffHand => 1,
            EquipmentSlot.WeaponSetBMainHand => 2,
            EquipmentSlot.WeaponSetBOffHand => 3,
            _ => 0
        };
        return prefersOffHand && EquipmentSlotRules.IsMainHandSlot(slot) ? order + 10 : order;
    }
}

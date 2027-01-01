using System;
using System.Collections.Generic;

/// <summary>Offers to unassign the Quick Slot whose cell opened the menu.</summary>
public sealed class QuickSlotClearContextActionProvider : ILootContextActionProvider
{
    public static readonly LootContextActionId ClearId = new("quickslot.clear");

    private int _slotIndex = -1;
    private Func<bool> _canClear;
    private Func<int, bool> _clear;

    public void Bind(int slotIndex, Func<bool> canClear, Func<int, bool> clear)
    {
        _slotIndex = slotIndex;
        _canClear = canClear;
        _clear = clear;
    }

    public void CollectActions(in LootContextActionContext context, List<LootContextActionDescriptor> actions)
    {
        if (!context.IsValid || actions == null || !QuickSlotBindings.IsValidSlotIndex(_slotIndex)) return;
        actions.Add(new LootContextActionDescriptor(ClearId, $"Quitar del Quick Slot {_slotIndex + 1}",
            _canClear != null && _canClear(), this));
    }

    public bool TryExecute(LootContextActionId actionId, in LootContextActionContext context) =>
        actionId == ClearId && context.IsValid && _canClear != null && _canClear() &&
        _clear != null && _clear(_slotIndex);
}

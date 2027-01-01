using System;
using System.Collections.Generic;

/// <summary>Offers the move to the other open panel, handing the exact captured item back to its owner.</summary>
public sealed class LootMoveContextActionProvider : ILootContextActionProvider
{
    public static readonly LootContextActionId MoveId = new("inventory.move-to-other-panel");

    private readonly string _label;
    private Func<bool> _canExecute;
    private Action<LootContextActionContext> _execute;

    public LootMoveContextActionProvider(string label) => _label = label;

    public void Bind(Func<bool> canExecute, Action<LootContextActionContext> execute)
    {
        _canExecute = canExecute;
        _execute = execute;
    }

    public void CollectActions(in LootContextActionContext context, List<LootContextActionDescriptor> actions)
    {
        if (!context.IsValid || actions == null || _execute == null) return;
        actions.Add(new LootContextActionDescriptor(MoveId, _label, CanExecute(), this,
            shortcut: ItemGestures.MoveShortcut));
    }

    public bool TryExecute(LootContextActionId actionId, in LootContextActionContext context)
    {
        if (actionId != MoveId || !context.IsValid || _execute == null || !CanExecute()) return false;
        _execute(context);
        return true;
    }

    private bool CanExecute() => _canExecute != null && _canExecute();
}

using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

/// <summary>
/// The single mapping from a click to an <see cref="ItemGesture"/>, with the notice shown when a gesture does not apply.
/// See <c>docs/proposal_ui_input_scheme.md</c>.
/// </summary>
public static class ItemGestures
{
    public const string MoveShortcut = "Shift + clic";
    public const string EquipOrUseShortcut = "Ctrl + clic";
    public const string SplitShortcut = "Alt + clic";
    public const string DropShortcut = "Arrastrar afuera";

    /// <summary>The right click always opens the menu. A left click with two or more modifiers means nothing.</summary>
    public static ItemGesture Resolve(PointerEventData.InputButton button, bool shift, bool ctrl, bool alt)
    {
        if (button == PointerEventData.InputButton.Right) return ItemGesture.OpenMenu;
        if (button != PointerEventData.InputButton.Left) return ItemGesture.None;

        int modifiers = (shift ? 1 : 0) + (ctrl ? 1 : 0) + (alt ? 1 : 0);
        if (modifiers == 0) return ItemGesture.Select;
        if (modifiers > 1) return ItemGesture.None;
        return shift ? ItemGesture.MoveToOtherPanel : ctrl ? ItemGesture.EquipOrUse : ItemGesture.Split;
    }

    /// <summary>Resolves a click with the modifiers held on the current keyboard.</summary>
    public static ItemGesture Resolve(PointerEventData.InputButton button)
    {
        Keyboard keyboard = Keyboard.current;
        return keyboard == null
            ? Resolve(button, false, false, false)
            : Resolve(button, keyboard.shiftKey.isPressed, keyboard.ctrlKey.isPressed, keyboard.altKey.isPressed);
    }

    public static string NotApplicableMessage(ItemGesture gesture) => gesture switch
    {
        ItemGesture.MoveToOtherPanel => "No hay otro panel al que mover este objeto",
        ItemGesture.EquipOrUse => "Este objeto no se puede equipar ni usar aquí",
        ItemGesture.Split => "Este objeto no se puede dividir aquí",
        _ => null
    };
}

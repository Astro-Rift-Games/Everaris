using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;

/// <summary>
/// Content of the controls screen. Keys come from the bindings of the input actions and item gestures from
/// <see cref="ItemGestures"/>, so the screen cannot show a key that the game does not use.
/// </summary>
public static class ControlsReference
{
    private const string Hold = "mantener";
    private const string GestureSeparator = " + ";

    public static IReadOnlyList<ControlReferenceSection> Build(InputActionAsset actions)
    {
        if (actions == null) throw new ArgumentNullException(nameof(actions));

        ControlReferenceToken[] Keys(params string[] names) => KeysOf(actions, names);
        ControlReferenceToken[] quickSlots = Join(
            Keys("Gameplay/QuickSlot1"), ControlReferenceToken.Joiner("a"), Keys("Gameplay/QuickSlot4"));
        ControlReferenceToken hold = ControlReferenceToken.Joiner(Hold);

        return new[]
        {
            new ControlReferenceSection("Movimiento y combate",
                new ControlReferenceEntry("Moverse", Keys("Gameplay/Move")),
                new ControlReferenceEntry("Apuntar", Keys("Gameplay/AimPosition")),
                new ControlReferenceEntry("Correr", Join(Keys("Gameplay/Sprint"), hold)),
                new ControlReferenceEntry("Atacar con la mano principal", Keys("Gameplay/PrimaryAttack")),
                new ControlReferenceEntry("Mano secundaria o bloquear", Keys("Gameplay/SecondaryAction")),
                new ControlReferenceEntry("Usar Set A", Keys("Gameplay/SelectWeaponSetA")),
                new ControlReferenceEntry("Usar Set B", Keys("Gameplay/SelectWeaponSetB")),
                new ControlReferenceEntry("Habilidad 1 / 2", Keys("Gameplay/AbilitySlot1", "Gameplay/AbilitySlot2")),
                new ControlReferenceEntry("Usar Quick Slot", quickSlots),
                new ControlReferenceEntry("Interactuar", Keys("Gameplay/Interact")),
                new ControlReferenceEntry("Reanimar a un aliado", Join(Keys("Gameplay/Interact"), hold))),
            new ControlReferenceSection("Inventario",
                new ControlReferenceEntry("Ver todas las acciones", ControlReferenceToken.Key("Clic der.")),
                new ControlReferenceEntry("Mover al otro panel", Gesture(ItemGestures.MoveShortcut)),
                new ControlReferenceEntry("Equipar, desequipar o usar", Gesture(ItemGestures.EquipOrUseShortcut)),
                new ControlReferenceEntry("Dividir el stack", Gesture(ItemGestures.SplitShortcut)),
                new ControlReferenceEntry("Asignar a un Quick Slot",
                    Join(ControlReferenceToken.Key("Cursor"), ControlReferenceToken.Joiner("+"), quickSlots)),
                new ControlReferenceEntry("Mover a un lugar exacto", ControlReferenceToken.Key("Arrastrar")),
                new ControlReferenceEntry("Soltar al suelo (incursión)", Gesture(ItemGestures.DropShortcut))),
            new ControlReferenceSection("Pantallas",
                new ControlReferenceEntry("Inventario", Keys("LocalUI/ToggleInventory")),
                new ControlReferenceEntry("Atributos (pueblo)", Keys("LocalUI/ToggleAttributes")),
                new ControlReferenceEntry("Cerrar o abrir el menú", Keys("LocalUI/CloseInventory")))
        };
    }

    private static ControlReferenceToken[] KeysOf(InputActionAsset actions, string[] names)
    {
        var tokens = new List<ControlReferenceToken>();
        foreach (string name in names)
        {
            foreach (string label in InputBindingLabels.For(actions.FindAction(name, true)))
            {
                tokens.Add(ControlReferenceToken.Key(label));
            }
        }

        return tokens.ToArray();
    }

    private static ControlReferenceToken[] Gesture(string shortcut)
    {
        var tokens = new List<ControlReferenceToken>();
        foreach (string key in shortcut.Split(GestureSeparator))
        {
            if (tokens.Count > 0) tokens.Add(ControlReferenceToken.Joiner("+"));
            tokens.Add(ControlReferenceToken.Key(key));
        }

        return tokens.ToArray();
    }

    private static ControlReferenceToken[] Join(
        ControlReferenceToken[] first, ControlReferenceToken joiner, params ControlReferenceToken[] rest)
    {
        var tokens = new List<ControlReferenceToken>(first) { joiner };
        tokens.AddRange(rest);
        return tokens.ToArray();
    }

    private static ControlReferenceToken[] Join(
        ControlReferenceToken first, ControlReferenceToken joiner, ControlReferenceToken[] rest) =>
        Join(new[] { first }, joiner, rest);
}

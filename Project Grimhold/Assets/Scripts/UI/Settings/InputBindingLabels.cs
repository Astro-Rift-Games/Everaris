using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;

/// <summary>Spanish labels for the current bindings of an action. Keys without an entry use the Input System name.</summary>
public static class InputBindingLabels
{
    private static readonly string[] DirectionOrder = { "up", "left", "down", "right" };

    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["<Mouse>/leftButton"] = "Clic izq.",
        ["<Mouse>/rightButton"] = "Clic der.",
        ["<Mouse>/scroll/up"] = "Rueda arriba",
        ["<Mouse>/scroll/down"] = "Rueda abajo",
        ["<Pointer>/position"] = "Ratón",
        ["<Keyboard>/leftShift"] = "Shift izq.",
        ["<Keyboard>/escape"] = "Esc"
    };

    /// <summary>Returns one label per bound control. Directions are ordered as they sit on the keyboard (W A S D).</summary>
    public static IReadOnlyList<string> For(InputAction action)
    {
        var bindings = new List<InputBinding>();
        foreach (InputBinding binding in action.bindings)
        {
            if (!binding.isComposite && !string.IsNullOrEmpty(binding.effectivePath)) bindings.Add(binding);
        }

        bindings.Sort((left, right) => Order(left).CompareTo(Order(right)));
        return bindings.ConvertAll(binding => Label(binding.effectivePath));
    }

    private static int Order(InputBinding binding) =>
        binding.isPartOfComposite ? Array.IndexOf(DirectionOrder, binding.name.ToLowerInvariant()) : 0;

    private static string Label(string path) => Labels.TryGetValue(path, out string label)
        ? label
        : InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice);
}

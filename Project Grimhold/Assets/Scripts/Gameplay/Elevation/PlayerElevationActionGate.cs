using UnityEngine;

/// <summary>
/// Read-only vertical-state action gate matching PlayerDownedGate / PlayerStunGate / PlayerConsumptionGate.
/// Blocks weapon attacks and abilities while Climbing, Falling or Landing, while leaving
/// Grounded (including Structural Stairs) unobstructed (Doc 24 §6.2, CA-08).
/// </summary>
public static class PlayerElevationActionGate
{
    public static bool IsActionBlocked(ICharacter character)
    {
        if (character is Component component &&
            component.TryGetComponent(out EntityElevationNetworkController elevation))
        {
            return !VerticalMovementRules.CanPerformOffensiveActions(elevation.VerticalState);
        }

        return false;
    }

    public static bool IsFalling(ICharacter character)
    {
        if (character is Component component &&
            component.TryGetComponent(out EntityElevationNetworkController elevation))
        {
            return elevation.VerticalState == VerticalMovementState.Falling;
        }

        return false;
    }
}

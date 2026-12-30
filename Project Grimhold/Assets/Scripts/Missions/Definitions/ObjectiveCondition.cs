using System;
using UnityEngine;

/// <summary>
/// Optional cota/elevation restriction for mission objectives (GD-31 / Doc 24).
/// Default <see cref="Any"/> (0) accepts events from any cota or untagged sources.
/// </summary>
public enum ObjectiveElevationFilter : byte
{
    Any = 0,
    Lower = 1,
    Base = 2,
    Upper = 3
}

/// <summary>
/// Optional dungeon pressure phase restriction for mission objectives (GD-31 CON_C_004).
/// Default <see cref="Any"/> (0) accepts events during any dungeon phase.
/// </summary>
public enum ObjectivePressurePhaseFilter : byte
{
    Any = 0,
    CriticalOrCollapse = 1,
    CollapseOnly = 2
}

/// <summary>
/// Defines the criteria that must be satisfied for a progress event to apply to an objective.
/// </summary>
[Serializable]
public struct ObjectiveCondition
{
    [Tooltip("Optional. The specific target required (e.g., enemy prefab ID, chest ID, item ID).")]
    public string TargetId;

    [Tooltip("Optional. The zone identifier where this action must take place.")]
    public string ZoneId;

    [Min(1)]
    [Tooltip("The required amount to complete the objective.")]
    public int RequiredAmount;

    [Tooltip("Optional. Restricts progress to a discrete dungeon elevation band (e.g., Lower = cota -1).")]
    public ObjectiveElevationFilter ElevationFilter;

    [Tooltip("Optional. Restricts progress to specific Dungeon Pressure phases (e.g., CriticalOrCollapse or CollapseOnly).")]
    public ObjectivePressurePhaseFilter PressurePhaseFilter;

    [Tooltip("When enabled, each contributing event requires a distinct UniqueKey (prevents re-counting the same brazier, gravestone, container, PvP victim, or POI type).")]
    public bool RequireUniqueKey;
}

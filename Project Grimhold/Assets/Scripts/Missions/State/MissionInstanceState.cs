using System;
using System.Collections.Generic;

/// <summary>
/// Mutable state of a specific mission accepted by the player.
/// </summary>
public class MissionInstanceState
{
    public MissionId MissionId;
    public MissionState State;
    public int CurrentPhaseIndex;
    
    /// <summary>
    /// Objective progress mapped by the objective's index within the current phase.
    /// </summary>
    public Dictionary<int, ObjectiveProgressState> ObjectiveProgress = new();

    public string ClosedRotationWindowId = string.Empty;
    public string CycleWindowId = string.Empty;

    /// <summary>A claim whose outcome is unknown (FIX-104 N1); persisted, and while set the contract is never reopened or abandoned.</summary>
    public PendingMissionClaim PendingClaim;

    public MissionInstanceState(
        MissionId missionId,
        MissionState initialState = MissionState.Activa,
        string closedRotationWindowId = null,
        string cycleWindowId = null)
    {
        MissionId = missionId;
        State = initialState;
        CurrentPhaseIndex = 0;
        ClosedRotationWindowId = closedRotationWindowId ?? string.Empty;
        CycleWindowId = cycleWindowId ?? string.Empty;
    }

    public bool TryTransitionTo(MissionState targetState)
    {
        if (MissionLifecycleRules.CanTransitionTo(State, targetState))
        {
            State = targetState;
            return true;
        }
        return false;
    }
}

using System;
using System.Collections.Generic;

/// <summary>
/// Pure domain rules for mission transitions and constraints.
/// </summary>
public static class MissionLifecycleRules
{
    public const int MaxNormalMissions = 3;

    /// <summary>
    /// Validates if a transition from the current state to the target state is allowed.
    /// </summary>
    public static bool CanTransitionTo(MissionState currentState, MissionState targetState)
    {
        switch (currentState)
        {
            case MissionState.Disponible:
                return targetState == MissionState.Activa;

            case MissionState.Activa:
                return targetState == MissionState.Completada ||
                       targetState == MissionState.Abandonada ||
                       targetState == MissionState.Expirada;

            case MissionState.Completada:
                return targetState == MissionState.PendienteDeReclamar ||
                       targetState == MissionState.Activa ||
                       targetState == MissionState.Expirada;

            case MissionState.PendienteDeReclamar:
                return targetState == MissionState.Reclamada ||
                       targetState == MissionState.Activa ||
                       targetState == MissionState.Expirada;

            case MissionState.Reclamada:
            case MissionState.Abandonada:
            case MissionState.Expirada:
                return false; // Terminal states

            default:
                return false;
        }
    }

    public static bool CountsTowardActiveContractSlotLimit(MissionType missionType) =>
        missionType == MissionType.Normal || missionType == MissionType.Unica;

    public static bool RequiresManualAcceptance(MissionType missionType) =>
        missionType != MissionType.Semanal;

    public static bool CanAbandonMission(MissionType missionType, MissionInstanceState instance) =>
        missionType != MissionType.Semanal && instance != null && instance.State == MissionState.Activa;

    /// <summary>
    /// Validates if the player can accept a new mission based on current slot limits.
    /// Normal and Unica missions share the same limit. Semanal missions are excluded.
    /// </summary>
    public static bool CanAcceptMission(MissionType typeToAccept, IEnumerable<MissionType> currentActiveTypes)
    {
        if (typeToAccept == MissionType.Semanal)
        {
            return true;
        }

        int count = 0;
        foreach (var type in currentActiveTypes)
        {
            if (type == MissionType.Normal || type == MissionType.Unica)
            {
                count++;
            }
        }

        return count < MaxNormalMissions;
    }

    public static bool IsBlockedInCurrentRotation(
        MissionType missionType,
        MissionInstanceState instance,
        string currentRotationWindowId)
    {
        if (instance == null)
        {
            return false;
        }

        if (instance.State == MissionState.Activa ||
            instance.State == MissionState.PendienteDeReclamar ||
            instance.State == MissionState.Completada)
        {
            return true;
        }

        if (missionType == MissionType.Unica)
        {
            return instance.State == MissionState.Reclamada;
        }

        if (missionType == MissionType.Normal &&
            (instance.State == MissionState.Reclamada || instance.State == MissionState.Abandonada))
        {
            return !string.IsNullOrEmpty(instance.ClosedRotationWindowId) &&
                   string.Equals(instance.ClosedRotationWindowId, currentRotationWindowId, StringComparison.Ordinal);
        }

        return false;
    }
}

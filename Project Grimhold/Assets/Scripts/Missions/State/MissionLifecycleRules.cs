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

    /// <summary>
    /// Stamps closed (claimed or abandoned) daily contracts that predate <see cref="MissionInstanceState.ClosedRotationWindowId"/>
    /// with the rotation in which the save is first evaluated, so they stay blocked for that rotation and free up in the next.
    /// Returns true when any instance changed.
    /// </summary>
    public static bool StampLegacyClosedWindows(
        IList<MissionInstanceState> instances,
        Func<MissionId, MissionType?> resolveType,
        string currentRotationWindowId)
    {
        if (instances == null || resolveType == null || string.IsNullOrEmpty(currentRotationWindowId))
        {
            return false;
        }

        bool changed = false;
        for (int i = 0; i < instances.Count; i++)
        {
            MissionInstanceState instance = instances[i];
            if (instance == null ||
                !string.IsNullOrEmpty(instance.ClosedRotationWindowId) ||
                (instance.State != MissionState.Reclamada && instance.State != MissionState.Abandonada) ||
                resolveType(instance.MissionId) != MissionType.Normal)
            {
                continue;
            }

            instance.ClosedRotationWindowId = currentRotationWindowId;
            changed = true;
        }

        return changed;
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

        bool isClosed = instance.State == MissionState.Reclamada || instance.State == MissionState.Abandonada;
        if (!isClosed)
        {
            return false;
        }

        switch (missionType)
        {
            case MissionType.Unica:
                // Doc 12 §12.2: a claimed unique mission never repeats; an abandoned one can be accepted again.
                return instance.State == MissionState.Reclamada;

            case MissionType.Semanal:
                // Doc 12 §4.2/§12.3: weeklies activate automatically each weekly cycle and are never re-accepted.
                // There is no weekly window concept in the local profile, so a closed weekly stays blocked.
                return true;

            case MissionType.Normal:
                // Doc 12 §9.1/§16: a closed daily is unavailable for the rotation in which it was closed.
                // A missing window (save written before the window existed) blocks until the store stamps it.
                return string.IsNullOrEmpty(instance.ClosedRotationWindowId) ||
                       string.Equals(instance.ClosedRotationWindowId, currentRotationWindowId, StringComparison.Ordinal);
        }

        return false;
    }
}

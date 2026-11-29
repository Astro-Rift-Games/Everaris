using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pure deterministic placement and lifecycle rules for harmful Collapse rockfalls (TASK-338, Doc 20 §4, §11).
/// Free of Unity scene/Fusion dependencies so the authoritative director and EditMode tests share one implementation.
/// Per-tick helpers (<see cref="TryStart"/>, <see cref="Step"/>, <see cref="ApplyAbsoluteClosure"/>) never allocate;
/// <see cref="SelectRockfallPositions"/> runs once per wave and only uses caller-provided scratch lists.
/// </summary>
public static class CollapseRockfallRules
{
    /// <summary>Replicated slot capacity of the director's rockfall array.</summary>
    public const int MaxRockfalls = 8;

    private const int HashSaltBase = 0x524F434B;
    private const int PurposeSourceRoll = 0;
    private const int PurposeWallPick = 1;
    private const int PurposePlayerStart = 2;
    private const int PurposeScatterPick = 3;

    /// <summary>Rockfalls are exclusive to the Collapse phase (L2: "Solo en el Colapso").</summary>
    public static bool AreRockfallsEnabled(DungeonPressurePhase phase)
    {
        return phase == DungeonPressurePhase.Collapse;
    }

    /// <summary>
    /// Deterministically selects up to <see cref="CollapseRockfallSelectionSettings.RequestedCount"/> rockfall positions for one wave.
    /// Each rockfall prefers Wall with probability <see cref="CollapseRockfallSelectionSettings.WallSourceWeight"/> (Player otherwise)
    /// and falls back to the other source when the preferred one has no valid candidate. Candidates keep
    /// <see cref="CollapseRockfallSelectionSettings.MinSpacing"/> from rockfalls already selected, Warning rockfalls and
    /// Telegraph/Erupting rifts (Doc 20 §4). Players are visited in ascending <see cref="CollapseRockfallPlayer.EntityIdValue"/>
    /// order, independent of input order.
    /// </summary>
    /// <param name="wallAnchors">World positions of active wall rift anchors; rockfalls land <see cref="CollapseRockfallSelectionSettings.WallLandingOffset"/> south of them.</param>
    /// <param name="walkableFloorPositions">Walkable floor cell centers eligible for player-sourced rockfalls.</param>
    /// <param name="selected">Output list, cleared first.</param>
    /// <param name="playerOrderScratch">Reusable scratch list for the deterministic player ordering.</param>
    public static void SelectRockfallPositions(
        in CollapseRockfallSelectionSettings settings,
        IReadOnlyList<Vector2> wallAnchors,
        IReadOnlyList<Vector2> walkableFloorPositions,
        IReadOnlyList<CollapseRockfallPlayer> players,
        IReadOnlyList<CollapseRockfallNetState> activeRockfalls,
        IReadOnlyList<CollapseRiftNetState> riftStates,
        IReadOnlyList<Vector2> riftPositions,
        List<CollapseRockfallSelection> selected,
        List<int> playerOrderScratch)
    {
        if (selected == null)
        {
            return;
        }

        selected.Clear();
        int requested = Mathf.Max(0, settings.RequestedCount);
        if (requested == 0)
        {
            return;
        }

        List<int> playerOrder = playerOrderScratch ?? new List<int>();
        BuildPlayerOrder(players, playerOrder);

        for (int k = 0; k < requested; k++)
        {
            bool preferWall = Roll(settings, k, PurposeSourceRoll, 0) < settings.WallSourceWeight;
            bool placed = preferWall
                ? TryPlaceWall(settings, k, wallAnchors, activeRockfalls, riftStates, riftPositions, selected) ||
                  TryPlacePlayer(settings, k, walkableFloorPositions, players, playerOrder, activeRockfalls, riftStates, riftPositions, selected)
                : TryPlacePlayer(settings, k, walkableFloorPositions, players, playerOrder, activeRockfalls, riftStates, riftPositions, selected) ||
                  TryPlaceWall(settings, k, wallAnchors, activeRockfalls, riftStates, riftPositions, selected);

            if (!placed)
            {
                // Neither source has a valid candidate left; later rockfalls cannot do better.
                return;
            }
        }
    }

    /// <summary>Starts a rockfall in a free slot. Rejected (state untouched) when closed or the slot is occupied.</summary>
    public static bool TryStart(
        ref CollapseRockfallNetState state,
        int sequence,
        CollapseRockfallSource source,
        Vector2 position,
        int currentTick,
        int warningTicks,
        int lingerTicks,
        bool isClosed)
    {
        if (isClosed || state.Stage != CollapseRockfallStage.Inactive)
        {
            return false;
        }

        int impactTick = currentTick + Mathf.Max(1, warningTicks);
        state.Stage = CollapseRockfallStage.Warning;
        state.Source = source;
        state.Sequence = sequence;
        state.Position = position;
        state.StartTick = currentTick;
        state.ImpactTick = impactTick;
        state.EndTick = impactTick + Mathf.Max(1, lingerTicks);
        return true;
    }

    /// <summary>
    /// Advances a rockfall: Warning becomes Impact at <see cref="CollapseRockfallNetState.ImpactTick"/> (signalled once through
    /// <paramref name="enteredImpact"/>); Impact becomes Inactive at <see cref="CollapseRockfallNetState.EndTick"/>.
    /// </summary>
    public static void Step(ref CollapseRockfallNetState state, int currentTick, out bool enteredImpact)
    {
        enteredImpact = false;

        switch (state.Stage)
        {
            case CollapseRockfallStage.Warning:
                if (currentTick >= state.ImpactTick)
                {
                    state.Stage = CollapseRockfallStage.Impact;
                    enteredImpact = true;
                }
                return;

            case CollapseRockfallStage.Impact:
                if (currentTick >= state.EndTick)
                {
                    state = default;
                }
                return;
        }
    }

    /// <summary>Doc 20 §11: pending warnings are cancelled without damage; an impact already landed lingers harmlessly.</summary>
    public static void ApplyAbsoluteClosure(ref CollapseRockfallNetState state)
    {
        if (state.Stage == CollapseRockfallStage.Warning)
        {
            state = default;
        }
    }

    private static bool TryPlaceWall(
        in CollapseRockfallSelectionSettings settings,
        int k,
        IReadOnlyList<Vector2> wallAnchors,
        IReadOnlyList<CollapseRockfallNetState> activeRockfalls,
        IReadOnlyList<CollapseRiftNetState> riftStates,
        IReadOnlyList<Vector2> riftPositions,
        List<CollapseRockfallSelection> selected)
    {
        int anchorCount = wallAnchors != null ? wallAnchors.Count : 0;
        Vector2 landing = Vector2.down * settings.WallLandingOffset;

        int eligible = 0;
        for (int i = 0; i < anchorCount; i++)
        {
            if (IsSpaced(wallAnchors[i] + landing, settings.MinSpacing, selected, activeRockfalls, riftStates, riftPositions))
            {
                eligible++;
            }
        }

        if (eligible == 0)
        {
            return false;
        }

        int pick = PickIndex(Roll(settings, k, PurposeWallPick, 0), eligible);
        for (int i = 0; i < anchorCount; i++)
        {
            Vector2 candidate = wallAnchors[i] + landing;
            if (!IsSpaced(candidate, settings.MinSpacing, selected, activeRockfalls, riftStates, riftPositions))
            {
                continue;
            }

            if (pick-- == 0)
            {
                selected.Add(new CollapseRockfallSelection(CollapseRockfallSource.Wall, candidate));
                return true;
            }
        }

        return false;
    }

    private static bool TryPlacePlayer(
        in CollapseRockfallSelectionSettings settings,
        int k,
        IReadOnlyList<Vector2> walkableFloorPositions,
        IReadOnlyList<CollapseRockfallPlayer> players,
        List<int> playerOrder,
        IReadOnlyList<CollapseRockfallNetState> activeRockfalls,
        IReadOnlyList<CollapseRiftNetState> riftStates,
        IReadOnlyList<Vector2> riftPositions,
        List<CollapseRockfallSelection> selected)
    {
        int floorCount = walkableFloorPositions != null ? walkableFloorPositions.Count : 0;
        int playerCount = playerOrder.Count;
        if (floorCount == 0 || playerCount == 0)
        {
            return false;
        }

        float scatterRadius = Mathf.Max(0f, settings.PlayerScatterRadius);
        float radiusSq = scatterRadius * scatterRadius;
        int start = PickIndex(Roll(settings, k, PurposePlayerStart, 0), playerCount);

        for (int offset = 0; offset < playerCount; offset++)
        {
            int orderIndex = (start + offset) % playerCount;
            Vector2 origin = players[playerOrder[orderIndex]].Position;

            int eligible = 0;
            for (int i = 0; i < floorCount; i++)
            {
                Vector2 cell = walkableFloorPositions[i];
                if ((cell - origin).sqrMagnitude <= radiusSq &&
                    IsSpaced(cell, settings.MinSpacing, selected, activeRockfalls, riftStates, riftPositions))
                {
                    eligible++;
                }
            }

            if (eligible == 0)
            {
                continue;
            }

            int pick = PickIndex(Roll(settings, k, PurposeScatterPick, orderIndex), eligible);
            for (int i = 0; i < floorCount; i++)
            {
                Vector2 cell = walkableFloorPositions[i];
                if ((cell - origin).sqrMagnitude > radiusSq ||
                    !IsSpaced(cell, settings.MinSpacing, selected, activeRockfalls, riftStates, riftPositions))
                {
                    continue;
                }

                if (pick-- == 0)
                {
                    selected.Add(new CollapseRockfallSelection(CollapseRockfallSource.Player, cell));
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSpaced(
        Vector2 candidate,
        float minSpacing,
        List<CollapseRockfallSelection> selected,
        IReadOnlyList<CollapseRockfallNetState> activeRockfalls,
        IReadOnlyList<CollapseRiftNetState> riftStates,
        IReadOnlyList<Vector2> riftPositions)
    {
        if (minSpacing <= 0f)
        {
            return true;
        }

        float minSq = minSpacing * minSpacing;

        for (int i = 0; i < selected.Count; i++)
        {
            if ((candidate - selected[i].Position).sqrMagnitude < minSq)
            {
                return false;
            }
        }

        if (activeRockfalls != null)
        {
            for (int i = 0; i < activeRockfalls.Count; i++)
            {
                CollapseRockfallNetState rockfall = activeRockfalls[i];
                if (rockfall.Stage == CollapseRockfallStage.Warning && (candidate - rockfall.Position).sqrMagnitude < minSq)
                {
                    return false;
                }
            }
        }

        if (riftStates != null && riftPositions != null)
        {
            int riftCount = Mathf.Min(riftStates.Count, riftPositions.Count);
            for (int i = 0; i < riftCount; i++)
            {
                CollapseRiftAuthoritativeStage stage = riftStates[i].Stage;
                if ((stage == CollapseRiftAuthoritativeStage.Telegraph || stage == CollapseRiftAuthoritativeStage.Erupting) &&
                    (candidate - riftPositions[i]).sqrMagnitude < minSq)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void BuildPlayerOrder(IReadOnlyList<CollapseRockfallPlayer> players, List<int> order)
    {
        order.Clear();
        int count = players != null ? players.Count : 0;
        for (int i = 0; i < count; i++)
        {
            int id = players[i].EntityIdValue;
            int insertAt = order.Count;
            while (insertAt > 0 && players[order[insertAt - 1]].EntityIdValue > id)
            {
                insertAt--;
            }

            order.Insert(insertAt, i);
        }
    }

    private static float Roll(in CollapseRockfallSelectionSettings settings, int k, int purpose, int extra)
    {
        int salt = unchecked(HashSaltBase + (((k * 8) + purpose) * 64) + extra);
        return CollapseWaveScheduler.ComputeDeterministicUnitFloat(settings.PlacementSeed, settings.WaveSequence, salt);
    }

    private static int PickIndex(float unit, int count)
    {
        return Mathf.Clamp((int)(unit * count), 0, count - 1);
    }
}

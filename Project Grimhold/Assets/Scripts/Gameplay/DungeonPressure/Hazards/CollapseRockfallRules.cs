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
    private const float CellBoundaryTolerance = 1e-3f;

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
    /// <param name="wallLandings">Landing points of wall-sourced rockfalls: the walkable floor row in front of each wall rift,
    /// resolved from the placement geometry by <see cref="TryResolveWallLanding"/>. Selection adds no offset of its own.</param>
    /// <param name="walkableFloorPositions">Walkable floor cell centers eligible for player-sourced rockfalls.</param>
    /// <param name="selected">Output list, cleared first.</param>
    /// <param name="playerOrderScratch">Reusable scratch list for the deterministic player ordering.</param>
    /// <param name="exclusionCenters">Extraction Sanctuary centers (the same source the floor rifts exclude); neither wall nor
    /// player-sourced rockfalls land within <paramref name="exclusionRadius"/> of any of them (owner decision "Excluir Santuarios").</param>
    /// <param name="exclusionRadius">Sanctuary exclusion radius; 0 excludes nothing, as in the rift placement service.</param>
    public static void SelectRockfallPositions(
        in CollapseRockfallSelectionSettings settings,
        IReadOnlyList<Vector2> wallLandings,
        IReadOnlyList<Vector2> walkableFloorPositions,
        IReadOnlyList<CollapseRockfallPlayer> players,
        IReadOnlyList<CollapseRockfallNetState> activeRockfalls,
        IReadOnlyList<CollapseRiftNetState> riftStates,
        IReadOnlyList<Vector2> riftPositions,
        List<CollapseRockfallSelection> selected,
        List<int> playerOrderScratch,
        IReadOnlyList<Vector2> exclusionCenters = null,
        float exclusionRadius = 0f)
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
        float exclusionRadiusSq = Mathf.Max(0f, exclusionRadius) * Mathf.Max(0f, exclusionRadius);

        for (int k = 0; k < requested; k++)
        {
            bool preferWall = Roll(settings, k, PurposeSourceRoll, 0) < settings.WallSourceWeight;
            bool placed = preferWall
                ? TryPlaceWall(settings, k, wallLandings, activeRockfalls, riftStates, riftPositions, exclusionCenters, exclusionRadiusSq, selected) ||
                  TryPlacePlayer(settings, k, walkableFloorPositions, players, playerOrder, activeRockfalls, riftStates, riftPositions, exclusionCenters, exclusionRadiusSq, selected)
                : TryPlacePlayer(settings, k, walkableFloorPositions, players, playerOrder, activeRockfalls, riftStates, riftPositions, exclusionCenters, exclusionRadiusSq, selected) ||
                  TryPlaceWall(settings, k, wallLandings, activeRockfalls, riftStates, riftPositions, exclusionCenters, exclusionRadiusSq, selected);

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


    /// <summary>
    /// Resolves where a wall-sourced rockfall lands: the walkable floor row directly in front of the wall rift, i.e. the row
    /// just south of the floor/wall seam that <see cref="CollapseRiftPlacementService"/> validated when it placed the anchor.
    /// The wall anchor itself sits half a sprite above the seam, so a fixed offset from it cannot be trusted to leave the wall rows.
    /// Landing x follows the anchor; landing y is the centre of that floor row. Every front cell under the anchor's x
    /// (two when an even wall width puts the anchor on a cell boundary) must still be walkable floor, otherwise the wall
    /// rift is not a valid rockfall source and false is returned.
    /// </summary>
    public static bool TryResolveWallLanding(ICollapseSurfaceGrid grid, in CollapseRiftPlacement wall, out Vector2 landing)
    {
        landing = default;
        if (grid == null)
        {
            return false;
        }

        Vector2Int anchorCell = wall.AnchorCell;
        Vector2 seam = grid.CellToWorldBottomLeft(anchorCell);
        float cellWidth = grid.CellToWorldBottomLeft(new Vector2Int(anchorCell.x + 1, anchorCell.y)).x - seam.x;
        if (!(cellWidth > 0f))
        {
            return false;
        }

        float columnOffset = (wall.WorldPosition.x - seam.x) / cellWidth;
        int nearestColumn = Mathf.RoundToInt(columnOffset);
        bool onCellBoundary = Mathf.Abs(columnOffset - nearestColumn) < CellBoundaryTolerance;
        int firstColumn = onCellBoundary ? anchorCell.x + nearestColumn - 1 : anchorCell.x + Mathf.FloorToInt(columnOffset);
        int lastColumn = onCellBoundary ? firstColumn + 1 : firstColumn;
        int frontRow = anchorCell.y - 1;

        for (int column = firstColumn; column <= lastColumn; column++)
        {
            var frontCell = new Vector2Int(column, frontRow);
            if (!grid.HasFloorTile(frontCell) || grid.HasBlockingFloorOverlay(frontCell))
            {
                return false;
            }
        }

        landing = new Vector2(wall.WorldPosition.x, grid.CellToWorldCenter(new Vector2Int(firstColumn, frontRow)).y);
        return true;
    }

    /// <summary>
    /// Host Migration safety net: the State Authority simulates nothing while a recovery window is open, but warning ticks are
    /// absolute. A <see cref="CollapseRockfallStage.Warning"/> whose <see cref="CollapseRockfallNetState.ImpactTick"/> already
    /// passed (it can never happen on a continuously simulated tick) restarts its full warning from <paramref name="currentTick"/>,
    /// so a rockfall never impacts without its warning being visible afterwards. Returns whether the slot was re-armed.
    /// </summary>
    public static bool RearmOverdueWarning(ref CollapseRockfallNetState state, int currentTick, int warningTicks, int lingerTicks)
    {
        if (state.Stage != CollapseRockfallStage.Warning || currentTick <= state.ImpactTick)
        {
            return false;
        }

        int impactTick = currentTick + Mathf.Max(1, warningTicks);
        state.StartTick = currentTick;
        state.ImpactTick = impactTick;
        state.EndTick = impactTick + Mathf.Max(1, lingerTicks);
        return true;
    }

    /// <summary>
    /// Doc 20 section 11: pending warnings are cancelled without damage, including a warning whose impact would land on the
    /// closure tick itself (a new functional start at closure is blocked; only effects already executing complete). An impact
    /// already landed lingers harmlessly.
    /// </summary>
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
        IReadOnlyList<Vector2> wallLandings,
        IReadOnlyList<CollapseRockfallNetState> activeRockfalls,
        IReadOnlyList<CollapseRiftNetState> riftStates,
        IReadOnlyList<Vector2> riftPositions,
        IReadOnlyList<Vector2> exclusionCenters,
        float exclusionRadiusSq,
        List<CollapseRockfallSelection> selected)
    {
        int landingCount = wallLandings != null ? wallLandings.Count : 0;

        int eligible = 0;
        for (int i = 0; i < landingCount; i++)
        {
            if (!IsInsideExclusion(wallLandings[i], exclusionCenters, exclusionRadiusSq) &&
                IsSpaced(wallLandings[i], settings.MinSpacing, selected, activeRockfalls, riftStates, riftPositions))
            {
                eligible++;
            }
        }

        if (eligible == 0)
        {
            return false;
        }

        int pick = PickIndex(Roll(settings, k, PurposeWallPick, 0), eligible);
        for (int i = 0; i < landingCount; i++)
        {
            Vector2 candidate = wallLandings[i];
            if (IsInsideExclusion(candidate, exclusionCenters, exclusionRadiusSq) ||
                !IsSpaced(candidate, settings.MinSpacing, selected, activeRockfalls, riftStates, riftPositions))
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
        IReadOnlyList<Vector2> exclusionCenters,
        float exclusionRadiusSq,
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
                    !IsInsideExclusion(cell, exclusionCenters, exclusionRadiusSq) &&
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
                    IsInsideExclusion(cell, exclusionCenters, exclusionRadiusSq) ||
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

    /// <summary>Same test as the rift placement service's sanctuary exclusion: strictly closer than the radius; radius 0 excludes nothing.</summary>
    private static bool IsInsideExclusion(Vector2 candidate, IReadOnlyList<Vector2> centers, float radiusSq)
    {
        if (centers == null || radiusSq <= 0f)
        {
            return false;
        }

        for (int i = 0; i < centers.Count; i++)
        {
            if ((candidate - centers[i]).sqrMagnitude < radiusSq)
            {
                return true;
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

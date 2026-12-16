using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pure PvE vertical pursuit and fallback-patrol decision rules (Doc 24 §9, CA-09, TASK-359).
/// </summary>
public static class EnemyVerticalPursuitRules
{
    public enum VerticalPursuitAction : byte
    {
        FollowMultiLayerPath = 0,
        AttackFromCurrentPosition = 1,
        InvestigateClosestReachablePoint = 2,
        EstablishFallbackPatrolOnCurrentCota = 3
    }

    /// <summary>
    /// Decides what an enemy should do when its target changes cota:
    /// - If a valid multi-layer path exists under the enemy's capabilities -> pursue across cotas.
    /// - Otherwise, if combat rules allow attacking (e.g. ranged LOS) -> attack from current position.
    /// - Otherwise -> investigate closest known reachable position (preserving existing disengage timers).
    /// </summary>
    public static VerticalPursuitAction DecideOnTargetCotaChange(
        bool hasValidMultiLayerPath,
        bool canAttackAcrossCotaFromHere)
    {
        if (hasValidMultiLayerPath)
        {
            return VerticalPursuitAction.FollowMultiLayerPath;
        }

        return canAttackAcrossCotaFromHere
            ? VerticalPursuitAction.AttackFromCurrentPosition
            : VerticalPursuitAction.InvestigateClosestReachablePoint;
    }

    /// <summary>
    /// After an enemy suffers an involuntary fall, checks whether a valid return route to its original
    /// home anchor still exists on the navigation graph. If NOT, returns an alternative patrol anchor
    /// on the enemy's current cota (Doc 24 §9, §11, CA-09; never teleports as a design shortcut).
    /// </summary>
    public static bool TryResolvePostFallHomeAnchor(
        LayeredNavigationGraph graph,
        LayeredAStarSolver solver,
        in EnemyVerticalCapabilities capabilities,
        in SpatialIdentity currentIdentity,
        in SpatialIdentity originalHomeIdentity,
        out SpatialIdentity resolvedHomeAnchor)
    {
        if (graph != null &&
            solver != null &&
            graph.TryWorldToCell(currentIdentity.Position, out int cx, out int cy) &&
            graph.TryWorldToCell(originalHomeIdentity.Position, out int hx, out int hy))
        {
            var start = new LayeredNodeCoord(currentIdentity.FloorIndex, currentIdentity.EffectiveBand, cx, cy);
            var home = new LayeredNodeCoord(originalHomeIdentity.FloorIndex, originalHomeIdentity.EffectiveBand, hx, hy);
            var scratch = new List<LayeredNodeCoord>(32);
            if (solver.TryFindPath(graph, in start, in home, in capabilities, scratch))
            {
                resolvedHomeAnchor = originalHomeIdentity;
                return false; // Original home remains reachable; no fallback needed.
            }
        }

        // Stranded on current cota -> establish alternative patrol anchor at current valid position.
        resolvedHomeAnchor = new SpatialIdentity(
            currentIdentity.FloorIndex,
            currentIdentity.Position,
            currentIdentity.EffectiveBand,
            (float)currentIdentity.EffectiveBand);
        return true;
    }

    /// <summary>
    /// Resolves a safe alternative rest anchor on the enemy's current cota when the original Home Area is no longer
    /// reachable (e.g. a breakable floor ruptured during combat). Ensures the anchor is walkable and not on a fragile
    /// floor without teleporting (GD-28 §7, §10 RI-06, CA-18).
    /// </summary>
    public static bool TryResolveSafeAlternativeHomeAnchor(
        in SpatialIdentity currentIdentity,
        System.Func<Vector2, bool> isSafeNonFragileWalkable,
        out SpatialIdentity resolvedHomeAnchor)
    {
        if (isSafeNonFragileWalkable == null || isSafeNonFragileWalkable(currentIdentity.Position))
        {
            resolvedHomeAnchor = new SpatialIdentity(
                currentIdentity.FloorIndex,
                currentIdentity.Position,
                currentIdentity.EffectiveBand,
                (float)currentIdentity.EffectiveBand);
            return true;
        }

        // Local neighborhood search on the current cota (spiral offsets) to avoid resting directly on fragile surfaces.
        float[] radii = { 0.75f, 1.5f, 2.25f, 3.0f };
        for (int r = 0; r < radii.Length; r++)
        {
            float dist = radii[r];
            for (int a = 0; a < 8; a++)
            {
                float angle = a * (Mathf.PI * 0.25f);
                Vector2 candidate = currentIdentity.Position + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * dist;
                if (isSafeNonFragileWalkable(candidate))
                {
                    resolvedHomeAnchor = new SpatialIdentity(
                        currentIdentity.FloorIndex,
                        candidate,
                        currentIdentity.EffectiveBand,
                        (float)currentIdentity.EffectiveBand);
                    return true;
                }
            }
        }

        resolvedHomeAnchor = new SpatialIdentity(
            currentIdentity.FloorIndex,
            currentIdentity.Position,
            currentIdentity.EffectiveBand,
            (float)currentIdentity.EffectiveBand);
        return false;
    }
}

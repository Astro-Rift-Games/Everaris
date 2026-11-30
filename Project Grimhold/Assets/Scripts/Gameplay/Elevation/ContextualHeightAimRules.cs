using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Candidate target evaluated under the aiming cursor for contextual height aiming (Doc 24 §6.1).
/// </summary>
public readonly struct ContextualAimCandidate
{
    public EntityId Id { get; }
    public SpatialIdentity Identity { get; }
    public bool IsVisible { get; }
    public bool IsValidTarget { get; }

    public ContextualAimCandidate(EntityId id, SpatialIdentity identity, bool isVisible, bool isValidTarget)
    {
        Id = id;
        Identity = identity;
        IsVisible = isVisible;
        IsValidTarget = isValidTarget;
    }
}

/// <summary>
/// Pure contextual height aiming rules (Doc 24 §6.1, CA-04, TASK-357).
/// - Evaluates cursor and visible targets under cursor at projectile spawn time.
/// - Prioritizes targets on the attacker's own cota when overlapping in XY.
/// - Computes ONLY the vertical slope (dz per horizontal world unit) locked at spawn.
/// - NEVER corrects horizontal aim direction, NEVER predicts movement, NEVER homes.
/// - If no valid visible target is under the cursor, fires flat on the attacker's layer (slope = 0).
/// </summary>
public static class ContextualHeightAimRules
{
    public const float DefaultCursorSelectionRadius = 0.85f;
    private const float MinHorizontalDistance = 0.05f;

    public static float ResolveVerticalSlopeAtSpawn(
        in SpatialIdentity shooter,
        Vector2 cursorWorldPosition,
        IReadOnlyList<ContextualAimCandidate> candidates,
        out EntityId lockedTargetId,
        ElevationConfig config = null)
    {
        lockedTargetId = default;
        if (candidates == null || candidates.Count == 0)
        {
            return 0f;
        }

        float cursorRadius = config != null ? config.ContextualAimCursorRadius : DefaultCursorSelectionRadius;
        float radiusSqr = cursorRadius * cursorRadius;

        bool foundSameCota = false;
        float bestSameCotaDistSqr = float.PositiveInfinity;
        ContextualAimCandidate bestSameCota = default;

        bool foundOtherCota = false;
        float bestOtherCotaDistSqr = float.PositiveInfinity;
        ContextualAimCandidate bestOtherCota = default;

        for (int i = 0; i < candidates.Count; i++)
        {
            ContextualAimCandidate c = candidates[i];
            if (!c.IsValidTarget || !c.IsVisible || c.Identity.FloorIndex != shooter.FloorIndex)
            {
                continue;
            }

            float cursorDistSqr = (c.Identity.Position - cursorWorldPosition).sqrMagnitude;
            if (cursorDistSqr > radiusSqr)
            {
                continue;
            }

            bool sameCota = c.Identity.EffectiveBand == shooter.EffectiveBand;
            if (sameCota)
            {
                if (cursorDistSqr < bestSameCotaDistSqr)
                {
                    bestSameCotaDistSqr = cursorDistSqr;
                    bestSameCota = c;
                    foundSameCota = true;
                }
            }
            else
            {
                if (cursorDistSqr < bestOtherCotaDistSqr)
                {
                    bestOtherCotaDistSqr = cursorDistSqr;
                    bestOtherCota = c;
                    foundOtherCota = true;
                }
            }
        }

        // Doc 24 §6.1: Prioritize attacker's own cota when targets overlap in XY.
        if (foundSameCota)
        {
            lockedTargetId = bestSameCota.Id;
            return ComputeSlope(shooter.Position, shooter.LogicalHeight, bestSameCota.Identity.Position, bestSameCota.Identity.LogicalHeight);
        }

        if (foundOtherCota)
        {
            lockedTargetId = bestOtherCota.Id;
            return ComputeSlope(shooter.Position, shooter.LogicalHeight, bestOtherCota.Identity.Position, bestOtherCota.Identity.LogicalHeight);
        }

        // No valid visible target under cursor -> fire flat on attacker's layer.
        return 0f;
    }

    public static float ComputeSlope(Vector2 originXY, float originHeight, Vector2 targetXY, float targetHeight)
    {
        float horizDist = Vector2.Distance(originXY, targetXY);
        if (horizDist < MinHorizontalDistance)
        {
            return 0f;
        }

        return (targetHeight - originHeight) / horizDist;
    }
}

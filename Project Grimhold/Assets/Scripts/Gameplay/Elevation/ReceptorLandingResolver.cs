using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Resolves final landing coordinates when a receptor is occupied by simultaneous falls or
/// standing entities (Doc 24 §11: minimum valid offset to a free walkable position).
/// </summary>
public static class ReceptorLandingResolver
{
    public const float DefaultEntityClearanceRadius = 0.75f;
    private const int RadialSamples = 8;
    private const int MaxRings = 3;

    /// <summary>
    /// Pure deterministic landing offset resolver tested in EditMode without Unity physics.
    /// </summary>
    public static Vector2 ResolveMinimumFreePosition(
        Vector2 receptorCenter,
        IReadOnlyList<Vector2> occupiedSameCotaPositions,
        float clearanceRadius = DefaultEntityClearanceRadius,
        System.Func<Vector2, bool> isWalkablePredicate = null)
    {
        float minDistSqr = clearanceRadius * clearanceRadius;
        if (IsCandidateValid(receptorCenter, occupiedSameCotaPositions, minDistSqr, isWalkablePredicate))
        {
            return receptorCenter;
        }

        for (int ring = 1; ring <= MaxRings; ring++)
        {
            float radius = clearanceRadius * ring;
            for (int i = 0; i < RadialSamples; i++)
            {
                float angle = (i * Mathf.PI * 2f) / RadialSamples;
                Vector2 candidate = receptorCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                if (IsCandidateValid(candidate, occupiedSameCotaPositions, minDistSqr, isWalkablePredicate))
                {
                    return candidate;
                }
            }
        }

        return receptorCenter;
    }

    /// <summary>
    /// Runtime helper resolving a free landing point against registered entities on the target cota.
    /// </summary>
    public static Vector2 ResolveLandingPosition(
        Vector2 receptorCenter,
        byte floorIndex,
        ElevationBand targetBand,
        EntityRegistry registry,
        EntityId selfId,
        float clearanceRadius = DefaultEntityClearanceRadius)
    {
        if (registry == null)
        {
            return receptorCenter;
        }

        var occupied = new List<Vector2>(8);
        foreach (ICharacter character in registry.Characters)
        {
            if (character == null || !character.IsAlive || character.Id == selfId)
            {
                continue;
            }

            if (character is Component comp)
            {
                SpatialIdentity id = registry.ResolveSpatialIdentityOrDefault(character.Id, comp.transform.position);
                if (id.FloorIndex == floorIndex && id.EffectiveBand == targetBand)
                {
                    occupied.Add(comp.transform.position);
                }
            }
        }

        return ResolveMinimumFreePosition(receptorCenter, occupied, clearanceRadius);
    }

    private static bool IsCandidateValid(
        Vector2 candidate,
        IReadOnlyList<Vector2> occupied,
        float minDistSqr,
        System.Func<Vector2, bool> isWalkablePredicate)
    {
        if (isWalkablePredicate != null && !isWalkablePredicate(candidate))
        {
            return false;
        }

        if (occupied != null)
        {
            for (int i = 0; i < occupied.Count; i++)
            {
                if ((candidate - occupied[i]).sqrMagnitude < minDistSqr)
                {
                    return false;
                }
            }
        }

        return true;
    }
}

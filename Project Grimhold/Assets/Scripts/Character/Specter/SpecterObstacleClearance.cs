using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>
    /// Clearance check of a Spectral Displacement destination (TASK-285, TASK-357, TASK-377): a candidate point is blocked when
    /// a world or obstacle collider of the Specter's floor and band overlaps the circle of the given radius around it.
    /// </summary>
    public static class SpecterObstacleClearance
    {
        /// <param name="buffer">Caller-owned non-alloc buffer; its contents are overwritten.</param>
        public static bool IsPointBlocked(
            Vector2 point,
            float radius,
            LayerMask obstacleLayer,
            byte floor,
            ElevationBand band,
            Collider2D[] buffer)
        {
            int hitCount = Physics2D.OverlapCircleNonAlloc(point, radius, buffer, obstacleLayer);
            for (int h = 0; h < hitCount; h++)
            {
                Collider2D col = buffer[h];
                if (col == null) continue;
                ElevationSurfaceInfo surface = ElevationColliderRegistry.Active.ResolveOrDefault(col);
                if (ElevationCollisionRules.ShouldCollideWithSurface(floor, band, in surface))
                {
                    return true;
                }
            }

            return false;
        }
    }
}

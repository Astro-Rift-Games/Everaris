using System.Collections.Generic;
using UnityEngine;

namespace Spawning
{
    /// <summary>
    /// Spatial spawn-point validation per MVP enemy profile (Doc 10 §9.1, Bone Golem §7):
    /// checks obstacle clearance on the spawn point's elevation band and excludes fragile floors
    /// for heavy enemies (<see cref="MvpEnemyProfile.AllowsFragileFloorSpawn"/> == false).
    /// </summary>
    public static class EnemySpawnSpatialRules
    {
        private static readonly Collider2D[] ClearanceOverlapBuffer = new Collider2D[16];

        public static bool HasClearanceAtPoint(
            Vector2 position,
            float minClearanceRadius,
            LayerMask obstacleMask,
            byte floorIndex = 0,
            ElevationBand band = ElevationBand.Base)
        {
            if (minClearanceRadius <= 0f || obstacleMask.value == 0)
            {
                return true;
            }

            var filter = new ContactFilter2D
            {
                useLayerMask = true,
                layerMask = obstacleMask,
                useTriggers = false
            };

            int count = Physics2D.OverlapCircle(position, minClearanceRadius, filter, ClearanceOverlapBuffer);
            if (count <= 0)
            {
                return true;
            }

            ElevationColliderRegistry registry = ElevationColliderRegistry.Active;
            for (int i = 0; i < count && i < ClearanceOverlapBuffer.Length; i++)
            {
                Collider2D col = ClearanceOverlapBuffer[i];
                if (col == null)
                {
                    continue;
                }

                ElevationSurfaceInfo surface = registry.ResolveOrDefault(col);
                if (ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, band, in surface))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsPointOnFragileFloor(
            Vector2 position,
            byte floorIndex = 0,
            ElevationBand band = ElevationBand.Base)
        {
            IReadOnlyList<NetworkBreakableFloor> floors = NetworkBreakableFloor.Active;
            if (floors == null || floors.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < floors.Count; i++)
            {
                NetworkBreakableFloor floor = floors[i];
                if (floor == null || floor.IsOpenAperture)
                {
                    continue;
                }

                if (floor.FloorIndex != floorIndex || floor.UpperBand != band)
                {
                    continue;
                }

                Bounds bounds = floor.WorldBounds;
                Vector3 samplePoint = new Vector3(position.x, position.y, bounds.center.z);
                if (bounds.Contains(samplePoint))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsSpawnPointValidForProfile(
            string enemyId,
            Vector2 position,
            LayerMask obstacleMask,
            byte floorIndex = 0,
            ElevationBand band = ElevationBand.Base)
        {
            if (!MvpEnemyCatalog.TryGetProfile(enemyId, out MvpEnemyProfile profile))
            {
                return HasClearanceAtPoint(position, 0.45f, obstacleMask, floorIndex, band);
            }

            if (!profile.AllowsFragileFloorSpawn && IsPointOnFragileFloor(position, floorIndex, band))
            {
                return false;
            }

            return HasClearanceAtPoint(position, profile.MinClearanceRadius, obstacleMask, floorIndex, band);
        }
    }
}

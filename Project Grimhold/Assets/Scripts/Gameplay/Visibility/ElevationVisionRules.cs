using System.Collections.Generic;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Represents an open floor aperture (permanent opening or broken floor) permitting
    /// partial bidirectional line of sight between two elevation bands (Doc 24 §4, §5).
    /// </summary>
    public readonly struct ElevationVisionAperture
    {
        public byte FloorIndex { get; }
        public ElevationBand UpperBand { get; }
        public ElevationBand LowerBand { get; }
        public Vector2 Center { get; }
        public Vector2 HalfExtents { get; }

        public ElevationVisionAperture(
            byte floorIndex,
            ElevationBand upperBand,
            ElevationBand lowerBand,
            Vector2 center,
            Vector2 halfExtents)
        {
            FloorIndex = floorIndex;
            UpperBand = ElevationMath.ClampBand((int)upperBand);
            LowerBand = ElevationMath.ClampBand((int)lowerBand);
            Center = center;
            HalfExtents = new Vector2(Mathf.Max(0.05f, halfExtents.x), Mathf.Max(0.05f, halfExtents.y));
        }

        public bool ConnectsBands(ElevationBand a, ElevationBand b)
        {
            int minAB = Mathf.Min((int)a, (int)b);
            int maxAB = Mathf.Max((int)a, (int)b);
            return minAB >= (int)LowerBand && maxAB <= (int)UpperBand;
        }
    }

    /// <summary>
    /// Pure cross-cota line-of-sight rules (Doc 24 §5, TASK-358).
    /// - Same vision radius across all cotas; bidirectional LOS when unobstructed.
    /// - Solid floors block sight between different cotas unless the sight segment passes through an open aperture.
    /// - Attacking or dealing damage never auto-reveals the attacker.
    /// </summary>
    public static class ElevationVisionRules
    {
        public static bool HasCrossCotaSightPath(
            in SpatialIdentity viewer,
            in SpatialIdentity target,
            IReadOnlyList<ElevationVisionAperture> openApertures)
        {
            if (viewer.FloorIndex != target.FloorIndex)
            {
                return false;
            }

            if (viewer.EffectiveBand == target.EffectiveBand)
            {
                return true;
            }

            if (openApertures == null || openApertures.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < openApertures.Count; i++)
            {
                ElevationVisionAperture aperture = openApertures[i];
                if (aperture.FloorIndex != viewer.FloorIndex)
                {
                    continue;
                }

                if (!aperture.ConnectsBands(viewer.EffectiveBand, target.EffectiveBand))
                {
                    continue;
                }

                if (SegmentIntersectsAabb(viewer.Position, target.Position, aperture.Center, aperture.HalfExtents))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Slab intersection test between 2D segment [a, b] and axis-aligned box.</summary>
        public static bool SegmentIntersectsAabb(Vector2 a, Vector2 b, Vector2 center, Vector2 halfExtents)
        {
            Vector2 min = center - halfExtents;
            Vector2 max = center + halfExtents;
            Vector2 d = b - a;

            float tMin = 0f;
            float tMax = 1f;

            if (!ClipAxis(a.x, d.x, min.x, max.x, ref tMin, ref tMax)) return false;
            if (!ClipAxis(a.y, d.y, min.y, max.y, ref tMin, ref tMax)) return false;
            return tMax >= tMin;
        }

        private static bool ClipAxis(float origin, float delta, float min, float max, ref float tMin, ref float tMax)
        {
            if (Mathf.Abs(delta) < 0.000001f)
            {
                return origin >= min && origin <= max;
            }

            float inv = 1f / delta;
            float t1 = (min - origin) * inv;
            float t2 = (max - origin) * inv;
            if (t1 > t2) (t1, t2) = (t2, t1);

            tMin = Mathf.Max(tMin, t1);
            tMax = Mathf.Min(tMax, t2);
            return tMin <= tMax;
        }
    }
}

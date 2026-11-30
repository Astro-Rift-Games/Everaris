using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Pure local dynamic-occlusion rules for upper geometry sectors (Doc 24 §4, §13, CA-02, TASK-358).
    /// Strictly local presentation: never affects physics, navigation or networked state.
    /// Hide transition: 0.15s to 0% opacity (no delay, no residual silhouette).
    /// Restore transition: 0.25s to 100% opacity.
    /// </summary>
    public static class DynamicOcclusionRules
    {
        public const float DefaultHideSeconds = 0.15f;
        public const float DefaultRestoreSeconds = 0.25f;

        /// <summary>
        /// Determines whether an upper sector covering <paramref name="sectorCenter"/> ± <paramref name="sectorHalfExtents"/>
        /// on <paramref name="sectorBand"/> must be hidden for the local viewer.
        /// - Viewer underneath (lower cota and inside sector XY footprint): hidden (target opacity 0).
        /// - Viewer outside footprint or on/above sector band: visible (target opacity 1).
        /// </summary>
        public static bool ShouldHideSector(
            byte viewerFloor,
            ElevationBand viewerBand,
            Vector2 viewerPosition,
            byte sectorFloor,
            ElevationBand sectorBand,
            Vector2 sectorCenter,
            Vector2 sectorHalfExtents)
        {
            if (viewerFloor != sectorFloor)
            {
                return false;
            }

            if ((int)viewerBand >= (int)sectorBand)
            {
                return false;
            }

            Vector2 delta = viewerPosition - sectorCenter;
            return Mathf.Abs(delta.x) <= sectorHalfExtents.x &&
                   Mathf.Abs(delta.y) <= sectorHalfExtents.y;
        }

        /// <summary>
        /// Evaluates target opacity including progressive adaptation while traversing a structural stair.
        /// </summary>
        public static float ResolveTargetOpacity(
            byte viewerFloor,
            ElevationBand viewerBand,
            float viewerLogicalHeight,
            Vector2 viewerPosition,
            byte sectorFloor,
            ElevationBand sectorBand,
            Vector2 sectorCenter,
            Vector2 sectorHalfExtents,
            ElevationConfig config = null)
        {
            float hiddenOpacity = config != null ? config.SectorHiddenOpacity : 0f;
            float visibleOpacity = config != null ? config.SectorVisibleOpacity : 1f;

            if (viewerFloor != sectorFloor)
            {
                return visibleOpacity;
            }

            Vector2 delta = viewerPosition - sectorCenter;
            bool insideFootprint = Mathf.Abs(delta.x) <= sectorHalfExtents.x &&
                                   Mathf.Abs(delta.y) <= sectorHalfExtents.y;
            if (!insideFootprint)
            {
                return visibleOpacity;
            }

            float sectorHeight = (float)sectorBand;
            if (viewerLogicalHeight >= sectorHeight - 0.01f)
            {
                return visibleOpacity;
            }

            if (viewerLogicalHeight <= sectorHeight - 1.0f + 0.01f)
            {
                return hiddenOpacity;
            }

            // Progressive adaptation while traversing a structural stair between lower and upper bands.
            float t = Mathf.Clamp01(viewerLogicalHeight - (sectorHeight - 1.0f));
            return Mathf.Lerp(hiddenOpacity, visibleOpacity, t);
        }

        /// <summary>
        /// Steps a sector's local opacity toward <paramref name="targetOpacity"/> using 0.15s hide / 0.25s restore
        /// timings with zero initial delay (Doc 24 §4).
        /// </summary>
        public static float StepOpacity(
            float currentOpacity,
            float targetOpacity,
            float deltaTime,
            ElevationConfig config = null)
        {
            currentOpacity = Mathf.Clamp01(currentOpacity);
            targetOpacity = Mathf.Clamp01(targetOpacity);
            if (Mathf.Approximately(currentOpacity, targetOpacity) || deltaTime <= 0f)
            {
                return currentOpacity;
            }

            bool hiding = targetOpacity < currentOpacity;
            float duration = hiding
                ? (config != null ? config.SectorHideDurationSeconds : DefaultHideSeconds)
                : (config != null ? config.SectorRestoreDurationSeconds : DefaultRestoreSeconds);

            if (duration <= 0.0001f)
            {
                return targetOpacity;
            }

            float maxDelta = deltaTime / duration;
            return Mathf.MoveTowards(currentOpacity, targetOpacity, maxDelta);
        }
    }
}

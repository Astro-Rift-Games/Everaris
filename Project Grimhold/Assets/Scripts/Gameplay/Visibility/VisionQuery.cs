using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// One frame of the local viewer's vision: shape parameters, live obstacle occlusion and the
    /// fade timings that soften visibility changes.
    /// Built by the local <see cref="IVisionViewer"/> and consumed by visibility targets. Presentation only.
    /// </summary>
    public readonly struct VisionQuery
    {
        private readonly Vector2 _origin;
        private readonly Vector2 _facing;
        private readonly float _nearRadius;
        private readonly float _coneHalfAngleCosine;
        private readonly ContactFilter2D _obstacleFilter;
        private readonly RaycastHit2D[] _hitBuffer;
        private readonly Transform _viewerRoot;
        private readonly VisibilityFadeTimings _fadeTimings;
        private readonly float _distanceMultiplier;
        private readonly float _halfAngleDegrees;
        private readonly float _edgeSoftDegrees;
        private readonly byte _viewerFloorIndex;
        private readonly ElevationBand _viewerBand;
        private readonly float _viewerLogicalHeight;

        public VisionQuery(
            Vector2 origin,
            Vector2 facing,
            float nearRadius,
            float coneHalfAngleCosine,
            LayerMask obstacleLayer,
            RaycastHit2D[] hitBuffer,
            Transform viewerRoot,
            VisibilityFadeTimings fadeTimings,
            float distanceMultiplier = 1f,
            float edgeSoftDegrees = 0f,
            byte viewerFloorIndex = 0,
            ElevationBand viewerBand = ElevationBand.Base,
            float viewerLogicalHeight = 0f)
        {
            _origin = origin;
            _facing = facing;
            _nearRadius = nearRadius;
            _coneHalfAngleCosine = coneHalfAngleCosine;
            _hitBuffer = hitBuffer;
            _viewerRoot = viewerRoot;
            _fadeTimings = fadeTimings;
            _distanceMultiplier = distanceMultiplier > 0f ? distanceMultiplier : 1f;
            _halfAngleDegrees = Mathf.Acos(Mathf.Clamp(coneHalfAngleCosine, -1f, 1f)) * Mathf.Rad2Deg;
            _edgeSoftDegrees = Mathf.Max(0f, edgeSoftDegrees);
            _viewerFloorIndex = viewerFloorIndex;
            _viewerBand = ElevationMath.ClampBand((int)viewerBand);
            _viewerLogicalHeight = ElevationMath.ClampLogicalHeight(viewerLogicalHeight);
            _obstacleFilter = new ContactFilter2D
            {
                useLayerMask = true,
                layerMask = obstacleLayer,
                useTriggers = false
            };
        }

        public byte ViewerFloorIndex => _viewerFloorIndex;
        public ElevationBand ViewerBand => _viewerBand;
        public float ViewerLogicalHeight => _viewerLogicalHeight;
        public SpatialIdentity ViewerSpatialIdentity =>
            new SpatialIdentity(_viewerFloorIndex, _origin, _viewerBand, _viewerLogicalHeight);

        public Vector2 Origin => _origin;

        public Vector2 Facing => _facing;

        public float NearRadius => _nearRadius;

        public float ConeHalfAngleCosine => _coneHalfAngleCosine;

        public Transform ViewerRoot => _viewerRoot;

        public VisibilityFadeTimings FadeTimings => _fadeTimings;

        public float DistanceMultiplier => _distanceMultiplier > 0f ? _distanceMultiplier : 1f;

        /// <summary>Width in degrees of the band just inside the cone edge across which dynamic entities fade.</summary>
        public float EdgeSoftDegrees => _edgeSoftDegrees;

        /// <summary>Opacity factor (0..1) of a dynamic entity at <paramref name="point"/> from its position against the cone edge.</summary>
        public float ConeEdgeFactor(Vector2 point) =>
            VisionConeRules.EdgeFactor(_origin, _facing, point, _nearRadius, _halfAngleDegrees, _edgeSoftDegrees);

        /// <summary>
        /// Returns whether no obstacle collider outside <paramref name="targetRoot"/> or the viewer
        /// blocks the line to <paramref name="point"/>. When <paramref name="requiresCone"/> is true the
        /// point must also lie inside the near radius or the facing cone; static objects pass false so
        /// only obstacles hide them.
        /// </summary>
        public bool IsPointVisible(Vector2 point, Transform targetRoot, bool requiresCone)
        {
            if (_hitBuffer == null ||
                (requiresCone &&
                 !VisionConeRules.IsWithinVisionShape(_origin, _facing, point, _nearRadius, _coneHalfAngleCosine)))
            {
                return false;
            }

            int hitCount = Physics2D.Linecast(_origin, point, _obstacleFilter, _hitBuffer);
            if (SmokeZoneRegistry.IsLineOccluded(_origin, point, floorIndex: _viewerFloorIndex, band: _viewerBand, filterByElevation: true))
            {
                return false;
            }
            for (int i = 0; i < hitCount; i++)
            {
                Collider2D hitCollider = _hitBuffer[i].collider;
                if (hitCollider == null || BelongsTo(hitCollider.transform, targetRoot) ||
                    BelongsTo(hitCollider.transform, _viewerRoot))
                {
                    continue;
                }

                ElevationSurfaceInfo surface = ElevationColliderRegistry.Active.ResolveOrDefault(hitCollider);
                if (!ElevationCollisionRules.ShouldCollideWithSurface(_viewerFloorIndex, _viewerBand, in surface))
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        /// <summary>
        /// Evaluates cross-cota visibility: verifies solid floor/aperture sight path (Doc 24 §5)
        /// before delegating to 2D cone and obstacle occlusion.
        /// </summary>
        public bool IsPointVisibleAtElevation(
            in SpatialIdentity targetIdentity,
            Transform targetRoot,
            bool requiresCone,
            System.Collections.Generic.IReadOnlyList<ElevationVisionAperture> openApertures = null)
        {
            SpatialIdentity viewerIdentity = ViewerSpatialIdentity;
            if (viewerIdentity.FloorIndex != targetIdentity.FloorIndex)
            {
                return false;
            }

            if (viewerIdentity.EffectiveBand != targetIdentity.EffectiveBand)
            {
                if (openApertures != null)
                {
                    if (!ElevationVisionRules.HasCrossCotaSightPath(in viewerIdentity, in targetIdentity, openApertures))
                    {
                        return false;
                    }
                }
                else if (!HasRuntimeOpenApertureOnSegment(viewerIdentity, targetIdentity))
                {
                    return false;
                }
            }

            return IsPointVisible(targetIdentity.Position, targetRoot, requiresCone);
        }

        private static bool HasRuntimeOpenApertureOnSegment(in SpatialIdentity viewer, in SpatialIdentity target)
        {
            var floors = NetworkBreakableFloor.Active;
            for (int i = 0; i < floors.Count; i++)
            {
                NetworkBreakableFloor floor = floors[i];
                if (floor == null || !floor.IsOpenAperture || floor.FloorIndex != viewer.FloorIndex)
                {
                    continue;
                }

                var aperture = new ElevationVisionAperture(
                    floor.FloorIndex,
                    floor.UpperBand,
                    floor.LowerBand,
                    floor.transform.position,
                    floor.FootprintHalfExtents);
                if (aperture.ConnectsBands(viewer.EffectiveBand, target.EffectiveBand) &&
                    ElevationVisionRules.SegmentIntersectsAabb(viewer.Position, target.Position, aperture.Center, aperture.HalfExtents))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Returns the distance from the origin along normalized <paramref name="direction"/> to
        /// the first obstacle outside the viewer root, using the same ObstacleLayer filter as
        /// IsPointVisible and ignoring triggers. Returns <paramref name="maxDistance"/> when clear,
        /// or zero when maxDistance is non-positive or there is no hit buffer (fail-closed).
        /// </summary>
        public float CastOcclusion(Vector2 direction, float maxDistance)
        {
            if (maxDistance <= 0f || _hitBuffer == null)
            {
                return 0f;
            }

            int hitCount = Physics2D.Raycast(_origin, direction, _obstacleFilter, _hitBuffer, maxDistance);
            float nearestDistance = maxDistance;
            for (int i = 0; i < hitCount; i++)
            {
                Collider2D hitCollider = _hitBuffer[i].collider;
                if (hitCollider == null || BelongsTo(hitCollider.transform, _viewerRoot))
                {
                    continue;
                }

                ElevationSurfaceInfo surface = ElevationColliderRegistry.Active.ResolveOrDefault(hitCollider);
                if (!ElevationCollisionRules.ShouldCollideWithSurface(_viewerFloorIndex, _viewerBand, in surface))
                {
                    continue;
                }

                nearestDistance = Mathf.Min(nearestDistance, _hitBuffer[i].distance);
            }

            nearestDistance = SmokeZoneRegistry.CastOcclusion(
                _origin,
                direction,
                nearestDistance,
                floorIndex: _viewerFloorIndex,
                band: _viewerBand,
                filterByElevation: true);
            return nearestDistance;
        }

        private static bool BelongsTo(Transform candidate, Transform root)
        {
            return root != null && candidate.IsChildOf(root);
        }
    }
}

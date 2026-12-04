using System.Collections.Generic;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Scene-level local presentation system. Each frame it asks the spectated viewer, or else the
    /// single registered local viewer, for a vision query and fades every registered target in or
    /// out according to whether that viewer sees it, using the viewer's grace and fade timings.
    /// Without a viewer every target is hidden immediately (fail-closed). It never touches
    /// gameplay, colliders or networked state.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class EntityVisibilitySystem : MonoBehaviour
    {
        private IVisionViewer _localViewer;
        private IVisionViewer _spectatedViewer;

        private readonly List<IVisibilityTarget> _targets = new List<IVisibilityTarget>();
        private readonly Dictionary<IVisibilityTarget, VisibilityFadeState> _fadeStates =
            new Dictionary<IVisibilityTarget, VisibilityFadeState>();
        private readonly Dictionary<IVisibilityTarget, float> _appliedAlphas =
            new Dictionary<IVisibilityTarget, float>();

        // Scene-scoped per-expedition Fog of War memory (Doc 24 §5, CA-03, TASK-358).
        private const float FogSampleMinIntervalSeconds = 0.12f;
        private const float FogDynamicRefreshIntervalSeconds = 0.35f;
        private const float FogPositionDeltaThresholdSqr = 0.25f; // 0.5m (half a 1m grid cell)
        private const float FogFacingDotThreshold = 0.985f;       // ~10 degrees
        private const float FogRayStepSize = 0.75f;
        private const int FogMinRayCount = 12;
        private const int FogMaxRayCount = 32;

        private readonly ElevationFogOfWarMemory _fogOfWarMemory = new ElevationFogOfWarMemory();
        private int _lastDynamicOcclusionFrame = -1;
        private bool _fogMemoryTrackingEnabled;
        private bool _hasFogOfWarSample;
        private byte _lastFogFloor;
        private ElevationBand _lastFogBand;
        private Vector2 _lastFogOrigin;
        private Vector2 _lastFogFacing;
        private float _lastFogNearRadius;
        private float _lastFogConeCosine;
        private float _lastFogSampleTime;
        private int _lastFogDynamicCount;
        private int _fogMemoryEvaluationCount;
        private int _lastFogRayCastCount;

        internal int FogMemoryEvaluationCountForTests => _fogMemoryEvaluationCount;
        internal int LastFogRayCastCountForTests => _lastFogRayCastCount;
        public bool IsFogOfWarTrackingActive => _fogMemoryTrackingEnabled || HasSceneElevationFogConsumers();

        public ElevationFogOfWarMemory FogOfWarMemory
        {
            get
            {
                _fogMemoryTrackingEnabled = true;
                if (!_hasFogOfWarSample && TryBuildActiveQuery(out VisionQuery activeQuery))
                {
                    EvaluateFogOfWarMemory(
                        in activeQuery,
                        activeQuery.ViewerSpatialIdentity,
                        Time.unscaledTime,
                        CountDynamicFogEntities());
                }

                return _fogOfWarMemory;
            }
        }

        /// <summary>
        /// Explicitly enables or disables continuous Fog of War memory tracking (e.g. for a future
        /// FoW renderer or minimap). Single-cota scenes with no active consumer incur zero sampling cost.
        /// </summary>
        public void SetFogOfWarTrackingEnabled(bool enabled)
        {
            _fogMemoryTrackingEnabled = enabled;
            if (!enabled)
            {
                InvalidateFogSampleCache();
            }
        }

        private void Awake()
        {
            ResetFogOfWarTrackingState();
        }

        private void OnDestroy()
        {
            ResetFogOfWarTrackingState();
            if (AudioManager.Instance != null)
            {
                AudioManager.Instance.ResetListenerElevationContext();
            }
        }

        internal void MarkDynamicOcclusionEvaluatedThisFrame()
        {
            _lastDynamicOcclusionFrame = Time.frameCount;
        }

        /// <summary>
        /// Registers an entity fully hidden; it fades in once the viewer sees it.
        /// </summary>
        public void Register(IVisibilityTarget target)
        {
            if (target == null || _targets.Contains(target))
            {
                return;
            }

            _targets.Add(target);
            target.ApplyVisibility(0f);
            _fadeStates[target] = VisibilityFadeState.Hidden;
            _appliedAlphas[target] = 0f;
        }

        /// <summary>
        /// Removes an entity from evaluation. Its current visual state is left unchanged.
        /// </summary>
        public void Unregister(IVisibilityTarget target)
        {
            if (target != null)
            {
                _targets.Remove(target);
                _fadeStates.Remove(target);
                _appliedAlphas.Remove(target);
            }
        }

        /// <summary>
        /// Registers the single vision producer belonging to this peer's current
        /// local raid avatar. Proxy avatars must never register a viewer.
        /// </summary>
        public void RegisterLocalViewer(IVisionViewer viewer)
        {
            if (viewer != null)
            {
                _localViewer = viewer;
            }
        }

        /// <summary>
        /// Clears the viewer only when the caller still owns it, so an old
        /// avatar cannot clear a replacement avatar's local vision.
        /// </summary>
        public void UnregisterLocalViewer(IVisionViewer viewer)
        {
            if (ReferenceEquals(_localViewer, viewer))
            {
                _localViewer = null;
                if (_spectatedViewer == null && AudioManager.Instance != null)
                {
                    AudioManager.Instance.ResetListenerElevationContext();
                }
            }
        }

        /// <summary>
        /// Shows the world through a spectated avatar's vision. While set, it takes
        /// precedence over the local viewer.
        /// </summary>
        public void SetSpectatedViewer(IVisionViewer viewer)
        {
            _spectatedViewer = viewer;
        }

        /// <summary>
        /// Clears the spectated viewer only when the caller still owns it.
        /// </summary>
        public void ClearSpectatedViewer(IVisionViewer viewer)
        {
            if (ReferenceEquals(_spectatedViewer, viewer))
            {
                _spectatedViewer = null;
                if (_localViewer == null && AudioManager.Instance != null)
                {
                    AudioManager.Instance.ResetListenerElevationContext();
                }
            }
        }

        private void LateUpdate()
        {
            bool hasQuery = TryBuildActiveQuery(out VisionQuery query);
            VisibilityFadeTimings timings = hasQuery ? query.FadeTimings : VisibilityFadeTimings.Instant;
            float deltaTime = Time.deltaTime;

            if (hasQuery)
            {
                SpatialIdentity viewerIdentity = query.ViewerSpatialIdentity;

                // TASK-360: Keep local audio listener elevation aligned with the active viewer.
                if (AudioManager.Instance != null)
                {
                    AudioManager.Instance.SetListenerElevationContext(viewerIdentity.FloorIndex, viewerIdentity.EffectiveBand);
                }

                // TASK-358: Drive dynamic roof/gallery occlusion in production scenes even without a separate controller.
                if (_lastDynamicOcclusionFrame != Time.frameCount)
                {
                    var sectors = DynamicOcclusionSector.Active;
                    for (int s = 0; s < sectors.Count; s++)
                    {
                        DynamicOcclusionSector sector = sectors[s];
                        if (sector != null)
                        {
                            sector.EvaluateForViewer(in viewerIdentity, deltaTime);
                        }
                    }
                    _lastDynamicOcclusionFrame = Time.frameCount;
                }

                if (IsFogOfWarTrackingActive)
                {
                    UpdateFogOfWarMemory(in query, in viewerIdentity);
                }
            }
            else
            {
                InvalidateFogSampleCache();
            }

            for (int i = _targets.Count - 1; i >= 0; i--)
            {
                IVisibilityTarget target = _targets[i];
                if (target == null || (target is Object unityObject && unityObject == null))
                {
                    _fadeStates.Remove(target);
                    _appliedAlphas.Remove(target);
                    _targets.RemoveAt(i);
                    continue;
                }

                bool seen = hasQuery && IsVisibleToViewer(target, in query);
                if (!_fadeStates.TryGetValue(target, out VisibilityFadeState previous))
                {
                    previous = VisibilityFadeState.Hidden;
                }

                VisibilityFadeState next = VisibilityFadeRules.Step(previous, seen, deltaTime, timings);
                _fadeStates[target] = next;
                // Dynamic entities also fade across the cone edge instead of popping.
                float alpha = hasQuery ? next.Alpha * EdgeFactorForViewer(target, in query) : next.Alpha;
                if (!_appliedAlphas.TryGetValue(target, out float applied) || applied != alpha)
                {
                    _appliedAlphas[target] = alpha;
                    target.ApplyVisibility(alpha);
                }
            }
        }

        /// <summary>
        /// Builds this frame's query from the spectated viewer, else the local viewer.
        /// Returns false when there is no viewer; callers must treat that as fail-closed.
        /// </summary>
        public bool TryBuildActiveQuery(out VisionQuery query)
        {
            query = default;
            if (IsAlive(ref _spectatedViewer))
            {
                return _spectatedViewer.TryBuildQuery(out query);
            }

            return IsAlive(ref _localViewer) && _localViewer.TryBuildQuery(out query);
        }

        private static bool IsAlive(ref IVisionViewer viewer)
        {
            if (viewer == null || (viewer is Object viewerObject && viewerObject == null))
            {
                viewer = null;
                return false;
            }

            return true;
        }

        private static float EdgeFactorForViewer(IVisibilityTarget target, in VisionQuery query)
        {
            Transform targetRoot = target.VisibilityRoot;
            if (query.ViewerRoot != null && targetRoot != null && targetRoot.IsChildOf(query.ViewerRoot))
            {
                return 1f;
            }

            return target.EdgeFactor(in query);
        }

        private static bool IsVisibleToViewer(IVisibilityTarget target, in VisionQuery query)
        {
            Transform targetRoot = target.VisibilityRoot;
            if (query.ViewerRoot != null && targetRoot != null && targetRoot.IsChildOf(query.ViewerRoot))
            {
                return true;
            }

            return target.IsVisible(in query);
        }

        private void UpdateFogOfWarMemory(in VisionQuery query, in SpatialIdentity viewerIdentity)
        {
            float now = Time.unscaledTime;
            int dynamicCount = CountDynamicFogEntities();
            if (!ShouldRefreshFogOfWar(in query, in viewerIdentity, now, dynamicCount))
            {
                return;
            }

            EvaluateFogOfWarMemory(in query, in viewerIdentity, now, dynamicCount);
        }

        private bool ShouldRefreshFogOfWar(
            in VisionQuery query,
            in SpatialIdentity viewerIdentity,
            float now,
            int dynamicCount)
        {
            if (!_hasFogOfWarSample)
            {
                return true;
            }

            if (viewerIdentity.FloorIndex != _lastFogFloor ||
                viewerIdentity.EffectiveBand != _lastFogBand ||
                dynamicCount != _lastFogDynamicCount)
            {
                return true;
            }

            float elapsed = now - _lastFogSampleTime;
            bool moved = (viewerIdentity.Position - _lastFogOrigin).sqrMagnitude >= FogPositionDeltaThresholdSqr;
            bool rotated = Vector2.Dot(query.Facing, _lastFogFacing) < FogFacingDotThreshold;
            bool shapeChanged = Mathf.Abs(query.NearRadius - _lastFogNearRadius) > 0.05f ||
                                Mathf.Abs(query.ConeHalfAngleCosine - _lastFogConeCosine) > 0.01f;

            if (moved || rotated || shapeChanged)
            {
                return elapsed >= FogSampleMinIntervalSeconds || elapsed < 0f;
            }

            return dynamicCount > 0 && (elapsed >= FogDynamicRefreshIntervalSeconds || elapsed < 0f);
        }

        private void EvaluateFogOfWarMemory(
            in VisionQuery query,
            in SpatialIdentity viewerIdentity,
            float now,
            int dynamicCount)
        {
            _fogOfWarMemory.BeginVisibilityFrame();

            Vector2 origin = viewerIdentity.Position;
            byte floor = viewerIdentity.FloorIndex;
            ElevationBand band = viewerIdentity.EffectiveBand;
            float clampedRadius = Mathf.Clamp(query.NearRadius, 0.5f, 8f);
            int radiusCells = Mathf.Clamp(Mathf.CeilToInt(clampedRadius), 1, 8);
            int rayCount = Mathf.Clamp(radiusCells * 4, FogMinRayCount, FogMaxRayCount);

            // Always mark the viewer's own cell visible without casting.
            _fogOfWarMemory.MarkCellVisible(floor, band, Mathf.RoundToInt(origin.x), Mathf.RoundToInt(origin.y));

            float angleStep = (Mathf.PI * 2f) / rayCount;
            for (int r = 0; r < rayCount; r++)
            {
                float angle = r * angleStep;
                var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                float clearDistance = query.CastOcclusion(dir, clampedRadius);
                if (clearDistance <= 0.01f)
                {
                    continue;
                }

                for (float d = 0.5f; d < clearDistance; d += FogRayStepSize)
                {
                    Vector2 sample = origin + dir * d;
                    _fogOfWarMemory.MarkCellVisible(floor, band, Mathf.RoundToInt(sample.x), Mathf.RoundToInt(sample.y));
                }

                // Mark the cell just inside the unobstructed end of the ray without leaking past solid walls.
                float endDistance = clearDistance < clampedRadius
                    ? Mathf.Max(0f, clearDistance - 0.1f)
                    : clearDistance;
                Vector2 endSample = origin + dir * endDistance;
                _fogOfWarMemory.MarkCellVisible(floor, band, Mathf.RoundToInt(endSample.x), Mathf.RoundToInt(endSample.y));
            }

            // Distance-culled observation of stateful static objects (CA-03).
            float staticRange = Mathf.Max(clampedRadius * 2.5f, 16f) * query.DistanceMultiplier;
            float staticRangeSqr = staticRange * staticRange;

            var floors = NetworkBreakableFloor.Active;
            for (int i = 0; i < floors.Count; i++)
            {
                NetworkBreakableFloor bf = floors[i];
                if (bf == null) continue;
                Vector2 pos = bf.transform.position;
                bool visible = bf.FloorIndex == floor &&
                               (bf.UpperBand == band || bf.LowerBand == band) &&
                               (pos - origin).sqrMagnitude <= staticRangeSqr &&
                               query.IsPointVisible(pos, bf.transform, requiresCone: false);
                int token = ((int)bf.FloorState << 8) | (bf.CurrentIntegrity & 0xFF);
                _fogOfWarMemory.ObserveStatefulStaticObject(bf.GetHashCode(), token, visible);
            }

            var connections = NetworkDeployableConnection.Active;
            for (int i = 0; i < connections.Count; i++)
            {
                NetworkDeployableConnection conn = connections[i];
                if (conn == null) continue;
                Vector2 pos = conn.transform.position;
                bool visible = conn.FloorIndex == floor &&
                               (conn.UpperBand == band || conn.LowerBand == band) &&
                               (pos - origin).sqrMagnitude <= staticRangeSqr &&
                               query.IsPointVisible(pos, conn.transform, requiresCone: false);
                _fogOfWarMemory.ObserveStatefulStaticObject(conn.GetHashCode(), (int)conn.InstalledType, visible);
            }

            _hasFogOfWarSample = true;
            _lastFogFloor = floor;
            _lastFogBand = band;
            _lastFogOrigin = origin;
            _lastFogFacing = query.Facing;
            _lastFogNearRadius = query.NearRadius;
            _lastFogConeCosine = query.ConeHalfAngleCosine;
            _lastFogSampleTime = now;
            _lastFogDynamicCount = dynamicCount;
            _fogMemoryEvaluationCount++;
            _lastFogRayCastCount = rayCount;
        }

        private void InvalidateFogSampleCache()
        {
            _hasFogOfWarSample = false;
            _lastFogDynamicCount = 0;
        }

        private void ResetFogOfWarTrackingState()
        {
            _fogOfWarMemory.ResetForNewExpedition();
            InvalidateFogSampleCache();
            _fogMemoryEvaluationCount = 0;
            _lastFogRayCastCount = 0;
        }

        private static bool HasSceneElevationFogConsumers()
        {
            return NetworkBreakableFloor.Active.Count > 0 ||
                   NetworkDeployableConnection.Active.Count > 0 ||
                   DynamicOcclusionSector.Active.Count > 0;
        }

        private static int CountDynamicFogEntities()
        {
            return NetworkBreakableFloor.Active.Count +
                   NetworkDeployableConnection.Active.Count +
                   SmokeZoneRegistry.ActiveZones.Count;
        }
    }
}

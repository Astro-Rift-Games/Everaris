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
        private readonly ElevationFogOfWarMemory _fogOfWarMemory = new ElevationFogOfWarMemory();
        private int _lastDynamicOcclusionFrame = -1;

        public ElevationFogOfWarMemory FogOfWarMemory => _fogOfWarMemory;

        private void Awake()
        {
            _fogOfWarMemory.ResetForNewExpedition();
        }

        private void OnDestroy()
        {
            _fogOfWarMemory.ResetForNewExpedition();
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

                UpdateFogOfWarMemory(in query, in viewerIdentity);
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
            _fogOfWarMemory.BeginVisibilityFrame();

            int centerX = Mathf.RoundToInt(viewerIdentity.Position.x);
            int centerY = Mathf.RoundToInt(viewerIdentity.Position.y);
            int radiusCells = Mathf.Clamp(Mathf.CeilToInt(query.NearRadius), 1, 8);
            float nearRadiusSqr = query.NearRadius * query.NearRadius;
            byte floor = viewerIdentity.FloorIndex;
            ElevationBand band = viewerIdentity.EffectiveBand;

            for (int dy = -radiusCells; dy <= radiusCells; dy++)
            {
                for (int dx = -radiusCells; dx <= radiusCells; dx++)
                {
                    int cellX = centerX + dx;
                    int cellY = centerY + dy;
                    Vector2 cellWorld = new Vector2(cellX, cellY);
                    if ((cellWorld - viewerIdentity.Position).sqrMagnitude <= nearRadiusSqr &&
                        query.IsPointVisible(cellWorld, null, requiresCone: true))
                    {
                        _fogOfWarMemory.MarkCellVisible(floor, band, cellX, cellY);
                    }
                }
            }

            // Record stateful static objects (breakable floors & deployed connections) only while actively seen (CA-03).
            var floors = NetworkBreakableFloor.Active;
            for (int i = 0; i < floors.Count; i++)
            {
                NetworkBreakableFloor bf = floors[i];
                if (bf == null) continue;
                Vector2 pos = bf.transform.position;
                bool visible = bf.FloorIndex == floor &&
                               (bf.UpperBand == band || bf.LowerBand == band) &&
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
                               query.IsPointVisible(pos, conn.transform, requiresCone: false);
                _fogOfWarMemory.ObserveStatefulStaticObject(conn.GetHashCode(), (int)conn.InstalledType, visible);
            }
        }
    }
}

using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Scene-local presentation coordinator that drives all <see cref="DynamicOcclusionSector"/>
    /// instances for the single active local/spectated viewer (Doc 24 §4, CA-02, TASK-358).
    /// Also owns the local player's <see cref="ElevationFogOfWarMemory"/>.
    /// Never modifies physics, navigation or networked state.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DynamicOcclusionController : MonoBehaviour
    {
        [SerializeField] private EntityVisibilitySystem _visibilitySystem;

        public ElevationFogOfWarMemory FogOfWarMemory =>
            _visibilitySystem != null ? _visibilitySystem.FogOfWarMemory : _fallbackMemory;

        private readonly ElevationFogOfWarMemory _fallbackMemory = new ElevationFogOfWarMemory();

        private void Awake()
        {
            if (_visibilitySystem == null)
            {
                _visibilitySystem = GetComponent<EntityVisibilitySystem>();
            }
        }

        private void LateUpdate()
        {
            if (_visibilitySystem == null || !_visibilitySystem.TryBuildActiveQuery(out VisionQuery query))
            {
                return;
            }

            _visibilitySystem.MarkDynamicOcclusionEvaluatedThisFrame();
            SpatialIdentity viewerIdentity = query.ViewerSpatialIdentity;
            var sectors = DynamicOcclusionSector.Active;
            float dt = Time.deltaTime;
            for (int i = 0; i < sectors.Count; i++)
            {
                DynamicOcclusionSector sector = sectors[i];
                if (sector != null)
                {
                    sector.EvaluateForViewer(in viewerIdentity, dt);
                }
            }
        }
    }
}

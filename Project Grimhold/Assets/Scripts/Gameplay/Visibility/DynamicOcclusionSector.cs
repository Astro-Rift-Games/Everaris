using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Independent upper-level geometry sector hidden locally when the local player moves underneath it
    /// (Doc 24 §4, CA-02, TASK-358). Presentation only: never toggles colliders, nav or network state.
    /// Supports both SpriteRenderer and Tilemap renderers.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DynamicOcclusionSector : MonoBehaviour
    {
        private static readonly List<DynamicOcclusionSector> ActiveSectors = new List<DynamicOcclusionSector>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            ActiveSectors.Clear();
        }

        [SerializeField] private byte _floorIndex;
        [SerializeField] private ElevationBand _sectorBand = ElevationBand.Upper;
        [SerializeField] private Vector2 _sectorHalfExtents = new Vector2(3f, 3f);
        [SerializeField] private Renderer[] _sectorRenderers = System.Array.Empty<Renderer>();
        [SerializeField] private ElevationConfig _config;

        private float _currentOpacity = 1f;
        private Color[] _baseColors;
        private Tilemap[] _tilemaps;
        private BreakableFloorVisualPresenter[] _breakablePresenters;

        public static IReadOnlyList<DynamicOcclusionSector> Active => ActiveSectors;
        public byte FloorIndex => _floorIndex;
        public ElevationBand SectorBand => ElevationMath.ClampBand((int)_sectorBand);
        public Vector2 CenterWorld => transform.position;
        public Vector2 HalfExtents => _sectorHalfExtents;
        public float CurrentOpacity => _currentOpacity;

        public void Configure(byte floorIndex, ElevationBand sectorBand, Vector2 halfExtents, Renderer[] renderers, ElevationConfig config = null)
        {
            _floorIndex = floorIndex;
            _sectorBand = ElevationMath.ClampBand((int)sectorBand);
            _sectorHalfExtents = halfExtents;
            _sectorRenderers = renderers ?? System.Array.Empty<Renderer>();
            _config = config;
            CacheBaseColors();
            ApplyOpacity(1f);
        }

        private void Awake()
        {
            CacheBaseColors();
        }

        private void OnEnable()
        {
            if (!ActiveSectors.Contains(this)) ActiveSectors.Add(this);
        }

        private void OnDisable()
        {
            ActiveSectors.Remove(this);
        }

        private void OnDestroy()
        {
            ActiveSectors.Remove(this);
        }

        /// <summary>
        /// Evaluates and advances local opacity for the local viewer on this frame.
        /// </summary>
        public void EvaluateForViewer(in SpatialIdentity localViewer, float deltaTime)
        {
            float target = DynamicOcclusionRules.ResolveTargetOpacity(
                localViewer.FloorIndex,
                localViewer.EffectiveBand,
                localViewer.LogicalHeight,
                localViewer.Position,
                _floorIndex,
                SectorBand,
                CenterWorld,
                _sectorHalfExtents,
                _config);

            float next = DynamicOcclusionRules.StepOpacity(_currentOpacity, target, deltaTime, _config);
            if (!Mathf.Approximately(next, _currentOpacity))
            {
                ApplyOpacity(next);
            }
        }

        private void ApplyOpacity(float opacity)
        {
            _currentOpacity = Mathf.Clamp01(opacity);
            bool fullyHidden = _currentOpacity <= 0.0001f;

            for (int i = 0; i < _sectorRenderers.Length; i++)
            {
                Renderer r = _sectorRenderers[i];
                if (r == null) continue;

                if (_breakablePresenters != null && i < _breakablePresenters.Length && _breakablePresenters[i] != null)
                {
                    _breakablePresenters[i].SetOcclusionOpacity(_currentOpacity);
                    continue;
                }

                r.forceRenderingOff = fullyHidden;
                if (r is SpriteRenderer sr && _baseColors != null && i < _baseColors.Length)
                {
                    Color c = _baseColors[i];
                    c.a *= _currentOpacity;
                    sr.color = c;
                }
                else if (_tilemaps != null && i < _tilemaps.Length && _tilemaps[i] != null && _baseColors != null && i < _baseColors.Length)
                {
                    Color c = _baseColors[i];
                    c.a *= _currentOpacity;
                    _tilemaps[i].color = c;
                }
            }
        }

        private void CacheBaseColors()
        {
            _baseColors = new Color[_sectorRenderers.Length];
            _tilemaps = new Tilemap[_sectorRenderers.Length];
            _breakablePresenters = new BreakableFloorVisualPresenter[_sectorRenderers.Length];
            for (int i = 0; i < _sectorRenderers.Length; i++)
            {
                Renderer r = _sectorRenderers[i];
                if (r != null)
                {
                    _breakablePresenters[i] = r.GetComponentInParent<BreakableFloorVisualPresenter>();
                }
                if (r is SpriteRenderer sr)
                {
                    _baseColors[i] = sr.color;
                }
                else if (r != null && r.TryGetComponent(out Tilemap tm))
                {
                    _tilemaps[i] = tm;
                    _baseColors[i] = tm.color;
                }
                else
                {
                    _baseColors[i] = Color.white;
                }
            }
        }
    }
}

using UnityEngine;
using UnityEngine.Rendering;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Local-only fog presentation reading the active viewer from the visibility system, with an
    /// occlusion-aware clear area rendered via <see cref="VisionFogMask"/>.
    /// Never decides entity visibility; fails closed (no viewer means full fog). Also the receiver of the short fog
    /// impulses presentation code emits through <see cref="FogImpulses"/>; they are local, never replicated.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class VisionFogPresenter : MonoBehaviour, IFogImpulseSink
    {
        [SerializeField] private EntityVisibilitySystem _visibilitySystem;
        [SerializeField] private Camera _camera;
        [Tooltip("Renderer on a centered built-in 1x1 Quad, not parented under a scaled transform.")]
        [SerializeField] private Renderer _renderer;
        [SerializeField] private VisionFogSettings _settings;
        [Tooltip("Material using Hidden/Grimhold/Visibility/VisionFogMask; referenced so the shader ships in builds.")]
        [SerializeField] private Material _maskMaterial;

        private static readonly int FogColorId = Shader.PropertyToID("_FogColor");
        private static readonly int InsideDensityId = Shader.PropertyToID("_InsideDensity");
        private static readonly int NoiseScaleId = Shader.PropertyToID("_NoiseScale");
        private static readonly int NoiseStrengthId = Shader.PropertyToID("_NoiseStrength");
        private static readonly int WindVelocityId = Shader.PropertyToID("_WindVelocity");
        private static readonly int PixelsPerUnitId = Shader.PropertyToID("_PixelsPerUnit");
        private static readonly int VisionMaskId = Shader.PropertyToID("_VisionMask");
        private static readonly int MaskWorldRectId = Shader.PropertyToID("_MaskWorldRect");
        private static readonly int EdgeBreakupId = Shader.PropertyToID("_EdgeBreakup");
        private static readonly int FarFogStartId = Shader.PropertyToID("_FarFogStart");
        private static readonly int FarFogEndId = Shader.PropertyToID("_FarFogEnd");
        private static readonly int FarFogDensityId = Shader.PropertyToID("_FarFogDensity");
        private static readonly int VisionOriginId = Shader.PropertyToID("_VisionOrigin");
        private static readonly int VisionClearStrengthId = Shader.PropertyToID("_VisionClearStrength");
        private static readonly int FogLightsId = Shader.PropertyToID("_FogLights");
        private static readonly int FogLightCountId = Shader.PropertyToID("_FogLightCount");
        private static readonly int LightClearStrengthId = Shader.PropertyToID("_LightClearStrength");
        private static readonly int LightInnerRatioId = Shader.PropertyToID("_LightInnerRatio");
        private static readonly int FogLightColorsId = Shader.PropertyToID("_FogLightColors");
        private static readonly int LightTintStrengthId = Shader.PropertyToID("_LightTintStrength");
        private static readonly int LightTintGlowId = Shader.PropertyToID("_LightTintGlow");
        private static readonly int FogImpulsesId = Shader.PropertyToID("_FogImpulses");
        private static readonly int FogImpulseCountId = Shader.PropertyToID("_FogImpulseCount");
        private static readonly int ImpulseSpeedId = Shader.PropertyToID("_ImpulseSpeed");
        private static readonly int ImpulseWidthId = Shader.PropertyToID("_ImpulseWidth");
        private static readonly int ImpulseDisplacementId = Shader.PropertyToID("_ImpulseDisplacement");
        private static readonly int ImpulseClearStrengthId = Shader.PropertyToID("_ImpulseClearStrength");
        private static readonly int ImpulseDurationId = Shader.PropertyToID("_ImpulseDuration");

        private readonly Vector4[] _fogLights = new Vector4[VisionFogLightRules.MaxLights];
        private readonly Vector4[] _fogLightColors = new Vector4[VisionFogLightRules.MaxLights];
        private readonly System.Collections.Generic.List<FogLightSource> _lightSources = new();
        private int _fogLightCount;

        // Registered Light2D sources count only where the local viewer can see them (Doc 24 section 5).
        private System.Func<Vector2, bool> _isPointVisible;
        private VisionQuery _activeQuery;
        private bool _hasActiveQuery;

        // Live impulses as (x, y, age, power), oldest first, and the array pushed to the shader.
        private readonly Vector4[] _impulses = new Vector4[FogImpulseRules.MaxImpulses];
        private readonly Vector4[] _fogImpulses = new Vector4[FogImpulseRules.MaxImpulses];
        private int _impulseCount;

        private MaterialPropertyBlock _block;
        private Vector2 _origin;
        private Vector2 _facing = Vector2.up;
        private VisionFogMask _mask;
        private float _clearStrength;

        private void Awake()
        {
            if (_visibilitySystem == null || _camera == null || _renderer == null || _settings == null || _maskMaterial == null)
            {
                Debug.LogError($"{nameof(VisionFogPresenter)} requires a visibility system, camera, quad renderer, fog settings and mask material.", this);
                enabled = false;
                return;
            }

            _block = new MaterialPropertyBlock();
            _mask = new VisionFogMask(_maskMaterial);
            _isPointVisible = IsPointVisibleToViewer;
        }

        private void OnDestroy()
        {
            _mask?.Dispose();
        }

        private void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            FogImpulses.Register(this);
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            FogImpulses.Unregister(this);
            _impulseCount = 0;
            _hasActiveQuery = false;
        }

        /// <summary>
        /// Queues a fog impulse. Rejected when impulses are disabled, and, unless <paramref name="alwaysAllow"/>, when no
        /// viewer query exists yet or the position is not visible to the local viewer, so a hidden source never moves
        /// the fog (Doc 24 section 5). The cap and replacement rule live in <see cref="FogImpulseRules"/>.
        /// </summary>
        public bool TryEnqueue(Vector2 worldPosition, float power, bool alwaysAllow)
        {
            if (_settings == null)
            {
                return false;
            }

            // The visibility query runs only when the decision depends on it (never for alwaysAllow or zero strength).
            bool pointVisible = !alwaysAllow && _settings.ImpulseStrength > 0f && _hasActiveQuery
                && _isPointVisible(worldPosition);
            if (!FogImpulseRules.ShouldAccept(_settings.ImpulseStrength, _hasActiveQuery, pointVisible, alwaysAllow))
            {
                return false;
            }

            return FogImpulseRules.Add(_impulses, ref _impulseCount, worldPosition, power);
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera renderingCamera)
        {
            if (renderingCamera != _camera)
            {
                return;
            }

            // Follow after camera LateUpdate; the quad must have no scaled parent.
            Transform fogTransform = _renderer.transform;
            Vector3 cameraPosition = _camera.transform.position;
            fogTransform.position = new Vector3(cameraPosition.x, cameraPosition.y, fogTransform.position.z);
            fogTransform.rotation = Quaternion.identity;
            Vector2 coverage = VisionFogRules.OrthographicCoverage(
                _camera.orthographicSize, _camera.aspect, _settings.CoverageMargin);
            fogTransform.localScale = new Vector3(coverage.x, coverage.y, 1f);
        }

        private void LateUpdate()
        {
            bool hasViewer = _visibilitySystem.TryBuildActiveQuery(out VisionQuery query);
            _clearStrength = VisionFogRules.StepClearStrength(
                _clearStrength, hasViewer, _settings.ClearFadeSeconds, Time.deltaTime);

            if (hasViewer)
            {
                _origin = query.Origin;
                // The viewer already smooths facing once per frame for entities and fog alike.
                _facing = query.Facing;
                float coneAngleDegrees = 2f * Mathf.Acos(Mathf.Clamp(query.ConeHalfAngleCosine, -1f, 1f)) * Mathf.Rad2Deg;
                Vector2 coverage = VisionFogRules.OrthographicCoverage(
                    _camera.orthographicSize, _camera.aspect, _settings.CoverageMargin);
                Vector3 cameraPosition = _camera.transform.position;
                Rect worldRect = new Rect(cameraPosition.x - coverage.x * 0.5f,
                    cameraPosition.y - coverage.y * 0.5f, coverage.x, coverage.y);
                int width = Mathf.Max(16, Mathf.RoundToInt(_camera.pixelWidth * _settings.MaskResolutionScale));
                int height = Mathf.Max(16, Mathf.RoundToInt(_camera.pixelHeight * _settings.MaskResolutionScale));
                _mask.Render(in query, _facing, coneAngleDegrees, worldRect, width, height, _settings);
                _activeQuery = query;
                _fogLightCount = SelectFogLights(worldRect, query.Origin);
            }
            else
            {
                _fogLightCount = 0;
            }

            _hasActiveQuery = hasViewer;
            float impulseStrength = _settings.ImpulseStrength;
            if (impulseStrength <= 0f)
            {
                _impulseCount = 0;
            }
            else
            {
                FogImpulseRules.Advance(_impulses, ref _impulseCount, Time.deltaTime, _settings.ImpulseDuration);
            }

            int fogImpulseCount = FogImpulseRules.Write(_impulses, _impulseCount, _fogImpulses);

            float distanceMultiplier = hasViewer ? query.DistanceMultiplier : 1f;
            _block.SetColor(FogColorId, _settings.FogColor);
            _block.SetFloat(InsideDensityId, _settings.InsideDensity);
            _block.SetFloat(NoiseScaleId, _settings.NoiseScale);
            _block.SetFloat(NoiseStrengthId, _settings.NoiseStrength);
            _block.SetVector(WindVelocityId, new Vector4(_settings.WindVelocity.x, _settings.WindVelocity.y, 0f, 0f));
            _block.SetFloat(PixelsPerUnitId, _settings.PixelsPerUnit);
            _block.SetVector(MaskWorldRectId, _mask.WorldRect);
            if (_mask.Texture != null)
            {
                _block.SetTexture(VisionMaskId, _mask.Texture);
            }
            _block.SetFloat(EdgeBreakupId, _settings.EdgeBreakup);
            _block.SetFloat(FarFogStartId, _settings.FarFogStart * distanceMultiplier);
            _block.SetFloat(FarFogEndId, _settings.FarFogEnd * distanceMultiplier);
            _block.SetFloat(FarFogDensityId, _settings.FarFogDensity);
            _block.SetVector(VisionOriginId, new Vector4(_origin.x, _origin.y, 0f, 0f));
            _block.SetFloat(VisionClearStrengthId, _clearStrength);
            _block.SetVectorArray(FogLightsId, _fogLights);
            _block.SetFloat(FogLightCountId, _fogLightCount);
            _block.SetFloat(LightClearStrengthId, _settings.LightClearStrength);
            _block.SetFloat(LightInnerRatioId, _settings.LightInnerRatio);
            _block.SetVectorArray(FogLightColorsId, _fogLightColors);
            _block.SetFloat(LightTintStrengthId, _settings.LightTintStrength);
            _block.SetFloat(LightTintGlowId, _settings.LightTintGlow);
            _block.SetVectorArray(FogImpulsesId, _fogImpulses);
            _block.SetFloat(FogImpulseCountId, fogImpulseCount);
            _block.SetFloat(ImpulseSpeedId, _settings.ImpulseSpeed);
            _block.SetFloat(ImpulseWidthId, _settings.ImpulseWidth);
            // The overall strength scales both visible effects, so 0 disables and 0.5 halves the pulses.
            _block.SetFloat(ImpulseDisplacementId, _settings.ImpulseDisplacement * impulseStrength);
            _block.SetFloat(ImpulseClearStrengthId, _settings.ImpulseClearStrength * impulseStrength);
            _block.SetFloat(ImpulseDurationId, _settings.ImpulseDuration);
            _renderer.SetPropertyBlock(_block);
        }

        /// <summary>
        /// Gathers the lit lights that thin and tint the fog: dungeon light props (visibility from the prop) and
        /// registered Light2D sources such as magic VFX (visible to the local viewer only).
        /// </summary>
        private int SelectFogLights(Rect worldRect, Vector2 origin)
        {
            _lightSources.Clear();
            if (_settings.LightClearStrength > 0f || _settings.LightTintStrength > 0f)
            {
                var props = DungeonLightPropRegistry.Props;
                for (int i = 0; i < props.Count; i++)
                {
                    var light = props[i].LightComponent;
                    if (light == null || !light.isActiveAndEnabled)
                    {
                        continue;
                    }

                    _lightSources.Add(new FogLightSource(light.transform.position, light.pointLightOuterRadius,
                        light.intensity, props[i].VisibilityAlpha, FogLightSource.ShaderColor(light.color)));
                }

                FogLightSourceRegistry.AppendVisibleTo(_lightSources, _isPointVisible);
            }

            return VisionFogLightRules.Select(_lightSources, worldRect, origin, _settings.LightReferenceIntensity,
                _fogLights, _fogLightColors);
        }

        // Dynamic sources need the vision shape and an unobstructed line, like dynamic entities.
        private bool IsPointVisibleToViewer(Vector2 point) => _activeQuery.IsPointVisible(point, null, true);
    }
}

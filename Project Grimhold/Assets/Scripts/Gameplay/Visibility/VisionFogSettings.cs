using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>Art-only settings for local fog; vision shape remains in VisibilitySettings.</summary>
    [CreateAssetMenu(menuName = "Grimhold/Visibility/Fog Settings", fileName = "VisionFogSettings")]
    public sealed class VisionFogSettings : ScriptableObject
    {
        [Header("Look")]
        [Tooltip("Fog tint; alpha is the maximum density.")]
        public Color FogColor = new Color(0.38f, 0.4f, 0.46f, 0.6f);
        [Tooltip("Density retained inside the clear shape, relative to maximum density.")]
        [Range(0f, 1f)] public float InsideDensity = 0.18f;
        [Tooltip("Noise frequency in world space.")]
        [Min(0f)] public float NoiseScale = 0.12f;
        [Tooltip("Strength of density variation.")]
        [Range(0f, 1f)] public float NoiseStrength = 0.45f;
        [Tooltip("Noise drift in world units per second.")]
        public Vector2 WindVelocity = new Vector2(0.06f, 0.02f);
        [Tooltip("World-space pixel snapping; zero disables it. Most project sprites use 16 PPU.")]
        [Min(0f)] public float PixelsPerUnit = 16f;

        [Header("Clear Shape")]
        [Tooltip("World width of the soft fade inside the visible area.")]
        [Min(0f)] public float EdgeSoftness = 1.2f;
        [Tooltip("Optional; clears this far into the blocking wall.")]
        [Min(0f)] public float WallRevealDepth = 0f;
        [Range(0.25f, 10f)] public float ConeRayStepDegrees = 1f;
        [Range(1f, 45f)] public float OuterRayStepDegrees = 6f;
        [Range(0.1f, 1f)] public float MaskResolutionScale = 0.25f;
        [Tooltip("How much noise erodes the clear edge inward; never extends clear onto walls.")]
        [Range(0f, 0.45f)] public float EdgeBreakup = 0.25f;

        [Header("Distance")]
        [Tooltip("Distance where fog starts returning inside the unlimited cone.")]
        [Min(0f)] public float FarFogStart = 4f;
        [Tooltip("Distance where returning fog reaches its configured density.")]
        [Min(0f)] public float FarFogEnd = 10f;
        [Tooltip("Fog returned at distance inside the cone.")]
        [Range(0f, 1f)] public float FarFogDensity = 0.5f;

        [Header("Motion")]
        [Tooltip("Seconds to fade the clear shape in or out when viewer presence changes.")]
        [Min(0f)] public float ClearFadeSeconds = 0.25f;
        [Tooltip("Extra world-space coverage on each side of the camera.")]
        [Min(0f)] public float CoverageMargin = 1f;

        [Header("Lights")]
        [Tooltip("How much a visible lit area clears the fog, relative to the vision clear. Zero disables light clearing.")]
        [Range(0f, 1f)] public float LightClearStrength = 0.7f;
        [Tooltip("Fraction of a light's radius cleared at full strength before fading out.")]
        [Range(0f, 1f)] public float LightInnerRatio = 0.35f;
        [Tooltip("Light intensity that clears at full strength; a lit torch is 1.2.")]
        [Min(0.01f)] public float LightReferenceIntensity = 1.2f;
        [Tooltip("How much a light tints the fog around it with its own colour (warm near fire, violet for magic). Zero keeps the fog colour unchanged.")]
        [Range(0f, 1f)] public float LightTintStrength = 0.6f;
        [Tooltip("Brightness of the lit mist left in the tinted fog, modulated by the fog noise. Zero disables the glow.")]
        [Range(0f, 1f)] public float LightTintGlow = 0.3f;

        [Header("Impulses")]
        [Tooltip("Overall strength of the short fog pulses from attacks, impacts and magic. Zero disables them.")]
        [Range(0f, 1f)] public float ImpulseStrength = 1f;
        [Tooltip("Seconds a pulse lasts.")]
        [Min(0.05f)] public float ImpulseDuration = 0.7f;
        [Tooltip("World units per second the pulse ring expands.")]
        [Min(0f)] public float ImpulseSpeed = 9f;
        [Tooltip("World width of the pulse ring.")]
        [Min(0.05f)] public float ImpulseWidth = 0.7f;
        [Tooltip("World units the ring pushes the fog noise outward.")]
        [Min(0f)] public float ImpulseDisplacement = 0.6f;
        [Tooltip("How much a pulse thins the fog, relative to the vision clear.")]
        [Range(0f, 1f)] public float ImpulseClearStrength = 0.9f;

        private void OnValidate()
        {
            FogColor.a = Mathf.Clamp01(FogColor.a);
            InsideDensity = Mathf.Clamp01(InsideDensity);
            NoiseScale = Mathf.Max(0f, NoiseScale);
            NoiseStrength = Mathf.Clamp01(NoiseStrength);
            PixelsPerUnit = Mathf.Max(0f, PixelsPerUnit);
            EdgeSoftness = Mathf.Max(0f, EdgeSoftness);
            WallRevealDepth = Mathf.Max(0f, WallRevealDepth);
            ConeRayStepDegrees = Mathf.Clamp(ConeRayStepDegrees, 0.25f, 10f);
            OuterRayStepDegrees = Mathf.Clamp(OuterRayStepDegrees, 1f, 45f);
            MaskResolutionScale = Mathf.Clamp(MaskResolutionScale, 0.1f, 1f);
            EdgeBreakup = Mathf.Clamp(EdgeBreakup, 0f, 0.45f);
            FarFogStart = Mathf.Max(0f, FarFogStart);
            FarFogEnd = Mathf.Max(FarFogStart, FarFogEnd);
            FarFogDensity = Mathf.Clamp01(FarFogDensity);
            ClearFadeSeconds = Mathf.Max(0f, ClearFadeSeconds);
            CoverageMargin = Mathf.Max(0f, CoverageMargin);
            LightClearStrength = Mathf.Clamp01(LightClearStrength);
            LightInnerRatio = Mathf.Clamp01(LightInnerRatio);
            LightReferenceIntensity = Mathf.Max(0.01f, LightReferenceIntensity);
            LightTintStrength = Mathf.Clamp01(LightTintStrength);
            LightTintGlow = Mathf.Clamp01(LightTintGlow);
            ImpulseStrength = Mathf.Clamp01(ImpulseStrength);
            ImpulseDuration = Mathf.Max(0.05f, ImpulseDuration);
            ImpulseSpeed = Mathf.Max(0f, ImpulseSpeed);
            ImpulseWidth = Mathf.Max(0.05f, ImpulseWidth);
            ImpulseDisplacement = Mathf.Max(0f, ImpulseDisplacement);
            ImpulseClearStrength = Mathf.Clamp01(ImpulseClearStrength);
        }
    }
}

using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// A light that may thin and tint the vision fog: world position, outer radius, current intensity, how visible its
    /// source is (0..1) and the tint, already in shader colour space (see <see cref="ShaderColor"/>).
    /// </summary>
    public readonly struct FogLightSource
    {
        public FogLightSource(Vector2 position, float radius, float intensity, float visibility)
            : this(position, radius, intensity, visibility, Color.white)
        {
        }

        public FogLightSource(Vector2 position, float radius, float intensity, float visibility, Color color)
        {
            Position = position;
            Radius = radius;
            Intensity = intensity;
            Visibility = visibility;
            Color = color;
        }

        public Vector2 Position { get; }
        public float Radius { get; }
        public float Intensity { get; }
        public float Visibility { get; }
        public Color Color { get; }

        /// <summary>Converts an authored (gamma) light colour to what the fog shader expects: linear when the project renders in linear space.</summary>
        public static Color ShaderColor(Color authored) =>
            QualitySettings.activeColorSpace == ColorSpace.Linear ? authored.linear : authored;
    }
}

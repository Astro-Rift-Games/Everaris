using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Registry of plain <see cref="Light2D"/> sources the vision fog reacts to besides dungeon light props (such as
    /// the magic VFX lights). Mirrors <c>DungeonLightPropRegistry</c>: sources register in OnEnable and unregister in
    /// OnDisable; destroyed entries are pruned. Presentation only; it never holds or advances gameplay state.
    /// </summary>
    public static class FogLightSourceRegistry
    {
        private static readonly List<Light2D> s_Lights = new();

        public static int Count
        {
            get
            {
                PruneDestroyed();
                return s_Lights.Count;
            }
        }

        /// <summary>Live registered lights.</summary>
        public static IReadOnlyList<Light2D> Lights
        {
            get
            {
                PruneDestroyed();
                return s_Lights;
            }
        }

        public static void Register(Light2D light)
        {
            if (ReferenceEquals(light, null) || s_Lights.Contains(light))
            {
                return;
            }

            s_Lights.Add(light);
        }

        public static void Unregister(Light2D light)
        {
            if (!ReferenceEquals(light, null))
            {
                s_Lights.Remove(light);
            }
        }

        public static void Clear() => s_Lights.Clear();

        /// <summary>
        /// Appends every lit point light whose world position <paramref name="isPointVisible"/> accepts. A light the
        /// local viewer cannot see is never appended, so a hidden source cannot move the fog (Doc 24 section 5).
        /// Unlit, disabled and non-point lights are skipped before the visibility query runs. Allocation-free when
        /// <paramref name="isPointVisible"/> is a cached delegate.
        /// </summary>
        public static void AppendVisibleTo(List<FogLightSource> output, Func<Vector2, bool> isPointVisible)
        {
            PruneDestroyed();
            for (int i = 0; i < s_Lights.Count; i++)
            {
                Light2D light = s_Lights[i];
                if (!light.isActiveAndEnabled || light.lightType != Light2D.LightType.Point || light.intensity <= 0f)
                {
                    continue;
                }

                Vector2 position = light.transform.position;
                if (!isPointVisible(position))
                {
                    continue;
                }

                output.Add(new FogLightSource(position, light.pointLightOuterRadius, light.intensity, 1f,
                    FogLightSource.ShaderColor(light.color)));
            }
        }

        private static void PruneDestroyed()
        {
            for (int i = s_Lights.Count - 1; i >= 0; i--)
            {
                if (s_Lights[i] == null)
                {
                    s_Lights.RemoveAt(i);
                }
            }
        }
    }
}

using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Single entry point for presentation code to make the vision fog react to an attack, impact or spell. It holds at
    /// most one sink (the active fog presenter; registered in OnEnable, unregistered in OnDisable, like
    /// <see cref="FogLightSourceRegistry"/>) and is a no-op when none is registered, for example in the main menu.
    /// Not an event bus: one call per event, one receiver, no gameplay state. Call it once per event from the
    /// presentation callback, never every frame.
    /// </summary>
    public static class FogImpulses
    {
        private static IFogImpulseSink s_Sink;

        /// <summary>Makes <paramref name="sink"/> the receiver, replacing any previous one. Null is ignored.</summary>
        public static void Register(IFogImpulseSink sink)
        {
            if (sink == null)
            {
                return;
            }

            s_Sink = sink;
        }

        /// <summary>Clears the receiver only when it is <paramref name="sink"/>, so a stale unregister is harmless.</summary>
        public static void Unregister(IFogImpulseSink sink)
        {
            if (sink != null && ReferenceEquals(s_Sink, sink))
            {
                s_Sink = null;
            }
        }

        /// <summary>Test-only reset.</summary>
        public static void Clear() => s_Sink = null;

        /// <summary>
        /// Forwards the impulse to the registered sink. <paramref name="alwaysAllow"/> skips the visibility gate and is
        /// reserved for the local player's own position (received-hit feedback, own actions); never pass it for a
        /// position that could reveal a hidden attacker (Doc 24 section 5). Returns whether a sink queued it.
        /// </summary>
        public static bool Emit(Vector2 worldPosition, float power, bool alwaysAllow = false)
        {
            if (s_Sink is Object destroyable && destroyable == null)
            {
                s_Sink = null;
            }

            return s_Sink != null && s_Sink.TryEnqueue(worldPosition, power, alwaysAllow);
        }
    }
}

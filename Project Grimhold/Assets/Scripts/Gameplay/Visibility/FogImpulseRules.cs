using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>
    /// Pure, allocation-free rules for the short radial impulses (attacks, impacts, magic) that thin and displace the
    /// vision fog. The caller owns a fixed-capacity store of <see cref="MaxImpulses"/> slots plus a live count; each
    /// slot is (x, y, age seconds, power) and slots stay in insertion order, so index 0 is always the oldest.
    /// Age is advanced on the CPU and sent to the shader, so the shader never depends on <c>_Time</c> matching game time.
    /// Presentation only: nothing here is networked or advances gameplay state.
    /// </summary>
    public static class FogImpulseRules
    {
        /// <summary>Must match MAX_FOG_IMPULSES in VisionFog.shader.</summary>
        public const int MaxImpulses = 8;

        /// <summary>Largest accepted power; heavier events clamp to it.</summary>
        public const float MaxPower = 1.5f;

        /// <summary>
        /// Visibility gate for a requested impulse (Doc 24 section 5). Rejects a non-positive
        /// <paramref name="impulseStrength"/> regardless of <paramref name="alwaysAllow"/>; otherwise accepts when
        /// <paramref name="alwaysAllow"/> (the local player's own position) or when the viewer has a visibility query and
        /// the point is visible, so a hidden source never moves the fog. The caller evaluates visibility only when needed.
        /// </summary>
        public static bool ShouldAccept(float impulseStrength, bool hasViewerQuery, bool pointVisible, bool alwaysAllow)
        {
            if (impulseStrength <= 0f)
            {
                return false;
            }

            return alwaysAllow || (hasViewerQuery && pointVisible);
        }

        /// <summary>
        /// Adds an impulse at <paramref name="position"/> with age zero and the power clamped to
        /// (0, <see cref="MaxPower"/>]. A non-finite position or a non-positive or non-finite power is rejected and
        /// uses no slot. When the store is full the oldest impulse is replaced.
        /// </summary>
        public static bool Add(Vector4[] store, ref int count, Vector2 position, float power)
        {
            if (!IsFinite(position.x) || !IsFinite(position.y) || !IsFinite(power) || power <= 0f)
            {
                return false;
            }

            if (count >= MaxImpulses)
            {
                for (int i = 1; i < MaxImpulses; i++)
                {
                    store[i - 1] = store[i];
                }

                count = MaxImpulses - 1;
            }

            store[count++] = new Vector4(position.x, position.y, 0f, Mathf.Min(power, MaxPower));
            return true;
        }

        /// <summary>
        /// Ages every live impulse by <paramref name="deltaTime"/> and drops the ones that reached
        /// <paramref name="duration"/>, keeping the order of the rest. A non-positive duration clears the store; a
        /// non-positive delta changes nothing.
        /// </summary>
        public static void Advance(Vector4[] store, ref int count, float deltaTime, float duration)
        {
            if (count == 0)
            {
                return;
            }

            if (duration <= 0f)
            {
                count = 0;
                return;
            }

            if (deltaTime <= 0f)
            {
                return;
            }

            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                Vector4 impulse = store[i];
                impulse.z += deltaTime;
                if (impulse.z >= duration)
                {
                    continue;
                }

                store[kept++] = impulse;
            }

            count = kept;
        }

        /// <summary>
        /// Copies the live impulses to <paramref name="output"/> as (x, y, age, power), zeroes the unused slots and
        /// returns how many are live (at most <c>output.Length</c>).
        /// </summary>
        public static int Write(Vector4[] store, int count, Vector4[] output)
        {
            int written = Mathf.Min(count, output.Length);
            for (int i = 0; i < written; i++)
            {
                output[i] = store[i];
            }

            for (int i = written; i < output.Length; i++)
            {
                output[i] = Vector4.zero;
            }

            return written;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}

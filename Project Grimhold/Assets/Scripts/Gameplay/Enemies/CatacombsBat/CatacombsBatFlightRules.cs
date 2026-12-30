using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.CatacombsBat
{
    /// <summary>
    /// Pure deterministic flight steering, erratic weave, local harassment, soft anti-overlap
    /// and initial bite stagger rules for Catacombs Bat (GD-28 §§2, 4, 5, 6, US-107).
    /// </summary>
    public static class CatacombsBatFlightRules
    {
        private const float MinDirSqr = 0.0001f;

        /// <summary>
        /// Deterministic one-shot initial stagger in [minSeconds, maxSeconds] (default 0–0.5 s),
        /// applied ONLY once when acquiring a target from a passive state.
        /// </summary>
        public static float ComputeInitialBiteStaggerSeconds(
            uint entitySeed,
            int acquisitionTick,
            float minSeconds = CatacombsBatProfileRules.InitialStaggerMinSeconds,
            float maxSeconds = CatacombsBatProfileRules.InitialStaggerMaxSeconds)
        {
            float lo = Mathf.Max(0f, minSeconds);
            float hi = Mathf.Max(lo, maxSeconds);
            if (hi <= lo)
            {
                return lo;
            }

            unchecked
            {
                uint h = entitySeed * 747796405u + (uint)acquisitionTick * 2891336453u + 277803737u;
                h = ((h >> (int)((h >> 28) + 4)) ^ h) * 277803737u;
                h = (h >> 22) ^ h;
                float t = (h & 0x00FFFFFFu) / 16777215f;
                return Mathf.Lerp(lo, hi, t);
            }
        }

        /// <summary>
        /// Computes organic irregular patrol steering bounded inside <paramref name="homeRadius"/>
        /// around <paramref name="homePos"/> without relying on fixed patrol waypoints (CA-01).
        /// </summary>
        public static Vector2 ComputeHomePatrolDirection(
            Vector2 selfPos,
            Vector2 homePos,
            float homeRadius,
            int tick,
            uint seed,
            float weaveFrequency,
            float weaveAmplitude)
        {
            float time = tick * 0.0166667f;
            float phaseA = ((seed & 0xFFFFu) / 65535f) * Mathf.PI * 2f;
            float phaseB = (((seed >> 16) & 0xFFFFu) / 65535f) * Mathf.PI * 2f;

            float freq = Mathf.Max(0.25f, weaveFrequency);
            float x = Mathf.Sin(time * freq * 0.43f + phaseA) + 0.5f * Mathf.Cos(time * freq * 0.91f + phaseB);
            float y = Mathf.Cos(time * freq * 0.37f + phaseB) + 0.5f * Mathf.Sin(time * freq * 0.79f + phaseA);
            Vector2 wander = new Vector2(x, y);
            if (wander.sqrMagnitude > MinDirSqr)
            {
                wander.Normalize();
            }

            Vector2 toHome = homePos - selfPos;
            float safeRadius = Mathf.Max(0.5f, homeRadius);
            float distFromHome = toHome.magnitude;
            if (distFromHome > safeRadius * 0.65f)
            {
                float pull = Mathf.Clamp01((distFromHome - safeRadius * 0.65f) / (safeRadius * 0.35f));
                Vector2 inward = toHome / distFromHome;
                wander = Vector2.Lerp(wander, inward, Mathf.Clamp01(0.35f + pull * 0.85f));
            }
            else if (weaveAmplitude > 0f && wander.sqrMagnitude > MinDirSqr)
            {
                Vector2 perp = new Vector2(-wander.y, wander.x);
                float lateral = Mathf.Sin(time * freq * 1.15f + phaseA) * Mathf.Clamp01(weaveAmplitude) * 0.45f;
                wander += perp * lateral;
            }

            return wander.sqrMagnitude > MinDirSqr ? wander.normalized : Vector2.right;
        }

        /// <summary>
        /// Computes target-conditioned erratic flight:
        /// - When ready to bite (or target escaped beyond <paramref name="maxHarassRadius"/>):
        ///   advances along <paramref name="navDirection"/> with organic perpendicular weave that tapers
        ///   close to the target so the bat reliably enters bite trigger range (≤ 0.75 u).
        /// - During cooldown within <paramref name="maxHarassRadius"/>:
        ///   local erratic harassment around the target without pausing flight or fleeing.
        /// </summary>
        public static Vector2 ComputePursuitOrHarassmentDirection(
            Vector2 selfPos,
            Vector2 targetPos,
            Vector2 navDirection,
            bool isCooldownActive,
            float minStandOffRadius,
            float maxHarassRadius,
            float weaveFrequency,
            float weaveAmplitude,
            int tick,
            uint seed)
        {
            Vector2 toTarget = targetPos - selfPos;
            float dist = toTarget.magnitude;
            Vector2 towardTarget = dist > 0.001f ? toTarget / dist : Vector2.down;
            Vector2 forward = navDirection.sqrMagnitude > MinDirSqr ? navDirection.normalized : towardTarget;
            Vector2 perp = new Vector2(-forward.y, forward.x);

            float time = tick * 0.0166667f;
            float phaseA = ((seed & 0xFFFFu) / 65535f) * Mathf.PI * 2f;
            float phaseB = (((seed >> 16) & 0xFFFFu) / 65535f) * Mathf.PI * 2f;
            float freq = Mathf.Max(0.25f, weaveFrequency);

            float weaveWave = Mathf.Sin(time * freq + phaseA) * 0.68f + Mathf.Cos(time * freq * 1.73f + phaseB) * 0.32f;

            if (!isCooldownActive || dist > maxHarassRadius)
            {
                // Taper lateral weave close to the target so bites connect deterministically.
                float distTaper = isCooldownActive ? 1f : Mathf.Clamp01((dist - 0.55f) / 1.1f);
                float lateral = weaveWave * Mathf.Max(0f, weaveAmplitude) * distTaper;
                Vector2 combined = forward + perp * lateral;
                return combined.sqrMagnitude > MinDirSqr ? combined.normalized : forward;
            }

            // Local erratic harassment during 1.25 s bite cooldown.
            float preferredMin = Mathf.Max(0.35f, minStandOffRadius);
            float preferredMax = Mathf.Max(preferredMin + 0.1f, maxHarassRadius);
            float preferredMid = (preferredMin + preferredMax) * 0.5f;
            float radialError = dist - preferredMid; // > 0 pull in, < 0 push out slightly
            float radialStrength = Mathf.Clamp(radialError * 1.5f, -1f, 1f);

            float sideSign = (seed & 1u) == 0u ? 1f : -1f;
            float tangentBias = 0.65f * sideSign + weaveWave * 0.85f;
            Vector2 tangent = new Vector2(-towardTarget.y, towardTarget.x);

            Vector2 harass = towardTarget * radialStrength + tangent * tangentBias;
            return harass.sqrMagnitude > MinDirSqr ? harass.normalized : tangent * sideSign;
        }

        /// <summary>
        /// Combines soft peer bat separation with gentle avoidance of the player center while harassing
        /// so swarms of up to 8 bats remain legible and do not stack directly over the player.
        /// </summary>
        public static Vector2 ComputeSoftAntiOverlapVector(
            Vector2 selfPos,
            Vector2 targetPos,
            bool hasTarget,
            bool isReadyToBite,
            float playerAvoidRadius,
            float playerAvoidStrength,
            Vector2 peerSeparation)
        {
            Vector2 total = peerSeparation;
            if (hasTarget && !isReadyToBite && playerAvoidRadius > 0f && playerAvoidStrength > 0f)
            {
                Vector2 away = selfPos - targetPos;
                float dist = away.magnitude;
                if (dist < playerAvoidRadius)
                {
                    Vector2 pushDir = dist > 0.001f ? away / dist : Vector2.up;
                    float falloff = 1f - (dist / playerAvoidRadius);
                    total += pushDir * (falloff * playerAvoidStrength);
                }
            }

            return total;
        }
    }
}

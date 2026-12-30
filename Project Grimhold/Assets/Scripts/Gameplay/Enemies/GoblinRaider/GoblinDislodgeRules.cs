using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Pure deterministic rules for Goblin Raider item dislodging (GD-28 §4, CA-05..CA-11).
    /// Contains zero scene or Fusion dependencies so it is fully covered by EditMode tests.
    /// </summary>
    public static class GoblinDislodgeRules
    {
        public static bool IsImpactEligibleForDislodge(
            float effectiveDamage,
            bool wasFullyBlocked,
            bool targetWasDownedBeforeHit,
            bool targetAliveAfterHit,
            bool targetDownedAfterHit)
        {
            if (!(effectiveDamage > 0f) || wasFullyBlocked || targetWasDownedBeforeHit)
            {
                return false;
            }

            return targetAliveAfterHit && !targetDownedAfterHit;
        }

        /// <summary>
        /// Eligible backpack items: resources, materials, treasures, consumables, gems and unequipped
        /// equipment. Excludes training weapons, mission-compatible items, non-discardable,
        /// non-transferable, and deprecated Quest category (11). Equipped slots are never passed in.
        /// </summary>
        public static bool IsDefinitionEligibleForDislodge(LootDefinition definition)
        {
            if (definition == null || definition.Category == LootCategory.None || (int)definition.Category == 11)
            {
                return false;
            }

            if (definition.IsTrainingWeapon || definition.MissionCompatible)
            {
                return false;
            }

            return LootInventoryRules.CanDiscardItem(definition) &&
                   LootInventoryRules.CanTransferItem(definition);
        }

        public static bool RollChance(float probability, ulong seed)
        {
            if (probability <= 0f) return false;
            if (probability >= 1f) return true;
            return NextUnitFloat(seed) < probability;
        }

        /// <summary>
        /// Selects up to <paramref name="maxSlots"/> distinct slot indices without repetition using a
        /// deterministic Fisher-Yates partial shuffle seeded by <paramref name="seed"/>.
        /// </summary>
        public static void SelectDistinctSlotIndices(
            IReadOnlyList<int> eligibleSlotIndices,
            int maxSlots,
            ulong seed,
            List<int> destination)
        {
            destination.Clear();
            if (eligibleSlotIndices == null || eligibleSlotIndices.Count == 0 || maxSlots <= 0)
            {
                return;
            }

            int count = eligibleSlotIndices.Count;
            int[] pool = new int[count];
            for (int i = 0; i < count; i++)
            {
                pool[i] = eligibleSlotIndices[i];
            }

            int pickCount = Math.Min(maxSlots, count);
            ulong state = seed != 0UL ? seed : 0x9E3779B97F4A7C15UL;
            for (int i = 0; i < pickCount; i++)
            {
                state = NextHash(state);
                int swapIndex = i + (int)(state % (ulong)(count - i));
                int chosen = pool[swapIndex];
                pool[swapIndex] = pool[i];
                pool[i] = chosen;
                destination.Add(chosen);
            }
        }

        /// <summary>
        /// Computes candidate radial offsets in [<paramref name="minDistance"/>, <paramref name="maxDistance"/>]
        /// separated into distinct angular sectors per dislodged item (up to 3 items).
        /// </summary>
        public static int ComputeSectorCandidateOffsets(
            int slotOrdinal,
            int totalSlots,
            float minDistance,
            float maxDistance,
            ulong seed,
            Span<Vector2> candidates)
        {
            if (candidates.Length == 0 || totalSlots <= 0)
            {
                return 0;
            }

            float minD = Mathf.Max(0.1f, minDistance);
            float maxD = Mathf.Max(minD, maxDistance);
            float baseRotationDeg = NextUnitFloat(seed ^ 0xA5A5A5A55A5A5A5AUL) * 360f;
            float sectorSizeDeg = 360f / totalSlots;
            float sectorCenterDeg = baseRotationDeg + slotOrdinal * sectorSizeDeg;

            float[] angleOffsets = { 0f, 18f, -18f, 36f, -36f };
            int written = 0;
            ulong distState = seed ^ (0x517CC1B727220A95UL * (ulong)(slotOrdinal + 1));
            for (int i = 0; i < angleOffsets.Length && written < candidates.Length; i++)
            {
                distState = NextHash(distState);
                float t = (distState & 0xFFFFFFUL) / 16777215f;
                float dist = Mathf.Lerp(minD, maxD, t);
                float rad = (sectorCenterDeg + angleOffsets[i]) * Mathf.Deg2Rad;
                candidates[written++] = new Vector2(Mathf.Cos(rad) * dist, Mathf.Sin(rad) * dist);
            }

            return written;
        }

        public static float NextUnitFloat(ulong seed)
        {
            ulong h = NextHash(seed != 0UL ? seed : 0x9E3779B97F4A7C15UL);
            return (h & 0xFFFFFFUL) / 16777216f;
        }

        private static ulong NextHash(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }
    }
}

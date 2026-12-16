using System;
using System.Collections.Generic;

namespace Spawning
{
    /// <summary>
    /// Pure, deterministic weighted selection engine for enemy spawning.
    /// Evaluates environmental eligibility and threat budget constraints,
    /// ensuring fair and balanced enemy group compositions.
    /// </summary>
    public static class WeightedEnemySelector
    {
        private sealed class ArchetypeGroup<T>
        {
            public readonly string Key;
            public int GroupWeight;
            public readonly List<EnemySpawnCandidate<T>> Members;

            public ArchetypeGroup(string key, int weight, EnemySpawnCandidate<T> first)
            {
                Key = key;
                GroupWeight = weight;
                Members = new List<EnemySpawnCandidate<T>>(2) { first };
            }
        }

        public static bool TrySelect<T>(
            IReadOnlyList<EnemySpawnCandidate<T>> candidates,
            string currentEnvironment,
            int remainingThreatBudget,
            Random random,
            out EnemySpawnCandidate<T> selected,
            bool requireDefinedThreatCost = false)
        {
            selected = default;

            if (candidates == null || candidates.Count == 0 || remainingThreatBudget <= 0)
            {
                return false;
            }

            // 1. Filter eligible candidates and group shared-archetype profiles (e.g. Warrior Defensive/Offensive)
            // so having two combat profiles of the same archetype never doubles that archetype's Spawn Weight.
            var groups = new List<ArchetypeGroup<T>>(candidates.Count);
            var groupIndexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (!IsEligible(candidate, currentEnvironment, remainingThreatBudget, requireDefinedThreatCost)) continue;

                string archetypeKey = MvpEnemyCatalog.ResolveArchetypeKey(candidate.EnemyId);
                if (string.IsNullOrEmpty(archetypeKey))
                {
                    archetypeKey = candidate.EnemyId ?? string.Empty;
                }

                if (groupIndexByKey.TryGetValue(archetypeKey, out int existingIndex))
                {
                    var existing = groups[existingIndex];
                    existing.Members.Add(candidate);
                    if (candidate.Weight > existing.GroupWeight)
                    {
                        existing.GroupWeight = candidate.Weight;
                    }
                }
                else
                {
                    groupIndexByKey[archetypeKey] = groups.Count;
                    groups.Add(new ArchetypeGroup<T>(archetypeKey, candidate.Weight, candidate));
                }
            }

            if (groups.Count == 0)
            {
                return false;
            }

            int totalWeight = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                totalWeight += groups[i].GroupWeight;
            }

            if (totalWeight <= 0)
            {
                return false;
            }

            // 2. Stage 1: select archetype by weight; Stage 2: pick uniformly within its profiles.
            int roll = (random != null) ? random.Next(totalWeight) : UnityEngine.Random.Range(0, totalWeight);
            int accumulated = 0;
            ArchetypeGroup<T> chosenGroup = groups[groups.Count - 1];

            for (int i = 0; i < groups.Count; i++)
            {
                accumulated += groups[i].GroupWeight;
                if (roll < accumulated)
                {
                    chosenGroup = groups[i];
                    break;
                }
            }

            int memberCount = chosenGroup.Members.Count;
            if (memberCount == 1)
            {
                selected = chosenGroup.Members[0];
                return true;
            }

            int profileIndex = (random != null)
                ? random.Next(memberCount)
                : UnityEngine.Random.Range(0, memberCount);
            selected = chosenGroup.Members[profileIndex];
            return true;
        }

        private static bool IsEligible<T>(
            EnemySpawnCandidate<T> candidate,
            string currentEnvironment,
            int remainingThreatBudget,
            bool requireDefinedThreatCost)
        {
            return candidate.Weight > 0 &&
                   !MvpEnemyCatalog.IsExcludedLegacyEnemy(candidate.EnemyId) &&
                   candidate.ThreatCost <= remainingThreatBudget &&
                   (!requireDefinedThreatCost || candidate.HasDefinedThreatCost) &&
                   candidate.IsEnvironmentEligible(currentEnvironment);
        }

        public static List<EnemySpawnCandidate<T>> GenerateEncounter<T>(
            IReadOnlyList<EnemySpawnCandidate<T>> candidates,
            string currentEnvironment,
            int maxThreatBudget,
            int maxEntityCount = int.MaxValue,
            Random random = null)
        {
            var result = new List<EnemySpawnCandidate<T>>();

            if (candidates == null || candidates.Count == 0 || maxThreatBudget <= 0)
            {
                return result;
            }

            int remainingBudget = maxThreatBudget;
            int countLimit = maxEntityCount > 0 ? maxEntityCount : int.MaxValue;

            while (remainingBudget > 0 && result.Count < countLimit)
            {
                if (!TrySelect(candidates, currentEnvironment, remainingBudget, random, out var chosen))
                {
                    // No further candidate fits within the remaining threat budget or environment
                    break;
                }

                result.Add(chosen);
                remainingBudget -= chosen.ThreatCost;
            }

            return result;
        }
    }
}

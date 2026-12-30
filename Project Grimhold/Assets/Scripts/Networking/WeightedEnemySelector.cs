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
            bool requireDefinedThreatCost = false,
            PostMvpEnemyFlags postMvpFlags = PostMvpEnemyFlags.None)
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
                if (!IsEligible(candidate, currentEnvironment, remainingThreatBudget, requireDefinedThreatCost, postMvpFlags)) continue;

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
            bool requireDefinedThreatCost,
            PostMvpEnemyFlags postMvpFlags)
        {
            return candidate.Weight > 0 &&
                   !MvpEnemyCatalog.IsExcludedEnemy(candidate.EnemyId, postMvpFlags) &&
                   candidate.ThreatCost <= remainingThreatBudget &&
                   (!requireDefinedThreatCost || candidate.HasDefinedThreatCost) &&
                   candidate.IsEnvironmentEligible(currentEnvironment);
        }

        public static List<EnemySpawnCandidate<T>> GenerateEncounter<T>(
            IReadOnlyList<EnemySpawnCandidate<T>> candidates,
            string currentEnvironment,
            int maxThreatBudget,
            int maxEntityCount = int.MaxValue,
            Random random = null,
            PostMvpEnemyFlags postMvpFlags = PostMvpEnemyFlags.None)
        {
            var result = new List<EnemySpawnCandidate<T>>();

            if (candidates == null || candidates.Count == 0 || maxThreatBudget <= 0)
            {
                return result;
            }

            int remainingBudget = maxThreatBudget;
            int countLimit = maxEntityCount > 0 ? maxEntityCount : int.MaxValue;
            var countByArchetype = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var available = new List<EnemySpawnCandidate<T>>(candidates.Count);

            while (remainingBudget > 0 && result.Count < countLimit)
            {
                available.Clear();
                for (int i = 0; i < candidates.Count; i++)
                {
                    var c = candidates[i];
                    string key = MvpEnemyCatalog.ResolveArchetypeKey(c.EnemyId);
                    int currentCount = countByArchetype.TryGetValue(key, out int existing) ? existing : 0;
                    int maxAllowed = c.MaxInstancesPerEncounter > 0 ? c.MaxInstancesPerEncounter : int.MaxValue;
                    if (currentCount < maxAllowed)
                    {
                        available.Add(c);
                    }
                }

                if (available.Count == 0 ||
                    !TrySelect(available, currentEnvironment, remainingBudget, random, out var chosen, false, postMvpFlags))
                {
                    break;
                }

                string chosenKey = MvpEnemyCatalog.ResolveArchetypeKey(chosen.EnemyId);
                int existingChosen = countByArchetype.TryGetValue(chosenKey, out int ec) ? ec : 0;
                int capRemaining = (chosen.MaxInstancesPerEncounter > 0 ? chosen.MaxInstancesPerEncounter : int.MaxValue) - existingChosen;
                int budgetCapacity = remainingBudget / Math.Max(1, chosen.ThreatCost);
                int slotCapacity = countLimit - result.Count;
                int maxToAdd = Math.Min(capRemaining, Math.Min(budgetCapacity, slotCapacity));
                if (maxToAdd <= 0)
                {
                    break;
                }

                int packMin = Math.Max(1, chosen.MinPackSize);
                int packMax = Math.Max(packMin, chosen.MaxPackSize);
                int desiredPack = packMax > packMin
                    ? ((random != null) ? random.Next(packMin, packMax + 1) : UnityEngine.Random.Range(packMin, packMax + 1))
                    : packMin;
                int countToAdd = Math.Min(desiredPack, maxToAdd);

                for (int n = 0; n < countToAdd; n++)
                {
                    result.Add(chosen);
                    remainingBudget -= chosen.ThreatCost;
                }

                countByArchetype[chosenKey] = existingChosen + countToAdd;
            }

            return result;
        }
    }
}

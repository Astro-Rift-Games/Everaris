using System;

namespace Spawning
{
    /// <summary>
    /// Represents an enemy archetype candidate available for weighted spawner selection.
    /// Encapsulates its payload (e.g. NetworkPrefabRef, GameObject or identifier),
    /// spawn weight, threat cost, and environmental restriction.
    /// </summary>
    [Serializable]
    public struct EnemySpawnCandidate<T>
    {
        public T Item;
        public T Prefab => Item;
        public string EnemyId;
        public int Weight;
        public int ThreatCost;
        public string RequiredEnvironment;

        /// <summary>
        /// False when the threat cost could not be read from the enemy's configuration (invalid prefab reference,
        /// missing prefab, failed prefab load). <see cref="ThreatCost"/> then holds a placeholder that reinforcement
        /// planning must not trust.
        /// </summary>
        public bool HasDefinedThreatCost;

        /// <summary>Optional pack sizing for swarm archetypes (e.g. Catacombs Bat 4–6 habitual, max 8 per encounter).</summary>
        public int MinPackSize;
        public int MaxPackSize;
        public int MaxInstancesPerEncounter;

        public EnemySpawnCandidate(
            T item,
            string enemyId,
            int weight,
            int threatCost,
            string requiredEnvironment = null,
            bool hasDefinedThreatCost = true,
            int minPackSize = 1,
            int maxPackSize = 1,
            int maxInstancesPerEncounter = int.MaxValue)
        {
            Item = item;
            EnemyId = enemyId ?? string.Empty;
            Weight = Math.Max(0, weight);
            ThreatCost = Math.Max(1, threatCost);
            RequiredEnvironment = requiredEnvironment;
            HasDefinedThreatCost = hasDefinedThreatCost;
            MinPackSize = Math.Max(1, minPackSize);
            MaxPackSize = Math.Max(MinPackSize, maxPackSize);
            MaxInstancesPerEncounter = maxInstancesPerEncounter > 0 ? maxInstancesPerEncounter : int.MaxValue;
        }

        public bool IsEnvironmentEligible(string currentEnvironment)
        {
            if (string.IsNullOrEmpty(RequiredEnvironment))
            {
                // No environment restriction: eligible in any dungeon
                return true;
            }

            if (string.IsNullOrEmpty(currentEnvironment))
            {
                return false;
            }

            return string.Equals(RequiredEnvironment, currentEnvironment, StringComparison.OrdinalIgnoreCase);
        }
    }
}

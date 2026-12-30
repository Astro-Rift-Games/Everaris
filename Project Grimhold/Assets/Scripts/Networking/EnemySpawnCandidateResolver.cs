using Fusion;
using UnityEngine;

namespace Spawning
{
    /// <summary>
    /// Resolves metadata and spawn candidate representation for enemy prefabs,
    /// inspecting EnemySpawnMetadata if authored, or automatically inferring
    /// archetypes (such as Catacombs Specter) from attached components.
    /// </summary>
    public static class EnemySpawnCandidateResolver
    {
        public static EnemySpawnCandidate<NetworkPrefabRef> ResolveCandidate(
            NetworkRunner runner,
            NetworkPrefabRef prefabRef,
            PostMvpEnemyFlags postMvpFlags = PostMvpEnemyFlags.None)
        {
            if (!prefabRef.IsValid)
            {
                return UndefinedThreatCost(prefabRef, "unknown", 0, "the enemy prefab reference is invalid");
            }

            NetworkObject prefabObject = null;
            if (runner != null && runner.Config != null && runner.Config.PrefabTable != null)
            {
                try
                {
                    var id = runner.Config.PrefabTable.GetId((NetworkObjectGuid)prefabRef);
                    prefabObject = runner.Config.PrefabTable.Load(id, true);
                }
                catch
                {
                    // Fallback if runner table load fails
                }
            }

            if (prefabObject != null)
            {
                return ResolveCandidateFromGameObject(prefabRef, prefabObject.gameObject, postMvpFlags);
            }

            // The prefab could not be loaded: it stays selectable for room Encounters as before, but its configured
            // cost is unknown, so it is never planned as a reinforcement.
            return UndefinedThreatCost(prefabRef, "enemy", 45, $"its prefab ({prefabRef}) could not be loaded from the runner's prefab table");
        }

        public static EnemySpawnCandidate<T> ResolveCandidateFromGameObject<T>(
            T item,
            GameObject gameObject,
            PostMvpEnemyFlags postMvpFlags = PostMvpEnemyFlags.None)
        {
            if (gameObject == null)
            {
                return UndefinedThreatCost(item, "unknown", 0, "the enemy prefab is missing");
            }

            if (gameObject.TryGetComponent<EnemySpawnMetadata>(out var metadata))
            {
                if (MvpEnemyCatalog.IsExcludedEnemy(metadata.EnemyId, postMvpFlags))
                {
                    Debug.LogWarning($"[{nameof(EnemySpawnCandidateResolver)}] Enemy '{metadata.EnemyId}' is excluded from the active catalog.");
                    return new EnemySpawnCandidate<T>(
                        item,
                        metadata.EnemyId,
                        weight: 0,
                        threatCost: metadata.ThreatCost,
                        requiredEnvironment: metadata.RequiredEnvironment);
                }

                string normalizedId = MvpEnemyCatalog.NormalizeId(metadata.EnemyId);
                bool isBat = string.Equals(normalizedId, MvpEnemyCatalog.CatacombsBatId, System.StringComparison.OrdinalIgnoreCase);
                bool isGoblin = string.Equals(normalizedId, MvpEnemyCatalog.GoblinRaiderId, System.StringComparison.OrdinalIgnoreCase);
                return new EnemySpawnCandidate<T>(
                    item,
                    normalizedId,
                    metadata.SpawnWeight,
                    metadata.ThreatCost,
                    metadata.RequiredEnvironment,
                    hasDefinedThreatCost: true,
                    minPackSize: isBat ? 4 : (isGoblin ? 3 : 1),
                    maxPackSize: isBat ? 6 : (isGoblin ? 4 : 1),
                    maxInstancesPerEncounter: isBat ? 8 : (isGoblin ? 6 : int.MaxValue));
            }

            if (gameObject.TryGetComponent<ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController>(out _) ||
                (!string.IsNullOrEmpty(gameObject.name) && gameObject.name.ToLowerInvariant().Contains("specter")))
            {
                MvpEnemyProfile specter = MvpEnemyCatalog.TryGetProfile(MvpEnemyCatalog.SpecterId, out var found)
                    ? found
                    : default;
                return new EnemySpawnCandidate<T>(
                    item,
                    MvpEnemyCatalog.SpecterId,
                    weight: specter.BaseSpawnWeight > 0 ? specter.BaseSpawnWeight : 15,
                    threatCost: EnemyThreatCost.SpecterCost,
                    requiredEnvironment: DungeonEnvironmentResolver.Catacombs);
            }

            if (gameObject.TryGetComponent<EnemyMissionProgressDefeatSource>(out var defeatSource) &&
                !string.IsNullOrEmpty(defeatSource.TargetId))
            {
                if (MvpEnemyCatalog.IsExcludedEnemy(defeatSource.TargetId, postMvpFlags))
                {
                    Debug.LogWarning($"[{nameof(EnemySpawnCandidateResolver)}] Enemy '{defeatSource.TargetId}' is excluded from the active catalog.");
                    return new EnemySpawnCandidate<T>(item, defeatSource.TargetId, weight: 0, threatCost: EnemyThreatCost.DefaultCost, requiredEnvironment: defeatSource.ZoneId);
                }

                if (MvpEnemyCatalog.TryGetProfile(defeatSource.TargetId, postMvpFlags, out MvpEnemyProfile resolved))
                {
                    bool isBat = string.Equals(resolved.ProfileId, MvpEnemyCatalog.CatacombsBatId, System.StringComparison.OrdinalIgnoreCase);
                    bool isGoblin = string.Equals(resolved.ProfileId, MvpEnemyCatalog.GoblinRaiderId, System.StringComparison.OrdinalIgnoreCase);
                    return new EnemySpawnCandidate<T>(
                        item,
                        resolved.ProfileId,
                        weight: resolved.BaseSpawnWeight,
                        threatCost: resolved.ThreatCost,
                        requiredEnvironment: string.IsNullOrEmpty(resolved.RequiredEnvironment) ? defeatSource.ZoneId : resolved.RequiredEnvironment,
                        hasDefinedThreatCost: true,
                        minPackSize: isBat ? 4 : (isGoblin ? 3 : 1),
                        maxPackSize: isBat ? 6 : (isGoblin ? 4 : 1),
                        maxInstancesPerEncounter: isBat ? 8 : (isGoblin ? 6 : int.MaxValue));
                }

                return new EnemySpawnCandidate<T>(
                    item,
                    defeatSource.TargetId,
                    weight: 45,
                    threatCost: EnemyThreatCost.DefaultCost,
                    requiredEnvironment: defeatSource.ZoneId);
            }

            return new EnemySpawnCandidate<T>(
                item,
                "enemy",
                weight: 45,
                threatCost: EnemyThreatCost.DefaultCost);
        }

        private static EnemySpawnCandidate<T> UndefinedThreatCost<T>(T item, string enemyId, int weight, string reason)
        {
            Debug.LogError(
                $"[{nameof(EnemySpawnCandidateResolver)}] Enemy candidate '{item}': threat cost is undefined because {reason}. " +
                "It is excluded from reinforcement planning instead of assuming a fixed cost.");
            return new EnemySpawnCandidate<T>(
                item,
                enemyId,
                weight,
                EnemyThreatCost.DefaultCost,
                requiredEnvironment: null,
                hasDefinedThreatCost: false);
        }
    }
}

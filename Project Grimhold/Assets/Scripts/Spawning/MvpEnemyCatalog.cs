using System;
using System.Collections.Generic;

namespace Spawning
{
    /// <summary>
    /// Immutable definition of one MVP combat enemy profile (Doc 10 §9.1, US-105).
    /// Four families, seven combat profiles.
    /// </summary>
    public readonly struct MvpEnemyProfile
    {
        public string ProfileId { get; }
        public string ArchetypeKey { get; }
        public string Family { get; }
        public int ThreatCost { get; }
        public int BaseSpawnWeight { get; }
        public string RequiredEnvironment { get; }
        public float MinClearanceRadius { get; }
        public bool AllowsFragileFloorSpawn { get; }

        public MvpEnemyProfile(
            string profileId,
            string archetypeKey,
            string family,
            int threatCost,
            int baseSpawnWeight,
            string requiredEnvironment,
            float minClearanceRadius,
            bool allowsFragileFloorSpawn)
        {
            ProfileId = profileId;
            ArchetypeKey = archetypeKey;
            Family = family;
            ThreatCost = threatCost;
            BaseSpawnWeight = baseSpawnWeight;
            RequiredEnvironment = requiredEnvironment;
            MinClearanceRadius = minClearanceRadius;
            AllowsFragileFloorSpawn = allowsFragileFloorSpawn;
        }
    }

    /// <summary>
    /// Authoritative MVP enemy catalog (GD-28 / Doc 10 §9.1 / US-105):
    /// 4 families and 7 combat profiles; excludes Bats, Goblins, and Blue Slimes.
    /// </summary>
    public static class MvpEnemyCatalog
    {
        public const string GreenSlimeId = "green-slime";
        public const string RedSlimeId = "red-slime";
        public const string SkeletonRangedId = "skeleton-ranged";
        public const string SkeletonWarriorDefensiveId = "skeleton-warrior-defensive";
        public const string SkeletonWarriorOffensiveId = "skeleton-warrior-offensive";
        public const string SpecterId = "specter";
        public const string BoneGolemId = "bone-golem";
        public const string CatacombsBatId = "catacombs-bat";
        public const string GoblinRaiderId = "goblin-raider";

        public const string SkeletonWarriorArchetypeKey = "skeleton-warrior";

        private static readonly MvpEnemyProfile CatacombsBatProfile = new MvpEnemyProfile(
            CatacombsBatId, CatacombsBatId, "bat",
            threatCost: 1, baseSpawnWeight: 40, requiredEnvironment: DungeonEnvironmentResolver.Catacombs,
            minClearanceRadius: 0.35f, allowsFragileFloorSpawn: true);

        private static readonly MvpEnemyProfile GoblinRaiderProfile = new MvpEnemyProfile(
            GoblinRaiderId, GoblinRaiderId, "goblin",
            threatCost: 3, baseSpawnWeight: 40, requiredEnvironment: DungeonEnvironmentResolver.Catacombs,
            minClearanceRadius: 0.45f, allowsFragileFloorSpawn: true);

        private static readonly MvpEnemyProfile[] Profiles =
        {
            new MvpEnemyProfile(
                GreenSlimeId, GreenSlimeId, "slime",
                threatCost: 4, baseSpawnWeight: 40, requiredEnvironment: string.Empty,
                minClearanceRadius: 0.5f, allowsFragileFloorSpawn: true),
            new MvpEnemyProfile(
                RedSlimeId, RedSlimeId, "slime",
                threatCost: 5, baseSpawnWeight: 40, requiredEnvironment: string.Empty,
                minClearanceRadius: 0.5f, allowsFragileFloorSpawn: true),
            new MvpEnemyProfile(
                SkeletonRangedId, SkeletonRangedId, "skeleton",
                threatCost: 6, baseSpawnWeight: 40, requiredEnvironment: string.Empty,
                minClearanceRadius: 0.5f, allowsFragileFloorSpawn: true),
            new MvpEnemyProfile(
                SkeletonWarriorDefensiveId, SkeletonWarriorArchetypeKey, "skeleton",
                threatCost: 6, baseSpawnWeight: 40, requiredEnvironment: string.Empty,
                minClearanceRadius: 0.5f, allowsFragileFloorSpawn: true),
            new MvpEnemyProfile(
                SkeletonWarriorOffensiveId, SkeletonWarriorArchetypeKey, "skeleton",
                threatCost: 6, baseSpawnWeight: 40, requiredEnvironment: string.Empty,
                minClearanceRadius: 0.5f, allowsFragileFloorSpawn: true),
            new MvpEnemyProfile(
                SpecterId, SpecterId, "specter",
                threatCost: 8, baseSpawnWeight: 15, requiredEnvironment: DungeonEnvironmentResolver.Catacombs,
                minClearanceRadius: 0.6f, allowsFragileFloorSpawn: true),
            new MvpEnemyProfile(
                BoneGolemId, BoneGolemId, "golem",
                threatCost: 12, baseSpawnWeight: 10, requiredEnvironment: string.Empty,
                minClearanceRadius: 1.1f, allowsFragileFloorSpawn: false),
        };

        private static readonly Dictionary<string, MvpEnemyProfile> ProfilesByNormalizedId =
            BuildLookup();

        private static readonly HashSet<string> ExcludedLegacyIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "blue-slime",
                "slime-blue",
                "goblin",
                "goblin-raider",
                "goblin_raider",
                "goblin-saqueador",
                "bat",
                "catacombs-bat",
                "murcielago",
                "murcielago-catacumbas",
                "murcielago-de-catacumbas",
            };

        public static IReadOnlyList<MvpEnemyProfile> AllProfiles => Profiles;

        public static string NormalizeId(string rawId)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                return string.Empty;
            }

            string key = rawId.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
            switch (key)
            {
                case "slime-green":
                case "greenslime":
                    return GreenSlimeId;
                case "slime-red":
                case "redslime":
                    return RedSlimeId;
                case "slime-blue":
                case "blueslime":
                    return "blue-slime";
                case "skeleton":
                case "skeleton-bone-thrower":
                case "skeleton-lanzahuesos":
                case "esqueleto-lanzahuesos":
                case "networkenemyranged":
                    return SkeletonRangedId;
                case "esqueleto-guerrero":
                    return SkeletonWarriorArchetypeKey;
                case "esqueleto-guerrero-defensivo":
                case "skeleton-warrior-def":
                    return SkeletonWarriorDefensiveId;
                case "esqueleto-guerrero-ofensivo":
                case "skeleton-warrior-off":
                    return SkeletonWarriorOffensiveId;
                case "catacombs-specter":
                case "espectro":
                case "espectro-de-catacumbas":
                case "networkenemyspecter":
                    return SpecterId;
                case "golem":
                case "golem-osamentas":
                case "golem-de-osamentas":
                    return BoneGolemId;
                case "bat":
                case "murcielago":
                case "murcielago-catacumbas":
                case "murcielago-de-catacumbas":
                    return CatacombsBatId;
                case "goblin":
                case "goblinraider":
                case "goblin-saqueador":
                case "goblin-saqueador-de-catacumbas":
                    return GoblinRaiderId;
                default:
                    return key;
            }
        }

        public static bool TryGetProfile(string rawId, out MvpEnemyProfile profile) =>
            TryGetProfile(rawId, PostMvpEnemyFlags.None, out profile);

        public static bool TryGetProfile(string rawId, PostMvpEnemyFlags postMvpFlags, out MvpEnemyProfile profile)
        {
            string normalized = NormalizeId(rawId);
            if (string.IsNullOrEmpty(normalized))
            {
                profile = default;
                return false;
            }

            if ((postMvpFlags & PostMvpEnemyFlags.CatacombsBat) != 0 &&
                string.Equals(normalized, CatacombsBatId, StringComparison.OrdinalIgnoreCase))
            {
                profile = CatacombsBatProfile;
                return true;
            }

            if ((postMvpFlags & PostMvpEnemyFlags.GoblinRaider) != 0 &&
                string.Equals(normalized, GoblinRaiderId, StringComparison.OrdinalIgnoreCase))
            {
                profile = GoblinRaiderProfile;
                return true;
            }

            return ProfilesByNormalizedId.TryGetValue(normalized, out profile);
        }

        public static bool IsExcludedLegacyEnemy(string rawId) =>
            IsExcludedEnemy(rawId, PostMvpEnemyFlags.None);

        public static bool IsExcludedEnemy(string rawId, PostMvpEnemyFlags postMvpFlags)
        {
            string normalized = NormalizeId(rawId);
            if (string.IsNullOrEmpty(normalized))
            {
                return false;
            }

            if ((postMvpFlags & PostMvpEnemyFlags.CatacombsBat) != 0 &&
                string.Equals(normalized, CatacombsBatId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if ((postMvpFlags & PostMvpEnemyFlags.GoblinRaider) != 0 &&
                string.Equals(normalized, GoblinRaiderId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return ExcludedLegacyIds.Contains(normalized);
        }

        public static bool IsEnabledInMvp(string rawId) =>
            IsEnabled(rawId, PostMvpEnemyFlags.None);

        public static bool IsEnabled(string rawId, PostMvpEnemyFlags postMvpFlags)
        {
            if (IsExcludedEnemy(rawId, postMvpFlags))
            {
                return false;
            }

            return TryGetProfile(rawId, postMvpFlags, out _);
        }

        public static string ResolveArchetypeKey(string rawId)
        {
            if (TryGetProfile(rawId, PostMvpEnemyFlags.CatacombsBat | PostMvpEnemyFlags.GoblinRaider, out MvpEnemyProfile profile))
            {
                return profile.ArchetypeKey;
            }

            return NormalizeId(rawId);
        }

        public static string[] FilterAllowedEnemies(IReadOnlyList<string> rawAllowedIds) =>
            FilterAllowedEnemies(rawAllowedIds, PostMvpEnemyFlags.None);

        public static string[] FilterAllowedEnemies(IReadOnlyList<string> rawAllowedIds, PostMvpEnemyFlags postMvpFlags)
        {
            if (rawAllowedIds == null || rawAllowedIds.Count == 0)
            {
                return Array.Empty<string>();
            }

            var filtered = new List<string>(rawAllowedIds.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rawAllowedIds.Count; i++)
            {
                string raw = rawAllowedIds[i];
                if (IsExcludedEnemy(raw, postMvpFlags))
                {
                    continue;
                }

                string normalized = NormalizeId(raw);
                if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
                {
                    filtered.Add(normalized);
                }
            }

            return filtered.ToArray();
        }

        private static Dictionary<string, MvpEnemyProfile> BuildLookup()
        {
            var dict = new Dictionary<string, MvpEnemyProfile>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Profiles.Length; i++)
            {
                dict[Profiles[i].ProfileId] = Profiles[i];
            }

            return dict;
        }
    }
}

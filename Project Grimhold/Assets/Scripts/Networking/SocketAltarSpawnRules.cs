using System.Collections.Generic;
using Spawning;
using UnityEngine;

/// <summary>
/// The once-per-Raid spawn decision of the Dungeon socket Altar (Doc 25 section 7: "Probabilidad de aparición: 15% por Dungeon,
/// máximo uno, ubicación válida aleatoria; activo desde el inicio."). Pure: it decides from the Raid's seed and the authored points,
/// so the Spawn Manager only executes the verdict and Host Migration never needs to repeat it.
/// </summary>
public static class SocketAltarSpawnRules
{
    /// <summary>Share of Raids that contain the Altar.</summary>
    public const int ChancePercent = 15;

    // Domain constants keep the chance and the point independent of each other and of every other seed-driven roll
    // (locked chest, coffin, jar, container content), which all start from seeds of the same family.
    private const ulong ChanceDomain = 0x414C5441525F534BUL; // "ALTAR_SK"
    private const int PointDomain = 0x41545054;              // "ATPT"

    /// <summary>
    /// The seed of the Altar roll of one Raid: derived from the Raid's loot session seed and the scene-load generation with the
    /// Altar group as its own domain, so it never repeats the roll of any other seed-driven spawn.
    /// </summary>
    public static ulong RaidSeed(ulong lootSessionSeed, int sceneLoadGeneration) =>
        LootContainerSeedRules.Derive(lootSessionSeed, sceneLoadGeneration, (int)SpawnGroupType.SocketAltar, 0);

    /// <summary>
    /// The decision the Spawn Manager executes: for this Raid's loot session seed and scene-load generation, does the Raid have
    /// an Altar and at which of its <paramref name="pointCount"/> authored points. The spawn step decides only through this
    /// function, so what is pinned here is what a Raid gets.
    /// </summary>
    public static bool TryDecideForRaid(ulong lootSessionSeed, int sceneLoadGeneration, int pointCount, out int pointIndex) =>
        TryChoosePoint(RaidSeed(lootSessionSeed, sceneLoadGeneration), pointCount, out pointIndex);

    /// <summary>
    /// Rolls the chance and, when it passes, chooses which of the <paramref name="pointCount"/> authored points holds the Altar.
    /// No points never spawns and never fails.
    /// </summary>
    public static bool TryChoosePoint(ulong seed, int pointCount, out int pointIndex)
    {
        pointIndex = -1;
        if (pointCount <= 0 || !SeededChanceRoll.Passes(seed, ChanceDomain, ChancePercent))
        {
            return false;
        }

        // A separately mixed value of the same seed: the index never reads the bits that decided the chance.
        ulong mixed = LootContainerSeedRules.Derive(seed, 0, PointDomain, 0);
        pointIndex = (int)(mixed % (ulong)pointCount);
        return true;
    }

    /// <summary>Pools every point of every Altar group, in scene order, replacing the buffer content. Returns how many.</summary>
    public static int CollectPoints(IReadOnlyList<SpawnGroupDefinition> groups, List<Transform> points)
    {
        points.Clear();
        if (groups == null)
        {
            return 0;
        }

        for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            SpawnGroupDefinition group = groups[groupIndex];
            if (group == null || group.Group != SpawnGroupType.SocketAltar || group.SpawnPoints == null)
            {
                continue;
            }

            for (int pointIndex = 0; pointIndex < group.SpawnPoints.Length; pointIndex++)
            {
                if (group.SpawnPoints[pointIndex] != null)
                {
                    points.Add(group.SpawnPoints[pointIndex]);
                }
            }
        }

        return points.Count;
    }

    /// <summary>
    /// The one roll of a Raid: pools the points of every Altar group and decides once. Without points nothing is rolled and the roll
    /// stays available; with points the roll is spent whatever its result, so a second call never rolls again.
    /// </summary>
    public static bool TryRoll(
        SocketAltarSpawnState state,
        IReadOnlyList<SpawnGroupDefinition> groups,
        ulong lootSessionSeed,
        int sceneLoadGeneration,
        List<Transform> pointBuffer,
        out Transform point)
    {
        point = null;
        if (CollectPoints(groups, pointBuffer) == 0 || !state.TryBeginRoll())
        {
            return false;
        }

        if (!TryDecideForRaid(lootSessionSeed, sceneLoadGeneration, pointBuffer.Count, out int pointIndex))
        {
            return false;
        }

        point = pointBuffer[pointIndex];
        return true;
    }
}

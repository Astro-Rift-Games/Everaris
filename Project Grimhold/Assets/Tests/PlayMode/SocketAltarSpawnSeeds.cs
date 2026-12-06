#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using Spawning;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Scenario
{
    /// <summary>
    /// Finds loot session seeds for the Altar spawn fixtures by searching the production rule, never by hardcoding one. The Altar
    /// seed is derived here independently of <see cref="SocketAltarSpawnRules"/> (scene generation 0: a manager that never loaded
    /// a scene), so a spawn step whose decision is broken disagrees with the seed this helper found.
    /// </summary>
    internal static class SocketAltarSpawnSeeds
    {
        private const ulong SessionSeedBase = 0x5EED_0000_1234_ABCDUL;
        private const int SearchLimit = 20_000;

        internal static ulong Find(bool passes, int pointCount, out int pointIndex, bool requireNonZeroIndex = false, ulong skipSeed = 0UL,
            int sceneGeneration = 0)
        {
            for (int sample = 0; sample < SearchLimit; sample++)
            {
                ulong sessionSeed = unchecked(SessionSeedBase + (ulong)sample * 0x9E3779B97F4A7C15UL);
                if (sessionSeed == skipSeed)
                {
                    continue;
                }

                ulong altarSeed = LootContainerSeedRules.Derive(sessionSeed, sceneGeneration, (int)SpawnGroupType.SocketAltar, 0);
                bool rolled = SocketAltarSpawnRules.TryChoosePoint(altarSeed, pointCount, out int index);
                if (rolled != passes || (passes && requireNonZeroIndex && index == 0))
                {
                    continue;
                }

                pointIndex = index;
                return sessionSeed;
            }

            pointIndex = -1;
            Assert.Fail($"No session seed with a {(passes ? "passing" : "failing")} Altar roll was found in {SearchLimit} samples.");
            return 0UL;
        }
    }
}
#endif

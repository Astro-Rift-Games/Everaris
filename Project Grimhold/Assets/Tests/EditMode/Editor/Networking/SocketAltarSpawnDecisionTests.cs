#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Networking
{
    /// <summary>
    /// TASK-349 S1 (Doc 25 section 7: "Probabilidad de aparición: 15% por Dungeon, máximo uno, ubicación válida aleatoria"): the
    /// frequency and the spread of the decision the Spawn Manager actually executes. <see cref="SocketAltarSpawnRules.TryDecideForRaid"/>
    /// is the one function the spawn step decides through, fed with what <c>EnsureLootSessionSeed</c> produces (an unpredictable
    /// 64-bit value per Raid) and the scene-load generation. <c>SocketAltarSpawnRulesTests</c> pins the pure rule on arbitrary seeds;
    /// these tests pin it end to end over many Raids. The session seeds come from a fixed-seed PRNG, so the verdict is deterministic.
    /// </summary>
    public sealed class SocketAltarSpawnDecisionTests
    {
        private const int Raids = 20_000;
        private const int AuthoredPoints = 7;

        /// <summary>Distinct 64-bit values that look like the ones <c>EnsureLootSessionSeed</c> reads from the system RNG.</summary>
        private static ulong[] SessionSeeds(int prngSeed)
        {
            var random = new System.Random(prngSeed);
            var bytes = new byte[sizeof(ulong)];
            var seeds = new ulong[Raids];
            var distinct = new System.Collections.Generic.HashSet<ulong>();
            for (int index = 0; index < Raids; index++)
            {
                ulong seed;
                do
                {
                    random.NextBytes(bytes);
                    seed = System.BitConverter.ToUInt64(bytes, 0);
                }
                while (!distinct.Add(seed));

                seeds[index] = seed;
            }

            return seeds;
        }

        [TestCase(0, 349_001)]
        [TestCase(1, 349_002)]
        [TestCase(2, 349_003)]
        [TestCase(5, 349_004)]
        public void Decision_GivesAnAltarToAboutFifteenPercentOfRaids(int sceneGeneration, int prngSeed)
        {
            int withAltar = 0;
            foreach (ulong sessionSeed in SessionSeeds(prngSeed))
            {
                if (SocketAltarSpawnRules.TryDecideForRaid(sessionSeed, sceneGeneration, AuthoredPoints, out _))
                {
                    withAltar++;
                }
            }

            // 15% of 20,000 is 3,000 with a deviation near 50: this band is about four deviations wide.
            Assert.That(withAltar, Is.InRange(Raids * 14 / 100, Raids * 16 / 100),
                $"{withAltar} of {Raids} Raids (generation {sceneGeneration}) had an Altar.");
        }

        [TestCase(0, 349_011)]
        [TestCase(1, 349_012)]
        [TestCase(3, 349_013)]
        public void Decision_ChoosesEveryAuthoredPointAndNoneGrosslyMoreThanItsShare(int sceneGeneration, int prngSeed)
        {
            var hits = new int[AuthoredPoints];
            int withAltar = 0;
            foreach (ulong sessionSeed in SessionSeeds(prngSeed))
            {
                if (!SocketAltarSpawnRules.TryDecideForRaid(sessionSeed, sceneGeneration, AuthoredPoints, out int index))
                {
                    Assert.That(index, Is.EqualTo(-1), "A Raid without an Altar names no point.");
                    continue;
                }

                Assert.That(index, Is.InRange(0, AuthoredPoints - 1));
                hits[index]++;
                withAltar++;
            }

            Assert.That(withAltar, Is.GreaterThan(0));
            double expected = withAltar / (double)AuthoredPoints;
            for (int index = 0; index < AuthoredPoints; index++)
            {
                Assert.That(hits[index], Is.GreaterThan(0), $"Point {index} was never chosen in {withAltar} Altars.");
                Assert.That(hits[index], Is.InRange(expected * 0.75, expected * 1.25),
                    $"Point {index} held {hits[index]} of {withAltar} Altars (generation {sceneGeneration}).");
            }
        }

        [TestCase(0, 349_021)]
        [TestCase(4, 349_022)]
        public void Decision_IsStableForASessionSeedAndGeneration(int sceneGeneration, int prngSeed)
        {
            int withAltar = 0;
            foreach (ulong sessionSeed in SessionSeeds(prngSeed))
            {
                bool first = SocketAltarSpawnRules.TryDecideForRaid(sessionSeed, sceneGeneration, AuthoredPoints, out int firstIndex);
                bool second = SocketAltarSpawnRules.TryDecideForRaid(sessionSeed, sceneGeneration, AuthoredPoints, out int secondIndex);
                Assert.That(second, Is.EqualTo(first));
                Assert.That(secondIndex, Is.EqualTo(firstIndex));
                if (first)
                {
                    withAltar++;
                }
            }

            // Stability of a decision that never gives an Altar would prove nothing.
            Assert.That(withAltar, Is.GreaterThan(0));
        }

        [Test]
        public void Decision_WithoutAuthoredPoints_NeverGivesAnAltar()
        {
            foreach (ulong sessionSeed in SessionSeeds(349_031))
            {
                Assert.That(SocketAltarSpawnRules.TryDecideForRaid(sessionSeed, 0, 0, out int index), Is.False);
                Assert.That(index, Is.EqualTo(-1));
            }
        }
    }
}
#endif

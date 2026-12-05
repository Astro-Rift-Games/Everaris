#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Spawning;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Networking
{
    /// <summary>
    /// TASK-349 T3 (S1): the once-per-Raid spawn decision of the Dungeon socket Altar. Doc 25 section 7: "Probabilidad de aparición:
    /// 15% por Dungeon, máximo uno, ubicación válida aleatoria; activo desde el inicio." The rule is pure: it decides from the Raid's
    /// seed and the number of authored points, so these tests pin it without a runner.
    /// </summary>
    public sealed class SocketAltarSpawnRulesTests
    {
        private const int Samples = 20_000;
        private const ulong SessionSeed = 0x5EED_0000_1234_ABCDUL;

        private const int SceneGeneration = 1;

        private static ulong SessionSeedOf(int sample) => unchecked(SessionSeed + (ulong)sample * 0x9E3779B97F4A7C15UL);

        private static ulong RaidSeed(int sample)
        {
            // The derivation the Spawn Manager applies (an independent copy: it pins SocketAltarSpawnRules.RaidSeed):
            // one seed per Raid session, scene generation and Altar group.
            return LootContainerSeedRules.Derive(SessionSeedOf(sample), SceneGeneration, (int)SpawnGroupType.SocketAltar, 0);
        }

        // ---- chance and point ---------------------------------------------------------------------------------------------

        [Test]
        public void ChancePercent_IsFifteen()
        {
            Assert.That(SocketAltarSpawnRules.ChancePercent, Is.EqualTo(15));
        }

        [Test]
        public void TryChoosePoint_WithoutPoints_NeverSpawnsAndNeverFails()
        {
            for (int sample = 0; sample < 2_000; sample++)
            {
                Assert.That(SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), 0, out int index), Is.False);
                Assert.That(index, Is.EqualTo(-1));
                Assert.That(SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), -3, out index), Is.False);
                Assert.That(index, Is.EqualTo(-1));
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(7)]
        [TestCase(8)]
        [TestCase(64)]
        public void TryChoosePoint_ChoosesAnIndexInsideTheAuthoredPoints(int pointCount)
        {
            int chosen = 0;
            for (int sample = 0; sample < Samples; sample++)
            {
                if (!SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), pointCount, out int index))
                {
                    Assert.That(index, Is.EqualTo(-1));
                    continue;
                }

                chosen++;
                Assert.That(index, Is.InRange(0, pointCount - 1));
            }

            Assert.That(chosen, Is.GreaterThan(0));
        }

        [Test]
        public void TryChoosePoint_IsDeterministicForASeed()
        {
            for (int sample = 0; sample < 2_000; sample++)
            {
                ulong seed = RaidSeed(sample);
                bool first = SocketAltarSpawnRules.TryChoosePoint(seed, 7, out int firstIndex);
                bool second = SocketAltarSpawnRules.TryChoosePoint(seed, 7, out int secondIndex);
                Assert.That(second, Is.EqualTo(first));
                Assert.That(secondIndex, Is.EqualTo(firstIndex));
            }
        }

        [Test]
        public void TryChoosePoint_PassesAboutFifteenPercentOfRaids()
        {
            int passes = 0;
            for (int sample = 0; sample < Samples; sample++)
            {
                if (SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), 7, out _))
                {
                    passes++;
                }
            }

            // 15% of 20,000 is 3,000 with a deviation near 50: this band is about four deviations wide.
            Assert.That(passes, Is.InRange(Samples * 14 / 100, Samples * 16 / 100));
        }

        [Test]
        public void TryChoosePoint_ChanceDoesNotDependOnThePointCount()
        {
            for (int sample = 0; sample < 2_000; sample++)
            {
                bool one = SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), 1, out _);
                bool many = SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), 8, out _);
                Assert.That(many, Is.EqualTo(one));
            }
        }

        [TestCase(6)]
        [TestCase(7)]
        [TestCase(8)]
        public void TryChoosePoint_EveryPointIsReachableAndNoneDominates(int pointCount)
        {
            var hits = new int[pointCount];
            int passes = 0;
            for (int sample = 0; sample < Samples; sample++)
            {
                if (SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), pointCount, out int index))
                {
                    hits[index]++;
                    passes++;
                }
            }

            double expected = passes / (double)pointCount;
            for (int index = 0; index < pointCount; index++)
            {
                Assert.That(hits[index], Is.GreaterThan(0), $"Point {index} was never chosen.");
                Assert.That(hits[index], Is.InRange(expected * 0.75, expected * 1.25),
                    $"Point {index} was chosen {hits[index]} times out of {passes}.");
            }
        }

        [Test]
        public void TryChoosePoint_PointDoesNotFollowTheChanceBits()
        {
            // If the index were read from the bits that decide the chance, every passing seed would land on a narrow set of points.
            var seen = new HashSet<int>();
            for (int sample = 0; sample < Samples; sample++)
            {
                if (SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), 100, out int index))
                {
                    seen.Add(index);
                }
            }

            Assert.That(seen.Count, Is.GreaterThan(90));
        }

        // ---- independence from the other seed-driven rolls -----------------------------------------------------------------

        [Test]
        public void TryChoosePoint_DoesNotFollowTheLockedChestRoll()
        {
            AssertIndependent(seed => LockedChestSpawnRules.ShouldSpawnLocked(seed, 15));
        }

        [Test]
        public void TryChoosePoint_DoesNotFollowTheJarRoll()
        {
            AssertIndependent(seed => JarBreakableSpawnRules.ShouldSpawnJar(seed, 15));
        }

        [Test]
        public void TryChoosePoint_DoesNotFollowTheCoffinRoll()
        {
            AssertIndependent(seed => CoffinContainerSpawnRules.ShouldSpawnCoffin(seed, 15));
        }

        [Test]
        public void TryChoosePoint_UsesItsOwnDomainInsteadOfTheBareSeedRoll()
        {
            // A rule that rolled without a domain of its own would agree with the roll of any other caller that does the same.
            int bothPass = 0;
            for (int sample = 0; sample < Samples; sample++)
            {
                ulong seed = RaidSeed(sample);
                bool altar = SocketAltarSpawnRules.TryChoosePoint(seed, 7, out _);
                bool bare = SeededChanceRoll.Passes(seed, 0UL, 15);
                if (altar && bare)
                {
                    bothPass++;
                }
            }

            AssertJointRate(bothPass);
        }

        private static void AssertIndependent(System.Func<ulong, bool> other)
        {
            int bothPass = 0;
            int otherPass = 0;
            for (int sample = 0; sample < Samples; sample++)
            {
                ulong seed = RaidSeed(sample);
                bool altar = SocketAltarSpawnRules.TryChoosePoint(seed, 7, out _);
                bool theOther = other(seed);
                otherPass += theOther ? 1 : 0;
                if (altar && theOther)
                {
                    bothPass++;
                }
            }

            Assert.That(otherPass, Is.GreaterThan(0));
            AssertJointRate(bothPass);
        }

        private static void AssertJointRate(int bothPass)
        {
            // Independent 15% rolls coincide in 2.25% of the seeds (450 of 20,000, deviation near 21). A shared roll would give 3,000.
            Assert.That(bothPass, Is.InRange(Samples * 18 / 1000, Samples * 27 / 1000));
        }

        // ---- the points of the scene -------------------------------------------------------------------------------------

        [Test]
        public void CollectPoints_PoolsEveryPointOfEveryAltarGroupAndNothingElse()
        {
            var holder = new GameObject("Altar points");
            try
            {
                Transform[] first = Points(holder, "A", 3);
                Transform[] second = Points(holder, "B", 2);
                Transform[] loot = Points(holder, "Loot", 4);
                var groups = new List<SpawnGroupDefinition>
                {
                    new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = first, Amount = 1 },
                    new() { Group = SpawnGroupType.Loot, SpawnPoints = loot, Amount = 4 },
                    null,
                    new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = second, Amount = 1 },
                    new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = null, Amount = 1 }
                };
                var pool = new List<Transform> { holder.transform };

                int count = SocketAltarSpawnRules.CollectPoints(groups, pool);

                Assert.That(count, Is.EqualTo(5));
                Assert.That(pool, Is.EqualTo(first.Concat(second).ToArray()));
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        [Test]
        public void CollectPoints_WithoutAnAltarGroupFindsNothing()
        {
            var pool = new List<Transform>();
            Assert.That(SocketAltarSpawnRules.CollectPoints(null, pool), Is.Zero);
            Assert.That(SocketAltarSpawnRules.CollectPoints(new List<SpawnGroupDefinition>(), pool), Is.Zero);
            Assert.That(SocketAltarSpawnRules.CollectPoints(new List<SpawnGroupDefinition>
            {
                new() { Group = SpawnGroupType.Loot, SpawnPoints = new Transform[2], Amount = 2 }
            }, pool), Is.Zero);
            Assert.That(pool, Is.Empty);
        }

        [Test]
        public void TryRoll_AcrossSeveralGroupsAndManyPoints_ChoosesAtMostOnePoint()
        {
            var holder = new GameObject("Altar points");
            try
            {
                var groups = new List<SpawnGroupDefinition>
                {
                    new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = Points(holder, "A", 4), Amount = 3 },
                    new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = Points(holder, "B", 4), Amount = 3 }
                };
                var pool = new List<Transform>();
                int altars = 0;
                for (int sample = 0; sample < Samples; sample++)
                {
                    // A fresh Raid each time: one state, one roll.
                    var state = new SocketAltarSpawnState();
                    if (SocketAltarSpawnRules.TryRoll(state, groups, SessionSeedOf(sample), SceneGeneration, pool, out Transform point))
                    {
                        altars++;
                        Assert.That(point, Is.Not.Null);
                        Assert.That(pool, Does.Contain(point));
                    }
                    else
                    {
                        Assert.That(point, Is.Null);
                    }

                    Assert.That(state.HasRolled, Is.True);
                }

                Assert.That(altars, Is.InRange(Samples * 14 / 100, Samples * 16 / 100));
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        [Test]
        public void TryRoll_WithoutPoints_SpawnsNothingAndSpendsNoRoll()
        {
            var state = new SocketAltarSpawnState();
            var pool = new List<Transform>();

            Assert.That(SocketAltarSpawnRules.TryRoll(state, null, 1UL, SceneGeneration, pool, out Transform point), Is.False);
            Assert.That(point, Is.Null);
            Assert.That(SocketAltarSpawnRules.TryRoll(state, new List<SpawnGroupDefinition>
            {
                new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = new Transform[0], Amount = 1 }
            }, 1UL, SceneGeneration, pool, out point), Is.False);
            Assert.That(point, Is.Null);
            Assert.That(state.HasRolled, Is.False);
        }

        // ---- exactly once -----------------------------------------------------------------------------------------------

        [Test]
        public void TryRoll_NeverRollsASecondTime_WhenTheFirstRollSpawnedTheAltar()
        {
            var holder = new GameObject("Altar points");
            try
            {
                var groups = new List<SpawnGroupDefinition>
                {
                    new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = Points(holder, "A", 6), Amount = 1 }
                };
                var pool = new List<Transform>();
                ulong seed = FindSeed(passes: true, pointCount: 6);
                var state = new SocketAltarSpawnState();

                Assert.That(SocketAltarSpawnRules.TryRoll(state, groups, seed, SceneGeneration, pool, out Transform first), Is.True);
                Assert.That(first, Is.Not.Null);

                Assert.That(SocketAltarSpawnRules.TryRoll(state, groups, seed, SceneGeneration, pool, out Transform second), Is.False);
                Assert.That(second, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        [Test]
        public void TryRoll_NeverRollsASecondTime_WhenTheFirstRollSpawnedNothing()
        {
            var holder = new GameObject("Altar points");
            try
            {
                var groups = new List<SpawnGroupDefinition>
                {
                    new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = Points(holder, "A", 6), Amount = 1 }
                };
                var pool = new List<Transform>();
                var state = new SocketAltarSpawnState();

                Assert.That(SocketAltarSpawnRules.TryRoll(
                    state, groups, FindSeed(passes: false, pointCount: 6), SceneGeneration, pool, out _), Is.False);
                Assert.That(state.HasRolled, Is.True);

                // The same Raid asked again, now with a seed that would have passed: "rolled and got nothing" stays nothing.
                Assert.That(SocketAltarSpawnRules.TryRoll(
                    state, groups, FindSeed(passes: true, pointCount: 6), SceneGeneration, pool, out Transform point), Is.False);
                Assert.That(point, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        [Test]
        public void SpawnState_RollsOnceAndForgetsOnlyWhenCleared()
        {
            var state = new SocketAltarSpawnState();
            Assert.That(state.HasRolled, Is.False);
            Assert.That(state.TryBeginRoll(), Is.True);
            Assert.That(state.HasRolled, Is.True);
            Assert.That(state.TryBeginRoll(), Is.False);

            // A new scene generation or a shutdown starts a new Raid.
            state.Clear();
            Assert.That(state.HasRolled, Is.False);
            Assert.That(state.TryBeginRoll(), Is.True);
        }

        // ---- spawn group type and policy ---------------------------------------------------------------------------------

        [Test]
        public void SocketAltarGroupType_IsAppendedAtTheEndOfTheEnumWithoutRenumbering()
        {
            Assert.That((int)SpawnGroupType.Players, Is.EqualTo(0));
            Assert.That((int)SpawnGroupType.Enemies, Is.EqualTo(1));
            Assert.That((int)SpawnGroupType.Loot, Is.EqualTo(2));
            Assert.That((int)SpawnGroupType.NPCs, Is.EqualTo(3));
            Assert.That((int)SpawnGroupType.Bosses, Is.EqualTo(4));
            Assert.That((int)SpawnGroupType.Misc, Is.EqualTo(5));
            Assert.That((int)SpawnGroupType.Breakables, Is.EqualTo(6));
            Assert.That((int)SpawnGroupType.Reinforcements, Is.EqualTo(7));
            Assert.That((int)SpawnGroupType.SocketAltar, Is.EqualTo(8));
            Assert.That(System.Enum.GetValues(typeof(SpawnGroupType)).Length, Is.EqualTo(9));
        }

        [Test]
        public void Policy_ResolvesTheAltarGroupToItsOwnIntegration()
        {
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.SocketAltar),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.SocketAltar));
            Assert.That(InitialSpawnGroupPolicy.SpawnKind.SocketAltar,
                Is.Not.EqualTo(InitialSpawnGroupPolicy.SpawnKind.Unsupported));
        }

        [Test]
        public void Policy_KeepsEveryExistingGroupResolution()
        {
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.Players),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.Unsupported));
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.Enemies),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.Enemies));
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.Loot),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.LootContainers));
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.NPCs),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.Unsupported));
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.Bosses),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.Unsupported));
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.Misc),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.Unsupported));
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.Breakables),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.Breakables));
            Assert.That(InitialSpawnGroupPolicy.Resolve(SpawnGroupType.Reinforcements),
                Is.EqualTo(InitialSpawnGroupPolicy.SpawnKind.ReinforcementPoints));
        }

        // ---- the Spawn Manager reference ----------------------------------------------------------------------------------

        [Test]
        public void SpawnManager_CopiesTheAltarPrefabReferenceFromTheSceneManager()
        {
            var sourceObject = new GameObject("Scene manager");
            var targetObject = new GameObject("Persistent manager");
            try
            {
                NetworkSpawnManager source = sourceObject.AddComponent<NetworkSpawnManager>();
                NetworkSpawnManager target = targetObject.AddComponent<NetworkSpawnManager>();
                var reference = new Fusion.NetworkPrefabRef(1L, 2L);
                typeof(NetworkSpawnManager)
                    .GetField("_socketAltarPrefab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .SetValue(source, reference);

                Assert.That(target.SocketAltarPrefab.IsValid, Is.False);
                // The copy reports the unrelated loot-container validation failure of an empty manager; the Altar reference is copied
                // before any of that validation, exactly like the container prefabs.
                UnityEngine.TestTools.LogAssert.Expect(LogType.Error,
                    new System.Text.RegularExpressions.Regex("no valid loot-container prefab"));
                target.CopyReferencesFrom(source);

                Assert.That(target.SocketAltarPrefab == reference, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(sourceObject);
                Object.DestroyImmediate(targetObject);
            }
        }

        // ---- helpers -------------------------------------------------------------------------------------------------------

        private static Transform[] Points(GameObject holder, string prefix, int count)
        {
            var points = new Transform[count];
            for (int index = 0; index < count; index++)
            {
                var point = new GameObject($"{prefix}_{index}");
                point.transform.SetParent(holder.transform, false);
                point.transform.position = new Vector3(index, prefix.Length, 0f);
                points[index] = point.transform;
            }

            return points;
        }

        /// <summary>A loot session seed whose Altar roll (at <see cref="SceneGeneration"/>) passes or fails.</summary>
        private static ulong FindSeed(bool passes, int pointCount)
        {
            for (int sample = 0; sample < 10_000; sample++)
            {
                if (SocketAltarSpawnRules.TryChoosePoint(RaidSeed(sample), pointCount, out _) == passes)
                {
                    return SessionSeedOf(sample);
                }
            }

            Assert.Fail("No seed with the requested outcome was found.");
            return 0UL;
        }
    }
}
#endif

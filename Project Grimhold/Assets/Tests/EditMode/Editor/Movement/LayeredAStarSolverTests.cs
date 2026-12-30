using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;

namespace Tests.EditMode.Movement
{
    [TestFixture]
    public sealed class LayeredAStarSolverTests
    {
        private const int Size = 24;

        [Test]
        public void Paths_AreExactlyThoseOfTheLinearScan([Values(1, 2, 3, 4, 5, 6, 7, 8)] int seed)
        {
            var random = new System.Random(seed);
            LayeredNavigationGraph graph = CreateRandomGraph(random);
            var solver = new LayeredAStarSolver();
            var reference = new LinearScanLayeredSolver();
            var path = new List<LayeredNodeCoord>();
            var expected = new List<LayeredNodeCoord>();
            int found = 0;
            int crossed = 0;
            for (int query = 0; query < 60; query++)
            {
                EnemyVerticalCapabilities capabilities = EnemyVerticalCapabilities.TerrestrialStandard;
                capabilities.CanUseRope = random.Next(2) == 0;
                capabilities.CanFlyOverOpenings = random.Next(4) == 0;
                if (query % 10 == 9) graph.SetLinkOccupancy(random.Next(12), random.Next(2) == 0);
                LayeredNodeCoord start = RandomNode(random);
                LayeredNodeCoord goal = RandomNode(random);
                int limit = query % 7 == 6 ? 40 : 8000;

                bool expectedFound = reference.TryFindPath(graph, in start, in goal, in capabilities, expected, limit);
                bool actualFound = solver.TryFindPath(graph, in start, in goal, in capabilities, path, limit);

                Assert.That(actualFound, Is.EqualTo(expectedFound), $"query {query}");
                Assert.That(path, Is.EqualTo(expected), $"query {query}");
                Assert.That(solver.LastSearchIterations, Is.EqualTo(reference.LastSearchIterations), $"query {query}");
                if (!expectedFound) continue;
                found++;
                if (start.Band != goal.Band) crossed++;
            }

            Assert.That(found, Is.GreaterThan(5), "The random graph leaves too few reachable queries to compare.");
            Assert.That(crossed, Is.GreaterThan(0), "No compared path changes cota.");
        }

        [Test]
        public void PostFallCheck_AllocatesNothing_OnceWarm()
        {
            var graph = new LayeredNavigationGraph(0, Size, Size, 1f, Vector2.zero);
            graph.FillBandWalkable(ElevationBand.Base, true);
            graph.FillBandWalkable(ElevationBand.Upper, true);
            graph.RegisterDynamicConnectionLink(1, 0, ElevationBand.Base, new Vector2(20f, 20f), ElevationBand.Upper,
                new Vector2(20f, 20f), ElevationConnectionType.StructuralStair, false);
            var solver = new LayeredAStarSolver();
            EnemyVerticalCapabilities capabilities = EnemyVerticalCapabilities.TerrestrialStandard;
            var current = new SpatialIdentity(0, new Vector2(2f, 2f), ElevationBand.Base, 0f);
            var home = new SpatialIdentity(0, new Vector2(3f, 2f), ElevationBand.Upper, 1f);
            Assert.That(EnemyVerticalPursuitRules.TryResolvePostFallHomeAnchor(
                graph, solver, in capabilities, in current, in home, out SpatialIdentity resolved), Is.False);
            Assert.That(resolved.EffectiveBand, Is.EqualTo(ElevationBand.Upper));

            Assert.That(() =>
            {
                EnemyVerticalPursuitRules.TryResolvePostFallHomeAnchor(graph, solver, in capabilities, in current, in home, out _);
            }, Is.Not.AllocatingGCMemory());
        }

        private static LayeredNodeCoord RandomNode(System.Random random) =>
            new LayeredNodeCoord(0, (ElevationBand)(random.Next(3) - 1), random.Next(Size), random.Next(Size));

        private static LayeredNavigationGraph CreateRandomGraph(System.Random random)
        {
            var graph = new LayeredNavigationGraph(0, Size, Size, 1f, Vector2.zero);
            for (int band = -1; band <= 1; band++)
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                        graph.SetWalkable((ElevationBand)band, x, y, random.Next(100) < 78);
            graph.MarkOpeningRegion(ElevationBand.Base, new Bounds(new Vector3(8f, 8f), new Vector3(5f, 5f)));
            for (int link = 0; link < 12; link++)
            {
                var lower = (ElevationBand)(random.Next(2) - 1);
                var anchor = new Vector2(random.Next(Size), random.Next(Size));
                ElevationConnectionType type = link % 3 == 0 ? ElevationConnectionType.StructuralStair
                    : link % 3 == 1 ? ElevationConnectionType.Rope : ElevationConnectionType.FloorOpening;
                graph.RegisterDynamicConnectionLink(link, 0, lower, anchor, (ElevationBand)((int)lower + 1),
                    anchor + new Vector2(random.Next(2), 0f), type, random.Next(6) == 0);
            }

            return graph;
        }
    }
}

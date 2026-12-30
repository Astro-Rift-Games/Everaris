using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Tests.EditMode.Movement
{
    [TestFixture]
    public sealed class EnemyPathfindingNavigatorRobustnessTests
    {
        private const int WorldCollisionLayer = 6;
        private readonly List<Object> _createdObjects = new();
        private PathfindingGridConfig _config;
        private Tile _tile;

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    Object.DestroyImmediate(_createdObjects[i]);
                }
            }
            _createdObjects.Clear();

            if (_config != null)
            {
                Object.DestroyImmediate(_config);
                _config = null;
            }

            if (_tile != null)
            {
                Object.DestroyImmediate(_tile);
                _tile = null;
            }
        }

        [Test]
        public void UnreachableTarget_ApproachesClosestReachablePoint_AndDoesNotRetryEveryTick()
        {
            PathfindingGrid grid = CreateGrid(12, 12);
            // Full horizontal wall sealing y = 6 from x = 0 to x = 12
            CreateWall("SealWall", new Vector2(6f, 6f), new Vector2(12f, 1f));
            Physics2D.SyncTransforms();
            grid.Build();

            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 0.5f);
            nav.Initialize(null);

            Vector2 start = new Vector2(6f, 2f);
            Vector2 sealedTarget = new Vector2(6f, 10f);

            // Tick 1: should move north toward the closest reachable node near the wall (y ~ 5), NOT stall at Vector2.zero
            Vector2 dirTick1 = nav.GetDirectionToTarget(start, sealedTarget, currentTick: 1);
            Assert.That(dirTick1.sqrMagnitude, Is.GreaterThan(0.5f),
                "When target is sealed off, enemy must approach the closest reachable node instead of freezing.");
            Assert.That(dirTick1.y, Is.GreaterThan(0.5f));

            // Tick 2: must respect repath cadence (0.5s = 25 ticks at 50Hz), NOT overwrite _lastRepathTick every tick
            nav.GetDirectionToTarget(start, sealedTarget, currentTick: 2);
            int lastRepathTick = GetPrivateField<int>(nav, "_lastRepathTick");
            Assert.That(lastRepathTick, Is.EqualTo(1),
                "Navigator must not rerun A* on consecutive tick 2 when target is unreachable.");
        }

        [Test]
        public void ReachingFinalWaypoint_ExhaustsPathInsteadOfStayingValidForever()
        {
            PathfindingGrid grid = CreateGrid(10, 10);
            Physics2D.SyncTransforms();
            grid.Build();

            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 2.0f);
            nav.Initialize(null);

            Vector2 start = new Vector2(2f, 2f);
            Vector2 goal = new Vector2(5f, 2f);

            Vector2 dir = nav.GetDirectionToTarget(start, goal, currentTick: 1);
            Assert.That(dir.sqrMagnitude, Is.GreaterThan(0.5f));

            // Move right onto the goal on tick 2 (well before repath interval)
            Vector2 dirAtGoal = nav.GetDirectionToTarget(goal - new Vector2(0.1f, 0f), goal, currentTick: 2);
            Assert.That(dirAtGoal, Is.EqualTo(Vector2.zero),
                "Upon reaching the final waypoint within reach radius, navigator must report arrival (Vector2.zero).");
            Assert.That(nav.HasValidPath, Is.False,
                "Path must be marked exhausted once the final waypoint is reached.");
            Assert.That(nav.HasReachedDestination, Is.True,
                "Navigator must report HasReachedDestination == true on final waypoint arrival.");
        }

        [Test]
        public void NoProgressForStuckTimeout_FlagsIsStuck_AndMovingResetsIt()
        {
            PathfindingGrid grid = CreateGrid(10, 10);
            Physics2D.SyncTransforms();
            grid.Build();

            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 2.0f);
            SetField(nav, "_stuckTimeoutSeconds", 0.5f); // 25 ticks at default 0.02s dt
            SetField(nav, "_stuckMinProgressDistance", 0.25f);
            nav.Initialize(null, hasStateAuthority: true, requestKeyOverride: 0);

            Vector2 stuckPos = new Vector2(2f, 2f);
            Vector2 goal = new Vector2(8f, 2f);

            for (int tick = 1; tick <= 24; tick++)
            {
                nav.GetDirectionToTarget(stuckPos, goal, currentTick: tick);
                Assert.That(nav.IsStuck, Is.False, $"Should not be stuck yet at tick {tick}.");
            }

            // At tick 26 (25 ticks elapsed from anchor tick 1), must flag IsStuck
            nav.GetDirectionToTarget(stuckPos, goal, currentTick: 26);
            Assert.That(nav.IsStuck, Is.True, "Navigator must report IsStuck after stuckTimeoutSeconds without progress.");

            // Moving beyond _stuckMinProgressDistance clears IsStuck
            nav.GetDirectionToTarget(stuckPos + new Vector2(0.5f, 0f), goal, currentTick: 27);
            Assert.That(nav.IsStuck, Is.False, "Meaningful progress must clear IsStuck.");
        }

        [Test]
        public void MassInvalidation_SpreadsTheSearchesOverTicks_AndServesEveryEnemy()
        {
            const int budget = 3;
            const int enemies = 12;
            PathfindingGrid grid = CreateGrid(12, 12);
            SetField(_config, "_maxPathSearchesPerTick", budget);
            Physics2D.SyncTransforms();
            grid.Build();
            var navigators = new List<EnemyPathfindingNavigator>();
            for (int i = 0; i < enemies; i++)
            {
                EnemyPathfindingNavigator navigator = CreateNavigator(repathIntervalSeconds: 5f);
                navigator.Initialize(null);
                navigators.Add(navigator);
            }

            var start = new Vector2(2f, 2f);
            var goal = new Vector2(9f, 9f);
            AssertServedWithinBudget(firstTick: 10);
            foreach (EnemyPathfindingNavigator navigator in navigators) navigator.InvalidatePath();
            AssertServedWithinBudget(firstTick: 40);

            void AssertServedWithinBudget(int firstTick)
            {
                for (int tick = firstTick; tick < firstTick + enemies / budget; tick++)
                {
                    int searches = 0;
                    foreach (EnemyPathfindingNavigator navigator in navigators)
                    {
                        navigator.GetDirectionToTarget(start, goal, tick);
                        if (GetPrivateField<int>(navigator, "_lastRepathTick") == tick) searches++;
                    }

                    Assert.That(searches, Is.EqualTo(budget), $"tick {tick}");
                }

                foreach (EnemyPathfindingNavigator navigator in navigators) Assert.That(navigator.HasValidPath, Is.True);
            }
        }

        [Test]
        public void ClosingADoorOnSeveralPursuers_StopsThemUntilEachGetsANewPath()
        {
            const int budget = 2;
            const int enemies = 8;
            PathfindingGrid grid = CreateGrid(12, 12);
            SetField(_config, "_maxPathSearchesPerTick", budget);
            CreateWall("LeftWall", new Vector2(2.75f, 6f), new Vector2(5.5f, 1f));
            CreateWall("RightWall", new Vector2(8f, 6f), new Vector2(3f, 1f));
            BoxCollider2D door = CreateWall("Door", new Vector2(6f, 6f), Vector2.one).GetComponent<BoxCollider2D>();
            door.enabled = false;
            Physics2D.SyncTransforms();
            grid.Build();
            var start = new Vector2(6f, 3f);
            var goal = new Vector2(6f, 9f);
            var navigators = new List<EnemyPathfindingNavigator>();
            for (int i = 0; i < enemies; i++)
            {
                EnemyPathfindingNavigator navigator = CreateNavigator(repathIntervalSeconds: 5f);
                navigator.Initialize(null);
                navigators.Add(navigator);
            }

            for (int tick = 1; tick <= enemies / budget; tick++)
                foreach (EnemyPathfindingNavigator navigator in navigators) navigator.GetDirectionToTarget(start, goal, tick);

            door.enabled = true;
            Physics2D.SyncTransforms();
            grid.RefreshRegion(door.bounds);
            for (int wait = 1; wait <= enemies / budget; wait++)
            {
                int tick = 20 + wait;
                int served = 0;
                foreach (EnemyPathfindingNavigator navigator in navigators)
                {
                    Vector2 direction = navigator.GetDirectionToTarget(start, goal, tick);
                    if (GetPrivateField<int>(navigator, "_lastRepathTick") > 20) served++;
                    else Assert.That(direction, Is.EqualTo(Vector2.zero), $"Walks through the closed door on tick {tick}.");
                }

                Assert.That(served, Is.EqualTo(wait * budget), $"tick {tick}");
            }
        }

        [Test]
        public void ChasingAWalkingTarget_NeverStops([Values(1f, 2f, 3f)] float gap, [Values(3f, 4f)] float targetSpeed)
        {
            PathfindingGrid grid = CreateGrid(40, 6);
            Physics2D.SyncTransforms();
            grid.Build();
            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 0.5f);
            nav.Initialize(null);
            var enemy = new Vector2(3f, 2f);
            Vector2 target = enemy + Vector2.right * gap;
            // Closer than the moved threshold plus the waypoint radius, the enemy counts as arrived.
            const float arrivalMargin = 1.5f + 0.3f;
            int stopped = 0;
            for (int tick = 1; tick <= 250; tick++)
            {
                target += Vector2.right * (targetSpeed * 0.02f);
                Vector2 direction = nav.GetDirectionToTarget(enemy, target, tick);
                if (direction == Vector2.zero && Vector2.Distance(enemy, target) > arrivalMargin) stopped++;
                enemy += direction * (3.5f * 0.02f);
            }

            Assert.That(stopped, Is.Zero);
        }

        [Test]
        public void TargetBehindAWall_IsNotFollowedInAStraightLine()
        {
            PathfindingGrid grid = CreateGrid(14, 8);
            CreateWall("Wall", new Vector2(7f, 5f), new Vector2(1f, 6f));
            Physics2D.SyncTransforms();
            grid.Build();

            Assert.That(grid.IsWalkableLine(new Vector2(3f, 5f), new Vector2(11f, 5f), ElevationBand.Base), Is.False);
            Assert.That(grid.IsWalkableLine(new Vector2(3f, 5f), new Vector2(5f, 5f), ElevationBand.Base), Is.True);

            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 5f);
            nav.Initialize(null);
            var enemy = new Vector2(5.5f, 5f);
            for (int tick = 1; tick <= 40; tick++)
            {
                // The target slides across the wall while the enemy stands at the end of its path.
                Vector2 direction = nav.GetDirectionToTarget(enemy, enemy + Vector2.right * (tick * 0.1f), tick);
                if (tick > 20) Assert.That(direction, Is.EqualTo(Vector2.zero), $"tick {tick}");
            }
        }

        [Test]
        public void RepathAcrossCotas_AllocatesNothing_OnceWarm()
        {
            PathfindingGrid grid = CreateGrid(14, 6);
            Physics2D.SyncTransforms();
            grid.Build();
            var graph = new LayeredNavigationGraph(0, grid.Width, grid.Height, _config.NodeSize, Vector2.zero);
            SetField(grid, "_layeredGraph", graph);
            graph.FillBandWalkable(ElevationBand.Base, true);
            graph.FillBandWalkable(ElevationBand.Upper, true);
            graph.RegisterDynamicConnectionLink(1, 0, ElevationBand.Base, new Vector2(6f, 2f), ElevationBand.Upper,
                new Vector2(6f, 2f), ElevationConnectionType.StructuralStair, false);
            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 5f);
            nav.Initialize(null);
            int tick = 1;
            void Repath()
            {
                nav.InvalidatePath();
                nav.GetDirectionToTarget(new Vector2(2f, 2f), new Vector2(11f, 2f), ++tick, ElevationBand.Upper,
                    EnemyVerticalCapabilities.TerrestrialStandard, PathRequestActivity.Pursuit);
            }

            Repath();
            Assert.That(nav.HasValidPath, Is.True);
            Assert.That(GetPrivateField<List<LayeredNodeCoord>>(nav, "_layeredPathBuffer"), Is.Not.Empty, "No multi-cota search ran.");
            Assert.That(Repath, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void WaitingForATurn_KeepsAUsablePath_AndIsNotBeingStuck()
        {
            PathfindingGrid grid = CreateGrid(14, 6);
            SetField(_config, "_maxPathSearchesPerTick", 1);
            Physics2D.SyncTransforms();
            grid.Build();
            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 0.1f); // 5 ticks
            SetField(nav, "_stuckTimeoutSeconds", 0.25f); // 13 ticks
            nav.Initialize(null);
            var start = new Vector2(2f, 2f);
            var goal = new Vector2(11f, 2f);
            nav.GetDirectionToTarget(start, goal, currentTick: 1);

            // The refresh is due on tick 6, but other searches took the budget until tick 40.
            grid.RequestScheduler.Charge(40, 1);
            Assert.That(nav.GetDirectionToTarget(start, goal, currentTick: 6).x, Is.GreaterThan(0.5f));
            Assert.That(GetPrivateField<int>(nav, "_lastRepathTick"), Is.EqualTo(1));

            nav.InvalidatePath();
            for (int tick = 7; tick <= 30; tick++)
            {
                Assert.That(nav.GetDirectionToTarget(start, goal, tick), Is.EqualTo(Vector2.zero), $"tick {tick}");
                Assert.That(nav.IsStuck, Is.False, $"tick {tick}");
            }
        }

        [Test]
        public void FirstRequest_IsServedOnTheSameTick()
        {
            PathfindingGrid grid = CreateGrid(10, 10);
            Physics2D.SyncTransforms();
            grid.Build();
            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 0.5f);
            nav.Initialize(null, hasStateAuthority: true, requestKeyOverride: 5);

            Assert.That(nav.GetDirectionToTarget(new Vector2(2f, 2f), new Vector2(8f, 2f), currentTick: 10).x, Is.GreaterThan(0.5f));
        }

        [Test]
        public void TargetThatKeepsMoving_IsFollowedAtTheConfiguredCadence()
        {
            PathfindingGrid grid = CreateGrid(30, 6);
            Physics2D.SyncTransforms();
            grid.Build();
            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 0.5f); // 25 ticks
            nav.Initialize(null);
            var searches = new List<int>();
            for (int tick = 1; tick <= 100; tick++)
            {
                nav.GetDirectionToTarget(new Vector2(2f, 2f), new Vector2(4f + tick * 0.2f, 2f), tick);
                if (GetPrivateField<int>(nav, "_lastRepathTick") == tick) searches.Add(tick);
            }

            Assert.That(searches, Is.EqualTo(new[] { 1, 26, 51, 76 }));
        }

        [Test]
        public void NewDestinationAfterAnArrival_IsNotReportedAsReached()
        {
            PathfindingGrid grid = CreateGrid(14, 6);
            Physics2D.SyncTransforms();
            grid.Build();
            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 5f);
            nav.Initialize(null);
            var goal = new Vector2(5f, 2f);
            nav.GetDirectionToTarget(new Vector2(2f, 2f), goal, currentTick: 1);
            nav.GetDirectionToTarget(goal, goal, currentTick: 2);
            Assert.That(nav.HasReachedDestination, Is.True);

            Vector2 direction = nav.GetDirectionToTarget(goal, new Vector2(11f, 2f), currentTick: 3);

            Assert.That(nav.HasReachedDestination, Is.False, "The arrival belongs to the previous destination.");
            Assert.That(direction.x, Is.GreaterThan(0.5f));
        }

        [Test]
        public void ClosingDoorOnActivePath_InvalidatesCachedPathOnNextTick()
        {
            PathfindingGrid grid = CreateGrid(12, 12);
            // Horizontal wall with a doorway gap at x in [5.5, 6.5] and an open detour around x = 10.5
            CreateWall("LeftWall", new Vector2(2.75f, 6f), new Vector2(5.5f, 1f));   // x:[0, 5.5]
            CreateWall("RightWall", new Vector2(8.0f, 6f), new Vector2(3.0f, 1f));   // x:[6.5, 9.5]
            GameObject door = CreateWall("DoorBlocker", new Vector2(6.0f, 6f), new Vector2(1.0f, 1f));
            BoxCollider2D doorCollider = door.GetComponent<BoxCollider2D>();
            doorCollider.enabled = false; // Initially open!

            Physics2D.SyncTransforms();
            grid.Build();

            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 5.0f); // Very long repath interval
            nav.Initialize(null);

            Vector2 start = new Vector2(6.0f, 3.0f);
            Vector2 goal = new Vector2(6.0f, 9.0f);

            // Tick 1: door is open -> straight path north through x=6
            Vector2 dirOpen = nav.GetDirectionToTarget(start, goal, currentTick: 1);
            Assert.That(dirOpen.y, Is.GreaterThan(0.8f));
            int tickBeforeClose = GetPrivateField<int>(nav, "_lastRepathTick");

            // Close the door and refresh grid region (exact call NetworkDoor makes)
            doorCollider.enabled = true;
            Physics2D.SyncTransforms();
            grid.RefreshRegion(doorCollider.bounds);

            // Tick 2 (well before 5s repath interval!): navigator MUST invalidate and recalculate immediately!
            nav.GetDirectionToTarget(start, goal, currentTick: 2);
            int tickAfterClose = GetPrivateField<int>(nav, "_lastRepathTick");

            Assert.That(tickAfterClose, Is.EqualTo(2),
                "Closing a door on the active path must invalidate and recalculate on the very next tick.");
        }

        [Test]
        public void ExhaustingMaxPathIterations_ExposesLastSearchHitIterationLimit_AndResetsOnClearOrCompletePath()
        {
            PathfindingGrid grid = CreateGrid(12, 12);
            SetField(_config, "_maxPathIterations", 4);
            CreateWall("SealWall", new Vector2(6f, 6f), new Vector2(12f, 1f));
            Physics2D.SyncTransforms();
            grid.Build();

            EnemyPathfindingNavigator nav = CreateNavigator(repathIntervalSeconds: 0.5f);
            nav.Initialize(null);

            Vector2 start = new Vector2(6f, 2f);
            Vector2 sealedTarget = new Vector2(6f, 10f);

            nav.GetDirectionToTarget(start, sealedTarget, currentTick: 1);
            Assert.That(nav.LastSearchHitIterationLimit, Is.True,
                "Navigator must expose LastSearchHitIterationLimit when A* hits MaxPathIterations.");

            nav.InvalidatePath();
            Assert.That(nav.LastSearchHitIterationLimit, Is.False,
                "InvalidatePath must reset LastSearchHitIterationLimit.");

            nav.GetDirectionToTarget(start, new Vector2(6.2f, 2f), currentTick: 2);
            Assert.That(nav.LastSearchHitIterationLimit, Is.False,
                "A subsequent complete search must keep LastSearchHitIterationLimit false.");
        }

        private PathfindingGrid CreateGrid(int tilesX, int tilesY)
        {
            _config = ScriptableObject.CreateInstance<PathfindingGridConfig>();
            SetField(_config, "_nodeSize", 0.5f);
            SetField(_config, "_agentRadius", 0.42f);
            SetField(_config, "_physicalColliderRadius", 0.4f);
            SetField(_config, "_pathSmoothingSafetyMargin", 0.02f);
            SetField(_config, "_obstacleLayer", (LayerMask)(1 << WorldCollisionLayer));
            SetField(_config, "_maxPathIterations", 8000);

            var root = new GameObject("TestNavGridRoot", typeof(Grid));
            _createdObjects.Add(root);

            var tilemapObj = new GameObject("Floor", typeof(Tilemap));
            tilemapObj.transform.SetParent(root.transform, false);
            _tile = ScriptableObject.CreateInstance<Tile>();
            Tilemap tilemap = tilemapObj.GetComponent<Tilemap>();
            for (int x = 0; x < tilesX; x++)
            {
                for (int y = 0; y < tilesY; y++)
                {
                    tilemap.SetTile(new Vector3Int(x, y, 0), _tile);
                }
            }

            PathfindingGrid grid = root.AddComponent<PathfindingGrid>();
            SetField(grid, "_config", _config);
            return grid;
        }

        private EnemyPathfindingNavigator CreateNavigator(float repathIntervalSeconds)
        {
            var go = new GameObject("TestEnemyNavigator");
            _createdObjects.Add(go);
            EnemyPathfindingNavigator nav = go.AddComponent<EnemyPathfindingNavigator>();
            SetField(nav, "_config", _config);
            SetField(nav, "_repathIntervalSeconds", repathIntervalSeconds);
            return nav;
        }

        private GameObject CreateWall(string name, Vector2 center, Vector2 size)
        {
            var wall = new GameObject(name, typeof(BoxCollider2D)) { layer = WorldCollisionLayer };
            wall.transform.position = center;
            wall.GetComponent<BoxCollider2D>().size = size;
            _createdObjects.Add(wall);
            return wall;
        }

        private static void SetField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }

        private static T GetPrivateField<T>(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            return (T)field.GetValue(target);
        }
    }
}

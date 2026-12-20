#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    /// <summary>
    /// EditMode tests covering Stage 4 robustness and performance fixes:
    /// - TASK-355: ReceptorLandingResolver rejects unwalkable walls and broken-floor graph cells.
    /// - TASK-359: LayeredAStarSolver short-circuits unreachable cotas in 0 iterations via HasTraversableBandPath.
    /// - TASK-353: EntityVerticalVisualPresenter avoids overwriting VisualRoot on flat Base Grounded rest.
    /// - TASK-352: ElevationAuthoringUtility warns on untagged WorldCollision/Obstacles overlapping non-Base zones.
    /// </summary>
    public sealed class ElevationStage4RobustnessTests
    {
        private static readonly BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [TearDown]
        public void TearDown()
        {
            LayeredNavigationGraph.Active = null;
            ElevationColliderRegistry.Active.Clear();
            Physics2D.SyncTransforms();
        }

        [Test]
        public void TASK355_ReceptorLandingResolver_SkipsUnwalkableWallAndGraphCellsOnTargetBand()
        {
            var wallGo = new GameObject("LandingWall_Task355") { layer = 6 };
            try
            {
                wallGo.transform.position = Vector3.zero;
                var box = wallGo.AddComponent<BoxCollider2D>();
                box.size = new Vector2(1f, 1f);
                Physics2D.SyncTransforms();

                Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(Vector2.zero, 0, ElevationBand.Base), Is.False);

                Vector2 settled = ReceptorLandingResolver.ResolveLandingPosition(
                    Vector2.zero,
                    0,
                    ElevationBand.Base,
                    registry: null,
                    selfId: default);

                Assert.That(settled.sqrMagnitude, Is.GreaterThan(0.25f),
                    "Landing resolver must push outside a solid wall blocking the receptor center.");
                Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(settled, 0, ElevationBand.Base), Is.True,
                    "Resolved landing point must itself be walkable on the target band.");

                Object.DestroyImmediate(wallGo);
                Physics2D.SyncTransforms();

                var graph = new LayeredNavigationGraph(0, 10, 10, 1f, new Vector2(-5f, -5f));
                graph.FillBandWalkable(ElevationBand.Base, true);
                Assert.That(graph.TryWorldToCell(Vector2.zero, out int cx, out int cy), Is.True);
                graph.SetWalkable(ElevationBand.Base, cx, cy, false);
                LayeredNavigationGraph.Active = graph;

                Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(Vector2.zero, 0, ElevationBand.Base), Is.False,
                    "Unwalkable LayeredNavigationGraph cells must fail walkability check even without a wall collider.");
            }
            finally
            {
                if (wallGo != null) Object.DestroyImmediate(wallGo);
                LayeredNavigationGraph.Active = null;
                Physics2D.SyncTransforms();
            }
        }

        [Test]
        public void TASK359_LayeredAStarSolver_ShortCircuitsUnreachableBandInZeroIterations_AndBuildsWhenConnected()
        {
            var graph = new LayeredNavigationGraph(0, 20, 20, 1f, Vector2.zero);
            graph.FillBandWalkable(ElevationBand.Base, true);
            graph.FillBandWalkable(ElevationBand.Upper, true);

            // Only a PortableLadder connects Base and Upper: terrestrial enemies cannot climb it.
            var start = new LayeredNodeCoord(0, ElevationBand.Base, 2, 2);
            var goal = new LayeredNodeCoord(0, ElevationBand.Upper, 15, 15);
            graph.AddOrUpdateLink(new ElevationNavigationLink(
                1001,
                0,
                new LayeredNodeCoord(0, ElevationBand.Base, 5, 5),
                new LayeredNodeCoord(0, ElevationBand.Upper, 5, 5),
                ElevationConnectionType.PortableLadder,
                isBidirectional: true));

            var solver = new LayeredAStarSolver();
            var path = new List<LayeredNodeCoord>();

            Assert.That(graph.HasTraversableBandPath(ElevationBand.Base, ElevationBand.Upper, EnemyVerticalCapabilities.TerrestrialStandard),
                Is.False);
            bool foundTerrestrial = solver.TryFindPath(
                graph,
                in start,
                in goal,
                EnemyVerticalCapabilities.TerrestrialStandard,
                path,
                maxIterations: 2000);

            Assert.That(foundTerrestrial, Is.False);
            Assert.That(solver.LastSearchIterations, Is.EqualTo(0),
                "Unreachable cross-cota search must short-circuit in 0 iterations instead of burning the search budget.");

            EnemyVerticalCapabilities ladderUser = EnemyVerticalCapabilities.TerrestrialStandard;
            ladderUser.CanUsePortableLadder = true;
            Assert.That(graph.HasTraversableBandPath(ElevationBand.Base, ElevationBand.Upper, in ladderUser), Is.True);
            bool foundLadderUser = solver.TryFindPath(graph, in start, in goal, in ladderUser, path, maxIterations: 2000);
            Assert.That(foundLadderUser, Is.True);
            Assert.That(path.Count, Is.GreaterThan(0));
            Assert.That(path[path.Count - 1], Is.EqualTo(goal));
        }

        [Test]
        public void TASK353_EntityVerticalVisualPresenter_DoesNotOverwriteVisualRootAtFlatRest()
        {
            var ownerGo = new GameObject("VerticalVisualOwner");
            var visualRoot = new GameObject("VisualRoot");
            visualRoot.transform.SetParent(ownerGo.transform, false);
            try
            {
                ownerGo.AddComponent<EntityElevationNetworkController>();
                var elev = ownerGo.GetComponent<EntityElevationNetworkController>();
                var presenter = ownerGo.AddComponent<EntityVerticalVisualPresenter>();

                MethodInfo awake = typeof(EntityVerticalVisualPresenter).GetMethod("Awake", NonPublicInstance);
                MethodInfo lateUpdate = typeof(EntityVerticalVisualPresenter).GetMethod("LateUpdate", NonPublicInstance);
                Assert.That(awake, Is.Not.Null);
                Assert.That(lateUpdate, Is.Not.Null);

                awake.Invoke(presenter, null);
                lateUpdate.Invoke(presenter, null);

                // Simulate another presenter (e.g. SprintFeedbackPresenter) driving BOTH position and scale at flat Base rest.
                var externalPos = new Vector3(0.15f, -0.20f, 0f);
                var sprintScale = new Vector3(1.1f, 0.9f, 1f);
                visualRoot.transform.localPosition = externalPos;
                visualRoot.transform.localScale = sprintScale;
                lateUpdate.Invoke(presenter, null);

                Assert.That(visualRoot.transform.localPosition, Is.EqualTo(externalPos),
                    "Flat Grounded EntityVerticalVisualPresenter must preserve VisualRoot.localPosition driven by other presenters.");
                Assert.That(visualRoot.transform.localScale, Is.EqualTo(sprintScale),
                    "Flat Grounded EntityVerticalVisualPresenter must not overwrite other VisualRoot presenters every frame.");

                // Returning from Upper -> Base must restore base localPosition once, then again stop overwriting on flat rest.
                elev.SetElevationAuthoritative(0, ElevationBand.Upper);
                lateUpdate.Invoke(presenter, null);
                Assert.That(visualRoot.transform.localPosition.y, Is.GreaterThan(0.1f));

                elev.SetElevationAuthoritative(0, ElevationBand.Base);
                lateUpdate.Invoke(presenter, null);
                Assert.That(visualRoot.transform.localPosition, Is.EqualTo(Vector3.zero));

                visualRoot.transform.localPosition = externalPos;
                lateUpdate.Invoke(presenter, null);
                Assert.That(visualRoot.transform.localPosition, Is.EqualTo(externalPos),
                    "After restoring once from elevation, flat rest must again preserve external localPosition.");
            }
            finally
            {
                Object.DestroyImmediate(ownerGo);
            }
        }

        [Test]
        public void TASK352_SceneValidator_WarnsOnUntaggedColliderOverlappingNonBaseElevationZone()
        {
            var sectorGo = new GameObject("UpperSector_ValidatorTest");
            var wallGo = new GameObject("UntaggedOverlapWall_Task352") { layer = 6 };
            try
            {
                sectorGo.transform.position = new Vector3(10f, 10f, 0f);
                var sector = sectorGo.AddComponent<DynamicOcclusionSector>();
                sector.Configure(0, ElevationBand.Upper, new Vector2(3f, 3f), System.Array.Empty<Renderer>());

                wallGo.transform.position = new Vector3(10f, 10f, 0f);
                wallGo.AddComponent<BoxCollider2D>().size = new Vector2(1f, 1f);
                Physics2D.SyncTransforms();

                ElevationAuthoringUtility.ValidateActiveSceneElevationSetup(out _, out List<string> warningsBefore);
                Assert.That(
                    warningsBefore.Any(w => w.Contains("UntaggedOverlapWall_Task352") && w.Contains("defaults to Floor 0 / Base")),
                    Is.True,
                    "Scene validator must warn when an untagged WorldCollision collider overlaps non-Base elevation geometry.");

                var tag = wallGo.AddComponent<ElevationSurfaceCollider>();
                tag.Configure(0, ElevationBand.Upper);
                ElevationAuthoringUtility.ValidateActiveSceneElevationSetup(out _, out List<string> warningsAfter);
                Assert.That(
                    warningsAfter.Any(w => w.Contains("UntaggedOverlapWall_Task352")),
                    Is.False,
                    "Tagging the overlapping collider with ElevationSurfaceCollider must clear the warning.");
            }
            finally
            {
                Object.DestroyImmediate(wallGo);
                Object.DestroyImmediate(sectorGo);
                Physics2D.SyncTransforms();
            }
        }

        [Test]
        public void FIX158_ReceptorLandingResolver_DoesNotCrossSolidWallWhenReceptorCenterIsUnwalkable()
        {
            var wallGo = new GameObject("ThinWall_Fix158") { layer = 6 };
            try
            {
                // Thin vertical wall spanning x in [0.15, 0.35], y in [-3, 3].
                // Receptor center (0, 0) is outside the wall but within DefaultWalkableCheckRadius (0.35).
                // Ring 1 sample i=0 at (+0.75, 0) is walkable on the WRONG side of the wall.
                wallGo.transform.position = new Vector3(0.25f, 0f, 0f);
                wallGo.AddComponent<BoxCollider2D>().size = new Vector2(0.2f, 6f);
                Physics2D.SyncTransforms();

                Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(Vector2.zero, 0, ElevationBand.Base), Is.False);

                Vector2 settled = ReceptorLandingResolver.ResolveLandingPosition(
                    Vector2.zero,
                    0,
                    ElevationBand.Base,
                    registry: null,
                    selfId: default,
                    receptorContext: "TestReceptor_NearWall");

                Assert.That(settled.x, Is.LessThan(0.15f),
                    "Landing resolver must never cross a solid wall to reach a candidate on the opposite side.");
                Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(settled, 0, ElevationBand.Base), Is.True,
                    "Resolved landing point must be walkable on the target band.");
                Assert.That(ReceptorLandingResolver.HasClearPathOnTargetBand(Vector2.zero, settled, 0, ElevationBand.Base), Is.True,
                    "Path from receptor center to settled landing point must be unobstructed on target band.");

                // Tagging the wall Upper must isolate it from Base landing.
                var surface = wallGo.AddComponent<ElevationSurfaceCollider>();
                surface.Configure(0, ElevationBand.Upper);
                Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(Vector2.zero, 0, ElevationBand.Base), Is.True);
                Assert.That(ReceptorLandingResolver.ResolveLandingPosition(
                    Vector2.zero, 0, ElevationBand.Base, registry: null, selfId: default), Is.EqualTo(Vector2.zero));
            }
            finally
            {
                Object.DestroyImmediate(wallGo);
                Physics2D.SyncTransforms();
            }
        }

        [Test]
        public void FIX158_ReceptorLandingResolver_LogsErrorWhenNoValidPointExists()
        {
            var left = new GameObject("BoxLeft_Fix158") { layer = 6 };
            var right = new GameObject("BoxRight_Fix158") { layer = 6 };
            var top = new GameObject("BoxTop_Fix158") { layer = 6 };
            var bottom = new GameObject("BoxBottom_Fix158") { layer = 6 };
            try
            {
                left.transform.position = new Vector3(-0.25f, 0f, 0f);
                left.AddComponent<BoxCollider2D>().size = new Vector2(0.2f, 1.0f);
                right.transform.position = new Vector3(0.25f, 0f, 0f);
                right.AddComponent<BoxCollider2D>().size = new Vector2(0.2f, 1.0f);
                top.transform.position = new Vector3(0f, 0.25f, 0f);
                top.AddComponent<BoxCollider2D>().size = new Vector2(1.0f, 0.2f);
                bottom.transform.position = new Vector3(0f, -0.25f, 0f);
                bottom.AddComponent<BoxCollider2D>().size = new Vector2(1.0f, 0.2f);
                Physics2D.SyncTransforms();

                LogAssert.Expect(LogType.Error, new Regex("Receptor_BlockedCloset_42"));
                bool found = ReceptorLandingResolver.TryResolveLandingPosition(
                    Vector2.zero,
                    0,
                    ElevationBand.Base,
                    registry: null,
                    selfId: default,
                    out Vector2 resolved,
                    receptorContext: "Receptor_BlockedCloset_42");
                Assert.That(found, Is.False);
                Assert.That(resolved, Is.EqualTo(Vector2.zero));
            }
            finally
            {
                Object.DestroyImmediate(left);
                Object.DestroyImmediate(right);
                Object.DestroyImmediate(top);
                Object.DestroyImmediate(bottom);
                Physics2D.SyncTransforms();
            }
        }

        [Test]
        public void FIX158_ReceptorLandingResolver_ClearReceptorReturnsCenterUnchanged()
        {
            Vector2 center = new Vector2(3f, -2f);
            Vector2 resolved = ReceptorLandingResolver.ResolveLandingPosition(
                center, 0, ElevationBand.Base, registry: null, selfId: default);
            Assert.That(resolved, Is.EqualTo(center));
        }

        [Test]
        public void FIX158_WorldObjectElevation_ApplyDropToReceptor_ResolvesLandingWithoutCrossingWall()
        {
            var wallGo = new GameObject("PickupWall_Fix158") { layer = 6 };
            var pickupGo = new GameObject("DroppedPickup_Fix158");
            try
            {
                wallGo.transform.position = new Vector3(0.25f, 0f, 0f);
                wallGo.AddComponent<BoxCollider2D>().size = new Vector2(0.2f, 6f);
                Physics2D.SyncTransforms();

                var pickupElev = pickupGo.AddComponent<WorldObjectElevation>();
                pickupElev.SetElevationAuthoritative(0, ElevationBand.Upper);
                pickupElev.ApplyDropToReceptorAuthoritative(0, ElevationBand.Base, Vector2.zero, "BreakableSite_WallTest");

                Assert.That(pickupElev.EffectiveBand, Is.EqualTo(ElevationBand.Base));
                Assert.That(pickupGo.transform.position.x, Is.LessThan(0.15f),
                    "WorldObjectElevation drop must resolve landing on the same side of the wall.");
                Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(pickupGo.transform.position, 0, ElevationBand.Base), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(pickupGo);
                Object.DestroyImmediate(wallGo);
                Physics2D.SyncTransforms();
            }
        }
    }
}
#endif

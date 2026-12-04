#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    /// <summary>
    /// EditMode tests verifying Stage 3 (TASK-358) Fog of War optimization:
    /// - Zero per-frame sampling cost on single-cota scenes with no consumer, plus lazy sync on read.
    /// - Stationary dirty-gating skips redundant evaluations while immediately reacting to cota changes.
    /// - Radial ray-marching with <= 32 casts blocks cells behind same-cota walls and ignores other cotas.
    /// </summary>
    public sealed class ElevationStage3FogOptimizationTests
    {
        private static readonly BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [TearDown]
        public void TearDown()
        {
            SmokeZoneRegistry.Clear();
            Physics2D.SyncTransforms();
        }

        [Test]
        public void TASK358_SingleCotaSceneWithoutConsumer_RunsZeroPerFrameFogEvaluations_AndFlushesLazilyOnRead()
        {
            Assert.That(DynamicOcclusionSector.Active.Count, Is.EqualTo(0));
            Assert.That(NetworkBreakableFloor.Active.Count, Is.EqualTo(0));
            Assert.That(NetworkDeployableConnection.Active.Count, Is.EqualTo(0));

            var visGo = new GameObject("VisSys_NoConsumer");
            try
            {
                EntityVisibilitySystem visSys = visGo.AddComponent<EntityVisibilitySystem>();
                var viewer = new StubFogViewer(Vector2.zero, 0, ElevationBand.Base, nearRadius: 6f, 1 << 6);
                visSys.RegisterLocalViewer(viewer);

                Assert.That(visSys.IsFogOfWarTrackingActive, Is.False);

                MethodInfo lateUpdate = typeof(EntityVisibilitySystem).GetMethod("LateUpdate", NonPublicInstance);
                Assert.That(lateUpdate, Is.Not.Null);

                for (int i = 0; i < 10; i++)
                {
                    lateUpdate.Invoke(visSys, null);
                }

                Assert.That(visSys.FogMemoryEvaluationCountForTests, Is.EqualTo(0),
                    "Single-cota scenes without FoW consumers must perform zero per-frame Fog of War evaluations.");
                Assert.That(visSys.LastFogRayCastCountForTests, Is.EqualTo(0));

                // First read lazily flushes the current view without throwing or losing data.
                ElevationFogOfWarMemory memory = visSys.FogOfWarMemory;
                Assert.That(visSys.IsFogOfWarTrackingActive, Is.True);
                Assert.That(visSys.FogMemoryEvaluationCountForTests, Is.EqualTo(1));
                Assert.That(memory.ExploredCellCount, Is.GreaterThan(0));
                Assert.That(memory.VisibleCellCount, Is.EqualTo(memory.ExploredCellCount));
                Assert.That(visSys.LastFogRayCastCountForTests, Is.LessThanOrEqualTo(32));
            }
            finally
            {
                Object.DestroyImmediate(visGo);
            }
        }

        [Test]
        public void TASK358_StationaryViewerWithActiveTracking_SkipsRedundantEvaluations_AndReevaluatesImmediatelyOnBandChange()
        {
            var visGo = new GameObject("VisSys_StationaryThrottle");
            try
            {
                EntityVisibilitySystem visSys = visGo.AddComponent<EntityVisibilitySystem>();
                var viewer = new StubFogViewer(Vector2.zero, 0, ElevationBand.Base, nearRadius: 8f, 1 << 6);
                visSys.RegisterLocalViewer(viewer);
                visSys.SetFogOfWarTrackingEnabled(true);

                MethodInfo lateUpdate = typeof(EntityVisibilitySystem).GetMethod("LateUpdate", NonPublicInstance);
                Assert.That(lateUpdate, Is.Not.Null);

                lateUpdate.Invoke(visSys, null);
                Assert.That(visSys.FogMemoryEvaluationCountForTests, Is.EqualTo(1));
                Assert.That(visSys.LastFogRayCastCountForTests, Is.InRange(12, 32));

                for (int i = 0; i < 20; i++)
                {
                    lateUpdate.Invoke(visSys, null);
                }

                Assert.That(visSys.FogMemoryEvaluationCountForTests, Is.EqualTo(1),
                    "Stationary viewer with unchanged dynamic entity counts must not re-run ray-marching.");

                // Moving to Upper cota forces an immediate re-evaluation and preserves Base history as Explored.
                viewer.Band = ElevationBand.Upper;
                lateUpdate.Invoke(visSys, null);

                Assert.That(visSys.FogMemoryEvaluationCountForTests, Is.EqualTo(2));
                Assert.That(visSys.FogOfWarMemory.GetCellState(0, ElevationBand.Upper, 0, 0),
                    Is.EqualTo(FogOfWarCellState.Visible));
                Assert.That(visSys.FogOfWarMemory.GetCellState(0, ElevationBand.Base, 0, 0),
                    Is.EqualTo(FogOfWarCellState.Explored));
            }
            finally
            {
                Object.DestroyImmediate(visGo);
            }
        }

        [Test]
        public void TASK358_RadialRayMarching_BlocksCellsBehindSameCotaWall_AndIgnoresOtherCotaWall()
        {
            var visGo = new GameObject("VisSys_OcclusionRayMarch");
            var wallGo = new GameObject("Wall_OcclusionRayMarch") { layer = 6 };
            try
            {
                wallGo.transform.position = new Vector3(2f, 0f, 0f);
                var wallCollider = wallGo.AddComponent<BoxCollider2D>();
                wallCollider.size = new Vector2(0.5f, 12f);
                Physics2D.SyncTransforms();

                EntityVisibilitySystem visSys = visGo.AddComponent<EntityVisibilitySystem>();
                var viewer = new StubFogViewer(Vector2.zero, 0, ElevationBand.Base, nearRadius: 5f, 1 << 6);
                visSys.RegisterLocalViewer(viewer);
                visSys.SetFogOfWarTrackingEnabled(true);

                MethodInfo lateUpdate = typeof(EntityVisibilitySystem).GetMethod("LateUpdate", NonPublicInstance);
                lateUpdate.Invoke(visSys, null);

                Assert.That(visSys.FogOfWarMemory.GetCellState(0, ElevationBand.Base, 1, 0),
                    Is.EqualTo(FogOfWarCellState.Visible),
                    "Cell in front of same-cota wall must be Visible.");
                Assert.That(visSys.FogOfWarMemory.GetCellState(0, ElevationBand.Base, 4, 0),
                    Is.EqualTo(FogOfWarCellState.Unknown),
                    "Cell strictly behind same-cota wall must remain Unknown.");

                // Re-tag wall to Upper band: Base viewer now sees past it.
                var surface = wallGo.AddComponent<ElevationSurfaceCollider>();
                surface.Configure(0, ElevationBand.Upper);
                visSys.SetFogOfWarTrackingEnabled(false);
                visSys.SetFogOfWarTrackingEnabled(true);
                lateUpdate.Invoke(visSys, null);

                Assert.That(visSys.FogOfWarMemory.GetCellState(0, ElevationBand.Base, 4, 0),
                    Is.EqualTo(FogOfWarCellState.Visible),
                    "Wall belonging exclusively to Upper cota must not block Base Fog of War rays.");
            }
            finally
            {
                Object.DestroyImmediate(wallGo);
                Object.DestroyImmediate(visGo);
                Physics2D.SyncTransforms();
            }
        }

        private sealed class StubFogViewer : IVisionViewer
        {
            private readonly RaycastHit2D[] _hits = new RaycastHit2D[8];
            private readonly LayerMask _obstacleLayer;
            private readonly float _nearRadius;

            public Vector2 Origin { get; set; }
            public byte Floor { get; set; }
            public ElevationBand Band { get; set; }

            public StubFogViewer(Vector2 origin, byte floor, ElevationBand band, float nearRadius, LayerMask obstacleLayer)
            {
                Origin = origin;
                Floor = floor;
                Band = band;
                _nearRadius = nearRadius;
                _obstacleLayer = obstacleLayer;
            }

            public bool TryBuildQuery(out VisionQuery query)
            {
                query = new VisionQuery(
                    Origin,
                    Vector2.right,
                    _nearRadius,
                    0.5f,
                    _obstacleLayer,
                    _hits,
                    null,
                    VisibilityFadeTimings.Instant,
                    1f,
                    0f,
                    Floor,
                    Band,
                    (float)Band);
                return true;
            }
        }
    }
}
#endif

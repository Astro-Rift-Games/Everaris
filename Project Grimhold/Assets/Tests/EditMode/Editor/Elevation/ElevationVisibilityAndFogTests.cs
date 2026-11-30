using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    public sealed class ElevationVisibilityAndFogTests
    {
        private ElevationConfig _config;

        [SetUp]
        public void SetUp()
        {
            _config = ElevationConfig.CreateRuntimeDefaults();
        }

        [TearDown]
        public void TearDown()
        {
            if (_config != null) Object.DestroyImmediate(_config);
        }

        [Test]
        public void CrossCotaLOS_BlockedWithoutAperture_AllowedBidirectionallyThroughOpenAperture()
        {
            var upperViewer = new SpatialIdentity(0, new Vector2(0f, 0f), ElevationBand.Upper, 1f);
            var baseTarget = new SpatialIdentity(0, new Vector2(4f, 0f), ElevationBand.Base, 0f);

            // Solid floor blocks cross-cota sight without an aperture.
            Assert.That(ElevationVisionRules.HasCrossCotaSightPath(in upperViewer, in baseTarget, System.Array.Empty<ElevationVisionAperture>()), Is.False);

            // Open aperture crossing the sight segment permits bidirectional partial vision.
            var apertures = new[]
            {
                new ElevationVisionAperture(0, ElevationBand.Upper, ElevationBand.Base, new Vector2(2f, 0f), new Vector2(0.75f, 0.75f))
            };
            Assert.That(ElevationVisionRules.HasCrossCotaSightPath(in upperViewer, in baseTarget, apertures), Is.True);
            Assert.That(ElevationVisionRules.HasCrossCotaSightPath(in baseTarget, in upperViewer, apertures), Is.True);
        }

        [Test]
        public void CA02_DynamicOcclusion_HidesIn015sRestoresIn025s_AndIsIndependentPerViewer()
        {
            Vector2 sectorCenter = new Vector2(0f, 0f);
            Vector2 halfExtents = new Vector2(3f, 3f);

            // Player A underneath sector (Base), Player B outside/above sector (Upper).
            Assert.That(DynamicOcclusionRules.ShouldHideSector(0, ElevationBand.Base, new Vector2(1f, 1f), 0, ElevationBand.Upper, sectorCenter, halfExtents), Is.True);
            Assert.That(DynamicOcclusionRules.ShouldHideSector(0, ElevationBand.Upper, new Vector2(1f, 1f), 0, ElevationBand.Upper, sectorCenter, halfExtents), Is.False);
            Assert.That(DynamicOcclusionRules.ShouldHideSector(0, ElevationBand.Base, new Vector2(6f, 0f), 0, ElevationBand.Upper, sectorCenter, halfExtents), Is.False);

            // Hide transition completes in 0.15s to 0% opacity; restore completes in 0.25s to 100%.
            float op = DynamicOcclusionRules.StepOpacity(1f, 0f, 0.075f, _config);
            Assert.That(op, Is.EqualTo(0.5f).Within(0.01f));
            op = DynamicOcclusionRules.StepOpacity(op, 0f, 0.075f, _config);
            Assert.That(op, Is.EqualTo(0f).Within(0.001f));

            op = DynamicOcclusionRules.StepOpacity(0f, 1f, 0.125f, _config);
            Assert.That(op, Is.EqualTo(0.5f).Within(0.01f));
            op = DynamicOcclusionRules.StepOpacity(op, 1f, 0.125f, _config);
            Assert.That(op, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void CA03_FogOfWarMemory_IsPerCota_PreservesLastObservedSnapshot_AndResetsPerExpedition()
        {
            var fow = new ElevationFogOfWarMemory();
            fow.BeginExpedition("raid-1");

            fow.BeginVisibilityFrame();
            fow.MarkCellVisible(0, ElevationBand.Base, 3, 4);
            fow.ObserveStatefulStaticObject(objectKey: 101, liveStateToken: 1, isCurrentlyVisible: true);

            // Same XY on Upper cota remains Unknown!
            Assert.That(fow.GetCellState(0, ElevationBand.Base, 3, 4), Is.EqualTo(FogOfWarCellState.Visible));
            Assert.That(fow.GetCellState(0, ElevationBand.Upper, 3, 4), Is.EqualTo(FogOfWarCellState.Unknown));

            // Next frame out of sight: cell becomes Explored, unobserved change to object 101 does NOT update memory.
            fow.BeginVisibilityFrame();
            fow.ObserveStatefulStaticObject(objectKey: 101, liveStateToken: 3, isCurrentlyVisible: false);
            Assert.That(fow.GetCellState(0, ElevationBand.Base, 3, 4), Is.EqualTo(FogOfWarCellState.Explored));
            Assert.That(fow.TryGetObservedObjectState(101, out int remembered), Is.True);
            Assert.That(remembered, Is.EqualTo(1));

            // Dynamic entities are hidden in Explored state; static terrain & stateful objects remain shown as explored/last-observed.
            Assert.That(ElevationFogOfWarMemory.ShouldRenderElement(FogOfWarElementCategory.DynamicEntity, FogOfWarCellState.Explored), Is.False);
            Assert.That(ElevationFogOfWarMemory.ShouldRenderElement(FogOfWarElementCategory.StaticTerrain, FogOfWarCellState.Explored), Is.True);
            Assert.That(ElevationFogOfWarMemory.ShouldRenderElement(FogOfWarElementCategory.StatefulStaticObject, FogOfWarCellState.Explored), Is.True);

            // Starting a new expedition resets all exploration memory and snapshots.
            fow.BeginExpedition("raid-2");
            Assert.That(fow.GetCellState(0, ElevationBand.Base, 3, 4), Is.EqualTo(FogOfWarCellState.Unknown));
            Assert.That(fow.TryGetObservedObjectState(101, out _), Is.False);
        }

        [Test]
        public void EnemyVisionRules_HasLineOfSightOnBand_IgnoresWallsFromOtherElevationBands()
        {
            var wallGo = new GameObject("LowerBandWall");
            try
            {
                wallGo.layer = EnemyVisionRules.WorldCollisionLayer;
                wallGo.transform.position = new Vector3(0f, 0f, 0f);
                var box = wallGo.AddComponent<BoxCollider2D>();
                box.size = new Vector2(1f, 4f);
                var surface = wallGo.AddComponent<ElevationSurfaceCollider>();
                surface.Configure(0, ElevationBand.Base, spansAllBands: false);
                Physics2D.SyncTransforms();

                LayerMask mask = 1 << EnemyVisionRules.WorldCollisionLayer;
                Vector2 from = new Vector2(-3f, 0f);
                Vector2 to = new Vector2(3f, 0f);

                // On Base (same band as wall), LOS is blocked.
                Assert.That(EnemyVisionRules.HasLineOfSightOnBand(0, ElevationBand.Base, from, to, mask), Is.False);
                // On Upper (above the Base wall), LOS ignores the lower-band wall!
                Assert.That(EnemyVisionRules.HasLineOfSightOnBand(0, ElevationBand.Upper, from, to, mask), Is.True);
                // If wall spans all bands, Upper is blocked too.
                surface.Configure(0, ElevationBand.Base, spansAllBands: true);
                Assert.That(EnemyVisionRules.HasLineOfSightOnBand(0, ElevationBand.Upper, from, to, mask), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(wallGo);
            }
        }
    }
}

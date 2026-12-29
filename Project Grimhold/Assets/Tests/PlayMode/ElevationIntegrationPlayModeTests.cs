#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.Tilemaps;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Elevation
{
    /// <summary>
    /// Runtime PlayMode integration tests verifying production wiring of US-94 systems:
    /// - Entity-vs-entity cross-cota collision isolation in Kinematic2DMovementMotor (TASK-352 / CA-01).
    /// - Lazy single-band vs multi-band PathfindingGrid + LayeredNavigationGraph construction and trigger obstacles (TASK-359).
    /// - DynamicOcclusionSector + ElevationFogOfWarMemory + AudioManager listener sync driven by EntityVisibilitySystem (TASK-358 / TASK-360).
    /// - Runner-scoped NoisePerceptionRegistry isolation and cleanup on Raid closure (TASK-359 / CA-11).
    /// </summary>
    public sealed class ElevationIntegrationPlayModeTests
    {
        private const string MinimalScenePath = "Assets/Settings/Scenes/URP2DSceneTemplate.unity";
        private readonly List<Object> _created = new();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null) Object.Destroy(_created[i]);
            }
            _created.Clear();
            SmokeZoneRegistry.Clear();
            ElevationColliderRegistry.Active.Clear();
            LayeredNavigationGraph.Active = null;
            Physics2D.SyncTransforms();
            yield return null;

            // A Single load leaves this scene, with its global light, as the only one. Give the next fixtures an empty scene.
            Scene minimalScene = SceneManager.GetSceneByPath(MinimalScenePath);
            if (minimalScene.IsValid() && minimalScene.isLoaded)
            {
                SceneManager.SetActiveScene(SceneManager.CreateScene("ElevationIntegrationRestored"));
                yield return SceneManager.UnloadSceneAsync(minimalScene);
            }
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        private T Track<T>(T obj) where T : Object
        {
            _created.Add(obj);
            return obj;
        }

        [UnityTest]
        public IEnumerator KinematicMotor_IsolatesEntityVsEntityCollisionsAcrossCotasAndDuringFalling()
        {
            int charLayer = LayerMask.NameToLayer("Character");
            if (charLayer < 0) charLayer = 0;

            var runnerGo = Track(new GameObject("Runner"));
            var registry = runnerGo.AddComponent<EntityRegistry>();

            // Mover on Upper (Z+1)
            var moverGo = Track(new GameObject("Mover"));
            moverGo.layer = charLayer;
            moverGo.transform.position = Vector3.zero;
            var moverRb = moverGo.AddComponent<Rigidbody2D>();
            moverRb.bodyType = RigidbodyType2D.Kinematic;
            var moverCol = moverGo.AddComponent<CircleCollider2D>();
            moverCol.radius = 0.4f;
            var moverMotor = moverGo.AddComponent<Kinematic2DMovementMotor>();
            SetPrivateField(moverMotor, "_collisionMask", (LayerMask)(1 << charLayer));

            // Blocker entity ahead at (1.0, 0)
            var blockerGo = Track(new GameObject("Blocker"));
            blockerGo.layer = charLayer;
            blockerGo.transform.position = new Vector3(1.0f, 0f, 0f);
            var blockerRb = blockerGo.AddComponent<Rigidbody2D>();
            blockerRb.bodyType = RigidbodyType2D.Kinematic;
            var blockerCol = blockerGo.AddComponent<CircleCollider2D>();
            blockerCol.radius = 0.4f;

            var moverElev = new StubElevationProvider(0, ElevationBand.Upper, VerticalMovementState.Grounded, moverGo.transform);
            var blockerElev = new StubElevationProvider(0, ElevationBand.Base, VerticalMovementState.Grounded, blockerGo.transform);
            var blockerId = new EntityId(200);
            registry.TryRegister(blockerId, new DummyDamageable(blockerId), new Collider2D[] { blockerCol });
            registry.RegisterElevationProvider(blockerId, blockerElev);
            moverMotor.ConfigureElevationContext(moverElev, ElevationColliderRegistry.Active, null, registry);

            yield return new WaitForFixedUpdate();
            Physics2D.SyncTransforms();

            // 1. Different cotas (Upper vs Base): mover passes completely unobstructed across (1, 0).
            Vector2 appliedDifferentBand = moverMotor.Move(new Vector2(2.0f, 0f));
            Assert.That(appliedDifferentBand.x, Is.EqualTo(2.0f).Within(0.05f), "Entities on different cotas must never collide (CA-01).");

            // 2. Same cota (Upper vs Upper): mover is stopped by blocker before reaching X=1.
            moverGo.transform.position = Vector3.zero;
            moverRb.position = Vector2.zero;
            blockerElev.Band = ElevationBand.Upper;
            Physics2D.SyncTransforms();

            Vector2 appliedSameBand = moverMotor.Move(new Vector2(2.0f, 0f));
            Assert.That(appliedSameBand.x, Is.LessThan(0.5f), "Entities on the same cota must still collide.");

            // 3. Blocker Falling: mover passes freely without physical blocking (Doc 24 §11).
            moverGo.transform.position = Vector3.zero;
            moverRb.position = Vector2.zero;
            blockerElev.State = VerticalMovementState.Falling;
            Physics2D.SyncTransforms();

            Vector2 appliedWhileFalling = moverMotor.Move(new Vector2(2.0f, 0f));
            Assert.That(appliedWhileFalling.x, Is.EqualTo(2.0f).Within(0.05f), "Falling entities must not physically block other entities.");
        }

        [UnityTest]
        public IEnumerator PathfindingGrid_SingleCotaUsesOneBandAndRespectsTriggers_MultiCotaBuildsLayeredGraph()
        {
            int obstacleLayer = LayerMask.NameToLayer("WorldCollision");
            if (obstacleLayer < 0) obstacleLayer = 6;

            // Create a small tilemap so PathfindingGrid has scene bounds.
            var gridGo = Track(new GameObject("TileGrid"));
            gridGo.AddComponent<Grid>();
            var tilemapGo = Track(new GameObject("FloorTilemap"));
            tilemapGo.transform.SetParent(gridGo.transform, false);
            var tilemap = tilemapGo.AddComponent<Tilemap>();
            tilemapGo.AddComponent<TilemapRenderer>();
            var tile = Track(ScriptableObject.CreateInstance<Tile>());
            for (int y = -3; y <= 3; y++)
            {
                for (int x = -3; x <= 3; x++)
                {
                    tilemap.SetTile(new Vector3Int(x, y, 0), tile);
                }
            }

            // Trigger obstacle on obstacleLayer at (0, 0).
            var triggerWallGo = Track(new GameObject("TriggerObstacle"));
            triggerWallGo.layer = obstacleLayer;
            triggerWallGo.transform.position = Vector3.zero;
            var triggerCol = triggerWallGo.AddComponent<BoxCollider2D>();
            triggerCol.size = new Vector2(0.8f, 0.8f);
            triggerCol.isTrigger = true;

            var pfConfig = Track(ScriptableObject.CreateInstance<PathfindingGridConfig>());
            SetPrivateField(pfConfig, "_nodeSize", 1.0f);
            SetPrivateField(pfConfig, "_agentRadius", 0.3f);
            SetPrivateField(pfConfig, "_obstacleLayer", (LayerMask)(1 << obstacleLayer));

            var pfGo = Track(new GameObject("PathfindingGrid"));
            var pfGrid = pfGo.AddComponent<PathfindingGrid>();
            SetPrivateField(pfGrid, "_config", pfConfig);

            yield return new WaitForFixedUpdate();
            Physics2D.SyncTransforms();

            // 1. Single-cota map: builds 1 band only (no 3x allocation) and preserves trigger obstacle blocking.
            bool prevQueriesHitTriggers = Physics2D.queriesHitTriggers;
            Physics2D.queriesHitTriggers = true;
            try
            {
                pfGrid.Build();
                Assert.That(pfGrid.IsBuilt, Is.True);
                Assert.That(pfGrid.IsMultiBand, Is.False, "Single-cota map must not allocate 3 bands.");
                Assert.That(pfGrid.LayeredGraph, Is.Null, "Single-cota map should not build LayeredNavigationGraph.");
                Assert.That(pfGrid.IsWalkableWorldPosition(Vector2.zero, ElevationBand.Base), Is.False, "Trigger obstacle must remain non-walkable when queriesHitTriggers is true.");
            }
            finally
            {
                Physics2D.queriesHitTriggers = prevQueriesHitTriggers;
            }

            // 2. Add a StructuralStairZone (Base -> Upper) and rebuild: now multi-band + LayeredGraph with stair link!
            var stairGo = Track(new GameObject("StairBaseToUpper"));
            var stair = stairGo.AddComponent<StructuralStairZone>();
            stair.Configure(0, ElevationBand.Base, ElevationBand.Upper, new Vector2(-2f, -2f), new Vector2(-2f, 2f), 1f);

            pfGrid.Build();
            Assert.That(pfGrid.IsMultiBand, Is.True);
            Assert.That(pfGrid.LayeredGraph, Is.Not.Null);

            var solver = new LayeredAStarSolver();
            Assert.That(pfGrid.LayeredGraph.TryWorldToCell(new Vector2(-2f, -2f), out int sx, out int sy), Is.True);
            Assert.That(pfGrid.LayeredGraph.TryWorldToCell(new Vector2(2f, 2f), out int gx, out int gy), Is.True);

            var start = new LayeredNodeCoord(0, ElevationBand.Base, sx, sy);
            var goal = new LayeredNodeCoord(0, ElevationBand.Upper, gx, gy);
            var path = new List<LayeredNodeCoord>();
            bool found = solver.TryFindPath(pfGrid.LayeredGraph, in start, in goal, EnemyVerticalCapabilities.TerrestrialStandard, path);
            Assert.That(found, Is.True, "Terrestrial enemy must find multi-cota path through StructuralStairZone in production LayeredNavigationGraph.");
            Assert.That(path[path.Count - 1].Band, Is.EqualTo(ElevationBand.Upper));
        }

        [UnityTest]
        public IEnumerator VisibilitySystem_DrivesDynamicOcclusion_FogMemory_AndAudioListenerSync()
        {
            var visGo = Track(new GameObject("VisibilitySystem"));
            var visSys = visGo.AddComponent<EntityVisibilitySystem>();

            var audioGo = Track(new GameObject("AudioManagerTest"));
            var audioMgr = audioGo.AddComponent<AudioManager>();
            var config = Track(ElevationConfig.CreateRuntimeDefaults());
            audioMgr.SetElevationConfig(config);

            // Upper roof sector covering (-3..3, -3..3)
            var roofGo = Track(new GameObject("UpperRoof"));
            roofGo.transform.position = Vector3.zero;
            var sr = roofGo.AddComponent<SpriteRenderer>();
            sr.color = Color.white;
            var sector = roofGo.AddComponent<DynamicOcclusionSector>();
            sector.Configure(0, ElevationBand.Upper, new Vector2(3f, 3f), new Renderer[] { sr }, config);

            // Local viewer starts on Base (Z0) underneath Upper roof.
            var viewer = new StubVisionViewer(Vector2.zero, 0, ElevationBand.Base);
            visSys.RegisterLocalViewer(viewer);

            // Wait past the 0.15s hide duration so opacity reaches 0.
            float elapsed = 0f;
            while (elapsed < 0.25f)
            {
                elapsed += Time.deltaTime;
                yield return null;
            }

            Assert.That(sector.CurrentOpacity, Is.LessThan(0.05f), "EntityVisibilitySystem must fade DynamicOcclusionSector to 0 in 0.15s without sandbox controller.");
            Assert.That(visSys.FogOfWarMemory.ExploredCellCount, Is.GreaterThan(0), "EntityVisibilitySystem must update ElevationFogOfWarMemory.");
            Assert.That(audioMgr.ListenerElevationBand, Is.EqualTo(ElevationBand.Base), "EntityVisibilitySystem must sync AudioManager listener cota.");

            // Verify AudioManager elevation attenuation multipliers (TASK-360).
            Assert.That(audioMgr.ComputeElevationVolumeMultiplier(Vector3.zero, 0, ElevationBand.Base), Is.EqualTo(1.0f).Within(0.001f));
            Assert.That(audioMgr.ComputeElevationVolumeMultiplier(Vector3.zero, 0, ElevationBand.Upper, hasOpenVerticalConnection: true), Is.EqualTo(0.8f).Within(0.001f));
            Assert.That(audioMgr.ComputeElevationVolumeMultiplier(Vector3.zero, 0, ElevationBand.Upper, hasOpenVerticalConnection: false), Is.EqualTo(0.5f).Within(0.001f));

            // Move viewer to Upper (Z+1): audio listener updates and 2-cota solid barrier to Lower attenuates to 0.25.
            viewer.Band = ElevationBand.Upper;
            yield return null;
            Assert.That(audioMgr.ListenerElevationBand, Is.EqualTo(ElevationBand.Upper));
            Assert.That(audioMgr.ComputeElevationVolumeMultiplier(Vector3.zero, 0, ElevationBand.Lower, hasOpenVerticalConnection: false), Is.EqualTo(0.25f).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator EntityRegistry_NoiseRegistry_IsRunnerScopedAndClearedOnRaidClosure()
        {
            var runnerGo = Track(new GameObject("NoiseRunner"));
            var registry = runnerGo.AddComponent<EntityRegistry>();

            registry.NoiseRegistry.EmitNoise(new NoiseEvent(
                0, ElevationBand.Upper, Vector2.zero, 100f, NoiseEventKind.FloorRupture, 10));
            Assert.That(registry.NoiseRegistry.Count, Is.EqualTo(1));

            var listener = new SpatialIdentity(0, new Vector2(2f, 0f), ElevationBand.Base);
            bool heard = registry.NoiseRegistry.TryFindStrongestDetectableNoise(
                in listener, 15, 60, 10f, null, out NoiseEvent detected, out float perceived);
            Assert.That(heard, Is.True);
            Assert.That(detected.Kind, Is.EqualTo(NoiseEventKind.FloorRupture));
            Assert.That(perceived, Is.GreaterThan(10f));

            registry.ClearForRaidClosure();
            Assert.That(registry.NoiseRegistry.Count, Is.EqualTo(0), "NoiseRegistry must clear cleanly on raid closure.");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Fix159_Task360_AudioManager_ResetsListenerElevationViaRealSceneLoadedSubscription()
        {
            Assume.That(AudioManager.Instance, Is.Null, "Expected no pre-existing AudioManager singleton.");
            var audioGo = Track(new GameObject("AudioManagerSceneResetTest"));
            AudioManager manager = audioGo.AddComponent<AudioManager>();
            // Wait one frame so Awake() runs and subscribes to SceneManager.sceneLoaded.
            yield return null;

            Assert.That(AudioManager.Instance, Is.SameAs(manager));
            manager.SetListenerElevationContext(1, ElevationBand.Upper);
            Assert.That(manager.ComputeElevationVolumeMultiplier(Vector3.zero, 0, ElevationBand.Base),
                Is.EqualTo(0.25f).Within(0.001f));

            // 1. Additive scene load must preserve Raid listener elevation context.
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                MinimalScenePath,
                new LoadSceneParameters(LoadSceneMode.Additive));
            Scene additiveScene = SceneManager.GetSceneByPath(MinimalScenePath);
            Assert.That(additiveScene.IsValid() && additiveScene.isLoaded, Is.True);
            Assert.That(manager.ListenerFloorIndex, Is.EqualTo(1));
            Assert.That(manager.ListenerElevationBand, Is.EqualTo(ElevationBand.Upper));

            yield return SceneManager.UnloadSceneAsync(additiveScene);

            // 2. Single scene load must trigger AudioManager's real sceneLoaded handler and reset to Floor 0 / Base.
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                MinimalScenePath,
                new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;

            Assert.That(AudioManager.Instance, Is.SameAs(manager), "AudioManager must persist across Single scene load via DontDestroyOnLoad.");
            Assert.That(manager.ListenerFloorIndex, Is.EqualTo(0));
            Assert.That(manager.ListenerElevationBand, Is.EqualTo(ElevationBand.Base));
            Assert.That(manager.ComputeElevationVolumeMultiplier(Vector3.zero, 0, ElevationBand.Base),
                Is.EqualTo(1.0f).Within(0.001f));

            // 3. Real Unity Destroy of EntityVisibilitySystem invokes OnDestroy() and resets listener elevation.
            var visGo = new GameObject("VisibilityTeardownTest");
            visGo.AddComponent<EntityVisibilitySystem>();
            yield return null;
            manager.SetListenerElevationContext(1, ElevationBand.Lower);
            Object.Destroy(visGo);
            yield return null;
            Assert.That(manager.ListenerFloorIndex, Is.EqualTo(0));
            Assert.That(manager.ListenerElevationBand, Is.EqualTo(ElevationBand.Base));
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            var field = target.GetType().GetField(fieldName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Field '{fieldName}' not found on {target.GetType().Name}.");
            field.SetValue(target, value);
        }

        private sealed class StubElevationProvider : IElevationProvider
        {
            private readonly Transform _transform;
            public byte FloorIndex { get; set; }
            public ElevationBand Band { get; set; }
            public ElevationBand CurrentBand => Band;
            public float LogicalHeight => (float)Band;
            public ElevationBand EffectiveBand => Band;
            public VerticalMovementState State { get; set; }
            public VerticalMovementState VerticalState => State;
            public SpatialIdentity SpatialIdentity => new SpatialIdentity(FloorIndex, _transform.position, Band, LogicalHeight);
            public bool IsAerialFlying => false;

            public StubElevationProvider(byte floor, ElevationBand band, VerticalMovementState state, Transform transform)
            {
                FloorIndex = floor;
                Band = band;
                State = state;
                _transform = transform;
            }
        }

        private sealed class DummyDamageable : IDamageable
        {
            public EntityId Id { get; }
            public float Health => 100f;
            public float MaxHealth => 100f;
            public bool IsAlive => true;
            public bool CanReceiveDamage => true;
            public DummyDamageable(EntityId id) => Id = id;
            public DamageResult ApplyDamage(in DamageRequest request) =>
                new DamageResult(Id, true, request.Amount, request.Amount, false, DamageFailureReason.None);
        }

        private sealed class StubVisionViewer : IVisionViewer
        {
            private readonly RaycastHit2D[] _hits = new RaycastHit2D[8];
            public Vector2 Origin { get; set; }
            public byte Floor { get; set; }
            public ElevationBand Band { get; set; }

            public StubVisionViewer(Vector2 origin, byte floor, ElevationBand band)
            {
                Origin = origin;
                Floor = floor;
                Band = band;
            }

            public bool TryBuildQuery(out VisionQuery query)
            {
                query = new VisionQuery(
                    Origin,
                    Vector2.down,
                    3f,
                    0.5f,
                    0,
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

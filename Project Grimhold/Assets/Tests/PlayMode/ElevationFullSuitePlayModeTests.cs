#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Elevation
{
    /// <summary>
    /// PlayMode integration suite completing end-to-end runtime verification across US-94 tasks:
    /// - TASK-353: Live NetworkPlayer + StructuralStairZone traversal, vertical state transitions & action blocking.
    /// - TASK-354: Live PlayerCharacter TrueDamage fall application, receptor landing & DropEdgeZone geometry.
    /// - TASK-355: Live NetworkBreakableFloor wear -> warning -> irreversible rupture, player fall & pickup drop.
    /// - TASK-356: Live NetworkDeployableConnection upper-only gate, cancel 0-consume, full install & occupancy.
    /// - TASK-357: Cross-cota projectile plane crossing & aperture check, plus SmokeZone cota isolation.
    /// - TASK-359: Post-fall fallback anchor resolution & open-stair noise barrier reduction.
    /// </summary>
    public sealed class ElevationFullSuitePlayModeTests
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string BreakableFloorPrefabPath = "Assets/Prefabs/Elevation/BreakableFloor.prefab";

        private readonly List<Object> _created = new();
        private NetworkRunner _runner;
        private EntityRegistry _registry;
        private ElevationTestSimulationDriver _driver;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null)
            {
                if (_runner.IsRunning)
                {
                    _runner.Shutdown();
                    while (_runner.IsRunning)
                    {
                        yield return null;
                    }
                }

                Object.DestroyImmediate(_runner.gameObject);
                _runner = null;
                _registry = null;
                _driver = null;
            }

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

        private IEnumerator StartSingleRunner()
        {
            var runnerObject = new GameObject("ElevationPlayModeRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            _registry = runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<ElevationTestSimulationDriver>();
            var sceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>();
            var objectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>();

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"elev-suite-{Guid.NewGuid():N}",
                SceneManager = sceneManager,
                ObjectProvider = objectProvider
            });
            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.IsFaulted, Is.False, startTask.Exception?.ToString());
            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());
        }

        private NetworkObject LoadNetworkPrefab(string assetPath)
        {
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            Assert.That(guid, Is.Not.Empty, $"Missing prefab GUID for {assetPath}");
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(prefabId.IsValid, Is.True, $"{assetPath} must be registered in Fusion PrefabTable");
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, $"Failed to load prefab {assetPath}");
            return prefab;
        }

        private IEnumerator RunOnSimulationTick(Action<NetworkRunner> action)
        {
            _driver.PendingAction = action;
            int guardFrames = 240;
            while (_driver.PendingAction != null && guardFrames-- > 0)
            {
                yield return null;
            }

            Assert.That(_driver.PendingAction, Is.Null, "Simulation tick driver did not execute pending action.");
        }

        private static IEnumerator WaitUntilOrTimeout(Func<bool> predicate, float timeoutSeconds, string failureMessage)
        {
            float elapsed = 0f;
            while (!predicate() && elapsed < timeoutSeconds)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }

        private static void TeleportPlayer(PlayerCharacter player, Vector2 pos)
        {
            player.transform.position = new Vector3(pos.x, pos.y, player.transform.position.z);
            if (player.TryGetComponent(out Rigidbody2D rb))
            {
                rb.position = pos;
            }
            Physics2D.SyncTransforms();
        }

        [UnityTest]
        public IEnumerator Task353_StructuralStairTraversal_AndVerticalActionBlocking()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);

            var stairGo = Track(new GameObject("StairPlayMode"));
            var stair = stairGo.AddComponent<StructuralStairZone>();
            stair.Configure(0, ElevationBand.Base, ElevationBand.Upper, new Vector2(0f, 0f), new Vector2(0f, 4f), 1.5f);

            NetworkObject playerObj = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity);
            var player = playerObj.GetComponent<PlayerCharacter>();
            var elev = playerObj.GetComponent<EntityElevationNetworkController>();
            Assert.That(player, Is.Not.Null);
            Assert.That(elev, Is.Not.Null);
            yield return null;

            // Walk halfway up the stair: LogicalHeight interpolates cleanly to ~0.5.
            yield return RunOnSimulationTick(_ =>
            {
                TeleportPlayer(player, new Vector2(0f, 2f));
                elev.EvaluateStructuralStairs();
            });
            Assert.That(elev.LogicalHeight, Is.EqualTo(0.5f).Within(0.15f));
            Assert.That(elev.CanPerformOffensiveActions, Is.True, "Combat remains enabled on StructuralStair.");

            // Reach upper anchor: commits Upper band cleanly.
            yield return RunOnSimulationTick(_ =>
            {
                TeleportPlayer(player, new Vector2(0f, 4f));
                elev.EvaluateStructuralStairs();
            });
            Assert.That(elev.CurrentBand, Is.EqualTo(ElevationBand.Upper));
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Grounded));
            Assert.That(elev.CanPerformOffensiveActions, Is.True);
            Assert.That(elev.CanSprint, Is.True);

            // Authoritative fall blocks offensive actions and sprint during Falling, Landing, and restores on Grounded.
            bool fallStarted = false;
            yield return RunOnSimulationTick(_ =>
            {
                fallStarted = elev.TryBeginFallAuthoritative(ElevationBand.Base, Vector2.zero);
            });
            Assert.That(fallStarted, Is.True);
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Falling));
            Assert.That(elev.CanPerformOffensiveActions, Is.False);
            Assert.That(elev.CanSprint, Is.False);

            yield return WaitUntilOrTimeout(
                () => elev.VerticalState == VerticalMovementState.Landing || elev.VerticalState == VerticalMovementState.Grounded,
                2.0f,
                "Falling player never reached Landing state.");
            Assert.That(elev.CurrentBand, Is.EqualTo(ElevationBand.Base));
            if (elev.VerticalState == VerticalMovementState.Landing)
            {
                Assert.That(elev.CanPerformOffensiveActions, Is.False);
                Assert.That(elev.CanSprint, Is.False);
            }

            yield return WaitUntilOrTimeout(
                () => elev.VerticalState == VerticalMovementState.Grounded,
                2.0f,
                "Landing player never recovered to Grounded.");
            Assert.That(elev.CanPerformOffensiveActions, Is.True);
        }

        [UnityTest]
        public IEnumerator Task354_FallDamage_LandingSlow_AndNonBreakableDropEdgeZone()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);

            var receptorGo = Track(new GameObject("BalconyReceptor"));
            receptorGo.transform.position = new Vector3(4f, -2f, 0f);
            var receptor = receptorGo.AddComponent<ElevationReceptorMarker>();

            var edgeGo = Track(new GameObject("BalconyDropEdge"));
            edgeGo.transform.position = new Vector3(4f, 0f, 0f);
            var edgeCol = edgeGo.AddComponent<BoxCollider2D>();
            edgeCol.size = new Vector2(2f, 1f);
            edgeCol.isTrigger = true;
            var edgeZone = edgeGo.AddComponent<ElevationDropEdgeZone>();
            edgeZone.Configure(0, ElevationBand.Upper, ElevationBand.Base, receptor);

            NetworkObject playerObj = _runner.Spawn(playerPrefab, new Vector3(4f, 0f, 0f), Quaternion.identity);
            var player = playerObj.GetComponent<PlayerCharacter>();
            var elev = playerObj.GetComponent<EntityElevationNetworkController>();
            yield return null;

            float hpBefore = player.Health;
            float maxHp = player.MaxHealth;
            Assert.That(edgeZone.HasValidDropSpan, Is.True);
            Assert.That(edgeZone.ContainsPoint(new Vector2(4f, 0f)), Is.True);

            bool fallTriggered = false;
            yield return RunOnSimulationTick(_ =>
            {
                elev.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(player, new Vector2(4f, 0f));
                Vector2 targetPos = edgeZone.ResolveFallTargetPosition(new Vector2(4f, 0f));
                fallTriggered = elev.TryBeginFallAuthoritative(edgeZone.TargetBand, targetPos);
            });
            Assert.That(fallTriggered, Is.True);

            yield return WaitUntilOrTimeout(
                () => elev.CurrentBand == ElevationBand.Base && elev.VerticalState != VerticalMovementState.Falling,
                2.0f,
                "Player falling from ElevationDropEdgeZone never landed on Base.");

            Assert.That(Vector2.Distance(player.transform.position, new Vector2(4f, -2f)), Is.LessThan(0.25f));
            float expectedDamage = FallDamageRules.ComputeFallDamage(maxHp, 1f, null);
            Assert.That(player.Health, Is.EqualTo(hpBefore - expectedDamage).Within(0.05f),
                "1-cota fall must apply unmitigated TrueDamage directly to spawned PlayerCharacter.");
            Assert.That(_registry.NoiseRegistry.Count, Is.GreaterThan(0),
                "Heavy fall landing must emit gameplay noise on the runner registry.");
        }

        [UnityTest]
        public IEnumerator Task355_BreakableFloorWear_RuptureDrop_AndPickupDropToReceptor()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);

            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity);
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();
            Assert.That(bf, Is.Not.Null);

            NetworkObject playerObj = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity);
            var player = playerObj.GetComponent<PlayerCharacter>();
            var elev = playerObj.GetComponent<EntityElevationNetworkController>();

            // Also place an elevated static pickup on the breakable footprint so rupture drops both entities & pickups.
            var pickupGo = Track(new GameObject("DroppedPickup"));
            pickupGo.transform.position = Vector3.zero;
            var pickupElev = pickupGo.AddComponent<WorldObjectElevation>();
            pickupElev.SetElevationAuthoritative(0, ElevationBand.Upper);
            var pickupEntityId = new EntityId(90094);
            _registry.RegisterElevationProvider(pickupEntityId, pickupElev);
            yield return null;

            float hpBefore = player.Health;
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Intact));

            // Keep player anchored on Upper inside footprint and apply wear progression: -1, 0, -3, -3 -> Warning.
            yield return RunOnSimulationTick(_ =>
            {
                elev.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(player, Vector2.zero);
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.StepEquivalent);
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.OtherAttackOrProjectile);
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.HeavyAttack);
            });
            Assert.That(bf.CurrentIntegrity, Is.EqualTo(2));
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Intact));

            yield return RunOnSimulationTick(_ =>
            {
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.HeavyAttack);
            });
            Assert.That(bf.CurrentIntegrity, Is.EqualTo(0));
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Warning));

            // Wait for 0.5s warning window to transition irreversibly to Broken inside FixedUpdateNetwork.
            yield return WaitUntilOrTimeout(
                () => bf.FloorState == BreakableFloorState.Broken,
                2.0f,
                "BreakableFloor Warning state never transitioned irreversibly to Broken.");

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(pickupElev.EffectiveBand, Is.EqualTo(ElevationBand.Base),
                "Pickup standing on breaking floor must drop to lower cota upon rupture.");

            yield return WaitUntilOrTimeout(
                () => elev.CurrentBand == ElevationBand.Base && elev.VerticalState != VerticalMovementState.Falling,
                2.0f,
                "Standing player was not dropped and landed on Base upon floor rupture.");
            Assert.That(player.Health, Is.LessThan(hpBefore),
                "Standing player must suffer real fall damage when floor ruptures underneath.");
        }

        [UnityTest]
        public IEnumerator Task356_DeployableConnection_UpperOnly_CancelZeroConsume_InstallAndOccupancy()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);

            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity);
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();
            var conn = floorObj.GetComponent<NetworkDeployableConnection>();
            Assert.That(bf, Is.Not.Null);
            Assert.That(conn, Is.Not.Null);

            NetworkObject objA = _runner.Spawn(playerPrefab, new Vector3(10f, 10f, 0f), Quaternion.identity);
            NetworkObject objB = _runner.Spawn(playerPrefab, new Vector3(12f, 12f, 0f), Quaternion.identity);
            var playerA = objA.GetComponent<PlayerCharacter>();
            var elevA = objA.GetComponent<EntityElevationNetworkController>();
            var playerB = objB.GetComponent<PlayerCharacter>();
            var elevB = objB.GetComponent<EntityElevationNetworkController>();
            yield return null;

            // Break the floor first so the opening is ready for installation.
            yield return RunOnSimulationTick(_ => bf.TryApplyWearAuthoritative(BreakableFloorWearSource.GroundImpactAbility));
            yield return WaitUntilOrTimeout(() => bf.FloorState == BreakableFloorState.Broken, 2.0f,
                "Floor failed to reach Broken before deployable install test.");
            Assert.That(conn.IsOpeningOpen, Is.True);

            // 1. Attempting install from Base (lower cota) is rejected by live NetworkDeployableConnection.
            DeployableInstallRejectReason lowerAttempt = DeployableInstallRejectReason.None;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Base);
                TeleportPlayer(playerA, conn.LowerAnchor);
                SpatialIdentity baseActor = elevA.SpatialIdentity;
                lowerAttempt = conn.TryBeginInstallAuthoritative(
                    playerA.Id, in baseActor, true, false, elevA.VerticalState,
                    ElevationConnectionType.PortableLadder, true, null);
            });
            Assert.That(lowerAttempt, Is.EqualTo(DeployableInstallRejectReason.MustInstallFromUpperCota));

            // 2. Starting install from Upper and cancelling consumes 0 items.
            int consumeCount = 0;
            DeployableInstallRejectReason cancelAttempt = DeployableInstallRejectReason.ActorCannotInstall;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerA, conn.UpperAnchor);
                SpatialIdentity upperActor = elevA.SpatialIdentity;
                cancelAttempt = conn.TryBeginInstallAuthoritative(
                    playerA.Id, in upperActor, true, false, elevA.VerticalState,
                    ElevationConnectionType.PortableLadder, true,
                    (_, _) => { consumeCount++; return true; });
            });
            Assert.That(cancelAttempt, Is.EqualTo(DeployableInstallRejectReason.None));
            Assert.That(conn.IsInstallationInProgress, Is.True);

            yield return RunOnSimulationTick(_ => conn.CancelInstallationAuthoritative(playerA.Id));
            Assert.That(conn.IsInstallationInProgress, Is.False);
            Assert.That(conn.IsInstalled, Is.False);
            Assert.That(consumeCount, Is.EqualTo(0), "Cancelling install must consume zero items.");

            // 3. Completing full 2.0s install channel consumes 1 item atomically and enables occupancy lock.
            DeployableInstallRejectReason installAttempt = DeployableInstallRejectReason.ActorCannotInstall;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerA, conn.UpperAnchor);
                SpatialIdentity upperActor = elevA.SpatialIdentity;
                installAttempt = conn.TryBeginInstallAuthoritative(
                    playerA.Id, in upperActor, true, false, elevA.VerticalState,
                    ElevationConnectionType.PortableLadder, true,
                    (_, _) => { consumeCount++; return true; });
            });
            Assert.That(installAttempt, Is.EqualTo(DeployableInstallRejectReason.None));

            yield return WaitUntilOrTimeout(() => conn.IsInstalled, 3.5f,
                "PortableLadder install channel did not finish within expected duration.");
            Assert.That(conn.InstalledType, Is.EqualTo(ElevationConnectionType.PortableLadder));
            Assert.That(consumeCount, Is.EqualTo(1));

            // 4. Single-entity occupancy: PlayerA climbs, PlayerB is rejected until PlayerA releases.
            bool enterA = false;
            bool enterB = false;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerA, conn.UpperAnchor);
                enterA = conn.TryEnterConnectionAuthoritative(playerA.Id, elevA, true, false);

                elevB.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerB, conn.UpperAnchor);
                enterB = conn.TryEnterConnectionAuthoritative(playerB.Id, elevB, true, false);
            });
            Assert.That(enterA, Is.True);
            Assert.That(conn.IsOccupied, Is.True);
            Assert.That(elevA.VerticalState, Is.EqualTo(VerticalMovementState.Climbing));
            Assert.That(enterB, Is.False, "Occupied connection must reject concurrent second climber.");

            yield return RunOnSimulationTick(_ => conn.ReleaseOccupancyAuthoritative(playerA.Id));
            Assert.That(conn.IsOccupied, Is.False);
        }

        [UnityTest]
        public IEnumerator Task357_SmokeElevationIsolation_ByViewerCota()
        {
            // Smoke on Base (Z0) at (3, 0) radius 2.5m.
            var baseSmoke = new StubSmokeZone(new Vector2(3f, 0f), 2.5f, 0, ElevationBand.Base);
            SmokeZoneRegistry.Register(baseSmoke);

            var hitBuf = new RaycastHit2D[16];

            // Viewer on Base (Z0) looking through (3, 0) IS blinded by Base smoke.
            var baseQuery = new VisionQuery(
                Vector2.zero, Vector2.right, 1f, Mathf.Cos(45f * Mathf.Deg2Rad),
                0, hitBuf, null, VisibilityFadeTimings.Instant,
                distanceMultiplier: 1f, edgeSoftDegrees: 5f,
                viewerFloorIndex: 0, viewerBand: ElevationBand.Base, viewerLogicalHeight: 0f);
            Assert.That(baseQuery.IsPointVisible(new Vector2(6f, 0f), null, requiresCone: true), Is.False);

            // Viewer on Upper (Z+1) looking over (3, 0) is NOT blinded by Base smoke (TASK-357).
            var upperQuery = new VisionQuery(
                Vector2.zero, Vector2.right, 1f, Mathf.Cos(45f * Mathf.Deg2Rad),
                0, hitBuf, null, VisibilityFadeTimings.Instant,
                distanceMultiplier: 1f, edgeSoftDegrees: 5f,
                viewerFloorIndex: 0, viewerBand: ElevationBand.Upper, viewerLogicalHeight: 1f);
            Assert.That(upperQuery.IsPointVisible(new Vector2(6f, 0f), null, requiresCone: true), Is.True);

            yield return null;
        }

        // Shot from (0, 0) at height 0.1 to (8, 0) at height 0.9 crosses the Base/Upper plane (0.5) at X=4.
        private static readonly Vector2 CrossingShotStart = new Vector2(0f, 0f);
        private static readonly Vector2 CrossingShotEnd = new Vector2(8f, 0f);
        private const float CrossingShotStartHeight = 0.1f;
        private const float CrossingShotEndHeight = 0.9f;

        private static bool ProjectileHasApertureAtCrossing(byte floorIndex)
        {
            return NetworkProjectile.HasOpenApertureForCrossing(
                floorIndex, CrossingShotStart, CrossingShotEnd,
                CrossingShotStartHeight, CrossingShotEndHeight,
                ElevationBand.Base, ElevationBand.Upper);
        }

        private IEnumerator SpawnFloorAt(Vector2 position, Action<NetworkBreakableFloor> onSpawned)
        {
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);
            NetworkObject floorObj = _runner.Spawn(floorPrefab, new Vector3(position.x, position.y, 0f), Quaternion.identity);
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();
            Assert.That(bf, Is.Not.Null);
            Assert.That((Vector2)bf.transform.position, Is.EqualTo(position), "Floor must be placed where the scenario expects it.");
            yield return null;
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Intact));
            onSpawned(bf);
        }

        private IEnumerator BreakFloors(params NetworkBreakableFloor[] floors)
        {
            yield return RunOnSimulationTick(_ =>
            {
                for (int i = 0; i < floors.Length; i++)
                {
                    floors[i].TryApplyWearAuthoritative(BreakableFloorWearSource.GroundImpactAbility);
                }
            });

            yield return WaitUntilOrTimeout(
                () =>
                {
                    for (int i = 0; i < floors.Length; i++)
                    {
                        if (floors[i].FloorState != BreakableFloorState.Broken) return false;
                    }

                    return true;
                },
                2.0f,
                "Breakable floors failed to reach Broken.");
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_BrokenFloorCoveringCrossingPoint_AllowsPassage()
        {
            yield return StartSingleRunner();

            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(4f, 0f), f => bf = f);
            yield return BreakFloors(bf);

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(bf.ContainsPoint(new Vector2(4f, 0f)), Is.True);
            Assert.That(bf.ContainsPoint(CrossingShotStart), Is.False, "Scenario requires the shooter to stand outside the hole.");

            bool hasAperture = ProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.True,
                "A Broken floor whose footprint covers the plane-crossing XY (4, 0) must let the projectile through.");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                CrossingShotStartHeight, CrossingShotEndHeight, hasAperture), Is.False);

            Assert.That(ProjectileHasApertureAtCrossing((byte)(bf.FloorIndex + 1)), Is.False,
                "An aperture on another floor index must never admit the projectile.");
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_BrokenFloorsElsewhere_BlockPassage()
        {
            yield return StartSingleRunner();

            NetworkBreakableFloor nearShooter = null;
            NetworkBreakableFloor nearTarget = null;
            NetworkBreakableFloor besideLine = null;
            // Footprints are 2x2: [0,2]x[-1,1] covers the shot start, [6,8]x[-1,1] covers the shot end,
            // [3,5]x[2,4] shares the crossing X but sits off the shot line. None covers (4, 0).
            yield return SpawnFloorAt(new Vector2(1f, 0f), f => nearShooter = f);
            yield return SpawnFloorAt(new Vector2(7f, 0f), f => nearTarget = f);
            yield return SpawnFloorAt(new Vector2(4f, 3f), f => besideLine = f);
            yield return BreakFloors(nearShooter, nearTarget, besideLine);

            Assert.That(nearShooter.ContainsPoint(CrossingShotStart), Is.True);
            Assert.That(nearTarget.ContainsPoint(CrossingShotEnd), Is.True);
            Assert.That(besideLine.ContainsPoint(new Vector2(4f, 0f)), Is.False);

            bool hasAperture = ProjectileHasApertureAtCrossing(nearShooter.FloorIndex);
            Assert.That(hasAperture, Is.False,
                "Open holes behind, beyond or beside the shot line must not let it through solid floor at (4, 0).");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                CrossingShotStartHeight, CrossingShotEndHeight, hasAperture), Is.True);
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_IntactFloorCoveringCrossingPoint_BlocksPassage()
        {
            yield return StartSingleRunner();

            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(4f, 0f), f => bf = f);

            Assert.That(bf.IsOpenAperture, Is.False);
            Assert.That(bf.ContainsPoint(new Vector2(4f, 0f)), Is.True);

            bool hasAperture = ProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.False, "An Intact floor is solid even when it sits exactly at the crossing point.");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                CrossingShotStartHeight, CrossingShotEndHeight, hasAperture), Is.True);
        }

        // Asymmetric shot: (0, 0) at height 0.1 to (8, 0) at height 0.6 crosses the Base/Upper plane (0.5)
        // at t = (0.5 - 0.1) / 0.5 = 0.8, i.e. X = 6.4. The segment midpoint (4, 0) is NOT the crossing.
        private static readonly Vector2 AsymmetricShotEnd = new Vector2(8f, 0f);
        private const float AsymmetricShotStartHeight = 0.1f;
        private const float AsymmetricShotEndHeight = 0.6f;
        private static readonly Vector2 AsymmetricRealCrossing = new Vector2(6.4f, 0f);
        private static readonly Vector2 AsymmetricSegmentMidpoint = new Vector2(4f, 0f);

        private static bool AsymmetricProjectileHasApertureAtCrossing(byte floorIndex)
        {
            return NetworkProjectile.HasOpenApertureForCrossing(
                floorIndex, CrossingShotStart, AsymmetricShotEnd,
                AsymmetricShotStartHeight, AsymmetricShotEndHeight,
                ElevationBand.Base, ElevationBand.Upper);
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_AsymmetricShot_BrokenFloorAtRealCrossingNotMidpoint_AllowsPassage()
        {
            yield return StartSingleRunner();

            Vector2 crossing = NetworkProjectile.ComputeBandCrossingPoint(
                CrossingShotStart, AsymmetricShotEnd, AsymmetricShotStartHeight, AsymmetricShotEndHeight,
                ElevationBand.Base, ElevationBand.Upper);
            Assert.That(crossing.x, Is.EqualTo(AsymmetricRealCrossing.x).Within(0.001f));
            Assert.That(crossing.y, Is.EqualTo(AsymmetricRealCrossing.y).Within(0.001f));

            // Footprint [6,8]x[-1,1] covers the real crossing (6.4, 0) but not the midpoint (4, 0).
            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(7f, 0f), f => bf = f);
            yield return BreakFloors(bf);

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricRealCrossing), Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricSegmentMidpoint), Is.False, "Scenario requires the midpoint to be outside the hole.");

            bool hasAperture = AsymmetricProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.True,
                "The aperture must be tested at the height-derived crossing (6.4, 0), not at the segment midpoint (4, 0).");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                AsymmetricShotStartHeight, AsymmetricShotEndHeight, hasAperture), Is.False);
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_AsymmetricShot_BrokenFloorAtMidpointNotRealCrossing_BlocksPassage()
        {
            yield return StartSingleRunner();

            // Footprint [3,5]x[-1,1] covers the segment midpoint (4, 0) but not the real crossing (6.4, 0).
            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(4f, 0f), f => bf = f);
            yield return BreakFloors(bf);

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricSegmentMidpoint), Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricRealCrossing), Is.False, "Scenario requires the real crossing to be outside the hole.");

            bool hasAperture = AsymmetricProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.False,
                "A hole under the segment midpoint (4, 0) must not admit a shot that crosses the plane at (6.4, 0).");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                AsymmetricShotStartHeight, AsymmetricShotEndHeight, hasAperture), Is.True);
        }

        [UnityTest]
        public IEnumerator Task359_PostFallFallbackPatrol_AndOpenStairNoiseReduction()
        {
            var listener = new SpatialIdentity(0, new Vector2(0f, 0f), ElevationBand.Base);
            var upperRupture = new NoiseEvent(0, ElevationBand.Upper, new Vector2(3f, 0f), 100f, NoiseEventKind.FloorRupture, 5);

            // Solid floor separation => 1 barrier.
            Assert.That(EnemyMovementAIController.CountElevationNoiseBarriers(listener, upperRupture), Is.EqualTo(1));

            // Add open stair nearby => 0 barriers (sound carries through open connection).
            var stairGo = Track(new GameObject("OpenNoiseStair"));
            var stair = stairGo.AddComponent<StructuralStairZone>();
            stair.Configure(0, ElevationBand.Base, ElevationBand.Upper, new Vector2(1f, 0f), new Vector2(1f, 3f), 1f);
            yield return null;

            Assert.That(EnemyMovementAIController.CountElevationNoiseBarriers(listener, upperRupture), Is.EqualTo(0));

            // Stranded post-fall enemy without return path adopts current Base position as fallback home anchor.
            var solver = new LayeredAStarSolver();
            var emptyGraph = new LayeredNavigationGraph(0, 8, 8, 1f, Vector2.zero);
            var currentBase = new SpatialIdentity(0, new Vector2(2f, 2f), ElevationBand.Base);
            var originalUpper = new SpatialIdentity(0, new Vector2(2f, 2f), ElevationBand.Upper);
            bool relocated = EnemyVerticalPursuitRules.TryResolvePostFallHomeAnchor(
                emptyGraph, solver, EnemyVerticalCapabilities.TerrestrialStandard,
                in currentBase, in originalUpper, out SpatialIdentity resolvedHome);
            Assert.That(relocated, Is.True);
            Assert.That(resolvedHome.EffectiveBand, Is.EqualTo(ElevationBand.Base));
        }

        private sealed class ElevationTestSimulationDriver : SimulationBehaviour
        {
            public Action<NetworkRunner> PendingAction { get; set; }

            public override void FixedUpdateNetwork()
            {
                if (PendingAction == null || Runner == null || !Runner.IsForward)
                {
                    return;
                }

                Action<NetworkRunner> action = PendingAction;
                PendingAction = null;
                action.Invoke(Runner);
            }
        }

        private sealed class StubSmokeZone : ISmokeZone
        {
            public Vector2 Position { get; }
            public float Radius { get; }
            public bool IsActive => true;
            public byte FloorIndex { get; }
            public ElevationBand EffectiveBand { get; }

            public StubSmokeZone(Vector2 position, float radius, byte floor, ElevationBand band)
            {
                Position = position;
                Radius = radius;
                FloorIndex = floor;
                EffectiveBand = band;
            }

            public bool ContainsPoint(Vector2 point) => (point - Position).sqrMagnitude <= Radius * Radius;
            public bool BlocksLine(Vector2 start, Vector2 end, float closeVisionDistance = 1.2f)
                => SmokeZoneRegistry.CircleBlocksLine(Position, Radius, start, end, closeVisionDistance);
        }
    }
}
#endif

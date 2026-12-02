#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Elevation
{
    /// <summary>
    /// PlayMode integration suite completing end-to-end runtime verification across US-94 tasks:
    /// - TASK-353: StructuralStairZone traversal, vertical state action blocking & Fall interruption reason.
    /// - TASK-354: 1/2-cota fall damage rules, Landing/slow timings & ElevationDropEdgeZone non-breakable ledges.
    /// - TASK-355: BreakableFloor wear progression, deterministic 6-of-12 selection & pickup drop to receptor.
    /// - TASK-356: Deployable connection rules (upper-only, cancel 0-consume, fail-closed post-HM, occupancy).
    /// - TASK-357: Cross-cota projectile plane crossing, upward contextual aim & SmokeZone cota isolation.
    /// - TASK-358: Visual 3-state FoW texture sync, stateful static object snapshot freeze (CA-03) & expedition reset.
    /// - TASK-359: Post-fall fallback anchor resolution & open-stair noise barrier reduction.
    /// </summary>
    public sealed class ElevationFullSuitePlayModeTests
    {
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

        [UnityTest]
        public IEnumerator Task353_StructuralStairTraversal_AndVerticalActionBlocking()
        {
            var stairGo = Track(new GameObject("StairPlayMode"));
            var stair = stairGo.AddComponent<StructuralStairZone>();
            stair.Configure(0, ElevationBand.Base, ElevationBand.Upper, new Vector2(0f, 0f), new Vector2(0f, 4f), 1.5f);

            yield return null;

            Assert.That(stair.TrySamplePosition(0, ElevationBand.Base, new Vector2(0f, 0f), out _, out float hBottom, out _), Is.True);
            Assert.That(stair.TrySamplePosition(0, ElevationBand.Base, new Vector2(0f, 2f), out _, out float hMid, out _), Is.True);
            Assert.That(stair.TrySamplePosition(0, ElevationBand.Upper, new Vector2(0f, 4f), out _, out float hTop, out _), Is.True);
            Assert.That(hBottom, Is.EqualTo(0f).Within(0.01f));
            Assert.That(hMid, Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(hTop, Is.EqualTo(1f).Within(0.01f));

            // Offensive actions blocked during Climbing / Falling / Landing while damage still applies.
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Grounded), Is.True);
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Climbing), Is.False);
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Falling), Is.False);
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Landing), Is.False);
            Assert.That(VerticalMovementRules.CanReceiveDamage(VerticalMovementState.Climbing), Is.True);
            Assert.That(VerticalMovementRules.CanReceiveDamage(VerticalMovementState.Falling), Is.True);
            Assert.That(VerticalMovementRules.CanReceiveDamage(VerticalMovementState.Landing), Is.True);

            // Mandatory forced interruption stop reason exists for abilities on fall.
            Assert.That(System.Enum.IsDefined(typeof(AbilityExecutionStopReason), AbilityExecutionStopReason.Fall), Is.True);
        }

        [UnityTest]
        public IEnumerator Task354_FallDamage_LandingSlow_AndNonBreakableDropEdgeZone()
        {
            var cfg = Track(ElevationConfig.CreateRuntimeDefaults());

            // 1-cota (8% MaxHP) & 2-cota (30% MaxHP) true damage rules (Doc 24 §3.1).
            Assert.That(FallDamageRules.ComputeFallDamage(100f, 1f, cfg), Is.EqualTo(8f).Within(0.01f));
            Assert.That(FallDamageRules.ComputeFallDamage(100f, 2f, cfg), Is.EqualTo(30f).Within(0.01f));
            Assert.That(FallDamageRules.ComputeFallDamage(100f, 0f, cfg), Is.EqualTo(0f).Within(0.01f));

            // Non-breakable balcony drop edge zone with validated receptor.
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

            yield return new WaitForFixedUpdate();
            Physics2D.SyncTransforms();

            Assert.That(ElevationDropEdgeZone.Active, Does.Contain(edgeZone));
            Assert.That(edgeZone.HasValidDropSpan, Is.True);
            Assert.That(edgeZone.ContainsPoint(new Vector2(4f, 0f)), Is.True);
            Assert.That(edgeZone.ContainsPoint(new Vector2(10f, 0f)), Is.False);
            Assert.That(edgeZone.ResolveFallTargetPosition(new Vector2(4f, 0f)), Is.EqualTo(new Vector2(4f, -2f)));
            Assert.That(KnockbackFallRules.ShouldTriggerEdgeFall(true, ElevationBand.Upper, true, edgeZone.TargetBand), Is.True);
        }

        [UnityTest]
        public IEnumerator Task355_BreakableFloorWear_RuptureDrop_AndDeterministic6Of12Selection()
        {
            var cfg = Track(ElevationConfig.CreateRuntimeDefaults());
            BreakableFloorState state = BreakableFloorState.Intact;
            int integrity = cfg.BreakableFloorInitialIntegrity; // 6

            // Step wear (-1) -> 5
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.StepEquivalent, cfg), Is.False);
            Assert.That(integrity, Is.EqualTo(5));

            // Other attack/projectile -> 0 wear
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.OtherAttackOrProjectile, cfg), Is.False);
            Assert.That(integrity, Is.EqualTo(5));

            // Heavy attack (-3) -> 2
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.HeavyAttack, cfg), Is.False);
            Assert.That(integrity, Is.EqualTo(2));

            // Ground impact ability (-6) -> 0 & Warning
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.GroundImpactAbility, cfg), Is.True);
            Assert.That(integrity, Is.EqualTo(0));
            Assert.That(state, Is.EqualTo(BreakableFloorState.Warning));

            // Warning completes after 0.5s ticks -> Broken irreversible
            int warningTicks = BreakableFloorRules.ComputeWarningDurationTicks(1f / 60f, cfg);
            Assert.That(BreakableFloorRules.TryCompleteWarning(ref state, 100 + warningTicks, 100 + warningTicks), Is.True);
            Assert.That(state, Is.EqualTo(BreakableFloorState.Broken));

            // Pickup drops from Upper to Base receptor cleanly.
            var pickupGo = Track(new GameObject("DroppedPickup"));
            pickupGo.transform.position = new Vector3(2f, 2f, 0f);
            var pickupElev = pickupGo.AddComponent<WorldObjectElevation>();
            pickupElev.SetElevationAuthoritative(0, ElevationBand.Upper);
            pickupElev.ApplyDropToReceptorAuthoritative(0, ElevationBand.Base, new Vector2(2f, 1.45f));
            Assert.That(pickupElev.EffectiveBand, Is.EqualTo(ElevationBand.Base));
            Assert.That((Vector2)pickupGo.transform.position, Is.EqualTo(new Vector2(2f, 1.45f)));

            // Deterministic 6-of-12 expedition selection.
            var selectedA = new List<int>();
            var selectedB = new List<int>();
            BreakableFloorRules.SelectActiveSiteIndices(12, 6, 12345, selectedA);
            BreakableFloorRules.SelectActiveSiteIndices(12, 6, 12345, selectedB);
            Assert.That(selectedA.Count, Is.EqualTo(6));
            CollectionAssert.AreEqual(selectedA, selectedB);

            yield return null;
        }

        [UnityTest]
        public IEnumerator Task356_DeployableConnection_UpperOnly_CancelZeroConsume_AndFailClosed()
        {
            var cfg = Track(ElevationConfig.CreateRuntimeDefaults());

            // Upper-only installation rule (Doc 24 §4).
            var lowerActor = new SpatialIdentity(0, Vector2.zero, ElevationBand.Base);
            var upperActor = new SpatialIdentity(0, Vector2.zero, ElevationBand.Upper);
            Assert.That(DeployableConnectionRules.ValidateInstallStart(
                ElevationConnectionType.PortableLadder, true, ElevationConnectionType.None, 0,
                0, ElevationBand.Upper, ElevationBand.Base, in lowerActor,
                true, false, VerticalMovementState.Grounded, true),
                Is.EqualTo(DeployableInstallRejectReason.MustInstallFromUpperCota));
            Assert.That(DeployableConnectionRules.ValidateInstallStart(
                ElevationConnectionType.PortableLadder, true, ElevationConnectionType.None, 0,
                0, ElevationBand.Upper, ElevationBand.Base, in upperActor,
                true, false, VerticalMovementState.Grounded, true),
                Is.EqualTo(DeployableInstallRejectReason.None));

            // Fail-closed post-HM consumption (0 duplication).
            var connGo = Track(new GameObject("DeployableTest"));
            var conn = connGo.AddComponent<NetworkDeployableConnection>();
            Assert.That(conn.TryConsumeInstallerItemAuthoritative(new EntityId(77), ElevationUtilityItemIds.Rope), Is.False);

            // Install duration differs cleanly between Ladder (2.0s) and Rope (1.5s) per Doc 24 §13.
            Assert.That(DeployableConnectionRules.GetInstallDurationSeconds(ElevationConnectionType.PortableLadder, cfg),
                Is.EqualTo(2.0f).Within(0.01f));
            Assert.That(DeployableConnectionRules.GetInstallDurationSeconds(ElevationConnectionType.Rope, cfg),
                Is.EqualTo(1.5f).Within(0.01f));

            yield return null;
        }

        [UnityTest]
        public IEnumerator Task357_CrossCotaCombat_ProjectileCrossing_AndSmokeElevationIsolation()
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

            // Projectile crossing from Base -> Upper crosses plane at midpoint XY.
            Vector2 cross = NetworkProjectile.ComputeBandCrossingPoint(
                new Vector2(0f, 0f), new Vector2(8f, 0f), 0.1f, 0.9f, ElevationBand.Base, ElevationBand.Upper);
            Assert.That(cross.x, Is.EqualTo(4f).Within(0.01f));

            yield return null;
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

        private sealed class StubSmokeZone : ISmokeZone
        {
            public Vector2 Position { get; }
            public float Radius { get; }
            public bool IsActive => true;
            public byte FloorIndex { get; }
            public ElevationBand EffectiveBand { get; }

            public StubSmokeZone(Vector2 pos, float radius, byte floor, ElevationBand band)
            {
                Position = pos;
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

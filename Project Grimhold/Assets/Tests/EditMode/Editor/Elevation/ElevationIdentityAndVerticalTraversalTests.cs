using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    public sealed class ElevationIdentityAndVerticalTraversalTests
    {
        private ElevationConfig _config;

        [SetUp]
        public void SetUp()
        {
            _config = ElevationConfig.CreateRuntimeDefaults();
            ElevationColliderRegistry.Active.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            ElevationColliderRegistry.Active.Clear();
            if (_config != null) Object.DestroyImmediate(_config);
        }

        [Test]
        public void ElevationConfig_DefaultValuesMatchDoc24Section13_AndValidateCleanly()
        {
            Assert.That(_config.TryValidate(out string error), Is.True, error);
            Assert.That(_config.PotentialRupturesPerMap, Is.EqualTo(12));
            Assert.That(_config.ActiveRupturesPerMap, Is.EqualTo(6));
            Assert.That(_config.BreakableFloorInitialIntegrity, Is.EqualTo(6));
            Assert.That(_config.StepWearCost, Is.EqualTo(1));
            Assert.That(_config.HeavyAttackWearCost, Is.EqualTo(3));
            Assert.That(_config.GroundImpactAbilityWearCost, Is.EqualTo(6));
            Assert.That(_config.RuptureWarningDurationSeconds, Is.EqualTo(0.5f).Within(0.0001f));
            Assert.That(_config.SectorHideDurationSeconds, Is.EqualTo(0.15f).Within(0.0001f));
            Assert.That(_config.SectorRestoreDurationSeconds, Is.EqualTo(0.25f).Within(0.0001f));
            Assert.That(_config.PortableLadderInstallSeconds, Is.EqualTo(2.0f).Within(0.0001f));
            Assert.That(_config.RopeInstallSeconds, Is.EqualTo(1.5f).Within(0.0001f));
        }

        [Test]
        public void CA01_SameXYDifferentCota_DoNotCollide_WhileSameCotaCollides()
        {
            var upperWall = new ElevationSurfaceInfo(0, ElevationBand.Upper, spansAllBands: false);
            var baseWall = new ElevationSurfaceInfo(0, ElevationBand.Base, spansAllBands: false);
            var fullPillar = new ElevationSurfaceInfo(0, ElevationBand.Base, spansAllBands: true);

            Assert.That(ElevationCollisionRules.ShouldCollideWithSurface(0, ElevationBand.Base, in upperWall), Is.False);
            Assert.That(ElevationCollisionRules.ShouldCollideWithSurface(0, ElevationBand.Base, in baseWall), Is.True);
            Assert.That(ElevationCollisionRules.ShouldCollideWithSurface(0, ElevationBand.Upper, in fullPillar), Is.True);
            Assert.That(ElevationCollisionRules.ShouldCollideWithSurface(1, ElevationBand.Base, in baseWall), Is.False);

            Assert.That(ElevationCollisionRules.ShouldEntitiesCollide(
                0, ElevationBand.Base, VerticalMovementState.Grounded,
                0, ElevationBand.Upper, VerticalMovementState.Grounded), Is.False);

            Assert.That(ElevationCollisionRules.ShouldEntitiesCollide(
                0, ElevationBand.Base, VerticalMovementState.Grounded,
                0, ElevationBand.Base, VerticalMovementState.Grounded), Is.True);

            // Doc 24 §11: Falling entity does not physically block other entities.
            Assert.That(ElevationCollisionRules.ShouldEntitiesCollide(
                0, ElevationBand.Base, VerticalMovementState.Falling,
                0, ElevationBand.Base, VerticalMovementState.Grounded), Is.False);
        }

        [Test]
        public void StructuralStair_InterpolatesLogicalHeightAndCommitsTargetBandInBothDirections()
        {
            Vector2 lower = new Vector2(0f, 0f);
            Vector2 upper = new Vector2(0f, 4f);

            Assert.That(StructuralStairZone.EvaluateAxisProjection(
                lower, upper, 1f, ElevationBand.Base, ElevationBand.Upper, new Vector2(0f, 0f),
                out float pStart, out float hStart, out ElevationBand bStart), Is.True);
            Assert.That(pStart, Is.EqualTo(0f).Within(0.001f));
            Assert.That(hStart, Is.EqualTo(0f).Within(0.001f));
            Assert.That(bStart, Is.EqualTo(ElevationBand.Base));

            Assert.That(StructuralStairZone.EvaluateAxisProjection(
                lower, upper, 1f, ElevationBand.Base, ElevationBand.Upper, new Vector2(0f, 3f),
                out float pUpper, out float hUpper, out ElevationBand bUpper), Is.True);
            Assert.That(pUpper, Is.EqualTo(0.75f).Within(0.001f));
            Assert.That(hUpper, Is.EqualTo(0.75f).Within(0.001f));
            Assert.That(bUpper, Is.EqualTo(ElevationBand.Upper));

            // Structural stair must span exactly 1 cota (2-cota stair rejected).
            Assert.That(StructuralStairZone.EvaluateAxisProjection(
                lower, upper, 1f, ElevationBand.Lower, ElevationBand.Upper, new Vector2(0f, 2f),
                out _, out _, out _), Is.False);
        }

        [Test]
        public void CA08_VerticalStates_BlockActionsInClimbingFallingLanding_AllowDamageAndZeroStaminaClimbReversal()
        {
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Grounded), Is.True);
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Climbing), Is.False);
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Falling), Is.False);
            Assert.That(VerticalMovementRules.CanPerformOffensiveActions(VerticalMovementState.Landing), Is.False);

            // Damage is ALWAYS received in every vertical state.
            Assert.That(VerticalMovementRules.CanReceiveDamage(VerticalMovementState.Grounded), Is.True);
            Assert.That(VerticalMovementRules.CanReceiveDamage(VerticalMovementState.Climbing), Is.True);
            Assert.That(VerticalMovementRules.CanReceiveDamage(VerticalMovementState.Falling), Is.True);
            Assert.That(VerticalMovementRules.CanReceiveDamage(VerticalMovementState.Landing), Is.True);

            // Climbing consumes zero stamina and supports pausing and reversing mid-climb.
            Assert.That(VerticalMovementRules.ResolveClimbStaminaCostPerSecond(), Is.EqualTo(0f));

            bool finishedUp = VerticalMovementRules.StepClimbProgress(
                0.2f, 1, 5f, ElevationConnectionType.PortableLadder, 1, 0.1f, _config,
                out float afterUp, out bool top, out bool bottom);
            Assert.That(finishedUp, Is.False);
            Assert.That(afterUp, Is.GreaterThan(0.2f));
            Assert.That(top || bottom, Is.False);

            VerticalMovementRules.StepClimbProgress(
                afterUp, 0, 5f, ElevationConnectionType.PortableLadder, 1, 0.5f, _config,
                out float afterPause, out _, out _);
            Assert.That(afterPause, Is.EqualTo(afterUp).Within(0.0001f));

            VerticalMovementRules.StepClimbProgress(
                afterPause, -1, 5f, ElevationConnectionType.PortableLadder, 1, 0.1f, _config,
                out float afterReverse, out _, out _);
            Assert.That(afterReverse, Is.LessThan(afterPause));
        }
    }
}

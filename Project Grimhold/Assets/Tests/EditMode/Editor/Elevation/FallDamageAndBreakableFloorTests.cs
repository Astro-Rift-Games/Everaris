using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    public sealed class FallDamageAndBreakableFloorTests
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

        [TestCase(0.5f, 0.04f)]
        [TestCase(1.0f, 0.08f)]
        [TestCase(1.5f, 0.19f)]
        [TestCase(2.0f, 0.30f)]
        public void CA07_FallDamageFraction_MatchesPiecewiseLinearFormula(float cotas, float expectedFraction)
        {
            float actual = FallDamageRules.EvaluateMaxHealthFraction(cotas, _config);
            Assert.That(actual, Is.EqualTo(expectedFraction).Within(0.0001f));
        }

        [TestCase(100f, 1f, 8f)]
        [TestCase(150f, 1f, 12f)]
        [TestCase(250f, 1f, 20f)]
        [TestCase(100f, 2f, 30f)]
        [TestCase(150f, 2f, 45f)]
        [TestCase(250f, 2f, 75f)]
        public void CA07_FallDamageHP_MatchesDoc24Section8Table(float maxHp, float cotas, float expectedDamage)
        {
            float actual = FallDamageRules.ComputeFallDamage(maxHp, cotas, _config);
            Assert.That(actual, Is.EqualTo(expectedDamage).Within(0.0001f));
        }

        [Test]
        public void LandingAndPostSlowRecovery_MatchDoc24Section8TimingsAndSpeeds()
        {
            Assert.That(VerticalMovementRules.ResolveLandingDurationSeconds(1f, _config), Is.EqualTo(0.25f).Within(0.001f));
            Assert.That(VerticalMovementRules.ResolveLandingDurationSeconds(2f, _config), Is.EqualTo(0.70f).Within(0.001f));
            Assert.That(VerticalMovementRules.ResolveLandingSpeedMultiplier(1f, _config), Is.EqualTo(0.60f).Within(0.001f));
            Assert.That(VerticalMovementRules.ResolveLandingSpeedMultiplier(2f, _config), Is.EqualTo(0.30f).Within(0.001f));
            Assert.That(VerticalMovementRules.ResolvePostLandingSlowMultiplier(1f, _config), Is.EqualTo(0.70f).Within(0.001f));
            Assert.That(VerticalMovementRules.ResolvePostLandingSlowMultiplier(2f, _config), Is.EqualTo(0.50f).Within(0.001f));
            Assert.That(VerticalMovementRules.ResolvePostLandingSlowDurationSeconds(1f, _config), Is.EqualTo(0.75f).Within(0.001f));
            Assert.That(VerticalMovementRules.ResolvePostLandingSlowDurationSeconds(2f, _config), Is.EqualTo(1.50f).Within(0.001f));
        }

        [Test]
        public void KnockbackWhileClimbing_Scales50PercentOnLadder_100PercentOnRope()
        {
            // Light sword PE=5 -> 50% on ladder = 2.5 (< 5.0 threshold -> holds), 100% on rope = 5.0 (>= 5.0 -> detaches).
            Assert.That(KnockbackFallRules.ShouldDetachFromClimb(
                VerticalMovementState.Climbing, ElevationConnectionType.PortableLadder, 5.0f, _config, out float ladderPower), Is.False);
            Assert.That(ladderPower, Is.EqualTo(2.5f).Within(0.001f));

            Assert.That(KnockbackFallRules.ShouldDetachFromClimb(
                VerticalMovementState.Climbing, ElevationConnectionType.Rope, 5.0f, _config, out float ropePower), Is.True);
            Assert.That(ropePower, Is.EqualTo(5.0f).Within(0.001f));

            // Heavy weapon PE=10 -> 50% on ladder = 5.0 (>= 5.0 -> detaches both).
            Assert.That(KnockbackFallRules.ShouldDetachFromClimb(
                VerticalMovementState.Climbing, ElevationConnectionType.PortableLadder, 10.0f, _config, out float heavyLadderPower), Is.True);
            Assert.That(heavyLadderPower, Is.EqualTo(5.0f).Within(0.001f));

            // Edge fall requires a valid lower receptor.
            Assert.That(KnockbackFallRules.ShouldTriggerEdgeFall(true, ElevationBand.Upper, true, ElevationBand.Base), Is.True);
            Assert.That(KnockbackFallRules.ShouldTriggerEdgeFall(true, ElevationBand.Upper, false, ElevationBand.Base), Is.False);
        }

        [Test]
        public void CA05_BreakableFloorWearWarningAndIrreversibility_MatchDoc24Section31()
        {
            BreakableFloorState state = BreakableFloorState.Intact;
            int integrity = _config.BreakableFloorInitialIntegrity;

            // Other attacks/projectiles deal 0 wear.
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.OtherAttackOrProjectile, _config), Is.False);
            Assert.That(integrity, Is.EqualTo(6));

            // Step = 1, HeavyAttack = 3 -> remaining 2.
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.StepEquivalent, _config), Is.False);
            Assert.That(integrity, Is.EqualTo(5));
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.HeavyAttack, _config), Is.False);
            Assert.That(integrity, Is.EqualTo(2));

            // Heavy attack = 3 -> reaches 0, enters Warning (0.5s).
            Assert.That(BreakableFloorRules.TryApplyWear(ref state, ref integrity, BreakableFloorWearSource.HeavyAttack, _config), Is.True);
            Assert.That(integrity, Is.EqualTo(0));
            Assert.That(state, Is.EqualTo(BreakableFloorState.Warning));

            int warningTicks = BreakableFloorRules.ComputeWarningDurationTicks(1f / 60f, _config);
            Assert.That(warningTicks, Is.EqualTo(30));

            Assert.That(BreakableFloorRules.TryCompleteWarning(ref state, 29, 30), Is.False);
            Assert.That(BreakableFloorRules.TryCompleteWarning(ref state, 30, 30), Is.True);
            Assert.That(state, Is.EqualTo(BreakableFloorState.Broken));

            // Ground-impact ability breaks a fresh floor in one hit (6 wear).
            BreakableFloorState freshState = BreakableFloorState.Intact;
            int freshIntegrity = 6;
            Assert.That(BreakableFloorRules.TryApplyWear(ref freshState, ref freshIntegrity, BreakableFloorWearSource.GroundImpactAbility, _config), Is.True);
            Assert.That(freshIntegrity, Is.EqualTo(0));
            Assert.That(freshState, Is.EqualTo(BreakableFloorState.Warning));
        }

        [Test]
        public void CA10_SiteSelectionReceptorOccupancyAndPlacementValidation_EnforceRules()
        {
            var selectedA = new List<int>();
            var selectedB = new List<int>();
            BreakableFloorRules.SelectActiveSiteIndices(12, 6, 4242, selectedA);
            BreakableFloorRules.SelectActiveSiteIndices(12, 6, 4242, selectedB);
            Assert.That(selectedA.Count, Is.EqualTo(6));
            Assert.That(selectedA, Is.EqualTo(selectedB));

            // Receptor falling into an extraction zone is rejected (CA-10).
            Assert.That(BreakableFloorRules.ValidateSitePlacement(
                ElevationBand.Upper, ElevationBand.Base,
                receptorWalkable: true, receptorInExtractionZone: true,
                overlapsPlayerSpawn: false, hasSafeExitFromReceptor: true, out _), Is.False);

            // Valid site passes.
            Assert.That(BreakableFloorRules.ValidateSitePlacement(
                ElevationBand.Upper, ElevationBand.Lower,
                receptorWalkable: true, receptorInExtractionZone: false,
                overlapsPlayerSpawn: false, hasSafeExitFromReceptor: true, out _), Is.True);

            // Occupied receptor shifts landing position by minimum valid clearance offset (Doc 24 §11).
            Vector2 center = new Vector2(5f, 5f);
            Vector2 resolved = ReceptorLandingResolver.ResolveMinimumFreePosition(center, new[] { center }, 0.75f);
            Assert.That(Vector2.Distance(center, resolved), Is.GreaterThanOrEqualTo(0.74f));
        }

        [Test]
        public void BreakableFloor_CoLocatedReceptor_DropsStraightDownToSameXY_WhileOffsetReceptorIsHonored()
        {
            Vector2 holeCenter = new Vector2(9f, 7f);
            Vector2 halfExtents = new Vector2(1f, 1f);

            // Stacked-floor superposition: receptor sits directly below holeCenter -> player drops straight down
            // at the same X with a subtle downward Y bias inside the hole footprint (never teleporting away).
            Vector2 actorPos = new Vector2(9.35f, 6.7f);
            Vector2 stackedLanding = NetworkBreakableFloor.ResolveFallLandingPosition(holeCenter, holeCenter, halfExtents, actorPos);
            Assert.That(stackedLanding.x, Is.EqualTo(9.35f).Within(0.001f));
            Assert.That(stackedLanding.y, Is.LessThan(actorPos.y));
            Assert.That(Vector2.Distance(holeCenter, stackedLanding), Is.LessThanOrEqualTo(1.1f));

            // Stepping on outer rim clamps gently inside hole footprint instead of teleporting away.
            Vector2 rimActorPos = new Vector2(10.0f, 8.0f);
            Vector2 rimLanding = NetworkBreakableFloor.ResolveFallLandingPosition(holeCenter, holeCenter, halfExtents, rimActorPos);
            Assert.That(Vector2.Distance(holeCenter, rimLanding), Is.LessThanOrEqualTo(1.0f));

            // Explicitly offset receptor is still respected if a map authors one.
            Vector2 offsetReceptor = new Vector2(2f, -3f);
            Vector2 offsetLanding = NetworkBreakableFloor.ResolveFallLandingPosition(holeCenter, offsetReceptor, halfExtents, actorPos);
            Assert.That(offsetLanding, Is.EqualTo(offsetReceptor));
        }
    }
}

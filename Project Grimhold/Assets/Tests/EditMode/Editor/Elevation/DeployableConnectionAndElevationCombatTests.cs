using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    public sealed class DeployableConnectionAndElevationCombatTests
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
        public void CA06_DeployableInstallValidation_EnforcesUpperOnlySpanLimitsAndConcurrency()
        {
            var upperActor = new SpatialIdentity(0, Vector2.zero, ElevationBand.Upper);
            var lowerActor = new SpatialIdentity(0, Vector2.zero, ElevationBand.Base);

            // Portable ladder connects 1 cota from upper, rejects 2 cotas and lower-cota installation.
            Assert.That(DeployableConnectionRules.ValidateInstallStart(
                ElevationConnectionType.PortableLadder, true, ElevationConnectionType.None, 0,
                0, ElevationBand.Upper, ElevationBand.Base, in upperActor, true, false, VerticalMovementState.Grounded, true),
                Is.EqualTo(DeployableInstallRejectReason.None));

            Assert.That(DeployableConnectionRules.ValidateInstallStart(
                ElevationConnectionType.PortableLadder, true, ElevationConnectionType.None, 0,
                0, ElevationBand.Upper, ElevationBand.Lower, in upperActor, true, false, VerticalMovementState.Grounded, true),
                Is.EqualTo(DeployableInstallRejectReason.SpanExceedsDeviceLimit));

            Assert.That(DeployableConnectionRules.ValidateInstallStart(
                ElevationConnectionType.PortableLadder, true, ElevationConnectionType.None, 0,
                0, ElevationBand.Upper, ElevationBand.Base, in lowerActor, true, false, VerticalMovementState.Grounded, true),
                Is.EqualTo(DeployableInstallRejectReason.MustInstallFromUpperCota));

            // Rope connects 2 cotas from upper, and rejects concurrent installation race (CA-06 / CA-12).
            Assert.That(DeployableConnectionRules.ValidateInstallStart(
                ElevationConnectionType.Rope, true, ElevationConnectionType.None, 0,
                0, ElevationBand.Upper, ElevationBand.Lower, in upperActor, true, false, VerticalMovementState.Grounded, true),
                Is.EqualTo(DeployableInstallRejectReason.None));

            Assert.That(DeployableConnectionRules.ValidateInstallStart(
                ElevationConnectionType.Rope, true, ElevationConnectionType.None, activeInstallerEntityId: 77,
                0, ElevationBand.Upper, ElevationBand.Lower, in upperActor, true, false, VerticalMovementState.Grounded, true),
                Is.EqualTo(DeployableInstallRejectReason.InstallationAlreadyInProgress));

            // Exclusive single-entity occupancy.
            Assert.That(DeployableConnectionRules.CanEnterConnection(
                ElevationConnectionType.Rope, currentOccupantEntityId: 0, 0, ElevationBand.Upper, ElevationBand.Lower,
                in upperActor, true, false, VerticalMovementState.Grounded, out bool fromTop), Is.True);
            Assert.That(fromTop, Is.True);

            Assert.That(DeployableConnectionRules.CanEnterConnection(
                ElevationConnectionType.Rope, currentOccupantEntityId: 55, 0, ElevationBand.Upper, ElevationBand.Lower,
                in upperActor, true, false, VerticalMovementState.Grounded, out _), Is.False);
        }

        [Test]
        public void CA04_ElevationCombat_EnforcesMeleeCota_ProjectileHeightIntersection_ContextualAimAndGroundAoE()
        {
            var baseAttacker = new SpatialIdentity(0, new Vector2(0f, 0f), ElevationBand.Base, 0f);
            var baseTarget = new SpatialIdentity(0, new Vector2(1f, 0f), ElevationBand.Base, 0f);
            var upperTarget = new SpatialIdentity(0, new Vector2(1f, 0f), ElevationBand.Upper, 1f);

            // Melee hits same cota only.
            Assert.That(ElevationCombatRules.CanMeleeHit(in baseAttacker, in baseTarget, _config), Is.True);
            Assert.That(ElevationCombatRules.CanMeleeHit(in baseAttacker, in upperTarget, _config), Is.False);

            // Contextual aim prioritizes same-cota target when overlapping in XY; computes vertical slope for upper target when alone.
            var candidatesOverlap = new[]
            {
                new ContextualAimCandidate(new EntityId(10), upperTarget, isVisible: true, isValidTarget: true),
                new ContextualAimCandidate(new EntityId(20), baseTarget, isVisible: true, isValidTarget: true)
            };
            float slopeOverlap = ContextualHeightAimRules.ResolveVerticalSlopeAtSpawn(
                in baseAttacker, new Vector2(1f, 0f), candidatesOverlap, out EntityId chosenOverlap, _config);
            Assert.That(chosenOverlap, Is.EqualTo(new EntityId(20)));
            Assert.That(slopeOverlap, Is.EqualTo(0f).Within(0.0001f));

            var upperOnly = new[]
            {
                new ContextualAimCandidate(new EntityId(10), new SpatialIdentity(0, new Vector2(4f, 0f), ElevationBand.Upper, 1f), true, true)
            };
            float ascendingSlope = ContextualHeightAimRules.ResolveVerticalSlopeAtSpawn(
                in baseAttacker, new Vector2(4f, 0f), upperOnly, out EntityId chosenUpper, _config);
            Assert.That(chosenUpper, Is.EqualTo(new EntityId(10)));
            Assert.That(ascendingSlope, Is.EqualTo(0.25f).Within(0.0001f));

            // Projectile intersects upper target at dist 4 (height = 1.0), misses target on Base at dist 4.
            float heightAtDist4 = ElevationCombatRules.EvaluateProjectileHeight(0f, ascendingSlope, 4f);
            Assert.That(ElevationCombatRules.DoesProjectileHeightIntersectTarget(0, heightAtDist4, in upperTarget, _config), Is.True);
            Assert.That(ElevationCombatRules.DoesProjectileHeightIntersectTarget(0, heightAtDist4, in baseTarget, _config), Is.False);

            // Solid floor intercepts ascending projectile if no open aperture exists at crossing point.
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(0.4f, 0.6f, hasOpenApertureAtPosition: false), Is.True);
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(0.4f, 0.6f, hasOpenApertureAtPosition: true), Is.False);

            // Ground AoE stays on origin cota and skips suspended climbing entities outside vertical ground volume.
            Assert.That(ElevationCombatRules.CanGroundAoeHit(0, ElevationBand.Base, in baseTarget, VerticalMovementState.Grounded, _config), Is.True);
            Assert.That(ElevationCombatRules.CanGroundAoeHit(0, ElevationBand.Base, in upperTarget, VerticalMovementState.Grounded, _config), Is.False);
            var suspendedClimber = new SpatialIdentity(0, new Vector2(1f, 0f), ElevationBand.Base, 0.65f);
            Assert.That(ElevationCombatRules.CanGroundAoeHit(0, ElevationBand.Base, in suspendedClimber, VerticalMovementState.Climbing, _config), Is.False);
        }
    }
}

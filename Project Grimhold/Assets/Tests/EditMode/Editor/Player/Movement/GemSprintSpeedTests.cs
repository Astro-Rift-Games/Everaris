using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Player.Movement
{
    /// <summary>TASK-345 T4 (S2 Agilidad, S3): the Agilidad bonus scales the sprint speed and nothing else.</summary>
    public sealed class GemSprintSpeedTests
    {
        private const float MoveSpeed = 5f;
        private const float BaseSprint = 1.5f;

        [Test]
        public void SprintMultiplier_WithoutAgilidadOrPassive_IsTheBaseMultiplier()
        {
            Assert.That(PlayerMovementNetworkController.ResolveSprintMultiplier(BaseSprint, 1f, 0f), Is.EqualTo(1.5f));
        }

        [TestCase(0.02f, 7.65f)]
        [TestCase(0.05f, 7.875f)]
        [TestCase(0.2f, 9f)]
        public void SprintMultiplier_Agilidad_RaisesTheSprintSpeedByItsPercent(float agility, float expectedSprintSpeed)
        {
            float multiplier = PlayerMovementNetworkController.ResolveSprintMultiplier(BaseSprint, 1f, agility);

            float speed = PlayerMovementNetworkController.ResolveVoluntarySpeed(MoveSpeed, true, multiplier, false, 1f);
            Assert.That(speed, Is.EqualTo(expectedSprintSpeed).Within(1e-4f));
        }

        [Test]
        public void SprintMultiplier_Agilidad_ComposesWithTheTreasurePassiveMultiplicatively()
        {
            // Void Bell (x1.15) keeps its behavior; Agilidad scales the resulting sprint speed: 5 x 1.5 x 1.15 x 1.2.
            float multiplier = PlayerMovementNetworkController.ResolveSprintMultiplier(BaseSprint, 1.15f, 0.2f);

            Assert.That(PlayerMovementNetworkController.ResolveVoluntarySpeed(MoveSpeed, true, multiplier, false, 1f),
                Is.EqualTo(MoveSpeed * 1.5f * 1.15f * 1.2f).Within(1e-4f));
            Assert.That(PlayerMovementNetworkController.ResolveSprintMultiplier(BaseSprint, 1.15f, 0f),
                Is.EqualTo(1.5f * 1.15f).Within(1e-6f), "Without Agilidad the passive result is unchanged.");
        }

        [Test]
        public void SprintMultiplier_Agilidad_NeverChangesTheWalkingSpeed()
        {
            float multiplier = PlayerMovementNetworkController.ResolveSprintMultiplier(BaseSprint, 1f, 0.2f);

            Assert.That(PlayerMovementNetworkController.ResolveVoluntarySpeed(MoveSpeed, false, multiplier, false, 1f),
                Is.EqualTo(MoveSpeed));
        }

        [TestCase(-0.5f)]
        [TestCase(float.NaN)]
        public void SprintMultiplier_InvalidBonus_CountsAsNoBonus(float agility)
        {
            Assert.That(PlayerMovementNetworkController.ResolveSprintMultiplier(BaseSprint, 1f, agility), Is.EqualTo(1.5f));
        }
    }
}

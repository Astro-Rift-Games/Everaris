#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.DungeonPressure
{
    /// <summary>TASK-337 (Doc 20 §5-§6): a local activation reaches only the rifts within its radius.</summary>
    public sealed class CollapseRiftActivationRangeTests
    {
        private static readonly Vector2 Center = new Vector2(10f, 5f);

        [Test]
        public void RiftInsideTheReach_IsWithinRange() =>
            Assert.That(CollapseRiftLifecycleRules.IsWithinActivationRadius(new Vector2(11f, 6f), Center, 3f), Is.True);

        [Test]
        public void RiftExactlyOnTheEdge_IsWithinRange() =>
            Assert.That(CollapseRiftLifecycleRules.IsWithinActivationRadius(new Vector2(13f, 5f), Center, 3f), Is.True);

        [Test]
        public void RiftBeyondTheReach_IsOutOfRange() =>
            Assert.That(CollapseRiftLifecycleRules.IsWithinActivationRadius(new Vector2(13.01f, 5f), Center, 3f), Is.False);

        [TestCase(0f)]
        [TestCase(-1f)]
        public void NonPositiveReach_ReachesNoRift(float radius) =>
            Assert.That(CollapseRiftLifecycleRules.IsWithinActivationRadius(Center, Center, radius), Is.False);
    }
}
#endif

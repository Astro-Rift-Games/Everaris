using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Networking
{
    /// <summary>TASK-413: which values of the Host simulation are worth sending.</summary>
    public sealed class ReplicationThrottleTests
    {
        private static Vector2 At(float degrees) => new(Mathf.Cos(degrees * Mathf.Deg2Rad), Mathf.Sin(degrees * Mathf.Deg2Rad));

        [Test]
        public void Facing_SlowTurn_PublishesFewTimesAndStaysClose()
        {
            Vector2 published = At(0f), previous = At(0f);
            int count = 0;
            for (int tick = 1; tick <= 300; tick++)
            {
                Vector2 facing = At(tick * 0.2f);
                if (ReplicationThrottle.ShouldPublishFacing(facing, previous, published))
                {
                    published = facing;
                    count++;
                }

                Assert.That(Vector2.Angle(facing, published), Is.LessThanOrEqualTo(ReplicationThrottle.FacingToleranceDegrees + 0.01f));
                previous = facing;
            }

            Assert.That(count, Is.InRange(15, 22));
        }

        [Test]
        public void Facing_ThatStopsTurning_IsPublishedExactlyOnce()
        {
            Assert.That(ReplicationThrottle.ShouldPublishFacing(At(1f), At(1f), At(0f)), Is.True);
            Assert.That(ReplicationThrottle.ShouldPublishFacing(At(1f), At(1f), At(1f)), Is.False);
        }

        [Test]
        public void HostOnlyValue_IsSavedOncePerInterval()
        {
            int saved = 0;
            for (int tick = 1000; tick < 1000 + ReplicationThrottle.HostOnlyIntervalTicks * 4; tick++)
                if (ReplicationThrottle.ShouldSaveHostOnlyValue(tick, 7)) saved++;
            Assert.That(saved, Is.EqualTo(4));
            Assert.That(ReplicationThrottle.ShouldSaveHostOnlyValue(ReplicationThrottle.HostOnlyIntervalTicks * 5 - 7, 7), Is.True,
                "The offset must spread the entities over the interval.");
        }
    }
}

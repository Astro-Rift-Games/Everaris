using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;

namespace Tests.EditMode.Movement
{
    [TestFixture]
    public sealed class PathRequestSchedulerTests
    {
        private readonly object[] _owners = { "a", "b", "c", "d", "e", "f" };

        [Test]
        public void WaitingRequests_AreServedByRouteCut_ThenPursuit_ThenDistance()
        {
            var scheduler = new PathRequestScheduler(1);
            var served = new List<object>();
            for (int tick = 1; tick <= 6; tick++)
            {
                Ask(scheduler, served, 0, PathRequestActivity.Routine, false, 1f, tick);
                Ask(scheduler, served, 1, PathRequestActivity.Routine, false, 4f, tick);
                Ask(scheduler, served, 2, PathRequestActivity.Pursuit, false, 90f, tick);
                Ask(scheduler, served, 3, PathRequestActivity.Pursuit, false, 30f, tick);
                Ask(scheduler, served, 4, PathRequestActivity.Routine, true, 99f, tick);
                Ask(scheduler, served, 5, PathRequestActivity.Pursuit, true, 99f, tick);
            }

            // The first request arrives when nobody waits, so it is served at once.
            Assert.That(served, Is.EqualTo(new object[] { "a", "f", "e", "d", "c", "b" }));
        }

        [Test]
        public void PatientRequest_IsServed_WhileMoreUrgentOnesKeepArriving()
        {
            var scheduler = new PathRequestScheduler(1);
            int servedAt = 0;
            for (int tick = 1; tick <= 60 && servedAt == 0; tick++)
            {
                for (int pursuer = 0; pursuer < 3; pursuer++)
                    scheduler.TryAcquire(_owners[pursuer], (uint)pursuer, PathRequestActivity.Pursuit, true, 1f, tick);
                if (scheduler.TryAcquire(_owners[5], 5, PathRequestActivity.Routine, false, 100f, tick)) servedAt = tick;
            }

            Assert.That(servedAt, Is.InRange(2, 40));
        }

        [Test]
        public void RequestThatIsNoLongerAsked_DoesNotTakeATurn()
        {
            var scheduler = new PathRequestScheduler(1);
            Assert.That(Acquire(scheduler, 0, 1), Is.True);
            Assert.That(Acquire(scheduler, 1, 1), Is.False);
            Assert.That(Acquire(scheduler, 2, 1), Is.False);

            // "b" stops asking: it loses its reserved turn on tick 2 and is gone on tick 3.
            Assert.That(Acquire(scheduler, 2, 2), Is.False);
            Assert.That(Acquire(scheduler, 2, 3), Is.True);
            Assert.That(scheduler.WaitingCount, Is.Zero);
        }

        [Test]
        public void ChargedSearches_AreTakenFromTheFollowingTicks()
        {
            var scheduler = new PathRequestScheduler(2);
            Assert.That(Acquire(scheduler, 0, 1), Is.True);
            scheduler.Charge(4, 1);

            Assert.That(Acquire(scheduler, 1, 2), Is.False, "Tick 2 pays three searches in advance.");
            Assert.That(Acquire(scheduler, 1, 3), Is.True);
        }

        [Test]
        public void Requests_AllocateNothing()
        {
            var scheduler = new PathRequestScheduler(2);
            int tick = 0;
            Assert.That(() =>
            {
                tick++;
                for (int i = 0; i < _owners.Length; i++)
                    scheduler.TryAcquire(_owners[i], (uint)i, PathRequestActivity.Pursuit, false, i, tick);
            }, Is.Not.AllocatingGCMemory());
        }

        private bool Acquire(PathRequestScheduler scheduler, int owner, int tick) =>
            scheduler.TryAcquire(_owners[owner], (uint)owner, PathRequestActivity.Routine, false, 1f, tick);

        private void Ask(PathRequestScheduler scheduler, List<object> served, int owner, PathRequestActivity activity,
            bool isRouteCut, float sqrDistance, int tick)
        {
            if (served.Contains(_owners[owner])) return;
            if (scheduler.TryAcquire(_owners[owner], (uint)owner, activity, isRouteCut, sqrDistance, tick)) served.Add(_owners[owner]);
        }
    }
}

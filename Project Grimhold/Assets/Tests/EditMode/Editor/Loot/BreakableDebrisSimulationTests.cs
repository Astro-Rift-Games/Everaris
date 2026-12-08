using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// The debris simulation is local presentation: pieces left by a broken crate or jar that characters push
    /// while walking through them. It owns no gameplay state and uses no Unity physics.
    /// </summary>
    public sealed class BreakableDebrisSimulationTests
    {
        private const float Step = 1f / 60f;
        private const float Radius = 0.2f;

        private static BreakableDebrisPusher Walker(Vector2 position, Vector2 velocity) =>
            new BreakableDebrisPusher(position, new Vector2(0.3f, 0.3f), velocity);

        private static BreakableDebrisSimulation OnePiece(Vector2 position)
        {
            var simulation = new BreakableDebrisSimulation(4);
            simulation.Begin(1);
            simulation.SetPiece(0, position, Radius, 0f);
            return simulation;
        }

        private static void Run(BreakableDebrisSimulation simulation, int frames, BreakableDebrisPusher[] pushers,
            int pusherCount, in BreakableDebrisTuning tuning)
        {
            for (int frame = 0; frame < frames; frame++)
            {
                simulation.Step(Step, pushers, pusherCount, in tuning);
            }
        }

        [Test]
        public void Begin_PlacesPiecesAtRestUntouchedAndFullyOpaque()
        {
            var simulation = new BreakableDebrisSimulation(4);
            simulation.Begin(2);
            simulation.SetPiece(0, new Vector2(1f, 2f), Radius, 0f);
            simulation.SetPiece(1, new Vector2(-1f, 0.5f), Radius, 30f);

            Assert.That(simulation.Count, Is.EqualTo(2));
            Assert.That(simulation.HasActivePieces, Is.True);
            Assert.That(simulation.GetPosition(0), Is.EqualTo(new Vector2(1f, 2f)));
            Assert.That(simulation.GetPosition(1), Is.EqualTo(new Vector2(-1f, 0.5f)));
            Assert.That(simulation.GetRotation(1), Is.EqualTo(30f));
            for (int index = 0; index < 2; index++)
            {
                Assert.That(simulation.GetVelocity(index), Is.EqualTo(Vector2.zero));
                Assert.That(simulation.GetAlpha(index), Is.EqualTo(1f));
                Assert.That(simulation.GetTravelled(index), Is.Zero);
                Assert.That(simulation.IsFading(index), Is.False);
                Assert.That(simulation.IsRemoved(index), Is.False);
            }
        }

        [Test]
        public void MovingPusher_OverlappingAPiece_PushesItAlongItsMovementDirection()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            // The piece sits above the walker's centre, so the outward component points up while it walks right.
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0f, 0.4f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)) };

            simulation.Step(Step, pushers, 1, in tuning);

            Vector2 velocity = simulation.GetVelocity(0);
            Assert.That(velocity.x, Is.GreaterThan(0f), "pushed along the walking direction");
            Assert.That(velocity.y, Is.GreaterThan(0f), "a small outward component scatters the piece");
            Assert.That(velocity.x, Is.GreaterThan(velocity.y * 2f), "the walking direction dominates the scatter");
            Assert.That(simulation.GetPosition(0).x, Is.GreaterThan(0f));
            Assert.That(simulation.GetTravelled(0), Is.GreaterThan(0f));
        }

        [Test]
        public void MovingPusher_KeepsPushingThePieceAheadOfIt()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)) };

            for (int frame = 0; frame < 30; frame++)
            {
                simulation.Step(Step, pushers, 1, in tuning);
                pushers[0].Position += pushers[0].Velocity * Step;
            }

            Assert.That(simulation.GetPosition(0).x, Is.GreaterThan(pushers[0].Position.x),
                "the pushed piece slides ahead of the walker");
            Assert.That(simulation.GetRotation(0), Is.Not.Zero.Within(0.001f), "the push spins the piece a little");
        }

        [Test]
        public void StationaryPusher_DoesNotPush()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, Vector2.zero) };

            Run(simulation, 30, pushers, 1, in tuning);

            Assert.That(simulation.GetPosition(0), Is.EqualTo(new Vector2(0.1f, 0f)));
            Assert.That(simulation.GetVelocity(0), Is.EqualTo(Vector2.zero));
            Assert.That(simulation.GetTravelled(0), Is.Zero);
        }

        [Test]
        public void PusherBelowTheMinimumSpeed_DoesNotPush()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(tuning.MinPusherSpeed * 0.5f, 0f)) };

            Run(simulation, 10, pushers, 1, in tuning);

            Assert.That(simulation.GetVelocity(0), Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void MovingPusher_NotOverlappingThePiece_DoesNotPushIt()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            // Box edge at x = 0.3, piece surface at x = 1.0 - 0.2 = 0.8.
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)) };

            Run(simulation, 10, pushers, 1, in tuning);

            Assert.That(simulation.GetPosition(0), Is.EqualTo(new Vector2(1f, 0f)));
            Assert.That(simulation.GetVelocity(0), Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void PusherCountZero_MeansNoPusher()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)) };

            Run(simulation, 10, pushers, 0, in tuning);

            Assert.That(simulation.GetVelocity(0), Is.EqualTo(Vector2.zero), "pusherCount 0 means no pusher");
        }

        [Test]
        public void Friction_BringsAPushedPieceToRestWithinTheStoppingDistance()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            tuning.TravelBeforeFade = 100f;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(2f, 0f)) };
            simulation.Step(Step, pushers, 1, in tuning);
            float launchSpeed = simulation.GetVelocity(0).magnitude;
            Assert.That(launchSpeed, Is.GreaterThan(0f));

            Run(simulation, 600, pushers, 0, in tuning);

            Assert.That(simulation.GetVelocity(0), Is.EqualTo(Vector2.zero), "friction ends in an exact stop");
            Vector2 rest = simulation.GetPosition(0);
            Run(simulation, 60, pushers, 0, in tuning);
            Assert.That(simulation.GetPosition(0), Is.EqualTo(rest), "a stopped piece stays put");
            // Friction removes Deceleration per second, so a piece launched at v travels about v^2 / (2 a).
            float bound = launchSpeed * launchSpeed / (2f * tuning.Deceleration) + 0.1f;
            Assert.That(simulation.GetTravelled(0), Is.LessThan(bound));
            Assert.That(simulation.GetRotation(0), Is.Not.NaN);
        }

        [Test]
        public void PusherSpeed_IsClampedToTheMaximumPieceSpeed()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(500f, 0f)) };

            Run(simulation, 20, pushers, 1, in tuning);

            Assert.That(simulation.GetVelocity(0).magnitude, Is.LessThanOrEqualTo(tuning.MaxSpeed + 0.0001f));
            Assert.That(simulation.GetVelocity(0).magnitude, Is.GreaterThan(tuning.MaxSpeed * 0.5f));
        }

        [Test]
        public void TravelPastTheThreshold_StartsTheFadeAndEndsRemovedForGood()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(4f, 0f)) };

            int framesToFade = 0;
            while (!simulation.IsFading(0) && framesToFade < 600)
            {
                simulation.Step(Step, pushers, 1, in tuning);
                pushers[0].Position += pushers[0].Velocity * Step;
                framesToFade++;
            }

            Assert.That(simulation.IsFading(0), Is.True, "the piece fades once it has travelled far enough");
            Assert.That(simulation.GetTravelled(0), Is.GreaterThanOrEqualTo(tuning.TravelBeforeFade));
            Assert.That(simulation.IsRemoved(0), Is.False, "it fades before it disappears");
            Assert.That(simulation.GetAlpha(0), Is.EqualTo(1f).Within(0.2f), "the fade has just started");

            float previousAlpha = simulation.GetAlpha(0);
            int framesToRemove = 0;
            while (!simulation.IsRemoved(0) && framesToRemove < 600)
            {
                simulation.Step(Step, pushers, 0, in tuning);
                float alpha = simulation.GetAlpha(0);
                Assert.That(alpha, Is.LessThanOrEqualTo(previousAlpha), "alpha only goes down");
                previousAlpha = alpha;
                framesToRemove++;
            }

            Assert.That(simulation.IsRemoved(0), Is.True);
            Assert.That(simulation.GetAlpha(0), Is.Zero);
            Assert.That(framesToRemove * Step, Is.EqualTo(tuning.FadeDuration).Within(Step * 4f),
                "removal takes about the fade duration");
            Assert.That(simulation.HasActivePieces, Is.False);

            // A removed piece never comes back, nor is it pushed again.
            Vector2 position = simulation.GetPosition(0);
            pushers[0] = Walker(position, new Vector2(4f, 0f));
            Run(simulation, 30, pushers, 1, in tuning);
            Assert.That(simulation.IsRemoved(0), Is.True);
            Assert.That(simulation.GetPosition(0), Is.EqualTo(position));
            Assert.That(simulation.GetAlpha(0), Is.Zero);
        }

        [Test]
        public void SmallNudge_BelowTheThreshold_NeverFades()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            // One frame of a slow walker: the piece moves a few centimetres and stops.
            var pushers = new[] { Walker(Vector2.zero, new Vector2(0.5f, 0f)) };
            simulation.Step(Step, pushers, 1, in tuning);

            Run(simulation, 600, pushers, 0, in tuning);

            Assert.That(simulation.GetTravelled(0), Is.GreaterThan(0f));
            Assert.That(simulation.GetTravelled(0), Is.LessThan(tuning.TravelBeforeFade));
            Assert.That(simulation.IsFading(0), Is.False);
            Assert.That(simulation.IsRemoved(0), Is.False);
            Assert.That(simulation.GetAlpha(0), Is.EqualTo(1f));
        }

        [Test]
        public void UntouchedPieces_NeverFadeOrMove()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            var simulation = new BreakableDebrisSimulation(3);
            simulation.Begin(3);
            for (int index = 0; index < 3; index++)
            {
                simulation.SetPiece(index, new Vector2(index, -index), Radius, 0f);
            }

            var pushers = new BreakableDebrisPusher[1];
            Run(simulation, 3600, pushers, 0, in tuning);

            for (int index = 0; index < 3; index++)
            {
                Assert.That(simulation.GetPosition(index), Is.EqualTo(new Vector2(index, -index)));
                Assert.That(simulation.GetAlpha(index), Is.EqualTo(1f));
                Assert.That(simulation.IsFading(index), Is.False);
                Assert.That(simulation.IsRemoved(index), Is.False);
            }

            Assert.That(simulation.HasActivePieces, Is.True, "pieces nobody touches stay indefinitely");
        }

        [Test]
        public void OnePushedPiece_DoesNotDisturbItsNeighbours()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            var simulation = new BreakableDebrisSimulation(2);
            simulation.Begin(2);
            simulation.SetPiece(0, new Vector2(0.1f, 0f), Radius, 0f);
            simulation.SetPiece(1, new Vector2(3f, 3f), Radius, 0f);
            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)) };

            Run(simulation, 20, pushers, 1, in tuning);

            Assert.That(simulation.GetPosition(0), Is.Not.EqualTo(new Vector2(0.1f, 0f)));
            Assert.That(simulation.GetPosition(1), Is.EqualTo(new Vector2(3f, 3f)));
        }

        [Test]
        public void Bounds_CoverTheActivePiecesAndIgnoreRemovedOnes()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            var simulation = new BreakableDebrisSimulation(2);
            Assert.That(simulation.TryGetBounds(out _, out _), Is.False, "no pieces, no bounds");

            simulation.Begin(2);
            simulation.SetPiece(0, new Vector2(-1f, 0f), Radius, 0f);
            simulation.SetPiece(1, new Vector2(2f, 1f), Radius, 0f);
            Assert.That(simulation.TryGetBounds(out Vector2 min, out Vector2 max), Is.True);
            Assert.That(min.x, Is.EqualTo(-1f - Radius).Within(0.0001f));
            Assert.That(min.y, Is.EqualTo(-Radius).Within(0.0001f));
            Assert.That(max.x, Is.EqualTo(2f + Radius).Within(0.0001f));
            Assert.That(max.y, Is.EqualTo(1f + Radius).Within(0.0001f));

            // Push piece 1 until it is gone; the bounds shrink to piece 0.
            var pushers = new[] { Walker(new Vector2(2f, 1f), new Vector2(4f, 0f)) };
            for (int frame = 0; frame < 600 && !simulation.IsRemoved(1); frame++)
            {
                simulation.Step(Step, pushers, 1, in tuning);
                pushers[0].Position += pushers[0].Velocity * Step;
            }

            Assert.That(simulation.IsRemoved(1), Is.True);
            Assert.That(simulation.TryGetBounds(out min, out max), Is.True);
            Assert.That(max.x, Is.EqualTo(-1f + Radius).Within(0.0001f));
        }

        [Test]
        public void SteppingWithoutActivePieces_IsANoOp()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            var simulation = new BreakableDebrisSimulation(2);
            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)) };

            Assert.That(simulation.HasActivePieces, Is.False);
            Assert.DoesNotThrow(() => simulation.Step(Step, pushers, 1, in tuning));
            Assert.That(simulation.Count, Is.Zero);
            Assert.That(simulation.HasActivePieces, Is.False);
        }

        [Test]
        public void NonPositiveStep_ChangesNothing()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.1f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)) };

            simulation.Step(0f, pushers, 1, in tuning);
            simulation.Step(-0.1f, pushers, 1, in tuning);

            Assert.That(simulation.GetPosition(0), Is.EqualTo(new Vector2(0.1f, 0f)));
            Assert.That(simulation.GetVelocity(0), Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void PusherCentredOnThePiece_StillPushesAlongItsDirectionWithFiniteValues()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation simulation = OnePiece(Vector2.zero);
            var pushers = new[] { Walker(Vector2.zero, new Vector2(0f, 3f)) };

            Run(simulation, 5, pushers, 1, in tuning);

            Vector2 velocity = simulation.GetVelocity(0);
            Assert.That(float.IsFinite(velocity.x) && float.IsFinite(velocity.y), Is.True);
            Assert.That(float.IsFinite(simulation.GetRotation(0)), Is.True);
            Assert.That(velocity.y, Is.GreaterThan(0f));
        }

        [Test]
        public void SameInputs_ProduceTheSameState()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            BreakableDebrisSimulation first = Scripted(in tuning);
            BreakableDebrisSimulation second = Scripted(in tuning);

            for (int index = 0; index < first.Count; index++)
            {
                Assert.That(second.GetPosition(index), Is.EqualTo(first.GetPosition(index)));
                Assert.That(second.GetVelocity(index), Is.EqualTo(first.GetVelocity(index)));
                Assert.That(second.GetRotation(index), Is.EqualTo(first.GetRotation(index)));
                Assert.That(second.GetAlpha(index), Is.EqualTo(first.GetAlpha(index)));
                Assert.That(second.IsRemoved(index), Is.EqualTo(first.IsRemoved(index)));
            }
        }

        [Test]
        public void ThePushedDistance_DoesNotDependOnTheFrameRate()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            tuning.TravelBeforeFade = 100f;
            float at30 = PushedDistance(1f / 30f, in tuning);
            float at120 = PushedDistance(1f / 120f, in tuning);

            Assert.That(at30, Is.GreaterThan(0.3f));
            Assert.That(at30, Is.EqualTo(at120).Within(0.25f), "an impulse per frame would scale with the frame rate");
        }

        [Test]
        public void Step_DoesNotAllocateManagedMemory()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            var simulation = new BreakableDebrisSimulation(12);
            simulation.Begin(12);
            for (int index = 0; index < 12; index++)
            {
                simulation.SetPiece(index, new Vector2(index * 0.1f, 0f), Radius, 0f);
            }

            var pushers = new[] { Walker(Vector2.zero, new Vector2(3f, 0f)), Walker(new Vector2(0.5f, 0.2f), new Vector2(-2f, 1f)) };
            for (int warmUp = 0; warmUp < 3; warmUp++)
            {
                simulation.Step(Step, pushers, 2, in tuning);
            }

            Assert.That(() => simulation.Step(Step, pushers, 2, in tuning),
                Is.Not.AllocatingGCMemory());
            Assert.That(() => { simulation.TryGetBounds(out _, out _); },
                Is.Not.AllocatingGCMemory());
        }

        private static BreakableDebrisSimulation Scripted(in BreakableDebrisTuning tuning)
        {
            var simulation = new BreakableDebrisSimulation(5);
            simulation.Begin(5);
            for (int index = 0; index < 5; index++)
            {
                simulation.SetPiece(index, new Vector2(index * 0.3f, (index % 2) * 0.2f), Radius, index * 10f);
            }

            var pushers = new[] { Walker(new Vector2(-0.5f, 0.1f), new Vector2(2.5f, 0.3f)) };
            for (int frame = 0; frame < 120; frame++)
            {
                simulation.Step(Step, pushers, 1, in tuning);
                pushers[0].Position += pushers[0].Velocity * Step;
            }

            return simulation;
        }

        private static float PushedDistance(float step, in BreakableDebrisTuning tuning)
        {
            BreakableDebrisSimulation simulation = OnePiece(new Vector2(0.2f, 0f));
            var pushers = new[] { Walker(Vector2.zero, new Vector2(2f, 0f)) };
            float pusherSteps = 0.25f / step;
            for (int frame = 0; frame < (int)pusherSteps; frame++)
            {
                simulation.Step(step, pushers, 1, in tuning);
                pushers[0].Position += pushers[0].Velocity * step;
            }

            for (int frame = 0; frame < (int)(3f / step); frame++)
            {
                simulation.Step(step, pushers, 0, in tuning);
            }

            return simulation.GetTravelled(0);
        }
    }
}

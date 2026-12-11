using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;

namespace Tests.EditMode.Visibility
{
    public sealed class FogImpulsesTests
    {
        private sealed class FakeSink : IFogImpulseSink
        {
            public int Calls;
            public Vector2 Position;
            public float Power;
            public bool AlwaysAllow;
            public bool Result = true;

            public bool TryEnqueue(Vector2 worldPosition, float power, bool alwaysAllow)
            {
                Calls++;
                Position = worldPosition;
                Power = power;
                AlwaysAllow = alwaysAllow;
                return Result;
            }
        }

        [SetUp]
        public void SetUp() => FogImpulses.Clear();

        [TearDown]
        public void TearDown() => FogImpulses.Clear();

        [Test]
        public void Emit_WithoutASink_IsANoOp()
        {
            Assert.That(FogImpulses.Emit(Vector2.one, 1f), Is.False);
        }

        [Test]
        public void Emit_ForwardsPositionPowerAndAlwaysAllowToTheSink()
        {
            var sink = new FakeSink();
            FogImpulses.Register(sink);

            bool accepted = FogImpulses.Emit(new Vector2(4f, -3f), 0.8f, alwaysAllow: true);

            Assert.That(accepted, Is.True);
            Assert.That(sink.Calls, Is.EqualTo(1));
            Assert.That(sink.Position, Is.EqualTo(new Vector2(4f, -3f)));
            Assert.That(sink.Power, Is.EqualTo(0.8f));
            Assert.That(sink.AlwaysAllow, Is.True);
        }

        [Test]
        public void Emit_DefaultsAlwaysAllowToFalse_AndReportsTheSinkRejection()
        {
            var sink = new FakeSink { Result = false };
            FogImpulses.Register(sink);

            bool accepted = FogImpulses.Emit(Vector2.zero, 1f);

            Assert.That(accepted, Is.False);
            Assert.That(sink.AlwaysAllow, Is.False);
        }

        [Test]
        public void Register_ReplacesTheCurrentSink_AndIgnoresNull()
        {
            var first = new FakeSink();
            var second = new FakeSink();
            FogImpulses.Register(first);
            FogImpulses.Register(second);
            FogImpulses.Register(null);

            FogImpulses.Emit(Vector2.zero, 1f);

            Assert.That(first.Calls, Is.EqualTo(0));
            Assert.That(second.Calls, Is.EqualTo(1));
        }

        [Test]
        public void Unregister_OnlyClearsTheSameSink()
        {
            var first = new FakeSink();
            var second = new FakeSink();
            FogImpulses.Register(second);

            FogImpulses.Unregister(first);
            FogImpulses.Emit(Vector2.zero, 1f);
            Assert.That(second.Calls, Is.EqualTo(1), "a stale unregister must not remove the live sink");

            FogImpulses.Unregister(second);
            Assert.That(FogImpulses.Emit(Vector2.zero, 1f), Is.False);
            Assert.That(second.Calls, Is.EqualTo(1));
        }

        [Test]
        public void Clear_RemovesTheSink()
        {
            var sink = new FakeSink();
            FogImpulses.Register(sink);

            FogImpulses.Clear();

            Assert.That(FogImpulses.Emit(Vector2.zero, 1f), Is.False);
            Assert.That(sink.Calls, Is.EqualTo(0));
        }
    }
}

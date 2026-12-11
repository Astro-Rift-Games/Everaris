using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;

namespace Tests.EditMode.Visibility
{
    public sealed class FogImpulseRulesTests
    {
        private const float Duration = 0.7f;

        private Vector4[] _store;
        private int _count;

        [SetUp]
        public void SetUp()
        {
            _store = new Vector4[FogImpulseRules.MaxImpulses];
            _count = 0;
        }

        private bool Add(float x, float y, float power = 1f) =>
            FogImpulseRules.Add(_store, ref _count, new Vector2(x, y), power);

        [Test]
        public void MaxImpulses_MatchesTheShaderCapacity() => Assert.That(FogImpulseRules.MaxImpulses, Is.EqualTo(8));

        [Test]
        public void Add_StoresPositionPowerAndZeroAge()
        {
            bool added = Add(3f, -2f, 0.6f);

            Assert.That(added, Is.True);
            Assert.That(_count, Is.EqualTo(1));
            Assert.That(_store[0], Is.EqualTo(new Vector4(3f, -2f, 0f, 0.6f)));
        }

        [Test]
        public void Add_ClampsPowerToTheSupportedRange()
        {
            Add(0f, 0f, 9f);

            Assert.That(_store[0].w, Is.EqualTo(FogImpulseRules.MaxPower));
            Assert.That(FogImpulseRules.MaxPower, Is.EqualTo(1.5f));
        }

        [Test]
        public void Add_RejectsNonPositiveAndNonFiniteInputWithoutUsingASlot()
        {
            Assert.That(Add(0f, 0f, 0f), Is.False);
            Assert.That(Add(0f, 0f, -1f), Is.False);
            Assert.That(Add(0f, 0f, float.NaN), Is.False);
            Assert.That(Add(float.NaN, 0f), Is.False);
            Assert.That(Add(0f, float.PositiveInfinity), Is.False);
            Assert.That(_count, Is.EqualTo(0));
        }

        [Test]
        public void Advance_AgesEveryImpulse()
        {
            Add(1f, 0f);
            FogImpulseRules.Advance(_store, ref _count, 0.25f, Duration);
            Add(2f, 0f);
            FogImpulseRules.Advance(_store, ref _count, 0.25f, Duration);

            Assert.That(_count, Is.EqualTo(2));
            Assert.That(_store[0].z, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(_store[1].z, Is.EqualTo(0.25f).Within(1e-5f));
        }

        [Test]
        public void Advance_DropsExpiredImpulsesAndKeepsTheOrderOfTheRest()
        {
            Add(1f, 0f);
            FogImpulseRules.Advance(_store, ref _count, 0.5f, Duration);
            Add(2f, 0f);
            FogImpulseRules.Advance(_store, ref _count, 0.3f, Duration); // the first reaches 0.8 >= 0.7
            Add(3f, 0f);

            Assert.That(_count, Is.EqualTo(2));
            Assert.That(_store[0].x, Is.EqualTo(2f));
            Assert.That(_store[1].x, Is.EqualTo(3f));
        }

        [Test]
        public void Advance_IgnoresNonPositiveDeltaTime_AndClearsWhenTheDurationIsNotPositive()
        {
            Add(1f, 0f);

            FogImpulseRules.Advance(_store, ref _count, 0f, Duration);
            FogImpulseRules.Advance(_store, ref _count, -1f, Duration);
            Assert.That(_count, Is.EqualTo(1));
            Assert.That(_store[0].z, Is.EqualTo(0f));

            FogImpulseRules.Advance(_store, ref _count, 0.1f, 0f);
            Assert.That(_count, Is.EqualTo(0));
        }

        [Test]
        public void Add_WhenFull_ReplacesTheOldestImpulse()
        {
            for (int i = 0; i < FogImpulseRules.MaxImpulses; i++)
            {
                Add(i, 0f);
                FogImpulseRules.Advance(_store, ref _count, 0.01f, Duration);
            }

            bool added = Add(100f, 0f);

            Assert.That(added, Is.True);
            Assert.That(_count, Is.EqualTo(FogImpulseRules.MaxImpulses));
            Assert.That(_store[0].x, Is.EqualTo(1f), "the oldest (x = 0) is gone");
            Assert.That(_store[FogImpulseRules.MaxImpulses - 1], Is.EqualTo(new Vector4(100f, 0f, 0f, 1f)));
        }

        [Test]
        public void Write_CopiesLiveImpulsesAndZeroesTheTail()
        {
            Add(1f, 2f, 0.5f);
            Add(3f, 4f, 1f);
            FogImpulseRules.Advance(_store, ref _count, 0.1f, Duration);
            var output = new Vector4[FogImpulseRules.MaxImpulses];
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = new Vector4(9f, 9f, 9f, 9f);
            }

            int written = FogImpulseRules.Write(_store, _count, output);

            Assert.That(written, Is.EqualTo(2));
            Assert.That(output[0], Is.EqualTo(new Vector4(1f, 2f, 0.1f, 0.5f)));
            Assert.That(output[1], Is.EqualTo(new Vector4(3f, 4f, 0.1f, 1f)));
            for (int i = 2; i < output.Length; i++)
            {
                Assert.That(output[i], Is.EqualTo(Vector4.zero), $"slot {i}");
            }
        }

        [Test]
        public void Write_WithAnEmptyStore_ReturnsZeroAndClearsTheOutput()
        {
            var output = new Vector4[FogImpulseRules.MaxImpulses];
            output[0] = Vector4.one;

            int written = FogImpulseRules.Write(_store, 0, output);

            Assert.That(written, Is.EqualTo(0));
            Assert.That(output[0], Is.EqualTo(Vector4.zero));
        }

        [Test]
        public void ShouldAccept_ZeroOrNegativeStrength_RejectsEvenWhenAlwaysAllowed()
        {
            Assert.That(FogImpulseRules.ShouldAccept(0f, hasViewerQuery: true, pointVisible: true, alwaysAllow: true), Is.False);
            Assert.That(FogImpulseRules.ShouldAccept(-1f, hasViewerQuery: true, pointVisible: true, alwaysAllow: false), Is.False);
        }

        [Test]
        public void ShouldAccept_HiddenPoint_IsRejected() =>
            Assert.That(FogImpulseRules.ShouldAccept(1f, hasViewerQuery: true, pointVisible: false, alwaysAllow: false), Is.False);

        [Test]
        public void ShouldAccept_VisiblePoint_IsAccepted() =>
            Assert.That(FogImpulseRules.ShouldAccept(1f, hasViewerQuery: true, pointVisible: true, alwaysAllow: false), Is.True);

        [Test]
        public void ShouldAccept_WithoutAViewerQuery_IsRejectedUnlessAlwaysAllowed()
        {
            Assert.That(FogImpulseRules.ShouldAccept(1f, hasViewerQuery: false, pointVisible: true, alwaysAllow: false), Is.False);
            Assert.That(FogImpulseRules.ShouldAccept(1f, hasViewerQuery: false, pointVisible: false, alwaysAllow: true), Is.True);
        }

        [Test]
        public void ShouldAccept_AlwaysAllow_AcceptsAHiddenPoint() =>
            Assert.That(FogImpulseRules.ShouldAccept(1f, hasViewerQuery: true, pointVisible: false, alwaysAllow: true), Is.True);
    }
}

using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEngine;

namespace Tests.EditMode.Enemies
{
    [TestFixture]
    public sealed class SpecterAnimationRulesTests
    {
        [TestCase(SpecterStateType.Reposo, SpecterAnimation.Idle)]
        [TestCase(SpecterStateType.Persecucion, SpecterAnimation.Chase)]
        [TestCase(SpecterStateType.Canalizacion, SpecterAnimation.Canalization)]
        [TestCase(SpecterStateType.Detonacion, SpecterAnimation.Detonation)]
        [TestCase(SpecterStateType.Recuperacion, SpecterAnimation.Recovery)]
        [TestCase(SpecterStateType.Desvanecimiento, SpecterAnimation.Disappearance)]
        [TestCase(SpecterStateType.Desvanecido, SpecterAnimation.Hidden)]
        [TestCase(SpecterStateType.Reaparicion, SpecterAnimation.Reappearance)]
        [TestCase(SpecterStateType.Muerte, SpecterAnimation.Death)]
        public void Resolve_MapsEveryReplicatedStateToItsAnimation(SpecterStateType state, SpecterAnimation expected)
        {
            Assert.That(SpecterAnimationRules.Resolve(state), Is.EqualTo(expected));
        }

        [TestCase(SpecterAnimation.Idle, CharacterVisualDirection.South, "Idle_S")]
        [TestCase(SpecterAnimation.Chase, CharacterVisualDirection.NorthEast, "Chase_NE")]
        [TestCase(SpecterAnimation.Canalization, CharacterVisualDirection.NorthWest, "Canalization_NW")]
        [TestCase(SpecterAnimation.Detonation, CharacterVisualDirection.North, "Detonation_N")]
        [TestCase(SpecterAnimation.Recovery, CharacterVisualDirection.SouthEast, "Recovery_SE")]
        [TestCase(SpecterAnimation.Disappearance, CharacterVisualDirection.SouthWest, "Disappearance_SW")]
        [TestCase(SpecterAnimation.Reappearance, CharacterVisualDirection.South, "Reappearance_S")]
        public void GetStateName_DirectionalAnimation_AppendsTheDirectionSuffix(
            SpecterAnimation animation, CharacterVisualDirection direction, string expected)
        {
            Assert.That(SpecterAnimationRules.IsDirectional(animation), Is.True);
            Assert.That(SpecterAnimationRules.GetStateName(animation, direction), Is.EqualTo(expected));
        }

        [TestCase(CharacterVisualDirection.North)]
        [TestCase(CharacterVisualDirection.SouthWest)]
        public void GetStateName_Death_IsTheSingleNonDirectionalState(CharacterVisualDirection direction)
        {
            Assert.That(SpecterAnimationRules.IsDirectional(SpecterAnimation.Death), Is.False);
            Assert.That(SpecterAnimationRules.GetStateName(SpecterAnimation.Death, direction), Is.EqualTo("Death"));
        }

        [Test]
        public void GetStateName_Hidden_HasNoAnimatorState()
        {
            Assert.That(SpecterAnimationRules.IsDirectional(SpecterAnimation.Hidden), Is.False);
            Assert.That(SpecterAnimationRules.GetStateName(SpecterAnimation.Hidden, CharacterVisualDirection.South), Is.Null);
        }

        [Test]
        public void Selector_FirstObservation_StartsTheStateAnimationFromTheBeginning()
        {
            var selector = new SpecterAnimationSelector();

            bool changed = selector.TryGetChange(SpecterStateType.Reposo, Vector2.right, 0f, out SpecterAnimationCommand command);

            Assert.That(changed, Is.True);
            Assert.That(command.StateName, Is.EqualTo("Idle_SE"));
            Assert.That(command.Visible, Is.True);
            Assert.That(command.RestartFromBeginning, Is.True);
        }

        [Test]
        public void Selector_SameStateAndDirection_ProducesNoCommand()
        {
            var selector = new SpecterAnimationSelector();
            selector.TryGetChange(SpecterStateType.Persecucion, Vector2.up, 0f, out _);

            bool changed = selector.TryGetChange(SpecterStateType.Persecucion, Vector2.up, 0f, out _);

            Assert.That(changed, Is.False);
        }

        [Test]
        public void Selector_StateChange_RestartsTheNewAnimation()
        {
            var selector = new SpecterAnimationSelector();
            selector.TryGetChange(SpecterStateType.Persecucion, Vector2.up, 0f, out _);

            bool changed = selector.TryGetChange(SpecterStateType.Canalizacion, Vector2.up, 0f, out SpecterAnimationCommand command);

            Assert.That(changed, Is.True);
            Assert.That(command.StateName, Is.EqualTo("Canalization_N"));
            Assert.That(command.RestartFromBeginning, Is.True);
        }

        [Test]
        public void Selector_DirectionChangeWithinTheSameAnimation_KeepsThePlaybackPhase()
        {
            var selector = new SpecterAnimationSelector();
            selector.TryGetChange(SpecterStateType.Persecucion, Vector2.up, 0f, out _);

            bool changed = selector.TryGetChange(SpecterStateType.Persecucion, Vector2.down, 0f, out SpecterAnimationCommand command);

            Assert.That(changed, Is.True);
            Assert.That(command.StateName, Is.EqualTo("Chase_S"));
            Assert.That(command.RestartFromBeginning, Is.False);
        }

        [Test]
        public void Selector_FacingJitterAcrossABucketBoundary_DoesNotFlipDirection()
        {
            var selector = new SpecterAnimationSelector();
            // 60 degrees resolves to NorthEast; 70 degrees is just past the North boundary (67.5).
            selector.TryGetChange(SpecterStateType.Persecucion, DirectionAt(60f), 0f, out _);

            bool changed = selector.TryGetChange(SpecterStateType.Persecucion, DirectionAt(70f), 0f, out _);

            Assert.That(changed, Is.False);
        }

        [Test]
        public void Selector_Desvanecido_HidesTheRenderer()
        {
            var selector = new SpecterAnimationSelector();
            selector.TryGetChange(SpecterStateType.Desvanecimiento, Vector2.left, 0f, out _);

            bool changed = selector.TryGetChange(SpecterStateType.Desvanecido, Vector2.left, 0f, out SpecterAnimationCommand command);

            Assert.That(changed, Is.True);
            Assert.That(command.Visible, Is.False);
            Assert.That(command.StateName, Is.Null);
        }

        [Test]
        public void Selector_FacingChangeWhileDead_ProducesNoCommand()
        {
            var selector = new SpecterAnimationSelector();
            selector.TryGetChange(SpecterStateType.Muerte, Vector2.up, 0f, out SpecterAnimationCommand death);

            bool changed = selector.TryGetChange(SpecterStateType.Muerte, Vector2.down, 0f, out _);

            Assert.That(death.StateName, Is.EqualTo("Death"));
            Assert.That(changed, Is.False);
        }

        [Test]
        public void Selector_Reset_ReplaysTheCurrentStateFromTheBeginning()
        {
            var selector = new SpecterAnimationSelector();
            selector.TryGetChange(SpecterStateType.Reposo, Vector2.down, 0f, out _);

            selector.Reset();
            bool changed = selector.TryGetChange(SpecterStateType.Reposo, Vector2.down, 0f, out SpecterAnimationCommand command);

            Assert.That(changed, Is.True);
            Assert.That(command.RestartFromBeginning, Is.True);
        }

        [Test]
        public void Selector_FirstObservationOfDeath_ShowsTheCollapsedBodyWithoutReplayingTheDeath()
        {
            // A dead Specter restored by Host Migration or seen by a late joiner is already a loot carrier.
            var selector = new SpecterAnimationSelector();

            selector.TryGetChange(SpecterStateType.Muerte, Vector2.down, 1f, out SpecterAnimationCommand command);

            Assert.That(command.StateName, Is.EqualTo("Death"));
            Assert.That(command.EntryNormalizedTime, Is.EqualTo(1f));
        }

        [Test]
        public void Selector_DeathObservedLive_PlaysFromTheBeginning()
        {
            var selector = new SpecterAnimationSelector();
            selector.TryGetChange(SpecterStateType.Recuperacion, Vector2.down, 0.3f, out _);

            selector.TryGetChange(SpecterStateType.Muerte, Vector2.down, 1f, out SpecterAnimationCommand command);

            Assert.That(command.EntryNormalizedTime, Is.EqualTo(0f));
        }

        [TestCase(SpecterStateType.Detonacion)]
        [TestCase(SpecterStateType.Desvanecimiento)]
        [TestCase(SpecterStateType.Reaparicion)]
        public void Selector_TimedOneShot_EntersAtTheReplicatedStateProgress(SpecterStateType state)
        {
            // The clip spans the state time, so seeking to the timer progress keeps both ends in sync,
            // whether the state is observed live or first seen mid-way after a restore.
            var firstObservation = new SpecterAnimationSelector();
            var live = new SpecterAnimationSelector();
            live.TryGetChange(SpecterStateType.Reposo, Vector2.down, 0f, out _);

            firstObservation.TryGetChange(state, Vector2.down, 0.6f, out SpecterAnimationCommand restored);
            live.TryGetChange(state, Vector2.down, 0.05f, out SpecterAnimationCommand entered);

            Assert.That(restored.EntryNormalizedTime, Is.EqualTo(0.6f));
            Assert.That(entered.EntryNormalizedTime, Is.EqualTo(0.05f));
        }

        [TestCase(SpecterStateType.Reposo)]
        [TestCase(SpecterStateType.Persecucion)]
        [TestCase(SpecterStateType.Canalizacion)]
        [TestCase(SpecterStateType.Recuperacion)]
        public void Selector_LoopsAndTheCanalizationIntro_StartAtTheirFirstFrame(SpecterStateType state)
        {
            var selector = new SpecterAnimationSelector();

            selector.TryGetChange(state, Vector2.down, 0.7f, out SpecterAnimationCommand command);

            Assert.That(command.EntryNormalizedTime, Is.EqualTo(0f));
        }

        private static Vector2 DirectionAt(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        }
    }
}

using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>
    /// Tracks the presented Specter animation and reports only real changes, so the presenter never
    /// restarts a clip every frame. Reads replicated state and facing only; never writes simulation state.
    /// </summary>
    public sealed class SpecterAnimationSelector
    {
        // Same flicker guard idea as the character facing (TASK-317): keep the bucket near its boundary.
        private const float DirectionHysteresisDegrees = 10f;

        private bool _hasCurrent;
        private SpecterAnimation _animation;
        private CharacterVisualDirection _direction;

        public void Reset() => _hasCurrent = false;

        /// <param name="stateProgress">Replicated progress of the current timed state, 0 to 1.</param>
        public bool TryGetChange(SpecterStateType state, Vector2 facing, float stateProgress, out SpecterAnimationCommand command)
        {
            SpecterAnimation animation = SpecterAnimationRules.Resolve(state);
            CharacterVisualDirection direction = ResolveDirection(animation, facing);

            if (_hasCurrent && animation == _animation && direction == _direction)
            {
                command = default;
                return false;
            }

            bool isFirstObservation = !_hasCurrent;
            bool restart = isFirstObservation || animation != _animation;
            float entry = SpecterAnimationRules.GetEntryNormalizedTime(animation, isFirstObservation, stateProgress);
            _hasCurrent = true;
            _animation = animation;
            _direction = direction;
            command = new SpecterAnimationCommand(SpecterAnimationRules.GetStateName(animation, direction), restart, entry);
            return true;
        }

        private CharacterVisualDirection ResolveDirection(SpecterAnimation animation, Vector2 facing)
        {
            if (!SpecterAnimationRules.IsDirectional(animation))
            {
                // Non-directional animations ignore facing so a turn never replays them.
                return _hasCurrent ? _direction : CharacterVisualDirection.South;
            }

            return _hasCurrent
                ? CharacterVisualDirectionResolver.ResolveWithHysteresis(facing, _direction, DirectionHysteresisDegrees, Vector2.down)
                : CharacterVisualDirectionResolver.Resolve(facing, Vector2.down);
        }
    }
}

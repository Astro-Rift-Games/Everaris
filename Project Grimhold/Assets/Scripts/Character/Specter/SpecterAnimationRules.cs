namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>
    /// Pure mapping from the replicated Specter state and visual direction to its Animator state (TASK-361).
    /// Animator states are named "&lt;Animation&gt;_&lt;Direction&gt;" (for example "Chase_NE"); Death has one state.
    /// </summary>
    public static class SpecterAnimationRules
    {
        public const string DeathStateName = "Death";

        public static SpecterAnimation Resolve(SpecterStateType state) => state switch
        {
            SpecterStateType.Reposo => SpecterAnimation.Idle,
            SpecterStateType.Persecucion => SpecterAnimation.Chase,
            SpecterStateType.Canalizacion => SpecterAnimation.Canalization,
            SpecterStateType.Detonacion => SpecterAnimation.Detonation,
            SpecterStateType.Recuperacion => SpecterAnimation.Recovery,
            SpecterStateType.Desvanecimiento => SpecterAnimation.Disappearance,
            SpecterStateType.Reaparicion => SpecterAnimation.Reappearance,
            SpecterStateType.Muerte => SpecterAnimation.Death,
            _ => SpecterAnimation.Hidden
        };

        public static bool IsDirectional(SpecterAnimation animation) =>
            animation != SpecterAnimation.Hidden && animation != SpecterAnimation.Death;

        /// <summary>Animator state to play, or null when the animation draws nothing.</summary>
        public static string GetStateName(SpecterAnimation animation, CharacterVisualDirection direction)
        {
            if (animation == SpecterAnimation.Hidden) return null;
            if (animation == SpecterAnimation.Death) return DeathStateName;
            return animation + "_" + GetDirectionSuffix(direction);
        }

        /// <summary>
        /// Normalized time at which a newly selected animation starts. Timed one-shots span their state time, so
        /// they follow the replicated timer progress; a death first seen after a restore or a late join shows the
        /// collapsed body instead of replaying; loops and the Canalization intro start at their first frame.
        /// </summary>
        public static float GetEntryNormalizedTime(SpecterAnimation animation, bool isFirstObservation, float stateProgress)
        {
            switch (animation)
            {
                case SpecterAnimation.Detonation:
                case SpecterAnimation.Disappearance:
                case SpecterAnimation.Reappearance:
                    return stateProgress < 0f ? 0f : stateProgress > 1f ? 1f : stateProgress;
                case SpecterAnimation.Death:
                    return isFirstObservation ? 1f : 0f;
                default:
                    return 0f;
            }
        }

        public static string GetDirectionSuffix(CharacterVisualDirection direction) => direction switch
        {
            CharacterVisualDirection.North => "N",
            CharacterVisualDirection.NorthEast => "NE",
            CharacterVisualDirection.NorthWest => "NW",
            CharacterVisualDirection.SouthEast => "SE",
            CharacterVisualDirection.SouthWest => "SW",
            _ => "S"
        };
    }
}

namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>What the Specter body must show after a presentation change (TASK-361).</summary>
    public readonly struct SpecterAnimationCommand
    {
        public SpecterAnimationCommand(string stateName, bool restartFromBeginning, float entryNormalizedTime)
        {
            StateName = stateName;
            RestartFromBeginning = restartFromBeginning;
            EntryNormalizedTime = entryNormalizedTime;
        }

        /// <summary>Where a restarted animation enters; ignored when only the direction changed.</summary>
        public float EntryNormalizedTime { get; }

        /// <summary>Animator state to play; null when the body is hidden.</summary>
        public string StateName { get; }

        public bool Visible => StateName != null;

        /// <summary>False when only the direction changed, so the new direction keeps the current playback phase.</summary>
        public bool RestartFromBeginning { get; }
    }
}

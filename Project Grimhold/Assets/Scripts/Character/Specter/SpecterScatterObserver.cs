namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>
    /// Pure observer of the replicated absorbed physical hit count (ART-32 Dispersión, TASK-361). The first valid
    /// sample is only a baseline (spawn, late join, Host Migration restore), each newer count scatters once, and a
    /// lower count (a restored snapshot) becomes the new baseline without scattering.
    /// </summary>
    public sealed class SpecterScatterObserver
    {
        /// <summary>Overlay Animator state that draws nothing.</summary>
        public const string EmptyStateName = "Empty";
        /// <summary>Overlay Animator state that plays the Wraith-Scatter sheet once.</summary>
        public const string ScatterStateName = "Scatter";

        private int _lastCount;
        private bool _hasBaseline;

        public void Reset() => _hasBaseline = false;

        /// <param name="isValid">The Specter is spawned and readable; otherwise <paramref name="absorbedHitCount"/> is ignored.</param>
        public bool Observe(bool isValid, int absorbedHitCount)
        {
            if (!isValid) return false;

            if (!_hasBaseline)
            {
                _hasBaseline = true;
                _lastCount = absorbedHitCount;
                return false;
            }

            bool scatters = absorbedHitCount > _lastCount;
            _lastCount = absorbedHitCount;
            return scatters;
        }
    }
}

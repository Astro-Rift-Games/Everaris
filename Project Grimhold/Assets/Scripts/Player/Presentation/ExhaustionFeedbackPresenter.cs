using UnityEngine;

/// <summary>
/// "Heavy breathing" overlay shown on every peer while a player is exhausted: a deliberate combat tell, so a proxy
/// sees an enemy that cannot sprint or spend stamina. Placeholder art is a small looping ParticleSystem above the head.
/// </summary>
/// <remarks>
/// Presentation only (PlayerMovementArchitecture sections 5.4, 17 and 18). It reads the replicated exhaustion through
/// <see cref="IPlayerPresentationState.IsExhausted"/> in <c>LateUpdate</c>, so resimulated ticks that are never
/// rendered cannot start or restart it, and writes nothing but the overlay's active state and its particle system.
/// See <see cref="ExhaustionFeedbackRules"/> for why the tell is level based (a player already exhausted on first sight
/// shows the steady state; there is never a one-shot burst) and hidden while unreadable, downed or dead.
///
/// Swapping the placeholder for final art needs no code: put a sprite animation on <c>_overlay</c> (or replace its
/// children), leave <c>_particles</c> empty or point it at a remaining system, register every new Renderer in
/// <c>EntityVisibilityPresenter._renderers</c> (fog hides the tell with the player), and keep the overlay inactive in
/// the prefab. The presenter activates it while exhausted, keeps it active for <c>_fadeOutSeconds</c> after recovery
/// (let the art fade itself within that window) and deactivates it.
/// </remarks>
[DisallowMultipleComponent]
public sealed class ExhaustionFeedbackPresenter : MonoBehaviour
{
    [Header("Rig")]
    [Tooltip("Child object toggled by the presenter (never the network root). Keep it inactive in the prefab.")]
    [SerializeField] private GameObject _overlay;
    [Tooltip("Optional looping ParticleSystem on or under the overlay: played while exhausted, emission stopped on recovery. Leave empty for sprite-animation art.")]
    [SerializeField] private ParticleSystem _particles;

    [Header("Fade")]
    [Tooltip("Seconds the overlay stays active after recovery so the last puffs fade out; 0 hides it at once.")]
    [SerializeField, Min(0f)] private float _fadeOutSeconds = 0.3f;

    private IPlayerPresentationState _presentationState;
    private NetworkPlayerPresentationState _networkPresentationState;
    private ExhaustionFeedbackFade _fade;
    private ExhaustionFeedbackPhase _applied;
    private bool _initialized;

    internal ExhaustionFeedbackPhase Phase => _fade.Phase;

    private void OnEnable() => InitializePresentation();

    private void OnDisable() => ReleasePresentation();

    private void LateUpdate() => Step(Time.deltaTime);

    /// <summary>Binds externally owned preview state; the presenter never disposes the supplied state.</summary>
    internal void BindPresentationState(IPlayerPresentationState state)
    {
        if (state == null) throw new System.ArgumentNullException(nameof(state));
        _networkPresentationState?.Dispose();
        _networkPresentationState = null;
        _presentationState = state;
    }

    /// <summary>Validates the rig and hides the overlay; callable without Unity callbacks for previews and tests.</summary>
    internal void InitializePresentation()
    {
        if (_overlay == null || _overlay == gameObject || !_overlay.transform.IsChildOf(transform))
        {
            Debug.LogError(
                "ExhaustionFeedbackPresenter requires an overlay child of this object (never the network root).", this);
            enabled = false;
            return;
        }

        if (_presentationState == null)
        {
            _networkPresentationState = NetworkPlayerPresentationState.ForExhaustionFeedback(this);
            _presentationState = _networkPresentationState;
        }

        _initialized = true;
        _fade.Reset();
        _applied = ExhaustionFeedbackPhase.Breathing; // forces the first Apply to write the hidden rest state
        Apply(ExhaustionFeedbackPhase.Hidden);
    }

    /// <summary>Hides the overlay and releases the state; callable without Unity callbacks for previews and tests.</summary>
    internal void ReleasePresentation()
    {
        if (_initialized)
        {
            _fade.Reset();
            Apply(ExhaustionFeedbackPhase.Hidden);
        }

        _initialized = false;
        if (_networkPresentationState != null)
        {
            _networkPresentationState.Dispose();
            _networkPresentationState = null;
            _presentationState = null;
        }
    }

    /// <summary>One rendered frame: observe the exhaustion state and apply the resulting overlay phase.</summary>
    internal void Step(float deltaTime)
    {
        if (!_initialized || _presentationState == null)
        {
            return;
        }

        ExhaustionFeedbackTarget target = ExhaustionFeedbackRules.Resolve(_presentationState);
        Apply(_fade.Step(target, deltaTime, _fadeOutSeconds));
    }

    private void Apply(ExhaustionFeedbackPhase phase)
    {
        if (phase == _applied)
        {
            return;
        }

        _applied = phase;
        switch (phase)
        {
            case ExhaustionFeedbackPhase.Breathing:
                // Play() does nothing on an inactive object, so activate first.
                _overlay.SetActive(true);
                if (_particles != null) _particles.Play(true);
                break;
            case ExhaustionFeedbackPhase.FadingOut:
                if (_particles != null) _particles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                break;
            default:
                if (_particles != null) _particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                _overlay.SetActive(false);
                break;
        }
    }
}

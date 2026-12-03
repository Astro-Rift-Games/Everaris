using UnityEngine;

/// <summary>
/// Observa el estado del personaje jugador (PlayerCharacter) para reproducir efectos de sonido
/// de daño (TakeDamage), muerte (Death) y locomoción (Step) sin acoplarse a la simulación ni a la red.
/// </summary>
[DisallowMultipleComponent]
public class PlayerAudioPresenter : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField]
    private CharacterBase _characterBase;

    [SerializeField]
    private MonoBehaviour _movementStateSource;

    [Header("Configuration")]
    [SerializeField]
    private PlayerAudioConfig _audioConfig;

    [Header("Movement Configuration")]
    [SerializeField]
    [Tooltip("Habilita la reproducción de pasos basada en temporizador en LateUpdate. Desmarcar si se usan AnimationEvents para evitar sonidos duplicados.")]
    private bool _enableTimerFootsteps = false;

    [SerializeField, Min(0.1f)]
    [Tooltip("Intervalo en segundos entre cada sonido de paso mientras el jugador se desplaza (solo si _enableTimerFootsteps está activo).")]
    private float _stepInterval = 0.35f;

    [SerializeField, Min(0.1f)]
    [Tooltip("Walk speed (units/second) at which _stepInterval applies. Faster observed speed shortens the interval proportionally.")]
    private float _referenceSpeed = FootstepCadenceRules.DefaultReferenceSpeed;

    private IMovementState _movementState;
    private IElevationProvider _elevationProvider;
    private readonly HealthAudioObserver _healthObserver = new();
    private float _stepTimer;
    private ObservedMotion _motion;

    private void Awake()
    {
        CacheDependencies();
    }

    private void OnEnable()
    {
        CacheDependencies();
        InitializeHealthTracking();
        _stepTimer = 0f;
        _motion.Reset();
    }

    private void OnDisable()
    {
        _healthObserver.Reset();
    }

    /// <summary>
    /// Reproduce cualquier sonido configurado en el PlayerAudioConfig mediante su clave (ej: AudioKeys.Step, AudioKeys.TakeDamage).
    /// Útil para llamadas directas desde listeners de eventos de animación (AnimationEvents).
    /// </summary>
    public void PlayAudio(string soundKey)
    {
        if (AudioManager.Instance == null || _audioConfig == null || string.IsNullOrEmpty(soundKey))
        {
            return;
        }

        if (_audioConfig.TryGetClip(soundKey, out CustomClip clip))
        {
            byte floor = _elevationProvider != null ? _elevationProvider.FloorIndex : (byte)0;
            ElevationBand band = _elevationProvider != null ? _elevationProvider.EffectiveBand : ElevationBand.Base;
            AudioManager.Instance.PlaySfxAtElevation(in clip, transform.position, floor, band, spatial: SfxSpatialMode.Default);
        }
    }

    private void CacheDependencies()
    {
        if (_characterBase == null)
        {
            _characterBase = GetComponentInParent<CharacterBase>();
        }

        if (_movementStateSource != null)
        {
            _movementState = _movementStateSource as IMovementState;
        }

        if (_movementState == null)
        {
            _movementState = GetComponentInParent<IMovementState>();
        }

        if (_elevationProvider == null)
        {
            _elevationProvider = GetComponentInParent<IElevationProvider>();
        }
    }

    private void LateUpdate()
    {
        // Sampled every frame, even when audio is skipped below, so a resumed observation never sees a stale position.
        float observedSpeed = SampleObservedPlanarSpeed(Time.deltaTime);

        if (_characterBase == null || _audioConfig == null) return;

        // La observación continúa aunque no exista AudioManager (PlayAudio lo omite) para no reproducir daño "atrasado".
        HealthAudioCue cue = ObserveHealth();
        if (cue != HealthAudioCue.None)
        {
            PlayAudio(cue == HealthAudioCue.Death ? AudioKeys.Death : AudioKeys.TakeDamage);
        }

        if (!IsHealthReadable() || _healthObserver.IsDead) return;

        // Verificación de locomoción por temporizador (opcional si se usan AnimationEvents)
        string stepKey = PollTimerFootstep(_movementState != null && _movementState.IsMoving, Time.deltaTime, observedSpeed);
        if (stepKey != null)
        {
            PlayAudio(stepKey);
        }
    }

    /// <summary>
    /// Smoothed planar (X/Y) speed observed from the rendered position (<see cref="ObservedMotion"/>): measured over the
    /// time since the position last changed, so a render position that only changes on network ticks reads the same
    /// speed at any frame rate. Presentation only: it never reads or writes simulation state.
    /// The first sample after enabling reads as 0.
    /// </summary>
    internal float SampleObservedPlanarSpeed(float deltaTime)
    {
        Vector3 position = transform.position;
        _motion.Observe(new Vector2(position.x, position.y), deltaTime);
        return _motion.HasRecentMotion ? _motion.Speed : 0f;
    }

    /// <summary>
    /// Avanza el temporizador de pasos opcional (<c>_enableTimerFootsteps</c>) y devuelve la clave a reproducir,
    /// o null si no toca sonar. Se reinicia cuando el jugador no se desplaza.
    /// </summary>
    public string PollTimerFootstep(bool isMoving, float deltaTime)
    {
        return PollTimerFootstep(isMoving, deltaTime, _referenceSpeed);
    }

    /// <summary>
    /// Same as <see cref="PollTimerFootstep(bool, float)"/> but scales the interval with the observed planar speed
    /// (<see cref="FootstepCadenceRules"/>). Standing still, or a speed that is not plausible motion, resets the timer.
    /// </summary>
    public string PollTimerFootstep(bool isMoving, float deltaTime, float observedSpeed)
    {
        if (!_enableTimerFootsteps || !isMoving
            || !FootstepCadenceRules.TryResolveInterval(
                _stepInterval, _referenceSpeed, observedSpeed, FootstepCadenceRules.DefaultMinInterval, out float interval))
        {
            _stepTimer = 0f;
            return null;
        }

        // A timer armed at a slower cadence (walking) must not delay the first step after speeding up (sprint).
        _stepTimer = Mathf.Min(_stepTimer, interval) - deltaTime;
        if (_stepTimer > 0f) return null;

        _stepTimer = interval;
        return AudioKeys.Step;
    }

    private void InitializeHealthTracking()
    {
        _healthObserver.Reset();
        ObserveHealth();
    }

    private bool IsHealthReadable()
    {
        // CharacterBase.IsAlive devuelve true con un Object inválido, por eso no se lee salud/vida sin validar antes.
        return _characterBase != null && _characterBase.Object != null && _characterBase.Object.IsValid;
    }

    private HealthAudioCue ObserveHealth()
    {
        bool isValid = IsHealthReadable();
        return isValid
            ? _healthObserver.Observe(true, _characterBase.IsAlive, _characterBase.Health)
            : _healthObserver.Observe(false, false, 0f);
    }
}

using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEngine;

/// <summary>
/// Observa el estado de salud, inmunidad espectral, combate y locomoción de un enemigo para
/// disparar los eventos unificados de Wwise (<c>Enemy_Damage_Taken</c>, <c>Enemy_Damage_Immune</c>,
/// <c>Enemy_Death</c>, <c>Enemy_Attack</c>, <c>Enemy_Step</c>) con el Switch Group <c>EnemyType</c>,
/// sin interferir en la simulación ni enviar RPCs adicionales.
/// </summary>
[DisallowMultipleComponent]
public class EnemyAudioPresenter : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField]
    private CharacterBase _characterBase;

    [SerializeField]
    private MonoBehaviour _combatControllerSource;

    [SerializeField]
    private SpecterAIController _specterController;

    [Header("Configuration")]
    [SerializeField]
    private EnemyAudioConfig _audioConfig;

    [Header("Movement Configuration")]
    [SerializeField]
    [Tooltip("Habilita la reproducción de pasos basada en temporizador en LateUpdate. Desmarcar si se usan AnimationEvents para evitar sonidos duplicados.")]
    private bool _enableTimerFootsteps = false;

    [SerializeField, Min(0.1f)]
    [Tooltip("Intervalo en segundos entre cada sonido de paso mientras el enemigo se desplaza (solo si _enableTimerFootsteps está activo).")]
    private float _stepInterval = 0.35f;

    private ICombatController _combatController;
    private IMovementState _movementState;
    private IElevationProvider _elevationProvider;
    private readonly HealthAudioObserver _healthObserver = new();
    private readonly SpecterScatterObserver _scatterObserver = new();
    private IWwiseEnemyAudioSink _wwiseSinkOverride;
    private bool _isSubscribed;
    private float _stepTimer;

    private IWwiseEnemyAudioSink ActiveWwiseSink => _wwiseSinkOverride ?? WwiseEnemyAudioSink.Instance;

    internal void SetWwiseSinkOverride(IWwiseEnemyAudioSink sink) => _wwiseSinkOverride = sink;

    private void Awake()
    {
        CacheDependencies();
    }

    private void OnEnable()
    {
        CacheDependencies();
        Subscribe();
        InitializeObservers();
        _stepTimer = 0f;
    }

    private void OnDisable()
    {
        Unsubscribe();
        _healthObserver.Reset();
        _scatterObserver.Reset();
    }

    /// <summary>
    /// Reproduce un cue tipado de enemigo sin strings en runtime.
    /// </summary>
    public void PlayCue(EnemyAudioCue cue)
    {
        if (_audioConfig == null || cue == EnemyAudioCue.None)
        {
            return;
        }

        if (_audioConfig.TryResolveUnifiedEvent(cue, out uint eventId, out uint enemyTypeSwitchId))
        {
            PostWwiseEvent(eventId, WwiseIdHash.EnemyTypeSwitchGroupId, enemyTypeSwitchId, detached: cue == EnemyAudioCue.Death);
            return;
        }

        string fallbackKey = CueToLegacyKey(cue);
        if (fallbackKey != null)
        {
            PlayLegacyOrOverride(fallbackKey, detached: cue == EnemyAudioCue.Death);
        }
    }

    /// <summary>
    /// Compatibilidad para AnimationEvents que llaman por clave (ej: AudioKeys.Step, AudioKeys.Attack).
    /// </summary>
    public void PlayAudio(string soundKey)
    {
        if (_audioConfig == null || string.IsNullOrEmpty(soundKey))
        {
            return;
        }

        EnemyAudioCue cue = LegacyKeyToCue(soundKey);
        if (cue != EnemyAudioCue.None &&
            _audioConfig.TryResolveUnifiedEvent(cue, out uint eventId, out uint enemyTypeSwitchId))
        {
            PostWwiseEvent(eventId, WwiseIdHash.EnemyTypeSwitchGroupId, enemyTypeSwitchId, detached: cue == EnemyAudioCue.Death);
            return;
        }

        PlayLegacyOrOverride(soundKey, detached: string.Equals(soundKey, AudioKeys.Death, System.StringComparison.OrdinalIgnoreCase));
    }

    private void PlayLegacyOrOverride(string soundKey, bool detached)
    {
        if (_audioConfig.TryGetWwiseEventId(soundKey, out uint wwiseEventId))
        {
            PostWwiseEvent(wwiseEventId, WwiseIdHash.InvalidId, WwiseIdHash.InvalidId, detached);
            return;
        }

        if (AudioManager.Instance != null && _audioConfig.TryGetClip(soundKey, out CustomClip clip))
        {
            PlayClipAtElevation(in clip);
        }
    }

    private void PostWwiseEvent(uint eventId, uint switchGroupId, uint switchId, bool detached)
    {
        IWwiseEnemyAudioSink sink = ActiveWwiseSink;
        if (sink == null || eventId == WwiseIdHash.InvalidId)
        {
            return;
        }

        if (detached)
        {
            sink.PostEnemyDetachedEvent(eventId, switchGroupId, switchId, transform.position);
        }
        else
        {
            sink.PostEnemyEvent(eventId, switchGroupId, switchId, gameObject);
        }
    }

    private void PlayClipAtElevation(in CustomClip clip)
    {
        byte floor = _elevationProvider != null ? _elevationProvider.FloorIndex : (byte)0;
        ElevationBand band = _elevationProvider != null ? _elevationProvider.EffectiveBand : ElevationBand.Base;
        AudioManager.Instance.PlaySfxAtElevation(in clip, transform.position, floor, band, spatial: SfxSpatialMode.Default);
    }

    private void CacheDependencies()
    {
        if (_characterBase == null)
        {
            _characterBase = GetComponentInParent<CharacterBase>();
        }

        if (_combatControllerSource != null)
        {
            _combatController = _combatControllerSource as ICombatController;
        }

        if (_combatController == null)
        {
            _combatController = GetComponentInParent<ICombatController>();
        }

        if (_specterController == null)
        {
            _specterController = GetComponentInParent<SpecterAIController>();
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

    private void Subscribe()
    {
        if (_isSubscribed) return;

        if (_combatController != null)
        {
            _combatController.AttackPerformed += OnAttackPerformed;
            _isSubscribed = true;
        }
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed) return;

        if (_combatController != null)
        {
            _combatController.AttackPerformed -= OnAttackPerformed;
            _isSubscribed = false;
        }
    }

    private void OnAttackPerformed(AttackPerformedEvent attackEvent)
    {
        if (_audioConfig == null) return;

        if (attackEvent.AttackType == AttackType.Melee)
        {
            PlayCue(EnemyAudioCue.Attack);
        }
        else if (attackEvent.AttackType == AttackType.Ranged)
        {
            if (_audioConfig.TryResolveUnifiedEvent(EnemyAudioCue.Attack, out uint eventId, out uint enemyTypeSwitchId))
            {
                PostWwiseEvent(eventId, WwiseIdHash.EnemyTypeSwitchGroupId, enemyTypeSwitchId, detached: false);
            }
            else
            {
                PlayLegacyOrOverride(AudioKeys.Shoot, detached: false);
            }
        }
    }

    private void LateUpdate()
    {
        if (_characterBase == null || _audioConfig == null) return;

        HealthAudioCue cue = ObserveHealth();
        if (cue != HealthAudioCue.None)
        {
            PlayCue(cue == HealthAudioCue.Death ? EnemyAudioCue.Death : EnemyAudioCue.DamageTaken);
        }

        if (ObserveSpecterImmuneHit())
        {
            PlayCue(EnemyAudioCue.DamageImmune);
        }

        if (!IsHealthReadable() || _healthObserver.IsDead) return;

        if (_enableTimerFootsteps && _movementState != null && _movementState.IsMoving)
        {
            _stepTimer -= Time.deltaTime;
            if (_stepTimer <= 0f)
            {
                _stepTimer = _stepInterval;
                PlayCue(EnemyAudioCue.Step);
            }
        }
        else
        {
            _stepTimer = 0f;
        }
    }

    internal bool ObserveSpecterImmuneHit()
    {
        if (_specterController == null)
        {
            return false;
        }

        bool isReadable = _specterController.Object != null && _specterController.Object.IsValid;
        return _scatterObserver.Observe(isReadable, isReadable ? _specterController.AbsorbedPhysicalHitCount : 0);
    }

    private void InitializeObservers()
    {
        _healthObserver.Reset();
        ObserveHealth();
        _scatterObserver.Reset();
        ObserveSpecterImmuneHit();
    }

    private bool IsHealthReadable()
    {
        return _characterBase != null && _characterBase.Object != null && _characterBase.Object.IsValid;
    }

    private HealthAudioCue ObserveHealth()
    {
        bool isValid = IsHealthReadable();
        return isValid
            ? _healthObserver.Observe(true, _characterBase.IsAlive, _characterBase.Health)
            : _healthObserver.Observe(false, false, 0f);
    }

    private static EnemyAudioCue LegacyKeyToCue(string key)
    {
        if (string.Equals(key, AudioKeys.Step, System.StringComparison.OrdinalIgnoreCase)) return EnemyAudioCue.Step;
        if (string.Equals(key, AudioKeys.Attack, System.StringComparison.OrdinalIgnoreCase) ||
            string.Equals(key, AudioKeys.Shoot, System.StringComparison.OrdinalIgnoreCase)) return EnemyAudioCue.Attack;
        if (string.Equals(key, AudioKeys.TakeDamage, System.StringComparison.OrdinalIgnoreCase)) return EnemyAudioCue.DamageTaken;
        if (string.Equals(key, AudioKeys.Death, System.StringComparison.OrdinalIgnoreCase)) return EnemyAudioCue.Death;
        return EnemyAudioCue.None;
    }

    private static string CueToLegacyKey(EnemyAudioCue cue) => cue switch
    {
        EnemyAudioCue.Step => AudioKeys.Step,
        EnemyAudioCue.Attack => AudioKeys.Attack,
        EnemyAudioCue.DamageTaken => AudioKeys.TakeDamage,
        EnemyAudioCue.Death => AudioKeys.Death,
        _ => null
    };
}

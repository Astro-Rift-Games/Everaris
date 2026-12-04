using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;

/// <summary>
/// Plays a short local death effect for an enemy: undead dissolve into ash, slimes burst into a splash.
/// Observes the replicated health in the presentation layer (same pattern as <see cref="CharacterDamageParticlePresenter"/>),
/// so it runs on host, clients and proxies without any simulation side effect. The corpse and its loot container stay
/// as they are; the effect is additive. It never plays for an enemy found already dead (late join, Host Migration restore)
/// nor for one the local viewer does not see.
/// </summary>
[DisallowMultipleComponent]
public sealed class EnemyDeathVfxPresenter : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField]
    private CharacterBase _characterBase;

    [SerializeField]
    [Tooltip("Visibility companion of this enemy. When missing the enemy is treated as always visible.")]
    private EntityVisibilityPresenter _visibility;

    [Header("Configuration")]
    [SerializeField]
    private EnemyDeathVfxFamily _family = EnemyDeathVfxFamily.Unknown;

    [SerializeField]
    [Tooltip("Ash dissolve for undead. Child of this enemy, Stop Action None, not looping. Keep it short and low contrast.")]
    private ParticleSystem _ashParticles;

    [SerializeField]
    [Tooltip("Splash for slimes. Child of this enemy, Stop Action None, not looping. Keep it short and low contrast.")]
    private ParticleSystem _splashParticles;

    private readonly HealthAudioObserver _healthObserver = new HealthAudioObserver();

    private void Awake()
    {
        if (_characterBase == null)
        {
            _characterBase = GetComponentInParent<CharacterBase>();
        }

        if (_visibility == null)
        {
            _visibility = GetComponentInParent<EntityVisibilityPresenter>();
        }
    }

    private void OnEnable()
    {
        _healthObserver.Reset();
    }

    private void OnDisable()
    {
        _healthObserver.Reset();
        StopAndClear(_ashParticles);
        StopAndClear(_splashParticles);
    }

    private void LateUpdate()
    {
        if (_characterBase == null)
        {
            return;
        }

        // CharacterBase.IsAlive is true for an invalid Object, so validity is checked before reading health.
        bool isValid = _characterBase.Object != null && _characterBase.Object.IsValid;
        HealthAudioCue cue = isValid
            ? _healthObserver.Observe(true, _characterBase.IsAlive, _characterBase.Health)
            : _healthObserver.Observe(false, false, 0f);

        if (cue != HealthAudioCue.Death)
        {
            return;
        }

        EnemyDeathVfxStyle style = EnemyDeathVfxRules.StyleFor(_family);
        float alpha = _visibility != null ? _visibility.AppliedAlpha : 1f;
        if (!EnemyDeathVfxRules.ShouldPlay(cue, style, EnemyDeathVfxRules.IsVisible(alpha)))
        {
            return;
        }

        ParticleSystem particles = style == EnemyDeathVfxStyle.AshDissolve ? _ashParticles : _splashParticles;
        ParticleEffectPlayer.PlayInPlace(particles, transform.position);
    }

    private static void StopAndClear(ParticleSystem particles)
    {
        if (particles != null)
        {
            particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }
}

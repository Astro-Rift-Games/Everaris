using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Local-view glow that signals a direct interaction is available. Presentation only: it reads availability
/// and the local player position through explicit setters and never reads or writes authoritative state.
/// It fails closed: availability defaults to false, so the glow stays hidden until a presentation owner calls both
/// <see cref="SetLocalPlayer"/> and <see cref="SetInteractionAvailable"/>. There is no generic per-interactable
/// availability query (<c>IInteractable.CanInteract</c> needs an <c>InteractionRequest</c> and is simulation-facing),
/// so an opened or looted interactable must be reported unavailable by its owner.
/// Vases and barrels keep <c>_glowEnabled</c> off or do not carry the component.
/// </summary>
[DisallowMultipleComponent]
public sealed class InteractableGlowPresenter : MonoBehaviour
{
    [Header("Config")]
    [SerializeField] private bool _glowEnabled = true;
    [SerializeField] private Color _glowColor = new(1f, 0.82f, 0.45f, 1f);
    [SerializeField, Min(0.01f)] private float _minIntensity = 0.35f;
    [SerializeField, Min(0.01f)] private float _maxIntensity = 1f;
    [SerializeField, Min(0.05f)] private float _pulsePeriodSeconds = 1.6f;
    [SerializeField, Min(0f), Tooltip("Reveal radius while a lit prop illuminates this interactable.")]
    private float _litRevealRadius = 6f;
    [SerializeField, Min(0f), Tooltip("Reveal radius in darkness, when no light prop reaches it.")]
    private float _darkRevealRadius = 2.5f;

    [Header("Targets")]
    [SerializeField, Tooltip("Optional additive glow sprite; alpha follows the pulse.")]
    private SpriteRenderer _glowSprite;
    [SerializeField, Tooltip("Optional local Light2D; intensity follows the pulse.")]
    private Light2D _glowLight;

    [Header("Lit context")]
    [SerializeField, Tooltip("Light props that illuminate this interactable. Empty means it is treated as dark.")]
    private DungeonLightProp[] _illuminatingProps;

    private Transform _localPlayer;
    private bool _isInteractionAvailable;
    private bool _wasVisible;

    /// <summary>Local player transform; null (no local player) keeps the glow hidden.</summary>
    public void SetLocalPlayer(Transform localPlayer)
    {
        _localPlayer = localPlayer;
    }

    /// <summary>Whether a direct interaction is currently available on this interactable.</summary>
    public void SetInteractionAvailable(bool isAvailable)
    {
        _isInteractionAvailable = isAvailable;
    }

    private void Awake()
    {
        if (_glowSprite == null && _glowLight == null)
        {
            Debug.LogError($"{nameof(InteractableGlowPresenter)} has no glow sprite or light assigned.", this);
        }

        ApplyVisible(false, 0f);
    }

    private void OnDisable()
    {
        ApplyVisible(false, 0f);
    }

    private void Update()
    {
        float distance = _localPlayer != null
            ? Vector2.Distance(transform.position, _localPlayer.position)
            : -1f;

        bool visible = InteractableGlowRules.IsGlowVisible(
            _glowEnabled,
            _isInteractionAvailable,
            IsLit(),
            distance,
            _litRevealRadius,
            _darkRevealRadius);

        if (!visible)
        {
            if (_wasVisible)
            {
                ApplyVisible(false, 0f);
            }

            return;
        }

        float intensity = InteractableGlowRules.EvaluatePulse(
            Time.time,
            _minIntensity,
            _maxIntensity,
            _pulsePeriodSeconds);
        ApplyVisible(true, intensity);
    }

    private bool IsLit()
    {
        if (_illuminatingProps == null)
        {
            return false;
        }

        for (int index = 0; index < _illuminatingProps.Length; index++)
        {
            DungeonLightProp prop = _illuminatingProps[index];
            if (prop != null && prop.isActiveAndEnabled && !prop.IsExtinguished)
            {
                return true;
            }
        }

        return false;
    }

    private void ApplyVisible(bool visible, float intensity)
    {
        _wasVisible = visible;

        if (_glowSprite != null)
        {
            _glowSprite.enabled = visible;
            if (visible)
            {
                Color color = _glowColor;
                color.a = Mathf.Clamp01(_glowColor.a * intensity);
                _glowSprite.color = color;
            }
        }

        if (_glowLight != null)
        {
            _glowLight.enabled = visible;
            if (visible)
            {
                _glowLight.color = _glowColor;
                _glowLight.intensity = intensity;
            }
        }
    }
}

#if UNITY_EDITOR || DEVELOPMENT_BUILD
using Fusion;
using TMPro;
using UnityEngine;

/// <summary>
/// Interactable pedestal button in CatacombsElevationTest that triggers QA actions on
/// <see cref="GunRangeSceneController"/> via the real Fusion interaction pipeline (F key).
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(Collider2D))]
[RequireComponent(typeof(InteractionPromptMetadata))]
[RequireComponent(typeof(WorldObjectElevation))]
public sealed class GunRangeButtonInteractable : NetworkBehaviour, IInteractable
{
    private const float PulseDurationSeconds = 0.25f;

    [SerializeField] private GunRangeInteractableAction _action;
    [SerializeField] private GunRangeSceneController _controller;
    [SerializeField] private float _cooldownSeconds = GunRangeButtonRules.DefaultCooldownSeconds;
    [SerializeField] private SpriteRenderer _pedestalRenderer;
    [SerializeField] private Color _baseColor = new Color(0.25f, 0.65f, 0.9f, 1f);
    [SerializeField] private Color _pulseColor = Color.white;
    [SerializeField] private TMP_FontAsset _labelFont;

    [Networked] private int ActivationCount { get; set; }

    private Collider2D[] _colliders;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;
    private float _lastTriggeredTime = -10f;
    private int _lastObservedActivationCount;
    private float _pulseRemaining;
    private TMP_Text _worldLabel;
    private bool _lastMusicMuted;

    public GunRangeInteractableAction Action => _action;
    public GunRangeSceneController Controller => _controller;

    public new EntityId Id => Object != null && Object.IsValid
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    public void ConfigureInEditor(
        GunRangeInteractableAction action,
        GunRangeSceneController controller,
        SpriteRenderer pedestalRenderer,
        Color baseColor,
        TMP_FontAsset labelFont)
    {
        _action = action;
        _controller = controller;
        _pedestalRenderer = pedestalRenderer;
        _baseColor = baseColor;
        _labelFont = labelFont;

        if (_pedestalRenderer != null)
        {
            _pedestalRenderer.color = _baseColor;
        }
    }

    private void Awake()
    {
        _colliders = GetComponentsInChildren<Collider2D>(true);
        if (_pedestalRenderer == null)
        {
            _pedestalRenderer = GetComponentInChildren<SpriteRenderer>(true);
        }
    }

    public override void Spawned()
    {
        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _registeredId = Id;
        _isRegistered = _registry != null && _registry.TryRegisterEntity(_registeredId, this, _colliders);
        if (!_isRegistered)
        {
            Debug.LogError($"{nameof(GunRangeButtonInteractable)} requires an EntityRegistry.", this);
        }

        _lastObservedActivationCount = ActivationCount;
        if (_pedestalRenderer != null)
        {
            _pedestalRenderer.color = _baseColor;
        }

        _worldLabel = GunRangeWorldLabel.Create(
            transform,
            "ButtonWorldLabel",
            new Vector3(0f, 1.35f, 0f),
            GunRangeButtonRules.GetDefaultWorldLabel(_action),
            _labelFont,
            fontSize: 2.7f,
            color: Color.white,
            maxWidth: 6.5f);
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        Unregister();
    }

    private void OnDestroy()
    {
        Unregister();
    }

    public bool CanInteract(in InteractionRequest request)
    {
        return _isRegistered && request.InteractorId.Value != 0 && request.TargetId == Id;
    }

    public InteractionResult Interact(in InteractionRequest request)
    {
        if (!CanInteract(request))
        {
            return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        if (!HasStateAuthority)
        {
            return InteractionResult.Rejected(InteractionFailureReason.MissingStateAuthority);
        }

        if (!GunRangeButtonRules.CanTrigger(Time.unscaledTime, _lastTriggeredTime, _cooldownSeconds))
        {
            return InteractionResult.Rejected(InteractionFailureReason.InteractionDisabled);
        }

        _lastTriggeredTime = Time.unscaledTime;
        ActivationCount++;

        if (_controller != null)
        {
            _controller.ExecuteAction(_action, request.InteractorId, this);
        }

        return InteractionResult.Succeeded(isConsumed: false);
    }

    public override void Render()
    {
        if (_action == GunRangeInteractableAction.ToggleMusicMute && _controller != null)
        {
            bool muted = _controller.IsMusicMuted;
            if (muted != _lastMusicMuted)
            {
                _lastMusicMuted = muted;
                UpdateWorldLabel(GunRangeButtonRules.GetDefaultWorldLabel(_action, muted));
            }
        }

        int current = ActivationCount;
        if (current != _lastObservedActivationCount)
        {
            _lastObservedActivationCount = current;
            _pulseRemaining = PulseDurationSeconds;
        }

        if (_pedestalRenderer != null)
        {
            if (_pulseRemaining > 0f)
            {
                _pulseRemaining = Mathf.Max(0f, _pulseRemaining - Time.deltaTime);
                float t = _pulseRemaining / PulseDurationSeconds;
                _pedestalRenderer.color = Color.Lerp(_baseColor, _pulseColor, t);
            }
            else if (_pedestalRenderer.color != _baseColor)
            {
                _pedestalRenderer.color = _baseColor;
            }
        }
    }

    public void UpdateWorldLabel(string text)
    {
        GunRangeWorldLabel.SetText(_worldLabel, text);
    }

    private void Unregister()
    {
        if (_isRegistered && _registry != null)
        {
            _registry.TryUnregisterEntity(_registeredId, this);
        }

        _isRegistered = false;
        _registry = null;
    }
}
#endif

using Fusion;
using UnityEngine;

/// <summary>
/// Local presentation of a breakable's damage and destruction. While the breakable is alive and
/// damaged, the intact renderer shows the cracked sprite. When this peer observes
/// <see cref="BreakableObject.IsDestroyed"/> turning true, two remains renderers play the
/// explosion frames once, in lockstep, and hold the last frame as the remains: the base renderer
/// (the stump, sorted like the intact jar) and the shards renderer (flying and landed shards,
/// sorted on the floor so they lie under walls). A breakable that spawns already
/// damaged or already destroyed (late join, Host Migration restore) shows that state directly.
/// It only assigns sprites: colliders, registration, loot and renderer visibility stay owned by
/// <see cref="BreakableObject"/>.
/// </summary>
[DisallowMultipleComponent]
public sealed class BreakableDestructionPresenter : NetworkBehaviour
{
    [SerializeField] private BreakableObject _breakable;
    [SerializeField] private SpriteRenderer _intactRenderer;
    [SerializeField, Tooltip("Base/stump of the explosion, sorted like the intact renderer.")]
    private SpriteRenderer _remainsRenderer;
    [SerializeField, Tooltip("Shards and dust of the explosion, sorted on the floor.")]
    private SpriteRenderer _shardsRenderer;
    [SerializeField] private Sprite _intactSprite;
    [SerializeField] private Sprite _crackedSprite;
    [SerializeField] private Sprite[] _baseFrames;
    [SerializeField] private Sprite[] _shardFrames;
    [SerializeField, Tooltip("Seconds each explosion frame is shown; one entry per frame, shared by both renderers.")]
    private float[] _explosionDurations;

    private readonly BreakableDestructionPresentationState _state = new();
    private bool _configurationValid;
    private bool _initialized;

    public bool IsPlaying => isActiveAndEnabled && _configurationValid && _initialized && _state.IsPlaying;

    private void Awake()
    {
        _configurationValid = _breakable != null && _intactRenderer != null &&
            _remainsRenderer != null && _shardsRenderer != null &&
            _intactRenderer != _remainsRenderer && _intactRenderer != _shardsRenderer &&
            _remainsRenderer != _shardsRenderer && _intactSprite != null && _crackedSprite != null &&
            _baseFrames != null && _baseFrames.Length > 0 &&
            _shardFrames != null && _shardFrames.Length == _baseFrames.Length &&
            _explosionDurations != null && _explosionDurations.Length == _baseFrames.Length;
        if (_configurationValid)
        {
            for (int index = 0; index < _baseFrames.Length; index++)
            {
                if (_baseFrames[index] == null || _shardFrames[index] == null || !(_explosionDurations[index] > 0f))
                {
                    _configurationValid = false;
                    break;
                }
            }
        }

        if (!_configurationValid)
        {
            Debug.LogError($"{nameof(BreakableDestructionPresenter)} has invalid serialized presentation configuration.", this);
            return;
        }

        ApplyExplosionFrame(0);
    }

    public override void Spawned()
    {
        if (!_configurationValid)
        {
            return;
        }

        // Seeds from replicated state so a late join or restored breakable shows its current look.
        _state.Initialize(_breakable.IsDestroyed, IsDamaged());
        _initialized = true;
        ApplyLook();
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _state.Complete();
        _initialized = false;
    }

    private void LateUpdate()
    {
        if (!_configurationValid || !_initialized || _breakable.Object == null || !_breakable.Object.IsValid)
        {
            return;
        }

        if (_state.Observe(_breakable.IsDestroyed, IsDamaged()))
        {
            // The edge frame always shows the first explosion frame, whatever the frame time was.
            ApplyIntactLook();
            ApplyExplosionFrame(0);
            return;
        }

        ApplyIntactLook();
        ApplyExplosionFrame(_state.Advance(Time.unscaledDeltaTime, _explosionDurations));
    }

    private void OnDisable()
    {
        _state.Complete();
        if (_initialized && _configurationValid && _remainsRenderer != null && _shardsRenderer != null)
        {
            ApplyLook();
        }
    }

    private bool IsDamaged()
    {
        float health = _breakable.Health;
        return health > 0f && health < _breakable.MaximumHealth;
    }

    private void ApplyLook()
    {
        ApplyIntactLook();
        ApplyExplosionFrame(_state.Advance(0f, _explosionDurations));
    }

    private void ApplyIntactLook()
    {
        Sprite look = _state.IsCracked ? _crackedSprite : _intactSprite;
        if (_intactRenderer.sprite != look)
        {
            _intactRenderer.sprite = look;
        }
    }

    private void ApplyExplosionFrame(int index)
    {
        Sprite baseFrame = _baseFrames[index];
        if (_remainsRenderer.sprite != baseFrame)
        {
            _remainsRenderer.sprite = baseFrame;
        }

        Sprite shardFrame = _shardFrames[index];
        if (_shardsRenderer.sprite != shardFrame)
        {
            _shardsRenderer.sprite = shardFrame;
        }
    }
}

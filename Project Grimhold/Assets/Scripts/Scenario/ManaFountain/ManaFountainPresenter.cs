using UnityEngine;

/// <summary>
/// Local provisional presentation for <see cref="NetworkManaFountain"/> so Available,
/// InUse and Recharging states are immediately distinguishable to players without touching
/// gameplay or replicated state.
/// </summary>
[DisallowMultipleComponent]
public sealed class ManaFountainPresenter : MonoBehaviour
{
    [SerializeField] private NetworkManaFountain _fountain;
    [SerializeField] private SpriteRenderer _visualRenderer;

    [Header("State Colors")]
    [SerializeField] private Color _availableColor = new(0.25f, 0.72f, 1f, 1f);
    [SerializeField] private Color _inUseColor = new(0.65f, 0.95f, 1f, 1f);
    [SerializeField] private Color _rechargingColor = new(0.32f, 0.38f, 0.48f, 0.65f);
    [SerializeField, Min(0.5f)] private float _inUsePulseSpeed = 6f;

    private void Awake()
    {
        if (_fountain == null)
        {
            _fountain = GetComponent<NetworkManaFountain>();
        }

        if (_visualRenderer == null)
        {
            _visualRenderer = GetComponentInChildren<SpriteRenderer>(true);
        }
    }

    private void LateUpdate()
    {
        if (_fountain == null || _visualRenderer == null)
        {
            return;
        }

        ManaFountainState state = _fountain.CurrentState;
        switch (state)
        {
            case ManaFountainState.InUse:
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * _inUsePulseSpeed);
                _visualRenderer.color = Color.Lerp(_availableColor, _inUseColor, pulse);
                break;
            case ManaFountainState.Recharging:
                _visualRenderer.color = _rechargingColor;
                break;
            default:
                _visualRenderer.color = _availableColor;
                break;
        }
    }
}

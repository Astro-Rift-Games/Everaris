using UnityEngine;

/// <summary>
/// Provisional local visual presenter for breakable floor states (Intact / Cracked Light / Cracked Heavy /
/// Warning / Broken Pit) until ART-50 delivers final art assets (TASK-355). Strictly read-only presentation.
/// Provides per-wear micro-shake + flash feedback, rapid crumbling tremor during Warning, clear pit sprite
/// on Broken, and respects parent DynamicOcclusionSector opacity so upper breakable floors vanish cleanly
/// when the player walks underneath them.
/// </summary>
[DisallowMultipleComponent]
public sealed class BreakableFloorVisualPresenter : MonoBehaviour
{
    [SerializeField] private NetworkBreakableFloor _floor;
    [SerializeField] private SpriteRenderer _surfaceRenderer;
    [SerializeField] private Sprite _intactSprite;
    [SerializeField] private Sprite _crackedLightSprite;
    [SerializeField] private Sprite _crackedHeavySprite;
    [SerializeField] private Sprite _brokenPitSprite;
    [SerializeField] private Color _intactColor = new Color(0.95f, 0.88f, 0.78f, 1f);
    [SerializeField] private Color _wornLightColor = new Color(0.92f, 0.78f, 0.56f, 1f);
    [SerializeField] private Color _wornHeavyColor = new Color(0.90f, 0.60f, 0.36f, 1f);
    [SerializeField] private Color _hitFlashColor = new Color(1.0f, 0.96f, 0.80f, 1f);
    [SerializeField] private Color _warningColor = new Color(1.0f, 0.38f, 0.18f, 1f);
    [SerializeField] private Color _brokenColor = Color.white;

    private Vector3 _baseVisualLocalPos;
    private bool _capturedBasePos;
    private int _lastObservedIntegrity = -1;
    private float _wearFlashTimer;
    private float _occlusionOpacity = 1f;

    /// <summary>Called by DynamicOcclusionSector so this breakable floor fades smoothly with its upper level.</summary>
    public void SetOcclusionOpacity(float opacity)
    {
        _occlusionOpacity = Mathf.Clamp01(opacity);
    }

    private void Awake()
    {
        if (_floor == null) _floor = GetComponent<NetworkBreakableFloor>();
        CaptureBasePos();
    }

    private void LateUpdate()
    {
        if (_floor == null || _surfaceRenderer == null)
        {
            return;
        }

        CaptureBasePos();

        int currentIntegrity = _floor.CurrentIntegrity;
        if (_lastObservedIntegrity >= 0 && currentIntegrity < _lastObservedIntegrity)
        {
            _wearFlashTimer = 0.16f;
        }
        _lastObservedIntegrity = currentIntegrity;

        if (_wearFlashTimer > 0f)
        {
            _wearFlashTimer = Mathf.Max(0f, _wearFlashTimer - Time.deltaTime);
        }

        Color targetColor = _intactColor;
        Sprite targetSprite = _intactSprite;
        Vector3 shakeOffset = Vector3.zero;

        switch (_floor.FloorState)
        {
            case BreakableFloorState.Broken:
                targetSprite = _brokenPitSprite != null ? _brokenPitSprite : _intactSprite;
                targetColor = _brokenPitSprite != null ? _brokenColor : new Color(0.05f, 0.05f, 0.08f, 0.98f);
                break;

            case BreakableFloorState.Warning:
                targetSprite = _crackedHeavySprite != null ? _crackedHeavySprite : _intactSprite;
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 42f);
                targetColor = Color.Lerp(_warningColor, _hitFlashColor, pulse * 0.55f);
                shakeOffset = new Vector3(
                    Mathf.Sin(Time.unscaledTime * 95f) * 0.075f,
                    Mathf.Cos(Time.unscaledTime * 83f) * 0.075f,
                    0f);
                break;

            case BreakableFloorState.Intact:
                int maxIntegrity = BreakableFloorRules.DefaultInitialIntegrity;
                if (currentIntegrity <= maxIntegrity / 2)
                {
                    targetSprite = _crackedHeavySprite != null ? _crackedHeavySprite : _intactSprite;
                    targetColor = _wornHeavyColor;
                }
                else if (currentIntegrity < maxIntegrity)
                {
                    targetSprite = _crackedLightSprite != null ? _crackedLightSprite : _intactSprite;
                    targetColor = _wornLightColor;
                }
                else
                {
                    targetSprite = _intactSprite;
                    targetColor = _intactColor;
                }

                if (_wearFlashTimer > 0f)
                {
                    float flashT = _wearFlashTimer / 0.16f;
                    targetColor = Color.Lerp(targetColor, _hitFlashColor, flashT * 0.7f);
                    shakeOffset = new Vector3(
                        Mathf.Sin(Time.unscaledTime * 75f) * 0.04f * flashT,
                        Mathf.Cos(Time.unscaledTime * 67f) * 0.04f * flashT,
                        0f);
                }
                break;

            case BreakableFloorState.Inactive:
            default:
                targetSprite = _intactSprite;
                targetColor = _intactColor;
                break;
        }

        if (targetSprite != null && _surfaceRenderer.sprite != targetSprite)
        {
            _surfaceRenderer.sprite = targetSprite;
        }

        _surfaceRenderer.transform.localPosition = _baseVisualLocalPos + shakeOffset;

        bool hidden = _occlusionOpacity <= 0.0001f;
        _surfaceRenderer.forceRenderingOff = hidden;
        targetColor.a *= _occlusionOpacity;
        _surfaceRenderer.color = targetColor;
    }

    private void CaptureBasePos()
    {
        if (!_capturedBasePos && _surfaceRenderer != null)
        {
            _baseVisualLocalPos = _surfaceRenderer.transform.localPosition;
            _capturedBasePos = true;
        }
    }
}

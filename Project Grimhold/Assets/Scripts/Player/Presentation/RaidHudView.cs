using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Renders the local raid HUD using values supplied by its presenter.
/// It owns only uGUI/TMP presentation and never reads or modifies gameplay state.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidHudView : MonoBehaviour
{
    private const string UnavailableValue = "—";

    [SerializeField]
    private GameObject _mainHudRoot;

    [SerializeField]
    private TMP_Text _healthText;

    [SerializeField]
    private Image _healthFill;

    [SerializeField]
    private TMP_Text _staminaText;

    [SerializeField]
    private Image _staminaFill;

    [SerializeField] private Color _insufficientStaminaColor = new(1f, .3f, .15f, 1f);
    [SerializeField, Min(.05f)] private float _insufficientStaminaPulseDuration = .3f;
    private Color _staminaBaseColor;
    private float _staminaPulseUntil;

    public void PulseInsufficientStamina()
    {
        if (_staminaFill == null) return;
        if (_staminaPulseUntil <= Time.unscaledTime) _staminaBaseColor = _staminaFill.color;
        _staminaPulseUntil = Time.unscaledTime + _insufficientStaminaPulseDuration;
    }

    private void Update()
    {
        if (_staminaFill == null || _staminaPulseUntil <= 0) return;
        float remaining = Mathf.Clamp01((_staminaPulseUntil - Time.unscaledTime) / Mathf.Max(.05f, _insufficientStaminaPulseDuration));
        _staminaFill.color = Color.Lerp(_staminaBaseColor, _insufficientStaminaColor, Mathf.Sin(remaining * Mathf.PI));
        if (remaining <= 0) _staminaPulseUntil = 0;
    }

    private void OnDisable()
    {
        if (_staminaFill != null && _staminaPulseUntil > 0) _staminaFill.color = _staminaBaseColor;
        _staminaPulseUntil = 0;
    }


    [SerializeField]
    private TMP_Text _manaText;

    [SerializeField]
    private Image _manaFill;

    [SerializeField]
    private TMP_Text _attackText;

    [SerializeField]
    private RectTransform _cooldownRoot;

    [SerializeField]
    private Image _cooldownIcon;

    private Sprite _defaultCooldownIcon;

    private void Awake()
    {
        _defaultCooldownIcon = _cooldownIcon != null ? _cooldownIcon.sprite : null;
    }

    [SerializeField]
    private Image _cooldownFill;

    [SerializeField]
    private TMP_Text _cooldownSecondsText;

    [SerializeField]
    private TMP_Text _extractionText;

    [SerializeField]
    private TMP_Text _quotaText;

    [SerializeField]
    private TMP_Text _sanctuaryText;

    [SerializeField]
    private GameObject _progressRoot;

    [SerializeField]
    private Image _progressFill;

    [SerializeField]
    private TMP_Text _progressPercentText;

    [SerializeField]
    private GameObject _defeatedRoot;

    /// <summary>Gets the expedition progress indicator root for presentation verification.</summary>
    public GameObject ProgressRoot => _progressRoot;

    /// <summary>Gets the expedition progress fill for presentation verification.</summary>
    public Image ProgressFill => _progressFill;

    /// <summary>Gets the expedition progress percentage label for presentation verification.</summary>
    public TMP_Text ProgressPercentText => _progressPercentText;

    /// <summary>Gets the visual root controlled by this view.</summary>
    public GameObject MainHudRoot => _mainHudRoot;

    /// <summary>Gets the health label for presentation verification.</summary>
    public TMP_Text HealthText => _healthText;

    /// <summary>Gets the health fill for presentation verification.</summary>
    public Image HealthFill => _healthFill;

    /// <summary>Gets the Stamina label for presentation verification.</summary>
    public TMP_Text StaminaText => _staminaText;

    /// <summary>Gets the Stamina fill for presentation verification.</summary>
    public Image StaminaFill => _staminaFill;

    /// <summary>Gets the Mana value label for presentation verification.</summary>
    public TMP_Text ManaText => _manaText;

    /// <summary>Gets the Mana fill for presentation verification.</summary>
    public Image ManaFill => _manaFill;

    /// <summary>Gets the primary-attack label for presentation verification.</summary>
    public TMP_Text AttackText => _attackText;

    /// <summary>Gets the bottom-centered cooldown widget root.</summary>
    public RectTransform CooldownRoot => _cooldownRoot;

    /// <summary>Gets the class-specific primary-attack icon.</summary>
    public Image CooldownIcon => _cooldownIcon;

    /// <summary>Gets the cooldown fill for presentation verification.</summary>
    public Image CooldownFill => _cooldownFill;

    /// <summary>Gets the compact remaining-seconds label.</summary>
    public TMP_Text CooldownSecondsText => _cooldownSecondsText;

    /// <summary>Gets the ritual and extraction status label for presentation verification.</summary>
    public TMP_Text ExtractionText => _extractionText;

    /// <summary>Gets the individual quota progress label for presentation verification.</summary>
    public TMP_Text QuotaText => _quotaText;

    /// <summary>Gets the assigned Sanctuary label for presentation verification.</summary>
    public TMP_Text SanctuaryText => _sanctuaryText;

    /// <summary>Gets the defeated-state visual root.</summary>
    public GameObject DefeatedRoot => _defeatedRoot;

    /// <summary>Presents current and configured maximum health.</summary>
    public void PresentHealth(float currentHealth, float maximumHealth)
    {
        float safeCurrent = IsFinite(currentHealth) ? Mathf.Max(0f, currentHealth) : 0f;
        float safeMaximum = IsFinite(maximumHealth) ? Mathf.Max(0f, maximumHealth) : 0f;
        SetText(_healthText, $"{safeCurrent:0.#} / {safeMaximum:0.#}");
        SetResourceFill(_healthFill, safeMaximum > 0f ? safeCurrent / safeMaximum : 0f);
    }

    /// <summary>Restores the unavailable health placeholder and empty fill.</summary>
    public void ClearHealth()
    {
        SetText(_healthText, $"{UnavailableValue} / {UnavailableValue}");
        SetResourceFill(_healthFill, 0f);
    }

    /// <summary>Presents current, maximum and Exhaustion state without owning gameplay state.</summary>
    public void PresentStamina(float currentStamina, float maximumStamina, bool isExhausted)
    {
        float safeCurrent = IsFinite(currentStamina) ? Mathf.Max(0f, currentStamina) : 0f;
        float safeMaximum = IsFinite(maximumStamina) ? Mathf.Max(0f, maximumStamina) : 0f;
        string exhaustionSuffix = isExhausted ? " (Agotado)" : string.Empty;
        SetText(
            _staminaText,
            $"{safeCurrent:0} / {safeMaximum:0}{exhaustionSuffix}");
        SetResourceFill(_staminaFill, safeMaximum > 0f ? safeCurrent / safeMaximum : 0f);
    }

    /// <summary>Restores the unavailable Stamina placeholder and empty fill.</summary>
    public void ClearStamina()
    {
        SetText(_staminaText, $"{UnavailableValue} / {UnavailableValue}");
        SetResourceFill(_staminaFill, 0f);
    }

    /// <summary>Presents current and maximum Mana; the current value never exceeds the maximum.</summary>
    public void PresentMana(float currentMana, float maximumMana)
    {
        float safeMaximum = IsFinite(maximumMana) ? Mathf.Max(0f, maximumMana) : 0f;
        float safeCurrent = IsFinite(currentMana) ? Mathf.Clamp(currentMana, 0f, safeMaximum) : 0f;
        SetText(_manaText, $"{safeCurrent:0} / {safeMaximum:0}");
        SetResourceFill(_manaFill, safeMaximum > 0f ? safeCurrent / safeMaximum : 0f);
    }

    /// <summary>Restores the unavailable Mana placeholder and empty fill.</summary>
    public void ClearMana()
    {
        SetText(_manaText, $"{UnavailableValue} / {UnavailableValue}");
        SetResourceFill(_manaFill, 0f);
    }

    /// <summary>
    /// Presents primary-attack availability, the normalized time left (reload or cooldown) and, for a weapon with reload, its load state.
    /// </summary>
    public void PresentAttack(bool isAvailable, float remainingSeconds, float normalizedRemaining, Sprite attackIcon = null,
        WeaponReloadPhase reloadPhase = WeaponReloadPhase.None)
    {
        SetText(_attackText, reloadPhase switch
        {
            WeaponReloadPhase.Loaded => "Cargada",
            WeaponReloadPhase.Unloaded => "Descargada",
            WeaponReloadPhase.Reloading => "Recargando",
            _ => string.Empty
        });
        SetCooldownIcon(attackIcon ?? _defaultCooldownIcon);
        if (_cooldownRoot != null && !_cooldownRoot.gameObject.activeSelf)
        {
            _cooldownRoot.gameObject.SetActive(true);
        }

        bool showCooldown = !isAvailable && IsFinite(remainingSeconds) && remainingSeconds > 0f;
        SetText(_cooldownSecondsText, showCooldown ? remainingSeconds.ToString("0.0", CultureInfo.InvariantCulture) : string.Empty);
        SetRadialFill(_cooldownFill, showCooldown ? normalizedRemaining : 0f);
        if (_cooldownFill != null && _cooldownFill.enabled != showCooldown)
        {
            _cooldownFill.enabled = showCooldown;
        }
    }

    /// <summary>Restores the unavailable attack placeholder and empty fill.</summary>
    public void ClearAttack()
    {
        SetText(_attackText, string.Empty);
        SetText(_cooldownSecondsText, string.Empty);
        SetRadialFill(_cooldownFill, 0f);
        if (_cooldownFill != null)
        {
            _cooldownFill.enabled = false;
        }

        if (_cooldownRoot != null)
        {
            _cooldownRoot.gameObject.SetActive(false);
        }

        SetCooldownIcon(_defaultCooldownIcon);
    }

    private void SetCooldownIcon(Sprite icon)
    {
        if (_cooldownIcon == null)
        {
            return;
        }

        _cooldownIcon.sprite = icon;
        _cooldownIcon.enabled = icon != null;
    }

    /// <summary>Presents the unavailable ritual and extraction status.</summary>
    public void PresentExtractionUnavailable()
    {
        SetText(_extractionText, "Extracción: no disponible");
    }

    /// <summary>Presents the confirmed remaining duration of the local extraction process.</summary>
    public void PresentExtractionCountdown(float remainingSeconds)
    {
        PresentExtractionCountdown(remainingSeconds, 0, 0);
    }

    /// <summary>Presents the confirmed remaining duration with optional team presence.</summary>
    public void PresentExtractionCountdown(float remainingSeconds, int presentCount, int requiredCount)
    {
        float safeRemaining = IsFinite(remainingSeconds) ? Mathf.Max(0f, remainingSeconds) : 0f;
        if (requiredCount > 1)
        {
            SetText(_extractionText, $"Extracción: {safeRemaining:0.0} s ({presentCount}/{requiredCount} en el área)");
        }
        else
        {
            SetText(_extractionText, $"Extracción: {safeRemaining:0.0} s");
        }
    }

    /// <summary>Presents a transient cancellation confirmation for the local extraction process.</summary>
    public void PresentExtractionCancelled()
    {
        PresentExtractionCancelled(TeamExtractionCancelReason.None, null);
    }

    /// <summary>Presents a transient extraction cancellation with its specific team reason when available.</summary>
    public void PresentExtractionCancelled(TeamExtractionCancelReason reason, string blockingMemberName)
    {
        SetText(_extractionText, TeamExtractionFeedbackText.FormatCancelledMessage(reason, blockingMemberName));
    }

    /// <summary>Presents why team extraction cannot start yet once the ritual is completed.</summary>
    public void PresentExtractionBlocked(
        TeamExtractionCancelReason reason,
        string blockingMemberName,
        int presentCount,
        int requiredCount)
    {
        string text = TeamExtractionFeedbackText.FormatBlockedMessage(reason, blockingMemberName, presentCount, requiredCount);
        if (!string.IsNullOrEmpty(text))
        {
            SetText(_extractionText, text);
        }
    }

    /// <summary>Presents the terminal confirmed extracted state.</summary>
    public void PresentExtractionCompleted()
    {
        SetText(_extractionText, "EXTRAÍDO");
    }

    /// <summary>Presents the local player's confirmed individual quota progress.</summary>
    public void PresentExtractionProgress(int currentProgress, int quota)
    {
        SetText(_quotaText, $"Progreso: {Mathf.Max(0, currentProgress)} / {Mathf.Max(0, quota)}");
    }

    /// <summary>Presents the confirmed completion of the individual quota.</summary>
    public void PresentQuotaCompleted()
    {
        SetText(_quotaText, "Cuota completada");
    }

    /// <summary>Clears only the quota progress section.</summary>
    public void ClearQuota()
    {
        SetText(_quotaText, string.Empty);
    }

    /// <summary>Presents the local player's individual expedition progress as a bar and percentage.</summary>
    public void PresentExpeditionProgress(float fraction)
    {
        float safeFraction = IsFinite(fraction) ? Mathf.Clamp01(fraction) : 0f;
        if (_progressRoot != null && !_progressRoot.activeSelf)
        {
            _progressRoot.SetActive(true);
        }

        SetFill(_progressFill, safeFraction);
        SetText(
            _progressPercentText,
            ExpeditionProgressMath.ToWholePercent(safeFraction).ToString(CultureInfo.InvariantCulture) + "%");
    }

    /// <summary>Clears and hides only the expedition progress indicator.</summary>
    public void ClearExpeditionProgress()
    {
        SetFill(_progressFill, 0f);
        SetText(_progressPercentText, string.Empty);
        if (_progressRoot != null && _progressRoot.activeSelf)
        {
            _progressRoot.SetActive(false);
        }
    }

    /// <summary>Presents the confirmed individual Sanctuary assignment.</summary>
    public void PresentSanctuaryAssigned()
    {
        PresentSanctuaryAssigned(0, 0);
    }

    /// <summary>Presents the confirmed Sanctuary assignment with optional team presence.</summary>
    public void PresentSanctuaryAssigned(int presentCount, int requiredCount)
    {
        if (requiredCount > 1)
        {
            SetText(_sanctuaryText, $"Santuario asignado ({presentCount}/{requiredCount} en el área)");
        }
        else
        {
            SetText(_sanctuaryText, "Santuario asignado");
        }
    }

    /// <summary>Clears only the assigned Sanctuary section.</summary>
    public void ClearSanctuary()
    {
        SetText(_sanctuaryText, string.Empty);
    }

    /// <summary>Presents the confirmed ritual progress derived from Fusion's snapshot.</summary>
    public void PresentRitualProgress(float remainingSeconds)
    {
        float safeRemaining = IsFinite(remainingSeconds) ? Mathf.Max(0f, remainingSeconds) : 0f;
        SetText(_extractionText, $"Ritual: {safeRemaining:0.0} s");
    }

    /// <summary>Presents the terminal ritual cancellation state.</summary>
    public void PresentRitualCancelled()
    {
        SetText(_extractionText, "Ritual cancelado");
    }

    /// <summary>Presents the permanent enabled Sanctuary state.</summary>
    public void PresentSanctuaryEnabled()
    {
        SetText(_extractionText, "Santuario habilitado");
    }

    /// <summary>Shows or hides the local defeated indicator without hiding the HUD.</summary>
    public void PresentDefeated(bool isDefeated)
    {
        if (_defeatedRoot != null && _defeatedRoot.activeSelf != isDefeated)
        {
            _defeatedRoot.SetActive(isDefeated);
        }
    }

    public void Clear()
    {
        if (_mainHudRoot != null && !_mainHudRoot.activeSelf)
        {
            _mainHudRoot.SetActive(true);
        }

        ClearHealth();
        ClearStamina();
        ClearMana();
        ClearAttack();
        ClearQuota();
        ClearExpeditionProgress();
        ClearSanctuary();
        PresentExtractionUnavailable();
        PresentDefeated(false);
    }

    private static void SetText(TMP_Text target, string value)
    {
        if (target != null && target.text != value)
        {
            target.text = value;
        }
    }

    private static void SetResourceFill(Image target, float value)
    {
        if (target != null && target.type == Image.Type.Filled)
        {
            SetRadialFill(target, value);
            target.rectTransform.localScale = Vector3.one;
            return;
        }

        SetFill(target, value);
    }

    private static void SetFill(Image target, float value)
    {
        if (target == null)
        {
            return;
        }

        float safeValue = IsFinite(value) ? Mathf.Clamp01(value) : 0f;
        if (!Mathf.Approximately(target.fillAmount, safeValue))
        {
            target.fillAmount = safeValue;
        }

        Vector3 scale = target.rectTransform.localScale;
        if (!Mathf.Approximately(scale.x, safeValue))
        {
            scale.x = safeValue;
            target.rectTransform.localScale = scale;
        }
    }

    private static void SetRadialFill(Image target, float value)
    {
        if (target == null)
        {
            return;
        }

        float safeValue = IsFinite(value) ? Mathf.Clamp01(value) : 0f;
        if (!Mathf.Approximately(target.fillAmount, safeValue))
        {
            target.fillAmount = safeValue;
        }
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }
}

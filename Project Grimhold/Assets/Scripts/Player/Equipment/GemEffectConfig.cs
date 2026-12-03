using UnityEngine;

/// <summary>
/// Stable shared configuration of the nine conventional gem effects and the three special ones (Doc 25 sections 8, 9 and 14): one
/// value per conventional type and size, the per-gem magnitude of each special gem plus the caps of the combined totals. The
/// serialized defaults are the Doc 25 sections 8 and 9 baseline; designers retune the
/// asset after playtests without touching code (Doc 25 section 14: baselines tunable, structural rules unchanged).
/// Gameplay reads it through <see cref="TryBuildTable"/>, which validates and returns the pure <see cref="GemEffectTable"/>;
/// the asset itself is never mutated at runtime.
/// </summary>
[CreateAssetMenu(fileName = "GemEffectConfig", menuName = "Grimhold/Config/Gem Effect Config")]
public sealed class GemEffectConfig : ScriptableObject
{
    [SerializeField, Tooltip("One value per conventional gem type and size. Fortaleza, Energía and Maná are flat amounts; every other gem is a fraction (0.04 is +4%).")]
    private GemEffectValue[] _values = GemEffectTable.CreateDefaultValues();

    [Header("Caps of the combined totals")]
    [SerializeField, Range(0f, 1f), Tooltip("Rapidez: maximum summed attack speed bonus.")]
    private float _swiftnessCap = 0.40f;

    [SerializeField, Range(0f, 1f), Tooltip("Agilidad: maximum summed sprint speed bonus.")]
    private float _agilityCap = 0.20f;

    [SerializeField, Range(0f, 1f), Tooltip("Guardián: maximum composed block Stamina cost reduction.")]
    private float _guardianCap = 0.40f;

    [SerializeField, Range(0f, 1f), Tooltip("Concentración: maximum composed ability Mana cost reduction.")]
    private float _focusCap = 0.40f;

    [Header("Special gems (Doc 25 section 9)")]
    [SerializeField, Range(0f, 1f), Tooltip("Estabilidad: knockback displacement reduction of one gem; the gems compose multiplicatively.")]
    private float _stabilityPerGem = GemSpecialEffectValues.DefaultPerGem;

    [SerializeField, Range(0f, 1f), Tooltip("Sanación: received healing bonus of one gem; the gems add up.")]
    private float _healingPerGem = GemSpecialEffectValues.DefaultPerGem;

    [SerializeField, Range(0f, 1f), Tooltip("Recuperación: consumable Stamina bonus of one gem; the gems add up.")]
    private float _recoveryPerGem = GemSpecialEffectValues.DefaultPerGem;

    [SerializeField, Range(0f, 1f), Tooltip("Estabilidad: maximum composed knockback displacement reduction.")]
    private float _stabilityCap = GemEffectCaps.DefaultStability;

    [SerializeField, Range(0f, 1f), Tooltip("Sanación: maximum summed received healing bonus.")]
    private float _healingCap = GemEffectCaps.DefaultHealing;

    [SerializeField, Range(0f, 1f), Tooltip("Recuperación: maximum summed consumable Stamina bonus.")]
    private float _recoveryCap = GemEffectCaps.DefaultRecovery;

    /// <summary>Validates the serialized values and builds the immutable table; false with a reason when the asset is invalid.</summary>
    public bool TryBuildTable(out GemEffectTable table, out string error)
    {
        var caps = new GemEffectCaps(_swiftnessCap, _agilityCap, _guardianCap, _focusCap, _stabilityCap, _healingCap, _recoveryCap);
        var specialValues = new GemSpecialEffectValues(_stabilityPerGem, _healingPerGem, _recoveryPerGem);
        if (GemEffectTable.TryCreate(_values, caps, specialValues, out table, out error)) return true;
        error = $"GemEffectConfig '{name}' is invalid: {error}";
        return false;
    }

    /// <summary>
    /// Resolves the table of a serialized reference the way a runtime owner needs it: a missing reference or an invalid asset
    /// is an explicit error, never replaced by <see cref="GemEffectTable.Default"/>, so a misconfigured prefab fails loudly.
    /// </summary>
    public static bool TryResolveTable(GemEffectConfig config, out GemEffectTable table, out string error)
    {
        table = null;
        if (config == null)
        {
            error = $"{nameof(GemEffectConfig)} is not assigned; the conventional gem effects cannot be resolved.";
            return false;
        }

        return config.TryBuildTable(out table, out error);
    }
}

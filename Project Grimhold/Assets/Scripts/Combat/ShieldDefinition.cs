using UnityEngine;
using UnityEngine.Serialization;

/// <summary>Static defensive behavior supplied by an equipped Off Hand shield (Doc 09 §11.1 / Doc 18 §4.4).</summary>
[CreateAssetMenu(fileName = "ShieldDefinition", menuName = "Grimhold/Combat/Shield Definition")]
public sealed class ShieldDefinition : ScriptableObject
{
    [FormerlySerializedAs("_damageReduction")]
    [SerializeField, Range(0f, 1f)] private float _physicalAbsorption = 0.5f;
    [SerializeField, Range(0f, 1f)] private float _magicalAbsorption = 0.35f;
    [SerializeField, Range(0f, 1f)] private float _guardStability = 0.4f;
    [SerializeField, Range(0.0001f, 360f)] private float _defensiveConeDegrees = 120f;
    [SerializeField, Range(0.01f, 1f)] private float _blockMovementSpeedMultiplier = 0.6f;
    [SerializeField, Range(0f, 1f)] private float _blockStaminaRegenMultiplier = 0.5f;

    public float PhysicalAbsorption => _physicalAbsorption;
    public float DamageReduction => _physicalAbsorption;
    public float MagicalAbsorption => _magicalAbsorption;
    public float GuardStability => _guardStability;
    public float DefensiveConeDegrees => _defensiveConeDegrees;
    public float BlockMovementSpeedMultiplier => _blockMovementSpeedMultiplier;
    public float BlockStaminaRegenMultiplier => _blockStaminaRegenMultiplier;

    public float GetAbsorption(DamageType damageType) => damageType switch
    {
        DamageType.Physical => _physicalAbsorption,
        DamageType.Magical => _magicalAbsorption,
        _ => 0f
    };

    public void ConfigureForTest(
        float physicalAbsorption,
        float magicalAbsorption,
        float guardStability,
        float defensiveConeDegrees,
        float blockMovementSpeedMultiplier,
        float blockStaminaRegenMultiplier)
    {
        _physicalAbsorption = physicalAbsorption;
        _magicalAbsorption = magicalAbsorption;
        _guardStability = guardStability;
        _defensiveConeDegrees = defensiveConeDegrees;
        _blockMovementSpeedMultiplier = blockMovementSpeedMultiplier;
        _blockStaminaRegenMultiplier = blockStaminaRegenMultiplier;
    }

    public bool TryValidate(out string error)
    {
        if (!IsFinite(_physicalAbsorption) || _physicalAbsorption <= 0f || _physicalAbsorption >= 1f)
        {
            error = $"Shield definition '{name}' has invalid physical absorption '{_physicalAbsorption}'.";
            return false;
        }

        if (!IsFinite(_magicalAbsorption) || _magicalAbsorption < 0f || _magicalAbsorption >= 1f)
        {
            error = $"Shield definition '{name}' has invalid magical absorption '{_magicalAbsorption}'.";
            return false;
        }

        if (!IsFinite(_guardStability) || _guardStability < 0f || _guardStability > 1f)
        {
            error = $"Shield definition '{name}' has invalid guard stability '{_guardStability}'.";
            return false;
        }

        if (!IsFinite(_defensiveConeDegrees) ||
            _defensiveConeDegrees <= 0f || _defensiveConeDegrees > 360f)
        {
            error = $"Shield definition '{name}' has invalid defensive cone '{_defensiveConeDegrees}'.";
            return false;
        }

        if (!IsFinite(_blockMovementSpeedMultiplier) ||
            _blockMovementSpeedMultiplier <= 0f || _blockMovementSpeedMultiplier > 1f)
        {
            error = $"Shield definition '{name}' has invalid movement speed multiplier '{_blockMovementSpeedMultiplier}'.";
            return false;
        }

        if (!IsFinite(_blockStaminaRegenMultiplier) ||
            _blockStaminaRegenMultiplier < 0f || _blockStaminaRegenMultiplier > 1f)
        {
            error = $"Shield definition '{name}' has invalid stamina regen multiplier '{_blockStaminaRegenMultiplier}'.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}

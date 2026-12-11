using System;
using UnityEngine;

/// <summary>
/// Static functional configuration referenced by a necklace loot template (Doc 09 §18.1): one passive bonus, with no attribute
/// requirements, scaling, set bonus or upgrade levels. A necklace never uses <see cref="ArmorDefinition"/>, whose validation
/// requires a maximum-resource modifier or knockback resistance and whose pieces take the +1/+2/+3 armor level.
/// </summary>
[CreateAssetMenu(fileName = "NecklaceDefinition", menuName = "Grimhold/Loot/Necklace Definition")]
public sealed class NecklaceDefinition : ScriptableObject
{
    [SerializeField] private NecklaceBonusType _bonusType;
    [SerializeField, Min(0)] private int _amount;

    public NecklaceBonusType BonusType => _bonusType;

    /// <summary>Magnitude of the passive bonus: points of the maximum resource or of the defense it names.</summary>
    public int Amount => _amount;

    public bool TryValidate(out string error)
    {
        if (_bonusType == NecklaceBonusType.None || !Enum.IsDefined(typeof(NecklaceBonusType), _bonusType))
        {
            error = $"Necklace definition '{name}' must have a defined bonus type, but has '{_bonusType}'.";
            return false;
        }

        if (_amount <= 0)
        {
            error = $"Necklace definition '{name}' must have a positive bonus amount, but has {_amount}.";
            return false;
        }

        error = null;
        return true;
    }
}

/// <summary>
/// Passive bonus a necklace grants while equipped (Doc 09 §18.1). <see cref="None"/> is the unset value and is never valid.
/// Values are serialized by number: append new bonuses, never renumber.
/// </summary>
public enum NecklaceBonusType
{
    None = 0,
    MaximumHealth = 1,
    MaximumStamina = 2,
    MaximumMana = 3,
    PhysicalDefense = 4,
    MagicalDefense = 5
}

using UnityEngine;

/// <summary>
/// Optional State Authority movement override for enemies with non-combat locomotion phases
/// (e.g., Goblin Raider pickup approach, collection channel, and divergent flee).
/// Never overrides stun, death, fall, knockback, or active attack sequences.
/// </summary>
public interface IEnemyMovementOverride
{
    bool IsOverridingMovement { get; }
    bool SuppressAttackInitiation { get; }
    bool TryResolveOverrideMove(out Vector2 direction, out float speed);
}

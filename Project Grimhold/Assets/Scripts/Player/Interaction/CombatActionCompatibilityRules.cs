/// <summary>
/// Pure action-compatibility rules for the MVP Combat Action Cycle (Doc 17 §7.1 and §7.3,
/// Doc 11 §9, Doc 14 §11, US-98 / TASK-373). Independent already-instantiated effects do not
/// block new actions; only active execution/channeling states participate in mutual exclusion.
/// </summary>
public static class CombatActionCompatibilityRules
{
    /// <summary>
    /// An ability cannot start while a consumable activation, lockpicking channel, or Socket
    /// Altar ritual is active. Active cooldowns of other actions never block an unrelated ability.
    /// </summary>
    public static bool CanStartAbility(bool isConsuming, bool isLockpicking, bool hasActiveAltarRitual) =>
        !isConsuming && !isLockpicking && !hasActiveAltarRitual;

    /// <summary>
    /// A consumable cannot start while an ability is executing, another consumable is activating,
    /// or a channeled Raid interaction (lockpicking or Socket Altar ritual) is active.
    /// </summary>
    public static bool CanStartConsumable(
        bool hasActiveAbility,
        bool isConsuming,
        bool isLockpicking,
        bool hasActiveAltarRitual) =>
        !hasActiveAbility && !isConsuming && !isLockpicking && !hasActiveAltarRitual;

    /// <summary>
    /// A Raid world interaction (F input) cannot start while an ability is executing or a
    /// consumable is activating. Downed Self-Revive (Doc 13) is evaluated separately before this gate.
    /// </summary>
    public static bool CanStartWorldInteraction(bool hasActiveAbility, bool isConsuming) =>
        !hasActiveAbility && !isConsuming;

    /// <summary>
    /// Raid inventory loot operations (transfer, drop, split) cannot start while an ability is
    /// executing, a consumable is activating, or lockpicking is active.
    /// </summary>
    public static bool CanStartLootOperation(bool hasActiveAbility, bool isConsuming, bool isLockpicking) =>
        !hasActiveAbility && !isConsuming && !isLockpicking;

    /// <summary>
    /// A Socket Altar ritual cannot start while an ability is executing, a consumable is
    /// activating, or lockpicking is active.
    /// </summary>
    public static bool CanStartAltarRitual(bool hasActiveAbility, bool isConsuming, bool isLockpicking) =>
        !hasActiveAbility && !isConsuming && !isLockpicking;
}

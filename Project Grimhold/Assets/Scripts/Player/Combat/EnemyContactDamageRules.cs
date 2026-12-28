/// <summary>
/// Pure authoritative rules for passive enemy body-contact damage (Slime Verde & Rojo, US-105 / TASK-394).
/// </summary>
public static class EnemyContactDamageRules
{
    public const float DefaultContactDamageRatio = 0.20f;
    public const float DefaultPerPlayerCooldownSeconds = 1.0f;

    public static bool CanTriggerContactDamage(
        bool isAlive,
        bool isStunned,
        bool isPreparingAttack,
        bool isReturningHome,
        bool isFallingOrLanding)
    {
        return isAlive && !isStunned && !isPreparingAttack && !isReturningHome && !isFallingOrLanding;
    }

    public static float ComputeContactDamage(float baseAttackDamage, float ratio)
    {
        if (!float.IsFinite(baseAttackDamage) || !float.IsFinite(ratio) ||
            baseAttackDamage <= 0f || ratio <= 0f)
        {
            return 0f;
        }

        return baseAttackDamage * ratio;
    }

    public static bool IsPlayerCooldownReady(int currentTick, int lastHitTick, int cooldownTicks)
    {
        if (cooldownTicks <= 0)
        {
            return true;
        }

        if (lastHitTick < 0)
        {
            return true;
        }

        return currentTick - lastHitTick >= cooldownTicks;
    }
}

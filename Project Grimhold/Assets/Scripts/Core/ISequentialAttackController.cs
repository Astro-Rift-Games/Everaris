/// <summary>
/// Optional contract implemented alongside <see cref="IAttack"/> by multi-hit sequential enemy
/// attacks (e.g. Skeleton Warrior Offensive double slash) so <see cref="EnemyCombatAIController"/>
/// defers recovery/cooldown until the final impact and cancels pending hits cleanly on interruption.
/// </summary>
public interface ISequentialAttackController
{
    bool IsSequenceInProgress { get; }
    bool DefersRecoveryAndCooldownToSequence { get; }
    void InterruptSequenceAuthoritative(bool consumeFullCooldown);
}

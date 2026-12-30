/// <summary>
/// Optional listener implemented by <see cref="IAttack"/> strategies that need to synchronize
/// authoritative preparation telegraphing, frozen origin, or cancellation across the network.
/// </summary>
public interface IPreparedAttackLifecycleListener
{
    /// <summary>
    /// When true, <see cref="EnemyCombatAIController"/> keeps the frozen preparation origin when
    /// executing the prepared attack instead of refreshing it to the current transform pose.
    /// </summary>
    bool PreserveFrozenOriginOnExecute { get; }

    void OnPreparationStarted(in AttackRequest frozenRequest);
    void OnPreparationCancelled();
}

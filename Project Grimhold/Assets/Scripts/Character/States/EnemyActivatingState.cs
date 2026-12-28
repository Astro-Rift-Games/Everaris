/// <summary>
/// Enemy state active while a dormant enemy (e.g. Bone Golem) incorporates from rest.
/// Remains stationary and vulnerable while blocking movement and attacks until activation completes (GD-28 §§2, 5, CA-01).
/// </summary>
public sealed class EnemyActivatingState : IEnemyState
{
    public EnemyStateType Type => EnemyStateType.Activating;

    public void Enter(EnemyFSM fsm)
    {
        if (fsm.MovementController != null)
        {
            fsm.MovementController.IsPatrolActive = false;
            fsm.MovementController.TrySetControlEnabled(false);
        }

        if (fsm.CombatController != null)
        {
            fsm.CombatController.TrySetAttackEnabled(false);
        }
    }

    public void FixedUpdateNetwork(EnemyFSM fsm)
    {
        if (!fsm.Character.IsAlive)
        {
            fsm.TransitionTo(EnemyStateType.Dead);
            return;
        }

        if (fsm.MovementController != null && fsm.MovementController.IsActivating)
        {
            return;
        }

        if (fsm.MovementController != null)
        {
            if (fsm.MovementController.IsAttacking)
            {
                fsm.TransitionTo(EnemyStateType.Attack);
                return;
            }

            if (fsm.MovementController.IsOnPursuit)
            {
                fsm.TransitionTo(EnemyStateType.Chase);
                return;
            }

            if (fsm.MovementController.IsReturningHome)
            {
                fsm.TransitionTo(EnemyStateType.ReturnHome);
                return;
            }

            if (fsm.MovementController.HasPatrolRoute)
            {
                fsm.TransitionTo(EnemyStateType.Patrol);
                return;
            }
        }

        fsm.TransitionTo(EnemyStateType.Idle);
    }

    public void Exit(EnemyFSM fsm)
    {
    }
}

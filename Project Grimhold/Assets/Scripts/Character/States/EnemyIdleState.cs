using UnityEngine;

/// <summary>
/// Enemy state active when the entity is idle/patrolling.
/// Enables movement AI and monitors target acquisition.
/// </summary>
public sealed class EnemyIdleState : IEnemyState
{
    public EnemyStateType Type => EnemyStateType.Idle;

    public void Enter(EnemyFSM fsm)
    {
        if (fsm.MovementController != null)
        {
            fsm.MovementController.TrySetControlEnabled(true);
            if (fsm.MovementController.HasPatrolRoute)
            {
                fsm.TransitionTo(EnemyStateType.Patrol);
                return;
            }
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

        if (fsm.MovementController.IsActivating)
        {
            fsm.TransitionTo(EnemyStateType.Activating);
            return;
        }

        if (fsm.MovementController.HasPatrolRoute)
        {
            fsm.TransitionTo(EnemyStateType.Patrol);
            return;
        }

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
    }

    public void Exit(EnemyFSM fsm)
    {
    }
}

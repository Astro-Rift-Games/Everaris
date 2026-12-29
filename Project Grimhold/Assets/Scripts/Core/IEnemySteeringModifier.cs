using UnityEngine;

/// <summary>
/// Optional enemy steering hook allowing specialized archetypes (e.g. Catacombs Bat erratic swarm flight)
/// to modulate movement direction while preserving shared pathfinding, crowd separation and obstacle avoidance.
/// </summary>
public interface IEnemySteeringModifier
{
    Vector2 ModifyMoveDirection(
        Vector2 baseDirection,
        bool isPatrolling,
        bool isPursuing,
        bool isReturningHome,
        bool isCooldownActive,
        bool hasTarget,
        Vector2 targetPosition,
        Vector2 homePosition,
        int currentTick);
}

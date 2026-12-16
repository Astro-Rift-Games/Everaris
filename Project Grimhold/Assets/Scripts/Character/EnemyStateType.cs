/// <summary>
/// Identifies the distinct high-level state machine states for an enemy entity.
/// </summary>
public enum EnemyStateType
{
    Idle = 0,
    Chase = 1,
    Attack = 2,
    Dead = 3,
    Patrol = 4,
    ReturnHome = 5,
    Activating = 6
}

using UnityEngine;

/// <summary>
/// Optional listener invoked on State Authority when an enemy transitions from having no active target
/// to acquiring a target (via proximity scan, external aggro, or shared encounter alert).
/// </summary>
public interface IEnemyTargetAcquisitionListener
{
    void OnTargetAcquiredFromPassive(EntityId targetId, Transform targetTransform, bool fromSharedAlert);
}

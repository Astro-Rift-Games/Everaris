using System;

/// <summary>
/// Presentation adapter that reads the replicated sprint state of the local player for the gameplay camera.
/// Read-only: it never writes movement state and tolerates a player object that is not spawned yet.
/// </summary>
public static class GameplayCameraSprintSource
{
    /// <summary>
    /// Builds a sprint reader for the target, or null when the target carries no movement controller
    /// (for example a spectated teammate model without one or a test double).
    /// </summary>
    public static Func<bool> ResolveFor(UnityEngine.Transform target)
    {
        if (target == null)
        {
            return null;
        }

        PlayerMovementNetworkController movement = target.GetComponentInParent<PlayerMovementNetworkController>();
        if (movement == null)
        {
            return null;
        }

        return () => movement != null && movement.Object != null && movement.Object.IsValid && movement.IsSprinting;
    }
}

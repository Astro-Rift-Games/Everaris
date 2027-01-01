using Fusion;

/// <summary>Decides when loot mutations are suspended by a Host Migration (TASK-403, AUD-INV-Q10).</summary>
internal static class HostMigrationLootSuspensionPolicy
{
    public static bool IsSuspended(
        bool isServer,
        bool isMigrationResume,
        NetworkSpawnManager.HostMigrationRecoveryWindowState recoveryState,
        bool isHandoffInProgress)
    {
        // Only the authority decides. A replacement Client never leaves Inactive, so gating it here would block its loot forever;
        // its requests reach the replacement Host, which rejects them while suspended.
        if (!isServer)
        {
            return false;
        }

        return isHandoffInProgress ||
               recoveryState == NetworkSpawnManager.HostMigrationRecoveryWindowState.Open ||
               recoveryState == NetworkSpawnManager.HostMigrationRecoveryWindowState.Sealing ||
               recoveryState == NetworkSpawnManager.HostMigrationRecoveryWindowState.Failed ||
               (isMigrationResume && recoveryState == NetworkSpawnManager.HostMigrationRecoveryWindowState.Inactive);
    }
}

/// <summary>Single gate read by every authoritative loot entry point of a Raid runner.</summary>
internal static class HostMigrationLootGate
{
    public static bool IsSuspended(NetworkRunner runner) =>
        runner != null &&
        runner.TryGetComponent(out NetworkSpawnManager spawnManager) &&
        spawnManager.IsLootMutationSuspended(runner.IsServer);
}

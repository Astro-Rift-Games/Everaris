using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.SceneManagement;

[DisallowMultipleComponent]
public sealed class HostMigrationSnapshotRestorer : MonoBehaviour
{
    private NetworkRunner _runner;
    private SessionStartupContext _startupContext;
    private NetworkSpawnManager _spawnManager;

    private bool _hasExecuted = false;
    private NetworkObject _objectBeingRestored;
    private readonly Dictionary<NetworkId, NetworkObject> _restoredDynamicObjects = new Dictionary<NetworkId, NetworkObject>();
    private readonly Dictionary<NetworkId, NetworkObject> _restoredSceneObjects = new Dictionary<NetworkId, NetworkObject>();
    private readonly List<NetworkObject> _spawnedThisExecution = new List<NetworkObject>();
    private readonly HashSet<NetworkObject> _allRestoredObjects = new HashSet<NetworkObject>();
    private readonly Dictionary<ProfileId, NetworkObject> _restoredParticipants = new Dictionary<ProfileId, NetworkObject>();

    public IReadOnlyDictionary<ProfileId, NetworkObject> GetRestoredParticipants() => _restoredParticipants;
    public IReadOnlyCollection<NetworkObject> RestoredObjects => _allRestoredObjects;

    public bool IsRestoringObject(NetworkObject networkObject)
    {
        return networkObject != null &&
               networkObject.Runner == _runner &&
               (_objectBeingRestored == networkObject || _allRestoredObjects.Contains(networkObject));
    }

    public void Initialize(NetworkRunner runner, SessionStartupContext context, NetworkSpawnManager spawnManager)
    {
        _runner = runner;
        _startupContext = context;
        _spawnManager = spawnManager;
    }

    public void HostMigrationResumeCallback(NetworkRunner runner)
    {
        Debug.Log("[HM-MULTI] Host snapshot resume callback entered.", this);
        if (runner == null || runner != _runner)
        {
            _hasExecuted = true;
            _spawnManager?.ReportSnapshotRestoreResult(false);
            return;
        }

        if (_hasExecuted)
        {
            Debug.LogError("[HostMigrationSnapshotRestorer] HostMigrationResumeCallback invoked more than once. Rejecting reentrancy.");
            return;
        }

        if (_spawnManager == null)
        {
            Debug.LogError("[HostMigrationSnapshotRestorer] _spawnManager is null during HostMigrationResumeCallback.");
            return;
        }

        if (!_startupContext.IsValid || _startupContext.Mode != SessionStartupMode.HostMigrationResume || !runner.IsRunning || !runner.IsServer || !runner.IsResume)
        {
            Debug.LogError("[HostMigrationSnapshotRestorer] Invalid state, context, not server, or not a resume runner during HostMigrationResumeCallback.");
            _hasExecuted = true;
            _spawnManager.ReportSnapshotRestoreResult(false);
            return;
        }

        if (_startupContext.ShouldExecuteInitialSceneBootstrap)
        {
            Debug.LogWarning("[HostMigrationSnapshotRestorer] Ignored HostMigrationResumeCallback because context does not require migration.");
            _hasExecuted = true;
            _spawnManager.ReportSnapshotRestoreResult(false);
            return;
        }

        _hasExecuted = true;
        _restoredDynamicObjects.Clear();
        _restoredSceneObjects.Clear();
        _spawnedThisExecution.Clear();
        _allRestoredObjects.Clear();
        _restoredParticipants.Clear();

        Debug.Log("[HM-MULTI] Executing authoritative snapshot restoration.", this);
        try
        {
            RestoreDynamicObjects(runner);
            RestoreSceneObjects(runner);
            ApplyEntityIdFixups();

            if (!ValidateMatchController(out string validationError))
            {
                Debug.LogWarning($"[HostMigrationSnapshotRestorer] Validation failed: {validationError}");
                Rollback();
                _spawnManager.ReportSnapshotRestoreResult(false);
                ReportRestoreFailure();
                return;
            }

            BuildRestoredParticipantIndex();

            Debug.Log("[HM-MULTI] Snapshot restoration finished successfully.", this);
            _spawnManager.ReconcilePopulationTracker(RestoredObjects);
            _spawnManager.ReconcileEncounterRegistry(RestoredObjects);
            _spawnManager.ReportSnapshotRestoreResult(true, GetRestoredParticipants());
        }
        catch (Exception ex)
        {
            Debug.LogException(ex, this);
            Rollback();
            _spawnManager.ReportSnapshotRestoreResult(false);
            ReportRestoreFailure();
        }
    }

    private void Rollback()
    {
        Debug.LogWarning("[HostMigrationSnapshotRestorer] Rolling back spawned dynamic objects due to failed restore...");
        for (int i = _spawnedThisExecution.Count - 1; i >= 0; i--)
        {
            var no = _spawnedThisExecution[i];
            if (no != null && no.Runner == _runner && _runner.IsRunning && _runner.IsServer)
            {
                _runner.Despawn(no);
            }
        }
        _spawnedThisExecution.Clear();
        _allRestoredObjects.Clear();
        _restoredDynamicObjects.Clear();
        _restoredSceneObjects.Clear();
        _restoredParticipants.Clear();
    }

    private void ReportRestoreFailure()
    {
        Debug.LogWarning(
            "[HM-MULTI] Snapshot restoration failed; lifecycle owner will clean up the replacement.");
    }

    public bool TryGetRestoredDynamicObject(NetworkId previousId, out NetworkObject restoredObject)
    {
        restoredObject = null;
        if (!previousId.IsValid) return false;
        
        if (_restoredDynamicObjects.TryGetValue(previousId, out var obj))
        {
            if (obj != null && obj.Runner == _runner)
            {
                restoredObject = obj;
                return true;
            }
        }
        return false;
    }

    private void RestoreDynamicObjects(NetworkRunner runner)
    {
        foreach (var resumeNO in runner.GetResumeSnapshotNetworkObjects())
        {
            if (resumeNO == null)
                throw new InvalidOperationException("Fusion delivered a null dynamic NetworkObject in snapshot.");
            if (!resumeNO.Id.IsValid)
                throw new InvalidOperationException("Fusion delivered a dynamic NetworkObject with invalid Id in snapshot.");
            if (_restoredDynamicObjects.ContainsKey(resumeNO.Id))
                throw new InvalidOperationException($"Duplicate old NetworkId {resumeNO.Id} in dynamic snapshot.");

            bool hasTrsp = resumeNO.TryGetBehaviour<NetworkTRSP>(out var trsp);
            Vector3 position = hasTrsp ? trsp.Data.Position : Vector3.zero;
            Quaternion rotation = hasTrsp ? trsp.Data.Rotation : Quaternion.identity;
            
            NetworkId oldId = resumeNO.Id;
            
            NetworkObject newObject = null;
            try
            {
                newObject = runner.Spawn(resumeNO, position, rotation, onBeforeSpawned: (r, no) =>
                {
                    _objectBeingRestored = no;
                    no.CopyStateFrom(resumeNO);
                    no.AssignInputAuthority(PlayerRef.None);
                });
            }
            finally
            {
                _objectBeingRestored = null;
            }

            if (newObject == null)
                throw new InvalidOperationException($"Runner.Spawn returned null for restored object {oldId}.");
            if (newObject.Runner != runner)
                throw new InvalidOperationException($"Runner.Spawn returned object {oldId} belonging to another runner.");
            if (!newObject.Id.IsValid)
                throw new InvalidOperationException($"Runner.Spawn returned object {oldId} with invalid new Id.");

            _restoredDynamicObjects.Add(oldId, newObject);
            _spawnedThisExecution.Add(newObject);
            _allRestoredObjects.Add(newObject);

        }
    }

    private void RestoreSceneObjects(NetworkRunner runner)
    {
        var oldScene = runner.SceneManager.MainRunnerScene;
        if (!oldScene.IsValid() || !oldScene.isLoaded)
            throw new InvalidOperationException("MainRunnerScene is not valid or loaded during scene object restoration.");

        foreach (var pair in runner.GetResumeSnapshotNetworkSceneObjects())
        {
            NetworkObject currentSceneObject = pair.Item1;
            NetworkObjectHeaderPtr previousState = pair.Item2;

            if (currentSceneObject == null)
                throw new InvalidOperationException("Fusion delivered a null currentSceneObject in scene snapshot.");
            if (!previousState.Id.IsValid)
                throw new InvalidOperationException("Fusion delivered a scene snapshot with invalid previousState Id.");
            if (_restoredSceneObjects.ContainsKey(previousState.Id))
                throw new InvalidOperationException($"Duplicate previousState.Id {previousState.Id} in scene snapshot.");
            if (currentSceneObject.Runner != runner)
                throw new InvalidOperationException($"Scene object {previousState.Id} belongs to another runner.");
            if (!currentSceneObject.Id.IsValid)
                throw new InvalidOperationException($"Scene object {previousState.Id} has invalid current Id.");
            if (currentSceneObject.gameObject.scene != oldScene)
                throw new InvalidOperationException($"Scene object {previousState.Id} belongs to scene {currentSceneObject.gameObject.scene.name}, not {oldScene.name}.");

            currentSceneObject.CopyStateFrom(previousState);
            _restoredSceneObjects.Add(previousState.Id, currentSceneObject);
            _allRestoredObjects.Add(currentSceneObject);
        }
    }

    private static bool IsCorpse(NetworkObject body) =>
        NetworkSpawnManager.IsLootableCorpse(body) ||
        (body.TryGetBehaviour(out PlayerCharacter character) && !character.IsAlive);

    private void ApplyEntityIdFixups()
    {
        foreach (var obj in _restoredDynamicObjects.Values)
        {
            if (obj.TryGetBehaviour<NetworkProjectile>(out var p))
            {
                EntityId oldOwner = new EntityId(p.GetRestoredOwnerEntityIdValue());
                if (oldOwner.Value != 0)
                {
                    NetworkId oldNetId = new NetworkId { Raw = (uint)oldOwner.Value };
                    if (_restoredDynamicObjects.TryGetValue(oldNetId, out NetworkObject resolvedDynamic))
                    {
                        p.SetRestoredOwnerEntityId(new EntityId((int)resolvedDynamic.Id.Raw));
                        if (resolvedDynamic.TryGetBehaviour<DamageResolver>(out var ownerResolver))
                        {
                            p.SetRestoredDamageResolver(ownerResolver);
                        }
                    }
                    else if (p.CanOutliveRestoredOwner)
                    {
                        // An ability projectile keeps flying after its shooter left: it committed the participant and
                        // resolves its own damage, so only the stale entity id is dropped.
                        p.DetachRestoredOwner();
                    }
                    else
                    {
                        // The flight cannot resolve damage or attribution without its shooter. Losing one projectile is
                        // better than failing the whole restore.
                        Debug.LogWarning(
                            $"[HostMigrationSnapshotRestorer] Expiring a restored NetworkProjectile: its shooter {oldOwner.Value} is not part of the snapshot.",
                            this);
                        p.ExpireRestoredProjectile();
                    }
                }
                else if (p.GetRestoredHazardIdValue() != 0)
                {
                    RemapTrapProjectile(p);
                }
            }

            if (obj.TryGetBehaviour<NetworkTrap>(out var trap))
            {
                EntityId oldCaster = new EntityId(trap.GetRestoredCasterEntityIdValue());
                if (oldCaster.Value != 0)
                {
                    NetworkId oldNetId = new NetworkId { Raw = (uint)oldCaster.Value };
                    if (_restoredDynamicObjects.TryGetValue(oldNetId, out NetworkObject resolvedDynamic))
                    {
                        trap.SetRestoredCasterEntityId(new EntityId((int)resolvedDynamic.Id.Raw));
                    }
                    else if (trap.HasRestoredCommittedCaster)
                    {
                        // The caster's avatar is gone (extraction, defeat, disconnect) but the trap committed its
                        // participant at placement: it keeps working and crediting, detached from the stale id.
                        trap.DetachRestoredCaster();
                    }
                    else
                    {
                        // Legacy state without a committed participant: the caster cannot be resolved, so failing the
                        // whole restore would be worse than losing the trap: it expires on its next tick instead.
                        Debug.LogWarning(
                            $"[HostMigrationSnapshotRestorer] Expiring a restored NetworkTrap: its caster {oldCaster.Value} is not part of the snapshot.",
                            this);
                        trap.ExpireRestoredTrap();
                    }
                }
            }

            // Enemies are spawned (dynamic) objects, so the effect on an enemy is restored here. The effect's own
            // timers and values are copied state; only its source, a player avatar, needs remapping. A source that
            // is not in the snapshot (for example a player who left) cancels the effect instead of aborting the
            // whole restore: the damage must never be credited to a stale or reused EntityId.
            if (obj.TryGetBehaviour<ImmobilizeEffect>(out var immobilize) && immobilize.HasRestoredActiveEffect)
            {
                EntityId oldSource = new EntityId(immobilize.GetRestoredSourceEntityIdValue());
                NetworkId oldNetId = new NetworkId { Raw = (uint)oldSource.Value };
                if (oldSource.Value != 0 &&
                    _restoredDynamicObjects.TryGetValue(oldNetId, out NetworkObject resolvedDynamic))
                {
                    immobilize.SetRestoredSourceEntityId(new EntityId((int)resolvedDynamic.Id.Raw));
                }
                else
                {
                    Debug.LogWarning(
                        $"[HostMigrationSnapshotRestorer] Cancelled a restored ImmobilizeEffect: its source {oldSource.Value} is not part of the snapshot.",
                        this);
                    immobilize.CancelRestoredEffect();
                }
            }

            // A rival player held by a trap carries the same kind of source: remap it, keep it detached when only its
            // participant survives, or end the restored immobilization and damage together for legacy state.
            if (obj.TryGetBehaviour<PlayerImmobilizationNetworkEffect>(out var playerImmobilization) &&
                playerImmobilization.HasRestoredPeriodicDamage)
            {
                EntityId oldSource = new EntityId(playerImmobilization.GetRestoredSourceEntityIdValue());
                NetworkId oldNetId = new NetworkId { Raw = (uint)oldSource.Value };
                if (oldSource.Value != 0 &&
                    _restoredDynamicObjects.TryGetValue(oldNetId, out NetworkObject resolvedDynamic))
                {
                    playerImmobilization.SetRestoredSourceEntityId(new EntityId((int)resolvedDynamic.Id.Raw));
                }
                else if (playerImmobilization.HasRestoredCommittedSource)
                {
                    // The source avatar is gone but its participant is committed: the damage keeps running and
                    // contributing, detached from the stale id.
                    playerImmobilization.DetachRestoredSource();
                }
                else
                {
                    Debug.LogWarning(
                        $"[HostMigrationSnapshotRestorer] Cancelled a restored player trap immobilization: its damage source {oldSource.Value} is not part of the snapshot.",
                        this);
                    playerImmobilization.CancelRestoredPeriodicDamage();
                }
            }

            if (obj.TryGetBehaviour<PlayerExtractionController>(out var e))
            {
                EntityId oldZone = new EntityId(e.GetRestoredActiveZoneIdValue());
                if (oldZone.Value != 0)
                {
                    NetworkId oldNetId = new NetworkId { Raw = (uint)oldZone.Value };
                    if (_restoredSceneObjects.TryGetValue(oldNetId, out NetworkObject resolvedScene))
                    {
                        e.SetRestoredActiveZoneId(new EntityId((int)resolvedScene.Id.Raw));
                    }
                    else
                    {
                        throw new InvalidOperationException($"Cannot resolve old EntityId {oldZone.Value} for PlayerExtractionController active zone in scene objects.");
                    }
                }
            }

            if (obj.TryGetBehaviour<NetworkRaidParticipant>(out var participant))
            {
                NetworkId oldAvatarId = participant.CurrentAvatarId;
                if (oldAvatarId.IsValid)
                {
                    if (_restoredDynamicObjects.TryGetValue(oldAvatarId, out NetworkObject restoredAvatar))
                    {
                        participant.SetRestoredCurrentAvatar(restoredAvatar.Id);
                    }
                    else
                    {
                        throw new InvalidOperationException($"Cannot resolve old avatar {oldAvatarId} for restored raid participant.");
                    }
                }
            }

            if (obj.TryGetBehaviour<RaidAvatarParticipantLink>(out var avatarLink))
            {
                NetworkId oldParticipantId = avatarLink.ParticipantId;
                if (oldParticipantId.IsValid)
                {
                    if (_restoredDynamicObjects.TryGetValue(oldParticipantId, out NetworkObject restoredParticipant))
                    {
                        avatarLink.SetRestoredParticipant(restoredParticipant.Id);
                    }
                    else if (IsCorpse(obj))
                    {
                        // TASK-403: a corpse outlives its participant (a departed Abandon, or an earlier roster seal). Only the
                        // stale link is dropped: failing here would end the Raid for everybody.
                        avatarLink.SetRestoredParticipant(default);
                    }
                    else
                    {
                        throw new InvalidOperationException($"Cannot resolve old participant {oldParticipantId} for restored avatar.");
                    }
                }
            }

            if (obj.TryGetBehaviour<EntityElevationNetworkController>(out var elevation))
            {
                int oldAttackerVal = elevation.GetRestoredFallCauseAttackerIdValue();
                if (oldAttackerVal != 0)
                {
                    NetworkId oldNetId = new NetworkId { Raw = unchecked((uint)oldAttackerVal) };
                    if (_restoredDynamicObjects.TryGetValue(oldNetId, out NetworkObject resolvedAttacker))
                    {
                        elevation.SetRestoredFallCauseAttackerId(new EntityId(unchecked((int)resolvedAttacker.Id.Raw)));
                    }
                    else
                    {
                        elevation.SetRestoredFallCauseAttackerId(default);
                    }
                }

                // Remap ActiveConnectionNetworkIdValue across both scene-placed and dynamic connections (TASK-353/356).
                int oldConnectionVal = elevation.GetRestoredActiveConnectionNetworkIdValue();
                if (oldConnectionVal != 0)
                {
                    NetworkId oldConnNetId = new NetworkId { Raw = unchecked((uint)oldConnectionVal) };
                    if (_restoredSceneObjects.TryGetValue(oldConnNetId, out NetworkObject resolvedSceneConn))
                    {
                        elevation.SetRestoredActiveConnectionNetworkId(resolvedSceneConn.Id);
                    }
                    else if (_restoredDynamicObjects.TryGetValue(oldConnNetId, out NetworkObject resolvedDynConn))
                    {
                        elevation.SetRestoredActiveConnectionNetworkId(resolvedDynConn.Id);
                    }
                    else
                    {
                        elevation.SetRestoredActiveConnectionNetworkId(default);
                    }
                }
            }

            if (obj.TryGetBehaviour<NetworkDeployableConnection>(out var deployableConnection))
            {
                RemapDeployableConnectionIds(deployableConnection);
            }
        }

        // Scene-placed deployable connections & breakable floors live in _restoredSceneObjects (TASK-355/356).
        foreach (var sceneObj in _restoredSceneObjects.Values)
        {
            if (sceneObj != null && sceneObj.TryGetBehaviour<NetworkDeployableConnection>(out var sceneConn))
            {
                RemapDeployableConnectionIds(sceneConn);
            }
        }

        // Reconcile restored broken floors & installed connections if PathfindingGrid is already built.
        PathfindingGrid existingGrid = UnityEngine.Object.FindFirstObjectByType<PathfindingGrid>();
        if (existingGrid != null && existingGrid.IsBuilt)
        {
            existingGrid.ReconcileElevationTopology();
        }
        // ExtractionSanctuary slots are keyed by immutable RaidTeamId,
        // which remains valid across host migration without dynamic EntityId remapping.
    }

    /// <summary>
    /// A trap's projectile has no owner entity: its hazard id is the trap, which supplies damage and causal attribution.
    /// </summary>
    private void RemapTrapProjectile(NetworkProjectile projectile)
    {
        int oldHazardValue = projectile.GetRestoredHazardIdValue();
        NetworkId oldNetId = new NetworkId { Raw = unchecked((uint)oldHazardValue) };
        if ((_restoredSceneObjects.TryGetValue(oldNetId, out NetworkObject trap) ||
             _restoredDynamicObjects.TryGetValue(oldNetId, out trap)) &&
            trap.TryGetBehaviour<DamageResolver>(out var trapResolver))
        {
            projectile.SetRestoredHazardId(new EntityId(unchecked((int)trap.Id.Raw)));
            projectile.SetRestoredDamageResolver(trapResolver);
            return;
        }

        Debug.LogWarning(
            $"[HostMigrationSnapshotRestorer] Expiring a restored NetworkProjectile: its trap {oldHazardValue} is not part of the snapshot.",
            this);
        projectile.ExpireRestoredProjectile();
    }

    private void RemapDeployableConnectionIds(NetworkDeployableConnection deployableConnection)
    {
        int oldOccupantVal = deployableConnection.GetRestoredOccupantIdValue();
        if (oldOccupantVal != 0)
        {
            NetworkId oldNetId = new NetworkId { Raw = unchecked((uint)oldOccupantVal) };
            EntityId remapped = _restoredDynamicObjects.TryGetValue(oldNetId, out NetworkObject resolvedOccupant)
                ? new EntityId(unchecked((int)resolvedOccupant.Id.Raw))
                : default;
            deployableConnection.SetRestoredOccupantId(remapped);
        }

        int oldInstallerVal = deployableConnection.GetRestoredInstallerIdValue();
        if (oldInstallerVal != 0)
        {
            NetworkId oldNetId = new NetworkId { Raw = unchecked((uint)oldInstallerVal) };
            EntityId remapped = _restoredDynamicObjects.TryGetValue(oldNetId, out NetworkObject resolvedInstaller)
                ? new EntityId(unchecked((int)resolvedInstaller.Id.Raw))
                : default;
            deployableConnection.SetRestoredInstallerId(remapped);
        }
    }

    private bool ValidateMatchController(out string errorMessage)
    {
        NetworkMatchController matchController = null;
        int count = 0;

        foreach (var obj in _restoredDynamicObjects.Values)
        {
            if (obj.TryGetBehaviour<NetworkMatchController>(out var mc))
            {
                matchController = mc;
                count++;
            }
        }

        if (count != 1 || matchController == null)
        {
            errorMessage = $"Expected exactly 1 NetworkMatchController in dynamic objects, found {count}.";
            return false;
        }

        if (matchController != _spawnManager.MatchController)
        {
            errorMessage = "NetworkSpawnManager.MatchController does not match the restored NetworkMatchController.";
            return false;
        }
            
        if (!matchController.HasStateAuthority)
        {
            errorMessage = "Host does not have State Authority over the NetworkMatchController.";
            return false;
        }

        if (matchController.Phase != NetworkMatchController.MatchPhase.InProgress)
        {
            errorMessage = $"MatchPhase is {matchController.Phase}, expected InProgress. Cannot resume safely.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private void BuildRestoredParticipantIndex()
    {
        _restoredParticipants.Clear();
        foreach (NetworkObject restoredObject in _restoredDynamicObjects.Values)
        {
            if (restoredObject == null ||
                !restoredObject.TryGetBehaviour(out NetworkRaidParticipant participant))
            {
                continue;
            }

            var profileId = new ProfileId(participant.ProfileId.ToString());
            if (!profileId.IsValid || !_restoredParticipants.TryAdd(profileId, restoredObject))
            {
                throw new InvalidOperationException(
                    $"Restored participant has an invalid or duplicate ProfileId '{profileId}'.");
            }

            Debug.Log(
                $"[HM-MULTI] Restored participant indexed. ProfileId={profileId}, " +
                $"OldPlayerRefDiagnostic={restoredObject.InputAuthority}, NetworkId={restoredObject.Id}.",
                this);
        }
    }
}

public static class HostMigrationRestoreUtility
{
    /// <summary>
    /// Evaluates if the specific NetworkObject associated with the given NetworkBehaviour
    /// is currently being restored by the HostMigrationSnapshotRestorer during a Host Migration.
    /// Used to suppress fresh initializations (e.g. restoring health, transitions) during the HM restore phase,
    /// without suppressing them for newly spawned objects created after the migration completes.
    /// </summary>
    public static bool IsRestoreSpawn(NetworkBehaviour behaviour)
    {
        if (behaviour == null || behaviour.Object == null || behaviour.Runner == null)
            return false;

        var runner = behaviour.Runner;
        
        if (!runner.IsResume)
            return false;

        var restorer = runner.GetComponent<HostMigrationSnapshotRestorer>();
        if (restorer == null)
            return false;

        return restorer.IsRestoringObject(behaviour.Object);
    }
}

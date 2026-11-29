using Fusion;
using UnityEngine;

/// <summary>
/// Trap-only, purifiable player immobilization. The avatar owns the copied deadline; reapplication refreshes it,
/// never stacks. Consumers restrict voluntary movement/sprint only, not attacks, casts or forced displacement.
///
/// A trap application may also carry periodic damage (Doc 11 §14.3): while the immobilization lasts, one tick per
/// interval is dealt through the avatar's same-root <see cref="IDamageResolver"/>, credited to the source. Expiry,
/// purification and Downed/death end both together and never revert damage already dealt. The duration-only
/// <see cref="TryApply(float)"/> carries no damage. All state is [Networked], so a Host Migration restore resumes
/// the same effect; only the source <see cref="EntityId"/> needs remapping (see HostMigrationSnapshotRestorer).
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerImmobilizationNetworkEffect : NetworkBehaviour
{
    [SerializeField] private PlayerCharacter _character;
    [SerializeField] private PurificationNetworkEffect _purificationEffect;

    [Networked] private TickTimer ExpiryTimer { get; set; }
    [Networked] private TickTimer NextTickTimer { get; set; }
    [Networked] private int SourceEntityIdValue { get; set; }
    [Networked] private float DamagePerTick { get; set; }
    [Networked] private float TickIntervalSeconds { get; set; }
    [Networked] private int DamageTypeValue { get; set; }

    private bool _hasSpawned;
    private IDamageResolver _damageResolver;

    public bool IsOwnerConfigured => _character != null && _character.gameObject == gameObject &&
        _purificationEffect != null && _purificationEffect.gameObject == gameObject &&
        _purificationEffect.IsOwnerConfigured;

    private bool HasReadableState => _hasSpawned && Object != null && Object.IsValid && Runner != null;
    private bool CanMutate => HasReadableState && HasStateAuthority && Runner.IsSimulationUpdating && Runner.IsForward;
    private bool HasPeriodicDamage => SourceEntityIdValue != 0 && DamagePerTick > 0f;

    public bool IsReadyToApply => IsOwnerConfigured && CanMutate && _character.CanReceiveStatusEffects;
    public bool IsProtectedFromApplication => IsOwnerConfigured && HasReadableState &&
        _purificationEffect.IsProtectedFromPurifiableStates;

    /// <summary>Safe before Spawned and after Despawned; also clears the observable restriction on Downed/death.</summary>
    public bool IsActive => IsOwnerConfigured && HasReadableState && _character.CanReceiveStatusEffects &&
        !ExpiryTimer.ExpiredOrNotRunning(Runner);

    /// <summary>Entity credited with the periodic damage of the running effect; default when it deals none.</summary>
    public EntityId PeriodicDamageSourceId => new EntityId(SourceEntityIdValue);

    public override void Spawned()
    {
        // CopyStateFrom already restored the deadline and the periodic damage. Only local readiness is rebuilt here.
        _hasSpawned = true;
        if (!IsOwnerConfigured)
            Debug.LogError($"{nameof(PlayerImmobilizationNetworkEffect)} requires same-root PlayerCharacter and PurificationNetworkEffect references.", this);
        ResolveDamageResolver();
    }

    public override void Despawned(NetworkRunner runner, bool hasState) => _hasSpawned = false;

    /// <summary>Immobilizes for <paramref name="durationSeconds"/> without periodic damage, replacing any previous damage.</summary>
    public bool TryApply(float durationSeconds)
    {
        if (!IsReadyToApply || IsProtectedFromApplication) return false;
        if (!(durationSeconds > 0f) || float.IsInfinity(durationSeconds))
        {
            Debug.LogError($"{nameof(PlayerImmobilizationNetworkEffect)} duration must be finite and greater than zero.", this);
            return false;
        }

        ExpiryTimer = TickTimer.CreateFromSeconds(Runner, durationSeconds);
        ClearPeriodicDamage();
        return true;
    }

    /// <summary>
    /// Immobilizes and starts periodic damage credited to <paramref name="sourceId"/>, the first tick one interval
    /// from now. Reapplying refreshes: the deadline and tick timer restart and the latest values replace the previous
    /// ones, so there is never more than one effect (and never a doubled tick). A zero <paramref name="damagePerTick"/>
    /// immobilizes without damage. Returns false without any change when the effect cannot be applied.
    /// </summary>
    public bool TryApply(EntityId sourceId, float durationSeconds, float damagePerTick, float tickIntervalSeconds,
        DamageType damageType)
    {
        if (!IsReadyToApply || IsProtectedFromApplication) return false;
        if (sourceId.Value == 0)
        {
            Debug.LogError($"{nameof(PlayerImmobilizationNetworkEffect)} requires a valid source entity.", this);
            return false;
        }

        if (!ImmobilizeRules.TryValidateConfiguration(durationSeconds, damagePerTick, tickIntervalSeconds, out string error))
        {
            Debug.LogError($"{nameof(PlayerImmobilizationNetworkEffect)} rejected its configuration: {error}", this);
            return false;
        }

        if (damagePerTick > 0f && !ResolveDamageResolver())
        {
            Debug.LogError($"{nameof(PlayerImmobilizationNetworkEffect)} requires an {nameof(IDamageResolver)} on the avatar to apply periodic damage.", this);
            return false;
        }

        ExpiryTimer = TickTimer.CreateFromSeconds(Runner, durationSeconds);
        SourceEntityIdValue = sourceId.Value;
        DamagePerTick = damagePerTick;
        TickIntervalSeconds = tickIntervalSeconds;
        DamageTypeValue = (int)damageType;
        NextTickTimer = TickTimer.CreateFromSeconds(Runner, tickIntervalSeconds);
        return true;
    }

    public bool TryPurify()
    {
        if (!CanMutate || !IsActive) return false;
        EndEffect();
        return true;
    }

    public override void FixedUpdateNetwork()
    {
        if (!CanMutate) return;
        if (!ExpiryTimer.IsRunning)
        {
            if (HasPeriodicDamage) ClearPeriodicDamage();
            return;
        }

        // A tick falling on the last instant of the duration still lands, as for creatures; a Downed or dead
        // avatar ends the effect without another tick.
        bool targetAvailable = IsOwnerConfigured && _character.CanReceiveStatusEffects;
        ImmobilizeStep step = ImmobilizeRules.Decide(true, targetAvailable, ExpiryTimer.Expired(Runner),
            HasPeriodicDamage && NextTickTimer.Expired(Runner));

        if ((step & ImmobilizeStep.ApplyTick) != 0)
        {
            ApplyTick();
            // Re-armed from the tick that fired it, so intervals do not drift; one tick per simulation tick at most.
            NextTickTimer = TickTimer.CreateFromSeconds(Runner, TickIntervalSeconds);
            if (!_character.CanReceiveStatusEffects) step |= ImmobilizeStep.End;
        }

        if ((step & ImmobilizeStep.End) != 0) EndEffect();
    }

    private void ApplyTick()
    {
        if (!ResolveDamageResolver())
        {
            Debug.LogError($"{nameof(PlayerImmobilizationNetworkEffect)} lost its {nameof(IDamageResolver)}; its periodic damage ends.", this);
            ClearPeriodicDamage();
            return;
        }

        var request = new DamageRequest(new EntityId(SourceEntityIdValue), _character.Id, DamagePerTick,
            (DamageType)DamageTypeValue, Vector2.zero, transform.position, Runner.Tick.Raw);
        _damageResolver.Resolve(in request);
    }

    private void EndEffect()
    {
        ExpiryTimer = TickTimer.None;
        ClearPeriodicDamage();
    }

    private void ClearPeriodicDamage()
    {
        NextTickTimer = TickTimer.None;
        SourceEntityIdValue = 0;
        DamagePerTick = 0f;
        TickIntervalSeconds = 0f;
        DamageTypeValue = 0;
    }

    private bool ResolveDamageResolver()
    {
        if (_damageResolver == null) _damageResolver = GetComponent<IDamageResolver>();
        return _damageResolver != null;
    }

    // Host Migration remap hooks, used by HostMigrationSnapshotRestorer only.
    internal bool HasRestoredPeriodicDamage => Object != null && Object.IsValid && HasPeriodicDamage;
    internal int GetRestoredSourceEntityIdValue() => SourceEntityIdValue;
    internal void SetRestoredSourceEntityId(EntityId newSourceId) => SourceEntityIdValue = newSourceId.Value;

    /// <summary>
    /// Ends a restored effect whose source could not be remapped, immobilization and damage together, so no
    /// damage is credited to a stale id.
    /// </summary>
    internal void CancelRestoredPeriodicDamage()
    {
        if (!HasRestoredPeriodicDamage || !HasStateAuthority) return;

        EndEffect();
    }
}

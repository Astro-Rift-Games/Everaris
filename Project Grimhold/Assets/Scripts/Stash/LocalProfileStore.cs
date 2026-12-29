using System;
using System.Collections.Generic;
using UnityEngine;
using static ProfileInventoryRules;

/// <summary>
/// Atomic application-level operations over the local profile aggregate.
/// </summary>
public sealed class LocalProfileStore : IMissionClaimService
{
    private readonly object _sync = new();
    private readonly ILocalProfileRepository _repository;
    private readonly ProfileId _profileId;
    private readonly LootDefinitionCatalog _lootCatalog;
    private readonly MissionDefinitionCatalog _missionCatalog;
    private readonly NarrativeChainCatalog _narrativeChainCatalog;
    private readonly MissionGuildConfiguration _missionGuildConfiguration;
    private readonly GuildRankProgressionConfig _rankProgressionConfigOverride;
    private readonly DailyContractRotationConfig _dailyRotationConfigOverride;
    private readonly WeeklyMissionRotationConfig _weeklyRotationConfigOverride;
    private readonly IMissionClock _missionClock;
    private readonly AbilityDefinitionCatalog _abilityCatalog;
    private readonly HashSet<string> _processedMissionEventIds = new();
    private string _claimWarning;
    private readonly Queue<string> _processedMissionEventQueue = new();
    private const int MaxTrackedMissionEvents = 2000;

    public event Action<ProfileId> ProfileCommitted;
    public event Action<ProfileId, ExperienceApplicationResult> ProgressionCommitted;
    public event Action<MissionId, MissionState> MissionProgressChanged;

    public ProfileId ProfileId => _profileId;
    public LocalProfilePersistenceStatus Status => _repository.Status;
    public string LastError => _repository.LastError;
    public bool IsAvailable => Status == LocalProfilePersistenceStatus.Ready || Status == LocalProfilePersistenceStatus.RecoveredFromBackup;
    public MissionDefinitionCatalog MissionCatalog => _missionCatalog;
    public NarrativeChainCatalog NarrativeChainCatalog => _narrativeChainCatalog;
    public MissionGuildConfiguration MissionGuildConfiguration => _missionGuildConfiguration;
    public IMissionClock MissionClock => _missionClock;
    public LootDefinitionCatalog LootCatalog => _lootCatalog;
    public const int DefaultStashCapacity = 60;
    public int StashCapacity { get; }

    public LocalProfileStore(
        ILocalProfileRepository repository,
        ProfileId profileId,
        LootDefinitionCatalog lootCatalog = null,
        MissionDefinitionCatalog missionCatalog = null,
        AbilityDefinitionCatalog abilityCatalog = null,
        int stashCapacity = DefaultStashCapacity,
        MissionGuildConfiguration missionGuildConfiguration = null,
        IMissionClock missionClock = null,
        GuildRankProgressionConfig rankProgressionConfig = null,
        DailyContractRotationConfig dailyRotationConfig = null,
        WeeklyMissionRotationConfig weeklyRotationConfig = null,
        NarrativeChainCatalog narrativeChainCatalog = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        if (stashCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(stashCapacity));
        StashCapacity = stashCapacity;
        _profileId = profileId;
        _lootCatalog = lootCatalog;
        _missionCatalog = missionCatalog;
        _narrativeChainCatalog = narrativeChainCatalog;
        _missionGuildConfiguration = missionGuildConfiguration;
        _rankProgressionConfigOverride = rankProgressionConfig;
        _dailyRotationConfigOverride = dailyRotationConfig;
        _weeklyRotationConfigOverride = weeklyRotationConfig;
        _missionClock = missionClock ?? SystemUtcMissionClock.Instance;
        _abilityCatalog = abilityCatalog;
    }

    public IReadOnlyList<StashItem> GetStash() =>
        _repository.Snapshot != null ? _repository.Snapshot.Stash : Array.Empty<StashItem>();

    public IReadOnlyList<StashItem> GetLoadout() =>
        _repository.Snapshot != null ? _repository.Snapshot.Loadout : Array.Empty<StashItem>();
    public PreparedEquipmentLoadout GetPreparedEquipment() =>
        _repository.Snapshot != null ? _repository.Snapshot.PreparedEquipment : default;
    public PendingLoadoutReservation PendingReservation => 
        _repository.Snapshot?.PendingReservation;
    public PendingExtractionCommit PendingExtractionCommit => 
        _repository.Snapshot?.PendingExtractionCommit;
    public PendingDefeatCommit PendingDefeatCommit => _repository.Snapshot?.PendingDefeatCommit;
    public string AdmissionPendingReservationId => _repository.Snapshot?.AdmissionPendingReservationId;

    /// <summary>True while a raid reservation is pending locally or admitted: it owns the loadout, so a pending claim is not resumed automatically (FIX-104 N8).</summary>
    public bool HasActiveRaidReservation =>
        _repository.Snapshot != null && (_repository.Snapshot.PendingReservation != null || !string.IsNullOrEmpty(_repository.Snapshot.AdmissionPendingReservationId));
    /// <summary>
    /// Remains true after the pending backend commit is acknowledged and cleared.
    /// Departure cleanup must match this participation, not a previous Raid's receipt.
    /// </summary>
    public bool HasCommittedExtraction(string raidId)
    {
        if (string.IsNullOrEmpty(raidId) || _repository.Snapshot == null) return false;
        foreach (ExtractionReceipt receipt in _repository.Snapshot.AppliedExtractionReceipts)
        {
            if (receipt.ProfileId == _profileId && string.Equals(receipt.RaidId, raidId, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public long GetCurrency() =>
        _repository.Snapshot != null ? _repository.Snapshot.Currency : LocalProfileSnapshot.InitialCurrency;
    public int GetLevel() =>
        _repository.Snapshot != null ? _repository.Snapshot.Level : ExperienceCurve.InitialLevel;
    public long GetCurrentExperience() =>
        _repository.Snapshot != null ? _repository.Snapshot.CurrentExperience : 0L;
    public int GetLastAppliedProgressionResultSequence() =>
        _repository.Snapshot != null ? _repository.Snapshot.LastAppliedProgressionResultSequence : 0;
    public int RemoteRevision =>
        _repository.Snapshot != null ? _repository.Snapshot.RemoteRevision : 0;
    public int InventorySchemaVersion => _repository.Snapshot?.InventorySchemaVersion ?? 1;

    /// <summary>
    /// Gold the server charges for an attribute respec (TASK-304), or null until the backend reported it.
    /// Runtime-only: it is never persisted, so a stale local value cannot outlive a server configuration change.
    /// </summary>
    public int? RespecCost { get; private set; }

    public void SetRespecCost(int cost)
    {
        if (cost >= 0) RespecCost = cost;
    }
    public bool RequiresEquipmentHydration => _repository.Snapshot?.RequiresEquipmentHydration ?? true;

    public IReadOnlyList<MissionInstanceState> GetActiveMissions() =>
        _repository.Snapshot != null ? _repository.Snapshot.ActiveMissions : Array.Empty<MissionInstanceState>();

    public PreparedAbilityLoadout GetPreparedAbilities()
    {
        lock (_sync)
        {
            LocalProfileSnapshot snapshot = _repository.Snapshot;
            return IsAvailable && snapshot != null && snapshot.ProfileId == _profileId
                ? snapshot.PreparedAbilities
                : default;
        }
    }

    public QuickSlotBindings GetQuickSlots()
    {
        lock (_sync)
        {
            LocalProfileSnapshot snapshot = _repository.Snapshot;
            return IsAvailable && snapshot != null && snapshot.ProfileId == _profileId
                ? snapshot.QuickSlots
                : default;
        }
    }

    /// <summary>
    /// Commits Quick Slot bindings. Bindings only reference loot definitions, so this never
    /// touches Stash, Loadout, Origin or amounts and, unlike equipment, is not blocked by
    /// Ready or a pending reservation. Whether the definition is present in the Inventory the
    /// player is looking at is checked by the caller, because the Loadout is reserved or
    /// empty while in Raid.
    /// </summary>
    public StashOperationResult TrySetQuickSlots(QuickSlotBindings bindings)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return StashOperationResult.PersistenceFailed;
            }

            for (int i = 0; i < QuickSlotBindings.SlotCount; i++)
            {
                if (bindings.IsAssigned(i) &&
                    (_lootCatalog == null ||
                     !_lootCatalog.TryGet(bindings.Get(i).Value, out LootDefinition definition) ||
                     !definition.QuickSlotCompatible))
                {
                    return StashOperationResult.InvalidInventory;
                }
            }

            if (current.QuickSlots == bindings)
            {
                return StashOperationResult.Success;
            }

            LocalProfileSnapshot next = current.Clone();
            next.QuickSlots = bindings;
            return Commit(next);
        }
    }

    /// <summary>
    /// Captures the confirmed attributes and prepared abilities for Raid admission in one
    /// aggregate read. The unlocked repertoire remains local and is used only to revalidate the
    /// two transported identities before they cross the Town-to-Raid boundary.
    /// </summary>
    public bool TryGetRaidAdmissionAbilitySnapshot(
        out CharacterAttributeState characterAttributes,
        out PreparedAbilityLoadout preparedAbilities,
        out string error)
    {
        lock (_sync)
        {
            characterAttributes = default;
            preparedAbilities = default;
            error = null;

            LocalProfileSnapshot snapshot = _repository.Snapshot;
            if (!IsAvailable || snapshot == null || snapshot.ProfileId != _profileId)
            {
                error = "The local profile is unavailable for Raid admission.";
                return false;
            }

            if (!PreparedAbilityLoadout.TryValidate(
                    snapshot.PreparedAbilities,
                    snapshot.UnlockedAbilities,
                    snapshot.CharacterAttributes,
                    _abilityCatalog,
                    out error))
            {
                return false;
            }

            characterAttributes = snapshot.CharacterAttributes;
            preparedAbilities = snapshot.PreparedAbilities;
            return true;
        }
    }

    public IReadOnlyList<AbilityId> GetUnlockedAbilities()
    {
        lock (_sync)
        {
            LocalProfileSnapshot snapshot = _repository.Snapshot;
            if (!IsAvailable || snapshot == null || snapshot.ProfileId != _profileId)
            {
                return Array.Empty<AbilityId>();
            }

            var result = new AbilityId[snapshot.UnlockedAbilities.Count];
            snapshot.UnlockedAbilities.CopyTo(result);
            return result;
        }
    }

    public bool IsAbilityUnlocked(AbilityId abilityId)
    {
        if (!abilityId.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            LocalProfileSnapshot snapshot = _repository.Snapshot;
            if (!IsAvailable || snapshot == null || snapshot.ProfileId != _profileId)
            {
                return false;
            }

            return snapshot.UnlockedAbilities.Contains(abilityId);
        }
    }

    public AbilityUnlockResult TryUnlockAbility(AbilityId abilityId)
    {
        if (!abilityId.IsValid)
        {
            return AbilityUnlockResult.InvalidAbility;
        }

        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return AbilityUnlockResult.ProfileUnavailable;
            }

            AbilityUnlockResult validation = ValidateAbilityUnlock(current, abilityId);
            if (validation != AbilityUnlockResult.Success)
            {
                return validation;
            }

            LocalProfileSnapshot next = current.Clone();
            next.UnlockedAbilities.Add(abilityId);
            return Commit(next) == StashOperationResult.Success
                ? AbilityUnlockResult.Success
                : AbilityUnlockResult.PersistenceFailed;
        }
    }

    /// <summary>
    /// Evaluates whether an ability purchase is valid against current local profile state.
    /// Does not mutate state or commit.
    /// </summary>
    public AbilityPurchaseResult EvaluateAbilityPurchase(AbilityId abilityId, long price)
    {
        if (!abilityId.IsValid)
        {
            return AbilityPurchaseResult.InvalidAbility;
        }

        if (price <= 0)
        {
            return AbilityPurchaseResult.InvalidPrice;
        }

        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return AbilityPurchaseResult.ProfileUnavailable;
            }

            if (current.PendingReservation != null)
            {
                return AbilityPurchaseResult.ReservationPending;
            }

            switch (ValidateAbilityUnlock(current, abilityId))
            {
                case AbilityUnlockResult.UnknownAbility:
                    return AbilityPurchaseResult.UnknownAbility;
                case AbilityUnlockResult.AlreadyUnlocked:
                    return AbilityPurchaseResult.AlreadyUnlocked;
            }

            if (current.Currency < price)
            {
                return AbilityPurchaseResult.InsufficientCurrency;
            }

            return AbilityPurchaseResult.Success;
        }
    }

    /// <summary>
    /// Applies a confirmed authoritative ability purchase from the backend.
    /// Sets new balance (or debits price), adds ability to UnlockedAbilities, and updates remote revision.
    /// </summary>
    public AbilityPurchaseResult ApplyConfirmedAbilityPurchase(AbilityId abilityId, long price, int remoteRevision, long? newBalance = null)
    {
        if (!abilityId.IsValid)
        {
            return AbilityPurchaseResult.InvalidAbility;
        }

        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return AbilityPurchaseResult.ProfileUnavailable;
            }

            LocalProfileSnapshot next = current.Clone();
            next.Currency = newBalance ?? (next.Currency - price);
            if (!next.UnlockedAbilities.Contains(abilityId))
            {
                next.UnlockedAbilities.Add(abilityId);
            }
            next.RemoteRevision = remoteRevision;
            return Commit(next) == StashOperationResult.Success
                ? AbilityPurchaseResult.Success
                : AbilityPurchaseResult.PersistenceFailed;
        }
    }

    /// <summary>
    /// Debits <paramref name="price"/> Currency and unlocks the ability in one transaction.
    /// Attribute requirements do not condition acquisition; an owned ability cannot be bought again.
    /// </summary>
    public AbilityPurchaseResult TryPurchaseAbility(AbilityId abilityId, long price)
    {
        var eval = EvaluateAbilityPurchase(abilityId, price);
        if (eval != AbilityPurchaseResult.Success)
        {
            return eval;
        }

        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            LocalProfileSnapshot next = current.Clone();
            next.Currency -= price;
            next.UnlockedAbilities.Add(abilityId);
            return Commit(next) == StashOperationResult.Success
                ? AbilityPurchaseResult.Success
                : AbilityPurchaseResult.PersistenceFailed;
        }
    }

    private AbilityUnlockResult ValidateAbilityUnlock(LocalProfileSnapshot candidate, AbilityId abilityId)
    {
        if (!abilityId.IsValid)
        {
            return AbilityUnlockResult.InvalidAbility;
        }

        if (_abilityCatalog == null || !_abilityCatalog.TryGet(abilityId, out _))
        {
            return AbilityUnlockResult.UnknownAbility;
        }

        return candidate.UnlockedAbilities.Contains(abilityId)
            ? AbilityUnlockResult.AlreadyUnlocked
            : AbilityUnlockResult.Success;
    }

    public AbilityPreparationResult TrySetPreparedAbility(
        UniversalAbilitySlot slot,
        AbilityId abilityId)
    {
        if (!PreparedAbilityLoadout.IsKnownSlot(slot))
        {
            return AbilityPreparationResult.InvalidSlot;
        }

        if (!abilityId.IsValid)
        {
            return AbilityPreparationResult.InvalidAbility;
        }

        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return AbilityPreparationResult.ProfileUnavailable;
            }

            if (_abilityCatalog == null || !_abilityCatalog.TryGet(abilityId, out AbilityDefinition definition))
            {
                return AbilityPreparationResult.UnknownAbility;
            }

            if (!current.UnlockedAbilities.Contains(abilityId))
            {
                return AbilityPreparationResult.AbilityNotUnlocked;
            }

            UniversalAbilitySlot otherSlot = slot == UniversalAbilitySlot.Slot1
                ? UniversalAbilitySlot.Slot2
                : UniversalAbilitySlot.Slot1;
            if (current.PreparedAbilities.Get(otherSlot) == abilityId)
            {
                return AbilityPreparationResult.DuplicateAbility;
            }

            if (!definition.AreAttributeRequirementsSatisfiedBy(current.CharacterAttributes))
            {
                return AbilityPreparationResult.AttributeRequirementsNotMet;
            }

            PreparedAbilityLoadout candidate = current.PreparedAbilities.With(slot, abilityId);
            if (!PreparedAbilityLoadout.TryValidate(
                    candidate,
                    current.UnlockedAbilities,
                    current.CharacterAttributes,
                    _abilityCatalog,
                    out _))
            {
                return AbilityPreparationResult.InvalidPreparedState;
            }

            LocalProfileSnapshot next = current.Clone();
            next.PreparedAbilities = candidate;
            return Commit(next) == StashOperationResult.Success
                ? AbilityPreparationResult.Success
                : AbilityPreparationResult.PersistenceFailed;
        }
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>
    /// Developer/test tooling only: clears the whole unlocked repertoire and both prepared slots in one
    /// transaction. Gameplay acquisition stays permanent; no production flow calls this.
    /// </summary>
    public bool TryResetAbilityRepertoire()
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return false;
            }

            if (current.UnlockedAbilities.Count == 0 && !current.PreparedAbilities.Slot1.IsValid
                && !current.PreparedAbilities.Slot2.IsValid)
            {
                return false;
            }

            LocalProfileSnapshot next = current.Clone();
            next.UnlockedAbilities.Clear();
            next.PreparedAbilities = default;
            return Commit(next) == StashOperationResult.Success;
        }
    }
#endif

    public AbilityPreparationResult TryClearPreparedAbility(UniversalAbilitySlot slot)
    {
        if (!PreparedAbilityLoadout.IsKnownSlot(slot))
        {
            return AbilityPreparationResult.InvalidSlot;
        }

        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return AbilityPreparationResult.ProfileUnavailable;
            }

            if (!current.PreparedAbilities.Get(slot).IsValid)
            {
                return AbilityPreparationResult.Success;
            }

            PreparedAbilityLoadout candidate = current.PreparedAbilities.Without(slot);
            if (!PreparedAbilityLoadout.TryValidate(
                    candidate,
                    current.UnlockedAbilities,
                    current.CharacterAttributes,
                    _abilityCatalog,
                    out _))
            {
                return AbilityPreparationResult.InvalidPreparedState;
            }

            LocalProfileSnapshot next = current.Clone();
            next.PreparedAbilities = candidate;
            return Commit(next) == StashOperationResult.Success
                ? AbilityPreparationResult.Success
                : AbilityPreparationResult.PersistenceFailed;
        }
    }
    public GuildRankProgressionConfig GetRankProgressionConfig()
    {
        if (_rankProgressionConfigOverride != null) return _rankProgressionConfigOverride;
        if (_missionGuildConfiguration != null) return _missionGuildConfiguration.BuildRankProgressionConfig();
        return GuildRankProgressionConfig.Default;
    }

    public DailyContractRotationConfig GetDailyRotationConfig()
    {
        if (_dailyRotationConfigOverride != null) return _dailyRotationConfigOverride;
        if (_missionGuildConfiguration != null) return _missionGuildConfiguration.BuildDailyRotationConfig();
        return DailyContractRotationConfig.Default;
    }

    public WeeklyMissionRotationConfig GetWeeklyRotationConfig()
    {
        if (_weeklyRotationConfigOverride != null) return _weeklyRotationConfigOverride;
        if (_missionGuildConfiguration != null) return _missionGuildConfiguration.BuildWeeklyRotationConfig();
        return WeeklyMissionRotationConfig.Default;
    }

    public int GuildReputation => _repository.Snapshot?.GuildReputation ?? 0;
    public MissionRank GuildRank => GuildRankProgressionRules.ResolveRank(GuildReputation, GetRankProgressionConfig());
    public GuildRankProgress GetGuildRankProgress() => GuildRankProgressionRules.GetProgress(GuildReputation, GetRankProgressionConfig());

    public DailyRotationWindow GetCurrentDailyRotationWindow()
    {
        return DailyContractRotationEngine.ComputeWindow(_missionClock.UtcNow, GetDailyRotationConfig());
    }

    public WeeklyRotationWindow GetCurrentWeeklyRotationWindow()
    {
        return WeeklyMissionRotationEngine.ComputeWindow(_missionClock.UtcNow, GetWeeklyRotationConfig());
    }

    public WeeklyMissionRotationState GetWeeklyRotationState()
    {
        lock (_sync)
        {
            return _repository.Snapshot?.WeeklyRotation?.Clone() ?? new WeeklyMissionRotationState();
        }
    }

    /// <summary>
    /// Ensures the active weekly cycle matches the current fixed UTC window, expiring incomplete or
    /// unclaimed prior-cycle weeklies and auto-activating the 7 global weekly missions without manual acceptance.
    /// </summary>
    public bool EnsureWeeklyMissionsCurrent(MissionDefinitionCatalog catalogOverride = null)
    {
        lock (_sync)
        {
            var catalog = catalogOverride ?? _missionCatalog;
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || catalog == null)
            {
                return false;
            }

            var next = current.Clone();
            if (!SynchronizeWeeklyRotation(next, catalog))
            {
                return false;
            }

            return Commit(next) == StashOperationResult.Success;
        }
    }

    /// <summary>
    /// Returns the active global cycle's weekly MissionDefinitions after ensuring auto-activation/rollover.
    /// </summary>
    public IReadOnlyList<MissionDefinition> GetWeeklyMissions(MissionDefinitionCatalog catalogOverride = null)
    {
        var catalog = catalogOverride ?? _missionCatalog;
        if (catalog == null)
        {
            return Array.Empty<MissionDefinition>();
        }

        EnsureWeeklyMissionsCurrent(catalog);

        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current?.WeeklyRotation == null)
            {
                return Array.Empty<MissionDefinition>();
            }

            var result = new List<MissionDefinition>(current.WeeklyRotation.ActiveWeeklyMissionIds.Count);
            for (int i = 0; i < current.WeeklyRotation.ActiveWeeklyMissionIds.Count; i++)
            {
                MissionId id = current.WeeklyRotation.ActiveWeeklyMissionIds[i];
                if (catalog.TryGet(id.Value, out var def) && def != null)
                {
                    result.Add(def);
                }
            }
            return result;
        }
    }

    /// <summary>
    /// Counts only contracts that consume the normal/unique 3-slot limit (excludes MissionType.Semanal).
    /// </summary>
    public int CountOccupiedContractSlots(
        IReadOnlyList<MissionInstanceState> missions = null,
        MissionDefinitionCatalog catalogOverride = null)
    {
        var list = missions ?? GetActiveMissions();
        var catalog = catalogOverride ?? _missionCatalog;
        if (list == null) return 0;

        int count = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var instance = list[i];
            if (instance.State != MissionState.Activa &&
                instance.State != MissionState.PendienteDeReclamar &&
                instance.State != MissionState.Completada)
            {
                continue;
            }

            if (catalog != null && catalog.TryGet(instance.MissionId.Value, out var def) && def != null)
            {
                if (!MissionLifecycleRules.CountsTowardActiveContractSlotLimit(def.Type))
                {
                    continue;
                }
            }
            count++;
        }
        return count;
    }

    public bool IsNarrativeChainMission(MissionId missionId) =>
        _narrativeChainCatalog != null && _narrativeChainCatalog.IsChainMission(missionId);

    public NarrativeChainStatus EvaluateNarrativeChain(
        NarrativeChainDefinition chain,
        NarrativeChainCatalog catalogOverride = null)
    {
        var snapshot = _repository.Snapshot;
        if (!IsAvailable || snapshot == null || chain == null)
        {
            return NarrativeChainRules.Evaluate(chain, MissionRank.E, null, null);
        }

        MissionRank currentRank = GuildRankProgressionRules.ResolveRank(snapshot.GuildReputation, GetRankProgressionConfig());
        NarrativeChainProgressState progress = FindChainProgress(snapshot, chain.Id);
        return NarrativeChainRules.Evaluate(chain, currentRank, progress, snapshot.ActiveMissions);
    }

    public StashOperationResult ApplyRemoteNarrativeChains(
        IReadOnlyList<NarrativeChainProgressState> remoteChains)
    {
        if (remoteChains == null)
        {
            return StashOperationResult.InvalidInventory;
        }

        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null)
            {
                return StashOperationResult.InvalidInventory;
            }

            var next = current.Clone();
            bool anyChange = false;

            for (int i = 0; i < remoteChains.Count; i++)
            {
                var remote = remoteChains[i];
                if (remote == null || string.IsNullOrWhiteSpace(remote.ChainId))
                {
                    continue;
                }

                var targetProgress = FindOrCreateChainProgress(next, new NarrativeChainId(remote.ChainId));
                for (int c = 0; c < remote.ClaimedMissionIds.Count; c++)
                {
                    var missionId = new MissionId(remote.ClaimedMissionIds[c]);
                    if (!missionId.IsValid) continue;

                    if (targetProgress.RecordClaim(missionId))
                    {
                        anyChange = true;
                    }

                    int activeIdx = next.ActiveMissions.FindIndex(m => m.MissionId == missionId);
                    if (activeIdx >= 0 && next.ActiveMissions[activeIdx].State != MissionState.Reclamada)
                    {
                        next.ActiveMissions[activeIdx].State = MissionState.Reclamada;
                        next.ActiveMissions[activeIdx].PendingClaim = null;
                        anyChange = true;
                    }
                    else if (activeIdx < 0)
                    {
                        next.ActiveMissions.Add(new MissionInstanceState(missionId, MissionState.Reclamada));
                        anyChange = true;
                    }
                }
            }

            if (!anyChange)
            {
                return StashOperationResult.Success;
            }

            return Commit(next, synchronizeResourceMissions: false);
        }
    }

    private static NarrativeChainProgressState FindChainProgress(LocalProfileSnapshot snapshot, NarrativeChainId chainId)
    {
        if (snapshot?.NarrativeChains == null || !chainId.IsValid)
        {
            return null;
        }

        for (int i = 0; i < snapshot.NarrativeChains.Count; i++)
        {
            var entry = snapshot.NarrativeChains[i];
            if (entry != null && string.Equals(entry.ChainId, chainId.Value, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    private static NarrativeChainProgressState FindOrCreateChainProgress(LocalProfileSnapshot snapshot, NarrativeChainId chainId)
    {
        var existing = FindChainProgress(snapshot, chainId);
        if (existing != null)
        {
            return existing;
        }

        var created = new NarrativeChainProgressState(chainId.Value);
        snapshot.NarrativeChains.Add(created);
        return created;
    }

    private void RecordNarrativeChainClaim(LocalProfileSnapshot snapshot, MissionId missionId)
    {
        if (_narrativeChainCatalog == null || !missionId.IsValid)
        {
            return;
        }

        if (_narrativeChainCatalog.TryGetChainForMission(missionId, out NarrativeChainDefinition chain, out _))
        {
            var progress = FindOrCreateChainProgress(snapshot, chain.Id);
            progress.RecordClaim(missionId);
        }
    }

    public StashOperationResult ApplyRemoteWeeklyMissions(
        Grimhold.Backend.WeeklyMissionsStateData remoteState,
        MissionDefinitionCatalog catalogOverride = null)
    {
        if (remoteState == null || string.IsNullOrEmpty(remoteState.weekId))
        {
            return StashOperationResult.InvalidInventory;
        }

        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null)
            {
                return StashOperationResult.InvalidInventory;
            }

            var catalog = catalogOverride ?? _missionCatalog;
            var next = current.Clone();
            next.WeeklyRotation ??= new WeeklyMissionRotationState();

            RemoveAllWeeklyInstances(next, catalog, remoteState.missions);

            next.WeeklyRotation.RotationWindowId = remoteState.weekId;
            next.WeeklyRotation.CycleStartUtcIso = remoteState.cycleStartUtc ?? string.Empty;
            next.WeeklyRotation.ExpiresAtUtcIso = remoteState.expiresAtUtc ?? string.Empty;
            next.WeeklyRotation.ActiveWeeklyMissionIds.Clear();

            if (remoteState.missions != null)
            {
                for (int i = 0; i < remoteState.missions.Length; i++)
                {
                    var entry = remoteState.missions[i];
                    if (string.IsNullOrWhiteSpace(entry.missionId)) continue;

                    var missionId = new MissionId(entry.missionId);
                    next.WeeklyRotation.ActiveWeeklyMissionIds.Add(missionId);

                    var parsedState = ParseRemoteWeeklyState(entry.state);
                    var instance = new MissionInstanceState(missionId, parsedState, null, remoteState.weekId);
                    instance.CurrentPhaseIndex = 0;
                    if (entry.currentAmount > 0 || parsedState == MissionState.PendienteDeReclamar || parsedState == MissionState.Reclamada)
                    {
                        instance.ObjectiveProgress[0] = new ObjectiveProgressState(Math.Max(0, entry.currentAmount));
                    }
                    next.ActiveMissions.Add(instance);
                }
            }

            if (remoteState.expiredHistory != null)
            {
                next.WeeklyRotation.ExpiredHistory.Clear();
                for (int i = 0; i < remoteState.expiredHistory.Length; i++)
                {
                    var exp = remoteState.expiredHistory[i];
                    if (string.IsNullOrWhiteSpace(exp.missionId)) continue;
                    next.WeeklyRotation.ExpiredHistory.Add(new ExpiredWeeklyMissionRecord(
                        exp.weekId,
                        new MissionId(exp.missionId),
                        ParseRemoteWeeklyState(exp.previousState),
                        Math.Max(0, exp.currentAmount),
                        Math.Max(1, exp.requiredAmount)));
                }
                while (next.WeeklyRotation.ExpiredHistory.Count > WeeklyMissionRotationState.MaxExpiredHistory)
                {
                    next.WeeklyRotation.ExpiredHistory.RemoveAt(0);
                }
            }

            return Commit(next, synchronizeResourceMissions: false);
        }
    }

    private static MissionState ParseRemoteWeeklyState(string state) => state switch
    {
        "PendienteDeReclamar" => MissionState.PendienteDeReclamar,
        "Completada" => MissionState.Completada,
        "Reclamada" => MissionState.Reclamada,
        "Expirada" => MissionState.Expirada,
        _ => MissionState.Activa
    };

    private static void RemoveAllWeeklyInstances(
        LocalProfileSnapshot snapshot,
        MissionDefinitionCatalog catalog,
        Grimhold.Backend.WeeklyMissionEntryData[] incomingEntries = null)
    {
        var remoteIds = new HashSet<string>(StringComparer.Ordinal);
        if (incomingEntries != null)
        {
            for (int i = 0; i < incomingEntries.Length; i++)
            {
                if (!string.IsNullOrEmpty(incomingEntries[i].missionId))
                {
                    remoteIds.Add(incomingEntries[i].missionId);
                }
            }
        }

        for (int i = snapshot.ActiveMissions.Count - 1; i >= 0; i--)
        {
            var m = snapshot.ActiveMissions[i];
            bool isWeekly = remoteIds.Contains(m.MissionId.Value) ||
                            !string.IsNullOrEmpty(m.CycleWindowId) ||
                            (catalog != null && catalog.TryGet(m.MissionId.Value, out var def) && def != null && def.Type == MissionType.Semanal) ||
                            (snapshot.WeeklyRotation != null && snapshot.WeeklyRotation.ContainsWeeklyMission(m.MissionId));
            if (isWeekly)
            {
                snapshot.ActiveMissions.RemoveAt(i);
            }
        }
    }

    private bool SynchronizeWeeklyRotation(LocalProfileSnapshot snapshot, MissionDefinitionCatalog catalog)
    {
        if (snapshot == null || catalog == null)
        {
            return false;
        }

        var config = GetWeeklyRotationConfig();
        WeeklyRotationWindow window = WeeklyMissionRotationEngine.ComputeWindow(_missionClock.UtcNow, config);
        List<MissionDefinition> selected = WeeklyMissionRotationEngine.SelectWeeklyMissions(catalog, window, config);

        snapshot.WeeklyRotation ??= new WeeklyMissionRotationState();

        bool windowChanged = !string.Equals(snapshot.WeeklyRotation.RotationWindowId, window.WindowId, StringComparison.Ordinal);
        bool countMismatch = snapshot.WeeklyRotation.ActiveWeeklyMissionIds.Count != selected.Count;

        if (!windowChanged && !countMismatch)
        {
            bool allPresent = true;
            for (int i = 0; i < selected.Count; i++)
            {
                var id = selected[i].MissionId;
                int existingIdx = snapshot.ActiveMissions.FindIndex(m => m.MissionId == id);
                if (existingIdx < 0 || !string.Equals(snapshot.ActiveMissions[existingIdx].CycleWindowId, window.WindowId, StringComparison.Ordinal))
                {
                    allPresent = false;
                    break;
                }
            }
            if (allPresent) return false;
        }

        if (windowChanged)
        {
            for (int i = 0; i < snapshot.ActiveMissions.Count; i++)
            {
                var inst = snapshot.ActiveMissions[i];
                bool isWeekly = !string.IsNullOrEmpty(inst.CycleWindowId) ||
                                (catalog.TryGet(inst.MissionId.Value, out var def) && def != null && def.Type == MissionType.Semanal);
                if (!isWeekly) continue;

                if (inst.State == MissionState.Activa ||
                    inst.State == MissionState.PendienteDeReclamar ||
                    inst.State == MissionState.Completada)
                {
                    int currentAmount = inst.ObjectiveProgress.TryGetValue(0, out var prog) ? prog.CurrentAmount : 0;
                    int reqAmount = 1;
                    if (catalog.TryGet(inst.MissionId.Value, out var wDef) && wDef?.Phases?.Count > 0 && wDef.Phases[0].Objectives?.Count > 0)
                    {
                        reqAmount = Math.Max(1, wDef.Phases[0].Objectives[0].Condition.RequiredAmount);
                    }
                    string prevWeekId = !string.IsNullOrEmpty(inst.CycleWindowId)
                        ? inst.CycleWindowId
                        : snapshot.WeeklyRotation.RotationWindowId;

                    snapshot.WeeklyRotation.ExpiredHistory.Add(new ExpiredWeeklyMissionRecord(
                        prevWeekId,
                        inst.MissionId,
                        inst.State,
                        currentAmount,
                        reqAmount));
                    while (snapshot.WeeklyRotation.ExpiredHistory.Count > WeeklyMissionRotationState.MaxExpiredHistory)
                    {
                        snapshot.WeeklyRotation.ExpiredHistory.RemoveAt(0);
                    }
                }
            }

            for (int i = snapshot.ActiveMissions.Count - 1; i >= 0; i--)
            {
                var inst = snapshot.ActiveMissions[i];
                bool isWeekly = !string.IsNullOrEmpty(inst.CycleWindowId) ||
                                (catalog.TryGet(inst.MissionId.Value, out var def) && def != null && def.Type == MissionType.Semanal);
                if (isWeekly)
                {
                    snapshot.ActiveMissions.RemoveAt(i);
                }
            }
        }

        snapshot.WeeklyRotation.RotationWindowId = window.WindowId;
        snapshot.WeeklyRotation.CycleStartUtcIso = window.StartUtc.ToString("O");
        snapshot.WeeklyRotation.ExpiresAtUtcIso = window.NextResetUtc.ToString("O");
        snapshot.WeeklyRotation.ActiveWeeklyMissionIds.Clear();

        for (int i = 0; i < selected.Count; i++)
        {
            MissionDefinition def = selected[i];
            snapshot.WeeklyRotation.ActiveWeeklyMissionIds.Add(def.MissionId);

            int existingIdx = snapshot.ActiveMissions.FindIndex(m => m.MissionId == def.MissionId);
            if (existingIdx < 0)
            {
                snapshot.ActiveMissions.Add(new MissionInstanceState(def.MissionId, MissionState.Activa, null, window.WindowId));
            }
            else if (string.IsNullOrEmpty(snapshot.ActiveMissions[existingIdx].CycleWindowId))
            {
                snapshot.ActiveMissions[existingIdx].CycleWindowId = window.WindowId;
            }
        }

        return true;
    }

    public DailyMissionRotationState GetDailyRotationState()
    {
        lock (_sync)
        {
            return _repository.Snapshot?.DailyRotation?.Clone() ?? new DailyMissionRotationState();
        }
    }

    /// <summary>
    /// Ensures the persisted daily contract rotation matches the active global UTC reset window.
    /// Does not modify any accepted/active missions.
    /// </summary>
    public bool TryRefreshDailyRotation(out DailyRotationWindow activeWindow, MissionDefinitionCatalog catalogOverride = null)
    {
        lock (_sync)
        {
            var rotationConfig = GetDailyRotationConfig();
            activeWindow = DailyContractRotationEngine.ComputeWindow(_missionClock.UtcNow, rotationConfig);

            var catalog = catalogOverride ?? _missionCatalog;
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || catalog == null)
            {
                return false;
            }

            MissionRank unlockedRank = GuildRankProgressionRules.ResolveRank(current.GuildReputation, GetRankProgressionConfig());
            var next = current.Clone();
            if (next.DailyRotation == null)
            {
                next.DailyRotation = new DailyMissionRotationState();
            }

            string previousWindowId = next.DailyRotation.RotationWindowId;
            bool rotated = DailyContractRotationEngine.TryAdvanceRotation(
                next.DailyRotation,
                activeWindow,
                catalog.Definitions,
                unlockedRank,
                rotationConfig,
                _profileId.Value);

            // Dailies closed before ClosedRotationWindowId existed stay blocked for the rotation in which the
            // save is first evaluated and free up in the next one.
            bool stamped = MissionLifecycleRules.StampLegacyClosedWindows(
                next.ActiveMissions,
                missionId => catalog.TryGet(missionId.Value, out var definition) ? definition.Type : (MissionType?)null,
                activeWindow.WindowId);

            if (!rotated && !stamped)
            {
                return false;
            }

            var commitResult = Commit(next);
            if (commitResult != StashOperationResult.Success)
            {
                Debug.LogWarning($"[MissionRotation] Failed to commit daily rotation '{activeWindow.WindowId}': {commitResult}");
                return false;
            }

            var offeredNames = new List<string>(next.DailyRotation.OfferedMissionIds.Count);
            for (int i = 0; i < next.DailyRotation.OfferedMissionIds.Count; i++)
            {
                offeredNames.Add(next.DailyRotation.OfferedMissionIds[i].Value);
            }

            Debug.Log(
                $"[MissionRotation] Rotación diaria actualizada: '{previousWindowId}' -> '{activeWindow.WindowId}' " +
                $"(Próximo reset UTC: {activeWindow.NextResetUtc:yyyy-MM-dd HH:mm}Z, Rango: {unlockedRank}, " +
                $"Ofrecidos ({offeredNames.Count}): [{string.Join(", ", offeredNames)}])");
            return true;
        }
    }

    /// <summary>
    /// Returns the daily repeatable contracts currently offered for the active global rotation window,
    /// refreshing and persisting the rotation automatically if the global reset time has passed.
    /// </summary>
    public IReadOnlyList<MissionDefinition> GetDailyOfferedMissions(MissionDefinitionCatalog catalogOverride = null)
    {
        var catalog = catalogOverride ?? _missionCatalog;
        if (catalog == null)
        {
            return Array.Empty<MissionDefinition>();
        }

        TryRefreshDailyRotation(out _, catalog);

        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current?.DailyRotation == null)
            {
                return Array.Empty<MissionDefinition>();
            }

            var result = new List<MissionDefinition>(current.DailyRotation.OfferedMissionIds.Count);
            for (int i = 0; i < current.DailyRotation.OfferedMissionIds.Count; i++)
            {
                MissionId id = current.DailyRotation.OfferedMissionIds[i];
                if (catalog.TryGet(id.Value, out var def) && def != null)
                {
                    result.Add(def);
                }
            }

            return result;
        }
    }

    public StashOperationResult TryAddGuildReputationForDebug(int delta)
    {
        if (!Application.isEditor && !Debug.isDebugBuild)
        {
            return StashOperationResult.InvalidInventory;
        }

        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null)
            {
                return StashOperationResult.InvalidInventory;
            }

            var rankConfig = GetRankProgressionConfig();
            MissionRank previousRank = GuildRankProgressionRules.ResolveRank(current.GuildReputation, rankConfig);
            int nextReputation = Math.Max(0, current.GuildReputation + delta);
            MissionRank nextRank = GuildRankProgressionRules.ResolveRank(nextReputation, rankConfig);

            var next = current.Clone();
            next.GuildReputation = nextReputation;
            var result = Commit(next);
            if (result == StashOperationResult.Success)
            {
                Debug.Log($"[MissionRotation] [Debug] Reputación actualizada: {current.GuildReputation} -> {nextReputation} RP (Rango: {previousRank} -> {nextRank}).");
            }
            return result;
        }
    }

    public StashOperationResult TryAcceptMission(MissionDefinition mission)
    {
        if (mission == null || !mission.MissionId.IsValid) return StashOperationResult.InvalidInventory;
        if (!MissionLifecycleRules.RequiresManualAcceptance(mission.Type))
        {
            Debug.LogWarning($"[MissionBoard] La misión semanal '{mission.Title}' se activa automáticamente y no requiere aceptación manual.");
            return StashOperationResult.InvalidInventory;
        }
        if (_missionCatalog != null && mission.Type == MissionType.Normal && _missionCatalog.TryGet(mission.Id, out _))
        {
            TryRefreshDailyRotation(out _, _missionCatalog);
        }

        var current = _repository.Snapshot;
        if (!IsAvailable || current == null) return StashOperationResult.InvalidInventory;

        string currentWindowId = GetCurrentDailyRotationWindow().WindowId;
        int reusableIndex = -1;
        for (int i = 0; i < current.ActiveMissions.Count; i++)
        {
            var active = current.ActiveMissions[i];
            if (active.MissionId == mission.MissionId)
            {
                if (active.State == MissionState.Activa ||
                    active.State == MissionState.PendienteDeReclamar ||
                    active.State == MissionState.Completada)
                {
                    return StashOperationResult.AlreadyApplied;
                }

                if (MissionLifecycleRules.IsBlockedInCurrentRotation(mission.Type, active, currentWindowId))
                {
                    Debug.LogWarning($"[MissionBoard] El contrato '{mission.Title}' ({mission.Id}) está bloqueado durante la rotación vigente ({currentWindowId}, estado: {active.State}).");
                    return mission.Type == MissionType.Unica
                        ? StashOperationResult.AlreadyApplied
                        : StashOperationResult.BlockedInCurrentRotation;
                }

                reusableIndex = i;
            }
        }

        MissionRank currentRank = GuildRankProgressionRules.ResolveRank(current.GuildReputation, GetRankProgressionConfig());
        if (_narrativeChainCatalog != null &&
            _narrativeChainCatalog.TryGetChainForMission(mission.MissionId, out NarrativeChainDefinition chain, out int stepIndex))
        {
            var progress = FindChainProgress(current, chain.Id);
            if (!NarrativeChainRules.CanAcceptStep(chain, stepIndex, currentRank, progress, current.ActiveMissions, out string chainReason))
            {
                Debug.LogWarning($"[MissionBoard] No se puede aceptar misión narrativa '{mission.Title}': {chainReason}");
                if (NarrativeChainRules.IsStepClaimed(chain, stepIndex, progress, current.ActiveMissions) ||
                    NarrativeChainRules.HasOtherActiveStepInChain(chain, mission.MissionId, current.ActiveMissions))
                {
                    return StashOperationResult.AlreadyApplied;
                }

                return StashOperationResult.InvalidInventory;
            }
        }

        if (mission.RankRequired > currentRank)
        {
            Debug.LogWarning($"[MissionBoard] Rango insuficiente para aceptar '{mission.Title}'. Requerido: {mission.RankRequired}, Actual: {currentRank}.");
            return StashOperationResult.InvalidInventory;
        }

        if (_missionCatalog != null &&
            mission.Type == MissionType.Normal &&
            _missionCatalog.TryGet(mission.Id, out _) &&
            current.DailyRotation != null &&
            current.DailyRotation.HasActiveRotation &&
            !current.DailyRotation.IsOffered(mission.MissionId))
        {
            Debug.LogWarning($"[MissionBoard] El contrato '{mission.Title}' ({mission.Id}) no pertenece a la rotación diaria vigente ({current.DailyRotation.RotationWindowId}).");
            return StashOperationResult.InvalidInventory;
        }

        if (_missionCatalog != null)
        {
            var activeTypes = new List<MissionType>();
            foreach (var active in current.ActiveMissions)
            {
                if (active.State == MissionState.Reclamada ||
                    active.State == MissionState.Abandonada ||
                    active.State == MissionState.Expirada)
                    continue;

                if (_missionCatalog.TryGet(active.MissionId.Value, out var activeDef))
                    activeTypes.Add(activeDef.Type);
            }

            if (!MissionLifecycleRules.CanAcceptMission(mission.Type, activeTypes))
                return StashOperationResult.PersistenceFailed;
        }

        var next = current.Clone();
        if (reusableIndex >= 0)
        {
            next.ActiveMissions[reusableIndex] = new MissionInstanceState(mission.MissionId, MissionState.Activa);
        }
        else
        {
            next.ActiveMissions.Add(new MissionInstanceState(mission.MissionId, MissionState.Activa));
        }
        return Commit(next);
    }

    public StashOperationResult TryAbandonMission(MissionId missionId)
    {
        if (!missionId.IsValid) return StashOperationResult.InvalidInventory;
        var current = _repository.Snapshot;
        if (!IsAvailable || current == null) return StashOperationResult.InvalidInventory;

        int index = current.ActiveMissions.FindIndex(m => m.MissionId == missionId);
        if (index < 0) return StashOperationResult.InvalidInventory;

        var instance = current.ActiveMissions[index];
        // A claim the backend may already hold: abandoning would discard a contract that is being paid (FIX-104 N5).
        if (instance.PendingClaim != null) return StashOperationResult.ClaimPending;
        if (!string.IsNullOrEmpty(instance.CycleWindowId) ||
            (_missionCatalog != null && _missionCatalog.TryGet(missionId.Value, out var def) && def != null && def.Type == MissionType.Semanal))
        {
            return StashOperationResult.InvalidInventory;
        }
        if (!MissionLifecycleRules.CanTransitionTo(instance.State, MissionState.Abandonada))
            return StashOperationResult.PersistenceFailed;

        var next = current.Clone();
        var abandoned = next.ActiveMissions[index];
        abandoned.State = MissionState.Abandonada;
        abandoned.CurrentPhaseIndex = 0;
        abandoned.ObjectiveProgress.Clear();
        abandoned.ClosedRotationWindowId = GetCurrentDailyRotationWindow().WindowId;
        return Commit(next);
    }

    public bool CanClaimMission(MissionDefinition mission, out string failureReason)
    {
        lock (_sync)
        {
            failureReason = null;
            if (mission == null || !mission.MissionId.IsValid)
            {
                failureReason = "Misión inválida.";
                return false;
            }

            var snapshot = _repository.Snapshot;
            if (!IsAvailable || snapshot == null)
            {
                failureReason = "Perfil no disponible.";
                return false;
            }

            int index = snapshot.ActiveMissions.FindIndex(m => m.MissionId == mission.MissionId);
            if (index < 0)
            {
                failureReason = "La misión no está activa en el perfil.";
                return false;
            }

            var instance = snapshot.ActiveMissions[index];
            if (_narrativeChainCatalog != null &&
                _narrativeChainCatalog.TryGetChainForMission(mission.MissionId, out NarrativeChainDefinition chain, out int stepIndex) &&
                !NarrativeChainRules.IsPrerequisiteMet(chain, stepIndex, FindChainProgress(snapshot, chain.Id), snapshot.ActiveMissions))
            {
                failureReason = "Debés completar y reclamar la misión anterior de esta cadena narrativa.";
                return false;
            }

            if (mission.Type == MissionType.Semanal)
            {
                DateTimeOffset utcNow = _missionClock.UtcNow;
                WeeklyRotationWindow currentWeeklyWindow = WeeklyMissionRotationEngine.ComputeWindow(utcNow, GetWeeklyRotationConfig());
                if (!string.Equals(instance.CycleWindowId, currentWeeklyWindow.WindowId, StringComparison.Ordinal) ||
                    utcNow >= currentWeeklyWindow.NextResetUtc)
                {
                    failureReason = "La misión semanal expiró al finalizar el ciclo.";
                    return false;
                }
            }
            if (instance.State != MissionState.PendienteDeReclamar)
            {
                failureReason = $"La misión no está en estado pendiente de reclamación (Estado actual: {instance.State}).";
                return false;
            }

            // Check required delivery items from personal inventory (Loadout)
            var requiredItems = GetRequiredDeliveryItems(mission, instance);
            if (!TryValidateDeliveryRequirements(snapshot.Loadout, snapshot.Stash, requiredItems, out string resolvedSharedExpeditionId, out failureReason))
            {
                return false;
            }

            // Check Loadout-first with Stash-fallback capacity for Item/Equipment rewards, and Loadout-only for RandomGem rewards
            if (mission.Rewards != null)
            {
                var itemsToAdd = new List<StashItem>();
                int randomGemSlotsNeeded = 0;
                foreach (var reward in mission.Rewards)
                {
                    if (reward.Type == RewardDefinition.RewardType.Item || reward.Type == RewardDefinition.RewardType.Equipment)
                    {
                        var lootId = new LootId(reward.ReferenceId);
                        if (lootId.IsValid && reward.Amount > 0)
                        {
                            itemsToAdd.Add(CreateTownRewardItem(lootId, reward.Amount, snapshot.InventorySchemaVersion));
                        }
                    }
                    else if (reward.Type == RewardDefinition.RewardType.RandomGem && reward.Amount > 0)
                    {
                        randomGemSlotsNeeded += reward.Amount;
                    }
                }

                if (itemsToAdd.Count > 0 && !CanAdmitItemsLoadoutThenStash(snapshot.Loadout, snapshot.Stash, itemsToAdd, randomGemSlotsNeeded))
                {
                    failureReason = "Espacio insuficiente en el Inventario y el Alijo para recibir las recompensas de objetos.";
                    return false;
                }

                if (itemsToAdd.Count == 0 && randomGemSlotsNeeded > 0 &&
                    CountFreeSlots(snapshot.Loadout, LocalProfileSnapshot.MaxLoadoutSlots) < randomGemSlotsNeeded)
                {
                    failureReason = "Espacio insuficiente en el Inventario para recibir la gema de recompensa.";
                    return false;
                }
            }

            return true;
        }
    }

    private StashItem CreateTownRewardItem(LootId lootId, int amount, int schemaVersion)
    {
        if (schemaVersion >= ApplicationStashServiceBootstrapper.TraceabilitySchemaVersion)
        {
            return new StashItem(
                lootId,
                amount,
                -1,
                traceabilityLots: new[] { new LootTraceabilityLot(amount, LootTraceability.CreateTown(_profileId.Value)) });
        }

        return new StashItem(lootId, amount, -1, null, string.Empty, ItemProvenance.TownToken);
    }

    private bool CanAdmitItemsLoadoutThenStash(
        IReadOnlyList<StashItem> currentLoadout,
        IReadOnlyList<StashItem> currentStash,
        IReadOnlyList<StashItem> itemsToAdd,
        int reservedLoadoutSlotsForGems)
    {
        var simLoadout = new List<StashItem>(currentLoadout);
        var simStash = new List<StashItem>(currentStash);

        for (int i = 0; i < itemsToAdd.Count; i++)
        {
            var single = new[] { itemsToAdd[i] };
            if (!ExceedsCapacity(simLoadout, single, LocalProfileSnapshot.MaxLoadoutSlots) &&
                TryMerge(simLoadout, single, LocalProfileSnapshot.MaxLoadoutSlots))
            {
                continue;
            }

            if (CanAdmitStashItems(simStash, single) && TryMerge(simStash, single, StashCapacity))
            {
                continue;
            }

            return false;
        }

        return reservedLoadoutSlotsForGems <= 0 ||
               CountFreeSlots(simLoadout, LocalProfileSnapshot.MaxLoadoutSlots) >= reservedLoadoutSlotsForGems;
    }

    private bool TryGrantRewardItemsLoadoutThenStash(List<StashItem> loadout, List<StashItem> stash, IReadOnlyList<StashItem> itemsToAdd)
    {
        var simLoadout = new List<StashItem>(loadout);
        var simStash = new List<StashItem>(stash);

        for (int i = 0; i < itemsToAdd.Count; i++)
        {
            var single = new[] { itemsToAdd[i] };
            if (!ExceedsCapacity(simLoadout, single, LocalProfileSnapshot.MaxLoadoutSlots) &&
                TryMerge(simLoadout, single, LocalProfileSnapshot.MaxLoadoutSlots))
            {
                continue;
            }

            if (CanAdmitStashItems(simStash, single) && TryMerge(simStash, single, StashCapacity))
            {
                continue;
            }

            return false;
        }

        loadout.Clear();
        loadout.AddRange(simLoadout);
        stash.Clear();
        stash.AddRange(simStash);
        return true;
    }

    private static bool TryValidateDeliveryRequirements(
        IReadOnlyList<StashItem> loadout,
        IReadOnlyList<StashItem> stash,
        IReadOnlyList<RequiredDeliveryItem> requiredItems,
        out string sharedExpeditionId,
        out string failureReason)
    {
        sharedExpeditionId = null;
        failureReason = null;

        var expeditionReqs = new List<RequiredDeliveryItem>();
        for (int i = 0; i < requiredItems.Count; i++)
        {
            var req = requiredItems[i];
            if (req.IsExpeditionItem)
            {
                expeditionReqs.Add(req);
            }
            else
            {
                int inLoadout = FindAmount(loadout, req.LootId, origin: MissionProgressEngine.DungeonOriginToken);
                if (inLoadout < req.Amount)
                {
                    int inStash = FindAmount(stash, req.LootId, origin: MissionProgressEngine.DungeonOriginToken);
                    failureReason = inStash >= req.Amount
                        ? $"Los materiales requeridos ({req.LootId.Value}) están en el Alijo. Debes transferirlos a tu inventario personal para entregarlos al NPC."
                        : $"Materiales elegibles de mazmorra insuficientes en inventario personal para {req.LootId.Value} (Requerido: {req.Amount}, En inventario: {inLoadout}).";
                    return false;
                }
            }
        }

        if (expeditionReqs.Count == 0)
        {
            return true;
        }

        for (int i = 0; i < expeditionReqs.Count; i++)
        {
            var req = expeditionReqs[i];
            int totalPossessed =
                FindAmount(loadout, req.LootId, origin: MissionProgressEngine.DungeonOriginToken) +
                FindAmount(stash, req.LootId, origin: MissionProgressEngine.DungeonOriginToken);
            if (totalPossessed < req.Amount)
            {
                failureReason = $"Las unidades requeridas de {req.LootId.Value} ya no se encuentran en posesión del jugador (inventario/alijo).";
                return false;
            }
        }

        // Resolve one single expedition ID that satisfies all expedition requirements simultaneously.
        sharedExpeditionId = ResolveSharedExpeditionId(loadout, stash, expeditionReqs);
        if (string.IsNullOrEmpty(sharedExpeditionId))
        {
            failureReason = expeditionReqs.Count > 1
                ? "Los ítems requeridos deben haber sido extraídos juntos en la misma expedición."
                : $"Los ítems de {expeditionReqs[0].LootId.Value} fueron extraídos en expediciones distintas.";
            return false;
        }

        for (int i = 0; i < expeditionReqs.Count; i++)
        {
            var req = expeditionReqs[i];
            int inLoadoutFromExp = FindAmount(loadout, req.LootId, sharedExpeditionId, MissionProgressEngine.DungeonOriginToken);
            if (inLoadoutFromExp < req.Amount)
            {
                failureReason = $"Los materiales requeridos ({req.LootId.Value}) están en el Alijo. Debes transferirlos a tu inventario personal para entregarlos al NPC.";
                return false;
            }
        }

        return true;
    }

    private static string ResolveSharedExpeditionId(
        IReadOnlyList<StashItem> loadout,
        IReadOnlyList<StashItem> stash,
        IReadOnlyList<RequiredDeliveryItem> expeditionReqs)
    {
        var candidateExpeditions = new HashSet<string>(StringComparer.Ordinal);
        CollectExpeditionIds(loadout, candidateExpeditions);
        CollectExpeditionIds(stash, candidateExpeditions);

        // Prefer the recorded ExpeditionId if it satisfies every coupled requirement in Loadout+Stash.
        string preferred = expeditionReqs[0].ExpectedExpeditionId;
        if (!string.IsNullOrEmpty(preferred) && SatisfiesAllInCombined(loadout, stash, expeditionReqs, preferred))
        {
            return preferred;
        }

        string loadoutOnlyMatch = null;
        string combinedMatch = null;
        var sortedCandidates = new List<string>(candidateExpeditions);
        sortedCandidates.Sort(StringComparer.Ordinal);

        for (int i = 0; i < sortedCandidates.Count; i++)
        {
            string expId = sortedCandidates[i];
            if (SatisfiesAllInList(loadout, expeditionReqs, expId))
            {
                loadoutOnlyMatch = expId;
                break;
            }

            if (combinedMatch == null && SatisfiesAllInCombined(loadout, stash, expeditionReqs, expId))
            {
                combinedMatch = expId;
            }
        }

        return loadoutOnlyMatch ?? combinedMatch;
    }

    private static void CollectExpeditionIds(IReadOnlyList<StashItem> items, HashSet<string> destination)
    {
        if (items == null) return;
        for (int i = 0; i < items.Count; i++)
        {
            StashItem item = items[i];
            if (item.HasTraceabilityLots)
            {
                var lots = item.TraceabilityLots;
                for (int k = 0; k < lots.Count; k++)
                {
                    if (!MissionProgressEngine.IsDungeonOrigin(lots[k].Traceability.ToCompatOrigin())) continue;
                    string exp = lots[k].Traceability.ToCompatExpeditionId();
                    if (!string.IsNullOrEmpty(exp)) destination.Add(exp);
                }
                continue;
            }

            if (MissionProgressEngine.IsDungeonOrigin(item.Origin) && !string.IsNullOrEmpty(item.ExpeditionId))
            {
                destination.Add(item.ExpeditionId);
            }
        }
    }

    private static bool SatisfiesAllInList(IReadOnlyList<StashItem> list, IReadOnlyList<RequiredDeliveryItem> reqs, string expeditionId)
    {
        for (int i = 0; i < reqs.Count; i++)
        {
            if (FindAmount(list, reqs[i].LootId, expeditionId, MissionProgressEngine.DungeonOriginToken) < reqs[i].Amount)
            {
                return false;
            }
        }
        return true;
    }

    private static bool SatisfiesAllInCombined(
        IReadOnlyList<StashItem> loadout,
        IReadOnlyList<StashItem> stash,
        IReadOnlyList<RequiredDeliveryItem> reqs,
        string expeditionId)
    {
        for (int i = 0; i < reqs.Count; i++)
        {
            int total = FindAmount(loadout, reqs[i].LootId, expeditionId, MissionProgressEngine.DungeonOriginToken) +
                        FindAmount(stash, reqs[i].LootId, expeditionId, MissionProgressEngine.DungeonOriginToken);
            if (total < reqs[i].Amount)
            {
                return false;
            }
        }
        return true;
    }

    private readonly struct RequiredDeliveryItem
    {
        public LootId LootId { get; }
        public int Amount { get; }
        public bool IsExpeditionItem { get; }
        public string ExpectedExpeditionId { get; }

        public RequiredDeliveryItem(LootId lootId, int amount, bool isExpeditionItem, string expectedExpeditionId)
        {
            LootId = lootId;
            Amount = amount;
            IsExpeditionItem = isExpeditionItem;
            ExpectedExpeditionId = expectedExpeditionId;
        }
    }

    private static List<RequiredDeliveryItem> GetRequiredDeliveryItems(MissionDefinition mission, MissionInstanceState instance)
    {
        var result = new List<RequiredDeliveryItem>();
        if (mission == null || mission.Phases == null) return result;

        for (int p = 0; p < mission.Phases.Count; p++)
        {
            var phase = mission.Phases[p];
            if (phase.Objectives == null) continue;
            for (int i = 0; i < phase.Objectives.Count; i++)
            {
                var obj = phase.Objectives[i];
                if ((obj.Family == ObjectiveFamily.Obtencion || obj.Family == ObjectiveFamily.ExtraccionDeObjetos) &&
                    !string.IsNullOrEmpty(obj.Condition.TargetId) &&
                    obj.Condition.RequiredAmount > 0)
                {
                    var lootId = new LootId(obj.Condition.TargetId);
                    if (!lootId.IsValid) continue;

                    string expectedExpeditionId = null;
                    if (obj.Family == ObjectiveFamily.ExtraccionDeObjetos && instance != null)
                    {
                        if (instance.ObjectiveProgress.TryGetValue(i, out var progress))
                        {
                            expectedExpeditionId = progress.ExpeditionId;
                        }
                    }

                    result.Add(new RequiredDeliveryItem(lootId, obj.Condition.RequiredAmount, obj.Family == ObjectiveFamily.ExtraccionDeObjetos, expectedExpeditionId));
                }
            }
        }
        return result;
    }

    private void SynchronizeActiveResourceMissions(LocalProfileSnapshot snapshot)
    {
        if (snapshot == null || _missionCatalog == null) return;

        for (int i = 0; i < snapshot.ActiveMissions.Count; i++)
        {
            var instance = snapshot.ActiveMissions[i];
            if (instance.State != MissionState.Activa &&
                instance.State != MissionState.PendienteDeReclamar &&
                instance.State != MissionState.Completada)
            {
                continue;
            }

            if (!_missionCatalog.TryGet(instance.MissionId.Value, out var definition))
            {
                continue;
            }

            // A claim with an unknown outcome (persisted) is never reopened by a synchronization or a reconcile (FIX-104 N1).
            if (instance.PendingClaim != null) continue;
            MissionProgressEngine.EvaluateDynamicPossession(instance, definition, snapshot.Loadout);
        }
    }

    public void SynchronizeResourceMissions()
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null) return;
            var next = current.Clone();
            SynchronizeActiveResourceMissions(next);
            Commit(next);
        }
    }

    /// <summary>
    /// The units a claim of <paramref name="mission"/> delivers, exactly as the claim would remove them from the Loadout: per exact
    /// provenance key, sorted by loot id then expedition so the same claim always yields the same lines (the backend transaction id is
    /// keyed by them). False when the mission cannot be claimed now. Never mutates the profile.
    /// </summary>
    public bool TryPlanClaimDelivery(MissionDefinition mission, out IReadOnlyList<MissionDeliveryLine> delivery)
    {
        delivery = Array.Empty<MissionDeliveryLine>();
        lock (_sync)
        {
            if (!CanClaimMission(mission, out _)) return false;
            var snapshot = _repository.Snapshot;
            var instance = snapshot.ActiveMissions.Find(m => m.MissionId == mission.MissionId);
            var after = new List<StashItem>(snapshot.Loadout);
            if (!TryRemoveDeliveryItems(after, GetRequiredDeliveryItems(mission, instance))) return false;

            var removed = new SortedDictionary<string, (LootId lootId, string expeditionId, int amount)>(StringComparer.Ordinal);
            AccumulateDeliveryCounts(snapshot.Loadout, 1, removed);
            AccumulateDeliveryCounts(after, -1, removed);

            var lines = new List<MissionDeliveryLine>();
            foreach (var entry in removed.Values)
            {
                if (entry.amount > 0)
                    lines.Add(new MissionDeliveryLine(entry.lootId, entry.amount, ItemProvenance.DungeonToken, entry.expeditionId));
            }

            delivery = lines;
            return true;
        }
    }

    private static void AccumulateDeliveryCounts(
        IReadOnlyList<StashItem> source,
        int sign,
        SortedDictionary<string, (LootId lootId, string expeditionId, int amount)> counts)
    {
        foreach (StashItem item in source)
        {
            if (item.IsUniqueInstance) continue;
            if (item.HasTraceabilityLots)
            {
                var lots = item.TraceabilityLots;
                for (int i = 0; i < lots.Count; i++)
                {
                    string compatOrigin = lots[i].Traceability.ToCompatOrigin();
                    bool dungeon = ItemProvenance.IsDungeon(compatOrigin);
                    string exp = dungeon ? lots[i].Traceability.ToCompatExpeditionId() : string.Empty;
                    string lotKey = item.LootId.Value + "|" + (dungeon ? "D|" + exp : "T");
                    counts.TryGetValue(lotKey, out var entry);
                    counts[lotKey] = (item.LootId, exp, entry.amount + sign * lots[i].Amount);
                }
                continue;
            }

            string key = item.LootId.Value + "|" + (ItemProvenance.IsDungeon(item.Origin) ? "D|" + item.ExpeditionId : "T");
            counts.TryGetValue(key, out var existing);
            counts[key] = (item.LootId, ItemProvenance.IsDungeon(item.Origin) ? item.ExpeditionId : string.Empty, existing.amount + sign * item.Amount);
        }
    }

    private bool TryRemoveDeliveryItems(List<StashItem> loadout, List<RequiredDeliveryItem> requiredItems)
    {
        var expeditionReqs = new List<RequiredDeliveryItem>();
        for (int i = 0; i < requiredItems.Count; i++)
        {
            if (requiredItems[i].IsExpeditionItem)
            {
                expeditionReqs.Add(requiredItems[i]);
            }
        }

        string sharedExpId = null;
        if (expeditionReqs.Count > 0)
        {
            sharedExpId = ResolveSharedExpeditionId(loadout, Array.Empty<StashItem>(), expeditionReqs);
        }

        foreach (var req in requiredItems)
        {
            if (req.IsExpeditionItem)
            {
                string targetExpId = !string.IsNullOrEmpty(sharedExpId) ? sharedExpId : req.ExpectedExpeditionId;
                if (!TryRemove(loadout, req.LootId, req.Amount, targetExpId, MissionProgressEngine.DungeonOriginToken))
                {
                    Debug.LogError($"[MissionBoard] Fallo inesperado al deducir {req.Amount}x {req.LootId.Value} (Exp: {targetExpId}) del inventario personal.");
                    return false;
                }
            }
            else if (!TryRemove(loadout, req.LootId, req.Amount, origin: MissionProgressEngine.DungeonOriginToken))
            {
                Debug.LogError($"[MissionBoard] Fallo inesperado al deducir {req.Amount}x {req.LootId.Value} del inventario personal.");
                return false;
            }
        }

        return true;
    }

    /// <summary>The claim of a mission whose outcome is unknown (persisted in the save), or null.</summary>
    public PendingMissionClaim GetPendingClaim(MissionId missionId)
    {
        lock (_sync)
        {
            var snapshot = _repository.Snapshot;
            if (snapshot == null || !missionId.IsValid) return null;
            foreach (MissionInstanceState instance in snapshot.ActiveMissions)
                if (instance.MissionId == missionId) return instance.PendingClaim;
            return null;
        }
    }

    /// <summary>Every mission that has a pending claim, for the automatic resume.</summary>
    public IReadOnlyList<MissionId> GetMissionsWithPendingClaim()
    {
        lock (_sync)
        {
            var result = new List<MissionId>();
            var snapshot = _repository.Snapshot;
            if (snapshot == null) return result;
            foreach (MissionInstanceState instance in snapshot.ActiveMissions)
                if (instance.PendingClaim != null) result.Add(instance.MissionId);
            return result;
        }
    }

    /// <summary>
    /// Persists the claim BEFORE its request is sent (FIX-104 N1): from then on the contract is never reopened by a reconcile or a
    /// synchronization, never abandoned, and the same request is resumed until the backend answers.
    /// </summary>
    public StashOperationResult TryRecordPendingClaim(MissionDefinition mission, PendingMissionClaim pending)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || mission == null || pending == null || !pending.IsValid) return StashOperationResult.InvalidInventory;
            int index = current.ActiveMissions.FindIndex(m => m.MissionId == mission.MissionId);
            if (index < 0 || current.ActiveMissions[index].State != MissionState.PendienteDeReclamar) return StashOperationResult.InvalidInventory;
            var next = current.Clone();
            next.ActiveMissions[index].PendingClaim = pending;
            return Commit(next);
        }
    }

    /// <summary>Clears a pending claim the backend rejected definitively, without closing the contract.</summary>
    public StashOperationResult TryClearPendingClaim(MissionId missionId)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null) return StashOperationResult.InvalidInventory;
            int index = current.ActiveMissions.FindIndex(m => m.MissionId == missionId);
            if (index < 0) return StashOperationResult.InvalidInventory;
            if (current.ActiveMissions[index].PendingClaim == null) return StashOperationResult.Success;
            var next = current.Clone();
            next.ActiveMissions[index].PendingClaim = null;
            // The contract was left as it was while the claim was pending: it is evaluated again now.
            return Commit(next);
        }
    }

    private void SetClaimWarning(string message) => _claimWarning = string.IsNullOrEmpty(_claimWarning) ? message : _claimWarning + " " + message;

    /// <summary>A transient note about the last backend-confirmed claim (for example a deferred reward that could not be admitted).</summary>
    public string TakeClaimWarning()
    {
        lock (_sync)
        {
            string warning = _claimWarning;
            _claimWarning = null;
            return warning;
        }
    }

    /// <summary>
    /// Closes a contract the backend reports as already claimed (<c>MISSION_ALREADY_CLAIMED</c>): Reclamada with the rotation window of
    /// the claim key, no local rewards and no delivery removal (the backend owns that claim; a reconcile converges the lists).
    /// </summary>
    public StashOperationResult TryCloseClaimedMission(MissionDefinition mission, string claimRotationWindowId)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || mission == null || !mission.MissionId.IsValid) return StashOperationResult.InvalidInventory;
            int index = current.ActiveMissions.FindIndex(m => m.MissionId == mission.MissionId);
            if (index < 0) return StashOperationResult.InvalidInventory;
            if (current.ActiveMissions[index].State == MissionState.Reclamada) return StashOperationResult.AlreadyApplied;

            var next = current.Clone();
            next.ActiveMissions[index].State = MissionState.Reclamada;
            next.ActiveMissions[index].PendingClaim = null;
            next.ActiveMissions[index].ClosedRotationWindowId = !string.IsNullOrEmpty(claimRotationWindowId)
                ? claimRotationWindowId
                : (mission.Type == MissionType.Semanal
                    ? GetCurrentWeeklyRotationWindow().WindowId
                    : GetCurrentDailyRotationWindow().WindowId);
            RecordNarrativeChainClaim(next, mission.MissionId);
            return Commit(next);
        }
    }

    public StashOperationResult TryClaimMission(MissionDefinition mission)
    {
        return TryClaimMissionWithAuthority(mission, authoritativeCurrency: null, authoritativeRevision: null);
    }

    /// <summary>
    /// Atomically commits a mission claim in the local profile. When <paramref name="authoritativeCurrency"/>
    /// and <paramref name="authoritativeRevision"/> are supplied (TASK-310 backend confirmation),
    /// the local snapshot adopts the exact backend Gold balance and revision instead of adding Gold locally.
    /// <paramref name="claimRotationWindowId"/> is the rotation window of the backend claim key; when omitted the
    /// current clock window is used.
    /// </summary>
    public StashOperationResult TryClaimMissionWithAuthority(
        MissionDefinition mission,
        long? authoritativeCurrency,
        int? authoritativeRevision,
        string claimRotationWindowId = null,
        Grimhold.Backend.InventoryItemData[] authoritativeStash = null,
        Grimhold.Backend.InventoryItemData[] authoritativeLoadout = null,
        bool confirmedByBackend = false,
        bool deliveryConsumedByBackend = false,
        IReadOnlyList<StashItem> authoritativeGrantedItems = null,
        bool itemRewardsGrantedByBackend = false)
    {
        lock (_sync)
        {
            _claimWarning = null;

            if (!confirmedByBackend && mission != null && mission.Type == MissionType.Semanal && _missionCatalog != null)
            {
                EnsureWeeklyMissionsCurrent(_missionCatalog);
            }

            if (confirmedByBackend)
            {
                // The backend holds this claim (a replay answered alreadySecured): the local possession check no longer applies,
                // because the delivered units are already consumed there and a reconcile may have hydrated that loadout.
                if (mission == null || !IsAvailable || _repository.Snapshot == null ||
                    !_repository.Snapshot.ActiveMissions.Exists(m => m.MissionId == mission.MissionId && m.State != MissionState.Reclamada))
                {
                    return StashOperationResult.InvalidInventory;
                }
            }
            else if (!CanClaimMission(mission, out string failureReason))
            {
                Debug.LogWarning($"[MissionBoard] No se puede reclamar '{mission?.Title}': {failureReason}");
                if (failureReason != null && failureReason.Contains("Espacio insuficiente"))
                {
                    return StashOperationResult.InventoryFull;
                }
                return StashOperationResult.InvalidInventory;
            }

            var current = _repository.Snapshot;
            var next = current.Clone();

            int index = next.ActiveMissions.FindIndex(m => m.MissionId == mission.MissionId);
            var instance = next.ActiveMissions[index];

            // Delivery of the required items from personal inventory (next.Loadout). When the backend already consumed them and
            // answered with the post-claim lists (FIX-104 I3), those lists replace Stash and Loadout below instead.
            bool authoritativeLists = authoritativeLoadout != null && authoritativeStash != null;
            List<StashItem> deferredRewardItems = null;
            // A confirmed replay (the backend already holds this claim and consumed the delivery) never re-removes the units locally.
            if (!authoritativeLists && !deliveryConsumedByBackend)
            {
                var requiredItems = GetRequiredDeliveryItems(mission, instance);
                if (!TryRemoveDeliveryItems(next.Loadout, requiredItems))
                {
                    // A claim the backend accepted always closes: a local removal that no longer fits is only reported.
                    if (!confirmedByBackend) return StashOperationResult.InvalidInventory;
                    SetClaimWarning("Algunos materiales entregados ya no estaban en el inventario local; el perfil se sincronizará con el servidor.");
                }
            }

            if (mission.Rewards != null || (authoritativeGrantedItems != null && authoritativeGrantedItems.Count > 0))
            {
                var itemsToAdd = new List<StashItem>();
                var loadoutGemsToAdd = new List<StashItem>();
                if (authoritativeGrantedItems != null && authoritativeGrantedItems.Count > 0)
                {
                    loadoutGemsToAdd.AddRange(authoritativeGrantedItems);
                }
                if (mission.Rewards != null)
                {
                    foreach (var reward in mission.Rewards)
                    {
                        if (reward.Type == RewardDefinition.RewardType.Gold)
                        {
                            if (!authoritativeCurrency.HasValue)
                            {
                                if (next.Currency > long.MaxValue - reward.Amount) return StashOperationResult.InvalidInventory;
                                next.Currency += reward.Amount;
                                Debug.Log($"[MissionBoard] Recompensa reclamada: {reward.Amount} Oro. (Total: {next.Currency})");
                            }
                        }
                        else if (reward.Type == RewardDefinition.RewardType.GuildReputation)
                        {
                            if (reward.Amount > 0)
                            {
                                next.GuildReputation += reward.Amount;
                                MissionRank resultingRank = GuildRankProgressionRules.ResolveRank(next.GuildReputation, GetRankProgressionConfig());
                                Debug.Log($"[MissionBoard] Recompensa reclamada: {reward.Amount} Reputación. (Total: {next.GuildReputation}, Rango: {resultingRank})");
                            }
                        }
                        else if (reward.Type == RewardDefinition.RewardType.Experience)
                        {
                            if (CharacterProgressionRules.TryApplyExperience(
                                    ProgressionBalanceDefaults.InitialExperienceCurve,
                                    next.Level,
                                    next.CurrentExperience,
                                    reward.Amount,
                                    out ExperienceApplicationResult expResult))
                            {
                                next.Level = expResult.ResultingLevel;
                                next.CurrentExperience = expResult.ResultingExperience;
                                
                                next.LastAppliedProgressionResultSequence++;
                                var receipt = new ProgressionReceipt(
                                    "mission-claim",
                                    _profileId,
                                    next.LastAppliedProgressionResultSequence,
                                    next.CurrentExperience,
                                    next.Level);
                                    
                                next.LastProgressionReceipt = receipt;
                                next.AppliedProgressionReceipts.Add(receipt);
                                while (next.AppliedProgressionReceipts.Count > LocalProfileSnapshot.MaxAppliedProgressionReceipts)
                                {
                                    next.AppliedProgressionReceipts.RemoveAt(0);
                                }

                                Debug.Log($"[MissionBoard] Recompensa reclamada: {reward.Amount} XP. (Nivel: {next.Level}, XP: {next.CurrentExperience})");
                            }
                            else
                            {
                                Debug.LogWarning($"[MissionBoard] No se pudo aplicar la experiencia de recompensa ({reward.Amount} XP).");
                            }
                        }
                        else if (reward.Type == RewardDefinition.RewardType.Item || reward.Type == RewardDefinition.RewardType.Equipment)
                        {
                            var lootId = new LootId(reward.ReferenceId);
                            if (lootId.IsValid && reward.Amount > 0)
                            {
                                itemsToAdd.Add(CreateTownRewardItem(lootId, reward.Amount, next.InventorySchemaVersion));
                                Debug.Log($"[MissionBoard] Recompensa reclamada: {reward.Amount}x {reward.ReferenceId} (Origin=Town).");
                            }
                        }
                        else if (reward.Type == RewardDefinition.RewardType.Ability)
                        {
                            AbilityId.TryCreate(reward.ReferenceId, out AbilityId abilityId);
                            AbilityUnlockResult unlock = ValidateAbilityUnlock(next, abilityId);
                            if (unlock == AbilityUnlockResult.Success)
                            {
                                next.UnlockedAbilities.Add(abilityId);
                            }
                            else if (unlock != AbilityUnlockResult.AlreadyUnlocked)
                            {
                                Debug.LogWarning($"[MissionBoard] Recompensa de habilidad inválida '{reward.ReferenceId}' ({unlock}).");
                                if (confirmedByBackend) { SetClaimWarning("Una recompensa de habilidad no pudo aplicarse."); continue; }
                                return StashOperationResult.InvalidInventory;
                            }
                        }
                    }
                }

                if (itemsToAdd.Count > 0)
                {
                    if (authoritativeLists)
                    {
                        // When backend already granted itemRewards into authoritative Loadout/Stash, do not duplicate them locally.
                        if (!itemRewardsGrantedByBackend)
                        {
                            deferredRewardItems = itemsToAdd;
                        }
                    }
                    else
                    {
                        if (!TryGrantRewardItemsLoadoutThenStash(next.Loadout, next.Stash, itemsToAdd))
                        {
                            if (!confirmedByBackend) return StashOperationResult.InventoryFull;
                            Debug.LogWarning("[MissionBoard] Neither Loadout nor Stash can admit the reward items of a claim the backend confirmed; the contract closes without them.");
                            SetClaimWarning("El Inventario y el Alijo están llenos: las recompensas de objetos del contrato no se entregaron.");
                            itemsToAdd.Clear();
                        }
                    }
                }

                if (!authoritativeLists && loadoutGemsToAdd.Count > 0)
                {
                    var existingGemIds = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < next.Loadout.Count; i++)
                    {
                        if (next.Loadout[i].GemInstance.IsPresent)
                        {
                            existingGemIds.Add(next.Loadout[i].GemInstance.InstanceId);
                        }
                    }

                    var gemsToInsert = new List<StashItem>(loadoutGemsToAdd.Count);
                    for (int i = 0; i < loadoutGemsToAdd.Count; i++)
                    {
                        StashItem gem = loadoutGemsToAdd[i];
                        if (gem.GemInstance.IsPresent && existingGemIds.Contains(gem.GemInstance.InstanceId))
                        {
                            continue;
                        }
                        gemsToInsert.Add(gem);
                    }

                    if (gemsToInsert.Count > 0)
                    {
                        if (ExceedsCapacity(next.Loadout, gemsToInsert, LocalProfileSnapshot.MaxLoadoutSlots))
                        {
                            if (!confirmedByBackend) return StashOperationResult.InventoryFull;
                            Debug.LogWarning("[MissionBoard] The Loadout cannot admit the reward gems of a claim the backend confirmed; the contract closes without them.");
                            SetClaimWarning("El Inventario está lleno: las gemas de recompensa del contrato no se entregaron.");
                        }
                        else if (!TryMerge(next.Loadout, gemsToInsert, LocalProfileSnapshot.MaxLoadoutSlots))
                        {
                            return StashOperationResult.PersistenceFailed;
                        }
                        else
                        {
                            Debug.Log($"[MissionBoard] {gemsToInsert.Count} gemas de recompensa añadidas al Inventario local exitosamente.");
                        }
                    }
                }
            }

            if (authoritativeLists)
            {
                // The backend consumed the delivered units in the same write as the claim and answered with the post-claim lists
                // (slot sorted, explicit provenance): they replace Stash and Loadout through the ordinary hydration path, so the
                // delivered units never come back and a replayed claim cannot consume them twice.
                var hydration = new Grimhold.Backend.InventoryData
                {
                    inventorySchemaVersion = current.InventorySchemaVersion,
                    stash = authoritativeStash,
                    loadout = authoritativeLoadout,
                    currency = next.Currency,
                    revision = Math.Max(next.RemoteRevision, authoritativeRevision ?? next.RemoteRevision),
                    // The claim never changes prepared equipment and its response carries none: rebuilding it from the local cache is lossy for
                    // a fully featured piece, so the hydration runs without it and the current loadout is carried over unchanged below.
                    preparedEquipment = default
                };
                if (!ApplicationStashServiceBootstrapper.HydrateSnapshot(_profileId, next, hydration, null, _lootCatalog, _abilityCatalog))
                    return StashOperationResult.HydrationFailed;
                next.PreparedEquipment = current.PreparedEquipment;
                // The claim never decides that the equipment is hydrated: the hydration above resets the flag (FIX-104 N7).
                next.RequiresEquipmentHydration = current.RequiresEquipmentHydration;
                // Neither does it decide anything about a raid reservation: the response carries none, so the hydration would wipe the
                // local one (FIX-104 N8). The reservation state is carried over unchanged.
                next.PendingReservation = current.PendingReservation;
                next.AdmissionPendingReservationId = current.AdmissionPendingReservationId;
                if (deferredRewardItems != null)
                {
                    // Legacy mock backends that do not return itemRewards apply deferred local item rewards into Loadout first, then Stash fallback.
                    if (!TryGrantRewardItemsLoadoutThenStash(next.Loadout, next.Stash, deferredRewardItems))
                    {
                        // The backend confirmed the claim: the contract closes anyway and never stays pending forever (FIX-104 N6).
                        Debug.LogWarning("[MissionBoard] Neither Loadout nor Stash can admit the reward items of a claim the backend confirmed; the contract closes without them.");
                        SetClaimWarning("El Inventario y el Alijo están llenos: las recompensas de objetos del contrato no se entregaron.");
                    }
                }
            }

            if (authoritativeCurrency.HasValue)
            {
                if (authoritativeCurrency.Value < 0) return StashOperationResult.InvalidInventory;
                next.Currency = authoritativeCurrency.Value;
                Debug.Log($"[MissionBoard] Saldo de Oro sincronizado autoritativamente tras reclamo: {next.Currency}");
            }

            if (authoritativeRevision.HasValue && authoritativeRevision.Value > next.RemoteRevision)
            {
                next.RemoteRevision = authoritativeRevision.Value;
            }

            next.ActiveMissions[index].State = MissionState.Reclamada;
            next.ActiveMissions[index].PendingClaim = null;
            // The window of the backend claim key wins over the clock after the await (reset-boundary race).
            next.ActiveMissions[index].ClosedRotationWindowId = !string.IsNullOrEmpty(claimRotationWindowId)
                ? claimRotationWindowId
                : (mission.Type == MissionType.Semanal
                    ? GetCurrentWeeklyRotationWindow().WindowId
                    : GetCurrentDailyRotationWindow().WindowId);

            RecordNarrativeChainClaim(next, mission.MissionId);

            // Recalculate other active missions against the new Loadout state
            SynchronizeActiveResourceMissions(next);

            var result = Commit(next);
            if (result == StashOperationResult.Success)
            {
                Debug.Log($"[MissionBoard] Misión '{mission.Title}' reclamada y persistida correctamente en disco.");
            }
            return result;
        }
    }

    public StashOperationResult TryApplyMissionProgress(MissionContributionEvent contribution)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null) return StashOperationResult.InvalidInventory;
            if (_missionCatalog == null) return StashOperationResult.PersistenceFailed;

            if (!string.IsNullOrEmpty(contribution.EventId))
            {
                if (_processedMissionEventIds.Contains(contribution.EventId))
                {
                    // Idempotent discard of duplicate event
                    return StashOperationResult.Success;
                }

                _processedMissionEventIds.Add(contribution.EventId);
                _processedMissionEventQueue.Enqueue(contribution.EventId);
                if (_processedMissionEventQueue.Count > MaxTrackedMissionEvents)
                {
                    var oldest = _processedMissionEventQueue.Dequeue();
                    _processedMissionEventIds.Remove(oldest);
                }
            }

            var next = current.Clone();
            bool rotatedWeekly = SynchronizeWeeklyRotation(next, _missionCatalog);
            bool changed = rotatedWeekly;
            DateTimeOffset utcNow = _missionClock.UtcNow;
            WeeklyRotationWindow weeklyWindow = WeeklyMissionRotationEngine.ComputeWindow(utcNow, GetWeeklyRotationConfig());
            List<(MissionId id, MissionState state, int priority)> changedMissions = null;

            for (int i = 0; i < next.ActiveMissions.Count; i++)
            {
                var instance = next.ActiveMissions[i];
                if (instance.State != MissionState.Activa) continue;

                if (_missionCatalog.TryGet(instance.MissionId.Value, out var definition))
                {
                    if (definition.Type == MissionType.Semanal &&
                        (!string.Equals(instance.CycleWindowId, weeklyWindow.WindowId, StringComparison.Ordinal) ||
                         utcNow >= weeklyWindow.NextResetUtc))
                    {
                        continue;
                    }

                    if (MissionProgressEngine.TryApplyProgress(instance, definition, contribution))
                    {
                        changed = true;
                        if (changedMissions == null) changedMissions = new List<(MissionId, MissionState, int)>();
                        int priority = instance.State == MissionState.PendienteDeReclamar ? 2
                            : (definition.Type == MissionType.Semanal ? 0 : 1);
                        changedMissions.Add((instance.MissionId, instance.State, priority));
                    }
                }
            }

            if (changed)
            {
                var commitResult = Commit(next, synchronizeResourceMissions: false);
                if (commitResult == StashOperationResult.Success && changedMissions != null)
                {
                    changedMissions.Sort((a, b) => a.priority.CompareTo(b.priority));
                    for (int m = 0; m < changedMissions.Count; m++)
                    {
                        MissionProgressChanged?.Invoke(changedMissions[m].id, changedMissions[m].state);
                    }
                }
                return commitResult;
            }

            return StashOperationResult.Success;
        }
    }

    /// <summary>
    /// Live Raid possession of a loot id (FIX-104). <paramref name="currentDungeonAmount"/> counts the Dungeon units of any expedition
    /// (CON_E_005); <paramref name="sameExpeditionAmount"/> the most units of a single expedition (CON_E_006) and defaults to the former.
    /// </summary>
    public StashOperationResult TrySyncRaidResourcePossession(string lootId, int currentDungeonAmount, int sameExpeditionAmount = -1)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null) return StashOperationResult.InvalidInventory;
            if (_missionCatalog == null) return StashOperationResult.PersistenceFailed;
            if (string.IsNullOrEmpty(lootId)) return StashOperationResult.Success;

            var next = current.Clone();
            bool changed = false;
            List<(MissionId id, MissionState state)> changedMissions = null;

            for (int i = 0; i < next.ActiveMissions.Count; i++)
            {
                var instance = next.ActiveMissions[i];
                if (instance.State != MissionState.Activa) continue;

                if (_missionCatalog.TryGet(instance.MissionId.Value, out var definition) &&
                    MissionProgressEngine.EvaluateRaidDynamicPossession(instance, definition, lootId, currentDungeonAmount, sameExpeditionAmount))
                {
                    changed = true;
                    if (changedMissions == null) changedMissions = new List<(MissionId, MissionState)>();
                    changedMissions.Add((instance.MissionId, instance.State));
                }
            }

            if (changed)
            {
                var commitResult = Commit(next, synchronizeResourceMissions: false);
                if (commitResult == StashOperationResult.Success && changedMissions != null)
                {
                    for (int m = 0; m < changedMissions.Count; m++)
                    {
                        MissionProgressChanged?.Invoke(changedMissions[m].id, changedMissions[m].state);
                    }
                }
                return commitResult;
            }

            return StashOperationResult.Success;
        }
    }

    public bool TryGetCharacterAttributeState(out CharacterAttributeState state)
    {
        lock (_sync)
        {
            state = default;
            LocalProfileSnapshot snapshot = _repository.Snapshot;
            if (!IsAvailable || snapshot == null || snapshot.ProfileId != _profileId)
            {
                return false;
            }

            state = snapshot.CharacterAttributes;
            return true;
        }
    }

    public CharacterAttributeAssignmentCommitResult TryAssignCharacterAttribute(
        CharacterAttribute attribute,
        out CharacterAttributeAssignmentFailure failure)
    {
        lock (_sync)
        {
            failure = CharacterAttributeAssignmentFailure.None;
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
            {
                return CharacterAttributeAssignmentCommitResult.Unavailable;
            }

            if (!CharacterAttributeAssignmentRules.TryAssign(
                    ProgressionBalanceDefaults.InitialMaximumAttributeValue,
                    current.CharacterAttributes,
                    attribute,
                    out CharacterAttributeState candidate,
                    out failure))
            {
                return CharacterAttributeAssignmentCommitResult.Rejected;
            }

            if (!TryRevalidatePreparedAbilities(
                    current,
                    candidate,
                    out PreparedAbilityLoadout revalidatedAbilities,
                    out string abilityError))
            {
                Debug.LogError($"[LocalProfileStore] Attribute assignment found invalid prepared abilities: {abilityError}");
                return CharacterAttributeAssignmentCommitResult.PersistenceFailed;
            }

            LocalProfileSnapshot next = current.Clone();
            next.CharacterAttributes = candidate;
            next.PreparedAbilities = revalidatedAbilities;
            return Commit(next) == StashOperationResult.Success
                ? CharacterAttributeAssignmentCommitResult.Success
                : CharacterAttributeAssignmentCommitResult.PersistenceFailed;
        }
    }

    /// <summary>Applies the gem endpoint's authoritative lists through the existing hydration transaction.</summary>
    public StashOperationResult ApplyConfirmedGemInstall(Grimhold.Backend.MoveItemResult result, int expectedRevision)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.RemoteRevision != expectedRevision ||
                !ApplicationStashServiceBootstrapper.IsInstanceSchema(current.InventorySchemaVersion) || current.RequiresEquipmentHydration ||
                current.PendingReservation != null || current.PendingExtractionCommit != null ||
                result.stash == null || result.loadout == null || result.revision <= expectedRevision)
                return StashOperationResult.InvalidInventory;
            // The endpoint changes only these lists and revision. Retain the aggregate's other fields.
            return ReconcileRemoteState(new Grimhold.Backend.InventoryData
            {
                inventorySchemaVersion = current.InventorySchemaVersion, stash = result.stash, loadout = result.loadout,
                revision = result.revision, currency = current.Currency,
                preparedEquipment = Grimhold.Backend.PreparedEquipmentData.FromLoadout(current.PreparedEquipment)
            }, null, _lootCatalog, _abilityCatalog);
        }
    }

    /// <summary>
    /// Applies an upgrade's authoritative snapshot (TASK-303): gold, both lists and prepared equipment come from
    /// the response, so an equipped upgraded instance keeps its slot with its new modifiers. Unlike the gem path,
    /// local prepared equipment is never copied because the upgrade may have changed an equipped instance.
    /// </summary>
    public StashOperationResult ApplyConfirmedUpgrade(Grimhold.Backend.UpgradeItemResult result, int expectedRevision)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.RemoteRevision != expectedRevision ||
                !ApplicationStashServiceBootstrapper.IsInstanceSchema(current.InventorySchemaVersion) || current.RequiresEquipmentHydration ||
                current.PendingReservation != null || current.PendingExtractionCommit != null ||
                result.stash == null || result.loadout == null || result.revision <= expectedRevision)
                return StashOperationResult.InvalidInventory;
            return ReconcileRemoteState(new Grimhold.Backend.InventoryData
            {
                inventorySchemaVersion = current.InventorySchemaVersion, stash = result.stash, loadout = result.loadout,
                revision = result.revision, currency = result.currency, preparedEquipment = result.preparedEquipment
            }, null, _lootCatalog, _abilityCatalog);
        }
    }

    /// <summary>
    /// Applies the bulk transfer endpoint's authoritative lists through the hydration transaction: one
    /// commit, local state equal to the backend result. The revision must advance because a bulk that
    /// moved nothing writes nothing and is never applied.
    /// </summary>
    public StashOperationResult ApplyConfirmedTransferAll(Grimhold.Backend.TransferAllResult result)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || !InventorySchemaSupportsSlots(current.InventorySchemaVersion) ||
                current.RequiresEquipmentHydration || current.PendingReservation != null ||
                current.PendingExtractionCommit != null ||
                result.stash == null || result.loadout == null || result.revision <= current.RemoteRevision)
                return StashOperationResult.InvalidInventory;
            return ReconcileRemoteState(new Grimhold.Backend.InventoryData
            {
                inventorySchemaVersion = current.InventorySchemaVersion, stash = result.stash, loadout = result.loadout,
                revision = result.revision, currency = current.Currency,
                preparedEquipment = Grimhold.Backend.PreparedEquipmentData.FromLoadout(current.PreparedEquipment)
            }, null, _lootCatalog, _abilityCatalog);
        }
    }

    private static bool InventorySchemaSupportsSlots(int schema) => ApplicationStashServiceBootstrapper.SupportsSlots(schema);

    /// <summary>Commits the complete training grant acknowledgement without re-planning ownership locally.</summary>
    public StashOperationResult ApplyConfirmedTrainingWeapon(Grimhold.Backend.TrainingWeaponResult result, int expectedRevision)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.RemoteRevision != expectedRevision ||
                current.RequiresEquipmentHydration || current.PendingReservation != null ||
                result.stash == null || result.loadout == null || result.revision <= expectedRevision)
                return StashOperationResult.InvalidInventory;
            return ReconcileRemoteState(new Grimhold.Backend.InventoryData
            {
                inventorySchemaVersion = current.InventorySchemaVersion,
                stash = result.stash, loadout = result.loadout, preparedEquipment = result.preparedEquipment,
                revision = result.revision, currency = current.Currency
            }, null, _lootCatalog, _abilityCatalog);
        }
    }

    /// <summary>
    /// Applies a respec's authoritative snapshot (TASK-304, Doc 04 §11) as one commit: attributes, gold, both lists,
    /// prepared equipment and prepared abilities all come from the response, so a weapon or ability the reset build
    /// no longer qualifies for is already unequipped. A replayed transaction (<c>alreadySecured</c>) carries the same
    /// snapshot and applies identically: the balance is assigned, never debited, so it cannot charge twice.
    /// Unlike <see cref="ForceCharacterAttributeState"/> a prepared ability is never revalidated locally, because the
    /// server already decided which slots stay. Anything older than the local revision, or that fails validation,
    /// leaves the profile untouched.
    /// </summary>
    public StashOperationResult ApplyConfirmedRespec(Grimhold.Backend.RespecResult result)
    {
        lock (_sync)
        {
            var current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId ||
                current.RequiresEquipmentHydration || current.PendingReservation != null ||
                current.PendingExtractionCommit != null || current.PendingDefeatCommit != null ||
                result.stash == null || result.loadout == null || result.revision < current.RemoteRevision ||
                !CharacterAttributeState.TryCreate(
                    result.characterAttributes.vitality, result.characterAttributes.resistance,
                    result.characterAttributes.strength, result.characterAttributes.dexterity,
                    result.characterAttributes.intelligence, result.characterAttributes.luck,
                    result.characterAttributes.availablePoints, out CharacterAttributeState attributes))
                return StashOperationResult.InvalidInventory;

            LocalProfileSnapshot next = current.Clone();
            if (!ApplicationStashServiceBootstrapper.HydrateSnapshot(_profileId, next, new Grimhold.Backend.InventoryData
            {
                inventorySchemaVersion = current.InventorySchemaVersion, stash = result.stash, loadout = result.loadout,
                preparedEquipment = result.preparedEquipment, currency = result.currency, revision = result.revision
            }, null, _lootCatalog, _abilityCatalog))
                return StashOperationResult.HydrationFailed;

            if (!TryReadPreparedAbilities(result.preparedAbilities, next.UnlockedAbilities, attributes, out PreparedAbilityLoadout abilities))
                return StashOperationResult.InvalidInventory;

            next.CharacterAttributes = attributes;
            next.PreparedAbilities = abilities;
            StashOperationResult committed = Commit(next);
            if (committed == StashOperationResult.Success) SetRespecCost(result.cost);
            return committed;
        }
    }

    private bool TryReadPreparedAbilities(
        Grimhold.Backend.PreparedAbilitiesDto dto,
        IReadOnlyList<AbilityId> unlocked,
        in CharacterAttributeState attributes,
        out PreparedAbilityLoadout loadout)
    {
        loadout = default;
        AbilityId slot1 = default, slot2 = default;
        if ((!string.IsNullOrEmpty(dto.slot1) && !AbilityId.TryCreate(dto.slot1, out slot1)) ||
            (!string.IsNullOrEmpty(dto.slot2) && !AbilityId.TryCreate(dto.slot2, out slot2)))
            return false;
        var candidate = new PreparedAbilityLoadout(slot1, slot2);
        if (!PreparedAbilityLoadout.TryValidate(candidate, unlocked, attributes, _abilityCatalog, out _)) return false;
        loadout = candidate;
        return true;
    }

    public void SetRemoteRevision(int revision)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (IsAvailable && current != null && current.ProfileId == _profileId)
            {
                LocalProfileSnapshot next = current.Clone();
                next.RemoteRevision = revision;
                Commit(next);
            }
        }
    }

    public StashOperationResult ReconcileRemoteState(
        Grimhold.Backend.InventoryData? inventoryData,
        Grimhold.Backend.ProgressionData? progressionData,
        LootDefinitionCatalog catalog,
        AbilityDefinitionCatalog abilityCatalog) =>
        ReconcileRemoteStateCore(inventoryData, progressionData, catalog, abilityCatalog, null);

    private StashOperationResult ReconcileRemoteStateCore(
        Grimhold.Backend.InventoryData? inventoryData,
        Grimhold.Backend.ProgressionData? progressionData,
        LootDefinitionCatalog catalog,
        AbilityDefinitionCatalog abilityCatalog,
        Func<LocalProfileSnapshot, bool> validateCandidate)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (IsAvailable && current != null && current.ProfileId == _profileId)
            {
                LocalProfileSnapshot next = current.Clone();
                if (!ApplicationStashServiceBootstrapper.HydrateSnapshot(
                    _profileId, next, inventoryData, progressionData, catalog, abilityCatalog))
                {
                    return StashOperationResult.HydrationFailed;
                }

                if (validateCandidate != null && !validateCandidate(next))
                    return StashOperationResult.HydrationFailed;

                // The revision is directly assigned from the backend data, bypassing
                // Math.Max to ensure it matches the server exactly even if it was rolled back or reset.
                if (inventoryData.HasValue)   next.RemoteRevision = inventoryData.Value.revision;
                if (progressionData.HasValue) next.RemoteRevision = progressionData.Value.revision;

                StashOperationResult committed = Commit(next);
                if (committed == StashOperationResult.Success && progressionData.HasValue)
                    SetRespecCost(progressionData.Value.respecCost);
                return committed;
            }
            return StashOperationResult.PersistenceFailed;
        }
    }

    public void ForceCharacterAttributeState(CharacterAttributeState state)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
                return;

            if (!TryRevalidatePreparedAbilities(
                    current,
                    state,
                    out PreparedAbilityLoadout revalidatedAbilities,
                    out string abilityError))
            {
                Debug.LogError($"[LocalProfileStore] Forced attributes found invalid prepared abilities: {abilityError}");
                return;
            }

            LocalProfileSnapshot next = current.Clone();
            next.CharacterAttributes = state;
            next.PreparedAbilities = revalidatedAbilities;
            Commit(next);
        }
    }

    public StashOperationResult TryCreditCurrency(long amount)
    {
        if (amount <= 0) return StashOperationResult.InvalidInventory;
        if (_repository.Snapshot.Currency > long.MaxValue - amount) return StashOperationResult.InvalidInventory;
        var next = _repository.Snapshot.Clone();
        next.Currency += amount;
        return Commit(next);
    }

    public StashOperationResult TryDebitCurrency(long amount)
    {
        if (amount <= 0) return StashOperationResult.InvalidInventory;
        if (_repository.Snapshot.Currency < amount) return StashOperationResult.InvalidInventory;
        var next = _repository.Snapshot.Clone();
        next.Currency -= amount;
        return Commit(next);
    }

    public StashOperationResult TrySecureLoot(IReadOnlyList<StashItem> items)
    {
        if (!HasValidItems(items)) return StashOperationResult.InvalidInventory;
        if (!IsAvailable || _repository.Snapshot == null) return StashOperationResult.InvalidInventory;
        if (!CanAdmitStashItems(_repository.Snapshot.Stash, items)) return StashOperationResult.InventoryFull;
        var next = _repository.Snapshot.Clone();
        if (!TryMerge(next.Stash, items, StashCapacity)) return StashOperationResult.InvalidInventory;
        return Commit(next);
    }

    /// <summary>
    /// Applies one authority-issued trade to the Inventory (Loadout) and Currency as a single
    /// commit. Sales are checked against the confirmed Inventory, sales may fund purchases, and
    /// Currency and slot capacity are validated on the final state of every line together, the
    /// same semantics as <see cref="MerchantTradePreview"/>. Buy and sell lines of the same loot
    /// stay independent. Any failure leaves the profile unchanged and publishes nothing;
    /// a ticket whose transaction id was already persisted returns
    /// <see cref="StashOperationResult.AlreadyApplied"/> without mutating or publishing.
    /// </summary>
    /// <summary>
    /// Whether the trade with this transaction id is already persisted in the confirmed profile.
    /// A transaction at or below the idempotency watermark counts as applied.
    /// </summary>
    public bool IsTradeApplied(ProfileId profileId, ShopTransactionId transactionId)
    {
        if (!profileId.IsValid || profileId != _profileId || !transactionId.IsValid)
            return false;

        lock (_sync)
        {
            return IsShopReceiptApplied(_repository.Snapshot, new ShopTransactionReceipt(transactionId, _profileId));
        }
    }

    public StashOperationResult TryCommitTrade(ProfileId profileId, MerchantTradeTicket ticket)
    {
        lock (_sync)
        {
            StashOperationResult result = PlanTrade(profileId, ticket, dryRun: false, out LocalProfileSnapshot next);
            return result == StashOperationResult.Success ? Commit(next) : result;
        }
    }

    /// <summary>
    /// Plans the same candidate as TryCommitTrade, without saving or publishing. On a gem-instance schema a purchase or buyback of
    /// gems passes this dry run (each unit needing its own free slot, else <see cref="StashOperationResult.InventoryFull"/>), because
    /// the backend places the instances and the profile then takes them from its response; TryCommitTrade still never mints a gem.
    /// </summary>
    public StashOperationResult EvaluateTrade(ProfileId profileId, MerchantTradeTicket ticket) =>
        PlanTrade(profileId, ticket, dryRun: true, out _);

    private StashOperationResult PlanTrade(ProfileId profileId, MerchantTradeTicket ticket, bool dryRun, out LocalProfileSnapshot candidate)
    {
        candidate = null;
        if (ticket == null || !profileId.IsValid || profileId != _profileId || !ticket.IsWellFormed)
            return StashOperationResult.InvalidInventory;

        lock (_sync)
        {
            var receipt = new ShopTransactionReceipt(ticket.TransactionId, _profileId);
            LocalProfileSnapshot current = _repository.Snapshot;
            // Replay receipts before the reservation gate, matching backend idempotency.
            if (IsShopReceiptApplied(current, receipt))
                return StashOperationResult.AlreadyApplied;

            StashOperationResult gate = BeginTownMutation(out current);
            if (gate != StashOperationResult.Success) return gate;

            LocalProfileSnapshot next = current.Clone();
            long saleTotal = 0;
            foreach (MerchantPricedTradeLine sale in ticket.Sales)
            {
                int saleIndex = FindIndex(next.Loadout, sale.LootId);
                if (saleIndex < 0 ||
                    !TryRemoveAt(next.Loadout, next.Loadout[saleIndex].Slot, sale.LootId, sale.Amount) ||
                    saleTotal > long.MaxValue - sale.Total)
                    return StashOperationResult.InvalidInventory;
                saleTotal += sale.Total;
            }

            long purchaseTotal = 0;
            bool hasGemUnits = false;
            var purchased = new List<StashItem>(ticket.Purchases.Count + (ticket.Buybacks?.Count ?? 0));
            foreach (MerchantPricedTradeLine purchase in ticket.Purchases)
            {
                bool mintsGem = CannotMintGem(current, purchase.LootId);
                if (purchaseTotal > long.MaxValue - purchase.Total || (mintsGem && !dryRun))
                    return StashOperationResult.InvalidInventory;
                purchaseTotal += purchase.Total;
                hasGemUnits |= AddPurchasedUnits(purchased, purchase.LootId, purchase.Amount, mintsGem);
            }

            if (ticket.Buybacks != null)
            {
                foreach (MerchantPricedBuybackLine buyback in ticket.Buybacks)
                {
                    bool mintsGem = CannotMintGem(current, buyback.LootId);
                    if (purchaseTotal > long.MaxValue - buyback.Total || (mintsGem && !dryRun))
                        return StashOperationResult.InvalidInventory;
                    purchaseTotal += buyback.Total;
                    hasGemUnits |= AddPurchasedUnits(purchased, buyback.LootId, buyback.Amount, mintsGem);
                }
            }

            if (next.Currency > long.MaxValue - saleTotal)
                return StashOperationResult.InvalidInventory;
            long projectedCurrency = next.Currency + saleTotal - purchaseTotal;
            if (projectedCurrency < 0) return StashOperationResult.InvalidInventory;
            if (ExceedsCapacity(next.Loadout, purchased, LocalProfileSnapshot.MaxLoadoutSlots) ||
                !TryMerge(next.Loadout, purchased, LocalProfileSnapshot.MaxLoadoutSlots))
                return hasGemUnits ? StashOperationResult.InventoryFull : StashOperationResult.InvalidInventory;

            next.Currency = projectedCurrency;
            RecordShopReceipt(next, receipt);
            candidate = next;
            return StashOperationResult.Success;
        }
    }

    public StashOperationResult EvaluateBuyback(ProfileId profileId, ShopTransactionId transactionId,
        LootId lootId, int amount, long totalPrice) =>
        PlanBuyback(profileId, transactionId, lootId, amount, totalPrice, dryRun: true, out _);

    public StashOperationResult TryApplyBuyback(ProfileId profileId, ShopTransactionId transactionId,
        LootId lootId, int amount, long totalPrice)
    {
        lock (_sync)
        {
            var result = PlanBuyback(profileId, transactionId, lootId, amount, totalPrice, dryRun: false, out var next);
            return result == StashOperationResult.Success ? Commit(next) : result;
        }
    }

    private StashOperationResult PlanBuyback(ProfileId profileId, ShopTransactionId transactionId,
        LootId lootId, int amount, long totalPrice, bool dryRun, out LocalProfileSnapshot next)
    {
        next = null;
        if (!profileId.IsValid || profileId != _profileId || !transactionId.IsValid ||
            !lootId.IsValid || amount < 1 || amount > 999 || totalPrice < 0)
            return StashOperationResult.InvalidInventory;
        lock (_sync)
        {
            if (!IsAvailable || _repository.Snapshot == null) return StashOperationResult.InvalidInventory;
            var receipt = new ShopTransactionReceipt(transactionId, profileId);
            if (IsShopReceiptApplied(_repository.Snapshot, receipt)) return StashOperationResult.AlreadyApplied;
            var gate = BeginTownMutation(out var current);
            if (gate != StashOperationResult.Success) return gate;
            bool mintsGem = CannotMintGem(current, lootId);
            if (mintsGem && !dryRun) return StashOperationResult.InvalidInventory;
            var units = new List<StashItem>();
            AddPurchasedUnits(units, lootId, amount, mintsGem);
            IReadOnlyList<StashItem> items = units;
            if (current.Currency < totalPrice) return StashOperationResult.InvalidInventory;
            if (ExceedsCapacity(current.Loadout, items, LocalProfileSnapshot.MaxLoadoutSlots))
                return mintsGem ? StashOperationResult.InventoryFull : StashOperationResult.InvalidInventory;
            var candidate = current.Clone();
            if (!TryMerge(candidate.Loadout, items, LocalProfileSnapshot.MaxLoadoutSlots)) return StashOperationResult.InvalidInventory;
            candidate.Currency -= totalPrice;
            RecordShopReceipt(candidate, receipt);
            next = candidate;
            return StashOperationResult.Success;
        }
    }

    /// <summary>Atomically caches authoritative shop state and its receipt. V3 uses full inventory hydration.</summary>
    public StashOperationResult ApplyBuybackAcknowledgement(ProfileId profileId, ShopTransactionId transactionId,
        Grimhold.Backend.ShopTransactionResult response)
    {
        lock (_sync)
        {
            if (!IsAvailable || _repository.Snapshot == null || profileId != _profileId || !transactionId.IsValid ||
                response.currency < 0 || response.revision < 0 || response.loadout == null)
                return StashOperationResult.InvalidInventory;
            var receipt = new ShopTransactionReceipt(transactionId, profileId);
            if (IsShopReceiptApplied(_repository.Snapshot, receipt)) return StashOperationResult.AlreadyApplied;
            var gate = BeginTownMutation(out var current);
            if (gate != StashOperationResult.Success) return gate;
            var next = current.Clone();
            next.Loadout.Clear();
            if (ApplicationStashServiceBootstrapper.IsInstanceSchema(current.InventorySchemaVersion))
            {
                if (!ApplicationStashServiceBootstrapper.HydrateSnapshot(_profileId, next,
                    new Grimhold.Backend.InventoryData
                    {
                        inventorySchemaVersion = current.InventorySchemaVersion, loadout = response.loadout, stash = response.stash,
                        currency = response.currency, preparedEquipment = response.preparedEquipment,
                        revision = response.revision
                    }, null, _lootCatalog, _abilityCatalog)) return StashOperationResult.HydrationFailed;
                if (next.Loadout.Count != response.loadout.Length ||
                    (response.stash != null && next.Stash.Count != response.stash.Length))
                    return StashOperationResult.InvalidInventory;
            }
            else
            {
                // Legacy acknowledgements require no Store catalog; keep their original validation.
                var seenSlots = new HashSet<int>();
                for (int i = 0; i < response.loadout.Length; i++)
                {
                    var item = response.loadout[i];
                    var lootId = new LootId(item.lootId);
                    int slot = current.InventorySchemaVersion == 2 ? item.slot : i;
                    if (!lootId.IsValid || item.amount <= 0 || slot < 0 || !seenSlots.Add(slot))
                        return StashOperationResult.InvalidInventory;
                    next.Loadout.Add(new StashItem(lootId, item.amount, slot));
                }
                next.Loadout.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            }
            next.Currency = response.currency;
            next.RemoteRevision = response.revision;
            RecordShopReceipt(next, receipt);
            return Commit(next);
        }
    }

    private static bool IsShopReceiptApplied(LocalProfileSnapshot snapshot, ShopTransactionReceipt receipt)
    {
        if (receipt.TransactionId.Timestamp <= snapshot.ShopIdempotencyWatermark)
            return true;

        foreach (var applied in snapshot.AppliedShopTransactionReceipts)
            if (applied.Equals(receipt)) return true;
        return false;
    }

    /// <summary>
    /// A v4 gem unit carries a backend-issued id, so a local plan can neither mint nor stack one: an identity-less unit
    /// would merge into a stack and fail v4 validation. Gems reach the profile only through authoritative snapshots.
    /// </summary>
    private bool CannotMintGem(LocalProfileSnapshot snapshot, LootId lootId) =>
        snapshot.InventorySchemaVersion >= ApplicationStashServiceBootstrapper.GemInstanceSchemaVersion &&
        _lootCatalog != null && _lootCatalog.TryGet(lootId.Value, out LootDefinition definition) &&
        definition.GemDefinition != null;

    /// <summary>
    /// Adds the units a purchase or buyback line brings. A gem of a gem-instance schema is <paramref name="amount"/> placeholder units
    /// that only count slots in a dry run (the instances are the backend's); anything else is one stackable entry, as before.
    /// </summary>
    private static bool AddPurchasedUnits(List<StashItem> target, LootId lootId, int amount, bool isInstanceGem)
    {
        if (!isInstanceGem)
        {
            target.Add(new StashItem(lootId, amount));
            return false;
        }

        MerchantGemShopRules.AddProjectedUnits(target, lootId, amount);
        return true;
    }

    private static void RecordShopReceipt(LocalProfileSnapshot next, ShopTransactionReceipt receipt)
    {
        next.AppliedShopTransactionReceipts.Add(receipt);
        next.AppliedShopTransactionReceipts.Sort((a, b) => a.TransactionId.Timestamp.CompareTo(b.TransactionId.Timestamp));

        while (next.AppliedShopTransactionReceipts.Count > LocalProfileSnapshot.MaxAppliedShopTransactionReceipts)
        {
            var oldest = next.AppliedShopTransactionReceipts[0];
            next.AppliedShopTransactionReceipts.RemoveAt(0);
            if (oldest.TransactionId.Timestamp > next.ShopIdempotencyWatermark)
                next.ShopIdempotencyWatermark = oldest.TransactionId.Timestamp;
        }
    }

    public StashOperationResult TryConsumeStashSlot(int slot, LootId id, int amount)
    {
        if (!IsAvailable || _repository.Snapshot == null) return StashOperationResult.InvalidInventory;
        var next = _repository.Snapshot.Clone();
        if (!TryRemoveAt(next.Stash, slot, id, amount)) return StashOperationResult.InvalidInventory;
        return Commit(next);
    }

    public StashOperationResult TryConsumeLoot(LootId lootId, int amount)
    {
        if (!lootId.IsValid || amount <= 0 || !IsAvailable || _repository.Snapshot == null) return StashOperationResult.InvalidInventory;
        var next = _repository.Snapshot.Clone();
        if (!TryRemove(next.Stash, lootId, amount)) return StashOperationResult.InvalidInventory;
        return Commit(next);
    }

    /// <summary>
    /// Reads the confirmed snapshot for a Town Stash, Loadout or Equipment mutation. A reservation
    /// owns Inventory and Equipment until it is confirmed or rolled back, so none of these
    /// operations may run while one is pending: a later rollback would overwrite their result.
    /// </summary>
    private StashOperationResult BeginTownMutation(out LocalProfileSnapshot current)
    {
        current = _repository.Snapshot;
        if (!IsAvailable || current == null) return StashOperationResult.InvalidInventory;
        return current.PendingReservation != null
            ? StashOperationResult.ReservationPending
            : StashOperationResult.Success;
    }

    // Each transfer is planned once: the Try method commits the planned snapshot and the Evaluate
    // method discards it, so a dry run always reports exactly what the transfer would return. A
    // plan that succeeds with no snapshot means there is nothing to change.

    public StashOperationResult TryTransferToLoadout(LootId lootId, int amount) =>
        CommitPlan(PlanTransferToLoadout(lootId, amount, out LocalProfileSnapshot next), next);

    public StashOperationResult TryTransferToStash(LootId lootId, int amount) =>
        CommitPlan(PlanTransferToStash(lootId, amount, out LocalProfileSnapshot next), next);

    public StashOperationResult TryTransferAllToLoadout() =>
        CommitPlan(PlanTransferAllToLoadout(out LocalProfileSnapshot next), next);

    public StashOperationResult TryTransferAllToStash() =>
        CommitPlan(PlanTransferAllToStash(out LocalProfileSnapshot next), next);

    /// <summary>Reports what <see cref="TryTransferToLoadout"/> would return now, changing nothing.</summary>
    public StashOperationResult EvaluateTransferToLoadout(LootId lootId, int amount) =>
        PlanTransferToLoadout(lootId, amount, out _);

    /// <summary>Reports what <see cref="TryTransferToStash"/> would return now, changing nothing.</summary>
    public StashOperationResult EvaluateTransferToStash(LootId lootId, int amount) =>
        PlanTransferToStash(lootId, amount, out _);

    /// <summary>Reports what <see cref="TryTransferAllToLoadout"/> would return now, changing nothing.</summary>
    public StashOperationResult EvaluateTransferAllToLoadout() => PlanTransferAllToLoadout(out _);

    /// <summary>Reports what <see cref="TryTransferAllToStash"/> would return now, changing nothing.</summary>
    public StashOperationResult EvaluateTransferAllToStash() => PlanTransferAllToStash(out _);

    // Compatibility order is unambiguous only when the list has one stack per definition.
    public StashOperationResult TryOrder(InventoryList list, IReadOnlyList<LootId> lootIds) =>
        CommitPlan(PlanOrder(list, ResolveSlotOrder(list, lootIds), out LocalProfileSnapshot next), next);

    public StashOperationResult EvaluateOrder(InventoryList list, IReadOnlyList<LootId> lootIds) =>
        PlanOrder(list, ResolveSlotOrder(list, lootIds), out _);

    private IReadOnlyList<int> ResolveSlotOrder(InventoryList list, IReadOnlyList<LootId> lootIds)
    {
        if (lootIds == null) return null;
        var source = list == InventoryList.Stash ? GetStash() : GetLoadout();
        var slots = new List<int>();
        var ids = new HashSet<LootId>();
        foreach (StashItem item in source) if (!ids.Add(item.LootId)) return null;
        foreach (LootId id in lootIds)
        {
            int index = FindIndex(source, id);
            if (index < 0) return null;
            slots.Add(source[index].Slot);
        }
        return slots;
    }

    public StashOperationResult TryOrderSlots(InventoryList list, IReadOnlyList<int> slots) =>
        CommitPlan(PlanOrder(list, slots, out LocalProfileSnapshot next), next);
    public StashOperationResult EvaluateOrderSlots(InventoryList list, IReadOnlyList<int> slots) => PlanOrder(list, slots, out _);

    private StashOperationResult PlanOrder(InventoryList list, IReadOnlyList<int> slots, out LocalProfileSnapshot next)
    {
        next = null;
        var gate = BeginTownMutation(out var current);
        if (gate != StashOperationResult.Success) return gate;
        if ((list != InventoryList.Stash && list != InventoryList.Loadout) || slots == null)
            return StashOperationResult.InvalidInventory;
        var source = list == InventoryList.Stash ? current.Stash : current.Loadout;
        if (!HasValidSlots(source) || slots.Count != source.Count) return StashOperationResult.InvalidInventory;
        var seen = new HashSet<int>();
        var ordered = new List<StashItem>();
        bool changed = false;
        for (int i = 0; i < slots.Count; i++)
        {
            int index = FindSlotIndex(source, slots[i]);
            if (index < 0 || !seen.Add(slots[i])) return StashOperationResult.InvalidInventory;
            ordered.Add(source[index].AtSlot(i));
            changed |= source[index].Slot != i;
        }
        if (!changed) return StashOperationResult.Success;
        next = current.Clone();
        var target = list == InventoryList.Stash ? next.Stash : next.Loadout;
        target.Clear(); target.AddRange(ordered);
        return StashOperationResult.Success;
    }

    private StashOperationResult CommitPlan(StashOperationResult plan, LocalProfileSnapshot next) =>
        plan == StashOperationResult.Success && next != null ? Commit(next) : plan;

    private int SourceSlot(LootId id, bool fromStash)
    {
        var source = fromStash ? GetStash() : GetLoadout();
        int index = FindIndex(source, id);
        return index < 0 ? -1 : source[index].Slot;
    }

    private StashOperationResult PlanTransferToLoadout(LootId id, int amount, out LocalProfileSnapshot next) =>
        PlanTransfer(SourceSlot(id, true), id, amount, true, out next);
    private StashOperationResult PlanTransferToStash(LootId id, int amount, out LocalProfileSnapshot next) =>
        PlanTransfer(SourceSlot(id, false), id, amount, false, out next);

    public StashOperationResult EvaluateTransfer(int sourceSlot, LootId id, int amount, bool fromStash) =>
        PlanTransfer(sourceSlot, id, amount, fromStash, out _);
    public StashOperationResult TryTransfer(int sourceSlot, LootId id, int amount, bool fromStash) =>
        CommitPlan(PlanTransfer(sourceSlot, id, amount, fromStash, out var next), next);

    private StashOperationResult PlanTransfer(int sourceSlot, LootId id, int amount, bool fromStash,
        out LocalProfileSnapshot next)
    {
        next = null;
        // A reservation owns the lists even when legacy lookup finds no source slot.
        // Keep its refusal ahead of every inventory-input check for Try and Evaluate alike.
        var gate = BeginTownMutation(out var current);
        if (gate != StashOperationResult.Success) return gate;
        if (!id.IsValid || amount <= 0 || sourceSlot < 0) return StashOperationResult.InvalidInventory;
        var candidate = current.Clone();
        var source = fromStash ? candidate.Stash : candidate.Loadout;
        var destination = fromStash ? candidate.Loadout : candidate.Stash;
        int index = FindSlotIndex(source, sourceSlot);
        if (index < 0 || source[index].LootId != id) return StashOperationResult.InvalidInventory;
        int actual = Math.Min(amount, source[index].Amount);
        int capacity = fromStash ? LocalProfileSnapshot.MaxLoadoutSlots : StashCapacity;
        if (!ProfileInventoryRules.TryRemoveAt(source, sourceSlot, id, actual, out StashItem moving))
            return StashOperationResult.InvalidInventory;
        var incoming = new[] { moving.AtSlot(-1) };
        if (ExceedsCapacity(destination, incoming, capacity)) return StashOperationResult.InventoryFull;
        if (!TryMerge(destination, incoming, capacity))
            return StashOperationResult.InvalidInventory;
        next = candidate;
        return StashOperationResult.Success;
    }

    /// <summary>Plans an addressed split without saving or publishing ownership changes.</summary>
    public StashOperationResult EvaluateSplit(InventoryList list, int sourceSlot, int amount, int destinationSlot, LootId lootId)
    {
        lock (_sync) return PlanSplit(list, sourceSlot, amount, destinationSlot, lootId, out _);
    }

    /// <summary>Creates one stack in an empty slot of the same list, atomically and without compaction.</summary>
    public StashOperationResult TrySplit(InventoryList list, int sourceSlot, int amount, int destinationSlot, LootId lootId)
    {
        lock (_sync)
        {
            var result = PlanSplit(list, sourceSlot, amount, destinationSlot, lootId, out var next);
            return CommitPlan(result, next);
        }
    }

    private StashOperationResult PlanSplit(InventoryList list, int sourceSlot, int amount, int destinationSlot,
        LootId lootId, out LocalProfileSnapshot next)
    {
        next = null;
        // A pending reservation owns the lists, even for malformed or missing-source input.
        var gate = BeginTownMutation(out var current);
        if (gate != StashOperationResult.Success) return gate;
        if ((list != InventoryList.Stash && list != InventoryList.Loadout) || !lootId.IsValid ||
            sourceSlot < 0 || destinationSlot < 0 || sourceSlot == destinationSlot || amount <= 0)
            return StashOperationResult.InvalidInventory;

        var items = list == InventoryList.Stash ? current.Stash : current.Loadout;
        if (!HasValidSlots(items)) return StashOperationResult.InvalidInventory;
        int index = FindSlotIndex(items, sourceSlot);
        if (index < 0 || items[index].LootId != lootId || amount >= items[index].Amount)
            return StashOperationResult.InvalidInventory;
        if (FindSlotIndex(items, destinationSlot) >= 0) return StashOperationResult.InvalidInventory;
        int capacity = list == InventoryList.Stash ? StashCapacity : LocalProfileSnapshot.MaxLoadoutSlots;
        if (destinationSlot >= capacity || items.Count >= capacity) return StashOperationResult.InventoryFull;

        var candidate = current.Clone();
        var target = list == InventoryList.Stash ? candidate.Stash : candidate.Loadout;
        // Use addressed removal, never the receive/merge rule: duplicate IDs stay separate, while mixed stacks split in Doc 07 §6 priority.
        if (!ProfileInventoryRules.TryRemoveAt(target, sourceSlot, lootId, amount, out StashItem splitPiece)) return StashOperationResult.InvalidInventory;
        target.Add(splitPiece.AtSlot(destinationSlot));
        target.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        next = candidate;
        return StashOperationResult.Success;
    }

    public StashOperationResult EvaluateMove(InventoryList from, int fromSlot, InventoryList to, int toSlot, LootId id) =>
        PlanMove(from, fromSlot, to, toSlot, id, out _);
    public StashOperationResult TryMove(InventoryList from, int fromSlot, InventoryList to, int toSlot, LootId id) =>
        CommitPlan(PlanMove(from, fromSlot, to, toSlot, id, out var next), next);

    private StashOperationResult PlanMove(InventoryList from, int fromSlot, InventoryList to, int toSlot, LootId id,
        out LocalProfileSnapshot next)
    {
        next = null;
        var gate = BeginTownMutation(out var current);
        if (gate != StashOperationResult.Success) return gate;
        if ((from != InventoryList.Stash && from != InventoryList.Loadout) ||
            (to != InventoryList.Stash && to != InventoryList.Loadout)) return StashOperationResult.InvalidInventory;
        var candidate = current.Clone();
        var source = from == InventoryList.Stash ? candidate.Stash : candidate.Loadout;
        var target = to == InventoryList.Stash ? candidate.Stash : candidate.Loadout;
        if (!ProfileInventoryRules.TryMove(source, fromSlot, target, toSlot, id,
            from == InventoryList.Stash ? StashCapacity : LocalProfileSnapshot.MaxLoadoutSlots,
            to == InventoryList.Stash ? StashCapacity : LocalProfileSnapshot.MaxLoadoutSlots))
            return StashOperationResult.InvalidInventory;
        next = candidate;
        return StashOperationResult.Success;
    }

    private StashOperationResult PlanTransferAllToLoadout(out LocalProfileSnapshot next)
    {
        next = null;
        StashOperationResult gate = BeginTownMutation(out LocalProfileSnapshot current);
        if (gate != StashOperationResult.Success) return gate;
        if (current.Stash.Count == 0) return StashOperationResult.Success;
        LocalProfileSnapshot candidate = current.Clone();
        if (ExceedsCapacity(candidate.Loadout, candidate.Stash, LocalProfileSnapshot.MaxLoadoutSlots))
            return StashOperationResult.InventoryFull;
        if (!TryMerge(candidate.Loadout, candidate.Stash, LocalProfileSnapshot.MaxLoadoutSlots)) return StashOperationResult.InvalidInventory;
        candidate.Stash.Clear();
        next = candidate;
        return StashOperationResult.Success;
    }

    private StashOperationResult PlanTransferAllToStash(out LocalProfileSnapshot next)
    {
        next = null;
        StashOperationResult gate = BeginTownMutation(out LocalProfileSnapshot current);
        if (gate != StashOperationResult.Success) return gate;
        if (current.Loadout.Count == 0) return StashOperationResult.Success;
        LocalProfileSnapshot candidate = current.Clone();
        if (!CanAdmitStashItems(current.Stash, candidate.Loadout)) return StashOperationResult.InventoryFull;
        if (!TryMerge(candidate.Stash, candidate.Loadout, StashCapacity)) return StashOperationResult.InvalidInventory;
        candidate.Loadout.Clear();
        next = candidate;
        return StashOperationResult.Success;
    }

    // Capacity is admission-only: accepted remote excess may remain and existing IDs may merge.
    private bool CanAdmitStashItems(IReadOnlyList<StashItem> current, IReadOnlyList<StashItem> incoming)
    {
        return !ExceedsCapacity(current, incoming, StashCapacity);
    }

    public StashOperationResult TryImportItems(IReadOnlyList<StashItem> items)
    {
        if (!HasValidItems(items)) return StashOperationResult.InvalidInventory;
        var next = _repository.Snapshot.Clone();
        if (ExceedsCapacity(next.Loadout, items, LocalProfileSnapshot.MaxLoadoutSlots))
            return StashOperationResult.PersistenceFailed;
        if (!TryMerge(next.Loadout, items, LocalProfileSnapshot.MaxLoadoutSlots)) return StashOperationResult.InvalidInventory;
        return Commit(next);
    }

    /// <summary>
    /// Moves one unit from the persistent Inventory into an Equipment slot in one atomic commit.
    /// A replaced unit returns to Inventory after the new unit is removed, so capacity is evaluated
    /// against the final swap state rather than an invalid intermediate state.
    /// </summary>
    public StashOperationResult TryAssignPreparedEquipment(EquipmentSlot slot, LootId lootId)
    {
        if (!EquipmentSlotRules.IsEquipmentSlot(slot) || !lootId.IsValid || _lootCatalog == null)
        {
            return StashOperationResult.InvalidInventory;
        }

        StashOperationResult gate = BeginTownMutation(out LocalProfileSnapshot current);
        if (gate != StashOperationResult.Success)
        {
            return gate;
        }

        if (current.RequiresEquipmentHydration) return StashOperationResult.InvalidInventory;
        if (FindAmount(current.Loadout, lootId) < 1 ||
            !_lootCatalog.TryGet(lootId.Value, out LootDefinition definition) || definition == null)
        {
            return StashOperationResult.InvalidInventory;
        }

        LocalProfileSnapshot next = current.Clone();
        PreparedEquipmentLoadout candidate = next.PreparedEquipment;
        EquipmentSlot displacedSecondSlot = EquipmentSlot.None;
        if (!EquipmentSlotRules.IsCompatible(definition, slot))
        {
            return StashOperationResult.InvalidInventory;
        }

        WeaponSetSlot targetSet = EquipmentSlotRules.GetWeaponSet(slot);
        if (EquipmentSlotRules.IsOffHandSlot(slot) &&
            PreparedEquipmentLoadout.IsOffHandBlocked(candidate, targetSet, _lootCatalog))
        {
            return StashOperationResult.InvalidInventory;
        }

        if (definition.Category == LootCategory.Weapon)
        {
            WeaponDefinition weapon = definition.WeaponDefinition;
            if (weapon.Handedness == WeaponHandedness.TwoHanded)
            {
                displacedSecondSlot = EquipmentSlotRules.GetOffHandSlot(targetSet);
                candidate = candidate.Without(displacedSecondSlot);
            }
        }

        candidate = candidate.With(slot, lootId);

        if (definition.Category == LootCategory.Weapon &&
            !PreparedEquipmentLoadout.TryValidateWeaponRequirements(
                candidate, current.CharacterAttributes, _lootCatalog, out _))
        {
            return StashOperationResult.AttributeRequirementsNotMet;
        }

        if (!PreparedEquipmentLoadout.TryValidate(
                candidate,
                _lootCatalog,
                requireWeapon: false,
                out _))
        {
            return StashOperationResult.InvalidInventory;
        }

        candidate = candidate.With(slot, lootId, current.Loadout[FindIndex(current.Loadout, lootId)].Instance);
        if (!TryRemove(next.Loadout, lootId, 1))
        {
            return StashOperationResult.InvalidInventory;
        }

        LootId previousLootId = next.PreparedEquipment.Get(slot);
        if (!TryReturnEquippedUnit(next.Loadout, previousLootId, next.PreparedEquipment.GetInstance(slot)))
        {
            return StashOperationResult.PersistenceFailed;
        }

        if (displacedSecondSlot != EquipmentSlot.None &&
            !TryReturnEquippedUnit(next.Loadout, next.PreparedEquipment.Get(displacedSecondSlot), next.PreparedEquipment.GetInstance(displacedSecondSlot)))
        {
            return StashOperationResult.PersistenceFailed;
        }

        next.PreparedEquipment = candidate;
        return Commit(next);
    }

    public StashOperationResult EvaluateEquipFromStash(
        EquipmentSlot slot, LootId lootId, out PreparedEquipmentLoadout equipment)
    {
        StashOperationResult result = PlanEquipFromStash(slot, lootId, out LocalProfileSnapshot next);
        equipment = result == StashOperationResult.Success ? next.PreparedEquipment : default;
        return result;
    }

    public StashOperationResult TryEquipFromStash(EquipmentSlot slot, LootId lootId)
    {
        StashOperationResult result = PlanEquipFromStash(slot, lootId, out LocalProfileSnapshot next);
        return result == StashOperationResult.Success ? Commit(next) : result;
    }

    private StashOperationResult PlanEquipFromStash(
        EquipmentSlot slot, LootId lootId, out LocalProfileSnapshot next)
    {
        next = null;
        if (!EquipmentSlotRules.IsEquipmentSlot(slot) || !lootId.IsValid || _lootCatalog == null)
        {
            return StashOperationResult.InvalidInventory;
        }

        StashOperationResult gate = BeginTownMutation(out LocalProfileSnapshot current);
        if (gate != StashOperationResult.Success)
        {
            return gate;
        }

        if (current.RequiresEquipmentHydration) return StashOperationResult.InvalidInventory;
        if (FindAmount(current.Stash, lootId) < 1 ||
            !_lootCatalog.TryGet(lootId.Value, out LootDefinition definition) || definition == null)
        {
            return StashOperationResult.InvalidInventory;
        }

        next = current.Clone();
        PreparedEquipmentLoadout candidate = next.PreparedEquipment;
        EquipmentSlot displacedSecondSlot = EquipmentSlot.None;
        if (!EquipmentSlotRules.IsCompatible(definition, slot))
        {
            return StashOperationResult.InvalidInventory;
        }

        WeaponSetSlot targetSet = EquipmentSlotRules.GetWeaponSet(slot);
        if (EquipmentSlotRules.IsOffHandSlot(slot) &&
            PreparedEquipmentLoadout.IsOffHandBlocked(candidate, targetSet, _lootCatalog))
        {
            return StashOperationResult.InvalidInventory;
        }

        if (definition.Category == LootCategory.Weapon)
        {
            WeaponDefinition weapon = definition.WeaponDefinition;
            if (weapon.Handedness == WeaponHandedness.TwoHanded)
            {
                displacedSecondSlot = EquipmentSlotRules.GetOffHandSlot(targetSet);
                candidate = candidate.Without(displacedSecondSlot);
            }
        }

        candidate = candidate.With(slot, lootId);

        if (definition.Category == LootCategory.Weapon &&
            !PreparedEquipmentLoadout.TryValidateWeaponRequirements(
                candidate, current.CharacterAttributes, _lootCatalog, out _))
        {
            return StashOperationResult.AttributeRequirementsNotMet;
        }

        if (!PreparedEquipmentLoadout.TryValidate(
                candidate,
                _lootCatalog,
                requireWeapon: false,
                out _))
        {
            return StashOperationResult.InvalidInventory;
        }

        candidate = candidate.With(slot, lootId, current.Stash[FindIndex(current.Stash, lootId)].Instance);
        if (!TryRemove(next.Stash, lootId, 1))
        {
            return StashOperationResult.InvalidInventory;
        }

        var displaced = new List<StashItem>();
        LootId previousLootId = next.PreparedEquipment.Get(slot);
        if (previousLootId.IsValid) displaced.Add(new StashItem(previousLootId, 1, -1, next.PreparedEquipment.GetInstance(slot)));
        if (displacedSecondSlot != EquipmentSlot.None)
        {
            LootId second = next.PreparedEquipment.Get(displacedSecondSlot);
            if (second.IsValid) displaced.Add(new StashItem(second, 1, -1, next.PreparedEquipment.GetInstance(displacedSecondSlot)));
        }
        // No intermediate Loadout slot is needed for the Stash unit. Displaced units use
        // the same admission rule as all other receives, including overflow rejection.
        if (ExceedsCapacity(next.Loadout, displaced, LocalProfileSnapshot.MaxLoadoutSlots))
            return StashOperationResult.InventoryFull;
        if (!TryMerge(next.Loadout, displaced, LocalProfileSnapshot.MaxLoadoutSlots))
            return StashOperationResult.PersistenceFailed;

        next.PreparedEquipment = candidate;
        return StashOperationResult.Success;
    }

    private static bool TryReturnEquippedUnit(List<StashItem> inventory, LootId lootId, EquipmentInstance instance = null)
    {
        if (!lootId.IsValid) return true;
        return TryMerge(inventory, new[] { new StashItem(lootId, 1, -1, instance) }, LocalProfileSnapshot.MaxLoadoutSlots);
    }

    /// <summary>Moves one equipped unit back into the persistent Inventory atomically.</summary>
    public StashOperationResult TryClearPreparedEquipment(EquipmentSlot slot)
    {
        if (!EquipmentSlotRules.IsEquipmentSlot(slot))
        {
            return StashOperationResult.InvalidInventory;
        }

        StashOperationResult gate = BeginTownMutation(out LocalProfileSnapshot current);
        if (gate != StashOperationResult.Success)
        {
            return gate;
        }

        if (current.RequiresEquipmentHydration) return StashOperationResult.InvalidInventory;
        LootId previousLootId = current.PreparedEquipment.Get(slot);
        if (!previousLootId.IsValid)
        {
            return StashOperationResult.Success;
        }

        LocalProfileSnapshot next = current.Clone();
        if ((FindIndex(next.Loadout, previousLootId) < 0 &&
             next.Loadout.Count >= LocalProfileSnapshot.MaxLoadoutSlots) ||
            !TryMerge(next.Loadout, new[] { new StashItem(previousLootId, 1, -1, current.PreparedEquipment.GetInstance(slot)) }, LocalProfileSnapshot.MaxLoadoutSlots))
        {
            return StashOperationResult.PersistenceFailed;
        }

        next.PreparedEquipment = next.PreparedEquipment.Without(slot);
        return Commit(next);
    }

    /// <summary>
    /// Validates the equipment already selected by the player without granting or equipping items.
    /// Town Ready and launch use the same read-only gate (GD Doc 04 §13 / Doc 09 §15).
    /// </summary>
    public ExpeditionPreparationResult TryPrepareExpeditionEquipment()
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId || _lootCatalog == null)
                return ExpeditionPreparationResult.ProfileUnavailable;
            // Legacy placeholder gems cannot enter a Raid admission; like every other equipment
            // operation, launch waits for the schema 4 hydration that replaces them.
            if (current.RequiresEquipmentHydration)
                return ExpeditionPreparationResult.ProfileUnavailable;
            if (IsExtractionAwaitingBackend(current))
                return ExpeditionPreparationResult.ExtractionPending;

            PreparedEquipmentLoadout prepared = current.PendingReservation?.PreparedEquipment ?? current.PreparedEquipment;
            if (prepared.HasAnyWeapon && !PreparedEquipmentLoadout.TryValidate(
                    prepared, _lootCatalog, requireWeapon: false, out _))
                return ExpeditionPreparationResult.InvalidPreparedWeapon;
            if (!PreparedEquipmentLoadout.TryValidateWeaponRequirements(
                    prepared, current.CharacterAttributes, _lootCatalog, out _))
                return ExpeditionPreparationResult.AttributeRequirementsNotMet;
            return PreparedEquipmentLoadout.HasUsableWeapon(prepared, _lootCatalog)
                ? ExpeditionPreparationResult.Success
                : ExpeditionPreparationResult.PreparedWeaponRequired;
        }
    }

    /// <summary>
    /// FIX-25: an unconfirmed extraction owns the optimistic Loadout, which cannot enter another raid until the
    /// backend settles it. An offline development profile has no backend that could ever settle it.
    /// </summary>
    private bool IsExtractionAwaitingBackend(LocalProfileSnapshot snapshot) =>
        snapshot.PendingExtractionCommit != null && !DevelopmentProfileIdentity.IsDevelopmentProfile(_profileId);

    public StashOperationResult TryCreateLoadoutReservation(
        string reservationId,
        out PendingLoadoutReservation reservation)
    {
        reservation = null;
        if (string.IsNullOrWhiteSpace(reservationId) || !IsAvailable)
        {
            Debug.LogError($"[LocalProfileStore] TryCreateLoadoutReservation failed. string.IsNullOrWhiteSpace(reservationId)={string.IsNullOrWhiteSpace(reservationId)}, !IsAvailable={!IsAvailable}");
            return StashOperationResult.InvalidInventory;
        }
        
        var current = _repository.Snapshot;
        if (current.RequiresEquipmentHydration) return StashOperationResult.InvalidInventory;
        if (IsExtractionAwaitingBackend(current)) return StashOperationResult.ReservationPending;
        if (current.PendingReservation != null)
        {
            if (!string.Equals(current.PendingReservation.ReservationId, reservationId, StringComparison.Ordinal))
            {
                Debug.LogError($"[LocalProfileStore] TryCreateLoadoutReservation failed. Pending reservation ID mismatch. Existing: {current.PendingReservation.ReservationId}, Requested: {reservationId}");
                return StashOperationResult.InvalidInventory;
            }

            if (!PreparedEquipmentLoadout.TryValidateWeaponRequirements(
                    current.PendingReservation.PreparedEquipment,
                    current.CharacterAttributes,
                    _lootCatalog,
                    out string validationError1))
            {
                Debug.LogError($"[LocalProfileStore] TryCreateLoadoutReservation failed. Attribute requirements not met: {validationError1}");
                return StashOperationResult.AttributeRequirementsNotMet;
            }

            reservation = current.PendingReservation.Clone();
            return StashOperationResult.Success;
        }

        if (!HasValidSlots(current.Loadout)) return StashOperationResult.InvalidInventory;
        // Backend data may leave the Loadout over capacity; the excess must be moved
        // to the Stash before it can enter a raid, whose inventory is capped.
        if (current.Loadout.Count > LocalProfileSnapshot.MaxLoadoutSlots)
        {
            return StashOperationResult.InventoryFull;
        }

        int totalPhysicalSlots = CalculatePhysicalSlots(current.Loadout, _lootCatalog);
        if (totalPhysicalSlots > LocalProfileSnapshot.MaxLoadoutSlots)
        {
            Debug.LogError($"[LocalProfileStore] TryCreateLoadoutReservation failed. Physical slots required ({totalPhysicalSlots}) exceeds MaxLoadoutSlots ({LocalProfileSnapshot.MaxLoadoutSlots}).");
            return StashOperationResult.InventoryFull;
        }

        if (!PreparedEquipmentLoadout.TryValidate(
                current.PreparedEquipment,
                _lootCatalog,
                requireWeapon: true,
                out string validationError2))
        {
            Debug.LogError($"[LocalProfileStore] TryCreateLoadoutReservation failed. Validation failed: {validationError2}");
            return StashOperationResult.InvalidInventory;
        }

        if (!PreparedEquipmentLoadout.TryValidateWeaponRequirements(
                current.PreparedEquipment,
                current.CharacterAttributes,
                _lootCatalog,
                out string validationError3))
        {
            Debug.LogError($"[LocalProfileStore] TryCreateLoadoutReservation failed. Attribute requirements not met: {validationError3}");
            return StashOperationResult.AttributeRequirementsNotMet;
        }

        var next = current.Clone();
        next.PendingReservation = new PendingLoadoutReservation(
            reservationId,
            next.Loadout,
            next.PreparedEquipment);
        next.Loadout.Clear();
        next.PreparedEquipment = default;
        StashOperationResult result = Commit(next);
        if (result == StashOperationResult.Success)
        {
            reservation = _repository.Snapshot.PendingReservation.Clone();
        }
        return result;
    }

    public StashOperationResult TryConfirmLoadoutReservation(string reservationId)
    {
        var current = _repository.Snapshot;
        if (current.PendingReservation == null || !string.Equals(current.PendingReservation.ReservationId, reservationId, StringComparison.Ordinal))
            return StashOperationResult.InvalidInventory;
        var next = current.Clone();
        next.PendingReservation = null;
        return Commit(next);
    }

    /// <summary>
    /// Confirms the reservation for raid admission: its items leave the profile in the same
    /// write that durably marks it as awaiting backend admission, so a crash or a failed
    /// admission can never turn it back into a rollback candidate.
    /// </summary>
    public StashOperationResult TryAdmitLoadoutReservation(string reservationId)
    {
        var current = _repository.Snapshot;
        if (current?.PendingReservation == null || !string.Equals(current.PendingReservation.ReservationId, reservationId, StringComparison.Ordinal))
            return StashOperationResult.InvalidInventory;
        var next = current.Clone();
        next.PendingReservation = null;
        next.AdmissionPendingReservationId = reservationId;
        return Commit(next);
    }

    /// <summary>Clears the admission mark once the backend has proven that reservation admitted or gone.</summary>
    public StashOperationResult TryClearReservationAdmission(string reservationId)
    {
        var current = _repository.Snapshot;
        if (current == null || string.IsNullOrEmpty(reservationId) ||
            !string.Equals(current.AdmissionPendingReservationId, reservationId, StringComparison.Ordinal))
            return StashOperationResult.InvalidInventory;
        var next = current.Clone();
        next.AdmissionPendingReservationId = null;
        return Commit(next);
    }

    public StashOperationResult TryRollbackLoadoutReservation(string reservationId)
    {
        var current = _repository.Snapshot;
        if (current.PendingReservation == null || !string.Equals(current.PendingReservation.ReservationId, reservationId, StringComparison.Ordinal))
            return StashOperationResult.InvalidInventory;
        if (string.Equals(current.AdmissionPendingReservationId, reservationId, StringComparison.Ordinal))
            return StashOperationResult.ReservationAdmitted;
        var next = current.Clone();
        RestoreSlots(next.Loadout, next.PendingReservation.Items);
        PreparedEquipmentLoadout restoredWeapons = next.PendingReservation.PreparedEquipment;
        if (!PreparedEquipmentLoadout.TryValidate(
                restoredWeapons,
                _lootCatalog,
                requireWeapon: true,
                out _))
        {
            return StashOperationResult.PersistenceFailed;
        }
        if (!PreparedEquipmentLoadout.TryValidateWeaponRequirements(
                restoredWeapons,
                current.CharacterAttributes,
                _lootCatalog,
                out _))
        {
            return StashOperationResult.AttributeRequirementsNotMet;
        }
        next.PreparedEquipment = restoredWeapons;
        next.PendingReservation = null;
        return Commit(next);
    }

    /// <summary>
    /// Returns an admitted (already confirmed) reservation to Loadout and Equipment after the backend
    /// refunded it before the raid effectively started (FIX-95). Admission left the player owning nothing
    /// in Town, so an active reservation or any owned Loadout/Equipment means the refund was already
    /// applied or ownership changed since: it is rejected without writing, so a repeat cannot duplicate.
    /// </summary>
    public StashOperationResult TryRestoreRefundedReservation(PendingLoadoutReservation reservation)
    {
        if (reservation == null || string.IsNullOrWhiteSpace(reservation.ReservationId) || !IsAvailable)
            return StashOperationResult.InvalidInventory;

        var current = _repository.Snapshot;
        if (current.PendingReservation != null || current.Loadout.Count != 0 || current.PreparedEquipment.HasAnyEquipment)
            return StashOperationResult.InvalidInventory;

        var next = current.Clone();
        RestoreSlots(next.Loadout, reservation.Items);
        PreparedEquipmentLoadout restored = reservation.PreparedEquipment;
        if (!PreparedEquipmentLoadout.TryValidate(restored, _lootCatalog, requireWeapon: true, out _))
            return StashOperationResult.PersistenceFailed;
        if (!PreparedEquipmentLoadout.TryValidateWeaponRequirements(
                restored, current.CharacterAttributes, _lootCatalog, out _))
            return StashOperationResult.AttributeRequirementsNotMet;
        next.PreparedEquipment = restored;
        return Commit(next);
    }

    /// <summary>
    /// Commits the exact authoritative raid inventory into the persistent Loadout.
    ///
    /// A valid raid admission consumes the pending reservation and leaves the
    /// persistent Loadout empty. A new receipt therefore fails atomically when
    /// that invariant is not true; extracted items are never redirected to Stash.
    /// </summary>
    public StashOperationResult TryCommitExtraction(
        ExtractionReceipt receipt, 
        IReadOnlyList<StashItem> items,
        PreparedEquipmentLoadout preparedEquipment,
        long consolidatedExperience,
        int resultingLevel,
        long resultingExperience,
        DungeonPressurePhase? extractionPressurePhase = null)
    {
        if (!receipt.IsValid || receipt.ProfileId != _profileId || !HasValidItems(items, allowEmpty: true, allowDuplicates: true))
            return StashOperationResult.InvalidInventory;

        List<StashItem> foldedItems;
        LocalProfileSnapshot current = _repository.Snapshot;
        if (current.InventorySchemaVersion >= ApplicationStashServiceBootstrapper.TraceabilitySchemaVersion)
        {
            foldedItems = new List<StashItem>(items.Count);
            var normalizedV8 = new List<StashItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.IsUniqueInstance)
                {
                    normalizedV8.Add(item.AtSlot(-1));
                }
                else if (item.HasTraceabilityLots)
                {
                    var sealedLots = new LootTraceabilityLot[item.TraceabilityLots.Count];
                    for (int k = 0; k < sealedLots.Length; k++)
                    {
                        var lot = item.TraceabilityLots[k];
                        sealedLots[k] = new LootTraceabilityLot(lot.Amount, lot.Traceability.MarkFirstExtraction(receipt.RaidId, _profileId.Value));
                    }
                    normalizedV8.Add(new StashItem(item.LootId, item.Amount, -1, traceabilityLots: LootTraceabilityLotRules.Coalesce(sealedLots)));
                }
                else
                {
                    bool dungeon = ItemProvenance.IsDungeon(item.Origin);
                    string expId = dungeon ? (string.IsNullOrEmpty(item.ExpeditionId) ? receipt.RaidId : item.ExpeditionId) : string.Empty;
                    var trace = (dungeon ? LootTraceability.CreateDungeon(expId, _profileId.Value) : LootTraceability.CreateTown(_profileId.Value))
                        .MarkFirstExtraction(receipt.RaidId, _profileId.Value);
                    normalizedV8.Add(new StashItem(item.LootId, item.Amount, -1, traceabilityLots: new[] { new LootTraceabilityLot(item.Amount, trace) }));
                }
            }
            if (!ProfileInventoryRules.TryMerge(foldedItems, normalizedV8, LocalProfileSnapshot.MaxLoadoutSlots))
                return StashOperationResult.PersistenceFailed;
        }
        else
        {
            // Provenance is normalized once, here (FIX-104): only an exact Dungeon origin stays Dungeon, an empty or unknown origin is
            // Town, and a provenance split that has no free slot folds toward the less eligible side instead of rejecting the receipt.
            var expeditionItems = new List<StashItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                bool dungeon = ItemProvenance.IsDungeon(item.Origin) && !item.IsUniqueInstance;
                string expId = dungeon ? (string.IsNullOrEmpty(item.ExpeditionId) ? receipt.RaidId : item.ExpeditionId) : string.Empty;
                string origin = dungeon ? ItemProvenance.DungeonToken : (item.IsUniqueInstance ? string.Empty : ItemProvenance.TownToken);
                expeditionItems.Add(new StashItem(item.LootId, item.Amount, item.Slot, item.Instance, expId, origin, item.GemInstance));
            }

            if (!ProfileInventoryRules.TryFoldProvenanceSplits(expeditionItems, LocalProfileSnapshot.MaxLoadoutSlots, out foldedItems, receipt.RaidId,
                    id => _lootCatalog != null && _lootCatalog.TryGet(id.Value, out LootDefinition definition) && definition.GemDefinition != null))
                return StashOperationResult.PersistenceFailed;
        }

        foreach (ExtractionReceipt applied in current.AppliedExtractionReceipts)
            if (applied.Equals(receipt)) return StashOperationResult.AlreadySecured;

        if (current.Loadout.Count != 0)
            return StashOperationResult.PersistenceFailed;

        LocalProfileSnapshot next = current.Clone();

        if (_missionCatalog != null && items != null)
        {
            SynchronizeWeeklyRotation(next, _missionCatalog);
            DateTimeOffset utcNow = _missionClock.UtcNow;
            WeeklyRotationWindow weeklyWindow = WeeklyMissionRotationEngine.ComputeWindow(utcNow, GetWeeklyRotationConfig());
            for (int i = 0; i < next.ActiveMissions.Count; i++)
            {
                var instance = next.ActiveMissions[i];
                if (instance.State != MissionState.Activa) continue;
                if (!_missionCatalog.TryGet(instance.MissionId.Value, out var definition)) continue;
                if (definition.Type == MissionType.Semanal &&
                    (!string.Equals(instance.CycleWindowId, weeklyWindow.WindowId, StringComparison.Ordinal) ||
                     utcNow >= weeklyWindow.NextResetUtc))
                {
                    continue;
                }

                var extractionEvent = new MissionContributionEvent(
                    ObjectiveFamily.Extraccion,
                    1,
                    _profileId,
                    null,
                    receipt.RaidId,
                    pressurePhase: extractionPressurePhase);
                MissionProgressEngine.TryApplyProgress(instance, definition, extractionEvent);

                for (int j = 0; j < items.Count; j++)
                {
                    var item = items[j];
                    if (!item.IsValid || item.IsUniqueInstance) continue;
                    int acquiredInRaidAmount = 0;
                    if (item.HasTraceabilityLots)
                    {
                        var lots = item.TraceabilityLots;
                        for (int k = 0; k < lots.Count; k++)
                        {
                            LootTraceability t = lots[k].Traceability;
                            if (string.Equals(t.Origin, ItemProvenance.WireDungeon, StringComparison.Ordinal) &&
                                (string.IsNullOrEmpty(t.AcquisitionRunId) || string.Equals(t.AcquisitionRunId, receipt.RaidId, StringComparison.Ordinal)))
                            {
                                acquiredInRaidAmount += lots[k].Amount;
                            }
                        }
                    }
                    else if (ItemProvenance.IsDungeon(item.Origin) &&
                             (string.IsNullOrEmpty(item.ExpeditionId) || string.Equals(item.ExpeditionId, receipt.RaidId, StringComparison.Ordinal)))
                    {
                        acquiredInRaidAmount = item.Amount;
                    }
                    if (acquiredInRaidAmount <= 0) continue;

                    var itemEvent = new MissionContributionEvent(
                        ObjectiveFamily.ExtraccionDeObjetos,
                        acquiredInRaidAmount,
                        _profileId,
                        item.LootId.Value,
                        receipt.RaidId);
                    MissionProgressEngine.TryApplyProgress(instance, definition, itemEvent);
                }
            }
        }

        if (current.InventorySchemaVersion >= ApplicationStashServiceBootstrapper.TraceabilitySchemaVersion)
        {
            next.Loadout.AddRange(foldedItems);
        }
        else
        {
            for (int i = 0; i < foldedItems.Count; i++)
            {
                next.Loadout.Add(foldedItems[i].AtSlot(i));
            }
        }
        SynchronizeActiveResourceMissions(next);
        next.AppliedExtractionReceipts.Add(receipt);
        while (next.AppliedExtractionReceipts.Count > LocalProfileSnapshot.MaxAppliedExtractionReceipts)
            next.AppliedExtractionReceipts.RemoveAt(0);

        int effectiveProgressionSequence = receipt.ResultSequence > current.LastAppliedProgressionResultSequence
            ? receipt.ResultSequence
            : current.LastAppliedProgressionResultSequence + 1;

        next.Level = resultingLevel;
        next.CurrentExperience = resultingExperience;
        next.LastAppliedProgressionResultSequence = effectiveProgressionSequence;

        var progressionReceipt = new ProgressionReceipt(
            receipt.RaidId,
            _profileId,
            effectiveProgressionSequence,
            resultingExperience,
            resultingLevel);

        next.LastProgressionReceipt = progressionReceipt;
        next.AppliedProgressionReceipts.Add(progressionReceipt);
        while (next.AppliedProgressionReceipts.Count > LocalProfileSnapshot.MaxAppliedProgressionReceipts)
            next.AppliedProgressionReceipts.RemoveAt(0);

        // The retry payload below keeps the exact raid result; the backend settles the same rule.
        PreparedEquipmentLoadout settledEquipment = preparedEquipment;
        TrainingWeaponReturnRule.TryApply(next.Loadout, next.Stash, ref settledEquipment, _lootCatalog);
        next.PreparedEquipment = settledEquipment;

        next.PendingExtractionCommit = new PendingExtractionCommit(
            receipt,
            items,
            preparedEquipment,
            consolidatedExperience,
            resultingLevel);

        var progression = new ExperienceApplicationResult(current.Level, current.CurrentExperience,
            next.Level, next.CurrentExperience, Math.Max(0, next.Level - current.Level));
        StashOperationResult commitResult = Commit(next, progression);
        if (commitResult == StashOperationResult.Success)
        {
            var syncExtractionEvent = new MissionContributionEvent(
                ObjectiveFamily.Extraccion,
                1,
                _profileId,
                string.Empty,
                receipt.RaidId,
                false,
                $"extraction:{receipt.RaidId}");
            TownMissionProgressReporter.TrySyncContributionRemote(syncExtractionEvent, this);
        }
        return commitResult;
    }

    /// <summary>
    /// Commits the authoritative progression from a definitive defeat into the local profile.
    /// Defeat retains 20% of provisional experience and clears the raid reservation as a loss.
    /// </summary>
    public StashOperationResult TryCommitDefeatProgression(
        ProgressionReceipt receipt,
        int resultingLevel,
        long resultingExperience,
        string reservationId = null)
    {
        if (!receipt.IsValid || receipt.ProfileId != _profileId)
            return StashOperationResult.InvalidInventory;

        LocalProfileSnapshot current = _repository.Snapshot;
        if (current == null)
            return StashOperationResult.PersistenceFailed;

        // Idempotency: exact receipt already applied
        if (current.LastProgressionReceipt.HasValue &&
            current.LastProgressionReceipt.Value.Equals(receipt))
        {
            return StashOperationResult.Success;
        }

        foreach (ProgressionReceipt applied in current.AppliedProgressionReceipts)
        {
            if (applied.Equals(receipt))
                return StashOperationResult.Success;
        }

        // If this raid was already applied with a different sequence:
        foreach (ProgressionReceipt applied in current.AppliedProgressionReceipts)
        {
            if (string.Equals(applied.RaidId, receipt.RaidId, StringComparison.Ordinal))
                return StashOperationResult.InvalidInventory;
        }

        // Never overwrite a durable, unacknowledged participation with another one.
        if (current.PendingDefeatCommit != null) return StashOperationResult.ReservationPending;

        LocalProfileSnapshot next = current.Clone();

        int effectiveProgressionSequence = receipt.ResultSequence > current.LastAppliedProgressionResultSequence
            ? receipt.ResultSequence
            : current.LastAppliedProgressionResultSequence + 1;

        next.Level = resultingLevel;
        next.CurrentExperience = resultingExperience;
        next.LastAppliedProgressionResultSequence = effectiveProgressionSequence;

        var committedReceipt = new ProgressionReceipt(
            receipt.RaidId,
            _profileId,
            effectiveProgressionSequence,
            receipt.ConsolidatedExperience,
            resultingLevel);

        next.LastProgressionReceipt = committedReceipt;
        next.AppliedProgressionReceipts.Add(committedReceipt);
        while (next.AppliedProgressionReceipts.Count > LocalProfileSnapshot.MaxAppliedProgressionReceipts)
        {
            next.AppliedProgressionReceipts.RemoveAt(0);
        }

        // Progression, loss and the retry receipt are accepted in one local write.
        next.PendingDefeatCommit = new PendingDefeatCommit(receipt,
            string.IsNullOrEmpty(reservationId) ? current.PendingReservation?.ReservationId : reservationId);
        next.PendingReservation = null;

        var progression = new ExperienceApplicationResult(
            current.Level,
            current.CurrentExperience,
            next.Level,
            next.CurrentExperience,
            Math.Max(0, next.Level - current.Level));

        return Commit(next, progression);
    }
    /// <summary>Retires an exact uncreditable defeat receipt; ordinary hydration owns backend progression.</summary>
    public StashOperationResult TryRetireDefeatCommit(ProgressionReceipt receipt)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null) return StashOperationResult.PersistenceFailed;
            if (current.PendingDefeatCommit == null || !current.PendingDefeatCommit.Receipt.Equals(receipt))
                return StashOperationResult.InvalidInventory;
            return Commit(CreateRetiredDefeatSnapshot(current));
        }
    }

    private static LocalProfileSnapshot CreateRetiredDefeatSnapshot(LocalProfileSnapshot current)
    {
        LocalProfileSnapshot next = current.Clone();
        next.PendingDefeatCommit = null;
        if (!string.IsNullOrEmpty(current.PendingDefeatCommit.ReservationId) &&
            next.PendingReservation?.ReservationId == current.PendingDefeatCommit.ReservationId)
            next.PendingReservation = null;
        return next;
    }

    /// <summary>Completes an exact successful defeat response with authoritative progression.</summary>
    public StashOperationResult TryCompleteDefeatCommit(
        ProgressionReceipt receipt, Grimhold.Backend.CommitDefeatUnifiedResult result)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null) return StashOperationResult.PersistenceFailed;
            if (current.PendingDefeatCommit == null ||
                !current.PendingDefeatCommit.Receipt.Equals(receipt) ||
                result.revision < current.RemoteRevision ||
                !CharacterProgressionRules.IsValidState(ProgressionBalanceDefaults.InitialExperienceCurve,
                    result.level, result.experience))
                return StashOperationResult.HydrationFailed;

            LocalProfileSnapshot next = CreateRetiredDefeatSnapshot(current);
            var progression = new Grimhold.Backend.ProgressionData
            {
                level = result.level, experience = result.experience,
                characterAttributes = result.characterAttributes,
                lastAppliedProgressionResultSequence = receipt.ResultSequence,
                revision = result.revision
            };
            if (!ApplicationStashServiceBootstrapper.HydrateSnapshot(
                    _profileId, next, null, progression, _lootCatalog, _abilityCatalog))
                return StashOperationResult.HydrationFailed;
            // Unlike ordinary metadata hydration, this endpoint confirms the exact raid receipt.
            // Retain that identity so a late live callback remains an idempotent local no-op.
            next.LastProgressionReceipt = receipt;
            next.AppliedProgressionReceipts.Clear();
            next.AppliedProgressionReceipts.Add(receipt);
            return Commit(next);
        }
    }

    /// <summary>Accepts backend-issued extraction instances and retires the retry payload in one write.</summary>
    public StashOperationResult TryCompleteExtractionCommit(
        ExtractionReceipt receipt,
        int acknowledgedRevision,
        Grimhold.Backend.InventoryData inventory,
        Grimhold.Backend.ProgressionData progression)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null || current.ProfileId != _profileId)
                return StashOperationResult.PersistenceFailed;
            if (!receipt.IsValid || receipt.ProfileId != _profileId ||
                current.PendingExtractionCommit == null ||
                !current.PendingExtractionCommit.Receipt.Equals(receipt) ||
                inventory.revision != progression.revision ||
                inventory.revision < acknowledgedRevision || inventory.revision < current.RemoteRevision ||
                inventory.lastAppliedExtractionReceipt.raidId != receipt.RaidId ||
                inventory.lastAppliedExtractionReceipt.resultSequence != receipt.ResultSequence ||
                // The backend credits a result and drops its reservation in one write, so a reservation of the same
                // raid is a stale read, while any other is newer than this extraction and is hydrated intact.
                (!string.IsNullOrEmpty(inventory.pendingReservation.reservationId) &&
                 inventory.pendingReservation.raidId == receipt.RaidId) ||
                inventory.loadout == null || inventory.stash == null)
                return StashOperationResult.HydrationFailed;

            LocalProfileSnapshot next = current.Clone();
            // Ordinary reconciliation intentionally retains unsent extraction ownership. Only this
            // receipt-bound acknowledgement can replace it with durable backend instances.
            next.PendingExtractionCommit = null;
            if (!ApplicationStashServiceBootstrapper.HydrateSnapshot(
                    _profileId, next, inventory, progression, _lootCatalog, _abilityCatalog))
                return StashOperationResult.HydrationFailed;
            return Commit(next);
        }
    }

    /// <summary>
    /// Retires the exact uncreditable pending extraction in one write; it is not a credit. Ordinary
    /// reconciliation then replaces the optimistic local loot, equipment and progression with the backend's.
    /// The optimistic equipment has no backend instance, which a retired record no longer excuses, so the
    /// same write marks the snapshot as awaiting equipment hydration until that reconciliation completes.
    /// </summary>
    public StashOperationResult TryRetireExtractionCommit(ExtractionReceipt receipt)
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (!IsAvailable || current == null) return StashOperationResult.PersistenceFailed;
            if (current.PendingExtractionCommit == null || !current.PendingExtractionCommit.Receipt.Equals(receipt))
                return StashOperationResult.InvalidInventory;
            LocalProfileSnapshot next = current.Clone();
            next.PendingExtractionCommit = null;
            next.RequiresEquipmentHydration = true;
            return Commit(next);
        }
    }

    public StashOperationResult ClearPendingExtractionCommit()
    {
        lock (_sync)
        {
            LocalProfileSnapshot current = _repository.Snapshot;
            if (current == null) return StashOperationResult.PersistenceFailed;
            if (current.PendingExtractionCommit == null) return StashOperationResult.Success;
            LocalProfileSnapshot next = current.Clone();
            next.PendingExtractionCommit = null;
            StashOperationResult result = Commit(next);
            if (result != StashOperationResult.Success)
                Debug.LogError($"[LocalProfileStore] ClearPendingExtractionCommit failed: {result}. Pending extraction retained.");
            return result;
        }
    }

    public StashOperationResult TrySyncProgression(int level, long experience, Grimhold.Backend.CharacterAttributesData attributes)
    {
        LocalProfileSnapshot current = _repository.Snapshot;
        if (current == null) return StashOperationResult.InvalidInventory;

        LocalProfileSnapshot next = current.Clone();
        next.Level = level;
        next.CurrentExperience = experience;

        if (CharacterAttributeState.TryCreate(
                attributes.vitality, attributes.resistance, attributes.strength,
                attributes.dexterity, attributes.intelligence, attributes.luck,
                attributes.availablePoints,
                out var state))
        {
            if (!TryRevalidatePreparedAbilities(
                    current,
                    state,
                    out PreparedAbilityLoadout revalidatedAbilities,
                    out string abilityError))
            {
                Debug.LogError($"[LocalProfileStore] Progression sync found invalid prepared abilities: {abilityError}");
                return StashOperationResult.InvalidInventory;
            }

            next.CharacterAttributes = state;
            next.PreparedAbilities = revalidatedAbilities;
        }

        return Commit(next);
    }

    private bool TryRevalidatePreparedAbilities(
        LocalProfileSnapshot snapshot,
        in CharacterAttributeState attributes,
        out PreparedAbilityLoadout revalidated,
        out string error) =>
        PreparedAbilityLoadout.TryRevalidateAfterAttributeChange(
            snapshot.PreparedAbilities,
            snapshot.UnlockedAbilities,
            attributes,
            _abilityCatalog,
            out revalidated,
            out error);

    private static int CountFreeSlots(IReadOnlyList<StashItem> items, int capacity)
    {
        if (capacity <= 0) return 0;
        if (items == null) return capacity;
        if (items.Count >= capacity) return 0;
        var occupied = new HashSet<int>();
        for (int i = 0; i < items.Count; i++)
        {
            int slot = items[i].Slot;
            if (slot >= 0 && slot < capacity) occupied.Add(slot);
        }
        return Math.Max(0, Math.Min(capacity - items.Count, capacity - occupied.Count));
    }
    private StashOperationResult Commit(
        LocalProfileSnapshot next,
        ExperienceApplicationResult? progression = null,
        bool synchronizeResourceMissions = true)
    {
        lock (_sync)
        {
            if (synchronizeResourceMissions)
            {
                SynchronizeActiveResourceMissions(next);
            }
            string error = null;
            bool saved = IsAvailable && _repository.TrySave(next, out error);
            if (!saved)
            {
                Debug.LogError(
                    $"[LocalProfileStore] Commit failed. Available={IsAvailable}; " +
                    $"Status={Status}; Error={error ?? _repository.LastError ?? "none"}.");
                return StashOperationResult.PersistenceFailed;
            }
            if (progression.HasValue) ProgressionCommitted?.Invoke(_profileId, progression.Value);
            ProfileCommitted?.Invoke(_profileId);
            return StashOperationResult.Success;
        }
    }

    private static bool HasValidItems(IReadOnlyList<StashItem> items, bool allowEmpty = false, bool allowDuplicates = false)
    {
        if (items == null || (!allowEmpty && items.Count == 0)) return false;
        var seen = new HashSet<LootId>();
        foreach (StashItem item in items)
            if (!item.IsValid || (!allowDuplicates && !seen.Add(item.LootId))) return false;
        return true;
    }

    private static int CalculatePhysicalSlots(
        IReadOnlyList<StashItem> loadout,
        LootDefinitionCatalog catalog)
    {
        if (catalog == null)
        {
            return loadout != null ? loadout.Count : 0;
        }

        // Prepared Equipment has separate capacity; only the backpack is materialized here.
        // Backpack Equipment never stacks, even when several units share a template.
        var counts = new Dictionary<LootId, long>();
        long totalSlots = 0;
        if (loadout != null)
        {
            for (int i = 0; i < loadout.Count; i++)
            {
                StashItem item = loadout[i];
                if (!item.LootId.IsValid || item.Amount <= 0) continue;
                if (catalog.TryGet(item.LootId.Value, out LootDefinition definition) &&
                    EquipmentInstance.IsEquipment(definition))
                {
                    totalSlots += item.Amount;
                }
                else
                {
                    counts[item.LootId] = counts.TryGetValue(item.LootId, out long existing)
                        ? existing + item.Amount
                        : item.Amount;
                }
            }
        }

        foreach (KeyValuePair<LootId, long> pair in counts)
        {
            if (catalog.TryGet(pair.Key.Value, out LootDefinition def) && def != null && def.StackMax > 0)
            {
                totalSlots += (pair.Value + def.StackMax - 1) / def.StackMax;
            }
            else
            {
                totalSlots += pair.Value;
            }
        }

        return totalSlots > int.MaxValue ? int.MaxValue : (int)totalSlots;
    }



}

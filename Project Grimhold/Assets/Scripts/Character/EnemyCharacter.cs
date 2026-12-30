using System;
using System.Collections.Generic;
using UnityEngine;
using Fusion;
using Spawning;

/// <summary>
/// Owns the authoritative enemy death transition.
/// Living enemies carry only lightweight loot metadata and spawn a static
/// <see cref="NetworkLootContainer"/> corpse object on authoritative death.
/// </summary>
[DisallowMultipleComponent]
public class EnemyCharacter : CharacterBase, IAbilityEnemyTarget
{
    [Networked]
    public EnemyPopulationOrigin PopulationOrigin { get; set; }

    /// <summary>
    /// Threat cost of the spawn candidate this enemy was spawned as (TASK-375). Set before spawn, restored by the state copy
    /// on Host Migration; the population tracker discounts exactly this value. 0 means the enemy was not spawned through
    /// the candidate path.
    /// </summary>
    [Networked]
    public int ThreatCost { get; set; }

    /// <summary>Owning Encounter (EncounterId value), 0 when the enemy belongs to none. Set before spawn, stable across Host Migration.</summary>
    [Networked]
    public int EncounterIdValue { get; set; }

    /// <summary>
    /// Identity of this enemy inside its Encounter cycle (unique per cycle, 0 = none). Never derive it from
    /// <c>Object.Id</c>: NetworkIds change on Host Migration.
    /// </summary>
    [Networked]
    public uint EncounterMemberKey { get; set; }

    [Networked]
    public ulong EnemyLootSeed { get; set; }

    [Networked]
    public int EnemyAdditionalLootChanceBasisPoints { get; set; }

    [Networked]
    public NetworkBool EnemyLootDisabled { get; set; }

    [Networked]
    public NetworkId CorpseLootContainerId { get; set; }

    [Header("Creature Classification")]
    [SerializeField]
    private CreatureTier _creatureTier = CreatureTier.Ordinary;

    public CreatureTier CreatureTier
    {
        get => _creatureTier;
        set => _creatureTier = value;
    }

    [Header("Specter Integration")]
    [SerializeField]
    private ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController _specterController;

    public ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController SpecterController => _specterController;

    [Header("Death Dependencies")]
    [SerializeField]
    private EnemyMovementAIController _movementController;

    [SerializeField]
    private EnemyCombatAIController _combatController;

    [SerializeField]
    private NetworkPrefabRef _corpseLootContainerPrefab;

    [SerializeField]
    private EnemyFSM _fsm;

    [Tooltip("Knockback Resistance (RE)")]
    [SerializeField, Min(0f)] private float _knockbackResistance;

    [Header("Control Immunities (GD-28)")]
    [SerializeField] private bool _isKnockbackImmune;
    [SerializeField] private bool _isStunImmune;

    public override bool IsKnockbackImmune => _isKnockbackImmune;
    public bool IsStunImmune => _isStunImmune;
    public override bool IsKnockbackEligible => base.IsKnockbackEligible && !_isKnockbackImmune;

    [Header("Elemental Affinity (Doc 25 section 10)")]
    [Tooltip("PvE affinity against each imbuing element: Vulnerable x2, Normal x1, Resistant x0.5, Immune x0. Every element is Normal until Game Design assigns values (GD-28, FIX-162).")]
    [SerializeField] private ElementalAffinityProfile _elementalAffinity;

    private bool _deathDependenciesValid;
    private LootEntry[] _deathLootOverride;
    private IShieldDefenseProvider _shieldDefense;

    public NetworkPrefabRef CorpseLootContainerPrefab => _corpseLootContainerPrefab;

    public bool TryGetSpawnedCorpseLootContainer(out NetworkLootContainer container)
    {
        container = null;
        if (Runner == null || Object == null || !Object.IsValid || !CorpseLootContainerId.IsValid)
        {
            return false;
        }

        if (!Runner.TryFindObject(CorpseLootContainerId, out NetworkObject corpseObject) ||
            corpseObject == null || !corpseObject.IsValid)
        {
            return false;
        }

        container = corpseObject.GetComponent<NetworkLootContainer>();
        return container != null;
    }

    internal bool TrySetDeathLootOverride(IReadOnlyList<LootEntry> entries)
    {
        if (entries == null)
        {
            return false;
        }

        var copy = new LootEntry[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            if (!entries[i].IsValid)
            {
                return false;
            }

            copy[i] = entries[i];
        }

        _deathLootOverride = copy;
        EnemyLootDisabled = copy.Length == 0;
        return true;
    }

    public override bool CanReceiveDamage =>
        IsAlive &&
        (_specterController == null || ProjectGrimhold.Gameplay.Enemies.Specter.SpecterRules.CanReceiveDamage(_specterController.CurrentState));

    /// <summary>Resolves this enemy's configured knockback resistance (RE).</summary>
    protected override float ResolveKnockbackResistance() => _knockbackResistance;

    protected override float CalculateMitigatedDamage(in DamageRequest request)
    {
        if (_specterController != null)
        {
            if (request.HasSecondaryMagicalComponent)
            {
                float secondaryAdjusted =
                    request.SecondaryMagicalAmount * ResolveSecondaryElementalMultiplier(request);
                return ProjectGrimhold.Gameplay.Enemies.Specter.SpecterRules.CalculateHybridMitigatedDamage(
                    _specterController.CurrentState,
                    request.Amount,
                    request.DamageType,
                    secondaryAdjusted);
            }

            return ProjectGrimhold.Gameplay.Enemies.Specter.SpecterRules.CalculateMitigatedDamage(
                _specterController.CurrentState,
                request.Amount,
                request.DamageType);
        }

        if (_shieldDefense != null)
        {
            float primary = _shieldDefense.ApplyShieldMitigation(in request, Mathf.Max(0f, request.Amount), out _);
            if (request.HasSecondaryMagicalComponent)
            {
                float secondary = request.SecondaryMagicalAmount * ResolveSecondaryElementalMultiplier(request);
                secondary = _shieldDefense.ApplySecondaryMagicalMitigation(in request, Mathf.Max(0f, secondary));
                return primary + Mathf.Max(0f, secondary);
            }

            return primary;
        }

        return base.CalculateMitigatedDamage(request);
    }

    /// <summary>
    /// Multiplier for the optional hybrid secondary magical component against this enemy.
    /// </summary>
    protected override float ResolveSecondaryElementalMultiplier(in DamageRequest request) =>
        request.SecondaryElementalElement != ImbueElement.None
            ? _elementalAffinity.GetMultiplier(request.SecondaryElementalElement)
            : 1f;

    /// <summary>
    /// The multiplier of an imbued weapon hit against this enemy: its affinity for the hit's element and no resistance (enemies have
    /// none). It scales the whole hit before <see cref="CalculateMitigatedDamage"/>. The hit keeps its physical or magical type, so
    /// the Specter state rules there still make it immune while incorporeal or fading: an imbued weapon cannot bypass a state
    /// immunity (TASK-348 assumption A4, TASK-367).
    /// </summary>
    protected override float ResolveElementalMultiplier(in DamageRequest request) =>
        _elementalAffinity.GetMultiplier(request.ElementalElement);

    protected override void OnDamageFullyMitigated(in DamageRequest request)
    {
        if (_specterController != null)
        {
            _specterController.OnHitFullyMitigated(request.DamageType, request.Amount);
        }
    }

    protected override void OnDamageApplied(in DamageRequest request, float amount)
    {
        base.OnDamageApplied(request, amount);

        if (_specterController != null)
        {
            bool hasEffectiveMagicalDamage =
                request.DamageType == DamageType.Magical ||
                (request.HasSecondaryMagicalComponent &&
                 ResolveSecondaryElementalMultiplier(request) > 0f &&
                 ProjectGrimhold.Gameplay.Enemies.Specter.SpecterRules.CanReceiveMagicalDamage(_specterController.CurrentState));
            _specterController.OnDamageReceived(
                request.AttackerId,
                amount,
                request.DamageType,
                Health <= 0f,
                hasEffectiveMagicalDamage);
        }
    }

    protected override void Awake()
    {
        base.Awake();
        CacheDeathDependencies();
    }

    public override void Spawned()
    {
        base.Spawned();
        CacheDeathDependencies();
        _deathDependenciesValid = ValidateDeathDependencies();
        if (!_elementalAffinity.TryValidate(out string affinityError))
        {
            Debug.LogError($"{nameof(EnemyCharacter)} '{name}': {affinityError} Undefined affinities read as Normal.", this);
        }

        if (_specterController != null)
        {
            if (_movementController != null) _movementController.enabled = false;
            if (_combatController != null) _combatController.enabled = false;
            if (_fsm != null) _fsm.enabled = false;
        }

        if (HasStateAuthority && IsAlive)
        {
            var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
            if (spawnManager != null)
            {
                spawnManager.PopulationTracker.Register(Object.Id.Raw, PopulationOrigin, ResolveRegisteredThreatCost());
            }
        }
    }

    /// <summary>
    /// The cost this enemy consumes in the population tracker: the one it was spawned with. An enemy spawned outside the
    /// candidate path (no cost set) is reported and falls back to the cost its own configuration resolves to.
    /// </summary>
    private int ResolveRegisteredThreatCost()
    {
        if (ThreatCost > 0)
        {
            return ThreatCost;
        }

        int resolved = EnemySpawnCandidateResolver.ResolveCandidateFromGameObject(this, gameObject).ThreatCost;
        Debug.LogWarning(
            $"{nameof(EnemyCharacter)} '{name}' has no spawn threat cost (spawned outside the enemy candidate path). " +
            $"It registers the cost its configuration resolves to: {resolved}.",
            this);
        return resolved;
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (hasState)
        {
            var spawnManager = runner.GetComponent<NetworkSpawnManager>();
            if (spawnManager != null)
            {
                spawnManager.PopulationTracker.Unregister(Object.Id.Raw);
            }
        }
        base.Despawned(runner, hasState);
    }

    /// <summary>
    /// Stops authoritative enemy simulation and spawns the static corpse loot container
    /// when loot is enabled for this enemy.
    /// </summary>
    protected override void HandleDeath()
    {
        if (!HasStateAuthority)
        {
            return;
        }

        // Any death on State Authority is a valid elimination of its Encounter (TASK-330 L8). It is reported before the
        // dependency guard so that a dependency problem cannot keep the Encounter from resolving.
        NotifyEncounterOfDeath();

        if (!_deathDependenciesValid)
        {
            return;
        }

        if (_specterController != null)
        {
            _specterController.TransitionTo(ProjectGrimhold.Gameplay.Enemies.Specter.SpecterStateType.Muerte);
            SpawnCorpseLootContainerIfNeeded();

            var specterSpawnManager = Runner.GetComponent<NetworkSpawnManager>();
            if (specterSpawnManager != null)
            {
                specterSpawnManager.PopulationTracker.Unregister(Object.Id.Raw);
            }
            return;
        }

        // Authoritatively cancel any pending attack preparation or sequential follow-up before entering Dead.
        _combatController.CancelAttackForDeath();

        // Authoritatively transition the FSM to Dead.
        // The FSM states (specifically EnemyDeadState) will manage disabling
        // movement and combat control authoritatively.
        _fsm.TransitionTo(EnemyStateType.Dead);

        // GD-28 §7 (CA-16, CA-20): aerial creatures stop flying on death; if over an open broken floor
        // or drop edge, drop the corpse onto the validated lower receptor BEFORE spawning its 6-slot loot container.
        if (TryGetComponent(out EntityElevationNetworkController enemyElevation))
        {
            enemyElevation.TryDropCorpseIfOverOpeningAuthoritative(out _, out _, out _, out _);
        }

        SpawnCorpseLootContainerIfNeeded();

        var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        if (spawnManager != null)
        {
            spawnManager.PopulationTracker.Unregister(Object.Id.Raw);
        }
    }

    private void SpawnCorpseLootContainerIfNeeded()
    {
        IEnemyCorpseBonusLootProvider bonusLootProvider = GetComponent<IEnemyCorpseBonusLootProvider>();
        bool hasBonusLoot = bonusLootProvider != null && bonusLootProvider.HasBonusCorpseLoot;
        if (!HasStateAuthority || (EnemyLootDisabled && !hasBonusLoot) || CorpseLootContainerId.IsValid)
        {
            return;
        }

        if (!_corpseLootContainerPrefab.IsValid)
        {
            Debug.LogError(
                $"{nameof(EnemyCharacter)} cannot expose corpse loot because {nameof(_corpseLootContainerPrefab)} is invalid.",
                this);
            return;
        }

        LootContainerRandomContentConfig randomConfig = GetComponent<LootContainerRandomContentConfig>();
        ulong effectiveSeed = EnemyLootSeed != 0
            ? EnemyLootSeed
            : LootContainerSeedRules.Derive(Object.Id.Raw, 0, (int)SpawnGroupType.Enemies, 0);
        int additionalLuckBasisPoints = EnemyAdditionalLootChanceBasisPoints;
        float dropProbabilityMultiplier =
            EnemyReinforcementRewardRules.ResolveLootDropProbabilityMultiplier(PopulationOrigin);
        LootEntry[] exactOverride = _deathLootOverride;
        bool hasElevation = TryGetComponent(out EntityElevationNetworkController enemyElevation);
        byte floorIndex = hasElevation ? enemyElevation.FloorIndex : (byte)0;
        ElevationBand elevationBand = hasElevation ? enemyElevation.CurrentBand : ElevationBand.Base;

        if (exactOverride == null)
        {
            if (EnemyLootDisabled)
            {
                exactOverride = Array.Empty<LootEntry>();
            }
            else
            {
                NetworkPrefabId corpsePrefabId = Runner.Config.PrefabTable.GetId((NetworkObjectGuid)_corpseLootContainerPrefab);
                NetworkObject corpseTemplate = corpsePrefabId.IsValid
                    ? Runner.Config.PrefabTable.Load(corpsePrefabId, true)
                    : null;
                NetworkLootContainer corpseTemplateContainer = corpseTemplate != null
                    ? corpseTemplate.GetComponent<NetworkLootContainer>()
                    : null;
                if (corpseTemplateContainer == null)
                {
                    Debug.LogError(
                        $"{nameof(EnemyCharacter)} cannot spawn corpse loot because {nameof(_corpseLootContainerPrefab)} has no {nameof(NetworkLootContainer)}.",
                        this);
                    return;
                }

                if (!NetworkSpawnManager.TryRollEnemyLootContent(
                        randomConfig,
                        corpseTemplateContainer.LootCatalog,
                        corpseTemplateContainer.OwnLootSlotCapacity,
                        effectiveSeed,
                        additionalLuckBasisPoints,
                        dropProbabilityMultiplier,
                        out IReadOnlyList<LootEntry> preRolledContent,
                        out string preRollError))
                {
                    Debug.LogError(
                        $"{nameof(EnemyCharacter)} failed to roll corpse loot on death: {preRollError}",
                        this);
                    return;
                }

                exactOverride = preRolledContent.Count == 0
                    ? Array.Empty<LootEntry>()
                    : new LootEntry[preRolledContent.Count];
                for (int i = 0; i < preRolledContent.Count; i++)
                {
                    exactOverride[i] = preRolledContent[i];
                }
            }
        }

        bool lootConfigured = false;
        string lootError = null;
        bool useVariantSeed = _deathLootOverride == null;

        NetworkObject spawnedCorpse = Runner.Spawn(
            _corpseLootContainerPrefab,
            transform.position,
            Quaternion.identity,
            inputAuthority: null,
            onBeforeSpawned: (callbackRunner, instance) =>
            {
                if (instance == null)
                {
                    lootError = "Corpse container instance was null in onBeforeSpawned.";
                    return;
                }

                if (hasElevation && instance.TryGetBehaviour(out WorldObjectElevation corpseElevation))
                {
                    corpseElevation.SetElevationAuthoritative(floorIndex, elevationBand);
                }

                if (!instance.TryGetBehaviour(out NetworkLootContainer container))
                {
                    lootError = $"Corpse prefab is missing {nameof(NetworkLootContainer)}.";
                    return;
                }

                lootConfigured = useVariantSeed
                    ? container.TrySetInitialContentOverride(callbackRunner, instance, exactOverride, effectiveSeed)
                    : container.TrySetInitialContentOverride(callbackRunner, instance, exactOverride);
                if (!lootConfigured)
                {
                    lootError = "Corpse container rejected death loot override.";
                }
            });

        if (spawnedCorpse == null)
        {
            Debug.LogError($"{nameof(EnemyCharacter)} failed to spawn corpse loot container.", this);
            return;
        }

        NetworkLootContainer spawnedContainer = spawnedCorpse.GetComponent<NetworkLootContainer>();
        if (!lootConfigured || spawnedContainer == null ||
            !(bool)spawnedContainer.IsInitialized || !(bool)spawnedContainer.IsAvailable)
        {
            Debug.LogError(
                $"{nameof(EnemyCharacter)} despawned invalid corpse loot container '{spawnedCorpse.name}'. {lootError}",
                spawnedCorpse);
            Runner.Despawn(spawnedCorpse);
            return;
        }

        CorpseLootContainerId = spawnedCorpse.Id;
        if (hasBonusLoot)
        {
            bonusLootProvider.TransferBonusLootToCorpseAuthoritative(spawnedContainer, Runner);
        }
    }

    private void NotifyEncounterOfDeath()
    {
        switch (EncounterDeathRouting.Resolve(EncounterIdValue, EncounterMemberKey, out EncounterId encounterId))
        {
            case EncounterDeathRoute.Notify:
                var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
                EncounterRegistry registry = spawnManager != null ? spawnManager.EncounterRegistry : null;
                if (registry == null)
                {
                    Debug.LogError(
                        $"{nameof(EncounterRegistry)} is not available; the death of an enemy of {encounterId} (member {EncounterMemberKey}) cannot resolve it.",
                        this);
                    return;
                }

                registry.NotifyMemberDeath(encounterId, EncounterMemberKey);
                return;
            case EncounterDeathRoute.InvalidMember:
                Debug.LogError(
                    $"Enemy of Encounter#{EncounterIdValue} has no member key; its death cannot be registered.",
                    this);
                return;
        }
    }

    protected virtual void CacheDeathDependencies()
    {
        if (_specterController == null)
        {
            _specterController = GetComponent<ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController>();
        }

        if (_specterController != null)
        {
            return;
        }

        if (_movementController == null)
        {
            _movementController = GetComponent<EnemyMovementAIController>();
        }

        if (_combatController == null)
        {
            _combatController = GetComponent<EnemyCombatAIController>();
        }

        if (_shieldDefense == null)
        {
            _shieldDefense = GetComponent<IShieldDefenseProvider>();
        }

        if (_fsm == null)
        {
            _fsm = GetComponent<EnemyFSM>();
        }
    }

    protected virtual bool ValidateDeathDependencies()
    {
        bool lootReady = EnemyLootDisabled || _corpseLootContainerPrefab.IsValid;
        if (_specterController != null)
        {
            if (lootReady)
            {
                return true;
            }

            Debug.LogError(
                $"{nameof(EnemyCharacter)} requires a valid corpse loot container prefab when loot is enabled.",
                this);
            return false;
        }

        if (_movementController != null && _combatController != null && _fsm != null && lootReady)
        {
            return true;
        }

        Debug.LogError(
            $"{nameof(EnemyCharacter)} requires movement, combat, FSM and corpse loot container prefab dependencies.",
            this);
        return false;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        CacheDeathDependencies();
    }
#endif
}

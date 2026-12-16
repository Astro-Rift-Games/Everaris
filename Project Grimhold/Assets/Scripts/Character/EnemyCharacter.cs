using UnityEngine;
using Fusion;
using Spawning;

/// <summary>
/// Owns the authoritative enemy death transition.
/// A defeated enemy remains the same network entity and exposes its co-located
/// loot container without spawning a replacement corpse object.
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
    private NetworkLootContainer _lootContainer;

    [SerializeField]
    private EnemyFSM _fsm;

    [Tooltip("Knockback Resistance (RE)")]
    [SerializeField, Min(0f)] private float _knockbackResistance;

    [Header("Elemental Affinity (Doc 25 section 10)")]
    [Tooltip("PvE affinity against each imbuing element: Vulnerable x2, Normal x1, Resistant x0.5, Immune x0. Every element is Normal until Game Design assigns values (GD-28, FIX-162).")]
    [SerializeField] private ElementalAffinityProfile _elementalAffinity;

    private bool _deathDependenciesValid;

    protected NetworkLootContainer LootContainer => _lootContainer;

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
    /// Stops authoritative enemy simulation and makes the existing network object
    /// inspectable through its shared loot container.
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

            if (_lootContainer != null && _lootContainer.IsInitialized)
            {
                _lootContainer.SetAvailability(true);
            }

            if (HasStateAuthority)
            {
                var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
                if (spawnManager != null)
                {
                    spawnManager.PopulationTracker.Unregister(Object.Id.Raw);
                }
            }
            return;
        }

        // Authoritatively transition the FSM to Dead.
        // The FSM states (specifically EnemyDeadState) will manage disabling
        // movement and combat control authoritatively.
        _fsm.TransitionTo(EnemyStateType.Dead);

        if (!_lootContainer.IsInitialized)
        {
            Debug.LogError(
                $"{nameof(EnemyCharacter)} cannot expose loot because its container is not initialized.",
                this);
            return;
        }

        // Death is resolved inside authoritative simulation, which is the only safe
        // place to change replicated container availability.
        _lootContainer.SetAvailability(true);

        if (HasStateAuthority)
        {
            var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
            if (spawnManager != null)
            {
                spawnManager.PopulationTracker.Unregister(Object.Id.Raw);
            }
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

        if (_lootContainer == null)
        {
            _lootContainer = GetComponent<NetworkLootContainer>();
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

        if (_fsm == null)
        {
            _fsm = GetComponent<EnemyFSM>();
        }
    }

    protected virtual bool ValidateDeathDependencies()
    {
        if (_specterController != null)
        {
            if (_lootContainer != null)
            {
                return true;
            }

            Debug.LogError(
                $"{nameof(EnemyCharacter)} requires loot-container dependency on the same enemy.",
                this);
            return false;
        }

        if (_movementController != null && _combatController != null && _lootContainer != null && _fsm != null)
        {
            return true;
        }

        Debug.LogError(
            $"{nameof(EnemyCharacter)} requires movement, combat, FSM and loot-container dependencies on the same enemy.",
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

using UnityEngine;
using Fusion;

/// <summary>
/// Concrete network character implementation used by player-controlled entities.
/// Character identity, health and damage behavior are inherited from CharacterBase.
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerCharacter : CharacterBase, IManaReceiver
{
    [SerializeField]
    private PlayerCorpseGenerationController _corpseGenerationController;

    [SerializeField]
    private PlayerExtractionController _extractionController;

    [SerializeField]
    private RaidAvatarParticipantLink _participantLink;

    [SerializeField]
    private PlayerWeaponEquipmentNetworkController _equipmentController;

    [SerializeField]
    private PlayerShieldDefenseNetworkController _shieldDefenseController;

    [SerializeField]
    private PlayerDownedStateNetworkController _downedStateController;
    private PlayerHazardExposureCausalityNetworkController _hazardExposureCausality;

    [SerializeField, Min(0.0001f)]
    private float _defenseMitigationConstant = 100f;

    private PlayerStaminaNetworkController _staminaController;
    private PlayerConsumableNetworkController _consumableController;
    private PlayerInteractionNetworkController _interactionController;
    private PlayerStunNetworkEffect _stunEffect;

    [SerializeField]
    private PlayerManaNetworkController _manaController;

    [SerializeField]
    private PlayerInventoryPassiveEffectsController _passiveEffectsController;

    [SerializeField]
    private PlayerLootReceiver _lootReceiver;

    private int _clampedLootRevision = int.MinValue;
    private int _lastObservedVoidBellChimeSequence;

    [Networked]
    private TickTimer VoidBellChimeTimer { get; set; }

    [Networked]
    public int VoidBellChimeSequence { get; private set; }

    /// <summary>
    /// Simulation tick of the last damage this player received, plus one; zero means none yet, so a fresh spawn needs no
    /// initialization and Host Migration restores it with <c>CopyStateFrom</c> (TASK-344 T6b: a Raid gem socket needs five
    /// seconds since the last damage). Written by State Authority in <see cref="OnDamageApplied(float)"/> only.
    /// </summary>
    [Networked]
    public int LastDamageTickPlusOne { get; private set; }

    public PlayerInventoryPassiveEffectsController PassiveEffectsController => _passiveEffectsController;
    public PlayerExtractionController ExtractionController => _extractionController;
    public bool IsExtracted => _extractionController != null && _extractionController.State == ExtractionState.Extracted;
    public float VisionRadiusMultiplier => _passiveEffectsController != null ? _passiveEffectsController.VisionRadiusMultiplier : 1f;

    public bool IsConsuming => _consumableController != null && _consumableController.IsConsuming;

    /// <summary>True while the authoritative, replicated Stun is active (false while Downed or defeated).</summary>
    public bool IsStunned => _stunEffect != null && _stunEffect.IsActive;

    /// <summary>True while the player is actively channeling a Mana Fountain.</summary>
    public bool IsChannelingManaFountain => _interactionController != null && _interactionController.IsChannelingManaFountain;

    /// <summary>True while the player is actively raising a shield.</summary>
    public bool IsDefending => _shieldDefenseController != null && _shieldDefenseController.Object != null &&
        _shieldDefenseController.Object.IsValid && _shieldDefenseController.IsDefending;

    /// <summary>
    /// State Authority only. Ends the running consumable, lockpicking, mana fountain channel, shield defense and assisted revive when an incapacitating
    /// state starts; ability executions are interrupted separately by their runtime. Nothing resumes afterwards.
    /// </summary>
    public void InterruptActionsOnIncapacitation()
    {
        _consumableController?.CancelConsumption();
        _interactionController?.CancelLockpicking();
        _interactionController?.CancelManaFountainChannel();
        _shieldDefenseController?.InterruptDefense();
        PlayerReviveGate.InterruptIfReviving(this);
    }
    public float ConsumableMovementSpeedMultiplier =>
        _consumableController != null && _consumableController.IsConsuming
            ? _consumableController.VoluntaryMovementSpeedMultiplier
            : 1f;

    public float CurrentMana => _manaController != null ? _manaController.CurrentMana : 0f;
    public float MaximumMana => _manaController != null && _manaController.TryGetMaximumMana(out float max) ? max : 0f;

    public bool TryRestoreMana(float amount, out string failureReason)
    {
        if (_manaController == null)
        {
            failureReason = "El objetivo no puede gestionar maná.";
            return false;
        }

        if (!IsAlive)
        {
            failureReason = "El objetivo está muerto.";
            return false;
        }

        if (IsDowned)
        {
            failureReason = "El objetivo está derribado.";
            return false;
        }

        if (!_manaController.TryGetMaximumMana(out float maximum))
        {
            failureReason = "El objetivo no puede gestionar maná.";
            return false;
        }

        if (_manaController.CurrentMana >= maximum)
        {
            failureReason = "El maná ya está al máximo.";
            return false;
        }

        if (!_manaController.TryRestore(amount))
        {
            failureReason = "No se pudo restaurar el maná.";
            return false;
        }

        failureReason = string.Empty;
        return true;
    }

    protected override void OnDamageApplied(float amount)
    {
        if (amount > 0f && Runner != null) LastDamageTickPlusOne = Runner.Tick.Raw + 1;
        _consumableController?.CancelConsumption();
        if (amount > 0f)
        {
            _interactionController?.CancelLockpicking();
            _interactionController?.CancelManaFountainChannel();
            // "El daño cancela una acción pendiente" (Doc 25 section 6): a socketing request still queued on State Authority.
            _lootReceiver?.CancelPendingSocketing();
        }
    }
    private bool _reportedMissingExtractionController;
    private bool _hasCachedEquipmentStatistics;
    private EquipmentStatisticsModifiers _cachedEquipmentStatistics;
    private int _cachedEquipmentRevision = int.MinValue;
    private bool _hasCachedRuntimeStatistics;
    private PlayerRuntimeStatistics _cachedRuntimeStatistics;
    // Unrounded maximum Health of the cached statistics: the Chaos Coin multiplies it before the one floor (Doc 25 section 8).
    private float _cachedMaximumHealthBeforeRounding;
    private int _cachedRuntimeAttributeRevision = int.MinValue;
    private int _cachedRuntimeEquipmentRevision = int.MinValue;
    private WeaponSetSlot _cachedRuntimeActiveSet;
    private int _clampedAttributeRevision = int.MinValue;
    private int _clampedEquipmentRevision = int.MinValue;
    private bool _reportedInvalidEquipmentStatistics;
    private bool _reportedInvalidRuntimeStatistics;
    private bool _reportedInvalidMitigation;

    // Authority-local and non-replicated: a fresh spawn whose statistics were unresolved holds the
    // prefab fallback Health until the first resolvable tick. Host Migration restores skip it.
    private bool _awaitingInitialHealthStatistics;
    private float _fallbackInitialHealth;

    [Networked]
    public NetworkString<_32> ProfileIdString { get; set; }

    /// <summary>Optional causal hazard exposure register; null when the avatar does not compose it.</summary>
    public PlayerHazardExposureCausalityNetworkController HazardExposureCausality => _hazardExposureCausality;

    /// <summary>Indicates whether the player is in the Downed state (Health 0, reserve active).</summary>
    public bool IsDowned => _downedStateController != null &&
                            _downedStateController.Object != null &&
                            _downedStateController.Object.IsValid &&
                            _downedStateController.IsDowned;

    /// <summary>
    /// Contract for future crowd-control and status-effect systems: false while Downed or defeated.
    /// </summary>
    public bool CanReceiveStatusEffects => IsAlive && !IsDowned;

    /// <summary>A Downed player is still alive until the reserve is depleted.</summary>
    public override bool IsAlive => base.IsAlive || IsDowned;

    /// <summary>Only Active players may authorize a new knockback impact.</summary>
    public override bool IsKnockbackEligible => IsAlive && !IsDowned;

    /// <summary>
    /// Resolves equipment RE without primary-attribute scaling. Temporary effects granting RE
    /// will be summed here when their design is defined.
    /// </summary>
    protected override float ResolveKnockbackResistance()
    {
        return TryGetEquipmentStatistics(out EquipmentStatisticsModifiers statistics, out _)
            ? statistics.KnockbackResistance : 0f;
    }

    /// <summary>Conventional healing does not restore Health while Downed.</summary>
    protected override bool CanReceiveHealing => !IsDowned && base.CanReceiveHealing;

    /// <summary>
    /// Sanación (Doc 25 section 9): the active Weapon Set's gems multiply the healing received through ApplyHealing
    /// (+25% per gem, additive, capped by the totals). Without the gem, or when the totals cannot resolve, it is unchanged.
    /// </summary>
    protected override float ResolveReceivedHealing(float requestedAmount)
    {
        if (_equipmentController == null || !_equipmentController.TryGetGemEffects(out GemEffectTotals gemEffects))
        {
            return requestedAmount;
        }

        return requestedAmount * GemEffectRules.ReceivedHealingMultiplier(gemEffects.HealingBonus);
    }

    /// <summary>
    /// Indicates whether the player character can receive damage.
    /// Returns false if the player is alive and in Extracted process state.
    /// </summary>
    public override bool CanReceiveDamage
    {
        get
        {
            if (Object == null || !Object.IsValid)
            {
                return base.CanReceiveDamage;
            }

            if (_extractionController == null)
            {
                if (!_reportedMissingExtractionController)
                {
                    Debug.LogWarning(
                        $"{nameof(PlayerCharacter)}: {nameof(PlayerExtractionController)} composition missing on object {name}.",
                        this);
                    _reportedMissingExtractionController = true;
                }

                return base.CanReceiveDamage;
            }

            if (_extractionController.State == ExtractionState.Extracted)
            {
                return false;
            }

            return base.CanReceiveDamage;
        }
    }

    protected override void Awake()
    {
        base.Awake();
        CacheDependencies();
    }

    public override void Spawned()
    {
        base.Spawned();
        CacheDependencies();

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            VoidBellChimeTimer = TickTimer.None;
            VoidBellChimeSequence = 0;
            BeginInitialHealthResolution();
            RaidZoneTrigger.EvaluateAllForPlayer(this);
        }

        _lastObservedVoidBellChimeSequence = VoidBellChimeSequence;
    }

    /// <summary>
    /// Derives the participant's effective maximum Health from Raid attributes and Equipment.
    /// A temporarily unresolved participant link keeps the prefab fallback available without
    /// caching it, so Host Migration remapping can resolve the authoritative snapshot later.
    /// </summary>
    protected override float ResolveMaximumHealth()
    {
        // Order of the maximum (Doc 25 section 8): base derived + flat bonuses (armor, Fortaleza gems; unrounded), then the
        // percentage term (the Chaos Coin multiplier), then one floor at the end. Without the percentage term the cached
        // statistics already hold that floor.
        bool hasStatistics = TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics);
        float maxHealth = hasStatistics ? statistics.MaximumHealth : base.ResolveMaximumHealth();

        if (_passiveEffectsController != null && _passiveEffectsController.HasChaosCoin)
        {
            float maxHealthBeforeRounding = hasStatistics ? _cachedMaximumHealthBeforeRounding : maxHealth;
            maxHealth = CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(
                maxHealthBeforeRounding,
                _passiveEffectsController.MaxHealthMultiplier);
        }

        return maxHealth;
    }

    /// <summary>
    /// A fresh spawn that could not derive its statistics starts at the prefab fallback maximum;
    /// remember it so the first resolvable tick can replace it with the derived maximum.
    /// </summary>
    private void BeginInitialHealthResolution()
    {
        if (TryGetRuntimeStatistics(out _))
        {
            return;
        }

        _awaitingInitialHealthStatistics = true;
        _fallbackInitialHealth = Health;
        Debug.LogWarning(
            $"{nameof(PlayerCharacter)} spawned with the fallback maximum Health ({Health}) because runtime " +
            "statistics were not resolvable; Health will be initialized from the derived maximum once they resolve.",
            this);
    }

    /// <summary>
    /// Initializes Health to the derived maximum exactly once, on the first tick statistics resolve.
    /// Health that already changed (damage, healing) is never overwritten.
    /// </summary>
    private void ResolveInitialHealthFromStatistics()
    {
        if (!_awaitingInitialHealthStatistics)
        {
            return;
        }

        if (!HasStateAuthority)
        {
            _awaitingInitialHealthStatistics = false;
            return;
        }

        if (Runner == null || !Runner.IsForward || !TryGetRuntimeStatistics(out _))
        {
            return;
        }

        _awaitingInitialHealthStatistics = false;
        if (Mathf.Approximately(Health, _fallbackInitialHealth))
        {
            Health = ResolveMaximumHealth();
        }
    }

    /// <summary>Gets the effective local projection without duplicating authoritative state.</summary>
    public bool TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics)
    {
        statistics = default;
        if (_participantLink == null || _equipmentController == null ||
            !_participantLink.TryGetCharacterAttributeState(out CharacterAttributeState attributes) ||
            !_participantLink.TryGetCharacterAttributeRevision(out int attributeRevision) ||
            !TryGetEquipmentStatistics(out EquipmentStatisticsModifiers equipment, out int equipmentRevision) ||
            !_equipmentController.TryGetGemEffects(out GemEffectTotals gemEffects))
        {
            return false;
        }

        // The gem totals depend on the equipment revision and the active Weapon Set, so the set keys this cache too.
        WeaponSetSlot activeSet = _equipmentController.ActiveWeaponSetSlot;
        if (_hasCachedRuntimeStatistics &&
            _cachedRuntimeAttributeRevision == attributeRevision &&
            _cachedRuntimeEquipmentRevision == equipmentRevision &&
            _cachedRuntimeActiveSet == activeSet)
        {
            statistics = _cachedRuntimeStatistics;
            return true;
        }

        if (!PlayerRuntimeStatisticsCalculator.TryCalculate(
                attributes,
                ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration,
                equipment,
                gemEffects,
                out statistics,
                out CharacterDerivedStatisticsCalculationFailure failure))
        {
            if (!_reportedInvalidRuntimeStatistics)
            {
                Debug.LogError(
                    $"{nameof(PlayerCharacter)} could not derive runtime statistics. Failure={failure}.",
                    this);
                _reportedInvalidRuntimeStatistics = true;
            }

            return false;
        }

        _cachedRuntimeStatistics = statistics;
        _cachedMaximumHealthBeforeRounding =
            CharacterDerivedStatisticsCalculator.TryCalculateMaximumHealthBeforeRounding(
                attributes,
                ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration,
                equipment,
                gemEffects,
                out float maximumHealthBeforeRounding)
                ? maximumHealthBeforeRounding
                : statistics.MaximumHealth;
        _cachedRuntimeAttributeRevision = attributeRevision;
        _cachedRuntimeEquipmentRevision = equipmentRevision;
        _cachedRuntimeActiveSet = activeSet;
        _hasCachedRuntimeStatistics = true;
        _reportedInvalidRuntimeStatistics = false;
        return true;
    }

    public override void FixedUpdateNetwork()
    {
        SimulateVoidBellAuthoritativeTick();
        ResolveInitialHealthFromStatistics();

        if (!HasStateAuthority || _participantLink == null ||
            !_participantLink.TryGetCharacterAttributeRevision(out int revision) ||
            _equipmentController == null)
        {
            return;
        }

        int equipmentRevision = _equipmentController.ObservedEquipmentRevision;
        int lootRevision = _lootReceiver != null ? _lootReceiver.LootChangeSequence : 0;
        if (revision == _clampedAttributeRevision &&
            equipmentRevision == _clampedEquipmentRevision &&
            lootRevision == _clampedLootRevision)
        {
            return;
        }

        ClampCurrentHealthToMaximum(ResolveMaximumHealth());
        _clampedAttributeRevision = revision;
        _clampedEquipmentRevision = equipmentRevision;
        _clampedLootRevision = lootRevision;
    }

    public override void Render()
    {
        base.Render();
        if (Object == null || !Object.IsValid)
        {
            return;
        }

        int currentSequence = VoidBellChimeSequence;
        if (currentSequence != _lastObservedVoidBellChimeSequence)
        {
            bool shouldPresent = currentSequence > _lastObservedVoidBellChimeSequence;
            _lastObservedVoidBellChimeSequence = currentSequence;
            if (shouldPresent)
            {
                _passiveEffectsController?.PresentVoidBellChime(Runner);
            }
        }
    }

    private void SimulateVoidBellAuthoritativeTick()
    {
        if (!HasStateAuthority || Runner == null || !Runner.IsForward || _passiveEffectsController == null)
        {
            return;
        }

        _passiveEffectsController.UpdatePassivesIfNeeded();

        if (!IsAlive || IsDowned || !_passiveEffectsController.HasVoidBell)
        {
            VoidBellChimeTimer = TickTimer.None;
            return;
        }

        if (_passiveEffectsController.IsSprintingWithVoidBell &&
            VoidBellChimeTimer.ExpiredOrNotRunning(Runner))
        {
            VoidBellChimeTimer = TickTimer.CreateFromSeconds(
                Runner,
                _passiveEffectsController.VoidBellChimeIntervalSeconds);
            VoidBellChimeSequence++;
            _passiveEffectsController.ExecuteAuthoritativeVoidBellAlert(Id, transform);
        }
    }

    protected override float CalculateMitigatedDamage(in DamageRequest request)
    {
        if (request.DamageType == DamageType.TrueDamage)
        {
            return request.Amount;
        }

        bool usesPhysicalDefense;
        switch (request.DamageType)
        {
            case DamageType.Physical:
                usesPhysicalDefense = true;
                break;
            case DamageType.Magical:
                usesPhysicalDefense = false;
                break;
            default:
                return request.Amount;
        }

        // Doc 18 §4.4: Evaluate active directional shield block on incoming damage first.
        // Remaining damage (or full damage on miss / Guard Break) then goes through armor mitigation and gem protection.
        float postShieldDamage = _shieldDefenseController != null
            ? _shieldDefenseController.ResolveIncomingHit(request, request.Amount).RemainingDamage
            : request.Amount;

        float mitigatedDamage = postShieldDamage;
        if (TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics))
        {
            int defense = usesPhysicalDefense
                ? statistics.PhysicalDefense
                : statistics.MagicalDefense;
            if (EquipmentDamageMitigationCalculator.TryCalculate(
                    postShieldDamage,
                    defense,
                    _defenseMitigationConstant,
                    out float armorMitigatedDamage))
            {
                mitigatedDamage = armorMitigatedDamage;
            }
            else if (!_reportedInvalidMitigation)
            {
                Debug.LogError(
                    $"{nameof(PlayerCharacter)} could not calculate Equipment damage mitigation.",
                    this);
                _reportedInvalidMitigation = true;
            }
        }

        // Protección Física/Mágica (Doc 25 section 8): applies after armor mitigation.
        if (_equipmentController != null && _equipmentController.TryGetGemEffects(out GemEffectTotals gemEffects))
        {
            mitigatedDamage = GemProtectionMitigation.Apply(mitigatedDamage, request.DamageType, gemEffects);
        }

        float finalMitigated = mitigatedDamage;
        if (_passiveEffectsController != null && _passiveEffectsController.HasSanctuaryHeart)
        {
            finalMitigated *= _passiveEffectsController.DamageTakenMultiplier;
        }

        return finalMitigated;
    }

    /// <summary>
    /// The multiplier of an imbued weapon hit against a player (PvP included): no innate affinity (x1) and the resistance of the
    /// equipped imbued Helmet, Armor, Gloves, Boots and shield of the active Weapon Set for the hit's element, combined
    /// multiplicatively and capped at 75% (Doc 25 section 10, TASK-348 assumptions A2 and A3, TASK-367). It scales the whole hit
    /// before the equipment defense, the gem protection, the shield block and the passive multiplier above, which then act once on the
    /// adjusted amount. A resistance that cannot resolve was already reported by the Equipment controller, so no resistance applies
    /// rather than a default one.
    /// </summary>
    protected override float ResolveElementalMultiplier(in DamageRequest request)
    {
        float resistance = 0f;
        if (_equipmentController != null &&
            !_equipmentController.TryGetElementalResistance(request.ElementalElement, out resistance))
        {
            resistance = 0f;
        }

        return ElementalDamageRules.GetMultiplier(ElementalDamageRules.NormalAffinityMultiplier, resistance);
    }

    protected override bool TryInterceptFatalDamage(in DamageRequest request)
    {
        return _downedStateController != null &&
            _downedStateController.TryEnterDowned(request.AttackerId, ResolveDownedCreditCauser(request), request.EmpowerSourceId);
    }

    /// <summary>Direct attackers keep credit; environmental damage credits only a still-valid causal pusher.</summary>
    private EntityId ResolveDownedCreditCauser(in DamageRequest request)
    {
        return request.AttackerId.Value == 0 && _hazardExposureCausality != null &&
            _hazardExposureCausality.TryResolveHazardCauser(request.EnvironmentalHazardId, out EntityId pusherId)
                ? pusherId
                : request.AttackerId;
    }

    protected override bool TryApplyAlternateDamage(
        in DamageRequest request,
        float mitigatedDamage,
        out DamageResult result)
    {
        result = default;
        if (IsDowned && request.IsAllyDirectDamage)
        {
            // No reserve mutation or NotifyDownedDamaged: revive must continue uninterrupted.
            result = new DamageResult(Id, true, 0f, Health, false, DamageFailureReason.None);
            return true;
        }

        if (!IsDowned ||
            !_downedStateController.TryApplyDownedDamage(
                mitigatedDamage,
                request.AttackerId,
                out float applied,
                out bool depleted))
        {
            return false;
        }

        result = new DamageResult(
            Id,
            true,
            applied,
            Health,
            depleted,
            DamageFailureReason.None);

        if (depleted)
        {
            HandleDeath();
        }

        return true;
    }

    /// <summary>
    /// Called by the Downed controller after its reserve drained to zero and the Downed state
    /// was cleared. Resolves the definitive defeat through the existing corpse path.
    /// </summary>
    internal void ResolveDefinitiveDefeatFromDowned()
    {
        HandleDeath();
    }

    /// <summary>
    /// Forces definitive defeat of this character due to teammate absence confirmation.
    /// Authoritatively clears Downed state without consuming reserves, sets Health to 0,
    /// and triggers death/corpse conversion without synthetic damage. An existing Downed cycle
    /// confirms its frozen PvP credit through the Downed-cycle observer.
    /// </summary>
    internal void ForceDefinitiveDefeatFromAbsence()
    {
        if (!HasStateAuthority)
        {
            return;
        }

        if (IsDowned)
        {
            _downedStateController?.ClearDownedState();
        }

        Health = 0f;
        HandleDeath();

        if (_participantLink != null && _participantLink.TryResolveParticipant(out NetworkRaidParticipant participant))
        {
            if (participant.State == RaidParticipantState.Raiding)
            {
                if (_corpseGenerationController != null &&
                    PlayerCorpseCompensationRule.RequiresForcedDefeatItemLiquidation(
                        _corpseGenerationController.IsCompleted))
                {
                    _corpseGenerationController.EnsureUnownedItemsLiquidatedAndLossSummaryPublished(participant);
                }

                if (Object != null && !Object.InputAuthority.IsNone)
                {
                    Object.AssignInputAuthority(PlayerRef.None);
                }

                participant.TryMarkDefeated(Object);
            }
        }
    }

    /// <summary>
    /// Forces definitive defeat of this character due to dungeon absolute collapse.
    /// Authoritatively clears Downed state without consuming reserves, sets Health to 0,
    /// and triggers death/corpse conversion and participant defeat.
    /// </summary>
    internal void ForceDefinitiveDefeatFromCollapse()
    {
        if (!HasStateAuthority)
        {
            return;
        }

        if (IsDowned)
        {
            _downedStateController?.ClearDownedState();
        }

        Health = 0f;
        HandleDeath();

        if (_participantLink != null && _participantLink.TryResolveParticipant(out NetworkRaidParticipant participant))
        {
            if (participant.State == RaidParticipantState.Raiding)
            {
                if (_corpseGenerationController != null &&
                    PlayerCorpseCompensationRule.RequiresForcedDefeatItemLiquidation(
                        _corpseGenerationController.IsCompleted))
                {
                    _corpseGenerationController.EnsureUnownedItemsLiquidatedAndLossSummaryPublished(participant);
                }

                if (Object != null && !Object.InputAuthority.IsNone)
                {
                    Object.AssignInputAuthority(PlayerRef.None);
                }

                participant.TryMarkDefeated(Object);
            }
        }
    }

    /// <summary>
    /// Completes a recovery from Downed in one authoritative step: leaves Downed (reserve
    /// discarded), restores Health and empties Stamina. Returns false with no side effects when a
    /// precondition fails. Grants no invulnerability and never touches Mana.
    /// </summary>
    internal bool TryRestoreFromDowned(float restoredHealth)
    {
        if (!HasStateAuthority || !IsDowned ||
            float.IsNaN(restoredHealth) || float.IsInfinity(restoredHealth) || restoredHealth <= 0f)
        {
            return false;
        }

        if (!_downedStateController.TryExitDownedToActive())
        {
            return false;
        }

        RestoreHealthAuthoritatively(restoredHealth);
        _staminaController?.ForceDepleteForRecovery();
        return true;
    }

    /// <summary>
    /// Starts the authoritative player-corpse transaction after this character's
    /// health has transitioned to zero through the shared damage pipeline.
    /// </summary>
    protected override void HandleDeath()
    {
        if (!HasStateAuthority)
        {
            return;
        }

        VoidBellChimeTimer = TickTimer.None;
        _passiveEffectsController?.UpdatePassivesIfNeeded();

        if (_corpseGenerationController == null)
        {
            Debug.LogError(
                $"{nameof(PlayerCharacter)} requires {nameof(PlayerCorpseGenerationController)} on the player object.",
                this);
            return;
        }

        bool corpseReady = _corpseGenerationController.TryConvertInventoryToCorpseLoot(Runner.Tick);
        if (corpseReady)
        {
            _participantLink?.NotifyCorpseConversionCompleted();
        }

        _passiveEffectsController?.UpdatePassivesIfNeeded();

        var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        spawnManager?.NotifyPendingReconnectCharacterDefeated(Object);
    }

    /// <summary>
    /// The Raid participant this avatar currently belongs to, through the cached same-root link (no component
    /// search per call). The link is re-resolved only while it has never been found. False when the link or the
    /// participant is not resolvable yet.
    /// </summary>
    internal bool TryGetRaidParticipantId(out RaidParticipantId participantId)
    {
        participantId = default;
        if (_participantLink == null) _participantLink = GetComponent<RaidAvatarParticipantLink>();
        if (_participantLink == null || !_participantLink.TryResolveParticipant(out NetworkRaidParticipant participant))
            return false;
        participantId = participant.RaidParticipantId;
        return participantId.IsValid;
    }

    private void CacheDependencies()
    {
        _consumableController = GetComponent<PlayerConsumableNetworkController>();
        _interactionController = GetComponent<PlayerInteractionNetworkController>();
        _stunEffect = GetComponent<PlayerStunNetworkEffect>();
        if (_corpseGenerationController == null)
        {
            _corpseGenerationController = GetComponent<PlayerCorpseGenerationController>();
        }

        if (_extractionController == null)
        {
            _extractionController = GetComponent<PlayerExtractionController>();
        }

        if (_participantLink == null)
        {
            _participantLink = GetComponent<RaidAvatarParticipantLink>();
        }

        if (_equipmentController == null)
        {
            _equipmentController = GetComponent<PlayerWeaponEquipmentNetworkController>();
        }

        if (_shieldDefenseController == null)
        {
            _shieldDefenseController = GetComponent<PlayerShieldDefenseNetworkController>();
        }

        if (_downedStateController == null)
        {
            _downedStateController = GetComponent<PlayerDownedStateNetworkController>();
        }

        if (_hazardExposureCausality == null)
        {
            _hazardExposureCausality = GetComponent<PlayerHazardExposureCausalityNetworkController>();
        }

        if (_staminaController == null)
        {
            _staminaController = GetComponent<PlayerStaminaNetworkController>();
        }

        if (_manaController == null)
        {
            _manaController = GetComponent<PlayerManaNetworkController>();
        }

        if (_passiveEffectsController == null)
        {
            _passiveEffectsController = GetComponent<PlayerInventoryPassiveEffectsController>();
            if (_passiveEffectsController == null)
            {
                _passiveEffectsController = gameObject.AddComponent<PlayerInventoryPassiveEffectsController>();
            }
        }

        if (_lootReceiver == null)
        {
            _lootReceiver = GetComponent<PlayerLootReceiver>();
        }
    }

    private bool TryGetEquipmentStatistics(
        out EquipmentStatisticsModifiers statistics,
        out int revision)
    {
        statistics = default;
        revision = 0;
        if (_equipmentController == null)
        {
            return false;
        }

        revision = _equipmentController.ObservedEquipmentRevision;
        if (_hasCachedEquipmentStatistics && _cachedEquipmentRevision == revision)
        {
            statistics = _cachedEquipmentStatistics;
            return true;
        }

        EquipmentStatisticsCalculationFailure failure =
            EquipmentStatisticsCalculationFailure.InvalidArmorDefinition;
        if (!TryResolveArmorDefinition(EquipmentSlot.Helmet, out ArmorDefinition helmet) ||
            !TryResolveArmorDefinition(EquipmentSlot.Armor, out ArmorDefinition armor) ||
            !TryResolveArmorDefinition(EquipmentSlot.Gloves, out ArmorDefinition gloves) ||
            !TryResolveArmorDefinition(EquipmentSlot.Boots, out ArmorDefinition boots) ||
            !TryResolveNecklaceDefinition(out NecklaceDefinition necklace) ||
            !EquipmentStatisticsCalculator.TryCalculate(
                helmet,
                armor,
                gloves,
                boots,
                necklace,
                out statistics,
                out failure))
        {
            if (!_reportedInvalidEquipmentStatistics)
            {
                Debug.LogError(
                    $"{nameof(PlayerCharacter)} could not project Equipment statistics. " +
                    $"Failure={failure}.",
                    this);
                _reportedInvalidEquipmentStatistics = true;
            }

            return false;
        }

        _cachedEquipmentStatistics = statistics;
        _cachedEquipmentRevision = revision;
        _hasCachedEquipmentStatistics = true;
        _reportedInvalidEquipmentStatistics = false;
        return true;
    }

    /// <summary>
    /// The equipped necklace's definition (US-95). An empty slot resolves to none; an occupied one that does not resolve to a
    /// necklace definition fails the whole calculation like an invalid armor piece, never silently dropping the bonus.
    /// </summary>
    private bool TryResolveNecklaceDefinition(out NecklaceDefinition necklace)
    {
        necklace = null;
        if (!_equipmentController.IsSlotOccupied(EquipmentSlot.Necklace))
        {
            return true;
        }

        if (!_equipmentController.TryGetSlotDefinition(EquipmentSlot.Necklace, out LootDefinition lootDefinition) ||
            lootDefinition?.NecklaceDefinition == null)
        {
            return false;
        }

        necklace = lootDefinition.NecklaceDefinition;
        return true;
    }

    private bool TryResolveArmorDefinition(EquipmentSlot slot, out ArmorDefinition armorDefinition)
    {
        armorDefinition = null;
        if (!_equipmentController.IsSlotOccupied(slot))
        {
            return true;
        }

        if (!_equipmentController.TryGetSlotDefinition(slot, out LootDefinition lootDefinition) ||
            lootDefinition?.ArmorDefinition == null)
        {
            return false;
        }

        armorDefinition = lootDefinition.ArmorDefinition;
        return true;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        CacheDependencies();
    }
#endif
}

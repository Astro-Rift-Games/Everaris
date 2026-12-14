using Fusion;
using UnityEngine;

/// <summary>
/// Owns the player's networked Stamina state and advances its temporal rules.
/// Maximum Stamina is derived from the effective Raid attribute snapshot and is not replicated.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-11)]
public sealed class PlayerStaminaNetworkController : NetworkBehaviour
{
    private const float MissingAttributeSourceDiagnosticDelaySeconds = 5f;

    [Header("Stamina Balance (Doc 17 §7.4)")]
    [SerializeField, Min(0f)]
    private float _regenerationPerSecond = 20f;

    [SerializeField, Min(0f)]
    private float _regenerationDelaySeconds = 1f;

    [SerializeField, Range(0f, 1f)]
    private float _exhaustionRecoveryThreshold = 0.25f;

    [Header("Dependencies")]
    [SerializeField]
    private RaidAvatarParticipantLink _participantLink;

    private PlayerCharacter _playerCharacter;
    private PlayerMovementNetworkController _movementController;
    private PlayerShieldDefenseNetworkController _shieldDefenseController;
    private PlayerWeaponEquipmentNetworkController _equipmentController;

    [Networked]
    public float CurrentStamina { get; private set; }

    [Networked]
    public NetworkBool IsExhausted { get; private set; }

    [Networked]
    private NetworkBool IsInitialized { get; set; }

    [Networked]
    private TickTimer RegenerationDelay { get; set; }

    private bool _isRestoreSpawn;
    private bool _reportedMissingParticipantLink;
    private bool _reportedUnresolvedAttributeSource;
    private float _unresolvedAttributeSourceSeconds;

    /// <summary>
    /// Effective stamina regeneration rate per second after passive treasure modifiers (Pilgrim's Light).
    /// </summary>
    public float EffectiveRegenerationPerSecond
    {
        get
        {
            if (_playerCharacter == null)
            {
                CacheDependencies();
            }

            float effectiveRegenRate = _regenerationPerSecond;
            if (_playerCharacter != null && _playerCharacter.PassiveEffectsController != null)
            {
                effectiveRegenRate *= _playerCharacter.PassiveEffectsController.StaminaRegenMultiplier;
            }

            if (_movementController != null && _movementController.IsSprinting)
            {
                return 0f;
            }

            bool isDefending = _shieldDefenseController != null &&
                (Object != null && Object.IsValid && Runner != null && Runner.IsSimulationUpdating && GetInput(out PlayerNetworkInput input)
                    ? _shieldDefenseController.CanDefend(input.Buttons)
                    : (bool)_shieldDefenseController.IsDefending);
            if (isDefending &&
                _equipmentController != null &&
                _equipmentController.TryGetActiveShieldDefinition(out ShieldDefinition shield))
            {
                effectiveRegenRate *= shield.BlockStaminaRegenMultiplier;
            }

            return effectiveRegenRate;
        }
    }

    private void Awake()
    {
        CacheDependencies();
    }

    public override void Spawned()
    {
        CacheDependencies();
        _isRestoreSpawn = HostMigrationRestoreUtility.IsRestoreSpawn(this);

        if ((_participantLink == null || _playerCharacter == null) && !_reportedMissingParticipantLink)
        {
            Debug.LogError(
                $"{nameof(PlayerStaminaNetworkController)} requires {nameof(RaidAvatarParticipantLink)} " +
                $"and {nameof(PlayerCharacter)}.",
                this);
            _reportedMissingParticipantLink = true;
        }

        if (HasStateAuthority && !_isRestoreSpawn)
        {
            TryInitializeFreshState();
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!CanMutateSimulationState())
        {
            return;
        }

        if (!TryGetMaximumStamina(out float maximumStamina))
        {
            TrackUnresolvedAttributeSource();
            return;
        }

        _unresolvedAttributeSourceSeconds = 0f;

        if (!IsInitialized)
        {
            if (HasStateAuthority && !_isRestoreSpawn)
            {
                InitializeFreshState(maximumStamina);
            }

            return;
        }

        CurrentStamina = StaminaResourceRules.ClampCurrent(CurrentStamina, maximumStamina);

        if (CurrentStamina < maximumStamina &&
            RegenerationDelay.ExpiredOrNotRunning(Runner))
        {
            CurrentStamina = StaminaResourceRules.Regenerate(
                CurrentStamina,
                maximumStamina,
                EffectiveRegenerationPerSecond,
                Runner.DeltaTime);
        }

        if (IsExhausted && StaminaResourceRules.HasRecoveredFromExhaustion(
                CurrentStamina,
                maximumStamina,
                _exhaustionRecoveryThreshold))
        {
            IsExhausted = false;
        }
    }

    /// <summary>
    /// Resolves Max Stamina from the effective Raid attributes without creating another RES source.
    /// </summary>
    public bool TryGetMaximumStamina(out float maximumStamina)
    {
        maximumStamina = 0f;
        if (_playerCharacter == null ||
            !_playerCharacter.TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics))
        {
            return false;
        }

        maximumStamina = statistics.MaximumStamina;
        return true;
    }

    /// <summary>Checks whether a complete discrete cost can currently be paid.</summary>
    public bool CanSpend(float amount)
    {
        if (!StaminaResourceRules.IsValidCost(amount))
        {
            return false;
        }

        if (amount == 0f)
        {
            return true;
        }

        return IsInitialized &&
               TryGetMaximumStamina(out _) &&
               StaminaResourceRules.CanSpend(CurrentStamina, IsExhausted, amount);
    }

    /// <summary>
    /// Attempts an all-or-nothing discrete spend. Insufficient Stamina does not cause Exhaustion.
    /// </summary>
    public bool TrySpend(float amount)
    {
        if (!StaminaResourceRules.IsValidCost(amount))
        {
            return false;
        }

        if (amount == 0f)
        {
            return true;
        }

        if (!CanMutateSimulationState() || !CanSpend(amount) ||
            !StaminaResourceRules.TrySpend(
                CurrentStamina,
                IsExhausted,
                amount,
                exhaustOnFailure: false,
                exhaustWhenDepleted: false,
                out float resultingStamina,
                out bool resultingExhaustion))
        {
            return false;
        }

        CommitSpend(resultingStamina, resultingExhaustion);
        return true;
    }

    /// <summary>
    /// Attempts an all-or-nothing continuous spend. An unaffordable cost preserves the
    /// remainder and causes Exhaustion; a complete payment that depletes Stamina succeeds
    /// for the current tick and causes Exhaustion for subsequent ticks.
    /// </summary>
    public bool TrySpendContinuous(float amount)
    {
        if (!StaminaResourceRules.IsValidCost(amount))
        {
            return false;
        }

        if (amount == 0f)
        {
            return true;
        }

        if (!CanMutateSimulationState() || !IsInitialized ||
            !TryGetMaximumStamina(out _) || IsExhausted)
        {
            return false;
        }

        bool wasSpent = StaminaResourceRules.TrySpend(
            CurrentStamina,
            IsExhausted,
            amount,
            exhaustOnFailure: true,
            exhaustWhenDepleted: true,
            out float resultingStamina,
            out bool resultingExhaustion);

        CurrentStamina = resultingStamina;
        IsExhausted = resultingExhaustion;
        if (wasSpent)
        {
            RestartRegenerationDelay();
        }

        return wasSpent;
    }

    /// <summary>
    /// Resolves authoritative block impact Stamina cost (Doc 18 §4.4).
    /// Leaving Stamina at exact 0 succeeds without Guard Break or Exhaustion.
    /// Insufficient Stamina sets CurrentStamina to 0, flags guardBroken=true, and restarts regen delay.
    /// </summary>
    internal bool TrySpendForBlock(float cost, out bool guardBroken)
    {
        guardBroken = false;
        if (!StaminaResourceRules.IsValidCost(cost) || !HasStateAuthority)
        {
            return false;
        }

        if (cost == 0f)
        {
            return true;
        }

        if (!IsInitialized && !TryInitializeFreshState())
        {
            return false;
        }

        bool paid = StaminaResourceRules.TryResolveBlockSpend(
            CurrentStamina,
            cost,
            out float resultingStamina,
            out guardBroken);

        CurrentStamina = resultingStamina;
        RestartRegenerationDelay();
        return paid;
    }

    /// <summary>
    /// Empties Stamina after recovering from Downed. Applies the same Exhaustion and
    /// regeneration-delay semantics as a continuous spend that depletes Stamina.
    /// State Authority only.
    /// </summary>
    internal bool ForceDepleteForRecovery()
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        StaminaResourceRules.ForceDeplete(out float current, out bool exhausted);
        CurrentStamina = current;
        IsExhausted = exhausted;
        RestartRegenerationDelay();
        return true;
    }

    private bool TryInitializeFreshState()
    {
        if (IsInitialized || !TryGetMaximumStamina(out float maximumStamina))
        {
            return false;
        }

        InitializeFreshState(maximumStamina);
        return true;
    }

    private void InitializeFreshState(float maximumStamina)
    {
        CurrentStamina = Mathf.Max(0f, maximumStamina);
        IsExhausted = false;
        RegenerationDelay = TickTimer.None;
        IsInitialized = true;
    }

    private void CommitSpend(float resultingStamina, bool resultingExhaustion)
    {
        CurrentStamina = resultingStamina;
        IsExhausted = resultingExhaustion;
        RestartRegenerationDelay();
    }

    private void RestartRegenerationDelay()
    {
        RegenerationDelay = _regenerationDelaySeconds > 0f
            ? TickTimer.CreateFromSeconds(Runner, _regenerationDelaySeconds)
            : TickTimer.None;
    }

    private bool CanMutateSimulationState()
    {
        return Runner != null && Runner.IsSimulationUpdating &&
               (HasStateAuthority || HasInputAuthority);
    }

    private void TrackUnresolvedAttributeSource()
    {
        if (_reportedUnresolvedAttributeSource)
        {
            return;
        }

        _unresolvedAttributeSourceSeconds += Runner.DeltaTime;
        if (_unresolvedAttributeSourceSeconds < MissingAttributeSourceDiagnosticDelaySeconds)
        {
            return;
        }

        Debug.LogWarning(
            $"{nameof(PlayerStaminaNetworkController)} is waiting for the admitted Raid " +
            "participant attribute snapshot. Stamina state remains frozen until it resolves.",
            this);
        _reportedUnresolvedAttributeSource = true;
    }

    private void CacheDependencies()
    {
        if (_participantLink == null)
        {
            _participantLink = GetComponent<RaidAvatarParticipantLink>();
        }

        _playerCharacter ??= GetComponent<PlayerCharacter>();
        _movementController ??= GetComponent<PlayerMovementNetworkController>();
        _shieldDefenseController ??= GetComponent<PlayerShieldDefenseNetworkController>();
        _equipmentController ??= GetComponent<PlayerWeaponEquipmentNetworkController>();
    }

#if UNITY_EDITOR
    private void Reset()
    {
        CacheDependencies();
    }

    private void OnValidate()
    {
        _regenerationPerSecond = Mathf.Max(0f, _regenerationPerSecond);
        _regenerationDelaySeconds = Mathf.Max(0f, _regenerationDelaySeconds);
        _exhaustionRecoveryThreshold = Mathf.Clamp01(_exhaustionRecoveryThreshold);
        CacheDependencies();
    }
#endif
}

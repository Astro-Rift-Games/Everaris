using Fusion;
using UnityEngine;

/// <summary>
/// Owns the authoritative raised-shield state, evaluates directional shield absorption and
/// block Stamina cost, and triggers Guard Break + Stun when Stamina is insufficient (Doc 18 §4.4, Doc 17 §7.4).
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-8)]
public sealed class PlayerShieldDefenseNetworkController : NetworkBehaviour
{
    [Header("Global Shield Balance (Doc 18 §4.4)")]
    [SerializeField, Min(0f)] private float _blockStaminaCostCoefficient = GemEffectRules.DefaultBlockCostCoefficient;
    [SerializeField, Min(0.05f)] private float _guardBreakStunDurationSeconds = 1f;

    [Header("Dependencies")]
    [SerializeField] private PlayerWeaponEquipmentNetworkController _equipmentController;
    [SerializeField] private MonoBehaviour _characterSource;
    [SerializeField] private MonoBehaviour _movementStateSource;

    private ICharacter _character;
    private IMovementState _movementState;
    private NetworkMatchController _matchController;
    private PlayerStaminaNetworkController _staminaController;
    private PlayerStunNetworkEffect _stunEffect;
    private PlayerCombatNetworkController _combatController;
    private PlayerAbilityRuntimeNetworkController _abilityRuntime;
    private bool _dependenciesValid;

    [Networked]
    public NetworkBool IsDefending { get; private set; }

    [Networked]
    public int GuardBreakSequence { get; private set; }

    [Networked]
    public int BlockSequence { get; private set; }

    public float BlockStaminaCostCoefficient => _blockStaminaCostCoefficient;
    public float GuardBreakStunDurationSeconds => _guardBreakStunDurationSeconds;

    private void Awake() => CacheDependencies();

    public override void Spawned()
    {
        CacheDependencies();
        _dependenciesValid = ValidateDependencies();
        _matchController = Runner.GetComponent<NetworkMatchController>();

        if (HasStateAuthority &&
            (!HostMigrationRestoreUtility.IsRestoreSpawn(this) || !CanSustainDefense()))
        {
            IsDefending = false;
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!_dependenciesValid || !(HasStateAuthority || HasInputAuthority))
        {
            return;
        }

        IsDefending = GetInput(out PlayerNetworkInput input) && CanDefend(input.Buttons);
        if (HasStateAuthority && IsDefending)
        {
            PlayerReviveGate.InterruptIfReviving(_character);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _matchController = null;
        _dependenciesValid = false;
    }

    internal void ConfigureGuardBreakParametersForTest(float blockStaminaCostCoefficient, float guardBreakStunDurationSeconds)
    {
        _blockStaminaCostCoefficient = Mathf.Max(0f, blockStaminaCostCoefficient);
        _guardBreakStunDurationSeconds = Mathf.Max(0.05f, guardBreakStunDurationSeconds);
    }

    /// <summary>Checks the current defense intent against authoritative gameplay state (Doc 17 §7.4).</summary>
    public bool CanDefend(NetworkButtons buttons) =>
        CanSustainDefense() &&
        ((buttons.IsSet(PlayerInputButton.PrimaryAttack) && _equipmentController.TryGetActiveShieldDefinition(false, out _)) ||
         (buttons.IsSet(PlayerInputButton.SecondaryAction) && _equipmentController.TryGetActiveShieldDefinition(true, out _)));

    public float GetActiveBlockMovementSpeedMultiplier()
    {
        if (!IsDefending || _equipmentController == null ||
            !_equipmentController.TryGetActiveShieldDefinition(out ShieldDefinition shield))
        {
            return 1f;
        }

        return shield.BlockMovementSpeedMultiplier;
    }

    public float GetActiveBlockStaminaRegenMultiplier()
    {
        if (!IsDefending || _equipmentController == null ||
            !_equipmentController.TryGetActiveShieldDefinition(out ShieldDefinition shield))
        {
            return 1f;
        }

        return shield.BlockStaminaRegenMultiplier;
    }

    /// <summary>Ends active defense immediately when incapacitated (Stun / Downed / Elevation block).</summary>
    public void InterruptDefense()
    {
        if (Object != null && Object.IsValid && HasStateAuthority)
        {
            IsDefending = false;
        }
    }

    /// <summary>
    /// Evaluates directional shield block, Stamina cost (including Guardián gem reduction),
    /// absorption by DamageType, and Guard Break + Stun on insufficient Stamina (Doc 18 §4.4).
    /// </summary>
    public ShieldBlockResolution ResolveIncomingHit(in DamageRequest request, float incomingDamage)
    {
        float currentStamina = _staminaController != null ? _staminaController.CurrentStamina : 0f;
        if (!HasStateAuthority || Object == null || !Object.IsValid || !IsDefending ||
            (request.DamageType != DamageType.Physical && request.DamageType != DamageType.Magical) ||
            !_equipmentController.TryGetActiveShieldDefinition(out ShieldDefinition shield) ||
            !ShieldDefenseMath.IsWithinDefensiveArc(shield.DefensiveConeDegrees, _movementState.FacingDirection, request.Direction))
        {
            return ShieldBlockResolution.NotBlocked(incomingDamage, currentStamina);
        }

        float guardianReduction = _equipmentController.TryGetGemEffects(out GemEffectTotals gemEffects)
            ? gemEffects.GuardianReduction
            : 0f;

        if (_staminaController == null)
        {
            float fallbackAbsorption = Mathf.Clamp(shield.GetAbsorption(request.DamageType), 0f, 1f);
            BlockSequence++;
            return new ShieldBlockResolution(
                ShieldBlockOutcome.Blocked,
                incomingDamage * (1f - fallbackAbsorption),
                0,
                0f);
        }

        int staminaCost = ShieldDefenseMath.CalculateBlockStaminaCost(
            incomingDamage,
            shield.GuardStability,
            guardianReduction,
            _blockStaminaCostCoefficient);

        if (!_staminaController.TrySpendForBlock(staminaCost, out bool guardBroken))
        {
            if (guardBroken)
            {
                IsDefending = false;
                GuardBreakSequence++;
                _stunEffect?.TryApply(_guardBreakStunDurationSeconds);
                return new ShieldBlockResolution(
                    ShieldBlockOutcome.GuardBroken,
                    incomingDamage,
                    staminaCost,
                    0f);
            }

            return ShieldBlockResolution.NotBlocked(incomingDamage, currentStamina);
        }

        float absorption = Mathf.Clamp(shield.GetAbsorption(request.DamageType), 0f, 1f);
        float remainingDamage = incomingDamage * (1f - absorption);
        BlockSequence++;
        return new ShieldBlockResolution(
            ShieldBlockOutcome.Blocked,
            remainingDamage,
            staminaCost,
            _staminaController.CurrentStamina);
    }

    /// <summary>Legacy convenience wrapper around <see cref="ResolveIncomingHit"/>.</summary>
    public bool TryMitigateDamage(
        in DamageRequest request,
        float incomingDamage,
        out float mitigatedDamage)
    {
        ShieldBlockResolution resolution = ResolveIncomingHit(request, incomingDamage);
        mitigatedDamage = resolution.RemainingDamage;
        return resolution.WasBlocked;
    }

    private bool CanSustainDefense()
    {
        bool gameplayPhaseActive = _matchController == null ||
            _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;
        return _dependenciesValid && gameplayPhaseActive && _character.IsAlive &&
            !(PlayerDownedGate.IsDowned(_character) || PlayerConsumptionGate.IsConsuming(_character) ||
              PlayerStunGate.IsStunned(_character) || PlayerElevationActionGate.IsActionBlocked(_character) ||
              PlayerManaFountainGate.IsChanneling(_character) ||
              (_combatController != null && _combatController.IsExecutingWeaponAttack) ||
              (_abilityRuntime != null && _abilityRuntime.HasActiveExecution)) &&
            _equipmentController.TryGetActiveShieldDefinition(out _);
    }

    private void CacheDependencies()
    {
        _equipmentController ??= GetComponent<PlayerWeaponEquipmentNetworkController>();
        _staminaController ??= GetComponent<PlayerStaminaNetworkController>();
        _stunEffect ??= GetComponent<PlayerStunNetworkEffect>();
        _combatController ??= GetComponent<PlayerCombatNetworkController>();
        _abilityRuntime ??= GetComponent<PlayerAbilityRuntimeNetworkController>();

        if (_characterSource == null)
        {
            _characterSource = GetComponent<PlayerCharacter>();
        }

        if (_movementStateSource == null)
        {
            _movementStateSource = GetComponent<PlayerMovementNetworkController>();
        }

        _character = _characterSource as ICharacter;
        _movementState = _movementStateSource as IMovementState;
    }

    private bool ValidateDependencies()
    {
        if (_equipmentController != null && _character != null && _movementState != null)
        {
            return true;
        }

        Debug.LogError(
            $"{nameof(PlayerShieldDefenseNetworkController)} requires Equipment, character and movement state dependencies.",
            this);
        return false;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        _blockStaminaCostCoefficient = Mathf.Max(0f, _blockStaminaCostCoefficient);
        _guardBreakStunDurationSeconds = Mathf.Max(0.05f, _guardBreakStunDurationSeconds);
        CacheDependencies();
    }
#endif
}

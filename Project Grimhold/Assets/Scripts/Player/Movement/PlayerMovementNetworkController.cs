using Fusion;
using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("Assembly-CSharp-Editor")]

/// <summary>
/// Consumes Fusion input during network ticks and delegates movement
/// resolution to the kinematic movement motor.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Kinematic2DMovementMotor))]
[DefaultExecutionOrder(-10)]
public sealed class PlayerMovementNetworkController : NetworkBehaviour, IMovementState, IKnockbackMotor
{
    [SerializeField, Min(0f)]
    private float _moveSpeed = 5f;

    [Header("Sprint Balance (Temporary)")]
    [SerializeField, Min(1f)]
    private float _sprintSpeedMultiplier = 1.5f;

    [SerializeField, Min(0f)]
    private float _sprintStaminaCostPerSecond = 10f;

    [SerializeField]
    private Kinematic2DMovementMotor _movementMotor;

    [SerializeField]
    private PlayerStaminaNetworkController _staminaController;

    [SerializeField]
    private PlayerShieldDefenseNetworkController _shieldDefenseController;

    /// <summary>Local presentation only, raised in Render once per recent replicated draw on every peer.</summary>
    public event System.Action AimStanceDrawCompleted;

    private AimStanceDrawCue _drawCue = new AimStanceDrawCue();
    private bool _dependenciesValid;
    private PlayerImmobilizationNetworkEffect _immobilizationEffect;
    private PlayerStunNetworkEffect _stunEffect;
    private EntityElevationNetworkController _elevationController;
    private EntityRegistry _entityRegistry;
    private int _lastFootstepNoiseTick = int.MinValue;
    private const int FootstepNoiseCooldownTicks = 25;

    [Networked] public int SprintRejectedSequence { get; private set; }
    [Networked] private NetworkBool SprintRejectionReported { get; set; }

    /// <summary>
    /// Counts the knockback impulses that applied to this avatar. Presentation observes changes of this value to play
    /// the knockback reaction on every peer; it never drives simulation. Written by State Authority only.
    /// </summary>
    [Networked] public int KnockbackSequence { get; private set; }

    private const float ValidMovementSqrThreshold = 0.000001f;

    [Header("Knockback")]
    [SerializeField] private KnockbackCurveConfig _knockbackCurveConfig;

    [SerializeField]
    private Vector2 _defaultFacingDirection = Vector2.down;

    [Networked]
    public NetworkBool IsControlEnabled { get; private set; }

    [Networked]
    public Vector2 FacingDirection { get; private set; }

    /// <summary>
    /// Continuous cursor aim, independent of locomotion facing. Ranged weapons shoot and render along it.
    /// </summary>
    [Networked]
    public Vector2 AimDirection { get; private set; }

    /// <summary>
    /// Accepted aim stance: the secondary action is held with a two-handed aim-stance weapon. Replicated so proxies
    /// present the same aim-driven facing; the facing itself comes from the shared facing rule.
    /// </summary>
    [Networked]
    public NetworkBool IsAimStance { get; private set; }

    /// <summary>
    /// Tick the current aim stance started, or -1 while none is held. It starts on the transition into the stance
    /// and resets on leaving, so every peer derives the same drawn state from ticks.
    /// </summary>
    [Networked]
    public int AimStanceStartTick { get; private set; }

    [Networked]
    public NetworkBool IsMoving { get; private set; }

    [Networked]
    public NetworkBool IsSprinting { get; private set; }

    // State Authority owns impact decisions; all simulating peers derive travel from this snapshot.
    [Networked] private NetworkBool KnockbackActive { get; set; }
    [Networked] private Vector2 KnockbackDirection { get; set; }
    [Networked] private float KnockbackEffectivePower { get; set; }
    [Networked] private float KnockbackDistance { get; set; }
    [Networked] private int KnockbackStartTick { get; set; }
    [Networked] private int KnockbackDurationTicks { get; set; }

    internal bool IsKnockbackActive => KnockbackActive;
    internal float ActiveKnockbackEffectivePower => KnockbackActive ? KnockbackEffectivePower : 0f;

    /// <summary>Unit direction of the active forced displacement. Written by State Authority only.</summary>
    [Networked]
    private Vector2 ForcedDirection { get; set; }

    [Networked]
    private float ForcedSpeed { get; set; }

    [Networked]
    private NetworkBool ForcedActive { get; set; }

    /// <summary>
    /// Whether an ability-imposed forced displacement currently moves the avatar. The duration is owned
    /// by the caller, which ends it with <see cref="EndForcedDisplacement"/>.
    /// </summary>
    public bool IsForcedDisplacementActive => ForcedActive;

    /// <summary>Displacement the motor actually applied in the last simulated tick (local, not replicated).</summary>
    public Vector2 LastAppliedDisplacement { get; private set; }

    /// <summary>
    /// True when the last forced step advanced the avatar less than requested along the forced direction,
    /// i.e. Environment blocked it (local, not replicated).
    /// </summary>
    public bool WasForcedDisplacementBlocked { get; private set; }

    private CharacterBase _characterBase;
    private PlayerDownedStateNetworkController _downedState;
    private PlayerDownedRecoveryNetworkController _downedRecovery;
    private PlayerWeaponEquipmentNetworkController _equipmentController;
    private PlayerAbilityRuntimeNetworkController _abilityRuntime;
    private PlayerCombatNetworkController _combatController;
    private NetworkMatchController _matchController;
    private NetworkMatchController.MatchPhase _lastObservedPhase;

    private void Awake()
    {
        CacheDependencies();
    }

    public override void Spawned()
    {
        CacheDependencies();
        _drawCue = new AimStanceDrawCue();
        _dependenciesValid = ValidateDependencies();
        _matchController = Runner.GetComponent<NetworkMatchController>();
        _lastObservedPhase = _matchController != null
            ? _matchController.Phase
            : NetworkMatchController.MatchPhase.InProgress;

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            IsControlEnabled = _matchController == null ||
                               _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;

            FacingDirection =
                PlayerAimMath.NormalizeInitialFacing(_defaultFacingDirection);
            AimDirection = FacingDirection;
            IsAimStance = false;
            AimStanceStartTick = AimStanceDraw.NoStart;
            IsMoving = false;
            ClearKnockback();
        }
        // Restore spawns retain the copied start tick in Fusion's resumed tick domain, like aim stance.
    }

    public override void FixedUpdateNetwork()
    {
        if (!_dependenciesValid)
        {
            return;
        }

        IsMoving = false;
        IsSprinting = false;

        bool gameplayPhaseActive = _matchController == null ||
                                    _matchController.Phase == NetworkMatchController.MatchPhase.InProgress;
        if (HasStateAuthority && _matchController != null &&
            _lastObservedPhase != NetworkMatchController.MatchPhase.InProgress &&
            _matchController.Phase == NetworkMatchController.MatchPhase.InProgress)
        {
            IsControlEnabled = true;
        }

        _lastObservedPhase = _matchController != null
            ? _matchController.Phase
            : NetworkMatchController.MatchPhase.InProgress;

        bool hasInput = GetInput(out PlayerNetworkInput input);
        Vector2 moveDirection = hasInput
            ? Vector2.ClampMagnitude(input.MoveDirection, 1f)
            : Vector2.zero;

        bool isAlive = _characterBase == null || _characterBase.IsAlive;
        bool isConsuming = PlayerConsumptionGate.IsConsuming(_characterBase);
        // A Self-revive channel locks voluntary movement; the session is networked, so this is resimulation-safe.
        bool canMove = gameplayPhaseActive && IsControlEnabled && isAlive &&
            (_immobilizationEffect == null || !_immobilizationEffect.IsActive) &&
            (_stunEffect == null || !_stunEffect.IsActive) &&
            (_downedRecovery == null || !_downedRecovery.IsSelfReviveChanneling);

        if (_elevationController != null)
        {
            if (_elevationController.VerticalState == VerticalMovementState.Falling)
            {
                // Falling trajectory is owned deterministically by EntityElevationNetworkController.
                // Block all movement, facing, sprint and aim stance updates while airborne.
                IsAimStance = false;
                return;
            }

            if (_elevationController.VerticalState == VerticalMovementState.Climbing)
            {
                Vector2 climbInput = canMove ? moveDirection : Vector2.zero;
                _elevationController.TryStepClimbing(climbInput, _moveSpeed, Runner.DeltaTime);
                IsMoving = Mathf.Abs(climbInput.y) >= VerticalMovementRules.MinClimbInputThreshold;
                return;
            }
        }

        // Downed is networked state, so reading it here stays resimulation-safe.
        bool isDowned = _downedState != null && _downedState.IsDowned;
        bool isDefending = hasInput
            ? (_shieldDefenseController != null && _shieldDefenseController.CanDefend(input.Buttons))
            : (_shieldDefenseController != null && _shieldDefenseController.IsDefending);
        bool isActionExecuting = (_combatController != null &&
            (_combatController.IsExecutingWeaponAttack || _combatController.HasPendingAttackRelease ||
                (hasInput && _combatController.IsOffensiveStartRequested(input.Buttons)))) ||
            (_abilityRuntime != null && _abilityRuntime.HasActiveExecution) ||
            isConsuming ||
            isDefending ||
            PlayerManaFountainGate.IsChanneling(_characterBase);
        bool canSprintVertically = _elevationController == null || _elevationController.CanSprint;
        bool shouldSprint = canSprintVertically && ShouldSprint(in input, hasInput, moveDirection, canMove, isDowned, isActionExecuting);
        bool isSprinting = shouldSprint && CanSprint(Runner.DeltaTime);
        IsSprinting = isSprinting;
        if (HasStateAuthority && Runner.IsForward)
        {
            if (!shouldSprint) SprintRejectionReported = false;
            else if (!isSprinting && !SprintRejectionReported)
            {
                SprintRejectedSequence++;
                SprintRejectionReported = true;
            }
        }
        float consumableSpeedMultiplier = _characterBase is PlayerCharacter player
            ? player.ConsumableMovementSpeedMultiplier
            : 1f;
        float passiveSprintMultiplier = 1f;
        if (_characterBase is PlayerCharacter pc && pc.PassiveEffectsController != null)
        {
            passiveSprintMultiplier = pc.PassiveEffectsController.SprintSpeedMultiplier;
        }

        // Agilidad (Doc 25 section 8) comes from the replicated equipment, so Input and State Authority resolve the same speed.
        // An unresolved gem configuration was already reported once and gives no bonus rather than a made-up one.
        float agilityBonus = isSprinting && _equipmentController != null &&
            _equipmentController.TryGetGemEffects(out GemEffectTotals gemEffects)
            ? gemEffects.SprintSpeedBonus
            : 0f;
        float effectiveSprintMultiplier = ResolveSprintMultiplier(_sprintSpeedMultiplier, passiveSprintMultiplier, agilityBonus);

        float shieldBlockSpeedMultiplier = !isDowned && isDefending && _equipmentController != null &&
            _equipmentController.TryGetActiveShieldDefinition(out ShieldDefinition activeShield)
            ? activeShield.BlockMovementSpeedMultiplier
            : 1f;

        float effectiveSpeed = ResolveVoluntarySpeed(
            _moveSpeed,
            isSprinting,
            effectiveSprintMultiplier,
            isDowned,
            isDowned ? _downedState.DownedMovementSpeedMultiplier : 1f,
            _abilityRuntime != null ? _abilityRuntime.VoluntaryMovementSpeedMultiplier : 1f,
            consumableSpeedMultiplier * shieldBlockSpeedMultiplier);
        if (_elevationController != null)
        {
            effectiveSpeed *= _elevationController.CurrentMovementSpeedMultiplier;
        }

        if (ForcedActive && HasStateAuthority && Runner.IsForward &&
            !ForcedDisplacementMath.ShouldRemainActive(isAlive, isDowned))
        {
            EndForcedDisplacement();
        }

        // Voluntary and forced movement are different events: a forced displacement replaces voluntary input.
        bool forcedActive = ForcedActive;
        Vector2 forcedStep = forcedActive
            ? ForcedDisplacementMath.ComputeStep(ForcedDirection, ForcedSpeed, Runner.DeltaTime)
            : Vector2.zero;

        Vector2 displacement = canMove && !forcedActive
            ? moveDirection * effectiveSpeed * Runner.DeltaTime
            : Vector2.zero;
        displacement += forcedStep;

        bool knockbackWasActiveThisTick = KnockbackActive;
        if (KnockbackActive)
        {
            if (!KnockbackRules.ShouldContinue(isAlive))
            {
                if (HasStateAuthority)
                {
                    ClearKnockback();
                }
            }
            else
            {
                // First step is on the tick after acceptance. No local accumulator: safe on resimulation.
                int elapsed = (int)Runner.Tick - KnockbackStartTick;
                if (elapsed > 0)
                {
                    displacement += KnockbackRules.ComputeStep(KnockbackDirection, KnockbackDistance,
                        _knockbackCurveConfig.EvaluateProgress((elapsed - 1f) / KnockbackDurationTicks),
                        _knockbackCurveConfig.EvaluateProgress((float)elapsed / KnockbackDurationTicks));
                    if (HasStateAuthority && KnockbackRules.IsComplete(elapsed, KnockbackDurationTicks))
                    {
                        ClearKnockback();
                    }
                }
            }
        }

        Vector2 appliedDisplacement = _movementMotor.Move(displacement);
        LastAppliedDisplacement = appliedDisplacement;
        WasForcedDisplacementBlocked = forcedActive &&
            ForcedDisplacementMath.IsBlocked(forcedStep, appliedDisplacement);

        if (_elevationController != null)
        {
            _elevationController.EvaluateStructuralStairs();
            if (HasStateAuthority && knockbackWasActiveThisTick &&
                _elevationController.EvaluateKnockbackEdgeFallAuthoritative(true))
            {
                ClearKnockback();
            }
            else
            {
                _elevationController.EvaluateOpenBreakableFloorFall();
            }

            if (HasStateAuthority && Runner.IsForward && appliedDisplacement.sqrMagnitude > ValidMovementSqrThreshold)
            {
                int wearSteps = _elevationController.AccumulateWalkDistanceForWear(appliedDisplacement.magnitude);
                if (wearSteps > 0)
                {
                    var floors = NetworkBreakableFloor.Active;
                    Vector2 pos = transform.position;
                    byte floorIdx = _elevationController.FloorIndex;
                    ElevationBand band = _elevationController.EffectiveBand;
                    for (int i = 0; i < floors.Count; i++)
                    {
                        NetworkBreakableFloor bf = floors[i];
                        if (bf != null && bf.FloorIndex == floorIdx && bf.UpperBand == band && bf.ContainsPoint(pos))
                        {
                            for (int s = 0; s < wearSteps; s++)
                            {
                                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.StepEquivalent);
                            }
                            break;
                        }
                    }
                }
            }
        }

        if (appliedDisplacement.sqrMagnitude > ValidMovementSqrThreshold)
        {
            IsMoving = true;

            // Doc 24 §9.1 / CA-11: Emit throttled Walk (20) or Sprint (40) gameplay noise on State Authority.
            if (HasStateAuthority && Runner != null && Runner.IsForward)
            {
                if (_entityRegistry == null) _entityRegistry = Runner.GetComponent<EntityRegistry>();
                int tick = Runner.Tick;
                if (_entityRegistry != null && tick - _lastFootstepNoiseTick >= FootstepNoiseCooldownTicks)
                {
                    _lastFootstepNoiseTick = tick;
                    NoiseEventKind kind = IsSprinting ? NoiseEventKind.Sprint : NoiseEventKind.Walk;
                    ElevationConfig elevCfg = _elevationController != null ? _elevationController.Config : null;
                    byte floorIdx = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
                    ElevationBand band = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
                    float intensity = NoisePerceptionRules.ResolveDefaultIntensity(kind, elevCfg);
                    _entityRegistry.NoiseRegistry.EmitNoise(new NoiseEvent(
                        floorIdx, band, transform.position, intensity, kind, tick));
                }
            }
        }

        bool aimStanceAccepted = hasInput && PlayerAimStanceRules.IsAccepted(
            input.Buttons.IsSet(PlayerInputButton.SecondaryAction),
            WeaponAllowsAimStance(),
            gameplayPhaseActive,
            isAlive,
            isDowned,
            HasActiveShield());
        aimStanceAccepted &= !isConsuming && (_stunEffect == null || !_stunEffect.IsActive);
        AimStanceStartTick = AimStanceDraw.NextStartTick(AimStanceStartTick, aimStanceAccepted, (int)Runner.Tick);
        IsAimStance = aimStanceAccepted;

        // Combat consumes FacingDirection later in this simulation tick. Locomotion
        // supplies the default facing, while contextual actions may override it from
        // the cursor using the motor's final position as their canonical origin.
        if (gameplayPhaseActive && hasInput && isAlive)
        {
            bool isDefenseAccepted = _shieldDefenseController != null &&
                _shieldDefenseController.CanDefend(input.Buttons);
            FacingDirection = ResolveFacingDirection(
                in input,
                moveDirection,
                (Vector2)transform.position,
                FacingDirection,
                isDefenseAccepted,
                aimStanceAccepted,
                _equipmentController != null &&
                _equipmentController.GetWeaponCatalogIndexPlusOne(_equipmentController.GetActiveHandSlot(true)) > 0);
            AimDirection = PlayerAimMath.ResolveAimDirection(
                in input,
                (Vector2)transform.position,
                AimDirection);
        }
    }

    public override void Render()
    {
        bool active = TryGetAimStanceElapsedSeconds(out float elapsed);
        if (!active)
        {
            _drawCue.Observe(false, AimStanceDraw.NoStart, 0f, 0f);
            return;
        }
        if (_equipmentController == null ||
            !_equipmentController.TryGetEquippedDefinition(out LootDefinition loot) ||
            !PlayerAimStanceRules.WeaponAllows(loot.WeaponDefinition) ||
            !AttackTiming.TryGetReleaseTick(AimStanceStartTick, loot.WeaponDefinition.AimStanceDrawSeconds,
                Runner.DeltaTime, out int drawnTick))
            return;

        // Match the fully-drawn tick boundary, but observe it on the existing shared render clock.
        float drawSeconds = (drawnTick - AimStanceStartTick) * Runner.DeltaTime;
        if (_drawCue.Observe(true, AimStanceStartTick, elapsed, drawSeconds))
            AimStanceDrawCompleted?.Invoke();
    }

    /// <summary>Whether the held aim stance has been drawn for the weapon's draw time as of the given tick.</summary>
    public bool IsAimStanceFullyDrawn(int tick, float drawSeconds) =>
        IsAimStance && AimStanceDraw.IsFullyDrawn(tick, AimStanceStartTick, drawSeconds, Runner.DeltaTime);

    /// <summary>
    /// Seconds the held aim stance has been drawn on the render timeline, for presentation on any peer.
    /// </summary>
    public bool TryGetAimStanceElapsedSeconds(out float seconds)
    {
        seconds = 0f;
        if (Runner == null || !Runner.IsRunning || Object == null || !Object.IsValid || !IsAimStance ||
            AimStanceStartTick < 0)
        {
            return false;
        }

        double renderTime = HasStateAuthority ? Runner.LocalRenderTime : Runner.RemoteRenderTime;
        seconds = Mathf.Max(0f, AttackTiming.ElapsedSeconds(renderTime, AimStanceStartTick, Runner.DeltaTime));
        return true;
    }

    /// <summary>
    /// Reads the replicated knockback counter for presentation on any peer. Returns false until the object is
    /// spawned and valid, so observers can establish a baseline instead of replaying earlier knockbacks.
    /// </summary>
    public bool TryGetKnockbackSequence(out int sequence)
    {
        sequence = 0;
        if (Runner == null || !Runner.IsRunning || Object == null || !Object.IsValid)
        {
            return false;
        }

        sequence = KnockbackSequence;
        return true;
    }

    public bool TrySetControlEnabled(bool enabled)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        IsControlEnabled = enabled;
        return true;
    }

    /// <summary>
    /// Starts or strictly replaces effective-PE travel along positive direction. Without authority,
    /// KeptActive means no mutation (not absorption); only Started/Replaced confirms application.
    /// </summary>
    public KnockbackDecision TryApplyKnockback(Vector2 direction, float effectivePower, bool wasEligibleAtImpact)
    {
        if (!HasStateAuthority)
        {
            return KnockbackDecision.KeptActive;
        }
        if (!PlayerAimMath.TryNormalizeDirection(direction, out Vector2 normalizedDirection))
        {
            return KnockbackDecision.Absorbed;
        }

        KnockbackDecision decision = KnockbackRules.Resolve(
            wasEligibleAtImpact, effectivePower, KnockbackActive, KnockbackEffectivePower);
        if (decision != KnockbackDecision.Started && decision != KnockbackDecision.Replaced)
        {
            return decision;
        }
        if (!_dependenciesValid || _knockbackCurveConfig == null ||
            !_knockbackCurveConfig.TryResolveProfile(effectivePower, Runner.DeltaTime, out float distance, out int durationTicks))
        {
            return KnockbackDecision.KeptActive;
        }

        KnockbackDirection = normalizedDirection;
        KnockbackEffectivePower = effectivePower;
        KnockbackDistance = distance * ResolveStabilityDisplacementFactor();
        KnockbackStartTick = (int)Runner.Tick;
        KnockbackDurationTicks = durationTicks;
        KnockbackActive = true;
        KnockbackSequence++;
        if (_abilityRuntime != null)
        {
            _abilityRuntime.InterruptActiveExecutions(AbilityExecutionStopReason.Knockback);
        }
        return decision;
    }

    /// <summary>
    /// Estabilidad (Doc 25 section 9): the share of the resolved displacement the avatar still travels. It scales the distance only,
    /// after the effective PE is resolved, so PE, RE and the replacement comparison are untouched. Derived from the replicated
    /// equipment, so it is repeatable under resimulation. Without the gem, or when the gem configuration cannot be resolved (already
    /// reported once by the equipment controller), the displacement is unchanged: a knockback never fails because of a gem.
    /// </summary>
    private float ResolveStabilityDisplacementFactor() =>
        _equipmentController != null && _equipmentController.TryGetGemEffects(out GemEffectTotals gemEffects)
            ? GemEffectRules.KnockbackDisplacementFactor(gemEffects.StabilityReduction)
            : 1f;

    private void ClearKnockback()
    {
        KnockbackActive = false;
        KnockbackDirection = Vector2.zero;
        KnockbackEffectivePower = 0f;
        KnockbackDistance = 0f;
        KnockbackStartTick = 0;
        KnockbackDurationTicks = 0;
    }

    /// <summary>
    /// Starts a forced displacement along <paramref name="direction"/> at <paramref name="speed"/> until
    /// <see cref="EndForcedDisplacement"/>. State Authority and forward simulation only; rejects an invalid
    /// request or one while another is active. Voluntary input is suppressed while active; knockback still adds.
    /// </summary>
    public bool TryBeginForcedDisplacement(Vector2 direction, float speed)
    {
        if (!HasStateAuthority || Runner == null || !Runner.IsForward || ForcedActive ||
            !ForcedDisplacementMath.TryValidate(direction, speed, out Vector2 normalizedDirection))
        {
            return false;
        }

        ForcedDirection = normalizedDirection;
        ForcedSpeed = speed;
        ForcedActive = true;
        return true;
    }

    /// <summary>Ends the forced displacement. State Authority and forward simulation only; idempotent.</summary>
    public void EndForcedDisplacement()
    {
        if (!HasStateAuthority || Runner == null || !Runner.IsForward)
        {
            return;
        }

        ForcedActive = false;
        ForcedDirection = Vector2.zero;
        ForcedSpeed = 0f;
        WasForcedDisplacementBlocked = false;
    }

    // Attack, Interact and an accepted shield defense aim at the cursor while held. The secondary
    // action alone never does: without a defendable shield it keeps the locomotion facing.
    internal static Vector2 ResolveFacingDirection(
        in PlayerNetworkInput input,
        Vector2 moveDirection,
        Vector2 finalPosition,
        Vector2 previousFacing,
        bool isDefenseAccepted = false,
        bool isAimStanceAccepted = false,
        bool hasOffHandWeapon = false)
    {
        Vector2 resolvedFacing = previousFacing;
        if (PlayerAimMath.TryNormalizeDirection(moveDirection, out Vector2 movementFacing))
        {
            resolvedFacing = movementFacing;
        }

        bool hasContextualFacingIntent =
            input.Buttons.IsSet(PlayerInputButton.PrimaryAttack) ||
            input.Buttons.IsSet(PlayerInputButton.Interact) ||
            (hasOffHandWeapon && input.Buttons.IsSet(PlayerInputButton.SecondaryAction)) ||
            isDefenseAccepted ||
            isAimStanceAccepted;
        if (hasContextualFacingIntent &&
            PlayerAimMath.TryResolveDirection(
                finalPosition,
                input.AimWorldPosition,
                out Vector2 contextualFacing))
        {
            resolvedFacing = contextualFacing;
        }

        return resolvedFacing;
    }

    /// <summary>
    /// Resolves the sprint speed multiplier: the base sprint multiplier, the treasure passive multiplier (Void Bell) and
    /// Agilidad (Doc 25 section 8, already summed between gems and capped), which scales the resulting sprint speed by
    /// <c>1 + bonus</c>. The factors are independent sources and compose multiplicatively; the walking speed never uses it.
    /// A negative or non-numeric bonus counts as no bonus.
    /// </summary>
    internal static float ResolveSprintMultiplier(float baseMultiplier, float passiveMultiplier, float agilityBonus)
    {
        float bonus = float.IsNaN(agilityBonus) || agilityBonus < 0f ? 0f : agilityBonus;
        return baseMultiplier * passiveMultiplier * (1f + bonus);
    }

    internal static bool ShouldSprint(
        in PlayerNetworkInput input,
        bool hasInput,
        Vector2 moveDirection,
        bool canMove,
        bool isDowned = false,
        bool isActionExecuting = false)
    {
        return hasInput && canMove && !isDowned && !isActionExecuting &&
               moveDirection.sqrMagnitude > ValidMovementSqrThreshold &&
               input.Buttons.IsSet(PlayerInputButton.Sprint);
    }

    /// <summary>
    /// Resolves voluntary locomotion speed. Downed players move at a reduced speed and never sprint.
    /// Knockback is composed separately and is unaffected.
    /// </summary>
    internal static float ResolveVoluntarySpeed(
        float moveSpeed,
        bool isSprinting,
        float sprintSpeedMultiplier,
        bool isDowned,
        float downedSpeedMultiplier,
        float abilitySpeedMultiplier = 1f)
    {
        return ResolveVoluntarySpeed(
            moveSpeed,
            isSprinting,
            sprintSpeedMultiplier,
            isDowned,
            downedSpeedMultiplier,
            abilitySpeedMultiplier,
            1f);
    }

    internal static float ResolveVoluntarySpeed(
        float moveSpeed,
        bool isSprinting,
        float sprintSpeedMultiplier,
        bool isDowned,
        float downedSpeedMultiplier,
        float abilitySpeedMultiplier,
        float consumableSpeedMultiplier)
    {
        float voluntarySpeed = isDowned ? moveSpeed * downedSpeedMultiplier :
            isSprinting ? moveSpeed * sprintSpeedMultiplier : moveSpeed;
        return voluntarySpeed * abilitySpeedMultiplier * consumableSpeedMultiplier;
    }

    private bool WeaponAllowsAimStance()
    {
        return _equipmentController != null &&
            _equipmentController.TryGetEquippedDefinition(out LootDefinition loot) &&
            PlayerAimStanceRules.WeaponAllows(loot.WeaponDefinition);
    }

    private bool HasActiveShield()
    {
        return _equipmentController != null && _equipmentController.TryGetActiveShieldDefinition(out _);
    }

    private bool CanSprint(float deltaTime)
    {
        return _staminaController != null &&
               _staminaController.TrySpendContinuous(_sprintStaminaCostPerSecond * deltaTime);
    }

    private void CacheDependencies()
    {
        _immobilizationEffect = GetComponent<PlayerImmobilizationNetworkEffect>();
        _stunEffect = GetComponent<PlayerStunNetworkEffect>();
        _elevationController = GetComponent<EntityElevationNetworkController>();
        if (_movementMotor == null)
        {
            _movementMotor =
                GetComponent<Kinematic2DMovementMotor>();
        }

        if (_characterBase == null)
        {
            _characterBase = GetComponent<CharacterBase>();
        }

        if (_staminaController == null)
        {
            _staminaController = GetComponent<PlayerStaminaNetworkController>();
        }

        if (_downedState == null)
        {
            _downedState = GetComponent<PlayerDownedStateNetworkController>();
        }

        if (_downedRecovery == null)
        {
            _downedRecovery = GetComponent<PlayerDownedRecoveryNetworkController>();
        }

        if (_shieldDefenseController == null)
        {
            _shieldDefenseController = GetComponent<PlayerShieldDefenseNetworkController>();
        }

        if (_equipmentController == null)
        {
            _equipmentController = GetComponent<PlayerWeaponEquipmentNetworkController>();
        }

        if (_abilityRuntime == null)
        {
            _abilityRuntime = GetComponent<PlayerAbilityRuntimeNetworkController>();
        }

        if (_combatController == null)
        {
            _combatController = GetComponent<PlayerCombatNetworkController>();
        }
    }

    private bool ValidateDependencies()
    {
        if (_movementMotor == null)
        {
            Debug.LogError($"{nameof(PlayerMovementNetworkController)} requires {nameof(Kinematic2DMovementMotor)}.", this);
            return false;
        }
        if (_knockbackCurveConfig == null)
        {
            Debug.LogError($"{nameof(PlayerMovementNetworkController)} requires a {nameof(KnockbackCurveConfig)}.", this);
            return false;
        }
        if (!_knockbackCurveConfig.TryValidate(out string error))
        {
            Debug.LogError($"{nameof(PlayerMovementNetworkController)} has invalid knockback configuration: {error}", this);
            return false;
        }
        return true;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        _moveSpeed = Mathf.Max(0f, _moveSpeed);
        _sprintSpeedMultiplier = Mathf.Max(1f, _sprintSpeedMultiplier);
        _sprintStaminaCostPerSecond = Mathf.Max(0f, _sprintStaminaCostPerSecond);

        if (_movementMotor == null)
        {
            _movementMotor =
                GetComponent<Kinematic2DMovementMotor>();
        }
    }
#endif
}

/// <summary>
/// Deterministic, allocation-free rules for the forced displacement hook (fixed direction and speed
/// imposed by an ability). It owns no duration: the caller ends the displacement explicitly.
/// </summary>
internal static class ForcedDisplacementMath
{
    /// <summary>Forward shortfall (world units) below which a forced step counts as fully applied.</summary>
    internal const float BlockedEpsilon = 0.0001f;

    /// <summary>
    /// Validates a request and normalizes its direction. Rejects zero or non-finite directions and
    /// non-positive or non-finite speeds.
    /// </summary>
    internal static bool TryValidate(Vector2 direction, float speed, out Vector2 normalizedDirection)
    {
        normalizedDirection = Vector2.zero;

        if (float.IsNaN(speed) || float.IsInfinity(speed) || speed <= 0f)
        {
            return false;
        }

        return PlayerAimMath.TryNormalizeDirection(direction, out normalizedDirection);
    }

    internal static Vector2 ComputeStep(Vector2 direction, float speed, float deltaTime)
    {
        return direction * (speed * deltaTime);
    }

    /// <summary>
    /// A forced step is blocked when the motor advanced the avatar along the requested direction by less
    /// than requested. Sliding along a surface gives no forward progress, so it counts as blocked.
    /// </summary>
    internal static bool IsBlocked(Vector2 requestedStep, Vector2 appliedDisplacement)
    {
        float requestedLength = requestedStep.magnitude;
        if (requestedLength <= BlockedEpsilon)
        {
            return false;
        }

        float forwardProgress = Vector2.Dot(appliedDisplacement, requestedStep / requestedLength);
        return requestedLength - forwardProgress > BlockedEpsilon;
    }

    internal static bool ShouldRemainActive(bool isAlive, bool isDowned)
    {
        return isAlive && !isDowned;
    }
}

/// <summary>
/// Provides deterministic, allocation-free aim direction calculations for player simulation.
/// </summary>
internal static class PlayerAimMath
{
    internal const float MinimumDirectionSqrMagnitude = 0.0001f;

    /// <summary>
    /// Resolves a normalized direction from a simulated origin to an aim world position.
    /// </summary>
    internal static bool TryResolveDirection(
        Vector2 origin,
        Vector2 aimWorldPosition,
        out Vector2 direction)
    {
        direction = Vector2.zero;

        if (!IsFinite(origin) || !IsFinite(aimWorldPosition))
        {
            return false;
        }

        Vector2 delta = aimWorldPosition - origin;
        return TryNormalizeDirection(delta, out direction);
    }

    /// <summary>
    /// Resolves the continuous aim from the input cursor. A zero cursor is the "no aim" sentinel
    /// (suppressed input or missing camera), so the previous aim is kept.
    /// </summary>
    internal static Vector2 ResolveAimDirection(
        in PlayerNetworkInput input,
        Vector2 finalPosition,
        Vector2 previousAim)
    {
        if (input.AimWorldPosition == Vector2.zero)
        {
            return previousAim;
        }

        return TryResolveDirection(finalPosition, input.AimWorldPosition, out Vector2 aim)
            ? aim
            : previousAim;
    }

    /// <summary>
    /// Chooses the committed attack direction. Ranged attacks follow the continuous aim and fall back to
    /// the locomotion facing when the aim is unrestored or legacy (near zero); melee always uses facing.
    /// </summary>
    internal static bool TryResolveAttackDirection(
        bool isRanged,
        Vector2 facingDirection,
        Vector2 aimDirection,
        out Vector2 direction)
    {
        if (isRanged && TryNormalizeDirection(aimDirection, out direction))
        {
            return true;
        }

        return TryNormalizeDirection(facingDirection, out direction);
    }

    /// <summary>
    /// Validates and normalizes a direction without applying any fallback.
    /// </summary>
    internal static bool TryNormalizeDirection(Vector2 value, out Vector2 direction)
    {
        direction = Vector2.zero;

        if (!IsFinite(value))
        {
            return false;
        }

        float sqrMagnitude = value.sqrMagnitude;
        if (!IsFinite(sqrMagnitude) ||
            sqrMagnitude < MinimumDirectionSqrMagnitude)
        {
            return false;
        }

        Vector2 normalizedDirection = value.normalized;
        if (!IsFinite(normalizedDirection))
        {
            return false;
        }

        direction = normalizedDirection;
        return true;
    }

    /// <summary>
    /// Normalizes configured initial facing and supplies the supported final fallback.
    /// </summary>
    internal static Vector2 NormalizeInitialFacing(Vector2 configuredFacing)
    {
        return TryNormalizeDirection(configuredFacing, out Vector2 normalizedFacing)
            ? normalizedFacing
            : Vector2.down;
    }

    private static bool IsFinite(Vector2 value)
    {
        return IsFinite(value.x) && IsFinite(value.y);
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }
}

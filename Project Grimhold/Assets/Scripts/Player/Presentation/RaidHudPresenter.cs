using Fusion;
using UnityEngine;

/// <summary>
/// Projects the Input Authority player's replicated raid state into the local HUD.
/// It observes cached gameplay components, performs section-level dirty checking,
/// and never changes simulation or network state.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidHudPresenter : MonoBehaviour
{
    [SerializeField]
    private RaidHudView _view;

    [SerializeField] private RaidStatusFeedbackView _statusFeedbackView;
    private EmpowerNetworkEffect _empowerEffect;
    private PurificationNetworkEffect _purificationEffect;
    private PlayerImmobilizationNetworkEffect _immobilizationEffect;
    private PlayerInputReader _feedbackInputReader;
    private PlayerMovementNetworkController _feedbackMovement;
    private PlayerConsumableNetworkController _feedbackConsumable;
    private PlayerLootDropNetworkController _feedbackDropController;
    private bool _hasSprintRejectionBaseline;
    private int _observedSprintRejectedSequence;


    private PlayerCharacter _character;
    private PlayerStaminaNetworkController _staminaController;
    private PlayerManaNetworkController _manaController;
    private PlayerCombatNetworkController _combatController;
    private PlayerWeaponEquipmentNetworkController _weaponEquipmentController;
    private PlayerExtractionController _extractionController;
    private PlayerExtractionProgressController _extractionProgressController;
    private ExtractionSanctuaryAssignmentService _assignmentService;
    private EntityRegistry _entityRegistry;

    [SerializeField]
    [Min(0f)]
    private float _cancellationFeedbackDuration = 1.25f;

    private bool _isBound;

    private bool _hasHealthState;
    private float _observedHealth;
    private float _observedMaxHealth;
    private bool _observedDefeated;

    private bool _hasStaminaState;
    private float _observedCurrentStamina;
    private float _observedMaximumStamina;
    private bool _observedExhausted;

    private bool _hasManaState;
    private float _observedCurrentMana;
    private float _observedMaximumMana;

    private bool _hasCombatState;
    private bool _observedAttackAvailable;
    private WeaponReloadPhase _observedReloadPhase;
    private float _observedCooldownDuration;
    private float _observedCooldownRemaining;
    private float _observedCooldownFill;
    private Sprite _observedWeaponIcon;

    private enum RitualStatusKind
    {
        Unavailable,
        Extracted,
        Countdown,
        Cancelled,
        RitualBlocked,
        RitualCompleted,
        RitualInProgress,
        RitualCancelled,
    }

    private bool _hasExtractionState;
    private ExtractionState _observedExtractionState;
    private float _cancellationFeedbackUntil;

    private bool _hasRitualStatus;
    private RitualStatusKind _observedRitualStatus;
    private float _observedRitualStatusSeconds;

    private bool _hasQuotaState;
    private int _observedQuotaProgress;
    private int _observedQuotaTarget;
    private bool _observedQuotaComplete;

    private bool _hasProgressState;
    private int _observedProgressCurrent;
    private int _observedProgressQuota;

    private bool _hasSanctuaryState;
    private int _observedSanctuaryPresentCount;
    private int _observedSanctuaryRequiredCount;

    private int _observedCountdownPresentCount;
    private int _observedCountdownRequiredCount;
    private TeamExtractionCancelReason _observedExtractionReason;
    private string _observedExtractionReasonMember;

    /// <summary>
    /// Binds the local presentation to the current Input Authority player's sources.
    /// Missing runtime sources degrade their own section without affecting gameplay.
    /// </summary>
    /// <param name="extractionController">
    /// Existing network component that supplies the confirmed local extraction snapshot.
    /// </param>
    public void Bind(
        PlayerCharacter character,
        PlayerStaminaNetworkController staminaController,
        PlayerCombatNetworkController combatController,
        PlayerWeaponEquipmentNetworkController weaponEquipmentController,
        PlayerExtractionController extractionController,
        PlayerExtractionProgressController extractionProgressController,
        ExtractionSanctuaryAssignmentService assignmentService,
        EntityRegistry entityRegistry)
    {
        Bind(
            character,
            staminaController,
            null,
            combatController,
            weaponEquipmentController,
            extractionController,
            extractionProgressController,
            assignmentService,
            entityRegistry);
    }

    /// <summary>
    /// Binds the local presentation including the expedition-local Mana source.
    /// A null or invalid Mana controller only degrades the Mana section.
    /// </summary>
    public void Bind(
        PlayerCharacter character,
        PlayerStaminaNetworkController staminaController,
        PlayerManaNetworkController manaController,
        PlayerCombatNetworkController combatController,
        PlayerWeaponEquipmentNetworkController weaponEquipmentController,
        PlayerExtractionController extractionController,
        PlayerExtractionProgressController extractionProgressController,
        ExtractionSanctuaryAssignmentService assignmentService,
        EntityRegistry entityRegistry)
    {
        Unbind();

        _character = character;
        _staminaController = staminaController;
        _manaController = manaController;
        _combatController = combatController;
        _weaponEquipmentController = weaponEquipmentController;
        _extractionController = extractionController;
        _extractionProgressController = extractionProgressController;
        _assignmentService = assignmentService;
        _entityRegistry = entityRegistry;
        _isBound = true;
        ResetObservedState();
        _view?.Clear();
        RefreshAll();
    }

    /// <summary>
    /// Backwards-compatible binding overload for presentation tests and callers that only
    /// provide the original HUD sources.
    /// </summary>
    public void Bind(
        PlayerCharacter character,
        PlayerCombatNetworkController combatController,
        PlayerExtractionController extractionController)
    {
        Bind(character, null, combatController, null, extractionController, null, null, null);
    }

    /// <summary>
    /// Backwards-compatible binding overload for callers that already provide the
    /// extended extraction and assignment sources but predate weapon presentation.
    /// </summary>
    public void Bind(
        PlayerCharacter character,
        PlayerCombatNetworkController combatController,
        PlayerExtractionController extractionController,
        PlayerExtractionProgressController extractionProgressController,
        ExtractionSanctuaryAssignmentService assignmentService,
        EntityRegistry entityRegistry)
    {
        Bind(
            character,
            null,
            combatController,
            null,
            extractionController,
            extractionProgressController,
            assignmentService,
            entityRegistry);
    }

    /// <summary>
    /// Clears all local references, pending reads and visual state.
    /// </summary>
    public void Unbind()
    {
        if (_statusFeedbackView != null)
        {
            _statusFeedbackView.SwitchRequested -= OnSwitchRequested;
            _statusFeedbackView.Clear();
        }
        _empowerEffect = null;
        _purificationEffect = null;
        _immobilizationEffect = null;
        _feedbackInputReader = null;
        if (_feedbackConsumable != null)
        {
            _feedbackConsumable.ConsumeConfirmed -= OnConsumeConfirmed;
            _feedbackConsumable.ConsumeRejected -= OnConsumeRejected;
            _feedbackConsumable.RuneCompassActivated -= OnRuneCompassActivated;
            _feedbackConsumable.ArcaneDetectorActivated -= OnArcaneDetectorActivated;
        }
        _feedbackConsumable = null;
        if (_feedbackDropController != null)
        {
            _feedbackDropController.ItemsDislodgedNotice -= ShowRejectionNotice;
            _feedbackDropController = null;
        }
        _feedbackMovement = null;
        _hasSprintRejectionBaseline = false;
        _character = null;
        _staminaController = null;
        _manaController = null;
        _combatController = null;
        _weaponEquipmentController = null;
        _extractionController = null;
        _extractionProgressController = null;
        _assignmentService = null;
        _entityRegistry = null;
        _isBound = false;
        ResetObservedState();
        _view?.Clear();
    }

    private void OnEnable()
    {
        if (!_isBound)
        {
            return;
        }

        ResetObservedState();
        RefreshAll();
    }

    private void OnDisable()
    {
        ResetObservedState();
        _view?.Clear();
        _statusFeedbackView?.Clear();
        _hasSprintRejectionBaseline = false;
    }

    public void BindStatusFeedback(EmpowerNetworkEffect empower, PurificationNetworkEffect purification,
        PlayerImmobilizationNetworkEffect immobilization, PlayerMovementNetworkController movement,
        PlayerConsumableNetworkController consumable)
    {
        if (_feedbackConsumable != null)
        {
            _feedbackConsumable.ConsumeConfirmed -= OnConsumeConfirmed;
            _feedbackConsumable.ConsumeRejected -= OnConsumeRejected;
            _feedbackConsumable.RuneCompassActivated -= OnRuneCompassActivated;
            _feedbackConsumable.ArcaneDetectorActivated -= OnArcaneDetectorActivated;
        }
        _feedbackMovement = movement;
        _hasSprintRejectionBaseline = false;
        _feedbackConsumable = consumable;
        if (_feedbackConsumable != null)
        {
            _feedbackConsumable.ConsumeConfirmed += OnConsumeConfirmed;
            _feedbackConsumable.ConsumeRejected += OnConsumeRejected;
            _feedbackConsumable.RuneCompassActivated += OnRuneCompassActivated;
            _feedbackConsumable.ArcaneDetectorActivated += OnArcaneDetectorActivated;
        }
        if (empower == null || purification == null || immobilization == null || movement == null || consumable == null)
            Debug.LogError($"{nameof(RaidHudPresenter)} has missing serialized status feedback sources.", this);
        _empowerEffect = empower;
        _purificationEffect = purification;
        _immobilizationEffect = immobilization;
        if (_statusFeedbackView != null)
        {
            _statusFeedbackView.SwitchRequested -= OnSwitchRequested;
            _statusFeedbackView.SwitchRequested += OnSwitchRequested;
            _statusFeedbackView.Clear();
        }
        else
        {
            Debug.LogError($"{nameof(RaidHudPresenter)} requires its serialized status feedback view.", this);
        }
    }

    public void BindDislodgeFeedback(PlayerLootDropNetworkController dropController)
    {
        if (_feedbackDropController != null)
        {
            _feedbackDropController.ItemsDislodgedNotice -= ShowRejectionNotice;
        }

        _feedbackDropController = dropController;
        if (_feedbackDropController != null)
        {
            _feedbackDropController.ItemsDislodgedNotice += ShowRejectionNotice;
        }
    }

    public void SetFeedbackInputReader(PlayerInputReader reader) => _feedbackInputReader = reader;
    public void ShowNotice(string message) => _statusFeedbackView?.ShowNotice(message);

    /// <summary>A notice that reports something that did not happen (a rejected socketing or Altar request): same channel, Negative colour role.</summary>
    public void ShowRejectionNotice(string message) => _statusFeedbackView?.ShowNotice(message, negative: true);
    public void ShowInsufficientSprintFeedback() => _view?.PulseInsufficientStamina();

    private void OnConsumeConfirmed(LootId lootId)
    {
        if (lootId == PlayerConsumableNetworkController.RuneCompassId ||
            lootId == PlayerConsumableNetworkController.ArcaneDetectorId)
        {
            return;
        }
        if (lootId == PlayerConsumableNetworkController.PortableLadderId)
        {
            ShowNotice("Escalera portátil instalada.");
            return;
        }
        if (lootId == PlayerConsumableNetworkController.RopeId)
        {
            ShowNotice("Soga instalada.");
            return;
        }

        ShowNotice("Item used.");
    }

    private void OnConsumeRejected(ConsumableFailureReason reason) => ShowNotice(reason switch
    {
        ConsumableFailureReason.TargetDead => "You are defeated.",
        ConsumableFailureReason.Downed => "You are downed.",
        ConsumableFailureReason.Stunned => "You are stunned.",
        ConsumableFailureReason.HealthFull => "Health is already full.",
        ConsumableFailureReason.ManaFull => "Mana is already full.",
        ConsumableFailureReason.InsufficientAmount => "No items available.",
        ConsumableFailureReason.AbilityInProgress => "An ability is in progress.",
        ConsumableFailureReason.ConsumptionInProgress => "Already using an item.",
        ConsumableFailureReason.Interrupted => "Item use interrupted.",
        ConsumableFailureReason.TargetUnavailable => "Cannot use an item now.",
        ConsumableFailureReason.CooldownActive => "Item is on cooldown.",
        _ => "Item could not be used."
    });

    private void OnRuneCompassActivated(CardinalDirection direction, float duration)
    {
        if (direction != CardinalDirection.None)
        {
            ShowNotice($"Brújula Rúnica: Santuario hacia el {CardinalDirectionHelper.GetLocalizedName(direction)} ({CardinalDirectionHelper.GetAbbreviation(direction)})");
        }
        else
        {
            ShowNotice("Brújula Rúnica: No se detectaron santuarios en la zona.");
        }
    }

    private void OnArcaneDetectorActivated(int detectedCount, float duration)
    {
        ShowNotice(detectedCount > 0
            ? $"Detector Arcano: Se detectaron {detectedCount} elementos arcanos cercanos."
            : "Detector Arcano: No se detectaron elementos arcanos en 10m.");
    }

    private void OnSwitchRequested()
    {
        if (!_isBound || _weaponEquipmentController == null || _feedbackInputReader == null) return;
        WeaponSetSlot target = _weaponEquipmentController.ActiveWeaponSetSlot == WeaponSetSlot.SetA
            ? WeaponSetSlot.SetB : WeaponSetSlot.SetA;
        _feedbackInputReader.TryRequestWeaponSet(target);
    }

    private void RefreshStatusFeedback()
    {
        if (IsSpawned(_feedbackMovement))
        {
            int sequence = _feedbackMovement.SprintRejectedSequence;
            if (_hasSprintRejectionBaseline && sequence != _observedSprintRejectedSequence)
                ShowInsufficientSprintFeedback();
            _observedSprintRejectedSequence = sequence;
            _hasSprintRejectionBaseline = true;
        }
        else _hasSprintRejectionBaseline = false;
        if (_statusFeedbackView == null) return;
        if (IsSpawned(_weaponEquipmentController))
        {
            _statusFeedbackView.PresentWeaponSet(_weaponEquipmentController.ActiveWeaponSetSlot,
                _feedbackInputReader != null && !_feedbackInputReader.IsGameplayInputSuppressed &&
                IsSpawned(_character) && _character.IsAlive && !_character.IsDowned);
        }
        else _statusFeedbackView.Clear();
        _statusFeedbackView.PresentEffects(
            _empowerEffect != null && _empowerEffect.IsActive,
            _purificationEffect != null && _purificationEffect.IsProtectedFromPurifiableStates,
            _immobilizationEffect != null && _immobilizationEffect.IsActive);
    }

    private void OnDestroy()
    {
        Unbind();
    }

    private void Update()
    {
        if (!_isBound)
        {
            return;
        }

        RefreshStatusFeedback();
        RefreshHealth();
        RefreshStamina();
        RefreshMana();
        RefreshCombat();
        RefreshExtraction();
    }

    private void RefreshAll()
    {
        RefreshStatusFeedback();
        RefreshHealth();
        RefreshStamina();
        RefreshMana();
        RefreshCombat();
        RefreshExtraction();
    }

    private void RefreshHealth()
    {
        if (!IsSpawned(_character))
        {
            if (_hasHealthState)
            {
                _hasHealthState = false;
                _view?.ClearHealth();
                _view?.PresentDefeated(false);
            }
            return;
        }

        float health = _character.Health;
        float maxHealth = _character.MaxHealth;
        bool defeated = !_character.IsAlive;
        if (_hasHealthState &&
            Mathf.Approximately(_observedHealth, health) &&
            Mathf.Approximately(_observedMaxHealth, maxHealth) &&
            _observedDefeated == defeated)
        {
            return;
        }

        _hasHealthState = true;
        _observedHealth = health;
        _observedMaxHealth = maxHealth;
        _observedDefeated = defeated;
        _view?.PresentHealth(health, maxHealth);
        _view?.PresentDefeated(defeated);
    }

    private void RefreshStamina()
    {
        if (!IsSpawned(_staminaController) ||
            !_staminaController.TryGetMaximumStamina(out float maximumStamina))
        {
            if (_hasStaminaState)
            {
                _hasStaminaState = false;
                _view?.ClearStamina();
            }

            return;
        }

        float currentStamina = _staminaController.CurrentStamina;
        bool isExhausted = _staminaController.IsExhausted;
        if (_hasStaminaState &&
            Mathf.Approximately(_observedCurrentStamina, currentStamina) &&
            Mathf.Approximately(_observedMaximumStamina, maximumStamina) &&
            _observedExhausted == isExhausted)
        {
            return;
        }

        _hasStaminaState = true;
        _observedCurrentStamina = currentStamina;
        _observedMaximumStamina = maximumStamina;
        _observedExhausted = isExhausted;
        _view?.PresentStamina(currentStamina, maximumStamina, isExhausted);
    }

    private void RefreshMana()
    {
        float maximumMana = 0f;
        bool hasMana = IsSpawned(_manaController) &&
            _manaController.IsInitialized &&
            _manaController.TryGetMaximumMana(out maximumMana);
        RefreshManaSection(hasMana, hasMana ? _manaController.CurrentMana : 0f, maximumMana);
    }

    private void RefreshManaSection(bool hasMana, float currentMana, float maximumMana)
    {
        if (!hasMana)
        {
            if (_hasManaState)
            {
                _hasManaState = false;
                _view?.ClearMana();
            }

            return;
        }

        if (_hasManaState &&
            Mathf.Approximately(_observedCurrentMana, currentMana) &&
            Mathf.Approximately(_observedMaximumMana, maximumMana))
        {
            return;
        }

        _hasManaState = true;
        _observedCurrentMana = currentMana;
        _observedMaximumMana = maximumMana;
        _view?.PresentMana(currentMana, maximumMana);
    }

    private void RefreshCombat()
    {
        if (_combatController == null ||
            !_combatController.TryGetPrimaryAttackStatus(out PrimaryAttackStatus status))
        {
            if (_hasCombatState)
            {
                _hasCombatState = false;
                _observedWeaponIcon = null;
                _view?.ClearAttack();
            }
            return;
        }

        float duration = SanitizeDuration(status.CooldownDurationSeconds);
        float remaining = SanitizeRemainingTime(status.CooldownRemainingSeconds);
        float fill = NormalizeCooldown(duration, remaining);
        // The reload replaces the Shot Interval on the shared radial: it can outlive it after an interruption.
        _combatController.TryGetPrimaryReloadPresentation(out WeaponReloadPresentation reload);
        if (reload.Phase == WeaponReloadPhase.Reloading)
        {
            remaining = reload.RemainingSeconds;
            fill = reload.NormalizedRemaining;
        }

        float visibleRemaining = RoundVisibleRemaining(remaining);
        Sprite weaponIcon = null;
        if (_weaponEquipmentController != null &&
            _weaponEquipmentController.TryGetEquippedDefinition(out LootDefinition equippedDefinition))
        {
            weaponIcon = equippedDefinition.Icon ?? equippedDefinition.WorldSprite;
        }
        if (_hasCombatState &&
            _observedAttackAvailable == status.IsAvailable &&
            _observedReloadPhase == reload.Phase &&
            Mathf.Approximately(_observedCooldownDuration, duration) &&
            Mathf.Approximately(_observedCooldownRemaining, visibleRemaining) &&
            Mathf.Approximately(_observedCooldownFill, fill) &&
            _observedWeaponIcon == weaponIcon)
        {
            return;
        }

        _hasCombatState = true;
        _observedAttackAvailable = status.IsAvailable;
        _observedReloadPhase = reload.Phase;
        _observedCooldownDuration = duration;
        _observedCooldownRemaining = visibleRemaining;
        _observedCooldownFill = fill;
        _observedWeaponIcon = weaponIcon;
        _view?.PresentAttack(status.IsAvailable, visibleRemaining, fill, weaponIcon, reload.Phase);
    }

    private void RefreshExtraction()
    {
        bool hasSanctuary = TryGetSanctuaryPresentation(
            out ExtractionRitualSnapshot ritual,
            out EntityId sanctuaryId,
            out RaidTeamId teamId);

        if (!teamId.IsValid && _extractionProgressController != null &&
            _extractionProgressController.TryGetTeamId(out RaidTeamId resolvedTeamId) && resolvedTeamId.IsValid)
        {
            teamId = resolvedTeamId;
        }

        ExtractionCountdownSnapshot countdown = default;
        bool hasCountdown = false;
        int presentCount = 0;
        int requiredCount = 0;
        TeamExtractionStatusSnapshot teamStatus = default;

        if (_entityRegistry != null && _entityRegistry.TryGetTeamExtractionCoordinator(out ITeamExtractionCoordinator coordinator) && coordinator != null)
        {
            if (teamId.IsValid)
            {
                if (coordinator.TryGetTeamExtractionStatus(teamId, out teamStatus))
                {
                    presentCount = teamStatus.PresentCount;
                    requiredCount = teamStatus.RequiredCount;
                }
                else
                {
                    coordinator.TryGetTeamPresence(teamId, out presentCount, out requiredCount);
                }

                if (coordinator.TryGetCountdownProgress(teamId, out ExtractionCountdownSnapshot teamCountdown) &&
                    teamCountdown.State != ExtractionState.None)
                {
                    countdown = teamCountdown;
                    hasCountdown = true;
                }
            }
        }

        if (!hasCountdown)
        {
            hasCountdown = IsSpawned(_extractionController) &&
                _extractionController.TryGetProgress(out countdown);
        }

        ExtractionProgressSnapshot progress = default;
        bool hasProgress = IsSpawned(_extractionProgressController) &&
            _extractionProgressController.TryGetSnapshot(out progress);

        RefreshQuotaSection(hasProgress, progress);
        RefreshProgressSection(hasProgress, progress);
        RefreshSanctuarySectionPresence(hasSanctuary, presentCount, requiredCount);
        RefreshRitualStatusSectionWithTeamStatus(hasCountdown, countdown, hasSanctuary, ritual, presentCount, requiredCount, teamStatus);
    }

    private void RefreshQuotaSection(bool hasProgress, ExtractionProgressSnapshot progress)
    {
        if (!hasProgress)
        {
            if (_hasQuotaState)
            {
                _hasQuotaState = false;
                _view?.ClearQuota();
            }

            return;
        }

        if (_hasQuotaState &&
            _observedQuotaProgress == progress.CurrentProgress &&
            _observedQuotaTarget == progress.Quota &&
            _observedQuotaComplete == progress.IsQuotaComplete)
        {
            return;
        }

        _hasQuotaState = true;
        _observedQuotaProgress = progress.CurrentProgress;
        _observedQuotaTarget = progress.Quota;
        _observedQuotaComplete = progress.IsQuotaComplete;
        if (progress.IsQuotaComplete)
        {
            _view?.PresentQuotaCompleted();
        }
        else
        {
            _view?.PresentExtractionProgress(progress.CurrentProgress, progress.Quota);
        }
    }

    private void RefreshProgressSection(bool hasProgress, ExtractionProgressSnapshot progress)
    {
        if (!hasProgress ||
            !ExpeditionProgressMath.TryGetFraction(progress.CurrentProgress, progress.Quota, out float fraction))
        {
            if (_hasProgressState)
            {
                _hasProgressState = false;
                _view?.ClearExpeditionProgress();
            }

            return;
        }

        if (_hasProgressState &&
            _observedProgressCurrent == progress.CurrentProgress &&
            _observedProgressQuota == progress.Quota)
        {
            return;
        }

        _hasProgressState = true;
        _observedProgressCurrent = progress.CurrentProgress;
        _observedProgressQuota = progress.Quota;
        _view?.PresentExpeditionProgress(fraction);
    }

    private void RefreshSanctuarySection(bool hasSanctuary)
    {
        RefreshSanctuarySectionPresence(hasSanctuary, 0, 0);
    }

    private void RefreshSanctuarySectionPresence(bool hasSanctuary, int presentCount, int requiredCount)
    {
        if (_hasSanctuaryState == hasSanctuary &&
            _observedSanctuaryPresentCount == presentCount &&
            _observedSanctuaryRequiredCount == requiredCount)
        {
            return;
        }

        _hasSanctuaryState = hasSanctuary;
        _observedSanctuaryPresentCount = presentCount;
        _observedSanctuaryRequiredCount = requiredCount;

        if (hasSanctuary)
        {
            _view?.PresentSanctuaryAssigned(presentCount, requiredCount);
        }
        else
        {
            _view?.ClearSanctuary();
        }
    }

    private void RefreshRitualStatusSection(
        bool hasCountdown,
        ExtractionCountdownSnapshot countdown,
        bool hasSanctuary,
        ExtractionRitualSnapshot ritual)
    {
        RefreshRitualStatusSectionPresence(hasCountdown, countdown, hasSanctuary, ritual, 0, 0);
    }

    private void RefreshRitualStatusSectionPresence(
        bool hasCountdown,
        ExtractionCountdownSnapshot countdown,
        bool hasSanctuary,
        ExtractionRitualSnapshot ritual,
        int presentCount,
        int requiredCount)
    {
        RefreshRitualStatusSectionWithTeamStatus(
            hasCountdown,
            countdown,
            hasSanctuary,
            ritual,
            presentCount,
            requiredCount,
            new TeamExtractionStatusSnapshot(presentCount, requiredCount));
    }

    private void RefreshRitualStatusSectionWithTeamStatus(
        bool hasCountdown,
        ExtractionCountdownSnapshot countdown,
        bool hasSanctuary,
        ExtractionRitualSnapshot ritual,
        int presentCount,
        int requiredCount,
        in TeamExtractionStatusSnapshot teamStatus)
    {
        if (hasCountdown)
        {
            ObserveExtractionSnapshot(countdown);
        }
        else
        {
            _hasExtractionState = false;
            _cancellationFeedbackUntil = 0f;
        }

        ResolveRitualStatus(
            hasCountdown,
            countdown,
            hasSanctuary,
            ritual,
            teamStatus,
            out RitualStatusKind status,
            out float seconds,
            out TeamExtractionCancelReason activeReason,
            out string activeReasonMember);
        if (_hasRitualStatus &&
            _observedRitualStatus == status &&
            Mathf.Approximately(_observedRitualStatusSeconds, seconds) &&
            _observedCountdownPresentCount == presentCount &&
            _observedCountdownRequiredCount == requiredCount &&
            _observedExtractionReason == activeReason &&
            string.Equals(_observedExtractionReasonMember, activeReasonMember, System.StringComparison.Ordinal))
        {
            return;
        }

        _hasRitualStatus = true;
        _observedRitualStatus = status;
        _observedRitualStatusSeconds = seconds;
        _observedCountdownPresentCount = presentCount;
        _observedCountdownRequiredCount = requiredCount;
        _observedExtractionReason = activeReason;
        _observedExtractionReasonMember = activeReasonMember;

        switch (status)
        {
            case RitualStatusKind.Extracted:
                _view?.PresentExtractionCompleted();
                break;
            case RitualStatusKind.Countdown:
                _view?.PresentExtractionCountdown(seconds, presentCount, requiredCount);
                break;
            case RitualStatusKind.Cancelled:
                _view?.PresentExtractionCancelled(activeReason, activeReasonMember);
                break;
            case RitualStatusKind.RitualBlocked:
                _view?.PresentExtractionBlocked(activeReason, activeReasonMember, presentCount, requiredCount);
                break;
            case RitualStatusKind.RitualCompleted:
                _view?.PresentSanctuaryEnabled();
                break;
            case RitualStatusKind.RitualInProgress:
                _view?.PresentRitualProgress(seconds);
                break;
            case RitualStatusKind.RitualCancelled:
                _view?.PresentRitualCancelled();
                break;
            default:
                _view?.PresentExtractionUnavailable();
                break;
        }
    }

    private void ResolveRitualStatus(
        bool hasCountdown,
        ExtractionCountdownSnapshot countdown,
        bool hasSanctuary,
        ExtractionRitualSnapshot ritual,
        in TeamExtractionStatusSnapshot teamStatus,
        out RitualStatusKind status,
        out float seconds,
        out TeamExtractionCancelReason reason,
        out string memberName)
    {
        seconds = 0f;
        reason = TeamExtractionCancelReason.None;
        memberName = null;
        if (hasCountdown && countdown.State == ExtractionState.Extracted)
        {
            status = RitualStatusKind.Extracted;
            return;
        }

        if (hasCountdown && countdown.State == ExtractionState.InProgress)
        {
            status = RitualStatusKind.Countdown;
            seconds = SanitizeExtractionRemaining(countdown.RemainingSeconds);
            return;
        }

        if (_cancellationFeedbackUntil > Time.unscaledTime)
        {
            status = RitualStatusKind.Cancelled;
            reason = teamStatus.LastCancelReason;
            memberName = teamStatus.LastCancelMemberName;
            return;
        }

        status = RitualStatusKind.Unavailable;
        if (!hasSanctuary)
        {
            return;
        }

        switch (ritual.State)
        {
            case ExtractionRitualState.Completed:
                if (teamStatus.RequiredCount > 1 &&
                    (teamStatus.BlockReason == TeamExtractionCancelReason.RequiredMemberDisconnected ||
                     (teamStatus.BlockReason == TeamExtractionCancelReason.RequiredMemberOutsideArea &&
                      teamStatus.PresentCount > 0)))
                {
                    status = RitualStatusKind.RitualBlocked;
                    reason = teamStatus.BlockReason;
                    memberName = teamStatus.BlockingMemberName;
                }
                else
                {
                    status = RitualStatusKind.RitualCompleted;
                }
                break;
            case ExtractionRitualState.InProgress:
                status = RitualStatusKind.RitualInProgress;
                seconds = SanitizeRitualRemaining(ritual.RemainingSeconds);
                break;
            case ExtractionRitualState.Cancelled:
                status = RitualStatusKind.RitualCancelled;
                break;
        }
    }

    private void ObserveExtractionSnapshot(ExtractionCountdownSnapshot snapshot)
    {
        ExtractionState previousState = _observedExtractionState;
        bool hadObservedState = _hasExtractionState;
        _hasExtractionState = true;
        _observedExtractionState = snapshot.State;

        if (hadObservedState &&
            previousState == ExtractionState.InProgress &&
            snapshot.State == ExtractionState.None)
        {
            float duration = SanitizeDuration(_cancellationFeedbackDuration);
            _cancellationFeedbackUntil = duration > 0f
                ? Time.unscaledTime + duration
                : 0f;
            return;
        }

        if (snapshot.State == ExtractionState.None &&
            _cancellationFeedbackUntil > Time.unscaledTime)
        {
            return;
        }

        _cancellationFeedbackUntil = 0f;
    }

    private bool TryGetSanctuaryPresentation(out ExtractionRitualSnapshot ritualSnapshot)
    {
        return TryGetSanctuaryPresentation(out ritualSnapshot, out _, out _);
    }

    private bool TryGetSanctuaryPresentation(
        out ExtractionRitualSnapshot ritualSnapshot,
        out EntityId sanctuaryId,
        out RaidTeamId teamId)
    {
        ritualSnapshot = default;
        sanctuaryId = default;
        teamId = default;

        if (!IsSpawned(_extractionProgressController) ||
            _assignmentService == null ||
            _entityRegistry == null)
        {
            return false;
        }

        if (_extractionProgressController.TryGetTeamId(out teamId) && teamId.IsValid)
        {
            SanctuaryAssignmentResult assignment = _assignmentService.TryGetAssignment(teamId);
            if (assignment.Success && assignment.SanctuaryId.Value != 0)
            {
                sanctuaryId = assignment.SanctuaryId;
                if (_entityRegistry.TryGetExtractionSanctuary(sanctuaryId, out IExtractionSanctuary sanctuary) &&
                    sanctuary != null)
                {
                    return sanctuary.TryGetRitualProgress(teamId, out ritualSnapshot);
                }
            }
            return false;
        }

        // Fallback for standalone/legacy unit tests without team affiliation
        if (_extractionProgressController.Id.Value != 0)
        {
            SanctuaryAssignmentResult legacyAssignment = _assignmentService.TryGetAssignment(_extractionProgressController.Id);
            if (legacyAssignment.Success && legacyAssignment.SanctuaryId.Value != 0 &&
                _entityRegistry.TryGetExtractionSanctuary(legacyAssignment.SanctuaryId, out IExtractionSanctuary legacySanctuary) &&
                legacySanctuary != null && legacySanctuary.TryGetRitualProgress(out ritualSnapshot))
            {
                sanctuaryId = legacyAssignment.SanctuaryId;
                return true;
            }
        }

        return false;
    }

    private void ResetObservedState()
    {
        _hasHealthState = false;
        _observedHealth = 0f;
        _observedMaxHealth = 0f;
        _observedDefeated = false;
        _hasStaminaState = false;
        _observedCurrentStamina = 0f;
        _observedMaximumStamina = 0f;
        _observedExhausted = false;
        _hasManaState = false;
        _observedCurrentMana = 0f;
        _observedMaximumMana = 0f;
        _hasCombatState = false;
        _observedAttackAvailable = false;
        _observedCooldownDuration = 0f;
        _observedCooldownRemaining = 0f;
        _observedCooldownFill = 0f;
        _observedWeaponIcon = null;
        _hasExtractionState = false;
        _observedExtractionState = ExtractionState.None;
        _cancellationFeedbackUntil = 0f;
        _hasRitualStatus = false;
        _observedRitualStatus = RitualStatusKind.Unavailable;
        _observedRitualStatusSeconds = 0f;
        _observedCountdownPresentCount = 0;
        _observedCountdownRequiredCount = 0;
        _observedExtractionReason = TeamExtractionCancelReason.None;
        _observedExtractionReasonMember = null;
        _hasQuotaState = false;
        _observedQuotaProgress = 0;
        _observedQuotaTarget = 0;
        _observedQuotaComplete = false;
        _hasProgressState = false;
        _observedProgressCurrent = 0;
        _observedProgressQuota = 0;
        _hasSanctuaryState = false;
        _observedSanctuaryPresentCount = 0;
        _observedSanctuaryRequiredCount = 0;
    }

    private static float NormalizeCooldown(float durationSeconds, float remainingSeconds)
    {
        if (!IsFinite(durationSeconds) || !IsFinite(remainingSeconds) ||
            durationSeconds <= 0f || remainingSeconds < 0f)
        {
            return 0f;
        }

        float normalized = remainingSeconds / durationSeconds;
        return IsFinite(normalized) ? Mathf.Clamp01(normalized) : 0f;
    }

    private static float SanitizeRemainingTime(float remainingSeconds)
    {
        return IsFinite(remainingSeconds) && remainingSeconds > 0f
            ? remainingSeconds
            : 0f;
    }

    private static float SanitizeDuration(float durationSeconds)
    {
        return IsFinite(durationSeconds) && durationSeconds > 0f
            ? durationSeconds
            : 0f;
    }

    private static float SanitizeExtractionRemaining(float remainingSeconds)
    {
        return IsFinite(remainingSeconds) && remainingSeconds > 0f
            ? Mathf.Ceil(remainingSeconds * 10f) * 0.1f
            : 0f;
    }

    private static float SanitizeRitualRemaining(float remainingSeconds)
    {
        return IsFinite(remainingSeconds) && remainingSeconds > 0f
            ? Mathf.Ceil(remainingSeconds * 10f) * 0.1f
            : 0f;
    }

    private static float RoundVisibleRemaining(float remainingSeconds)
    {
        return remainingSeconds > 0f
            ? Mathf.Ceil(remainingSeconds * 10f) * 0.1f
            : 0f;
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

    private static bool IsSpawned(NetworkBehaviour behaviour)
    {
        return behaviour != null && behaviour.Object != null && behaviour.Object.IsValid;
    }
}

using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Presentation-layer Wwise bridge for player weapon audio (equip, melee swing, ranged aim/charge
/// and ranged release). Observes replicated equipment, movement and combat state in LateUpdate so
/// every client stays synchronized with zero extra RPCs and zero runtime string allocations.
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerAudio : MonoBehaviour, IWwiseWeaponAudioSink
{
    [Header("Dependencies")]
    [SerializeField] private PlayerWeaponEquipmentNetworkController _equipmentSource;
    [SerializeField] private PlayerCombatNetworkController _combatController;
    [SerializeField] private PlayerMovementNetworkController _movementController;
    [SerializeField] private EntityRegistry _entityRegistry;

    [Header("Environment Impact Detection")]
    [Tooltip("Indestructible world obstacle layers checked on melee swing release for Attack_Hit_Main/Off.")]
    [SerializeField] private LayerMask _obstacleLayers = 1 << 6 | 1 << 11;
    [SerializeField, Min(0.1f)] private float _sceneryCheckRadius = 0.8f;

    [Header("Wwise Weapon Events (Optional Overrides)")]
    [Tooltip("Optional Wwise Picker reference for Equip_Weapon_Main. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _equipWeaponMainEvent;

    [Tooltip("Optional Wwise Picker reference for Equip_Weapon_Off. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _equipWeaponOffEvent;

    [Tooltip("Optional Wwise Picker reference for Attack_Swing_Main. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _attackSwingMainEvent;

    [Tooltip("Optional Wwise Picker reference for Attack_Swing_Off. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _attackSwingOffEvent;

    [Tooltip("Optional Wwise Picker reference for Attack_Hit_Main. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _attackHitMainEvent;

    [Tooltip("Optional Wwise Picker reference for Attack_Hit_Off. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _attackHitOffEvent;

    [Tooltip("Optional Wwise Picker reference for Weapon_Charge_Main. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _weaponChargeMainEvent;

    [Tooltip("Optional Wwise Picker reference for Weapon_Charge_Off. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _weaponChargeOffEvent;

    [Tooltip("Optional Wwise Picker reference for Weapon_Release_Main. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _weaponReleaseMainEvent;

    [Tooltip("Optional Wwise Picker reference for Weapon_Release_Off. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _weaponReleaseOffEvent;

    private readonly WeaponEquipmentAudioObserver _equipmentObserver = new();
    private readonly WeaponAimStanceAudioObserver _aimStanceObserver = new();
    private readonly WeaponAttackAudioCue[] _attackCues = { new(), new(), new(), new(), new() };
    private readonly WeaponAudioClipMarkerCache _clipMarkerCache = new();
    private readonly Dictionary<LootDefinition, uint> _switchIdCache = new();

    private int _lastPolledRevision = int.MinValue;
    private int _lastImpactSequence = int.MinValue;
    private int _lastObservedImpactSequence = int.MinValue;
    private uint _lastSentMainSwitchId;
    private uint _lastSentOffSwitchId;
    private bool _isSubscribed;
    private IWwiseWeaponAudioSink _sinkOverride;

    private IWwiseWeaponAudioSink ActiveSink => _sinkOverride ?? this;

    private void Awake() => CacheDependencies();

    private void OnEnable()
    {
        CacheDependencies();
        ResetAllObservations();
        SubscribeCombatEvents();
    }

    private void OnDisable()
    {
        UnsubscribeCombatEvents();
        ResetAllObservations();
    }

    private void LateUpdate()
    {
        ObserveReplicatedEquipment();
        ObserveReplicatedAimStance();
        AdvanceAttackCues();
    }

    /// <summary>Test seam for PlayMode/EditMode verification without native Wwise runtime.</summary>
    internal void SetSinkOverride(IWwiseWeaponAudioSink sink) => _sinkOverride = sink;

    /// <summary>Triggers one equipment observation pass using the active replicated equipment state.</summary>
    internal void ObserveReplicatedEquipment()
    {
        if (_equipmentSource == null)
        {
            return;
        }

        bool isReadable = _equipmentSource.Object != null && _equipmentSource.Object.IsValid;
        if (!isReadable)
        {
            return;
        }

        int revision = _equipmentSource.ObservedEquipmentRevision;
        if (_equipmentObserver.IsSeeded && revision == _lastPolledRevision)
        {
            return;
        }

        _lastPolledRevision = revision;

        WeaponSetSlot activeSet = _equipmentSource.ActiveWeaponSetSlot;
        uint mainSwitchId = ResolveActiveHandSwitchId(activeSet, offHand: false);
        uint offSwitchId = ResolveActiveHandSwitchId(activeSet, offHand: true);

        _equipmentObserver.Observe(true, revision, activeSet, mainSwitchId, offSwitchId, ActiveSink);
    }

    private void ObserveReplicatedAimStance()
    {
        if (_movementController == null)
        {
            return;
        }

        bool isReadable = _movementController.Object != null && _movementController.Object.IsValid;
        if (!isReadable)
        {
            return;
        }

        bool isAimStance = _movementController.IsAimStance;
        int startTick = _movementController.AimStanceStartTick;
        uint mainSwitchId = isAimStance && _equipmentSource != null
            ? ResolveActiveHandSwitchId(_equipmentSource.ActiveWeaponSetSlot, offHand: false)
            : WwiseIdHash.InvalidId;

        _aimStanceObserver.Observe(true, isAimStance, startTick, mainSwitchId, ActiveSink);
    }

    private void OnAttackPerformed(AttackPerformedEvent attack) => AcceptAttack(attack, resumed: false);

    private void OnAttackPresentationResumed(AttackPerformedEvent attack) => AcceptAttack(attack, resumed: true);

    private void AcceptAttack(in AttackPerformedEvent attack, bool resumed)
    {
        int index = CueIndex(attack.SourceSlot);
        WeaponAttackAudioCue cue = _attackCues[index];

        ResolveAttackClipTiming(attack, out uint switchId, out float triggerSeconds,
            out float authoredReleaseSeconds, out float drawnClipSeconds);

        uint previousCharge = cue.ConsumeChargePlayingId();
        if (cue.Accept(attack, switchId, triggerSeconds, authoredReleaseSeconds, drawnClipSeconds, resumed))
        {
            StopChargePlayingId(previousCharge);
            if (!resumed && _combatController != null &&
                _combatController.TryGetAttackPresentationSeconds(attack, out float elapsed))
            {
                EvaluateCue(cue, elapsed);
            }
            else if (!resumed && !attack.HasReleaseTimeline)
            {
                EvaluateCue(cue, 0f);
            }
        }
        else if (previousCharge != WwiseIdHash.InvalidId)
        {
            cue.SetChargePlayingId(previousCharge);
        }
    }

    private void AdvanceAttackCues()
    {
        if (_combatController == null)
        {
            return;
        }

        for (int i = 0; i < _attackCues.Length; i++)
        {
            WeaponAttackAudioCue cue = _attackCues[i];
            if (!cue.Active)
            {
                continue;
            }

            if (cue.Attack.HasReleaseTimeline)
            {
                if (!_combatController.TryGetAttackPresentationSeconds(cue.Attack, out float elapsed))
                {
                    cue.Cancel();
                    StopChargePlayingId(cue.ConsumeChargePlayingId());
                    continue;
                }

                EvaluateCue(cue, elapsed);
            }
            else
            {
                EvaluateCue(cue, 0f);
            }
        }
    }

    private void EvaluateCue(WeaponAttackAudioCue cue, float elapsedSeconds)
    {
        cue.Evaluate(elapsedSeconds, out bool shouldStartCharge, out bool shouldTriggerRelease);
        WeaponAudioHand hand = ResolveHand(cue.Attack.SourceSlot);

        if (shouldStartCharge)
        {
            if (cue.WeaponSwitchId != WwiseIdHash.InvalidId)
            {
                ActiveSink.SetWeaponSwitch(hand, cue.WeaponSwitchId);
            }

            uint playingId = ActiveSink.PostWeaponCharge(hand);
            cue.SetChargePlayingId(playingId);
        }

        if (shouldTriggerRelease)
        {
            StopChargePlayingId(cue.ConsumeChargePlayingId());
            if (cue.Attack.AttackType == AttackType.Ranged && cue.Attack.IsAimed)
            {
                _aimStanceObserver.NotifyAimedRelease(ActiveSink);
            }

            if (cue.WeaponSwitchId != WwiseIdHash.InvalidId)
            {
                ActiveSink.SetWeaponSwitch(hand, cue.WeaponSwitchId);
            }

            if (cue.Attack.AttackType == AttackType.Melee)
            {
                ActiveSink.PostAttackSwing(hand);
                TryPostIndestructibleObstacleHit(hand, cue.Attack, cue.WeaponSwitchId);
            }
            else
            {
                ActiveSink.PostWeaponRelease(hand);
            }
        }
    }

    internal void OnCombatFeedbackResolved(CombatPresentationEvent feedback)
    {
        if (feedback.Kind != CombatFeedbackKind.ConfirmedImpact ||
            feedback.AppliedDamage <= 0f ||
            feedback.AttackType != AttackType.Melee)
        {
            return;
        }

        if (feedback.Sequence <= _lastImpactSequence)
        {
            return;
        }

        _lastImpactSequence = feedback.Sequence;
        WeaponAudioHand hand = ResolveHand(feedback.SourceSlot);
        uint weaponSwitchId = ResolveWeaponSwitchIdByCatalogIndex(feedback.WeaponCatalogIndexPlusOne);
        DispatchMeleeTargetImpact(hand, weaponSwitchId, feedback.TargetId, feedback.HitPoint, feedback.HitDirection);
    }

    internal void OnObservedImpactPresented(ObservedImpactSnapshot impact)
    {
        if (impact.IsRanged || impact.Sequence <= _lastObservedImpactSequence)
        {
            return;
        }

        _lastObservedImpactSequence = impact.Sequence;
        WeaponAudioHand hand = impact.IsOffHand ? WeaponAudioHand.Off : WeaponAudioHand.Main;
        uint weaponSwitchId = ResolveWeaponSwitchIdByCatalogIndex(impact.WeaponCatalogIndexPlusOne);
        DispatchMeleeTargetImpact(hand, weaponSwitchId, impact.TargetId, impact.HitPoint, impact.HitDirection);
    }

    internal void DispatchMeleeTargetImpact(
        WeaponAudioHand hand,
        uint weaponSwitchId,
        EntityId targetId,
        Vector2 hitPoint,
        Vector2 hitDirection)
    {
        ResolveRunnerRegistry();
        if (_entityRegistry == null || targetId.Value == 0 ||
            !_entityRegistry.TryGetDamageable(targetId, out IDamageable damageable) ||
            damageable is not Component targetComponent)
        {
            return;
        }

        DispatchMeleeTargetImpact(hand, weaponSwitchId, targetComponent.transform, hitPoint, hitDirection);
    }

    internal void DispatchMeleeTargetImpact(
        WeaponAudioHand hand,
        uint weaponSwitchId,
        Transform targetTransform,
        Vector2 hitPoint,
        Vector2 hitDirection)
    {
        if (targetTransform == null || AudioMaterialResolver.ShouldSuppressWeaponImpactAudio(targetTransform))
        {
            return;
        }

        AudioSurface surface = AudioMaterialResolver.ResolveTargetSurface(targetTransform, hitDirection, AudioSurface.Cloth);
        uint materialSwitchId = WwiseIdHash.GetMaterialSwitchId(surface);
        ActiveSink.PostAttackHit(
            hand,
            weaponSwitchId,
            materialSwitchId,
            new Vector3(hitPoint.x, hitPoint.y, transform.position.z));
    }

    private void TryPostIndestructibleObstacleHit(WeaponAudioHand hand, in AttackPerformedEvent attack, uint weaponSwitchId)
    {
        Vector2 origin = attack.Origin != Vector2.zero ? attack.Origin : (Vector2)transform.position;
        if (!AudioMaterialResolver.TryResolveIndestructibleObstacle(
                origin,
                attack.Direction,
                _sceneryCheckRadius,
                _obstacleLayers,
                out Vector2 contactPoint,
                out AudioSurface obstacleSurface))
        {
            return;
        }

        uint materialSwitchId = WwiseIdHash.GetMaterialSwitchId(obstacleSurface);
        ActiveSink.PostAttackHit(
            hand,
            weaponSwitchId,
            materialSwitchId,
            new Vector3(contactPoint.x, contactPoint.y, transform.position.z));
    }

    public void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId)
    {
        if (weaponSwitchId == WwiseIdHash.InvalidId || !AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        if (hand == WeaponAudioHand.Main)
        {
            if (_lastSentMainSwitchId == weaponSwitchId) return;
            _lastSentMainSwitchId = weaponSwitchId;
            AkUnitySoundEngine.SetSwitch(WwiseIdHash.WeaponMainSwitchGroupId, weaponSwitchId, gameObject);
        }
        else
        {
            if (_lastSentOffSwitchId == weaponSwitchId) return;
            _lastSentOffSwitchId = weaponSwitchId;
            AkUnitySoundEngine.SetSwitch(WwiseIdHash.WeaponOffSwitchGroupId, weaponSwitchId, gameObject);
        }
    }

    public void PostWeaponEquip(WeaponAudioHand hand)
    {
        PostEventIfInitialized(ResolveEventId(
            hand == WeaponAudioHand.Main ? _equipWeaponMainEvent : _equipWeaponOffEvent,
            hand == WeaponAudioHand.Main ? WwiseIdHash.EquipWeaponMainEventId : WwiseIdHash.EquipWeaponOffEventId));
    }

    public void PostAttackSwing(WeaponAudioHand hand)
    {
        if (!HasWeaponSwitch(hand)) return;

        PostEventIfInitialized(ResolveEventId(
            hand == WeaponAudioHand.Main ? _attackSwingMainEvent : _attackSwingOffEvent,
            hand == WeaponAudioHand.Main ? WwiseIdHash.AttackSwingMainEventId : WwiseIdHash.AttackSwingOffEventId));
    }

    public void PostAttackHit(WeaponAudioHand hand, uint weaponSwitchId, uint materialSwitchId, Vector3 worldPosition)
    {
        // Pooled emitters keep the last switch they were given: without a weapon the hit would borrow another one's.
        if (weaponSwitchId == WwiseIdHash.InvalidId) return;

        uint eventId = ResolveEventId(
            hand == WeaponAudioHand.Main ? _attackHitMainEvent : _attackHitOffEvent,
            hand == WeaponAudioHand.Main ? WwiseIdHash.AttackHitMainEventId : WwiseIdHash.AttackHitOffEventId);
        uint weaponGroupId = hand == WeaponAudioHand.Main
            ? WwiseIdHash.WeaponMainSwitchGroupId
            : WwiseIdHash.WeaponOffSwitchGroupId;

        WwiseOneShotEmitterPool.PostAtPosition(
            worldPosition,
            eventId,
            WwiseIdHash.MaterialSwitchGroupId,
            materialSwitchId,
            weaponGroupId,
            weaponSwitchId);
    }

    public uint PostWeaponCharge(WeaponAudioHand hand)
    {
        if (!HasWeaponSwitch(hand)) return WwiseIdHash.InvalidId;

        return PostEventIfInitialized(ResolveEventId(
            hand == WeaponAudioHand.Main ? _weaponChargeMainEvent : _weaponChargeOffEvent,
            hand == WeaponAudioHand.Main ? WwiseIdHash.WeaponChargeMainEventId : WwiseIdHash.WeaponChargeOffEventId));
    }

    public void PostWeaponRelease(WeaponAudioHand hand)
    {
        if (!HasWeaponSwitch(hand)) return;

        PostEventIfInitialized(ResolveEventId(
            hand == WeaponAudioHand.Main ? _weaponReleaseMainEvent : _weaponReleaseOffEvent,
            hand == WeaponAudioHand.Main ? WwiseIdHash.WeaponReleaseMainEventId : WwiseIdHash.WeaponReleaseOffEventId));
    }

    public void StopPlayingId(uint playingId, int fadeOutMs)
    {
        if (playingId == WwiseIdHash.InvalidId || !AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        AkUnitySoundEngine.ExecuteActionOnPlayingID(
            AkActionOnEventType.AkActionOnEventType_Stop,
            playingId,
            fadeOutMs);
    }

    /// <summary>
    /// Weapon attack events resolve their sound through the hand's weapon switch, which has no default value:
    /// posting one before any weapon was set on this emitter plays nothing and makes Wwise report an error.
    /// </summary>
    private bool HasWeaponSwitch(WeaponAudioHand hand) =>
        (hand == WeaponAudioHand.Main ? _lastSentMainSwitchId : _lastSentOffSwitchId) != WwiseIdHash.InvalidId;

    private uint PostEventIfInitialized(uint eventId)
    {
        if (eventId == WwiseIdHash.InvalidId || !AkUnitySoundEngine.IsInitialized())
        {
            return WwiseIdHash.InvalidId;
        }

        return AkUnitySoundEngine.PostEvent(eventId, gameObject);
    }

    private void StopChargePlayingId(uint playingId)
    {
        if (playingId != WwiseIdHash.InvalidId)
        {
            ActiveSink.StopPlayingId(playingId, WeaponAimStanceAudioObserver.DefaultStopFadeMs);
        }
    }

    private void ResolveAttackClipTiming(
        in AttackPerformedEvent attack,
        out uint weaponSwitchId,
        out float triggerClipSeconds,
        out float authoredReleaseSeconds,
        out float drawnClipSeconds)
    {
        weaponSwitchId = WwiseIdHash.InvalidId;
        authoredReleaseSeconds = attack.ScheduledWindupSeconds;
        triggerClipSeconds = attack.ScheduledWindupSeconds;
        drawnClipSeconds = 0f;

        if (_equipmentSource == null ||
            attack.WeaponCatalogIndexPlusOne <= 0 ||
            !_equipmentSource.TryGetWeaponByCatalogIndexPlusOne(attack.WeaponCatalogIndexPlusOne, out LootDefinition loot) ||
            loot == null)
        {
            return;
        }

        weaponSwitchId = ResolveSwitchId(loot);
        WeaponDefinition weapon = loot.WeaponDefinition;
        if (weapon == null)
        {
            return;
        }

        authoredReleaseSeconds = weapon.AttackReleaseSeconds;
        drawnClipSeconds = weapon.AimStanceDrawnClipSeconds;

        int directionIndex = PlayerAnimatorView.DirectionIndex(attack.Direction);
        bool isOffHand = EquipmentSlotRules.IsOffHandSlot(attack.SourceSlot);
        AnimationClip clip = isOffHand
            ? weapon.Presentation.GetOffHandAttackClip(directionIndex)
            : weapon.Presentation.GetAttackClip(directionIndex);

        triggerClipSeconds = _clipMarkerCache.ResolveTriggerSeconds(clip, authoredReleaseSeconds);
    }

    private uint ResolveActiveHandSwitchId(WeaponSetSlot activeSet, bool offHand)
    {
        if (activeSet == WeaponSetSlot.None)
        {
            return WwiseIdHash.InvalidId;
        }

        if (offHand && _equipmentSource.IsOffHandBlocked(activeSet))
        {
            return WwiseIdHash.InvalidId;
        }

        EquipmentSlot slot = offHand
            ? EquipmentSlotRules.GetOffHandSlot(activeSet)
            : EquipmentSlotRules.GetMainHandSlot(activeSet);
        if (slot == EquipmentSlot.None || !_equipmentSource.TryGetSlotDefinition(slot, out LootDefinition definition) || definition == null)
        {
            return WwiseIdHash.InvalidId;
        }

        if (definition.Category != LootCategory.Weapon && definition.Category != LootCategory.Shield)
        {
            return WwiseIdHash.InvalidId;
        }

        if (offHand && !EquipmentSlotRules.IsCompatible(definition, slot))
        {
            return WwiseIdHash.InvalidId;
        }

        return ResolveSwitchId(definition);
    }

    private uint ResolveSwitchId(LootDefinition definition)
    {
        if (_switchIdCache.TryGetValue(definition, out uint cached))
        {
            return cached;
        }

        uint computed = WwiseIdHash.Compute(definition.Id);
        _switchIdCache[definition] = computed;
        return computed;
    }

    private static uint ResolveEventId(AK.Wwise.Event configured, uint fallbackId) =>
        configured != null && configured.IsValid() ? configured.Id : fallbackId;

    private static WeaponAudioHand ResolveHand(EquipmentSlot slot) =>
        EquipmentSlotRules.IsOffHandSlot(slot) ? WeaponAudioHand.Off : WeaponAudioHand.Main;

    private static int CueIndex(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => 0,
        EquipmentSlot.WeaponSetAOffHand => 1,
        EquipmentSlot.WeaponSetBMainHand => 2,
        EquipmentSlot.WeaponSetBOffHand => 3,
        _ => 4
    };

    private uint ResolveWeaponSwitchIdByCatalogIndex(int weaponCatalogIndexPlusOne)
    {
        if (weaponCatalogIndexPlusOne <= 0 ||
            _equipmentSource == null ||
            !_equipmentSource.TryGetWeaponByCatalogIndexPlusOne(weaponCatalogIndexPlusOne, out LootDefinition loot) ||
            loot == null)
        {
            return WwiseIdHash.InvalidId;
        }

        return ResolveSwitchId(loot);
    }

    private void ResolveRunnerRegistry()
    {
        if (_entityRegistry == null && _combatController != null && _combatController.Runner != null)
        {
            _entityRegistry = _combatController.Runner.GetComponent<EntityRegistry>();
        }
    }

    private void SubscribeCombatEvents()
    {
        if (_isSubscribed || _combatController == null)
        {
            return;
        }

        _combatController.AttackPerformed += OnAttackPerformed;
        _combatController.AttackPresentationResumed += OnAttackPresentationResumed;
        _combatController.CombatFeedbackResolved += OnCombatFeedbackResolved;
        _combatController.ObservedImpactPresented += OnObservedImpactPresented;
        _isSubscribed = true;
    }

    private void UnsubscribeCombatEvents()
    {
        if (!_isSubscribed || _combatController == null)
        {
            return;
        }

        _combatController.AttackPerformed -= OnAttackPerformed;
        _combatController.AttackPresentationResumed -= OnAttackPresentationResumed;
        _combatController.CombatFeedbackResolved -= OnCombatFeedbackResolved;
        _combatController.ObservedImpactPresented -= OnObservedImpactPresented;
        _isSubscribed = false;
    }

    private void CacheDependencies()
    {
        if (_equipmentSource == null)
        {
            _equipmentSource = GetComponent<PlayerWeaponEquipmentNetworkController>()
                ?? GetComponentInParent<PlayerWeaponEquipmentNetworkController>();
        }

        if (_combatController == null)
        {
            _combatController = GetComponent<PlayerCombatNetworkController>()
                ?? GetComponentInParent<PlayerCombatNetworkController>();
        }

        if (_movementController == null)
        {
            _movementController = GetComponent<PlayerMovementNetworkController>()
                ?? GetComponentInParent<PlayerMovementNetworkController>();
        }
    }

    private void ResetAllObservations()
    {
        _equipmentObserver.Reset();
        _aimStanceObserver.Reset(ActiveSink);
        for (int i = 0; i < _attackCues.Length; i++)
        {
            _attackCues[i].Suspend();
            StopChargePlayingId(_attackCues[i].ConsumeChargePlayingId());
        }

        _lastPolledRevision = int.MinValue;
        _lastImpactSequence = int.MinValue;
        _lastObservedImpactSequence = int.MinValue;
        _lastSentMainSwitchId = WwiseIdHash.InvalidId;
        _lastSentOffSwitchId = WwiseIdHash.InvalidId;
    }
}

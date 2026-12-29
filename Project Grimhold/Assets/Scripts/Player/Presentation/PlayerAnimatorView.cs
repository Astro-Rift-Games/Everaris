using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Concrete animator view component for player entities, inheriting core animation logic from <see cref="CharacterAnimatorView"/>.
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerAnimatorView : CharacterAnimatorView
{
    private const float DefaultLocomotionPlaybackRate = 1f;

    private static readonly int LocomotionPlaybackRateHash =
        Animator.StringToHash("LocomotionPlaybackRate");
    private static readonly int HasGenericAttackHash = Animator.StringToHash("HasGenericAttack");
    private static readonly int IsDefendingHash = Animator.StringToHash("IsDefending");
    // Selects the Walk (0) or Sprint (1) tree inside every Movement state.
    private static readonly int SprintBlendHash = Animator.StringToHash("SprintBlend");
    private static readonly string[] AttackDirections = { "N", "NE", "NW", "S", "SE", "SW" };
    private const string MainHandCombatLayerName = "RightHand";

    protected override bool StopsLocomotionDuringTemporalFacing => false;

    [Header("Combat Presentation")]
    [SerializeField] private PlayerCombatNetworkController _combatController;
    [SerializeField] private PlayerWeaponEquipmentNetworkController _equipmentSource;
    [SerializeField] private PlayerShieldDefenseNetworkController _shieldDefense;

    [SerializeField, Min(0f)]
    private float _referenceMovementSpeed = 4f;

    [SerializeField, Range(0f, 180f), Tooltip("Free-aim weapons only. The body keeps its movement facing bucket while the aim stays within this many degrees of that bucket's direction, and shows the aim's own bucket beyond it. At 22.5 degrees, the narrowest bucket half-width, the body always shows the aim bucket.")]
    private float _freeAimArcHalfWidthDegrees = 45f;

    private Vector2 _previousVisualPosition;
    private bool _hasPreviousVisualPosition;
    // The aim a free-aim weapon presents, smoothed for proxies. Only read while such a weapon is equipped.
    private const float RemoteAimTurnRateDegreesPerSecond = 1080f;
    private const float FacingArcHysteresisDegrees = 5f;
    private bool _showingAimBucket;
    private PlayerMovementNetworkController _aimSource;
    private int _observedKnockbackSequence;
    private bool _hasKnockbackBaseline;
    private float _aimStanceBlend;
    private float _stringHandPinWeight;
    private bool _stancePoseActive;
    private float _stanceClipSeconds;
    private float _drawnClipSeconds;
    private Vector2 _presentedAim;
    private bool _hasPresentedAim;
    private IPlayerPresentationState _presentationState;
    private NetworkPlayerPresentationState _networkPresentationState;
    private IPlayerPresentationState _subscribedCombatController;
    private int _mainHandCombatLayerIndex = -1;
    private bool _hasObservedAttackState;
    private WeaponDefinition _activeWeapon;
    private DirectionalAttackAnimationSet _activeAttackSet;
    private LootDefinition _confirmedAttackWeapon;
    private bool _attackWeaponPinned;
    private bool _hasTimedAttack;
    private AttackPerformedEvent _timedAttack;
    private AnimationClip _timedAttackClip;
    private float _authoredReleaseSeconds;
    private AttackPerformedEvent _aimAttack;
    private bool _hasAimAttack;
    private AttackPerformedEvent _offHandAttack;
    private bool _hasOffHandAttack;
    private bool _consumptionPoseActive;
    private float _consumptionClipSeconds;
    private DownedPose _downedPose;
    private bool _hasDownedBaseline;

    private enum DownedPose { None, Downed, Recovering }

    /// <summary>
    /// True while the avatar plays the get-up that follows a revive. Gameplay never waits for it; held items stay hidden
    /// because its hands carry no grip.
    /// </summary>
    public bool IsRecoveringFromDowned => _downedPose == DownedPose.Recovering;

    public bool TryGetPresentedOffHandAttack(out AttackPerformedEvent attack, out LootDefinition loot, out float seconds)
    {
        attack = _offHandAttack;
        loot = null;
        seconds = 0f;
        if (!_hasOffHandAttack || _presentationState == null ||
            !_presentationState.TryGetAttackPresentationSeconds(attack, out float elapsed) ||
            !_presentationState.TryGetWeaponByCatalogIndexPlusOne(attack.WeaponCatalogIndexPlusOne, out loot)) return false;
        WeaponDefinition weapon = loot.WeaponDefinition;
        seconds = AttackTiming.ClipSeconds(elapsed, attack.ScheduledWindupSeconds, weapon.AttackReleaseSeconds);
        AnimationClip clip = weapon.Presentation.GetOffHandAttackClip(DirectionIndex(attack.Direction));
        return clip != null && seconds < clip.length;
    }

    internal bool TryGetOffHandAttackElapsed(out float elapsed)
    {
        elapsed = 0f;
        return _hasOffHandAttack && _presentationState != null &&
            _presentationState.TryGetAttackPresentationSeconds(_offHandAttack, out elapsed);
    }

    internal static int DirectionIndex(Vector2 direction) => CharacterVisualDirectionResolver.Resolve(direction) switch
    {
        CharacterVisualDirection.North => 0, CharacterVisualDirection.NorthEast => 1,
        CharacterVisualDirection.NorthWest => 2, CharacterVisualDirection.South => 3,
        CharacterVisualDirection.SouthEast => 4, _ => 5
    };

    private static readonly int AttackStateHash = Animator.StringToHash("RightHand.Attack");
    private static readonly int ConsumeStateHash = Animator.StringToHash("RightHand.Consume");
    private static readonly int IdleStateHash = Animator.StringToHash("RightHand.RightHand-Idle");
    private static readonly int MovementStateHash = Animator.StringToHash("RightHand.RightHand-Movement");
    private static readonly int BodyIdleStateHash = Animator.StringToHash("Base Layer.Idle");
    private static readonly int BodyMovementStateHash = Animator.StringToHash("Base Layer.Movement");
    private const int BodyLayerIndex = 0;
    private const string DownedTag = "Downed";
    // Indexed by controller layer: body, right hand, left hand.
    private static readonly int[] DownedEnterHashes = StateHashes("Downed-Enter");
    private static readonly int[] DownedIdleHashes = StateHashes("Downed-Idle");
    private static readonly int[] DownedMoveHashes = StateHashes("Downed-Move");
    private static readonly int[] DownedRecoverHashes = StateHashes("Downed-Recover");
    private static readonly int[] IdleHashes = StateHashes("Idle");
    private static readonly int[] MovementHashes = StateHashes("Movement");

    private static int[] StateHashes(string state) => new[]
    {
        Animator.StringToHash("Base Layer." + state),
        Animator.StringToHash("RightHand.RightHand-" + state),
        Animator.StringToHash("LeftHand.LeftHand-" + state)
    };

    private readonly List<AnimatorClipInfo> _attackClipBuffer = new List<AnimatorClipInfo>(2);

    /// <summary>
    /// The accepted ranged aim during windup, otherwise the live smoothed aim. Live smoothing continues underneath
    /// the committed window, so release and cancellation return to the same live aim as idle presentation.
    /// </summary>
    public Vector2 PresentedAimDirection => ResolvePresentedAim(_aimAttack, _hasAimAttack);

    internal Vector2 PresentedOffHandAimDirection => ResolvePresentedAim(_offHandAttack, _hasOffHandAttack);

    private Vector2 ResolvePresentedAim(in AttackPerformedEvent attack, bool hasAttack)
    {
        float seconds = 0f;
        bool readable = hasAttack && _presentationState != null &&
            _presentationState.TryGetAttackPresentationSeconds(attack, out seconds);
        return CommittedAimDirection.Resolve(_presentedAim, attack, readable, seconds);
    }

    public bool HasPresentedAim => _hasPresentedAim;

    /// <summary>
    /// How drawn the aiming arm is, in [0, 1]: the draw progress while the stance is held, and fully drawn during an
    /// aimed shot. It ramps the optional outward offset and, later, the string hand pin. Derived from networked state.
    /// </summary>
    public float AimStanceBlend => _aimStanceBlend;

    /// <summary>
    /// How much the drawn string hand is pinned to the nock, in [0, 1]: the draw progress while the stance is held, full
    /// during an aimed shot before the release frame, and 0 from the release frame on, when the authored animation
    /// takes over again.
    /// </summary>
    public float StringHandPinWeight => _stringHandPinWeight;

    /// <summary>
    /// Whether the facing is aim-driven: an attack faces the aim, or the replicated aim stance is held. Proxies get
    /// the same answer from networked state.
    /// </summary>
    public bool IsAimDriven =>
        HasTemporalFacing ||
        (_presentationState != null && _presentationState.IsAimReadable && _presentationState.IsAimStance);

    internal override void BeginFrame()
    {
        // Keep sampling live aim even during a committed windup; only its presented result is overridden.
        RefreshPresentedAim();
        base.BeginFrame();
    }

    protected override bool TryGetPresentedFacing(Vector2 movementFacing, out Vector2 facing)
    {
        if (IsDowned())
        {
            // No weapon is presented, so the crawl keeps the replicated facing.
            facing = default;
            return false;
        }

        return FreeAimFacingSelection.TrySelect(
            _activeWeapon,
            _hasPresentedAim,
            PresentedAimDirection,
            movementFacing,
            _freeAimArcHalfWidthDegrees,
            FacingArcHysteresisDegrees,
            ref _showingAimBucket,
            out facing);
    }

    private void RefreshPresentedAim()
    {
        bool offFreeAim = CanReadEquipmentState() &&
            _presentationState.TryGetSlotDefinition(_presentationState.GetActiveHandSlot(true), out LootDefinition offLoot) &&
            offLoot.WeaponDefinition != null && offLoot.WeaponDefinition.Presentation.AimMode == WeaponAimMode.FreeAim;
        if ((!offFreeAim && (_activeWeapon == null || _activeWeapon.Presentation.AimMode == WeaponAimMode.BakedFacing)) ||
            _presentationState == null || !_presentationState.IsAimReadable)
        {
            _hasPresentedAim = false;
            return;
        }

        _presentedAim = AimDirectionSmoothing.Resolve(
            _presentationState.AimDirection,
            _presentationState.FacingDirection,
            _presentedAim,
            _hasPresentedAim,
            Time.deltaTime,
            RemoteAimTurnRateDegreesPerSecond,
            // The owning player renders its own cursor immediately; only proxies smooth the sampled aim.
            !_presentationState.HasInputAuthority);
        _hasPresentedAim = true;
    }

    /// <summary>Playback time of the Drink clip while the main-hand layer presents a consumption.</summary>
    public bool TryGetPresentedConsumptionSeconds(out float seconds)
    {
        seconds = _consumptionPoseActive ? _consumptionClipSeconds : 0f;
        return _consumptionPoseActive;
    }

    public bool TryGetPresentedAttackWeapon(out LootDefinition definition)
    {
        definition = _confirmedAttackWeapon;
        return _attackWeaponPinned && definition != null;
    }

    /// <summary>
    /// Playback time, in seconds, of the confirmed attack's clip while the main-hand layer plays one of the
    /// presented attack weapon's own directional clips.
    /// </summary>
    public bool TryGetPresentedAttackSeconds(out float seconds)
    {
        seconds = 0f;
        if (_hasTimedAttack)
        {
            if (!_presentationState.TryGetAttackPresentationSeconds(_timedAttack, out float elapsed)) return false;
            seconds = _timedAttack.IsAimed
                ? AttackTiming.AimedClipSeconds(
                    elapsed, _timedAttack.ScheduledWindupSeconds, _authoredReleaseSeconds, _drawnClipSeconds)
                : AttackTiming.ClipSeconds(elapsed, _timedAttack.ScheduledWindupSeconds, _authoredReleaseSeconds);
            return _timedAttackClip != null && seconds < _timedAttackClip.length;
        }
        if (_stancePoseActive)
        {
            // The held drawn pose shows the same string frame as the attack clip at that time.
            seconds = _stanceClipSeconds;
            return true;
        }
        WeaponDefinition weapon = _attackWeaponPinned && _confirmedAttackWeapon != null
            ? _confirmedAttackWeapon.WeaponDefinition : null;
        DirectionalAttackAnimationSet attackSet = weapon != null ? weapon.Presentation.AttackAnimationSet : null;
        if (attackSet == null || AnimatorInstance == null || _mainHandCombatLayerIndex < 0)
        {
            return false;
        }

        AnimatorStateInfo state = AnimatorInstance.GetCurrentAnimatorStateInfo(_mainHandCombatLayerIndex);
        if (!state.IsTag("Attack"))
        {
            return false;
        }

        AnimatorInstance.GetCurrentAnimatorClipInfo(_mainHandCombatLayerIndex, _attackClipBuffer);
        for (int i = 0; i < _attackClipBuffer.Count; i++)
        {
            AnimationClip clip = _attackClipBuffer[i].clip;
            for (int direction = 0; direction < 6; direction++)
            {
                if (clip != null && clip == attackSet.GetAttackClip(direction))
                {
                    seconds = state.normalizedTime * clip.length;
                    return true;
                }
            }
        }

        return false;
    }

    private RuntimeAnimatorController _baseController;
    private AnimatorOverrideController _attackOverrides;
    private AnimationClip[] _placeholderClips;

    private void OnEnable() => InitializePresentation();

    /// <summary>Binds externally owned preview state; the presenter never disposes the supplied state.</summary>
    internal void BindPresentationState(IPlayerPresentationState state)
    {
        if (state == null) throw new System.ArgumentNullException(nameof(state));
        UnsubscribeFromCombat();
        _networkPresentationState?.Dispose();
        _networkPresentationState = null;
        _presentationState = state;
    }

    internal override void InitializePresentation()
    {
        base.InitializePresentation();
        if (_presentationState == null)
        {
            _networkPresentationState = new NetworkPlayerPresentationState(
                _combatController, _equipmentSource, _aimSource, _shieldDefense,
                GetComponentInParent<PlayerDownedStateNetworkController>(),
                GetComponentInParent<CharacterBase>(), GetComponentInParent<PlayerConsumableNetworkController>());
            _presentationState = _networkPresentationState;
        }
        SubscribeToCombat();
        CacheCombatLayerIndex();
        RefreshCombatParameters();
    }

    protected override void OnDisable() => ReleasePresentation();

    /// <summary>Releases preview subscriptions and transient controllers when callbacks do not run.</summary>
    internal void ReleasePresentation()
    {
        UnsubscribeFromCombat();
        if (_networkPresentationState != null)
        {
            _networkPresentationState.Dispose();
            _networkPresentationState = null;
            _presentationState = null;
        }
        if (AnimatorInstance != null)
        {
            AnimatorInstance.SetBool(HasGenericAttackHash, false);
            AnimatorInstance.SetBool(IsDefendingHash, false);
            AnimatorInstance.SetFloat(SprintBlendHash, 0f);
            if (_attackOverrides != null && AnimatorInstance.runtimeAnimatorController == _attackOverrides)
            {
                AnimatorInstance.runtimeAnimatorController = _baseController;
            }
        }
        if (_attackOverrides != null)
        {
            if (Application.isPlaying) Destroy(_attackOverrides);
            else DestroyImmediate(_attackOverrides);
            _attackOverrides = null;
        }
        _baseController = null;
        _placeholderClips = null;
        _activeWeapon = null;
        _activeAttackSet = null;
        _confirmedAttackWeapon = null;
        _attackWeaponPinned = false;
        _hasObservedAttackState = false;
        _hasTimedAttack = false;
        _timedAttackClip = null;
        _hasPresentedAim = false;
        _hasAimAttack = false;
        _hasKnockbackBaseline = false;
        _hasOffHandAttack = false;
        _showingAimBucket = false;
        _stancePoseActive = false;
        _consumptionPoseActive = false;
        _downedPose = DownedPose.None;
        _hasDownedBaseline = false;
        _aimStanceBlend = 0f;
        _stringHandPinWeight = 0f;
        base.OnDisable();
        ResetVisualPositionSample();
    }

    private void LateUpdate() => PresentFrame();

    /// <summary>Runs the post-Animator presentation step for an explicit preview frame.</summary>
    internal void PresentFrame()
    {
        if (AnimatorInstance == null)
        {
            return;
        }

        float playbackRate = SampleLocomotionPlaybackRate(
            transform.position,
            Time.deltaTime);

        AnimatorInstance.SetFloat(
            LocomotionPlaybackRateHash,
            playbackRate);

        RefreshSprintBlend();
        RefreshCombatParameters();
        bool isDownedPresented = RefreshDownedPose();
        RefreshKnockbackReaction(isDownedPresented);
        if (isDownedPresented)
        {
            _aimStanceBlend = 0f;
            _stringHandPinWeight = 0f;
            return;
        }

        if (_hasTimedAttack)
        {
            RefreshTimedAttack();
            if (!_hasTimedAttack)
            {
                RefreshAimStancePose();
            }
        }
        else if (!RefreshAimStancePose())
        {
            RefreshAttackFacingLifetime();
        }

        // Consumption gates attacks and the stance, so its seek has the last word on the main-hand layer.
        RefreshConsumptionPose();
        RefreshAimStanceBlend();
    }

    // Mirrors the replicated Downed state on the three layers and returns whether it owns the pose this frame. The view seeks
    // the first state of each step; the controller leaves finished clips and follows IsMoving by itself.
    private bool RefreshDownedPose()
    {
        if (_presentationState == null || !_presentationState.IsAimReadable ||
            AnimatorInstance.runtimeAnimatorController == null ||
            !AnimatorInstance.HasState(BodyLayerIndex, DownedEnterHashes[BodyLayerIndex]))
        {
            _hasDownedBaseline = false;
            _downedPose = DownedPose.None;
            return false;
        }

        // A peer that first observes the avatar already Downed did not see it fall.
        bool sawItStanding = _hasDownedBaseline;
        _hasDownedBaseline = true;
        if (_presentationState.IsDowned)
        {
            if (_downedPose != DownedPose.Downed)
            {
                _downedPose = DownedPose.Downed;
                DiscardActionPoses();
                PlayOnEveryLayer(sawItStanding ? DownedEnterHashes : DownedLocomotion());
            }
            else if (!IsDownedOnEveryLayer())
            {
                // A controller swap restarts the layers.
                PlayOnEveryLayer(DownedLocomotion());
            }

            return true;
        }

        if (_downedPose == DownedPose.Downed)
        {
            if (_presentationState.IsAlive)
            {
                _downedPose = DownedPose.Recovering;
                PlayOnEveryLayer(DownedRecoverHashes);
            }
            else
            {
                // Definitive Defeat owns the body; only the hand layers, which have no defeated state, are handed back.
                _downedPose = DownedPose.None;
                for (int layer = BodyLayerIndex + 1; layer < IdleHashes.Length; layer++)
                {
                    AnimatorInstance.Play(IdleHashes[layer], layer, 0f);
                }
            }
        }

        if (_downedPose == DownedPose.Recovering)
        {
            if (AnimatorInstance.GetCurrentAnimatorStateInfo(BodyLayerIndex).fullPathHash != DownedRecoverHashes[BodyLayerIndex])
            {
                _downedPose = DownedPose.None;
            }
            else if (IsDefending() || _presentationState.IsConsuming || TryGetAimStancePose(out _, out _))
            {
                EndRecovery();
            }
        }

        return false;
    }

    // Control returns with the revive, so any action cuts the get-up short.
    private void EndRecovery()
    {
        _downedPose = DownedPose.None;
        PlayOnEveryLayer(IsLocomotionMoving ? MovementHashes : IdleHashes);
    }

    private bool IsDowned() =>
        _presentationState != null && _presentationState.IsAimReadable && _presentationState.IsDowned;

    private int[] DownedLocomotion() => IsLocomotionMoving ? DownedMoveHashes : DownedIdleHashes;

    private bool IsDownedOnEveryLayer()
    {
        for (int layer = 0; layer < DownedIdleHashes.Length; layer++)
        {
            if (!AnimatorInstance.GetCurrentAnimatorStateInfo(layer).IsTag(DownedTag))
            {
                return false;
            }
        }

        return true;
    }

    private void PlayOnEveryLayer(int[] stateHashes)
    {
        for (int layer = 0; layer < stateHashes.Length; layer++)
        {
            AnimatorInstance.Play(stateHashes[layer], layer, 0f);
        }

        AnimatorInstance.Update(0f);
    }

    // Drops every presented action and pending trigger, so nothing pulls the avatar up now or fires after the recovery.
    private void DiscardActionPoses()
    {
        ResetKnockbackTriggers();
        AnimatorInstance.ResetTrigger("OnAttack");
        _hasTimedAttack = false;
        _timedAttackClip = null;
        _hasOffHandAttack = false;
        _hasAimAttack = false;
        _hasObservedAttackState = false;
        _confirmedAttackWeapon = null;
        _attackWeaponPinned = false;
        _stancePoseActive = false;
        _consumptionPoseActive = false;
        _consumptionClipSeconds = 0f;
        ClearTemporalFacingDirection();
    }

    // While an opted-in consumable is being used, the main-hand layer plays its Drink clip at the phase derived
    // from the replicated timer, so every peer, late joiner and restored host shows the same pose. Completion,
    // interruption or any other loss of the timer hands the layer back to locomotion in phase with the body.
    private void RefreshConsumptionPose()
    {
        if (TryGetConsumptionClipSeconds(out float clipSeconds))
        {
            _consumptionPoseActive = true;
            _consumptionClipSeconds = clipSeconds;
            AnimatorInstance.Play(ConsumeStateHash, _mainHandCombatLayerIndex,
                clipSeconds / ConsumableUseAnimationTiming.ClipLengthSeconds);
            AnimatorInstance.Update(0f);
            return;
        }

        if (!_consumptionPoseActive) return;
        _consumptionPoseActive = false;
        _consumptionClipSeconds = 0f;
        if (_mainHandCombatLayerIndex >= 0) ResumeMainHandLocomotion(AnimatorInstance, _mainHandCombatLayerIndex);
    }

    private bool TryGetConsumptionClipSeconds(out float clipSeconds)
    {
        clipSeconds = 0f;
        if (_mainHandCombatLayerIndex < 0) CacheCombatLayerIndex();
        if (_mainHandCombatLayerIndex < 0 || _presentationState == null ||
            !_presentationState.TryGetConsumingDefinition(out LootDefinition loot) ||
            loot.ConsumableDefinition == null ||
            loot.ConsumableDefinition.UseAnimation != ConsumableUseAnimation.Drink ||
            !AnimatorInstance.HasState(_mainHandCombatLayerIndex, ConsumeStateHash) ||
            !_presentationState.TryGetConsumptionRemainingSeconds(out float remaining))
        {
            return false;
        }

        return ConsumableUseAnimationTiming.TryGetClipSeconds(
            remaining, loot.ConsumableDefinition.ConsumptionDurationSeconds, out clipSeconds);
    }

    // Plays the knockback reaction on every observed knockback. The first observation only sets the baseline, so a
    // peer that joins late does not replay knockbacks that happened before it spawned the avatar.
    private void RefreshKnockbackReaction(bool isDowned)
    {
        if (_aimSource == null || !_aimSource.TryGetKnockbackSequence(out int sequence))
        {
            _hasKnockbackBaseline = false;
            return;
        }

        if (_hasKnockbackBaseline && sequence != _observedKnockbackSequence && !isDowned)
        {
            TriggerKnockback();
        }

        _observedKnockbackSequence = sequence;
        _hasKnockbackBaseline = true;
    }

    protected override void CacheDependencies()
    {
        base.CacheDependencies();
        _combatController ??= GetComponentInParent<PlayerCombatNetworkController>();
        _equipmentSource ??= GetComponentInParent<PlayerWeaponEquipmentNetworkController>();
        _shieldDefense ??= GetComponentInParent<PlayerShieldDefenseNetworkController>();
        _aimSource ??= GetComponentInParent<PlayerMovementNetworkController>();
    }

    private void SubscribeToCombat()
    {
        if (_subscribedCombatController == _presentationState)
        {
            return;
        }

        UnsubscribeFromCombat();
        _subscribedCombatController = _presentationState;
        if (_subscribedCombatController != null)
        {
            _subscribedCombatController.AttackPerformed += OnAttackPerformed;
            _subscribedCombatController.AttackPresentationResumed += OnAttackPerformed;
        }
    }

    private void UnsubscribeFromCombat()
    {
        if (_subscribedCombatController != null)
        {
            _subscribedCombatController.AttackPerformed -= OnAttackPerformed;
            _subscribedCombatController.AttackPresentationResumed -= OnAttackPerformed;
            _subscribedCombatController = null;
        }
    }

    private void OnAttackPerformed(AttackPerformedEvent attackEvent)
    {
        if (IsDowned())
        {
            return;
        }

        if (IsRecoveringFromDowned)
        {
            EndRecovery();
        }

        if (attackEvent.IsOffHand)
        {
            _offHandAttack = attackEvent;
            _hasOffHandAttack = true;
            return;
        }
        _aimAttack = attackEvent;
        _hasAimAttack = true;
        if (AnimatorInstance == null)
        {
            return;
        }

        _hasTimedAttack = false;
        _timedAttackClip = null;
        _attackWeaponPinned = _presentationState != null &&
            _presentationState.TryGetWeaponByCatalogIndexPlusOne(
                attackEvent.WeaponCatalogIndexPlusOne, out _confirmedAttackWeapon);
        if (!_attackWeaponPinned)
        {
            _confirmedAttackWeapon = null;
        }
        RefreshAttackAnimation();
        ApplyTemporalFacingDirection(attackEvent.Direction);
        _hasObservedAttackState = false;
        if (attackEvent.HasReleaseTimeline && _attackWeaponPinned && _activeWeapon.Presentation.HasGenericAttack)
        {
            CharacterVisualDirection facing = CharacterVisualDirectionResolver.Resolve(attackEvent.Direction);
            int index = facing switch
            {
                CharacterVisualDirection.North => 0, CharacterVisualDirection.NorthEast => 1,
                CharacterVisualDirection.NorthWest => 2, CharacterVisualDirection.South => 3,
                CharacterVisualDirection.SouthEast => 4, _ => 5
            };
            _timedAttack = attackEvent;
            _timedAttackClip = _activeWeapon.Presentation.GetAttackClip(index);
            _authoredReleaseSeconds = _activeWeapon.AttackReleaseSeconds;
            _drawnClipSeconds = _activeWeapon.AimStanceDrawnClipSeconds;
            _hasTimedAttack = true;
            AnimatorInstance.ResetTrigger("OnAttack");
            RefreshTimedAttack();
        }
        else
        {
            TriggerAttack(); // Attacks without a release timeline (legacy or enemy consumers) keep the trigger route.
        }
    }

    // While the aim stance is held with a stance weapon, the main-hand layer plays the weapon's own attack clip in
    // the aim bucket: from its start to the drawn frame over the draw time, then holding that frame. The same
    // absolute-phase mechanism as a timed attack, driven from the replicated stance, so proxies show it too.
    // Returns whether the drawn pose is being presented.
    private bool RefreshAimStancePose()
    {
        if (TryGetAimStancePose(out AnimationClip clip, out float clipSeconds))
        {
            _stancePoseActive = true;
            _stanceClipSeconds = clipSeconds;
            AnimatorInstance.Play(AttackStateHash, _mainHandCombatLayerIndex, clipSeconds / clip.length);
            AnimatorInstance.Update(0f);
            return true;
        }

        if (_stancePoseActive)
        {
            _stancePoseActive = false;
            if (_mainHandCombatLayerIndex >= 0)
            {
                ResumeMainHandLocomotion(AnimatorInstance, _mainHandCombatLayerIndex);
            }
        }

        return false;
    }

    private void RefreshAimStanceBlend()
    {
        float blend = 0f;
        float pin = 0f;
        if (PlayerAimStanceRules.WeaponAllows(_activeWeapon))
        {
            if (_hasTimedAttack && _timedAttack.IsAimed)
            {
                blend = 1f;
                pin = TryGetPresentedAttackSeconds(out float seconds) && seconds < _authoredReleaseSeconds ? 1f : 0f;
            }
            else if (_presentationState != null && _presentationState.TryGetAimStanceElapsedSeconds(out float elapsed))
            {
                blend = AimStanceDraw.Progress(elapsed, _activeWeapon.AimStanceDrawSeconds);
                pin = _hasTimedAttack ? 0f : blend;
            }
        }

        _aimStanceBlend = blend;
        _stringHandPinWeight = pin;
    }

    private bool TryGetAimStancePose(out AnimationClip clip, out float clipSeconds)
    {
        clip = null;
        clipSeconds = 0f;
        if (_mainHandCombatLayerIndex < 0)
        {
            CacheCombatLayerIndex();
        }

        if (_mainHandCombatLayerIndex < 0 || _hasTimedAttack || !PlayerAimStanceRules.WeaponAllows(_activeWeapon) ||
            !_activeWeapon.Presentation.HasGenericAttack || _attackOverrides == null ||
            _presentationState == null || !_presentationState.TryGetAimStanceElapsedSeconds(out float elapsed))
        {
            return false;
        }

        CharacterVisualDirection facing = CharacterVisualDirectionResolver.Resolve(VisualFacingDirection);
        int index = facing switch
        {
            CharacterVisualDirection.North => 0, CharacterVisualDirection.NorthEast => 1,
            CharacterVisualDirection.NorthWest => 2, CharacterVisualDirection.South => 3,
            CharacterVisualDirection.SouthEast => 4, _ => 5
        };
        clip = _activeWeapon.Presentation.GetAttackClip(index);
        if (clip == null || clip.length <= 0f)
        {
            return false;
        }

        clipSeconds = AimStanceDraw.DrawClipSeconds(
            elapsed, _activeWeapon.AimStanceDrawSeconds, _activeWeapon.AimStanceDrawnClipSeconds);
        return true;
    }

    private void RefreshTimedAttack()
    {
        if (_mainHandCombatLayerIndex < 0) CacheCombatLayerIndex();
        if (_mainHandCombatLayerIndex < 0) return;
        if (!TryGetPresentedAttackSeconds(out float seconds))
        {
            _hasTimedAttack = false;
            _timedAttackClip = null;
            _confirmedAttackWeapon = null;
            _attackWeaponPinned = false;
            ClearTemporalFacingDirection();
            ResumeMainHandLocomotion(AnimatorInstance, _mainHandCombatLayerIndex);
            RefreshAttackAnimation();
            return;
        }
        // Absolute phase on every observation, including late joins and migrated wind-ups.
        // The main-hand layer alone is sought; locomotion and off-hand defense keep running.
        AnimatorInstance.Play(AttackStateHash, _mainHandCombatLayerIndex, seconds / _timedAttackClip.length);
        AnimatorInstance.Update(0f);
    }

    /// <summary>
    /// Hands the main-hand layer back to locomotion after it was sought alone. The body clips key the grip the weapon
    /// hangs from while this layer draws the hand, so it rejoins the body's state at the body's phase; restarting its
    /// own cycle would leave the drawn hand and the held weapon a fixed fraction of a step apart from then on.
    /// </summary>
    internal static void ResumeMainHandLocomotion(Animator animator, int mainHandLayer)
    {
        AnimatorStateInfo body = animator.GetCurrentAnimatorStateInfo(BodyLayerIndex);
        if (body.fullPathHash == BodyMovementStateHash)
            animator.Play(MovementStateHash, mainHandLayer, body.normalizedTime);
        else if (body.fullPathHash == BodyIdleStateHash)
            animator.Play(IdleStateHash, mainHandLayer, body.normalizedTime);
        else
            animator.Play(IdleStateHash, mainHandLayer, 0f);
        // Apply the seek now, as the attack seeks do: deferred to the next Update it would start one frame behind.
        animator.Update(0f);
    }

    private void RefreshCombatParameters()
    {
        if (AnimatorInstance == null)
        {
            return;
        }

        RefreshAttackAnimation();
        AnimatorInstance.SetBool(IsDefendingHash, IsDefending());
    }

    // Mirrors the replicated sprint state. Gameplay alone decides when sprint applies (input, Stamina,
    // action gates); presentation only picks the Sprint clips while the character is seen moving.
    private void RefreshSprintBlend()
    {
        if (AnimatorInstance == null)
        {
            return;
        }

        bool sprinting = _presentationState != null && _presentationState.IsSprinting && IsLocomotionMoving;
        AnimatorInstance.SetFloat(SprintBlendHash, sprinting ? 1f : 0f);
    }

    // Mirrors the replicated defense state; gameplay alone decides when it holds.
    private bool IsDefending()
    {
        return _presentationState != null && _presentationState.IsDefending;
    }

    private void RefreshAttackAnimation()
    {
        WeaponDefinition weapon = _attackWeaponPinned
            ? _confirmedAttackWeapon.WeaponDefinition : null;
        if (!_attackWeaponPinned && CanReadEquipmentState() &&
            _presentationState.TryGetEquippedDefinition(out LootDefinition definition) &&
            definition != null)
        {
            weapon = definition.WeaponDefinition;
        }

        if (_activeWeapon != weapon ||
            _activeAttackSet != (weapon != null ? weapon.Presentation.AttackAnimationSet : null) ||
            (_baseController == null && AnimatorInstance.runtimeAnimatorController != null))
        {
            RefreshAttackOverrides(weapon);
        }

        AnimatorInstance.SetBool(HasGenericAttackHash, weapon != null &&
            weapon.Presentation.HasGenericAttack && _attackOverrides != null);
    }

    private void RefreshAttackOverrides(WeaponDefinition weapon)
    {
        _activeWeapon = weapon;
        _activeAttackSet = weapon != null ? weapon.Presentation.AttackAnimationSet : null;
        RuntimeAnimatorController currentController = AnimatorInstance.runtimeAnimatorController;
        if (_baseController == null)
        {
            _baseController = currentController;
        }

        if (weapon == null || !weapon.Presentation.HasGenericAttack || _baseController == null)
        {
            if (_attackOverrides != null)
            {
                for (int index = 0; index < AttackDirections.Length; index++)
                {
                    _attackOverrides[_placeholderClips[index]] = _placeholderClips[index];
                }
            }
            return;
        }

        if (_attackOverrides == null)
        {
            AnimationClip[] clips = _baseController.animationClips;
            _placeholderClips = new AnimationClip[AttackDirections.Length];
            for (int index = 0; index < AttackDirections.Length; index++)
            {
                string name = "GenericAttack_" + AttackDirections[index];
                for (int clipIndex = 0; clipIndex < clips.Length; clipIndex++)
                {
                    if (clips[clipIndex].name == name)
                    {
                        _placeholderClips[index] = clips[clipIndex];
                        break;
                    }
                }
                if (_placeholderClips[index] == null)
                {
                    Debug.LogError($"Missing generic attack placeholder {name}.", this);
                    _placeholderClips = null;
                    return;
                }
            }
            _attackOverrides = new AnimatorOverrideController(_baseController);
        }

        for (int index = 0; index < AttackDirections.Length; index++)
        {
            _attackOverrides[_placeholderClips[index]] = weapon.Presentation.GetAttackClip(index);
        }
        if (AnimatorInstance.runtimeAnimatorController != _attackOverrides)
        {
            AnimatorInstance.runtimeAnimatorController = _attackOverrides;
        }
    }

    private bool CanReadEquipmentState()
    {
        return _presentationState != null && _presentationState.IsEquipmentReadable;
    }

    private void CacheCombatLayerIndex()
    {
        _mainHandCombatLayerIndex = AnimatorInstance != null
            ? AnimatorInstance.GetLayerIndex(MainHandCombatLayerName)
            : -1;
    }

    private void RefreshAttackFacingLifetime()
    {
        if (_mainHandCombatLayerIndex < 0)
        {
            CacheCombatLayerIndex();
        }

        if (_mainHandCombatLayerIndex < 0)
        {
            return;
        }

        bool isInAttack =
            AnimatorInstance.GetCurrentAnimatorStateInfo(_mainHandCombatLayerIndex).IsTag("Attack") ||
            AnimatorInstance.IsInTransition(_mainHandCombatLayerIndex) &&
            AnimatorInstance.GetNextAnimatorStateInfo(_mainHandCombatLayerIndex).IsTag("Attack");
        if (isInAttack)
        {
            _hasObservedAttackState = true;
            return;
        }

        if (_hasObservedAttackState)
        {
            _hasObservedAttackState = false;
            ClearTemporalFacingDirection();
            _confirmedAttackWeapon = null;
            _attackWeaponPinned = false;
            RefreshAttackAnimation();
        }
    }

    private float SampleLocomotionPlaybackRate(
        Vector2 currentVisualPosition,
        float deltaTime)
    {
        if (!IsFinite(currentVisualPosition))
        {
            ResetVisualPositionSample();
            return DefaultLocomotionPlaybackRate;
        }

        if (!_hasPreviousVisualPosition)
        {
            _previousVisualPosition = currentVisualPosition;
            _hasPreviousVisualPosition = true;
            return DefaultLocomotionPlaybackRate;
        }

        Vector2 previousVisualPosition = _previousVisualPosition;
        _previousVisualPosition = currentVisualPosition;

        return CalculateLocomotionPlaybackRate(
            previousVisualPosition,
            currentVisualPosition,
            deltaTime,
            _referenceMovementSpeed);
    }

    private static float CalculateLocomotionPlaybackRate(
        Vector2 previousVisualPosition,
        Vector2 currentVisualPosition,
        float deltaTime,
        float referenceMovementSpeed)
    {
        if (!IsFinite(previousVisualPosition) ||
            !IsFinite(currentVisualPosition) ||
            !IsFinite(deltaTime) ||
            deltaTime <= 0f ||
            !IsFinite(referenceMovementSpeed) ||
            referenceMovementSpeed <= 0f)
        {
            return DefaultLocomotionPlaybackRate;
        }

        float distance = Vector2.Distance(
            previousVisualPosition,
            currentVisualPosition);

        if (!IsFinite(distance))
        {
            return DefaultLocomotionPlaybackRate;
        }

        float visualMovementSpeed = distance / deltaTime;
        if (!IsFinite(visualMovementSpeed))
        {
            return DefaultLocomotionPlaybackRate;
        }

        float playbackRate = visualMovementSpeed / referenceMovementSpeed;
        return IsFinite(playbackRate)
            ? playbackRate
            : DefaultLocomotionPlaybackRate;
    }

    private void ResetVisualPositionSample()
    {
        _previousVisualPosition = default;
        _hasPreviousVisualPosition = false;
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

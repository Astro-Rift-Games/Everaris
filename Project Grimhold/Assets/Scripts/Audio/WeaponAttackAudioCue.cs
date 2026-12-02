/// <summary>
/// Pure presentation cue state for one confirmed weapon attack timeline (melee swing or ranged
/// wind-up charge + release). Synchronizes exact clip marker timing against the replicated combat
/// clock without depending on Unity Animator AnimationEvent callbacks.
/// </summary>
public sealed class WeaponAttackAudioCue
{
    private bool _hasAttack;
    private bool _releaseTriggered;
    private bool _chargeConsumed;

    public bool Active { get; private set; }
    public AttackPerformedEvent Attack { get; private set; }
    public uint WeaponSwitchId { get; private set; }
    public float TriggerClipSeconds { get; private set; }
    public float AuthoredReleaseSeconds { get; private set; }
    public float DrawnClipSeconds { get; private set; }
    public uint ChargePlayingId { get; private set; }

    public bool Accept(
        in AttackPerformedEvent attack,
        uint weaponSwitchId,
        float triggerClipSeconds,
        float authoredReleaseSeconds,
        float drawnClipSeconds,
        bool resumed = false)
    {
        if (_hasAttack &&
            attack.Sequence == Attack.Sequence &&
            attack.SimulationTick == Attack.SimulationTick &&
            attack.AttackerId.Equals(Attack.AttackerId) &&
            attack.SourceSlot == Attack.SourceSlot)
        {
            return false;
        }

        Attack = attack;
        WeaponSwitchId = weaponSwitchId;
        TriggerClipSeconds = AttackTiming.IsFinite(triggerClipSeconds) && triggerClipSeconds >= 0f
            ? triggerClipSeconds
            : 0f;
        AuthoredReleaseSeconds = AttackTiming.IsFinite(authoredReleaseSeconds) && authoredReleaseSeconds >= 0f
            ? authoredReleaseSeconds
            : 0f;
        DrawnClipSeconds = AttackTiming.IsFinite(drawnClipSeconds) && drawnClipSeconds >= 0f
            ? drawnClipSeconds
            : 0f;

        _hasAttack = true;
        Active = !resumed;
        _releaseTriggered = resumed;
        // Aimed ranged shots were already drawn during Aim Stance; melee never plays ranged charge.
        _chargeConsumed = resumed || attack.AttackType != AttackType.Ranged || attack.IsAimed;
        return true;
    }

    public void SetChargePlayingId(uint playingId) => ChargePlayingId = playingId;

    public uint ConsumeChargePlayingId()
    {
        uint id = ChargePlayingId;
        ChargePlayingId = WwiseIdHash.InvalidId;
        return id;
    }

    public void Evaluate(float elapsedSeconds, out bool shouldStartCharge, out bool shouldTriggerRelease)
    {
        shouldStartCharge = false;
        shouldTriggerRelease = false;

        if (!Active || _releaseTriggered || !AttackTiming.IsFinite(elapsedSeconds) || elapsedSeconds < 0f)
        {
            return;
        }

        float clipSeconds;
        if (!Attack.HasReleaseTimeline)
        {
            clipSeconds = TriggerClipSeconds;
        }
        else if (Attack.IsAimed)
        {
            clipSeconds = AttackTiming.AimedClipSeconds(
                elapsedSeconds, Attack.ScheduledWindupSeconds, AuthoredReleaseSeconds, DrawnClipSeconds);
        }
        else
        {
            clipSeconds = AttackTiming.ClipSeconds(
                elapsedSeconds, Attack.ScheduledWindupSeconds, AuthoredReleaseSeconds);
        }

        bool reachedTrigger = !Attack.HasReleaseTimeline || clipSeconds >= TriggerClipSeconds;

        if (!reachedTrigger &&
            !_chargeConsumed &&
            Attack.AttackType == AttackType.Ranged &&
            !Attack.IsAimed &&
            Attack.HasReleaseTimeline &&
            Attack.ScheduledWindupSeconds > 0f &&
            elapsedSeconds < Attack.ScheduledWindupSeconds)
        {
            _chargeConsumed = true;
            shouldStartCharge = true;
        }

        if (reachedTrigger)
        {
            _releaseTriggered = true;
            _chargeConsumed = true;
            Active = false;
            shouldTriggerRelease = true;
        }
    }

    public void Cancel()
    {
        Active = false;
        _releaseTriggered = true;
        _chargeConsumed = true;
    }

    public void Suspend()
    {
        Cancel();
    }
}

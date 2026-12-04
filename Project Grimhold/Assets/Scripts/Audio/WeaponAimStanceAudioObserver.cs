/// <summary>
/// Pure presentation observer for replicated ranged Aim Stance (bow draw / crossbow / staff aim).
/// Seeds silently on the first readable frame (spawn, late join, Host Migration), posts
/// Weapon_Charge_Main on live stance entry, and stops the active playing ID on cancellation,
/// aimed release, or disable.
/// </summary>
public sealed class WeaponAimStanceAudioObserver
{
    public const int DefaultStopFadeMs = 50;

    private bool _seeded;
    private bool _wasAimStance;
    private int _lastStartTick = AimStanceDraw.NoStart;
    private uint _chargePlayingId;

    public bool IsSeeded => _seeded;
    public uint ActiveChargePlayingId => _chargePlayingId;

    public void Observe(
        bool isReadable,
        bool isAimStance,
        int aimStanceStartTick,
        uint mainWeaponSwitchId,
        IWwiseWeaponAudioSink sink)
    {
        if (!isReadable || sink == null)
        {
            return;
        }

        if (!_seeded)
        {
            _seeded = true;
            _wasAimStance = isAimStance;
            _lastStartTick = aimStanceStartTick;
            return;
        }

        bool startedNewStance = isAimStance &&
            (!_wasAimStance || (aimStanceStartTick >= 0 && aimStanceStartTick != _lastStartTick));
        bool exitedStance = !isAimStance && _wasAimStance;

        _wasAimStance = isAimStance;
        _lastStartTick = aimStanceStartTick;

        if (startedNewStance)
        {
            StopActiveCharge(sink);
            if (mainWeaponSwitchId != WwiseIdHash.InvalidId)
            {
                sink.SetWeaponSwitch(WeaponAudioHand.Main, mainWeaponSwitchId);
            }

            _chargePlayingId = sink.PostWeaponCharge(WeaponAudioHand.Main);
            return;
        }

        if (exitedStance)
        {
            StopActiveCharge(sink);
        }
    }

    /// <summary>Stops any active aim-stance draw sound when an aimed shot releases.</summary>
    public void NotifyAimedRelease(IWwiseWeaponAudioSink sink)
    {
        if (sink == null)
        {
            _chargePlayingId = WwiseIdHash.InvalidId;
            return;
        }

        StopActiveCharge(sink);
    }

    public void Reset(IWwiseWeaponAudioSink sink = null)
    {
        if (sink != null)
        {
            StopActiveCharge(sink);
        }
        else
        {
            _chargePlayingId = WwiseIdHash.InvalidId;
        }

        _seeded = false;
        _wasAimStance = false;
        _lastStartTick = AimStanceDraw.NoStart;
    }

    private void StopActiveCharge(IWwiseWeaponAudioSink sink)
    {
        if (_chargePlayingId == WwiseIdHash.InvalidId)
        {
            return;
        }

        uint playingId = _chargePlayingId;
        _chargePlayingId = WwiseIdHash.InvalidId;
        sink.StopPlayingId(playingId, DefaultStopFadeMs);
    }
}

/// <summary>
/// Pure presentation observer for replicated active weapon equipment.
/// Seeds Wwise switches silently on the first readable frame (spawn, late join, Host Migration)
/// and posts generic Main/Off equip events only on live active-hand changes or weapon set swaps.
/// Caches the last sent switch per hand to avoid redundant Wwise calls.
/// </summary>
public sealed class WeaponEquipmentAudioObserver
{
    private bool _seeded;
    private int _lastRevision;
    private WeaponSetSlot _activeSet;
    private uint _currentMainSwitchId;
    private uint _currentOffSwitchId;
    private uint _lastSentMainSwitchId;
    private uint _lastSentOffSwitchId;

    public bool IsSeeded => _seeded;

    public void Reset()
    {
        _seeded = false;
        _lastRevision = int.MinValue;
        _activeSet = WeaponSetSlot.None;
        _currentMainSwitchId = WwiseIdHash.InvalidId;
        _currentOffSwitchId = WwiseIdHash.InvalidId;
        _lastSentMainSwitchId = WwiseIdHash.InvalidId;
        _lastSentOffSwitchId = WwiseIdHash.InvalidId;
    }

    public void Observe(
        bool isReadable,
        int equipmentRevision,
        WeaponSetSlot activeSet,
        uint mainHandSwitchId,
        uint offHandSwitchId,
        IWwiseWeaponAudioSink sink)
    {
        if (!isReadable || sink == null)
        {
            return;
        }

        if (!_seeded)
        {
            _seeded = true;
            _lastRevision = equipmentRevision;
            _activeSet = activeSet;
            _currentMainSwitchId = mainHandSwitchId;
            _currentOffSwitchId = offHandSwitchId;

            if (mainHandSwitchId != WwiseIdHash.InvalidId)
            {
                sink.SetWeaponSwitch(WeaponAudioHand.Main, mainHandSwitchId);
                _lastSentMainSwitchId = mainHandSwitchId;
            }

            if (offHandSwitchId != WwiseIdHash.InvalidId)
            {
                sink.SetWeaponSwitch(WeaponAudioHand.Off, offHandSwitchId);
                _lastSentOffSwitchId = offHandSwitchId;
            }

            return;
        }

        bool setChanged = activeSet != _activeSet;
        bool mainChanged = mainHandSwitchId != _currentMainSwitchId;
        bool offChanged = offHandSwitchId != _currentOffSwitchId;

        if (!setChanged && !mainChanged && !offChanged && equipmentRevision == _lastRevision)
        {
            return;
        }

        _lastRevision = equipmentRevision;
        _activeSet = activeSet;
        _currentMainSwitchId = mainHandSwitchId;
        _currentOffSwitchId = offHandSwitchId;

        if (mainHandSwitchId != WwiseIdHash.InvalidId)
        {
            if (mainHandSwitchId != _lastSentMainSwitchId)
            {
                sink.SetWeaponSwitch(WeaponAudioHand.Main, mainHandSwitchId);
                _lastSentMainSwitchId = mainHandSwitchId;
            }

            if (mainChanged || setChanged)
            {
                sink.PostWeaponEquip(WeaponAudioHand.Main);
            }
        }

        if (offHandSwitchId != WwiseIdHash.InvalidId)
        {
            if (offHandSwitchId != _lastSentOffSwitchId)
            {
                sink.SetWeaponSwitch(WeaponAudioHand.Off, offHandSwitchId);
                _lastSentOffSwitchId = offHandSwitchId;
            }

            if (offChanged || setChanged)
            {
                sink.PostWeaponEquip(WeaponAudioHand.Off);
            }
        }
    }
}

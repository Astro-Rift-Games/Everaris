/// <summary>
/// Boundary for posting weapon Wwise switches and events using precomputed numeric IDs
/// (never runtime strings). Enables deterministic EditMode tests without native Wwise runtime.
/// </summary>
public interface IWwiseWeaponAudioSink
{
    void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId);

    void PostWeaponEquip(WeaponAudioHand hand);

    void PostAttackSwing(WeaponAudioHand hand);

    uint PostWeaponCharge(WeaponAudioHand hand);

    void PostWeaponRelease(WeaponAudioHand hand);

    void StopPlayingId(uint playingId, int fadeOutMs);
}

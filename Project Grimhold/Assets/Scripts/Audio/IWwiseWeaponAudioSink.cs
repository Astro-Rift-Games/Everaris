/// <summary>
/// Boundary for posting weapon equipment Wwise switches and events using precomputed numeric IDs
/// (never runtime strings). Enables deterministic EditMode tests without native Wwise runtime.
/// </summary>
public interface IWwiseWeaponAudioSink
{
    void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId);

    void PostWeaponEquip(WeaponAudioHand hand);
}

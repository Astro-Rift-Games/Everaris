using UnityEngine;

/// <summary>
/// Boundary for posting player Wwise switches and events using precomputed numeric IDs
/// (never runtime strings). Enables deterministic EditMode tests without native Wwise runtime.
/// </summary>
public interface IWwiseWeaponAudioSink
{
    void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId);

    void SetPlayerArmorMaterialSwitch(uint materialSwitchId);

    void SetPlayerBootsMaterialSwitch(uint bootsMaterialSwitchId);

    void PostWeaponEquip(WeaponAudioHand hand);

    void PostAttackSwing(WeaponAudioHand hand);

    void PostAttackHit(WeaponAudioHand hand, uint weaponSwitchId, uint materialSwitchId, GameObject targetEmitter, Vector3 worldPosition);

    uint PostWeaponCharge(WeaponAudioHand hand);

    void PostWeaponRelease(WeaponAudioHand hand);

    void PostPlayerStep(uint groundMaterialSwitchId);

    void PostShieldAttackBlocked();

    void StopPlayingId(uint playingId, int fadeOutMs);
}

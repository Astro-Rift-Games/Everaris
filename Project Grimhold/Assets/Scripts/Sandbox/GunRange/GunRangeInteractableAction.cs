#if UNITY_EDITOR || DEVELOPMENT_BUILD
/// <summary>
/// Actions triggered by physical interactable QA pedestals in the Gun-Range scene.
/// </summary>
public enum GunRangeInteractableAction : byte
{
    ResetScene = 0,
    UnlockAllAbilities = 1,
    RefillPlayerAndCooldowns = 2,
    DamageOrDownPlayer = 3,
    ToggleMusicMute = 4,
    SpawnLiveCombatWave = 5,
    ClearLiveCombatWave = 6,
    CycleRiftPressurePhase = 7
}
#endif

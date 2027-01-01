/// <summary>Load state of the weapon in hand as a viewer sees it. None means the weapon does not use reload.</summary>
public enum WeaponReloadPhase : byte
{
    None = 0,
    Loaded = 1,
    Unloaded = 2,
    Reloading = 3
}

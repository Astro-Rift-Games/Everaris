/// <summary>
/// Pure Wwise AkUniqueID (32-bit FNV-1 lowercase ASCII) computation and precomputed IDs
/// for weapon switches and events. Avoids string parameters and heap allocations in hot paths.
/// </summary>
public static class WwiseIdHash
{
    public const uint InvalidId = 0u;

    private const uint FnvOffsetBasis = 2166136261u;
    private const uint FnvPrime = 16777619u;

    public static readonly uint WeaponMainSwitchGroupId = Compute("WeaponMain");
    public static readonly uint WeaponOffSwitchGroupId = Compute("WeaponOff");

    public static readonly uint EquipWeaponMainEventId = Compute("Equip_Weapon_Main");
    public static readonly uint EquipWeaponOffEventId = Compute("Equip_Weapon_Off");

    public static readonly uint AttackSwingMainEventId = Compute("Attack_Swing_Main");
    public static readonly uint AttackSwingOffEventId = Compute("Attack_Swing_Off");

    public static readonly uint WeaponChargeMainEventId = Compute("Weapon_Charge_Main");
    public static readonly uint WeaponChargeOffEventId = Compute("Weapon_Charge_Off");

    public static readonly uint WeaponReleaseMainEventId = Compute("Weapon_Release_Main");
    public static readonly uint WeaponReleaseOffEventId = Compute("Weapon_Release_Off");

    /// <summary>
    /// Computes the deterministic Wwise AkUniqueID for an ASCII identifier (case-insensitive).
    /// Returns <see cref="InvalidId"/> for null, empty or whitespace input.
    /// </summary>
    public static uint Compute(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return InvalidId;
        }

        unchecked
        {
            uint hash = FnvOffsetBasis;
            for (int i = 0; i < identifier.Length; i++)
            {
                char c = identifier[i];
                if (c >= 'A' && c <= 'Z')
                {
                    c = (char)(c + 32);
                }

                hash *= FnvPrime;
                hash ^= (byte)c;
            }

            return hash;
        }
    }
}

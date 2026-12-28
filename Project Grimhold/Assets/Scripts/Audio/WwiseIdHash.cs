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

    public static readonly uint AttackHitMainEventId = Compute("Attack_Hit_Main");
    public static readonly uint AttackHitOffEventId = Compute("Attack_Hit_Off");
    public static readonly uint AttackHitProjectileEventId = Compute("Attack_Hit_Projectile");

    public static readonly uint PlayerStepEventId = Compute("Player_Step");
    public static readonly uint ShieldAttackBlockedEventId = Compute("ShieldAttackBlocked");

    public static readonly uint MaterialSwitchGroupId = Compute("Material");
    public static readonly uint PlayerBootsMaterialSwitchGroupId = Compute("PlayerBootsMaterial");
    public static readonly uint GroundMaterialSwitchGroupId = Compute("GroundMaterial");
    public static readonly uint MaterialWallSwitchId = Compute("Wall");
    public static readonly uint MaterialClothSwitchId = Compute("Cloth");
    public static readonly uint MaterialLeatherSwitchId = Compute("Leather");
    public static readonly uint MaterialLeatherClothSwitchId = Compute("LeatherCloth");
    public static readonly uint MaterialPlateSwitchId = Compute("Plate");
    public static readonly uint MaterialChainMailSwitchId = Compute("ChainMail");
    public static readonly uint MaterialShieldSwitchId = Compute("Shield");
    public static readonly uint MaterialGrassSwitchId = Compute("Grass");
    public static readonly uint MaterialGravelSwitchId = Compute("Gravel");
    public static readonly uint MaterialStoneSwitchId = Compute("Stone");
    public static readonly uint MaterialGhostSwitchId = Compute("Ghost");
    public static readonly uint MaterialWoodSwitchId = Compute("Wood");
    public static readonly uint MaterialCeramicSwitchId = Compute("Ceramic");
    public static readonly uint MaterialMetalSwitchId = Compute("Metal");

    public static readonly uint VolumeMasterRtpcId = Compute("Volume_Master");
    public static readonly uint VolumeMusicRtpcId = Compute("Volume_Music");
    public static readonly uint VolumeSfxRtpcId = Compute("Volume_Sfx");

    public static readonly uint EnemyTypeSwitchGroupId = Compute("EnemyType");
    public static readonly uint EnemyTypeSkeletonSwitchId = Compute("skeleton");
    public static readonly uint EnemyTypeSlimeSwitchId = Compute("slime");
    public static readonly uint EnemyTypeSpecterSwitchId = Compute("specter");
    public static readonly uint EnemyTypeBoneGolemSwitchId = Compute("bone_golem");

    public static readonly uint EnemyDamageTakenEventId = Compute("Enemy_Damage_Taken");
    public static readonly uint EnemyDamageImmuneEventId = Compute("Enemy_Damage_Immune");
    public static readonly uint EnemyDeathEventId = Compute("Enemy_Death");
    public static readonly uint EnemyAttackEventId = Compute("Enemy_Attack");
    public static readonly uint EnemyStepEventId = Compute("Enemy_Step");

    public static readonly uint DestructibleTypeSwitchGroupId = Compute("DestructibleType");
    public static readonly uint DestructibleWoodCrateSwitchId = Compute("wood_crate");
    public static readonly uint DestructibleCeramicJarSwitchId = Compute("ceramic_jar");
    public static readonly uint DestructibleBreakableFloorSwitchId = Compute("breakable_floor");

    public static readonly uint DestructibleDamageEventId = Compute("Destructible_Damage");
    public static readonly uint DestructibleBreakEventId = Compute("Destructible_Break");
    public static readonly uint DestructibleWarningEventId = Compute("Destructible_Warning");

    public static uint GetMaterialSwitchId(AudioSurface surface) => surface switch
    {
        AudioSurface.Wall => MaterialWallSwitchId,
        AudioSurface.Cloth => MaterialClothSwitchId,
        AudioSurface.Leather => MaterialLeatherSwitchId,
        AudioSurface.LeatherCloth => MaterialLeatherClothSwitchId,
        AudioSurface.Plate => MaterialPlateSwitchId,
        AudioSurface.ChainMail => MaterialChainMailSwitchId,
        AudioSurface.Shield => MaterialShieldSwitchId,
        AudioSurface.Grass => MaterialGrassSwitchId,
        AudioSurface.Gravel => MaterialGravelSwitchId,
        AudioSurface.Stone => MaterialStoneSwitchId,
        AudioSurface.Ghost => MaterialGhostSwitchId,
        AudioSurface.Wood => MaterialWoodSwitchId,
        AudioSurface.Ceramic => MaterialCeramicSwitchId,
        AudioSurface.Metal => MaterialMetalSwitchId,
        _ => MaterialWallSwitchId
    };

    /// <summary>
    /// Maps player armor and boot <see cref="AudioSurface"/> values to the three Wwise armor
    /// material switches requested by Audio Design (<c>cloth</c>, <c>leather</c>, <c>plate</c>).
    /// </summary>
    public static uint GetPlayerClothLeatherPlateSwitchId(AudioSurface surface) => surface switch
    {
        AudioSurface.Plate or AudioSurface.ChainMail => MaterialPlateSwitchId,
        AudioSurface.Leather or AudioSurface.LeatherCloth => MaterialLeatherSwitchId,
        _ => MaterialClothSwitchId
    };

    public static uint GetEnemyTypeSwitchId(EnemyAudioType enemyType) => enemyType switch
    {
        EnemyAudioType.Skeleton => EnemyTypeSkeletonSwitchId,
        EnemyAudioType.Slime => EnemyTypeSlimeSwitchId,
        EnemyAudioType.Specter => EnemyTypeSpecterSwitchId,
        EnemyAudioType.BoneGolem => EnemyTypeBoneGolemSwitchId,
        _ => InvalidId
    };

    public static uint GetDestructibleTypeSwitchId(DestructibleAudioType destructibleType) => destructibleType switch
    {
        DestructibleAudioType.WoodCrate => DestructibleWoodCrateSwitchId,
        DestructibleAudioType.CeramicJar => DestructibleCeramicJarSwitchId,
        DestructibleAudioType.BreakableFloor => DestructibleBreakableFloorSwitchId,
        _ => InvalidId
    };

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

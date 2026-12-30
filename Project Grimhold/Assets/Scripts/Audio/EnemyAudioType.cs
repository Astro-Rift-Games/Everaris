/// <summary>
/// Unified Wwise <c>EnemyType</c> switch identifier for enemy audio events
/// (<c>Enemy_Damage_Taken</c>, <c>Enemy_Damage_Immune</c>, <c>Enemy_Death</c>,
/// <c>Enemy_Attack</c>, <c>Enemy_Step</c>). Avoids runtime strings.
/// </summary>
public enum EnemyAudioType
{
    None = 0,
    Skeleton = 1,
    Slime = 2,
    Specter = 3,
    BoneGolem = 4
}

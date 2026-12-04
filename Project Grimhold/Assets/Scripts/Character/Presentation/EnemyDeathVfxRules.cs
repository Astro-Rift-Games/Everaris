/// <summary>Creature family that decides which death effect an enemy plays. Authored per enemy prefab.</summary>
public enum EnemyDeathVfxFamily
{
    Unknown = 0,
    Undead = 1,
    Slime = 2,
}

/// <summary>Local death effect style. <see cref="None"/> means the enemy has no death effect.</summary>
public enum EnemyDeathVfxStyle
{
    None = 0,
    AshDissolve = 1,
    SlimeSplash = 2,
}

/// <summary>
/// Pure rules for the local enemy death effect (Catacombs game feel). Presentation only: the inputs are the confirmed
/// health cue from <see cref="HealthAudioObserver"/> (which already ignores the first sample, so a Host Migration
/// restore or late join of an already-dead enemy never replays, and reports each death once) and whether the local
/// viewer currently sees the enemy. The transition is consumed even while hidden, so an enemy that died out of sight
/// does not play its effect later when it becomes visible.
/// </summary>
public static class EnemyDeathVfxRules
{
    public static EnemyDeathVfxStyle StyleFor(EnemyDeathVfxFamily family)
    {
        switch (family)
        {
            case EnemyDeathVfxFamily.Undead: return EnemyDeathVfxStyle.AshDissolve;
            case EnemyDeathVfxFamily.Slime: return EnemyDeathVfxStyle.SlimeSplash;
            default: return EnemyDeathVfxStyle.None;
        }
    }

    /// <summary>
    /// Matches <c>EntityVisibilityPresenter.ApplyVisibility</c>: renderers are on while the applied alpha is above zero.
    /// </summary>
    public static bool IsVisible(float appliedAlpha) => appliedAlpha > 0f;

    public static bool ShouldPlay(HealthAudioCue cue, EnemyDeathVfxStyle style, bool isVisible)
    {
        return cue == HealthAudioCue.Death && style != EnemyDeathVfxStyle.None && isVisible;
    }
}

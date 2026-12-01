namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>
    /// Presentation-only animation families of the Catacombs Specter (TASK-361, art ART-30 to ART-32).
    /// <see cref="Hidden"/> has no animation: the body is not drawn.
    /// </summary>
    public enum SpecterAnimation : byte
    {
        Hidden = 0,
        Idle = 1,
        Chase = 2,
        Canalization = 3,
        Detonation = 4,
        Recovery = 5,
        Disappearance = 6,
        Reappearance = 7,
        Death = 8
    }
}

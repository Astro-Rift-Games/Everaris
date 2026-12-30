using UnityEngine;

/// <summary>
/// Traffic rules for values that the Host simulation changes on every tick (TASK-413). The Host keeps the exact value in a local
/// field; the <c>[Networked]</c> copy only has to be good enough for its readers.
/// </summary>
public static class ReplicationThrottle
{
    /// <summary>Sprites use eight directions, so a Client cannot show this difference.</summary>
    public const float FacingToleranceDegrees = 3f;

    /// <summary>A value that no Client reads is only needed by the Host Migration snapshot: a quarter of a second old is enough.</summary>
    public const int HostOnlyIntervalTicks = 16;

    /// <summary>True when the facing moved visibly, or when it stopped turning and the last published value is not exact.</summary>
    public static bool ShouldPublishFacing(Vector2 facing, Vector2 previous, Vector2 published) =>
        facing != published && (facing == previous || Vector2.Angle(facing, published) > FacingToleranceDegrees);

    /// <param name="offset">Any number of the entity, so that they do not all save in the same packet.</param>
    public static bool ShouldSaveHostOnlyValue(int tick, int offset) => (tick + offset) % HostOnlyIntervalTicks == 0;
}

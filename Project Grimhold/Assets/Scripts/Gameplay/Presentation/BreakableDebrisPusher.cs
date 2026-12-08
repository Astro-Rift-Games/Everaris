using UnityEngine;

/// <summary>
/// A moving character body that can push debris pieces: an axis-aligned box (centre and half extents,
/// world units) and the velocity it moved with during the last frame. Presentation input only.
/// </summary>
public struct BreakableDebrisPusher
{
    public Vector2 Position;
    public Vector2 HalfExtents;
    public Vector2 Velocity;

    public BreakableDebrisPusher(Vector2 position, Vector2 halfExtents, Vector2 velocity)
    {
        Position = position;
        HalfExtents = halfExtents;
        Velocity = velocity;
    }
}

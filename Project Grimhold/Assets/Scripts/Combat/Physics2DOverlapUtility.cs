using System;
using UnityEngine;

/// <summary>
/// Non-allocating Physics2D overlap helpers that automatically grow the caller's reusable
/// collider buffer when a dense area saturates it, preventing silent target truncation (Doc 18 §4.2).
/// Zero allocations occur in steady state once the buffer reaches peak scene density.
/// </summary>
public static class Physics2DOverlapUtility
{
    private const int DefaultInitialCapacity = 16;
    private const int MaxBufferCapacity = 16384;

    /// <summary>
    /// Runs <see cref="Physics2D.OverlapCircle"/> into <paramref name="buffer"/> and doubles the
    /// buffer on saturation until all overlapping colliders fit or <see cref="MaxBufferCapacity"/> is reached.
    /// Callers must clear <c>[0..returnValue)</c> after reading.
    /// </summary>
    public static int OverlapCircleAllNonAlloc(
        Vector2 center,
        float radius,
        ContactFilter2D filter,
        ref Collider2D[] buffer)
    {
        if (buffer == null || buffer.Length == 0)
        {
            buffer = new Collider2D[DefaultInitialCapacity];
        }

        int count = Physics2D.OverlapCircle(center, radius, filter, buffer);
        while (count == buffer.Length && buffer.Length < MaxBufferCapacity)
        {
            Array.Clear(buffer, 0, count);
            int nextSize = Mathf.Min(buffer.Length * 2, MaxBufferCapacity);
            buffer = new Collider2D[nextSize];
            count = Physics2D.OverlapCircle(center, radius, filter, buffer);
        }

        return count;
    }

    /// <summary>
    /// Layer-mask overload matching <see cref="Physics2D.OverlapCircleNonAlloc"/> defaults
    /// (<c>useTriggers = true</c>, <c>useLayerMask = true</c>).
    /// </summary>
    public static int OverlapCircleAllNonAlloc(
        Vector2 center,
        float radius,
        int layerMask,
        ref Collider2D[] buffer)
    {
        var filter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = true
        };
        filter.SetLayerMask(layerMask);
        return OverlapCircleAllNonAlloc(center, radius, filter, ref buffer);
    }
}

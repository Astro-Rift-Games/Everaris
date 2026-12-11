using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    /// <summary>Receives fog impulse requests; implemented by the local vision fog presenter.</summary>
    public interface IFogImpulseSink
    {
        /// <summary>
        /// Queues a short radial impulse at <paramref name="worldPosition"/>. Unless <paramref name="alwaysAllow"/> is
        /// set, the sink accepts it only where the local viewer can see. Returns whether it was queued.
        /// </summary>
        bool TryEnqueue(Vector2 worldPosition, float power, bool alwaysAllow);
    }
}

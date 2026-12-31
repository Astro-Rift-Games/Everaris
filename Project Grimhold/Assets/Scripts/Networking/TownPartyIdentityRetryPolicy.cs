using System;

/// <summary>
/// Pure client-side policy for Town Party requests rejected because the authority could not verify the sender
/// (FIX-17). The rejection may only mean that the ticket registration or the player object has not reached the
/// authority yet, so it is retried with backoff and becomes terminal once a bounded window is spent.
/// </summary>
public sealed class TownPartyIdentityRetryPolicy
{
    public const float BaseIntervalSeconds = 0.5f;
    public const float MaxIntervalSeconds = 4f;
    /// <summary>Longer than every bounded delivery attempt of <see cref="TownTicketDeliveryTracker"/> together.</summary>
    public const float WindowSeconds = 30f;

    private float _firstRejectionAt;
    private float _nextSendAt;
    private int _rejections;

    public bool IsExhausted { get; private set; }

    public bool CanSend(float now) => !IsExhausted && (_rejections == 0 || now >= _nextSendAt);

    /// <summary>Returns true only when this rejection makes the failure terminal.</summary>
    public bool OnRejected(float now)
    {
        if (IsExhausted) return false;
        if (_rejections == 0) _firstRejectionAt = now;
        if (now - _firstRejectionAt >= WindowSeconds)
        {
            IsExhausted = true;
            return true;
        }

        int shift = Math.Min(_rejections, 4);
        _rejections++;
        _nextSendAt = now + Math.Min(MaxIntervalSeconds, BaseIntervalSeconds * (1 << shift));
        return false;
    }

    public void Reset()
    {
        _rejections = 0;
        _nextSendAt = 0f;
        _firstRejectionAt = 0f;
        IsExhausted = false;
    }
}

using System;
using System.Globalization;

/// <summary>
/// Represents an active fixed global UTC weekly cycle window [StartUtc, NextResetUtc).
/// </summary>
public readonly struct WeeklyRotationWindow
{
    public string WindowId { get; }
    public DateTimeOffset StartUtc { get; }
    public DateTimeOffset NextResetUtc { get; }

    public WeeklyRotationWindow(DateTimeOffset startUtc, DateTimeOffset nextResetUtc)
    {
        StartUtc = startUtc.ToUniversalTime();
        NextResetUtc = nextResetUtc.ToUniversalTime();
        WindowId = StartUtc.ToString("yyyy-MM-ddTHH:mm'Z'", CultureInfo.InvariantCulture);
    }

    public TimeSpan GetRemainingTime(DateTimeOffset utcNow)
    {
        DateTimeOffset normalized = utcNow.ToUniversalTime();
        if (normalized >= NextResetUtc)
        {
            return TimeSpan.Zero;
        }
        return NextResetUtc - normalized;
    }
}

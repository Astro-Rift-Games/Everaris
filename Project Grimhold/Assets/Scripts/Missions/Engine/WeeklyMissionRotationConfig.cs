using System;

/// <summary>
/// Pure C# configuration for global weekly mission selection and reset schedule (Doc 12 §12.3, §12.4, §19).
/// </summary>
public sealed class WeeklyMissionRotationConfig
{
    public const int DefaultActiveMissionCount = 7;
    public const DayOfWeek DefaultResetDayOfWeekUtc = DayOfWeek.Monday;
    public const int DefaultResetHourUtc = 0;
    public const int DefaultResetMinuteUtc = 0;
    public const int DefaultCycleDurationDays = 7;

    public static readonly WeeklyMissionRotationConfig Default = new(
        DefaultActiveMissionCount,
        DefaultResetDayOfWeekUtc,
        DefaultResetHourUtc,
        DefaultResetMinuteUtc,
        DefaultCycleDurationDays);

    public int ActiveMissionCount { get; }
    public DayOfWeek ResetDayOfWeekUtc { get; }
    public int ResetHourUtc { get; }
    public int ResetMinuteUtc { get; }
    public int CycleDurationDays { get; }

    public WeeklyMissionRotationConfig(
        int activeMissionCount = DefaultActiveMissionCount,
        DayOfWeek resetDayOfWeekUtc = DefaultResetDayOfWeekUtc,
        int resetHourUtc = DefaultResetHourUtc,
        int resetMinuteUtc = DefaultResetMinuteUtc,
        int cycleDurationDays = DefaultCycleDurationDays)
    {
        if (activeMissionCount < 1)
            throw new ArgumentOutOfRangeException(nameof(activeMissionCount), "Weekly active mission count must be at least 1.");
        if (resetHourUtc < 0 || resetHourUtc > 23)
            throw new ArgumentOutOfRangeException(nameof(resetHourUtc), "Reset hour UTC must be between 0 and 23.");
        if (resetMinuteUtc < 0 || resetMinuteUtc > 59)
            throw new ArgumentOutOfRangeException(nameof(resetMinuteUtc), "Reset minute UTC must be between 0 and 59.");
        if (cycleDurationDays < 1)
            throw new ArgumentOutOfRangeException(nameof(cycleDurationDays), "Weekly cycle duration days must be at least 1.");

        ActiveMissionCount = activeMissionCount;
        ResetDayOfWeekUtc = resetDayOfWeekUtc;
        ResetHourUtc = resetHourUtc;
        ResetMinuteUtc = resetMinuteUtc;
        CycleDurationDays = cycleDurationDays;
    }
}

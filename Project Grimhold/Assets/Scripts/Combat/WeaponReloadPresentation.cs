/// <summary>Read-only projection of the replicated <see cref="WeaponReloadState"/> onto the render clock.</summary>
public readonly struct WeaponReloadPresentation
{
    public WeaponReloadPhase Phase { get; }
    public float RemainingSeconds { get; }

    /// <summary>1 when the reload starts, 0 at its deadline.</summary>
    public float NormalizedRemaining { get; }

    private WeaponReloadPresentation(WeaponReloadPhase phase, float remainingSeconds = 0f, float normalizedRemaining = 0f)
    {
        Phase = phase;
        RemainingSeconds = remainingSeconds;
        NormalizedRemaining = normalizedRemaining;
    }

    /// <summary>
    /// Loaded comes only from the replicated state: an expired deadline stays Reloading with nothing left until the authority
    /// confirms it. A reload the render clock has not reached yet is still Unloaded.
    /// </summary>
    public static WeaponReloadPresentation Resolve(in WeaponReloadState reload, double renderTime, float deltaTime, float reloadSeconds)
    {
        if (!reload.Unloaded) return new WeaponReloadPresentation(WeaponReloadPhase.Loaded);
        if (!reload.Reloading ||
            !AttackTiming.TryGetReleaseTick(0, reloadSeconds, deltaTime, out int durationTicks) || durationTicks <= 0 ||
            renderTime < (double)(reload.ReloadEndTick - durationTicks) * deltaTime)
            return new WeaponReloadPresentation(WeaponReloadPhase.Unloaded);

        float duration = durationTicks * deltaTime;
        float remaining = UnityEngine.Mathf.Clamp(
            (float)((double)reload.ReloadEndTick * deltaTime - renderTime), 0f, duration);
        return new WeaponReloadPresentation(WeaponReloadPhase.Reloading, remaining, remaining / duration);
    }
}

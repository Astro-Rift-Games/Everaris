using UnityEngine;

/// <summary>
/// Pure, allocation-free mapping from authoritative rockfall state (<see cref="CollapseRockfallNetState"/>) to presentation
/// values (TASK-338). All timing derives from replicated ticks so late joiners and Host Migration peers show the right progress.
/// </summary>
public static class CollapseRockfallPresentationRules
{
    private const float FillScaleAtWarningStart = 0.25f;
    private const float ImpactDustExpansion = 0.2f;
    private const float WarningPulseCycles = 4f;

    public static bool IsVisible(CollapseRockfallStage stage)
    {
        return stage == CollapseRockfallStage.Warning || stage == CollapseRockfallStage.Impact;
    }

    /// <summary>A slot reused by a later rockfall is recognised by its changed <see cref="CollapseRockfallNetState.Sequence"/>.</summary>
    public static bool IsNewRockfall(int knownSequence, in CollapseRockfallNetState state)
    {
        return state.IsActive && state.Sequence != knownSequence;
    }

    public static bool EnteredImpact(CollapseRockfallStage previous, CollapseRockfallStage current)
    {
        return current == CollapseRockfallStage.Impact && previous != CollapseRockfallStage.Impact;
    }

    /// <summary>0 at <see cref="CollapseRockfallNetState.StartTick"/> up to 1 at <see cref="CollapseRockfallNetState.ImpactTick"/>.</summary>
    public static float WarningProgress(in CollapseRockfallNetState state, int currentTick)
    {
        return Progress(state.StartTick, state.ImpactTick, currentTick);
    }

    /// <summary>0 at <see cref="CollapseRockfallNetState.ImpactTick"/> up to 1 at <see cref="CollapseRockfallNetState.EndTick"/>.</summary>
    public static float ImpactProgress(in CollapseRockfallNetState state, int currentTick)
    {
        return Progress(state.ImpactTick, state.EndTick, currentTick);
    }

    /// <summary>Inner fill grows from a small core to the full damage area as the warning elapses.</summary>
    public static float WarningFillScale(float progress)
    {
        return Mathf.Lerp(FillScaleAtWarningStart, 1f, Mathf.Clamp01(progress));
    }

    /// <summary>Fill opacity rises with progress and pulses faster feeling toward impact; always within a legible band.</summary>
    public static float WarningFillAlpha(float progress)
    {
        float p = Mathf.Clamp01(progress);
        float rise = Mathf.Lerp(0.35f, 0.75f, p);
        float pulse = 0.9f + 0.1f * Mathf.Sin(p * WarningPulseCycles * 2f * Mathf.PI);
        return Mathf.Clamp(rise * pulse, 0.2f, 1f);
    }

    public static float ImpactAlpha(float progress)
    {
        float remaining = 1f - Mathf.Clamp01(progress);
        return remaining * remaining;
    }

    public static float ImpactScale(float progress)
    {
        return 1f + ImpactDustExpansion * Mathf.Clamp01(progress);
    }

    /// <summary>World-space diameter of the damage area (2 × <see cref="CollapseHazardConfig.RockfallRadius"/>).</summary>
    public static float MarkerDiameter(float radius)
    {
        return 2f * Mathf.Max(0f, radius);
    }

    private static float Progress(int startTick, int endTick, int currentTick)
    {
        if (endTick <= startTick)
        {
            return 1f;
        }

        return Mathf.Clamp01((currentTick - startTick) / (float)(endTick - startTick));
    }
}

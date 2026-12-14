using UnityEngine;

/// <summary>
/// Pure prompt and HUD progress text for the Dungeon Mana Fountain.
/// </summary>
public static class ManaFountainPromptText
{
    public const string AvailablePrompt = "Fuente de maná";
    public const string InUsePrompt = "Fuente en uso";
    public const string RechargingFallbackPrompt = "Fuente en recarga";

    public static ManaFountainState ResolveState(bool isInUse, bool isRecharging)
    {
        if (isInUse)
        {
            return ManaFountainState.InUse;
        }

        return isRecharging ? ManaFountainState.Recharging : ManaFountainState.Available;
    }

    public static string Prompt(ManaFountainState state, float rechargeRemainingSeconds = 0f)
    {
        switch (state)
        {
            case ManaFountainState.InUse:
                return InUsePrompt;
            case ManaFountainState.Recharging:
                return float.IsFinite(rechargeRemainingSeconds) && rechargeRemainingSeconds > 0f
                    ? $"Fuente recargando ({Mathf.CeilToInt(rechargeRemainingSeconds)}s)"
                    : RechargingFallbackPrompt;
            default:
                return AvailablePrompt;
        }
    }

    public static string ChannelingProgress(float normalizedProgress)
    {
        int percent = Mathf.RoundToInt(Mathf.Clamp01(normalizedProgress) * 100f);
        return $"Canalizando fuente de maná… {percent}%";
    }
}

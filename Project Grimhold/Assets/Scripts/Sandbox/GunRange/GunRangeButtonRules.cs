#if UNITY_EDITOR || DEVELOPMENT_BUILD
/// <summary>
/// Pure helper rules for Gun-Range QA pedestal buttons (cooldown gating, prompts, and labels).
/// </summary>
public static class GunRangeButtonRules
{
    public const float DefaultCooldownSeconds = 0.5f;

    public static bool CanTrigger(float currentTime, float lastTriggeredTime, float cooldownSeconds)
    {
        if (float.IsNaN(currentTime) || float.IsInfinity(currentTime) ||
            float.IsNaN(lastTriggeredTime) || float.IsInfinity(lastTriggeredTime))
        {
            return false;
        }

        if (cooldownSeconds <= 0f)
        {
            return true;
        }

        if (lastTriggeredTime < 0f)
        {
            return true;
        }

        return currentTime - lastTriggeredTime >= cooldownSeconds;
    }

    public static string GetDefaultPrompt(GunRangeInteractableAction action) => action switch
    {
        GunRangeInteractableAction.ResetScene => "Reiniciar Escena",
        GunRangeInteractableAction.UnlockAllAbilities => "Desbloquear Habilidades",
        GunRangeInteractableAction.RefillPlayerAndCooldowns => "Curar / Recargar Todo",
        GunRangeInteractableAction.DamageOrDownPlayer => "Dañar / Abatir Jugador",
        GunRangeInteractableAction.ToggleMusicMute => "Silenciar / Activar Música",
        GunRangeInteractableAction.SpawnLiveCombatWave => "Spawnear Oleada IA",
        GunRangeInteractableAction.ClearLiveCombatWave => "Limpiar Oleada IA",
        GunRangeInteractableAction.CycleRiftPressurePhase => "Cambiar Fase de Rifts",
        _ => "Interactuar"
    };

    public static string GetDefaultWorldLabel(GunRangeInteractableAction action, bool musicMuted = false) => action switch
    {
        GunRangeInteractableAction.ResetScene => "RESET ESCENA\n(Items / Enemigos / Pisos)",
        GunRangeInteractableAction.UnlockAllAbilities => "DESBLOQUEAR\nHABILIDADES + STATS",
        GunRangeInteractableAction.RefillPlayerAndCooldowns => "CURAR + MANÁ\n+ RESET CDs",
        GunRangeInteractableAction.DamageOrDownPlayer => "DAÑAR / ABATIR\nJUGADOR",
        GunRangeInteractableAction.ToggleMusicMute => musicMuted ? "MÚSICA: MUTED\n(Presioná F)" : "MÚSICA: ON\n(Presioná F)",
        GunRangeInteractableAction.SpawnLiveCombatWave => "SPAWNEAR IA\n(Arena SE)",
        GunRangeInteractableAction.ClearLiveCombatWave => "LIMPIAR IA\n(Arena SE)",
        GunRangeInteractableAction.CycleRiftPressurePhase => "CICLAR FASE\nDE RIFTS",
        _ => "QA"
    };
}
#endif

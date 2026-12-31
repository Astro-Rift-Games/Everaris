/// <summary>Spanish presentation for a Host waiting for connected peers before closure.</summary>
public static class RaidHostReturnWaitText
{
    public static bool TryGetMessage(bool isPending, bool hasConnectedRemoteParticipants, int remainingParticipants, out string message)
    {
        message = null;
        if (!isPending || !hasConnectedRemoteParticipants)
        {
            return false;
        }

        const string reason = "Esperando a que los demás participantes salgan de la expedición";
        // Retained routing can still block shutdown before an ActivePlayers count is available.
        message = remainingParticipants > 0
            ? $"{reason} ({remainingParticipants} restantes)."
            : $"{reason}.";
        return true;
    }

    /// <summary>
    /// Explains why a resolved Host cannot leave yet while only disconnected participants remain, and what
    /// leaving does to them once their reconnection time ran out.
    /// </summary>
    public static bool TryGetAbsentRaiderMessage(bool hasAbsentRaiders, float longestReconnectSeconds, out string message)
    {
        message = null;
        if (!hasAbsentRaiders)
        {
            return false;
        }

        message = longestReconnectSeconds > 0f
            ? "Hay un participante desconectado. Si no vuelve, vas a poder regresar al pueblo en " +
              $"{UnityEngine.Mathf.CeilToInt(longestReconnectSeconds)} s."
            : "Si volvés ahora, la expedición termina y el participante desconectado queda derrotado.";
        return true;
    }
}

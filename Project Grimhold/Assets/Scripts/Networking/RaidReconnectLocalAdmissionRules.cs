/// <summary>
/// Pure Client rule that decides whether the local reconnect admission is complete. A Raiding participant
/// is admitted once its playable avatar resolves; a participant defeated while disconnected is admitted
/// without an avatar because the Host binds it without creating one (TASK-327).
/// </summary>
public static class RaidReconnectLocalAdmissionRules
{
    /// <param name="profileMatches">The local PlayerObject's participant carries the reconnecting profile.</param>
    /// <param name="state">State replicated on the local participant.</param>
    /// <param name="hasCurrentAvatar">The participant's current avatar resolves on this runner.</param>
    public static bool IsAdmitted(bool profileMatches, RaidParticipantState state, bool hasCurrentAvatar)
    {
        if (!profileMatches)
        {
            return false;
        }

        return state switch
        {
            RaidParticipantState.Raiding => hasCurrentAvatar,
            RaidParticipantState.Defeated => true,
            _ => false
        };
    }
}

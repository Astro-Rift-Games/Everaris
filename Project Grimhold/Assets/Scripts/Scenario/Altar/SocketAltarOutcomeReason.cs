/// <summary>
/// Why a socket Altar request was rejected or a ritual was interrupted (TASK-349 T2, S2 and S3). One vocabulary for both because
/// the occupant can be out of range, dead, Downed or disconnected both when asking and while the ritual runs.
/// <see cref="None"/> accompanies <see cref="SocketAltarOutcomeKind.Completed"/> and an accepted request.
/// </summary>
public enum SocketAltarOutcomeReason : byte
{
    None = 0,
    /// <summary>The Altar was already used successfully; it rejects every player for the rest of the Raid.</summary>
    Spent = 1,
    /// <summary>Another request holds the reservation.</summary>
    Reserved = 2,
    /// <summary>The player is outside the interaction range of the Altar.</summary>
    OutOfRange = 3,
    /// <summary>The occupant received damage after the ritual started.</summary>
    Damage = 4,
    /// <summary>The occupant cancelled (closing the panel cancels).</summary>
    Cancelled = 5,
    /// <summary>The player is dead.</summary>
    Dead = 6,
    /// <summary>The player is Downed (assumption A2: Downed interrupts like death).</summary>
    Downed = 7,
    /// <summary>The occupant left the session or its avatar no longer exists.</summary>
    Disconnected = 8,
    /// <summary>The request is malformed, or the unlock rule (<see cref="SocketAltarFailure"/>) refused it.</summary>
    RuleRejected = 9
}

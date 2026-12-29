/// <summary>
/// Outcome of validating the local Loadout and prepared Weapon Equipment immediately before a
/// Town to Raid reservation. Every value other than <see cref="Success"/> is a permanent
/// rejection of the current launch revision.
/// </summary>
public enum ExpeditionPreparationResult
{
    /// <summary>A valid effective weapon is prepared in at least one Main Hand.</summary>
    Success,

    /// <summary>The local profile aggregate is unavailable or misconfigured.</summary>
    ProfileUnavailable,

    /// <summary>A persisted prepared weapon reference does not resolve to a usable weapon unit.</summary>
    InvalidPreparedWeapon,

    /// <summary>The confirmed character attributes do not satisfy a prepared weapon.</summary>
    AttributeRequirementsNotMet,

    /// <summary>No usable weapon is equipped; the player must equip one or visit the Trainer.</summary>
    PreparedWeaponRequired,

    /// <summary>The Loadout has no free slot for an explicit equipment operation.</summary>
    LoadoutFull,

    /// <summary>Preparation succeeded but the raid loadout reservation was rejected.</summary>
    ReservationFailed,

    /// <summary>The normalized aggregate could not be committed.</summary>
    PersistenceFailed,

    /// <summary>The backend has not confirmed the last extraction, which still owns the Loadout.</summary>
    ExtractionPending
}

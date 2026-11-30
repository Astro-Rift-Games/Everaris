/// <summary>
/// Authoritative vertical locomotion state of a character (Doc 24 §7).
/// </summary>
public enum VerticalMovementState : byte
{
    /// <summary>Moving on a walkable surface, including structural stairs (actions allowed).</summary>
    Grounded = 0,

    /// <summary>Traversing a portable ladder or rope (attacks/abilities blocked; damage received).</summary>
    Climbing = 1,

    /// <summary>Uncontrolled descent along a fixed trajectory (no air control; attacks/abilities blocked; non-blocking).</summary>
    Falling = 2,

    /// <summary>Post-impact recovery window (reduced speed; attacks/abilities/sprint blocked; damage received).</summary>
    Landing = 3
}

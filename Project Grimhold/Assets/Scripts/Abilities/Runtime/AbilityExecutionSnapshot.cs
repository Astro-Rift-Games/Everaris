using Fusion;
using UnityEngine;

/// <summary>Copied simulation state of one slot; resource balances remain character-owned.</summary>
public struct AbilityExecutionSnapshot : INetworkStruct
{
    public AbilityExecutionPhase Phase;
    public uint Sequence;
    public TickTimer Cooldown;
    public TickTimer PhaseDeadline;

    /// <summary>
    /// When an executing continuous ability owes its next cost per second. It runs only in that case, so the payment
    /// schedule survives rebind and Host Migration without charging a second twice.
    /// </summary>
    public TickTimer NextPeriodicCost;

    /// <summary>
    /// Normalized aim captured once, with the sequence, when the execution is accepted. It is never
    /// re-read afterwards, survives rebind and Host Migration, and is zero while no execution is active.
    /// </summary>
    public Vector2 AimDirection;

    public bool IsActive => Phase != AbilityExecutionPhase.Idle;
}

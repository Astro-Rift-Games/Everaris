using System;
using UnityEngine;

/// <summary>
/// Tunables of <see cref="BreakableDebrisSimulation"/>. Distances are world units, speeds world units per
/// second, spins degrees per second. A plain value so the simulation stays independent of any component.
/// </summary>
[Serializable]
public struct BreakableDebrisTuning
{
    /// <summary>Speed a pushed piece is driven toward, as a multiple of the pusher's speed.</summary>
    public float PushSpeedFactor;
    /// <summary>Rate (1/s) at which a touched piece's velocity approaches the pusher-driven velocity.</summary>
    public float PushResponse;
    /// <summary>Share of the push direction that comes from pointing away from the pusher, so pieces scatter.</summary>
    public float OutwardFraction;
    /// <summary>A pusher slower than this does not push (a standing character).</summary>
    public float MinPusherSpeed;
    /// <summary>Friction: linear speed lost per second, until the piece stops.</summary>
    public float Deceleration;
    public float MaxSpeed;
    /// <summary>Spin driven by a push, in degrees per second for each unit of pusher speed.</summary>
    public float SpinPerSpeed;
    public float MaxSpin;
    public float SpinDeceleration;
    /// <summary>Distance a piece must have travelled before it starts to fade.</summary>
    public float TravelBeforeFade;
    public float FadeDuration;

    public static BreakableDebrisTuning Default => new BreakableDebrisTuning
    {
        PushSpeedFactor = 1.25f,
        PushResponse = 30f,
        OutwardFraction = 0.35f,
        MinPusherSpeed = 0.3f,
        Deceleration = 10f,
        MaxSpeed = 6f,
        SpinPerSpeed = 120f,
        MaxSpin = 540f,
        SpinDeceleration = 720f,
        TravelBeforeFade = 0.75f,
        FadeDuration = 0.4f,
    };
}

using System.Collections.Generic;
using UnityEngine;

public enum NoiseEventKind : byte
{
    Walk = 0,
    Sprint = 1,
    ConventionalCombat = 2,
    HeavyImpact = 3,
    FloorRupture = 4
}

/// <summary>
/// Gameplay-authoritative sound perception event (Doc 24 §9.1, CA-11, TASK-359).
/// Communicates ONLY event position, floor, cota, intensity and kind — NEVER emitter EntityId or live position.
/// Completely independent of client audio volume or mixer settings.
/// </summary>
public readonly struct NoiseEvent
{
    public byte FloorIndex { get; }
    public ElevationBand Band { get; }
    public Vector2 Position { get; }
    public float Intensity { get; }
    public NoiseEventKind Kind { get; }
    public int SimulationTick { get; }

    public NoiseEvent(
        byte floorIndex,
        ElevationBand band,
        Vector2 position,
        float intensity,
        NoiseEventKind kind,
        int simulationTick)
    {
        FloorIndex = floorIndex;
        Band = ElevationMath.ClampBand((int)band);
        Position = position;
        Intensity = Mathf.Clamp(intensity, 0f, 100f);
        Kind = kind;
        SimulationTick = simulationTick;
    }
}

/// <summary>
/// Pure gameplay sound perception rules (Doc 24 §9.1, §13, CA-11, TASK-359).
/// </summary>
public static class NoisePerceptionRules
{
    public const float DefaultUnitsPerIntensity = 0.16f;
    public const float DefaultBarrierRetention = 0.65f;

    public static float ResolveDefaultIntensity(NoiseEventKind kind, ElevationConfig config = null)
    {
        return kind switch
        {
            NoiseEventKind.Walk => config != null ? config.NoiseIntensityWalk : 20f,
            NoiseEventKind.Sprint => config != null ? config.NoiseIntensitySprint : 40f,
            NoiseEventKind.ConventionalCombat => config != null ? config.NoiseIntensityCombat : 60f,
            NoiseEventKind.HeavyImpact => config != null ? config.NoiseIntensityHeavyImpact : 80f,
            NoiseEventKind.FloorRupture => config != null ? config.NoiseIntensityFloorRupture : 100f,
            _ => 0f
        };
    }

    /// <summary>
    /// Evaluates whether an enemy at <paramref name="listener"/> detects <paramref name="noise"/>.
    /// Cross-cota propagation attenuates effective intensity by barrier count (open connection = 0 barriers,
    /// solid floor difference = |ΔZ| barriers). Completely independent of user audio volume.
    /// </summary>
    public static bool CanDetectNoise(
        in SpatialIdentity listener,
        in NoiseEvent noise,
        int solidBarrierCount,
        float listenerHearingThreshold,
        out float perceivedIntensity,
        ElevationConfig config = null)
    {
        perceivedIntensity = 0f;
        if (listener.FloorIndex != noise.FloorIndex || noise.Intensity <= 0f)
        {
            return false;
        }

        float unitsPerIntensity = config != null ? config.NoiseUnitsPerIntensity : DefaultUnitsPerIntensity;
        float barrierRetention = config != null ? config.NoiseBarrierRetentionFactor : DefaultBarrierRetention;
        int clampedBarriers = Mathf.Clamp(solidBarrierCount, 0, 2);

        float effectiveIntensity = noise.Intensity * Mathf.Pow(barrierRetention, clampedBarriers);
        float maxHearingRange = effectiveIntensity * unitsPerIntensity;
        float distance = Vector2.Distance(listener.Position, noise.Position);
        if (distance > maxHearingRange || maxHearingRange <= 0.001f)
        {
            return false;
        }

        float falloff = 1f - (distance / maxHearingRange);
        perceivedIntensity = effectiveIntensity * falloff;
        return perceivedIntensity >= Mathf.Max(0f, listenerHearingThreshold);
    }
}

/// <summary>
/// Host-only ring buffer of recent gameplay noise events queried by enemy AI (Doc 24 §9.1, CA-11).
/// </summary>
public sealed class NoisePerceptionRegistry
{
    public static NoisePerceptionRegistry Active { get; } = new NoisePerceptionRegistry();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        Active.Clear();
    }

    private const int Capacity = 64;
    private readonly NoiseEvent[] _events = new NoiseEvent[Capacity];
    private int _writeIndex;
    private int _count;

    public int Count => _count;

    public void EmitNoise(in NoiseEvent noise)
    {
        if (noise.Intensity <= 0f) return;
        _events[_writeIndex] = noise;
        _writeIndex = (_writeIndex + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    public bool TryFindStrongestDetectableNoise(
        in SpatialIdentity listener,
        int currentTick,
        int maxAgeTicks,
        float listenerHearingThreshold,
        System.Func<SpatialIdentity, NoiseEvent, int> barrierCounter,
        out NoiseEvent strongestNoise,
        out float strongestPerceivedIntensity,
        ElevationConfig config = null)
    {
        strongestNoise = default;
        strongestPerceivedIntensity = 0f;
        bool found = false;

        for (int i = 0; i < _count; i++)
        {
            NoiseEvent ev = _events[i];
            if (currentTick - ev.SimulationTick > maxAgeTicks) continue;

            int barriers = barrierCounter != null
                ? barrierCounter(listener, ev)
                : ElevationMath.BandDelta(listener.EffectiveBand, ev.Band);

            if (NoisePerceptionRules.CanDetectNoise(
                    in listener,
                    in ev,
                    barriers,
                    listenerHearingThreshold,
                    out float perceived,
                    config) &&
                perceived > strongestPerceivedIntensity)
            {
                strongestPerceivedIntensity = perceived;
                strongestNoise = ev;
                found = true;
            }
        }

        return found;
    }

    public void Clear()
    {
        _writeIndex = 0;
        _count = 0;
    }
}

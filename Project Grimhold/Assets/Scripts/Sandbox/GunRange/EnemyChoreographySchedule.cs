#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEngine;

/// <summary>
/// Supported enemy archetypes for looping Gun-Range animation/audio choreographies.
/// </summary>
public enum EnemyChoreographyKind : byte
{
    BlueSlime = 0,
    GreenSlime = 1,
    RedSlime = 2,
    SkeletonRanged = 3,
    Specter = 4,
    BaseMelee = 5
}

/// <summary>
/// High-level pose executed during a non-Specter enemy choreography step.
/// </summary>
public enum EnemyChoreographyPose : byte
{
    Idle = 0,
    WalkEast = 1,
    WalkWest = 2,
    Attack = 3,
    TakeDamage = 4,
    Defeated = 5
}

/// <summary>
/// Immutable step in an enemy animation choreography sequence.
/// </summary>
public readonly struct EnemyChoreographyStep
{
    public readonly string Label;
    public readonly EnemyChoreographyPose Pose;
    public readonly SpecterStateType SpecterState;
    public readonly float DurationSeconds;
    public readonly string AudioKey;

    public EnemyChoreographyStep(
        string label,
        EnemyChoreographyPose pose,
        float durationSeconds,
        string audioKey,
        SpecterStateType specterState = SpecterStateType.Reposo)
    {
        Label = label;
        Pose = pose;
        DurationSeconds = Mathf.Max(0.1f, durationSeconds);
        AudioKey = audioKey;
        SpecterState = specterState;
    }
}

/// <summary>
/// Deterministic looping step scheduler that cycles through every available animation/state
/// and directional showcase for each enemy archetype in the Gun-Range.
/// </summary>
public sealed class EnemyChoreographySchedule
{
    private static readonly Vector2[] SixDirections =
    {
        CharacterVisualDirectionResolver.CanonicalSouth,
        CharacterVisualDirectionResolver.CanonicalSouthEast,
        CharacterVisualDirectionResolver.CanonicalNorthEast,
        CharacterVisualDirectionResolver.CanonicalNorth,
        CharacterVisualDirectionResolver.CanonicalNorthWest,
        CharacterVisualDirectionResolver.CanonicalSouthWest
    };

    private static readonly string[] DirectionNames = { "S", "SE", "NE", "N", "NW", "SW" };

    private static readonly EnemyChoreographyStep[] MeleeOrSlimeSteps =
    {
        new EnemyChoreographyStep("Idle", EnemyChoreographyPose.Idle, 1.5f, null),
        new EnemyChoreographyStep("Walk E", EnemyChoreographyPose.WalkEast, 1.6f, AudioKeys.Step),
        new EnemyChoreographyStep("Walk W", EnemyChoreographyPose.WalkWest, 1.6f, AudioKeys.Step),
        new EnemyChoreographyStep("Attack", EnemyChoreographyPose.Attack, 1.6f, AudioKeys.Attack),
        new EnemyChoreographyStep("TakeDamage", EnemyChoreographyPose.TakeDamage, 1.0f, AudioKeys.TakeDamage),
        new EnemyChoreographyStep("Defeated", EnemyChoreographyPose.Defeated, 2.0f, AudioKeys.Death)
    };

    private static readonly EnemyChoreographyStep[] RangedSteps =
    {
        new EnemyChoreographyStep("Idle", EnemyChoreographyPose.Idle, 1.5f, null),
        new EnemyChoreographyStep("Walk E", EnemyChoreographyPose.WalkEast, 1.6f, AudioKeys.Step),
        new EnemyChoreographyStep("Walk W", EnemyChoreographyPose.WalkWest, 1.6f, AudioKeys.Step),
        new EnemyChoreographyStep("Attack", EnemyChoreographyPose.Attack, 1.8f, AudioKeys.Shoot),
        new EnemyChoreographyStep("TakeDamage", EnemyChoreographyPose.TakeDamage, 1.0f, AudioKeys.TakeDamage),
        new EnemyChoreographyStep("Death", EnemyChoreographyPose.Defeated, 2.0f, AudioKeys.Death)
    };

    private static readonly EnemyChoreographyStep[] SpecterSteps =
    {
        new EnemyChoreographyStep("Reposo", EnemyChoreographyPose.Idle, 1.4f, null, SpecterStateType.Reposo),
        new EnemyChoreographyStep("Persecucion", EnemyChoreographyPose.WalkEast, 1.6f, AudioKeys.Step, SpecterStateType.Persecucion),
        new EnemyChoreographyStep("Canalizacion", EnemyChoreographyPose.Attack, 1.6f, AudioKeys.Channel, SpecterStateType.Canalizacion),
        new EnemyChoreographyStep("Detonacion", EnemyChoreographyPose.Attack, 1.1f, AudioKeys.Detonate, SpecterStateType.Detonacion),
        new EnemyChoreographyStep("Recuperacion", EnemyChoreographyPose.Idle, 1.3f, null, SpecterStateType.Recuperacion),
        new EnemyChoreographyStep("Desvanecimiento", EnemyChoreographyPose.Idle, 1.1f, null, SpecterStateType.Desvanecimiento),
        new EnemyChoreographyStep("Desvanecido", EnemyChoreographyPose.Idle, 0.9f, null, SpecterStateType.Desvanecido),
        new EnemyChoreographyStep("Reaparicion", EnemyChoreographyPose.Idle, 1.1f, AudioKeys.Reappear, SpecterStateType.Reaparicion),
        new EnemyChoreographyStep("Muerte", EnemyChoreographyPose.Defeated, 1.8f, AudioKeys.Death, SpecterStateType.Muerte)
    };

    private readonly IReadOnlyList<EnemyChoreographyStep> _steps;
    private int _stepIndex;
    private int _directionIndex;
    private float _elapsedInStep;

    public EnemyChoreographyKind Kind { get; }
    public int StepCount => _steps.Count;
    public int StepIndex => _stepIndex;
    public int DirectionIndex => _directionIndex;
    public EnemyChoreographyStep CurrentStep => _steps[_stepIndex];
    public Vector2 CurrentFacing => SixDirections[_directionIndex];
    public string CurrentDirectionName => DirectionNames[_directionIndex];
    public float ElapsedInStep => _elapsedInStep;

    public EnemyChoreographySchedule(EnemyChoreographyKind kind)
    {
        Kind = kind;
        _steps = GetStepsFor(kind);
    }

    public static IReadOnlyList<EnemyChoreographyStep> GetStepsFor(EnemyChoreographyKind kind) => kind switch
    {
        EnemyChoreographyKind.SkeletonRanged => RangedSteps,
        EnemyChoreographyKind.Specter => SpecterSteps,
        _ => MeleeOrSlimeSteps
    };

    public static string GetDisplayTitle(EnemyChoreographyKind kind) => kind switch
    {
        EnemyChoreographyKind.BlueSlime => "Blue Slime",
        EnemyChoreographyKind.GreenSlime => "Green Slime",
        EnemyChoreographyKind.RedSlime => "Red Slime",
        EnemyChoreographyKind.SkeletonRanged => "Skeleton Ranged",
        EnemyChoreographyKind.Specter => "Catacombs Specter",
        EnemyChoreographyKind.BaseMelee => "Base Melee (Legacy)",
        _ => kind.ToString()
    };

    public void Reset()
    {
        _stepIndex = 0;
        _directionIndex = 0;
        _elapsedInStep = 0f;
    }

    /// <summary>
    /// Advances the choreography timer; returns true whenever a transition to a new step occurs.
    /// Wraps endlessly and rotates through all 6 canonical directions every full loop.
    /// </summary>
    public bool Advance(float deltaTime)
    {
        if (deltaTime <= 0f || float.IsNaN(deltaTime) || float.IsInfinity(deltaTime))
        {
            return false;
        }

        _elapsedInStep += deltaTime;
        bool transitioned = false;

        while (_elapsedInStep >= _steps[_stepIndex].DurationSeconds)
        {
            _elapsedInStep -= _steps[_stepIndex].DurationSeconds;
            _stepIndex++;
            if (_stepIndex >= _steps.Count)
            {
                _stepIndex = 0;
                _directionIndex = (_directionIndex + 1) % SixDirections.Length;
            }
            transitioned = true;
        }

        return transitioned;
    }
}
#endif

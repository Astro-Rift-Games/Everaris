using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Authoritative structural staircase connecting two adjacent elevation bands (|ΔZ| == 1) in both
/// directions (Doc 24 §3, TASK-353). Allows full movement, sprint, peeking, attacks and abilities.
/// </summary>
[DisallowMultipleComponent]
public sealed class StructuralStairZone : MonoBehaviour
{
    private static readonly List<StructuralStairZone> ActiveZones = new List<StructuralStairZone>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        ActiveZones.Clear();
    }

    [SerializeField] private byte _floorIndex;
    [SerializeField] private ElevationBand _lowerBand = ElevationBand.Base;
    [SerializeField] private ElevationBand _upperBand = ElevationBand.Upper;
    [SerializeField] private Vector2 _lowerAnchorLocal = new Vector2(0f, -1.5f);
    [SerializeField] private Vector2 _upperAnchorLocal = new Vector2(0f, 1.5f);
    [SerializeField, Min(0.2f)] private float _halfWidth = 1.0f;

    public static IReadOnlyList<StructuralStairZone> Active => ActiveZones;

    public byte FloorIndex => _floorIndex;
    public ElevationBand LowerBand => _lowerBand;
    public ElevationBand UpperBand => _upperBand;
    public Vector2 LowerAnchorWorld => transform.TransformPoint(_lowerAnchorLocal);
    public Vector2 UpperAnchorWorld => transform.TransformPoint(_upperAnchorLocal);
    public float HalfWidth => _halfWidth;

    public void Configure(
        byte floorIndex,
        ElevationBand lowerBand,
        ElevationBand upperBand,
        Vector2 lowerAnchorWorld,
        Vector2 upperAnchorWorld,
        float halfWidth = 1.0f)
    {
        _floorIndex = floorIndex;
        _lowerBand = ElevationMath.ClampBand((int)lowerBand);
        _upperBand = ElevationMath.ClampBand((int)upperBand);
        _lowerAnchorLocal = transform.InverseTransformPoint(lowerAnchorWorld);
        _upperAnchorLocal = transform.InverseTransformPoint(upperAnchorWorld);
        _halfWidth = Mathf.Max(0.2f, halfWidth);
    }

    private void OnEnable()
    {
        if (!ActiveZones.Contains(this))
        {
            ActiveZones.Add(this);
        }
    }

    private void OnDisable()
    {
        ActiveZones.Remove(this);
    }

    private void OnDestroy()
    {
        ActiveZones.Remove(this);
    }

    public bool IsValidSingleCotaStair => ((int)_upperBand - (int)_lowerBand) == 1;

    /// <summary>
    /// Evaluates whether <paramref name="worldPosition"/> lies inside this structural stair's
    /// footprint and computes the continuous logical height and effective band along the stair axis.
    /// </summary>
    public bool TrySamplePosition(
        byte entityFloor,
        ElevationBand entityCurrentBand,
        Vector2 worldPosition,
        out float progress01,
        out float logicalHeight,
        out ElevationBand resolvedBand)
    {
        progress01 = 0f;
        logicalHeight = (float)entityCurrentBand;
        resolvedBand = entityCurrentBand;

        if (!IsValidSingleCotaStair || entityFloor != _floorIndex)
        {
            return false;
        }

        if (entityCurrentBand != _lowerBand && entityCurrentBand != _upperBand)
        {
            return false;
        }

        return EvaluateAxisProjection(
            LowerAnchorWorld,
            UpperAnchorWorld,
            _halfWidth,
            _lowerBand,
            _upperBand,
            worldPosition,
            out progress01,
            out logicalHeight,
            out resolvedBand);
    }

    /// <summary>Pure projection math for deterministic EditMode testing.</summary>
    public static bool EvaluateAxisProjection(
        Vector2 lowerAnchor,
        Vector2 upperAnchor,
        float halfWidth,
        ElevationBand lowerBand,
        ElevationBand upperBand,
        Vector2 worldPosition,
        out float progress01,
        out float logicalHeight,
        out ElevationBand resolvedBand)
    {
        progress01 = 0f;
        logicalHeight = (float)lowerBand;
        resolvedBand = lowerBand;

        Vector2 axis = upperAnchor - lowerAnchor;
        float lengthSqr = axis.sqrMagnitude;
        if (lengthSqr < 0.0001f || ((int)upperBand - (int)lowerBand) != 1)
        {
            return false;
        }

        float length = Mathf.Sqrt(lengthSqr);
        Vector2 dir = axis / length;
        Vector2 rel = worldPosition - lowerAnchor;
        float along = Vector2.Dot(rel, dir);
        if (along < -0.05f || along > length + 0.05f)
        {
            return false;
        }

        float lateral = Mathf.Abs(rel.x * (-dir.y) + rel.y * dir.x);
        if (lateral > halfWidth)
        {
            return false;
        }

        progress01 = Mathf.Clamp01(along / length);
        logicalHeight = Mathf.Lerp((float)lowerBand, (float)upperBand, progress01);
        resolvedBand = progress01 >= 0.5f ? upperBand : lowerBand;
        return true;
    }

    public static bool TryFindActiveStair(
        byte floorIndex,
        ElevationBand currentBand,
        Vector2 worldPosition,
        out StructuralStairZone matchedZone,
        out float progress01,
        out float logicalHeight,
        out ElevationBand resolvedBand)
    {
        matchedZone = null;
        progress01 = 0f;
        logicalHeight = (float)currentBand;
        resolvedBand = currentBand;

        for (int i = 0; i < ActiveZones.Count; i++)
        {
            StructuralStairZone zone = ActiveZones[i];
            if (zone == null) continue;

            if (zone.TrySamplePosition(floorIndex, currentBand, worldPosition, out progress01, out logicalHeight, out resolvedBand))
            {
                matchedZone = zone;
                return true;
            }
        }

        return false;
    }
}

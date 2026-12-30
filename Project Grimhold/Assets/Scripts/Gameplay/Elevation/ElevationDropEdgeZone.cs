using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Authoring volume marking a non-breakable open elevated edge (balcony, broken railing, catwalk ledge)
/// linked to a validated lower <see cref="ElevationReceptorMarker"/> (Doc 24 §3, TASK-354).
/// When an entity on <see cref="SourceBand"/> is pushed onto this edge by an accepted knockback,
/// <see cref="EntityElevationNetworkController.EvaluateKnockbackEdgeFallAuthoritative"/> initiates
/// a Falling trajectory toward <see cref="ReceptorPosition"/> preserving causal attacker credit.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider2D))]
public sealed class ElevationDropEdgeZone : MonoBehaviour
{
    private static readonly List<ElevationDropEdgeZone> _active = new List<ElevationDropEdgeZone>();
    public static IReadOnlyList<ElevationDropEdgeZone> Active => _active;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticRegistry()
    {
        _active.Clear();
    }

    [Header("Elevation Configuration")]
    [SerializeField] private byte _floorIndex;
    [SerializeField] private ElevationBand _sourceBand = ElevationBand.Upper;
    [SerializeField] private ElevationBand _targetBand = ElevationBand.Base;
    [SerializeField] private ElevationReceptorMarker _receptor;

    private Collider2D _collider;

    public byte FloorIndex => _floorIndex;
    public ElevationBand SourceBand => ElevationMath.ClampBand((int)_sourceBand);
    public ElevationBand TargetBand => ElevationMath.ClampBand((int)_targetBand);
    public ElevationReceptorMarker Receptor => _receptor;
    public Vector2 ReceptorPosition => _receptor != null ? _receptor.WorldPosition : (Vector2)transform.position;
    public bool HasValidDropSpan => ElevationMath.IsValidDropSpan(SourceBand, TargetBand);

    public void Configure(
        byte floorIndex,
        ElevationBand sourceBand,
        ElevationBand targetBand,
        ElevationReceptorMarker receptor)
    {
        _floorIndex = floorIndex;
        _sourceBand = ElevationMath.ClampBand((int)sourceBand);
        _targetBand = ElevationMath.ClampBand((int)targetBand);
        _receptor = receptor;
    }

    private void Awake()
    {
        _collider = GetComponent<Collider2D>();
    }

    private void OnEnable()
    {
        if (_collider == null)
        {
            _collider = GetComponent<Collider2D>();
        }

        if (!_active.Contains(this))
        {
            _active.Add(this);
        }
    }

    private void OnDisable()
    {
        _active.Remove(this);
    }

    public bool ContainsPoint(Vector2 worldPos)
    {
        if (_collider == null)
        {
            _collider = GetComponent<Collider2D>();
        }

        return _collider != null && _collider.OverlapPoint(worldPos);
    }

    public Vector2 ResolveFallTargetPosition(Vector2 fallOrigin)
    {
        return _receptor != null ? _receptor.WorldPosition : fallOrigin;
    }

    public string DescribeReceptor() =>
        $"{name} (Receptor '{(_receptor != null ? _receptor.name : "self")}')";
}

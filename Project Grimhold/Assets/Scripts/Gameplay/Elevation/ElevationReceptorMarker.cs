using UnityEngine;

/// <summary>
/// Level Design receptor marker for breakable floors and permanent openings (Doc 24 §10, TASK-355).
/// Guarantees every drop has an explicit validated landing target on the lower cota.
/// </summary>
[DisallowMultipleComponent]
public sealed class ElevationReceptorMarker : MonoBehaviour
{
    [SerializeField] private byte _floorIndex;
    [SerializeField] private ElevationBand _targetBand = ElevationBand.Base;
    [SerializeField] private bool _hasSafeStructuralExit = true;
    [SerializeField] private bool _isInsideExtractionZone;

    public byte FloorIndex => _floorIndex;
    public ElevationBand TargetBand => ElevationMath.ClampBand((int)_targetBand);
    public Vector2 WorldPosition => transform.position;
    public bool HasSafeStructuralExit => _hasSafeStructuralExit;
    public bool IsInsideExtractionZone => _isInsideExtractionZone;

    public void Configure(byte floorIndex, ElevationBand targetBand, bool hasSafeStructuralExit = true, bool isInsideExtractionZone = false)
    {
        _floorIndex = floorIndex;
        _targetBand = ElevationMath.ClampBand((int)targetBand);
        _hasSafeStructuralExit = hasSafeStructuralExit;
        _isInsideExtractionZone = isInsideExtractionZone;
    }
}

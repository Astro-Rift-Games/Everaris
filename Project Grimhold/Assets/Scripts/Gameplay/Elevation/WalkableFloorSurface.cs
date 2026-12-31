using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Level Design authoring tag that declares a walkable floor: a Tilemap, or a rectangle for scenes without one. Floors
/// have no collider and their object names do not carry a band reliably, so gameplay that needs ground under a
/// position (Trap placement, Doc 11 §14.3) can only know it from this declaration. Stairs and other accesses are
/// floor too and usually span the two bands they join.
/// </summary>
[DisallowMultipleComponent]
public sealed class WalkableFloorSurface : MonoBehaviour
{
    private static readonly List<WalkableFloorSurface> ActiveSurfaces = new List<WalkableFloorSurface>();

    [Tooltip("Each painted cell is walkable. Without a Tilemap, the rectangle below is used.")]
    [SerializeField] private Tilemap _tilemap;
    [Tooltip("Local walkable rectangle, used only without a Tilemap: a scene without tiles, or a doorway whose cells have none.")]
    [SerializeField] private Vector2 _rectangleSize;
    [SerializeField] private Vector2 _rectangleOffset;
    [SerializeField] private byte _floorIndex;
    [SerializeField] private ElevationBand _lowestBand = ElevationBand.Base;
    [SerializeField] private ElevationBand _highestBand = ElevationBand.Base;

    public static IReadOnlyList<WalkableFloorSurface> Active => ActiveSurfaces;

    public Tilemap Tilemap => _tilemap;
    public byte FloorIndex => _floorIndex;
    public ElevationBand LowestBand => _lowestBand;
    public ElevationBand HighestBand => _highestBand;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        ActiveSurfaces.Clear();
    }

    public void Configure(Tilemap tilemap, byte floorIndex, ElevationBand lowestBand, ElevationBand highestBand)
    {
        _tilemap = tilemap;
        _floorIndex = floorIndex;
        _lowestBand = lowestBand;
        _highestBand = highestBand;
    }

    public void ConfigureRectangle(Vector2 size, byte floorIndex, ElevationBand lowestBand, ElevationBand highestBand,
        Vector2 offset = default)
    {
        Configure(null, floorIndex, lowestBand, highestBand);
        _rectangleSize = size;
        _rectangleOffset = offset;
    }

    /// <summary>True when this surface has ground under <paramref name="worldPosition"/> on that floor and band.</summary>
    public bool Covers(byte floorIndex, ElevationBand band, Vector2 worldPosition)
    {
        if (floorIndex != _floorIndex || band < _lowestBand || band > _highestBand) return false;
        if (_tilemap != null) return _tilemap.HasTile(_tilemap.WorldToCell(worldPosition));

        Vector2 local = (Vector2)transform.InverseTransformPoint(worldPosition) - _rectangleOffset;
        return Mathf.Abs(local.x) <= _rectangleSize.x * 0.5f && Mathf.Abs(local.y) <= _rectangleSize.y * 0.5f;
    }

    private void OnEnable()
    {
        if (!ActiveSurfaces.Contains(this)) ActiveSurfaces.Add(this);
    }

    private void OnDisable()
    {
        ActiveSurfaces.Remove(this);
    }
}

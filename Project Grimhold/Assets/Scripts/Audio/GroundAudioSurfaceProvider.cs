using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Exposes a Tilemap's ground <see cref="AudioSurface"/> at any world position so Town/Dungeon
/// footsteps and ground impacts can query Grass / Gravel / Stone without collider spam.
/// </summary>
[DisallowMultipleComponent]
[ExecuteAlways]
public sealed class GroundAudioSurfaceProvider : MonoBehaviour
{
    private static readonly List<GroundAudioSurfaceProvider> s_active = new();

    public static IReadOnlyList<GroundAudioSurfaceProvider> Active => s_active;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        s_active.Clear();
    }

    [SerializeField] private Tilemap _tilemap;
    [SerializeField] private TileAudioSurfaceCatalog _catalog;
    [SerializeField] private AudioSurface _fallbackSurface = AudioSurface.Stone;

    private void Awake()
    {
        if (_tilemap == null)
        {
            _tilemap = GetComponent<Tilemap>();
        }
    }

    private void OnEnable()
    {
        if (!s_active.Contains(this))
        {
            s_active.Add(this);
        }
    }

    private void OnDisable()
    {
        s_active.Remove(this);
    }

    /// <summary>
    /// Resolves the surface under <paramref name="worldPosition"/>; returns false when this Tilemap
    /// has no tile at that cell so stacked/overlapping tilemaps can fall through cleanly.
    /// </summary>
    public bool TryResolveSurface(Vector2 worldPosition, out AudioSurface surface)
    {
        if (_tilemap == null)
        {
            surface = _fallbackSurface;
            return false;
        }

        Vector3Int cell = _tilemap.WorldToCell(new Vector3(worldPosition.x, worldPosition.y, _tilemap.transform.position.z));
        TileBase tile = _tilemap.GetTile(cell);
        if (tile == null)
        {
            surface = _fallbackSurface;
            return false;
        }

        surface = _catalog != null ? _catalog.ResolveOrDefault(tile) : _fallbackSurface;
        return true;
    }

    public static bool TryResolveAt(Vector2 worldPosition, out AudioSurface surface)
    {
        for (int i = s_active.Count - 1; i >= 0; i--)
        {
            GroundAudioSurfaceProvider provider = s_active[i];
            if (provider != null && provider.TryResolveSurface(worldPosition, out surface))
            {
                return true;
            }
        }

        surface = AudioSurface.Stone;
        return false;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_tilemap == null)
        {
            _tilemap = GetComponent<Tilemap>();
        }
    }
#endif
}

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Maps Tilemap <see cref="TileBase"/> assets (and optional tile-name substrings for rapid Level Design setup)
/// to Wwise <see cref="AudioSurface"/> values with O(1) zero-allocation runtime lookups.
/// </summary>
[CreateAssetMenu(fileName = "TileAudioSurfaceCatalog", menuName = "Grimhold/Audio/Tile Audio Surface Catalog")]
public sealed class TileAudioSurfaceCatalog : ScriptableObject
{
    [Serializable]
    public struct TileSurfaceEntry
    {
        public TileBase Tile;
        public AudioSurface Surface;
    }

    [Serializable]
    public struct TileNameRule
    {
        public string NameContains;
        public AudioSurface Surface;
    }

    [SerializeField] private AudioSurface _defaultSurface = AudioSurface.Stone;
    [SerializeField] private List<TileSurfaceEntry> _tileEntries = new();
    [SerializeField] private List<TileNameRule> _nameRules = new();

    private Dictionary<TileBase, AudioSurface> _lookup;

    public AudioSurface DefaultSurface => _defaultSurface;

    private void OnEnable() => RebuildCache();

#if UNITY_EDITOR
    private void OnValidate() => RebuildCache();
#endif

    public bool TryResolve(TileBase tile, out AudioSurface surface)
    {
        if (tile == null)
        {
            surface = _defaultSurface;
            return false;
        }

        if (_lookup == null)
        {
            RebuildCache();
        }

        if (_lookup.TryGetValue(tile, out surface))
        {
            return true;
        }

        string tileName = tile.name;
        if (!string.IsNullOrEmpty(tileName))
        {
            for (int i = 0; i < _nameRules.Count; i++)
            {
                TileNameRule rule = _nameRules[i];
                if (string.IsNullOrEmpty(rule.NameContains))
                {
                    continue;
                }

                if (tileName.IndexOf(rule.NameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    surface = rule.Surface;
                    _lookup[tile] = surface;
                    return true;
                }
            }
        }

        surface = _defaultSurface;
        return false;
    }

    public AudioSurface ResolveOrDefault(TileBase tile) =>
        TryResolve(tile, out AudioSurface surface) ? surface : _defaultSurface;

    internal void RebuildCache()
    {
        _lookup = new Dictionary<TileBase, AudioSurface>(_tileEntries.Count);
        for (int i = 0; i < _tileEntries.Count; i++)
        {
            TileSurfaceEntry entry = _tileEntries[i];
            if (entry.Tile != null && !_lookup.ContainsKey(entry.Tile))
            {
                _lookup.Add(entry.Tile, entry.Surface);
            }
        }
    }
}

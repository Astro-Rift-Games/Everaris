using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Node coordinate in the multi-cota navigation graph (Doc 24 §9, CA-01, TASK-359).
/// </summary>
public readonly struct LayeredNodeCoord : IEquatable<LayeredNodeCoord>
{
    public byte FloorIndex { get; }
    public ElevationBand Band { get; }
    public int X { get; }
    public int Y { get; }

    public LayeredNodeCoord(byte floorIndex, ElevationBand band, int x, int y)
    {
        FloorIndex = floorIndex;
        Band = ElevationMath.ClampBand((int)band);
        X = x;
        Y = y;
    }

    public bool Equals(LayeredNodeCoord other)
        => FloorIndex == other.FloorIndex && Band == other.Band && X == other.X && Y == other.Y;

    public override bool Equals(object obj) => obj is LayeredNodeCoord other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(FloorIndex, (int)Band, X, Y);
}

/// <summary>
/// Static (structural stair) or dynamic (portable ladder / rope / opening) vertical navigation link.
/// </summary>
public sealed class ElevationNavigationLink
{
    public int LinkId { get; }
    public byte FloorIndex { get; }
    public LayeredNodeCoord LowerNode { get; }
    public LayeredNodeCoord UpperNode { get; }
    public ElevationConnectionType ConnectionType { get; }
    public bool IsBidirectional { get; }
    public float TraversalCost { get; }
    public bool IsOccupied { get; set; }

    public ElevationNavigationLink(
        int linkId,
        byte floorIndex,
        LayeredNodeCoord lowerNode,
        LayeredNodeCoord upperNode,
        ElevationConnectionType connectionType,
        bool isBidirectional,
        float traversalCost = 2.0f,
        bool isOccupied = false)
    {
        LinkId = linkId;
        FloorIndex = floorIndex;
        LowerNode = lowerNode;
        UpperNode = upperNode;
        ConnectionType = connectionType;
        IsBidirectional = isBidirectional;
        TraversalCost = Mathf.Max(0.1f, traversalCost);
        IsOccupied = isOccupied;
    }
}

/// <summary>
/// Host-only multi-cota navigation graph indexing walkable cells by (FloorIndex, ElevationBand, X, Y)
/// with static structural stair links and dynamic links updated by floor ruptures, installed deployables
/// and occupancy changes (Doc 24 §9, CA-01, CA-05, CA-09, TASK-359).
/// </summary>
public sealed class LayeredNavigationGraph
{
    public static LayeredNavigationGraph Active { get; set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        Active = null;
    }

    public byte FloorIndex { get; }
    public int Width { get; }
    public int Height { get; }
    public float NodeSize { get; }
    public Vector2 WorldBottomLeft { get; }
    public int TopologyVersion { get; private set; }

    // 3 bands indexed 0 (Lower=-1), 1 (Base=0), 2 (Upper=+1)
    private readonly bool[][] _walkableByBand;
    private readonly bool[][] _openingByBand;
    private readonly Dictionary<int, ElevationNavigationLink> _linksById = new Dictionary<int, ElevationNavigationLink>();
    private readonly Dictionary<LayeredNodeCoord, List<ElevationNavigationLink>> _linksByNode =
        new Dictionary<LayeredNodeCoord, List<ElevationNavigationLink>>();

    public LayeredNavigationGraph(byte floorIndex, int width, int height, float nodeSize, Vector2 worldBottomLeft)
    {
        FloorIndex = floorIndex;
        Width = Mathf.Max(1, width);
        Height = Mathf.Max(1, height);
        NodeSize = Mathf.Max(0.1f, nodeSize);
        WorldBottomLeft = worldBottomLeft;

        _walkableByBand = new bool[3][];
        _openingByBand = new bool[3][];
        for (int b = 0; b < 3; b++)
        {
            _walkableByBand[b] = new bool[Width * Height];
            _openingByBand[b] = new bool[Width * Height];
        }
    }

    public static int BandToArrayIndex(ElevationBand band) => (int)ElevationMath.ClampBand((int)band) + 1;

    public bool IsInBounds(int x, int y) => x >= 0 && x < Width && y >= 0 && y < Height;

    public Vector2 GetWorldPosition(int x, int y)
        => WorldBottomLeft + new Vector2(x * NodeSize, y * NodeSize);

    public bool TryWorldToCell(Vector2 worldPos, out int x, out int y)
    {
        x = Mathf.RoundToInt((worldPos.x - WorldBottomLeft.x) / NodeSize);
        y = Mathf.RoundToInt((worldPos.y - WorldBottomLeft.y) / NodeSize);
        return IsInBounds(x, y);
    }

    public void SetWalkable(ElevationBand band, int x, int y, bool walkable)
    {
        if (!IsInBounds(x, y)) return;
        int b = BandToArrayIndex(band);
        int idx = y * Width + x;
        if (_walkableByBand[b][idx] != walkable)
        {
            _walkableByBand[b][idx] = walkable;
            TopologyVersion++;
        }
    }

    public void FillBandWalkable(ElevationBand band, bool walkable)
    {
        int b = BandToArrayIndex(band);
        Array.Fill(_walkableByBand[b], walkable);
        TopologyVersion++;
    }

    public bool IsWalkable(ElevationBand band, int x, int y)
    {
        if (!IsInBounds(x, y)) return false;
        return _walkableByBand[BandToArrayIndex(band)][y * Width + x];
    }

    public bool IsWalkable(in LayeredNodeCoord coord)
        => coord.FloorIndex == FloorIndex && IsWalkable(coord.Band, coord.X, coord.Y);

    public bool IsOpening(ElevationBand band, int x, int y)
    {
        if (!IsInBounds(x, y)) return false;
        return _openingByBand[BandToArrayIndex(band)][y * Width + x];
    }

    public bool IsTraversable(ElevationBand band, int x, int y, in EnemyVerticalCapabilities capabilities)
    {
        if (!IsInBounds(x, y)) return false;
        int b = BandToArrayIndex(band);
        int idx = y * Width + x;
        return _walkableByBand[b][idx] || (capabilities.CanFlyOverOpenings && _openingByBand[b][idx]);
    }

    public bool IsTraversable(in LayeredNodeCoord coord, in EnemyVerticalCapabilities capabilities)
        => coord.FloorIndex == FloorIndex && IsTraversable(coord.Band, coord.X, coord.Y, in capabilities);

    /// <summary>
    /// Marks a region (such as a pit/drop edge or broken floor) as an aerial-traversable opening on <paramref name="band"/>.
    /// Solid walls remain blocked.
    /// </summary>
    public void MarkOpeningRegion(ElevationBand band, Bounds worldBounds)
    {
        int minX = Mathf.Max(0, Mathf.FloorToInt((worldBounds.min.x - WorldBottomLeft.x) / NodeSize));
        int minY = Mathf.Max(0, Mathf.FloorToInt((worldBounds.min.y - WorldBottomLeft.y) / NodeSize));
        int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt((worldBounds.max.x - WorldBottomLeft.x) / NodeSize));
        int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt((worldBounds.max.y - WorldBottomLeft.y) / NodeSize));

        bool changed = false;
        int b = BandToArrayIndex(band);
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                int idx = y * Width + x;
                if (!_openingByBand[b][idx])
                {
                    _openingByBand[b][idx] = true;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            TopologyVersion++;
        }
    }

    public void AddOrUpdateLink(ElevationNavigationLink link)
    {
        if (link == null || link.FloorIndex != FloorIndex) return;

        RemoveLink(link.LinkId);
        _linksById[link.LinkId] = link;
        IndexLinkAtNode(link.LowerNode, link);
        IndexLinkAtNode(link.UpperNode, link);
        TopologyVersion++;
    }

    public void RemoveLink(int linkId)
    {
        if (!_linksById.TryGetValue(linkId, out ElevationNavigationLink existing)) return;
        _linksById.Remove(linkId);
        RemoveLinkFromNode(existing.LowerNode, existing);
        RemoveLinkFromNode(existing.UpperNode, existing);
        TopologyVersion++;
    }

    public void RegisterDynamicConnectionLink(
        int linkId,
        byte floorIndex,
        ElevationBand lowerBand,
        Vector2 lowerAnchorWorld,
        ElevationBand upperBand,
        Vector2 upperAnchorWorld,
        ElevationConnectionType connectionType,
        bool isOccupied)
    {
        if (floorIndex != FloorIndex) return;
        if (!TryWorldToCell(lowerAnchorWorld, out int lx, out int ly)) return;
        if (!TryWorldToCell(upperAnchorWorld, out int ux, out int uy)) return;

        bool bidirectional = connectionType != ElevationConnectionType.FloorOpening;
        var link = new ElevationNavigationLink(
            linkId,
            floorIndex,
            new LayeredNodeCoord(floorIndex, lowerBand, lx, ly),
            new LayeredNodeCoord(floorIndex, upperBand, ux, uy),
            connectionType,
            bidirectional,
            traversalCost: 2.0f * ElevationMath.BandDelta(lowerBand, upperBand),
            isOccupied: isOccupied);
        AddOrUpdateLink(link);
    }

    public void SetLinkOccupancy(int linkId, bool isOccupied)
    {
        if (_linksById.TryGetValue(linkId, out ElevationNavigationLink link) && link.IsOccupied != isOccupied)
        {
            link.IsOccupied = isOccupied;
            TopologyVersion++;
        }
    }

    /// <summary>
    /// Removes upper walkable cells over a ruptured breakable floor immediately (Doc 24 §9, CA-05).
    /// </summary>
    public void NotifyFloorRuptured(byte floorIndex, ElevationBand upperBand, Bounds worldBounds)
    {
        if (floorIndex != FloorIndex) return;

        int minX = Mathf.Max(0, Mathf.FloorToInt((worldBounds.min.x - WorldBottomLeft.x) / NodeSize));
        int minY = Mathf.Max(0, Mathf.FloorToInt((worldBounds.min.y - WorldBottomLeft.y) / NodeSize));
        int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt((worldBounds.max.x - WorldBottomLeft.x) / NodeSize));
        int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt((worldBounds.max.y - WorldBottomLeft.y) / NodeSize));

        bool changed = false;
        int b = BandToArrayIndex(upperBand);
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                int idx = y * Width + x;
                if (_walkableByBand[b][idx])
                {
                    _walkableByBand[b][idx] = false;
                    _openingByBand[b][idx] = true;
                    changed = true;
                }
                else if (!_openingByBand[b][idx])
                {
                    _openingByBand[b][idx] = true;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            TopologyVersion++;
        }
    }

    public IReadOnlyList<ElevationNavigationLink> GetLinksAtNode(in LayeredNodeCoord node)
    {
        return _linksByNode.TryGetValue(node, out List<ElevationNavigationLink> list)
            ? list
            : Array.Empty<ElevationNavigationLink>();
    }

    /// <summary>
    /// O(links) reachability pre-check across the 3 elevation bands using only non-occupied links
    /// traversable by <paramref name="capabilities"/> whose endpoints are walkable.
    /// Avoids burning A* iterations when no vertical connection links startBand to goalBand (TASK-359).
    /// </summary>
    public bool HasTraversableBandPath(
        ElevationBand startBand,
        ElevationBand goalBand,
        in EnemyVerticalCapabilities capabilities)
    {
        int startIdx = BandToArrayIndex(startBand);
        int goalIdx = BandToArrayIndex(goalBand);
        if (startIdx == goalIdx) return true;
        if (_linksById.Count == 0) return false;

        int reachableMask = 1 << startIdx;
        for (int pass = 0; pass < 2; pass++)
        {
            bool changed = false;
            foreach (ElevationNavigationLink link in _linksById.Values)
            {
                if (link.IsOccupied || !capabilities.CanTraverseConnection(link.ConnectionType))
                {
                    continue;
                }

                LayeredNodeCoord lowerNode = link.LowerNode;
                LayeredNodeCoord upperNode = link.UpperNode;
                if (!IsWalkable(lowerNode.Band, lowerNode.X, lowerNode.Y) ||
                    !IsWalkable(upperNode.Band, upperNode.X, upperNode.Y))
                {
                    continue;
                }

                int lowerIdx = BandToArrayIndex(lowerNode.Band);
                int upperIdx = BandToArrayIndex(upperNode.Band);

                if ((reachableMask & (1 << upperIdx)) != 0 && (reachableMask & (1 << lowerIdx)) == 0)
                {
                    reachableMask |= 1 << lowerIdx;
                    changed = true;
                }

                if (link.IsBidirectional &&
                    (reachableMask & (1 << lowerIdx)) != 0 &&
                    (reachableMask & (1 << upperIdx)) == 0)
                {
                    reachableMask |= 1 << upperIdx;
                    changed = true;
                }
            }

            if ((reachableMask & (1 << goalIdx)) != 0) return true;
            if (!changed) break;
        }

        return (reachableMask & (1 << goalIdx)) != 0;
    }

    private void IndexLinkAtNode(in LayeredNodeCoord node, ElevationNavigationLink link)
    {
        if (!_linksByNode.TryGetValue(node, out List<ElevationNavigationLink> list))
        {
            list = new List<ElevationNavigationLink>(2);
            _linksByNode[node] = list;
        }
        list.Add(link);
    }

    private void RemoveLinkFromNode(in LayeredNodeCoord node, ElevationNavigationLink link)
    {
        if (_linksByNode.TryGetValue(node, out List<ElevationNavigationLink> list))
        {
            list.Remove(link);
        }
    }
}

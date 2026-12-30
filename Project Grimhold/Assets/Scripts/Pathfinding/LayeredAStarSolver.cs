using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Deterministic multi-cota A* path solver over <see cref="LayeredNavigationGraph"/>
/// respecting <see cref="EnemyVerticalCapabilities"/> and live link occupancy (Doc 24 §9, CA-01, CA-09, TASK-359).
/// </summary>
public sealed class LayeredAStarSolver
{
    private static readonly (int dx, int dy, float cost)[] Neighbors =
    {
        (1, 0, 1f), (-1, 0, 1f), (0, 1, 1f), (0, -1, 1f),
        (1, 1, 1.4142135f), (1, -1, 1.4142135f), (-1, 1, 1.4142135f), (-1, -1, 1.4142135f)
    };

    // Search state for each (band, y, x) cell. A cell belongs to the current search when its stamp matches, so nothing is cleared.
    private float[] _gScore = System.Array.Empty<float>();
    private int[] _cameFrom = System.Array.Empty<int>();
    private int[] _seenStamp = System.Array.Empty<int>();
    private int[] _closedStamp = System.Array.Empty<int>();
    private int _stamp;
    private int _width;
    private int _height;

    // Binary min-heap by f, oldest first on ties. A cell that improves is pushed again and its old entry is skipped when
    // popped. The order of expansion decides which of several equal-cost routes is returned, so it must not change.
    private (float f, int sequence, int cell)[] _open = new (float, int, int)[256];
    private int _openCount;
    private int _sequence;

    public int LastSearchIterations { get; private set; }

    public bool TryFindPath(
        LayeredNavigationGraph graph,
        in LayeredNodeCoord start,
        in LayeredNodeCoord goal,
        in EnemyVerticalCapabilities capabilities,
        List<LayeredNodeCoord> resultPath,
        int maxIterations = 8000)
    {
        resultPath.Clear();
        return Search(graph, in start, in goal, in capabilities, resultPath, maxIterations);
    }

    /// <summary>The same search as <see cref="TryFindPath"/> for callers that do not need the route.</summary>
    public bool IsReachable(
        LayeredNavigationGraph graph,
        in LayeredNodeCoord start,
        in LayeredNodeCoord goal,
        in EnemyVerticalCapabilities capabilities,
        int maxIterations = 8000)
        => Search(graph, in start, in goal, in capabilities, null, maxIterations);

    private bool Search(
        LayeredNavigationGraph graph,
        in LayeredNodeCoord start,
        in LayeredNodeCoord goal,
        in EnemyVerticalCapabilities capabilities,
        List<LayeredNodeCoord> resultPath,
        int maxIterations)
    {
        LastSearchIterations = 0;
        if (graph == null || !graph.IsTraversable(in start, in capabilities) || !graph.IsTraversable(in goal, in capabilities))
        {
            return false;
        }

        if (start.Equals(goal))
        {
            resultPath?.Add(start);
            return true;
        }

        if (start.Band != goal.Band && !graph.HasTraversableBandPath(start.Band, goal.Band, in capabilities))
        {
            return false;
        }

        BeginSearch(graph);
        int startCell = ToCell(in start);
        int goalCell = ToCell(in goal);
        _gScore[startCell] = 0f;
        _cameFrom[startCell] = -1;
        _seenStamp[startCell] = _stamp;
        Push(Heuristic(start, goal), startCell);

        int iterations = 0;
        while (_openCount > 0 && iterations < maxIterations)
        {
            iterations++;
            int currentCell = Pop();
            if (_closedStamp[currentCell] == _stamp)
            {
                continue;
            }

            _closedStamp[currentCell] = _stamp;
            if (currentCell == goalCell)
            {
                LastSearchIterations = iterations;
                if (resultPath != null) ReconstructPath(currentCell, graph.FloorIndex, resultPath);
                return true;
            }

            LayeredNodeCoord current = ToCoord(currentCell, graph.FloorIndex);
            float currentG = _gScore[currentCell];

            // 1. Same-cota 8-way neighbors (with corner-cut prevention on diagonals).
            for (int i = 0; i < Neighbors.Length; i++)
            {
                (int dx, int dy, float moveCost) = Neighbors[i];
                int nx = current.X + dx;
                int ny = current.Y + dy;
                if (!graph.IsTraversable(current.Band, nx, ny, in capabilities)) continue;
                if (dx != 0 && dy != 0 &&
                    (!graph.IsTraversable(current.Band, current.X + dx, current.Y, in capabilities) ||
                     !graph.IsTraversable(current.Band, current.X, current.Y + dy, in capabilities)))
                {
                    continue;
                }

                var neighbor = new LayeredNodeCoord(current.FloorIndex, current.Band, nx, ny);
                RelaxEdge(currentCell, neighbor, currentG + moveCost, goal);
            }

            // 2. Vertical connection links (stairs, installed ladders/ropes, openings).
            IReadOnlyList<ElevationNavigationLink> links = graph.GetLinksAtNode(in current);
            for (int i = 0; i < links.Count; i++)
            {
                ElevationNavigationLink link = links[i];
                if (link.IsOccupied || !capabilities.CanTraverseConnection(link.ConnectionType))
                {
                    continue;
                }

                LayeredNodeCoord next;
                if (current.Equals(link.LowerNode))
                {
                    if (!link.IsBidirectional) continue;
                    next = link.UpperNode;
                }
                else if (current.Equals(link.UpperNode))
                {
                    next = link.LowerNode;
                }
                else
                {
                    continue;
                }

                if (!graph.IsTraversable(in next, in capabilities)) continue;
                RelaxEdge(currentCell, next, currentG + link.TraversalCost, goal);
            }
        }

        LastSearchIterations = iterations;
        return false;
    }

    private void BeginSearch(LayeredNavigationGraph graph)
    {
        _width = graph.Width;
        _height = graph.Height;
        int cells = _width * _height * 3;
        if (_gScore.Length < cells)
        {
            _gScore = new float[cells];
            _cameFrom = new int[cells];
            _seenStamp = new int[cells];
            _closedStamp = new int[cells];
            _stamp = 0;
        }

        if (_stamp == int.MaxValue)
        {
            System.Array.Clear(_seenStamp, 0, _seenStamp.Length);
            System.Array.Clear(_closedStamp, 0, _closedStamp.Length);
            _stamp = 0;
        }

        _stamp++;
        _openCount = 0;
        _sequence = 0;
    }

    private int ToCell(in LayeredNodeCoord node)
        => (LayeredNavigationGraph.BandToArrayIndex(node.Band) * _height + node.Y) * _width + node.X;

    private LayeredNodeCoord ToCoord(int cell, byte floorIndex)
    {
        int row = cell / _width;
        return new LayeredNodeCoord(floorIndex, (ElevationBand)(row / _height - 1), cell % _width, row % _height);
    }

    private void RelaxEdge(int from, in LayeredNodeCoord to, float tentativeG, in LayeredNodeCoord goal)
    {
        int cell = ToCell(in to);
        if (_closedStamp[cell] == _stamp) return;
        if (_seenStamp[cell] == _stamp && tentativeG >= _gScore[cell]) return;

        _seenStamp[cell] = _stamp;
        _cameFrom[cell] = from;
        _gScore[cell] = tentativeG;
        Push(tentativeG + Heuristic(to, goal), cell);
    }

    private void Push(float f, int cell)
    {
        if (_openCount == _open.Length) System.Array.Resize(ref _open, _open.Length * 2);
        var entry = (f, _sequence++, cell);
        int index = _openCount++;
        while (index > 0)
        {
            int parent = (index - 1) / 2;
            if (!IsBefore(in entry, in _open[parent])) break;
            _open[index] = _open[parent];
            index = parent;
        }

        _open[index] = entry;
    }

    private int Pop()
    {
        int top = _open[0].cell;
        (float f, int sequence, int cell) last = _open[--_openCount];
        int index = 0;
        while (true)
        {
            int child = 2 * index + 1;
            if (child >= _openCount) break;
            if (child + 1 < _openCount && IsBefore(in _open[child + 1], in _open[child])) child++;
            if (!IsBefore(in _open[child], in last)) break;
            _open[index] = _open[child];
            index = child;
        }

        _open[index] = last;
        return top;
    }

    private static bool IsBefore(in (float f, int sequence, int cell) a, in (float f, int sequence, int cell) b)
        => a.f < b.f || (a.f == b.f && a.sequence < b.sequence);

    private void ReconstructPath(int cell, byte floorIndex, List<LayeredNodeCoord> dest)
    {
        for (; cell >= 0; cell = _cameFrom[cell]) dest.Add(ToCoord(cell, floorIndex));
        dest.Reverse();
    }

    private static float Heuristic(in LayeredNodeCoord a, in LayeredNodeCoord b)
    {
        float dx = Mathf.Abs(a.X - b.X);
        float dy = Mathf.Abs(a.Y - b.Y);
        float dz = ElevationMath.BandDelta(a.Band, b.Band) * 2.0f;
        return Mathf.Max(dx, dy) + 0.4142135f * Mathf.Min(dx, dy) + dz;
    }
}

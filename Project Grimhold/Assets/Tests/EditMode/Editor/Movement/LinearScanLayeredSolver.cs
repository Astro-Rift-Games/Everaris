using System.Collections.Generic;
using UnityEngine;

namespace Tests.EditMode.Movement
{
    /// <summary>
    /// The layered solver as it was before TASK-412: it scans the whole open set for the lowest f, oldest first.
    /// It is the reference for the order of expansion, so do not optimise it.
    /// </summary>
    internal sealed class LinearScanLayeredSolver
    {
        private static readonly (int dx, int dy, float cost)[] Neighbors =
        {
            (1, 0, 1f), (-1, 0, 1f), (0, 1, 1f), (0, -1, 1f),
            (1, 1, 1.4142135f), (1, -1, 1.4142135f), (-1, 1, 1.4142135f), (-1, -1, 1.4142135f)
        };

        private readonly Dictionary<LayeredNodeCoord, float> _gScore = new Dictionary<LayeredNodeCoord, float>(256);
        private readonly Dictionary<LayeredNodeCoord, LayeredNodeCoord> _cameFrom = new Dictionary<LayeredNodeCoord, LayeredNodeCoord>(256);
        private readonly HashSet<LayeredNodeCoord> _closed = new HashSet<LayeredNodeCoord>(256);
        private readonly List<(LayeredNodeCoord node, float fScore)> _open = new List<(LayeredNodeCoord, float)>(256);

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
            LastSearchIterations = 0;
            if (graph == null || !graph.IsTraversable(in start, in capabilities) || !graph.IsTraversable(in goal, in capabilities))
            {
                return false;
            }

            if (start.Equals(goal))
            {
                resultPath.Add(start);
                return true;
            }

            if (start.Band != goal.Band && !graph.HasTraversableBandPath(start.Band, goal.Band, in capabilities))
            {
                return false;
            }

            _gScore.Clear();
            _cameFrom.Clear();
            _closed.Clear();
            _open.Clear();

            _gScore[start] = 0f;
            _open.Add((start, Heuristic(start, goal)));

            int iterations = 0;
            while (_open.Count > 0 && iterations < maxIterations)
            {
                iterations++;
                int bestIdx = FindLowestFIndex();
                LayeredNodeCoord current = _open[bestIdx].node;
                _open.RemoveAt(bestIdx);

                if (!_closed.Add(current))
                {
                    continue;
                }

                if (current.Equals(goal))
                {
                    LastSearchIterations = iterations;
                    ReconstructPath(current, resultPath);
                    return true;
                }

                float currentG = _gScore[current];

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
                    RelaxEdge(current, neighbor, currentG + moveCost, goal);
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
                    RelaxEdge(current, next, currentG + link.TraversalCost, goal);
                }
            }

            LastSearchIterations = iterations;
            return false;
        }

        private void RelaxEdge(in LayeredNodeCoord from, in LayeredNodeCoord to, float tentativeG, in LayeredNodeCoord goal)
        {
            if (_closed.Contains(to)) return;
            if (_gScore.TryGetValue(to, out float existingG) && tentativeG >= existingG) return;

            _cameFrom[to] = from;
            _gScore[to] = tentativeG;
            _open.Add((to, tentativeG + Heuristic(to, goal)));
        }

        private int FindLowestFIndex()
        {
            int best = 0;
            float bestF = _open[0].fScore;
            for (int i = 1; i < _open.Count; i++)
            {
                if (_open[i].fScore < bestF)
                {
                    bestF = _open[i].fScore;
                    best = i;
                }
            }
            return best;
        }

        private void ReconstructPath(LayeredNodeCoord current, List<LayeredNodeCoord> dest)
        {
            dest.Add(current);
            while (_cameFrom.TryGetValue(current, out LayeredNodeCoord parent))
            {
                current = parent;
                dest.Add(current);
            }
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
}

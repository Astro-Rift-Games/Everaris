using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Visibility
{
    public enum FogOfWarCellState : byte
    {
        Unknown = 0,
        Explored = 1,
        Visible = 2
    }

    public enum FogOfWarElementCategory : byte
    {
        StaticTerrain = 0,
        DynamicEntity = 1,
        StatefulStaticObject = 2
    }

    /// <summary>
    /// Key uniquely identifying a Fog of War cell per floor, elevation band and integer cell XY (Doc 24 §5).
    /// </summary>
    public readonly struct FogOfWarCellKey : IEquatable<FogOfWarCellKey>
    {
        public byte FloorIndex { get; }
        public ElevationBand Band { get; }
        public int CellX { get; }
        public int CellY { get; }

        public FogOfWarCellKey(byte floorIndex, ElevationBand band, int cellX, int cellY)
        {
            FloorIndex = floorIndex;
            Band = ElevationMath.ClampBand((int)band);
            CellX = cellX;
            CellY = cellY;
        }

        public bool Equals(FogOfWarCellKey other)
            => FloorIndex == other.FloorIndex && Band == other.Band && CellX == other.CellX && CellY == other.CellY;

        public override bool Equals(object obj) => obj is FogOfWarCellKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(FloorIndex, (int)Band, CellX, CellY);
    }

    /// <summary>
    /// Per-player, per-floor, per-cota Fog of War exploration memory (Doc 24 §5, CA-03, TASK-358).
    /// - Strictly individual (never shared between Duo teammates).
    /// - Resets cleanly at the start of every new expedition.
    /// - Preserves last-observed snapshot for stateful static objects (containers, ruptures, installed connections);
    ///   unobserved changes NEVER update this memory until seen again.
    /// - Dynamic entities (players, enemies, pickups, projectiles, abilities) are strictly hidden outside Visible state.
    /// - Dynamic graphical occlusion of an upper sector NEVER automatically marks it Explored.
    /// </summary>
    public sealed class ElevationFogOfWarMemory
    {
        private readonly HashSet<FogOfWarCellKey> _exploredCells = new HashSet<FogOfWarCellKey>();
        private readonly HashSet<FogOfWarCellKey> _currentlyVisibleCells = new HashSet<FogOfWarCellKey>();
        private readonly Dictionary<int, int> _lastObservedObjectStates = new Dictionary<int, int>();

        public string ActiveExpeditionId { get; private set; }
        public int ExploredCellCount => _exploredCells.Count;
        public int VisibleCellCount => _currentlyVisibleCells.Count;
        public int ObservedObjectCount => _lastObservedObjectStates.Count;

        public void BeginExpedition(string expeditionId)
        {
            if (ActiveExpeditionId != expeditionId)
            {
                ResetForNewExpedition();
                ActiveExpeditionId = expeditionId;
            }
        }

        public void ResetForNewExpedition()
        {
            _exploredCells.Clear();
            _currentlyVisibleCells.Clear();
            _lastObservedObjectStates.Clear();
            ActiveExpeditionId = null;
        }

        public void BeginVisibilityFrame()
        {
            _currentlyVisibleCells.Clear();
        }

        /// <summary>
        /// Marks a cell as currently Visible (and therefore permanently Explored for this expedition).
        /// Must ONLY be called when actual LOS confirms visibility — never by dynamic occlusion alone.
        /// </summary>
        public void MarkCellVisible(byte floorIndex, ElevationBand band, int cellX, int cellY)
        {
            var key = new FogOfWarCellKey(floorIndex, band, cellX, cellY);
            _currentlyVisibleCells.Add(key);
            _exploredCells.Add(key);
        }

        public FogOfWarCellState GetCellState(byte floorIndex, ElevationBand band, int cellX, int cellY)
        {
            var key = new FogOfWarCellKey(floorIndex, band, cellX, cellY);
            if (_currentlyVisibleCells.Contains(key)) return FogOfWarCellState.Visible;
            if (_exploredCells.Contains(key)) return FogOfWarCellState.Explored;
            return FogOfWarCellState.Unknown;
        }

        /// <summary>
        /// Records the observed state token of a stateful static object (container, breakable floor,
        /// deployed ladder/rope) ONLY when currently within the observer's LOS (CA-03).
        /// </summary>
        public void ObserveStatefulStaticObject(int objectKey, int liveStateToken, bool isCurrentlyVisible)
        {
            if (!isCurrentlyVisible)
            {
                return;
            }

            _lastObservedObjectStates[objectKey] = liveStateToken;
        }

        /// <summary>
        /// Returns the last-observed state token for a stateful static object.
        /// Returns false if the observer has never seen this object during the current expedition.
        /// </summary>
        public bool TryGetObservedObjectState(int objectKey, out int observedStateToken)
        {
            return _lastObservedObjectStates.TryGetValue(objectKey, out observedStateToken);
        }

        /// <summary>
        /// Resolves whether a given element category should be rendered according to the Doc 24 §5 table:
        /// - StaticTerrain: Unknown=Hidden, Explored=Dimmed, Visible=Full.
        /// - DynamicEntity (players, enemies, pickups, projectiles, abilities): Visible ONLY.
        /// - StatefulStaticObject: Unknown=Hidden, Explored=LastObserved, Visible=Live.
        /// </summary>
        public static bool ShouldRenderElement(FogOfWarElementCategory category, FogOfWarCellState cellState)
        {
            return category switch
            {
                FogOfWarElementCategory.StaticTerrain => cellState != FogOfWarCellState.Unknown,
                FogOfWarElementCategory.DynamicEntity => cellState == FogOfWarCellState.Visible,
                FogOfWarElementCategory.StatefulStaticObject => cellState != FogOfWarCellState.Unknown,
                _ => false
            };
        }
    }
}

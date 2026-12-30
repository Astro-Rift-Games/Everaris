using System.Collections.Generic;

/// <summary>What an enemy is doing when it asks for a path.</summary>
public enum PathRequestActivity : byte
{
    /// <summary>Patrol, return home or noise investigation.</summary>
    Routine = 0,
    Pursuit = 1
}

/// <summary>
/// Shares a fixed number of path searches per simulation tick among the enemies of one <see cref="PathfindingGrid"/> (Host only).
///
/// An enemy that needs a path asks on every tick until it is served. While nobody waits, requests are served at once in the order
/// they arrive. The rest wait, and the next ticks serve the best of them: first those whose route was cut by a cota or topology
/// change, then pursuers, then the nearest to its goal. Waiting raises the rank, so everybody is served in the end.
/// </summary>
public sealed class PathRequestScheduler
{
    private const int TicksPerRank = 8;

    private struct Request
    {
        public object Owner;
        public uint Key;
        public int Rank;
        public float SqrDistance;
        public int SinceTick;
        public int LastAskedTick;
        public bool IsGranted;
    }

    private readonly List<Request> _waiting = new List<Request>(32);
    private readonly int _budget;
    private int _tick = int.MinValue;
    private int _remaining;

    public PathRequestScheduler(int searchesPerTick)
    {
        _budget = System.Math.Max(1, searchesPerTick);
    }

    /// <summary>Requests that were not served yet.</summary>
    public int WaitingCount => _waiting.Count;

    /// <summary>True when <paramref name="owner"/> may search now. Otherwise it keeps its turn by asking again on the next tick.</summary>
    /// <param name="key">Breaks ties in a way that does not depend on the order of the calls.</param>
    public bool TryAcquire(object owner, uint key, PathRequestActivity activity, bool isRouteCut, float sqrDistance, int tick)
    {
        if (tick != _tick) BeginTick(tick);

        int rank = (isRouteCut ? 2 : 0) + (activity == PathRequestActivity.Pursuit ? 1 : 0);
        for (int i = 0; i < _waiting.Count; i++)
        {
            Request request = _waiting[i];
            if (!ReferenceEquals(request.Owner, owner)) continue;
            if (request.IsGranted)
            {
                _waiting.RemoveAt(i);
                return true;
            }

            request.Rank = rank;
            request.SqrDistance = sqrDistance;
            request.LastAskedTick = tick;
            _waiting[i] = request;
            return false;
        }

        if (_remaining > 0)
        {
            _remaining--;
            return true;
        }

        _waiting.Add(new Request
        {
            Owner = owner, Key = key, Rank = rank, SqrDistance = sqrDistance, SinceTick = tick, LastAskedTick = tick
        });
        return false;
    }

    /// <summary>Accounts for searches that ran without a request. What exceeds this tick is taken from the next ones.</summary>
    public void Charge(int searches, int tick)
    {
        if (tick != _tick) BeginTick(tick);
        _remaining -= searches;
    }

    private void BeginTick(int tick)
    {
        _remaining = _budget + System.Math.Min(0, _remaining);
        _tick = tick;

        // An enemy that died, attacks or lost interest no longer asks.
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            int silence = tick - _waiting[i].LastAskedTick;
            if (silence < 0 || silence > 1) _waiting.RemoveAt(i);
        }

        for (; _remaining > 0; _remaining--)
        {
            int best = -1;
            for (int i = 0; i < _waiting.Count; i++)
            {
                if (!_waiting[i].IsGranted && (best < 0 || IsBefore(_waiting[i], _waiting[best]))) best = i;
            }

            if (best < 0) return;
            Request granted = _waiting[best];
            granted.IsGranted = true;
            _waiting[best] = granted;
        }
    }

    private bool IsBefore(in Request a, in Request b)
    {
        int rankA = a.Rank + (_tick - a.SinceTick) / TicksPerRank;
        int rankB = b.Rank + (_tick - b.SinceTick) / TicksPerRank;
        if (rankA != rankB) return rankA > rankB;
        return a.SqrDistance != b.SqrDistance ? a.SqrDistance < b.SqrDistance : a.Key < b.Key;
    }
}

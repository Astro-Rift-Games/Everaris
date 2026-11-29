using UnityEngine;

/// <summary>
/// Lazily created, reused pool of <see cref="CollapseRockfallVisual"/> instances, one per authoritative rockfall slot
/// (<see cref="CollapseRockfallRules.MaxRockfalls"/>). Owned by <see cref="CollapseRiftPresenter"/>; the caller owns the root transform.
/// </summary>
public sealed class CollapseRockfallVisualPool
{
    private readonly Transform _root;
    private readonly CollapseRiftConfig _config;
    private readonly CollapseRockfallVisual[] _visuals = new CollapseRockfallVisual[CollapseRockfallRules.MaxRockfalls];

    public CollapseRockfallVisualPool(Transform root, CollapseRiftConfig config)
    {
        _root = root;
        _config = config;
    }

    public int CreatedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _visuals.Length; i++)
            {
                if (_visuals[i] != null)
                {
                    count++;
                }
            }

            return count;
        }
    }

    public CollapseRockfallVisual GetVisual(int slot)
    {
        return slot >= 0 && slot < _visuals.Length ? _visuals[slot] : null;
    }

    /// <summary>Mirrors one slot; returns true when a rockfall visibly lands live (see <see cref="CollapseRockfallVisual.Apply"/>).</summary>
    public bool Apply(int slot, in CollapseRockfallNetState state, int currentTick, float radius, bool suppressEffects)
    {
        if (slot < 0 || slot >= _visuals.Length)
        {
            return false;
        }

        CollapseRockfallVisual visual = _visuals[slot];
        if (visual == null)
        {
            if (!CollapseRockfallPresentationRules.IsVisible(state.Stage))
            {
                return false;
            }

            visual = Create(slot);
            _visuals[slot] = visual;
        }

        return visual.Apply(in state, currentTick, radius, suppressEffects);
    }

    public void HideAll()
    {
        for (int i = 0; i < _visuals.Length; i++)
        {
            if (_visuals[i] != null)
            {
                _visuals[i].Hide();
            }
        }
    }

    public void Dispose()
    {
        for (int i = 0; i < _visuals.Length; i++)
        {
            if (_visuals[i] == null)
            {
                continue;
            }

            GameObject go = _visuals[i].gameObject;
            _visuals[i] = null;
            if (Application.isPlaying)
            {
                Object.Destroy(go);
            }
            else
            {
                Object.DestroyImmediate(go);
            }
        }
    }

    private CollapseRockfallVisual Create(int slot)
    {
        var go = new GameObject($"Rockfall_{slot}");
        go.transform.SetParent(_root, false);
        if (!Application.isPlaying)
        {
            go.hideFlags = HideFlags.DontSave;
        }

        var visual = go.AddComponent<CollapseRockfallVisual>();
        visual.Initialize(_config);
        return visual;
    }
}

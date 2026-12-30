using UnityEngine;

/// <summary>
/// One reusable flight trail of <see cref="LocalEffectPool"/>. It follows a projectile as its child, stays behind to finish its tail and
/// then waits under the pool.
/// </summary>
[DisallowMultipleComponent]
public sealed class PooledTrail : MonoBehaviour
{
    private LocalEffectPool _pool;
    private GameObject _prefab;
    private TrailRenderer[] _lines;
    private Gradient[] _gradients;
    private ParticleSystem[] _systems;
    private ParticleSystem.MinMaxGradient[] _colors;
    private float _linesEndTime;

    internal GameObject Prefab => _prefab;
    internal bool IsFinished => Time.time >= _linesEndTime && !HasLiveParticles();

    internal void Initialize(LocalEffectPool pool, GameObject prefab)
    {
        _pool = pool;
        _prefab = prefab;
        _lines = GetComponentsInChildren<TrailRenderer>(true);
        _gradients = new Gradient[_lines.Length];
        for (int index = 0; index < _lines.Length; index++)
        {
            _gradients[index] = _lines[index].colorGradient;
            _lines[index].autodestruct = false;
        }

        _systems = GetComponentsInChildren<ParticleSystem>(true);
        _colors = new ParticleSystem.MinMaxGradient[_systems.Length];
        for (int index = 0; index < _systems.Length; index++)
        {
            ParticleSystem.MainModule main = _systems[index].main;
            _colors[index] = main.startColor;
            main.stopAction = ParticleSystemStopAction.None;
        }
    }

    internal void Begin(Transform flight, Color? tint)
    {
        Transform source = _prefab.transform;
        transform.SetParent(flight, false);
        transform.SetLocalPositionAndRotation(source.localPosition, source.localRotation);
        transform.localScale = source.localScale;
        gameObject.SetActive(true);
        for (int index = 0; index < _lines.Length; index++)
        {
            TrailRenderer line = _lines[index];
            line.colorGradient = _gradients[index];
            if (tint.HasValue) line.startColor = line.endColor = tint.Value;
            // After the move: otherwise it draws a line from where the previous flight ended.
            line.Clear();
            line.emitting = true;
        }

        for (int index = 0; index < _systems.Length; index++)
        {
            ParticleSystem system = _systems[index];
            ParticleSystem.MainModule main = system.main;
            main.startColor = tint.HasValue ? tint.Value : _colors[index];
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (main.playOnAwake) system.Play(false);
        }
    }

    /// <summary>Leaves the flight and fades out in place. False when its scene is already gone, so the caller must destroy it.</summary>
    internal bool TryFinish()
    {
        if (_pool == null) return false;
        transform.SetParent(_pool.transform, true);
        float longest = 0f;
        foreach (TrailRenderer line in _lines)
        {
            line.emitting = false;
            longest = Mathf.Max(longest, line.time);
        }

        _linesEndTime = Time.time + longest;
        foreach (ParticleSystem system in _systems) system.Stop(false, ParticleSystemStopBehavior.StopEmitting);
        _pool.FinishTrail(this);
        return true;
    }

    private bool HasLiveParticles()
    {
        foreach (ParticleSystem system in _systems)
            if (system.IsAlive(false)) return true;
        return false;
    }
}

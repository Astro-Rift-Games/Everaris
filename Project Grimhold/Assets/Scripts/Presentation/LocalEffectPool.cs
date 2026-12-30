using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Reuses the local one-shot effects, flight trails and stuck projectiles of one scene (TASK-414). It lives in that scene, like everything that it
/// creates, so unloading the scene releases all of it.
/// </summary>
[DisallowMultipleComponent]
public sealed class LocalEffectPool : MonoBehaviour
{
    /// <summary>Over the limit, the oldest instance is used again even if it still shows.</summary>
    public const int MaxEffectsPerPrefab = 32;
    public const int MaxStuckProjectiles = 128;

    private static LocalEffectPool s_active;

    private readonly Dictionary<ParticleSystem, EffectQueue> _effects = new();
    private readonly List<EffectQueue> _queues = new();
    private readonly List<StuckProjectileVisual> _stuck = new();
    private readonly Stack<StuckProjectileVisual> _parkedStuck = new();
    private readonly Dictionary<StuckSpriteCut, Sprite> _cuts = new();
    private readonly List<PooledTrail> _finishingTrails = new();
    private readonly Dictionary<GameObject, Stack<PooledTrail>> _parkedTrails = new();

    /// <summary>The pool of the active scene. Null outside Play Mode, where nothing would ever return to it.</summary>
    internal static LocalEffectPool Active
    {
        get
        {
            if (!Application.isPlaying) return null;
            Scene scene = SceneManager.GetActiveScene();
            if (s_active == null || s_active.gameObject.scene != scene)
                s_active = new GameObject(nameof(LocalEffectPool)).AddComponent<LocalEffectPool>();
            return s_active;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState() => s_active = null;

    internal ParticleSystem Play(ParticleSystem prefab, Vector2 position, Quaternion rotation, Color? tint, bool oneShot)
    {
        if (!_effects.TryGetValue(prefab, out EffectQueue queue))
        {
            queue = new EffectQueue(prefab);
            _effects.Add(prefab, queue);
            _queues.Add(queue);
        }

        return queue.Play(position, rotation, tint, oneShot);
    }

    /// <summary>A trail that follows the flight until <see cref="PooledTrail.TryFinish"/>. Never more than the projectiles that overlap.</summary>
    internal GameObject BeginTrail(GameObject prefab, Transform flight, Color? tint)
    {
        PooledTrail trail = null;
        if (_parkedTrails.TryGetValue(prefab, out Stack<PooledTrail> parked))
            while (trail == null && parked.Count > 0) trail = parked.Pop();
        if (trail == null)
        {
            trail = Instantiate(prefab, flight, false).AddComponent<PooledTrail>();
            trail.Initialize(this, prefab);
        }

        trail.Begin(flight, tint);
        return trail.gameObject;
    }

    internal void FinishTrail(PooledTrail trail) => _finishingTrails.Add(trail);

    private void ParkFinishedTrails()
    {
        for (int index = _finishingTrails.Count - 1; index >= 0; index--)
        {
            PooledTrail trail = _finishingTrails[index];
            if (trail != null)
            {
                if (!trail.IsFinished) continue;
                trail.gameObject.SetActive(false);
                if (!_parkedTrails.TryGetValue(trail.Prefab, out Stack<PooledTrail> parked))
                    _parkedTrails[trail.Prefab] = parked = new Stack<PooledTrail>();
                parked.Push(trail);
            }

            _finishingTrails.RemoveAt(index);
        }
    }

    /// <summary>A visual to initialize, active and without a parent.</summary>
    internal StuckProjectileVisual TakeStuckProjectile()
    {
        _stuck.RemoveAll(IsDestroyed);
        if (_stuck.Count >= MaxStuckProjectiles) Park(_stuck[0]);
        StuckProjectileVisual visual = null;
        while (visual == null && _parkedStuck.Count > 0) visual = _parkedStuck.Pop();
        if (visual == null) visual = StuckProjectileVisual.CreateInstance();
        else visual.gameObject.SetActive(true);
        _stuck.Add(visual);
        return visual;
    }

    internal void Park(StuckProjectileVisual visual)
    {
        _stuck.Remove(visual);
        visual.Clear();
        visual.gameObject.SetActive(false);
        _parkedStuck.Push(visual);
    }

    /// <summary>The cut sprite, shared by every stuck projectile that needs the same one. The pool owns it.</summary>
    internal Sprite GetCutSprite(in StuckSpriteCut cut)
    {
        if (_cuts.TryGetValue(cut, out Sprite sprite) && sprite != null) return sprite;
        return _cuts[cut] = cut.CreateSprite();
    }

    private static readonly Predicate<StuckProjectileVisual> IsDestroyed = visual => visual == null;

    private void Update()
    {
        foreach (EffectQueue queue in _queues) queue.ParkFinished();
        ParkFinishedTrails();
    }

    private void OnDestroy()
    {
        foreach (Sprite sprite in _cuts.Values)
            if (sprite != null) Destroy(sprite);
        _cuts.Clear();
    }

    private sealed class EffectQueue
    {
        private readonly ParticleSystem _prefab;
        // Oldest first.
        private readonly List<PooledEffect> _playing = new();
        private readonly Stack<PooledEffect> _parked = new();

        public EffectQueue(ParticleSystem prefab) => _prefab = prefab;

        public ParticleSystem Play(Vector2 position, Quaternion rotation, Color? tint, bool oneShot)
        {
            if (_playing.Count >= MaxEffectsPerPrefab)
            {
                _parked.Push(_playing[0]);
                _playing.RemoveAt(0);
            }

            PooledEffect effect = null;
            while (effect == null && _parked.Count > 0)
            {
                effect = _parked.Pop();
                if (effect.Root == null) effect = null;
            }

            effect ??= new PooledEffect(Instantiate(_prefab, position, rotation));
            effect.Play(position, rotation, tint, oneShot);
            _playing.Add(effect);
            return effect.Root;
        }

        public void ParkFinished()
        {
            for (int index = _playing.Count - 1; index >= 0; index--)
            {
                PooledEffect effect = _playing[index];
                if (effect.Root != null)
                {
                    if (effect.Root.IsAlive(true)) continue;
                    effect.Root.gameObject.SetActive(false);
                    _parked.Push(effect);
                }

                _playing.RemoveAt(index);
            }
        }
    }

    /// <summary>One instance and the authored values that a use can override.</summary>
    private sealed class PooledEffect
    {
        public readonly ParticleSystem Root;
        private readonly ParticleSystem[] _systems;
        private readonly ParticleSystem.MinMaxGradient[] _colors;
        private readonly bool[] _loops;

        public PooledEffect(ParticleSystem root)
        {
            Root = root;
            _systems = root.GetComponentsInChildren<ParticleSystem>(true);
            _colors = new ParticleSystem.MinMaxGradient[_systems.Length];
            _loops = new bool[_systems.Length];
            for (int index = 0; index < _systems.Length; index++)
            {
                ParticleSystem.MainModule main = _systems[index].main;
                _colors[index] = main.startColor;
                _loops[index] = main.loop;
                // The prefabs destroy themselves when they stop.
                main.stopAction = ParticleSystemStopAction.None;
            }
        }

        public void Play(Vector2 position, Quaternion rotation, Color? tint, bool oneShot)
        {
            Root.transform.SetPositionAndRotation(position, rotation);
            Root.gameObject.SetActive(true);
            // Also clears what play-on-awake already emitted with the previous values.
            Root.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            for (int index = 0; index < _systems.Length; index++)
            {
                ParticleSystem.MainModule main = _systems[index].main;
                main.loop = !oneShot && _loops[index];
                main.startColor = tint.HasValue ? tint.Value : _colors[index];
            }

            Root.Play(true);
        }
    }
}

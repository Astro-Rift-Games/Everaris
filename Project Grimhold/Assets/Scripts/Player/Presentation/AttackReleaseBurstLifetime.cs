using UnityEngine;

/// <summary>One-shot visual clone, used again when it finished; waits for every child system, not just the root's duration.</summary>
[DisallowMultipleComponent]
public sealed class AttackReleaseBurstLifetime : MonoBehaviour
{
    private ParticleSystem _prefab;
    private ParticleSystem _particles;
    private ParticleSystem[] _systems;
    private ParticleSystem.MinMaxGradient[] _colors;

    internal static void Play(ParticleSystem prefab, Transform root, AttackVfxDefinition.ResolvedPose pose, Color? tint, int sortingLayer)
    {
        if (prefab == null) return;
        AttackReleaseBurstLifetime burst = Take(prefab, root);
        ParticleSystem particles = burst._particles;
        GameObject instance = burst.gameObject;
        instance.transform.localPosition = pose.Position;
        instance.transform.localRotation = pose.Rotation;
        particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        for (int index = 0; index < burst._systems.Length; index++)
        {
            ParticleSystem system = burst._systems[index];
            var main = system.main;
            main.startColor = tint.HasValue ? tint.Value : burst._colors[index];
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            renderer.sortingLayerID = sortingLayer;
            renderer.sortingOrder = pose.SortingOrder;
        }
        ParticleEffectPlayer.PlayInPlace(particles, root.TransformPoint(pose.Position));
    }

    /// <summary>
    /// A finished burst of this root, or a new one. Bursts stay under their root: it can live outside the active scene, and Unity
    /// asserts when the burst's Light2D changes scene. No gameplay object or network state is created.
    /// </summary>
    private static AttackReleaseBurstLifetime Take(ParticleSystem prefab, Transform root)
    {
        for (int index = 0; index < root.childCount; index++)
        {
            GameObject child = root.GetChild(index).gameObject;
            if (child.activeSelf || !child.TryGetComponent(out AttackReleaseBurstLifetime finished) || finished._prefab != prefab) continue;
            child.SetActive(true);
            return finished;
        }

        ParticleSystem particles = Instantiate(prefab, root, false);
        particles.name = "AttackReleaseBurst";
        var burst = particles.gameObject.AddComponent<AttackReleaseBurstLifetime>();
        burst._prefab = prefab;
        burst._particles = particles;
        burst._systems = particles.GetComponentsInChildren<ParticleSystem>(true);
        burst._colors = new ParticleSystem.MinMaxGradient[burst._systems.Length];
        for (int index = 0; index < burst._systems.Length; index++)
        {
            var main = burst._systems[index].main;
            main.loop = false;
            main.stopAction = ParticleSystemStopAction.None;
            burst._colors[index] = main.startColor;
        }
        return burst;
    }

    private void LateUpdate()
    {
        if (!_particles.IsAlive(true)) gameObject.SetActive(false);
    }
}

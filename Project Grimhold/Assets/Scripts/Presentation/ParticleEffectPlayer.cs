using UnityEngine;

/// <summary>
/// Provee métodos estáticos para emitir feedback visual de partículas sin requerir 
/// emisores globales, respetando la arquitectura compositiva.
/// </summary>
public static class ParticleEffectPlayer
{
    /// <summary>
    /// Reproduce un ParticleSystem que ya existe en la escena, moviéndolo primero a la posición indicada.
    /// Útil para sistemas que viven dentro de un prefab y sobreviven al evento (ej. daño a character).
    /// Evita instanciación y allocations en runtime.
    /// </summary>
    /// <param name="ps">ParticleSystem a reproducir. Puede ser null.</param>
    /// <param name="position">Posición global donde emitir las partículas.</param>
    public static void PlayInPlace(ParticleSystem ps, Vector2 position)
    {
        if (ps == null)
        {
            return;
        }

        ps.transform.position = position;
        ps.Play();
    }

    /// <summary>
    /// Reproduce un efecto one-shot independiente de quien lo pide (ej. impactos de proyectil, consumo de ítems).
    /// En Play Mode la instancia sale de <see cref="LocalEffectPool"/> y vuelve sola al terminar: no guardar la referencia.
    /// </summary>
    /// <param name="prefab">Prefab de ParticleSystem. Puede ser null.</param>
    /// <param name="position">Posición global donde emitir las partículas.</param>
    /// <param name="rotation">Rotación de la instancia. Por defecto es identity.</param>
    /// <param name="tint">Color inicial de todos los sistemas. Sin valor usa el del prefab.</param>
    /// <param name="oneShot">Desactiva el loop del prefab.</param>
    /// <returns>El GameObject en uso, o null si el prefab era null.</returns>
    public static GameObject Play(ParticleSystem prefab, Vector2 position, Quaternion? rotation = null, Color? tint = null, bool oneShot = false)
    {
        if (prefab == null)
        {
            return null;
        }

        LocalEffectPool pool = LocalEffectPool.Active;
        return (pool != null
            ? pool.Play(prefab, position, rotation ?? Quaternion.identity, tint, oneShot)
            : PlayUnpooled(prefab, position, rotation ?? Quaternion.identity, tint, oneShot)).gameObject;
    }

    private static ParticleSystem PlayUnpooled(ParticleSystem prefab, Vector2 position, Quaternion rotation, Color? tint, bool oneShot)
    {
        ParticleSystem root = Object.Instantiate(prefab, position, rotation);
        // Clear any play-on-awake emission before presenting the configured one-shot this frame.
        root.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        foreach (ParticleSystem particles in root.GetComponentsInChildren<ParticleSystem>(true))
        {
            var main = particles.main;
            if (oneShot)
            {
                main.loop = false;
                main.stopAction = particles == root ? ParticleSystemStopAction.Destroy : ParticleSystemStopAction.None;
            }
            if (tint.HasValue) main.startColor = tint.Value;
        }
        root.Play();
        return root;
    }
}

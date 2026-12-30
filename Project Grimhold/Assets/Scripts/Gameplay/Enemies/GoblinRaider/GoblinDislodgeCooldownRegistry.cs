using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Runner-scoped State Authority registry tracking the shared 15 s dislodge cooldown per player
    /// across all Goblin Raiders (GD-28 §4, CA-07, CA-11). Started only after >= 1 Pickup succeeds.
    /// </summary>
    public static class GoblinDislodgeCooldownRegistry
    {
        private static readonly Dictionary<NetworkRunner, Dictionary<EntityId, int>> ExpirationTicksByRunner = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            ExpirationTicksByRunner.Clear();
        }

        public static bool CanTriggerDislodge(NetworkRunner runner, EntityId victimId)
        {
            if (runner == null || victimId.Value == 0)
            {
                return false;
            }

            if (!ExpirationTicksByRunner.TryGetValue(runner, out Dictionary<EntityId, int> map))
            {
                return true;
            }

            if (!map.TryGetValue(victimId, out int expirationTick))
            {
                return true;
            }

            if ((int)runner.Tick >= expirationTick)
            {
                map.Remove(victimId);
                return true;
            }

            return false;
        }

        public static void StartSharedCooldown(NetworkRunner runner, EntityId victimId, float cooldownSeconds)
        {
            if (runner == null || victimId.Value == 0 || !(cooldownSeconds > 0f))
            {
                return;
            }

            float dt = runner.DeltaTime > 0f ? runner.DeltaTime : (1f / 60f);
            int durationTicks = Math.Max(1, Mathf.CeilToInt(cooldownSeconds / dt));
            int expirationTick = (int)runner.Tick + durationTicks;

            if (!ExpirationTicksByRunner.TryGetValue(runner, out Dictionary<EntityId, int> map))
            {
                map = new Dictionary<EntityId, int>(8);
                ExpirationTicksByRunner[runner] = map;
            }

            map[victimId] = expirationTick;
        }

        public static void ClearRunner(NetworkRunner runner)
        {
            if (runner != null)
            {
                ExpirationTicksByRunner.Remove(runner);
            }
        }
    }
}

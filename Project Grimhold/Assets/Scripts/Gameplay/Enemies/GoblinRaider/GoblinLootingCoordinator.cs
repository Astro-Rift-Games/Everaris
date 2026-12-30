using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Runner-scoped State Authority coordinator for Goblin Raider groups (GD-28 §§5, 6, 9, US-106 / TASK-405):
    /// - Shares player detection alerts strictly within the same EncounterIdValue.
    /// - Coordinates 1-to-1 Pickup assignments (never blocks players; tie-break by NetworkId.Raw).
    /// - Coordinates divergent flee directions across simultaneously fleeing Goblins within Escape Leash.
    /// </summary>
    public static class GoblinLootingCoordinator
    {
        private sealed class RunnerState
        {
            public readonly List<GoblinRaiderAIController> Peers = new(8);
            public readonly Dictionary<EntityId, EntityId> GoblinByPickup = new();
            public readonly Dictionary<EntityId, EntityId> PickupByGoblin = new();
            public readonly Dictionary<EntityId, Vector2> ActiveFleeDirections = new();
        }

        private static readonly Dictionary<NetworkRunner, RunnerState> StatesByRunner = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            StatesByRunner.Clear();
        }

        private static RunnerState GetOrCreate(NetworkRunner runner)
        {
            if (!StatesByRunner.TryGetValue(runner, out RunnerState state))
            {
                state = new RunnerState();
                StatesByRunner[runner] = state;
            }

            return state;
        }

        public static void Register(NetworkRunner runner, GoblinRaiderAIController goblin)
        {
            if (runner == null || goblin == null) return;
            RunnerState state = GetOrCreate(runner);
            if (!state.Peers.Contains(goblin))
            {
                state.Peers.Add(goblin);
            }
        }

        public static void Unregister(NetworkRunner runner, GoblinRaiderAIController goblin)
        {
            if (runner == null || goblin == null || !StatesByRunner.TryGetValue(runner, out RunnerState state))
            {
                return;
            }

            state.Peers.Remove(goblin);
            EntityId id = goblin.CharacterId;
            if (id.Value != 0)
            {
                ReleaseAssignment(runner, id);
                state.ActiveFleeDirections.Remove(id);
            }

            if (state.Peers.Count == 0 && state.GoblinByPickup.Count == 0 && state.ActiveFleeDirections.Count == 0)
            {
                StatesByRunner.Remove(runner);
            }
        }

        public static void ReleaseAssignment(NetworkRunner runner, EntityId goblinId)
        {
            if (runner == null || goblinId.Value == 0 || !StatesByRunner.TryGetValue(runner, out RunnerState state))
            {
                return;
            }

            if (state.PickupByGoblin.TryGetValue(goblinId, out EntityId pickupId))
            {
                state.PickupByGoblin.Remove(goblinId);
                if (state.GoblinByPickup.TryGetValue(pickupId, out EntityId holder) && holder == goblinId)
                {
                    state.GoblinByPickup.Remove(pickupId);
                }
            }
        }

        public static void ClearFleeDirection(NetworkRunner runner, EntityId goblinId)
        {
            if (runner != null && goblinId.Value != 0 && StatesByRunner.TryGetValue(runner, out RunnerState state))
            {
                state.ActiveFleeDirections.Remove(goblinId);
            }
        }

        public static bool TryGetAssignedPickup(
            NetworkRunner runner,
            EntityId goblinId,
            out NetworkLootPickup pickup)
        {
            pickup = null;
            if (runner == null || goblinId.Value == 0 || !StatesByRunner.TryGetValue(runner, out RunnerState state))
            {
                return false;
            }

            if (!state.PickupByGoblin.TryGetValue(goblinId, out EntityId pickupId))
            {
                return false;
            }

            var netId = new NetworkId { Raw = unchecked((uint)pickupId.Value) };
            if (!runner.TryFindObject(netId, out NetworkObject netObj) || netObj == null || !netObj.IsValid)
            {
                ReleaseAssignment(runner, goblinId);
                return false;
            }

            pickup = netObj.GetComponent<NetworkLootPickup>();
            if (pickup == null || !pickup.IsAvailable || pickup.Amount <= 0 || pickup.LootDefinition == null)
            {
                ReleaseAssignment(runner, goblinId);
                pickup = null;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Assigns the closest eligible unassigned Pickup within <paramref name="detectRadius"/> to the
        /// closest available Goblin (1-to-1 AI coordination, never blocking players). Requires same
        /// floor/elevation band and navigable reachability, without requiring line of sight (CA-13, CA-14).
        /// </summary>
        public static bool TryAssignClosestEligiblePickup(
            NetworkRunner runner,
            GoblinRaiderAIController requester,
            float detectRadius,
            out NetworkLootPickup assignedPickup)
        {
            assignedPickup = null;
            if (runner == null || requester == null || !requester.CanAcceptNewPickupAssignment)
            {
                return false;
            }

            RunnerState state = GetOrCreate(runner);
            PruneInvalidAssignments(runner, state);

            EntityId requesterId = requester.CharacterId;
            if (state.PickupByGoblin.ContainsKey(requesterId))
            {
                return TryGetAssignedPickup(runner, requesterId, out assignedPickup);
            }

            Vector2 requesterPos = requester.transform.position;
            byte reqFloor = requester.ElevationFloorIndex;
            ElevationBand reqBand = requester.ElevationEffectiveBand;
            float radiusSqr = detectRadius * detectRadius;

            NetworkLootPickup[] allPickups = UnityEngine.Object.FindObjectsByType<NetworkLootPickup>();
            NetworkLootPickup bestPickup = null;
            float bestDistSqr = float.MaxValue;
            uint bestPickupRaw = uint.MaxValue;

            for (int i = 0; i < allPickups.Length; i++)
            {
                NetworkLootPickup candidate = allPickups[i];
                if (candidate == null || candidate.Object == null || !candidate.Object.IsValid ||
                    !candidate.IsAvailable || candidate.Amount <= 0 || candidate.LootDefinition == null)
                {
                    continue;
                }

                if (candidate.Runner != runner)
                {
                    continue;
                }

                EntityId pickupId = candidate.Id;
                if (state.GoblinByPickup.ContainsKey(pickupId))
                {
                    continue;
                }

                if (!requester.Bag.CanAcceptAny(candidate.LootDefinition, candidate.Amount))
                {
                    continue;
                }

                if (candidate.TryGetComponent(out WorldObjectElevation pickupElev))
                {
                    if (pickupElev.FloorIndex != reqFloor || pickupElev.EffectiveBand != reqBand)
                    {
                        continue;
                    }
                }
                else if (reqBand != ElevationBand.Base || reqFloor != 0)
                {
                    continue;
                }

                Vector2 pickupPos = candidate.transform.position;
                float distSqr = (pickupPos - requesterPos).sqrMagnitude;
                if (distSqr > radiusSqr)
                {
                    continue;
                }

                if (!requester.IsPickupNavigable(pickupPos))
                {
                    continue;
                }

                // Prefer requester only if no closer eligible free Goblin should claim this pickup first.
                if (IsAnotherFreeGoblinStrictlyCloser(state, requester, pickupPos, distSqr, detectRadius))
                {
                    continue;
                }

                uint raw = candidate.Object.Id.Raw;
                if (distSqr < bestDistSqr - 0.0001f || (Mathf.Abs(distSqr - bestDistSqr) <= 0.0001f && raw < bestPickupRaw))
                {
                    bestDistSqr = distSqr;
                    bestPickupRaw = raw;
                    bestPickup = candidate;
                }
            }

            if (bestPickup == null)
            {
                return false;
            }

            state.GoblinByPickup[bestPickup.Id] = requesterId;
            state.PickupByGoblin[requesterId] = bestPickup.Id;
            assignedPickup = bestPickup;
            return true;
        }

        private static bool IsAnotherFreeGoblinStrictlyCloser(
            RunnerState state,
            GoblinRaiderAIController requester,
            Vector2 pickupPos,
            float requesterDistSqr,
            float detectRadius)
        {
            byte reqFloor = requester.ElevationFloorIndex;
            ElevationBand reqBand = requester.ElevationEffectiveBand;
            uint reqRaw = requester.Object != null && requester.Object.IsValid ? requester.Object.Id.Raw : uint.MaxValue;
            float maxSqr = detectRadius * detectRadius;

            for (int i = 0; i < state.Peers.Count; i++)
            {
                GoblinRaiderAIController other = state.Peers[i];
                if (other == null || other == requester || !other.CanAcceptNewPickupAssignment)
                {
                    continue;
                }

                if (state.PickupByGoblin.ContainsKey(other.CharacterId))
                {
                    continue;
                }

                if (other.ElevationFloorIndex != reqFloor || other.ElevationEffectiveBand != reqBand)
                {
                    continue;
                }

                float otherDistSqr = ((Vector2)other.transform.position - pickupPos).sqrMagnitude;
                if (otherDistSqr > maxSqr)
                {
                    continue;
                }

                uint otherRaw = other.Object != null && other.Object.IsValid ? other.Object.Id.Raw : uint.MaxValue;
                if (otherDistSqr < requesterDistSqr - 0.01f ||
                    (Mathf.Abs(otherDistSqr - requesterDistSqr) <= 0.01f && otherRaw < reqRaw))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Selects a divergent navigable flee direction staying inside Escape Leash (18 u) from Home Area.
        /// Penalizes angles already taken by other fleeing Goblins; allows sharing a direction if no
        /// alternative navigable corridor exists (CA-19).
        /// </summary>
        public static bool TrySelectDivergentFleeDirection(
            NetworkRunner runner,
            GoblinRaiderAIController goblin,
            Vector2 selfPos,
            Vector2 homePos,
            float escapeLeash,
            Vector2 threatCentroid,
            Func<Vector2, bool> isNavigableDestination,
            out Vector2 chosenDirection)
        {
            chosenDirection = Vector2.zero;
            if (runner == null || goblin == null)
            {
                return false;
            }

            RunnerState state = GetOrCreate(runner);
            EntityId selfId = goblin.CharacterId;

            Vector2 away = selfPos - threatCentroid;
            if (away.sqrMagnitude < 0.0001f)
            {
                float seedAngle = ((selfId.Value & 0xFF) / 255f) * Mathf.PI * 2f;
                away = new Vector2(Mathf.Cos(seedAngle), Mathf.Sin(seedAngle));
            }
            away.Normalize();

            float baseAngleDeg = Mathf.Atan2(away.y, away.x) * Mathf.Rad2Deg;
            float[] candidateOffsetsDeg = { 0f, 35f, -35f, 70f, -70f, 105f, -105f, 140f, -140f };
            float probeDistance = 2.0f;

            float bestScore = float.MinValue;
            Vector2 bestDir = Vector2.zero;

            for (int i = 0; i < candidateOffsetsDeg.Length; i++)
            {
                float rad = (baseAngleDeg + candidateOffsetsDeg[i]) * Mathf.Deg2Rad;
                Vector2 dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                Vector2 probePos = selfPos + dir * probeDistance;

                if (escapeLeash > 0f && Vector2.Distance(probePos, homePos) > escapeLeash)
                {
                    continue;
                }

                if (isNavigableDestination != null && !isNavigableDestination(probePos))
                {
                    continue;
                }

                // Prefer moving away from the threat while diverging strongly from other fleeing Goblins.
                float threatAlignment = Vector2.Dot(dir, away);
                float divergenceBonus = 1.0f;
                foreach (KeyValuePair<EntityId, Vector2> pair in state.ActiveFleeDirections)
                {
                    if (pair.Key == selfId) continue;
                    float similarity = Vector2.Dot(dir, pair.Value);
                    if (similarity > 0.35f)
                    {
                        divergenceBonus -= similarity * 1.4f;
                    }
                }

                float score = threatAlignment + divergenceBonus;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestDir = dir;
                }
            }

            if (bestDir.sqrMagnitude < 0.0001f)
            {
                state.ActiveFleeDirections.Remove(selfId);
                return false;
            }

            bestDir.Normalize();
            state.ActiveFleeDirections[selfId] = bestDir;
            chosenDirection = bestDir;
            return true;
        }

        public static void AlertSameEncounterPeers(
            NetworkRunner runner,
            GoblinRaiderAIController source,
            EntityId targetId,
            Transform targetTransform,
            int encounterId)
        {
            if (runner == null || encounterId <= 0 || !StatesByRunner.TryGetValue(runner, out RunnerState state))
            {
                return;
            }

            for (int i = 0; i < state.Peers.Count; i++)
            {
                GoblinRaiderAIController peer = state.Peers[i];
                if (peer == null || peer == source || peer.Character == null || !peer.Character.IsAlive)
                {
                    continue;
                }

                if (peer.Character.EncounterIdValue != encounterId)
                {
                    continue;
                }

                peer.Movement?.TryReceiveEncounterAlertAuthoritative(targetId, targetTransform);
            }
        }

        private static void PruneInvalidAssignments(NetworkRunner runner, RunnerState state)
        {
            var staleGoblins = new List<EntityId>();
            foreach (KeyValuePair<EntityId, EntityId> pair in state.PickupByGoblin)
            {
                bool goblinAlive = false;
                for (int i = 0; i < state.Peers.Count; i++)
                {
                    GoblinRaiderAIController p = state.Peers[i];
                    if (p != null && p.CharacterId == pair.Key && p.Character != null && p.Character.IsAlive)
                    {
                        goblinAlive = true;
                        break;
                    }
                }

                var netId = new NetworkId { Raw = unchecked((uint)pair.Value.Value) };
                bool pickupValid = runner.TryFindObject(netId, out NetworkObject obj) &&
                                   obj != null && obj.IsValid &&
                                   obj.TryGetComponent(out NetworkLootPickup pickup) &&
                                   pickup.IsAvailable && pickup.Amount > 0;

                if (!goblinAlive || !pickupValid)
                {
                    staleGoblins.Add(pair.Key);
                }
            }

            for (int i = 0; i < staleGoblins.Count; i++)
            {
                ReleaseAssignment(runner, staleGoblins[i]);
            }
        }
    }
}

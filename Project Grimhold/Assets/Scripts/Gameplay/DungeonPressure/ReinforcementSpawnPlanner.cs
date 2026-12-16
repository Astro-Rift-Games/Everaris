using UnityEngine;
using System.Collections.Generic;

namespace Spawning
{
    public enum ReinforcementRejection
    {
        None,
        Disabled,
        IntervalNotElapsed,
        PopulationBudgetExhausted,
        GlobalCapReached,
        NoReinforcementPoints,
        AllPointsTooCloseToPlayer,
        SpawnFailed,
        NoAffordableCandidate
    }

    public struct ReinforcementPlan
    {
        public int Count;
        public int PlannedThreatCost;
        public ReinforcementRejection Rejection;
    }

    public static class ReinforcementSpawnPlanner
    {
        /// <summary>
        /// Plans one reinforcement wave. The composition is chosen up front so that every planned enemy consumes its
        /// real threat cost from <paramref name="capacityBudget"/>: <see cref="ReinforcementPlan.PlannedThreatCost"/> is
        /// exactly what the population tracker discounts once the planned enemies spawn. The wave is capped by the
        /// policy's per-attempt count and the global headcount capacity; candidates without a defined threat cost are
        /// never planned.
        /// </summary>
        /// <param name="random">Selection source; null uses <see cref="UnityEngine.Random"/>.</param>
        /// <param name="plannedCandidates">Caller-owned buffer, cleared and filled with the planned composition.</param>
        public static ReinforcementPlan Plan<T>(
            ReinforcementPolicy policy,
            int capacityBudget,
            int capacityGlobal,
            bool intervalElapsed,
            bool hasValidPoints,
            IReadOnlyList<EnemySpawnCandidate<T>> candidates,
            string environment,
            System.Random random,
            List<EnemySpawnCandidate<T>> plannedCandidates)
        {
            plannedCandidates.Clear();

            if (policy.PopulationBudget <= 0)
                return Rejected(ReinforcementRejection.Disabled);

            if (!intervalElapsed)
                return Rejected(ReinforcementRejection.IntervalNotElapsed);

            if (capacityBudget <= 0)
                return Rejected(ReinforcementRejection.PopulationBudgetExhausted);

            if (capacityGlobal <= 0)
                return Rejected(ReinforcementRejection.GlobalCapReached);

            if (!hasValidPoints)
                return Rejected(ReinforcementRejection.NoReinforcementPoints);

            int maxCount = Mathf.Min(policy.MaxSpawnsPerAttempt, capacityGlobal);
            int remainingBudget = capacityBudget;
            while (plannedCandidates.Count < maxCount &&
                   WeightedEnemySelector.TrySelect(candidates, environment, remainingBudget, random, out var chosen, requireDefinedThreatCost: true))
            {
                plannedCandidates.Add(chosen);
                remainingBudget -= chosen.ThreatCost;
            }

            if (plannedCandidates.Count == 0)
                return Rejected(ReinforcementRejection.NoAffordableCandidate);

            return new ReinforcementPlan
            {
                Count = plannedCandidates.Count,
                PlannedThreatCost = capacityBudget - remainingBudget,
                Rejection = ReinforcementRejection.None
            };
        }

        private static ReinforcementPlan Rejected(ReinforcementRejection rejection)
        {
            return new ReinforcementPlan { Count = 0, PlannedThreatCost = 0, Rejection = rejection };
        }

        public static bool IsPointValid(
            Transform point, 
            IEnumerable<Vector3> playerPositions, 
            float minDistanceToPlayer)
        {
            if (point == null)
            {
                return false;
            }

            Vector3 pointPos = point.position;
            foreach (var playerPos in playerPositions)
            {
                if (Vector3.Distance(pointPos, playerPos) < minDistanceToPlayer)
                {
                    return false;
                }
            }

            return true;
        }

        public static Transform EvaluateAndSelectPoint(
            IReadOnlyList<Transform> availablePoints, 
            IEnumerable<Vector3> playerPositions, 
            float minDistanceToPlayer,
            List<Transform> validPointsBuffer)
        {
            return EvaluateAndSelectPoint(
                availablePoints,
                playerPositions,
                minDistanceToPlayer,
                validPointsBuffer,
                enemyId: null,
                obstacleMask: default);
        }

        public static Transform EvaluateAndSelectPoint(
            IReadOnlyList<Transform> availablePoints,
            IEnumerable<Vector3> playerPositions,
            float minDistanceToPlayer,
            List<Transform> validPointsBuffer,
            string enemyId,
            LayerMask obstacleMask)
        {
            if (availablePoints == null || availablePoints.Count == 0 || validPointsBuffer == null)
            {
                return null;
            }

            validPointsBuffer.Clear();
            bool checkSpatialProfile = !string.IsNullOrEmpty(enemyId);

            foreach (var point in availablePoints)
            {
                if (!IsPointValid(point, playerPositions, minDistanceToPlayer))
                {
                    continue;
                }

                if (checkSpatialProfile &&
                    !EnemySpawnSpatialRules.IsSpawnPointValidForProfile(
                        enemyId,
                        point.position,
                        obstacleMask))
                {
                    continue;
                }

                validPointsBuffer.Add(point);
            }

            if (validPointsBuffer.Count == 0)
            {
                return null;
            }

            return validPointsBuffer[Random.Range(0, validPointsBuffer.Count)];
        }
    }
}

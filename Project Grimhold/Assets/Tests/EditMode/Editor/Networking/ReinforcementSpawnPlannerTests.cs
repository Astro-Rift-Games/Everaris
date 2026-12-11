using NUnit.Framework;
using Spawning;
using UnityEngine;
using System.Collections.Generic;

namespace Grimhold.Tests.Networking
{
    [TestFixture]
    public class ReinforcementSpawnPlannerTests
    {
        private const string Environment = "catacombs";
        private static readonly int[] Seeds = { 1, 7, 42, 1234, 99999 };

        private readonly List<EnemySpawnCandidate<string>> _planned = new List<EnemySpawnCandidate<string>>();

        private ReinforcementPolicy CreateBasePolicy()
        {
            return new ReinforcementPolicy
            {
                PopulationBudget = 5,
                EvaluationIntervalSeconds = 10f,
                MinSecondsBetweenSpawns = 2f,
                MaxSpawnsPerAttempt = 3,
                MinDistanceToPlayer = 10f
            };
        }

        private static EnemySpawnCandidate<string> Candidate(string id, int threatCost, int weight = 10, bool hasDefinedThreatCost = true)
        {
            return new EnemySpawnCandidate<string>(id, id, weight, threatCost, null, hasDefinedThreatCost);
        }

        /// <summary>The cost the shipped configuration gives every standard enemy.</summary>
        private static List<EnemySpawnCandidate<string>> CostOneCandidates()
        {
            return new List<EnemySpawnCandidate<string>> { Candidate("slime", 1), Candidate("skeleton", 1) };
        }

        private ReinforcementPlan Plan(
            ReinforcementPolicy policy,
            int capacityBudget,
            int capacityGlobal,
            bool intervalElapsed,
            bool hasValidPoints,
            IReadOnlyList<EnemySpawnCandidate<string>> candidates,
            int seed = 1)
        {
            return ReinforcementSpawnPlanner.Plan(
                policy,
                capacityBudget,
                capacityGlobal,
                intervalElapsed,
                hasValidPoints,
                candidates,
                Environment,
                new System.Random(seed),
                _planned);
        }

        private int SumPlannedCost()
        {
            int sum = 0;
            foreach (var candidate in _planned)
            {
                sum += candidate.ThreatCost;
            }
            return sum;
        }

        // ---- Rejection order and the all-cost-1 baseline (behavior before TASK-375) ----

        [Test]
        public void Plan_WhenBudgetZero_ReturnsDisabled()
        {
            var policy = CreateBasePolicy();
            policy.PopulationBudget = 0;

            var plan = Plan(policy, 5, 5, true, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.Disabled, plan.Rejection);
            Assert.AreEqual(0, plan.Count);
            Assert.AreEqual(0, _planned.Count);
        }

        [Test]
        public void Plan_WhenIntervalNotElapsed_ReturnsIntervalNotElapsed()
        {
            var policy = CreateBasePolicy();

            var plan = Plan(policy, 5, 5, false, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.IntervalNotElapsed, plan.Rejection);
            Assert.AreEqual(0, plan.Count);
            Assert.AreEqual(0, _planned.Count);
        }

        [Test]
        public void Plan_WhenCapacityBudgetZero_ReturnsPopulationBudgetExhausted()
        {
            var policy = CreateBasePolicy();

            var plan = Plan(policy, 0, 5, true, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.PopulationBudgetExhausted, plan.Rejection);
            Assert.AreEqual(0, plan.Count);
            Assert.AreEqual(0, _planned.Count);
        }

        [Test]
        public void Plan_WhenCapacityGlobalZero_ReturnsGlobalCapReached()
        {
            var policy = CreateBasePolicy();

            var plan = Plan(policy, 5, 0, true, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.GlobalCapReached, plan.Rejection);
            Assert.AreEqual(0, plan.Count);
            Assert.AreEqual(0, _planned.Count);
        }

        [Test]
        public void Plan_WhenNoValidPoints_ReturnsNoReinforcementPoints()
        {
            var policy = CreateBasePolicy();

            var plan = Plan(policy, 5, 5, true, false, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.NoReinforcementPoints, plan.Rejection);
            Assert.AreEqual(0, plan.Count);
            Assert.AreEqual(0, _planned.Count);
        }

        [Test]
        public void Plan_WhenAllConditionsMet_ClampsToMaxPerAttempt()
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 2;

            var plan = Plan(policy, 5, 5, true, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.None, plan.Rejection);
            Assert.AreEqual(2, plan.Count);
            Assert.AreEqual(2, _planned.Count);
            Assert.AreEqual(2, plan.PlannedThreatCost);
        }

        [Test]
        public void Plan_WhenCapacityBudgetIsLower_ClampsToCapacityBudget()
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 5;

            var plan = Plan(policy, 2, 5, true, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.None, plan.Rejection);
            Assert.AreEqual(2, plan.Count);
            Assert.AreEqual(2, _planned.Count);
            Assert.AreEqual(2, plan.PlannedThreatCost);
        }

        [Test]
        public void Plan_WhenCapacityGlobalIsLower_ClampsToCapacityGlobal()
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 5;

            var plan = Plan(policy, 5, 1, true, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.None, plan.Rejection);
            Assert.AreEqual(1, plan.Count);
            Assert.AreEqual(1, _planned.Count);
            Assert.AreEqual(1, plan.PlannedThreatCost);
        }

        [Test]
        public void Plan_WithAllCostOneEnemies_MatchesPreviousFixedCostCount([Values(1, 2, 3, 5, 8)] int capacityBudget)
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 4;
            int previousCount = Mathf.Min(policy.MaxSpawnsPerAttempt, capacityBudget, 6);

            var plan = Plan(policy, capacityBudget, 6, true, true, CostOneCandidates());

            Assert.AreEqual(ReinforcementRejection.None, plan.Rejection);
            Assert.AreEqual(previousCount, plan.Count);
            Assert.AreEqual(previousCount, _planned.Count);
            Assert.AreEqual(previousCount, plan.PlannedThreatCost);
        }

        // ---- Real threat cost (TASK-375) ----

        [Test]
        public void Plan_WithOnlyCostTwoEnemies_AdmitsHalfOfTheCostOneCountRoundedDown([Values(4, 5, 7)] int capacityBudget)
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 10; // Budget, not the per-attempt cap, must be the binding limit.

            var costOne = Plan(policy, capacityBudget, 10, true, true, CostOneCandidates());
            int costOneCount = costOne.Count;

            var plan = Plan(policy, capacityBudget, 10, true, true, new[] { Candidate("specter", 2) });

            Assert.AreEqual(capacityBudget, costOneCount, "Precondition: with cost 1 the budget admits N reinforcements.");
            Assert.AreEqual(ReinforcementRejection.None, plan.Rejection);
            Assert.AreEqual(capacityBudget / 2, plan.Count);
            Assert.AreEqual(plan.Count, _planned.Count);
            Assert.AreEqual(plan.Count * 2, plan.PlannedThreatCost);
        }

        [Test]
        public void Plan_PlannedThreatCost_IsTheSumOfThePlannedEnemiesCost([ValueSource(nameof(Seeds))] int seed)
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 10;
            var mixed = new[] { Candidate("slime", 1), Candidate("specter", 2) };

            var plan = Plan(policy, 7, 10, true, true, mixed, seed);

            Assert.AreEqual(ReinforcementRejection.None, plan.Rejection);
            Assert.AreEqual(_planned.Count, plan.Count);
            Assert.AreEqual(SumPlannedCost(), plan.PlannedThreatCost);
        }

        [Test]
        public void Plan_WithMixedCostsAndExactBudget_UsesTheWholeBudgetWithoutExceedingIt([ValueSource(nameof(Seeds))] int seed)
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 10;
            var mixed = new[] { Candidate("slime", 1), Candidate("specter", 2) };

            var plan = Plan(policy, 6, 10, true, true, mixed, seed);

            // A cost-1 enemy always fits a positive remainder, so the plan stops only at an exhausted budget.
            Assert.AreEqual(6, plan.PlannedThreatCost);
            Assert.AreEqual(6, SumPlannedCost());
        }

        [Test]
        public void Plan_NeverExceedsTheAvailableBudget([Values(1, 2, 3, 4, 5, 6, 7)] int capacityBudget, [ValueSource(nameof(Seeds))] int seed)
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 10;
            var expensive = new[] { Candidate("specter", 2), Candidate("brute", 3) };

            var plan = Plan(policy, capacityBudget, 10, true, true, expensive, seed);

            Assert.LessOrEqual(plan.PlannedThreatCost, capacityBudget);
            Assert.AreEqual(SumPlannedCost(), plan.PlannedThreatCost);
            foreach (var candidate in _planned)
            {
                Assert.LessOrEqual(candidate.ThreatCost, capacityBudget);
            }
        }

        [Test]
        public void Plan_WhenEveryEnemyCostsMoreThanTheAvailableBudget_PlansNothing()
        {
            var policy = CreateBasePolicy();

            var plan = Plan(policy, 1, 5, true, true, new[] { Candidate("specter", 2) });

            Assert.AreEqual(ReinforcementRejection.NoAffordableCandidate, plan.Rejection);
            Assert.AreEqual(0, plan.Count);
            Assert.AreEqual(0, plan.PlannedThreatCost);
            Assert.AreEqual(0, _planned.Count);
        }

        [Test]
        public void Plan_WhenTheConfiguredCostChanges_ThePlanChangesWithoutOtherInput()
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 10;

            var asCostTwo = Plan(policy, 7, 10, true, true, new[] { Candidate("brute", 2) });
            var asCostThree = Plan(policy, 7, 10, true, true, new[] { Candidate("brute", 3) });

            Assert.AreEqual(3, asCostTwo.Count);
            Assert.AreEqual(6, asCostTwo.PlannedThreatCost);
            Assert.AreEqual(2, asCostThree.Count);
            Assert.AreEqual(6, asCostThree.PlannedThreatCost);
        }

        [Test]
        public void Plan_WithExpensiveEnemies_StillRespectsThePerAttemptAndGlobalCaps()
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 2;

            var perAttempt = Plan(policy, 10, 10, true, true, new[] { Candidate("specter", 2) });
            Assert.AreEqual(2, perAttempt.Count);

            policy.MaxSpawnsPerAttempt = 5;
            var global = Plan(policy, 10, 1, true, true, new[] { Candidate("specter", 2) });
            Assert.AreEqual(1, global.Count);
        }

        [Test]
        public void Plan_RespectsTheDungeonEnvironment()
        {
            var policy = CreateBasePolicy();
            var forestOnly = new EnemySpawnCandidate<string>("wolf", "wolf", 10, 1, "forest");

            var plan = Plan(policy, 5, 5, true, true, new[] { forestOnly });

            Assert.AreEqual(ReinforcementRejection.NoAffordableCandidate, plan.Rejection);
            Assert.AreEqual(0, _planned.Count);
        }

        [Test]
        public void Plan_ClearsThePlannedBufferFromAPreviousWave()
        {
            var policy = CreateBasePolicy();
            Plan(policy, 3, 5, true, true, CostOneCandidates());

            Plan(policy, 0, 5, true, true, CostOneCandidates());

            Assert.AreEqual(0, _planned.Count);
        }

        // ---- Enemies without a defined threat cost ----

        [Test]
        public void Plan_NeverPlansAnEnemyWithoutADefinedThreatCost([ValueSource(nameof(Seeds))] int seed)
        {
            var policy = CreateBasePolicy();
            policy.MaxSpawnsPerAttempt = 10;
            var candidates = new[] { Candidate("undefined", 1, weight: 1000, hasDefinedThreatCost: false), Candidate("slime", 1) };

            var plan = Plan(policy, 5, 10, true, true, candidates, seed);

            Assert.AreEqual(5, plan.Count);
            foreach (var candidate in _planned)
            {
                Assert.AreEqual("slime", candidate.EnemyId);
            }
        }

        [Test]
        public void Plan_WhenNoEnemyHasADefinedThreatCost_PlansNothing()
        {
            var policy = CreateBasePolicy();

            var plan = Plan(policy, 5, 5, true, true, new[] { Candidate("undefined", 1, hasDefinedThreatCost: false) });

            Assert.AreEqual(ReinforcementRejection.NoAffordableCandidate, plan.Rejection);
            Assert.AreEqual(0, plan.Count);
            Assert.AreEqual(0, _planned.Count);
        }

        // ---- Spawn point selection (unchanged) ----

        [Test]
        public void EvaluateAndSelectPoint_WhenAllPointsTooClose_ReturnsNull()
        {
            var points = new List<Transform>();
            var go1 = new GameObject("p1"); go1.transform.position = Vector3.zero;
            var go2 = new GameObject("p2"); go2.transform.position = Vector3.right * 2f;
            points.Add(go1.transform);
            points.Add(go2.transform);

            var playerPositions = new List<Vector3> { Vector3.zero };
            var buffer = new List<Transform>();

            // Require min distance 5
            var selected = ReinforcementSpawnPlanner.EvaluateAndSelectPoint(points, playerPositions, 5f, buffer);

            Assert.IsNull(selected);
            Assert.AreEqual(0, buffer.Count);

            Object.DestroyImmediate(go1);
            Object.DestroyImmediate(go2);
        }

        [Test]
        public void EvaluateAndSelectPoint_WhenOnePointNearPlayer_SelectsFarPoint()
        {
            var points = new List<Transform>();
            var nearGo = new GameObject("near"); nearGo.transform.position = Vector3.right * 2f;
            var farGo = new GameObject("far"); farGo.transform.position = Vector3.right * 20f;
            points.Add(nearGo.transform);
            points.Add(farGo.transform);

            var playerPositions = new List<Vector3> { Vector3.zero };
            var buffer = new List<Transform>();

            var selected = ReinforcementSpawnPlanner.EvaluateAndSelectPoint(points, playerPositions, 5f, buffer);

            Assert.AreSame(farGo.transform, selected);
            Assert.AreEqual(1, buffer.Count);

            Object.DestroyImmediate(nearGo);
            Object.DestroyImmediate(farGo);
        }
    }
}

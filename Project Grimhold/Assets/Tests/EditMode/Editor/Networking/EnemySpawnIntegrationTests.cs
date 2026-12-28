using System;
using System.Collections.Generic;
using NUnit.Framework;
using Spawning;
using UnityEngine;
using UnityEngine.TestTools;
using ProjectGrimhold.Gameplay.Enemies.Specter;

namespace Grimhold.Tests.Networking
{
    [TestFixture]
    public sealed class EnemySpawnIntegrationTests
    {
        [Test]
        public void DungeonEnvironmentResolver_ResolvesKnownAndCustomScenes()
        {
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment("Gameplay_Catacombs_01"), Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment("Crypt_Level_2"), Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment("Dungeon_Main"), Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment("Town_Hub"), Is.EqualTo("town"));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment("LobbyScene"), Is.EqualTo("town"));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment("Forest_Zone"), Is.EqualTo("forest_zone"));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment(null), Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment(""), Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
            Assert.That(DungeonEnvironmentResolver.ResolveEnvironment("   "), Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
        }

        [Test]
        public void EnemyThreatCost_ReturnsCorrectCost_ForMvpProfilesAndFallback()
        {
            Assert.That(EnemyThreatCost.DefaultCost, Is.EqualTo(4));
            Assert.That(EnemyThreatCost.GreenSlimeCost, Is.EqualTo(4));
            Assert.That(EnemyThreatCost.RedSlimeCost, Is.EqualTo(5));
            Assert.That(EnemyThreatCost.SkeletonRangedCost, Is.EqualTo(6));
            Assert.That(EnemyThreatCost.SkeletonWarriorCost, Is.EqualTo(6));
            Assert.That(EnemyThreatCost.SpecterCost, Is.EqualTo(8));
            Assert.That(EnemyThreatCost.BoneGolemCost, Is.EqualTo(12));

            Assert.That(EnemyThreatCost.GetCost("specter"), Is.EqualTo(8));
            Assert.That(EnemyThreatCost.GetCost("Specter"), Is.EqualTo(8));
            Assert.That(EnemyThreatCost.GetCost("SPECTER"), Is.EqualTo(8));
            Assert.That(EnemyThreatCost.GetCost("green-slime"), Is.EqualTo(4));
            Assert.That(EnemyThreatCost.GetCost("red-slime"), Is.EqualTo(5));
            Assert.That(EnemyThreatCost.GetCost("skeleton-ranged"), Is.EqualTo(6));
            Assert.That(EnemyThreatCost.GetCost("skeleton-warrior-defensive"), Is.EqualTo(6));
            Assert.That(EnemyThreatCost.GetCost("skeleton-warrior-offensive"), Is.EqualTo(6));
            Assert.That(EnemyThreatCost.GetCost("bone-golem"), Is.EqualTo(12));

            Assert.That(EnemyThreatCost.GetCost((string)null), Is.EqualTo(EnemyThreatCost.DefaultCost));
            Assert.That(EnemyThreatCost.GetCost(""), Is.EqualTo(EnemyThreatCost.DefaultCost));
        }

        [Test]
        public void EnemySpawnCandidateResolver_ResolvesSpecterComponent_WithCatacombsAndCostEight()
        {
            var go = new GameObject("TestSpecterPrefab");
            try
            {
                go.AddComponent<SpecterAIController>();
                var candidate = EnemySpawnCandidateResolver.ResolveCandidateFromGameObject("specter_ref", go);

                Assert.That(candidate.EnemyId, Is.EqualTo("specter"));
                Assert.That(candidate.Weight, Is.EqualTo(15));
                Assert.That(candidate.ThreatCost, Is.EqualTo(8));
                Assert.That(candidate.RequiredEnvironment, Is.EqualTo("catacombs"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void EnemySpawnCandidateResolver_ResolvesAuthoredMetadata_WhenAttached()
        {
            var go = new GameObject("TestCustomEnemy");
            try
            {
                var meta = go.AddComponent<EnemySpawnMetadata>();
                meta.Configure("blood_golem", 20, 3, "crypt");

                var candidate = EnemySpawnCandidateResolver.ResolveCandidateFromGameObject("golem_ref", go);

                Assert.That(candidate.EnemyId, Is.EqualTo("blood_golem"));
                Assert.That(candidate.Weight, Is.EqualTo(20));
                Assert.That(candidate.ThreatCost, Is.EqualTo(3));
                Assert.That(candidate.RequiredEnvironment, Is.EqualTo("crypt"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void EnemySpawnCandidateResolver_FallbackDefault_WhenNoComponentsFound()
        {
            var go = new GameObject("TestPlainEnemy");
            try
            {
                var candidate = EnemySpawnCandidateResolver.ResolveCandidateFromGameObject("plain_ref", go);

                Assert.That(candidate.EnemyId, Is.EqualTo("enemy"));
                Assert.That(candidate.Weight, Is.EqualTo(45));
                Assert.That(candidate.ThreatCost, Is.EqualTo(EnemyThreatCost.DefaultCost));
                Assert.That(candidate.RequiredEnvironment, Is.Null);
                Assert.That(candidate.HasDefinedThreatCost, Is.True, "The archetype default is the current configuration, not a missing cost.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void EnemySpawnCandidateResolver_ConfiguredEnemies_HaveADefinedThreatCost()
        {
            var specter = new GameObject("TestSpecterPrefab");
            var authored = new GameObject("TestAuthoredEnemy");
            try
            {
                specter.AddComponent<SpecterAIController>();
                authored.AddComponent<EnemySpawnMetadata>().Configure("blood_golem", 20, 3);

                Assert.That(EnemySpawnCandidateResolver.ResolveCandidateFromGameObject("specter_ref", specter).HasDefinedThreatCost, Is.True);
                Assert.That(EnemySpawnCandidateResolver.ResolveCandidateFromGameObject("golem_ref", authored).HasDefinedThreatCost, Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(specter);
                UnityEngine.Object.DestroyImmediate(authored);
            }
        }

        [Test]
        public void EnemySpawnCandidateResolver_MissingPrefab_HasNoDefinedThreatCostAndLogsIt()
        {
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("threat cost.*undefined", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

            var candidate = EnemySpawnCandidateResolver.ResolveCandidateFromGameObject("missing_ref", null);

            Assert.That(candidate.HasDefinedThreatCost, Is.False);
            Assert.That(candidate.Weight, Is.EqualTo(0));
        }

        [Test]
        public void ThreatBudget_Simulation_EnsuresEncounterNeverExceedsRoomBudget()
        {
            var candidates = new List<EnemySpawnCandidate<string>>
            {
                new EnemySpawnCandidate<string>("slime", "slime", weight: 45, threatCost: 1),
                new EnemySpawnCandidate<string>("skeleton", "skeleton", weight: 45, threatCost: 1),
                new EnemySpawnCandidate<string>("specter", "specter", weight: 10, threatCost: 2, requiredEnvironment: "catacombs")
            };

            var random = new System.Random(1337);
            const int roomThreatBudget = 7;
            const int maxRequestedAmount = 10;

            for (int run = 0; run < 100; run++)
            {
                int remainingBudget = roomThreatBudget;
                int totalThreatSpawned = 0;
                int countSpawned = 0;

                for (int i = 0; i < maxRequestedAmount; i++)
                {
                    if (remainingBudget <= 0)
                    {
                        break;
                    }

                    if (WeightedEnemySelector.TrySelect(candidates, "catacombs", remainingBudget, random, out var selected))
                    {
                        totalThreatSpawned += selected.ThreatCost;
                        remainingBudget -= selected.ThreatCost;
                        countSpawned++;
                    }
                    else
                    {
                        break;
                    }
                }

                Assert.That(totalThreatSpawned, Is.LessThanOrEqualTo(roomThreatBudget),
                    $"Run {run} exceeded budget: spawned {totalThreatSpawned} threat vs max {roomThreatBudget}");
                Assert.That(countSpawned, Is.GreaterThan(0), "At least one enemy should spawn with budget 7");
            }
        }

        [Test]
        public void ThreatBudget_Simulation_InNonCatacombs_NeverSpawnsSpecterEvenWithLargeBudget()
        {
            var candidates = new List<EnemySpawnCandidate<string>>
            {
                new EnemySpawnCandidate<string>("slime", "slime", weight: 45, threatCost: 1),
                new EnemySpawnCandidate<string>("skeleton", "skeleton", weight: 45, threatCost: 1),
                new EnemySpawnCandidate<string>("specter", "specter", weight: 10, threatCost: 2, requiredEnvironment: "catacombs")
            };

            var random = new System.Random(999);
            const int roomThreatBudget = 50;

            int remainingBudget = roomThreatBudget;
            int specterCount = 0;

            while (remainingBudget > 0)
            {
                if (WeightedEnemySelector.TrySelect(candidates, "graveyard", remainingBudget, random, out var selected))
                {
                    if (selected.EnemyId == "specter")
                    {
                        specterCount++;
                    }
                    remainingBudget -= selected.ThreatCost;
                }
                else
                {
                    break;
                }
            }

            Assert.That(specterCount, Is.EqualTo(0), "Specter must never spawn outside catacombs environment");
        }
    }
}

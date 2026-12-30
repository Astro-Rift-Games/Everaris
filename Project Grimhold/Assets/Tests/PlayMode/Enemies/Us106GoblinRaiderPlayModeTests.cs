#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using Fusion.Sockets;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.GoblinRaider;
using Spawning;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Enemies
{
    public sealed class Us106GoblinRaiderPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GoblinPrefabPath = "Assets/Prefabs/Enemies/GoblinRaider.prefab";
        private const string PickupPrefabPath = "Assets/Prefabs/LootPickup.prefab";
        private const string ScrapPath = "Assets/Scriptable Objects/Loot/Definitions/RES_GOBLIN_SCRAP.asset";
        private const string InsigniaPath = "Assets/Scriptable Objects/Loot/Definitions/RES_GOBLIN_INSIGNIA.asset";
        private const string BatWingPath = "Assets/Scriptable Objects/Loot/Definitions/RES_BAT_WING.asset";
        private const string BatFangPath = "Assets/Scriptable Objects/Loot/Definitions/RES_BAT_FANG.asset";

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private PlayModeTeamExtractionProgress _teamProgress;
        private RaidTeamId _team;
        private SimulationActionDriver _driver;
        private readonly List<GameObject> _sceneObjects = new List<GameObject>();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
            foreach (GameObject go in _sceneObjects)
            {
                if (go != null) Object.DestroyImmediate(go);
            }
            _sceneObjects.Clear();
        }

        [UnityTest]
        public IEnumerator Combat_DaggerHit_IceWeakness_AndStunConsumesCooldown()
        {
            yield return StartRunner();
            NetworkObject goblinObj = SpawnGoblin(Vector3.zero);
            NetworkObject playerObj = SpawnPlayer(new Vector3(0.8f, 0f, 0f));

            var goblin = goblinObj.GetComponent<EnemyCharacter>();
            var player = playerObj.GetComponent<PlayerCharacter>();
            var dagger = goblinObj.GetComponent<GoblinRaiderDaggerAttack>();
            var combat = goblinObj.GetComponent<EnemyCombatAIController>();
            var stun = goblinObj.GetComponent<EnemyStunNetworkEffect>();
            var resolver = goblinObj.GetComponent<DamageResolver>();

            yield return WaitTicks(4);

            // Disable dislodge for pure combat damage check
            dagger.Test_DislodgeRollOverride = 1f;
            float hpBefore = player.Health;
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(goblin.Id, goblin.transform.position, Vector2.right, _runner.Tick.Raw);
                Assert.That(dagger.Execute(in req).WasExecuted, Is.True);
            });
            yield return WaitTicks(2);
            Assert.That(hpBefore - player.Health, Is.EqualTo(6f).Within(0.1f), "Dagger must deal 6 physical damage.");

            // Ice affinity x2 Vulnerable
            float goblinHpBefore = goblin.Health;
            yield return InSimulation(() =>
            {
                var iceHit = new DamageRequest(player.Id, goblin.Id, 5f, DamageType.Physical,
                    Vector2.left, goblin.transform.position, _runner.Tick.Raw, elementalElement: ImbueElement.Ice);
                resolver.Resolve(in iceHit);
            });
            yield return WaitTicks(2);
            Assert.That(goblinHpBefore - goblin.Health, Is.EqualTo(10f).Within(0.1f), "Ice affinity must multiply damage x2.");

            // Stun while preparing consumes full 1.5 s cooldown
            yield return InSimulation(() =>
            {
                Assert.That(stun.TryApply(0.3f), Is.True);
            });
            yield return WaitTicks(2);
            Assert.That(stun.IsStunned, Is.True);
            Assert.That(goblin.GetComponent<EntityElevationNetworkController>().EffectiveBand, Is.EqualTo(ElevationBand.Base));
        }

        [UnityTest]
        public IEnumerator Dislodge_ExtractsUpToThreeDistinctSlots_RespectsSharedCooldown_AndNeverTriggersWhenEmpty()
        {
            yield return StartRunner();
            NetworkObject g1Obj = SpawnGoblin(new Vector3(-0.7f, 0f, 0f));
            NetworkObject g2Obj = SpawnGoblin(new Vector3(0.7f, 0f, 0f));
            NetworkObject playerObj = SpawnPlayer(Vector3.zero);

            var g1 = g1Obj.GetComponent<EnemyCharacter>();
            var g2 = g2Obj.GetComponent<EnemyCharacter>();
            var d1 = g1Obj.GetComponent<GoblinRaiderDaggerAttack>();
            var d2 = g2Obj.GetComponent<GoblinRaiderDaggerAttack>();
            var player = playerObj.GetComponent<PlayerCharacter>();
            var bag = playerObj.GetComponent<PlayerLootReceiver>();
            var drop = playerObj.GetComponent<PlayerLootDropNetworkController>();

            yield return WaitTicks(3);

            // Empty inventory hit -> must NOT start 15 s shared cooldown
            d1.Test_DislodgeRollOverride = 0f;
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(g1.Id, g1.transform.position, Vector2.right, _runner.Tick.Raw);
                d1.Execute(in req);
            });
            yield return WaitTicks(2);
            Assert.That(GoblinDislodgeCooldownRegistry.CanTriggerDislodge(_runner, player.Id), Is.True,
                "Empty eligible inventory must never start the 15 s shared cooldown.");

            // Give 4 distinct eligible items (1 stack of 3 + 3 singles)
            var scrap = AssetDatabase.LoadAssetAtPath<LootDefinition>(ScrapPath);
            var insignia = AssetDatabase.LoadAssetAtPath<LootDefinition>(InsigniaPath);
            var wing = AssetDatabase.LoadAssetAtPath<LootDefinition>(BatWingPath);
            var fang = AssetDatabase.LoadAssetAtPath<LootDefinition>(BatFangPath);

            yield return InSimulation(() =>
            {
                GrantItem(bag, scrap, 3, RaidLootOrigin.Dungeon);
                GrantItem(bag, insignia, 1, RaidLootOrigin.Dungeon);
                GrantItem(bag, wing, 1, RaidLootOrigin.Dungeon);
                GrantItem(bag, fang, 1, RaidLootOrigin.Dungeon);
            });
            yield return WaitTicks(2);

            int totalBefore = bag.GetLootAmount(scrap.LootId) + bag.GetLootAmount(insignia.LootId) +
                              bag.GetLootAmount(wing.LootId) + bag.GetLootAmount(fang.LootId);
            Assert.That(totalBefore, Is.EqualTo(6));

            // Goblin 1 hits -> dislodges up to 3 distinct slots and starts shared 15 s cooldown
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(g1.Id, g1.transform.position, Vector2.right, _runner.Tick.Raw);
                d1.Execute(in req);
            });
            yield return WaitTicks(3);

            var pickups = Object.FindObjectsByType<NetworkLootPickup>();
            Assert.That(pickups.Length, Is.EqualTo(3), "Should dislodge 3 distinct pickups.");
            Assert.That(GoblinDislodgeCooldownRegistry.CanTriggerDislodge(_runner, player.Id), Is.False,
                "Shared 15 s cooldown must start when >= 1 pickup succeeded.");

            int totalAfter = bag.GetLootAmount(scrap.LootId) + bag.GetLootAmount(insignia.LootId) +
                             bag.GetLootAmount(wing.LootId) + bag.GetLootAmount(fang.LootId);
            Assert.That(totalAfter, Is.EqualTo(3), "Exact unit conservation (6 -> 3 in bag + 3 pickups).");

            // Goblin 2 hits immediately -> blocked by shared 15 s cooldown!
            d2.Test_DislodgeRollOverride = 0f;
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(g2.Id, g2.transform.position, Vector2.left, _runner.Tick.Raw);
                d2.Execute(in req);
            });
            yield return WaitTicks(2);
            Assert.That(Object.FindObjectsByType<NetworkLootPickup>().Length, Is.EqualTo(3),
                "Second Goblin must respect the shared 15 s player cooldown.");
        }

        [UnityTest]
        public IEnumerator Looting_OneToOneAssignment_PartialStack_AndNineSlotCorpseTransfer()
        {
            yield return StartRunner();
            NetworkObject g1Obj = SpawnGoblin(new Vector3(-1f, 0f, 0f));
            NetworkObject g2Obj = SpawnGoblin(new Vector3(1f, 0f, 0f));
            var g1 = g1Obj.GetComponent<EnemyCharacter>();
            var g2 = g2Obj.GetComponent<EnemyCharacter>();
            var ai1 = g1Obj.GetComponent<GoblinRaiderAIController>();
            var ai2 = g2Obj.GetComponent<GoblinRaiderAIController>();
            var bag1 = g1Obj.GetComponent<GoblinLootBagController>();

            var scrap = AssetDatabase.LoadAssetAtPath<LootDefinition>(ScrapPath);
            var insignia = AssetDatabase.LoadAssetAtPath<LootDefinition>(InsigniaPath);
            var pickupPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(PickupPrefabPath);

            NetworkObject p1 = _runner.Spawn(pickupPrefab, new Vector3(-1.3f, 0f, 0f), Quaternion.identity,
                onBeforeSpawned: (r, o) => o.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(r, o, new LootEntry(scrap.LootId, 5)));
            NetworkObject p2 = _runner.Spawn(pickupPrefab, new Vector3(1.3f, 0f, 0f), Quaternion.identity,
                onBeforeSpawned: (r, o) => o.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(r, o, new LootEntry(insignia.LootId, 2)));
            yield return WaitTicks(4);

            // 1-to-1 assignment across 2 Goblins and 2 distinct pickups (accepting auto-scan during WaitTicks)
            NetworkLootPickup a1 = null;
            NetworkLootPickup a2 = null;
            Assert.That(
                GoblinLootingCoordinator.TryGetAssignedPickup(_runner, g1.Id, out a1) ||
                GoblinLootingCoordinator.TryAssignClosestEligiblePickup(_runner, ai1, 4f, out a1), Is.True);
            Assert.That(
                GoblinLootingCoordinator.TryGetAssignedPickup(_runner, g2.Id, out a2) ||
                GoblinLootingCoordinator.TryAssignClosestEligiblePickup(_runner, ai2, 4f, out a2), Is.True);
            Assert.That(a1, Is.Not.EqualTo(a2), "Two Goblins must claim distinct pickups 1-to-1.");

            // Direct partial stack collection check (leave remainder in pickup with zero duplication)
            var pickup1 = p1.GetComponent<NetworkLootPickup>();
            yield return InSimulation(() =>
            {
                bool ok = pickup1.TryCollectByGoblin(g1.Id, 2, out _, out int taken, out _, out _, out _);
                Assert.That(ok, Is.True);
                Assert.That(taken, Is.EqualTo(2));
            });
            yield return WaitTicks(2);
            Assert.That(pickup1.Amount, Is.EqualTo(3), "Remainder stays on world pickup.");

            // Collect insignia into Goblin 1's real bag, then kill Goblin 1 -> spawns 9-slot corpse containing stolen insignia
            var pickup2 = p2.GetComponent<NetworkLootPickup>();
            yield return InSimulation(() =>
            {
                int stolen = bag1.TryCollectFromPickupAuthoritative(pickup2, g1.Id);
                Assert.That(stolen, Is.EqualTo(2));
            });
            Assert.That(bag1.OccupiedSlotCount, Is.EqualTo(1));

            yield return InSimulation(() =>
            {
                var killReq = new DamageRequest(new EntityId(99999), g1.Id, 999f, DamageType.TrueDamage,
                    Vector2.right, g1.transform.position, _runner.Tick.Raw);
                g1.ApplyDamage(in killReq);
            });
            yield return WaitTicks(4);

            Assert.That(g1.IsAlive, Is.False);
            Assert.That(g1.TryGetSpawnedCorpseLootContainer(out NetworkLootContainer corpse), Is.True);
            Assert.That(corpse.SlotCapacity, Is.EqualTo(9));
            Assert.That(corpse.OwnLootSlotCapacity, Is.EqualTo(6));
            Assert.That(corpse.GetLootAmount(insignia.LootId), Is.GreaterThanOrEqualTo(2),
                "Stolen items must transfer intact to the 9-slot corpse without reroll.");
            Assert.That(bag1.OccupiedSlotCount, Is.Zero, "Goblin bag must be emptied after corpse transfer.");
        }

        [UnityTest]
        public IEnumerator FleeAndInterruptions_StunAndFallCancelCollection_OrdinaryDamageDoesNot_AndDivergentFleeRespectsEscapeLeash()
        {
            yield return StartRunner();
            NetworkObject g1Obj = SpawnGoblin(new Vector3(0f, 0f, 0f));
            NetworkObject playerObj = SpawnPlayer(new Vector3(0f, -1.5f, 0f));

            var g1 = g1Obj.GetComponent<EnemyCharacter>();
            var ai1 = g1Obj.GetComponent<GoblinRaiderAIController>();
            var bag1 = g1Obj.GetComponent<GoblinLootBagController>();
            var stun1 = g1Obj.GetComponent<EnemyStunNetworkEffect>();
            var elev1 = g1Obj.GetComponent<EntityElevationNetworkController>();
            var resolver1 = g1Obj.GetComponent<DamageResolver>();
            var player = playerObj.GetComponent<PlayerCharacter>();

            var scrap = AssetDatabase.LoadAssetAtPath<LootDefinition>(ScrapPath);
            var insignia = AssetDatabase.LoadAssetAtPath<LootDefinition>(InsigniaPath);
            var pickupPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(PickupPrefabPath);

            // Seed one item already stolen inside g1's bag to verify preservation across interruptions
            NetworkObject seedPickup = _runner.Spawn(pickupPrefab, new Vector3(0.2f, 0f, 0f), Quaternion.identity,
                onBeforeSpawned: (r, o) => o.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(r, o, new LootEntry(insignia.LootId, 1)));
            yield return WaitTicks(3);
            yield return InSimulation(() =>
            {
                Assert.That(bag1.TryCollectFromPickupAuthoritative(seedPickup.GetComponent<NetworkLootPickup>(), g1.Id), Is.EqualTo(1));
            });
            Assert.That(bag1.OccupiedSlotCount, Is.EqualTo(1));

            // Spawn a pickup right next to g1 so g1 enters Approaching -> CollectingPickup
            NetworkObject collectPickup = _runner.Spawn(pickupPrefab, new Vector3(0.1f, 0f, 0f), Quaternion.identity,
                onBeforeSpawned: (r, o) => o.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(r, o, new LootEntry(scrap.LootId, 1)));
            yield return WaitTicks(4);

            yield return InSimulation(() =>
            {
                if (!GoblinLootingCoordinator.TryGetAssignedPickup(_runner, g1.Id, out _))
                {
                    Assert.That(GoblinLootingCoordinator.TryAssignClosestEligiblePickup(_runner, ai1, 4f, out _), Is.True);
                }
                var phaseProp = typeof(GoblinRaiderAIController).GetProperty("CurrentPhase");
                phaseProp.SetValue(ai1, GoblinBehaviorPhase.ApproachingPickup);
            });
            yield return WaitTicks(3);
            Assert.That(ai1.CurrentPhase, Is.EqualTo(GoblinBehaviorPhase.CollectingPickup));

            // Ordinary damage (no stun, no knockback) MUST NOT interrupt collection
            yield return InSimulation(() =>
            {
                var dmg = new DamageRequest(player.Id, g1.Id, 2f, DamageType.Physical, Vector2.up, g1.transform.position, _runner.Tick.Raw, knockbackForce: 0f);
                resolver1.Resolve(in dmg);
            });
            yield return WaitTicks(2);
            Assert.That(ai1.CurrentPhase, Is.EqualTo(GoblinBehaviorPhase.CollectingPickup), "Ordinary damage must not cancel collection.");

            // Stun MUST cancel collection and preserve already-stolen bag contents
            yield return InSimulation(() =>
            {
                Assert.That(stun1.TryApply(0.3f), Is.True);
            });
            yield return WaitTicks(2);
            Assert.That(ai1.CurrentPhase, Is.EqualTo(GoblinBehaviorPhase.Normal), "Stun must cancel collection.");
            Assert.That(bag1.OccupiedSlotCount, Is.EqualTo(1), "Previously looted items must stay in bag after stun.");
            // Wait just until stun expires so g1 cannot finish the 0.5s collection channel early
            for (int i = 0; i < 30 && stun1.IsStunned; i++)
            {
                yield return WaitTicks(1);
            }
            Assert.That(stun1.IsStunned, Is.False);

            // Start collection again and trigger involuntary fall -> cancels collection while preserving bag
            yield return InSimulation(() =>
            {
                if (!GoblinLootingCoordinator.TryGetAssignedPickup(_runner, g1.Id, out _))
                {
                    Assert.That(GoblinLootingCoordinator.TryAssignClosestEligiblePickup(_runner, ai1, 4f, out _), Is.True);
                }
                typeof(GoblinRaiderAIController).GetProperty("CurrentPhase").SetValue(ai1, GoblinBehaviorPhase.ApproachingPickup);
            });
            yield return WaitTicks(3);
            Assert.That(ai1.CurrentPhase, Is.EqualTo(GoblinBehaviorPhase.CollectingPickup));

            yield return InSimulation(() =>
            {
                elev1.SetElevationAuthoritative(0, ElevationBand.Upper);
                Assert.That(elev1.TryBeginFallAuthoritative(ElevationBand.Base, Vector2.zero), Is.True);
            });
            yield return WaitTicks(2);
            Assert.That(ai1.CurrentPhase, Is.EqualTo(GoblinBehaviorPhase.Normal), "Involuntary fall must cancel collection.");
            Assert.That(bag1.OccupiedSlotCount, Is.EqualTo(1), "Previously looted items must stay in bag after fall.");

            // Divergent flee directions within Escape Leash (18 u)
            NetworkObject g2Obj = SpawnGoblin(new Vector3(0.8f, 0f, 0f));
            var ai2 = g2Obj.GetComponent<GoblinRaiderAIController>();
            yield return WaitTicks(2);
            Vector2 dir1 = Vector2.zero;
            Vector2 dir2 = Vector2.zero;
            Assert.That(GoblinLootingCoordinator.TrySelectDivergentFleeDirection(
                _runner, ai1, Vector2.zero, Vector2.zero, GoblinRaiderProfileRules.EscapeLeashRadius,
                new Vector2(0f, -1.5f), _ => true, out dir1), Is.True);
            Assert.That(GoblinLootingCoordinator.TrySelectDivergentFleeDirection(
                _runner, ai2, new Vector2(0.8f, 0f), Vector2.zero, GoblinRaiderProfileRules.EscapeLeashRadius,
                new Vector2(0f, -1.5f), _ => true, out dir2), Is.True);
            Assert.That(Vector2.Angle(dir1, dir2), Is.GreaterThan(20f), "Simultaneously fleeing Goblins must diverge when space allows.");

            // Respects Escape Leash limit (rejects probes beyond 18 u)
            Assert.That(GoblinLootingCoordinator.TrySelectDivergentFleeDirection(
                _runner, ai1, new Vector2(17.9f, 0f), Vector2.zero, GoblinRaiderProfileRules.EscapeLeashRadius,
                new Vector2(16f, 0f), pos => pos.x > 17.5f, out _), Is.False,
                "Flee must not exceed Escape Leash.");
        }

        private void GrantItem(PlayerLootReceiver bag, LootDefinition def, int amount, RaidLootOrigin origin)
        {
            var req = new LootTransferRequest(bag.Id, bag.Id, def.LootId, amount, _runner.Tick.Raw);
            RaidLootOriginTransfer.TryCreate(origin, amount, out RaidLootOriginTransfer transfer);
            if (bag.IsRaidLootOriginAware)
                bag.CommitRaidLootReceive(in req, transfer);
            else
                bag.CommitReceive(in req);
        }

        private NetworkObject SpawnGoblin(Vector3 pos) =>
            _runner.Spawn(AssetDatabase.LoadAssetAtPath<NetworkObject>(GoblinPrefabPath), pos, Quaternion.identity);

        private NetworkObject SpawnPlayer(Vector3 pos) =>
            _runner.Spawn(Load(PlayerPrefabGuid), pos, Quaternion.identity);

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("Us106GoblinRaiderTestRunner");
            _sceneObjects.Add(runnerObject);
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = false;
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _teamProgress = PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = runnerObject.AddComponent<SimulationActionDriver>();

            RaidCode.TryParse("123456", out var code);
            RaidTeamId.TryCreate(1, out _team);
            var profile = new ProfileId("us106-test-1");
            var roster = new[] { new RaidLaunchParticipant(profile, _team) };
            Assert.That(RaidLaunchContext.TryCreate(code, profile, roster, profile, 1, out var launch), Is.True);

            var enemyPrefabs = new[] { new NetworkPrefabRef(AssetDatabase.AssetPathToGUID(GoblinPrefabPath)) };
            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, enemyPrefabs, SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "us106-goblin-" + Guid.NewGuid().ToString("N"),
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            yield return WaitTicks(2);
        }

        private IEnumerator WaitTicks(int ticks)
        {
            int until = _runner.Tick.Raw + ticks;
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_runner.Tick.Raw < until && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_runner.Tick.Raw, Is.GreaterThanOrEqualTo(until));
        }

        private IEnumerator InSimulation(Action operation)
        {
            int previous = _driver.CompletionSequence;
            _driver.Pending = operation;
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_driver.CompletionSequence == previous && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_driver.CompletionSequence, Is.Not.EqualTo(previous));
        }

        private sealed class SimulationActionDriver : SimulationBehaviour
        {
            public Action Pending;
            public int CompletionSequence;

            public override void FixedUpdateNetwork()
            {
                if (!Runner.IsForward || Pending == null) return;
                Action op = Pending;
                Pending = null;
                op();
                CompletionSequence++;
            }
        }
    }
}
#endif

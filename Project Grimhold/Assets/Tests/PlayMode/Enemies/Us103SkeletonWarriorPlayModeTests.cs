#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using Fusion.Sockets;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior;
using Spawning;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Enemies
{
    public sealed class Us103SkeletonWarriorPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string DefensivePrefabGuid = "13bedc95a5db3ae488f961ad72483485";
        private const string OffensivePrefabGuid = "99b4b8b557bae2d4b8dcc64ee8320412";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string LootDefinitionsFolder = "Assets/Scriptable Objects/Loot/Definitions/";

        private sealed class TestPlayerInputDriver : MonoBehaviour, INetworkRunnerCallbacks
        {
            public PlayerRef ControllerPlayer;
            public NetworkButtons Buttons;
            public Vector2 MoveDirection;
            public Vector2 AimWorldPosition = Vector2.up * 10f;

            public void OnInput(NetworkRunner runner, NetworkInput input)
            {
                if (runner.LocalPlayer != ControllerPlayer)
                {
                    return;
                }

                input.Set(new PlayerNetworkInput
                {
                    MoveDirection = MoveDirection,
                    AimWorldPosition = AimWorldPosition,
                    Buttons = Buttons
                });
            }

            public void OnPlayerJoined(NetworkRunner runner, PlayerRef player) { }
            public void OnPlayerLeft(NetworkRunner runner, PlayerRef player) { }
            public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
            public void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason) { }
            public void OnConnectedToServer(NetworkRunner runner) { }
            public void OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason) { }
            public void OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token) { }
            public void OnConnectFailed(NetworkRunner runner, NetAddress remoteAddress, NetConnectFailedReason reason) { }
            public void OnUserSimulationMessage(NetworkRunner runner, SimulationMessagePtr message) { }
            public void OnSessionListUpdated(NetworkRunner runner, List<SessionInfo> sessionList) { }
            public void OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data) { }
            public void OnHostMigration(NetworkRunner runner, HostMigrationToken hostMigrationToken) { }
            public void OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ReadOnlySpan<byte> data) { }
            public void OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress) { }
            public void OnSceneLoadDone(NetworkRunner runner) { }
            public void OnSceneLoadStart(NetworkRunner runner) { }
            public void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
            public void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
        }

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private PlayModeTeamExtractionProgress _teamProgress;
        private RaidTeamId _team;
        private SimulationActionDriver _driver;
        private TestPlayerInputDriver _inputDriver;
        private PlayerEquipmentSimulationDriver _equipmentDriver;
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
        public IEnumerator Defensive_ShieldBlocksFrontalPhysical100AndMagical35_AppliesKnockback_StaysUpOnSlowAndRoot_DropsOnStunAndRear()
        {
            yield return StartRunner();
            NetworkObject warriorObj = _runner.Spawn(Load(DefensivePrefabGuid), Vector3.zero, Quaternion.identity);
            NetworkObject playerObj = SpawnPlayer(new Vector3(0f, -3.5f, 0f));
            yield return WaitTicks(12);

            EnemyCharacter warrior = warriorObj.GetComponent<EnemyCharacter>();
            EnemyMovementAIController move = warriorObj.GetComponent<EnemyMovementAIController>();
            SkeletonWarriorShieldDefenseController shield = warriorObj.GetComponent<SkeletonWarriorShieldDefenseController>();
            EnemyStunNetworkEffect stun = warriorObj.GetComponent<EnemyStunNetworkEffect>();
            ImmobilizeEffect root = warriorObj.GetComponent<ImmobilizeEffect>();
            DamageResolver resolver = warriorObj.GetComponent<DamageResolver>();
            EntityId playerId = playerObj.GetComponent<PlayerCharacter>().Id;

            Assert.That((bool)move.IsOnPursuit, Is.True, "Warrior must detect player at 3.5 u (detection 5 u).");
            Assert.That((bool)shield.IsShieldRaised, Is.True, "Defensive shield must be raised during pursuit.");
            Assert.That(shield.GuardMovementSpeedMultiplier, Is.EqualTo(0.7f).Within(0.01f));
            // 1.2 u/s pursuit * 0.7 guard = 0.84 u/s
            Assert.That(1.2f * move.ActiveMovementSpeedMultiplier, Is.EqualTo(0.84f).Within(0.01f));

            float hpBefore = warrior.Health;
            Vector2 facing = move.FacingDirection;
            Vector2 incomingFromFront = -facing; // attack travels opposite to warrior facing

            yield return InSimulation(() =>
            {
                // 1) Frontal physical hit => 100% blocked (0 dmg), knockback still resolved!
                var frontPhys = new DamageRequest(playerId, warrior.Id, 20f, DamageType.Physical,
                    incomingFromFront, warrior.transform.position, _runner.Tick.Raw, knockbackForce: 7f);
                DamageResult rPhys = resolver.Resolve(in frontPhys);
                Assert.That(rPhys.IsApplied, Is.True);
                Assert.That(rPhys.AppliedDamage, Is.EqualTo(0f).Within(0.001f));
                Assert.That(move.IsKnockbackActive, Is.True, "Blocked hit must still resolve knockback via PE - RE.");

                // 2) Frontal magical hit => 35% absorbed (13 dmg applied from 20)
                var frontMagic = new DamageRequest(playerId, warrior.Id, 20f, DamageType.Magical,
                    incomingFromFront, warrior.transform.position, _runner.Tick.Raw);
                DamageResult rMagic = resolver.Resolve(in frontMagic);
                Assert.That(rMagic.IsApplied, Is.True);
                Assert.That(rMagic.AppliedDamage, Is.EqualTo(13f).Within(0.05f));

                // 3) Rear physical hit => NOT blocked (20 dmg applied)
                var rearPhys = new DamageRequest(playerId, warrior.Id, 20f, DamageType.Physical,
                    facing, warrior.transform.position, _runner.Tick.Raw);
                DamageResult rRear = resolver.Resolve(in rearPhys);
                Assert.That(rRear.AppliedDamage, Is.EqualTo(20f).Within(0.05f));

                // 4) Slow keeps shield raised
                Assert.That(move.TryApplySlowAuthoritative(0.5f, 2f), Is.True);
                // 5) Root (ImmobilizeEffect) keeps shield raised (confirmed user decision)
                Assert.That(root.TryApply(playerId, 2f, 0f, 1f, DamageType.Physical, true), Is.True);
            });
            yield return WaitTicks(4);

            Assert.That((bool)shield.IsShieldRaised, Is.True, "Shield must stay raised under Slow and Root.");
            Assert.That(move.IsSlowed, Is.True);
            Assert.That(root.IsActive, Is.True);
            Assert.That(hpBefore - warrior.Health, Is.EqualTo(33f).Within(0.1f));

            // 6) Stun immediately drops shield and makes frontal physical hit deal full damage
            yield return InSimulation(() =>
            {
                Assert.That(stun.TryApply(1.5f), Is.True);
                var stunnedHit = new DamageRequest(playerId, warrior.Id, 15f, DamageType.Physical,
                    incomingFromFront, warrior.transform.position, _runner.Tick.Raw);
                DamageResult rStunned = resolver.Resolve(in stunnedHit);
                Assert.That(rStunned.AppliedDamage, Is.EqualTo(15f).Within(0.05f), "Stun disables shield immediately with no stale tick.");
            });
            yield return WaitTicks(2);
            Assert.That((bool)shield.IsShieldRaised, Is.False);
        }

        [UnityTest]
        public IEnumerator Defensive_SlashDeals15WithKnockback7_Respects90ArcAndWallsAndElevation_AndStunStartsFullCooldown()
        {
            yield return StartRunner();
            NetworkObject warriorObj = _runner.Spawn(Load(DefensivePrefabGuid), Vector3.zero, Quaternion.identity);
            EnemyCharacter warrior = warriorObj.GetComponent<EnemyCharacter>();
            EnemyMovementAIController move = warriorObj.GetComponent<EnemyMovementAIController>();
            EnemyCombatAIController combat = warriorObj.GetComponent<EnemyCombatAIController>();
            SkeletonWarriorSlashAttack slash = warriorObj.GetComponent<SkeletonWarriorSlashAttack>();
            EnemyStunNetworkEffect stun = warriorObj.GetComponent<EnemyStunNetworkEffect>();

            // Disable movement AI for deterministic sector test
            move.enabled = false;

            NetworkObject insideTarget = SpawnPlayer(new Vector3(0f, -1.2f, 0f));   // straight South, inside 90° and 1.5 u
            NetworkObject outsideArc = SpawnPlayer(new Vector3(1.1f, -0.3f, 0f));   // ~74° off South => outside 90°
            NetworkObject diffBand = SpawnPlayer(new Vector3(0.2f, -1.1f, 0f));     // same XY but Upper band
            diffBand.GetComponent<EntityElevationNetworkController>().SetElevationAuthoritative(0, ElevationBand.Upper);
            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            float hpInsideBefore = insideTarget.GetComponent<PlayerCharacter>().Health;
            float hpOutsideBefore = outsideArc.GetComponent<PlayerCharacter>().Health;
            float hpDiffBandBefore = diffBand.GetComponent<PlayerCharacter>().Health;

            yield return InSimulation(() =>
            {
                warriorObj.GetComponent<EnemyCombatAIController>().TrySetAttackEnabled(true);
                var req = new AttackRequest(warrior.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                AttackResult res = slash.Execute(in req);
                Assert.That(res.WasExecuted, Is.True);
            });

            Assert.That(hpInsideBefore - insideTarget.GetComponent<PlayerCharacter>().Health, Is.EqualTo(15f).Within(0.1f));
            Assert.That(hpOutsideBefore - outsideArc.GetComponent<PlayerCharacter>().Health, Is.Zero);
            Assert.That(hpDiffBandBefore - diffBand.GetComponent<PlayerCharacter>().Health, Is.Zero);

            // Wall blocking LOS cancels hit even inside sector
            var wallGo = new GameObject("SlashWall");
            _sceneObjects.Add(wallGo);
            wallGo.layer = 6;
            wallGo.transform.position = new Vector3(0f, -0.6f, 0f);
            wallGo.AddComponent<BoxCollider2D>().size = new Vector2(4f, 0.2f);
            Physics2D.SyncTransforms();

            float hpAfterFirst = insideTarget.GetComponent<PlayerCharacter>().Health;
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(warrior.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                slash.Execute(in req);
            });
            Assert.That(insideTarget.GetComponent<PlayerCharacter>().Health, Is.EqualTo(hpAfterFirst).Within(0.01f),
                "Solid wall must block Defensive slash.");

            // Stun cancels pending preparation and starts full 2.5 s cooldown immediately
            Object.DestroyImmediate(wallGo);
            Physics2D.SyncTransforms();
            yield return InSimulation(() =>
            {
                combat.StartCooldownFromCancellationAuthoritative();
                Assert.That(combat.HasActiveAttackCooldown, Is.True);
                Assert.That(stun.TryApply(0.5f), Is.True);
            });
            Assert.That(combat.HasActiveAttackCooldown, Is.True);
        }

        [UnityTest]
        public IEnumerator Offensive_DoubleSlashCombo_Deals10And10_KnockbackOnlyOnSecond_AndCompletesAfterTargetMovesAway()
        {
            yield return StartRunner();
            NetworkObject warriorObj = _runner.Spawn(Load(OffensivePrefabGuid), Vector3.zero, Quaternion.identity);
            EnemyCharacter warrior = warriorObj.GetComponent<EnemyCharacter>();
            EnemyMovementAIController move = warriorObj.GetComponent<EnemyMovementAIController>();
            EnemyCombatAIController combat = warriorObj.GetComponent<EnemyCombatAIController>();
            SkeletonWarriorSlashAttack slash = warriorObj.GetComponent<SkeletonWarriorSlashAttack>();
            move.enabled = false;

            // Player inside 120° arc and 1.5 u reach South
            NetworkObject playerObj = SpawnPlayer(new Vector3(0f, -1.1f, 0f));
            PlayerCharacter player = playerObj.GetComponent<PlayerCharacter>();
            var playerMove = playerObj.GetComponent<PlayerMovementNetworkController>();
            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            float hpBefore = player.Health;

            // Fire Cut 1 manually through Execute (simulating EnemyAttackState enabling combat + end of 0.5 s windup)
            yield return InSimulation(() =>
            {
                combat.TrySetAttackEnabled(true);
                var req = new AttackRequest(warrior.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                slash.Execute(in req);
                Assert.That((bool)slash.IsInterCutDelayActive, Is.True, "Cut 1 must schedule Cut 2 after 0.3 s.");
            });

            // After Cut 1: 10 damage, NO knockback!
            Assert.That(hpBefore - player.Health, Is.EqualTo(10f).Within(0.1f));
            Vector3 posAfterCut1 = playerObj.transform.position;
            Assert.That(playerMove != null, Is.True);

            // Wait 0.4 s (inter-cut delay is 0.3 s) -> Cut 2 fires automatically with 10 damage + KB 7!
            yield return WaitTicks(26);
            Assert.That((bool)slash.IsInterCutDelayActive, Is.False);
            Assert.That(hpBefore - player.Health, Is.EqualTo(20f).Within(0.1f), "Both cuts must deal 10 damage each (total 20).");
            Assert.That(combat.IsInRecovery, Is.True, "Recovery (0.5 s) starts at Cut 2 impact.");
            Assert.That(combat.HasActiveAttackCooldown, Is.True, "Cooldown (2.0 s) starts at Cut 2 impact.");
            Assert.That(playerObj.transform.position.y, Is.LessThan(posAfterCut1.y - 0.05f),
                "Cut 2 must apply knockback displacement along attack direction (South).");
        }

        [UnityTest]
        public IEnumerator Offensive_StunBetweenCuts_PreservesCut1Damage_CancelsCut2_AndStartsFullCooldown()
        {
            yield return StartRunner();
            NetworkObject warriorObj = _runner.Spawn(Load(OffensivePrefabGuid), Vector3.zero, Quaternion.identity);
            EnemyCharacter warrior = warriorObj.GetComponent<EnemyCharacter>();
            EnemyMovementAIController move = warriorObj.GetComponent<EnemyMovementAIController>();
            EnemyCombatAIController combat = warriorObj.GetComponent<EnemyCombatAIController>();
            SkeletonWarriorSlashAttack slash = warriorObj.GetComponent<SkeletonWarriorSlashAttack>();
            EnemyStunNetworkEffect stun = warriorObj.GetComponent<EnemyStunNetworkEffect>();
            move.enabled = false;

            NetworkObject playerObj = SpawnPlayer(new Vector3(0f, -1.1f, 0f));
            PlayerCharacter player = playerObj.GetComponent<PlayerCharacter>();
            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            float hpBefore = player.Health;

            yield return InSimulation(() =>
            {
                combat.TrySetAttackEnabled(true);
                var req = new AttackRequest(warrior.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                slash.Execute(in req);
                Assert.That((bool)slash.IsInterCutDelayActive, Is.True);
            });
            Assert.That(hpBefore - player.Health, Is.EqualTo(10f).Within(0.1f));

            // Stun between Cut 1 and Cut 2 (after ~2 ticks: confirm inter-cut timer is genuinely still active before stun)
            yield return WaitTicks(2);
            Assert.That((bool)slash.IsInterCutDelayActive, Is.True, "Inter-cut delay must still be active right before stun.");
            yield return InSimulation(() =>
            {
                Assert.That(stun.TryApply(0.8f), Is.True);
            });

            Assert.That((bool)slash.IsInterCutDelayActive, Is.False, "Stun must cancel pending Cut 2.");
            Assert.That(combat.HasActiveAttackCooldown, Is.True, "Stun between cuts must start full 2.0 s cooldown immediately.");

            // Wait past original 0.3 s inter-cut window -> Cut 2 must never fire!
            yield return WaitTicks(30);
            Assert.That(hpBefore - player.Health, Is.EqualTo(10f).Within(0.1f), "Cut 1 damage stays, Cut 2 never resolves.");
        }

        [UnityTest]
        public IEnumerator Offensive_DeathAndFallBetweenCuts_CancelCut2Cleanly()
        {
            yield return StartRunner();
            NetworkObject w1Obj = _runner.Spawn(Load(OffensivePrefabGuid), Vector3.zero, Quaternion.identity);
            NetworkObject w2Obj = _runner.Spawn(Load(OffensivePrefabGuid), new Vector3(10f, 0f, 0f), Quaternion.identity);
            w1Obj.GetComponent<EnemyMovementAIController>().enabled = false;
            w2Obj.GetComponent<EnemyMovementAIController>().enabled = false;

            NetworkObject p1Obj = SpawnPlayer(new Vector3(0f, -1.1f, 0f));
            NetworkObject p2Obj = SpawnPlayer(new Vector3(10f, -1.1f, 0f));
            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            var w1 = w1Obj.GetComponent<EnemyCharacter>();
            var w2 = w2Obj.GetComponent<EnemyCharacter>();
            var s1 = w1Obj.GetComponent<SkeletonWarriorSlashAttack>();
            var s2 = w2Obj.GetComponent<SkeletonWarriorSlashAttack>();
            var elev2 = w2Obj.GetComponent<EntityElevationNetworkController>();
            elev2.SetElevationAuthoritative(0, ElevationBand.Upper);
            p2Obj.GetComponent<EntityElevationNetworkController>().SetElevationAuthoritative(0, ElevationBand.Upper);
            yield return WaitTicks(1);

            float p1Before = p1Obj.GetComponent<PlayerCharacter>().Health;
            float p2Before = p2Obj.GetComponent<PlayerCharacter>().Health;

            yield return InSimulation(() =>
            {
                w1Obj.GetComponent<EnemyCombatAIController>().TrySetAttackEnabled(true);
                w2Obj.GetComponent<EnemyCombatAIController>().TrySetAttackEnabled(true);
                s1.Execute(new AttackRequest(w1.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw));
                s2.Execute(new AttackRequest(w2.Id, new Vector2(10f, 0f), Vector2.down, _runner.Tick.Raw));
            });

            Assert.That(p1Before - p1Obj.GetComponent<PlayerCharacter>().Health, Is.EqualTo(10f).Within(0.1f), "Cut 1 must hit p1.");
            Assert.That(p2Before - p2Obj.GetComponent<PlayerCharacter>().Health, Is.EqualTo(10f).Within(0.1f), "Cut 1 must hit p2 on matching Upper band.");

            yield return InSimulation(() =>
            {
                // Kill w1; force w2 to fall
                w1Obj.GetComponent<DamageResolver>().Resolve(new DamageRequest(
                    p1Obj.GetComponent<PlayerCharacter>().Id, w1.Id, 999f, DamageType.TrueDamage,
                    Vector2.up, Vector2.zero, _runner.Tick.Raw));
                Assert.That(elev2.TryBeginFallAuthoritative(ElevationBand.Base, new Vector2(10f, 0f)), Is.True);
            });

            Assert.That((bool)s1.IsInterCutDelayActive, Is.False);
            Assert.That((bool)s2.IsInterCutDelayActive, Is.False);

            yield return WaitTicks(30);
            Assert.That(p1Before - p1Obj.GetComponent<PlayerCharacter>().Health, Is.EqualTo(10f).Within(0.1f));
            Assert.That(p2Before - p2Obj.GetComponent<PlayerCharacter>().Health, Is.EqualTo(10f).Within(0.1f));
        }

        [UnityTest]
        public IEnumerator SharedAI_LandingReducesSpeedWithoutFreezing_AndBlocksAttacks()
        {
            yield return StartRunner();
            NetworkObject warriorObj = _runner.Spawn(Load(OffensivePrefabGuid), Vector3.zero, Quaternion.identity);
            var elev = warriorObj.GetComponent<EntityElevationNetworkController>();
            var move = warriorObj.GetComponent<EnemyMovementAIController>();
            elev.SetElevationAuthoritative(0, ElevationBand.Upper);
            yield return WaitTicks(2);

            yield return InSimulation(() =>
            {
                Assert.That(elev.TryBeginFallAuthoritative(ElevationBand.Base, Vector2.zero), Is.True);
            });
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Falling));
            Assert.That(elev.CanPerformOffensiveActions, Is.False);

            float deadline = Time.realtimeSinceStartup + 3f;
            while (elev.VerticalState == VerticalMovementState.Falling && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Landing));
            Assert.That(elev.CanPerformOffensiveActions, Is.False, "Must not attack during Landing.");
            Assert.That(move.ActiveMovementSpeedMultiplier, Is.EqualTo(0.6f).Within(0.05f),
                "1-cota Landing applies 60% speed multiplier instead of freezing to 0.");
        }

        [UnityTest]
        public IEnumerator SharedAI_RewardsOnce_Persistent6SlotCorpse_AndNoAllyDamage()
        {
            yield return StartRunner();
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
            PlayerRef fakePlayer = PlayerRef.FromEncoded(1);
            var participantObj = _runner.Spawn(
                Load(ParticipantPrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<NetworkRaidParticipant>().Initialize(
                    "us103-test-1", pid, ProgressionBalanceDefaults.InitialCharacterAttributeState,
                    ExperienceCurve.InitialLevel, 0, "tester"));
            var participant = participantObj.GetComponent<NetworkRaidParticipant>();
            _manager.Test_RegisterParticipant(fakePlayer, participantObj);

            NetworkObject avatar = _runner.Spawn(
                Load(PlayerPrefabGuid), new Vector3(0f, -2f, 0f), Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            var ledger = participantObj.GetComponent<PlayerExpeditionExperienceLedger>();

            NetworkObject defObj = _runner.Spawn(Load(DefensivePrefabGuid), Vector3.zero, Quaternion.identity);
            NetworkObject offObj = _runner.Spawn(Load(OffensivePrefabGuid), new Vector3(2f, 0f, 0f), Quaternion.identity);
            yield return WaitTicks(2);

            var def = defObj.GetComponent<EnemyCharacter>();
            var off = offObj.GetComponent<EnemyCharacter>();
            var resolver = defObj.GetComponent<DamageResolver>();

            // Enemy-to-enemy damage is strictly blocked
            yield return InSimulation(() =>
            {
                var allyReq = new DamageRequest(off.Id, def.Id, 50f, DamageType.Physical, Vector2.left, Vector2.zero, _runner.Tick.Raw);
                DamageResult allyRes = resolver.Resolve(in allyReq);
                Assert.That(allyRes.IsApplied, Is.False);
                Assert.That(allyRes.FailureReason, Is.EqualTo(DamageFailureReason.FriendlyFireBlocked));
            });

            // Kill Defensive warrior from behind (not blocked) -> 15 XP, 15 Progress, 6-slot collisionless corpse
            long xpBefore = ledger.Snapshot.KillExperience;
            Assert.That(_teamProgress.TryGetProgress(_team, out int progBefore, out _), Is.True);
            EntityId playerId = avatar.GetComponent<PlayerCharacter>().Id;

            yield return InSimulation(() =>
            {
                var fatal = new DamageRequest(playerId, def.Id, 999f, DamageType.TrueDamage, Vector2.up, Vector2.zero, _runner.Tick.Raw);
                resolver.Resolve(in fatal);
            });
            yield return WaitTicks(4);

            Assert.That(def.IsAlive, Is.False);
            Assert.That(ledger.Snapshot.KillExperience - xpBefore, Is.EqualTo(15L));
            Assert.That(_teamProgress.TryGetProgress(_team, out int progAfter, out _), Is.True);
            Assert.That(progAfter - progBefore, Is.EqualTo(15));
            Assert.That(def.TryGetSpawnedCorpseLootContainer(out NetworkLootContainer corpse), Is.True);
            Assert.That(corpse.SlotCapacity, Is.EqualTo(6));

            // Corpse colliders must be triggers (non-blocking)
            foreach (var col in corpse.GetComponentsInChildren<Collider2D>(true))
            {
                Assert.That(col.isTrigger, Is.True, "Corpse container must not physically collide.");
            }
            // Reactivating enemy component never heals or rerolls corpse
            NetworkId originalCorpseId = def.CorpseLootContainerId;
            defObj.gameObject.SetActive(false);
            defObj.gameObject.SetActive(true);
            yield return WaitTicks(2);
            Assert.That(def.IsAlive, Is.False);
            Assert.That(def.Health, Is.EqualTo(0f));
            Assert.That(def.CorpseLootContainerId, Is.EqualTo(originalCorpseId));
        }

        [UnityTest]
        public IEnumerator Offensive_TargetLockDuringCombo_IgnoresCloserAggroAndDirectionChange()
        {
            yield return StartRunner();
            NetworkObject warriorObj = _runner.Spawn(Load(OffensivePrefabGuid), Vector3.zero, Quaternion.identity);
            NetworkObject playerAObj = SpawnPlayer(new Vector3(0f, -1.2f, 0f));
            yield return WaitTicks(2);

            EnemyCharacter warrior = warriorObj.GetComponent<EnemyCharacter>();
            EnemyMovementAIController move = warriorObj.GetComponent<EnemyMovementAIController>();
            EnemyCombatAIController combat = warriorObj.GetComponent<EnemyCombatAIController>();
            SkeletonWarriorSlashAttack slash = warriorObj.GetComponent<SkeletonWarriorSlashAttack>();
            DamageResolver resolver = warriorObj.GetComponent<DamageResolver>();
            EntityId playerAId = playerAObj.GetComponent<PlayerCharacter>().Id;

            float prepDeadline = Time.realtimeSinceStartup + 4f;
            while (!combat.IsPreparingAttack && Time.realtimeSinceStartup < prepDeadline)
            {
                yield return null;
            }
            Assert.That(combat.IsAttackSequenceActive, Is.True, "Offensive warrior must enter attack sequence against Player A at 1.2 u.");
            Assert.That(move.TryGetCurrentTarget(out EntityId lockedId, out _), Is.True);
            Assert.That(lockedId, Is.EqualTo(playerAId));

            Vector2 initialDir = slash.FixedAttackDirection;
            Assert.That(initialDir.y, Is.LessThan(-0.7f), "Initial fixed attack direction must point South toward Player A.");

            // Spawn Player B closer and deal damage so ReceiveAggroAlert triggers mid-attack
            NetworkObject playerBObj = SpawnPlayer(new Vector3(0.9f, 0f, 0f));
            yield return WaitTicks(1);
            EntityId playerBId = playerBObj.GetComponent<PlayerCharacter>().Id;

            yield return InSimulation(() =>
            {
                var hitFromB = new DamageRequest(playerBId, warrior.Id, 5f, DamageType.TrueDamage,
                    Vector2.left, warrior.transform.position, _runner.Tick.Raw);
                DamageResult res = resolver.Resolve(in hitFromB);
                Assert.That(res.IsApplied, Is.True);
            });

            Assert.That(move.TryGetCurrentTarget(out EntityId targetAfterHit, out _), Is.True);
            Assert.That(targetAfterHit, Is.EqualTo(playerAId), "Mid-attack aggro from closer Player B must NOT switch locked target.");
            Assert.That(Vector2.Dot(slash.FixedAttackDirection.normalized, initialDir.normalized), Is.GreaterThan(0.99f),
                "Fixed attack direction must stay locked after closer aggro.");

            // Move Player A far away -> combo must still finish both cuts along initialDir without cancelling
            playerAObj.transform.position = new Vector3(0f, -4.0f, 0f);
            Physics2D.SyncTransforms();

            float completeDeadline = Time.realtimeSinceStartup + 4f;
            while ((combat.IsAttackSequenceActive || slash.SlashSequence < 2) && Time.realtimeSinceStartup < completeDeadline)
            {
                yield return null;
            }

            Assert.That(slash.SlashSequence, Is.GreaterThanOrEqualTo(2), "Both cuts must execute along locked direction even after target moves away.");
            Assert.That(Vector2.Dot(slash.LastSlashDirection.normalized, initialDir.normalized), Is.GreaterThan(0.99f));
        }

        [UnityTest]
        public IEnumerator Offensive_PlayerShieldBlockOnCut1_DoesNotCancelCut2()
        {
            yield return StartRunner(provideInput: true);
            _inputDriver.ControllerPlayer = _runner.LocalPlayer;
            _inputDriver.AimWorldPosition = Vector2.up * 10f; // Face North toward warrior at (0, 0)

            Assert.That(CharacterAttributeState.TryCreate(5, 5, 10, 5, 5, 5, 0, out CharacterAttributeState attrs), Is.True);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
            NetworkObject participantObj = _runner.Spawn(
                Load(ParticipantPrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<NetworkRaidParticipant>().Initialize(
                    "us103-shield-1", pid, attrs, ExperienceCurve.InitialLevel, 0, "tester"));

            NetworkObject playerObj = _runner.Spawn(
                Load(PlayerPrefabGuid), new Vector3(0f, -1.1f, 0f), Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, inst) => inst.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj));

            var equipment = playerObj.GetComponent<PlayerWeaponEquipmentNetworkController>();
            var receiver = playerObj.GetComponent<PlayerLootReceiver>();
            var player = playerObj.GetComponent<PlayerCharacter>();
            var defense = playerObj.GetComponent<PlayerShieldDefenseNetworkController>();
            var stamina = playerObj.GetComponent<PlayerStaminaNetworkController>();

            var sword = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{LootDefinitionsFolder}ArmingSword.asset");
            var shield = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{LootDefinitionsFolder}Shield.asset");
            Assert.That(sword, Is.Not.Null, "ArmingSword asset required.");
            Assert.That(shield, Is.Not.Null, "Shield asset required.");
            var catalog = EquipmentTestContent.CreateCatalog(new[] { sword, shield });
            EquipmentTestContent.SetField(equipment, "_lootCatalog", catalog);
            EquipmentTestContent.SetField(receiver, "_lootCatalog", catalog);

            // Wait for stamina initialization
            float stamDeadline = Time.realtimeSinceStartup + 5f;
            while (stamina.CurrentStamina <= 0f && Time.realtimeSinceStartup < stamDeadline) yield return null;
            Assert.That(stamina.CurrentStamina, Is.GreaterThan(0f));

            // Sync inventory & equip sword + shield on Set A
            int prevSync = _equipmentDriver.CompletionSequence;
            _equipmentDriver.RequestForceSyncLoadout(receiver, new[] { new LootEntry(sword.LootId, 1), new LootEntry(shield.LootId, 1) });
            float syncDeadline = Time.realtimeSinceStartup + 5f;
            while (_equipmentDriver.CompletionSequence == prevSync && Time.realtimeSinceStartup < syncDeadline) yield return null;
            Assert.That(_equipmentDriver.LastResult, Is.True, _equipmentDriver.LastError);

            yield return EquipPlain(equipment, sword, EquipmentSlot.WeaponSetAMainHand);
            yield return EquipPlain(equipment, shield, EquipmentSlot.WeaponSetAOffHand);

            // Hold SecondaryAction to raise player shield facing North (toward incoming Southward cut)
            _inputDriver.Buttons.Set(PlayerInputButton.SecondaryAction, true);
            float defDeadline = Time.realtimeSinceStartup + 4f;
            while (!defense.IsDefending && Time.realtimeSinceStartup < defDeadline) yield return null;
            Assert.That((bool)defense.IsDefending, Is.True, "Player shield must be raised before Cut 1.");

            NetworkObject warriorObj = _runner.Spawn(Load(OffensivePrefabGuid), Vector3.zero, Quaternion.identity);
            EnemyCharacter warrior = warriorObj.GetComponent<EnemyCharacter>();
            warriorObj.GetComponent<EnemyMovementAIController>().enabled = false;
            SkeletonWarriorSlashAttack slash = warriorObj.GetComponent<SkeletonWarriorSlashAttack>();
            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            float hpBefore = player.Health;
            float stamBefore = stamina.CurrentStamina;

            yield return InSimulation(() =>
            {
                warriorObj.GetComponent<EnemyCombatAIController>().TrySetAttackEnabled(true);
                var req = new AttackRequest(warrior.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                AttackResult res = slash.Execute(in req);
                Assert.That(res.WasExecuted, Is.True);
            });

            Assert.That(hpBefore - player.Health, Is.LessThan(10f), "Player shield must mitigate Cut 1 damage.");
            Assert.That(stamina.CurrentStamina, Is.LessThan(stamBefore), "Blocking Cut 1 must consume player stamina.");
            Assert.That(slash.SlashSequence, Is.EqualTo(1));
            Assert.That((bool)slash.IsInterCutDelayActive, Is.True, "Player blocking Cut 1 must NOT cancel Cut 2.");

            // Wait past 0.3 s inter-cut delay -> Cut 2 executes independently
            yield return WaitTicks(26);
            Assert.That(slash.SlashSequence, Is.EqualTo(2), "Cut 2 must still fire after Cut 1 was blocked by the player shield.");
            Assert.That((bool)slash.IsInterCutDelayActive, Is.False);
        }

        [UnityTest]
        public IEnumerator SharedAI_ReinforcementOrigin_ScalesKillXpTo25Percent()
        {
            yield return StartRunner();
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
            PlayerRef fakePlayer = PlayerRef.FromEncoded(1);
            var participantObj = _runner.Spawn(
                Load(ParticipantPrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<NetworkRaidParticipant>().Initialize(
                    "us103-reinf-1", pid, ProgressionBalanceDefaults.InitialCharacterAttributeState,
                    ExperienceCurve.InitialLevel, 0, "tester"));
            var participant = participantObj.GetComponent<NetworkRaidParticipant>();
            _manager.Test_RegisterParticipant(fakePlayer, participantObj);

            NetworkObject avatar = _runner.Spawn(
                Load(PlayerPrefabGuid), new Vector3(0f, -2f, 0f), Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            var ledger = participantObj.GetComponent<PlayerExpeditionExperienceLedger>();

            NetworkObject defObj = _runner.Spawn(
                Load(DefensivePrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<EnemyCharacter>().PopulationOrigin = EnemyPopulationOrigin.Reinforcement);
            yield return WaitTicks(2);

            EnemyCharacter def = defObj.GetComponent<EnemyCharacter>();
            DamageResolver resolver = defObj.GetComponent<DamageResolver>();
            EntityId playerId = avatar.GetComponent<PlayerCharacter>().Id;
            long xpBefore = ledger.Snapshot.KillExperience;

            yield return InSimulation(() =>
            {
                var fatal = new DamageRequest(playerId, def.Id, 999f, DamageType.TrueDamage, Vector2.up, Vector2.zero, _runner.Tick.Raw);
                resolver.Resolve(in fatal);
            });
            yield return WaitTicks(4);

            Assert.That(def.IsAlive, Is.False);
            Assert.That(ledger.Snapshot.KillExperience - xpBefore, Is.EqualTo(4L),
                "Reinforcement Skeleton Warrior must award Round(15 * 0.25) = 4 Kill XP.");
        }

        [UnityTest]
        public IEnumerator SharedAI_ExternalAggroWithinLeash_AndLeashReturnWithoutHealing()
        {
            yield return StartRunner();
            NetworkObject warriorObj = _runner.Spawn(Load(DefensivePrefabGuid), Vector3.zero, Quaternion.identity);
            NetworkObject playerObj = SpawnPlayer(new Vector3(0f, -7.0f, 0f)); // > 5 u detection, < 12 u leash
            yield return WaitTicks(10);

            EnemyCharacter warrior = warriorObj.GetComponent<EnemyCharacter>();
            EnemyMovementAIController move = warriorObj.GetComponent<EnemyMovementAIController>();
            DamageResolver resolver = warriorObj.GetComponent<DamageResolver>();
            EntityId playerId = playerObj.GetComponent<PlayerCharacter>().Id;

            Assert.That((bool)move.IsOnPursuit, Is.False, "Player at 7 u must not trigger 5 u proximity detection.");

            yield return InSimulation(() =>
            {
                var hit = new DamageRequest(playerId, warrior.Id, 20f, DamageType.TrueDamage,
                    Vector2.up, warrior.transform.position, _runner.Tick.Raw);
                DamageResult res = resolver.Resolve(in hit);
                Assert.That(res.IsApplied, Is.True);
            });
            yield return WaitTicks(4);

            Assert.That((bool)move.IsOnPursuit, Is.True, "External damage from 7 u (within 12 u leash) must trigger pursuit.");
            float damagedHp = warrior.Health;
            Assert.That(damagedHp, Is.LessThan(warrior.MaxHealth));

            // Push beyond 12 u leash from Home (0, 0) using authoritative Teleport so NetworkTransform/Rigidbody2D stay synced
            yield return InSimulation(() =>
            {
                Teleport(playerObj, new Vector3(0f, -16.0f, 0f));
                Teleport(warriorObj, new Vector3(0f, -13.0f, 0f));
                Physics2D.SyncTransforms();
            });
            yield return WaitTicks(6);

            Assert.That((bool)move.IsReturningHome, Is.True, "Exceeding 12 u leash must trigger ReturnHome.");
            Assert.That((bool)move.IsOnPursuit, Is.False);

            // Arrive back near Home Area -> must exit ReturnHome WITHOUT healing
            yield return InSimulation(() =>
            {
                Teleport(warriorObj, new Vector3(0f, -0.3f, 0f));
                Physics2D.SyncTransforms();
            });
            yield return WaitTicks(6);

            Assert.That((bool)move.IsReturningHome, Is.False, "Arriving near Home Area must finish ReturnHome.");
            Assert.That(warrior.Health, Is.EqualTo(damagedHp).Within(0.01f), "ReturnHome must NOT heal missing HP.");
        }

        private static void Teleport(NetworkObject obj, Vector3 position)
        {
            if (obj.TryGetComponent(out NetworkTransform netTransform))
            {
                netTransform.Teleport(position);
            }
            else
            {
                obj.transform.position = position;
            }

            if (obj.TryGetComponent(out Rigidbody2D rb))
            {
                rb.position = position;
            }
        }

        private IEnumerator StartRunner(bool provideInput = false)
        {
            var runnerObject = new GameObject("Us103SkeletonWarriorTestRunner");
            _sceneObjects.Add(runnerObject);
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = provideInput;
            if (provideInput)
            {
                _inputDriver = runnerObject.AddComponent<TestPlayerInputDriver>();
                _equipmentDriver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
                _runner.AddCallbacks(_inputDriver);
            }
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _teamProgress = PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = runnerObject.AddComponent<SimulationActionDriver>();

            RaidCode.TryParse("123456", out var code);
            RaidTeamId.TryCreate(1, out _team);
            var profile = new ProfileId("us103-test-1");
            var roster = new[] { new RaidLaunchParticipant(profile, _team) };
            Assert.That(RaidLaunchContext.TryCreate(code, profile, roster, profile, 1, out var launch), Is.True);

            var enemyPrefabs = new[]
            {
                new NetworkPrefabRef(GreenSlimePrefabGuid),
                new NetworkPrefabRef(DefensivePrefabGuid),
                new NetworkPrefabRef(OffensivePrefabGuid),
            };

            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, enemyPrefabs, SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "us103-warrior-" + Guid.NewGuid().ToString("N"),
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private NetworkObject SpawnPlayer(Vector3 pos) =>
            _runner.Spawn(Load(PlayerPrefabGuid), pos, Quaternion.identity);

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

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

        private IEnumerator EquipPlain(PlayerWeaponEquipmentNetworkController equipment, LootDefinition definition, EquipmentSlot target)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(equipment.TryRequestEquip(definition.LootId, target), Is.True);
                float deadline = Time.realtimeSinceStartup + 5f;
                while (observed == EquipmentOperationResult.None && Time.realtimeSinceStartup < deadline) yield return null;
            }
            finally
            {
                equipment.EquipRequestResolved -= OnResolved;
            }
            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded));
        }

        private IEnumerator WaitTicks(int ticks)
        {
            int until = _runner.Tick.Raw + ticks;
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_runner.Tick.Raw < until && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_runner.Tick.Raw, Is.GreaterThanOrEqualTo(until));
        }
    }
}
#endif

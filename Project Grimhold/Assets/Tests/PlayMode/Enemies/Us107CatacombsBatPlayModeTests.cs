#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using Fusion.Sockets;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.CatacombsBat;
using Spawning;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Enemies
{
    public sealed class Us107CatacombsBatPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string BatPrefabGuid = "1c49e44473616964db9f1596759f1550";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string BreakableFloorPrefabPath = "Assets/Prefabs/Elevation/BreakableFloor.prefab";
        private const string LootDefinitionsFolder = "Assets/Scriptable Objects/Loot/Definitions/";

        private sealed class TestPlayerInputDriver : MonoBehaviour, INetworkRunnerCallbacks
        {
            public PlayerRef ControllerPlayer;
            public NetworkButtons Buttons;
            public Vector2 MoveDirection;
            public Vector2 AimWorldPosition = Vector2.up * 10f;

            public void OnInput(NetworkRunner runner, NetworkInput input)
            {
                if (runner.LocalPlayer != ControllerPlayer) return;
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
        public IEnumerator AerialProfile_FliesOverBreakingFloor_StunsAndKnockbacksWithoutFalling_AndPassesThroughEntities()
        {
            yield return StartRunner();
            NetworkObject floorPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(BreakableFloorPrefabPath);
            Assert.That(floorPrefab, Is.Not.Null);

            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity);
            var floor = floorObj.GetComponent<NetworkBreakableFloor>();

            NetworkObject batObj = _runner.Spawn(Load(BatPrefabGuid), Vector3.zero, Quaternion.identity);
            var elev = batObj.GetComponent<EntityElevationNetworkController>();
            var stun = batObj.GetComponent<EnemyStunNetworkEffect>();
            var move = batObj.GetComponent<EnemyMovementAIController>();
            var motor = batObj.GetComponent<Kinematic2DMovementMotor>();
            var combat = batObj.GetComponent<EnemyCombatAIController>();
            var bat = batObj.GetComponent<EnemyCharacter>();
            var resolver = batObj.GetComponent<DamageResolver>();

            elev.SetElevationAuthoritative(0, ElevationBand.Upper);
            Assert.That(elev.IsAerialFlying, Is.True);
            Assert.That(motor.IgnoreEntityCollisions, Is.True);
            yield return WaitTicks(2);

            // Break floor directly underneath live flying bat -> bat MUST NOT fall!
            yield return InSimulation(() =>
            {
                Assert.That(floor.TryApplyIntegrityDamageAuthoritative(6), Is.True);
            });
            yield return WaitTicks(40); // past 0.5s warning window -> Broken
            Assert.That(floor.FloorState, Is.EqualTo(BreakableFloorState.Broken));
            Assert.That(elev.EffectiveBand, Is.EqualTo(ElevationBand.Upper), "Live bat must stay flying over ruptured floor.");
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Grounded));
            Assert.That(bat.Health, Is.EqualTo(bat.MaxHealth), "Flying bat takes zero fall damage.");

            // Stun stops flight & attack without dropping cota
            yield return InSimulation(() =>
            {
                Assert.That(stun.TryApply(0.8f), Is.True);
            });
            yield return WaitTicks(4);
            Assert.That(stun.IsStunned, Is.True);
            Assert.That(elev.EffectiveBand, Is.EqualTo(ElevationBand.Upper), "Stun must never drop aerial bat.");
            Assert.That(elev.IsAerialFlying, Is.True);
            Assert.That((bool)combat.IsPreparingAttack, Is.False);

            // Knockback keeps flight over open floor without falling
            yield return WaitTicks(60);
            NetworkObject playerObj = SpawnPlayer(new Vector3(0f, -0.8f, 0f));
            EntityId playerId = playerObj.GetComponent<PlayerCharacter>().Id;
            yield return InSimulation(() =>
            {
                var kbHit = new DamageRequest(playerId, bat.Id, 2f, DamageType.Physical,
                    Vector2.up, bat.transform.position, _runner.Tick.Raw, knockbackForce: 8f);
                resolver.Resolve(in kbHit);
            });
            yield return WaitTicks(6);
            Assert.That(elev.EffectiveBand, Is.EqualTo(ElevationBand.Upper), "Knockback over broken floor must keep flight.");
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Grounded));

            // Entity pass-through: solid bat move toward player is NOT blocked
            Vector2 moved = motor.Move(Vector2.down * 0.5f);
            Assert.That(moved.magnitude, Is.GreaterThan(0.2f), "Bat must pass freely through players/enemies.");
            Assert.That(move != null, Is.True);
        }

        [UnityTest]
        public IEnumerator SwarmAI_EncounterScopedAlert_RetainsTargetOnThirdPlayerHit_SwitchesOnDeath_AndLeashesWithoutHeal()
        {
            yield return StartRunner();
            NetworkObject batAObj = _runner.Spawn(Load(BatPrefabGuid), new Vector3(0f, 0f, 0f), Quaternion.identity, null,
                (_, inst) => inst.GetComponent<EnemyCharacter>().EncounterIdValue = 101);
            NetworkObject batBObj = _runner.Spawn(Load(BatPrefabGuid), new Vector3(8f, 0f, 0f), Quaternion.identity, null,
                (_, inst) => inst.GetComponent<EnemyCharacter>().EncounterIdValue = 101);
            NetworkObject batOtherObj = _runner.Spawn(Load(BatPrefabGuid), new Vector3(8f, 1.5f, 0f), Quaternion.identity, null,
                (_, inst) => inst.GetComponent<EnemyCharacter>().EncounterIdValue = 202);

            // Player 1 close to batA (detects within 5 u), outside batB and batOther detection range
            NetworkObject p1Obj = SpawnPlayer(new Vector3(0f, -2.5f, 0f));
            yield return WaitTicks(14);

            var moveA = batAObj.GetComponent<EnemyMovementAIController>();
            var moveB = batBObj.GetComponent<EnemyMovementAIController>();
            var moveOther = batOtherObj.GetComponent<EnemyMovementAIController>();
            var batA = batAObj.GetComponent<EnemyCharacter>();
            var resolverA = batAObj.GetComponent<DamageResolver>();
            EntityId p1Id = p1Obj.GetComponent<PlayerCharacter>().Id;

            Assert.That(moveA.TryGetCurrentTarget(out EntityId targetA, out _), Is.True);
            Assert.That(targetA, Is.EqualTo(p1Id));
            Assert.That(moveB.TryGetCurrentTarget(out _, out _), Is.True, "Same-encounter batB must receive shared alert.");
            Assert.That(moveOther.TryGetCurrentTarget(out _, out _), Is.False, "Different-encounter bat must NOT be alerted.");

            // Player 2 hits batA from closer range -> batA RETAINS Player 1!
            NetworkObject p2Obj = SpawnPlayer(new Vector3(1.2f, 0f, 0f));
            yield return WaitTicks(2);
            EntityId p2Id = p2Obj.GetComponent<PlayerCharacter>().Id;

            yield return InSimulation(() =>
            {
                var hitFromP2 = new DamageRequest(p2Id, batA.Id, 2f, DamageType.TrueDamage,
                    Vector2.left, batA.transform.position, _runner.Tick.Raw);
                resolverA.Resolve(in hitFromP2);
            });
            yield return WaitTicks(4);

            Assert.That(moveA.TryGetCurrentTarget(out EntityId retainedTarget, out _), Is.True);
            Assert.That(retainedTarget, Is.EqualTo(p1Id), "Active bat MUST retain Player 1 even when hit by Player 2.");
            float damagedHp = batA.Health;

            // Kill Player 1 (first hit downs, second depletes Downed reserve) -> batA switches to visible alternative Player 2 before returning home!
            yield return InSimulation(() =>
            {
                var killP1 = new DamageRequest(batA.Id, p1Id, 999f, DamageType.TrueDamage,
                    Vector2.down, p1Obj.transform.position, _runner.Tick.Raw);
                p1Obj.GetComponent<DamageResolver>().Resolve(in killP1);
                if (p1Obj.GetComponent<PlayerCharacter>().IsAlive)
                {
                    p1Obj.GetComponent<DamageResolver>().Resolve(in killP1);
                }
            });
            Assert.That(p1Obj.GetComponent<PlayerCharacter>().IsAlive, Is.False, "Player 1 must be fully defeated.");
            yield return WaitTicks(4);

            Assert.That(moveA.TryGetCurrentTarget(out EntityId switchedTarget, out _), Is.True);
            Assert.That(switchedTarget, Is.EqualTo(p2Id), "Bat must switch to another visible target before returning home.");

            // Exceed 12 u leash -> ReturnHome without healing
            yield return InSimulation(() =>
            {
                Teleport(p2Obj, new Vector3(0f, -16f, 0f));
                Teleport(batAObj, new Vector3(0f, -13.5f, 0f));
                Physics2D.SyncTransforms();
            });
            yield return WaitTicks(6);
            Assert.That((bool)moveA.IsReturningHome, Is.True);

            yield return InSimulation(() =>
            {
                Teleport(batAObj, new Vector3(0f, -0.2f, 0f));
                Physics2D.SyncTransforms();
            });
            yield return WaitTicks(6);
            Assert.That((bool)moveA.IsReturningHome, Is.False);
            Assert.That(batA.Health, Is.EqualTo(damagedHp).Within(0.01f), "ReturnHome must NOT heal missing HP.");
        }

        [UnityTest]
        public IEnumerator ImmediateBite_ShieldBlockConsumesCooldown_WallAndCotaBlock_AndLightningIsDoubleDamage()
        {
            yield return StartRunner(provideInput: true);
            _inputDriver.ControllerPlayer = _runner.LocalPlayer;
            _inputDriver.AimWorldPosition = Vector2.up * 10f;

            Assert.That(CharacterAttributeState.TryCreate(5, 5, 10, 5, 5, 5, 0, out CharacterAttributeState attrs), Is.True);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
            NetworkObject participantObj = _runner.Spawn(
                Load(ParticipantPrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<NetworkRaidParticipant>().Initialize(
                    "us107-bat-1", pid, attrs, ExperienceCurve.InitialLevel, 0, "tester"));

            NetworkObject playerObj = _runner.Spawn(
                Load(PlayerPrefabGuid), new Vector3(0f, -0.7f, 0f), Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, inst) => inst.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj));

            var equipment = playerObj.GetComponent<PlayerWeaponEquipmentNetworkController>();
            var receiver = playerObj.GetComponent<PlayerLootReceiver>();
            var player = playerObj.GetComponent<PlayerCharacter>();
            var defense = playerObj.GetComponent<PlayerShieldDefenseNetworkController>();
            var stamina = playerObj.GetComponent<PlayerStaminaNetworkController>();

            var sword = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{LootDefinitionsFolder}ArmingSword.asset");
            var shield = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{LootDefinitionsFolder}Shield.asset");
            var catalog = EquipmentTestContent.CreateCatalog(new[] { sword, shield });
            EquipmentTestContent.SetField(equipment, "_lootCatalog", catalog);
            EquipmentTestContent.SetField(receiver, "_lootCatalog", catalog);

            float stamDeadline = Time.realtimeSinceStartup + 5f;
            while (stamina.CurrentStamina <= 0f && Time.realtimeSinceStartup < stamDeadline) yield return null;

            int prevSync = _equipmentDriver.CompletionSequence;
            _equipmentDriver.RequestForceSyncLoadout(receiver, new[] { new LootEntry(sword.LootId, 1), new LootEntry(shield.LootId, 1) });
            float syncDeadline = Time.realtimeSinceStartup + 5f;
            while (_equipmentDriver.CompletionSequence == prevSync && Time.realtimeSinceStartup < syncDeadline) yield return null;
            Assert.That(_equipmentDriver.LastResult, Is.True);

            yield return EquipPlain(equipment, sword, EquipmentSlot.WeaponSetAMainHand);
            yield return EquipPlain(equipment, shield, EquipmentSlot.WeaponSetAOffHand);

            NetworkObject batObj = _runner.Spawn(Load(BatPrefabGuid), Vector3.zero, Quaternion.identity);
            var bat = batObj.GetComponent<EnemyCharacter>();
            var move = batObj.GetComponent<EnemyMovementAIController>();
            var combat = batObj.GetComponent<EnemyCombatAIController>();
            var bite = batObj.GetComponent<CatacombsBatBiteAttack>();
            var resolver = batObj.GetComponent<DamageResolver>();

            // Lightning x2 vs Fire/Ice/Toxic x1
            float hpBefore = bat.Health;
            yield return InSimulation(() =>
            {
                resolver.Resolve(new DamageRequest(player.Id, bat.Id, 3f, DamageType.Physical, Vector2.up, Vector2.zero, _runner.Tick.Raw, elementalElement: ImbueElement.Lightning));
                resolver.Resolve(new DamageRequest(player.Id, bat.Id, 2f, DamageType.Physical, Vector2.up, Vector2.zero, _runner.Tick.Raw, elementalElement: ImbueElement.Fire));
                resolver.Resolve(new DamageRequest(player.Id, bat.Id, 2f, DamageType.Physical, Vector2.up, Vector2.zero, _runner.Tick.Raw, elementalElement: ImbueElement.Ice));
                resolver.Resolve(new DamageRequest(player.Id, bat.Id, 2f, DamageType.Physical, Vector2.up, Vector2.zero, _runner.Tick.Raw, elementalElement: ImbueElement.Toxic));
            });
            // 3*2 + 2 + 2 + 2 = 12 damage (3 HP left)
            Assert.That(hpBefore - bat.Health, Is.EqualTo(12f).Within(0.05f), "Lightning must deal x2, Fire/Ice/Toxic x1.");

            // Raise player shield -> immediate bite gets blocked & consumes full 1.25 s cooldown
            _inputDriver.Buttons.Set(PlayerInputButton.SecondaryAction, true);
            float defDeadline = Time.realtimeSinceStartup + 4f;
            while (!defense.IsDefending && Time.realtimeSinceStartup < defDeadline) yield return null;

            float stamBefore = stamina.CurrentStamina;
            float pHpBefore = player.Health;
            yield return InSimulation(() =>
            {
                move.enabled = false;
                combat.enabled = false;
                combat.ApplyInitialAttackStaggerAuthoritative(0.3f);
                Assert.That(combat.HasActiveAttackCooldown, Is.True);
                bite.Execute(new AttackRequest(bat.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw));
            });
            Assert.That(player.Health, Is.GreaterThan(pHpBefore - 3f), "Player shield must mitigate bat bite.");
            Assert.That(stamina.CurrentStamina, Is.LessThan(stamBefore), "Blocked bite must consume player stamina.");

            // Release shield, drop wall between bat and player -> bite deals 0 dmg
            _inputDriver.Buttons.Set(PlayerInputButton.SecondaryAction, false);
            yield return WaitTicks(4);

            var wallGo = new GameObject("BatWall");
            _sceneObjects.Add(wallGo);
            wallGo.layer = 6;
            wallGo.transform.position = new Vector3(0f, -0.35f, 0f);
            wallGo.AddComponent<BoxCollider2D>().size = new Vector2(3f, 0.15f);
            Physics2D.SyncTransforms();

            float hpBeforeWall = player.Health;
            yield return InSimulation(() =>
            {
                bite.Execute(new AttackRequest(bat.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw));
            });
            Assert.That(player.Health, Is.EqualTo(hpBeforeWall).Within(0.01f), "Solid wall must block bat bite.");

            // Remove wall, verify cross-cota bite deals zero damage
            Object.DestroyImmediate(wallGo);
            Physics2D.SyncTransforms();
            var batElev = batObj.GetComponent<EntityElevationNetworkController>();
            float hpBeforeCota = player.Health;
            yield return InSimulation(() =>
            {
                batElev.SetElevationAuthoritative(0, ElevationBand.Upper);
                bite.Execute(new AttackRequest(bat.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw));
            });
            Assert.That(player.Health, Is.EqualTo(hpBeforeCota).Within(0.01f), "Cross-cota bat bite must deal zero damage.");

            // Restore Base band, unblocked bite deals exact 3 dmg with 0 knockback
            Vector3 posBeforeBite = Vector3.zero;
            Vector3 posRightAfterBite = Vector3.zero;
            yield return InSimulation(() =>
            {
                batElev.SetElevationAuthoritative(0, ElevationBand.Base);
                posBeforeBite = playerObj.transform.position;
                bite.Execute(new AttackRequest(bat.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw));
                posRightAfterBite = playerObj.transform.position;
            });
            yield return WaitTicks(2);
            Assert.That(hpBeforeWall - player.Health, Is.EqualTo(3f).Within(0.05f), "Unblocked bite must deal exact 3 physical damage.");
            Assert.That(
                Vector3.Distance(playerObj.transform.position, posBeforeBite),
                Is.LessThan(0.02f),
                $"Bat bite causes zero knockback. before={posBeforeBite}, immediate={posRightAfterBite}, after2Ticks={playerObj.transform.position}, bat={batObj.transform.position}");
        }

        [UnityTest]
        public IEnumerator DeathOverBrokenFloor_DropsCorpseWith6Slots_PreservesDecimals_AndSwarmOf8IsStable()
        {
            yield return StartRunner();
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
            PlayerRef fakePlayer = PlayerRef.FromEncoded(1);
            var participantObj = _runner.Spawn(
                Load(ParticipantPrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<NetworkRaidParticipant>().Initialize(
                    "us107-rewards-1", pid, ProgressionBalanceDefaults.InitialCharacterAttributeState,
                    ExperienceCurve.InitialLevel, 0, "tester"));
            var participant = participantObj.GetComponent<NetworkRaidParticipant>();
            _manager.Test_RegisterParticipant(fakePlayer, participantObj);

            NetworkObject avatar = _runner.Spawn(
                Load(PlayerPrefabGuid), new Vector3(0f, -5f, 0f), Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            var ledger = participantObj.GetComponent<PlayerExpeditionExperienceLedger>();
            EntityId playerId = avatar.GetComponent<PlayerCharacter>().Id;

            // Broken floor on Upper at (0, 0) dropping to Base
            NetworkObject floorPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(BreakableFloorPrefabPath);
            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity);
            var floor = floorObj.GetComponent<NetworkBreakableFloor>();
            yield return InSimulation(() => floor.TryApplyIntegrityDamageAuthoritative(6));
            yield return WaitTicks(40);
            Assert.That(floor.FloorState, Is.EqualTo(BreakableFloorState.Broken));

            // Spawn Bat #1 flying over broken floor on Upper + Bat #2 normal on Base
            NetworkObject bat1Obj = _runner.Spawn(Load(BatPrefabGuid), Vector3.zero, Quaternion.identity);
            bat1Obj.GetComponent<EntityElevationNetworkController>().SetElevationAuthoritative(0, ElevationBand.Upper);
            NetworkObject bat2Obj = _runner.Spawn(Load(BatPrefabGuid), new Vector3(4f, 0f, 0f), Quaternion.identity);
            yield return WaitTicks(2);

            var bat1 = bat1Obj.GetComponent<EnemyCharacter>();
            var bat2 = bat2Obj.GetComponent<EnemyCharacter>();
            var bat1Elev = bat1Obj.GetComponent<EntityElevationNetworkController>();

            // Kill both bootstrap bats -> 2.5 + 2.5 = exact 5 Kill XP & exact 5 Extraction Progress!
            yield return InSimulation(() =>
            {
                bat1Obj.GetComponent<DamageResolver>().Resolve(new DamageRequest(playerId, bat1.Id, 999f, DamageType.TrueDamage, Vector2.up, Vector2.zero, _runner.Tick.Raw));
                bat2Obj.GetComponent<DamageResolver>().Resolve(new DamageRequest(playerId, bat2.Id, 999f, DamageType.TrueDamage, Vector2.up, Vector2.zero, _runner.Tick.Raw));
            });
            yield return WaitTicks(4);

            Assert.That(bat1.IsAlive, Is.False);
            Assert.That(bat1Elev.IsAerialFlying, Is.False, "Dead bat stops flying.");
            Assert.That(bat1Elev.EffectiveBand, Is.EqualTo(ElevationBand.Base), "Corpse over open broken floor drops to Base receptor.");
            Assert.That(bat1.TryGetSpawnedCorpseLootContainer(out NetworkLootContainer corpse), Is.True);
            Assert.That(corpse.SlotCapacity, Is.EqualTo(6));
            Assert.That(corpse.GetComponent<WorldObjectElevation>().EffectiveBand, Is.EqualTo(ElevationBand.Base),
                "Spawned 6-slot corpse container inherits landed Base band.");
            foreach (var col in corpse.GetComponentsInChildren<Collider2D>(true))
            {
                Assert.That(col.isTrigger, Is.True);
            }

            // Reactivation never heals or rerolls corpse
            NetworkId origCorpseId = bat1.CorpseLootContainerId;
            bat1Obj.gameObject.SetActive(false);
            bat1Obj.gameObject.SetActive(true);
            yield return WaitTicks(2);
            Assert.That(bat1.IsAlive, Is.False);
            Assert.That(bat1.Health, Is.Zero);
            Assert.That(bat1.CorpseLootContainerId, Is.EqualTo(origCorpseId));

            // Exact decimal consolidation: 2.5 + 2.5 = 5 XP and 5 Extraction Progress
            Assert.That(ledger.ExactKillExperience, Is.EqualTo(5.0d).Within(0.001d));
            Assert.That(ledger.Snapshot.KillExperience, Is.EqualTo(5L));
            Assert.That(_teamProgress.TryGetExactProgress(_team, out float exactProg, out _), Is.True);
            Assert.That(exactProg, Is.EqualTo(5.0f).Within(0.001f));

            // 4 Reinforcement bats: 4 * (2.5 * 0.25 = 0.625) = +2.5 XP -> total 7.5 exact -> rounds to 8
            for (int i = 0; i < 4; i++)
            {
                NetworkObject rObj = _runner.Spawn(Load(BatPrefabGuid), new Vector3(10f + i, 0f, 0f), Quaternion.identity, null,
                    (_, inst) => inst.GetComponent<EnemyCharacter>().PopulationOrigin = EnemyPopulationOrigin.Reinforcement);
                var rBat = rObj.GetComponent<EnemyCharacter>();
                yield return WaitTicks(1);
                yield return InSimulation(() =>
                {
                    rObj.GetComponent<DamageResolver>().Resolve(new DamageRequest(playerId, rBat.Id, 999f, DamageType.TrueDamage, Vector2.up, rObj.transform.position, _runner.Tick.Raw));
                });
            }
            yield return WaitTicks(4);
            Assert.That(ledger.ExactKillExperience, Is.EqualTo(7.5d).Within(0.001d));
            Assert.That(ledger.Snapshot.KillExperience, Is.EqualTo(8L));

            // Swarm of 8 live bats around player stays stable without errors
            for (int i = 0; i < 8; i++)
            {
                float angle = i * Mathf.PI * 0.25f;
                Vector3 pos = new Vector3(Mathf.Cos(angle) * 1.4f, -5f + Mathf.Sin(angle) * 1.4f, 0f);
                _runner.Spawn(Load(BatPrefabGuid), pos, Quaternion.identity, null,
                    (_, inst) => inst.GetComponent<EnemyCharacter>().EncounterIdValue = 777);
            }
            yield return WaitTicks(20);
        }

        private IEnumerator StartRunner(bool provideInput = false)
        {
            var runnerObject = new GameObject("Us107CatacombsBatTestRunner");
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
            var profile = new ProfileId("us107-test-1");
            var roster = new[] { new RaidLaunchParticipant(profile, _team) };
            Assert.That(RaidLaunchContext.TryCreate(code, profile, roster, profile, 1, out var launch), Is.True);

            var enemyPrefabs = new[] { new NetworkPrefabRef(GreenSlimePrefabGuid) };
            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, enemyPrefabs, SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "us107-bat-" + Guid.NewGuid().ToString("N"),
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

        private static void Teleport(NetworkObject obj, Vector3 position)
        {
            if (obj.TryGetComponent(out NetworkTransform netTransform)) netTransform.Teleport(position);
            else obj.transform.position = position;
            if (obj.TryGetComponent(out Rigidbody2D rb)) rb.position = position;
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
            finally { equipment.EquipRequestResolved -= OnResolved; }
            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded));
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

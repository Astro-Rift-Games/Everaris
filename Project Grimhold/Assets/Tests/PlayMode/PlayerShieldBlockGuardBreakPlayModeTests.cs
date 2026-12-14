#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using Fusion.Sockets;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Combat
{
    /// <summary>
    /// Authoritative Host + Fusion simulation tests for US-96 (Docs 17 §7.4, 18 §4.4, 09 §11.1, 19 §7.1, 25 §8):
    /// - Directional physical & magical absorption, Stamina cost with Guardián gem, Shield -> Armor order
    /// - Exact Stamina == cost maintains block and regenerates after delay using shield regen multiplier
    /// - Insufficient Stamina triggers Guard Break (Stamina = 0, block interrupted, full damage through armor, configurable Stun)
    /// - Friendly Fire OFF vs ON behavior (including min 1 HP clamp)
    /// - Action & Sprint restrictions while blocking, plus Knockback independence
    /// </summary>
    public sealed class PlayerShieldBlockGuardBreakPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string Definitions = "Assets/Scriptable Objects/Loot/Definitions/";

        private sealed class MultiPlayerInputDriver : MonoBehaviour, INetworkRunnerCallbacks
        {
            public PlayerRef ControllerPlayer;
            public NetworkButtons Buttons;
            public Vector2 MoveDirection;
            public Vector2 AimWorldPosition = Vector2.left * 10f;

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
            public void OnDisconnectedFromServer(NetworkRunner runner, Fusion.Sockets.NetDisconnectReason reason) { }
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
        private PlayerEquipmentSimulationDriver _driver;
        private ExtractionProgressSimulationDriver _slotActionDriver;
        private MultiPlayerInputDriver _inputDriver;

        private PlayerWeaponEquipmentNetworkController _equipment;
        private PlayerLootReceiver _receiver;
        private PlayerCombatNetworkController _combat;
        private PlayerCharacter _character;
        private PlayerShieldDefenseNetworkController _defense;
        private PlayerStaminaNetworkController _stamina;
        private PlayerMovementNetworkController _movement;
        private PlayerStunNetworkEffect _stun;
        private PlayerAbilityRuntimeNetworkController _abilityRuntime;
        private PlayerConsumableNetworkController _consumable;
        private PlayerInteractionNetworkController _interaction;

        private LootDefinition _sword;
        private LootDefinition _twoHanded;
        private LootDefinition _shield;
        private LootDefinition _helmet;
        private LootDefinition _guardianPerfect;
        private LootDefinition _potion;
        private LootDefinitionCatalog _catalog;
        private DamageResult _lastDamageResult;
        private bool _previousIgnoreFailingMessages;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            LogAssert.ignoreFailingMessages = _previousIgnoreFailingMessages;
        }

        [SetUp]
        public void SetUp()
        {
            LogAssert.ignoreFailingMessages = true;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = true;
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted)
                {
                    yield return null;
                }
            }
            if (_runner != null)
            {
                Object.DestroyImmediate(_runner.gameObject);
            }
            EquipmentTestContent.Cleanup();
            yield return new WaitForSecondsRealtime(0.15f);
        }

        [UnityTest]
        public IEnumerator PhysicalAndMagicalBlock_OutsideArc_AndExactStaminaRegenFollowDocRules()
        {
            yield return StartRaidPlayer();
            yield return EquipOneHandedAndShield();

            // Aim facing left (-X), raise Off Hand shield
            HoldButton(PlayerInputButton.SecondaryAction, true);
            yield return WaitUntil(() => _defense.IsDefending && _movement.FacingDirection.x < -0.99f,
                "Shield did not raise toward attacker.");

            // 1. Out of arc (attacker strikes from behind: +X -> dot = -1 < cos(60))
            float staminaBefore = _stamina.CurrentStamina;
            yield return ApplyDamageInSimulation(40f, DamageType.Physical, Vector2.left);
            Assert.That(_lastDamageResult.AppliedDamage, Is.EqualTo(40f).Within(0.01f), "Rear hit outside arc must not absorb.");
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(staminaBefore).Within(0.001f), "Rear hit must not spend Stamina.");

            // 2. Frontal Physical & Magical absorption: attackDirection = +X -> origin toward -X (dot = +1)
            // Heater Shield: 65% physical, 35% magical, 40% stability -> cost = ceil(40 * 0.5 * 0.6) = 12
            yield return ApplyDamageInSimulation(40f, DamageType.Physical, Vector2.right);
            Assert.That(_lastDamageResult.AppliedDamage, Is.EqualTo(14f).Within(0.01f)); // 40 * (1 - 0.65) = 14
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(staminaBefore - 12f).Within(0.01f));

            yield return ApplyDamageInSimulation(40f, DamageType.Magical, Vector2.right);
            Assert.That(_lastDamageResult.AppliedDamage, Is.EqualTo(26f).Within(0.01f)); // 40 * (1 - 0.35) = 26
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(staminaBefore - 24f).Within(0.01f));

            // 3. Exact Stamina == cost (50 physical -> cost 15): leaves CurrentStamina == 0 WITHOUT Guard Break or Exhaustion
            yield return SpendStaminaToExact(_stamina.CurrentStamina - 15f);
            yield return ApplyDamageInSimulation(50f, DamageType.Physical, Vector2.right);
            Assert.That(_lastDamageResult.AppliedDamage, Is.EqualTo(17.5f).Within(0.01f), "Exact Stamina hit still absorbs damage.");
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(0f).Within(0.001f));
            Assert.That((bool)_defense.IsDefending, Is.True, "Reaching 0 Stamina exactly must NOT break block.");
            Assert.That((bool)_stamina.IsExhausted, Is.False, "Reaching 0 Stamina from blocking must NOT mark Exhausted.");
            Assert.That(_stun.IsStunned, Is.False);

            // 4. Holding block does NOT restart delay: after 1s delay, regenerates at 20 * 0.5 = 10 pts/s
            yield return WaitSeconds(1.25f);
            Assert.That((bool)_defense.IsDefending, Is.True);
            Assert.That(_stamina.CurrentStamina, Is.GreaterThan(0.5f));
            Assert.That(_stamina.EffectiveRegenerationPerSecond, Is.EqualTo(10f).Within(0.01f));
        }

        [UnityTest]
        public IEnumerator GuardianGemReducesCost_AndInsufficientStaminaTriggersGuardBreakAndConfigurableStun()
        {
            yield return StartRaidPlayer();
            EquipmentUnitNetworkData shieldWithGuardian = GemRecord(GemSocketPieceKind.Shield, 1, _guardianPerfect); // 8% Guardián
            yield return SyncInventory(new[] { new LootEntry(_sword.LootId, 1), new LootEntry(_helmet.LootId, 1) });
            yield return EquipPlain(_sword, EquipmentSlot.WeaponSetAMainHand);
            yield return EquipPlain(_helmet, EquipmentSlot.Helmet);
            yield return ReceiveUnit(_shield, shieldWithGuardian);
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetAOffHand, FindUnitSlot(_shield, shieldWithGuardian));

            HoldButton(PlayerInputButton.SecondaryAction, true);
            yield return WaitUntil(() => _defense.IsDefending && _movement.FacingDirection.x < -0.99f,
                "Shield with Guardián gem did not raise.");

            // 50 incoming * 0.5 * (1 - 0.4) * (1 - 0.08) = 13.8 -> ceil = 14 (instead of 15 without Guardián)
            float startStamina = _stamina.CurrentStamina;
            yield return ApplyDamageInSimulation(50f, DamageType.Physical, Vector2.right);
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(startStamina - 14f).Within(0.01f));

            // Configure custom Guard Break Stun duration (0.45s) to verify global parameterization + insufficient Stamina
            _defense.ConfigureGuardBreakParametersForTest(0.5f, 0.45f);
            yield return SpendStaminaToExact(_stamina.CurrentStamina - 13f); // 13 < 14 cost

            // Incoming 50 without shield absorption -> Helmet 10 def (const 100): floor(50 * 100/110) = 45 HP
            yield return ApplyDamageInSimulation(50f, DamageType.Physical, Vector2.right);
            Assert.That(_lastDamageResult.AppliedDamage, Is.EqualTo(45f).Within(0.01f),
                "Guard Break must deal full unabsorbed hit through armor mitigation.");
            Assert.That(_stamina.CurrentStamina, Is.Zero);
            Assert.That((bool)_defense.IsDefending, Is.False, "Guard Break must interrupt active defense.");
            Assert.That(_defense.GuardBreakSequence, Is.EqualTo(1));
            Assert.That(_stun.IsStunned, Is.True, "Guard Break must apply Stun.");

            // While Stunned, cannot raise shield even while holding button
            yield return WaitTicks(2);
            Assert.That((bool)_defense.IsDefending, Is.False);

            // After 0.45s stun expires, control recovers cleanly
            yield return WaitUntil(() => !_stun.IsStunned, "Guard Break Stun did not expire.");
            yield return WaitUntil(() => _defense.IsDefending, "Player should recover defense input once stun expires.");
        }

        [UnityTest]
        public IEnumerator AllyFriendlyFireDisabled_DoesNotBlockSpendOrGuardBreak_EnabledFollowsDocRulesWithOneHpClamp()
        {
            yield return StartRaidPlayer();
            yield return EquipOneHandedAndShield();

            // Spawn allied player
            NetworkObject allyParticipant = SpawnParticipant(CreateAttributes(10), participantIndex: 2);
            PlayerCharacter ally = _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                Vector3.left * 2f,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(allyParticipant))
                .GetComponent<PlayerCharacter>();

            HoldButton(PlayerInputButton.SecondaryAction, true);
            yield return WaitUntil(() => _defense.IsDefending && _movement.FacingDirection.x < -0.99f, "Shield did not raise.");

            DamageResolver resolver = _character.GetComponent<DamageResolver>();
            resolver.TryAreInitialTeammates = (PlayerCharacter _, PlayerCharacter _, out bool same) => { same = true; return true; };

            // 1. Friendly Fire DISABLED: force low stamina so if it triggered, it would Guard Break
            yield return SpendStaminaToExact(_stamina.CurrentStamina - 5f);
            resolver.FriendlyFireEnabled = () => false;
            float hpBefore = _character.Health;

            DamageResult ffOffResult = default;
            yield return InSlotSimulation(() =>
                ffOffResult = resolver.Resolve(new DamageRequest(ally.Id, _character.Id, 50f, DamageType.Physical, Vector2.right, _character.transform.position, _runner.Tick)));
            Assert.That(ffOffResult.FailureReason, Is.EqualTo(DamageFailureReason.FriendlyFireBlocked));
            Assert.That(_character.Health, Is.EqualTo(hpBefore));
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(5f).Within(0.01f));
            Assert.That((bool)_defense.IsDefending, Is.True);
            Assert.That(_stun.IsStunned, Is.False);

            // 2. Friendly Fire ENABLED: blockable ally hit consumes Stamina, triggers Guard Break when insufficient, and clamps to min 1 HP
            resolver.FriendlyFireEnabled = () => true;
            DamageResult ffOnResult = default;
            yield return InSlotSimulation(() =>
                ffOnResult = resolver.Resolve(new DamageRequest(ally.Id, _character.Id, 5000f, DamageType.Physical, Vector2.right, _character.transform.position, _runner.Tick)));
            Assert.That(ffOnResult.IsApplied, Is.True);
            Assert.That(_character.Health, Is.EqualTo(1f), "Direct ally damage must preserve minimum 1 HP.");
            Assert.That(_stamina.CurrentStamina, Is.Zero);
            Assert.That((bool)_defense.IsDefending, Is.False);
            Assert.That(_stun.IsStunned, Is.True);
        }

        [UnityTest]
        public IEnumerator ActionRestrictionsAndMovementMultiplierApplyDuringBlock_TwoHandedCannotBlock()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[]
            {
                new LootEntry(_sword.LootId, 1),
                new LootEntry(_twoHanded.LootId, 1),
                new LootEntry(_shield.LootId, 1),
                new LootEntry(_potion.LootId, 2)
            });
            yield return EquipPlain(_sword, EquipmentSlot.WeaponSetAMainHand);
            yield return EquipPlain(_shield, EquipmentSlot.WeaponSetAOffHand);
            yield return EquipPlain(_twoHanded, EquipmentSlot.WeaponSetBMainHand);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));

            // Walk unimpeded baseline speed check
            _inputDriver.MoveDirection = Vector2.left;
            yield return WaitTicks(5);
            Vector3 beforeWalk = _character.transform.position;
            yield return WaitTicks(10);
            float normalDistance = Vector3.Distance(beforeWalk, _character.transform.position);

            // Raise shield + try Sprint + move -> Sprint must be blocked & movement reduced to 0.6x
            HoldButton(PlayerInputButton.SecondaryAction, true);
            HoldButton(PlayerInputButton.Sprint, true);
            yield return WaitUntil(() => _defense.IsDefending, "Defense did not activate.");
            Assert.That((bool)_movement.IsSprinting, Is.False, "Sprint must not activate during block.");

            Vector3 beforeBlockedWalk = _character.transform.position;
            yield return WaitTicks(10);
            float blockedDistance = Vector3.Distance(beforeBlockedWalk, _character.transform.position);
            Assert.That(blockedDistance, Is.LessThan(normalDistance * 0.72f), "Block movement multiplier (0.6x) must apply.");

            // Action gates while defending: attack rejected, consumable rejected, weapon set switch ignored, knockback still displaces
            HoldButton(PlayerInputButton.PrimaryAttack, true);
            yield return WaitTicks(3);
            Assert.That(_combat.IsExecutingWeaponAttack, Is.False, "Attack must not execute while defending.");
            Assert.That(_combat.IsOffensiveStartRequested(_inputDriver.Buttons), Is.False, "Offensive start must be blocked while defending.");
            HoldButton(PlayerInputButton.PrimaryAttack, false);
            Assert.That(_consumable.TryRequestConsume(_potion.LootId), Is.False);

            HoldButton(PlayerInputButton.WeaponSetB, true);
            yield return WaitTicks(3);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA), "Weapon Set switch must be blocked while defending.");
            HoldButton(PlayerInputButton.WeaponSetB, false);

            // Knockback resolves normally while defending (independent of guard stability)
            int knockbackSeqBefore = _movement.KnockbackSequence;
            yield return InSlotSimulation(() => _movement.TryApplyKnockback(Vector2.right, 6f, true));
            Assert.That(_movement.KnockbackSequence, Is.EqualTo(knockbackSeqBefore + 1));

            // Release block -> can switch to TwoHanded set B, which blocks Off Hand shield & prevents defense
            HoldButton(PlayerInputButton.SecondaryAction, false);
            HoldButton(PlayerInputButton.Sprint, false);
            _inputDriver.MoveDirection = Vector2.zero;
            yield return WaitUntil(() => !_defense.IsDefending, "Defense did not release.");

            HoldButton(PlayerInputButton.WeaponSetB, true);
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetB, "Weapon Set B switch failed after releasing block.");
            HoldButton(PlayerInputButton.WeaponSetB, false);

            HoldButton(PlayerInputButton.SecondaryAction, true);
            yield return WaitTicks(3);
            Assert.That((bool)_defense.IsDefending, Is.False, "Two-handed active set must never activate shield defense.");
        }

        // ---- helpers ----

        private IEnumerator StartRaidPlayer()
        {
            LogAssert.ignoreFailingMessages = true;
            var runnerObject = new GameObject("ShieldBlockGuardBreakTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _slotActionDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            _inputDriver = runnerObject.AddComponent<MultiPlayerInputDriver>();
            _runner.ProvideInput = true;
            _runner.AddCallbacks(_inputDriver);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"shield-us96-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            _inputDriver.ControllerPlayer = _runner.LocalPlayer;

            NetworkObject participant = SpawnParticipant(CreateAttributes(10), participantIndex: 1);
            NetworkObject playerObj = _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));

            _equipment = playerObj.GetComponent<PlayerWeaponEquipmentNetworkController>();
            _receiver = playerObj.GetComponent<PlayerLootReceiver>();
            _combat = playerObj.GetComponent<PlayerCombatNetworkController>();
            _character = playerObj.GetComponent<PlayerCharacter>();
            _defense = playerObj.GetComponent<PlayerShieldDefenseNetworkController>();
            _stamina = playerObj.GetComponent<PlayerStaminaNetworkController>();
            _movement = playerObj.GetComponent<PlayerMovementNetworkController>();
            _stun = playerObj.GetComponent<PlayerStunNetworkEffect>();
            _abilityRuntime = playerObj.GetComponent<PlayerAbilityRuntimeNetworkController>();
            _consumable = playerObj.GetComponent<PlayerConsumableNetworkController>();
            _interaction = playerObj.GetComponent<PlayerInteractionNetworkController>();

            _sword = Load<LootDefinition>("ArmingSword");
            Assert.That(_sword, Is.Not.Null, "ArmingSword LootDefinition not found.");
            _twoHanded = Load<LootDefinition>("Zweihander");
            if (_twoHanded == null) _twoHanded = FindTwoHandedWeapon();
            _shield = Load<LootDefinition>("Shield");
            Assert.That(_shield, Is.Not.Null, "Shield LootDefinition not found.");
            _guardianPerfect = Load<LootDefinition>("GEM_GUARDIAN_PERFECT");
            Assert.That(_guardianPerfect, Is.Not.Null, "GEM_GUARDIAN_PERFECT LootDefinition not found.");
            _potion = Load<LootDefinition>("CON_HEALTH_POTION");
            if (_potion == null) _potion = FindFirstConsumable();
            _helmet = EquipmentTestContent.CreateArmorDefinition("us96_helmet", LootCategory.Helmet, 10, 0, MaximumResourceType.Health, 20);

            var lootList = new List<LootDefinition> { _sword, _shield, _helmet, _guardianPerfect };
            if (_twoHanded != null) lootList.Add(_twoHanded);
            if (_potion != null) lootList.Add(_potion);
            _catalog = EquipmentTestContent.CreateCatalog(lootList.ToArray());
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);

            yield return WaitUntil(() => _stamina.CurrentStamina > 0f, "Stamina did not initialize.");
        }

        private IEnumerator EquipOneHandedAndShield()
        {
            yield return SyncInventory(new[] { new LootEntry(_sword.LootId, 1), new LootEntry(_shield.LootId, 1) });
            yield return EquipPlain(_sword, EquipmentSlot.WeaponSetAMainHand);
            yield return EquipPlain(_shield, EquipmentSlot.WeaponSetAOffHand);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
        }

        private static LootDefinition FindTwoHandedWeapon()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:LootDefinition"))
            {
                LootDefinition def = AssetDatabase.LoadAssetAtPath<LootDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (def != null && def.Category == LootCategory.Weapon && def.WeaponDefinition != null &&
                    def.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded)
                {
                    return def;
                }
            }
            Assert.Fail("No TwoHanded LootDefinition found in project.");
            return null;
        }

        private static LootDefinition FindFirstConsumable()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:LootDefinition"))
            {
                LootDefinition def = AssetDatabase.LoadAssetAtPath<LootDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (def != null && def.Category == LootCategory.Consumable && def.ConsumableDefinition != null)
                {
                    return def;
                }
            }
            Assert.Fail("No Consumable LootDefinition found in project.");
            return null;
        }

        private NetworkObject SpawnParticipant(CharacterAttributeState attributes, int participantIndex)
        {
            RaidParticipantId.TryCreate(participantIndex, out RaidParticipantId id);
            return _runner.Spawn(
                LoadPrefab(ParticipantPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    $"us96-test-{participantIndex}", id, attributes, ExperienceCurve.InitialLevel, 0, "us96-test-gen"));
        }

        private NetworkObject LoadPrefab(string prefabGuid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid)), true);

        private static LootDefinition Load<T>(string name) where T : Object =>
            AssetDatabase.LoadAssetAtPath<LootDefinition>($"{Definitions}{name}.asset");

        private static CharacterAttributeState CreateAttributes(int strength)
        {
            Assert.That(CharacterAttributeState.TryCreate(5, 5, strength, 5, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            return attributes;
        }

        private void HoldButton(PlayerInputButton button, bool held) => _inputDriver.Buttons.Set(button, held);

        private IEnumerator ApplyDamageInSimulation(float amount, DamageType type, Vector2 direction)
        {
            DamageResult result = default;
            yield return InSlotSimulation(() =>
            {
                result = _character.ApplyDamage(new DamageRequest(
                    new EntityId(-1),
                    _character.Id,
                    amount,
                    type,
                    direction,
                    _character.transform.position,
                    _runner.Tick));
            });
            Assert.That(result.IsApplied, Is.True, result.FailureReason.ToString());
            _lastDamageResult = result;
        }

        private IEnumerator SpendStaminaToExact(float amountToSpend)
        {
            if (amountToSpend <= 0f) yield break;
            yield return InSlotSimulation(() => Assert.That(
                _stamina.TrySpend(amountToSpend),
                Is.True,
                $"TrySpend({amountToSpend}) failed (Current={_stamina.CurrentStamina}, Exhausted={_stamina.IsExhausted})."));
        }

        private IEnumerator SyncInventory(IReadOnlyList<LootEntry> items)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestForceSyncLoadout(_receiver, items);
            yield return WaitUntil(() => _driver.CompletionSequence != previous, "Inventory sync did not run.");
            Assert.That(_driver.LastResult, Is.True, _driver.LastError);
        }

        private IEnumerator InSlotSimulation(Action action)
        {
            _slotActionDriver.ClearException();
            _slotActionDriver.PendingAction = _ => action();
            yield return WaitUntil(() => _slotActionDriver.PendingAction == null, "Test simulation action did not execute.");
            Assert.That(_slotActionDriver.LastException, Is.Null, _slotActionDriver.LastException?.ToString());
        }

        private EquipmentUnitNetworkData GemRecord(GemSocketPieceKind kind, int sockets, params LootDefinition[] gems)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                WeaponGemSocket socket = default;
                if (index < gems.Length)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(gems[index].LootId, out socket, out string err), Is.True, err);
                list.Add(socket);
            }
            Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string sErr), Is.True, sErr);
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, 0, _catalog, out EquipmentUnitNetworkData record, out string rErr), Is.True, rErr);
            return record;
        }

        private IEnumerator ReceiveUnit(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            yield return InSlotSimulation(() =>
                Assert.That(_receiver.TryReceiveEquipmentUnit(definition.LootId, RaidLootOrigin.Dungeon, record,
                    out LootTransferFailureReason failure), Is.True, failure.ToString()));
        }

        private int FindUnitSlot(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                if (_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
                    _catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition held) && held == definition &&
                    _receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData current) && current.Equals(record))
                    return index;
            Assert.Fail($"Missing slot for {definition.Id}");
            return -1;
        }

        private IEnumerator EquipFromBackpack(LootDefinition definition, EquipmentSlot target, int sourceSlot)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                yield return InSlotSimulation(() =>
                    Assert.That(_equipment.TryRequestEquip(definition.LootId, target, sourceSlot, _receiver.Revision), Is.True));
                yield return WaitUntil(() => observed != EquipmentOperationResult.None, $"Equip of {definition.Id} did not resolve.");
            }
            finally { _equipment.EquipRequestResolved -= OnResolved; }
            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded));
        }

        private IEnumerator EquipPlain(LootDefinition definition, EquipmentSlot target)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(_equipment.TryRequestEquip(definition.LootId, target), Is.True);
                yield return WaitUntil(() => observed != EquipmentOperationResult.None, $"Equip of {definition.Id} did not resolve.");
            }
            finally { _equipment.EquipRequestResolved -= OnResolved; }
            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded));
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            int framesRemaining = 300;
            while (!predicate() && framesRemaining-- > 0) yield return null;
            Assert.That(predicate(), Is.True, failureMessage);
        }

        private static IEnumerator WaitTicks(int frames = 3)
        {
            for (int i = 0; i < frames; i++) yield return null;
        }

        private static IEnumerator WaitSeconds(float seconds) => new WaitForSecondsRealtime(seconds);
    }
}
#endif

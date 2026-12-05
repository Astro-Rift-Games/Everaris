#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Combat
{
    /// <summary>
    /// TASK-348 S3 and S4 through the real avatar and the real enemy, on the State Authority: an imbued weapon hit applies the mitigated
    /// base part plus a separate elemental part that no defense layer reduces; the same request without an imbuing applies exactly
    /// what it always did. The hit is a <see cref="DamageRequest"/> carrying an element and a level, as the weapon wiring builds it.
    /// The fixture mirrors <c>GemCombatEffectsPlayModeTests</c> (player) and <c>KillExperienceSourcePlayModeTests</c> (enemy).
    /// Hits of 40 keep every test well inside the player's Health; each test heals between hits.
    /// </summary>
    public sealed class ElementalDamagePipelinePlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string Definitions = "Assets/Scriptable Objects/Loot/Definitions/";

        private NetworkRunner _runner;
        private PlayerEquipmentSimulationDriver _driver;
        private ExtractionProgressSimulationDriver _slotActionDriver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private PlayerLootReceiver _receiver;
        private PlayerCharacter _character;
        private NetworkObject _playerObject;

        private LootDefinition _weapon;
        private LootDefinition _shield;
        private LootDefinition _helmet;
        private LootDefinition _wallHelmet;
        private LootDefinitionCatalog _catalog;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner != null && _runner.IsRunning)
                {
                    yield return null;
                }
            }

            if (_runner != null)
            {
                Object.DestroyImmediate(_runner.gameObject);
            }

            _runner = null;
            EquipmentTestContent.Cleanup();
        }

        // ---- the player: base part plus elemental part ----

        [UnityTest]
        public IEnumerator AnImbuedHit_AppliesTheMitigatedBasePart_PlusAnElementalPartThatTheDefenseDoesNotReduce()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_helmet.LootId, 1) });
            yield return EquipPlain(_helmet, EquipmentSlot.Helmet);

            // The helmet defends 10 physical (constant 100): 40 -> floor(36.36) = 36. Fire IV is 14% of the hit's own 40 = floor(5.6) = 5,
            // a player has no innate affinity (PvP included) and no resistance here: 36 + 5, not 41 x defense.
            float before = _character.Health;
            DamageResult imbued = Apply(40f, ImbueElement.Fire, 4);

            Assert.That(imbued.AppliedDamage, Is.EqualTo(41f), "The total is the base part plus the elemental part.");
            Assert.That(imbued.ElementalDamage, Is.EqualTo(5f));
            Assert.That(imbued.RemainingHealth, Is.EqualTo(before - 41f));
            Assert.That(_character.Health, Is.EqualTo(before - 41f));
            Assert.That(imbued.IsFatal, Is.False);
        }

        [UnityTest]
        public IEnumerator TheSameHitWithoutAnImbuing_AppliesExactlyThePreviousDamage()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_helmet.LootId, 1) });
            yield return EquipPlain(_helmet, EquipmentSlot.Helmet);

            DamageResult plain = Apply(40f, ImbueElement.None, 0);

            Assert.That(plain.AppliedDamage, Is.EqualTo(36f), "floor(40 x 100 / 110): the equipment defense alone.");
            Assert.That(plain.ElementalDamage, Is.Zero);

            Heal();
            Assert.That(Apply(40f, DamageType.TrueDamage, ImbueElement.None, 0).AppliedDamage, Is.EqualTo(40f), "True damage bypasses every layer.");
        }

        [UnityTest]
        public IEnumerator AHitThatTheBasePartFullyMitigates_StillAppliesItsElementalPart()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_wallHelmet.LootId, 1) });
            yield return EquipPlain(_wallHelmet, EquipmentSlot.Helmet);

            // 1000 physical defense: 10 -> floor(10 x 100 / 1100) = 0. The Fire IV component is floor(1.4) = 1 and lands anyway.
            Assert.That(Apply(10f, ImbueElement.None, 0).AppliedDamage, Is.Zero, "Precondition: the plain hit is fully mitigated.");
            Heal();
            DamageResult imbued = Apply(10f, ImbueElement.Fire, 4);

            Assert.That(imbued.IsApplied, Is.True);
            Assert.That(imbued.AppliedDamage, Is.EqualTo(1f));
            Assert.That(imbued.ElementalDamage, Is.EqualTo(1f));
        }

        // ---- the player: resistance from the equipped imbued pieces (A2, A3) ----

        [UnityTest]
        public IEnumerator AnImbuedArmorPiece_ReducesTheElementalPartOfItsElementOnly()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fireHelmet = PieceRecord(GemSocketPieceKind.Helmet, ImbueElement.Fire, 3);
            yield return ReceiveUnit(_helmet, fireHelmet);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, fireHelmet));
            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Fire, out float fire), Is.True);
            Assert.That(fire, Is.EqualTo(0.12f).Within(0.0001f));
            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Ice, out float ice), Is.True);
            Assert.That(ice, Is.Zero);

            // 40 physical through the helmet: 36 base. Fire IV 5.6 x (1 - 0.12) = floor(4.928) = 4; Ice IV has no resistance: 5.
            DamageResult fireHit = Apply(40f, ImbueElement.Fire, 4);
            Assert.That(fireHit.ElementalDamage, Is.EqualTo(4f));
            Assert.That(fireHit.AppliedDamage, Is.EqualTo(40f));
            Heal();
            DamageResult iceHit = Apply(40f, ImbueElement.Ice, 4);
            Assert.That(iceHit.ElementalDamage, Is.EqualTo(5f));
            Assert.That(iceHit.AppliedDamage, Is.EqualTo(41f));
        }

        [UnityTest]
        public IEnumerator AShield_ResistsOnlyWhileItsWeaponSetIsTheActiveOne()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1) });
            // A shield alone never activates a Weapon Set: the weapon in the Main Hand makes Set A the active one.
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            EquipmentUnitNetworkData iceShield = PieceRecord(GemSocketPieceKind.Shield, ImbueElement.Ice, 4);
            EquipmentUnitNetworkData toxicShield = PieceRecord(GemSocketPieceKind.Shield, ImbueElement.Toxic, 4);
            yield return ReceiveUnit(_shield, iceShield);
            yield return ReceiveUnit(_shield, toxicShield);
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetAOffHand, FindUnitSlot(_shield, iceShield));
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetBOffHand, FindUnitSlot(_shield, toxicShield));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));

            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Ice, out float ice), Is.True);
            Assert.That(ice, Is.EqualTo(0.14f).Within(0.0001f), "The Set A shield is active.");
            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Toxic, out float toxic), Is.True);
            Assert.That(toxic, Is.Zero, "The Set B shield is not.");

            // No armor: the base part is the 40 itself. Ice IV: floor(5.6 x 0.86) = 4; Toxic IV is not resisted: 5.
            Assert.That(Apply(40f, ImbueElement.Ice, 4).ElementalDamage, Is.EqualTo(4f));
            Heal();
            Assert.That(Apply(40f, ImbueElement.Toxic, 4).ElementalDamage, Is.EqualTo(5f));
        }

        [UnityTest]
        public IEnumerator AnImbuedWeapon_GivesNoResistance()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1) });
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);

            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Fire, out float fire), Is.True);
            Assert.That(fire, Is.Zero);
        }

        // ---- the player: friendly fire, fatal interception and the Downed path use the total ----

        [UnityTest]
        public IEnumerator TheFriendlyFireClamp_AppliesToTheTotal_AndTheElementalPartIsWhatLandsBeyondTheBase()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            float health = _character.Health;
            Assert.That(health, Is.GreaterThan(40f), "Precondition for the expected split below.");

            // No armor: base = amount = Health - 5. Fire IV adds floor(0.14 x amount) >= 4. The ally clamp keeps 1 Health, so only
            // Health - 1 lands: 4 beyond the base part, which is the elemental part that was applied.
            DamageResult result = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health - 5f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick, isAllyDirectDamage: true,
                elementalElement: ImbueElement.Fire, elementalLevel: 4));

            Assert.That(result.IsApplied, Is.True, result.FailureReason.ToString());
            Assert.That(result.AppliedDamage, Is.EqualTo(health - 1f));
            Assert.That(result.ElementalDamage, Is.EqualTo(4f));
            Assert.That(_character.Health, Is.EqualTo(1f));
            Assert.That(result.IsFatal, Is.False, "An ally hit never defeats.");
        }

        [UnityTest]
        public IEnumerator AFatalImbuedHit_IsInterceptedWithTheTotal_AndTheDownedReserveTakesTheNextOne()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            float health = _character.Health;
            Assert.That(health, Is.GreaterThan(40f), "Precondition for the expected split below.");

            // Base = Health - 3 (no armor, true damage), Fire IV adds at least 3: the total reaches Health and Downed intercepts.
            DamageResult fatal = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health - 3f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick,
                elementalElement: ImbueElement.Fire, elementalLevel: 4));

            Assert.That(fatal.IsApplied, Is.True, fatal.FailureReason.ToString());
            Assert.That(fatal.IsFatal, Is.False, "The defeat was deferred to Downed.");
            Assert.That(fatal.AppliedDamage, Is.EqualTo(health));
            Assert.That(fatal.ElementalDamage, Is.EqualTo(3f));
            Assert.That(_character.IsDowned, Is.True);

            // Downed: the reserve takes the total of the next hit, elemental part included (10 + floor(1.4) = 11).
            DamageResult downed = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, 10f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick,
                elementalElement: ImbueElement.Fire, elementalLevel: 4));

            Assert.That(downed.IsApplied, Is.True, downed.FailureReason.ToString());
            Assert.That(downed.AppliedDamage, Is.EqualTo(11f));
            Assert.That(downed.ElementalDamage, Is.EqualTo(1f));
        }

        [UnityTest]
        public IEnumerator ThePlainTwins_OfTheClampTheInterceptionAndTheDownedReserve_ApplyWhatTheyAlwaysDid()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            float health = _character.Health;

            // Friendly-fire clamp: the same hit without an imbuing lands Health - 1 and carries no elemental part.
            DamageResult ally = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health + 50f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick, isAllyDirectDamage: true));
            Assert.That(ally.IsApplied, Is.True, ally.FailureReason.ToString());
            Assert.That(ally.AppliedDamage, Is.EqualTo(health - 1f));
            Assert.That(ally.ElementalDamage, Is.Zero);
            Assert.That(ally.IsFatal, Is.False);
            Heal();

            // Fatal interception: the total is the base part, Downed intercepts and the whole Health was applied.
            DamageResult fatal = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health + 50f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick));
            Assert.That(fatal.IsApplied, Is.True, fatal.FailureReason.ToString());
            Assert.That(fatal.IsFatal, Is.False);
            Assert.That(fatal.AppliedDamage, Is.EqualTo(health));
            Assert.That(fatal.ElementalDamage, Is.Zero);
            Assert.That(_character.IsDowned, Is.True);

            // Downed reserve: exactly the 10 of the hit.
            DamageResult downed = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, 10f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick));
            Assert.That(downed.IsApplied, Is.True, downed.FailureReason.ToString());
            Assert.That(downed.AppliedDamage, Is.EqualTo(10f));
            Assert.That(downed.ElementalDamage, Is.Zero);
        }

        // ---- the enemy: affinity (S4) ----

        [UnityTest]
        public IEnumerator AnEnemy_TakesTheElementalPartByItsAffinity_AndNormalByDefault()
        {
            yield return StartEnemyRunner();
            NetworkObject slime = SpawnEnemy(GreenSlimePrefabGuid, Vector3.zero);
            var enemy = slime.GetComponent<EnemyCharacter>();
            Assert.That(enemy.Health, Is.GreaterThan(60f), "Precondition: the hits below total at most 51.");

            // An untouched prefab reads Normal for every element: 40 + floor(5.6) = 45. No physical defense on an enemy.
            DamageResult normal = ApplyToEnemy(enemy, 40f, ImbueElement.Fire, 4);
            Assert.That(normal.AppliedDamage, Is.EqualTo(45f));
            Assert.That(normal.ElementalDamage, Is.EqualTo(5f));

            var profile = new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Resistant, ElementalAffinity.Immune, ElementalAffinity.Normal);
            SetField(enemy, "_elementalAffinity", profile);

            Heal(enemy);
            DamageResult vulnerable = ApplyToEnemy(enemy, 40f, ImbueElement.Fire, 4);
            Assert.That(vulnerable.ElementalDamage, Is.EqualTo(11f), "floor(5.6 x 2)");
            Assert.That(vulnerable.AppliedDamage, Is.EqualTo(51f));
            Heal(enemy);
            DamageResult resistant = ApplyToEnemy(enemy, 40f, ImbueElement.Ice, 4);
            Assert.That(resistant.ElementalDamage, Is.EqualTo(2f), "floor(5.6 x 0.5)");
            Assert.That(resistant.AppliedDamage, Is.EqualTo(42f));
            Heal(enemy);
            DamageResult immune = ApplyToEnemy(enemy, 40f, ImbueElement.Lightning, 4);
            Assert.That(immune.ElementalDamage, Is.Zero, "Immune x0");
            Assert.That(immune.AppliedDamage, Is.EqualTo(40f), "The base part is untouched by the affinity.");
            Heal(enemy);
            DamageResult toxic = ApplyToEnemy(enemy, 40f, ImbueElement.Toxic, 4);
            Assert.That(toxic.ElementalDamage, Is.EqualTo(5f), "Normal x1");
        }

        [UnityTest]
        public IEnumerator AnEnemyHitWithoutAnImbuing_TakesExactlyThePreviousDamage_WhateverItsAffinity()
        {
            yield return StartEnemyRunner();
            NetworkObject slime = SpawnEnemy(GreenSlimePrefabGuid, Vector3.zero);
            var enemy = slime.GetComponent<EnemyCharacter>();
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable));
            float before = enemy.Health;

            DamageResult result = ApplyToEnemy(enemy, 40f, ImbueElement.None, 0);

            Assert.That(result.AppliedDamage, Is.EqualTo(40f));
            Assert.That(result.ElementalDamage, Is.Zero);
            Assert.That(result.RemainingHealth, Is.EqualTo(before - 40f));
        }

        // ---- fixture: the player (mirrors GemCombatEffectsPlayModeTests) ----

        private IEnumerator StartRaidPlayer()
        {
            // The player prefab logs missing dependencies for systems this fixture does not host.
            LogAssert.ignoreFailingMessages = true;
            yield return StartRunner();

            Assert.That(CharacterAttributeState.TryCreate(5, 5, 10, 5, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            NetworkObject participantObject = SpawnParticipant(attributes);
            _playerObject = SpawnPlayer(participantObject);
            _equipment = _playerObject.GetComponent<PlayerWeaponEquipmentNetworkController>();
            _receiver = _playerObject.GetComponent<PlayerLootReceiver>();
            _character = _playerObject.GetComponent<PlayerCharacter>();
            Assert.That(_equipment, Is.Not.Null);
            Assert.That(_receiver, Is.Not.Null);
            Assert.That(_character, Is.Not.Null);
            Assert.That(_equipment.HasStateAuthority, Is.True);

            _weapon = Load<LootDefinition>("ArmingSword");
            _shield = Load<LootDefinition>("Shield");
            _helmet = EquipmentTestContent.CreateArmorDefinition(
                "test_helmet", LootCategory.Helmet, 10, 1, MaximumResourceType.Health, 20);
            _wallHelmet = EquipmentTestContent.CreateArmorDefinition(
                "test_wall_helmet", LootCategory.Helmet, 1000, 1, MaximumResourceType.Health, 20);
            _catalog = EquipmentTestContent.CreateCatalog(_weapon, _shield, _helmet, _wallHelmet);
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);
            Assert.That(_character.Health, Is.GreaterThan(60f), "Precondition: the hits below total at most 51 between heals.");
        }

        private static T Load<T>(string name) where T : Object
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>($"{Definitions}{name}.asset");
            Assert.That(asset, Is.Not.Null, name);
            return asset;
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("ElementalDamageTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _slotActionDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            _runner.ProvideInput = true;

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"elemental-damage-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });

            while (!start.IsCompleted)
            {
                yield return null;
            }

            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private NetworkObject SpawnParticipant(CharacterAttributeState attributes)
        {
            RaidParticipantId.TryCreate(1, out RaidParticipantId participantId);
            return _runner.Spawn(
                LoadPrefab(ParticipantPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        "elemental-damage-test-profile",
                        participantId,
                        attributes,
                        ExperienceCurve.InitialLevel,
                        0,
                        "elemental-damage-test-generation"));
        }

        private NetworkObject SpawnPlayer(NetworkObject participantObject) =>
            _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObject));

        private NetworkObject LoadPrefab(string prefabGuid)
        {
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid));
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, prefabGuid);
            return prefab;
        }

        private IEnumerator SyncInventory(IReadOnlyList<LootEntry> items)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestForceSyncLoadout(_receiver, items);
            yield return WaitUntil(() => _driver.CompletionSequence != previous, "The inventory setup never ran inside Fusion simulation.");
            Assert.That(_driver.LastResult, Is.True, _driver.LastError);
        }

        private IEnumerator InSlotSimulation(Action action)
        {
            _slotActionDriver.ClearException();
            _slotActionDriver.PendingAction = _ => action();
            yield return WaitUntil(() => _slotActionDriver.PendingAction == null, "The addressed test action did not execute.");
            Assert.That(_slotActionDriver.LastException, Is.Null, _slotActionDriver.LastException?.ToString());
        }

        /// <summary>A shield or armor record carrying only an elemental imbuing, built with the production encoder.</summary>
        private EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, ImbueElement element, int level)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, default, 0, new EquipmentImbue(element, level), _catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private IEnumerator ReceiveUnit(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            yield return InSlotSimulation(() =>
                Assert.That(_receiver.TryReceiveEquipmentUnit(definition.LootId, RaidLootOrigin.Dungeon, record,
                    out LootTransferFailureReason failure), Is.True, failure.ToString()));
        }

        /// <summary>First Inventory slot that holds this template with exactly this record, or -1.</summary>
        private int FindUnitSlot(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                if (_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
                    _catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition held) && held == definition &&
                    _receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData current) && current.Equals(record))
                    return index;
            Assert.Fail($"No Inventory slot holds the requested {definition.Id} record.");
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
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    $"The addressed equip of {definition.Id} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} into {target}.");
        }

        private IEnumerator EquipPlain(LootDefinition definition, EquipmentSlot target)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(_equipment.TryRequestEquip(definition.LootId, target), Is.True);
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    $"The equip of {definition.Id} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} into {target}.");
        }

        private DamageResult Apply(float amount, ImbueElement element, int level) =>
            Apply(amount, DamageType.Physical, element, level);

        private DamageResult Apply(float amount, DamageType damageType, ImbueElement element, int level)
        {
            DamageResult result = _character.ApplyDamage(new DamageRequest(
                new EntityId(-1),
                _character.Id,
                amount,
                damageType,
                Vector2.right,
                _character.transform.position,
                _runner.Tick,
                elementalElement: element,
                elementalLevel: level));
            // A fully mitigated hit is still an applied one (zero Health taken); anything else is a lost fixture.
            Assert.That(result.IsApplied, Is.True, result.FailureReason.ToString());
            return result;
        }

        private void Heal() => _character.ApplyHealing(new HealRequest(100000f));

        // ---- fixture: the enemy (mirrors KillExperienceSourcePlayModeTests) ----

        private IEnumerator StartEnemyRunner()
        {
            LogAssert.ignoreFailingMessages = true;
            var runnerObject = new GameObject("ElementalDamageEnemyTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            Assert.That(runnerObject.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner,
                default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"elemental-damage-enemy-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted)
            {
                yield return null;
            }

            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            yield return null;
        }

        private NetworkObject SpawnEnemy(string prefabGuid, Vector3 position)
        {
            NetworkObject enemy = _runner.Spawn(LoadPrefab(prefabGuid), position, Quaternion.identity);
            Assert.That(enemy, Is.Not.Null);
            return enemy;
        }

        private DamageResult ApplyToEnemy(EnemyCharacter enemy, float amount, ImbueElement element, int level)
        {
            DamageResult result = enemy.ApplyDamage(new DamageRequest(
                new EntityId(-1),
                enemy.Id,
                amount,
                DamageType.Physical,
                Vector2.right,
                enemy.transform.position,
                _runner.Tick,
                elementalElement: element,
                elementalLevel: level));
            Assert.That(result.IsApplied, Is.True, result.FailureReason.ToString());
            return result;
        }

        private static void Heal(EnemyCharacter enemy) => enemy.ApplyHealing(new HealRequest(100000f));

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name} no longer has a field {name}.");
            field.SetValue(target, value);
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            int framesRemaining = 300;
            while (!predicate() && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }
    }
}
#endif

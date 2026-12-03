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

namespace Tests.PlayMode.Gems
{
    /// <summary>
    /// TASK-346 T2 on the production Raid avatar (Doc 25 section 9, S1 and S5): Estabilidad scales only the displacement the
    /// knockback motor travels, after the effective PE is resolved. It never changes PE or RE, so the replacement rule keeps
    /// comparing the same effective power, and it follows the active Weapon Set like every other gem effect.
    /// </summary>
    public sealed class GemStabilityKnockbackPlayModeTests
    {
        private const string StabilityGemPath = "Assets/Scriptable Objects/Loot/Definitions/GEM_STABILITY_GEM.asset";
        private const string ShieldPath = "Assets/Scriptable Objects/Loot/Definitions/Shield.asset";
        private const string WeaponPath = "Assets/Scriptable Objects/Loot/Definitions/MagicWand.asset";
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const float EffectivePower = 20f;
        private const float Tolerance = 0.05f;

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private PlayerCharacter _player;
        private PlayerMovementNetworkController _movement;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private KnockbackCurveConfig _config;
        private LootDefinition _stability;
        private LootDefinition _armor;
        private LootDefinition _shield;
        private LootDefinition _weapon;
        private LootDefinitionCatalog _catalog;
        private Vector2 Position => _player.transform.position;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
            EquipmentTestContent.Cleanup();
        }

        // ---- Displacement scaling (S1, S5) --------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator WithoutAnEstabilidadGem_TheKnockbackDisplacementIsUnchanged()
        {
            yield return Begin();
            yield return EquipArmor(0);

            float travelled = 0f;
            yield return Knock(EffectivePower, distance => travelled = distance);

            Assert.That(travelled, Is.EqualTo(Distance(EffectivePower)).Within(Tolerance),
                "Without the gem the avatar travels the full distance of the curve.");
        }

        [UnityTest]
        public IEnumerator OneEstabilidadGem_TravelsThreeQuartersOfTheDistance_AndKeepsTheEffectivePower()
        {
            yield return Begin();
            yield return EquipArmor(1);

            float travelled = 0f;
            float activePower = -1f;
            yield return Knock(EffectivePower, distance => travelled = distance, power => activePower = power);

            Assert.That(travelled, Is.EqualTo(Distance(EffectivePower) * 0.75f).Within(Tolerance),
                "One Estabilidad gem takes 25% off the displacement.");
            Assert.That(activePower, Is.EqualTo(EffectivePower), "Estabilidad never modifies the effective PE.");
        }

        [UnityTest]
        public IEnumerator TwoEstabilidadGems_CompoundToFiftySixPointTwoFivePercentOfTheDistance()
        {
            yield return Begin();
            yield return EquipArmor(2);

            float travelled = 0f;
            float activePower = -1f;
            yield return Knock(EffectivePower, distance => travelled = distance, power => activePower = power);

            Assert.That(travelled, Is.EqualTo(Distance(EffectivePower) * 0.5625f).Within(Tolerance),
                "Two gems reduce the displacement by 1 - 0.75^2 = 43.75%.");
            Assert.That(activePower, Is.EqualTo(EffectivePower), "Estabilidad never modifies the effective PE.");
        }

        [UnityTest]
        public IEnumerator FiveEstabilidadGems_AreCappedAtSeventyFivePercentReduction()
        {
            yield return Begin();
            yield return EquipArmor(5);

            float travelled = 0f;
            yield return Knock(EffectivePower, distance => travelled = distance);

            Assert.That(travelled, Is.EqualTo(Distance(EffectivePower) * 0.25f).Within(Tolerance),
                "1 - 0.75^5 is 76.3%, so the reduction stops at the 75% cap.");
        }

        [UnityTest]
        public IEnumerator Estabilidad_ScalesTheDisplacementOfAnImpactResolvedThroughTheDamagePath_WithoutChangingPE()
        {
            yield return Begin();
            yield return EquipArmor(2);

            float activePower = -1f;
            Vector2 start = Position;
            yield return InSimulation(() =>
            {
                var resolver = _player.GetComponent<DamageResolver>();
                Assert.That(resolver, Is.Not.Null);
                DamageResult result = resolver.Resolve(new DamageRequest(new EntityId(int.MaxValue), _player.Id, 1f,
                    DamageType.TrueDamage, Vector2.right, _player.transform.position, _runner.Tick, EffectivePower));
                Assert.That(result.IsApplied, Is.True);
                activePower = _movement.ActiveKnockbackEffectivePower;
            });
            yield return FinishTravel(EffectivePower);

            Assert.That(activePower, Is.EqualTo(EffectivePower), "RE is zero without armor resistance, and the gem never touches PE.");
            Assert.That(Position.x - start.x, Is.EqualTo(Distance(EffectivePower) * 0.5625f).Within(Tolerance));
        }

        [UnityTest]
        public IEnumerator Estabilidad_LeavesTheReplacementRuleOnTheEffectivePower()
        {
            yield return Begin();
            yield return EquipArmor(2);

            Vector2 replacedAt = default;
            yield return InSimulation(() =>
            {
                replacedAt = Position;
                Assert.That(_movement.TryApplyKnockback(Vector2.right, 20f, true), Is.EqualTo(KnockbackDecision.Started));
                int sequence = _movement.KnockbackSequence;
                Assert.That(_movement.TryApplyKnockback(Vector2.up, 20f, true), Is.EqualTo(KnockbackDecision.KeptActive),
                    "An equal effective power keeps the active travel: the reduced distance is not compared.");
                Assert.That(_movement.TryApplyKnockback(Vector2.up, 21f, true), Is.EqualTo(KnockbackDecision.Replaced),
                    "A strictly greater effective power replaces it.");
                Assert.That(_movement.ActiveKnockbackEffectivePower, Is.EqualTo(21f));
                Assert.That(_movement.KnockbackSequence, Is.EqualTo(sequence + 1));
            });
            yield return FinishTravel(21f);

            Assert.That(Position.x, Is.EqualTo(replacedAt.x).Within(Tolerance));
            Assert.That(Position.y - replacedAt.y, Is.EqualTo(Distance(21f) * 0.5625f).Within(Tolerance),
                "The replacement travels the reduced distance of its own effective power.");
        }

        // ---- Active set only (S1) -----------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator EstabilidadOnAnInactiveWeaponSet_DoesNotApply_UntilThatSetIsActive()
        {
            // Activating a Weapon Set resolves its weapon against the admitted participant attributes, so this avatar needs one.
            yield return Begin(withParticipant: true);
            yield return EquipWeaponsAndStabilityShieldInSetB(2, activeSet: WeaponSetSlot.SetA);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA),
                "Both sets hold a valid weapon, so Set A really is the active set (the phase is not vacuous).");
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals inactive), Is.True);
            Assert.That(inactive.StabilityReduction, Is.Zero, "The shield sits in the Set B hand while Set A is active.");

            float travelled = 0f;
            yield return Knock(EffectivePower, distance => travelled = distance);
            Assert.That(travelled, Is.EqualTo(Distance(EffectivePower)).Within(Tolerance),
                "A gem on an inactive Weapon Set leaves the displacement unchanged.");

            yield return SetActiveSet(WeaponSetSlot.SetB);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetB), "Set B holds a valid weapon, so it stays active.");
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals active), Is.True);
            Assert.That(active.StabilityReduction, Is.EqualTo(0.4375f).Within(0.0001f));

            yield return Knock(EffectivePower, distance => travelled = distance);
            Assert.That(travelled, Is.EqualTo(Distance(EffectivePower) * 0.5625f).Within(Tolerance),
                "Once its set is active the same gems scale the displacement.");
        }

        // ---- Fixture ------------------------------------------------------------------------------------------------------

        /// <summary>Pushes the avatar to the right from where it stands, waits for the travel to end and reports what it moved.</summary>
        private IEnumerator Knock(float power, Action<float> reportTravelled, Action<float> reportActivePower = null)
        {
            Vector2 start = Position;
            yield return InSimulation(() =>
            {
                Assert.That(_movement.TryApplyKnockback(Vector2.right, power, true), Is.EqualTo(KnockbackDecision.Started));
                reportActivePower?.Invoke(_movement.ActiveKnockbackEffectivePower);
            });
            yield return FinishTravel(power);
            Assert.That(Position.y - start.y, Is.EqualTo(0f).Within(Tolerance), "The push is along +X.");
            reportTravelled(Position.x - start.x);
        }

        private IEnumerator EquipArmor(int stabilityGems)
        {
            int indexPlusOne = 0;
            EquipmentUnitNetworkData record = default;
            if (stabilityGems > 0)
            {
                Assert.That(_catalog.TryGetIndex(_armor.LootId, out int index), Is.True);
                indexPlusOne = index + 1;
                record = Record(GemSocketPieceKind.Chest, stabilityGems);
            }

            yield return InSimulation(() =>
            {
                SetNetworked(_equipment, "ArmorCatalogIndexPlusOne", indexPlusOne);
                SetNetworked(_equipment, "ArmorModifiers", record);
                SetNetworked(_equipment, nameof(PlayerWeaponEquipmentNetworkController.EquipmentRevision), _equipment.EquipmentRevision + 1);
            });
            yield return WaitTicks(3);
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals totals), Is.True);
            Assert.That(totals.StabilityReduction, Is.EqualTo(stabilityGems == 0 ? 0f : Mathf.Min(0.75f, 1f - Mathf.Pow(0.75f, stabilityGems))).Within(0.0001f));
        }

        /// <summary>
        /// Both Weapon Sets hold the same plain weapon so either one is a valid active set (a set without an eligible weapon is reset to
        /// none); the Estabilidad gems sit only in the shield of Set B.
        /// </summary>
        private IEnumerator EquipWeaponsAndStabilityShieldInSetB(int stabilityGems, WeaponSetSlot activeSet)
        {
            Assert.That(_catalog.TryGetIndex(_shield.LootId, out int shieldIndex), Is.True);
            Assert.That(_catalog.TryGetIndex(_weapon.LootId, out int weaponIndex), Is.True);
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Shield, stabilityGems);
            yield return InSimulation(() =>
            {
                SetNetworked(_equipment, "WeaponSetAMainHandCatalogIndexPlusOne", weaponIndex + 1);
                SetNetworked(_equipment, "WeaponSetBMainHandCatalogIndexPlusOne", weaponIndex + 1);
                SetNetworked(_equipment, "WeaponSetBOffHandCatalogIndexPlusOne", shieldIndex + 1);
                SetNetworked(_equipment, "WeaponSetBOffHandModifiers", record);
                SetNetworked(_equipment, "ActiveWeaponSetSlotValue", (int)activeSet);
                SetNetworked(_equipment, nameof(PlayerWeaponEquipmentNetworkController.EquipmentRevision), _equipment.EquipmentRevision + 1);
            });
            yield return WaitTicks(3);
        }

        private IEnumerator SetActiveSet(WeaponSetSlot activeSet)
        {
            yield return InSimulation(() =>
            {
                SetNetworked(_equipment, "ActiveWeaponSetSlotValue", (int)activeSet);
                SetNetworked(_equipment, nameof(PlayerWeaponEquipmentNetworkController.EquipmentRevision), _equipment.EquipmentRevision + 1);
            });
            yield return WaitTicks(3);
        }

        private EquipmentUnitNetworkData Record(GemSocketPieceKind kind, int stabilityGems)
        {
            var sockets = new List<WeaponGemSocket>();
            for (int index = 0; index < stabilityGems; index++)
            {
                Assert.That(WeaponGemSocket.TryCreateOccupied(_stability.LootId, out WeaponGemSocket socket, out string socketError), Is.True, socketError);
                sockets.Add(socket);
            }

            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string setError), Is.True, setError);
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, 0, _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private IEnumerator Begin(bool withParticipant = false)
        {
            _stability = AssetDatabase.LoadAssetAtPath<LootDefinition>(StabilityGemPath);
            _shield = AssetDatabase.LoadAssetAtPath<LootDefinition>(ShieldPath);
            _weapon = AssetDatabase.LoadAssetAtPath<LootDefinition>(WeaponPath);
            Assert.That(_stability, Is.Not.Null, StabilityGemPath);
            Assert.That(_shield, Is.Not.Null, ShieldPath);
            Assert.That(_weapon, Is.Not.Null, WeaponPath);
            _armor = EquipmentTestContent.CreateArmorDefinition("t346_t2_armor", LootCategory.Armor);
            _catalog = EquipmentTestContent.CreateCatalog(_armor, _shield, _weapon, _stability);

            var runnerObject = new GameObject("GemStabilityKnockbackTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"gem-stability-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            NetworkObject participant = withParticipant ? SpawnParticipant() : null;
            var spawned = participant == null
                ? _runner.Spawn(LoadPrefab(PlayerPrefabGuid), Vector3.zero, Quaternion.identity)
                : _runner.Spawn(LoadPrefab(PlayerPrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                    onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, spawned);
            Assert.That(spawned.HasStateAuthority, Is.True);
            _player = spawned.GetComponent<PlayerCharacter>();
            _movement = spawned.GetComponent<PlayerMovementNetworkController>();
            _equipment = spawned.GetComponent<PlayerWeaponEquipmentNetworkController>();
            SetField(spawned.GetComponent<PlayerDownedStateNetworkController>(), "_downedDrainPerSecond", 0f);
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            _config = (KnockbackCurveConfig)typeof(PlayerMovementNetworkController).GetField(
                "_knockbackCurveConfig", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_movement);
            Assert.That(_config, Is.Not.Null);
            Assert.That(Distance(EffectivePower), Is.GreaterThan(1f), "The curve must leave a distance wide enough to tell the factors apart.");
            Physics2D.SyncTransforms();
        }

        /// <summary>A Raid participant whose Strength satisfies the wand's attribute requirements.</summary>
        private NetworkObject SpawnParticipant()
        {
            Assert.That(CharacterAttributeState.TryCreate(5, 5, 10, 5, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participantId), Is.True);
            return _runner.Spawn(LoadPrefab(ParticipantPrefabGuid), Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    "gem-stability-test-profile", participantId, attributes, ExperienceCurve.InitialLevel, 0, "gem-stability-test-generation"));
        }

        private NetworkObject LoadPrefab(string guid)
        {
            var id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            return _runner.Config.PrefabTable.Load(id, true);
        }

        private float Distance(float power)
        {
            Assert.That(_config.TryResolveProfile(power, _runner.DeltaTime, out float distance, out _), Is.True);
            return distance;
        }

        private int Duration(float power)
        {
            Assert.That(_config.TryResolveProfile(power, _runner.DeltaTime, out _, out int ticks), Is.True);
            return ticks;
        }

        private IEnumerator FinishTravel(float power)
        {
            yield return WaitTicks(Duration(power) + 2);
            Assert.That(_movement.IsKnockbackActive, Is.False);
        }

        private IEnumerator WaitTicks(int count)
        {
            int until = _runner.Tick.Raw + count;
            yield return WaitUntil(() => _runner.Tick.Raw >= until);
        }

        private IEnumerator InSimulation(Action operation)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestOperation(operation);
            yield return WaitUntil(() => _driver.CompletionSequence != previous);
        }

        private static IEnumerator WaitUntil(Func<bool> predicate)
        {
            float deadline = Time.realtimeSinceStartup + 20f;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "The expected simulation state was not reached.");
        }

        private static void SetField(object target, string name, object value)
        {
            var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(target, value);
        }

        private static void SetNetworked(object target, string name, object value) =>
            target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(target, value);
    }
}
#endif

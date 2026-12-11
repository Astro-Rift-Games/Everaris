#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Combat
{
    /// <summary>
    /// TASK-348 S3 and S4, the weapon side, through the real avatar on the State Authority: an imbued weapon hit reaches its target
    /// with the weapon's element and the target applies its own affinity and resistance. The swing goes through real hand
    /// input (the accept, release and consume of <c>PlayerCombatNetworkController</c>), not a direct <c>Execute</c>, so the hand path
    /// that rebuilds its parameters from the networked release is exercised. The melee target query and the resolver are wrapped by
    /// recording components on the avatar: the query names the target (no physics placement) and the resolver forwards to the real
    /// <see cref="DamageResolver"/>. Expected values come from the Doc 25 section 10 table and from the base damage the hit itself
    /// carried (30 for the Arming Sword, 28 for the Long Bow, asserted). Every test heals between hits.
    /// </summary>
    public sealed class ElementalWeaponHitPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string SpecterPrefabGuid = "35da693761f9d7244bac33c1559a3918";
        private const string Definitions = "Assets/Scriptable Objects/Loot/Definitions/";

        private NetworkRunner _runner;
        private PlayerEquipmentSimulationDriver _driver;
        private ExtractionProgressSimulationDriver _slotActionDriver;
        private SpecterStateSimulationDriver _specterDriver;
        private AttackInputDriver _input;

        private LootDefinition _sword;
        private LootDefinition _bow;
        private LootDefinition _helmet;
        private LootDefinitionCatalog _catalog;

        private sealed class Avatar
        {
            public NetworkObject Object;
            public PlayerWeaponEquipmentNetworkController Equipment;
            public PlayerLootReceiver Receiver;
            public PlayerCharacter Character;
            public PlayerCombatNetworkController Combat;
        }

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

        // ---- melee, through real hand input, against an enemy of each affinity ----

        [UnityTest]
        public IEnumerator AnImbuedSwordSwing_AppliesTheElementalPartOfTheEnemyAffinity_ThroughTheHandPath()
        {
            Avatar attacker = null;
            yield return StartWorld(a => attacker = a);
            EquipmentUnitNetworkData fireSword = WeaponRecord(_sword, ImbueElement.Fire);
            yield return EquipUnit(attacker, _sword, fireSword, EquipmentSlot.WeaponSetAMainHand);
            EnemyCharacter enemy = SpawnStillEnemy(new Vector3(2f, 0f, 0f));
            (SpyResolver spy, StubQuery query) = InstallMeleeSpies(attacker);
            query.TargetId = enemy.Id;

            // The imbuing adds nothing: the 30 hit is scaled whole by the affinity. Normal x1 = 30, Vulnerable x2 = 60, Resistant x0.5 = 15,
            // Immune x0 = 0 (accepted, nothing taken).
            ElementalAffinity[] affinities =
                { ElementalAffinity.Normal, ElementalAffinity.Vulnerable, ElementalAffinity.Resistant, ElementalAffinity.Immune };
            float[] expectedDamage = { 30f, 60f, 15f, 0f };
            for (int index = 0; index < affinities.Length; index++)
            {
                SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(affinities[index], default, default, default));
                Heal(enemy);
                float before = enemy.Health;

                yield return Swing(attacker, spy, EquipmentSlot.WeaponSetAMainHand);

                Assert.That(Mathf.RoundToInt(spy.LastRequest.Amount), Is.EqualTo(30), "Precondition: the Arming Sword hit, imbued or not, is its 30 base damage.");
                Assert.That(spy.LastRequest.ElementalElement, Is.EqualTo(ImbueElement.Fire), affinities[index].ToString());
                Assert.That(spy.LastResult.IsApplied, Is.True, affinities[index].ToString());
                Assert.That(spy.LastResult.AppliedDamage, Is.EqualTo(expectedDamage[index]), affinities[index].ToString());
                Assert.That(before - enemy.Health, Is.EqualTo(expectedDamage[index]), affinities[index].ToString());
            }
        }

        [UnityTest]
        public IEnumerator AnUnimbuedSwordSwing_DealsExactlyThePreviousDamage()
        {
            Avatar attacker = null;
            yield return StartWorld(a => attacker = a);
            yield return SyncInventory(attacker, new[] { new LootEntry(_sword.LootId, 1) });
            yield return EquipPlain(attacker, _sword, EquipmentSlot.WeaponSetAMainHand);
            EnemyCharacter enemy = SpawnStillEnemy(new Vector3(2f, 0f, 0f));
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable));
            (SpyResolver spy, StubQuery query) = InstallMeleeSpies(attacker);
            query.TargetId = enemy.Id;
            float before = enemy.Health;

            yield return Swing(attacker, spy, EquipmentSlot.WeaponSetAMainHand);

            Assert.That(spy.LastRequest.HasElementalComponent, Is.False);
            Assert.That(spy.LastRequest.Amount, Is.EqualTo(30f));
            Assert.That(spy.LastResult.AppliedDamage, Is.EqualTo(30f), "S5: not even a Vulnerable affinity touches a plain hit.");
            Assert.That(before - enemy.Health, Is.EqualTo(30f));
        }

        [UnityTest]
        public IEnumerator AnImbuedSwordSwing_AgainstAPlayerWithResistance_AppliesTheResistedElementalPart_AndNoAffinity()
        {
            Avatar attacker = null;
            yield return StartWorld(a => attacker = a);
            Avatar victim = SpawnAvatar(2, false);
            ConfigureAvatar(victim);
            yield return SyncInventory(victim, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fireSword = WeaponRecord(_sword, ImbueElement.Fire);
            yield return EquipUnit(attacker, _sword, fireSword, EquipmentSlot.WeaponSetAMainHand);
            EquipmentUnitNetworkData fireHelmet = PieceRecord(GemSocketPieceKind.Helmet, ImbueElement.Fire);
            // The equip request is an input-authority request, so the victim holds the authority of the local player while it
            // equips. The release afterwards is best effort: whether or not it takes effect, the victim cannot interfere, because the
            // input driver only sets input while PrimaryHeld, input is delivered per player (a victim that still shares the authority
            // reads the same buttons) and an avatar with no weapon equipped starts no attack. The guards below pin that.
            yield return GrantInputAuthority(victim, _runner.LocalPlayer);
            yield return EquipUnit(victim, _helmet, fireHelmet, EquipmentSlot.Helmet);
            yield return TryReleaseInputAuthority(victim);
            Assert.That(victim.Equipment.TryGetElementalResistance(ImbueElement.Fire, out float resistance), Is.True);
            Assert.That(resistance, Is.EqualTo(0.15f).Within(0.0001f), "A defensive imbuing is a fixed 15% (S4).");
            Assert.That(victim.Receiver.OccupiedSlotCount, Is.Zero, "The helmet left the empty backpack: the resistance comes only from the equipped piece.");
            Assert.That(victim.Equipment.IsSlotOccupied(EquipmentSlot.Helmet), Is.True);
            foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
                if (slot != EquipmentSlot.Helmet)
                    Assert.That(victim.Equipment.IsSlotOccupied(slot), Is.False, $"The victim wears nothing else: {slot}.");
            Assert.That(_input.PrimaryHeld, Is.False, "No input is held while the victim could still share the authority.");
            (SpyResolver spy, StubQuery query) = InstallMeleeSpies(attacker);
            query.TargetId = victim.Character.Id;
            // Not teammates: the hit is ordinary PvP damage, with no innate affinity on the target.
            DamageResolver resolver = attacker.Object.GetComponent<DamageResolver>();
            resolver.TryAreInitialTeammates = (PlayerCharacter _, PlayerCharacter _, out bool allies) =>
            {
                allies = false;
                return true;
            };
            resolver.FriendlyFireEnabled = () => false;
            float before = victim.Character.Health;
            float attackerBefore = attacker.Character.Health;

            yield return Swing(attacker, spy, EquipmentSlot.WeaponSetAMainHand);

            // The victim, weaponless, neither attacked nor was driven by the shared input, and it did not hurt the attacker.
            Assert.That(victim.Combat.IsExecutingWeaponAttack, Is.False);
            Assert.That(victim.Combat.HasPendingAttackRelease, Is.False);
            Assert.That(attacker.Character.Health, Is.EqualTo(attackerBefore), "The attacker's health is unchanged.");

            // No affinity on a player (PvP, x1); the Fire resistance of the helmet reduces the whole hit first: 30 x 0.85 = 25.5, and the
            // helmet defends that once (10 physical, constant 100): floor(25.5 x 100 / 110) = floor(23.18) = 23. The plain hit would be 27.
            Assert.That(spy.LastResult.IsApplied, Is.True, spy.LastResult.FailureReason.ToString());
            Assert.That(spy.LastResult.AppliedDamage, Is.EqualTo(23f).Within(0.001f));
            Assert.That(before - victim.Character.Health, Is.EqualTo(23f).Within(0.001f));
        }

        // ---- the projectile ----

        [UnityTest]
        public IEnumerator AnImbuedBowShot_CarriesItsImbuingFromFireToImpact_AndTheEnemyTakesTheElementalPart()
        {
            Avatar shooter = null;
            yield return StartWorld(a => shooter = a);
            yield return SyncInventory(shooter, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fireBow = WeaponRecord(_bow, ImbueElement.Fire);
            yield return EquipUnit(shooter, _bow, fireBow, EquipmentSlot.WeaponSetAMainHand);
            EnemyCharacter enemy = SpawnStillEnemy(new Vector3(4f, 0f, 0f));
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(ElementalAffinity.Vulnerable, default, default, default));
            SpyProjectileSpawner spy = InstallProjectileSpy(shooter);
            float before = enemy.Health;

            _input.Aim = new Vector2(10f, 0f);
            _input.PrimaryHeld = true;
            yield return WaitUntilRealtime(() => spy.Count > 0, () => "The bow never fired.");
            _input.PrimaryHeld = false;

            Assert.That(spy.LastRequest.ElementalElement, Is.EqualTo(ImbueElement.Fire));
            Assert.That(spy.LastProjectile, Is.Not.Null, "The projectile was spawned inside the call.");
            Assert.That(spy.LastElement, Is.EqualTo(ImbueElement.Fire), "Committed at fire time (captured at spawn, while it was alive).");

            // The shooter loses the imbued weapon in flight (or not yet, depending on timing): the shot keeps what it was fired with.
            shooter.Equipment.TryRequestUnequip(EquipmentSlot.WeaponSetAMainHand);
            yield return WaitUntilRealtime(() => enemy.Health < before, () => "The projectile never hit the enemy.", 15f);

            Assert.That(Mathf.RoundToInt(spy.LastRequest.Damage), Is.EqualTo(28), "Precondition: the Long Bow hit is its 28 base damage.");
            Assert.That(before - enemy.Health, Is.EqualTo(56f), "Vulnerable x2 on the whole 28 shot.");
        }

        [UnityTest]
        public IEnumerator AnUnimbuedBowShot_DealsExactlyThePreviousDamage()
        {
            Avatar shooter = null;
            yield return StartWorld(a => shooter = a);
            yield return SyncInventory(shooter, new[] { new LootEntry(_bow.LootId, 1) });
            yield return EquipPlain(shooter, _bow, EquipmentSlot.WeaponSetAMainHand);
            EnemyCharacter enemy = SpawnStillEnemy(new Vector3(4f, 0f, 0f));
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable, ElementalAffinity.Vulnerable));
            SpyProjectileSpawner spy = InstallProjectileSpy(shooter);
            float before = enemy.Health;

            _input.Aim = new Vector2(10f, 0f);
            _input.PrimaryHeld = true;
            yield return WaitUntilRealtime(() => spy.Count > 0, () => "The bow never fired.");
            _input.PrimaryHeld = false;
            // Read while the projectile is alive: a networked property of a despawned projectile cannot be read.
            Assert.That(spy.LastRequest.HasElementalComponent, Is.False);
            Assert.That(spy.LastElement, Is.EqualTo(ImbueElement.None), "The shot carries no elemental part.");
            Assert.That(spy.LastHit, Is.Not.Null, "The impact of the shot is recorded through its own resolver.");

            yield return WaitUntilRealtime(() => enemy.Health < before, () => "The projectile never hit the enemy.", 15f);

            // Every affinity is Vulnerable, so any elemental part would show here as more than the 28 base damage.
            Assert.That(Mathf.RoundToInt(spy.LastRequest.Damage), Is.EqualTo(28), "Precondition: the Long Bow hit is its 28 base damage.");
            Assert.That(spy.LastHit.LastRequest.HasElementalComponent, Is.False);
            Assert.That(spy.LastHit.LastResult.IsApplied, Is.True, spy.LastHit.LastResult.FailureReason.ToString());
            Assert.That(spy.LastHit.LastResult.AppliedDamage, Is.EqualTo(28f));
            Assert.That(before - enemy.Health, Is.EqualTo(28f));
            Assert.That(enemy.Health, Is.EqualTo(before - 28f), "The remaining health is the previous one minus exactly 28.");
        }

        // ---- Host Migration: the state copy restores every new networked field ----

        [UnityTest]
        public IEnumerator TheProjectile_KeepsItsImbuing_ThroughTheStateCopy()
        {
            Avatar shooter = null;
            yield return StartWorld(a => shooter = a);
            RangedAttackConfig config = AssetDatabase.LoadAssetAtPath<RangedAttackConfig>("Assets/Scriptable Objects/RangePlayerAttackConfig.asset");
            Assert.That(config, Is.Not.Null);
            var spawner = shooter.Object.GetComponent<FusionProjectileSpawner>();
            Assert.That(spawner.TryConfigure(config), Is.True);

            // Slow and long-lived, so it is still in flight when the copy is read.
            NetworkProjectile imbued = null;
            NetworkProjectile plain = null;
            yield return InSlotSimulation(() => Assert.That(spawner.Spawn(StillShot(shooter, ImbueElement.Lightning, config)).WasSpawned, Is.True));
            imbued = LatestProjectile();
            yield return InSlotSimulation(() => Assert.That(spawner.Spawn(StillShot(shooter, ImbueElement.None, config)).WasSpawned, Is.True));
            plain = LatestProjectile(imbued);

            Assert.That(imbued.ElementalElement, Is.EqualTo(ImbueElement.Lightning));
            Assert.That(plain.ElementalElement, Is.EqualTo(ImbueElement.None));

            // Fusion restores a migrated object by CopyStateFrom before Spawned(): copy the plain one onto a third, then the imbued one.
            yield return InSlotSimulation(() => Assert.That(spawner.Spawn(StillShot(shooter, ImbueElement.None, config)).WasSpawned, Is.True));
            NetworkProjectile restored = LatestProjectile(imbued, plain);
            Assert.That(restored.ElementalElement, Is.EqualTo(ImbueElement.None), "Control: not copied yet.");

            yield return InSlotSimulation(() => restored.CopyStateFrom(imbued));

            Assert.That(restored.ElementalElement, Is.EqualTo(ImbueElement.Lightning));
        }

        [UnityTest]
        public IEnumerator TheReleaseSnapshots_KeepTheImbuing_ThroughTheStateCopy()
        {
            Avatar source = null;
            yield return StartWorld(a => source = a);
            Avatar restored = SpawnAvatar(2, false);
            var swing = new AttackRequest(source.Character.Id, Vector2.zero, Vector2.right, 100);
            RangedAttackConfig config = AssetDatabase.LoadAssetAtPath<RangedAttackConfig>("Assets/Scriptable Objects/RangePlayerAttackConfig.asset");
            var imbued = new AttackExecutionParameters(30f, DamageType.Physical, 0.5f, 6f, 1f, 0.1f,
                imbueElement: ImbueElement.Toxic);
            MeleeAttackRelease melee = default;
            RangedAttackRelease ranged = default;
            Assert.That(melee.TryAccept(swing, imbued, 1, 0.02f), Is.True);
            Assert.That(ranged.TryAccept(swing, config, imbued, 0.02f), Is.True);

            PropertyInfo pendingMelee = typeof(PlayerCombatNetworkController).GetProperty("PendingMeleeRelease", BindingFlags.Instance | BindingFlags.NonPublic);
            PropertyInfo pendingRanged = typeof(PlayerCombatNetworkController).GetProperty("PendingRangedRelease", BindingFlags.Instance | BindingFlags.NonPublic);
            PropertyInfo handAttacks = typeof(PlayerCombatNetworkController).GetProperty("HandAttacks", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(pendingMelee, Is.Not.Null);
            Assert.That(pendingRanged, Is.Not.Null);
            Assert.That(handAttacks, Is.Not.Null);
            pendingMelee.SetValue(source.Combat, melee);
            pendingRanged.SetValue(source.Combat, ranged);
            var sourceHands = (NetworkArray<WeaponHandAttackState>)handAttacks.GetValue(source.Combat);
            WeaponHandAttackState hand = sourceHands[2];
            hand.Melee = melee;
            hand.Ranged = ranged;
            sourceHands.Set(2, hand);

            Assert.That(((MeleeAttackRelease)pendingMelee.GetValue(restored.Combat)).ElementalElement, Is.EqualTo(ImbueElement.None), "Control: not copied yet.");
            yield return InSlotSimulation(() => restored.Combat.CopyStateFrom(source.Combat));

            var copiedMelee = (MeleeAttackRelease)pendingMelee.GetValue(restored.Combat);
            var copiedRanged = (RangedAttackRelease)pendingRanged.GetValue(restored.Combat);
            var copiedHands = (NetworkArray<WeaponHandAttackState>)handAttacks.GetValue(restored.Combat);
            Assert.That(copiedMelee.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(copiedRanged.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(copiedHands[2].Melee.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(copiedHands[2].Ranged.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(copiedMelee.ExecutionParameters.ImbueElement, Is.EqualTo(ImbueElement.Toxic), "A restored swing rebuilds its parameters with the imbuing.");
        }

        // ---- A4 at ApplyDamage level: a Specter ----

        [UnityTest]
        public IEnumerator AnImbuedHitOnASpecter_KeepsItsStateImmunity_BecauseTheHitKeepsItsDamageType()
        {
            LogAssert.ignoreFailingMessages = true;
            yield return StartRunner(withSpecterDriver: true);
            NetworkObject spawned = _runner.Spawn(LoadPrefab(SpecterPrefabGuid), Vector3.zero, Quaternion.identity);
            var specter = spawned.GetComponent<SpecterAIController>();
            var enemy = spawned.GetComponent<EnemyCharacter>();
            Assert.That(specter, Is.Not.Null);
            Assert.That(enemy, Is.Not.Null);
            // Keep the AI still: only the driver moves the state.
            specter.enabled = false;
            _specterDriver.Target = specter;
            Assert.That(enemy.Health, Is.GreaterThan(40f), "Precondition: the hits below total at most 40.");
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(ElementalAffinity.Vulnerable, default, default, default));

            // Incorporeal (Persecucion): the physical hit passes through, whatever the element and the Vulnerable affinity of the Specter.
            yield return MoveTo(specter, SpecterStateType.Persecucion);
            float before = enemy.Health;
            DamageResult immune = enemy.ApplyDamage(Hit(enemy, 20f, DamageType.Physical, ImbueElement.Fire));
            Assert.That(immune.IsApplied, Is.True, immune.FailureReason.ToString());
            Assert.That(immune.AppliedDamage, Is.Zero);
            Assert.That(enemy.Health, Is.EqualTo(before));

            // Manifested (Canalizacion): the hit is still physical and lands, scaled by the Vulnerable affinity: 20 x 2 = 40.
            yield return MoveTo(specter, SpecterStateType.Canalizacion);
            DamageResult vulnerable = enemy.ApplyDamage(Hit(enemy, 20f, DamageType.Physical, ImbueElement.Fire));
            Assert.That(vulnerable.IsApplied, Is.True, vulnerable.FailureReason.ToString());
            Assert.That(vulnerable.AppliedDamage, Is.EqualTo(40f));
            Assert.That(enemy.Health, Is.EqualTo(before - 40f));

            // An element the Specter has no affinity for leaves the hit as it was.
            Heal(enemy);
            DamageResult normal = enemy.ApplyDamage(Hit(enemy, 20f, DamageType.Physical, ImbueElement.Ice));
            Assert.That(normal.AppliedDamage, Is.EqualTo(20f));
        }

        // ---- scope: only the active Weapon Set contributes its imbuing ----

        [UnityTest]
        public IEnumerator OnlyTheActiveWeaponSet_ContributesItsImbuing_ToTheHit()
        {
            Avatar attacker = null;
            yield return StartWorld(a => attacker = a);
            yield return SyncInventory(attacker, new[] { new LootEntry(_sword.LootId, 1) });
            // The plain sword in Set A becomes the active set; the imbued one waits in Set B.
            yield return EquipPlain(attacker, _sword, EquipmentSlot.WeaponSetAMainHand);
            EquipmentUnitNetworkData fireSword = WeaponRecord(_sword, ImbueElement.Fire);
            yield return EquipUnit(attacker, _sword, fireSword, EquipmentSlot.WeaponSetBMainHand);
            Assert.That(attacker.Equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA), "Precondition: Set A is active, Set B is not.");
            EnemyCharacter enemy = SpawnStillEnemy(new Vector3(2f, 0f, 0f));
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(ElementalAffinity.Vulnerable, default, default, default));
            (SpyResolver spy, StubQuery query) = InstallMeleeSpies(attacker);
            query.TargetId = enemy.Id;
            float before = enemy.Health;

            yield return Swing(attacker, spy, EquipmentSlot.WeaponSetAMainHand);

            Assert.That(spy.LastRequest.HasElementalComponent, Is.False, "The imbued sword of the inactive set gives the active hit no element.");
            Assert.That(before - enemy.Health, Is.EqualTo(30f), "A Vulnerable enemy would have taken 60 from an imbued hit.");
        }

        private IEnumerator MoveTo(SpecterAIController specter, SpecterStateType state)
        {
            _specterDriver.Request(state);
            yield return WaitUntil(() => !_specterDriver.IsRequested && specter.CurrentState == state, $"The Specter never reached {state}.");
        }

        // ---- fixture ----

        private IEnumerator StartWorld(Action<Avatar> attacker)
        {
            // The player prefab logs missing dependencies for systems this fixture does not host.
            LogAssert.ignoreFailingMessages = true;
            yield return StartRunner(withSpecterDriver: false);
            _sword = Load<LootDefinition>("ArmingSword");
            _bow = Load<LootDefinition>("LongBow");
            _helmet = EquipmentTestContent.CreateArmorDefinition(
                "test_helmet", LootCategory.Helmet, 10, 1, MaximumResourceType.Health, 20);
            _catalog = EquipmentTestContent.CreateCatalog(_sword, _bow, _helmet);
            Avatar avatar = SpawnAvatar(1, true);
            ConfigureAvatar(avatar);
            _input = _runner.gameObject.AddComponent<AttackInputDriver>();
            _runner.AddCallbacks(_input);
            attacker(avatar);
            yield return SyncInventory(avatar, Array.Empty<LootEntry>());
        }

        private void ConfigureAvatar(Avatar avatar)
        {
            EquipmentTestContent.SetField(avatar.Equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(avatar.Receiver, "_lootCatalog", _catalog);
        }

        private IEnumerator StartRunner(bool withSpecterDriver)
        {
            var runnerObject = new GameObject("ElementalWeaponHitTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            Assert.That(runnerObject.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner,
                default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);
            _driver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _slotActionDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            if (withSpecterDriver) _specterDriver = runnerObject.AddComponent<SpecterStateSimulationDriver>();
            _runner.ProvideInput = true;

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"elemental-weapon-hit-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });

            while (!start.IsCompleted)
            {
                yield return null;
            }

            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private Avatar SpawnAvatar(int number, bool inputAuthority)
        {
            Assert.That(CharacterAttributeState.TryCreate(5, 5, 10, 10, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            RaidParticipantId.TryCreate(number, out RaidParticipantId participantId);
            NetworkObject participant = _runner.Spawn(
                LoadPrefab(ParticipantPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        $"elemental-weapon-hit-profile-{number}",
                        participantId,
                        attributes,
                        ExperienceCurve.InitialLevel,
                        0,
                        "elemental-weapon-hit-generation"));
            NetworkObject player = _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority ? _runner.LocalPlayer : PlayerRef.None,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));
            var avatar = new Avatar
            {
                Object = player,
                Equipment = player.GetComponent<PlayerWeaponEquipmentNetworkController>(),
                Receiver = player.GetComponent<PlayerLootReceiver>(),
                Character = player.GetComponent<PlayerCharacter>(),
                Combat = player.GetComponent<PlayerCombatNetworkController>()
            };
            Assert.That(avatar.Equipment, Is.Not.Null);
            Assert.That(avatar.Receiver, Is.Not.Null);
            Assert.That(avatar.Character, Is.Not.Null);
            Assert.That(avatar.Combat, Is.Not.Null);
            Assert.That(avatar.Equipment.HasStateAuthority, Is.True);
            return avatar;
        }

        private static T Load<T>(string name) where T : Object
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>($"{Definitions}{name}.asset");
            Assert.That(asset, Is.Not.Null, name);
            return asset;
        }

        private NetworkObject LoadPrefab(string prefabGuid)
        {
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid));
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, prefabGuid);
            return prefab;
        }

        private EnemyCharacter SpawnStillEnemy(Vector3 position)
        {
            NetworkObject slime = _runner.Spawn(LoadPrefab(GreenSlimePrefabGuid), position, Quaternion.identity);
            Assert.That(slime, Is.Not.Null);
            foreach (MonoBehaviour behaviour in slime.GetComponents<MonoBehaviour>())
                if (behaviour is EnemyMovementAIController || behaviour is EnemyCombatAIController || behaviour is EnemyFSM)
                    behaviour.enabled = false;
            var enemy = slime.GetComponent<EnemyCharacter>();
            Assert.That(enemy.Health, Is.GreaterThan(60f), "Precondition: the hits below total at most 38.");
            return enemy;
        }

        private static void Heal(EnemyCharacter enemy) => enemy.ApplyHealing(new HealRequest(100000f));

        private static DamageRequest Hit(EnemyCharacter enemy, float amount, DamageType type, ImbueElement element) =>
            new(new EntityId(-1), enemy.Id, amount, type, Vector2.right, enemy.transform.position, 1,
                elementalElement: element);

        // ---- records and equipment ----

        private EquipmentUnitNetworkData WeaponRecord(LootDefinition weapon, ImbueElement element)
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, weapon.WeaponDefinition.NaturalScalingAttribute, default,
                new EquipmentImbue(element), out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, weapon.WeaponDefinition.NaturalScalingAttribute, _catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, ImbueElement element)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, default, 0, new EquipmentImbue(element), _catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private IEnumerator EquipUnit(Avatar avatar, LootDefinition definition, EquipmentUnitNetworkData record, EquipmentSlot slot)
        {
            yield return ReceiveUnit(avatar, definition, record);
            yield return EquipFromBackpack(avatar, definition, slot, FindUnitSlot(avatar, definition, record));
        }

        private IEnumerator GrantInputAuthority(Avatar avatar, PlayerRef player)
        {
            avatar.Object.AssignInputAuthority(player);
            yield return WaitUntil(() => avatar.Equipment.HasInputAuthority,
                $"The input authority of the avatar never became {player}.");
        }

        /// <summary>Test hygiene only: it never fails the test, whether or not Fusion removes the authority within a few frames.</summary>
        private IEnumerator TryReleaseInputAuthority(Avatar avatar)
        {
            try
            {
                avatar.Object.RemoveInputAuthority();
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"The input authority could not be removed (the test does not depend on it): {exception.Message}");
            }

            for (int frame = 0; frame < 30 && avatar.Equipment.HasInputAuthority; frame++)
                yield return null;
        }

        private IEnumerator SyncInventory(Avatar avatar, IReadOnlyList<LootEntry> items)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestForceSyncLoadout(avatar.Receiver, items);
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

        private IEnumerator ReceiveUnit(Avatar avatar, LootDefinition definition, EquipmentUnitNetworkData record)
        {
            yield return InSlotSimulation(() =>
                Assert.That(avatar.Receiver.TryReceiveEquipmentUnit(definition.LootId, RaidLootOrigin.Dungeon, record,
                    out LootTransferFailureReason failure), Is.True, failure.ToString()));
        }

        private int FindUnitSlot(Avatar avatar, LootDefinition definition, EquipmentUnitNetworkData record)
        {
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                if (avatar.Receiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
                    _catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition held) && held == definition &&
                    avatar.Receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData current) && current.Equals(record))
                    return index;
            Assert.Fail($"No Inventory slot holds the requested {definition.Id} record.");
            return -1;
        }

        private IEnumerator EquipFromBackpack(Avatar avatar, LootDefinition definition, EquipmentSlot target, int sourceSlot)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            avatar.Equipment.EquipRequestResolved += OnResolved;
            try
            {
                yield return InSlotSimulation(() =>
                    Assert.That(avatar.Equipment.TryRequestEquip(definition.LootId, target, sourceSlot, avatar.Receiver.Revision), Is.True));
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    $"The addressed equip of {definition.Id} never resolved.");
            }
            finally
            {
                avatar.Equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} into {target}.");
        }

        private IEnumerator EquipPlain(Avatar avatar, LootDefinition definition, EquipmentSlot target)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            avatar.Equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(avatar.Equipment.TryRequestEquip(definition.LootId, target), Is.True);
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    $"The equip of {definition.Id} never resolved.");
            }
            finally
            {
                avatar.Equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} into {target}.");
        }

        // ---- the swing and the recording components ----

        private (SpyResolver, StubQuery) InstallMeleeSpies(Avatar avatar)
        {
            var melee = avatar.Object.GetComponent<MeleeAttack>();
            var spy = avatar.Object.gameObject.AddComponent<SpyResolver>();
            spy.Real = avatar.Object.GetComponent<DamageResolver>();
            var query = avatar.Object.gameObject.AddComponent<StubQuery>();
            // The executor re-reads its dependencies from these sources every time the weapon controller reconfigures it.
            SetField(melee, "_damageResolverSource", spy);
            SetField(melee, "_damageResolver", spy);
            SetField(melee, "_targetQuerySource", query);
            SetField(melee, "_targetQuery", query);
            return (spy, query);
        }

        private SpyProjectileSpawner InstallProjectileSpy(Avatar avatar)
        {
            var spy = avatar.Object.gameObject.AddComponent<SpyProjectileSpawner>();
            spy.Real = avatar.Object.GetComponent<FusionProjectileSpawner>();
            SetField(avatar.Combat, "_releaseSpawner", spy);
            return spy;
        }

        private IEnumerator Swing(Avatar avatar, SpyResolver spy, EquipmentSlot slot)
        {
            int count = spy.Count;
            _input.Aim = new Vector2(10f, 0f);
            _input.PrimaryHeld = true;
            yield return WaitUntilRealtime(() => spy.Count > count, () => "The swing never resolved a hit.");
            _input.PrimaryHeld = false;
            yield return WaitUntilRealtime(() => !avatar.Combat.IsExecutingWeaponAttack && !avatar.Combat.HasPendingAttackRelease &&
                avatar.Combat.TryGetAttackStatus(slot, out PrimaryAttackStatus status) && status.IsAvailable,
                () => "The weapon never became ready again.", 15f);
        }

        private ProjectileSpawnRequest StillShot(Avatar owner, ImbueElement element, RangedAttackConfig config) =>
            new(owner.Character.Id, new Vector2(0f, 5f), Vector2.up, 10f, DamageType.Physical, 0.01f, 60f, 6f, _runner.Tick,
                projectilePrefab: config.ProjectilePrefab, impactLayerMask: config.ImpactLayerMask.value,
                elementalElement: element);

        private static NetworkProjectile LatestProjectile(params NetworkProjectile[] known)
        {
            var seen = new HashSet<NetworkProjectile>();
            foreach (NetworkProjectile projectile in known)
                if (projectile != null) seen.Add(projectile);
            foreach (NetworkProjectile projectile in Object.FindObjectsByType<NetworkProjectile>(FindObjectsSortMode.None))
                if (!seen.Contains(projectile)) return projectile;
            Assert.Fail("No new projectile was spawned.");
            return null;
        }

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

        private static IEnumerator WaitUntilRealtime(Func<bool> predicate, Func<string> failureMessage, float timeoutSeconds = 10f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage());
        }

        private sealed class StubQuery : MonoBehaviour, IAttackTargetQuery
        {
            public EntityId TargetId;

            public IReadOnlyList<AttackTarget> FindTargets(in AttackTargetQuery query) =>
                new[] { new AttackTarget(TargetId, query.Origin) };
        }

        private sealed class SpyResolver : MonoBehaviour, IDamageResolver
        {
            public DamageResolver Real;
            public int Count;
            public DamageRequest LastRequest;
            public DamageResult LastResult;

            public DamageResult Resolve(in DamageRequest request)
            {
                LastRequest = request;
                LastResult = Real.Resolve(request);
                Count++;
                return LastResult;
            }
        }

        private sealed class SpyProjectileSpawner : MonoBehaviour, IProjectileSpawner
        {
            public FusionProjectileSpawner Real;
            public int Count;
            public ProjectileSpawnRequest LastRequest;
            public NetworkProjectile LastProjectile;

            /// <summary>What the projectile carried when it was spawned, captured while it was alive.</summary>
            public ImbueElement LastElement;

            /// <summary>The impact of the last projectile, recorded through the resolver the projectile itself uses.</summary>
            public RecordingResolver LastHit;

            public ProjectileSpawnResult Spawn(in ProjectileSpawnRequest request)
            {
                LastRequest = request;
                var before = new HashSet<NetworkProjectile>(FindObjectsByType<NetworkProjectile>(FindObjectsSortMode.None));
                ProjectileSpawnResult result = Real.Spawn(request);
                foreach (NetworkProjectile projectile in FindObjectsByType<NetworkProjectile>(FindObjectsSortMode.None))
                {
                    if (before.Contains(projectile)) continue;
                    LastProjectile = projectile;
                    LastElement = projectile.ElementalElement;
                    FieldInfo field = typeof(NetworkProjectile).GetField("_damageResolver", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.That(field, Is.Not.Null, "NetworkProjectile no longer has a _damageResolver field.");
                    var inner = (IDamageResolver)field.GetValue(projectile);
                    Assert.That(inner, Is.Not.Null, "The projectile has the resolver its impact goes through.");
                    LastHit = new RecordingResolver { Inner = inner };
                    projectile.SetRuntimeDependencies(LastHit);
                }
                Count++;
                return result;
            }
        }

        private sealed class RecordingResolver : IDamageResolver
        {
            public IDamageResolver Inner;
            public int Count;
            public DamageRequest LastRequest;
            public DamageResult LastResult;

            public DamageResult Resolve(in DamageRequest request)
            {
                LastRequest = request;
                LastResult = Inner.Resolve(request);
                Count++;
                return LastResult;
            }
        }

        private sealed class AttackInputDriver : NetworkRunnerCallbacksAdapter
        {
            public bool PrimaryHeld { get; set; }
            public Vector2 Aim { get; set; } = new Vector2(10, 0);

            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                PlayerNetworkInput playerInput = default;
                playerInput.Buttons.Set(PlayerInputButton.PrimaryAttack, PrimaryHeld);
                playerInput.AimWorldPosition = Aim;
                input.Set(playerInput);
            }
        }
    }
}
#endif

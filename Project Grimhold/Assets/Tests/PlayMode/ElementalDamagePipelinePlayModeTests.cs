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
    /// TASK-367 S1 to S5 through the real avatar and the real enemy, on the State Authority: an imbued weapon hit has no extra damage
    /// component. The target scales the whole hit by its affinity and its elemental resistance first, then the existing mitigation chain
    /// (defense, gem protection, shield, passive multiplier) runs once on that adjusted amount; the damage type never changes, and the
    /// same request without an imbuing applies exactly what it always did. The hit is a <see cref="DamageRequest"/> carrying an element,
    /// as the weapon wiring builds it (the defensive resistance is 15% per piece, a fixed value).
    /// The fixture mirrors <c>GemCombatEffectsPlayModeTests</c> (player) and <c>KillExperienceSourcePlayModeTests</c> (enemy).
    /// Hits stay well inside the player's Health; each test heals between hits.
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
        private LootDefinition _necklace;
        private LootDefinition _secondWeapon;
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

        // ---- the player: S1, the imbuing adds no damage ----

        [UnityTest]
        public IEnumerator AnImbuedHit_AgainstAPlayerWithoutResistance_DealsExactlyWhatThePlainHitDeals_FractionsIncluded()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());

            // No armor and no resistance: a player has no innate affinity (PvP included), so the multiplier is 1 and the hit is not touched.
            // 34.5 is a fractional hit: nothing in the imbued path may floor or round it.
            DamageResult plain = Apply(34.5f, ImbueElement.None);
            Heal();
            DamageResult fire = Apply(34.5f, ImbueElement.Fire);
            Heal();
            DamageResult toxic = Apply(34.5f, ImbueElement.Toxic);

            Assert.That(plain.AppliedDamage, Is.EqualTo(34.5f).Within(0.001f), "Precondition: the plain hit lands whole.");
            Assert.That(fire.AppliedDamage, Is.EqualTo(plain.AppliedDamage), "S1: Fire, no resistance, no extra component.");
            Assert.That(toxic.AppliedDamage, Is.EqualTo(plain.AppliedDamage));
            Assert.That(fire.IsFatal, Is.False);
        }

        [UnityTest]
        public IEnumerator AnImbuedHit_ThroughTheEquipmentDefense_AppliesTheDefenseOnce_LikeThePlainHit()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_helmet.LootId, 1) });
            yield return EquipPlain(_helmet, EquipmentSlot.Helmet);

            // The helmet defends 10 physical (constant 100): 40 -> floor(36.36) = 36, imbued or not: no x1 imbuing bypasses or doubles it.
            DamageResult plain = Apply(40f, ImbueElement.None);
            Heal();
            float full = _character.Health;
            DamageResult imbued = Apply(40f, ImbueElement.Fire);

            Assert.That(plain.AppliedDamage, Is.EqualTo(36f).Within(0.001f), "floor(40 x 100 / 110): the equipment defense alone.");
            Assert.That(imbued.AppliedDamage, Is.EqualTo(plain.AppliedDamage));
            Assert.That(imbued.RemainingHealth, Is.EqualTo(full - plain.AppliedDamage));
            Assert.That(imbued.IsFatal, Is.False);

            Heal();
            Assert.That(Apply(40f, DamageType.TrueDamage, ImbueElement.None).AppliedDamage, Is.EqualTo(40f).Within(0.001f), "True damage bypasses every layer.");
        }

        [UnityTest]
        public IEnumerator AnImbuedHitThatTheDefenseFullyMitigates_StaysFullyMitigated_AsThePlainHit()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_wallHelmet.LootId, 1) });
            yield return EquipPlain(_wallHelmet, EquipmentSlot.Helmet);

            // 1000 physical defense: 10 -> floor(10 x 100 / 1100) = 0 for the plain hit, and the imbuing no longer adds a component that lands anyway.
            Assert.That(Apply(10f, ImbueElement.None).AppliedDamage, Is.Zero, "Precondition: the plain hit is fully mitigated.");
            Heal();
            DamageResult imbued = Apply(10f, ImbueElement.Fire);

            Assert.That(imbued.IsApplied, Is.True);
            Assert.That(imbued.AppliedDamage, Is.Zero);
        }

        // ---- the player: S3, the resistance reduces the hit before the defense, and the defense applies once (A2, A3) ----

        [UnityTest]
        public IEnumerator AnImbuedArmorPiece_ResistsItsElementOnly_BeforeTheDefense_AndTheDefenseAppliesOnce()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fireHelmet = PieceRecord(GemSocketPieceKind.Helmet, ImbueElement.Fire);
            yield return ReceiveUnit(_helmet, fireHelmet);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, fireHelmet));
            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Fire, out float fire), Is.True);
            Assert.That(fire, Is.EqualTo(0.15f).Within(0.0001f), "A defensive imbuing is a fixed 15% (S4).");
            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Ice, out float ice), Is.True);
            Assert.That(ice, Is.Zero);

            // 50 physical through the 10-defense helmet (constant 100). Resistance first, defense once on the result:
            //   Fire: 50 x 0.85 = 42.5 -> floor(42.5 x 100 / 110) = floor(38.64) = 38.
            // The wrong orders and models each give another number: defense then resistance 45 x 0.85 = 38.25, the defense twice
            // floor(38 x 100 / 110) = 34, and the old additive component 45 + 5 = 50.
            DamageResult fireHit = Apply(50f, ImbueElement.Fire);
            Assert.That(fireHit.AppliedDamage, Is.EqualTo(38f).Within(0.001f));
            Heal();

            // Ice is not resisted by a Fire piece: the plain defended amount, floor(45.45) = 45.
            DamageResult iceHit = Apply(50f, ImbueElement.Ice);
            Assert.That(iceHit.AppliedDamage, Is.EqualTo(45f).Within(0.001f));
            Heal();
            Assert.That(Apply(50f, ImbueElement.None).AppliedDamage, Is.EqualTo(45f).Within(0.001f), "The plain twin.");
        }

        [UnityTest]
        public IEnumerator AnImbuedMagicalHit_StaysMagical_SoItMeetsTheMagicalDefense()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fireHelmet = PieceRecord(GemSocketPieceKind.Helmet, ImbueElement.Fire);
            yield return ReceiveUnit(_helmet, fireHelmet);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, fireHelmet));

            // The helmet has 1 magical defense (constant 100) and 10 physical. S4: the type of the hit does not change.
            //   Ice (unresisted): floor(50 x 100 / 101) = 49, the magical defense; the physical one would give 45, true damage 50.
            //   Fire: 42.5 -> floor(42.5 x 100 / 101) = floor(42.08) = 42.
            Assert.That(Apply(50f, DamageType.Magical, ImbueElement.Ice).AppliedDamage, Is.EqualTo(49f).Within(0.001f));
            Heal();
            Assert.That(Apply(50f, DamageType.Magical, ImbueElement.Fire).AppliedDamage, Is.EqualTo(42f).Within(0.001f));
            Heal();
            Assert.That(Apply(50f, DamageType.Magical, ImbueElement.None).AppliedDamage, Is.EqualTo(49f).Within(0.001f), "The plain twin.");
        }

        [UnityTest]
        public IEnumerator AShield_ResistsOnlyWhileItsWeaponSetIsTheActiveOne()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1) });
            // A shield alone never activates a Weapon Set: the weapon in the Main Hand makes Set A the active one.
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            EquipmentUnitNetworkData iceShield = PieceRecord(GemSocketPieceKind.Shield, ImbueElement.Ice);
            EquipmentUnitNetworkData toxicShield = PieceRecord(GemSocketPieceKind.Shield, ImbueElement.Toxic);
            yield return ReceiveUnit(_shield, iceShield);
            yield return ReceiveUnit(_shield, toxicShield);
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetAOffHand, FindUnitSlot(_shield, iceShield));
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetBOffHand, FindUnitSlot(_shield, toxicShield));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));

            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Ice, out float ice), Is.True);
            Assert.That(ice, Is.EqualTo(0.15f).Within(0.0001f), "The Set A shield is active.");
            Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Toxic, out float toxic), Is.True);
            Assert.That(toxic, Is.Zero, "The Set B shield is not.");

            // No armor and no block in progress, so the shield defends nothing else. Ice: 50 x 0.85 = 42.5; Toxic is not resisted: 50.
            float iceDamage = Apply(50f, ImbueElement.Ice).AppliedDamage;
            Heal();
            float toxicDamage = Apply(50f, ImbueElement.Toxic).AppliedDamage;
            Assert.That(iceDamage, Is.EqualTo(42.5f).Within(0.01f));
            Assert.That(toxicDamage, Is.EqualTo(50f).Within(0.001f));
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

        // ---- US-95 / TASK-369 T7 (S9 to S11): the imbued necklace through the real avatar ----

        [UnityTest]
        public IEnumerator AnImbuedNecklace_ResistsItsElementOnly_ForEveryElement_AndUnequippingItRemovesTheResistance()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());

            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                EquipmentUnitNetworkData record = PieceRecord(GemSocketPieceKind.Necklace, element);
                yield return ReceiveUnit(_necklace, record);
                yield return EquipFromBackpack(_necklace, EquipmentSlot.Necklace, FindUnitSlot(_necklace, record));
                Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.Necklace, out EquipmentUnitNetworkData worn), Is.True);
                Assert.That(worn, Is.EqualTo(record), $"{element}: the slot holds the unit record of the imbued necklace.");

                foreach (ImbueElement other in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
                {
                    Assert.That(_equipment.TryGetElementalResistance(other, out float resistance), Is.True);
                    Assert.That(resistance, other == element ? Is.EqualTo(0.15f).Within(0.0001f) : Is.EqualTo(0f), $"{element} necklace, {other}");
                }

                // The path the damage pipeline reads: no armor and no block, so a physical hit of 50 is resisted by 15% or lands whole.
                DamageResult resisted = Apply(50f, element);
                Heal();
                ImbueElement unrelated = element == ImbueElement.Fire ? ImbueElement.Ice : ImbueElement.Fire;
                DamageResult whole = Apply(50f, unrelated);
                Heal();
                Assert.That(resisted.AppliedDamage, Is.EqualTo(42.5f).Within(0.01f), $"{element}: 50 x 0.85");
                Assert.That(whole.AppliedDamage, Is.EqualTo(50f).Within(0.001f), $"{unrelated} is not resisted by a {element} necklace");

                yield return Unequip(EquipmentSlot.Necklace);
                Assert.That(_equipment.TryGetElementalResistance(element, out float removed), Is.True);
                Assert.That(removed, Is.Zero, $"{element}: unequipping the necklace takes the resistance away.");
                Assert.That(Apply(50f, element).AppliedDamage, Is.EqualTo(50f).Within(0.001f));
                Heal();
            }
        }

        [UnityTest]
        public IEnumerator ANecklaceAndAnArmorPiece_OfTheSameElement_StackMultiplicatively_AndTheDefenseAppliesOnce()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fireHelmet = PieceRecord(GemSocketPieceKind.Helmet, ImbueElement.Fire);
            EquipmentUnitNetworkData fireNecklace = PieceRecord(GemSocketPieceKind.Necklace, ImbueElement.Fire);
            yield return ReceiveUnit(_helmet, fireHelmet);
            yield return ReceiveUnit(_necklace, fireNecklace);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, fireHelmet));
            Assert.That(Resistance(ImbueElement.Fire), Is.EqualTo(0.15f).Within(0.0001f), "The helmet alone.");
            yield return EquipFromBackpack(_necklace, EquipmentSlot.Necklace, FindUnitSlot(_necklace, fireNecklace));

            float both = Resistance(ImbueElement.Fire);
            Assert.That(both, Is.EqualTo(1f - 0.85f * 0.85f).Within(0.0001f), "S10: 1 - 0.85^2 = 27.75%.");
            Assert.That(both, Is.LessThanOrEqualTo(0.75f));

            // True damage skips the defense but not the elemental multiplier: 50 x 0.85 x 0.85 = 36.125 (never 50 x 0.7 additive, nor 50 x 0.85 for one piece).
            Assert.That(Apply(50f, DamageType.TrueDamage, ImbueElement.Fire).AppliedDamage, Is.EqualTo(36.125f).Within(0.01f));
            Heal();
            // Physical through the 10-defense helmet (constant 100): resistance first, the defense once, floor(36.125 x 100 / 110) = 32.
            Assert.That(Apply(50f, ImbueElement.Fire).AppliedDamage, Is.EqualTo(32f).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator TheNecklaceResistance_NeverFollowsTheActiveWeaponSet_WhileTheShieldsOfTheSameSetUpDo()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1), new LootEntry(_secondWeapon.LootId, 1) });
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);
            yield return EquipPlain(_secondWeapon, EquipmentSlot.WeaponSetBMainHand);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            EquipmentUnitNetworkData iceNecklace = PieceRecord(GemSocketPieceKind.Necklace, ImbueElement.Ice);
            EquipmentUnitNetworkData toxicShield = PieceRecord(GemSocketPieceKind.Shield, ImbueElement.Toxic);
            EquipmentUnitNetworkData iceShield = PieceRecord(GemSocketPieceKind.Shield, ImbueElement.Ice);
            yield return ReceiveUnit(_necklace, iceNecklace);
            yield return ReceiveUnit(_shield, toxicShield);
            yield return ReceiveUnit(_shield, iceShield);
            yield return EquipFromBackpack(_necklace, EquipmentSlot.Necklace, FindUnitSlot(_necklace, iceNecklace));
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetAOffHand, FindUnitSlot(_shield, toxicShield));
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetBOffHand, FindUnitSlot(_shield, iceShield));

            Assert.That(Resistance(ImbueElement.Ice), Is.EqualTo(0.15f).Within(0.0001f), "Set A is active: the necklace only.");
            Assert.That(Resistance(ImbueElement.Toxic), Is.EqualTo(0.15f).Within(0.0001f), "The Set A shield is active.");

            yield return Unequip(EquipmentSlot.WeaponSetAMainHand);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetB));
            Assert.That(Resistance(ImbueElement.Ice), Is.EqualTo(1f - 0.85f * 0.85f).Within(0.0001f), "Set B is active: its shield adds to the necklace.");
            Assert.That(Resistance(ImbueElement.Toxic), Is.Zero, "The Set A shield followed its set out.");

            yield return Unequip(EquipmentSlot.WeaponSetBMainHand);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.None));
            Assert.That(Resistance(ImbueElement.Ice), Is.EqualTo(0.15f).Within(0.0001f), "No active set: the necklace alone, as always.");
            Assert.That(Resistance(ImbueElement.Toxic), Is.Zero);
        }

        private float Resistance(ImbueElement element)
        {
            Assert.That(_equipment.TryGetElementalResistance(element, out float resistance), Is.True);
            return resistance;
        }

        // ---- the player: friendly fire, fatal interception and the Downed path take the adjusted hit ----

        [UnityTest]
        public IEnumerator TheFriendlyFireClamp_StillKeepsOneHealth_OnAnImbuedHit()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            float health = _character.Health;

            DamageResult result = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health + 300f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick, isAllyDirectDamage: true,
                elementalElement: ImbueElement.Fire));

            Assert.That(result.IsApplied, Is.True, result.FailureReason.ToString());
            Assert.That(result.AppliedDamage, Is.EqualTo(health - 1f));
            Assert.That(_character.Health, Is.EqualTo(1f));
            Assert.That(result.IsFatal, Is.False, "An ally hit never defeats.");
        }

        [UnityTest]
        public IEnumerator AFatalImbuedHit_IsIntercepted_AndTheDownedReserveTakesTheResistedHit()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fireHelmet = PieceRecord(GemSocketPieceKind.Helmet, ImbueElement.Fire);
            yield return ReceiveUnit(_helmet, fireHelmet);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, fireHelmet));
            float health = _character.Health;

            // True damage bypasses the defense, not the elemental multiplier of the imbuing (production weapon hits are physical or magical,
            // so this is only a fixture to reach the Downed path with an exact number): Health + 50 resisted to 0.85 x is still fatal.
            DamageResult fatal = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health + 300f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick,
                elementalElement: ImbueElement.Fire));

            Assert.That(fatal.IsApplied, Is.True, fatal.FailureReason.ToString());
            Assert.That(fatal.IsFatal, Is.False, "The defeat was deferred to Downed.");
            Assert.That(fatal.AppliedDamage, Is.EqualTo(health));
            Assert.That(_character.IsDowned, Is.True);

            // Downed: the reserve takes the adjusted amount of the next hit, 20 x 0.85 = 17.
            DamageResult downed = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, 20f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick,
                elementalElement: ImbueElement.Fire));

            Assert.That(downed.IsApplied, Is.True, downed.FailureReason.ToString());
            Assert.That(downed.AppliedDamage, Is.EqualTo(17f).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator ThePlainTwins_OfTheClampTheInterceptionAndTheDownedReserve_ApplyWhatTheyAlwaysDid()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            float health = _character.Health;

            // Friendly-fire clamp: the same hit without an imbuing lands Health - 1.
            DamageResult ally = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health + 300f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick, isAllyDirectDamage: true));
            Assert.That(ally.IsApplied, Is.True, ally.FailureReason.ToString());
            Assert.That(ally.AppliedDamage, Is.EqualTo(health - 1f));
            Assert.That(ally.IsFatal, Is.False);
            Heal();

            // Fatal interception: Downed intercepts and the whole Health was applied.
            DamageResult fatal = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, health + 300f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick));
            Assert.That(fatal.IsApplied, Is.True, fatal.FailureReason.ToString());
            Assert.That(fatal.IsFatal, Is.False);
            Assert.That(fatal.AppliedDamage, Is.EqualTo(health));
            Assert.That(_character.IsDowned, Is.True);

            // Downed reserve: exactly the 10 of the hit.
            DamageResult downed = _character.ApplyDamage(new DamageRequest(new EntityId(-1), _character.Id, 10f,
                DamageType.TrueDamage, Vector2.right, _character.transform.position, _runner.Tick));
            Assert.That(downed.IsApplied, Is.True, downed.FailureReason.ToString());
            Assert.That(downed.AppliedDamage, Is.EqualTo(10f));
        }

        // ---- the enemy: S2, the affinity scales the whole hit before the mitigations ----

        [UnityTest]
        public IEnumerator AnEnemy_TakesTheWholeHitByItsAffinity_AndNormalByDefault()
        {
            yield return StartEnemyRunner();
            NetworkObject slime = SpawnEnemy(GreenSlimePrefabGuid, Vector3.zero);
            var enemy = slime.GetComponent<EnemyCharacter>();
            Assert.That(enemy.Health, Is.GreaterThan(60f), "Precondition: the hits below total at most 60.");

            // An untouched prefab reads Normal for every element (D5): the imbued hit deals what the plain one does. No physical defense on an enemy.
            DamageResult plain = ApplyToEnemy(enemy, 30f, ImbueElement.None);
            Heal(enemy);
            DamageResult normal = ApplyToEnemy(enemy, 30f, ImbueElement.Fire);
            Assert.That(plain.AppliedDamage, Is.EqualTo(30f), "Precondition: the plain hit.");
            Assert.That(normal.AppliedDamage, Is.EqualTo(30f), "S1: Normal x1, nothing added.");

            // S1 with a fractional hit on the enemy path too: 34.5 imbued deals exactly what 34.5 plain deals.
            Heal(enemy);
            DamageResult plainFraction = ApplyToEnemy(enemy, 34.5f, ImbueElement.None);
            Heal(enemy);
            DamageResult normalFraction = ApplyToEnemy(enemy, 34.5f, ImbueElement.Fire);
            Assert.That(plainFraction.AppliedDamage, Is.EqualTo(34.5f).Within(0.001f), "Precondition: the plain fractional hit lands whole.");
            Assert.That(normalFraction.AppliedDamage, Is.EqualTo(plainFraction.AppliedDamage));

            var profile = new ElementalAffinityProfile(
                ElementalAffinity.Vulnerable, ElementalAffinity.Resistant, ElementalAffinity.Immune, ElementalAffinity.Normal);
            SetField(enemy, "_elementalAffinity", profile);

            Heal(enemy);
            Assert.That(ApplyToEnemy(enemy, 30f, ImbueElement.Fire).AppliedDamage, Is.EqualTo(60f), "S2: Vulnerable x2 is the whole hit doubled.");
            Heal(enemy);
            Assert.That(ApplyToEnemy(enemy, 30f, ImbueElement.Ice).AppliedDamage, Is.EqualTo(15f), "S2: Resistant halves it.");
            Heal(enemy);
            Assert.That(ApplyToEnemy(enemy, 30f, ImbueElement.Toxic).AppliedDamage, Is.EqualTo(30f), "Normal x1");
            Heal(enemy);
            // A fractional hit keeps its fraction through the affinity: 31 x 0.5.
            Assert.That(ApplyToEnemy(enemy, 31f, ImbueElement.Ice).AppliedDamage, Is.EqualTo(15.5f).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator AnEnemyImmuneToTheElement_AcceptsTheHit_AndTakesNothing()
        {
            yield return StartEnemyRunner();
            NetworkObject slime = SpawnEnemy(GreenSlimePrefabGuid, Vector3.zero);
            var enemy = slime.GetComponent<EnemyCharacter>();
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(default, default, ElementalAffinity.Immune, default));
            float before = enemy.Health;

            DamageResult immune = ApplyToEnemy(enemy, 30f, ImbueElement.Lightning);

            Assert.That(immune.IsApplied, Is.True, "Immune x0 is an accepted, fully mitigated hit (D3).");
            Assert.That(immune.FailureReason, Is.EqualTo(DamageFailureReason.None));
            Assert.That(immune.AppliedDamage, Is.Zero);
            Assert.That(immune.IsFatal, Is.False);
            Assert.That(immune.RemainingHealth, Is.EqualTo(before));
            Assert.That(enemy.Health, Is.EqualTo(before));
        }

        [UnityTest]
        public IEnumerator AnEnemyHitWithoutAnImbuing_TakesExactlyThePreviousDamage_WhateverItsAffinity()
        {
            yield return StartEnemyRunner();
            NetworkObject slime = SpawnEnemy(GreenSlimePrefabGuid, Vector3.zero);
            var enemy = slime.GetComponent<EnemyCharacter>();
            SetField(enemy, "_elementalAffinity", new ElementalAffinityProfile(
                ElementalAffinity.Immune, ElementalAffinity.Immune, ElementalAffinity.Immune, ElementalAffinity.Immune));
            float before = enemy.Health;

            DamageResult result = ApplyToEnemy(enemy, 40f, ImbueElement.None);

            Assert.That(result.AppliedDamage, Is.EqualTo(40f), "S5: the affinity never touches a plain hit, not even an Immune one.");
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
            _necklace = Load<LootDefinition>("VitalityNecklace");
            _secondWeapon = Load<LootDefinition>("Rapier");
            _catalog = EquipmentTestContent.CreateCatalog(_weapon, _shield, _helmet, _wallHelmet, _necklace, _secondWeapon);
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
        private EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, ImbueElement element)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, default, 0, new EquipmentImbue(element), _catalog,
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

        private IEnumerator Unequip(EquipmentSlot slot)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(_equipment.TryRequestUnequip(slot), Is.True, $"The unequip intention for {slot} was refused before reaching authority.");
                yield return WaitUntil(() => observed != EquipmentOperationResult.None, $"The unequip of {slot} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Unequipping {slot}.");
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

        private DamageResult Apply(float amount, ImbueElement element) =>
            Apply(amount, DamageType.Physical, element);

        private DamageResult Apply(float amount, DamageType damageType, ImbueElement element)
        {
            DamageResult result = _character.ApplyDamage(new DamageRequest(
                new EntityId(-1),
                _character.Id,
                amount,
                damageType,
                Vector2.right,
                _character.transform.position,
                _runner.Tick,
                elementalElement: element));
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

        private DamageResult ApplyToEnemy(EnemyCharacter enemy, float amount, ImbueElement element)
        {
            DamageResult result = enemy.ApplyDamage(new DamageRequest(
                new EntityId(-1),
                enemy.Id,
                amount,
                DamageType.Physical,
                Vector2.right,
                enemy.transform.position,
                _runner.Tick,
                elementalElement: element));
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

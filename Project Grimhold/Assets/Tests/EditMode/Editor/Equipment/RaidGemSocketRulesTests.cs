#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-344 T6b (S4, S6): socketing a gem from the Raid backpack. Doc 25 section 6: "El jugador debe estar inmóvil y fuera de
    /// combate (al menos 5 s desde daño recibido o acción ofensiva)". The rules are pure: the actor state, the two addressed
    /// backpack slots and the target record go in, and either one atomic commit (the gem leaves its slot, the target record gains
    /// it in the lowest empty socket) or an explicit rejection with no state change comes out.
    /// </summary>
    public sealed class RaidGemSocketRulesTests
    {
        private const int TickRate = 30;
        private const int Now = 1000;
        private const int FiveSeconds = 5 * TickRate;

        // The catalog sorts by id, so the indices are looked up, never assumed from the insertion order.
        private int ShieldIndex => IndexOf("TEST_SHIELD");
        private int ChestIndex => IndexOf("TEST_CHEST");
        private int SwordIndex => IndexOf("TEST_SWORD");
        private int FortitudeGemIndex => IndexOf(FortitudeIdValue);
        private int AgilityGemIndex => IndexOf(AgilityIdValue);
        private int FireGemIndex => IndexOf("C_FIRE_FRAGMENT");
        private int BoneIndex => IndexOf("TEST_BONE");

        private readonly List<Object> _created = new();
        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp() => _catalog = CreateCatalog();

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        // ---- the 5 s rule and the actor -------------------------------------------------------------------------------

        [Test]
        public void OutOfCombatTicks_FollowsTheRunnerTickRate_NeverAFixedRate()
        {
            Assert.That(RaidGemSocketRules.OutOfCombatTicks(30), Is.EqualTo(150));
            Assert.That(RaidGemSocketRules.OutOfCombatTicks(60), Is.EqualTo(300));
            Assert.That(RaidGemSocketRules.OutOfCombatTicks(64), Is.EqualTo(320));
        }

        [Test]
        public void Apply_WhileMoving_IsRejectedAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            RaidGemSocketFailure failure = state.Apply(Idle().Moving());

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.Moving));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_WhenTheActorCannotAct_IsRejectedAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            RaidGemSocketFailure failure = state.Apply(Idle().CannotAct());

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.Unavailable));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_JustUnderFiveSecondsAfterDamage_IsRejectedAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            RaidGemSocketFailure failure = state.Apply(Idle().DamagedAt(Now - (FiveSeconds - 1)));

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.InCombat));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_JustUnderFiveSecondsAfterAnOffensiveAction_IsRejectedAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            RaidGemSocketFailure failure = state.Apply(Idle().AttackedAt(Now - (FiveSeconds - 1)));

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.InCombat));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_RightAfterDamageOrAnAttack_IsRejected()
        {
            Assert.That(ChestWithSocketsAndGem(2).Apply(Idle().DamagedAt(Now)), Is.EqualTo(RaidGemSocketFailure.InCombat));
            Assert.That(ChestWithSocketsAndGem(2).Apply(Idle().AttackedAt(Now)), Is.EqualTo(RaidGemSocketFailure.InCombat));
        }

        [Test]
        public void Apply_AtExactlyFiveSecondsAfterDamage_IsAllowed()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            Assert.That(state.Apply(Idle().DamagedAt(Now - FiveSeconds)), Is.EqualTo(RaidGemSocketFailure.None));
        }

        [Test]
        public void Apply_AtExactlyFiveSecondsAfterAnOffensiveAction_IsAllowed()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            Assert.That(state.Apply(Idle().AttackedAt(Now - FiveSeconds)), Is.EqualTo(RaidGemSocketFailure.None));
        }

        [Test]
        public void Apply_LongAfterBothTimestamps_IsAllowed()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            Assert.That(state.Apply(Idle().DamagedAt(Now - 10 * FiveSeconds).AttackedAt(Now - 20 * FiveSeconds)),
                Is.EqualTo(RaidGemSocketFailure.None));
        }

        [Test]
        public void Apply_TheMostRecentOfDamageAndAttackDecides()
        {
            // Damage is old enough, the attack is not: the attack alone keeps the player in combat.
            State state = ChestWithSocketsAndGem(sockets: 2);

            RaidGemSocketFailure failure = state.Apply(Idle().DamagedAt(Now - FiveSeconds).AttackedAt(Now - 1));

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.InCombat));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_WithNoDamageAndNoAttackEverRecorded_IsAllowedFromTheFirstTick()
        {
            // Zero damage and -1 attack are the "never" sentinels: a fresh player is not in combat at runner tick 3.
            State state = ChestWithSocketsAndGem(sockets: 2);

            Assert.That(state.Apply(new RaidGemSocketActor(true, false, currentTick: 3, lastDamageTickPlusOne: 0,
                lastOffensiveTick: -1, tickRate: TickRate)), Is.EqualTo(RaidGemSocketFailure.None));
        }

        [Test]
        public void Apply_MovingIsReportedBeforeCombat()
        {
            State state = ChestWithSocketsAndGem(sockets: 2);

            Assert.That(state.Apply(Idle().Moving().DamagedAt(Now)), Is.EqualTo(RaidGemSocketFailure.Moving));
        }

        // ---- the commit ------------------------------------------------------------------------------------------------

        [Test]
        public void Apply_ValidRequest_PutsTheGemInTheLowestEmptySocketAndConsumesOneGem()
        {
            // Sockets [gem, empty, empty]; the new gem lands in socket index 1 and the armor level survives.
            State state = ChestWithSocketsAndGem(sockets: 3, filledSocketIndexes: new[] { 0 }, armorLevel: 2, gemQuantity: 3);

            RaidGemSocketFailure failure = state.Apply(Idle());

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.None));
            Assert.That(state.Slots[state.GemSlot].Quantity, Is.EqualTo(2), "one gem of the stack leaves");
            Assert.That(state.Slots[state.GemSlot].CatalogIndex, Is.EqualTo(AgilityGemIndex));
            Assert.That(state.Slots[state.TargetSlot], Is.EqualTo(state.OriginalSlots[state.TargetSlot]), "the piece keeps its slot");
            Assert.That(state.Records[state.TargetSlot].TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets,
                out int level, out string error), Is.True, error);
            Assert.That(level, Is.EqualTo(2));
            Assert.That(sockets.Count, Is.EqualTo(3));
            AssertSocket(sockets, 0, FortitudeId);
            AssertSocket(sockets, 1, AgilityId);
            AssertSocket(sockets, 2, null);
        }

        [Test]
        public void Apply_TheLastGemOfAStack_EmptiesItsSlotAndItsRecord()
        {
            State state = ChestWithSocketsAndGem(sockets: 1, gemQuantity: 1);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.None));

            Assert.That(state.Slots[state.GemSlot].IsEmpty, Is.True);
            Assert.That(state.Records[state.GemSlot].IsEmpty, Is.True);
            Assert.That(state.Records[state.TargetSlot].IsEmpty, Is.False);
        }

        [Test]
        public void Apply_AWeapon_KeepsItsScalingAndGainsTheGem()
        {
            Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, WeaponScalingGrade.C, out var primary, out string error),
                Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 4, out GemSocketSet fourSockets, out error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Strength, fourSockets, out var weapon, out error),
                Is.True, error);
            State state = State.Of(_catalog, SwordIndex, WeaponRecord(weapon), AgilityGemIndex, 1);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.None));

            Assert.That(state.Records[state.TargetSlot].TryResolveWeapon(CharacterAttribute.Strength, _catalog,
                out WeaponInstanceModifiers installed, out error), Is.True, error);
            Assert.That(installed.Primary.Attribute, Is.EqualTo(CharacterAttribute.Strength));
            Assert.That(installed.Primary.Grade, Is.EqualTo(WeaponScalingGrade.C));
            Assert.That(installed.GemSocketCount, Is.EqualTo(4));
            installed.TryGetGemSocket(0, out WeaponGemSocket first);
            Assert.That(first.GemLootId, Is.EqualTo(AgilityId));
            installed.TryGetGemSocket(1, out WeaponGemSocket second);
            Assert.That(second.IsOccupied, Is.False);
        }

        [Test]
        public void Apply_EveryNonWeaponKind_AcceptsAUtilityGem()
        {
            foreach (GemSocketPieceKind kind in new[] { GemSocketPieceKind.Shield, GemSocketPieceKind.Chest })
            {
                int index = kind == GemSocketPieceKind.Shield ? ShieldIndex : ChestIndex;
                State state = State.Of(_catalog, index, PieceRecord(kind, 1), AgilityGemIndex, 1);

                Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.None), kind.ToString());
                Assert.That(state.Records[state.TargetSlot].TryResolve(kind, _catalog, out GemSocketSet sockets, out _, out _), Is.True);
                AssertSocket(sockets, 0, AgilityId);
            }
        }

        // ---- the piece and the gem --------------------------------------------------------------------------------------

        [Test]
        public void Apply_AGemTheKindDoesNotAccept_IsRejectedAndChangesNothing()
        {
            // Fortitude is Defensive, and a weapon accepts only Offensive and Utility gems.
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet twoSockets, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, twoSockets, out var weapon, out error),
                Is.True, error);
            State state = State.Of(_catalog, SwordIndex, WeaponRecord(weapon), FortitudeGemIndex, 1);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.Incompatible));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AnElementalGem_IsNotAGemAndChangesNothing()
        {
            State state = State.Of(_catalog, ChestIndex, PieceRecord(GemSocketPieceKind.Chest, 2), FireGemIndex, 1);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.NotAGem));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_ANonEquipmentTarget_IsAnInvalidTarget()
        {
            State state = State.Of(_catalog, BoneIndex, default, AgilityGemIndex, 1);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.InvalidTarget));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_NoFreeSocket_IsRejectedAndChangesNothing()
        {
            State full = ChestWithSocketsAndGem(sockets: 2, filledSocketIndexes: new[] { 0, 1 });
            State none = State.Of(_catalog, ChestIndex, default, AgilityGemIndex, 1);

            Assert.That(full.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.NoFreeSocket));
            full.AssertUnchanged();
            Assert.That(none.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.NoFreeSocket), "a piece with no sockets has no free one");
            none.AssertUnchanged();
        }

        [Test]
        public void Apply_ARecordTheKindCannotHold_IsNotRepresentableAndChangesNothing()
        {
            // Five sockets on a Shield (maximum four): the record cannot decode, so nothing is installed or truncated.
            EquipmentUnitNetworkData tooMany = EquipmentUnitNetworkData.FromWords(5 << 12, 0);
            State state = State.Of(_catalog, ShieldIndex, tooMany, AgilityGemIndex, 1);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.NotRepresentable));
            state.AssertUnchanged();
        }

        // ---- stale and malformed requests ---------------------------------------------------------------------------------

        [Test]
        public void Apply_ATargetRecordThatChangedSincePreview_IsStaleAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 3);
            state.Request = state.Request.WithTargetRecord(PieceRecord(GemSocketPieceKind.Chest, 2));

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.StaleRequest));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_ATargetSlotThatNowHoldsAnotherTemplate_IsStaleAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 3);
            state.Request = state.Request.WithTargetCatalogIndex(ShieldIndex);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.StaleRequest));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AGemSlotThatNowHoldsAnotherGem_IsStaleAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 3);
            state.Request = state.Request.WithGemCatalogIndex(FortitudeGemIndex);

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.StaleRequest));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AnEmptiedGemSlot_IsStaleAndChangesNothing()
        {
            State state = ChestWithSocketsAndGem(sockets: 3);
            state.Slots[state.GemSlot] = default;
            state.Snapshot();

            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.StaleRequest));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_TheSameSlotTwiceOrAnAddressOutsideTheBackpack_IsInvalid()
        {
            State state = ChestWithSocketsAndGem(sockets: 3);

            state.Request = state.Request.WithSlots(state.TargetSlot, state.TargetSlot);
            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.InvalidRequest));
            state.Request = state.Request.WithSlots(-1, state.TargetSlot);
            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.InvalidRequest));
            state.Request = state.Request.WithSlots(state.GemSlot, state.Slots.Length);
            Assert.That(state.Apply(Idle()), Is.EqualTo(RaidGemSocketFailure.InvalidRequest));
            state.AssertUnchanged();
        }

        [Test]
        public void Plan_PreviewsTheInstallWithoutTouchingAnyState()
        {
            EquipmentUnitNetworkData record = PieceRecord(GemSocketPieceKind.Chest, 2);

            RaidGemSocketFailure ok = RaidGemSocketRules.TryPlan(Definition(AgilityGemIndex), Definition(ChestIndex), record,
                _catalog, out EquipmentUnitNetworkData installed);
            RaidGemSocketFailure incompatible = RaidGemSocketRules.TryPlan(Definition(FireGemIndex), Definition(ChestIndex), record,
                _catalog, out EquipmentUnitNetworkData none);

            Assert.That(ok, Is.EqualTo(RaidGemSocketFailure.None));
            Assert.That(installed, Is.Not.EqualTo(record));
            Assert.That(incompatible, Is.EqualTo(RaidGemSocketFailure.NotAGem));
            Assert.That(none, Is.EqualTo(default(EquipmentUnitNetworkData)));
        }

        // ---- fixture ----------------------------------------------------------------------------------------------------------

        private const string FortitudeIdValue = "GEM_FORTITUDE_FRAGMENT";
        private const string AgilityIdValue = "GEM_AGILITY_FRAGMENT";
        private static readonly LootId FortitudeId = new(FortitudeIdValue);
        private static readonly LootId AgilityId = new(AgilityIdValue);

        private static RaidGemSocketActor Idle() => new(true, false, Now, 0, -1, TickRate);

        private int IndexOf(string id)
        {
            Assert.That(_catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
            return index;
        }

        private LootDefinition Definition(int index)
        {
            Assert.That(_catalog.TryGetByIndex(index, out LootDefinition definition), Is.True);
            return definition;
        }

        private State ChestWithSocketsAndGem(int sockets, int[] filledSocketIndexes = null, int armorLevel = 0, int gemQuantity = 1) =>
            State.Of(_catalog, ChestIndex, PieceRecord(GemSocketPieceKind.Chest, sockets, filledSocketIndexes, armorLevel),
                AgilityGemIndex, gemQuantity);

        private EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, int sockets, int[] filled = null, int armorLevel = 0)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                bool isFilled = filled != null && Array.IndexOf(filled, index) >= 0;
                WeaponGemSocket socket = default;
                if (isFilled) Assert.That(WeaponGemSocket.TryCreateOccupied(FortitudeId, out socket, out _), Is.True);
                list.Add(socket);
            }

            Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string error), Is.True, error);
            bool armor = kind != GemSocketPieceKind.Shield;
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, armor ? armorLevel : 0, _catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private EquipmentUnitNetworkData WeaponRecord(WeaponInstanceModifiers modifiers)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, _catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private static void AssertSocket(GemSocketSet sockets, int index, LootId? expected)
        {
            Assert.That(sockets.TryGetSocket(index, out WeaponGemSocket socket), Is.True, $"socket {index} exists");
            if (expected.HasValue) Assert.That(socket.GemLootId, Is.EqualTo(expected.Value), $"socket {index}");
            else Assert.That(socket.IsOccupied, Is.False, $"socket {index} stays empty");
        }

        /// <summary>A copy of the backpack with one gem slot, one target slot and its records, plus the pre-call snapshot.</summary>
        private sealed class State
        {
            public LootInventorySlot[] Slots;
            public EquipmentUnitNetworkData[] Records;
            public LootInventorySlot[] OriginalSlots;
            public EquipmentUnitNetworkData[] OriginalRecords;
            public RaidGemSocketRequest Request;
            public int GemSlot;
            public int TargetSlot;
            private LootDefinitionCatalog _catalog;

            public static State Of(LootDefinitionCatalog catalog, int targetIndex, EquipmentUnitNetworkData record, int gemIndex,
                int gemQuantity)
            {
                var state = new State
                {
                    _catalog = catalog,
                    Slots = new LootInventorySlot[PlayerLootReceiver.PhysicalSlotCount],
                    Records = new EquipmentUnitNetworkData[PlayerLootReceiver.PhysicalSlotCount],
                    GemSlot = 4,
                    TargetSlot = 9
                };
                Assert.That(LootInventorySlot.TryCreate(gemIndex, gemQuantity, RaidLootOrigin.Dungeon, out state.Slots[state.GemSlot]), Is.True);
                Assert.That(LootInventorySlot.TryCreate(targetIndex, 1, RaidLootOrigin.Dungeon, out state.Slots[state.TargetSlot]), Is.True);
                state.Records[state.TargetSlot] = record;
                state.Request = new RaidGemSocketRequest(state.GemSlot, state.TargetSlot, gemIndex, targetIndex, record);
                state.Snapshot();
                return state;
            }

            public void Snapshot()
            {
                OriginalSlots = (LootInventorySlot[])Slots.Clone();
                OriginalRecords = (EquipmentUnitNetworkData[])Records.Clone();
            }

            public RaidGemSocketFailure Apply(RaidGemSocketActor actor) =>
                RaidGemSocketRules.TryApply(Slots, Records, Request, actor, _catalog);

            public void AssertUnchanged()
            {
                for (int index = 0; index < Slots.Length; index++)
                {
                    Assert.That(Slots[index], Is.EqualTo(OriginalSlots[index]), $"slot {index} changed on a rejection");
                    Assert.That(Records[index], Is.EqualTo(OriginalRecords[index]), $"record {index} changed on a rejection");
                }
            }
        }

        private LootDefinitionCatalog CreateCatalog()
        {
            var definitions = new List<LootDefinition>
            {
                Define("TEST_SHIELD", LootCategory.Shield),
                Define("TEST_CHEST", LootCategory.Armor),
                DefineWeapon("TEST_SWORD"),
                DefineGem(FortitudeIdValue, GemType.Fortitude),
                DefineGem(AgilityIdValue, GemType.Agility),
                DefineGem("C_FIRE_FRAGMENT", GemType.Fire),
                Define("TEST_BONE", LootCategory.Resource)
            };
            LootDefinitionCatalog catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(catalog);
            SetField(catalog, "_definitions", definitions);
            return catalog;
        }

        private LootDefinition Define(string id, LootCategory category)
        {
            LootDefinition definition = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(definition);
            SetField(definition, "_id", id);
            SetField(definition, "_category", category);
            return definition;
        }

        private LootDefinition DefineWeapon(string id)
        {
            WeaponDefinition weapon = ScriptableObject.CreateInstance<WeaponDefinition>();
            _created.Add(weapon);
            SetField(weapon, "_naturalScalingAttribute", CharacterAttribute.Strength);
            LootDefinition definition = Define(id, LootCategory.Weapon);
            SetField(definition, "_weaponDefinition", weapon);
            return definition;
        }

        private LootDefinition DefineGem(string id, GemType type)
        {
            GemDefinition gem = GemTestFactory.CreateDefinition(type, GemSize.Fragment);
            _created.Add(gem);
            LootDefinition definition = Define(id, LootCategory.Resource);
            SetField(definition, "_gemDefinition", gem);
            return definition;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }
    }

    internal static class RaidGemSocketActorTestExtensions
    {
        public static RaidGemSocketRequest WithTargetRecord(this RaidGemSocketRequest request, EquipmentUnitNetworkData record) =>
            new(request.GemSlot, request.TargetSlot, request.GemCatalogIndex, request.TargetCatalogIndex, record);

        public static RaidGemSocketRequest WithTargetCatalogIndex(this RaidGemSocketRequest request, int index) =>
            new(request.GemSlot, request.TargetSlot, request.GemCatalogIndex, index, request.TargetRecord);

        public static RaidGemSocketRequest WithGemCatalogIndex(this RaidGemSocketRequest request, int index) =>
            new(request.GemSlot, request.TargetSlot, index, request.TargetCatalogIndex, request.TargetRecord);

        public static RaidGemSocketRequest WithSlots(this RaidGemSocketRequest request, int gemSlot, int targetSlot) =>
            new(gemSlot, targetSlot, request.GemCatalogIndex, request.TargetCatalogIndex, request.TargetRecord);

        public static RaidGemSocketActor Moving(this RaidGemSocketActor actor) =>
            new(actor.CanAct, true, actor.CurrentTick, actor.LastDamageTickPlusOne, actor.LastOffensiveTick, actor.TickRate);

        public static RaidGemSocketActor CannotAct(this RaidGemSocketActor actor) =>
            new(false, actor.IsMoving, actor.CurrentTick, actor.LastDamageTickPlusOne, actor.LastOffensiveTick, actor.TickRate);

        public static RaidGemSocketActor DamagedAt(this RaidGemSocketActor actor, int tick) =>
            new(actor.CanAct, actor.IsMoving, actor.CurrentTick, tick + 1, actor.LastOffensiveTick, actor.TickRate);

        public static RaidGemSocketActor AttackedAt(this RaidGemSocketActor actor, int tick) =>
            new(actor.CanAct, actor.IsMoving, actor.CurrentTick, actor.LastDamageTickPlusOne, tick, actor.TickRate);
    }
}
#endif

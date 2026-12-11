#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// US-95 / TASK-368 T6 (S7, S8): the gem socket piece kind of the Necklace (Doc 25 sections 6 and 7, Doc 09 sections 18.1 and 24).
    /// A necklace holds at most one socket, unlocked only at the Dungeon Altar (never at the Blacksmith); it takes offensive,
    /// defensive and utility gems but never an elemental one; it is encoded in the equipment unit record with no armor level; its
    /// ObjectValue is base + first-socket value + gem + imbuing. The necklace is still not equippable (no equipment slot yet), and
    /// it is never an armor piece. Tests marked "Characterization" describe behavior that already holds and must keep holding.
    /// </summary>
    public sealed class NecklaceGemSocketTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string Necklace = "vitality_necklace";
        private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
        private const string Swiftness = "GEM_SWIFTNESS_FRAGMENT";
        private const string Mana = "GEM_MANA_FRAGMENT";
        private const string FireGem = "GEM_FIRE_GEM";

        private const int NecklaceBase = 60;
        private const int FirstSocketValue = 60;
        private const int FragmentValue = 20;
        private const int ImbueValue = 180;

        private static readonly string[] NecklaceIds =
            { "vitality_necklace", "endurance_necklace", "arcane_necklace", "protection_necklace", "mystic_necklace" };

        private LootDefinitionCatalog _catalog;

        [OneTimeSetUp]
        public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);

        // G1 - the piece kind ----------------------------------------------------------------------------------------

        [Test]
        public void PieceKind_NecklaceIsAppendedAsSix_AndExistingKindsKeepTheirValues_PassesAtRedBecauseTheEnumShellExists()
        {
            Assert.That((int)GemSocketPieceKind.Necklace, Is.EqualTo(6));
            Assert.That((int)GemSocketPieceKind.Weapon, Is.EqualTo(0));
            Assert.That((int)GemSocketPieceKind.Shield, Is.EqualTo(1));
            Assert.That((int)GemSocketPieceKind.Chest, Is.EqualTo(2));
            Assert.That((int)GemSocketPieceKind.Gloves, Is.EqualTo(3));
            Assert.That((int)GemSocketPieceKind.Helmet, Is.EqualTo(4));
            Assert.That((int)GemSocketPieceKind.Boots, Is.EqualTo(5));
        }

        [Test]
        public void TryGetPieceKind_TheNecklaceCategoryAndEveryNecklaceAsset_ResolveTheNecklaceKind()
        {
            Assert.That(GemSocketRules.TryGetPieceKind(LootCategory.Necklace, out GemSocketPieceKind kind), Is.True);
            Assert.That(kind, Is.EqualTo(GemSocketPieceKind.Necklace));

            foreach (string id in NecklaceIds)
            {
                Assert.That(GemSocketRules.TryGetPieceKind(Def(id).Category, out kind), Is.True, id);
                Assert.That(kind, Is.EqualTo(GemSocketPieceKind.Necklace), id);
            }
        }

        [Test]
        public void MaxSockets_Necklace_IsOne_AndTheLargestPieceMaximumStaysFive()
        {
            Assert.That(GemSocketRules.MaxSockets(GemSocketPieceKind.Necklace), Is.EqualTo(1));
            Assert.That(GemSocketSet.AbsoluteMaxCount, Is.EqualTo(5));
        }

        [Test]
        public void NpcUnlock_Necklace_NoSocketIsEverUnlockableAtAnNpc()
        {
            Assert.That(GemSocketRules.NpcUnlockableSocketCount(GemSocketPieceKind.Necklace), Is.Zero);
            Assert.That(GemSocketRules.TryGetNextNpcUnlock(GemSocketPieceKind.Necklace, 0, out int ordinal, out int gold), Is.False);
            Assert.That(ordinal, Is.Zero);
            Assert.That(gold, Is.Zero);
            Assert.That(GemSocketRules.TryGetNextNpcUnlock(GemSocketPieceKind.Necklace, 1, out _, out _), Is.False);
            Assert.That(GemSocketRules.TryResolveUnlockMerchant(GemSocketPieceKind.Necklace, out TownMerchantType merchant), Is.False);
            Assert.That(merchant, Is.EqualTo(TownMerchantType.General), "No unlocking merchant: the Altar is the only way.");
        }

        // G2 - compatibility -----------------------------------------------------------------------------------------

        [TestCase(GemEffectCategory.Offensive)]
        [TestCase(GemEffectCategory.Defensive)]
        [TestCase(GemEffectCategory.Utility)]
        public void IsCompatible_Necklace_AcceptsOffensiveDefensiveAndUtilityGems(GemEffectCategory category)
        {
            Assert.That(GemSocketCompatibilityRules.IsCompatible(GemSocketPieceKind.Necklace, category), Is.True);
        }

        [Test]
        public void CanSocket_Necklace_EverySocketableGemTypeFits_AndNoElementalGemDoes()
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                Assert.That(GemSocketCompatibilityRules.CanSocket(entry.Type, GemSocketPieceKind.Necklace),
                    Is.EqualTo(GemCatalogRules.IsSocketable(entry.Type)), entry.Id);
            }

            foreach (GemType elemental in new[] { GemType.Fire, GemType.Ice, GemType.Lightning, GemType.Toxic })
                Assert.That(GemSocketCompatibilityRules.CanSocket(elemental, GemSocketPieceKind.Necklace), Is.False, elemental.ToString());
        }

        [TestCase(Swiftness)]
        [TestCase(Fortitude)]
        [TestCase(Mana)]
        public void TryPlan_OffensiveDefensiveAndUtilityGem_FillsTheNecklaceSocketKeepingTheRestOfTheRecord(string gemId)
        {
            EquipmentUnitNetworkData target = Record(Sockets(1));

            RaidGemSocketFailure failure = RaidGemSocketRules.TryPlan(Def(gemId), Def(Necklace), target, _catalog, out var installed);

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.None));
            Assert.That(installed.TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet sockets, out int level, out string error),
                Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(1));
            Assert.That(sockets.TryGetSocket(0, out WeaponGemSocket socket), Is.True);
            Assert.That(socket.GemLootId, Is.EqualTo(new LootId(gemId)));
            Assert.That(level, Is.Zero);
        }

        [Test]
        public void TryPlan_AnElementalGem_IsRejectedAndTheNecklaceRecordIsLeftUntouched()
        {
            EquipmentUnitNetworkData target = Record(Sockets(1));
            EquipmentUnitNetworkData before = target;

            RaidGemSocketFailure failure = RaidGemSocketRules.TryPlan(Def(FireGem), Def(Necklace), target, _catalog, out var installed);

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.NotAGem));
            Assert.That(installed, Is.EqualTo(default(EquipmentUnitNetworkData)), "A rejection produces no record.");
            Assert.That(target, Is.EqualTo(before));
        }

        [Test]
        public void TryInstallGem_AnElementalGemOnATownNecklace_ReturnsTheSameInstanceUnchanged()
        {
            var instance = new EquipmentInstance(null, null, 0, Sockets(1), default, null);

            bool installedOk = instance.TryInstallGem(Def(FireGem), default, out EquipmentInstance result, out WeaponGemInstallFailure failure);

            Assert.That(installedOk, Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
            Assert.That(result, Is.SameAs(instance));
            Assert.That(result.GemSockets.TryGetSocket(0, out WeaponGemSocket socket) && socket.IsOccupied, Is.False);
        }

        [Test]
        public void TryPlan_ANecklaceWithoutASocketOrWithItsSocketFull_HasNoFreeSocketAndNothingChanges()
        {
            Assert.That(RaidGemSocketRules.TryPlan(Def(Fortitude), Def(Necklace), default, _catalog, out var none),
                Is.EqualTo(RaidGemSocketFailure.NoFreeSocket));
            Assert.That(none, Is.EqualTo(default(EquipmentUnitNetworkData)));

            EquipmentUnitNetworkData full = Record(Sockets(1, Fortitude));
            Assert.That(RaidGemSocketRules.TryPlan(Def(Mana), Def(Necklace), full, _catalog, out var rejected),
                Is.EqualTo(RaidGemSocketFailure.NoFreeSocket));
            Assert.That(rejected, Is.EqualTo(default(EquipmentUnitNetworkData)));
        }

        // G3 - the unit record ---------------------------------------------------------------------------------------

        [Test]
        public void Record_NecklaceWithZeroOneEmptyAndOneFilledSocket_RoundTripsExactly()
        {
            GemSocketSet[] cases = { Sockets(0), Sockets(1), Sockets(1, Fortitude) };
            for (int index = 0; index < cases.Length; index++)
            {
                Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, cases[index], 0, _catalog,
                    out EquipmentUnitNetworkData data, out string error), Is.True, $"case {index}: {error}");
                Assert.That(data.TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet resolved, out int level, out error),
                    Is.True, $"case {index}: {error}");

                Assert.That(resolved.Count, Is.EqualTo(cases[index].Count), $"case {index}");
                Assert.That(resolved, Is.EqualTo(cases[index]), $"case {index}");
                Assert.That(level, Is.Zero, $"case {index}");
                Assert.That(data.TryValidateFor(Def(Necklace), _catalog, out error), Is.True, $"case {index}: {error}");
            }
        }

        [Test]
        public void Record_NecklaceWithoutSockets_IsTheZeroRecord_AndAnEmptySocketIsNot()
        {
            Assert.That(Record(default).IsEmpty, Is.True);
            Assert.That(Record(Sockets(1)).IsEmpty, Is.False);
            Assert.That(Record(Sockets(1)), Is.Not.EqualTo(Record(Sockets(1, Fortitude))));
        }

        [Test]
        public void Record_TwoSockets_AreRejectedOnEncodeAndOnDecode_NeverTruncated()
        {
            GemSocketSet chestWithTwo = ChestSockets(2);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, chestWithTwo, 0, _catalog,
                out EquipmentUnitNetworkData data, out string error), Is.False);
            Assert.That(error, Does.Contain("at most 1"));
            Assert.That(data, Is.EqualTo(default(EquipmentUnitNetworkData)));

            var twoSocketWord = EquipmentUnitNetworkData.FromWords(2 << 12, 0);
            Assert.That(twoSocketWord.TryResolve(GemSocketPieceKind.Necklace, _catalog, out _, out _, out error), Is.False);
            Assert.That(error, Does.Contain("at most 1"));
            Assert.That(twoSocketWord.TryValidateFor(Def(Necklace), _catalog, out error), Is.False);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void Record_AnArmorUpgradeLevelOnANecklace_IsRejectedOnEncodeAndOnDecode(int level)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, default, level, _catalog,
                out EquipmentUnitNetworkData data, out string error), Is.False);
            Assert.That(error, Does.Contain("level"));
            Assert.That(data, Is.EqualTo(default(EquipmentUnitNetworkData)));

            var leveled = EquipmentUnitNetworkData.FromWords(0, level << 24);
            Assert.That(leveled.TryResolve(GemSocketPieceKind.Necklace, _catalog, out _, out _, out error), Is.False);
            Assert.That(error, Does.Contain("level"));
        }

        [Test]
        public void Record_ANecklaceCanBeImbued_ButNeverCarriesAnArmorLevelBesideTheImbuing()
        {
            // US-95 T7 (TASK-369) opened the necklace to the defensive imbuing; the necklace stays out of every armor classification.
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, default, 0, new EquipmentImbue(ImbueElement.Fire),
                _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
            Assert.That(record.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, default, 1, new EquipmentImbue(ImbueElement.Fire),
                _catalog, out _, out error), Is.False);
            Assert.That(error, Does.Contain("level"));
        }

        [Test]
        public void Characterization_ANecklaceIsEquipmentButNeverAnArmorPiece()
        {
            foreach (string id in NecklaceIds)
            {
                Assert.That(EquipmentInstance.IsEquipment(Def(id)), Is.True, id);
                Assert.That(EquipmentInstance.IsArmorPiece(Def(id)), Is.False, id);
            }
        }

        [Test]
        public void LootEntry_ANecklaceWithZeroOneEmptyAndOneFilledSocket_RoundTripsThroughTheRecordAndBack()
        {
            LootDefinition definition = Def(Necklace);
            GemSocketSet[] cases = { Sockets(0), Sockets(1), Sockets(1, Fortitude) };
            for (int index = 0; index < cases.Length; index++)
            {
                var instance = new EquipmentInstance(null, null, 0, cases[index], default, null);
                LootEntry entry = LootEntry.ForInstance(definition.LootId, instance);

                Assert.That(entry.TryToUnitRecord(definition, _catalog, out EquipmentUnitNetworkData record, out string error),
                    Is.True, $"case {index}: {error}");
                Assert.That(record, Is.EqualTo(Record(cases[index])), $"case {index}");
                Assert.That(entry.TryToEquipmentInstance(definition, _catalog, out EquipmentInstance back, out error),
                    Is.True, $"case {index}: {error}");

                Assert.That(back.GemSocketCount, Is.EqualTo(cases[index].Count), $"case {index}");
                Assert.That(back.ArmorUpgradeLevel, Is.Zero, $"case {index}");
                if (cases[index].Count > 0)
                {
                    Assert.That(back.GemSockets, Is.EqualTo(cases[index]), $"case {index}");
                    Assert.That(back.PieceKind, Is.EqualTo(GemSocketPieceKind.Necklace), $"case {index}");
                }
            }
        }

        [Test]
        public void LootEntry_ATwoSocketNecklaceOrALeveledOne_IsRefusedAtAdmission()
        {
            LootDefinition definition = Def(Necklace);

            var twoSockets = new LootEntry(definition.LootId, 1, null, true, ChestSockets(2));
            Assert.That(twoSockets.TryToUnitRecord(definition, _catalog, out EquipmentUnitNetworkData record, out string error), Is.False);
            Assert.That(error, Does.Contain("Chest socket shape"), "US-95: a Chest-shaped block is refused for a necklace before any count check (the shape is not the necklace shape).");
            Assert.That(record, Is.EqualTo(default(EquipmentUnitNetworkData)));
            Assert.That(twoSockets.TryToEquipmentInstance(definition, _catalog, out EquipmentInstance instance, out _), Is.False);
            Assert.That(instance, Is.Null);

            var leveled = new LootEntry(definition.LootId, 1, null, true, default, 1);
            Assert.That(leveled.TryToUnitRecord(definition, _catalog, out record, out error), Is.False);
            Assert.That(error, Does.Contain("level"));
        }

        // G4 - the Dungeon Altar -------------------------------------------------------------------------------------

        [Test]
        public void Altar_ANecklaceWithoutSockets_IsEligibleAtTheFirstOrdinalCost()
        {
            Backpack backpack = BackpackWithNecklace(default);
            backpack.Put(3, SocketAltarRules.FragmentLootId, 2);
            backpack.Put(4, SocketAltarRules.AttunementGemLootId, 1);

            SocketAltarEvaluation evaluation = SocketAltarRules.Evaluate(backpack.Slots, backpack.Records,
                SocketAltarRequest.ForBackpackTarget(Backpack.TargetSlot, SocketAltarPaymentKind.Materials), _catalog);

            Assert.That(evaluation.Failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(evaluation.Cost.Ordinal, Is.EqualTo(1));
            Assert.That(evaluation.Cost.FragmentQuantity, Is.EqualTo(2));
            Assert.That(evaluation.Cost.AttunementGemQuantity, Is.EqualTo(1));
            Assert.That(evaluation.Cost.MinimumSacrificeValue, Is.EqualTo(200));
            Assert.That(evaluation.UpgradedRecord, Is.EqualTo(Record(Sockets(1))));
        }

        [Test]
        public void Altar_Apply_PaysTwoFragmentsAndOneAttunementGem_AndLeavesTheNecklaceWithExactlyOneEmptySocket()
        {
            Backpack backpack = BackpackWithNecklace(default);
            backpack.Put(3, SocketAltarRules.FragmentLootId, 5);
            backpack.Put(4, SocketAltarRules.AttunementGemLootId, 3);

            SocketAltarFailure failure = SocketAltarRules.TryApply(backpack.Slots, backpack.Records,
                SocketAltarRequest.ForBackpackTarget(Backpack.TargetSlot, SocketAltarPaymentKind.Materials), _catalog, out _);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(backpack.Slots[3].Quantity, Is.EqualTo(3), "5 - 2 fragments");
            Assert.That(backpack.Slots[4].Quantity, Is.EqualTo(2), "3 - 1 attunement gem");
            Assert.That(backpack.Records[Backpack.TargetSlot].TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet sockets,
                out int level, out string error), Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(1));
            Assert.That(sockets.TryGetSocket(0, out WeaponGemSocket socket) && socket.IsOccupied, Is.False);
            Assert.That(level, Is.Zero);
        }

        [Test]
        public void Altar_ANecklaceWithoutTheMaterials_IsRefusedWithoutChanges()
        {
            Backpack backpack = BackpackWithNecklace(default);
            backpack.Put(3, SocketAltarRules.FragmentLootId, 1);
            backpack.Put(4, SocketAltarRules.AttunementGemLootId, 1);
            backpack.Snapshot();

            SocketAltarFailure failure = SocketAltarRules.TryApply(backpack.Slots, backpack.Records,
                SocketAltarRequest.ForBackpackTarget(Backpack.TargetSlot, SocketAltarPaymentKind.Materials), _catalog, out _);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            backpack.AssertUnchanged();
        }

        [TestCase(3, SocketAltarFailure.None)]
        [TestCase(2, SocketAltarFailure.InsufficientSacrificeValue)]
        public void Altar_ANecklaceCanAlternativelyBeUnlockedBySacrificingEquipmentWorthAtLeast200(int breastplateLevel,
            SocketAltarFailure expected)
        {
            // heavy_armor_breastplate is worth 160 at +0: +2 gives 195 (below 200), +3 gives 220.
            Backpack backpack = BackpackWithNecklace(default);
            backpack.Put(Backpack.SacrificeSlot, "heavy_armor_breastplate", 1, Armor(breastplateLevel));
            backpack.Snapshot();

            SocketAltarFailure failure = SocketAltarRules.TryApply(backpack.Slots, backpack.Records,
                SocketAltarRequest.ForBackpackTarget(Backpack.TargetSlot, SocketAltarPaymentKind.Sacrifice, Backpack.SacrificeSlot),
                _catalog, out _);

            Assert.That(failure, Is.EqualTo(expected));
            if (expected == SocketAltarFailure.None)
            {
                Assert.That(backpack.Slots[Backpack.SacrificeSlot].IsEmpty, Is.True);
                Assert.That(backpack.Records[Backpack.TargetSlot], Is.EqualTo(Record(Sockets(1))));
            }
            else backpack.AssertUnchanged();
        }

        [Test]
        public void Altar_ANecklaceThatAlreadyHasItsSocket_IsRefusedAtTheMaximumWithoutChanges()
        {
            foreach (EquipmentUnitNetworkData withSocket in new[] { Record(Sockets(1)), Record(Sockets(1, Fortitude)) })
            {
                Backpack backpack = BackpackWithNecklace(withSocket);
                backpack.Put(3, SocketAltarRules.FragmentLootId, 99);
                backpack.Put(4, SocketAltarRules.AttunementGemLootId, 99);
                backpack.Snapshot();

                SocketAltarFailure failure = SocketAltarRules.TryApply(backpack.Slots, backpack.Records,
                    SocketAltarRequest.ForBackpackTarget(Backpack.TargetSlot, SocketAltarPaymentKind.Materials), _catalog, out _);

                Assert.That(failure, Is.EqualTo(SocketAltarFailure.MaximumReached));
                backpack.AssertUnchanged();
            }
        }

        // G5 - the Blacksmith ----------------------------------------------------------------------------------------

        [Test]
        public void Characterization_Blacksmith_OffersANecklaceNoSocketUnlockAndNoUpgradeAtAnyMerchant()
        {
            foreach (string id in NecklaceIds)
            {
                LootDefinition definition = Def(id);
                Assert.That(NpcUpgradeRules.UpgradingMerchant(definition), Is.Null, id);
                foreach (TownMerchantType merchant in System.Enum.GetValues(typeof(TownMerchantType)))
                {
                    Assert.That(NpcUpgradeRules.OperationsFor(merchant, definition), Is.Empty, $"{id} at {merchant}");
                    Assert.That(NpcUpgradeRules.IsUpgradableBy(merchant, definition), Is.False, $"{id} at {merchant}");
                }
            }
        }

        [TestCase(NpcUpgradeOperation.UnlockSocket)]
        [TestCase(NpcUpgradeOperation.ArmorLevel)]
        [TestCase(NpcUpgradeOperation.PrimaryScaling)]
        public void Characterization_Blacksmith_PreviewOfAnyOperationOnANecklace_IsNotEligible_SoNoPlusOneTwoThreeAndNoSocket(NpcUpgradeOperation operation)
        {
            var subject = new NpcUpgradeSubject(Def(Necklace), null, 0);

            NpcUpgradePreview preview = NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, operation, subject, 9999,
                new Dictionary<string, int> { ["RES_RUNE_FRAGMENT"] = 99, ["RES_ETHER_DUST"] = 99, ["RES_BLACK_IRON"] = 99, ["RES_ANCIENT_ARMOR"] = 99 },
                new Dictionary<string, int>());

            Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.NotEligible));
        }

        // G6 - ObjectValue (S8) --------------------------------------------------------------------------------------

        [Test]
        public void ObjectValue_TownNecklace_AddsBaseSocketGemAndImbuing()
        {
            LootDefinition definition = Def(Necklace);
            var imbue = new EquipmentImbue(ImbueElement.Fire);

            Assert.That(TownValue(definition, default, default), Is.EqualTo(NecklaceBase), "plain, no socket");
            Assert.That(TownValue(definition, Sockets(1), default), Is.EqualTo(NecklaceBase + FirstSocketValue), "empty socket");
            Assert.That(TownValue(definition, Sockets(1, Fortitude), default),
                Is.EqualTo(NecklaceBase + FirstSocketValue + FragmentValue), "socketed gem");
            Assert.That(TownValue(definition, default, imbue), Is.EqualTo(NecklaceBase + ImbueValue), "imbuing only");
            Assert.That(TownValue(definition, Sockets(1, Fortitude), imbue),
                Is.EqualTo(NecklaceBase + FirstSocketValue + FragmentValue + ImbueValue), "all four terms");
        }

        [Test]
        public void ObjectValue_TownNecklace_ReplacingTheImbuingDoesNotAccumulate()
        {
            LootDefinition definition = Def(Necklace);
            int fire = TownValue(definition, Sockets(1), new EquipmentImbue(ImbueElement.Fire));
            int toxic = TownValue(definition, Sockets(1), new EquipmentImbue(ImbueElement.Toxic));

            Assert.That(toxic, Is.EqualTo(fire));
            Assert.That(fire, Is.EqualTo(NecklaceBase + FirstSocketValue + ImbueValue));
        }

        [Test]
        public void ObjectValue_RaidNecklaceRecord_AddsBaseSocketAndGem()
        {
            LootDefinition definition = Def(Necklace);

            Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(definition, default, _catalog, out int plain), Is.True);
            Assert.That(plain, Is.EqualTo(NecklaceBase));

            Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(definition, Record(Sockets(1)), _catalog, out int empty), Is.True);
            Assert.That(empty, Is.EqualTo(NecklaceBase + FirstSocketValue));

            Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(definition, Record(Sockets(1, Mana)), _catalog, out int socketed), Is.True);
            Assert.That(socketed, Is.EqualTo(NecklaceBase + FirstSocketValue + FragmentValue));
        }

        [Test]
        public void Characterization_ObjectValue_RaidNecklaceRecordThatDoesNotDecode_IsNotValued()
        {
            Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(Def(Necklace), EquipmentUnitNetworkData.FromWords(2 << 12, 0), _catalog,
                out int value), Is.False);
            Assert.That(value, Is.Zero);
        }

        [Test]
        public void Characterization_ObjectValue_WeaponsKeepTheirFirstSocketTerm()
        {
            LootDefinition rapier = Def("rapier");

            Assert.That(NpcUpgradeRules.GetObjectValue(new NpcUpgradeSubject(rapier, null, 0, gemSocketCount: 0)), Is.EqualTo(rapier.ObjectValue));
            Assert.That(NpcUpgradeRules.GetObjectValue(new NpcUpgradeSubject(rapier, null, 0, gemSocketCount: 1)),
                Is.EqualTo(rapier.ObjectValue + FirstSocketValue));
        }

        [Test]
        public void Characterization_ObjectValue_ShieldsAndArmorStillGetNoSocketTerm()
        {
            // Pre-existing gap outside US-95: only weapons (and now the necklace) add the first-socket value.
            LootDefinition shield = Def("shield");
            LootDefinition breastplate = Def("heavy_armor_breastplate");

            Assert.That(NpcUpgradeRules.GetObjectValue(new NpcUpgradeSubject(shield, null, 0, gemSocketCount: 1)), Is.EqualTo(shield.ObjectValue));
            Assert.That(NpcUpgradeRules.GetObjectValue(new NpcUpgradeSubject(breastplate, null, 0, gemSocketCount: 1)),
                Is.EqualTo(breastplate.ObjectValue));
        }

        // fixture ----------------------------------------------------------------------------------------------------

        private LootDefinition Def(string id)
        {
            Assert.That(_catalog, Is.Not.Null, "Missing LootDefinitionCatalog asset.");
            Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
            return definition;
        }

        /// <summary>A necklace socket set of <paramref name="count"/> sockets; <paramref name="gems"/> fills them in order (null leaves one empty).</summary>
        private static GemSocketSet Sockets(int count, params string[] gems)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < count; index++)
            {
                WeaponGemSocket socket = default;
                if (gems != null && index < gems.Length && gems[index] != null)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(gems[index]), out socket, out string gemError), Is.True, gemError);
                list.Add(socket);
            }

            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Necklace, list, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        /// <summary>The Chest-shaped set a record parsed without a catalog carries, here with more sockets than a necklace holds.</summary>
        private static GemSocketSet ChestSockets(int count)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < count; index++) list.Add(default);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, list, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        private EquipmentUnitNetworkData Record(GemSocketSet sockets)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, sockets, 0, _catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private EquipmentUnitNetworkData Armor(int level)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, default, level, _catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private static int TownValue(LootDefinition definition, GemSocketSet sockets, EquipmentImbue imbue)
        {
            var instance = new EquipmentInstance(null, null, 0, sockets, imbue, GemSocketPieceKind.Necklace);
            return NpcUpgradeRules.GetObjectValue(NpcUpgradeSubject.From(definition, instance, ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion));
        }

        private Backpack BackpackWithNecklace(EquipmentUnitNetworkData record)
        {
            var backpack = new Backpack(_catalog);
            backpack.Put(Backpack.TargetSlot, Necklace, 1, record);
            return backpack;
        }

        /// <summary>A backpack of slots and unit records plus the snapshot taken before every call.</summary>
        private sealed class Backpack
        {
            public const int TargetSlot = 9;
            public const int SacrificeSlot = 14;

            public readonly LootInventorySlot[] Slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            public readonly EquipmentUnitNetworkData[] Records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
            private readonly LootDefinitionCatalog _catalog;
            private LootInventorySlot[] _originalSlots;
            private EquipmentUnitNetworkData[] _originalRecords;

            public Backpack(LootDefinitionCatalog catalog)
            {
                _catalog = catalog;
                Snapshot();
            }

            public void Put(int slot, string id, int quantity, EquipmentUnitNetworkData record = default)
            {
                Assert.That(_catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
                Assert.That(LootInventorySlot.TryCreate(index, quantity, RaidLootOrigin.Dungeon, out Slots[slot]), Is.True);
                Records[slot] = record;
                Snapshot();
            }

            public void Snapshot()
            {
                _originalSlots = (LootInventorySlot[])Slots.Clone();
                _originalRecords = (EquipmentUnitNetworkData[])Records.Clone();
            }

            public void AssertUnchanged()
            {
                for (int index = 0; index < Slots.Length; index++)
                {
                    Assert.That(Slots[index], Is.EqualTo(_originalSlots[index]), $"slot {index} changed");
                    Assert.That(Records[index], Is.EqualTo(_originalRecords[index]), $"record {index} changed");
                }
            }
        }
    }
}
#endif

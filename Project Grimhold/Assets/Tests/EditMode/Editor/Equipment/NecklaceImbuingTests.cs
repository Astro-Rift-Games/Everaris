#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// US-95 / TASK-369 T7 (S9 to S11 and S13, M1 to M4 and M6 of the unit): the defensive elemental imbuing of the Necklace on the
    /// Unity side (Doc 25 section 10: imbuing is compatible with weapons, shields, armor and necklaces; a non-weapon imbued piece gives
    /// a fixed 15% resistance to its element, resistances stack multiplicatively and cap at 75%, and the necklace's resistance is
    /// always active whatever the Weapon Set). Eligibility, the unit record, the resistance projection and the ObjectValue mirror are
    /// here; the wire, the local save, admission and extraction are in <see cref="NecklaceImbuingTransportTests"/>, the Town session in
    /// the Presentation fixture and the real avatar in the PlayMode fixtures. The necklace stays out of every armor classification (D-c).
    /// </summary>
    public sealed class NecklaceImbuingTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string Necklace = "vitality_necklace";
        private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
        private const float Resistance = 0.15f;

        private static readonly string[] NecklaceIds =
            { "vitality_necklace", "endurance_necklace", "arcane_necklace", "protection_necklace", "mystic_necklace" };

        private static readonly ImbueElement[] Elements =
            { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic };

        private LootDefinitionCatalog _catalog;

        [OneTimeSetUp]
        public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);

        private LootDefinition Def(string id)
        {
            Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
            return definition;
        }

        private static EquipmentImbue Imbue(ImbueElement element) => new(element);

        // ---- M1: eligibility ----------------------------------------------------------------------------------------------

        [Test]
        public void TheNecklaceKind_IsEligibleForTheImbuing_AndEveryOtherKindKeepsItsVerdict()
        {
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Necklace), Is.True);
            foreach (GemSocketPieceKind kind in new[] { GemSocketPieceKind.Weapon, GemSocketPieceKind.Shield, GemSocketPieceKind.Chest,
                GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots })
                Assert.That(GemImbuingRules.IsEligiblePiece(kind), Is.True, kind.ToString());
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Weapon, isTrainingWeapon: true), Is.False, "training weapons stay excluded");
            Assert.That(GemImbuingRules.IsEligiblePiece((GemSocketPieceKind)99), Is.False);
        }

        [TestCase("vitality_necklace")]
        [TestCase("endurance_necklace")]
        [TestCase("arcane_necklace")]
        [TestCase("protection_necklace")]
        [TestCase("mystic_necklace")]
        public void EveryNecklaceAsset_IsAnImbuablePiece_LikeTheBackendIsImbuablePiece(string lootId)
        {
            Assert.That(GemImbuingRules.IsEligible(Def(lootId)), Is.True);
        }

        [TestCase("training_short_sword")]
        [TestCase("training_dagger")]
        [TestCase("training_wand")]
        public void ATrainingWeapon_IsStillNotImbuable(string lootId)
        {
            Assert.That(GemImbuingRules.IsEligible(Def(lootId)), Is.False);
        }

        [Test]
        public void ThePreviewOfANecklace_IsTheFixedGoldAndTheFixedValue_AndTheUsualGatesStillApply()
        {
            foreach (ImbueElement element in Elements)
            {
                GemImbuingRules.Preview preview = GemImbuingRules.Evaluate(GemSocketPieceKind.Necklace,
                    $"GEM_{GemImbuingRules.GetElementToken(element)}_GEM", 350, 6, default);

                Assert.That(preview.CanImbue, Is.True, element.ToString());
                Assert.That(preview.Element, Is.EqualTo(element));
                Assert.That(preview.GoldCost, Is.EqualTo(350));
                Assert.That(preview.ObjectValue, Is.EqualTo(180));
                Assert.That(preview.ReplacesExisting, Is.False);
            }

            Assert.That(GemImbuingRules.Evaluate(GemSocketPieceKind.Necklace, "GEM_ICE_GEM", 1000, 6, Imbue(ImbueElement.Fire)).Replaced,
                Is.EqualTo(Imbue(ImbueElement.Fire)), "A replacement is reported, never refunded.");
            Assert.That(GemImbuingRules.Evaluate(GemSocketPieceKind.Necklace, "GEM_FIRE_GEM", 349, 6, default).Rejection,
                Is.EqualTo(GemImbuingRules.Reason.InsufficientGold));
            Assert.That(GemImbuingRules.Evaluate(GemSocketPieceKind.Necklace, "GEM_FIRE_GEM", 1000, 5, default).Rejection,
                Is.EqualTo(GemImbuingRules.Reason.MigrationRequired));
            Assert.That(GemImbuingRules.Evaluate(GemSocketPieceKind.Necklace, Fortitude, 1000, 6, default).Rejection,
                Is.EqualTo(GemImbuingRules.Reason.NotElementalGem));
        }

        [Test]
        public void ANecklace_IsStillNotAnArmorPiece_AndTheRecordRefusesAnUpgradeLevelBesideItsImbuing()
        {
            foreach (string id in NecklaceIds)
            {
                Assert.That(EquipmentInstance.IsArmorPiece(Def(id)), Is.False, id);
                Assert.That(EquipmentInstance.IsEquipment(Def(id)), Is.True, id);
            }

            foreach (int level in new[] { 1, 2, 3 })
            {
                Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, default, level, Imbue(ImbueElement.Fire), _catalog, out _,
                    out string error), Is.False, $"level {level}");
                Assert.That(error, Does.Contain("level"));
            }
        }

        // ---- the unit record (D-b: no layout change) ------------------------------------------------------------------------

        [Test]
        public void TheRecord_OfAnImbuedNecklace_UsesTheSameImbuingBitsAsEveryOtherKind_AndNoOtherBit()
        {
            foreach (ImbueElement element in Elements)
            {
                EquipmentUnitNetworkData necklace = Record(GemSocketPieceKind.Necklace, default, Imbue(element));
                EquipmentUnitNetworkData helmet = Record(GemSocketPieceKind.Helmet, default, Imbue(element));

                Assert.That(necklace.Word0, Is.Zero, element.ToString());
                Assert.That(necklace.Word1, Is.EqualTo(helmet.Word1), $"{element}: bit 26 plus the element index in bits 29-30, nothing else");
                Assert.That(necklace.IsEmpty, Is.False, "An imbued necklace is never the plain record.");
                Assert.That(necklace.HasImbue, Is.True);
                Assert.That(necklace.Imbue, Is.EqualTo(Imbue(element)));
            }
        }

        [Test]
        public void TheRecord_OfAnImbuedNecklace_RoundTripsWithItsSocketAndItsGem_ForEveryElement()
        {
            foreach (ImbueElement element in Elements)
            {
                foreach (GemSocketSet sockets in new[] { default, Sockets(1), Sockets(1, Fortitude) })
                {
                    EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Necklace, sockets, Imbue(element));

                    Assert.That(record.TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet resolved, out int level, out EquipmentImbue imbue,
                        out string error), Is.True, error);
                    Assert.That(imbue, Is.EqualTo(Imbue(element)));
                    Assert.That(level, Is.Zero, "A necklace has no upgrade level.");
                    Assert.That(resolved.Count, Is.EqualTo(sockets.Count));
                    Assert.That(record.TryValidateFor(Def(Necklace), _catalog, out error), Is.True, error);
                }
            }
        }

        [Test]
        public void TheRecord_OfAnImbuedNecklace_IsRefusedForAnyOtherTemplate_OnlyTheKindDecidesTheImbuing()
        {
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Fire));

            Assert.That(record.TryValidateFor(Def("training_dagger"), _catalog, out string error), Is.False,
                "The same word on a training weapon is still refused: it cannot be imbued.");
            Assert.That(error, Does.Contain("imbuing"));
        }

        // ---- S9: the resistance of an equipped necklace ------------------------------------------------------------------------

        [Test]
        public void AnEquippedImbuedNecklace_GivesFifteenPercentOfItsElementAndNothingForTheOthers_ForEveryElement()
        {
            foreach (ImbueElement element in Elements)
            {
                var source = new FakeSource();
                source.Equip(EquipmentSlot.Necklace, Def(Necklace), Record(GemSocketPieceKind.Necklace, default, Imbue(element)));

                ElementalResistanceSet set = Project(source, WeaponSetSlot.SetA);

                foreach (ImbueElement other in Elements)
                    Assert.That(set.Get(other), other == element ? Is.EqualTo(Resistance).Within(0.00001f) : Is.EqualTo(0f), $"{element} necklace, {other}");
            }
        }

        [Test]
        public void EveryNecklaceTemplate_GivesTheSameResistance_TheTemplateDoesNotMatter()
        {
            foreach (string id in NecklaceIds)
            {
                var source = new FakeSource();
                source.Equip(EquipmentSlot.Necklace, Def(id), Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Lightning)));

                Assert.That(Project(source, WeaponSetSlot.SetA).Get(ImbueElement.Lightning), Is.EqualTo(Resistance).Within(0.00001f), id);
            }
        }

        [Test]
        public void ANecklaceWithItsSocketAndAGem_StillGivesTheResistanceOfItsImbuing()
        {
            var source = new FakeSource();
            source.Equip(EquipmentSlot.Necklace, Def(Necklace), Record(GemSocketPieceKind.Necklace, Sockets(1, Fortitude), Imbue(ImbueElement.Toxic)));

            Assert.That(Project(source, WeaponSetSlot.SetA).Get(ImbueElement.Toxic), Is.EqualTo(Resistance).Within(0.00001f));
        }

        [Test]
        public void APlainNecklace_AndAnEmptySlot_GiveNoResistance_AndUnequippingTakesTheResistanceAway()
        {
            var empty = new FakeSource();
            var plain = new FakeSource();
            plain.Equip(EquipmentSlot.Necklace, Def(Necklace), default);
            var imbued = new FakeSource();
            imbued.Equip(EquipmentSlot.Necklace, Def(Necklace), Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Fire)));
            var projection = new EquippedElementalResistanceProjection();

            Assert.That(Project(projection, imbued, WeaponSetSlot.SetA, 1).Get(ImbueElement.Fire), Is.EqualTo(Resistance).Within(0.00001f));
            Assert.That(Project(projection, empty, WeaponSetSlot.SetA, 2).Get(ImbueElement.Fire), Is.Zero, "The necklace was unequipped: a new equipment revision.");
            Assert.That(Project(projection, plain, WeaponSetSlot.SetA, 3).Get(ImbueElement.Fire), Is.Zero, "A necklace without an imbuing gives nothing.");
        }

        // ---- S10: stacking and the cap -----------------------------------------------------------------------------------------

        [Test]
        public void ANecklaceAndAnArmorPiece_OfTheSameElement_GiveOneMinusPoint85Squared_WhicheverArmorPiece()
        {
            var armor = new (EquipmentSlot Slot, string Id, GemSocketPieceKind Kind)[]
            {
                (EquipmentSlot.Helmet, "heavy_armor_helmet", GemSocketPieceKind.Helmet),
                (EquipmentSlot.Armor, "heavy_armor_breastplate", GemSocketPieceKind.Chest),
                (EquipmentSlot.Gloves, "heavy_armor_gauntlets", GemSocketPieceKind.Gloves),
                (EquipmentSlot.Boots, "heavy_armor_leg_plate", GemSocketPieceKind.Boots)
            };
            foreach (var piece in armor)
            {
                var source = new FakeSource();
                source.Equip(EquipmentSlot.Necklace, Def(Necklace), Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Ice)));
                source.Equip(piece.Slot, Def(piece.Id), Record(piece.Kind, default, Imbue(ImbueElement.Ice)));

                Assert.That(Project(source, WeaponSetSlot.SetA).Get(ImbueElement.Ice), Is.EqualTo(1f - 0.85f * 0.85f).Within(0.0001f), piece.Id);
            }
        }

        [Test]
        public void ANecklaceAndAnArmorPieceOfOtherElements_EachCountOnlyForItsOwn()
        {
            var source = new FakeSource();
            source.Equip(EquipmentSlot.Necklace, Def(Necklace), Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Ice)));
            source.Equip(EquipmentSlot.Helmet, Def("heavy_armor_helmet"), Record(GemSocketPieceKind.Helmet, default, Imbue(ImbueElement.Fire)));

            ElementalResistanceSet set = Project(source, WeaponSetSlot.SetA);

            Assert.That(set.Get(ImbueElement.Ice), Is.EqualTo(Resistance).Within(0.0001f));
            Assert.That(set.Get(ImbueElement.Fire), Is.EqualTo(Resistance).Within(0.0001f));
            Assert.That(set.Get(ImbueElement.Toxic), Is.Zero);
        }

        [Test]
        public void EveryResistanceGivingPieceImbuedWithTheSameElement_NeverExceedsTheCap()
        {
            // The necklace is the sixth resistance-giving piece: four armor pieces, the shield of the active Weapon Set and the necklace.
            var source = new FakeSource();
            source.Equip(EquipmentSlot.Necklace, Def(Necklace), Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Fire)));
            source.Equip(EquipmentSlot.Helmet, Def("heavy_armor_helmet"), Record(GemSocketPieceKind.Helmet, default, Imbue(ImbueElement.Fire)));
            source.Equip(EquipmentSlot.Armor, Def("heavy_armor_breastplate"), Record(GemSocketPieceKind.Chest, default, Imbue(ImbueElement.Fire)));
            source.Equip(EquipmentSlot.Gloves, Def("heavy_armor_gauntlets"), Record(GemSocketPieceKind.Gloves, default, Imbue(ImbueElement.Fire)));
            source.Equip(EquipmentSlot.Boots, Def("heavy_armor_leg_plate"), Record(GemSocketPieceKind.Boots, default, Imbue(ImbueElement.Fire)));
            source.Equip(EquipmentSlot.WeaponSetAOffHand, Def("shield"), Record(GemSocketPieceKind.Shield, default, Imbue(ImbueElement.Fire)));

            float fire = Project(source, WeaponSetSlot.SetA).Get(ImbueElement.Fire);

            Assert.That(fire, Is.EqualTo(1f - (float)System.Math.Pow(0.85, 6)).Within(0.0001f), "Six pieces: 1 - 0.85^6.");
            Assert.That(fire, Is.LessThanOrEqualTo(GemImbuingRules.ElementalResistanceCap));
        }

        [Test]
        public void TheCap_HoldsWhateverTheNumberOfImbuingsTheSetIsGiven()
        {
            var set = default(ElementalResistanceSet);
            for (int count = 1; count <= 12; count++)
            {
                set.Add(Imbue(ImbueElement.Toxic));
                Assert.That(set.Get(ImbueElement.Toxic), Is.LessThanOrEqualTo(GemImbuingRules.ElementalResistanceCap), $"{count} imbuings");
            }

            Assert.That(set.Get(ImbueElement.Toxic), Is.EqualTo(GemImbuingRules.ElementalResistanceCap).Within(0.00001f));
        }

        // ---- S11: the Weapon Set never changes the necklace ------------------------------------------------------------------

        [Test]
        public void TheActiveWeaponSet_NeverChangesTheNecklace_WhileItChangesTheShieldInTheSameTest()
        {
            var source = new FakeSource();
            source.Equip(EquipmentSlot.Necklace, Def(Necklace), Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Ice)));
            source.Equip(EquipmentSlot.WeaponSetAOffHand, Def("shield"), Record(GemSocketPieceKind.Shield, default, Imbue(ImbueElement.Toxic)));
            source.Equip(EquipmentSlot.WeaponSetBOffHand, Def("shield"), Record(GemSocketPieceKind.Shield, default, Imbue(ImbueElement.Ice)));

            ElementalResistanceSet a = Project(source, WeaponSetSlot.SetA, 1);
            ElementalResistanceSet b = Project(source, WeaponSetSlot.SetB, 2);
            ElementalResistanceSet none = Project(source, WeaponSetSlot.None, 3);

            // The necklace's Ice is the 15% of every set; the Set B shield adds a second Ice piece only while Set B is active.
            Assert.That(a.Get(ImbueElement.Ice), Is.EqualTo(Resistance).Within(0.0001f), "Set A: the necklace only.");
            Assert.That(b.Get(ImbueElement.Ice), Is.EqualTo(1f - 0.85f * 0.85f).Within(0.0001f), "Set B: the necklace and the shield.");
            Assert.That(none.Get(ImbueElement.Ice), Is.EqualTo(Resistance).Within(0.0001f), "No active set: the necklace only.");
            // The shield of Set A is the only Toxic source and follows its set.
            Assert.That(a.Get(ImbueElement.Toxic), Is.EqualTo(Resistance).Within(0.0001f));
            Assert.That(b.Get(ImbueElement.Toxic), Is.Zero);
            Assert.That(none.Get(ImbueElement.Toxic), Is.Zero);
        }

        // ---- S13: the ObjectValue of the Raid record ---------------------------------------------------------------------------

        [Test]
        public void TheImbuing_AddsAFixed180ToTheRaidRecordOfTheNecklace_ForEveryElement_WithAndWithoutItsSocketAndGem()
        {
            LootDefinition definition = Def(Necklace);
            foreach (ImbueElement element in Elements)
            {
                Assert.That(Value(definition, default), Is.EqualTo(60), "plain");
                Assert.That(Value(definition, Record(GemSocketPieceKind.Necklace, default, Imbue(element))), Is.EqualTo(60 + 180), $"{element}: 60 -> 240");
                Assert.That(Value(definition, Record(GemSocketPieceKind.Necklace, Sockets(1), Imbue(element))), Is.EqualTo(60 + 60 + 180), $"{element} with its socket: 300");
                Assert.That(Value(definition, Record(GemSocketPieceKind.Necklace, Sockets(1, Fortitude), Imbue(element))), Is.EqualTo(60 + 60 + 20 + 180),
                    $"{element} with its socket and a Fragment");
            }
        }

        [Test]
        public void ReplacingTheImbuing_NeverAccumulatesTheValue()
        {
            LootDefinition definition = Def(Necklace);
            int fire = Value(definition, Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Fire)));
            int toxic = Value(definition, Record(GemSocketPieceKind.Necklace, default, Imbue(ImbueElement.Toxic)));

            Assert.That(toxic, Is.EqualTo(fire));
            Assert.That(fire, Is.EqualTo(60 + 180));
        }

        [Test]
        public void TheTownInstance_OfAnImbuedNecklace_IsValuedLikeItsRaidRecord()
        {
            LootDefinition definition = Def(Necklace);
            foreach (ImbueElement element in Elements)
            {
                var instance = new EquipmentInstance(null, null, 0, Sockets(1, Fortitude), Imbue(element));
                int town = NpcUpgradeRules.GetObjectValue(NpcUpgradeSubject.From(definition, instance, ApplicationStashServiceBootstrapper.ImbueSchemaVersion));

                Assert.That(town, Is.EqualTo(Value(definition, Record(GemSocketPieceKind.Necklace, Sockets(1, Fortitude), Imbue(element)))), element.ToString());
            }
        }

        // ---- helpers -------------------------------------------------------------------------------------------------------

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

        private EquipmentUnitNetworkData Record(GemSocketPieceKind kind, GemSocketSet sockets, EquipmentImbue imbue)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, sockets, 0, imbue, _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private int Value(LootDefinition definition, in EquipmentUnitNetworkData record)
        {
            Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(definition, record, _catalog, out int value), Is.True);
            return value;
        }

        private static ElementalResistanceSet Project(FakeSource source, WeaponSetSlot activeSet, int revision = 1) =>
            Project(new EquippedElementalResistanceProjection(), source, activeSet, revision);

        private static ElementalResistanceSet Project(EquippedElementalResistanceProjection projection, FakeSource source, WeaponSetSlot activeSet, int revision)
        {
            Assert.That(projection.TryGet(source, revision, activeSet, out ElementalResistanceSet set, out string error), Is.True, error);
            return set;
        }

        private sealed class FakeSource : IEquippedUnitSource
        {
            private readonly Dictionary<EquipmentSlot, LootDefinition> _definitions = new();
            private readonly Dictionary<EquipmentSlot, EquipmentUnitNetworkData> _records = new();

            public void Equip(EquipmentSlot slot, LootDefinition definition, EquipmentUnitNetworkData record)
            {
                _definitions[slot] = definition;
                _records[slot] = record;
            }

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition) => _definitions.TryGetValue(slot, out definition);

            public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
            {
                _records.TryGetValue(slot, out record);
                return EquipmentSlotRules.IsEquipmentSlot(slot);
            }
        }
    }
}
#endif

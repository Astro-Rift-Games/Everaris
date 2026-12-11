#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-348 T3 (S7), TASK-363: the elemental imbuing travels in <see cref="EquipmentUnitNetworkData"/> word 1 (bit 26 imbued flag,
    /// 27 to 28 reserved, 29 to 30 element index, 31 reserved) for every piece kind, without a new field and without changing the
    /// record size. Imbuings have no level, so the flag is what tells a Fire imbuing (index 0) from no imbuing.
    /// Expected words are written out as literals from the layout, never computed by the encoder under test.
    /// A training weapon cannot be told from the record alone: the template-aware <c>TryValidateFor</c> rejects it.
    /// </summary>
    public sealed class ImbuingRecordTransportTests
    {
        private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private static readonly GemSocketPieceKind[] AllKinds =
        {
            GemSocketPieceKind.Weapon, GemSocketPieceKind.Shield, GemSocketPieceKind.Chest,
            GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots, GemSocketPieceKind.Necklace
        };

        private static readonly ImbueElement[] Elements =
            { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic };

        private static LootDefinition Define(string id)
        {
            Assert.That(Catalog.TryGet(id, out LootDefinition definition), Is.True, id);
            return definition;
        }

        private static GemSocketSet Sockets(GemSocketPieceKind kind, int count)
        {
            if (count == 0) return default;
            Assert.That(GemSocketSet.TryCreate(kind, count, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        /// <summary>A record of any kind: scaling-free weapon (the weapon keeps its imbuing in its modifiers) or shield or armor.</summary>
        private static EquipmentUnitNetworkData Record(GemSocketPieceKind kind, EquipmentImbue imbue, int sockets = 0, int armorLevel = 0)
        {
            string error;
            EquipmentUnitNetworkData record;
            if (kind == GemSocketPieceKind.Weapon)
            {
                Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, Sockets(kind, sockets), imbue,
                    out WeaponInstanceModifiers modifiers, out error), Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, Catalog, out record, out error),
                    Is.True, error);
                return record;
            }

            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, Sockets(kind, sockets), armorLevel, imbue, Catalog, out record, out error),
                Is.True, error);
            return record;
        }

        private static bool Resolve(GemSocketPieceKind kind, EquipmentUnitNetworkData record, out EquipmentImbue imbue, out string error)
        {
            imbue = default;
            if (kind == GemSocketPieceKind.Weapon)
            {
                bool ok = record.TryResolveWeapon(CharacterAttribute.Strength, Catalog, out WeaponInstanceModifiers modifiers, out error);
                imbue = modifiers.Imbue;
                return ok;
            }

            return record.TryResolve(kind, Catalog, out _, out _, out imbue, out error);
        }

        // ---- layout: literal words ---------------------------------------------------------------------------------------

        [TestCase(ImbueElement.Fire, 0x04000000)]
        [TestCase(ImbueElement.Ice, 0x24000000)]
        [TestCase(ImbueElement.Lightning, 0x44000000)]
        [TestCase(ImbueElement.Toxic, 0x64000000)]
        public void Layout_PutsTheImbuedFlagInBit26_AndTheElementIndexInBits29To30_ForEveryKind(ImbueElement element, int word1)
        {
            foreach (GemSocketPieceKind kind in AllKinds)
            {
                EquipmentUnitNetworkData record = Record(kind, new EquipmentImbue(element));

                Assert.That(record.Word0, Is.Zero, kind.ToString());
                Assert.That(record.Word1, Is.EqualTo(word1), kind.ToString());
                Assert.That(record.IsEmpty, Is.False, "An imbued unit is never the plain record.");
            }
        }

        [Test]
        public void Layout_SitsBesideTheArmorLevelAndTheSockets_WithoutDisturbingThem()
        {
            // Chest: 5 empty sockets (count 5 << 12), armor level 3 (3 << 24), imbued Toxic (1 << 26 | 3 << 29).
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Chest, new EquipmentImbue(ImbueElement.Toxic), sockets: 5, armorLevel: 3);

            Assert.That(record.Word0, Is.EqualTo(0x5000));
            Assert.That(record.Word1, Is.EqualTo(0x67000000));
            Assert.That(record.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Toxic)));
            Assert.That(record.TryResolve(GemSocketPieceKind.Chest, Catalog, out GemSocketSet sockets, out int level, out EquipmentImbue imbue, out string error),
                Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(5));
            Assert.That(level, Is.EqualTo(3));
            Assert.That(imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Toxic)));
        }

        [Test]
        public void TheRecord_StillUsesExactlyTwoFusionWords() =>
            Assert.That(Fusion.NetworkStructUtils.GetWordCount<EquipmentUnitNetworkData>(), Is.EqualTo(2));

        // ---- every kind and element -----------------------------------------------------------------------------------------

        [Test]
        public void EveryKindAndElement_RoundTripsThroughTheRecord()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
                foreach (ImbueElement element in Elements)
                {
                    var imbue = new EquipmentImbue(element);
                    EquipmentUnitNetworkData record = Record(kind, imbue);

                    Assert.That(record.HasImbue, Is.True, $"{kind} {imbue}");
                    Assert.That(record.Imbue, Is.EqualTo(imbue), $"{kind} {imbue}");
                    Assert.That(record.TryGetImbue(out EquipmentImbue read, out string error), Is.True, error);
                    Assert.That(read, Is.EqualTo(imbue));
                    Assert.That(Resolve(kind, record, out EquipmentImbue decoded, out error), Is.True, $"{kind} {imbue}: {error}");
                    Assert.That(decoded, Is.EqualTo(imbue), $"{kind} {imbue}");
                }
        }

        [Test]
        public void AFireImbuing_IsNeverTheEmptyRecord_BecauseItsElementIndexIsZero()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
            {
                EquipmentUnitNetworkData fire = Record(kind, new EquipmentImbue(ImbueElement.Fire));

                Assert.That(fire.Word1, Is.EqualTo(1 << 26), $"{kind}: the imbued flag is the only bit set");
                Assert.That(fire.IsEmpty, Is.False, kind.ToString());
                Assert.That(fire.HasImbue, Is.True, kind.ToString());
                Assert.That(fire.Imbue.Element, Is.EqualTo(ImbueElement.Fire), kind.ToString());
                Assert.That(fire, Is.Not.EqualTo(default(EquipmentUnitNetworkData)));
            }
        }

        [Test]
        public void ThePlainRecord_HasNoImbuing()
        {
            Assert.That(default(EquipmentUnitNetworkData).HasImbue, Is.False);
            Assert.That(default(EquipmentUnitNetworkData).Imbue, Is.EqualTo(EquipmentImbue.None));
            Assert.That(default(EquipmentUnitNetworkData).TryGetImbue(out EquipmentImbue imbue, out string error), Is.True, error);
            Assert.That(imbue.IsPresent, Is.False);
            // An armor level or a socket alone is not an imbuing.
            Assert.That(Record(GemSocketPieceKind.Helmet, default, sockets: 1, armorLevel: 3).HasImbue, Is.False);
        }

        [Test]
        public void TwoUnitsThatDifferOnlyInTheImbuing_AreDifferentRecords()
        {
            var records = new List<EquipmentUnitNetworkData> { Record(GemSocketPieceKind.Shield, default, sockets: 2) };
            foreach (ImbueElement element in Elements) records.Add(Record(GemSocketPieceKind.Shield, new EquipmentImbue(element), sockets: 2));

            for (int first = 0; first < records.Count; first++)
                for (int second = first + 1; second < records.Count; second++)
                    Assert.That(records[first], Is.Not.EqualTo(records[second]), $"{first} and {second} never merge into one unit.");
        }

        // ---- bit-identical for a unit without an imbuing (one regression per touched encode function) -----------------

        [Test]
        public void TryCreateWeapon_WithoutAnImbuing_WritesTheSameWordsAsBefore()
        {
            // Two empty sockets: count 2 in bits 12 to 14 of word 0, nothing else.
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Weapon, default, sockets: 2);

            Assert.That(record.Word0, Is.EqualTo(0x2000));
            Assert.That(record.Word1, Is.Zero);
        }

        [Test]
        public void TryCreate_WithoutAnImbuing_WritesTheSameWordsAsBefore_ThroughBothOverloads()
        {
            // Helmet: one empty socket (1 << 12) and armor level 2 (2 << 24).
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Helmet, Sockets(GemSocketPieceKind.Helmet, 1), 2, Catalog,
                out EquipmentUnitNetworkData legacy, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Helmet, Sockets(GemSocketPieceKind.Helmet, 1), 2,
                EquipmentImbue.None, Catalog, out EquipmentUnitNetworkData withNone, out error), Is.True, error);

            Assert.That(legacy.Word0, Is.EqualTo(0x1000));
            Assert.That(legacy.Word1, Is.EqualTo(0x02000000));
            Assert.That(withNone, Is.EqualTo(legacy));
        }

        [Test]
        public void ThePlainUnit_OfEveryKind_IsStillTheZeroRecord()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
                Assert.That(Record(kind, default).IsEmpty, Is.True, kind.ToString());
        }

        [Test]
        public void TryResolve_WithoutAnImbuing_ReturnsTheSameSocketsAndLevelAsBefore_ThroughBothOverloads()
        {
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Gloves, default, sockets: 2, armorLevel: 1);

            Assert.That(record.TryResolve(GemSocketPieceKind.Gloves, Catalog, out GemSocketSet sockets, out int level, out string error), Is.True, error);
            Assert.That(record.TryResolve(GemSocketPieceKind.Gloves, Catalog, out GemSocketSet other, out int otherLevel, out EquipmentImbue imbue, out error),
                Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(2));
            Assert.That(level, Is.EqualTo(1));
            Assert.That(other.Count, Is.EqualTo(2));
            Assert.That(otherLevel, Is.EqualTo(1));
            Assert.That(imbue.IsPresent, Is.False);
        }

        [Test]
        public void TheSocketProjection_StillDecodesAnImbuedRecord_AndIgnoresTheImbuing()
        {
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Shield, new EquipmentImbue(ImbueElement.Ice), sockets: 3);

            Assert.That(record.TryResolve(GemSocketPieceKind.Shield, Catalog, out GemSocketSet sockets, out int level, out string error), Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(3));
            Assert.That(level, Is.Zero);
        }

        // ---- rejections --------------------------------------------------------------------------------------------------

        [Test]
        public void Bit31_StaysReserved_WithAndWithoutAnImbuing()
        {
            int fireOne = 0x04000000;
            foreach (GemSocketPieceKind kind in AllKinds)
                foreach (int word1 in new[] { 1 << 31, (1 << 31) | fireOne })
                {
                    Assert.That(Resolve(kind, EquipmentUnitNetworkData.FromWords(0, word1), out EquipmentImbue imbue, out string error), Is.False,
                        $"{kind} 0x{word1:X8}");
                    Assert.That(error, Does.Contain("reserved"), kind.ToString());
                    Assert.That(imbue.IsPresent, Is.False, "A rejected record leaves no output.");
                }
        }

        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public void ALegacyRecordThatStillCarriesLevelBits_IsRejected_ForEveryKind_NeverReadAsAnImbuing(int level)
        {
            foreach (GemSocketPieceKind kind in AllKinds)
            {
                var record = EquipmentUnitNetworkData.FromWords(0, (level << 26) | (1 << 29));

                Assert.That(record.TryGetImbue(out EquipmentImbue imbue, out string error), Is.False, $"{kind} level {level}");
                Assert.That(Resolve(kind, record, out _, out error), Is.False, $"{kind} level {level}");
                Assert.That(imbue.IsPresent, Is.False);
            }
        }

        [TestCase(5)]
        [TestCase(6)]
        [TestCase(7)]
        public void AnImbuingLevelOfFiveToSeven_IsRejected_ForEveryKind_NeverClamped(int level)
        {
            foreach (GemSocketPieceKind kind in AllKinds)
            {
                var record = EquipmentUnitNetworkData.FromWords(0, level << 26);

                Assert.That(Resolve(kind, record, out _, out string error), Is.False, $"{kind} level {level}");
                Assert.That(error, Does.Contain("reserved"), kind.ToString());
                Assert.That(record.TryGetImbue(out EquipmentImbue imbue, out _), Is.False);
                Assert.That(imbue.IsPresent, Is.False);
                Assert.That(record.HasImbue, Is.True, "The bits are set, so the record is never read as plain.");
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void ElementBitsWithoutTheImbuedFlag_AreRejected_ForEveryKind(int elementIndex)
        {
            foreach (GemSocketPieceKind kind in AllKinds)
            {
                var record = EquipmentUnitNetworkData.FromWords(0, elementIndex << 29);

                Assert.That(Resolve(kind, record, out _, out string error), Is.False, $"{kind} element {elementIndex}");
                Assert.That(error, Does.Contain("without the imbuing flag"), kind.ToString());
                Assert.That(record.HasImbue, Is.True, "The bits are set, so the record is not read as plain.");
            }
        }

        [Test]
        public void AnImbuingThatIsNotValid_IsRejectedByEveryEncoder_AndLeavesNoRecord()
        {
            var invalid = new[]
            {
                new EquipmentImbue((ImbueElement)99)
            };
            foreach (EquipmentImbue imbue in invalid)
                foreach (GemSocketPieceKind kind in new[]
                    { GemSocketPieceKind.Shield, GemSocketPieceKind.Chest, GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots })
                {
                    Assert.That(EquipmentUnitNetworkData.TryCreate(kind, default, 0, imbue, Catalog, out EquipmentUnitNetworkData data, out string error),
                        Is.False, $"{kind} {imbue}");
                    Assert.That(error, Is.Not.Empty);
                    Assert.That(data.IsEmpty, Is.True);
                }
        }

        [Test]
        public void TheWeaponEntryPoint_RefusesAWeaponThroughTheNonWeaponCreate_EvenWithAnImbuing()
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Weapon, default, 0, new EquipmentImbue(ImbueElement.Fire),
                Catalog, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("TryCreateWeapon"));
        }

        [Test]
        public void ALevelOnAShieldOrWeapon_StillIsRejected_EvenBesideAnImbuing()
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Shield, default, 1, new EquipmentImbue(ImbueElement.Fire),
                Catalog, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("level"));
            // The armor level bits (24 to 25) of a weapon or shield record stay invalid whatever the imbuing bits say.
            Assert.That(Resolve(GemSocketPieceKind.Weapon, EquipmentUnitNetworkData.FromWords(0, (1 << 24) | 0x04000000), out _, out _), Is.False);
            Assert.That(Resolve(GemSocketPieceKind.Shield, EquipmentUnitNetworkData.FromWords(0, (1 << 24) | 0x04000000), out _, out _), Is.False);
        }

        // ---- the template decides which pieces may be imbued ----------------------------------------------------------------

        [TestCase("arming_sword")]
        [TestCase("shield")]
        [TestCase("heavy_armor_breastplate")]
        [TestCase("light_armor_gloves")]
        [TestCase("heavy_armor_helmet")]
        [TestCase("army_ranger_trousers")]
        public void AnImbuedRecord_IsValid_ForAPhysicalWeaponAShieldAndEveryArmorPiece(string lootId)
        {
            LootDefinition definition = Define(lootId);
            Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
            EquipmentUnitNetworkData record = Record(kind, new EquipmentImbue(ImbueElement.Lightning));

            Assert.That(record.TryValidateFor(definition, Catalog, out string error), Is.True, error);
        }

        [TestCase("magic_wand")]
        [TestCase("magic_staff")]
        [TestCase("spell_book")]
        [TestCase("magic_sword")]
        [TestCase("magic_cinquedea")]
        public void AnImbuedRecord_IsValid_ForAMagicWeapon_S6(string lootId)
        {
            LootDefinition definition = Define(lootId);
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Weapon, new EquipmentImbue(ImbueElement.Fire));

            Assert.That(record.TryValidateFor(definition, Catalog, out string error), Is.True, error);
        }

        [TestCase("training_short_sword")]
        [TestCase("training_dagger")]
        [TestCase("training_wand")]
        public void AnImbuedRecord_IsRejected_ForATrainingWeapon_NeverStripped(string lootId)
        {
            LootDefinition definition = Define(lootId);
            EquipmentUnitNetworkData imbued = Record(GemSocketPieceKind.Weapon, new EquipmentImbue(ImbueElement.Fire));
            EquipmentUnitNetworkData sockets = Record(GemSocketPieceKind.Weapon, default, sockets: 1);

            Assert.That(imbued.TryValidateFor(definition, Catalog, out string error), Is.False, lootId);
            Assert.That(error, Does.Contain("imbuing"));
            Assert.That(sockets.TryValidateFor(definition, Catalog, out error), Is.True, error + " (the same weapon without an imbuing is valid)");
            Assert.That(default(EquipmentUnitNetworkData).TryValidateFor(definition, Catalog, out error), Is.True, error);
        }

        [Test]
        public void AnInvalidImbuingRecord_IsRejectedByTheTemplateValidation_WithTheDecodeError()
        {
            LootDefinition shield = Define("shield");

            Assert.That(EquipmentUnitNetworkData.FromWords(0, 6 << 26).TryValidateFor(shield, Catalog, out string error), Is.False);
            Assert.That(error, Does.Contain("level"));
            Assert.That(EquipmentUnitNetworkData.FromWords(0, 1 << 31).TryValidateFor(shield, Catalog, out error), Is.False);
            Assert.That(error, Does.Contain("reserved"));
        }

        [Test]
        public void ANonEquipmentTemplate_NeverHoldsAnImbuedRecord()
        {
            LootDefinition gem = Define("GEM_FORTITUDE_FRAGMENT");
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Shield, new EquipmentImbue(ImbueElement.Fire));

            Assert.That(record.TryValidateFor(gem, Catalog, out string error), Is.False);
            Assert.That(error, Does.Contain("equipment template"));
        }

        [Test]
        public void TheKindRule_AllowsEveryPieceKindThatCanBeImbued()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
                Assert.That(GemImbuingRules.IsEligiblePiece(kind), Is.True, kind.ToString());
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Weapon, isTrainingWeapon: true), Is.False);
        }

        // ---- the one-word weapon carrier cannot hold it -----------------------------------------------------------------------

        [Test]
        public void TheOneWordWeaponCarrier_ReportsAnImbuedWeaponUnrepresentable_LikeAWeaponWithFourSockets()
        {
            EquipmentUnitNetworkData imbued = Record(GemSocketPieceKind.Weapon, new EquipmentImbue(ImbueElement.Ice));
            EquipmentUnitNetworkData fourSockets = Record(GemSocketPieceKind.Weapon, default, sockets: 4);

            Assert.That(WeaponInstanceModifiersNetworkData.TryFromRecord(imbued, out WeaponInstanceModifiersNetworkData word, out string error), Is.False);
            Assert.That(error, Does.Contain("Raid").And.Contain("imbuing"));
            Assert.That(word.IsEmpty, Is.True);
            Assert.That(imbued.TryNarrow(out word, out error), Is.False);
            Assert.That(WeaponInstanceModifiersNetworkData.FromRecordOrUnrepresentable(imbued), Is.EqualTo(WeaponInstanceModifiersNetworkData.Unrepresentable));
            Assert.That(WeaponInstanceModifiersNetworkData.FromRecordOrUnrepresentable(fourSockets), Is.EqualTo(WeaponInstanceModifiersNetworkData.Unrepresentable),
                "The same answer as for a weapon with three or four sockets.");
            Assert.That(WeaponInstanceModifiersNetworkData.Unrepresentable.TryWiden(out _, out _), Is.False);
        }

        [Test]
        public void TheOneWordWeaponCarrier_RefusesToEncodeAnImbuedWeapon_NeverDroppingTheImbuing()
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, default, new EquipmentImbue(ImbueElement.Fire),
                out WeaponInstanceModifiers imbued, out string error), Is.True, error);

            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(imbued, CharacterAttribute.Strength, Catalog, out WeaponInstanceModifiersNetworkData word, out error), Is.False);
            Assert.That(error, Does.Contain("imbuing"));
            Assert.That(word.IsEmpty, Is.True);
        }

        [Test]
        public void TheOneWordCarrier_StillCarriesAPlainWeaponWithTwoSockets()
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, Sockets(GemSocketPieceKind.Weapon, 2),
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);

            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(modifiers, CharacterAttribute.Strength, Catalog, out WeaponInstanceModifiersNetworkData word, out error),
                Is.True, error);
            Assert.That(word.PackedValue, Is.EqualTo(2 << 12));
        }

        [Test]
        public void AShieldOrArmorRecordThatCarriesOnlyAnImbuing_CannotCrossIntoTheWeaponWord()
        {
            foreach (GemSocketPieceKind kind in new[] { GemSocketPieceKind.Shield, GemSocketPieceKind.Chest, GemSocketPieceKind.Boots })
            {
                EquipmentUnitNetworkData record = Record(kind, new EquipmentImbue(ImbueElement.Toxic));

                Assert.That(WeaponInstanceModifiersNetworkData.TryFromUnit(record, kind, out WeaponInstanceModifiersNetworkData word, out string error), Is.False, kind.ToString());
                Assert.That(error, Does.Contain("imbuing"));
                Assert.That(word.IsEmpty, Is.True);
            }
        }

        // ---- the Raid admission gate of the Town model ----------------------------------------------------------------------

        [Test]
        public void TheRaidTransportGate_AcceptsAnImbuedPiece_OfEveryShape()
        {
            var fire2 = new EquipmentImbue(ImbueElement.Fire);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, default, fire2,
                out WeaponInstanceModifiers weapon, out string error), Is.True, error);
            var pieces = new[]
            {
                new EquipmentInstance(null, weapon),
                new EquipmentInstance(null, null, 0, default, fire2, GemSocketPieceKind.Shield),
                new EquipmentInstance(null, null, 2, default, fire2, GemSocketPieceKind.Chest),
                new EquipmentInstance(null, null, 0, Sockets(GemSocketPieceKind.Helmet, 1), fire2)
            };

            foreach (EquipmentInstance piece in pieces)
                Assert.That(piece.TryValidateRaidTransport(out error), Is.True, error);
        }

        // ---- Raid socketing keeps the imbuing -----------------------------------------------------------------------------------

        [TestCase("shield", "GEM_FORTITUDE_FRAGMENT")]
        [TestCase("heavy_armor_helmet", "GEM_FORTITUDE_FRAGMENT")]
        [TestCase("heavy_armor_breastplate", "GEM_FORTITUDE_FRAGMENT")]
        [TestCase("arming_sword", "GEM_AGILITY_FRAGMENT")]
        public void SocketingAGemInTheRaid_KeepsTheImbuingOfThePiece(string pieceId, string gemId)
        {
            LootDefinition piece = Define(pieceId);
            LootDefinition gem = Define(gemId);
            Assert.That(GemSocketRules.TryGetPieceKind(piece.Category, out GemSocketPieceKind kind), Is.True);
            var imbue = new EquipmentImbue(ImbueElement.Ice);
            EquipmentUnitNetworkData record = Record(kind, imbue, sockets: 1);

            RaidGemSocketFailure failure = RaidGemSocketRules.TryPlan(gem, piece, record, Catalog, out EquipmentUnitNetworkData installed);

            Assert.That(failure, Is.EqualTo(RaidGemSocketFailure.None));
            Assert.That(installed.Imbue, Is.EqualTo(imbue), "The imbuing survives the socketing.");
            Assert.That(installed, Is.Not.EqualTo(record), "The gem is in the socket.");
            Assert.That(installed.Word0, Is.Not.EqualTo(record.Word0));
            Assert.That(installed.Word1, Is.EqualTo(record.Word1), "Only the socket bits of word 0 changed.");
        }

        [Test]
        public void SocketingAGemInAPieceWithoutAnImbuing_StillWritesNoImbuing()
        {
            LootDefinition shield = Define("shield");
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Shield, default, sockets: 1);

            Assert.That(RaidGemSocketRules.TryPlan(Define("GEM_FORTITUDE_FRAGMENT"), shield, record, Catalog, out EquipmentUnitNetworkData installed),
                Is.EqualTo(RaidGemSocketFailure.None));
            Assert.That(installed.HasImbue, Is.False);
            Assert.That(installed.Word1, Is.Zero);
        }
    }
}
#endif

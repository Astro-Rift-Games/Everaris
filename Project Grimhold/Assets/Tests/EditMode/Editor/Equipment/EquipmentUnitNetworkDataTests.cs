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
    /// TASK-344 T6a-1 (S7, S8, S10, S12): <see cref="EquipmentUnitNetworkData"/>, the two-word record that carries the gem
    /// sockets of every equipment piece (and the armor level) through the Raid. Layout, round trips, the reject-never-truncate
    /// matrix, and the golden proof that the one-word weapon carrier stays equivalent to the record.
    /// </summary>
    public sealed class EquipmentUnitNetworkDataTests
    {
        private const string PlainId = "B_PLAIN";
        private const string FireId = "C_FIRE_FRAGMENT";
        private static readonly string[] GemIds = { "GEM_T_0", "GEM_T_1", "GEM_T_2", "GEM_T_3", "GEM_T_4" };

        private readonly List<Object> _created = new();
        private LootDefinitionCatalog _catalog;

        private static readonly GemSocketPieceKind[] AllKinds =
        {
            GemSocketPieceKind.Weapon, GemSocketPieceKind.Shield, GemSocketPieceKind.Chest,
            GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots, GemSocketPieceKind.Necklace
        };

        private static readonly GemSocketPieceKind[] NonWeaponKinds =
        {
            GemSocketPieceKind.Shield, GemSocketPieceKind.Chest, GemSocketPieceKind.Gloves,
            GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots, GemSocketPieceKind.Necklace
        };

        private static readonly GemSocketPieceKind[] ArmorKinds =
        {
            GemSocketPieceKind.Chest, GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots
        };

        public enum Pattern { Empty, Filled, EmptyFirstGemLast }

        [SetUp]
        public void SetUp() => _catalog = CreateCatalog(0);

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        // ---- layout -------------------------------------------------------------------------------------------------

        [Test]
        public void Record_UsesExactlyTwoFusionWords() =>
            Assert.That(Fusion.NetworkStructUtils.GetWordCount<EquipmentUnitNetworkData>(), Is.EqualTo(2));

        [Test]
        public void Default_IsTheAllZeroPlainRecord()
        {
            EquipmentUnitNetworkData data = default;

            Assert.That(data.Word0, Is.Zero);
            Assert.That(data.Word1, Is.Zero);
            Assert.That(data.IsEmpty, Is.True);
            Assert.That(EquipmentUnitNetworkData.FromWords(0, 0), Is.EqualTo(data));
        }

        [Test]
        public void Layout_PlacesCountGemsAndLevelInTheDocumentedBits()
        {
            // Catalog indices: B_PLAIN 0, C_FIRE_FRAGMENT 1, GEM_T_0..4 2..6, so the fields hold 3..7.
            GemSocketSet five = Sockets(GemSocketPieceKind.Chest, 5, Pattern.Filled);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, five, 3, _catalog, out var data, out string error),
                Is.True, error);

            Assert.That(data.Word0, Is.EqualTo((5 << 12) | (3 << 16) | (4 << 24)));
            Assert.That(data.Word1, Is.EqualTo(5 | (6 << 8) | (7 << 16) | (3 << 24)));
        }

        [Test]
        public void Layout_KeepsWeaponScalingInTheLowTwelveBitsOfWordZero()
        {
            WeaponInstanceModifiers weapon = Weapon(CharacterAttribute.Dexterity, WeaponScalingGrade.A,
                CharacterAttribute.Luck, WeaponScalingGrade.E, Sockets(GemSocketPieceKind.Weapon, 4, Pattern.Filled));

            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(weapon, CharacterAttribute.Dexterity, _catalog,
                out var data, out string error), Is.True, error);

            int primary = (int)CharacterAttribute.Dexterity | ((int)WeaponScalingGrade.A << 3);
            int secondary = (int)CharacterAttribute.Luck | ((int)WeaponScalingGrade.E << 3);
            Assert.That(data.Word0 & 0xFFF, Is.EqualTo(primary | (secondary << 6)));
            Assert.That((data.Word0 >> 12) & 7, Is.EqualTo(4));
            Assert.That(data.Word1 & 0xFF, Is.EqualTo(5), "gem 3");
            Assert.That((data.Word1 >> 8) & 0xFF, Is.EqualTo(6), "gem 4");
            Assert.That((data.Word1 >> 16) & 0xFF, Is.Zero, "gem 5 does not exist on a weapon");
        }

        // ---- round trips --------------------------------------------------------------------------------------------

        [Test]
        public void RoundTrip_EveryKindEveryCountEveryPattern_KeepsTheSocketsExactly()
        {
            foreach (GemSocketPieceKind kind in NonWeaponKinds)
            foreach (Pattern pattern in Enum.GetValues(typeof(Pattern)))
            for (int count = 0; count <= GemSocketRules.MaxSockets(kind); count++)
            {
                GemSocketSet sockets = Sockets(kind, count, pattern);
                string label = $"{kind} count {count} {pattern}";

                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, sockets, 0, _catalog, out var data, out string error),
                    Is.True, $"{label}: {error}");
                Assert.That(data.TryResolve(kind, _catalog, out GemSocketSet resolved, out int level, out error),
                    Is.True, $"{label}: {error}");

                Assert.That(resolved, Is.EqualTo(sockets), label);
                Assert.That(level, Is.Zero, label);
            }
        }

        [Test]
        public void RoundTrip_Weapon_ZeroToFourSocketsWithAndWithoutScaling()
        {
            foreach (bool scaled in new[] { false, true })
            foreach (Pattern pattern in Enum.GetValues(typeof(Pattern)))
            for (int count = 0; count <= 4; count++)
            {
                GemSocketSet sockets = Sockets(GemSocketPieceKind.Weapon, count, pattern);
                WeaponInstanceModifiers source = scaled
                    ? Weapon(CharacterAttribute.Strength, WeaponScalingGrade.B, CharacterAttribute.Luck, WeaponScalingGrade.D, sockets)
                    : Weapon(CharacterAttribute.Strength, WeaponScalingGrade.None, CharacterAttribute.Luck, WeaponScalingGrade.None, sockets);
                string label = $"weapon scaled {scaled} count {count} {pattern}";

                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(source, CharacterAttribute.Strength, _catalog,
                    out var data, out string error), Is.True, $"{label}: {error}");
                Assert.That(data.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out WeaponInstanceModifiers resolved,
                    out error), Is.True, $"{label}: {error}");

                Assert.That(resolved.GemSockets, Is.EqualTo(sockets), label);
                Assert.That(resolved.Primary, Is.EqualTo(source.Primary), label);
                Assert.That(resolved.Secondary, Is.EqualTo(source.Secondary), label);
            }
        }

        [Test]
        public void RoundTrip_ArmorLevelZeroToThree_FourArmorKinds_WithAndWithoutSockets()
        {
            foreach (GemSocketPieceKind kind in ArmorKinds)
            for (int level = 0; level <= 3; level++)
            for (int count = 0; count <= GemSocketRules.MaxSockets(kind); count++)
            {
                GemSocketSet sockets = Sockets(kind, count, Pattern.Filled);
                string label = $"{kind} level {level} count {count}";

                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, sockets, level, _catalog, out var data, out string error),
                    Is.True, $"{label}: {error}");
                Assert.That(data.TryResolve(kind, _catalog, out GemSocketSet resolved, out int resolvedLevel, out error),
                    Is.True, $"{label}: {error}");

                Assert.That(resolvedLevel, Is.EqualTo(level), label);
                Assert.That(resolved, Is.EqualTo(sockets), label);
                Assert.That((data.Word1 >> 24) & 3, Is.EqualTo(level), label);
            }
        }

        [TestCase(GemSocketPieceKind.Weapon)]
        [TestCase(GemSocketPieceKind.Shield)]
        [TestCase(GemSocketPieceKind.Chest)]
        [TestCase(GemSocketPieceKind.Gloves)]
        [TestCase(GemSocketPieceKind.Helmet)]
        [TestCase(GemSocketPieceKind.Boots)]
        [TestCase(GemSocketPieceKind.Necklace)]
        public void AllZeroRecord_IsThePlainUnitOfEveryKind(GemSocketPieceKind kind)
        {
            EquipmentUnitNetworkData zero = default;

            if (kind == GemSocketPieceKind.Weapon)
            {
                Assert.That(zero.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out var weapon, out string weaponError),
                    Is.True, weaponError);
                Assert.That(weapon.HasPrimary, Is.False);
                Assert.That(weapon.HasSecondary, Is.False);
                Assert.That(weapon.GemSocketCount, Is.Zero);
                return;
            }

            Assert.That(zero.TryResolve(kind, _catalog, out GemSocketSet sockets, out int level, out string error), Is.True, error);
            Assert.That(sockets.Count, Is.Zero);
            Assert.That(level, Is.Zero);
        }

        [Test]
        public void PlainUnitOfEveryKind_EncodesToTheZeroRecord()
        {
            foreach (GemSocketPieceKind kind in NonWeaponKinds)
            {
                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, default, 0, _catalog, out var data, out string error), Is.True, error);
                Assert.That(data.IsEmpty, Is.True, kind.ToString());
            }

            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(Weapon(CharacterAttribute.Strength, WeaponScalingGrade.None,
                CharacterAttribute.Luck, WeaponScalingGrade.None, default), CharacterAttribute.Strength, _catalog,
                out var weaponData, out string weaponError), Is.True, weaponError);
            Assert.That(weaponData.IsEmpty, Is.True);
        }

        // ---- identity -----------------------------------------------------------------------------------------------

        [Test]
        public void DifferentSockets_GiveDifferentRecordsAndHashes()
        {
            GemSocketSet filled = Sockets(GemSocketPieceKind.Chest, 3, Pattern.Filled);
            GemSocketSet lastOnly = Sockets(GemSocketPieceKind.Chest, 3, Pattern.EmptyFirstGemLast);
            GemSocketSet empty = Sockets(GemSocketPieceKind.Chest, 3, Pattern.Empty);
            GemSocketSet four = Sockets(GemSocketPieceKind.Chest, 4, Pattern.Empty);
            GemSocketSet five = Sockets(GemSocketPieceKind.Chest, 5, Pattern.Filled);
            GemSocketSet fiveWithOtherLast = FiveWithLastGem(1);

            var records = new List<EquipmentUnitNetworkData>();
            foreach (GemSocketSet set in new[] { filled, lastOnly, empty, four, five, fiveWithOtherLast, default })
            {
                Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, set, 0, _catalog, out var data, out string error),
                    Is.True, error);
                records.Add(data);
            }

            for (int left = 0; left < records.Count; left++)
            for (int right = left + 1; right < records.Count; right++)
            {
                Assert.That(records[left], Is.Not.EqualTo(records[right]), $"{left} vs {right}");
                Assert.That(records[left].GetHashCode(), Is.Not.EqualTo(records[right].GetHashCode()), $"{left} vs {right}");
            }
        }

        [Test]
        public void RecordsThatDifferOnlyInWordOne_AreDifferent()
        {
            EquipmentUnitNetworkData first = EquipmentUnitNetworkData.FromWords(5 << 12, 1);
            EquipmentUnitNetworkData second = EquipmentUnitNetworkData.FromWords(5 << 12, 2);

            Assert.That(first, Is.Not.EqualTo(second));
            Assert.That(first.GetHashCode(), Is.Not.EqualTo(second.GetHashCode()));
            Assert.That(first.Equals((object)EquipmentUnitNetworkData.FromWords(5 << 12, 1)), Is.True);
        }

        [Test]
        public void SameSocketsAndLevel_GiveTheSameRecordAndHash()
        {
            GemSocketSet sockets = Sockets(GemSocketPieceKind.Gloves, 2, Pattern.Filled);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Gloves, sockets, 2, _catalog, out var a, out _), Is.True);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Gloves, sockets, 2, _catalog, out var b, out _), Is.True);

            Assert.That(a, Is.EqualTo(b));
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        }

        // ---- reject matrix: decode ----------------------------------------------------------------------------------

        [Test]
        public void Decode_RejectsReservedBitFifteenOfWordZero()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
                AssertDecodeRejected(kind, 1 << 15, 0, "reserved");
        }

        // Bits 26 to 30 of word 1 hold the imbuing (TASK-348; ImbuingRecordTransportTests pins their meaning); only bit 31 is reserved.
        [Test]
        public void Decode_RejectsTheReservedBitOfWordOne()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
                AssertDecodeRejected(kind, 0, 1 << 31, "reserved");
        }

        [TestCase(6)]
        [TestCase(7)]
        public void Decode_RejectsASocketCountAboveFive(int count)
        {
            foreach (GemSocketPieceKind kind in AllKinds)
                AssertDecodeRejected(kind, count << 12, 0, "socket");
        }

        [Test]
        public void Decode_RejectsACountAboveTheKindMaximum_ForEveryKind()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
            {
                int above = GemSocketRules.MaxSockets(kind) + 1;
                if (above > 5) continue;
                AssertDecodeRejected(kind, above << 12, 0, "socket");
            }
        }

        [Test]
        public void Decode_AcceptsTheKindMaximumExactly()
        {
            foreach (GemSocketPieceKind kind in AllKinds)
            {
                int max = GemSocketRules.MaxSockets(kind);
                Assert.That(Decode(kind, max << 12, 0, out string error), Is.True, $"{kind}: {error}");
            }
        }

        [Test]
        public void Decode_RejectsAGemBeyondTheSocketCount()
        {
            AssertDecodeRejected(GemSocketPieceKind.Weapon, 3 << 16, 0, "beyond");          // gem 1 with count 0
            AssertDecodeRejected(GemSocketPieceKind.Chest, (1 << 12) | (3 << 24), 0, "beyond"); // gem 2 with count 1
            AssertDecodeRejected(GemSocketPieceKind.Chest, 2 << 12, 3, "beyond");           // gem 3 with count 2
            AssertDecodeRejected(GemSocketPieceKind.Chest, 4 << 12, 3 << 16, "beyond");     // gem 5 with count 4
            AssertDecodeRejected(GemSocketPieceKind.Helmet, 0, 3 << 8, "beyond");           // gem 4 with count 0
        }

        [Test]
        public void Decode_RejectsAGemThatIsNotASocketableCatalogGem()
        {
            int plainField = IndexPlusOne(PlainId);
            int fireField = IndexPlusOne(FireId);
            foreach (int field in new[] { plainField, fireField })
            {
                AssertDecodeRejected(GemSocketPieceKind.Chest, (1 << 12) | (field << 16), 0, "gem");
                AssertDecodeRejected(GemSocketPieceKind.Chest, (5 << 12) | (field << 24), 0, "gem");
                AssertDecodeRejected(GemSocketPieceKind.Chest, 5 << 12, field << 8, "gem");
            }
        }

        [Test]
        public void Decode_RejectsAGemIndexOutsideTheCatalog()
        {
            int outside = _catalog.DefinitionCount + 1; // field = index + 1, so index DefinitionCount is the first missing one
            AssertDecodeRejected(GemSocketPieceKind.Boots, (1 << 12) | (outside << 16), 0, "catalog");
            AssertDecodeRejected(GemSocketPieceKind.Boots, (1 << 12) | (255 << 16), 0, "catalog");
        }

        [TestCase(1)]
        [TestCase(3)]
        [TestCase(0x7FF)]
        [TestCase(0xFFF)]
        public void Decode_RejectsScalingBitsOnAnyNonWeapon(int scaling)
        {
            foreach (GemSocketPieceKind kind in NonWeaponKinds)
                AssertDecodeRejected(kind, scaling, 0, "scaling");
        }

        [Test]
        public void Decode_RejectsAnArmorLevelOnAShield()
        {
            for (int level = 1; level <= 3; level++)
                AssertDecodeRejected(GemSocketPieceKind.Shield, 0, level << 24, "level");
        }

        [Test]
        public void Decode_RejectsAnArmorLevelOnAWeapon()
        {
            for (int level = 1; level <= 3; level++)
            {
                var data = EquipmentUnitNetworkData.FromWords(0, level << 24);

                Assert.That(data.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out var weapon, out string error), Is.False);
                Assert.That(error, Does.Contain("level"));
                Assert.That(weapon.GemSocketCount, Is.Zero);
            }
        }

        [Test]
        public void Decode_RejectsWeaponScalingThatBreaksTheWeaponRules()
        {
            int primary = (int)CharacterAttribute.Strength | ((int)WeaponScalingGrade.B << 3);
            var data = EquipmentUnitNetworkData.FromWords(primary, 0);

            Assert.That(data.TryResolveWeapon(CharacterAttribute.Intelligence, _catalog, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("natural attribute"));
        }

        [Test]
        public void Decode_RejectsUnsupportedScalingAttributeOrGrade()
        {
            foreach (int bits in new[] { 7 | (1 << 3), 2 | (7 << 3), 2 })
            {
                var data = EquipmentUnitNetworkData.FromWords(bits, 0);
                Assert.That(data.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out _, out string error), Is.False, bits.ToString());
                Assert.That(error, Is.Not.Empty);
            }
        }

        [Test]
        public void Decode_RejectsACatalogOf256OrMoreEntries()
        {
            LootDefinitionCatalog large = CreateCatalog(256);

            Assert.That(large.DefinitionCount, Is.GreaterThanOrEqualTo(256));
            Assert.That(default(EquipmentUnitNetworkData).TryResolve(GemSocketPieceKind.Chest, large, out _, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("256"));
            Assert.That(default(EquipmentUnitNetworkData).TryResolve(GemSocketPieceKind.Chest, null, out _, out _, out _), Is.False);
        }

        [Test]
        public void Decode_RejectsEveryRejectedWordWithEmptyOutputsAndTheWordUntouched()
        {
            var data = EquipmentUnitNetworkData.FromWords(1 << 15, 1 << 31);

            Assert.That(data.TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets, out int level, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(sockets.Count, Is.Zero);
            Assert.That(level, Is.Zero);
            Assert.That(data.Word0, Is.EqualTo(1 << 15));
            Assert.That(data.Word1, Is.EqualTo(1 << 31));
        }

        [Test]
        public void Decode_OfAWeaponKind_ThroughTheNonWeaponEntryPoint_IsRejected()
        {
            Assert.That(default(EquipmentUnitNetworkData).TryResolve(GemSocketPieceKind.Weapon, _catalog, out _, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("weapon").IgnoreCase);
        }

        // ---- reject matrix: encode ----------------------------------------------------------------------------------

        [Test]
        public void Encode_RejectsACountAboveTheKindMaximum_NeverTruncating()
        {
            foreach (GemSocketPieceKind kind in NonWeaponKinds)
            {
                int max = GemSocketRules.MaxSockets(kind);
                for (int count = max + 1; count <= 6; count++)
                {
                    GemSocketSet oversized = Unchecked(kind, count, Pattern.Filled);

                    Assert.That(EquipmentUnitNetworkData.TryCreate(kind, oversized, 0, _catalog, out var data, out string error),
                        Is.False, $"{kind} count {count}");
                    Assert.That(error, Is.Not.Empty);
                    Assert.That(data, Is.EqualTo(default(EquipmentUnitNetworkData)));
                }
            }
        }

        [Test]
        public void Encode_RejectsAWeaponWithMoreThanFourSockets()
        {
            GemSocketSet oversized = Unchecked(GemSocketPieceKind.Weapon, 5, Pattern.Filled);
            WeaponInstanceModifiers weapon = RawWeapon(oversized);

            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(weapon, CharacterAttribute.Strength, _catalog,
                out var data, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(data.IsEmpty, Is.True);
        }

        [Test]
        public void Encode_RejectsASocketSetOfAnotherKind()
        {
            GemSocketSet chest = Sockets(GemSocketPieceKind.Chest, 1, Pattern.Filled);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Boots, chest, 0, _catalog, out var data, out string error), Is.False);
            Assert.That(error, Does.Contain("Chest"));
            Assert.That(data.IsEmpty, Is.True);
        }

        [Test]
        public void Encode_RejectsAGemBeyondTheCount()
        {
            GemSocketSet beyond = Unchecked(GemSocketPieceKind.Chest, 2, Pattern.Filled);
            beyond = WithCount(beyond, 1);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, beyond, 0, _catalog, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("beyond"));
        }

        [Test]
        public void Encode_RejectsANonSocketableGem()
        {
            foreach (string id in new[] { PlainId, FireId })
            {
                GemSocketSet set = SetWithGem(GemSocketPieceKind.Chest, id);

                Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, set, 0, _catalog, out var data, out string error),
                    Is.False, id);
                Assert.That(error, Does.Contain(id));
                Assert.That(data.IsEmpty, Is.True);
            }
        }

        [Test]
        public void Encode_RejectsAGemMissingFromTheCatalog()
        {
            GemSocketSet set = SetWithGem(GemSocketPieceKind.Gloves, "GEM_NOT_IN_CATALOG");

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Gloves, set, 0, _catalog, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("GEM_NOT_IN_CATALOG"));
        }

        [Test]
        public void Encode_RejectsACatalogOf256OrMoreEntries_SoNoIndexAbove254IsCarried()
        {
            LootDefinitionCatalog large = CreateCatalog(256);
            GemSocketSet set = Sockets(GemSocketPieceKind.Chest, 1, Pattern.Filled);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, set, 0, large, out var data, out string error), Is.False);
            Assert.That(error, Does.Contain("256"));
            Assert.That(data.IsEmpty, Is.True);
        }

        [Test]
        public void Encode_AcceptsAGemAtTheHighestIndex254()
        {
            LootDefinitionCatalog edge = CreateCatalog(255 - 7); // 248 fillers + 7 entries = 255 definitions, last gem is index 254
            Assert.That(edge.DefinitionCount, Is.EqualTo(255));
            Assert.That(edge.TryGetIndex(new LootId(GemIds[4]), out int index), Is.True);
            Assert.That(index, Is.EqualTo(254));
            GemSocketSet set = SetWithGem(GemSocketPieceKind.Chest, GemIds[4]);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, set, 0, edge, out var data, out string error), Is.True, error);
            Assert.That((data.Word0 >> 16) & 0xFF, Is.EqualTo(255));
            Assert.That(data.TryResolve(GemSocketPieceKind.Chest, edge, out GemSocketSet resolved, out _, out error), Is.True, error);
            Assert.That(resolved, Is.EqualTo(set));
        }

        [TestCase(-1)]
        [TestCase(4)]
        [TestCase(7)]
        public void Encode_RejectsAnArmorLevelOutsideZeroToThree(int level)
        {
            foreach (GemSocketPieceKind kind in ArmorKinds)
            {
                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, default, level, _catalog, out var data, out string error),
                    Is.False, $"{kind} level {level}");
                Assert.That(error, Does.Contain("level"));
                Assert.That(data.IsEmpty, Is.True);
            }
        }

        [Test]
        public void Encode_RejectsALevelOnAShield()
        {
            for (int level = 1; level <= 3; level++)
            {
                Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Shield, default, level, _catalog, out var data, out string error),
                    Is.False, $"level {level}");
                Assert.That(error, Does.Contain("level"));
                Assert.That(data.IsEmpty, Is.True);
            }
        }

        [Test]
        public void Encode_OfAWeaponKind_ThroughTheNonWeaponEntryPoint_IsRejected()
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Weapon, default, 0, _catalog, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("weapon").IgnoreCase);
        }

        [Test]
        public void Encode_Weapon_RejectsScalingThatBreaksTheWeaponRules()
        {
            WeaponInstanceModifiers weapon = Weapon(CharacterAttribute.Strength, WeaponScalingGrade.B,
                CharacterAttribute.Luck, WeaponScalingGrade.None, default);

            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(weapon, CharacterAttribute.Intelligence, _catalog,
                out var data, out string error), Is.False);
            Assert.That(error, Does.Contain("natural attribute"));
            Assert.That(data.IsEmpty, Is.True);
        }

        // ---- golden: the one-word weapon carrier stays equivalent ---------------------------------------------------

        [Test]
        public void Golden_PreviousWeaponCorpus_DecodesToTheSameLogicalModifiersThroughTheRecord()
        {
            int checkedCorpus = 0;
            foreach (CharacterAttribute natural in new[] { CharacterAttribute.Strength, CharacterAttribute.Dexterity, CharacterAttribute.Intelligence })
            foreach (CharacterAttribute secondary in Enum.GetValues(typeof(CharacterAttribute)))
            foreach (WeaponScalingGrade grade in new[] { WeaponScalingGrade.E, WeaponScalingGrade.D, WeaponScalingGrade.C,
                         WeaponScalingGrade.B, WeaponScalingGrade.A, WeaponScalingGrade.S })
            foreach (int count in new[] { 0, 1, 2 })
            foreach (Pattern pattern in Enum.GetValues(typeof(Pattern)))
            {
                if (natural == secondary) continue;
                WeaponInstanceModifiers source = Weapon(natural, grade, secondary, grade, Sockets(GemSocketPieceKind.Weapon, count, pattern));
                string label = $"{natural}/{secondary}/{grade}/{count}/{pattern}";

                Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(source, natural, _catalog, out var oldWord, out string error),
                    Is.True, $"{label}: {error}");
                Assert.That(oldWord.TryResolve(_catalog, natural, out WeaponInstanceModifiers fromOld, out error), Is.True, $"{label}: {error}");

                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(source, natural, _catalog, out var record, out error),
                    Is.True, $"{label}: {error}");
                Assert.That(record.TryResolveWeapon(natural, _catalog, out WeaponInstanceModifiers fromRecord, out error),
                    Is.True, $"{label}: {error}");

                Assert.That(fromRecord, Is.EqualTo(fromOld), label);
                Assert.That(oldWord.TryWiden(out EquipmentUnitNetworkData widened, out error), Is.True, $"{label}: {error}");
                Assert.That(widened, Is.EqualTo(record), label);
                Assert.That(record.TryNarrow(out WeaponInstanceModifiersNetworkData narrowed, out error), Is.True, $"{label}: {error}");
                Assert.That(narrowed.PackedValue, Is.EqualTo(oldWord.PackedValue), label);
                checkedCorpus++;
            }

            Assert.That(checkedCorpus, Is.GreaterThan(500));
        }

        [Test]
        public void Golden_PlainWeapon_IsTheZeroWordInBothForms()
        {
            Assert.That(default(WeaponInstanceModifiersNetworkData).TryWiden(out var widened, out string error), Is.True, error);
            Assert.That(widened.IsEmpty, Is.True);
            Assert.That(default(EquipmentUnitNetworkData).TryNarrow(out var narrowed, out error), Is.True, error);
            Assert.That(narrowed.IsEmpty, Is.True);
        }

        [Test]
        public void Narrow_RejectsEverythingTheOneWordCarrierCannotHold_NeverTruncating()
        {
            GemSocketSet three = Sockets(GemSocketPieceKind.Weapon, 3, Pattern.Filled);
            GemSocketSet four = Sockets(GemSocketPieceKind.Weapon, 4, Pattern.Filled);
            var cases = new List<(string label, EquipmentUnitNetworkData data)>();
            foreach (GemSocketSet set in new[] { three, four })
            {
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(Weapon(CharacterAttribute.Strength, WeaponScalingGrade.None,
                    CharacterAttribute.Luck, WeaponScalingGrade.None, set), CharacterAttribute.Strength, _catalog,
                    out var weaponRecord, out string weaponError), Is.True, weaponError);
                cases.Add(($"weapon {set.Count} sockets", weaponRecord));
            }
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Helmet, default, 2, _catalog, out var level, out _), Is.True);
            cases.Add(("armor level", level));
            cases.Add(("reserved bit 15", EquipmentUnitNetworkData.FromWords(1 << 15, 0)));
            // TASK-348: bits 26 to 30 of word 1 are the elemental imbuing (1 << 26 is Fire I), so the word cannot hold them either;
            // bit 31 is the one reserved bit left.
            cases.Add(("imbuing level bit of word 1", EquipmentUnitNetworkData.FromWords(0, 1 << 26)));
            cases.Add(("imbuing element bit of word 1", EquipmentUnitNetworkData.FromWords(0, (1 << 26) | (3 << 29))));
            cases.Add(("reserved word 1 bit 31", EquipmentUnitNetworkData.FromWords(0, 1 << 31)));

            foreach (var (label, data) in cases)
            {
                bool narrowed = data.TryNarrow(out WeaponInstanceModifiersNetworkData word, out string error);
                Assert.That(narrowed, Is.False, label);
                Assert.That(error, Does.Contain("Raid"), label);
                Assert.That(word.IsEmpty, Is.True, label);
            }
        }

        [Test]
        public void Widen_RejectsAWordWithReservedBits()
        {
            foreach (int word in new[] { 1 << 30, 1 << 31 })
            {
                Assert.That(WeaponInstanceModifiersNetworkData.FromPacked(word).TryWiden(out var data, out string error), Is.False);
                Assert.That(error, Does.Contain("reserved"));
                Assert.That(data.IsEmpty, Is.True);
            }
        }

        [Test]
        public void OneWordCarrier_StillRejectsMoreThanTwoWeaponSockets_WithTheExplicitRaidError()
        {
            WeaponInstanceModifiers three = Weapon(CharacterAttribute.Strength, WeaponScalingGrade.None, CharacterAttribute.Luck,
                WeaponScalingGrade.None, Sockets(GemSocketPieceKind.Weapon, 3, Pattern.Filled));

            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(three, CharacterAttribute.Strength, _catalog,
                out var word, out string error), Is.False);
            Assert.That(error, Does.Contain("Raid"));
            Assert.That(word.IsEmpty, Is.True);
        }

        // ---- helpers ------------------------------------------------------------------------------------------------

        private bool Decode(GemSocketPieceKind kind, int word0, int word1, out string error)
        {
            var data = EquipmentUnitNetworkData.FromWords(word0, word1);
            if (kind == GemSocketPieceKind.Weapon)
                return data.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out _, out error);
            return data.TryResolve(kind, _catalog, out _, out _, out error);
        }

        private void AssertDecodeRejected(GemSocketPieceKind kind, int word0, int word1, string errorFragment)
        {
            var data = EquipmentUnitNetworkData.FromWords(word0, word1);
            string error;
            bool accepted;
            if (kind == GemSocketPieceKind.Weapon)
            {
                accepted = data.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out var weapon, out error);
                Assert.That(weapon.GemSocketCount, Is.Zero, $"{kind} 0x{word0:X8}/0x{word1:X8} must leave no output");
            }
            else
            {
                accepted = data.TryResolve(kind, _catalog, out GemSocketSet sockets, out int level, out error);
                Assert.That(sockets.Count, Is.Zero, $"{kind} 0x{word0:X8}/0x{word1:X8} must leave no output");
                Assert.That(level, Is.Zero, $"{kind} 0x{word0:X8}/0x{word1:X8} must leave no output");
            }

            Assert.That(accepted, Is.False, $"{kind} 0x{word0:X8}/0x{word1:X8} must be rejected");
            Assert.That(error, Does.Contain(errorFragment).IgnoreCase, $"{kind} 0x{word0:X8}/0x{word1:X8}");
            Assert.That(data.Word0, Is.EqualTo(word0));
            Assert.That(data.Word1, Is.EqualTo(word1));
        }

        private int IndexPlusOne(string id)
        {
            Assert.That(_catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
            return index + 1;
        }

        private static WeaponGemSocket Socket(string id)
        {
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(id), out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private static GemSocketSet Sockets(GemSocketPieceKind kind, int count, Pattern pattern)
        {
            var sockets = new WeaponGemSocket[count];
            for (int index = 0; index < count; index++)
            {
                bool filled = pattern == Pattern.Filled || (pattern == Pattern.EmptyFirstGemLast && index == count - 1);
                sockets[index] = filled ? Socket(GemIds[index]) : default;
            }

            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        private static GemSocketSet SetWithGem(GemSocketPieceKind kind, string gemId)
        {
            Assert.That(GemSocketSet.TryCreate(kind, new[] { Socket(gemId) }, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        private static GemSocketSet FiveWithLastGem(int gemIndex)
        {
            var sockets = new WeaponGemSocket[5];
            sockets[4] = Socket(GemIds[gemIndex]);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, sockets, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        /// <summary>A set the public factories refuse: the count above the piece maximum, still holding gems.</summary>
        private static GemSocketSet Unchecked(GemSocketPieceKind kind, int count, Pattern pattern)
        {
            GemSocketSet.TryCreate(kind, 0, out GemSocketSet empty, out _);
            object boxed = empty;
            SetField(boxed, "_count", count);
            for (int index = 0; index < Math.Min(count, 5); index++)
                SetField(boxed, $"_socket{index}", pattern == Pattern.Filled ? Socket(GemIds[index]) : default);
            return (GemSocketSet)boxed;
        }

        private static GemSocketSet WithCount(GemSocketSet set, int count)
        {
            object boxed = set;
            SetField(boxed, "_count", count);
            return (GemSocketSet)boxed;
        }

        private static WeaponInstanceModifiers RawWeapon(GemSocketSet gems)
        {
            object boxed = default(WeaponInstanceModifiers);
            SetField(boxed, "_gems", gems);
            return (WeaponInstanceModifiers)boxed;
        }

        private static WeaponInstanceModifiers Weapon(CharacterAttribute primaryAttribute, WeaponScalingGrade primaryGrade,
            CharacterAttribute secondaryAttribute, WeaponScalingGrade secondaryGrade, GemSocketSet gems)
        {
            WeaponScalingModifier primary = default;
            WeaponScalingModifier secondary = default;
            if (primaryGrade != WeaponScalingGrade.None)
                Assert.That(WeaponScalingModifier.TryCreate(primaryAttribute, primaryGrade, out primary, out _), Is.True);
            if (secondaryGrade != WeaponScalingGrade.None)
                Assert.That(WeaponScalingModifier.TryCreate(secondaryAttribute, secondaryGrade, out secondary, out _), Is.True);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, secondary, primaryAttribute, gems,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            return modifiers;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(target, value);
        }

        /// <summary>Index order is ordinal: fillers "AAA_n", then B_PLAIN, C_FIRE_FRAGMENT, GEM_T_0..GEM_T_4.</summary>
        private LootDefinitionCatalog CreateCatalog(int fillers)
        {
            var definitions = new List<LootDefinition>();
            for (int index = 0; index < fillers; index++) definitions.Add(Define($"AAA_{index:D3}", null));
            definitions.Add(Define(PlainId, null));
            GemDefinition fire = GemTestFactory.CreateDefinition(GemType.Fire, GemSize.Fragment);
            _created.Add(fire);
            definitions.Add(Define(FireId, fire));
            foreach (string id in GemIds)
            {
                GemDefinition gem = GemTestFactory.CreateDefinition(GemType.Agility, GemSize.Fragment);
                _created.Add(gem);
                definitions.Add(Define(id, gem));
            }

            LootDefinitionCatalog catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(catalog);
            SetField(catalog, "_definitions", definitions);
            return catalog;
        }

        private LootDefinition Define(string id, GemDefinition gem)
        {
            LootDefinition definition = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(definition);
            SetField(definition, "_id", id);
            if (gem != null) SetField(definition, "_gemDefinition", gem);
            return definition;
        }
    }
}
#endif

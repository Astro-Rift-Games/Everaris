#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-344 T2 (S2): gem effect category by type and piece compatibility (Doc 25 sections 6 and 9).
    /// Categories: Doc 25 section 8 (conventional gems) and section 9 (special gems); pieces: section 6.
    /// </summary>
    public sealed class GemSocketCompatibilityRulesTests
    {
        private static readonly GemSocketPieceKind[] AllPieces =
        {
            GemSocketPieceKind.Weapon, GemSocketPieceKind.Shield, GemSocketPieceKind.Chest,
            GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots, GemSocketPieceKind.Necklace
        };

        private static readonly Dictionary<GemType, GemEffectCategory> ExpectedCategory = new Dictionary<GemType, GemEffectCategory>
        {
            { GemType.Swiftness, GemEffectCategory.Offensive },
            { GemType.Focus, GemEffectCategory.Utility },
            { GemType.Fortitude, GemEffectCategory.Defensive },
            { GemType.PhysicalProtection, GemEffectCategory.Defensive },
            { GemType.MagicProtection, GemEffectCategory.Defensive },
            { GemType.Guardian, GemEffectCategory.Defensive },
            { GemType.Energy, GemEffectCategory.Utility },
            { GemType.Mana, GemEffectCategory.Utility },
            { GemType.Agility, GemEffectCategory.Utility },
            { GemType.Stability, GemEffectCategory.Defensive },
            { GemType.Healing, GemEffectCategory.Defensive },
            { GemType.Recovery, GemEffectCategory.Utility }
        };

        private static readonly Dictionary<GemEffectCategory, GemSocketPieceKind[]> ExpectedPieces =
            new Dictionary<GemEffectCategory, GemSocketPieceKind[]>
            {
                { GemEffectCategory.Offensive, new[] { GemSocketPieceKind.Weapon, GemSocketPieceKind.Shield, GemSocketPieceKind.Gloves, GemSocketPieceKind.Necklace } },
                {
                    GemEffectCategory.Defensive,
                    new[] { GemSocketPieceKind.Shield, GemSocketPieceKind.Chest, GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots, GemSocketPieceKind.Necklace }
                },
                { GemEffectCategory.Utility, AllPieces }
            };

        private static readonly GemType[] Elemental = { GemType.Fire, GemType.Ice, GemType.Lightning, GemType.Toxic };

        [Test]
        public void TryGetEffectCategory_EverySocketableGemType_ReturnsTheApprovedCategory()
        {
            foreach (KeyValuePair<GemType, GemEffectCategory> expected in ExpectedCategory)
            {
                Assert.That(GemSocketCompatibilityRules.TryGetEffectCategory(expected.Key, out GemEffectCategory category), Is.True, expected.Key.ToString());
                Assert.That(category, Is.EqualTo(expected.Value), expected.Key.ToString());
            }
        }

        [Test]
        public void TryGetEffectCategory_ElementalGems_HaveNoCategory()
        {
            foreach (GemType type in Elemental)
            {
                Assert.That(GemSocketCompatibilityRules.TryGetEffectCategory(type, out _), Is.False, type.ToString());
            }
        }

        [Test]
        public void TryGetEffectCategory_NoneAndUndefinedTypes_HaveNoCategory()
        {
            Assert.That(GemSocketCompatibilityRules.TryGetEffectCategory(GemType.None, out _), Is.False);
            Assert.That(GemSocketCompatibilityRules.TryGetEffectCategory((GemType)99, out _), Is.False);
        }

        [Test]
        public void TryGetEffectCategory_CoversEveryConventionalAndSpecialCatalogType()
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                bool socketable = GemCatalogRules.IsSocketable(entry.Type);
                Assert.That(GemSocketCompatibilityRules.TryGetEffectCategory(entry.Type, out _), Is.EqualTo(socketable), entry.Id);
            }
        }

        [Test]
        public void IsCompatible_EveryCategoryAgainstEveryPiece_MatchesDoc25Section6()
        {
            foreach (KeyValuePair<GemEffectCategory, GemSocketPieceKind[]> expected in ExpectedPieces)
            {
                foreach (GemSocketPieceKind piece in AllPieces)
                {
                    Assert.That(GemSocketCompatibilityRules.IsCompatible(piece, expected.Key),
                        Is.EqualTo(Array.IndexOf(expected.Value, piece) >= 0), $"{expected.Key} on {piece}");
                }
            }
        }

        [Test]
        public void IsCompatible_UndefinedPieceOrCategory_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GemSocketCompatibilityRules.IsCompatible((GemSocketPieceKind)99, GemEffectCategory.Utility));
            Assert.Throws<ArgumentOutOfRangeException>(() => GemSocketCompatibilityRules.IsCompatible(GemSocketPieceKind.Weapon, (GemEffectCategory)99));
        }

        [Test]
        public void CanSocket_EverySocketableGemTypeOnEveryPiece_FollowsItsCategory()
        {
            foreach (KeyValuePair<GemType, GemEffectCategory> gem in ExpectedCategory)
            {
                foreach (GemSocketPieceKind piece in AllPieces)
                {
                    Assert.That(GemSocketCompatibilityRules.CanSocket(gem.Key, piece),
                        Is.EqualTo(Array.IndexOf(ExpectedPieces[gem.Value], piece) >= 0), $"{gem.Key} on {piece}");
                }
            }
        }

        [Test]
        public void CanSocket_Focus_IsUtilityAndFitsEveryPiece()
        {
            Assert.That(GemSocketCompatibilityRules.TryGetEffectCategory(GemType.Focus, out GemEffectCategory category), Is.True);
            Assert.That(category, Is.EqualTo(GemEffectCategory.Utility));
            foreach (GemSocketPieceKind piece in AllPieces)
            {
                Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Focus, piece), Is.True, $"Focus on {piece}");
            }
        }

        [Test]
        public void CanSocket_ElementalGemsOnEveryPiece_AreRejected()
        {
            foreach (GemType type in Elemental)
            {
                foreach (GemSocketPieceKind piece in AllPieces)
                {
                    Assert.That(GemSocketCompatibilityRules.CanSocket(type, piece), Is.False, $"{type} on {piece}");
                }
            }
        }

        [Test]
        public void CanSocket_NoneGem_IsRejected()
        {
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.None, GemSocketPieceKind.Weapon), Is.False);
        }

        [Test]
        public void CanSocket_Doc25Examples()
        {
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Swiftness, GemSocketPieceKind.Helmet), Is.False);
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Swiftness, GemSocketPieceKind.Chest), Is.False);
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Fortitude, GemSocketPieceKind.Weapon), Is.False);
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Mana, GemSocketPieceKind.Helmet), Is.True);
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Recovery, GemSocketPieceKind.Weapon), Is.True);
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Stability, GemSocketPieceKind.Chest), Is.True);
            // US-95: the Necklace takes offensive, defensive and utility gems (Doc 25 section 6, "Todas las piezas" for utility).
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Swiftness, GemSocketPieceKind.Necklace), Is.True);
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Fortitude, GemSocketPieceKind.Necklace), Is.True);
            Assert.That(GemSocketCompatibilityRules.CanSocket(GemType.Mana, GemSocketPieceKind.Necklace), Is.True);
        }
    }
}
#endif

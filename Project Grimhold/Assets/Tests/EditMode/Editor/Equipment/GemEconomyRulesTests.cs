#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-350 S4 and S5 (Doc 25 section 13): the Unity mirror of the gem economy. The expected numbers are the Doc table typed
    /// here, never derived from the code under test, and the backend wire fixture pins the same table from the other side
    /// (<c>GemEconomyWireContractTests</c>). Covers the instance-level value of a gem (a Perfecta is valued by the
    /// category of its secondary effect), the two materials as authored in the real loot assets and the ObjectValue that the
    /// installed gems add to their piece.
    /// </summary>
    public sealed class GemEconomyRulesTests
    {
        private const string Instance = "aaaaaaaaaaaaaaaaaaaaaaa1";

        private static readonly GemType[] Conventional =
        {
            GemType.Swiftness, GemType.Fortitude, GemType.PhysicalProtection, GemType.MagicProtection,
            GemType.Guardian, GemType.Energy, GemType.Mana, GemType.Agility, GemType.Focus
        };

        private static readonly GemType[] Special = { GemType.Stability, GemType.Healing, GemType.Recovery };

        private LootDefinitionCatalog _catalog;

        [OneTimeSetUp]
        public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private static GemCatalogEntry Entry(GemType type, GemSize size)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True, $"{type} {size}");
            return entry;
        }

        private static GemInstance Identity(GemType secondary = GemType.None)
        {
            Assert.That(GemInstance.TryCreate(Instance, GemOrigin.Town, secondary, out GemInstance instance, out string error), Is.True, error);
            return instance;
        }

        private static WeaponGemSocket Socket(GemType type, GemSize size, GemType secondary = GemType.None, bool withIdentity = true)
        {
            GemCatalogEntry entry = Entry(type, size);
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), withIdentity ? Identity(secondary) : default,
                out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private static GemSocketSet Sockets(GemSocketPieceKind kind, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        // ---- the section 13 table, per size (S4) --------------------------------------------------------------------------

        [TestCase(GemSize.Fragment, 15, 20)]
        [TestCase(GemSize.Shard, 60, 60)]
        [TestCase(GemSize.Gem, 225, 180)]
        [TestCase(GemSize.Perfect, 825, 540)]
        public void EveryConventionalAndElementalType_FollowsTheSizeRow_WithoutASecondary(GemSize size, int sell, int objectValue)
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries.Where(e =>
                         e.Size == size && GemCatalogRules.GetFamily(e.Type) != GemFamily.Special))
            {
                Assert.That(GemEconomyRules.GetSellValue(entry), Is.EqualTo(sell), entry.Id);
                Assert.That(GemEconomyRules.GetObjectValue(entry), Is.EqualTo(objectValue), entry.Id);
            }
        }

        [Test]
        public void EverySpecialGem_SellsFor450_AndIsWorth300()
        {
            foreach (GemType type in Special)
            {
                GemCatalogEntry entry = Entry(type, GemSize.Gem);
                Assert.That(GemEconomyRules.GetSellValue(entry), Is.EqualTo(450), entry.Id);
                Assert.That(GemEconomyRules.GetObjectValue(entry), Is.EqualTo(300), entry.Id);
            }
        }

        [TestCase(GemSize.Fragment, 50)]
        [TestCase(GemSize.Shard, 200)]
        [TestCase(GemSize.Gem, 750)]
        public void TheBuyPrice_IsTheSizeRowOfTheCatalogRules(GemSize size, int buy)
        {
            Assert.That(GemCatalogRules.TryGetBuyPrice(Entry(GemType.Energy, size).Id, out int price), Is.True);
            Assert.That(price, Is.EqualTo(buy));
        }

        // ---- a Perfecta with a secondary effect (S4) ---------------------------------------------------------------------

        [Test]
        public void APerfectaWithAConventionalSecondary_SellsFor1050_AndIsWorth675()
        {
            foreach (GemType primary in Conventional)
            {
                GemCatalogEntry perfect = Entry(primary, GemSize.Perfect);
                foreach (GemType secondary in Conventional.Where(type => type != primary))
                {
                    Assert.That(GemEconomyRules.GetSellValue(perfect, secondary), Is.EqualTo(1050), $"{primary}+{secondary}");
                    Assert.That(GemEconomyRules.GetObjectValue(perfect, secondary), Is.EqualTo(675), $"{primary}+{secondary}");
                }
            }
        }

        [Test]
        public void APerfectaWithASpecialSecondary_SellsFor1300_AndIsWorth840()
        {
            foreach (GemType primary in Conventional)
            {
                GemCatalogEntry perfect = Entry(primary, GemSize.Perfect);
                foreach (GemType secondary in Special)
                {
                    Assert.That(GemEconomyRules.GetSellValue(perfect, secondary), Is.EqualTo(1300), $"{primary}+{secondary}");
                    Assert.That(GemEconomyRules.GetObjectValue(perfect, secondary), Is.EqualTo(840), $"{primary}+{secondary}");
                }
            }
        }

        [Test]
        public void TheCategoryOfASecondary_ComesFromTheFamilyHelper_SoAnElementalOrUndefinedOneInflatesNothing()
        {
            GemCatalogEntry perfect = Entry(GemType.Swiftness, GemSize.Perfect);
            foreach (GemType notAnEffect in new[] { GemType.None, GemType.Fire, GemType.Toxic, (GemType)99 })
            {
                Assert.That(GemEconomyRules.GetSellValue(perfect, notAnEffect), Is.EqualTo(825), notAnEffect.ToString());
                Assert.That(GemEconomyRules.GetObjectValue(perfect, notAnEffect), Is.EqualTo(540), notAnEffect.ToString());
            }
        }

        [Test]
        public void ASecondary_OnlyHasValueOnAPerfecta()
        {
            foreach (GemSize size in new[] { GemSize.Fragment, GemSize.Shard, GemSize.Gem })
            {
                GemCatalogEntry entry = Entry(GemType.Fortitude, size);
                Assert.That(GemEconomyRules.GetSellValue(entry, GemType.Stability), Is.EqualTo(entry.SellValuePerUnit), size.ToString());
                Assert.That(GemEconomyRules.GetObjectValue(entry, GemType.Stability), Is.EqualTo(entry.ObjectValue), size.ToString());
            }
        }

        [Test]
        public void ByLootId_TheGemInstanceDecidesTheSecondary()
        {
            string perfect = Entry(GemType.Guardian, GemSize.Perfect).Id;

            Assert.That(GemEconomyRules.TryGetObjectValue(perfect, default, out int plain), Is.True);
            Assert.That(plain, Is.EqualTo(540));
            Assert.That(GemEconomyRules.TryGetObjectValue(perfect, Identity(GemType.Mana), out int conventional), Is.True);
            Assert.That(conventional, Is.EqualTo(675));
            Assert.That(GemEconomyRules.TryGetObjectValue(perfect, Identity(GemType.Healing), out int special), Is.True);
            Assert.That(special, Is.EqualTo(840));
            Assert.That(GemEconomyRules.TryGetSellValue(perfect, Identity(GemType.Mana), out int sold), Is.True);
            Assert.That(sold, Is.EqualTo(1050));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("RES_RUNE_FRAGMENT")]
        [TestCase("heavy_armor_breastplate")]
        public void ByLootId_ANonGemHasNoGemValue(string lootId)
        {
            Assert.That(GemEconomyRules.TryGetObjectValue(lootId, default, out int objectValue), Is.False);
            Assert.That(objectValue, Is.EqualTo(0));
            Assert.That(GemEconomyRules.TryGetSellValue(lootId, default, out int sell), Is.False);
            Assert.That(sell, Is.EqualTo(0));
        }

        // ---- the gem materials, authored in the real loot assets (S4) -----------------------------------------------------

        [Test]
        public void TheRuneFragment_SellsFor12_AndIsWorth15()
        {
            Assert.That(_catalog.TryGet("RES_RUNE_FRAGMENT", out LootDefinition definition), Is.True);
            Assert.That(definition.SellValuePerUnit, Is.EqualTo(12));
            Assert.That(definition.ObjectValue, Is.EqualTo(15));
        }

        [Test]
        public void TheAttunementGem_SellsFor75_AndIsWorth100()
        {
            Assert.That(_catalog.TryGet("RES_ATTUNEMENT_GEM", out LootDefinition definition), Is.True);
            Assert.That(definition.SellValuePerUnit, Is.EqualTo(75));
            Assert.That(definition.ObjectValue, Is.EqualTo(100));
        }

        [Test]
        public void EveryGemLootDefinition_CarriesTheValuesTheRulesMirror()
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                Assert.That(_catalog.TryGet(entry.Id, out LootDefinition definition), Is.True, entry.Id);
                Assert.That(definition.SellValuePerUnit, Is.EqualTo(GemEconomyRules.GetSellValue(entry)), entry.Id);
                Assert.That(definition.ObjectValue, Is.EqualTo(GemEconomyRules.GetObjectValue(entry)), entry.Id);
            }
        }

        // ---- what the installed gems add to their piece (S5) -------------------------------------------------------------

        [Test]
        public void APieceWithoutSockets_OrWithEmptyOnes_AddsNothing()
        {
            Assert.That(GemEconomyRules.InstalledObjectValue(default), Is.EqualTo(0));
            Assert.That(GemEconomyRules.InstalledObjectValue(Sockets(GemSocketPieceKind.Chest, default, default)), Is.EqualTo(0));
        }

        [Test]
        public void OneInstalledGem_AddsExactlyItsObjectValue_At100Percent()
        {
            Assert.That(GemEconomyRules.InstalledObjectValue(Sockets(GemSocketPieceKind.Chest, Socket(GemType.Fortitude, GemSize.Gem))),
                Is.EqualTo(180), "the ObjectValue of a Gema, not its 225 sell value");
            Assert.That(GemEconomyRules.InstalledObjectValue(Sockets(GemSocketPieceKind.Chest, default, Socket(GemType.Fortitude, GemSize.Fragment))),
                Is.EqualTo(20), "a gem in the second socket counts too");
        }

        [Test]
        public void SeveralInstalledGems_AddTheirSum()
        {
            GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Socket(GemType.Fortitude, GemSize.Gem),
                Socket(GemType.Focus, GemSize.Shard), Socket(GemType.Stability, GemSize.Gem), Socket(GemType.Mana, GemSize.Fragment));

            Assert.That(GemEconomyRules.InstalledObjectValue(sockets), Is.EqualTo(180 + 60 + 300 + 20));
        }

        [TestCase(GemType.None, 540)]
        [TestCase(GemType.Focus, 675)]
        [TestCase(GemType.Recovery, 840)]
        public void AnInstalledPerfecta_AddsItsInstanceValue_FromTheSecondaryItsSocketKnows(GemType secondary, int expected)
        {
            GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Socket(GemType.Swiftness, GemSize.Perfect, secondary));

            Assert.That(GemEconomyRules.InstalledObjectValue(sockets), Is.EqualTo(expected));
        }

        [Test]
        public void AnInstalledGemWithoutIdentity_CountsBySize_AsRaidRecordsCarryOnlyTheCatalogIndex()
        {
            GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Socket(GemType.Swiftness, GemSize.Perfect, withIdentity: false));

            Assert.That(GemEconomyRules.InstalledObjectValue(sockets), Is.EqualTo(540));
        }
    }
}
#endif

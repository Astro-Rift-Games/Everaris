using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// US-95 T5 (S6, P6, P7): who may sell a necklace to the player (the Arcanist only, as this week's offer) and who may buy it from the
/// player (the General merchant only, at 60), mirroring the backend; and the buy-back of a sold necklace like any other equipment.
/// Rules for every other category are pinned as neighbours.
/// </summary>
public sealed class NecklaceMerchantRulesTests
{
    private const string DefinitionFolder = "Assets/Scriptable Objects/Loot/Definitions/";

    private static LootDefinition Necklace(string asset = "VitalityNecklace")
    {
        var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{DefinitionFolder}{asset}.asset");
        Assert.That(definition, Is.Not.Null, asset);
        Assert.That(definition.Category, Is.EqualTo(LootCategory.Necklace), asset);
        return definition;
    }

    private static LootDefinition Synthetic(string id, int buy, int sell, LootCategory category = LootCategory.None) =>
        MerchantTestContent.CreateDefinition(id, buy, sell, category: category);

    // ---- P6: buying from a merchant -------------------------------------------------------------------------------------------------

    [TestCase("VitalityNecklace")]
    [TestCase("EnduranceNecklace")]
    [TestCase("ArcaneNecklace")]
    [TestCase("ProtectionNecklace")]
    [TestCase("MysticNecklace")]
    public void ANecklaceCanBeBoughtOnlyFromTheArcanist(string asset)
    {
        LootDefinition necklace = Necklace(asset);

        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, necklace), Is.True, "Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.General, necklace), Is.False, "General");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, necklace), Is.False, "Blacksmith");
    }

    [TestCase("VitalityNecklace")]
    [TestCase("EnduranceNecklace")]
    [TestCase("ArcaneNecklace")]
    [TestCase("ProtectionNecklace")]
    [TestCase("MysticNecklace")]
    public void ANecklaceCanBeSoldOnlyToTheGeneralMerchant(string asset)
    {
        LootDefinition necklace = Necklace(asset);

        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.General, necklace), Is.True, "General");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Blacksmith, necklace), Is.False, "Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, necklace), Is.False, "Arcanist");
    }

    [Test]
    public void ANecklaceNobodyOffers_HasNoMerchantRestriction_WhenNoMerchantIsGiven()
    {
        LootDefinition necklace = Necklace();

        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(null, necklace), Is.True);
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(null, necklace), Is.True);
    }

    [Test]
    public void TheOtherCategories_KeepTheirRules()
    {
        LootDefinition wand = Synthetic("magic_wand", 140, 70, LootCategory.Weapon);
        LootDefinition sword = Synthetic("arming_sword", 140, 70, LootCategory.Weapon);
        LootDefinition armor = Synthetic("placeholder_armor", 100, 50, LootCategory.Armor);
        LootDefinition shield = Synthetic("a_shield", 100, 50, LootCategory.Shield);
        LootDefinition potion = Synthetic("CON_HEALTH_POTION", 40, 20, LootCategory.Consumable);
        LootDefinition gem = Synthetic("GEM_SWIFTNESS_FRAGMENT", 0, 15, LootCategory.Resource);

        // Buying from a merchant.
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, wand), Is.True, "wand at the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.General, wand), Is.False, "wand at the General");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, wand), Is.False, "wand at the Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, sword), Is.True, "sword at the Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, sword), Is.False, "sword at the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, armor), Is.True, "armor at the Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.General, armor), Is.False, "armor at the General");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, armor), Is.False, "armor at the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, shield), Is.True, "shield at the Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.General, potion), Is.True, "potion at the General");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, potion), Is.False, "potion at the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, potion), Is.False, "potion at the Blacksmith");

        // Selling to a merchant.
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.General, wand), Is.True, "wand to the General");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, wand), Is.True, "wand to the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Blacksmith, wand), Is.False, "wand to the Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Blacksmith, sword), Is.True, "sword to the Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, sword), Is.False, "sword to the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Blacksmith, armor), Is.True, "armor to the Blacksmith");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, armor), Is.False, "armor to the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, potion), Is.False, "potion to the Arcanist");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.General, potion), Is.True, "potion to the General");
        Assert.That(MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, gem), Is.False, "a gem comes from the backend offers, not from the Fusion stock");
    }

    // ---- P7: buy-back --------------------------------------------------------------------------------------------------------------

    [TestCase("VitalityNecklace")]
    [TestCase("EnduranceNecklace")]
    [TestCase("ArcaneNecklace")]
    [TestCase("ProtectionNecklace")]
    [TestCase("MysticNecklace")]
    public void ASoldNecklace_IsBuybackEligible(string asset) =>
        Assert.That(new EquipmentBuybackEligibilityPolicy().IsEligible(Necklace(asset)), Is.True);

    [Test]
    public void ANecklaceThatCannotBeTraded_IsNotBuybackEligible()
    {
        LootDefinition untradable = Object.Instantiate(Necklace());
        try
        {
            var serialized = new SerializedObject(untradable);
            serialized.FindProperty("_tradable").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(new EquipmentBuybackEligibilityPolicy().IsEligible(untradable), Is.False);

            serialized.FindProperty("_tradable").boolValue = true;
            serialized.FindProperty("_objectValue").intValue = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(new EquipmentBuybackEligibilityPolicy().IsEligible(untradable), Is.False);
        }
        finally { Object.DestroyImmediate(untradable); }
    }

    [Test]
    public void TheLedger_HoldsASoldNecklaceLikeAnyOtherEquipmentEntry_AtTheServersUnitPrice()
    {
        var ledger = new BuybackLedger();
        var data = new BuybackData
        {
            entries = new[]
            {
                new BuybackEntryData { entryId = "rapier-sale", lootId = "rapier", amount = 1, unitPrice = 15 },
                new BuybackEntryData { entryId = "necklace-sale", lootId = "vitality_necklace", amount = 1, unitPrice = 90 }
            }
        };

        ledger.Replace(data);

        Assert.That(ledger.Entries, Has.Count.EqualTo(2));
        Assert.That(ledger.Entries[1].EntryId, Is.EqualTo("necklace-sale"));
        Assert.That(ledger.Entries[1].LootId, Is.EqualTo(new LootId("vitality_necklace")));
        Assert.That((ledger.Entries[1].Amount, ledger.Entries[1].UnitPrice), Is.EqualTo((1, 90L)));
    }
}

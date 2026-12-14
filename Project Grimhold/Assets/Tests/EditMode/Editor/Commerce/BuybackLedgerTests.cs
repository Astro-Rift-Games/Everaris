using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public sealed class BuybackLedgerTests
{
    [Test]
    public void Replacement_IsWholesaleImmutableAndPublishesChangedIncludingEmptyHydration()
    {
        var ledger = new BuybackLedger();
        int changed = 0;
        ledger.Changed += () => changed++;
        var inventory = JsonUtility.FromJson<InventoryData>("{\"buyback\":{\"entries\":[{\"entryId\":\"sale\",\"lootId\":\"RES_WITHERED_BONE\",\"amount\":2,\"unitPrice\":9}]}}");
        ledger.Replace(inventory.buyback);
        Assert.That(ledger.Entries, Has.Count.EqualTo(1));
        Assert.That(ledger.Entries[0].EntryId, Is.EqualTo("sale"));
        Assert.That(ledger.Entries[0].LootId, Is.EqualTo(new LootId("RES_WITHERED_BONE")));
        Assert.That(ledger.Entries[0].Amount, Is.EqualTo(2));
        Assert.That(ledger.Entries[0].UnitPrice, Is.EqualTo(9));
        inventory.buyback.entries[0].amount = 99;
        Assert.That(ledger.Entries[0].Amount, Is.EqualTo(2));
        ledger.Replace(default);
        Assert.That(ledger.Entries, Is.Empty);
        Assert.That(changed, Is.EqualTo(2));
    }

    [Test]
    public void ContextHydration_ReplacesRowsAndReinitializationClearsAccountState()
    {
        var owner = new GameObject("Buyback hydration");
        try
        {
            var context = owner.AddComponent<ApplicationStashContext>();
            var inventory = new InventoryData { buyback = new BuybackData { entries = new[]
            {
                new BuybackEntryData { entryId = "first", lootId = "RES_WITHERED_BONE", amount = 1, unitPrice = 9 }
            } } };
            context.HydrateBuyback(inventory);
            Assert.That(context.BuybackLedger.Entries[0].EntryId, Is.EqualTo("first"));
            context.HydrateBuyback(default);
            Assert.That(context.BuybackLedger.Entries.Count, Is.Zero);
            context.HydrateBuyback(inventory);
            context.Initialize(null, null, null, null, null);
            Assert.That(context.BuybackLedger.Entries.Count, Is.Zero);
        }
        finally { Object.DestroyImmediate(owner); }
    }

    // Doc 23 §8.3: every legitimately sold tradable item with positive ObjectValue and SellValuePerUnit
    // enters shared buyback (excluding None, legacy Quest=11, zero-value items, and non-tradables).
    [TestCase(LootCategory.None, false)]
    [TestCase(LootCategory.Resource, true)]
    [TestCase(LootCategory.Treasure, true)]
    [TestCase(LootCategory.Consumable, true)]
    [TestCase(LootCategory.Utility, true)]
    [TestCase((LootCategory)11, false)]
    [TestCase(LootCategory.Weapon, true)]
    [TestCase(LootCategory.Helmet, true)]
    [TestCase(LootCategory.Armor, true)]
    [TestCase(LootCategory.Gloves, true)]
    [TestCase(LootCategory.Boots, true)]
    [TestCase(LootCategory.Shield, true)]
    [TestCase(LootCategory.Necklace, true)]
    public void Eligibility_FollowsDoc23BuybackRules(LootCategory category, bool expected) =>
        AssertEligibility(category, objectValue: 60, sellValue: 60, tradable: true, expected);

    [TestCase(LootCategory.Weapon)]
    [TestCase(LootCategory.Helmet)]
    [TestCase(LootCategory.Armor)]
    [TestCase(LootCategory.Gloves)]
    [TestCase(LootCategory.Boots)]
    [TestCase(LootCategory.Shield)]
    [TestCase(LootCategory.Necklace)]
    [TestCase(LootCategory.Resource)]
    public void Eligibility_ZeroObjectValue_IsNotEligible(LootCategory category) =>
        AssertEligibility(category, objectValue: 0, sellValue: 60, tradable: true, expected: false);

    [Test]
    public void Eligibility_ZeroSellValue_IsNotEligible() =>
        AssertEligibility(LootCategory.Utility, objectValue: 35, sellValue: 0, tradable: true, expected: false);

    [Test]
    public void Eligibility_NonTradable_IsNotEligible() =>
        AssertEligibility(LootCategory.Weapon, objectValue: 60, sellValue: 60, tradable: false, expected: false);

    [Test]
    public void MissingDefinition_IsNotEligible() =>
        Assert.That(new EquipmentBuybackEligibilityPolicy().IsEligible(null), Is.False);

    private static void AssertEligibility(LootCategory category, int objectValue, int sellValue, bool tradable, bool expected)
    {
        var definition = ScriptableObject.CreateInstance<LootDefinition>();
        try
        {
            var serialized = new SerializedObject(definition);
            serialized.FindProperty("_category").intValue = (int)category;
            serialized.FindProperty("_objectValue").intValue = objectValue;
            serialized.FindProperty("_sellValuePerUnit").intValue = sellValue;
            serialized.FindProperty("_tradable").boolValue = tradable;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(new EquipmentBuybackEligibilityPolicy().IsEligible(definition), Is.EqualTo(expected));
        }
        finally { Object.DestroyImmediate(definition); }
    }
}

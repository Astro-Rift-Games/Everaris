#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.IO;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// TASK-348 S1, S2, S5 (T2): the shared imbuing wire-contract table published by the backend suite
/// (<c>backend/tests/fixtures/imbue-wire-contract.json</c>, same entry format as the socket table). Unity and the backend must
/// reach the same verdict on every entry, and a valid entry must re-serialize to exactly the <c>imbue</c> it was read from.
/// </summary>
public sealed class ImbueWireContractTests
{
    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "imbue-wire-contract.json"));

    private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    public static IEnumerable<TestCaseData> Entries()
    {
        if (!File.Exists(ContractPath))
        {
            yield return new TestCaseData(null).SetName("ContractFileIsMissing");
            yield break;
        }

        foreach (JToken entry in JArray.Parse(File.ReadAllText(ContractPath)))
            yield return new TestCaseData(entry.ToString(Formatting.None)).SetName("Entry_" + (string)entry["name"]);
    }

    [Test]
    public void TheSharedContractTableExistsAndCoversBothVerdicts()
    {
        Assert.That(File.Exists(ContractPath), Is.True, ContractPath);
        JArray table = JArray.Parse(File.ReadAllText(ContractPath));
        Assert.That(table.Count, Is.GreaterThan(10));
        Assert.That(table, Has.Some.Matches<JToken>(entry => (bool)entry["expected"]));
        Assert.That(table, Has.Some.Matches<JToken>(entry => !(bool)entry["expected"]));
        Assert.That(System.Linq.Enumerable.Count(Entries()), Is.EqualTo(table.Count), "Every entry of the table is one test case.");
        var names = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(table, entry => (string)entry["name"]));
        Assert.That(System.Linq.Enumerable.Count(System.Linq.Enumerable.Distinct(names)), Is.EqualTo(table.Count),
            "Entry names are unique, so no case hides another.");
    }

    [TestCaseSource(nameof(Entries))]
    public void UnityReachesTheContractVerdict_AndRewritesValidImbuingsExactly(string entryJson)
    {
        Assert.That(entryJson, Is.Not.Null, "backend/tests/fixtures/imbue-wire-contract.json is missing");
        var entry = JObject.Parse(entryJson);
        int schema = (int)entry["schema"];
        bool expected = (bool)entry["expected"];
        var inventory = (JObject)entry["inventory"];
        // The strict wire readers throw on a malformed block (extra key, fraction, numeric string): that is a rejection too.
        bool accepted;
        System.Collections.Generic.List<StashItem> normalized = null;
        try
        {
            var items = JsonConvert.DeserializeObject<InventoryItemData[]>(inventory["stash"].ToString());
            accepted = ApplicationStashServiceBootstrapper.TryNormalizeItems(items, Catalog, "stash", out normalized, schema);
        }
        catch (JsonException)
        {
            accepted = false;
        }

        Assert.That(accepted, Is.EqualTo(expected), (string)entry["name"]);
        if (!accepted || normalized.Count == 0) return;

        string lootId = (string)entry["lootId"];
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
        JToken input = inventory["stash"][0]["instance"]["modifiers"];
        EquipmentInstanceData rewritten = EquipmentInstanceData.FromInstance(normalized[0].Instance);
        JToken output = JObject.Parse(JsonConvert.SerializeObject(rewritten))["modifiers"];
        bool inputAbsent = input == null || input.Type == JTokenType.Null;
        bool outputAbsent = output == null || output.Type == JTokenType.Null;

        // The imbuing the document holds is the imbuing the instance holds.
        JToken inputImbue = inputAbsent ? null : input["imbue"];
        Assert.That(normalized[0].Instance.HasImbue, Is.EqualTo(inputImbue != null), (string)entry["name"]);

        if (definition.Category == LootCategory.Weapon)
        {
            // A weapon re-serializes its socket fields too, so only the imbuing subtree must come back exactly.
            JToken outputImbue = outputAbsent ? null : output["imbue"];
            Assert.That(JToken.DeepEquals(inputImbue, outputImbue) || (inputImbue == null && outputImbue == null), Is.True,
                $"{(string)entry["name"]}: {inputImbue?.ToString(Formatting.None)} != {outputImbue?.ToString(Formatting.None)}");
            return;
        }

        // Armor and shield: the cache writer must give back the very modifiers that were read.
        if (inputAbsent) Assert.That(outputAbsent, Is.True, (string)entry["name"]);
        else Assert.That(JToken.DeepEquals(input, output), Is.True, $"{(string)entry["name"]}: {input.ToString(Formatting.None)} != {output?.ToString(Formatting.None)}");
    }
}
#endif

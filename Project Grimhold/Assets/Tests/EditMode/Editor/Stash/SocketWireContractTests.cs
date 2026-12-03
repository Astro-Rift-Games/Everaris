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
/// TASK-344 T3 (S1): the shared socket wire-contract table published by the backend suite
/// (<c>backend/tests/fixtures/socket-wire-contract.json</c>). Unity and the backend must reach the same verdict on every
/// entry, and a valid armor or shield entry must re-serialize to exactly the modifiers it was read from.
/// </summary>
public sealed class SocketWireContractTests
{
    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "socket-wire-contract.json"));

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
    public void TheSharedContractTableExistsAndIsNotEmpty()
    {
        Assert.That(File.Exists(ContractPath), Is.True, ContractPath);
        Assert.That(JArray.Parse(File.ReadAllText(ContractPath)).Count, Is.GreaterThan(20));
    }

    [TestCaseSource(nameof(Entries))]
    public void UnityReachesTheContractVerdict_AndRewritesValidPiecesExactly(string entryJson)
    {
        Assert.That(entryJson, Is.Not.Null, "backend/tests/fixtures/socket-wire-contract.json is missing");
        var entry = JObject.Parse(entryJson);
        int schema = (int)entry["schema"];
        bool expected = (bool)entry["expected"];
        var inventory = (JObject)entry["inventory"];
        var items = JsonConvert.DeserializeObject<InventoryItemData[]>(inventory["stash"].ToString());

        bool accepted = ApplicationStashServiceBootstrapper.TryNormalizeItems(items, Catalog, "stash", out var normalized, schema);

        Assert.That(accepted, Is.EqualTo(expected), (string)entry["name"]);
        if (!accepted || normalized.Count == 0) return;

        string lootId = (string)entry["lootId"];
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
        if (definition.Category == LootCategory.Weapon) return;

        // Armor and shield: the cache and request writers must give back the very modifiers that were read.
        JToken input = inventory["stash"][0]["instance"]["modifiers"];
        EquipmentInstanceData rewritten = EquipmentInstanceData.FromInstance(normalized[0].Instance);
        JToken output = JObject.Parse(JsonConvert.SerializeObject(rewritten))["modifiers"];
        bool inputAbsent = input == null || input.Type == JTokenType.Null;
        if (inputAbsent) Assert.That(output == null || output.Type == JTokenType.Null, Is.True, (string)entry["name"]);
        else Assert.That(JToken.DeepEquals(input, output), Is.True, $"{(string)entry["name"]}: {input.ToString(Formatting.None)} != {output?.ToString(Formatting.None)}");
    }
}
#endif

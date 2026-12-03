#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

/// <summary>TASK-283 T8: provisional Dungeon weapon-variant generation; TASK-344 T6a-5: the bound of each extraction RPC.</summary>
public sealed class WeaponInstanceGenerationDefaultsTests
{
    private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
    // Placeholder pool (Balance owns it, Doc 09 section 8.1): the nine conventional Fragment gems.
    private static readonly string[] Gems =
    {
        "GEM_SWIFTNESS_FRAGMENT", "GEM_FORTITUDE_FRAGMENT", "GEM_PHYSICAL_PROTECTION_FRAGMENT",
        "GEM_MAGIC_PROTECTION_FRAGMENT", "GEM_GUARDIAN_FRAGMENT", "GEM_ENERGY_FRAGMENT",
        "GEM_MANA_FRAGMENT", "GEM_AGILITY_FRAGMENT", "GEM_FOCUS_FRAGMENT"
    };

    private LootDefinitionCatalog _catalog;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
        Assert.That(_catalog, Is.Not.Null);
    }

    private List<int> WeaponIndices()
    {
        var indices = new List<int>();
        for (int index = 0; index < _catalog.DefinitionCount; index++)
        {
            if (_catalog.TryGetByIndex(index, out LootDefinition definition) &&
                definition.Category == LootCategory.Weapon)
            {
                indices.Add(index);
            }
        }

        return indices;
    }

    [Test]
    public void Rules_AreValidForTheProductionCatalog()
    {
        Assert.That(WeaponInstanceGenerationDefaults.TryGetRules(_catalog, out WeaponInstanceGenerationRules rules), Is.True);
        Assert.That(rules.TryValidate(out string error), Is.True, error);
        Assert.That(rules.GemPoolCount, Is.EqualTo(9));
    }

    [Test]
    public void Units_AreDeterministicLegalAndMixPlainAndVariants()
    {
        Assert.That(WeaponInstanceGenerationDefaults.TryGetRules(_catalog, out WeaponInstanceGenerationRules rules), Is.True);
        int plain = 0;
        int variants = 0;
        foreach (int index in WeaponIndices())
        {
            _catalog.TryGetByIndex(index, out LootDefinition definition);
            for (ulong seed = 1; seed <= 300; seed++)
            {
                Assert.That(WeaponInstanceGenerationDefaults.TryGenerateUnit(
                    _catalog, rules, index, seed, 0, out WeaponInstanceModifiersNetworkData first, out string error), Is.True, error);
                Assert.That(WeaponInstanceGenerationDefaults.TryGenerateUnit(
                    _catalog, rules, index, seed, 0, out WeaponInstanceModifiersNetworkData again, out error), Is.True, error);
                Assert.That(again, Is.EqualTo(first), "The same seed and unit must reproduce the variant.");

                if (first.IsEmpty)
                {
                    plain++;
                    continue;
                }

                variants++;
                Assert.That(first.TryResolve(_catalog, definition.WeaponDefinition.NaturalScalingAttribute,
                    out WeaponInstanceModifiers modifiers, out error), Is.True, error);
                for (int socket = 0; socket < modifiers.GemSocketCount; socket++)
                {
                    if (modifiers.TryGetGemSocket(socket, out WeaponGemSocket gem) && gem.IsOccupied)
                    {
                        Assert.That(Gems, Contains.Item(gem.GemLootId.Value));
                    }
                }
            }
        }

        Assert.That(plain, Is.GreaterThan(0), "Some weapons stay plain.");
        Assert.That(variants, Is.GreaterThan(0), "Some weapons roll a variant.");
    }

    [Test]
    public void UnitsOfOneStack_RollIndependently()
    {
        Assert.That(WeaponInstanceGenerationDefaults.TryGetRules(_catalog, out WeaponInstanceGenerationRules rules), Is.True);
        int index = WeaponIndices()[0];
        var seen = new HashSet<int>();
        for (int unit = 0; unit < 40; unit++)
        {
            Assert.That(WeaponInstanceGenerationDefaults.TryGenerateUnit(
                _catalog, rules, index, 7, unit, out WeaponInstanceModifiersNetworkData data, out string error), Is.True, error);
            seen.Add(data.PackedValue);
        }

        Assert.That(seen.Count, Is.GreaterThan(1));
    }

    // TASK-344 T6a-5 (S12): the extraction is two RPCs, each bounded by slot counts and never by the catalog. The bytes are counted
    // from the real parameter list of each RPC, so adding a parameter or an array without giving it a bound here fails the test.
    // Assumptions that are not verified against Fusion: 4 bytes of length header per array, and the 512-byte RPC limit (a project
    // figure); the test keeps each RPC under 480 bytes to leave that headroom.
    private const int RpcBudgetBytes = 480;
    private const int ArrayHeaderBytes = sizeof(int);

    private static readonly Dictionary<string, int> RpcArrayBounds = new()
    {
        ["unitCatalogIndices"] = ExtractionPayloadBuilder.MaxStagedUnits,
        ["unitWords"] = ExtractionPayloadBuilder.MaxStagedUnits * ExtractionPayloadBuilder.WordsPerUnit,
        ["slotWords"] = ExtractionPayloadBuilder.SlotWordCount,
        // At most one aggregate entry per non-equipment type, and each type needs a backpack slot.
        ["catalogIndices"] = ExtractionPayloadBuilder.MaxStagedUnits,
        ["amounts"] = ExtractionPayloadBuilder.MaxStagedUnits,
    };

    private static int RpcWorstCaseBytes(string methodName)
    {
        System.Reflection.MethodInfo method = typeof(PlayerExtractionLootSaver).GetMethod(
            methodName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, methodName);
        int bytes = 0;
        foreach (System.Reflection.ParameterInfo parameter in method.GetParameters())
        {
            if (parameter.ParameterType == typeof(int)) bytes += sizeof(int);
            else if (parameter.ParameterType == typeof(long)) bytes += sizeof(long);
            else if (parameter.ParameterType == typeof(int[]))
            {
                Assert.That(RpcArrayBounds.TryGetValue(parameter.Name, out int bound), Is.True,
                    $"{methodName}.{parameter.Name} has no slot-count bound in this test.");
                bytes += ArrayHeaderBytes + bound * sizeof(int);
            }
            else Assert.Fail($"{methodName}.{parameter.Name} is a {parameter.ParameterType.Name}: give it a size here.");
        }

        return bytes;
    }

    [Test]
    public void ExtractionStageRpc_WorstCasePayloadStaysBelowTheRpcLimit()
    {
        // 30 backpack equipment units (index and two words each) plus the two words of each of the eight slots.
        int bytes = RpcWorstCaseBytes("RPC_StageExtractionUnitsOnInputAuthority");

        Assert.That(bytes, Is.LessThan(RpcBudgetBytes),
            $"Worst-case unit-staging RPC payload is {bytes} bytes; keep headroom under Fusion's 512-byte limit.");
        Assert.That(bytes, Is.GreaterThan(4 * (1 + 30 + 60 + 16)), "The count must include every staged array.");
    }

    [Test]
    public void ExtractionCommitRpc_WorstCasePayloadStaysBelowTheRpcLimit()
    {
        // 30 non-equipment types (index and amount), the eight slot indices, the staged count and digest, and the progression values.
        int bytes = RpcWorstCaseBytes("RPC_CommitExtractionOnInputAuthority");

        Assert.That(bytes, Is.LessThan(RpcBudgetBytes),
            $"Worst-case extraction commit RPC payload is {bytes} bytes; keep headroom under Fusion's 512-byte limit.");
        Assert.That(bytes, Is.GreaterThan(4 * (1 + 60 + 8 + 2)), "The count must include every commit parameter.");
    }

    [Test]
    public void ExtractionRpcBounds_DoNotDependOnTheCatalogSize()
    {
        // The old single RPC grew with one aggregate entry per weapon template; the two bounds above use slot counts only.
        Assert.That(WeaponIndices().Count, Is.GreaterThan(0));
        Assert.That(RpcArrayBounds.Values, Has.All.LessThanOrEqualTo(2 * PlayerLootReceiver.PhysicalSlotCount));
    }
}
#endif

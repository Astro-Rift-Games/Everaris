using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Generates the 43 gem catalog assets of TASK-343 S1 and TASK-362 (Doc 25 section 2, Doc 14): one <see cref="GemDefinition"/> and
/// one <see cref="LootDefinition"/> <c>GEM_&lt;TYPE&gt;_&lt;SIZE&gt;</c> per entry of <see cref="GemCatalogRules"/>,
/// registered in the loot catalog and in the Raid loot Value catalog.
///
/// Re-run behavior: the run is idempotent and designer-safe. Assets that do not exist are created with every field
/// set from <see cref="GemCatalogRules"/> (names, descriptions, rarity, values, flags, placeholder art). Assets that
/// already exist keep every tunable value untouched (display name, description, art, rarity, object/sell/buy values,
/// flags, Raid Value); only the structural contract is repaired: id, Resource category, StackMax 1, the link to its
/// GemDefinition and that GemDefinition's type and size. Missing catalog registrations are added; nothing is removed (retired definitions are deleted by hand, see GemCatalogAssetsTests).
/// </summary>
public static class GemCatalogGenerator
{
    public const string LootDefinitionsFolder = "Assets/Scriptable Objects/Loot/Definitions";
    public const string GemDefinitionsFolder = "Assets/Scriptable Objects/Loot/Gems";
    public const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
    public const string ValueCatalogPath = "Assets/Scriptable Objects/RaidLootValueCatalog.asset";

    // Placeholder art is borrowed from the slot-unlock material until gem art exists.
    private const string PlaceholderArtLootId = "RES_ATTUNEMENT_GEM";

    [MenuItem("Grimhold/Loot/Generate Gem Catalog")]
    public static void GenerateFromMenu()
    {
        var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
        var valueCatalog = AssetDatabase.LoadAssetAtPath<RaidLootValueCatalog>(ValueCatalogPath);
        if (catalog == null || valueCatalog == null)
        {
            Debug.LogError($"[Gem Catalog] Missing '{CatalogPath}' or '{ValueCatalogPath}'; nothing generated.");
            return;
        }

        if (!catalog.TryGet(PlaceholderArtLootId, out LootDefinition artSource) || artSource.Icon == null ||
            artSource.WorldSprite == null)
        {
            Debug.LogError($"[Gem Catalog] '{PlaceholderArtLootId}' with icon and world sprite is required as placeholder art; nothing generated.");
            return;
        }

        EnsureFolder(LootDefinitionsFolder);
        EnsureFolder(GemDefinitionsFolder);
        GemCatalogGenerationReport report = Generate(new GemCatalogGenerationTargets(
            LootDefinitionsFolder, GemDefinitionsFolder, catalog, valueCatalog, artSource.Icon, artSource.WorldSprite));

        if (!catalog.TryValidate(out string error))
        {
            Debug.LogError($"[Gem Catalog] The loot catalog is invalid after generation: {error}");
        }

        Debug.Log($"[Gem Catalog] {report}. Existing assets keep their tuned values; only the structural contract is repaired.");
    }

    public static GemCatalogGenerationReport Generate(GemCatalogGenerationTargets targets)
    {
        if (targets == null) throw new System.ArgumentNullException(nameof(targets));

        HashSet<Object> inCatalog = ReadCatalogRegistrations(targets.Catalog);
        HashSet<Object> inValueCatalog = ReadValueRegistrations(targets.ValueCatalog);
        int createdGems = 0, createdLoots = 0, repaired = 0, registeredCatalog = 0, registeredValue = 0;

        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                bool repairedEntry = false;
                GemDefinition gem = LoadOrCreateGem(targets, entry, out bool gemCreated, out bool gemRepaired);
                LootDefinition loot = LoadOrCreateLoot(targets, entry, gem, out bool lootCreated, out bool lootRepaired);
                createdGems += gemCreated ? 1 : 0;
                createdLoots += lootCreated ? 1 : 0;
                repairedEntry = (gemRepaired && !gemCreated) || (lootRepaired && !lootCreated);
                repaired += repairedEntry ? 1 : 0;

                if (inCatalog.Add(loot))
                {
                    AppendCatalogEntry(targets.Catalog, loot);
                    registeredCatalog++;
                }

                if (inValueCatalog.Add(loot))
                {
                    AppendValueEntry(targets.ValueCatalog, loot, entry.ObjectValue);
                    registeredValue++;
                }
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
        }

        EditorUtility.SetDirty(targets.Catalog);
        EditorUtility.SetDirty(targets.ValueCatalog);
        AssetDatabase.SaveAssets();
        return new GemCatalogGenerationReport(createdGems, createdLoots, repaired, registeredCatalog, registeredValue);
    }

    private static GemDefinition LoadOrCreateGem(
        GemCatalogGenerationTargets targets, GemCatalogEntry entry, out bool created, out bool repaired)
    {
        string path = $"{targets.GemDefinitionsFolder}/{entry.Id}.asset";
        var gem = AssetDatabase.LoadAssetAtPath<GemDefinition>(path);
        created = gem == null;
        if (created)
        {
            gem = ScriptableObject.CreateInstance<GemDefinition>();
            AssetDatabase.CreateAsset(gem, path);
        }

        var serialized = new SerializedObject(gem);
        SerializedProperty type = serialized.FindProperty("_type");
        SerializedProperty size = serialized.FindProperty("_size");
        repaired = type.intValue != (int)entry.Type || size.intValue != (int)entry.Size;
        if (repaired)
        {
            type.intValue = (int)entry.Type;
            size.intValue = (int)entry.Size;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(gem);
        }

        return gem;
    }

    private static LootDefinition LoadOrCreateLoot(
        GemCatalogGenerationTargets targets, GemCatalogEntry entry, GemDefinition gem, out bool created, out bool repaired)
    {
        string path = $"{targets.LootDefinitionsFolder}/{entry.Id}.asset";
        var loot = AssetDatabase.LoadAssetAtPath<LootDefinition>(path);
        created = loot == null;
        if (created)
        {
            loot = ScriptableObject.CreateInstance<LootDefinition>();
            AssetDatabase.CreateAsset(loot, path);
            ApplyInitialValues(loot, entry, gem, targets);
            repaired = false;
            return loot;
        }

        repaired = RepairStructure(loot, entry, gem);
        return loot;
    }

    private static void ApplyInitialValues(
        LootDefinition loot, GemCatalogEntry entry, GemDefinition gem, GemCatalogGenerationTargets targets)
    {
        GemFamily family = GemCatalogRules.GetFamily(entry.Type);
        var serialized = new SerializedObject(loot);
        serialized.FindProperty("_id").stringValue = entry.Id;
        serialized.FindProperty("_displayName").stringValue = entry.DisplayName;
        serialized.FindProperty("_description").stringValue = family == GemFamily.Elemental
            ? "No se engasta: se consume para imbuir."
            : "Se engasta de forma permanente en un arma.";
        serialized.FindProperty("_icon").objectReferenceValue = targets.Icon;
        serialized.FindProperty("_worldSprite").objectReferenceValue = targets.WorldSprite;
        // intValue, not enumValueIndex: LootCategory has obsolete aliases that shift the enum index.
        serialized.FindProperty("_category").intValue = (int)LootCategory.Resource;
        serialized.FindProperty("_rarity").intValue = (int)RarityFor(entry);
        serialized.FindProperty("_objectValue").intValue = entry.ObjectValue;
        serialized.FindProperty("_stackMax").intValue = 1;
        serialized.FindProperty("_maxTransportable").intValue = 0;
        serialized.FindProperty("_family").stringValue = "Gems";
        SerializedProperty tags = serialized.FindProperty("_tags");
        tags.arraySize = 3;
        tags.GetArrayElementAtIndex(0).stringValue = "resource";
        tags.GetArrayElementAtIndex(1).stringValue = "gem";
        tags.GetArrayElementAtIndex(2).stringValue = family.ToString().ToLowerInvariant();
        serialized.FindProperty("_tradable").boolValue = true;
        serialized.FindProperty("_canBeTransferred").boolValue = true;
        serialized.FindProperty("_canEnterDungeon").boolValue = true;
        serialized.FindProperty("_canBeFoundInDungeon").boolValue = true;
        serialized.FindProperty("_canBeDiscarded").boolValue = true;
        serialized.FindProperty("_canBeUsed").boolValue = false;
        serialized.FindProperty("_missionCompatible").boolValue = false;
        serialized.FindProperty("_useMode").intValue = (int)ItemUseMode.None;
        serialized.FindProperty("_isTrainingWeapon").boolValue = false;
        serialized.FindProperty("_extractionValuePerUnit").intValue = entry.ObjectValue;
        serialized.FindProperty("_sellValuePerUnit").intValue = entry.SellValuePerUnit;
        serialized.FindProperty("_buyValuePerUnit").intValue = 0; // Merchant buy prices and listing are TASK-350.
        serialized.FindProperty("_defaultPickupQuantity").intValue = 1;
        serialized.FindProperty("_gemDefinition").objectReferenceValue = gem;
        serialized.FindProperty("_quickSlotCompatible").boolValue = false;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(loot);
    }

    private static bool RepairStructure(LootDefinition loot, GemCatalogEntry entry, GemDefinition gem)
    {
        var serialized = new SerializedObject(loot);
        SerializedProperty id = serialized.FindProperty("_id");
        SerializedProperty category = serialized.FindProperty("_category");
        SerializedProperty stackMax = serialized.FindProperty("_stackMax");
        SerializedProperty link = serialized.FindProperty("_gemDefinition");
        bool repaired = id.stringValue != entry.Id || category.intValue != (int)LootCategory.Resource ||
                        stackMax.intValue != 1 || link.objectReferenceValue != gem;
        if (!repaired) return false;

        id.stringValue = entry.Id;
        category.intValue = (int)LootCategory.Resource;
        stackMax.intValue = 1;
        link.objectReferenceValue = gem;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(loot);
        return true;
    }

    private static LootRarity RarityFor(GemCatalogEntry entry)
    {
        if (GemCatalogRules.GetFamily(entry.Type) == GemFamily.Special) return LootRarity.Rare;
        return entry.Size switch
        {
            GemSize.Fragment => LootRarity.Common,
            GemSize.Shard => LootRarity.Uncommon,
            GemSize.Gem => LootRarity.Rare,
            _ => LootRarity.Epic
        };
    }

    private static HashSet<Object> ReadCatalogRegistrations(LootDefinitionCatalog catalog)
    {
        SerializedProperty list = new SerializedObject(catalog).FindProperty("_definitions");
        var registered = new HashSet<Object>();
        for (int index = 0; index < list.arraySize; index++)
        {
            Object definition = list.GetArrayElementAtIndex(index).objectReferenceValue;
            if (definition != null) registered.Add(definition);
        }

        return registered;
    }

    private static HashSet<Object> ReadValueRegistrations(RaidLootValueCatalog valueCatalog)
    {
        SerializedProperty list = new SerializedObject(valueCatalog).FindProperty("_entries");
        var registered = new HashSet<Object>();
        for (int index = 0; index < list.arraySize; index++)
        {
            Object definition = list.GetArrayElementAtIndex(index).FindPropertyRelative("_lootDefinition").objectReferenceValue;
            if (definition != null) registered.Add(definition);
        }

        return registered;
    }

    private static void AppendCatalogEntry(LootDefinitionCatalog catalog, LootDefinition loot)
    {
        var serialized = new SerializedObject(catalog);
        SerializedProperty list = serialized.FindProperty("_definitions");
        int index = list.arraySize;
        list.InsertArrayElementAtIndex(index);
        list.GetArrayElementAtIndex(index).objectReferenceValue = loot;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void AppendValueEntry(RaidLootValueCatalog valueCatalog, LootDefinition loot, int valuePerUnit)
    {
        var serialized = new SerializedObject(valueCatalog);
        SerializedProperty list = serialized.FindProperty("_entries");
        int index = list.arraySize;
        list.InsertArrayElementAtIndex(index);
        SerializedProperty entry = list.GetArrayElementAtIndex(index);
        entry.FindPropertyRelative("_lootDefinition").objectReferenceValue = loot;
        entry.FindPropertyRelative("_valuePerUnit").longValue = valuePerUnit;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
    }
}

using System;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Temporary asset folder for tests that run the animation generators, so a test never rewrites the
/// committed clips, sets or VFX the generators normally own. Create it in SetUp and delete it in TearDown.
/// </summary>
internal static class GeneratedAnimationTestSandbox
{
    private const string Parent = "Assets/Tests/EditMode/Editor/Player/Presentation";
    private const string DefinitionRoot = "Assets/Scriptable Objects/Loot/Definitions/";
    private static readonly string[] AttackClipFields = { "_attackN", "_attackNE", "_attackNW", "_attackS", "_attackSE", "_attackSW" };

    public static string Create()
    {
        string guid = AssetDatabase.CreateFolder(Parent, "GeneratedAnimationSandbox_" + Guid.NewGuid().ToString("N"));
        return AssetDatabase.GUIDToAssetPath(guid);
    }

    public static void Delete(string root)
    {
        if (!string.IsNullOrEmpty(root)) AssetDatabase.DeleteAsset(root);
    }

    /// <summary>
    /// Copies a one-handed weapon definition, its Main Hand set, the six Main Hand clips and its attack VFX under
    /// <paramref name="root"/>/<paramref name="lootName"/>, rewired to each other. The clips keep their file names,
    /// so the generator run with this root and weapon name overwrites those copies and never a committed asset.
    /// </summary>
    public static WeaponDefinition CopyWeapon(string lootName, string root)
    {
        WeaponDefinition original = AssetDatabase.LoadAssetAtPath<LootDefinition>(DefinitionRoot + lootName + ".asset").WeaponDefinition;
        DirectionalAttackAnimationSet originalSet = original.Presentation.AttackAnimationSet;
        string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(root, lootName));

        var setCopy = AssetDatabase.LoadAssetAtPath<DirectionalAttackAnimationSet>(
            Copy(AssetDatabase.GetAssetPath(originalSet), folder));
        using (var set = new SerializedObject(setCopy))
        {
            for (int direction = 0; direction < 6; direction++)
            {
                string clip = Copy(AssetDatabase.GetAssetPath(originalSet.GetAttackClip(direction)), folder);
                set.FindProperty(AttackClipFields[direction]).objectReferenceValue =
                    AssetDatabase.LoadAssetAtPath<AnimationClip>(clip);
            }
            set.ApplyModifiedPropertiesWithoutUndo();
        }
        AssetDatabase.SaveAssetIfDirty(setCopy);

        var weaponCopy = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(Copy(AssetDatabase.GetAssetPath(original), folder));
        using (var weapon = new SerializedObject(weaponCopy))
        {
            SerializedProperty presentation = weapon.FindProperty("_presentation");
            presentation.FindPropertyRelative("_attackAnimationSet").objectReferenceValue = setCopy;
            AttackVfxDefinition vfx = original.Presentation.AttackVfx;
            if (vfx != null)
                presentation.FindPropertyRelative("_attackVfx").objectReferenceValue =
                    AssetDatabase.LoadAssetAtPath<AttackVfxDefinition>(Copy(AssetDatabase.GetAssetPath(vfx), folder));
            weapon.ApplyModifiedPropertiesWithoutUndo();
        }
        AssetDatabase.SaveAssetIfDirty(weaponCopy);
        return weaponCopy;
    }

    private static string Copy(string source, string folder)
    {
        string destination = $"{folder}/{Path.GetFileName(source)}";
        if (!AssetDatabase.CopyAsset(source, destination))
            throw new InvalidOperationException($"Cannot copy {source} to {destination}.");
        return destination;
    }
}

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// S4: LootDefinition carries an optional Interactable world sprite (presentation only) assigned from the
    /// sibling "-Interactable.png" of its world sprite. Definitions without that art keep it null.
    /// </summary>
    public sealed class LootDefinitionInteractableSpriteTests
    {
        private const string DefinitionsFolder = "Assets/Scriptable Objects/Loot/Definitions";
        private const string BaseSuffix = "-Base.png";
        private const string InteractableSuffix = "-Interactable.png";

        [Test]
        public void DefinitionsWithSiblingInteractableArt_AssignExactlyThatSprite()
        {
            int withVariant = 0;
            foreach ((LootDefinition definition, string worldPath, string interactablePath) in EnumerateDefinitions())
            {
                if (interactablePath == null)
                {
                    continue;
                }

                withVariant++;
                var expected = AssetDatabase.LoadAssetAtPath<Sprite>(interactablePath);
                Assert.That(expected, Is.Not.Null, interactablePath);
                Assert.That(definition.InteractableWorldSprite, Is.EqualTo(expected),
                    $"{definition.name}: world '{worldPath}' should use '{interactablePath}'.");
                Assert.That(definition.WorldSprite, Is.Not.EqualTo(definition.InteractableWorldSprite), definition.name);
            }

            Assert.That(withVariant, Is.GreaterThan(0), "No definition resolved a sibling Interactable sprite.");
        }

        [Test]
        public void AssignedPairs_MatchPixelsPerUnitPivotFilterModeAndImportSetup()
        {
            int checkedPairs = 0;
            foreach ((LootDefinition definition, string worldPath, string interactablePath) in EnumerateDefinitions())
            {
                if (interactablePath == null)
                {
                    continue;
                }

                checkedPairs++;
                Sprite world = definition.WorldSprite;
                Sprite interactable = definition.InteractableWorldSprite;
                Assert.That(interactable, Is.Not.Null, definition.name);
                Assert.That(interactable.pixelsPerUnit, Is.EqualTo(world.pixelsPerUnit), $"{definition.name} PPU");
                Assert.That(NormalizedPivot(interactable), Is.EqualTo(NormalizedPivot(world)), $"{definition.name} pivot");
                Assert.That(interactable.texture.filterMode, Is.EqualTo(world.texture.filterMode), $"{definition.name} filter");

                var worldImporter = (TextureImporter)AssetImporter.GetAtPath(worldPath);
                var interactableImporter = (TextureImporter)AssetImporter.GetAtPath(interactablePath);
                Assert.That(interactableImporter.spriteImportMode, Is.EqualTo(worldImporter.spriteImportMode),
                    $"{definition.name} sprite mode");
                Assert.That(
                    interactableImporter.secondarySpriteTextures.Length,
                    Is.EqualTo(worldImporter.secondarySpriteTextures.Length),
                    $"{definition.name} secondary textures");
            }

            Assert.That(checkedPairs, Is.GreaterThan(0));
        }

        [Test]
        public void DefinitionsWithoutVariant_KeepNullInteractableSpriteAndStillValidate()
        {
            int withoutVariant = 0;
            foreach ((LootDefinition definition, string _, string interactablePath) in EnumerateDefinitions())
            {
                if (interactablePath != null)
                {
                    continue;
                }

                withoutVariant++;
                Assert.That(definition.InteractableWorldSprite, Is.Null, definition.name);
                Assert.That(definition.TryValidate(out string error), Is.True, $"{definition.name}: {error}");
            }

            Assert.That(withoutVariant, Is.GreaterThan(0), "Expected equipment definitions without Interactable art (ART-52).");
        }

        private static Vector2 NormalizedPivot(Sprite sprite)
        {
            return new Vector2(sprite.pivot.x / sprite.rect.width, sprite.pivot.y / sprite.rect.height);
        }

        // Sibling rule: "<name>-Base.png" -> "<name>-Interactable.png"; art without the "-Base" suffix
        // (Coins.png) -> "<name>-Interactable.png". Null when no such file exists.
        private static IEnumerable<(LootDefinition definition, string worldPath, string interactablePath)> EnumerateDefinitions()
        {
            string[] guids = AssetDatabase.FindAssets("t:LootDefinition", new[] { DefinitionsFolder });
            Assert.That(guids.Length, Is.GreaterThan(0));
            foreach (string guid in guids)
            {
                var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                string worldPath = definition.WorldSprite != null ? AssetDatabase.GetAssetPath(definition.WorldSprite) : null;
                yield return (definition, worldPath, ResolveSibling(worldPath));
            }
        }

        private static string ResolveSibling(string worldPath)
        {
            if (string.IsNullOrEmpty(worldPath) || !worldPath.EndsWith(".png"))
            {
                return null;
            }

            string stem = worldPath.EndsWith(BaseSuffix)
                ? worldPath.Substring(0, worldPath.Length - BaseSuffix.Length)
                : worldPath.Substring(0, worldPath.Length - ".png".Length);
            string candidate = stem + InteractableSuffix;
            return File.Exists(candidate) ? candidate : null;
        }
    }
}

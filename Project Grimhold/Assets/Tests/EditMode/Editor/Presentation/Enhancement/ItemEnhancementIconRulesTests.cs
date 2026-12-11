#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the effect shader samples the item icon by texel through the sprite's own UVs, so an
    /// icon must be a whole, unpacked texture. The rule is pinned here and, over the real catalog, so a violating asset fails in CI
    /// instead of silently sampling wrong texels in game.
    /// </summary>
    public sealed class ItemEnhancementIconRulesTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private readonly List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object created in _created) Object.DestroyImmediate(created);
            _created.Clear();
        }

        private Sprite Sprite(int textureSize, Rect rect)
        {
            var texture = new Texture2D(textureSize, textureSize);
            _created.Add(texture);
            Sprite sprite = UnityEngine.Sprite.Create(texture, rect, new Vector2(0.5f, 0.5f));
            _created.Add(sprite);
            return sprite;
        }

        [Test]
        public void ASpriteCoveringItsWholeTexture_IsUsable()
        {
            Assert.That(ItemEnhancementFxRules.IsWholeUnpackedSprite(Sprite(16, new Rect(0, 0, 16, 16)), out string problem), Is.True);
            Assert.That(problem, Is.Null);
        }

        [TestCase(0f, 0f, 8f, 16f, TestName = "narrower than the texture")]
        [TestCase(0f, 0f, 16f, 8f, TestName = "shorter than the texture")]
        [TestCase(4f, 4f, 4f, 4f, TestName = "a cell cut out of the middle")]
        [TestCase(8f, 0f, 8f, 16f, TestName = "the right half")]
        public void ASpriteCutOutOfItsTexture_IsRefused_AndSaysWhy(float x, float y, float width, float height)
        {
            Sprite sprite = Sprite(16, new Rect(x, y, width, height));

            Assert.That(ItemEnhancementFxRules.IsWholeUnpackedSprite(sprite, out string problem), Is.False);
            Assert.That(problem, Does.Contain("16x16").And.Contain("sub-rectangle"));
        }

        [Test]
        public void NoSprite_IsRefused()
        {
            Assert.That(ItemEnhancementFxRules.IsWholeUnpackedSprite(null, out string problem), Is.False);
            Assert.That(problem, Is.Not.Empty);
        }

        // Content test: declared characterization of the shipped assets (no equipment icon is cut out or packed today); it fails the
        // build the day one is, so the cell would otherwise lose its effects only in game.
        [Test]
        public void EveryEquipmentIconOfTheLootCatalog_IsAWholeUnpackedTexture()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(catalog, Is.Not.Null);
            var violations = new List<string>();
            int equipment = 0;
            for (int index = 0; index < catalog.DefinitionCount; index++)
            {
                if (!catalog.TryGetByIndex(index, out LootDefinition definition) || !EquipmentInstance.IsEquipment(definition)) continue;
                equipment++;
                Sprite icon = definition.Icon;
                if (icon != null && !ItemEnhancementFxRules.IsWholeUnpackedSprite(icon, out string problem))
                    violations.Add($"{definition.Id}: icon '{icon.name}' ({AssetDatabase.GetAssetPath(icon)}) is {problem}");
            }

            Assert.That(equipment, Is.GreaterThan(0), "the catalog lists equipment");
            Assert.That(violations, Is.Empty, string.Join("\n", violations));
        }
    }
}
#endif

#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the one badge style asset (frame corner sprites, tier configuration, neutral tint,
    /// shared glow material), the sprites' import settings and the UI effect shader.
    /// </summary>
    public sealed class ItemEnhancementBadgeStyleTests
    {
        public const string StylePath = "Assets/Data/Presentation/ItemEnhancementBadgeStyle.asset";
        private const string SpriteFolder = "Assets/Art/UI/Enhancement/";
        private const string CharcoalSheet = "Assets/Art/UI/Charcoal/grimhold-ui-charcoal.png";
        private const string ShaderPath = "Assets/Art/Shaders/EquipmentEnhancementUI.shader";
        private const string MaterialPath = "Assets/Art/Shaders/EquipmentEnhancementUI.mat";

        private static readonly string[] SpriteNames = { "frame_corner_t1", "frame_corner_t2", "frame_corner_t3" };

        private static ItemEnhancementBadgeStyle Style() => AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeStyle>(StylePath);

        [Test]
        public void TheStyleAsset_Exists()
        {
            Assert.That(Style(), Is.Not.Null, StylePath);
        }

        [TestCaseSource(nameof(SpriteNames))]
        public void EverySprite_IsImportedCrisp_AtTheCharcoalSheetScale(string name)
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(SpriteFolder + name + ".png");
            var sheet = (TextureImporter)AssetImporter.GetAtPath(CharcoalSheet);

            Assert.That(importer, Is.Not.Null, name);
            Assert.That(importer.textureType, Is.EqualTo(TextureImporterType.Sprite), name);
            Assert.That(importer.spriteImportMode, Is.EqualTo(SpriteImportMode.Single), name);
            Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Point), name);
            Assert.That(importer.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed), name);
            Assert.That(importer.mipmapEnabled, Is.False, name);
            Assert.That(importer.alphaIsTransparency, Is.True, name);
            Assert.That(importer.spritePixelsPerUnit, Is.EqualTo(sheet.spritePixelsPerUnit), name);
            Assert.That(AssetDatabase.LoadAssetAtPath<Sprite>(SpriteFolder + name + ".png"), Is.Not.Null, name);
        }

        [TestCase("frame_corner_t1", 3, 3)]
        [TestCase("frame_corner_t2", 6, 6)]
        [TestCase("frame_corner_t3", 8, 8)]
        public void TheCornerSprites_KeepTheirNativePixelSizes(string name, int width, int height)
        {
            Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(SpriteFolder + name + ".png");

            Assert.That(sprite.rect.size, Is.EqualTo(new Vector2(width, height)));
        }

        [Test]
        public void TheSpriteFolder_HoldsOnlyTheFrameCorners_NoSocketsElementsSealsOrChips()
        {
            string[] files = Directory.GetFiles(SpriteFolder, "*.png").Select(Path.GetFileNameWithoutExtension).OrderBy(name => name).ToArray();

            Assert.That(files, Is.EqualTo(SpriteNames));
        }

        [Test]
        public void TheStyle_ReferencesTheFrameCorners_ByTier()
        {
            ItemEnhancementBadgeStyle style = Style();

            for (int tier = 1; tier <= 3; tier++)
                Assert.That(style.GetFrameCornerSprite(tier).name, Is.EqualTo("frame_corner_t" + tier));
            Assert.That(style.GetFrameCornerSprite(0), Is.Null);
            Assert.That(style.GetFrameCornerSprite(4), Is.Null);
        }

        [Test]
        public void TheStyle_HoldsTheTierConfiguration_TheNeutralTint_AndTheSharedGlowMaterial()
        {
            ItemEnhancementBadgeStyle style = Style();

            Assert.That(style.TierCount, Is.EqualTo(3));
            Assert.That(style.NeutralFrameTint.a, Is.GreaterThan(0f));
            Assert.That(style.GlowMaterial, Is.Not.Null);
            Assert.That(style.GlowMaterial, Is.EqualTo(AssetDatabase.LoadAssetAtPath<Material>(MaterialPath)), "the style references the material asset");
        }

        [Test]
        public void TheEffectShader_CompilesWithoutErrorsOrWarnings_AndRunsOnThisPlatform()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);

            Assert.That(shader, Is.Not.Null, ShaderPath);
            Assert.That(shader.name, Is.EqualTo("Grimhold/Presentation/EquipmentEnhancementUI"));
            ShaderMessage[] problems = ShaderUtil.GetShaderMessages(shader).ToArray();
            Assert.That(problems, Is.Empty, string.Join("\n", problems.Select(message => message.severity + " " + message.message + " (line " + message.line + ")")));
            Assert.That(shader.isSupported, Is.True);
        }

        [Test]
        public void TheEffectMaterial_UsesThatShader()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);

            Assert.That(material, Is.Not.Null, MaterialPath);
            Assert.That(material.shader, Is.EqualTo(AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath)));
        }

        [Test]
        public void TheShader_KeepsTheUiConventions_AndNoLongerCarriesTheCaptureClockHack()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);

            foreach (string property in new[] { "_MainTex", "_Color", "_StencilComp", "_Stencil", "_StencilOp", "_StencilWriteMask", "_StencilReadMask", "_ColorMask" })
                Assert.That(material.HasProperty(property), Is.True, property);
            string source = File.ReadAllText(ShaderPath);
            Assert.That(source, Does.Contain("UNITY_UI_CLIP_RECT"));
            Assert.That(source, Does.Contain("UNITY_UI_ALPHACLIP"));
            Assert.That(source, Does.Contain("_ClipRect"));
            Assert.That(source, Does.Contain("IN.color"));
            Assert.That(source, Does.Not.Contain("_DebugTime"));
            Assert.That(source, Does.Not.Contain("tex2D(_MainTex"), "tex2Dlod only: a gradient instruction in a loop is a compiler warning");
        }
    }
}
#endif

using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine.U2D;

namespace Tests.EditMode.Art
{
    /// <summary>TASK-411: every production sprite is in its domain atlas or is loose for a declared reason.</summary>
    public sealed class SpriteAtlasPipelineTests
    {
        [Test]
        public void Audit_FindsNoDifference() =>
            Assert.That(SpriteAtlasPipeline.Audit(), Is.Empty);

        [Test]
        public void EveryAtlas_PacksAllItsSprites()
        {
            string[] paths = AssetDatabase.FindAssets("t:SpriteAtlas", new[] { SpriteAtlasPipeline.AtlasFolder })
                .Select(AssetDatabase.GUIDToAssetPath).ToArray();
            SpriteAtlas[] atlases = paths.Select(AssetDatabase.LoadAssetAtPath<SpriteAtlas>).ToArray();
            SpriteAtlasUtility.PackAtlases(atlases, EditorUserBuildSettings.activeBuildTarget);
            Assert.That(atlases, Is.Not.Empty);
            Assert.That(paths.ToDictionary(System.IO.Path.GetFileNameWithoutExtension,
                    path => AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path).spriteCount),
                Is.EquivalentTo(SpriteAtlasPipeline.CountExpectedSprites()));
        }

        [TestCase("Assets/Art/Character/Sets/Sets/FireMage/Walk/A.png", true, "Character_Set_FireMage")]
        [TestCase("Assets/Art/Character/DefaultOutfit/A.png", false, "Character_Base_NoNormals")]
        [TestCase("Assets/Art/Slime/RedSlime/A.png", true, "Enemies")]
        [TestCase("Assets/Art/UI/Equipment/A.png", false, null)]
        [TestCase("Assets/Art/Weapons/LongBow.png", true, null)]
        [TestCase("Assets/Art/Weapons/Shield/A.png", true, "Character_Base")]
        public void ResolveAtlas_UsesTheDomain_AndSeparatesNormals(string path, bool hasNormalMap, string expected) =>
            Assert.That(SpriteAtlasPipeline.ResolveAtlas(path, hasNormalMap), Is.EqualTo(expected));

        [Test]
        public void ResolveAtlas_ANewFolder_NeedsADecision() =>
            Assert.Throws<InvalidOperationException>(() => SpriteAtlasPipeline.ResolveAtlas("Assets/Art/NewDomain/A.png", true));
    }
}

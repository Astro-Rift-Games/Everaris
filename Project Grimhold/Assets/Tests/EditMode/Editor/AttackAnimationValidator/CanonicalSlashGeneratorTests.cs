#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.AttackAnimationValidator
{
    public sealed class CanonicalSlashGeneratorTests
    {
        // Regeneration rewrites the canonical clips, their Main and Off Hand sets and the slash VFX, so it runs on
        // sandbox copies of each weapon: the committed assets, and the audio events authored on them, stay as they are.
        [Test]
        public void CanonicalRegeneration_PreservesGuidsAndSecondRunBytes()
        {
            string root = GeneratedAnimationTestSandbox.Create();
            try
            {
                var weapons = new[] { "ArmingSword", "MagicSword" }
                    .ToDictionary(name => name, name => GeneratedAnimationTestSandbox.CopyWeapon(name, root));
                void Generate()
                {
                    foreach (var pair in weapons)
                        DirectionalAnimationGenerator.GenerateAssets(pair.Key, pair.Value, outputRoot: root);
                }
                Generate();
                var paths = weapons.SelectMany(pair => SandboxArtifacts(pair.Key, pair.Value, root)).ToArray();
                Assert.That(paths, Has.Length.EqualTo(2 * (6 + 6 + 2 + 1)), "Six Main Hand and six Off Hand clips, both sets and the VFX per weapon.");
                Assert.That(paths, Is.All.StartWith(root + "/"));
                var bytes = paths.Select(System.IO.File.ReadAllBytes).ToArray();
                var guids = paths.Select(AssetDatabase.AssetPathToGUID).ToArray();
                Generate();
                for (int i = 0; i < paths.Length; i++)
                {
                    Assert.That(AssetDatabase.AssetPathToGUID(paths[i]), Is.EqualTo(guids[i]), paths[i]);
                    Assert.That(System.IO.File.ReadAllBytes(paths[i]), Is.EqualTo(bytes[i]), paths[i]);
                }
            }
            finally { GeneratedAnimationTestSandbox.Delete(root); }
        }

        private static string[] SandboxArtifacts(string name, WeaponDefinition weapon, string root)
        {
            var presentation = weapon.Presentation;
            Assert.That(presentation.OffHandAttackAnimationSet, Is.Not.Null, name);
            return Enumerable.Range(0, 6).Select(direction => presentation.GetAttackClip(direction))
                .Concat(Enumerable.Range(0, 6).Select(direction => presentation.GetOffHandAttackClip(direction)))
                .Cast<Object>()
                .Concat(new Object[] { presentation.AttackAnimationSet, presentation.OffHandAttackAnimationSet, presentation.AttackVfx })
                .Select(AssetDatabase.GetAssetPath).ToArray();
        }

        [TestCase("ArmingSword", .6f, .265f, .15f, .45f, .6f)]
        [TestCase("MagicSword", .85f, .48f, .3f, .55f, .8f)]
        public void TimingMetadata_PreservesSourcePhasesAndGameplayRelease(string name, float duration,
            float release, float start, float end, float recovery)
        {
            var cell = AttackPreviewCatalog.Enumerate().First(c => c.OffHand == null && c.MainHand.name == name);
            var weapon = cell.MainHand.WeaponDefinition;
            Assert.That(weapon.AttackReleaseSeconds, Is.EqualTo(release).Within(.00001f));
            foreach (var set in new[] { weapon.Presentation.AttackAnimationSet, weapon.Presentation.OffHandAttackAnimationSet })
            {
                Assert.That(set.SlashStrokeWindow, Is.EqualTo(new Vector2(start,end)));
                Assert.That(set.SlashRecoveryEndSeconds, Is.EqualTo(recovery).Within(.00001f));
                for (int d = 0; d < 6; d++) Assert.That(set.GetAttackClip(d).length, Is.EqualTo(duration).Within(.00001f));
            }
        }

        [Test]
        public void MagicSword_RecoveryReachesNeutralAtAuthoredPointEightNotClipEnd()
        {
            foreach (var c in AttackPreviewCatalog.Enumerate().Where(c =>
                (c.Action == AttackPreviewAction.MainAttack || c.Action == AttackPreviewAction.OffAttack) &&
                (c.MainHand == null || c.OffHand == null) && (c.MainHand ?? c.OffHand).name == "MagicSword"))
            {
                using var rig = new AttackPreviewRig();
                var visual = rig.VisualRoot;
                string direction = new[] { "N", "NE", "NW", "S", "SE", "SW" }[c.FacingIndex];
                foreach (string path in new[] { $"Idle/Idle_{direction}",
                    $"Idle/RightHand/RightHand_Idle_{direction}", $"Idle/LeftHand/LeftHand_Idle_{direction}" })
                    AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Player/" + path + ".anim").SampleAnimation(visual.gameObject, 0);
                var grip = c.Action == AttackPreviewAction.MainAttack ? rig.MainHandGrip : rig.OffHandGrip;
                Vector3 neutral = visual.InverseTransformPoint(grip.position);
                rig.Configure(c);
                rig.Evaluate(.8f);
                Assert.That(Vector3.Distance(visual.InverseTransformPoint(grip.position), neutral), Is.LessThan(.0005f), c.DisplayName);
            }
        }

        [TestCase("ArmingSword", .15f, .45f)]
        [TestCase("MagicSword", .30f, .55f)]
        public void GeneratedGeometry_IsBodyRelativeRadialAndMirrored(string name, float start, float end)
        {
            var cells = AttackPreviewCatalog.Enumerate().Where(c => c.Action == AttackPreviewAction.MainAttack &&
                c.OffHand == null && c.MainHand.name == name);
            foreach (var c in cells)
            {
                using var main = new AttackPreviewRig();
                using var off = new AttackPreviewRig();
                main.Configure(c);
                off.Configure(new AttackPreviewCombination(null, c.MainHand, AttackPreviewAction.OffAttack, c.FacingIndex));
                Vector2 f = new[] { Vector2.up, new Vector2(1,1).normalized, new Vector2(-1,1).normalized,
                    Vector2.down, new Vector2(1,-1).normalized, new Vector2(-1,-1).normalized }[c.FacingIndex];
                Vector2 r = new Vector2(f.y, -f.x);
                for (int i = 0; i <= 12; i++)
                {
                    float t = Mathf.Lerp(start, end, i / 12f);
                    main.Evaluate(t); off.Evaluate(t);
                    Vector2 m = main.VisualRoot.InverseTransformPoint(main.MainHandGrip.position);
                    Vector2 o = off.VisualRoot.InverseTransformPoint(off.OffHandGrip.position);
                    Assert.That(Vector2.Distance(o, 2 * Vector2.Dot(m, f) * f - m), Is.LessThan(.003f), $"{name}/{c.FacingIndex}/{t}");
                    float angle = Mathf.Atan2(Vector2.Dot(m,r), Vector2.Dot(m,f)) * Mathf.Rad2Deg;
                    if (i == 0) Assert.That(angle, Is.EqualTo(135).Within(1));
                    if (i == 12) Assert.That(angle, Is.EqualTo(-45).Within(1));
                }
            }
        }
    }
}
#endif

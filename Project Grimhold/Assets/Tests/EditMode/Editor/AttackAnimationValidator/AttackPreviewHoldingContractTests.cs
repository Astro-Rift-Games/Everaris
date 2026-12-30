#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.AttackAnimationValidator
{
    public sealed class AttackPreviewHoldingContractTests
    {
        [Test]
        public void WeaponDrivenPreview_AllowsRuntimeReparentingAndUsesLeftHolder()
        {
            using var rig = new AttackPreviewRig();
            foreach (var cell in AttackPreviewCatalog.Enumerate().Where(c => c.OffHand == null &&
                c.Action == AttackPreviewAction.MainAttack && c.MainHand.WeaponDefinition.Presentation.Rig == WeaponRig.WeaponDriven))
            {
                rig.Configure(cell);
                Assert.That(PrefabUtility.IsPartOfPrefabInstance(rig.Root), Is.False,
                    "Preview objects must permit the same hierarchy changes as runtime clones.");
                rig.Evaluate(rig.Duration * 0.5f);
                Assert.That(rig.WeaponRenderers[0].transform.IsChildOf(rig.VisualRoot.Find("WeaponPose")), Is.True, cell.DisplayName);
                using var checks = new AttackPreviewChecks();
                var expected = checks.WeaponGripWorldPoint(rig.WeaponRenderers[0], cell.MainHand.WeaponDefinition.Presentation.GripPoint);
                Assert.That(Vector3.Distance(expected, checks.DrawnHandWorldPoint(rig.HandRenderers[1])) *
                    rig.HandRenderers[1].sprite.pixelsPerUnit, Is.LessThan(1.5f), cell.DisplayName);
            }
        }

        [Test]
        public void RuntimeStyleEquipmentChange_ReparentsAnOrdinaryCloneWithoutReinitializingPresenter()
        {
            using var rig = new AttackPreviewRig();
            var sword = AttackPreviewCatalog.Enumerate().First(c => c.MainHand != null && c.MainHand.name == "ArmingSword" &&
                c.OffHand == null && c.Action == AttackPreviewAction.MainAttack && c.FacingIndex == 0);
            var bow = AttackPreviewCatalog.Enumerate().First(c => c.MainHand != null && c.MainHand.name == "LongBow" &&
                c.OffHand == null && c.Action == AttackPreviewAction.MainAttack && c.FacingIndex == 0);
            rig.Configure(sword);
            rig.Evaluate(rig.Duration + .2f);
            var state = (PreviewPlayerPresentationState)typeof(AttackPreviewRig).GetField("_state",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(rig);
            var presenter = rig.Root.GetComponentInChildren<PlayerWeaponPresenter>(true);
            state.Configure(bow);
            presenter.BeginFrame();
            presenter.PresentFrame();
            Assert.That(rig.WeaponRenderers[0].transform.IsChildOf(rig.VisualRoot.Find("WeaponPose")), Is.True);
            state.Configure(sword);
            presenter.BeginFrame();
            presenter.PresentFrame();
            Assert.That(rig.WeaponRenderers[0].transform.IsChildOf(rig.MainHandGrip), Is.True);
        }

        [Test]
        public void SecondaryGrip_RemainsOnDrawnLeftHandAfterAttackInEveryFacing()
        {
            using var rig = new AttackPreviewRig();
            using var checks = new AttackPreviewChecks();
            foreach (var cell in AttackPreviewCatalog.Enumerate().Where(c => c.OffHand == null &&
                c.Action == AttackPreviewAction.MainAttack && c.MainHand.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded &&
                c.MainHand.WeaponDefinition.Presentation.SecondHand == SecondHandPresentation.HoldsSecondaryGrip))
            {
                rig.Configure(cell);
                foreach (float seconds in new[] { rig.Duration * .5f, rig.Duration, rig.Duration + .2f })
                {
                    rig.Evaluate(seconds);
                    Vector3 expected = checks.WeaponGripWorldPoint(rig.WeaponRenderers[0], cell.MainHand.WeaponDefinition.Presentation.SecondaryGripPoint);
                    float pixels = rig.HandRenderers[1].transform.InverseTransformVector(expected -
                        checks.DrawnHandWorldPoint(rig.HandRenderers[1])).magnitude * rig.HandRenderers[1].sprite.pixelsPerUnit;
                    Assert.That(pixels, Is.LessThan(1.5f), cell.DisplayName + " at " + seconds);
                }
            }
        }

        // Walk and Sprint carry the main hand, and the weapon with it, across the body every cycle. The second hand
        // holds the same handle, so it is drawn on the weapon's side of the body: just over a front weapon (25, under
        // the front main hand 30) or just over a back weapon (-5, under the back main hand -2).
        [TestCase("Walk")]
        [TestCase("Sprint")]
        public void SecondaryGrip_LocomotionUsesEachFramesAuthoredHandAnchorWithoutDrift(string motion)
        {
            using var rig = new AttackPreviewRig();
            using var checks = new AttackPreviewChecks();
            foreach (var cell in AttackPreviewCatalog.Enumerate().Where(c => c.OffHand == null &&
                c.Action == AttackPreviewAction.MainAttack && c.MainHand.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded &&
                c.MainHand.WeaponDefinition.Presentation.SecondHand == SecondHandPresentation.HoldsSecondaryGrip))
            {
                rig.Configure(cell);
                rig.Evaluate(rig.Duration + .2f);
                var presenter = rig.Root.GetComponentInChildren<PlayerWeaponPresenter>(true);
                string direction = new[] { "N", "NE", "NW", "S", "SE", "SW" }[cell.FacingIndex];
                foreach (float time in new[] { 0f, .1f, .2f, .3f, .4f, .5f })
                {
                    presenter.BeginFrame();
                    foreach (string path in new[] { $"{motion}/{motion}_", $"{motion}/RightHand/RightHand_{motion}_", $"{motion}/LeftHand/LeftHand_{motion}_" })
                        AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Player/" + path + direction + ".anim")
                            .SampleAnimation(rig.VisualRoot.gameObject, time);
                    presenter.PresentFrame();
                    string context = $"{cell.DisplayName} {motion} {time}";
                    Vector3 target = checks.WeaponGripWorldPoint(rig.WeaponRenderers[0], cell.MainHand.WeaponDefinition.Presentation.SecondaryGripPoint);
                    Assert.That(Vector3.Distance(target, checks.DrawnHandWorldPoint(rig.HandRenderers[1])) *
                        rig.HandRenderers[1].sprite.pixelsPerUnit, Is.LessThan(1.5f), context);
                    bool weaponInFront = rig.WeaponRenderers[0].sortingOrder > PlayerWeaponPresentationMath.BodySortingOrder;
                    Assert.That(rig.HandRenderers[1].sortingOrder, Is.EqualTo(weaponInFront ? 25 : -5),
                        context + ": the second hand stays on its weapon's side of the body");
                }
            }
        }

        // Outside attacks a held item never draws over the head: in front of the body the head sits over the
        // weapon, shield or off-hand item and over the support hand, and under the front main hand.
        [TestCase("Idle")]
        [TestCase("Walk")]
        [TestCase("Sprint")]
        public void HeldItems_NeverDrawOverTheHeadOutsideAttacks(string motion)
        {
            using var rig = new AttackPreviewRig();
            var cells = AttackPreviewCatalog.Enumerate().Where(c => c.Action == AttackPreviewAction.MainAttack &&
                (c.OffHand == null || c.OffHand.Category == LootCategory.Shield || c.MainHand.name == "ArmingSword"));
            foreach (var cell in cells)
            {
                rig.Configure(cell);
                rig.Evaluate(rig.Duration + .2f);
                var presenter = rig.Root.GetComponentInChildren<PlayerWeaponPresenter>(true);
                var head = rig.VisualRoot.Find("Head").GetComponent<SpriteRenderer>();
                string direction = new[] { "N", "NE", "NW", "S", "SE", "SW" }[cell.FacingIndex];
                var clips = new[] { $"{motion}/{motion}_", $"{motion}/RightHand/RightHand_{motion}_", $"{motion}/LeftHand/LeftHand_{motion}_" }
                    .Select(path => AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Player/" + path + direction + ".anim"))
                    .Where(clip => clip != null).ToArray();
                foreach (float time in new[] { 0f, .1f, .2f, .3f, .4f, .5f })
                {
                    presenter.BeginFrame();
                    foreach (var clip in clips) clip.SampleAnimation(rig.VisualRoot.gameObject, time);
                    presenter.PresentFrame();
                    string context = $"{cell.DisplayName} {motion} {time}";
                    bool anyFront = false;
                    foreach (var item in rig.WeaponRenderers.Where(r => r.enabled && r.sprite != null &&
                        r.sortingOrder > PlayerWeaponPresentationMath.BodySortingOrder))
                    {
                        anyFront = true;
                        Assert.That(head.sortingOrder, Is.GreaterThan(item.sortingOrder), $"{context}: {item.name} over the head");
                    }
                    if (!anyFront) continue;
                    var support = rig.HandRenderers[1];
                    if (support.sortingOrder > PlayerWeaponPresentationMath.BodySortingOrder)
                        Assert.That(head.sortingOrder, Is.GreaterThan(support.sortingOrder + 1), $"{context}: support hand or its glove over the head");
                    var main = rig.HandRenderers[0];
                    if (main.sortingOrder > PlayerWeaponPresentationMath.BodySortingOrder)
                        Assert.That(head.sortingOrder + 1, Is.LessThan(main.sortingOrder), $"{context}: head or helmet over the front main hand");
                }
            }
        }

        // The Rapier's SE thrust is struck by the near Main Hand, drawn in front of the face: through the whole
        // strike that hand stays at chin height, with no opaque texel over the head from the eyes up. The head bobs,
        // so each frame finds its eyes: the SE head draws near-white texels only for the whites of the eyes.
        [Test]
        public void RapierSouthEastThrust_KeepsTheNearHandBelowTheEyes()
        {
            using var rig = new AttackPreviewRig();
            var cell = AttackPreviewCatalog.Enumerate().First(c => c.MainHand != null && c.MainHand.name == "Rapier" &&
                c.OffHand == null && c.Action == AttackPreviewAction.MainAttack && c.FacingIndex == 4);
            rig.Configure(cell, sequential: true);
            var head = rig.VisualRoot.Find("Head").GetComponent<SpriteRenderer>();
            var hand = rig.HandRenderers[0];
            int frames = Mathf.CeilToInt(rig.Duration * 60f);
            for (int frame = 0; frame <= frames; frame++)
            {
                float seconds = frame * rig.Duration / frames;
                rig.Evaluate(seconds);
                int overlap = OpaqueTexelsOf(head, LowestEyeRow(head.sprite)).Count(world => IsOpaqueAt(hand, world));
                Assert.That(overlap, Is.Zero, $"{cell.DisplayName} at {seconds}s: hand texels over the eyes");
            }
        }

        private static System.Collections.Generic.IEnumerable<Vector3> OpaqueTexelsOf(SpriteRenderer renderer, int fromRow)
        {
            Sprite sprite = renderer.sprite;
            Color[] pixels = ReadSprite(sprite);
            int width = Mathf.RoundToInt(sprite.rect.width);
            for (int i = fromRow * width; i < pixels.Length; i++)
            {
                if (pixels[i].a <= 0f) continue;
                var local = new Vector2((i % width + .5f - sprite.pivot.x) / sprite.pixelsPerUnit,
                    (i / width + .5f - sprite.pivot.y) / sprite.pixelsPerUnit);
                yield return renderer.transform.TransformPoint(
                    new Vector3(renderer.flipX ? -local.x : local.x, renderer.flipY ? -local.y : local.y, 0f));
            }
        }

        private static int LowestEyeRow(Sprite head)
        {
            Color[] pixels = ReadSprite(head);
            int width = Mathf.RoundToInt(head.rect.width);
            for (int i = 0; i < pixels.Length; i++)
                if (pixels[i].a > 0f && pixels[i].r > .9f && pixels[i].g > .9f && pixels[i].b > .9f)
                    return i / width;
            Assert.Fail($"{head.name} draws no eye whites.");
            return 0;
        }

        private static bool IsOpaqueAt(SpriteRenderer renderer, Vector3 world)
        {
            if (!renderer.enabled || renderer.sprite == null) return false;
            Sprite sprite = renderer.sprite;
            Vector3 local = renderer.transform.InverseTransformPoint(world);
            int x = Mathf.FloorToInt((renderer.flipX ? -local.x : local.x) * sprite.pixelsPerUnit + sprite.pivot.x);
            int y = Mathf.FloorToInt((renderer.flipY ? -local.y : local.y) * sprite.pixelsPerUnit + sprite.pivot.y);
            int width = Mathf.RoundToInt(sprite.rect.width), height = Mathf.RoundToInt(sprite.rect.height);
            return x >= 0 && x < width && y >= 0 && y < height && ReadSprite(sprite)[y * width + x].a > 0f;
        }

        private static readonly System.Collections.Generic.Dictionary<Sprite, Color[]> SpritePixels =
            new System.Collections.Generic.Dictionary<Sprite, Color[]>();

        // Sprite textures are not importer-readable: copy them through a render texture once per sprite.
        private static Color[] ReadSprite(Sprite sprite)
        {
            if (SpritePixels.TryGetValue(sprite, out var cached)) return cached;
            Texture2D source = UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(sprite, false);
            var previous = RenderTexture.active;
            var temporary = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Linear);
            var readback = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
            try
            {
                Graphics.Blit(source, temporary);
                RenderTexture.active = temporary;
                readback.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                readback.Apply(false, false);
                Rect rect = sprite.rect;
                cached = readback.GetPixels(Mathf.RoundToInt(rect.x), Mathf.RoundToInt(rect.y),
                    Mathf.RoundToInt(rect.width), Mathf.RoundToInt(rect.height));
                SpritePixels.Add(sprite, cached);
                return cached;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(temporary);
                Object.DestroyImmediate(readback);
            }
        }

        [Test]
        public void WeaponDrivenDepth_ExemptsOnlyStringHandAndDetectsDisplacedHolder()
        {
            using var rig = new AttackPreviewRig();
            using var checks = new AttackPreviewChecks();
            var cell = AttackPreviewCatalog.Enumerate().First(c => c.MainHand != null && c.MainHand.name == "LongBow" &&
                c.OffHand == null && c.Action == AttackPreviewAction.MainAttack && c.FacingIndex == 0);
            rig.Configure(cell);
            using var source = new AttackPreviewFrameSource(rig, cell);
            var holder = source.Capture(1, 0, false);
            var strings = source.Capture(0, 0, false);
            Assert.That(holder.CheckHeldItemDepth, Is.True);
            Assert.That(holder.CheckWeaponGrip, Is.True);
            Assert.That(strings.CheckHeldItemDepth, Is.False);
            Assert.That(strings.CheckWeaponGrip, Is.False);
            Assert.That(checks.Evaluate(holder).Any(c => c.Id == AttackPreviewCheckId.DepthOrder), Is.False);
            rig.HandRenderers[1].sortingOrder = 50;
            Assert.That(checks.Evaluate(holder).Any(c => c.Id == AttackPreviewCheckId.DepthOrder), Is.True);
            Assert.That(checks.Evaluate(strings).Any(c => c.Id == AttackPreviewCheckId.DepthOrder), Is.False);
        }

        [Test]
        public void ReleaseOrigin_DetectsDisplacementFromAuthoredPose()
        {
            using var rig = new AttackPreviewRig();
            using var checks = new AttackPreviewChecks();
            var cell = AttackPreviewCatalog.Enumerate().First(c => c.MainHand != null && c.MainHand.name == "Spellbook" &&
                c.OffHand == null && c.Action == AttackPreviewAction.MainAttack && c.FacingIndex == 3);
            rig.Configure(cell);
            rig.Evaluate(.7f);
            using var source = new AttackPreviewFrameSource(rig, cell);
            var frame = source.Capture(0, .7f, false);
            Assert.That(frame.ExpectedVfxWorldOrigin.HasValue, Is.True);
            Assert.That(frame.VfxRenderer.enabled && frame.VfxRenderer.sprite != null, Is.True);
            Assert.That(checks.Evaluate(frame).Any(c => c.Id == AttackPreviewCheckId.VfxOrigin), Is.False);
            frame.VfxRenderer.transform.position += Vector3.right;
            Assert.That(checks.Evaluate(frame).Any(c => c.Id == AttackPreviewCheckId.VfxOrigin), Is.True);
        }

        [Test]
        public void ReleaseAndCastOrigins_AcceptTheirResolvedAuthoredPoses()
        {
            using var rig = new AttackPreviewRig();
            foreach (var cell in AttackPreviewCatalog.Enumerate().Where(c => c.OffHand == null &&
                c.Action == AttackPreviewAction.MainAttack && new[] { "LongBow", "CompoundBow", "LightCrossbow", "Spellbook" }.Contains(c.MainHand.name)))
            {
                var report = new AttackPreviewValidator().Validate(rig, cell);
                Assert.That(report.WorstChecks.Where(c => c.Id == AttackPreviewCheckId.VfxOrigin && c.IsViolation), Is.Empty, cell.DisplayName);
            }
        }
    }
}
#endif

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Animation
{
    // Guards the ART-51 vertical-state clips (ClimbLadder, ClimbRope, Fall, Land): every clip keys the colour sheets frame by frame
    // at 12 fps, keeps its loop flag and length, binds only objects that exist on NetworkPlayer.prefab, and carries no weapon-grip
    // keys and no events. The weapon is hidden during these states (Programming follow-up), so a grip key would be a bug.
    public sealed class VerticalStateClipsTests
    {
        private const string ClipFolder = "Assets/Animations/Player";
        private const string CharacterArtFolder = "Assets/Art/Character";
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const float FramesPerSecond = 12f;
        private const float TimeTolerance = 1e-4f;

        private const string SpriteAttribute = "m_Sprite";
        private const string SortingAttribute = "m_SortingOrder";
        private const string LeftHandPath = "LeftHandPivot/LeftHand";
        private const string RightHandPath = "RightHandPivot/RightHand";

        // Back facings only for Climb (no S, SE or SW source exists); the six facings for Fall and Land.
        private static readonly string[] BackFacings = { "N", "NE", "NW" };
        private static readonly string[] AllFacings = { "N", "NE", "NW", "S", "SE", "SW" };

        // Depth values documented in ArtSource/VerticalStates/README.md (prefab: Legs 0, Body 2, Left hand 4, Head 6, Right hand 30).
        private const int LeftHandOrder = 4;
        private const int RightHandFrontOrder = 30;
        private const int ClimbHandOrder = 4;
        private const int IdleBackHandOrder = -2;

        private static readonly ClipSpec[] Clips =
        {
            new("ClimbLadder", 8, true, BackFacings),
            new("ClimbRope", 8, true, BackFacings),
            new("Fall", 4, true, AllFacings),
            new("Land", 6, false, AllFacings)
        };

        public static IEnumerable<TestCaseData> AllClips()
        {
            foreach (ClipSpec spec in Clips)
            {
                foreach (string facing in spec.Facings)
                {
                    yield return new TestCaseData(spec.Motion, facing).SetName($"{{m}}_{spec.Motion}_{facing}");
                }
            }
        }

        [Test]
        public void Catalog_HasEighteenBodyClipsAndThirtySixHandClips()
        {
            int bodyClips = 0;
            int handClips = 0;
            foreach (ClipSpec spec in Clips)
            {
                foreach (string facing in spec.Facings)
                {
                    Assert.That(Load(BodyClipPath(spec.Motion, facing)), Is.Not.Null, $"{spec.Motion}_{facing}");
                    bodyClips++;
                    foreach (string hand in new[] { "LeftHand", "RightHand" })
                    {
                        Assert.That(Load(HandClipPath(spec.Motion, hand, facing)), Is.Not.Null,
                            $"{hand}_{spec.Motion}_{facing}");
                        handClips++;
                    }
                }
            }

            Assert.That(bodyClips, Is.EqualTo(18));
            Assert.That(handClips, Is.EqualTo(36));
        }

        [TestCaseSource(nameof(AllClips))]
        public void BodyClip_KeysEveryModuleSpriteFrameByFrameAtTwelveFps(string motion, string facing)
        {
            ClipSpec spec = Spec(motion);
            AnimationClip clip = LoadRequired(BodyClipPath(motion, facing));

            Assert.That(clip.name, Is.EqualTo($"{motion}_{facing}"));
            AssertSpriteCurve(clip, "Legs", "Legs", motion, facing, spec.Frames);
            AssertSpriteCurve(clip, "Body", "Body", motion, facing, spec.Frames);
            AssertSpriteCurve(clip, "Head", "Head", motion, facing, spec.Frames);
            AssertSpriteCurve(clip, LeftHandPath, "LeftHand", motion, facing, spec.Frames);
            AssertSpriteCurve(clip, RightHandPath, "RightHand", motion, facing, spec.Frames);
        }

        [TestCaseSource(nameof(AllClips))]
        public void HandClips_KeyOnlyTheirOwnHandSpriteFrameByFrame(string motion, string facing)
        {
            ClipSpec spec = Spec(motion);
            AnimationClip left = LoadRequired(HandClipPath(motion, "LeftHand", facing));
            AnimationClip right = LoadRequired(HandClipPath(motion, "RightHand", facing));

            Assert.That(left.name, Is.EqualTo($"LeftHand_{motion}_{facing}"));
            Assert.That(right.name, Is.EqualTo($"RightHand_{motion}_{facing}"));
            AssertSpriteCurve(left, LeftHandPath, "LeftHand", motion, facing, spec.Frames);
            AssertSpriteCurve(right, RightHandPath, "RightHand", motion, facing, spec.Frames);
            Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(left).Length, Is.EqualTo(1));
            Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(right).Length, Is.EqualTo(1));
        }

        [TestCaseSource(nameof(AllClips))]
        public void Clips_KeepTheirLoopFlagAndLengthAndHaveNoEvents(string motion, string facing)
        {
            ClipSpec spec = Spec(motion);
            foreach (AnimationClip clip in ClipsOf(motion, facing))
            {
                AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);

                Assert.That(clip.frameRate, Is.EqualTo(FramesPerSecond), clip.name);
                Assert.That(settings.loopTime, Is.EqualTo(spec.Loops), $"{clip.name} loop flag");
                Assert.That(settings.startTime, Is.EqualTo(0f), clip.name);
                Assert.That(settings.stopTime, Is.EqualTo(spec.Frames / FramesPerSecond).Within(TimeTolerance),
                    $"{clip.name} length");
                Assert.That(AnimationUtility.GetAnimationEvents(clip), Is.Empty, $"{clip.name} events");
            }
        }

        [TestCaseSource(nameof(AllClips))]
        public void Clips_BindOnlySpritesAndSortingOnObjectsOfThePlayerPrefab(string motion, string facing)
        {
            Transform animatorRoot = LoadAnimatorRoot();
            foreach (AnimationClip clip in ClipsOf(motion, facing))
            {
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                {
                    AssertBindingTarget(animatorRoot, clip, binding);
                    Assert.That(binding.propertyName, Is.EqualTo(SpriteAttribute), clip.name);
                }

                // No grip, weapon-pose or transform keys: the held weapon is hidden in these states.
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
                {
                    AssertBindingTarget(animatorRoot, clip, binding);
                    Assert.That(binding.propertyName, Is.EqualTo(SortingAttribute), $"{clip.name} {binding.path}");
                    Assert.That(binding.path, Does.Not.Contain("Grip"), clip.name);
                    Assert.That(binding.path, Does.Not.Contain("WeaponPose"), clip.name);
                }
            }
        }

        [TestCaseSource(nameof(AllClips))]
        public void HandSorting_FollowsTheDocumentedOrderInEveryFrame(string motion, string facing)
        {
            ClipSpec spec = Spec(motion);
            Transform animatorRoot = LoadAnimatorRoot();
            int head = animatorRoot.Find("Head").GetComponent<SpriteRenderer>().sortingOrder;
            int body = animatorRoot.Find("Body").GetComponent<SpriteRenderer>().sortingOrder;

            AnimationClip bodyClip = LoadRequired(BodyClipPath(motion, facing));
            AnimationClip leftClip = LoadRequired(HandClipPath(motion, "LeftHand", facing));
            AnimationClip rightClip = LoadRequired(HandClipPath(motion, "RightHand", facing));

            for (int frame = 0; frame < spec.Frames; frame++)
            {
                (int expectedLeft, int expectedRight) = ExpectedHandOrders(motion, facing, frame, spec.Frames);
                float time = frame / FramesPerSecond;

                foreach (AnimationClip clip in new[] { bodyClip, leftClip })
                {
                    Assert.That(SortingAt(clip, LeftHandPath, time), Is.EqualTo(expectedLeft),
                        $"{clip.name} left hand frame {frame}");
                }

                foreach (AnimationClip clip in new[] { bodyClip, rightClip })
                {
                    Assert.That(SortingAt(clip, RightHandPath, time), Is.EqualTo(expectedRight),
                        $"{clip.name} right hand frame {frame}");
                }

                if (motion.StartsWith("Climb", StringComparison.Ordinal))
                {
                    // Both hands, and the glove overlay that follows each one slot above, stay between the Body and the Head.
                    foreach (int order in new[] { expectedLeft, expectedRight })
                    {
                        Assert.That(order, Is.GreaterThan(body), $"{motion}_{facing} frame {frame} above Body");
                        Assert.That(EquipmentLayerSortingRule.ResolveEquipmentSortingOrder(order), Is.LessThan(head),
                            $"{motion}_{facing} frame {frame} glove below Head");
                    }
                }
            }
        }

        // Climb: both hands under the Head (source layer order Legs, Body, LeftHand, RightHand, Head).
        // Fall and Land: Left hand under the Head, Right hand over it (Legs, Body, LeftHand, Head, RightHand); the last Land frame of
        // the back facings is the shipped Idle stance, whose hands sit behind the Body, so it takes Idle's order for a seamless hand-off.
        private static (int Left, int Right) ExpectedHandOrders(string motion, string facing, int frame, int frames)
        {
            if (motion.StartsWith("Climb", StringComparison.Ordinal))
            {
                return (ClimbHandOrder, ClimbHandOrder);
            }

            bool lastLandFrameOfBackFacing = motion == "Land" && frame == frames - 1 && Array.IndexOf(BackFacings, facing) >= 0;
            return lastLandFrameOfBackFacing
                ? (IdleBackHandOrder, IdleBackHandOrder)
                : (LeftHandOrder, RightHandFrontOrder);
        }

        private static void AssertSpriteCurve(
            AnimationClip clip,
            string path,
            string module,
            string motion,
            string facing,
            int frames)
        {
            EditorCurveBinding binding = EditorCurveBinding.PPtrCurve(path, typeof(SpriteRenderer), SpriteAttribute);
            ObjectReferenceKeyframe[] keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);

            Assert.That(keys, Is.Not.Null.And.Length.EqualTo(frames), $"{clip.name} {path} key count");
            string stem = $"Player-{module}-{motion}-{facing}-Sheet";
            string sheetPath = $"{CharacterArtFolder}/{module}/{motion}/{stem}.png";
            for (int frame = 0; frame < frames; frame++)
            {
                Assert.That(keys[frame].time, Is.EqualTo(frame / FramesPerSecond).Within(TimeTolerance),
                    $"{clip.name} {path} frame {frame} time");
                var sprite = keys[frame].value as Sprite;
                Assert.That(sprite, Is.Not.Null, $"{clip.name} {path} frame {frame} resolves to a Sprite");
                Assert.That(sprite.name, Is.EqualTo($"{stem}_{frame}"), $"{clip.name} {path} frame {frame}");
                Assert.That(AssetDatabase.GetAssetPath(sprite), Is.EqualTo(sheetPath), $"{clip.name} {path} frame {frame} sheet");
            }
        }

        private static void AssertBindingTarget(Transform animatorRoot, AnimationClip clip, EditorCurveBinding binding)
        {
            Transform target = animatorRoot.Find(binding.path);
            Assert.That(target, Is.Not.Null, $"{clip.name}: '{binding.path}' does not exist on {PlayerPrefabPath}");
            Assert.That(target.GetComponent<SpriteRenderer>(), Is.Not.Null,
                $"{clip.name}: '{binding.path}' has no SpriteRenderer");
            Assert.That(binding.type, Is.EqualTo(typeof(SpriteRenderer)), $"{clip.name} {binding.path}");
        }

        private static float SortingAt(AnimationClip clip, string path, float time)
        {
            AnimationCurve curve = AnimationUtility.GetEditorCurve(
                clip, EditorCurveBinding.FloatCurve(path, typeof(SpriteRenderer), SortingAttribute));
            Assert.That(curve, Is.Not.Null, $"{clip.name} has no {SortingAttribute} curve on {path}");
            return curve.Evaluate(time);
        }

        private static Transform LoadAnimatorRoot()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null, PlayerPrefabPath);
            var animator = prefab.GetComponentInChildren<Animator>(true);
            Assert.That(animator, Is.Not.Null, "NetworkPlayer.prefab has no Animator");
            return animator.transform;
        }

        private static IEnumerable<AnimationClip> ClipsOf(string motion, string facing)
        {
            yield return LoadRequired(BodyClipPath(motion, facing));
            yield return LoadRequired(HandClipPath(motion, "LeftHand", facing));
            yield return LoadRequired(HandClipPath(motion, "RightHand", facing));
        }

        private static AnimationClip LoadRequired(string path)
        {
            AnimationClip clip = Load(path);
            Assert.That(clip, Is.Not.Null, $"Missing clip {path}");
            return clip;
        }

        private static AnimationClip Load(string path) => AssetDatabase.LoadAssetAtPath<AnimationClip>(path);

        private static string BodyClipPath(string motion, string facing) =>
            $"{ClipFolder}/{motion}/{motion}_{facing}.anim";

        private static string HandClipPath(string motion, string hand, string facing) =>
            $"{ClipFolder}/{motion}/{hand}/{hand}_{motion}_{facing}.anim";

        private static ClipSpec Spec(string motion) => Clips.Single(spec => spec.Motion == motion);

        private readonly struct ClipSpec
        {
            public ClipSpec(string motion, int frames, bool loops, string[] facings)
            {
                Motion = motion;
                Frames = frames;
                Loops = loops;
                Facings = facings;
            }

            public string Motion { get; }
            public int Frames { get; }
            public bool Loops { get; }
            public string[] Facings { get; }
        }
    }
}

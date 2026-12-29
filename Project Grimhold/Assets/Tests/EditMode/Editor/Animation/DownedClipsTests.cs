using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Tests.EditMode.Animation
{
    // Guards the Downed assets: frame times and loop flags of the approved art, hand depth, normal maps and the controller states.
    public sealed class DownedClipsTests
    {
        private const string ClipFolder = "Assets/Animations/Player";
        private const string ArtFolder = "Assets/Art/Character";
        private const string LeftHandPath = "LeftHandPivot/LeftHand";
        private const string RightHandPath = "RightHandPivot/RightHand";

        private static readonly string[] Facings = { "N", "NE", "NW", "S", "SE", "SW" };
        private static readonly string[] Modules = { "Legs", "Body", "LeftHand", "Head", "RightHand" };

        private static readonly (string Name, string State, int Frames, float FrameSeconds, bool Loops, int StanceFrame)[] Motions =
        {
            ("Downed_Enter", "Downed-Enter", 8, 0.1f, false, 0),
            ("Downed_Idle", "Downed-Idle", 6, 0.2f, true, -1),
            ("Downed_Move", "Downed-Move", 8, 0.15f, true, -1),
            ("Downed_Recover", "Downed-Recover", 5, 0.1f, false, 4)
        };

        public static IEnumerable<TestCaseData> EveryClip() =>
            from motion in Motions
            from facing in Facings
            select new TestCaseData(motion.Name, facing).SetName($"{{m}}_{motion.Name}_{facing}");

        [TestCaseSource(nameof(EveryClip))]
        public void Clips_KeyTheApprovedFramesTimesAndLoop(string motionName, string facing)
        {
            var motion = Motions.Single(candidate => candidate.Name == motionName);
            foreach (string hand in new[] { "", "LeftHand", "RightHand" })
            {
                AnimationClip clip = Clip(motionName, hand, facing);
                AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
                Assert.That(clip.length, Is.EqualTo(motion.Frames * motion.FrameSeconds).Within(1e-4f), clip.name);
                Assert.That(settings.loopTime, Is.EqualTo(motion.Loops), clip.name);
                Assert.That(AnimationUtility.GetAnimationEvents(clip), Is.Empty, clip.name);

                string[] modules = hand.Length == 0 ? Modules : new[] { hand };
                Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(clip), Has.Length.EqualTo(modules.Length), clip.name);
                foreach (string module in modules)
                {
                    ObjectReferenceKeyframe[] keys = AnimationUtility.GetObjectReferenceCurve(
                        clip, EditorCurveBinding.PPtrCurve(PathOf(module), typeof(SpriteRenderer), "m_Sprite"));
                    Assert.That(keys, Has.Length.EqualTo(motion.Frames), $"{clip.name} {module}");
                    for (int frame = 0; frame < motion.Frames; frame++)
                    {
                        Assert.That(keys[frame].time, Is.EqualTo(frame * motion.FrameSeconds).Within(1e-4f));
                        Assert.That(keys[frame].value.name, Is.EqualTo($"Player-{module}-{motionName}-{facing}-Sheet_{frame}"));
                    }
                }

                // Nothing but hand depth: no grip or transform keys.
                Assert.That(AnimationUtility.GetCurveBindings(clip).All(binding => binding.propertyName == "m_SortingOrder"),
                    Is.True, clip.name);
            }
        }

        [TestCaseSource(nameof(EveryClip))]
        public void HandDepth_IsTheArtOrderAndMatchesIdleOnTheStanceFrame(string motionName, string facing)
        {
            var motion = Motions.Single(candidate => candidate.Name == motionName);
            foreach ((string path, string hand, int artOrder) in new[] { (LeftHandPath, "LeftHand", 4), (RightHandPath, "RightHand", 30) })
            {
                int idleOrder = Mathf.RoundToInt((Sorting(Clip("Idle", hand, facing), path) ??
                    Sorting(Clip("Idle", "", facing), path))?.Evaluate(0f) ?? artOrder);
                foreach (AnimationClip clip in new[] { Clip(motionName, "", facing), Clip(motionName, hand, facing) })
                {
                    AnimationCurve curve = Sorting(clip, path);
                    Assert.That(curve, Is.Not.Null, $"{clip.name} {hand}");
                    for (int frame = 0; frame < motion.Frames; frame++)
                    {
                        Assert.That(curve.Evaluate((frame + 0.5f) * motion.FrameSeconds),
                            Is.EqualTo(frame == motion.StanceFrame ? idleOrder : artOrder), $"{clip.name} {hand} frame {frame}");
                    }
                }
            }
        }

        [Test]
        public void EverySheet_OfTheBaseAndTheSetsLinksItsOwnNormalMap()
        {
            string[] sheets = AssetDatabase.FindAssets("Downed t:Texture2D", new[] { ArtFolder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.EndsWith("-Sheet.png") && !path.Contains("/DefaultOutfit/")).ToArray();

            Assert.That(sheets, Has.Length.EqualTo(840), "Base and six Sets, five modules, four motions, six facings");
            foreach (string path in sheets)
            {
                string normalPath = path.Replace("-Sheet.png", "-Sheet_NormalMap.png");
                SecondarySpriteTexture[] secondary = ((TextureImporter)AssetImporter.GetAtPath(path)).secondarySpriteTextures;
                Assert.That(secondary, Has.Length.EqualTo(1), path);
                Assert.That(secondary[0].name, Is.EqualTo("_NormalMap"), path);
                Assert.That(AssetDatabase.GetAssetPath(secondary[0].texture), Is.EqualTo(normalPath));
                Assert.That(((TextureImporter)AssetImporter.GetAtPath(normalPath)).textureType,
                    Is.EqualTo(TextureImporterType.NormalMap), normalPath);
            }
        }

        [TestCase(0, "")]
        [TestCase(1, "RightHand")]
        [TestCase(2, "LeftHand")]
        public void Controller_HoldsTheFourDirectionalStatesOnEveryLayer(int layer, string hand)
        {
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ClipFolder + "/Character.controller");
            AnimatorStateMachine machine = controller.layers[layer].stateMachine;
            string prefix = hand.Length == 0 ? "" : hand + "-";
            AnimatorState State(string name) => machine.states.Select(child => child.state)
                .SingleOrDefault(state => state.name == prefix + name);
            var idle = (BlendTree)State("Idle").motion;
            foreach (var motion in Motions)
            {
                AnimatorState state = State(motion.State);
                Assert.That(state, Is.Not.Null, prefix + motion.State);
                Assert.That(state.speedParameterActive, Is.False, "A crawl at Downed speed must not slow its own clip");
                var tree = (BlendTree)state.motion;
                Assert.That(tree.blendType, Is.EqualTo(idle.blendType));
                Assert.That(tree.children, Has.Length.EqualTo(6));
                for (int index = 0; index < 6; index++)
                {
                    string name = idle.children[index].motion.name;
                    string facing = name.Substring(name.LastIndexOf('_') + 1);
                    Assert.That(tree.children[index].position, Is.EqualTo(idle.children[index].position));
                    Assert.That(tree.children[index].timeScale, Is.EqualTo(1f));
                    Assert.That(tree.children[index].motion, Is.SameAs(Clip(motion.Name, hand, facing)));
                }
            }

            AssertExits(State("Downed-Enter"), true, State("Downed-Idle"), State("Downed-Move"));
            AssertExits(State("Downed-Idle"), false, State("Downed-Move"));
            AssertExits(State("Downed-Move"), false, State("Downed-Idle"));
            AssertExits(State("Downed-Recover"), true, State("Idle"), State("Movement"));
        }

        private static void AssertExits(AnimatorState from, bool afterTheClip, params AnimatorState[] destinations)
        {
            Assert.That(from.transitions.Select(transition => transition.destinationState), Is.EquivalentTo(destinations), from.name);
            foreach (AnimatorStateTransition transition in from.transitions)
            {
                Assert.That(transition.duration, Is.Zero, from.name);
                Assert.That(transition.hasExitTime, Is.EqualTo(afterTheClip), from.name);
                if (afterTheClip) Assert.That(transition.exitTime, Is.EqualTo(1f), from.name);
            }
        }

        private static AnimationCurve Sorting(AnimationClip clip, string path) => AnimationUtility.GetEditorCurve(
            clip, EditorCurveBinding.FloatCurve(path, typeof(SpriteRenderer), "m_SortingOrder"));

        private static string PathOf(string module) =>
            module == "LeftHand" ? LeftHandPath : module == "RightHand" ? RightHandPath : module;

        private static AnimationClip Clip(string motion, string hand, string facing)
        {
            string path = hand.Length == 0
                ? $"{ClipFolder}/{motion}/{motion}_{facing}.anim"
                : $"{ClipFolder}/{motion}/{hand}/{hand}_{motion}_{facing}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            Assert.That(clip, Is.Not.Null, path);
            return clip;
        }
    }
}

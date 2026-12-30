using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Tests.EditMode.Enemies
{
    /// <summary>
    /// Asset contract of the integrated Specter art (TASK-361): every replicated state resolves to an
    /// Animator state whose clip shows the matching delivered sheet, imported with the project convention.
    /// </summary>
    [TestFixture]
    public sealed class SpecterAnimationAssetsTests
    {
        private const string ControllerPath = "Assets/Animations/Enemies/Specter/Specter.controller";
        private const string ScatterControllerPath = "Assets/Animations/Enemies/Specter/SpecterScatter.controller";
        private const float TimeTolerance = 0.01f;

        private static readonly CharacterVisualDirection[] Directions =
        {
            CharacterVisualDirection.North, CharacterVisualDirection.NorthEast, CharacterVisualDirection.NorthWest,
            CharacterVisualDirection.South, CharacterVisualDirection.SouthEast, CharacterVisualDirection.SouthWest
        };

        private static readonly SpecterAnimation[] DirectionalAnimations =
        {
            SpecterAnimation.Idle, SpecterAnimation.Chase, SpecterAnimation.Canalization, SpecterAnimation.Detonation,
            SpecterAnimation.Recovery, SpecterAnimation.Disappearance, SpecterAnimation.Reappearance
        };

        private AnimatorController _controller;
        private Dictionary<string, AnimatorState> _states;

        [SetUp]
        public void SetUp()
        {
            _controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
            Assert.That(_controller, Is.Not.Null, $"Missing Specter controller at {ControllerPath}.");
            _states = _controller.layers[0].stateMachine.states.ToDictionary(child => child.state.name, child => child.state);
        }

        [Test]
        public void EveryReplicatedState_HasAnAnimatorStateInEachDirection()
        {
            foreach (SpecterStateType state in System.Enum.GetValues(typeof(SpecterStateType)))
            {
                SpecterAnimation animation = SpecterAnimationRules.Resolve(state);
                foreach (CharacterVisualDirection direction in Directions)
                {
                    string stateName = SpecterAnimationRules.GetStateName(animation, direction);
                    if (stateName == null) continue; // Desvanecido draws nothing.

                    Assert.That(_states.ContainsKey(stateName), Is.True, $"{state} needs Animator state '{stateName}'.");
                }
            }
        }

        [Test]
        public void DirectionalClips_ShowOnlyTheSheetOfTheirOwnAnimationAndDirection()
        {
            foreach (SpecterAnimation animation in DirectionalAnimations)
            {
                foreach (CharacterVisualDirection direction in Directions)
                {
                    string suffix = SpecterAnimationRules.GetDirectionSuffix(direction);
                    AssertClipShowsSheet(SpecterAnimationRules.GetStateName(animation, direction), $"Wraith-{animation}-{suffix}-Sheet");
                }
            }

            AssertClipShowsSheet(SpecterAnimationRules.DeathStateName, "Wraith-Death-Sheet");
        }

        [Test]
        public void Canalization_PlaysItsIntroOnceAndThenTheLoop()
        {
            foreach (CharacterVisualDirection direction in Directions)
            {
                string suffix = SpecterAnimationRules.GetDirectionSuffix(direction);
                AnimatorState intro = _states["Canalization_" + suffix];
                AnimatorStateTransition transition = intro.transitions.Single();

                Assert.That(transition.destinationState.name, Is.EqualTo("CanalizationLoop_" + suffix));
                Assert.That(transition.hasExitTime, Is.True);
                Assert.That(transition.exitTime, Is.EqualTo(1f));
                Assert.That(transition.duration, Is.EqualTo(0f));
                Assert.That(Clip(intro).isLooping, Is.False);
                AssertClipShowsSheet("CanalizationLoop_" + suffix, $"Wraith-CanalizationLoop-{suffix}-Sheet");
                Assert.That(Clip(_states["CanalizationLoop_" + suffix]).isLooping, Is.True);
            }
        }

        [TestCase(SpecterAnimation.Detonation, SpecterRules.DetonationDuration)]
        [TestCase(SpecterAnimation.Disappearance, SpecterRules.FadeOutDuration)]
        [TestCase(SpecterAnimation.Reappearance, SpecterRules.FadeInDuration)]
        public void OneShotTransitions_LastExactlyTheirAuthoritativeStateDuration(SpecterAnimation animation, float duration)
        {
            foreach (CharacterVisualDirection direction in Directions)
            {
                AnimationClip clip = Clip(_states[SpecterAnimationRules.GetStateName(animation, direction)]);

                Assert.That(clip.isLooping, Is.False, clip.name);
                Assert.That(clip.length, Is.EqualTo(duration).Within(TimeTolerance), clip.name);
            }
        }

        [TestCase(SpecterAnimation.Idle)]
        [TestCase(SpecterAnimation.Chase)]
        [TestCase(SpecterAnimation.Recovery)]
        public void SustainedStates_Loop(SpecterAnimation animation)
        {
            foreach (CharacterVisualDirection direction in Directions)
            {
                Assert.That(Clip(_states[SpecterAnimationRules.GetStateName(animation, direction)]).isLooping, Is.True);
            }
        }

        [Test]
        public void Death_PlaysOnceAndHoldsTheCollapsedBody()
        {
            AnimationClip clip = Clip(_states[SpecterAnimationRules.DeathStateName]);
            Sprite[] frames = SpriteKeys(clip);

            Assert.That(clip.isLooping, Is.False);
            Assert.That(frames.Last(), Is.Not.Null);
            Assert.That(frames.Last().name, Is.EqualTo("Wraith-Death-Sheet_11"));
        }

        [Test]
        public void ScatterOverlay_RestsEmptyAndPlaysTheScatterSheetOnceThenClears()
        {
            var overlay = AssetDatabase.LoadAssetAtPath<AnimatorController>(ScatterControllerPath);
            Assert.That(overlay, Is.Not.Null, $"Missing scatter overlay controller at {ScatterControllerPath}.");
            AnimatorStateMachine machine = overlay.layers[0].stateMachine;

            Assert.That(machine.defaultState.name, Is.EqualTo(SpecterScatterObserver.EmptyStateName));
            Assert.That(machine.defaultState.motion, Is.Null, "The resting overlay draws nothing.");

            AnimatorState scatter = machine.states.Single(child => child.state.name == SpecterScatterObserver.ScatterStateName).state;
            AnimationClip clip = Clip(scatter);
            Sprite[] frames = SpriteKeys(clip);
            Assert.That(clip.isLooping, Is.False);
            Assert.That(frames.Take(frames.Length - 1).All(sprite => sprite != null && UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(sprite, false).name == "Wraith-Scatter-Sheet"), Is.True);
            Assert.That(frames.Last(), Is.Null, "The scatter clears itself when it ends.");
        }

        [Test]
        public void Sheets_FollowTheEnemySpriteImportConvention()
        {
            string[] sheets = AssetDatabase.FindAssets("Wraith- t:Texture2D", new[] { "Assets/Art/Specter" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !path.EndsWith("_NormalMap.png"))
                .ToArray();

            Assert.That(sheets.Length, Is.EqualTo(50));
            foreach (string path in sheets)
            {
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                Assert.That(importer.spriteImportMode, Is.EqualTo(SpriteImportMode.Multiple), path);
                Assert.That(importer.spritePixelsPerUnit, Is.EqualTo(16f), path);
                Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Point), path);
                Assert.That(importer.mipmapEnabled, Is.False, path);
                Assert.That(importer.secondarySpriteTextures.Any(link => link.name == "_NormalMap" && link.texture != null), Is.True, path);

                Sprite[] sprites = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().ToArray();
                Assert.That(sprites.Length, Is.GreaterThan(0), path);
                Assert.That(sprites.All(sprite => sprite.rect.width == 96f && sprite.rect.height == 96f), Is.True, path);
            }
        }

        private void AssertClipShowsSheet(string stateName, string sheetName)
        {
            Assert.That(_states.TryGetValue(stateName, out AnimatorState state), Is.True, $"Missing state '{stateName}'.");
            Sprite[] frames = SpriteKeys(Clip(state));

            Assert.That(frames.Length, Is.GreaterThan(0), stateName);
            Assert.That(frames.All(sprite => sprite != null && UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(sprite, false).name == sheetName), Is.True,
                $"'{stateName}' must only key sprites of {sheetName}.");
        }

        private static AnimationClip Clip(AnimatorState state)
        {
            var clip = state.motion as AnimationClip;
            Assert.That(clip, Is.Not.Null, $"State '{state.name}' has no clip.");
            return clip;
        }

        private static Sprite[] SpriteKeys(AnimationClip clip)
        {
            EditorCurveBinding binding = AnimationUtility.GetObjectReferenceCurveBindings(clip)
                .Single(candidate => candidate.type == typeof(SpriteRenderer) && candidate.propertyName == "m_Sprite");
            Assert.That(binding.path, Is.Empty, $"{clip.name} must key the SpriteRenderer on the Animator's own object.");
            return AnimationUtility.GetObjectReferenceCurve(clip, binding).Select(key => key.value as Sprite).ToArray();
        }

        [Test]
        public void SpecterPrefab_ScatterOverlayIsHiddenByFogButNotFlashedByHits()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab");
            Transform overlay = prefab.transform.Find("ScatterOverlay");
            Assert.That(overlay, Is.Not.Null, "The Specter needs a ScatterOverlay child.");
            var renderer = overlay.GetComponent<SpriteRenderer>();
            var animator = overlay.GetComponent<Animator>();
            SpriteRenderer body = prefab.transform.Find("Body").GetComponent<SpriteRenderer>();

            Assert.That(animator.runtimeAnimatorController.name, Is.EqualTo("SpecterScatter"));
            Assert.That(renderer.sortingLayerID, Is.EqualTo(body.sortingLayerID));
            Assert.That(renderer.sortingOrder, Is.GreaterThan(body.sortingOrder));
            Assert.That(ReferencedRenderers(prefab.GetComponent<ProjectGrimhold.Gameplay.Visibility.EntityVisibilityPresenter>(), "_renderers"),
                Has.Member(renderer), "Fog of War must hide the overlay with the body.");
            Assert.That(ReferencedRenderers(prefab.GetComponentInChildren<DamageFeedbackPresenter>(true), "_spriteRenderers"),
                Has.No.Member(renderer), "HitFlash only flashes the body.");

            var presenter = new SerializedObject(prefab.GetComponent<SpecterVisualPresenter>());
            Assert.That(presenter.FindProperty("_scatterAnimator").objectReferenceValue, Is.EqualTo(animator));
        }

        [Test]
        public void SpecterPrefab_BodyAndScatterAreSelfLit_SoTheDarkGhostReadsInTheDungeon()
        {
            // Owner decision after play test (2026-12-01): the dark, translucent Wraith art is unlit like a spirit.
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab");

            foreach (string child in new[] { "Body", "ScatterOverlay" })
            {
                Material material = prefab.transform.Find(child).GetComponent<SpriteRenderer>().sharedMaterial;
                Assert.That(material, Is.Not.Null, child);
                Assert.That(material.shader.name, Is.EqualTo("Universal Render Pipeline/2D/Sprite-Unlit-Default"), child);
            }
        }

        private static List<Object> ReferencedRenderers(Object component, string field)
        {
            Assert.That(component, Is.Not.Null);
            SerializedProperty list = new SerializedObject(component).FindProperty(field);
            var result = new List<Object>();
            for (int index = 0; index < list.arraySize; index++) result.Add(list.GetArrayElementAtIndex(index).objectReferenceValue);
            return result;
        }
    }
}

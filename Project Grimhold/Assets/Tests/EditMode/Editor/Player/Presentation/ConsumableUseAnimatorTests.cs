#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Tests.EditMode.Player.Presentation
{
    public sealed class ConsumableUseAnimatorTests
    {
        private const string ControllerPath = "Assets/Animations/Player/Character.controller";
        private const string PrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string ClipFolder = "Assets/Animations/Player/Consume";
        private const string LootFolder = "Assets/Scriptable Objects/Loot/Definitions";
        private const string MainHand = "RightHandPivot/RightHand";
        private const string ConsumeState = "Consume";
        private static readonly string[] Directions = { "N", "NE", "NW", "S", "SE", "SW" };
        private static readonly string[] PositionProperties = { "m_LocalPosition.x", "m_LocalPosition.y" };

        private Scene _scene;

        [SetUp]
        public void SetUp() => _scene = EditorSceneManager.NewPreviewScene();

        [TearDown]
        public void TearDown()
        {
            if (!_scene.IsValid()) return;
            try
            {
                foreach (GameObject root in _scene.GetRootGameObjects())
                {
                    foreach (var weapon in root.GetComponentsInChildren<PlayerWeaponPresenter>(true)) weapon.ReleasePresentation();
                    foreach (var view in root.GetComponentsInChildren<PlayerAnimatorView>(true)) view.ReleasePresentation();
                }
            }
            finally { EditorSceneManager.ClosePreviewScene(_scene); }
        }

        [TestCase("CON_HEALTH_POTION")]
        [TestCase("CON_MANA_POTION")]
        public void Potions_OptIntoTheDrinkAnimation(string lootId)
        {
            ConsumableDefinition consumable = Loot(lootId).ConsumableDefinition;

            Assert.That(consumable, Is.Not.Null, lootId);
            Assert.That(consumable.UseAnimation, Is.EqualTo(ConsumableUseAnimation.Drink), lootId);
        }

        [Test]
        public void NewConsumableDefinition_DoesNotAnimateByDefault()
        {
            var definition = ScriptableObject.CreateInstance<ConsumableDefinition>();
            try
            {
                Assert.That(definition.UseAnimation, Is.EqualTo(ConsumableUseAnimation.None));
            }
            finally { Object.DestroyImmediate(definition); }
        }

        [Test]
        public void MainHandLayer_HoldsADirectionalConsumeStateDrivenOnlyByCode()
        {
            AnimatorStateMachine machine = Layer("RightHand").stateMachine;
            AnimatorState consume = State(machine, ConsumeState);
            var tree = consume.motion as BlendTree;
            var idle = (BlendTree)State(machine, "RightHand-Idle").motion;

            Assert.That(consume.tag, Is.EqualTo(ConsumeState));
            Assert.That(consume.transitions, Is.Empty, "The view seeks Consume and hands the layer back itself");
            Assert.That(tree, Is.Not.Null);
            Assert.That(tree.blendType, Is.EqualTo(BlendTreeType.FreeformDirectional2D));
            Assert.That(tree.blendParameter, Is.EqualTo("MoveX"));
            Assert.That(tree.blendParameterY, Is.EqualTo("MoveY"));
            Assert.That(tree.children, Has.Length.EqualTo(6));
            foreach (ChildMotion locomotion in idle.children)
            {
                string direction = locomotion.motion.name.Substring(locomotion.motion.name.LastIndexOf('_') + 1);
                ChildMotion child = tree.children.Single(candidate => candidate.position == locomotion.position);
                Assert.That(child.motion, Is.SameAs(Clip(direction)), direction);
            }
            IEnumerable<AnimatorStateTransition> incoming = machine.anyStateTransitions
                .Concat(machine.states.SelectMany(child => child.state.transitions));
            Assert.That(incoming.Any(transition => transition.destinationState == consume), Is.False);
        }

        [TestCaseSource(nameof(Directions))]
        public void DrinkClip_RaisesOnlyTheMainHandAndHoldsOneMouthPoseWhileSipping(string direction)
        {
            AnimationClip clip = Clip(direction);
            Assert.That(clip, Is.Not.Null, direction);
            Assert.That(clip.length, Is.EqualTo(ConsumableUseAnimationTiming.ClipLengthSeconds).Within(1e-4f));
            Assert.That(clip.isLooping, Is.False);

            EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
            Assert.That(bindings, Is.Not.Empty);
            Assert.That(bindings.All(binding => binding.path == MainHand), Is.True,
                "Only the main hand is keyed; the grip and the potion follow it as children");
            Assert.That(bindings.Where(binding => binding.type == typeof(Transform))
                .Select(binding => binding.propertyName), Is.EquivalentTo(PositionProperties));

            // The layer replaces the hand idle clip, so it keeps that direction's hand sprite (frame 0).
            AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/Idle/RightHand/RightHand_Idle_{direction}.anim");
            var spriteBinding = EditorCurveBinding.PPtrCurve(MainHand, typeof(SpriteRenderer), "m_Sprite");
            ObjectReferenceKeyframe[] sprite = AnimationUtility.GetObjectReferenceCurve(clip, spriteBinding);
            Assert.That(sprite, Is.Not.Null.And.Not.Empty, "Hand sprite");
            Assert.That(sprite.All(key => key.value == AnimationUtility.GetObjectReferenceCurve(idle, spriteBinding)[0].value),
                Is.True, "Hand sprite matches the idle hand at rest");

            foreach (string property in PositionProperties)
            {
                AnimationCurve curve = AnimationUtility.GetEditorCurve(clip,
                    EditorCurveBinding.FloatCurve(MainHand, typeof(Transform), property));
                Assert.That(curve, Is.Not.Null, property);
                Assert.That(curve.Evaluate(ConsumableUseAnimationTiming.RaiseEndSeconds),
                    Is.EqualTo(curve.Evaluate(ConsumableUseAnimationTiming.LowerStartSeconds)).Within(1e-4f),
                    $"{property}: the sip loop must start and end at the mouth pose");
                Assert.That(curve.Evaluate(0f), Is.EqualTo(curve.Evaluate(clip.length)).Within(1e-4f),
                    $"{property}: the hand returns to where it started");
            }

            AnimationCurve height = AnimationUtility.GetEditorCurve(clip,
                EditorCurveBinding.FloatCurve(MainHand, typeof(Transform), "m_LocalPosition.y"));
            Assert.That(height.Evaluate(ConsumableUseAnimationTiming.RaiseEndSeconds),
                Is.GreaterThan(height.Evaluate(0f)), "The potion is raised towards the head");
        }

        [Test]
        public void Runtime_DrinkingSeeksTheConsumeStateAtTheReplicatedPhaseAndRaisesThePotion()
        {
            GameObject avatar = CreateAvatar();
            var state = DrinkState(remaining: 2.5f);
            BindAndInitialize(avatar, state);
            Transform hand = HandTransform(avatar);
            PresentFrame(avatar);
            state.IsConsuming = false;
            PresentFrame(avatar);
            float restHeight = hand.localPosition.y;

            state.IsConsuming = true;
            float duration = state.ConsumingDefinition.ConsumableDefinition.ConsumptionDurationSeconds;
            state.ConsumptionRemainingSeconds = duration - ConsumableUseAnimationTiming.RaiseEndSeconds;
            PresentFrame(avatar);

            Animator animator = AnimatorOf(avatar);
            AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(animator.GetLayerIndex("RightHand"));
            Assert.That(info.IsName(ConsumeState), Is.True);
            Assert.That(info.normalizedTime * ConsumableUseAnimationTiming.ClipLengthSeconds,
                Is.EqualTo(ConsumableUseAnimationTiming.RaiseEndSeconds).Within(0.01f));
            Assert.That(hand.localPosition.y, Is.GreaterThan(restHeight + 0.01f));
            Assert.That(View(avatar).TryGetPresentedConsumptionSeconds(out float seconds), Is.True);
            Assert.That(seconds, Is.EqualTo(ConsumableUseAnimationTiming.RaiseEndSeconds).Within(0.01f));
        }

        [Test]
        public void Runtime_InterruptedDrinkHandsTheMainHandBackToLocomotion()
        {
            GameObject avatar = CreateAvatar();
            var state = DrinkState(remaining: 1.5f);
            BindAndInitialize(avatar, state);
            PresentFrame(avatar);
            Animator animator = AnimatorOf(avatar);
            int layer = animator.GetLayerIndex("RightHand");
            Assert.That(animator.GetCurrentAnimatorStateInfo(layer).IsName(ConsumeState), Is.True);

            state.IsConsuming = false;
            PresentFrame(avatar);

            Assert.That(animator.GetCurrentAnimatorStateInfo(layer).IsName(ConsumeState), Is.False);
            Assert.That(animator.GetCurrentAnimatorStateInfo(layer).IsName("RightHand-Idle"), Is.True);
            Assert.That(View(avatar).TryGetPresentedConsumptionSeconds(out _), Is.False);
        }

        [Test]
        public void Runtime_ConsumptionWithoutTheDrinkOptInKeepsLocomotion()
        {
            GameObject avatar = CreateAvatar();
            var state = DrinkState(remaining: 1.5f);
            state.ConsumingDefinition = Loot("UTL_ARCANE_DETECTOR");
            Assert.That(state.ConsumingDefinition, Is.Not.Null);
            BindAndInitialize(avatar, state);

            PresentFrame(avatar);

            Animator animator = AnimatorOf(avatar);
            Assert.That(animator.GetCurrentAnimatorStateInfo(animator.GetLayerIndex("RightHand")).IsName(ConsumeState), Is.False);
            Assert.That(View(avatar).TryGetPresentedConsumptionSeconds(out _), Is.False);
        }

        // The Drink animation moves an empty hand: no bottle is held at any phase, in any direction.
        [TestCase(0f, -1f)]
        [TestCase(0.707f, -0.707f)]
        [TestCase(-0.707f, -0.707f)]
        [TestCase(0f, 1f)]
        [TestCase(0.707f, 0.707f)]
        [TestCase(-0.707f, 0.707f)]
        public void Runtime_DrinkingHoldsNoBottle(float x, float y)
        {
            GameObject avatar = CreateAvatar();
            var state = DrinkState(remaining: 2.5f);
            state.FacingDirection = new Vector2(x, y);
            state.AimDirection = state.FacingDirection;
            BindAndInitialize(avatar, state);
            float duration = state.ConsumingDefinition.ConsumableDefinition.ConsumptionDurationSeconds;
            SpriteRenderer renderer = MainHandRenderer(avatar);

            foreach (float remaining in new[] { duration, duration * 0.5f, 0.02f })
            {
                state.ConsumptionRemainingSeconds = remaining;
                PresentFrame(avatar);
                Assert.That(renderer.enabled && renderer.sprite != null, Is.False, $"remaining {remaining}");
            }
        }

        // Consumables without the Drink animation keep showing their item in hand, as before.
        [Test]
        public void Runtime_ConsumptionWithoutTheDrinkOptInStillShowsTheItem()
        {
            GameObject avatar = CreateAvatar();
            var state = DrinkState(remaining: 1f);
            state.ConsumingDefinition = Loot("UTL_ARCANE_DETECTOR");
            BindAndInitialize(avatar, state);
            SpriteRenderer renderer = MainHandRenderer(avatar);

            PresentFrame(avatar);

            Assert.That(renderer.enabled, Is.True);
            Assert.That(renderer.sprite, Is.SameAs(state.ConsumingDefinition.WorldSprite));
        }

        private static FakePlayerPresentationState DrinkState(float remaining) => new FakePlayerPresentationState
        {
            IsConsuming = true,
            ConsumingDefinition = Loot("CON_HEALTH_POTION"),
            ConsumptionRemainingSeconds = remaining,
        };

        private static LootDefinition Loot(string lootId) =>
            AssetDatabase.LoadAssetAtPath<LootDefinition>($"{LootFolder}/{lootId}.asset");

        private static AnimationClip Clip(string direction) =>
            AssetDatabase.LoadAssetAtPath<AnimationClip>($"{ClipFolder}/Consume_Drink_{direction}.anim");

        private static AnimatorControllerLayer Layer(string name) =>
            AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath).layers.Single(layer => layer.name == name);

        private static AnimatorState State(AnimatorStateMachine machine, string name)
        {
            AnimatorState state = machine.states.Select(child => child.state).SingleOrDefault(candidate => candidate.name == name);
            Assert.That(state, Is.Not.Null, name);
            return state;
        }

        private GameObject CreateAvatar()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            Assert.That(prefab, Is.Not.Null);
            return (GameObject)PrefabUtility.InstantiatePrefab(prefab, _scene);
        }

        private static PlayerAnimatorView View(GameObject avatar) => avatar.GetComponentInChildren<PlayerAnimatorView>(true);
        private static Animator AnimatorOf(GameObject avatar) => View(avatar).GetComponent<Animator>();
        private static Transform HandTransform(GameObject avatar) => View(avatar).transform.Find(MainHand);

        private static SpriteRenderer MainHandRenderer(GameObject avatar)
        {
            Transform grip = View(avatar).transform.Find(MainHand + "/MainHandGrip");
            SpriteRenderer renderer = grip.GetComponentsInChildren<SpriteRenderer>(true)
                .FirstOrDefault(candidate => candidate.transform != grip);
            Assert.That(renderer, Is.Not.Null);
            return renderer;
        }

        private static void BindAndInitialize(GameObject avatar, FakePlayerPresentationState state)
        {
            var view = View(avatar);
            var weapon = avatar.GetComponentInChildren<PlayerWeaponPresenter>(true);
            view.BindPresentationState(state);
            view.BindMovementState(state);
            weapon.BindPresentationState(state);
            view.InitializePresentation();
            weapon.InitializePresentation();
        }

        private static void PresentFrame(GameObject avatar)
        {
            var view = View(avatar);
            var weapon = avatar.GetComponentInChildren<PlayerWeaponPresenter>(true);
            weapon.BeginFrame();
            view.BeginFrame();
            view.GetComponent<Animator>().Update(0f);
            view.PresentFrame();
            weapon.PresentFrame();
        }
    }
}
#endif

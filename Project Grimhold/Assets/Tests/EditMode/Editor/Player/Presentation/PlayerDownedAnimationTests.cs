#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Tests.EditMode.Player.Presentation
{
    // Runs the real player prefab and controller against a fake replicated state, frame by frame.
    public sealed class PlayerDownedAnimationTests
    {
        private const float FrameSeconds = 0.05f;
        private const string LootFolder = "Assets/Scriptable Objects/Loot/Definitions/";
        private static readonly string[] Prefixes = { "", "RightHand-", "LeftHand-" };
        private static readonly string[] Modules = { "Legs", "Body", "Head", "LeftHandPivot/LeftHand", "RightHandPivot/RightHand" };

        private Scene _scene;
        private GameObject _avatar;
        private PlayerAnimatorView _view;
        private PlayerWeaponPresenter _weapon;
        private Animator _animator;
        private FakePlayerPresentationState _state;

        [SetUp]
        public void SetUp() => _scene = EditorSceneManager.NewPreviewScene();

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (_avatar == null) return;
                _weapon.ReleasePresentation();
                _avatar.GetComponentInChildren<PlayerAttackVfxPresenter>(true).ReleasePresentation();
                _view.ReleasePresentation();
            }
            finally { EditorSceneManager.ClosePreviewScene(_scene); }
        }

        [Test]
        public void EnteringDowned_PlaysEnterOnceThenIdle()
        {
            Create();
            Down();
            AssertState("Downed-Enter");
            Advance(0.7f);
            AssertState("Downed-Enter");
            Advance(0.2f);
            AssertState("Downed-Idle");
            Advance(3f);
            AssertState("Downed-Idle");
        }

        [Test]
        public void MovementWhileDowned_SwitchesBetweenIdleAndMove()
        {
            Create();
            Down();
            _state.IsMoving = true;
            Advance(1f);
            AssertState("Downed-Move");
            _state.IsMoving = false;
            Advance(0.1f);
            AssertState("Downed-Idle");
        }

        [TestCase(false, "Idle")]
        [TestCase(true, "Movement")]
        public void Reviving_PlaysRecoverThenHandsBackToLocomotion(bool moving, string expected)
        {
            Create();
            Down();
            Advance(1f);
            _state.IsMoving = moving;
            _state.IsDowned = false;
            Advance(FrameSeconds);
            AssertState("Downed-Recover");
            Advance(0.6f);
            AssertState(expected);
        }

        [Test]
        public void DefinitiveDefeat_NeverPlaysRecoverAndStandsTheHands()
        {
            Create();
            Down();
            Advance(1f);
            _state.IsDowned = false;
            _state.IsAlive = false;
            _view.SetDefeated(true);
            for (int frame = 0; frame < 20; frame++)
            {
                Advance(FrameSeconds);
                Assert.That(IsIn(0, "Downed-Recover"), Is.False);
            }

            Assert.That(IsIn(0, "Defeated"), Is.True, "Body");
            Assert.That(IsIn(1, "RightHand-Idle"), Is.True, "Right hand");
            Assert.That(IsIn(2, "LeftHand-Idle"), Is.True, "Left hand");
        }

        [TestCase(false, "Downed-Idle")]
        [TestCase(true, "Downed-Move")]
        public void FirstObservationAlreadyDowned_SkipsEnter(bool moving, string expected)
        {
            Create(state =>
            {
                state.IsDowned = true;
                state.IsMoving = moving;
            });
            AssertState(expected);
        }

        [Test]
        public void ReplicatedStateNotReadableYet_IsNotABaseline()
        {
            Create(state => state.IsAimReadable = false);
            _state.IsAimReadable = true;
            _state.IsDowned = true;
            Advance(FrameSeconds);
            AssertState("Downed-Idle");
        }

        [Test]
        public void ChangingTheWeaponController_KeepsTheDownedPose()
        {
            Create();
            Down();
            Advance(1f);
            _state.Equipment[EquipmentSlot.WeaponSetAMainHand] = Loot("ArmingSword");
            _state.ObservedEquipmentRevision++;
            Advance(0.1f);
            Assert.That(_animator.runtimeAnimatorController, Is.InstanceOf<AnimatorOverrideController>());
            AssertState("Downed-Idle");
        }

        [Test]
        public void PendingAndLateActions_NeitherBreakTheDownedPoseNorFireAfterReviving()
        {
            Create(state => Equip(state, "ArmingSword"));
            _state.RaiseAttack(Attack());
            Advance(FrameSeconds);
            _view.TriggerKnockback();
            _view.TriggerAttack();
            Down();
            AssertState("Downed-Enter");
            _state.RaiseAttack(Attack());
            Advance(1f);
            AssertState("Downed-Idle");
            Assert.That(_view.HasTemporalFacing, Is.False);

            _state.IsDowned = false;
            Advance(FrameSeconds);
            AssertState("Downed-Recover");
            Advance(0.6f);
            AssertState("Idle");
        }

        [Test]
        public void Facing_FollowsTheReplicatedFacingAndNotTheWeaponAim()
        {
            Create(state => Equip(state, "LongBow"));
            _state.AimDirection = Vector2.up;
            Down();
            _state.FacingDirection = Vector2.down;
            Advance(0.1f);
            Assert.That(Vector2.Distance(_view.VisualFacingDirection, Vector2.down), Is.LessThan(0.01f));
        }

        [Test]
        public void ActionsDuringRecover_InterruptItAtOnce(
            [Values("attack", "defend", "consume", "aim", "knockback")] string action)
        {
            Create(state => Equip(state, action == "aim" ? "LongBow" : "ArmingSword"));
            Down();
            Advance(1f);
            _state.IsDowned = false;
            Advance(FrameSeconds);
            AssertState("Downed-Recover");
            if (action == "attack") _state.RaiseAttack(Attack());
            if (action == "defend") _state.IsDefending = true;
            if (action == "consume") _state.IsConsuming = true;
            if (action == "aim") _state.IsAimStance = true;
            if (action == "knockback") _view.TriggerKnockback();
            Advance(FrameSeconds);
            Assert.That(IsIn(0, action == "knockback" ? "Knockback" : "Idle"), Is.True, "Body");
            Assert.That(_view.IsRecoveringFromDowned, Is.False);
            Assert.That(MainHandRenderer().enabled, Is.True, "The held weapon returns with the action");
            for (int layer = 1; layer < 3; layer++)
                Assert.That(IsIn(layer, Prefixes[layer] + "Downed-Recover"), Is.False, Prefixes[layer]);
            if (action == "attack") Assert.That(_animator.GetCurrentAnimatorStateInfo(1).IsTag("Attack"), Is.True);
        }

        [Test]
        public void HeldWeapon_StaysHiddenUntilRecoverEnds()
        {
            Create(state => Equip(state, "ArmingSword"));
            SpriteRenderer renderer = MainHandRenderer();
            Assert.That(renderer.enabled, Is.True);
            Down();
            Assert.That(renderer.enabled, Is.False);
            Advance(1f);
            _state.IsDowned = false;
            Advance(FrameSeconds);
            Assert.That(renderer.enabled, Is.False, "Recover has no grip for the weapon to follow");
            Advance(0.6f);
            Assert.That(renderer.enabled, Is.True);
        }

        // A two-handed weapon pins the second hand, a bow poses and re-sorts both, a main-hand shield moves the right one.
        [Test]
        public void HeldItems_DoNotMoveOrSortTheHandsOfTheDownedPose(
            [Values("Zweihander", "LongBow", "Shield")] string item, [Values("S", "NE", "SW")] string facing)
        {
            Vector2 direction = facing == "S" ? Vector2.down : facing == "NE" ? new Vector2(1f, 1f) : new Vector2(-1f, -1f);
            Create(state =>
            {
                state.FacingDirection = state.AimDirection = direction.normalized;
                Equip(state, item);
            });
            Down();
            Advance(1f);
            Transform root = _view.transform;
            foreach (string path in Modules)
            {
                Transform part = root.Find(path);
                string module = path.Substring(path.LastIndexOf('/') + 1);
                Assert.That(root.InverseTransformPoint(part.position).magnitude, Is.LessThan(1e-4f), $"{module} moved");
                Assert.That(Quaternion.Angle(part.rotation, root.rotation), Is.LessThan(0.01f), $"{module} turned");
                var renderer = part.GetComponent<SpriteRenderer>();
                Assert.That(renderer.sprite.name, Does.StartWith($"Player-{module}-Downed_Idle-{facing}-Sheet_"));
                int order = module switch { "Legs" => 0, "Body" => 2, "LeftHand" => 4, "Head" => 6, _ => 30 };
                Assert.That(renderer.sortingOrder, Is.EqualTo(order), module);
            }
        }

        [Test]
        public void DefaultOutfit_StaysOnWhileDowned()
        {
            Create();
            Down();
            Advance(1f);
            var armor = new SerializedObject(_avatar.GetComponentInChildren<PlayerArmorPresenter>(true));
            foreach (string field in new[] { "_armorVisual", "_bootsVisual" })
            {
                var renderer = (SpriteRenderer)armor.FindProperty(field).objectReferenceValue;
                Assert.That(renderer.sprite, Is.Not.Null, field);
                Assert.That(renderer.sprite.name, Does.Contain("Downed_Idle"), field);
            }
        }

        private void Create(System.Action<FakePlayerPresentationState> arrange = null)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkPlayer.prefab");
            _avatar = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _scene);
            // Weapon-driven rigs reparent their pivot, which a prefab instance does not allow in Edit Mode.
            PrefabUtility.UnpackPrefabInstance(_avatar, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            _view = _avatar.GetComponentInChildren<PlayerAnimatorView>(true);
            _weapon = _avatar.GetComponentInChildren<PlayerWeaponPresenter>(true);
            _animator = _view.GetComponent<Animator>();
            _state = new FakePlayerPresentationState();
            arrange?.Invoke(_state);
            var vfx = _avatar.GetComponentInChildren<PlayerAttackVfxPresenter>(true);
            var armor = _avatar.GetComponentInChildren<PlayerArmorPresenter>(true);
            _view.BindPresentationState(_state);
            _view.BindMovementState(_state);
            _weapon.BindPresentationState(_state);
            vfx.BindPresentationState(_state);
            armor.BindEquipmentVisualSource(_state);
            _view.InitializePresentation();
            vfx.InitializePresentation();
            _weapon.InitializePresentation();
            armor.InitializePresentation();
            Advance(FrameSeconds);
        }

        private SpriteRenderer MainHandRenderer() =>
            (SpriteRenderer)new SerializedObject(_weapon).FindProperty("_mainHandRenderer").objectReferenceValue;

        private void Down()
        {
            _state.IsDowned = true;
            Advance(FrameSeconds);
        }

        private void Advance(float seconds)
        {
            for (int frame = Mathf.RoundToInt(seconds / FrameSeconds); frame > 0; frame--)
            {
                _weapon.BeginFrame();
                _view.BeginFrame();
                _animator.Update(FrameSeconds);
                _view.PresentFrame();
                _avatar.GetComponentInChildren<PlayerAttackVfxPresenter>(true).PresentFrame();
                _weapon.PresentFrame();
                _avatar.GetComponentInChildren<PlayerArmorPresenter>(true).PresentFrame();
            }
        }

        private void AssertState(string state)
        {
            for (int layer = 0; layer < Prefixes.Length; layer++)
                Assert.That(IsIn(layer, Prefixes[layer] + state), Is.True, $"Layer {layer} is not in {Prefixes[layer]}{state}");
        }

        private bool IsIn(int layer, string state) => _animator.GetCurrentAnimatorStateInfo(layer).IsName(state);

        private static void Equip(FakePlayerPresentationState state, string item)
        {
            LootDefinition loot = Loot(item);
            state.AttackWeapon = loot;
            state.Equipment[EquipmentSlot.WeaponSetAMainHand] = loot;
        }

        private static LootDefinition Loot(string name)
        {
            var loot = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{LootFolder}{name}.asset");
            Assert.That(loot, Is.Not.Null, name);
            return loot;
        }

        private AttackPerformedEvent Attack() => new AttackPerformedEvent(default, default, Vector2.zero, Vector2.up, 10, 1, 7, 11,
            _state.AttackWeapon.WeaponDefinition.AttackReleaseSeconds, sourceSlot: EquipmentSlot.WeaponSetAMainHand);
    }
}
#endif

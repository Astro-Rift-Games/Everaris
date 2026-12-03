using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public sealed class PlayerAnimatorViewTests
{
    private const string NetworkPlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
    private const string SocialPlayerPath = "Assets/Prefabs/SocialPlayer.prefab";
    private const string AnimatorControllerPath = "Assets/Animations/Player/Character.controller";
    private const string PlaybackParameterName = "LocomotionPlaybackRate";
    private static readonly Vector2[] DirectionPositions =
    {
        new(0f, 1f),
        new(0.707f, 0.707f),
        new(0.707f, -0.707f),
        new(0f, -1f),
        new(-0.707f, -0.707f),
        new(-0.707f, 0.707f),
    };

    private static readonly MethodInfo CalculatePlaybackRateMethod =
        typeof(PlayerAnimatorView).GetMethod(
            "CalculateLocomotionPlaybackRate",
            BindingFlags.Static | BindingFlags.NonPublic);

    private static readonly MethodInfo SamplePlaybackRateMethod =
        typeof(PlayerAnimatorView).GetMethod(
            "SampleLocomotionPlaybackRate",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly MethodInfo OnDisableMethod =
        typeof(PlayerAnimatorView).GetMethod(
            "OnDisable",
            BindingFlags.Instance | BindingFlags.NonPublic);

    [Test]
    public void CalculatePlaybackRate_ZeroMovement_ReturnsZero()
    {
        Assert.That(
            CalculatePlaybackRate(Vector2.zero, Vector2.zero, 0.25f, 4f),
            Is.EqualTo(0f));
    }

    [Test]
    public void CalculatePlaybackRate_ReferenceSpeed_ReturnsOne()
    {
        Assert.That(
            CalculatePlaybackRate(Vector2.zero, Vector2.right, 0.25f, 4f),
            Is.EqualTo(1f));
    }

    [Test]
    public void CalculatePlaybackRate_AboveReferenceSpeed_ReturnsProportion()
    {
        Assert.That(
            CalculatePlaybackRate(Vector2.zero, Vector2.right * 2f, 0.25f, 4f),
            Is.EqualTo(2f));
    }

    [TestCase(0f)]
    [TestCase(-1f)]
    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    public void CalculatePlaybackRate_InvalidReference_ReturnsOne(float referenceMovementSpeed)
    {
        Assert.That(
            CalculatePlaybackRate(
                Vector2.zero,
                Vector2.right,
                0.25f,
                referenceMovementSpeed),
            Is.EqualTo(1f));
    }

    [TestCase(0f)]
    [TestCase(-1f)]
    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    public void CalculatePlaybackRate_InvalidDeltaTime_ReturnsOne(float deltaTime)
    {
        Assert.That(
            CalculatePlaybackRate(Vector2.zero, Vector2.right, deltaTime, 4f),
            Is.EqualTo(1f));
    }

    [Test]
    public void CalculatePlaybackRate_NonFinitePosition_ReturnsOne()
    {
        Assert.That(
            CalculatePlaybackRate(
                Vector2.zero,
                new Vector2(float.NaN, 0f),
                0.25f,
                4f),
            Is.EqualTo(1f));

        Assert.That(
            CalculatePlaybackRate(
                new Vector2(float.PositiveInfinity, 0f),
                Vector2.zero,
                0.25f,
                4f),
            Is.EqualTo(1f));
    }

    [Test]
    public void CalculatePlaybackRate_NonFiniteDistanceOrSpeed_ReturnsOne()
    {
        Assert.That(
            CalculatePlaybackRate(
                new Vector2(float.MaxValue, 0f),
                new Vector2(-float.MaxValue, 0f),
                0.25f,
                4f),
            Is.EqualTo(1f));

        Assert.That(
            CalculatePlaybackRate(
                Vector2.zero,
                new Vector2(float.MaxValue, 0f),
                float.Epsilon,
                4f),
            Is.EqualTo(1f));
    }

    [Test]
    public void SamplePlaybackRate_FirstSampleAndReactivation_ReturnOneWithoutSpike()
    {
        var gameObject = new GameObject("PlayerAnimatorViewTests");
        PlayerAnimatorView animatorView = gameObject.AddComponent<PlayerAnimatorView>();

        try
        {
            Assert.That(
                SamplePlaybackRate(animatorView, new Vector2(100f, 100f), 0.01f),
                Is.EqualTo(1f));

            Assert.That(
                SamplePlaybackRate(animatorView, new Vector2(101f, 100f), 0.25f),
                Is.EqualTo(1f));

            Assert.That(OnDisableMethod, Is.Not.Null);
            OnDisableMethod.Invoke(animatorView, null);

            Assert.That(
                SamplePlaybackRate(animatorView, new Vector2(500f, 500f), 0.01f),
                Is.EqualTo(1f));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(gameObject);
        }
    }

    [TestCase(NetworkPlayerPath)]
    [TestCase(SocialPlayerPath)]
    public void PlayerPrefab_HasValidReferenceMovementSpeed(string prefabPath)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        Assert.That(prefab, Is.Not.Null);

        PlayerAnimatorView animatorView =
            prefab.GetComponentInChildren<PlayerAnimatorView>(true);
        Assert.That(animatorView, Is.Not.Null);

        SerializedProperty referenceMovementSpeed =
            new SerializedObject(animatorView)
                .FindProperty("_referenceMovementSpeed");

        Assert.That(referenceMovementSpeed, Is.Not.Null);
        Assert.That(float.IsNaN(referenceMovementSpeed.floatValue), Is.False);
        Assert.That(float.IsInfinity(referenceMovementSpeed.floatValue), Is.False);
        Assert.That(referenceMovementSpeed.floatValue, Is.GreaterThan(0f));
    }

    // S5 characterization: one playback rate (observed speed / reference speed) drives both the Walk and the
    // Sprint trees, so a gait covers the same ground per cycle whatever the speed. Walk and Sprint differ only
    // by the authored per-clip time scales, which leaves the sprint stride slightly longer than the walk stride.
    // The tolerance is a judgement (the current ratio is about 1.07), not an authored contract: the clips carry
    // no stride metadata, so this pins the present result and fails if a retime or a rate change moves it.
    [TestCase(NetworkPlayerPath)]
    [TestCase(SocialPlayerPath)]
    public void SprintPlayback_KeepsTheGaitStrideCloseToWalkAtSprintSpeed(string prefabPath)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        Assert.That(prefab, Is.Not.Null);
        float referenceSpeed = new SerializedObject(prefab.GetComponentInChildren<PlayerAnimatorView>(true))
            .FindProperty("_referenceMovementSpeed").floatValue;
        var movement = new SerializedObject(prefab.GetComponentInChildren<PlayerMovementNetworkController>(true));
        float walkSpeed = movement.FindProperty("_moveSpeed").floatValue;
        float sprintSpeed = walkSpeed * movement.FindProperty("_sprintSpeedMultiplier").floatValue;

        float walkRate = CalculatePlaybackRate(Vector2.zero, Vector2.right * walkSpeed, 1f, referenceSpeed);
        float sprintRate = CalculatePlaybackRate(Vector2.zero, Vector2.right * sprintSpeed, 1f, referenceSpeed);
        Assert.That(walkRate, Is.EqualTo(1f).Within(1e-4f), "walk plays at its authored speed");
        Assert.That(sprintRate, Is.EqualTo(sprintSpeed / referenceSpeed).Within(1e-4f), "sprint scales with the observed speed");

        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
        Assert.That(controller, Is.Not.Null);
        foreach (int layerIndex in new[] { 0, 1, 2 })
        {
            string stateName = layerIndex == 0 ? "Movement" : layerIndex == 1 ? "RightHand-Movement" : "LeftHand-Movement";
            Motion motion = FindState(controller.layers[layerIndex], stateName).motion;
            BlendTree walk = LocomotionChild(motion, 0);
            BlendTree sprint = LocomotionChild(motion, 1);
            Assert.That(sprint.children.Length, Is.EqualTo(walk.children.Length));
            for (int index = 0; index < walk.children.Length; index++)
            {
                float walkStride = Stride(walk.children[index], walkSpeed, walkRate);
                float sprintStride = Stride(sprint.children[index], sprintSpeed, sprintRate);
                Assert.That(sprintStride / walkStride, Is.EqualTo(1f).Within(0.10f), $"layer {layerIndex} child {index}");
            }
        }
    }

    // Ground covered by one loop of a directional clip: speed x loop duration, where the duration is the clip
    // length divided by the Animator playback rate and the blend-tree child time scale.
    private static float Stride(ChildMotion child, float speed, float playbackRate)
    {
        var clip = (AnimationClip)child.motion;
        return speed * clip.length / (playbackRate * child.timeScale);
    }

    [Test]
    public void CharacterController_UsesPlaybackRateOnlyForMovement()
    {
        AnimatorController controller =
            AssetDatabase.LoadAssetAtPath<AnimatorController>(
                AnimatorControllerPath);
        Assert.That(controller, Is.Not.Null);

        AnimatorControllerParameter parameter = controller.parameters.SingleOrDefault(
            candidate => candidate.name == PlaybackParameterName);

        Assert.That(parameter, Is.Not.Null);
        Assert.That(parameter.type, Is.EqualTo(AnimatorControllerParameterType.Float));
        Assert.That(parameter.defaultFloat, Is.EqualTo(1f));

        AnimatorState[] states = controller.layers
            .SelectMany(layer => layer.stateMachine.states)
            .Select(childState => childState.state)
            .ToArray();

        string[] movementStateNames = { "Movement", "RightHand-Movement", "LeftHand-Movement" };
        foreach (string stateName in movementStateNames)
        {
            AnimatorState movementState = states.Single(state => state.name == stateName);
            Assert.That(movementState.speedParameterActive, Is.True);
            Assert.That(movementState.speedParameter, Is.EqualTo(PlaybackParameterName));
        }

        foreach (AnimatorState state in states.Where(state => !movementStateNames.Contains(state.name)))
        {
            Assert.That(
                state.speedParameterActive &&
                state.speedParameter == PlaybackParameterName,
                Is.False,
                $"{state.name} must not use {PlaybackParameterName} as Speed Multiplier.");
        }
    }

    [Test]
    public void CharacterController_HasIndependentBodyAndHandLayers()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
        Assert.That(controller, Is.Not.Null);
        Assert.That(
            controller.layers.Select(layer => layer.name),
            Is.EqualTo(new[] { "Base Layer", "RightHand", "LeftHand" }));

        AssertDirectionalTree(FindState(controller.layers[1], "RightHand-Idle").motion, "RightHand-Idle");
        AssertDirectionalTree(FindState(controller.layers[2], "LeftHand-Idle").motion, "LeftHand-Idle");
        AssertDirectionalTree(
            LocomotionChild(FindState(controller.layers[1], "RightHand-Movement").motion, 0), "RightHand-Walk");
        AssertDirectionalTree(
            LocomotionChild(FindState(controller.layers[1], "RightHand-Movement").motion, 1), "RightHand-Sprint");
        AssertDirectionalTree(
            LocomotionChild(FindState(controller.layers[2], "LeftHand-Movement").motion, 0), "LeftHand-Walk");
        AssertDirectionalTree(
            LocomotionChild(FindState(controller.layers[2], "LeftHand-Movement").motion, 1), "LeftHand-Sprint");
    }

    // Sprint is not a state: every Movement state keeps its transitions and picks the Walk or the
    // Sprint directional tree with one float, so no attack, defend or knockback path changes.
    [Test]
    public void MovementStates_SelectWalkOrSprintWithTheSprintBlendParameter()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
        Assert.That(controller, Is.Not.Null);
        AnimatorControllerParameter parameter = controller.parameters.SingleOrDefault(
            candidate => candidate.name == "SprintBlend");
        Assert.That(parameter, Is.Not.Null);
        Assert.That(parameter.type, Is.EqualTo(AnimatorControllerParameterType.Float));
        Assert.That(parameter.defaultFloat, Is.EqualTo(0f));

        var expected = new[]
        {
            (layer: 0, state: "Movement", walk: "Walk", sprint: "Sprint", folder: ""),
            (layer: 1, state: "RightHand-Movement", walk: "RightHand-Walk", sprint: "RightHand-Sprint", folder: "RightHand/RightHand_"),
            (layer: 2, state: "LeftHand-Movement", walk: "LeftHand-Walk", sprint: "LeftHand-Sprint", folder: "LeftHand/LeftHand_"),
        };
        foreach (var entry in expected)
        {
            Motion motion = FindState(controller.layers[entry.layer], entry.state).motion;
            BlendTree walk = LocomotionChild(motion, 0);
            BlendTree sprint = LocomotionChild(motion, 1);
            Assert.That(walk.name, Is.EqualTo(entry.walk));
            Assert.That(sprint.name, Is.EqualTo(entry.sprint));
            Assert.That(sprint.blendType, Is.EqualTo(walk.blendType));
            Assert.That(sprint.children.Length, Is.EqualTo(walk.children.Length));
            for (int index = 0; index < walk.children.Length; index++)
            {
                AnimationClip walkClip = (AnimationClip)walk.children[index].motion;
                string direction = walkClip.name.Substring(walkClip.name.LastIndexOf('_') + 1);
                AnimationClip sprintClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Player/Sprint/{entry.folder}Sprint_{direction}.anim");
                Assert.That(sprintClip, Is.Not.Null, $"{entry.sprint} {direction}");
                Assert.That(sprint.children[index].motion, Is.SameAs(sprintClip), $"{entry.sprint} child {index}");
                Assert.That(sprint.children[index].position, Is.EqualTo(walk.children[index].position));
                Assert.That(sprint.children[index].threshold, Is.EqualTo(walk.children[index].threshold));
            }
        }
    }

    [TestCase(true, true, 1f)]
    [TestCase(true, false, 0f)]
    [TestCase(false, true, 0f)]
    public void SprintBlend_FollowsTheReplicatedSprintWhileMoving(bool isSprinting, bool isMoving, float expected)
    {
        var gameObject = new GameObject(nameof(SprintBlend_FollowsTheReplicatedSprintWhileMoving));
        try
        {
            Animator animator = gameObject.AddComponent<Animator>();
            animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
            PlayerAnimatorView view = gameObject.AddComponent<PlayerAnimatorView>();
            var state = new Tests.EditMode.Player.Presentation.FakePlayerPresentationState
            {
                IsSprinting = isSprinting,
                IsMoving = isMoving
            };
            view.BindPresentationState(state);
            view.BindMovementState(state);
            typeof(PlayerAnimatorView).GetMethod("RefreshSprintBlend", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, null);

            Assert.That(animator.GetFloat("SprintBlend"), Is.EqualTo(expected));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(gameObject);
        }
    }

    // A Movement state's motion: a 1D tree on SprintBlend whose children are the Walk (0) and Sprint (1) trees.
    private static BlendTree LocomotionChild(Motion motion, int index)
    {
        BlendTree locomotion = motion as BlendTree;
        Assert.That(locomotion, Is.Not.Null);
        Assert.That(locomotion.blendType, Is.EqualTo(BlendTreeType.Simple1D));
        Assert.That(locomotion.blendParameter, Is.EqualTo("SprintBlend"));
        Assert.That(locomotion.children.Length, Is.EqualTo(2));
        Assert.That(locomotion.children[0].threshold, Is.EqualTo(0f));
        Assert.That(locomotion.children[1].threshold, Is.EqualTo(1f));
        BlendTree child = locomotion.children[index].motion as BlendTree;
        Assert.That(child, Is.Not.Null);
        return child;
    }

    [Test]
    public void BodyLocomotionClips_AnimateTheNestedMainHandGrip()
    {
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        string[] states = { "Idle", "Walk", "Sprint" };

        foreach (string state in states)
        {
            foreach (string direction in directions)
            {
                string path = $"Assets/Animations/Player/{state}/{state}_{direction}.anim";
                AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                Assert.That(clip, Is.Not.Null, path);

                EditorCurveBinding[] positionBindings = AnimationUtility.GetCurveBindings(clip)
                    .Where(binding =>
                        binding.type == typeof(Transform) &&
                        binding.propertyName.StartsWith("m_LocalPosition", StringComparison.Ordinal))
                    .ToArray();

                Assert.That(positionBindings, Is.Not.Empty, path);
                Assert.That(positionBindings.Any(binding =>
                    binding.path == "RightHandPivot/RightHand/MainHandGrip"), Is.True, path);
                // Locomotion aligns both grips with their authored hands; WeaponPose may also be keyed.
                Assert.That(
                    positionBindings.All(binding =>
                        binding.path == "RightHandPivot/RightHand/MainHandGrip" ||
                        binding.path == "LeftHandPivot/LeftHand/OffHandGrip" ||
                        binding.path == "WeaponPose"),
                    Is.True,
                    $"{path} must keep the weapon grip aligned with the authored hand pose.");
            }
        }
    }

    [Test]
    public void MagicWandAttackSet_UsesSixDirectionalOneShotClips()
    {
        string[] weapons = { "MagicWand" };

        foreach (string weapon in weapons)
        {
            WeaponDefinition definition = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
                $"Assets/Scriptable Objects/Loot/Definitions/{weapon}WeaponDefinition.asset");
            AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Weapons/{weapon}_Attack.anim");
            Assert.That(definition.Presentation.HasGenericAttack, Is.True, weapon);

            for (int direction = 0; direction < 6; direction++)
            {
                AnimationClip clip = definition.Presentation.GetAttackClip(direction);
                Assert.That(clip, Is.Not.Null);
                Assert.That(clip.isLooping, Is.False, $"{clip.name} must remain one-shot.");
                Assert.That(
                    AnimationUtility.GetCurveBindings(clip).All(binding =>
                        binding.path == "RightHandPivot/RightHand" ||
                        (binding.path == "RightHandPivot/RightHand/MainHandGrip" &&
                         binding.type == typeof(Transform) &&
                         (binding.propertyName == "m_LocalPosition.x" ||
                          binding.propertyName == "m_LocalPosition.y" ||
                          binding.propertyName == "m_LocalPosition.z"))),
                    Is.True,
                    $"{clip.name} must target the restored authored hierarchy.");
                AssertCurveEndpointsEqual(source, clip);
            }
        }
    }

    [Test]
    public void GenericAttack_UsesOnlyConfiguredSwordClipsAndRetiresLegacySword()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
        AnimatorControllerLayer layer = controller.layers.Single(candidate => candidate.name == "RightHand");
        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "ArmingSword-Attack"), Is.False);
        AnimatorState generic = FindState(layer, "Attack");
        Assert.That(generic.tag, Is.EqualTo("Attack"));
        AssertDirectionalTree(generic.motion, "Attack-Directional");
        string[] treeDirections = { "N", "NE", "SE", "S", "SW", "NW" };
        ChildMotion[] children = ((BlendTree)generic.motion).children;
        for (int index = 0; index < children.Length; index++)
        {
            AnimationClip placeholder = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/Attack/GenericAttack_{treeDirections[index]}.anim");
            Assert.That(children[index].motion, Is.SameAs(placeholder));
            Assert.That(placeholder.isLooping, Is.False);
            Assert.That(placeholder.length, Is.GreaterThan(0f));
            Assert.That(AnimationUtility.GetCurveBindings(placeholder), Is.Empty);
        }

        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "LegacySword-Attack"), Is.False);
        AnimatorStateTransition genericRoute = layer.stateMachine.anyStateTransitions.Single(
            transition => transition.destinationState == generic);
        Assert.That(genericRoute.conditions.Any(condition => condition.parameter == "HasGenericAttack" &&
            condition.mode == AnimatorConditionMode.If), Is.True);
        Assert.That(AssetDatabase.LoadAllAssetsAtPath(AnimatorControllerPath).OfType<BlendTree>()
            .Any(tree => tree.name == "LegacySword-Attack-Directional"), Is.False);

        WeaponDefinition zweihander = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/ZweihanderWeaponDefinition.asset");
        Assert.That(zweihander.Presentation.HasGenericAttack, Is.True);
        string[] zweihanderDirections = { "N", "NE", "NW", "S", "SE", "SW" };
        for (int index = 0; index < zweihanderDirections.Length; index++)
        {
            Assert.That(zweihander.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/Zweihander/Zweihander_Attack_{zweihanderDirections[index]}.anim")));
        }

        WeaponDefinition greatHammer = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/GreatHammerWeaponDefinition.asset");
        Assert.That(greatHammer.Presentation.HasGenericAttack, Is.True);
        for (int index = 0; index < zweihanderDirections.Length; index++)
        {
            Assert.That(greatHammer.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/GreatHammer/GreatHammer_Attack_{zweihanderDirections[index]}.anim")));
        }

        WeaponDefinition magicStaff = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/MagicStaffWeaponDefinition.asset");
        Assert.That(magicStaff.Presentation.HasGenericAttack, Is.True);
        for (int index = 0; index < zweihanderDirections.Length; index++)
        {
            Assert.That(magicStaff.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/MagicStaff/MagicStaff_Attack_{zweihanderDirections[index]}.anim")));
        }

        foreach (string bowName in new[] { "LongBow", "CompoundBow", "LightCrossbow" })
        {
            WeaponDefinition bow = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
                $"Assets/Scriptable Objects/Loot/Definitions/{bowName}WeaponDefinition.asset");
            Assert.That(bow.Presentation.HasGenericAttack, Is.True, bowName);
            for (int index = 0; index < zweihanderDirections.Length; index++)
            {
                Assert.That(bow.Presentation.GetAttackClip(index), Is.SameAs(
                    AssetDatabase.LoadAssetAtPath<AnimationClip>(
                        $"Assets/Animations/Weapons/Directional/{bowName}/{bowName}_Attack_{zweihanderDirections[index]}.anim")),
                    bowName);
            }
        }

        WeaponDefinition sword = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/ArmingSwordWeaponDefinition.asset");
        Assert.That(sword.Presentation.HasGenericAttack, Is.True);
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        for (int index = 0; index < directions.Length; index++)
        {
            Assert.That(sword.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/ArmingSword/ArmingSword_Attack_{directions[index]}.anim")));
        }

        WeaponDefinition rapier = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/RapierWeaponDefinition.asset");
        Assert.That(rapier.Presentation.HasGenericAttack, Is.True);
        for (int index = 0; index < directions.Length; index++)
        {
            Assert.That(rapier.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/Rapier/Rapier_Attack_{directions[index]}.anim")));
        }
        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "Rapier-Attack"), Is.False);

        WeaponDefinition rondel = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/RondelDaggerWeaponDefinition.asset");
        Assert.That(rondel.Presentation.HasGenericAttack, Is.True);
        for (int index = 0; index < directions.Length; index++)
        {
            Assert.That(rondel.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/RondelDagger/RondelDagger_Attack_{directions[index]}.anim")));
        }
        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "RondelDagger-Attack"), Is.False);
        WeaponDefinition wand = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/MagicWandWeaponDefinition.asset");
        Assert.That(wand.Presentation.HasGenericAttack, Is.True);
        for (int index = 0; index < directions.Length; index++)
            Assert.That(wand.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/MagicWand/MagicWand_Attack_{directions[index]}.anim")));
        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "MagicWand-Attack"), Is.False);
        WeaponDefinition magicSword = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/MagicSwordWeaponDefinition.asset");
        Assert.That(magicSword.Presentation.HasGenericAttack, Is.True);
        for (int index = 0; index < directions.Length; index++)
            Assert.That(magicSword.Presentation.GetAttackClip(index), Is.SameAs(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/MagicSword/MagicSword_Attack_{directions[index]}.anim")));
        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "MagicSword-Attack"), Is.False);
        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "LegacyRanged-Attack"), Is.False);
        Assert.That(AssetDatabase.LoadAllAssetsAtPath(AnimatorControllerPath).OfType<BlendTree>()
            .Any(tree => tree.name == "LegacyRanged-Attack-Directional"), Is.False);
        WeaponDefinition cinquedea = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/MagicCinquedeaWeaponDefinition.asset");
        Assert.That(cinquedea.Presentation.HasGenericAttack, Is.True);
        for (int index = 0; index < directions.Length; index++)
        {
            Assert.That(cinquedea.Presentation.GetAttackClip(index),
                Is.SameAs(rondel.Presentation.GetAttackClip(index)), directions[index]);
        }
        Assert.That(layer.stateMachine.states.Any(child => child.state.name == "LegacyDagger-Attack"), Is.False);
        Assert.That(AssetDatabase.LoadAllAssetsAtPath(AnimatorControllerPath).OfType<BlendTree>()
            .Any(tree => tree.name == "RondelDagger-Attack-Directional" ||
                tree.name == "LegacyDagger-Attack-Directional"), Is.False);
    }

    [TestCase("arming_sword")]
    [TestCase("rapier")]
    [TestCase("rondel_dagger")]
    [TestCase("magic_sword")]
    [TestCase("long_sword")]
    [TestCase("zweihander")]
    [TestCase("great_hammer")]
    [TestCase("magic_cinquedea")]
    [TestCase("magic_wand")]
    [TestCase("magic_staff")]
    [TestCase("long_bow")]
    [TestCase("compound_bow")]
    [TestCase("light_crossbow")]
    [TestCase("spell_book")]
    public void ConfirmedCatalogIdentity_UsesItsOwnGenericAnimation(string lootId)
    {
        LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        Assert.That(catalog, Is.Not.Null);
        Assert.That(catalog.TryGetIndex(new LootId(lootId), out int index), Is.True);

        var gameObject = new GameObject(nameof(ConfirmedCatalogIdentity_UsesItsOwnGenericAnimation));
        try
        {
            Animator animator = gameObject.AddComponent<Animator>();
            animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
            PlayerWeaponEquipmentNetworkController equipment =
                gameObject.AddComponent<PlayerWeaponEquipmentNetworkController>();
            typeof(PlayerWeaponEquipmentNetworkController).GetField("_lootCatalog",
                BindingFlags.Instance | BindingFlags.NonPublic).SetValue(equipment, catalog);
            Assert.That(equipment.TryGetWeaponByCatalogIndexPlusOne(index + 1, out LootDefinition definition), Is.True);
            Assert.That(definition.Id, Is.EqualTo(lootId));
            Assert.That(equipment.TryGetWeaponByCatalogIndexPlusOne(0, out _), Is.False);

            PlayerAnimatorView view = gameObject.AddComponent<PlayerAnimatorView>();
            typeof(PlayerAnimatorView).GetField("_confirmedAttackWeapon",
                BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, definition);
            typeof(PlayerAnimatorView).GetField("_attackWeaponPinned",
                BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, true);
            MethodInfo refresh = typeof(PlayerAnimatorView).GetMethod("RefreshAttackAnimation",
                BindingFlags.Instance | BindingFlags.NonPublic);
            refresh.Invoke(view, null);

            Assert.That(animator.GetBool("HasGenericAttack"), Is.True);
            AnimationClip placeholder = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                "Assets/Animations/Player/Attack/GenericAttack_S.anim");
            AnimatorOverrideController overrides = animator.runtimeAnimatorController as AnimatorOverrideController;
            Assert.That(overrides, Is.Not.Null);
            Assert.That(overrides[placeholder], Is.SameAs(definition.WeaponDefinition.Presentation.GetAttackClip(3)));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(gameObject);
        }
    }

    [Test]
    public void GenericAttack_OverridesOnlyPlaceholderSlotsAndRevertsOnUnequip()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
        WeaponDefinition sword = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/ArmingSwordWeaponDefinition.asset");
        var gameObject = new GameObject(nameof(GenericAttack_OverridesOnlyPlaceholderSlotsAndRevertsOnUnequip));
        Animator animator = gameObject.AddComponent<Animator>();
        animator.runtimeAnimatorController = controller;
        PlayerAnimatorView view = gameObject.AddComponent<PlayerAnimatorView>();
        MethodInfo refresh = typeof(PlayerAnimatorView).GetMethod("RefreshAttackOverrides",
            BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            Assert.That(refresh, Is.Not.Null);
            refresh.Invoke(view, new object[] { sword });
            AnimatorOverrideController overrides = animator.runtimeAnimatorController as AnimatorOverrideController;
            Assert.That(overrides, Is.Not.Null);
            refresh.Invoke(view, new object[] { sword });
            Assert.That(animator.runtimeAnimatorController, Is.SameAs(overrides));
            string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
            foreach (string direction in directions)
            {
                AnimationClip placeholder = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Player/Attack/GenericAttack_{direction}.anim");
                AnimationClip configured = sword.Presentation.GetAttackClip(Array.IndexOf(directions, direction));
                Assert.That(overrides[placeholder], Is.SameAs(configured));
            }
            AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                "Assets/Animations/Player/Idle/Idle_S.anim");
            Assert.That(overrides[idle], Is.SameAs(idle));

            refresh.Invoke(view, new object[] { null });
            Assert.That(animator.runtimeAnimatorController, Is.SameAs(overrides));
            foreach (string direction in directions)
            {
                AnimationClip placeholder = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Player/Attack/GenericAttack_{direction}.anim");
                Assert.That(overrides[placeholder], Is.SameAs(placeholder));
            }
            refresh.Invoke(view, new object[] { sword });
            Assert.That(animator.runtimeAnimatorController, Is.SameAs(overrides));
            foreach (string direction in directions)
            {
                AnimationClip placeholder = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Player/Attack/GenericAttack_{direction}.anim");
                Assert.That(overrides[placeholder], Is.SameAs(
                    sword.Presentation.GetAttackClip(Array.IndexOf(directions, direction))));
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(gameObject);
        }
    }

    [Test]
    public void GenericAttack_ReassigningSetUpdatesSixOverridesWithoutControllerChange()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AnimatorControllerPath);
        WeaponDefinition sword = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/ArmingSwordWeaponDefinition.asset"));
        DirectionalAttackAnimationSet rapier = AssetDatabase.LoadAssetAtPath<DirectionalAttackAnimationSet>(
            "Assets/Scriptable Objects/Loot/AttackAnimationSets/Rapier.asset");
        GameObject gameObject = new GameObject(nameof(GenericAttack_ReassigningSetUpdatesSixOverridesWithoutControllerChange));
        try
        {
            Animator animator = gameObject.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            PlayerAnimatorView view = gameObject.AddComponent<PlayerAnimatorView>();
            MethodInfo refresh = typeof(PlayerAnimatorView).GetMethod("RefreshAttackOverrides",
                BindingFlags.Instance | BindingFlags.NonPublic);
            refresh.Invoke(view, new object[] { sword });
            AnimatorOverrideController overrides = animator.runtimeAnimatorController as AnimatorOverrideController;
            Assert.That(overrides, Is.Not.Null);
            SerializedObject serialized = new SerializedObject(sword);
            SerializedProperty set = serialized.FindProperty("_presentation._attackAnimationSet");
            UnityEngine.Object original = set.objectReferenceValue;
            try
            {
                set.objectReferenceValue = rapier;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                refresh.Invoke(view, new object[] { sword });
                Assert.That(animator.runtimeAnimatorController, Is.SameAs(overrides));
                string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
                for (int index = 0; index < directions.Length; index++)
                {
                    AnimationClip placeholder = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                        $"Assets/Animations/Player/Attack/GenericAttack_{directions[index]}.anim");
                    Assert.That(overrides[placeholder], Is.SameAs(rapier.GetAttackClip(index)));
                }
                Assert.That(overrides.runtimeAnimatorController, Is.SameAs(controller));
            }
            finally
            {
                set.objectReferenceValue = original;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(gameObject);
            UnityEngine.Object.DestroyImmediate(sword);
        }
    }

    [Test]
    public void DirectionalSouthClips_PreserveJuanAuthoredCurves()
    {
        // ArmingSword is excluded: slash weapons bake the canonical body-frame arc (see
        // CanonicalSlashGeneratorTests); its authored source clip only drives timing.
        string[] weapons = { "Rapier", "RondelDagger", "MagicWand" };
        foreach (string weapon in weapons)
        {
            AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Weapons/{weapon}_Attack.anim");
            AnimationClip south = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Weapons/Directional/{weapon}/{weapon}_Attack_S.anim");
            Assert.That(source, Is.Not.Null);
            Assert.That(south, Is.Not.Null);
            if (weapon == "Rapier" || weapon == "RondelDagger" || weapon == "MagicWand")
            {
                AssertCurvesEqual(source, south, allowSouthGrip: true);
            }
            else
            {
                AssertCurvesEqual(source, south);
            }
        }
    }

    [Test]
    public void DirectionalAttackRotations_PreserveTheSourceSwingAcrossAllFacings()
    {
        // Slash weapons (ArmingSword) follow the canonical arc instead of the authored swing.
        string[] weapons = { "Rapier", "RondelDagger", "MagicWand" };
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };

        foreach (string weapon in weapons)
        {
            AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Weapons/{weapon}_Attack.anim");
            EditorCurveBinding sourceRotationBinding = AnimationUtility.GetCurveBindings(source)
                .Single(binding => binding.propertyName == "localEulerAnglesRaw.z");
            Keyframe[] sourceKeys = AnimationUtility.GetEditorCurve(source, sourceRotationBinding).keys;

            foreach (string direction in directions)
            {
                AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/{weapon}/{weapon}_Attack_{direction}.anim");
                EditorCurveBinding rotationBinding = AnimationUtility.GetCurveBindings(clip)
                    .Single(binding => binding.propertyName == "localEulerAnglesRaw.z");
                Keyframe[] keys = AnimationUtility.GetEditorCurve(clip, rotationBinding).keys;
                Assert.That(keys, Has.Length.EqualTo(sourceKeys.Length), clip.name);
                for (int index = 0; index < keys.Length; index++)
                {
                    Assert.That(keys[index].time, Is.EqualTo(sourceKeys[index].time), clip.name);
                    Assert.That(
                        keys[index].value,
                        Is.EqualTo(sourceKeys[index].value).Within(0.0001f),
                        $"{clip.name} rotation key {index}");
                }
            }
        }
    }

    [Test]
    public void DirectionalAttackClips_KeepTheDirectionalIdleGripPose()
    {
        string[] weapons = { "ArmingSword", "Rapier", "RondelDagger", "MagicWand" };
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        const string gripPath = "RightHandPivot/RightHand/MainHandGrip";
        string[] positionProperties =
        {
            "m_LocalPosition.x",
            "m_LocalPosition.y",
            "m_LocalPosition.z"
        };

        foreach (string direction in directions)
        {
            AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/Idle/Idle_{direction}.anim");

            foreach (string property in positionProperties)
            {
                EditorCurveBinding idleBinding = AnimationUtility.GetCurveBindings(idle)
                    .Single(binding => binding.path == gripPath && binding.propertyName == property);
                float expected = AnimationUtility.GetEditorCurve(idle, idleBinding).Evaluate(0f);

                foreach (string weapon in weapons)
                {
                    AnimationClip attack = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                        $"Assets/Animations/Weapons/Directional/{weapon}/{weapon}_Attack_{direction}.anim");
                    Assert.That(attack, Is.Not.Null, $"{weapon}/{direction}: missing directional attack asset");
                    EditorCurveBinding[] gripBindings = AnimationUtility.GetCurveBindings(attack)
                        .Where(binding => binding.path == gripPath &&
                            binding.type == typeof(Transform) && binding.propertyName == property)
                        .ToArray();
                    Assert.That(gripBindings, Has.Length.EqualTo(1),
                        $"{weapon}/{direction}: expected one {gripPath}/{property} binding in {attack.name}; found: " +
                        string.Join(", ", AnimationUtility.GetCurveBindings(attack)
                            .Select(binding => $"{binding.path}/{binding.propertyName}")));
                    AnimationCurve curve = AnimationUtility.GetEditorCurve(attack, gripBindings[0]);

                    Assert.That(curve.Evaluate(0f), Is.EqualTo(expected).Within(0.0001f), attack.name);
                    Assert.That(curve.Evaluate(attack.length), Is.EqualTo(expected).Within(0.0001f), attack.name);
                }
            }
        }
    }

    [Test]
    public void DirectionalAttackClips_KeepTheDirectionalRightHandSprite()
    {
        string[] weapons = { "ArmingSword", "Rapier", "RondelDagger", "MagicWand" };
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        const string handPath = "RightHandPivot/RightHand";

        foreach (string direction in directions)
        {
            AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/Idle/RightHand/RightHand_Idle_{direction}.anim");
            EditorCurveBinding idleBinding = AnimationUtility.GetObjectReferenceCurveBindings(idle)
                .Single(binding => binding.path == handPath && binding.propertyName == "m_Sprite");
            UnityEngine.Object expected =
                AnimationUtility.GetObjectReferenceCurve(idle, idleBinding)[0].value;

            foreach (string weapon in weapons)
            {
                AnimationClip attack = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/{weapon}/{weapon}_Attack_{direction}.anim");
                EditorCurveBinding attackBinding =
                    AnimationUtility.GetObjectReferenceCurveBindings(attack)
                        .Single(binding => binding.path == handPath && binding.propertyName == "m_Sprite");
                ObjectReferenceKeyframe[] keys =
                    AnimationUtility.GetObjectReferenceCurve(attack, attackBinding);

                Assert.That(keys, Has.Length.EqualTo(1), attack.name);
                Assert.That(keys[0].time, Is.Zero, attack.name);
                Assert.That(keys[0].value, Is.SameAs(expected), attack.name);
            }
        }
    }

    [Test]
    public void DirectionalAttackClips_SortRightHandBehindBodyForEveryNorthDirection()
    {
        string[] weapons = { "ArmingSword", "Rapier", "RondelDagger", "MagicWand" };
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        const string handPath = "RightHandPivot/RightHand";
        const string sortingOrderProperty = "m_SortingOrder";
        const float expectedBackOrder = -2f;

        foreach (string weapon in weapons)
        {
            foreach (string direction in directions)
            {
                AnimationClip attack = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                    $"Assets/Animations/Weapons/Directional/{weapon}/{weapon}_Attack_{direction}.anim");
                EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(attack)
                    .Where(binding =>
                        binding.path == handPath &&
                        binding.propertyName == sortingOrderProperty)
                    .ToArray();

                bool shouldRenderBehindBody =
                    direction == "N" || direction == "NE" || direction == "NW";
                Assert.That(
                    bindings.Length,
                    Is.EqualTo(shouldRenderBehindBody ? 1 : 0),
                    attack.name);

                if (!shouldRenderBehindBody)
                {
                    continue;
                }

                AnimationCurve curve = AnimationUtility.GetEditorCurve(attack, bindings[0]);
                Assert.That(curve.Evaluate(0f), Is.EqualTo(expectedBackOrder), attack.name);
                Assert.That(curve.Evaluate(attack.length), Is.EqualTo(expectedBackOrder), attack.name);
            }
        }
    }

    [Test]
    public void NorthWestIdleClip_SortsRightHandBehindBody()
    {
        const string clipPath =
            "Assets/Animations/Player/Idle/RightHand/RightHand_Idle_NW.anim";
        const string handPath = "RightHandPivot/RightHand";
        const string sortingOrderProperty = "m_SortingOrder";
        const float expectedBackOrder = -2f;

        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
        Assert.That(clip, Is.Not.Null);
        EditorCurveBinding binding = AnimationUtility.GetCurveBindings(clip)
            .Single(candidate =>
                candidate.path == handPath &&
                candidate.propertyName == sortingOrderProperty);
        AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);

        Assert.That(curve.Evaluate(0f), Is.EqualTo(expectedBackOrder));
        Assert.That(curve.Evaluate(clip.length), Is.EqualTo(expectedBackOrder));
    }

    [Test]
    public void NetworkPlayer_RestoresHandPivotsAndExplicitMovementSource()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NetworkPlayerPath);
        PlayerAnimatorView animatorView = prefab.GetComponentInChildren<PlayerAnimatorView>(true);
        PlayerMovementNetworkController movement = prefab.GetComponent<PlayerMovementNetworkController>();
        Transform visualRoot = animatorView.transform;

        Assert.That(visualRoot.Find("RightHandPivot/RightHand/MainHandGrip"), Is.Not.Null);
        Assert.That(visualRoot.Find("LeftHandPivot/LeftHand/OffHandGrip"), Is.Not.Null);

        SerializedProperty source = new SerializedObject(animatorView).FindProperty("_movementControllerSource");
        Assert.That(source.objectReferenceValue, Is.SameAs(movement));
    }

    [Test]
    public void AttackFacing_PreservesPlayerLocomotion()
    {
        PropertyInfo property = typeof(PlayerAnimatorView).GetProperty(
            "StopsLocomotionDuringTemporalFacing",
            BindingFlags.Instance | BindingFlags.NonPublic);
        GameObject gameObject = new GameObject(nameof(AttackFacing_PreservesPlayerLocomotion));
        PlayerAnimatorView animatorView = gameObject.AddComponent<PlayerAnimatorView>();

        try
        {
            Assert.That(property, Is.Not.Null);
            Assert.That(property.GetValue(animatorView), Is.False);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(gameObject);
        }
    }

    [Test]
    public void CharacterController_RuntimeDrivesIdleAndMovementAwayFromPrefabPose()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NetworkPlayerPath);
        GameObject instance = PrefabUtility.InstantiatePrefab(prefab) as GameObject;

        try
        {
            Animator animator = instance.GetComponentInChildren<Animator>(true);
            SpriteRenderer body = animator.transform.Find("Body").GetComponent<SpriteRenderer>();
            Sprite prefabPose = body.sprite;

            animator.Rebind();
            animator.SetFloat("MoveX", 0f);
            animator.SetFloat("MoveY", -1f);
            animator.SetBool("IsMoving", false);
            animator.Update(0.1f);

            Assert.That(
                animator.GetCurrentAnimatorStateInfo(0).IsName("Idle"),
                Is.True);
            Assert.That(body.sprite, Is.Not.Null);
            Assert.That(body.sprite, Is.Not.SameAs(prefabPose));

            animator.SetBool("IsMoving", true);
            animator.Update(0.1f);
            animator.Update(0.1f);

            Assert.That(
                animator.GetCurrentAnimatorStateInfo(0).IsName("Movement"),
                Is.True);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(instance);
        }
    }

    private static float CalculatePlaybackRate(
        Vector2 previousPosition,
        Vector2 currentPosition,
        float deltaTime,
        float referenceMovementSpeed)
    {
        Assert.That(CalculatePlaybackRateMethod, Is.Not.Null);

        return (float)CalculatePlaybackRateMethod.Invoke(
            null,
            new object[]
            {
                previousPosition,
                currentPosition,
                deltaTime,
                referenceMovementSpeed
            });
    }

    private static AnimatorState FindState(AnimatorControllerLayer layer, string stateName)
    {
        AnimatorState state = layer.stateMachine.states
            .Select(child => child.state)
            .SingleOrDefault(candidate => candidate.name == stateName);
        Assert.That(state, Is.Not.Null, $"Missing state '{stateName}' on layer '{layer.name}'.");
        return state;
    }

    private static void AssertDirectionalTree(Motion motion, string expectedName)
    {
        BlendTree tree = motion as BlendTree;
        Assert.That(tree, Is.Not.Null);
        Assert.That(tree.name, Is.EqualTo(expectedName));
        Assert.That(tree.blendType, Is.EqualTo(BlendTreeType.FreeformDirectional2D));
        Assert.That(tree.blendParameter, Is.EqualTo("MoveX"));
        Assert.That(tree.blendParameterY, Is.EqualTo("MoveY"));
        Assert.That(tree.children.Length, Is.EqualTo(6));
        for (int index = 0; index < DirectionPositions.Length; index++)
        {
            Assert.That(tree.children[index].position.x, Is.EqualTo(DirectionPositions[index].x).Within(0.001f));
            Assert.That(tree.children[index].position.y, Is.EqualTo(DirectionPositions[index].y).Within(0.001f));
        }
    }

    private static void AssertCurvesEqual(AnimationClip expected, AnimationClip actual, bool allowSouthGrip = false)
    {
        EditorCurveBinding[] expectedBindings = AnimationUtility.GetCurveBindings(expected);
        EditorCurveBinding[] actualBindings = AnimationUtility.GetCurveBindings(actual);
        if (!allowSouthGrip)
        {
            Assert.That(actualBindings, Is.EqualTo(expectedBindings));
        }

        foreach (EditorCurveBinding binding in expectedBindings)
        {
            Keyframe[] expectedKeys = AnimationUtility.GetEditorCurve(expected, binding).keys;
            Keyframe[] actualKeys = AnimationUtility.GetEditorCurve(actual, binding).keys;
            Assert.That(actualKeys.Length, Is.EqualTo(expectedKeys.Length), binding.propertyName);
            for (int index = 0; index < expectedKeys.Length; index++)
            {
                Assert.That(actualKeys[index].time, Is.EqualTo(expectedKeys[index].time), binding.propertyName);
                Assert.That(actualKeys[index].value, Is.EqualTo(expectedKeys[index].value), binding.propertyName);
                Assert.That(actualKeys[index].inTangent, Is.EqualTo(expectedKeys[index].inTangent), binding.propertyName);
                Assert.That(actualKeys[index].outTangent, Is.EqualTo(expectedKeys[index].outTangent), binding.propertyName);
                Assert.That(actualKeys[index].inWeight, Is.EqualTo(expectedKeys[index].inWeight), binding.propertyName);
                Assert.That(actualKeys[index].outWeight, Is.EqualTo(expectedKeys[index].outWeight), binding.propertyName);
                Assert.That(actualKeys[index].weightedMode, Is.EqualTo(expectedKeys[index].weightedMode), binding.propertyName);
            }
        }
    }

    private static void AssertCurveEndpointsEqual(AnimationClip expected, AnimationClip actual)
    {
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(expected))
        {
            Keyframe[] expectedKeys = AnimationUtility.GetEditorCurve(expected, binding).keys;
            Keyframe[] actualKeys = AnimationUtility.GetEditorCurve(actual, binding).keys;
            Assert.That(actualKeys[0].value, Is.EqualTo(expectedKeys[0].value).Within(0.0001f), $"{actual.name} start {binding.propertyName}");
            Assert.That(actualKeys[actualKeys.Length - 1].value, Is.EqualTo(expectedKeys[expectedKeys.Length - 1].value).Within(0.0001f), $"{actual.name} end {binding.propertyName}");
        }
    }

    private static float SamplePlaybackRate(
        PlayerAnimatorView animatorView,
        Vector2 currentPosition,
        float deltaTime)
    {
        Assert.That(SamplePlaybackRateMethod, Is.Not.Null);

        return (float)SamplePlaybackRateMethod.Invoke(
            animatorView,
            new object[] { currentPosition, deltaTime });
    }
}

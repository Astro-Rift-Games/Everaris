#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Explicit, idempotent Editor authoring for the potion Drink presentation: six directional clips that raise only
/// the main hand, the code-driven Consume state on the RightHand layer and the potion definitions that opt in.
/// Never runs at runtime.
/// </summary>
public static class ConsumableDrinkComposition
{
    private const string ControllerPath = "Assets/Animations/Player/Character.controller";
    private const string ClipFolder = "Assets/Animations/Player/Consume";
    private const string IdleFolder = "Assets/Animations/Player/Idle";
    private const string MainHand = "RightHandPivot/RightHand";
    private const string MainHandGrip = MainHand + "/MainHandGrip";
    private const string MainHandLayer = "RightHand";
    private const string ConsumeState = "Consume";
    private const float Pixel = 1f / 16f;
    // The mouth sits at the head's base (y = 0 on the 16 PPU rig); the hand also tucks towards the body's centre.
    private const float MouthHeight = 0f;
    private const float TowardsCentre = 0.6f;
    private static readonly string[] Directions = { "N", "NE", "NW", "S", "SE", "SW" };

    private static readonly string[] PotionDefinitions =
    {
        "Assets/Scriptable Objects/HealthConsumableDefinition.asset",
        "Assets/Scriptable Objects/ManaPotionDefinition.asset",
    };

    [MenuItem("Grimhold/Author consumable drink animation")]
    public static void Apply()
    {
        if (!AssetDatabase.IsValidFolder(ClipFolder))
            AssetDatabase.CreateFolder("Assets/Animations/Player", "Consume");

        AnimationClip[] clips = Directions.Select(AuthorClip).ToArray();
        AuthorConsumeState(clips);
        foreach (string definition in PotionDefinitions)
            AuthorPotion(definition);
        Debug.Log("CONSUMABLE_DRINK_COMPOSITION_COMPLETE");
    }

    private static AnimationClip AuthorClip(string direction)
    {
        string path = $"{ClipFolder}/Consume_Drink_{direction}.anim";
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null)
        {
            clip = new AnimationClip { name = $"Consume_Drink_{direction}" };
            AssetDatabase.CreateAsset(clip, path);
        }
        clip.ClearCurves();
        clip.frameRate = 16f;

        // Keep the direction's resting hand sprite and sorting, as the idle hand clip it replaces does.
        AnimationClip idleHand = Load<AnimationClip>($"{IdleFolder}/RightHand/RightHand_Idle_{direction}.anim");
        foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(idleHand))
        {
            ObjectReferenceKeyframe rest = AnimationUtility.GetObjectReferenceCurve(idleHand, binding)[0];
            AnimationUtility.SetObjectReferenceCurve(clip, binding, new[] { new ObjectReferenceKeyframe { time = 0f, value = rest.value } });
        }
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(idleHand))
        {
            float rest = AnimationUtility.GetEditorCurve(idleHand, binding).Evaluate(0f);
            AnimationUtility.SetEditorCurve(clip, binding, Constant(rest));
        }

        Vector2 mouth = MouthReach(direction);
        AnimationUtility.SetEditorCurve(clip, Position("x"), Drink(0f, mouth.x, 0f));
        AnimationUtility.SetEditorCurve(clip, Position("y"), Drink(0f, mouth.y, Pixel));

        AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = false;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        EditorUtility.SetDirty(clip);
        AssetDatabase.SaveAssetIfDirty(clip);
        return clip;
    }

    // Offset that brings the resting grip (where the potion hangs) to the mouth, snapped to the pixel grid.
    private static Vector2 MouthReach(string direction)
    {
        AnimationClip body = Load<AnimationClip>($"{IdleFolder}/Idle_{direction}.anim");
        float gripX = AnimationUtility.GetEditorCurve(body,
            EditorCurveBinding.FloatCurve(MainHandGrip, typeof(Transform), "m_LocalPosition.x")).Evaluate(0f);
        float gripY = AnimationUtility.GetEditorCurve(body,
            EditorCurveBinding.FloatCurve(MainHandGrip, typeof(Transform), "m_LocalPosition.y")).Evaluate(0f);
        float x = Snap(-gripX * TowardsCentre);
        float y = Mathf.Max(2f * Pixel, Snap(MouthHeight - gripY));
        return new Vector2(x, y);
    }

    // Rest, raise to the mouth, a one-pixel sip lift that returns to the same mouth pose, lower to rest.
    private static AnimationCurve Drink(float rest, float mouth, float sipLift)
    {
        float sipMiddle = (ConsumableUseAnimationTiming.RaiseEndSeconds + ConsumableUseAnimationTiming.LowerStartSeconds) * 0.5f;
        var curve = new AnimationCurve(
            new Keyframe(0f, rest),
            new Keyframe(ConsumableUseAnimationTiming.RaiseEndSeconds, mouth),
            new Keyframe(sipMiddle, mouth + sipLift),
            new Keyframe(ConsumableUseAnimationTiming.LowerStartSeconds, mouth),
            new Keyframe(ConsumableUseAnimationTiming.ClipLengthSeconds, rest));
        for (int i = 0; i < curve.length; i++)
        {
            AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
            AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
        }
        return curve;
    }

    private static void AuthorConsumeState(AnimationClip[] clips)
    {
        var controller = Load<AnimatorController>(ControllerPath);
        AnimatorStateMachine machine = controller.layers.Single(layer => layer.name == MainHandLayer).stateMachine;
        AnimatorState idle = machine.states.Select(child => child.state).Single(state => state.name == "RightHand-Idle");
        var idleTree = (BlendTree)idle.motion;

        AnimatorState consume = machine.states.Select(child => child.state).SingleOrDefault(state => state.name == ConsumeState)
            ?? machine.AddState(ConsumeState, new Vector3(250f, 300f, 0f));
        var tree = consume.motion as BlendTree;
        if (tree == null)
        {
            tree = new BlendTree { name = ConsumeState, hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(tree, controller);
        }
        tree.blendType = BlendTreeType.FreeformDirectional2D;
        tree.blendParameter = "MoveX";
        tree.blendParameterY = "MoveY";
        tree.useAutomaticThresholds = false;
        tree.children = idleTree.children.Select(locomotion =>
        {
            string direction = locomotion.motion.name.Substring(locomotion.motion.name.LastIndexOf('_') + 1);
            AnimationClip clip = clips[Array.IndexOf(Directions, direction)];
            return new ChildMotion { motion = clip, position = locomotion.position, timeScale = 1f };
        }).ToArray();

        consume.motion = tree;
        consume.tag = ConsumeState;
        consume.writeDefaultValues = idle.writeDefaultValues;
        consume.transitions = Array.Empty<AnimatorStateTransition>();
        EditorUtility.SetDirty(tree);
        EditorUtility.SetDirty(consume);
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssetIfDirty(controller);
    }

    private static void AuthorPotion(string definitionPath)
    {
        var definition = Load<ConsumableDefinition>(definitionPath);
        var serialized = new SerializedObject(definition);
        serialized.FindProperty("_useAnimation").enumValueIndex = (int)ConsumableUseAnimation.Drink;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssetIfDirty(definition);
    }

    private static EditorCurveBinding Position(string axis) =>
        EditorCurveBinding.FloatCurve(MainHand, typeof(Transform), "m_LocalPosition." + axis);

    private static AnimationCurve Constant(float value) =>
        new AnimationCurve(new Keyframe(0f, value), new Keyframe(ConsumableUseAnimationTiming.ClipLengthSeconds, value));

    private static float Snap(float value) => Mathf.Round(value / Pixel) * Pixel;

    private static T Load<T>(string path) where T : UnityEngine.Object
    {
        var asset = AssetDatabase.LoadAssetAtPath<T>(path);
        if (asset == null) throw new InvalidOperationException($"Missing {typeof(T).Name} at {path}.");
        return asset;
    }
}
#endif

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Builds the Downed clips from the imported sheets and adds their states to the player controller. Each motion has one body
/// clip and one clip per hand for the six facings, like the vertical-state clips. Sets are never keyed: the armor presenter
/// resolves them from the base sprites. The clips carry no grip keys because held weapons are hidden while Downed.
/// <c>PlayerAnimatorView</c> seeks Enter, Idle and Recover on the three layers; the transitions built here only leave a
/// finished clip and follow <c>IsMoving</c>. Re-running rewrites the same assets in place.
/// </summary>
public static class DownedAnimationBuilder
{
    private const string ClipFolder = "Assets/Animations/Player";
    private const string CharacterArtFolder = "Assets/Art/Character";
    private const string ControllerPath = ClipFolder + "/Character.controller";
    private const string LeftHandPath = "LeftHandPivot/LeftHand";
    private const string RightHandPath = "RightHandPivot/RightHand";

    // Every frame time of the art (100, 150 and 200 ms) falls on this grid.
    private const float SamplesPerSecond = 20f;

    // Approved layer order (Legs, Body, LeftHand, Head, RightHand) on the prefab's depths.
    private const int LeftHandOrder = 4;
    private const int RightHandOrder = 30;

    private static readonly string[] Facings = { "N", "NE", "NW", "S", "SE", "SW" };

    // StanceFrame is the frame that is the shipped Idle stance: it takes Idle's hand depth so the hand-off changes no pixel.
    private static readonly MotionSpec[] Motions =
    {
        new("Downed_Enter", "Downed-Enter", 8, 2, false, 0),
        new("Downed_Idle", "Downed-Idle", 6, 4, true, -1),
        new("Downed_Move", "Downed-Move", 8, 3, true, -1),
        new("Downed_Recover", "Downed-Recover", 5, 2, false, 4)
    };

    [MenuItem("Tools/Animations/Build Downed Clips And States")]
    private static void BuildFromMenu() => BuildAll();

    public static void BuildAll()
    {
        foreach (MotionSpec motion in Motions)
        {
            EnsureFolder(ClipFolder, motion.Name);
            EnsureFolder($"{ClipFolder}/{motion.Name}", "LeftHand");
            EnsureFolder($"{ClipFolder}/{motion.Name}", "RightHand");
            foreach (string facing in Facings)
            {
                BuildClip(motion, facing, ClipPath(motion.Name, "", facing),
                    ("Legs", "Legs"), ("Body", "Body"), ("Head", "Head"),
                    (LeftHandPath, "LeftHand"), (RightHandPath, "RightHand"));
                BuildClip(motion, facing, ClipPath(motion.Name, "LeftHand", facing), (LeftHandPath, "LeftHand"));
                BuildClip(motion, facing, ClipPath(motion.Name, "RightHand", facing), (RightHandPath, "RightHand"));
            }
        }

        BuildStates();
        AssetDatabase.SaveAssets();
    }

    private static void BuildClip(MotionSpec motion, string facing, string path, params (string Path, string Module)[] parts)
    {
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null)
        {
            clip = new AnimationClip();
            AssetDatabase.CreateAsset(clip, path);
        }
        else
        {
            clip.ClearCurves();
        }

        clip.frameRate = SamplesPerSecond;
        AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.startTime = 0f;
        settings.stopTime = motion.Length;
        settings.loopTime = motion.Loops;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        foreach ((string rendererPath, string module) in parts)
        {
            KeySprites(clip, rendererPath, module, motion, facing);
            if (module.EndsWith("Hand", StringComparison.Ordinal))
            {
                KeySorting(clip, rendererPath, module == "LeftHand", motion, facing);
            }
        }

        EditorUtility.SetDirty(clip);
    }

    private static void KeySprites(AnimationClip clip, string path, string module, MotionSpec motion, string facing)
    {
        string stem = $"Player-{module}-{motion.Name}-{facing}-Sheet";
        string sheet = $"{CharacterArtFolder}/{module}/{motion.Name}/{stem}.png";
        Dictionary<string, Sprite> sprites = AssetDatabase.LoadAllAssetRepresentationsAtPath(sheet)
            .OfType<Sprite>().ToDictionary(sprite => sprite.name);
        var keys = new ObjectReferenceKeyframe[motion.Frames];
        for (int frame = 0; frame < motion.Frames; frame++)
        {
            if (!sprites.TryGetValue($"{stem}_{frame}", out Sprite sprite))
            {
                throw new InvalidOperationException($"Sprite '{stem}_{frame}' was not found in '{sheet}'.");
            }

            keys[frame] = new ObjectReferenceKeyframe { time = motion.TimeOf(frame), value = sprite };
        }

        AnimationUtility.SetObjectReferenceCurve(
            clip, EditorCurveBinding.PPtrCurve(path, typeof(SpriteRenderer), "m_Sprite"), keys);
    }

    private static void KeySorting(AnimationClip clip, string path, bool left, MotionSpec motion, string facing)
    {
        int artOrder = left ? LeftHandOrder : RightHandOrder;
        var curve = new AnimationCurve();
        int previous = int.MinValue;
        for (int frame = 0; frame < motion.Frames; frame++)
        {
            int order = frame == motion.StanceFrame ? IdleOrder(left, facing) : artOrder;
            if (order != previous)
            {
                curve.AddKey(new Keyframe(motion.TimeOf(frame), order));
                previous = order;
            }
        }

        curve.AddKey(new Keyframe(motion.Length, previous));
        for (int index = 0; index < curve.length; index++)
        {
            AnimationUtility.SetKeyLeftTangentMode(curve, index, AnimationUtility.TangentMode.Constant);
            AnimationUtility.SetKeyRightTangentMode(curve, index, AnimationUtility.TangentMode.Constant);
        }

        AnimationUtility.SetEditorCurve(clip, SortingBinding(path), curve);
    }

    // The depth Idle shows: the hand's own layer decides when it keys it, then the body clip, then the prefab.
    private static int IdleOrder(bool left, string facing)
    {
        string path = left ? LeftHandPath : RightHandPath;
        foreach (string clipPath in new[] { ClipPath("Idle", left ? "LeftHand" : "RightHand", facing), ClipPath("Idle", "", facing) })
        {
            var idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            AnimationCurve curve = AnimationUtility.GetEditorCurve(idle, SortingBinding(path));
            if (curve != null)
            {
                return Mathf.RoundToInt(curve.Evaluate(0f));
            }
        }

        return left ? LeftHandOrder : RightHandOrder;
    }

    private static void BuildStates()
    {
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        foreach (AnimatorControllerLayer layer in controller.layers)
        {
            bool isBody = layer.name == "Base Layer";
            string prefix = isBody ? "" : layer.name + "-";
            string hand = isBody ? "" : layer.name;
            AnimatorStateMachine machine = layer.stateMachine;
            AnimatorState idle = Find(machine, prefix + "Idle");
            AnimatorState movement = Find(machine, prefix + "Movement");
            var states = new AnimatorState[Motions.Length];
            for (int index = 0; index < Motions.Length; index++)
            {
                MotionSpec motion = Motions[index];
                AnimatorState state = Find(machine, prefix + motion.State) ??
                    machine.AddState(prefix + motion.State, new Vector3(720f, 60f * index, 0f));
                state.tag = motion.State == "Downed-Recover" ? "DownedRecover" : "Downed";
                state.motion = BuildTree(controller, state, (BlendTree)idle.motion, motion.Name, hand);
                foreach (AnimatorStateTransition transition in state.transitions)
                {
                    state.RemoveTransition(transition);
                }

                EditorUtility.SetDirty(state);
                states[index] = state;
            }

            LeaveWhenFinished(states[0], states[1], states[2]);
            Follow(states[1], states[2], AnimatorConditionMode.If);
            Follow(states[2], states[1], AnimatorConditionMode.IfNot);
            LeaveWhenFinished(states[3], idle, movement);
            EditorUtility.SetDirty(machine);
        }

        EditorUtility.SetDirty(controller);
    }

    private static BlendTree BuildTree(
        AnimatorController controller, AnimatorState state, BlendTree idle, string motion, string hand)
    {
        var tree = state.motion as BlendTree;
        if (tree == null)
        {
            tree = new BlendTree { hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(tree, controller);
        }

        tree.name = state.name;
        tree.blendType = idle.blendType;
        tree.blendParameter = idle.blendParameter;
        tree.blendParameterY = idle.blendParameterY;
        ChildMotion[] children = idle.children;
        for (int index = 0; index < children.Length; index++)
        {
            string name = children[index].motion.name;
            string facing = name.Substring(name.LastIndexOf('_') + 1);
            children[index].motion = AssetDatabase.LoadAssetAtPath<AnimationClip>(ClipPath(motion, hand, facing));
            children[index].timeScale = 1f;
        }

        tree.children = children;
        EditorUtility.SetDirty(tree);
        return tree;
    }

    private static void LeaveWhenFinished(AnimatorState from, AnimatorState still, AnimatorState moving)
    {
        foreach ((AnimatorState to, AnimatorConditionMode mode) in new[]
                 { (still, AnimatorConditionMode.IfNot), (moving, AnimatorConditionMode.If) })
        {
            AnimatorStateTransition transition = Follow(from, to, mode);
            transition.hasExitTime = true;
            transition.exitTime = 1f;
        }
    }

    private static AnimatorStateTransition Follow(AnimatorState from, AnimatorState to, AnimatorConditionMode mode)
    {
        AnimatorStateTransition transition = from.AddTransition(to);
        transition.hasExitTime = false;
        transition.hasFixedDuration = true;
        transition.duration = 0f;
        transition.AddCondition(mode, 0f, "IsMoving");
        return transition;
    }

    private static AnimatorState Find(AnimatorStateMachine machine, string name) =>
        machine.states.Select(child => child.state).FirstOrDefault(state => state.name == name);

    private static EditorCurveBinding SortingBinding(string path) =>
        EditorCurveBinding.FloatCurve(path, typeof(SpriteRenderer), "m_SortingOrder");

    private static string ClipPath(string motion, string hand, string facing) => hand.Length == 0
        ? $"{ClipFolder}/{motion}/{motion}_{facing}.anim"
        : $"{ClipFolder}/{motion}/{hand}/{hand}_{motion}_{facing}.anim";

    private static void EnsureFolder(string parent, string name)
    {
        if (!AssetDatabase.IsValidFolder($"{parent}/{name}"))
        {
            AssetDatabase.CreateFolder(parent, name);
        }
    }

    private readonly struct MotionSpec
    {
        private readonly int _samplesPerFrame;

        public MotionSpec(string name, string state, int frames, int samplesPerFrame, bool loops, int stanceFrame)
        {
            Name = name;
            State = state;
            Frames = frames;
            _samplesPerFrame = samplesPerFrame;
            Loops = loops;
            StanceFrame = stanceFrame;
        }

        public string Name { get; }
        public string State { get; }
        public int Frames { get; }
        public bool Loops { get; }
        public int StanceFrame { get; }
        public float Length => TimeOf(Frames);

        public float TimeOf(int frame) => frame * _samplesPerFrame / SamplesPerSecond;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the ART-51 vertical-state clips (ClimbLadder, ClimbRope, Fall, Land) from the exported colour sheets:
/// per motion and facing one body clip (<c>Assets/Animations/Player/&lt;Motion&gt;/&lt;Motion&gt;_&lt;Dir&gt;.anim</c>) and one clip
/// per hand (<c>&lt;Motion&gt;/{LeftHand,RightHand}/&lt;Hand&gt;_&lt;Motion&gt;_&lt;Dir&gt;.anim</c>), 12 fps, one sprite key per frame.
/// Sets are never keyed: the armor presenter resolves the Set sprite of each base sprite through the LootDefinition mappings.
/// The clips carry no weapon-grip keys and no events: the held weapon is hidden in these states (a Programming follow-up).
/// Re-running rewrites the same assets in place (GUIDs are kept). See ArtSource/VerticalStates/README.md.
/// </summary>
public static class VerticalStateClipBuilder
{
    private const string ClipFolder = "Assets/Animations/Player";
    private const string CharacterArtFolder = "Assets/Art/Character";
    private const float FramesPerSecond = 12f;

    private const string Legs = "Legs";
    private const string Body = "Body";
    private const string Head = "Head";
    private const string LeftHandPath = "LeftHandPivot/LeftHand";
    private const string RightHandPath = "RightHandPivot/RightHand";

    // Depth: NetworkPlayer.prefab has Legs 0, Body 2, Left hand 4, Head 6, Right hand 30, and each equipment layer keeps one slot
    // above the base part it dresses. Climb keeps both hands between the Body and the Head (source order Legs, Body, LeftHand,
    // RightHand, Head); the hands never overlap each other, so sharing one order is safe. Fall and Land keep the sheet order
    // (Legs, Body, LeftHand, Head, RightHand): Left under the Head, Right over it.
    private const int ClimbHandOrder = 4;
    private const int LeftHandOrder = 4;
    private const int RightHandFrontOrder = 30;
    // The last Land frame of a back facing is the shipped Idle stance, whose hands sit behind the Body (Idle: -2): it takes
    // Idle's order so the hand-off to Idle does not change a pixel.
    private const int IdleBackHandOrder = -2;

    private static readonly string[] BackFacings = { "N", "NE", "NW" };
    private static readonly string[] AllFacings = { "N", "NE", "NW", "S", "SE", "SW" };

    private static readonly MotionSpec[] Motions =
    {
        new("ClimbLadder", 8, true, BackFacings),
        new("ClimbRope", 8, true, BackFacings),
        new("Fall", 4, true, AllFacings),
        new("Land", 6, false, AllFacings)
    };

    [MenuItem("Tools/Animations/Build Vertical State Clips")]
    private static void BuildFromMenu() => Debug.Log($"Vertical state clips written: {BuildAll()}.");

    /// <summary>Writes every clip and returns how many were written (18 body clips and 36 hand clips).</summary>
    public static int BuildAll()
    {
        int written = 0;
        foreach (MotionSpec motion in Motions)
        {
            EnsureFolder($"{ClipFolder}/{motion.Name}");
            EnsureFolder($"{ClipFolder}/{motion.Name}/LeftHand");
            EnsureFolder($"{ClipFolder}/{motion.Name}/RightHand");
            foreach (string facing in motion.Facings)
            {
                BuildBodyClip(motion, facing);
                BuildHandClip(motion, facing, "LeftHand", LeftHandPath);
                BuildHandClip(motion, facing, "RightHand", RightHandPath);
                written += 3;
            }
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        return written;
    }

    private static void BuildBodyClip(MotionSpec motion, string facing)
    {
        AnimationClip clip = PrepareClip($"{ClipFolder}/{motion.Name}/{motion.Name}_{facing}.anim", motion);
        KeySprites(clip, Legs, "Legs", motion, facing);
        KeySprites(clip, Body, "Body", motion, facing);
        KeySprites(clip, Head, "Head", motion, facing);
        KeySprites(clip, LeftHandPath, "LeftHand", motion, facing);
        KeySprites(clip, RightHandPath, "RightHand", motion, facing);
        KeySorting(clip, LeftHandPath, motion, facing, left: true);
        KeySorting(clip, RightHandPath, motion, facing, left: false);
        Finish(clip);
    }

    private static void BuildHandClip(MotionSpec motion, string facing, string hand, string path)
    {
        AnimationClip clip = PrepareClip(
            $"{ClipFolder}/{motion.Name}/{hand}/{hand}_{motion.Name}_{facing}.anim", motion);
        KeySprites(clip, path, hand, motion, facing);
        KeySorting(clip, path, motion, facing, left: hand == "LeftHand");
        Finish(clip);
    }

    private static AnimationClip PrepareClip(string path, MotionSpec motion)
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

        clip.frameRate = FramesPerSecond;
        AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.startTime = 0f;
        settings.stopTime = motion.Frames / FramesPerSecond;
        settings.loopTime = motion.Loops;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        return clip;
    }

    private static void Finish(AnimationClip clip) => EditorUtility.SetDirty(clip);

    private static void KeySprites(AnimationClip clip, string path, string module, MotionSpec motion, string facing)
    {
        Sprite[] frames = LoadFrames(module, motion, facing);
        var keys = new ObjectReferenceKeyframe[frames.Length];
        for (int frame = 0; frame < frames.Length; frame++)
        {
            keys[frame] = new ObjectReferenceKeyframe { time = frame / FramesPerSecond, value = frames[frame] };
        }

        AnimationUtility.SetObjectReferenceCurve(
            clip, EditorCurveBinding.PPtrCurve(path, typeof(SpriteRenderer), "m_Sprite"), keys);
    }

    private static void KeySorting(AnimationClip clip, string path, MotionSpec motion, string facing, bool left)
    {
        var times = new List<float>();
        var values = new List<int>();
        for (int frame = 0; frame < motion.Frames; frame++)
        {
            (int leftOrder, int rightOrder) = HandOrders(motion, facing, frame);
            int order = left ? leftOrder : rightOrder;
            // Stepped curve: only the frames where the depth changes carry a key, plus the first one.
            if (values.Count == 0 || values[values.Count - 1] != order)
            {
                times.Add(frame / FramesPerSecond);
                values.Add(order);
            }
        }

        // A closing key at the clip length, like Idle's, so a looping clip ends on the value it holds.
        times.Add(motion.Frames / FramesPerSecond);
        values.Add(values[values.Count - 1]);

        var curve = new AnimationCurve();
        for (int index = 0; index < times.Count; index++)
        {
            curve.AddKey(new Keyframe(times[index], values[index]));
        }

        for (int index = 0; index < curve.length; index++)
        {
            AnimationUtility.SetKeyLeftTangentMode(curve, index, AnimationUtility.TangentMode.Constant);
            AnimationUtility.SetKeyRightTangentMode(curve, index, AnimationUtility.TangentMode.Constant);
        }

        AnimationUtility.SetEditorCurve(
            clip, EditorCurveBinding.FloatCurve(path, typeof(SpriteRenderer), "m_SortingOrder"), curve);
    }

    private static (int Left, int Right) HandOrders(MotionSpec motion, string facing, int frame)
    {
        if (motion.Name.StartsWith("Climb", StringComparison.Ordinal))
        {
            return (ClimbHandOrder, ClimbHandOrder);
        }

        bool lastLandFrameOfBackFacing =
            motion.Name == "Land" && frame == motion.Frames - 1 && Array.IndexOf(BackFacings, facing) >= 0;
        return lastLandFrameOfBackFacing
            ? (IdleBackHandOrder, IdleBackHandOrder)
            : (LeftHandOrder, RightHandFrontOrder);
    }

    private static Sprite[] LoadFrames(string module, MotionSpec motion, string facing)
    {
        string stem = $"Player-{module}-{motion.Name}-{facing}-Sheet";
        string sheetPath = $"{CharacterArtFolder}/{module}/{motion.Name}/{stem}.png";
        Dictionary<string, Sprite> sprites = AssetDatabase.LoadAllAssetRepresentationsAtPath(sheetPath)
            .OfType<Sprite>()
            .ToDictionary(sprite => sprite.name);

        var frames = new Sprite[motion.Frames];
        for (int frame = 0; frame < motion.Frames; frame++)
        {
            if (!sprites.TryGetValue($"{stem}_{frame}", out frames[frame]))
            {
                throw new InvalidOperationException($"Sprite '{stem}_{frame}' was not found in '{sheetPath}'.");
            }
        }

        return frames;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path))
        {
            return;
        }

        int split = path.LastIndexOf('/');
        AssetDatabase.CreateFolder(path.Substring(0, split), path.Substring(split + 1));
    }

    private readonly struct MotionSpec
    {
        public MotionSpec(string name, int frames, bool loops, string[] facings)
        {
            Name = name;
            Frames = frames;
            Loops = loops;
            Facings = facings;
        }

        public string Name { get; }
        public int Frames { get; }
        public bool Loops { get; }
        public string[] Facings { get; }
    }
}

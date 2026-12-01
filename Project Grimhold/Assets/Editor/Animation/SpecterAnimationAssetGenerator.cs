using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.U2D.Sprites;
using UnityEngine;

/// <summary>
/// Builds the Catacombs Specter presentation assets from the delivered Wraith sheets (TASK-361, ART-30 to ART-32):
/// import settings and 96x96 slicing, normal maps, one clip per animation and direction, and the Specter controller.
/// Idempotent: re-running keeps sprite IDs, normal map links and asset GUIDs.
/// </summary>
public static class SpecterAnimationAssetGenerator
{
    public const string ArtRoot = "Assets/Art/Specter";
    public const string AnimationRoot = "Assets/Animations/Enemies/Specter";
    public const string ControllerPath = AnimationRoot + "/Specter.controller";
    public const string ScatterControllerPath = AnimationRoot + "/SpecterScatter.controller";
    public const string CanalizationLoop = "CanalizationLoop";
    // A brief burst: 6 frames plus the clearing key in under half a second.
    private const float ScatterFramesPerSecond = 15f;

    private const int FrameSize = 96;
    private const float PixelsPerUnit = 16f;
    private const float LoopFramesPerSecond = 10f;
    // Same defaults as the Sprite Normal Generator window used for the enemy sheets.
    private const float NormalRelief = 2f;
    private const float NormalDetail = 1f;
    private const int NormalSmoothing = 1;

    private static readonly string[] Directions = { "N", "NE", "NW", "S", "SE", "SW" };

    [MenuItem("Tools/Animations/Generate Specter Animations")]
    public static void Generate()
    {
        Directory.CreateDirectory(AnimationRoot);

        foreach (string sheet in FindSheets())
        {
            ConfigureSheet(sheet);
        }

        AnimatorController controller = LoadOrCreateController();
        AnimatorStateMachine machine = controller.layers[0].stateMachine;
        foreach (ChildAnimatorState child in machine.states.ToArray())
        {
            machine.RemoveState(child.state);
        }

        int row = 0;
        foreach (SpecterAnimation animation in DirectionalAnimations())
        {
            for (int column = 0; column < Directions.Length; column++)
            {
                string direction = Directions[column];
                AnimationClip clip = BuildClip(animation.ToString(), direction, ClipTiming(animation, out bool loop), loop);
                AnimatorState state = machine.AddState($"{animation}_{direction}", new Vector3(300f + column * 220f, row * 60f));
                state.motion = clip;

                if (animation == SpecterAnimation.Canalization)
                {
                    AnimationClip loopClip = BuildClip(CanalizationLoop, direction, LoopFramesPerSecond, true);
                    AnimatorState loopState = machine.AddState($"{CanalizationLoop}_{direction}",
                        new Vector3(300f + column * 220f, (row + 1) * 60f));
                    loopState.motion = loopClip;
                    AnimatorStateTransition transition = state.AddTransition(loopState);
                    transition.hasExitTime = true;
                    transition.exitTime = 1f;
                    transition.duration = 0f;
                }
            }

            row += animation == SpecterAnimation.Canalization ? 2 : 1;
        }

        AnimatorState death = machine.AddState(SpecterAnimationRules.DeathStateName, new Vector3(300f, row * 60f));
        death.motion = BuildClip("Death", null, LoopFramesPerSecond, false);
        machine.defaultState = machine.states.First(child => child.state.name == "Idle_S").state;
        EditorUtility.SetDirty(controller);
        BuildScatterOverlayController();

        AssetDatabase.SaveAssets();
        Debug.Log($"{nameof(SpecterAnimationAssetGenerator)}: generated {machine.states.Length} Specter Animator states.");
    }

    private static IEnumerable<SpecterAnimation> DirectionalAnimations()
    {
        foreach (SpecterAnimation animation in Enum.GetValues(typeof(SpecterAnimation)))
        {
            if (SpecterAnimationRules.IsDirectional(animation)) yield return animation;
        }
    }

    /// <summary>One-shot transitions span their authoritative state time so no frame of another state shows.</summary>
    private static float ClipTiming(SpecterAnimation animation, out bool loop)
    {
        loop = animation == SpecterAnimation.Idle || animation == SpecterAnimation.Chase || animation == SpecterAnimation.Recovery;
        return animation switch
        {
            SpecterAnimation.Detonation => -SpecterRules.DetonationDuration,
            SpecterAnimation.Disappearance => -SpecterRules.FadeOutDuration,
            SpecterAnimation.Reappearance => -SpecterRules.FadeInDuration,
            _ => LoopFramesPerSecond
        };
    }

    private static string[] FindSheets() =>
        AssetDatabase.FindAssets("Wraith- t:Texture2D", new[] { ArtRoot })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(path => !path.EndsWith("_NormalMap.png", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

    private static void ConfigureSheet(string path)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Multiple;
        importer.spritePixelsPerUnit = PixelsPerUnit;
        importer.filterMode = FilterMode.Point;
        importer.mipmapEnabled = false;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.alphaIsTransparency = true;
        importer.SaveAndReimport();

        SliceIntoFrames(importer, Path.GetFileNameWithoutExtension(path));

        if (importer.secondarySpriteTextures.Any(link => link.name == "_NormalMap" && link.texture != null)) return;

        string normalPath = path.Substring(0, path.Length - 4) + "_NormalMap.png";
        if (File.Exists(normalPath))
        {
            SpriteNormalImporter.Link(path, normalPath);
        }
        else
        {
            SpriteNormalImporter.Generate(path, NormalRelief, NormalDetail, NormalSmoothing, SpriteNormalEdge.Flat);
        }
    }

    private static void SliceIntoFrames(TextureImporter importer, string sheetName)
    {
        var factories = new SpriteDataProviderFactories();
        factories.Init();
        ISpriteEditorDataProvider provider = factories.GetSpriteEditorDataProviderFromObject(importer);
        provider.InitSpriteEditorDataProvider();

        importer.GetSourceTextureWidthAndHeight(out int width, out int height);
        if (height != FrameSize || width % FrameSize != 0)
            throw new InvalidOperationException($"{sheetName} is {width}x{height}; expected a row of {FrameSize}x{FrameSize} frames.");

        SpriteRect[] existing = provider.GetSpriteRects();
        int frameCount = width / FrameSize;
        var rects = new SpriteRect[frameCount];
        for (int index = 0; index < frameCount; index++)
        {
            string name = $"{sheetName}_{index}";
            SpriteRect previous = existing.FirstOrDefault(rect => rect.name == name);
            rects[index] = new SpriteRect
            {
                name = name,
                rect = new Rect(index * FrameSize, 0f, FrameSize, FrameSize),
                alignment = SpriteAlignment.Center,
                pivot = new Vector2(0.5f, 0.5f),
                spriteID = previous != null ? previous.spriteID : GUID.Generate()
            };
        }

        provider.SetSpriteRects(rects);
        if (provider is ISpriteNameFileIdDataProvider nameProvider)
        {
            nameProvider.SetNameFileIdPairs(rects.Select(rect => new SpriteNameFileIdPair(rect.name, rect.spriteID)));
        }

        provider.Apply();
        importer.SaveAndReimport();
    }

    /// <param name="timing">Frames per second, or a negative total duration in seconds for a one-shot fit.</param>
    private static AnimationClip BuildClip(string animation, string direction, float timing, bool loop)
    {
        string sheetName = direction == null ? $"Wraith-{animation}-Sheet" : $"Wraith-{animation}-{direction}-Sheet";
        string sheetPath = $"{ArtRoot}/{animation}/{sheetName}.png";
        Sprite[] frames = AssetDatabase.LoadAllAssetsAtPath(sheetPath).OfType<Sprite>()
            .OrderBy(sprite => int.Parse(sprite.name.Substring(sprite.name.LastIndexOf('_') + 1)))
            .ToArray();
        if (frames.Length == 0) throw new InvalidOperationException($"No sprites at {sheetPath}.");

        float framesPerSecond = timing > 0f ? timing : frames.Length / -timing;
        string folder = $"{AnimationRoot}/{animation}";
        Directory.CreateDirectory(folder);
        string clipPath = direction == null ? $"{folder}/Specter-{animation}.anim" : $"{folder}/Specter-{animation}-{direction}.anim";

        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
        if (clip == null)
        {
            clip = new AnimationClip();
            AssetDatabase.CreateAsset(clip, clipPath);
        }

        clip.frameRate = framesPerSecond;
        // A sprite curve's length is its last key plus one frame, so the clip lasts frames / fps.
        var keys = new ObjectReferenceKeyframe[frames.Length];
        for (int index = 0; index < frames.Length; index++)
        {
            keys[index] = new ObjectReferenceKeyframe { time = index / framesPerSecond, value = frames[index] };
        }

        var binding = EditorCurveBinding.PPtrCurve(string.Empty, typeof(SpriteRenderer), "m_Sprite");
        AnimationUtility.SetObjectReferenceCurve(clip, binding, keys);

        AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = loop;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        EditorUtility.SetDirty(clip);
        return clip;
    }

    /// <summary>
    /// Overlay for the spectral dispersal (ART-32): rests in an empty state and plays the Scatter sheet once, ending on
    /// an empty key so the burst clears itself. Played over the body, which keeps its own animation.
    /// </summary>
    private static void BuildScatterOverlayController()
    {
        AnimationClip clip = BuildClip("Scatter", null, ScatterFramesPerSecond, false);
        EditorCurveBinding binding = EditorCurveBinding.PPtrCurve(string.Empty, typeof(SpriteRenderer), "m_Sprite");
        List<ObjectReferenceKeyframe> keys = AnimationUtility.GetObjectReferenceCurve(clip, binding).ToList();
        keys.Add(new ObjectReferenceKeyframe { time = keys.Count / ScatterFramesPerSecond, value = null });
        AnimationUtility.SetObjectReferenceCurve(clip, binding, keys.ToArray());
        EditorUtility.SetDirty(clip);

        AnimatorController overlay = LoadOrCreateController(ScatterControllerPath);
        AnimatorStateMachine machine = overlay.layers[0].stateMachine;
        foreach (ChildAnimatorState child in machine.states.ToArray())
        {
            machine.RemoveState(child.state);
        }

        AnimatorState empty = machine.AddState(SpecterScatterObserver.EmptyStateName, new Vector3(300f, 0f));
        AnimatorState scatter = machine.AddState(SpecterScatterObserver.ScatterStateName, new Vector3(300f, 60f));
        scatter.motion = clip;
        machine.defaultState = empty;
        EditorUtility.SetDirty(overlay);
    }

    private static AnimatorController LoadOrCreateController(string path = ControllerPath)
    {
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        return controller != null ? controller : AnimatorController.CreateAnimatorControllerAtPath(path);
    }
}

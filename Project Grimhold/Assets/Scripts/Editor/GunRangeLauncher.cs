using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Editor-only direct Host launcher for the CatacombsElevationTest QA Gun-Range.
/// Launches directly into CatacombsElevationTest using the synthetic in-memory sandbox player.
/// Preserves existing EditorBuildSettings placement if CatacombsElevationTest is already listed.
/// </summary>
[InitializeOnLoad]
public static class GunRangeLauncher
{
    private const string GunRangeScenePath = "Assets/Scenes/CatacombsElevationTest.unity";
    private const string MainMenuScenePath = "Assets/Scenes/MainMenu.unity";
    private const string GunRangeSceneName = "CatacombsElevationTest";
    private const string AddedKey = "GunRange.AddedToBuildSettings";
    private const string AutoStartKey = "GunRange.AutoStart";

    static GunRangeLauncher()
    {
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        if (!EditorApplication.isPlayingOrWillChangePlaymode && SessionState.GetBool(AddedKey, false))
        {
            RemoveAddedBuildSettingsEntry();
        }
    }

    [MenuItem("Grimhold/Gun Range/Play CatacombsElevationTest (Direct Host Raid)")]
    private static void Play()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[GunRange] Stop Play Mode before launching the Gun-Range.");
            return;
        }

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(GunRangeScenePath) == null)
        {
            Debug.LogError($"[GunRange] Scene not found at {GunRangeScenePath}.");
            return;
        }

        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            return;
        }

        EnsureInBuildSettings();
        EditorSceneManager.OpenScene(MainMenuScenePath, OpenSceneMode.Single);
        SessionState.SetBool(AutoStartKey, true);
        EditorApplication.EnterPlaymode();
    }

    [MenuItem("Grimhold/Gun Range/Remove Temporary Build Settings Entry")]
    private static void RemoveFromBuildSettingsMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            return;
        }

        RemoveAddedBuildSettingsEntry();
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(AutoStartKey, false))
        {
            SessionState.SetBool(AutoStartKey, false);
            EditorApplication.delayCall += StartDirectRaid;
        }
        else if (change == PlayModeStateChange.EnteredEditMode && SessionState.GetBool(AddedKey, false))
        {
            RemoveAddedBuildSettingsEntry();
        }
    }

    private static void StartDirectRaid()
    {
        var starter = Object.FindFirstObjectByType<DirectRaidDevelopmentStarter>();
        var coordinator = Object.FindFirstObjectByType<SessionConnectionCoordinator>();
        if (starter == null || coordinator == null)
        {
            Debug.LogError("[GunRange] MainMenu has no DirectRaidDevelopmentStarter / SessionConnectionCoordinator.");
            return;
        }

        var serialized = new SerializedObject(coordinator);
        SerializedProperty sceneName = serialized.FindProperty("_gameplaySceneName");
        if (sceneName == null)
        {
            Debug.LogError("[GunRange] SessionConnectionCoordinator._gameplaySceneName was not found.");
            return;
        }

        sceneName.stringValue = GunRangeSceneName;
        serialized.ApplyModifiedPropertiesWithoutUndo();

        var profileBootstrap = starter.GetComponent<DevelopmentProfileBootstrap>();
        var profileSerialized = new SerializedObject(profileBootstrap);
        SerializedProperty enabled = profileSerialized.FindProperty("_enabled");
        if (enabled != null)
        {
            enabled.boolValue = false;
            profileSerialized.ApplyModifiedPropertiesWithoutUndo();
        }

        if (!SandboxTestPlayerInstaller.TryInstall(out string installError))
        {
            Debug.LogError($"[GunRange] Test player was not installed: {installError}");
            return;
        }

        MethodInfo start = typeof(DirectRaidDevelopmentStarter).GetMethod(
            "StartDirectHostRaid", BindingFlags.Instance | BindingFlags.NonPublic);
        if (start == null)
        {
            Debug.LogError("[GunRange] DirectRaidDevelopmentStarter.StartDirectHostRaid was not found.");
            return;
        }

        Debug.Log("[GunRange] Starting direct Host raid in CatacombsElevationTest.");
        start.Invoke(starter, null);
    }

    private static void EnsureInBuildSettings()
    {
        EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
        if (scenes.Any(scene => scene.path == GunRangeScenePath && scene.enabled))
        {
            SessionState.SetBool(AddedKey, false);
            return;
        }

        var updated = scenes.Where(scene => scene.path != GunRangeScenePath).ToList();
        updated.Add(new EditorBuildSettingsScene(GunRangeScenePath, true));
        EditorBuildSettings.scenes = updated.ToArray();
        SessionState.SetBool(AddedKey, true);
    }

    private static void RemoveAddedBuildSettingsEntry()
    {
        EditorBuildSettings.scenes = EditorBuildSettings.scenes
            .Where(scene => scene.path != GunRangeScenePath)
            .ToArray();
        SessionState.SetBool(AddedKey, false);
    }
}

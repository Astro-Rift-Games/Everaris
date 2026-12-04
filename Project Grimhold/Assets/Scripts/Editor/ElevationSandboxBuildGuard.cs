using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

/// <summary>
/// Prevents non-Development (Release) player builds from accidentally bundling the temporary
/// US-94 elevation QA sandbox scene (<see cref="SandboxSceneAssetPath"/>).
/// </summary>
public sealed class ElevationSandboxBuildGuard : IPreprocessBuildWithReport
{
    public const string SandboxSceneAssetPath = "Assets/Scenes/CatacombsElevationTest.unity";

    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report)
    {
        BuildOptions options = report != null ? report.summary.options : BuildOptions.None;
        if (ShouldBlockBuild(options, EditorBuildSettings.scenes, out string reason))
        {
            throw new BuildFailedException(reason);
        }
    }

    /// <summary>
    /// Returns true when a non-Development build still has <c>CatacombsElevationTest.unity</c>
    /// enabled in Build Settings.
    /// </summary>
    public static bool ShouldBlockBuild(
        BuildOptions options,
        EditorBuildSettingsScene[] scenes,
        out string reason)
    {
        if ((options & BuildOptions.Development) != 0)
        {
            reason = null;
            return false;
        }

        if (scenes != null)
        {
            for (int i = 0; i < scenes.Length; i++)
            {
                EditorBuildSettingsScene scene = scenes[i];
                if (scene != null && scene.enabled && IsSandboxScenePath(scene.path))
                {
                    reason =
                        $"Release builds cannot include temporary QA sandbox scene '{SandboxSceneAssetPath}'. " +
                        "Disable or remove it in Build Settings, or enable Development Build for QA.";
                    return true;
                }
            }
        }

        reason = null;
        return false;
    }

    internal static bool IsSandboxScenePath(string scenePath)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            return false;
        }

        string normalized = scenePath.Replace('\\', '/');
        return string.Equals(normalized, SandboxSceneAssetPath, StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("/CatacombsElevationTest.unity", StringComparison.OrdinalIgnoreCase);
    }
}

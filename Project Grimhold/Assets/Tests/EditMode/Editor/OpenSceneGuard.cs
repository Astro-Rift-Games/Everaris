using UnityEngine.SceneManagement;

/// <summary>
/// Shared precondition for tests that compare saved scenes. The EditMode runner opens an untitled scratch scene that earlier
/// tests leave dirty; it has no asset path and cannot affect a saved scene, so only a dirty scene backed by an asset counts.
/// </summary>
internal static class OpenSceneGuard
{
    internal static bool HasUnsavedAuthoredChanges(Scene scene) => scene.isDirty && !string.IsNullOrEmpty(scene.path);
}

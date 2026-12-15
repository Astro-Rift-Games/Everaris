#if UNITY_EDITOR || DEBUG
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Development-only runtime overlay for iterating on camera zoom (<see cref="LocalCameraController"/>)
/// without exposing zoom in player Settings. Toggle visibility with F8.
/// </summary>
[DisallowMultipleComponent]
public sealed class CameraZoomDebugOverlay : MonoBehaviour
{
    private static readonly float[] StepDeltas = { -1f, -0.5f, -0.1f, 0.1f, 0.5f, 1f };
    private static readonly float[] Presets = { 6f, 8f, 10f, 12f, 14f };

    private static CameraZoomDebugOverlay s_instance;

    private bool _showOverlay;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Init()
    {
        if (!Application.isEditor && !Debug.isDebugBuild)
        {
            return;
        }

        if (s_instance != null)
        {
            return;
        }

        var go = new GameObject(nameof(CameraZoomDebugOverlay));
        s_instance = go.AddComponent<CameraZoomDebugOverlay>();
        DontDestroyOnLoad(go);
    }

    private void OnDestroy()
    {
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.f8Key.wasPressedThisFrame)
        {
            _showOverlay = !_showOverlay;
        }
    }

    /// <summary>
    /// Adjusts the active orthographic size override by <paramref name="delta"/> around the current effective value.
    /// </summary>
    public static void StepZoom(LocalCameraController controller, float delta)
    {
        if (controller == null || controller.Config == null)
        {
            return;
        }

        float current = controller.DebugOrthographicSizeOverride ?? controller.Config.OrthographicSize;
        controller.SetDebugOrthographicSizeOverride(current + delta);
    }

    private void OnGUI()
    {
        if (!_showOverlay)
        {
            return;
        }

        const float width = 340f;
        const float height = 220f;
        GUILayout.BeginArea(new Rect(12f, 12f, width, height), "Camera Zoom Debug (F8)", GUI.skin.window);

        LocalCameraController controller = LocalCameraController.Instance;
        if (controller == null || controller.Config == null)
        {
            GUILayout.Label("No hay LocalCameraController activo en esta escena.");
            GUILayout.EndArea();
            return;
        }

        float configSize = controller.Config.OrthographicSize;
        bool hasOverride = controller.DebugOrthographicSizeOverride.HasValue;
        float current = controller.DebugOrthographicSizeOverride ?? configSize;

        GUILayout.Label($"Ortho Size actual: {current:F2}  ({(hasOverride ? "Override activo" : "Usando Config")})");
        GUILayout.Label($"Base en Config: {configSize:F2}");

        float next = GUILayout.HorizontalSlider(
            current,
            LocalCameraController.MinDebugOrthographicSize,
            LocalCameraController.MaxDebugOrthographicSize);
        if (Mathf.Abs(next - current) > 0.001f)
        {
            controller.SetDebugOrthographicSizeOverride(next);
        }

        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        for (int i = 0; i < StepDeltas.Length; i++)
        {
            float delta = StepDeltas[i];
            string label = delta > 0f ? $"+{delta:0.#}" : $"{delta:0.#}";
            if (GUILayout.Button(label))
            {
                StepZoom(controller, delta);
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        for (int i = 0; i < Presets.Length; i++)
        {
            float preset = Presets[i];
            if (GUILayout.Button($"{preset:0}"))
            {
                controller.SetDebugOrthographicSizeOverride(preset);
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Restablecer (Config)"))
        {
            controller.SetDebugOrthographicSizeOverride(null);
        }

#if UNITY_EDITOR
        if (GUILayout.Button("Guardar en Config"))
        {
            SaveToConfig(controller, current);
        }
#endif
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

#if UNITY_EDITOR
    private static void SaveToConfig(LocalCameraController controller, float orthographicSize)
    {
        var so = new UnityEditor.SerializedObject(controller.Config);
        so.FindProperty("_orthographicSize").floatValue = orthographicSize;
        so.ApplyModifiedPropertiesWithoutUndo();
        UnityEditor.EditorUtility.SetDirty(controller.Config);
        controller.SetDebugOrthographicSizeOverride(null);
    }
#endif
}
#endif

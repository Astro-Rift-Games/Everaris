using UnityEngine;

/// <summary>
/// Abstraction over Unity's screen resolution and fullscreen state for deterministic testing.
/// </summary>
public interface IDisplayModeBackend
{
    FullScreenMode CurrentFullScreenMode { get; }
    int CurrentWindowWidth { get; }
    int CurrentWindowHeight { get; }
    int MonitorWidth { get; }
    int MonitorHeight { get; }

    void SetResolution(int width, int height, FullScreenMode fullScreenMode);
}

using UnityEngine;

/// <summary>
/// Default <see cref="IDisplayModeBackend"/> backed by <see cref="Screen"/>.
/// </summary>
public sealed class UnityDisplayModeBackend : IDisplayModeBackend
{
    public static readonly UnityDisplayModeBackend Instance = new();

    private UnityDisplayModeBackend()
    {
    }

    public FullScreenMode CurrentFullScreenMode => Screen.fullScreenMode;
    public int CurrentWindowWidth => Screen.width;
    public int CurrentWindowHeight => Screen.height;
    public int MonitorWidth => Screen.currentResolution.width;
    public int MonitorHeight => Screen.currentResolution.height;

    public void SetResolution(int width, int height, FullScreenMode fullScreenMode)
    {
        Screen.SetResolution(width, height, fullScreenMode);
    }
}

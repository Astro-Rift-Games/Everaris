using System;
using UnityEngine;

/// <summary>
/// Player-local display mode preferences stored in <see cref="PlayerPrefs"/> and applied on startup.
/// </summary>
public static class DisplayModePreferences
{
    internal const string ModeKey = "Grimhold.Display.Mode";
    internal const string WindowedWidthKey = "Grimhold.Display.WindowedWidth";
    internal const string WindowedHeightKey = "Grimhold.Display.WindowedHeight";

    public const int DefaultWindowedWidth = 1280;
    public const int DefaultWindowedHeight = 720;
    public const int MinWindowedWidth = 640;
    public const int MinWindowedHeight = 360;

    /// <summary>
    /// Returns the stored display mode, or infers it from the active screen mode when unset.
    /// </summary>
    public static DisplayMode GetCurrent(IDisplayModeBackend backend = null)
    {
        if (PlayerPrefs.HasKey(ModeKey))
        {
            int stored = PlayerPrefs.GetInt(ModeKey, -1);
            if (Enum.IsDefined(typeof(DisplayMode), stored))
            {
                return (DisplayMode)stored;
            }
        }

        backend ??= UnityDisplayModeBackend.Instance;
        return backend.CurrentFullScreenMode == FullScreenMode.Windowed
            ? DisplayMode.Windowed
            : DisplayMode.FullScreen;
    }

    /// <summary>
    /// Applies and persists the requested <see cref="DisplayMode"/>.
    /// </summary>
    public static void Set(DisplayMode mode, IDisplayModeBackend backend = null)
    {
        backend ??= UnityDisplayModeBackend.Instance;

        if (mode == DisplayMode.FullScreen)
        {
            RememberCurrentWindowedSize(backend);
            SaveMode(DisplayMode.FullScreen);

            int targetWidth = backend.MonitorWidth > 0 ? backend.MonitorWidth : DefaultWindowedWidth;
            int targetHeight = backend.MonitorHeight > 0 ? backend.MonitorHeight : DefaultWindowedHeight;
            backend.SetResolution(targetWidth, targetHeight, FullScreenMode.FullScreenWindow);
            return;
        }

        (int width, int height) = ResolveWindowedSize(backend);
        SaveMode(DisplayMode.Windowed);
        backend.SetResolution(width, height, FullScreenMode.Windowed);
    }

    /// <summary>
    /// Re-applies the stored display mode if a preference has previously been saved.
    /// </summary>
    public static void ApplySavedIfConfigured(IDisplayModeBackend backend = null)
    {
        if (!PlayerPrefs.HasKey(ModeKey))
        {
            return;
        }

        backend ??= UnityDisplayModeBackend.Instance;
        Set(GetCurrent(backend), backend);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void ApplyOnStartup()
    {
        ApplySavedIfConfigured();
    }

    private static void SaveMode(DisplayMode mode)
    {
        PlayerPrefs.SetInt(ModeKey, (int)mode);
        PlayerPrefs.Save();
    }

    private static void RememberCurrentWindowedSize(IDisplayModeBackend backend)
    {
        if (backend.CurrentFullScreenMode != FullScreenMode.Windowed)
        {
            return;
        }

        int width = backend.CurrentWindowWidth;
        int height = backend.CurrentWindowHeight;
        if (!IsUsableWindowedSize(width, height) || !IsSmallerThanMonitor(width, height, backend))
        {
            return;
        }

        PlayerPrefs.SetInt(WindowedWidthKey, width);
        PlayerPrefs.SetInt(WindowedHeightKey, height);
    }

    private static (int Width, int Height) ResolveWindowedSize(IDisplayModeBackend backend)
    {
        if (PlayerPrefs.HasKey(WindowedWidthKey) && PlayerPrefs.HasKey(WindowedHeightKey))
        {
            int savedWidth = PlayerPrefs.GetInt(WindowedWidthKey, 0);
            int savedHeight = PlayerPrefs.GetInt(WindowedHeightKey, 0);
            if (IsUsableWindowedSize(savedWidth, savedHeight))
            {
                return ClampToMonitor(savedWidth, savedHeight, backend);
            }
        }

        if (backend.CurrentFullScreenMode == FullScreenMode.Windowed
            && IsUsableWindowedSize(backend.CurrentWindowWidth, backend.CurrentWindowHeight)
            && IsSmallerThanMonitor(backend.CurrentWindowWidth, backend.CurrentWindowHeight, backend))
        {
            return ClampToMonitor(backend.CurrentWindowWidth, backend.CurrentWindowHeight, backend);
        }

        return ClampToMonitor(DefaultWindowedWidth, DefaultWindowedHeight, backend);
    }

    private static bool IsUsableWindowedSize(int width, int height)
    {
        return width >= MinWindowedWidth && height >= MinWindowedHeight;
    }

    private static bool IsSmallerThanMonitor(int width, int height, IDisplayModeBackend backend)
    {
        if (backend.MonitorWidth <= 0 || backend.MonitorHeight <= 0)
        {
            return true;
        }

        return width < backend.MonitorWidth || height < backend.MonitorHeight;
    }

    private static (int Width, int Height) ClampToMonitor(int width, int height, IDisplayModeBackend backend)
    {
        int clampedWidth = backend.MonitorWidth > 0 ? Mathf.Min(width, backend.MonitorWidth) : width;
        int clampedHeight = backend.MonitorHeight > 0 ? Mathf.Min(height, backend.MonitorHeight) : height;
        return (Mathf.Max(1, clampedWidth), Mathf.Max(1, clampedHeight));
    }
}

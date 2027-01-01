namespace ScreenboxTrim.Engine;

public enum WindowChange { Keep, Compact, Restore }

/// <summary>A window or screen area in physical pixels.</summary>
public readonly record struct WindowArea(int X, int Y, int Width, int Height);

/// <summary>When the window takes the compact audio-player size, and where it goes.</summary>
public static class AudioWindowRules
{
    /// <summary>What opening a file does to the window's size.</summary>
    /// <param name="external">Opened from File Explorer (started with the file, or handed to the running window).</param>
    /// <param name="audio">The file has sound only.</param>
    /// <param name="compact">The window has the compact audio size now.</param>
    /// <param name="appSession">The window has been used as the normal app, so File Explorer does not shrink it.</param>
    public static WindowChange OnOpen(bool external, bool audio, bool compact, bool appSession)
    {
        if (!audio) return compact ? WindowChange.Restore : WindowChange.Keep;
        return external && !compact && !appSession ? WindowChange.Compact : WindowChange.Keep;
    }

    /// <summary>The compact window, centred where the normal one was and kept inside the screen's work area.</summary>
    public static WindowArea Place(WindowArea normal, int width, int height, WindowArea work)
    {
        width = Math.Min(width, work.Width);
        height = Math.Min(height, work.Height);
        int x = Math.Clamp(normal.X + (normal.Width - width) / 2, work.X, work.X + work.Width - width);
        int y = Math.Clamp(normal.Y + (normal.Height - height) / 2, work.Y, work.Y + work.Height - height);
        return new WindowArea(x, y, width, height);
    }
}

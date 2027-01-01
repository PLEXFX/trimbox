using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using ScreenboxTrim.Engine;
using Windows.Graphics;
using WinRT.Interop;

namespace ScreenboxTrim;

// The compact audio player. Only a sound file opened from File Explorer gets it: a start with the file, or the
// running window receiving it while it has not been used as the normal app. Opening from inside the app never
// shrinks the window. A video, or going to the pages, gives the window its earlier size and place back.
public sealed partial class MainWindow
{
    // In effective pixels. Wide enough for the play bar with a long time readout.
    private const int AudioWidth = 560, AudioHeight = 400, AudioMinWidth = 520, AudioMinHeight = 360;
    /// <summary>Keeps the cover art between the title bar and the play bar in the small window.</summary>
    private static readonly Thickness AudioWindowArtMargin = new(24, 60, 24, 108);

    private bool _audioWindow;
    /// <summary>The window has been used as the normal app (pages, or something picked inside it).</summary>
    private bool _appSession;
    /// <summary>Where the window was before it became compact; also what is saved if it closes compact.</summary>
    private RectInt32 _normalPlace;

    private void SizeWindowForOpen(bool external)
    {
        switch (AudioWindowRules.OnOpen(external, _isAudio, _audioWindow, _appSession))
        {
            case WindowChange.Compact: EnterAudioWindow(); break;
            case WindowChange.Restore: LeaveAudioWindow(); break;
        }
        App.Event("window.size", $"external={external}; audio={_isAudio}; compact={_audioWindow}; appSession={_appSession}; size={AppWindow.Size.Width}x{AppWindow.Size.Height}");
    }

    /// <summary>The pages need the full window.</summary>
    private void ShowNormalWindowForPages()
    {
        _appSession = true;
        LeaveAudioWindow();
    }

    private void EnterAudioWindow()
    {
        // Full screen and maximized were chosen by the person and stay
        if (_audioWindow || AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Minimized) presenter.Restore();
        if (presenter.State != OverlappedPresenterState.Restored) return;
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref monitor)) return;
            double scale = GetDpiForWindow(hwnd) / 96.0;
            var normal = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
            var work = monitor.Work;
            var place = AudioWindowRules.Place(
                new WindowArea(normal.X, normal.Y, normal.Width, normal.Height),
                (int)Math.Round(AudioWidth * scale), (int)Math.Round(AudioHeight * scale),
                new WindowArea(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top));
            _normalPlace = normal;
            _audioWindow = true;
            // The smaller minimum first, or Windows holds the window at the normal one
            SetMinimumSize(presenter, scale);
            AppWindow.MoveAndResize(new RectInt32(place.X, place.Y, place.Width, place.Height));
            AudioArtBox.Margin = AudioWindowArtMargin;
        }
        catch (Exception ex) { App.Log("audio window", ex); }
    }

    private void LeaveAudioWindow()
    {
        if (!_audioWindow) return;
        if (IsFullscreen) ToggleFullscreen();
        _audioWindow = false;
        AudioArtBox.Margin = new Thickness(_mini ? 6 : 24);
        try
        {
            if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
            if (presenter.State != OverlappedPresenterState.Restored) presenter.Restore();
            AppWindow.MoveAndResize(_normalPlace);
            SetMinimumSize(presenter, Root.XamlRoot?.RasterizationScale ?? 1);
        }
        catch (Exception ex) { App.Log("audio window restore", ex); }
    }

    private void SetMinimumSize(OverlappedPresenter presenter, double scale)
    {
        int minWidth = (int)Math.Ceiling((_audioWindow ? AudioMinWidth : 640) * scale);
        int minHeight = (int)Math.Ceiling((_audioWindow ? AudioMinHeight : 400) * scale);
        if (presenter.PreferredMinimumWidth != minWidth) presenter.PreferredMinimumWidth = minWidth;
        if (presenter.PreferredMinimumHeight != minHeight) presenter.PreferredMinimumHeight = minHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}

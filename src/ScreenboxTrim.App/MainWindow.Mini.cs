using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// The bottom player, like Screenbox's, and the motion between it and the full player.
//
// Screenbox's motion, copied: opening the player, the library page slides up out of the window and fades
// away, revealing the player behind it (250 ms ease-in, fade 167 ms). Going back, the player becomes the
// bottom bar at once and the library slides down from the top and fades in (400 ms ease-out, fade 250 ms).
public sealed partial class MainWindow
{
    private const double MiniVideoWidth = 160, MiniBarHeight = 128, MiniBarGap = 12, MiniBarBottom = 10;
    private bool _mini;
    private bool _settingMini, _miniSeekDragging;
    private int _shellMotion;

    private void WireMini()
    {
        MiniExpandButton.Click += (_, _) => ExpandToPlayer(true);
        VideoHost.Tapped += (_, e) => { if (_mini) { ExpandToPlayer(true); e.Handled = true; } };
        MiniPlayButton.Click += (_, _) => TogglePlay();
        MiniPreviousButton.Click += (_, _) => OpenNeighbour(-1);
        MiniNextButton.Click += (_, _) => OpenNeighbour(1);
        MiniCloseButton.Click += async (_, _) => await CloseMiniAsync();
        MiniBar.RenderTransform = new TranslateTransform();
        VideoHost.RenderTransform = new TranslateTransform();
        MiniFullscreenButton.Click += (_, _) => { ExpandToPlayer(false); if (!IsFullscreen) ToggleFullscreen(); };
        MiniMoreButton.Click += (_, _) => ShowMoreMenu(MiniMoreButton, null);
        MiniVolumeButton.Click += (_, _) => ToggleMute();
        MiniVolume.ValueChanged += (_, e) => { if (!_settingMini) SetVolume((int)e.NewValue); };
        // The same path as the main bar (MainWindow.Seek.cs): paused while dragging, one jump at a time, exact on release
        MiniSeek.ValueChanged += (_, e) =>
        {
            if (_settingMini || !_mini) return;
            if (_miniSeekDragging) ScrubTo(e.NewValue, false); else SeekToSeconds(e.NewValue);
        };
        MiniSeek.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { if (_mini) { _miniSeekDragging = true; BeginScrub(); } }), true);
        MiniSeek.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => EndMiniSeek()), true);
        MiniSeek.PointerCaptureLost += (_, _) => EndMiniSeek();
        Nav.DisplayModeChanged += (_, _) => PlaceMiniBar();
        Nav.PaneOpening += (_, _) => PlaceMiniBar(true);
        Nav.PaneClosing += (_, _) => PlaceMiniBar(false);
        Root.SizeChanged += (_, _) => UpdateMiniLayout();
    }

    private void EndMiniSeek()
    {
        if (!_miniSeekDragging) return;
        _miniSeekDragging = false;
        if (_scrubActive) EndScrub(_mini ? MiniSeek.Value : _currentSec);
    }

    /// <summary>
    /// The X: the bar and its video drop out of the window and fade (200 ms ease-in, the way Screenbox hides its
    /// player), then the video closes. The sound stops at once. The last frame of the motion and the close happen
    /// together, so nothing flickers back.
    /// </summary>
    private async Task CloseMiniAsync()
    {
        if (!_mini || _saving) { await CloseVideoAsync(); return; }
        if (_mp != null && _mp.IsPlaying) _mp.SetPause(true);
        MiniBar.IsHitTestVisible = false;
        try
        {
            if (_uiSettings.AnimationsEnabled)
            {
                double drop = MiniBarHeight + MiniBarBottom + 8;
                await Motion.PlayThen(() =>
                {
                    MiniBar.Visibility = Visibility.Collapsed;
                    VideoHost.Opacity = 0;
                },
                Motion.EaseIn(MiniBar.RenderTransform, "Y", 0, drop, 200),
                Motion.EaseIn(VideoHost.RenderTransform, "Y", 0, drop, 200),
                Motion.Linear(MiniBar, "Opacity", 1, 0, 200),
                Motion.Linear(VideoHost, "Opacity", 1, 0, 200));
            }
            await CloseVideoAsync();
        }
        finally { MiniBar.IsHitTestVisible = true; }
    }

    /// <summary>The bar starts where the page content starts, right of the left menu.</summary>
    private void PlaceMiniBar(bool? paneOpen = null)
    {
        bool open = paneOpen ?? Nav.IsPaneOpen;
        double pane = Nav.DisplayMode switch
        {
            NavigationViewDisplayMode.Expanded => open ? Nav.OpenPaneLength : Nav.CompactPaneLength,
            NavigationViewDisplayMode.Compact => Nav.CompactPaneLength, // an opened compact pane floats over the page
            _ => 0,
        };
        MiniBar.Margin = new Thickness(pane + MiniBarGap, 0, MiniBarGap, MiniBarBottom);
        if (_mini) PlaceVideo(true);
    }

    /// <summary>Full window, or the box on the left of the bottom bar (bar border 1 + padding 8).</summary>
    private void PlaceVideo(bool mini)
    {
        if (mini)
        {
            VideoHost.HorizontalAlignment = HorizontalAlignment.Left;
            VideoHost.VerticalAlignment = VerticalAlignment.Bottom;
            VideoHost.Width = MiniVideoWidth;
            VideoHost.Height = MiniBarHeight - 18;
            VideoHost.Margin = new Thickness(MiniBar.Margin.Left + 9, 0, 0, MiniBar.Margin.Bottom + 9);
            VideoHost.CornerRadius = new CornerRadius(4);
            Canvas.SetZIndex(VideoHost, 2);
            VideoHost.Opacity = 1;
            AudioArtBox.Margin = new Thickness(6);
            MiniExpandButton.Visibility = Visibility.Visible;
        }
        else
        {
            VideoHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            VideoHost.VerticalAlignment = VerticalAlignment.Stretch;
            VideoHost.Width = double.NaN;
            VideoHost.Height = double.NaN;
            VideoHost.Margin = new Thickness(0);
            VideoHost.CornerRadius = new CornerRadius(0);
            Canvas.SetZIndex(VideoHost, 0);
            AudioArtBox.Margin = new Thickness(24);
            MiniExpandButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Pages always keep room at the bottom for the bar, whether or not it is showing, so opening or closing
    /// the bar never makes the cards above it jump.
    /// </summary>
    private void UpdatePagePadding()
    {
        double bottom = 36 + MiniBarHeight + MiniBarBottom;
        HomeContent.Padding = new Thickness(36, 4, 36, bottom);
        VideoGroups.Padding = new Thickness(36, 4, 36, bottom);
        SettingsContent.Padding = new Thickness(36, 0, 36, bottom);
    }

    /// <summary>Narrow windows drop the volume slider from the bar first.</summary>
    private void UpdateMiniLayout()
    {
        double width = Root.ActualWidth - MiniBar.Margin.Left - MiniBar.Margin.Right;
        MiniVolume.Visibility = width >= 640 ? Visibility.Visible : Visibility.Collapsed;
        MiniPreviousButton.Visibility = MiniNextButton.Visibility = width >= 520 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- going between the full player and the bar ----------

    /// <summary>Back from the player: the video keeps playing (or pauses, per Settings) in the bottom bar.</summary>
    private async Task CollapseToMiniAsync(bool animate)
    {
        if (_path == null || _mini || _saving || _exitingEdit) return;
        if (_editing)
        {
            await ExitEditAsync();
            if (_editing || _closing) return;
        }
        if (IsFullscreen) ToggleFullscreen();
        if (!_settings.KeepPlayingInBar && _mp != null && _mp.IsPlaying) PauseHere();
        RememberCurrentPosition();
        App.Event("player.mini", "keepPlaying=" + _settings.KeepPlayingInBar);
        _mini = true;
        ++_shellMotion;
        Canvas.SetZIndex(Shell, 0);
        Shell.IsHitTestVisible = true;
        Canvas.SetZIndex(VideoHost, _mini ? 2 : 0);
        Surface.Visibility = ControlsOverlay.Visibility = Visibility.Collapsed;
        OpeningRing.Visibility = Visibility.Collapsed;
        HideOsd();
        HideBadge();
        Shell.Visibility = Visibility.Visible;
        PlaceMiniBar();
        MiniBar.Visibility = Visibility.Visible;
        PlaceVideo(true);
        UpdateMiniLayout();
        UpdatePagePadding();
        UpdateMiniBar();
        UpdatePlayIcon();
        UpdateChrome();
        LoadRecent();
        if (!animate || !_uiSettings.AnimationsEnabled) return;
        // The library comes down from the top and fades in (Screenbox: 400 ms ease-out, fade 250 ms) while the
        // black title bar fades back to the see-through one. Start values hold from this frame, so nothing flashes.
        var shift = (TranslateTransform)Shell.RenderTransform;
        double height = Math.Max(1, Root.ActualHeight - 48);
        await Motion.Run(null,
            new Motion.Tween(shift, "Y", -height, 0, 400),
            new Motion.Tween(Shell, "Opacity", 0, 1, 250, Motion.Curve.Linear),
            new Motion.Tween(TitleBackdrop, "Opacity", 1, 0, 200, Motion.Curve.Linear));
    }

    /// <summary>The up arrow, a click on the small video, or opening a video from a page: the full player.</summary>
    private void ExpandToPlayer(bool animate)
    {
        if (_path == null) return;
        bool fromShell = Shell.Visibility == Visibility.Visible;
        if (_mini) App.Event("player.expand", "From the bottom player");
        _mini = false;
        MiniBar.Visibility = Visibility.Collapsed;
        PlaceVideo(false);
        VideoHost.Opacity = 1;
        UpdatePagePadding();
        Surface.Visibility = ControlsOverlay.Visibility = Visibility.Visible;
        OpeningRing.Visibility = _opening ? Visibility.Visible : Visibility.Collapsed;
        UpdateChrome();
        ShowControls();
        if (!fromShell) return;
        int motion = ++_shellMotion;
        if (!animate || !_uiSettings.AnimationsEnabled)
        {
            Shell.Visibility = Visibility.Collapsed;
            return;
        }
        // The library slides up and fades away (Screenbox's direction) while the player fades in over it, and the
        // title bar fades from see-through to black. The video layer sits above the page for these 250 ms, so the
        // page never needs a solid backing (that was a visible colour change). Start values hold from this frame.
        Shell.IsHitTestVisible = false;
        Canvas.SetZIndex(VideoHost, 1);
        var controlsFade = ControlsOverlay.OpacityTransition;
        ControlsOverlay.OpacityTransition = null;
        var shift = (TranslateTransform)Shell.RenderTransform;
        double height = Math.Max(1, Root.ActualHeight - 48);
        _ = Motion.Run(() =>
        {
            ControlsOverlay.OpacityTransition = controlsFade;
            if (motion != _shellMotion) return;
            if (!_mini)
            {
                Shell.Visibility = Visibility.Collapsed;
                Canvas.SetZIndex(VideoHost, 0);
            }
            shift.Y = 0;
            Shell.Opacity = 1;
            Shell.IsHitTestVisible = true;
        },
        new Motion.Tween(shift, "Y", 0, -height, 250, Motion.Curve.EaseIn),
        new Motion.Tween(Shell, "Opacity", 1, 0, 200, Motion.Curve.Linear),
        new Motion.Tween(VideoHost, "Opacity", 0, 1, 220),
        new Motion.Tween(ControlsOverlay, "Opacity", 0, 1, 220),
        new Motion.Tween(TitleBackdrop, "Opacity", 0, 1, 220));
    }

    private bool _backTestDone;

    /// <summary>Test only (SCREENBOXTRIM_TEST_BACK=1): after the first video plays, go back to the bar and up again, logging the layout.</summary>
    private async void RunBackTestOnce()
    {
        if (_backTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_BACK") != "1") return;
        _backTestDone = true;
        try
        {
            await Task.Delay(1500);
            await CollapseToMiniAsync(true);
            await Task.Delay(300);
            App.Event("test.back", $"mini={_mini}; bar={MiniBar.Visibility}; barLeft={MiniBar.Margin.Left}; video={VideoHost.ActualWidth}x{VideoHost.ActualHeight}; shell={Shell.Visibility}; playing={_mp?.IsPlaying}");
            await Task.Delay(1200);
            ExpandToPlayer(true);
            await Task.Delay(500);
            App.Event("test.expand", $"mini={_mini}; bar={MiniBar.Visibility}; video={VideoHost.ActualWidth}x{VideoHost.ActualHeight}; shell={Shell.Visibility}; controls={ControlsOverlay.Visibility}");
            ShowToast("Test notice", glyph: "");
            await Task.Delay(300);
            App.Event("test.toast", $"bottom={Toast.Margin.Bottom}; controls={ControlsOverlay.ActualHeight}; opacity={Toast.Opacity}");
            // A button on a notice was clicked: the notice starts fading out and the next one arrives during that fade
            HideToast();
            await Task.Delay(30);
            ShowToast("Original moved to the Recycle Bin.", "Undo", () => Task.CompletedTask, glyph: "");
            await Task.Delay(400);
            App.Event("test.toast_swap", $"opacity={Toast.Opacity}; visible={Toast.Visibility}; hit={Toast.IsHitTestVisible}; hiding={_toastHiding}; text={ToastText.Text}");
            // And a notice that already finished fading out comes back normally
            HideToast();
            await Task.Delay(300);
            ShowToast("Test notice again");
            await Task.Delay(400);
            App.Event("test.toast_again", $"opacity={Toast.Opacity}; visible={Toast.Visibility}; hit={Toast.IsHitTestVisible}");
            EnterEdit(true);
            await Task.Delay(400);
            App.Event("test.toast_trim", $"bottom={Toast.Margin.Bottom}; controls={ControlsOverlay.ActualHeight}; editBarOpacity={EditBar.Opacity}; seekShift={((TranslateTransform)SeekBar.RenderTransform).Y}");
            await ExitEditAsync(true);
            App.Event("test.trim", $"editing={_editing}; seekShift={((TranslateTransform)SeekBar.RenderTransform).Y}; keyframesReady={FileKeyframes != null}");
            await CollapseToMiniAsync(true);
            await Task.Delay(700);
            await CloseMiniAsync();
            await Task.Delay(100);
            App.Event("test.close", $"path={_path ?? "none"}; bar={MiniBar.Visibility}; videoOpacity={VideoHost.Opacity}; shell={Shell.Visibility}; page={_page}");
        }
        catch (Exception ex) { App.Log("back test", ex); }
    }

    /// <summary>Title, previous and next, volume: everything on the bar that does not change every frame.</summary>
    private void UpdateMiniBar()
    {
        if (_path == null) return;
        MiniTitle.Text = Path.GetFileName(_path);
        ToolTipService.SetToolTip(MiniTitle, _path);
        MiniPreviousButton.IsEnabled = NeighbourPath(-1) != null;
        MiniNextButton.IsEnabled = NeighbourPath(1) != null;
        UpdateMiniProgress();
        UpdateVolumeIcon();
    }

    private void UpdateMiniProgress()
    {
        if (!_mini || _path == null) return;
        double length = CurrentLength;
        string time = _opening ? "Opening..." : MediaFolder.FormatTime(_currentSec) + " / " + MediaFolder.FormatTime(length);
        if (MiniTime.Text != time) MiniTime.Text = time;
        if (_miniSeekDragging) return;
        _settingMini = true;
        try
        {
            MiniSeek.Maximum = Math.Max(1, length);
            MiniSeek.Value = Math.Clamp(_currentSec, 0, MiniSeek.Maximum);
        }
        finally { _settingMini = false; }
    }
}

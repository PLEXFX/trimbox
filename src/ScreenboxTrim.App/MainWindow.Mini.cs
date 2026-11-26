using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// The bottom player, like Screenbox's, and the motion between it and the full player.
//
// Screenbox's motion, copied from its NavigationViewEx (Screenbox by huynhsontung, GPL-3.0): only the page area
// moves, the left menu does not. Opening the player, the page slides up out of the window (250 ms ease-in) and
// fades (167 ms) while the menu simply hides. Going back, the player becomes the bottom card at once, the page
// slides down (Screenbox: 400 ms from the top; here 250 ms from 80 px above, Thomas's pick) and fades in, the
// menu's icons slide in and the menu button fades in. The card itself rises from the bottom edge. Opening from the
// card, the video grows out of the card's picture.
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
                Motion.EaseIn(MiniBarShadow.RenderTransform, "Y", 0, drop, 200),
                Motion.EaseIn(VideoHost.RenderTransform, "Y", 0, drop, 200),
                Motion.Linear(MiniBar, "Opacity", 1, 0, 200),
                Motion.Linear(MiniBarShadow, "Opacity", 1, 0, 200),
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
        StopVideoGrow();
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
        MusicContent.Padding = new Thickness(36, 4, 36, bottom);
        SearchContent.Padding = new Thickness(36, 4, 36, bottom);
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
        bool motion = animate && _uiSettings.AnimationsEnabled;
        PlaceMiniBar();
        MiniBar.Visibility = Visibility.Visible;
        // Like Screenbox, the player becomes the card at once: the video is in the card from the first frame
        PlaceVideo(true);
        UpdateMiniLayout();
        UpdatePagePadding();
        UpdateMiniBar();
        UpdatePlayIcon();
        UpdateChrome();
        // An opening motion cut short leaves the menu hidden; this puts everything back first
        ResetNavParts();
        // The cards are refreshed after the motion, never during it (rebuilding them cost the first frames)
        if (!motion) { LoadRecent(); return; }
        int shellMotion = _shellMotion;
        // Like Screenbox, only the page moves while the card, with its video, rises from the bottom edge. Thomas
        // asked for it faster and more polished (2026-11-18): the page drops in from 80 px above (not the whole
        // window height) over 250 ms and fades in over 200 ms, the card rises in 250 ms, and the clip cards come in
        // one after another. Start values hold from this frame.
        double distance = 80;
        double drop = MiniBarHeight + MiniBarBottom + 8;
        var tweens = new List<Motion.Tween>
        {
            new(TitleBackdrop, "Opacity", 1, 0, 200, Motion.Curve.Linear),
            new((TranslateTransform)MiniBar.RenderTransform, "Y", drop, 0, 250, Motion.Curve.CubicOut),
            new((TranslateTransform)MiniBarShadow.RenderTransform, "Y", drop, 0, 250, Motion.Curve.CubicOut),
            new((TranslateTransform)VideoHost.RenderTransform, "Y", drop, 0, 250, Motion.Curve.CubicOut),
            new(MiniBar, "Opacity", 0, 1, 150, Motion.Curve.Linear),
            new(MiniBarShadow, "Opacity", 0, 1, 150, Motion.Curve.Linear),
            new(VideoHost, "Opacity", 0, 1, 150, Motion.Curve.Linear),
        };
        tweens.AddRange(CardsIn(_page, 60));
        if (FindNavParts())
        {
            tweens.Add(new((TranslateTransform)_navContent.RenderTransform, "Y", -distance, 0, 250, Motion.Curve.CubicOut));
            tweens.Add(new(_navContent, "Opacity", 0, 1, 200, Motion.Curve.Linear));
            if (_navToggle != null) tweens.Add(new(_navToggle, "Opacity", 0, 1, 250, Motion.Curve.Linear));
            tweens.AddRange(MenuItemsIn());
        }
        else
        {
            // Older fallback: the whole page area including the menu
            tweens.Add(new((TranslateTransform)Shell.RenderTransform, "Y", -distance, 0, 250, Motion.Curve.CubicOut));
            tweens.Add(new(Shell, "Opacity", 0, 1, 200, Motion.Curve.Linear));
        }
        await Motion.Run(() =>
        {
            ((TranslateTransform)VideoHost.RenderTransform).Y = 0;
            // Going back up during the motion: the player has the video again, and the page refreshes next time
            if (shellMotion != _shellMotion || !_mini) return;
            LoadRecent();
        }, tweens.ToArray());
    }

    /// <summary>
    /// The left menu's icons come back one after another: each slides in from 24 px left and fades in (250 ms,
    /// 30 ms apart). Screenbox moves the whole menu 48 px at once; Thomas asked for this to feel more polished.
    /// </summary>
    private IEnumerable<Motion.Tween> MenuItemsIn()
    {
        int i = 0;
        foreach (var item in MenuItems())
        {
            if (item.RenderTransform is not TranslateTransform shift) item.RenderTransform = shift = new TranslateTransform();
            int delay = 40 + i++ * 30;
            yield return new Motion.Tween(shift, "X", -24, 0, 250, Motion.Curve.CubicOut, delay);
            yield return new Motion.Tween(item, "Opacity", 0, 1, 200, Motion.Curve.Linear, delay);
        }
    }

    private IEnumerable<UIElement> MenuItems() =>
        Nav.MenuItems.OfType<UIElement>().Concat(Nav.FooterMenuItems.OfType<UIElement>()).Where(e => e.Visibility == Visibility.Visible);

    // ---------- the NavigationView's own parts, so the page and the menu can move separately ----------

    private Grid _navContent, _navPane, _navToggle;

    /// <summary>Finds the template's page area, menu and menu button once. False if this NavigationView version names them differently.</summary>
    private bool FindNavParts()
    {
        if (_navContent != null) return true;
        var content = FindNamed<Grid>(Nav, "ContentGrid");
        var pane = FindNamed<Grid>(Nav, "PaneContentGrid");
        if (content == null || pane == null)
        {
            App.Event("motion.nav_parts", $"content={content != null}; pane={pane != null}");
            return false;
        }
        content.RenderTransform = new TranslateTransform();
        pane.RenderTransform = new TranslateTransform();
        _navContent = content;
        _navPane = pane;
        _navToggle = FindNamed<Grid>(Nav, "PaneToggleButtonGrid");
        return true;
    }

    private static T FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            if (item is T match && match.Name == name) return match;
            int count = VisualTreeHelper.GetChildrenCount(item);
            for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(item, i));
        }
        return null;
    }

    /// <summary>Puts the page area and menu back in place (after the opening motion, or if it was cut short).</summary>
    private void ResetNavParts()
    {
        if (_navContent == null) return;
        ((TranslateTransform)_navContent.RenderTransform).Y = 0;
        ((TranslateTransform)_navPane.RenderTransform).X = 0;
        _navContent.Opacity = 1;
        _navPane.Opacity = 1;
        if (_navToggle != null) _navToggle.Opacity = 1;
        foreach (var item in MenuItems())
        {
            item.Opacity = 1;
            if (item.RenderTransform is TranslateTransform shift) shift.X = 0;
        }
    }

    /// <summary>The up arrow, a click on the small video, or opening a video from a page: the full player.</summary>
    private void ExpandToPlayer(bool animate)
    {
        if (_path == null) return;
        bool fromShell = Shell.Visibility == Visibility.Visible;
        // Opened from a card on a page, the video grows out of that card's picture (OpenFrom, MainWindow.Pages.cs);
        // from the bottom card it grows out of its spot in the card (MainWindow.Polish.cs GrowVideoFrom)
        Windows.Foundation.Rect? cardVideo = animate ? _openFrom : null;
        _openFrom = null;
        if (cardVideo == null && _mini && animate && _uiSettings.AnimationsEnabled && VideoHost.ActualWidth > 0 && MiniBar.Visibility == Visibility.Visible)
            cardVideo = VideoHost.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, VideoHost.ActualWidth, VideoHost.ActualHeight));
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
            ResetNavParts();
            return;
        }
        // The page area slides up and fades away (Screenbox's direction) while the menu simply hides and the player
        // fades in over it; the title bar fades from see-through to black. The video layer sits above the page for
        // these 250 ms, so the page never needs a solid backing (that was a visible colour change).
        // Start values hold from this frame.
        Shell.IsHitTestVisible = false;
        Canvas.SetZIndex(VideoHost, 1);
        var controlsFade = ControlsOverlay.OpacityTransition;
        ControlsOverlay.OpacityTransition = null;
        var tweens = new List<Motion.Tween>
        {
            new(ControlsOverlay, "Opacity", 0, 1, 220),
            new(TitleBackdrop, "Opacity", 0, 1, 220),
        };
        // Growing out of the card it is already showing; opened from a page it fades in
        if (cardVideo != null) GrowVideoFrom(cardVideo.Value);
        else tweens.Add(new(VideoHost, "Opacity", 0, 1, 220));
        bool parts = FindNavParts();
        if (parts)
        {
            _navPane.Opacity = 0;
            tweens.Add(new((TranslateTransform)_navContent.RenderTransform, "Y", 0, -Math.Max(1, _navContent.ActualHeight), 250, Motion.Curve.EaseIn));
            tweens.Add(new(_navContent, "Opacity", 1, 0, 167, Motion.Curve.Linear));
            if (_navToggle != null) tweens.Add(new(_navToggle, "Opacity", 1, 0, 250, Motion.Curve.Linear));
        }
        else
        {
            tweens.Add(new((TranslateTransform)Shell.RenderTransform, "Y", 0, -Math.Max(1, Root.ActualHeight - 48), 250, Motion.Curve.EaseIn));
            tweens.Add(new(Shell, "Opacity", 1, 0, 200, Motion.Curve.Linear));
        }
        _ = Motion.Run(() =>
        {
            ControlsOverlay.OpacityTransition = controlsFade;
            if (motion != _shellMotion) return;
            if (!_mini)
            {
                Shell.Visibility = Visibility.Collapsed;
                Canvas.SetZIndex(VideoHost, 0);
            }
            if (parts) ResetNavParts();
            else { ((TranslateTransform)Shell.RenderTransform).Y = 0; Shell.Opacity = 1; }
            Shell.IsHitTestVisible = true;
        }, tweens.ToArray());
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
            await Task.Delay(300);
            App.Event("test.nav", $"parts={_navContent != null}; toggle={_navToggle != null}; contentY={(_navContent?.RenderTransform as TranslateTransform)?.Y}; contentOpacity={_navContent?.Opacity}; paneX={(_navPane?.RenderTransform as TranslateTransform)?.X}; paneOpacity={_navPane?.Opacity}; barY={((TranslateTransform)MiniBar.RenderTransform).Y}; videoY={((TranslateTransform)VideoHost.RenderTransform).Y}; shadow={MiniBar.Shadow != null}; titleHeight={TitleOverlay.Height}");
            // What a click on each bar control would reach (topmost element first)
            foreach (var control in new FrameworkElement[] { MiniPlayButton, MiniNextButton, MiniCloseButton, MiniVolumeButton, MiniSeek, MiniFullscreenButton, MiniMoreButton })
            {
                var centre = control.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(control.ActualWidth / 2, control.ActualHeight / 2));
                var hits = VisualTreeHelper.FindElementsInHostCoordinates(centre, Root).Take(4).Select(e => e.GetType().Name + ":" + (e as FrameworkElement)?.Name);
                App.Event("test.hit", $"{control.Name} at {centre.X:0},{centre.Y:0} -> {string.Join(", ", hits)}");
            }
            if (_tools != null && _path != null)
            {
                var cardFrames = await CardPreview.GetAsync(_tools.Ffmpeg, _path, CurrentLength);
                App.Event("test.cardpreview", $"frames={cardFrames?.Length ?? 0}; sizes={(cardFrames == null ? "" : string.Join(",", cardFrames.Select(f => new FileInfo(f).Length)))}");
            }
            await Task.Delay(1200);
            ExpandToPlayer(true);
            await Task.Delay(500);
            App.Event("test.expand", $"mini={_mini}; bar={MiniBar.Visibility}; video={VideoHost.ActualWidth}x{VideoHost.ActualHeight}; shell={Shell.Visibility}; controls={ControlsOverlay.Visibility}; titleHeight={TitleOverlay.Height}; titleButtons={PlayerTitleButtons.Visibility}; titleSize={TitleText.FontSize}; subtitle={SubtitleText.Visibility}; contentY={(_navContent?.RenderTransform as TranslateTransform)?.Y}; paneOpacity={_navPane?.Opacity}");
            // The folder list is a menu now, and menus get a lit edge while open
            ShowFolderList();
            await Task.Delay(400);
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot);
            App.Event("test.folderlist", $"popups={popups.Count}; presenter={string.Join(",", popups.Select(p => FindPresenter(p.Child)?.GetType().Name ?? "none"))}; edges={_edges.Count}; menuEdge={_edges.Any(e => e.Element is MenuFlyoutPresenter)}; trimIcon={(EditToggle.Content as FontIcon)?.Glyph == ""}");
            foreach (var p in popups) p.IsOpen = false;
            await Task.Delay(200);
            App.Event("test.folderlist_closed", $"edges={_edges.Count}; menuEdge={_edges.Any(e => e.Element is MenuFlyoutPresenter)}; posterOpacity={Poster.Opacity}; poster={Poster.Visibility}");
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

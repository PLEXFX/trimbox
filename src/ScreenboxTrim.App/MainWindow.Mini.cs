using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace ScreenboxTrim;

// The bottom player, like Screenbox's, and the motion between it and the full player.
//
// Opening a clip slides away the page while the player appears. Going back moves only the page and bottom
// player. The video stays visible in the bottom card and grows back out of it when expanded.
public sealed partial class MainWindow
{
    private const double MiniVideoWidth = 160, MiniBarHeight = 128, MiniBarGap = 12, MiniBarBottom = 10;
    private bool _mini;
    private int _paneMotion;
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
        Nav.Loaded += (_, _) => ConfigurePaneMotion();
        Nav.DisplayModeChanged += (_, _) => MovePaneContent(Nav.IsPaneOpen);
        Nav.PaneOpening += (_, _) => MovePaneContent(true);
        Nav.PaneClosing += (_, _) => MovePaneContent(false);
        Root.SizeChanged += (_, _) => UpdateMiniLayout();
    }

    private void EndMiniSeek()
    {
        if (!_miniSeekDragging) return;
        _miniSeekDragging = false;
        if (_scrubActive) EndScrub(_mini ? MiniSeek.Value : _currentSec);
    }

    /// <summary>
    /// The X: the bar and its video drop out of the window and fade (165 ms ease-in, the way Screenbox hides its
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
                Motion.EaseIn(MiniBar.RenderTransform, "Y", 0, drop, 165),
                Motion.EaseIn(MiniBarShadow.RenderTransform, "Y", 0, drop, 165),
                Motion.EaseIn(VideoHost.RenderTransform, "Y", 0, drop, 165),
                Motion.Linear(MiniBar, "Opacity", 1, 0, 165),
                Motion.Linear(MiniBarShadow, "Opacity", 1, 0, 165),
                Motion.Linear(VideoHost, "Opacity", 1, 0, 165));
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
        UpdateMiniLayout();
    }

    /// <summary>Full window, or the box on the left of the bottom bar (bar border 1 + padding 8).</summary>
    private void PlaceVideo(bool mini)
    {
        StopVideoBoundsAnimation();
        if (!mini && VideoHost.RenderTransform is TranslateTransform transform) transform.X = 0;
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
        VideoDirectoryContent.Padding = new Thickness(36, 4, 36, bottom);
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
        CancelExpandWait();
        App.Event("player.mini", "keepPlaying=" + _settings.KeepPlayingInBar);
        bool motion = animate && _uiSettings.AnimationsEnabled;
        _mini = true;
        int shellMotion = ++_shellMotion;
        Canvas.SetZIndex(Shell, 0);
        Shell.Opacity = 1;
        ((TranslateTransform)Shell.RenderTransform).Y = 0;
        Shell.IsHitTestVisible = true;
        Surface.Visibility = ControlsOverlay.Visibility = Visibility.Collapsed;
        OpeningRing.Visibility = Visibility.Collapsed;
        HideOsd();
        HideBadge();
        LoadDeferredLibrary();
        Shell.Visibility = Visibility.Visible;
        PlaceMiniBar();
        MiniBar.Visibility = Visibility.Visible;
        UpdatePagePadding();
        UpdateMiniBar();
        UpdatePlayIcon();
        UpdateChrome();
        ResetNavParts();

        if (!motion)
        {
            LoadRecent();
            return;
        }

        const int settleMs = 200;
        const double barOffset = 32;
        var page = FindNavParts() ? _navContent : Shell;
        var tweens = new List<Motion.Tween>
        {
            new((TranslateTransform)page.RenderTransform, "Y", -20, 0, settleMs, Motion.Curve.CubicOut),
            new(page, "Opacity", 0, 1, 140, Motion.Curve.Linear),
            new((TranslateTransform)MiniBar.RenderTransform, "Y", barOffset, 0, settleMs, Motion.Curve.CubicOut),
            new((TranslateTransform)VideoHost.RenderTransform, "Y", barOffset, 0, settleMs, Motion.Curve.CubicOut),
            new(MiniBar, "Opacity", 0, 1, 140, Motion.Curve.Linear),
            new(VideoHost, "Opacity", 0, 1, 140, Motion.Curve.Linear),
        };
        if (MiniBarShadow.RenderTransform is TranslateTransform shadow)
        {
            tweens.Add(new(shadow, "Y", barOffset, 0, settleMs, Motion.Curve.CubicOut));
            tweens.Add(new(MiniBarShadow, "Opacity", 0, 1, 140, Motion.Curve.Linear));
        }

        App.Event("motion.collapse", $"compact player; ms={settleMs}");
        MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = false;
        try
        {
            await Motion.Run(null, tweens.ToArray());
            if (shellMotion == _shellMotion && _mini) LoadRecent();
        }
        finally
        {
            MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = true;
        }
    }

    // Keep SplitView in charge of layout. Retune its page and clip together, only for
    // docked transitions. Leave other templates and the floating menu alone.
    private bool _smoothPane;

    private void ConfigurePaneMotion()
    {
        _smoothPane = false;
        var split = FindNamed<SplitView>(Nav, "RootSplitView");
        if (split == null || VisualTreeHelper.GetChildrenCount(split) == 0 ||
            VisualTreeHelper.GetChild(split, 0) is not FrameworkElement root) return;
        var frames = VisualStateManager.GetVisualStateGroups(root)
            .SelectMany(group => group.Transitions)
            .Where(t => (t.From, t.To) is ("ClosedCompactLeft", "OpenInlineLeft") or ("OpenInlineLeft", "ClosedCompactLeft"))
            .Where(t => t.Storyboard != null)
            .SelectMany(t => t.Storyboard.Children.OfType<DoubleAnimationUsingKeyFrames>())
            .SelectMany(a => a.KeyFrames.OfType<SplineDoubleKeyFrame>())
            .ToArray();
        if (frames.Length != 4) return;
        foreach (var frame in frames) frame.KeySpline = Motion.TravelSpline();
        _smoothPane = true;
        App.Event("motion.pane", "docked splines updated");
    }

    private void MovePaneContent(bool open)
    {
        var bar = (TranslateTransform)MiniBar.RenderTransform;
        var video = (TranslateTransform)VideoHost.RenderTransform;
        var shadow = MiniBarShadow.RenderTransform as TranslateTransform;
        if (_navContent?.RenderTransform is TranslateTransform page) page.X = 0;
        double barBefore = MiniBar.Margin.Left + bar.X;
        double oldMargin = MiniBar.Margin.Left;
        PlaceMiniBar(open);
        if (oldMargin == MiniBar.Margin.Left) return;
        _paneStop?.Invoke();
        _paneStop = null;
        int paneMotion = ++_paneMotion;
        double from = barBefore - MiniBar.Margin.Left;
        var tweens = new List<Motion.Tween> { new(bar, "X", from, 0, PaneMs, Motion.Curve.Travel) };
        if (shadow != null) tweens.Add(new(shadow, "X", from, 0, PaneMs, Motion.Curve.Travel));
        if (_mini) tweens.Add(new(video, "X", from, 0, PaneMs, Motion.Curve.Travel));
        video.X = 0;
        if (!Animate || MiniBar.Visibility != Visibility.Visible || Math.Abs(from) < 0.5)
        {
            foreach (var t in tweens) Motion.Set(t.Target, t.Property, 0);
            return;
        }
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        foreach (var t in tweens)
        {
            Motion.Set(t.Target, t.Property, t.From);
            var animation = Motion.Travel(t.Target, t.Property, t.From, 0, PaneMs);
            if (!_smoothPane)
                ((SplineDoubleKeyFrame)animation.KeyFrames[^1]).KeySpline = new KeySpline
                {
                    ControlPoint1 = new Windows.Foundation.Point(0, 0.35),
                    ControlPoint2 = new Windows.Foundation.Point(0.15, 1)
                };
            sb.Children.Add(animation);
        }
        void Finish()
        {
            foreach (var t in tweens) Motion.Set(t.Target, t.Property, 0);
            sb.Stop();
        }
        sb.Completed += (_, _) => { if (paneMotion == _paneMotion) { _paneStop = null; Finish(); } };
        _paneStop = Finish;
        sb.Begin();
    }

    /// <summary>WinUI's SplitView pane time (SplitViewPaneAnimationOpenPreDuration, 0.2 s), used both ways.</summary>
    private const int PaneMs = 200;
    private Action _paneStop;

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
    }

    /// <summary>The up arrow, a click on the small video, or opening a video from a page: the full player.</summary>
    private void ExpandToPlayer(bool animate)
    {
        if (_path == null) return;
        CancelExpandWait();
        bool fromShell = Shell.Visibility == Visibility.Visible;
        // Background work for the clip waits until this motion is over (MainWindow.Opening.cs)
        var motionDone = _openMotionDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Opened from a card on a page, the video grows out of that card's picture (OpenFrom, MainWindow.Pages.cs);
        // from the bottom card it grows out of its spot in the card (MainWindow.Polish.cs GrowVideoFrom)
        Windows.Foundation.Rect? cardVideo = animate ? _openFrom : null;
        // A page card's thumbnail fills its box (cropped); the bottom card shows the whole picture inside its box
        bool cardCover = cardVideo != null;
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
        if (!fromShell) { motionDone.TrySetResult(); return; }
        int motion = ++_shellMotion;
        if (!animate || !_uiSettings.AnimationsEnabled)
        {
            Shell.Visibility = Visibility.Collapsed;
            ResetNavParts();
            motionDone.TrySetResult();
            return;
        }
        MeasureOpenFrames(320, cardVideo != null ? (cardCover ? "card" : "bottom") : "zoom");
        // The page area slides up and fades away (Screenbox's direction) while the menu simply hides and the player
        // fades in over it; the title bar fades from see-through to black. The video layer sits above the page for
        // these 205 ms, so the page never needs a solid backing (that was a visible colour change).
        // Start values hold from this frame.
        Shell.IsHitTestVisible = false;
        Canvas.SetZIndex(VideoHost, 1);
        var controlsFade = ControlsOverlay.OpacityTransition;
        ControlsOverlay.OpacityTransition = null;
        // The play bar rises 24 px into place as it fades in, so the bar and its buttons come in with the video
        // (Thomas, 2026-12-09). Translation, not a RenderTransform: this panel has an OpacityTransition, and a
        // RenderTransform on it throws. The title buttons fade in a beat behind.
        RiseControlsIn();
        var tweens = new List<Motion.Tween>
        {
            new(ControlsOverlay, "Opacity", 0, 1, 180),
            new(PlayerTitleButtons, "Opacity", 0, 1, 200, Motion.Curve.EaseOut, 60),
            new(TitleBackdrop, "Opacity", 0, 1, 180),
        };
        // Growing out of the card it is already showing; with no card it zooms up gently from the middle as it fades in
        if (cardVideo != null) GrowVideoFrom(cardVideo.Value, cardCover);
        else
        {
            tweens.Add(new(VideoHost, "Opacity", 0, 1, 200));
            ZoomVideoIn();
        }
        bool parts = FindNavParts();
        if (parts)
        {
            _navPane.Opacity = 0;
            tweens.Add(new((TranslateTransform)_navContent.RenderTransform, "Y", 0, -Math.Max(1, _navContent.ActualHeight), 205, Motion.Curve.EaseIn));
            tweens.Add(new(_navContent, "Opacity", 1, 0, 140, Motion.Curve.Linear));
            if (_navToggle != null) tweens.Add(new(_navToggle, "Opacity", 1, 0, 205, Motion.Curve.Linear));
        }
        else
        {
            tweens.Add(new((TranslateTransform)Shell.RenderTransform, "Y", 0, -Math.Max(1, Root.ActualHeight - 48), 205, Motion.Curve.EaseIn));
            tweens.Add(new(Shell, "Opacity", 1, 0, 165, Motion.Curve.Linear));
        }
        _ = Motion.Run(() =>
        {
            ControlsOverlay.OpacityTransition = controlsFade;
            motionDone.TrySetResult();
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
            if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SWITCH_FILE") is { Length: > 0 } alternate)
            {
                await Task.Yield();
                string first = _path;
                OpenFile(alternate);
                await Task.Delay(40);
                OpenFile(first);
                int generation = _openGeneration;
                if (!await RequestEditAsync() || generation != _openGeneration || _path != first)
                    throw new InvalidOperationException("Early Trim did not open for the final clip.");
                await Task.Delay(1200);
                if (!_editing || _opening || _mp?.IsPlaying != true || _path != first || _firstSampleGeneration != generation)
                    throw new InvalidOperationException("Playback did not settle on the final clip.");
                App.Event("test.playback_switch", $"generation={generation}; playing=True; earlyTrim=True");
                return;
            }
            await Task.Delay(1500);
            for (int i = 0; i < 2; i++)
            {
                bool playing = _mp?.IsPlaying == true;
                ToggleFullscreen();
                await Task.Delay(250);
                if (!IsFullscreen) throw new InvalidOperationException("Full screen did not open.");
                ToggleFullscreen();
                await Task.Delay(250);
                if (IsFullscreen || (_mp?.IsPlaying == true) != playing)
                    throw new InvalidOperationException("Full screen did not restore the window and playback state.");
                App.Event("test.fullscreen", $"playing={playing}; restored={!IsFullscreen}");
                if (i == 0 && playing) PauseHere();
            }
            if (_mp?.IsPlaying == false) TogglePlay();
            await CollapseToMiniAsync(true);
            await Task.Delay(300);
            App.Event("test.back", $"mini={_mini}; bar={MiniBar.Visibility}; barLeft={MiniBar.Margin.Left}; video={VideoHost.ActualWidth}x{VideoHost.ActualHeight}; shell={Shell.Visibility}; playing={_mp?.IsPlaying}");
            if (Nav.DisplayMode == NavigationViewDisplayMode.Expanded)
            {
                bool paneOpen = Nav.IsPaneOpen;
                Nav.IsPaneOpen = !paneOpen;
                await Task.Delay(320);
                double expectedLeft = (paneOpen ? Nav.CompactPaneLength : Nav.OpenPaneLength) + MiniBarGap;
                var videoBounds = GetVideoBounds();
                if (Math.Abs(MiniBar.Margin.Left - expectedLeft) > 1 || Math.Abs(videoBounds.X - expectedLeft - 9) > 1)
                    throw new InvalidOperationException("The bottom player did not follow the navigation pane.");
                Nav.IsPaneOpen = paneOpen;
                await Task.Delay(320);
                App.Event("test.pane", $"closedAndOpened=true; barLeft={MiniBar.Margin.Left}; videoX={GetVideoBounds().X}");
            }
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
            await Task.Delay(60);
            App.Event("test.toast_glide", $"bottomMidway={Toast.Margin.Bottom:0.0}");
            await Task.Delay(340);
            App.Event("test.toast_trim", $"bottom={Toast.Margin.Bottom}; controls={ControlsOverlay.ActualHeight}; editBarOpacity={EditBar.Opacity}; seekShift={((TranslateTransform)SeekBar.RenderTransform).Y}");
            await ExitEditAsync(true);
            App.Event("test.trim", $"editing={_editing}; seekShift={((TranslateTransform)SeekBar.RenderTransform).Y}; keyframesReady={FileKeyframes != null}");
            await CollapseToMiniAsync(true);
            await Task.Delay(700);
            ShowToast("Test notice over the bottom player");
            await Task.Delay(300);
            App.Event("test.toast_mini", $"bottom={Toast.Margin.Bottom}");
            await CloseMiniAsync();
            await Task.Delay(100);
            App.Event("test.close", $"path={_path ?? "none"}; bar={MiniBar.Visibility}; videoOpacity={VideoHost.Opacity}; shell={Shell.Visibility}; page={_page}");
            ShowToast("Test notice on Home");
            await Task.Delay(300);
            App.Event("test.toast_home", $"bottom={Toast.Margin.Bottom}");
            App.Event("test.scrub", Telemetry.Scrub($@"Could not open C:\Users\{Environment.UserName}\Videos\My clip.mp4 or \\server\share\a.mkv from https://example.com/watch?v=1 for {Environment.UserName}"));
            var titleShot = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await titleShot.RenderAsync(TitleDrag);
            var px = await titleShot.GetPixelsAsync();
            using (var stream = File.Create(Path.Combine(App.DataDir, "title.png")).AsRandomAccessStream())
            {
                var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
                enc.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    (uint)titleShot.PixelWidth, (uint)titleShot.PixelHeight, 96, 96, System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(px));
                await enc.FlushAsync();
            }
            App.Event("test.title", string.Join(" | ", TitleText.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Select(r => $"'{r.Text}' {r.FontSize}")));
            App.Event("test.telemetry",$"available={Telemetry.Available}; on={Telemetry.IsOn}; notice={ReportsNotice.IsOpen}; privacyCard={PrivacyCard.Visibility}; title={Title}; dataDir={Path.GetFileName(App.DataDir)}");
        }
        catch (Exception ex) { App.Log("back test", ex); }
    }

    /// <summary>Title, previous and next, volume: everything on the bar that does not change every frame.</summary>
    private void UpdateMiniBar()
    {
        if (_path == null) return;
        SwapText(MiniTitle, Path.GetFileName(_path));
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

public sealed partial class MainWindow
{
    /// <summary>The play bar starts 24 px low and glides up over 240 ms as the player opens.</summary>
    private void RiseControlsIn()
    {
        ControlsOverlay.TranslationTransition = null;
        ControlsOverlay.Translation = new System.Numerics.Vector3(0, 24, 0);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            ControlsOverlay.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(240) };
            ControlsOverlay.Translation = System.Numerics.Vector3.Zero;
        });
    }
}

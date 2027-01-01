using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace ScreenboxTrim;

// The bottom player, like Screenbox's, and the motion between it and the full player.
//
// Opening and closing the full player (the video growing and shrinking) is in MainWindow.Transition.cs.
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
    /// The X: the bar and its video sink a little and fade (90 ms), then the video closes. The last frame of the
    /// motion and the close happen together, so nothing flickers back.
    /// </summary>
    private async Task CloseMiniAsync()
    {
        if (_closingMini || _saving || !_mini) return;
        _closingMini = true;
        int motion = ++_shellMotion, generation = _openGeneration;
        // Clicked while the bar was still arriving: it leaves from where it is
        double opacity = ShellValue(MiniBar, "Opacity"), y = ShellValue(MiniBar.RenderTransform, "Y");
        CancelShellMotion();
        MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = false;
        var stopping = Task.CompletedTask;
        try
        {
            // Start visual dismissal first; the asynchronous close stops the decoder off the UI thread.
            if (Animate)
                await RunShellMotion(() =>
                {
                    MiniBar.Visibility = Visibility.Collapsed;
                    VideoHost.Opacity = 0;
                }, BarTweens(opacity, 0, y, BarSink, BarOutMs));
            if (motion == _shellMotion && generation == _openGeneration) stopping = CloseVideoAsync();
        }
        finally
        {
            // The screen is already as it should be here. Only the decoder is still stopping, and a clip opened
            // during that time must be able to show the player.
            _closingMini = false;
            if (motion == _shellMotion || _path == null)
            {
                MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = true;
                foreach (var element in new FrameworkElement[] { MiniBar, MiniBarShadow, VideoHost })
                    if (element.RenderTransform is TranslateTransform moved) moved.Y = 0;
                MiniBar.Opacity = MiniBarShadow.Opacity = 1;
            }
        }
        await stopping;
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
        if (_mini && !_holdVideo) PlaceVideo(true);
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
            VideoHost.Opacity = _tileHidden ? 0 : 1;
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
            AudioArtBox.Margin = _audioWindow ? AudioWindowArtMargin : new Thickness(24);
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
        // A video still travelling into its box is placed by that motion; sliding it too would land it beside the box
        if (_mini && !_holdVideo) tweens.Add(new(video, "X", from, 0, PaneMs, Motion.Curve.Travel));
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

    private bool _backTestDone;

    /// <summary>Test only (SCREENBOXTRIM_TEST_BACK=1): after the first video plays, go back to the bar and up again, logging the layout.</summary>
    private async void RunBackTestOnce()
    {
        if (_backTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_BACK") != "1") return;
        _backTestDone = true;
        try
        {
            if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_MINIMOTION") == "1" && Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") != null)
            {
                await RunMiniMotionChecksAsync();
                return;
            }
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
            App.Event("test.nav", $"shellOpacity={Shell.Opacity}; barOpacity={MiniBar.Opacity}; barY={((TranslateTransform)MiniBar.RenderTransform).Y}; videoY={((TranslateTransform)VideoHost.RenderTransform).Y}; shadow={MiniBar.Shadow != null}; titleHeight={TitleOverlay.Height}");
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
            App.Event("test.expand", $"mini={_mini}; bar={MiniBar.Visibility}; video={VideoHost.ActualWidth}x{VideoHost.ActualHeight}; shell={Shell.Visibility}; controls={ControlsOverlay.Visibility}; titleHeight={TitleOverlay.Height}; titleButtons={PlayerTitleButtons.Visibility}; titleSize={TitleText.FontSize}; subtitle={SubtitleText.Visibility}; barOpacity={MiniBar.Opacity}; shellOpacity={Shell.Opacity}");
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
            App.Event("test.title", $"'{TitleText.Text}' {TitleText.FontSize}; stage='{StageText.Text}' {StageText.Visibility} {StageText.FontSize}");
            App.Event("test.telemetry",$"available={Telemetry.Available}; on={Telemetry.IsOn}; notice={ReportsNotice.IsOpen}; privacyCard={PrivacyCard.Visibility}; title={Title}; dataDir={Path.GetFileName(App.DataDir)}");
        }
        catch (Exception ex) { App.Log("back test", ex); }
    }

    /// <summary>Test only: behaves as if Windows animations were turned off, without touching the Windows setting.</summary>
    private static readonly bool TestReducedMotion = Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") != null &&
        Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_REDUCED_MOTION") == "1";

    // Disposable app-state integration test. Exercises the same methods as the buttons and Space.
    private async Task RunMiniMotionChecksAsync()
    {
        void Check(bool ok, string stage)
        {
            if (!ok) throw new InvalidOperationException("Mini motion failed: " + stage);
            App.Event("test.mini_motion", stage);
        }
        async Task WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        }
        // Every drawn frame: how visible the picture is, how low it sits and how big it is. The picture may only change
        // size while it cannot be seen, and must never be scaled.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double lastWidth = 0, lastAlpha = 1, lastAt = 0, worstResizeAlpha = 0, worstScale = 0;
        int drawn = 0;
        string stage = "start";
        void Track(object sender, object e)
        {
            if (_path == null) return;
            double alpha = ShellValue(VideoHost, "Opacity"), y = ShellValue(VideoHost.RenderTransform, "Y");
            double width = VideoHost.ActualWidth, at = clock.Elapsed.TotalMilliseconds;
            if (lastWidth > 0 && Math.Abs(width - lastWidth) > 1)
            {
                // The old size must already be invisible; the first frame at the new size may be one step into its fade
                worstResizeAlpha = Math.Max(worstResizeAlpha, Math.Max(lastAlpha, alpha - 0.2));
                App.Event("test.mini_motion.resize", $"stage={stage}; from={lastWidth:0}; to={width:0}; opacityBefore={lastAlpha:0.00}; opacityAfter={alpha:0.00}");
            }
            if (_videoVisual != null) worstScale = Math.Max(worstScale, Math.Abs(_videoVisual.Scale.X - 1));
            if (_shellStop != null)
                App.Event("test.mini_motion.frame", $"stage={stage}; t={at:0}; gap={at - lastAt:0.0}; picture={alpha:0.00}; y={y:0.0}; width={width:0}; bar={(MiniBar.Visibility == Visibility.Visible ? ShellValue(MiniBar, "Opacity") : 0):0.00}; still={MotionStill.Visibility}");
            drawn++;
            lastWidth = width; lastAlpha = alpha; lastAt = at;
        }
        await Task.Delay(1400);
        if (TestReducedMotion)
        {
            Check(_mp?.IsPlaying == true && !Animate, "playing; animations off");
            _settings.KeepPlayingInBar = true;
            var instant = CollapseToMiniAsync(true);
            Check(instant.IsCompleted && _mini && _shellStop == null && VideoHost.Opacity == 1 && MiniBar.Opacity == 1, "animations off: collapse is immediate");
            ExpandToPlayer(true);
            Check(!_mini && _shellStop == null && VideoHost.Opacity == 1 && Shell.Visibility == Visibility.Collapsed, "animations off: expand is immediate");
            TogglePlay();
            await Task.Delay(500);
            _ = CollapseToMiniAsync(true);
            await Task.Delay(900);
            Check(_mini && VideoHost.ActualWidth == MiniVideoWidth && MotionStillImage.Source != null, "animations off: paused thumbnail is covered");
            ExpandToPlayer(true);
            await Task.Delay(900);
            Check(!_mini && !_mp.IsPlaying && MotionStillImage.Source != null, "animations off: paused picture is covered");
            await CollapseToMiniAsync(true);
            await CloseMiniAsync();
            Check(_path == null && MiniBar.Visibility == Visibility.Collapsed && VideoHost.Opacity == 0, "animations off: X closes");
            App.Event("test.mini_motion_pass", "animations off: all checks passed");
            return;
        }
        Check(_mp?.IsPlaying == true && Animate, "playing; animations enabled");
        _settings.KeepPlayingInBar = true;
        int volume = _mp.Volume;
        CompositionTarget.Rendering += Track;
        try
        {
        long positionBefore = _mp.Time;
        stage = "collapse playing";
        await CollapseToMiniAsync(true);
        Check(_mini && MiniBar.Visibility == Visibility.Visible && VideoHost.ActualWidth == MiniVideoWidth && _mp.IsPlaying, "collapse playing");
        Check(VideoHost.Opacity == 1 && MiniBar.Opacity == 1 && ((TranslateTransform)VideoHost.RenderTransform).Y == 0, "bar and thumbnail settled");
        await Task.Delay(400);

        stage = "expand playing";
        ExpandToPlayer(true);
        await Task.Delay(900);
        Check(!_mini && _mp.IsPlaying && Shell.Visibility == Visibility.Collapsed && VideoHost.Opacity == 1 &&
              MotionStill.Visibility == Visibility.Collapsed && PlayerTitleButtons.Opacity == 1 && ControlsOverlay.Opacity > 0, "expand playing; live picture, controls back");
        Check(_mp.Time > positionBefore && _mp.Volume == volume, "playback moved on; volume unchanged");

        stage = "collapse turned back";
        double fullWidth = VideoHost.ActualWidth;
        var leaving = CollapseToMiniAsync(true);
        await Task.Delay(70);
        bool wasHeld = _holdVideo;
        double leftAt = ShellValue(VideoHost, "Opacity");
        ExpandToPlayer(true);
        double resumedAt = ShellValue(VideoHost, "Opacity");
        Check(!wasHeld || Math.Abs(leftAt - resumedAt) < 0.1, $"reverse carries on; held={wasHeld}; from={leftAt:0.00}; to={resumedAt:0.00}");
        await leaving;
        await Task.Delay(700);
        Check(!_mini && _mp.IsPlaying && Math.Abs(VideoHost.ActualWidth - fullWidth) < 1 && VideoHost.Opacity == 1 &&
              Shell.Visibility == Visibility.Collapsed && ControlsOverlay.Visibility == Visibility.Visible, "collapse turned back at once");
        await CollapseToMiniAsync(true);
        await Task.Delay(400);

        stage = "pause during expand";
        ExpandToPlayer(true);
        await WaitFor(() => !_mini && _shellStop != null);
        Check(!_mini && _shellStop != null, "expand in progress");
        TogglePlay();
        await Task.Delay(800);
        Check(!_mini && !_mp.IsPlaying && Shell.Visibility == Visibility.Collapsed &&
              VideoHost.ActualWidth >= MiniVideoWidth && VideoHost.Opacity == 1 &&
              MotionStill.Visibility == Visibility.Visible && MotionStillImage.Source != null, "paused DURING expand; stable full layout and still");
        stage = "paused";
        await CollapseToMiniAsync(true);
        Check(_mini && !_mp.IsPlaying && VideoHost.ActualWidth == MiniVideoWidth &&
              MotionStill.Visibility == Visibility.Visible, "collapse paused; correctly fitted still retained");
        ExpandToPlayer(true);
        await WaitFor(() => !_mini && _shellStop != null);
        await CollapseToMiniAsync(true);
        Check(_mini && !_mp.IsPlaying && MiniBar.IsHitTestVisible &&
              VideoHost.ActualWidth == MiniVideoWidth, "reverse expand while paused");
        ExpandToPlayer(true);
        await Task.Delay(700);
        Check(!_mini && !_mp.IsPlaying && Shell.Visibility == Visibility.Collapsed && MotionStillImage.Source != null, "expand paused");
        await Task.Delay(900);
        Check(MotionStillImage.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapSource sharp && sharp.PixelWidth >= FullStillWidth() - 1, "paused picture is sharp at full size");
        TogglePlay();
        await WaitFor(() => MotionStill.Visibility == Visibility.Collapsed);
        Check(_mp.IsPlaying && MotionStill.Visibility == Visibility.Collapsed, "resume releases still");
        await CollapseToMiniAsync(true);
        bool closePaused = Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_MINIMOTION_CLOSE_PAUSED") == "1";
        if (closePaused)
        {
            TogglePlay();
            await Task.Delay(200);
            Check(!_mp.IsPlaying, "paused before X");
        }
        stage = "close";
        var closeWatch = System.Diagnostics.Stopwatch.StartNew();
        var closing = CloseMiniAsync();
        await WaitFor(() => _path == null);
        App.Event("test.mini_motion.close", $"goneAfterMs={closeWatch.ElapsedMilliseconds}");
        await closing;
        Check(_path == null && MiniBar.Visibility == Visibility.Collapsed &&
              VideoHost.Opacity == 0 && MotionStill.Visibility == Visibility.Collapsed, closePaused ? "X closes paused" : "X closes playing");
        }
        finally { CompositionTarget.Rendering -= Track; }
        Check(drawn > 0 && worstResizeAlpha <= 0.03, $"picture only changes size unseen; worst opacity={worstResizeAlpha:0.00}; frames={drawn}");
        Check(worstScale < 0.001, "picture is never scaled");
        App.Event("test.mini_motion_pass", "all mini motion checks passed");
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

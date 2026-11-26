using System.Reflection;
using LibVLCSharp.Shared.Structures;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace ScreenboxTrim;

// The left menu (Home, Videos, Settings), Settings itself, subtitles, and going back.
public sealed partial class MainWindow
{
    private bool _loadingSettings;
    private string _page = "home";
    private bool _selectingNav;
    private DispatcherQueueTimerHolder _saveSoon;
    private static readonly float[] DefaultSpeeds = { 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f };

    private void WireHome()
    {
        _saveSoon = new DispatcherQueueTimerHolder(DispatcherQueue.CreateTimer(), TimeSpan.FromMilliseconds(600), () => _settings.Save());
        WireLibrary();
        BackButton.Click += (_, _) => GoBack();
        FolderListButton.Click += (_, _) => ShowFolderList();
        WireSettingsCards();
        CaptionsButton.Click += (_, _) => OnCaptionsClicked();

        _selectingNav = true;
        Nav.SelectedItem = NavHome;
        _selectingNav = false;
        Nav.SelectionChanged += (_, args) =>
        {
            if (_selectingNav) return;
            // Nothing selected means the search results page took over (the menu reports that a moment later): stay there
            if (args.SelectedItemContainer?.Tag is not string tag) return;
            OnNavigate(tag);
        };

        foreach (var s in DefaultSpeeds) SpeedCombo.Items.Add(s == 1f ? "Normal" : s.ToString("0.##") + "×");
        ResumeToggle.Toggled += (_, _) => { if (_loadingSettings) return; _settings.ResumePlayback = ResumeToggle.IsOn; if (!ResumeToggle.IsOn) _settings.Positions.Clear(); SaveSettingsSoon(); };
        KeepPlayingToggle.Toggled += (_, _) => { if (_loadingSettings) return; _settings.KeepPlayingInBar = KeepPlayingToggle.IsOn; SaveSettingsSoon(); };
        HoverPreviewToggle.Toggled += (_, _) => { if (_loadingSettings) return; _settings.HoverPreview = HoverPreviewToggle.IsOn; SaveSettingsSoon(); };
        ReplaceToggle.Toggled += (_, _) => { if (_loadingSettings) return; _settings.ReplaceOriginal = ReplaceToggle.IsOn; App.Event("settings.replace", ReplaceToggle.IsOn.ToString()); SaveSettingsSoon(); };
        SubtitlesToggle.Toggled += (_, _) => { if (_loadingSettings) return; _settings.SubtitlesOn = SubtitlesToggle.IsOn; SaveSettingsSoon(); };
        SpeedCombo.SelectionChanged += (_, _) =>
        {
            if (_loadingSettings || SpeedCombo.SelectedIndex < 0) return;
            _settings.DefaultSpeed = DefaultSpeeds[SpeedCombo.SelectedIndex];
            SaveSettingsSoon();
        };
        ChangeFolderButton.Click += async (_, _) => await PickRecentFolderAsync();
        VideosFolderButton.Click += async (_, _) => await PickRecentFolderAsync();
        VideosAddFolderButton.Click += async (_, _) => await PickRecentFolderAsync();
        HomeWelcomeOpenButton.Click += async (_, _) => await PickAsync();
        WireMusic();
        ResetFolderButton.Click += (_, _) => { _settings.RecommendedFolder = null; SaveSettingsSoon(); ShowSettingsValues(); LoadRecent(); };
        LogsButton.Click += (_, _) => OpenLogsFolder();
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        int plus = version.IndexOf('+');
        VersionText.Text = "Screenbox Trim " + (plus > 0 ? version[..plus] : version);
    }

    private void SaveSettingsSoon() => _saveSoon.Restart();

    // ---------- the left menu ----------

    private void OnNavigate(string tag) => ShowPage(tag, animate: true);

    /// <summary>Selects a menu item without running the navigation handler, then shows its page.</summary>
    private void SelectNav(string tag, bool animate = false)
    {
        _selectingNav = true;
        try { Nav.SelectedItem = tag switch { "videos" => NavVideos, "music" => NavMusic, "settings" => NavSettings, "search" => null, _ => NavHome }; }
        finally { _selectingNav = false; }
        ShowPage(tag, animate);
    }

    private FrameworkElement PageFor(string tag) => tag switch
    {
        "videos" => VideosPage, "music" => MusicPage, "settings" => SettingsPage, "search" => SearchPage, _ => HomePage,
    };


    /// <summary>
    /// Shows a page. Picked from the menu, the page comes in like Screenbox's pages do: it rises 28 px into place
    /// while fading in (300 ms strong ease-out, fade 200 ms). Without Windows animations it just appears.
    /// </summary>
    private void ShowPage(string tag, bool animate = false)
    {
        if (_page == "settings" && tag != "settings") _settings.Save();
        bool changed = _page != tag;
        string previous = _page;
        _page = tag;
        HomePage.Visibility = tag == "home" ? Visibility.Visible : Visibility.Collapsed;
        VideosPage.Visibility = tag == "videos" ? Visibility.Visible : Visibility.Collapsed;
        MusicPage.Visibility = tag == "music" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = tag == "search" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "settings") ShowSettingsValues();
        App.Event("nav.page", tag);
        UpdateChrome();
        if (!animate || !changed || !_uiSettings.AnimationsEnabled) return;
        // The page you leave fades out over 100 ms under the one coming in, instead of vanishing (Thomas, 2026-11-18)
        var leaving = PageFor(previous);
        leaving.Visibility = Visibility.Visible;
        leaving.IsHitTestVisible = false;
        _ = Motion.Run(() =>
        {
            leaving.Opacity = 1;
            leaving.IsHitTestVisible = true;
            if (_page != previous) leaving.Visibility = Visibility.Collapsed;
        }, new Motion.Tween(leaving, "Opacity", 1, 0, 100, Motion.Curve.Linear));
        if (tag == "settings")
        {
            var visible = SettingsContent.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible);
            _ = Motion.Run(null, SettingsEntrance(visible).ToArray());
            return;
        }
        FrameworkElement page = PageFor(tag);
        var tweens = new List<Motion.Tween>
        {
            new(page.RenderTransform, "Y", 28, 0, 300),
            new(page, "Opacity", 0, 1, 200, Motion.Curve.Linear),
        };
        // Home and Videos: the clip cards also come in one after another (MainWindow.Polish.cs)
        tweens.AddRange(CardsIn(tag, 40));
        _ = Motion.Run(null, tweens.ToArray());
    }

    // ---------- Settings motion ----------

    /// <summary>
    /// Screenbox's Settings entrance (SettingsPage.xaml: EntranceThemeTransition, 50 px, staggered): every card and
    /// group heading rises 50 px into place and fades in, one after another (300 ms cubic ease-out, 25 ms apart).
    /// Thomas asked for the stagger; it is his exception to the no-stagger rule.
    /// </summary>
    private static IEnumerable<Motion.Tween> SettingsEntrance(IEnumerable<FrameworkElement> children, int startDelay = 0)
    {
        int i = 0;
        foreach (var child in children)
        {
            if (child.RenderTransform is not TranslateTransform shift) child.RenderTransform = shift = new TranslateTransform();
            int delay = startDelay + Math.Min(i++, 12) * 25;
            yield return new Motion.Tween(shift, "Y", 50, 0, 300, Motion.Curve.CubicOut, delay);
            yield return new Motion.Tween(child, "Opacity", 0, 1, 200, Motion.Curve.Linear, delay);
        }
    }

    /// <summary>Each Settings card lifts 2 px while the mouse is over it and settles back when it leaves (150 ms).</summary>
    private void WireSettingsCards()
    {
        var cardStyle = (Style)Root.Resources["SettingCard"];
        foreach (var card in SettingsContent.Children.OfType<Grid>().Where(g => g.Style == cardStyle))
        {
            // The plain move transform (the one the rise-in uses), never Translation: a lifted element can stop taking clicks
            if (card.RenderTransform is not TranslateTransform shift) card.RenderTransform = shift = new TranslateTransform();
            void Lift(bool up)
            {
                double to = up ? -2 : 0;
                if (!_uiSettings.AnimationsEnabled || Math.Abs(shift.Y - to) < 0.01) { shift.Y = to; return; }
                _ = Motion.Run(null, new Motion.Tween(shift, "Y", shift.Y, to, 150, Motion.Curve.CubicOut));
            }
            card.PointerEntered += (_, e) => { if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) Lift(true); };
            card.PointerExited += (_, _) => Lift(false);
            card.PointerCanceled += (_, _) => Lift(false);
        }
    }

    // ---------- going back ----------

    private bool _navigatingBack;
    private async void GoBack()
    {
        if (_navigatingBack || _closing || _saving) return;
        _navigatingBack = true;
        try
        {
            if (IsFullscreen) await FadeBackAsync(() => { ToggleFullscreen(); return Task.CompletedTask; });
            else if (_editing) await ExitEditAsync(true);
            else if (_path != null && !_mini) await CollapseToMiniAsync(true);
        }
        catch (Exception ex) { App.Log("back navigation", ex); }
        finally { _navigatingBack = false; }
    }

    private async Task FadeBackAsync(Func<Task> change)
    {
        bool animate = _uiSettings.AnimationsEnabled;
        NavigationShade.IsHitTestVisible = true;
        try
        {
            NavigationShade.Opacity = 1;
            if (animate) await Motion.Play(Motion.Anim(NavigationShade, "Opacity", 0, 1, 60));
            await change();
            NavigationShade.Opacity = 0;
            if (animate && !_closing) await Motion.Play(Motion.Anim(NavigationShade, "Opacity", 1, 0, 100));
        }
        finally { NavigationShade.Opacity = 0; NavigationShade.IsHitTestVisible = false; }
    }

    /// <summary>Stops the video for good: the X on the bottom player, or deleting the open video.</summary>
    private async Task CloseVideoAsync()
    {
        if (_path == null || _saving) return;
        if (_editing && _plan != null && !_plan.IsUnchanged)
        {
            await ExitEditAsync();
            if (_editing || _closing) return;
        }
        App.Event("player.close", "Closed the video");
        RememberCurrentPosition();
        if (IsFullscreen) ToggleFullscreen();
        if (_editing) DiscardEditState();
        _openCts?.Cancel();
        ++_openGeneration;
        _opening = false;
        _waitingPlayback = null;
        _path = null;
        RefreshPlayingSong();
        UpdateMediaStatus();
        _info = null;
        SeekBar.Previews = null;
        _previews?.Dispose();
        _previews = null;
        HideOpening();
        HideToast();
        _mini = false;
        ++_shellMotion;
        Canvas.SetZIndex(Shell, 0);
        Shell.IsHitTestVisible = true;
        MiniBar.Visibility = Visibility.Collapsed;
        PlaceVideo(false);
        UpdatePagePadding();
        ShowVideoUi(false);
        // No page rebuild here: Home was refreshed when the video went into the bar, and rebuilding the cards
        // now made them blink and shift right as the bar closed.
        await _playbackGate.WaitAsync();
        try { await Task.Run(() => { try { _mp?.Stop(); } catch { } }); }
        finally { _playbackGate.Release(); }
    }

    private void RememberCurrentPosition()
    {
        if (_path == null || !_settings.ResumePlayback) return;
        double length = CurrentLength;
        // Near the start or the end there is nothing worth resuming
        long ms = _currentSec > 10 && (length <= 0 || _currentSec < length - 10) && !_ended ? (long)(_currentSec * 1000) : 0;
        _settings.RememberPosition(_path, ms);
        SaveSettingsSoon();
    }

    // ---------- settings ----------

    /// <summary>From the player, the video moves to the bottom player and Settings opens as a page.</summary>
    private async void OpenSettings()
    {
        if (_saving) return;
        if (_path != null && !_mini)
        {
            SelectNav("settings");
            await CollapseToMiniAsync(true);
        }
        else SelectNav("settings");
    }

    private void ShowSettingsValues()
    {
        _loadingSettings = true;
        ResumeToggle.IsOn = _settings.ResumePlayback;
        KeepPlayingToggle.IsOn = _settings.KeepPlayingInBar;
        HoverPreviewToggle.IsOn = _settings.HoverPreview;
        ReplaceToggle.IsOn = _settings.ReplaceOriginal;
        SubtitlesToggle.IsOn = _settings.SubtitlesOn;
        int speed = Array.FindIndex(DefaultSpeeds, s => Math.Abs(s - _settings.DefaultSpeed) < 0.01f);
        SpeedCombo.SelectedIndex = speed < 0 ? Array.IndexOf(DefaultSpeeds, 1f) : speed;
        FolderText.Text = _settings.RecommendedFolderOrDefault;
        ResetFolderButton.Visibility = string.IsNullOrEmpty(_settings.RecommendedFolder) ? Visibility.Collapsed : Visibility.Visible;
        MusicFolderText.Text = _settings.MusicFolderOrDefault;
        ResetMusicFolderButton.Visibility = string.IsNullOrEmpty(_settings.MusicFolder) ? Visibility.Collapsed : Visibility.Visible;
        _loadingSettings = false;
    }

    private async Task PickRecentFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        _settings.RecommendedFolder = folder.Path;
        SaveSettingsSoon();
        ShowSettingsValues();
        LoadRecent();
    }

    /// <summary>Title bar: back button, title text and caption button colors for whichever screen is showing.</summary>
    private void UpdateChrome()
    {
        bool video = _path != null && !_mini;
        PlayerTitleButtons.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        // Screenbox's player title: taller bar, the name in the 20 px subtitle style, no second line
        TitleOverlay.Height = video ? 56 : 48;
        TitleText.Style = (Style)Application.Current.Resources[video ? "SubtitleTextBlockStyle" : "BodyStrongTextBlockStyle"];
        UpdateTitleInsets();
        TitleOverlay.RequestedTheme = ElementTheme.Dark;
        // Over the pages the title bar is clear so the window's Mica shows; over the video it is black.
        // The black is its own layer so opening and closing a video can fade it.
        TitleOverlay.Background = new SolidColorBrush(Colors.Transparent);
        TitleBackdrop.Opacity = video ? 1 : 0;
        TitleScrim.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        if (!video) { TitleOverlay.Opacity = 1; TitleOverlay.Visibility = Visibility.Visible; }
        if (video)
        {
            TitleText.Text = Path.GetFileName(_path);
            SubtitleText.Visibility = Visibility.Collapsed;
        }
        else { TitleText.Text = "Screenbox Trim"; SubtitleText.Visibility = Visibility.Collapsed; }
        var bar = AppWindow.TitleBar;
        bar.ButtonForegroundColor = Colors.White;
        bar.ButtonHoverForegroundColor = Colors.White;
        bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
        bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A);
    }

    /// <summary>
    /// The list icon in the player's title bar (where Screenbox has its play queue): the videos in this folder, in
    /// play order, with a dot on the open one. Picking one opens it. The same kind of menu as the 3-dot menu
    /// (Thomas, 2026-11-18: the old list panel did not match the rest of the app).
    /// </summary>
    private void ShowFolderList()
    {
        if (_path == null || _saving) return;
        var paths = _siblings.Count > 0 ? _siblings : new List<string> { _path };
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        TrackMenu(menu);
        // A quiet heading with the count, like a group label
        menu.Items.Add(new MenuFlyoutItem { Text = paths.Count == 1 ? "In this folder" : $"In this folder ({paths.Count})", IsEnabled = false });
        menu.Items.Add(new MenuFlyoutSeparator());
        RadioMenuFlyoutItem current = null;
        foreach (var path in paths)
        {
            var pick = path;
            bool open = string.Equals(path, _path, StringComparison.OrdinalIgnoreCase);
            var item = new RadioMenuFlyoutItem { Text = Path.GetFileName(path), GroupName = "folder", IsChecked = open };
            item.Click += (_, _) => { if (!string.Equals(pick, _path, StringComparison.OrdinalIgnoreCase)) OpenFile(pick); };
            menu.Items.Add(item);
            if (open) current = item;
        }
        // Long folders: the open video is scrolled into view
        menu.Opened += (_, _) => current?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = false });
        menu.ShowAt(FolderListButton);
    }

    private void UpdateTitleInsets()
    {
        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        TitleDrag.Padding = new Thickness(PlayerTitleButtons.Visibility == Visibility.Visible ? 12 : 16, 0,
            Math.Max(16, AppWindow.TitleBar.RightInset / scale + 12), 0);
        TitleOverlay.Padding = new Thickness(AppWindow.TitleBar.LeftInset / scale, 0, 0, 0);
    }

    // ---------- subtitles (only the ones in the video, or a .srt beside it) ----------

    private List<TrackDescription> SubtitleTracks()
    {
        try { return _mp?.SpuDescription?.Where(t => t.Id >= 0).ToList() ?? new(); }
        catch (Exception ex) { App.Log("subtitle tracks", ex); return new(); }
    }

    /// <summary>When a video starts: subtitles on or off as chosen in Settings (or with the CC button last time).</summary>
    private void ApplySubtitles()
    {
        if (_mp == null) return;
        var tracks = SubtitleTracks();
        if (tracks.Count > 0)
        {
            int current = _mp.Spu;
            int want = _settings.SubtitlesOn ? (tracks.Any(t => t.Id == current) ? current : tracks[0].Id) : -1;
            if (current != want) _mp.SetSpu(want);
        }
        App.Event("subtitles.apply", $"tracks={tracks.Count}; wantOn={_settings.SubtitlesOn}; selected={_mp.Spu}");
        RefreshCaptionsButton();
    }

    private void OnSubtitleTracksChanged()
    {
        if (_opening || _path == null) return;
        ApplySubtitles();
    }

    private void OnCaptionsClicked()
    {
        var tracks = SubtitleTracks();
        if (_mp == null || tracks.Count == 0) { RefreshCaptionsButton(); return; }
        if (tracks.Count == 1)
        {
            bool on = _mp.Spu < 0;
            SetSubtitle(on ? tracks[0].Id : -1);
            return;
        }
        // Several tracks: pick one, or Off
        RefreshCaptionsButton();
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.TopEdgeAlignedRight };
        TrackMenu(menu);
        int current = _mp.Spu;
        var off = new RadioMenuFlyoutItem { Text = "Off", GroupName = "spu", IsChecked = current < 0 };
        off.Click += (_, _) => SetSubtitle(-1);
        menu.Items.Add(off);
        foreach (var t in tracks)
        {
            int id = t.Id;
            var item = new RadioMenuFlyoutItem { Text = string.IsNullOrWhiteSpace(t.Name) ? "Track " + id : t.Name, GroupName = "spu", IsChecked = current == id };
            item.Click += (_, _) => SetSubtitle(id);
            menu.Items.Add(item);
        }
        menu.ShowAt(CaptionsButton);
    }

    private void SetSubtitle(int id)
    {
        if (_mp == null) return;
        _mp.SetSpu(id);
        _settings.SubtitlesOn = id >= 0;
        SaveSettingsSoon();
        ShowOsd(id >= 0 ? "Subtitles on" : "Subtitles off");
        RefreshCaptionsButton();
    }

    private void RefreshCaptionsButton()
    {
        int count = _opening ? 0 : SubtitleTracks().Count;
        bool on = count > 0 && _mp != null && _mp.Spu >= 0;
        CaptionsButton.IsEnabled = count > 0;
        CaptionsButton.IsChecked = on;
        string tip = count == 0 ? "This video has no subtitles" : count > 1 ? "Subtitles" : on ? "Turn off subtitles" : "Turn on subtitles";
        ToolTipService.SetToolTip(CaptionsButton, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(CaptionsButton, tip);
    }
}

/// <summary>A restartable one-shot timer.</summary>
public sealed class DispatcherQueueTimerHolder
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
    public DispatcherQueueTimerHolder(Microsoft.UI.Dispatching.DispatcherQueueTimer timer, TimeSpan delay, Action action)
    {
        _timer = timer;
        _timer.Interval = delay;
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => action();
    }
    public void Restart() { _timer.Stop(); _timer.Start(); }
}

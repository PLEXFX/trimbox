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
        WireWindowsAndUpdates();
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
        // Off hides and ignores the saved spots instead of erasing them, so switching it back on brings them back (2026-12-09)
        ResumeToggle.Toggled += (_, _) =>
        {
            if (_loadingSettings) return;
            _settings.ResumePlayback = ResumeToggle.IsOn;
            SaveSettingsSoon();
            foreach (var video in _videoCache.Values) video.PositionChanged();
            _librarySignature = null;
        };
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
        WireArrowStep();
        ChangeFolderButton.Click += async (_, _) => await PickRecentFolderAsync();
        VideosFolderButton.Click += async (_, _) => await PickRecentFolderAsync(addToLibrary: true);
        VideosAddFolderButton.Click += async (_, _) => await PickRecentFolderAsync(addToLibrary: true);
        HomeWelcomeOpenButton.Click += async (_, _) => await PickAsync();
        WireMusic();
        ResetFolderButton.Click += (_, _) => { _settings.RecommendedFolder = null; SaveSettingsSoon(); ShowSettingsValues(); LoadRecent(); };
        WireReports();
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        int plus = version.IndexOf('+');
        VersionText.Text = "Trimbox " + (plus > 0 ? version[..plus] : version);
    }

    private void SaveSettingsSoon() => _saveSoon.Restart();

    /// <summary>"Beta" (or "Alpha") from the version's prerelease part; empty for a full release, so the label goes away by itself.</summary>
    private static readonly string StageLabel = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion switch
    {
        string v when v.Contains("-beta", StringComparison.OrdinalIgnoreCase) => "Beta",
        string v when v.Contains("-alpha", StringComparison.OrdinalIgnoreCase) => "Alpha",
        _ => "",
    };

    /// <summary>The title bar's app name, with the release stage beside it in small, faded text (a video's name never gets it).</summary>
    private void ShowAppTitle()
    {
        // Forget the video name shown last, so the same clip reopened replaces this text again (SwapText skips repeats)
        if (_textSwaps.TryGetValue(TitleText, out var swap)) _textSwaps[TitleText] = (swap.Token + 1, null);
        TitleText.Opacity = 1;
        TitleText.Text = "Trimbox";
        TitleColumn.Width = GridLength.Auto;
        StageText.Text = StageLabel;
        StageText.Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];
        StageText.Visibility = StageLabel.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Crash reports are off until the person says yes: once on Home ("Send reports" / "No thanks"),
    /// or any time in Settings > Privacy. Builds without keys (source builds) hide both and send nothing.
    /// </summary>
    private void WireReports()
    {
        // The Sentry test needs reports running before it sends; normal starts set them up beside the window
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SENTRY") == "1") Telemetry.Apply(_settings.ShareReports == true);
        else Telemetry.ApplyInBackground(_settings.ShareReports == true);
        PrivacyGroup.Visibility = PrivacyCard.Visibility = Telemetry.Available ? Visibility.Visible : Visibility.Collapsed;
        ReportsNotice.IsOpen = Telemetry.Available && _settings.ShareReports == null;
        void Choose(bool on)
        {
            _settings.ShareReports = on;
            SaveSettingsSoon();
            Telemetry.Apply(on);
            ReportsNotice.IsOpen = false;
            _loadingSettings = true;
            ReportsToggle.IsOn = on;
            _loadingSettings = false;
        }
        ReportsYesButton.Click += (_, _) => Choose(true);
        ReportsNoButton.Click += (_, _) => Choose(false);
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SENTRY") == "1") RunSentryTest();
        ReportsToggle.Toggled += (_, _) => { if (!_loadingSettings) Choose(ReportsToggle.IsOn); };
    }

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
    /// Screenbox switches the main page immediately; what moves is the page's own content (MainWindow.Entrance.cs):
    /// cards and rows rise and fade in one after another on Home, Videos and Music, and Settings' options do the same.
    /// </summary>
    private void ShowPage(string tag, bool animate = false)
    {
        if (_page == "settings" && tag != "settings") _settings.Save();
        bool changed = _page != tag;
        if (changed) CancelEntrance();
        _page = tag;
        HomePage.Visibility = tag == "home" ? Visibility.Visible : Visibility.Collapsed;
        VideosPage.Visibility = tag == "videos" ? Visibility.Visible : Visibility.Collapsed;
        MusicPage.Visibility = tag == "music" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = tag == "search" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "settings") ShowSettingsValues();
        App.Event("nav.page", tag);
        UpdateChrome();
        if (!animate || !changed || !Animate) return;
        if (tag == "settings") EnterStaggered(SettingsContent.Children.Where(c => c.Visibility == Visibility.Visible).ToList(), 32f);
        else if (tag is "home" or "videos" or "music") EnterStaggered(CollectCards(PageFor(tag)), 40f);
    }

    /// <summary>
    /// Settings cards behave like Windows 11's own Settings (Thomas, 2026-12-05: match stock Windows Settings, and the
    /// 2 px rise plus lit edge felt notchy): nothing moves, the card's fill just fades one step lighter while the
    /// mouse is on it (Windows' SettingsCard hover fill, ControlFillColorSecondary) and fades back when it leaves.
    /// The fade is a brush transition on the card itself, so a quick pass over several cards stays smooth.
    /// </summary>
    private void WireSettingsCards()
    {
        var cardStyle = (Style)Root.Resources["SettingCard"];
        var hover = (Microsoft.UI.Xaml.Media.Brush)Root.Resources["SettingCardHoverBrush"];
        foreach (var card in SettingsContent.Children.OfType<Grid>().Where(g => g.Style == cardStyle).ToList())
        {
            var rest = card.Background;
            if (Animate) card.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(167) };
            card.PointerEntered += (_, e) =>
            {
                if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) card.Background = hover;
            };
            card.PointerExited += (_, _) => card.Background = rest;
            card.PointerCanceled += (_, _) => card.Background = rest;
            card.PointerCaptureLost += (_, _) => card.Background = rest;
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
    /// <param name="keepWindow">Another file follows at once (a delete), so the compact audio window stays as it is.</param>
    private async Task CloseVideoAsync(bool keepWindow = false)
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
        _tick.Stop();
        HookFrames(false);
        RefreshPlayingSong();
        UpdateMediaStatus();
        _info = null;
        SeekBar.Previews = null;
        SeekBar.Chapters = Array.Empty<ScreenboxTrim.Engine.MediaChapter>();
        _previews?.Dispose();
        _previews = null;
        HideOpening();
        DropCover();
        HideToast();
        _mini = false;
        ++_shellMotion;
        ResetVideoMotion();
        Canvas.SetZIndex(Shell, 0);
        Shell.IsHitTestVisible = true;
        MiniBar.Visibility = Visibility.Collapsed;
        if (!keepWindow) ShowNormalWindowForPages();
        PlaceVideo(false);
        UpdatePagePadding();
        ShowVideoUi(false);
        LoadDeferredLibrary();
        // No page rebuild here: Home was refreshed when the video went into the bar, and rebuilding the cards
        // now made them blink and shift right as the bar closed.
        await _playbackGate.WaitAsync();
        try { await Task.Run(() => { try { _mp?.Stop(); } catch { } }); }
        finally { _playbackGate.Release(); }
    }

    private void RememberCurrentPosition()
    {
        if (_path == null || IsUrl(_path) || !_settings.ResumePlayback) return;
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
        ShowArrowStepValues();
        ReportsToggle.IsOn = _settings.ShareReports == true;
        int speed = Array.FindIndex(DefaultSpeeds, s => Math.Abs(s - _settings.DefaultSpeed) < 0.01f);
        SpeedCombo.SelectedIndex = speed < 0 ? Array.IndexOf(DefaultSpeeds, 1f) : speed;
        ResetFolderButton.Visibility = string.IsNullOrEmpty(_settings.RecommendedFolder) ? Visibility.Collapsed : Visibility.Visible;
        ResetMusicFolderButton.Visibility = string.IsNullOrEmpty(_settings.MusicFolder) ? Visibility.Collapsed : Visibility.Visible;
        _loadingSettings = false;
        _ = ShowFolderTextsAsync();
    }

    /// <summary>The folder lines check the disk, which can hang on an offline network drive, so that runs off the window's thread.</summary>
    private async Task ShowFolderTextsAsync()
    {
        try
        {
            var (videos, music) = await Task.Run(() => (_settings.RecommendedFolderOrDefault, _settings.MusicFolderOrDefault));
            if (_closing) return;
            FolderText.Text = videos;
            MusicFolderText.Text = music;
        }
        catch (Exception ex) { App.Log("settings folders", ex); }
    }

    private async Task PickRecentFolderAsync(bool addToLibrary = false)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        if (addToLibrary)
        {
            if (!_settings.VideoLibraryRoots().Contains(folder.Path, StringComparer.OrdinalIgnoreCase))
                (_settings.AdditionalVideoFolders ??= new()).Add(folder.Path);
        }
        else _settings.RecommendedFolder = folder.Path;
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
        TitleAppIcon.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
        TitleText.Style = (Style)Application.Current.Resources[video ? "SubtitleTextBlockStyle" : "BodyStrongTextBlockStyle"];
        UpdateTitleInsets();
        TitleOverlay.RequestedTheme = ElementTheme.Dark;
        // The title bar shares the page background until a video opens.
        // The black is its own layer so opening and closing a video can fade it.
        TitleOverlay.Background = new SolidColorBrush(Colors.Transparent);
        TitleBackdrop.Opacity = video ? 1 : 0;
        TitleScrim.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        if (!video) { TitleOverlay.Opacity = 1; TitleOverlay.Visibility = Visibility.Visible; }
        if (video)
        {
            StageText.Visibility = Visibility.Collapsed;
            TitleColumn.Width = new GridLength(1, GridUnitType.Star);
            SwapText(TitleText, Path.GetFileName(_path));
            SubtitleText.Visibility = Visibility.Collapsed;
        }
        else { ShowAppTitle(); SubtitleText.Visibility = Visibility.Collapsed; }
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

using System.Diagnostics;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ScreenboxTrim.Engine;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace ScreenboxTrim;

public sealed partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private LibVLC _lib;
    private MediaPlayer _mp;
    private MediaTools _tools;
    private bool _hardware;
    private Task _hardwareTask;
    private bool _closing, _opening;
    private Stopwatch _openWatch;
    private int _firstSampleGeneration = -1, _bufferBucket = -1;
    private int _openGeneration, _activeOpenGeneration;
    private long _startOnPlayingMs;
    private bool _autoplayOnPlaying = true;
    private CancellationTokenSource _openCts;
    private readonly SemaphoreSlim _playbackGate = new(1, 1);
    private List<string> _siblings = new();
    private Task<List<string>> _folderTask;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

    private string _path;          // the file that is open
    private MediaInfo _info;       // what ffprobe says about it
    private bool _ended;
    private bool _showRemaining;

    private DateTime _lastUserSeek = DateTime.MinValue;

    private readonly DispatcherQueueTimer _tick;
    private readonly DispatcherQueueTimer _idle;
    private readonly DispatcherQueueTimer _osdTimer;
    private readonly DispatcherQueueTimer _toastTimer;
    private bool _pointerOverControls;
    private int _menusOpen;

    private readonly Task<(string[] Options, bool Rebuild)> _coreReady;

    public MainWindow()
    {
        string startupFile = Environment.GetEnvironmentVariable("SCREENBOXTRIM_OPEN") ?? App.StartupFile;
        bool direct = !string.IsNullOrEmpty(startupFile);
        // Home and file launches can build the window while VLC loads.
        _coreReady = Task.Run(() =>
        {
            Core.Initialize();
            var options = WithPluginCache(Array.Empty<string>(), out bool rebuild);
            return (options, rebuild);
        });
        App.Trace("Window InitializeComponent begin");
        InitializeComponent();
        App.Trace("Window InitializeComponent complete");
        Title = "Trimbox";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "ScreenboxTrim.ico"));
        TitleAppIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(
            new Uri(Path.Combine(AppContext.BaseDirectory, "ScreenboxTrim.TitleIcon.png")));
        // Mica, like Screenbox: the wallpaper tints the window while it has focus and it turns flat grey when it does not.
        // Windows does the focus change itself. Root, the page area and the title bar are transparent to show it.
        if (!direct) SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleDrag);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        RestoreWindowPlace();
        _appSession = !direct;
        // A sound file from File Explorer: sized before the window is first shown, so it never appears large first
        if (direct && File.Exists(startupFile) && MediaFolder.IsAudioContent(startupFile)) EnterAudioWindow();

        try { _tools = MediaTools.Locate(); } catch (Exception ex) { App.Log("ffmpeg", ex); }

        Video.Initialized += OnVideoInitialized;

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(33);
        _tick.Tick += (_, _) => OnTick();
        _idle = DispatcherQueue.CreateTimer();
        _idle.Interval = TimeSpan.FromSeconds(3);
        _idle.IsRepeating = false;
        _idle.Tick += (_, _) => HideControlsIfIdle();
        _osdTimer = DispatcherQueue.CreateTimer();
        _osdTimer.IsRepeating = false;
        _osdTimer.Tick += (_, _) => HideOsd();
        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => HideToast();

        ApplyMotionSettings();
        _uiSettings.AnimationsEnabledChanged += OnAnimationSettingChanged;

        WireControls();
        WireSeek();
        WireEditor();
        WireHome();
        WireMini();
        WireReveal();
        WirePolish();
        if (!direct) WirePages();
        WireMediaControls();

        Closed += OnClosed;
        AppWindow.Closing += OnWindowClosing;
        // Buttons the narrower window drops or brings back slide the others into place (MainWindow.Pages.cs)
        Root.SizeChanged += (_, _) => { SlideRearranged(UpdateCompactLabels); UpdateTitleInsets(); };
        // Notices follow whatever is at the bottom: the player's controls (and their size) or the bottom player
        ControlsOverlay.SizeChanged += (_, _) => PlaceToast();
        ControlsOverlay.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => PlaceToast());
        MiniBar.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => PlaceToast());

        _settingVolume = true;
        VolumeSlider.Value = _settings.Muted ? 0 : _settings.Volume;
        _settingVolume = false;
        UpdateVolumeIcon();
        UpdateCompactLabels();
        UpdateChrome();
        UpdateTitleInsets();
        // Show the home page at once; a video opened from Explorer shows the player at once instead,
        // and plays as soon as the video engine is ready.
        if (string.IsNullOrEmpty(startupFile))
        {
            LoadRecent();
            LoadMusic();
        }
        else
        {
            _startupLibraryDeferred = true;
            // First paint is the player cover, not the library, on a direct file launch.
            Shell.Visibility = Visibility.Collapsed;
            VideoHost.Opacity = 1;
            PictureCover.Visibility = Visibility.Visible;
        }
        App.Event("startup.surface", $"shell={Shell.Visibility}; cover={PictureCover.Visibility}");
        UpdateRepeatButtons();
        if (!string.IsNullOrEmpty(startupFile))
        {
            RoutedEventHandler onLoaded = null;
            onLoaded = (_, _) =>
            {
                Root.Loaded -= onLoaded;
                // The file may have disappeared between the launch check and first layout.
                if (!IsUrl(startupFile) && !File.Exists(startupFile))
                {
                    ShowNormalWindowForPages();
                    PrepareLibraryChrome();
                    PictureCover.Visibility = Visibility.Collapsed;
                    VideoHost.Opacity = 0;
                    Shell.Visibility = Visibility.Visible;
                    LoadRecent();
                    LoadMusic();
                    ShowToast("That file is not there.");
                    return;
                }
                OpenFile(startupFile, directLaunch: true);
            };
            Root.Loaded += onLoaded;
        }
        // Videos double-clicked while Trimbox is open come here instead of starting a second app (SingleInstance.cs)
        RoutedEventHandler listen = null;
        listen = (_, _) =>
        {
            Root.Loaded -= listen;
            SingleInstance.OnOpen(file => DispatcherQueue.TryEnqueue(() => OpenFromAnotherStart(file)));
        };
        Root.Loaded += listen;
    }

    /// <summary>Another start of Trimbox handed over its file (empty: it was only started): come to the front and play it.</summary>
    private void OpenFromAnotherStart(string file)
    {
        if (_closing) return;
        App.Event("instance.handoff", string.IsNullOrEmpty(file) ? "no file" : file);
        // For a normal handoff, switch to the player before restoring/activating the window.
        // A save or unsaved trim still needs to show or prompt in the existing window first.
        bool openedBeforeActivation = !string.IsNullOrEmpty(file) && !_saving && (!_editing || _plan == null || _plan.IsUnchanged);
        if (openedBeforeActivation) OpenFile(file, directLaunch: true);
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
            Activate();
            SetForegroundWindow(WindowNative.GetWindowHandle(this));
        }
        catch (Exception ex) { App.Log("bring to front", ex); }
        if (string.IsNullOrEmpty(file) || openedBeforeActivation) return;
        if (_saving) { ShowToast("Finish or cancel the save first, then open the video again.", seconds: 6); return; }
        OpenFile(file, directLaunch: true);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    private PreviewFrames _previews;
    private TaskCompletionSource<string> _clipReady;
    private Task _probeTask;
    private bool _startupLibraryDeferred;

    private async Task DetectHardwareAsync()
    {
        if (_tools == null) return;
        _hardware = await _tools.HasHardwareHevcAsync();
    }

    private void OnAnimationSettingChanged(Windows.UI.ViewManagement.UISettings sender, Windows.UI.ViewManagement.UISettingsAnimationsEnabledChangedEventArgs args)
        => DispatcherQueue.TryEnqueue(ApplyMotionSettings);

    private void ApplyMotionSettings()
    {
        bool enabled = _uiSettings.AnimationsEnabled;
        foreach (var element in new UIElement[] { ControlsOverlay, TitleOverlay, SaveCard })
            element.OpacityTransition = enabled ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) } : null;
        SeekBar.AnimationsEnabled = enabled;
    }

    // ---------- window place ----------

    private void RestoreWindowPlace()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 640;
                presenter.PreferredMinimumHeight = 400;
            }
            AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Max(640, _settings.WindowWidth), Math.Max(400, _settings.WindowHeight)));
            if (_settings.WindowX != int.MinValue)
            {
                var pos = new Windows.Graphics.PointInt32(_settings.WindowX, _settings.WindowY);
                var area = DisplayArea.GetFromPoint(pos, DisplayAreaFallback.None);
                if (area != null) AppWindow.Move(pos);
            }
        }
        catch { }
    }

    private async void OnClosed(object sender, WindowEventArgs e)
    {
        App.Event("window.close", "Closing window");
        _closing = true;
        SingleInstance.Stop();
        CloseUpdates();
        _uiSettings.AnimationsEnabledChanged -= OnAnimationSettingChanged;
        _openCts?.Cancel();
        _keyPreloadCts?.Cancel();
        _sizeEstimator?.Cancel();
        try
        {
            // The compact audio size is never remembered: the next start gets the normal window
            if (_audioWindow)
            {
                _settings.WindowWidth = _normalPlace.Width;
                _settings.WindowHeight = _normalPlace.Height;
                _settings.WindowX = _normalPlace.X;
                _settings.WindowY = _normalPlace.Y;
            }
            else if (AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped)
            {
                _settings.WindowWidth = AppWindow.Size.Width;
                _settings.WindowHeight = AppWindow.Size.Height;
                _settings.WindowX = AppWindow.Position.X;
                _settings.WindowY = AppWindow.Position.Y;
            }
            _settings.Volume = (int)Math.Max(1, VolumeSlider.Value > 0 ? VolumeSlider.Value : _settings.Volume);
            RememberCurrentPosition();
            _settings.Save();
            _previews?.Dispose();
        }
        catch { }
        _saveCts?.Cancel();
        CloseMediaControls();
        _tick.Stop();
        _seekTimer?.Stop();
        HookFrames(false);
        await _playbackGate.WaitAsync();
        try
        {
            await Task.Run(() => { try { _mp?.Stop(); } catch { } _mp?.Dispose(); _lib?.Dispose(); });
        }
        finally { _playbackGate.Release(); Telemetry.Flush(); App.FinishDiagnostics(); }
    }

    // ---------- LibVLC ----------

    private async void OnVideoInitialized(object sender, InitializedEventArgs e)
    {
        App.Trace("VideoView initialized, creating LibVLC");
        // Without a plugin cache LibVLC opens all of its 300+ plugin files on every launch, which took
        // 36 s on a cold start. The first launch writes plugins.dat; later launches read only that file.
        var initWatch = Stopwatch.StartNew();
        var (cacheOptions, writingCache) = await _coreReady;
        if (_closing) return;
        App.Event("startup.core_ready", "waitMs=" + initWatch.ElapsedMilliseconds);
        // No on-screen messages from VLC: the stills taken during motion must not show its screenshot preview
        var options = (e.SwapChainOptions ?? Array.Empty<string>()).Concat(cacheOptions)
            .Append("--no-osd").Append("--no-snapshot-preview").ToArray();
        var lib = await Task.Run(() => new LibVLC(options));
        if (_closing) { lib.Dispose(); return; }
        _lib = lib;
        App.Event("startup.libvlc_ready", $"elapsedMs={initWatch.ElapsedMilliseconds}; wroteCache={writingCache}");
        _lib.Log += (_, message) =>
        {
            if (message.Level is LogLevel.Warning or LogLevel.Error) App.Event("vlc." + message.Level, message.Module + ": " + message.Message);
            // The graphics card's decoder broke and the picture is stuck (MainWindow.Recover.cs)
            if (message.Level == LogLevel.Error && IsDecoderBroken(message.Module, message.Message)) DispatchPlayback(() => RecoverFrozenVideo(message.Message));
            // The player says when the picture for a jump has been decoded: the next jump waits for this (MainWindow.Seek.cs)
            else if (message.Level == LogLevel.Debug && message.Message is "Received first picture" or "end of video preroll") OnFirstPicture();
            _vlcTrace?.Enqueue($"{Stopwatch.GetTimestamp()}|{message.Level}|{message.Module}|{message.Message}");
        };
        _mp = new MediaPlayer(_lib);
        Video.MediaPlayer = _mp;
        _mp.Volume = _settings.Muted ? 0 : _settings.Volume;
        _mp.Buffering += (_, e) =>
        {
            // The buffer is emptied at the start of every jump
            if (e.Cache < 1) OnPlayerStartedJump();
            int bucket = (int)(e.Cache / 25);
            if (Interlocked.Exchange(ref _bufferBucket, bucket) != bucket) App.Event("player.buffering", $"generation={_activeOpenGeneration}; cache={e.Cache:0}%");
        };
        _mp.TimeChanged += (_, e) => OnPlayerTime(e.Time);
        _mp.Playing += (_, _) => DispatchPlayback(OnPlaying);
        _mp.Paused += (_, _) => DispatchPlayback(UpdatePlayIcon);
        _mp.Stopped += (_, _) => DispatchPlayback(UpdatePlayIcon);
        _mp.EndReached += (_, _) => DispatchPlayback(OnEndReached);
        _mp.EncounteredError += (_, _) => DispatchPlayback(() => { _opening = false; HideOpening(); ShowToast("This video could not be played."); });
        _mp.ESAdded += (_, e) => { if (e.Type == TrackType.Text) DispatchPlayback(OnSubtitleTracksChanged); };
        _mp.ESDeleted += (_, e) => { if (e.Type == TrackType.Text) DispatchPlayback(OnSubtitleTracksChanged); };
        // A video picked while the engine was starting plays now
        var waiting = _waitingPlayback;
        _waitingPlayback = null;
        if (waiting != null && waiting.Generation == _openGeneration && !waiting.Token.IsCancellationRequested)
            _ = StartPlaybackAsync(waiting.Path, waiting.StartMs, waiting.Autoplay, waiting.Generation, waiting.Token);
    }

    private sealed record WaitingPlayback(string Path, long StartMs, bool Autoplay, int Generation, CancellationToken Token);
    private WaitingPlayback _waitingPlayback;

    /// <summary>Adds --reset-plugins-cache when plugins.dat is missing or older than the VLC core, so LibVLC writes it once.</summary>
    private static string[] WithPluginCache(string[] options, out bool writingCache)
    {
        writingCache = false;
        try
        {
            string root = Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64");
            string plugins = Path.Combine(root, "plugins"), cache = Path.Combine(plugins, "plugins.dat"), core = Path.Combine(root, "libvlccore.dll");
            if (!Directory.Exists(plugins)) return options;
            writingCache = !File.Exists(cache) || (File.Exists(core) && File.GetLastWriteTimeUtc(cache) < File.GetLastWriteTimeUtc(core));
            string manifest = Path.Combine(plugins, "ScreenboxTrim.cache.sha256");
            if (File.Exists(manifest) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_PLUGIN_PATH")))
            {
                var hashes = File.ReadAllLines(manifest);
                if (hashes.Length == 2 && File.Exists(core) && File.Exists(cache)
                    && MatchesSha256(core, hashes[0]) && MatchesSha256(cache, hashes[1]))
                {
                    // Velopack changes timestamps during packaging or extraction. The verified bundled
                    // cache already indexes these plugins, so VLC does not need to scan the directory.
                    writingCache = false;
                    App.Event("startup.plugin_cache", "using verified packaged plugins.dat");
                    return (options ?? Array.Empty<string>()).Append("--no-plugins-scan").ToArray();
                }
                App.Event("startup.plugin_cache", "packaged cache failed verification");
                writingCache |= File.GetLastWriteTimeUtc(cache) <= File.GetLastWriteTimeUtc(manifest);
            }
            App.Event("startup.plugin_cache", writingCache ? "writing plugins.dat" : "using plugins.dat");
        }
        catch (Exception ex) { App.Log("plugin cache", ex); }
        return writingCache ? (options ?? Array.Empty<string>()).Append("--reset-plugins-cache").ToArray() : options;
    }

    private static bool MatchesSha256(string path, string expected)
    {
        using var stream = File.OpenRead(path);
        string actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    private void DispatchPlayback(Action action)
    {
        int generation = _activeOpenGeneration;
        DispatcherQueue.TryEnqueue(() => { if (!_closing && generation == _openGeneration) action(); });
    }

    private void OnPlaying()
    {
        if (_opening)
        {
            _opening = false;
            // Opening paused: pause first, then go to the start spot (see PauseHere for why in that order)
            if (!_autoplayOnPlaying) { _mp.SetPause(true); _pauseStamp = Stopwatch.GetTimestamp(); _mp.Time = _startOnPlayingMs; }
            else if (_startOnPlayingMs > 0) _mp.Time = _startOnPlayingMs;
            // VLC can reset the volume when a new video starts, so set it again
            _mp.Volume = (int)VolumeSlider.Value;
            if (Math.Abs(_mp.Rate - _settings.DefaultSpeed) > 0.01f) _mp.SetRate(_settings.DefaultSpeed);
            ApplySubtitles();
            RunBackTestOnce();
            RunScrubTestOnce();
            RunSnapTestOnce();
            RunCutPackTestOnce();
            RunPopupsTestOnce();
            RunRecoverTestOnce();
            RunTrimToolsTestOnce();
            RunTrimMotionTestOnce();
            App.Event("player.playing", $"generation={_openGeneration}; totalOpenMs={_openWatch?.ElapsedMilliseconds}");
            if (_isAudio || !_autoplayOnPlaying) _clipReady?.TrySetResult("playing");
        }
        HideOpening();
        _ended = false;
        // Playing moves the video on, so the last spot it was sent to no longer says where it is
        _seekSentMs = -1;
        UpdatePlayIcon();
        ShowControls();
    }

    private void HideOpening()
    {
        HideRing();
        // The picture stays until the first frame is really drawn (MainWindow.Opening.cs)
        CoverAfterPlaying();
    }

    private async void OnEndReached()
    {
        if (_path != null) { _settings.RememberPosition(_path, 0); SaveSettingsSoon(); }
        if (_editing) { _ended = true; UpdatePlayIcon(); return; }
        int generation = _openGeneration;
        if (_folderTask != null) await _folderTask;
        if (_closing || generation != _openGeneration) return;
        if (_settings.PlayMode == "one")
        {
            _ = StartPlaybackAsync(_path, 0, true, _openGeneration, _openCts.Token);
            return;
        }
        var next = _settings.PlayMode == "next" ? NeighbourPath(1) : null;
        if (next != null) { OpenFile(next, showPlayer: !_mini); return; }
        _ended = true;
        UpdatePlayIcon();
        ShowControls();
    }

    // ---------- opening ----------

    /// <param name="showPlayer">False keeps the bottom player when it is showing (next video, previous and next buttons on the bar).</param>
    public async void OpenFile(string path, long startMs = 0, bool autoplay = true, Microsoft.UI.Xaml.Media.ImageSource poster = null, bool showPlayer = true, bool directLaunch = false)
    {
        if (_closing || _saving) return;
        bool url = IsUrl(path);
        if (!url && !File.Exists(path)) { ShowToast("That file is not there."); return; }
        if (_editing && _plan != null && !_plan.IsUnchanged)
        {
            if (_exitingEdit) return;
            await ExitEditAsync();
            if (_editing || _closing) return;
        }
        if (_editing && _plan != null) DiscardEditState();
        // Remember where the previous video was left (not when a save reopens the same file)
        if (_path != null && !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase)) RememberCurrentPosition();
        // A web address is play only: it is not remembered in Recent or resumed
        if (!url) { _settings.AddRecentlyPlayed(path); SaveSettingsSoon(); }
        bool resumed = false;
        if (startMs == 0 && !url && _settings.ResumePlayback && _settings.Positions.TryGetValue(path, out var saved) && saved > 0)
        {
            startMs = saved;
            resumed = true;
        }
        SeekBar.Previews = null;
        _previews?.Dispose();
        _previews = null;
        if (_openCts != null) _ = _openCts.CancelAsync();
        _openWatch = Stopwatch.StartNew();
        _bufferBucket = -1;
        App.MediaContext(path);
        App.Context("Opening video");
        App.Event("open.request", path);
        var openCts = _openCts = new CancellationTokenSource();
        int generation = ++_openGeneration;
        if (_holdVideo)
        {
            ++_shellMotion;
            CancelShellMotion();
            _holdVideo = false;
            PlaceVideo(_mini);
            EndCollapseControls();
            MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = true;
        }
        ReleaseStill();
        var clipReady = _clipReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _probeTask = null;
        _path = path;
        if (!_tick.IsRunning) _tick.Start();
        RefreshPlayingSong();
        _info = null;
        // A save replaces the file under the same name, so cut points are always found again for each open
        if (_keyPreloadCts != null) _ = _keyPreloadCts.CancelAsync();
        _keyTask = null;
        // The size estimate belongs to the file that was open (a save replaces the file under the same name)
        _sizeEstimator?.Cancel();
        _sizeEstimator = null;
        _opening = true;
        _currentSec = startMs / 1000.0;
        SeekBar.Chapters = Array.Empty<MediaChapter>();
        SeekBar.Length = 0;
        TimeText.Text = "Opening...";
        _ended = false;
        bool stayMini = _mini && !showPlayer;
        CancelExpandWait();
        ShowRingSoon(hidden: stayMini);
        SetAudioMode(path, poster, generation);
        // directLaunch is set only for a start with a file and for one handed over by another start
        SizeWindowForOpen(external: directLaunch);
        ShowOpeningCover(poster, _isAudio, directLaunch);
        RefreshCaptionsButton();
        _siblings = new();
        _folderTask = ScanClipFolderAsync(path, generation, clipReady.Task, openCts.Token);
        _ = UpdateNeighbourButtonsAsync(path, generation);
        _ = LoadClipDetailsAsync(path, generation, clipReady.Task, openCts.Token);

        // The player shows at once. If the video engine is still starting, playback begins when it is ready.
        if (_mp != null) { _waitingPlayback = null; _ = StartPlaybackAsync(path, startMs, autoplay, generation, openCts.Token); }
        else { _waitingPlayback = new WaitingPlayback(path, startMs, autoplay, generation, openCts.Token); App.Event("player.waiting_for_engine", "generation=" + generation); }
        ResetSeek(startMs);

        // Opening from a page slides the page away to reveal the player, as in Screenbox
        if (stayMini) UpdateMiniBar();
        else if (directLaunch)
        {
            ExpandToPlayer(animate: false);
            App.Event("open.direct_player", $"shell={Shell.Visibility}; cover={PictureCover.Visibility}");
        }
        else if (ShouldWaitForPicture(poster)) BeginExpandWait(generation);
        else ExpandToPlayer(animate: true);
        if (resumed) ShowOsd("Resumed at " + MediaFolder.FormatTime(startMs / 1000.0));
        ShowControls();
        UpdateMediaStatus();
        UpdateMediaNeighbours();
        OfferDeleteOriginal(path);
        App.Trace("opened " + path);
    }

    private async Task<List<string>> ScanClipFolderAsync(string path, int generation, Task<string> ready, CancellationToken ct)
    {
        if (IsUrl(path)) return new();
        try
        {
            await ready.WaitAsync(ct);
            await WaitForOpenMotionAsync(ct);
            return await Task.Run(() =>
            {
                var watch = Stopwatch.StartNew();
                App.Event("folder.scan.start", "generation=" + generation);
                var paths = MediaFolder.Siblings(path);
                App.Event("folder.scan.complete", $"generation={generation}; elapsedMs={watch.ElapsedMilliseconds}; videos={paths.Count}");
                return paths;
            }, ct);
        }
        catch (OperationCanceledException) { return new(); }
        catch (Exception ex) { App.Log("folder scan", ex); return new(); }
    }

    private Task EnsureClipProbeAsync() => _probeTask ??= ProbeAsync(_path, _openGeneration, _openCts.Token);

    private async Task LoadClipDetailsAsync(string path, int generation, Task<string> ready, CancellationToken ct)
    {
        try
        {
            string trigger = await ready.WaitAsync(ct);
            await WaitForOpenMotionAsync(ct);
            if (_closing || generation != _openGeneration || ct.IsCancellationRequested) return;
            App.Event("open.background", $"generation={generation}; trigger={trigger}");
            _ = ShowMediaInfoAsync(path, generation);
            await EnsureClipProbeAsync();
            if (_closing || generation != _openGeneration || ct.IsCancellationRequested) return;
            if (_info is { Width: > 0, Duration: > 0 } info && !_isAudio && !IsUrl(path))
            {
                PreloadKeyframes(path);
                _previews = PreviewFrames.Create(_tools.Ffmpeg, path, info.Duration, info.Width, info.Height);
                SeekBar.Previews = _previews;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("clip background", ex); }
    }

    // Direct launches leave Home unloaded until the user actually shows it.
    private void PrepareLibraryChrome()
    {
        if (!_startupLibraryDeferred) return;
        _startupLibraryDeferred = false;
        WirePages();
        SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        RefreshDefaultPlayer();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PolishNavItems);
    }

    private void LoadDeferredLibrary(bool refreshRecent = true)
    {
        if (!_startupLibraryDeferred) return;
        PrepareLibraryChrome();
        if (refreshRecent) LoadRecent();
        LoadMusic();
    }

    private async Task ReleaseClipWorkAfterDelayAsync(TaskCompletionSource<string> ready, CancellationToken ct)
    {
        try
        {
            // A slow direct open can still be decoding at 750 ms. Give the first
            // picture priority. Explicit Trim always starts its own probe immediately.
            int fallbackMs = _directReveal == null ? 750 : 5000;
            await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(fallbackMs), ct);
        }
        catch (TimeoutException)
        {
            ready.TrySetResult("timeout");
        }
        catch (OperationCanceledException) { }
    }

    private async Task ProbeAsync(string path, int generation, CancellationToken ct)
    {
        if (_tools == null) return;
        var watch = Stopwatch.StartNew(); App.Event("probe.start", "generation=" + generation);
        try
        {
            var info = await _tools.ProbeAsync(path, ct);
            App.Event("probe.complete", $"generation={generation}; elapsedMs={watch.ElapsedMilliseconds}; duration={info.Duration:0.000}; size={info.SizeBytes}; video={info.VideoCodec}; dimensions={info.Width}x{info.Height}");
            if (_closing || generation != _openGeneration) return;
            _info = info;
            SeekBar.Length = info.Duration;
            SeekBar.Chapters = !_isAudio && !IsUrl(path) ? info.Chapters : Array.Empty<MediaChapter>();
            if (int.TryParse(Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_CHAPTER_COUNT"), out int expectedChapters))
                _ = CheckChaptersAsync(generation, expectedChapters);

        }
        catch (OperationCanceledException) { App.Event("probe.cancelled", "generation=" + generation); }
        catch (Exception ex) { App.Log("probe", ex); }
    }

    private async Task CheckChaptersAsync(int generation, int expected)
    {
        try
        {
            for (int i = 0; i < 30 && SeekBar.ActualWidth < 30; i++) await Task.Delay(100);
            if (_closing || generation != _openGeneration) return;
            SeekBar.CheckChapterTicks(expected);
            if (expected > 0)
            {
                SeekBar.IsEditing = true;
                try { SeekBar.CheckChapterTicks(0); }
                finally { SeekBar.IsEditing = false; }
                SeekBar.CheckChapterTicks(expected);
            }
            App.Event("test.chapters", $"passed; count={expected}");
        }
        catch (Exception ex) { App.Log("chapter test", ex); App.Event("test.chapters", "failed"); }
    }

    private void ShowVideoUi(bool video)
    {
        Shell.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
        // With the pages see-through, the full-size video must not show behind them
        VideoHost.Opacity = video ? 1 : 0;
        Surface.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        ControlsOverlay.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        UpdateChrome();
    }

    private string NeighbourPath(int step)
    {
        int i = _siblings.FindIndex(f => string.Equals(f, _path, StringComparison.OrdinalIgnoreCase));
        int next = i + step;
        return i >= 0 && next >= 0 && next < _siblings.Count ? _siblings[next] : null;
    }

    private async Task UpdateNeighbourButtonsAsync(string path, int generation)
    {
        PreviousButton.IsEnabled = NextButton.IsEnabled = false;
        var paths = await _folderTask;
        if (_closing || generation != _openGeneration) return;
        _siblings = paths;
        RefreshNeighbourButtons();
    }

    /// <summary>Previous and next are off while trimming, so the row never changes shape.</summary>
    private void RefreshNeighbourButtons()
    {
        PreviousButton.IsEnabled = !_editing && NeighbourPath(-1) != null;
        NextButton.IsEnabled = !_editing && NeighbourPath(1) != null;
        MiniPreviousButton.IsEnabled = NeighbourPath(-1) != null;
        MiniNextButton.IsEnabled = NeighbourPath(1) != null;
        UpdateMediaNeighbours();
    }

    private async Task StartPlaybackAsync(string path, long startMs, bool autoplay, int generation, CancellationToken ct)
    {
        bool entered = false;
        try
        {
            App.Event("player.open.queued", "generation=" + generation);
            await _playbackGate.WaitAsync(ct); entered = true;
            if (_closing || ct.IsCancellationRequested) return;
            _activeOpenGeneration = generation;
            _startOnPlayingMs = startMs; _autoplayOnPlaying = autoplay;
            _opening = true;
            var watch = Stopwatch.StartNew();
            bool software = _softwareDecode.Contains(path);
            App.Event("player.open.start", $"generation={generation}; processorDecode={software}");
            MarkPlayStart();
            bool ok = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                using var media = new Media(_lib, path, IsUrl(path) ? FromType.FromLocation : FromType.FromPath);
                if (software) media.AddOption(":avcodec-hw=none");
                return _mp.Play(media);
            }, ct);
            App.Event("player.open.returned", $"generation={generation}; elapsedMs={watch.ElapsedMilliseconds}; success={ok}");
            if (!_closing && generation == _openGeneration && _clipReady is { } ready)
            {
                if (ok && !ready.Task.IsCompleted) _ = ReleaseClipWorkAfterDelayAsync(ready, ct);
                else if (!ok) ready.TrySetResult("open_failed");
            }
            if (!_closing && generation == _openGeneration && !ok)
            {
                _opening = false; HideOpening();
                ShowToast("This video could not be played.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("open", ex);
            if (!_closing && generation == _openGeneration)
            {
                _opening = false; HideOpening();
                _clipReady?.TrySetResult("open_failed");
                ShowToast("This video could not be opened.");
            }
        }
        finally { if (entered) _playbackGate.Release(); }
    }

    private async Task PickAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.ViewMode = PickerViewMode.Thumbnail;
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        foreach (var ext in MediaFolder.VideoExtensions.Concat(MediaFolder.AudioExtensions)) picker.FileTypeFilter.Add(ext);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        _appSession = true;
        OpenFile(file.Path);
    }

    /// <summary>Open folder, like Screenbox: plays the folder's first video; Previous and Next walk through the rest.</summary>
    private async Task PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        var first = await Task.Run(() =>
        {
            try { return Directory.EnumerateFiles(folder.Path).Where(MediaFolder.IsVideo).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault(); }
            catch { return null; }
        });
        if (first != null) { _appSession = true; OpenFile(first); }
        else ShowToast("There are no videos in that folder.");
    }

    // ---------- wiring ----------

    private void WireControls()
    {
        OpenSplit.Click += async (_, _) => await PickAsync();
        OpenFilesItem.Click += async (_, _) => await PickAsync();
        OpenFolderItem.Click += async (_, _) => await PickFolderAsync();
        OpenUrlItem.Click += async (_, _) => await PickUrlAsync();
        PlayButton.Click += (_, _) => TogglePlay();
        PreviousButton.Click += (_, _) => OpenNeighbour(-1);
        NextButton.Click += (_, _) => OpenNeighbour(1);
        TimeButton.Click += (_, _) => { _showRemaining = !_showRemaining; UpdateTimeText(); };
        VolumeButton.Click += (_, _) => ToggleMute();
        VolumeSlider.ValueChanged += (_, e) => SetVolume((int)e.NewValue, fromSlider: true);
        FullscreenButton.Click += (_, _) => ToggleFullscreen();
        MoreButton.Click += (_, _) => ShowMoreMenu(MoreButton, null);
        RepeatButton.Click += (_, _) => CyclePlayMode();
        MiniRepeatButton.Click += (_, _) => CyclePlayMode();

        Surface.Tapped += (_, e) => { if (!_saving) { TogglePlay(); ShowBadge(_mp != null && _mp.IsPlaying ? "" : ""); } };
        Surface.DoubleTapped += (_, e) => { if (!_saving) ToggleFullscreen(); e.Handled = true; };
        Surface.RightTapped += (_, e) =>
        {
            if (_saving) return;
            ShowMoreMenu(Surface, e.GetPosition(Surface));
        };
        Root.PointerMoved += (_, _) => ShowControls();
        ControlsOverlay.PointerEntered += (_, _) => { _pointerOverControls = true; ShowControls(); };
        ControlsOverlay.PointerExited += (_, _) => { _pointerOverControls = false; RestartIdle(); };
        Root.PreviewKeyDown += OnKeyDown;
        // A focused button acts on Space when the key comes up, so the release is swallowed in the player too
        Root.PreviewKeyUp += (_, e) => { if (e.Key == VirtualKey.Space && IsPlayerShowing && e.OriginalSource is not TextBox) e.Handled = true; };

        Root.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "Open";
                DropOverlay.Visibility = Visibility.Visible;
            }
        };
        Root.DragLeave += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        Root.Drop += async (_, e) =>
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            if (_saving) return;
            var items = await e.DataView.GetStorageItemsAsync();
            var file = items.OfType<StorageFile>().FirstOrDefault();
            if (file != null) { _appSession = true; OpenFile(file.Path); }
        };
    }

    // ---------- playback ----------

    private void OpenNeighbour(int step)
    {
        if (_path == null || _saving) return;
        var next = NeighbourPath(step);
        if (next != null) OpenFile(next, showPlayer: !_mini);
    }

    private void TogglePlay()
    {
        if (_mp == null || _path == null) return;
        if (_ended)
        {
            _ended = false;
            long start = _editing && _plan != null ? (long)(_plan.KeptRanges()[0].Start * 1000) : 0;
            _ = StartPlaybackAsync(_path, start, true, _openGeneration, _openCts.Token);
            return;
        }
        // During a drag the video is held still: play/pause only decides what happens when the drag ends
        if (_scrubActive) { _scrubResume = !_scrubResume; UpdatePlayIcon(); ShowControls(); return; }
        _seekSentMs = -1;
        if (_mp.IsPlaying) PauseHere(); else _mp.SetPause(false);
        UpdatePlayIcon();
        ShowControls();
    }

    private void UpdatePlayIcon()
    {
        // A drag pauses the video underneath; the button keeps showing what it will do when the drag ends
        bool playing = _scrubActive ? _scrubResume : _mp != null && _mp.IsPlaying;
        string before = PlayIcon.Glyph;
        PlayIcon.Glyph = playing ? "" : "";
        ToolTipService.SetToolTip(PlayButton, playing ? "Pause (Space)" : "Play (Space)");
        MiniPlayIcon.Glyph = PlayIcon.Glyph;
        if (PlayIcon.Glyph != before) { PopIcon(PlayIcon); PopIcon(MiniPlayIcon); }
        UpdateMediaStatus();
    }

    // Jumping around the video (SeekToSeconds, dragging, the clock) lives in MainWindow.Seek.cs

    // ---------- repeat / auto play ----------

    private void CyclePlayMode()
    {
        _settings.PlayMode = _settings.PlayMode switch { "next" => "one", "one" => "off", _ => "next" };
        SaveSettingsSoon();
        UpdateRepeatButtons();
        SoftSwapIcon(RepeatIcon);
        SoftSwapIcon(MiniRepeatIcon);
        ShowOsd(_settings.PlayMode switch { "next" => "Auto play next", "one" => "Repeat this one", _ => "Auto play off" });
    }

    /// <summary>Accent when on: the repeat-all icon for "next", repeat-one for "one", plain for off.</summary>
    private void UpdateRepeatButtons()
    {
        string mode = _settings.PlayMode;
        string glyph = mode == "one" ? "\uE8ED" : "\uE8EE";
        string tip = mode switch
        {
            "next" => "Auto play: plays the next one in the folder",
            "one" => "Repeat: plays this one again",
            _ => "Auto play off: stops at the end",
        };
        foreach (var (button, icon) in new[] { (RepeatButton, RepeatIcon), (MiniRepeatButton, MiniRepeatIcon) })
        {
            icon.Glyph = glyph;
            if (mode == "off") icon.ClearValue(IconElement.ForegroundProperty);
            else icon.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(_uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentLight2));
            ToolTipService.SetToolTip(button, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(button, tip);
        }
    }

    private void SeekBy(double seconds, bool showMessage = true)
    {
        SeekToSeconds(_currentSec + seconds);
        if (showMessage) ShowOsd((seconds > 0 ? "+" : "-") + Math.Abs(seconds).ToString("0.##") + " s");
    }

    private double _currentSec;
    private double CurrentLength => _info?.Duration > 0 ? _info.Duration : (_mp?.Length ?? 0) / 1000.0;

    private void OnTick()
    {
        if (_mp == null || _path == null || _opening) { HookFrames(false); return; }
        long ms = _mp.Time;
        long now = Stopwatch.GetTimestamp();
        UpdateClock(ms, now);
        if (_firstSampleGeneration != _openGeneration && ms >= 0 && _playingNow)
        {
            _firstSampleGeneration = _openGeneration;
            App.Event("player.first_time_sample", $"generation={_openGeneration}; mediaTimeMs={ms}; totalOpenMs={_openWatch?.ElapsedMilliseconds}");
        }
        HookFrames(_playingNow && !_mini && ControlsOverlay.Opacity > 0);
        double length = CurrentLength;
        if (length > 0 && SeekBar.Length != length && _info == null) SeekBar.Length = length;
        // During a drag the pointer alone decides the position and the readout
        if (_scrubActive) return;
        double sec = Math.Max(0, ClockAt(now) / 1000.0);
        _currentSec = sec;
        UpdateMediaTimeline(throttled: true);
        // Minimized: nothing on screen to redraw. Trim still has to skip removed parts.
        if (!_editing && IsMinimized) { HookFrames(false); return; }
        if (_mini) { UpdateMiniProgress(); return; }
        SeekBar.Time = sec;
        UpdateTimeText();
        if (_editing) OnEditTick();
    }

    private bool IsMinimized => AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private void UpdateTimeText()
    {
        double length = CurrentLength;
        string text = _showRemaining
            ? "-" + MediaFolder.FormatTime(Math.Max(0, length - _currentSec)) + " / " + MediaFolder.FormatTime(length)
            : MediaFolder.FormatTime(_currentSec) + " / " + MediaFolder.FormatTime(length);
        if (TimeText.Text != text) TimeText.Text = text;
    }

    // ---------- volume ----------

    private bool _settingVolume;

    private void SetVolume(int volume, bool fromSlider = false)
    {
        if (_settingVolume) return;
        volume = Math.Clamp(volume, 0, 100);
        _settingVolume = true;
        try
        {
            if (!fromSlider) VolumeSlider.Value = volume;
            _settings.Muted = volume == 0;
            if (volume > 0) _settings.Volume = volume;
            if (_mp != null) _mp.Volume = volume;
        }
        finally { _settingVolume = false; }
        SaveSettingsSoon();
        UpdateVolumeIcon();
        if (fromSlider && _mp != null && _path != null) ShowOsd("Volume " + volume + "%");
    }

    private void ToggleMute()
    {
        if (VolumeSlider.Value > 0) { _settings.Volume = (int)VolumeSlider.Value; SetVolume(0); ShowOsd("Muted"); }
        else SetVolume(Math.Max(10, _settings.Volume));
    }

    private void UpdateVolumeIcon()
    {
        double v = VolumeSlider.Value;
        string before = VolumeIcon.Glyph;
        VolumeIcon.Glyph = v <= 0 ? "" : v < 34 ? "" : v < 67 ? "" : "";
        ToolTipService.SetToolTip(VolumeButton, v <= 0 ? "Unmute (M)" : "Mute (M)");
        MiniVolumeIcon.Glyph = VolumeIcon.Glyph;
        // Only when the icon itself changes (mute, or crossing a level), never on every small slider step
        if (VolumeIcon.Glyph != before) { SoftSwapIcon(VolumeIcon); SoftSwapIcon(MiniVolumeIcon); }
        ToolTipService.SetToolTip(MiniVolumeButton, v <= 0 ? "Unmute" : "Mute");
        if (Math.Abs(MiniVolume.Value - v) > 0.5)
        {
            _settingMini = true;
            try { MiniVolume.Value = v; } finally { _settingMini = false; }
        }
    }

    // ---------- full screen ----------

    private bool IsFullscreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    private void ToggleFullscreen()
    {
        if (_path == null) return;
        if (IsFullscreen) AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        else AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        FullscreenIcon.Glyph = IsFullscreen ? "" : "";
        ToolTipService.SetToolTip(FullscreenButton, IsFullscreen ? "Exit full screen (Esc)" : "Full screen (F)");
        TitleOverlay.Visibility = IsFullscreen ? Visibility.Collapsed : Visibility.Visible;
        ShowControls();
    }

    // ---------- controls that fade when idle ----------

    private bool KeepControlsVisible =>
        _path == null || _mini || _audioWindow || _editing || _saving || _pointerOverControls || _menusOpen > 0 || _mp == null || !_mp.IsPlaying;

    private void ShowControls()
    {
        // The bottom player has no play bar. A collapse may still be fading this one out, and the mouse moving then
        // brought it back at full strength over the bottom player for a frame
        if (_path == null || _mini) return;
        SetControlsFade(167);
        // The same the other way: while an open motion is fading the bar in, its value belongs to the motion.
        // Setting it here showed the whole bar at once, which the motion then took away again
        if (!ShellOwns(ControlsOverlay)) ControlsOverlay.Opacity = _saving ? 0.5 : 1;
        ControlsOverlay.IsHitTestVisible = !_saving;
        TitleOverlay.Opacity = 1;
        RestartIdle();
    }

    /// <summary>Screenbox's timing: the controls come back in 167 ms and fade away over 300 ms.</summary>
    private void SetControlsFade(int ms)
    {
        foreach (var element in new UIElement[] { ControlsOverlay, TitleOverlay })
            if (element.OpacityTransition is ScalarTransition fade && fade.Duration.TotalMilliseconds != ms) fade.Duration = TimeSpan.FromMilliseconds(ms);
    }

    private void RestartIdle()
    {
        _idle.Stop();
        _idle.Start();
    }

    private void HideControlsIfIdle()
    {
        if (KeepControlsVisible) return;
        SetControlsFade(300);
        ControlsOverlay.Opacity = 0;
        ControlsOverlay.IsHitTestVisible = false;
        TitleOverlay.Opacity = 0;
    }

    // ---------- on-screen messages ----------

    // Messages come in with a short fade and a small slide (160 ms ease-out) and leave with a quicker fade
    // (120 ms). One that is already showing only changes its text, so repeated volume or seek steps never flicker.
    // Without Windows animations they simply appear and disappear.
    private bool _osdShown, _badgeShown;
    private DispatcherQueueTimer _badgeTimer;
    private int _osdMotion, _badgeMotion, _toastMotion;

    private bool Animate => _uiSettings.AnimationsEnabled && !TestReducedMotion;

    private void ShowOsd(string text)
    {
        OsdText.Text = text;
        _osdTimer.Stop();
        _osdTimer.Interval = TimeSpan.FromMilliseconds(1100);
        _osdTimer.Start();
        if (_osdShown) return;
        _osdShown = true;
        int motion = ++_osdMotion;
        if (!Animate) { OsdMessage.Opacity = 1; return; }
        _ = Motion.Run(null,
            new Motion.Tween(OsdMessage, "Opacity", OsdMessage.Opacity, 1, 160),
            new Motion.Tween(OsdMessage.RenderTransform, "X", -8, 0, 160));
    }

    private void HideOsd()
    {
        if (!_osdShown) return;
        _osdShown = false;
        int motion = ++_osdMotion;
        if (!Animate) { OsdMessage.Opacity = 0; return; }
        _ = Motion.Run(null, new Motion.Tween(OsdMessage, "Opacity", OsdMessage.Opacity, 0, 120, Motion.Curve.Linear));
    }

    /// <summary>The play or pause mark in the middle: grows slightly from 90% as it fades in, fades out after 0.6 s.</summary>
    private void ShowBadge(string glyph)
    {
        OsdBadgeIcon.Glyph = glyph;
        if (_badgeTimer == null)
        {
            _badgeTimer = DispatcherQueue.CreateTimer();
            _badgeTimer.IsRepeating = false;
            _badgeTimer.Tick += (_, _) => HideBadge();
        }
        _badgeTimer.Stop();
        _badgeTimer.Interval = TimeSpan.FromMilliseconds(600);
        _badgeTimer.Start();
        if (_badgeShown) return;
        _badgeShown = true;
        ++_badgeMotion;
        if (!Animate) { OsdBadge.Opacity = 1; return; }
        var scale = (Microsoft.UI.Xaml.Media.ScaleTransform)OsdBadge.RenderTransform;
        _ = Motion.Run(null,
            new Motion.Tween(OsdBadge, "Opacity", OsdBadge.Opacity, 1, 140),
            new Motion.Tween(scale, "ScaleX", 0.9, 1, 140),
            new Motion.Tween(scale, "ScaleY", 0.9, 1, 140));
    }

    private void HideBadge()
    {
        if (!_badgeShown) return;
        _badgeShown = false;
        ++_badgeMotion;
        if (!Animate) { OsdBadge.Opacity = 0; return; }
        _ = Motion.Run(null, new Motion.Tween(OsdBadge, "Opacity", OsdBadge.Opacity, 0, 160, Motion.Curve.Linear));
    }

    private Func<Task> _toastAction;

    private void ShowToast(string text, string actionLabel = null, Func<Task> action = null, double seconds = 4, string glyph = null)
    {
        ToastText.Text = text;
        _toastAction = action;
        ToastAction.Content = actionLabel ?? "";
        ToastAction.Visibility = actionLabel == null ? Visibility.Collapsed : Visibility.Visible;
        ToastIcon.Glyph = glyph ?? "";
        ToastIcon.Visibility = glyph == null ? Visibility.Collapsed : Visibility.Visible;
        PlaceToast();
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
        // Already on screen and not leaving: only the words change. A notice that is fading out (a button on it
        // was just clicked) is caught where it is and brought back, so the new message never fades away with it.
        bool shown = Toast.Visibility == Visibility.Visible && !_toastHiding;
        bool wasHiding = _toastHiding;
        Toast.Visibility = Visibility.Visible;
        Toast.IsHitTestVisible = true;
        _toastHiding = false;
        ++_toastMotion;
        if (shown) return;
        var y = (Microsoft.UI.Xaml.Media.TranslateTransform)Toast.RenderTransform;
        StopToastMotion();
        if (!Animate) { Toast.Opacity = 1; y.Y = 0; return; }
        PlayToast(wasHiding ? Toast.Opacity : 0, 1, wasHiding ? y.Y : 10, 0, 160, linear: false, done: null);
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        _toastAction = null;
        if (Toast.Visibility != Visibility.Visible || _toastHiding) return;
        int motion = ++_toastMotion;
        Toast.IsHitTestVisible = false;
        _toastHiding = true;
        StopToastMotion();
        void Gone() { if (motion != _toastMotion) return; Toast.Visibility = Visibility.Collapsed; _toastHiding = false; }
        if (!Animate) { Gone(); return; }
        var y = (Microsoft.UI.Xaml.Media.TranslateTransform)Toast.RenderTransform;
        PlayToast(Toast.Opacity, 0, y.Y, 6, 120, linear: true, done: Gone);
    }

    /// <summary>The notice's one running animation, so a new one can stop it instead of both fighting over the same values.</summary>
    private Microsoft.UI.Xaml.Media.Animation.Storyboard _toastStoryboard;
    private bool _toastHiding;

    /// <summary>Stops the notice's animation where it is: the values on screen become the plain values.</summary>
    private void StopToastMotion()
    {
        var sb = _toastStoryboard;
        if (sb == null) return;
        var y = (Microsoft.UI.Xaml.Media.TranslateTransform)Toast.RenderTransform;
        double opacity = Toast.Opacity, offset = y.Y;
        _toastStoryboard = null;
        sb.Stop();
        Toast.Opacity = opacity;
        y.Y = offset;
    }

    private void PlayToast(double fromOpacity, double toOpacity, double fromY, double toY, int ms, bool linear, Action done)
    {
        var y = (Microsoft.UI.Xaml.Media.TranslateTransform)Toast.RenderTransform;
        // Start values first, so the first frame never shows the end pose (see Motion.Run)
        Toast.Opacity = fromOpacity;
        y.Y = fromY;
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(linear ? Motion.Linear(Toast, "Opacity", fromOpacity, toOpacity, ms) : Motion.Anim(Toast, "Opacity", fromOpacity, toOpacity, ms));
        sb.Children.Add(linear ? Motion.Linear(y, "Y", fromY, toY, ms) : Motion.Anim(y, "Y", fromY, toY, ms));
        sb.Completed += (_, _) =>
        {
            if (_toastStoryboard != sb) return;
            Toast.Opacity = toOpacity;
            y.Y = toY;
            _toastStoryboard = null;
            sb.Stop();
            done?.Invoke();
        };
        _toastStoryboard = sb;
        sb.Begin();
    }

    /// <summary>
    /// Notices sit 12 px above whatever is at the bottom right now (Thomas, 2026-12-05: one fixed high spot was too
    /// high): the bottom player, the player's controls (taller with Trim open), or 24 px above the window edge on the
    /// pages. A notice already on screen glides to its new height (160 ms, ease-out) instead of jumping.
    /// </summary>
    private void PlaceToast()
    {
        double bottom = _mini ? MiniBarHeight + MiniBarBottom + 12
            : _path != null && ControlsOverlay.Visibility == Visibility.Visible ? ControlsOverlay.ActualHeight + 12
            : 24;
        if (Math.Abs(_toastBottomTarget - bottom) < 0.5 && Math.Abs(Toast.Margin.Bottom - bottom) < 0.5) return;
        _toastBottomTarget = bottom;
        bool onScreen = Toast.Visibility == Visibility.Visible && !_toastHiding;
        if (!onScreen || !Animate)
        {
            StopToastGlide();
            Toast.Margin = new Thickness(0, 0, 0, bottom);
            return;
        }
        _toastGlideFrom = Toast.Margin.Bottom;
        _toastGlideStart = DateTime.UtcNow;
        if (!_toastGliding) { _toastGliding = true; Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += GlideToast; }
    }

    private double _toastBottomTarget = -1, _toastGlideFrom;
    private DateTime _toastGlideStart;
    private bool _toastGliding;

    private void GlideToast(object sender, object e)
    {
        double t = Math.Min(1, (DateTime.UtcNow - _toastGlideStart).TotalMilliseconds / 160);
        double eased = 1 - Math.Pow(1 - t, 3);
        Toast.Margin = new Thickness(0, 0, 0, _toastGlideFrom + (_toastBottomTarget - _toastGlideFrom) * eased);
        if (t >= 1) StopToastGlide();
    }

    private void StopToastGlide()
    {
        if (!_toastGliding) return;
        _toastGliding = false;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= GlideToast;
        Toast.Margin = new Thickness(0, 0, 0, _toastBottomTarget);
    }

    // ---------- keyboard ----------

    private static bool Down(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>The full player is on screen (not the pages, not the bottom player).</summary>
    private bool IsPlayerShowing => _path != null && !_mini;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_exitingEdit || e.OriginalSource is TextBox) return;
        if (!_saving && SeekBar.HandleHandleKey(e)) return;
        // In the player, Space is always play/pause, even when a button such as Compress or Trim still has focus
        // after a click (the button would otherwise "press" itself). Holding Space does not toggle repeatedly.
        if (e.Key == VirtualKey.Space && IsPlayerShowing)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown && !_saving) { TogglePlay(); ShowBadge(_mp != null && _mp.IsPlaying ? "" : ""); }
            return;
        }
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), alt = Down(VirtualKey.Menu);
        if (_navigatingBack) { e.Handled = true; return; }
        if (alt && e.Key == VirtualKey.Left) { GoBack(); e.Handled = true; return; }
        if (alt) return;
        var key = e.Key;
        App.Event("input.key", $"key={key}; ctrl={ctrl}; shift={shift}; editing={_editing}");

        if (_saving)
        {
            if (key == VirtualKey.Escape) _saveCts?.Cancel();
            return;
        }
        // Home, Videos and Settings (also with the bottom player) use normal keyboard navigation; only Ctrl+O is ours there
        if (_path == null || _mini)
        {
            if (key == VirtualKey.O && ctrl) { _ = PickAsync(); e.Handled = true; }
            else if (key == VirtualKey.F && ctrl) { FocusSearch(); e.Handled = true; }
            // Pasting a web link on Home opens the link box with it filled in (Thomas, 2026-12-05, Spec v11).
            // Not while typing in a box (search), where Ctrl+V pastes as usual.
            else if (key == VirtualKey.V && ctrl && e.OriginalSource is not TextBox && e.OriginalSource is not AutoSuggestBox
                     && PagesShowing() && HomePage.Visibility == Visibility.Visible)
            { e.Handled = true; _ = PasteLinkAsync(); }
            return;
        }

        bool onSlider = e.OriginalSource is Slider;
        // Trim's timeline zoom: Ctrl and + or -, Ctrl+0 for the whole video (plain + and - stay volume)
        if (_editing && ctrl && HandleZoomKey(key)) { e.Handled = true; return; }
        bool handled = true;
        switch (key)
        {
            case VirtualKey.O when ctrl: _ = PickAsync(); break;
            case VirtualKey.I when !ctrl && !shift: MarkAtPlayhead(start: true); break;
            case VirtualKey.O when !shift: MarkAtPlayhead(start: false); break;
            case VirtualKey.Space:
            case VirtualKey.K when !ctrl:
            case VirtualKey.P when !shift && !ctrl:
                if (_path != null) { TogglePlay(); ShowBadge(_mp != null && _mp.IsPlaying ? "" : ""); }
                break;
            case VirtualKey.Left when !onSlider: ArrowSeek(-1, ctrl, shift); break;
            case VirtualKey.Right when !onSlider: ArrowSeek(1, ctrl, shift); break;
            case VirtualKey.J: SeekBy(-10); break;
            case VirtualKey.L: SeekBy(10); break;
            case VirtualKey.Up when !onSlider:
            case (VirtualKey)187: // =/+
            case VirtualKey.Add:
                SetVolume((int)VolumeSlider.Value + 5); ShowOsd("Volume " + (int)VolumeSlider.Value + "%"); break;
            case VirtualKey.Down when !onSlider:
            case (VirtualKey)189: // -
            case VirtualKey.Subtract:
                SetVolume((int)VolumeSlider.Value - 5); ShowOsd("Volume " + (int)VolumeSlider.Value + "%"); break;
            case VirtualKey.M: ToggleMute(); break;
            // Search lives on the pages: the player goes down to the bottom card first
            case VirtualKey.F when ctrl: _ = SearchFromPlayerAsync(); break;
            case VirtualKey.F:
            case VirtualKey.F11: ToggleFullscreen(); break;
            case VirtualKey.Escape:
                // One step back each press: full screen, then the editor, then the open screen
                if (IsFullscreen) ToggleFullscreen();
                else if (_editing) ToggleEdit();
                else if (_path != null) _ = CollapseToMiniAsync(true);
                else handled = false;
                break;
            case (VirtualKey)190 when shift: ChangeSpeed(+1); break;   // >
            case (VirtualKey)188 when shift: ChangeSpeed(-1); break;   // <
            case (VirtualKey)190: FrameStep(+1); break;                // .
            case (VirtualKey)188: FrameStep(-1); break;                // ,
            case VirtualKey.Home: SeekToSeconds(0); break;
            case VirtualKey.End: SeekToSeconds(CurrentLength - 1); break;
            case VirtualKey.P when shift:
            case VirtualKey.PageUp: OpenNeighbour(-1); break;
            case VirtualKey.N when shift:
            case VirtualKey.PageDown: OpenNeighbour(1); break;
            case VirtualKey.S when shift: _ = SaveSnapshotAsync(); break;
            case VirtualKey.C when !ctrl && !shift: CutAtPlayhead(); break;
            case VirtualKey.E when !ctrl: ToggleEdit(); break;
            default:
                if (key >= VirtualKey.Number0 && key <= VirtualKey.Number9 && !ctrl)
                { SeekToSeconds(CurrentLength * (key - VirtualKey.Number0) / 10.0); break; }
                if (key >= VirtualKey.NumberPad0 && key <= VirtualKey.NumberPad9)
                { SeekToSeconds(CurrentLength * (key - VirtualKey.NumberPad0) / 10.0); break; }
                handled = HandleEditKey(key, ctrl, shift);
                break;
        }
        if (handled) e.Handled = true;
    }

    private void FrameStep(int direction)
    {
        if (_mp == null || _path == null || _scrubActive) return;
        if (direction > 0)
        {
            if (_mp.IsPlaying) PauseHere();
            _mp.NextFrame();
            // Stepping moves the video without a jump, so the player's own time is the truth again
            _seekSentMs = -1; _seekGuard = false;
        }
        else
        {
            if (_mp.IsPlaying) PauseForJump();
            SeekToSeconds((Math.Floor(_currentSec * Fps() + 0.0001) - 1 + 0.5) / Fps());
        }
    }

    // ---------- speed, aspect, snapshot ----------

    private static readonly float[] Speeds = { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f, 4f };

    private void ChangeSpeed(int direction)
    {
        if (_mp == null) return;
        int i = Array.FindIndex(Speeds, s => Math.Abs(s - _mp.Rate) < 0.01f);
        if (i < 0) i = Array.IndexOf(Speeds, 1f);
        i = Math.Clamp(i + direction, 0, Speeds.Length - 1);
        SetSpeed(Speeds[i]);
    }

    private void SetSpeed(float rate)
    {
        if (_mp == null) return;
        _mp.SetRate(rate);
        ShowOsd("Speed " + rate.ToString("0.##") + "×");
    }

    private async Task SaveSnapshotAsync()
    {
        if (_mp == null || _path == null) return;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Trimbox");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, Path.GetFileNameWithoutExtension(_path) + " " + MediaFolder.FormatTime(_currentSec).Replace(':', '-') + ".png");
            bool ok = await Task.Run(() => _mp.TakeSnapshot(0, file, 0, 0));
            ShowToast(ok ? "Saved the frame to Pictures\\Trimbox" : "Could not save the frame.");
        }
        catch (Exception ex) { App.Log("snapshot", ex); ShowToast("Could not save the frame."); }
    }

    // ---------- menus ----------

    private void TrackMenu(MenuFlyout menu)
    {
        menu.Opened += (_, _) => _menusOpen++;
        menu.Closed += (_, _) => { _menusOpen = Math.Max(0, _menusOpen - 1); RestartIdle(); };
        LightPopup(menu);
    }

    /// <summary>The 3-dot menu (and right click on the video). Only what has no button of its own.</summary>
    private void ShowMoreMenu(FrameworkElement anchor, Windows.Foundation.Point? at)
    {
        var menu = new MenuFlyout();
        TrackMenu(menu);
        bool has = _path != null && !_saving;
        bool onDisk = has && !IsUrl(_path);

        var open = new MenuFlyoutItem { Text = "Open a file", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+O" };
        open.Click += async (_, _) => await PickAsync();
        menu.Items.Add(open);
        var reveal = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new FontIcon { Glyph = "" }, IsEnabled = onDisk };
        reveal.Click += (_, _) => { if (_path != null) Process.Start("explorer.exe", "/select,\"" + _path + "\""); };
        menu.Items.Add(reveal);
        menu.Items.Add(new MenuFlyoutSeparator());

        var speed = new MenuFlyoutSubItem { Text = "Playback speed", Icon = new FontIcon { Glyph = "" }, IsEnabled = has };
        foreach (var s in Speeds)
        {
            var rate = s;
            var item = new RadioMenuFlyoutItem { Text = s == 1f ? "Normal" : s.ToString("0.##") + "×", GroupName = "speed", IsChecked = _mp != null && Math.Abs(_mp.Rate - s) < 0.01f };
            item.Click += (_, _) => SetSpeed(rate);
            speed.Items.Add(item);
        }
        menu.Items.Add(speed);
        menu.Items.Add(BuildArrowStepMenu());

        var aspect = new MenuFlyoutSubItem { Text = "Aspect ratio", Icon = new FontIcon { Glyph = "" }, IsEnabled = has };
        foreach (var (label, value) in new[] { ("Fit", (string)null), ("16:9", "16:9"), ("4:3", "4:3"), ("21:9", "21:9"), ("1:1", "1:1") })
        {
            var v = value;
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "aspect", IsChecked = _aspect == v };
            item.Click += (_, _) => { _aspect = v; if (_mp != null) _mp.AspectRatio = v; };
            aspect.Items.Add(item);
        }
        menu.Items.Add(aspect);

        var snap = new MenuFlyoutItem { Text = "Save current frame", Icon = new FontIcon { Glyph = "" }, IsEnabled = has, KeyboardAcceleratorTextOverride = "Shift+S" };
        snap.Click += async (_, _) => await SaveSnapshotAsync();
        menu.Items.Add(snap);
        menu.Items.Add(new MenuFlyoutSeparator());

        if (_lastSwap != null)
        {
            var undoSave = new MenuFlyoutItem { Text = "Undo last save", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+Z" };
            undoSave.Click += async (_, _) => await UndoSaveAsync();
            menu.Items.Add(undoSave);
        }
        var delete = new MenuFlyoutItem { Text = "Move to Recycle Bin", Icon = new FontIcon { Glyph = "" }, IsEnabled = onDisk };
        delete.Click += async (_, _) => { if (_path != null) await DeleteVideoAsync(_path); };
        menu.Items.Add(delete);
        var settings = new MenuFlyoutItem { Text = "Settings", Icon = new FontIcon { Glyph = "" } };
        settings.IsEnabled = !_editing;
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);

        if (at != null) menu.ShowAt(anchor, new FlyoutShowOptions { Position = at.Value });
        else
        {
            menu.Placement = FlyoutPlacementMode.TopEdgeAlignedRight;
            // The play bar's 3 dots turn upright while this menu is open (Spec v10)
            if (anchor is Button dots)
            {
                menu.Opening += (_, _) => TurnDots(dots, true);
                menu.Closed += (_, _) => TurnDots(dots, false);
            }
            menu.ShowAt(anchor);
        }
    }

    /// <summary>The editor's own overflow: the tools that do not fit on its bar.</summary>
    private void ShowEditMoreMenu()
    {
        if (_plan == null) return;
        var menu = new MenuFlyout();
        TrackMenu(menu);
        var join = new MenuFlyoutItem { Text = "Join with the next section", Icon = new FontIcon { Glyph = "" }, IsEnabled = _plan.PieceCount > 1 };
        join.Click += (_, _) => DoJoin(); menu.Items.Add(join);
        if (RedoButton.Visibility != Visibility.Visible)
        {
            var redo = new MenuFlyoutItem { Text = "Redo", Icon = new FontIcon { Glyph = "" }, IsEnabled = _plan.CanRedo, KeyboardAcceleratorTextOverride = "Ctrl+Y" };
            redo.Click += (_, _) => _plan?.Redo(); menu.Items.Add(redo);
        }
        var reset = new MenuFlyoutItem { Text = "Remove all cuts", Icon = new FontIcon { Glyph = "" }, IsEnabled = _plan.PieceCount > 1 || !_plan.IsUnchanged };
        reset.Click += (_, _) => _plan?.Reset(); menu.Items.Add(reset);
        menu.Placement = FlyoutPlacementMode.TopEdgeAlignedRight;
        menu.ShowAt(EditMoreButton);
    }

    private string _aspect;
}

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

    private string _path;          // the file that is open
    private MediaInfo _info;       // what ffprobe says about it
    private bool _ended;
    private bool _showRemaining;
    private string _pendingOpen;
    private long _pendingStartMs;

    // smooth playhead: LibVLC reports time in coarse steps, so fill in between
    private long _lastMpMs;
    private long _lastMpStamp;
    private DateTime _lastUserSeek = DateTime.MinValue;

    private readonly DispatcherQueueTimer _tick;
    private readonly DispatcherQueueTimer _idle;
    private readonly DispatcherQueueTimer _osdTimer;
    private readonly DispatcherQueueTimer _toastTimer;
    private bool _pointerOverControls;
    private int _menusOpen;

    public MainWindow()
    {
        InitializeComponent();
        Title = "Screenbox Trim";
        SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleDrag);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        RestoreWindowPlace();

        try { _tools = MediaTools.Locate(); } catch (Exception ex) { App.Log("ffmpeg", ex); }

        Core.Initialize();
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
        _osdTimer.Tick += (_, _) => { OsdMessage.Opacity = 0; OsdBadge.Opacity = 0; };
        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => HideToast();

        var fade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        ControlsOverlay.OpacityTransition = fade;
        TitleOverlay.OpacityTransition = fade;
        OsdMessage.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
        OsdBadge.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };

        WireControls();
        WireEditor();

        Closed += OnClosed;
        Root.SizeChanged += (_, _) => UpdateCompactLabels();

        _pendingOpen = Environment.GetEnvironmentVariable("SCREENBOXTRIM_OPEN") ?? App.StartupFile;
        VolumeSlider.Value = _settings.Muted ? 0 : _settings.Volume;
        UpdateVolumeIcon();
        _ = DetectHardwareAsync();
    }

    private async Task DetectHardwareAsync()
    {
        if (_tools == null) return;
        _hardware = await _tools.HasHardwareHevcAsync();
    }

    // ---------- window place ----------

    private void RestoreWindowPlace()
    {
        try
        {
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

    private void OnClosed(object sender, WindowEventArgs e)
    {
        try
        {
            if (AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped)
            {
                _settings.WindowWidth = AppWindow.Size.Width;
                _settings.WindowHeight = AppWindow.Size.Height;
                _settings.WindowX = AppWindow.Position.X;
                _settings.WindowY = AppWindow.Position.Y;
            }
            _settings.Volume = (int)Math.Max(1, VolumeSlider.Value > 0 ? VolumeSlider.Value : _settings.Volume);
            _settings.Save();
        }
        catch { }
        _saveCts?.Cancel();
        _tick.Stop();
        try { _mp?.Stop(); } catch { }
        _mp?.Dispose();
        _lib?.Dispose();
    }

    // ---------- LibVLC ----------

    private async void OnVideoInitialized(object sender, InitializedEventArgs e)
    {
        App.Trace("VideoView initialized, creating LibVLC");
        // The first launch on a PC builds LibVLC's plugin cache (several seconds), so keep it off the UI thread.
        var options = e.SwapChainOptions;
        _lib = await Task.Run(() => new LibVLC(options));
        App.Trace("LibVLC created");
        _mp = new MediaPlayer(_lib);
        Video.MediaPlayer = _mp;
        _mp.Volume = _settings.Muted ? 0 : _settings.Volume;
        _mp.Playing += (_, _) => DispatcherQueue.TryEnqueue(OnPlaying);
        _mp.Paused += (_, _) => DispatcherQueue.TryEnqueue(UpdatePlayIcon);
        _mp.Stopped += (_, _) => DispatcherQueue.TryEnqueue(UpdatePlayIcon);
        _mp.EndReached += (_, _) => DispatcherQueue.TryEnqueue(OnEndReached);
        _mp.EncounteredError += (_, _) => DispatcherQueue.TryEnqueue(() => { OpeningRing.IsActive = false; OpeningRing.Visibility = Visibility.Collapsed; ShowToast("This video could not be played."); });
        _tick.Start();
        if (!string.IsNullOrEmpty(_pendingOpen)) OpenFile(_pendingOpen, _pendingStartMs);
    }

    private void OnPlaying()
    {
        OpeningRing.IsActive = false;
        OpeningRing.Visibility = Visibility.Collapsed;
        _ended = false;
        UpdatePlayIcon();
        ShowControls();
    }

    private void OnEndReached()
    {
        if (_editing) { _ended = true; UpdatePlayIcon(); return; }
        var next = _path == null ? null : MediaFolder.Neighbour(_path, 1);
        if (next != null) { OpenFile(next); return; }
        _ended = true;
        UpdatePlayIcon();
        ShowControls();
    }

    // ---------- opening ----------

    public void OpenFile(string path, long startMs = 0, bool autoplay = true)
    {
        if (_mp == null) { _pendingOpen = path; _pendingStartMs = startMs; return; }
        if (!File.Exists(path)) { ShowToast("That file is not there."); return; }
        _pendingOpen = null;

        if (_editing && _plan != null) DiscardEditState();
        _path = path;
        _info = null;
        _ended = false;
        OpeningRing.Visibility = Visibility.Visible;
        OpeningRing.IsActive = true;

        using (var media = new Media(_lib, path, FromType.FromPath))
            _mp.Play(media);
        if (startMs > 0) _mp.Time = startMs;
        if (!autoplay) _mp.SetPause(true);
        _lastMpMs = startMs;
        _lastMpStamp = Stopwatch.GetTimestamp();

        TitleText.Text = Path.GetFileName(path);
        SubtitleText.Text = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
        SubtitleText.Visibility = Visibility.Visible;
        ShowVideoUi(true);
        UpdateNeighbourButtons();
        ShowControls();
        _ = ProbeAsync(path);
        App.Trace("opened " + path);
    }

    private async Task ProbeAsync(string path)
    {
        if (_tools == null) return;
        try
        {
            var info = await _tools.ProbeAsync(path);
            if (!string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) return;
            _info = info;
            SeekBar.Length = info.Duration;
        }
        catch (Exception ex) { App.Log("probe", ex); }
    }

    private void ShowVideoUi(bool video)
    {
        EmptyState.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
        Surface.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        ControlsOverlay.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        TitleScrim.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        // White caption buttons over the video; the system colors over the empty window
        var bar = AppWindow.TitleBar;
        bar.ButtonForegroundColor = video ? Colors.White : null;
        bar.ButtonHoverForegroundColor = video ? Colors.White : null;
        bar.ButtonHoverBackgroundColor = video ? Windows.UI.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : null;
        if (!video) { TitleText.Text = "Screenbox Trim"; SubtitleText.Visibility = Visibility.Collapsed; }
    }

    private void UpdateNeighbourButtons()
    {
        var path = _path;
        if (path == null) return;
        PreviousButton.IsEnabled = MediaFolder.Neighbour(path, -1) != null;
        NextButton.IsEnabled = MediaFolder.Neighbour(path, 1) != null;
    }

    private async Task PickAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.ViewMode = PickerViewMode.Thumbnail;
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        foreach (var ext in MediaFolder.VideoExtensions) picker.FileTypeFilter.Add(ext);
        var file = await picker.PickSingleFileAsync();
        if (file != null) OpenFile(file.Path);
    }

    // ---------- wiring ----------

    private void WireControls()
    {
        EmptyOpenButton.Click += async (_, _) => await PickAsync();
        PlayButton.Click += (_, _) => TogglePlay();
        PreviousButton.Click += (_, _) => OpenNeighbour(-1);
        NextButton.Click += (_, _) => OpenNeighbour(1);
        TimeButton.Click += (_, _) => { _showRemaining = !_showRemaining; UpdateTimeText(); };
        VolumeButton.Click += (_, _) => ToggleMute();
        VolumeSlider.ValueChanged += (_, e) => SetVolume((int)e.NewValue, fromSlider: true);
        TracksButton.Click += (_, _) => ShowTracksMenu();
        FullscreenButton.Click += (_, _) => ToggleFullscreen();
        MoreButton.Click += (_, _) => ShowMoreMenu(MoreButton, null);
        SeekBar.SeekRequested += OnSeekRequested;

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
            if (file != null) OpenFile(file.Path);
        };
    }

    // ---------- playback ----------

    private void OpenNeighbour(int step)
    {
        if (_path == null || _saving) return;
        var next = MediaFolder.Neighbour(_path, step);
        if (next != null) OpenFile(next);
    }

    private void TogglePlay()
    {
        if (_mp == null || _path == null) return;
        if (_ended)
        {
            OpenFile(_path, _editing ? (long)(_currentSec * 1000) : 0);
            return;
        }
        if (_mp.IsPlaying) _mp.SetPause(true); else _mp.SetPause(false);
        UpdatePlayIcon();
        ShowControls();
    }

    private void UpdatePlayIcon()
    {
        bool playing = _mp != null && _mp.IsPlaying;
        PlayIcon.Glyph = playing ? "" : "";
        ToolTipService.SetToolTip(PlayButton, playing ? "Pause (Space)" : "Play (Space)");
    }

    private void SeekToSeconds(double seconds, bool userInitiated = true)
    {
        if (_mp == null || _path == null) return;
        double length = CurrentLength;
        seconds = Math.Clamp(seconds, 0, Math.Max(0, length - 0.05));
        if (userInitiated) _lastUserSeek = DateTime.UtcNow;
        _lastMpMs = (long)(seconds * 1000);
        _lastMpStamp = Stopwatch.GetTimestamp();
        if (_ended) { OpenFile(_path, _lastMpMs, autoplay: false); return; }
        _mp.Time = _lastMpMs;
        SeekBar.Time = seconds;
        _currentSec = seconds;
        UpdateTimeText();
    }

    private void OnSeekRequested(double seconds, bool final)
    {
        SeekToSeconds(seconds);
        _currentSec = seconds;
        UpdateTimeText();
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
        if (_mp == null || _path == null) return;
        long ms = _mp.Time;
        long now = Stopwatch.GetTimestamp();
        if (ms != _lastMpMs && ms >= 0)
        {
            _lastMpMs = ms;
            _lastMpStamp = now;
        }
        double shown = _lastMpMs;
        if (_mp.IsPlaying)
        {
            double elapsed = (now - _lastMpStamp) * 1000.0 / Stopwatch.Frequency * Math.Max(0.1, _mp.Rate);
            shown += Math.Min(elapsed, 400);
        }
        double sec = Math.Max(0, shown / 1000.0);
        double length = CurrentLength;
        if (length > 0 && SeekBar.Length != length && _info == null) SeekBar.Length = length;
        _currentSec = sec;
        SeekBar.Time = sec;
        UpdateTimeText();
        if (_editing) OnEditTick();
    }

    private void UpdateTimeText()
    {
        double length = CurrentLength;
        TimeText.Text = _showRemaining
            ? "-" + MediaFolder.FormatTime(Math.Max(0, length - _currentSec)) + " / " + MediaFolder.FormatTime(length)
            : MediaFolder.FormatTime(_currentSec) + " / " + MediaFolder.FormatTime(length);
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
        VolumeIcon.Glyph = v <= 0 ? "" : v < 34 ? "" : v < 67 ? "" : "";
        ToolTipService.SetToolTip(VolumeButton, v <= 0 ? "Unmute (M)" : "Mute (M)");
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
        _path == null || _editing || _saving || _pointerOverControls || _menusOpen > 0 || _mp == null || !_mp.IsPlaying;

    private void ShowControls()
    {
        if (_path == null) return;
        ControlsOverlay.Opacity = 1;
        ControlsOverlay.IsHitTestVisible = true;
        TitleOverlay.Opacity = 1;
        RestartIdle();
    }

    private void RestartIdle()
    {
        _idle.Stop();
        _idle.Start();
    }

    private void HideControlsIfIdle()
    {
        if (KeepControlsVisible) return;
        ControlsOverlay.Opacity = 0;
        ControlsOverlay.IsHitTestVisible = false;
        TitleOverlay.Opacity = 0;
    }

    // ---------- on-screen messages ----------

    private void ShowOsd(string text)
    {
        OsdText.Text = text;
        OsdMessage.Opacity = 1;
        _osdTimer.Stop();
        _osdTimer.Interval = TimeSpan.FromMilliseconds(1100);
        _osdTimer.Start();
    }

    private void ShowBadge(string glyph)
    {
        OsdBadgeIcon.Glyph = glyph;
        OsdBadge.Opacity = 1;
        _osdTimer.Stop();
        _osdTimer.Interval = TimeSpan.FromMilliseconds(600);
        _osdTimer.Start();
    }

    private Func<Task> _toastAction;

    private void ShowToast(string text, string actionLabel = null, Func<Task> action = null, int seconds = 4)
    {
        ToastText.Text = text;
        _toastAction = action;
        ToastAction.Content = actionLabel ?? "";
        ToastAction.Visibility = actionLabel == null ? Visibility.Collapsed : Visibility.Visible;
        // sit above the controls when they are showing
        Toast.Margin = new Thickness(0, 0, 0, _path != null && ControlsOverlay.Visibility == Visibility.Visible ? ControlsOverlay.ActualHeight + 16 : 24);
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
        _toastAction = null;
    }

    // ---------- keyboard ----------

    private static bool Down(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), alt = Down(VirtualKey.Menu);
        if (alt) return;
        var key = e.Key;

        if (_saving)
        {
            if (key == VirtualKey.Escape) _saveCts?.Cancel();
            return;
        }

        bool onSlider = e.OriginalSource is Slider;
        bool handled = true;
        switch (key)
        {
            case VirtualKey.O when ctrl: _ = PickAsync(); break;
            case VirtualKey.Space:
            case VirtualKey.K when !ctrl:
            case VirtualKey.P when !shift && !ctrl:
                if (_path != null) { TogglePlay(); ShowBadge(_mp != null && _mp.IsPlaying ? "" : ""); }
                break;
            case VirtualKey.Left when !onSlider: SeekBy(ctrl ? -30 : shift ? -1 : -5); break;
            case VirtualKey.Right when !onSlider: SeekBy(ctrl ? 30 : shift ? 1 : 5); break;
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
            case VirtualKey.F:
            case VirtualKey.F11: ToggleFullscreen(); break;
            case VirtualKey.Escape:
                if (IsFullscreen) ToggleFullscreen(); else handled = false;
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
            case VirtualKey.C: ShowTracksMenu(); break;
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
        if (_mp == null || _path == null) return;
        if (direction > 0)
        {
            _mp.NextFrame();
        }
        else
        {
            if (_mp.IsPlaying) _mp.SetPause(true);
            SeekToSeconds(_currentSec - 1.0 / 25);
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
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenbox Trim");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, Path.GetFileNameWithoutExtension(_path) + " " + MediaFolder.FormatTime(_currentSec).Replace(':', '-') + ".png");
            bool ok = await Task.Run(() => _mp.TakeSnapshot(0, file, 0, 0));
            ShowToast(ok ? "Saved the frame to Pictures\\Screenbox Trim" : "Could not save the frame.");
        }
        catch (Exception ex) { App.Log("snapshot", ex); ShowToast("Could not save the frame."); }
    }

    // ---------- menus ----------

    private void TrackMenu(MenuFlyout menu)
    {
        menu.Opened += (_, _) => _menusOpen++;
        menu.Closed += (_, _) => { _menusOpen = Math.Max(0, _menusOpen - 1); RestartIdle(); };
    }

    private void ShowTracksMenu()
    {
        if (_mp == null || _path == null) return;
        var menu = new MenuFlyout();
        TrackMenu(menu);

        menu.Items.Add(new MenuFlyoutItem { Text = "Audio", IsEnabled = false });
        var audio = _mp.AudioTrackDescription ?? Array.Empty<TrackDescription>();
        int currentAudio = _mp.AudioTrack;
        foreach (var t in audio.Where(t => t.Id >= 0))
        {
            var id = t.Id;
            var item = new RadioMenuFlyoutItem { Text = string.IsNullOrWhiteSpace(t.Name) ? "Track " + id : t.Name, GroupName = "audio", IsChecked = id == currentAudio };
            item.Click += (_, _) => _mp.SetAudioTrack(id);
            menu.Items.Add(item);
        }
        if (!audio.Any(t => t.Id >= 0)) menu.Items.Add(new MenuFlyoutItem { Text = "No audio tracks", IsEnabled = false });

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = "Subtitles", IsEnabled = false });
        var spu = _mp.SpuDescription ?? Array.Empty<TrackDescription>();
        int currentSpu = _mp.Spu;
        var off = new RadioMenuFlyoutItem { Text = "Off", GroupName = "spu", IsChecked = currentSpu < 0 };
        off.Click += (_, _) => _mp.SetSpu(-1);
        menu.Items.Add(off);
        foreach (var t in spu.Where(t => t.Id >= 0))
        {
            var id = t.Id;
            var item = new RadioMenuFlyoutItem { Text = string.IsNullOrWhiteSpace(t.Name) ? "Subtitle " + id : t.Name, GroupName = "spu", IsChecked = id == currentSpu };
            item.Click += (_, _) => _mp.SetSpu(id);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = "Add subtitle file..." };
        add.Click += async (_, _) => await AddSubtitleAsync();
        menu.Items.Add(add);
        menu.Placement = FlyoutPlacementMode.TopEdgeAlignedRight;
        menu.ShowAt(TracksButton);
    }

    private async Task AddSubtitleAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        foreach (var ext in new[] { ".srt", ".ass", ".ssa", ".vtt", ".sub" }) picker.FileTypeFilter.Add(ext);
        var file = await picker.PickSingleFileAsync();
        if (file != null && _mp != null) _mp.AddSlave(MediaSlaveType.Subtitle, new Uri(file.Path).AbsoluteUri, true);
    }

    private void ShowMoreMenu(FrameworkElement anchor, Windows.Foundation.Point? at)
    {
        var menu = new MenuFlyout();
        TrackMenu(menu);
        bool has = _path != null;

        var open = new MenuFlyoutItem { Text = "Open a file", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+O" };
        open.Click += async (_, _) => await PickAsync();
        menu.Items.Add(open);

        var reveal = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new FontIcon { Glyph = "" }, IsEnabled = has };
        reveal.Click += (_, _) => { if (_path != null) Process.Start("explorer.exe", "/select,\"" + _path + "\""); };
        menu.Items.Add(reveal);
        menu.Items.Add(new MenuFlyoutSeparator());

        var speed = new MenuFlyoutSubItem { Text = "Playback speed", Icon = new FontIcon { Glyph = "" }, IsEnabled = has };
        foreach (var s in Speeds)
        {
            var rate = s;
            var item = new RadioMenuFlyoutItem { Text = s.ToString("0.##") + " ×", GroupName = "speed", IsChecked = _mp != null && Math.Abs(_mp.Rate - s) < 0.01f };
            item.Click += (_, _) => SetSpeed(rate);
            speed.Items.Add(item);
        }
        menu.Items.Add(speed);

        var aspect = new MenuFlyoutSubItem { Text = "Aspect ratio", Icon = new FontIcon { Glyph = "" }, IsEnabled = has };
        foreach (var (label, value) in new[] { ("Fit", (string)null), ("16:9", "16:9"), ("4:3", "4:3"), ("21:9", "21:9"), ("1:1", "1:1") })
        {
            var v = value;
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "aspect", IsChecked = _aspect == v };
            item.Click += (_, _) => { _aspect = v; if (_mp != null) _mp.AspectRatio = v; };
            aspect.Items.Add(item);
        }
        menu.Items.Add(aspect);

        var snap = new MenuFlyoutItem { Text = "Save current frame", Icon = new FontIcon { Glyph = "" }, IsEnabled = has, KeyboardAcceleratorTextOverride = "Shift+S" };
        snap.Click += async (_, _) => await SaveSnapshotAsync();
        menu.Items.Add(snap);
        menu.Items.Add(new MenuFlyoutSeparator());

        var edit = new MenuFlyoutItem { Text = _editing ? "Close the editor" : "Cut and compress", Icon = new FontIcon { Glyph = "" }, IsEnabled = has, KeyboardAcceleratorTextOverride = "E" };
        edit.Click += (_, _) => ToggleEdit();
        menu.Items.Add(edit);
        var compress = new MenuFlyoutItem { Text = "Compress video...", IsEnabled = has };
        compress.Click += (_, _) => OpenCompress();
        menu.Items.Add(compress);

        if (_lastSwap != null)
        {
            var undoSave = new MenuFlyoutItem { Text = "Undo last save", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+Z" };
            undoSave.Click += async (_, _) => await UndoSaveAsync();
            menu.Items.Add(undoSave);
        }

        var fs = new MenuFlyoutItem { Text = IsFullscreen ? "Exit full screen" : "Full screen", Icon = new FontIcon { Glyph = "" }, IsEnabled = has, KeyboardAcceleratorTextOverride = "F" };
        fs.Click += (_, _) => ToggleFullscreen();
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(fs);

        if (at != null) menu.ShowAt(anchor, new FlyoutShowOptions { Position = at.Value });
        else { menu.Placement = FlyoutPlacementMode.TopEdgeAlignedRight; menu.ShowAt(anchor); }
    }

    private string _aspect;
}

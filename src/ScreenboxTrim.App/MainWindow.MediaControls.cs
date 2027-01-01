using System.Diagnostics;
using Microsoft.UI.Xaml.Input;
using Windows.Media;
using Windows.Storage;
using WinMediaPlayer = Windows.Media.Playback.MediaPlayer;

namespace ScreenboxTrim;

// Windows media controls (media keys, the volume pop-up, the lock screen) and mouse wheel volume.
//
// An unpackaged app has no SystemMediaTransportControls of its own, so a Windows MediaPlayer that never plays
// anything lends us its controls; its automatic handling is turned off and every button is passed to the
// same code the on-screen buttons use.
public sealed partial class MainWindow
{
    private WinMediaPlayer _smtcHost;
    private SystemMediaTransportControls _smtc;
    private MediaPlaybackStatus _smtcStatus = MediaPlaybackStatus.Closed;
    private long _smtcTimelineStamp;
    private int _wheelRemainder;

    private void WireMediaControls()
    {
        Surface.PointerWheelChanged += OnVideoWheel;
        VideoHost.PointerWheelChanged += OnVideoWheel;
    }

    /// <summary>Made after the first picture, so a video opened from File Explorer is not kept waiting for it.</summary>
    private void EnsureMediaControls()
    {
        if (_smtc != null || _closing) return;
        try
        {
            _smtcHost = new WinMediaPlayer();
            _smtcHost.CommandManager.IsEnabled = false;
            _smtc = _smtcHost.SystemMediaTransportControls;
            _smtc.IsEnabled = false;
            _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = _smtc.IsStopEnabled = true;
            _smtc.ButtonPressed += (_, e) => DispatcherQueue.TryEnqueue(() => OnMediaButton(e.Button));
            _smtc.PlaybackPositionChangeRequested += (_, e) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_path != null && !_saving && !_opening) SeekToSeconds(e.RequestedPlaybackPosition.TotalSeconds);
            });
        }
        catch (Exception ex) { App.Log("media controls", ex); _smtc = null; return; }
        _smtcStatus = MediaPlaybackStatus.Closed;
        UpdateMediaStatus();
        UpdateMediaNeighbours();
    }

    private void OnMediaButton(SystemMediaTransportControlsButton button)
    {
        if (_closing || _path == null || _saving) return;
        App.Event("media.button", button.ToString());
        bool playing = _scrubActive ? _scrubResume : _mp != null && _mp.IsPlaying;
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play: if (!playing) TogglePlay(); break;
            case SystemMediaTransportControlsButton.Pause:
            case SystemMediaTransportControlsButton.Stop: if (playing) TogglePlay(); break;
            case SystemMediaTransportControlsButton.Next: OpenNeighbour(1); break;
            case SystemMediaTransportControlsButton.Previous: OpenNeighbour(-1); break;
        }
    }

    /// <summary>Playing, paused, opening or closed, as Windows shows it. Called with every play icon change.</summary>
    private void UpdateMediaStatus()
    {
        if (_smtc == null) return;
        var status = _path == null ? MediaPlaybackStatus.Closed
            : _opening ? MediaPlaybackStatus.Changing
            : (_scrubActive ? _scrubResume : _mp != null && _mp.IsPlaying) ? MediaPlaybackStatus.Playing
            : MediaPlaybackStatus.Paused;
        if (status == _smtcStatus) return;
        _smtcStatus = status;
        try
        {
            _smtc.PlaybackStatus = status;
            _smtc.IsEnabled = status != MediaPlaybackStatus.Closed;
            if (status == MediaPlaybackStatus.Closed) _smtc.DisplayUpdater.ClearAll();
            UpdateMediaTimeline();
        }
        catch (Exception ex) { App.Log("media status", ex); }
    }

    private void UpdateMediaNeighbours()
    {
        if (_smtc == null) return;
        _smtc.IsPreviousEnabled = !_editing && NeighbourPath(-1) != null;
        _smtc.IsNextEnabled = !_editing && NeighbourPath(1) != null;
    }

    /// <summary>The name and picture Windows shows. Songs keep their tags (title, artist, cover); videos show the file name.</summary>
    private async Task ShowMediaInfoAsync(string path, int generation)
    {
        EnsureMediaControls();
        if (_smtc == null) return;
        var updater = _smtc.DisplayUpdater;
        bool audio = MediaFolder.IsAudioContent(path);
        var type = audio ? MediaPlaybackType.Music : MediaPlaybackType.Video;
        string name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (generation != _openGeneration) return;
            bool copied = await updater.CopyFromFileAsync(type, file);
            if (generation != _openGeneration) return;
            if (!copied) { updater.ClearAll(); updater.Type = type; }
        }
        catch (Exception ex)
        {
            App.Event("media.info_failed", ex.GetType().Name + ": " + ex.Message);
            if (generation != _openGeneration) return;
            updater.ClearAll();
            updater.Type = type;
        }
        try
        {
            if (audio) { if (string.IsNullOrWhiteSpace(updater.MusicProperties.Title)) updater.MusicProperties.Title = name; }
            else { updater.VideoProperties.Title = name; updater.VideoProperties.Subtitle = ""; }
            updater.Update();
        }
        catch (Exception ex) { App.Log("media info", ex); }
    }

    /// <summary>The position bar in the Windows pop-up. Sent at most once a second while playing.</summary>
    private void UpdateMediaTimeline(bool throttled = false)
    {
        if (_smtc == null || _path == null || _opening) return;
        long now = Stopwatch.GetTimestamp();
        if (throttled && now - _smtcTimelineStamp < Stopwatch.Frequency) return;
        _smtcTimelineStamp = now;
        double length = CurrentLength;
        if (length <= 0) return;
        try
        {
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                EndTime = TimeSpan.FromSeconds(length),
                MaxSeekTime = TimeSpan.FromSeconds(length),
                Position = TimeSpan.FromSeconds(Math.Clamp(_currentSec, 0, length)),
            });
        }
        catch (Exception ex) { App.Log("media timeline", ex); }
    }

    private void CloseMediaControls()
    {
        try
        {
            if (_smtc != null) _smtc.IsEnabled = false;
            _smtcHost?.Dispose();
        }
        catch { }
        _smtc = null;
        _smtcHost = null;
    }

    // ---------- mouse wheel volume ----------

    /// <summary>
    /// The wheel over the video changes the volume by 5 per notch (the same step as the arrow keys). Touchpads send
    /// small steps, which add up. Ctrl+wheel is left alone (kept for a timeline zoom later).
    /// </summary>
    private void OnVideoWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_path == null || _saving) return;
        if (ReferenceEquals(sender, VideoHost) && !_mini) return;
        if ((e.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) != 0) return;
        var props = e.GetCurrentPoint((Microsoft.UI.Xaml.UIElement)sender).Properties;
        if (props.IsHorizontalMouseWheel) return;
        e.Handled = true;
        _wheelRemainder += props.MouseWheelDelta;
        int steps = _wheelRemainder / 120;
        if (steps == 0) return;
        _wheelRemainder -= steps * 120;
        SetVolume((int)VolumeSlider.Value + steps * 5);
        if (_mini) return; // the bar's own volume slider moves
        ShowOsd("Volume " + (int)VolumeSlider.Value + "%");
        ShowControls();
    }
}

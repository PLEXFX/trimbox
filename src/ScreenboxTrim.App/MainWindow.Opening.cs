using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Opening a video without a black flash or a stutter (Thomas, 2026-12-09).
//
// The flash: the opening picture (the card's thumbnail) used to fade out when the player said "playing", but the
// player says that before it has drawn anything, so for a moment the black video area showed. Now the picture, or a
// black cover when there is no picture, stays until the player reports its first picture, then fades (200 ms) to the
// live video. With no thumbnail to show (Open file or a link from the app) the player waits up to 450 ms for that first
// picture before it opens, so it zooms up with the real video in it instead of an empty black box.
//
// The stutter: folder scans, the clip's details, preview frames and the Home cards all started while the open motion
// was still running. They now wait until it has finished.
public sealed partial class MainWindow
{
    private long _playStartStamp;
    /// <summary>1 while the cover waits for the first picture (read on the player's thread).</summary>
    private int _coverWaiting;
    private int _coverToken;
    private DispatcherQueueTimer _coverTimer, _ringTimer, _expandWaitTimer, _coverHideTimer, _posterHideTimer;
    private int _expandWaitGeneration = -1;
    private TaskCompletionSource _openMotionDone;
    private TaskCompletionSource _directReveal;
    private int _coverFadeMs = CoverFadeMs;
    private const int CoverFadeMs = 200, DirectCoverFadeMs = 80, ExpandWaitMs = 450, RingDelayMs = 350;

    /// <summary>OpenFile: the thumbnail (or a black cover) goes over the video area until the first picture is drawn.</summary>
    private void ShowOpeningCover(ImageSource poster, bool audio, bool directLaunch)
    {
        _directReveal = directLaunch && !audio && poster == null
            ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        _coverFadeMs = directLaunch && poster == null ? DirectCoverFadeMs : CoverFadeMs;
        ++_coverToken;
        if (audio)
        {
            Poster.Visibility = Visibility.Collapsed;
            PictureCover.Visibility = Visibility.Collapsed;
            Volatile.Write(ref _coverWaiting, 0);
            return;
        }
        if (poster != null) ShowPosterNow(poster);
        else { ++_posterToken; Poster.Visibility = Visibility.Collapsed; Poster.Source = null; }
        // Next or previous inside the player: the old picture dims to black quickly instead of cutting
        bool overVideo = !_mini && Shell.Visibility != Visibility.Visible && VideoHost.Opacity > 0 && PictureCover.Visibility != Visibility.Visible;
        PictureCover.OpacityTransition = null;
        PictureCover.Visibility = Visibility.Visible;
        if (overVideo && Animate)
        {
            PictureCover.Opacity = 0;
            DispatcherQueue.TryEnqueue(() =>
            {
                PictureCover.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(110) };
                PictureCover.Opacity = 1;
            });
        }
        else PictureCover.Opacity = 1;
        Volatile.Write(ref _coverWaiting, 1);
        // Never left up for good, whatever the player does
        StartCoverTimer(5000);
    }

    /// <summary>StartPlaybackAsync, just before Play: pictures reported after this moment belong to the new clip.</summary>
    private void MarkPlayStart() => Volatile.Write(ref _playStartStamp, Stopwatch.GetTimestamp());

    /// <summary>Player thread (OnFirstPicture): the new clip's first picture was decoded and handed to the screen.</summary>
    private void NoteFirstPictureForCover()
    {
        long start = Volatile.Read(ref _playStartStamp);
        if (Volatile.Read(ref _coverWaiting) != 1 || start == 0 || Stopwatch.GetTimestamp() <= start) return;
        DispatchPlayback(OnCoverPicture);
    }

    private void OnCoverPicture()
    {
        if (Interlocked.Exchange(ref _coverWaiting, 0) != 1) return;
        App.Event("open.first_picture", $"generation={_openGeneration}; totalOpenMs={_openWatch?.ElapsedMilliseconds}");
        // A player still waiting for a picture opens now, with the picture in it
        if (_expandWaitGeneration == _openGeneration) FinishExpandWait("picture");
        // The picture reaches the screen a frame after it is reported: wait two frames, then fade the cover away
        int token = _coverToken, frames = 0;
        EventHandler<object> tick = null;
        tick = (_, _) =>
        {
            if (++frames < 2) return;
            CompositionTarget.Rendering -= tick;
            if (token == _coverToken) RevealPicture();
            else App.Event("open.reveal_skipped", $"token={token}; now={_coverToken}");
        };
        CompositionTarget.Rendering += tick;
    }

    /// <summary>The thumbnail and the black cover fade away over the live video.</summary>
    private void RevealPicture()
    {
        _coverTimer?.Stop();
        Volatile.Write(ref _coverWaiting, 0);
        _directReveal?.TrySetResult();
        App.Event("open.reveal", $"poster={Poster.Visibility}; cover={PictureCover.Visibility}; sinceOpenMs={_openWatch?.ElapsedMilliseconds}; fadeMs={(Animate ? _coverFadeMs : 0)}");
        FadeOutPoster();
        if (PictureCover.Visibility != Visibility.Visible) return;
        int token = ++_coverToken;
        if (!Animate) { PictureCover.Visibility = Visibility.Collapsed; return; }
        PictureCover.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(_coverFadeMs) };
        PictureCover.Opacity = 0;
        // Held in a field: a timer only a local variable points at can be collected before it fires
        _coverHideTimer?.Stop();
        _coverHideTimer = DispatcherQueue.CreateTimer();
        _coverHideTimer.Interval = TimeSpan.FromMilliseconds(_coverFadeMs + 30);
        _coverHideTimer.IsRepeating = false;
        _coverHideTimer.Tick += (t, _) =>
        {
            t.Stop();
            if (token == _coverToken) { PictureCover.Visibility = Visibility.Collapsed; PictureCover.OpacityTransition = null; }
        };
        _coverHideTimer.Start();
    }

    /// <summary>The cover comes off after this long even if no first picture was reported.</summary>
    private void StartCoverTimer(int ms)
    {
        if (_coverTimer == null)
        {
            _coverTimer = DispatcherQueue.CreateTimer();
            _coverTimer.IsRepeating = false;
            _coverTimer.Tick += (_, _) =>
            {
                _coverTimer.Stop();
                if (Volatile.Read(ref _coverWaiting) != 1 && PictureCover.Visibility != Visibility.Visible && Poster.Visibility != Visibility.Visible) return;
                App.Event("open.cover_timeout", $"generation={_openGeneration}");
                if (_expandWaitGeneration == _openGeneration) FinishExpandWait("cover timeout");
                RevealPicture();
            };
        }
        // A shorter deadline replaces a longer one, never the other way round
        if (_coverTimer.IsRunning && _coverTimer.Interval.TotalMilliseconds <= ms) return;
        _coverTimer.Stop();
        _coverTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _coverTimer.Start();
    }

    /// <summary>The player said it is playing (or failed): the first picture should follow within a moment.</summary>
    private void CoverAfterPlaying()
    {
        if (Volatile.Read(ref _coverWaiting) == 1) StartCoverTimer(700);
        else if (PictureCover.Visibility != Visibility.Visible) FadeOutPoster();
    }

    /// <summary>The video was closed: no cover, no waiting.</summary>
    private void DropCover()
    {
        CancelExpandWait();
        ++_coverToken;
        _coverTimer?.Stop();
        Volatile.Write(ref _coverWaiting, 0);
        PictureCover.OpacityTransition = null;
        PictureCover.Visibility = Visibility.Collapsed;
    }

    // ---------- the spinner only for a slow open ----------

    /// <summary>The spinner fades in only if opening takes longer than 350 ms, so a quick open never flashes it.</summary>
    private void ShowRingSoon(bool hidden)
    {
        OpeningRing.OpacityTransition = null;
        OpeningRing.Opacity = 0;
        OpeningRing.IsActive = false;
        OpeningRing.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        if (_ringTimer == null)
        {
            _ringTimer = DispatcherQueue.CreateTimer();
            _ringTimer.IsRepeating = false;
            _ringTimer.Tick += (_, _) =>
            {
                _ringTimer.Stop();
                if (!_opening && Volatile.Read(ref _coverWaiting) != 1) return;
                OpeningRing.IsActive = OpeningRing.Visibility == Visibility.Visible;
                OpeningRing.OpacityTransition = Animate ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) } : null;
                OpeningRing.Opacity = 1;
            };
        }
        _ringTimer.Stop();
        _ringTimer.Interval = TimeSpan.FromMilliseconds(RingDelayMs);
        _ringTimer.Start();
    }

    private void HideRing()
    {
        _ringTimer?.Stop();
        OpeningRing.OpacityTransition = null;
        OpeningRing.Opacity = 0;
        OpeningRing.IsActive = false;
        OpeningRing.Visibility = Visibility.Collapsed;
    }

    // ---------- waiting for the picture before opening the player ----------

    /// <summary>No thumbnail to grow out of: keep the page up for a moment so the player opens with the picture in it.</summary>
    private bool ShouldWaitForPicture(ImageSource poster) =>
        poster == null && _openFrom == null && !_isAudio && Animate && Shell.Visibility == Visibility.Visible;

    private void BeginExpandWait(int generation)
    {
        _expandWaitGeneration = generation;
        if (_expandWaitTimer == null)
        {
            _expandWaitTimer = DispatcherQueue.CreateTimer();
            _expandWaitTimer.IsRepeating = false;
            _expandWaitTimer.Tick += (_, _) =>
            {
                _expandWaitTimer.Stop();
                if (_expandWaitGeneration == _openGeneration) FinishExpandWait("timeout");
            };
        }
        _expandWaitTimer.Stop();
        _expandWaitTimer.Interval = TimeSpan.FromMilliseconds(ExpandWaitMs);
        _expandWaitTimer.Start();
        App.Event("open.wait_for_picture", "generation=" + generation);
    }

    private void FinishExpandWait(string why)
    {
        _expandWaitTimer?.Stop();
        _expandWaitGeneration = -1;
        if (_closing || _path == null) return;
        App.Event("open.expand_after_wait", $"why={why}; waitedMs={_openWatch?.ElapsedMilliseconds}");
        ExpandToPlayer(animate: true);
    }

    private void CancelExpandWait()
    {
        _expandWaitTimer?.Stop();
        _expandWaitGeneration = -1;
    }

    // ---------- background work waits for the open motion ----------

    /// <summary>Waits until the open motion has finished (at most 900 ms), plus a moment for the last frames.</summary>
    private async Task WaitForOpenMotionAsync(CancellationToken ct)
    {
        // Direct opens skip the page animation. Keep metadata and folder work off
        // the two frames between VLC reporting a picture and the cover coming off.
        if (_directReveal is { } reveal)
        {
            if (!reveal.Task.IsCompleted)
            {
                try { await reveal.Task.WaitAsync(TimeSpan.FromMilliseconds(150), ct); }
                catch (TimeoutException) { }
            }
            // Reveal signals the start of the fade. Keep the scan out of that fade too.
            if (Animate) await Task.Delay(DirectCoverFadeMs + 30, ct);
        }
        var done = _openMotionDone?.Task;
        if (done == null || done.IsCompleted) return;
        try { await done.WaitAsync(TimeSpan.FromMilliseconds(900), ct); }
        catch (TimeoutException) { }
        await Task.Delay(130, ct);
    }

    /// <summary>
    /// Counts the frames of an open motion and logs the longest gap between two (motion.open_frames), so a stutter
    /// shows up in the log. At 60 Hz a smooth motion has gaps of about 17 ms.
    /// </summary>
    private void MeasureOpenFrames(int ms, string kind)
    {
        long start = Stopwatch.GetTimestamp(), last = 0;
        int frames = 0;
        double maxGap = 0;
        EventHandler<object> tick = null;
        tick = (_, _) =>
        {
            long now = Stopwatch.GetTimestamp();
            if (last != 0) maxGap = Math.Max(maxGap, Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
            last = now;
            frames++;
            if (Stopwatch.GetElapsedTime(start, now).TotalMilliseconds < ms) return;
            CompositionTarget.Rendering -= tick;
            App.Event("motion.open_frames", $"kind={kind}; frames={frames}; maxGapMs={maxGap:0.0}; ms={ms}");
        };
        CompositionTarget.Rendering += tick;
    }
}

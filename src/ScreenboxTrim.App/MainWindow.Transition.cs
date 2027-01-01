using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Rect = Windows.Foundation.Rect;

namespace ScreenboxTrim;

// Between the full player and the bottom player the picture is never scaled. Collapse: the full picture drifts down
// and fades over the page, is resized once it cannot be seen, and then the bar arrives with its thumbnail as one
// piece. Expand is the same in reverse. A motion that interrupts another starts from where that one had got to.
// VLC redraws after its surface changes size, sometimes only after a paused clip resumes. Keep a
// correctly fitted still over that handoff until playback or an explicit seek produces a fresh picture.
public sealed partial class MainWindow
{
    private const int GrowMs = 240;
    private const int PictureOutMs = 170, PictureInMs = 200, BarOutMs = 90, BarInMs = 140;
    /// <summary>How long a playing clip gets to draw at its new size before the picture starts to show.</summary>
    private const int RedrawMs = 60;
    /// <summary>The bar sinks this far as it leaves (also for the X) and rises the same way as it arrives.</summary>
    private const double BarSink = 12;
    /// <summary>The video is out of sight while it changes size; a layout pass must not bring it back.</summary>
    private bool _tileHidden;
    /// <summary>Clip corners cannot be animated, so the radius is fixed in the player's own size: a small round corner
    /// on the card that ends at about the window's own corner, so nothing pops when the clip goes.</summary>
    private const float ClipCorner = 8;
    /// <summary>The video keeps its full size until it has faded out.</summary>
    private bool _holdVideo;
    /// <summary>The clip (open generation) whose bar is on its way out before the player opens, or -1.</summary>
    private int _preparingExpand = -1;
    private Motion.Tween[] _shellTweens;
    private long _shellBegan;
    private int _stillToken, _stillFile;
    private Action _shellStop;
    private bool _closingMini;

    // Unlike Motion.Run, an interrupted shell motion cannot write its end values over the next one.
    private Task RunShellMotion(Action finish, params Motion.Tween[] tweens)
    {
        var previous = _shellStop;
        _shellStop = null;
        previous?.Invoke();
        var sb = new Storyboard();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var t in tweens)
        {
            Motion.Set(t.Target, t.Property, t.From);
            sb.Children.Add(t.Curve switch
            {
                // A plain BeginTime leaves the value free until the delay is over; this holds the start value from the first frame
                Motion.Curve.Linear when t.DelayMs > 0 => Motion.LinearAfter(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
                Motion.Curve.Linear => Motion.Linear(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
                Motion.Curve.CubicOut => Motion.CubicOut(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
                _ => Motion.Anim(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
            });
        }
        _shellTweens = tweens;
        _shellBegan = System.Diagnostics.Stopwatch.GetTimestamp();
        void Cancel() { sb.Stop(); done.TrySetResult(); }
        _shellStop = Cancel;
        sb.Completed += (_, _) =>
        {
            if (_shellStop != Cancel) return;
            _shellStop = null;
            foreach (var t in tweens) Motion.Set(t.Target, t.Property, t.To);
            sb.Stop();
            try { finish?.Invoke(); }
            catch (Exception ex) { App.Log("shell motion finish", ex); }
            finally { done.TrySetResult(); }
        };
        sb.Begin();
        return done.Task;
    }

    /// <summary>A shell motion is animating this element's opacity right now.</summary>
    private bool ShellOwns(UIElement target) =>
        _shellStop != null && _shellTweens?.Any(t => t.Property == "Opacity" && Equals(t.Target, target)) == true;

    /// <summary>Where a value is right now, part way through a shell motion or at rest. Read it before cancelling.</summary>
    private double ShellValue(DependencyObject target, string property)
    {
        if (_shellStop != null && _shellTweens != null)
        {
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_shellBegan).TotalMilliseconds;
            foreach (var t in _shellTweens)
            {
                if (t.Property != property || !Equals(t.Target, target)) continue;
                double p = Math.Clamp((elapsed - t.DelayMs) / t.Ms, 0, 1);
                if (t.Curve == Motion.Curve.CubicOut) p = Motion.CubicOutAt(p);
                else if (t.Curve != Motion.Curve.Linear) p = Motion.EaseOut(p);
                return t.From + (t.To - t.From) * p;
            }
        }
        return property == "Y" ? ((TranslateTransform)target).Y : ((UIElement)target).Opacity;
    }

    /// <summary>How far the picture drifts: small enough that the black title bar hides its top edge.</summary>
    private double PictureDrift => Math.Clamp(Root.ActualHeight * 0.045, 24, 44);

    private void CancelShellMotion()
    {
        var stop = _shellStop;
        _shellStop = null;
        stop?.Invoke();
        StopVideoBoundsAnimation();
        _tileHidden = false;
        foreach (var element in new FrameworkElement[] { MiniBar, MiniBarShadow, VideoHost })
            if (element.RenderTransform is TranslateTransform moved) moved.Y = 0;
        PlayerTitleButtons.Opacity = TitleScrim.Opacity = 1;
        MiniBar.Opacity = MiniBarShadow.Opacity = 1;
        Shell.Opacity = 1;
        VideoHost.Opacity = 1;
        ControlsOverlay.TranslationTransition = null;
        ControlsOverlay.Translation = Vector3.Zero;
    }

    // ---------- full player to bottom player ----------

    /// <summary>Back from the player: the video keeps playing (or pauses, per Settings) in the bottom bar.</summary>
    private async Task CollapseToMiniAsync(bool animate)
    {
        if (_path == null || _mini || _saving || _exitingEdit || _closingMini) return;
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
        // Leaving the compact audio window changes its size at once, so a drift across that would only stutter
        bool motion = animate && Animate && !_audioWindow;
        ShowNormalWindowForPages();
        _mini = true;
        int shellMotion = ++_shellMotion, generation = _openGeneration;
        // Part way through an expand, carry on from there
        var hostMove = (TranslateTransform)VideoHost.RenderTransform;
        double pictureFrom = ShellValue(VideoHost, "Opacity"), pictureY = ShellValue(hostMove, "Y");
        double controlsFrom = ControlsOverlay.Visibility == Visibility.Visible ? ShellValue(ControlsOverlay, "Opacity") : 0;
        double backdropFrom = ShellValue(TitleBackdrop, "Opacity");
        CancelShellMotion();
        Canvas.SetZIndex(Shell, 0);
        Shell.Opacity = 1;
        ((TranslateTransform)Shell.RenderTransform).Y = 0;
        Shell.IsHitTestVisible = true;
        Surface.Visibility = Visibility.Collapsed;
        OpeningRing.Visibility = Visibility.Collapsed;
        HideOsd();
        HideBadge();
        // Both paths below refresh Recent once the page is visible.
        LoadDeferredLibrary(refreshRecent: false);
        Shell.Visibility = Visibility.Visible;
        _holdVideo = motion;
        PlaceMiniBar();
        MiniBar.Visibility = Visibility.Visible;
        UpdatePagePadding();
        UpdateMiniBar();
        UpdatePlayIcon();
        UpdateChrome();

        if (!motion)
        {
            ControlsOverlay.Visibility = Visibility.Collapsed;
            if (_mp?.IsPlaying != true) HoldPausedPicture(coverNow: true);
            LoadRecent();
            return;
        }

        Root.UpdateLayout();
        // A page shown for the first time (a clip opened from a file) settles its left menu just now, which starts
        // the bar sliding sideways. Finish that now, so the bar arrives where it stays.
        _paneStop?.Invoke();
        _paneStop = null;
        // Above the page and the bar while it leaves; the play bar fades out on top of it. The page is already
        // complete behind the picture, so this is one plain dissolve with no dark dip in the middle.
        Canvas.SetZIndex(VideoHost, 2);
        Canvas.SetZIndex(ControlsOverlay, 3);
        ControlsOverlay.OpacityTransition = null;
        ControlsOverlay.IsHitTestVisible = false;
        MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = false;
        MiniBar.Opacity = MiniBarShadow.Opacity = 0;

        bool Stale() => shellMotion != _shellMotion || generation != _openGeneration || !_mini;
        bool finished = false;
        double drift = PictureDrift;
        // Less time when an expand was turned back before the picture had fully arrived
        int outMs = (int)Math.Max(60, PictureOutMs * pictureFrom);
        App.Event("motion.collapse", $"drift={drift:0}; ms={outMs}; from={pictureFrom:0.00}");
        MeasureOpenFrames(outMs, "collapse");
        try
        {
            var capture = MotionStillImage.Source != null
                ? Task.FromResult(MotionStillImage.Source)
                : CaptureStillAsync(640, 1500);
            await RunShellMotion(null,
                new Motion.Tween(VideoHost, "Opacity", pictureFrom, 0, outMs, Motion.Curve.Linear),
                new Motion.Tween(hostMove, "Y", pictureY, drift, outMs, Motion.Curve.CubicOut),
                new Motion.Tween(TitleBackdrop, "Opacity", backdropFrom, 0, outMs, Motion.Curve.Linear),
                new Motion.Tween(ControlsOverlay, "Opacity", controlsFrom, 0, Math.Min(outMs, 100), Motion.Curve.Linear));
            if (Stale()) return;
            await Task.WhenAny(capture, Task.Delay(80));
            if (Stale()) return;
            // The end of the fade has to reach the screen before the size changes, not share its frame
            await TwoFramesAsync();
            if (Stale()) return;

            // Nothing of the video can be seen now, so this is the moment to change its size
            _holdVideo = false;
            _tileHidden = true;
            hostMove.Y = 0;
            CoverWithStill(capture);
            PlaceVideo(true);
            EndCollapseControls();
            MiniExpandButton.Opacity = 1;
            Root.UpdateLayout();
            await TwoFramesAsync();
            if (Stale()) return;

            _tileHidden = false;
            MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = true;
            await RunShellMotion(null, BarTweens(0, 1, BarSink, 0, BarInMs));
            if (Stale()) return;
            finished = true;
            // Paused, also get the sharp still now, so opening the player again has it ready
            if (_mp?.IsPlaying == true) ReleaseStillAfterRedraw();
            else HoldPausedPicture(coverNow: false);
            LoadRecent();
        }
        finally
        {
            // Another clip can take over the bar without starting a motion of its own: never leave it half shown
            if (shellMotion == _shellMotion)
            {
                if (!finished && _mini)
                {
                    CancelShellMotion();
                    _holdVideo = false;
                    PlaceVideo(true);
                    EndCollapseControls();
                }
                MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = true;
            }
        }
    }

    /// <summary>The bottom bar, its shadow and its thumbnail always move and fade together, as one object.</summary>
    private Motion.Tween[] BarTweens(double fromOpacity, double toOpacity, double fromY, double toY, int ms) =>
        new FrameworkElement[] { MiniBar, MiniBarShadow, VideoHost }.SelectMany(element => new[]
        {
            new Motion.Tween(element, "Opacity", fromOpacity, toOpacity, ms, Motion.Curve.Linear),
            new Motion.Tween(element.RenderTransform, "Y", fromY, toY, ms, Motion.Curve.CubicOut),
        }).ToArray();

    /// <summary>The play bar has faded out: take it away and leave it as it was for the next opening.</summary>
    private void EndCollapseControls()
    {
        ControlsOverlay.Visibility = Visibility.Collapsed;
        ControlsOverlay.Opacity = 1;
        ControlsOverlay.IsHitTestVisible = true;
        ControlsOverlay.OpacityTransition = Animate ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) } : null;
        Canvas.SetZIndex(ControlsOverlay, 0);
    }

    /// <summary>Where the small video sits in the bottom bar (the same place PlaceVideo puts it).</summary>
    private Rect MiniBoxRect() => new(MiniBar.Margin.Left + 9,
        Root.ActualHeight - MiniBar.Margin.Bottom - 9 - (MiniBarHeight - 18), MiniVideoWidth, MiniBarHeight - 18);

    /// <summary>A clip is closing for good: nothing half way through a motion may stay behind.</summary>
    private void ResetVideoMotion()
    {
        CancelShellMotion();
        _holdVideo = false;
        ReleaseStill();
        EndCollapseControls();
        TitleBackdrop.Opacity = 0;
    }

    // ---------- bottom player or a card to full player ----------

    /// <summary>The up arrow, a click on the small video, or opening a video from a page: the full player.</summary>
    private void ExpandToPlayer(bool animate)
    {
        if (_path == null || _closingMini) return;
        CancelExpandWait();
        // Out of the bottom bar: the bar leaves first, then the picture arrives at its full size
        if (animate && Animate && _mini && !_holdVideo && !_opening && _openFrom == null)
        {
            _ = ExpandFromBarAsync();
            return;
        }
        // (turned back before it was resized, the picture is still right as it is)
        bool resizedPaused = _mini && !_holdVideo && !_opening && _mp?.IsPlaying != true;
        ExpandNow(animate);
        if (resizedPaused) HoldPausedPicture(coverNow: true);
    }

    private async Task ExpandFromBarAsync()
    {
        int generation = _openGeneration;
        if (_preparingExpand == generation) return;
        _preparingExpand = generation;
        double barOpacity = ShellValue(MiniBar, "Opacity"), barY = ShellValue(MiniBar.RenderTransform, "Y");
        int motion = ++_shellMotion;
        bool Stale() => motion != _shellMotion || generation != _openGeneration || !_mini || _path == null || _closing;
        CancelShellMotion();
        MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = false;
        bool expanded = false;
        try
        {
            var capture = MotionStillImage.Source != null
                ? Task.FromResult(MotionStillImage.Source)
                : CaptureStillAsync(_mp?.IsPlaying == true ? 640u : Math.Min(1280u, FullStillWidth()), 1500);
            await RunShellMotion(null, BarTweens(barOpacity, 0, barY, BarSink, (int)Math.Max(40, BarOutMs * barOpacity)));
            if (Stale()) return;
            _tileHidden = true;
            // A paused clip will not redraw at its new size, so it needs its still ready before it is shown
            if (_mp?.IsPlaying != true) await Task.WhenAny(capture, Task.Delay(120));
            if (Stale()) return;
            bool playing = _mp?.IsPlaying == true;
            if (playing) ReleaseStill();
            else CoverWithStill(capture);
            expanded = true;
            // Playing, the live picture is used: no soft, frozen frame, only a moment for it to draw at the new size
            ExpandNow(animate: true, pictureDelayMs: playing && !_isAudio ? RedrawMs : 0);
            if (playing) GuardEarlyPause(capture);
            else HoldPausedPicture(coverNow: false, settleMs: PictureInMs + 60);
        }
        catch (Exception ex)
        {
            App.Log("expand from the bar", ex);
            if (!expanded && !Stale()) { ReleaseStill(); ExpandNow(animate: true); }
        }
        finally
        {
            if (_preparingExpand == generation) _preparingExpand = -1;
            // Another clip took over the bar while it was leaving: put it back
            if (!expanded && motion == _shellMotion && _mini)
            {
                CancelShellMotion();
                MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = true;
            }
        }
    }

    private void ExpandNow(bool animate, int pictureDelayMs = 0)
    {
        bool fromShell = Shell.Visibility == Visibility.Visible;
        // Background work for the clip waits until this motion is over (MainWindow.Opening.cs)
        _openMotionDone?.TrySetResult();
        var motionDone = _openMotionDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Opened from a card on a page, the video grows out of that card's picture (OpenFrom, MainWindow.Pages.cs)
        Rect? cardVideo = animate ? _openFrom : null;
        // A page card's thumbnail fills its box (cropped)
        bool cardCover = cardVideo != null;
        _openFrom = null;
        bool fromBar = _mini && animate && Animate && MiniBar.Visibility == Visibility.Visible;
        // From the bottom player the full-size picture rises into place as it fades in: collapse in reverse
        bool rise = fromBar && cardVideo == null;
        // Turned back while the picture was still leaving: it carries on from where it is
        bool turnedBack = rise && _holdVideo;
        var hostMove = (TranslateTransform)VideoHost.RenderTransform;
        double pictureFrom = turnedBack ? ShellValue(VideoHost, "Opacity") : 0;
        double pictureY = turnedBack ? ShellValue(hostMove, "Y") : PictureDrift;
        double controlsFrom = turnedBack ? ShellValue(ControlsOverlay, "Opacity") : 0;
        double backdropFrom = turnedBack ? ShellValue(TitleBackdrop, "Opacity") : 0;
        double barFrom = ShellValue(MiniBar, "Opacity");
        if (_mini) App.Event("player.expand", $"From the bottom player; turnedBack={turnedBack}; from={pictureFrom:0.00}");
        CancelShellMotion();
        _mini = false;
        _holdVideo = false;
        VideoHost.IsHitTestVisible = true;
        bool moving = fromShell && animate && Animate;
        // The bar stays to fade out; without motion it goes at once
        if (!moving || !fromBar) MiniBar.Visibility = Visibility.Collapsed;
        MiniBar.IsHitTestVisible = !moving;
        PlaceVideo(false);
        VideoHost.Opacity = 1;
        UpdatePagePadding();
        EndCollapseControls();
        Surface.Visibility = ControlsOverlay.Visibility = Visibility.Visible;
        OpeningRing.Visibility = _opening ? Visibility.Visible : Visibility.Collapsed;
        UpdateChrome();
        ShowControls();
        if (!fromShell) { motionDone.TrySetResult(); return; }
        int motion = ++_shellMotion;
        if (!moving)
        {
            Shell.Visibility = Visibility.Collapsed;
            motionDone.TrySetResult();
            return;
        }
        MeasureOpenFrames(rise ? PictureInMs + pictureDelayMs : GrowMs, cardVideo != null ? "card" : rise ? "expand" : "zoom");
        Shell.IsHitTestVisible = false;
        // The video travels above the page and the bar, and the play bar fades in above the video
        Canvas.SetZIndex(VideoHost, 2);
        Canvas.SetZIndex(ControlsOverlay, 3);
        ControlsOverlay.OpacityTransition = null;
        var tweens = new List<Motion.Tween>();
        if (rise)
        {
            // The page stays whole behind the picture and is covered by it, so the window never dips to dark
            int inMs = (int)Math.Max(80, PictureInMs * (1 - pictureFrom));
            tweens.Add(new(VideoHost, "Opacity", pictureFrom, 1, inMs, Motion.Curve.Linear, pictureDelayMs));
            tweens.Add(new(hostMove, "Y", pictureY, 0, inMs, Motion.Curve.CubicOut, pictureDelayMs));
            tweens.Add(new(TitleBackdrop, "Opacity", backdropFrom, 1, inMs, Motion.Curve.Linear, pictureDelayMs));
            tweens.Add(new(TitleScrim, "Opacity", 0, 1, inMs, Motion.Curve.Linear, pictureDelayMs));
            tweens.Add(new(ControlsOverlay, "Opacity", controlsFrom, 1, inMs, Motion.Curve.Linear, pictureDelayMs));
            tweens.Add(new(PlayerTitleButtons, "Opacity", 0, 1, inMs, Motion.Curve.Linear, pictureDelayMs));
        }
        else
        {
            RiseControlsIn();
            tweens.Add(new(Shell, "Opacity", 1, 0, 160, Motion.Curve.Linear));
            tweens.Add(new(ControlsOverlay, "Opacity", 0, 1, 180, Motion.Curve.Linear, 60));
            tweens.Add(new(PlayerTitleButtons, "Opacity", 0, 1, 180, Motion.Curve.Linear, 60));
            tweens.Add(new(TitleBackdrop, "Opacity", 0, 1, 160, Motion.Curve.Linear));
            tweens.Add(new(TitleScrim, "Opacity", 0, 1, 160, Motion.Curve.Linear));
        }
        if (fromBar)
        {
            tweens.Add(new(MiniBar, "Opacity", barFrom, 0, 120, Motion.Curve.Linear));
            tweens.Add(new(MiniBarShadow, "Opacity", barFrom, 0, 120, Motion.Curve.Linear));
        }
        // Growing out of the card it is already showing; with no card it zooms up gently from the middle as it fades in
        if (rise) { }
        else if (cardVideo != null) GrowVideoFrom(cardVideo.Value, cardCover);
        else
        {
            tweens.Add(new(VideoHost, "Opacity", 0, 1, 160, Motion.Curve.Linear));
            ZoomVideoIn();
        }
        _ = RunShellMotion(() =>
        {
            motionDone.TrySetResult();
            if (motion != _shellMotion) return;
            ControlsOverlay.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
            Canvas.SetZIndex(ControlsOverlay, 0);
            if (_mini) return;
            Shell.Visibility = Visibility.Collapsed;
            Shell.Opacity = 1;
            Shell.IsHitTestVisible = true;
            MiniBar.Visibility = Visibility.Collapsed;
            MiniBar.Opacity = MiniBarShadow.Opacity = 1;
            MiniBar.IsHitTestVisible = true;
            Canvas.SetZIndex(VideoHost, 0);
        }, tweens.ToArray());
    }

    /// <summary>The play bar starts 16 px low and glides up with the video.</summary>
    private void RiseControlsIn()
    {
        ControlsOverlay.TranslationTransition = null;
        ControlsOverlay.Translation = new Vector3(0, 16, 0);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            ControlsOverlay.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(GrowMs) };
            ControlsOverlay.Translation = Vector3.Zero;
        });
    }

    // ---------- the still that covers a change of size ----------

    private bool CanHoldStill() =>
        _mp != null && _path != null && !_isAudio && !_opening && !_ended &&
        Poster.Visibility != Visibility.Visible && PictureCover.Visibility != Visibility.Visible;

    /// <summary>Two drawn frames: long enough for a new still and a new layout to reach the screen.</summary>
    private static async Task TwoFramesAsync()
    {
        var drawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int frames = 0;
        void Tick(object sender, object e) { if (++frames >= 2) drawn.TrySetResult(); }
        CompositionTarget.Rendering += Tick;
        try { await Task.WhenAny(drawn.Task, Task.Delay(100)); }
        finally { CompositionTarget.Rendering -= Tick; }
    }

    /// <summary>Screen pixels across the full player, but never more than the video has.</summary>
    private uint FullStillWidth()
    {
        double width = Math.Clamp(Root.ActualWidth * (Root.XamlRoot?.RasterizationScale ?? 1), 640, 3840);
        uint videoWidth = 0, videoHeight = 0;
        _mp?.Size(0, ref videoWidth, ref videoHeight);
        return videoWidth > 0 ? Math.Min((uint)width, videoWidth) : (uint)width;
    }

    /// <summary>Puts the still over the video at once. One that is late fills in when it arrives; until then the
    /// video's own black shows, never the picture stretched into the wrong size.</summary>
    private async void CoverWithStill(Task<ImageSource> capture)
    {
        if (!CanHoldStill() || (capture.IsCompleted && capture.Result == null)) return;
        int token = ++_stillToken;
        MotionStill.Visibility = Visibility.Visible;
        if (capture.IsCompleted) { MotionStillImage.Source = capture.Result; return; }
        var late = await capture;
        if (token != _stillToken || MotionStillImage.Source != null) return;
        if (late != null) MotionStillImage.Source = late;
        else ReleaseStill();
    }

    /// <summary>
    /// A paused clip changed size and will not redraw by itself. The still that covers it was made for the small
    /// box, so take one that is sharp at this size and swap it in. <paramref name="coverNow"/>: hide the video from
    /// this moment instead of when the still arrives.
    /// </summary>
    private async void HoldPausedPicture(bool coverNow, int settleMs = 0)
    {
        if (!CanHoldStill()) return;
        int generation = _openGeneration;
        bool covered = MotionStill.Visibility == Visibility.Visible;
        if (!covered && coverNow)
        {
            ++_stillToken;
            MotionStill.Visibility = Visibility.Visible;
            covered = true;
        }
        if (covered) ReleaseStillAfterRedraw();
        int token = _stillToken;
        if (settleMs > 0) await Task.Delay(settleMs);
        uint width = FullStillWidth();
        if (covered && MotionStillImage.Source is BitmapSource shown && shown.PixelWidth >= width) return;
        var sharp = await CaptureStillAsync(width, 3000);
        if (_closing || generation != _openGeneration || token != _stillToken || _path == null) return;
        if (sharp == null)
        {
            if (covered && MotionStillImage.Source == null) ReleaseStill();
            return;
        }
        if (covered) { MotionStillImage.Source = sharp; return; }
        if (_mp?.IsPlaying != false) return;
        ++_stillToken;
        MotionStillImage.Source = sharp;
        MotionStill.Visibility = Visibility.Visible;
        ReleaseStillAfterRedraw();
    }

    /// <summary>
    /// The live picture is used while a playing clip expands. If it is paused before that motion is over, the
    /// player may never have drawn at the new size, so a still takes over: the spare one straight away if the
    /// pause came before a redraw was likely, then a sharp one of the frame it stopped on.
    /// </summary>
    private async void GuardEarlyPause(Task<ImageSource> spare)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        int motion = _shellMotion, generation = _openGeneration;
        while (System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds < RedrawMs + PictureInMs + 200)
        {
            await Task.Delay(15);
            if (_closing || _mini || _path == null || motion != _shellMotion || generation != _openGeneration || _scrubActive) return;
            if (_mp?.IsPlaying != false) continue;
            if (Ms(began, _pauseStamp) < RedrawMs + 60 && spare.IsCompleted && spare.Result != null) CoverWithStill(spare);
            App.Event("motion.paused_early", $"afterMs={Ms(began, _pauseStamp):0}; covered={MotionStill.Visibility}");
            HoldPausedPicture(coverNow: false, settleMs: 150);
            return;
        }
    }

    /// <summary>The frame on screen now, or null if the player cannot give one in time.</summary>
    private async Task<ImageSource> CaptureStillAsync(uint width, int timeoutMs)
    {
        if (!CanHoldStill()) return null;
        var player = _mp;
        uint videoWidth = 0, videoHeight = 0;
        player.Size(0, ref videoWidth, ref videoHeight);
        bool hd = videoHeight > 576;
        if (videoWidth > 0) width = Math.Min(width, videoWidth);
        string file = Path.Combine(App.DataDir, $"still-{Environment.ProcessId}-{++_stillFile}.png");
        try
        {
            if (!await GrabFrameAsync(player, file, width, timeoutMs)) return null;
            var bytes = await File.ReadAllBytesAsync(file);
            DeleteStill(file);
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();
            if (hd) await Task.Run(() => MatchHdColors(pixels));
            // Filled in place, so it is ready to draw at once
            var image = new WriteableBitmap((int)decoder.PixelWidth, (int)decoder.PixelHeight);
            pixels.CopyTo(image.PixelBuffer);
            image.Invalidate();
            return image;
        }
        catch (Exception ex)
        {
            App.Log("still", ex);
            DeleteStill(file);
            return null;
        }
    }

    /// <summary>One screenshot at a time: LibVLC makes a second request wait for the first anyway, and a request that
    /// is still queued would miss the picture shown for it.</summary>
    private readonly SemaphoreSlim _snapshotGate = new(1, 1);

    /// <summary>
    /// Writes the player's picture to a file, playing or paused. LibVLC answers a request with the next picture it
    /// displays and gives up after 500 ms. A paused player displays nothing by itself, so once the request is waiting
    /// it is asked to show its picture again (MainWindow.Seek.cs).
    /// </summary>
    private async Task<bool> GrabFrameAsync(LibVLCSharp.Shared.MediaPlayer player, string file, uint width, int timeoutMs)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        int generation = _openGeneration, attempts = 0, shows = 0;
        int Left() => Math.Max(0, timeoutMs - (int)System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        bool Gone() => _closing || generation != _openGeneration || _path == null;
        if (!await _snapshotGate.WaitAsync(timeoutMs)) { App.Event("motion.still_timeout", $"ms={timeoutMs}; queued=True"); return false; }
        Task<bool> shot = null;
        try
        {
            long shownStamp = 0;
            bool waitedForShown = false;
            while (!Gone() && Left() > 0)
            {
                attempts++;
                shot = Task.Run(() =>
                {
                    try { return player.TakeSnapshot(0, file, width, 0) && File.Exists(file); }
                    catch (Exception ex) { App.Log("still", ex); return false; }
                });
                // Long enough for the request to be waiting; a playing video has usually answered it by then
                await Task.WhenAny(shot, Task.Delay(25));
                if (!shot.IsCompleted && !Gone())
                {
                    // A frame far from its keyframe can take longer to decode than one request lasts. Asking again would
                    // start that over, so the next request first waits for the picture that is already on its way.
                    bool onItsWay = shownStamp != 0 && !waitedForShown && Volatile.Read(ref _anyPictureStamp) < shownStamp;
                    if (onItsWay) waitedForShown = true;
                    else
                    {
                        long now = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (ShowPausedPictureAgain()) { shownStamp = now; waitedForShown = false; shows++; }
                    }
                }
                if (await Task.WhenAny(shot, Task.Delay(Left())) != shot)
                {
                    App.Event("motion.still_timeout", $"ms={timeoutMs}; attempts={attempts}; shows={shows}");
                    return false;
                }
                if (await shot)
                {
                    App.Event("motion.still", $"width={width}; tookMs={timeoutMs - Left()}; attempts={attempts}; shows={shows}; paused={shows > 0}");
                    return true;
                }
            }
            if (!Gone()) App.Event("motion.still_failed", $"width={width}; attempts={attempts}; shows={shows}");
            return false;
        }
        finally
        {
            if (shot == null || shot.IsCompleted) _snapshotGate.Release();
            else
            {
                // Too slow: go on without it. Its file is deleted when it arrives, and the next request waits until then.
                _ = shot.ContinueWith(_ => { DeleteStill(file); _snapshotGate.Release(); }, TaskScheduler.Default);
            }
        }
    }

    /// <summary>
    /// VLC writes a screenshot with the standard-definition color formula, but draws HD video with the HD one
    /// (BT.709), so an HD still came out a shade off and flickered. This converts one to the other.
    /// </summary>
    private static void MatchHdColors(byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            float b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            float y = 0.299f * r + 0.587f * g + 0.114f * b;
            // A color the screenshot already cut off at 0 or 255 cannot be worked back, and strong reds and greens
            // sit at that limit on screen too, so it stays there
            if (b != 0 && b != 255) bgra[i] = (byte)Math.Clamp(y + 1.04718f * (b - y) + 0.5f, 0, 255);
            if (g != 0 && g != 255) bgra[i + 1] = (byte)Math.Clamp(y - 0.10570f * (b - y) - 0.33388f * (r - y) + 0.5f, 0, 255);
            if (r != 0 && r != 255) bgra[i + 2] = (byte)Math.Clamp(y + 1.12325f * (r - y) + 0.5f, 0, 255);
        }
    }

    private static void DeleteStill(string file)
    {
        try { File.Delete(file); } catch { }
    }

    /// <summary>Uncovers the new size after playback or an explicit seek produces a fresh picture.</summary>
    private async void ReleaseStillAfterRedraw()
    {
        int token = _stillToken, generation = _openGeneration;
        if (MotionStill.Visibility != Visibility.Visible) return;
        // A paused VLC swap chain may retain its old, small picture indefinitely. Keep the
        // correctly fitted still until actual playback advances or a new seek has drawn.
        // In particular, pausing halfway through the animation must not expose that old buffer.
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!_closing && generation == _openGeneration && token == _stillToken && _path != null)
        {
            await Task.Delay(100);
            if (_closing || generation != _openGeneration || token != _stillToken || _path == null) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long playbackStamp;
            lock (_reportLock) playbackStamp = _eventStamp;
            long seekStamp = Volatile.Read(ref _seekSentStamp);
            bool progressing = _mp?.IsPlaying == true && Ms(_pauseStamp, now) > 150 &&
                playbackStamp > began && Ms(began, now) >= GrowMs + 60;
            // PauseHere sends a corrective seek itself; that is not proof the resized swap chain is ready.
            bool newSeek = _shellStop == null && seekStamp > began && Ms(_pauseStamp, seekStamp) > 150 && Ms(seekStamp, now) >= 100 &&
                (Volatile.Read(ref _anyPictureStamp) > seekStamp || Ms(seekStamp, now) >= ExactWaitMs);
            if (progressing || newSeek)
            {
                App.Event("motion.still_redrawn", $"playing={progressing}; sought={newSeek}");
                ReleaseStill();
                return;
            }
        }
    }

    private void ReleaseStill()
    {
        ++_stillToken;
        MotionStill.Visibility = Visibility.Collapsed;
        MotionStillImage.Source = null;
    }

    // ---------- moving the video itself ----------

    private Visual _videoVisual;
    private int _growToken;

    private Rect GetVideoBounds() => VideoHost.TransformToVisual(Root).TransformBounds(
        new Rect(0, 0, VideoHost.ActualWidth, VideoHost.ActualHeight));

    /// <summary>The video grows out of a card's picture, or out of its box in the bottom bar.</summary>
    private void GrowVideoFrom(Rect from, bool cover)
    {
        Root.UpdateLayout();
        var target = GetVideoBounds();
        double aspect = PictureAspect(target);
        if (TryMoveVideo(target, from, aspect, cover, GrowMs, shrink: false))
            App.Event("motion.grow", $"from={from.X:0},{from.Y:0} {from.Width:0}x{from.Height:0}; to={target.X:0},{target.Y:0} {target.Width:0}x{target.Height:0}; aspect={aspect:0.000}; cover={cover}");
    }

    /// <summary>The shape of the picture: from the clip's details, else from the thumbnail, else the player's own shape.</summary>
    private double PictureAspect(Rect host)
    {
        if (_info is { Width: > 0, Height: > 0 } info) return info.Width / (double)info.Height;
        if (Poster.Visibility == Visibility.Visible && Poster.Source is BitmapSource b && b.PixelWidth > 0 && b.PixelHeight > 0)
            return b.PixelWidth / (double)b.PixelHeight;
        return host.Height > 0 ? host.Width / host.Height : 16.0 / 9;
    }

    /// <summary>
    /// Moves the full-size video between a small box and its own place. It keeps its shape the whole way: the
    /// picture is scaled evenly and a rounded clip opens from the box to the whole player (or closes onto it).
    /// <paramref name="cover"/>: the card's thumbnail fills its box (page cards); otherwise the whole picture sits
    /// inside the box (the bottom card). A shrink ends holding the box; PlaceVideo then lets go of it.
    /// </summary>
    private bool TryMoveVideo(Rect layout, Rect box, double aspect, bool cover, int milliseconds, bool shrink)
    {
        double w = layout.Width, h = layout.Height;
        if (w < 1 || h < 1 || box.Width < 1 || box.Height < 1 || aspect <= 0) return false;
        try
        {
            PrepareVideoVisual();
            var compositor = _videoVisual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));
            // Where the picture sits inside the full player (letterboxed to its shape)
            double pw = Math.Min(w, h * aspect), ph = pw / aspect;
            double s = cover ? Math.Max(box.Width / pw, box.Height / ph) : Math.Min(box.Width / pw, box.Height / ph);
            if (s <= 0 || double.IsNaN(s)) return false;
            // The box in the player's own (unscaled) coordinates, centred on the picture
            double cw = box.Width / s, ch = box.Height / s, cx = (w - cw) / 2, cy = (h - ch) / 2;
            // The player's centre lands on the box's centre
            var shift = new Vector3((float)(box.X + box.Width / 2 - layout.X - s * w / 2), (float)(box.Y + box.Height / 2 - layout.Y - s * h / 2), 0);

            var small = (Scale: new Vector3((float)s, (float)s, 1), Shift: shift, Left: (float)cx, Top: (float)cy,
                Right: (float)(cx + cw), Bottom: (float)(cy + ch));
            var big = (Scale: Vector3.One, Shift: Vector3.Zero, Left: 0f, Top: 0f, Right: (float)w, Bottom: (float)h);
            var (a, b) = shrink ? (big, small) : (small, big);

            var r = new Vector2(ClipCorner);
            var clip = compositor.CreateRectangleClip(a.Left, a.Top, a.Right, a.Bottom, r, r, r, r);
            _videoVisual.CenterPoint = Vector3.Zero;
            _videoVisual.Scale = a.Scale;
            _videoVisual.Properties.InsertVector3("Translation", a.Shift);
            _videoVisual.Clip = clip;

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            var duration = TimeSpan.FromMilliseconds(milliseconds);
            void Vec3(string property, Vector3 from, Vector3 to)
            {
                var anim = compositor.CreateVector3KeyFrameAnimation();
                anim.InsertKeyFrame(0f, from); anim.InsertKeyFrame(1f, to, ease);
                anim.Duration = duration;
                _videoVisual.StartAnimation(property, anim);
            }
            void Edge(string property, float from, float to)
            {
                var anim = compositor.CreateScalarKeyFrameAnimation();
                anim.InsertKeyFrame(0f, from); anim.InsertKeyFrame(1f, to, ease);
                anim.Duration = duration;
                clip.StartAnimation(property, anim);
            }
            Vec3("Scale", a.Scale, b.Scale);
            Vec3("Translation", a.Shift, b.Shift);
            Edge("Left", a.Left, b.Left);
            Edge("Top", a.Top, b.Top);
            Edge("Right", a.Right, b.Right);
            Edge("Bottom", a.Bottom, b.Bottom);
            batch.End();
            int token = ++_growToken;
            // A grown video drops its clip, so a later window resize can never cut it
            if (!shrink)
                batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() => { if (token == _growToken && _videoVisual != null) _videoVisual.Clip = null; });
            return true;
        }
        catch (Exception ex)
        {
            App.Log("video move animation", ex);
            StopVideoBoundsAnimation();
            return false;
        }
    }

    /// <summary>No card to grow out of: the player zooms up from 96% around its middle while it fades in.</summary>
    private void ZoomVideoIn()
    {
        Root.UpdateLayout();
        var target = GetVideoBounds();
        if (target.Width < 1 || target.Height < 1) return;
        try
        {
            PrepareVideoVisual();
            var compositor = _videoVisual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));
            var start = new Vector3(0.96f, 0.96f, 1);
            _videoVisual.CenterPoint = new Vector3((float)target.Width / 2, (float)target.Height / 2, 0);
            _videoVisual.Scale = start;
            var anim = compositor.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(0f, start); anim.InsertKeyFrame(1f, Vector3.One, ease);
            anim.Duration = TimeSpan.FromMilliseconds(GrowMs);
            _videoVisual.StartAnimation("Scale", anim);
            App.Event("motion.zoom_in", $"to={target.Width:0}x{target.Height:0}");
        }
        catch (Exception ex)
        {
            App.Log("video zoom animation", ex);
            StopVideoBoundsAnimation();
        }
    }

    private void PrepareVideoVisual()
    {
        _videoVisual ??= ElementCompositionPreview.GetElementVisual(VideoHost);
        ElementCompositionPreview.SetIsTranslationEnabled(VideoHost, true);
    }

    private void StopVideoBoundsAnimation()
    {
        if (_videoVisual == null) return;
        ++_growToken;
        _videoVisual.StopAnimation("Scale");
        _videoVisual.StopAnimation("Translation");
        _videoVisual.CenterPoint = Vector3.Zero;
        _videoVisual.Scale = Vector3.One;
        _videoVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        _videoVisual.Clip = null;
    }
}

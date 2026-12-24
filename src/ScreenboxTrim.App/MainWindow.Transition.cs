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

// Opening and closing a clip (Thomas, 2026-12-24). One motion both ways: the video grows out of the bottom
// player (or a card) and shrinks back into it, while the page and the bottom player only fade.
//
// VLC redraws the picture a few frames after its box changes size, which showed as a black or blank box. So
// while it moves, the video is only moved and scaled, never resized. Going into the bottom player its real
// size changes once, at the end; coming out, once, at the start. Both happen under a still of the same frame.
public sealed partial class MainWindow
{
    private const int GrowMs = 240, ShrinkMs = 220;
    /// <summary>Clip corners cannot be animated, so the radius is fixed in the player's own size: a small round corner
    /// on the card that ends at about the window's own corner, so nothing pops when the clip goes.</summary>
    private const float ClipCorner = 8;
    /// <summary>The video keeps its full size (scaled into the bottom box) until the shrink has finished.</summary>
    private bool _holdVideo;
    private bool _preparingExpand;
    private int _stillToken, _stillFile;

    // ---------- full player to bottom player ----------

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
        bool motion = animate && Animate;
        _mini = true;
        int shellMotion = ++_shellMotion;
        ReleaseStill();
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
            LoadRecent();
            return;
        }

        Root.UpdateLayout();
        // A page shown for the first time (a clip opened from a file) settles its left menu just now, which starts
        // the bar sliding sideways. Finish that before measuring, so the video lands in its box.
        _paneStop?.Invoke();
        _paneStop = null;
        var full = GetVideoBounds();
        // Above the page and the bar while it travels; the play bar fades out on top of it
        Canvas.SetZIndex(VideoHost, 2);
        Canvas.SetZIndex(ControlsOverlay, 3);
        VideoHost.Opacity = 1;
        ControlsOverlay.OpacityTransition = null;
        ControlsOverlay.IsHitTestVisible = false;
        MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = false;
        TryMoveVideo(full, MiniBoxRect(), PictureAspect(full), cover: false, ShrinkMs, shrink: true);

        var tweens = new List<Motion.Tween>
        {
            new(Shell, "Opacity", 0, 1, 180, Motion.Curve.Linear),
            new(MiniBar, "Opacity", 0, 1, 160, Motion.Curve.Linear, 60),
            new(MiniBarShadow, "Opacity", 0, 1, 160, Motion.Curve.Linear, 60),
            new(ControlsOverlay, "Opacity", ControlsOverlay.Opacity, 0, 100, Motion.Curve.Linear),
            new(TitleBackdrop, "Opacity", 1, 0, 160, Motion.Curve.Linear),
        };
        App.Event("motion.collapse", $"compact player; ms={ShrinkMs}");
        MeasureOpenFrames(ShrinkMs, "shrink");
        try
        {
            var fades = Motion.Run(null, tweens.ToArray());
            // The still is taken late in the motion, so it matches what is on screen when it is shown
            await Task.Delay(ShrinkMs / 2);
            var capture = CaptureStillAsync(320, 200);
            await Task.WhenAll(fades, Task.Delay(ShrinkMs / 2 + 20));
            var still = await capture;
            if (shellMotion != _shellMotion || !_mini) return;
            if (still != null) await ShowStillAsync(still);
            if (shellMotion != _shellMotion || !_mini) return;

            // The real size changes now, under the still, looking exactly the same as the scaled one
            _holdVideo = false;
            PlaceVideo(true);
            EndCollapseControls();
            MiniExpandButton.Opacity = 0;
            _ = Motion.Run(null, new Motion.Tween(MiniExpandButton, "Opacity", 0, 1, 120, Motion.Curve.Linear));
            ReleaseStillAfterRedraw();
            LoadRecent();
        }
        finally
        {
            MiniBar.IsHitTestVisible = VideoHost.IsHitTestVisible = true;
        }
    }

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
        _holdVideo = false;
        ++_stillToken;
        ReleaseStill();
        EndCollapseControls();
        TitleBackdrop.Opacity = 0;
    }

    // ---------- bottom player or a card to full player ----------

    /// <summary>The up arrow, a click on the small video, or opening a video from a page: the full player.</summary>
    private void ExpandToPlayer(bool animate)
    {
        if (_path == null) return;
        CancelExpandWait();
        // Out of the bottom bar with a picture on screen: take a still of it first
        if (animate && Animate && _mini && !_holdVideo && CanHoldStill())
        {
            _ = ExpandFromBarAsync();
            return;
        }
        ExpandNow(animate);
    }

    private async Task ExpandFromBarAsync()
    {
        if (_preparingExpand) return;
        _preparingExpand = true;
        int motion = _shellMotion, generation = _openGeneration;
        bool Stale() => motion != _shellMotion || generation != _openGeneration || !_mini || _path == null || _closing;
        try
        {
            var still = await CaptureStillAsync(640, 150);
            if (Stale()) return;
            if (still != null) await ShowStillAsync(still);
            if (Stale()) return;
            ExpandNow(animate: true);
            ReleaseStillAfterRedraw();
        }
        catch (Exception ex)
        {
            App.Log("expand from the bar", ex);
            ReleaseStill();
            if (!Stale()) ExpandNow(animate: true);
        }
        finally { _preparingExpand = false; }
    }

    private void ExpandNow(bool animate)
    {
        bool fromShell = Shell.Visibility == Visibility.Visible;
        // Background work for the clip waits until this motion is over (MainWindow.Opening.cs)
        var motionDone = _openMotionDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Opened from a card on a page, the video grows out of that card's picture (OpenFrom, MainWindow.Pages.cs);
        // from the bottom card it grows out of its spot in the card
        Rect? cardVideo = animate ? _openFrom : null;
        // A page card's thumbnail fills its box (cropped); the bottom card shows the whole picture inside its box
        bool cardCover = cardVideo != null;
        _openFrom = null;
        bool fromBar = _mini && animate && Animate && MiniBar.Visibility == Visibility.Visible;
        if (cardVideo == null && fromBar) cardVideo = MiniBoxRect();
        if (_mini) App.Event("player.expand", "From the bottom player");
        _mini = false;
        _holdVideo = false;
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
        MeasureOpenFrames(GrowMs, cardVideo != null ? (cardCover ? "card" : "bottom") : "zoom");
        Shell.IsHitTestVisible = false;
        // The video travels above the page and the bar, and the play bar fades in above the video
        Canvas.SetZIndex(VideoHost, 2);
        Canvas.SetZIndex(ControlsOverlay, 3);
        ControlsOverlay.OpacityTransition = null;
        RiseControlsIn();
        var tweens = new List<Motion.Tween>
        {
            new(Shell, "Opacity", 1, 0, 160, Motion.Curve.Linear),
            new(ControlsOverlay, "Opacity", 0, 1, 180, Motion.Curve.Linear, 60),
            new(PlayerTitleButtons, "Opacity", 0, 1, 180, Motion.Curve.Linear, 60),
            new(TitleBackdrop, "Opacity", 0, 1, 160, Motion.Curve.Linear),
            new(TitleScrim, "Opacity", 0, 1, 160, Motion.Curve.Linear),
        };
        if (fromBar)
        {
            tweens.Add(new(MiniBar, "Opacity", 1, 0, 120, Motion.Curve.Linear));
            tweens.Add(new(MiniBarShadow, "Opacity", 1, 0, 120, Motion.Curve.Linear));
        }
        // Growing out of the card it is already showing; with no card it zooms up gently from the middle as it fades in
        if (cardVideo != null) GrowVideoFrom(cardVideo.Value, cardCover);
        else
        {
            tweens.Add(new(VideoHost, "Opacity", 0, 1, 160, Motion.Curve.Linear));
            ZoomVideoIn();
        }
        _ = Motion.Run(() =>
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

    /// <summary>The frame on screen now, or null if the player cannot give one in time.</summary>
    private async Task<ImageSource> CaptureStillAsync(uint width, int timeoutMs)
    {
        if (!CanHoldStill()) return null;
        var player = _mp;
        uint videoWidth = 0, videoHeight = 0;
        player.Size(0, ref videoWidth, ref videoHeight);
        bool hd = videoHeight > 576;
        string file = Path.Combine(App.DataDir, $"still-{Environment.ProcessId}-{++_stillFile}.png");
        try
        {
            var shot = Task.Run(() =>
            {
                try { return player.TakeSnapshot(0, file, width, 0) && File.Exists(file); }
                catch (Exception ex) { App.Log("still", ex); return false; }
            });
            if (await Task.WhenAny(shot, Task.Delay(timeoutMs)) != shot)
            {
                // Too slow: go on without it, and still delete the file when it arrives
                _ = shot.ContinueWith(_ => DeleteStill(file), TaskScheduler.Default);
                App.Event("motion.still_timeout", $"ms={timeoutMs}");
                return null;
            }
            if (!await shot) return null;
            var bytes = await File.ReadAllBytesAsync(file);
            DeleteStill(file);
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();
            if (hd) MatchHdColors(pixels);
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

    /// <summary>Puts the still over the video and waits until it has been drawn.</summary>
    private Task ShowStillAsync(ImageSource still)
    {
        ++_stillToken;
        MotionStillImage.Source = still;
        MotionStill.Visibility = Visibility.Visible;
        var drawn = new TaskCompletionSource();
        int frames = 0;
        EventHandler<object> tick = null;
        tick = (_, _) =>
        {
            if (++frames < 2) return;
            CompositionTarget.Rendering -= tick;
            drawn.TrySetResult();
        };
        CompositionTarget.Rendering += tick;
        return drawn.Task;
    }

    /// <summary>Takes the still away once the player has drawn at the new size (a paused one takes longer).</summary>
    private async void ReleaseStillAfterRedraw()
    {
        int token = _stillToken;
        await Task.Delay(_mp?.IsPlaying == true ? 110 : 180);
        if (token == _stillToken) ReleaseStill();
    }

    private void ReleaseStill()
    {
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

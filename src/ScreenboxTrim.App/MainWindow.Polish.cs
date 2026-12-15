using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Small motion on the player (Thomas, 2026-11-18): buttons dip slightly while pressed, the play and pause icon
// swaps with a quick grow and fade, and a clip's picture fades in quickly when it opens.
public sealed partial class MainWindow
{
    private int _posterToken;

    private void WirePolish()
    {
        foreach (var button in new ButtonBase[]
        {
            PlayButton, PreviousButton, NextButton, TimeButton, VolumeButton, RepeatButton, CaptionsButton, EditToggle, CompressButton, FullscreenButton, MoreButton,
        })
            WirePlaybackFeedback(button);
        foreach (var button in new ButtonBase[]
        {
            MiniPlayButton, MiniPreviousButton, MiniNextButton, MiniVolumeButton, MiniRepeatButton, MiniFullscreenButton, MiniMoreButton, MiniCloseButton, MiniExpandButton,
            BackButton, FolderListButton,
            SplitButton, RemoveButton, SnapButton, JoinButton, UndoButton, RedoButton, EditMoreButton, CloseEditButton,
        })
        {
            AddPressDip(button, 0.98f);
        }
        // The opening picture (the clip's thumbnail) fades in and out over 150 ms instead of blinking
        if (_uiSettings.AnimationsEnabled) Poster.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        // Left menu: nothing moves on press any more (Thomas, 2026-11-27); the shade fades, and the gear spins
        Nav.Loaded += (_, _) =>
        {
            if (Shell.Visibility == Visibility.Visible)
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PolishNavItems);
        };
        Nav.PointerEntered += (_, _) => { if (!_navPolished) PolishNavItems(); };
        WireGear();

        foreach (var button in new ButtonBase[]
        {
            HomeWelcomeOpenButton,
            VideosFolderButton, VideosAddFolderButton, MusicFolderButton, MusicAddFolderButton,
            CompressCancel, CompressStart, ResetButton, SaveCutButton, SaveChoiceButton,
            SaveCancel, ToastAction, ToastClose,
        })
            WireContentHover(button);
    }

    private void WireSidebarPress(FrameworkElement button, Func<UIElement> findContent)
    {
        UIElement content = null;
        void Pressed(bool down)
        {
            content ??= findContent();
            if (content == null) return;
            content.TranslationTransition = Animate
                ? content.TranslationTransition ?? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(85) }
                : null;
            content.Translation = down && Animate ? new Vector3(0, 2, 0) : Vector3.Zero;
        }

        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse ||
                e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) Pressed(true);
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Pressed(false)), true);
        button.PointerExited += (_, _) => Pressed(false);
        button.PointerCanceled += (_, _) => Pressed(false);
        button.PointerCaptureLost += (_, _) => Pressed(false);
        button.Unloaded += (_, _) => { Pressed(false); content = null; };
    }

    private void WireContentHover(ButtonBase button)
    {
        WireHoverHighlight(button, () => FindNamed<ContentPresenter>(button, "ContentPresenter"), 0.92, 1);
    }

    private void WireHoverHighlight(FrameworkElement target, Func<UIElement> findSurface,
        double rest, double highlighted)
    {
        UIElement surface = null;
        void Highlight(bool over)
        {
            surface ??= findSurface();
            if (surface == null) return;
            surface.OpacityTransition = Animate && !_accessibility.HighContrast
                ? surface.OpacityTransition ?? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.ExitMs) }
                : null;
            surface.Opacity = _accessibility.HighContrast ? (rest == 0 ? 0 : 1) : over ? highlighted : rest;
        }
        target.Loaded += (_, _) => Highlight(false);
        target.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) Highlight(true);
        };
        target.PointerExited += (_, _) => Highlight(false);
        target.PointerCanceled += (_, _) => Highlight(false);
        target.Unloaded += (_, _) => { Highlight(false); surface = null; };
    }

    private void WirePlaybackFeedback(ButtonBase button)
    {
        AddPressDip(button, 0.98f);
        if (button.Content is not UIElement icon) return;
        // Keep the theme's presenter state and the play glyph's own animation independent of hover.
        button.Content = null;
        var surface = new Grid { Children = { icon } };
        button.Content = surface;
        WireHoverHighlight(button, () => surface, 0.92, 1);
    }

    private static readonly object CardMark = new();

    // ---------- the video growing out of the bottom card ----------

    private Microsoft.UI.Composition.Visual _videoVisual;

    private Windows.Foundation.Rect GetVideoBounds() => VideoHost.TransformToVisual(Root).TransformBounds(
        new Windows.Foundation.Rect(0, 0, VideoHost.ActualWidth, VideoHost.ActualHeight));

    /// <summary>
    /// The video grows out of a card. It keeps its shape the whole way (it used to be stretched to the card's box, then
    /// snap back): the picture is scaled evenly, and a rounded clip starts as the card's box and opens out to the whole
    /// player. <paramref name="cover"/>: the card's thumbnail fills its box (page cards); otherwise the whole picture sits
    /// inside the box (the bottom card). 300 ms, ease out.
    /// </summary>
    private void GrowVideoFrom(Windows.Foundation.Rect from, bool cover)
    {
        Root.UpdateLayout();
        var target = GetVideoBounds();
        double aspect = PictureAspect(target);
        if (TryGrowVideo(target, from, aspect, cover, 8, 300))
            App.Event("motion.grow", $"from={from.X:0},{from.Y:0} {from.Width:0}x{from.Height:0}; to={target.X:0},{target.Y:0} {target.Width:0}x{target.Height:0}; aspect={aspect:0.000}; cover={cover}");
        else if (TryAnimateVideoBounds(target, from, target, 250))
            App.Event("motion.grow", "fallback stretch");
    }

    /// <summary>The shape of the picture: from the clip's details, else from the thumbnail, else the player's own shape.</summary>
    private double PictureAspect(Windows.Foundation.Rect host)
    {
        if (_info is { Width: > 0, Height: > 0 } info) return info.Width / (double)info.Height;
        if (Poster.Visibility == Visibility.Visible && Poster.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapSource b && b.PixelWidth > 0 && b.PixelHeight > 0)
            return b.PixelWidth / (double)b.PixelHeight;
        return host.Height > 0 ? host.Width / host.Height : 16.0 / 9;
    }

    private int _growToken;

    private bool TryGrowVideo(Windows.Foundation.Rect layout, Windows.Foundation.Rect from, double aspect, bool cover, double radius, int milliseconds)
    {
        double w = layout.Width, h = layout.Height;
        if (w < 1 || h < 1 || from.Width < 1 || from.Height < 1 || aspect <= 0) return false;
        try
        {
            _videoVisual ??= Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(VideoHost);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(VideoHost, true);
            var compositor = _videoVisual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));
            // Where the picture sits inside the full player (letterboxed to its shape)
            double pw = Math.Min(w, h * aspect), ph = pw / aspect;
            double s = cover ? Math.Max(from.Width / pw, from.Height / ph) : Math.Min(from.Width / pw, from.Height / ph);
            if (s <= 0 || double.IsNaN(s)) return false;
            // The card's box, in the player's own (unscaled) coordinates, centred on the picture
            double cw = from.Width / s, ch = from.Height / s, cx = (w - cw) / 2, cy = (h - ch) / 2;
            // Clip corners cannot be animated, so the radius is fixed in the player's own size: it reads as a small
            // round corner on the card and ends at the window's own corner size, so nothing pops when the clip goes
            float r = (float)radius;
            // The player's centre lands on the card's centre
            var shift = new Vector3((float)(from.X + from.Width / 2 - layout.X - s * w / 2), (float)(from.Y + from.Height / 2 - layout.Y - s * h / 2), 0);

            var clip = compositor.CreateRectangleClip((float)cx, (float)cy, (float)(cx + cw), (float)(cy + ch),
                new Vector2(r), new Vector2(r), new Vector2(r), new Vector2(r));
            _videoVisual.CenterPoint = Vector3.Zero;
            _videoVisual.Scale = new Vector3((float)s, (float)s, 1);
            _videoVisual.Properties.InsertVector3("Translation", shift);
            _videoVisual.Clip = clip;

            var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
            void Vec3(string property, Vector3 a, Vector3 b)
            {
                var anim = compositor.CreateVector3KeyFrameAnimation();
                anim.InsertKeyFrame(0f, a); anim.InsertKeyFrame(1f, b, ease);
                anim.Duration = TimeSpan.FromMilliseconds(milliseconds);
                _videoVisual.StartAnimation(property, anim);
            }
            void Scalar(Microsoft.UI.Composition.CompositionObject target, string property, float a, float b)
            {
                var anim = compositor.CreateScalarKeyFrameAnimation();
                anim.InsertKeyFrame(0f, a); anim.InsertKeyFrame(1f, b, ease);
                anim.Duration = TimeSpan.FromMilliseconds(milliseconds);
                target.StartAnimation(property, anim);
            }
            Vec3("Scale", new Vector3((float)s, (float)s, 1), Vector3.One);
            Vec3("Translation", shift, Vector3.Zero);
            Scalar(clip, "Left", (float)cx, 0);
            Scalar(clip, "Top", (float)cy, 0);
            Scalar(clip, "Right", (float)(cx + cw), (float)w);
            Scalar(clip, "Bottom", (float)(cy + ch), (float)h);
            batch.End();
            int token = ++_growToken;
            // The clip goes once the motion is over, so a later window resize can never cut the video
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() => { if (token == _growToken && _videoVisual != null) _videoVisual.Clip = null; });
            return true;
        }
        catch (Exception ex)
        {
            App.Log("video grow animation", ex);
            StopVideoBoundsAnimation();
            return false;
        }
    }

    /// <summary>No card to grow out of: the player zooms up from 94% around its middle while it fades in (280 ms).</summary>
    private void ZoomVideoIn()
    {
        Root.UpdateLayout();
        var target = GetVideoBounds();
        if (target.Width < 1) return;
        var from = new Windows.Foundation.Rect(target.X + target.Width * 0.03, target.Y + target.Height * 0.03, target.Width * 0.94, target.Height * 0.94);
        if (TryAnimateVideoBounds(target, from, target, 280)) App.Event("motion.zoom_in", $"to={target.Width:0}x{target.Height:0}");
    }

    /// <summary>Animate the live surface without resizing its layout while a frame is being presented.</summary>
    private bool TryAnimateVideoBounds(Windows.Foundation.Rect layout, Windows.Foundation.Rect from,
        Windows.Foundation.Rect to, int milliseconds)
    {
        if (layout.Width < 1 || layout.Height < 1 || from.Width < 1 || from.Height < 1 || to.Width < 1 || to.Height < 1)
            return false;

        try
        {
            _videoVisual ??= Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(VideoHost);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(VideoHost, true);
            var compositor = _videoVisual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));

            Vector3 Scale(Windows.Foundation.Rect bounds) =>
                new((float)(bounds.Width / layout.Width), (float)(bounds.Height / layout.Height), 1);
            Vector3 Shift(Windows.Foundation.Rect bounds) => new((float)(bounds.X - layout.X), (float)(bounds.Y - layout.Y), 0);

            void AnimateProperty(string property, Vector3 start, Vector3 end)
            {
                var animation = compositor.CreateVector3KeyFrameAnimation();
                animation.InsertKeyFrame(0f, start);
                animation.InsertKeyFrame(1f, end, ease);
                animation.Duration = TimeSpan.FromMilliseconds(milliseconds);
                _videoVisual.StartAnimation(property, animation);
            }

            _videoVisual.CenterPoint = Vector3.Zero;
            _videoVisual.Scale = Scale(from);
            _videoVisual.Properties.InsertVector3("Translation", Shift(from));
            AnimateProperty("Scale", Scale(from), Scale(to));
            AnimateProperty("Translation", Shift(from), Shift(to));
            return true;
        }
        catch (Exception ex)
        {
            App.Log("video bounds animation", ex);
            StopVideoBoundsAnimation();
            return false;
        }
    }

    private void StopVideoBoundsAnimation()
    {
        if (_videoVisual == null) return;
        ++_growToken;
        _videoVisual.StopAnimation("Scale");
        _videoVisual.StopAnimation("Translation");
        _videoVisual.Scale = Vector3.One;
        _videoVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        _videoVisual.Clip = null;
    }

    /// <summary>Gives pointer presses a short dip when Windows animations are enabled.</summary>
    private void AddPressDip(FrameworkElement button, float pressedScale = 0.92f)
    {
        button.SizeChanged += (_, e) => button.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
        if (_uiSettings.AnimationsEnabled) button.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(100) };
        void Dip(bool down) => button.Scale = down && _uiSettings.AnimationsEnabled ? new Vector3(pressedScale, pressedScale, 1) : Vector3.One;
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) Dip(true);
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Dip(false)), true);
        button.PointerCaptureLost += (_, _) => Dip(false);
        button.PointerExited += (_, _) => Dip(false);
        button.PointerCanceled += (_, _) => Dip(false);
    }

    /// <summary>The play icon changed: it grows in from 75% and fades up (140 ms), so the swap reads as one motion.</summary>
    private void PopIcon(FontIcon icon)
    {
        if (!_uiSettings.AnimationsEnabled || icon.ActualWidth <= 0) return;
        if (icon.RenderTransform is not ScaleTransform scale) icon.RenderTransform = scale = new ScaleTransform();
        scale.CenterX = icon.ActualWidth / 2;
        scale.CenterY = icon.ActualHeight / 2;
        _ = Motion.Run(null,
            new Motion.Tween(scale, "ScaleX", 0.75, 1, 140),
            new Motion.Tween(scale, "ScaleY", 0.75, 1, 140),
            new Motion.Tween(icon, "Opacity", 0.3, 1, 120, Motion.Curve.Linear));
    }

    /// <summary>The volume or auto play icon changed state (Thomas, 2026-11-27, Spec v10): a softer swap than the play
    /// icon's, growing in from 85% and fading up over 120 ms.</summary>
    private void SoftSwapIcon(FontIcon icon)
    {
        if (!Animate || icon.ActualWidth <= 0) return;
        if (icon.RenderTransform is not ScaleTransform scale) icon.RenderTransform = scale = new ScaleTransform();
        scale.CenterX = icon.ActualWidth / 2;
        scale.CenterY = icon.ActualHeight / 2;
        _ = Motion.Run(null,
            new Motion.Tween(scale, "ScaleX", 0.85, 1, 120),
            new Motion.Tween(scale, "ScaleY", 0.85, 1, 120),
            new Motion.Tween(icon, "Opacity", 0.4, 1, 120, Motion.Curve.Linear));
    }

    private readonly Dictionary<FontIcon, int> _dotTurns = new();

    /// <summary>The 3-dot icon turns upright while its menu is open and back when it closes (Thomas, 2026-11-27,
    /// Spec v10). 150 ms, eases out, starts from wherever it is so a quick close turns straight back.</summary>
    private void TurnDots(Button button, bool open)
    {
        // The play bar wraps each button's icon in a hover layer, so look inside the content for the icon
        FontIcon icon = button?.Content as FontIcon;
        if (icon == null && button?.Content is DependencyObject content)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(content);
            while (queue.Count > 0 && icon == null)
            {
                var node = queue.Dequeue();
                if (node is FontIcon found) { icon = found; break; }
                if (node is Panel panel) foreach (var child in panel.Children) queue.Enqueue(child);
                else if (node is Border border && border.Child != null) queue.Enqueue(border.Child);
                else if (node is ContentControl control && control.Content is DependencyObject inner) queue.Enqueue(inner);
            }
        }
        if (icon == null) return;
        if (icon.RenderTransform is not RotateTransform turn) icon.RenderTransform = turn = new RotateTransform();
        turn.CenterX = icon.ActualWidth / 2;
        turn.CenterY = icon.ActualHeight / 2;
        double from = turn.Angle, to = open ? 90 : 0;
        int token = _dotTurns[icon] = (_dotTurns.TryGetValue(icon, out var t) ? t : 0) + 1;
        if (!Animate || icon.ActualWidth <= 0) { turn.Angle = to; return; }
        Motion.Drive(150, p => turn.Angle = from + (to - from) * p, () => turn.Angle = to, () => _dotTurns[icon] == token);
    }

    /// <summary>Shows the opening picture; with motion it fades in (Poster.OpacityTransition).</summary>
    private void ShowPosterNow(ImageSource source)
    {
        ++_posterToken;
        Poster.Source = source;
        Poster.Visibility = Visibility.Visible;
        Poster.Opacity = 1;
    }

    /// <summary>The video is playing: the opening picture fades out over it (150 ms), then goes.</summary>
    private void FadeOutPoster()
    {
        int token = ++_posterToken;
        if (!_uiSettings.AnimationsEnabled || Poster.Visibility != Visibility.Visible)
        {
            Poster.Visibility = Visibility.Collapsed;
            Poster.Source = null;
            return;
        }
        Poster.Opacity = 0;
        _posterHideTimer?.Stop();
        _posterHideTimer = DispatcherQueue.CreateTimer();
        _posterHideTimer.Interval = TimeSpan.FromMilliseconds(170);
        _posterHideTimer.IsRepeating = false;
        _posterHideTimer.Tick += (t, _) =>
        {
            t.Stop();
            if (token != _posterToken) return;
            Poster.Visibility = Visibility.Collapsed;
            Poster.Source = null;
        };
        _posterHideTimer.Start();
    }
}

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

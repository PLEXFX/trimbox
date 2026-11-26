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
            AddPressDip(button);
        // The opening picture (the clip's thumbnail) fades in and out over 150 ms instead of blinking
        if (_uiSettings.AnimationsEnabled) Poster.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        // Screenbox's menu text: fades in over 200 ms as the left menu widens
        Nav.PaneOpening += (_, _) =>
        {
            if (!_uiSettings.AnimationsEnabled) return;
            var tweens = new List<Motion.Tween>();
            foreach (var item in MenuItems())
                if (FindNamed<ContentPresenter>(item, "ContentPresenter") is { } label) tweens.Add(new(label, "Opacity", 0, 1, 200, Motion.Curve.Linear, 60));
            if (tweens.Count > 0) _ = Motion.Run(null, tweens.ToArray());
        };
    }

    private void WirePlaybackFeedback(ButtonBase button)
    {
        AddPressDip(button, 0.96f);
        if (button.Content is not UIElement icon) return;
        // Keep the theme's presenter state and the play glyph's own animation independent of hover.
        button.Content = null;
        var surface = new Grid { Children = { icon } };
        button.Content = surface;
        void SetHover(bool over)
        {
            surface.Opacity = over || !button.IsEnabled || _accessibility.HighContrast ? 1 : 0.78;
        }
        SetHover(false);
        if (_uiSettings.AnimationsEnabled)
            surface.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(100) };
        button.IsEnabledChanged += (_, _) => SetHover(false);
        button.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) SetHover(true);
        };
        button.PointerExited += (_, _) => SetHover(false);
        button.PointerCanceled += (_, _) => SetHover(false);
    }

    // ---------- clip cards coming in one after another ----------

    /// <summary>Marks the clip cards (BuildCard), so the entrance can find them.</summary>
    private static readonly object CardMark = new();

    /// <summary>
    /// Visible cards and tracks use the Settings entrance, top row first, left to right.
    /// </summary>
    private List<Motion.Tween> CardsIn(string page, int startDelay)
    {
        var tweens = new List<Motion.Tween>();
        // Music rows (Thomas, 2026-11-18) and search results come in the same way
        ScrollViewer scroll = page switch { "home" => HomeScroll, "videos" => VideosScroll, "music" => MusicScroll, "search" => SearchScroll, _ => null };
        if (scroll == null || !_uiSettings.AnimationsEnabled) return tweens;
        // The page may have been hidden until this moment: lay it out so the cards' places are known
        Root.UpdateLayout();
        if (scroll.ActualHeight < 1) return tweens;
        var found = new List<(FrameworkElement Element, Windows.Foundation.Point At)>();
        void Consider(FrameworkElement element)
        {
            if (element.ActualWidth < 1) return;
            var at = element.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point(0, 0));
            if (at.Y + element.ActualHeight > 0 && at.Y < scroll.ActualHeight) found.Add((element, at));
        }
        if (page == "home")
        {
            if (ContinueCard.Visibility == Visibility.Visible) Consider(ContinueCard);
            Consider(HomeActions);
        }
        if (page == "videos" || page == "music")
        {
            var folders = page == "videos" ? FolderChips : MusicFolders;
            var folderScroll = page == "videos" ? FolderChipsScroll : MusicFoldersScroll;
            if (folderScroll.Visibility == Visibility.Visible)
                tweens.AddRange(SettingsEntrance(folders.Children.OfType<Button>()
                    .Select(b => b.Content).OfType<FrameworkElement>().Take(6), startDelay));
        }
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(scroll);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            // The card's inside moves, not the card: the card's press shrink (ScaleTransition) forbids a RenderTransform on it
            if (node is Button { Tag: var tag } card && ReferenceEquals(tag, CardMark))
            {
                if (card.Content is FrameworkElement inside) Consider(inside);
                continue;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        var visible = found.OrderBy(f => Math.Round(f.At.Y / 8)).ThenBy(f => f.At.X).Take(18).Select(f => f.Element).ToArray();
        tweens.AddRange(SettingsEntrance(visible, startDelay));
        App.Event("motion.cards", $"page={page}; onScreen={found.Count}; moving={visible.Length}");
        return tweens;
    }

    // ---------- the video growing out of the bottom card ----------

    private Microsoft.UI.Composition.Visual _videoVisual;

    /// <summary>
    /// The up arrow on the bottom card: the video grows from its spot in the card to the full window (300 ms cubic
    /// ease-out), drawn by Composition so it stays smooth. Start values are set before the frame is drawn, so the
    /// full-size video never flashes first.
    /// </summary>
    private void GrowVideoFrom(Windows.Foundation.Rect from)
    {
        try
        {
            Root.UpdateLayout();
            var to = VideoHost.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, VideoHost.ActualWidth, VideoHost.ActualHeight));
            if (to.Width < 1 || to.Height < 1 || from.Width < 1) return;
            _videoVisual ??= Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(VideoHost);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(VideoHost, true);
            var compositor = _videoVisual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));
            var startScale = new Vector3((float)(from.Width / to.Width), (float)(from.Height / to.Height), 1);
            var startMove = new Vector3((float)(from.X - to.X), (float)(from.Y - to.Y), 0);
            _videoVisual.CenterPoint = Vector3.Zero;
            _videoVisual.Scale = startScale;
            _videoVisual.Properties.InsertVector3("Translation", startMove);
            var grow = compositor.CreateVector3KeyFrameAnimation();
            grow.InsertKeyFrame(0f, startScale);
            grow.InsertKeyFrame(1f, Vector3.One, ease);
            grow.Duration = TimeSpan.FromMilliseconds(300);
            var move = compositor.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(0f, startMove);
            move.InsertKeyFrame(1f, Vector3.Zero, ease);
            move.Duration = TimeSpan.FromMilliseconds(300);
            _videoVisual.StartAnimation("Scale", grow);
            _videoVisual.StartAnimation("Translation", move);
            App.Event("motion.grow", $"from={from.X:0},{from.Y:0} {from.Width:0}x{from.Height:0}; to={to.X:0},{to.Y:0} {to.Width:0}x{to.Height:0}");
        }
        catch (Exception ex) { App.Log("video grow", ex); StopVideoGrow(); }
    }

    /// <summary>Puts the video back to its plain size and place (the grow was cut short, or the video moves elsewhere).</summary>
    private void StopVideoGrow()
    {
        if (_videoVisual == null) return;
        _videoVisual.StopAnimation("Scale");
        _videoVisual.StopAnimation("Translation");
        _videoVisual.Scale = Vector3.One;
        _videoVisual.Properties.InsertVector3("Translation", Vector3.Zero);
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
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(170);
        timer.IsRepeating = false;
        timer.Tick += (t, _) =>
        {
            t.Stop();
            if (token != _posterToken) return;
            Poster.Visibility = Visibility.Collapsed;
            Poster.Source = null;
        };
        timer.Start();
    }
}

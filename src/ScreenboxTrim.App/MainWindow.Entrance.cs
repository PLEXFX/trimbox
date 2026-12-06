using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Page entrances (Thomas, 2026-11-27, round 2). Screenbox's own code switches pages with no animation; the motion
// seen in the installed app is its card grids, whose items rise and fade in one after another when a page loads.
// Here the same happens to the cards and rows of Home, Videos and Music, and to Settings' options (a 50 px rise,
// like Screenbox's Settings). Composition animations on each item's Translation and Opacity (off the UI thread),
// so the cards keep their own press and hover motion.
public sealed partial class MainWindow
{
    private const int EnterStaggerMs = 28, EnterRiseMs = 320, EnterMaxDelayMs = 300;

    private int _enterToken;
    private List<UIElement> _entering = new();
    private readonly List<(UIElement Item, ICompositionAnimationBase Fade, ICompositionAnimationBase Slide)> _enterAnims = new();

    /// <summary>Stops a running entrance and leaves its items exactly where they belong.</summary>
    private void CancelEntrance()
    {
        ++_enterToken;
        foreach (var (item, fade, slide) in _enterAnims)
        {
            try { item.StopAnimation(fade); item.StopAnimation(slide); } catch { }
        }
        _enterAnims.Clear();
        foreach (var item in _entering) { item.Opacity = 1; item.Translation = Vector3.Zero; }
        _entering = new List<UIElement>();
    }

    /// <summary>
    /// Every item rises <paramref name="fromY"/> px while fading in, one after another. The whole set always fits in
    /// 300 ms of stagger (28 ms apart for a few items, tighter for many), so the last card is never left out or
    /// held back (Thomas, 2026-12-05: the two bottom Settings cards did not animate because only the first 18 items did).
    /// Runs on the compositor, so a slow first layout of the page cannot make it stutter.
    /// </summary>
    private void EnterStaggered(List<UIElement> items, float fromY)
    {
        CancelEntrance();
        if (!Animate || _accessibility.HighContrast || items.Count == 0) return;
        int token = _enterToken;
        _entering = items;
        int step = items.Count > 1 ? Math.Min(EnterStaggerMs, EnterMaxDelayMs / (items.Count - 1)) : 0;
        App.Event("motion.enter", $"items={items.Count}; from={fromY:0}; step={step}");
        try
        {
            var compositor = CompositionTarget.GetCompositorForCurrentThread();
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var delay = TimeSpan.FromMilliseconds(i * step);
                // Start pose in the same frame, so the item never shows its finished pose before it begins
                item.Opacity = 0;
                item.Translation = new Vector3(0, fromY, 0);
                var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.Target = "Opacity";
                fade.InsertKeyFrame(0f, 0f);
                fade.InsertKeyFrame(1f, 1f, ease);
                fade.Duration = TimeSpan.FromMilliseconds(EnterRiseMs);
                fade.DelayTime = delay;
                fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                var slide = compositor.CreateVector3KeyFrameAnimation();
                slide.Target = "Translation";
                slide.InsertKeyFrame(0f, new Vector3(0, fromY, 0));
                slide.InsertKeyFrame(1f, Vector3.Zero, ease);
                slide.Duration = TimeSpan.FromMilliseconds(EnterRiseMs);
                slide.DelayTime = delay;
                slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                item.StartAnimation(fade);
                item.StartAnimation(slide);
                _enterAnims.Add((item, fade, slide));
            }
            batch.End();
            batch.Completed += (_, _) =>
            {
                if (token == _enterToken) CancelEntrance();
            };
        }
        catch (Exception ex)
        {
            App.Log("enter staggered", ex);
            CancelEntrance();
        }
    }

    /// <summary>The cards (and folder cards, and song rows) on a page, in reading order, so they can enter one after another.</summary>
    private List<UIElement> CollectCards(FrameworkElement page)
    {
        var found = new List<(double Y, double X, UIElement Card)>();
        try
        {
            page.UpdateLayout();
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(page);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                if (node is UIElement { Visibility: Visibility.Collapsed }) continue;
                if (node is Button b && b.ActualWidth > 0 && (ReferenceEquals(b.Tag, CardMark) || ReferenceEquals(b.Parent, FolderChips)))
                {
                    var at = b.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
                    if (at.Y < Root.ActualHeight && at.Y > -b.ActualHeight) found.Add((Math.Round(at.Y / 12), at.X, b));
                    continue;
                }
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
            }
        }
        catch (Exception ex) { App.Log("collect cards", ex); }
        return found.OrderBy(f => f.Y).ThenBy(f => f.X).Select(f => f.Card).ToList();
    }

    /// <summary>A Videos tab, a folder or "Back to folders" changed what the page shows: its cards enter again.</summary>
    private void EnterVideosContent()
    {
        if (_page != "videos" || !Animate) return;
        EnterStaggered(CollectCards(VideosPage), 40f);
    }

    // ---------- the left menu: no jump on press, smooth shade, spinning gear ----------

    private bool _navPolished;

    /// <summary>
    /// The left menu items lose the theme's press movement (the icon and text dipped when pressed) and fade their
    /// shade in and out instead of switching it. Runs once the items have their templates.
    /// </summary>
    private void PolishNavItems()
    {
        if (_navPolished) return;
        int strips = 0, fades = 0;
        try
        {
            foreach (var item in MenuItems().OfType<NavigationViewItem>())
            {
                item.ApplyTemplate();
                var queue = new Queue<DependencyObject>();
                queue.Enqueue(item);
                while (queue.Count > 0)
                {
                    var node = queue.Dequeue();
                    if (node is FrameworkElement fe)
                    {
                        foreach (var group in VisualStateManager.GetVisualStateGroups(fe))
                            foreach (var state in group.States)
                            {
                                if (!state.Name.Contains("Press")) continue;
                                var sb = state.Storyboard;
                                if (sb != null)
                                    for (int i = sb.Children.Count - 1; i >= 0; i--)
                                        if (sb.Children[i] is Microsoft.UI.Xaml.Media.Animation.PointerDownThemeAnimation or Microsoft.UI.Xaml.Media.Animation.PointerUpThemeAnimation)
                                        { sb.Children.RemoveAt(i); strips++; }
                                for (int i = state.Setters.Count - 1; i >= 0; i--)
                                    if (state.Setters[i] is Setter { Target.Path.Path: { } path } &&
                                        (path.EndsWith(".Translation") || path.EndsWith(".Scale") || path.Contains("RenderTransform")))
                                    { state.Setters.RemoveAt(i); strips++; }
                            }
                        if (node is ContentPresenter c && Animate) { c.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(150) }; fades++; }
                        else if (node is Panel p && Animate) { p.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(150) }; fades++; }
                        else if (node is Border bd && Animate) { bd.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(150) }; fades++; }
                    }
                    int count = VisualTreeHelper.GetChildrenCount(node);
                    for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
                }
            }
            _navPolished = strips > 0 || fades > 0;
        }
        catch (Exception ex) { App.Log("nav polish", ex); }
        App.Event("nav.polish", $"press-effects removed={strips}; fades={fades}");
    }

    private int _gearToken;

    /// <summary>
    /// The Settings gear turns like Screenbox's: a quarter turn while the mouse is on it, back when it leaves, and
    /// a full turn when it is clicked.
    /// </summary>
    private void WireGear()
    {
        if (NavSettings.Icon is not FontIcon gear) return;
        var turn = new RotateTransform();
        gear.RenderTransform = turn;
        gear.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        void Spin(double to, int ms, bool normalise = false)
        {
            if (!Animate || _accessibility.HighContrast) { turn.Angle = normalise ? to % 360 : to; return; }
            int token = ++_gearToken;
            double from = turn.Angle;
            Motion.Drive(ms, p => turn.Angle = from + (to - from) * p,
                () => { if (token == _gearToken && normalise) turn.Angle = to % 360; }, () => token == _gearToken);
        }
        NavSettings.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) Spin(90, 420);
        };
        NavSettings.PointerExited += (_, _) => Spin(0, 420);
        NavSettings.Tapped += (_, _) => Spin(turn.Angle + 360, 650, normalise: true);
    }
}

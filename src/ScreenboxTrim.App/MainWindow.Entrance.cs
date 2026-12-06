using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Page entrances (Thomas, 2026-11-27, round 2). Screenbox's own code switches pages with no animation; the motion
// seen in the installed app is its card grids, whose items rise and fade in one after another when a page loads.
// Here the same happens to the cards and rows of Home, Videos and Music, and to Settings' options (a 50 px rise,
// like Screenbox's Settings). Driven frame by frame (Translation and Opacity of each item), so the cards keep
// their own press and hover motion.
public sealed partial class MainWindow
{
    private const int EnterStaggerMs = 28, EnterRiseMs = 340, EnterMaxDelayMs = 300, EnterMaxItems = 18;

    private int _enterToken;
    private List<UIElement> _entering = new();

    /// <summary>Stops a running entrance and leaves its items exactly where they belong.</summary>
    private void CancelEntrance()
    {
        ++_enterToken;
        foreach (var item in _entering) { item.Opacity = 1; item.Translation = Vector3.Zero; }
        _entering = new List<UIElement>();
    }

    /// <summary>Items rise <paramref name="fromY"/> px while fading in, 28 ms apart (the first few only; the rest follow together).</summary>
    private void EnterStaggered(List<UIElement> items, float fromY)
    {
        CancelEntrance();
        if (!Animate || _accessibility.HighContrast || items.Count == 0) return;
        if (items.Count > EnterMaxItems) items = items.GetRange(0, EnterMaxItems);
        int token = _enterToken;
        _entering = items;
        int lastDelay = Math.Min((items.Count - 1) * EnterStaggerMs, EnterMaxDelayMs);
        int total = EnterRiseMs + lastDelay;
        App.Event("motion.enter", $"items={items.Count}; from={fromY:0}");
        Motion.Drive(total, p =>
        {
            double elapsed = p * total;
            for (int i = 0; i < items.Count; i++)
            {
                double local = Math.Clamp((elapsed - Math.Min(i * EnterStaggerMs, EnterMaxDelayMs)) / EnterRiseMs, 0, 1);
                double eased = Motion.CubicOutAt(local);
                items[i].Opacity = eased;
                items[i].Translation = new Vector3(0, (float)(fromY * (1 - eased)), 0);
            }
        }, () =>
        {
            if (token != _enterToken) return;
            CancelEntrance();
        }, () => token == _enterToken, Motion.Curve.Linear);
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
